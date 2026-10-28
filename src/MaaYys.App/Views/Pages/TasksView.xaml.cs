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
}
