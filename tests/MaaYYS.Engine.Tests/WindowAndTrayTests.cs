using System.Text.Json;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Ui;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// P6.4 第二批：窗口记忆与托盘行为。
/// <para>
/// 重点不在「能存能读」，而在**读回来之后窗口还在不在能看见的地方**——
/// 显示器被拔掉、坐标被手改成垃圾值、尺寸被写成 0，任何一种都不能让窗口跑到屏幕外。
/// </para>
/// </summary>
public sealed class WindowAndTrayTests
{
    private static readonly ScreenArea Primary = new(0, 0, 1920, 1040);

    private static readonly ScreenArea Secondary = new(1920, 0, 2560, 1400);

    // ---------- 窗口摆放 ----------

    [Fact]
    public void Fit_Centers_WhenPositionNeverRecorded()
    {
        WindowArea area = WindowPlacement.Fit(null, null, 1320, 780, [Primary]);

        Assert.Equal(300, area.Left);
        Assert.Equal(130, area.Top);
        Assert.Equal(1320, area.Width);
        Assert.Equal(780, area.Height);
    }

    [Fact]
    public void Fit_Keeps_PositionThatIsStillReachable()
    {
        WindowArea area = WindowPlacement.Fit(120, 60, 1320, 780, [Primary]);

        Assert.Equal(120, area.Left);
        Assert.Equal(60, area.Top);
    }

    [Fact]
    public void Fit_Keeps_SecondMonitorPosition()
    {
        WindowArea area = WindowPlacement.Fit(2100, 200, 1200, 700, [Primary, Secondary]);

        Assert.Equal(2100, area.Left);
        Assert.Equal(200, area.Top);
    }

    [Fact]
    public void Fit_Recenters_WhenRememberedMonitorIsGone()
    {
        // 记忆位置来自已被拔掉的外接屏（X = 2100，但只剩一块 1920 宽的屏）
        WindowArea area = WindowPlacement.Fit(2100, 200, 1200, 700, [Primary]);

        Assert.Equal(360, area.Left);
        Assert.Equal(170, area.Top);
    }

    [Fact]
    public void Fit_Recenters_WhenOnlySliverVisible()
    {
        // 只剩 40px 露在右边，抓不住标题栏
        WindowArea area = WindowPlacement.Fit(1880, 100, 1200, 700, [Primary]);

        Assert.Equal(360, area.Left);
    }

    [Fact]
    public void Fit_Keeps_WindowHangingOffRightEdge_WhenGripIsEnough()
    {
        // 露出 400px（> 160），鼠标抓得住，允许保留——双屏用户会故意这么摆
        WindowArea area = WindowPlacement.Fit(1520, 100, 1200, 700, [Primary]);

        Assert.Equal(1520, area.Left);
    }

    [Fact]
    public void Fit_Recenters_WhenTitleBarIsAboveScreen()
    {
        // Y = -120：标题栏整条在屏幕上方之外，只剩内容区可见，拖不回来
        WindowArea area = WindowPlacement.Fit(200, -120, 1200, 700, [Primary]);

        Assert.Equal(170, area.Top);
    }

    [Fact]
    public void Fit_ClampsSize_ToScreen()
    {
        WindowArea area = WindowPlacement.Fit(null, null, 5000, 4000, [Primary]);

        Assert.Equal(1920, area.Width);
        Assert.Equal(1040, area.Height);
        Assert.Equal(0, area.Left);
        Assert.Equal(0, area.Top);
    }

    [Fact]
    public void Fit_EnforcesMinimumSize()
    {
        WindowArea area = WindowPlacement.Fit(null, null, 10, 10, [Primary]);

        Assert.Equal(WindowPlacement.MinUsableWidth, area.Width);
        Assert.Equal(WindowPlacement.MinUsableHeight, area.Height);
    }

    [Fact]
    public void Fit_FallsBackToDefaults_WhenValuesAreNotFinite()
    {
        WindowArea area = WindowPlacement.Fit(double.NaN, double.PositiveInfinity, double.NaN, double.NaN, [Primary]);

        Assert.Equal(1320, area.Width);
        Assert.Equal(780, area.Height);
        Assert.Equal(300, area.Left);
    }

    [Fact]
    public void Fit_WithoutScreens_DoesNotInventCoordinates()
    {
        WindowArea area = WindowPlacement.Fit(400, 300, 1320, 780, []);

        Assert.Equal(400, area.Left);
        Assert.Equal(300, area.Top);
    }

    // ---------- 配置模型 ----------

    [Fact]
    public void WindowSettings_Defaults_AreStable()
    {
        var window = new WindowSettings();
        window.Sanitize();

        Assert.Equal(1320, window.Width);
        Assert.Equal(780, window.Height);
        Assert.False(window.HasPosition);
        Assert.False(window.Maximized);
    }

