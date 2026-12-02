using System.Reflection;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Y2 (vòng sửa 2, 01/12/2026) — mượn hồ sơ lượt hai KHÔNG được nhả khoá của cửa sổ đang mở trước khi CHẮC có khoá mới.</b>
/// <para>Bản cũ nhả khoá cũ ngay đầu <c>MuonHoSoAsync</c>; ba lối ra sau đó (máy khác từ chối, hết hạn chờ phiên dừng, huỷ) để cửa sổ cũ — vẫn mở — không còn khoá ⇒ máy kia vào được tài khoản đó, hai máy cùng chạy.
/// Nay khoá cũ chỉ nhả trong <c>XinKhoaXemAsync</c>, SAU khi xin được khoá mới và khi KHÁC login. Mỗi test ghi lại CHUỖI acquire/release theo thứ tự (<c>xin:</c> lúc bắt đầu xin; <c>nha+:</c>/<c>nha-:</c> lúc bắt đầu/xong một
/// lượt nhả; <c>than</c> lúc thân việc chạy) và so cả chuỗi.</para>
/// <para>Không Brave, không Hub: mọi hook xuyên máy là hàm giả. Xem <see cref="BanThuCuaSo"/>.</para>
/// </summary>
public class ChuyenKhoaXemTests
{
    private static TimeSpan Han => TimeSpan.FromSeconds(20);

    /// <summary>Dựng bàn thử + ghi chuỗi acquire/release. <c>XinHook</c> (nếu đặt) quyết định kết quả xin; mặc định ĐƯỢC.</summary>
    private sealed class BanKhoa : IDisposable
    {
        public BanThuCuaSo B { get; } = new();
        private readonly object _khoa = new();
        private readonly List<string> _ds = new();
        public Func<string, CancellationToken, Task<OrdersLeaseResult>>? XinHook { get; set; }
        public TimeSpan TreNha { get; set; } = TimeSpan.Zero;

        public BanKhoa()
        {
            B.Services.AcquireAccountLease = async (login, ct) =>
            {
                Ghi("xin:" + login);
                if (XinHook is { } h) { return await h(login, ct); }
                return new OrdersLeaseResult(true, null);
            };
            B.Services.ReleaseAccountLease = async login =>
            {
                Ghi("nha+:" + login);
                if (TreNha > TimeSpan.Zero) { await Task.Delay(TreNha); }
                await Task.Yield();
                Ghi("nha-:" + login);
            };
        }

        public void Ghi(string s) { lock (_khoa) { _ds.Add(s); } }
        public string[] Chuoi { get { lock (_khoa) { return _ds.ToArray(); } } }
        public int Dem(string s) => Chuoi.Count(x => x == s);

        /// <summary>Chuỗi cũng như <see cref="Chuoi"/> nhưng gộp cặp nha+/nha- liền nhau thành <c>nha:login</c> cho dễ đọc.</summary>
        public string Gon()
        {
            var c = Chuoi;
            var kq = new List<string>();
            for (var i = 0; i < c.Length; i++)
            {
                if (c[i].StartsWith("nha+:") && i + 1 < c.Length && c[i + 1] == "nha-:" + c[i][5..]) { kq.Add("nha:" + c[i][5..]); i++; }
                else { kq.Add(c[i]); }
            }
            return string.Join(" ", kq);
        }

