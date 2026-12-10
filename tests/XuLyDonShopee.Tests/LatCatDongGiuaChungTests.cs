using System.Reflection;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>N1 (NẶNG, vòng sửa 3) — đóng / dừng GIỮA LÚC lát cắt còn bay KHÔNG được trả hồ sơ ngay; lượt tự trả ở <c>finally</c>.</b>
/// <para>Bản cũ: mọi đường đóng (nút "Đóng cửa sổ", Dừng, Dừng đã chọn, Dừng tất cả, hub <c>stop-all</c>) huỷ token + giết cửa sổ rồi gọi <c>TraHoSo</c> NGAY — trong khi lượt còn đang chờ phiên dừng / đang xin khoá / vừa được khoá /
/// đang phóng Brave / thân đang chạy. <c>TraHoSo</c> nhả khoá của chính login đang xin (DELETE theo tài khoản + máy tới SAU khi hub đã cấp ⇒ xoá đúng dòng vừa cấp) và chạy lại phiên mà lượt vừa dừng (tranh hồ sơ).</para>
/// <para><b>Bảng quét</b>: (thời điểm bấm: 6) × (đường đóng: 5) × (cùng / khác tài khoản với cửa sổ cũ: 2) × (Hub nhanh / chậm / ném: 3). Mỗi ô dựng đúng thời điểm bằng CỔNG (không ngủ theo đồng hồ), bấm, mở cổng, đợi lượt xong rồi so
/// CHUỖI SỰ KIỆN có thứ tự do Hub giả ghi (<c>xin</c> · <c>cap</c> · <c>xin-xong</c> · <c>nha+</c> · <c>nha-</c> · <c>start</c> · <c>than+</c> · <c>than-</c> · <c>latcat-doi</c>):</para>
/// <list type="number">
/// <item><b>I1</b> — không có DELETE (<c>nha+</c>) của login lượt đang xin nào bay GIỮA <c>xin</c> và <c>xin-xong</c>; mọi DELETE của login đó sau lúc xin chỉ có tối đa MỘT (của chính lượt) và nằm SAU <c>xin-xong</c> và SAU <c>than-</c>;</item>
/// <item><b>I2</b> — bảng khoá của Hub giả: lúc thân chạy (<c>than+</c>) hàng của login lượt CÒN, và cuối cùng bảng RỖNG (không rò, không nhả đúp);</item>
/// <item><b>I3</b> — phiên đã bị lượt dừng được chạy lại ĐÚNG MỘT lần (0 lần với "Dừng tất cả": người dùng đã bảo dừng hẳn), KHÔNG bao giờ trước <c>latcat-doi</c> thứ hai (= <c>finally</c> của lượt); tài khoản bị Dừng không được chạy lại.</item>
/// </list>
/// <para>Không Brave, không cổng 47821, không pipe, không Hub thật.</para>
/// </summary>
public class LatCatDongGiuaChungTests
{
    private static TimeSpan Han => TimeSpan.FromSeconds(30);

    public enum Moc { ChoPhienDung, DangXinKhoa, KhoaVuaDuoc, DangPhongBrave, ThanDangChay, TrongFinally }
    public enum Duong { NutDong, Dung, DungDaChon, DungTatCa, HubStopAll }
    public enum CheHub { Nhanh, Cham, Nem }

    /// <summary>Hub giả: bảng khoá + chuỗi sự kiện có thứ tự. Acquire/Release theo chế độ; có CỔNG để giữ lượt đúng một thời điểm.</summary>
    private sealed class HubGia
    {
        private readonly object _khoa = new();
        private readonly List<string> _ev = new();
        public readonly HashSet<string> Rows = new(StringComparer.OrdinalIgnoreCase);
        public CheHub Che { get; }
        public string LoginLuot = "";
        public bool DaVaoLuot;                                  // true sau marker "luot-bat-dau": chỉ lượt đang thử mới bị gate / ném
        public bool RowCoMatKhiThan;                            // hàng của login lượt có trong bảng lúc thân chạy

        public TaskCompletionSource GateXin = null!;           // giữ trong lúc đang xin (trước khi hub xử lý)
        public TaskCompletionSource GateSauCap = null!;        // giữ SAU khi hub đã cấp (hàng đã vào bảng), trước khi trả về
        public TaskCompletionSource DenXin = Tcs();
        public TaskCompletionSource DenSauCap = Tcs();

