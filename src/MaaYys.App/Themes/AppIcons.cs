using System.Windows.Media;

namespace MaaYys.App.Themes;

/// <summary>
/// 矢量图标（P6.4 第三批）：顶栏页签、设置 / 小工具二级导航、任务卡按钮上的图标。
/// <para>
/// 此前这些位置用的是字符（<c>▶ ❐ ⚒ ⚙ ⇄ ⏱ ☰ ℹ ⚡</c>）与 emoji（<c>🔔 🌐 📢 🔄</c>）。
/// 字符受字体影响 —— 换台机器可能变成方框，字号一大还会被当成正文参与换行；
/// emoji 在暗色界面里是彩色的，与旁边单色文字不是一个体系。换成 PathGeometry 后，
/// 全部落在同一个 16×16 坐标空间里，明暗主题下变的只有描边颜色。
/// </para>
/// <para>
/// 为什么几何数据写在代码里而不是资源字典：<c>NavigationItem</c> 由 ViewModel 构造，
/// 放资源字典就得在 VM 里查 <c>Application.Current.Resources</c>（设计期与单测下拿不到，
/// 还要为每个使用点配转换器）。写在代码里则进程任何时刻都能取到，且类型本身就是
/// <see cref="Geometry"/>，XAML 里直接 <c>Data="{Binding Icon}"</c>。
/// </para>
/// </summary>
public static class AppIcons
{
    /// <summary>一键长草：三角形（「开跑」）。</summary>
    public static Geometry Play { get; } = Parse("M4.6,2.6 L12.8,8 L4.6,13.4 Z");

    /// <summary>多实例：两个错开叠放的方框（多开）。</summary>
    public static Geometry Layers { get; } = Parse("M2.6,2.6 H9.8 V9.8 H2.6 Z M6.2,6.2 H13.4 V13.4 H6.2 Z");

    /// <summary>小工具：2×2 的四个工具格。</summary>
    public static Geometry Tools { get; } = Parse(
        "M3,3 H6.4 V6.4 H3 Z M9.6,3 H13 V6.4 H9.6 Z M3,9.6 H6.4 V13 H3 Z M9.6,9.6 H13 V13 H9.6 Z");

    /// <summary>设置 / 任务行齿轮：圆环 + 八个齿。</summary>
    public static Geometry Gear { get; } = Parse(
        "M2.7,8 A5.3,5.3 0 1 1 13.3,8 A5.3,5.3 0 1 1 2.7,8 " +
        "M6.3,8 A1.7,1.7 0 1 1 9.7,8 A1.7,1.7 0 1 1 6.3,8 " +
        "M8,2.7 V0.9 M8,13.3 V15.1 M2.7,8 H0.9 M13.3,8 H15.1 " +
        "M11.75,4.25 L13,3 M4.25,11.75 L3,13 M11.75,11.75 L13,13 M4.25,4.25 L3,3");

    /// <summary>外观：水滴（配色）。</summary>
    public static Geometry Palette { get; } = Parse(
        "M8,2.3 C6.3,5.2 3.4,7.3 3.4,9.9 A4.6,4.6 0 0 0 12.6,9.9 C12.6,7.3 9.7,5.2 8,2.3 Z");

    /// <summary>窗口：外框 + 标题栏分隔线。</summary>
    public static Geometry Window { get; } = Parse("M2.6,3.4 H13.4 V12.6 H2.6 Z M2.6,6.4 H13.4");

    /// <summary>连接 / 设备探测：两个反向箭头（⇄）。</summary>
    public static Geometry Swap { get; } = Parse(
        "M2.6,6.2 H11.4 M9.2,4 L11.4,6.2 L9.2,8.4 M13.4,9.8 H4.6 M6.8,7.6 L4.6,9.8 L6.8,12");

    /// <summary>启动：电源符号（顶部开口的圆环 + 竖线）。</summary>
    public static Geometry Power { get; } = Parse("M10.6,4 A5.2,5.2 0 1 1 5.4,4 M8,2.4 V7.4");

