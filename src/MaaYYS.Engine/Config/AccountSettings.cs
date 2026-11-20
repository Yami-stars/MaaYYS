using System.Text.Json.Serialization;

namespace MaaYYS.Engine.Config;

/// <summary>
/// 一个账号条目：「打开游戏 → 高级设置」的账号管理里的一行。
/// <para>
/// 账户名与区服都是可编辑文本（ComboBox 允许自由输入 + 若干预设），
/// 不绑定 interface.json —— 项目里没有账号/区服的资源定义。
/// </para>
/// </summary>
public sealed class AccountEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>账户名称（可编辑下拉：备注，同步到「打开游戏」的账户名称候选）。</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>账号名称（敏感信息；界面上中间遮蔽，点击输入框才显示明文）。</summary>
    [JsonPropertyName("secret")]
    public string Secret { get; set; } = string.Empty;

    /// <summary>区服（可编辑下拉）。</summary>
    [JsonPropertyName("server")]
    public string Server { get; set; } = string.Empty;

    /// <summary>是否主号：账号列表里至多一个。</summary>
    [JsonPropertyName("is_main")]
    public bool IsMain { get; set; }

    public void Sanitize()
    {
        Id = (Id ?? string.Empty).Trim();
        Name = (Name ?? string.Empty).Trim();
        Server = (Server ?? string.Empty).Trim();
        Secret = (Secret ?? string.Empty).Trim();
    }

    public AccountEntry Clone() => new()
    {
        Id = Id,
        Name = Name,
        Server = Server,
        Secret = Secret,
        IsMain = IsMain,
    };
}

/// <summary>
/// 账号管理设置（「打开游戏 → 高级设置」用）：一组账号 + 哪个是主号。
/// <para>
/// 挂在 <see cref="AppSettings"/> 顶层 settings 段，跨配置组共享；增删/设主号后由
/// Configurations.UpdateSettings 立即落盘。空列表 = 界面上「添加主号」的初始态。
/// </para>
/// </summary>
public sealed class AccountSettings
{
    [JsonPropertyName("accounts")]
    public List<AccountEntry> Accounts { get; set; } = [];

    [JsonIgnore]
    public int Count => Accounts.Count;

    [JsonIgnore]
    public AccountEntry? Main => Accounts.FirstOrDefault(a => a.IsMain);

    /// <summary>账户名称的预设候选（可编辑下拉里的下拉项，用户仍可自由输入）。</summary>
    public static readonly IReadOnlyList<string> NamePresets = ["主号", "小号1", "小号2", "小号3"];

    /// <summary>
    /// 区服的预设候选：阴阳师全部区服（见 <see cref="OnmyojiServerCatalog"/>），开服时间倒序。
    /// 数量多，界面上靠输入过滤（输入「晴」只留「晴空日和」）来找。
    /// </summary>
    public static readonly IReadOnlyList<string> ServerPresets = OnmyojiServerCatalog.Servers;

    /// <summary>
    /// 新增账号：<paramref name="asMain"/> 为 true 或当前无主号时设为新主号并清掉旧主号。
    /// 返回新条目（已分配 Id）。
    /// </summary>
    public AccountEntry Add(string? name = null, string? server = null, bool asMain = false)
    {
        Accounts ??= [];
        bool makeMain = asMain || !Accounts.Any(a => a.IsMain);
        if (makeMain)
        {
            foreach (AccountEntry account in Accounts)
            {
                account.IsMain = false;
            }
        }

        var entry = new AccountEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = (name ?? string.Empty).Trim(),
            Server = (server ?? string.Empty).Trim(),
            IsMain = makeMain,
        };
        Accounts.Add(entry);
        return entry;
    }

    /// <summary>删除账号；删的是主号时把剩下的第一条设为主号（没有则无主号）。</summary>
    public bool Remove(string id)
    {
        Accounts ??= [];
        AccountEntry? target = Accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
        if (target is null)
        {
            return false;
        }

        bool wasMain = target.IsMain;
        if (!Accounts.Remove(target))
        {
            return false;
        }

        if (wasMain && Accounts.Count > 0)
        {
            Accounts[0].IsMain = true;
        }

        return true;
    }

    /// <summary>设主号：清掉其它条目的主号标记。</summary>
    public bool SetMain(string id)
    {
        Accounts ??= [];
        AccountEntry? target = Accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
        if (target is null)
        {
            return false;
        }

        foreach (AccountEntry account in Accounts)
        {
            account.IsMain = ReferenceEquals(account, target);
        }

        return true;
    }

    /// <summary>旧配置/手改配置的防御：去 null、补 Id、保证至多一个主号。</summary>
    public void Sanitize()
    {
        Accounts ??= [];
        HashSet<string> ids = new(StringComparer.Ordinal);
        for (int i = 0; i < Accounts.Count; i++)
        {
            AccountEntry a = Accounts[i] ?? new AccountEntry();
            Accounts[i] = a;
            a.Sanitize();
            if (string.IsNullOrEmpty(a.Id) || !ids.Add(a.Id))
            {
                a.Id = Guid.NewGuid().ToString("N");
                ids.Add(a.Id);
            }
        }

        // 至多一个主号：多余的清掉；一个都没有但有账号时把第一条设为主号
        bool seenMain = false;
        foreach (AccountEntry a in Accounts)
        {
            if (a.IsMain)
            {
                if (seenMain)
                {
                    a.IsMain = false;
                }
                seenMain = true;
            }
        }

        if (!seenMain && Accounts.Count > 0)
        {
            Accounts[0].IsMain = true;
        }
    }

    /// <summary>
    /// 深拷贝（AppSettings.Clone/CopyFrom 用）。
    /// <para>
    /// <b>必须先快照再清空</b>：<see cref="ConfigurationStore.UpdateSettings"/> 传入的
    /// <c>settings</c> 往往就是 <c>Settings</c> 自身（界面都是 <c>Store.Settings</c> 直接改完再回传），
    /// 也就是 self-copy。若先 <c>Clear()</c> 再遍历 <paramref name="other"/>.Accounts，
    /// 遍历的正是刚清空的同一个列表 —— 账号会被静默清空，删除也就永远"看不出变化"。
    /// </para>
    /// </summary>
    public void CopyFrom(AccountSettings? other)
    {
        List<AccountEntry> snapshot =
            other?.Accounts is { } source
                ? [.. source.Select(a => a?.Clone() ?? new AccountEntry())]
                : [];

        Accounts ??= [];
        Accounts.Clear();
        Accounts.AddRange(snapshot);
    }
}
