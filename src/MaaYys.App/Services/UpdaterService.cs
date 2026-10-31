using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using MaaYys.App.ViewModels;
using MaaYys.Engine.Config;
using MaaYys.Engine.Logging;
using MaaYys.Engine.Update;

namespace MaaYys.App.Services;

/// <summary>
/// 更新服务（P6.3 子系统：自动下载安装更新）。
/// <para>
/// 比对「当前程序集版本」与「目标仓库最新 Release」：有新版本且未忽略时，按
/// <see cref="UpdateSettings.AutoDownload"/> / <see cref="UpdateSettings.AutoInstall"/> 两档开关决定
/// 是只提示、只下载、还是下载后覆盖安装并重启。三档全开即「检测到版本不对就自动拉取文件自动更新」。
/// </para>
/// <para>
/// 安装原理：把 Release 资产下到 <c>%TEMP%/MaaYysUpdater/&lt;版本&gt;</c>，解压，写一个
/// <c>apply-update.ps1</c>，启动它后本进程退出；脚本等本进程退出后把文件 robocopy 覆盖到程序目录
/// （排除 <c>config</c> / <c>logs</c>，保护用户设置与日志），再拉起新程序。非 Windows 平台只检查不安装。
/// </para>
/// </summary>
/// <summary>更新过程中的进度快照（P6.29：界面右上角的提示卡片据此刷新）。</summary>
public sealed class UpdateProgressEventArgs : EventArgs
{
    public UpdateProgressEventArgs(string phase, string title, string detail, double percent, bool isError = false)
    {
        Phase = phase;
        Title = title;
        Detail = detail;
        Percent = percent;
        IsError = isError;
    }

    /// <summary>阶段：downloading（下载中）/ ready（包就绪待安装）/ failed（失败）。</summary>
    public string Phase { get; }

    public string Title { get; }

    public string Detail { get; }

    /// <summary>0~100；未知为 0。</summary>
    public double Percent { get; }

    public bool IsError { get; }
}

public sealed class UpdaterService : IDisposable
{
    private readonly InstanceWorkspace _workspace;
    private readonly IGitHubClient _gitHub;
    private readonly UpdateDownloader _downloader;
    private readonly Action? _restartAction;
    private bool _disposed;

    public UpdaterService(
        InstanceWorkspace workspace,
        IGitHubClient? gitHub = null,
        UpdateDownloader? downloader = null,
        Action? restartAction = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _workspace = workspace;
        _gitHub = gitHub ?? new GitHubClient();
        _downloader = downloader ?? new UpdateDownloader();
        _restartAction = restartAction;
    }

    /// <summary>检查完成事件（UI 据此刷新「最新版本 / 状态」）。</summary>
    public event EventHandler<UpdateCheckResult>? CheckCompleted;

    /// <summary>
    /// 下载/安装进度（P6.29）。在后台线程触发，订阅方要自己切回 UI 线程。
    /// 触发频率已被节流到约 4 次/秒，可以放心直接刷新界面。
    /// </summary>
    public event EventHandler<UpdateProgressEventArgs>? ProgressChanged;

    /// <summary>当前运行版本（取 MaaYys.App 程序集版本三段）。</summary>
    public SemanticVersion CurrentVersion
    {
        get
        {
            Version? v = Assembly.GetExecutingAssembly().GetName().Version;
            string raw = v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
            return SemanticVersion.TryParse(raw, out SemanticVersion? sv) ? sv! : new SemanticVersion(0, 0, 0, 0, false, raw);
        }
    }

