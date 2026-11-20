using System.Windows;
using MaaYYS.App.Services;
using MaaYYS.App.Themes;
using MaaYYS.App.ViewModels;

namespace MaaYYS.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        // P6.4：配置里的主题偏好要在构建控件树**之前**应用。
        // 否则先按 App.xaml 的默认暗色建好整棵树再刷成明色，部分系统控件（滚动条、
        // 弹出层）会留下暗色的空跑痕迹，也就是「切换有残留」的观感。
        ThemeManager.ApplyPreference(
            ThemeManager.Parse(_viewModel.Workspace.Configurations.Settings.Appearance.Theme));

        InitializeComponent();
        DataContext = _viewModel;

        // 最小化时暂停预览采集：预览泵在窗口不可见时照常抓帧 + 写位图，
        // 实测会把进程 CPU 打到 100%+，并让再次点击任务栏恢复窗口时明显迟滞。
        // 还原（含从任务栏还原、最大化）时恢复采集。
        StateChanged += (_, _) =>
        {
            bool minimized = WindowState == WindowState.Minimized;
            PreviewSuspension.IsSuspended = minimized;

            // P6.4 第二批：勾了「最小化到托盘」时，最小化直接从任务栏收进托盘
            if (minimized && !App.ScreenshotMode && TrayOptions.MinimizeToTray && TrayOptions.TrayUsable)
            {
                HideToTray();
                return;
            }

            if (!minimized)
            {
                // 从最小化恢复：强制整窗重绘。
                // （P2.5 二次修复）纯托管层的 InvalidateVisual 在渲染线程仍挂起时不起作用，
                // 会偶发「窗口框架回来了、客户区却全空、透过去看到桌面」。改为 Win32 强制重绘 +
                // 内容自愈守卫，详见 WindowRenderRecovery。
                WindowRenderRecovery.Reanchor(this);
            }
        };

        Activated += (_, _) => PreviewSuspension.IsSuspended = false;

        // P6.4 第二批：关闭行为（收托盘 / 退出）、托盘图标、窗口位置记忆，见 MainWindow.Tray.cs
        AttachWindowBehaviour();

        // 渲染表面自愈守卫：订阅 StateChanged，恢复后持续确认内容真的画出来了
        WindowRenderRecovery.Attach(this);

        // P6.4 第三批：页签过渡动效（下划线滑动 + 内容淡入）与动效开关
        AttachTabMotion();

        // P6.4 第四批：新手引导（首次启动自动带一遍，进度落在 settings.guide）
        AttachGuide();

        // P6.4：系统标题栏跟随主题（暗色下不再顶着一条白边）
        // P6.8 起标题栏是自绘的，DWM 配色对客户区不起作用，但对无边框窗口的描边/圆角仍有效，保留。
        WindowThemeHelper.Attach(this);
    }

    // ---- 自绘标题栏按钮（P6.8）----
    // 不再用 SystemCommands：那套命令的可用态由系统判定，无边框窗口下会偶发「按钮灰着点不动」。
    // 这里直接改 WindowState，行为可预测；关闭仍走 Close()，收托盘/退出确认照常生效。

    private void CaptionMinimize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void CaptionMaximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CaptionClose_Click(object sender, RoutedEventArgs e) => Close();
}
