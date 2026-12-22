using MaaYYS.Engine.Execution;
using MaaYYS.Engine.Logging;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// 队列结束汇总文案（P6.21）。参考图里这条提示是用户回头查「这轮哪几条挂了」的唯一入口，
/// 措辞、换行、用时格式都得钉死，不然改一行代码就悄悄变了。
/// </summary>
public sealed class RunSummaryTextTests
{
    [Fact]
    public void Build_AllSucceeded_SaysAllDone()
    {
        (LogLevel level, string message) = RunSummaryText.Build(
            ExecutionOutcome.Completed,
            failures: [],
            succeeded: 5);

        Assert.Equal(LogLevel.Info, level);
        Assert.Equal("任务已结束，5 个任务全部完成。", message);
    }

    [Fact]
    public void Build_AllSucceeded_WithSkipped_AppendsCount()
    {
        var (_, message) = RunSummaryText.Build(
            ExecutionOutcome.Completed,
            failures: [],
            succeeded: 4,
            skipped: 2);

        Assert.Equal("任务已结束，4 个任务全部完成。（跳过 2 个）", message);
    }

    [Fact]
    public void Build_WithElapsed_UsesMaaFinalCard()
    {
        (LogLevel level, string message) = RunSummaryText.Build(
            ExecutionOutcome.Completed,
            failures: [],
            succeeded: 3,
            elapsed: TimeSpan.FromSeconds(12 * 60 + 2));

        // 对齐 MAA 收尾卡片：「任务已全部完成！」+「(用时 0h 12m 2s)」分两行
        Assert.Equal(LogLevel.Info, level);
        Assert.Equal("任务已全部完成！\n(用时 0h 12m 2s)", message);
    }

    [Fact]
    public void Build_WithFailures_ListsEachTaskAndDuration()
    {
        (LogLevel level, string message) = RunSummaryText.Build(
            ExecutionOutcome.Completed,
            [new RunSummaryFailure("开始唤醒", TimeSpan.FromSeconds(16 * 60 + 51)),
             new RunSummaryFailure("自动御魂", TimeSpan.FromSeconds(19))],
            succeeded: 3);

        Assert.Equal(LogLevel.Error, level);

        // 与参考图一致：标题行 + 每条「任务名 / (用时 …)」两行
        Assert.Equal(
            "任务已结束，以下任务出现错误：\n开始唤醒\n(用时 0h 16m 51s)\n自动御魂\n(用时 0h 0m 19s)",
            message);
    }

    [Fact]
    public void Build_FailureWithoutDuration_OmitsDurationLine()
    {
        var (_, message) = RunSummaryText.Build(
            ExecutionOutcome.Completed,
            [new RunSummaryFailure("自动地鬼", Duration: null)],
            succeeded: 1);

        Assert.Equal("任务已结束，以下任务出现错误：\n自动地鬼", message);
    }

    [Fact]
    public void Build_StoppedOrPaused_DoesNotPretendToBeFinished()
    {
        (LogLevel stoppedLevel, string stopped) = RunSummaryText.Build(
            ExecutionOutcome.Stopped, [new RunSummaryFailure("自动公招", TimeSpan.FromSeconds(3))], 1);
        (LogLevel pausedLevel, string paused) = RunSummaryText.Build(ExecutionOutcome.Paused, [], 1);

        // 用户自己按的停止：列表里此刻只有「正在跑的那条」，列成错误清单会误导
        Assert.Equal(LogLevel.Warn, stoppedLevel);
        Assert.Equal("任务已停止。", stopped);
        Assert.Equal(LogLevel.Warn, pausedLevel);
        Assert.Equal("任务已暂停。", paused);
    }

    [Fact]
    public void Build_ExecutionError_ReportsTheReason()
    {
        (LogLevel level, string message) = RunSummaryText.Build(
            ExecutionOutcome.Completed, [], 0, error: "引擎未就绪");

        Assert.Equal(LogLevel.Error, level);
        Assert.Equal("任务已结束，执行出错：引擎未就绪", message);
    }

    [Theory]
    [InlineData(0, 0, 19, "0h 0m 19s")]
    [InlineData(0, 16, 51, "0h 16m 51s")]
    [InlineData(2, 5, 7, "2h 5m 7s")]
    public void FormatDuration_UsesMaaStyle(int hours, int minutes, int seconds, string expected)
    {
        Assert.Equal(
            expected,
            RunSummaryText.FormatDuration(new TimeSpan(hours, minutes, seconds)));
    }
}