    /// <summary>
    /// 检查更新。<paramref name="background"/> 为 true 时尊重 <see cref="UpdateSettings.Enabled"/>
    /// （关了就不查）；用户点「立即检查」传 false，强制查一次。
    /// </summary>
    public async Task<UpdateCheckResult> CheckForUpdatesAsync(bool background = false, CancellationToken cancellationToken = default)
    {
        UpdateSettings settings = _workspace.Configurations.Settings.Update;
        SemanticVersion current = CurrentVersion;

        if (background && !settings.Enabled)
        {
            return Complete(new UpdateCheckResult { Current = current });
        }

        GitHubRelease? release;
        try
        {
            release = await _gitHub
                .GetLatestReleaseAsync(settings.Repository, settings.IncludePrerelease, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _workspace.Log.Write(LogLevel.Warn, "Updater", $"检查更新失败：{ex.Message}", "update");
            return Complete(new UpdateCheckResult { Current = current, Error = ex.Message });
        }

        if (release is null)
        {
            return Complete(new UpdateCheckResult { Current = current });
        }

        if (!SemanticVersion.TryParse(release.TagName, out SemanticVersion? latest) || latest is null)
        {
            return Complete(new UpdateCheckResult { Current = current, Error = $"无法解析版本号：{release.TagName}" });
        }

        bool ignored = !string.IsNullOrWhiteSpace(settings.IgnoredVersion) &&
                       string.Equals(settings.IgnoredVersion, release.TagName, StringComparison.OrdinalIgnoreCase);
        bool available = latest.CompareTo(current) > 0 && !ignored;
        GitHubAsset? asset = available ? GitHubClient.SelectWindowsAsset(release, settings.AssetPattern) : null;

        return Complete(new UpdateCheckResult
        {
            Available = available,
            Current = current,
            Latest = latest,
            LatestRaw = release.TagName,
            HtmlUrl = release.HtmlUrl,
            Asset = asset,
        });
    }

    /// <summary>
    /// 启动后后台检查：可用且「自动下载 + 自动安装」全开则静默更新并重启；
    /// 否则只是弹一条应用内提示（不自动装）。
    /// </summary>
    public async Task CheckAndAutoUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (!_workspace.Configurations.Settings.Update.Enabled)
        {
            return;
        }

        UpdateCheckResult result = await CheckForUpdatesAsync(background: true, cancellationToken).ConfigureAwait(false);
        if (!result.Available || !result.CanDownload)
        {
            return;
        }

        if (_workspace.Configurations.Settings.Update.AutoDownload &&
            _workspace.Configurations.Settings.Update.AutoInstall)
        {
            _workspace.Log.Write(LogLevel.Info, "Updater", "检测到新版本且已开启自动更新，开始后台下载并安装…", "update");
            await InstallAsync(result, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _workspace.Notifier?.ShowToast(
                "发现新版本",
                $"{result.StatusText}，可到「设置 → 更新」手动更新。");
        }
    }

    /// <summary>
    /// 下载并安装（覆盖程序目录后重启）。调用后本进程会退出，请勿在调用后继续依赖本进程状态。
    /// </summary>
    public async Task InstallAsync(UpdateCheckResult result, CancellationToken cancellationToken = default)
    {
        if (!result.CanDownload)
        {
            _workspace.Log.Write(LogLevel.Warn, "Updater", "未找到适用于 Windows 的更新包，无法自动安装。", "update");
            _workspace.Notifier?.ShowToast("无法更新", "未找到适用于 Windows 的更新包（Release 资产命名可能未命中）。");
            return;
        }

        string ver = result.LatestRaw ?? result.Latest?.ToString() ?? "latest";
        string stage = Path.Combine(Path.GetTempPath(), "MaaYysUpdater", SanitizeDir(ver));
        string source = UpdateProgressText.SourceName(result.Asset!.BrowserDownloadUrl);

        // P6.30：卡片标题对齐 MAA 的说法「游戏资源正在更新」。
        // 版本号放明细行 —— 标题在 300 DIP 的卡片里只放得下一句短话。
        const string title = "游戏资源正在更新";

        RaiseProgress("downloading", title, $"正在使用「{source}」下载 {ver}…", 0);

        // 节流到 ~4 次/秒：HTTP 分块回调非常密集，直接刷会同时拖慢日志与界面
        var clock = Stopwatch.StartNew();
        long lastBytes = 0;
        TimeSpan lastTick = TimeSpan.Zero;

        var progress = new Progress<(long Received, long Total)>(sample =>
        {
            TimeSpan now = clock.Elapsed;
            TimeSpan gap = now - lastTick;
            if (gap < TimeSpan.FromMilliseconds(250))
            {
                return;
            }

            double seconds = gap.TotalSeconds;
            double speed = seconds > 0 ? Math.Max(0, sample.Received - lastBytes) / seconds : 0;
            lastBytes = sample.Received;
            lastTick = now;

            string message = UpdateProgressText.Format(source, sample.Received, sample.Total, speed);

            // 原地刷新同一行：进度不是「事件」而是「状态」，刷成上百行只会把有用的日志挤走
            _workspace.Log.WriteReplaceable(new LogEntry
            {
                Level = LogLevel.Info,
                Source = "Updater",
                Category = LogCategories.UpdateProgress,
                Message = message,
            });

            double percent = sample.Total > 0 ? Math.Clamp(sample.Received * 100d / sample.Total, 0d, 100d) : 0;

            // 卡片上的进度用短版：日志行那句带「正在使用…下载.....」的措辞在 300 DIP 的卡片里会折三行
            string detail = sample.Total > 0
                ? $"{UpdateProgressText.Size(sample.Received, sample.Total)} / {UpdateProgressText.Size(sample.Total, sample.Total)}"
                  + $" · {UpdateProgressText.Percent(sample.Received, sample.Total)} · {UpdateProgressText.Rate(speed)}"
                : $"已下载 {UpdateProgressText.Size(sample.Received, sample.Received)} · {UpdateProgressText.Rate(speed)}";

            RaiseProgress("downloading", title, detail, percent);
        });

        string zip;
        try
        {
            zip = await _downloader
                .DownloadAsync(result.Asset.BrowserDownloadUrl, stage, progress, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _workspace.Log.Write(LogLevel.Warn, "Updater", "更新下载已取消。", "update");
            RaiseProgress("failed", "更新已取消。", "下载被中断，可稍后重试。", 0, isError: true);
            return;
        }
        catch (Exception ex)
        {
            _workspace.Log.Write(LogLevel.Error, "Updater", $"更新包下载失败：{ex.Message}", "update");
            RaiseProgress("failed", "更新失败。", ex.Message, 0, isError: true);
            return;
        }

        RaiseProgress("ready", title, "更新包已下载完成，正在准备安装…", 100);

        string extracted = Path.Combine(stage, "extracted");
        UpdateDownloader.ExtractZip(zip, extracted);

        string scriptPath = Path.Combine(stage, "apply-update.ps1");
        File.WriteAllText(scriptPath, BuildApplyScript(ver));

        string exeName = Path.GetFileName(Environment.ProcessPath) ?? "MaaYys.exe";
        string appDir = AppContext.BaseDirectory.TrimEnd('\\', '/');

        _workspace.Log.Write(LogLevel.Info, "Updater", $"更新包已就绪，准备重启以完成安装（来自 {result.Asset.BrowserDownloadUrl}）。", "update");
        _workspace.Notifier?.ShowToast("即将更新", $"正在重启以安装 {result.Latest}，请勿关闭窗口…");

        if (!OperatingSystem.IsWindows())
        {
            _workspace.Log.Write(LogLevel.Warn, "Updater", "当前平台不支持自动安装，请手动解压更新包并覆盖程序目录。", "update");
            return;
        }

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-ExecutionPolicy Bypass -File \"{scriptPath}\" -AppDir \"{appDir}\" -Src \"{extracted}\" -Pid {Environment.ProcessId} -ExeName \"{exeName}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        try
        {
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            _workspace.Log.Write(LogLevel.Error, "Updater", $"启动更新脚本失败：{ex.Message}", "update");
            _workspace.Notifier?.ShowToast("更新失败", $"无法启动更新脚本：{ex.Message}");
            return;
        }

        // 给脚本一点时间 attach 到本进程，再退出让出文件锁
        _restartAction?.Invoke();
    }

    private void RaiseProgress(string phase, string title, string detail, double percent, bool isError = false)
        => ProgressChanged?.Invoke(this, new UpdateProgressEventArgs(phase, title, detail, percent, isError));

    private UpdateCheckResult Complete(UpdateCheckResult result)
    {
        CheckCompleted?.Invoke(this, result);
        return result;
    }

    private static string SanitizeDir(string value)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            value = value.Replace(c, '_');
        }

        return value;
    }

