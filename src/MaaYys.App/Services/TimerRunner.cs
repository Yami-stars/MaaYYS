using MaaYys.Engine.Config;
using MaaYys.Engine.Execution;
using MaaYys.Engine.Logging;
using MaaYys.Engine.Scheduling;
using MaaYys.Engine.Localization;

namespace MaaYys.App.Services;

/// <summary>一条定时计划的运行时消息（定时页展示用）。</summary>
public sealed class TimerRunEventArgs(TimerEntry entry, string message, bool fired) : EventArgs
{
    public TimerEntry Entry { get; } = entry;

    public string Message { get; } = message;

    /// <summary>是否真的启动了队列（false = 被跳过 / 失败）。</summary>
    public bool Fired { get; } = fired;
}

/// <summary>
/// 定时任务执行器（P5.4）：把 <see cref="TimerScheduler"/> 的到点事件接到
/// <see cref="QueueRunService"/>，并在「已有队列在跑」时按 <c>force_start</c> 决定抢占还是跳过。
/// <para>
/// 生命周期跟着 workspace：页面没打开也照常到点触发；窗口关闭时由 <see cref="Stop"/> 收尾。
/// </para>
/// </summary>
public sealed class TimerRunner : IDisposable
{
    /// <summary>强制定时启动时，等待旧队列停下的最长时间。</summary>
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(30);

    private readonly InstanceWorkspace _workspace;
    private readonly TimerScheduler _scheduler;
    private readonly SynchronizationContext _uiContext;
    private bool _disposed;

    /// <summary>「定时前唤醒」用的防休眠令牌：到点前 5 分钟持有，过点即释放。</summary>
    private IDisposable? _wakeToken;

    public TimerRunner(InstanceWorkspace workspace, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _workspace = workspace;
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _scheduler = new TimerScheduler(() => workspace.Configurations.Timers, clock);
        _scheduler.Fired += OnFired;
        _scheduler.Ticked += OnTicked;
    }

    /// <summary>每次检查结束（定时页刷新「下次触发」）。</summary>
    public event EventHandler? Ticked;

    /// <summary>定时触发结果（启动 / 跳过 / 失败）。</summary>
    public event EventHandler<TimerRunEventArgs>? Reported;

    /// <summary>最近一条消息（定时页顶部提示）。</summary>
    public string LastMessage { get; private set; } = string.Empty;

    public bool Running => _scheduler.Running;

    /// <summary>
    /// 开始轮询（重复调用无副作用）。轮询间隔取「运行设置」（P6.2 之前写死 20 秒）。
    /// </summary>
    public void Start()
    {
        _scheduler.Start(TimeSpan.FromSeconds(Math.Clamp(_workspace.Configurations.Settings.Run.TimerPollSeconds, 5, 600)));
        IntervalSeconds = CurrentIntervalSeconds();
    }

    /// <summary>当前生效的轮询间隔（界面显示 / 设置变更比对用）。</summary>
    public int IntervalSeconds { get; private set; } = 20;

    private int CurrentIntervalSeconds()
        => Math.Clamp(_workspace.Configurations.Settings.Run.TimerPollSeconds, 5, 600);

    /// <summary>
    /// 设置页改了轮询间隔后调用：正在跑就按新间隔重启调度器，没跑就只记下新值。
    /// </summary>
    public bool ApplyInterval()
    {
        int expected = CurrentIntervalSeconds();
        if (expected == IntervalSeconds || !Running)
        {
            IntervalSeconds = expected;
            return false;
        }

        _scheduler.Stop();
        Start();
        return true;
    }

    public void Stop()
    {
        _scheduler.Stop();
        ReleaseWake();
    }

    /// <summary>立即检查一次（「立即检查」按钮 / 测试用）。</summary>
    public IReadOnlyList<TimerEntry> PollNow() => _scheduler.Poll();

