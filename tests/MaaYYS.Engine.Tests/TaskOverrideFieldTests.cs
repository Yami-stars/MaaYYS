using System.Text.Json;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// 资源级回归：<c>tasks/*.json</c> 的 <c>pipeline_override</c> 必须使用协议字段名。
/// <para>
/// 背景：曾有 11 个任务文件把 <c>enabled</c> 写成 <c>enable</c>。框架对 pipeline 的未知字段
/// 是静默丢弃，不报错也不告警，导致「任务失败后重启游戏」「商店购买」「自动御魂开关」等
/// 选项看似能选、实际完全不影响投递的 pipeline_override。
/// </para>
/// </summary>
public sealed class TaskOverrideFieldTests
{
    private static readonly string TasksRoot = Path.Combine(TestPaths.RepoRoot, "resource", "tasks");

    public static IEnumerable<object[]> TaskFiles()
    {
        foreach (string path in Directory.EnumerateFiles(TasksRoot, "*.json", SearchOption.TopDirectoryOnly)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            yield return [Path.GetFileName(path)];
        }
    }

    [Theory]
    [MemberData(nameof(TaskFiles))]
    public void PipelineOverride不使用非协议字段enable(string fileName)
    {
        string path = Path.Combine(TasksRoot, fileName);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));

        List<string> offenders = [];
        Collect(document.RootElement, offenders);

        Assert.True(
            offenders.Count == 0,
            $"{fileName} 的 pipeline_override 使用了非协议字段：{string.Join("，", offenders)}（正确写法是 enabled）");
    }

    /// <summary>递归找出 pipeline_override 各节点里名为 <c>enable</c> 的字段（含嵌套的 option.cases）。</summary>
    private static void Collect(JsonElement element, List<string> offenders)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (property.NameEquals("pipeline_override") && property.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty node in property.Value.EnumerateObject())
                    {
                        if (node.Value.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        foreach (JsonProperty field in node.Value.EnumerateObject())
                        {
                            if (field.Name == "enable")
                            {
                                offenders.Add($"{node.Name}.enable");
                            }
                        }
                    }
                }

                Collect(property.Value, offenders);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                Collect(item, offenders);
            }
        }
    }
}
