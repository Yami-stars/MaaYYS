using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Devices;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.Services;

/// <summary>前置程序启动结果。</summary>
public enum LaunchOutcome
{
    /// <summary>设置里没配路径，或关闭了「连接时自动启动」。</summary>
    Disabled = 0,

    /// <summary>配了路径但文件不存在。</summary>
    NotFound,

    /// <summary>进程启动失败（权限 / 路径被占用等）。</summary>
    Failed,

    /// <summary>进程已启动，但等到超时也没看到目标窗口。</summary>
    WindowMissing,

    /// <summary>目标窗口已出现，可以连接了。</summary>
    WindowReady,
}

/// <summary>一次启动尝试的完整结果（供界面与日志展示）。</summary>
public sealed record LaunchResult(LaunchOutcome Outcome, string Message, int ProcessId = 0);

/// <summary>任务开始前的窗口状态。</summary>
public enum WindowCheckStatus
{
    /// <summary>目标窗口已经开着。</summary>
    Found = 0,

    /// <summary>没开，且用户没勾「PC 客户端连接失败时尝试启动客户端」。</summary>
    NotRunning,

    /// <summary>没开，按设置拉起并等到了窗口。</summary>
    Launched,

    /// <summary>没开，尝试拉起但失败（路径错 / 启动后等不到窗口）。</summary>
    LaunchFailed,
}

/// <summary>任务开始前的窗口检查结果；<see cref="Title"/> 是实际匹配到的窗口标题。</summary>
public sealed record WindowCheckResult(WindowCheckStatus Status, string Title, string Message, int ProcessId = 0);

/// <summary>
/// 前置程序启动（P6.2 启动设置）：连接时若没找到目标窗口，先把游戏拉起来再等窗口出现。
/// <para>
/// 为什么要做：挂机场景最常见的失败就是「程序启动了但游戏没开」——MAA 的「启动设置」
/// 就是为这个准备的；这里等的是**窗口出现**而不是死等固定秒数，
/// 游戏启动快就早连上，启动慢也不会因为固定等待不够而失败。
/// </para>
/// </summary>
public sealed class LaunchService
{
    private readonly ConfigurationStore _configurations;

    public LaunchService(ConfigurationStore configurations)
    {
        ArgumentNullException.ThrowIfNull(configurations);
        _configurations = configurations;
    }

    /// <summary>设置里配了路径（不校验文件是否存在，界面用它决定按钮是否可点）。</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_configurations.Settings.Startup.PreProgramPath);

    /// <summary>
    /// 只做检查：目标窗口现在是否开着。不启动任何程序，也不连接。
    /// </summary>
    public WindowCheckResult CheckWindow(InstanceDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (definition.DeviceKind != InstanceDeviceKind.Win32)
        {
            return new WindowCheckResult(WindowCheckStatus.Found, Label(definition), string.Empty);
        }

        string? titleRegex = string.IsNullOrWhiteSpace(definition.Win32TitleRegex) ? null : definition.Win32TitleRegex;
        if (!string.IsNullOrWhiteSpace(titleRegex) && LoginWindowProbe.TryFindTitle(titleRegex, out string title))
        {
            return new WindowCheckResult(WindowCheckStatus.Found, title, string.Empty);
        }

        try
        {
            string? classRegex = string.IsNullOrWhiteSpace(definition.Win32ClassRegex) ? null : definition.Win32ClassRegex;
            if (DeviceScanner.ScanWin32(titleRegex, classRegex).Count > 0)
            {
                return new WindowCheckResult(WindowCheckStatus.Found, Label(definition), string.Empty);
            }
        }
        catch
        {
            // Toolkit 未就绪时按「没找到」处理；真要拉起的话下面还会再判一次
        }

        return new WindowCheckResult(WindowCheckStatus.NotRunning, Label(definition), string.Empty);
    }

