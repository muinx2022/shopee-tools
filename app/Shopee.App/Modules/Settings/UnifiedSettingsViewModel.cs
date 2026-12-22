using CommunityToolkit.Mvvm.ComponentModel;
using Shopee.Core.Infrastructure;
using Shopee.Suite.Services;
using OrdersSettingsViewModel = XuLyDonShopee.App.ViewModels.SettingsViewModel;

namespace Shopee.Suite.Modules.Settings;

/// <summary>Một mức THU PHÓNG giao diện cho ComboBox: hệ số (1.15) + nhãn phần trăm ("115%").</summary>
public sealed record ZoomOption(double Value)
{
    public override string ToString() => UiZoomStore.Percent(Value) + (Value == UiZoomStore.Default ? " (mặc định)" : "");
}

/// <summary>
/// ViewModel cho màn Cài đặt GỘP: giữ 2 VM cài đặt con (suite + đơn hàng) để một màn chia section hiển thị
/// cả hai, CỘNG mức thu phóng giao diện. Không thêm logic nghiệp vụ khác — mỗi section vẫn dùng đúng
/// VM/command sẵn có. Section "Đơn hàng" ẩn khi module đơn hàng không khởi tạo được (<see cref="Orders"/> null).
/// </summary>
public sealed partial class UnifiedSettingsViewModel : ObservableObject
{
    public UnifiedSettingsViewModel(SettingsViewModel suite, OrdersSettingsViewModel? orders, ProxySettingsViewModel? proxy = null)
    {
        Suite = suite;
        Orders = orders;
        Proxy = proxy ?? new ProxySettingsViewModel();

        Zooms = Array.ConvertAll(UiZoomStore.Steps, v => new ZoomOption(v));
        _selectedZoom = NearestZoom(UiZoom.Current);

        // Đổi bằng phím tắt (Ctrl +/−/0) → ComboBox ở đây phải theo, không hiện số cũ.
        UiZoom.Changed += () => SelectedZoom = NearestZoom(UiZoom.Current);
    }

    /// <summary>Cài đặt Shopee Suite (đồng bộ Hub · phiên bản/cập nhật).</summary>
    public SettingsViewModel Suite { get; }

    /// <summary>Cài đặt kho Proxy dùng chung (Gắn video + Scrape Data).</summary>
    public ProxySettingsViewModel Proxy { get; }

    /// <summary>Cài đặt module Đơn hàng (trình duyệt · thư mục phiếu · chu kỳ · GSheet). null nếu module không chạy.</summary>
    public OrdersSettingsViewModel? Orders { get; }

    /// <summary>true khi có module đơn hàng → hiện section "Đơn hàng".</summary>
    public bool HasOrders => Orders is not null;

    /// <summary>Các mức thu phóng cho ComboBox (đúng dải nấc của phím tắt Ctrl +/−).</summary>
    public ZoomOption[] Zooms { get; }

    /// <summary>Mức thu phóng đang chọn — áp NGAY khi đổi (không cần lưu/khởi động lại).</summary>
    [ObservableProperty] private ZoomOption _selectedZoom;

    partial void OnSelectedZoomChanged(ZoomOption value) => UiZoom.Set(value.Value);

    /// <summary>Nấc gần <paramref name="zoom"/> nhất — để ComboBox vẫn chọn được khi mức đến từ file cấu hình
    /// sửa tay (giá trị lẻ, không trùng nấc nào).</summary>
    private ZoomOption NearestZoom(double zoom)
    {
        var best = Zooms[0];
        foreach (var z in Zooms)
            if (Math.Abs(z.Value - zoom) < Math.Abs(best.Value - zoom)) best = z;
        return best;
    }
}
