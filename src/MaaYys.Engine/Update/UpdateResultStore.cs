using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaaYys.Engine.Update;

/// <summary>一次已完成的更新（P6.30）：重启后由新进程读取，用来弹「游戏资源已更新。」。</summary>
public sealed class UpdateCompletion
{
    /// <summary>装上的版本（如 <c>v6.20.1</c>）；未知时为空串。</summary>
    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    /// <summary>覆盖安装完成的时刻（本地时区）。</summary>
    [JsonPropertyName("finished_at")]
    public DateTimeOffset Time { get; init; } = DateTimeOffset.Now;

    /// <summary>给人看的时刻（与 MAA 通知里那一行同格式）。</summary>
    [JsonIgnore]
    public string TimeText => Time.ToLocalTime().ToString("yyyy/M/d HH:mm:ss");
}

/// <summary>
/// 「更新已完成」标记文件（<c>config/update-result.json</c>）。
/// <para>
/// 为什么需要落盘：自动更新的最后一步是**本进程退出**，由 apply-update.ps1 覆盖文件再拉起新程序。
/// 覆盖完成这件事发生在进程已死之后，没有任何活着的对象能弹提示 —— 只能由脚本写一个标记，
/// 新进程启动时消费掉它，再弹通知 + 写日志。
/// </para>
/// <para>
/// 消费即删除：标记只对「紧接着的那一次启动」有效，否则用户每开一次就会看到同一条旧提示。
/// 读失败也删除 —— 坏文件留在盘上会让每次启动都白读一遍。
/// </para>
/// </summary>
public static class UpdateResultStore
{
    /// <summary>标记文件名。</summary>
    public const string FileName = "update-result.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>标记文件路径（配置目录下，与 maayys.json 同级）。</summary>
    public static string PathFor(string configDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        return Path.Combine(configDirectory, FileName);
    }

    /// <summary>写标记（供脚本之外的路径使用，如单元测试与非 Windows 的手动安装）。</summary>
    public static void Save(string configDirectory, string version, DateTimeOffset time)
    {
        string path = PathFor(configDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string json = JsonSerializer.Serialize(
            new UpdateCompletion { Version = version ?? string.Empty, Time = time },
            SerializerOptions);
        File.WriteAllText(path, json);
    }

    /// <summary>读取并删除标记。没有标记或内容损坏时返回 false（同样会把坏文件清掉）。</summary>
    public static bool TryConsume(string configDirectory, out UpdateCompletion? completion)
    {
        completion = null;
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            return false;
        }

        string path = PathFor(configDirectory);
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            string json = File.ReadAllText(path);
            completion = JsonSerializer.Deserialize<UpdateCompletion>(json, SerializerOptions);
            return completion is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 删不掉不影响本次提示，下次启动会再读一次（TryConsume 幂等）
        }
    }
}
