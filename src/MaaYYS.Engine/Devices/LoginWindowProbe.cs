using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MaaYYS.Engine.Devices;

/// <summary>
/// 登录框探测。
/// <para>
/// 阴阳师的登录界面（网易游戏 logo / 扫码登录 / 进入游戏）是**独立顶层窗口**，
/// 类名 <c>MPAY_LOGIN</c>，尺寸约 360×400，并不在游戏主窗口的子窗口树里
/// （<c>EnumChildWindows</c> 对主窗口返回 0 个）。
/// </para>
/// <para>
/// 用途：判断客户端是否已经过完开场动画。主窗口出现得比登录框早很多（实测差 20~35 秒），
/// 而截图会话在开场动画期建立后会锁死在那几帧上（之后画面怎么变都拿不到新帧，
/// OCR 返回空列表）。所以「登录框出现」是一个精确的「可以建会话了」信号。
/// </para>
/// </summary>
public static class LoginWindowProbe
{
    /// <summary>登录框的窗口类名。</summary>
    public const string LoginWindowClass = "MPAY_LOGIN";

    /// <summary>当前屏幕上是否存在可见的登录框窗口。</summary>
    public static bool IsPresent()
    {
        bool found = false;

        EnumWindows(
            (hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd))
                {
                    return true;
                }

                var buffer = new StringBuilder(64);
                if (GetClassName(hwnd, buffer, buffer.Capacity) > 0
                    && string.Equals(buffer.ToString(), LoginWindowClass, StringComparison.Ordinal))
                {
                    found = true;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);

        return found;
    }

    /// <summary>
    /// 找标题匹配 <paramref name="pattern"/> 的可见顶层窗口，返回其标题。
    /// </summary>
    public static bool TryFindTitle(string pattern, out string title)
    {
        title = string.Empty;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        Regex regex;
        try
        {
            regex = new Regex(pattern);
        }
        catch (ArgumentException)
        {
            return false;
        }

        string found = string.Empty;
        EnumWindows(
            (hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd))
                {
                    return true;
                }

                int length = GetWindowTextLength(hwnd);
                if (length <= 0)
                {
                    return true;
                }

                var buffer = new StringBuilder(length + 1);
                if (GetWindowText(hwnd, buffer, buffer.Capacity) > 0 && regex.IsMatch(buffer.ToString()))
                {
                    found = buffer.ToString();
                    return false;
                }

                return true;
            },
            IntPtr.Zero);

        title = found;
        return found.Length > 0;
    }

    /// <summary>
    /// 是否存在标题匹配 <paramref name="pattern"/>（正则）的可见顶层窗口。
    /// <para>
    /// 不经过 MaaToolkit：Toolkit 在进程启动早期、或与游戏权限不一致时可能扫不到窗口，
    /// 而「等窗口出现」这种前置判断不能因为 Toolkit 还没就绪就判失败。
    /// </para>
    /// </summary>
    public static bool HasWindowWithTitle(string pattern) => TryFindTitle(pattern, out _);

    /// <summary>
    /// 取标题匹配 <paramref name="pattern"/> 的可见顶层窗口句柄。
    /// 启动阶段用它把游戏窗口抢到前台 —— 后台窗口的动画/渲染会被系统节流，登录框迟迟不出来。
    /// </summary>
    public static bool TryFindHandle(string pattern, out IntPtr handle)
    {
        handle = IntPtr.Zero;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        Regex regex;
        try
        {
            regex = new Regex(pattern);
        }
        catch (ArgumentException)
        {
            return false;
        }

        IntPtr found = IntPtr.Zero;
        EnumWindows(
            (hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd))
                {
                    return true;
                }

                int length = GetWindowTextLength(hwnd);
                if (length <= 0)
                {
                    return true;
                }

                var buffer = new StringBuilder(length + 1);
                if (GetWindowText(hwnd, buffer, buffer.Capacity) > 0 && regex.IsMatch(buffer.ToString()))
                {
                    found = hwnd;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);

        handle = found;
        return found != IntPtr.Zero;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);
}
