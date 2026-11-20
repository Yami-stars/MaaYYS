using System.Collections.ObjectModel;
using System.Windows.Input;
using MaaYYS.App.Services;
using MaaYYS.Engine.Localization;
using MaaYYS.App.Themes;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// 设置页（P6.2 / P6.3 / P6.4，P7.1 重排）：左侧目录 + 右侧一条长滚动。
/// <para>
/// P7.1 之前是「点左栏换一页」，每页自带 <see cref="System.Windows.Controls.ScrollViewer"/>；
/// 现在所有分类按顺序堆在同一条滚动里，每个分类是可折叠的分节，左栏退化成目录：
/// 点目录滚到对应分节，滚动手动翻页时左栏高亮跟着走。
/// </para>
/// <para>
/// 分类顺序：切换配置 / 定时执行 / 外观 / 窗口 / 连接 / 启动 / 运行 / 通知 / 更新 / 公告 /
/// 日志与缓存 / 引导 / 关于 / 远程控制（高级）。
/// 「远程控制」默认收在「显示高级设置」后面。<c>IsExpanded</c> 控制分节折叠，默认全展开。
/// </para>
/// </summary>
public sealed class SettingsViewModel : ViewModelBase, IDisposable
{
    /// <summary>全部分类（含被过滤掉、被高级开关藏起来的），顺序即右栏分节顺序。</summary>
    private readonly List<NavigationItem> _allSections = [];

    private NavigationItem? _selected;
    private bool _showAdvanced;
    private string _searchText = string.Empty;

    public SettingsViewModel()
        : this(null)
    {
    }

    public SettingsViewModel(InstanceWorkspace? workspace)
    {
        Add("切换配置", "Settings.SwitchConfiguration", "Settings.Search.SwitchConfiguration", AppIcons.Swap,
            () => new SwitchConfigurationViewModel(workspace));
        Add("定时执行", "Settings.ScheduledRun", "Settings.Search.ScheduledRun", AppIcons.Clock,
            () => new ScheduledRunSettingsViewModel(workspace));
        Add("外观", "Settings.Appearance", "Settings.Search.Appearance", AppIcons.Palette,
            () => new AppearanceSettingsViewModel(workspace));
        Add("窗口", "Settings.Window", "Settings.Search.Window", AppIcons.Window,
            () => new WindowSettingsViewModel(workspace));
        Add("连接", "Settings.Connection", "Settings.Search.Connection", AppIcons.Swap,
            () => new ConnectionSettingsViewModel(workspace));
        Add("启动", "Settings.Startup", "Settings.Search.Startup", AppIcons.Power,
            () => new StartupSettingsViewModel(workspace));
        Add("运行", "Settings.Run", "Settings.Search.Run", AppIcons.Bolt,
            () => new RunSettingsViewModel(workspace));
        Add("通知", "Settings.Notification", "Settings.Search.Notification", AppIcons.Bell,
            () => new NotificationSettingsViewModel(workspace));
        Add("更新", "Settings.Update", "Settings.Search.Update", AppIcons.Refresh,
            () => new UpdateSettingsViewModel(workspace));
        Add("公告", "Settings.Announcement", "Settings.Search.Announcement", AppIcons.Megaphone,
            () => new AnnouncementSettingsViewModel(workspace));
        Add("日志与缓存", "Settings.Storage", "Settings.Search.Storage", AppIcons.Lines,
            () => new StorageSettingsViewModel(workspace));
        Add("引导", "Settings.Guide", "Settings.Search.Guide", AppIcons.Compass,
            () => new GuideSettingsViewModel(workspace));
        Add("关于", "Settings.About", "Settings.Search.About", AppIcons.Info,
            () => new AboutViewModel(workspace));
        Add("账号管理", "Settings.AccountManagement", "Settings.Search.AccountManagement", AppIcons.Layers,
            () => new AccountManagementSettingsViewModel(workspace), advanced: true);
        Add("远程控制", "Settings.Remote", "Settings.Search.Remote", AppIcons.Globe,
            () => new RemoteSettingsViewModel(workspace), advanced: true);

        ToggleAdvancedCommand = new RelayCommand(_ => ShowAdvanced = !ShowAdvanced);

        RefreshSections();
        _selected = Sections.FirstOrDefault();
    }

    private void Add(string name, string nameKey, string keywordsKey, System.Windows.Media.Geometry icon,
        Func<ViewModelBase> factory, bool advanced = false)
    {
        _allSections.Add(new NavigationItem
        {
            Name = name,
            NameKey = nameKey,
            KeywordsKey = keywordsKey,
            Icon = icon,
            PageFactory = factory,
            IsAdvanced = advanced,
        });
    }

    /// <summary>当前要显示的分节（已按搜索词与高级开关过滤），左栏与右栏共用这一份。</summary>
    public ObservableCollection<NavigationItem> Sections { get; } = [];

