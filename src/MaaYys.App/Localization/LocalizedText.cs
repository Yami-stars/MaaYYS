using MaaYys.Engine.Localization;

namespace MaaYys.App.Localization;

/// <summary>
/// 一段「按当前语言格式化」的运行时文案（D3：C# 侧 i18n）。
/// <para>
/// XAML 里的文案由 <see cref="LocExtension"/> 在语言切换时重新取值，但 C# 里动态拼出来的
/// 状态文字（「连接失败：xxx」「已加载 N 个包」）是赋值时固化的字符串，切换语言后不会自己变。
/// 这里把「键 + 中文原文 + 参数」存下来，展示时再格式化：VM 只要让绑定重取一次
/// （<see cref="ViewModels.ViewModelBase"/> 会在语言切换时统一通知），文案就跟着变了。
/// </para>
/// <para>
/// 中文原文同时作为 <c>fallback</c>：字典没这条时界面仍是完整可读的中文，不会冒出键名。
/// 带参数的文案用 <c>{0}</c> 占位符，别把任务名 / 实例名这类用户数据拼进键里。
/// </para>
/// </summary>
public readonly struct LocalizedText
{
    private readonly string? _key;
    private readonly string? _fallback;
    private readonly object?[]? _args;

    private LocalizedText(string key, string fallback, object?[]? args)
    {
        _key = key;
        _fallback = fallback;
        _args = args;
    }

    /// <summary>构造一段文案。<paramref name="fallback"/> 是中文原文（也是模板）。</summary>
    public static LocalizedText Of(string key, string fallback, params object?[] args)
        => new(key, fallback, args);

    /// <summary>按当前语言格式化后的正文。默认实例返回空串，不会抛异常。</summary>
    public string Text
    {
        get
        {
            if (string.IsNullOrEmpty(_key))
            {
                return string.Empty;
            }

            string template = Strings.T(_key, _fallback ?? string.Empty);
            return _args is { Length: > 0 } ? string.Format(template, _args) : template;
        }
    }

    public override string ToString() => Text;
}