    /// <summary>
    /// 手动试跑一条计划（不等时间到），走与到点触发完全相同的路径。
    /// </summary>
    public Task TryRunNowAsync(TimerEntry entry) => ExecuteAsync(entry, DateTimeOffset.Now);

    private void OnFired(object? sender, TimerFiredEventArgs e)
    {
        // 调度器跑在线程池线程上，而 MarkTimerFired / SetCurrent 都会触发
        // Configurations.Changed —— 那边挂着任务页的 ObservableCollection，必须从 UI 线程改。
        // 之前直接在这里跑，配置组的确切过去了，任务页却没刷新（异常被调度器的 catch 吞掉）。
        _uiContext.Post(_ =>
        {
            // 写 last_fired：重启后同一分钟不会补触发
            try
            {
                _workspace.Configurations.MarkTimerFired(e.Entry.Id, TimerRules.MinuteKey(e.When));
            }
            catch
            {
                // 落盘失败不该阻断本次触发
            }

            _ = ExecuteAsync(e.Entry, e.When);
        }, null);
    }

    private async Task ExecuteAsync(TimerEntry entry, DateTimeOffset when)
    {
        string label = string.IsNullOrWhiteSpace(entry.Label) ? $"{entry.Hour:00}:{entry.Minute:00}" : entry.Label!;

        TaskConfiguration? group = _workspace.Configurations.Find(entry.Configuration);
        if (group is null)
        {
            Report(entry, string.Format(Strings.T("Code.TimerRunner.001", "「{0}」绑定的配置组「{1}」不存在，已跳过"), label, entry.Configuration), fired: false, level: LogLevel.Warn);
            return;
        }

        // 「定时执行前发送系统通知」：应用内轻提示（外部推送由「通知设置」单独决定发不发）
        if (_workspace.Configurations.Settings.ScheduledRun.NotifyBeforeStart)
        {
            _workspace.Notifier.ShowToast(
                Strings.T("Code.TimerRunner.008", "定时执行"),
                string.Format(
                    Strings.T("Code.TimerRunner.009", "「{0}」已到点，开始运行配置组「{1}」（{2:HH:mm}）"),
                    label, group.Name, when));
        }

        QueueRunService runner = _workspace.Runner;
        if (runner.IsBusy)
        {
            if (!entry.ForceStart)
            {
                Report(entry, string.Format(Strings.T("Code.TimerRunner.002", "「{0}」到点，但已有队列在运行，已跳过（未开启强制定时启动）"), label), fired: false, level: LogLevel.Warn);
                return;
            }

            Report(entry, string.Format(Strings.T("Code.TimerRunner.003", "「{0}」到点，正在停止当前队列以强制定时启动…"), label), fired: false, level: LogLevel.Warn);
            runner.Stop();
            if (!await WaitIdleAsync().ConfigureAwait(false))
            {
                Report(entry, string.Format(Strings.T("Code.TimerRunner.004", "「{0}」强制启动失败：旧队列 30 秒内未能停止"), label), fired: false, level: LogLevel.Error);
                return;
            }
        }

        // 定时执行的核心：到点把「当前配置组」切换到本时段设定的那个，
        // 任务列表 / 设置页跟着换，用户看到的状态就是这次要跑的配置
        if (_workspace.Configurations.Settings.ScheduledRun.CustomConfiguration
            && !string.Equals(_workspace.Configurations.Current, group.Name, StringComparison.Ordinal)
            && _workspace.Configurations.SetCurrent(group.Name))
        {
            _workspace.Log.Info(
                "Timer",
                string.Format(
                    Strings.T("Code.TimerRunner.012", "「{0}」到点，已自动切换到配置组「{1}」"),
                    label, group.Name),
                "timer");
        }

        try
        {
            Task<ExecutionSummary> task = runner.RunAsync(group);
            Report(entry, string.Format(Strings.T("Code.TimerRunner.005", "「{0}」已启动配置组「{1}」（{2:HH:mm:ss}）"), label, group.Name, when), fired: true, level: LogLevel.Info);

            ExecutionSummary summary = await task.ConfigureAwait(false);
            Report(
                entry,
                string.Format(Strings.T("Code.TimerRunner.006", "「{0}」结束：{1} · 成功 {2} · 失败 {3} · 跳过 {4}"), label, summary.Outcome, summary.Succeeded, summary.Failed, summary.Skipped),
                fired: true, level: summary.Failed > 0 ? LogLevel.Error : LogLevel.Info);
        }
        catch (Exception ex)
        {
            Report(entry, string.Format(Strings.T("Code.TimerRunner.007", "「{0}」启动失败：{1}"), label, ex.Message), fired: false, level: LogLevel.Warn);
        }
    }

