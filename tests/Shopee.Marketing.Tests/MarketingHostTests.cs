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

    [Fact]
    public async Task ChayDaChon_DungThuTuUuTien_VaKiemDauVaoTruocKhiMoBrave()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("seq@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        var thuTu = new List<string>();

        host.ThanChayFlash = (_, _, _, _, _, _) =>
        {
            thuTu.Add("Flash");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };
        host.ThanChayKm = (_, _, _, _, _, _) =>
        {
            thuTu.Add("KM");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };
        host.ThanChayCombo = (_, _, _, _, _, _) =>
        {
            thuTu.Add("Combo");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        // Không tick mục nào -> Loi
        var kqRong = await host.ChayDaChonAsync(acc.Id, false, false, false);
        Assert.Equal(KieuKetCucMarketing.Loi, kqRong.Kieu);

        // Chỉ tick KM -> chỉ KM
        thuTu.Clear();
        var kqKm = await host.ChayDaChonAsync(acc.Id, true, false, false);
        Assert.Equal(KieuKetCucMarketing.HoanTat, kqKm.Kieu);
        Assert.Equal(new[] { "KM" }, thuTu);

        // Tick KM + Combo -> KM rồi Combo
        thuTu.Clear();
        var kqKmCombo = await host.ChayDaChonAsync(acc.Id, true, true, false);
        Assert.Equal(KieuKetCucMarketing.HoanTat, kqKmCombo.Kieu);
        Assert.Equal(new[] { "KM", "Combo" }, thuTu);

        // Tick cả 3 -> Flash -> KM -> Combo
        thuTu.Clear();
        var kqAll = await host.ChayDaChonAsync(acc.Id, true, true, true);
        Assert.Equal(KieuKetCucMarketing.HoanTat, kqAll.Kieu);
        Assert.Equal(new[] { "Flash", "KM", "Combo" }, thuTu);

        // Thông số lỗi -> trả Loi trước khi mở Brave (không chạy mục nào)
        thuTu.Clear();
        svc.KmConfig.Save(svc.KmConfig.Get(acc.Id) with { PhanTram = 0 });
        var kqLoi = await host.ChayDaChonAsync(acc.Id, true, true, true);
        Assert.Equal(KieuKetCucMarketing.Loi, kqLoi.Kieu);
        Assert.Empty(thuTu);
    }

    [Fact]
    public async Task ChayDaChon_BamDungGiuaMucDau_KhongChayMucKe_VaChanNhipLich()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("stop@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc.Id) with { TuDong = true, FlashBat = true });
        using var host = new MarketingHost(svc, batLichTuDong: false);
        var thuTu = new List<string>();
        var nhipDaChay = false;

        host.ChayVongTuDongChoTest = (_, _) =>
        {
            nhipDaChay = true;
            return Task.CompletedTask;
        };

        host.ThanChayFlash = async (_, _, _, _, _, ct) =>
        {
            thuTu.Add("Flash");
            // Giữa chuỗi tay -> nhịp lịch tự động phải bỏ qua
            await host.ChayNhipLichKmAsync(new DateTime(2026, 12, 15, 11, 0, 0));
            host.Dung();
            ct.ThrowIfCancellationRequested();
            return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
        };
        host.ThanChayKm = (_, _, _, _, _, _) =>
        {
            thuTu.Add("KM");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kq = await host.ChayDaChonAsync(acc.Id, true, false, true);
        Assert.Equal(KieuKetCucMarketing.BiHuy, kq.Kieu);
        Assert.Equal(new[] { "Flash" }, thuTu);
        Assert.False(nhipDaChay);
        Assert.False(host.DangBanChay);
    }

    [Fact]
    public async Task MoFormKm_DongBoNguocMarketingSelection()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("sync@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);

        // Bật KM + Flash trong KmDialog -> SaveSelection bật LichTuDong = true
        host.MoHopThoaiKm = vm =>
        {
            vm.TuDong = true;
            vm.ComboBat = false;
            vm.FlashBat = true;
            return false;
        };
        await host.MoFormKmAsync(acc.Id);
        var sel1 = svc.GetSelection(acc.Id);
        Assert.True(sel1.LichTuDong);
        Assert.True(sel1.ChonKm);
        Assert.False(sel1.ChonCombo);
        Assert.True(sel1.ChonFlash);

        // Tắt cả 3 trong KmDialog -> LichTuDong = false, giữ nguyên các dấu tick đã chọn
        host.MoHopThoaiKm = vm =>
        {
            vm.TuDong = false;
            vm.ComboBat = false;
            vm.FlashBat = false;
            return false;
        };
        await host.MoFormKmAsync(acc.Id);
        var sel2 = svc.GetSelection(acc.Id);
        Assert.False(sel2.LichTuDong);
        Assert.True(sel2.ChonKm);
        Assert.False(sel2.ChonCombo);
        Assert.True(sel2.ChonFlash);
    }

    [Fact]
    public async Task ChayDaChon_MucDauDinhCaptchaHoacLoi_DungChuoiNgay()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("cap@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        var thuTu = new List<string>();

        host.ThanChayFlash = (_, _, _, _, _, _) =>
        {
            thuTu.Add("Flash");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), Captcha: true, Loi: null));
        };
        host.ThanChayKm = (_, _, _, _, _, _) =>
        {
            thuTu.Add("KM");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };
        host.ThanChayCombo = (_, _, _, _, _, _) =>
        {
            thuTu.Add("Combo");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kqCap = await host.ChayDaChonAsync(acc.Id, true, true, true);
        Assert.True(kqCap.DungChuoi);
        Assert.Equal(KieuKetCucMarketing.Loi, kqCap.Kieu);
        Assert.Equal(new[] { "Flash" }, thuTu);

        // Lỗi trong KetQuaKm.Loi cũng phải dừng chuỗi
        thuTu.Clear();
        host.ThanChayFlash = (_, _, _, _, _, _) =>
        {
            thuTu.Add("Flash");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), Captcha: false, Loi: "mất kết nối"));
        };
        var kqLoi = await host.ChayDaChonAsync(acc.Id, true, true, true);
        Assert.True(kqLoi.DungChuoi);
        Assert.Equal(KieuKetCucMarketing.Loi, kqLoi.Kieu);
        Assert.Equal(new[] { "Flash" }, thuTu);

        // MocBatDauDaTroiQua cũng phải dừng chuỗi
        thuTu.Clear();
        host.ThanChayFlash = (_, _, _, _, _, _) =>
        {
            thuTu.Add("Flash");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null)
            {
                MocBatDauDaTroiQua = new DateTime(2026, 12, 15, 9, 0, 0),
            });
        };
        var kqMoc = await host.ChayDaChonAsync(acc.Id, true, true, true);
        Assert.True(kqMoc.DungChuoi);
        Assert.Equal(KieuKetCucMarketing.Loi, kqMoc.Kieu);
        Assert.Equal(new[] { "Flash" }, thuTu);
    }

    [Fact]
    public async Task ChayDaChon_PhatTaiKhoanXongSauKhiKetThucCaChuoi()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("emit@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        var events = new List<(long Id, bool DangBan, long? DangChayId)>();
        host.TaiKhoanXong += id => events.Add((id, host.DangBanChay, host.TaiKhoanDangChay));

        var thuTu = new List<string>();
        host.ThanChayKm = (_, _, _, _, _, _) =>
        {
            thuTu.Add("KM");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };
        host.ThanChayCombo = (_, _, _, _, _, _) =>
        {
            thuTu.Add("Combo");
            Assert.Empty(events); // giữa chuỗi KHÔNG được phát TaiKhoanXong sớm
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kq = await host.ChayDaChonAsync(acc.Id, true, true, false);
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.Equal(new[] { "KM", "Combo" }, thuTu);
        var ev = Assert.Single(events);
        Assert.Equal(acc.Id, ev.Id);
        Assert.False(ev.DangBan);
        Assert.Null(ev.DangChayId);
    }

    [Fact]
    public async Task ChayDaChon_ChongChenNgangTuMoFormKmVaLich()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("race@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc.Id) with { TuDong = true, FlashBat = true });
        using var host = new MarketingHost(svc, batLichTuDong: false);
        var lichChay = false;
        host.ChayVongTuDongChoTest = (_, _) =>
        {
            lichChay = true;
            return Task.CompletedTask;
        };

        host.ThanChayKm = async (_, _, _, _, _, _) =>
        {
            // Giữa chuỗi: cả nhịp lịch lẫn MoTrenHoSoMarketingAsync (không thuộc chuỗi) đều phải bị chặn
            await host.ChayNhipLichKmAsync(new DateTime(2026, 12, 15, 11, 0, 0));
            var chen = await host.MoTrenHoSoMarketingAsync(
                acc.Id, "Chen ngang", "test", "test",
                (_, _, _) => Task.FromResult(KetLuanMarketing.Chung("không được chạy")),
                tuChuoiTay: false);
            Assert.Equal(KieuKetCucMarketing.DangBan, chen.Kieu);
            return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
        };
        host.ThanChayCombo = (_, _, _, _, _, _) =>
            Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));

        var kq = await host.ChayDaChonAsync(acc.Id, true, true, false);
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.False(lichChay);
    }
}
