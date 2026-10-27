using System.Text.Json.Serialization;

namespace MaaYys.Engine.Config;

/// <summary>
/// 外观设置（P6.4）：主题偏好。
/// <para>
/// 只有三档而不是「暗色开关 + 跟随系统开关」两个布尔：两个布尔会组合出
/// 「开了跟随系统又手动选了明色」这种自相矛盾的状态，用户无法判断哪个生效。
/// 三档互斥，界面上一目了然。
/// </para>
/// </summary>
public sealed class AppearanceSettings
{
    /// <summary>合法的主题取值（与界面下拉一一对应）。</summary>
    public static readonly string[] ThemeModes = ["dark", "light", "system"];

    /// <summary>
    /// 主题：<c>dark</c> / <c>light</c> / <c>system</c>。
    /// 默认暗色 —— 与 P2.1 以来一直呈现的观感一致，老用户升级后界面不会突然变白。
    /// </summary>
    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "dark";

    public void Sanitize()
    {
        Theme = Normalize(Theme);
    }

    public void CopyFrom(AppearanceSettings? other)
    {
        if (other is null)
        {
            return;
        }

        Theme = other.Theme;
    }

    /// <summary>把任意输入规整为合法取值（未知值回落 dark，不抛异常）。</summary>
    public static string Normalize(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            foreach (string mode in ThemeModes)
            {
                if (string.Equals(mode, value.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return mode;
                }
            }
        }

        return "dark";
    }
}
