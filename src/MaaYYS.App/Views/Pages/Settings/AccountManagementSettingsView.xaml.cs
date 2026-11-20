using System.Windows;
using System.Windows.Controls;
using MaaYYS.App.ViewModels;

namespace MaaYYS.App.Views.Pages.Settings;

public partial class AccountManagementSettingsView : UserControl
{
    public AccountManagementSettingsView()
    {
        InitializeComponent();
    }

    private void SecretBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box && box.DataContext is AccountManagementRowViewModel row)
        {
            row.Reveal();
            box.SelectAll();
        }
    }

    private void SecretBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box && box.DataContext is AccountManagementRowViewModel row)
        {
            row.Conceal();
        }
    }
}
