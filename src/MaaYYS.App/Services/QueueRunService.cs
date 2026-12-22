using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using MaaYYS.App.ViewModels;
using MaaYYS.Engine;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Devices;
using MaaYYS.Engine.Execution;
using MaaYYS.Engine.Logging;
using MaaYYS.Engine.Notification;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.Services;

/// <summary>
/// 队列执行入口（P5.3 落地 / P5.4 复用）：整个程序只有**一份**执行器，
/// 任务页的「开始运行」与定时器到点触发都走这里。
/// <para>
/// 为什么提到 workspace 层：定时触发时任务页可能根本没创建过，
/// 若执行器归页面所有，定时就得自己再起一份 —— 两个队列会同时向 Maafw 投递任务。
/// 统一到 <see cref="InstanceWorkspace"/> 后，天然互斥：正在跑就直接拒绝第二次启动。
/// </para>
/// </summary>
public sealed class QueueRunService : ViewModelBase, IDisposable
{
    /// <summary>脚本最长执行时间：卡住的脚本不能把整条队列拖死。</summary>
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromMinutes(2);

    private readonly InstanceWorkspace _workspace;

    /// <summary>固定策略（测试 / 特殊调用方用）；为 null 时每次运行都从「运行设置」取。</summary>
    private readonly ExecutionOptions? _optionsOverride;

    /// <summary>执行器策略签名：设置页改了策略，下次运行自动重建执行器。</summary>
    private string? _executorSignature;

    /// <summary>防休眠令牌（运行时持有，结束时释放）。</summary>
    private IDisposable? _sleepToken;

    private QueueExecutor? _executor;
    private MaaEngineExecutionHost? _host;
    private MaaYYSEngine? _engine;
    private bool _starting;
    private bool _disposed;

    /// <summary>通知聚合（P6.3）；为 null 时（测试 / 无工作区）不通知。</summary>
    private readonly NotificationService? _notifier;

    /// <summary>运行期通知定时器（卡住超时 / 提醒间隔共用，15 秒一跳）。</summary>
    private Timer? _notifyTimer;

    private DateTime _runStartUtc;
    private DateTime _lastActivityUtc;
    private bool _stuckFired;
    private int _reminderCount;

    public QueueRunService(InstanceWorkspace workspace, NotificationService? notifier = null, ExecutionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _workspace = workspace;
        _notifier = notifier;
        _optionsOverride = options;
    }

    /// <summary>队列项运行态变化（供任务页着色）。事件来自引擎线程，订阅方需自行切 UI 线程。</summary>
    public event EventHandler<QueueItemStatusChangedEventArgs>? ItemStatusChanged;

    /// <summary>执行器状态变化（Running / Paused / Stopping / Idle）。</summary>
    public event EventHandler<ExecutionState>? StateChanged;

    public ExecutionState State => _executor?.State ?? ExecutionState.Idle;

    /// <summary>是否正在占用引擎（运行 / 暂停 / 停止中）。</summary>
    public bool IsBusy => _starting ||
                          State is ExecutionState.Running or ExecutionState.Paused or ExecutionState.Stopping;

    /// <summary>正在运行的队列项（空闲为 null）。</summary>
    public ExecutionItem? CurrentItem => _executor?.CurrentItem;

    /// <summary>把配置组的队列编译成执行项（与参数面板预览同一条编译路径）。</summary>
    public List<ExecutionItem> BuildItems(TaskConfiguration group)
    {
        ArgumentNullException.ThrowIfNull(group);
        InterfaceConfig? config = _workspace.Resources.Config;
        return config is null
            ? []
            : ExecutionPlan.Build(config, group.Tasks, group.GlobalOptions, BuildExtraOverrides(), ActiveControllerName());
    }

    /// <summary>
    /// 当前实例对应的控制器名（interface.json controller[].name）。
    /// 任务清单里的 <c>controller</c> 字段按它过滤：桌面版实例不该出现只支持安卓的任务。
    /// </summary>
    private string? ActiveControllerName()
        => _workspace.Current is { } instance
            ? ControllerNames.For(instance.Definition.DeviceKind)
            : null;

    /// <summary>
    /// 运行期私有数据 → 额外 override：账号管理的主号账号名/区服注入「打开游戏」。
    /// 用 <see cref="AccountEntry.Secret"/>（游戏内账号名）而不是备注 <see cref="AccountEntry.Name"/>，
    /// 因为下拉列表里显示的是账号昵称。未配置时返回 null，登录节点保持禁用。
    /// </summary>
    private IReadOnlyDictionary<string, JsonObject>? BuildExtraOverrides()
    {
        AccountEntry? main = _workspace.Configurations.Settings.Accounts.Main;
        JsonObject? login = LoginOverrideBuilder.Build(main?.Secret, main?.Server);
        return login is null
            ? null
            : new Dictionary<string, JsonObject>(StringComparer.Ordinal) { ["打开游戏"] = login };
    }

