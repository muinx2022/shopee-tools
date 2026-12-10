using System.Reflection;
using Shopee.ProductMan.XemLane;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>
/// "Mở shop" ở host làn Xem của Product Man (chuyển từ <c>MoShopVmTests</c>; SQLite tạm; <b>KHÔNG Brave</b>: thân việc thật <c>OrdersBridgeSession.MoShopAsync</c> được thay bằng <see cref="ThanGia"/>):
/// <c>query</c> / <c>open</c> — tìm tài khoản (S1), CHỈ khung xem đang mở dở → <c>busy</c>, open chạy trên hồ sơ riêng và KHÔNG đóng cửa sổ khi xong, mọi lối ra ra ĐÚNG MỘT kết quả.
/// Các test "lát cắt chính / Flash / phiên check đơn đang chạy không chặn Mở shop" bỏ: làn Xem nay ở project riêng, không có đường nào chạm ngăn chính của check đơn (xem CLAUDE.md của XemLane).
/// Phần kết cục khung lát cắt chính (<c>KetCuc_*</c>) ở lại <c>XuLyDonShopee.Tests/KetCucLatCatTests</c>.
/// </summary>
public class MoShopHostTests
{
    /// <summary>Mỏng trên <see cref="XemRig"/>: giữ tên thành viên của rig cũ (Vm = host).</summary>
    private sealed class Rig : IDisposable
    {
        public XemRig R { get; } = new();
        public XemLaneHost Vm => R.Host;
        public DichVuGia Services => R.Svc;

        public long ThemTaiKhoan(string email, KieuDangNhap kieu = KieuDangNhap.Subaccount) => R.ThemTaiKhoan(email, kieu);

        public void Chon(long id) => R.Chon(id);

        /// <summary>Gắn shop_id (<c>account_shops.shop_id</c>) cho một tài khoản.</summary>
        public void GanShopId(long accountId, string shopLogin, string shopId)
            => Services.Results.UpsertShops(accountId, [new ShopListItem(shopId, "Tên " + shopLogin, shopLogin)], ghiShopId: true);

        public void GanSpShopId(long accountId, string shopLogin, string spShopId)
        {
            Services.Results.UpsertShops(accountId, [new ShopListItem("", "Tên " + shopLogin, shopLogin)], ghiShopId: false);
            Assert.True(Services.Results.GhiSpShopId(accountId, shopLogin, spShopId));   // cùng hàm ghi mà vòng tự động dùng
        }

        public void Dispose() => R.Dispose();
    }

    /// <summary>Tắt sự kiện thoát của tiến trình cửa sổ giả (nổ trên thread-pool trong test, đua với Rig.Dispose).</summary>
    private static void TatSuKienThoat(XemLaneHost vm)
    {
        var f = typeof(XemLaneHost).GetField("_xemCuaSo", BindingFlags.Instance | BindingFlags.NonPublic)!;
        if (f.GetValue(vm) is System.Diagnostics.Process p) { try { p.EnableRaisingEvents = false; } catch { } }
    }

    private static void DatCo(XemLaneHost vm, string ten, bool v)
    {
        var f = typeof(XemLaneHost).GetField(ten, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(f);
        f!.SetValue(vm, v);
    }

    private static readonly MoShopYeuCau Yc = new("open", 123, "sub.a", "Shop A");
    private static MoShopYeuCau Hoi(long id = 123, string? user = "sub.a") => new("query", id, user, null);

    // ═════════════ 2. query ═════════════

    [StaFact]
    public void Query_KhongThayTaiKhoan_NotFound_AmbiguousVaWrongShop_KhongKemCo()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");

        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("not-found", kq.Code); Assert.False(kq.Ok);
        Assert.Null(kq.Entry); Assert.Null(kq.Account);

        rig.GanShopId(a, "a", "123"); rig.GanShopId(b, "b", "123");
        Assert.Equal("ambiguous", rig.Vm.HoiMoShop(Hoi()).Code);

        // wrong-shop: nhãn khớp theo tên nhưng dòng đã mang shop_id khác
        rig.GanShopId(a, "sub.x", "777");
        var sai = rig.Vm.HoiMoShop(Hoi(id: 456, user: "sub.x"));
        Assert.Equal("wrong-shop", sai.Code);
    }

