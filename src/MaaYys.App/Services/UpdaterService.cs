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
        string zip = await _downloader
            .DownloadAsync(result.Asset!.BrowserDownloadUrl, stage, progress: null, cancellationToken)
            .ConfigureAwait(false);
        string extracted = Path.Combine(stage, "extracted");
        UpdateDownloader.ExtractZip(zip, extracted);

        string scriptPath = Path.Combine(stage, "apply-update.ps1");
        File.WriteAllText(scriptPath, BuildApplyScript());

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

    /// <summary>生成 apply-update.ps1：等本进程退出 → robocopy 覆盖（排除 config/logs）→ 拉起新程序。</summary>
    private static string BuildApplyScript()
    {
        return @"param([string]$AppDir, [string]$Src, [int]$Pid, [string]$ExeName)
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
for ($i = 0; $i -lt 5; $i++) {
    robocopy ""$Src"" ""$AppDir"" /E /R:2 /W:2 /NFL /NDL /NP /XD $exclude | Out-Null
    if ($LASTEXITCODE -lt 8) { break }
    Start-Sleep -Seconds 2
}

Start-Process -FilePath (Join-Path $AppDir $ExeName) -WorkingDirectory $AppDir
";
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
