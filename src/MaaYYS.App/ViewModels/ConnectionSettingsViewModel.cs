using System.Windows.Input;
using MaaYYS.App.Services;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// 连接设置（P6.2）：Win32 控制器的截图 / 输入方式与预览帧率。
/// <para>
/// 定位是**全局默认值**：新建实例按它初始化；已有实例仍以「多实例」页的单独配置为准
/// （多开不同游戏时各不相同）。
/// </para>
/// <para>
/// 预览帧率例外：界面选档后立即把帧率同步到所有 Win32 实例（不再单独提供「应用到全部实例」按钮），
/// 截图/输入方式不跟着改，避免误覆盖多开实例各自的输入配置。
/// </para>
/// <para>
/// 静音没有做：MaaFramework 的 Win32 控制器没有音量相关接口，
/// 硬塞一个「静音」开关只会是假的开关 —— 需要静音的场合请用系统音量控制。
/// </para>
/// </summary>
public sealed class ConnectionSettingsViewModel : SettingsSectionViewModel
{
    /// <summary>预览帧率可选档位（30/60/120）。</summary>
    public IReadOnlyList<int> FpsOptions { get; } = [30, 60, 120];

    public ConnectionSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
    }

    /// <summary>可选截图方式（与 interface.json controller 一致）。</summary>
    public IReadOnlyList<string> ScreencapMethods => InstanceDefinition.Win32ScreencapMethods;

    /// <summary>可选输入方式。</summary>
    public IReadOnlyList<string> InputMethods => InstanceDefinition.Win32InputMethods;

    public string ScreencapMethod
    {
        get => Settings.Connection.ScreencapMethod;
        set
        {
            if (string.Equals(value, Settings.Connection.ScreencapMethod, StringComparison.Ordinal))
            {
                return;
            }

            Settings.Connection.ScreencapMethod = value;
            SaveSettings();
            Log(string.Format(Strings.T("Code.ConnectionSettingsViewModel.001", "截图方式改为 {0}（下次连接生效）"), value));
        }
    }

    public string InputMethod
    {
        get => Settings.Connection.InputMethod;
        set
        {
            if (string.Equals(value, Settings.Connection.InputMethod, StringComparison.Ordinal))
            {
                return;
            }

            Settings.Connection.InputMethod = value;
            SaveSettings();
            Log(string.Format(Strings.T("Code.ConnectionSettingsViewModel.002", "鼠标方式改为 {0}（下次连接生效）"), value));
        }
    }

    public string KeyboardMethod
    {
        get => Settings.Connection.KeyboardMethod;
        set
        {
            if (string.Equals(value, Settings.Connection.KeyboardMethod, StringComparison.Ordinal))
            {
                return;
            }

            Settings.Connection.KeyboardMethod = value;
            SaveSettings();
            Log(string.Format(Strings.T("Code.ConnectionSettingsViewModel.003", "键盘方式改为 {0}（下次连接生效）"), value));
        }
    }

    public string Win32TitleRegex
    {
        get => Settings.Connection.Win32TitleRegex;
        set
        {
            if (string.Equals(value, Settings.Connection.Win32TitleRegex, StringComparison.Ordinal))
            {
                return;
            }

            Settings.Connection.Win32TitleRegex = value ?? string.Empty;
            SaveSettings();
        }
    }

    /// <summary>预览帧率（下拉 30/60/120）。选择后立即同步到所有 Win32 实例。</summary>
    public int PreviewFps
    {
        get => Settings.Connection.PreviewFps;
        set
        {
            if (value == Settings.Connection.PreviewFps)
            {
                return;
            }

            Settings.Connection.PreviewFps = value;
            SaveSettings();
            ApplyFpsToAllInstances();
        }
    }

    /// <summary>把帧率同步到所有桌面端实例并落盘（帧率不搞多开差异化）。</summary>
    private void ApplyFpsToAllInstances()
    {
        if (Workspace is null)
        {
            return;
        }

        int touched = 0;
        foreach (InstanceViewModel instance in Workspace.Instances)
        {
            if (instance.Definition.DeviceKind != InstanceDeviceKind.Win32)
            {
                continue;
            }

            instance.Definition.PreviewFps = Settings.Connection.PreviewFps;
            instance.NotifyDefinitionChanged();
            touched++;
        }

        if (touched > 0)
        {
            Workspace.Store.Save();
        }

        Message = string.Format(
            Strings.T("Code.ConnectionSettingsViewModel.008", "预览帧率 {0} 已同步到 {1} 个桌面端实例"),
            Settings.Connection.PreviewFps, touched);
        Log(Message);
    }
}
