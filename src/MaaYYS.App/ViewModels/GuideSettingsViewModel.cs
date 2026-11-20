using System.Windows.Input;
using MaaYYS.App.Services;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// 新手引导设置（P6.4 第四批）：显示引导的进度，并给一个「重新开始」的入口。
/// <para>
/// 这一页没有开关可勾 —— 引导只有两种状态（看过 / 没看过），
/// 需要再体验一次时点按钮即可，加一个「启用引导」的勾选框只会让人困惑：
/// 勾上之后它到底现在弹还是下次启动弹？
/// </para>
/// </summary>
public sealed class GuideSettingsViewModel : SettingsSectionViewModel
{
    public GuideSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        StartCommand = new RelayCommand(_ => Start(), _ => Persisted);
    }

    public ICommand StartCommand { get; }

    /// <summary>进度的一句话说明（把「为什么下次不弹了」讲清楚）。</summary>
    public string StatusText
    {
        get
        {
            GuideSettings guide = Settings.Guide;
            if (guide.Completed)
            {
                return Strings.T("Code.GuideSettingsViewModel.003", "已完成：走完过一遍，启动时不再自动弹出。");
            }

            if (guide.Skipped)
            {
                return Strings.T("Code.GuideSettingsViewModel.004", "上次跳过了：启动时不再自动弹出，随时可以重新开始。");
            }

            return guide.Started
                ? string.Format(Strings.T("Code.GuideSettingsViewModel.005", "进行中：停在第 {0} 步，下次启动从这里继续。"), guide.StepIndex + 1)
                : Strings.T("Code.GuideSettingsViewModel.006", "还没看过：下次启动会自动带你走一遍（五步，随时可跳过）。");
        }
    }

    /// <summary>按钮文字：没看过的与看完过的，动作预期不一样，分开写。</summary>
    public string StartButtonText => Settings.Guide is { Completed: false, Skipped: false }
        ? Strings.T("Code.GuideSettingsViewModel.007", "开始引导")
        : Strings.T("Code.GuideSettingsViewModel.008", "重新开始引导");

    private void Start()
    {
        Settings.Guide.Reset();
        SaveSettings();          // 先清掉「已完成 / 已跳过」，引导才会真的从头走
        GuideHost.RequestStart(0);
        Message = Strings.T("Code.GuideSettingsViewModel.001", "引导已开始");
        Log(Strings.T("Code.GuideSettingsViewModel.002", "重新开始新手引导"));
    }
}