        public HubGia(CheHub che) => Che = che;
        public static TaskCompletionSource Tcs() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Ghi(string s) { lock (_khoa) { _ev.Add(s); } }
        public string[] Chuoi { get { lock (_khoa) { return _ev.ToArray(); } } }

        private Task Cho(TaskCompletionSource gate, CancellationToken ct)
            => Che == CheHub.Nhanh ? gate.Task.WaitAsync(ct) : gate.Task;                  // hub chậm / ném: BỎ QUA token (xấu nhất)

        public async Task<OrdersLeaseResult> Xin(string login, CancellationToken ct)
        {
            Ghi("xin:" + login);
            var laLuot = DaVaoLuot && string.Equals(login, LoginLuot, StringComparison.OrdinalIgnoreCase);
            try
            {
                if (laLuot && GateXin is not null) { DenXin.TrySetResult(); await Cho(GateXin, ct); }
                if (laLuot && Che == CheHub.Nem) { throw new InvalidOperationException("hub ném"); }
                if (Che == CheHub.Cham) { await Task.Delay(30); } else { await Task.Yield(); }
                lock (_khoa) { Rows.Add(login); }
                Ghi("cap:" + login);
                if (laLuot && GateSauCap is not null) { DenSauCap.TrySetResult(); await Cho(GateSauCap, ct); }
                return new OrdersLeaseResult(true, null);
            }
            finally { Ghi("xin-xong:" + login); }
        }

        public async Task Nha(string login)
        {
            Ghi("nha+:" + login);
            if (Che == CheHub.Cham) { await Task.Delay(60); } else { await Task.Yield(); }   // DELETE chậm hơn cấp: dễ hạ cánh SAU khi hub đã cấp lại
            lock (_khoa) { Rows.Remove(login); }
            Ghi("nha-:" + login);
        }

        public void MoMoiCong()
        {
            GateXin?.TrySetResult();
            GateSauCap?.TrySetResult();
        }
    }

    private sealed class CongThan
    {
        public TaskCompletionSource DenPhong = HubGia.Tcs(), DenThan = HubGia.Tcs(), DenFinally = HubGia.Tcs();
        public TaskCompletionSource GatePhong = HubGia.Tcs(), GateThan = HubGia.Tcs(), GateFinally = HubGia.Tcs();
        public void MoMoi() { GatePhong.TrySetResult(); GateThan.TrySetResult(); GateFinally.TrySetResult(); }
    }

    private static async Task ChoAsync(Func<bool> dk)
    {
        var han = DateTime.UtcNow + Han;
        while (!dk()) { if (DateTime.UtcNow > han) { throw new TimeoutException("điều kiện không đạt"); } await Task.Delay(5); }
    }