    /// <summary>左栏当前高亮项。点它 → 右栏滚过去；右栏滚动 → 它自己被改（见 SettingsView.xaml.cs）。</summary>
    public NavigationItem? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                // 点目录时正文可能还没建过（折叠状态从没展开过）
                value?.EnsureContent();
                OnPropertyChanged(nameof(Current));
            }
        }
    }

    /// <summary>调试参数 / 更新流程要拿「当前分类的 ViewModel」时用。</summary>
    public ViewModelBase? Current => _selected?.Page;

    /// <summary>是否显示高级设置（远程控制）。</summary>
    public bool ShowAdvanced
    {
        get => _showAdvanced;
        set
        {
            if (SetProperty(ref _showAdvanced, value))
            {
                OnPropertyChanged(nameof(AdvancedToggleText));
                RefreshSections();
            }
        }
    }

    /// <summary>「显示高级设置 / 隐藏高级设置」按钮文字（跟随语言与开关状态）。</summary>
    public string AdvancedToggleText => ShowAdvanced
        ? Strings.T("Settings.Advanced.Hide", "隐藏高级设置")
        : Strings.T("Settings.Advanced.Show", "显示高级设置");

    public ICommand ToggleAdvancedCommand { get; }

    /// <summary>左栏搜索框内容：按分类名 + 关键词实时过滤，右栏同步只剩命中的分节。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                RefreshSections();
            }
        }
    }

    /// <summary>过滤后一项都不剩时给一句提示，而不是留一片空白。</summary>
    public bool HasNoMatch => Sections.Count == 0;

    /// <summary>按名字切分类（调试参数 <c>--settings 连接</c>）。</summary>
    public bool Select(string name)
    {
        NavigationItem? item = _allSections.FirstOrDefault(i =>
            string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            return false;
        }

        // 代码/AI 调过来的目标必须真的能看见：清掉搜索词，高级项顺手把开关打开
        SearchText = string.Empty;
        if (item.IsAdvanced && !ShowAdvanced)
        {
            ShowAdvanced = true;
        }

        Selected = item;
        return true;
    }

    /// <summary>按下标切分类（顺序见 <see cref="_allSections"/> 的构造顺序）。</summary>
    public void Select(int index)
    {
        if (index >= 0 && index < _allSections.Count)
        {
            Selected = _allSections[index];
        }
    }

    /// <summary>
    /// 清空图片缓存（调试参数 <c>--clear-cache</c> 用）：转发到「日志与缓存」子页，
    /// 并确保该子页已创建。
    /// </summary>
    public Task ClearAsync()
    {
        Select("日志与缓存");
        return Current is StorageSettingsViewModel storage ? storage.ClearAsync() : Task.CompletedTask;
    }

    /// <summary>
    /// 过滤 + 排序，增量同步到 <see cref="Sections"/>。
    /// <para>
    /// 为什么不 <c>Clear()</c> 后重建：ObservableCollection 清空会让右栏所有分节容器
    /// （连同已建好的控件树）被丢掉重来，每敲一个字符闪一次。用 Move/Insert/Remove 做差量，
    /// 容器能复用，只动真正进出结果集的那几项。
    /// </para>
    /// </summary>
    private void RefreshSections()
    {
        string query = SearchText.Trim();
        List<NavigationItem> wanted = [];

        foreach (NavigationItem item in _allSections)
        {
            item.ShowAdvancedDivider = false;

            if (item.IsAdvanced && !ShowAdvanced)
            {
                continue;
            }

            if (item.Matches(query))
            {
                wanted.Add(item);
            }
        }

        // 高级分组标题只画在第一个可见的高级项上
        if (wanted.FirstOrDefault(i => i.IsAdvanced) is { } firstAdvanced)
        {
            firstAdvanced.ShowAdvancedDivider = true;
        }

        for (int i = Sections.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(Sections[i]))
            {
                if (ReferenceEquals(Sections[i], _selected))
                {
                    _selected = null;
                    OnPropertyChanged(nameof(Selected));
                    OnPropertyChanged(nameof(Current));
                }

                Sections.RemoveAt(i);
            }
        }

        for (int i = 0; i < wanted.Count; i++)
        {
            if (i >= Sections.Count)
            {
                Sections.Add(wanted[i]);
            }
            else if (!ReferenceEquals(Sections[i], wanted[i]))
            {
                int existing = Sections.IndexOf(wanted[i]);
                if (existing > i)
                {
                    Sections.Move(existing, i);
                }
                else
                {
                    Sections.Insert(i, wanted[i]);
                }
            }
        }

        OnPropertyChanged(nameof(HasNoMatch));

        // 展开着的分节要有正文。折叠的（以及被高级开关藏起来的）不建，
        // 免得「远程控制」的每秒计时器、「日志与缓存」的目录扫描在用户没看时跑起来。
        foreach (NavigationItem item in wanted)
        {
            if (item.IsExpanded)
            {
                item.EnsureContent();
            }
        }
    }

    protected override void OnLanguageChanged()
    {
        foreach (NavigationItem item in _allSections)
        {
            item.RaiseDisplayNameChanged();
        }

        OnPropertyChanged(nameof(AdvancedToggleText));
        base.OnLanguageChanged();
    }

    public void Dispose()
    {
        foreach (NavigationItem item in _allSections)
        {
            if (item.CreatedPage is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