    /// <summary>
    /// 生成 apply-update.ps1：等本进程退出 → robocopy 覆盖（排除 config/logs）→
    /// 写「已更新」标记 → 拉起新程序。
    /// </summary>
    /// <param name="version">
    /// 装上的版本号；只用来写 <c>config/update-result.json</c>，新进程读到它就弹「游戏资源已更新。」。
    /// </param>
    private static string BuildApplyScript(string version)
    {
        // 脚本里有大量 $ 变量：整段用 verbatim 模板 + 占位符替换，别改成 C# 插值字符串
        // （那样每个 $ 都要写成 $$，改一次脚本就要重新数一遍大括号）。
        const string template = @"param([string]$AppDir, [string]$Src, [int]$Pid, [string]$ExeName)
# 等旧进程退出（最多 90 秒）
$max = 90
while ($max-- -gt 0) {
    $p = Get-Process -Id $Pid -ErrorAction SilentlyContinue
    if ($null -eq $p) { break }
    Start-Sleep -Seconds 1
}
Start-Sleep -Seconds 2

# 保护用户数据：永不覆盖 config 与 logs
$exclude = @('config', 'logs')
$copied = $false
for ($i = 0; $i -lt 5; $i++) {
    robocopy ""$Src"" ""$AppDir"" /E /R:2 /W:2 /NFL /NDL /NP /XD $exclude | Out-Null
    if ($LASTEXITCODE -lt 8) { $copied = $true; break }
    Start-Sleep -Seconds 2
}

# 只有真的覆盖成功才写标记：新进程据此弹「游戏资源已更新。」（读到即删除）
if ($copied) {
    $done = @{ version = '__VERSION__'; finished_at = (Get-Date).ToString('o') } | ConvertTo-Json -Compress
    $marker = Join-Path $AppDir 'config\update-result.json'
    [System.IO.File]::WriteAllText($marker, $done, (New-Object System.Text.UTF8Encoding($false)))
}

Start-Process -FilePath (Join-Path $AppDir $ExeName) -WorkingDirectory $AppDir
";

        // 版本号进的是 PowerShell 单引号字符串：内部单引号要翻倍，否则带引号的 tag 会把脚本撕成两半
        string quotedVersion = (version ?? string.Empty).Replace("'", "''");
        return template.Replace("__VERSION__", quotedVersion);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_gitHub is IDisposable gd)
        {
            gd.Dispose();
        }

        _downloader.Dispose();
    }
}
