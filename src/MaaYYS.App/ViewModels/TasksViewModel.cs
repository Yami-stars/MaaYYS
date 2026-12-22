using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using MaaYYS.App.Localization;
using MaaYYS.App.Services;
using MaaYYS.Engine;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Execution;
using MaaYYS.Engine.Localization;
using MaaYYS.Engine.Logging;

namespace MaaYYS.App.ViewModels;

/// <summary>可用任务目录项（「添加任务」下拉用）。</summary>
public sealed class TaskCatalogItem
{
    public TaskCatalogItem(string name, string displayName)
    {
        Name = name;
        DisplayName = displayName;
    }

    public string Name { get; }

    public string DisplayName { get; }
}

/// <summary>
/// 底栏页签（常规设置 / 高级设置）的标题项。
/// 单独包一层是为了「只换文字、不换对象」：切语言时若替换集合元素，ListBox 会重建容器，
/// 选中项跟着被清成 -1，两块设置面板同时不可见 —— 页面看起来就是一片空白。
/// </summary>
public sealed class SubTabItem : ViewModelBase
{
    private string _title = string.Empty;
    private bool _isEnabled = true;

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    /// <summary>P6.44：是否可点由当前任务决定 —— 只有「打开游戏」禁用「高级设置」。</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }
}

/// <summary>中间信息区的一张卡片（需求3）：游戏版本 / 活动剩余时间等。先填测试数据。</summary>
public sealed class GameInfoCard
{
    public GameInfoCard(string title, string value, string? detail = null, bool urgent = false)
    {
        Title = title;
        Value = value;
        Detail = detail;
        IsUrgent = urgent;
    }

    public string Title { get; }

    public string Value { get; }

    public string? Detail { get; }

    /// <summary>是否紧急（剿灭未做 / 信用将满等），卡片右上角显示红色圆点提醒。</summary>
    public bool IsUrgent { get; }

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

/// <summary>选项面板里的一个可选项（select 的 case / checkbox 的一格）。</summary>
public sealed class ChoiceItemViewModel : ViewModelBase
{
    private readonly Action<bool> _onCheckChanged;
    private bool _isChecked;

    public ChoiceItemViewModel(OptionChoice choice, bool isChecked, Action<bool>? onCheckChanged = null)
    {
        Name = choice.Name;
        Label = choice.Label;
        Description = choice.Description;
        _isChecked = isChecked;
        _onCheckChanged = onCheckChanged ?? (_ => { });
    }

    public string Name { get; }

    public string Label { get; }

    public string? Description { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
            {
                _onCheckChanged(value);
            }
        }
    }
}

/// <summary>
/// 参数说明「值不值得露出来」的判定（P6.18）。
/// <para>
/// interface.json 里几乎每个参数都带 description，但绝大多数只是把标签换个说法
/// （「填写分组预设名称」「是否启用金币加成」）—— 逐个挂问号等于给设置面板撒了一遍麻子，
/// 用户读到的信息量还是零。真正值得占一个问号的只有**填写格式**类说明：
/// 像「目标祝福」那条正则写法，不点开根本猜不到怎么填。
/// </para>
/// <para>
/// 判据放在这里而不是界面上：界面只负责「有就显示问号」，改判据不用碰 XAML。
/// </para>
/// </summary>
internal static class OptionHelp
{
    /// <summary>
    /// 说明里带「格式」/ "format" 才算格式说明（全量任务定义里目前只有「目标祝福」一处）。
    /// 这里读的是资源文件里的说明文本（数据，不参与 UI 翻译），D3 顺手补上英文关键词，
    /// 免得以后换成英文任务定义时问号图标全部消失。
    /// </summary>
    public static bool IsWorthShowing(string? description)
        => !string.IsNullOrWhiteSpace(description)
           && (description.Contains("格式", StringComparison.Ordinal)
               || description.Contains("format", StringComparison.OrdinalIgnoreCase));
}

/// <summary>input 类型的一行输入。</summary>
public sealed class InputRowViewModel : ViewModelBase
{
    private readonly Action<string> _onChanged;
    private string _value;

    public InputRowViewModel(OptionInputField field, string value, Action<string> onChanged)
    {
        Field = field;
        _value = value;
        _onChanged = onChanged;
    }

    public OptionInputField Field { get; }

    public string Label => Field.Label;

    /// <summary>问号徽标 / 输入框的提示文字（P6.17）：没有说明就不弹提示。</summary>
    public string? TooltipText => string.IsNullOrWhiteSpace(Field.Description) ? null : Field.Description;

    /// <summary>只有格式说明才显示问号（P6.18，判据见 <see cref="OptionHelp"/>）。</summary>
    public bool ShowHelp => OptionHelp.IsWorthShowing(Field.Description);

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                _onChanged(value);
            }
        }
    }
}

/// <summary>选项面板的一行（已按当前取值展开，见 <see cref="TaskOptionDefinition"/>）。</summary>
public sealed class OptionRowViewModel : ViewModelBase
{
    private int _selectedIndex;
    private readonly Action<string?> _onSelectChanged;

    public OptionRowViewModel(
        TaskOptionDefinition definition,
        IReadOnlyList<string> currentValues,
        IReadOnlyList<InputRowViewModel> inputs,
        Action<string?> onSelectChanged,
        Action<bool> onCheckChanged)
    {
        Definition = definition;
        Inputs = new ObservableCollection<InputRowViewModel>(inputs);
        _onSelectChanged = onSelectChanged;

        Choices = new ObservableCollection<ChoiceItemViewModel>(
            definition.Choices.Select(c => new ChoiceItemViewModel(
                c, currentValues.Contains(c.Name, StringComparer.Ordinal),
                definition.IsCheckbox ? onCheckChanged : null)));

        _selectedIndex = definition.IsCheckbox ? -1 : IndexOf(currentValues.FirstOrDefault());
    }

    public TaskOptionDefinition Definition { get; }

    public string Key => Definition.Key;

    public string Label => Definition.Label;

    public string? Description => Definition.Description;

    /// <summary>只有格式说明才显示问号（P6.18，判据见 <see cref="OptionHelp"/>）。</summary>
    public bool ShowHelp => OptionHelp.IsWorthShowing(Description);

    /// <summary>
    /// 悬浮提示（P6.17）：只承载 interface.json 里写的说明；没有说明时返回 null，
    /// 行内控件也就不弹提示 —— 原来回落成「选项类型：单选」，对用户是噪音。
    /// </summary>
    public string? TooltipText => string.IsNullOrWhiteSpace(Description) ? null : Description;

    public int Indent => Definition.Indent;

    /// <summary>嵌套缩进（直接绑到行容器的 Margin）。</summary>
    public System.Windows.Thickness IndentMargin => new(Indent, 0, 0, 0);

    public bool IsSelect => Definition.IsSelect;

    public bool IsCheckbox => Definition.IsCheckbox;

    public bool IsInput => Definition.IsInput;

    public bool IsSwitch => Definition.IsSwitch;

    public bool IsSingleChoice => IsSelect || Definition.IsSwitch;

    /// <summary>非开关行才单独占一行显示标签。</summary>
    public bool ShowLabelRow => !IsSwitch;

    /// <summary>
    /// 开关的勾选态（P6.15）：第一个 case 视为「开」。
    /// MAA 的 switch 固定是 <c>[Yes, No]</c> 两个 case，勾上 → 选 Yes，取消 → 选 No；
    /// 只有单个 case 的畸形定义取消时回落到 -1（跟随默认）。
    /// </summary>
    public bool SwitchChecked
    {
        get => SelectedIndex == 0;
        set
        {
            if (value == SwitchChecked)
            {
                return;
            }

            SelectedIndex = value ? 0 : RawChoices.Count > 1 ? 1 : -1;
        }
    }

    public IReadOnlyList<OptionChoice> RawChoices => Definition.Choices;

    public ObservableCollection<ChoiceItemViewModel> Choices { get; }

    public ObservableCollection<InputRowViewModel> Inputs { get; }

    /// <summary>select/switch 的选中项；-1 表示「跟随默认 / 不改动」。</summary>
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (!SetProperty(ref _selectedIndex, value))
            {
                return;
            }

            // 勾选框只认 SelectedIndex，值从别处（切页签 / 恢复默认）改回来时要跟着动
            OnPropertyChanged(nameof(SwitchChecked));

            if (IsSingleChoice)
            {
                _onSelectChanged(value >= 0 && value < RawChoices.Count ? RawChoices[value].Name : null);
            }
        }
    }

    private int IndexOf(string? name)
        => string.IsNullOrEmpty(name)
            ? -1
            : RawChoices.ToList().FindIndex(c => string.Equals(c.Name, name, StringComparison.Ordinal));
}

/// <summary>「全局选项」面板里的一个设置分组（对应 interface.json 的 setting 段）。</summary>
public sealed class GlobalOptionSectionViewModel : ViewModelBase
{
    public GlobalOptionSectionViewModel(string label, string? description)
    {
        Label = label;
        Description = description;
    }

