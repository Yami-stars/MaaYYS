using System.Windows;
using System.Windows.Controls;
using MaaYys.App.Services;
using MaaYys.App.ViewModels;
using MaaYys.App.Views.Dialogs;

namespace MaaYys.App.Views.Pages;

/// <summary>
/// 任务页：左栏任务链已抽成 <see cref="Controls.TaskQueueView"/>（P6.1，与主界面共用），
/// 所以这里不再有拖拽 / 添加任务 / 重命名的交互代码。
/// </summary>
public partial class TasksView : UserControl
{
    public TasksView()
    {
        InitializeComponent();

        // P6.4 第三批：常规 / 高级两个二级页签之间切换时也走同一套淡入
        SubTabList.SelectionChanged += (_, _) => UiMotion.Enter(RightBody, fromX: -8);

        DataContextChanged += (_, _) =>
        {
            AttachRenamePrompt();
            AttachConfirmDelete();
            AttachManageAccountsPrompt();
        };
    }

    /// <summary>
    /// 账号管理对话框：VM 不引用 Window，弹窗由视图层提供；传入配置里的 AccountSettings 引用
    /// 与保存回调，对话框就地改并落盘，返回 true 让 VM 重建账号行。
    /// </summary>
    private void AttachManageAccountsPrompt()
    {
        if (DataContext is not TasksViewModel vm || vm.StartGame.ManageAccountsPrompt is not null)
        {
            return;
        }

        vm.StartGame.ManageAccountsPrompt = (settings, onChanged) =>
        {
            var dialog = new ManageAccountsDialog(settings, onChanged);
            if (Window.GetWindow(this) is { } owner && !ReferenceEquals(owner, dialog))
            {
                dialog.Owner = owner;
            }

            return dialog.ShowDialog() == true;
        };
    }

    /// <summary>
    /// 需求6：把「弹重命名对话框」这件事注入 VM。
    /// <para>
    /// VM 不引用窗口类型（否则这个类就没法脱离 UI 单测），所以对话框由视图层提供；
    /// 用 Owner 绑定当前窗口，窗口才会居中并跟着主窗口一起最小化。
    /// </para>
    /// </summary>
    private void AttachRenamePrompt()
    {
        if (DataContext is not TasksViewModel vm || vm.RenamePrompt is not null)
        {
            return;
        }

        vm.RenamePrompt = currentName =>
        {
            var dialog = new RenameTaskDialog(currentName);
            if (Window.GetWindow(this) is { } owner && !ReferenceEquals(owner, dialog))
            {
                dialog.Owner = owner;
            }

            return dialog.ShowDialog() == true ? dialog.Result : null;
        };
    }

    /// <summary>
    /// 删除确认（P6.17）：删任务前弹 MAA 那套「确认删除」，删掉的是一条带参数的队列项，
    /// 误点无法撤销 —— 所以要挡一下。同样由视图层提供，Owner 绑当前窗口。
    /// </summary>
    private void AttachConfirmDelete()
    {
        if (DataContext is not TasksViewModel vm || vm.ConfirmDelete is not null)
        {
            return;
        }

        vm.ConfirmDelete = item => ConfirmDialog.ConfirmDelete(
            Window.GetWindow(this), item.Index + 1, item.DisplayName, item.Name);
    }

    /// <summary>
    /// 「完成后」右侧的齿轮（P6.19）：把取值下拉展开。
    /// <para>
    /// 这一格在参考图里是一行居中文字（没有下拉箭头），鼠标要正好落在几个字上才好点；
    /// 齿轮给了同一行的第二个入口，位置固定在右边 —— 和任务行「齿轮打开该任务设置」
    /// 的用法对齐，用户不用重新学。
    /// </para>
    /// </summary>
    private void AfterCompletionGear_Click(object sender, RoutedEventArgs e)
    {
        AfterCompletionBox.IsDropDownOpen = !AfterCompletionBox.IsDropDownOpen;
        AfterCompletionBox.Focus();
    }

    /// <summary>
    /// 日志行点击（P6.30）：「游戏资源已更新。」这类完成提示是链接，点了跳「设置 → 更新」；
    /// 其余行是纯文本，不响应。判定放在视图层，VM 只暴露「可点」与「点了去哪」。
    /// </summary>
    private void OnTaskLogRowClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TaskLogRow { IsNotice: true } }
            && DataContext is TasksViewModel vm)
        {
            vm.OpenUpdatePage?.Invoke();
        }
    }
}
