using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MaaYys.App.Services;
using MaaYys.Engine.Config;

namespace MaaYys.App.ViewModels;

/// <summary>
/// 远程控制设置（P6.3）：开关 / 端口 / 局域网 + 令牌 + API 示例 + 实时运行状态。
/// <para>
/// 界面刻意把「默认关闭」「只监听本机」「令牌不可手输」三件事摆在明面上——
/// 这三条是这个模块的安全底线，藏进折叠面板反而会让用户以为自己开了个只读的状态页。
/// </para>
/// </summary>
public sealed class RemoteSettingsViewModel : SettingsSectionViewModel, IDisposable
{
    private readonly RemoteControlService? _remote;
    private readonly DispatcherTimer? _timer;

    private string _statusText = "已停止";
    private string _endpointText = "—";
    private string _counterText = "0 次请求 / 0 次拒绝";

    public RemoteSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        _remote = workspace?.Remote;

        CopyTokenCommand = new RelayCommand(_ => CopyToken(), _ => Token.Length > 0);
        ResetTokenCommand = new RelayCommand(_ => ResetToken(), _ => Persisted);
        OpenSwaggerHintCommand = new RelayCommand(_ => CopyApiExample());

        if (_remote is not null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) => RefreshStatus();
            _timer.Start();
        }

        RefreshStatus();
    }

    // ---- 绑定到 settings.remote 段 ----

    /// <summary>是否启用远程控制（默认关闭）。</summary>
    public bool Enabled
    {
        get => Settings.Remote.Enabled;
        set
        {
            if (value == Settings.Remote.Enabled)
            {
                return;
            }

            Settings.Remote.Enabled = value;
            SaveSettings();
            Message = value ? "远程控制已开启，端口已开始监听" : "远程控制已关闭，端口不再监听";
            RefreshStatus();
        }
    }

    /// <summary>监听端口（失焦才提交，避免打字中途被夹取回退导致光标乱跳）。</summary>
    public int Port
    {
        get => Settings.Remote.Port;
        set
        {
            if (value == Settings.Remote.Port)
            {
                return;
            }

            Settings.Remote.Port = value;
            SaveSettings();
            Message = $"端口已改为 {Settings.Remote.Port}";
            RefreshStatus();
        }
    }

    /// <summary>是否允许局域网访问（默认关闭，开启时界面红字警告）。</summary>
    public bool AllowLan
    {
        get => Settings.Remote.AllowLan;
        set
        {
            if (value == Settings.Remote.AllowLan)
            {
                return;
            }

            Settings.Remote.AllowLan = value;
            SaveSettings();
            OnPropertyChanged(nameof(LanWarning));
            OnPropertyChanged(nameof(HasLanWarning));
            RefreshStatus();
        }
    }

    /// <summary>令牌（只读展示；不可手输，杜绝弱口令）。</summary>
    public string Token => Settings.Remote.Token;

    public bool HasLanWarning => AllowLan;

    public string LanWarning =>
        "已允许局域网访问：同一网络下的其他设备也能访问此端口。请确保令牌不外泄；如无必要请关闭。";

    /// <summary>接口基地址（跟随端口变化）。</summary>
    public string BaseUrl => $"http://127.0.0.1:{Settings.Remote.Port}";

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string EndpointText
    {
        get => _endpointText;
        private set => SetProperty(ref _endpointText, value);
    }

    public string CounterText
    {
        get => _counterText;
        private set => SetProperty(ref _counterText, value);
    }

    /// <summary>可以直接粘到终端里跑的示例（令牌用占位符，避免截图/录屏泄漏真实令牌）。</summary>
    public string ApiExample => string.Join(
        Environment.NewLine,
        $"# 查询状态",
        $"curl -H \"Authorization: Bearer <你的令牌>\" {BaseUrl}/api/status",
        string.Empty,
        $"# 投递任务（按配置组）",
        $"curl -X POST -H \"Authorization: Bearer <你的令牌>\" -H \"Content-Type: application/json\" -d '{{\"configuration\":\"默认配置\"}}' {BaseUrl}/api/run",
        string.Empty,
        $"# 停止当前队列",
        $"curl -X POST -H \"Authorization: Bearer <你的令牌>\" -H \"Content-Type: application/json\" -d '{{}}' {BaseUrl}/api/stop");

    // ---- 命令 ----

    public ICommand CopyTokenCommand { get; }

    public ICommand ResetTokenCommand { get; }

    public ICommand OpenSwaggerHintCommand { get; }

    private void RefreshStatus()
    {
        OnPropertyChanged(nameof(Token));
        OnPropertyChanged(nameof(BaseUrl));
        OnPropertyChanged(nameof(ApiExample));

        if (_remote is null)
        {
            StatusText = "工作区未加载";
            EndpointText = "—";
            return;
        }

        if (!Enabled)
        {
            StatusText = "已关闭";
            EndpointText = "—";
        }
        else if (_remote.Running)
        {
            StatusText = _remote.LanActive ? "运行中（局域网可达）" : "运行中（仅本机）";
            EndpointText = _remote.Endpoint ?? "—";
        }
        else
        {
            StatusText = $"启动失败：{_remote.LastError ?? "原因未知"}";
            EndpointText = "—";
        }

        CounterText = $"{_remote.HandledCount} 次请求 / {_remote.RejectedCount} 次鉴权拒绝";
    }

    private void CopyToken()
    {
        try
        {
            Clipboard.SetText(Token);
            Message = "令牌已复制到剪贴板";
        }
        catch (Exception ex)
        {
            Message = $"复制失败：{ex.Message}";
        }
    }

    private void CopyApiExample()
    {
        try
        {
            Clipboard.SetText(ApiExample);
            Message = "示例命令已复制（记得把 <你的令牌> 换掉）";
        }
        catch (Exception ex)
        {
            Message = $"复制失败：{ex.Message}";
        }
    }

    private void ResetToken()
    {
        if (_remote is not null)
        {
            _remote.ResetToken();
        }
        else
        {
            Settings.Remote.Token = RemoteSettings.NewToken();
            SaveSettings();
        }

        OnPropertyChanged(nameof(Token));
        Message = "令牌已重置：旧令牌立即失效，请更新调用方";
        Log("访问令牌已重置");
    }

    public void Dispose() => _timer?.Stop();
}