        /// <summary>Chờ chuỗi nhả cuối (<c>_luotNhaKhoaCuoi</c>) xong — TraHoSo nối đuôi, không await được.</summary>
        public async Task ChoNhaXongAsync()
        {
            var f = typeof(AccountsViewModel).GetField("_luotNhaKhoaCuoi", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await ((Task)f.GetValue(B.Vm)!).WaitAsync(Han);
        }

        /// <summary>Lượt mượn thứ hai cho <paramref name="id"/>; <paramref name="giuCuaSo"/> = để lại một cửa sổ (như "Mở shop").</summary>
        public async Task<(bool ThanChay, BanThuCuaSo.CuaSoGia? CuaSo)> LuotHaiAsync(long id, bool giuCuaSo, Action<AccountsViewModel.KetCucLatCat>? ketCuc = null)
        {
            BanThuCuaSo.CuaSoGia? cs = giuCuaSo ? new BanThuCuaSo.CuaSoGia() : null;
            var than = false;
            await B.Vm.ChayLatCatAsync("Lượt hai", "bd", "đang", (phien, _, _) =>
            {
                than = true;
                Ghi("than");
                if (cs is not null) { phien.Process = cs.TienTrinh; }
                return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
            }, accountIdChiDinh: id, baoKetCuc: ketCuc);
            if (cs is not null) { B.TatSuKienThoat(); }
            return (than, cs);
        }

        public void Dispose() => B.Dispose();
    }

    private sealed class HanChoNgan : IDisposable
    {
        private readonly TimeSpan _cu = AccountsViewModel.HanChoDungHan;
        public HanChoNgan(int ms) => AccountsViewModel.HanChoDungHan = TimeSpan.FromMilliseconds(ms);
        public void Dispose() => AccountsViewModel.HanChoDungHan = _cu;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════
    // Mỗi lối ra của MuonHoSoAsync → chuỗi khoá
    // ══════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>ĐƯỢC, KHÁC login: xin khoá mới TRƯỚC, nhả khoá cũ SAU (có chờ — thân việc chạy sau khi nhả xong), đúng một lần; cửa sổ mới đóng thì nhả khoá mới.</summary>
    [StaFact]
    public async Task Duoc_KhacLogin_XinMoiTruoc_NhaCuSau_CoCho_DungMotLan()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("b@mail.com");
        k.TreNha = TimeSpan.FromMilliseconds(150);               // lượt nhả CHẬM: nếu không chờ thì "than" nhảy lên trước "nha-:a"
        await b.MoCuaSoAsync(a);
        Assert.Equal("xin:a@mail.com", k.Gon());

        var (than, cs2) = await k.LuotHaiAsync(x, giuCuaSo: true);
        using var _ = cs2;

        Assert.True(than);
        Assert.Equal("xin:a@mail.com xin:b@mail.com nha:a@mail.com than", k.Gon());   // gộp: nha+/nha- liền nhau = đã CHỜ xong lượt nhả trước khi chạy thân
        Assert.True(b.Vm.CuaSoXemDangMo);

        b.DongCuaSo();                  // đóng cửa sổ MỚI sau đó
        await k.ChoNhaXongAsync();
        Assert.Equal("xin:a@mail.com xin:b@mail.com nha:a@mail.com than nha:b@mail.com", k.Gon());
        Assert.Equal(1, k.Dem("nha-:a@mail.com"));
        Assert.Equal(1, k.Dem("nha-:b@mail.com"));
    }

    /// <summary>ĐƯỢC, CÙNG tài khoản (cùng login): KHÔNG nhả — DELETE theo (tài khoản, máy) sẽ xoá đúng dòng vừa cấp. Đóng cửa sổ ⇒ nhả đúng MỘT lần.</summary>
    [StaFact]
    public async Task Duoc_CungLogin_KhongNha_DongCuaSoNhaDungMotLan()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        await b.MoCuaSoAsync(a);

        var (than, cs2) = await k.LuotHaiAsync(a, giuCuaSo: true);
        using var _ = cs2;

        Assert.True(than);
        Assert.Equal("xin:a@mail.com xin:a@mail.com than", k.Gon());
        Assert.Equal(0, k.Dem("nha+:a@mail.com"));

        b.DongCuaSo();
        await k.ChoNhaXongAsync();
        Assert.Equal("xin:a@mail.com xin:a@mail.com than nha:a@mail.com", k.Gon());
        Assert.Equal(1, k.Dem("nha-:a@mail.com"));
    }