    [StaFact]
    public void Query_Ok_KemEntryAccount_VaHaiCoTheoTrangThaiMay()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("shop.rieng@mail.com", KieuDangNhap.VaoThang);
        rig.GanShopId(id, "shop.rieng@mail.com", "123");

        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.True(kq.Ok);
        Assert.Equal("ok", kq.Code);
        Assert.Equal("truc-tiep", kq.Entry);
        Assert.Equal("shop.rieng@mail.com", kq.Account);
        Assert.False(kq.StopsCheck);
        Assert.False(kq.ClosesWindow);
    }

    // ═════════════ 3. open ═════════════

    private sealed class ThanGia
    {
        public int SoLan;
        public OrdersLoginParams? Login;
        public long IdShop;
        public string? Nhan;
        public Action<string>? TienDo;
        public Func<OrdersBridgeSession, CancellationToken, Task<KetQuaMoShop>> Chay { get; set; } =
            (_, _) => Task.FromResult(new KetQuaMoShop("ok", "đã mở"));

        public void Gan(XemLaneHost vm) => vm.ThanMoShop = async (phien, login, id, nhan, td, ct) =>
        {
            SoLan++; Login = login; IdShop = id; Nhan = nhan; TienDo = td;
            return await Chay(phien, ct);
        };
    }

    private static long TaiKhoanSubacc(Rig rig, string email = "sub.a@mail.com", string login = "shop1")
    {
        var id = rig.ThemTaiKhoan(email);
        rig.GanSpShopId(id, login, "123");
        return id;
    }

    [StaFact]
    public async Task Open_ThanhCong_KhongDungPhien_KhongXinKhoa_CuaSoOLai_WindowOpenTrue()
    {
        using var cuaSoMoi = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        var than = new ThanGia
        {
            Chay = (phien, _) => { phien.Process = cuaSoMoi.TienTrinh; return Task.FromResult(new KetQuaMoShop("ok", "Đã mở đúng shop")); },
        };
        than.Gan(rig.Vm);
        var tienDo = new List<string>();

        var kq = await rig.Vm.MoMoShopAsync(Yc, tienDo.Add, default);
        TatSuKienThoat(rig.Vm);

        Assert.Equal(new MoShopTraLoi(true, "ok", "Đã mở đúng shop", "subacc", "sub.a@mail.com", false, false, WindowOpen: true), kq);
        Assert.Equal(1, than.SoLan);
        Assert.Equal(123, than.IdShop);
        Assert.Equal("shop1", than.Nhan);                                   // nhãn khớp ở S1 cho đường lui theo login
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo, "mở shop xong phải ĐỂ cửa sổ xem lại cho người dùng");
        Assert.False(rig.Vm.DangMoHoSoXem);
        than.TienDo!("tiến độ thử");                                        // đúng callback client truyền vào
        Assert.Equal(new[] { "tiến độ thử" }, tienDo);

        rig.Vm.DongListShop();
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(cuaSoMoi.TienTrinh.WaitForExit(3000));
    }

    [StaFact]
    public async Task MoTrangSp_ChiMoLenCuaSoXem_KhiSong_Ranh_VaDungShop()
    {
        const string url = "https://banhang.shopee.vn/portal/product/1119166713";
        using var cuaSoMoi = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSoMoi.TienTrinh; return Task.FromResult(new KetQuaMoShop("ok", "Đã mở đúng shop")); } }.Gan(rig.Vm);
        var phong = new List<IReadOnlyList<string>>();
        rig.Vm.PhongLenhMoTrang = (args, _) => { phong.Add(args); return true; };

        // Chưa có cửa sổ Xem → không mở, dự phòng ở Product Man.
        Assert.Contains("chưa mở", rig.Vm.LyDoKhongMoTrang(url, 123));
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 123));

        await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);   // "Mở shop" của shop 123 xong, cửa sổ ở lại
        TatSuKienThoat(rig.Vm);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);

        // Khớp shop + rảnh → mở lên cửa sổ Xem.
        Assert.Null(rig.Vm.LyDoKhongMoTrang(url, 123));
        Assert.True(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 123));
        var lenh = Assert.Single(phong);
        Assert.Equal(url, lenh[1]);
        Assert.StartsWith("--user-data-dir=", lenh[0]);

        // Shop khác (Product Man đang xem SP của shop 456) → KHÔNG đẩy sang cửa sổ đang ở shop 123.
        Assert.Contains("shop khác", rig.Vm.LyDoKhongMoTrang(url, 456));
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 456));
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 0));
        Assert.Single(phong);

        // Đang bận (một lượt Mở shop / Mở list shop chưa xong) → không đụng cửa sổ.
        DatCo(rig.Vm, "_xemDangMo", true);
        Assert.Contains("bận", rig.Vm.LyDoKhongMoTrang(url, 123));
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 123));
        DatCo(rig.Vm, "_xemDangMo", false);
        Assert.Single(phong);

        // Link lạ không bao giờ đi qua.
        Assert.NotNull(rig.Vm.LyDoKhongMoTrang("file:///C:/x.exe", 123));

        // Cửa sổ đóng → quay về dự phòng.
        rig.Vm.DongListShop();
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 123));
        Assert.Single(phong);
    }

    [StaFact]
    public async Task Open_DongCuaSoXemCuTruoc_CuaSoCuBiThay_Khi_ClosesWindowLaTrue()
    {
        using var cuaSoCu = new CuaSoGia();
        using var cuaSoMoi = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        var than1 = new ThanGia { Chay = (phien, _) => { phien.Process = cuaSoCu.TienTrinh; return Task.FromResult(new KetQuaMoShop("ok", "ok")); } };
        than1.Gan(rig.Vm);
        await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);

        bool? cuHetSongTrongThan = null;
        var than = new ThanGia
        {
            Chay = (phien, _) =>
            {
                cuHetSongTrongThan = cuaSoCu.TienTrinh.WaitForExit(3000);   // true = đã thoát
                phien.Process = cuaSoMoi.TienTrinh;
                return Task.FromResult(new KetQuaMoShop("ok", "ok"));
            },
        };
        than.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        Assert.True(kq.ClosesWindow);
        Assert.True(cuHetSongTrongThan, "cửa sổ xem cũ phải bị đóng TRƯỚC khi thân lệnh chạy (không hai Chromium một hồ sơ)");
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);     // và cửa sổ MỚI ở lại
    }

    [StaFact]
    public async Task Open_PendingRunVaRunning_Null_KhongNoiCauHenGio_DuCoLuotHoanVaPhienChay()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        new ThanGia().Gan(rig.Vm);

        var hoi = rig.Vm.HoiMoShop(Hoi());
        Assert.Null(hoi.PendingRun);
        Assert.Null(hoi.Running);
        Assert.False(hoi.StopsCheck);
        Assert.DoesNotContain("hẹn", hoi.Message);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Null(kq.PendingRun);
        Assert.Null(kq.Running);
        Assert.False(kq.StopsCheck);
        Assert.DoesNotContain("hẹn", kq.Message);
        Assert.DoesNotContain("tạm dừng", kq.Message);
    }

    [StaFact]
    public async Task Open_ShopIdCuaTaiKhoanVaoThangChuaLuu_EpBangShopYeuCau_DaLuuThiGiuNguyen()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("shop.rieng@mail.com", KieuDangNhap.VaoThang);
        rig.GanSpShopId(id, "shop.rieng@mail.com", "123");     // S1 bậc (b): có sp_shop_id nhưng account_shops.shop_id CHƯA lưu
        var than = new ThanGia(); than.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("truc-tiep", kq.Entry);
        Assert.Equal(KieuDangNhap.VaoThang, than.Login!.KieuDangNhap);
        // chưa lưu shop_id ⇒ ép bằng shop được yêu cầu: shop đăng nhập khác sẽ bị phiên TỪ CHỐI trước khi ghi DB (không ghim nhầm shop sai làm shop của tài khoản)
        Assert.Equal("123", than.Login.ShopIdDaLuu);
        Assert.Null(rig.Services.Results.GetShopIdCuaTaiKhoan(id));   // và bản thân việc mở KHÔNG tự ghi shop_id

        // đã lưu shop_id ⇒ dùng đúng cái đã lưu (không ép)
        using var rig2 = new Rig();
        var id2 = rig2.ThemTaiKhoan("shop.rieng2@mail.com", KieuDangNhap.VaoThang);
        rig2.GanShopId(id2, "shop.rieng2@mail.com", "123");
        var than2 = new ThanGia(); than2.Gan(rig2.Vm);
        await rig2.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("123", than2.Login!.ShopIdDaLuu);

        // subaccount không bao giờ có ShopIdDaLuu
        using var rig3 = new Rig();
        TaiKhoanSubacc(rig3);
        var than3 = new ThanGia(); than3.Gan(rig3.Vm);
        await rig3.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Null(than3.Login!.ShopIdDaLuu);
    }

    [StaTheory]
    [InlineData("ok", true)]
    [InlineData("opened-unverified", true)]
    [InlineData("highlighted", true)]
    [InlineData("at-picker", false)]
    [InlineData("wrong-shop", false)]
    [InlineData("captcha", false)]
    [InlineData("need-login", false)]
    [InlineData("error", false)]
    public async Task Open_MoiCodeCuaThan_RaDungMotKetQua_OkTheoCode(string code, bool ok)
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        var than = new ThanGia { Chay = (_, _) => Task.FromResult(new KetQuaMoShop(code, "msg " + code)) };
        than.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.Equal(code, kq.Code);
        Assert.Equal(ok, kq.Ok);
        Assert.Equal("msg " + code, kq.Message);
        Assert.Equal("subacc", kq.Entry);
        Assert.Equal("sub.a@mail.com", kq.Account);
    }

    [StaFact]
    public async Task Open_ThanHuy_Cancelled_ThanNem_Error_MoiLoiRaMotKetQua()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        var than = new ThanGia { Chay = (_, _) => throw new OperationCanceledException() };
        than.Gan(rig.Vm);
        var huy = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("cancelled", huy.Code);
        Assert.False(huy.Ok);
        Assert.Equal("subacc", huy.Entry);

        than.Chay = (_, _) => throw new InvalidOperationException("nổ giữa chừng");
        var loi = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("error", loi.Code);
        Assert.Contains("nổ giữa chừng", loi.Message);

        // sau cả hai lối ra khung đã sạch: lượt sau chạy được
        than.Chay = (_, _) => Task.FromResult(new KetQuaMoShop("ok", "ổn"));
        Assert.Equal("ok", (await rig.Vm.MoMoShopAsync(Yc, _ => { }, default)).Code);
    }

    [StaFact]
    public async Task Open_ThuHai_Busy_TrongKhiLuotMotConChay_RoiLuotMotXongBinhThuong()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        var cho = new TaskCompletionSource<KetQuaMoShop>(TaskCreationOptions.RunContinuationsAsynchronously);
        var than = new ThanGia { Chay = (_, _) => cho.Task };
        than.Gan(rig.Vm);

        var luotMot = rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.False(luotMot.IsCompleted);
        Assert.True(rig.Vm.DangMoHoSoXem);

        var luotHai = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);   // KHÔNG chờ lượt một
        Assert.Equal("busy", luotHai.Code);
        Assert.Contains("Mở shop", luotHai.Message);     // nói ĐÚNG việc đang mở dở (chính lượt mở shop)
        Assert.Equal(1, than.SoLan);                      // thân lệnh KHÔNG chạy lần hai

        cho.SetResult(new KetQuaMoShop("ok", "xong lượt một"));
        var kq1 = await luotMot;
        Assert.Equal("ok", kq1.Code);
        Assert.Equal("xong lượt một", kq1.Message);
    }

    [StaFact]
    public async Task BoXuLyMoShop_CongPublicChoServerPipe_DiQuaCaHoiVaMo()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        new ThanGia().Gan(rig.Vm);
        IMoShopXuLy xl = rig.Vm;

        var h = await xl.HoiAsync(Hoi(), default);
        Assert.Equal("ok", h.Code);
        var m = await xl.MoAsync(Yc, _ => { }, default);
        Assert.Equal("ok", m.Code);
        Assert.Equal("đã mở", m.Message);
    }

    // ═════════════ 4. gộp kết cục ═════════════

    [Fact]
    public void GhepKetQua_MaTranMoiKieuKetCuc()
    {
        static MoShopTraLoi G(KieuKetCuc k, string? td = null, MoShopTraLoi? than = null)
            => XemLaneHost.GhepKetQuaMoShop(new KetCuc(k, td), than, "subacc", "acc", true, true);

        var tuThan = MoShopTraLoi.Tao("highlighted", "tô sáng", "subacc", "acc", true, true);
        Assert.Same(tuThan, G(KieuKetCuc.HoanTat, "x", tuThan));
        Assert.Equal("error", G(KieuKetCuc.HoanTat).Code);                    // hoàn tất mà thân không có kết quả: không im, báo lỗi
        Assert.Equal("busy", G(KieuKetCuc.DangBan, "KM của Shop").Code);
        Assert.Contains("KM của Shop", G(KieuKetCuc.DangBan, "KM của Shop").Message);
        Assert.Equal("cancelled", G(KieuKetCuc.BiHuy).Code);
        Assert.Equal("error", G(KieuKetCuc.Loi, "nổ").Code);
        Assert.Equal("error", G(KieuKetCuc.BiChanTinhNang, "chặn").Code);
        Assert.Equal("error", G(KieuKetCuc.KhongCoTaiKhoan).Code);
        // kể cả khi thân đã có kết quả, kết cục KHÔNG phải HoanTat (huỷ/lỗi) thì kết quả thân bị bỏ — huỷ thắng
        Assert.Equal("cancelled", G(KieuKetCuc.BiHuy, null, tuThan).Code);
    }

    // ═════════════ 5. kho: LayShopChoMoShop ═════════════

    [StaFact]
    public void LayShopChoMoShop_DocDuCotVaBoDongMoCoi()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("thang@mail.com", KieuDangNhap.VaoThang);
        var b = rig.ThemTaiKhoan("sub@mail.com");
        rig.GanShopId(a, "thang@mail.com", " 123 ");
        rig.GanSpShopId(b, "shop.b", "456");
        rig.Services.Results.UpsertShops(999, [new ShopListItem("5", "Mồ côi", "mo.coi")], ghiShopId: true);   // tài khoản 999 không tồn tại

        var ds = rig.Services.Results.LayShopChoMoShop();

        Assert.DoesNotContain(ds, d => d.ShopLogin == "mo.coi");
        var da = ds.Single(d => d.AccountId == a);
        Assert.Equal(new ShopTaiKhoanMoShop(a, "thang@mail.com", KieuDangNhap.VaoThang, "thang@mail.com", "123", null), da);   // id được cắt khoảng trắng
        var db = ds.Single(d => d.AccountId == b);
        Assert.Equal(KieuDangNhap.Subaccount, db.Kieu);
        Assert.Null(db.ShopId);
        Assert.Equal("456", db.SpShopId);
    }

    [StaFact]
    public async Task N5_Open_KhongDienPendingRunVaRunning_Null()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        new ThanGia().Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.Null(kq.PendingRun);
        Assert.Null(kq.Running);
    }

    [StaFact]
    public async Task Z3_Open_KhongConCuaSoSauLuot_WindowOpenFalse_StopsCheckFalse()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        new ThanGia().Gan(rig.Vm);                              // thân không để lại cửa sổ nào

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.False(kq.WindowOpen);
        Assert.False(kq.StopsCheck);
    }

    [StaFact]
    public async Task Z3_Open_ConCuaSoSauLuot_WindowOpenTrue_StopsCheckVanFalse()
    {
        using var cuaSo = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSo.TienTrinh; return Task.FromResult(new KetQuaMoShop("highlighted", "đã tô sáng", CuaSoConMo: true)); } }.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(kq.WindowOpen);
        Assert.False(kq.StopsCheck, "stopsCheck luôn false từ 2026-12");
        Assert.False(kq.ClosesWindow, "closesWindow vẫn nghĩa cũ: lượt này có đóng một cửa sổ CŨ không");
    }

    [Fact]
    public void Z3_ChotCuaSoSauLuot_Pure()
    {
        var goc = MoShopTraLoi.Tao("ok", "m", "subacc", "a", stopsCheck: true, closesWindow: true);
        Assert.Equal(new MoShopTraLoi(true, "ok", "m", "subacc", "a", true, true, true), XemLaneHost.ChotCuaSoSauLuot(goc, true));
        var het = XemLaneHost.ChotCuaSoSauLuot(goc, false);
        Assert.False(het.WindowOpen);
        Assert.False(het.StopsCheck);
        Assert.True(het.ClosesWindow);                          // không đụng cờ closesWindow
        Assert.False(XemLaneHost.ChotCuaSoSauLuot(MoShopTraLoi.Tao("busy", "m"), true).StopsCheck);   // vốn không dừng thì không tự bật
    }


    // ═════════════ Mở shop không còn đụng check đơn: không có câu hẹn / nhắc dừng ═════════════

    [StaFact]
    public async Task Open_KetQua_KhongCoCauNhacCheckDonTamDung_KhiCaptchaCuaSoOLai()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        using var cuaSoThat = new CuaSoGia();
        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSoThat.TienTrinh; return Task.FromResult(new KetQuaMoShop("captcha", "Shopee hiện captcha", CuaSoConMo: true)); } }.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        Assert.Equal("captcha", kq.Code);
        Assert.Equal("Shopee hiện captcha", kq.Message);      // nguyên văn của thân — không nối câu nhắc nào
        Assert.False(kq.StopsCheck);
        Assert.True(kq.WindowOpen);
    }
}
