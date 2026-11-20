using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MaaYYS.App.Services;
using MaaYYS.Engine.Announcement;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.ViewModels;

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
    private string _statusText = Strings.T("Code.AnnouncementSettingsViewModel.001", "尚未拉取");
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
                return Strings.T("Code.AnnouncementSettingsViewModel.002", "工作区未加载");
            }

            if (_service.LastError is { Length: > 0 } error)
            {
                return string.Format(Strings.T("Code.AnnouncementSettingsViewModel.003", "拉取失败：{0}"), error);
            }

            return _service.Last is null ? Strings.T("Code.AnnouncementSettingsViewModel.007", "还没有拉取过公告") : Strings.T("Code.AnnouncementSettingsViewModel.008", "暂无公告");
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
        StatusText = Strings.T("Code.AnnouncementSettingsViewModel.004", "正在拉取…");

        try
        {
            AnnouncementResult result = await _service.RefreshAsync();
            StatusText = result.Success
                ? string.Format(Strings.T("Code.AnnouncementSettingsViewModel.009", "已更新（{0:HH:mm:ss}，{1} 条）"), DateTime.Now, result.Items.Count)
                : string.Format(Strings.T("Code.AnnouncementSettingsViewModel.003", "拉取失败：{0}"), result.Error);
            if (!result.Success)
            {
                Message = StatusText;
            }
        }
        catch (Exception ex)
        {
            StatusText = string.Format(Strings.T("Code.AnnouncementSettingsViewModel.005", "拉取异常：{0}"), ex.Message);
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
                StatusText = string.Format(Strings.T("Code.AnnouncementSettingsViewModel.006", "上次成功拉取：{0:yyyy-MM-dd HH:mm}（{1} 条）"), last.FetchedAt, last.Items.Count);
            }
            else if (_service.LastError is { Length: > 0 } error)
            {
                StatusText = string.Format(Strings.T("Code.AnnouncementSettingsViewModel.003", "拉取失败：{0}"), error);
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
