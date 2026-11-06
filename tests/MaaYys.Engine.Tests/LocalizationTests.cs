using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using MaaYys.Engine.Localization;
using MaaYys.Engine.Logging;
using Xunit;

namespace MaaYys.Engine.Tests;

/// <summary>
/// 界面文案：查表、回退链、语言代码规整。
/// <para>
/// 语言是**进程级静态状态**，所以这些用例放在同一个类里（xUnit 保证同一类的用例串行），
/// 并且每个用例结束后都把语言还原 —— 否则测试顺序一变结果就跟着变。
/// </para>
/// </summary>
public sealed class LocalizationTests : IDisposable
{
    private const string KnownKey = "SettingsView.TextBlock1.Text";

    public void Dispose() => Strings.SetLanguage(Strings.FallbackLanguage);

    [Fact]
    public void T_KnownKey_ReturnsChineseByDefault()
    {
        Strings.SetLanguage(Strings.FallbackLanguage);

        Assert.Equal("设置", Strings.T(KnownKey));
    }

    [Fact]
    public void T_AfterSwitchingToEnglish_ReturnsEnglish()
    {
        Strings.SetLanguage("en-US");

        Assert.Equal("Settings", Strings.T(KnownKey));
    }

    [Fact]
    public void BothDictionaries_HaveExactlyTheSameKeys()
    {
        // 「英文缺一句就回退中文」这条回退链，在两份字典键完全对齐时是构造不出来的，
        // 所以改成盯住对齐本身：任何一句中文没有对应英文，这一条就会挂。
        // 翻译漏了远比回退链坏了常见，真正要防的是前者。
        using Stream? stream = typeof(Strings).Assembly.GetManifestResourceStream("strings.json");
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream!);
        var table = JsonSerializer.Deserialize
            <Dictionary<string, Dictionary<string, string>>>(reader.ReadToEnd());
        Assert.NotNull(table);

        string[] chinese = table!["zh-CN"].Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        string[] english = table["en-US"].Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();

