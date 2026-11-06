using System.Diagnostics;
using System.Reflection;
using System.Windows.Input;
using MaaYys.App.Services;
using MaaYys.Engine.Config;
using MaaYys.Engine.Update;
using MaaYys.Engine.Localization;

namespace MaaYys.App.ViewModels;

/// <summary>
/// 更新设置（P6.3 子系统）：更新开关 + 目标仓库 + 自动下载/安装 + 立即检查/更新。
/// 实时展示「当前版本 / 最新版本 / 状态」，把检查结果与一键更新都收在这一个页里。
/// </summary>
public sealed class UpdateSettingsViewModel : SettingsSectionViewModel
{
    private readonly UpdaterService? _updater;
    private UpdateCheckResult? _lastResult;

    private string _latestVersion = "—";
    private string _statusText = Strings.T("Code.UpdateSettingsViewModel.001", "尚未检查");
    private bool _updateAvailable;
    private bool _canUpdate;
    private string _htmlUrl = string.Empty;
    private string _lastChecked = "—";

    public UpdateSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        _updater = workspace?.Updater;
        CheckNowCommand = new RelayCommand(_ => _ = CheckNowAsync());
        UpdateNowCommand = new RelayCommand(_ => _ = UpdateNowAsync());
        OpenReleaseCommand = new RelayCommand(_ => OpenRelease());
    }

    // ---- 绑定到 settings.update 段（改完 SaveSettings 即落盘 + 广播） ----

    public bool Enabled
    {
        get => Settings.Update.Enabled;
        set { Settings.Update.Enabled = value; SaveSettings(); }
    }

    public string Repository
    {
        get => Settings.Update.Repository;
        set { Settings.Update.Repository = value; SaveSettings(); }
    }

    public bool AutoDownload
    {
        get => Settings.Update.AutoDownload;
        set { Settings.Update.AutoDownload = value; SaveSettings(); }
    }

    public bool AutoInstall
    {
        get => Settings.Update.AutoInstall;
        set { Settings.Update.AutoInstall = value; SaveSettings(); }
    }

    public bool IncludePrerelease
    {
        get => Settings.Update.IncludePrerelease;
        set { Settings.Update.IncludePrerelease = value; SaveSettings(); }
    }

    public string AssetPattern
    {
        get => Settings.Update.AssetPattern;
        set { Settings.Update.AssetPattern = value; SaveSettings(); }
    }

    // ---- 展示 ----

    public string CurrentVersion
    {
        get
        {
            if (_updater is not null)
            {
                return _updater.CurrentVersion.ToString();
            }

            Version? v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? Strings.T("Code.UpdateSettingsViewModel.007", "未知") : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public string LatestVersion
    {
        get => _latestVersion;
        private set => SetProperty(ref _latestVersion, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool UpdateAvailable
    {
        get => _updateAvailable;
        private set => SetProperty(ref _updateAvailable, value);
    }

    public bool CanUpdate
    {
        get => _canUpdate;
        private set => SetProperty(ref _canUpdate, value);
    }

    public string HtmlUrl
    {
        get => _htmlUrl;
        private set => SetProperty(ref _htmlUrl, value);
    }

    public string LastChecked
    {
        get => _lastChecked;
        private set => SetProperty(ref _lastChecked, value);
    }

    public bool HasReleaseUrl => !string.IsNullOrWhiteSpace(HtmlUrl);

    // ---- 命令 ----

    public ICommand CheckNowCommand { get; }

    public ICommand UpdateNowCommand { get; }

    public ICommand OpenReleaseCommand { get; }

    private async Task CheckNowAsync()
    {
        if (_updater is null)
        {
            StatusText = Strings.T("Code.UpdateSettingsViewModel.002", "工作区未加载，无法检查");
            return;
        }

        StatusText = Strings.T("Code.UpdateSettingsViewModel.003", "正在检查更新…");
        UpdateCheckResult result = await _updater.CheckForUpdatesAsync(background: false);
        _lastResult = result;
        LatestVersion = result.Latest?.ToString() ?? "—";
        StatusText = result.StatusText;
        UpdateAvailable = result.Available;
        CanUpdate = result.Available && result.CanDownload;
        HtmlUrl = result.HtmlUrl ?? string.Empty;
        LastChecked = DateTime.Now.ToString("HH:mm:ss");
        OnPropertyChanged(nameof(HasReleaseUrl));
        if (!string.IsNullOrEmpty(result.Error))
        {
            Message = result.Error!;
        }
    }

    private async Task UpdateNowAsync()
    {
        if (_updater is null || _lastResult is null || !CanUpdate)
        {
            return;
        }

        StatusText = Strings.T("Code.UpdateSettingsViewModel.004", "正在下载更新包…");
        try
        {
            await _updater.InstallAsync(_lastResult);
            // InstallAsync 会在拉起更新脚本后退出本进程，正常情况下这里不会返回
        }
        catch (Exception ex)
        {
            StatusText = string.Format(Strings.T("Code.UpdateSettingsViewModel.005", "更新失败：{0}"), ex.Message);
            Message = StatusText;
        }
    }

    private void OpenRelease()
    {
        if (string.IsNullOrWhiteSpace(HtmlUrl))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(HtmlUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Message = string.Format(Strings.T("Code.UpdateSettingsViewModel.006", "无法打开链接：{0}"), ex.Message);
        }
    }
}
