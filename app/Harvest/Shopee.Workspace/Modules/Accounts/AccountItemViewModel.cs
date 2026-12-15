using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Shopee.Core.Accounts;
using Shopee.Workspace.Infrastructure;

namespace Shopee.Workspace.Modules.Accounts;

/// <summary>Bao một <see cref="ShopeeAccount"/> để bind 2 chiều trong lưới + form chi tiết.
/// Mọi setter ghi thẳng vào model nền nên chỉ cần gọi store.Save() là lưu được.</summary>
public sealed class AccountItemViewModel : ObservableObject
{
    public ShopeeAccount Model { get; }

    public AccountItemViewModel(ShopeeAccount model) => Model = model;

    public string Label
    {
        get => Model.Label;
        set { if (Model.Label != value) { Model.Label = value; OnChanged(nameof(Label), nameof(DisplayName)); } }
    }

    public string ShopeeAccountLogin
    {
        get => Model.ShopeeAccountLogin;
        set { if (Model.ShopeeAccountLogin != value) { Model.ShopeeAccountLogin = value; OnChanged(nameof(ShopeeAccountLogin), nameof(Username), nameof(DisplayName)); } }
    }

    public bool OpenWithShopeeAccount
    {
        get => Model.OpenWithShopeeAccount;
        set { if (Model.OpenWithShopeeAccount != value) { Model.OpenWithShopeeAccount = value; OnPropertyChanged(); } }
    }

    public string KiotProxyKey
    {
        get => Model.KiotProxyKey;
        set { if (Model.KiotProxyKey != value) { Model.KiotProxyKey = value; OnChanged(nameof(KiotProxyKey), nameof(ProxySummary)); } }
    }

    public string Region
    {
        get => Model.Region;
        set { if (Model.Region != value) { Model.Region = value; OnChanged(nameof(Region), nameof(ProxySummary)); } }
    }

    public string ProxyType
    {
        get => Model.ProxyType;
        set { if (Model.ProxyType != value) { Model.ProxyType = value; OnPropertyChanged(); } }
    }

    public string ManualProxy
    {
        get => Model.ManualProxy;
        set { if (Model.ManualProxy != value) { Model.ManualProxy = value; OnChanged(nameof(ManualProxy), nameof(ProxySummary)); } }
    }

    public bool RequireProxy
    {
        get => Model.RequireProxy;
        set { if (Model.RequireProxy != value) { Model.RequireProxy = value; OnPropertyChanged(); } }
    }

    public bool Disabled
    {
        get => Model.Disabled;
        set { if (Model.Disabled != value) { Model.Disabled = value; OnChanged(nameof(Disabled), nameof(UsageStatus), nameof(UsageStatusBrush)); } }
    }

    public string Username => Model.Username;
    public string DisplayName => Model.DisplayName;
    public string ProxySummary => Model.ProxySummary;
    public string LastError => Model.LastError ?? "";   // lý do dính captcha/lỗi (khi xem bộ lọc "Bị lỗi")

    /// <summary>Tình trạng dùng tk theo lượt chạy hiện tại (Failed / Đang / Đã / Chưa dùng).
    /// Tài khoản đã bị đánh dấu Disabled/Failed luôn hiển thị "Failed" màu đỏ (kể cả khi đang rảnh).</summary>
    public string UsageStatus => Model.Disabled
        ? "Failed"
        : ShopeeAccountUsage.Shared.Status(Model.Id);

    /// <summary>Màu chữ cột Tình trạng theo giá trị (xanh=đang · accent=đã · đỏ=failed/captcha · xám=chưa).
    /// Brush lấy từ <see cref="AppBrushes"/> (đã Freeze) vì dòng lưới có thể dựng từ luồng nền.</summary>
    public Brush UsageStatusBrush => UsageStatus switch
    {
        "Đang dùng" => AppBrushes.Success,
        "Đã dùng" => AppBrushes.Accent,
        "Failed" or "⚠ Captcha" => AppBrushes.Danger,
        _ => AppBrushes.Muted,
    };

    /// <summary>Báo UI làm mới cột Tình trạng (gọi khi ShopeeAccountUsage đổi).</summary>
    public void RefreshUsage() { OnPropertyChanged(nameof(UsageStatus)); OnPropertyChanged(nameof(UsageStatusBrush)); }

    private void OnChanged(params string[] names)
    {
        foreach (var n in names) OnPropertyChanged(n);
    }
}
