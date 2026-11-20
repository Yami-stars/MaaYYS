using System.Text.Json.Serialization;

namespace MaaYYS.Engine.Config;

/// <summary>
/// 公告设置（P6.3 子系统）。
/// <para>
/// 公告是「一段从固定地址拉下来的文本」，因此只支持两种形态：
/// JSON（<c>{"items":[{"date","title","body"}]}</c> 或直接数组）与纯文本/Markdown（整段算一条）。
/// 不引入 HTML 渲染，避免为了显示一行公告把整个 WebBrowser 控件拖进来。
/// </para>
/// <para>
/// 默认源指向仓库根目录的 <c>announcement.json</c>：维护者只要往仓库里放这个文件，
/// 所有已装用户下次检查就能看到，不需要发版、不需要改代码。仓库里没有这个文件时，
/// 检查会如实返回「暂无公告」而不是报错吓人。
/// </para>
/// </summary>
public sealed class AnnouncementSettings
{
    /// <summary>
    /// 默认公告源。走 jsDelivr 的 GitHub CDN 而不是 raw.githubusercontent.com：
    /// 后者在国内经常连不上或慢到十几秒（实测同一文件 8.2s vs 1.5s），
    /// 而公告是启动时顺带拉的东西，不该拖住启动。
    /// </summary>
    public const string DefaultSourceUrl =
        "https://cdn.jsdelivr.net/gh/Yami-stars/MaaYYS@main/announcement.json";

    /// <summary>旧的默认源（改用 CDN 前写进配置的值），载入时自动迁移到新默认源。</summary>
    public const string LegacySourceUrl =
        "https://raw.githubusercontent.com/Yami-stars/MaaYYS/main/announcement.json";

    /// <summary>是否启用公告拉取。</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>公告源地址（JSON 或纯文本）。</summary>
    [JsonPropertyName("source_url")]
    public string SourceUrl { get; set; } = DefaultSourceUrl;

    /// <summary>启动后自动拉一次。</summary>
    [JsonPropertyName("auto_check_on_start")]
    public bool AutoCheckOnStart { get; set; } = true;

    /// <summary>自动拉取间隔（小时）。0 表示只在启动与手动刷新时拉。</summary>
    [JsonPropertyName("interval_hours")]
    public int IntervalHours { get; set; } = 6;

    /// <summary>上次成功拉取的时间（仅展示用）。</summary>
    [JsonPropertyName("last_fetched_at")]
    public string LastFetchedAt { get; set; } = string.Empty;

    public void Sanitize()
    {
        SourceUrl = (SourceUrl ?? string.Empty).Trim();

        // 空值回落默认；旧默认值顺带升级到 CDN 源（用户自己填的地址不动）
        if (SourceUrl.Length == 0 ||
            SourceUrl.Equals(LegacySourceUrl, StringComparison.OrdinalIgnoreCase))
        {
            SourceUrl = DefaultSourceUrl;
        }

        IntervalHours = Math.Clamp(IntervalHours, 0, 168);
        LastFetchedAt = (LastFetchedAt ?? string.Empty).Trim();
    }

    public void CopyFrom(AnnouncementSettings? other)
    {
        if (other is null)
        {
            return;
        }

        Enabled = other.Enabled;
        SourceUrl = other.SourceUrl;
        AutoCheckOnStart = other.AutoCheckOnStart;
        IntervalHours = other.IntervalHours;
        LastFetchedAt = other.LastFetchedAt;
    }
}
