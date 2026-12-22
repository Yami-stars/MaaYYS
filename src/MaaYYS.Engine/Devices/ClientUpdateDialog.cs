using System.Runtime.InteropServices;
using System.Text;

namespace MaaYYS.Engine.Devices;

/// <summary>
/// 客户端更新对话框探测与处理（桌面版大版本更新）。
/// <para>
/// 阴阳师下载完大版本更新后，会弹一个标题「客户端更新」、正文「客户端数据已更新，请重新启动客户端。」
/// 的对话框。它是**独立的 Win32 对话框**（类名 <c>#32770</c>），父窗口是游戏主窗口
/// （实测 <c>GetParent == 游戏主窗口 hwnd</c>），但**不在游戏窗口的截图里**——
/// Maa 的 FramePool / PrintWindow 只抓主窗口，抓不到这个子对话框。
/// </para>
/// <para>
/// 所以不能用截图 OCR 检测（现有 pipeline 的「客户端更新提示处理」节点因此从来不命中），
/// 必须枚举子窗口。对话框里的「确定」按钮也不是画在图上的，而是藏在 DirectUIHWND 下面的
/// 标准 <c>Button</c> 控件 —— 可以直接 <c>PostMessage(BM_CLICK)</c>，不依赖 DPI / 坐标 / 前台。
/// </para>
/// <para>
/// 全部是 Win32 P/Invoke，不引用 Maa / controller，所以在**连接游戏之前**就能调用：
/// 点确定 → 等游戏退出 → 重新启动 → 再用新句柄连接，不会有「controller 绑着旧 hwnd」的问题。
/// </para>
/// </summary>
public static class ClientUpdateDialog
{
    /// <summary>标准对话框窗口类。</summary>
    public const string DialogClass = "#32770";

    /// <summary>按钮通知父对话框的消息。</summary>
    private const uint WM_COMMAND = 0x0111;

    /// <summary>读窗口标题时用的缓冲区长度。</summary>
    private const int TitleCapacity = 256;

    /// <summary>
    /// 在当前屏幕上找「客户端更新」对话框（不要求一定属于指定父窗口，防止父窗口句柄已变）。
    /// 找到返回对话框句柄，同时用 <paramref name="title"/> 回传实际标题。
    /// </summary>
    public static bool TryFind(out IntPtr dialog, out string title)
    {
        // lambda 不能捕获 out 参数，先用局部变量收集，最后再回传。
        IntPtr found = IntPtr.Zero;
        string foundTitle = string.Empty;

        EnumWindows(
            (hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd))
                {
                    return true;
                }

                var classBuffer = new StringBuilder(64);
                if (GetClassName(hwnd, classBuffer, classBuffer.Capacity) <= 0
                    || !string.Equals(classBuffer.ToString(), DialogClass, StringComparison.Ordinal))
                {
                    return true;
                }

                var titleBuffer = new StringBuilder(TitleCapacity);
                if (GetWindowText(hwnd, titleBuffer, titleBuffer.Capacity) <= 0)
                {
                    return true;
                }

                string text = titleBuffer.ToString();
                if (text.Contains("客户端更新", StringComparison.Ordinal))
                {
                    found = hwnd;
                    foundTitle = text;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);

        dialog = found;
        title = foundTitle;
        return found != IntPtr.Zero;
    }

    /// <summary>
    /// 在对话框里递归找文字为「确定」的标准 Button 控件。
    /// 实测「确定」不在对话框的直接子层，而在 DirectUIHWND 下面，所以要递归。
    /// </summary>
    public static bool TryFindConfirmButton(IntPtr dialog, out IntPtr button)
    {
        IntPtr found = IntPtr.Zero;
        if (dialog != IntPtr.Zero)
        {
            EnumChildWindows(
                dialog,
                (hwnd, _) =>
                {
                var classBuffer = new StringBuilder(64);
                if (GetClassName(hwnd, classBuffer, classBuffer.Capacity) > 0
                    && string.Equals(classBuffer.ToString(), "Button", StringComparison.Ordinal))
                {
                    var textBuffer = new StringBuilder(TitleCapacity);
                    if (GetWindowText(hwnd, textBuffer, textBuffer.Capacity) > 0
                        && textBuffer.ToString().Contains("确定", StringComparison.Ordinal))
                    {
                        found = hwnd;
                        return false;
                    }
                }

                // 往下递归一层（DirectUIHWND 里的标准按钮）。
                if (TryFindConfirmButton(hwnd, out IntPtr nested))
                {
                    found = nested;
                    return false;
                }

                return true;
                },
            IntPtr.Zero);
        }

        button = found;
        return found != IntPtr.Zero;
    }

    /// <summary>
    /// 点「确定」：给对话框发 WM_COMMAND（BN_CLICKED）。
    /// <para>
    /// 实测（2026-12-02）：这个「确定」按钮虽然 class=Button，但被包在 DirectUIHWND 里，
    /// 直接 PostMessage(BM_CLICK) 给它**没反应**；发 WM_COMMAND 给对话框才生效。
    /// 该按钮的 control id 是 0，wParam 低 16 位填 0、高 16 位是通知码 BN_CLICKED(0)，
    /// lParam 填按钮句柄。投递后游戏退出重启。
    /// </para>
    /// </summary>
    public static bool ClickConfirm(IntPtr dialog)
    {
        if (!TryFindConfirmButton(dialog, out IntPtr button))
        {
            return false;
        }

        IntPtr result = PostMessage(dialog, WM_COMMAND, IntPtr.Zero, button);
        return result != IntPtr.Zero;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
