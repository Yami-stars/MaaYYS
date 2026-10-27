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

    /// <summary>
    /// 界面动效（页签切换、任务链入场）开关，默认开。
    /// <para>
    /// 关掉之后界面**仍然是完整可用的**：动效只影响「变化的过程」，最终状态完全一致
    /// （下划线照样停在当前页签下，内容照样显示出来）。所以它是一条纯粹的偏好，不是降级路径。
    /// </para>
    /// <para>
    /// 系统设置里的「在 Windows 中显示动画」关掉时，即便这里是 true 也不播 —— 系统已经替用户
    /// 做过一次选择，应用不该越过它（判定在 App 层的 <c>UiMotion.Refresh</c>）。
    /// </para>
    /// </summary>
    [JsonPropertyName("animations")]
    public bool Animations { get; set; } = true;

    /// <summary>
    /// 界面语言（BCP-47，如 <c>zh-CN</c>）。空串表示「跟着系统走」——
    /// 不写死默认值，是为了让第一次打开的人在英文 Windows 上直接看到英文界面。
    /// 判定在 <c>Strings.Normalize</c>：不认识的代码回落简体中文，不会显示空白界面。
    /// </summary>
    [JsonPropertyName("language")]
    public string? Language { get; set; }

    public void Sanitize()
    {
        Theme = Normalize(Theme);
        Language = string.IsNullOrWhiteSpace(Language) ? null : Localization.Strings.Normalize(Language);
    }

    public void CopyFrom(AppearanceSettings? other)
    {
        if (other is null)
        {
            return;
        }

        Theme = other.Theme;
        Animations = other.Animations;
        Language = other.Language;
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
