using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using MaaYYS.App.Services;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Ui;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.Views;

/// <summary>
/// 主窗口的「关闭去吧哪儿」与窗口几何记忆（P6.4 第二批）。
/// <para>
/// 三件事拆在这里，让 <c>MainWindow.xaml.cs</c> 只留界面装配：
/// ① 点 × 时按 <c>settings.tray.close_action</c> 决定收托盘还是退出（ask 时弹一次确认）；
/// ② 托盘图标的生命周期（设置里关掉托盘图标就立刻销毁，不是等重启）；
/// ③ 退出/隐藏时记下窗口位置，下次启动摆回原处（显示器没了则回主屏居中）。
/// </para>
/// </summary>
public partial class MainWindow
{
    private TrayIconService? _tray;
    private bool _allowClose;

    private AppSettings Settings => _viewModel.Settings;

    private TraySettings TrayOptions => Settings.Tray;

    /// <summary>启动时能否只留托盘（截图模式、托盘图标被关掉时不行）。</summary>
    public bool CanStartInTray => !App.ScreenshotMode && TrayOptions.TrayUsable;

    /// <summary>
    /// 静默启动（<c>--silent</c>）：只留托盘，主窗口一次都不显示。
    /// <para>
    /// 不显示而不是「先显示再最小化」：后者会闪一下任务栏，开机自启时很扎眼。
    /// 窗口对象照建（数据绑定、更新检查、定时器都在跑），首次被唤回时才真正 Show。
    /// </para>
    /// </summary>
    public void StartHiddenInTray()
    {
        ApplyTrayVisibility();
        _tray?.ShowBalloon(
            Strings.T("Code.MainWindow.Tray.001", "MaaYYS 已在后台启动"),
            TrayOptions.ShowBalloon ? Strings.T("Code.MainWindow.Tray.002", "双击托盘图标可以打开主界面。") : string.Empty);
    }

    /// <summary>构造期接好关闭行为、托盘与位置还原（截图模式下只保留关闭时的资源释放）。</summary>
    private void AttachWindowBehaviour()
    {
        Closing += OnWindowClosing;

        if (App.ScreenshotMode)
        {
            // 截图模式不还原位置：脚本用 --size 指定尺寸，记忆位置会把它盖掉
            return;
        }

        // 位置还原必须在窗口显示前完成：SourceInitialized 时 HWND 已建好但尚未首次渲染，
        // 在这里 SetWindowPos 不会出现「先在默认位置冒一下再跳过去」的闪动。
        SourceInitialized += (_, _) => RestorePlacement();

        ApplyTrayVisibility();
        _viewModel.Workspace.SettingsChanged += (_, _) => ApplyTrayVisibility();

        // 关机 / 注销：Windows 会广播会话结束，这时**不能**弹「要不要收进托盘」——
        // 系统在等窗口响应，弹框会让关机卡住（表现为「正在关闭 N 个应用」很久）。
        Application.Current.SessionEnding += (_, _) => _allowClose = true;
    }

    /// <summary>按当前设置创建 / 销毁托盘图标（设置里改了立刻生效）。</summary>
    private void ApplyTrayVisibility()
    {
        if (App.ScreenshotMode)
        {
            return;
        }

        if (TrayOptions.TrayUsable)
        {
            if (_tray is null)
            {
                _tray = new TrayIconService
                {
                    StatusProvider = () => _viewModel.StatusText,
                    OpenLogsAction = OpenLogsFolder,
                };
                _tray.ShowRequested += (_, _) => ShowMainWindow();
                _tray.ExitRequested += (_, _) => ExitFromTray();
            }

            return;
        }

        // 关掉托盘图标：立刻销毁，不给「设置说没了、托盘还挂着」的矛盾状态
        _tray?.Dispose();
        _tray = null;
    }

