using System.Windows.Controls;
using MaaYys.App.Services;

namespace MaaYys.App.Views.Pages;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();

        // P6.4 第三批：切分类时右侧内容淡入（与顶部页签同一套过渡）
        NavList.SelectionChanged += (_, _) => UiMotion.Enter(BodyHost, fromY: 6);
    }
}