    /// <summary>
    /// 任务开始前确保目标窗口可用：已开着直接返回；没开则按「启动设置」决定报错还是拉起。
    /// </summary>
    public async Task<WindowCheckResult> EnsureWindowAsync(
        InstanceDefinition definition,
        Action<string>? report = null,
        CancellationToken cancellationToken = default)
    {
        WindowCheckResult check = CheckWindow(definition);
        if (check.Status == WindowCheckStatus.Found)
        {
            return check;
        }

        StartupSettings startup = _configurations.Settings.Startup;
        if (!startup.AutoLaunchOnConnect)
        {
            return check;   // NotRunning：交给调用方报「请确保游戏已启动」
        }

        LaunchResult launched = await LaunchAndWaitAsync(definition, report, cancellationToken: cancellationToken)
            .ConfigureAwait(true);

        return launched.Outcome == LaunchOutcome.WindowReady
            ? new WindowCheckResult(WindowCheckStatus.Launched, Label(definition), launched.Message, launched.ProcessId)
            : new WindowCheckResult(WindowCheckStatus.LaunchFailed, Label(definition), launched.Message, launched.ProcessId);
    }

    /// <summary>
    /// 日志里展示的窗口名：用户改过实例名就用它；还是默认的「实例 N」时退回游戏名
    /// （从标题正则里取字面量，例如「阴阳师」），这样日志读起来跟 MAA 一致。
    /// </summary>
    private static string Label(InstanceDefinition definition)
    {
        string name = definition.Name?.Trim() ?? string.Empty;
        if (name.Length > 0 && !DefaultInstanceName.IsMatch(name))
        {
            return name;
        }

        string regex = definition.Win32TitleRegex?.Trim() ?? string.Empty;
        string literal = Regex.Replace(regex, @"[\\^$.*+?()\[\]{}|]", string.Empty).Trim();
        if (literal.Length > 0)
        {
            return literal;
        }

        return name.Length > 0 ? name : "游戏客户端";
    }

    /// <summary>默认实例名（「实例 1」「实例 12」）：这种名字不进日志文案。</summary>
    private static readonly Regex DefaultInstanceName = new(@"^实例\s*\d+$", RegexOptions.Compiled);

    /// <summary>
    /// 启动前置程序并等待目标窗口出现。
    /// </summary>
    /// <param name="definition">按它的窗口正则找窗口。</param>
    /// <param name="report">进度回调（UI 状态栏 / 日志），可为 null。</param>
    /// <param name="ignoreToggle">忽略「连接时自动启动」开关（设置页的「立即启动」按钮用）。</param>
    /// <param name="cancellationToken">用户取消（停止连接）。</param>
    public async Task<LaunchResult> LaunchAndWaitAsync(
        InstanceDefinition definition,
        Action<string>? report = null,
        bool ignoreToggle = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);

        StartupSettings startup = _configurations.Settings.Startup;
        if (!startup.AutoLaunchOnConnect && !ignoreToggle)
        {
            return new LaunchResult(LaunchOutcome.Disabled, Strings.T("Code.LaunchService.001", "未开启「连接时自动启动前置程序」"));
        }

        if (string.IsNullOrWhiteSpace(startup.PreProgramPath))
        {
            return new LaunchResult(LaunchOutcome.Disabled, Strings.T("Code.LaunchService.002", "未配置前置程序路径"));
        }

        string path = Environment.ExpandEnvironmentVariables(startup.PreProgramPath);
        if (!File.Exists(path))
        {
            return new LaunchResult(LaunchOutcome.NotFound, string.Format(Strings.T("Code.LaunchService.003", "前置程序不存在：{0}"), path));
        }

        string? titleRegex = string.IsNullOrWhiteSpace(definition.Win32TitleRegex) ? null : definition.Win32TitleRegex;
        string? classRegex = string.IsNullOrWhiteSpace(definition.Win32ClassRegex) ? null : definition.Win32ClassRegex;

