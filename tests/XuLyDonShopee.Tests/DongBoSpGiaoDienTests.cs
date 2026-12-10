using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using XuLyDonShopee.App.Services;
using System.Collections.Generic;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Giao diện của "Đồng bộ SP" (B4): nút "Đồng bộ SP ngay" (chỉ ĐẶT yêu cầu, không đụng phiên), cột "Đồng bộ SP" của lưới Shops, ô Cài đặt, và các lưới tĩnh
/// (lõi JS là bản chép nguyên byte; background.js nối hai lệnh).
/// </summary>
public class DongBoSpGiaoDienTests
{
    private const string LoginA = "alina99.store";
    private const string LoginB = "shop9x.store";

    private static (AppServices Sv, AccountsViewModel Vm, long Id) Dung(TempDatabase temp, bool hubNoi = true, bool coShop = true, bool tick = true)
    {
        var sv = new AppServices(temp.Path);
        sv.Accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        var vm = new AccountsViewModel(sv);
        var id = vm.Accounts.First().Id;
        if (coShop)
        {
            sv.Results.UpsertShops(id, new[] { new ShopListItem("111", "Alina Store1", LoginA), new ShopListItem("222", "Shop 9X", LoginB) });
            if (tick) { sv.Results.DatSpBatTatCa(id, true); }
        }

        if (hubNoi)
        {
            sv.UrlHubHienTai = () => "https://hub.test";
            sv.DaySanPhamLenHub = (s, p, ct) => System.Threading.Tasks.Task.FromResult(new KetQuaDayPhanSp(true, true, null));
        }

        vm.SelectedRow = vm.Accounts.First();
        return (sv, vm, id);
    }

    // ═════════════════════════ 1. Nút "Đồng bộ SP ngay" ═════════════════════════

