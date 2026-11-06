using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using MaaYys.Engine.Localization;

namespace MaaYys.App.Themes;

public enum ThemeKind
{
    Light,
    Dark
}

/// <summary>
/// 主题偏好（P6.4）：在「实际生效的明暗」之上多一档「跟随系统」。
/// <para>
/// 为什么区分 <see cref="ThemePreference"/> 与 <see cref="ThemeKind"/>：
/// 前者是用户的**选择**（可存进配置、可回显），后者是**此刻真正渲染的配色**。
/// 跟随系统时偏好不变，但生效值会随 Windows 设置变化。
/// </para>
/// </summary>
public enum ThemePreference
{
    Dark,
    Light,
    System
}

/// <summary>
/// 主题切换：整体替换 Application 级资源字典（明/暗两套键完全对齐）。
/// <para>
/// P2.1 只提供手动切换；P6.4 接入配置持久化、跟随系统与系统主题变更监听。
/// </para>
/// </summary>
public static class ThemeManager
{
    // 程序集名已设为 MaaYys（AssemblyName），pack URI 必须用该名字，而非项目名 MaaYys.App
    private const string LightSource = "pack://application:,,,/MaaYys;component/Themes/Theme.Light.xaml";
    private const string DarkSource = "pack://application:,,,/MaaYys;component/Themes/Theme.Dark.xaml";

    /// <summary>Windows「应用使用浅色主题」开关的位置（HKCU，无需管理员）。</summary>
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>是否已挂上系统主题变更监听（只挂一次）。</summary>
    private static bool _listening;

    /// <summary>当前生效的配色。</summary>
    public static ThemeKind Current { get; private set; } = ThemeKind.Dark;

    /// <summary>用户选择的偏好。</summary>
    public static ThemePreference Preference { get; private set; } = ThemePreference.Dark;

    /// <summary>生效配色发生变化（供主窗口按钮、标题栏等跟随）。</summary>
    public static event EventHandler? Changed;

    /// <summary>按偏好应用主题（这是设置页与主窗口按钮的唯一入口）。</summary>
    public static void ApplyPreference(ThemePreference preference)
    {
        Preference = preference;
        EnsureSystemListener();
        ApplyCore(Resolve(preference), preference);

        // 偏好改了但生效值没变（例如「明色」→「跟随系统」而系统正是明色），
        // 界面上的文字仍要更新，所以这里无条件通知一次。
        RaiseChanged();
    }

    /// <summary>直接指定配色（调试参数 <c>--light</c> 用；不改变偏好）。</summary>
    public static void Apply(ThemeKind kind)
    {
        ApplyCore(kind, Preference);
        RaiseChanged();
    }

    /// <summary>偏好 → 实际配色（跟随系统时读注册表）。</summary>
    public static ThemeKind Resolve(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => ThemeKind.Light,
        ThemePreference.Dark => ThemeKind.Dark,
        _ => SystemPrefersDark() ? ThemeKind.Dark : ThemeKind.Light,
    };

    /// <summary>
    /// 系统当前是否使用深色（读「应用」那一档，不是「Windows 模式」那一档——
    /// 任务栏是深色而应用是浅色是常见配置，跟着应用档走才和资源管理器一致）。
    /// 读不到时按深色处理：本程序默认暗色，读失败不该把界面刷成白的。
    /// </summary>
    public static bool SystemPrefersDark()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            object? raw = key?.GetValue("AppsUseLightTheme");
            return raw is not int light || light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    /// <summary>配置值（<c>dark</c>/<c>light</c>/<c>system</c>）→ 偏好。</summary>
    public static ThemePreference Parse(string? value)
        => (value ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "light" => ThemePreference.Light,
            "system" => ThemePreference.System,
            _ => ThemePreference.Dark,
        };

    /// <summary>偏好 → 配置值。</summary>
    public static string ToConfigValue(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => "light",
        ThemePreference.System => "system",
        _ => "dark",
    };

    /// <summary>偏好的中文名（主窗口按钮与设置页共用，避免两处文案漂移）。</summary>
    public static string Describe(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => Strings.T("Code.ThemeManager.001", "明色"),
        ThemePreference.System => Strings.T("Code.ThemeManager.002", "跟随系统"),
        _ => Strings.T("Code.ThemeManager.003", "暗色"),
    };

    /// <summary>下拉下标 ↔ 偏好（顺序与设置页的列表一致：暗色 / 明色 / 跟随系统）。</summary>
    public static ThemePreference FromIndex(int index) => index switch
    {
        1 => ThemePreference.Light,
        2 => ThemePreference.System,
        _ => ThemePreference.Dark,
    };

    public static int ToIndex(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => 1,
        ThemePreference.System => 2,
        _ => 0,
    };

    private static void ApplyCore(ThemeKind kind, ThemePreference preference)
    {
        var app = Application.Current;
        if (app is null)
        {
            Current = kind;
            Preference = preference;
            return;
        }

        // 已在目标配色上就不重建资源字典：跟随系统时 Windows 一次切换会连发数个
        // UserPreferenceChanged，重建会让整窗控件树无谓地刷一遍（肉眼可见闪一下）。
        if (Current == kind && app.Resources.MergedDictionaries.Any(IsThemeDictionary))
        {
            Preference = preference;
            return;
        }

        var target = new ResourceDictionary
        {
            Source = new Uri(kind == ThemeKind.Dark ? DarkSource : LightSource, UriKind.Absolute),
        };

        // 移除上一套主题字典，再插入新的（保证同一时刻只有一套生效）
        for (var i = app.Resources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (IsThemeDictionary(app.Resources.MergedDictionaries[i]))
            {
                app.Resources.MergedDictionaries.RemoveAt(i);
            }
        }

        app.Resources.MergedDictionaries.Add(target);
        Current = kind;
        Preference = preference;
    }

    private static bool IsThemeDictionary(ResourceDictionary dictionary)
    {
        string source = dictionary.Source?.OriginalString ?? string.Empty;
        return source.EndsWith("Theme.Light.xaml", StringComparison.OrdinalIgnoreCase)
               || source.EndsWith("Theme.Dark.xaml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 挂系统主题变更监听（只在「跟随系统」时生效，其它偏好下收到事件直接返回）。
    /// 静态类 + 进程级监听，不随窗口开关反复挂载，因此不需要退订。
    /// </summary>
    private static void EnsureSystemListener()
    {
        if (_listening)
        {
            return;
        }

        try
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _listening = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ExternalException)
        {
            // 无消息泵 / 无桌面会话（服务、远程无桌面）时挂不上：
            // 只有「跟随系统」的实时跟随失效，手动切换仍然可用，不值得让程序崩掉。
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Preference != ThemePreference.System)
        {
            return;
        }

        Application? app = Application.Current;
        if (app is null)
        {
            return;
        }

        // SystemEvents 的回调有可能不在 UI 线程（WPF 下通常在同线程，但不保证），
        // 资源字典只能在 UI 线程改。
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => OnUserPreferenceChanged(sender, e));
            return;
        }

        ThemeKind kind = Resolve(ThemePreference.System);
        if (kind == Current)
        {
            return;
        }

        ApplyCore(kind, ThemePreference.System);
        RaiseChanged();
    }

    private static void RaiseChanged()
    {
        Application? app = Application.Current;
        if (app is not null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => Changed?.Invoke(null, EventArgs.Empty));
            return;
        }

        Changed?.Invoke(null, EventArgs.Empty);
    }
}