        // 大版本更新：yys.bat 直接跑 bin\onmyoji.exe，绕过了更新机制 —— 更新包只下载到
        // bin_patch，旧版 exe 装不进去，于是每次启动都弹「请重新启动客户端」死循环。
        // 启动前先把 bin_patch 覆盖到 bin（只在版本不一致时）。自己复制而不是跑 Launch.exe，
        // 因为 Launch.exe 的清单是 requireAdministrator，每次都会弹 UAC / 安全检测要用户点。
        // 必须在「游戏没在跑」时做：bin 下的 exe/dll 被占用时复制会失败。
        if (definition.DeviceKind == InstanceDeviceKind.Win32
            && !DeviceScanner.ScanWin32(titleRegex, classRegex).Any())
        {
            GameClientUpdater.Result sync = await GameClientUpdater
                .EnsureUpToDateAsync(startup.PreProgramPath, report, cancellationToken)
                .ConfigureAwait(true);
            if (sync.Outcome is GameClientUpdater.SyncOutcome.Failed
                or GameClientUpdater.SyncOutcome.PatchNotStable
                or GameClientUpdater.SyncOutcome.PatchDirNotFound
                or GameClientUpdater.SyncOutcome.GameDirNotFound)
            {
                report?.Invoke(sync.Message);
            }
        }

        // 先判断客户端是否已经在运行：已在运行就不要再拉一个（会开出第二个窗口抢句柄）
        if (definition.DeviceKind == InstanceDeviceKind.Win32
            && DeviceScanner.ScanWin32(titleRegex, classRegex).FirstOrDefault() is { } existing)
        {
            // 关键：已经在跑的窗口不一定「能用」。经官方启动器（Launch.exe）拉起的阴阳师是受保护
            // 的高完整性进程，本程序权限不够时 FramePool 只会返回旧帧、点击也发不进去 —— 表现为
            // 「画面卡在启动动画」。这种残留必须清掉再重新拉起，否则整条任务链静默失效。
            if (IsWindowProcessAccessible(existing.WindowHandle))
            {
                return new LaunchResult(LaunchOutcome.WindowReady, Strings.T("Code.LaunchService.009", "客户端已在运行，跳过启动"));
            }

            report?.Invoke(Strings.T("Code.LaunchService.010", "检测到以更高权限运行的旧客户端，先结束它再重新启动…"));
            if (!TryKillWindowProcess(existing.WindowHandle, out string killDetail))
            {
                return new LaunchResult(
                    LaunchOutcome.Failed,
                    string.Format(
                        Strings.T("Code.LaunchService.011", "旧客户端进程无法结束（{0}）：请以管理员身份运行 MaaYYS，或手动退出游戏后重试"),
                        killDetail));
            }

            await Task.Delay(2500, cancellationToken).ConfigureAwait(true);
        }

        int processId = StartPreProgram(path, startup, report, out string? startError);
        if (startError is not null)
        {
            return new LaunchResult(LaunchOutcome.Failed, startError);
        }

        // 等窗口出现（上限 PreProgramWaitSeconds；每 500ms 扫一次）
        int waitSeconds = Math.Max(0, startup.PreProgramWaitSeconds);
        report?.Invoke(string.Format(Strings.T("Code.LaunchService.006", "已启动（PID {0}），最多等待 {1} 秒直到窗口出现…"), processId, waitSeconds));