    /// <summary>
    /// 开始执行一个配置组的队列。
    /// </summary>
    /// <exception cref="InvalidOperationException">引擎未就绪、队列为空，或已有队列在跑。</exception>
    public async Task<ExecutionSummary> RunAsync(TaskConfiguration group, int startIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(group);

        // 先确认目标窗口（MAA「开始唤醒」同款）：窗口没开时不能靠「未连接」这种干巴巴的报错，
        // 要按启动设置决定是「提示用户去开游戏」还是「自己拉起来并等窗口确认」。
        await EnsureGameWindowAsync().ConfigureAwait(true);
        EnsureRunnable();

        List<ExecutionItem> items = BuildItems(group);
        if (items.Count == 0)
        {
            throw new InvalidOperationException("队列为空：先添加任务");
        }

        if (!items.Any(i => i.Enabled))
        {
            throw new InvalidOperationException("队列里没有启用的任务");
        }

        if (!items.Any(i => i.Runnable))
        {
            throw new InvalidOperationException("队列里的任务都不支持当前设备类型（例如只支持安卓的任务在桌面版上跑）");
        }

        return await ExecuteAsync(items, startIndex, group.Name);
    }

    /// <summary>
    /// 只跑给定的一批执行项（「单次运行」用：外部从配置组挑出单个任务后传入）。
    /// 与 <see cref="RunAsync(TaskConfiguration,int)"/> 走完全相同的运行期包装
    /// （引擎检查 / 防休眠 / 前置脚本 / 通知定时器 / 汇总 / 完成后动作）。
    /// </summary>
    public async Task<ExecutionSummary> RunItemsAsync(IReadOnlyList<ExecutionItem> items)
       {
        ArgumentNullException.ThrowIfNull(items);

        await EnsureGameWindowAsync().ConfigureAwait(true);
        EnsureRunnable();

        if (items.Count == 0)
        {
            throw new InvalidOperationException("队列为空：先添加任务");
        }

        return await ExecuteAsync([.. items], 0, Strings.T("Code.QueueRunService.001", "单次运行"));
    }

    /// <summary>
    /// 任务开始前确认目标窗口（对齐 MAA「开始唤醒」）：
    /// <list type="bullet">
    /// <item>窗口已开着 → 记「找到窗口"X"」+「正在运行中…」+「最快截图耗时」，必要时补连接。</item>
    /// <item>没开且未勾「PC 客户端连接失败时尝试启动客户端」→ 记「未找到窗口"X"，请确保游戏已启动」并结束。</item>
    /// <item>没开但勾了 → 拉起客户端，**等窗口确认出现**后才继续。</item>
    /// </list>
    /// </summary>
    private async Task EnsureGameWindowAsync()
    {
        InstanceViewModel? instance = _workspace.Current;
        if (instance is null)
        {
            return;   // 没有实例：交给 EnsureRunnable 报「未连接」
        }

        LaunchService launch = _workspace.Launch;

        // 大版本更新：下载完数据后客户端会弹「客户端更新 / 请重新启动客户端」独立对话框。
        // 它是 Win32 子对话框，不出现在 Maa 的 FramePool 截图里（截图 OCR 永远看不到），
        // 所以必须在连接之前用窗口枚举处理。点「确定」会让游戏退出重启 —— 放在这里，
        // 后面的 CheckWindow 自然发现「窗口没了」→ 走现有的启动逻辑拉起新客户端 →
        // 再用**新句柄**连接，不会有 controller 绑旧 hwnd 的问题。
        await HandleClientUpdateAsync().ConfigureAwait(true);

        WindowCheckResult check = launch.CheckWindow(instance.Definition);

        if (check.Status != WindowCheckStatus.Found)
        {
            if (!_workspace.Configurations.Settings.Startup.AutoLaunchOnConnect)
            {
                string missing = string.Format(Strings.T("Code.QueueRunService.039", "未找到窗口“{0}”，请确保游戏已启动"), check.Title);
                RunnerLog(missing, LogLevel.Error);
                throw new InvalidOperationException(missing);
            }

            RunnerLog(string.Format(Strings.T("Code.QueueRunService.040", "未找到窗口“{0}”，正在尝试启动客户端…"), check.Title));
            check = await launch
                .EnsureWindowAsync(instance.Definition, message => RunnerLog(message))
                .ConfigureAwait(true);

            if (check.Status != WindowCheckStatus.Launched)
            {
                string failed = string.Format(Strings.T("Code.QueueRunService.041", "客户端启动失败：{0}"), check.Message);
                RunnerLog(failed, LogLevel.Error);
                throw new InvalidOperationException(failed);
            }
        }

        RunnerLog(string.Format(Strings.T("Code.QueueRunService.042", "找到窗口“{0}”"), check.Title));
        RunnerLog(Strings.T("Code.QueueRunService.043", "正在运行中…"));

        if (instance.State != InstanceState.Connected || instance.Engine?.Ready != true)
        {
            bool connected = await instance.ConnectForRunAsync().ConfigureAwait(true);
            if (!connected)
            {
                string failed = string.Format(Strings.T("Code.QueueRunService.044", "连接客户端失败：{0}"), instance.StatusText);
                RunnerLog(failed, LogLevel.Error);
                throw new InvalidOperationException(failed);
            }
        }

        // 真实鼠标（Seize）走屏幕坐标：窗口不在前台时点击会落到本程序自己身上，
        // 「跳过开场动画 / 点登录框」就全都点不动。连上以后统一把游戏窗口抢回前台。
        // 放后台线程：刚拉起的客户端窗口线程可能还在初始化，抢前台会阻塞，不能卡住运行流程。
        await Task.Run(() => instance.ActivateGameWindow()).ConfigureAwait(true);

        // 刚拉起的客户端：第一次会话常常绑在「动画结束/合成切换」的那一刻，抓到的是撕裂帧
        // （实测 14:01 那次截图整屏错行）。等窗口稳定后重建一次会话，代价约 3 秒。
        if (check.Status == WindowCheckStatus.Launched)
        {
            RunnerLog(Strings.T("Code.QueueRunService.049", "重建截图会话（绑定稳定后的画面）…"));
            instance.DisconnectCommand.Execute(null);
            await Task.Delay(1200).ConfigureAwait(true);
            if (!await instance.ConnectForRunAsync().ConfigureAwait(true))
            {
                string message = string.Format(Strings.T("Code.QueueRunService.044", "连接客户端失败：{0}"), instance.StatusText);
                RunnerLog(message, LogLevel.Error);
                throw new InvalidOperationException(message);
            }
        }

        ReportScreencapCost(instance);
    }

