using Shopee.Upload.Services;
using System.Reflection;
using Shopee.ProductMan.XemLane;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>
/// <b>Cửa sổ XEM của Product Man</b> (chuyển từ <c>CuaSoHoSoXemTests</c> của check đơn): "Mở list shop" / "Mở shop" chạy ở khung <c>MoTrenHoSoXemAsync</c> — ngăn trạng thái RIÊNG, không mượn hồ sơ chính,
/// không xin khoá, không dừng phiên nào. Host thật trên <see cref="DichVuGia"/> (SQLite tạm), phiên cầu nối GIẢ (thân việc rót), cửa sổ giả là tiến trình <c>ping</c> rẻ. KHÔNG Brave.
/// Các test G_/H1_ cũ (check đơn Stop/Dừng đã chọn/Dừng tất cả/Hub stop-all đóng Xem) đã VIẾT LẠI sang luật mới ở <c>XuLyDonShopee.Tests/CheckDonKhongDungCuaSoXemTests</c>.
/// </summary>
public class XemLaneHostTests
{
    // ═════════════ A: hồ sơ / làn / callback lưới Shops ═════════════

    [StaFact]
    public async Task A_MoListShop_PhienDungHoSoXemVaLanXem_DoShopVaoLuoi_KhongDungGiCuaCheckDon()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");

        await rig.MoXemAsync(id);

