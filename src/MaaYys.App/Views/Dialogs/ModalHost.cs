using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MaaYys.App.Views.Dialogs;

/// <summary>
/// 统一的模态弹窗入口：居中于主窗口，并且**不闪任务栏**。
/// <para>
/// <b>为什么需要它</b>：WPF 的 <see cref="Window.ShowDialog"/> 会把 Owner 置为禁用（WS_DISABLED）。
/// 用户此时去点 Owner（内容按钮、标题栏、任务栏图标），Windows 判定「你在点一个被模态框挡住的窗口」，
/// 于是给 Owner 的任务栏按钮和标题栏闪三下 —— 连对话框一起闪。这是系统行为，没有任何属性可以关掉。
/// </para>
/// <para>
/// <b>做法</b>：在 Owner 上方铺一层完全透明、不激活、不进 Alt+Tab 的「挡板窗口」。用户点到的是挡板
/// （可命中的透明层），不是被禁用的 Owner，系统就不会触发闪烁；挡板收到点击时把焦点还给对话框，
/// 效果与"点不动主界面"一致。对话框本身仍走 ShowDialog，<see cref="Window.DialogResult"/> 语义不变。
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
    /// 返回值与 <see cref="Window.ShowDialog"/> 一致。
    /// </summary>
    public static bool? Show(Window dialog, Window? owner = null)
    {
        owner ??= Application.Current?.MainWindow;

        // 没有可用的父窗口（启动早期 / 父窗口尚未显示）时退回原生行为
        if (owner is null || ReferenceEquals(owner, dialog) || !owner.IsVisible)
        {
            return dialog.ShowDialog();
        }

        dialog.Owner = owner;
        // 自己算位置：CenterOwner 在 SizeToContent="Height" 下按未定型的高度算，
        // 每次算出来的高矮不同 → 位置就"每次都不一样"。
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Loaded += (_, _) => CenterOnOwner(dialog, owner);

        Window? shield = CreateShield(owner, dialog);
        try
        {
            shield.Show();
            return dialog.ShowDialog();
        }
        finally
        {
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
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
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
