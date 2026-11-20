using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MaaYYS.App.Services;
using MaaYYS.App.ViewModels;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.Views.Controls;

/// <summary>
/// 任务链控件（P6.1 从任务页抽出）：任务页左栏与主界面左栏共用。
/// DataContext 必须是 <see cref="TasksViewModel"/>。
/// <para>
/// P6.4 第三批补上任务链的过渡：新任务入场、拖拽落位、状态变化时状态条点亮。
/// </para>
/// </summary>
public partial class TaskQueueView : UserControl
{
    private string? _draggedId;
    private Point _dragStartPoint;
    private TasksViewModel? _viewModel;
    /// <summary>齿轮右击标记：齿轮右击应只开设置面板，由 ContextMenuOpening 据此取消整行动作菜单。</summary>
    private bool _gearRightClicked;

    public TaskQueueView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachQueue();

        // 切走再切回时页面会被重建：Unloaded 解绑，Loaded 再接上（AttachQueue 自己先解后接，
        // 重复调用不会重复订阅）
        Loaded += (_, _) => AttachQueue();
        Unloaded += (_, _) => DetachQueue();
    }

    // ---- 任务链过渡动效 ----

    /// <summary>接上队列变更与任务状态变更（换 DataContext 时先解绑旧的）。</summary>
    private void AttachQueue()
    {
        DetachQueue();

        if (DataContext is not TasksViewModel viewModel)
        {
            return;
        }

        _viewModel = viewModel;
        viewModel.Queue.CollectionChanged += OnQueueCollectionChanged;
        foreach (QueueItemViewModel item in viewModel.Queue)
        {
            item.PropertyChanged += OnQueueItemPropertyChanged;
        }
    }

    private void DetachQueue()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.Queue.CollectionChanged -= OnQueueCollectionChanged;
        foreach (QueueItemViewModel item in _viewModel.Queue)
        {
            item.PropertyChanged -= OnQueueItemPropertyChanged;
        }

        _viewModel = null;
    }

    private void OnQueueCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            // 队列也可能被后台（定时任务等）改动：界面回调一律回到 UI 线程
            Dispatcher.BeginInvoke(() => OnQueueCollectionChanged(sender, e));
            return;
        }

        if (e.OldItems is not null)
        {
            foreach (object? removed in e.OldItems)
            {
                if (removed is QueueItemViewModel item)
                {
                    item.PropertyChanged -= OnQueueItemPropertyChanged;
                }
            }
        }

        if (e.NewItems is not null)
        {
            foreach (object? added in e.NewItems)
            {
                if (added is QueueItemViewModel item)
                {
                    item.PropertyChanged += OnQueueItemPropertyChanged;
                    AnimateEntrance(item);
                }
            }
        }
    }

    /// <summary>
    /// 新任务入场：从左侧滑入并淡入。只在**新增**时播 —— 用 Loaded 事件做的话，
    /// 滚动列表导致容器重建时也会重播一次，那不是「新任务来了」而是「列表重绘了」。
    /// </summary>
    private void AnimateEntrance(QueueItemViewModel item)
    {
        Dispatcher.BeginInvoke(
            () =>
            {
                if (QueueList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container)
                {
                    UiMotion.Enter(container, fromX: -14, fromY: 0, ms: 200);
                }
            },
            DispatcherPriority.Loaded);
    }

    /// <summary>任务状态变了：让左侧状态条「长出来」一次（队列推进到哪一行一眼看得出）。</summary>
    private void OnQueueItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.Equals(e.PropertyName, nameof(QueueItemViewModel.Status))
            || sender is not QueueItemViewModel item)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnQueueItemPropertyChanged(sender, e));
            return;
        }

        if (QueueList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container
            && FindStatusBar(container) is { } bar)
        {
            UiMotion.Flash(bar);
        }
    }

    /// <summary>
    /// 找 DataTemplate 里那条状态条：具名元素在模板里，只能通过 ContentPresenter 的
    /// ContentTemplate.FindName 取（VisualTreeHelper 按类型找会先撞上外层容器）。
    /// </summary>
    private static Border? FindStatusBar(DependencyObject container)
    {
        if (FindChild<ContentPresenter>(container) is not { } presenter)
        {
            return null;
        }

        return presenter.ContentTemplate?.FindName("StatusBar", presenter) as Border;
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            if (FindChild<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    // ---- 拖拽排序 ----

    /// <summary>
    /// 点任务名＝切换「这一条参不参与运行」（P6.37）。只改勾选，不动设置面板 ——
    /// 打开设置是点行内空白或齿轮那条路。这里在 Preview 阶段把事件吃掉，
    /// ListBoxItem 就不会把它当成一次选中（否则点一下名字，右边面板也跟着跳）。
    /// </summary>
    private void Name_PreviewDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: QueueItemViewModel vm })
        {
            return;
        }

        e.Handled = true;
        vm.IsEnabled = !vm.IsEnabled;
    }

    private void QueueList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _draggedId = null;
        ListBoxItem? item = FindListBoxItem(e.OriginalSource as DependencyObject);
        if (item?.DataContext is QueueItemViewModel vm)
        {
            _draggedId = vm.Id;
            _dragStartPoint = e.GetPosition(QueueList);
        }
    }

    private void QueueList_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedId is null)
        {
            return;
        }

        Point pos = e.GetPosition(QueueList);
        if (Math.Abs(pos.X - _dragStartPoint.X) > 4 || Math.Abs(pos.Y - _dragStartPoint.Y) > 4)
        {
            DragDrop.DoDragDrop(QueueList, _draggedId, DragDropEffects.Move);
        }
    }

    private void QueueList_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(string)) is string)
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void QueueList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(string)) is not string draggedId || string.IsNullOrEmpty(draggedId))
        {
            e.Handled = true;
            return;
        }

        Point point = e.GetPosition(QueueList);
        int targetIndex = IndexOfItemAt(point);
        if (DataContext is TasksViewModel viewModel)
        {
            viewModel.MoveInstanceTo(draggedId, targetIndex);

            // 落位：被拖动的那一行再滑进来一次，明确「它到这儿了」
            QueueItemViewModel? moved = viewModel.Queue.FirstOrDefault(q => q.Id == draggedId);
            if (moved is not null)
            {
                AnimateEntrance(moved);
            }
        }

        _draggedId = null;
        e.Handled = true;
    }

    private int IndexOfItemAt(Point point)
    {
        for (int i = 0; i < QueueList.Items.Count; i++)
        {
            if (QueueList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container)
            {
                continue;
            }

            Point topLeft = container.TransformToAncestor(QueueList).Transform(new Point(0, 0));
            if (point.Y < topLeft.Y + container.ActualHeight / 2)
            {
                return i;
            }
        }

        return QueueList.Items.Count - 1;
    }

    private static ListBoxItem? FindListBoxItem(DependencyObject? obj)
    {
        while (obj is not null and not ListBoxItem)
        {
            obj = VisualTreeHelper.GetParent(obj);
        }

        return obj as ListBoxItem;
    }

    // ---- 添加任务（⊕ → Popup 任务目录） ----

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        // PlacementTarget 在代码里设：Popup 不在可视树内，XAML 的 ElementName 绑定不可靠
        CatalogPopup.PlacementTarget = AddToggle;
        CatalogPopup.IsOpen = true;
    }

    private void CatalogList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0)
        {
            return;
        }

        if (e.AddedItems[0] is TaskCatalogItem item && DataContext is TasksViewModel viewModel)
        {
            viewModel.AddTaskCommand.Execute(item.Name);
        }

        CatalogList.SelectedIndex = -1;   // 允许重复添加同类实例
        CatalogPopup.IsOpen = false;
    }

    // ---- 齿轮提示 ----

    /// <summary>
    /// 齿轮悬停提示（需求2/P6.9）：四行 —— 左键 / 任务设置 / 右键 / 单次运行…删除，键名加粗。
    /// <para>
    /// 内容在弹出前按**当前语言**现搭。写死在 DataTemplate 里是不行的：模板内的
    /// <c>{l10n:Loc}</c> 只在模板实例化那一刻取一次值，界面切成英文后提示框仍然留着中文
    /// （实测 en-US 下就是这样）。按语言缓存一次，语言没变就不重建。
    /// </para>
    /// </summary>
    private void Gear_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not Button { ToolTip: ToolTip tip } || Equals(tip.Tag, Strings.Language))
        {
            return;
        }

        tip.Tag = Strings.Language;
        tip.Content = BuildGearTipContent();
    }

    private static StackPanel BuildGearTipContent()
    {
        StackPanel panel = new();
        panel.Children.Add(GearTipLine(Strings.T("TaskQueueView.RowTip.Left"), bold: true, new Thickness(0)));
        panel.Children.Add(GearTipLine(Strings.T("TaskQueueView.RowTip.LeftDetail"), bold: false, new Thickness(0, 2, 0, 0)));
        panel.Children.Add(GearTipLine(Strings.T("TaskQueueView.RowTip.Right"), bold: true, new Thickness(0, 8, 0, 0)));
        panel.Children.Add(GearTipLine(Strings.T("TaskQueueView.RowTip.RightDetail"), bold: false, new Thickness(0, 2, 0, 0)));
        return panel;
    }

    private static TextBlock GearTipLine(string text, bool bold, Thickness margin) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 430,
        Margin = margin,
    };

    /// <summary>
    /// 右键齿轮：与左键一样直接打开该任务的设置面板（需求5：设定只从齿轮进，
    /// 点任务所在的行只做高亮，不再顺手弹设置）。并记下标记，交给 ListBoxItem 的
    /// ContextMenuOpening 据此取消整行动作菜单（ContextMenuService 即便事件被标记已处理
    /// 仍会弹菜单，只能在这里拦截）。
    /// </summary>
    private void Gear_PreviewRightDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QueueItemViewModel item }
            && DataContext is TasksViewModel tasks)
        {
            _gearRightClicked = true;
            // 保险：若 ContextMenuOpening 因故未触发，300ms 后复位，避免标志卡住后续行右击
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _gearRightClicked = false);
            tasks.EditItemCommand.Execute(item);
            e.Handled = true;
        }
    }

    /// <summary>
    /// 整行右键菜单即将打开时：若本次右键来自齿轮，则取消菜单（齿轮右击只开设置面板）。
    /// 行主体右击时 <see cref="_gearRightClicked"/> 为 false，菜单正常弹出。
    /// </summary>
    public void QueueItem_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_gearRightClicked)
        {
            _gearRightClicked = false;
            e.Handled = true;
        }
    }

}
