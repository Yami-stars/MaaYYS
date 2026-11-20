using System.IO;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Execution;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// P5.3 执行计划编译：队列项 → (entry, pipeline_override) 的映射契约。
/// 用真实 resource/interface.json 验证，避免「界面预览对了、投递时传错」这类问题。
/// </summary>
public sealed class ExecutionPlanTests
{
    private static InterfaceConfig LoadRealConfig()
    {
        string path = Path.Combine(TestPaths.RepoRoot, "resource", "interface.json");
        Assert.True(File.Exists(path), $"缺少清单：{path}");

        List<string> errors = [];
        InterfaceConfig config = InterfaceConfig.Load(path, errors);
        Assert.Empty(errors);
        return config;
    }

    [Fact]
    public void BuildItem_MapsQueueFieldsAndOverride()
    {
        InterfaceConfig config = LoadRealConfig();
        TaskConfig definition = config.MergedTasks[0];

        TaskSelection selection = new() { Name = definition.Name, Id = "id-a" };

        ExecutionItem item = ExecutionPlan.BuildItem(config, selection);

        Assert.Equal("id-a", item.Id);
        Assert.Equal(definition.Name, item.Entry);
        Assert.Equal(definition.Name, item.DisplayName);
        Assert.True(item.Enabled);
        Assert.False(string.IsNullOrWhiteSpace(item.PipelineOverride));
    }

    [Fact]
    public void BuildItem_UsesAliasAndEnabledFlag()
    {
        InterfaceConfig config = LoadRealConfig();
        TaskSelection selection = new()
        {
            Name = config.MergedTasks[0].Name,
            Id = "id-b",
            Alias = "我的御魂",
            Enabled = false,
        };

        ExecutionItem item = ExecutionPlan.BuildItem(config, selection);

        Assert.Equal("我的御魂", item.DisplayName);
        Assert.False(item.Enabled);
    }

    [Fact]
    public void BuildItem_UnknownTaskKeepsNullOverride()
    {
        InterfaceConfig config = LoadRealConfig();
        TaskSelection selection = new() { Name = "_不存在的任务_", Id = "id-c" };

        ExecutionItem item = ExecutionPlan.BuildItem(config, selection);

        Assert.Null(item.PipelineOverride);
        Assert.Equal("_不存在的任务_", item.Entry);
    }

    [Fact]
    public void Build_PreservesQueueOrder()
    {
        InterfaceConfig config = LoadRealConfig();
        // 取可见任务做样本：MergedTasks 前两项里含被隐藏的版本活动任务，用它们会被正确跳过。
        string first = config.VisibleTasks.First().Name;
        string second = config.VisibleTasks.Skip(1).First().Name;
        TaskSelection[] queue =
        [
            new TaskSelection { Name = first, Id = "1" },
            new TaskSelection { Name = second, Id = "2" },
            new TaskSelection { Name = first, Id = "3" },   // 同类多实例
        ];

        List<ExecutionItem> items = ExecutionPlan.Build(config, queue);

        Assert.Equal(new[] { "1", "2", "3" }, items.Select(i => i.Id));
        Assert.Equal(2, items.Count(i => i.Entry == first));
    }

    [Fact]
    public void BuildItem_AppliesGlobalOptionsLayer()
    {
        InterfaceConfig config = LoadRealConfig();

        // 找一个带 select 选项的任务，验证全局层与任务层同时进入 override
        TaskConfig? withOption = config.MergedTasks.FirstOrDefault(t => (t.Option?.Count ?? 0) > 0);
        Assert.NotNull(withOption);

        TaskSelection selection = new() { Name = withOption!.Name, Id = "g" };
        ExecutionItem withoutGlobal = ExecutionPlan.BuildItem(config, selection);
        ExecutionItem withGlobal = ExecutionPlan.BuildItem(
            config,
            selection,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["全局_调试模式"] = "开",
                ["全局_点击间隔/delay"] = "1234",
            });

        Assert.NotNull(withoutGlobal.PipelineOverride);
        Assert.NotNull(withGlobal.PipelineOverride);

