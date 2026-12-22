using System.Text.Json;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Execution;
using MaaYYS.Engine.Logging;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// 应用级设置（P6.2）：默认值合法、非法取值夹回、深拷贝隔离、落盘往返。
/// </summary>
public sealed class AppSettingsTests
{
    [Fact]
    public void Defaults_AreValidAndRoundTripThroughSanitize()
    {
        var settings = new AppSettings();
        string before = JsonSerializer.Serialize(settings);

        settings.Sanitized();

        Assert.Equal(before, JsonSerializer.Serialize(settings));
        Assert.Equal("FramePool", settings.Connection.ScreencapMethod);
        Assert.Equal("SendMessage", settings.Connection.InputMethod);
        Assert.Equal(300, settings.Run.StallTimeoutSeconds);
        Assert.Equal(20, settings.Run.TimerPollSeconds);
        Assert.True(settings.Run.StopOnFailure);
        Assert.Equal("none", settings.Run.AfterCompletion);
        Assert.False(settings.FileLog.Enabled);

        // P6.3：通知设置默认值
        Assert.Equal(0, settings.Notification.StuckTimeoutSeconds);
        Assert.Equal(0, settings.Notification.ReminderIntervalMinutes);
        Assert.False(settings.Notification.ExternalEnabled);
        Assert.True(settings.Notification.OnComplete);
        Assert.True(settings.Notification.OnFailure);
        Assert.True(settings.Notification.OnStuck);
        Assert.Equal("POST", settings.Notification.WebhookMethod);
        Assert.Equal("application/json", settings.Notification.WebhookContentType);
        Assert.False(settings.Notification.ExternalReady());
    }

    [Fact]
    public void NotificationSanitize_ClampsRangesAndNormalizesMethod()
    {
        var settings = new AppSettings
        {
            Notification = new NotificationSettings
            {
                StuckTimeoutSeconds = 99999,
                ReminderIntervalMinutes = -10,
                WebhookMethod = "delete",
                WebhookContentType = "   ",
            },
        };

        settings.Sanitized();

        Assert.Equal(3600, settings.Notification.StuckTimeoutSeconds);
        Assert.Equal(0, settings.Notification.ReminderIntervalMinutes);
        Assert.Equal("POST", settings.Notification.WebhookMethod); // 未知方法回落 POST
        Assert.Equal("application/json", settings.Notification.WebhookContentType); // 空 Content-Type 回落默认
    }

    [Fact]
    public void NotificationExternalReady_RequiresEnabledUrlAndTrigger()
    {
        var off = new NotificationSettings { ExternalEnabled = false, WebhookUrl = "http://x", OnComplete = true };
        Assert.False(off.ExternalReady());

        var noUrl = new NotificationSettings { ExternalEnabled = true, WebhookUrl = "", OnComplete = true };
        Assert.False(noUrl.ExternalReady());

        var noTrigger = new NotificationSettings { ExternalEnabled = true, WebhookUrl = "http://x", OnComplete = false, OnFailure = false, OnStuck = false };
        Assert.False(noTrigger.ExternalReady());

        var ready = new NotificationSettings { ExternalEnabled = true, WebhookUrl = "http://x", OnComplete = true };
        Assert.True(ready.ExternalReady());
    }

    [Fact]
    public void Sanitize_ClampsOutOfRangeValues()
    {
        var settings = new AppSettings
        {
            Connection = new ConnectionSettings { PreviewFps = 999, Win32TitleRegex = "   " },
            Startup = new StartupSettings { PreProgramWaitSeconds = -5 },
            Run = new RunSettings
            {
                StallTimeoutSeconds = -1,
                MaxRetries = 99,
                RetryDelayMs = -100,
                TimerPollSeconds = 1,
                MaxDurationSeconds = 999_999,
            },
            FileLog = new FileLogSettings { MaxFileSizeMb = 0, MaxFiles = 0, MinLevel = (LogLevel)42 },
        };

        settings.Sanitized();

        Assert.Equal(120, settings.Connection.PreviewFps);
        Assert.Equal("阴阳师", settings.Connection.Win32TitleRegex);
        Assert.Equal(0, settings.Startup.PreProgramWaitSeconds);
        Assert.Equal(0, settings.Run.StallTimeoutSeconds);
        Assert.Equal(10, settings.Run.MaxRetries);
        Assert.Equal(0, settings.Run.RetryDelayMs);
        Assert.Equal(5, settings.Run.TimerPollSeconds);
        Assert.Equal(24 * 3600, settings.Run.MaxDurationSeconds);
        Assert.Equal(1, settings.FileLog.MaxFileSizeMb);
        Assert.Equal(1, settings.FileLog.MaxFiles);
        Assert.Equal(LogLevel.Info, settings.FileLog.MinLevel);
    }

