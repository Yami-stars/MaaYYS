using System.Windows.Controls;
using MaaYys.App.Services;

namespace MaaYys.App.Views.Pages;

/// <summary>小工具页（P6.2）：承载定时任务与运行日志两个二级页。</summary>
public partial class ToolsView : UserControl
{
    public ToolsView()
    {
        InitializeComponent();

        // P6.4 第三批：与设置页同一套分类切换过渡
        NavList.SelectionChanged += (_, _) => UiMotion.Enter(BodyHost, fromY: 6);
    }
}
