using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace MaaYYS.Engine.Config;

/// <summary>
/// 远程控制设置（P6.3 子系统）。
/// <para>
/// 设计取向是**默认关闭、默认只监听本机、缺令牌就拒绝启动**（fail-closed）。
/// 这不是「功能开关藏得深一点」，而是：一旦监听端口，任何本机进程都能打它，
/// 所以宁可让用户显式打开，也不要装完就默默开着一个能停任务、能投递任务的端口。
/// </para>
/// <para>
/// 令牌不接受用户手输（避免弱口令），由 <see cref="EnsureToken"/> 生成 32 字节随机值；
/// 界面上只能「复制」和「重新生成」。重新生成后旧令牌立即失效，因为服务端每次请求都读同一实例。
/// </para>
/// </summary>
public sealed class RemoteSettings
{
    /// <summary>默认端口（取一个不常见的号，减少和别的本地服务撞车）。</summary>
    public const int DefaultPort = 21666;

    /// <summary>端口下限：低于 1024 是特权端口，普通用户绑不上。</summary>
    public const int MinPort = 1024;

    /// <summary>令牌最短长度：32 字节 Base64Url 是 43 字符，这里只做个兜底红线。</summary>
    public const int MinTokenLength = 20;

    /// <summary>是否启用远程控制服务。</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>监听端口。</summary>
    [JsonPropertyName("port")]
    public int Port { get; set; } = DefaultPort;

    /// <summary>
    /// 是否允许局域网访问（默认关闭）。打开后绑定本机局域网地址，
    /// 而不是 <c>+</c> 通配——通配会把公网网卡一起暴露，且需要管理员授予 URL ACL。
    /// </summary>
    [JsonPropertyName("allow_lan")]
    public bool AllowLan { get; set; }

    /// <summary>访问令牌（Bearer）。为空或过短时服务拒绝启动，不会退化成无鉴权。</summary>
    [JsonPropertyName("token")]
    public string Token { get; set; } = string.Empty;

    /// <summary>同一来源 IP 连续鉴权失败多少次后短暂锁定。</summary>
    [JsonPropertyName("max_auth_failures")]
    public int MaxAuthFailures { get; set; } = 5;

    /// <summary>锁定秒数。</summary>
    [JsonPropertyName("lock_seconds")]
    public int LockSeconds { get; set; } = 60;

    /// <summary>是否把每个请求写进运行日志（审计）。令牌本身永远不写日志。</summary>
    [JsonPropertyName("audit")]
    public bool Audit { get; set; } = true;

    public void Sanitize()
    {
        if (Port < MinPort || Port > 65535)
        {
            Port = DefaultPort;
        }

        Token = (Token ?? string.Empty).Trim();
        MaxAuthFailures = Math.Clamp(MaxAuthFailures, 1, 20);
        LockSeconds = Math.Clamp(LockSeconds, 5, 3600);
    }

    /// <summary>是否已有可用令牌（长度够且不含空白字符）。</summary>
    [JsonIgnore]
    public bool HasUsableToken => Token.Length >= MinTokenLength && !Token.Any(char.IsWhiteSpace);

    /// <summary>
    /// 确保有可用令牌：没有就生成一个。<returns>true 表示本次生成了新令牌（需要落盘）。</returns>
    /// </summary>
    public bool EnsureToken()
    {
        if (HasUsableToken)
        {
            return false;
        }

        Token = NewToken();
        return true;
    }

    /// <summary>生成 32 字节随机令牌（Base64Url，43 字符）。</summary>
    public static string NewToken()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

    public void CopyFrom(RemoteSettings? other)
    {
        if (other is null)
        {
            return;
        }

        Enabled = other.Enabled;
        Port = other.Port;
        AllowLan = other.AllowLan;
        Token = other.Token;
        MaxAuthFailures = other.MaxAuthFailures;
        LockSeconds = other.LockSeconds;
        Audit = other.Audit;
    }
}
