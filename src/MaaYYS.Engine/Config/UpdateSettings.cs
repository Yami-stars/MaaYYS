using System.Text.Json.Serialization;

namespace MaaYYS.Engine.Config;

/// <summary>
/// 更新设置（P6.3 子系统：自动下载安装更新）。
/// <para>
/// 比对基准是当前程序集版本（<c>MaaYYS.App</c> 的 <c>Version</c>）；目标仓库默认
/// <c>Yami-stars/MaaYYS</c>，既接受 <c>owner/repo</c> 简写，也接受完整
/// <c>https://github.com/owner/repo</c> 链接（<see cref="MaaYYS.Engine.Update.GitHubClient.NormalizeRepo"/> 会规整）。
/// </para>
/// <para>
/// 三档开关：<see cref="Enabled"/> 决定要不要查；<see cref="AutoDownload"/> 决定查到新版后
/// 是否自动拉包；<see cref="AutoInstall"/> 决定拉到包后是否自动覆盖安装并重启。
/// 三者全开 = 你说的「检测到版本不对就自动拉取文件进行自动更新」；关掉任一档就停在对应环节。
/// </para>
/// </summary>
public sealed class UpdateSettings
{
    /// <summary>是否启用更新检查（含启动后后台检查）。</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>目标仓库（owner/repo 或完整 GitHub 链接）。</summary>
    [JsonPropertyName("repository")]
    public string Repository { get; set; } = "Yami-stars/MaaYYS";

    /// <summary>查到新版后自动下载更新包（不清空则只提示「有更新可用」）。</summary>
    [JsonPropertyName("auto_download")]
    public bool AutoDownload { get; set; } = true;

    /// <summary>下载后自动覆盖安装并重启（不清空则只把包下到临时目录，待人手动确认）。</summary>
    [JsonPropertyName("auto_install")]
    public bool AutoInstall { get; set; } = true;

    /// <summary>是否把预发布（prerelease）也纳入「最新版」候选。</summary>
    [JsonPropertyName("include_prerelease")]
    public bool IncludePrerelease { get; set; }

    /// <summary>
    /// 更新包资产名过滤（子串匹配，大小写不敏感）。留空走默认启发式：
    /// 优先含 win/windows 的 .zip，其次任意 .zip、.exe、.msi。
    /// 维护者在 Release 里把发布物命名成固定字样即可在此精确命中。
    /// </summary>
    [JsonPropertyName("asset_pattern")]
    public string AssetPattern { get; set; } = string.Empty;

    /// <summary>用户手动「忽略此版本」时记下的 tag（下次检查跳过它，不弹也不更）。</summary>
    [JsonPropertyName("ignored_version")]
    public string IgnoredVersion { get; set; } = string.Empty;

    /// <summary>上次检查到的最新 tag（仅展示用，不驱动逻辑）。</summary>
    [JsonPropertyName("last_checked_version")]
    public string LastCheckedVersion { get; set; } = string.Empty;

    public void Sanitize()
    {
        Repository = (Repository ?? "Yami-stars/MaaYYS").Trim();
        if (string.IsNullOrWhiteSpace(Repository))
        {
            Repository = "Yami-stars/MaaYYS";
        }

        AssetPattern = (AssetPattern ?? string.Empty).Trim();
        IgnoredVersion = (IgnoredVersion ?? string.Empty).Trim();
        LastCheckedVersion = (LastCheckedVersion ?? string.Empty).Trim();
    }

    public void CopyFrom(UpdateSettings? other)
    {
        if (other is null)
        {
            return;
        }

        Enabled = other.Enabled;
        Repository = other.Repository;
        AutoDownload = other.AutoDownload;
        AutoInstall = other.AutoInstall;
        IncludePrerelease = other.IncludePrerelease;
        AssetPattern = other.AssetPattern;
        IgnoredVersion = other.IgnoredVersion;
        LastCheckedVersion = other.LastCheckedVersion;
    }
}
