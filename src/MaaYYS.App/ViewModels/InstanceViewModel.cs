using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MaaYYS.App.Services;
using MaaYYS.Engine;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Devices;
using MaaYYS.Engine.Logging;
using MaaYYS.Engine.Resources;
using MaaYYS.Engine.Session;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.ViewModels;

/// <summary>实例连接状态（标签条圆点着色依据）。</summary>
public enum InstanceState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Error = 3,
}

/// <summary>
/// 一个实例标签页的运行态宿主（P2.4）：持有该实例自己的引擎会话与帧采集泵。
/// 多开约束：
/// - 实例之间**互不复用** engine（句柄/资源/任务器都独立），但同一台设备只允许一个实例连接（<see cref="DeviceLease"/>）；
/// - 只有「当前激活标签」跑预览采集泵，切到后台的标签保持连接、停止抓帧，避免多实例抢 CPU。
/// </summary>
public sealed class InstanceViewModel : ViewModelBase, IDisposable
{
    private readonly InstanceStore _store;
    private readonly ResourceProvider? _resources;
    private readonly SynchronizationContext _uiContext;
    private readonly ILogSink? _logSink;
    private readonly LogOptions? _logOptions;
    private MaaYYSEngine? _engine;
    private FramePump? _pump;
    private PreviewBitmap? _preview;
    private IDisposable? _frameSubscription;
    private string? _leasedKey;
    private bool _isActive;
    private bool _disposed;

    /// <summary>最近一帧（P5.5 截图卡片来源）：只在帧回调里换引用，错误日志需要时才做缩放。</summary>
    private FrameData? _latestFrame;

    /// <summary>已连接的游戏窗口句柄：用于运行期巡检「幽灵化」（见 GameWindowVisibility）。</summary>
    private IntPtr _windowHandle;

    private DispatcherTimer? _ghostWatch;

    /// <summary>前置程序启动（P6.2）：未找到窗口时按启动设置拉起游戏再等。</summary>
    private readonly LaunchService? _launch;

    /// <summary>
    /// 是否需要真实鼠标（登录框是 WebView 子窗口，SendMessage 穿不进去）。
    /// 由工作区按「账号管理是否配置了账号」提供。
    /// </summary>
    private readonly Func<bool>? _needsRealLoginInput;

    /// <summary>本次连接用的是真实鼠标（Seize），需要把游戏窗口抢到前台。</summary>
    private bool _usesRealMouse;

    public InstanceViewModel(
        InstanceDefinition definition,
        InstanceStore store,
        SynchronizationContext uiContext,
        ResourceProvider? resources = null,
        ILogSink? log = null,
        LogOptions? logOptions = null,
        LaunchService? launch = null,
        Func<bool>? needsRealLoginInput = null)
    {
        Definition = definition;
        _store = store;
        _uiContext = uiContext;
        _resources = resources;
        _logSink = log;
        _logOptions = logOptions;
        _launch = launch;
        _needsRealLoginInput = needsRealLoginInput;

        ConnectCommand = new RelayCommand(_ => _ = ConnectAsync(), _ => !IsBusy && State != InstanceState.Connected);
        DisconnectCommand = new RelayCommand(_ => Disconnect(), _ => State == InstanceState.Connected);
        SaveScreenshotCommand = new RelayCommand(_ => SaveScreenshot(), _ => State == InstanceState.Connected);

        // 主窗口最小化 / 失焦时停掉预览采集（省 CPU，避免恢复窗口时卡顿）
        PreviewSuspension.Changed += OnPreviewSuspensionChanged;
    }

    /// <summary>配置快照（就是清单里的对象，字段变更后调 <see cref="NotifyDefinitionChanged"/>）。</summary>
    public InstanceDefinition Definition { get; }

    /// <summary>
    /// 任务运行前的连接入口：游戏窗口刚被拉起时，队列要能自己建立连接再投递任务。
    /// 连不上返回 false（原因已写进 <see cref="StatusText"/> 与连接日志）。
    /// </summary>
    public async Task<bool> ConnectForRunAsync()
    {
        if (State == InstanceState.Connected && Engine?.Ready == true)
        {
            return true;
        }

        await ConnectAsync().ConfigureAwait(true);
        return State == InstanceState.Connected && Engine?.Ready == true;
    }

    public string Id => Definition.Id;

