using System.Windows;
using System.Windows.Controls;
using MaaYys.App.ViewModels;

namespace MaaYys.App.Services;

/// <summary>
/// 把 <see cref="ScrollViewer"/> 绑定到一个持续追加内容的源（如 <see cref="TaskLogViewModel"/>），
/// 每当源发出 <see cref="TaskLogViewModel.BatchAppended"/> 就滚到底部，
/// 让「运行日志」始终显示最新的一条，无需手动拖滚动条。
/// <para>用法：<c>&lt;ScrollViewer services:AutoScrollToEnd.Source="{Binding TaskLog}"&gt;</c></para>
/// </summary>
public static class AutoScrollToEnd
{
    public static readonly DependencyProperty SourceProperty =
        DependencyProperty.RegisterAttached(
            "Source",
            typeof(TaskLogViewModel),
            typeof(AutoScrollToEnd),
            new PropertyMetadata(null, OnSourceChanged));

    public static TaskLogViewModel? GetSource(DependencyObject obj)
        => (TaskLogViewModel?)obj.GetValue(SourceProperty);

    public static void SetSource(DependencyObject obj, TaskLogViewModel? value)
        => obj.SetValue(SourceProperty, value);

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer)
        {
            return;
        }

        // Source 在本页只赋值一次，页面与源同生命周期，重绑场景无需处理卸载。
        if (e.NewValue is TaskLogViewModel source)
        {
            source.BatchAppended += (_, _) => viewer.Dispatcher.InvokeAsync(viewer.ScrollToEnd);
        }
    }
}
