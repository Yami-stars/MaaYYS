using MaaYys.Engine.Logging;

namespace MaaYys.Engine.Execution;

/// <summary>汇总里要列出来的一条失败任务。</summary>
/// <param name="Name">界面显示名（有别名就是别名）。</param>
/// <param name="Duration">这一条实际跑了多久；引擎没给（比如刚开始就挂）时为 null。</param>
public readonly record struct RunSummaryFailure(string Name, TimeSpan? Duration);

/// <summary>
/// 队列跑完后写进运行日志的那条汇总（P6.21，对齐参考图的末尾提示）。
/// <para>
/// 单独成类是为了能单测文案：这条日志是用户回头看「这轮到底哪几条没成」的唯一入口，
/// 措辞和换行都得固定下来，塞在 ViewModel 的私有方法里就只能靠人眼验收。
/// </para>
/// </summary>
public static class RunSummaryText
{
    /// <summary>拼一条汇总：等级 + 正文（正文可能多行，界面按原样换行显示）。</summary>
    public static (LogLevel Level, string Message) Build(
        ExecutionOutcome outcome,
        IReadOnlyList<RunSummaryFailure> failures,
        int succeeded,
        int skipped = 0,
        string? error = null)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            return (LogLevel.Error, $"任务已结束，执行出错：{error}");
        }

        // 停止 / 暂停不是「结束」：这时候没跑到的任务什么状态都没有，
        // 列失败清单会把「自己点的停止」说成「任务出错」。
        if (outcome == ExecutionOutcome.Stopped)
        {
            return (LogLevel.Warn, "任务已停止。");
        }

        if (outcome == ExecutionOutcome.Paused)
        {
            return (LogLevel.Warn, "任务已暂停。");
        }

        if (failures.Count == 0)
        {
            string message = $"任务已结束，{succeeded} 个任务全部完成。";
            if (skipped > 0)
            {
                message += $"（跳过 {skipped} 个）";
            }

            return (LogLevel.Info, message);
        }

        // 参考图的样子：标题一行，然后「任务名 / (用时 …)」两行一组。
        List<string> lines = ["任务已结束，以下任务出现错误："];
        foreach (RunSummaryFailure failure in failures)
        {
            lines.Add(failure.Name);
            if (failure.Duration is { } duration)
            {
                lines.Add($"(用时 {FormatDuration(duration)})");
            }
        }

        return (LogLevel.Error, string.Join('\n', lines));
    }

    /// <summary>耗时文案：对齐参考图的 <c>0h 0m 19s</c>，不是 TimeSpan 的 <c>00:00:19</c>。</summary>
    public static string FormatDuration(TimeSpan span)
        => $"{(int)span.TotalHours}h {span.Minutes}m {span.Seconds}s";
}