    private static async Task ChoNhaXongAsync(BanThuCuaSo b)
    {
        var f = typeof(AccountsViewModel).GetField("_luotNhaKhoaCuoi", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await ((Task)f.GetValue(b.Vm)!).WaitAsync(Han);
    }

    private sealed record Bang(string Log, string[] Ev, bool RowCoMatKhiThan, int SoRowCuoi, long A, long C, long S, Duong Duong, Moc Moc, bool CungTk, CheHub Hub, bool PhienLaA);

    /// <summary>Chạy MỘT ô của bảng và trả chuỗi sự kiện để so bất biến.</summary>
    private static async Task<Bang> ChayOAsync(Moc moc, Duong duong, bool cungTk, CheHub che, bool phienLaA = false)
    {
        using var k = new BanThuCuaSo();
        k.Vm.UiCoQuyen = () => true;                            // mọi thứ chạy THẲNG trên luồng test (một luồng, như UI thật) — hub stop-all cũng vậy
        var hub = new HubGia(che);
        k.Services.AcquireAccountLease = hub.Xin;
        k.Services.ReleaseAccountLease = hub.Nha;
        k.Vm.ChayLaiPhienCheckDon = id => hub.Ghi("start:" + id);
        k.Services.LatCatDoi = () => hub.Ghi("latcat-doi");

        var a = k.ThemTaiKhoan("a@mail.com");
        var c = k.ThemTaiKhoan("c@mail.com");
        var s = phienLaA ? a : k.ThemTaiKhoan("s@mail.com");
        hub.LoginLuot = "a@mail.com";

        // cửa sổ CŨ để lại (khoá của nó đang giữ trong bảng hub)
        await k.MoCuaSoAsync(cungTk ? a : c);
        // phiên check đơn đang chạy mà lượt sẽ DỪNG rồi phải chạy lại
        k.Services.Sessions.Start(s);
        if (moc == Moc.ChoPhienDung) { k.Kho[s].TreDung = TimeSpan.FromHours(1); }

        var cong = new CongThan();
        if (moc == Moc.DangXinKhoa) { hub.GateXin = HubGia.Tcs(); }
        if (moc == Moc.KhoaVuaDuoc) { hub.GateSauCap = HubGia.Tcs(); }
        if (moc == Moc.TrongFinally)
        {
            k.Services.XinKhungKm = (_, _) => Task.FromResult(new KmKhungResult(true, null));
            k.Services.TraKhungKm = async _ => { k.TatSuKienThoat(); cong.DenFinally.TrySetResult(); await cong.GateFinally.Task; };
        }

        hub.Ghi("luot-bat-dau");
        hub.DaVaoLuot = true;
        var luot = k.Vm.ChayLatCatAsync("Lượt thử", "bd", "đang", async (phien, _, ct) =>
        {
            hub.Ghi("than+");
            hub.RowCoMatKhiThan = hub.Rows.Contains("a@mail.com");
            try
            {
                if (moc == Moc.DangPhongBrave) { cong.DenPhong.TrySetResult(); await cong.GatePhong.Task.WaitAsync(ct); }
                var cs = k.TaoCuaSo();
                phien.Process = cs.TienTrinh;                    // Brave "đã phóng", cửa sổ để lại cho người dùng
                if (moc == Moc.ThanDangChay) { cong.DenThan.TrySetResult(); await cong.GateThan.Task.WaitAsync(ct); }
                return AccountsViewModel.KetLuanLatCat.Chung("xong");
            }
            finally { hub.Ghi("than-"); }
        }, accountIdChiDinh: a, xinKhungXuyenMay: moc == Moc.TrongFinally);

        // ── tới đúng THỜI ĐIỂM rồi mới bấm
        switch (moc)
        {
            case Moc.ChoPhienDung: await ChoAsync(() => k.Kho[s].StopCalls >= 1); break;
            case Moc.DangXinKhoa: await hub.DenXin.Task.WaitAsync(Han); break;
            case Moc.KhoaVuaDuoc: await hub.DenSauCap.Task.WaitAsync(Han); break;
            case Moc.DangPhongBrave: await cong.DenPhong.Task.WaitAsync(Han); break;
            case Moc.ThanDangChay: await cong.DenThan.Task.WaitAsync(Han); break;
            case Moc.TrongFinally: await cong.DenFinally.Task.WaitAsync(Han); break;
        }

        // ── bấm
        switch (duong)
        {
            case Duong.NutDong: k.DongCuaSo(); break;
            case Duong.Dung: k.Chon(a); k.Vm.StopCommand.Execute(null); break;
            case Duong.DungDaChon: k.Vm.Accounts.First(r => r.Id == a).IsSelected = true; k.Vm.StopSelectedCommand.Execute(null); break;
            case Duong.DungTatCa: await k.Vm.StopAllCommand.ExecuteAsync(null); break;
            case Duong.HubStopAll:
                Assert.Equal(KetQuaLenhTuHub.Done, k.Vm.ThiHanhLenhTuHub(HanhDongLenhTuHub.DungTatCa, a, "a@mail.com").Status);
                break;
        }

        // ── mở mọi cổng, đợi lượt xong, dọn nốt (cửa sổ còn thì người dùng đóng như thường lệ)
        hub.MoMoiCong();
        cong.MoMoi();
        if (moc == Moc.ChoPhienDung) { k.Kho[s].DungNgayBayGio(); }
        await luot.WaitAsync(Han);
        await ChoNhaXongAsync(k);
        if (k.Vm.CuaSoXemDangMo) { k.DongCuaSo(); await ChoNhaXongAsync(k); }
        await ChoNhaXongAsync(k);

        var trang = $"daDung=[{string.Join(",", k.DsDaDung)}] nguoiDung=[{string.Join(",", k.DsNguoiDungDungTay)}] cuaSoMo={k.Vm.CuaSoXemDangMo}";
        var nhatKy = trang + " || " + string.Join(" | ", new[] { "a@mail.com", "c@mail.com", "s@mail.com" }.SelectMany(e => k.Services.Log.Snapshot(e).Select(x => e[0] + ":" + x.Message)));
        return new Bang(nhatKy, hub.Chuoi, hub.RowCoMatKhiThan, hub.Rows.Count, a, c, s, duong, moc, cungTk, che, phienLaA);
    }

    // ═════════════ bất biến ═════════════

    private static string Mo(Bang b) => $"[{b.Moc} × {b.Duong} × {(b.CungTk ? "cùng" : "khác")}TK × hub {b.Hub}{(b.PhienLaA ? " × phiên=A" : "")}] ";
    private static string Dong(Bang b) => " — chuỗi: " + string.Join(" ", b.Ev) + " — nhật ký: " + b.Log;

    private static void KiemBatBien(Bang b)
    {
        var ev = b.Ev;
        var m = Mo(b);
        var batDau = Array.IndexOf(ev, "luot-bat-dau");
        Assert.True(batDau >= 0, m + "thiếu marker");
        var sau = ev.Skip(batDau + 1).ToList();
        const string A = "a@mail.com";

        // ── I1: DELETE của login lượt xin
        var iXin = sau.IndexOf("xin:" + A);
        if (iXin >= 0)
        {
            var iXong = sau.IndexOf("xin-xong:" + A, iXin);
            Assert.True(iXong > iXin, m + "lượt xin mà không có xin-xong" + Dong(b));
            for (var i = iXin; i < iXong; i++)
            {
                Assert.False(sau[i] == "nha+:" + A, m + $"DELETE {A} bay GIỮA LÚC lượt đang xin khoá (hub sẽ xoá đúng dòng vừa cấp)" + Dong(b));
            }
            var nhaA = sau.Select((e, i) => (e, i)).Where(x => x.e == "nha+:" + A && x.i > iXin).Select(x => x.i).ToList();
            Assert.True(nhaA.Count <= 1, m + $"có {nhaA.Count} DELETE {A} sau khi lượt xin (tối đa 1: của chính lượt)" + Dong(b));
            var iThanCuoi = sau.IndexOf("than-");
            foreach (var i in nhaA)
            {
                Assert.True(i > iXong, m + "DELETE của lượt tới TRƯỚC xin-xong" + Dong(b));
                if (iThanCuoi >= 0) { Assert.True(i > iThanCuoi, m + "DELETE của lượt tới TRƯỚC khi thân kết thúc" + Dong(b)); }
            }
        }

        // ── I2: bảng khoá
        if (sau.Contains("than+")) { Assert.True(b.RowCoMatKhiThan, m + "lúc thân chạy hàng khoá của lượt KHÔNG còn trong bảng hub" + Dong(b)); }
        Assert.True(b.SoRowCuoi == 0, m + $"bảng khoá hub cuối cùng còn {b.SoRowCuoi} hàng (rò khoá)" + Dong(b));
        foreach (var login in ev.Where(e => e.StartsWith("nha+:")).Select(e => e[5..]).Distinct())
        {
            Assert.True(ev.Count(e => e == "nha+:" + login) <= 1, m + $"{login} bị nhả đúp" + Dong(b));
        }

        // ── I3: phiên đã dừng chạy lại đúng một lần, không trước finally của lượt
        var starts = sau.Select((e, i) => (e, i)).Where(x => x.e.StartsWith("start:")).ToList();
        var soStartS = starts.Count(x => x.e == "start:" + b.S);
        var kyVong = b.Duong == Duong.DungTatCa ? 0 : 1;
        if (b.PhienLaA && b.Duong != Duong.NutDong) { kyVong = 0; }                        // chính tài khoản lượt bị Dừng ⇒ không chạy lại
        Assert.True(soStartS == kyVong, m + $"phiên {b.S} chạy lại {soStartS} lần, kỳ vọng {kyVong}" + Dong(b));
        Assert.True(starts.All(x => x.e == "start:" + b.S), m + "có phiên khác bị chạy lại" + Dong(b));
        var latCatDoi = sau.Select((e, i) => (e, i)).Where(x => x.e == "latcat-doi").Select(x => x.i).ToList();
        if (starts.Count > 0 && latCatDoi.Count >= 2)
        {
            Assert.True(starts[0].i > latCatDoi[1], m + "phiên bị chạy lại TRƯỚC khi lượt kết thúc (finally) — tranh hồ sơ/cổng với lượt đang bay" + Dong(b));
        }
    }

    // ═════════════ bảng ═════════════

    public static IEnumerable<object[]> MoiO()
    {
        foreach (var moc in Enum.GetValues<Moc>())
        foreach (var duong in Enum.GetValues<Duong>())
        foreach (var cung in new[] { true, false })
        foreach (var che in Enum.GetValues<CheHub>())
        {
            // hub ném thì lượt không bao giờ "vừa được khoá" / tới được bước phóng Brave và chạy thân
            if (che == CheHub.Nem && moc is Moc.KhoaVuaDuoc or Moc.DangPhongBrave or Moc.ThanDangChay) { continue; }
            yield return new object[] { moc, duong, cung, che };
        }
    }

    [StaTheory]
    [MemberData(nameof(MoiO))]
    public async Task Bang_MoiThoiDiem_MoiDuong_CungKhacTk_MoiCheDoHub_GiuBatBien(Moc moc, Duong duong, bool cungTk, CheHub che)
        => KiemBatBien(await ChayOAsync(moc, duong, cungTk, che));

    /// <summary>Ô đối chứng: KHÔNG bấm gì — chuỗi sự kiện đúng như thiết kế (chặn bảng rỗng nghĩa).</summary>
    [StaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoiChung_KhongBamGi_ChuoiDungThietKe(bool cungTk)
    {
        using var k = new BanThuCuaSo();
        k.Vm.UiCoQuyen = () => true;
        var hub = new HubGia(CheHub.Nhanh);
        k.Services.AcquireAccountLease = hub.Xin;
        k.Services.ReleaseAccountLease = hub.Nha;
        k.Vm.ChayLaiPhienCheckDon = id => hub.Ghi("start:" + id);
        var a = k.ThemTaiKhoan("a@mail.com");
        var c = k.ThemTaiKhoan("c@mail.com");
        await k.MoCuaSoAsync(cungTk ? a : c);
        hub.Ghi("luot-bat-dau");
        await k.Vm.ChayLatCatAsync("Lượt thử", "bd", "đang", (_, _, _) => Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong")), accountIdChiDinh: a);
        await ChoNhaXongAsync(k);
        var sau = hub.Chuoi.SkipWhile(e => e != "luot-bat-dau").Skip(1).ToList();
        var ky = cungTk
            ? "xin:a@mail.com cap:a@mail.com xin-xong:a@mail.com nha+:a@mail.com nha-:a@mail.com"                         // cùng login: KHÔNG nhả khoá cũ; lượt xong không để cửa sổ ⇒ trả hồ sơ nhả MỘT lần
            : "xin:a@mail.com cap:a@mail.com xin-xong:a@mail.com nha+:c@mail.com nha-:c@mail.com nha+:a@mail.com nha-:a@mail.com";   // khác login: xin mới → nhả cũ → (lượt xong) nhả mới
        Assert.Equal(ky, string.Join(" ", sau));
        Assert.Empty(hub.Rows);
    }

    /// <summary>
    /// <b>Đua CÓ SẴN, KHÔNG sửa trong vòng này</b> (<c>TraHoSo</c> đường thường): lượt dừng phiên của CHÍNH tài khoản của nó (phiên = A) ⇒ ở <c>finally</c> <c>TraHoSo</c> phóng DELETE khoá A rồi chạy lại phiên A NGAY — phiên mới
    /// xin khoá A trong lúc DELETE còn bay (hub chậm). Test này KHÔNG cố sửa mà GHI NHẬN: với hub chậm, <c>start:A</c> tới TRƯỚC <c>nha-:A</c>. Bảng chính (phiên = tài khoản khác) không rơi vào ca này; các ô
    /// "phiên = A" dưới đây luôn rơi vào nó khi đường đóng là nút "Đóng cửa sổ" (các đường Dừng thì tài khoản A không chạy lại).
    /// </summary>
    [StaTheory]
    [InlineData(Moc.ThanDangChay)]
    [InlineData(Moc.DangPhongBrave)]
    public async Task DuaCoSan_TraHoSoDuongThuong_NhaKhoaRoiStartCungTaiKhoanNgay_GhiNhan(Moc moc)
    {
        var b = await ChayOAsync(moc, Duong.NutDong, cungTk: false, CheHub.Cham, phienLaA: true);
        KiemBatBien(b);                                                   // bất biến N1 vẫn đúng
        var iNha = Array.LastIndexOf(b.Ev, "nha+:a@mail.com");
        var iStart = Array.IndexOf(b.Ev, "start:" + b.A);
        var iNhaXong = Array.LastIndexOf(b.Ev, "nha-:a@mail.com");
        Assert.True(iNha >= 0 && iStart > iNha && iStart < iNhaXong,
            "ghi nhận đua có sẵn: DELETE khoá A bay, phiên A được chạy lại NGAY trước khi DELETE xong" + Dong(b));
    }
}
