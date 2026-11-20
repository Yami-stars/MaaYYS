using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MaaYys.App.Views.Dialogs;

/// <summary>
/// 由 <see cref="ModalHost"/> 弹出的对话框：自己报告「确认 / 取消」。
/// 不用 <see cref="Window.DialogResult"/>，因为那要求必须走 ShowDialog，
/// 而我们要让主窗口保持可用（见 <see cref="ModalHost"/> 注释）。
/// </summary>
public interface IModalDialog
{
    /// <summary>true = 确认；false = 显式取消；null = 直接关窗（按取消处理）。</summary>
    bool? ModalResult { get; }
}

/// <summary>
/// 统一的模态弹窗入口：居中、拦输入，并在用户点主界面时给出「模态提示」——
/// 弹窗标题栏闪 + 任务栏图标橙色高亮闪三次。
/// <para>
/// <b>为什么要自己闪</b>：WPF 的 <see cref="Window.ShowDialog"/> 只调
/// <c>DisableThreadWindows</c>，系统并不知道"这是模态框"，所以点击被禁用的主窗口时
/// 只会闪标题栏（<c>FlashWindow</c>），任务栏图标不会变橙 —— 任务栏那部分是
/// <c>FLASHW_TRAY</c>，必须由应用自己调 <c>FlashWindowEx</c>。
/// MAA 也是这么做的（其 MAA.dll 引用了 FlashWindowEx 与 FLASHW_* 常量）。
/// </para>
/// <para>
/// <b>做法</b>：主窗口保持可用，在它上面铺一层透明挡板吃掉鼠标点击；
/// 挡板被点时主动 <c>FlashWindowEx(dialog, FLASHW_ALL, 5, 120ms)</c> 与
/// <c>FlashWindowEx(owner, FLASHW_ALL, 5, 120ms)</c>，正好是「弹窗闪 + 任务栏橙闪」。
/// 调用方用 <see cref="Dispatcher.PushFrame"/> 同步等待，语义与 ShowDialog 一致。
/// </para>
/// <para>
/// <b>参数照抄 MAA</b>（反编译 <c>MAA.dll</c> 的 <c>MaaWpfGui.Helper.ToastNotification.FlashWindowEx</c>）：
/// <c>dwFlags = FLASHW_TIMERNOFG | FLASHW_TRAY</c>、<c>uCount = 5</c>、<c>dwTimeout = 0</c>。
/// 两处不同：① 不用 <c>FLASHW_TIMERNOFG</c> —— 带 TIMER 系列标志时 <c>uCount</c> 被忽略，
/// 会一直闪到窗口进入前台为止（MAA 靠用户自己点回窗口来结束，我们这里必须自行收尾）；
/// ② <c>dwTimeout</c> 不给 0 —— 0 表示走系统光标闪烁频率（本机约 530ms/次），
/// 那正是"闪得太慢"的根源，这里显式给 120ms。
/// </para>
/// </summary>
public static class ModalHost
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint FLASHW_CAPTION = 0x00000001;
    private const uint FLASHW_TRAY = 0x00000002;
    private const uint FLASHW_ALL = FLASHW_CAPTION | FLASHW_TRAY;

    /// <summary>闪几次 —— MAA 的值（<c>ToastNotification.FlashWindowEx</c> 的 count 默认值）。</summary>
    private const uint FlashCount = 5;

    /// <summary>
    /// 每闪一次的间隔(ms)。MAA 传 0 走系统默认（= <c>GetCaretBlinkTime()</c>，本机约 530ms/次），
    /// 一开一灭要一秒多，看起来"慢半拍"，这里压到 120ms。
    /// </summary>
    private const uint FlashIntervalMs = 120;

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    /// <summary>
    /// 以 <paramref name="owner"/>（默认主窗口）为父弹模态框并居中。
    /// 返回值等价于原来的 <see cref="Window.ShowDialog"/>：true = 确认。
    /// </summary>
    public static bool? Show(Window dialog, Window? owner = null)
    {
        owner ??= Application.Current?.MainWindow;

        // 各对话框的取消按钮不用 IsCancel（那会去写 DialogResult，非 ShowDialog 下会抛），
        // Esc 统一在这里处理：关窗 = 取消。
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

    /// <summary>「有模态框在等你」的提示：弹窗闪 + 任务栏图标橙闪。</summary>
    private static void FlashAttention(Window dialog, Window owner)
    {
        IntPtr dialogHwnd = new WindowInteropHelper(dialog).Handle;
        IntPtr ownerHwnd = new WindowInteropHelper(owner).Handle;

        // 两个窗口都给 ALL：标题栏闪（弹窗本体）+ 任务栏按钮橙闪（最小化/被遮挡时唯一可见的提示）
        Flash(dialogHwnd);
        Flash(ownerHwnd);
    }

    private static void Flash(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = hwnd,
            dwFlags = FLASHW_ALL,
            uCount = FlashCount,
            dwTimeout = FlashIntervalMs,
        };
        FlashWindowEx(ref info);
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

    /// <summary>铺在 Owner 上的透明挡板：拦点击 + 触发模态提示，自身不激活、不进 Alt+Tab。</summary>
    private static Window CreateShield(Window owner, Window dialog)
    {
        // 关键：alpha 必须是 1 而不是 0。AllowsTransparency 的窗口是分层窗口，
        // 像素 alpha=0 时 Windows 会把鼠标直接透传给下面那个窗口（WindowFromPoint 就能验到），
        // 挡板等于不存在。alpha=1 视觉上仍不可见，但参与命中测试。
        var cover = new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0));
        cover.Freeze();
        var hit = new System.Windows.Controls.Border { Background = cover };

        var shield = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = cover,
            Content = hit,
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

        hit.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            // 用户点到了主界面（非弹窗区域）：给「弹窗闪 + 任务栏橙闪三次」
            FlashAttention(dialog, owner);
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
