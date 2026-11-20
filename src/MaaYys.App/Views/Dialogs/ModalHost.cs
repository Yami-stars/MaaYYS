using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace MaaYys.App.Views.Dialogs;

/// <summary>
/// 由 <see cref="ModalHost"/> 弹出的对话框：自己报告「确认 / 取消」。
/// 不用 <see cref="Window.DialogResult"/>，因为按钮走的是「设 ModalResult + Close」。
/// </summary>
public interface IModalDialog
{
    /// <summary>true = 确认；false = 显式取消；null = 直接关窗（按取消处理）。</summary>
    bool? ModalResult { get; }
}

/// <summary>
/// 统一的模态弹窗入口：居中，并用**原生模态**（<see cref="Window.ShowDialog"/>）打开，
/// 让「点主界面 → 任务栏按钮橙色闪烁」由系统自己完成。
/// <para>
/// <b>关键发现（2026-11-20 实测）</b>：任务栏那个「橙色背景 ⇄ 原背景」的交替，只有系统
/// 外壳会画，`FlashWindowEx` 只会把按钮涂成橙色并保持。而系统只在一种情况下播这个动画：
/// 用户点击**被模态拦住的 owner 窗口**，且**弹窗自己有独立的任务栏按钮**。
/// 弹窗没有自己的按钮时（`ShowInTaskbar=false`），整个程序只有一个按钮、它属于前台窗口，
/// 系统就直接跳过 —— 这正是此前"点主界面没反应"的原因。
/// </para>
/// <para>
/// 实测节奏（本机 Win11）：225 ⇄ 408 橙色像素，约 100ms 一换、连闪 7 次，与 MAA 录屏一致。
/// 所以这里不再铺透明挡板：挡板会把点击吃掉，系统就永远收不到"用户点了被拦住的窗口"。
/// </para>
/// </summary>
public static class ModalHost
{
    /// <summary>
    /// 以 <paramref name="owner"/>（默认主窗口）为父弹模态框并居中。
    /// 返回值等价于原来的 <see cref="Window.ShowDialog"/>：true = 确认。
    /// </summary>
    public static bool? Show(Window dialog, Window? owner = null)
    {
        owner ??= Application.Current?.MainWindow;

        // 取消按钮不设 IsCancel（那会去写 DialogResult，语义不好控制），Esc 统一在这里处理
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && dialog.IsVisible)
            {
                e.Handled = true;
                dialog.Close();
            }
        };

        // 弹窗必须有自己的任务栏按钮 —— 这是系统肯为它播闪烁动画的前提。
        // 同时补一枚图标：弹窗构造时被 WindowThemeHelper.HideTitleBarIcon 换成了 1×1 透明位图，
        // 直接拿来当任务栏图标会是个空白按钮。
        dialog.ShowInTaskbar = true;
        dialog.Icon = LoadAppIcon() ?? dialog.Icon;

        // 上一步给的是「大图标」，任务栏要用它；标题栏画的是「小图标」，那里不要图标（参考图里没有）。
        // 等句柄建出来再把 ICON_SMALL 换成 1×1 透明图标：大图标保留，任务栏按钮照旧有图案。
        dialog.SourceInitialized += (_, _) => HideCaptionIcon(dialog);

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

        dialog.ShowDialog();
        return (dialog as IModalDialog)?.ModalResult;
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

    /// <summary>
    /// 把标题栏的「小图标」换成 1×1 透明图标（参考图的弹窗左上角没有图标）。
    /// 只动 <c>ICON_SMALL</c>：任务栏按钮读的是 <c>ICON_BIG</c>，留着自己那枚程序图标，
    /// 否则任务栏上会变成一个空白按钮。
    /// </summary>
    private static void HideCaptionIcon(Window dialog)
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(dialog).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        if (_blankIcon == IntPtr.Zero)
        {
            // 2×2 全透明位图做 HICON；句柄全局留一个，不释放（进程退出时由系统回收）
            using var bitmap = new Drawing.Bitmap(2, 2);
            _blankIcon = bitmap.GetHicon();
        }

        SendMessage(hwnd, WM_SETICON, ICON_SMALL, _blankIcon);
    }

    private const int WM_SETICON = 0x0080;
    private const int ICON_SMALL = 0;
    private static IntPtr _blankIcon;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>exe 自带的多尺寸图标（csproj 里 <c>ApplicationIcon</c> + <c>Resource</c> 同一份文件）。</summary>
    private static ImageSource? LoadAppIcon()    {
        try
        {
            // 用「相对资源」而不是 pack://application:,,,/ 形式：后者里的 ",,," 会被
            // Uri 解析器当成空端口，某些场景直接抛 UriFormatException。
            Stream? stream = Application.GetResourceStream(new Uri("Assets/MaaYys.ico", UriKind.Relative))?.Stream;
            if (stream is null)
            {
                return null;
            }

            using (stream)
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                BitmapFrame? best = null;
                foreach (BitmapFrame frame in decoder.Frames)
                {
                    if (best is null || frame.PixelWidth > best.PixelWidth)
                    {
                        best = frame;
                    }
                }

                return best;
            }
        }
        catch (Exception)
        {
            return null;
        }
    }
}
