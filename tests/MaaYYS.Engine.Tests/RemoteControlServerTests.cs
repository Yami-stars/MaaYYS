using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Remote;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// 远程控制的安全验收：这些用例全部走**真实 HTTP 请求**打到真实监听的 HttpListener，
/// 不是 mock —— 安全这种东西只有真打一遍才知道门有没有关上。
/// </summary>
public sealed class RemoteControlServerTests
{
    private const string ValidToken = "test-token-0123456789abcdefghijklmn";

    // ------------------------------------------------------------ 生命周期

    [Fact]
    public void Start_RefusesToRunWithoutToken()
    {
        using RemoteControlServer server = CreateServer(new RemoteSettings
        {
            Enabled = true,
            Port = FreePort(),
            Token = string.Empty,
        });

        Assert.False(server.Start());
        Assert.False(server.Running);
        Assert.Contains("令牌", server.LastError);
    }

    [Fact]
    public void Start_DoesNothingWhenDisabled()
    {
        using RemoteControlServer server = CreateServer(new RemoteSettings
        {
            Enabled = false,
            Port = FreePort(),
            Token = ValidToken,
        });

        Assert.False(server.Start());
        Assert.False(server.Running);
        Assert.Null(server.LastError);
    }

    [Fact]
    public async Task Start_WithToken_ListensOnLoopbackOnly()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);

        Assert.True(server.Start(), server.LastError);
        Assert.True(server.Running);
        Assert.Equal($"http://127.0.0.1:{settings.Port}", server.Endpoint);
        Assert.False(server.LanActive);

        // 真打一次确认在听
        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/ping", ValidToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ------------------------------------------------------------ 鉴权

    [Fact]
    public async Task NoToken_Returns401_WithChallenge()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await client.GetAsync("/api/status");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.Equal(1, server.RejectedCount);
    }

    [Fact]
    public async Task WrongToken_Returns401()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/status", "wrong-token-value-here-000000000000");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task BearerToken_Returns200_AndSnapshot()
    {
        RemoteSettings settings = NewSettings();
        FakeApi api = new();
        using RemoteControlServer server = CreateServer(settings, api);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/status", ValidToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.GetProperty("ok").GetBoolean());
        JsonElement data = document.RootElement.GetProperty("data");
        Assert.Equal("测试实例", data.GetProperty("instance").GetString());
        Assert.Equal(3, data.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task CustomHeaderToken_AlsoWorks()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/status");
        request.Headers.Add("X-Api-Token", ValidToken);

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TokenInQueryString_IsRejected()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        // 即使令牌正确，放查询串也不认——避免令牌进浏览器历史与代理日志
        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, $"/api/status?token={ValidToken}", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ------------------------------------------------------------ 反 DNS rebinding / CSRF

    [Fact]
    public async Task ForgedHostHeader_Returns403()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/status");
        request.Headers.Host = "evil.example.com";
        request.Headers.Add("Authorization", $"Bearer {ValidToken}");

        using HttpResponseMessage response = await client.SendAsync(request);

        // 恶意页面把域名解析到 127.0.0.1 时，Host 仍是攻击者域名 —— 这一层专门挡它
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task NoCorsHeaders_AreReturned()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/status", ValidToken);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task PostWithoutJsonContentType_Returns415()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/run");
        request.Headers.Add("Authorization", $"Bearer {ValidToken}");
        request.Content = new StringContent("configuration=x", Encoding.UTF8, "application/x-www-form-urlencoded");

        using HttpResponseMessage response = await client.SendAsync(request);

        // 表单能绕过 CORS 预检，所以这一层必须挡住
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    // ------------------------------------------------------------ 路由与体积

    [Fact]
    public async Task UnknownPath_Returns404()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/shell?cmd=whoami", ValidToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task WrongMethod_Returns405_WithAllowHeader()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/run", ValidToken);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Contains("POST", response.Content.Headers.Allow);
    }

    [Fact]
    public async Task OversizeBody_Returns413()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        string big = new string('x', RemoteControlServer.MaxBodyBytes + 1024);

        using HttpClient client = NewClient(settings.Port);
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/run");
        request.Headers.Add("Authorization", $"Bearer {ValidToken}");
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { configuration = big }),
            Encoding.UTF8,
            "application/json");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task RepeatedAuthFailures_LocksSource()
    {
        RemoteSettings settings = NewSettings();
        settings.MaxAuthFailures = 2;
        settings.LockSeconds = 30;

        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);

        // 前两次：401；达到阈值后该来源被锁，后续变成 429
        using HttpResponseMessage first = await SendAsync(client, HttpMethod.Get, "/api/status", "bad-token-111111111111111111111111");
        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);

        using HttpResponseMessage second = await SendAsync(client, HttpMethod.Get, "/api/status", "bad-token-222222222222222222222222");
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);

        using HttpResponseMessage third = await SendAsync(client, HttpMethod.Get, "/api/status", ValidToken);

        // 锁定优先于鉴权：即便这次令牌是对的，也要等锁过期
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.True(third.Headers.RetryAfter is not null);
    }

    // ------------------------------------------------------------ 业务动作

    [Fact]
    public async Task Run_Returns202_AndPassesRequestThrough()
    {
        RemoteSettings settings = NewSettings();
        FakeApi api = new();
        using RemoteControlServer server = CreateServer(settings, api);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        string json = JsonSerializer.Serialize(new { configuration = "默认配置", start_index = 1 });
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Post, "/api/run", ValidToken, json);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("默认配置", api.LastRun?.Configuration);
        Assert.Equal(1, api.LastRun?.StartIndex);
    }

    [Fact]
    public async Task Run_WhenApiRejects_PropagatesStatus()
    {
        RemoteSettings settings = NewSettings();
        FakeApi api = new() { RunResult = new RemoteRunResult(RemoteRunOutcome.NotFound, "找不到配置组") };
        using RemoteControlServer server = CreateServer(settings, api);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Post, "/api/run", ValidToken, "{}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Run_WithBrokenJson_Returns400()
    {
        RemoteSettings settings = NewSettings();
        using RemoteControlServer server = CreateServer(settings);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Post, "/api/run", ValidToken, "{not json");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Stop_WhenIdle_Returns409()
    {
        RemoteSettings settings = NewSettings();
        FakeApi api = new() { StopResult = false };
        using RemoteControlServer server = CreateServer(settings, api);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Post, "/api/stop", ValidToken, "{}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Stop_WhenRunning_Returns200()
    {
        RemoteSettings settings = NewSettings();
        FakeApi api = new() { StopResult = true };
        using RemoteControlServer server = CreateServer(settings, api);
        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Post, "/api/stop", ValidToken, "{}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Audit_RecordsRequestsWithoutLeakingToken()
    {
        RemoteSettings settings = NewSettings();
        settings.Audit = true;   // 其余用例关审计减少噪声，这条专测审计
        List<string> logs = [];
        using RemoteControlServer server = new(() => settings, new FakeApi(), (level, message) =>
        {
            lock (logs)
            {
                logs.Add(message);
            }
        });

        Assert.True(server.Start(), server.LastError);

        using HttpClient client = NewClient(settings.Port);
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/status", ValidToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // 审计日志在响应之后异步写出，等到出现请求行再断言
        // （注意不能等「集合为空」——启动那行日志已经占了第一条）
        for (int i = 0; i < 100 && !HasRequestLog(logs); i++)
        {
            await Task.Delay(20);
        }

        lock (logs)
        {
            Assert.Contains(logs, line => line.Contains("/api/status") && line.Contains("200"));
            Assert.DoesNotContain(logs, line => line.Contains(ValidToken));
        }

        static bool HasRequestLog(List<string> entries)
        {
            lock (entries)
            {
                return entries.Any(line => line.Contains("/api/status"));
            }
        }
    }

    // ------------------------------------------------------------ 纯函数

    [Theory]
    [InlineData("abc", "abc", true)]
    [InlineData("abc", "abd", false)]
    [InlineData("abc", "", false)]
    [InlineData("", "abc", false)]
    [InlineData("short", "much-longer-token-value", false)]
    public void TokenEquals_HandlesLengthAndContent(string expected, string provided, bool same)
        => Assert.Equal(same, RemoteControlServer.TokenEquals(expected, provided));

    [Theory]
    [InlineData("127.0.0.1:21666", "127.0.0.1")]
    [InlineData("localhost", "localhost")]
    [InlineData("[::1]:21666", "[::1]")]
    [InlineData("", "")]
    public void HostOnly_StripsPort(string input, string expected)
        => Assert.Equal(expected, RemoteControlServer.HostOnly(input));

    // ------------------------------------------------------------ 工具

    private static RemoteSettings NewSettings() => new()
    {
        Enabled = true,
        Port = FreePort(),
        Token = ValidToken,
        Audit = false,
        MaxAuthFailures = 5,
        LockSeconds = 5,
    };

    private static RemoteControlServer CreateServer(RemoteSettings settings, IRemoteControlApi? api = null)
        => new(() => settings, api ?? new FakeApi());

    private static HttpClient NewClient(int port)
        => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? token,
        string? json = null)
    {
        HttpRequestMessage request = new(method, path);
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Add("Authorization", $"Bearer {token}");
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return client.SendAsync(request);
    }

    /// <summary>
    /// 取一个当前空闲的回环端口（拿完立刻释放，让 HttpListener 去绑）。
    /// <para>
    /// 2026-11-06：避开 HTTP.sys 已注册 URL ACL 的系统端口（WinRM 5985/5986、47001 等）——
    /// TcpListener 探到它们「空闲」，但非管理员的 HttpListener 绑定会直接「拒绝访问」，
    /// 全量跑时偶发失败、单跑又通过，是典型的环境型 flaky。同时用锁 + 已用集合
    /// 防止并发用例拿到同一个端口。
    /// </para>
    /// </summary>
    private static readonly object PortGate = new();
    private static readonly HashSet<int> UsedPorts = [];
    private static readonly HashSet<int> ReservedPorts = [80, 443, 47001, 5985, 5986, 8080, 8443];

    private static int FreePort()
    {
        lock (PortGate)
        {
            for (int attempt = 0; attempt < 64; attempt++)
            {
                TcpListener probe = new(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();

                if (ReservedPorts.Contains(port) || !UsedPorts.Add(port))
                {
                    continue;
                }

                // TcpListener 认为空闲，不等于 HttpListener 能绑：HTTP.sys 还有系统
                // 保留端口段与 URL ACL（实测 10245/10246 这类端口对非管理员「拒绝访问」）。
                // 用与被测服务相同的前缀真绑一次再释放，把这类端口挡在用例之外。
                try
                {
                    using HttpListener httpProbe = new();
                    httpProbe.Prefixes.Add($"http://127.0.0.1:{port}/");
                    httpProbe.Start();
                    httpProbe.Stop();
                    return port;
                }
                catch (HttpListenerException)
                {
                    continue;
                }
            }
        }

        throw new InvalidOperationException("无法取得可用的回环端口");
    }

    private sealed class FakeApi : IRemoteControlApi
    {
        public RemoteRunRequest? LastRun { get; private set; }

        public RemoteRunResult RunResult { get; set; } = new(RemoteRunOutcome.Accepted, "已投递");

        public bool StopResult { get; set; }

        public RemoteSnapshot Snapshot() => new(
            "测试实例",
            "Connected",
            60,
            "Running",
            "御魂",
            1,
            0,
            3,
            true,
            "0.1.0",
            DateTimeOffset.Now);

        public RemoteRunResult Run(RemoteRunRequest request)
        {
            LastRun = request;
            return RunResult;
        }

        public bool Stop(string? reason) => StopResult;
    }
}
