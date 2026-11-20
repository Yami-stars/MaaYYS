using System.Text.Json.Serialization;

namespace MaaYYS.Engine.Config;

/// <summary>
/// 一个定时时段（定时执行页，对标 MAA 的「定时 1…8」）。
/// <para>
/// 只存「要不要跑 / 几点跑 / 跑哪个配置组」三件事；周计划固定为每天，
/// 需要更细的周计划走「定时任务」页编辑同一条 <see cref="Scheduling.TimerEntry"/>。
/// </para>
/// </summary>
public sealed class ScheduledSlot
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("hour")]
    public int Hour { get; set; }

    [JsonPropertyName("minute")]
    public int Minute { get; set; }

    /// <summary>绑定的配置组名；空 = 用当前选中的配置组。</summary>
    [JsonPropertyName("configuration")]
    public string Configuration { get; set; } = string.Empty;

    public ScheduledSlot Sanitize()
    {
        Hour = Math.Clamp(Hour, 0, 23);
        Minute = Math.Clamp(Minute, 0, 59);
        Configuration ??= string.Empty;
        return this;
    }

    public ScheduledSlot Clone() => new()
    {
        Enabled = Enabled,
        Hour = Hour,
        Minute = Minute,
        Configuration = Configuration,
    };
}

/// <summary>
/// 定时执行（全局配置）：8 个固定时段 + 四个开关。
/// <para>
/// 与「定时任务」页的关系：这一页是**批量的固定 8 格编辑器**，保存时把每个启用的时段
/// 同步成一条 <see cref="Scheduling.TimerEntry"/>（Id 固定为 <c>scheduled-1…8</c>），
/// 由既有的 <see cref="Scheduling.TimerScheduler"/> 轮询执行；两页编辑的是同一批条目，
/// 所以在这里改完，定时任务页会立刻看到。
/// </para>
/// </summary>
public sealed class ScheduledRunSettings
{
    /// <summary>固定格数，与界面一一对应。</summary>
    public const int SlotCount = 8;

    /// <summary>同步到定时任务里的条目 Id 前缀。</summary>
    public const string SlotIdPrefix = "scheduled-";

    /// <summary>定时启动前尝试唤醒计算机（休眠中也能到点启动）。</summary>
    [JsonPropertyName("wake_before_start")]
    public bool WakeBeforeStart { get; set; }

    /// <summary>强制定时启动：到点已有队列在跑，先停再启。</summary>
    [JsonPropertyName("force_start")]
    public bool ForceStart { get; set; }

    /// <summary>定时执行前发送系统通知。</summary>
    [JsonPropertyName("notify_before_start")]
    public bool NotifyBeforeStart { get; set; }

    /// <summary>
    /// 自定义配置选择：勾上后每个时段可以单独指定配置组；
    /// 不勾则统一跑「启动时选中」的那个配置组（时段里存的组名被忽略）。
    /// </summary>
    [JsonPropertyName("custom_configuration")]
    public bool CustomConfiguration { get; set; } = true;

    /// <summary>8 个时段（顺序即界面顺序）。</summary>
    [JsonPropertyName("slots")]
    public List<ScheduledSlot> Slots { get; set; } = CreateDefaultSlots();

    /// <summary>某个时段的条目 Id。</summary>
    public static string SlotId(int index) => $"{SlotIdPrefix}{index + 1}";

    /// <summary>默认 8 格：沿用 MAA 的常见分布，全部关闭。</summary>
    public static List<ScheduledSlot> CreateDefaultSlots()
    {
        int[,] defaults =
        {
            { 9, 0 }, { 15, 0 }, { 21, 0 }, { 17, 30 },
            { 20, 0 }, { 22, 0 }, { 18, 0 }, { 21, 0 },
        };

        var slots = new List<ScheduledSlot>(SlotCount);
        for (int i = 0; i < SlotCount; i++)
        {
            slots.Add(new ScheduledSlot { Hour = defaults[i, 0], Minute = defaults[i, 1] });
        }

        return slots;
    }

    /// <summary>补齐/裁剪到 8 格，并夹取每个时段的时间。</summary>
    public ScheduledRunSettings Sanitize()
    {
        Slots ??= [];

        while (Slots.Count < SlotCount)
        {
            Slots.Add(new ScheduledSlot());
        }

        if (Slots.Count > SlotCount)
        {
            Slots.RemoveRange(SlotCount, Slots.Count - SlotCount);
        }

        foreach (ScheduledSlot slot in Slots)
        {
            slot?.Sanitize();
        }

        return this;
    }

    public ScheduledRunSettings Clone() => new ScheduledRunSettings().CopyFrom(this);

    /// <summary>逐格原地赋值，保持集合实例稳定（界面绑定不重建）。</summary>
    public ScheduledRunSettings CopyFrom(ScheduledRunSettings? other)
    {
        WakeBeforeStart = other?.WakeBeforeStart ?? false;
        ForceStart = other?.ForceStart ?? false;
        NotifyBeforeStart = other?.NotifyBeforeStart ?? false;
        CustomConfiguration = other?.CustomConfiguration ?? true;

        Slots ??= [];

        List<ScheduledSlot> source = other?.Slots ?? [];
        while (Slots.Count < SlotCount)
        {
            Slots.Add(new ScheduledSlot());
        }

        for (int i = 0; i < SlotCount; i++)
        {
            ScheduledSlot target = Slots[i];
            if (i < source.Count && source[i] is not null)
            {
                ScheduledSlot item = source[i];
                target.Enabled = item.Enabled;
                target.Hour = item.Hour;
                target.Minute = item.Minute;
                target.Configuration = item.Configuration;
            }
            else
            {
                target.Enabled = false;
            }
        }

        return this;
    }
}