        // 全局层真的进了 override：调试模式节点 + 点击间隔取值
        Assert.Contains("MaaYYS_Global_Debug", withGlobal.PipelineOverride);
        Assert.Contains("1234", withGlobal.PipelineOverride);
        Assert.DoesNotContain("MaaYYS_Global_Debug", withoutGlobal.PipelineOverride!);
    }

    // ---- 隐藏的版本活动任务（活动爬塔 / 花车里程领取）----

    [Fact]
    public void Hidden_TasksAreMarkedAndExcludedFromVisibleList()
    {
        InterfaceConfig config = LoadRealConfig();

        // 两个版本活动任务被本地定制层标记为 hidden（随代码交付，不依赖资源 json）
        Assert.Contains(config.MergedTasks, t => t.Name == "活动爬塔-云华依言歌" && t.Hidden);
        Assert.Contains(config.MergedTasks, t => t.Name == "花车里程领取" && t.Hidden);

        // 可见清单里不应出现这两个
        Assert.DoesNotContain(config.VisibleTasks, t => t.Name == "活动爬塔-云华依言歌");
        Assert.DoesNotContain(config.VisibleTasks, t => t.Name == "花车里程领取");
        Assert.True(config.IsHidden("活动爬塔-云华依言歌"));
        Assert.True(config.IsHidden("花车里程领取"));
        Assert.False(config.IsHidden(config.MergedTasks[0].Name));
    }

    [Fact]
    public void LocalOverrides_RenameHgjAndHidePromotions()
    {
        InterfaceConfig config = LoadRealConfig();

        // 肝绘卷 label 去掉了风险字样（原资源是「肝绘卷(有风险,风险自付)」）
        TaskConfig? hgj = config.MergedTasks.FirstOrDefault(t => t.Name == "肝绘卷");
        Assert.NotNull(hgj);
        Assert.Equal("肝绘卷", hgj!.DisplayName);

        // 覆盖表本身可直接断言（验收「活动期改代码即可恢复」的口径）
        Assert.Contains("活动爬塔-云华依言歌", LocalTaskOverrides.HiddenTaskNames);
        Assert.Contains("花车里程领取", LocalTaskOverrides.HiddenTaskNames);
        Assert.Equal("肝绘卷", LocalTaskOverrides.LabelOverrides["肝绘卷"]);

        // 式神图鉴分享：name/label 都带「(仅限mumu模拟器可用)」，覆盖后目录/队列显示短名
        const string rawName = "式神图鉴分享(仅限mumu模拟器可用)";
        TaskConfig? tujian = config.MergedTasks.FirstOrDefault(t => t.Name == rawName);
        Assert.NotNull(tujian);
        Assert.Equal("式神图鉴分享", tujian!.DisplayName);
        Assert.Equal("式神图鉴分享", LocalTaskOverrides.LabelOverrides[rawName]);
        // 入口名保持原样（执行仍按带括号的 name 匹配 definition，改名只影响显示）
        Assert.Equal(rawName, tujian.Name);
    }

    [Fact]
    public void Build_SkipsHiddenTasksAndKeepsIndexAlignment()
    {
        InterfaceConfig config = LoadRealConfig();
        string keepName = config.VisibleTasks.First().Name;
        TaskSelection[] queue =
        [
            new TaskSelection { Name = keepName, Id = "keep-1" },
            new TaskSelection { Name = "活动爬塔-云华依言歌", Id = "hidden-1" },
            new TaskSelection { Name = "花车里程领取", Id = "hidden-2" },
            new TaskSelection { Name = config.VisibleTasks.Skip(1).First().Name, Id = "keep-2" },
        ];

        List<ExecutionItem> items = ExecutionPlan.Build(config, queue);

        // 隐藏项被跳过，执行项下标与「可见队列」对齐：keep-1 → 0，keep-2 → 1
        Assert.Equal(new[] { "keep-1", "keep-2" }, items.Select(i => i.Id));
    }
}
