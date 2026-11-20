using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace MaaYYS.Engine.Localization;

/// <summary>
/// 界面文案（P6.4）：查表取当前语言的字符串。
/// <para>
/// 放在 Engine 而不是 App 层，是因为运行日志在 Engine 里产生 —— 类库不能引用
/// <c>System.Windows</c>，所以字典核心必须是一个不依赖 WPF 的纯实现，App 层再
/// 在它之上做 XAML 绑定。
/// </para>
/// <para>
/// 回退链：当前语言 → 简体中文 → 调用方给的原文（<see cref="T(string, string)"/>）
/// → 键名。任何一环缺失都不至于把「键名」这种东西显示给用户：字典文件丢了、
/// 某个翻译还没补上，界面也只是回到中文，而不是变成一堆 <c>Settings.Window.Title</c>。
/// </para>
/// </summary>
public static class Strings
{
    /// <summary>基准语言：字典的源，也是回退终点。</summary>
    public const string FallbackLanguage = "zh-CN";

    /// <summary>
    /// 可选语言。显示名用**该语言自己的写法**（"简体中文" / "English"）：
    /// 一个看不懂当前界面的人，正是靠这一列认出自己要选哪个 —— 把它们翻译掉就失去意义了。
    /// </summary>
    public static readonly (string Code, string DisplayName)[] Languages =
    [
        (FallbackLanguage, "简体中文"),
        ("en-US", "English"),
    ];

    /// <summary>内置支持的语言（与 <see cref="Languages"/> 同源，避免两处各写一份会走偏）。</summary>
    public static readonly string[] Supported = Languages.Select(language => language.Code).ToArray();

    private const string EmbeddedName = "strings.json";
    private const string OverrideRelativePath = "resource/localization/strings.json";

    private static readonly Dictionary<string, Dictionary<string, string>> Tables =
        new(StringComparer.OrdinalIgnoreCase);

    private static string _language = FallbackLanguage;
    private static bool _loaded;

    /// <summary>当前语言（BCP-47，如 <c>zh-CN</c>）。</summary>
    public static string Language => _language;

    /// <summary>语言切换（供 XAML 绑定与界面文字刷新）。</summary>
    public static event EventHandler? LanguageChanged;

    /// <summary>是否是基准语言（基准语言下可以直接返回原文，省一次查表）。</summary>
    public static bool IsFallback => string.Equals(_language, FallbackLanguage, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 取文案。<paramref name="fallback"/> 是写在代码里的中文原文：
    /// 用它而不是「再在字典里放一份中文」，是为了让「改文案」只改一处，
    /// 且字典缺失时界面仍是完整可读的。
    /// </summary>
    public static string T(string key, string fallback)
    {
        EnsureLoaded();
        return Lookup(key) ?? fallback;
    }

    /// <summary>取文案（字典里必须有，否则返回键名 —— 仅用于字典由工具生成、不会漏的场景）。</summary>
    public static string T(string key)
    {
        EnsureLoaded();
        return Lookup(key) ?? key;
    }

    /// <summary>切换语言。未知或不支持的代码一律回落到基准语言，不抛异常。</summary>
    public static string SetLanguage(string? code)
    {
        EnsureLoaded();

        string target = Normalize(code);
        if (string.Equals(target, _language, StringComparison.OrdinalIgnoreCase) && _loaded)
        {
            return _language;
        }

        _language = target;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
        return _language;
    }

    /// <summary>把任意输入规整为支持的语言代码（不支持时回落基准语言）。</summary>
    public static string Normalize(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code))
        {
            // 分隔符统一成 '-'：手改配置时写成 zh_CN / EN_us 这类变体不该静默退回中文
            string trimmed = code.Trim().Replace('_', '-');
            foreach (string supported in Supported)
            {
                if (string.Equals(supported, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return supported;
                }
            }

            // 只给了主语言（en / zh）：挑第一个匹配的变体，别让用户因为
            // 写了 "en" 而不是 "en-US" 就退回中文。
            string prefix = trimmed.Split('-')[0];
            foreach (string supported in Supported)
            {
                if (string.Equals(supported.Split('-')[0], prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return supported;
                }
            }
        }

        return FallbackLanguage;
    }

    /// <summary>
    /// 按系统界面语言猜一个（首次启动、配置里还没写时用）。
    /// 系统语言不在支持列表里就用基准语言 —— 中文界面是本项目一直呈现的样子。
    /// </summary>
    public static string DetectFromSystem()
    {
        try
        {
            return Normalize(CultureInfo.CurrentUICulture.Name);
        }
        catch (CultureNotFoundException)
        {
            return FallbackLanguage;
        }
        catch (ArgumentException)
        {
            return FallbackLanguage;
        }
    }

    private static string? Lookup(string key)
    {
        if (Tables.TryGetValue(_language, out Dictionary<string, string>? table)
            && table.TryGetValue(key, out string? hit))
        {
            return hit;
        }

        if (Tables.TryGetValue(FallbackLanguage, out Dictionary<string, string>? fallback)
            && fallback.TryGetValue(key, out string? baseHit))
        {
            return baseHit;
        }

        return null;
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;

        // 内嵌字典先到位（保证任何情况下都有完整的一份，不会因为文件丢了变成空界面）
        Dictionary<string, Dictionary<string, string>> embedded = Parse(ReadEmbedded());

        // 外部同名文件覆盖（想临时改一句翻译不用重新编译）
        Dictionary<string, Dictionary<string, string>> external = Parse(ReadOverride());

        foreach (string language in Supported)
        {
            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            MergeInto(table, embedded, language);
            MergeInto(table, external, language);
            Tables[language] = table;
        }
    }

    private static void MergeInto(
        Dictionary<string, string> table,
        Dictionary<string, Dictionary<string, string>> source,
        string language)
    {
        if (!source.TryGetValue(language, out Dictionary<string, string>? entries))
        {
            return;
        }

        foreach (KeyValuePair<string, string> pair in entries)
        {
            table[pair.Key] = pair.Value;
        }
    }

    private static Dictionary<string, Dictionary<string, string>> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json)
                   ?? new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            // 翻译文件写坏了：跳过这一份，用上一层（内嵌 / 基准语言）继续跑。
            return new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string? ReadEmbedded()
    {
        try
        {
            Assembly assembly = typeof(Strings).Assembly;
            using Stream? stream = assembly.GetManifestResourceStream(EmbeddedName);
            if (stream is null)
            {
                return null;
            }

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException)
        {
            return null;
        }
    }

    private static string? ReadOverride()
    {
        try
        {
            string path = Path.Combine(
                AppContext.BaseDirectory,
                OverrideRelativePath.Replace('/', Path.DirectorySeparatorChar));

            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
