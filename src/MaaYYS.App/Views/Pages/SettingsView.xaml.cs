using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MaaYYS.App.ViewModels;

namespace MaaYYS.App.Views.Pages;

/// <summary>
/// 设置页外壳（P7.1）：左目录 + 右长滚动。
/// <para>
/// 两侧要互相同步，所以滚动定位放在 code-behind 而不是 VM：目录点一下 → 右栏滚到对应分节；
/// 右栏滚到新分节 → 目录高亮跟过去。纯 XAML 做不了「滚动位置 → 选中项」这种反向绑定。
/// </para>
/// </summary>
public partial class SettingsView : UserControl
{
    /// <summary>由代码设置选中项时为 true，避免「点目录 → 滚动 → 反向改选中」自己打自己。</summary>
    private bool _syncingSelection;

    /// <summary>
    /// 代码发起的滚动在此时刻之前不反推高亮。
    /// <para>
    /// 原来是 bool 守卫，会被正文首次排版产生的一串 <c>ExtentHeightChange</c> 提前吃掉，
    /// 真正的滚动事件到时守卫已失效，滚动监听按「视口还在顶部」把高亮改回第一项。
    /// 改成时间窗：布局期间无论来几个事件都跳过。
    /// </para>
    /// </summary>
    private DateTime _suppressSyncUntil;

    /// <summary>还没滚到位的目标分节，配合 <see cref="ApplyPendingScroll"/> 反复校正。</summary>
    private NavigationItem? _pendingSection;

    private int _pendingAttempts;

    public SettingsView()
    {
        InitializeComponent();

        NavList.SelectionChanged += NavList_SelectionChanged;
    }

    /// <summary>
    /// 目录区的滚轮：ListBox 内部那个 ScrollViewer 会把 MouseWheel 吃掉（即使纵向滚动已被禁用），
    /// 外层 <see cref="NavScroll"/> 永远收不到，表现就是「鼠标停在目录上滚不动，只能拖滚动条」。
    /// 这里直接换算成滚动偏移，不依赖事件二次路由。
    /// </summary>
    private void NavList_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        // 目录本来就装得下（ScrollableHeight = 0）：不拦截，让滚轮继续冒泡去滚右侧正文，
        // 否则大窗口下鼠标停在目录上滚轮会「完全没反应」。
        if (NavScroll.ScrollableHeight <= 0)
        {
            return;
        }

        e.Handled = true;
        double lines = SystemParameters.WheelScrollLines;
        // WheelScrollLines = -1 表示「整页滚动」
        double step = lines < 0 ? NavScroll.ViewportHeight : lines * 16.0;
        double target = NavScroll.VerticalOffset - (Math.Sign(e.Delta) * step);
        NavScroll.ScrollToVerticalOffset(Math.Clamp(target, 0, NavScroll.ScrollableHeight));
    }

    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {

        if (_syncingSelection || NavList.SelectedItem is not NavigationItem item)
        {
            return;
        }

        ScrollToSection(item);
    }

    /// <summary>把某个分节滚到视口顶部（必要时先展开）。</summary>
    private void ScrollToSection(NavigationItem item)
    {
        // 折叠的分节只有标题，先展开再量位置，否则算出来的偏移会差一截
        item.IsExpanded = true;
        _pendingSection = item;
        _pendingAttempts = 0;
        ApplyPendingScroll();
    }

    /// <summary>
    /// 逐轮校正目标分节的位置。
    /// <para>
    /// 只滚一次不够：第一次滚动时后面的分节正文可能还没排版，ExtentHeight 之后才长出来，
    /// 目标偏移随之漂移。这里每轮重新量一次，到位（误差 2.5 DIP）就收工，最多 6 轮。
    /// </para>
    /// </summary>
    private void ApplyPendingScroll()
    {
        if (_pendingSection is not { } item)
        {
            return;
        }

        UpdateLayout();

        if (SectionsHost.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement container)
        {
            // 页面刚切过来时容器还没生成（--settings / 程序里的自动跳转就是这条路）
            if (!Continue())
            {
                _pendingSection = null;
            }

            return;
        }

        double top = RelativeTop(container);
        if (Math.Abs(top) <= 2.5)
        {
            // 已经贴到视口上沿，收工；高亮保持为点进来的那一项
            _pendingSection = null;
            return;
        }

        _suppressSyncUntil = DateTime.UtcNow.AddMilliseconds(200);
        BodyScroll.ScrollToVerticalOffset(BodyScroll.VerticalOffset + top);

        if (!Continue())
        {
            _pendingSection = null;
        }
    }

    /// <summary>再排一轮校正；超过次数上限返回 false。</summary>
    private bool Continue()
    {
        if (_pendingAttempts++ >= 6)
        {
            return false;
        }

        Dispatcher.BeginInvoke(new Action(ApplyPendingScroll), DispatcherPriority.Loaded);
        return true;
    }

    private void BodyScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0 && e.ExtentHeightChange == 0)
        {
            return;
        }

        // 代码刚发起的滚动（含它引起的排版连锁）不参与反推高亮
        if (_pendingSection is not null || DateTime.UtcNow < _suppressSyncUntil)
        {
            return;
        }

        SyncSelectionToViewport();
    }

    /// <summary>找出「顶边已经滚过视口上沿」的最后一个分节，把目录高亮挪过去。</summary>
    private void SyncSelectionToViewport()
    {
        NavigationItem? current = null;

        for (int i = 0; i < SectionsHost.Items.Count; i++)
        {
            if (SectionsHost.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
            {
                continue;
            }

            // 24 DIP：约标题栏高度的一半，滚到刚好露头就算进入这一节
            if (RelativeTop(container) <= 24)
            {
                current = SectionsHost.Items[i] as NavigationItem;
            }
            else
            {
                break;
            }
        }

        if (current is null || ReferenceEquals(current, NavList.SelectedItem))
        {
            return;
        }

        _syncingSelection = true;
        try
        {
            NavList.SelectedItem = current;
            NavList.ScrollIntoView(current);
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    /// <summary>元素相对 <see cref="BodyScroll"/> 视口左上角的纵坐标。</summary>
    private double RelativeTop(FrameworkElement element)
    {
        try
        {
            return element.TransformToAncestor(BodyScroll).Transform(new Point(0, 0)).Y;
        }
        catch (InvalidOperationException)
        {
            // 容器刚被过滤掉、已不在可视树里：当作「未知」处理，别让滚动卡住
            return double.MaxValue;
        }
    }
}
