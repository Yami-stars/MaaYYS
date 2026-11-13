using System.Globalization;
using System.Windows.Data;

namespace MaaYys.App.Converters;

/// <summary>
/// U4：按实际宽度是否达到阈值返回 bool，用于「大窗口恢复宽松间距」的 DataTrigger。
/// <para>
/// 单纯写 <c>DataTrigger Binding="{Binding ActualWidth}" Value="1100"</c> 只能做等值比较，
/// 窗口一拖动就失效；WPF 没有 UWP 的 AdaptiveTrigger，所以这里补一个比较转换器，
/// 阈值由 <c>ConverterParameter</c> 传入（如 <c>ConverterParameter=1100</c>）。
/// </para>
/// <para>
/// 绑的是 <c>Window.ActualWidth</c>，不是某个面板宽度：面板宽度取决于布局过程，
/// 首帧为 0，触发器会先落回紧凑档再跳一次；窗口宽度在布局前就已知，不会抖。
/// 非 double 输入一律返回 false（走紧凑档，保证最小窗口永远装得下）。
/// </para>
/// </summary>
public sealed class WidthThresholdConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double width = value switch
        {
            double d => d,
            float f => f,
            int i => i,
            _ => 0d,
        };

        double threshold = parameter is string text
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            ? parsed
            : double.MaxValue;

        return width >= threshold;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
