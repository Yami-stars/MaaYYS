using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MaaYys.App.Views.Controls;

/// <summary>
/// 时 / 分选择器（定时执行页用）：收起时是一条「09 : 00」的框，
/// 点开是两列可滚动的数字轮 + 取消 / 确定。
/// <para>
/// 为什么不用两个 <see cref="ComboBox"/>：60 个分钟项在组合框里要拖一条长滚动条，
/// 轮盘式能直接滑着看，也贴合参考图的交互。只到分钟 —— 定时任务不需要秒。
/// </para>
/// </summary>
public partial class TimeSpinner : UserControl
{
    public static readonly DependencyProperty HourProperty = DependencyProperty.Register(
        nameof(Hour), typeof(int), typeof(TimeSpinner),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((TimeSpinner)d).RefreshFace()));

    public static readonly DependencyProperty MinuteProperty = DependencyProperty.Register(
        nameof(Minute), typeof(int), typeof(TimeSpinner),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((TimeSpinner)d).RefreshFace()));

    /// <summary>收起状态显示的文字（<c>09 : 00</c>）；模板里的 TextBlock 绑它。</summary>
    private static readonly DependencyProperty FaceTextProperty = DependencyProperty.Register(
        nameof(FaceText), typeof(string), typeof(TimeSpinner), new PropertyMetadata("00 : 00"));

    public TimeSpinner()
    {
        InitializeComponent();

        HourList.ItemsSource = Enumerable.Range(0, 24).ToArray();
        MinuteList.ItemsSource = Enumerable.Range(0, 60).ToArray();
        HourList.ItemTemplate = NumberTemplate();
        MinuteList.ItemTemplate = NumberTemplate();

        RefreshFace();
    }

    /// <summary>小时（0-23）。</summary>
    public int Hour
    {
        get => (int)GetValue(HourProperty);
        set => SetValue(HourProperty, Math.Clamp(value, 0, 23));
    }

    /// <summary>分钟（0-59）。</summary>
    public int Minute
    {
        get => (int)GetValue(MinuteProperty);
        set => SetValue(MinuteProperty, Math.Clamp(value, 0, 59));
    }

    private static DataTemplate NumberTemplate()
    {
        var factory = new FrameworkElementFactory(typeof(TextBlock));
        factory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding
        {
            StringFormat = "{0:00}",
        });
        return new DataTemplate { VisualTree = factory };
    }

    private string FaceText
    {
        get => (string)GetValue(FaceTextProperty);
        set => SetValue(FaceTextProperty, value);
    }

    private void RefreshFace() => FaceText = $"{Hour:00} : {Minute:00}";

    private void Face_Click(object sender, RoutedEventArgs e)
    {
        // 每次打开都从当前值起步；取消 / 点外面关掉就等于放弃这次改动
        HourList.SelectedItem = Hour;
        MinuteList.SelectedItem = Minute;
        Picker.IsOpen = true;
    }

    private void Picker_Opened(object sender, EventArgs e)
    {
        // 列表刚展开时容器还没生成，等一轮布局再滚，否则滚了个空。
        // 只做到「选中项可见」为止：列高 190、一行 28，「贴边可见」已经能看到相邻几个数，
        // 再追求绝对居中得跟虚拟化的布局时序较劲（试过三种写法都不稳），不值得。
        Dispatcher.InvokeAsync(
            () =>
            {
                HourList.ScrollIntoView(HourList.SelectedItem);
                MinuteList.ScrollIntoView(MinuteList.SelectedItem);
            },
            DispatcherPriority.Loaded);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (HourList.SelectedItem is int hour)
        {
            Hour = hour;
        }

        if (MinuteList.SelectedItem is int minute)
        {
            Minute = minute;
        }

        Picker.IsOpen = false;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Picker.IsOpen = false;
}