    /// <summary>运行：闪电。</summary>
    public static Geometry Bolt { get; } = Parse("M9.7,1.9 L4.3,9.3 H7.9 L7,14.1 L12.4,6.5 H8.7 Z");

    /// <summary>通知：铃铛。</summary>
    public static Geometry Bell { get; } = Parse(
        "M4.2,11.7 V9.4 A3.8,3.8 0 0 1 11.8,9.4 V11.7 " +
        "M2.8,13.4 H13.2 M2.8,13.4 L4.2,11.7 M13.2,13.4 L11.8,11.7 " +
        "M6.5,13.6 A1.7,1.7 0 0 0 9.5,13.6");

    /// <summary>更新：下载箭头（更新就是「拉一个新版本下来」）。</summary>
    public static Geometry Refresh { get; } = Parse("M8,2.4 V10.2 M5,7.2 L8,10.2 L11,7.2 M3,12.6 H13");

    /// <summary>远程控制：地球（外部接入）。</summary>
    public static Geometry Globe { get; } = Parse(
        "M2.7,8 A5.3,5.3 0 1 1 13.3,8 A5.3,5.3 0 1 1 2.7,8 M2.7,8 H13.3 " +
        "M8,2.7 C10.7,4.7 10.7,11.3 8,13.3 C5.3,11.3 5.3,4.7 8,2.7");

    /// <summary>公告：喇叭。</summary>
    public static Geometry Megaphone { get; } = Parse(
        "M2.6,6.6 V9.6 L5.8,10.6 L11,14 V2 L5.8,5.4 Z M12.6,6.2 V9.8");

    /// <summary>日志与缓存：三行文本。</summary>
    public static Geometry Lines { get; } = Parse("M3,4.4 H13 M3,8 H13 M3,11.6 H8.6");

    /// <summary>定时任务：时钟。</summary>
    public static Geometry Clock { get; } = Parse(
        "M2.7,8 A5.3,5.3 0 1 1 13.3,8 A5.3,5.3 0 1 1 2.7,8 M8,4.4 V8.2 L10.7,10.3");

    /// <summary>关于：信息。</summary>
    public static Geometry Info { get; } = Parse(
        "M2.7,8 A5.3,5.3 0 1 1 13.3,8 A5.3,5.3 0 1 1 2.7,8 M8,7.2 V11.4 M8,4.6 V5.4");

    /// <summary>添加：加号。</summary>
    public static Geometry Plus { get; } = Parse("M8,3.2 V12.8 M3.2,8 H12.8");

    /// <summary>添加任务（P6.19）：圆圈里一个加号 —— 任务卡底部那格按钮，和全选/清空并排，
    /// 光一根加号会被当成「放大」或「新建」，套个圈才读得出是「加一项」。</summary>
    public static Geometry PlusCircle { get; } = Parse(
        "M2.8,8 A5.2,5.2 0 1 1 13.2,8 A5.2,5.2 0 1 1 2.8,8 M8,5.4 V10.6 M5.4,8 H10.6");

    /// <summary>新手引导：指南针（「带你走一遍」）。</summary>
    public static Geometry Compass { get; } = Parse(
        "M2.7,8 A5.3,5.3 0 1 1 13.3,8 A5.3,5.3 0 1 1 2.7,8 " +
        "M10.4,5.6 L6.9,6.9 L5.6,10.4 L9.1,9.1 Z");

    /// <summary>关闭：叉号。</summary>
    public static Geometry Close { get; } = Parse("M4.2,4.2 L11.8,11.8 M11.8,4.2 L4.2,11.8");

    // ---- 任务行图标（P6.35）：MAA 任务列表上那四枚按钮用的其实是 Material Design Icons
    //      的 outline 系列（双框复制 / 方框内铅笔 / 带盖垃圾桶 / 宽齿齿轮），不是 Fluent 那套 ——
    //      照 MAA 的观感对过形状后按 MDI 的几何重画。这几个都是「填充路径」，
    //      引用处的 Path 要写 Fill，写 Stroke 只会得到一条空心轮廓。

