using System.Text.Json;
using MaaYYS.Engine.Config;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// 定时执行（全局 8 格）：默认 8 格、缺格补齐、多余裁剪、时间夹取、克隆隔离、落盘往返。
/// </summary>
public sealed class ScheduledRunSettingsTests
{
    [Fact]
    public void Defaults_HaveEightSlots_MatchingScreenshotOrder()
    {
        var settings = new ScheduledRunSettings();

        Assert.Equal(ScheduledRunSettings.SlotCount, settings.Slots.Count);
        Assert.Equal(9, settings.Slots[0].Hour);
        Assert.Equal(0, settings.Slots[0].Minute);
        Assert.Equal(17, settings.Slots[3].Hour);
        Assert.Equal(30, settings.Slots[3].Minute);
        Assert.All(settings.Slots, slot => Assert.False(slot.Enabled));
    }

    [Fact]
    public void Sanitize_PadsAndTrimsToEightSlots()
    {
        var settings = new ScheduledRunSettings { Slots = [new ScheduledSlot { Hour = 1 }] };
        settings.Sanitize();
        Assert.Equal(ScheduledRunSettings.SlotCount, settings.Slots.Count);

        var tooMany = new ScheduledRunSettings();
        for (int i = 0; i < 20; i++)
        {
            tooMany.Slots.Add(new ScheduledSlot());
        }

        tooMany.Sanitize();
        Assert.Equal(ScheduledRunSettings.SlotCount, tooMany.Slots.Count);
    }

    [Fact]
    public void Sanitize_ClampsTimeIntoRange()
    {
        var settings = new ScheduledRunSettings
        {
            Slots = [new ScheduledSlot { Hour = 99, Minute = -4 }],
        };

        settings.Sanitize();

        Assert.Equal(23, settings.Slots[0].Hour);
        Assert.Equal(0, settings.Slots[0].Minute);
    }

    [Fact]
    public void Clone_IsDeepAndCopyFrom_KeepsSlotInstances()
    {
        var source = new ScheduledRunSettings { ForceStart = true, CustomConfiguration = true };
        source.Slots[0].Enabled = true;
        source.Slots[0].Configuration = "日常";

        ScheduledRunSettings clone = source.Clone();
        clone.Slots[0].Configuration = "别的";
        Assert.Equal("日常", source.Slots[0].Configuration);

        ScheduledSlot instance = source.Slots[0];
        source.CopyFrom(clone);
        Assert.Same(instance, source.Slots[0]);
        Assert.Equal("别的", source.Slots[0].Configuration);
        Assert.True(source.ForceStart);
    }

    [Fact]
    public void SlotId_IsStableAndOneBased()
    {
        Assert.Equal("scheduled-1", ScheduledRunSettings.SlotId(0));
        Assert.Equal("scheduled-8", ScheduledRunSettings.SlotId(7));
    }

    [Fact]
    public void RoundTripsThroughJson()
    {
        var settings = new AppSettings();
        settings.ScheduledRun.Slots[0].Enabled = true;
        settings.ScheduledRun.Slots[0].Configuration = "日常";
        settings.ScheduledRun.NotifyBeforeStart = true;

        string json = JsonSerializer.Serialize(settings);
        AppSettings? back = JsonSerializer.Deserialize<AppSettings>(json);

        Assert.NotNull(back);
        back!.Sanitized();
        Assert.True(back.ScheduledRun.Slots[0].Enabled);
        Assert.Equal("日常", back.ScheduledRun.Slots[0].Configuration);
        Assert.True(back.ScheduledRun.NotifyBeforeStart);
        Assert.Equal(ScheduledRunSettings.SlotCount, back.ScheduledRun.Slots.Count);
    }
}
