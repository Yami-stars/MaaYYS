using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using MaaYYS.App.Services;

namespace MaaYYS.App.Views.Controls;

/// <summary>
/// 逐字彩虹文字 + 色相随时间滚动：把 <see cref="RainbowText"/> 按字符拆成一串 <see cref="Run"/>，
/// 每个字符沿 HSV 色相环递增取色，并且整体色相以约 <see cref="CycleSeconds"/> 秒一圈的速度推进 ——
/// 肉眼看到的就是一条在流动的彩虹带。
/// <para>
/// 数据来源（MAA v6.22.0 录屏逐帧采样，标题栏「检测到资源更新」那条）：
/// 红(201,26,35) → 橙(232,163,9) → 黄(241,196,32) → 绿(96,198,91) → 青(80,171,207) →
/// 蓝(51,112,223) → 品红(225,79,140)，一整圈 3.6–4.2 秒，取 4 秒；色相是**递增**方向。
/// </para>
/// <para>
/// 用独立的 RainbowText 属性而不是继承 TextBlock.Text，避免「改 Inlines → Text 变化 →
/// 再次重建」的循环。TextBlock 自身负责换行与字距，Run 边界不会乱断词。
/// </para>
/// <para>
/// 色相推进只改 <see cref="Run.Foreground"/>，且颜色全部取自预冻结的 361 色环形调色板，
/// 每帧零分配；<see cref="UiMotion.Enabled"/> 关掉动效时自动停成静态彩虹。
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

    /// <summary>相邻字符的色相增量（度）：MAA 一行 20 字走约 270°，取 14。</summary>
    private const double HueStep = 14;

    /// <summary>色相滚一整圈的时间（秒）。实测 MAA 为 3.6–4.2s，取 4。</summary>
    private const double CycleSeconds = 4;

    /// <summary>帧间隔(ms)：40ms ≈ 25fps，够顺滑又不白烧 CPU。</summary>
    private const int FrameMs = 40;

    /// <summary>每帧推进的色相：360° / (4000ms / 40ms) = 3.6°。</summary>
    private const double HuePerFrame = 360.0 * FrameMs / (CycleSeconds * 1000);

    /// <summary>饱和度 / 明度：贴参考图的鲜艳度（采样多为高饱和纯色）。</summary>
    private const double Saturation = 1.0;
    private const double Value = 1.0;

    /// <summary>0–360 度各一把冻结画刷，逐帧取用，避免每帧 new 出几百个对象。</summary>
    private static readonly SolidColorBrush[] Palette = CreatePalette();

    private readonly List<Run> _runs = new();
    private DispatcherTimer? _timer;
    private double _hueOffset;

    public RainbowTextBlock()
    {
        Loaded += (_, _) => StartTimer();
        Unloaded += (_, _) => StopTimer();
    }

    public string RainbowText
    {
        get => (string)GetValue(RainbowTextProperty);
        set => SetValue(RainbowTextProperty, value);
    }

    private static void OnRainbowTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var block = (RainbowTextBlock)d;
        block.BuildRuns(e.NewValue as string ?? string.Empty);
    }

    private void BuildRuns(string text)
    {
        Inlines.Clear();
        _runs.Clear();
        _hueOffset = 0;

        foreach (char ch in text)
        {
            if (ch == '\n')
            {
                // 换行不重置色相：让彩虹带跨行连续，像一条色带铺满整段
                Inlines.Add(new LineBreak());
                continue;
            }

            var run = new Run(ch.ToString());
            _runs.Add(run);
            Inlines.Add(run);
        }

        ApplyColors();

        if (_runs.Count > 0)
        {
            StartTimer();
        }
        else
        {
            StopTimer();
        }
    }

    /// <summary>按「起始色相 + 字序号×步进 + 时间偏移」重刷每个字的颜色。</summary>
    private void ApplyColors()
    {
        for (int i = 0; i < _runs.Count; i++)
        {
            double hue = (StartHue + (i * HueStep) + _hueOffset) % 360;
            if (hue < 0)
            {
                hue += 360;
            }

            _runs[i].Foreground = Palette[(int)Math.Round(hue) % 360];
        }
    }

    private void StartTimer()
    {
        if (!IsLoaded || _runs.Count == 0)
        {
            return;
        }

        _timer ??= new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(FrameMs),
        };

        if (_timer.IsEnabled)
        {
            return;
        }

        _timer.Tick += OnTick;
        _timer.Start();
    }

    private void StopTimer()
    {
        if (_timer is null)
        {
            return;
        }

        _timer.Tick -= OnTick;
        _timer.Stop();

        // 停在动效关闭/控件卸载这一帧上不好看，回到初始色相
        _hueOffset = 0;
        ApplyColors();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        // 设置里关了「界面动效」（或系统关了显示动画）→ 停在静态彩虹上
        if (!UiMotion.Enabled)
        {
            if (_hueOffset != 0)
            {
                _hueOffset = 0;
                ApplyColors();
            }

            return;
        }

        _hueOffset = (_hueOffset + HuePerFrame) % 360;
        ApplyColors();
    }

    private static SolidColorBrush[] CreatePalette()
    {
        var palette = new SolidColorBrush[360];
        for (int hue = 0; hue < 360; hue++)
        {
            var brush = new SolidColorBrush(HsvToColor(hue, Saturation, Value));
            brush.Freeze();
            palette[hue] = brush;
        }

        return palette;
    }

    /// <summary>HSV → WPF 颜色（hue 为度）。S/V 取 1 得到最鲜艳的纯色，与参考图一致。</summary>
    private static Color HsvToColor(double hue, double saturation, double value)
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

        return Color.FromRgb(r, g, b);
    }

    private static byte ToByte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
}