    public string Label { get; }

    public string? Description { get; }

    /// <summary>只有格式说明才显示问号（P6.18，判据见 <see cref="OptionHelp"/>）。</summary>
    public bool ShowHelp => OptionHelp.IsWorthShowing(Description);

    /// <summary>分组标题后的问号提示（P6.17）。</summary>
    public string? TooltipText => Description;

    public ObservableCollection<OptionRowViewModel> Rows { get; } = [];
}

/// <summary>
/// 任务页（P3.4 参数面板 + P5.1 任务队列）：
/// <para>
/// 左侧任务队列（有序、可同类多实例 / 重命名 / 拖拽排序 / 启用、运行态着色）；
/// 右侧编辑选中队列项的参数；底部是编译出的 <c>pipeline_override</c> 预览（P5 投递任务时传它）。
/// </para>
/// <para>
/// 参数面板完全由 <c>interface.json</c> 的 option 定义驱动，新增选项不用改界面代码。
/// 编辑直接写回 <see cref="TaskSelection"/>（队列项持有其引用），变更后统一落盘。
/// </para>
/// </summary>
public sealed class TasksViewModel : ViewModelBase, IDisposable
{
    private readonly InstanceWorkspace? _workspace;
    private readonly QueueRunService? _runner;
    private readonly SynchronizationContext? _uiContext;

    private string _lastRunSummary = string.Empty;

    private bool _loading;
    private QueueItemViewModel? _selectedQueueItem;
    private QueueItemViewModel? _highlightedItem;
    private int _selectedRightTab;

    public TasksViewModel()
        : this(null)
    {
    }

    public TasksViewModel(InstanceWorkspace? workspace, ExecutionOptions? executionOptions = null)
    {
        _workspace = workspace;
        _runner = workspace?.Runner;
        _uiContext = SynchronizationContext.Current;

        // P6.41：「打开游戏」任务的常规设置是 MAA 式连接面板（全局共用选项），
        // 单独一个 VM 管数据与落盘，切任务时由 IsStartGameTask 决定显不显示。
        StartGame = new StartGameSettingsViewModel(workspace);

        // 需求2：右侧运行日志列表（只显示任务流程），随页面生命周期轮询实例日志缓冲
        TaskLog = new TaskLogViewModel(workspace);

        if (_runner is not null)
        {
            _runner.ItemStatusChanged += OnItemStatusChanged;
            _runner.StateChanged += OnExecutorStateChanged;
        }

        if (workspace is not null)
        {
            workspace.CurrentChanged += OnWorkspaceCurrentChanged;

            // 「切换配置」页可以直接改 Current / 增删配置组，本页要跟着换队列，
            // 否则设置里切了配置，回到任务页还是旧的任务列表。
            workspace.Configurations.Changed += OnConfigurationsChanged;
        }

        ResetTaskCommand = new RelayCommand(_ => ResetTaskOptions(), _ => SelectedQueueItem is not null && OptionRows.Count > 0);
        ResetAllCommand = new RelayCommand(_ => ResetAllOptions(), _ => Queue.Any(q => q.Options.Count > 0));
        AddTaskCommand = new RelayCommand(p => AddTaskToQueue((string)p!), _ => AvailableTasks.Any());
        RunQueueCommand = new RelayCommand(_ => StartRun(), _ => CanStartRun);
        StopRunCommand = new RelayCommand(_ => StopRun(), _ => IsBusy);
        PauseResumeCommand = new RelayCommand(_ => TogglePause(), _ => IsBusy);

        // 底栏页签文案跟随语言：默认值先填好，之后由 LanguageChanged 就地换字
        RefreshSubTabs();
        Strings.LanguageChanged += OnLanguageChanged;

        // P6.2 前先把 MAA 式任务卡的三个动作补齐（齿轮只做「定位到该任务」）
        SelectAllCommand = new RelayCommand(_ => SetAllEnabled(true), _ => Queue.Count > 0);
        DeselectAllCommand = new RelayCommand(_ => SetAllEnabled(false), _ => Queue.Any(q => q.IsEnabled));
        EditItemCommand = new RelayCommand(p =>
        {
            if (p is QueueItemViewModel item)
            {
                // 齿轮点击：高亮该行 + 把右侧设置面板切到该项
                // （显式再设一次 SelectedQueueItem：行体点击已同步过，但齿轮可能在
                //  高亮已是该项、面板却没跟上的边界情况下被点到，这里补一刀保险）
                HighlightedItem = item;
                SelectedQueueItem = item;
            }
        });

        if (workspace is not null && workspace.Resources.Config is not null)
        {
            foreach (TaskConfiguration group in workspace.Configurations.Configurations)
            {
                ConfigurationNames.Add(group.Name);
            }

            _selectedConfiguration = workspace.Configurations.Current ?? ConfigurationNames.FirstOrDefault() ?? string.Empty;
        }

        LoadCatalog();
        LoadQueue();
        RebuildGlobalOptionRows();
        LoadGameInfo();
    }

    /// <summary>P6.41：「打开游戏」任务的常规设置面板（连接配置，多任务共用）。</summary>
    public StartGameSettingsViewModel StartGame { get; }

    /// <summary>
    /// 当前选中的是不是「打开游戏」任务。MAA 把连接配置挂在这个任务下，
    /// 标题写着「以下选项为多任务共用」；其余任务仍走 interface.json 的参数列表。
    /// </summary>
    public bool IsStartGameTask => string.Equals(
        SelectedQueueItem?.Name?.Trim(), "打开游戏", StringComparison.Ordinal);

    /// <summary>其余任务的参数列表（与 <see cref="IsStartGameTask"/> 互斥显示）。</summary>
    public bool HasTaskOptionRows => !IsStartGameTask;

    /// <summary>
    /// 当前选中的是不是「肝绘卷」——该任务有风险，设置页底部要挂一条红色大字提醒。
    /// 判定用队列项显示名而非入口名：两者在肝绘卷上一致（name="肝绘卷"），
    /// 且重命名后要把警示撤掉（用户改了名就不再强调，避免误挂到别的任务上）。
    /// </summary>
    public bool IsRiskyTask => string.Equals(
        SelectedQueueItem?.DisplayName?.Trim(), "肝绘卷", StringComparison.Ordinal);

    /// <summary>风险提示文案（跟随语言，切语言时由 <see cref="OnLanguageChanged"/> 重取）。</summary>
    public string RiskWarningText { get; private set; } = Strings.T("TasksView.RiskWarning", "有风险，风险自负");

    /// <summary>连接须知的彩虹强调条文案（逐字上色控件 RainbowTextBlock 用，切语言重取）。</summary>
    public string RainbowTipText { get; private set; } = Strings.T("TasksView.StartGame.Notice.Tip", string.Empty);

    public ObservableCollection<string> ConfigurationNames { get; } = [];

    private string _selectedConfiguration = string.Empty;

    /// <summary>当前编辑的配置组（切换即重新加载队列与参数值）。</summary>
    public string SelectedConfiguration
    {
        get => _selectedConfiguration;
        set
        {
            if (!SetProperty(ref _selectedConfiguration, value) || _loading)
            {
                return;
            }

            _workspace?.Configurations.SetCurrent(value);
            LoadCatalog();
            LoadQueue();
            RebuildGlobalOptionRows();
        }
    }

    /// <summary>任务队列（顺序即执行顺序，可拖拽重排）。</summary>
    public ObservableCollection<QueueItemViewModel> Queue { get; } = [];

    /// <summary>中间信息区的卡片集合（需求3）：游戏版本 / 活动剩余时间等（当前为测试数据）。</summary>
    public ObservableCollection<GameInfoCard> GameInfoCards { get; } = [];

    /// <summary>右侧「运行日志」列表（需求2）：只显示任务流程，轮询实例日志缓冲。</summary>
    public TaskLogViewModel TaskLog { get; }

    /// <summary>所有可加入队列的任务（「添加任务」来源）。</summary>
    public ObservableCollection<TaskCatalogItem> AvailableTasks { get; } = [];

    public ObservableCollection<OptionRowViewModel> OptionRows { get; } = [];

    /// <summary>
    /// 全局选项面板的分组（对应 interface.json 的 setting 段，MXU setting 扩展）。
    /// 没有定义 setting 时为空，界面自动隐藏该 Tab。
    /// </summary>
    public ObservableCollection<GlobalOptionSectionViewModel> GlobalSections { get; } = [];

    /// <summary>
    /// 底栏二级页签的标题（MAA 的「常规设置 / 高级设置」）。
    /// 用集合而不是 static 数组：切到英文后要把这两条文字换掉。
    /// </summary>
    public ObservableCollection<SubTabItem> SubTabs { get; } = [];

