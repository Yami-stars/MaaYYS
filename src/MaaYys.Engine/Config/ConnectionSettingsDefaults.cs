namespace MaaYys.Engine.Config;

/// <summary>
/// 「打开游戏 → 常规设置」里两项全局选项落到实例定义上的统一规则（F1，2026-11-06）。
/// <para>
/// 放在 Engine 层是为了让「选中即生效 / 新建实例默认值」这套映射可被单元测试覆盖，
/// App 层只负责在合适的时机调用（<c>InstanceWorkspace.Add</c> 与 <c>StartGameSettingsViewModel</c>）。
/// </para>
/// <para>
/// 2026-11-06 用户决定：客户端类型只保留「官服」，其余资源集与渠道服相关内容归档到代存区。
/// 本类不硬编码资源集名字，收敛由调用方传进来的 <c>resourceExists</c> 判定完成，
/// 因此以后放开渠道服时无需改这里。
/// </para>
/// </summary>
public static class ConnectionSettingsDefaults
{
    /// <summary>客户端类型里保留的那一项的 label。</summary>
    public const string OfficialClientLabel = "官服";

    /// <summary>
    /// 挑出 label 恰好是「官服」的资源集；没有精确匹配时回落第一条（通常也是官服/base）；
    /// 空清单返回 null。
    /// </summary>
    public static ResourceConfig? PickOfficialClient(IReadOnlyList<ResourceConfig>? resources)
    {
        if (resources is null || resources.Count == 0)
        {
            return null;
        }

        foreach (ResourceConfig resource in resources)
        {
            string label = (string.IsNullOrWhiteSpace(resource.Label) ? resource.Name : resource.Label!).Trim();
            if (string.Equals(label, OfficialClientLabel, StringComparison.Ordinal))
            {
                return resource;
            }
        }

        return resources[0];
    }

    /// <summary>
    /// 解析「当前有效的客户端类型」：用户保存过且通过 <paramref name="resourceExists"/> 校验就用它，
    /// 否则回落到「官服」。校验委托由调用方提供，可顺便实现「只允许官服」这类收敛。
    /// </summary>
    public static string ResolveClientType(
        ConnectionSettings settings,
        IReadOnlyList<ResourceConfig>? resources,
        Func<string, bool>? resourceExists = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string saved = (settings.ClientType ?? string.Empty).Trim();
        if (saved.Length > 0 && (resourceExists is null || resourceExists(saved)))
        {
            return saved;
        }

        string fallback = (PickOfficialClient(resources)?.Name ?? string.Empty).Trim();
        if (fallback.Length == 0 || (resourceExists is not null && !resourceExists(fallback)))
        {
            return string.Empty;
        }

        return fallback;
    }

    /// <summary>
    /// <c>controller[].name</c> → 实例设备类型。Windows 端没有对应实现的控制器（如 PlayCover）
    /// 返回 null，避免 UI 上留一个点不动也不会生效的假选项。
    /// </summary>
    public static InstanceDeviceKind? ResolveDeviceKind(string? controllerName)
    {
        if (string.IsNullOrWhiteSpace(controllerName))
        {
            return null;
        }

        string name = controllerName.Trim();
        if (string.Equals(name, "Win32", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "桌面版", StringComparison.OrdinalIgnoreCase))
        {
            return InstanceDeviceKind.Win32;
        }

        if (string.Equals(name, "Android", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "Adb", StringComparison.OrdinalIgnoreCase))
        {
            return InstanceDeviceKind.Adb;
        }

        return null;
    }

    /// <summary>
    /// 把「客户端类型 / 连接配置」写进实例定义。某个参数为 null 表示本次不改这一项。
    /// 返回实际改动的字段名（<c>ResourceName</c> / <c>DeviceKind</c>），
    /// 供调用方决定要不要做资源集热切换 / 控制器重建。
    /// </summary>
    public static IReadOnlyList<string> ApplySelection(
        InstanceDefinition definition,
        string? clientType = null,
        string? connectionPreset = null,
        Func<string, bool>? resourceExists = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        List<string> changed = [];

        if (!string.IsNullOrWhiteSpace(clientType))
        {
            string name = clientType.Trim();
            if ((resourceExists is null || resourceExists(name))
                && !string.Equals(definition.ResourceName, name, StringComparison.Ordinal))
            {
                definition.ResourceName = name;
                changed.Add(nameof(InstanceDefinition.ResourceName));
            }
        }

        InstanceDeviceKind? kind = ResolveDeviceKind(connectionPreset);
        if (kind is not null && definition.DeviceKind != kind.Value)
        {
            definition.DeviceKind = kind.Value;
            changed.Add(nameof(InstanceDefinition.DeviceKind));
        }

        if (changed.Count > 0)
        {
            definition.UpdatedAt = DateTimeOffset.Now;
        }

        return changed;
    }

    /// <summary>
    /// 新建实例：除了两项选择，把「设置 → 连接」里其余全局默认值一并写入。
    /// 这样 <c>ConnectionSettings</c> 注释里「新建实例按它初始化」才真正成立。
    /// </summary>
    public static void ApplyNewInstanceDefaults(
        InstanceDefinition definition,
        ConnectionSettings settings,
        string? effectiveClientType,
        Func<string, bool>? resourceExists = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(settings);

        ApplySelection(definition, effectiveClientType, settings.ConnectionPreset, resourceExists);

        definition.ScreencapMethod = settings.ScreencapMethod;
        definition.InputMethod = settings.InputMethod;
        definition.PreviewFps = settings.PreviewFps;
        if (!string.IsNullOrWhiteSpace(settings.Win32TitleRegex))
        {
            definition.Win32TitleRegex = settings.Win32TitleRegex;
        }

        definition.UpdatedAt = DateTimeOffset.Now;
    }
}
