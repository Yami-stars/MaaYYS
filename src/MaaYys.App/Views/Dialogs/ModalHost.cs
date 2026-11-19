using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MaaYys.App.Views.Dialogs;

/// <summary>
/// 由 <see cref="ModalHost"/> 弹出的对话框：自己报告「确认 / 取消」。
/// 不用 <see cref="Window.DialogResult"/>，因为那要求必须走 ShowDialog。
/// </summary>
public interface IModalDialog
{
    /// <summary>true = 确认；false = 显式取消；null = 直接关窗（按取消处理）。</summary>
    bool? ModalResult { get; }
}

/// <summary>
/// 统一的模态弹窗入口：居中于主窗口，并且**不闪任务栏**。
/// <para>
/// <b>为什么不能用 <see cref="Window.ShowDialog"/></b>：它调用 WPF 的
/// <c>DisableThreadWindows</c>，把**整个 UI 线程的顶层窗口**置为禁用（WS_DISABLED），不只是 Owner。
/// 用户此时点主窗口的任务栏按钮，Windows 判定「你在点一个被模态框挡住的窗口」，
/// 于是给任务栏按钮和标题栏闪三下 —— 连对话框一起闪。这是系统行为，没有属性可以关。
/// 只挡客户区没用：任务栏按钮根本不在窗口矩形里。
/// </para>
/// <para>
/// <b>做法</b>：主窗口始终**保持可用**（没人被置成 WS_DISABLED），模态效果由两层保证 ——
/// ① 在 Owner 上方铺一层完全透明、不激活、不进 Alt+Tab 的「挡板」吃掉鼠标点击；
/// ② 自己用 <see cref="Dispatcher.PushFrame"/> 挂起调用方，直到对话框关闭（同步语义与 ShowDialog 一致）。
/// 点任务栏按钮只是正常把窗口带到前台，不会闪。
/// </para>
/// </summary>
public static class ModalHost
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    /// <summary>
    /// 以 <paramref name="owner"/>（默认主窗口）为父弹模态框并居中。
    /// 返回值等价于原来的 <see cref="Window.ShowDialog"/>：true = 确认。
    /// </summary>
    public static bool? Show(Window dialog, Window? owner = null)
    {
        owner ??= Application.Current?.MainWindow;

        // 各对话框的取消按钮已不再用 IsCancel（那会去写 DialogResult，非 ShowDialog 下会抛），
        // Esc 统一在这里处理：关窗 = 取消。放在所有分支之前，fallback 路径也一致。
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && dialog.IsVisible)
            {
                e.Handled = true;
                dialog.Close();
            }
        };

        // 没有可用的父窗口（启动早期 / 父窗口尚未显示）时退回原生行为
        if (owner is null || ReferenceEquals(owner, dialog) || !owner.IsVisible)
        {
            dialog.ShowDialog();
            return (dialog as IModalDialog)?.ModalResult;
        }

        dialog.Owner = owner;
        // 自己算位置：CenterOwner 在 SizeToContent="Height" 下按未定型的高度算，
        // 每次算出来的高矮不同 → 位置就"每次都不一样"。
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Loaded += (_, _) => CenterOnOwner(dialog, owner);

        Window shield = CreateShield(owner, dialog);
        var frame = new DispatcherFrame();

        void OnDialogClosed(object? sender, EventArgs e) => frame.Continue = false;

        // 主窗口被关掉（托盘退出等）时别把调用方永远卡在这个循环里
        void OnOwnerClosed(object? sender, EventArgs e)
        {
            if (dialog.IsVisible)
            {
                dialog.Close();
            }

            frame.Continue = false;
        }

        // 主窗口没被禁用，点任务栏按钮会把它带到前台；owned 的对话框虽然仍在上面，
        // 但焦点可能已经跑到主窗口上，这里把激活权抢回对话框。
        void OnOwnerActivated(object? sender, EventArgs e)
        {
            if (dialog.IsVisible && !dialog.IsActive)
            {
                dialog.Activate();
            }
        }

        dialog.Closed += OnDialogClosed;
        owner.Closed += OnOwnerClosed;
        owner.Activated += OnOwnerActivated;

        try
        {
            shield.Show();
            dialog.Show();
            dialog.Activate();
            Dispatcher.PushFrame(frame);
            return (dialog as IModalDialog)?.ModalResult;
        }
        finally
        {
            dialog.Closed -= OnDialogClosed;
            owner.Closed -= OnOwnerClosed;
            owner.Activated -= OnOwnerActivated;
            shield.Close();
        }
    }

    /// <summary>按父窗口矩形居中（取显示后的实际尺寸，SizeToContent 也准）。</summary>
    private static void CenterOnOwner(Window dialog, Window owner)
    {
        if (dialog.WindowState != WindowState.Normal)
        {
            return;
        }

        double width = dialog.ActualWidth;
        double height = dialog.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        double left = owner.Left + ((owner.ActualWidth - width) / 2);
        double top = owner.Top + ((owner.ActualHeight - height) / 2);

        // 别让对话框跑到屏幕外（主窗口贴边/分屏时）
        Rect work = SystemParameters.WorkArea;
        dialog.Left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - width));
        dialog.Top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - height));
    }

    /// <summary>铺在 Owner 上的透明挡板：拦点击 + 把焦点交还对话框，自身不激活、不进 Alt+Tab。</summary>
    private static Window CreateShield(Window owner, Window dialog)
    {
        var shield = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            // Transparent（而不是 null）才可命中；null 会让点击穿透到下面的主窗口
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            // 跟着 Owner 走：owned window 天然压在 Owner 上方，最小化时一起隐藏
            Owner = owner,
            Title = "MaaYYS-ModalShield",
            Left = owner.Left,
            Top = owner.Top,
            Width = owner.ActualWidth,
            Height = owner.ActualHeight,
        };

        shield.SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(shield).Handle;
            int style = GetWindowLong(hwnd, GWL_EXSTYLE);
            // NOACTIVATE：点它不把自己提到前面（避免盖住对话框）；TOOLWINDOW：不出现在 Alt+Tab
            SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };

        void Sync()
        {
            if (!shield.IsVisible)
            {
                return;
            }

            shield.Left = owner.Left;
            shield.Top = owner.Top;
            shield.Width = owner.ActualWidth;
            shield.Height = owner.ActualHeight;
        }

        void OnOwnerMoved(object? sender, EventArgs e) => Sync();
        void OnOwnerResized(object sender, SizeChangedEventArgs e) => Sync();

        owner.LocationChanged += OnOwnerMoved;
        owner.SizeChanged += OnOwnerResized;

        shield.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            dialog.Activate();
        };

        shield.Closed += (_, _) =>
        {
            owner.LocationChanged -= OnOwnerMoved;
            owner.SizeChanged -= OnOwnerResized;
        };

        return shield;
    }
}
