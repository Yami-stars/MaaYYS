using System.Windows;
using System.Windows.Input;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.Views.Dialogs;

/// <summary>
/// 重命名任务对话框（需求6）。
/// <para>
/// 只负责「拿一个新名字」：预填当前名字并全选，回车确定、Esc 取消，
/// 空名字直接忽略（不弹错误框 —— 用户按了确定但没写，把窗口留在原地最省事）。
/// 落盘、写日志由 <c>TasksViewModel.RequestRename</c> 负责。
/// </para>
/// </summary>
public partial class RenameTaskDialog : Window, IModalDialog
{
    public RenameTaskDialog(string currentName)
    {
        InitializeComponent();

        // 与确认框一样让系统标题栏跟随主题（暗色下否则是一条白边）
        Themes.WindowThemeHelper.Attach(this);

        // 标题栏不要图标（P6.18，同确认框：不给透明图的话会回落到 exe 图标）
        Themes.WindowThemeHelper.HideTitleBarIcon(this);

        Title = string.Format(Strings.T("RenameDialog.Title"), currentName);
        NameBox.Text = currentName;

        // 打开即聚焦并全选：用户要做的第一件事就是「把旧名字改掉」
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    /// <summary>用户确认后的新名字；点取消/关窗时为 null。</summary>
    public string? Result { get; private set; }

    /// <summary>走 <see cref="ModalHost"/>（Show 而非 ShowDialog）时用它回报结果。</summary>
    public bool? ModalResult { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e) => Commit();

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Commit();
            e.Handled = true;
        }
    }

    private void Commit()
    {
        string name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            NameBox.Focus();
            return;
        }

        Result = name;
        ModalResult = true;
        Close();
    }
}