        DateTimeOffset windowDeadline = DateTimeOffset.Now.AddSeconds(waitSeconds);
        DateTimeOffset? windowSeenAt = null;
        DateTimeOffset? loginWindowSeenAt = null;
        DateTimeOffset lastSkipClickAt = DateTimeOffset.MinValue;
        int skipClicks = 0;
        int lastWaitLogSecond = -1;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 大版本更新：客户端刚启动、下载完数据时会弹「客户端更新 / 请重新启动客户端」
            // 独立对话框（Win32 #32770，Maa 截图看不到）。它会把游戏卡在登录前，
            // 所以等登录框的循环里必须实时检测：点「确定」→ 游戏退出 → 重置计时 → 继续等新窗口。
            if (definition.DeviceKind == InstanceDeviceKind.Win32
                && ClientUpdateDialog.TryFind(out IntPtr updateDialog, out string updateTitle))
            {
                report?.Invoke(string.Format(
                    Strings.T("Code.LaunchService.017", "检测到客户端更新（{0}），点「确定」并等待游戏重启…"),
                    updateTitle));

                if (ClientUpdateDialog.ClickConfirm(updateDialog))
                {
                    // 等旧窗口消失；期间不跳 CG、不当成「窗口已就绪」。
                    await WaitForWindowGoneAsync(titleRegex, classRegex, cancellationToken).ConfigureAwait(true);

                    // 关键：不能再用 yys.bat 直接重启！那跑的还是旧版 onmyoji.exe，必然再弹同一个框。
                    // 先把 bin_patch 覆盖进 bin（版本一致时直接跳过），再用 yys.bat 启动的就是新版了。
                    // 这一步不再跑 Launch.exe，避免它 requireAdministrator 的清单弹 UAC / 安全检测；
                    // 自己复制也不会顺带启动游戏，下面的等待循环负责判断是否需要重新拉起。
                    GameClientUpdater.Result sync = await GameClientUpdater
                        .EnsureUpToDateAsync(startup.PreProgramPath, report, cancellationToken)
                        .ConfigureAwait(true);
                    report?.Invoke(sync.Message);

                    // yys.bat 这类启动器是一次性的；等旧进程完全退出、文件锁释放后再拉起。
                    await Task.Delay(2000, cancellationToken).ConfigureAwait(true);
                    if (!WindowReady(titleRegex, classRegex))
                    {
                        report?.Invoke(Strings.T("Code.LaunchService.019", "游戏已退出，重新启动客户端…"));
                        _ = StartPreProgram(path, startup, report, out string? restartError);
                        if (restartError is not null)
                        {
                            return new LaunchResult(LaunchOutcome.Failed, restartError);
                        }
                    }

                    windowSeenAt = null;
                    loginWindowSeenAt = null;
                    lastSkipClickAt = DateTimeOffset.MinValue;
                    skipClicks = 0;
                    lastWaitLogSecond = -1;
                    windowDeadline = DateTimeOffset.Now.AddSeconds(waitSeconds);
                    continue;
                }

                report?.Invoke(Strings.T("Code.LaunchService.018", "找不到更新弹窗的「确定」按钮，请手动处理后重试"));
            }

