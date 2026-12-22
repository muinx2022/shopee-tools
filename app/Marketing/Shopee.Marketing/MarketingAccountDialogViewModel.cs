using CommunityToolkit.Mvvm.ComponentModel;
using XuLyDonShopee.Core.Models;

namespace Shopee.Marketing;

/// <summary>ViewModel cho hộp thoại thêm / sửa Subaccount Marketing.</summary>
public sealed partial class MarketingAccountDialogViewModel : ObservableObject
{
    public MarketingAccountDialogViewModel() : this(null)
    {
    }

    public MarketingAccountDialogViewModel(Account? existing)
    {
        if (existing is not null)
        {
            AccountId = existing.Id;
            IsEdit = true;
            _email = existing.Email;
            _password = existing.Password;
            _verifyEmail = existing.VerifyEmail ?? string.Empty;
            _verifyEmailPassword = existing.VerifyEmailPassword ?? string.Empty;
            _note = existing.Note ?? string.Empty;
        }
    }

    public long AccountId { get; }
    public bool IsEdit { get; }
    public string Title => IsEdit ? "Sửa Subaccount Marketing" : "Thêm Subaccount Marketing";

    [ObservableProperty] private string _email = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private bool _showPassword;
    [ObservableProperty] private string _verifyEmail = string.Empty;
    [ObservableProperty] private string _verifyEmailPassword = string.Empty;
    [ObservableProperty] private bool _showVerifyEmailPassword;
    [ObservableProperty] private string _note = string.Empty;
    [ObservableProperty] private string? _errorMessage;

    public string TogglePasswordText => ShowPassword ? "Ẩn" : "Hiện";
    public string ToggleVerifyPasswordText => ShowVerifyEmailPassword ? "Ẩn" : "Hiện";

    partial void OnShowPasswordChanged(bool value) => OnPropertyChanged(nameof(TogglePasswordText));
    partial void OnShowVerifyEmailPasswordChanged(bool value) => OnPropertyChanged(nameof(ToggleVerifyPasswordText));

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Email))
        {
            return "Tên đăng nhập không được để trống.";
        }
        if (string.IsNullOrEmpty(Password))
        {
            return "Vui lòng nhập mật khẩu Shopee.";
        }
        return null;
    }

    public MarketingAccountInput? TryBuildInput()
    {
        var err = Validate();
        ErrorMessage = err;
        if (err is not null)
        {
            return null;
        }

        return new MarketingAccountInput(
            AccountId,
            Email.Trim(),
            Password,
            (VerifyEmail ?? string.Empty).Trim(),
            VerifyEmailPassword ?? string.Empty,
            string.IsNullOrWhiteSpace(Note) ? null : Note.Trim());
    }
}
