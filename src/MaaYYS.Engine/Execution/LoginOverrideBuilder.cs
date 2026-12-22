using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MaaYYS.Engine.Execution;

/// <summary>
/// 把「高级设置 → 账号管理」里的主号账户名/区服，编译成「打开游戏」任务的额外 pipeline_override。
/// <para>
/// 这些值不是 interface.json 的选项（账号是用户私有数据，不进资源清单），
/// 所以在执行前由调用方注入，而不是走 <see cref="Config.TaskOptions"/> 的 option 体系。
/// </para>
/// <para>
/// 资源里的登录节点默认 <c>enabled: false</c>：没配置账号时它们全部跳过，行为与旧版一致
/// （人工扫码）；只有配置了账户名/区服才启用对应分支，避免空 expected 匹配到任意 OCR 结果。
/// </para>
/// </summary>
public static class LoginOverrideBuilder
{
    /// <summary>「扫码登录」页（未选账号）。</summary>
    public const string ScanPageNode = "登录-未选账号";

    /// <summary>账户下拉框的小三角按钮。</summary>
    public const string AccountDropdownNode = "登录-账户下拉";

    /// <summary>下拉展开后的账户列表项（expected 注入账户名）。</summary>
    public const string AccountListNode = "登录-账户列表";

    /// <summary>已选账号（下拉框里显示账户名），确认后去点「进入游戏」。</summary>
    public const string AccountChosenNode = "登录-已选账号";

    /// <summary>登录页的「进入游戏」按钮。</summary>
    public const string EnterGameNode = "登录-进入游戏";

    /// <summary>区服页顶部的当前区服（expected 注入区服名）。</summary>
    public const string ServerTargetNode = "区服-目标区服";

    /// <summary>区服页的「切换」按钮。</summary>
    public const string ServerSwitchNode = "区服-切换按钮";

    /// <summary>切换后的区服列表项（expected 注入区服名）。</summary>
    public const string ServerListNode = "区服-区服列表";

    /// <summary>区服页的「进入游戏」按钮。</summary>
    public const string ServerEnterNode = "区服-进入游戏";

    /// <summary>
    /// 构造额外 override。账户名与区服都为空时返回 null（不改变现有行为）。
    /// </summary>
    public static JsonObject? Build(string? accountName, string? server)
    {
        string name = (accountName ?? string.Empty).Trim();
        string serverName = (server ?? string.Empty).Trim();
        bool hasAccount = name.Length > 0;
        bool hasServer = serverName.Length > 0;
        if (!hasAccount && !hasServer)
        {
            return null;
        }

        var result = new JsonObject();

        if (hasAccount)
        {
            Enable(result, ScanPageNode);
            Enable(result, AccountDropdownNode);
            Enable(result, AccountChosenNode);
            Enable(result, EnterGameNode);

            // 账户名用「前缀 + 尾部」的模糊模式：用户手填的名字与游戏内显示常有一两个字差异
            //（例如 Palpitatation vs Palpitation），精确匹配会永远选不中。
            string pattern = FuzzyPattern(name);
            result[AccountListNode] = new JsonObject
            {
                ["enabled"] = true,
                ["expected"] = pattern,
            };
            result[AccountChosenNode] = new JsonObject
            {
                ["enabled"] = true,
                ["expected"] = pattern,
            };
        }

        if (hasServer)
        {
            // 区服名在顶部完整显示，但 OCR 对字间空格 / 连字符写法不稳定：
            // 「B站-情意相投」可能读成「B 站—情意相投」甚至「B站一情意相投」。
            // 用「逐字 + \s* + 连字符宽容」的模式，别用死板的 Regex.Escape 整串锚定。
            result[ServerTargetNode] = new JsonObject
            {
                ["enabled"] = true,
                ["expected"] = ServerPattern(serverName, anchored: true),
            };
            Enable(result, ServerSwitchNode);
            Enable(result, ServerEnterNode);
            result[ServerListNode] = new JsonObject
            {
                ["enabled"] = true,
                ["expected"] = ServerPattern(serverName, anchored: false),
            };
        }

        return result;
    }

    /// <summary>
    /// 区服名匹配模式：逐字转义并允许字间空白；连字符允许半角/全角/破折号/被误认成「一」。
    /// <paramref name="anchored"/> 为 true 时首尾锚定（顶部当前区服必须是完整名字），
    /// false 时只做前缀（列表项后面可能还有角色名等其它文字）。
    /// </summary>
    private static string ServerPattern(string server, bool anchored)
    {
        var pattern = new StringBuilder("^");
        foreach (char c in server)
        {
            pattern.Append(c is '-' or '－' or '—' or 'ー' ? @"[\-－—ー一]?" : Regex.Escape(c.ToString()));
            pattern.Append(@"\s*");
        }

        if (anchored)
        {
            pattern.Append('$');
        }

        return pattern.ToString();
    }

    private static void Enable(JsonObject target, string node)
        => target[node] = new JsonObject { ["enabled"] = true };

    /// <summary>
    /// 生成账户名的模糊匹配模式：前 4 个字符做前缀、后 2 个字符做尾部，中间用 <c>.*</c>。
    /// 这样能容忍用户手填名与游戏昵称之间的个别字差异，同时避免匹配到完全无关的项。
    /// </summary>
    private static string FuzzyPattern(string name)
    {
        string head = name.Length <= 4 ? name : name[..4];
        string tail = name.Length <= 8 ? string.Empty : name[^2..];

        // 空格在 OCR 结果里可能出现也可能没有，统一放宽为 \s*
        string Escape(string text) => Regex.Escape(text).Replace("\\ ", "\\s*", StringComparison.Ordinal);

        return "^" + Escape(head) + (tail.Length > 0 ? ".*" + Escape(tail) : ".*");
    }
}
