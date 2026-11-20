using System.Reflection;
using MaaYYS.App.ViewModels;
using MaaYYS.Engine;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Execution;
using MaaYYS.Engine.Logging;
using MaaYYS.Engine.Remote;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.Services;

/// <summary>
/// 远程控制桥接（P6.3）：把引擎的 HTTP 服务接到工作区上。
/// <para>
/// 引擎只认 <see cref="IRemoteControlApi"/> 这三个动作，本类负责把「查状态 / 投递 / 停止」
/// 翻译成对 <see cref="QueueRunService"/> 与 <see cref="InstanceWorkspace"/> 的调用。
/// 协议与安全（令牌、Host 校验、限流）全在引擎层，这里不碰，避免两处各写一套鉴权。
/// </para>
/// <para>
/// 设置改动**即时生效**：端口 / 开关 / 局域网变化会重启监听；令牌变化不需要重启——
/// 服务端每次请求都从同一实例读 <c>Token</c>，旧令牌当场失效。
/// </para>
/// </summary>
public sealed class RemoteControlService : IRemoteControlApi, IDisposable
{
    private readonly InstanceWorkspace _workspace;
    private readonly RemoteControlServer _server;
    private readonly object _gate = new();

    private bool _appliedEnabled;
    private int _appliedPort;
    private bool _appliedLan;
    private bool _applying;
    private bool _disposed;

    private int _succeeded;
    private int _failed;
    private int _total;

    public RemoteControlService(InstanceWorkspace workspace)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _server = new RemoteControlServer(
            () => _workspace.Configurations.Settings.Remote,
            this,
            (level, message) => _workspace.Log.Write(level, "Remote", message, "remote"));

        // 首次运行没有令牌：生成一个并落盘（用户不需要手输，也就不会出现弱口令）
        _applying = true;
        try
        {
            if (_workspace.Configurations.Settings.Remote.EnsureToken())
            {
                _workspace.Configurations.UpdateSettings(_workspace.Configurations.Settings);
            }
        }
        finally
        {
            _applying = false;
        }

        _workspace.Runner.ItemStatusChanged += OnItemStatusChanged;
        _workspace.SettingsChanged += OnSettingsChanged;

