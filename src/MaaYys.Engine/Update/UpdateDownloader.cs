using System.IO.Compression;
using System.Net.Http;
using MaaYys.Engine.Localization;

namespace MaaYys.Engine.Update;

/// <summary>一次检查的结果（供 UI / 自动流程消费）。</summary>
public sealed class UpdateCheckResult
{
    /// <summary>是否有可用更新（latest &gt; current 且未被忽略）。</summary>
    public bool Available { get; init; }

    /// <summary>当前运行版本。</summary>
    public SemanticVersion Current { get; init; } = new(0, 0, 0, 0, false, "0.0.0");

    /// <summary>检测到的最新版本（无 Release 时为 null）。</summary>
    public SemanticVersion? Latest { get; init; }

    /// <summary>最新版本的原始 tag（如 v0.2.0），展示用。</summary>
    public string? LatestRaw { get; init; }

    /// <summary>Release 页面链接，供「去查看」按钮使用。</summary>
    public string? HtmlUrl { get; init; }

    /// <summary>选定用于下载的 Windows 资产（Available 为 true 时才非空）。</summary>
    public GitHubAsset? Asset { get; init; }

    /// <summary>失败时的一句话原因（网络/解析）。</summary>
    public string? Error { get; init; }

    /// <summary>给人看的状态文案（覆盖全部分支，UI 直接绑它）。</summary>
    public string StatusText => Error is not null
        ? string.Format(Strings.T("Code.UpdateDownloader.001", "更新检查失败：{0}"), Error)
        : Latest is null
            ? Strings.T("Code.UpdateDownloader.002", "仓库暂无发布（Release）")
            : !Available
                ? string.Format(Strings.T("Code.UpdateDownloader.003", "已是最新（{0}）"), Current)
                : string.Format(Strings.T("Code.UpdateDownloader.004", "发现新版本 {0}（当前 {1}）"), Latest, Current);

    /// <summary>是否可下载（有资产 + 网络地址）。</summary>
    public bool CanDownload => Asset is { BrowserDownloadUrl: { Length: > 0 } };
}

/// <summary>
/// 更新包下载与解压（纯逻辑，HttpClient 可注入，便于本地起服务做真实验收）。
/// </summary>
public sealed class UpdateDownloader : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _owns;

    public UpdateDownloader(HttpClient? http = null)
    {
        _owns = http is null;
        _http = http ?? new HttpClient();
        if (!_http.DefaultRequestHeaders.Contains("User-Agent"))
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MaaYys-Updater");
        }
    }

    /// <summary>把资产下载到 <paramref name="destDir"/>，返回落盘路径；带进度回调（received/total，total 可能 -1）。</summary>
    public async Task<string> DownloadAsync(
        string url,
        string destDir,
        IProgress<(long Received, long Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);

        Directory.CreateDirectory(destDir);

        string fileName;
        try
        {
            fileName = Path.GetFileName(new Uri(url).LocalPath);
        }
        catch (UriFormatException)
        {
            fileName = string.Empty;
        }

        if (string.IsNullOrWhiteSpace(fileName) || fileName.EndsWith('/') || fileName.EndsWith('\\'))
        {
            fileName = "maayys-update-asset";
        }

        string dest = Path.Combine(destDir, fileName);

        using HttpResponseMessage response = await _http
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long total = response.Content.Headers.ContentLength ?? -1;
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using FileStream fs = new(dest, FileMode.Create, FileAccess.Write, FileShare.None);

        byte[] buffer = new byte[8192];
        long received = 0;
        long lastReport = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;
            if (progress is not null && (received - lastReport > 64 * 1024 || (total >= 0 && received >= total)))
            {
                progress.Report((received, total));
                lastReport = received;
            }
        }

        return dest;
    }

    /// <summary>解压 zip 到 <paramref name="destDir"/>（先清空再解，避免旧文件残留）。</summary>
    public static void ExtractZip(string zipPath, string destDir)
    {
        ArgumentNullException.ThrowIfNull(zipPath);
        if (Directory.Exists(destDir))
        {
            Directory.Delete(destDir, recursive: true);
        }

        Directory.CreateDirectory(destDir);
        ZipFile.ExtractToDirectory(zipPath, destDir, overwriteFiles: true);
    }

    public void Dispose()
    {
        if (_owns)
        {
            _http.Dispose();
        }
    }
}
