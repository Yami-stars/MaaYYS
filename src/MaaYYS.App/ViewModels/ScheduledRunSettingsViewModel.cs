using System.Collections.ObjectModel;
using System.Linq;
using MaaYYS.App.Services;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;
using MaaYYS.Engine.Scheduling;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// 设置页「定时执行」（全局配置）：8 个固定时段 + 四个开关，对标 MAA 的同名页。
/// <para>
/// 这一页不另立调度系统：每次改动都把启用的时段**同步成 <see cref="TimerEntry"/>**
/// （Id 固定 <c>scheduled-N</c>），交给既有的 <see cref="TimerScheduler"/> 轮询执行，
/// 所以「定时任务」页能看到同一条数据，关掉程序再开也不会丢。
/// </para>
/// </summary>
public sealed class ScheduledRunSettingsViewModel : SettingsSectionViewModel
{
    /// <summary>数字轮用的时/分候选。</summary>
    public static readonly int[] HourOptions = Enumerable.Range(0, 24).ToArray();

    public static readonly int[] MinuteOptions = Enumerable.Range(0, 60).ToArray();

    public ScheduledRunSettingsViewModel()
        : this(null)
    {
    }

    public ScheduledRunSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        for (int i = 0; i < ScheduledRunSettings.SlotCount; i++)
        {
            Slots.Add(new ScheduledSlotViewModel(this, i));
        }

        Reload();

