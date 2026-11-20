using MaaYYS.Engine.Config;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// 新手引导的进度状态机（P6.4 第四批）。
/// 这些判定决定「下次启动要不要挡住用户」，错了要么每次都弹（烦），要么永远不弹（等于没做），
/// 所以每一步都用断言钉死。
/// </summary>
public class GuideSettingsTests
{
    [Fact]
    public void Fresh_NeverSeen_AutoStarts()
    {
        var guide = new GuideSettings();
        guide.Sanitize();

        Assert.True(guide.ShouldAutoStart);
        Assert.Equal(GuideSettings.CurrentVersion, guide.Version);
        Assert.Equal(0, guide.StepIndex);
    }

    [Fact]
    public void Skip_StopsAutoStart_AndIsDistinctFromCompleted()
    {
        var guide = new GuideSettings();
        guide.Begin(2);
        guide.Skip();

        Assert.False(guide.ShouldAutoStart);
        Assert.False(guide.Completed);   // 跳过 ≠ 看完：设置页要说清是哪种
        Assert.True(guide.Skipped);
        Assert.False(guide.Started);
        Assert.Equal(0, guide.StepIndex);
    }

    [Fact]
    public void Finish_StopsAutoStart()
    {
        var guide = new GuideSettings();
        guide.Begin();
        guide.Finish();

        Assert.False(guide.ShouldAutoStart);
        Assert.True(guide.Completed);
        Assert.False(guide.Skipped);
    }

    [Fact]
    public void Begin_ResumesFromStep_MarkedBeforeQuit()
    {
        var guide = new GuideSettings();
        guide.Begin();
        guide.MarkStep(3);

        // 中途关掉程序：下次 Begin() 不带步号应从第 3 步续播，而不是从头再来
        guide.Begin();

        Assert.Equal(3, guide.StepIndex);
        Assert.True(guide.Started);
    }

    [Fact]
    public void Begin_WithExplicitStep_OverridesResume()
    {
        var guide = new GuideSettings();
        guide.Begin();
        guide.MarkStep(3);

        guide.Begin(0);

        Assert.Equal(0, guide.StepIndex);
    }

    [Fact]
    public void Fresh_Begin_StartsAtZero_NotAtStaleIndex()
    {
        var guide = new GuideSettings { StepIndex = 5 };  // 上次结束没清干净
        guide.Sanitize();

        guide.Begin();

        Assert.Equal(0, guide.StepIndex);
    }

    [Fact]
    public void MarkStep_IgoredWhenNotStarted()
    {
        var guide = new GuideSettings();
        guide.MarkStep(4);

        Assert.Equal(0, guide.StepIndex);
    }

    [Fact]
    public void Sanitize_ClampsStepIndex()
    {
        Assert.Equal(0, Sanitized(new GuideSettings { Started = true, StepIndex = -7 }).StepIndex);
        Assert.Equal(GuideSettings.MaxStepIndex, Sanitized(new GuideSettings { Started = true, StepIndex = 9999 }).StepIndex);
    }

    [Fact]
    public void Sanitize_CompletedWins_OverContradictingSkipped()
    {
        GuideSettings guide = Sanitized(new GuideSettings { Completed = true, Skipped = true, Started = true, StepIndex = 2 });

        Assert.True(guide.Completed);
        Assert.False(guide.Skipped);
        Assert.False(guide.Started);
        Assert.Equal(0, guide.StepIndex);
    }

    [Fact]
    public void Sanitize_NewerGuide_ResetsOnlyThoseWhoNeverSawIt()
    {
        // 步骤改版：没看完的人从头看新版（Version = 0 模拟上一版配置里写的值）
        GuideSettings pending = Sanitized(new GuideSettings { Version = 0, Started = true, StepIndex = 4 });
        Assert.False(pending.Started);
        Assert.Equal(0, pending.StepIndex);
        Assert.Equal(GuideSettings.CurrentVersion, pending.Version);

        // 已经看完的人只把版本号对齐 —— 不为新版再把人叫回来
        GuideSettings done = Sanitized(new GuideSettings { Version = 0, Completed = true });
        Assert.True(done.Completed);
        Assert.False(done.ShouldAutoStart);
        Assert.Equal(GuideSettings.CurrentVersion, done.Version);
    }

    [Fact]
    public void Reset_ClearsEverything()
    {
        var guide = new GuideSettings();
        guide.Begin(2);
        guide.Skip();

        guide.Reset();

        Assert.True(guide.ShouldAutoStart);
        Assert.False(guide.Completed);
        Assert.False(guide.Skipped);
        Assert.Equal(GuideSettings.CurrentVersion, guide.Version);
    }

    [Fact]
    public void AppSettings_Sanitized_SeedsGuideVersion()
    {
        AppSettings settings = new AppSettings().Sanitized();

        Assert.NotNull(settings.Guide);
        Assert.Equal(GuideSettings.CurrentVersion, settings.Guide.Version);
        Assert.True(settings.Guide.ShouldAutoStart);
    }

    [Fact]
    public void AppSettings_CopyFrom_KeepsNestedGuideInstance()
    {
        var settings = new AppSettings();
        GuideSettings reference = settings.Guide;
        settings.Guide.Completed = true;

        settings.CopyFrom(new AppSettings { Guide = new GuideSettings { Skipped = true } });

        Assert.Same(reference, settings.Guide);
        Assert.True(settings.Guide.Skipped);
    }

    private static GuideSettings Sanitized(GuideSettings guide)
    {
        guide.Sanitize();
        return guide;
    }
}
