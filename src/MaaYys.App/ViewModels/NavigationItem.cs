using System.Windows.Media;

namespace MaaYys.App.ViewModels;

/// <summary>导航项；P2.1 为占位页，P5/P6 替换为真实页面。</summary>
public sealed class NavigationItem
{
    public string Name { get; init; } = string.Empty;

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
}
