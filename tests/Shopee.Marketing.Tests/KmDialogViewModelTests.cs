using System;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing.Tests;

public sealed class KmDialogViewModelTests
{
    [Fact]
    public void DungThamSoKm_DungNgayChonTrenForm_KhongCongThemMotNgayNua()
    {
        var cf = KmConfigRepository.MacDinh(1);
        var vm = new KmDialogViewModel(1, "acc@shop.vn", 10, cf);

        // Mặc định ngày trên form là ngày mai (D+1)
        var expectedTomorrow = KmLichTuDong.NgayBatDau(DateTime.Now);
        Assert.Equal(expectedTomorrow, vm.Ngay.Date);
        var ts = vm.DungThamSoKm();
        Assert.Equal(expectedTomorrow, ts.NgayBatDau);
        Assert.Equal(expectedTomorrow.AddDays(180), ts.NgayKetThuc);

        // Đổi sang ngày cụ thể -> gửi đúng ngày đó
        vm.Ngay = new DateTime(2026, 12, 20);
        var ts2 = vm.DungThamSoKm();
        Assert.Equal(new DateTime(2026, 12, 20), ts2.NgayBatDau);
        Assert.Equal(new DateTime(2026, 12, 20).AddDays(180), ts2.NgayKetThuc);
    }

    [Fact]
    public void ThuChayFlash_HopLe_DatVongVaGoiFlashDaKiem()
    {
        var bayGio = new DateTime(2026, 12, 15, 14, 0, 0);
        var cf = KmConfigRepository.MacDinh(1) with { FlashPhanTramGiam = 15, FlashSoLuongThamGia = 8 };
        var vm = new KmDialogViewModel(1, "acc@shop.vn", 5, cf);

        Assert.NotNull(vm.ThuChayFlash(bayGio));
        Assert.Equal(LoaiChuongTrinh.FlashSale, vm.VongYeuCauChay);
        Assert.NotNull(vm.ThamSoFlashDaKiem);
        Assert.Equal(new DateTime(2026, 12, 16), vm.ThamSoFlashDaKiem!.NgayDich);
        Assert.Equal(15, vm.ThamSoFlashDaKiem.PhanTramGiam);
        Assert.Equal(8, vm.ThamSoFlashDaKiem.SoLuongThamGia);
    }

    [Fact]
    public void ThuChayFlash_PhanTramKhongHopLe_TuChoiVaGiuLoi()
    {
        var bayGio = new DateTime(2026, 12, 15, 14, 0, 0);
        var vm = new KmDialogViewModel(1, "acc@shop.vn", 5, KmConfigRepository.MacDinh(1));
        vm.FlashPhanTramGiam = 100;

        Assert.Null(vm.ThuChayFlash(bayGio));
        Assert.NotNull(vm.Loi);
        Assert.Null(vm.VongYeuCauChay);
        Assert.Null(vm.ThamSoFlashDaKiem);
    }

    [Fact]
    public void ThuChayCombo_HopLe_DatThamSoComboDaKiem_NgayMai()
    {
        var bayGio = new DateTime(2026, 12, 15, 14, 0, 0);
        var vm = new KmDialogViewModel(1, "acc@shop.vn", 5, KmConfigRepository.MacDinh(1));

        Assert.NotNull(vm.ThuChayCombo(bayGio));
        Assert.Equal(LoaiChuongTrinh.Combo, vm.VongYeuCauChay);
        Assert.NotNull(vm.ThamSoComboDaKiem);
        Assert.Equal(new DateTime(2026, 12, 16), vm.ThamSoComboDaKiem!.NgayBatDau);
    }

    [Fact]
    public void BanLuuSauForm_GiuMocChayTuoiTuDb_VaDongDauOwner()
    {
        var lucLuu = new DateTime(2026, 12, 15, 10, 5, 0);
        var banNap = KmConfigRepository.MacDinh(1) with { PhanTram = 5 };
        var tuoi = banNap with { LanChayCuoi = new DateTime(2026, 12, 15, 10, 2, 0) };
        var moi = banNap with { PhanTram = 12, TuDong = true };

        var luu = KmDialogViewModel.BanLuuSauForm(tuoi, banNap, moi, "may-1:orders", lucLuu);
        Assert.NotNull(luu);
        Assert.Equal(12, luu!.PhanTram);
        Assert.Equal(tuoi.LanChayCuoi, luu.LanChayCuoi);
        Assert.Equal("may-1:orders", luu.OwnerMachine);
        Assert.Equal(lucLuu, luu.CfgUpdatedAt);
    }

    [Fact]
    public void HienNutDev_TheoThamSoHoacBienMoiTruong()
    {
        var cf = KmConfigRepository.MacDinh(1);
        Assert.True(new KmDialogViewModel(1, "a", 1, cf, hienNutDev: true).HienNutDev);
        Assert.False(new KmDialogViewModel(1, "a", 1, cf, hienNutDev: false).HienNutDev);
    }
}