        if (workspace is not null)
        {
            workspace.Configurations.Changed += OnConfigurationsChanged;
        }
    }

    /// <summary>8 个时段。</summary>
    public ObservableCollection<ScheduledSlotViewModel> Slots { get; } = [];

    /// <summary>可选配置组：与「切换配置」页同一份数据（<see cref="ConfigurationStore.Configurations"/>）。</summary>
    public ObservableCollection<string> Configurations { get; } = [];

    /// <summary>没选过 / 原配置组被删时的兜底值。</summary>
    private string FallbackConfiguration =>
        Workspace?.Configurations.CurrentConfiguration?.Name ?? ConfigurationStore.DefaultName;

    // ---- 四个开关 ----

    /// <summary>定时启动前尝试唤醒计算机。</summary>
    public bool WakeBeforeStart
    {
        get => Settings.ScheduledRun.WakeBeforeStart;
        set
        {
            if (value == Settings.ScheduledRun.WakeBeforeStart)
            {
                return;
            }

            Settings.ScheduledRun.WakeBeforeStart = value;
            Save();
            Log(value
                ? Strings.T("Code.ScheduledRunSettingsViewModel.001", "定时执行：已开启「唤醒计算机」")
                : Strings.T("Code.ScheduledRunSettingsViewModel.002", "定时执行：已关闭「唤醒计算机」"));
        }
    }

    /// <summary>强制定时启动（到点有队列在跑就先停再启）。</summary>
    public bool ForceStart
    {
        get => Settings.ScheduledRun.ForceStart;
        set
        {
            if (value == Settings.ScheduledRun.ForceStart)
            {
                return;
            }

            Settings.ScheduledRun.ForceStart = value;
            Save();
        }
    }

    /// <summary>定时执行前发送系统通知。</summary>
    public bool NotifyBeforeStart
    {
        get => Settings.ScheduledRun.NotifyBeforeStart;
        set
        {
            if (value == Settings.ScheduledRun.NotifyBeforeStart)
            {
                return;
            }

            Settings.ScheduledRun.NotifyBeforeStart = value;
            Save();
        }
    }

    /// <summary>自定义配置选择：到点是否把「当前配置组」也切到该时段选的组（关掉则只按该组运行、不改当前配置）。</summary>
    public bool CustomConfiguration
    {
        get => Settings.ScheduledRun.CustomConfiguration;
        set
        {
            if (value == Settings.ScheduledRun.CustomConfiguration)
            {
                return;
            }

            Settings.ScheduledRun.CustomConfiguration = value;
            Save();
        }
    }

    /// <summary>已启用的时段数量（摘要用）。</summary>
    public string Summary
    {
        get
        {
            int enabled = Slots.Count(s => s.IsEnabled);
            return enabled == 0
                ? Strings.T("Code.ScheduledRunSettingsViewModel.003", "当前没有启用任何时段")
                : string.Format(
                    Strings.T("Code.ScheduledRunSettingsViewModel.004", "已启用 {0} 个时段，到点自动启动对应配置组"),
                    enabled);
        }
    }

    /// <summary>把界面值写回设置并同步调度条目。</summary>
    internal void ApplySlot(int index)
    {
        if (index < 0 || index >= Slots.Count)
        {
            return;
        }

        ScheduledSlot target = Settings.ScheduledRun.Slots[index];
        ScheduledSlotViewModel vm = Slots[index];
        target.Enabled = vm.IsEnabled;
        target.Hour = vm.Hour;
        target.Minute = vm.Minute;
        target.Configuration = string.IsNullOrWhiteSpace(vm.Configuration)
            ? ConfigurationStore.DefaultName
            : vm.Configuration;

        Save();
        OnPropertyChanged(nameof(Summary));
    }

    private void Save()
    {
        SaveSettings();
        SyncTimers();
        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>把 8 个时段同步成 TimerEntry（启用的写入/更新，关闭的删除）。</summary>
    private void SyncTimers()
    {
        if (Workspace is null)
        {
            return;
        }

        for (int i = 0; i < Slots.Count; i++)
        {
            ScheduledSlotViewModel slot = Slots[i];
            string id = ScheduledRunSettings.SlotId(i);
            TimerEntry? existing = Workspace.Configurations.Timers
                .FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));

            if (!slot.IsEnabled)
            {
                if (existing is not null)
                {
                    Workspace.Configurations.RemoveTimer(id);
                }

                continue;
            }

            var entry = new TimerEntry
            {
                Id = id,
                Label = string.Format(Strings.T("Code.ScheduledRunSettingsViewModel.005", "定时 {0}"), i + 1),
                Hour = slot.Hour,
                Minute = slot.Minute,
                Configuration = ResolveConfiguration(slot),
                Enabled = true,
                Weekdays = TimerRules.AllWeekdays,
                ForceStart = Settings.ScheduledRun.ForceStart,
                LastFiredKey = existing?.LastFiredKey,
            };

            if (existing is null)
            {
                Workspace.Configurations.AddTimer(entry);
            }
            else
            {
                Workspace.Configurations.UpdateTimer(entry);
            }
        }
    }

    /// <summary>时段要跑的配置组：始终用该时段选的那一个（没选过就跟随当前配置组）。</summary>
    private string ResolveConfiguration(ScheduledSlotViewModel slot)
        => string.IsNullOrWhiteSpace(slot.Configuration) ? FallbackConfiguration : slot.Configuration;

    /// <summary>从已存的定时条目回填界面（首次进入 / 外部改动后）。</summary>
    private void Reload()
    {
        Settings.ScheduledRun.Sanitize();

        RefreshConfigurations();

        for (int i = 0; i < Slots.Count; i++)
        {
            ScheduledSlot stored = Settings.ScheduledRun.Slots[i];
            string id = ScheduledRunSettings.SlotId(i);
            TimerEntry? entry = Workspace?.Configurations.Timers
                .FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));

            long fired = 0;
            string configuration = entry?.Configuration ?? stored.Configuration;
            if (string.IsNullOrWhiteSpace(configuration) || !Configurations.Contains(configuration))
            {
                configuration = Configurations.Contains(FallbackConfiguration)
                    ? FallbackConfiguration
                    : ConfigurationStore.DefaultName;
            }

            Slots[i].Load(
                entry?.Enabled ?? stored.Enabled,
                entry?.Hour ?? stored.Hour,
                entry?.Minute ?? stored.Minute,
                configuration,
                fired);
        }

        OnPropertyChanged(nameof(Summary));
    }

    private void RefreshConfigurations()
    {
        // 与「切换配置」页同一份候选：这里只列真实存在的配置组，不再有「跟随当前配置组」这种伪选项
        List<string> wanted = [];

        if (Workspace is not null)
        {
            foreach (string name in Workspace.Configurations.Configurations.Select(g => g.Name))
            {
                if (!string.IsNullOrWhiteSpace(name) && !wanted.Contains(name))
                {
                    wanted.Add(name);
                }
            }
        }

        if (wanted.Count == 0)
        {
            // 设计时 / 还没有工作区：至少显示默认组，免得下拉空着
            wanted.Add(ConfigurationStore.DefaultName);
        }

        // 内容没变就不动集合：每改一次开关都会走到这里，空跑一次 Clear/Add 会让
        // 8 个共用同一个集合的下拉重新生成容器，容易闪、还出现重复行（实测踩到过）
        if (Configurations.SequenceEqual(wanted))
        {
            return;
        }

        Configurations.Clear();
        foreach (string name in wanted)
        {
            Configurations.Add(name);
        }
    }

    private void OnConfigurationsChanged(object? sender, EventArgs e)
    {
        // 走 Reload 而不是只刷候选：配置组被删 / 被改名后，时段里存的名字可能已经不存在，
        // 这时下拉的 SelectedItem 不在 ItemsSource 里，WPF 会显示成一个空白框。
        Reload();
    }

}

