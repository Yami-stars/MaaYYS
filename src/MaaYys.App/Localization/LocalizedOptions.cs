using System.Collections.ObjectModel;
using System.ComponentModel;
using MaaYys.Engine.Localization;

namespace MaaYys.App.Localization;

/// <summary>
/// 下拉选项里的一条可本地化文案（D3）。
/// <para>
/// 为什么不是简单的 <see cref="string"/>：语言切换时 <c>ViewModelBase</c> 会发
/// <c>PropertyChanged(string.Empty)</c>，<c>SettingsSectionViewModel.SaveSettings()</c>
/// 也会发一次；WPF 收到空串通知会重取该 VM 上的所有绑定。若选项写成
/// <c>=> [Strings.T(...), ...]</c> 这种计算属性，每次重取都是<b>新的集合对象</b>，
/// ComboBox 一换 ItemsSource 就把 SelectedIndex 清成 -1 —— 界面上就是「完成后」
/// 下拉一片空白，双向绑定甚至会把 -1 回写进配置（把「退出程序」悄悄改成「无动作」）。
/// </para>
/// <para>
/// 因此集合与条目对象都必须长期稳定：切语言时只让条目的 <see cref="Text"/> 发一次
/// <see cref="INotifyPropertyChanged.PropertyChanged"/>，XAML 侧统一用
/// <c>DisplayMemberPath="Text"</c> 显示。选中下标、配置值、下拉展开状态一概不动。
/// </para>
/// </summary>
public sealed class LocalizedOption : INotifyPropertyChanged
{
    private readonly Func<string> _textFactory;

    private LocalizedOption(Func<string> textFactory) => _textFactory = textFactory;

    /// <summary>按字典键取文案。<paramref name="fallback"/> 是中文原文（字典缺失时兜底）。</summary>
    public static LocalizedOption Of(string key, string fallback)
        => new(() => Strings.T(key, fallback));

    /// <summary>展示时现算，供带参数 / 复合文案使用（例如「{0} 及以上」）。</summary>
    public static LocalizedOption Dynamic(Func<string> factory) => new(factory);

    /// <summary>与语言无关的固定文案：语言自称、日志来源名等。</summary>
    public static LocalizedOption Literal(string text) => new(() => text);

    /// <summary>当前语言下应显示的文字。绑定到 XAML 的 DisplayMemberPath。</summary>
    public string Text => _textFactory();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>语言切换后调用：让绑定到 <see cref="Text"/> 的显示重新取值。</summary>
    public void Refresh()
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));

    /// <summary>没有 DisplayMemberPath 的场合（ToString 取标题、日志）也能拿到当前文案。</summary>
    public override string ToString() => Text;
}

/// <summary>
/// 一组稳定的下拉选项。集合本身永不被替换；语言切换调 <see cref="Refresh"/> 即可。
/// <para>注意：不要在 VM 里写成计算属性，也不要在切语言时 Clear/重建 —— 那会重现空白下拉。</para>
/// </summary>
public sealed class LocalizedOptions : ObservableCollection<LocalizedOption>
{
    private LocalizedOptions(IEnumerable<LocalizedOption> items)
    {
        foreach (LocalizedOption item in items)
        {
            Add(item);
        }
    }

    /// <summary>用「字典键 + 中文原文」批量建选项（顺序即选中下标的语义）。</summary>
    public static LocalizedOptions Keys(params (string Key, string Fallback)[] entries)
        => new(entries.Select(entry => LocalizedOption.Of(entry.Key, entry.Fallback)));

    /// <summary>混合条目：本地化文案 + 固定文案。</summary>
    public static LocalizedOptions Create(params LocalizedOption[] items) => new(items);

    /// <summary>让所有条目重新取一次当前语言。</summary>
    public void Refresh()
    {
        foreach (LocalizedOption item in Items)
        {
            item.Refresh();
        }
    }
}
