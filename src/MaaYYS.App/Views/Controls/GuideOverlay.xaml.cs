using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaaYYS.App.Services;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.Views.Controls;

/// <summary>
/// 引导遮罩（P6.4 第四批）的交互与摆放。
/// <para>
/// 位置全部由目标控件的实际矩形算出来（<c>TranslatePoint</c>），不存坐标表：
/// 改布局、换字体、改窗口大小之后引导依旧指在正确的控件上。
/// </para>
/// </summary>
public partial class GuideOverlay : UserControl
{
    /// <summary>点了「下一步」（最后一步是「完成」）。</summary>
    public event Action? NextRequested;

    /// <summary>点了「上一步」。</summary>
    public event Action? PreviousRequested;

    /// <summary>点了「跳过引导」，或按了 Esc。</summary>
    public event Action? SkipRequested;

    private const double HolePadding = 6;
    private const double CardGap = 14;
    private const double CardMargin = 16;

    public GuideOverlay()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 显示一步。<paramref name="target"/> 为空时居中显示说明卡、不挖洞
    /// （目标被折叠或滚出视口时也比「指着一个空气」好）。
    /// </summary>
    public void Show(GuideStep step, int index, int total, FrameworkElement? target)
    {
        StepTitle.Text = step.Title;
        StepBody.Text = step.Body;
        StepProgress.Text = string.Format(Strings.T("Code.GuideOverlay.xaml.001", "第 {0} / {1} 步"), index + 1, total);
        NextButton.Content = index >= total - 1 ? Strings.T("Code.GuideOverlay.xaml.002", "完成") : Strings.T("Code.GuideOverlay.xaml.003", "下一步");
        PrevButton.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;

        Card.Visibility = Visibility.Visible;
        Card.UpdateLayout();

        Rect area = new(0, 0, Stage.ActualWidth, Stage.ActualHeight);
        Rect hole = HoleOf(target);

        bool visible = hole.Width > 0 && hole.Height > 0 && hole.IntersectsWith(area);
        OuterRect.Rect = area;
        HoleRect.Rect = visible ? hole : Rect.Empty;
        Dim.Visibility = Visibility.Visible;

        Halo.Width = visible ? hole.Width : 0;
        Halo.Height = visible ? hole.Height : 0;
        Canvas.SetLeft(Halo, visible ? hole.Left : 0);
        Canvas.SetTop(Halo, visible ? hole.Top : 0);
        Halo.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        PlaceCard(visible ? hole : Rect.Empty, area);
    }

    /// <summary>收起（引导结束 / 跳过）。</summary>
    public void Hide()
    {
        Card.Visibility = Visibility.Collapsed;
        Dim.Visibility = Visibility.Collapsed;
        Halo.Visibility = Visibility.Collapsed;
    }

    /// <summary>目标控件相对本层的矩形（外扩 <see cref="HolePadding"/>）。</summary>
    private Rect HoleOf(FrameworkElement? target)
    {
        if (target is null || !target.IsVisible || target.ActualWidth <= 0 || target.ActualHeight <= 0)
        {
            return Rect.Empty;
        }

        Point origin = target.TranslatePoint(new Point(0, 0), Stage);
        return new Rect(
            origin.X - HolePadding,
            origin.Y - HolePadding,
            target.ActualWidth + HolePadding * 2,
            target.ActualHeight + HolePadding * 2);
    }

    /// <summary>
    /// 说明卡贴着洞口放：优先放下方，放不下翻到上方，两头都放不下就压在洞上（居中）。
    /// 水平方向跟着洞口的左边缘，再夹进窗口内，免得窄窗口下卡片被切掉一半。
    /// </summary>
    private void PlaceCard(Rect hole, Rect area)
    {
        double width = Card.ActualWidth > 0 ? Card.ActualWidth : Card.Width;
        double height = Card.ActualHeight;
        double left = hole.IsEmpty
            ? (area.Width - width) / 2
            : Math.Clamp(hole.Left, CardMargin, Math.Max(CardMargin, area.Width - width - CardMargin));

        double below = hole.IsEmpty ? double.NaN : hole.Bottom + CardGap;
        double above = hole.IsEmpty ? double.NaN : hole.Top - CardGap - height;
        double top;

        if (!double.IsNaN(below) && below + height <= area.Height - CardMargin)
        {
            top = below;
        }
        else if (!double.IsNaN(above) && above >= CardMargin)
        {
            top = above;
        }
        else
        {
            top = Math.Clamp((area.Height - height) / 2, CardMargin, Math.Max(CardMargin, area.Height - height - CardMargin));
        }

        Canvas.SetLeft(Card, left);
        Canvas.SetTop(Card, top);
    }

    private void Dim_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // 点遮罩 = 下一步：引导是线性流程，点空白继续比「点了没反应」更像直觉。
        // 想中途退出有明确的「跳过引导」，不会因此被困住。
        NextRequested?.Invoke();
        e.Handled = true;
    }

    private void Next_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke();

    private void Prev_Click(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke();

    private void Skip_Click(object sender, RoutedEventArgs e) => SkipRequested?.Invoke();

    /// <summary>Esc = 跳过（由主窗口转发，键盘焦点不一定在本控件上）。</summary>
    public void RequestSkip() => SkipRequested?.Invoke();
}
