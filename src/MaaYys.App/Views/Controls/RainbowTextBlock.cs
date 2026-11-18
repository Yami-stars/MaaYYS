using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace MaaYys.App.Views.Controls;

/// <summary>
/// 逐字彩虹文字：把 <see cref="RainbowText"/> 按字符拆成一串 <see cref="Run"/>，
/// 每个字符按固定色板循环上色（橙→粉→紫→蓝→青→绿），用来强调关键提示。
/// <para>
/// 不用普通的渐变画笔：渐变是「整段从左到右一条色带」，放大到多行后每个字只占色带一小截，
/// 看起来发闷；参考效果是「每个字一个纯色、逐字循环」，必须用 Run 逐字设 Foreground。
/// 用独立的 RainbowText 属性而不是继承 TextBlock.Text，避免「改 Inlines → Text 变化 →
/// 再次重建」的循环。TextBlock 自身负责换行与字距，Run 边界不会乱断词。
/// </para>
/// </summary>
public sealed class RainbowTextBlock : TextBlock
{
    public static readonly DependencyProperty RainbowTextProperty =
        DependencyProperty.Register(
            nameof(RainbowText),
            typeof(string),
            typeof(RainbowTextBlock),
            new PropertyMetadata(string.Empty, OnRainbowTextChanged));

    /// <summary>色板取自参考截图逐像素采样值。</summary>
    private static readonly SolidColorBrush[] Palette =
    [
        new(Color.FromRgb(0xFF, 0x5A, 0x00)), // 橙
        new(Color.FromRgb(0xFF, 0x00, 0x87)), // 粉
        new(Color.FromRgb(0xCA, 0x14, 0xF2)), // 紫
        new(Color.FromRgb(0x37, 0x78, 0xF8)), // 蓝
        new(Color.FromRgb(0x15, 0x8B, 0xB5)), // 青
        new(Color.FromRgb(0x0D, 0x87, 0x6E)), // 绿
    ];

    static RainbowTextBlock()
    {
        foreach (SolidColorBrush brush in Palette)
        {
            brush.Freeze();
        }
    }

    public string RainbowText
    {
        get => (string)GetValue(RainbowTextProperty);
        set => SetValue(RainbowTextProperty, value);
    }

    private static void OnRainbowTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var block = (RainbowTextBlock)d;
        block.Inlines.Clear();

        string text = e.NewValue as string ?? string.Empty;
        int index = 0;
        foreach (char ch in text)
        {
            if (ch == '\n')
            {
                block.Inlines.Add(new LineBreak());
                continue;
            }

            // 空格也占一个色位：保持彩虹节奏均匀，且让中英文混排时颜色分布与参考一致
            block.Inlines.Add(new Run(ch.ToString())
            {
                Foreground = Palette[index % Palette.Length],
            });
            index++;
        }
    }
}