/// <summary>一个「定时 N」格子的界面状态。</summary>
public sealed class ScheduledSlotViewModel : ViewModelBase
{
    private readonly ScheduledRunSettingsViewModel _owner;
    private readonly int _index;

    private bool _isEnabled;
    private int _hour;
    private int _minute;
    private string _configuration = string.Empty;
    private long _lastFiredTicks;

    public ScheduledSlotViewModel(ScheduledRunSettingsViewModel owner, int index)
    {
        _owner = owner;
        _index = index;
    }

    public int Index => _index;

    /// <summary>「定时 1」这类标题。</summary>
    public string Title => string.Format(Strings.T("Code.ScheduledRunSettingsViewModel.005", "定时 {0}"), _index + 1);

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                _owner.ApplySlot(_index);
            }
        }
    }

    public int Hour
    {
        get => _hour;
        set
        {
            if (SetProperty(ref _hour, Math.Clamp(value, 0, 23)))
            {
                _owner.ApplySlot(_index);
            }
        }
    }

    public int Minute
    {
        get => _minute;
        set
        {
            if (SetProperty(ref _minute, Math.Clamp(value, 0, 59)))
            {
                _owner.ApplySlot(_index);
            }
        }
    }

    /// <summary>绑定的配置组（默认 <c>Default</c>，可选列表与「切换配置」页一致）。</summary>
    public string Configuration
    {
        get => _configuration;
        set
        {
            if (SetProperty(ref _configuration, value ?? string.Empty))
            {
                _owner.ApplySlot(_index);
            }
        }
    }

    /// <summary>
    /// 该时段自己的候选列表。不能 8 个 ComboBox 共用同一个 ObservableCollection ——
    /// 它们会共享默认 CollectionView，配置组一多弹出列表就把候选重复渲染好几遍。
    /// </summary>
    public ObservableCollection<string> Configurations { get; } = [];

    public int[] HourOptions => ScheduledRunSettingsViewModel.HourOptions;

    public int[] MinuteOptions => ScheduledRunSettingsViewModel.MinuteOptions;

    /// <summary>最近触发时间（没触发过显示「未执行」）。</summary>
    public string LastFiredText => _lastFiredTicks == 0
        ? Strings.T("Code.ScheduledRunSettingsViewModel.007", "未执行")
        : new DateTime(_lastFiredTicks, DateTimeKind.Local).ToString("MM-dd HH:mm");

    internal void Load(bool enabled, int hour, int minute, string configuration, long lastFiredTicks)
    {
        // 先把候选同步成主列表的最新快照（内容相同就不动，免得正在展开的下拉闪一下）
        if (!Configurations.SequenceEqual(_owner.Configurations))
        {
            Configurations.Clear();
            foreach (string name in _owner.Configurations)
            {
                Configurations.Add(name);
            }
        }

        _isEnabled = enabled;
        _hour = Math.Clamp(hour, 0, 23);
        _minute = Math.Clamp(minute, 0, 59);
        _configuration = configuration ?? string.Empty;
        _lastFiredTicks = lastFiredTicks;

        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(Hour));
        OnPropertyChanged(nameof(Minute));
        OnPropertyChanged(nameof(Configuration));
        OnPropertyChanged(nameof(LastFiredText));
    }
}
