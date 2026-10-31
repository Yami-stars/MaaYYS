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

    /// <summary>刷新日志：两段圆弧 + 折角箭头（P6.30 运行日志标题右侧那枚按钮）。</summary>
    public static Geometry Sync { get; } = Parse(
        "M3,6.1 A5.2,5.2 0 0 1 12.5,6.3 M12.5,6.3 V3.3 M12.5,6.3 H9.5 " +
        "M13,9.9 A5.2,5.2 0 0 1 3.5,9.7 M3.5,9.7 V12.7 M3.5,9.7 H6.5");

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

    /// <summary>复制：两个错开叠放的方框（拷贝）。</summary>
    public static Geometry Copy { get; } = Parse(
        "M3,3 H9 V9 H3 Z M6,6 H12 V12 H6 Z");

    /// <summary>重命名：铅笔。</summary>
    public static Geometry Pencil { get; } = Parse(
        "M11.4,3.6 L12.4,4.6 L6.1,10.9 L4.3,11.1 L4.5,9.3 Z M10.6,4.4 L11.6,5.4");

    /// <summary>删除：垃圾桶。</summary>
    public static Geometry Trash { get; } = Parse(
        "M3,4 H13 M5.5,4 V2.6 H10.5 V4 M4,4 V13 H12 V4 M6.5,6.6 V11 M9.5,6.6 V11");

    /// <summary>最小化：一条横线。</summary>
    public static Geometry Minimize { get; } = Parse("M3.6,8 H12.4");

    /// <summary>最大化：单个方框。</summary>
    public static Geometry Maximize { get; } = Parse("M3.8,3.8 H12.2 V12.2 H3.8 Z");

    /// <summary>还原：两个错开叠放的方框（最大化状态下使用）。</summary>
    public static Geometry Restore { get; } = Parse(
        "M5.6,5.6 H12.2 V12.2 H5.6 Z M3.8,10.4 V3.8 H10.4");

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
