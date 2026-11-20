using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MaaYys.App.Services;

/// <summary>
/// 任务栏按钮的「橙色 ⇄ 原色」闪烁，节奏照 MAA 实拍录像复刻。
/// <para>
/// <b>为什么不用 <c>FlashWindowEx</c></b>（2026-11-20 实测结论）：
/// 单次调用只会把任务栏按钮**点亮成橙色并保持**，`uCount` / `dwTimeout` 对这颗按钮不生效；
/// 快速 TRAY/STOP 交替也不行 —— 外壳会把连续调用合并，且 STOP 要约 275ms 才熄灭，
/// 75ms 级别的交替根本画不出来。录像里那种 75ms 一换，是外壳自己在跑
/// 「点击被阻塞窗口」的动画，前提是窗口有系统标题栏（我们是自绘，触发不了）。
/// </para>
/// <para>
/// <b>做法</b>：自己换 <see cref="Window.Icon"/> —— 把原图标整枚染成橙色，再和原图标来回切。
/// 实测节奏（MAA v6.22.0 录屏 60fps 逐帧量）：每次亮/灭各 67–100ms（周期约 150ms），
/// 一段 7 次、共约 1.0 秒。但换图标这条路有下限：任务栏重绘图标要约 50–100ms，
/// 75ms 一翻会被外壳合并成「不动」（实测恒为原色），100ms 起才稳定可见 ——
/// 所以这里取 100ms 一翻、7 次（约 1.4 秒），比 MAA 略慢一点但节奏一致。
/// </para>
/// </summary>
internal static class TaskbarIconBlinker
{
    /// <summary>
    /// 亮/灭各自的持续(ms)：录像 67–100ms，但换图标低于 100ms 会被任务栏重绘吞掉，取 100。
    /// </summary>
    private const int DefaultIntervalMs = 100;

    /// <summary>一段亮几次：录像里 7 个 ON 相位。</summary>
    private const int DefaultBlinks = 7;

    private static DispatcherTimer? _timer;
    private static Window? _window;
    private static ImageSource? _original;
    private static ImageSource? _attention;
    private static int _step;
    private static int _lastStep;

    /// <summary>让 <paramref name="window"/> 的任务栏图标橙色 ⇄ 原色闪一段。</summary>
    public static void Blink(Window? window = null, int blinks = DefaultBlinks, int intervalMs = DefaultIntervalMs)
    {
        Stop();

        window ??= Application.Current?.MainWindow;
        if (window is null)
        {
            return;
        }

        ImageSource? attention = CreateAttentionIcon(window.Icon ?? LoadAppIcon());
        if (attention is null)
        {
            return;
        }

        _window = window;
        _original = window.Icon;
        _attention = attention;
        _step = 1;
        _lastStep = blinks * 2;

        window.Icon = attention;

        _timer = new DispatcherTimer(DispatcherPriority.Render, window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(intervalMs),
        };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    /// <summary>提前收尾，恢复原图标。</summary>
    public static void Stop()
    {
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
            _timer = null;
        }

        if (_window is not null)
        {
            _window.Icon = _original;
        }

        _window = null;
        _original = null;
        _attention = null;
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        if (_window is null || _attention is null)
        {
            Stop();
            return;
        }

        _step++;
        if (_step > _lastStep)
        {
            Stop();
            return;
        }

        _window.Icon = (_step % 2 == 1) ? _attention : _original;
    }

    /// <summary>
    /// 把原图标整枚染成橙色：按 #FF8A00 相乘（只保留 R，G 压到 54%，B 清零），
    /// 形状与明暗都还在，但颜色一眼就是「橙色告警」，不会被看成换了程序。
    /// </summary>
    private static ImageSource? CreateAttentionIcon(ImageSource? source)
    {
        if (source is not BitmapSource bitmapSource)
        {
            return null;
        }

        try
        {
            var converted = new FormatConvertedBitmap();
            converted.BeginInit();
            converted.Source = bitmapSource;
            converted.DestinationFormat = PixelFormats.Bgra32;
            converted.EndInit();
            converted.Freeze();

            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                if (pixels[i + 3] == 0)
                {
                    continue;
                }

                pixels[i] = 0;                                                       // B
                pixels[i + 1] = (byte)Math.Min(255, (pixels[i + 1] * 0.54) + 40);    // G
                // R 原样保留：亮处仍是亮橙，暗处保留层次
            }

            var bitmap = BitmapSource.Create(
                width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>exe 自带的多尺寸图标（csproj 里 <c>ApplicationIcon</c> + <c>Resource</c> 同一份文件）。</summary>
    private static ImageSource? LoadAppIcon()
    {
        try
        {
            // 用「相对资源」而不是 pack://application:,,,/ 形式：后者里的 ",,," 会被
            // Uri 解析器当成空端口，某些场景直接抛 UriFormatException。
            Stream? stream = Application.GetResourceStream(new Uri("Assets/MaaYys.ico", UriKind.Relative))?.Stream;
            if (stream is null)
            {
                return null;
            }

            using (stream)
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                BitmapFrame? best = null;
                foreach (BitmapFrame frame in decoder.Frames)
                {
                    if (best is null || frame.PixelWidth > best.PixelWidth)
                    {
                        best = frame;
                    }
                }

                return best;
            }
        }
        catch (Exception)
        {
            return null;
        }
    }
}