    private async Task<bool> WaitIdleAsync()
    {
        DateTime deadline = DateTime.UtcNow + StopWait;
        while (DateTime.UtcNow < deadline)
        {
            if (!_workspace.Runner.IsBusy)
            {
                return true;
            }

            await Task.Delay(200).ConfigureAwait(false);
        }

        return !_workspace.Runner.IsBusy;
    }

    private void OnTicked(object? sender, EventArgs e)
    {
        // 同理：防休眠令牌与界面刷新都挪回 UI 线程
        _uiContext.Post(_ =>
        {
            UpdateWakeWindow();
            Ticked?.Invoke(this, EventArgs.Empty);
        }, null);
    }

    /// <summary>
    /// 「定时启动前尝试唤醒计算机」：到点前 5 分钟开始阻止系统进入睡眠，过点就放开。
    /// <para>
    /// 没有走「注册 Windows 计划任务」那条路（要管理员权限，卸载/关开关还得清理计划任务）；
    /// 用进程内的防休眠令牌，效果是「不会在等待期间睡过去」。已经睡着的机器仍然叫不醒 ——
    /// 这一点在界面提示里写清楚了。
    /// </para>
    /// </summary>
    private void UpdateWakeWindow()
    {
        if (!_workspace.Configurations.Settings.ScheduledRun.WakeBeforeStart)
        {
            ReleaseWake();
            return;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        TimeSpan window = TimeSpan.FromMinutes(5);
        bool soon = _workspace.Configurations.Timers
            .Where(entry => entry.Enabled)
            .Select(entry => TimerRules.NextOccurrence(entry, now))
            .Any(next => next is { } at && at - now <= window);

        if (soon)
        {
            if (_wakeToken is null)
            {
                _wakeToken = SleepGuard.Acquire();
                _workspace.Log.Info("Timer", Strings.T("Code.TimerRunner.010", "定时即将到点，已阻止系统休眠"), "timer");
            }
        }
        else
        {
            ReleaseWake();
        }
    }

    private void ReleaseWake()
    {
        if (_wakeToken is null)
        {
            return;
        }

        _wakeToken.Dispose();
        _wakeToken = null;
        _workspace.Log.Info("Timer", Strings.T("Code.TimerRunner.011", "已解除定时前的防休眠"), "timer");
    }

    private void Report(TimerEntry entry, string message, bool fired, LogLevel level)
    {
        LastMessage = message;

        // P5.5 / D3：级别由调用点显式给出，不再从中文正文里找「失败」二字 ——
        // 文案翻成英文后那种判定会静默失效。
        _workspace.Log.Write(level, "Timer", message, "timer", $"id={entry.Id}");

        Post(() => Reported?.Invoke(this, new TimerRunEventArgs(entry, message, fired)));
    }

    private void Post(Action action)
    {
        if (SynchronizationContext.Current == _uiContext)
        {
            action();
            return;
        }

        _uiContext.Post(_ => action(), null);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _scheduler.Fired -= OnFired;
        _scheduler.Ticked -= OnTicked;
        _scheduler.Dispose();
    }
}
