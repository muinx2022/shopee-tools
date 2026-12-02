using System.Reflection;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Y1 (vòng sửa 2, 01/12/2026) — lượt HOÃN chạy lại check đơn KHÔNG được đè lên cửa sổ Brave để lại.</b>
/// <para>Lỗi gốc: tới mốc, lượt hoãn gọi <c>Sessions.Start</c> → <c>OrdersBridgeLauncher.Launch</c> → <c>FreeProfile(alsoMatchBridgeExtension: true)</c> quét giết MỌI trình duyệt cầu nối —
/// kể cả cửa sổ "Mở shop" / "Mở list shop" mà người dùng đang đứng trong shop. Nay lối mở thật là MỘT khối nguyên tử trên UI thread: còn cửa sổ ⇒ CHUYỂN GIAO cho <c>TraHoSo</c>
/// (đóng cửa sổ là chạy lại); không còn ⇒ mở như cũ.</para>
/// <para><b>Không Brave thật</b>: cửa sổ là tiến trình <c>ping</c>, phiên check đơn là phiên giả, <c>ChayLaiPhienCheckDon</c> chỉ ghi id. Xem <see cref="BanThuCuaSo"/>.</para>
/// </summary>
public class HoanChayLaiVoiCuaSoTests
{
    private static TimeSpan Han => TimeSpan.FromSeconds(20);

    public enum KieuDung { DungDaChon, DungTatCa, Dung, HubStopAll }

