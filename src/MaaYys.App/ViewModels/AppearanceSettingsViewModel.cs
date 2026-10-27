using System.Linq;
using MaaYys.App.Services;
using MaaYys.App.Themes;
using MaaYys.Engine.Localization;

namespace MaaYys.App.ViewModels;

/// <summary>
/// 外观设置（P6.4）：主题三档（暗色 / 明色 / 跟随系统）、动效、界面语言。
/// <para>
/// 这个页比其它设置页窄，是因为外观的可选项本来就少；把「配色预览」放进来是为了
/// 让用户在同一屏里看清切换结果，而不是改完再切出去看效果。
/// </para>
/// <para>
/// 页面里的选项名与状态文字走 <see cref="Strings"/> 而不是写死中文：XAML 那部分由
/// <c>LocExtension</c> 自己刷新，而**这些由代码拼出来的字符串没有绑定可刷新**，
/// 所以本页订阅 <see cref="Strings.LanguageChanged"/> 后手动通知一次。
/// </para>
/// </summary>
public sealed class AppearanceSettingsViewModel : SettingsSectionViewModel, IDisposable
{
    public AppearanceSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        ThemeManager.Changed += OnThemeChanged;
        Strings.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>下拉选项（顺序必须与 <see cref="ThemeManager.FromIndex"/> 一致）。</summary>
    public IReadOnlyList<string> Themes =>
    [
        Strings.T("Common.Theme.Dark"),
        Strings.T("Common.Theme.Light"),
        Strings.T("Common.Theme.System"),
    ];

    /// <summary>主题偏好（写入配置并立即应用）。</summary>
    public int ThemeIndex
    {
        get => ThemeManager.ToIndex(ThemeManager.Parse(Settings.Appearance.Theme));
        set
        {
            if (value < 0 || value >= Themes.Count || value == ThemeIndex)
            {
                return;
            }

            ThemePreference preference = ThemeManager.FromIndex(value);
            Settings.Appearance.Theme = ThemeManager.ToConfigValue(preference);

            // 先落盘再应用：配置写入是同步的，不会出现「界面变了、重启又变回去」
            SaveSettings();
            ThemeManager.ApplyPreference(preference);
            Log($"主题改为「{ThemeManager.Describe(preference)}」");
        }
    }

    /// <summary>当前实际生效的配色（跟随系统时把系统值也说出来，否则用户不知道「跟随」到了什么）。</summary>
    public string EffectiveText
    {
        get
        {
            string kind = ThemeManager.Current == ThemeKind.Dark
                ? Strings.T("Common.Theme.Dark")
                : Strings.T("Common.Theme.Light");

            if (ThemeManager.Preference != ThemePreference.System)
            {
                return string.Format(Strings.T("AppearanceSettingsView.Effective.Manual"), kind);
            }

            string system = ThemeManager.SystemPrefersDark()
                ? Strings.T("Common.SystemDark")
                : Strings.T("Common.SystemLight");

            return string.Format(Strings.T("AppearanceSettingsView.Effective.System"), kind, system);
        }
    }

    /// <summary>
    /// 界面动效（页签切换 / 任务链入场）开关，写入配置并**立即**生效。
    /// <para>
    /// 立即生效靠的是动效全部走 <see cref="UiMotion"/> 的代码路径：每次播放前读一次开关，
    /// 而不是把时长写死在 XAML 故事板里（那种改完设置得重启才看得出差别）。
    /// </para>
    /// </summary>
    public bool Animations
    {
        get => Settings.Appearance.Animations;
        set
        {
            if (value == Animations)
            {
                return;
            }

            Settings.Appearance.Animations = value;
            SaveSettings();
            UiMotion.Refresh(value);
            Log(value ? "界面动效已开启" : "界面动效已关闭");
        }
    }

    /// <summary>系统把动画关掉了：这时勾了也不播，界面上要说明原因，否则用户会以为开关坏了。</summary>
    public bool MotionSuppressedBySystem => !UiMotion.SystemAllowsMotion;

    /// <summary>
    /// 语言下拉：第一档是「跟随系统」，其后每种语言**用自己的写法**显示
    /// （简体中文 / English）—— 看不懂当前界面的人正是靠这一列认出要选哪个。
    /// </summary>
    public IReadOnlyList<string> Languages =>
        new[] { Strings.T("Common.Language.Auto") }
        .Concat(Strings.Languages.Select(language => language.DisplayName))
        .ToArray();

    /// <summary>
    /// 当前语言下标（0 = 跟随系统，之后与 <see cref="Strings.Languages"/> 对齐）。
    /// 选了具体语言就写进配置；选回「跟随系统」则清掉，下次启动重新按系统语言判定。
    /// </summary>
    public int LanguageIndex
    {
        get
        {
            string? configured = Settings.Appearance.Language;
            if (string.IsNullOrWhiteSpace(configured))
            {
                return 0;
            }

            for (int i = 0; i < Strings.Languages.Length; i++)
            {
                if (string.Equals(Strings.Languages[i].Code, configured, StringComparison.OrdinalIgnoreCase))
                {
                    return i + 1;
                }
            }

            return 0;
        }
        set
        {
            if (value < 0 || value > Strings.Languages.Length || value == LanguageIndex)
            {
                return;
            }

            string? code = value == 0 ? null : Strings.Languages[value - 1].Code;
            Settings.Appearance.Language = code;
            SaveSettings();

            // 没指定就按系统语言重新判定一次，而不是停在上一门语言上
            Strings.SetLanguage(code ?? Strings.DetectFromSystem());
        }
    }

    public void Dispose()
    {
        ThemeManager.Changed -= OnThemeChanged;
        Strings.LanguageChanged -= OnLanguageChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => OnPropertyChanged(string.Empty);

    /// <summary>语言变了：本页由代码拼出来的条目（选项名、生效文案）要重算。</summary>
    private void OnLanguageChanged(object? sender, EventArgs e) => OnPropertyChanged(string.Empty);
}
