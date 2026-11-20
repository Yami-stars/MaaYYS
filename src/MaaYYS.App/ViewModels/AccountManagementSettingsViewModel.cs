using System.Collections.ObjectModel;
using System.Windows.Input;
using MaaYYS.App.Services;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Localization;

namespace MaaYYS.App.ViewModels;

/// <summary>
/// 「设置 → 高级设置 → 账号管理」：与「打开游戏 → 高级设置」共用同一份 <see cref="AccountSettings"/>。
/// <para>
/// 空列表时只有一个居中的「添加账号」按钮；添加后每行两个输入框：
/// 左边是备注（写进 <see cref="AccountEntry.Name"/>，同步到账户名称下拉候选），
/// 右边是账号名称（写进 <see cref="AccountEntry.Secret"/>，失焦自动遮蔽、聚焦显示明文）。
/// </para>
/// </summary>
public sealed class AccountManagementSettingsViewModel : SettingsSectionViewModel
{
    public AccountManagementSettingsViewModel(InstanceWorkspace? workspace)
        : base(workspace)
    {
        AddAccountCommand = new RelayCommand(_ => AddAccount());
        Reload();
    }

    /// <summary>账号行（空列表 = 只显示居中的添加按钮）。</summary>
    public ObservableCollection<AccountManagementRowViewModel> Rows { get; } = [];

    public bool HasAccounts => Rows.Count > 0;

    public bool NoAccounts => Rows.Count == 0;

    public ICommand AddAccountCommand { get; }

    private void Reload()
    {
        Rows.Clear();
        foreach (AccountEntry entry in Settings.Accounts.Accounts)
        {
            // 字段全空的条目是历史遗留的占位（早期「添加主号」会直接插一条空记录），
            // 不算用户配置过的账号：否则一进页面就显示两行空输入框，而不是那个居中的添加按钮。
            if (IsBlank(entry))
            {
                continue;
            }

            Rows.Add(new AccountManagementRowViewModel(entry.Id, entry.Name, entry.Secret, SaveRow));
        }

        OnPropertyChanged(nameof(HasAccounts));
        OnPropertyChanged(nameof(NoAccounts));
    }

    private void AddAccount()
    {
        // 有历史遗留的空条目就复用它，别再插一条（同样是两个输入框，但不会越点越多空记录）
        AccountEntry? blank = Settings.Accounts.Accounts.FirstOrDefault(IsBlank);
        AccountEntry entry = blank ?? Settings.Accounts.Add();

        Rows.Add(new AccountManagementRowViewModel(entry.Id, entry.Name, entry.Secret, SaveRow));
        OnPropertyChanged(nameof(HasAccounts));
        OnPropertyChanged(nameof(NoAccounts));
        SaveSettings();

        Log(string.Format(
            Strings.T("Code.AccountManagementSettingsViewModel.001", "已添加账号条目（{0}）"),
            string.IsNullOrWhiteSpace(entry.Name)
                ? Strings.T("ManageAccounts.Unnamed", "（未命名）")
                : entry.Name));
    }

    private static bool IsBlank(AccountEntry entry)
        => string.IsNullOrWhiteSpace(entry.Name)
           && string.IsNullOrWhiteSpace(entry.Secret)
           && string.IsNullOrWhiteSpace(entry.Server);

    /// <summary>按 Id 回写（UpdateSettings 会深拷贝替换条目，不能持引用）。</summary>
    private void SaveRow(string id, string name, string secret)
    {
        AccountEntry? entry = Settings.Accounts.Accounts
            .FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
        if (entry is null)
        {
            return;
        }

        entry.Name = name ?? string.Empty;
        entry.Secret = secret ?? string.Empty;
        SaveSettings();
    }
}

/// <summary>一个账号输入行：备注 + 遮蔽显示的账号名称。</summary>
public sealed class AccountManagementRowViewModel : ViewModelBase
{
    private readonly Action<string, string, string> _save;
    private string _remark;
    private string _secret;
    private bool _revealed;

    public AccountManagementRowViewModel(string id, string remark, string secret, Action<string, string, string> save)
    {
        Id = id ?? string.Empty;
        _remark = remark ?? string.Empty;
        _secret = secret ?? string.Empty;
        _save = save;
    }

    public string Id { get; }

    /// <summary>备注 = 账户名称，同步到「打开游戏」高级设置里的账户名称下拉。</summary>
    public string Remark
    {
        get => _remark;
        set
        {
            if (SetProperty(ref _remark, value ?? string.Empty))
            {
                Save();
            }
        }
    }

    /// <summary>账号名称明文（内部与落盘用）。</summary>
    public string Secret
    {
        get => _secret;
        private set => SetProperty(ref _secret, value ?? string.Empty);
    }

    /// <summary>输入框里显示的文字：聚焦时明文，失焦后中间遮蔽。</summary>
    public string DisplaySecret
    {
        get => _revealed ? _secret : AccountSecretMask.Apply(_secret);
        set
        {
            // 只有 Reveal 状态下 TextBox 才会被用户编辑；遮蔽态的 setter 来自绑定回写，忽略。
            if (!_revealed || string.Equals(value, _secret, StringComparison.Ordinal))
            {
                return;
            }

            Secret = value ?? string.Empty;
            Save();
        }
    }

    /// <summary>输入框是否展开明文（聚焦时 true）。</summary>
    public bool IsRevealed => _revealed;

    /// <summary>聚焦：展开明文。</summary>
    public void Reveal()
    {
        if (_revealed)
        {
            return;
        }

        _revealed = true;
        OnPropertyChanged(nameof(IsRevealed));
        OnPropertyChanged(nameof(DisplaySecret));
    }

    /// <summary>失焦：重新遮蔽。</summary>
    public void Conceal()
    {
        if (!_revealed)
        {
            return;
        }

        _revealed = false;
        OnPropertyChanged(nameof(IsRevealed));
        OnPropertyChanged(nameof(DisplaySecret));
    }

    private void Save() => _save(Id, _remark, _secret);
}