    /// <summary>Đúng bốn đường người dùng bảo dừng MỘT tài khoản — mỗi đường là một chỗ khác nhau trong code, nên mỗi đường là một ca.</summary>
    private static async Task ApDungAsync(BanThuCuaSo b, KieuDung kieu, long id)
    {
        switch (kieu)
        {
            case KieuDung.DungDaChon:
                b.Vm.Accounts.First(r => r.Id == id).IsSelected = true;
                b.Vm.StopSelectedCommand.Execute(null);
                break;
            case KieuDung.DungTatCa:
                await b.Vm.StopAllCommand.ExecuteAsync(null);
                break;
            case KieuDung.Dung:
                b.Chon(id);
                b.Vm.StopCommand.Execute(null);
                break;
            case KieuDung.HubStopAll:
                var (status, loi) = b.Vm.ThiHanhLenhTuHub(HanhDongLenhTuHub.DungTatCa, id, b.Email(id));
                Assert.Equal(KetQuaLenhTuHub.Done, status);
                Assert.Null(loi);
                break;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // 1. MỆNH ĐỀ TRUNG TÂM: có cửa sổ ⇒ không gọi; đóng cửa sổ ⇒ gọi ĐÚNG một lần
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    [StaFact]
    public async Task ToiMoc_CoCuaSo_KhongGoi_DongCuaSo_GoiDungMotLan()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var luot = b.HenGio(a);
        Assert.True(b.Vm.DangHoanChayLai(a));

        b.MoCong();
        await luot.WaitAsync(Han);

        // Chuyển giao: KHÔNG gọi, id sang tập "đã tạm dừng", lượt rút, mốc xoá, một dòng log.
        Assert.Empty(b.DaChayLai);
        Assert.Contains(a, b.DsDaDung);
        Assert.False(b.Vm.DangHoanChayLai(a));
        Assert.Null(b.Vm.MocHoanChayLaiDangCho);
        Assert.True(b.Vm.CuaSoXemDangMo, "cửa sổ của người dùng phải còn nguyên");
        Assert.Equal(1, b.SoDongLog(a, "cửa sổ Brave đang mở"));

        b.DongCuaSo();

        Assert.Equal(new[] { a }, b.DaChayLai);
        b.Vm.TraHoSoChoTest();                 // một lượt trả hồ sơ nữa không được đẻ lần chạy thứ hai
        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    [StaFact]
    public async Task ToiMoc_KhongCoCuaSo_MoNhuCu_DungMotLan()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var luot = b.HenGio(a);

        b.MoCong();
        await luot.WaitAsync(Han);

        Assert.Equal(new[] { a }, b.DaChayLai);
        Assert.Empty(b.DsDaDung);
        Assert.Equal(0, b.SoDongLog(a, "cửa sổ Brave đang mở"));
        Assert.Equal(1, b.SoDongLog(a, "Hết biên an sau lượt Flash Sale"));
    }

    /// <summary>Cửa sổ chết do người dùng bấm X (sự kiện <c>Exited</c>, không qua nút) ⇒ cũng chạy lại đúng một lần.</summary>
    [StaFact]
    public async Task CuaSoChetBangX_SauChuyenGiao_ChayLaiDungMotLan()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        var cuaSo = await b.MoCuaSoAsync(c, giuSuKienThoat: true);
        var luot = b.HenGio(a);
        b.MoCong();
        await luot.WaitAsync(Han);
        Assert.Empty(b.DaChayLai);

        cuaSo.TienTrinh.Kill(entireProcessTree: true);   // người dùng bấm X
        await b.ChoCoChayLaiAsync();
        await Task.Delay(300);                            // chỗ duy nhất ngủ: chứng minh KHÔNG có lần thứ hai

        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // 1b. Z1 — câu hẹn giờ KHỚP hành vi thật (đóng sớm / đóng muộn)
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    private const string CauHenMoc22 =
        "Check đơn đang hẹn chạy lại lúc 22:00. Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy lúc 22:00.";

    /// <summary>"…đóng sớm hơn thì vẫn chạy lúc HH:mm": đóng cửa sổ TRƯỚC mốc ⇒ KHÔNG chạy ngay (không mở đúp), tới mốc chạy đúng một lần.</summary>
    [StaFact]
    public async Task Z1_CauHen_DongSom_ThiVanChayDungMocDungMotLan()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var luot = b.HenGio(a);
        Assert.Contains(CauHenMoc22, b.Vm.CauLuotHenCheckDon());

        b.DongCuaSo();                                    // đóng sớm hơn mốc
        Assert.Empty(b.DaChayLai);                        // chưa chạy trước giờ hẹn
        b.MoCong();                                       // tới mốc
        await luot.WaitAsync(Han);

        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    /// <summary>"Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng": tới mốc còn cửa sổ ⇒ chưa chạy; đóng rồi mới chạy, đúng một lần.</summary>
    [StaFact]
    public async Task Z1_CauHen_DongMuon_ThiChoDongRoiChayDungMotLan()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var luot = b.HenGio(a);
        Assert.Contains(CauHenMoc22, b.Vm.CauLuotHenCheckDon());

        b.MoCong();                                       // tới mốc, cửa sổ còn mở
        await luot.WaitAsync(Han);
        Assert.Empty(b.DaChayLai);
        b.DongCuaSo();

        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // 2. NGƯỜI DÙNG BẤM DỪNG × THỜI ĐIỂM — mọi tổ hợp đều KHÔNG chạy lại
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    [StaTheory]
    [InlineData(KieuDung.DungDaChon)]
    [InlineData(KieuDung.DungTatCa)]
    [InlineData(KieuDung.Dung)]
    [InlineData(KieuDung.HubStopAll)]
    public async Task Dung_TRUOC_Moc_KhongBaoGioChayLai(KieuDung kieu)
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var luot = b.HenGio(a);
        Assert.True(b.Vm.DangHoanChayLai(a), "nền: lượt phải đang ngủ chờ mốc");

        await ApDungAsync(b, kieu, a);

        b.MoCong();                                       // lượt tỉnh DẬY SAU cú Dừng
        await luot.WaitAsync(Han);
        if (b.Vm.CuaSoXemDangMo) { b.DongCuaSo(); }

        Assert.Empty(b.DaChayLai);
        Assert.False(b.Vm.DangHoanChayLai(a));
        Assert.DoesNotContain(a, b.DsDaDung);
    }

    [StaTheory]
    [InlineData(KieuDung.DungDaChon)]
    [InlineData(KieuDung.DungTatCa)]
    [InlineData(KieuDung.Dung)]
    [InlineData(KieuDung.HubStopAll)]
    public async Task Dung_TRONG_LucNhuong_KhongBaoGioChayLai(KieuDung kieu)
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        b.CauNoiBan = true;                               // gói/lượt khác đang giữ cầu nối ⇒ lượt hoãn tới mốc phải NHƯỜNG
        var luot = b.HenGio(a);
        b.MoCong();
        await b.ChoVaoNhuongAsync();
        Assert.True(b.Vm.DangHoanChayLai(a), "đang nhường mà rời tập hoãn ⇒ cú Dừng mù");