    public string DisplayName => Definition.Name;

    public string DeviceSummary => Definition.DeviceSummary;

    /// <summary>标签条副标题：已连接时给实时帧率，否则给配置摘要。</summary>
    public string TabSubtitle => State == InstanceState.Connected
        ? string.Format(Strings.T("Code.InstanceViewModel.019", "已连接 · {0:F0}fps"), ActualFps)
        : Definition.DeviceSummary;

    // ---- 运行态 ----

    private InstanceState _state = InstanceState.Disconnected;
    private string _resourceStatus = Strings.T("Code.InstanceViewModel.001", "未加载资源");
    private bool _isResourceLoading;

    /// <summary>
    /// 资源链是否正在加载 / 切换（D3）。给代码判断用：以前靠状态文案以「正在加载…」
    /// 开头来猜，一旦文案翻成英文就会失效。
    /// </summary>
    public bool IsResourceLoading
    {
        get => _isResourceLoading;
        private set => SetProperty(ref _isResourceLoading, value);
    }

    /// <summary>资源加载状态文案（连接后按实例配置的资源集加载；失败不影响预览）。</summary>
    public string ResourceStatus
    {
        get => _resourceStatus;
        private set => SetProperty(ref _resourceStatus, value);
    }

    /// <summary>统一设置状态文案，并同步结构化加载标记（D3）。</summary>
    private void SetResourceStatus(string status, bool loading = false)
    {
        IsResourceLoading = loading;
        if (SetProperty(ref _resourceStatus, status))
        {
            OnPropertyChanged(nameof(ResourceStatus));
        }
    }

    /// <summary>当前已加载的资源集（未加载为 null）。</summary>
    public ResourceChain? ActiveResource { get; private set; }