    /// <summary>复制：两个叠放方框（MAA 任务行同款）。</summary>
    public static Geometry MdiCopy { get; } = ParseFill(
        "M19,21H8V7H19M19,5H8A2,2 0 0,0 6,7V21A2,2 0 0,0 8,23H19A2,2 0 0,0 21,21V7A2,2 0 0,0 " +
        "19,5M16,1H4A2,2 0 0,0 2,3V17H4V3H16V1Z");

    /// <summary>重命名：方框内一支铅笔。</summary>
    public static Geometry MdiEdit { get; } = ParseFill(
        "M5,3C3.89,3 3,3.89 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 " +
        "21,19V12H19V19H5V5H12V3H5M17.78,4C17.61,4 17.43,4.07 " +
        "17.3,4.2L16.08,5.41L18.58,7.91L19.8,6.7C20.06,6.44 20.06,6 " +
        "19.8,5.75L18.25,4.2C18.12,4.07 17.95,4 " +
        "17.78,4M15.37,6.12L8,13.5V16H10.5L17.87,8.62L15.37,6.12Z");

    /// <summary>删除：带盖垃圾桶，桶身两道竖线（MAA 任务行同款）。</summary>
    public static Geometry MdiTrash { get; } = ParseFill(
        "M9,3V4H4V6H5V19A2,2 0 0,0 7,21H17A2,2 0 0,0 19,19V6H20V4H15V3H9M7,6H17V19H7V6M9,8V17H11V8H9M13,8V17H15V8H13Z");

    /// <summary>齿轮：宽齿圆环（MAA 任务行同款）。</summary>
    public static Geometry MdiGear { get; } = ParseFill(
        "M12,8A4,4 0 0,1 16,12A4,4 0 0,1 12,16A4,4 0 0,1 8,12A4,4 0 0,1 12,8M12,10A2,2 0 0,0 " +
        "10,12A2,2 0 0,0 12,14A2,2 0 0,0 14,12A2,2 0 0,0 12,10M10,22C9.75,22 9.54,21.82 " +
        "9.5,21.58L9.13,18.93C8.5,18.68 7.96,18.34 7.44,17.94L4.95,18.95C4.73,19.03 4.46,18.95 " +
        "4.34,18.73L2.34,15.27C2.21,15.05 2.27,14.78 " +
        "2.46,14.63L4.57,12.97L4.5,12L4.57,11L2.46,9.37C2.27,9.22 2.21,8.95 " +
        "2.34,8.73L4.34,5.27C4.46,5.05 4.73,4.96 4.95,5.05L7.44,6.05C7.96,5.66 8.5,5.32 " +
        "9.13,5.07L9.5,2.42C9.54,2.18 9.75,2 10,2H14C14.25,2 14.46,2.18 " +
        "14.5,2.42L14.87,5.07C15.5,5.32 16.04,5.66 16.56,6.05L19.05,5.05C19.27,4.96 19.54,5.05 " +
        "19.66,5.27L21.66,8.73C21.79,8.95 21.73,9.22 " +
        "21.54,9.37L19.43,11L19.5,12L19.43,13L21.54,14.63C21.73,14.78 21.79,15.05 " +
        "21.66,15.27L19.66,18.73C19.54,18.95 19.27,19.04 19.05,18.95L16.56,17.95C16.04,18.34 " +
        "15.5,18.68 14.87,18.93L14.5,21.58C14.46,21.82 14.25,22 " +
        "14,22H10M11.25,4L10.88,6.61C9.68,6.86 8.62,7.5 " +
        "7.85,8.39L5.44,7.35L4.69,8.65L6.8,10.2C6.4,11.37 6.4,12.64 " +
        "6.8,13.8L4.68,15.36L5.43,16.66L7.86,15.62C8.63,16.5 9.68,17.14 " +
        "10.87,17.38L11.24,20H12.76L13.13,17.39C14.32,17.14 15.37,16.5 " +
        "16.14,15.62L18.57,16.66L19.32,15.36L17.2,13.81C17.6,12.64 17.6,11.37 " +
        "17.2,10.2L19.31,8.65L18.56,7.35L16.15,8.39C15.38,7.5 14.32,6.86 " +
        "13.12,6.62L12.75,4H11.25Z");

