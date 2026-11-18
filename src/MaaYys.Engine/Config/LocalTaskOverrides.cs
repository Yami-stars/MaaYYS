using System;
using System.Collections.Generic;

namespace MaaYys.Engine.Config;

/// <summary>
/// 本地任务定制层：对从 MXU 复制来的 <c>resource/tasks/*.json</c> 做少量覆盖。
/// <para>
/// 为什么放在代码里而不是直接改 json：<c>resource/</c> 整目录约 99MB、不入库（见 .gitignore），
/// 换环境重建资源后 json 改动会全部丢失；这里集中放「必须随代码交付」的定制，
/// 由 <see cref="InterfaceConfig.Load"/> 在合并完成后统一应用。
/// </para>
/// </summary>
public static class LocalTaskOverrides
{
    /// <summary>
    /// 非活动期隐藏的版本活动任务。活动期要恢复：删掉对应行、重新编译即可
    /// （任务内容本身仍在 resource/tasks/*.json 里维护）。
    /// </summary>
    public static readonly IReadOnlySet<string> HiddenTaskNames =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "活动爬塔-云华依言歌",   // 界面 label：活动爬塔-云华依言歌-神威破障
            "花车里程领取",
        };

    /// <summary>
    /// 任务显示名覆盖：去掉原资源 label / name 里写给开发者的括号说明。
    /// <list type="bullet">
    /// <item>肝绘卷(有风险,风险自付) → 肝绘卷（风险提示改由设置页红色大字承载，见 TasksView）；</item>
    /// <item>式神图鉴分享(仅限mumu模拟器可用) → 式神图鉴分享。</item>
    /// </list>
    /// 队列项无别名时也按此表取显示名（见 QueueItemViewModel.DisplayName），
    /// 因为部分任务的 name 本身就带括号后缀（式神图鉴分享就是这种）。
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> LabelOverrides =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["肝绘卷"] = "肝绘卷",
            ["式神图鉴分享(仅限mumu模拟器可用)"] = "式神图鉴分享",
        };

    /// <summary>把覆盖应用到合并后的任务列表（加载末尾调用一次）。</summary>
    internal static void ApplyTo(IEnumerable<TaskConfig> tasks)
    {
        foreach (TaskConfig task in tasks)
        {
            if (HiddenTaskNames.Contains(task.Name))
            {
                task.Hidden = true;
            }

            if (LabelOverrides.TryGetValue(task.Name, out string? label))
            {
                task.Label = label;
            }
        }
    }
}