        await ApDungAsync(b, kieu, a);

        b.CauNoiBan = false;                              // cầu nối rảnh NGAY SAU cú Dừng
        b.QuaMotNhip();
        await luot.WaitAsync(Han);
        if (b.Vm.CuaSoXemDangMo) { b.DongCuaSo(); }

        Assert.Empty(b.DaChayLai);
        Assert.False(b.Vm.DangHoanChayLai(a));
        Assert.DoesNotContain(a, b.DsDaDung);
        Assert.False(b.Vm.NhuongChoCheckDon, "huỷ rồi mà cờ nhường còn treo");
    }

    [StaTheory]
    [InlineData(KieuDung.DungDaChon)]
    [InlineData(KieuDung.DungTatCa)]
    [InlineData(KieuDung.Dung)]
    [InlineData(KieuDung.HubStopAll)]
    public async Task Dung_SAU_ChuyenGiao_KhongBaoGioChayLai(KieuDung kieu)
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var luot = b.HenGio(a);
        b.MoCong();
        await luot.WaitAsync(Han);
        Assert.Contains(a, b.DsDaDung);                   // nền: đã chuyển giao thật (test rỗng nếu không)
        Assert.Empty(b.DaChayLai);

        await ApDungAsync(b, kieu, a);
        if (b.Vm.CuaSoXemDangMo) { b.DongCuaSo(); }   // người dùng đóng cửa sổ SAU cú Dừng

        Assert.Empty(b.DaChayLai);
        Assert.True(b.SoDongLog(a, "KHÔNG mở lại") >= 1, "phải có dấu vết nói vì sao không chạy lại");
    }

    /// <summary>
    /// <b>Dừng ĐÚNG KHE</b> giữa "đã kiểm xong ở vòng nhường" và "khối nguyên tử chạy trên UI": khối bị GIỮ ở hàng đợi UI, người dùng bấm Dừng, rồi UI mới chạy khối. Khối phải tự kiểm LẠI (huỷ / chủ lượt) ngay trong nó:
    /// <list type="bullet">
    /// <item>Dừng tất cả / Dừng đã chọn huỷ MỌI lượt hoãn (token chung) ⇒ cả hai tài khoản không chạy lại;</item>
    /// <item>Dừng / hub stop-all chỉ rút RIÊNG tài khoản <c>a</c> khỏi từ điển (token chung KHÔNG huỷ vì còn lượt của <c>x</c>) ⇒ chỉ <c>x</c> chạy lại — cửa kiểm "còn là chủ lượt" trong khối là cửa DUY NHẤT chặn <c>a</c>.</item>
    /// </list>
    /// </summary>
    [StaTheory]
    [InlineData(KieuDung.DungDaChon, false)]
    [InlineData(KieuDung.DungTatCa, false)]
    [InlineData(KieuDung.Dung, true)]
    [InlineData(KieuDung.HubStopAll, true)]
    public async Task Dung_DUNG_KHE_GiuaKiemVaKhoiNguyenTu_KhongBaoGioChayLaiTaiKhoanBiDung(KieuDung kieu, bool xVanChay)
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("x@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var giu = new List<Action>();
        var daGiu = new SemaphoreSlim(0);
        b.Vm.UiXepHang = viec => { lock (giu) { giu.Add(viec); } daGiu.Release(); };      // khối nguyên tử bị GIỮ ở hàng đợi UI
        _ = b.HenGio(a);
        _ = b.HenGio(x);
        b.MoCong();
        await daGiu.WaitAsync(Han);
        await daGiu.WaitAsync(Han);                                                          // cả hai khối đã xếp hàng, CHƯA chạy
        Assert.Empty(b.DaChayLai);

        // Lệnh hub đi qua UiXepHang (đang bị giữ) nên phải chạy THẲNG trên "UI" của bàn thử, như khi lệnh đến từ chính UI.
        if (kieu == KieuDung.HubStopAll) { b.Ui.Chay(() => Assert.Equal(KetQuaLenhTuHub.Done, b.Vm.ThiHanhLenhTuHub(HanhDongLenhTuHub.DungTatCa, a, b.Email(a)).Status)); }
        else { await ApDungAsync(b, kieu, a); }                                              // người dùng bấm Dừng đúng khe

        Action[] ds;
        lock (giu) { ds = giu.ToArray(); }
        foreach (var viec in ds) { b.Ui.Chay(viec); }                                        // UI mới chạy hai khối
        await b.ChoMoiLuotHoanAsync();
        if (b.Vm.CuaSoXemDangMo) { b.DongCuaSo(); }

        Assert.DoesNotContain(a, b.DaChayLai);
        Assert.DoesNotContain(a, b.DsDaDung);
        Assert.Equal(xVanChay ? new[] { x } : Array.Empty<long>(), b.DaChayLai);
        // Dừng tất cả / Dừng đã chọn huỷ token CHUNG và xoá từ điển: cửa kiểm "token đã huỷ" của khối là cửa ghi đúng lý do ("ĐÃ BỊ HUỶ") — thiếu nó khối vẫn không mở (từ điển rỗng) nhưng nói sai lý do ("THAY bằng lượt mới").
        if (!xVanChay) { Assert.True(b.SoDongLog(a, "ĐÃ BỊ HUỶ") >= 1, "phải ghi lý do HUỶ, không phải 'bị thay'"); }
    }

    /// <summary>"Dừng" của MỘT tài khoản KHÁC không được nuốt lần chạy lại của tài khoản đã chuyển giao (quyết định theo TỪNG tài khoản).</summary>
    [StaFact]
    public async Task DungTaiKhoanKhac_KhongChanChayLaiCuaTaiKhoanDaChuyenGiao()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("x@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var luot = b.HenGio(a);
        b.MoCong();
        await luot.WaitAsync(Han);

        await ApDungAsync(b, KieuDung.HubStopAll, x);    // dừng tài khoản không liên quan
        b.DongCuaSo();

        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // 3. KHE HẸP: cửa sổ đóng đúng khe · người dùng bấm Mở shop đúng khe
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>Cửa sổ đã đóng TRƯỚC khối nguyên tử (nhưng sau khi lượt tỉnh dậy) ⇒ mở như cũ, ĐÚNG một lần, không chuyển giao.</summary>
    [StaFact]
    public async Task CuaSoDongTruocKhoi_MoDungMotLan_KhongChuyenGiao()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var luot = b.HenGio(a);

        b.DongCuaSo();           // đóng trước khi lượt tỉnh
        Assert.Empty(b.DaChayLai);
        b.MoCong();
        await luot.WaitAsync(Han);

        Assert.Equal(new[] { a }, b.DaChayLai);
        Assert.Empty(b.DsDaDung);
    }

    /// <summary>
    /// Người dùng bấm "Mở shop" ĐÚNG khe: lúc lượt vào khối nguyên tử cầu nối vừa bận (lần hỏi thứ 2) ⇒ NHƯỜNG LẠI, KHÔNG mở, lượt CHƯA rút khỏi từ điển; xong lượt Mở shop để cửa sổ lại ⇒ chuyển giao.
    /// </summary>
    [StaFact]
    public async Task MoShopDungKhe_NhuongLai_RoiChuyenGiaoKhiConCuaSo()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        // Lần hỏi 1 (ngay trước khối) rảnh · lần 2 (TRONG khối) bận · từ lần 3 theo cờ `CauNoiBan` (đang bận, tới khi test hạ).
        b.CauNoiBan = true;
        b.CauNoiTheoLanHoi = lan => lan == 1 ? false : (lan == 2 || b.CauNoiBan);
        var luot = b.HenGio(a);
        b.MoCong();
        await b.ChoVaoNhuongAsync();                      // khối đã bị đẩy lại vòng nhường

        Assert.Empty(b.DaChayLai);
        Assert.True(b.Vm.DangHoanChayLai(a), "khối thấy cầu nối bận phải để lượt NGUYÊN (chưa rút)");
        Assert.NotNull(b.Vm.MocHoanChayLaiDangCho);

        // Lượt Mở shop xong và ĐỂ CỬA SỔ LẠI, rồi cầu nối rảnh.
        b.DatCuaSoKhongTheoDoi(c);
        b.CauNoiBan = false;
        b.QuaMotNhip();
        await luot.WaitAsync(Han);

        Assert.Empty(b.DaChayLai);
        Assert.Contains(a, b.DsDaDung);
        Assert.False(b.Vm.DangHoanChayLai(a));

        b.DongCuaSo();
        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    /// <summary>Cũng khe đó nhưng lượt Mở shop KHÔNG để cửa sổ lại ⇒ mở đúng một lần ngay khi rảnh.</summary>
    [StaFact]
    public async Task MoShopDungKhe_NhuongLai_RoiMoMotLanKhiKhongCoCuaSo()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        b.CauNoiBan = true;
        b.CauNoiTheoLanHoi = lan => lan == 1 ? false : (lan == 2 || b.CauNoiBan);
        var luot = b.HenGio(a);
        b.MoCong();
        await b.ChoVaoNhuongAsync();
        Assert.Empty(b.DaChayLai);

        b.CauNoiBan = false;
        b.QuaMotNhip();
        await luot.WaitAsync(Han);

        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // 4. NHIỀU LƯỢT
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    [StaFact]
    public async Task HaiTaiKhoanCungHoan_CuaSoMo_CaHaiChuyenGiao_DongThiMoiIdDungMotLan()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("x@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        _ = b.HenGio(a);
        _ = b.HenGio(x);
        b.MoCong();
        await b.ChoMoiLuotHoanAsync();

        Assert.Empty(b.DaChayLai);
        Assert.Contains(a, b.DsDaDung);
        Assert.Contains(x, b.DsDaDung);

        b.DongCuaSo();

        Assert.Equal(new[] { a, x }.OrderBy(i => i), b.DaChayLai.OrderBy(i => i));
    }

    [StaFact]
    public async Task HaiTaiKhoanCungHoan_KhongCoCuaSo_MoiIdDungMotLan()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("x@mail.com");
        _ = b.HenGio(a);
        _ = b.HenGio(x);
        b.MoCong();
        await b.ChoMoiLuotHoanAsync();

        Assert.Equal(new[] { a, x }.OrderBy(i => i), b.DaChayLai.OrderBy(i => i));
    }

    /// <summary>Dừng MỘT trong hai tài khoản cùng chuyển giao: chỉ tài khoản kia chạy lại (hub stop-all per-tài-khoản).</summary>
    [StaFact]
    public async Task HaiTaiKhoanChuyenGiao_DungMotCai_ChiCaiKiaChayLai()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("x@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        _ = b.HenGio(a);
        _ = b.HenGio(x);
        b.MoCong();
        await b.ChoMoiLuotHoanAsync();

        await ApDungAsync(b, KieuDung.HubStopAll, a);
        b.DongCuaSo();

        Assert.Equal(new[] { x }, b.DaChayLai);
    }

    /// <summary>Lượt cũ bị lượt MỚI thay (cùng tài khoản): chỉ lượt mới chuyển giao; lượt cũ rút lui im lặng, không mở, không đụng mốc.</summary>
    [StaFact]
    public async Task LuotBiThayBangLuotMoi_CuaSoMo_ChiMotChuyenGiao_MotLanChayLai()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        _ = b.HenGio(a, new DateTime(2026, 12, 1, 22, 0, 0));
        _ = b.HenGio(a, new DateTime(2026, 12, 1, 21, 40, 0));   // lượt mới (mốc SỚM hơn) thay lượt cũ
        b.MoCong();
        await b.ChoMoiLuotHoanAsync();

        Assert.Empty(b.DaChayLai);
        Assert.Contains(a, b.DsDaDung);
        Assert.Equal(1, b.SoDongLog(a, "cửa sổ Brave đang mở"));   // đúng MỘT dòng chuyển giao (lượt cũ không tự nhận)
        Assert.False(b.Vm.DangHoanChayLai(a));

        b.DongCuaSo();
        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    /// <summary>Cùng ca trên nhưng cả hai lượt đều đang NHƯỜNG khi lượt mới ra đời (lượt cũ phải rút lui ở khối, không mở, không chuyển giao).</summary>
    [StaFact]
    public async Task LuotBiThay_TrongLucNhuong_LuotCuRutLui_ChiMotLanChayLai()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        b.CauNoiBan = true;
        _ = b.HenGio(a, new DateTime(2026, 12, 1, 22, 0, 0));
        b.MoCong();
        await b.ChoVaoNhuongAsync();
        _ = b.HenGio(a, new DateTime(2026, 12, 1, 21, 40, 0));   // lượt thứ hai ra đời giữa lúc lượt thứ nhất đang nhường (cổng đã mở ⇒ nó cũng vào nhường)

        b.CauNoiBan = false;
        b.QuaMotNhip();
        b.QuaMotNhip();
        await b.ChoMoiLuotHoanAsync();

        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // 5. KHÔNG CHẠY ĐÚP giữa TraHoSo và lượt hoãn
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Tài khoản vừa nằm trong tập "đã tạm dừng" (một lượt mượn khác) VỪA có một lượt hẹn đang sống: đóng cửa sổ ⇒ <c>TraHoSo</c> nhường cho lượt hẹn (KHÔNG gọi); tới mốc lượt hẹn mở — tổng đúng MỘT lần.
    /// </summary>
    [StaFact]
    public async Task TraHoSoVaLuotHen_CungId_TongDungMotLan()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var luot = b.HenGio(a);
        b.DsDaDung.Add(a);                                // `a` còn bị lượt mượn tạm dừng, đồng thời có lượt hẹn

        b.DongCuaSo();           // TraHoSo: a ∈ tập nhưng có lượt hẹn
        Assert.Empty(b.DaChayLai);
        Assert.Equal(1, b.SoDongLog(a, "đang có lượt hẹn chạy lại check đơn"));

        b.MoCong();
        await luot.WaitAsync(Han);

        Assert.Equal(new[] { a }, b.DaChayLai);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // 6. LƯỢT KM/COMBO ĐÊM đóng cửa sổ như hiện nay ⇒ id đã chuyển giao vẫn chạy lại ở TraHoSo cuối lượt
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    [StaFact]
    public async Task LuotKmDem_DongCuaSo_IdDaChuyenGiao_ChayLaiOTraHoSoCuoiLuot()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var luot = b.HenGio(a);
        b.MoCong();
        await luot.WaitAsync(Han);
        Assert.Contains(a, b.DsDaDung);
        Assert.Empty(b.DaChayLai);

        // Lượt KM đêm: đóng cửa sổ cũ (DongCuaSoCuLai) và đóng cả cửa sổ của mình khi xong (dongCuaSoKhiXong).
        await b.Vm.ChayLatCatAsync("KM của Shop", "bd", "đang",
            (_, _, _) => Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong")),
            dongCuaSoKhiXong: true, accountIdChiDinh: c);

        Assert.False(b.Vm.CuaSoXemDangMo);
        Assert.Equal(new[] { a }, b.DaChayLai);
        Assert.Empty(b.DsDaDung);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // 7. stopsCheck (X1) tính cả tập "đã tạm dừng"
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    [StaFact]
    public async Task DangCoPhienCheckDon_TinhCaTapDaTamDung_SauChuyenGiao()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        await b.MoCuaSoAsync(c);
        var dangCo = typeof(AccountsViewModel).GetMethod("DangCoPhienCheckDon", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.False((bool)dangCo.Invoke(b.Vm, null)!, "nền: chưa có gì để dừng");

        var luot = b.HenGio(a);
        Assert.True((bool)dangCo.Invoke(b.Vm, null)!, "đang hẹn ⇒ stopsCheck (X1)");
        b.MoCong();
        await luot.WaitAsync(Han);

        // Sau chuyển giao lượt hẹn đã rút — chỉ còn tập `_dsTkDaDung`: thiếu nó thì stopsCheck nói "không dừng gì" đúng lúc check đơn đang chờ cửa sổ.
        Assert.False(b.Vm.DangHoanChayLai(a));
        Assert.True((bool)dangCo.Invoke(b.Vm, null)!);

        b.DongCuaSo();
        Assert.False((bool)dangCo.Invoke(b.Vm, null)!);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // 8. ĐUA: đóng cửa sổ (trên "UI") với lượt hoãn tới mốc (trên thread-pool) — mỗi id ĐÚNG một lần
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Dựng ĐÚNG mô hình luồng của production: mọi nút bấm và khối nguyên tử của lượt hoãn nối đuôi trên MỘT luồng "UI" giả; lượt hoãn chạy trên thread-pool. Mỗi vòng: cửa sổ mở, hai tài khoản hẹn, rồi MỞ CỔNG và ĐÓNG CỬA SỔ
    /// cùng lúc (rào <see cref="Barrier"/>) — hai thứ tự đều xảy ra qua nhiều vòng (đóng trước khối ⇒ mở thẳng; đóng sau khối ⇒ chuyển giao rồi <c>TraHoSo</c> chạy lại). Mệnh đề: MỖI id đúng MỘT lần, không mất, không đúp.
    /// <para><b>Test này KHÔNG bắt được lỗi "đè cửa sổ" của bản cũ</b> (bản cũ vẫn gọi đúng một lần mỗi id — chỉ gọi lúc cửa sổ còn mở): lỗi đó do <see cref="ToiMoc_CoCuaSo_KhongGoi_DongCuaSo_GoiDungMotLan"/> bắt.
    /// Nó bắt các lỗi về SỐ LẦN khi chuyển giao: để lại dấu lượt sau chuyển giao (mất id), thiếu chốt không-đúp ở <c>TraHoSo</c> (đúp id), v.v.</para>
    /// </summary>
    [StaFact]
    public async Task Dua_DongCuaSo_VoiMocHoan_MoiIdDungMotLan()
    {
        using var b = new BanThuCuaSo();
        var ui = b.Ui;
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("x@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");

        var thayChuyenGiao = false;
        var thayMoThang = false;
        var rd = new Random(12345);
        const int ToiDa = 150;
        for (var vong = 0; vong < ToiDa && !(vong >= 30 && thayChuyenGiao && thayMoThang); vong++)
        {
            b.XoaGhiNhan();
            var truoc = b.SoDongLog(a, "cửa sổ Brave đang mở");
            using var cuaSo = b.DatCuaSoKhongTheoDoi(c);
            var cong = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            b.Vm.ChoTruocKhiChayLaiCheckDon = (_, ct) => Task.WhenAny(cong.Task, Task.Delay(Timeout.Infinite, ct));
            _ = b.HenGio(a);
            _ = b.HenGio(x);

            var treDong = rd.Next(0, 300_000);   // lệch thứ tự: đóng trước khối / đóng sau khối
            using var rao = new Barrier(2);
            var dong = Task.Run(() =>
            {
                rao.SignalAndWait();
                Thread.SpinWait(treDong);
                ui.Chay(() => b.DongCuaSo());
            });
            rao.SignalAndWait();
            cong.TrySetResult(true);

            await b.ChoMoiLuotHoanAsync();
            await dong.WaitAsync(Han);
            ui.Xa();
            // Đóng TRƯỚC khối ⇒ đã mở thẳng; đóng SAU khối ⇒ đã chuyển giao rồi TraHoSo chạy lại — cả hai đều phải ra đúng {a, x}.
            var ds = b.DaChayLai.OrderBy(i => i).ToArray();
            Assert.True(ds.SequenceEqual(new[] { a, x }.OrderBy(i => i)),
                $"vòng {vong}: mỗi id phải đúng MỘT lần, nhưng ra [{string.Join(", ", ds)}]");
            Assert.False(b.Vm.CuaSoXemDangMo);
            Assert.False(b.Vm.DangHoanChayLai(a));
            Assert.False(b.Vm.DangHoanChayLai(x));
            if (b.SoDongLog(a, "cửa sổ Brave đang mở") > truoc) { thayChuyenGiao = true; } else { thayMoThang = true; }
        }

        // Chặn test rỗng: phải thấy CẢ HAI thứ tự. Chỉ một thứ tự xảy ra thì đây là test đơn, không phải test đua.
        Assert.True(thayChuyenGiao, "chưa vòng nào rơi vào thứ tự 'khối chạy trước khi đóng cửa sổ' — test đua không đua");
        Assert.True(thayMoThang, "chưa vòng nào rơi vào thứ tự 'đóng cửa sổ trước khối' — test đua không đua");
    }
}
