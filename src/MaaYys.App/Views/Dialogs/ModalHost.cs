using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MaaYys.App.Services;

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
/// 任务栏图标橙色 ⇄ 原色闪烁。
/// <para>
/// <b>提示怎么来的</b>：主窗口保持可用，在它上面铺一层透明挡板吃掉鼠标点击；
/// 挡板被点时调 <see cref="TaskbarIconBlinker.Blink"/>，把主窗口的任务栏图标
/// 与染色版来回切 7 次、每次 100ms（节奏照 MAA 录屏逐帧量出来的）。
/// 调用方用 <see cref="Dispatcher.PushFrame"/> 同步等待，语义与 ShowDialog 一致。
/// </para>
/// <para>
/// <b>为什么不用 <c>FlashWindowEx</c></b>：实测（2026-11-20）单次调用只会把任务栏按钮
/// 点亮成橙色并保持，<c>uCount</c>/<c>dwTimeout</c> 对它不生效；快速 TRAY/STOP 交替也会被
/// 外壳合并（STOP 要 ~275ms 才熄灭），画不出 75ms 级别的交替。详见
/// <see cref="TaskbarIconBlinker"/> 的注释。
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

    /// <summary>「有模态框在等你」的提示：任务栏图标橙色 ⇄ 原色闪一段（7 次 × 100ms）。</summary>
    private static void FlashAttention(Window owner) => TaskbarIconBlinker.Blink(owner);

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
            FlashAttention(owner);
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