    [Fact]
    public void WindowSettings_Sanitize_DropsInsanePosition()
    {
        var window = new WindowSettings { Left = -99999, Top = 12 };
        window.Sanitize();

        // 一半是垃圾值就整体丢弃：只保留 Top 会变成「贴着左边缘、Y 正确」的怪位置
        Assert.False(window.HasPosition);
        Assert.Null(window.Left);
        Assert.Null(window.Top);
    }

    [Fact]
    public void WindowSettings_Remember_ClampsAndKeepsReasonables()
    {
        var window = new WindowSettings();
        window.Remember(120.5, 88.25, 100, 100, maximized: true);

        // 100 太小（小于垃圾值下限），夹回下限；坐标原样保留
        Assert.Equal(WindowSettings.SanityMinSize, window.Width);
        Assert.Equal(WindowSettings.SanityMinSize, window.Height);
        Assert.Equal(120.5, window.Left);
        Assert.Equal(88.25, window.Top);
        Assert.True(window.Maximized);
    }

    [Fact]
    public void WindowSettings_Reset_RestoresDefaults()
    {
        var window = new WindowSettings();
        window.Remember(50, 60, 1400, 900, maximized: true);
        window.Reset();

        Assert.Equal(1320, window.Width);
        Assert.Equal(780, window.Height);
        Assert.False(window.HasPosition);
        Assert.False(window.Maximized);
    }

    [Fact]
    public void WindowSettings_OldEpochMemory_IsIgnored()
    {
        // P6.28 回归：默认尺寸从 1320×780 改小后，配置里躺着的老记忆不能把窗口撑回去。
        // 判据是「HasPosition 为 false」——RestorePlacement 见到它就直接走居中默认尺寸。
        var stale = new WindowSettings { Left = 100, Top = 80, Width = 1226, Height = 841, LayoutEpoch = 0 };
        stale.Sanitize();

        Assert.False(stale.HasPosition);

        // 本代写下的记忆照常生效
        var fresh = new WindowSettings();
        fresh.Remember(100, 80, 900, 650, maximized: false);
        fresh.Sanitize();

        Assert.True(fresh.HasPosition);
        Assert.Equal(WindowSettings.CurrentLayoutEpoch, fresh.LayoutEpoch);
    }

    [Fact]
    public void TraySettings_Default_AsksOnClose()
    {
        var tray = new TraySettings();
        tray.Sanitize();

        Assert.True(tray.ShowIcon);
        Assert.Equal("ask", tray.CloseAction);
        Assert.False(tray.MinimizeToTray);
        Assert.True(tray.ShowBalloon);
    }

    [Fact]
    public void TraySettings_UnknownCloseAction_FallsBackToAsk()
    {
        var tray = new TraySettings { CloseAction = "  minimize  " };
        tray.Sanitize();

        Assert.Equal("ask", tray.CloseAction);
    }

    [Fact]
    public void TraySettings_WithoutIcon_CannotCloseToTray()
    {
        // 没有托盘图标却「关闭进托盘」＝ 程序再也点不出来，必须降级
        var tray = new TraySettings { ShowIcon = false, CloseAction = "tray", MinimizeToTray = true, ShowBalloon = true };
        tray.Sanitize();

        Assert.Equal("ask", tray.CloseAction);
        Assert.False(tray.MinimizeToTray);
        Assert.False(tray.ShowBalloon);
        Assert.False(tray.TrayUsable);
    }

    [Fact]
    public void WindowAndTray_SurviveJsonRoundTrip()
    {
        var settings = new AppSettings();
        settings.Window.Remember(-1200, 40, 1100, 640, maximized: false);
        settings.Tray.ShowIcon = true;
        settings.Tray.CloseAction = "tray";

        string json = JsonSerializer.Serialize(settings);
        AppSettings? back = JsonSerializer.Deserialize<AppSettings>(json);

        Assert.NotNull(back);
        Assert.Equal(-1200, back.Window.Left);
        Assert.Equal(40, back.Window.Top);
        Assert.Equal(1100, back.Window.Width);
        Assert.Equal("tray", back.Tray.CloseAction);
    }

    [Fact]
    public void MissingSections_AreFilledBySanitize()
    {
        // 老配置文件里没有 window / tray 段：反序列化后必须是默认实例而不是 null
        const string json = """{"connection":{"preview_fps":3}}""";
        AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(json);

        Assert.NotNull(settings);
        settings.Sanitized();

        Assert.NotNull(settings.Window);
        Assert.NotNull(settings.Tray);
        Assert.Equal("ask", settings.Tray.CloseAction);
    }
}