        ApplyFromSettings(force: true);
    }

    /// <summary>是否正在监听。</summary>
    public bool Running => _server.Running;

    /// <summary>实际监听地址（未运行为 null）。</summary>
    public string? Endpoint => _server.Endpoint;

    /// <summary>是否真的在局域网地址上监听（开了开关但绑定失败时为 false）。</summary>
    public bool LanActive => _server.LanActive;

    /// <summary>最近一次错误。</summary>
    public string? LastError => _server.LastError;

    /// <summary>累计拒绝的鉴权次数（设置页展示，让用户能看到「有人在试」）。</summary>
    public int RejectedCount => _server.RejectedCount;

    /// <summary>累计处理请求数。</summary>
    public int HandledCount => _server.HandledCount;

    // ---------------------------------------------------------------- 设置联动

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_applying || _disposed)
        {
            return;
        }

        ApplyFromSettings(force: false);
    }

    /// <summary>按设置决定是否（重新）启动监听。端口 / 开关 / 局域网没变就什么都不做。</summary>
    public void ApplyFromSettings(bool force = false)
    {
        if (_disposed)
        {
            return;
        }

        RemoteSettings settings = _workspace.Configurations.Settings.Remote;
        bool changed = force
            || settings.Enabled != _appliedEnabled
            || settings.Port != _appliedPort
            || settings.AllowLan != _appliedLan;

        if (!changed)
        {
            return;
        }

        _appliedEnabled = settings.Enabled;
        _appliedPort = settings.Port;
        _appliedLan = settings.AllowLan;

        _applying = true;
        try
        {
            if (!settings.Enabled)
            {
                _server.Stop();
                _workspace.Log.Write(LogLevel.Info, "Remote", Strings.T("Code.RemoteControlService.001", "远程控制已关闭（端口已停止监听）"), "remote");
                return;
            }

            if (!_server.Restart())
            {
                _workspace.Log.Write(
                    LogLevel.Warn,
                    "Remote",
                    string.Format(Strings.T("Code.RemoteControlService.014", "远程控制未能启动：{0}"), _server.LastError ?? Strings.T("Code.RemoteControlService.015", "原因未知")), "remote");
            }
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>重置令牌：旧令牌立即失效，并返回新令牌（展示用）。</summary>
    public string ResetToken()
    {
        RemoteSettings settings = _workspace.Configurations.Settings.Remote;
        settings.Token = RemoteSettings.NewToken();
        _workspace.Configurations.UpdateSettings(_workspace.Configurations.Settings);
        _workspace.NotifySettingsChanged();

        _workspace.Log.Write(LogLevel.Info, "Remote", Strings.T("Code.RemoteControlService.002", "访问令牌已重置（旧令牌立即失效）"), "remote");
        return settings.Token;
    }

    // ---------------------------------------------------------------- IRemoteControlApi

    public RemoteSnapshot Snapshot()
    {
        InstanceViewModel? current = _workspace.Current;
        ExecutionState state = _workspace.Runner.State;
        ExecutionItem? item = _workspace.Runner.CurrentItem;

        lock (_gate)
        {
            return new RemoteSnapshot(
                Instance: current?.DisplayName ?? Strings.T("Code.RemoteControlService.003", "无实例"),
                InstanceState: current?.State.ToString() ?? "None",
                Fps: current?.ActualFps ?? 0,
                ExecutionState: state.ToString(),
                CurrentTask: item?.DisplayName,
                Succeeded: _succeeded,
                Failed: _failed,
                Total: _total,
                TimerRunning: _workspace.Timers.Running,
                Version: AppVersion(),
                ServerTime: DateTimeOffset.Now);
        }
    }

    public RemoteRunResult Run(RemoteRunRequest request)
    {
        InstanceViewModel? current = _workspace.Current;
        if (current?.Engine is null || !current.Engine.Ready)
        {
            return new RemoteRunResult(RemoteRunOutcome.NotConnected, Strings.T("Code.RemoteControlService.004", "当前实例未连接或引擎未就绪"));
        }

        if (_workspace.Runner.IsBusy)
        {
            return new RemoteRunResult(RemoteRunOutcome.Busy, Strings.T("Code.RemoteControlService.005", "已有队列在运行，请先停止"));
        }

        TaskConfiguration? group = ResolveGroup(request, out string? error);
        if (group is null)
        {
            return new RemoteRunResult(RemoteRunOutcome.NotFound, error ?? Strings.T("Code.RemoteControlService.006", "找不到配置组"));
        }

        if (group.Tasks.Count == 0)
        {
            return new RemoteRunResult(RemoteRunOutcome.Invalid, Strings.T("Code.RemoteControlService.007", "目标队列为空"));
        }

        int startIndex = Math.Clamp(request.StartIndex, 0, Math.Max(0, group.Tasks.Count - 1));

        lock (_gate)
        {
            _succeeded = 0;
            _failed = 0;
            _total = group.Tasks.Count(t => t.Enabled);
        }

        _workspace.Log.Write(
            LogLevel.Info,
            "Remote",
            string.Format(Strings.T("Code.RemoteControlService.008", "远程投递：配置组「{0}」（{1} 项，起点 {2}）"), group.Name, group.Tasks.Count, startIndex + 1),
            "remote");

        // 后台跑：HTTP 请求要立刻返回 202，否则客户端会一直挂着等整轮跑完
        _ = Task.Run(async () =>
        {
            try
            {
                await _workspace.Runner.RunAsync(group, startIndex).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _workspace.Log.Write(LogLevel.Error, "Remote", string.Format(Strings.T("Code.RemoteControlService.009", "远程投递执行失败：{0}"), ex.Message), "remote");
            }
        });

        return new RemoteRunResult(RemoteRunOutcome.Accepted, string.Format(Strings.T("Code.RemoteControlService.010", "已投递配置组「{0}」"), group.Name));
    }

    public bool Stop(string? reason)
    {
        bool stopped = _workspace.Runner.Stop();
        if (stopped)
        {
            _workspace.Log.Write(LogLevel.Info, "Remote", string.Format(Strings.T("Code.RemoteControlService.016", "远程请求停止队列（来源：{0}）"), reason ?? "unknown"), "remote");
        }

        return stopped;
    }

    // ---------------------------------------------------------------- 内部

    /// <summary>
    /// 解析要跑的东西：
    /// 1) 给了 <c>tasks</c> → 按任务名临时组一个队列（不落盘，不动用户的配置）；
    /// 2) 给了 <c>configuration</c> → 按名字找配置组；
    /// 3) 都没给 → 当前配置组。
    /// <para>
    /// 名字只用于匹配已有的任务/配置名，不接受任何路径或命令行——远程端没有「执行任意东西」的能力。
    /// </para>
    /// </summary>
    private TaskConfiguration? ResolveGroup(RemoteRunRequest request, out string? error)
    {
        error = null;

        if (request.Tasks is { Count: > 0 })
        {
            TaskConfiguration temporary = new() { Name = "远程投递" };
            foreach (string raw in request.Tasks)
            {
                string name = (raw ?? string.Empty).Trim();
                if (name.Length == 0 || name.Length > 64 || name.Any(char.IsControl))
                {
                    error = string.Format(Strings.T("Code.RemoteControlService.011", "任务名非法：{0}"), raw);
                    return null;
                }

                InstanceTaskOption? option = _workspace.Catalog.Tasks.FirstOrDefault(t =>
                    string.Equals(t.Entry, name, StringComparison.Ordinal) ||
                    string.Equals(t.Label, name, StringComparison.Ordinal));

                if (option is null)
                {
                    error = string.Format(Strings.T("Code.RemoteControlService.012", "找不到任务「{0}」"), name);
                    return null;
                }

                temporary.AddInstance(option.Entry);
            }

            return temporary;
        }

        if (!string.IsNullOrWhiteSpace(request.Configuration))
        {
            TaskConfiguration? named = _workspace.Configurations.Find(request.Configuration.Trim());
            if (named is null)
            {
                error = string.Format(Strings.T("Code.RemoteControlService.017", "找不到配置组「{0}」"), request.Configuration.Trim());
            }

            return named;
        }

        TaskConfiguration? current = _workspace.Configurations.CurrentConfiguration;
        if (current is null)
        {
            error = Strings.T("Code.RemoteControlService.013", "当前没有配置组");
        }

        return current;
    }

    private void OnItemStatusChanged(object? sender, QueueItemStatusChangedEventArgs e)
    {
        lock (_gate)
        {
            switch (e.Status)
            {
                case TaskRunStatus.Done:
                    _succeeded++;
                    break;
                case TaskRunStatus.Failed:
                    _failed++;
                    break;
            }
        }
    }

    private static string AppVersion()
    {
        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _workspace.Runner.ItemStatusChanged -= OnItemStatusChanged;
        _workspace.SettingsChanged -= OnSettingsChanged;
        _server.Dispose();
    }
}
