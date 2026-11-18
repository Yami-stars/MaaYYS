using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace MaaYys.App.Views.Controls;

/// <summary>
/// 逐字彩虹文字：把 <see cref="RainbowText"/> 按字符拆成一串 <see cref="Run"/>，
/// 每个字符沿 HSV 色相环递增取色，形成一条连续「流动」的彩虹带（绿→青→蓝→紫→品红→红→橙）。
/// <para>
/// 为什么是连续色相而不是几个离散色循环：MAA 参考效果里每个字的色相只差一点点，
/// 一行下来从绿平滑过渡到橙（约 270°），换行也接着上一行的色相继续 —— 整段是一条彩虹带。
/// 用固定 6 色板循环会太粗、看着「一块一块」，不是那种顺滑滚动的感觉。
/// </para>
/// <para>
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

    /// <summary>起始色相（度）：120 = 绿，与参考图首字一致。</summary>
    private const double StartHue = 120;

    /// <summary>相邻字符的色相增量（度）：实测参考图一行 20 字走约 270°，取 14。</summary>
    private const double HueStep = 14;

    /// <summary>饱和度 / 明度：贴参考图的鲜艳度（samples 多为高饱和纯色）。</summary>
    private const double Saturation = 1.0;
    private const double Value = 1.0;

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
                // 换行不重置色相：让彩虹带跨行连续，像一条色带铺满整段
                continue;
            }

            double hue = (StartHue + index * HueStep) % 360;
            block.Inlines.Add(new Run(ch.ToString())
            {
                Foreground = HsvToBrush(hue, Saturation, Value),
            });
            index++;
        }
    }

    /// <summary>HSV → WPF 颜色（hue 为度）。S/V 取 1 得到最鲜艳的纯色，与参考图一致。</summary>
    private static SolidColorBrush HsvToBrush(double hue, double saturation, double value)
    {
        double h = hue / 60.0;
        int sector = (int)Math.Floor(h) % 6;
        double f = h - Math.Floor(h);
        double p = value * (1 - saturation);
        double q = value * (1 - f * saturation);
        double t = value * (1 - (1 - f) * saturation);

        byte r, g, b;
        switch (sector)
        {
            case 0: r = ToByte(value); g = ToByte(t); b = ToByte(p); break;
            case 1: r = ToByte(q); g = ToByte(value); b = ToByte(p); break;
            case 2: r = ToByte(p); g = ToByte(value); b = ToByte(t); break;
            case 3: r = ToByte(p); g = ToByte(q); b = ToByte(value); break;
            case 4: r = ToByte(t); g = ToByte(p); b = ToByte(value); break;
            default: r = ToByte(value); g = ToByte(p); b = ToByte(q); break;
        }

        return new SolidColorBrush(Color.FromRgb(r, g, b));
    }

    private static byte ToByte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
}