    /// <summary>把窗口叫回前台（托盘单击 / 菜单「显示主界面」）。</summary>
    private void ShowMainWindow()
    {
        if (!IsVisible)
        {
            ShowInTaskbar = true;
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();

        // 从托盘唤回时窗口常被压在别的程序后面：先置顶再取消置顶，强制提到前台
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void OpenLogsFolder()
    {
        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            // 打不开资源管理器不影响主流程
        }
    }

    private void ExitFromTray()
    {
        _allowClose = true;
        if (!IsLoaded)
        {
            // 静默启动后从未显示过：窗口没有 HWND，Close() 走不通，直接收尾退出
            CleanupOnExit();
            Application.Current.Shutdown();
            return;
        }

        Close();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose || App.ScreenshotMode)
        {
            CleanupOnExit();
            return;
        }

        CloseDecision decision = ResolveCloseDecision(out bool remember);
        if (remember && decision != CloseDecision.Cancel)
        {
            RememberCloseDecision(decision);
        }

        switch (decision)
        {
            case CloseDecision.Cancel:
                e.Cancel = true;
                return;

            case CloseDecision.Tray:
                e.Cancel = true;
                HideToTray();
                return;

            default:
                CleanupOnExit();
                return;
        }
    }

    /// <summary>按配置得出「这次点 × 应该怎样」；ask 时问用户。</summary>
    private CloseDecision ResolveCloseDecision(out bool remember)
    {
        remember = false;

        string action = TrayOptions.CloseAction;
        if (string.Equals(action, "ask", StringComparison.Ordinal))
        {
            (CloseDecision choice, bool rememberChoice) = CloseChoiceDialog.Ask(this, TrayOptions.TrayUsable);
            remember = rememberChoice;
            return choice;
        }

        // 配置说「收托盘」但托盘不可用（图标被关掉）：只能退出，否则程序关不掉
        return string.Equals(action, "tray", StringComparison.Ordinal) && TrayOptions.TrayUsable
            ? CloseDecision.Tray
            : CloseDecision.Exit;
    }

    private void RememberCloseDecision(CloseDecision decision)
    {
        Settings.Tray.CloseAction = decision == CloseDecision.Tray ? "tray" : "exit";
        _viewModel.Workspace.Configurations.UpdateSettings(Settings);
        _viewModel.Workspace.NotifySettingsChanged();
    }

    private void HideToTray()
    {
        SavePlacement();
        Hide();

        if (TrayOptions.ShowBalloon)
        {
            _tray?.ShowBalloon(Strings.T("Code.MainWindow.Tray.003", "MaaYYS 仍在运行"), Strings.T("Code.MainWindow.Tray.004", "任务队列继续执行，双击托盘图标可以叫回窗口。"));
        }
    }

    /// <summary>退出前的收尾：放开预览、记住位置、销毁托盘、释放工作区。</summary>
    private void CleanupOnExit()
    {
        PreviewSuspension.IsSuspended = false;
        SavePlacement();
        _tray?.Dispose();
        _tray = null;
        _viewModel.Dispose();
    }

    /// <summary>把记下的位置摆回窗口（显示器拔掉了就回主屏居中）。</summary>
    private void RestorePlacement()
    {
        WindowSettings memory = Settings.Window;
        if (!memory.HasPosition || App.HasForcedSize)
        {
            // --size 指定过尺寸：以命令行为准，别让记忆把窗口摆回原来的大小/位置
            return;
        }

        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        // 缩放在这里只用于把「最小可用尺寸」从 DIP 换算成物理像素；位置本身的判定全在物理像素里做
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        WindowArea area = WindowPlacement.Fit(
            memory.Left,
            memory.Top,
            memory.Width,
            memory.Height,
            WindowNative.WorkAreas(),
            // 可用下限跟窗口的 MinWidth/MinHeight 对齐（800×600 DIP，与 MAA v5.16.5 的窗口下限同值）。
            // 常量是 DIP，这里要换算成物理像素再交给 Fit；原来写死 960×600 物理，
            // 把默认窗口硬撑回 1200×750，用户看到的就是「明明是小窗，打开还是大家伙」。
            WindowPlacement.MinUsableWidth * scale,
            WindowPlacement.MinUsableHeight * scale);

        WindowNative.SetPlacement(handle, area);

        if (memory.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    /// <summary>记下当前窗口的「还原矩形」（最大化时不是铺满屏幕的那个尺寸）。</summary>
    private void SavePlacement()
    {
        // --size 的尺寸是调试验收用的，写进记忆会污染用户下次打开的窗口
        if (App.ScreenshotMode || App.HasForcedSize)
        {
            return;
        }

        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        if (!WindowNative.TryGetPlacement(handle, out double left, out double top, out double width, out double height, out bool maximized))
        {
            return;
        }

        Settings.Window.Remember(left, top, width, height, maximized);
        _viewModel.Workspace.Configurations.UpdateSettings(Settings);
    }
}