    private void RefreshSubTabs()
    {
        string regular = Strings.T("TasksView.SubTab.Regular");
        string advanced = Strings.T("TasksView.SubTab.Advanced");

        if (SubTabs.Count != 2)
        {
            SubTabs.Clear();
            SubTabs.Add(new SubTabItem());
            SubTabs.Add(new SubTabItem());
        }

        SubTabs[0].Title = regular;
        SubTabs[0].IsEnabled = true;
        SubTabs[1].Title = advanced;
        // 高级设置始终可点：普通任务是全局选项，「打开游戏」是账号管理（2026-11-18 起）。
        SubTabs[1].IsEnabled = true;
    }

    /// <summary>任务切换时同步右侧面板：现在两种任务都允许高级页，无需再强制收回常规设置。</summary>
    private void SyncSubTabAvailability()
    {
        if (SubTabs.Count < 2)
        {
            return;
        }

        SubTabs[1].IsEnabled = true;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // 只刷新条目文字，不重建集合：重建会让「完成后」下拉丢掉选中项
        AfterCompletionOptions.Refresh();
        RefreshSubTabs();
        // 风险提示文案跟着语言走
        RiskWarningText = Strings.T("TasksView.RiskWarning", "有风险，风险自负");
        OnPropertyChanged(nameof(RiskWarningText));
        RainbowTipText = Strings.T("TasksView.StartGame.Notice.Tip", string.Empty);
        OnPropertyChanged(nameof(RainbowTipText));
        // 中间信息区是 ObservableCollection：构造时填进去的字符串不会因语言事件重取
        LoadGameInfo();
    }

    /// <summary>右侧面板当前选中的页（0=常规设置，1=高级设置）。</summary>
    public int SelectedRightTab
    {
        get => _selectedRightTab;
        set
        {
            // ListBox 在 ItemsSource 还没接上时会把选中项重置成 -1 并回写。
            // 接受这个值会让两块设置面板同时不可见 —— 中间栏看起来是一片空白。
            // 两种任务都允许 0/1 自由切换：普通任务是全局选项，「打开游戏」是账号管理。
            if (value < 0 || value > 1)
            {
                return;
            }

            if (SetProperty(ref _selectedRightTab, value))
            {
                OnPropertyChanged(nameof(IsRegularTab));
                OnPropertyChanged(nameof(IsAdvancedTab));
            }
        }
    }

    public bool IsRegularTab => _selectedRightTab == 0;

    public bool IsAdvancedTab => _selectedRightTab == 1;

    /// <summary>实例列表（「多任务共用」区的下拉；与实例页同一份数据源）。</summary>
    public ObservableCollection<InstanceViewModel>? Instances => _workspace?.Instances;

    /// <summary>当前投递目标实例。</summary>
    public InstanceViewModel? CurrentInstance
    {
        get => _workspace?.Current;
        set
        {
            if (_workspace is null || value is null || ReferenceEquals(_workspace.Current, value))
            {
                return;
            }

            _workspace.Current = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanRunOnCurrentInstance));

