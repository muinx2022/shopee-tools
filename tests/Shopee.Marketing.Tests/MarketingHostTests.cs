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

    [Fact]
    public async Task ChayNhieuTaiKhoan_ChayLanLuotDungCauHinhTungAcc_VaPhatTaiKhoanXong()
    {
        using var svc = new FakeMarketingServices();
        var acc1 = svc.ThemTaiKhoan("acc1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("acc2@shop.vn");
        var acc3 = svc.ThemTaiKhoan("acc3@shop.vn");

        svc.SaveSelection(new MarketingChonChay(acc1.Id, ChonKm: true, ChonCombo: false, ChonFlash: true, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, ChonKm: false, ChonCombo: true, ChonFlash: false, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(acc3.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));

        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc1.Id) with { PhanTram = 15, FlashPhanTramGiam = 12, FlashSoLuongThamGia = 7 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc2.Id) with { ComboLoai = 2, ComboMuaSl = 2, ComboGiam = 30, ComboGioiHan = 50 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc3.Id) with { PhanTram = 25 });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var buoc = new List<string>();
        var taiKhoanDaXong = new List<(long Id, bool DangBan, long? DangChayId)>();
        host.TaiKhoanXong += id => taiKhoanDaXong.Add((id, host.DangBanChay, host.TaiKhoanDangChay));

        host.ThanChayFlash = (_, login, ts, _, _, _) =>
        {
            buoc.Add($"{login.User}:Flash:{ts.PhanTramGiam}:{ts.SoLuongThamGia}");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };
        host.ThanChayKm = (_, login, ts, _, _, _) =>
        {
            buoc.Add($"{login.User}:KM:{ts.PhanTram}");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };
        host.ThanChayCombo = (_, login, ts, _, _, _) =>
        {
            buoc.Add($"{login.User}:Combo:{ts.Loai}:{ts.MuaSl}:{ts.Giam}:{ts.GioiHan}");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kq = await host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id, acc3.Id, acc1.Id });
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.Equal(new[]
        {
            "acc1@shop.vn:Flash:12:7",
            "acc1@shop.vn:KM:15",
            "acc2@shop.vn:Combo:2:2:30:50",
            "acc3@shop.vn:KM:25",
        }, buoc);
        Assert.Equal(new[] { acc1.Id, acc2.Id, acc3.Id }, taiKhoanDaXong.Select(e => e.Id).ToArray());
        Assert.All(taiKhoanDaXong, e => Assert.Null(e.DangChayId));
        Assert.False(taiKhoanDaXong[^1].DangBan);
        Assert.False(host.DangBanChay);
        Assert.Null(host.TaiKhoanDangChay);
    }

    [Fact]
    public async Task ChayNhieuTaiKhoan_AccBiBoQua_KhongBaoGioGanTaiKhoanDangChay()
    {
        using var svc = new FakeMarketingServices();
        var accChuaTick = svc.ThemTaiKhoan("skip-empty@shop.vn");
        var accBanPm = svc.ThemTaiKhoan("skip-pm@shop.vn");
        var accLoiCfg = svc.ThemTaiKhoan("skip-cfg@shop.vn");
        var accOk = svc.ThemTaiKhoan("run-ok@shop.vn");

        svc.SaveSelection(new MarketingChonChay(accChuaTick.Id, false, false, false, false));
        svc.SaveSelection(new MarketingChonChay(accBanPm.Id, true, false, false, false));
        svc.SaveSelection(new MarketingChonChay(accLoiCfg.Id, true, false, false, false));
        svc.SaveSelection(new MarketingChonChay(accOk.Id, true, false, false, false));

        svc.TaiKhoanBanProductMan.Add(accBanPm.Id);
        svc.KmConfig.Save(KmConfigRepository.MacDinh(accLoiCfg.Id) with { PhanTram = 0 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(accOk.Id) with { PhanTram = 15 });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var daThayDangChay = new List<long>();
        host.CuaSoDoi += () =>
        {
            if (host.TaiKhoanDangChay is long id)
            {
                daThayDangChay.Add(id);
            }
        };
        host.ThanChayKm = (_, _, _, _, _, _) =>
            Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));

        var kq = await host.ChayNhieuTaiKhoanAsync(new[]
        {
            accChuaTick.Id, accBanPm.Id, accLoiCfg.Id, accOk.Id
        });

        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.DoesNotContain(accChuaTick.Id, daThayDangChay);
        Assert.DoesNotContain(accBanPm.Id, daThayDangChay);
        Assert.DoesNotContain(accLoiCfg.Id, daThayDangChay);
        Assert.Contains(accOk.Id, daThayDangChay);
    }

    [Fact]
    public async Task ChayNhieuTaiKhoan_OperationCanceledNoiBo_CoiLaLoiVaChayTiepAccKe()
    {
        using var svc = new FakeMarketingServices();
        var acc1 = svc.ThemTaiKhoan("timeout@shop.vn");
        var acc2 = svc.ThemTaiKhoan("next-ok@shop.vn");
        svc.SaveSelection(new MarketingChonChay(acc1.Id, true, false, false, false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, true, false, false, false));

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var daChay = new List<string>();
        host.ThanChayKm = (_, login, _, _, _, _) =>
        {
            daChay.Add(login.User);
            if (string.Equals(login.User, acc1.Email, StringComparison.OrdinalIgnoreCase))
            {
                throw new OperationCanceledException("timeout nội bộ");
            }
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kq = await host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id });
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.Contains("hoàn tất 1", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lỗi 1", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new[] { "timeout@shop.vn", "next-ok@shop.vn" }, daChay);
        Assert.False(host.DangBanChay);
        Assert.Null(host.TaiKhoanDangChay);
    }

    [Fact]
    public async Task ChayDaChonVaChayNhieu_KhiLichTuDongDangChay_BiTuChoiDangBan()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("sched@shop.vn");
        svc.SaveSelection(new MarketingChonChay(acc.Id, true, false, false, true));
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc.Id) with { TuDong = true });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var lichDaVao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var choLichXong = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        host.ChayVongTuDongChoTest = async (_, _) =>
        {
            lichDaVao.TrySetResult(true);
            await choLichXong.Task;
        };

        var bayGio = new DateTime(2026, 12, 15, 11, 0, 0);
        host.GioHienTai = () => bayGio;

        var taskLich = host.ChayNhipLichKmAsync(bayGio);
        await lichDaVao.Task;

        try
        {
            var kqDon = await host.ChayDaChonAsync(acc.Id, true, false, false);
            Assert.Equal(KieuKetCucMarketing.DangBan, kqDon.Kieu);
            Assert.Contains("lịch tự động", kqDon.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);

            var kqNhieu = await host.ChayNhieuTaiKhoanAsync(new[] { acc.Id });
            Assert.Equal(KieuKetCucMarketing.DangBan, kqNhieu.Kieu);
            Assert.Contains("lịch tự động", kqNhieu.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            choLichXong.TrySetResult(true);
            await taskLich;
        }
    }

    [Fact]
    public async Task ChayNhieuTaiKhoan_BoQuaAccLoiHoacBan_VanChayTiepAccKe()
    {
        using var svc = new FakeMarketingServices();
        var accChuaTick = svc.ThemTaiKhoan("empty@shop.vn");
        var accBanPm = svc.ThemTaiKhoan("busy-pm@shop.vn");
        var accLoiCfg = svc.ThemTaiKhoan("badcfg@shop.vn");
        var accCaptcha = svc.ThemTaiKhoan("captcha@shop.vn");
        var accOk = svc.ThemTaiKhoan("ok@shop.vn");

        svc.SaveSelection(new MarketingChonChay(accChuaTick.Id, false, false, false, false));
        svc.SaveSelection(new MarketingChonChay(accBanPm.Id, true, false, false, false));
        svc.SaveSelection(new MarketingChonChay(accLoiCfg.Id, true, false, false, false));
        svc.SaveSelection(new MarketingChonChay(accCaptcha.Id, true, true, false, false));
        svc.SaveSelection(new MarketingChonChay(accOk.Id, true, false, false, false));

        svc.TaiKhoanBanProductMan.Add(accBanPm.Id);
        svc.KmConfig.Save(KmConfigRepository.MacDinh(accLoiCfg.Id) with { PhanTram = 0 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(accCaptcha.Id) with { PhanTram = 10 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(accOk.Id) with { PhanTram = 20 });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var buoc = new List<string>();
        var taiKhoanDaXong = new List<long>();
        host.TaiKhoanXong += id => taiKhoanDaXong.Add(id);

        host.ThanChayKm = (_, login, ts, _, _, _) =>
        {
            buoc.Add($"{login.User}:KM:{ts.PhanTram}");
            var captcha = string.Equals(login.User, accCaptcha.Email, StringComparison.OrdinalIgnoreCase);
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), Captcha: captcha, Loi: null));
        };
        host.ThanChayCombo = (_, login, _, _, _, _) =>
        {
            buoc.Add($"{login.User}:Combo");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kq = await host.ChayNhieuTaiKhoanAsync(new[]
        {
            accChuaTick.Id, accBanPm.Id, accLoiCfg.Id, accCaptcha.Id, accOk.Id
        });

        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.Contains("hoàn tất 1", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bỏ qua 2", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lỗi 2", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
        // Acc captcha dừng ngay sau KM (không chạy Combo), nhưng accOk vẫn chạy hoàn tất.
        Assert.Equal(new[] { "captcha@shop.vn:KM:10", "ok@shop.vn:KM:20" }, buoc);
        Assert.Equal(new[] { accCaptcha.Id, accOk.Id }, taiKhoanDaXong);
    }

    [Fact]
    public async Task ChayNhieuTaiKhoan_BamDungGiuaChung_DungToanBoHangDoi_VaChanLich()
    {
        using var svc = new FakeMarketingServices();
        var acc1 = svc.ThemTaiKhoan("first@shop.vn");
        var acc2 = svc.ThemTaiKhoan("second@shop.vn");
        svc.SaveSelection(new MarketingChonChay(acc1.Id, true, false, false, false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, true, false, false, false));
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc1.Id) with { TuDong = true });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var daMo = new List<string>();
        var lichChay = false;
        host.ChayVongTuDongChoTest = (_, _) =>
        {
            lichChay = true;
            return Task.CompletedTask;
        };
        host.ThanChayKm = async (_, login, _, _, _, ct) =>
        {
            daMo.Add(login.User);
            await host.ChayNhipLichKmAsync(new DateTime(2026, 12, 15, 11, 0, 0));
            host.Dung();
            ct.ThrowIfCancellationRequested();
            return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
        };

        var kq = await host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id });
        Assert.Equal(KieuKetCucMarketing.BiHuy, kq.Kieu);
        Assert.True(kq.DungChuoi);
        Assert.Equal(new[] { "first@shop.vn" }, daMo);
        Assert.False(lichChay);
        Assert.False(host.DangBanChay);
        Assert.Null(host.TaiKhoanDangChay);
    }

    [Fact]
    public async Task ChayNhieuTaiKhoan_TatCaChuaTickMuc_TraLoiNgay()
    {
        using var svc = new FakeMarketingServices();
        var acc1 = svc.ThemTaiKhoan("n1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("n2@shop.vn");
        svc.SaveSelection(new MarketingChonChay(acc1.Id, false, false, false, false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, false, false, false, false));

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var daMoPhien = false;
        host.PhienCauNoiDuocDungChoTest = _ => daMoPhien = true;
        host.ThanChayKm = (_, _, _, _, _, _) => throw new InvalidOperationException("Không được chạy KM");
        host.ThanChayCombo = (_, _, _, _, _, _) => throw new InvalidOperationException("Không được chạy Combo");
        host.ThanChayFlash = (_, _, _, _, _, _) => throw new InvalidOperationException("Không được chạy Flash");

        var kq = await host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id });
        Assert.Equal(KieuKetCucMarketing.Loi, kq.Kieu);
        Assert.False(daMoPhien);
        Assert.False(host.DangBanChay);
    }

    [Fact]
    public void FlashSkuProgressStore_Persist_Union_Reset_CaseInsensitive_Delete_VaFileHong()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mkt-sku-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var logs = new List<string>();
            var s1 = new FlashSkuProgressStore(() => dir, logs.Add);
            s1.CapNhatSauShop(10, "ShopA", new[] { "101", " ", "102" }, daResetChuKy: false);
            s1.CapNhatSauShop(10, "shopa", new[] { "102", "103" }, daResetChuKy: false);
            s1.CapNhatSauShop(20, "ShopB", new[] { "201" }, daResetChuKy: false);

            var s2 = new FlashSkuProgressStore(() => dir, logs.Add);
            Assert.True(s2.LayTapDaChay(10, "SHOPA").SetEquals(new[] { "101", "102", "103" }));
            Assert.True(s2.LayTapDaChay(20, "shopb").SetEquals(new[] { "201" }));

            // Reset chu kỳ thay thế tập cũ
            s2.CapNhatSauShop(10, "shopA", new[] { "901" }, daResetChuKy: true);
            var s3 = new FlashSkuProgressStore(() => dir, logs.Add);
            Assert.True(s3.LayTapDaChay(10, "shopa").SetEquals(new[] { "901" }));

            // Reset chu kỳ với tập rỗng thì xóa key
            s3.CapNhatSauShop(10, "SHOPA", Array.Empty<string>(), daResetChuKy: true);
            var s4 = new FlashSkuProgressStore(() => dir, logs.Add);
            Assert.Empty(s4.LayTapDaChay(10, "shopa"));
            Assert.True(s4.LayTapDaChay(20, "ShopB").SetEquals(new[] { "201" }));

            // Xóa theo tài khoản chỉ xóa đúng tài khoản đó
            s4.CapNhatSauShop(10, "ShopA", new[] { "301" }, daResetChuKy: false);
            s4.XoaTaiKhoan(10);
            var s5 = new FlashSkuProgressStore(() => dir, logs.Add);
            Assert.Empty(s5.LayTapDaChay(10, "ShopA"));
            Assert.True(s5.LayTapDaChay(20, "ShopB").SetEquals(new[] { "201" }));

            // File JSON hỏng -> log cảnh báo và coi như rỗng
            File.WriteAllText(Path.Combine(dir, "flash-sku-progress.json"), "{not-valid-json");
            var sCorrupt = new FlashSkuProgressStore(() => dir, logs.Add);
            Assert.Empty(sCorrupt.LayTapDaChay(20, "ShopB"));
            Assert.Contains(logs, l => l.Contains("flash-sku-progress.json", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void XoaTienDoTaiKhoan_XoaCaFlashSkuProgress()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("del-sku@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        host.SkuProgressStore.CapNhatSauShop(acc.Id, "shop1", new[] { "11", "22" }, daResetChuKy: false);
        Assert.Equal(2, host.SkuProgressStore.LayTapDaChay(acc.Id, "shop1").Count);

        host.XoaTienDoTaiKhoan(acc.Id);
        Assert.Empty(host.SkuProgressStore.LayTapDaChay(acc.Id, "shop1"));
    }

    [Fact]
    public async Task ChayDaChon_Va_NhipLichFlash_TruyenDungFlashCheDo()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("sku-mode@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc.Id) with
        {
            FlashBat = true,
            FlashPhanTramGiam = 8,
            FlashSoLuongThamGia = 12,
            FlashCheDo = KmConfig.FlashCheDoSku,
        });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var cheDoNhan = new List<int>();
        host.ThanChayFlash = (_, _, ts, _, _, _) =>
        {
            cheDoNhan.Add(ts.CheDo);
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kq = await host.ChayDaChonAsync(acc.Id, chonKm: false, chonCombo: false, chonFlash: true);
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.Equal(new[] { KmConfig.FlashCheDoSku }, cheDoNhan);

        // Nhịp lịch tự động cũng dựng ThamSoFlashSale mang đúng chế độ Theo SKU
        var lichGoi = false;
        host.ChayVongTuDongChoTest = (_, loai) =>
        {
            Assert.Equal(LoaiChuongTrinh.FlashSale, loai);
            lichGoi = true;
            return Task.CompletedTask;
        };
        var bayGio = new DateTime(2026, 12, 15, 11, 0, 0);
        host.GioHienTai = () => bayGio;
        Assert.True(await host.NhipLichFlashAsync(bayGio));
        Assert.True(lichGoi);
        Assert.Contains(host.LogStore.Snapshot(acc.Email), l => l.Contains("theo SKU", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ChayNhieuTaiKhoan_SongSong2Luong_ChayDongThoiTren2CongRieng_XongSubNaoLaySubKe()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("s1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("s2@shop.vn");
        var acc3 = svc.ThemTaiKhoan("s3@shop.vn");
        var acc4 = svc.ThemTaiKhoan("s4@shop.vn");
        foreach (var a in new[] { acc1, acc2, acc3, acc4 })
        {
            svc.SaveSelection(new MarketingChonChay(a.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        }

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };

        var gate = new Dictionary<string, TaskCompletionSource<bool>>(StringComparer.OrdinalIgnoreCase)
        {
            [acc1.Email] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            [acc2.Email] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            [acc3.Email] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            [acc4.Email] = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var daVao = new Dictionary<string, TaskCompletionSource<bool>>(StringComparer.OrdinalIgnoreCase)
        {
            [acc1.Email] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            [acc2.Email] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            [acc3.Email] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            [acc4.Email] = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };

        var stateLock = new object();
        var dangChay = 0;
        var maxDangChay = 0;
        var congTheoAcc = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var taiKhoanXong = new List<long>();
        host.TaiKhoanXong += id =>
        {
            lock (stateLock) { taiKhoanXong.Add(id); }
        };

        host.ThanChayKm = async (phien, login, _, _, _, ct) =>
        {
            lock (stateLock)
            {
                dangChay++;
                if (dangChay > maxDangChay) { maxDangChay = dangChay; }
                congTheoAcc[login.User] = phien.Lan.Cong;
            }
            daVao[login.User].TrySetResult(true);
            try
            {
                await gate[login.User].Task.WaitAsync(ct);
                return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
            }
            finally
            {
                lock (stateLock) { dangChay--; }
            }
        };

        var taskRun = host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id, acc3.Id, acc4.Id });

        // Hai sub đầu phải vào chạy đồng thời
        await Task.WhenAll(daVao[acc1.Email].Task, daVao[acc2.Email].Task).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, host.SoLuongDangChay);
        Assert.True(host.ThuocTaiKhoan(acc1.Id));
        Assert.True(host.ThuocTaiKhoan(acc2.Id));
        Assert.Contains(acc1.Id, host.CacTaiKhoanDangChay);
        Assert.Contains(acc2.Id, host.CacTaiKhoanDangChay);

        int c1, c2;
        lock (stateLock)
        {
            c1 = congTheoAcc[acc1.Email];
            c2 = congTheoAcc[acc2.Email];
        }
        Assert.True(new[] { c1, c2 }.OrderBy(x => x).SequenceEqual(new[] { 47841, 47842 }));

        // Cho sub1 xong trong khi sub2 vẫn chạy -> slot của sub1 phải lấy sub3 ngay
        gate[acc1.Email].TrySetResult(true);
        await daVao[acc3.Email].Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(daVao[acc4.Email].Task.IsCompleted);
        Assert.True(host.ThuocTaiKhoan(acc2.Id));
        Assert.True(host.ThuocTaiKhoan(acc3.Id));
        int c3;
        lock (stateLock) { c3 = congTheoAcc[acc3.Email]; }
        Assert.Equal(c1, c3);

        // Cho sub3 xong -> lấy sub4; sau đó cho sub2 & sub4 xong
        gate[acc3.Email].TrySetResult(true);
        await daVao[acc4.Email].Task.WaitAsync(TimeSpan.FromSeconds(5));
        gate[acc2.Email].TrySetResult(true);
        gate[acc4.Email].TrySetResult(true);

        var kq = await taskRun.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.Equal(2, maxDangChay);
        Assert.False(host.DangBanChay);
        Assert.Empty(host.CacTaiKhoanDangChay);
        Assert.Equal(4, taiKhoanXong.Count);
        Assert.True(new HashSet<long>(taiKhoanXong).SetEquals(new[] { acc1.Id, acc2.Id, acc3.Id, acc4.Id }));
    }

    [Fact]
    public async Task ChayNhieuTaiKhoan_SongSong_BamDung_HuyCaHaiLuong()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("stop1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("stop2@shop.vn");
        var acc3 = svc.ThemTaiKhoan("stop3@shop.vn");
        foreach (var a in new[] { acc1, acc2, acc3 })
        {
            svc.SaveSelection(new MarketingChonChay(a.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        }

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        var daVao1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var daVao2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var biHuyLock = new object();
        var biHuy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var acc3DaChay = false;

        host.ThanChayKm = async (_, login, _, _, _, ct) =>
        {
            if (login.User == acc1.Email) { daVao1.TrySetResult(true); }
            else if (login.User == acc2.Email) { daVao2.TrySetResult(true); }
            else { acc3DaChay = true; }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            try
            {
                await tcs.Task;
                return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
            }
            catch (OperationCanceledException)
            {
                lock (biHuyLock) { biHuy.Add(login.User); }
                throw;
            }
        };

        var taskRun = host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id, acc3.Id });
        await Task.WhenAll(daVao1.Task, daVao2.Task).WaitAsync(TimeSpan.FromSeconds(5));

        host.Dung();
        var kq = await taskRun.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(KieuKetCucMarketing.BiHuy, kq.Kieu);
        Assert.True(kq.DungChuoi);
        Assert.False(acc3DaChay);
        Assert.False(host.DangBanChay);
        lock (biHuyLock)
        {
            Assert.Contains(acc1.Email, biHuy);
            Assert.Contains(acc2.Email, biHuy);
        }
    }

    [Fact]
    public async Task ChayNhieuTaiKhoan_SongSong_DongCuaTaiKhoan_ChiDungDungSubDo()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("close1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("keep2@shop.vn");
        var acc3 = svc.ThemTaiKhoan("next3@shop.vn");
        foreach (var a in new[] { acc1, acc2, acc3 })
        {
            svc.SaveSelection(new MarketingChonChay(a.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        }

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        var daVao1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var daVao2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var daVao3 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var acc2BiHuy = false;

        host.ThanChayKm = async (_, login, _, _, _, ct) =>
        {
            if (login.User == acc1.Email)
            {
                daVao1.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct);
            }
            if (login.User == acc2.Email)
            {
                daVao2.TrySetResult(true);
                try { await gate2.Task.WaitAsync(ct); }
                catch (OperationCanceledException)
                {
                    acc2BiHuy = true;
                    throw;
                }
                return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
            }
            daVao3.TrySetResult(true);
            return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
        };

        var taskRun = host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id, acc3.Id });
        await Task.WhenAll(daVao1.Task, daVao2.Task).WaitAsync(TimeSpan.FromSeconds(5));

        // Đóng riêng acc1 -> acc2 vẫn chạy, worker của acc1 tiếp tục nhận acc3
        host.DongCuaTaiKhoan(acc1.Id);
        await daVao3.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(acc2BiHuy);
        Assert.True(host.DangChayTaiKhoan(acc2.Id));

        gate2.TrySetResult(true);
        var kq = await taskRun.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.False(acc2BiHuy);
        Assert.Contains("hoàn tất 2", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lỗi 1", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LichTuDong_SongSong2Luong_MoDongThoi2Sub_KhongChayTrungMotSub()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("l1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("l2@shop.vn");
        var acc3 = svc.ThemTaiKhoan("l3@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc1.Id) with { FlashBat = true, TuDong = true });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc2.Id) with { TuDong = true });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc3.Id) with { ComboBat = true });

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        var stateLock = new object();
        var daChay = new List<(long Id, LoaiChuongTrinh Loai)>();
        var dangChay = new HashSet<long>();
        var trungMotSub = false;
        var vao1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vao2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTha = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        host.ChayVongTuDongChoTest = async (id, loai) =>
        {
            lock (stateLock)
            {
                if (!dangChay.Add(id)) { trungMotSub = true; }
                daChay.Add((id, loai));
            }
            if (id == acc1.Id) { vao1.TrySetResult(true); }
            if (id == acc2.Id) { vao2.TrySetResult(true); }
            try
            {
                await choTha.Task;
            }
            finally
            {
                lock (stateLock) { dangChay.Remove(id); }
            }
        };

        var bayGio = new DateTime(2026, 12, 15, 11, 0, 0);
        host.GioHienTai = () => bayGio;

        await host.ChayNhipLichKmAsync(bayGio);
        await Task.WhenAll(vao1.Task, vao2.Task).WaitAsync(TimeSpan.FromSeconds(5));

        // Nhịp kế ngay lúc cả 2 luồng đang chạy -> không được mở thêm acc3 hay chạy trùng acc1/acc2
        await host.ChayNhipLichKmAsync(bayGio.AddMinutes(1));
        lock (stateLock)
        {
            Assert.Equal(2, daChay.Count);
            Assert.Contains((acc1.Id, LoaiChuongTrinh.FlashSale), daChay);
            Assert.Contains((acc2.Id, LoaiChuongTrinh.ChuongTrinhShop), daChay);
            Assert.False(trungMotSub);
        }

        choTha.TrySetResult(true);
        await host.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(host.DangBanChay);
    }

    [Fact]
    public async Task LichTuDong_SongSong2Luong_2SubDauChayLauChuaTron_NhipKePhaiChay2SubSau()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("st1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("st2@shop.vn");
        var acc3 = svc.ThemTaiKhoan("st3@shop.vn");
        var acc4 = svc.ThemTaiKhoan("st4@shop.vn");
        foreach (var a in new[] { acc1, acc2, acc3, acc4 })
        {
            svc.KmConfig.Save(KmConfigRepository.MacDinh(a.Id) with { FlashBat = true });
        }

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        var stateLock = new object();
        var daChayNhip = new List<long>();
        var vao1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vao2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var choThaLuot1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var laLuot1 = true;

        host.ChayVongTuDongChoTest = async (id, loai) =>
        {
            Assert.Equal(LoaiChuongTrinh.FlashSale, loai);
            lock (stateLock) { daChayNhip.Add(id); }
            if (laLuot1)
            {
                if (id == acc1.Id) { vao1.TrySetResult(true); }
                if (id == acc2.Id) { vao2.TrySetResult(true); }
                await choThaLuot1.Task;
            }
        };

        var t0 = new DateTime(2026, 12, 15, 10, 0, 0);
        var dongHo = t0;
        host.GioHienTai = () => dongHo;

        await host.ChayNhipLichKmAsync(dongHo);
        await Task.WhenAll(vao1.Task, vao2.Task).WaitAsync(TimeSpan.FromSeconds(5));
        lock (stateLock)
        {
            Assert.True(new HashSet<long>(daChayNhip).SetEquals(new[] { acc1.Id, acc2.Id }));
        }

        // Sau 45 phút cả 2 sub đầu xong nhưng chưa trọn (FlashLanChayCuoi vẫn null)
        dongHo = t0.AddMinutes(45);
        choThaLuot1.TrySetResult(true);
        await host.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(t0.AddMinutes(45), svc.KmConfig.Get(acc1.Id).FlashLanThuTuDong);
        Assert.Equal(t0.AddMinutes(45), svc.KmConfig.Get(acc2.Id).FlashLanThuTuDong);
        Assert.Null(svc.KmConfig.Get(acc1.Id).FlashLanChayCuoi);
        Assert.Null(svc.KmConfig.Get(acc2.Id).FlashLanChayCuoi);

        // Nhịp kế (t0 + 46p) phải chuyển sang acc3 & acc4
        laLuot1 = false;
        lock (stateLock) { daChayNhip.Clear(); }
        dongHo = t0.AddMinutes(46);
        await host.ChayNhipLichKmAsync(dongHo);
        await host.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(5));

        lock (stateLock)
        {
            Assert.Equal(2, daChayNhip.Count);
            Assert.True(new HashSet<long>(daChayNhip).SetEquals(new[] { acc3.Id, acc4.Id }));
        }
    }

    [Fact]
    public async Task LichTuDong_SongSong2Luong_HetGianCach30Phut_VanUuTienSubItLuotHon()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("fair1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("fair2@shop.vn");
        var acc3 = svc.ThemTaiKhoan("fair3@shop.vn");
        var acc4 = svc.ThemTaiKhoan("fair4@shop.vn");
        var t0 = new DateTime(2026, 12, 15, 10, 0, 0);

        // acc1 & acc2 đã chạy 1 lượt nhưng mốc thử cũ hơn; acc3 & acc4 chưa chạy lượt nào nhưng mốc thử mới hơn
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc1.Id) with { FlashBat = true, FlashLanThuTuDong = t0 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc2.Id) with { FlashBat = true, FlashLanThuTuDong = t0.AddMinutes(1) });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc3.Id) with { FlashBat = true, FlashLanThuTuDong = t0.AddMinutes(5) });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc4.Id) with { FlashBat = true, FlashLanThuTuDong = t0.AddMinutes(10) });

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        host.DatSoLuotDaMoChoTest(acc1.Id, LoaiChuongTrinh.FlashSale, t0, 1);
        host.DatSoLuotDaMoChoTest(acc2.Id, LoaiChuongTrinh.FlashSale, t0, 1);

        var stateLock = new object();
        var daChay = new List<long>();
        host.ChayVongTuDongChoTest = (id, loai) =>
        {
            Assert.Equal(LoaiChuongTrinh.FlashSale, loai);
            lock (stateLock) { daChay.Add(id); }
            return Task.CompletedTask;
        };

        // Tại t0 + 90p tất cả đều đã hết giãn cách 30 phút -> vẫn phải ưu tiên acc3 & acc4 (0 lượt) trước acc1 & acc2 (1 lượt)
        var bayGio = t0.AddMinutes(90);
        host.GioHienTai = () => bayGio;
        await host.ChayNhipLichKmAsync(bayGio);
        await host.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(5));

        lock (stateLock)
        {
            Assert.Equal(2, daChay.Count);
            Assert.True(new HashSet<long>(daChay).SetEquals(new[] { acc3.Id, acc4.Id }));
            Assert.DoesNotContain(acc1.Id, daChay);
            Assert.DoesNotContain(acc2.Id, daChay);
        }
    }

    [Fact]
    public async Task LichTuDong_TuanTu_Sub1ChayLauChuaTron_NhipKeChuyenSangSub2()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 1 };
        var acc1 = svc.ThemTaiKhoan("seq1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("seq2@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc1.Id) with { FlashBat = true });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc2.Id) with { FlashBat = true });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var t0 = new DateTime(2026, 12, 15, 10, 0, 0);
        var dongHo = t0;
        host.GioHienTai = () => dongHo;

        var daChay = new List<(long Id, LoaiChuongTrinh Loai)>();
        host.ChayVongTuDongChoTest = (id, loai) =>
        {
            daChay.Add((id, loai));
            if (id == acc1.Id)
            {
                // Mô phỏng sub1 chạy 45 phút rồi kết thúc chưa trọn
                dongHo = t0.AddMinutes(45);
            }
            return Task.CompletedTask;
        };

        await host.ChayNhipLichKmAsync(dongHo);
        Assert.Equal(new[] { (acc1.Id, LoaiChuongTrinh.FlashSale) }, daChay);
        Assert.Equal(t0.AddMinutes(45), svc.KmConfig.Get(acc1.Id).FlashLanThuTuDong);
        Assert.Null(svc.KmConfig.Get(acc1.Id).FlashLanChayCuoi);

        dongHo = t0.AddMinutes(46);
        await host.ChayNhipLichKmAsync(dongHo);
        Assert.Equal(new[] { (acc1.Id, LoaiChuongTrinh.FlashSale), (acc2.Id, LoaiChuongTrinh.FlashSale) }, daChay);
    }

    [Fact]
    public async Task LichTuDong_KhoiDongLaiApp_UuTienSubCoMocThuCuHon()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("rs1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("rs2@shop.vn");
        var acc3 = svc.ThemTaiKhoan("rs3@shop.vn");
        var acc4 = svc.ThemTaiKhoan("rs4@shop.vn");
        var t0 = new DateTime(2026, 12, 15, 12, 0, 0);

        // Mô phỏng dữ liệu còn lưu sau khi khởi động lại app: mọi bộ đếm lượt trong ngày = 0
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc1.Id) with { FlashBat = true, FlashLanThuTuDong = t0.AddMinutes(-40) });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc2.Id) with { FlashBat = true, FlashLanThuTuDong = t0.AddMinutes(-35) });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc3.Id) with { FlashBat = true, FlashLanThuTuDong = t0.AddMinutes(-120) });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc4.Id) with { FlashBat = true, FlashLanThuTuDong = null });

        using var hostMoi = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        Assert.Equal(0, hostMoi.SoLuotDaMoTrongNgay(acc1.Id, LoaiChuongTrinh.FlashSale));
        Assert.Equal(0, hostMoi.SoLuotDaMoTrongNgay(acc2.Id, LoaiChuongTrinh.FlashSale));
        Assert.Equal(0, hostMoi.SoLuotDaMoTrongNgay(acc3.Id, LoaiChuongTrinh.FlashSale));
        Assert.Equal(0, hostMoi.SoLuotDaMoTrongNgay(acc4.Id, LoaiChuongTrinh.FlashSale));

        var stateLock = new object();
        var daChay = new List<long>();
        hostMoi.ChayVongTuDongChoTest = (id, loai) =>
        {
            Assert.Equal(LoaiChuongTrinh.FlashSale, loai);
            lock (stateLock) { daChay.Add(id); }
            return Task.CompletedTask;
        };

        hostMoi.GioHienTai = () => t0;
        await hostMoi.ChayNhipLichKmAsync(t0);
        await hostMoi.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(5));

        lock (stateLock)
        {
            Assert.Equal(2, daChay.Count);
            Assert.True(new HashSet<long>(daChay).SetEquals(new[] { acc3.Id, acc4.Id }));
            Assert.DoesNotContain(acc1.Id, daChay);
            Assert.DoesNotContain(acc2.Id, daChay);
        }
    }

    [Fact]
    public void CapNhatMocThuTuDong_KhongKeoLuiMoc_VaKhongGhiDeCotCauHinhKhac()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("atomic@shop.vn");
        var accChuaCoDong = svc.ThemTaiKhoan("norow@shop.vn");

        // Chưa có dòng km_config -> trả false và KHÔNG tạo dòng mồ côi
        var t1 = new DateTime(2026, 12, 15, 10, 0, 0);
        Assert.False(svc.KmConfig.CapNhatMocThuTuDong(accChuaCoDong.Id, LoaiChuongTrinh.FlashSale, t1));
        Assert.False(svc.KmConfig.GetAll().ContainsKey(accChuaCoDong.Id));

        // Tạo dòng ban đầu với đầy đủ cấu hình & mốc chạy
        var mocChayCuoi = new DateTime(2026, 12, 14, 21, 0, 0);
        var mocSuaCfg = new DateTime(2026, 12, 14, 9, 0, 0);
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc.Id) with
        {
            FlashBat = true,
            FlashPhanTramGiam = 15,
            FlashSoLuongThamGia = 20,
            FlashCheDo = KmConfig.FlashCheDoSku,
            FlashLanChayCuoi = mocChayCuoi,
            FlashLanThuTuDong = t1,
            CfgUpdatedAt = mocSuaCfg,
            OwnerMachine = "may-1",
            PhanTram = 18,
            ComboGiam = 5000,
        });

        // Mốc cũ hơn hoặc bằng -> bị từ chối, không kéo lùi
        Assert.False(svc.KmConfig.CapNhatMocThuTuDong(acc.Id, LoaiChuongTrinh.FlashSale, t1.AddMinutes(-5)));
        Assert.False(svc.KmConfig.CapNhatMocThuTuDong(acc.Id, LoaiChuongTrinh.FlashSale, t1));
        Assert.Equal(t1, svc.KmConfig.Get(acc.Id).FlashLanThuTuDong);

        // Mốc mới hơn -> cập nhật duy nhất cột FlashLanThuTuDong, bảo toàn mọi cột khác
        var t2 = t1.AddMinutes(45);
        Assert.True(svc.KmConfig.CapNhatMocThuTuDong(acc.Id, LoaiChuongTrinh.FlashSale, t2));
        var sau = svc.KmConfig.Get(acc.Id);
        Assert.Equal(t2, sau.FlashLanThuTuDong);
        Assert.Null(sau.LanThuTuDong);
        Assert.Null(sau.ComboLanThuTuDong);
        Assert.Equal(mocChayCuoi, sau.FlashLanChayCuoi);
        Assert.Equal(mocSuaCfg, sau.CfgUpdatedAt);
        Assert.Equal("may-1", sau.OwnerMachine);
        Assert.Equal(15, sau.FlashPhanTramGiam);
        Assert.Equal(20, sau.FlashSoLuongThamGia);
        Assert.Equal(KmConfig.FlashCheDoSku, sau.FlashCheDo);
        Assert.Equal(18, sau.PhanTram);
        Assert.Equal(5000, sau.ComboGiam);
    }

    [Fact]
    public async Task LichTuDong_SongSong_NgatBangDisposeGiuaLuotChayLau_VanCapNhatMocKetThuc()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc = svc.ThemTaiKhoan("disp@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc.Id) with { FlashBat = true });

        var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        var t0 = new DateTime(2026, 12, 15, 10, 0, 0);
        var dongHo = t0;
        host.GioHienTai = () => dongHo;

        var daVao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTha = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ChayVongTuDongChoTest = async (id, loai) =>
        {
            Assert.Equal(acc.Id, id);
            Assert.Equal(LoaiChuongTrinh.FlashSale, loai);
            daVao.TrySetResult(true);
            await choTha.Task;
        };

        await host.ChayNhipLichKmAsync(dongHo);
        await daVao.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Đồng hồ tiến 45 phút rồi ngắt bằng Dispose() -> sau khi tác vụ thoát, mốc kết thúc vẫn phải được ghi
        dongHo = t0.AddMinutes(45);
        host.Dispose();
        choTha.TrySetResult(true);
        await host.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(t0.AddMinutes(45), svc.KmConfig.Get(acc.Id).FlashLanThuTuDong);
        Assert.Null(svc.KmConfig.Get(acc.Id).FlashLanChayCuoi);
    }

    [Fact]
    public async Task AC1_LichTuDong_SongSong_GiuTrangThaiTrongLucGianCach_HuyRiengDuoc_VaChanLaiProductMan()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("ac1-a@shop.vn");
        var acc2 = svc.ThemTaiKhoan("ac1-b@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc1.Id) with { FlashBat = true });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc2.Id) with { FlashBat = true });

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.FromSeconds(5),
        };
        using var vm = new MarketingViewModel(svc, host);

        var t0 = new DateTime(2026, 12, 15, 11, 0, 0);
        host.GioHienTai = () => t0;
        var acc1Xong = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var acc1DaXong = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var acc2DaChay = false;
        host.CuaSoDoi += () =>
        {
            if (acc1Xong.Task.IsCompleted && !host.DangChayTaiKhoan(acc1.Id) && host.DangChayTaiKhoan(acc2.Id))
            {
                acc1DaXong.TrySetResult(true);
            }
        };

        host.ChayVongTuDongChoTest = (id, _) =>
        {
            if (id == acc1.Id) { acc1Xong.TrySetResult(true); }
            if (id == acc2.Id) { acc2DaChay = true; }
            return Task.CompletedTask;
        };

        await host.ChayNhipLichKmAsync(t0);
        await acc1DaXong.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Ngay khi luồng 1 xong sớm và luồng 2 đang chờ giãn cách 5s:
        Assert.True(host.DangBanChay);
        Assert.True(host.NganMarketingDangDung);
        Assert.True(host.DangChayTaiKhoan(acc2.Id));
        Assert.Contains(acc2.Id, host.CacTaiKhoanDangChay);
        Assert.True(vm.CanStop);

        // Hủy riêng acc2 khi đang chờ giãn cách -> thoát ngay, không tăng lượt ngày hay mốc thử
        var sw = System.Diagnostics.Stopwatch.StartNew();
        host.DongCuaTaiKhoan(acc2.Id);
        await host.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(2));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Hủy giãn cách quá chậm: {sw.Elapsed}");
        Assert.False(acc2DaChay);
        Assert.False(host.DangBanChay);
        Assert.False(vm.CanStop);
        Assert.Equal(0, host.SoLuotDaMoTrongNgay(acc2.Id, LoaiChuongTrinh.FlashSale));
        Assert.Null(svc.KmConfig.Get(acc2.Id).FlashLanThuTuDong);

        // Trường hợp Product Man mở acc4 trong lúc chờ giãn cách -> lùi êm, không tăng lượt ngày hay mốc thử
        host.GianKhoiDongSongSong = TimeSpan.FromMilliseconds(350);
        var acc3 = svc.ThemTaiKhoan("ac1-c@shop.vn");
        var acc4 = svc.ThemTaiKhoan("ac1-d@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc3.Id) with { FlashBat = true });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc4.Id) with { FlashBat = true });
        var acc3Xong = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var acc4DaChay = false;
        host.ChayVongTuDongChoTest = (id, _) =>
        {
            if (id == acc3.Id) { acc3Xong.TrySetResult(true); }
            if (id == acc4.Id) { acc4DaChay = true; }
            return Task.CompletedTask;
        };

        // Đánh dấu acc1 & acc2 vừa thử để lượt này lấy đúng acc3 (idx=0) rồi acc4 (idx=1, chờ giãn cách)
        svc.KmConfig.Save(svc.KmConfig.Get(acc1.Id) with { FlashLanThuTuDong = t0 });
        svc.KmConfig.Save(svc.KmConfig.Get(acc2.Id) with { FlashLanThuTuDong = t0 });
        await host.ChayNhipLichKmAsync(t0);
        await acc3Xong.Task.WaitAsync(TimeSpan.FromSeconds(3));
        svc.TaiKhoanBanProductMan.Add(acc4.Id);

        await host.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(acc4DaChay);
        Assert.Equal(0, host.SoLuotDaMoTrongNgay(acc4.Id, LoaiChuongTrinh.FlashSale));
        Assert.Null(svc.KmConfig.Get(acc4.Id).FlashLanThuTuDong);
        Assert.Contains(host.LogStore.Snapshot(acc4.Email), l => l.Contains("Product Man", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AC1_LichTuDong_TuanTu_KhongTuChanChinhNoKhiVaoMoTrenHoSo()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 1 };
        var acc = svc.ThemTaiKhoan("ac1-seq@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc.Id) with { FlashBat = true });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var t0 = new DateTime(2026, 12, 15, 11, 0, 0);
        host.GioHienTai = () => t0;
        var daVaoThan = false;
        host.ThanChayFlash = (_, _, _, _, _, _) =>
        {
            daVaoThan = true;
            Assert.True(host.DangChayTaiKhoan(acc.Id));
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        Assert.True(await host.NhipLichFlashAsync(t0));
        Assert.True(daVaoThan);
        Assert.False(host.DangBanChay);
    }

    [Fact]
    public async Task AC2_ChayNhieuTaiKhoan_4AccBiBoQua_KhongDinhGianCach_Va2AccHopLeGianDung()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 4 };
        var a1 = svc.ThemTaiKhoan("ac2-s1@shop.vn");
        var a2 = svc.ThemTaiKhoan("ac2-s2@shop.vn");
        var a3 = svc.ThemTaiKhoan("ac2-s3@shop.vn");
        var a4 = svc.ThemTaiKhoan("ac2-s4@shop.vn");

        svc.SaveSelection(new MarketingChonChay(a1.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(a2.Id, ChonKm: false, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(a3.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(a4.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));

        svc.TaiKhoanBanProductMan.Add(a1.Id);
        svc.KmConfig.Save(KmConfigRepository.MacDinh(a3.Id) with { PhanTram = 0 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(a4.Id) with { PhanTram = 0 });

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.FromSeconds(15),
        };
        host.ThanChayKm = (_, _, _, _, _, _) => throw new InvalidOperationException("Không được mở phiên khi mọi acc đều lỗi/bỏ qua.");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var kqSkip = await host.ChayNhieuTaiKhoanAsync(new[] { a1.Id, a2.Id, a3.Id, a4.Id });
        sw.Stop();

        Assert.Equal(KieuKetCucMarketing.Loi, kqSkip.Kieu);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"4 acc bỏ qua bị delay oan: {sw.Elapsed}");

        // 2 acc hợp lệ chạy song song với giãn cách 250ms -> khoảng cách mở phiên >= 200ms
        var v1 = svc.ThemTaiKhoan("ac2-v1@shop.vn");
        var v2 = svc.ThemTaiKhoan("ac2-v2@shop.vn");
        svc.SaveSelection(new MarketingChonChay(v1.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(v2.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        host.GianKhoiDongSongSong = TimeSpan.FromMilliseconds(250);

        var mocLock = new object();
        var mocMoPhien = new List<TimeSpan>();
        var swGap = System.Diagnostics.Stopwatch.StartNew();
        host.ThanChayKm = (_, _, _, _, _, _) =>
        {
            lock (mocLock) { mocMoPhien.Add(swGap.Elapsed); }
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kqOk = await host.ChayNhieuTaiKhoanAsync(new[] { v1.Id, v2.Id });
        Assert.Equal(KieuKetCucMarketing.HoanTat, kqOk.Kieu);
        lock (mocLock)
        {
            Assert.Equal(2, mocMoPhien.Count);
            mocMoPhien.Sort();
            Assert.True((mocMoPhien[1] - mocMoPhien[0]) >= TimeSpan.FromMilliseconds(200),
                $"Khoảng cách mở phiên quá ngắn: {(mocMoPhien[1] - mocMoPhien[0]).TotalMilliseconds:0}ms");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AC3_GiuKhoaXuyenChuoi_VaDongCuaTaiKhoanChiDungDungSubDo(int soLuongSongSong)
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = soLuongSongSong };
        var acc1 = svc.ThemTaiKhoan("ac3-1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("ac3-2@shop.vn");
        svc.SaveSelection(new MarketingChonChay(acc1.Id, ChonKm: true, ChonCombo: false, ChonFlash: true, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };

        // Kiểm giữ khóa xuyên khoảng hở giữa cuối Flash và đầu KM
        var daThayGiuKhoaGiuaHaiMuc = false;
        var batDauTheoDoi = false;
        var daVaoKm1 = false;
        host.CuaSoDoi += () =>
        {
            if (batDauTheoDoi && !daVaoKm1
                && host.DangChayTaiKhoan(acc1.Id)
                && host.ThuocTaiKhoan(acc1.Id)
                && host.CacTaiKhoanDangChay.Contains(acc1.Id))
            {
                daThayGiuKhoaGiuaHaiMuc = true;
            }
        };
        host.ThanChayFlash = (_, _, _, _, _, _) =>
        {
            batDauTheoDoi = true;
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };
        host.ThanChayKm = (_, login, _, _, _, _) =>
        {
            if (login.User == acc1.Email) { daVaoKm1 = true; }
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kqGiu = await host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id });
        Assert.Equal(KieuKetCucMarketing.HoanTat, kqGiu.Kieu);
        Assert.True(daThayGiuKhoaGiuaHaiMuc);

        // Kiểm DongCuaTaiKhoan(acc1.Id) chỉ dừng acc1 (không chạy KM của acc1), vẫn chạy acc2
        var buoc = new List<string>();
        var buocLock = new object();
        var acc1KmDaChay = false;
        host.ThanChayFlash = (_, login, _, _, _, _) =>
        {
            lock (buocLock) { buoc.Add($"{login.User}:Flash"); }
            if (login.User == acc1.Email)
            {
                // Đóng riêng acc1 ngay cuối mục Flash -> mục KM của acc1 không được chạy
                host.DongCuaTaiKhoan(acc1.Id);
            }
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };
        host.ThanChayKm = (_, login, _, _, _, _) =>
        {
            lock (buocLock) { buoc.Add($"{login.User}:KM"); }
            if (login.User == acc1.Email) { acc1KmDaChay = true; }
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var kqDong = await host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id });
        Assert.Equal(KieuKetCucMarketing.HoanTat, kqDong.Kieu);
        Assert.False(acc1KmDaChay);
        lock (buocLock)
        {
            Assert.Contains($"{acc1.Email}:Flash", buoc);
            Assert.DoesNotContain($"{acc1.Email}:KM", buoc);
            Assert.Contains($"{acc2.Email}:KM", buoc);
        }
        Assert.False(host.DangBanChay);
        Assert.Null(host.TaiKhoanDangChay);
    }

    [Fact]
    public async Task AC4_DoDomKm_LuuHoSoDeMoCanDon_DungKhongChan_ChoDonCuTruocKhiMoLai_VaDungVaChoThoatAsync()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc = svc.ThemTaiKhoan("ac4@shop.vn");
        var acc2 = svc.ThemTaiKhoan("ac4-2@shop.vn");
        svc.SaveSelection(new MarketingChonChay(acc.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));

        using var host = new MarketingHost(svc, batLichTuDong: false);
        var daGiaiPhong = new List<(string Dir, LanCauNoi Lan)>();
        var gpLock = new object();
        var gpDaVao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gpChoTha = new ManualResetEventSlim(false);
        var gpHoanTat = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chanGiaiPhong = false;

        host.GiaiPhongHoSoDeMo = (dir, lan) =>
        {
            lock (gpLock) { daGiaiPhong.Add((dir, lan)); }
            if (chanGiaiPhong)
            {
                gpDaVao.TrySetResult(true);
                gpChoTha.Wait(TimeSpan.FromSeconds(5));
                gpHoanTat.TrySetResult(true);
            }
        };
        host.ThanDoDomKm = (_, _, _, _) =>
            Task.FromResult(new KetQuaDoDomKm("123", null, false, null));

        var kq = await host.DoDomKmAsync(acc.Id);
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.True(host.CoHoSoDeMoCanDon);
        Assert.True(host.ThuocTaiKhoan(acc.Id)); // dù Process đã null/thoát, vẫn chặn Xóa/Đổi email
        Assert.False(host.DangBanChay);

        // Dung() KHÔNG được chặn thread gọi kể cả khi GiaiPhongHoSoDeMo đang block
        var expectedDir = BrowserProfilePaths.ForAccountMarketing(svc.BaseDir, acc.Id, BrowserLocator.LoaiHoSo);
        chanGiaiPhong = true;
        var swDung = System.Diagnostics.Stopwatch.StartNew();
        host.Dung();
        swDung.Stop();
        Assert.True(swDung.Elapsed < TimeSpan.FromMilliseconds(500), $"Dung() bị chặn: {swDung.Elapsed}");
        Assert.False(host.CoHoSoDeMoCanDon);
        Assert.False(host.ThuocTaiKhoan(acc.Id));
        await gpDaVao.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // MoTrenHoSoMarketingAsync (lượt mới cùng acc) PHẢI chờ task dọn cũ của đúng acc xong trước khi dựng phiên mới
        var phienMoiDaDung = 0;
        host.PhienCauNoiDuocDungChoTest = _ => Interlocked.Exchange(ref phienMoiDaDung, 1);
        var taskMoLai = host.DoDomKmAsync(acc.Id);
        await Task.Delay(80);
        Assert.Equal(0, Volatile.Read(ref phienMoiDaDung));
        gpChoTha.Set();
        await taskMoLai.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, Volatile.Read(ref phienMoiDaDung));
        Assert.True(gpHoanTat.Task.IsCompleted);
        host.PhienCauNoiDuocDungChoTest = null;

        lock (gpLock)
        {
            var entry = Assert.Single(daGiaiPhong);
            Assert.Equal(expectedDir, entry.Dir);
            Assert.Equal(LanCauNoi.Marketing.Ten, entry.Lan.Ten);
        }

        // DongCuaTaiKhoan() cũng offload GiaiPhongHoSoDeMo
        chanGiaiPhong = false;
        lock (gpLock) { daGiaiPhong.Clear(); }
        Assert.True(host.CoHoSoDeMoCanDon);
        host.DongCuaTaiKhoan(acc.Id);
        await host.DungVaChoThoatAsync(TimeSpan.FromSeconds(3));
        Assert.False(host.CoHoSoDeMoCanDon);
        lock (gpLock)
        {
            var entry2 = Assert.Single(daGiaiPhong);
            Assert.Equal(expectedDir, entry2.Dir);
            Assert.Equal(LanCauNoi.Marketing.Ten, entry2.Lan.Ten);
        }

        // DungVaChoThoatAsync phải chờ CẢ chuỗi tay đang ở Task.Delay giãn cách VÀ tác vụ dọn hồ sơ
        host.GianKhoiDongSongSong = TimeSpan.FromSeconds(5);
        var acc1DaVao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var acc2DangCho = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.CuaSoDoi += () =>
        {
            if (acc1DaVao.Task.IsCompleted && host.DangChayTaiKhoan(acc2.Id))
            {
                acc2DangCho.TrySetResult(true);
            }
        };
        host.ThanChayKm = async (_, login, _, _, _, _) =>
        {
            if (login.User == acc.Email) { acc1DaVao.TrySetResult(true); }
            return await Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        var taskBatch = host.ChayNhieuTaiKhoanAsync(new[] { acc.Id, acc2.Id });
        await acc2DangCho.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await host.DungVaChoThoatAsync(TimeSpan.FromSeconds(3));
        Assert.True(taskBatch.IsCompleted);
        var kqBatch = await taskBatch;
        Assert.Equal(KieuKetCucMarketing.BiHuy, kqBatch.Kieu);
        Assert.False(host.DangBanChay);
    }

    [Fact]
    public async Task AC5_MarketingHost_CapCungKhoaDangNhapPlaywrightChoMoiPhien()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("ac5-1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("ac5-2@shop.vn");
        svc.SaveSelection(new MarketingChonChay(acc1.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        var phienList = new List<OrdersBridgeSession>();
        var listLock = new object();
        host.PhienCauNoiDuocDungChoTest = p =>
        {
            lock (listLock) { phienList.Add(p); }
        };
        host.ThanChayKm = (_, _, _, _, _, _) =>
            Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));

        var kq = await host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id });
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        lock (listLock)
        {
            Assert.Equal(2, phienList.Count);
            Assert.NotNull(phienList[0].KhoaDangNhapPlaywright);
            Assert.Same(phienList[0].KhoaDangNhapPlaywright, phienList[1].KhoaDangNhapPlaywright);
        }
    }

    [Fact]
    public async Task AC6_TrangThaiDaLuong_VaFileLogChiCo1DongTongKetLo()
    {
        var logDir = Path.Combine(Path.GetTempPath(), "mkt-ac6-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(logDir);
        try
        {
            using var svc = new FakeMarketingServices { SoLuongSongSong = 2, ThuMucNhatKy = logDir };
            var acc1 = svc.ThemTaiKhoan("ac6-1@shop.vn");
            var acc2 = svc.ThemTaiKhoan("ac6-2@shop.vn");
            svc.SaveSelection(new MarketingChonChay(acc1.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
            svc.SaveSelection(new MarketingChonChay(acc2.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));

            using var host = new MarketingHost(svc, batLichTuDong: false)
            {
                GianKhoiDongSongSong = TimeSpan.Zero,
            };
            var t0 = new DateTime(2026, 12, 15, 10, 0, 0);
            host.GioHienTai = () => t0;

            var statuses = new List<string>();
            var stLock = new object();
            var daThayCon1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var daThayPrefixEmail = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.TrangThaiDoi += s =>
            {
                lock (stLock) { statuses.Add(s); }
                if (s.Contains("còn 1 tài khoản đang chạy", StringComparison.OrdinalIgnoreCase))
                {
                    daThayCon1.TrySetResult(true);
                }
                if (s.Contains($"[Marketing · {acc1.Email}]", StringComparison.OrdinalIgnoreCase))
                {
                    daThayPrefixEmail.TrySetResult(true);
                }
            };

            var vao1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var vao2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tha2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var logMethod = typeof(OrdersBridgeSession).GetMethod(
                "L",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(logMethod);

            host.ThanChayKm = async (phien, login, _, _, _, _) =>
            {
                if (login.User == acc1.Email)
                {
                    vao1.TrySetResult(true);
                    await vao2.Task;
                    logMethod!.Invoke(phien, new object[] { "đang xử lý shop" });
                    await daThayPrefixEmail.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
                }
                vao2.TrySetResult(true);
                await tha2.Task;
                return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
            };

            var taskRun = host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id });
            await Task.WhenAll(vao1.Task, vao2.Task).WaitAsync(TimeSpan.FromSeconds(5));
            await daThayCon1.Task.WaitAsync(TimeSpan.FromSeconds(5));
            tha2.TrySetResult(true);

            var kq = await taskRun.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);

            lock (stLock)
            {
                Assert.Contains(statuses, s => s.Contains($"[Marketing · {acc1.Email}]", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(statuses, s => s.Contains(acc1.Email, StringComparison.OrdinalIgnoreCase)
                                               && s.Contains("còn 1 tài khoản đang chạy", StringComparison.OrdinalIgnoreCase));
            }

            var logPath = host.LogStore.CurrentLogPath;
            Assert.True(File.Exists(logPath));
            var lines = File.ReadAllLines(logPath);
            Assert.Single(lines, l => l.Contains("Chạy 2 Subaccount kết thúc", StringComparison.Ordinal));
            Assert.Contains(host.LogStore.Snapshot(acc1.Email), l => l.Contains("Chạy 2 Subaccount kết thúc", StringComparison.Ordinal));
            Assert.Contains(host.LogStore.Snapshot(acc2.Email), l => l.Contains("Chạy 2 Subaccount kết thúc", StringComparison.Ordinal));
            Assert.Contains(host.LogStore.Snapshot(null), l => l.Contains("Chạy 2 Subaccount kết thúc", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(logDir, true); } catch { }
        }
    }

    [Fact]
    public async Task AC5b_ChayNhieuTaiKhoan_SongSong_DongCuaTaiKhoanTrongLucGianCach_ChiHuyAccDoVaChayTiepAccKe()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var a1 = svc.ThemTaiKhoan("ac5b-1@shop.vn");
        var a2 = svc.ThemTaiKhoan("ac5b-2@shop.vn");
        var a3 = svc.ThemTaiKhoan("ac5b-3@shop.vn");
        foreach (var a in new[] { a1, a2, a3 })
        {
            svc.SaveSelection(new MarketingChonChay(a.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        }

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.FromMilliseconds(800),
        };
        var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var a3DaVao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waitingReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        long firstId = 0;
        long waitingId = 0;
        var waitingDaChay = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long firstMs = 0;
        long a3Ms = 0;

        host.CuaSoDoi += () =>
        {
            var wid = Volatile.Read(ref waitingId);
            if (wid != 0 && host.DangChayTaiKhoan(wid))
            {
                waitingReady.TrySetResult(true);
            }
        };
        host.ThanChayKm = async (_, login, _, _, _, _) =>
        {
            if (login.User == a1.Email || login.User == a2.Email)
            {
                var thisId = login.User == a1.Email ? a1.Id : a2.Id;
                if (Interlocked.CompareExchange(ref firstId, thisId, 0) == 0)
                {
                    Interlocked.Exchange(ref firstMs, sw.ElapsedMilliseconds);
                    firstEntered.TrySetResult(true);
                    await firstRelease.Task;
                }
                else
                {
                    Interlocked.Exchange(ref waitingDaChay, 1);
                }
            }
            else if (login.User == a3.Email)
            {
                Interlocked.Exchange(ref a3Ms, sw.ElapsedMilliseconds);
                a3DaVao.TrySetResult(true);
            }
            return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
        };

        var taskRun = host.ChayNhieuTaiKhoanAsync(new[] { a1.Id, a2.Id, a3.Id });
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var widLocal = Volatile.Read(ref firstId) == a1.Id ? a2.Id : a1.Id;
        Volatile.Write(ref waitingId, widLocal);
        if (host.DangChayTaiKhoan(widLocal))
        {
            waitingReady.TrySetResult(true);
        }
        await waitingReady.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Đóng riêng tài khoản đang ngủ giãn cách -> lùi đúng 1 nhịp (giữ giãn cách với tài khoản đầu nhưng không chờ thừa suất thứ 2)
        host.DongCuaTaiKhoan(widLocal);
        await a3DaVao.Task.WaitAsync(TimeSpan.FromSeconds(3));
        firstRelease.TrySetResult(true);

        var kq = await taskRun.WaitAsync(TimeSpan.FromSeconds(3));
        var gapMs = Volatile.Read(ref a3Ms) - Volatile.Read(ref firstMs);
        Assert.Equal(KieuKetCucMarketing.HoanTat, kq.Kieu);
        Assert.Equal(0, Volatile.Read(ref waitingDaChay));
        Assert.True(gapMs >= 600 && gapMs < 1400,
            $"Khoảng cách a3 - tài khoản đầu phải ~1 nhịp (800ms), thực tế={gapMs}ms");
        Assert.Contains("hoàn tất 2", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lỗi 1", kq.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AC7_LichTuDong_SongSong_DoiCauHinhHoacTatVongTrongLucGianCach_DungGiaTriTuoiHoacHuyEm()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var a1 = svc.ThemTaiKhoan("ac7-1@shop.vn");
        var a2 = svc.ThemTaiKhoan("ac7-2@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(a1.Id) with { TuDong = true, PhanTram = 10 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(a2.Id) with { TuDong = true, PhanTram = 10 });

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.FromMilliseconds(350),
        };
        var t0 = new DateTime(2026, 12, 15, 10, 0, 0);
        host.GioHienTai = () => t0;
        var a1Xong = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var phanTramTheoAcc = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ptLock = new object();

        host.ThanChayKm = (_, login, ts, _, _, _) =>
        {
            lock (ptLock) { phanTramTheoAcc[login.User] = ts.PhanTram; }
            if (login.User == a1.Email) { a1Xong.TrySetResult(true); }
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        await host.ChayNhipLichKmAsync(t0);
        await a1Xong.Task.WaitAsync(TimeSpan.FromSeconds(3));
        // Đổi % giảm của a2 từ 10 -> 28 trong lúc a2 đang chờ giãn cách
        svc.KmConfig.Save(svc.KmConfig.Get(a2.Id) with { PhanTram = 28 });

        await host.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(3));
        lock (ptLock)
        {
            Assert.Equal(10, phanTramTheoAcc[a1.Email]);
            Assert.Equal(28, phanTramTheoAcc[a2.Email]);
        }

        // Trường hợp tắt vòng trong lúc chờ giãn cách -> hủy êm, không tăng lượt ngày
        var b1 = svc.ThemTaiKhoan("ac7-3@shop.vn");
        var b2 = svc.ThemTaiKhoan("ac7-4@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(b1.Id) with { TuDong = true, PhanTram = 15 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(b2.Id) with { TuDong = true, PhanTram = 15 });
        var b1Xong = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var b2DaChay = false;

        host.ThanChayKm = (_, login, _, _, _, _) =>
        {
            if (login.User == b1.Email) { b1Xong.TrySetResult(true); }
            if (login.User == b2.Email) { b2DaChay = true; }
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        await host.ChayNhipLichKmAsync(t0);
        await b1Xong.Task.WaitAsync(TimeSpan.FromSeconds(3));
        svc.KmConfig.Save(svc.KmConfig.Get(b2.Id) with { TuDong = false });

        await host.ChoTacVuTuDongNenAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(b2DaChay);
        Assert.Equal(0, host.SoLuotDaMoTrongNgay(b2.Id, LoaiChuongTrinh.ChuongTrinhShop));
        Assert.Null(svc.KmConfig.Get(b2.Id).LanThuTuDong);
    }
}
