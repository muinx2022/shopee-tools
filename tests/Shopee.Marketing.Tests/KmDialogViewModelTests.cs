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

    [Fact]
    public void FlashCheDo_MacDinhDoanhSo_ChuyenDoiRadio_VaChuanHoaGiaTriLa()
    {
        var vm = new KmDialogViewModel(1, "acc@shop.vn", 5, KmConfigRepository.MacDinh(1));
        Assert.Equal(KmConfig.FlashCheDoDoanhSo, vm.FlashCheDo);
        Assert.True(vm.FlashCheDoDoanhSo);
        Assert.False(vm.FlashCheDoSku);
        Assert.Contains("Theo doanh số", vm.MoTaCheDoFlash);

        vm.FlashCheDoSku = true;
        Assert.Equal(KmConfig.FlashCheDoSku, vm.FlashCheDo);
        Assert.False(vm.FlashCheDoDoanhSo);
        Assert.True(vm.FlashCheDoSku);
        Assert.Contains("Theo SKU", vm.MoTaCheDoFlash);

        vm.FlashCheDoDoanhSo = true;
        Assert.Equal(KmConfig.FlashCheDoDoanhSo, vm.FlashCheDo);

        // Giá trị lạ trong KmConfig lúc khởi tạo phải được chuẩn hóa về 0
        var vmRac = new KmDialogViewModel(1, "acc@shop.vn", 5, KmConfigRepository.MacDinh(1) with { FlashCheDo = 99 });
        Assert.Equal(KmConfig.FlashCheDoDoanhSo, vmRac.FlashCheDo);
    }

    [Fact]
    public void KiemTraFormFlash_TuChoiCheDoLa_VaThuChayFlashDungCheDo()
    {
        Assert.Null(KmDialogViewModel.KiemTraFormFlash(10, 5, KmConfig.FlashCheDoDoanhSo));
        Assert.Null(KmDialogViewModel.KiemTraFormFlash(10, 5, KmConfig.FlashCheDoSku));
        Assert.NotNull(KmDialogViewModel.KiemTraFormFlash(10, 5, 2));
        Assert.NotNull(KmDialogViewModel.KiemTraFormFlash(10, 5, -1));

        var bayGio = new DateTime(2026, 12, 15, 14, 0, 0);
        var vm = new KmDialogViewModel(1, "acc@shop.vn", 5, KmConfigRepository.MacDinh(1));
        vm.FlashCheDoSku = true;
        Assert.NotNull(vm.ThuChayFlash(bayGio));
        Assert.Equal(KmConfig.FlashCheDoSku, vm.ThamSoFlashDaKiem!.CheDo);

        vm.FlashCheDo = 99;
        Assert.False(vm.CauHinhHopLe);
        Assert.Null(vm.ThuChayFlash(bayGio));
        Assert.NotNull(vm.Loi);
        Assert.Null(vm.VongYeuCauChay);
        Assert.Null(vm.ThamSoFlashDaKiem);
    }

    [Fact]
    public void BanLuuSauForm_LuuFlashCheDo_VaNhanDienThayDoiKhiChiDoiCheDo()
    {
        var luc = new DateTime(2026, 12, 15, 10, 5, 0);
        var banNap = KmConfigRepository.MacDinh(1);
        Assert.Null(KmDialogViewModel.BanLuuSauForm(banNap, banNap, banNap, "may-1", luc));

        var doiCheDo = banNap with { FlashCheDo = KmConfig.FlashCheDoSku };
        var luu = KmDialogViewModel.BanLuuSauForm(banNap, banNap, doiCheDo, "may-1", luc);
        Assert.NotNull(luu);
        Assert.Equal(KmConfig.FlashCheDoSku, luu!.FlashCheDo);
        Assert.Equal(luc, luu.CfgUpdatedAt);
    }
}
