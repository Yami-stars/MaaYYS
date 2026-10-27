using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MaaYys.App.Services;

/// <summary>
/// 界面动效（P6.4 第三批）：页签切换的内容淡入、顶部下划线的滑动、任务链入场与状态点亮。
/// <para>
/// 为什么用代码而不是 XAML 故事板：动效要能被一个开关（设置项 + 系统「显示动画」）随时关掉，
/// 且关掉后**立即**生效。XAML 故事板一旦被 BeginStoryboard 触发就没有统一的收口，
/// 改设置也不会重新加载；走代码就是每次播放前一次 <c>if (!Enabled) return;</c>。
/// </para>
/// <para>
/// 另一个共同点：<c>FillBehavior = Stop</c> + 先把属性的**基准值设成终态**。
/// 这样动画结束后属性回到基准值（也就是终态），不会留下「被动画占着」的属性
/// —— 否则后续代码直接给 Opacity 赋值会被动画的 HoldEnd 值盖掉。
/// </para>
/// </summary>
public static class UiMotion
{
    /// <summary>内容淡入（页签切换 / 设置分类切换）。</summary>
    public const int EnterMs = 180;

    /// <summary>顶部下划线滑动。</summary>
    public const int SlideMs = 200;

    /// <summary>任务状态点亮。</summary>
    public const int FlashMs = 260;

    private static int _durationScale = 1;

    /// <summary>是否播放动效（设置项开关 ∧ 系统「在 Windows 中显示动画」）。</summary>
    public static bool Enabled { get; private set; } = true;

    /// <summary>
    /// 调试用时长倍率（<c>--motion-scale</c>）：把动画拉长到秒级，才能在截图里抓到中间帧。
    /// 动效本身是瞬时的，否则「有没有动画」只能靠读代码判断，截图永远只拍得到终态。
    /// </summary>
    public static int DurationScale
    {
        set => _durationScale = Math.Clamp(value, 1, 20);
    }

    /// <summary>
    /// 系统是否允许动画 —— 对应 SPI_GETCLIENTAREAANIMATION（Windows 设置里的「显示动画」）。
    /// </summary>
    public static bool SystemAllowsMotion => SystemParameters.ClientAreaAnimation;

    /// <summary>按当前设置刷新开关（设置页改了、程序启动时各调一次）。</summary>
    public static void Refresh(bool animationsEnabled)
    {
        // 系统已经替用户做过一次选择时，应用不该越过它 —— 所以这里是与，不是或。
        Enabled = animationsEnabled && SystemAllowsMotion;
    }

    /// <summary>
    /// 内容入场：从 <paramref name="fromX"/> / <paramref name="fromY"/> 处淡入并归位。
    /// </summary>
    public static void Enter(FrameworkElement? element, double fromX = 0, double fromY = 8, int ms = EnterMs)
    {
        if (element is null)
        {
            return;
        }

        TranslateTransform shift = Shift(element);

        // 终态先落到基准值：动效关掉时这两行就是全部效果（直接就位）
        element.Opacity = 1;
        shift.X = 0;
        shift.Y = 0;

        if (!Enabled)
        {
            return;
        }

        Duration duration = Milliseconds(ms);
        Animate(element, UIElement.OpacityProperty, 0, 1, duration);
        Animate(shift, TranslateTransform.XProperty, fromX, 0, duration);
        Animate(shift, TranslateTransform.YProperty, fromY, 0, duration);
    }

    /// <summary>
    /// 点亮：任务状态变化时让状态条「长出来」。只播一次，不做循环呼吸
    /// —— 队列跑起来后同时有若干行在动会一直占着渲染线程。
    /// </summary>
    public static void Flash(FrameworkElement? element, int ms = FlashMs)
    {
        if (element is null)
        {
            return;
        }

        double width = element.Width;
        element.Opacity = 1;
        element.Width = width;

        if (!Enabled)
        {
            return;
        }

        Duration duration = Milliseconds(ms);
        Animate(element, UIElement.OpacityProperty, 0.2, 1, duration);

        // 宽度从 1 长到原宽：看起来像「从左边亮起来」
        if (!double.IsNaN(width) && width > 0)
        {
            Animate(element, FrameworkElement.WidthProperty, 1, width, duration);
        }
    }

    /// <summary>
    /// 把一段指示条移到新位置（顶部页签下划线）：位置与宽度同时过渡。
    /// <paramref name="animate"/> 为 false 时直接落位（首次摆放不该有一次从 0 滑出来的动画）。
    /// </summary>
    public static void MoveTo(FrameworkElement element, double left, double width, bool animate)
    {
        double fromLeft = (double)element.GetValue(Canvas.LeftProperty);
        double fromWidth = element.Width;

        element.SetValue(Canvas.LeftProperty, left);
        element.Width = width;

        if (!animate || !Enabled)
        {
            return;
        }

        Duration duration = Milliseconds(SlideMs);
        Animate(element, Canvas.LeftProperty, fromLeft, left, duration);
        Animate(element, FrameworkElement.WidthProperty, fromWidth, width, duration);
    }

    /// <summary>取（必要时创建）元素的位移变换。</summary>
    private static TranslateTransform Shift(FrameworkElement element)
    {
        if (element.RenderTransform is TranslateTransform existing)
        {
            return existing;
        }

        var created = new TranslateTransform();
        element.RenderTransform = created;
        return created;
    }

    private static void Animate(DependencyObject target, DependencyProperty property, double from, double to, Duration duration)
    {
        var animation = new DoubleAnimation(from, to, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };

        // Stop 而不是默认的 HoldEnd：动画结束后属性回到基准值（终态），不留占用
        animation.FillBehavior = FillBehavior.Stop;
        ((IAnimatable)target).BeginAnimation(property, animation);
    }

    private static Duration Milliseconds(int ms) => new(TimeSpan.FromMilliseconds(ms * _durationScale));
}
