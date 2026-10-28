using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace MaaYys.Engine.Tests;

/// <summary>
/// 界面排版的「多语言约束」：这些规则写在测试里，是因为违反它们的后果只在换语言后才出现，
/// 而且**不会报错** —— 只是半个词被后画的下拉框盖住，翻截图才会发现一次。
/// 真进程体检（<c>--fit-audit</c>）负责量运行时，这两个用例负责挡住最典型的两种写法回潮。
/// </summary>
public sealed class UiLayoutLocalizationTests
{
    private static string AppDir => Path.Combine(TestPaths.RepoRoot, "src", "MaaYys.App");

    /// <summary>
    /// 文案按钮不得写死宽度：中文「复制」两个字的宽度是按中文定的，英文 Duplicate 要宽出一截，
    /// 写死 Width 就把文字切了。要用 MinWidth —— 中文下宽度不变，英文下按钮自己长出来。
    /// （内容是矢量图标的按钮不受影响：它们的 Content 不是 l10n 文案。）
    /// </summary>
    [Fact]
    public void LocalizedButtons_DoNotPinWidth()
    {
        Regex button = new(@"<Button\b[^>]*>", RegexOptions.Singleline);

        string[] offenders = Directory.GetFiles(AppDir, "*.xaml", SearchOption.AllDirectories)
            .Select(path => new { path, text = File.ReadAllText(path) })
            .SelectMany(file => button.Matches(file.text)
                .Where(match => match.Value.Contains("Content=\"{l10n:Loc")
                                && Regex.IsMatch(match.Value, @"\sWidth=""\d"))
                .Select(match => $"{Path.GetFileName(file.path)}: {OneLine(match.Value)}"))
            .ToArray();

        Assert.Empty(offenders);
    }

    /// <summary>
    /// 标签样式必须允许换行：这是「放不下」时的兜底 ——
    /// 不换行时 WPF 的 TextBlock 不裁剪，而是画到邻居身上被盖掉，看起来就是标签被吃掉半个词。
    /// </summary>
    [Theory]
    [InlineData("FieldLabel")]
    [InlineData("SectionTitle")]
    [InlineData("SettingsLabel")]
    [InlineData("SettingsSectionTitle")]
    public void LabelStyles_WrapWhenTextGrows(string styleKey)
    {
        Regex style = new($@"<Style x:Key=""{styleKey}""[^>]*>(.*?)</Style>", RegexOptions.Singleline);

        string[] found = Directory.GetFiles(AppDir, "*.xaml", SearchOption.AllDirectories)
            .Select(File.ReadAllText)
            .SelectMany(text => style.Matches(text).Select(match => match.Groups[1].Value))
            .ToArray();

        Assert.NotEmpty(found);
        Assert.All(found, body => Assert.Contains("TextWrapping\" Value=\"Wrap\"", body));
    }

    /// <summary>
    /// <c>Run.Text</c> 的绑定**默认是 TwoWay**（WPF 里少见的坑），绑到只读属性时不是静默失败，
    /// 而是在渲染阶段抛 InvalidOperationException，直接把整个界面带走 ——
    /// 「设置 → 更新 / 远程控制」两页就是这么崩的（绑的是 LastChecked / EndpointText 这类算出来的值）。
    /// 静态扫描挡住回潮：Run 的 Text 绑定必须显式写 Mode=OneWay。
    /// </summary>
    [Fact]
    public void RunTextBindings_AreExplicitlyOneWay()
    {
        Regex run = new(@"<Run\b[^>]*>", RegexOptions.Singleline);

        string[] offenders = Directory.GetFiles(AppDir, "*.xaml", SearchOption.AllDirectories)
            .Select(path => new { path, text = File.ReadAllText(path) })
            .SelectMany(file => run.Matches(file.text)
                .Where(match => match.Value.Contains("Text=\"{Binding")
                                && !match.Value.Contains("Mode=OneWay")
                                && !match.Value.Contains("Mode=OneTime"))
                .Select(match => $"{Path.GetFileName(file.path)}: {OneLine(match.Value)}"))
            .ToArray();

        Assert.Empty(offenders);
    }

    /// <summary>
    /// 参数说明只能用「?」徽标承载（P6.17）：interface.json 里的 description 有的长达两三行，
    /// 摊在每一行下面会把设置面板撑成一堵字墙，也把同一屏能看到的参数挤少。
    /// 静态扫描挡住「顺手把说明加回来」：选项行模板里不许再出现把 Description / Hint
    /// 直接铺成正文的 TextBlock。
    /// </summary>
    [Fact]
    public void TaskOptionRows_ShowDescriptionOnlyThroughHelpBadge()
    {
        string xaml = File.ReadAllText(Path.Combine(AppDir, "Views", "Pages", "TasksView.xaml"));

        Match template = Regex.Match(
            xaml,
            @"<DataTemplate x:Key=""OptionRowTemplate"">(.*?)</DataTemplate>",
            RegexOptions.Singleline);

        Assert.True(template.Success, "TasksView.xaml 里找不到 OptionRowTemplate");
        Assert.Contains("x:Key=\"HelpBadge\"", xaml);
        Assert.DoesNotContain("{Binding Description}", template.Groups[1].Value);
        Assert.DoesNotContain("{Binding Hint}", template.Groups[1].Value);
    }

    /// <summary>
    /// 提示框的「限宽 + 折行」模板只能套在纯文本内容上（P6.18）。
    /// <para>
    /// <c>ContentTemplate</c> 一经设置就无视内容类型：齿轮提示、任务行提示塞的是 StackPanel，
    /// 模板里的 <c>TextBlock Text="{Binding}"</c> 会把面板对象 <c>ToString()</c> 成
    /// 「System.Windows.Controls.StackPanel」直接印在界面上（P6.17 的回归 bug）。
    /// 这条用例盯住「按内容类型撤回模板」的那个触发器别被顺手删掉。
    /// </para>
    /// </summary>
    [Fact]
    public void ToolTipWrappingTemplate_IsRemovedForNonTextContent()
    {
        string xaml = File.ReadAllText(Path.Combine(AppDir, "App.xaml"));

        Match style = Regex.Match(
            xaml,
            @"<Style TargetType=""ToolTip"">(.*?)</Style>",
            RegexOptions.Singleline);

        Assert.True(style.Success, "App.xaml 里找不到 ToolTip 样式");

        string body = style.Groups[1].Value;
        Assert.Contains("Converter={StaticResource PlainTextContent}", body);
        Assert.Contains("Property=\"ContentTemplate\" Value=\"{x:Null}\"", body);
    }

    private static string OneLine(string value)
    {
        string flat = Regex.Replace(value, @"\s+", " ");
        return flat.Length <= 80 ? flat : flat[..80] + "…";
    }
}
