using System.Windows;

namespace MaaYys.App.Services;

/// <summary>
/// 引导锚点（P6.4 第四批）：给控件打一个名字，引导遮罩就照着它挖洞。
/// <para>
/// 用附加属性而不是 <c>x:Name</c> 或类型查找：名字会随重构改掉，
/// 按类型 / 下标找又会因为布局微调指错控件。一个显式标记读起来就是
/// 「这个控件在引导里有一段话要说」。
/// </para>
/// <para>
/// 用法：<c>guide:GuideAnchor.Id="QueueAdd"</c>，值与 <see cref="GuideStep.AnchorId"/> 对应。
/// 同一个 Id 允许标在多个控件上（例如任务链控件在主界面与任务页各有一份），
/// 遮罩取**当前可见的第一个**。
/// </para>
/// </summary>
public static class GuideAnchor
{
    public static readonly DependencyProperty IdProperty = DependencyProperty.RegisterAttached(
        "Id",
        typeof(string),
        typeof(GuideAnchor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static string? GetId(DependencyObject element)
        => element.GetValue(IdProperty) as string;

    public static void SetId(DependencyObject element, string? value)
        => element.SetValue(IdProperty, value);
}
