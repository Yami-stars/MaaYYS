using System.Windows.Controls;
using MaaYys.App.Services;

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
    }
}
