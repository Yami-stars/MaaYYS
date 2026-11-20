using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using MaaYYS.App.Services;
using MaaYYS.App.Themes;
using MaaYYS.Engine.Localization;
using MaaYYS.Engine.Logging;
using MaaYYS.Engine.Update;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// 主窗口 VM（P6.2 改成 MAA 式顶部页签）：一键长草 / 多实例 / 小工具 / 设置。
/// <para>
/// 连接、日志、定时这些原先的顶层页收进了「多实例」与「小工具」，
/// 顶层只留四个入口，和 MAA 的信息架构对齐。
/// </para>
/// </summary>
public sealed class MainViewModel : ViewModelBase, IDisposable
{
    private readonly InstanceWorkspace _workspace;

    public ObservableCollection<NavigationItem> NavigationItems { get; } = new();

    /// <summary>工作区（应用设置、实例、日志的入口；App 启动时读自启设置要用）。</summary>
    public InstanceWorkspace Workspace => _workspace;

    /// <summary>一键长草（原任务页）：左下 Link Start 与命令行调试都绑它，必须常驻。</summary>
    public TasksViewModel Tasks { get; }

    /// <summary>多实例：设备绑定 + 连接 + 实时截图 + 配置组。</summary>
    public InstancesViewModel InstancePage { get; }

    /// <summary>小工具：定时任务 / 运行日志。</summary>
    public ToolsViewModel Tools { get; }

    /// <summary>设置：外观、缓存与资源维护、关于。</summary>
    public SettingsViewModel SettingsPage { get; }