        Assert.Equal(chinese, english);
        Assert.NotEmpty(chinese);
    }

    [Fact]
    public void T_KeyMissingEverywhere_ReturnsFallbackText()
    {
        Assert.Equal("原文", Strings.T("No.Such.Key.Anywhere", "原文"));
    }

    [Fact]
    public void T_KeyMissingEverywhere_WithoutFallback_ReturnsKey()
    {
        Assert.Equal("No.Such.Key.Anywhere", Strings.T("No.Such.Key.Anywhere"));
    }

    [Fact]
    public void SetLanguage_SameValue_DoesNotRaiseChanged()
    {
        Strings.SetLanguage(Strings.FallbackLanguage);

        int raised = 0;
        void Count(object? sender, EventArgs e) => raised++;
        Strings.LanguageChanged += Count;
        try
        {
            Strings.SetLanguage(Strings.FallbackLanguage);
            Strings.SetLanguage("zh-CN");
        }
        finally
        {
            Strings.LanguageChanged -= Count;
        }

        Assert.Equal(0, raised);
    }

    [Fact]
    public void SetLanguage_DifferentValue_RaisesChangedOnce()
    {
        Strings.SetLanguage(Strings.FallbackLanguage);

        int raised = 0;
        void Count(object? sender, EventArgs e) => raised++;
        Strings.LanguageChanged += Count;
        try
        {
            Strings.SetLanguage("en-US");
        }
        finally
        {
            Strings.LanguageChanged -= Count;
        }

        Assert.Equal(1, raised);
    }

    [Theory]
    [InlineData("en-US", "en-US")]
    [InlineData("en", "en-US")]          // 只给主语言也要认，别退回中文
    [InlineData("EN_us", "en-US")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh", "zh-CN")]
    [InlineData("ja-JP", "zh-CN")]       // 不支持的语言 → 基准语言
    [InlineData("", "zh-CN")]
    [InlineData(null, "zh-CN")]
    public void Normalize_MapsToSupportedLanguage(string? input, string expected)
        => Assert.Equal(expected, Strings.Normalize(input));

    [Fact]
    public void DetectFromSystem_NeverReturnsUnsupportedLanguage()
    {
        string detected = Strings.DetectFromSystem();

        Assert.Contains(detected, Strings.Supported);
    }

    [Fact]
    public void Supported_ContainsFallbackFirst()
    {
        // 基准语言排第一：界面上「语言」下拉的默认位置、以及回退顺序都依赖这个约定
        Assert.Equal(Strings.FallbackLanguage, Strings.Supported[0]);
    }

    [Fact]
    public void Languages_UseEachOwnName()
    {
        // 显示名不翻译：看不懂当前界面的人正是靠这一列认出自己要选哪个
        Assert.Contains(Strings.Languages, language => language.DisplayName == "简体中文");
        Assert.Contains(Strings.Languages, language => language.DisplayName == "English");
    }

    [Fact]
    public void EmbeddedDictionaries_AreActuallyLoaded()
    {
        // 字典是内嵌资源：这一条挂了说明 csproj 的 EmbeddedResource 没生效，
        // 界面会变成一堆键名 —— 必须有人盯住
        Strings.SetLanguage("en-US");
        Assert.Equal("Settings", Strings.T(KnownKey));

        Strings.SetLanguage("zh-CN");
        Assert.Equal("设置", Strings.T(KnownKey));
    }

    [Fact]
    public void SetLanguage_ReturnsTheResolvedCode()
    {
        // 返回**实际生效**的代码，而不是原样回显：界面上「语言」下拉的高亮位置
        // 依赖它，把 "EN_us" 原样存回去会让下拉找不到对应项而跳回「跟随系统」
        Assert.Equal("en-US", Strings.SetLanguage("EN_us"));
        Assert.Equal("zh-CN", Strings.SetLanguage("ja-JP"));
    }

    // ---- D3：C# 侧文案与引擎日志 ------------------------------------------------

    private static Dictionary<string, Dictionary<string, string>> ReadEmbeddedTable()
    {
        using Stream? stream = typeof(Strings).Assembly.GetManifestResourceStream("strings.json");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        var table = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(reader.ReadToEnd());
        Assert.NotNull(table);
        return table!;
    }

    /// <summary>模板里的占位符编号序列：中英不一致时 string.Format 会在运行时炸。</summary>
    private static string Placeholders(string template)
        => string.Join(",", System.Text.RegularExpressions.Regex
            .Matches(template, @"\{(\d+)(?::[^{}]*)?\}")
            .Select(match => match.Groups[1].Value));

    [Fact]
    public void CodeKeys_HaveMatchingPlaceholdersInBothLanguages()
    {
        var table = ReadEmbeddedTable();
        string[] keys = table["zh-CN"].Keys
            .Where(key => key.StartsWith("Code.", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(keys);

        foreach (string key in keys)
        {
            Assert.True(table["en-US"].TryGetValue(key, out string? english), $"{key} 缺英文翻译");
            Assert.False(string.IsNullOrWhiteSpace(english), $"{key} 英文为空");
            Assert.Equal(Placeholders(table["zh-CN"][key]), Placeholders(english!));

            string stripped = System.Text.RegularExpressions.Regex.Replace(
                english!, @"\{\d+(?::[^{}]*)?\}", string.Empty);
            Assert.DoesNotContain('{', stripped);
            Assert.DoesNotContain('}', stripped);
        }
    }

    [Fact]
    public void CodeKeys_AreActuallyTranslated()
    {
        var table = ReadEmbeddedTable();
        string[] keys = table["zh-CN"].Keys
            .Where(key => key.StartsWith("Code.", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(keys);

        foreach (string key in keys)
        {
            Assert.NotEqual(table["zh-CN"][key], table["en-US"][key]);
            Assert.DoesNotMatch(@"[\u4e00-\u9fff]", table["en-US"][key]);
        }
    }

    [Fact]
    public void EngineLogText_FollowsCurrentLanguage()
    {
        Strings.SetLanguage(Strings.FallbackLanguage);
        string chineseLabel = LogLevels.Label(LogLevel.Warn);
        string chineseDescribe = FrameworkLogTranslator.Describe("Resource.Loading.Succeeded", null);

        Strings.SetLanguage("en-US");
        Assert.NotEqual(chineseLabel, LogLevels.Label(LogLevel.Warn));
        Assert.NotEqual(chineseDescribe, FrameworkLogTranslator.Describe("Resource.Loading.Succeeded", null));
        Assert.DoesNotMatch(@"[\u4e00-\u9fff]", LogLevels.Label(LogLevel.Warn));
    }

    [Fact]
    public void QueueStartedCategory_IsStructuralNotChineseText()
    {
        // D3：分隔行判定改读 Category，不再靠 Message.StartsWith("开始执行")
        Assert.Equal("queue.start", LogCategories.QueueStarted);
        Assert.NotEqual("queue", LogCategories.QueueStarted);

        var entry = new LogEntry
        {
            Category = LogCategories.QueueStarted,
            Message = "Start executing the queue",
            Level = LogLevel.Info,
        };
        Assert.Equal(LogCategories.QueueStarted, entry.Category);
    }
}
