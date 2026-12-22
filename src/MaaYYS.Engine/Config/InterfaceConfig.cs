using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaaYYS.Engine.Config;

/// <summary>
/// PI V2 项目接口配置（interface.json）。
/// 加载时按官方语义合并 import 文件（task/preset 追加，option 同名先到先得），
/// 并执行与 MaaPiCli Parser 一致的硬校验。字段定义见 docs/reference/interface.schema.json。
/// </summary>
public sealed class InterfaceConfig
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    // ---- 顶层字段（与 Schema properties 一一对应）----

    [JsonPropertyName("interface_version")]
    public int InterfaceVersion { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string? Label { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    /// <summary>欢迎消息/公告，字符串或字符串数组（v2.10.0 起支持数组）。</summary>
    [JsonPropertyName("welcome")]
    public JsonElement? Welcome { get; set; }

    [JsonPropertyName("license")]
    public string? License { get; set; }

    [JsonPropertyName("contact")]
    public string? Contact { get; set; }

    [JsonPropertyName("github")]
    public string? Github { get; set; }

    [JsonPropertyName("languages")]
    public Dictionary<string, string>? Languages { get; set; }

    [JsonPropertyName("mirrorchyan_rid")]
    public string? MirrorchyanRid { get; set; }

    [JsonPropertyName("mirrorchyan_multiplatform")]
    public bool? MirrorchyanMultiplatform { get; set; }

    [JsonPropertyName("telemetry")]
    public TelemetryConfig? Telemetry { get; set; }

    [JsonPropertyName("controller")]
    public List<ControllerConfig> Controllers { get; set; } = [];

    [JsonPropertyName("resource")]
    public List<ResourceConfig> Resources { get; set; } = [];

    /// <summary>Agent 配置，单对象或对象数组（Schema oneOf），经 <see cref="Agents"/> 规整后使用。</summary>
    [JsonPropertyName("agent")]
    public JsonElement? Agent { get; set; }

    [JsonPropertyName("group")]
    public List<GroupConfig> Groups { get; set; } = [];

    [JsonPropertyName("task")]
    public List<TaskConfig> Tasks { get; set; } = [];

    [JsonPropertyName("option")]
    public Dictionary<string, OptionConfig>? Options { get; set; }

    [JsonPropertyName("global_option")]
    public List<string>? GlobalOption { get; set; }

    [JsonPropertyName("import")]
    public List<string>? Import { get; set; }

    [JsonPropertyName("preset")]
    public List<PresetConfig>? Presets { get; set; }

    /// <summary>预任务配置，单对象或对象数组（Schema oneOf），经 <see cref="Pretasks"/> 规整后使用。</summary>
    [JsonPropertyName("pretask")]
    public JsonElement? Pretask { get; set; }

    [JsonPropertyName("setting")]
    public List<SettingSectionConfig>? Setting { get; set; }

    // ---- 加载后填充的合并结果（非 JSON 字段）----

    /// <summary>interface.json 所在目录，import 与资源相对路径的解析基准。</summary>
    [JsonIgnore]
    public string BaseDirectory { get; private set; } = string.Empty;

    /// <summary>实际解析成功的 import 文件（相对路径，按数组顺序）。</summary>
    [JsonIgnore]
    public List<string> ImportedFiles { get; } = [];

    /// <summary>合并后的全量任务（顶层 task + 各 import 的 task，按顺序追加）。</summary>
    [JsonIgnore]
    public List<TaskConfig> MergedTasks { get; private set; } = [];

    /// <summary>
    /// 合并后可在任务列表中展示的任务（排除 <see cref="TaskConfig.Hidden"/> 的版本活动任务）。
    /// 目录 / 队列统一走这里，保证「列表里看不到」与「能不能添加」口径一致。
    /// </summary>
    [JsonIgnore]
    public IEnumerable<TaskConfig> VisibleTasks => MergedTasks.Where(t => !t.Hidden);

    /// <summary>
    /// 合并后可在任务列表展示、且**支持当前控制器**的任务。
    /// <para>
    /// 有些任务的实现绑死在 Android 上（例如「网易大神签到」用 <c>StartApp</c> 拉起
    /// <c>com.netease.gl</c>），桌面版根本没有对应客户端，放出来只会跑一次失败一次。
    /// 这类任务在 tasks/*.json 里用 <c>controller</c> 声明可用控制器，这里按它过滤。
    /// </para>
    /// <para>控制器未知（null）时不做过滤，避免「还没选设备就先看不到任务」。</para>
    /// </summary>
    public IEnumerable<TaskConfig> VisibleTasksFor(string? controllerName)
        => MergedTasks.Where(t => !t.Hidden && SupportsController(t, controllerName));

    /// <summary>任务是否支持给定控制器（<c>controller</c> 为空表示全部可用）。</summary>
    public static bool SupportsController(TaskConfig task, string? controllerName)
        => task.Controller is not { Count: > 0 }
            || string.IsNullOrEmpty(controllerName)
            || task.Controller.Contains(controllerName, StringComparer.Ordinal);

    /// <summary>
    /// 按任务入口名判断是否为隐藏的版本活动任务。队列加载与执行项构建共用此判定，
    /// 保证「列表看不到」与「不会被执行」口径一致。
    /// </summary>
    public bool IsHidden(string taskName)
        => MergedTasks.Any(t => t.Hidden && string.Equals(t.Name, taskName, StringComparison.Ordinal));

    /// <summary>按任务名查清单定义（找不到返回 null）。</summary>
    public TaskConfig? FindTask(string taskName)
        => MergedTasks.FirstOrDefault(t => string.Equals(t.Name, taskName, StringComparison.Ordinal));

    /// <summary>
    /// 任务是否支持给定控制器。清单里查不到该任务时返回 true —— 缺定义属于别的问题，
    /// 不该在这里被静默跳过。
    /// </summary>
    public bool TaskSupportsController(string taskName, string? controllerName)
        => FindTask(taskName) is not { } task || SupportsController(task, controllerName);

    /// <summary>
    /// 合并后的 option 池。语义对齐官方 MaaPiCli（std::unordered_map::insert 不覆盖已有键）：
    /// 顶层 option 优先，其次按 import 数组顺序先到先得。
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, OptionConfig> MergedOptions { get; private set; } = new(StringComparer.Ordinal);

    [JsonIgnore]
    public List<PresetConfig> MergedPresets { get; private set; } = [];

    [JsonIgnore]
    public List<GroupConfig> MergedGroups { get; private set; } = [];

    [JsonIgnore]
    public List<PretaskConfig> MergedPretasks { get; private set; } = [];

    [JsonIgnore]
    public List<SettingSectionConfig> MergedSettings { get; private set; } = [];

    /// <summary>规整后的 Agent 列表（兼容单对象与数组两种写法）。</summary>
    [JsonIgnore]
    public List<AgentConfig> Agents { get; private set; } = [];

    /// <summary>显示名称，未设置 label/title 时回退 name。</summary>
    [JsonIgnore]
    public string DisplayName =>
        !string.IsNullOrEmpty(Label) ? Label!
        : !string.IsNullOrEmpty(Title) ? Title!
        : Name;

    // ---- 加载与合并 ----

    /// <summary>
    /// 加载 interface.json 并按官方语义合并 import。
    /// </summary>
    /// <param name="interfaceJsonPath">interface.json 绝对路径。</param>
    /// <param name="errors">加载/合并/校验产生的错误列表（官方硬校验项）。</param>
    public static InterfaceConfig Load(string interfaceJsonPath, List<string> errors)
    {
        var full = Path.GetFullPath(interfaceJsonPath);
        var json = File.ReadAllText(full);
        var config = JsonSerializer.Deserialize<InterfaceConfig>(json, SerializerOptions)
                     ?? throw new InvalidDataException($"interface.json 反序列化为 null: {full}");
        config.BaseDirectory = Path.GetDirectoryName(full)!;

        // 官方硬校验：interface_version 必须为 2（MaaPiCli Parser::parse_interface）
        if (config.InterfaceVersion != 2)
        {
            errors.Add($"interface_version 必须为 2，实际为 {config.InterfaceVersion}");
        }

        // 官方硬校验：控制器类型必须合法
        foreach (var ctrl in config.Controllers)
        {
            if (!ctrl.IsKnownType)
            {
                errors.Add($"控制器 [{ctrl.Name}] 类型非法: \"{ctrl.Type}\"（合法值: {string.Join("/", ControllerConfig.KnownTypes)}）");
            }
        }

        // 初始化合并集合：顶层优先
        config.MergedTasks.AddRange(config.Tasks);
        foreach (var (key, opt) in config.Options ?? [])
        {
            opt.Key = key;
            config.MergedOptions[key] = opt;
        }

        config.MergedPresets.AddRange(config.Presets ?? []);
        config.MergedGroups.AddRange(config.Groups);
        config.MergedSettings.AddRange(config.Setting ?? []);

        // 按 import 数组顺序合并（官方：data.option.insert 不覆盖已有键 → 先到先得）
        foreach (var rel in config.Import ?? [])
        {
            var importPath = Path.GetFullPath(Path.Combine(config.BaseDirectory, rel));
            if (!File.Exists(importPath))
            {
                errors.Add($"import 文件不存在: {rel}");
                continue;
            }

            ImportFile imported;
            try
            {
                imported = JsonSerializer.Deserialize<ImportFile>(File.ReadAllText(importPath), SerializerOptions)
                           ?? throw new InvalidDataException("null");
            }
            catch (Exception ex)
            {
                errors.Add($"import 文件解析失败: {rel} ({ex.Message})");
                continue;
            }

            config.ImportedFiles.Add(rel);

            foreach (var t in imported.Tasks ?? [])
            {
                t.SourceFile = rel;
                config.MergedTasks.Add(t);
            }

            foreach (var (key, opt) in imported.Options ?? [])
            {
                opt.Key = key;
                // 对齐 C++ unordered_map::insert：已存在的键不覆盖（顶层/先到者优先）
                config.MergedOptions.TryAdd(key, opt);
            }

            config.MergedPresets.AddRange(imported.Presets ?? []);
            config.MergedGroups.AddRange(imported.Groups ?? []);
            config.MergedSettings.AddRange(imported.Setting ?? []);

            foreach (var pre in NormalizePretasks(imported.Pretask))
            {
                config.MergedPretasks.Add(pre);
            }
        }

        // 顶层 pretask / agent 规整（多态单对象或数组）
        config.MergedPretasks.InsertRange(0, NormalizePretasks(config.Pretask));
        config.Agents = NormalizeAgents(config.Agent);

        // 官方硬校验：每个任务引用的 option 必须在合并后的 option 池中存在
        foreach (var task in config.MergedTasks)
        {
            foreach (var optKey in task.Option ?? [])
            {
                if (!config.MergedOptions.ContainsKey(optKey))
                {
                    errors.Add($"任务 [{task.Name}] 引用了不存在的 option: \"{optKey}\"");
                }
            }
        }

        // MXU setting 扩展：全局选项（setting 段 / global_option）引用的 option 也必须存在
        foreach (var section in config.MergedSettings)
        {
            foreach (var optKey in section.Option ?? [])
            {
                if (!config.MergedOptions.ContainsKey(optKey))
                {
                    errors.Add($"setting「{section.Name}」引用了不存在的 option: \"{optKey}\"");
                }
            }
        }

        foreach (var optKey in config.GlobalOption ?? [])
        {
            if (!config.MergedOptions.ContainsKey(optKey))
            {
                errors.Add($"global_option 引用了不存在的 option: \"{optKey}\"");
            }
        }

        // 本地定制层（随代码交付）：去掉肝绘卷 label 的风险字样、隐藏版本活动任务。
        // 放在合并与校验之后，确保 import 进来的任务也被覆盖到。
        LocalTaskOverrides.ApplyTo(config.MergedTasks);

        return config;
    }

    private static List<PretaskConfig> NormalizePretasks(JsonElement? element)
    {
        if (element is not { } el)
        {
            return [];
        }

        try
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                var single = el.Deserialize<PretaskConfig>(SerializerOptions);
                return single is null ? [] : [single];
            }

            if (el.ValueKind == JsonValueKind.Array)
            {
                return el.Deserialize<List<PretaskConfig>>(SerializerOptions) ?? [];
            }
        }
        catch (Exception)
        {
            // 忽略无法规整的 pretask，由调用方按缺失处理
        }

        return [];
    }

    private static List<AgentConfig> NormalizeAgents(JsonElement? element)
    {
        if (element is not { } el)
        {
            return [];
        }

        try
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                var single = el.Deserialize<AgentConfig>(SerializerOptions);
                return single is null ? [] : [single];
            }

            if (el.ValueKind == JsonValueKind.Array)
            {
                return el.Deserialize<List<AgentConfig>>(SerializerOptions) ?? [];
            }
        }
        catch (Exception)
        {
            // 忽略无法规整的 agent
        }

        return [];
    }

    // ---- 查询辅助 ----

    public ControllerConfig? FindController(string name) =>
        Controllers.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    public ResourceConfig? FindResource(string name) =>
        Resources.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// 全部全局选项键（MXU setting 扩展）：<c>setting</c> 各段引用的 option 与顶层
    /// <c>global_option</c> 的去重并集，按出现顺序。编译每个任务的 <c>pipeline_override</c> 时会先合并这一层。
    /// </summary>
    public IReadOnlyList<string> GlobalOptionKeys()
    {
        List<string> keys = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (SettingSectionConfig section in MergedSettings)
        {
            foreach (string key in section.Option ?? [])
            {
                if (seen.Add(key))
                {
                    keys.Add(key);
                }
            }
        }

        foreach (string key in GlobalOption ?? [])
        {
            if (seen.Add(key))
            {
                keys.Add(key);
            }
        }

        return keys;
    }

    public GroupConfig? FindGroup(string name) =>
        MergedGroups.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.Ordinal));

    /// <summary>任务按分组归类（未声明 group 的任务归入“未分组”）。</summary>
    public Dictionary<string, List<TaskConfig>> TasksByGroup()
    {
        var result = new Dictionary<string, List<TaskConfig>>(StringComparer.Ordinal);
        foreach (var g in MergedGroups)
        {
            result[g.Name] = [];
        }

        result[string.Empty] = [];
        foreach (var t in MergedTasks)
        {
            if (t.Group is { Count: > 0 })
            {
                foreach (var g in t.Group)
                {
                    if (!result.TryGetValue(g, out var list))
                    {
                        list = [];
                        result[g] = list;
                    }

                    list.Add(t);
                }
            }
            else
            {
                result[string.Empty].Add(t);
            }
        }

        return result;
    }

    /// <summary>import 文件的 DTO：Schema 规定 import 仅合并 task/option/preset/group/pretask/global_option/setting。</summary>
    private sealed class ImportFile
    {
        [JsonPropertyName("task")]
        public List<TaskConfig>? Tasks { get; set; }

        [JsonPropertyName("option")]
        public Dictionary<string, OptionConfig>? Options { get; set; }

        [JsonPropertyName("preset")]
        public List<PresetConfig>? Presets { get; set; }

        [JsonPropertyName("group")]
        public List<GroupConfig>? Groups { get; set; }

        [JsonPropertyName("pretask")]
        public JsonElement? Pretask { get; set; }

        [JsonPropertyName("global_option")]
        public List<string>? GlobalOption { get; set; }

        [JsonPropertyName("setting")]
        public List<SettingSectionConfig>? Setting { get; set; }
    }
}
