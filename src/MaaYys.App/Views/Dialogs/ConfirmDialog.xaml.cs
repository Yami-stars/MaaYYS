using System.Windows;
using MaaYys.Engine.Localization;

namespace MaaYys.App.Views.Dialogs;

/// <summary>
/// 通用确认框（P6.17）：<see cref="MessageBox"/> 的替身，样式跟随主题。
/// </summary>
public partial class ConfirmDialog : Window, IModalDialog
{
    public ConfirmDialog(string title, string message)
    {
        InitializeComponent();

        // 标题栏是 DWM 画的，不跟着主题走的话暗色下就是「白标题栏 + 黑内容」（P6.17）
        Themes.WindowThemeHelper.Attach(this);

        // 标题栏不要图标（P6.18）：不写 Icon 会回落到 exe 图标，得显式给一张透明图
        Themes.WindowThemeHelper.HideTitleBarIcon(this);

        Title = title;
        MessageText.Text = message;
        YesButton.Content = Strings.T("ConfirmDialog.Yes");
        NoButton.Content = Strings.T("ConfirmDialog.No");
    }

    /// <summary>「确认删除」这种删除确认框。</summary>
    public static bool ConfirmDelete(Window? owner, int index, string displayName, string taskName)
    {
        var dialog = new ConfirmDialog(
            Strings.T("DeleteDialog.Title"),
            string.Format(Strings.T("DeleteDialog.Message"), index, displayName, taskName));

        return ModalHost.Show(dialog, owner) == true;
    }

    /// <summary>走 <see cref="ModalHost"/>（Show 而非 ShowDialog）时用它回报结果。</summary>
    public bool? ModalResult { get; private set; }

    private void Yes_Click(object sender, RoutedEventArgs e)
    {
        ModalResult = true;
        Close();
    }

    /// <summary>自绘标题栏的 ×：与「否」同义（ModalResult 留空 → 调用方按取消处理）。</summary>
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void No_Click(object sender, RoutedEventArgs e)
    {
        ModalResult = false;
        Close();
    }
}
