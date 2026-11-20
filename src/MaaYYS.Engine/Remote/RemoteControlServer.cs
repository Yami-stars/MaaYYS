using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Logging;
using MaaYYS.Engine.Localization;

namespace MaaYYS.Engine.Remote;

/// <summary>远程控制对外暴露的运行时快照（引擎层不认识 App 的枚举，一律用字符串）。</summary>
public sealed record RemoteSnapshot(
    string Instance,
    string InstanceState,
    double Fps,
    string ExecutionState,
    string? CurrentTask,
    int Succeeded,
    int Failed,
    int Total,
    bool TimerRunning,
    string Version,
    DateTimeOffset ServerTime);

/// <summary>投递任务请求：按配置组名，或按任务名列表（两者都可空，空则用当前配置组）。</summary>
public sealed record RemoteRunRequest
{
    [JsonPropertyName("configuration")]
    public string? Configuration { get; init; }

    [JsonPropertyName("tasks")]
    public List<string>? Tasks { get; init; }

    [JsonPropertyName("start_index")]
    public int StartIndex { get; init; }
}

public enum RemoteRunOutcome
{
    /// <summary>已接受并开始执行。</summary>
    Accepted,

    /// <summary>已有队列在跑，拒绝叠加。</summary>
    Busy,

    /// <summary>找不到配置组 / 任务名。</summary>
    NotFound,

    /// <summary>参数非法（空名、含非法字符、下标越界）。</summary>
    Invalid,

    /// <summary>当前实例未连接，无法执行。</summary>
    NotConnected,
}

public sealed record RemoteRunResult(RemoteRunOutcome Outcome, string Message);

/// <summary>
/// HTTP 层只负责协议与安全，具体动作交给宿主实现（<see cref="IRemoteControlApi"/>）。
/// 这样引擎只依赖一个窄接口，服务端可以单独用真实 HTTP 请求做安全验收。
/// </summary>
public interface IRemoteControlApi
{
    RemoteSnapshot Snapshot();

    RemoteRunResult Run(RemoteRunRequest request);

    bool Stop(string? reason);
}

/// <summary>
/// 远程控制 HTTP 服务（P6.3）。
///
/// <para><b>安全模型（逐条都有对应实现，不是注释里喊口号）</b></para>
/// <list type="number">
/// <item><b>默认关闭、默认只监听回环</b>：<c>Enabled=false</c> 时压根不建监听；局域网要显式打开。</item>
/// <item><b>fail-closed</b>：没有可用令牌就不启动，绝不退化成「无鉴权也能打」。</item>
/// <item><b>令牌只走请求头</b>：<c>Authorization: Bearer</c> 或 <c>X-Api-Token</c>；
///       查询串里带令牌直接 400，避免令牌进浏览器历史、代理日志、Referer。</item>
/// <item><b>固定时间比较</b>：两侧先 SHA-256 再 <c>FixedTimeEquals</c>，长度差异不泄漏信息。</item>
/// <item><b>Host 头白名单</b>：防 DNS rebinding——恶意网页把域名解析到 127.0.0.1 时，
///       <c>Host</c> 仍是攻击者域名，直接 403。</item>
/// <item><b>不发 CORS 头 + POST 强制 JSON + 强制自定义头</b>：浏览器跨站请求会先发预检，
///       预检不带凭据必被拒，于是 CSRF 打不通。</item>
/// <item><b>失败锁定</b>：同一来源连续鉴权失败达阈值即锁定一段时间，防本地暴力枚举。</item>
/// <item><b>请求体封顶</b>：64 KB 上限，边读边判，超限立刻 413，不会先读进内存再检查。</item>
/// <item><b>端点白名单</b>：只有 ping / status / run / stop 四个，未知路径 404，方法不符 405；
///       没有任何「执行命令」「读写文件」的入口。</item>
/// <item><b>审计</b>：每个请求一行日志（来源、方法、路径、状态码、耗时），令牌永不落日志、不写回响应。</item>
/// </list>
/// </summary>
public sealed class RemoteControlServer : IDisposable
{
    /// <summary>请求体上限（够放一个任务名列表，远小于会被拿来打爆内存的量）。</summary>
    public const int MaxBodyBytes = 64 * 1024;

