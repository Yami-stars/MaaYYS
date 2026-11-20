using MaaYYS.Engine.Logging;
using MaaYYS.Engine.Update;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// P6.29：更新下载进度的文案与「原地刷新」语义。
/// <para>
/// 这两处都属于「盯着看一眼就以为没问题」的地方：文案少一位小数、进度多刷一行，
/// 都要等到真实下载时才会暴露。用测试钉住，改格式时会立刻失败。
/// </para>
/// </summary>
public sealed class UpdateProgressTests
{
    [Fact]
    public void Format_MatchesMaaStyleLine()
    {
        // 同 MAA 运行日志里的那一行：源名 + 固定省略号 + [已下载/总量 (百分比) 速度]
        string text = UpdateProgressText.Format("GitHub", 534_773, 14_297_088, 23_784.5);

        Assert.Equal("正在使用「GitHub」下载..... [0.510MiB/13.635MiB (3.740%) 23.227 KiB/s]", text);
    }

    [Fact]
    public void Format_UnknownTotal_ShowsDownloadedOnly()
    {
        string text = UpdateProgressText.Format("GitHub", 2_097_152, total: 0, bytesPerSecond: 1_048_576);

        // 总量未知时不写「/0MiB (0.000%)」，那会让人以为卡住了
        Assert.Equal("正在使用「GitHub」下载..... [2.000MiB 1.000 MiB/s]", text);
    }

    [Theory]
    [InlineData(0, "0.000KiB")]
    [InlineData(1024, "1.000KiB")]
    [InlineData(1_048_576, "1.000MiB")]
    public void Size_UsesUnitOfTotal(long bytes, string expected)
    {
        long total = bytes >= 1_048_576 ? bytes : 2048;
        Assert.Equal(expected, UpdateProgressText.Size(bytes, total));
    }

    [Fact]
    public void Rate_SwitchesToMebibyteAboveOneMiBPerSecond()
    {
        Assert.Equal("1023.999 KiB/s", UpdateProgressText.Rate(1_048_575));
        Assert.Equal("1.000 MiB/s", UpdateProgressText.Rate(1_048_576));
    }

    [Fact]
    public void SourceName_MapsGitHubHosts()
    {
        Assert.Equal("GitHub", UpdateProgressText.SourceName("https://github.com/a/b/releases/download/v1/x.zip"));
        Assert.Equal("GitHub", UpdateProgressText.SourceName("https://objects.githubusercontent.com/x.zip"));
        Assert.Equal("mirror.example.com", UpdateProgressText.SourceName("https://mirror.example.com/x.zip"));
        Assert.Equal("更新源", UpdateProgressText.SourceName(null));
        Assert.Equal("更新源", UpdateProgressText.SourceName("not a url"));
    }

    [Fact]
    public void WriteReplaceable_ReplacesTailInsteadOfAppending()
    {
        var buffer = new LogBuffer();

        for (int i = 1; i <= 5; i++)
        {
            buffer.WriteReplaceable(new LogEntry
            {
                Source = "Updater",
                Category = LogCategories.UpdateProgress,
                Message = $"进度 {i}",
            });
        }

        // 五次刷新只留一行 —— 否则一次下载就能把整栏刷满
        Assert.Equal(1, buffer.Count);
        Assert.Equal("进度 5", buffer.Query(LogLevel.Trace, null, null, 10)[0].Message);
    }

    [Fact]
    public void WriteReplaceable_KeepsOtherLinesIntact()
    {
        var buffer = new LogBuffer();
        buffer.Info("Updater", "开始下载", "update");

        buffer.WriteReplaceable(new LogEntry { Source = "Updater", Category = LogCategories.UpdateProgress, Message = "50%" });
        buffer.WriteReplaceable(new LogEntry { Source = "Updater", Category = LogCategories.UpdateProgress, Message = "80%" });

        LogEntry[] rows = buffer.Query(LogLevel.Trace, null, null, 10);

        Assert.Equal(2, rows.Length);
        Assert.Equal("开始下载", rows[0].Message);
        Assert.Equal("80%", rows[1].Message);
    }
}