    /// <summary>
    /// 处理「客户端更新」对话框（大版本更新后客户端要求重启）。
    /// <para>
    /// 这个对话框是独立 Win32 子窗口，Maa 的截图看不到 → 只能用窗口枚举检测；
    /// 点「确定」后游戏会退出重启。最多处理 3 轮（有的版本要连更几个包），
    /// 每轮等游戏真正退出后再返回，交给 CheckWindow / LaunchService 去拉起新客户端。
    /// </para>
    /// </summary>
    private async Task HandleClientUpdateAsync()
    {
        for (int round = 1; round <= MaxClientUpdateRounds; round++)
        {
            if (!ClientUpdateDialog.TryFind(out IntPtr dialog, out string title))
            {
                return;
            }

            RunnerLog(string.Format(
                Strings.T("Code.QueueRunService.050", "检测到客户端更新弹窗（{0}），点「确定」让游戏重启（第 {1} 轮）"),
                title, round));

            if (!ClientUpdateDialog.ClickConfirm(dialog))
            {
                RunnerLog(Strings.T("Code.QueueRunService.051", "找不到「确定」按钮，无法自动处理更新弹窗；请手动点击后重试"), LogLevel.Error);
                return;
            }

            // 等游戏窗口真正消失（点确定后客户端会自己退出重启）。
            // 不能马上返回：否则 CheckWindow 还看到旧窗口，连上去绑定的是马上要死的句柄。
            bool exited = await WaitForGameExitAsync(TimeSpan.FromSeconds(ClientUpdateExitSeconds)).ConfigureAwait(true);
            if (!exited)
            {
                RunnerLog(Strings.T("Code.QueueRunService.052", "点了「确定」但游戏窗口没有退出，继续按现状尝试连接"), LogLevel.Warn);
                return;
            }

            RunnerLog(Strings.T("Code.QueueRunService.053", "游戏已退出，等待重新拉起…"));
        }

        RunnerLog(string.Format(
            Strings.T("Code.QueueRunService.054", "客户端更新弹窗连续出现 {0} 轮，已达到上限，停止处理"),
            MaxClientUpdateRounds), LogLevel.Warn);
    }

    /// <summary>轮询等待当前实例的窗口消失（游戏退出）。</summary>
    private async Task<bool> WaitForGameExitAsync(TimeSpan timeout)
    {
        InstanceViewModel? instance = _workspace.Current;
        if (instance?.Definition is null)
        {
            return false;
        }

        DateTimeOffset deadline = DateTimeOffset.Now.Add(timeout);
        while (DateTimeOffset.Now < deadline)
        {
            WindowCheckResult check = _workspace.Launch.CheckWindow(instance.Definition);
            if (check.Status != WindowCheckStatus.Found)
            {
                return true;
            }

            await Task.Delay(500).ConfigureAwait(true);
        }

        return false;
    }

