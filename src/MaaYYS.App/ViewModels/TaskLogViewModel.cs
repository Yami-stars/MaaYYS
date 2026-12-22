using System.Collections.ObjectModel;
using System.Windows.Threading;
using MaaYYS.App.Services;
using MaaYYS.Engine.Logging;

namespace MaaYYS.App.ViewModels;

/// <summary>右侧「运行日志」列表的一行：时间 + 消息，错误/警告着色（需求2）。</summary>
public sealed class TaskLogRow
{
    public TaskLogRow(LogEntry entry)
    {
        TimeText = entry.Time.ToString("HH:mm:ss");
        Message = entry.Message;
        Level = entry.Level;
    }

    public string TimeText { get; }

    public string Message { get; }

    public LogLevel Level { get; }

    public bool IsWarning => Level == LogLevel.Warn;

    public bool IsError => Level == LogLevel.Error;

    /// <summary>是否是可原地刷新的进度行（更新下载），界面上用强调色显示。</summary>
    public bool IsProgress { get; init; }

    /// <summary>
    /// 是否「任务开始」分隔行（P6.40 / D3）：由 Category 判定，与文案语言无关。
    /// <para>
    /// 界面里每条日志是一个小卡片，但「开始执行：自动公招」这类标题如果也套卡片，
    /// 一屏十几个框会糊成一片。对齐 MAA 的做法：标题单独一种形态 —— 两侧各一条横线、
    /// 文字居中，把卡片流分隔成一段一段，读起来才有层次。
    /// </para>
    /// </summary>
    public bool IsDivider { get; init; }

    /// <summary>
    /// 「游戏资源已更新。」这类完成提示（P6.30）：强调色 + 可点，点了跳「设置 → 更新」。
    /// 它和进度行的区别是——进度行会被下一帧覆盖，这条要一直留在日志里。
    /// </summary>
    public bool IsNotice { get; init; }
}

/// <summary>
/// 右侧「运行日志」列表（一键长草页，需求2）：轮询实例日志缓冲，只挑出「任务流程」相关的条目，
/// 过滤掉系统/生命周期消息与文件路径等内部细节，让用户直观看到当前在跑什么。
/// <para>
/// 与 <see cref="LogsViewModel"/> 同样的性能策略：不订阅逐条事件，而是 200ms 轮询
/// <see cref="LogBuffer.Version"/>，无变化时零开销；界面只保留最近 <see cref="MaxRows"/> 行。
/// </para>
/// </summary>
public sealed class TaskLogViewModel : ViewModelBase, IDisposable
{
    /// <summary>界面保留行数。</summary>
    private const int MaxRows = 300;

    private readonly InstanceWorkspace? _workspace;
    private readonly DispatcherTimer? _timer;
    private long _seenVersion = -1;
    private long _seenSeq;
    private bool _disposed;

