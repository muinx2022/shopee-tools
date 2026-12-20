using CommunityToolkit.Mvvm.ComponentModel;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// Một dòng lưới tab "Shops" bên Check đơn: X lỗi địa chỉ | tên Shop (Tổng số sp: xxx / yyy) | Chuẩn bị hàng.
/// Ba cột KM | Combo | Flash Sale đã chuyển hẳn sang Tab Marketing (15/12/2026).
/// </summary>
public sealed partial class ShopPrepareRow : ObservableObject
{
    public ShopPrepareRow(string shopName, string shopLogin, int preparedCount,
        int? tongSoSp = null, int? gioiHanSp = null)
    {
        ShopName = shopName;
        ShopLogin = shopLogin;
        PreparedCount = preparedCount;
        TongSoSp = tongSoSp;
        GioiHanSp = gioiHanSp;
    }

    public string ShopName { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShopHienThi))]
    private int? _tongSoSp;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShopHienThi))]
    private int? _gioiHanSp;

    public string ShopHienThi
    {
        get
        {
            var sp = TongSoSp.HasValue ? TongSoSp.Value.ToString() : "—";
            var limit = GioiHanSp.HasValue ? GioiHanSp.Value.ToString() : "—";
            return $"{ShopName} (Tổng số sp: {sp} / {limit})";
        }
    }

    public string ShopLogin { get; }

    [ObservableProperty]
    private int _preparedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTick))]
    private bool _daKiemTra;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTick))]
    private bool _isChecking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoiDiaChi))]
    private bool _coLoiDiaChi;

    public bool ShowLoiDiaChi => CoLoiDiaChi;
    public bool ShowTick => DaKiemTra && !IsChecking;
}
