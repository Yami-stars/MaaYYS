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
        Assert.False(string.IsNullOrWhiteSpace(definition.Entry));
        Assert.Equal(definition.Entry, item.Entry);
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
    public void BuildItem_UsesPipelineEntryWhenNameDiffers()
    {
        InterfaceConfig config = LoadRealConfig();

        // 上游 21 个任务 name != entry；「打开游戏」的 pipeline 入口是「启动游戏」。
        // 用 name 投递会让框架找不到节点并立即失败（0.0s Failed）。
        TaskConfig? definition = config.MergedTasks.FirstOrDefault(t => t.Name == "打开游戏");
        Assert.NotNull(definition);
        Assert.Equal("启动游戏", definition!.Entry);
        Assert.NotEqual(definition.Name, definition.Entry);

        TaskSelection selection = new() { Name = definition.Name, Id = "start-game" };
        ExecutionItem item = ExecutionPlan.BuildItem(config, selection);

        Assert.Equal("启动游戏", item.Entry);          // 真正投递给框架的节点名
        Assert.Equal("打开游戏", item.DisplayName);    // 界面仍显示任务名
        Assert.NotEqual(selection.Name, item.Entry);
    }

    [Fact]
    public void Build_PreservesQueueOrder()
    {
        InterfaceConfig config = LoadRealConfig();
        // 取可见任务做样本：MergedTasks 前两项里含被隐藏的版本活动任务，用它们会被正确跳过。
        TaskConfig firstDefinition = config.VisibleTasks.First();
        string first = firstDefinition.Name;
        string second = config.VisibleTasks.Skip(1).First().Name;
        string firstEntry = string.IsNullOrWhiteSpace(firstDefinition.Entry)
            ? firstDefinition.Name
            : firstDefinition.Entry;
        TaskSelection[] queue =
        [
            new TaskSelection { Name = first, Id = "1" },
            new TaskSelection { Name = second, Id = "2" },
            new TaskSelection { Name = first, Id = "3" },   // 同类多实例
        ];

        List<ExecutionItem> items = ExecutionPlan.Build(config, queue);

        Assert.Equal(new[] { "1", "2", "3" }, items.Select(i => i.Id));
        Assert.Equal(2, items.Count(i => i.Entry == firstEntry));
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
                // 用「委派专属」组的开关当样本（通用设置分组已移除，不再有 全局_调试模式/全局_点击间隔）
                ["委派_完成鸟之羽"] = "是",
            });

        Assert.NotNull(withoutGlobal.PipelineOverride);
        Assert.NotNull(withGlobal.PipelineOverride);

        // 全局层真的进了 override：鸟之羽系列节点被打开
        Assert.Contains("委派-鸟之羽系列", withGlobal.PipelineOverride);
        Assert.DoesNotContain("委派-鸟之羽系列", withoutGlobal.PipelineOverride!);
    }

    // ---- 式神委派：一次性系列委托的高级选项 ----

    [Fact]
    public void Delegation_DailySwitches_DefaultThreeOn()
    {
        InterfaceConfig config = LoadRealConfig();

        Assert.Equal("Yes", TaskOptions.ResolveValue(config.MergedOptions["委派_弥助的画"], null));
        Assert.Equal("No", TaskOptions.ResolveValue(config.MergedOptions["委派_弥助的包裹"], null));
        Assert.Equal("Yes", TaskOptions.ResolveValue(config.MergedOptions["委派_以鱼为礼"], null));
        Assert.Equal("Yes", TaskOptions.ResolveValue(config.MergedOptions["委派_接送弥助"], null));
        Assert.Equal("No", TaskOptions.ResolveValue(config.MergedOptions["委派_寻找耳环"], null));
    }

    [Fact]
    public void Delegation_SeriesOptions_EnablePriorityAndAnswerNodes()
    {
        InterfaceConfig config = LoadRealConfig();
        TaskConfig? delegation = config.FindTask("式神委派");
        Assert.NotNull(delegation);

        TaskSelection selection = new() { Name = delegation!.Name, Id = "delegation-series" };

        ExecutionItem plain = ExecutionPlan.BuildItem(config, selection);
        Assert.NotNull(plain.PipelineOverride);
        Assert.DoesNotContain("委派-鸟之羽系列", plain.PipelineOverride!);
        Assert.DoesNotContain("委派-虫之印系列", plain.PipelineOverride!);

        ExecutionItem bird = ExecutionPlan.BuildItem(
            config,
            selection,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["委派_完成鸟之羽"] = "是" });
        Assert.NotNull(bird.PipelineOverride);
        Assert.Contains("委派-鸟之羽系列", bird.PipelineOverride!);
        Assert.Contains("委派-鸟之羽系列-正确回答", bird.PipelineOverride!);
        Assert.DoesNotContain("委派-虫之印系列", bird.PipelineOverride!);

        ExecutionItem bug = ExecutionPlan.BuildItem(
            config,
            selection,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["委派_完成虫之印"] = "是" });
        Assert.NotNull(bug.PipelineOverride);
        Assert.Contains("委派-虫之印系列", bug.PipelineOverride!);
        Assert.Contains("委派-虫之印系列-正确回答", bug.PipelineOverride!);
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

        // 式神图鉴分享：原资源名曾带「(仅限mumu模拟器可用)」，2026-12-21 已直接改名，不再依赖覆盖表
        TaskConfig? tujian = config.MergedTasks.FirstOrDefault(t => t.Name == "式神图鉴分享");
        Assert.NotNull(tujian);
        Assert.Equal("式神图鉴分享", tujian!.DisplayName);
        Assert.Equal("式神图鉴分享", tujian.Label);
        Assert.Equal("式神图鉴分享", tujian.Entry);
        Assert.DoesNotContain("仅限mumu模拟器可用", tujian.Label);
        Assert.DoesNotContain("式神图鉴分享(仅限mumu模拟器可用)", LocalTaskOverrides.LabelOverrides.Keys);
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

    [Fact]
    public void VisibleTasksFor_Win32_HidesAndroidOnlyTask()
    {
        InterfaceConfig config = LoadRealConfig();

        // 「网易大神签到」用 StartApp 拉 Android 包名 com.netease.gl，桌面版没有对应客户端
        Assert.DoesNotContain(config.VisibleTasksFor(ControllerNames.Win32), t => t.Name == "网易大神签到");
        Assert.Contains(config.VisibleTasksFor(ControllerNames.Android), t => t.Name == "网易大神签到");

        // 清单里没声明 controller 的任务对所有控制器都可见
        Assert.Contains(config.VisibleTasksFor(ControllerNames.Win32), t => t.Name == "打开游戏");
        Assert.Contains(config.VisibleTasksFor(ControllerNames.Android), t => t.Name == "打开游戏");
    }

    [Fact]
    public void BuildItem_MarksUnsupportedControllerAsSkipReason()
    {
        InterfaceConfig config = LoadRealConfig();
        TaskSelection selection = new() { Name = "网易大神签到", Id = "unsupported" };

        ExecutionItem win32 = ExecutionPlan.BuildItem(config, selection, controllerName: ControllerNames.Win32);
        Assert.NotNull(win32.SkipReason);
        Assert.False(win32.Runnable);

        ExecutionItem android = ExecutionPlan.BuildItem(config, selection, controllerName: ControllerNames.Android);
        Assert.Null(android.SkipReason);
        Assert.True(android.Runnable);
    }

    [Fact]
    public void Build_KeepsUnsupportedItemWithSkipReason_SoIndexesStayAligned()
    {
        InterfaceConfig config = LoadRealConfig();
        TaskSelection[] queue =
        [
            new TaskSelection { Name = "网易大神签到", Id = "god" },
            new TaskSelection { Name = "打开游戏", Id = "open" },
        ];

        List<ExecutionItem> items = ExecutionPlan.Build(config, queue, controllerName: ControllerNames.Win32);

        // 不丢项：界面队列下标与执行项下标必须一致（RunSingle 按下标取项）
        Assert.Equal(new[] { "god", "open" }, items.Select(i => i.Id));
        Assert.False(items[0].Runnable);
        Assert.True(items[1].Runnable);
    }
}