    [StaFact]
    public void Nut_DatYeuCauChoMoiShop_BaoDungCau_KhongKhoiDongPhien()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);
        Assert.True(vm.DongBoSpNgayCommand.CanExecute(null));

        vm.DongBoSpNgayCommand.Execute(null);

        Assert.Equal("Đã đặt 2 shop đã tick — sẽ đọc dần SP khi check đơn tới lượt từng shop (shop đang đọc dở thì đọc tiếp, không bắt đầu lại)", vm.DongBoSpThongBao);
        Assert.All(sv.Results.GetDongBoSpTheoTaiKhoan(id), d => { Assert.NotNull(d.SpYeuCau); Assert.Equal(0, d.SpYeuCauLan); });
        Assert.All(vm.ResultRows, r => { Assert.True(r.SpChoLuot); Assert.Equal("chờ lượt", r.SpHienThi); });
        // Nút KHÔNG khởi động hay ngắt phiên: không có phiên nào chạy, không có lát cắt nào.
        Assert.False(sv.Sessions.IsRunning(id));
        Assert.False(vm.CanStopSeller);
    }

    [StaFact]
    public void Nut_BamLanHai_KhongNhanDoi_DoiMaThoi()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);
        vm.DongBoSpNgayCommand.Execute(null);
        var ma1 = sv.Results.GetDongBoSp(id, LoginA)!.SpYeuCau;
        sv.Results.BatDauThuDongBoSp(id, LoginA, DateTime.UtcNow);   // đã thử 1 lần

        vm.DongBoSpNgayCommand.Execute(null);

        var d = sv.Results.GetDongBoSp(id, LoginA)!;
        Assert.NotEqual(ma1, d.SpYeuCau);
        Assert.Equal(0, d.SpYeuCauLan);
        Assert.Equal(2, sv.Results.GetDongBoSpTheoTaiKhoan(id).Count);
        Assert.Equal("Đã đặt 2 shop đã tick — sẽ đọc dần SP khi check đơn tới lượt từng shop (shop đang đọc dở thì đọc tiếp, không bắt đầu lại)", vm.DongBoSpThongBao);
    }

    [StaFact]
    public void Nut_HubChuaNoi_BaoRo_KhongDatGi()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp, hubNoi: false);

        vm.DongBoSpNgayCommand.Execute(null);

        Assert.Contains("chưa nối Hub", vm.DongBoSpThongBao);
        Assert.All(sv.Results.GetDongBoSpTheoTaiKhoan(id), d => Assert.Null(d.SpYeuCau));
        Assert.All(vm.ResultRows, r => Assert.False(r.SpChoLuot));
    }

    [StaFact]
    public void Nut_ChuaCoShop_BaoRo_KhongDatGi()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp, coShop: false);

        vm.DongBoSpNgayCommand.Execute(null);

        Assert.Contains("Chưa tick shop nào", vm.DongBoSpThongBao);   // không có shop ⇒ không có shop nào đã tick ⇒ hướng dẫn tick trước
        Assert.Empty(sv.Results.GetDongBoSpTheoTaiKhoan(id));
    }

    [StaFact]
    public void Nut_ChuaTickShopNao_HuongDanTickTruoc_KhongDatYeuCauNao()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp, tick: false);

        vm.DongBoSpNgayCommand.Execute(null);

        Assert.Contains("Chưa tick shop nào", vm.DongBoSpThongBao);
        Assert.All(sv.Results.GetDongBoSpTheoTaiKhoan(id), d => Assert.Null(d.SpYeuCau));
        Assert.All(vm.ResultRows, r => Assert.False(r.SpChoLuot));
    }

    [StaFact]
    public void Nut_ChiDatChoShopDaTick_ShopChuaTickKhongBiDat()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp, tick: false);
        sv.Results.DatSpBat(id, LoginA, true);

        vm.DongBoSpNgayCommand.Execute(null);

        Assert.StartsWith("Đã đặt 1 shop đã tick", vm.DongBoSpThongBao);
        Assert.NotNull(sv.Results.GetDongBoSp(id, LoginA)!.SpYeuCau);
        Assert.Null(sv.Results.GetDongBoSp(id, LoginB)!.SpYeuCau);
    }

    [StaFact]
    public void Nut_KhongChonTaiKhoan_KhongLamGi()
    {
        using var temp = new TempDatabase();
        var sv = new AppServices(temp.Path);
        var vm = new AccountsViewModel(sv);
        Assert.False(vm.DongBoSpNgayCommand.CanExecute(null) && vm.CanRun);
        vm.DongBoSpNgayCommand.Execute(null);
        Assert.Contains("tài khoản", vm.DongBoSpThongBao);
    }

    [Fact]
    public void Nut_ToolTipNoiDungCacY()
    {
        var t = AccountsViewModel.DongBoSpTooltip;
        Assert.Contains("ĐÃ TICK", t);                                  // chỉ shop đã tick
        Assert.Contains("không mở trình duyệt riêng", t);
        Assert.Contains("không ngắt vòng đang chạy", t);
        Assert.Contains("không đánh thức vòng đang nghỉ", t);
        Assert.Contains("nhiều ngày", t);                               // đọc dần
        Assert.Contains("đọc tiếp, KHÔNG bắt đầu lại", t);              // bấm khi đang dở
        Assert.Contains("KHÔNG vượt được chặn 24 giờ", t);              // phanh
        Assert.Contains("không nhân đôi", t);
        Assert.Contains("nối Hub", t);
        Assert.Contains("lần đọc danh sách shop gần nhất", t);     // H3
        Assert.Contains("30 ngày", t);
    }

    // ═════════════════════════ S9: H2 / H3 ═════════════════════════

    [StaFact]
    public void H2_DoiTaiKhoan_XoaThongBaoCuaNut_ChonLaiCungTaiKhoanThiGiu()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);
        sv.Accounts.Insert(new Account { Email = "b@mail.com", Password = "p" });
        sv.RaiseAccountsChanged();
        vm.SelectedRow = vm.Accounts.First(a => a.Id == id);
        vm.DongBoSpNgayCommand.Execute(null);
        Assert.StartsWith("Đã đặt 2 shop đã tick", vm.DongBoSpThongBao);

        vm.SelectedRow = vm.Accounts.First(a => a.Email == "b@mail.com");   // sang tài khoản khác
        Assert.Null(vm.DongBoSpThongBao);                                    // "Đã đặt 2 shop" không được hiện trên tài khoản chưa bấm

        vm.SelectedRow = vm.Accounts.First(a => a.Id == id);
        Assert.Null(vm.DongBoSpThongBao);                                    // quay lại: thông báo cũ đã mất (nó chỉ nói về lần bấm vừa rồi)
    }

    [StaFact]
    public void H3_NutChiDatChoShopCuaLanDocDanhSachGanNhat_ShopDaRoiDanhSachKhongBiDat()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);
        System.Threading.Thread.Sleep(20);
        // Lần đọc sau: LoginB đã rời danh sách của Shopee (còn dòng cũ trong bảng).
        sv.Results.UpsertShops(id, new[] { new ShopListItem("111", "Alina Store1", LoginA) });

        vm.DongBoSpNgayCommand.Execute(null);

        Assert.Equal("Đã đặt 1 shop đã tick — sẽ đọc dần SP khi check đơn tới lượt từng shop (shop đang đọc dở thì đọc tiếp, không bắt đầu lại)", vm.DongBoSpThongBao);
        Assert.NotNull(sv.Results.GetDongBoSp(id, LoginA)!.SpYeuCau);
        Assert.Null(sv.Results.GetDongBoSp(id, LoginB)!.SpYeuCau);            // không treo mãi một yêu cầu không bao giờ tới lượt
        Assert.NotNull(sv.Results.GetDongBoSp(id, LoginA)!.SpYeuCauLuc);
    }

    [Fact]
    public void H3_CotChoLuot_KemNgayDatKhiKhongPhaiHomNay()
    {
        var homNay = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Local);
        var luc = homNay.ToUniversalTime();
        Assert.Equal("chờ lượt", ShopPrepareRow.TinhSpHienThi(false, true, null, null, luc, homNay));
        Assert.Equal("chờ lượt", ShopPrepareRow.TinhSpHienThi(false, true, null, null, null, homNay));
        Assert.Equal("chờ lượt (từ 01/12)", ShopPrepareRow.TinhSpHienThi(false, true, null, null, luc, homNay.AddDays(3)));
    }

    // ═════════════════════════ S8b: cờ UI "đang đồng bộ…" luôn hạ sau thành công / lỗi / huỷ ═════════════════════════

    [StaTheory]
    [InlineData("thanh-cong")]
    [InlineData("loi-shop-dau-429")]
    [InlineData("tu-choi-xac-minh")]
    [InlineData("huy")]
    [InlineData("huy-do-ct-trong-ket-thuc")]
    [InlineData("hub-loi-duong-truyen")]
    public async Task S8b_CoDangDongBo_LenRoiHa_SauMoiKetCuc(string kc)
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);
        sv.LaySellerShopsTuHub = ct => System.Threading.Tasks.Task.FromResult<IReadOnlyList<SellerShopTrenHub>?>(new List<SellerShopTrenHub>());
        sv.LaySanPhamShopTuHub = (s, ct) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<SanPhamTrenHub>?>(new List<SanPhamTrenHub>());
        sv.DaySanPhamLenHub = (s, p, ct) => System.Threading.Tasks.Task.FromResult(kc == "hub-loi-duong-truyen"
            ? new KetQuaDayPhanSp(false, false, "HTTP 502", LoiDuongTruyen: true)
            : new KetQuaDayPhanSp(true, false, null));
        using var cts = new System.Threading.CancellationTokenSource();
        if (kc == "huy-do-ct-trong-ket-thuc")
        {
            sv.DaySanPhamLenHub = async (s, p, ct) => { cts.Cancel(); await System.Threading.Tasks.Task.Delay(System.Threading.Timeout.Infinite, ct); return new KetQuaDayPhanSp(true, false, null); };
        }

        var v = new DongBoSanPhamVong(sv, id);
        Assert.NotNull(await v.DuocDongBoAsync(LoginA, TimeSpan.FromSeconds(150), default));
        Assert.True(vm.ResultRows.Single(r => r.ShopLogin == LoginA).SpDangDongBo);          // LÊN
        Assert.Equal("đang đồng bộ…", vm.ResultRows.Single(r => r.ShopLogin == LoginA).SpHienThi);

        var ten = "Alina Store1";
        var ketThucOk = new KetQuaCuoiGhe(new KetQuaDocShop(true, null, null, 111, ten), false);
        switch (kc)
        {
            case "loi-shop-dau-429":
                await v.KetThucGheAsync(LoginA, new KetQuaCuoiGhe(null, false, new KetQuaDocShop(false, "429", "x", 0, null)), default);
                break;
            case "tu-choi-xac-minh": Assert.False(await v.XacMinhShopAsync(LoginA, 5, "Shop Lạ", default)); break;
            case "huy": await v.HuyAsync(LoginA, nguoiDungHuy: true); break;
            case "huy-do-ct-trong-ket-thuc":
                Assert.True(await v.XacMinhShopAsync(LoginA, 111, ten, default));
                await v.NhanKetQuaViecAsync(LoginA, new KetQuaViecSp(new ViecTrangSp("live", null, 1, 0), TrangOk(1), null), default);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => v.KetThucGheAsync(LoginA, ketThucOk, cts.Token));
                await v.HuyAsync(LoginA, nguoiDungHuy: true);
                break;
            default:
                Assert.True(await v.XacMinhShopAsync(LoginA, 111, ten, default));
                await v.NhanKetQuaViecAsync(LoginA, new KetQuaViecSp(new ViecTrangSp("live", null, 1, 0), TrangOk(1), null), default);
                await v.KetThucGheAsync(LoginA, ketThucOk, default);
                break;
        }

        var a = vm.ResultRows.Single(r => r.ShopLogin == LoginA);
        Assert.False(a.SpDangDongBo);                                                         // HẠ ở mọi kết cục
        Assert.NotEqual("đang đồng bộ…", a.SpHienThi);
    }

    private static KetQuaTrangSp TrangOk(int soSp)
        => new(true, null, null, Enumerable.Range(1, soSp).Select(i => new SanPhamAnhChup(i, "x", "s", "live", 1, 1, 1, null, null, null, null)).ToList(), null, soSp, 48, soSp, 0, 0, "{}");

    // ═════════════════════════ 2. Cột "Đồng bộ SP" ═════════════════════════

    [Fact]
    public void Cot_MaTranHienThi_UuTienDungThuTu()
    {
        var gio = new DateTime(2026, 11, 30, 3, 5, 0, DateTimeKind.Utc);
        var gioDia = gio.ToLocalTime().ToString("dd/MM HH:mm");
        Assert.Equal("đang đồng bộ…", ShopPrepareRow.TinhSpHienThi(true, true, "lỗi", gio));
        Assert.Equal("chờ lượt", ShopPrepareRow.TinhSpHienThi(false, true, "lỗi", gio));
        Assert.Equal("lỗi", ShopPrepareRow.TinhSpHienThi(false, false, "Hub từ chối", gio));
        Assert.Equal(gioDia, ShopPrepareRow.TinhSpHienThi(false, false, null, gio));
        Assert.Equal(gioDia, ShopPrepareRow.TinhSpHienThi(false, false, "  ", gio));
        Assert.Equal("—", ShopPrepareRow.TinhSpHienThi(false, false, null, null));
    }

    [Fact]
    public void B7_Cot_MaTranTrangThaiMoi_DangDoc_KiemLai_ChoChot_TamDung_ChuaTickKhongHien()
    {
        var gio = new DateTime(2026, 11, 30, 3, 5, 0, DateTimeKind.Utc);
        var gioDia = gio.ToLocalTime().ToString("dd/MM HH:mm");
        var chan = DateTime.UtcNow.AddHours(5);
        var chanDia = chan.ToLocalTime().ToString("HH:mm dd/MM");
        // đang đọc N/T (dấu chấm hàng nghìn kiểu Việt)
        Assert.Equal("đang đọc 1.200/5.000", ShopPrepareRow.TinhSpHienThi(false, false, null, null, spBat: true, coTienDo: true, pha: "live", daThay: 1200, tong: 5000));
        Assert.Equal("đang đọc 50/?", ShopPrepareRow.TinhSpHienThi(false, false, null, null, spBat: true, coTienDo: true, pha: "draft", daThay: 50, tong: 0));
        Assert.Equal("kiểm lại 12 SP", ShopPrepareRow.TinhSpHienThi(false, false, null, null, spBat: true, coTienDo: true, pha: "doi-chieu", daThay: 5000, tong: 5000, nghiVanConLai: 12));
        Assert.Equal("chờ chốt", ShopPrepareRow.TinhSpHienThi(false, false, null, null, spBat: true, coTienDo: true, pha: "chot"));
        // tạm dừng tới HH:mm dd/MM (lý do) — thắng tiến độ / chờ lượt / lỗi / mốc cũ
        Assert.Equal($"tạm dừng tới {chanDia} (429 ở 2 vòng liên tiếp)", ShopPrepareRow.TinhSpHienThi(false, true, "lỗi", gio, spBat: true, coTienDo: true, pha: "live", daThay: 5, tong: 9, chanToiUtc: chan, chanLyDo: "429 ở 2 vòng liên tiếp"));
        // chặn đã hết hạn ⇒ không còn "tạm dừng"
        Assert.Equal("đang đọc 5/9", ShopPrepareRow.TinhSpHienThi(false, false, null, null, spBat: true, coTienDo: true, pha: "live", daThay: 5, tong: 9, chanToiUtc: DateTime.UtcNow.AddHours(-1)));
        // đang đồng bộ… vẫn thắng tất cả
        Assert.Equal("đang đồng bộ…", ShopPrepareRow.TinhSpHienThi(true, true, "lỗi", gio, spBat: true, coTienDo: true, pha: "live", chanToiUtc: chan));
        // tiến độ thắng "chờ lượt" / lỗi / mốc
        Assert.Equal("đang đọc 1/2", ShopPrepareRow.TinhSpHienThi(false, true, "lỗi", gio, spBat: true, coTienDo: true, pha: "live", daThay: 1, tong: 2));
        // CHƯA tick: không hiện tiến độ / tạm dừng (chỉ mốc cũ)
        Assert.Equal(gioDia, ShopPrepareRow.TinhSpHienThi(false, false, null, gio, spBat: false, coTienDo: true, pha: "live", daThay: 1, tong: 2, chanToiUtc: chan));
        // không tiến độ: như cũ
        Assert.Equal("chờ lượt", ShopPrepareRow.TinhSpHienThi(false, true, "lỗi", gio, spBat: true));
        Assert.Equal("lỗi", ShopPrepareRow.TinhSpHienThi(false, false, "x", gio, spBat: true));
        Assert.Equal("—", ShopPrepareRow.TinhSpHienThi(false, false, null, null, spBat: true));
    }

    [Fact]
    public void B7_Cot_ToolTip_TrangDaDoc_LoiGanNhat_DuKienConBaoNhieuLuot_VaChan()
    {
        var chan = DateTime.UtcNow.AddHours(5);
        var t = ShopPrepareRow.TinhSpToolTip(false, "Hub từ chối", null, spBat: true, coTienDo: true, pha: "live", daThay: 1200, tong: 5000, soGhe: 9, soTrang: 25, trangMoiLuot: 3)!;
        Assert.Contains("1.200/5.000", t);                    // trang đã đọc
        Assert.Contains("25", t);
        Assert.Contains("Lỗi lần thử gần nhất: Hub từ chối", t);   // lỗi gần nhất
        Assert.Contains("Dự kiến còn khoảng 27 lượt check đơn", t);   // (5000 − 1200) / (48 × 3) = 26,4 → 27
        Assert.Contains("Đã ghé 9 lượt", t);                  // vòng gần nhất / số lượt đã ghé
        var d = ShopPrepareRow.TinhSpToolTip(false, null, null, spBat: true, coTienDo: true, pha: "doi-chieu", nghiVanConLai: 12, trangMoiLuot: 1)!;
        Assert.Contains("kiểm lại 12 SP", d);
        Assert.Contains("hai lần ở hai lượt khác nhau", d);
        var c = ShopPrepareRow.TinhSpToolTip(false, null, null, spBat: true, chanToiUtc: chan, chanLyDo: "403")!;
        Assert.Contains("TẠM DỪNG", c);
        Assert.Contains("KHÔNG vượt được", c);
        Assert.Null(ShopPrepareRow.TinhSpToolTip(false, null, null, spBat: false, coTienDo: true, pha: "live", daThay: 1, tong: 2, chanToiUtc: chan));   // chưa tick ⇒ không nói gì
    }

    [StaFact]
    public void B7_Tick_TungShopGhiDb_OTieuDeBatTatCa_ChuaTickMacDinh()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp, tick: false);
        Assert.All(vm.ResultRows, r => Assert.False(r.SpBat));                       // MẶC ĐỊNH TẮT mọi shop
        Assert.False(vm.SpTatCaTick);

        vm.ResultRows.Single(r => r.ShopLogin == LoginA).SpBat = true;               // người dùng tick một shop
        Assert.True(sv.Results.GetDongBoSp(id, LoginA)!.SpBat);
        Assert.False(sv.Results.GetDongBoSp(id, LoginB)!.SpBat);
        Assert.Null(vm.SpTatCaTick);                                                 // lẫn lộn

        vm.DatSpBatTatCaCommand.Execute(true);
        Assert.All(sv.Results.GetDongBoSpTheoTaiKhoan(id), d => Assert.True(d.SpBat));
        Assert.True(vm.SpTatCaTick);
        Assert.All(vm.ResultRows, r => Assert.True(r.SpBat));

        vm.DatSpBatTatCaCommand.Execute(false);
        Assert.All(sv.Results.GetDongBoSpTheoTaiKhoan(id), d => Assert.False(d.SpBat));
        Assert.False(vm.SpTatCaTick);
    }

    [StaFact]
    public void B7_Tick_NapTuDb_KhongGhiLaiDb_VaUpsertShopsKhongLamMatTick()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);                                               // tick sẵn
        Assert.All(vm.ResultRows, r => Assert.True(r.SpBat));
        sv.Results.UpsertShops(id, new[] { new ShopListItem("111", "Alina Store1", LoginA), new ShopListItem("222", "Shop 9X", LoginB) });   // lần đọc danh sách kế
        Assert.All(sv.Results.GetDongBoSpTheoTaiKhoan(id), d => Assert.True(d.SpBat));
    }

    [StaFact]
    public void B7_Cot_HienTienDoVaTamDungTuDb()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);
        var luc = DateTime.UtcNow;
        sv.Results.LuuGheSp(id, DocDanSp.LuotMoi(LoginA, "777", "https://hub.test", luc) with { TotalLive = 5000, SoGhe = 4, SoTrang = 25 }, true,
            Enumerable.Range(1, 1200).Select(i => ((long)i, "live")).ToList(), null, luc);
        sv.RaiseShopSpSyncChanged(id, LoginA, false);
        var a = vm.ResultRows.Single(r => r.ShopLogin == LoginA);
        Assert.Equal("đang đọc 1.200/5.000", a.SpHienThi);
        Assert.Contains("Đã ghé 4 lượt", a.SpToolTip);
        // Phanh chặn 24 giờ: MỌI shop đã tick của tài khoản hiện "tạm dừng tới …".
        sv.Results.GhiPhanh(id, new PhanhSp(1, 0, 2, DateTime.UtcNow.AddHours(20), "429 ở 2 vòng liên tiếp"));
        sv.RaiseShopSpSyncChanged(id, LoginA, false);
        Assert.StartsWith("tạm dừng tới ", vm.ResultRows.Single(r => r.ShopLogin == LoginA).SpHienThi);
        Assert.StartsWith("tạm dừng tới ", vm.ResultRows.Single(r => r.ShopLogin == LoginB).SpHienThi);
        Assert.Contains("(429 ở 2 vòng liên tiếp)", vm.ResultRows.Single(r => r.ShopLogin == LoginB).SpHienThi);
        // Chưa tick shop B ⇒ không hiện tạm dừng ở dòng B.
        sv.Results.DatSpBat(id, LoginB, false);
        sv.RaiseShopSpSyncChanged(id, LoginB, false);
        Assert.DoesNotContain("tạm dừng", vm.ResultRows.Single(r => r.ShopLogin == LoginB).SpHienThi);
    }

    [Fact]
    public void Cot_ToolTip_LaLyDoLoi_VaMocLanDuoc()
    {
        var gio = new DateTime(2026, 11, 30, 3, 5, 0, DateTimeKind.Utc);
        Assert.Null(ShopPrepareRow.TinhSpToolTip(false, null, null));
        var t = ShopPrepareRow.TinhSpToolTip(false, "Hub từ chối phần 2/3", gio)!;
        Assert.Contains("Hub từ chối phần 2/3", t);
        Assert.Contains("lần gần nhất", t);
        Assert.Contains("Đồng bộ SP ngay", ShopPrepareRow.TinhSpToolTip(true, null, null)!);
    }

    [StaFact]
    public void Cot_TuCapNhatKhiBuocChay_DangDongBoRoiXongVoiMocMoi()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);
        var a = vm.ResultRows.Single(r => r.ShopLogin == LoginA);
        Assert.Equal("—", a.SpHienThi);

        sv.Results.BatDauThuDongBoSp(id, LoginA, DateTime.UtcNow);
        sv.RaiseShopSpSyncChanged(id, LoginA, true);
        a = vm.ResultRows.Single(r => r.ShopLogin == LoginA);
        Assert.True(a.SpDangDongBo);
        Assert.Equal("đang đồng bộ…", a.SpHienThi);
        Assert.False(vm.ResultRows.Single(r => r.ShopLogin == LoginB).SpDangDongBo);   // chỉ ĐÚNG shop đang chạy

        var moc = DateTime.UtcNow;
        sv.Results.GhiDongBoSpThanhCong(id, LoginA, "777", moc, null, tenKhop: true);
        sv.Results.DatDaTuGhep(id, LoginA);                                              // đã ghép ⇒ không "chưa ghép" (T5 / U3 có test riêng)
        sv.RaiseShopSpSyncChanged(id, LoginA, false);
        a = vm.ResultRows.Single(r => r.ShopLogin == LoginA);
        Assert.False(a.SpDangDongBo);
        Assert.Equal(moc.ToLocalTime().ToString("dd/MM HH:mm"), a.SpHienThi);

        sv.Results.GhiDongBoSpLoi(id, LoginB, "Hub từ chối");
        sv.RaiseShopSpSyncChanged(id, LoginB, false);
        var b = vm.ResultRows.Single(r => r.ShopLogin == LoginB);
        Assert.Equal("lỗi", b.SpHienThi);
        Assert.Contains("Hub từ chối", b.SpToolTip);
    }

    [StaFact]
    public void Cot_SuKienCuaTaiKhoanKhac_KhongDungLuoiDangMo()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);
        sv.RaiseShopSpSyncChanged(id + 99, LoginA, true);
        Assert.All(vm.ResultRows, r => Assert.False(r.SpDangDongBo));
    }

    // ═════════════════════════ 3. Cài đặt ═════════════════════════

    [Fact]
    public void CaiDat_SoTrangMoiLuot_MacDinh3_Kep1Den5_LuuCungNutLuu_BenQuaKhoiTaoLai()
    {
        using var temp = new TempDatabase();
        var sv = new AppServices(temp.Path);
        var vm = new SettingsViewModel(sv);
        Assert.Equal(3, vm.SpTrangMoiLuot);
        vm.SpTrangMoiLuot = 4;
        vm.SaveIntervalCommand.Execute(null);
        Assert.Equal(4, sv.Settings.GetSpTrangMoiLuot());
        Assert.Equal(4, new SettingsViewModel(sv).SpTrangMoiLuot);
        vm.SpTrangMoiLuot = 99;
        vm.SaveIntervalCommand.Execute(null);
        Assert.Equal(5, vm.SpTrangMoiLuot);                                           // phản ánh bản đã kẹp
        vm.SpTrangMoiLuot = -3;
        vm.SaveIntervalCommand.Execute(null);
        Assert.Equal(1, vm.SpTrangMoiLuot);
        sv.Settings.Set("sp_trang_moi_luot", "abc");
        Assert.Equal(3, sv.Settings.GetSpTrangMoiLuot());
    }

    [Fact]
    public void CaiDat_MacDinhBat14Ngay_LuuCungNutLuu_BenQuaKhoiTaoLai()
    {
        using var temp = new TempDatabase();
        var sv = new AppServices(temp.Path);
        var vm = new SettingsViewModel(sv);
        Assert.True(vm.SpSyncTuDong);
        Assert.Equal(14, vm.SpSyncNgay);

        vm.SpSyncTuDong = false;
        vm.SpSyncNgay = 21;
        Assert.True(sv.Settings.GetSpSyncTuDong(), "chưa bấm Lưu thì chưa ghi");
        vm.SaveIntervalCommand.Execute(null);
        Assert.False(sv.Settings.GetSpSyncTuDong());
        Assert.Equal(21, sv.Settings.GetSpSyncNgay());

        var vm2 = new SettingsViewModel(sv);
        Assert.False(vm2.SpSyncTuDong);
        Assert.Equal(21, vm2.SpSyncNgay);

        vm2.SpSyncNgay = 5000;
        vm2.SaveIntervalCommand.Execute(null);
        Assert.Equal(90, vm2.SpSyncNgay);                 // phản ánh bản đã kẹp
        vm2.SpSyncNgay = 0;
        vm2.SaveIntervalCommand.Execute(null);
        Assert.Equal(1, vm2.SpSyncNgay);
    }

    [Fact]
    public void Xaml_CaiDatCoOTickVaOSoNgay_NutShopsCoNutVaCot()
    {
        var goc = GocRepo();
        var caiDat = File.ReadAllText(Path.Combine(goc, "suite", "Shopee.Suite", "Modules", "Settings", "UnifiedSettingsView.xaml"));
        Assert.Contains("Orders.SpSyncTuDong", caiDat);
        Assert.Contains("Orders.SpSyncNgay", caiDat);
        Assert.Contains("Tự đồng bộ SP sau khi check đơn", caiDat);
        Assert.Contains("Orders.SpTrangMoiLuot", caiDat);               // "Số trang mỗi lượt check" (1–5, mặc định 3)
        Assert.Contains("Số trang mỗi lượt check", caiDat);
        Assert.Contains("NHIỀU NGÀY", caiDat);                          // câu mô tả nói rõ chạy dần nhiều ngày

        var shops = File.ReadAllText(Path.Combine(goc, "orders", "XuLyDonShopee.App", "Views", "AccountsView.xaml"));
        Assert.Contains("DongBoSpNgayCommand", shops);
        Assert.Contains("Đồng bộ SP ngay", shops);
        Assert.Contains("Content=\"Đồng bộ SP\"", shops);                  // cột tick (ô ở tiêu đề = bật / tắt tất cả)
        Assert.Contains("IsChecked=\"{Binding SpBat", shops);
        Assert.Contains("Click=\"SpTatCaCheck_Click\"", shops);
        Assert.Contains("Header=\"Trạng thái SP\"", shops);
        Assert.Contains("SpHienThi", shops);
        // Nút nằm CẠNH "Mở list shop" (cùng DockPanel hàng đầu), sau nó trong thứ tự khai báo.
        Assert.True(shops.IndexOf("MoListShopButton", StringComparison.Ordinal) < shops.IndexOf("DongBoSpNgayButton", StringComparison.Ordinal));
    }

    // ═════════════════════════ 4. Lưới tĩnh phía extension ═════════════════════════

    private static string GocRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeSuite.sln")))
        {
            d = d.Parent;
        }

        Assert.NotNull(d);
        return d!.FullName;
    }

    [Fact]
    public void LoiExtension_LaBanChepNguyenByteCuaWorkspace_BoQuaNeuKhongThayWorkspace()
    {
        var goc = GocRepo();
        var ban = Path.Combine(goc, "extensions", "shopee-orders", "shared", "seller-sync-core.js");
        Assert.True(File.Exists(ban), "thiếu extensions/shopee-orders/shared/seller-sync-core.js");
        var nguon = Path.GetFullPath(Path.Combine(goc, "..", "workspace", "extensions", "shopee-seller-sync", "sync-core.js"));
        if (!File.Exists(nguon))
        {
            // Không thấy workspace/ cạnh suite/ (vd. máy chỉ checkout suite): bỏ qua có ghi lý do — test node cũng vậy.
            Assert.True(new FileInfo(ban).Length > 10_000, "bản chép nhỏ bất thường");
            return;
        }

        Assert.True(File.ReadAllBytes(nguon).AsSpan().SequenceEqual(File.ReadAllBytes(ban)),
            "seller-sync-core.js lệch bản nguồn workspace/extensions/shopee-seller-sync/sync-core.js — chép lại NGUYÊN BYTE");
    }

    [Fact]
    public void BackgroundJs_NoiBaLenhDoc_VaFlowKhongGuiError()
    {
        var goc = GocRepo();
        var bg = File.ReadAllText(Path.Combine(goc, "extensions", "shopee-orders", "background.js"));
        Assert.Matches(new Regex(@"case ""readSyncShop"":\s*await doReadSyncShop\(cmd\)"), bg);
        Assert.Matches(new Regex(@"case ""readProductPage"":\s*await doReadProductPage\(cmd\)"), bg);
        Assert.Matches(new Regex(@"case ""checkProduct"":\s*await doCheckProduct\(cmd\)"), bg);
        Assert.DoesNotMatch(new Regex(@"case ""syncProducts"""), bg);   // đọc trọn một hơi đã BỎ khỏi extension
        Assert.Matches(new Regex(@"case ""cancelSyncProducts"":\s*await doCancelSyncProducts\(cmd\)"), bg);

        var flow = File.ReadAllText(Path.Combine(goc, "extensions", "shopee-orders", "flow-product-sync.js"));
        var code = string.Join("\n", flow.Split('\n').Where(l => !Regex.IsMatch(l, @"^\s*(//|/\*|\*)")));
        Assert.DoesNotMatch(new Regex(@"action:\s*""error"""), code);
        Assert.DoesNotContain("productSync", code);
        Assert.Contains("\"productPage\"", code);
        Assert.Contains("\"productCheck\"", code);
        Assert.Contains("\"productShop\"", code);
    }

    // ═════════════ Vòng sửa 2 ═════════════

    [Fact]
    public void T5_TinhSpHienThiVaToolTip_ChuaGhep_NoiTenShopeeTenDangSoVaCachGhepTay()
    {
        var gio = new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);
        var gioDia = gio.ToLocalTime().ToString("dd/MM HH:mm");
        Assert.Equal(gioDia + " · chưa ghép", ShopPrepareRow.TinhSpHienThi(false, false, null, gio, null, null, chuaGhep: true));
        Assert.Equal(gioDia, ShopPrepareRow.TinhSpHienThi(false, false, null, gio, null, null, chuaGhep: false));
        Assert.Equal("lỗi", ShopPrepareRow.TinhSpHienThi(false, false, "x", gio, null, null, chuaGhep: true));        // lỗi vẫn thắng
        Assert.Equal("—", ShopPrepareRow.TinhSpHienThi(false, false, null, null, null, null, chuaGhep: true));          // chưa đồng bộ lần nào thì không có gì để "chưa ghép"

        var tip = ShopPrepareRow.TinhSpToolTip(false, null, gio, true, "Tên Shopee Lạ", "nhãn đăng nhập \"alina99.store\"", "777", "alina99.store")!;
        Assert.Contains("CHƯA GHÉP", tip);
        Assert.Contains("\"Tên Shopee Lạ\"", tip);                      // tên Shopee trả về
        Assert.Contains("nhãn đăng nhập \"alina99.store\"", tip);       // tên đang so
        Assert.Contains("Product Man", tip);                            // cách ghép tay
        Assert.Contains("777", tip);
        Assert.DoesNotContain("CHƯA GHÉP", ShopPrepareRow.TinhSpToolTip(false, null, gio, false, "Tên Shopee Lạ", null, "777", "x")!);
    }

    [StaFact]
    public void T5_Cot_DaDongBoTenKhongKhop_ChuaGhep_HetKhiHubBaoDaGhepHoacTenKhop()
    {
        using var temp = new TempDatabase();
        var (sv, vm, id) = Dung(temp);
        var moc = DateTime.UtcNow;

        sv.Results.GhiDongBoSpThanhCong(id, LoginA, "777", moc, null, tenKhop: false, tenShopInfo: "Tên Shopee Lạ");
        sv.Results.GhiDongBoSpThanhCong(id, LoginB, "888", moc, null, tenKhop: true, tenShopInfo: "Shop 9X");
        sv.RaiseShopSpSyncChanged(id, LoginA, false);

        var a = vm.ResultRows.Single(r => r.ShopLogin == LoginA);
        var b = vm.ResultRows.Single(r => r.ShopLogin == LoginB);
        Assert.True(a.SpChuaGhep);
        Assert.EndsWith("· chưa ghép", a.SpHienThi);
        Assert.Contains("Tên Shopee Lạ", a.SpToolTip);
        Assert.Contains(LoginA, a.SpToolTip);
        Assert.True(b.SpChuaGhep);                                      // U3: tên KHỚP mà chưa ghép được vẫn là "chưa ghép" (bản T5 giấu ca này)
        Assert.EndsWith("· chưa ghép", b.SpHienThi);
        Assert.Contains("dù tên khớp", b.SpToolTip);                    // tooltip nói lý do KHÁC (tên khớp): Hub chưa có / trùng dòng / shop khác giữ + tự thử lại 24 giờ
        Assert.Contains("24 giờ", b.SpToolTip);
        Assert.DoesNotContain("không khớp tên đăng nhập", b.SpToolTip);

        sv.Results.DatDaTuGhep(id, LoginA);                             // Hub báo đã ghép (người dùng ghép tay) ⇒ cờ
        sv.Results.DatDaTuGhep(id, LoginB);
        sv.RaiseShopSpSyncChanged(id, LoginA, false);
        a = vm.ResultRows.Single(r => r.ShopLogin == LoginA);
        b = vm.ResultRows.Single(r => r.ShopLogin == LoginB);
        Assert.False(a.SpChuaGhep);
        Assert.False(b.SpChuaGhep);
        Assert.DoesNotContain("chưa ghép", a.SpHienThi);
        Assert.DoesNotContain("chưa ghép", b.SpHienThi);
    }

    [Fact]
    public void U3_ToolTipChuaGhep_TheoLyDo_TenKhopHayKhong_VaChuaDongBoThiKhongNoi()
    {
        var gio = new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);
        var khop = ShopPrepareRow.TinhSpToolTip(false, null, gio, true, "Shop A", "nhãn", "777", "alina99.store", tenKhop: true)!;
        Assert.Contains("dù tên khớp", khop);
        Assert.Contains("Hub chưa có shop check đơn này", khop);
        Assert.Contains("trùng nhiều dòng", khop);
        Assert.Contains("shop bán khác đang giữ", khop);
        Assert.Contains("24 giờ", khop);
        Assert.Contains("Product Man", khop);
        var khongKhop = ShopPrepareRow.TinhSpToolTip(false, null, gio, true, "Shop A", "nhãn đăng nhập \"x\"", "777", "alina99.store", tenKhop: false)!;
        Assert.Contains("không khớp tên đăng nhập", khongKhop);
        Assert.DoesNotContain("dù tên khớp", khongKhop);
    }

    [StaFact]
    public async System.Threading.Tasks.Task T9_QuenShop_TaiKhoanKhongCoShopId_VanDonSp_VaNhacBoGhepNgayTrenUi()
    {
        using var temp = new TempDatabase();
        var sv = new AppServices(temp.Path);
        sv.Accounts.Insert(new Account { Email = "q@mail.com", Password = "p", KieuDangNhap = KieuDangNhap.VaoThang });
        var id = sv.Accounts.GetAll().Single().Id;
        sv.Results.GhiDongBoSpThanhCong(id, "q@mail.com", "111", DateTime.UtcNow, null, tenKhop: true, tenShopInfo: "Shop cũ");
        sv.Results.DatDaTuGhep(id, "q@mail.com");
        Assert.Null(sv.Results.GetShopIdCuaTaiKhoan(id));               // KHÔNG có shop_id — bản trước thoát sớm ("chưa lưu shop nào") và để sp_* của shop cũ nằm đó
        var vm = new AccountsViewModel(sv);
        vm.SelectedRow = vm.Accounts.First();
        Assert.True(vm.CoTheQuenShop);
        string? cau = null;
        vm.XacNhanQuenShop = msg => { cau = msg; return System.Threading.Tasks.Task.FromResult(true); };

        await vm.QuenShopDaLuuCommand.ExecuteAsync(null);

        Assert.NotNull(cau);
        Assert.Contains("Bỏ ghép", cau);                                // câu nhắc ngay trong hộp xác nhận
        var d = sv.Results.GetDongBoSp(id, "q@mail.com")!;
        Assert.Null(d.SpShopId);
        Assert.False(d.SpDaTuGhep);
        Assert.Null(d.SpShopTen);
        Assert.Null(d.SpSyncAt);
        Assert.Contains("Bỏ ghép", vm.BusyStatus);                      // và trên dòng trạng thái
    }

    [StaFact]
    public async System.Threading.Tasks.Task T9_QuenShop_KhongConGiDeDon_ThoatSomNhuCu()
    {
        using var temp = new TempDatabase();
        var sv = new AppServices(temp.Path);
        sv.Accounts.Insert(new Account { Email = "q2@mail.com", Password = "p", KieuDangNhap = KieuDangNhap.VaoThang });
        var vm = new AccountsViewModel(sv);
        vm.SelectedRow = vm.Accounts.First();
        var daHoi = 0;
        vm.XacNhanQuenShop = msg => { daHoi++; return System.Threading.Tasks.Task.FromResult(true); };

        await vm.QuenShopDaLuuCommand.ExecuteAsync(null);

        Assert.Equal(0, daHoi);                                         // không shop_id, không dấu vết sp_* ⇒ không hỏi, không làm gì
        Assert.Contains("chưa lưu shop nào", vm.BusyStatus);
    }
}
