namespace MaaYys.Engine.Ui;

/// <summary>一块屏幕的工作区（已排除任务栏），设备无关像素。</summary>
public readonly record struct ScreenArea(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;

    public double Bottom => Top + Height;
}

/// <summary>窗口外框矩形。</summary>
public readonly record struct WindowArea(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;

    public double Bottom => Top + Height;
}

/// <summary>
/// 窗口摆放的纯计算（P6.4 第二批）：把「记忆里的位置」夹回当前真实存在的屏幕内。
/// <para>
/// 为什么需要：记忆的位置可能来自已经拔掉的显示器（笔记本合盖后外接屏消失、双屏改单屏），
/// 或者用户手动改了配置文件。直接按记忆值摆放，窗口会出现在屏幕外——
/// 任务栏图标点得到，但窗口永远唤不回来，等同于程序丢了。
/// </para>
/// <para>
/// 判定标准不是「矩形相交」而是「标题栏抓得住」：只要标题栏露出够宽、高度完整可见就能拖回来，
/// 哪怕大部分窗口在屏幕外也允许保留（双屏用户常常故意跨屏摆放）。
/// </para>
/// <para>
/// 纯函数、不依赖 WPF，因此能在 Engine 层被单元测试覆盖。
/// </para>
/// </summary>
public static class WindowPlacement
{
    /// <summary>标题栏至少要露出这么宽，否则鼠标抓不住（拖动的最小可用宽度）。</summary>
    public const double MinGripWidth = 160;

    /// <summary>标题栏高度（用于判断标题栏是否完整落在屏幕内）。</summary>
    public const double TitleBarHeight = 40;

    /// <summary>默认窗口尺寸（物理像素基准值，仅在没有屏幕信息时兜底）。</summary>
    public const double DefaultWidth = 1320;

    public const double DefaultHeight = 780;

    /// <summary>
    /// 可用下限的默认值（DIP）。取 MAA v5.16.5 的窗口下限 —— 它的 RootView 是
    /// <c>MinWidth="800" MinHeight="600"</c>，即窗口不允许被拖到比这更小；
    /// 我们照抄这个下限，界面在三栏布局下才不会被挤到截断。
    /// </summary>
    public const double MinUsableWidth = 800;

    public const double MinUsableHeight = 600;

    /// <summary>
    /// 计算本次应当使用的窗口矩形。
    /// </summary>
    /// <param name="left">记忆的左上角 X；null 表示从未记录过（居中）。</param>
    /// <param name="top">记忆的左上角 Y；null 表示从未记录过（居中）。</param>
    /// <param name="width">记忆的宽度。</param>
    /// <param name="height">记忆的高度。</param>
    /// <param name="screens">当前屏幕工作区列表，**第一项为主屏**。</param>
    /// <param name="minWidth">最小宽度（小于此值界面布局会截断）。</param>
    /// <param name="minHeight">最小高度。</param>
    public static WindowArea Fit(
        double? left,
        double? top,
        double width,
        double height,
        IReadOnlyList<ScreenArea> screens,
        double minWidth = MinUsableWidth,
        double minHeight = MinUsableHeight)
    {
        ArgumentNullException.ThrowIfNull(screens);

        if (screens.Count == 0)
        {
            // 拿不到屏幕信息（极早期启动 / 远程会话断开）：按原样摆放，别自己发明坐标
            return new WindowArea(left ?? 0, top ?? 0, Math.Max(width, minWidth), Math.Max(height, minHeight));
        }

        double maxWidth = 0;
        double maxHeight = 0;
        foreach (ScreenArea screen in screens)
        {
            maxWidth = Math.Max(maxWidth, screen.Width);
            maxHeight = Math.Max(maxHeight, screen.Height);
        }

        width = ClampFinite(width, minWidth, maxWidth, DefaultWidth);
        height = ClampFinite(height, minHeight, maxHeight, DefaultHeight);

        // 没有记忆位置：在主屏居中
        if (left is not { } x || top is not { } y)
        {
            return CenterOn(screens[0], width, height);
        }

        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return CenterOn(screens[0], width, height);
        }

        return IsReachable(x, y, width, screens) ? new WindowArea(x, y, width, height) : CenterOn(screens[0], width, height);
    }

    /// <summary>标题栏是否落在某块屏幕的可抓取范围内。</summary>
    public static bool IsReachable(double left, double top, double width, IReadOnlyList<ScreenArea> screens)
    {
        foreach (ScreenArea screen in screens)
        {
            double horizontalOverlap = Math.Min(left + width, screen.Right) - Math.Max(left, screen.Left);
            if (horizontalOverlap < MinGripWidth)
            {
                continue;
            }

            // 标题栏上下都不能被挤出去：Y 为负＝整条标题栏在屏幕上边缘之外，
            // 太小（screen.Bottom - TitleBarHeight 以下）＝标题栏落在屏幕底边之外
            if (top >= screen.Top && top <= screen.Bottom - TitleBarHeight)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>在指定屏幕内居中。</summary>
    public static WindowArea CenterOn(ScreenArea screen, double width, double height)
    {
        double w = Math.Min(width, screen.Width);
        double h = Math.Min(height, screen.Height);
        return new WindowArea(
            Math.Round(screen.Left + ((screen.Width - w) / 2)),
            Math.Round(screen.Top + ((screen.Height - h) / 2)),
            w,
            h);
    }

    private static double ClampFinite(double value, double min, double max, double fallback)
    {
        if (!double.IsFinite(value))
        {
            return Math.Clamp(fallback, min, Math.Max(min, max));
        }

        // 屏幕比最小尺寸还小时（罕见），以最小尺寸为准，否则布局直接截断
        double upper = Math.Max(min, max);
        return Math.Clamp(value, min, upper);
    }
}