    /// <summary>
    /// 齿轮（实心版，P6.36）：只用在「这一行正被打开设置」的时候 ——
    /// 参考图里选中任务的齿轮是整颗实心蓝，和平时那枚描边齿轮是同一个符号的两种写法，
    /// 所以形状沿用 MDI cog（实心 + 中心孔），不做另一套造型。
    /// </summary>
    public static Geometry MdiCog { get; } = ParseFill(
        "M12,15.5A3.5,3.5 0 0,1 8.5,12A3.5,3.5 0 0,1 12,8.5A3.5,3.5 0 0,1 15.5,12A3.5,3.5 0 0,1 " +
        "12,15.5M19.43,12.97C19.47,12.65 19.5,12.33 19.5,12C19.5,11.67 19.47,11.34 19.43,11L21.54,9.37C21.73,9.22 " +
        "21.78,8.95 21.66,8.73L19.66,5.27C19.54,5.05 19.27,4.96 19.05,5.05L16.56,6.05C16.04,5.66 15.5,5.32 " +
        "14.87,5.07L14.5,2.42C14.46,2.18 14.25,2 14,2H10C9.75,2 9.54,2.18 9.5,2.42L9.13,5.07C8.5,5.32 7.96,5.66 " +
        "7.44,6.05L4.95,5.05C4.73,4.96 4.46,5.05 4.34,5.27L2.34,8.73C2.21,8.95 2.27,9.22 2.46,9.37L4.57,11C4.53,11.34 " +
        "4.5,11.67 4.5,12C4.5,12.33 4.53,12.65 4.57,12.97L2.46,14.63C2.27,14.78 2.21,15.05 2.34,15.27L4.34,18.73C4.46,18.95 " +
        "4.73,19.03 4.95,18.95L7.44,17.94C7.96,18.34 8.5,18.68 9.13,18.93L9.5,21.58C9.54,21.82 9.75,22 10,22H14C14.25,22 " +
        "14.46,21.82 14.5,21.58L14.87,18.93C15.5,18.68 16.04,18.34 16.56,17.94L19.05,18.95C19.27,19.03 19.54,18.95 " +
        "19.66,18.73L21.66,15.27C21.78,15.05 21.73,14.78 21.54,14.63L19.43,12.97Z");

    /// <summary>最小化：一条横线。</summary>
    public static Geometry Minimize { get; } = Parse("M3.6,8 H12.4");

    /// <summary>最大化：单个方框。</summary>
    public static Geometry Maximize { get; } = Parse("M3.8,3.8 H12.2 V12.2 H3.8 Z");

    /// <summary>还原：两个错开叠放的方框（最大化状态下使用）。</summary>
    public static Geometry Restore { get; } = Parse(
        "M5.6,5.6 H12.2 V12.2 H5.6 Z M3.8,10.4 V3.8 H10.4");

    /// <summary>
    /// 解析「填充型」路径并冻结。SVG 的默认填充规则是 nonzero，而 WPF 的解析器默认 even-odd ——
    /// 齿轮中间的孔、垃圾桶内壁这类镂空在 even-odd 下会翻过来（实心变空、空变实心），必须显式指定。
    /// </summary>
    private static Geometry ParseFill(string path)
    {
        PathGeometry source = Geometry.Parse(path).GetFlattenedPathGeometry();
        var filled = new PathGeometry(source.Figures, FillRule.Nonzero, source.Transform);
        filled.Freeze();
        return filled;
    }

    /// <summary>
    /// 解析路径并冻结：图标要在多处共用同一个实例，冻结后可避免被某处的动画/绑定误改。
    /// </summary>
    private static Geometry Parse(string path)
    {
        Geometry geometry = Geometry.Parse(path);
        if (geometry.CanFreeze)
        {
            geometry.Freeze();
        }

        return geometry;
    }
}
