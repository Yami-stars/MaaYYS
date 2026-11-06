using MaaYys.Engine.Announcement;
using MaaYys.Engine.Config;
using MaaYys.Engine.Logging;
using MaaYys.Engine.Localization;

namespace MaaYys.App.Services;

/// <summary>
/// 公告（P6.3）：拉取远端公告并在设置页展示。
/// <para>
/// 三种取数时机：启动后（可关）、设置页手动刷新、以及超过 <see cref="AnnouncementSettings.IntervalHours"/>
/// 后的下一次启动。成功的内容留在内存里，下次拉取失败时仍然显示上一份，并附上失败原因——
/// 网络抖一下不该让公告区变成一片空白。
/// </para>
/// </summary>
public sealed class AnnouncementService : IDisposable
{
    private readonly InstanceWorkspace _workspace;
    private readonly AnnouncementFeed _feed = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    private AnnouncementResult? _last;
    private string? _lastError;
    private bool _disposed;

    public AnnouncementService(InstanceWorkspace workspace)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
    }

    /// <summary>最近一次成功的结果（可能为 null，表示还没拉过）。</summary>
    public AnnouncementResult? Last => _last;

    /// <summary>最近一次失败原因（成功后清空）。</summary>
    public string? LastError => _lastError;

    /// <summary>当前要展示的公告条目（失败时仍是上一次成功的内容）。</summary>
    public IReadOnlyList<AnnouncementItem> Items => _last?.Items ?? [];

    /// <summary>是否正在拉取。</summary>
    public bool IsFetching { get; private set; }

    /// <summary>拉取完成（成功或失败都会触发，UI 据此刷新）。</summary>
    public event EventHandler? Updated;

    /// <summary>立即拉取一次（手动刷新走这里）。</summary>
    public async Task<AnnouncementResult> RefreshAsync(CancellationToken cancellationToken = default)
    {
        AnnouncementSettings settings = _workspace.Configurations.Settings.Announcement;

        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            // 已有一次在飞，避免连点刷新打出一堆并发请求
            return _last ?? AnnouncementResult.Fail(Strings.T("Code.AnnouncementService.002", "正在拉取中"), DateTimeOffset.Now);
        }

        try
        {
            IsFetching = true;
            Updated?.Invoke(this, EventArgs.Empty);

            AnnouncementResult result = await _feed
                .FetchAsync(settings.SourceUrl, cancellationToken)
                .ConfigureAwait(false);

            if (result.Success)
            {
                _last = result;
                _lastError = null;
                settings.LastFetchedAt = result.FetchedAt.ToString("yyyy-MM-dd HH:mm:ss");

                _workspace.Configurations.UpdateSettings(_workspace.Configurations.Settings);

                _workspace.Log.Write(
                    LogLevel.Info,
                    "Announce",
                    result.Items.Count == 0
                        ? Strings.T("Code.AnnouncementService.003", "公告已刷新：暂无公告")
                        : string.Format(Strings.T("Code.AnnouncementService.004", "公告已刷新：{0} 条"), result.Items.Count),
                    "announcement");
            }
            else
            {
                _lastError = result.Error;
                _workspace.Log.Write(LogLevel.Warn, "Announce", string.Format(Strings.T("Code.AnnouncementService.001", "公告拉取失败：{0}"), result.Error), "announcement");
            }

            return result;
        }
        finally
        {
            IsFetching = false;
            _gate.Release();
            Updated?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 启动时的条件拉取：开了自动检查、且从未拉过或已超过间隔才发请求。
    /// 返回是否真的发了请求。
    /// </summary>
    public async Task<bool> RefreshIfDueAsync(CancellationToken cancellationToken = default)
    {
        AnnouncementSettings settings = _workspace.Configurations.Settings.Announcement;
        if (!settings.Enabled || !settings.AutoCheckOnStart)
        {
            return false;
        }

        if (settings.IntervalHours > 0 &&
            DateTimeOffset.TryParse(settings.LastFetchedAt, out DateTimeOffset last) &&
            DateTimeOffset.Now - last < TimeSpan.FromHours(settings.IntervalHours))
        {
            return false;
        }

        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _feed.Dispose();
        _gate.Dispose();
    }
}