    private NavigationItem? _selectedItem;
    public NavigationItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!SetProperty(ref _selectedItem, value))
                return;
            OnPropertyChanged(nameof(CurrentPage));
            OnPropertyChanged(nameof(Title));
        }
    }

    public ViewModelBase? CurrentPage => SelectedItem?.Page;

    /// <summary>顶栏更新提示种类（需求1）：新资源 / 新版本 / 无。</summary>
    public enum UpdateBannerKind
    {
        None,
        Resource,
        Version,
    }

    private UpdateBannerKind _updateBanner = UpdateBannerKind.None;

    /// <summary>顶栏更新提示种类（需求1）。</summary>
    public UpdateBannerKind UpdateBanner
    {
        get => _updateBanner;
        set
        {
            if (SetProperty(ref _updateBanner, value))
            {
                OnPropertyChanged(nameof(ShowUpdateBanner));
                OnPropertyChanged(nameof(UpdateBannerText));
                OnPropertyChanged(nameof(Title));
            }
        }
    }

    /// <summary>是否显示更新提示（检测到新资源 / 新版本时为真）。</summary>
    public bool ShowUpdateBanner => _updateBanner != UpdateBannerKind.None;

    /// <summary>更新提示文字（炫彩渐变显示在前）：检测到新资源 / 检测到新版本。</summary>
    public string UpdateBannerText => _updateBanner switch
    {
        UpdateBannerKind.Resource => Strings.T("MainWindow.UpdateBanner.Resource"),
        UpdateBannerKind.Version => Strings.T("MainWindow.UpdateBanner.Version"),
        _ => string.Empty,
    };

    /// <summary>模拟检测到更新（无真实资源时用于演示，CLI <c>--fake-update</c> 也走这里）。</summary>
    public void SimulateUpdate(string kind)
    {
        UpdateBanner = kind.Trim().ToLowerInvariant() switch
        {
            "resource" or "res" => UpdateBannerKind.Resource,
            "version" or "ver" => UpdateBannerKind.Version,
            _ => UpdateBannerKind.None,
        };
    }

    // 标题栏（系统标题）保留程序名：应用内顶栏那个「MaaYYS」大字已经按需求删掉了，
    // 这里再删任务栏/标题栏就成了「— 一键长草」，看不出是什么程序。更新提示只在应用内顶栏炫彩显示。
    /// <summary>
    /// 窗口标题（系统标题栏已去掉，这段文字现在画在自绘标题栏里，同时仍是任务栏标题）。
    /// 用 DisplayName 而不是 Name：Name 是稳定标识（恒为中文），英文界面下标题栏会冒出
    /// 「MaaYYS — 一键长草」这种半中半英的组合。
    /// </summary>
    public string Title => SelectedItem?.DisplayName is { Length: > 0 } name ? $"MaaYYS — {name}" : "MaaYYS";

    /// <summary>实例标签集合（P2.4；与实例页同一份数据源）。</summary>
    public ObservableCollection<InstanceViewModel> Instances => _workspace.Instances;

    /// <summary>当前激活实例（顶栏下拉选中项）。</summary>
    public InstanceViewModel? CurrentInstance
    {
        get => _workspace.Current;
        set
        {
            if (ReferenceEquals(_workspace.Current, value))
            {
                return;
            }

            _workspace.Current = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>右上角主题按钮的文字：显示当前**偏好**（暗色 / 明色 / 跟随系统）。</summary>
    public string ThemeLabel => ThemeManager.Preference switch
    {
        ThemePreference.Light => Strings.T("Common.Theme.Light"),
        ThemePreference.System => Strings.T("Common.Theme.System"),
        _ => Strings.T("Common.Theme.Dark"),
    };

    /// <summary>主题按钮的提示：跟随系统时把「系统实际是明还是暗」一并说清，避免看起来没生效。</summary>
    public string ThemeToolTip => ThemeManager.Preference == ThemePreference.System
        ? string.Format(
            Strings.T("MainWindow.ThemeToolTip.System"),
            ThemeManager.Current == ThemeKind.Dark ? Strings.T("Common.Theme.Dark") : Strings.T("Common.Theme.Light"))
        : string.Format(Strings.T("MainWindow.ThemeToolTip.Manual"), ThemeLabel);

    /// <summary>资源清单路径（启动时的「资源更新整理」需要）。</summary>
    public string? InterfacePath => _workspace.Resources.InterfacePath;

    /// <summary>状态栏：当前实例 + 连接状态 + 帧率。</summary>
    public string StatusText => _workspace.StatusSummary;

    // ---- P6.3 应用内 Toast（队列关键节点的轻提示，4 秒自隐） ----

    private string _toastTitle = string.Empty;
    private string _toastMessage = string.Empty;
    private bool _toastVisible;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    public string ToastTitle
    {
        get => _toastTitle;
        private set => SetProperty(ref _toastTitle, value);
    }

    public string ToastMessage
    {
        get => _toastMessage;
        private set => SetProperty(ref _toastMessage, value);
    }

    public bool ToastVisible
    {
        get => _toastVisible;
        private set => SetProperty(ref _toastVisible, value);
    }

    /// <summary>弹一条应用内提示，4 秒后自动消失。</summary>
    public void ShowToast(string title, string message)
    {
        ToastTitle = title ?? string.Empty;
        ToastMessage = message ?? string.Empty;
        ToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public void HideToast()
    {
        _toastTimer.Stop();
        ToastVisible = false;
    }

    // ---- P6.29/P6.30 游戏资源卡片（右上角常驻，直到用户点 × 收掉）----

    private bool _updateCardVisible;
    private string _updateCardText = string.Empty;
    private string _updateCardTime = string.Empty;
    private bool _updateCardError;

    /// <summary>
    /// 「已完成」卡片 10 秒后自己收掉：它盖在运行日志右上方，一直挂着会长期压住最新几行。
    /// 进行中的卡片不走这个计时器 —— 那是状态，得一直显示到装完。
    /// </summary>
    private readonly DispatcherTimer _updateCardTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    /// <summary>是否显示右上角的资源卡片。</summary>
    public bool UpdateCardVisible
    {
        get => _updateCardVisible;
        private set => SetProperty(ref _updateCardVisible, value);
    }

    /// <summary>
    /// 卡片上唯一那句话：更新中是「游戏资源正在更新」，完成后是「游戏资源已更新。」。
    /// 不再有标题/明细两层 —— 卡片只回答「现在是什么状态」。
    /// </summary>
    public string UpdateCardText
    {
        get => _updateCardText;
        private set => SetProperty(ref _updateCardText, value);
    }

    /// <summary>卡片的时刻（只有「已完成」才有；进行中这一行为空且隐藏）。</summary>
    public string UpdateCardTime
    {
        get => _updateCardTime;
        private set
        {
            if (SetProperty(ref _updateCardTime, value))
            {
                OnPropertyChanged(nameof(UpdateCardHasTime));
            }
        }
    }

    /// <summary>时刻是否显示（空白串时不占位，卡片就只剩一行字）。</summary>
    public bool UpdateCardHasTime => !string.IsNullOrEmpty(_updateCardTime);

    /// <summary>失败时整张卡片转成危险色。</summary>
    public bool UpdateCardIsError
    {
        get => _updateCardError;
        private set => SetProperty(ref _updateCardError, value);
    }

    public ICommand ToggleThemeCommand { get; }
    public ICommand AddInstanceCommand { get; }
    public ICommand CloseInstanceCommand { get; }
    public ICommand HideToastCommand { get; }

    /// <summary>关掉右上角的更新提示卡片（不打断更新本身）。</summary>
    public ICommand HideUpdateCardCommand { get; }

    /// <summary>点击顶栏更新提示：跳到「设置 → 更新」页（需求1）。</summary>
    public ICommand OpenUpdateCommand { get; }

    /// <summary>顶栏的「?」：随时重看一遍新手引导（遮罩挂在主窗口上，这里只发请求）。</summary>
    public ICommand StartGuideCommand { get; }

    public MainViewModel()
        : this(new InstanceWorkspace())
    {
    }

    public MainViewModel(InstanceWorkspace workspace)
    {
        _workspace = workspace;
        _workspace.CurrentChanged += OnWorkspaceCurrentChanged;
        _workspace.PropertyChanged += OnWorkspacePropertyChanged;
        _workspace.Instances.CollectionChanged += OnInstancesChanged;
        _workspace.Notifier.ToastRequested += OnToastRequested;
        _toastTimer.Tick += (_, _) => HideToast();
        _updateCardTimer.Tick += (_, _) =>
        {
            _updateCardTimer.Stop();
            UpdateCardVisible = false;
        };

        Tasks = new TasksViewModel(_workspace);
        InstancePage = new InstancesViewModel(_workspace);
        Tools = new ToolsViewModel(_workspace);
        SettingsPage = new SettingsViewModel(_workspace);

        // P6.30：运行日志里「游戏资源已更新。」那行是可点链接，点了跳「设置 → 更新」
        Tasks.OpenUpdatePage = OpenUpdatePage;

        NavigationItems.Add(new NavigationItem { Name = "一键长草", NameKey = "Nav.Tasks", Icon = AppIcons.Play, PageFactory = () => Tasks });
        NavigationItems.Add(new NavigationItem { Name = "多实例", NameKey = "Nav.Instances", Icon = AppIcons.Layers, PageFactory = () => InstancePage });
        NavigationItems.Add(new NavigationItem { Name = "小工具", NameKey = "Nav.Tools", Icon = AppIcons.Tools, PageFactory = () => Tools });
        NavigationItems.Add(new NavigationItem { Name = "设置", NameKey = "Nav.Settings", Icon = AppIcons.Gear, PageFactory = () => SettingsPage });

        SelectedItem = NavigationItems[0];

        ToggleThemeCommand = new RelayCommand(_ => CycleThemePreference());

        AddInstanceCommand = new RelayCommand(_ => _workspace.Add());
        CloseInstanceCommand = new RelayCommand(parameter =>
        {
            if (parameter is InstanceViewModel target && _workspace.Instances.Count > 1)
            {
                _workspace.Remove(target, out _);
            }
        });
        HideToastCommand = new RelayCommand(_ => HideToast());
        HideUpdateCardCommand = new RelayCommand(_ =>
        {
            _updateCardTimer.Stop();
            UpdateCardVisible = false;
        });
        StartGuideCommand = new RelayCommand(_ => GuideHost.RequestStart(0));
        OpenUpdateCommand = new RelayCommand(_ => OpenUpdatePage());

        // P5.4：定时调度随程序启动，不依赖「小工具」页是否被打开
        _workspace.Timers.Start();

        // P6.29：更新进度（下载百分比 / 速度）在后台线程来，切回 UI 线程再改属性
        _workspace.Updater.ProgressChanged += OnUpdateProgressChanged;

        // P6.3 子系统：启动后后台检查更新（可用且自动则静默更新；否则仅弹提示）
        _ = _workspace.Updater.CheckAndAutoUpdateAsync();

        // P6.3 子系统：公告（未开启自动检查或未到间隔时不会发请求）
        _ = _workspace.Announcements.RefreshIfDueAsync();

        // P6.4：设置页改主题、跟随系统时 Windows 主题变了 —— 右上角按钮都要跟着变
        ThemeManager.Changed += OnThemeChanged;
        Strings.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>点击顶栏更新提示：切到「设置」页并定位到「更新」分类（需求1）。</summary>
    private void OpenUpdatePage()
    {
        NavigationItem? settings = NavigationItems.FirstOrDefault(i =>
            string.Equals(i.NameKey, "Nav.Settings", StringComparison.Ordinal));
        if (settings is not null)
        {
            SelectedItem = settings;
        }

        SettingsPage.Select("更新");
    }

    /// <summary>主题按钮：暗色 → 明色 → 跟随系统 → 暗色 循环（与设置页共用同一份配置）。</summary>
    private void CycleThemePreference()
    {
        ThemePreference next = ThemeManager.Preference switch
        {
            ThemePreference.Dark => ThemePreference.Light,
            ThemePreference.Light => ThemePreference.System,
            _ => ThemePreference.Dark,
        };

        SetThemePreference(next);
    }

    /// <summary>
    /// 设置主题偏好：先落盘再应用。
    /// <para>先落盘的原因是「跟随系统」下切换后可能立刻取不到磁盘上的旧值，
    /// 而配置写入是同步的，不会出现界面已变、重启又变回去。</para>
    /// </summary>
    public void SetThemePreference(ThemePreference preference)
    {
        string value = ThemeManager.ToConfigValue(preference);
        if (!string.Equals(Settings.Appearance.Theme, value, StringComparison.Ordinal))
        {
            Settings.Appearance.Theme = value;
            _workspace.Configurations.UpdateSettings(Settings);
        }

        ThemeManager.ApplyPreference(preference);
    }

    /// <summary>应用设置实例（与设置页读写的是同一份，改完即生效）。</summary>
    public MaaYYS.Engine.Config.AppSettings Settings => _workspace.Configurations.Settings;

    /// <summary>
    /// 语言变了：页签名与主题按钮文字都是**计算属性**，绑定不会自己重取，得显式通知。
    /// XAML 里那些静态文案由 <c>LocExtension</c> 自己刷新，这里只管代码拼出来的部分。
    /// </summary>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (NavigationItem item in NavigationItems)
        {
            item.RaiseDisplayNameChanged();
        }

        OnPropertyChanged(nameof(ThemeLabel));
        OnPropertyChanged(nameof(ThemeToolTip));

        // 顶栏更新提示是计算属性（取自 strings.json），换语言后必须显式通知一次
        OnPropertyChanged(nameof(UpdateBannerText));
        OnPropertyChanged(nameof(Title));
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(ThemeLabel));
        OnPropertyChanged(nameof(ThemeToolTip));
    }

    /// <summary>更新进度来自后台下载线程，切回 UI 线程再改属性。</summary>
    private void OnUpdateProgressChanged(object? sender, UpdateProgressEventArgs e)
    {
        System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            ApplyUpdateProgress(e);
            return;
        }

        dispatcher.BeginInvoke(() => ApplyUpdateProgress(e));
    }

    /// <summary>
    /// 把一次进度落到右上角的卡片上（演示开关也走这里，保证两条路径长得一模一样）。
    /// <para>
    /// 卡片只显示状态那一句「游戏资源正在更新」：进度细节在运行日志里（那行会原地刷新），
    /// 卡片再排一遍「已下载 / 总量 / 速度 / 百分比」只会把两处都说一遍。
    /// </para>
    /// </summary>
    public void ApplyUpdateProgress(UpdateProgressEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        UpdateCardText = e.Title;
        UpdateCardTime = string.Empty;   // 进行中不给时刻，卡片就一行字
        UpdateCardIsError = e.IsError;
        UpdateCardVisible = true;

        // 进行中是「状态」：不自动收，装完或失败前一直挂着
        _updateCardTimer.Stop();
    }

    /// <summary>
    /// 「游戏资源已更新。」（P6.30）：更新重启后的第一条提示。
    /// <para>
    /// 卡片就留在更新时那个位置，只把文案换成完成态并补上时刻 —— 用户看到的是
    /// 「同一个东西换了状态」，而不是右下角又冒出另一种通知。日志同时追加一行
    /// 强调色的可点链接（点它跳到「设置 → 更新」）。
    /// </para>
    /// </summary>
    /// <param name="completion">完成记录（版本 + 时刻）。</param>
    /// <param name="writeLog">是否同时写日志（演示只想要提示时可关掉）。</param>
    public void NotifyUpdateFinished(UpdateCompletion completion, bool writeLog = true)
    {
        ArgumentNullException.ThrowIfNull(completion);

        if (writeLog)
        {
            _workspace.Log.Write(new LogEntry
            {
                Level = LogLevel.Info,
                Source = "Updater",
                Category = LogCategories.UpdateDone,
                Message = Strings.T("Code.MainViewModel.001", "游戏资源已更新。"),
                Details = string.IsNullOrWhiteSpace(completion.Version) ? null : completion.Version,
                Time = completion.Time,
            });
        }

        UpdateCardText = Strings.T("Code.MainViewModel.001", "游戏资源已更新。");
        UpdateCardTime = completion.TimeText;
        UpdateCardIsError = false;
        UpdateCardVisible = true;

        // 完成是「事件」：像系统通知那样停一会儿就收，别长期压在日志头上
        _updateCardTimer.Stop();
        _updateCardTimer.Start();
    }

    /// <summary>
    /// 启动时消费「上次更新已完成」的标记（由 apply-update.ps1 在覆盖成功后写入）。
    /// 有标记就弹通知 + 写日志；标记读到即删，只对紧接着的那一次启动有效。
    /// </summary>
    /// <returns>本次启动是否展示了「已更新」提示。</returns>
    public bool TryShowPendingUpdateCompletion()
    {
        string? configDirectory = Path.GetDirectoryName(_workspace.Configurations.Path);
        if (string.IsNullOrEmpty(configDirectory))
        {
            return false;
        }

        if (!UpdateResultStore.TryConsume(configDirectory, out UpdateCompletion? completion) || completion is null)
        {
            return false;
        }

        NotifyUpdateFinished(completion);
        return true;
    }

    /// <summary>实例清单路径（设置页 / 调试输出用）。</summary>
    public string InstanceStorePath => _workspace.Store.Path;

    /// <summary>切换页签（调试截图 --page N 用）。</summary>
    public void SelectPage(int index)
    {
        if (index >= 0 && index < NavigationItems.Count)
        {
            SelectedItem = NavigationItems[index];
        }
    }

    /// <summary>按名称选页签（调试截图 --tab 名称 用，避免改布局后下标漂移）。</summary>
    public bool SelectPageByName(string name)
    {
        NavigationItem? target = NavigationItems.FirstOrDefault(i =>
            string.Equals(i.Name, name, StringComparison.Ordinal));
        if (target is null)
        {
            return false;
        }

        SelectedItem = target;
        return true;
    }

    /// <summary>按名称或 Id 选择实例（调试截图 --instance 用）。</summary>
    public bool SelectInstance(string key)
    {
        InstanceViewModel? target = Instances.FirstOrDefault(i =>
                                     string.Equals(i.Id, key, StringComparison.OrdinalIgnoreCase)) ??
                                 Instances.FirstOrDefault(i =>
                                     string.Equals(i.DisplayName, key, StringComparison.Ordinal));
        if (target is null)
        {
            return false;
        }

        CurrentInstance = target;
        return true;
    }

    private void OnWorkspaceCurrentChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CurrentInstance));
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnToastRequested(object? sender, ToastEventArgs e)
    {
        // 来自队列回调线程，但 NotificationService 已用 UI 同步上下文抛回主线程
        ShowToast(e.Title, e.Message);
    }

    private void OnInstancesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Instances));
    }

    /// <summary>
    /// 转发工作区的状态摘要变化。缺这一步时，实例「连接成功/失败」只刷新标签圆点，
    /// 状态栏会一直停在切换实例那一刻的文案（实测：标签显示已连接、状态栏仍写未连接）。
    /// </summary>
    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstanceWorkspace.StatusSummary))
        {
            OnPropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>窗口关闭时释放各页面与各实例持有的原生资源。</summary>
    public void Dispose()
    {
        _workspace.CurrentChanged -= OnWorkspaceCurrentChanged;
        _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
        _workspace.Instances.CollectionChanged -= OnInstancesChanged;
        _workspace.Notifier.ToastRequested -= OnToastRequested;
        _workspace.Updater.ProgressChanged -= OnUpdateProgressChanged;
        ThemeManager.Changed -= OnThemeChanged;
        _toastTimer.Stop();
        _updateCardTimer.Stop();

        // 常驻页面可能既被导航项持有、又被字段持有，用引用相等去重，避免同一 VM 释放两次
        HashSet<IDisposable> released = new(ReferenceEqualityComparer.Instance);

        foreach (NavigationItem item in NavigationItems)
        {
            if (item.CreatedPage is IDisposable disposable && released.Add(disposable))
            {
                disposable.Dispose();
            }
        }

        foreach (IDisposable extra in new IDisposable[] { Tasks, Tools, InstancePage })
        {
            if (released.Add(extra))
            {
                extra.Dispose();
            }
        }

        _workspace.Dispose();
    }
}