        var hoSo = Assert.Single(rig.HoSoDuocThan);
        Assert.EndsWith(Path.Combine("profiles", "xem", $"{id}-brave"), hoSo);
        // Công thức hồ sơ Xem GIỮ NGUYÊN: BrowserProfilePaths.ForAccountXem(dirname(Database.Path), id, kind) — lệch là mất cookie.
        Assert.Equal(BrowserProfilePaths.ForAccountXem(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo), hoSo);
        Assert.NotEqual(BrowserProfilePaths.ForAccount(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo), hoSo);
        Assert.Same(LanCauNoi.Xem, Assert.Single(rig.LanDuocThan));
        // Callback lưới Shops / Hub: đọc xong picker ⇒ OnShopListRead của dịch vụ được gọi ĐÚNG MỘT lần với tài khoản + shop.
        var doc = Assert.Single(rig.Svc.DocShop);
        Assert.Equal(id, doc.AccountId);
        Assert.Equal("shop.mot", Assert.Single(doc.Shops).LoginName);
        Assert.Contains(rig.Svc.Results.GetShops(id), s => s.ShopLogin == "shop.mot");
    }

    [StaFact]
    public async Task A_CallbackSoSpVaCauHinhHub_NoiDungDichVu()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Svc.CauHinhHub = new HubExtensionConfig("http://hub.local", "tok");
        HubExtensionConfig? hub = null;
        rig.Host.ThanMoListShop = (phien, _, _) =>
        {
            // Đúng như bước đọc số SP thật: phiên bắn onProductCountRead; extension Product Man xin cấu hình Hub qua layCauHinhHub.
            var f = BindingFlags.Instance | BindingFlags.NonPublic;
            var flow = typeof(OrdersBridgeSession).GetField("_flow", f)!.GetValue(phien)!;
            var dem = (Action<string, int?, int?>)flow.GetType().GetField("_onProductCountRead", f)!.GetValue(flow)!;
            dem("shop.mot", 12, 1000);
            var lay = (Func<HubExtensionConfig?>)typeof(OrdersBridgeSession).GetField("_layCauHinhHub", f)!.GetValue(phien)!;
            hub = lay();
            return Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null));
        };

        await rig.Host.MoListShopChoTaiKhoanAsync(id, null);

        Assert.Equal((id, "shop.mot", (int?)12, (int?)1000), Assert.Single(rig.Svc.DemSp));
        Assert.Equal("tok", hub?.Token);
        Assert.Equal(1, rig.Svc.SoLanHoiHub);
    }

    [StaFact]
    public async Task A_NhatKyVaoPhiaProductMan_KhongCoDuongNaoSangActivityLogCheckDon()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        string? trangThai = null;
        rig.Host.TrangThaiDoi += t => trangThai = t;

        await rig.MoXemAsync(id);

        Assert.True(rig.NhatCoChua("a@mail.com", "Mở list shop"));
        Assert.Contains("Mở list shop OK", trangThai);
        Assert.Contains("Mở list shop OK", rig.Host.TrangThai);
    }

    [StaFact]
    public async Task Dong_GiuaLucPhong_BraveVuaPhongXongBiGiet_KhongNhanLamCuaSoXem()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cs = rig.TaoCuaSo();
        var vaoThan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choDong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanMoListShop = async (phien, _, _) =>
        {
            vaoThan.SetResult();
            await choDong.Task;
            phien.Process = cs.TienTrinh;   // Brave phóng xong SAU khi người dùng đã bấm Đóng
            throw new OperationCanceledException();
        };

        var luot = rig.Host.MoListShopChoTaiKhoanAsync(a, null);
        await vaoThan.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(cs.Song);
        rig.Host.DongListShop();     // huỷ token của lượt đang phóng
        choDong.SetResult();
        await luot;

        await XemRig.ChoAsync(() => !cs.Song);
        Assert.False(rig.Host.CuaSoHoSoXemDangMo);
        Assert.Null(rig.Host.TaiKhoanCuaSoHoSoXem);
        Assert.False(rig.Host.DangMoHoSoXem);
    }

    // ═════════════ thoát app: host đóng Brave làn Xem ═════════════

    [StaFact]
    public void Dispose_HostChuaTungMoCuaSoXem_KhongDonGocTam()
    {
        using var rig = new XemRig();
        rig.ThemTaiKhoan("a@mail.com");

        rig.Host.Dispose();
        Thread.Sleep(200);   // dọn là việc nền: cho nó cơ hội chạy nếu (sai) được lên lịch

        Assert.Equal(0, rig.SoLanDonTam);
    }

    [StaFact]
    public async Task Dispose_ThoatApp_GietBraveLanXem_VaDonBanChepTam()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var xem = await rig.MoXemAsync(a);
        Assert.True(xem.Song);

        rig.Host.Dispose();      // đường thoát app (Shell → DongCuaSoXemKhiThoat)

        await XemRig.ChoAsync(() => !xem.Song);
        Assert.False(rig.Host.CuaSoHoSoXemDangMo);
        Assert.Null(rig.Host.TaiKhoanCuaSoHoSoXem);
        await XemRig.ChoAsync(() => rig.SoLanDonTam > 0);
    }

    [StaFact]
    public async Task Dispose_DangMoDo_HuyLuot_KhongDeLaiCuaSo()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cho = new TaskCompletionSource<OrdersBridgeSliceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanMoListShop = async (_, _, ct) => await cho.Task.WaitAsync(ct);
        var luot = rig.Host.MoListShopChoTaiKhoanAsync(a, null);
        Assert.True(rig.Host.DangMoHoSoXem);

        rig.Host.Dispose();
        await luot.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(rig.Host.DangMoHoSoXem);
        Assert.False(rig.Host.CuaSoHoSoXemDangMo);
    }

    // ═════════════ guard hồ sơ (ICuaSoXemGuard) ═════════════

    [StaFact]
    public async Task Guard_ThuocTaiKhoan_ChiDungVoiChuCuaCuaSo_DongCuaTaiKhoanChiDongCuaChu()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        ICuaSoXemGuard guard = rig.Host;
        Assert.False(guard.ThuocTaiKhoan(a));
        var xem = await rig.MoXemAsync(a);

        Assert.True(guard.ThuocTaiKhoan(a));
        Assert.False(guard.ThuocTaiKhoan(b));

        guard.DongCuaTaiKhoan(b);                    // không phải chủ ⇒ không đóng
        Assert.True(xem.Song);
        Assert.True(guard.ThuocTaiKhoan(a));

        guard.DongCuaTaiKhoan(a);
        await XemRig.ChoAsync(() => !xem.Song);
        Assert.False(guard.ThuocTaiKhoan(a));
    }

    [StaFact]
    public async Task Guard_DangMoDo_VanTinhLaGiuHoSo_VaDongCuaTaiKhoanHuyLuot()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cho = new TaskCompletionSource<OrdersBridgeSliceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanMoListShop = async (_, _, ct) => await cho.Task.WaitAsync(ct);
        var luot = rig.Host.MoListShopChoTaiKhoanAsync(a, null);

        Assert.True(rig.Host.ThuocTaiKhoan(a));      // chưa có cửa sổ nhưng khung đang giữ hồ sơ
        rig.Host.DongCuaTaiKhoan(a);
        await luot.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(rig.Host.ThuocTaiKhoan(a));
    }

    // ═════════════ cửa sổ xem tự thoát ═════════════

    [StaFact]
    public async Task I_CuaSoXemTuThoat_NganXemTrong_BaoDoi_DonTam()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var xem = await rig.MoXemAsync(a, giuSuKienThoat: true);
        var soBaoDoi = 0;
        rig.Host.CuaSoDoi += () => Interlocked.Increment(ref soBaoDoi);

        xem.TienTrinh.Kill(entireProcessTree: true);        // người dùng bấm X

        await XemRig.ChoAsync(() => !rig.Host.CuaSoHoSoXemDangMo && rig.Host.TaiKhoanCuaSoHoSoXem is null && rig.SoLanDonTam > 0);
        Assert.False(rig.Host.DangMoHoSoXem);
        Assert.True(soBaoDoi > 0);
    }

    [StaFact]
    public async Task I_CoCuaSoListShop_PhatSuKien_KhiMoDangMoDo_KhiCuaSoSong_VaKhiNguoiDungTuDong()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        IAutoProductMan auto = rig.Host;
        var traCuu = new List<bool>();
        auto.CuaSoListShopDoi += () => { lock (traCuu) traCuu.Add(auto.CoCuaSoListShop); };
        Assert.False(auto.CoCuaSoListShop);

        var xem = await rig.MoXemAsync(a, giuSuKienThoat: true);
        Assert.True(auto.CoCuaSoListShop);                     // cửa sổ Brave đang sống
        lock (traCuu) Assert.Contains(true, traCuu);

        xem.TienTrinh.Kill(entireProcessTree: true);           // người dùng tự bấm X
        await XemRig.ChoAsync(() => !auto.CoCuaSoListShop);
        await XemRig.ChoAsync(() => { lock (traCuu) return traCuu.Count > 0 && !traCuu[^1]; });   // sự kiện cuối báo "không còn cửa sổ"
    }

    [StaFact]
    public async Task I_CoCuaSoListShop_TrueTrongLuotMoDo_VaFalseSauKhiDongListShop()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cho = new TaskCompletionSource<OrdersBridgeSliceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanMoListShop = async (_, _, ct) => await cho.Task.WaitAsync(ct);
        IAutoProductMan auto = rig.Host;
        var soBao = 0;
        auto.CuaSoListShopDoi += () => Interlocked.Increment(ref soBao);

        var luot = rig.Host.MoListShopChoTaiKhoanAsync(a, null);
        Assert.True(auto.CoCuaSoListShop);                     // mở dở (chưa có Brave) vẫn tính là có cửa sổ
        Assert.True(soBao > 0);

        auto.CloseListShop();
        try { await luot; } catch { }
        Assert.False(auto.CoCuaSoListShop);
    }

    // ═════════════ mở đúp / đổi tài khoản ═════════════

    [StaFact]
    public async Task J_MoLanHai_KhiLanMotConChay_DangBan_ThanKhongChayLanHai()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cho = new TaskCompletionSource<OrdersBridgeSliceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var soLanThan = 0;
        rig.Host.ThanMoListShop = (_, _, _) => { soLanThan++; return cho.Task; };

        var luotMot = rig.Host.MoListShopChoTaiKhoanAsync(a, null);
        Assert.True(rig.Host.DangMoHoSoXem);
        KetCuc? kc = null;
        await rig.Host.MoListShopChoTaiKhoanAsync(a, k => kc = k);     // lượt hai: từ chối

        Assert.Equal(1, soLanThan);
        Assert.Equal(KieuKetCuc.DangBan, kc!.Kieu);
        Assert.True(rig.NhatCoChua("a@mail.com", "rồi — đợi xong hoặc bấm 'Đóng list shop'"));

        cho.SetResult(new OrdersBridgeSliceResult([], null, null, false, null));
        await luotMot;
        Assert.False(rig.Host.DangMoHoSoXem);
    }

    [StaFact]
    public async Task J_MoChoTaiKhoanB_KhiCuaSoACon_CuaSoABiKill()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        var csA = await rig.MoXemAsync(a);
        Assert.Equal(a, rig.Host.TaiKhoanCuaSoHoSoXem);

        var csB = await rig.MoXemAsync(b);

        await XemRig.ChoAsync(() => !csA.Song);
        Assert.True(csB.Song);
        Assert.Equal(b, rig.Host.TaiKhoanCuaSoHoSoXem);
    }

    private const string DongDuaLenTruoc = "đưa lên trước, KHÔNG mở lại";

    [StaFact]
    public async Task J_MoListShopLai_CuaSoCuaChinhTaiKhoanCon_KhongPhongLai_DuaLenTruoc()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cs = await rig.MoXemAsync(a);
        var daFocus = new List<System.Diagnostics.Process?>();
        rig.Host.DuaCuaSoXemLenTruoc = daFocus.Add;

        await rig.Host.MoListShopChoTaiKhoanAsync(a, null);

        Assert.Single(rig.TaiKhoanDuocThan);                 // thân KHÔNG chạy lần hai
        Assert.True(cs.Song, "cửa sổ đang dùng không được bị giết");
        Assert.Same(cs.TienTrinh, Assert.Single(daFocus));
        Assert.True(rig.NhatCoChua("a@mail.com", DongDuaLenTruoc));
        Assert.Contains(DongDuaLenTruoc, rig.Host.TrangThai);
        Assert.True(rig.Host.CuaSoHoSoXemDangMo);
        Assert.Equal(a, rig.Host.TaiKhoanCuaSoHoSoXem);
        Assert.False(rig.Host.DangMoHoSoXem);
    }

    [StaFact]
    public async Task J_MoListShopChoB_KhiCuaSoACon_ThayCuaSo_KhongDuaLenTruoc()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        var csA = await rig.MoXemAsync(a);
        var soFocus = 0;
        rig.Host.DuaCuaSoXemLenTruoc = _ => soFocus++;

        var csB = await rig.MoXemAsync(b);

        await XemRig.ChoAsync(() => !csA.Song);
        Assert.True(csB.Song);
        Assert.Equal(new[] { "a@mail.com", "b@mail.com" }, rig.TaiKhoanDuocThan);
        Assert.Equal(0, soFocus);
    }

    [StaFact]
    public async Task J_MoListShopLai_CuaSoCuaDaThoat_PhongBinhThuong()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var csCu = await rig.MoXemAsync(a);
        var soFocus = 0;
        rig.Host.DuaCuaSoXemLenTruoc = _ => soFocus++;
        csCu.TienTrinh.Kill(entireProcessTree: true);
        await XemRig.ChoAsync(() => !csCu.Song);
        Assert.False(rig.Host.CuaSoHoSoXemDangMo);

        var csMoi = await rig.MoXemAsync(a);

        Assert.Equal(2, rig.TaiKhoanDuocThan.Count);
        Assert.True(csMoi.Song);
        Assert.Equal(0, soFocus);
    }

    [StaFact]
    public async Task J_MoShop_KhiCuaSoCuaChinhTaiKhoanCon_VanThayCuaSo_KhongDuaLenTruoc()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var csCu = await rig.MoXemAsync(a);
        var soFocus = 0;
        rig.Host.DuaCuaSoXemLenTruoc = _ => soFocus++;
        var csMoi = rig.TaoCuaSo();
        var soLanThan = 0;

        // Đúng đường của "Mở shop" (Product Man): khung KHÔNG bật dungLaiCuaSoCungTaiKhoan ⇒ phải phóng mới để điều hướng tới đúng shop.
        await rig.Host.MoTrenHoSoXemAsync("Mở shop", "bd", "đang", (phien, _, _) =>
        {
            soLanThan++;
            phien.Process = csMoi.TienTrinh;
            return Task.FromResult(KetLuan.Chung("xong"));
        }, accountIdChiDinh: a);

        Assert.Equal(1, soLanThan);
        await XemRig.ChoAsync(() => !csCu.Song);
        Assert.True(csMoi.Song);
        Assert.Equal(0, soFocus);
    }

    // ═════════════ báo đổi trạng thái ═════════════

    [StaFact]
    public async Task L_CuaSoDoi_BaoTrongMotLuotKhungMoi_VaDongListShopHuyLuot()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cho = new TaskCompletionSource<OrdersBridgeSliceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanMoListShop = async (_, _, ct) => await cho.Task.WaitAsync(ct);   // như thân thật: tôn trọng token
        var soBao = 0;
        rig.Host.CuaSoDoi += () => Interlocked.Increment(ref soBao);

        var luot = rig.Host.MoListShopChoTaiKhoanAsync(a, null);
        Assert.True(rig.Host.DangMoHoSoXem);
        Assert.True(soBao > 0);

        rig.Host.DongListShop();           // đóng giữa chừng ⇒ huỷ lượt xem
        try { await luot; } catch { }
        Assert.False(rig.Host.DangMoHoSoXem);
    }

    // ═════════════ khung: không xin khoá, lỗi không phá khung ═════════════

    [StaFact]
    public async Task Khung_ThanHuyHoacNem_LuotSauChayDuoc_VaDonTamDuocLenLich()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(a);
        rig.Host.ThanMoListShop = (_, _, _) => throw new InvalidOperationException("nổ");
        await rig.Host.MoListShopChoTaiKhoanAsync(null, null);
        Assert.True(rig.NhatCoChua("a@mail.com", "Lỗi mở list shop: nổ"));
        Assert.False(rig.Host.DangMoHoSoXem);

        rig.Host.ThanMoListShop = (_, _, _) => throw new OperationCanceledException();
        await rig.Host.MoListShopChoTaiKhoanAsync(null, null);
        Assert.True(rig.NhatCoChua("a@mail.com", "Đã hủy mở list shop"));

        rig.RotThan(null);
        await rig.Host.MoListShopChoTaiKhoanAsync(null, null);
        Assert.Single(rig.TaiKhoanDuocThan);
        await XemRig.ChoAsync(() => rig.SoLanDonTam > 0);
    }

    [StaFact]
    public async Task Khung_TaiKhoanMacDinhLaGoiYChoOChon_ChiDinhThiUuTienChiDinh()
    {
        using var rig = new XemRig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        rig.Chon(a);
        rig.RotThan(null);

        await rig.Host.MoListShopChoTaiKhoanAsync(null, null);      // không chỉ định ⇒ mặc định (A)
        await rig.Host.MoListShopChoTaiKhoanAsync(b, null);         // chỉ định ⇒ B

        Assert.Equal(new[] { "a@mail.com", "b@mail.com" }, rig.TaiKhoanDuocThan);
        Assert.Equal(a, rig.Host.DefaultAccountId);
    }

    [StaFact]
    public async Task Khung_TaiKhoanDaXoa_TuChoi_KhongMoGi()
    {
        using var rig = new XemRig();
        rig.RotThan(null);
        KetCuc? kc = null;

        await rig.Host.MoListShopChoTaiKhoanAsync(999, k => kc = k);

        Assert.Equal(KieuKetCuc.KhongCoTaiKhoan, kc!.Kieu);
        Assert.Empty(rig.TaiKhoanDuocThan);
    }
}
