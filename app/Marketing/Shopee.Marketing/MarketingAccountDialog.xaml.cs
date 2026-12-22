using System.Windows;

namespace Shopee.Marketing;

public partial class MarketingAccountDialog : Window
{
    private readonly MarketingAccountDialogViewModel _vm;
    private bool _syncingPassword;

    public MarketingAccountInput? KetQua { get; private set; }

    public MarketingAccountDialog(MarketingAccountDialogViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();

        _syncingPassword = true;
        try
        {
            ShopeePasswordBox.Password = vm.Password ?? string.Empty;
            VerifyPasswordBox.Password = vm.VerifyEmailPassword ?? string.Empty;
        }
        finally
        {
            _syncingPassword = false;
        }

        Loaded += (_, _) => EmailBox.Focus();
    }

    private void ShopeePasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword) { return; }
        _syncingPassword = true;
        try { _vm.Password = ShopeePasswordBox.Password; }
        finally { _syncingPassword = false; }
    }

    private void VerifyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword) { return; }
        _syncingPassword = true;
        try { _vm.VerifyEmailPassword = VerifyPasswordBox.Password; }
        finally { _syncingPassword = false; }
    }

    private void ToggleShopeePassword_Click(object sender, RoutedEventArgs e)
    {
        _syncingPassword = true;
        try
        {
            if (!_vm.ShowPassword)
            {
                _vm.Password = ShopeePasswordBox.Password;
                _vm.ShowPassword = true;
            }
            else
            {
                ShopeePasswordBox.Password = _vm.Password ?? string.Empty;
                _vm.ShowPassword = false;
            }
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void ToggleVerifyPassword_Click(object sender, RoutedEventArgs e)
    {
        _syncingPassword = true;
        try
        {
            if (!_vm.ShowVerifyEmailPassword)
            {
                _vm.VerifyEmailPassword = VerifyPasswordBox.Password;
                _vm.ShowVerifyEmailPassword = true;
            }
            else
            {
                VerifyPasswordBox.Password = _vm.VerifyEmailPassword ?? string.Empty;
                _vm.ShowVerifyEmailPassword = false;
            }
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!_vm.ShowPassword) { _vm.Password = ShopeePasswordBox.Password; }
        if (!_vm.ShowVerifyEmailPassword) { _vm.VerifyEmailPassword = VerifyPasswordBox.Password; }

        var input = _vm.TryBuildInput();
        if (input is null)
        {
            return;
        }

        KetQua = input;
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