    /// <summary>更新弹窗最多处理几轮（防止版本连更时死循环）。</summary>
    private const int MaxClientUpdateRounds = 3;

    /// <summary>点确定后等游戏退出的上限秒数。</summary>
    private const int ClientUpdateExitSeconds = 60;

    /// <summary>取三次截图的最小耗时（MAA 日志里那行「最快截图耗时」）。</summary>
    private void ReportScreencapCost(InstanceViewModel instance)
    {
        MaaYYSEngine? engine = instance.Engine;
        if (engine is null)
        {
            return;
        }

        long best = long.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            var watch = Stopwatch.StartNew();
            if (engine.Capture() is null)
            {
                return;
            }

            watch.Stop();
            best = Math.Min(best, watch.ElapsedMilliseconds);
        }

        if (best == long.MaxValue)
        {
            return;
        }

        string method = MaaWin32MethodNames.ScreencapName(engine.ScreencapMethod);
        RunnerLog(string.Format(Strings.T("Code.QueueRunService.045", "最快截图耗时：{0}ms（{1}）"), best, method));
    }

    /// <summary>运行日志：同时进界面日志面板与 debug/run.log。</summary>
    /// <remarks>
    /// 分类用 <c>queue</c>（普通行）而不是 <see cref="LogCategories.QueueStarted"/>：
    /// 后者在界面上是「两侧带横线的居中标题」，只有「开始执行：X」该用它；
    /// 「找到窗口 / 正在运行中 / 截图耗时」是流程消息，套标题样式会把日志切得七零八落。
    /// </remarks>
    private void RunnerLog(string message, LogLevel level = LogLevel.Info)
    {
        _workspace.Log.Write(level, "Runner", message, "queue");
        RunTrace.Write($"[{level}] {message}");
    }

    /// <summary>运行前置检查：未释放、未忙、当前实例已连且引擎就绪。</summary>
    private void EnsureRunnable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsBusy)
        {
            throw new InvalidOperationException("已有队列在运行，请先停止");
        }

        MaaYYSEngine? engine = _workspace.Current?.Engine;
        if (engine is null)
        {
            throw new InvalidOperationException("当前实例未连接：请先在实例页连接设备");
        }

        if (!engine.Ready)
        {
            throw new InvalidOperationException("引擎未就绪：请先连接设备并完成资源加载");
        }
    }

    /// <summary>运行期包装：准备执行器 → 通知定时器 → 防休眠 → 前置脚本 → 执行 → 汇总 / 收尾。</summary>
    private async Task<ExecutionSummary> ExecuteAsync(List<ExecutionItem> items, int startIndex, string groupName)
    {
        QueueExecutor executor = EnsureExecutor(_workspace.Current!.Engine!);
        _starting = true;
        OnPropertyChanged(nameof(IsBusy));

        RunSettings run = _workspace.Configurations.Settings.Run;

        // P6.3：启动运行期通知定时器（卡住超时 / 提醒间隔）
        _runStartUtc = DateTime.UtcNow;
        _lastActivityUtc = DateTime.UtcNow;
        _stuckFired = false;
        _reminderCount = 0;
        StartNotifyTimer();

        // P6.2：执行期间阻止系统休眠（长跑最容易被「睡过去」打断）
        if (run.PreventSleep && _sleepToken is null)
        {
            _sleepToken = SleepGuard.Acquire();
            if (SleepGuard.IsActive)
            {
                _workspace.Log.Debug("Runner", Strings.T("Code.QueueRunService.002", "已阻止系统休眠（队列结束后自动恢复）"), "queue");
            }
        }

        // 这行是「Default：16 项启用 / 共 29 项」这种统计口径，不是真正的新任务开始；
        // 用 queue.detail 只进日志文件，避免在界面上多出一条与「开始执行：打开游戏」重复的分隔行。
        _workspace.Log.Write(
            LogLevel.Info,
            "Runner",
            string.Format(Strings.T("Code.QueueRunService.003", "开始执行{0}：{1} 项启用 / 共 {2} 项"), groupName, items.Count(i => i.Runnable), items.Count)
                + (startIndex > 0 ? string.Format(Strings.T("Code.QueueRunService.004", "，从第 {0} 项开始"), startIndex + 1) : string.Empty),
            "queue.detail");

        Task<ExecutionSummary> task;
        try
        {
            // P6.2：前置脚本（失败只记日志，不阻断任务）
            await RunScriptAsync(run.PreScriptPath, Strings.T("Code.QueueRunService.005", "前置脚本")).ConfigureAwait(true);
            task = executor.RunAsync(items, Math.Clamp(startIndex, 0, items.Count));
        }
        catch
        {
            _starting = false;
            OnPropertyChanged(nameof(IsBusy));
            ReleaseSleepGuard();
            throw;
        }

        _ = task.ContinueWith(
            t => LogSummary(groupName, t),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        _ = task.ContinueWith(
            _ =>
            {
                _starting = false;
                OnPropertyChanged(nameof(IsBusy));
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        _ = task.ContinueWith(
            t => FinishRun(run, groupName, t),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return await task.ConfigureAwait(true);
    }

    /// <summary>停止整个队列。返回 false 表示当前没在跑。</summary>
    public bool Stop() => _executor?.Stop() ?? false;

    /// <summary>暂停：中止当前任务并记住下标。</summary>
    public bool Pause() => _executor?.Pause() ?? false;

    /// <summary>从暂停点继续；返回 null 表示当前不是暂停态。</summary>
    public Task<ExecutionSummary>? Resume() => _executor?.Resume();

    /// <summary>取（或重建）执行器：引擎换了（切实例/重连）必须换宿主。</summary>
    private QueueExecutor EnsureExecutor(MaaYYSEngine engine)
    {
        ExecutionOptions options = _optionsOverride ?? ExecutionOptions.FromRunSettings(_workspace.Configurations.Settings.Run);
        string signature = Signature(options);

        if (_executor is not null && ReferenceEquals(_engine, engine) && string.Equals(signature, _executorSignature, StringComparison.Ordinal))
        {
            return _executor;
        }

        DisposeExecutor();
        _engine = engine;
        _executorSignature = signature;
        _host = new MaaEngineExecutionHost(engine);
        _executor = new QueueExecutor(_host, options);
        _executor.ItemStatusChanged += OnItemStatusChanged;
        _executor.StateChanged += OnExecutorStateChanged;
        return _executor;
    }

    private void DisposeExecutor()
    {
        if (_executor is not null)
        {
            _executor.ItemStatusChanged -= OnItemStatusChanged;
            _executor.StateChanged -= OnExecutorStateChanged;
            _executor.Dispose();
            _executor = null;
        }

        _host?.Dispose();
        _host = null;
        _engine = null;
        _executorSignature = null;
    }

    private void OnItemStatusChanged(object? sender, QueueItemStatusChangedEventArgs e)
    {
        // P6.3：任何任务状态变化都算「有进展」，刷新卡住计时并解除已触发的卡住提示
        _lastActivityUtc = DateTime.UtcNow;
        _stuckFired = false;

        LogItem(e);
        ItemStatusChanged?.Invoke(this, e);
    }

    /// <summary>现场截图写到 <c>debug/frames/</c>（保留最近 20 张）。</summary>
    private void SaveFrame(string kind, string taskName)
    {
        try
        {
            MaaYYS.Engine.Devices.FrameData? frame = _engine?.CaptureFrame();
            if (frame is null)
            {
                return;
            }

            string dir = Path.Combine(AppContext.BaseDirectory, "debug", "frames");
            Directory.CreateDirectory(dir);
            string safe = string.Concat(taskName.Split(Path.GetInvalidFileNameChars()));
            string path = Path.Combine(dir, $"{DateTime.Now:MMdd-HHmmss}-{kind}-{safe}.png");

            System.Windows.Media.Imaging.BitmapSource bitmap = FrameBitmapConverter.ToBitmap(frame);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path))
            {
                encoder.Save(stream);
            }

            RunTrace.Write($"[frame] {path}");

            string[] old = Directory.GetFiles(dir, "*.png");
            if (old.Length > 20)
            {
                foreach (string file in old.OrderBy(File.GetLastWriteTimeUtc).Take(old.Length - 20))
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // 截图是诊断用途，失败不影响运行
        }
    }

    /// <summary>队列项的运行态变化 → 日志。</summary>
    /// <remarks>
    /// 界面日志只留 MAA 那三行结构：开始执行分隔行、框架自己的流程消息、
    /// 每项一条「完成任务 / 任务出错」。跳过项**不写界面日志**（一屏十几个「已禁用，跳过」
    /// 会把真正在跑的东西冲掉），但仍落 <c>debug/run.log</c> 留证据。
    /// </remarks>
    private void LogItem(QueueItemStatusChangedEventArgs e)
    {
        string name = string.IsNullOrWhiteSpace(e.Item.DisplayName) ? e.Item.Entry : e.Item.DisplayName;
        string elapsed = e.Run?.Duration is { } span ? FormatElapsed(span) : string.Empty;
        string duration = elapsed.Length == 0 ? string.Empty : string.Format(Strings.T("Code.QueueRunService.048", "(用时 {0})"), elapsed);

        // 留证据：任务开始与失败各截一张（识别「不命中」和「截到旧画面」在日志里长得一样）
        if (e.Status is TaskRunStatus.Running or TaskRunStatus.Failed)
        {
            SaveFrame(e.Status == TaskRunStatus.Failed ? "fail" : "start", name);
        }

        // 落盘一份：无人值守跑完只看 UI 会丢证据
        if (e.Status is not TaskRunStatus.Running)
        {
            RunTrace.Write($"[{e.Status}] {name}{(elapsed.Length == 0 ? string.Empty : " " + elapsed)}{(string.IsNullOrWhiteSpace(e.Message) ? string.Empty : " · " + e.Message)}");
        }

        switch (e.Status)
        {
            case TaskRunStatus.Running:
                // Info 而不是 Debug：这是用户最关心的「现在在跑哪个任务」，
                // 一键长草页右侧的运行日志只收 Info 及以上，降到 Debug 就看不见了。
                _workspace.Log.Info("Runner", string.Format(Strings.T("Code.QueueRunService.006", "开始执行：{0}"), name), LogCategories.QueueStarted);
                break;
            case TaskRunStatus.Done:
                _workspace.Log.Info("Runner", Join(name, duration, Strings.T("Code.QueueRunService.007", "完成任务: {0} {1}")), "queue");
                break;
            case TaskRunStatus.Failed:
                _workspace.Log.Error(
                    "Runner",
                    string.Format(Strings.T("Code.QueueRunService.037", "任务出错: {0} {1}"), name, duration)
                        + (string.IsNullOrWhiteSpace(e.Message) ? string.Empty : $" · {e.Message}"),
                    "queue");
                break;
            case TaskRunStatus.Skipped:
                // 界面不显示（见方法注释）；RunTrace 上面已落盘
                break;
            case TaskRunStatus.Stopped:
                _workspace.Log.Warn("Runner", string.Format(Strings.T("Code.QueueRunService.008", "已停止：{0}"), name), "queue");
                break;
        }
    }

    /// <summary>把 <see cref="TimeSpan"/> 写成 MAA 那种 <c>0h 0m 2s</c>。</summary>
    private static string FormatElapsed(TimeSpan span)
    {
        long hours = (long)span.TotalHours;
        return string.Format("{0}h {1}m {2}s", hours, span.Minutes, span.Seconds);
    }

    /// <summary>按模板拼「名字 + 用时」，用时为空时收掉多余空格（避免「完成任务: 打开游戏 」）。</summary>
    private static string Join(string name, string duration, string template)
        => string.Format(template, name, duration).TrimEnd();

    /// <summary>整轮汇总（成功/失败/跳过 + 结束原因）。</summary>
    /// <remarks>
    /// 分类用 <c>queue.detail</c> 而不是 <c>queue</c>：这条是写给日志文件的技术账
    /// （带 ExecutionOutcome 英文枚举），界面上那一份由 TasksViewModel 的
    /// <see cref="RunSummaryText"/> 汇总负责，两个都显示会把结束信息说两遍。
    /// </remarks>
    private void LogSummary(string groupName, Task<ExecutionSummary> task)
    {
        try
        {
            ExecutionSummary summary = task.Result;
            LogLevel level = summary.Failed > 0 ? LogLevel.Warn : LogLevel.Info;
            _workspace.Log.Write(
                level,
                "Runner",
                string.Format(Strings.T("Code.QueueRunService.009", "{0}结束：{1} · 成功 {2} · 失败 {3} · 跳过 {4}"), groupName, summary.Outcome, summary.Succeeded, summary.Failed, summary.Skipped)
                    + (string.IsNullOrWhiteSpace(summary.Message) ? string.Empty : $" · {summary.Message}"),
                "queue.detail");
        }
        catch (AggregateException ex)
        {
            _workspace.Log.Error("Runner", string.Format(Strings.T("Code.QueueRunService.010", "{0}执行异常：{1}"), groupName, ex.InnerException?.Message ?? ex.Message), "queue");
        }
    }

    private void OnExecutorStateChanged(object? sender, ExecutionState state)
    {
        // 跑任务期间停掉预览采集泵：两者共用同一个控制器抓图，并发 screencap 会让
        // 任务侧拿到旧画面/空白帧（表现就是识别全不命中）
        PreviewSuspension.RunActive = state is ExecutionState.Running or ExecutionState.Paused or ExecutionState.Stopping;

        switch (state)
        {
            case ExecutionState.Paused:
                _workspace.Log.Warn("Runner", Strings.T("Code.QueueRunService.011", "队列已暂停（继续时从当前任务重跑）"), "queue");
                break;
            case ExecutionState.Stopping:
                _workspace.Log.Info("Runner", Strings.T("Code.QueueRunService.012", "正在停止队列…"), "queue");
                break;
            case ExecutionState.Idle:
                _workspace.Log.Debug("Runner", Strings.T("Code.QueueRunService.013", "队列回到空闲"), "queue");
                break;
        }

        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsBusy));
        StateChanged?.Invoke(this, state);
    }

    // ---- P6.2 运行设置相关 ----

    private static string Signature(ExecutionOptions options)
        => $"{options.StallTimeoutSeconds}|{options.MaxRetries}|{options.RetryDelayMs}|{options.StopOnFailure}|{options.MaxDurationSeconds}";

    private void ReleaseSleepGuard()
    {
        _sleepToken?.Dispose();
        _sleepToken = null;
    }

    /// <summary>跑完一轮后的收尾：停通知定时器 → 后置脚本 → 释放防休眠 → 通知 → 完成后动作。</summary>
    private void FinishRun(RunSettings run, string groupName, Task<ExecutionSummary> task)
    {
        StopNotifyTimer();

        if (!string.IsNullOrWhiteSpace(run.PostScriptPath))
        {
            try
            {
                RunScriptAsync(run.PostScriptPath, Strings.T("Code.QueueRunService.014", "后置脚本")).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _workspace.Log.Error("Runner", string.Format(Strings.T("Code.QueueRunService.015", "后置脚本执行异常：{0}"), ex.Message), "queue");
            }
        }

        ReleaseSleepGuard();

        ExecutionOutcome outcome;
        int failed;
        try
        {
            ExecutionSummary summary = task.Result;
            outcome = summary.Outcome;
            failed = summary.Failed;
        }
        catch
        {
            return;   // 异常已由 LogSummary 记过，不触发动作
        }

        // P6.3：按结果发通知（应用内 Toast + 外部 Webhook），失败只记日志不阻断
        NotifyFinish(groupName, outcome, failed);

        // 只有「正常跑完」才执行动作：失败 / 停止 / 暂停都不算
        if (outcome == ExecutionOutcome.Completed && !string.Equals(run.AfterCompletion, "none", StringComparison.Ordinal))
        {
            ApplyAfterCompletion(run.AfterCompletion);
        }
    }

    // ---- P6.3 运行期通知（卡住超时 / 提醒间隔 / 完成失败） ----

    private void StartNotifyTimer()
    {
        if (_notifier is null)
        {
            return;
        }

        _notifyTimer ??= new Timer(_ => NotifyTick(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    private void StopNotifyTimer()
    {
        _notifyTimer?.Dispose();
        _notifyTimer = null;
    }

    private void NotifyTick()
    {
        if (_notifier is null)
        {
            return;
        }

        // 只在真正运行期间判断（暂停/停止/空闲都不算）
        if (State != ExecutionState.Running)
        {
            return;
        }

        NotificationSettings notify = _workspace.Configurations.Settings.Notification;
        DateTime now = DateTime.UtcNow;

        // 卡住超时：超过设定时长没有任何任务状态变化
        if (notify.StuckTimeoutSeconds > 0 && !_stuckFired)
        {
            double idle = (now - _lastActivityUtc).TotalSeconds;
            if (idle >= notify.StuckTimeoutSeconds)
            {
                _stuckFired = true;
                FireNotify(NotificationTrigger.Stuck, Strings.T("Code.QueueRunService.016", "任务可能卡住了"), string.Format(Strings.T("Code.QueueRunService.017", "已 {0:F0} 秒无任何任务进展，请检查游戏是否失去响应。"), idle));
            }
        }

        // 提醒间隔：每 N 分钟提示一次仍在运行（仅应用内 Toast，不发外部）
        if (notify.ReminderIntervalMinutes > 0)
        {
            double elapsedMin = (now - _runStartUtc).TotalMinutes;
            if (elapsedMin >= (double)(_reminderCount + 1) * notify.ReminderIntervalMinutes)
            {
                _reminderCount++;
                int minutes = (int)elapsedMin;
                FireNotify(NotificationTrigger.Test, Strings.T("Code.QueueRunService.018", "队列仍在运行"), string.Format(Strings.T("Code.QueueRunService.019", "已连续运行约 {0} 分钟。"), minutes), sendExternal: false);
            }
        }
    }

    private void NotifyFinish(string groupName, ExecutionOutcome outcome, int failed)
    {
        if (_notifier is null)
        {
            return;
        }

        string name = string.IsNullOrWhiteSpace(groupName) ? Strings.T("Code.QueueRunService.039", "未命名配置组") : groupName;
        if (outcome == ExecutionOutcome.Completed)
        {
            FireNotify(NotificationTrigger.Completed, Strings.T("Code.QueueRunService.040", "队列完成"), string.Format(Strings.T("Code.QueueRunService.041", "配置组「{0}」已正常跑完。"), name));
        }
        else if (failed > 0 || outcome == ExecutionOutcome.Failed)
        {
            FireNotify(NotificationTrigger.Failed, Strings.T("Code.QueueRunService.042", "队列失败"), string.Format(Strings.T("Code.QueueRunService.043", "配置组「{0}」有 {1} 个任务失败（{2}）。"), name, failed, outcome));
        }
    }

    /// <summary>异步发通知但吞掉异常：收尾在引擎线程，通知失败绝不能反噬队列。</summary>
    private void FireNotify(NotificationTrigger trigger, string title, string message, bool sendExternal = true)
    {
        if (_notifier is null)
        {
            return;
        }

        _notifier.NotifyAsync(trigger, title, message, sendExternal).ContinueWith(
            t =>
            {
                if (t.Exception is { } ex)
                {
                    _workspace.Log.Error("Notify", string.Format(Strings.T("Code.QueueRunService.044", "通知异常：{0}"), ex.InnerException?.Message ?? ex.Message), "notify");
                }
            },
            TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>
    /// 整轮正常跑完后执行「完成后动作」。停止 / 暂停是用户主动打断，不触发 ——
    /// 否则按了停止反而退出程序。
    /// </summary>
    private void ApplyAfterCompletion(string kind)
    {
        _workspace.Log.Info("Runner", string.Format(Strings.T("Code.QueueRunService.045", "整轮完成：按设置执行完成后动作「{0}」"), Describe(kind)), "queue");

        void Dispatch(Action action)
        {
            Application? app = Application.Current;
            if (app is null)
            {
                action();
                return;
            }

            app.Dispatcher.BeginInvoke(action);
        }

        if (string.Equals(kind, "exit", StringComparison.Ordinal))
        {
            Dispatch(() => Application.Current?.Shutdown());
            return;
        }

        if (string.Equals(kind, "shutdown", StringComparison.Ordinal))
        {
            try
            {
                var psi = new ProcessStartInfo("shutdown", "/s /t 60")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                };
                Process.Start(psi)?.Dispose();
                _workspace.Log.Warn("Runner", "已发出关机命令：60 秒倒计时，取消请执行 shutdown /a", "queue");
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _workspace.Log.Error("Runner", string.Format(Strings.T("Code.QueueRunService.027", "关机命令执行失败：{0}"), ex.Message), "queue");
            }
        }
    }

    private static string Describe(string kind) => kind switch
    {
        "exit" => Strings.T("Code.QueueRunService.028", "退出程序"),
        "shutdown" => Strings.T("Code.QueueRunService.029", "关机"),
        _ => Strings.T("Code.QueueRunService.030", "无动作"),
    };

    /// <summary>
    /// 执行前后置脚本（.bat / .cmd / .exe）。失败与超时只记日志：
    /// 用户脚本不该成为任务本身的阻断点。
    /// </summary>
    private async Task RunScriptAsync(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string full = Environment.ExpandEnvironmentVariables(path.Trim());
        if (!File.Exists(full))
        {
            _workspace.Log.Warn("Runner", string.Format(Strings.T("Code.QueueRunService.031", "{0}不存在，已跳过：{1}"), label, full), "script");
            return;
        }

        _workspace.Log.Info("Runner", string.Format(Strings.T("Code.QueueRunService.032", "开始执行{0}：{1}"), label, full), "script");
        (int exitCode, bool timedOut, string? error) = await Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", $"/c \"{full}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(full) ?? string.Empty,
                };

                using Process? process = Process.Start(psi);
                if (process is null)
                {
                    return (0, false, Strings.T("Code.QueueRunService.033", "进程未能启动"));
                }

                bool exited = process.WaitForExit((int)ScriptTimeout.TotalMilliseconds);
                return (exited ? process.ExitCode : 0, !exited, (string?)null);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
            {
                return (0, false, ex.Message);
            }
        }).ConfigureAwait(false);

        if (error is not null)
        {
            _workspace.Log.Error("Runner", string.Format(Strings.T("Code.QueueRunService.034", "{0}启动失败：{1}"), label, error), "script");
        }
        else if (timedOut)
        {
            _workspace.Log.Warn("Runner", string.Format(Strings.T("Code.QueueRunService.035", "{0}超过 {1:F0} 秒未结束，已放弃等待"), label, ScriptTimeout.TotalSeconds), "script");
        }
        else
        {
            _workspace.Log.Info("Runner", string.Format(Strings.T("Code.QueueRunService.036", "{0}结束（退出码 {1}）"), label, exitCode), "script");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopNotifyTimer();
        ReleaseSleepGuard();
        DisposeExecutor();
    }
}
