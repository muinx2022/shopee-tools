using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing.Tests;

public sealed class MarketingHostTests
{
    [Fact]
    public void KmTienDoStore_LuuVaNapLaiTienDo_BoQuaShopDaXong()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mkt-tiendo-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store1 = new KmTienDoStore(() => dir);
            var ngay = new DateOnly(2026, 12, 16);
            store1.GhiThemXongFlash(10, ngay, new[] { "shopA" });
            store1.GhiSoShopThayFlash(10, ngay, 3);
            store1.GhiThemXongKmCombo(10, LoaiChuongTrinh.ChuongTrinhShop, new[] { "shop1" });

            // Khởi động lại (instance mới đọc từ đĩa)
            var store2 = new KmTienDoStore(() => dir);
            Assert.Contains("shopA", store2.LayTapXongFlash(10, ngay));
            Assert.Equal(3, store2.LaySoShopTungThayFlash(10, ngay));
            Assert.Contains("shop1", store2.LayTapXongKmCombo(10, LoaiChuongTrinh.ChuongTrinhShop));

            store2.DonFlashTruocNgay(ngay.AddDays(1));
            store2.XoaKmCombo(10, LoaiChuongTrinh.ChuongTrinhShop);
            var store3 = new KmTienDoStore(() => dir);
            Assert.Empty(store3.LayTapXongFlash(10, ngay));
            Assert.Empty(store3.LayTapXongKmCombo(10, LoaiChuongTrinh.ChuongTrinhShop));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task ChayNhipLich_BoQuaTaiKhoanDangBanBenProductMan_NhungVanChayTaiKhoanKhac()
    {
        using var svc = new FakeMarketingServices();
        var accA = svc.ThemTaiKhoan("a@shop.vn");
        var accB = svc.ThemTaiKhoan("b@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(accA.Id) with { TuDong = true, FlashBat = true });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(accB.Id) with { TuDong = true, FlashBat = true });
        svc.TaiKhoanBanProductMan.Add(accA.Id);

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var daChay = new List<(long AccountId, LoaiChuongTrinh Loai)>();
        host.ChayVongTuDongChoTest = (id, loai) =>
        {
            daChay.Add((id, loai));
            return Task.CompletedTask;
        };

        var bayGio = new DateTime(2026, 12, 15, 11, 0, 0);
        host.GioHienTai = () => bayGio;
        await host.ChayNhipLichKmAsync(bayGio);

        // Bỏ qua A (đang bận bên Product Man), chạy B với ưu tiên Flash Sale!
        Assert.Single(daChay);
        Assert.Equal((accB.Id, LoaiChuongTrinh.FlashSale), daChay[0]);

        // Nhật ký của A ghi lý do bỏ qua 1 lần; nhịp sau 5 phút KHÔNG spam thêm dòng trùng
        var logCount1 = host.LogStore.Snapshot(accA.Email).Count(l => l.Contains("Product Man", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, logCount1);

        var sau5Phut = bayGio.AddMinutes(5);
        host.GioHienTai = () => sau5Phut;
        await host.ChayNhipLichKmAsync(sau5Phut);
        var logCount2 = host.LogStore.Snapshot(accA.Email).Count(l => l.Contains("Product Man", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, logCount2);
    }

    [Fact]
    public async Task ChayNhipLich_UuTienFlashTruocKmTruocCombo()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("prio@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc.Id) with { TuDong = true, ComboBat = true, FlashBat = true });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var daChay = new List<LoaiChuongTrinh>();
        host.ChayVongTuDongChoTest = (_, loai) =>
        {
            daChay.Add(loai);
            return Task.CompletedTask;
        };

        // Cả 3 đều tới hạn -> Flash đi trước
        var t1 = new DateTime(2026, 12, 15, 10, 0, 0);
        host.GioHienTai = () => t1;
        await host.ChayNhipLichKmAsync(t1);
        Assert.Equal(new[] { LoaiChuongTrinh.FlashSale }, daChay);

        // Flash đã xong hôm nay -> KM đi trước Combo
        var t2 = new DateTime(2026, 12, 15, 10, 10, 0);
        host.GioHienTai = () => t2;
        svc.KmConfig.Save(svc.KmConfig.Get(acc.Id) with { FlashLanChayCuoi = new DateTime(2026, 12, 15, 10, 5, 0) });
        daChay.Clear();
        await host.ChayNhipLichKmAsync(t2);
        Assert.Equal(new[] { LoaiChuongTrinh.ChuongTrinhShop }, daChay);

        // KM đã xong -> Combo chạy
        var t3 = new DateTime(2026, 12, 15, 10, 20, 0);
        host.GioHienTai = () => t3;
        svc.KmConfig.Save(svc.KmConfig.Get(acc.Id) with { LanChayCuoi = new DateTime(2026, 12, 15, 10, 15, 0) });
        daChay.Clear();
        await host.ChayNhipLichKmAsync(t3);
        Assert.Equal(new[] { LoaiChuongTrinh.Combo }, daChay);
    }

    [Fact]
    public async Task ChayTay_KhiTaiKhoanDangBanBenProductMan_TuChoiRoRang()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("busy@shop.vn");
        svc.TaiKhoanBanProductMan.Add(acc.Id);

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var kq = await host.ChayFlashSaleAsync(
            acc.Id, acc.Email, new ThamSoFlashSale(new DateTime(2026, 12, 16), 10, 5),
            hanChot: new DateTime(2026, 12, 15, 22, 15, 0));

        Assert.Equal(KieuKetCucMarketing.BanBenProductMan, kq.Kieu);
        Assert.Contains("Product Man", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MoFormKm_TaiKhoanVaoThang_BiChanNgayTuCuaVao()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("direct@shop.vn", KieuDangNhap.VaoThang);

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var daMoDialog = false;
        host.MoHopThoaiKm = _ => { daMoDialog = true; return false; };

        await host.MoFormKmAsync(acc.Id);
        Assert.False(daMoDialog);
        Assert.Contains(host.LogStore.Snapshot(acc.Email), l => l.Contains("vào thẳng", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ChotLuotFlash_ChiGhiFlashLanChayCuoiKhiPhuDuMoiShop()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("fl@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        var luc = new DateTime(2026, 12, 15, 14, 0, 0);
        var ngayDichDt = KmLichTuDong.NgayDichFlash(luc);
        var ngayDich = DateOnly.FromDateTime(ngayDichDt);
        host.TienDoStore.GhiSoShopThayFlash(acc.Id, ngayDich, 2);

        // Mới xong 1/2 shop -> chưa ghi FlashLanChayCuoi, nhưng lưu shopA vào tiến độ
        var kq1 = new KetQuaKm(new[]
        {
            new KetQuaKmMotShop("1", "Shop A", DaTao: true, SoSanPham: 10, BoQua: null, Loi: null, ShopLogin: "shopA"),
            new KetQuaKmMotShop("2", "Shop B", DaTao: false, SoSanPham: 0, BoQua: null, Loi: "mất mạng", ShopLogin: "shopB"),
        }, Captcha: false, Loi: null);
        host.ChotLuotFlash(acc.Id, acc.Email, ngayDichDt, kq1, luc);

        Assert.Null(svc.KmConfig.Get(acc.Id).FlashLanChayCuoi);
        Assert.Contains("shopA", host.TienDoStore.LayTapXongFlash(acc.Id, ngayDich));

        // Xong nốt shopB -> đủ 2/2 -> ghi FlashLanChayCuoi và xoá tiến độ tạm
        var kq2 = new KetQuaKm(new[]
        {
            new KetQuaKmMotShop("2", "Shop B", DaTao: true, SoSanPham: 8, BoQua: null, Loi: null, ShopLogin: "shopB"),
        }, Captcha: false, Loi: null);
        host.ChotLuotFlash(acc.Id, acc.Email, ngayDichDt, kq2, luc.AddMinutes(30));

        Assert.Equal(luc.AddMinutes(30), svc.KmConfig.Get(acc.Id).FlashLanChayCuoi);
        var tapXong = host.TienDoStore.LayTapXongFlash(acc.Id, ngayDich);
        Assert.Contains("shopA", tapXong);
        Assert.Contains("shopB", tapXong);
    }
}