    [Theory]
    [InlineData("FramePool", "FramePool")]
    [InlineData("framepool", "FramePool")]
    [InlineData("DXGI_DesktopDup", "DXGI_DesktopDup")]
    [InlineData("不存在的方式", "FramePool")]
    [InlineData("", "FramePool")]
    public void Sanitize_KeepsOnlyKnownMethods(string input, string expected)
    {
        var settings = new AppSettings { Connection = new ConnectionSettings { ScreencapMethod = input } };

        settings.Sanitized();

        Assert.Equal(expected, settings.Connection.ScreencapMethod);
    }

    [Theory]
    [InlineData("shutdown", "shutdown")]
    [InlineData("EXIT", "exit")]
    [InlineData("reboot", "none")]
    [InlineData(null, "none")]
    public void AfterCompletion_IsNormalizedToOneOfThree(string? input, string expected)
    {
        Assert.Equal(expected, RunSettings.Normalize(input));
    }

    [Fact]
    public void Clone_IsDeepAndCopyFromKeepsNestedInstances()
    {
        var original = new AppSettings();
        original.Run.MaxRetries = 3;
        original.Connection.PreviewFps = 10;

        AppSettings clone = original.Clone();
        clone.Run.MaxRetries = 7;

        Assert.Equal(3, original.Run.MaxRetries);
        Assert.NotSame(original.Run, clone.Run);

        // CopyFrom 不换子对象（服务持有的是这些引用）
        RunSettings runRef = original.Run;
        original.CopyFrom(clone);
        Assert.Same(runRef, original.Run);
        Assert.Equal(7, original.Run.MaxRetries);
    }

