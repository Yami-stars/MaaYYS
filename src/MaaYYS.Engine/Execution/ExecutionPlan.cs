using System.Text.Json;
using System.Text.Json.Nodes;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;

namespace MaaYYS.Engine.Execution;

/// <summary>
/// 把配置组的任务队列编译成 <see cref="ExecutionItem"/> 列表（任务级选项 + 全局选项合并）。
/// <para>
/// 抽到引擎层的原因：投递契约（entry 名 + <c>pipeline_override</c>）属于引擎职责，
/// 界面只负责展示；这样执行项构造也能被单测覆盖，不必启动 WPF。
/// </para>
/// </summary>
public static class ExecutionPlan
{
    /// <summary>按队列顺序批量编译。</summary>
    /// <param name="extraOverrides">
    /// 任务名 → 额外 override（如账号/区服这类运行期私有数据）。合并到该任务的
    /// <c>pipeline_override</c> 之上，字段级覆盖已有值。
    /// </param>
    /// <param name="controllerName">
    /// 当前控制器名（interface.json controller[].name，如 <c>Win32</c> / <c>Android</c>）。
    /// 用来拦住清单里声明了 controller 却与本机不符的任务：这类任务投递出去必然失败
    /// （典型是「网易大神签到」在桌面版用 StartApp 拉 Android 包名），提前标成跳过原因，
    /// 日志给一句人话而不是框架冷冰冰的「任务失败」。
    /// </param>
    public static List<ExecutionItem> Build(
        InterfaceConfig config,
        IEnumerable<TaskSelection> tasks,
        IReadOnlyDictionary<string, string>? globalOptions = null,
        IReadOnlyDictionary<string, JsonObject>? extraOverrides = null,
        string? controllerName = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(tasks);

        List<ExecutionItem> items = [];
        foreach (TaskSelection task in tasks)
        {
            // 隐藏的版本活动任务不参与执行 —— 与「添加任务」目录 / 队列的过滤口径一致，
            // 保证 Queue 下标与 items 下标严格对齐（RunSingle 按 Queue 下标取项）。
            if (config.IsHidden(task.Name))
            {
                continue;
            }

            items.Add(BuildItem(config, task, globalOptions, extraOverrides, controllerName));
        }

        return items;
    }

    /// <summary>
    /// 编译单个队列项。清单里找不到对应任务、或选项编译失败时，
    /// <see cref="ExecutionItem.PipelineOverride"/> 为 null（用清单里的默认 pipeline 投递）。
    /// <para>
    /// 队列里存的是 <see cref="TaskConfig.Name"/>（界面展示 / 配置键），投递给 MaaFramework 的
    /// 必须是 <see cref="TaskConfig.Entry"/>（pipeline 入口节点名）。上游 21 个任务两者不同，
    /// 例如「打开游戏」的入口是「启动游戏」——用 name 投递会让框架找不到节点并立即失败。
    /// 找不到 definition 或 entry 为空时才回落到 task.Name。
    /// </para>
    /// </summary>
    public static ExecutionItem BuildItem(
        InterfaceConfig config,
        TaskSelection task,
        IReadOnlyDictionary<string, string>? globalOptions = null,
        IReadOnlyDictionary<string, JsonObject>? extraOverrides = null,
        string? controllerName = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(task);

        TaskConfig? definition = config.MergedTasks.FirstOrDefault(
            t => string.Equals(t.Name, task.Name, StringComparison.Ordinal));

        string? overrideJson = null;
        if (definition is not null)
        {
            try
            {
                JsonObject node = TaskOptions.CompileNode(config, definition, task.Options, globalOptions, out _);
                if (extraOverrides is not null && extraOverrides.TryGetValue(definition.Name, out JsonObject? extra))
                {
                    MergeJson(node, extra);
                }

                overrideJson = TaskOptions.ToJson(node);
            }
            catch (JsonException)
            {
                overrideJson = null;
            }
        }

        string entry = definition is not null && !string.IsNullOrWhiteSpace(definition.Entry)
            ? definition.Entry
            : task.Name;

        string? skipReason = definition is not null && !InterfaceConfig.SupportsController(definition, controllerName)
            ? Strings.T("Code.ExecutionPlan.001", "当前控制器不支持该任务，已跳过")
            : null;

        return new ExecutionItem(task.Id, entry, overrideJson, task.DisplayName, task.Enabled, skipReason);
    }

    /// <summary>对象递归合并字段，其它类型整体替换（与 TaskOptions 的合并语义一致）。</summary>
    private static void MergeJson(JsonObject target, JsonObject source)
    {
        foreach ((string key, JsonNode? value) in source)
        {
            if (value is JsonObject sourceChild
                && target[key] is JsonObject targetChild)
            {
                MergeJson(targetChild, sourceChild);
                continue;
            }

            target[key] = value?.DeepClone();
        }
    }
}
