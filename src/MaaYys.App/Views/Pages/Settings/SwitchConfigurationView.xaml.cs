using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaaYys.App.ViewModels;

namespace MaaYys.App.Views.Pages.Settings;

public partial class SwitchConfigurationView : UserControl
{
    public SwitchConfigurationView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 下拉项里的垃圾桶。走 Preview 并标记 Handled：否则点删除会先被
    /// <see cref="ComboBoxItem"/> 当成「选中这一项」，顺手把当前配置切走了。
    /// </summary>
    private void DeleteButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        if (sender is FrameworkElement { DataContext: string name } && DataContext is SwitchConfigurationViewModel vm)
        {
            vm.DeleteConfiguration(name);
        }
    }

    /// <summary>输入框里回车等同点「添加」。</summary>
    private void NewName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SwitchConfigurationViewModel vm)
        {
            e.Handled = true;
            vm.AddConfiguration();
        }
    }
}
