using MaaYys.Engine.Localization;

namespace MaaYys.App.Services;

/// <summary>
/// 引导里的一步：高亮哪个控件、说什么、需不需要先切页。
/// <paramref name="Page"/> 为空表示不切页（当前页就能看到目标）。
/// </summary>
public sealed record GuideStep(string AnchorId, string Title, string Body, string? Page = null);

/// <summary>
/// 新手引导的分步内容（P6.4 第四批），对标 MAA 的 <c>Guide.StepIndex</c>。
/// <para>
/// 只有三步，且刻意都落在「把程序跑起来」这条主线上：连上游戏 → 加任务 → 开跑。
/// 引导不是说明书，超过这个长度用户就开始无脑点「下一步」，
/// 真正需要长说明的东西放在设置页对应分类里（那里用户是带着问题来的）。
/// </para>
/// <para>
/// 改文案或增删步骤时把 <see cref="GuideSettings.CurrentVersion"/> 加一，
/// 没看过的人会看新版，看过的人不会被再叫回来。
/// </para>
/// </summary>
public static class GuideTour
{
    public static IReadOnlyList<GuideStep> Steps { get; } =
    [
        new GuideStep(
            "TopTabs",
            Strings.T("Code.GuideTour.001", "四个页签，各管一件事"),
            Strings.T("Code.GuideTour.002", "「一键长草」是日常用的：左边排任务顺序、右边调参数；「多实例」管设备与多开；")
            + Strings.T("Code.GuideTour.003", "「小工具」放定时任务和运行日志；程序自身的行为（关窗之后去哪、明暗、通知）都在「设置」里改。")),

        new GuideStep(
            "QueueAdd",
            Strings.T("Code.GuideTour.004", "往队列里加任务"),
            Strings.T("Code.GuideTour.005", "按「＋」从资源里挑任务加进来，从上到下的顺序就是执行顺序，可以直接拖动调整。")
            + Strings.T("Code.GuideTour.006", "每行右边的齿轮是这个任务单独的参数，改完只影响这一行。"),
            "一键长草"),

        new GuideStep(
            "RunQueue",
            Strings.T("Code.GuideTour.007", "点 Link Start 开跑"),
            Strings.T("Code.GuideTour.008", "按队列顺序执行所有勾选的任务。跑起来后这里变成「暂停 / 继续」和「停止」；")
            + Strings.T("Code.GuideTour.009", "运行中改队列会在当前任务结束后才生效，不会打断正在跑的那一步。"),
            "一键长草"),

    ];
}
