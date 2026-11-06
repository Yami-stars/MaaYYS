using System.Text.Json;
using MaaYys.Engine.Localization;

namespace MaaYys.Engine.Logging;

/// <summary>
/// MaaFramework 原生事件 → 日志条目（P5.5）。
/// <para>
/// 消息名形如 <c>Tasker.Task.Succeeded</c> / <c>Node.Recognition.Starting</c> / <c>Resource.Loading.*</c>，
/// details_json 里带 task_id / entry / node_name 等字段。这里把它们翻成中文正文，
/// 并把原始 JSON 原样留在 <see cref="LogEntry.Details"/>（排查时要看真值）。
/// </para>
/// </summary>
public static class FrameworkLogTranslator
{
    /// <summary>节点级事件（量最大，默认不落日志库）。</summary>
    public static bool IsNodeEvent(string? message)
        => message is not null && message.StartsWith("Node.", StringComparison.Ordinal);

    /// <summary>
    /// 级别映射：任务/资源失败为错误；节点级一律调试（识别失败在流程里是常态，不是错误）；
    /// 其余成功/启动类为信息。
    /// </summary>
    public static LogLevel LevelOf(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return LogLevel.Info;
        }

        if (IsNodeEvent(message))
        {
            return LogLevel.Debug;
        }

        return message switch
        {
            "Tasker.Task.Failed" or "Resource.Loading.Failed" => LogLevel.Error,
            "Tasker.Task.Starting" or "Tasker.Task.Started"
                or "Tasker.Task.Succeeded"
                or "Resource.Loading.Starting" or "Resource.Loading.Succeeded" => LogLevel.Info,
            _ => message.Contains(".Failed", StringComparison.Ordinal) ? LogLevel.Warn : LogLevel.Debug,
        };
    }

    /// <summary>
    /// 翻译一条原生事件；返回 null 表示按当前策略不记录（节点级事件且未开启）。
    /// </summary>
    public static LogEntry? Translate(string? message, string? detailsJson, LogOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrEmpty(message))
        {
            return null;
        }

        if (IsNodeEvent(message) && !options.NodeEvents)
        {
            return null;
        }

        LogLevel level = LevelOf(message);
        return new LogEntry
        {
            Level = level,
            Source = "Engine",
            Category = message,
            Message = Describe(message, detailsJson),
            Details = string.IsNullOrWhiteSpace(detailsJson) ? null : detailsJson,
        };
    }

    /// <summary>把消息名 + details 拼成一句中文。</summary>
    public static string Describe(string message, string? detailsJson)
    {
        JsonElement? root = TryParse(detailsJson);
        long taskId = ReadLong(root, "task_id", "taskId", "id");
        string task = taskId > 0 ? string.Format(Strings.T("Code.FrameworkLogTranslator.001", "任务 #{0}"), taskId) : Strings.T("Code.FrameworkLogTranslator.002", "任务");
        string? entry = ReadString(root, "entry", "name", "task_entry");
        string? node = ReadString(root, "node_name", "node", "name");
        string? path = ReadString(root, "path", "bundle", "resource_dir");
        string? hash = ReadString(root, "hash");

        switch (message)
        {
            case "Tasker.Task.Starting":
            case "Tasker.Task.Started":
                return entry is null ? string.Format(Strings.T("Code.FrameworkLogTranslator.003", "{0} 开始"), task) : string.Format(Strings.T("Code.FrameworkLogTranslator.004", "{0} 开始：{1}"), task, entry);

            case "Tasker.Task.Succeeded":
                return entry is null ? string.Format(Strings.T("Code.FrameworkLogTranslator.005", "{0} 完成"), task) : string.Format(Strings.T("Code.FrameworkLogTranslator.006", "{0} 完成：{1}"), task, entry);

            case "Tasker.Task.Failed":
                return entry is null ? string.Format(Strings.T("Code.FrameworkLogTranslator.007", "{0} 失败"), task) : string.Format(Strings.T("Code.FrameworkLogTranslator.008", "{0} 失败：{1}"), task, entry);

            case "Resource.Loading.Starting":
                return path is null ? Strings.T("Code.FrameworkLogTranslator.009", "开始加载资源") : string.Format(Strings.T("Code.FrameworkLogTranslator.010", "开始加载资源：{0}"), path);

            case "Resource.Loading.Succeeded":
                return Strings.T("Code.FrameworkLogTranslator.011", "资源加载完成");

            case "Resource.Loading.Failed":
                return path is null ? Strings.T("Code.FrameworkLogTranslator.012", "资源加载失败") : string.Format(Strings.T("Code.FrameworkLogTranslator.013", "资源加载失败：{0}"), path);

            case "Node.Recognition.Starting":
                return node is null ? Strings.T("Code.FrameworkLogTranslator.014", "识别开始") : string.Format(Strings.T("Code.FrameworkLogTranslator.015", "识别开始：{0}"), node);

            case "Node.Recognition.Succeeded":
                return node is null ? Strings.T("Code.FrameworkLogTranslator.016", "识别成功") : string.Format(Strings.T("Code.FrameworkLogTranslator.017", "识别成功：{0}"), node);

            case "Node.Recognition.Failed":
                return node is null ? Strings.T("Code.FrameworkLogTranslator.018", "识别未命中") : string.Format(Strings.T("Code.FrameworkLogTranslator.019", "识别未命中：{0}"), node);

            case "Node.Action.Starting":
                return node is null ? Strings.T("Code.FrameworkLogTranslator.020", "动作开始") : string.Format(Strings.T("Code.FrameworkLogTranslator.021", "动作开始：{0}"), node);

            case "Node.Action.Succeeded":
                return node is null ? Strings.T("Code.FrameworkLogTranslator.022", "动作完成") : string.Format(Strings.T("Code.FrameworkLogTranslator.023", "动作完成：{0}"), node);

            case "Node.Action.Failed":
                return node is null ? Strings.T("Code.FrameworkLogTranslator.024", "动作失败") : string.Format(Strings.T("Code.FrameworkLogTranslator.025", "动作失败：{0}"), node);

            case "Node.RecognitionNode.Starting":
            case "Node.RecognitionNode.Succeeded":
            case "Node.RecognitionNode.Failed":
                return node is null
                    ? string.Format(Strings.T("Code.FrameworkLogTranslator.026", "识别节点 {0}"), message[(message.LastIndexOf('.') + 1)..])
                    : string.Format(Strings.T("Code.FrameworkLogTranslator.027", "识别节点 {0} · {1}"), node, message[(message.LastIndexOf('.') + 1)..]);

            default:
                // 未知消息保留原文（框架升级新增事件时不至于丢信息），有 hash 时附上
                return hash is null ? message : $"{message} · {hash}";
        }
    }

    private static JsonElement? TryParse(string? detailsJson)
    {
        if (string.IsNullOrWhiteSpace(detailsJson))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(detailsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            // Clone：JsonDocument 释放后元素失效
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement? root, params string[] keys)
    {
        if (root is not { } element)
        {
            return null;
        }

        foreach (string key in keys)
        {
            if (!element.TryGetProperty(key, out JsonElement value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                string? text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
        }

        return null;
    }

    private static long ReadLong(JsonElement? root, params string[] keys)
    {
        if (root is not { } element)
        {
            return 0;
        }

        foreach (string key in keys)
        {
            if (!element.TryGetProperty(key, out JsonElement value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out long parsed))
            {
                return parsed;
            }
        }

        return 0;
    }
}
