using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MaaYys.App.Services;
using MaaYys.Engine.Announcement;

namespace MaaYys.App.ViewModels;

/// <summary>
/// 公告设置（P6.3）：源地址 + 自动检查 + 手动刷新 + 公告内容。
/// <para>
/// 内容按纯文本渲染（不做 Markdown/HTML 解析）：公告源一旦被改动就能注入脚本的话，
/// 这个页面就成了后门，而它要显示的不过是「今晚维护」这类几行字。
/// </para>
/// </summary>
public sealed class AnnouncementSettingsViewModel : SettingsSectionViewModel, IDisposable
{
    private readonly AnnouncementService? _service;
    private string _statusText = "尚未拉取";
    private bool _isRefreshing;

    public AnnouncementSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        _service = workspace?.Announcements;
        RefreshCommand = new RelayCommand(_ => _ = RefreshAsync(), _ => _service is not null);

        if (_service is not null)
        {
            _service.Updated += OnServiceUpdated;
        }

        LoadItems();
    }

    // ---- 绑定到 settings.announcement 段 ----

    public bool Enabled
    {
        get => Settings.Announcement.Enabled;
        set
        {
            if (value == Settings.Announcement.Enabled)
            {
                return;
            }

            Settings.Announcement.Enabled = value;
            SaveSettings();
        }
    }

    public string SourceUrl
    {
        get => Settings.Announcement.SourceUrl;
        set
        {
            if (value == Settings.Announcement.SourceUrl)
            {
                return;
            }

            Settings.Announcement.SourceUrl = value;
            SaveSettings();
        }
    }

    public bool AutoCheckOnStart
    {
        get => Settings.Announcement.AutoCheckOnStart;
        set
        {
            if (value == Settings.Announcement.AutoCheckOnStart)
            {
                return;
            }

            Settings.Announcement.AutoCheckOnStart = value;
            SaveSettings();
        }
    }

    /// <summary>自动拉取间隔（小时，0 = 只在启动与手动刷新时拉）。</summary>
    public int IntervalHours
    {
        get => Settings.Announcement.IntervalHours;
        set
        {
            if (value == Settings.Announcement.IntervalHours)
            {
                return;
            }

            Settings.Announcement.IntervalHours = value;
            SaveSettings();
        }
    }

    // ---- 展示 ----

    public ObservableCollection<AnnouncementItem> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    public bool HasItems => Items.Count > 0;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>空列表时的提示：区分「没公告」「拉取失败」「还没拉过」。</summary>
    public string EmptyText
    {
        get
        {
            if (_service is null)
            {
                return "工作区未加载";
            }

            if (_service.LastError is { Length: > 0 } error)
            {
                return $"拉取失败：{error}";
            }

            return _service.Last is null ? "还没有拉取过公告" : "暂无公告";
        }
    }

    public ICommand RefreshCommand { get; }

    private async Task RefreshAsync()
    {
        if (_service is null || IsRefreshing)
        {
            return;
        }

        IsRefreshing = true;
        StatusText = "正在拉取…";

        try
        {
            AnnouncementResult result = await _service.RefreshAsync();
            StatusText = result.Success
                ? $"已更新（{DateTime.Now:HH:mm:ss}，{result.Items.Count} 条）"
                : $"拉取失败：{result.Error}";
            if (!result.Success)
            {
                Message = StatusText;
            }
        }
        catch (Exception ex)
        {
            StatusText = $"拉取异常：{ex.Message}";
        }
        finally
        {
            IsRefreshing = false;
            LoadItems();
        }
    }

    private void OnServiceUpdated(object? sender, EventArgs e)
    {
        Dispatcher dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        if (dispatcher.CheckAccess())
        {
            LoadItems();
        }
        else
        {
            dispatcher.BeginInvoke(LoadItems);
        }
    }

    private void LoadItems()
    {
        Items.Clear();

        if (_service is not null)
        {
            foreach (AnnouncementItem item in _service.Items)
            {
                Items.Add(item);
            }

            if (_service.Last is { } last)
            {
                StatusText = $"上次成功拉取：{last.FetchedAt:yyyy-MM-dd HH:mm}（{last.Items.Count} 条）";
            }
            else if (_service.LastError is { Length: > 0 } error)
            {
                StatusText = $"拉取失败：{error}";
            }
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(EmptyText));
    }

    public void Dispose()
    {
        if (_service is not null)
        {
            _service.Updated -= OnServiceUpdated;
        }
    }
}
