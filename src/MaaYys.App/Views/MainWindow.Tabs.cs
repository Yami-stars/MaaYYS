using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MaaYys.App.Services;
using MaaYys.App.ViewModels;

namespace MaaYys.App.Views;

/// <summary>
/// 顶部页签的过渡动效（P6.4 第三批）：下划线滑动 + 内容淡入。
/// <para>
/// 与托盘 / 窗口几何那部分一样拆成单独的文件，让 <c>MainWindow.xaml.cs</c> 只留界面装配。
/// </para>
/// </summary>
public partial class MainWindow
{
    /// <summary>接上页签动效与动效开关（构造期调用一次）。</summary>
    private void AttachTabMotion()
    {
        // 设置页改了「界面动效」立刻生效：走与托盘图标同一条 SettingsChanged 通道
        UiMotion.Refresh(Settings.Appearance.Animations);
        _viewModel.Workspace.SettingsChanged += (_, _) => UiMotion.Refresh(Settings.Appearance.Animations);

        TopTabs.SelectionChanged += OnTopTabSelectionChanged;

        // 页签容器是布局时才生成的：SelectedItem 在绑定建立那一刻就有了，但那时拿不到容器。
        // 所以 Loaded 之后再摆一次，并允许「没量出宽度就强制同步布局再试一次」。
        Loaded += (_, _) => MoveTabIndicator(animate: false);
    }

    private void OnTopTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 内容淡入：只播「新页面出现」这一段。WPF 的 ContentControl 换 Content 是同步替换，
        // 没有「旧内容退场」这个中间态可以截，硬做只会让切换慢半拍。
        UiMotion.Enter(PageHost, fromY: 10);

        MoveTabIndicator(animate: true);
    }

    /// <summary>
    /// 把下划线挪到当前页签下面。位置由页签容器的实际宽度算出来，
    /// 因此改名 / 加页签都不需要维护一份写死的坐标表。
    /// </summary>
    private void MoveTabIndicator(bool animate, bool allowDefer = true)
    {
        if (TopTabs.SelectedItem is not NavigationItem item)
        {
            TabIndicator.Opacity = 0;
            return;
        }

        FrameworkElement? container = ContainerOf(item);
        if (container is null && TopTabs.IsLoaded)
        {
            // 已经加载过却还拿不到容器：强制同步布局把容器生成出来，再取一次。
            // 只在首次摆放走这条路（一次小列表的同步布局远好过「下划线不出现」或「切换变成瞬移」）
            TopTabs.UpdateLayout();
            container = ContainerOf(item);
        }

        if (container is null)
        {
            // 窗口还没加载完（--tab 在首帧之前指定）：等一次布局，再不行就放弃 ——
            // 下划线不出现只是少个指示，不能因此卡住启动
            if (allowDefer)
            {
                Dispatcher.BeginInvoke(
                    () => MoveTabIndicator(animate: false, allowDefer: false),
                    DispatcherPriority.Loaded);
            }

            return;
        }

        double left = container.TranslatePoint(new Point(0, 0), TopTabs).X;

        // 左右各留 18px，与原先每个页签各自画下划线时的 Margin 一致
        double width = Math.Max(0, container.ActualWidth - 36);

        // 只有「已经摆在某个页签下」才滑过去；首次摆放直接落位，否则会看到一条从 0 宽度长出来的线
        bool slide = animate && TabIndicator.Width > 0;

        TabIndicator.Opacity = 1;
        UiMotion.MoveTo(TabIndicator, left + 18, width, slide);
    }

    private FrameworkElement? ContainerOf(NavigationItem item)
        => TopTabs.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container
           && container.ActualWidth > 0
            ? container
            : null;
}
