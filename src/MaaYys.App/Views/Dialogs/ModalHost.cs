using System;
using System.Windows;

namespace MaaYys.App.Views.Dialogs;

/// <summary>
/// 统一的模态弹窗入口：居中于主窗口。
/// <para>
/// 其余一律交给 <see cref="Window.ShowDialog"/> 的原生行为 —— 它会把主窗口置为禁用，
/// 用户点主窗口（含任务栏按钮）时 Windows 会给出「有模态框在等你」的提示：
/// 弹窗标题栏闪几下、任务栏图标橙色高亮闪三次。这是**期望行为**，不要拦。
/// </para>
/// </summary>
public static class ModalHost
{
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
        // 每次算出来的高矮不同 → 位置就"每次都不一样"。等尺寸定下来再居中。
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Loaded += (_, _) => CenterOnOwner(dialog, owner);

        return dialog.ShowDialog();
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
}
