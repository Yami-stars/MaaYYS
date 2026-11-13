using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using MaaYys.Engine.Localization;

namespace MaaYys.App.ViewModels;

/// <summary>导航项；P2.1 为占位页，P5/P6 替换为真实页面。</summary>
public sealed class NavigationItem : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private bool _isExpanded = true;

    /// <summary>
    /// 稳定标识（不随语言变化）：<c>--tab 设置</c> 这类调试参数按它匹配，
    /// 界面上显示的则是 <see cref="DisplayName"/>。两者分开，切换语言才不会让
    /// 调试参数失效 —— 否则「按名字切页」在英文界面下就得写 <c>--tab Settings</c>。
    /// </summary>
    public string Name
    {
        get => _name;
        init => _name = value;
    }

    /// <summary>
    /// 显示名的文案键（可选）。为空时直接用 <see cref="Name"/>。
    /// </summary>
    public string NameKey { get; init; } = string.Empty;

    /// <summary>界面上显示的文字（切换语言后由 <see cref="RaiseDisplayNameChanged"/> 触发刷新）。</summary>
    public string DisplayName =>
        string.IsNullOrEmpty(NameKey) ? Name : Strings.T(NameKey, Name);

    /// <summary>
    /// 搜索关键词的文案键（P7.1）。存键而不是存字面量，中英文各一套词，
    /// 这样英文界面里搜 <c>retry</c>、中文界面里搜「重试」都能命中同一个分类。
    /// </summary>
    public string KeywordsKey { get; init; } = string.Empty;

    /// <summary>
    /// 矢量图标（P6.4 第三批：此前是 <c>▶</c> <c>⚙</c> 这类字符与 emoji）。
    /// 直接给 <see cref="Geometry"/> 而不是资源键 —— XAML 里 <c>Data="{Binding Icon}"</c> 即可，
    /// 不需要在每个使用点再挂一次查资源的转换器。
    /// </summary>
    public Geometry? Icon { get; init; }

    public required Func<ViewModelBase> PageFactory { get; init; }

    private ViewModelBase? _page;

    /// <summary>懒创建 + 缓存，保证切换页签时页面状态不丢失。</summary>
    public ViewModelBase Page => _page ??= PageFactory();

    /// <summary>已创建的页面实例（未访问过则为 null），供整体释放时遍历。</summary>
    public ViewModelBase? CreatedPage => _page;

    // ===== P7.1：设置页从「点左栏换一页」改成「右栏一条长滚动、分节折叠」后新增的三块状态 =====

    /// <summary>高级项：默认收在「显示高级设置」后面，不展开就不出现在左栏和右栏。</summary>
    public bool IsAdvanced { get; init; }

    /// <summary>
    /// 分节是否展开。默认展开（对齐 MAA：进来就能看到第一屏内容），
    /// 点标题栏折叠。
    /// </summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            if (value)
            {
                EnsureContent();
            }

            OnPropertyChanged();
        }
    }

    private ViewModelBase? _content;

    /// <summary>
    /// 分节正文内容（延迟到第一次展开才创建）。
    /// <para>
    /// 为什么不在构造时就给 <see cref="Page"/>：设置页有 12 个分类，其中
    /// 「日志与缓存」构造时会扫缓存目录、「远程控制」会起一个每秒刷新的计时器，
    /// 全在启动时创建既拖慢冷启动，也让用户没打开过的东西在后台跑。
    /// </para>
    /// </summary>
    public ViewModelBase? Content
    {
        get => _content;
        private set
        {
            if (ReferenceEquals(_content, value))
            {
                return;
            }

            _content = value;
            OnPropertyChanged();
        }
    }

    public void EnsureContent()
    {
        if (_content is null)
        {
            Content = Page;
        }
    }

    /// <summary>
    /// 「高级设置」分组标题要不要画在这一项上方（P7.1）。
    /// 由 <see cref="SettingsViewModel"/> 在过滤后给第一个可见的高级项置 true：
    /// 放这里而不是模板里判断 IsAdvanced，是因为高级项多于一个时标题只该出现一次。
    /// </summary>
    public bool ShowAdvancedDivider
    {
        get => _showAdvancedDivider;
        set
        {
            if (_showAdvancedDivider == value)
            {
                return;
            }

            _showAdvancedDivider = value;
            OnPropertyChanged();
        }
    }

    private bool _showAdvancedDivider;

    /// <summary>分类名 + 关键词是否命中搜索词（空搜索词一律命中）。</summary>
    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        if (DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return KeywordsKey.Length > 0
               && Strings.T(KeywordsKey, string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 语言变了：显示名是计算属性，绑定不会自己刷新，得显式通知一次。
    /// 由持有这些项的 ViewModel 在 <c>Strings.LanguageChanged</c> 时逐个调用。
    /// </summary>
    public void RaiseDisplayNameChanged() => OnPropertyChanged(nameof(DisplayName));

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
