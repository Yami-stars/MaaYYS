using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using MaaYYS.Engine.Config;

namespace MaaYYS.App.Views.Dialogs;

/// <summary>管理账号对话框的一行：直接持有配置条目引用。</summary>
public sealed class ManageAccountRow
{
    public ManageAccountRow(AccountEntry entry) => Entry = entry;

    public AccountEntry Entry { get; }

    public string Name => Entry.Name;

    public string Server => Entry.Server;

    public bool IsMain => Entry.IsMain;

    /// <summary>列表里的显示名：还没填名字时给个占位，避免整行看起来是空的。</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name)
        ? MaaYYS.Engine.Localization.Strings.T("ManageAccounts.Unnamed", "（未命名）")
        : Name;
}

public partial class ManageAccountsDialog : Window, IModalDialog
{
    private readonly AccountSettings _settings;
    private readonly System.Action _onChanged;
    private readonly System.Action? _onStructureChanged;
    private readonly ObservableCollection<ManageAccountRow> _rows = [];

    /// <summary>
    /// 传入账号设置（配置里的同一实例）与改动回调；设主号/删除就地改 settings 后调 onChanged 落盘，
    /// 再调 <paramref name="onStructureChanged"/> 让主界面的账号行**当场**重建 —— 不必等关窗口。
    /// </summary>
    public ManageAccountsDialog(
        AccountSettings settings,
        System.Action onChanged,
        System.Action? onStructureChanged = null)
    {
        InitializeComponent();
        _settings = settings;
        _onChanged = onChanged;
        _onStructureChanged = onStructureChanged;
        Reload();
    }

    private void Reload()
    {
        _rows.Clear();
        foreach (AccountEntry entry in _settings.Accounts)
        {
            _rows.Add(new ManageAccountRow(entry));
        }

        AccountList.ItemsSource = _rows;
    }

    /// <summary>落盘 + 通知主界面重建账号行（列表结构的改动：删除 / 设主号）。</summary>
    private void ApplyChange()
    {
        _onChanged();
        Reload();
        _onStructureChanged?.Invoke();
    }

    private void SetMain_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ManageAccountRow row })
        {
            _settings.SetMain(row.Entry.Id);
            ApplyChange();
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ManageAccountRow row })
        {
            _settings.Remove(row.Entry.Id);
            ApplyChange();
        }
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        ModalResult = true;
        Close();
    }

    /// <summary>走 <see cref="ModalHost"/>（Show 而非 ShowDialog）时用它回报结果。</summary>
    public bool? ModalResult { get; private set; }
}
