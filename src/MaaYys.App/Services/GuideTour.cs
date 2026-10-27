namespace MaaYys.App.Services;

/// <summary>
/// 引导里的一步：高亮哪个控件、说什么、需不需要先切页。
/// <paramref name="Page"/> 为空表示不切页（当前页就能看到目标）。
/// </summary>
public sealed record GuideStep(string AnchorId, string Title, string Body, string? Page = null);

/// <summary>
/// 新手引导的分步内容（P6.4 第四批），对标 MAA 的 <c>Guide.StepIndex</c>。
/// <para>
/// 只有五步，且刻意都落在「把程序跑起来」这条主线上：连上游戏 → 加任务 → 开跑。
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
            "四个页签，各管一件事",
            "「一键长草」是日常用的：左边排任务顺序、右边调参数；「多实例」管设备与多开；"
            + "「小工具」放定时任务和运行日志；程序自身的行为（关窗之后去哪、明暗、通知）都在「设置」里改。"),

        new GuideStep(
            "InstancePicker",
            "先把游戏窗口连上",
            "这里选要操作的实例，连上之后任务才跑得起来。连不上时去「多实例」页核对窗口标题与截图方式——"
            + "绝大多数连不上都是这两项没对上，而不是程序坏了。"),

        new GuideStep(
            "QueueAdd",
            "往队列里加任务",
            "按「＋」从资源里挑任务加进来，从上到下的顺序就是执行顺序，可以直接拖动调整。"
            + "每行右边的齿轮是这个任务单独的参数，改完只影响这一行。",
            "一键长草"),

        new GuideStep(
            "RunQueue",
            "点 Link Start 开跑",
            "按队列顺序执行所有勾选的任务。跑起来后这里变成「暂停 / 继续」和「停止」；"
            + "运行中改队列会在当前任务结束后才生效，不会打断正在跑的那一步。",
            "一键长草"),

        new GuideStep(
            "ThemeButton",
            "剩下的都在设置里",
            "关窗口是收进托盘还是直接退出、界面明暗、定时与通知，都在「设置」。"
            + "顶栏这个按钮随时切主题；这份说明想再看一遍，去「设置 → 引导」点「重新开始」。"),
    ];
}
