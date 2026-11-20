namespace MaaYYS.Engine.Config;

/// <summary>
/// 账号名称的界面遮蔽：保留首尾各 2 个字符，中间按原长度换成圆点。
/// <para>
/// 只负责「怎么显示」，明文仍原样落盘；设置页的账号输入框失焦时用这套规则显示，
/// 聚焦时恢复明文。规则集中在这里是为了能单测，不把边界条件塞进事件处理里。
/// </para>
/// </summary>
public static class AccountSecretMask
{
    private const int Keep = 2;

    /// <summary>明文 → 遮蔽串。空值原样返回；长度不足 5 时首尾各留 1 个。</summary>
    public static string Apply(string? secret)
    {
        string text = secret ?? string.Empty;
        if (text.Length == 0)
        {
            return string.Empty;
        }

        if (text.Length < 5)
        {
            return text.Length == 1
                ? "•"
                : string.Concat(text[..1], new string('•', text.Length - 2), text[^1..]);
        }

        return string.Concat(text[..Keep], new string('•', text.Length - Keep * 2), text[^Keep..]);
    }
}