    public TaskLogViewModel(InstanceWorkspace? workspace)
    {
        _workspace = workspace;
        if (workspace is not null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(200),
            };
            _timer.Tick += OnTick;
            _timer.Start();
        }
    }

    /// <summary>任务流日志行（新增从尾部追加，最新的在最下）。</summary>
    public ObservableCollection<TaskLogRow> Rows { get; } = [];

    /// <summary>一批新行已追加（界面据此滚动到底部）。</summary>
    public event EventHandler? BatchAppended;

    private void OnTick(object? sender, EventArgs e) => Refresh();

    /// <summary>拉增量（无变化时立刻返回）。</summary>
    public void Refresh()
    {
        LogBuffer? buffer = _workspace?.Log;
        if (buffer is null || _disposed)
        {
            return;
        }

        if (buffer.Version == _seenVersion)
        {
            return;
        }

        LogEntry[] fresh = buffer.QuerySince(_seenSeq, LogLevel.Trace, null, null, MaxRows);
        _seenVersion = buffer.Version;
        _seenSeq = buffer.LastSeq;

        if (fresh.Length == 0)
        {
            return;
        }

        // 积压过多（切页/暂停后追赶）时整体重建，避免逐条插入触发大量布局
        if (fresh.Length > 300)
        {
            Rebuild();
            return;
        }

        foreach (LogEntry entry in fresh)
        {
            if (!IsTaskFlow(entry))
            {
                continue;
            }

            // 进度行在缓冲里是「替换上一条」，界面也要替换，否则一次下载会刷满整栏
            if (string.Equals(entry.Category, LogCategories.UpdateProgress, StringComparison.Ordinal)
                && Rows.Count > 0
                && Rows[^1].IsProgress)
            {
                Rows[^1] = CreateRow(entry);
                continue;
            }

            Rows.Add(CreateRow(entry));
        }

        TrimRows();
        BatchAppended?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>按当前过滤条件重建列表。</summary>
    public void Rebuild()
    {
        LogBuffer? buffer = _workspace?.Log;
        Rows.Clear();
        if (buffer is null)
        {
            return;
        }

        foreach (LogEntry entry in buffer.Query(LogLevel.Trace, null, null, MaxRows))
        {
            if (IsTaskFlow(entry))
            {
                Rows.Add(CreateRow(entry));
            }
        }

        _seenVersion = buffer.Version;
        _seenSeq = buffer.LastSeq;
        BatchAppended?.Invoke(this, EventArgs.Empty);
    }

    private static TaskLogRow CreateRow(LogEntry entry) => new(entry)
    {
        IsProgress = string.Equals(entry.Category, LogCategories.UpdateProgress, StringComparison.Ordinal),
        IsNotice = string.Equals(entry.Category, LogCategories.UpdateDone, StringComparison.Ordinal),
        IsDivider = string.Equals(entry.Category, LogCategories.QueueStarted, StringComparison.Ordinal),
    };

    private void TrimRows()
    {
        while (Rows.Count > MaxRows)
        {
            Rows.RemoveAt(0);
        }
    }

    /// <summary>
    /// 判定一条日志是否属于「任务流程」：只保留用户关心的运行进度，过滤掉技术噪音。
    /// <para>
    /// 界面结构对齐 MAA：一条「开始执行」分隔行 + 框架自己的流程消息（找到窗口 / 正在运行中 / 截图耗时）
    /// + 每个任务一条「完成任务 / 任务出错」。
    /// </para>
    /// <para>
    /// 因此三类要挡掉：① <c>Tasker.Task.*</c> 子任务事件（「任务 #200000001 开始：启动游戏」，
    /// 用户看到的只有自己的任务名，内部入口名是噪音）；② <c>queue.detail</c> 技术账
    /// （「Completed · 成功 1 · 失败 0 · 跳过 25」，界面已经有完成行，不需要再说一遍）；
    /// ③ 资源加载、生命周期、远程控制这些即便出现在运行期间也不该混进来 ——
    /// 用黑名单总会有漏网的（实测「远程控制已关闭」就漏进来过）。
    /// </para>
    /// <para>只保留信息级及以上；正文里带完整文件路径的（脚本路径等）一律不显示。</para>
    /// </summary>
    private static bool IsTaskFlow(LogEntry e)
    {
        // P6.29：更新下载进度也要进来看得见 —— 它和任务流程一样是「用户此刻在等的事」，
        // 而且下载期间队列通常正停着，日志栏全靠这行显示「程序还活着」。
        bool isTaskFlow = e.Category == "queue"
                          || string.Equals(e.Category, LogCategories.QueueStarted, StringComparison.Ordinal)
                          || e.Category.StartsWith("update", StringComparison.Ordinal)
                          || string.Equals(e.Category, LogCategories.UpdateProgress, StringComparison.Ordinal);
        if (!isTaskFlow || e.Level < LogLevel.Info)
        {
            return false;
        }

        // 文件路径/清单路径等纯技术信息（带反斜杠或盘符的路径）过滤掉
        return !HasPath(e.Message);
    }

    private static bool HasPath(string text)
        => text.Contains('\\') || text.Contains(":/");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
        }
    }
}