    public InstanceState State
    {
        get => _state;
        private set
        {
            if (!SetProperty(ref _state, value))
            {
                return;
            }

            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(TabSubtitle));
            (ConnectCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (DisconnectCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (SaveScreenshotCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public string StateText => State switch
    {
        InstanceState.Connecting => Strings.T("Code.InstanceViewModel.020", "连接中"),
        InstanceState.Connected => Strings.T("Code.InstanceViewModel.021", "已连接"),
        InstanceState.Error => Strings.T("Code.InstanceViewModel.022", "异常"),
        _ => Strings.T("Code.InstanceViewModel.002", "未连接"),
    };

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                (ConnectCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    private string _statusText = Strings.T("Code.InstanceViewModel.002", "未连接");
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private string _diagnostic = string.Empty;
    public string Diagnostic
    {
        get => _diagnostic;
        private set => SetProperty(ref _diagnostic, value);
    }

    /// <summary>
    /// 最近一帧是否「真的在出画面」。游戏刚启动时截图会话常常先给全黑帧、甚至卡在整屏纯白/纯色
    /// 的空白帧上（此时所有识别必然失败），所以启动流程要等它出内容再投递任务。
    /// </summary>
    public bool HasLiveFrame => _latestFrame is { } frame && frame.NonBlackRatio > 0.05 && !IsFlatFrame(frame);

    /// <summary>
    /// 整屏几乎同色、或几乎没有明暗起伏（纯白/纯黑/深灰底）：
    /// 截图会话还没拿到真实画面。游戏启动初期常给出「亮度 50 上下、std 不到 2」的近黑帧，
    /// 这种帧 NonBlackRatio 已经过线、同色比例也未必到 90%，只有方差能识别出来。
    /// </summary>
    private static bool IsFlatFrame(FrameData frame)
    {
        byte[] pixels = frame.Pixels;
        if (pixels.Length < 3)
        {
            return true;
        }

        int stride = frame.Stride;
        int stepY = Math.Max(1, frame.Height / 40);
        int stepX = Math.Max(1, frame.Width / 40);
        int total = 0;
        int same = 0;
        byte r0 = pixels[0];
        byte g0 = pixels[1];
        byte b0 = pixels[2];

        // 灰度均值与平方和，用来算标准差
        double sum = 0;
        double sumSq = 0;

        for (int y = 0; y < frame.Height; y += stepY)
        {
            for (int x = 0; x < frame.Width; x += stepX)
            {
                int index = (y * stride) + (x * frame.Channels);
                if (index + 2 >= pixels.Length)
                {
                    continue;
                }

                total++;
                if (Math.Abs(pixels[index] - r0) < 6 &&
                    Math.Abs(pixels[index + 1] - g0) < 6 &&
                    Math.Abs(pixels[index + 2] - b0) < 6)
                {
                    same++;
                }

                // 亮度按 ITU-R BT.601 加权
                double luma = (0.299 * pixels[index]) + (0.587 * pixels[index + 1]) + (0.114 * pixels[index + 2]);
                sum += luma;
                sumSq += luma * luma;
            }
        }

        if (total == 0)
        {
            return true;
        }

        double mean = sum / total;
        double variance = Math.Max(0, (sumSq / total) - (mean * mean));
        double std = Math.Sqrt(variance);

        // std < 8：整屏几乎没有明暗层次，只能是黑屏/纯色占位，不是真实画面
        return std < 8 || (double)same / total > 0.9;
    }

    /// <summary>等画面出内容（最多 <paramref name="seconds"/> 秒）。</summary>
    public async Task<bool> WaitForLiveFrameAsync(int seconds, CancellationToken cancellationToken = default)
    {
        for (int i = 0; i < seconds * 2; i++)
        {
            if (HasLiveFrame)
            {
                return true;
            }

            try
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return HasLiveFrame;
            }
        }

        return HasLiveFrame;
    }

    private string _frameInfo = Strings.T("Code.InstanceViewModel.023", "无画面");
    public string FrameInfo
    {
        get => _frameInfo;
        private set => SetProperty(ref _frameInfo, value);
    }

    private double _actualFps;
    public double ActualFps
    {
        get => _actualFps;
        private set
        {
            if (SetProperty(ref _actualFps, value))
            {
                OnPropertyChanged(nameof(TabSubtitle));
            }
        }
    }

    private ImageSource? _previewSource;
    public ImageSource? PreviewSource
    {
        get => _previewSource;
        private set => SetProperty(ref _previewSource, value);
    }

    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand SaveScreenshotCommand { get; }

    /// <summary>当前引擎会话（P5 任务执行复用）。</summary>
    public MaaYYSEngine? Engine => _engine;

    /// <summary>
    /// 是否当前激活标签。只有激活标签跑预览采集泵（后台标签保持连接但不抓帧）。
    /// </summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (!SetProperty(ref _isActive, value))
            {
                return;
            }

            UpdatePumpState();

            if (!value)
            {
                // 切到后台：停泵并释放预览缓冲（保留文字提示，画面等切回来再抓）
                ClearPreview();
                FrameInfo = Strings.T("Code.InstanceViewModel.024", "后台实例（切换到此标签恢复预览）");
            }
        }
    }

    // ---- 连接 ----

    private async Task ConnectAsync()
    {
        if (_disposed || IsBusy)
        {
            return;
        }

        IReadOnlyList<string> errors = Definition.Validate();
        if (errors.Count > 0)
        {
            State = InstanceState.Error;
            StatusText = string.Format(Strings.T("Code.InstanceViewModel.003", "配置无效：{0}"), errors[0]);
            LogConnect(LogLevel.Error, string.Format(Strings.T("Code.InstanceViewModel.003", "配置无效：{0}"), errors[0]));
            return;
        }

        IsBusy = true;
        State = InstanceState.Connecting;
        PreviewSource = null;
        Diagnostic = string.Empty;
        LogConnect(LogLevel.Info, string.Format(Strings.T("Code.InstanceViewModel.025", "开始连接（{0}）"), Definition.DeviceSummary));
        try
        {
            StatusText = string.Format(Strings.T("Code.InstanceViewModel.004", "正在定位设备（{0}）…"), Definition.DeviceSummary);
            DeviceDescriptor? device = await ResolveDeviceAsync(Definition).ConfigureAwait(true);

            // P6.2：没找到窗口时按「启动设置」拉起前置程序（游戏本体）再重试一次
            if (device is null && _launch is not null && Definition.DeviceKind == InstanceDeviceKind.Win32)
            {
                LaunchResult launched = await _launch.LaunchAndWaitAsync(
                    Definition,
                    message =>
                    {
                        StatusText = message;
                        LogConnect(LogLevel.Info, message);
                    }).ConfigureAwait(true);

                if (launched.Outcome != LaunchOutcome.Disabled)
                {
                    LogConnect(
                        launched.Outcome == LaunchOutcome.WindowReady ? LogLevel.Info : LogLevel.Warn,
                        launched.Message);

                    if (launched.Outcome == LaunchOutcome.WindowReady)
                    {
                        device = await ResolveDeviceAsync(Definition).ConfigureAwait(true);
                    }
                }
            }

            if (device is null)
            {
                State = InstanceState.Error;
                StatusText = Definition.DeviceKind == InstanceDeviceKind.Win32
                    ? string.Format(Strings.T("Code.InstanceViewModel.026", "未找到匹配窗口（标题正则「{0}」）。可在「设置 → 启动」里配置前置程序路径，连接时自动启动游戏"), Definition.Win32TitleRegex)
                    : $"未找到 ADB 设备（{Definition.AdbAddress}），请确认模拟器已启动且 adb 已连接";
                LogConnect(LogLevel.Warn, StatusText);
                return;
            }

            if (!DeviceLease.TryAcquire(device.LeaseKey, Id, out string? holder))
            {
                string holderName = _store.Find(holder ?? string.Empty)?.Name ?? holder ?? Strings.T("Code.InstanceViewModel.040", "其他实例");
                State = InstanceState.Error;
                StatusText = string.Format(Strings.T("Code.InstanceViewModel.005", "设备已被实例「{0}」占用（同一设备不能多实例同时连接）"), holderName);
                LogConnect(LogLevel.Warn, StatusText);
                return;
            }

            _leasedKey = device.LeaseKey;

            MaaYYSEngine engine = device.Kind == DeviceKind.Win32
                ? MaaYYSEngine.CreateWin32(device.WindowHandle, BuildWin32Options())
                : MaaYYSEngine.CreateAdb(device.Adb ?? throw new InvalidOperationException("ADB 设备信息缺失"));

            _engine = engine;
            Diagnostic = engine.ConnectDiagnostic;

            // P5.5：日志管线（实例名打标签 + 最近一帧作为错误截图来源）
            if (_logSink is not null)
            {
                LogOptions options = _logOptions ?? new LogOptions();
                engine.Log = new EngineLogPipeline(
                    new ScopedLogSink(_logSink, DisplayName),
                    options,
                    () => _latestFrame is null ? null : ThumbnailFactory.Create(_latestFrame, options.ThumbnailWidth));
            }

            EngineConnectResult result = await engine.ConnectAsync().ConfigureAwait(true);
            if (!result.Success)
            {
                CleanupConnection();
                State = InstanceState.Error;
                StatusText = string.Format(Strings.T("Code.InstanceViewModel.006", "连接失败：{0}"), result.Error);
                LogConnect(LogLevel.Error, StatusText);
                return;
            }

            State = InstanceState.Connected;
            StatusText = string.Format(Strings.T("Code.InstanceViewModel.007", "已连接 · {0} · {1}"), engine.Controller, engine.Uuid);
            LogConnect(LogLevel.Info, string.Format(Strings.T("Code.InstanceViewModel.027", "已连接（{0}）"), engine.Controller));

            // 记住命中窗口：下次连接优先选它（游戏重开后按正则重扫）
            if (device.Kind == DeviceKind.Win32)
            {
                Definition.Win32WindowHandle = device.WindowHandle.ToInt64();
                _store.Save();

                _windowHandle = device.WindowHandle;

                // 连接时控制器会把最小化的游戏窗口 SW_RESTORE 回原位，但不会还原最小化期间
                // 被设上的 LAYERED/TRANSPARENT/alpha=0 —— 结果窗口在渲染、截图抓得到、桌面全透明。
                if (GameWindowVisibility.EnsureVisible(_windowHandle, out string fixDetail))
                {
                    Diagnostic = string.Format(Strings.T("Code.InstanceViewModel.028", "已修复游戏窗口可见性：{0}"), fixDetail);
                }

                // Seize 是屏幕坐标上的真实鼠标：游戏不在前台时点击会打到本程序自己身上
                ActivateGameWindow();

                StartGhostWatch();
            }

            // P2.5：按实例配置的资源集加载 pipeline（base ← 渠道层，后加载覆盖同名节点）
            await LoadResourceAsync(engine).ConfigureAwait(true);

            UpdatePumpState();
        }
        catch (Exception ex)
        {
            CleanupConnection();
            State = InstanceState.Error;
            StatusText = string.Format(Strings.T("Code.InstanceViewModel.008", "连接异常：{0}"), ex.Message);
            LogConnect(LogLevel.Error, StatusText);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 写一条「连接」日志（P6.1）：主界面日志面板要能看见连接失败，
    /// 否则面板在设备未启动时永远只有启动那一行，等于摆设。
    /// </summary>
    private void LogConnect(LogLevel level, string message)
        => _logSink.Write(level, "Engine", string.Format(Strings.T("Code.InstanceViewModel.009", "实例「{0}」{1}"), DisplayName, message), "connect");

    /// <summary>
    /// 按实例配置的资源集加载资源链（P2.5）。失败只记录状态，**不影响已建立的连接与预览**——
    /// 没有 pipeline 资源时仍可用于调试设备/截图。
    /// </summary>
    private async Task LoadResourceAsync(MaaYYSEngine engine)
    {
        ResourceChain? chain = _resources?.Resolve(Definition.ResourceName);
        string? fallbackNote = null;
        if (chain is null && _resources is { Chains.Count: > 0 })
        {
            // 实例默认值是 "base"，而真实清单里通常叫「官服/官服2/B站服…」：回退到第一个可用资源集
            chain = _resources.Chains.FirstOrDefault(c => c.IsUsable) ?? _resources.Chains[0];
            fallbackNote = string.Format(Strings.T("Code.InstanceViewModel.029", "配置的资源集「{0}」不在清单中，已回退到「{1}」"), Definition.ResourceName, chain.DisplayName);
        }

        if (chain is null)
        {
            SetResourceStatus(_resources?.Loaded == true
                ? string.Format(Strings.T("Code.InstanceViewModel.041", "资源集「{0}」不存在（可选：{1}）"), Definition.ResourceName, string.Join(" / ", _resources.Chains.Select(c => c.Name)))
                : Strings.T("Code.InstanceViewModel.042", "未找到 interface.json：仅预览模式，无法执行任务"));
            ActiveResource = null;
            return;
        }

        if (!chain.IsUsable)
        {
            SetResourceStatus(string.Format(Strings.T("Code.InstanceViewModel.010", "资源集「{0}」没有可加载的包"), chain.DisplayName));
            ActiveResource = null;
            return;
        }

        SetResourceStatus(string.Format(Strings.T("Code.InstanceViewModel.011", "正在加载 {0}…"), chain.DisplayName), loading: true);
        ResourceLoadResult result = await engine.LoadResourceChainAsync(chain.BundlePaths).ConfigureAwait(true);
        if (result.Success)
        {
            ActiveResource = chain;

            // P3.5：渠道身份在界面上要能看见。包名只在 Adb 控制器下有意义
            // （Win32 桌面端由用户自己开游戏，脚本不去启动进程）。
            ChannelPackages packages = ChannelLayerResolver.ResolvePackages(chain);
            SetResourceStatus(string.Format(Strings.T("Code.InstanceViewModel.030", "资源已加载：{0}（{1} 个包）"), chain.DisplayName, result.LoadedBundles.Count)
                             + (packages.IsEmpty ? string.Empty : $" · 渠道包名 {packages.Stop ?? "—"}")
                             + (chain.IsComplete ? string.Empty : string.Format(Strings.T("Code.InstanceViewModel.012", " · ⚠ 缺 {0} 个目录"), chain.MissingPaths.Count))
                             + (fallbackNote is null ? string.Empty : $" · {fallbackNote}"));

            // 回退命中的资源集写回配置，避免每次连接都走回退
            if (fallbackNote is not null)
            {
                Definition.ResourceName = chain.Name;
                _store.Save();
            }
        }
        else
        {
            ActiveResource = null;
            SetResourceStatus(string.Format(Strings.T("Code.InstanceViewModel.013", "资源加载失败：{0}"), result.Error));
        }
    }

    /// <summary>
    /// 热切换资源集（P2.5）：不重连、不重启，直接替换引擎内部的资源实例。
    /// 成功后会同步写回实例定义并持久化。
    /// </summary>
    public async Task<(bool Success, string Message)> SwitchResourceAsync(
        string resourceName,
        CancellationToken cancellationToken = default)
    {
        if (_engine is null || State != InstanceState.Connected)
        {
            return (false, Strings.T("Code.InstanceViewModel.031", "请先连接实例再切换资源集"));
        }

        ResourceChain? chain = _resources?.Resolve(resourceName);
        if (chain is null)
        {
            return (false, string.Format(Strings.T("Code.InstanceViewModel.032", "资源集「{0}」不存在"), resourceName));
        }

        if (!chain.IsUsable)
        {
            return (false, string.Format(Strings.T("Code.InstanceViewModel.010", "资源集「{0}」没有可加载的包"), chain.DisplayName));
        }

        SetResourceStatus(string.Format(Strings.T("Code.InstanceViewModel.014", "正在切换到 {0}…"), chain.DisplayName), loading: true);
        ResourceLoadResult result = await _engine.LoadResourceChainAsync(chain.BundlePaths, cancellationToken)
            .ConfigureAwait(true);

        if (!result.Success)
        {
            SetResourceStatus(string.Format(Strings.T("Code.InstanceViewModel.043", "切换失败（仍使用 {0}）：{1}"), ActiveResource?.DisplayName ?? Strings.T("Code.InstanceViewModel.044", "旧资源"), result.Error));
            return (false, result.Error ?? Strings.T("Code.InstanceViewModel.033", "未知错误"));
        }

        ActiveResource = chain;
        SetResourceStatus(string.Format(Strings.T("Code.InstanceViewModel.034", "已切换到 {0}（{1} 个包）"), chain.DisplayName, result.LoadedBundles.Count));

        Definition.ResourceName = resourceName;
        Definition.UpdatedAt = DateTimeOffset.Now;
        _store.Save();
        OnPropertyChanged(nameof(Definition));
        return (true, ResourceStatus);
    }

    /// <summary>
    /// 组装 Win32 控制器参数：实例自己的设置优先，没填（空串）时回落到
    /// interface.json 的 <c>controller[].win32</c> 段（P3.6）。
    /// </summary>
    private Win32EngineOptions BuildWin32Options()
    {
        Win32Defaults? fallback = _resources?.Win32Defaults;
        string screencap = string.IsNullOrWhiteSpace(Definition.ScreencapMethod)
            ? fallback?.Screencap ?? string.Empty
            : Definition.ScreencapMethod;
        string input = string.IsNullOrWhiteSpace(Definition.InputMethod)
            ? fallback?.Mouse ?? string.Empty
            : Definition.InputMethod;

        ulong mouse = ResolveInputMethod(input);
        _usesRealMouse = mouse == MaaYYS.Engine.Native.MaaWin32InputMethod.Seize;

        return new Win32EngineOptions
        {
            PreferredScreencapMethod = MaaWin32MethodNames.ParseScreencap(screencap),
            MouseMethod = mouse,
            KeyboardMethod = mouse,
        };
    }

    /// <summary>
    /// 把游戏窗口抢到前台。真实鼠标（Seize）点的是屏幕坐标，游戏被本程序挡住时点击会落到自己身上，
    /// 所以每次开跑前都要先置前。
    /// </summary>
    public void ActivateGameWindow()
    {
        if (_usesRealMouse && _windowHandle != IntPtr.Zero)
        {
            GameWindowVisibility.Activate(_windowHandle);
        }
    }

    /// <summary>
    /// 登录框（WebView 子窗口）不接收主窗口的 SendMessage 点击，配置了登录账号时必须换成
    /// 真实鼠标（Seize），否则「打开游戏」的选号/选服全部点不动。
    /// </summary>
    private ulong ResolveInputMethod(string configured)
    {
        ulong method = MaaWin32MethodNames.ParseInput(configured);
        return method == MaaYYS.Engine.Native.MaaWin32InputMethod.SendMessage && _needsRealLoginInput?.Invoke() == true
            ? MaaYYS.Engine.Native.MaaWin32InputMethod.Seize
            : method;
    }

    /// <summary>
    /// 按实例配置定位设备：Win32 用标题/类名正则（优先上次句柄），ADB 按地址精确匹配。
    /// 扫描放后台线程，避免阻塞 UI。
    /// </summary>
    private async Task<DeviceDescriptor?> ResolveDeviceAsync(InstanceDefinition definition)
    {
        bool isWin32 = definition.DeviceKind == InstanceDeviceKind.Win32;
        Win32Defaults? fallback = _resources?.Win32Defaults;

        // 实例的正则为空时回落到 interface.json（P3.6）
        string? titleRegex = isWin32
            ? NullIfEmpty(definition.Win32TitleRegex) ?? fallback?.TitleRegex
            : null;
        string? classRegex = isWin32
            ? NullIfEmpty(definition.Win32ClassRegex) ?? fallback?.ClassRegex
            : null;
        string adbAddress = definition.AdbAddress;

        IReadOnlyList<DeviceDescriptor> devices = await Task.Run(
            () => DeviceScanner.ScanAll(titleRegex, classRegex, includeAdb: !isWin32)).ConfigureAwait(true);

        if (isWin32)
        {
            return devices.FirstOrDefault(d => d.Kind == DeviceKind.Win32 && d.WindowHandle.ToInt64() == definition.Win32WindowHandle)
                   ?? devices.FirstOrDefault(d => d.Kind == DeviceKind.Win32);
        }

        return devices.FirstOrDefault(d => d.Kind == DeviceKind.Adb &&
                                           string.Equals(d.Adb?.Address, adbAddress, StringComparison.OrdinalIgnoreCase))
               ?? devices.FirstOrDefault(d => d.Kind == DeviceKind.Adb &&
                                              d.Detail.Contains(adbAddress, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 统一判定预览是否该跑：当前激活标签 + 会话已连接 + 窗口未最小化。
    /// 三个条件任一不满足就停泵（后台标签/最小化都不抓帧）。
    /// </summary>
    private void UpdatePumpState()
    {
        bool shouldRun = _isActive
                         && State == InstanceState.Connected
                         && !PreviewSuspension.ShouldPause
                         && _engine is not null;

        if (shouldRun)
        {
            if (_pump is null)
            {
                StartFramePump(_engine!);
            }
        }
        else
        {
            StopFramePump();
        }

        OnPropertyChanged(nameof(TabSubtitle));
    }

    private void OnPreviewSuspensionChanged(object? sender, EventArgs e) => UpdatePumpState();

    /// <summary>
    /// 启动幽灵窗口巡检：每 2 秒检查游戏窗口是否「已非最小化却完全透明」。
    /// 用独立定时器而不是挂在帧回调上——窗口最小化时抓不到帧、帧回调不跑，挂在帧上的巡检就永远不会触发。
    /// </summary>
    private void StartGhostWatch()
    {
        if (_ghostWatch is not null || _windowHandle == IntPtr.Zero)
        {
            return;
        }

        _ghostWatch = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _ghostWatch.Tick += OnGhostWatchTick;
        _ghostWatch.Start();
    }

    private void StopGhostWatch()
    {
        if (_ghostWatch is null)
        {
            return;
        }

        _ghostWatch.Stop();
        _ghostWatch.Tick -= OnGhostWatchTick;
        _ghostWatch = null;
    }

    private void OnGhostWatchTick(object? sender, EventArgs e)
    {
        // 显式判断：只有「确实连着游戏窗口」才巡检。
        // 不依赖「定时器只在连接期间存在」这种隐式约束——状态可能因异常路径残留。
        if (_windowHandle == IntPtr.Zero || _engine is null || State != InstanceState.Connected)
        {
            return;
        }

        if (GameWindowVisibility.EnsureVisible(_windowHandle, out string detail))
        {
            Diagnostic = string.Format(Strings.T("Code.InstanceViewModel.035", "运行中修复游戏窗口可见性：{0}"), detail);
        }
    }

    private void StartFramePump(MaaYYSEngine engine)
    {
        StopFramePump();

        _pump = new FramePump(_uiContext);
        _frameSubscription = _pump.Frames.Subscribe(frame =>
        {
            try
            {
                _latestFrame = frame;
                // 复用同一个 WriteableBitmap 原地写入：每帧新建 BitmapSource 会产生
                // 2.7MB/帧 的 LOH 分配，最小化挂后台时实测把 CPU 打到 100%+（GC 抖动）。
                WriteableBitmap bitmap = (_preview ??= new PreviewBitmap()).Update(frame);
                if (!ReferenceEquals(PreviewSource, bitmap))
                {
                    PreviewSource = bitmap;
                }

                ActualFps = _pump?.ActualFps ?? 0;
                DumpFrameIfRequested(frame);
                FrameInfo = string.Format(Strings.T("Code.InstanceViewModel.036", "{0}×{1} · 第 {2} 帧 · 非黑 {3:P1}"), frame.Width, frame.Height, frame.Sequence, frame.NonBlackRatio)
                    + (frame.HasSevereBlackBorder
                        ? string.Format(Strings.T("Code.InstanceViewModel.037", " · ⚠ 黑边 右{0}px 下{1}px"), frame.Stats.BlackBorderRight, frame.Stats.BlackBorderBottom)
                        : string.Empty);
            }
            catch (NotSupportedException ex)
            {
                FrameInfo = string.Format(Strings.T("Code.InstanceViewModel.038", "位图转换失败：{0}"), ex.Message);
            }
        });

        _pump.Start(() => engine.CaptureFrame(), Definition.PreviewFps);
    }

    /// <summary>
    /// 排查用：设环境变量 MAAYYS_DUMP_FRAMES=1 时，把预览帧每 10 秒落一张到 debug/frames/。
    /// 用来判断「识别不命中」到底是游戏没到位，还是截图会话拿到了旧画面。
    /// </summary>
    private void DumpFrameIfRequested(FrameData frame)
    {
        if (Environment.GetEnvironmentVariable("MAAYYS_DUMP_FRAMES") != "1")
        {
            return;
        }

        DateTime now = DateTime.Now;
        if ((now - _lastFrameDump).TotalSeconds < 10)
        {
            return;
        }

        _lastFrameDump = now;
        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "debug", "frames");
            Directory.CreateDirectory(dir);
            BitmapSource bitmap = FrameBitmapConverter.ToBitmap(frame);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(Path.Combine(dir, $"live-{now:HHmmss}-{frame.Sequence}.png"));
            encoder.Save(stream);
        }
        catch
        {
            // 诊断用途，失败忽略
        }
    }

    private DateTime _lastFrameDump;

    private void StopFramePump()    {
        _frameSubscription?.Dispose();
        _frameSubscription = null;
        _pump?.Dispose();
        _pump = null;
        _latestFrame = null;   // 停泵即断开引用，避免日志卡片拿到过期的旧帧
        ActualFps = 0;
    }

    private void Disconnect()
    {
        StopFramePump();
        CleanupConnection();
        State = InstanceState.Disconnected;
        ClearPreview();
        FrameInfo = Strings.T("Code.InstanceViewModel.023", "无画面");
        StatusText = Strings.T("Code.InstanceViewModel.015", "已断开");
        LogConnect(LogLevel.Info, Strings.T("Code.InstanceViewModel.039", "已断开连接"));
    }

    private void ClearPreview()
    {
        _preview?.Clear();
        _preview = null;
        PreviewSource = null;
    }

    private void CleanupConnection()
    {
        StopFramePump();
        ClearPreview();
        _engine?.Dispose();
        _engine = null;

        // 句柄只在连接期间有效：断开后不能再对可能已销毁的窗口做巡检
        StopGhostWatch();
        _windowHandle = IntPtr.Zero;

        ActiveResource = null;
        SetResourceStatus(Strings.T("Code.InstanceViewModel.001", "未加载资源"));

        if (_leasedKey is not null)
        {
            DeviceLease.Release(_leasedKey, Id);
            _leasedKey = null;
        }
    }

    private void SaveScreenshot()
    {
        if (_engine is null)
        {
            return;
        }

        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "debug");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"shot-{Definition.Name}-{DateTime.Now:HHmmss}.bmp");
            ScreenshotResult? result = _engine.SaveScreenshot(path);
            StatusText = result is null ? Strings.T("Code.InstanceViewModel.016", "截图保存失败") : string.Format(Strings.T("Code.InstanceViewModel.017", "已保存 {0}（{1}×{2}）"), path, result.Width, result.Height);
        }
        catch (Exception ex)
        {
            StatusText = string.Format(Strings.T("Code.InstanceViewModel.018", "保存失败：{0}"), ex.Message);
        }
    }

    /// <summary>清单更新后刷新显示字段（引擎/采集泵不受影响）。</summary>
    public void NotifyDefinitionChanged()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(DeviceSummary));
        OnPropertyChanged(nameof(TabSubtitle));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        PreviewSuspension.Changed -= OnPreviewSuspensionChanged;
        CleanupConnection();
        DeviceLease.ReleaseAll(Id);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
