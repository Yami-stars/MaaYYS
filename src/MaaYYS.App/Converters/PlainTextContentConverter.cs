using System.Globalization;
using System.Windows.Data;

namespace MaaYYS.App.Converters;

/// <summary>
/// 判断提示框的内容是不是「纯文本」（P6.18）。
/// <para>
/// <see cref="System.Windows.Controls.ToolTip"/> 的内容有两种形态：字符串（按钮上的
/// 一句话提示）和面板（任务行提示、齿轮提示那几个 StackPanel，要加粗/分多段）。全局样式里
/// 给字符串内容加了「限宽 + 折行」的 <c>ContentTemplate</c>，而 <c>ContentTemplate</c> 是
/// 不管内容类型一律套用的 —— 套到 StackPanel 上，模板里的 <c>TextBlock Text="{Binding}"</c>
/// 就把整个面板对象 <c>ToString()</c> 了一遍，界面上直接出现
/// <c>System.Windows.Controls.StackPanel</c> 这行字。
/// </para>
/// <para>
/// 所以样式里用触发器按内容类型把模板撤回：只有字符串走折行模板，面板内容交还给
/// ContentPresenter 默认渲染（面板本来自己就排好版了）。
/// </para>
/// </summary>
public sealed class PlainTextContentConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