            // 换实例 = 换设备类型（桌面版 / 安卓），「添加任务」目录里可用的任务跟着变
            LoadCatalog();
        }
    }

    /// <summary>当前实例是否已连接（未连接时 Link Start 会给出原因）。</summary>
    public bool CanRunOnCurrentInstance => _workspace?.Current?.State == InstanceState.Connected;

    private string _globalPreview = "{}";

    /// <summary>全局选项编译后的 <c>pipeline_override</c>（预览用，展示全局层对所有任务的贡献）。</summary>
    public string GlobalPreview
    {
        get => _globalPreview;
        private set => SetProperty(ref _globalPreview, value);
    }

    private bool _hasGlobalOptions;

    /// <summary>是否存在全局选项（有 setting 段定义时为 true，用于决定是否显示「全局选项」页）。</summary>
    public bool HasGlobalOptions
    {
        get => _hasGlobalOptions;
        private set => SetProperty(ref _hasGlobalOptions, value);
    }

    public QueueItemViewModel? SelectedQueueItem
    {
        get => _selectedQueueItem;
        set
        {
            if (!SetProperty(ref _selectedQueueItem, value))
            {
                return;
            }

            // 面板与列表高亮保持一致（P6.16）：代码改面板目标时（添加任务、删除后回退）
            // 左侧也要高亮到同一行，否则「高亮 A、右边显示 B」会让人以为点错了
            if (!ReferenceEquals(_highlightedItem, value))
            {
                HighlightedItem = value;
            }

            RebuildOptionRows();
            // 高级设置里的分组可能只对某些任务可见（setting 段的 tasks 字段），切任务要重建
            RebuildGlobalOptionRows();
            OnPropertyChanged(nameof(TaskHeader));
            OnPropertyChanged(nameof(TaskHint));
            // P6.41：切任务要重算「打开游戏」专用面板 vs 普通参数列表
            OnPropertyChanged(nameof(IsStartGameTask));
            OnPropertyChanged(nameof(HasTaskOptionRows));
            OnPropertyChanged(nameof(IsRiskyTask));
            // P6.44：页签可用性随任务走（只有「打开游戏」禁用高级设置）
            SyncSubTabAvailability();
            RaiseCommandStates();
        }
    }

    /// <summary>
    /// 列表的选中项，同时是右侧设置面板的定位依据（P6.16 修复）。
    /// <para>
    /// P6.5 曾把它与 <see cref="SelectedQueueItem"/> 解耦，结果左键点任务只换高亮、设置面板不动，
    /// 只有齿轮才切面板 —— 与用户预期相反（标准流程是点哪个任务、右边就显示哪个任务的参数）。
    /// 现在点击行即切换面板；齿轮（<see cref="EditItemCommand"/>）走同一条路径。
    /// </para>
    /// <para>
    /// 列表容器回收 / 队列清空时 WPF 会把 SelectedItem 回写为 null，此时**不**清空设置面板，
    /// 否则重建队列的瞬间右侧会闪一下空白（原值由 <see cref="LoadQueue"/> 负责恢复）。
    /// </para>
    /// </summary>
    public QueueItemViewModel? HighlightedItem
    {
        get => _highlightedItem;
        set
        {
            if (!SetProperty(ref _highlightedItem, value) || value is null)
            {
                return;
            }

            SelectedQueueItem = value;
        }
    }

    public string TaskHeader => SelectedQueueItem is null ? Strings.T("Code.TasksViewModel.001", "选择一个队列任务") : SelectedQueueItem.DisplayName;

    public string TaskHint => SelectedQueueItem is null
        ? Strings.T("Code.TasksViewModel.002", "左侧为任务队列：可拖拽排序、添加同类实例、重命名、右键「从此处运行」。")
        : string.Format(Strings.T("Code.TasksViewModel.003", "{0} 项参数 · 改动即时保存到配置组「{1}」"), SelectedQueueItem.Options.Count, SelectedConfiguration);

    public int EnabledCount => Queue.Count(q => q.IsEnabled);

    public string TaskSummary => string.Format(Strings.T("Code.TasksViewModel.004", "队列 {0} 项 · 启用 {1}"), Queue.Count, EnabledCount);

    private string _preview = "{}";

    /// <summary>当前选中实例编译后的 <c>pipeline_override</c>（P5 投递任务时使用）。</summary>
    public string Preview
    {
        get => _preview;
        private set => SetProperty(ref _preview, value);
    }

    private string _message = string.Empty;

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public bool HasError { get; private set; }

    public string CatalogHint => _workspace?.Resources.Config is not null
        ? string.Format(Strings.T("Code.TasksViewModel.005", "清单：{0}（任务 {1} 个 · 选项 {2} 个）"), _workspace.Resources.InterfacePath, _workspace.Resources.Config.MergedTasks.Count, _workspace.Resources.Config.MergedOptions.Count)
        : _workspace?.Resources.Errors.FirstOrDefault() ?? Strings.T("Code.TasksViewModel.047", "未找到 interface.json，任务与参数不可用");

    public ICommand ResetTaskCommand { get; }
    public ICommand ResetAllCommand { get; }
    public ICommand AddTaskCommand { get; }

    // ---- P5.3 运行态（供 XAML 绑定） ----

    /// <summary>开始运行整个队列。</summary>
    public ICommand RunQueueCommand { get; }

    /// <summary>停止当前运行。</summary>
    public ICommand StopRunCommand { get; }

    /// <summary>暂停 / 继续（同一按钮）。</summary>
    public ICommand PauseResumeCommand { get; }

    /// <summary>任务卡底部「全选」：把队列里所有项勾上。</summary>
    public ICommand SelectAllCommand { get; }

    /// <summary>任务卡底部「清空」：取消全部勾选（不删任务，与 MAA 一致）。</summary>
    public ICommand DeselectAllCommand { get; }

    /// <summary>任务行右侧齿轮：把右侧参数面板定位到该任务。</summary>
    public ICommand EditItemCommand { get; }

    /// <summary>
    /// 「完成后」下拉的可选项（顺序与 <see cref="RunSettings.AfterCompletionKinds"/> 一致）。
    /// <para>D3：必须是稳定集合，见 <see cref="LocalizedOptions"/> —— 计算属性会让切语言后的下拉变空。</para>
    /// </summary>
    public LocalizedOptions AfterCompletionOptions { get; } = LocalizedOptions.Keys(
        ("Code.TasksViewModel.006", "无动作"),
        ("Code.TasksViewModel.007", "退出程序"),
        ("Code.TasksViewModel.008", "关机"));

    /// <summary>
    /// 整轮队列正常跑完后做什么（停止 / 暂停不触发）。
    /// <para>
    /// P6.2 起直接读写应用设置（<c>settings.run.after_completion</c>）——
    /// 重启后不再回到「无动作」，设置页的同一项也实时同步。
    /// </para>
    /// <para>选「关机」会二次确认 —— 无人值守时这个选项一旦误选代价很大。</para>
    /// </summary>
    public int AfterCompletionIndex
    {
        get
        {
            string kind = _workspace?.Configurations.Settings.Run.AfterCompletion ?? "none";
            int index = Array.IndexOf(RunSettings.AfterCompletionKinds, kind);
            return index < 0 ? 0 : index;
        }

        set
        {
            // ComboBox 在 ItemsSource 尚未接上时偶尔会回写 -1；夹成 0 会把用户选的
            // 「退出程序」悄悄改成「无动作」，这里直接拒绝并让绑定重取正确下标。
            if (value < 0)
            {
                OnPropertyChanged(nameof(AfterCompletionIndex));
                return;
            }

            int index = Math.Clamp(value, 0, AfterCompletionOptions.Count - 1);
            if (index == 2 && AfterCompletionIndex != 2)
            {
                MessageBoxResult confirm = MessageBox.Show(
                    Strings.T("Code.TasksViewModel.048", "队列跑完后将执行关机命令（60 秒倒计时，可用 shutdown /a 取消）。\n确定要选「关机」吗？"),
                    Strings.T("Code.TasksViewModel.009", "确认危险操作"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                {
                    OnPropertyChanged();   // 让下拉回退到原值
                    return;
                }
            }

            if (_workspace is null)
            {
                OnPropertyChanged();
                return;
            }

            RunSettings run = _workspace.Configurations.Settings.Run;
            if (string.Equals(run.AfterCompletion, RunSettings.AfterCompletionKinds[index], StringComparison.Ordinal))
            {
                return;
            }

            run.AfterCompletion = RunSettings.AfterCompletionKinds[index];
            _workspace.Configurations.UpdateSettings(_workspace.Configurations.Settings);
            OnPropertyChanged();
            // 设置页同步（同一个 RunSettings 实例，但页面上的下拉要重读）
            _workspace.NotifySettingsChanged();
        }
    }

    /// <summary>执行器是否处于运行/暂停/停止中。</summary>
    public bool IsBusy => _runner?.IsBusy == true;

    /// <summary>队列里有启用任务且当前空闲。</summary>
    public bool CanStartRun => !IsBusy && Queue.Any(q => q.IsEnabled);

    /// <summary>运行状态文案（界面右上角）。</summary>
    public string RunStateText => _runner?.State switch
    {
        ExecutionState.Running => Strings.T("Code.TasksViewModel.010", "运行中"),
        ExecutionState.Stopping => Strings.T("Code.TasksViewModel.011", "停止中"),
        ExecutionState.Paused => Strings.T("Code.TasksViewModel.012", "已暂停"),
        _ => Strings.T("Code.TasksViewModel.013", "空闲"),
    };

    /// <summary>
    /// 运行状态总览（P6.1 主界面顶部）：运行态 + 当前任务 + 完成/失败/跳过计数。
    /// 队列为空或全部跑完时退化为纯计数，一眼能看出「还剩多少」。
    /// </summary>
    public string RunOverview
    {
        get
        {
            int total = Queue.Count;
            if (total == 0)
            {
                return Strings.T("Code.TasksViewModel.014", "队列为空 · 点 ⊕ 添加任务");
            }

            int done = Queue.Count(q => q.Status == TaskRunStatus.Done);
            int failed = Queue.Count(q => q.Status == TaskRunStatus.Failed);
            int skipped = Queue.Count(q => q.Status == TaskRunStatus.Skipped);
            string counters = string.Format(Strings.T("Code.TasksViewModel.015", "完成 {0} · 失败 {1} · 跳过 {2} · 共 {3}"), done, failed, skipped, total);

            if (_runner?.IsBusy != true)
            {
                return $"{RunStateText} · {counters}";
            }

            string current = Queue.FirstOrDefault(q => q.Status == TaskRunStatus.Running)?.DisplayName ?? Strings.T("Code.TasksViewModel.016", "准备中");
            return $"{RunStateText} · {current} · {counters}";
        }
    }

    /// <summary>上一轮执行的汇总（成功/失败/跳过计数）。</summary>
    public string LastRunSummary
    {
        get => _lastRunSummary;
        private set => SetProperty(ref _lastRunSummary, value);
    }

    // ---- 加载 ----

    private TaskConfiguration? CurrentGroup()
        => _workspace?.Configurations.Find(SelectedConfiguration) ?? _workspace?.Configurations.CurrentConfiguration;

    private void LoadCatalog()
    {
        // 目录集合是绑定到界面上的 ObservableCollection，而「当前配置组 / 当前实例」的变更
        // 可能来自定时器这类后台线程；直接 Clear/Add 会抛
        // 「该类型的 CollectionView 不支持从调度程序线程以外的线程对其 SourceCollection 进行更改」。
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(LoadCatalog));
            return;
        }

        AvailableTasks.Clear();
        InterfaceConfig? config = _workspace?.Resources.Config;
        if (config is null)
        {
            return;
        }

        // hidden 的版本活动任务（活动爬塔 / 花车里程领取）不进「添加任务」目录——
        // 非活动期列表里不该出现当前无效的任务；活动期把对应 tasks/*.json 的 hidden
        // 改回 false 即可重新加入，无需改代码。
        //
        // 另外按当前设备的控制器过滤：清单里 controller 声明为 Android 的任务
        //（如「网易大神签到」用 StartApp 拉起 com.netease.gl）在桌面版没有对应客户端，
        // 放出来只会「跑一次失败一次」，所以直接从目录里去掉。
        string? controllerName = CurrentInstance is { } instance
            ? ControllerNames.For(instance.Definition.DeviceKind)
            : null;
        foreach (TaskConfig task in config.VisibleTasksFor(controllerName))
        {
            // 需求3（P6.9）：目录只留任务名 —— resource 里的分组名（daily / promotion / standalone）
            // 是给开发者看的英文标识，混在中文界面里既看不懂也不像个分类。
            AvailableTasks.Add(new TaskCatalogItem(task.Name, task.DisplayName));
        }
    }

    /// <summary>
    /// 中间信息区的测试数据（需求3）：游戏版本 / 活动剩余时间等。
    /// 暂为硬编码，后续接真实公告 / 活动接口时替换此处即可。
    /// </summary>
    private void LoadGameInfo()
    {
        GameInfoCards.Clear();
        GameInfoCards.Add(new GameInfoCard(Strings.T("Code.TasksViewModel.017", "程序版本"), "MaaYYS v5.16.5", Strings.T("Code.TasksViewModel.018", "本测试构建")));
        GameInfoCards.Add(new GameInfoCard(Strings.T("Code.TasksViewModel.019", "游戏版本"), "明日方舟 1.0.0", Strings.T("Code.TasksViewModel.020", "测试数据 · 实际版本以游戏内为准")));
        GameInfoCards.Add(new GameInfoCard(Strings.T("Code.TasksViewModel.021", "当前活动"), "SideStory「孤星」", Strings.T("Code.TasksViewModel.022", "剩余 3 天 4 小时 12 分"), urgent: true));
        GameInfoCards.Add(new GameInfoCard(Strings.T("Code.TasksViewModel.023", "剿灭作战"), Strings.T("Code.TasksViewModel.024", "本周未完成"), Strings.T("Code.TasksViewModel.025", "建议今日内处理"), urgent: true));
        GameInfoCards.Add(new GameInfoCard(Strings.T("Code.TasksViewModel.026", "信用联络"), Strings.T("Code.TasksViewModel.027", "即将满"), Strings.T("Code.TasksViewModel.028", "请及时领取"), urgent: true));
        GameInfoCards.Add(new GameInfoCard(Strings.T("Code.TasksViewModel.Announcement", "公告"), Strings.T("Code.TasksViewModel.029", "暂无新公告"), Strings.T("Code.TasksViewModel.030", "一切正常")));
    }

    private void LoadQueue()
    {
        _loading = true;
        try
        {
            string? previous = SelectedQueueItem?.Id;
            Queue.Clear();
            OptionRows.Clear();

            TaskConfiguration? group = CurrentGroup();
            if (group is null)
            {
                Preview = "{}";
                return;
            }

            InterfaceConfig? hiddenLookup = _workspace?.Resources.Config;
            // 隐藏的版本活动任务即便在配置里有历史残留也不加载 —— 与「添加任务」目录口径一致。
            // 先过滤成可见列表，再用可见下标/数量刷新位置，避免跳号导致上下移动按钮错位。
            List<TaskSelection> visible = hiddenLookup is null
                ? [.. group.Tasks]
                : group.Tasks.Where(s => !hiddenLookup.IsHidden(s.Name)).ToList();

            for (int i = 0; i < visible.Count; i++)
            {
                TaskSelection sel = visible[i];
                int instances = visible.Count(s => s.Name == sel.Name);
                var vm = new QueueItemViewModel(
                    sel, instances,
                    RemoveInstance, MoveUp, MoveDown, RunFromHere, DuplicateInstance, RunSingle, RenameInstance, OnEnabledChanged,
            RequestRename);
                vm.RefreshPosition(i, visible.Count);
                Queue.Add(vm);
            }

            SelectedQueueItem = Queue.FirstOrDefault(q => q.Id == previous) ?? Queue.FirstOrDefault();
            HighlightedItem = SelectedQueueItem;
        }
        finally
        {
            _loading = false;
        }

        OnPropertyChanged(nameof(TaskSummary));
        OnPropertyChanged(nameof(RunOverview));
    }

    private void RefreshInstanceCounts(TaskConfiguration group)
    {
        foreach (QueueItemViewModel vm in Queue)
        {
            vm.InstanceCount = group.Tasks.Count(s => s.Name == vm.Name);
        }
    }

    private void RefreshPositions()
    {
        for (int i = 0; i < Queue.Count; i++)
        {
            Queue[i].RefreshPosition(i, Queue.Count);
        }
    }

    // ---- 队列操作 ----

    /// <summary>把一个任务加入队列（支持同类多实例，自动生成实例 ID）。</summary>
    private void AddTaskToQueue(string name)
    {
        TaskConfiguration? group = CurrentGroup();
        if (group is null)
        {
            return;
        }

        TaskSelection sel = group.AddInstance(name);
        int instances = group.Tasks.Count(s => s.Name == name);
        var vm = new QueueItemViewModel(
            sel, instances,
            RemoveInstance, MoveUp, MoveDown, RunFromHere, DuplicateInstance, RunSingle, RenameInstance, OnEnabledChanged,
            RequestRename);
        vm.RefreshPosition(group.Tasks.Count - 1, group.Tasks.Count);
        Queue.Add(vm);
        RefreshInstanceCounts(group);
        SaveGroup(group);

        // 需求3（P6.9）：添加也要在右侧「运行日志」留痕 —— 复制 / 删除 / 重命名都写了，
        // 唯独添加静默，用户点完 ⊕ 再看日志会以为「什么都没发生」。
        _workspace?.Log.Info("Queue", string.Format(Strings.T("Queue.Log.Added"), vm.DisplayName), "queue");

        SelectedQueueItem = vm;
        RaiseCommandStates();
    }

    private void RemoveInstance(string id)
    {
        TaskConfiguration? group = CurrentGroup();
        QueueItemViewModel? vm = Queue.FirstOrDefault(q => q.Id == id);
        if (group is null || vm is null)
        {
            return;
        }

        // 删除确认（P6.17）：删任务会连带丢掉该实例的参数，误点一下无法撤销 ——
        // 弹一次「确认删除」。回调由视图层注入（VM 不引用窗口类型）；没有界面时
        // （单测 / 无头场景）不拦，保持原有「直接删」的行为。
        if (ConfirmDelete is { } confirm && !confirm(vm))
        {
            return;
        }

        string removedName = vm.DisplayName;
        group.RemoveById(id);
        Queue.Remove(vm);
        RefreshInstanceCounts(group);
        RefreshPositions();
        SaveGroup(group);

        // 需求5：队列编辑也要在右侧「运行日志」里留痕（此前复制/删除完全静默，用户看不出动过什么）
        _workspace?.Log.Info("Queue", string.Format(Strings.T("Queue.Log.Removed"), removedName), "queue");
        if (ReferenceEquals(SelectedQueueItem, vm))
        {
            SelectedQueueItem = Queue.FirstOrDefault();
        }

        RaiseCommandStates();
    }

    private void MoveUp(string id) => MoveInstance(id, -1);

    private void MoveDown(string id) => MoveInstance(id, +1);

    /// <summary>拖放排序：把指定实例移到目标索引（公共入口，供 UI 拖放调用）。</summary>
    public void MoveInstanceTo(string id, int targetIndex)
    {
        TaskConfiguration? group = CurrentGroup();
        QueueItemViewModel? vm = Queue.FirstOrDefault(q => q.Id == id);
        if (group is null || vm is null)
        {
            return;
        }

        int current = Queue.IndexOf(vm);
        int target = Math.Max(0, Math.Min(targetIndex, Queue.Count - 1));
        if (target == current)
        {
            return;
        }

        group.MoveById(id, target);
        Queue.Move(current, target);
        RefreshPositions();
        SaveGroup(group);
        RaiseCommandStates();
    }

    private void MoveInstance(string id, int delta)
    {
        TaskConfiguration? group = CurrentGroup();
        QueueItemViewModel? vm = Queue.FirstOrDefault(q => q.Id == id);
        if (group is null || vm is null)
        {
            return;
        }

        int idx = Queue.IndexOf(vm);
        int target = idx + delta;
        if (target < 0 || target >= Queue.Count)
        {
            return;
        }

        group.MoveById(id, target);   // 配置里的顺序
        Queue.Move(idx, target);     // UI 集合同步
        RefreshPositions();
        SaveGroup(group);
        RaiseCommandStates();
    }

    /// <summary>
    /// 重命名对话框（P6.8）：由视图层注入 —— 参数是当前名字，返回新名字，返回 null 表示取消。
    /// <para>
    /// 不直接在 VM 里 new Window：VM 层一旦引 WPF 窗口类型，这个类就没法在无界面环境里跑了，
    /// 现有单测也全部要跟着改。
    /// </para>
    /// </summary>
    public Func<string, string?>? RenamePrompt { get; set; }

    /// <summary>
    /// 删除确认（P6.17）：由视图层注入，参数是被删的队列项，返回 false 表示用户点了「否」。
    /// 与 <see cref="RenamePrompt"/> 同理 —— VM 不引用窗口类型，无界面环境下保持直接删除。
    /// </summary>
    public Func<QueueItemViewModel, bool>? ConfirmDelete { get; set; }

    /// <summary>
    /// 跳到「设置 → 更新」（P6.30）：日志里那行「游戏资源已更新。」是可点的，
    /// 点它就是想去看看更新到哪一版了。导航属于主窗口，由 <see cref="MainViewModel"/> 注入。
    /// </summary>
    public Action? OpenUpdatePage { get; set; }

    /// <summary>请求重命名（需求6）：弹对话框取名字，非空且确实变了才落盘 + 写日志。</summary>
    private void RequestRename(string id)
    {
        QueueItemViewModel? vm = Queue.FirstOrDefault(q => q.Id == id);
        string? name = RenamePrompt?.Invoke(vm?.DisplayName ?? string.Empty)?.Trim();
        if (vm is null || string.IsNullOrEmpty(name) || string.Equals(name, vm.DisplayName, StringComparison.Ordinal))
        {
            return;
        }

        string oldName = vm.DisplayName;
        RenameInstance(id, name);
        _workspace?.Log.Info("Queue", string.Format(Strings.T("Queue.Log.Renamed"), oldName, name), "queue");
    }

    /// <summary>
    /// 复制出来的任务叫什么（需求5）：按「原名 (2) / 原名 (3) …」递进。
    /// 原实现是「原名 副本」，连按两次得到两个同名副本，队列里根本分不清谁是谁。
    /// 已经带 (n) 的从根名字继续编号，避免「自动公招 (2) (2)」这种套娃。
    /// </summary>
    private static string NextDuplicateName(TaskConfiguration group, QueueItemViewModel source)
    {
        string root = DuplicateSuffix.Replace(source.DisplayName, string.Empty).TrimEnd();
        HashSet<string> used = group.Tasks
            .Select(t => string.IsNullOrWhiteSpace(t.Alias) ? t.Name : t.Alias)
            .ToHashSet(StringComparer.Ordinal);

        for (int i = 2; i < 1000; i++)
        {
            string candidate = $"{root} ({i})";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }

        return $"{root} ({Guid.NewGuid():N})";
    }

    private static readonly Regex DuplicateSuffix = new(@"\s*\(\d+\)$", RegexOptions.Compiled);

    private void RenameInstance(string id, string alias)
    {
        TaskConfiguration? group = CurrentGroup();
        QueueItemViewModel? vm = Queue.FirstOrDefault(q => q.Id == id);
        if (group is null || vm is null)
        {
            return;
        }

        vm.Alias = alias;   // setter 写回 sel.Alias 并通知 DisplayName
        SaveGroup(group);
    }

    /// <summary>右键「从此处运行」：把该队列项作为起点投递执行引擎。</summary>
    private void RunFromHere(string id)
    {
        int index = Queue.ToList().FindIndex(q => q.Id == id);
        if (index < 0)
        {
            return;
        }

        _ = RunQueueAsync(index);
    }

    /// <summary>复制队列项（保留选项与别名，插入到原项之后）。</summary>
    private void DuplicateInstance(string id)
    {
        TaskConfiguration? group = CurrentGroup();
        QueueItemViewModel? vm = Queue.FirstOrDefault(q => q.Id == id);
        if (group is null || vm is null)
        {
            return;
        }

        int index = group.Tasks.FindIndex(t => t.Id == id);
        if (index < 0)
        {
            return;
        }

        TaskSelection clone = vm.Selection.Clone();
        clone.EnsureId();
        clone.Alias = NextDuplicateName(group, vm);   // 「自动公招 (2)」，而不是「自动公招 副本」
        group.Tasks.Insert(index + 1, clone);

        int instances = group.Tasks.Count(s => s.Name == clone.Name);
        var newVm = new QueueItemViewModel(
            clone, instances,
            RemoveInstance, MoveUp, MoveDown, RunFromHere, DuplicateInstance, RunSingle, RenameInstance, OnEnabledChanged,
            RequestRename);
        newVm.RefreshPosition(index + 1, group.Tasks.Count);
        Queue.Insert(index + 1, newVm);
        RefreshInstanceCounts(group);
        RefreshPositions();
        SaveGroup(group);

        // P6.37：复制出来的那一条直接成为「当前任务」—— 参考图里它的名字是实体、齿轮是实心蓝，
        // 也就是设置面板已经切过去了。复制这个动作十有八九是为了马上改参数，省一次点击。
        HighlightedItem = newVm;
        SelectedQueueItem = newVm;

        _workspace?.Log.Info("Queue", string.Format(Strings.T("Queue.Log.Duplicated"), newVm.DisplayName), "queue");

        RaiseCommandStates();
    }

    /// <summary>单次运行：只跑这一个队列项（P6.5 任务行右键「单次运行」）。</summary>
    private void RunSingle(string id)
    {
        int index = Queue.ToList().FindIndex(q => q.Id == id);
        if (index < 0 || _runner is null)
        {
            return;
        }

        TaskConfiguration? group = CurrentGroup();
        if (group is null)
        {
            return;
        }

        List<ExecutionItem> items = _runner.BuildItems(group);
        if (index >= items.Count)
        {
            return;
        }

        _ = _runner.RunItemsAsync([items[index]]);
    }

    /// <summary>勾选状态变化：<see cref="TaskSelection.Enabled"/> 已由 QueueItem 直接写回，这里只落盘。</summary>
    private void OnEnabledChanged(bool _)
    {
        if (_loading)
        {
            return;
        }

        TaskConfiguration? group = CurrentGroup();
        if (group is null)
        {
            return;
        }

        SaveGroup(group);
        Message = string.Format(Strings.T("Code.TasksViewModel.031", "{0}：{1}/{2} 个任务已启用"), SelectedConfiguration, EnabledCount, Queue.Count);
        OnPropertyChanged(nameof(TaskSummary));
        OnPropertyChanged(nameof(RunOverview));
        OnPropertyChanged(nameof(TaskHint));
    }

    /// <summary>执行引擎在运行时调用：设置某队列项的运行态（驱动 UI 着色）。</summary>
    public void SetStatus(string id, TaskRunStatus status)
    {
        QueueItemViewModel? vm = Queue.FirstOrDefault(q => q.Id == id);
        if (vm is not null)
        {
            vm.Status = status;
        }
    }

    // ---- P5.3 执行引擎接线 ----

    /// <summary>开始执行整个队列（从第一项）。</summary>
    private void StartRun() => _ = RunQueueAsync(0);

    private async Task RunQueueAsync(int startIndex)
    {
        if (IsBusy)
        {
            Message = Strings.T("Code.TasksViewModel.032", "已有队列在运行，请先停止");
            return;
        }

        if (_runner is null)
        {
            Message = Strings.T("Code.TasksViewModel.033", "执行入口不可用（未加载工作区）");
            return;
        }

        TaskConfiguration? group = CurrentGroup();
        if (group is null)
        {
            Message = Strings.T("Code.TasksViewModel.034", "没有可用的配置组：请先新建一个");
            return;
        }

        ResetRunStatuses();

        // 真实鼠标（Seize）点的是屏幕坐标，开跑前先把游戏窗口抢回前台
        CurrentInstance?.ActivateGameWindow();

        try
        {
            int enabled = _runner.BuildItems(group).Count(i => i.Runnable);
            Message = startIndex == 0
                ? string.Format(Strings.T("Code.TasksViewModel.035", "开始执行队列（{0} 项启用）"), enabled)
                : string.Format(Strings.T("Code.TasksViewModel.036", "从第 {0} 项开始执行"), startIndex + 1);

            await HandleSummaryAsync(_runner.RunAsync(group, startIndex));
        }
        catch (InvalidOperationException ex)
        {
            Message = ex.Message;
            RaiseRunStates();
        }
    }

    private async Task HandleSummaryAsync(Task<ExecutionSummary> task)
    {
        RaiseRunStates();

        ExecutionSummary? summary = null;
        string? error = null;
        try
        {
            summary = await task.ConfigureAwait(true);
            LastRunSummary = string.Format(Strings.T("Code.TasksViewModel.037", "成功 {0} · 失败 {1} · 跳过 {2}"), summary.Succeeded, summary.Failed, summary.Skipped);
            Message = summary.Message ?? LastRunSummary;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            // 运行前置检查（窗口没开 / 客户端启动失败）给的是面向用户的整句提示，
            // 不要再套一层「执行异常：」把话说糊。
            Message = ex is InvalidOperationException
                ? ex.Message
                : string.Format(Strings.T("Code.TasksViewModel.038", "执行异常：{0}"), ex.Message);
        }
        finally
        {
            RaiseRunStates();
        }

        // 整轮跑完的「人话」汇总（P6.21）：参考图里日志末尾会列出出错的任务和各自用时，
        // 比「成功 5 · 失败 1」更容易顺着去看是哪一条挂了。
        LogRunFinished(summary, error);

        // 「完成后动作」由 QueueRunService 统一执行（P6.2 起与定时触发共用同一条路径），
        // 页面只负责展示结果 —— 否则手动跑一次会执行两遍（关机可能被下发两次）。
    }

    /// <summary>
    /// 队列结束时的汇总日志（P6.21，对齐参考图）：把失败任务逐条列出来，各带用时。
    /// <para>文案在 <see cref="RunSummaryText"/> 里拼（可单测），这里只负责取队列状态并写日志。</para>
    /// </summary>
    private void LogRunFinished(ExecutionSummary? summary, string? error)
    {
        if (_workspace is null)
        {
            return;
        }

        List<RunSummaryFailure> failures = Queue
            .Where(q => q.Status == TaskRunStatus.Failed)
            .Select(q => new RunSummaryFailure(q.DisplayName, q.LastDuration))
            .ToList();

        (LogLevel level, string message) = RunSummaryText.Build(
            summary?.Outcome ?? ExecutionOutcome.Completed,
            failures,
            summary?.Succeeded ?? Queue.Count(q => q.Status == TaskRunStatus.Done),
            summary?.Skipped ?? 0,
            error,
            summary?.Elapsed);

        // MAA 参考图的最后一张卡片：「任务已全部完成！(用时 0h 12m 2s)」，
        // 失败时则是「任务已结束，以下任务出现错误 + 逐条列出」。
        // 成功/失败计数的技术账仍走 queue.detail（只在日志文件里），不占运行日志。
        _workspace.Log.Write(level, "Runner", message, "queue");
    }

    /// <summary>
    /// 调试：伪装「整轮已结束」并写一条汇总日志（<c>--demo-run-end</c>）。
    /// 真跑一轮要连设备、要等好几分钟，验收结束提示的样式不能靠碰运气。
    /// </summary>
    public void SimulateRunEnd()
    {
        LogRunFinished(null, null);
        TaskLog.Refresh();
    }

    /// <summary>全选 / 清空：逐项写回 Enabled（每项都会走 OnEnabledChanged 落盘）。</summary>
    private void SetAllEnabled(bool enabled)
    {
        foreach (QueueItemViewModel item in Queue)
        {
            item.IsEnabled = enabled;
        }

        RaiseCommandStates();
        OnPropertyChanged(nameof(TaskSummary));
        OnPropertyChanged(nameof(RunOverview));
        OnPropertyChanged(nameof(CanStartRun));
        Message = enabled
            ? string.Format(Strings.T("Code.TasksViewModel.039", "{0}：已勾选全部 {1} 项"), SelectedConfiguration, Queue.Count)
            : string.Format(Strings.T("Code.TasksViewModel.040", "{0}：已取消全部勾选"), SelectedConfiguration);
    }

    private void StopRun()
    {
        if (_runner?.Stop() == true)
        {
            Message = Strings.T("Code.TasksViewModel.041", "正在停止…");
        }
    }

    private void TogglePause()
    {
        if (_runner is null)
        {
            return;
        }

        if (_runner.State == ExecutionState.Running)
        {
            if (_runner.Pause())
            {
                Message = Strings.T("Code.TasksViewModel.042", "正在暂停…");
            }

            return;
        }

        if (_runner.State == ExecutionState.Paused)
        {
            Task<ExecutionSummary>? resumed = _runner.Resume();
            if (resumed is not null)
            {
                _ = HandleSummaryAsync(resumed);
            }
        }
    }

    private void ResetRunStatuses()
    {
        foreach (QueueItemViewModel item in Queue)
        {
            item.Status = TaskRunStatus.None;
            item.LastDuration = null;
        }
    }

    private void OnItemStatusChanged(object? sender, QueueItemStatusChangedEventArgs e) => Post(() =>
    {
        QueueItemViewModel? vm = Queue.FirstOrDefault(q => q.Id == e.Item.Id);
        if (vm is null)
        {
            return;
        }

        vm.Status = e.Status;

        // 用时只在状态事件里出现一次（引擎侧的 TaskRun），界面要留到整轮结束写汇总，
        // 所以每收到一次就存一份 —— 最后一次（Done/Failed）才是这条任务的最终耗时。
        if (e.Run?.Duration is { } duration)
        {
            vm.LastDuration = duration;
        }

        if (e.Status is TaskRunStatus.Running or TaskRunStatus.Done or TaskRunStatus.Failed or TaskRunStatus.Stopped)
        {
            Message = e.Message is null ? e.Item.DisplayName : $"{e.Item.DisplayName}：{e.Message}";
        }

        if (e.Status is TaskRunStatus.Done or TaskRunStatus.Failed)
        {
            OnPropertyChanged(nameof(TaskSummary));
        }

        OnPropertyChanged(nameof(RunOverview));
    });

    private void OnExecutorStateChanged(object? sender, ExecutionState state) => Post(RaiseRunStates);

    /// <summary>执行事件来自引擎线程，统一切回 UI 线程。</summary>
    private void Post(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
        {
            action();
            return;
        }

        _uiContext.Post(_ => action(), null);
    }

    private void RaiseRunStates()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanStartRun));
        OnPropertyChanged(nameof(RunStateText));
        OnPropertyChanged(nameof(RunOverview));
        (RunQueueCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (StopRunCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (PauseResumeCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// 以代码方式给某个任务设置一个选项值（与界面操作走同一条保存路径）。
    /// 按任务入口名定位第一个实例，供自动化验证与 P5 的「按配置批量预置」使用。
    /// </summary>
    public bool ApplyOption(string taskName, string optionKey, string? value)
    {
        TaskConfiguration? group = CurrentGroup();
        if (group is null)
        {
            return false;
        }

        TaskSelection? entry = group.Tasks.FirstOrDefault(t => string.Equals(t.Name, taskName, StringComparison.Ordinal));
        if (entry is null)
        {
            return false;
        }

        entry.SetOption(optionKey, value);
        SaveGroup(group);
        if (SelectedQueueItem is not null && string.Equals(SelectedQueueItem.Name, taskName, StringComparison.Ordinal))
        {
            RebuildOptionRows();
        }

        OnPropertyChanged(nameof(TaskSummary));
        OnPropertyChanged(nameof(RunOverview));
        return true;
    }

    // ---- 参数面板 ----

    private IReadOnlyDictionary<string, string> CurrentValues()
        => SelectedQueueItem?.Options ?? new Dictionary<string, string>();

    private void RebuildOptionRows()
    {
        OptionRows.Clear();

        InterfaceConfig? config = _workspace?.Resources.Config;
        QueueItemViewModel? sel = SelectedQueueItem;
        if (config is null || sel is null)
        {
            Preview = "{}";
            return;
        }

        TaskConfig? task = config.MergedTasks.FirstOrDefault(t => string.Equals(t.Name, sel.Name, StringComparison.Ordinal));
        if (task is null)
        {
            Preview = "{}";
            return;
        }

        IReadOnlyDictionary<string, string> values = sel.Options;
        IReadOnlyList<TaskOptionDefinition> rows = TaskOptions.Describe(config, task, values);

        foreach (TaskOptionDefinition row in rows)
        {
            if (!config.MergedOptions.TryGetValue(row.Key, out OptionConfig? option) || option is null)
            {
                continue;
            }

            OptionRows.Add(BuildRow(
                option, row, values,
                value => OnSingleChoiceChanged(row.Key, value),
                _ => OnCheckChanged(row.Key),
                (inputName, value) => OnInputChanged(row.Key, inputName, value)));
        }

        RefreshPreview();
        RaiseCommandStates();
    }

    /// <summary>用一份 option 定义 + 当前取值 + 三类回调构造一行参数视图（任务级与全局级共用）。</summary>
    private OptionRowViewModel BuildRow(
        OptionConfig option,
        TaskOptionDefinition row,
        IReadOnlyDictionary<string, string> values,
        Action<string?> onSelect,
        Action<bool> onCheck,
        Action<string, string> onInput)
    {
        IReadOnlyList<string> current = option.Type == "checkbox"
            ? TaskOptions.ResolveValues(option, values)
            : [TaskOptions.ResolveValue(option, values) ?? string.Empty];

        List<InputRowViewModel> inputs = [];
        foreach (InputConfig input in option.Inputs ?? [])
        {
            inputs.Add(new InputRowViewModel(
                new OptionInputField(
                    input.Name, input.Label ?? input.Name, input.Description,
                    input.Default ?? string.Empty, input.PipelineType ?? "string"),
                TaskOptions.ResolveInput(option, input, values),
                value => onInput(input.Name, value)));
        }

        return new OptionRowViewModel(row, current, inputs, onSelect, onCheck);
    }

    /// <summary>
    /// 重建「全局选项」面板（MXU setting 扩展）：按 interface.json 的 setting 段逐组渲染，
    /// 编辑回调写回配置组的 <see cref="TaskConfiguration.GlobalOptions"/>。
    /// </summary>
    private void RebuildGlobalOptionRows()
    {
        GlobalSections.Clear();

        InterfaceConfig? config = _workspace?.Resources.Config;
        if (config is null)
        {
            GlobalPreview = "{}";
            return;
        }

        IReadOnlyDictionary<string, string> values = CurrentGroup()?.GlobalOptions
            ?? new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (SettingSectionConfig section in config.MergedSettings)
        {
            // 分组可以限定只在某些任务下显示（setting.tasks）；不写就是所有任务都显示。
            // 像「委派专属」这种只对式神委派有意义的选项，不该出现在自动御魂的高级设置里。
            if (!SectionAppliesToSelectedTask(section))
            {
                continue;
            }

            var vm = new GlobalOptionSectionViewModel(section.Label ?? section.Name, section.Description);
            IReadOnlyList<TaskOptionDefinition> rows = TaskOptions.Describe(config, section.Option ?? [], values);
            foreach (TaskOptionDefinition row in rows)
            {
                if (!config.MergedOptions.TryGetValue(row.Key, out OptionConfig? option) || option is null)
                {
                    continue;
                }

                vm.Rows.Add(BuildRow(
                    option, row, values,
                    value => OnGlobalSingleChoiceChanged(row.Key, value),
                    _ => OnGlobalCheckChanged(row.Key),
                    (inputName, value) => OnGlobalInputChanged(row.Key, inputName, value)));
            }

            GlobalSections.Add(vm);
        }

        HasGlobalOptions = GlobalSections.Count > 0;
        RefreshGlobalPreview();
    }

    /// <summary>
    /// 该 setting 分组是否对当前选中的任务可见：<c>tasks</c> 为空 = 所有任务；
    /// 否则只在列出的任务名下显示（没选任务时按可见处理，避免面板整块消失）。
    /// </summary>
    private bool SectionAppliesToSelectedTask(SettingSectionConfig section)
    {
        if (section.Tasks is not { Count: > 0 } allowed)
        {
            return true;
        }

        string? current = SelectedQueueItem?.Name;
        if (string.IsNullOrEmpty(current))
        {
            return true;
        }

        return allowed.Any(t => string.Equals(t, current, StringComparison.Ordinal));
    }

    private void OnGlobalSingleChoiceChanged(string optionKey, string? value)
    {
        if (_loading)
        {
            return;
        }

        TaskConfiguration? group = CurrentGroup();
        if (group is null)
        {
            return;
        }

        if (string.IsNullOrEmpty(value))
        {
            group.GlobalOptions.Remove(optionKey);
        }
        else
        {
            group.GlobalOptions[optionKey] = value;
        }

        SaveGroup(group);
        RebuildGlobalOptionRows();
    }

    private void OnGlobalCheckChanged(string optionKey)
    {
        if (_loading)
        {
            return;
        }

        TaskConfiguration? group = CurrentGroup();
        GlobalOptionSectionViewModel? section = GlobalSections.FirstOrDefault(s => s.Rows.Any(r => r.Key == optionKey));
        OptionRowViewModel? row = section?.Rows.FirstOrDefault(r => r.Key == optionKey);
        if (group is null || row is null)
        {
            return;
        }

        List<string> selected = [.. row.Choices.Where(c => c.IsChecked).Select(c => c.Name)];
        if (selected.Count == 0)
        {
            group.GlobalOptions.Remove(optionKey);
        }
        else
        {
            group.GlobalOptions[optionKey] = string.Join(TaskOptions.ListSeparator, selected);
        }

        SaveGroup(group);
        RebuildGlobalOptionRows();
    }

    private void OnGlobalInputChanged(string optionKey, string inputName, string value)
    {
        if (_loading)
        {
            return;
        }

        TaskConfiguration? group = CurrentGroup();
        if (group is null)
        {
            return;
        }

        string key = TaskOptions.InputKey(optionKey, inputName);
        if (string.IsNullOrEmpty(value))
        {
            group.GlobalOptions.Remove(key);
        }
        else
        {
            group.GlobalOptions[key] = value;
        }

        SaveGroup(group);
        RefreshGlobalPreview();   // 输入不影响面板结构，不重建以免丢焦点
    }

    private TaskSelection? EnsureEntry()
        => SelectedQueueItem?.Selection;

    private void OnSingleChoiceChanged(string optionKey, string? value)
    {
        if (_loading)
        {
            return;
        }

        TaskSelection? entry = EnsureEntry();
        if (entry is null)
        {
            return;
        }

        entry.SetOption(optionKey, value);
        SaveCurrent();
        RebuildOptionRows();       // 联动子选项要跟着展开/收起
    }

    private void OnCheckChanged(string optionKey)
    {
        if (_loading)
        {
            return;
        }

        OptionRowViewModel? row = OptionRows.FirstOrDefault(r => r.Key == optionKey);
        TaskSelection? entry = EnsureEntry();
        if (row is null || entry is null)
        {
            return;
        }

        List<string> selected = [.. row.Choices.Where(c => c.IsChecked).Select(c => c.Name)];
        entry.SetOption(optionKey, selected.Count == 0 ? null : string.Join(TaskOptions.ListSeparator, selected));
        SaveCurrent();
        RebuildOptionRows();
    }

    private void OnInputChanged(string optionKey, string inputName, string value)
    {
        if (_loading)
        {
            return;
        }

        TaskSelection? entry = EnsureEntry();
        if (entry is null)
        {
            return;
        }

        string key = TaskOptions.InputKey(optionKey, inputName);
        if (string.IsNullOrEmpty(value))
        {
            entry.Options.Remove(key);
        }
        else
        {
            entry.Options[key] = value;
        }

        SaveCurrent();
        RefreshPreview();          // 输入不影响面板结构，不重建（否则每敲一个字就丢焦点）
    }

    private void ResetTaskOptions()
    {
        TaskConfiguration? group = CurrentGroup();
        string? id = SelectedQueueItem?.Id;
        TaskSelection? entry = id is null ? null : group?.FindById(id);
        if (group is null || entry is null)
        {
            return;
        }

        entry.Options.Clear();
        SaveGroup(group);
        RebuildOptionRows();
        Message = string.Format(Strings.T("Code.TasksViewModel.043", "已把「{0}」的参数恢复为默认值"), entry.Name);
    }

    private void ResetAllOptions()
    {
        TaskConfiguration? group = CurrentGroup();
        if (group is null)
        {
            return;
        }

        int cleared = 0;
        foreach (TaskSelection entry in group.Tasks)
        {
            cleared += entry.Options.Count;
            entry.Options.Clear();
        }

        SaveGroup(group);
        RebuildOptionRows();
        Message = string.Format(Strings.T("Code.TasksViewModel.044", "已清空本配置组的 {0} 项参数取值"), cleared);
    }

    private void SaveCurrent()
    {
        TaskConfiguration? group = CurrentGroup();
        if (group is not null)
        {
            SaveGroup(group);
        }
    }

    private void SaveGroup(TaskConfiguration group)
    {
        try
        {
            _workspace?.Configurations.Touch(group.Name);
            HasError = false;
        }
        catch (IOException ex)
        {
            HasError = true;
            Message = string.Format(Strings.T("Code.TasksViewModel.045", "保存失败：{0}"), ex.Message);
        }

        OnPropertyChanged(nameof(HasError));
    }

    private void RefreshPreview()
    {
        InterfaceConfig? config = _workspace?.Resources.Config;
        QueueItemViewModel? sel = SelectedQueueItem;
        if (config is null || sel is null)
        {
            Preview = "{}";
            return;
        }

        TaskConfig? task = config.MergedTasks.FirstOrDefault(t => string.Equals(t.Name, sel.Name, StringComparison.Ordinal));
        if (task is null)
        {
            Preview = "{}";
            return;
        }

        IReadOnlyDictionary<string, string> global = CurrentGroup()?.GlobalOptions
            ?? new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            // 合并全局选项层（MXU setting 扩展）：全局默认值 + 当前任务级覆盖
            string json = TaskOptions.Compile(config, task, sel.Options, global, out IReadOnlyList<string> warnings);
            Preview = warnings.Count == 0
                ? Pretty(json)
                : Pretty(json) + Environment.NewLine + Environment.NewLine + "⚠ " + string.Join(Environment.NewLine + "⚠ ", warnings);
        }
        catch (JsonException ex)
        {
            Preview = string.Format(Strings.T("Code.TasksViewModel.046", "编译失败：{0}"), ex.Message);
        }
    }

    private void RefreshGlobalPreview()
    {
        InterfaceConfig? config = _workspace?.Resources.Config;
        if (config is null)
        {
            GlobalPreview = "{}";
            return;
        }

        IReadOnlyDictionary<string, string> global = CurrentGroup()?.GlobalOptions
            ?? new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            string json = TaskOptions.CompileGlobal(config, global, out IReadOnlyList<string> warnings);
            GlobalPreview = warnings.Count == 0
                ? Pretty(json)
                : Pretty(json) + Environment.NewLine + Environment.NewLine + "⚠ " + string.Join(Environment.NewLine + "⚠ ", warnings);
        }
        catch (JsonException ex)
        {
            GlobalPreview = string.Format(Strings.T("Code.TasksViewModel.046", "编译失败：{0}"), ex.Message);
        }
    }

    private static string Pretty(string json)
    {
        try
        {
            return JsonSerializer.Serialize(
                JsonSerializer.Deserialize<JsonElement>(json),
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                });
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private void RaiseCommandStates()
    {
        (ResetTaskCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ResetAllCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (AddTaskCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (SelectAllCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (DeselectAllCommand as RelayCommand)?.RaiseCanExecuteChanged();

        // 队列增删 / 重排后，摘要、运行总览、开始按钮可用态都要跟着变
        // （P6.1：顶部工具栏与任务链在同一个窗口里，漏掉就会出现「列表已有 4 项、摘要仍写 0 项」）
        OnPropertyChanged(nameof(TaskSummary));
        RaiseRunStates();
    }

    public void Dispose()
    {
        Strings.LanguageChanged -= OnLanguageChanged;

        if (_runner is not null)
        {
            _runner.ItemStatusChanged -= OnItemStatusChanged;
            _runner.StateChanged -= OnExecutorStateChanged;
        }

        TaskLog.Dispose();

        if (_workspace is not null)
        {
            _workspace.CurrentChanged -= OnWorkspaceCurrentChanged;
        }

        StartGame.Dispose();
    }

    /// <summary>
    /// 配置组变化（增删 / 改名 / 切换 Current）。只在当前指针与本页选中的组不一致时
    /// 重新加载队列与参数，避免本页自己的编辑落盘（Touch → Changed）反过来触发重载。
    /// </summary>
    private void OnConfigurationsChanged(object? sender, EventArgs e)
    {
        if (_workspace is null || _loading)
        {
            return;
        }

        string current = _workspace.Configurations.Current ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(current)
            && !string.Equals(current, _selectedConfiguration, StringComparison.Ordinal))
        {
            SelectedConfiguration = current;
            return;
        }

        // 名称集合可能变了（新建 / 删除 / 改名）：只重填下拉候选，不动队列
        IReadOnlyList<TaskConfiguration> groups = _workspace.Configurations.Configurations;
        if (groups.Count == ConfigurationNames.Count
            && groups.Select(g => g.Name).SequenceEqual(ConfigurationNames, StringComparer.Ordinal))
        {
            return;
        }

        ConfigurationNames.Clear();
        foreach (TaskConfiguration group in groups)
        {
            ConfigurationNames.Add(group.Name);
        }

        OnPropertyChanged(nameof(SelectedConfiguration));
    }

    /// <summary>切换实例后刷新共用区的下拉与可运行提示。</summary>
    private void OnWorkspaceCurrentChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CurrentInstance));
        OnPropertyChanged(nameof(CanRunOnCurrentInstance));
    }
}
