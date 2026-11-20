using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaaYYS.App.ViewModels;
using MaaYYS.App.Views.Dialogs;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.Views.Pages.Settings;

public partial class SwitchConfigurationView : UserControl
{
    public SwitchConfigurationView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 下拉项里的垃圾桶。走 Preview 并标记 Handled：否则点删除会先被
    /// <see cref="ComboBoxItem"/> 当成「选中这一项」，顺手把当前配置切走了。
    /// <para>
    /// 删之前弹一次「确认删除」（与任务列表同一套对话框）：一个配置组连带它的一整套任务
    /// 与选项，误点一下无法撤销。
    /// </para>
    /// </summary>
    private void DeleteButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        if (sender is not FrameworkElement { DataContext: string name }
            || DataContext is not SwitchConfigurationViewModel vm)
        {
            return;
        }

        var dialog = new ConfirmDialog(
            Strings.T("DeleteDialog.Title"),
            string.Format(Strings.T("SwitchConfigurationView.Delete.Confirm", "确定要删除配置 <{0}> 吗？此操作不可恢复。"), name));

        if (ModalHost.Show(dialog, Window.GetWindow(this)) == true)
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
