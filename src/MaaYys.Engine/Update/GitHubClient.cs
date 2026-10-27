using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace MaaYys.Engine.Update;

/// <summary>更新相关异常（网络/解析失败统一包装，UI 层只展示 Message）。</summary>
public sealed class UpdateException : Exception
{
    public UpdateException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>取最新 Release 的抽象（便于单测注入假数据）。</summary>
public interface IGitHubClient
{
    /// <summary>取最新可用 Release（含预发时把预发也纳入候选）；仓库无 Release / 404 时返回 null。</summary>
    Task<GitHubRelease?> GetLatestReleaseAsync(string repo, bool includePrerelease, CancellationToken cancellationToken = default);
}

/// <summary>
/// GitHub Release 客户端（真实实现）。
/// <para>
/// 走 <c>GET /repos/{owner}/{repo}/releases</c> 取列表，自己挑「最新非草稿 Release」
/// （<c>/releases/latest</c> 会强制忽略预发布，无法支持「含预发」开关，所以这里取列表再选）。
/// 仓库没有 Release 时 GitHub 返回 404，这里转为 null（诚实告知「暂无发布」，而非报错）。
/// </para>
/// </summary>
public sealed class GitHubClient : IGitHubClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _owns;

    public GitHubClient(HttpClient? http = null)
    {
        _owns = http is null;
        _http = http ?? new HttpClient();
        if (!_http.DefaultRequestHeaders.Contains("User-Agent"))
        {
            // GitHub API 强制要求 UA，否则 403
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MaaYys-Updater");
        }
    }

    public async Task<GitHubRelease?> GetLatestReleaseAsync(
        string repo,
        bool includePrerelease,
        CancellationToken cancellationToken = default)
    {
        string ownerRepo = NormalizeRepo(repo);
        string url = $"https://api.github.com/repos/{ownerRepo}/releases?per_page=100";

        HttpResponseMessage response;
        try
        {
            response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException($"无法访问 GitHub：{ex.Message}", ex);
        }
        catch (TaskCanceledException ex)
        {
            throw new UpdateException($"访问 GitHub 超时：{ex.Message}", ex);
        }

        // 仓库没有任何 Release 时 GitHub 返回 404 —— 这不是错误，是「没有可更新的东西」
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateException($"GitHub 返回 {(int)response.StatusCode} {response.ReasonPhrase}");
        }

        using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        List<GitHubRelease>? releases = await JsonSerializer
            .DeserializeAsync<List<GitHubRelease>>(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (releases is null || releases.Count == 0)
        {
            return null;
        }

        GitHubRelease? best = null;
        foreach (GitHubRelease r in releases)
        {
            if (r.Draft)
            {
                continue;
            }

            if (r.Prerelease && !includePrerelease)
            {
                continue;
            }

            if (best is null || r.PublishedAt.CompareTo(best.PublishedAt) > 0)
            {
                best = r;
            }
        }

        return best;
    }

    /// <summary>
    /// 把各种写法规整成 <c>owner/repo</c>：
    /// 完整链接 <c>https://github.com/Yami-stars/MaaYYS</c> → <c>Yami-stars/MaaYYS</c>；
    /// 末尾 <c>.git</c> 与斜杠都清理。
    /// </summary>
    public static string NormalizeRepo(string? repo)
    {
        if (string.IsNullOrWhiteSpace(repo))
        {
            return "Yami-stars/MaaYYS";
        }

        string s = repo!.Trim();
        const string marker = "github.com/";
        int idx = s.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            s = s[(idx + marker.Length)..];
        }

        s = s.Trim('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            s = s[..^4];
        }

        return s;
    }

    /// <summary>从 Release 里挑一个适用于 Windows 的更新包资产。</summary>
    public static GitHubAsset? SelectWindowsAsset(GitHubRelease? release, string? pattern)
    {
        if (release?.Assets is null || release.Assets.Count == 0)
        {
            return null;
        }

        // 1) 显式过滤串（子串匹配）
        if (!string.IsNullOrWhiteSpace(pattern))
        {
            foreach (GitHubAsset a in release.Assets)
            {
                if (a.Name.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    return a;
                }
            }
        }

        // 2) 默认启发式：优先「名字里带 win/windows 的 zip」，其次任意 zip、exe、msi
        GitHubAsset? winZip = null;
        GitHubAsset? anyZip = null;
        GitHubAsset? exe = null;
        GitHubAsset? msi = null;
        foreach (GitHubAsset a in release.Assets)
        {
            string n = a.Name;
            bool isZip = n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            if (isZip)
            {
                anyZip ??= a;
                if (n.Contains("win", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("windows", StringComparison.OrdinalIgnoreCase))
                {
                    winZip ??= a;
                }
            }
            else if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                exe ??= a;
            }
            else if (n.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            {
                msi ??= a;
            }
        }

        return winZip ?? anyZip ?? exe ?? msi;
    }

    public void Dispose()
    {
        if (_owns)
        {
            _http.Dispose();
        }
    }
}
