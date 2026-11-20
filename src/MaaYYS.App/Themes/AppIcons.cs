using System.Windows.Media;

namespace MaaYYS.App.Themes;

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

    // ---- 任务行图标（P6.36 起改成「描边」画法）：
    //      原来是 MDI 的填充轮廓（2/24 的笔画），在 125% 缩放下渲染出来的线明显比参考图粗。
    //      这里改成纯 Stroke 的几何：笔画粗细由引用处的 StrokeThickness 直接给（DIP），
    //      想要多细就多细，也不再受「填充形状抗锯齿外扩」的影响。
    //      复制 / 重命名 / 删除用 Lucide 的线条几何（同一套 24 网格，观感与参考图一致），
    //      齿轮按 8 齿自己算出来 —— 描边版和实心版共用同一条外轮廓，切换时形状不跳。

    /// <summary>复制：两个叠放的圆角方框（前一张压在右下，后一张露出左上两条边）。</summary>
    public static Geometry RowCopy { get; } = Parse(
        "M11,9.2 H18.8 A1.8,1.8 0 0 1 20.6,11 V18.8 A1.8,1.8 0 0 1 18.8,20.6 H11 " +
        "A1.8,1.8 0 0 1 9.2,18.8 V11 A1.8,1.8 0 0 1 11,9.2 Z " +
        "M6.8,15.6 H5.2 A1.8,1.8 0 0 1 3.4,13.8 V5.2 A1.8,1.8 0 0 1 5.2,3.4 H13.8 " +
        "A1.8,1.8 0 0 1 15.6,5.2 V6.8");

    /// <summary>重命名：方框内一支铅笔。</summary>
    public static Geometry RowEdit { get; } = Parse(
        "M12,3 H5 A2,2 0 0 0 3,5 V19 A2,2 0 0 0 5,21 H19 A2,2 0 0 0 21,19 V12 " +
        "M18.4,2.6 A2.12,2.12 0 1 1 21.4,5.6 L12,15 L8,16 L9,12 Z");

    /// <summary>删除：带盖垃圾桶，桶身两道竖线。</summary>
    public static Geometry RowTrash { get; } = Parse(
        "M3,6 H21 M19,6 V20 A2,2 0 0 1 17,22 H7 A2,2 0 0 1 5,20 V6 " +
        "M8,6 V4 A2,2 0 0 1 10,2 H14 A2,2 0 0 1 16,4 V6 M10,11 V17 M14,11 V17");

    /// <summary>齿轮（描边版）：8 齿 + 中心孔，两条闭合子路径，引用处只给 Stroke 不给 Fill。</summary>
    public static Geometry RowGear { get; } = Parse(
        "M9.78,4.0 L10.01,2.2 L13.99,2.2 L14.22,4.0 A8.3,8.3 0 0 1 16.09,4.78 L17.52,3.66 " +
        "L20.34,6.48 L19.22,7.91 A8.3,8.3 0 0 1 20.0,9.78 L21.8,10.01 L21.8,13.99 L20.0,14.22 " +
        "A8.3,8.3 0 0 1 19.22,16.09 L20.34,17.52 L17.52,20.34 L16.09,19.22 A8.3,8.3 0 0 1 " +
        "14.22,20.0 L13.99,21.8 L10.01,21.8 L9.78,20.0 A8.3,8.3 0 0 1 7.91,19.22 L6.48,20.34 " +
        "L3.66,17.52 L4.78,16.09 A8.3,8.3 0 0 1 4.0,14.22 L2.2,13.99 L2.2,10.01 L4.0,9.78 " +
        "A8.3,8.3 0 0 1 4.78,7.91 L3.66,6.48 L6.48,3.66 L7.91,4.78 A8.3,8.3 0 0 1 9.78,4.0 Z " +
        "M12,8.8 A3.2,3.2 0 1 1 12,15.2 A3.2,3.2 0 1 1 12,8.8 Z");

    /// <summary>
    /// 齿轮（实心版）：外轮廓与 <see cref="RowGear"/> 完全相同，中心孔反向绕一遍 ——
    /// 用 Nonzero 填充规则时反绕的孔才会真的空出来（这条几何是要 Fill 的，不是 Stroke）。
    /// </summary>
    public static Geometry RowGearFilled { get; } = ParseFill(
        "M9.78,4.0 L10.01,2.2 L13.99,2.2 L14.22,4.0 A8.3,8.3 0 0 1 16.09,4.78 L17.52,3.66 " +
        "L20.34,6.48 L19.22,7.91 A8.3,8.3 0 0 1 20.0,9.78 L21.8,10.01 L21.8,13.99 L20.0,14.22 " +
        "A8.3,8.3 0 0 1 19.22,16.09 L20.34,17.52 L17.52,20.34 L16.09,19.22 A8.3,8.3 0 0 1 " +
        "14.22,20.0 L13.99,21.8 L10.01,21.8 L9.78,20.0 A8.3,8.3 0 0 1 7.91,19.22 L6.48,20.34 " +
        "L3.66,17.52 L4.78,16.09 A8.3,8.3 0 0 1 4.0,14.22 L2.2,13.99 L2.2,10.01 L4.0,9.78 " +
        "A8.3,8.3 0 0 1 4.78,7.91 L3.66,6.48 L6.48,3.66 L7.91,4.78 A8.3,8.3 0 0 1 9.78,4.0 Z " +
        "M12,8.8 A3.2,3.2 0 1 0 12,15.2 A3.2,3.2 0 1 0 12,8.8 Z");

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
