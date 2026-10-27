using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using MaaYys.Engine.Localization;

namespace MaaYys.App.ViewModels;

/// <summary>导航项；P2.1 为占位页，P5/P6 替换为真实页面。</summary>
public sealed class NavigationItem : INotifyPropertyChanged
{
    private string _name = string.Empty;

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

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 语言变了：显示名是计算属性，绑定不会自己刷新，得显式通知一次。
    /// 由持有这些项的 ViewModel 在 <c>Strings.LanguageChanged</c> 时逐个调用。
    /// </summary>
    public void RaiseDisplayNameChanged() => OnPropertyChanged(nameof(DisplayName));

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
