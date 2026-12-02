using System.Reflection;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Vòng sửa 3 (01/12/2026), phần S — N2, N3, N4, N7, N8 (N1 ở <see cref="LatCatDongGiuaChungTests"/>; N5/N11 ở <c>MoShopVmTests</c> + <c>MoShopGiaoThucTests</c>; N6 ở <c>MoShopGiaoThucTests</c>).
/// Không Brave, không cổng 47821, không pipe, không Hub: xem <see cref="BanThuCuaSo"/>.
/// </summary>
public class VongSua3Tests
{
    private static TimeSpan Han => TimeSpan.FromSeconds(30);

    private static async Task ChoAsync(Func<bool> dk)
    {
        var han = DateTime.UtcNow + Han;
        while (!dk()) { if (DateTime.UtcNow > han) { throw new TimeoutException("điều kiện không đạt"); } await Task.Delay(5); }
    }

    // ═════════════ N2 — ▶ Chạy & đồng bọn bỏ lượt hẹn của đúng tài khoản đó ═════════════

    private static void KiemDaBoLuotHen(BanThuCuaSo b, long a)
    {
        Assert.False(b.Vm.DangHoanChayLai(a), "lượt hẹn của tài khoản phải bị bỏ");
        Assert.Null(b.Vm.MocHoanChayLaiDangCho);
        var log = b.Services.Log.Snapshot(b.Email(a)).Select(e => e.Message).ToList();
        Assert.Equal(1, log.Count(m => m.Contains("Bỏ lượt hẹn chạy lại check đơn")));
        Assert.DoesNotContain(log, m => m.Contains("sẽ KHÔNG tự mở lại"));       // câu của đường Dừng — người dùng bảo CHẠY chứ không bảo dừng
    }

    [StaFact]
    public async Task N2_Run_BoLuotHenCuaChinTaiKhoan_TruocStart_LuotHenKhongMoNuaKhiToiMoc()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var luot = b.HenGio(a);
        b.Chon(a);

        b.Vm.RunCommand.Execute(null);

