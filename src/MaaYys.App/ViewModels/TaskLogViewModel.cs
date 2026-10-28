using System.Collections.ObjectModel;
using System.Windows.Threading;
using MaaYys.App.Services;
using MaaYys.Engine.Logging;

namespace MaaYys.App.ViewModels;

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
            if (IsTaskFlow(entry))
            {
                Rows.Add(new TaskLogRow(entry));
            }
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
                Rows.Add(new TaskLogRow(entry));
            }
        }

        _seenVersion = buffer.Version;
        _seenSeq = buffer.LastSeq;
        BatchAppended?.Invoke(this, EventArgs.Empty);
    }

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
    /// 白名单，而不是黑名单：只有队列自己写的 <c>queue</c> 分类和引擎的原生任务事件
    /// （<c>Tasker.Task.*</c>）算任务流程。远程控制、通知、后置脚本、资源加载、生命周期这些
    /// 即便出现在运行期间也不该混进来 —— 用黑名单总会有漏网的（实测「远程控制已关闭」
    /// 就因为没有路径、又来自 Runner 之外的来源而漏进列表）。
    /// </para>
    /// <para>只保留信息级及以上；正文里带完整文件路径的（脚本路径等）一律不显示。</para>
    /// </summary>
    private static bool IsTaskFlow(LogEntry e)
    {
        bool isTaskFlow = e.Category.StartsWith("Tasker.Task", StringComparison.Ordinal)
                          || string.Equals(e.Category, "queue", StringComparison.Ordinal);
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
