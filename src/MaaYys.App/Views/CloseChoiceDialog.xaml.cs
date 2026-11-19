using System.Windows;
using MaaYys.App.Themes;
using MaaYys.App.Views.Dialogs;
using MaaYys.Engine.Localization;

namespace MaaYys.App.Views;

/// <summary>用户在「关闭」对话框里选了什么。</summary>
public enum CloseDecision
{
    /// <summary>收进托盘继续运行。</summary>
    Tray,

    /// <summary>直接退出程序。</summary>
    Exit,

    /// <summary>什么都不做（继续运行，窗口保持显示）。</summary>
    Cancel,
}

/// <summary>
/// 关闭确认（P6.4 第二批）：<c>Tray.CloseAction = ask</c> 时弹一次，
/// 勾了「记住我的选择」就把它写回配置，下次不再问。
/// <para>
/// 为什么不用 <c>MessageBox</c>：三选一（收进托盘 / 退出 / 取消）+ 一个「记住」勾选，
/// MessageBox 表达不了，而且系统对话框在暗色界面上会闪一块白。
/// </para>
/// </summary>
public partial class CloseChoiceDialog : Window, IModalDialog
{
    private CloseChoiceDialog(bool canTray)
    {
        InitializeComponent();
        WindowThemeHelper.Attach(this);

        if (canTray)
        {
            BodyText.Text = Strings.T("Code.CloseChoiceDialog.xaml.001", "任务队列可能还在运行。收进托盘可以继续跑，需要时双击托盘图标就能叫回来。");
        }
        else
        {
            // 托盘图标被关掉时没有「唤回」的入口，只能退出 —— 不能给一个点了就消失的按钮
            BodyText.Text = Strings.T("Code.CloseChoiceDialog.xaml.002", "托盘图标已在设置里关闭，收进托盘后将无法叫回窗口，因此只能直接退出。");
            TrayButton.IsEnabled = false;
            TrayButton.Content = Strings.T("Code.CloseChoiceDialog.xaml.003", "收进托盘（不可用）");
            ExitButton.Style = (Style)FindResource("DialogPrimaryButton");
            TrayButton.Style = (Style)FindResource("DialogButton");
            ExitButton.IsDefault = true;
            TrayButton.IsDefault = false;
        }

        TrayButton.Click += (_, _) => Finish(CloseDecision.Tray);
        ExitButton.Click += (_, _) => Finish(CloseDecision.Exit);
        CancelButton.Click += (_, _) => Finish(CloseDecision.Cancel);
    }

    /// <summary>用户的选择（取消/直接关掉窗口时按取消处理）。</summary>
    public CloseDecision Decision { get; private set; } = CloseDecision.Cancel;

    /// <summary>是否勾了「记住我的选择」。</summary>
    public bool Remember { get; private set; }

    /// <summary>走 <see cref="ModalHost"/>（Show 而非 ShowDialog）时用它回报结果。</summary>
    public bool? ModalResult { get; private set; }

    /// <summary>弹窗询问。<paramref name="canTray"/> 为 false 时禁用「收进托盘」。</summary>
    public static (CloseDecision Decision, bool Remember) Ask(Window owner, bool canTray)
    {
        var dialog = new CloseChoiceDialog(canTray);
        bool? accepted = ModalHost.Show(dialog, owner);

        return accepted == true
            ? (dialog.Decision, dialog.Remember)
            : (CloseDecision.Cancel, false);
    }

    private void Finish(CloseDecision decision)
    {
        Decision = decision;
        Remember = RememberBox.IsChecked == true;
        ModalResult = decision != CloseDecision.Cancel;
        Close();
    }
}
