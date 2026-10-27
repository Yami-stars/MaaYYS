using MaaYys.App.Services;
using MaaYys.App.Themes;

namespace MaaYys.App.ViewModels;

/// <summary>
/// 外观设置（P6.4）：主题三档（暗色 / 明色 / 跟随系统）。
/// <para>
/// 这个页比其它设置页窄，是因为外观的可选项本来就少；把「配色预览」放进来是为了
/// 让用户在同一屏里看清切换结果，而不是改完再切出去看效果。
/// </para>
/// </summary>
public sealed class AppearanceSettingsViewModel : SettingsSectionViewModel, IDisposable
{
    public AppearanceSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        ThemeManager.Changed += OnThemeChanged;
    }

    /// <summary>下拉选项（顺序必须与 <see cref="ThemeManager.FromIndex"/> 一致）。</summary>
    public IReadOnlyList<string> Themes { get; } = ["暗色", "明色", "跟随系统"];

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
    public string EffectiveText => ThemeManager.Preference switch
    {
        ThemePreference.System =>
            $"正在使用{(ThemeManager.Current == ThemeKind.Dark ? "暗色" : "明色")}"
            + $"（系统「应用」模式为{(ThemeManager.SystemPrefersDark() ? "深色" : "浅色")}）",
        _ => $"正在使用{(ThemeManager.Current == ThemeKind.Dark ? "暗色" : "明色")}（手动指定）",
    };

    public void Dispose() => ThemeManager.Changed -= OnThemeChanged;

    private void OnThemeChanged(object? sender, EventArgs e) => OnPropertyChanged(string.Empty);
}