            if (definition.DeviceKind == InstanceDeviceKind.Win32 && WindowReady(titleRegex, classRegex))
            {
                // 窗口出现 ≠ 可以连接。客户端这时还在播开场动画，此时建立的截图会话会锁死
                // 在开场动画那一帧，之后画面怎么变都拿不到新帧（OCR 返回空列表，识别全不命中）。
                //
                // 可靠信号是登录框：它是独立顶层窗口（类名 MPAY_LOGIN），
                // 出现就说明开场动画结束、界面已经稳定。等它出来再返回，连接才能拿到实时画面。
                if (windowSeenAt is null)
                {
                    windowSeenAt = DateTimeOffset.Now;
                    report?.Invoke(Strings.T("Code.LaunchService.012", "窗口已出现，等待登录界面（开场动画结束后才能正常截图）…"));
                }

                double sinceWindow = (DateTimeOffset.Now - windowSeenAt.Value).TotalSeconds;

                if (LoginWindowProbe.IsPresent())
                {
                    // 登录框刚出现时画面还在淡入，给它一点时间站稳再建会话
                    loginWindowSeenAt ??= DateTimeOffset.Now;
                    if ((DateTimeOffset.Now - loginWindowSeenAt.Value).TotalMilliseconds >= 1500)
                    {
                        return new LaunchResult(LaunchOutcome.WindowReady, Strings.T("Code.LaunchService.013", "窗口与登录界面均已就绪"), processId);
                    }
                }
                else
                {
                    // 开场 CG 会停在某一帧**等点击**（2026-11-23 实测：把游戏窗口晾 90 秒，画面一直不动，
                    // 投递一次 WM_LBUTTONDOWN 后 1 秒登录框就出来）。所以这里要主动点，让 CG 往下走。
                    //
                    // 关键是用窗口消息而不是真实鼠标：mouse_event 打的是「屏幕最前台窗口」，
                    // 本程序盖在上面 / SetForegroundWindow 被前台锁拒绝时点击会全部打空（之前"CG 点不掉"
                    // 的假象就是这么来的）。PostMessage 直接进游戏窗口的消息队列，不受前台与 DPI 影响。
                    if (skipClicks < MaxSkipClicks
                        && sinceWindow <= SkipClickBudgetSeconds
                        && (lastSkipClickAt == DateTimeOffset.MinValue
                            || (DateTimeOffset.Now - lastSkipClickAt).TotalMilliseconds >= SkipClickIntervalMs))
                    {
                        lastSkipClickAt = DateTimeOffset.Now;
                        if (LoginWindowProbe.TryFindHandle(titleRegex ?? string.Empty, out IntPtr handle))
                        {
                            skipClicks++;
                            if (GameWindowVisibility.PostClickCenter(handle) && skipClicks == 1)
                            {
                                report?.Invoke(Strings.T("Code.LaunchService.014", "开场动画还在，已向游戏窗口发送点击尝试跳过…"));
                            }
                        }
                    }

                    // 按节奏报进度 —— 用户能看出「还在等动画」而不是卡死。
                    int waited = (int)sinceWindow;
                    if (waited > 0 && waited % 20 == 0 && lastWaitLogSecond != waited)
                    {
                        lastWaitLogSecond = waited;
                        report?.Invoke(string.Format(
                            Strings.T("Code.LaunchService.016", "仍在等待登录界面（已 {0} 秒，开场动画结束才会出现）…"),
                            waited));
                    }

                    if (sinceWindow >= LoginWindowBudgetSeconds(waitSeconds))
                    {
                        // 兜底：不需要登录的场景（例如已记住账号直接进主界面）等不到登录框，
                        // 到点就按窗口就绪返回；会话是否可用由 QueueRunService 的「画面是否在更新」再判。
                        return new LaunchResult(LaunchOutcome.WindowReady, Strings.T("Code.LaunchService.007", "窗口已出现"), processId);
                    }
                }
            }

            // 只有「窗口始终没出现」才判失败。窗口出现后由上面的登录框预算兜底，
            // 不能再拿总超时判死 —— 否则开场动画一长就变成「窗口明明在，却报没等到窗口」。
            if (windowSeenAt is null && DateTimeOffset.Now >= windowDeadline.AddSeconds(LoginWindowGraceSeconds))
            {
                return new LaunchResult(
                    LaunchOutcome.WindowMissing,
                    string.Format(Strings.T("Code.LaunchService.008", "已启动前置程序，但 {0} 秒内未等到窗口（标题正则「{1}」）"), waitSeconds, definition.Win32TitleRegex),
                    processId);
            }

