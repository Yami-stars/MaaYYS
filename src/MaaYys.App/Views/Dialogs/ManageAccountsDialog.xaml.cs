using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using MaaYys.Engine.Config;

namespace MaaYys.App.Views.Dialogs;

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
        ? MaaYys.Engine.Localization.Strings.T("ManageAccounts.Unnamed", "（未命名）")
        : Name;
}

public partial class ManageAccountsDialog : Window
{
    private readonly AccountSettings _settings;
    private readonly System.Action _onChanged;
    private readonly ObservableCollection<ManageAccountRow> _rows = [];

    /// <summary>
    /// 传入账号设置（配置里的同一实例）与改动回调；设主号/删除就地改 settings 后调 onChanged 落盘。
    /// </summary>
    public ManageAccountsDialog(AccountSettings settings, System.Action onChanged)
    {
        InitializeComponent();
        _settings = settings;
        _onChanged = onChanged;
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

    private void SetMain_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ManageAccountRow row })
        {
            _settings.SetMain(row.Entry.Id);
            _onChanged();
            Reload();
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ManageAccountRow row })
        {
            _settings.Remove(row.Entry.Id);
            _onChanged();
            Reload();
        }
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
