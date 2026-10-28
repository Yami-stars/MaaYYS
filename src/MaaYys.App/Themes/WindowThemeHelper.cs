using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MaaYys.App.Themes;

/// <summary>
/// 让系统标题栏跟上主题（P6.4）。
/// <para>
/// WPF 只管客户区，标题栏是 DWM 画的：暗色主题下若不管它，就会出现
/// 「白标题栏 + 黑内容区」的割裂观感。做法是给窗口发 DWM 属性：
/// Win10 1809+ 用 <c>DWMWA_USE_IMMERSIVE_DARK_MODE</c>，
/// Win11 22000+ 再额外指定标题栏/文字/边框的颜色（与主题资源同源，不另写死一套颜色）。
/// </para>
/// <para>
/// 所有调用都是「不支持就失败」，失败一律静默 —— 老系统上最差也只是标题栏保持系统色，
/// 不该因为美化影响程序可用性。
/// </para>
/// </summary>
internal static class WindowThemeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;        // Win10 20H1+
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;  // Win10 1809–1909
    private const int DwmwaBorderColor = 34;                 // Win11 22000+
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    /// <summary>
    /// 去掉标题栏左上角那枚图标（P6.18）。
    /// <para>
    /// 对话框里不写 <c>Window.Icon</c> 并不等于「没有图标」：WPF 会回落到 exe 的图标
    /// （csproj 里配了 <c>ApplicationIcon</c>），标题栏照样顶着那枚 MaaYys 图标。
    /// 塞一张 1×1 全透明位图，图标位就真的空了。
    /// </para>
    /// </summary>
    public static void HideTitleBarIcon(Window window)
        => window.Icon = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);

    /// <summary>挂到窗口上：初始化完成后应用一次，之后每次主题变化重新应用。</summary>
    public static void Attach(Window window)
    {
        EventHandler handler = (_, _) => Apply(window);
        ThemeManager.Changed += handler;

        // 句柄只在 SourceInitialized 之后才存在，所以这个订阅是**无条件**的。
        // 早先写成「已初始化就不订阅」的 if/else —— 对话框在构造函数里调用时 XAML 已经加载完
        // （IsInitialized 为 true）但 HWND 还没建，于是 Apply 里 hwnd==0 直接返回，
        // 之后再也没人调它，暗色下弹窗就顶着一条白标题栏。
        window.SourceInitialized += (_, _) => Apply(window);
        if (window.IsInitialized)
        {
            Apply(window);
        }

        window.Closed += (_, _) => ThemeManager.Changed -= handler;
    }

    private static void Apply(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        bool dark = ThemeManager.Current == ThemeKind.Dark;
        int flag = dark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref flag, sizeof(int)) != 0)
        {
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref flag, sizeof(int));
        }

        ApplyColors(hwnd);
    }

    /// <summary>Win11：把标题栏/标题文字/边框配色对齐主题资源；旧系统上三个调用都返回失败，忽略即可。</summary>
    private static void ApplyColors(IntPtr hwnd)
    {
        if (!TryColor("WindowBackgroundColor", out Color caption)
            || !TryColor("ForegroundPrimaryColor", out Color text)
            || !TryColor("BorderColor", out Color border))
        {
            return;
        }

        int captionRef = ToColorRef(caption);
        int textRef = ToColorRef(text);
        int borderRef = ToColorRef(border);
        DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionRef, sizeof(int));
        DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref textRef, sizeof(int));
        DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderRef, sizeof(int));
    }

    private static bool TryColor(string key, out Color color)
    {
        if (Application.Current?.TryFindResource(key) is Color found)
        {
            color = found;
            return true;
        }

        color = default;
        return false;
    }

    /// <summary>Color → COLORREF（0x00BBGGRR，注意与 WPF 的 ARGB 相反）。</summary>
    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
