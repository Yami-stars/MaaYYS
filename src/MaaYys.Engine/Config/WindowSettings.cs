using System.Text.Json.Serialization;

namespace MaaYys.Engine.Config;

/// <summary>
/// 窗口与托盘设置（P6.4 第二批）：记忆窗口尺寸位置 + 关闭 / 最小化时的去向。
/// <para>
/// 关窗行为做成三档字符串（<c>ask</c> / <c>tray</c> / <c>exit</c>），不用两个布尔
/// （「关闭到托盘」+「最小化到托盘」）——那两个开关能组合出「关窗进托盘但不显示托盘图标」
/// 这种把人锁在门外的状态。这里 <see cref="ShowIcon"/> 是所有托盘行为的前置条件，
/// 关掉它时另外两项一律按「不生效」处理，界面也会如实说明。
/// </para>
/// <para>
/// 默认 <c>ask</c>：第一次点 × 时问一句，勾「记住我的选择」后就不再问。
/// 直接默认进托盘会让习惯用 × 退出的用户找不到退出路径；默认直接退出又让挂机用户
/// 误关掉一整晚的队列。问一次最不容易出事故。
/// </para>
/// </summary>
public sealed class TraySettings
{
    /// <summary>关窗行为的合法取值（与界面下拉一一对应）。</summary>
    public static readonly string[] CloseActions = ["ask", "tray", "exit"];

    /// <summary>是否显示托盘图标（关掉后，关窗/最小化都可能让程序彻底找不回来，故为其余托盘行为的前置）。</summary>
    [JsonPropertyName("show_icon")]
    public bool ShowIcon { get; set; } = true;

    /// <summary>点主窗口 × 时：ask（询问）/ tray（收进托盘继续跑）/ exit（直接退出）。</summary>
    [JsonPropertyName("close_action")]
    public string CloseAction { get; set; } = "ask";

    /// <summary>最小化时是否同时从任务栏收进托盘（默认不跟着变，避免用户按习惯找不着窗口）。</summary>
    [JsonPropertyName("minimize_to_tray")]
    public bool MinimizeToTray { get; set; }

    /// <summary>收进托盘时是否弹一次气泡提示（只在第一次，之后不再打扰）。</summary>
    [JsonPropertyName("show_balloon")]
    public bool ShowBalloon { get; set; } = true;

    /// <summary>托盘行为是否真正可用：没图标就等于没有入口，任何「进托盘」都不能执行。</summary>
    [JsonIgnore]
    public bool TrayUsable => ShowIcon;

    public void Sanitize()
    {
        CloseAction = Normalize(CloseAction);
        ShowBalloon = ShowBalloon && ShowIcon;
        MinimizeToTray = MinimizeToTray && ShowIcon;

        // 关掉托盘图标时，把「关闭进托盘」降级成询问——否则程序会关不掉
        if (!ShowIcon && string.Equals(CloseAction, "tray", StringComparison.Ordinal))
        {
            CloseAction = "ask";
        }
    }

    public void CopyFrom(TraySettings? other)
    {
        if (other is null)
        {
            return;
        }

        ShowIcon = other.ShowIcon;
        CloseAction = other.CloseAction;
        MinimizeToTray = other.MinimizeToTray;
        ShowBalloon = other.ShowBalloon;
    }

    /// <summary>把任意输入规整为合法取值（未知值回落 ask，不抛异常）。</summary>
    public static string Normalize(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            foreach (string action in CloseActions)
            {
                if (string.Equals(action, value.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return action;
                }
            }
        }

        return "ask";
    }
}