        KiemDaBoLuotHen(b, a);
        b.MoCong();
        await luot.WaitAsync(Han);
        Assert.Empty(b.DaChayLai);                                              // tới mốc lượt hẹn đã không còn: không mở đúp (phiên đã được ▶ Chạy mở rồi)
        Assert.Equal(1, b.Kho[a].StartCalls);                                   // đúng MỘT lần Start (do ▶ Chạy)
    }

    [StaFact]
    public async Task N2_RunSelected_ChiBoLuotHenCuaTaiKhoanDuocTick()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("x@mail.com");
        var luotA = b.HenGio(a);
        var luotX = b.HenGio(x);
        b.Vm.Accounts.First(r => r.Id == a).IsSelected = true;                  // chỉ tick A

        b.Vm.RunSelectedCommand.Execute(null);

        KiemDaBoLuotHenKhongKiemMoc(b, a);
        Assert.True(b.Vm.DangHoanChayLai(x), "lượt hẹn của tài khoản KHÔNG được tick phải giữ nguyên");
        b.MoCong();
        await Task.WhenAll(luotA, luotX).WaitAsync(Han);
        Assert.Equal(new[] { x }, b.DaChayLai);                                 // X vẫn mở đúng mốc; A thì không (phiên của ▶ Chạy đã mở)
    }

    private static void KiemDaBoLuotHenKhongKiemMoc(BanThuCuaSo b, long a)
    {
        Assert.False(b.Vm.DangHoanChayLai(a));
        var log = b.Services.Log.Snapshot(b.Email(a)).Select(e => e.Message).ToList();
        Assert.Equal(1, log.Count(m => m.Contains("Bỏ lượt hẹn chạy lại check đơn")));
        Assert.DoesNotContain(log, m => m.Contains("sẽ KHÔNG tự mở lại"));
    }

    [StaFact]
    public async Task N2_TruyCapTk_BoLuotHen_VaGoCoNguoiDungDungTay()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var luot = b.HenGio(a);
        b.DsNguoiDungDungTay.Add(a);                                            // cờ Dừng cũ còn sót

        b.Vm.TruyCapTk(b.Vm.Accounts.First(r => r.Id == a));

        KiemDaBoLuotHen(b, a);
        Assert.DoesNotContain(a, b.DsNguoiDungDungTay);                         // N4: lối ▶ mở phiên gỡ cờ — không để id ở lại tập vĩnh viễn
        b.MoCong();
        await luot.WaitAsync(Han);
        Assert.Empty(b.DaChayLai);
    }

    [StaFact]
    public async Task N2_HubRun_NhanhMoThang_BoLuotHen()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var luot = b.HenGio(a);

        var (st, loi) = b.Vm.ThiHanhLenhTuHub(HanhDongLenhTuHub.Chay, a, "a@mail.com");

        Assert.Equal(KetQuaLenhTuHub.Done, st);
        Assert.Null(loi);
        KiemDaBoLuotHen(b, a);
        b.MoCong();
        await luot.WaitAsync(Han);
        Assert.Empty(b.DaChayLai);
    }

    /// <summary>Phiên THẬT đang chạy bị lượt mượn hồ sơ dừng mà tài khoản còn lượt hẹn ⇒ phiên thật thắng (bỏ hẹn, đóng cửa sổ là chạy lại NGAY, đúng một lần). Tài khoản chỉ có lượt hẹn (không có phiên chạy) thì lượt hẹn giữ nguyên.</summary>
    [StaFact]
    public async Task N2_MuonHoSo_PhienThatThang_LuotHenCuaTaiKhoanKhongCoPhienGiuNguyen()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");                                   // tài khoản của lượt mượn
        var s = b.ThemTaiKhoan("s@mail.com");                                   // có phiên đang chạy VÀ lượt hẹn
        var t = b.ThemTaiKhoan("t@mail.com");                                   // chỉ có lượt hẹn
        b.Services.Sessions.Start(s);
        var luotS = b.HenGio(s);
        var luotT = b.HenGio(t);

        await b.Vm.ChayLatCatAsync("Lượt thử", "bd", "đang", (phien, _, _) =>
        {
            phien.Process = b.TaoCuaSo().TienTrinh;                              // để cửa sổ lại
            return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
        }, accountIdChiDinh: a);
        b.TatSuKienThoat();

        Assert.False(b.Vm.DangHoanChayLai(s), "phiên thật thắng: lượt hẹn của s phải bị bỏ");
        Assert.True(b.Vm.DangHoanChayLai(t), "t không có phiên chạy: lượt hẹn giữ nguyên");
        Assert.Empty(b.DaChayLai);                                              // cửa sổ còn mở: chưa chạy lại gì

        b.DongCuaSo();
        Assert.Equal(new[] { s }, b.DaChayLai);                                 // đóng cửa sổ ⇒ s chạy lại NGAY, đúng một lần

        b.MoCong();
        await Task.WhenAll(luotS, luotT).WaitAsync(Han);
        Assert.Equal(new[] { s, t }.OrderBy(i => i), b.DaChayLai.OrderBy(i => i));   // t mở đúng mốc của nó; s KHÔNG mở lần hai
    }

    // ═════════════ N3 — quá trần nhường 90 phút ═════════════

    private sealed class DongHoTay { public DateTime Bay = new(2026, 12, 1, 21, 10, 0); }

    /// <summary>Lượt hoãn tới mốc, cầu nối bận suốt ⇒ vào nhường; cho đồng hồ nhảy qua trần rồi thả một nhịp ⇒ lượt gặp "QUÁ TRẦN".</summary>
    private static async Task<Task> DuaToiQuaTranAsync(BanThuCuaSo b, long id, DongHoTay dh, Action? truocKhiQuaTran = null)
    {
        b.Vm.DongHoHoanChayLai = () => dh.Bay;
        b.CauNoiBan = true;
        var luot = b.HenGio(id, new DateTime(2026, 12, 1, 21, 40, 0));
        b.MoCong();
        await b.ChoVaoNhuongAsync();
        truocKhiQuaTran?.Invoke();
        dh.Bay = dh.Bay.AddMinutes(200);                                         // vượt hẳn trần 90 phút
        b.QuaMotNhip();
        return luot;
    }

    [StaFact]
    public async Task N3_QuaTran_ConCuaSo_ChuyenGiao_DongCuaSoThiChayLaiDungMotLan_KhongMoDe()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        b.DatCuaSoKhongTheoDoi(c);

        var luot = await DuaToiQuaTranAsync(b, a, new DongHoTay());
        await luot.WaitAsync(Han);

        Assert.Empty(b.DaChayLai);                                              // KHÔNG mở đè
        Assert.Contains(a, b.DsDaDung);
        Assert.False(b.Vm.DangHoanChayLai(a));
        Assert.Null(b.Vm.MocHoanChayLaiDangCho);
        Assert.Equal(1, b.SoDongLog(a, "Quá hạn chờ nhường"));

        b.DongCuaSo();
        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    [StaFact]
    public async Task N3_QuaTran_LatCatConBay_ChuyenGiao_HetLatCatThiChayLaiDungMotLan()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        b.Vm.DatTenLatCatChoTest("KM của Shop", null, giuCauNoi: true);          // lát cắt đang chạy (_bridgeRunning), chưa có cửa sổ

        var luot = await DuaToiQuaTranAsync(b, a, new DongHoTay());
        await luot.WaitAsync(Han);

        Assert.Empty(b.DaChayLai);
        Assert.Contains(a, b.DsDaDung);

        b.Vm.DatTenLatCatChoTest(null, null, giuCauNoi: false);                 // lát cắt xong, không để cửa sổ
        b.Vm.TraHoSoChoTest();                                                  // = TraHoSo ở cuối lát cắt
        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    [StaFact]
    public async Task N3_QuaTran_KhongLatCatKhongCuaSo_BoNhuCu_KhongChuyenGiao_KhongMo()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");

        var luot = await DuaToiQuaTranAsync(b, a, new DongHoTay());
        await luot.WaitAsync(Han);

        Assert.Empty(b.DaChayLai);
        Assert.Empty(b.DsDaDung);
        Assert.False(b.Vm.DangHoanChayLai(a));
        Assert.Null(b.Vm.MocHoanChayLaiDangCho);
        Assert.Equal(0, b.SoDongLog(a, "Quá hạn chờ nhường"));                  // không chuyển giao ⇒ không có dòng chuyển giao
    }

    /// <summary>Người dùng bấm Dừng ĐÚNG khe giữa "vòng nhường báo quá trần" và khối nguyên tử ⇒ khối thấy huỷ / không còn là chủ ⇒ KHÔNG chuyển giao (tài khoản bị Dừng không tự chạy lại).</summary>
    [StaTheory]
    [InlineData(false)]   // Dừng tất cả: huỷ token chung
    [InlineData(true)]    // hub stop-all RIÊNG tài khoản: chỉ rút khỏi từ điển
    public async Task N3_QuaTran_DungDungKhe_KhongChuyenGiao(bool hubRiengTk)
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("x@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        b.DatCuaSoKhongTheoDoi(c);
        _ = b.HenGio(x, new DateTime(2026, 12, 1, 23, 0, 0));                   // một lượt khác còn sống để token chung KHÔNG bị huỷ khi chỉ rút riêng a
        var giu = new List<Action>();
        var daGiu = new SemaphoreSlim(0);
        b.Vm.UiXepHang = viec => { lock (giu) { giu.Add(viec); } daGiu.Release(); };      // khối nguyên tử bị GIỮ ở hàng đợi UI

        var luot = await DuaToiQuaTranAsync(b, a, new DongHoTay());
        b.QuaMotNhip();                                                         // lượt của x cũng đang nhường: thả thêm một nhịp để nó không giữ mất nhịp của a
        await daGiu.WaitAsync(Han);
        await daGiu.WaitAsync(Han);                                             // cả hai khối quá trần đã xếp hàng, chưa chạy

        if (hubRiengTk) { b.Ui.Chay(() => Assert.Equal(KetQuaLenhTuHub.Done, b.Vm.ThiHanhLenhTuHub(HanhDongLenhTuHub.DungTatCa, a, "a@mail.com").Status)); }
        else { await b.Vm.StopAllCommand.ExecuteAsync(null); }
        Action[] ds; lock (giu) { ds = giu.ToArray(); }
        foreach (var viec in ds) { b.Ui.Chay(viec); }
        await luot.WaitAsync(Han);

        Assert.DoesNotContain(a, b.DsDaDung);
        Assert.Empty(b.DaChayLai);
        if (b.Vm.CuaSoXemDangMo) { b.DongCuaSo(); }
        Assert.DoesNotContain(a, b.DaChayLai);
    }

    // ═════════════ N4 — MuonHoSoAsync không Clear() cả tập "người dùng đã Dừng" ═════════════

    [StaFact]
    public async Task N4_CuDungSauChuyenGiao_KhongBiLuotMuonHoSoSauXoa_TaiKhoanDoKhongTuChayLai()
    {
        using var b = new BanThuCuaSo();
        var x = b.ThemTaiKhoan("x@mail.com");                                   // đã chuyển giao (đang chờ cửa sổ đóng) rồi bị người dùng bấm Dừng
        var s = b.ThemTaiKhoan("s@mail.com");                                   // phiên đang chạy mà lượt mượn kế sẽ dừng
        var c = b.ThemTaiKhoan("c@mail.com");
        b.DatCuaSoKhongTheoDoi(c);
        var luot = b.HenGio(x);
        b.MoCong();
        await luot.WaitAsync(Han);
        Assert.Contains(x, b.DsDaDung);                                          // nền: đã chuyển giao
        b.Ui.Chay(() => Assert.Equal(KetQuaLenhTuHub.Done, b.Vm.ThiHanhLenhTuHub(HanhDongLenhTuHub.DungTatCa, x, "x@mail.com").Status));
        Assert.Contains(x, b.DsNguoiDungDungTay);

        b.Services.Sessions.Start(s);
        await b.Vm.ChayLatCatAsync("Lượt thử", "bd", "đang", (phien, _, _) =>    // lượt mượn kế DỪNG phiên s (MuonHoSoAsync)
        {
            phien.Process = b.TaoCuaSo().TienTrinh;
            return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
        }, accountIdChiDinh: c);
        b.TatSuKienThoat();
        Assert.Contains(x, b.DsNguoiDungDungTay);                               // bản cũ \`Clear()\` xoá luôn cờ này

        b.DongCuaSo();

        Assert.DoesNotContain(x, b.DaChayLai);                                  // x đã bị Dừng: không tự chạy lại
        Assert.Contains(s, b.DaChayLai);                                        // s vẫn chạy lại đúng một lần
        Assert.Equal(1, b.DaChayLai.Count(i => i == s));
    }

    [StaFact]
    public async Task N4_CoDungCuCuaChinPhienBiLuotDung_DuocGo_PhienDoVanChayLai()
    {
        using var b = new BanThuCuaSo();
        var s = b.ThemTaiKhoan("s@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        b.Services.Sessions.Start(s);
        b.DsNguoiDungDungTay.Add(s);                                            // cú Dừng CŨ, người dùng đã mở lại phiên bằng đường khác

        await b.Vm.ChayLatCatAsync("Lượt thử", "bd", "đang", (_, _, _) => Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong")), accountIdChiDinh: c);

        Assert.Equal(new[] { s }, b.DaChayLai);                                 // lượt dừng s ⇒ gỡ cờ cũ của s ⇒ chạy lại
    }

    // ═════════════ N7 — log của handler Exited nằm đúng nhật ký của chủ cửa sổ ═════════════

    [StaFact]
    public async Task N7_CuaSoCuChetGiuaLuot_LogGhiVaoNhatKyCuaChuCuaSo_KhongPhaiTaiKhoanDangXem()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");                                   // chủ cửa sổ cũ
        var d = b.ThemTaiKhoan("d@mail.com");                                   // tài khoản ĐANG XEM
        var cuaSoCu = await b.MoCuaSoAsync(c, giuSuKienThoat: true);
        var gate = new TaskCompletionSource<OrdersLeaseResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Services.AcquireAccountLease = (_, _) => gate.Task;                    // lượt cho a đứng ở bước xin khoá
        b.Chon(d);

        var luot = b.Vm.ChayLatCatAsync("Lượt thử", "bd", "đang", (_, _, _) => Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong")), accountIdChiDinh: a);
        await ChoAsync(() => b.Services.Log.Snapshot("a@mail.com").Any(e => e.Message.Contains("Lượt thử") || e.Message.Contains("lượt thử")) || b.Vm.CoTheDongCuaSo);

        cuaSoCu.TienTrinh.Kill(entireProcessTree: true);                         // người dùng bấm X trên cửa sổ cũ của c
        await ChoAsync(() => b.Services.Log.Snapshot("c@mail.com").Any(e => e.Message.Contains("Cửa sổ cũ đã đóng giữa lúc")));

        Assert.DoesNotContain(b.Services.Log.Snapshot("d@mail.com"), e => e.Message.Contains("Cửa sổ cũ đã đóng giữa lúc"));
        gate.SetResult(new OrdersLeaseResult(true, null));
        await luot.WaitAsync(Han);
        b.TatSuKienThoat();
    }

    // ═════════════ N1 — cờ _daYeuCauDongLatCat phải được đặt lại ở ĐẦU mỗi lượt ═════════════

    /// <summary>
    /// Lượt 1 bị đóng giữa chừng (cờ được đặt, finally trả hồ sơ). Lượt 2 chạy xong bình thường và ĐỂ LẠI cửa sổ: finally của lượt 2 KHÔNG được gọi TraHoSo (không chạy lại check đơn, khoá còn giữ);
    /// đóng cửa sổ thì chạy lại ĐÚNG một lần và nhả khoá đúng một lần. Gỡ dòng "_daYeuCauDongLatCat = false" ở đầu lượt ⇒ cờ cũ còn true ⇒ lượt 2 trả hồ sơ nhầm dưới chân cửa sổ vừa để lại.
    /// </summary>
    [StaFact]
    public async Task N1_CoYeuCauDongCuaLuotTruoc_KhongRoSangLuotSau_LuotSauDeLaiCuaSoThiKhongTraHoSo()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var s = b.ThemTaiKhoan("s@mail.com");
        var soNha = 0;
        b.Services.AcquireAccountLease = (_, _) => Task.FromResult(new OrdersLeaseResult(true, null));
        b.Services.ReleaseAccountLease = _ => { Interlocked.Increment(ref soNha); return Task.CompletedTask; };
        b.Vm.UiCoQuyen = () => true;

        // ── lượt 1: đứng ở thân, người dùng bấm Đóng cửa sổ ⇒ cờ được đặt, finally trả hồ sơ
        b.Services.Sessions.Start(s);
        var den = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var luot1 = b.Vm.ChayLatCatAsync("Lượt 1", "bd", "đang", async (_, _, ct) =>
        {
            den.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return AccountsViewModel.KetLuanLatCat.Chung("không tới");
        }, accountIdChiDinh: a);
        await den.Task.WaitAsync(Han);
        b.DongCuaSo();
        await luot1.WaitAsync(Han);
        Assert.Equal(new[] { s }, b.DaChayLai);                                 // nền: lượt 1 đã trả hồ sơ, s chạy lại đúng một lần
        Assert.Equal(1, soNha);
        b.XoaGhiNhan();

        // ── lượt 2: chạy bình thường, ĐỂ LẠI cửa sổ
        b.Services.Sessions.Start(s);
        await b.Vm.ChayLatCatAsync("Lượt 2", "bd", "đang", (phien, _, _) =>
        {
            phien.Process = b.TaoCuaSo().TienTrinh;
            return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
        }, accountIdChiDinh: a);
        b.TatSuKienThoat();

        Assert.True(b.Vm.CuaSoXemDangMo, "nền: lượt 2 phải để lại cửa sổ");
        Assert.Empty(b.DaChayLai);                                              // finally lượt 2 KHÔNG trả hồ sơ
        Assert.Equal(1, soNha);                                                 // khoá của lượt 2 vẫn đang giữ (chưa nhả thêm)

        b.DongCuaSo();
        Assert.Equal(new[] { s }, b.DaChayLai);                                 // đóng cửa sổ ⇒ chạy lại đúng một lần
        await ChoAsync(() => Volatile.Read(ref soNha) == 2);                    // …và nhả khoá đúng một lần nữa
    }

    // ═════════════ N8 — vòng while(true) kiểm ct khi UI không trả lời ═════════════

    [StaFact]
    public async Task N8_UiKhongTraLoi_LuotBiHuy_ThoatChuKhongThuMai()
    {
        var hanCu = AccountsViewModel.HanChoUiMoLuotHoan;
        AccountsViewModel.HanChoUiMoLuotHoan = TimeSpan.FromMilliseconds(40);
        try
        {
            using var b = new BanThuCuaSo();
            var a = b.ThemTaiKhoan("a@mail.com");
            var soLanXep = 0;
            b.Vm.UiCoQuyen = () => false;
            b.Vm.UiXepHang = _ => Interlocked.Increment(ref soLanXep);           // UI "treo": nhận việc mà không bao giờ chạy
            var luot = b.HenGio(a);
            b.MoCong();
            await ChoAsync(() => Volatile.Read(ref soLanXep) >= 2);              // lượt đã thử ít nhất hai vòng mà UI vẫn không trả lời

            b.Vm.HuyLuotHoanChayLaiCheckDon("người dùng bấm Dừng tất cả");

            await luot.WaitAsync(TimeSpan.FromSeconds(10));                     // phải THOÁT; bản thiếu N8 quay vòng mãi ⇒ quá hạn ⇒ đỏ
            Assert.Empty(b.DaChayLai);
        }
        finally { AccountsViewModel.HanChoUiMoLuotHoan = hanCu; }
    }
}
