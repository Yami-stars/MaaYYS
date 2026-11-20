using MaaYYS.Engine.Update;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// P6.30：「游戏资源已更新。」这条提示的落盘/消费。
/// <para>
/// 这里的坑都不在正常路径上，而在三种边界：标记被读第二次（会每次启动都弹旧提示）、
/// 标记是坏 JSON（会让启动路径抛异常）、时间跨时区（会把凌晨的更新显示成前一天）。
/// </para>
/// </summary>
public sealed class UpdateResultStoreTests : IDisposable
{
    private readonly string _configDir;

    public UpdateResultStoreTests()
    {
        _configDir = Path.Combine(Path.GetTempPath(), "MaaYYSTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_configDir);
    }

    [Fact]
    public void SaveThenConsume_RoundTripsVersionAndTime()
    {
        DateTimeOffset finished = new(2026, 10, 31, 13, 11, 38, TimeSpan.FromHours(8));

        UpdateResultStore.Save(_configDir, "v6.20.1", finished);

        Assert.True(UpdateResultStore.TryConsume(_configDir, out UpdateCompletion? completion));
        Assert.NotNull(completion);
        Assert.Equal("v6.20.1", completion!.Version);
        Assert.Equal(finished, completion.Time);
        Assert.Equal("2026/10/31 13:11:38", completion.TimeText);
    }

    [Fact]
    public void Consume_DeletesMarker_SoSecondStartupIsSilent()
    {
        UpdateResultStore.Save(_configDir, "v6.20.1", DateTimeOffset.Now);

        Assert.True(UpdateResultStore.TryConsume(_configDir, out _));
        Assert.False(File.Exists(UpdateResultStore.PathFor(_configDir)));
        Assert.False(UpdateResultStore.TryConsume(_configDir, out UpdateCompletion? again));
        Assert.Null(again);
    }

    [Fact]
    public void TryConsume_NoMarker_ReturnsFalse()
    {
        Assert.False(UpdateResultStore.TryConsume(_configDir, out UpdateCompletion? completion));
        Assert.Null(completion);
    }

    [Fact]
    public void TryConsume_BrokenJson_ReturnsFalseAndClearsFile()
    {
        string path = UpdateResultStore.PathFor(_configDir);
        File.WriteAllText(path, "{ 这不是 json");

        Assert.False(UpdateResultStore.TryConsume(_configDir, out _));

        // 坏文件必须清掉：留着会让每次启动都白读一遍、也一直不弹「已更新」
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void TryConsume_EmptyDirectoryArgument_ReturnsFalse()
    {
        Assert.False(UpdateResultStore.TryConsume(string.Empty, out _));
    }

    [Fact]
    public void Save_WritesJsonWithSnakeCaseKeys()
    {
        // 标记文件由 apply-update.ps1 用同一套键名写出（脚本里是字面量），
        // 键名漂了脚本写的标记就读不出来 —— 这条断言就是那条契约。
        UpdateResultStore.Save(_configDir, "v6.20.1", DateTimeOffset.Now);
        string json = File.ReadAllText(UpdateResultStore.PathFor(_configDir));

        Assert.Contains("\"version\"", json);
        Assert.Contains("\"finished_at\"", json);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_configDir, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录删不掉不影响断言结果
        }
    }
}