/// <summary>
/// 窗口位置与尺寸（P6.4 第二批）：下次启动回到上次的位置，而不是永远 1320×780 居中。
/// <para>
/// 只存「还原尺寸」（最大化时存的是还原后的矩形），因此「最大化退出 → 下次最大化启动」
/// 与「还原后位置没变」两件事互不干扰。
/// </para>
/// <para>
/// <see cref="Left"/> / <see cref="Top"/> 可空：空表示「还没记录过」，首次启动按居中处理。
/// 不能存 <c>NaN</c>——JSON 里 <c>NaN</c> 不是合法数字，读回来会整段解析失败。
/// </para>
/// <para>
/// 单位是**物理像素**（与 <c>WINDOWPLACEMENT</c>、显示器工作区同一坐标系），不是 WPF 的
/// 设备无关像素：窗口位置本来就是按物理像素摆放的，混两套单位会在 125%/150% 缩放屏上
/// 差出一个身位。代价是换到不同缩放的显示器后，窗口的「设备无关尺寸」会略有变化。
/// </para>
/// </summary>
public sealed class WindowSettings
{
    /// <summary>
    /// 窗口默认尺寸的「代」（P6.28）。
    /// <para>
    /// 记忆的宽高是绝对像素：程序把默认尺寸从 1320×780 改到 800×600 之后，
    /// 老记忆会把窗口重新撑回旧的大家伙——用户看到的现象就是「改小的默认值根本没生效」。
    /// 因此每次调整默认尺寸就把这个数 +1，旧记忆自动作废，回到「居中 + XAML 默认尺寸」。
    /// </para>
    /// </summary>
    public const int CurrentLayoutEpoch = 2;

    /// <summary>存下来的宽高下限（仅用于挡住 0 / 负数这类垃圾值，真正的可用下限由摆放逻辑按 DPI 换算）。</summary>
    public const double SanityMinSize = 320;

    public const double SanityMaxSize = 16000;

    /// <summary>窗口宽度（**物理像素**）。</summary>
    [JsonPropertyName("width")]
    public double Width { get; set; } = 1320;

    /// <summary>窗口高度。</summary>
    [JsonPropertyName("height")]
    public double Height { get; set; } = 780;

    /// <summary>窗口左上角 X（空 = 未记录）。</summary>
    [JsonPropertyName("left")]
    public double? Left { get; set; }

    /// <summary>窗口左上角 Y（空 = 未记录）。</summary>
    [JsonPropertyName("top")]
    public double? Top { get; set; }

    /// <summary>退出时是否为最大化状态。</summary>
    [JsonPropertyName("maximized")]
    public bool Maximized { get; set; }

    /// <summary>写下这条记忆时的默认尺寸代（见 <see cref="CurrentLayoutEpoch"/>）。</summary>
    [JsonPropertyName("layout_epoch")]
    public int LayoutEpoch { get; set; }

    /// <summary>是否已记录过位置（决定启动时是居中还是按记忆摆放）。</summary>
    /// <remarks>默认尺寸换代后旧记忆一律作废，否则改小的默认值会被老尺寸盖掉。</remarks>
    [JsonIgnore]
    public bool HasPosition => Left.HasValue && Top.HasValue && LayoutEpoch == CurrentLayoutEpoch;

    public void Sanitize()
    {
        Width = ClampOr(Width, SanityMinSize, SanityMaxSize, 1320);
        Height = ClampOr(Height, SanityMinSize, SanityMaxSize, 780);

        // 明显越界的坐标直接丢弃（手改配置 / 显示器换了之后留下的垃圾值）
        Left = Left is { } left && left > -32000 && left < 32000 ? left : null;
        Top = Top is { } top && top > -32000 && top < 32000 ? top : null;
        if (!HasPosition)
        {
            Left = null;
            Top = null;
        }
    }

    public void CopyFrom(WindowSettings? other)
    {
        if (other is null)
        {
            return;
        }

        Width = other.Width;
        Height = other.Height;
        Left = other.Left;
        Top = other.Top;
        Maximized = other.Maximized;
        LayoutEpoch = other.LayoutEpoch;
    }

    /// <summary>记录一次窗口几何（要求值来自真实的还原矩形，不是最大化后的外框）。</summary>
    public void Remember(double left, double top, double width, double height, bool maximized)
    {
        Width = ClampOr(width, SanityMinSize, SanityMaxSize, 1320);
        Height = ClampOr(height, SanityMinSize, SanityMaxSize, 780);
        Left = double.IsFinite(left) && left > -32000 && left < 32000 ? left : null;
        Top = double.IsFinite(top) && top > -32000 && top < 32000 ? top : null;
        Maximized = maximized;
        LayoutEpoch = CurrentLayoutEpoch;
    }

    /// <summary>清空记忆（下次启动回到默认尺寸并居中）。</summary>
    public void Reset()
    {
        Width = 1320;
        Height = 780;
        Left = null;
        Top = null;
        Maximized = false;
        LayoutEpoch = CurrentLayoutEpoch;
    }

    private static double ClampOr(double value, double min, double max, double fallback)
    {
        if (!double.IsFinite(value))
        {
            return fallback;
        }

        return Math.Clamp(value, min, max);
    }
}