            await Task.Delay(500, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// 等登录框的上限：不低于 90 秒，也不低于用户设置。
    /// <para>
    /// 开场 CG 现在靠「向游戏窗口投递点击」跳过（实测 1 秒生效），正常 10 秒内就能等到登录框；
    /// 这个预算只是兜底（例如客户端卡在更新检查、或用户关了自动登录）。
    /// </para>
    /// </summary>
    private static double LoginWindowBudgetSeconds(int waitSeconds) => Math.Max(waitSeconds, 90);

    /// <summary>跳动画最多点几次 —— 防止在没有登录框的场景（自动登录直接进主界面）一直点。</summary>
    private const int MaxSkipClicks = 12;

    /// <summary>两次点击的间隔：CG 切镜需要时间，点太快没意义。</summary>
    private const int SkipClickIntervalMs = 2500;

    /// <summary>窗口出现后只在这一段时间内点，超时就不再盲点（避免在主界面上乱点）。</summary>
    private const double SkipClickBudgetSeconds = 40;

    /// <summary>整段等待相对用户设置的宽限：给开场动画留余量，避免用户设 25 秒就必然超时。</summary>
    private const int LoginWindowGraceSeconds = 25;

    /// <summary>启动前置程序（yys.bat 等），成功返回 PID；失败时 error 非空。</summary>
    private static int StartPreProgram(
        string path,
        StartupSettings startup,
        Action<string>? report,
        out string? error)
    {
        error = null;
        report?.Invoke(string.Format(Strings.T("Code.LaunchService.004", "正在启动前置程序：{0}"), Path.GetFileName(path)));
        try
        {
            var startInfo = new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
            };
            if (!string.IsNullOrWhiteSpace(startup.PreProgramArguments))
            {
                startInfo.Arguments = startup.PreProgramArguments;
            }

            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Process.Start 返回 null");
            return process.Id;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            error = string.Format(Strings.T("Code.LaunchService.005", "启动前置程序失败：{0}"), ex.Message);
            return 0;
        }
    }

    /// <summary>
    /// 等目标窗口消失（更新弹窗点确定后客户端会退出重启）。
    /// 不用固定 sleep：窗口消失就立刻返回，让等待循环尽早开始接新窗口。
    /// </summary>
    private static async Task WaitForWindowGoneAsync(
        string? titleRegex,
        string? classRegex,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.Now.AddSeconds(ClientUpdateExitSeconds);
        while (DateTimeOffset.Now < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WindowReady(titleRegex, classRegex))
            {
                return;
            }

            await Task.Delay(400, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>更新弹窗点确定后等游戏退出的上限秒数。</summary>
    private const int ClientUpdateExitSeconds = 60;

    private static bool WindowReady(string? titleRegex, string? classRegex)
    {
        // 先走原生枚举：MaaToolkit 在启动早期或与游戏权限不一致时可能扫不到窗口，
        // 用它判「窗口是否出现」会误报 WindowMissing（实测出现过 50 秒扫不到、
        // 紧接着连接却一次成功的情况）。
        if (!string.IsNullOrWhiteSpace(titleRegex) && LoginWindowProbe.HasWindowWithTitle(titleRegex))
        {
            return true;
        }

        try
        {
            return DeviceScanner.ScanWin32(titleRegex, classRegex).Count > 0;
        }
        catch
        {
            // Toolkit 未就绪时不要因为探测失败把连接流程打断
            return false;
        }
    }

    /// <summary>窗口所属进程能否被本程序打开（能打开 = 可截图可点击）。</summary>
    private static bool IsWindowProcessAccessible(IntPtr hwnd)
    {
        uint pid = WindowProcessId(hwnd);
        if (pid == 0)
        {
            return false;
        }

        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        CloseHandle(handle);
        return true;
    }

    /// <summary>结束窗口所属进程（含子进程）。失败时给出原因。</summary>
    private static bool TryKillWindowProcess(IntPtr hwnd, out string detail)
    {
        detail = string.Empty;
        uint pid = WindowProcessId(hwnd);
        if (pid == 0)
        {
            detail = "无法取得进程 ID";
            return false;
        }

        try
        {
            using Process process = Process.GetProcessById((int)pid);
            process.Kill(entireProcessTree: true);
            process.WaitForExit(10_000);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            detail = ex.Message;
            return false;
        }
    }

    private static uint WindowProcessId(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return 0;
        }

        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
