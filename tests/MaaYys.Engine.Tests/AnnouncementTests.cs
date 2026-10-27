using System.Net;
using System.Net.Sockets;
using System.Text;
using MaaYys.Engine.Announcement;
using Xunit;

namespace MaaYys.Engine.Tests;

/// <summary>公告：解析规则与真实 HTTP 拉取（列表/纯文本/404/非法地址都要有明确结果，不抛异常）。</summary>
public sealed class AnnouncementTests
{
    // ------------------------------------------------------------ 解析

    [Fact]
    public void Parse_ReadsItemsArray()
    {
        const string json = """
        {
          "items": [
            { "date": "2026-10-27", "title": "维护通知", "body": "今晚 23:00 停机维护" },
            { "date": "2026-10-26", "title": "新任务上线", "body": "新增「御魂·悲鸣」" }
          ]
        }
        """;

        IReadOnlyList<AnnouncementItem> items = AnnouncementFeed.Parse(json);

        Assert.Equal(2, items.Count);
        Assert.Equal("维护通知", items[0].Title);
        Assert.Equal("2026-10-27", items[0].Date);
        Assert.Contains("停机维护", items[0].Body);
        Assert.Equal("新任务上线", items[1].Title);
    }

    [Fact]
    public void Parse_ReadsBareArray()
    {
        const string json = """[{ "title": "A", "body": "a" }, { "title": "B", "body": "b" }]""";
        Assert.Equal(2, AnnouncementFeed.Parse(json).Count);
    }

    [Fact]
    public void Parse_ReadsSingleObject()
    {
        const string json = """{ "title": "单条", "body": "内容" }""";
        IReadOnlyList<AnnouncementItem> items = AnnouncementFeed.Parse(json);

        Assert.Single(items);
        Assert.Equal("单条", items[0].Title);
    }

    [Fact]
    public void Parse_IsCaseInsensitiveForFieldNames()
    {
        const string json = """{ "Title": "大写字段", "Body": "内容", "Date": "2026-10-27" }""";
        AnnouncementItem item = AnnouncementFeed.Parse(json)[0];
        Assert.Equal("大写字段", item.Title);
        Assert.Equal("内容", item.Body);
    }

    [Fact]
    public void Parse_PlainText_BecomesSingleItem()
    {
        const string text = "# 公告\n今晚 23:00 停机维护。\n请提前保存进度。";
        IReadOnlyList<AnnouncementItem> items = AnnouncementFeed.Parse(text);

        Assert.Single(items);
        Assert.Equal("公告", items[0].Title);
        Assert.Contains("停机维护", items[0].Body);
    }

    [Fact]
    public void Parse_HandlesBomAndBlank()
    {
        Assert.Empty(AnnouncementFeed.Parse("\uFEFF   "));
        Assert.Empty(AnnouncementFeed.Parse(string.Empty));
    }

    [Fact]
    public void Parse_TruncatesOverlongBody()
    {
        string body = new string('长', AnnouncementFeed.MaxItemBodyChars + 50);
        AnnouncementItem item = AnnouncementFeed.Parse(body)[0];

        Assert.True(item.Body.Length <= AnnouncementFeed.MaxItemBodyChars + 20);
        Assert.Contains("已截断", item.Body);
    }

    [Fact]
    public void Parse_CapsItemCount()
    {
        string json = "{\"items\":[" + string.Join(
            ",",
            Enumerable.Range(0, AnnouncementFeed.MaxItems + 5).Select(i => $"{{\"title\":\"t{i}\",\"body\":\"b\"}}")) + "]}";

        Assert.Equal(AnnouncementFeed.MaxItems, AnnouncementFeed.Parse(json).Count);
    }

    [Fact]
    public void Parse_MissingTitle_FallsBackToDefault()
    {
        AnnouncementItem item = AnnouncementFeed.Parse("""{ "body": "只有正文" }""")[0];
        Assert.Equal("公告", item.Title);
    }

    // ------------------------------------------------------------ 真实 HTTP

    [Fact]
    public async Task Fetch_JsonSource_ReturnsItems()
    {
        const string json = """{ "items": [ { "date": "2026-10-27", "title": "维护", "body": "今晚停机" } ] }""";
        int port = FreePort();
        using HttpListener listener = StartServer(port, 200, json, "application/json");
        using AnnouncementFeed feed = new();

        AnnouncementResult result = await feed.FetchAsync($"http://127.0.0.1:{port}/announcement.json");

        Assert.True(result.Success, result.Error);
        Assert.Single(result.Items);
        Assert.Equal("维护", result.Items[0].Title);
    }

    [Fact]
    public async Task Fetch_PlainTextSource_ReturnsSingleItem()
    {
        const string text = "今晚 23:00 停机维护";
        int port = FreePort();
        using HttpListener listener = StartServer(port, 200, text, "text/plain");
        using AnnouncementFeed feed = new();

        AnnouncementResult result = await feed.FetchAsync($"http://127.0.0.1:{port}/notice.txt");

        Assert.True(result.Success, result.Error);
        Assert.Single(result.Items);
        Assert.Contains("停机维护", result.Items[0].Body);
    }

    [Fact]
    public async Task Fetch_NotFound_TreatedAsNoAnnouncements()
    {
        int port = FreePort();
        using HttpListener listener = StartServer(port, 404, "not found", "text/plain");
        using AnnouncementFeed feed = new();

        AnnouncementResult result = await feed.FetchAsync($"http://127.0.0.1:{port}/announcement.json");

        // 文件还没放 = 暂无公告，不该当失败（否则每次启动都甩一条红字）
        Assert.True(result.Success);
        Assert.Empty(result.Items);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task Fetch_ServerError_ReturnsError()
    {
        int port = FreePort();
        using HttpListener listener = StartServer(port, 500, "boom", "text/plain");
        using AnnouncementFeed feed = new();

        AnnouncementResult result = await feed.FetchAsync($"http://127.0.0.1:{port}/a.json");

        Assert.False(result.Success);
        Assert.Contains("500", result.Error);
    }

    [Fact]
    public async Task Fetch_InvalidUrl_ReturnsError()
    {
        using AnnouncementFeed feed = new();

        Assert.False((await feed.FetchAsync("not a url")).Success);
        Assert.False((await feed.FetchAsync("ftp://example.com/a.json")).Success);
        Assert.False((await feed.FetchAsync("")).Success);
    }

    [Fact]
    public async Task Fetch_BrokenJson_ReturnsError()
    {
        int port = FreePort();
        using HttpListener listener = StartServer(port, 200, "{ broken", "application/json");
        using AnnouncementFeed feed = new();

        AnnouncementResult result = await feed.FetchAsync($"http://127.0.0.1:{port}/a.json");

        Assert.False(result.Success);
        Assert.Contains("格式", result.Error);
    }

    // ------------------------------------------------------------ 工具

    private static HttpListener StartServer(int port, int status, string body, string contentType)
    {
        HttpListener listener = new();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        _ = Task.Run(async () =>
        {
            try
            {
                HttpListenerContext context = await listener.GetContextAsync();
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                context.Response.StatusCode = status;
                context.Response.ContentType = contentType;
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
            catch
            {
                // 测试收尾时 listener 关闭属正常
            }
        });

        return listener;
    }

    private static int FreePort()
    {
        TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
