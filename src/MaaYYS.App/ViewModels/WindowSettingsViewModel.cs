using System.Windows.Input;
using MaaYYS.App.Localization;
using MaaYYS.App.Services;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// 窗口与托盘设置（P6.4 第二批）：托盘图标、点 × 的去向、最小化行为、窗口位置记忆。
/// <para>
/// 这一页回答的问题很集中：「我按了 × / 最小化之后，程序去哪了，怎么找回来」。
/// 因此所有选项都围绕托盘这一件事，打开托盘图标是其它两项生效的前提。
/// </para>
/// <para>
/// 窗口尺寸位置不给输入框，只显示「记成了什么」+ 一个重置按钮 —— 这个值由程序自己写，
/// 用户没有手填的需求（手填一次就写错了）。
/// </para>
/// </summary>
public sealed class WindowSettingsViewModel : SettingsSectionViewModel
{
    /// <summary>
    /// 下拉选项（顺序必须与 <see cref="TraySettings.CloseActions"/> 一致）。
    /// <para>D3：稳定集合，切语言只刷文字（见 <see cref="LocalizedOptions"/>）。</para>
    /// </summary>
    public LocalizedOptions CloseActions { get; } = LocalizedOptions.Keys(
        ("Code.WindowSettingsViewModel.008", "每次询问"),
        ("Code.WindowSettingsViewModel.009", "收进托盘继续运行"),
        ("Code.WindowSettingsViewModel.010", "直接退出"));

    /// <summary>D3：语言切换时刷新下拉条目文字，不重建集合。</summary>
    protected override void OnLanguageChanged()
    {
        CloseActions.Refresh();
        base.OnLanguageChanged();
    }

    public WindowSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        ResetWindowCommand = new RelayCommand(_ => ResetWindow(), _ => Persisted);
    }

    public ICommand ResetWindowCommand { get; }

    /// <summary>是否显示托盘图标。</summary>
    public bool ShowTrayIcon
    {
        get => Settings.Tray.ShowIcon;
        set
        {
            if (value == Settings.Tray.ShowIcon)
            {
                return;
            }

            Settings.Tray.ShowIcon = value;
            SaveSettings();   // Sanitize 会把「关闭进托盘」降级成询问、关掉相关的两个勾选
            OnPropertyChanged(nameof(CloseActionIndex));
            OnPropertyChanged(nameof(TrayHint));
            Log(value ? Strings.T("Code.WindowSettingsViewModel.001", "已显示托盘图标") : Strings.T("Code.WindowSettingsViewModel.002", "已隐藏托盘图标（关闭与最小化改为直接退出）"));
        }
    }

    /// <summary>点主窗口 × 时的行为（0 询问 / 1 收托盘 / 2 退出）。</summary>
    public int CloseActionIndex
    {
        get
        {
            int index = Array.IndexOf(TraySettings.CloseActions, Settings.Tray.CloseAction);
            return index < 0 ? 0 : index;
        }

        set
        {
            if (value < 0 || value >= TraySettings.CloseActions.Length || value == CloseActionIndex)
            {
                return;
            }

            Settings.Tray.CloseAction = TraySettings.CloseActions[value];
            SaveSettings();
            OnPropertyChanged(nameof(CloseActionIndex));
            OnPropertyChanged(nameof(TrayHint));
            Log(string.Format(Strings.T("Code.WindowSettingsViewModel.003", "关闭主窗口时：{0}"), CloseActions[value].Text));
        }
    }

    /// <summary>最小化时是否也收进托盘。</summary>
    public bool MinimizeToTray
    {
        get => Settings.Tray.MinimizeToTray;
        set
        {
            if (value == Settings.Tray.MinimizeToTray)
            {
                return;
            }

            Settings.Tray.MinimizeToTray = value;
            SaveSettings();
            Log(value ? Strings.T("Code.WindowSettingsViewModel.004", "最小化时收进托盘") : Strings.T("Code.WindowSettingsViewModel.005", "最小化时留在任务栏"));
        }
    }

    /// <summary>收进托盘时是否弹气泡提示（只弹第一次，避免每次关窗都打扰）。</summary>
    public bool ShowBalloon
    {
        get => Settings.Tray.ShowBalloon;
        set
        {
            if (value == Settings.Tray.ShowBalloon)
            {
                return;
            }

            Settings.Tray.ShowBalloon = value;
            SaveSettings();
        }
    }

    /// <summary>当前生效状态的一句话说明。</summary>
    public string TrayHint
    {
        get
        {
            if (!Settings.Tray.ShowIcon)
            {
                return Strings.T("Code.WindowSettingsViewModel.011", "托盘图标已关闭：点 × 会直接退出，最小化只到任务栏。想让它挂后台跑请先打开上面的开关。");
            }

            return Settings.Tray.CloseAction switch
            {
                "tray" => Strings.T("Code.WindowSettingsViewModel.012", "点 × 时收进托盘继续运行；退出请用托盘菜单的「退出 MaaYYS」。"),
                "exit" => Strings.T("Code.WindowSettingsViewModel.013", "点 × 时直接退出（任务队列会一起停）。"),
                _ => Strings.T("Code.WindowSettingsViewModel.014", "点 × 时询问一次，可勾「记住我的选择」不再问。"),
            };
        }
    }

    /// <summary>窗口位置记忆的现状（物理像素，与实际摆放坐标一致）。</summary>
    public string WindowSummary
    {
        get
        {
            WindowSettings window = Settings.Window;
            if (!window.HasPosition)
            {
                return Strings.T("Code.WindowSettingsViewModel.015", "还没记录：下次启动按默认尺寸居中打开（退出或收进托盘时才记录）。");
            }

            string size = $"{Math.Round(window.Width)}×{Math.Round(window.Height)}";
            string position = window.Maximized
                ? Strings.T("Code.WindowSettingsViewModel.016", "最大化打开")
                : string.Format(Strings.T("Code.WindowSettingsViewModel.017", "左上角 ({0}, {1})"), Math.Round(window.Left!.Value), Math.Round(window.Top!.Value));
            return string.Format(Strings.T("Code.WindowSettingsViewModel.018", "已记录：{0} · {1}（物理像素，与显示器实际坐标一致）。"), size, position);
        }
    }

    private void ResetWindow()
    {
        Settings.Window.Reset();
        SaveSettings();
        Message = Strings.T("Code.WindowSettingsViewModel.006", "已清除窗口位置记忆，下次启动回到默认尺寸并居中");
        Log(Strings.T("Code.WindowSettingsViewModel.007", "清除窗口位置记忆"));
    }
}
