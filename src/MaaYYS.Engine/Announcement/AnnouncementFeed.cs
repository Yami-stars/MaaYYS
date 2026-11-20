using System.Net;
using System.Text;
using System.Text.Json;
using MaaYYS.Engine.Localization;

namespace MaaYYS.Engine.Announcement;

/// <summary>一条公告。</summary>
public sealed record AnnouncementItem(string Date, string Title, string Body);

/// <summary>拉取结果。失败也走返回值而不是抛异常——公告拉不到不该影响程序任何功能。</summary>
public sealed record AnnouncementResult(
    bool Success,
    IReadOnlyList<AnnouncementItem> Items,
    string? Error,
    DateTimeOffset FetchedAt)
{
    public static AnnouncementResult Fail(string error, DateTimeOffset at)
        => new(false, [], error, at);
}

/// <summary>
/// 公告抓取（P6.3）。
/// <para>
/// 支持的源格式只有两种，都是为了「维护者往仓库里放一个文件就能发公告」：
/// </para>
/// <list type="bullet">
/// <item><b>JSON</b>：<c>{"items":[{"date":"2026-10-27","title":"…","body":"…"}]}</c>，
///       也接受直接一个数组，或单个对象（算一条）。字段名大小写不敏感。</item>
/// <item><b>纯文本 / Markdown</b>：整段算一条公告，标题固定「公告」。</item>
/// </list>
/// <para>
/// 刻意**不渲染 HTML**：为了显示一行公告去嵌 WebBrowser 既重又是攻击面（公告源一旦被改就能注入脚本）。
/// 纯文本 + 换行足够表达「今晚维护」「新任务上线」这类内容。
/// </para>
/// </summary>
public sealed class AnnouncementFeed : IDisposable
{
    /// <summary>响应体上限：公告不该有大文件，超了就截断，避免把内存吃掉。</summary>
    public const int MaxBodyBytes = 256 * 1024;

    /// <summary>最多展示多少条（后面的丢弃）。</summary>
    public const int MaxItems = 20;

    /// <summary>单条正文上限（字符）。</summary>
    public const int MaxItemBodyChars = 8000;

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public AnnouncementFeed(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        if (_ownsHttp && !_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("MaaYYS");
        }
    }

    /// <summary>
    /// 拉取并解析公告。<b>本方法不抛异常</b>：任何失败都转成 <see cref="AnnouncementResult.Fail"/>。
    /// </summary>
    public async Task<AnnouncementResult> FetchAsync(string url, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = DateTimeOffset.Now;

        if (string.IsNullOrWhiteSpace(url))
        {
            return AnnouncementResult.Fail(Strings.T("Code.AnnouncementFeed.002", "公告源地址为空"), now);
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return AnnouncementResult.Fail("公告源地址无效（只支持 http/https）", now);
        }

        string text;
        try
        {
            using HttpResponseMessage response = await _http
                .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                // 404 按「暂无公告」处理而不是失败：维护者还没往仓库放公告文件是常态，
                // 首次启动就甩一条红字错误会让人以为程序坏了。真正的故障（5xx / 网络）才算失败。
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return new AnnouncementResult(true, [], null, now);
                }

                return AnnouncementResult.Fail(string.Format(Strings.T("Code.AnnouncementFeed.003", "公告源返回 HTTP {0}"), (int)response.StatusCode), now);
            }

            byte[] bytes = await ReadCappedAsync(response, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
            text = Encoding.UTF8.GetString(bytes).Trim();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return AnnouncementResult.Fail(Strings.T("Code.AnnouncementFeed.001", "已取消"), now);
        }
        catch (TaskCanceledException)
        {
            return AnnouncementResult.Fail(Strings.T("Code.AnnouncementFeed.004", "请求超时（15 秒）"), now);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            return AnnouncementResult.Fail(string.Format(Strings.T("Code.AnnouncementFeed.005", "网络请求失败：{0}"), ex.Message), now);
        }

        if (text.Length == 0)
        {
            return new AnnouncementResult(true, [], null, now);
        }

        try
        {
            IReadOnlyList<AnnouncementItem> items = Parse(text);
            return new AnnouncementResult(true, items, null, now);
        }
        catch (JsonException ex)
        {
            return AnnouncementResult.Fail(string.Format(Strings.T("Code.AnnouncementFeed.006", "公告格式错误：{0}"), ex.Message), now);
        }
    }

    /// <summary>解析公告文本（JSON 优先，否则整段当纯文本）。公开以便单测直接验证。</summary>
    public static IReadOnlyList<AnnouncementItem> Parse(string text)
    {
        string trimmed = text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        if (trimmed.Length == 0)
        {
            return [];
        }

        if (trimmed[0] is '{' or '[')
        {
            return ParseJson(trimmed);
        }

        return [Trim(new AnnouncementItem(string.Empty, Strings.T("Code.AnnouncementFeed.007", "公告"), text))];
    }

    private static IReadOnlyList<AnnouncementItem> ParseJson(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            return ReadItems(root);
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (TryGetProperty(root, "items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
            {
                return ReadItems(items);
            }

            // 单个对象也算一条公告
            return [Trim(ReadItem(root))];
        }

        return [];
    }

    private static IReadOnlyList<AnnouncementItem> ReadItems(JsonElement array)
    {
        List<AnnouncementItem> items = [];
        foreach (JsonElement element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            items.Add(Trim(ReadItem(element)));
            if (items.Count >= MaxItems)
            {
                break;
            }
        }

        return items;
    }

    private static AnnouncementItem ReadItem(JsonElement element)
        => new(
            ReadString(element, "date") ?? ReadString(element, "time") ?? string.Empty,
            ReadString(element, "title") ?? Strings.T("Code.AnnouncementFeed.007", "公告"),
            ReadString(element, "body") ?? ReadString(element, "content") ?? ReadString(element, "text") ?? string.Empty);

    private static string? ReadString(JsonElement element, string name)
        => TryGetProperty(element, name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>字段名大小写不敏感（维护者写 Title / title 都认）。</summary>
    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>截断超长正文，避免一条公告把界面撑爆。</summary>
    private static AnnouncementItem Trim(AnnouncementItem item)
    {
        string body = item.Body.Length > MaxItemBodyChars
            ? item.Body[..MaxItemBodyChars] + Strings.T("Code.AnnouncementFeed.008", "\n…（内容过长，已截断）")
            : item.Body;

        string title = item.Title.Trim();
        return item with
        {
            Title = title.Length == 0 ? Strings.T("Code.AnnouncementFeed.007", "公告") : title,
            Body = body.Trim(),
            Date = item.Date.Trim(),
        };
    }

    /// <summary>边读边判上限（不信 Content-Length）。</summary>
    private static async Task<byte[]> ReadCappedAsync(
        HttpResponseMessage response,
        int max,
        CancellationToken cancellationToken)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream buffer = new();

        byte[] chunk = new byte[8192];
        while (true)
        {
            int read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            int allowed = Math.Min(read, max - (int)buffer.Length);
            if (allowed > 0)
            {
                buffer.Write(chunk, 0, allowed);
            }

            if (buffer.Length >= max)
            {
                break;
            }
        }

        return buffer.ToArray();
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
