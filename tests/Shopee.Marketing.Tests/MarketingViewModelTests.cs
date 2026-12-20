using System;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing.Tests;

public sealed class MarketingViewModelTests
{
    [Fact]
    public void NapTaiKhoan_VaBang4Cot_HienThiDungSoLieuTheoNgay()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("mkt@shop.vn");
        svc.Results.UpsertShops(acc.Id, new[]
        {
            new ShopListItem("101", "Shop Một", "shop1"),
            new ShopListItem("102", "Shop Hai", "shop2"),
        });
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        svc.Results.CongSoSanPhamChuongTrinh(acc.Id, "shop1", today, LoaiChuongTrinh.ChuongTrinhShop, 15);
        svc.Results.CongSoSanPhamChuongTrinh(acc.Id, "shop1", today, LoaiChuongTrinh.Combo, 6);
        svc.Results.CongSoSanPhamChuongTrinh(acc.Id, "shop2", today, LoaiChuongTrinh.FlashSale, 10);

        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);

        Assert.Single(vm.Accounts);
        Assert.NotNull(vm.SelectedRow);
        Assert.Equal(2, vm.ShopRows.Count);

        var r1 = vm.ShopRows[0];
        Assert.Equal("Shop Một", r1.ShopName);
        Assert.Equal("15", r1.KmHienThi);
        Assert.True(r1.ShowTickKm);
        Assert.Equal("6", r1.ComboHienThi);
        Assert.True(r1.ShowTickCombo);
        Assert.Equal("—", r1.FlashHienThi);
        Assert.False(r1.ShowTickFlash);

        var r2 = vm.ShopRows[1];
        Assert.Equal("Shop Hai", r2.ShopName);
        Assert.Equal("—", r2.KmHienThi);
        Assert.Equal("10", r2.FlashHienThi);
        Assert.True(r2.ShowTickFlash);
    }

    [Fact]
    public void KiemTraSangNgay_KeoNgayKhiDangXemHomNay_GiuNguyenKhiXemNgayCu()
    {
        using var svc = new FakeMarketingServices();
        svc.ThemTaiKhoan("mkt@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        var homNay = new DateTime(2026, 12, 15, 23, 59, 0);
        host.GioHienTai = () => homNay;

        using var vm = new MarketingViewModel(svc, host);
        Assert.Equal(new DateTime(2026, 12, 15), vm.ResultDate.Date);

        // Qua nửa đêm -> tự sang ngày mới
        Assert.True(vm.KiemTraSangNgay(new DateTime(2026, 12, 16, 0, 1, 0)));
        Assert.Equal(new DateTime(2026, 12, 16), vm.ResultDate.Date);

        // Người dùng chọn ngày cũ -> qua nửa đêm hôm sau KHÔNG giật khỏi tay họ
        vm.ResultDate = new DateTimeOffset(new DateTime(2026, 12, 10));
        Assert.False(vm.KiemTraSangNgay(new DateTime(2026, 12, 17, 0, 1, 0)));
        Assert.Equal(new DateTime(2026, 12, 10), vm.ResultDate.Date);
    }
}