    private const int MaxConcurrentRequests = 8;
    private const int MaxRequestsPerMinute = 120;
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions JsonOut = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions JsonIn = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
    };

    private readonly Func<RemoteSettings> _settings;
    private readonly IRemoteControlApi _api;
    private readonly Action<LogLevel, string>? _log;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, SourceState> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _concurrency = new(MaxConcurrentRequests, MaxConcurrentRequests);

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private string? _endpoint;
    private bool _lanActive;
    private bool _disposed;
    private int _handledCountRaw;
    private int _rejectedCountRaw;

    public RemoteControlServer(
        Func<RemoteSettings> settings,
        IRemoteControlApi api,
        Action<LogLevel, string>? log = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _log = log;
    }

    /// <summary>是否正在监听。</summary>
    public bool Running => _listener?.IsListening == true;

    /// <summary>实际监听地址（未运行为 null）。</summary>
    public string? Endpoint => _endpoint;

    /// <summary>是否真的在局域网地址上监听（开了 AllowLan 但绑定失败时为 false）。</summary>
    public bool LanActive => _lanActive;

    /// <summary>最近一次错误（启动失败、绑定失败原因）。</summary>
    public string? LastError { get; private set; }

    /// <summary>已拒绝的鉴权次数（累计，展示用）。</summary>
    public int RejectedCount => Volatile.Read(ref _rejectedCountRaw);

    /// <summary>已处理的请求数（累计）。</summary>
    public int HandledCount => Volatile.Read(ref _handledCountRaw);

    // ---------------------------------------------------------------- 生命周期

    /// <summary>
    /// 启动监听。<returns>false 表示启动失败，原因在 <see cref="LastError"/>。</returns>
    /// </summary>
    public bool Start()
    {
        lock (_gate)
        {
            StopCore();
            LastError = null;
            _lanActive = false;
            _endpoint = null;

            if (_disposed)
            {
                LastError = "服务已释放";
                return false;
            }

            RemoteSettings settings = _settings();

            if (!settings.Enabled)
            {
                LastError = null;
                return false;
            }

            // fail-closed：没有令牌宁可不启动。这是整个模块的红线。
            if (!settings.HasUsableToken)
            {
                LastError = "未配置访问令牌，已拒绝启动（本模块不允许无鉴权运行）";
                _log?.Invoke(LogLevel.Error, LastError);
                return false;
            }

            string? lanAddress = settings.AllowLan ? TryGetLanAddress() : null;
            string prefix = $"http://{lanAddress ?? "127.0.0.1"}:{settings.Port}/";

            HttpListener listener = new();
            listener.Prefixes.Add(prefix);

            try
            {
                listener.Start();
                _lanActive = lanAddress is not null;
            }
            catch (Exception ex) when (ex is HttpListenerException or UnauthorizedAccessException or SocketException)
            {
                // 局域网绑定通常需要管理员执行 netsh http add urlacl；失败就回落本机，不静默开成半残状态。
                if (lanAddress is not null)
                {
                    _log?.Invoke(LogLevel.Warn, $"局域网监听失败（{ex.Message}），回落到仅本机。若确实需要局域网访问，请以管理员执行：netsh http add urlacl url=http://{lanAddress}:{settings.Port}/ user=%USERNAME%");
                    try { listener.Close(); } catch { /* 忽略 */ }

                    listener = new HttpListener();
                    listener.Prefixes.Add($"http://127.0.0.1:{settings.Port}/");
                    try
                    {
                        listener.Start();
                        _lanActive = false;
                    }
                    catch (Exception inner)
                    {
                        LastError = $"端口 {settings.Port} 监听失败：{inner.Message}";
                        _log?.Invoke(LogLevel.Error, LastError);
                        try { listener.Close(); } catch { /* 忽略 */ }
                        return false;
                    }
                }
                else
                {
                    LastError = $"端口 {settings.Port} 监听失败：{ex.Message}";
                    _log?.Invoke(LogLevel.Error, LastError);
                    try { listener.Close(); } catch { /* 忽略 */ }
                    return false;
                }
            }

            _listener = listener;
            _endpoint = prefix.TrimEnd('/');
            _cts = new CancellationTokenSource();

            _log?.Invoke(
                LogLevel.Info,
                $"远程控制已启动：{_endpoint}（{(_lanActive ? "局域网可达" : "仅本机")}，鉴权已启用，失败 {settings.MaxAuthFailures} 次锁 {settings.LockSeconds} 秒）");

            _ = AcceptLoopAsync(listener, _cts.Token);
            return true;
        }
    }

    /// <summary>停止监听（幂等）。</summary>
    public void Stop()
    {
        lock (_gate)
        {
            StopCore();
        }
    }

    private void StopCore()
    {
        try { _cts?.Cancel(); } catch { /* 忽略 */ }
        try { _listener?.Stop(); } catch { /* 忽略 */ }
        try { _listener?.Close(); } catch { /* 忽略 */ }

        _cts?.Dispose();
        _cts = null;
        _listener = null;
        _endpoint = null;
        _lanActive = false;
        _sources.Clear();
    }

    /// <summary>按当前设置重启（改端口 / 开关 / 局域网时调用）。</summary>
    public bool Restart()
    {
        Stop();
        return _settings().Enabled ? Start() : false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _concurrency.Dispose();
    }

    // ---------------------------------------------------------------- 主循环

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                break;   // 正常停机路径
            }
            catch (Exception ex)
            {
                _log?.Invoke(LogLevel.Warn, $"接受请求失败：{ex.Message}");
                continue;
            }

            _ = HandleGuardedAsync(context, token);
        }
    }

    private async Task HandleGuardedAsync(HttpListenerContext context, CancellationToken token)
    {
        // 并发闸门：慢客户端不能把线程池占满（超过 8 并发直接 503）。
        // 这里刻意用零超时而非带 token 的重载——停机时不该抛取消异常给未观察的任务。
        if (!await _concurrency.WaitAsync(TimeSpan.Zero).ConfigureAwait(false))
        {
            try
            {
                await WriteJsonAsync(context.Response, 503, new { ok = false, error = "服务繁忙" }).ConfigureAwait(false);
            }
            catch
            {
                // 连接已断，无需处理
            }

            return;
        }

        try
        {
            await HandleAsync(context, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.Invoke(LogLevel.Error, $"处理请求异常：{ex.Message}");
            try
            {
                await WriteJsonAsync(context.Response, 500, new { ok = false, error = "internal error" }).ConfigureAwait(false);
            }
            catch
            {
                // 响应已发出或连接已断，无处可说
            }
        }
        finally
        {
            _concurrency.Release();
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken token)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;
        string method = request.HttpMethod.ToUpperInvariant();
        string path = request.Url?.AbsolutePath ?? "/";
        string source = request.RemoteEndPoint?.Address.ToString() ?? "unknown";
        DateTime started = DateTime.UtcNow;

        int status;
        string note;

        try
        {
            (status, note) = await EvaluateAsync(request, response, method, path, source, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            status = 499;
            note = "客户端取消";
        }
        catch (Exception ex)
        {
            status = 500;
            note = $"异常：{ex.Message}";
        }

        Interlocked.Increment(ref _handledCountRaw);
        double elapsed = (DateTime.UtcNow - started).TotalMilliseconds;

        RemoteSettings settings = _settings();
        if (settings.Audit)
        {
            LogLevel level = status is >= 200 and < 400 ? LogLevel.Info : LogLevel.Warn;
            _log?.Invoke(level, $"{method} {path} → {status} 来自 {source}（{elapsed:F0}ms）{note}");
        }
    }

    /// <summary>逐道安全检查；返回状态码与一句话说明（进审计日志）。</summary>
    private async Task<(int Status, string Note)> EvaluateAsync(
        HttpListenerRequest request,
        HttpListenerResponse response,
        string method,
        string path,
        string source,
        CancellationToken token)
    {
        RemoteSettings settings = _settings();

        // ---- 门 1：失败锁定 / 速率 ----
        RateVerdict verdict = CheckRate(source, settings);
        if (verdict.Locked)
        {
            response.Headers["Retry-After"] = verdict.RetryAfterSeconds.ToString();
            await WriteJsonAsync(response, 429, new { ok = false, error = "too many failed attempts, temporarily locked" }).ConfigureAwait(false);
            return (429, $"鉴权失败过多，锁定 {verdict.RetryAfterSeconds}s");
        }

        if (verdict.OverRate)
        {
            response.Headers["Retry-After"] = "60";
            await WriteJsonAsync(response, 429, new { ok = false, error = "rate limit exceeded" }).ConfigureAwait(false);
            return (429, "超出每分钟请求上限");
        }

        // ---- 门 2：Host 头（防 DNS rebinding）----
        string host = HostOnly(request.Headers["Host"] ?? string.Empty);
        if (!IsAllowedHost(host, settings))
        {
            await WriteJsonAsync(response, 403, new { ok = false, error = "host not allowed" }).ConfigureAwait(false);
            return (403, $"Host 不在白名单：{host}");
        }

        // ---- 门 3：路径白名单 ----
        if (!TryRoute(path, out Route route))
        {
            await WriteJsonAsync(response, 404, new { ok = false, error = "not found" }).ConfigureAwait(false);
            return (404, "未知路径");
        }

        // ---- 门 4：方法 ----
        if (!string.Equals(method, route.Method, StringComparison.Ordinal))
        {
            response.Headers["Allow"] = route.Method;
            await WriteJsonAsync(response, 405, new { ok = false, error = "method not allowed" }).ConfigureAwait(false);
            return (405, $"方法应为 {route.Method}");
        }

        // ---- 门 5：令牌（查询串里带令牌直接拒，防泄漏进日志/历史）----
        string? query = request.Url?.Query;
        if (!string.IsNullOrEmpty(query) &&
            (query.Contains("token", StringComparison.OrdinalIgnoreCase) ||
             query.Contains("key", StringComparison.OrdinalIgnoreCase)))
        {
            await WriteJsonAsync(response, 400, new { ok = false, error = "token must be sent in Authorization header" }).ConfigureAwait(false);
            return (400, "令牌出现在查询串");
        }

        string? provided = ExtractToken(request);
        if (provided is null || !TokenEquals(settings.Token, provided))
        {
            RegisterFailure(source, settings);
            Interlocked.Increment(ref _rejectedCountRaw);
            response.Headers["WWW-Authenticate"] = "Bearer";
            await WriteJsonAsync(response, 401, new { ok = false, error = "unauthorized" }).ConfigureAwait(false);
            return (401, provided is null ? "缺少令牌" : "令牌不匹配");
        }

        // 鉴权通过：清零该来源的失败计数
        ResetFailures(source);

        // ---- 门 6：POST 必须是 JSON + 体积封顶（CSRF 与内存双重防护）----
        byte[] body = [];
        if (method == "POST")
        {
            string contentType = request.ContentType ?? string.Empty;
            if (!contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(response, 415, new { ok = false, error = "content-type must be application/json" }).ConfigureAwait(false);
                return (415, $"Content-Type={contentType}");
            }

            if (request.ContentLength64 > MaxBodyBytes)
            {
                await WriteJsonAsync(response, 413, new { ok = false, error = "payload too large" }).ConfigureAwait(false);
                return (413, $"声明长度 {request.ContentLength64} 超限");
            }

            byte[]? read = await ReadBodyAsync(request.InputStream, MaxBodyBytes, token).ConfigureAwait(false);
            if (read is null)
            {
                await WriteJsonAsync(response, 413, new { ok = false, error = "payload too large" }).ConfigureAwait(false);
                return (413, "实际读取超限");
            }

            body = read;
        }

        // ---- 路由 ----
        switch (route.Kind)
        {
            case RouteKind.Ping:
                await WriteJsonAsync(response, 200, new
                {
                    ok = true,
                    name = "MaaYYS",
                    time = DateTimeOffset.Now,
                }).ConfigureAwait(false);
                return (200, "ok");

            case RouteKind.Status:
                await WriteJsonAsync(response, 200, new { ok = true, data = _api.Snapshot() }).ConfigureAwait(false);
                return (200, "ok");

            case RouteKind.Run:
            {
                RemoteRunRequest? payload;
                try
                {
                    payload = body.Length == 0
                        ? new RemoteRunRequest()
                        : JsonSerializer.Deserialize<RemoteRunRequest>(body, JsonIn);
                }
                catch (JsonException ex)
                {
                    await WriteJsonAsync(response, 400, new { ok = false, error = $"invalid json: {ex.Message}" }).ConfigureAwait(false);
                    return (400, "JSON 解析失败");
                }

                RemoteRunResult result = _api.Run(payload ?? new RemoteRunRequest());
                int code = result.Outcome switch
                {
                    RemoteRunOutcome.Accepted => 202,
                    RemoteRunOutcome.Busy => 409,
                    RemoteRunOutcome.NotFound => 404,
                    RemoteRunOutcome.Invalid => 400,
                    RemoteRunOutcome.NotConnected => 409,
                    _ => 500,
                };

                await WriteJsonAsync(response, code, new
                {
                    ok = result.Outcome == RemoteRunOutcome.Accepted,
                    message = result.Message,
                }).ConfigureAwait(false);
                return (code, result.Message);
            }

            case RouteKind.Stop:
            {
                bool stopped = _api.Stop("remote");
                await WriteJsonAsync(response, stopped ? 200 : 409, new
                {
                    ok = stopped,
                    message = stopped ? "已请求停止" : "当前没有正在运行的队列",
                }).ConfigureAwait(false);
                return (stopped ? 200 : 409, stopped ? "已请求停止" : Strings.T("Code.RemoteControlServer.001", "空闲"));
            }

            default:
                await WriteJsonAsync(response, 404, new { ok = false, error = "not found" }).ConfigureAwait(false);
                return (404, "未知路由");
        }
    }

    // ---------------------------------------------------------------- 安全工具

    /// <summary>令牌比较：先各自 SHA-256，再固定时间比较（长度不同也不提前返回）。</summary>
    internal static bool TokenEquals(string expected, string provided)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(provided))
        {
            return false;
        }

        byte[] a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        byte[] b = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>从请求头取令牌（只认 Bearer 与 X-Api-Token）。</summary>
    internal static string? ExtractToken(HttpListenerRequest request)
    {
        string? authorization = request.Headers["Authorization"];
        if (!string.IsNullOrWhiteSpace(authorization) &&
            authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            string token = authorization[7..].Trim();
            return token.Length == 0 ? null : token;
        }

        string? custom = request.Headers["X-Api-Token"];
        return string.IsNullOrWhiteSpace(custom) ? null : custom.Trim();
    }

    /// <summary>取 Host 头里的主机部分（去掉端口，兼容 <c>[::1]:port</c>）。</summary>
    internal static string HostOnly(string host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return string.Empty;
        }

        if (host[0] == '[')
        {
            int end = host.IndexOf(']');
            return end > 0 ? host[..(end + 1)] : host;
        }

        int colon = host.LastIndexOf(':');
        return colon > 0 ? host[..colon] : host;
    }

    private static bool IsAllowedHost(string host, RemoteSettings settings)
    {
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        if (host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("[::1]", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 只有显式开了局域网，才接受本机局域网地址作为 Host（否则局域网请求本就不该进来）
        return settings.AllowLan &&
               IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? parsed) &&
               IsLocalAddress(parsed);
    }

    private static bool IsLocalAddress(IPAddress address)
        => IPAddress.IsLoopback(address) || TryGetLanAddress() == address.ToString();

    private static string? TryGetLanAddress()
    {
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation info in nic.GetIPProperties().UnicastAddresses)
                {
                    if (info.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(info.Address))
                    {
                        return info.Address.ToString();
                    }
                }
            }
        }
        catch
        {
            // 取不到就当作没有局域网地址（回落到仅本机）
        }

        return null;
    }

    private static async Task<byte[]?> ReadBodyAsync(Stream input, int max, CancellationToken token)
    {
        using MemoryStream buffer = new(capacity: 4096);
        byte[] chunk = new byte[8192];

        while (true)
        {
            int read = await input.ReadAsync(chunk, token).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            if (buffer.Length + read > max)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static async Task WriteJsonAsync(HttpListenerResponse response, int status, object payload)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOut);

        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.ContentLength64 = bytes.Length;

        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.Close();
    }

    // ---------------------------------------------------------------- 路由与限流

    private enum RouteKind
    {
        Ping,
        Status,
        Run,
        Stop,
    }

    private readonly record struct Route(RouteKind Kind, string Method);

    private static bool TryRoute(string path, out Route route)
    {
        string normalized = path.TrimEnd('/').ToLowerInvariant();
        route = normalized switch
        {
            "/api/ping" => new Route(RouteKind.Ping, "GET"),
            "/api/status" => new Route(RouteKind.Status, "GET"),
            "/api/run" => new Route(RouteKind.Run, "POST"),
            "/api/stop" => new Route(RouteKind.Stop, "POST"),
            _ => default,
        };

        return normalized is "/api/ping" or "/api/status" or "/api/run" or "/api/stop";
    }

    private sealed class SourceState
    {
        public int Failures;
        public DateTimeOffset LockedUntil;
        public DateTimeOffset WindowStart = DateTimeOffset.UtcNow;
        public int WindowCount;
    }

    private readonly record struct RateVerdict(bool Locked, int RetryAfterSeconds, bool OverRate);

    private RateVerdict CheckRate(string source, RemoteSettings settings)
    {
        if (!_sources.TryGetValue(source, out SourceState? state))
        {
            return new RateVerdict(false, 0, false);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;

        lock (state)
        {
            if (state.LockedUntil > now)
            {
                return new RateVerdict(true, (int)Math.Ceiling((state.LockedUntil - now).TotalSeconds), false);
            }

            if (now - state.WindowStart >= RateWindow)
            {
                state.WindowStart = now;
                state.WindowCount = 0;
            }

            state.WindowCount++;
            if (state.WindowCount > MaxRequestsPerMinute)
            {
                return new RateVerdict(false, 0, true);
            }
        }

        return new RateVerdict(false, 0, false);
    }

    private void RegisterFailure(string source, RemoteSettings settings)
    {
        SourceState state = _sources.GetOrAdd(source, _ => new SourceState());

        lock (state)
        {
            state.Failures++;
            if (state.Failures >= settings.MaxAuthFailures)
            {
                state.LockedUntil = DateTimeOffset.UtcNow.AddSeconds(settings.LockSeconds);
                state.Failures = 0;
                _log?.Invoke(LogLevel.Warn, $"来源 {source} 鉴权失败达 {settings.MaxAuthFailures} 次，锁定 {settings.LockSeconds} 秒");
            }
        }
    }

    private void ResetFailures(string source)
    {
        if (_sources.TryGetValue(source, out SourceState? state))
        {
            lock (state)
            {
                state.Failures = 0;
                state.LockedUntil = default;
            }
        }
    }
}