    /// <summary>"Cùng login" bỏ HOA THƯỜNG và khoảng trắng đầu/cuối: hub khoá theo (tài khoản, máy) và không phân biệt hoa thường.</summary>
    [StaFact]
    public async Task Duoc_CungLoginKhacHoaThuong_VanKhongNha()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        var hoa = b.ThemTaiKhoan("A@MAIL.COM");
        await b.MoCuaSoAsync(a);

        var (_, cs2) = await k.LuotHaiAsync(hoa, giuCuaSo: true);
        using var __ = cs2;

        Assert.Equal("xin:a@mail.com xin:A@MAIL.COM than", k.Gon());     // không có nha nào: khoá cũ và mới là MỘT khoá
        b.DongCuaSo();
        await k.ChoNhaXongAsync();
        Assert.Equal(1, k.Chuoi.Count(s => s.StartsWith("nha-:")));        // đóng cửa sổ nhả đúng MỘT lần (dù tên viết hoa thế nào)
    }

    /// <summary>BỊ TỪ CHỐI (máy khác giữ tài khoản mới): khoá cũ NGUYÊN, cửa sổ cũ còn mở, thân không chạy; đóng cửa sổ cũ sau đó nhả ĐÚNG khoá cũ đúng một lần.</summary>
    [StaFact]
    public async Task BiTuChoi_KhoaCuNguyen_CuaSoCuConMo_DongThiNhaDungKhoaCu()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("b@mail.com");
        await b.MoCuaSoAsync(a);
        k.XinHook = (login, ct) => Task.FromResult(new OrdersLeaseResult(false, "MAY-KIA"));

        var (than, _) = await k.LuotHaiAsync(x, giuCuaSo: false);

        Assert.False(than);
        Assert.Equal("xin:a@mail.com xin:b@mail.com", k.Gon());          // KHÔNG có nha nào: cửa sổ cũ vẫn còn khoá
        Assert.True(b.Vm.CuaSoXemDangMo, "cửa sổ cũ phải còn mở (khung từ chối TRƯỚC khi đóng nó)");

        b.DongCuaSo();
        await k.ChoNhaXongAsync();
        Assert.Equal("xin:a@mail.com xin:b@mail.com nha:a@mail.com", k.Gon());   // đúng khoá CŨ, đúng một lần, không nhả khoá mới (chưa từng được cấp)
        Assert.Equal(0, k.Dem("nha+:b@mail.com"));
    }

    /// <summary>HẾT HẠN chờ phiên check đơn dừng hẳn: chưa xin khoá mới ⇒ khoá cũ NGUYÊN.</summary>
    [StaFact]
    public async Task HetHanChoPhien_KhoaCuNguyen_ChuaXinKhoaMoi()
    {
        using var hanNgan = new HanChoNgan(600);
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("b@mail.com");
        await b.MoCuaSoAsync(a);
        b.Services.Sessions.Start(x);                                   // phiên check đơn của x đang chạy
        b.Kho[x].TreDung = TimeSpan.FromHours(1);                       // …và không bao giờ dừng hẳn trong khuôn khổ test

        var (than, _) = await k.LuotHaiAsync(x, giuCuaSo: false);

        Assert.False(than);
        Assert.Equal("xin:a@mail.com", k.Gon());                         // chưa hề xin khoá của x, và KHÔNG nhả khoá của a
        Assert.True(b.Vm.CuaSoXemDangMo);

        b.DongCuaSo();
        await k.ChoNhaXongAsync();
        Assert.Equal("xin:a@mail.com nha:a@mail.com", k.Gon());
    }

    /// <summary>HUỶ giữa lúc đang xin (người dùng bấm "Đóng cửa sổ"): đóng cửa sổ cũ nhả khoá cũ ĐÚNG MỘT lần (qua TraHoSo); khoá MỚI (không rõ Hub đã cấp chưa) được nhả BÙ — SAU lượt nhả khoá cũ, không chồng.</summary>
    [StaFact]
    public async Task HuyLucDangXin_NhaBuKhoaMoi_KhongNhaDup_KhongChong()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("b@mail.com");
        await b.MoCuaSoAsync(a);
        k.TreNha = TimeSpan.FromMilliseconds(100);
        k.XinHook = async (login, ct) => { await Task.Delay(Timeout.Infinite, ct); return new OrdersLeaseResult(true, null); };

        var luot = k.LuotHaiAsync(x, giuCuaSo: false);
        await ChoChuoiAsync(k, "xin:b@mail.com");                        // lượt đang treo ở bước xin
        b.DongCuaSo();                          // người dùng huỷ
        var (than, _) = await luot.WaitAsync(Han);
        await k.ChoNhaXongAsync();

        Assert.False(than);
        // Hai lượt nhả (a do TraHoSo của nút đóng, b là nhả BÙ) mỗi cái ĐÚNG một lần và KHÔNG chồng nhau: gộp được hết thành nha:… (không còn nha+ lẻ).
        var gon = k.Gon();
        Assert.StartsWith("xin:a@mail.com xin:b@mail.com ", gon);
        Assert.DoesNotContain("nha+", gon);
        Assert.Contains("nha:a@mail.com", gon);
        Assert.Contains("nha:b@mail.com", gon);
        Assert.Equal(1, k.Dem("nha-:a@mail.com"));
        Assert.Equal(1, k.Dem("nha-:b@mail.com"));
    }

    /// <summary>Huỷ giữa lúc xin khi KHÔNG giữ khoá nào: vẫn nhả bù khoá mới đúng một lần.</summary>
    [StaFact]
    public async Task HuyLucDangXin_KhongCoKhoaCu_VanNhaBuKhoaMoi()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var x = b.ThemTaiKhoan("b@mail.com");
        k.XinHook = async (login, ct) => { await Task.Delay(Timeout.Infinite, ct); return new OrdersLeaseResult(true, null); };

        var luot = k.LuotHaiAsync(x, giuCuaSo: false);
        await ChoChuoiAsync(k, "xin:b@mail.com");
        b.DongCuaSo();                          // CoTheDongCuaSo = _bridgeRunning ⇒ bấm được ⇒ huỷ lượt
        await luot.WaitAsync(Han);
        await k.ChoNhaXongAsync();

        Assert.Equal("xin:b@mail.com nha:b@mail.com", k.Gon());
    }

    /// <summary>HOOK NÉM giữa lúc xin: khoá cũ NGUYÊN (cửa sổ cũ còn mở), khoá mới nhả bù đúng một lần; đóng cửa sổ cũ sau đó nhả đúng khoá cũ.</summary>
    [StaFact]
    public async Task HookNem_KhoaCuNguyen_NhaBuKhoaMoi_DongCuaSoCuNhaKhoaCu()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("b@mail.com");
        await b.MoCuaSoAsync(a);
        k.XinHook = (login, ct) => throw new InvalidOperationException("hub chết giữa chừng");

        var (than, _) = await k.LuotHaiAsync(x, giuCuaSo: false);
        await k.ChoNhaXongAsync();

        Assert.False(than);
        Assert.Equal("xin:a@mail.com xin:b@mail.com nha:b@mail.com", k.Gon());
        Assert.True(b.Vm.CuaSoXemDangMo, "cửa sổ cũ vẫn mở");

        b.DongCuaSo();
        await k.ChoNhaXongAsync();
        Assert.Equal("xin:a@mail.com xin:b@mail.com nha:b@mail.com nha:a@mail.com", k.Gon());
        Assert.Equal(1, k.Dem("nha-:a@mail.com"));
        Assert.Equal(1, k.Dem("nha-:b@mail.com"));
    }

    /// <summary>Hook ném khi xin cho CHÍNH tài khoản đang giữ (cùng login): KHÔNG nhả bù (sẽ xoá luôn khoá cũ còn đang cần).</summary>
    [StaFact]
    public async Task HookNem_CungLogin_KhongNhaBu()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        await b.MoCuaSoAsync(a);
        k.XinHook = (login, ct) => throw new InvalidOperationException("hub chết giữa chừng");

        await k.LuotHaiAsync(a, giuCuaSo: false);
        await k.ChoNhaXongAsync();

        Assert.Equal("xin:a@mail.com xin:a@mail.com", k.Gon());
        Assert.True(b.Vm.CuaSoXemDangMo);

        b.DongCuaSo();
        await k.ChoNhaXongAsync();
        Assert.Equal("xin:a@mail.com xin:a@mail.com nha:a@mail.com", k.Gon());
    }

    /// <summary>
    /// CỬA SỔ CŨ CHẾT (người dùng bấm X) GIỮA LÚC đang xin khoá mới:
    /// (1) <c>TraHoSo</c> do sự kiện thoát KHÔNG được chạy lại check đơn mà lượt mượn vừa dừng (nó đè lên lượt đang diễn ra);
    /// (2) khoá cũ KHÔNG rò: xin được khoá mới khác login ⇒ nhả khoá cũ đúng một lần; (3) không nhả khoá MỚI vừa xin; (4) lượt xong rồi mới chạy lại phiên đã dừng.
    /// </summary>
    [StaFact]
    public async Task CuaSoCuChetLucDangXin_KhongRoKhoa_KhongNhaKhoaMoi_KhongChayLaiDeLuot()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("b@mail.com");
        var d = b.ThemTaiKhoan("d@mail.com");
        var cuaSoCu = await b.MoCuaSoAsync(a, giuSuKienThoat: true);
        b.Services.Sessions.Start(d);                                   // một phiên check đơn mà lượt hai sẽ DỪNG rồi phải chạy lại sau cùng
        var thaXin = new TaskCompletionSource<OrdersLeaseResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        k.XinHook = (login, ct) => thaXin.Task;

        var luot = k.LuotHaiAsync(x, giuCuaSo: false);
        await ChoChuoiAsync(k, "xin:b@mail.com");
        Assert.Equal(1, b.Kho[d].StopCalls);                            // nền: lượt hai đã dừng d trước khi xin

        cuaSoCu.TienTrinh.Kill(entireProcessTree: true);                // người dùng bấm X trên cửa sổ cũ
        await ChoAsync(() => !b.Vm.CuaSoXemDangMo);                     // sự kiện Exited đã dọn cờ
        await Task.Delay(300);                                          // cho Exited kịp (nếu sai) gọi TraHoSo — chỗ duy nhất ngủ
        Assert.Empty(b.DaChayLai);                                      // (1) chưa chạy lại d trong lúc lượt còn bay
        Assert.Equal(0, k.Dem("nha+:a@mail.com"));                      // khoá cũ chưa nhả (chờ xin xong)

        thaXin.SetResult(new OrdersLeaseResult(true, null));
        var (than, _) = await luot.WaitAsync(Han);
        await k.ChoNhaXongAsync();

        Assert.True(than);
        // (2)(3): a nhả đúng một lần (khác login), b KHÔNG bị nhả giữa chừng — chỉ nhả khi lượt kết thúc (không còn cửa sổ ⇒ TraHoSo); "than" nằm GIỮA.
        Assert.Equal("xin:a@mail.com xin:b@mail.com nha:a@mail.com than nha:b@mail.com", k.Gon());
        Assert.Equal(new[] { d }, b.DaChayLai);                         // (4) chạy lại đúng MỘT lần, ở lối ra của lượt
    }

    /// <summary>
    /// Người dùng đóng cửa sổ cũ (huỷ lượt) trong lúc đang xin, mà hook xin BỎ QUA việc huỷ và vẫn cấp khoá mới. <b>N1 (vòng sửa 3)</b>: đường đóng KHÔNG gọi <c>TraHoSo</c> khi lát cắt còn bay ⇒ khoá cũ CHƯA bị nhả lúc bấm;
    /// khi xin được (khác login) lượt nhả khoá cũ ĐÚNG MỘT lần, rồi `finally` trả hồ sơ nhả khoá mới ĐÚNG MỘT lần. (Bản vòng 2 của test này đòi nha:a NGAY khi bấm — chính là DELETE-trong-lúc-xin mà N1 cấm.)
    /// </summary>
    [StaFact]
    public async Task CuaSoCuDongLucDangXin_HookBoQuaHuy_CapKhoaMoi_MoiKhoaNhaDungMotLan()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("b@mail.com");
        await b.MoCuaSoAsync(a);
        var thaXin = new TaskCompletionSource<OrdersLeaseResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        k.XinHook = (login, ct) => thaXin.Task;                                   // bỏ qua ct

        var luot = k.LuotHaiAsync(x, giuCuaSo: false);
        await ChoChuoiAsync(k, "xin:b@mail.com");
        b.DongCuaSo();                                                            // nút Đóng cửa sổ giữa lúc xin
        Assert.Equal(0, k.Dem("nha+:a@mail.com"));                                // N1: KHÔNG có DELETE nào bay trong lúc lượt đang xin

        thaXin.SetResult(new OrdersLeaseResult(true, null));
        await luot.WaitAsync(Han);
        await k.ChoNhaXongAsync();

        Assert.Equal(1, k.Dem("nha-:a@mail.com"));                               // khoá cũ nhả đúng một lần
        Assert.Equal(1, k.Dem("nha-:b@mail.com"));                               // khoá mới nhả đúng một lần (ở lối ra của lượt)
        Assert.True(k.Chuoi.ToList().IndexOf("xin:b@mail.com") < k.Chuoi.ToList().IndexOf("nha+:a@mail.com"));
    }

    /// <summary>Không giữ khoá nào / hook chưa rót: hành vi như cũ — không nhả sớm, không ném.</summary>
    [StaFact]
    public async Task HookChuaRot_NhuCu_KhongNemKhongNha()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        var x = b.ThemTaiKhoan("b@mail.com");
        await b.MoCuaSoAsync(a);
        b.Services.AcquireAccountLease = null;                          // app chạy độc lập
        b.Services.ReleaseAccountLease = null;

        var (than, _) = await k.LuotHaiAsync(x, giuCuaSo: false);
        Assert.True(than);
        Assert.Empty(k.Chuoi.Where(s => s.StartsWith("nha")));
    }

    /// <summary>KHÔNG DELETE nào còn bay khi lượt sau xin: đóng cửa sổ (TraHoSo nhả CHẬM, nối đuôi) rồi LẬP TỨC mượn lại — lượt xin mới phải đứng sau lượt nhả xong.</summary>
    [StaFact]
    public async Task DongCuaSoRoiMuonLai_LuotXinMoiDungSauLuotNhaCu()
    {
        using var k = new BanKhoa();
        var b = k.B;
        var a = b.ThemTaiKhoan("a@mail.com");
        await b.MoCuaSoAsync(a);
        k.TreNha = TimeSpan.FromMilliseconds(250);

        b.DongCuaSo();                          // TraHoSo: nhả a (chậm) — fire-and-forget nối đuôi
        var (than, _) = await k.LuotHaiAsync(a, giuCuaSo: false);
        await k.ChoNhaXongAsync();

        Assert.True(than);
        Assert.Equal("xin:a@mail.com nha:a@mail.com xin:a@mail.com than nha:a@mail.com", k.Gon());
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════

    private static async Task ChoAsync(Func<bool> dieuKien)
    {
        var han = DateTime.UtcNow + Han;
        while (!dieuKien())
        {
            if (DateTime.UtcNow > han) { throw new TimeoutException("điều kiện không đạt trong 20s"); }
            await Task.Delay(10);
        }
    }

    private static Task ChoChuoiAsync(BanKhoa k, string s) => ChoAsync(() => k.Chuoi.Contains(s));
}