    [Fact]
    public void FileLog_ResolveDirectory_UsesBaseWhenRelativeOrEmpty()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "maayys-base");

        var defaults = new FileLogSettings();
        Assert.Equal(Path.Combine(baseDir, "logs"), defaults.ResolveDirectory(baseDir));

        var relative = new FileLogSettings { Directory = "var/log" };
        Assert.Equal(Path.Combine(baseDir, "var/log"), relative.ResolveDirectory(baseDir));

        string absolute = Path.Combine(Path.GetTempPath(), "abs-logs");
        var rooted = new FileLogSettings { Directory = absolute };
        Assert.Equal(absolute, rooted.ResolveDirectory(baseDir));
    }

    [Fact]
    public void Store_PersistsSettingsAcrossReload()
    {
        string dir = Path.Combine(Path.GetTempPath(), "maayys-settings-" + Guid.NewGuid().ToString("N")[..8]);
        string path = Path.Combine(dir, "maayys.json");
        try
        {
            var store = new ConfigurationStore(path);
            store.Load();
            store.UpdateSettings(new AppSettings
            {
                Startup = new StartupSettings
                {
                    PreProgramPath = @"<游戏目录>\yys.exe",
                    PreProgramArguments = "-windowed",
                    PreProgramWaitSeconds = 25,
                    AutoStartWithWindows = true,
                },
                Run = new RunSettings
                {
                    StallTimeoutSeconds = 120,
                    MaxRetries = 2,
                    StopOnFailure = false,
                    AfterCompletion = "shutdown",
                },
                FileLog = new FileLogSettings { Enabled = true, MaxFileSizeMb = 20, MinLevel = LogLevel.Warn },
            });

            var reloaded = new ConfigurationStore(path);
            reloaded.Load();

            Assert.Equal(@"<游戏目录>\yys.exe", reloaded.Settings.Startup.PreProgramPath);
            Assert.Equal(25, reloaded.Settings.Startup.PreProgramWaitSeconds);
            Assert.True(reloaded.Settings.Startup.AutoStartWithWindows);
            Assert.Equal(120, reloaded.Settings.Run.StallTimeoutSeconds);
            Assert.Equal(2, reloaded.Settings.Run.MaxRetries);
            Assert.False(reloaded.Settings.Run.StopOnFailure);
            Assert.Equal("shutdown", reloaded.Settings.Run.AfterCompletion);
            Assert.True(reloaded.Settings.FileLog.Enabled);
            Assert.Equal(20, reloaded.Settings.FileLog.MaxFileSizeMb);
            Assert.Equal(LogLevel.Warn, reloaded.Settings.FileLog.MinLevel);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void Store_RejectsIllegalValuesOnLoad_WithoutThrowing()
    {
        string dir = Path.Combine(Path.GetTempPath(), "maayys-bad-settings-" + Guid.NewGuid().ToString("N")[..8]);
        string path = Path.Combine(dir, "maayys.json");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, """
            {
              "config_version": 1,
              "current": "默认配置",
              "configurations": { "默认配置": { "name": "默认配置", "tasks": [] } },
              "settings": {
                "connection": { "screencap_method": "瞎写的" },
                "run": { "stall_timeout_seconds": -3, "after_completion": "reboot" }
              }
            }
            """);

            var store = new ConfigurationStore(path);
            store.Load();

            Assert.Equal("FramePool", store.Settings.Connection.ScreencapMethod);
            Assert.Equal(0, store.Settings.Run.StallTimeoutSeconds);
            Assert.Equal("none", store.Settings.Run.AfterCompletion);
            Assert.Contains(store.LoadErrors, e => e.Contains("设置里有非法取值"));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void ExecutionOptions_MirrorRunSettings()
    {
        ExecutionOptions options = ExecutionOptions.FromRunSettings(new RunSettings
        {
            StallTimeoutSeconds = 90,
            MaxRetries = 2,
            RetryDelayMs = 2500,
            StopOnFailure = false,
            MaxDurationSeconds = 1800,
        });

        Assert.Equal(90, options.StallTimeoutSeconds);
        Assert.Equal(2, options.MaxRetries);
        Assert.Equal(2500, options.RetryDelayMs);
        Assert.False(options.StopOnFailure);
        Assert.Equal(1800, options.MaxDurationSeconds);
    }

    [Fact]
    public void ExecutionOptions_NullSettings_UseDefaults()
    {
        ExecutionOptions options = ExecutionOptions.FromRunSettings(null);

        Assert.Equal(ExecutionOptions.Default.StallTimeoutSeconds, options.StallTimeoutSeconds);
        Assert.True(options.StopOnFailure);
    }

    // ------------------------------------------------------------ P6.3 远程控制 / 公告

    [Fact]
    public void Remote_DefaultsAreSecure()
    {
        AppSettings settings = new AppSettings().Sanitized();

        // 默认关闭 + 默认仅本机 —— 这两条是本模块的安全基线，改了要在这里同步改
        Assert.False(settings.Remote.Enabled);
        Assert.False(settings.Remote.AllowLan);
        Assert.Equal(RemoteSettings.DefaultPort, settings.Remote.Port);
        Assert.Equal(5, settings.Remote.MaxAuthFailures);
        Assert.Equal(60, settings.Remote.LockSeconds);

        // 首次使用没有令牌，EnsureToken 生成 43 字符随机串
        Assert.False(settings.Remote.HasUsableToken);
        Assert.True(settings.Remote.EnsureToken());
        Assert.True(settings.Remote.HasUsableToken);
        Assert.Equal(43, settings.Remote.Token.Length);

        // 已经有了就不会再换（避免每次读取都生成新令牌把用户踢下线）
        string token = settings.Remote.Token;
        Assert.False(settings.Remote.EnsureToken());
        Assert.Equal(token, settings.Remote.Token);
    }

    [Fact]
    public void RemoteSanitize_ClampsPortAndLockRange()
    {
        AppSettings settings = new AppSettings();
        settings.Remote.Port = 80;              // 特权端口
        settings.Remote.MaxAuthFailures = 0;    // 不锁 = 可无限爆破
        settings.Remote.LockSeconds = 100000;

        settings.Sanitized();

        Assert.Equal(RemoteSettings.DefaultPort, settings.Remote.Port);
        Assert.Equal(1, settings.Remote.MaxAuthFailures);
        Assert.Equal(3600, settings.Remote.LockSeconds);
    }

    [Fact]
    public void RemoteToken_RejectsWeakValues()
    {
        Assert.False(new RemoteSettings { Token = "short" }.HasUsableToken);
        Assert.False(new RemoteSettings { Token = "has space in the middle of it" }.HasUsableToken);
        Assert.True(new RemoteSettings { Token = new string('a', 20) }.HasUsableToken);
    }

    [Fact]
    public void Remote_CopyFromDoesNotReplaceSubObject()
    {
        AppSettings settings = new AppSettings();
        RemoteSettings held = settings.Remote;      // 服务持引用

        settings.CopyFrom(new AppSettings
        {
            Remote = new RemoteSettings { Enabled = true, Port = 30000, AllowLan = true, Token = new string('t', 43) },
        });

        Assert.Same(held, settings.Remote);   // 同一实例，服务无需重新抓引用
        Assert.True(held.Enabled);
        Assert.Equal(30000, held.Port);
    }

    [Fact]
    public void Announcement_DefaultsAndSanitize()
    {
        AppSettings settings = new AppSettings().Sanitized();

        Assert.True(settings.Announcement.Enabled);
        Assert.True(settings.Announcement.AutoCheckOnStart);
        Assert.Equal(AnnouncementSettings.DefaultSourceUrl, settings.Announcement.SourceUrl);
        Assert.Equal(6, settings.Announcement.IntervalHours);

        settings.Announcement.SourceUrl = "   ";
        settings.Announcement.IntervalHours = 999;
        settings.Sanitized();

        Assert.Equal(AnnouncementSettings.DefaultSourceUrl, settings.Announcement.SourceUrl);
        Assert.Equal(168, settings.Announcement.IntervalHours);
    }

    [Fact]
    public void Announcement_LegacyRawUrl_MigratesToCdn_ButKeepsCustomUrl()
    {
        AppSettings settings = new AppSettings();
        settings.Announcement.SourceUrl = AnnouncementSettings.LegacySourceUrl;
        settings.Sanitized();

        // 旧默认源（raw.githubusercontent.com 在国内很慢/常连不上）自动升到 CDN
        Assert.Equal(AnnouncementSettings.DefaultSourceUrl, settings.Announcement.SourceUrl);

        // 用户自己填的地址不能被动
        settings.Announcement.SourceUrl = "https://example.com/my-notice.json";
        settings.Sanitized();
        Assert.Equal("https://example.com/my-notice.json", settings.Announcement.SourceUrl);
    }

    [Fact]
    public void Appearance_DefaultsToDark()
    {
        AppSettings settings = new AppSettings().Sanitized();

        // 默认暗色：老用户升级后界面不会突然变白
        Assert.Equal("dark", settings.Appearance.Theme);
        Assert.Contains(settings.Appearance.Theme, AppearanceSettings.ThemeModes);
    }

    [Theory]
    [InlineData(null, "dark")]
    [InlineData("", "dark")]
    [InlineData("   ", "dark")]
    [InlineData("light", "light")]
    [InlineData("LIGHT", "light")]
    [InlineData(" System ", "system")]
    [InlineData("blue", "dark")]
    [InlineData("跟随系统", "dark")]
    public void Appearance_Theme_IsNormalized(string? input, string expected)
    {
        Assert.Equal(expected, AppearanceSettings.Normalize(input));
    }

    [Fact]
    public void Appearance_CopyFrom_KeepsNestedInstance()
    {
        var settings = new AppSettings();
        AppearanceSettings reference = settings.Appearance;
        settings.Appearance.Theme = "system";

        settings.CopyFrom(new AppSettings { Appearance = new AppearanceSettings { Theme = "light" } });

        // CopyFrom 不换子对象（设置页登记的是同一实例）
        Assert.Same(reference, settings.Appearance);
        Assert.Equal("light", settings.Appearance.Theme);
    }

    [Fact]
    public void Appearance_AnimationsDefaultsOn()
    {
        // 动效默认开：它是「变化的过程」，不是功能，默认不该替用户关掉
        Assert.True(new AppSettings().Sanitized().Appearance.Animations);
    }

    [Fact]
    public void Appearance_Sanitize_KeepsAnimationsOff()
    {
        var settings = new AppSettings();
        settings.Appearance.Animations = false;

        settings.Sanitized();

        // Sanitize 只规整主题取值，动效是纯布尔偏好，不该被夹回 true
        Assert.False(settings.Appearance.Animations);
    }

    [Fact]
    public void Appearance_CopyFrom_CarriesAnimations()
    {
        var settings = new AppSettings();
        settings.Appearance.Animations = false;

        settings.CopyFrom(new AppSettings { Appearance = new AppearanceSettings { Animations = true } });

        Assert.True(settings.Appearance.Animations);
    }

    [Fact]
    public void Store_PersistsAppearanceAnimations()
    {
        string dir = Path.Combine(Path.GetTempPath(), "maayys-motion-" + Guid.NewGuid().ToString("N")[..8]);
        string path = Path.Combine(dir, "maayys.json");
        try
        {
            var store = new ConfigurationStore(path);
            store.Load();
            var settings = new AppSettings();
            settings.Appearance.Animations = false;
            store.UpdateSettings(settings);

            var reloaded = new ConfigurationStore(path);
            reloaded.Load();

            // 关掉动效要能跨重启保持，否则用户每次启动都得再关一次
            Assert.False(reloaded.Settings.Appearance.Animations);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void Store_PersistsAppearanceTheme()
    {
        string dir = Path.Combine(Path.GetTempPath(), "maayys-theme-" + Guid.NewGuid().ToString("N")[..8]);
        string path = Path.Combine(dir, "maayys.json");
        try
        {
            var store = new ConfigurationStore(path);
            store.Load();
            var settings = new AppSettings();
            settings.Appearance.Theme = "system";
            store.UpdateSettings(settings);

            var reloaded = new ConfigurationStore(path);
            reloaded.Load();

            Assert.Equal("system", reloaded.Settings.Appearance.Theme);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    // ---- 账号管理（打开游戏 → 高级设置）----

    [Fact]
    public void Accounts_FirstAddedIsMainAndOnlyOneMain()
    {
        var accounts = new AccountSettings();

        AccountEntry main = accounts.Add("主号A", "官服-玄天");
        Assert.True(main.IsMain);
        Assert.False(string.IsNullOrEmpty(main.Id));

        AccountEntry second = accounts.Add("小号B", "官服-揽月");
        Assert.False(second.IsMain);
        Assert.Single(accounts.Accounts, a => a.IsMain);

        // 设为新主号后旧主号被清掉，仍只有一个
        Assert.True(accounts.SetMain(second.Id));
        Assert.False(main.IsMain);
        Assert.True(second.IsMain);
        Assert.Single(accounts.Accounts, a => a.IsMain);
    }

    [Fact]
    public void Accounts_RemoveMainPromotesFirst()
    {
        var accounts = new AccountSettings();
        AccountEntry main = accounts.Add("主号", "官服-玄天");
        AccountEntry second = accounts.Add("小号", "官服-揽月");

        Assert.True(accounts.Remove(main.Id));
        Assert.Equal("小号", accounts.Accounts[0].Name);
        Assert.True(accounts.Accounts[0].IsMain);
        Assert.False(accounts.Remove("不存在的ID"));
    }

    [Fact]
    public void Accounts_SanitizeDeduplicatesIdsAndKeepsOneMain()
    {
        var accounts = new AccountSettings
        {
            Accounts =
            [
                new AccountEntry { Id = "dup", Name = "A", IsMain = true },
                new AccountEntry { Id = "dup", Name = "B", IsMain = true },
                new AccountEntry { Id = "", Name = "C", IsMain = false },
            ],
        };

        accounts.Sanitize();

        Assert.Equal(3, accounts.Accounts.Count);
        Assert.Equal(3, accounts.Accounts.Select(a => a.Id).Distinct().Count());
        Assert.Single(accounts.Accounts, a => a.IsMain);
        Assert.All(accounts.Accounts, a => Assert.False(string.IsNullOrEmpty(a.Id)));
    }

    [Fact]
    public void Store_PersistsAccountsThroughCopyFrom()
    {
        string dir = Path.Combine(Path.GetTempPath(), "maayys-accounts-" + Guid.NewGuid().ToString("N")[..8]);
        string path = Path.Combine(dir, "maayys.json");
        try
        {
            var store = new ConfigurationStore(path);
            store.Load();
            var settings = new AppSettings();
            settings.Accounts.Add("主号", "官服-玄天");
            settings.Accounts.Add("小号", "官服-揽月");
            store.UpdateSettings(settings);

            var reloaded = new ConfigurationStore(path);
            reloaded.Load();

            Assert.Equal(2, reloaded.Settings.Accounts.Count);
            Assert.Equal("主号", reloaded.Settings.Accounts.Accounts[0].Name);
            Assert.Equal("官服-揽月", reloaded.Settings.Accounts.Accounts[1].Server);
            Assert.Single(reloaded.Settings.Accounts.Accounts, a => a.IsMain);

            // Clone/CopyFrom 深拷贝：改克隆不影响原对象
            AppSettings clone = reloaded.Settings.Clone();
            clone.Accounts.Accounts[0].Name = "改过的";
            Assert.Equal("主号", reloaded.Settings.Accounts.Accounts[0].Name);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    /// <summary>
    /// 界面真实调用路径是 UpdateSettings(Store.Settings) —— 源与目标是同一个 AppSettings，
    /// 即 self-copy。集合型字段若「先 Clear 再遍历源」会把账号清空（表现为删除后界面不变、
    /// 加完账号重启就没了）。这条测试锁住该回归。
    /// </summary>
    [Fact]
    public void UpdateSettings_SelfCopy_KeepsAccounts()
    {
        string dir = Path.Combine(Path.GetTempPath(), "maayys-accounts-self-" + Guid.NewGuid().ToString("N")[..8]);
        string path = Path.Combine(dir, "maayys.json");
        try
        {
            var store = new ConfigurationStore(path);
            store.Load();

            store.Settings.Accounts.Add("主号", "官服-玄天", asMain: true);
            store.Settings.Accounts.Add("小号", "官服-揽月");
            store.UpdateSettings(store.Settings);   // 与 StartGameSettingsViewModel.SaveAccounts 一致

            Assert.Equal(2, store.Settings.Accounts.Count);

            // 删除后同样走 self-copy，必须真的少一条
            string id = store.Settings.Accounts.Accounts[1].Id;
            Assert.True(store.Settings.Accounts.Remove(id));
            store.UpdateSettings(store.Settings);

            Assert.Single(store.Settings.Accounts.Accounts);
            Assert.Equal("主号", store.Settings.Accounts.Accounts[0].Name);

            var reloaded = new ConfigurationStore(path);
            reloaded.Load();
            Assert.Single(reloaded.Settings.Accounts.Accounts);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void ServerCatalog_HasAllServersWithoutDuplicates()
    {
        // 用户提供的官方区服列表：14 张截图共 163 个
        Assert.Equal(163, OnmyojiServerCatalog.Servers.Count);
        Assert.Equal(163, OnmyojiServerCatalog.Servers.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(OnmyojiServerCatalog.Servers, string.IsNullOrWhiteSpace);
        // 与界面下拉共用同一份清单
        Assert.Same(OnmyojiServerCatalog.Servers, AccountSettings.ServerPresets);
    }

    [Fact]
    public void ServerCatalog_FilterFindsSubstring()
    {
        // 用户点名的用例：输入「晴」应列出所有带「晴」的区服（真实区服里只有晴空日和）
        Assert.Equal(["晴空日和"], OnmyojiServerCatalog.Filter("晴"));

        // 输入前缀能缩小到同一批
        Assert.Equal(16, OnmyojiServerCatalog.Filter("网易").Count);
        Assert.Contains("网易-情比金坚", OnmyojiServerCatalog.Filter("网易"));

        // 空/空白查询给全量；查不到给空
        Assert.Equal(OnmyojiServerCatalog.Servers.Count, OnmyojiServerCatalog.Filter(" ").Count);
        Assert.Empty(OnmyojiServerCatalog.Filter("不存在的区服"));

        // 大小写不敏感（B站 那批）
        Assert.Contains("B站-情意相投", OnmyojiServerCatalog.Filter("b站"));

        // 完整名字才算 exact —— 界面据此决定「选完就收起下拉」
        Assert.True(OnmyojiServerCatalog.IsExact("晴空日和"));
        Assert.False(OnmyojiServerCatalog.IsExact("晴"));
        Assert.False(OnmyojiServerCatalog.IsExact(""));
    }
}

// ---- 账号管理（设置 → 高级设置）：账号名称遮蔽与深拷贝 ----

public sealed class AccountSecretTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("a", "•")]
    [InlineData("ab", "ab")]
    [InlineData("abcd", "a••d")]
    [InlineData("10000000000", "10•••••••00")]
    public void Mask_KeepsHeadAndTail(string secret, string expected)
        => Assert.Equal(expected, AccountSecretMask.Apply(secret));

    [Fact]
    public void CopyFrom_PreservesSecret()
    {
        var source = new AccountSettings();
        AccountEntry entry = source.Add("大号甲");
        entry.Secret = "10000000000";

        var target = new AccountSettings();
        target.CopyFrom(source);

        Assert.Single(target.Accounts);
        Assert.Equal("大号甲", target.Accounts[0].Name);
        Assert.Equal("10000000000", target.Accounts[0].Secret);
        Assert.NotSame(entry, target.Accounts[0]);
    }

    [Fact]
    public void Sanitize_TrimsSecret()
    {
        var settings = new AccountSettings();
        AccountEntry entry = settings.Add("甲");
        entry.Secret = "  10000000000  ";

        settings.Sanitize();

        Assert.Equal("10000000000", entry.Secret);
    }
}
