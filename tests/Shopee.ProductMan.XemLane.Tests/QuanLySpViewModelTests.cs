using System.Reflection;
using System.Text.RegularExpressions;
using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>
/// <b>"Quản lý SP" ở tầng VM</b> (plan 2026-12-09-quan-ly-sp-qua-cua-so-xem): bấm việc ⇒ đóng cửa sổ xem cũ → chờ lượt xem cũ thoát → mở lại list shop trên khung xem → vòng shop. VM thật trên SQLite tạm,
/// thân GIẢ (<see cref="AccountsViewModel.ThanQuanLySp"/> / <see cref="AccountsViewModel.ThanMoListShop"/>), cửa sổ xem giả là tiến trình <c>ping</c> rẻ. KHÔNG Brave.
/// </summary>
public class QuanLySpViewModelTests
{
    /// <summary>Mỏng trên <see cref="XemRig"/>: giữ tên thành viên của rig cũ (Vm = host) để thân test giữ nguyên.</summary>
    private sealed class Rig : IDisposable
    {
        public XemRig R { get; } = new();
        public XemLaneHost Vm => R.Host;
        public DichVuGia Services => R.Svc;
        public LuotTuDong? Luot => Vm.LuotTuDongHienTai;
        public List<string> Khoa { get; } = new();
        public List<ViecQuanLySp> Viec { get; } = new();
        public List<LanCauNoi> Lan { get; } = new();
        public List<CuaSoGia> CuaSo => R.CuaSo;

        public long ThemTaiKhoan(string email, KieuDangNhap kieu = KieuDangNhap.Subaccount) => R.ThemTaiKhoan(email, kieu);

        public void Chon(long id) => R.Chon(id);

        public CuaSoGia TaoCuaSo() => R.TaoCuaSo();

        public void TatSuKienThoatXem() => R.TatSuKienThoatXem();

        /// <summary>Thân "Mở list shop" giả để lại <paramref name="cs"/> làm cửa sổ xem.</summary>
        public void RotMoListShop(CuaSoGia cs)
            => Vm.ThanMoListShop = (phien, login, ct) =>
            {
                phien.Process = cs.TienTrinh;
                return Task.FromResult(new OrdersBridgeSliceResult([new ShopListItem("1", "Shop Một", "shop.mot")], null, null, false, null));
            };

        /// <summary>Thân Quản lý SP giả: <paramref name="chay"/> nhận (việc, khoá, tiến độ, kết quả, ct); mặc định ghi lại việc/khoá/làn rồi xong ngay.</summary>
        public void RotQuanLySp(Func<OrdersBridgeSession, ViecQuanLySp, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, CancellationToken, Task<KetQuaQuanLySp>>? chay = null)
            => Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
            {
                Viec.Add(viec);
                Khoa.Add(khoa);
                Lan.Add((LanCauNoi)typeof(OrdersBridgeSession).GetField("_lan", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!);
                if (chay is not null) { return chay(phien, viec, khoa, tienDo, khiXong, ct); }
                var shops = new List<KetQuaQuanLySpMotShop> { new("shop.mot", "Shop Một", true, "xong") };
                khiXong(shops[0]);
                return Task.FromResult(new KetQuaQuanLySp(shops, 1, false, null, null));
            };

        /// <summary>Chuẩn bị lượt tự động cho tài khoản mặc định (ô chọn); trả lý do không chạy được (null = sẵn sàng).</summary>
        public string? ChuanBiDangChon() => Vm.DefaultAccountId is long id ? Vm.ChuanBiLuotTuDong(id) : null;

        public async Task<LuotTuDong> MoFormAsync(long id)
        {
            Chon(id);
            ChuanBiDangChon();
            await Task.Yield();
            return Assert.IsType<LuotTuDong>(Luot);
        }

        public void Dispose() => R.Dispose();
    }

    private static string Nhat(Rig rig, string email) => rig.R.NhatCua(email);

    // ═════════════ mở form ═════════════

    [Fact]
    public void ChuanBi_KhongCuaSoNao_TaoLuotMotLan_GoiLaiDungLaiCungLuot()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);

        Assert.Null(rig.ChuanBiDangChon());
        var luot = rig.Luot;
        Assert.Null(rig.ChuanBiDangChon());

        Assert.NotNull(luot);
        Assert.Same(luot, rig.Luot);                                  // cùng tài khoản ⇒ dùng lại, không dựng mới
        Assert.Equal(id, luot!.AccountId);
        Assert.False(luot.DangChay);
        // Không còn cửa sổ / lớp giao diện tiến độ nào trong assembly (người dùng đọc ở log Product Man).
        Assert.DoesNotContain(typeof(XemLaneHost).Assembly.GetTypes(), t => t.Name.StartsWith("QuanLySp", StringComparison.Ordinal));
    }

    [Fact]
    public void MoForm_ChuaChonTaiKhoan_KhongLamGi()
    {
        using var rig = new Rig();
        rig.ChuanBiDangChon();
        Assert.Null(rig.Luot);
    }

    [Fact]
    public void MoForm_TaiKhoanVaoThang_BiChan_GhiNhatKy_KhongHienForm()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("thang@mail.com", KieuDangNhap.VaoThang);
        rig.Chon(id);

        rig.ChuanBiDangChon();

        Assert.Null(rig.Luot);
        Assert.Contains("Tự động Product Man", Nhat(rig, "thang@mail.com"));
    }

    // ═════════════ chạy việc ═════════════

    [Fact]
    public async Task BamDongBo_KhiCuaSoXemDangMo_CuaSoCuBiDongTruoc_KhongDungCheckDon_KhongXinKhoa_LanXem()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cuaSoCu = rig.TaoCuaSo();
        rig.RotMoListShop(cuaSoCu);
        await rig.Vm.MoListShopChoTaiKhoanAsync(null, null);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        rig.TatSuKienThoatXem();

        var cuaSoMoi = rig.TaoCuaSo();
        var cuaSoCuConSongLucThan = true;
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            cuaSoCuConSongLucThan = cuaSoCu.Song;                    // thân mới chạy ⇒ cửa sổ cũ PHẢI đã chết
            rig.Viec.Add(viec);
            rig.Khoa.Add(khoa);
            rig.Lan.Add((LanCauNoi)typeof(OrdersBridgeSession).GetField("_lan", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!);
            phien.Process = cuaSoMoi.TienTrinh;
            var mot = new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "xong");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
        };
        var form = await rig.MoFormAsync(id);

        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);

        Assert.False(cuaSoCuConSongLucThan);
        Assert.Equal(new[] { ViecQuanLySp.DongBo }, rig.Viec);
        Assert.Equal(new[] { LanCauNoi.Xem }, rig.Lan);
        Assert.False(form.DangChay);
        Assert.StartsWith("Đồng bộ SP xong 1/1 shop", form.TrangThai);
        // Hết lượt: cửa sổ xem MỚI ở lại (như Mở list shop).
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(cuaSoMoi.Song);
        Assert.Matches("^[0-9a-f]{32}$", rig.Khoa[0]);
    }

    // ═════════════ Tự động Product Man (plan 2026-12-10): đường vào của ribbon ═════════════

    [Fact]
    public void TaiKhoanChoTuDong_LietKeTaiKhoanDaLuu_MacDinhLaTaiKhoanDangChon()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        Assert.Null(rig.Vm.DefaultAccountId);
        rig.Chon(b);

        Assert.Equal(new[] { new AutoAccount(a, "a@mail.com"), new AutoAccount(b, "b@mail.com") }, rig.Vm.ListAccounts().OrderBy(x => x.Id).ToArray());
        Assert.Equal(b, rig.Vm.DefaultAccountId);
    }

    [Fact]
    public async Task MoListShopChoTaiKhoan_NhanIdChiDinh_KhongPhaiTaiKhoanDangChon()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        rig.Chon(a);                                                // màn Tài khoản đang ở A, ribbon chọn B
        rig.RotMoListShop(rig.TaoCuaSo());

        await rig.Vm.MoListShopChoTaiKhoanAsync(b);

        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.Equal(b, rig.Vm.TaiKhoanCuaSoHoSoXem);
    }

    [Fact]
    public async Task ChayTuDong_XoaNhap_DongCuaSoXemCu_DoiThoatRoiMoLai_TruyenViecXoaNhap_ListShopOLai()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cuaSoCu = rig.TaoCuaSo();
        rig.RotMoListShop(cuaSoCu);
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);                 // "Mở list shop" để lại cửa sổ cũ
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        rig.TatSuKienThoatXem();
        var cuaSoMoi = rig.TaoCuaSo();
        var cuSongLucThan = true;
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            cuSongLucThan = cuaSoCu.Song;
            phien.Process = cuaSoMoi.TienTrinh;
            rig.Viec.Add(viec);
            var mot = new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "Shop không có bản nháp nào để xoá.");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
        };

        var (daChay, cau) = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);

        Assert.True(daChay);
        Assert.False(cuSongLucThan);                                  // cửa sổ cũ ĐÃ bị đóng trước khi thân chạy
        Assert.Equal(new[] { ViecQuanLySp.XoaNhap }, rig.Viec);
        Assert.StartsWith("Xoá bản nháp xong 1/1 shop", cau);
        // M-a: XOÁ BẢN NHÁP xong ⇒ cửa sổ xem (mang cờ xoá) bị ĐÓNG, không nằm lại (khác Đồng bộ / Gắn video — cửa sổ ở lại).
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);
        Assert.True(await DoiAsync(() => !cuaSoMoi.Song));
        Assert.Equal(ViecQuanLySp.XoaNhap, rig.Luot!.ViecHienTai);
    }

    [Fact]
    public async Task ChayTuDong_HuyBangToken_DungLuot_DongCuaSoXem_KhongMoGiKhiHuyTruoc()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var vao = new TaskCompletionSource();
        rig.RotQuanLySp(async (phien, viec, khoa, tienDo, khiXong, ct) =>
        {
            vao.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        });
        using var cts = new CancellationTokenSource();

        var chay = rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo, cts.Token);
        await vao.Task;
        cts.Cancel();
        var kq = await chay;

        Assert.True(kq.DaChay);
        Assert.Contains("Đã dừng", kq.Cau);
        Assert.False(rig.Vm.DangChayTuDong);

        // Token đã huỷ TRƯỚC khi bấm: không chạy gì ("Đã dừng"), thân KHÔNG chạy lần nữa.
        var soLanThan = rig.Viec.Count;
        using var daHuy = new CancellationTokenSource();
        daHuy.Cancel();
        var kq2 = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo, daHuy.Token);
        Assert.False(kq2.DaChay);
        Assert.Contains("Đã dừng", kq2.Cau);
        Assert.Equal(soLanThan, rig.Viec.Count);
    }

    [Fact]
    public async Task ChayTuDong_TaiKhoanVaoThang_BiChan_KhongChayGi()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("thang@mail.com", KieuDangNhap.VaoThang);
        rig.RotQuanLySp();

        var (daChay, cau) = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);

        Assert.False(daChay);
        Assert.Contains("Tự động Product Man", cau);
        Assert.Empty(rig.Viec);
        Assert.Null(rig.Luot);
    }

    [Fact]
    public async Task DongListShop_DongCuaSoXem_VaHuyLuotTuDongDangChay()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cs = rig.TaoCuaSo();
        rig.RotMoListShop(cs);
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);

        rig.Vm.DongListShop();
        for (var i = 0; i < 100 && rig.Vm.CuaSoHoSoXemDangMo; i++) { await Task.Delay(50); }

        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
    }

    [Fact]
    public async Task BamKhiLuotXemDangMoDo_ChoLuotCuThoatRoiChay_KhongTraDangBan()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        // "Mở list shop" đang kẹt (chờ đăng nhập) — thân tôn trọng token.
        var bat = new TaskCompletionSource();
        rig.Vm.ThanMoListShop = async (phien, login, ct) =>
        {
            bat.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        };
        var luotCu = rig.Vm.MoListShopChoTaiKhoanAsync(null, null);
        await bat.Task;
        Assert.True(rig.Vm.DangMoHoSoXem);
        rig.RotQuanLySp();
        var form = await rig.MoFormAsync(id);

        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.Video);
        await luotCu;

        Assert.Equal(new[] { ViecQuanLySp.Video }, rig.Viec);          // thân Quản lý SP ĐÃ chạy (không bị DangBan nuốt)
        Assert.StartsWith("Gắn video xong", form.TrangThai);
        Assert.False(rig.Vm.DangMoHoSoXem);
    }

    [Fact]
    public async Task Dung_HuyLuotDangChay_NutSangLai_CauDaDung()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        var batDau = new TaskCompletionSource();
        rig.RotQuanLySp(async (phien, viec, khoa, tienDo, khiXong, ct) =>
        {
            batDau.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        });
        var form = await rig.MoFormAsync(id);

        var chay = rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);
        await batDau.Task;
        Assert.True(form.DangChay);
        rig.Vm.DungQuanLySp();                                         // nút Dừng của ribbon
        await chay;

        Assert.False(form.DangChay);
        Assert.Equal("Đã dừng Đồng bộ SP.", form.TrangThai);
        Assert.False(rig.Vm.DangMoHoSoXem);
    }

    [Fact]
    public async Task NutViec_MoKhiDangChay_VaMoLaiKhiXong()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        var vaoThan = new TaskCompletionSource();
        var thaThan = new TaskCompletionSource();
        rig.RotQuanLySp(async (phien, viec, khoa, tienDo, khiXong, ct) =>
        {
            vaoThan.TrySetResult();
            await thaThan.Task;
            return new KetQuaQuanLySp([], 0, false, null, null);
        });
        var form = await rig.MoFormAsync(id);
        Assert.False(form.DangChay);
        Assert.False(rig.Vm.DangChayTuDong);
        var doi = 0;
        rig.Vm.TuDongDoi += () => Interlocked.Increment(ref doi);

        var chay = rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        await vaoThan.Task;
        Assert.True(form.DangChay);
        Assert.True(rig.Vm.DangChayTuDong);
        Assert.Equal(1, doi);

        // Chuẩn bị lại khi đang chạy (cùng tài khoản): giữ NGUYÊN lượt đang chạy, không dựng lượt mới.
        Assert.Null(rig.ChuanBiDangChon());
        Assert.Same(form, rig.Luot);

        // Một lượt một lúc: bấm việc thứ hai khi đang chạy ⇒ KHÔNG chạy, trả lý do (thân giả chỉ vào MỘT lần).
        var thuHai = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.Video);
        Assert.False(thuHai.DaChay);
        Assert.Contains("một lượt một lúc", thuHai.Cau);
        Assert.Equal([ViecQuanLySp.DongBo], rig.Viec);
        Assert.Equal(1, doi);                                          // từ chối không đổi cờ ⇒ không phát thêm

        thaThan.SetResult();
        var xong = await chay;
        Assert.True(xong.DaChay);
        Assert.False(form.DangChay);
        Assert.False(rig.Vm.DangChayTuDong);
        Assert.Equal(2, doi);
    }

    [Fact]
    public async Task LogProductMan_ChiSuKienDaChon_MoiSuKienMotDong_MotTienTo_KhongNhipTienDo_KhongChatterPhien()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        var log = new List<string>();
        rig.Vm.NhatKyTuDong += d => { lock (log) { log.Add(d); } };
        var tienDoRibbon = new List<string>();
        rig.RotQuanLySp((phien, viec, khoa, tienDo, khiXong, ct) =>
        {
            // Phiên giả phát đủ loại dòng như phiên thật (đi qua đúng callback log của host: "[Cửa sổ xem] " + m vào tệp, lọc vào log Product Man).
            var ghi = (Action<string>)typeof(OrdersBridgeSession).GetField("_log", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!;
            ghi("Đang mở trình duyệt, đăng nhập Shopee…");                                    // chatter ⇒ KHÔNG vào log
            ghi("[Quản lý SP — Gắn video] 3 shop — bắt đầu.");                                // host đã phát dòng mở lượt ⇒ KHÔNG
            ghi("[Quản lý SP — Gắn video 1/3] Shop Một: mở Chi tiết...");                      // bắt đầu shop ⇒ CÓ
            tienDo(new TienDoQuanLySp(1, 3, "Shop Một", "Đang gắn video: SP 1/100"));         // nhịp tiến độ ⇒ chỉ ribbon
            tienDo(new TienDoQuanLySp(1, 3, "Shop Một", "Đang gắn video: SP 2/100"));
            var m1 = new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "Gắn video xong: gắn 5");
            ghi("[Quản lý SP — Gắn video 1/3] Shop Một: XONG — Gắn video xong: gắn 5");        // kết quả đã phát từ baoShop ⇒ KHÔNG lặp
            khiXong(m1);
            ghi("Nghỉ ~60s trước shop kế...");                                                 // nghỉ ⇒ CÓ
            ghi("[Quản lý SP — Gắn video 2/3] Shop Hai: mở Chi tiết...");
            var m2 = new KetQuaQuanLySpMotShop("shop.hai", "Shop Hai", false, "Chưa mở app Shopee Upload");
            ghi("[Quản lý SP — Gắn video 2/3] Shop Hai: HỎNG — Chưa mở app Shopee Upload. Bỏ qua shop này, đi tiếp.");
            khiXong(m2);
            return Task.FromResult(new KetQuaQuanLySp([m1, m2], 3, false, "chưa mở app Shopee Upload", null));
        });
        var form = await rig.MoFormAsync(id);
        var chayTienDo = new List<string>();

        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.Video, CancellationToken.None, chayTienDo.Add);

        string[] dong;
        lock (log) { dong = log.ToArray(); }
        Assert.All(dong, d =>
        {
            Assert.StartsWith(XemLaneHost.TienToLogTuDong + " ", d);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(d, @"\[Tự động( Product Man)?\]"));         // MỘT tiền tố
            Assert.DoesNotContain("[Cửa sổ xem]", d);
        });
        Assert.Single(dong, d => d.Contains("Shop Một: mở Chi tiết"));                                                       // bắt đầu shop
        Assert.Single(dong, d => d.Contains("Shop Hai: mở Chi tiết"));
        Assert.Single(dong, d => d.Contains("Nghỉ ~60s"));
        Assert.Single(dong, d => d.Contains("Shop Một: xong — Gắn video xong: gắn 5"));                                       // kết quả: đúng MỘT dòng (host)
        Assert.Single(dong, d => d.Contains("Shop Hai: LỖI — Chưa mở app Shopee Upload"));
        Assert.Single(dong, d => d.Contains("Gắn video xong 1/3 shop, lỗi 1: Shop Hai") && d.Contains("DỪNG SỚM"));            // tổng kết một dòng
        Assert.Single(dong, d => d.Contains("mở list shop trên hồ sơ riêng"));                                               // mở lượt một dòng
        Assert.DoesNotContain(dong, d => d.Contains("SP 1/100") || d.Contains("SP 2/100"));                                  // nhịp tiến độ KHÔNG vào log
        Assert.DoesNotContain(dong, d => d.Contains("đăng nhập Shopee") || d.Contains("bắt đầu.") || d.Contains("XONG —") || d.Contains("HỎNG —"));
        Assert.Contains("[1/3] Shop Một: Đang gắn video: SP 2/100", chayTienDo);                                              // tiến độ sống vẫn tới dòng trạng thái ribbon
        Assert.StartsWith("Gắn video xong 1/3 shop, lỗi 1: Shop Hai", form.TrangThai);
        var nhat = Nhat(rig, "a@mail.com");                                                                                   // tệp / nhật ký xem-lane GIỮ NGUYÊN: vẫn đủ chatter
        Assert.Contains("[Tự động Product Man] Shop Một: xong", nhat);
        Assert.Contains("[Tự động Product Man] Shop Hai: LỖI", nhat);
        Assert.Contains("đăng nhập Shopee", nhat);
    }

    [Fact]
    public void DinhDangLogTuDong_MotTienToTuDong_TaiKhoanSauTienTo_VaLocDongPhien()
    {
        Assert.Equal("[Tự động] [a@m.com] Shop X: xong", XemLaneHost.DinhDangLogTuDong("a@m.com", "[Tự động Product Man] Shop X: xong"));
        Assert.Equal("[Tự động] [Tự xoá SP đang bán] lỗi: x", XemLaneHost.DinhDangLogTuDong(null, "[Tự xoá SP đang bán] lỗi: x"));
        Assert.True(XemLaneHost.LaDongSuKienTuDong("[Tự động Product Man] a"));
        Assert.True(XemLaneHost.LaDongSuKienTuDong("[Tự xoá SP đang bán] a"));
        Assert.False(XemLaneHost.LaDongSuKienTuDong("[Cửa sổ xem] Đang đăng nhập"));
        Assert.False(XemLaneHost.LaDongSuKienTuDong("Đã đóng cửa sổ list shop."));
        foreach (var co in new[] { "[Quản lý SP — Đồng bộ SP 2/9] Shop A: mở Chi tiết...", "Nghỉ ~75s trước shop kế...", "[Quản lý SP — X 1/2] A: Shopee đang giới hạn tần suất — chờ 10 phút rồi thử lại (lần chờ 1/3).", "Quản lý SP lỗi: nổ" })
            Assert.True(XemLaneHost.LaDongPhienDangGhi(co), co);
        foreach (var khong in new[] { "[Quản lý SP — X] 3 shop — bắt đầu.", "[Quản lý SP — X 1/3] A: XONG — ok", "[Quản lý SP — X 1/3] A: HỎNG — nổ", "[Quản lý SP — X 1/3] A: xác minh shop trước khi xoá SP đang bán...", "Đang đăng nhập" })
            Assert.False(XemLaneHost.LaDongPhienDangGhi(khong), khong);
    }

    [Fact]
    public async Task MoiLuot_KhoaMoi_VaLuotSauXoaBangCu()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.RotQuanLySp();
        var form = await rig.MoFormAsync(id);

        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);
        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);

        Assert.Equal(2, rig.Khoa.Count);
        Assert.NotEqual(rig.Khoa[0], rig.Khoa[1]);
    }

    [Fact]
    public async Task ThanNem_Loi_NutSangLai_CauLoi_KhongNemRaNgoai()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.RotQuanLySp((phien, viec, khoa, tienDo, khiXong, ct) => throw new InvalidOperationException("nổ"));
        var form = await rig.MoFormAsync(id);

        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);

        Assert.False(form.DangChay);
        Assert.Contains("nổ", form.TrangThai);
        Assert.False(rig.Vm.DangMoHoSoXem);
    }

    [Fact]
    public async Task LuotXemCuKhongThoat_QuaHan_BaoLoi_KhongChayThanMoi()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var truoc = XemLaneHost.HanChoLuotXemThoat;
        try
        {
            XemLaneHost.HanChoLuotXemThoat = TimeSpan.FromMilliseconds(150);
            var bat = new TaskCompletionSource();
            var thaCu = new TaskCompletionSource();
            // Thân cũ phớt lờ huỷ (kẹt) — mô phỏng lượt xem không thoát.
            rig.Vm.ThanMoListShop = async (phien, login, ct) => { bat.TrySetResult(); await thaCu.Task; return new OrdersBridgeSliceResult([], null, null, false, null); };
            var luotCu = rig.Vm.MoListShopChoTaiKhoanAsync(null, null);
            await bat.Task;
            rig.RotQuanLySp();
            var form = await rig.MoFormAsync(id);

            await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);

            Assert.Empty(rig.Viec);
            Assert.Contains("chưa thoát", form.TrangThai);
            Assert.False(form.DangChay);
            thaCu.SetResult();
            await luotCu;
        }
        finally { XemLaneHost.HanChoLuotXemThoat = truoc; }
    }

    // ═════════════ vòng sửa sau phản biện: H1 (Dừng lúc CHỜ lượt xem cũ) + L3 (form cũ của tài khoản khác) ═════════════

    [Theory]
    [InlineData("form")]
    [InlineData("dongListShop")]
    [InlineData("guard")]
    [InlineData("thoatApp")]
    public async Task H1_DungLucDangChoLuotXemCuThoat_ThanKhongBaoGioDuocGoi_VaThoatNgay(string cach)
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var truoc = XemLaneHost.HanChoLuotXemThoat;
        try
        {
            XemLaneHost.HanChoLuotXemThoat = TimeSpan.FromSeconds(30);   // dài: nếu Dừng không cắt được lúc chờ thì test treo tới hạn này
            var bat = new TaskCompletionSource();
            var thaCu = new TaskCompletionSource();
            rig.Vm.ThanMoListShop = async (phien, login, ct) => { bat.TrySetResult(); await thaCu.Task; return new OrdersBridgeSliceResult([], null, null, false, null); };   // lượt cũ phớt lờ huỷ
            var luotCu = rig.Vm.MoListShopChoTaiKhoanAsync(null, null);
            await bat.Task;
            rig.RotQuanLySp();
            var form = await rig.MoFormAsync(id);

            var chay = rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);
            var dl = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < dl && !form.DangChay) { await Task.Delay(10); }
            Assert.True(form.DangChay);
            await Task.Delay(100);                                              // đang nằm trong lúc chờ lượt cũ thoát
            Assert.False(chay.IsCompleted);

            switch (cach)
            {
                case "form": rig.Vm.DungQuanLySp(); break;
                case "dongListShop": rig.Vm.DongListShop(); break;
                case "guard": ((ICuaSoXemGuard)rig.Vm).DongCuaTaiKhoan(id); break;
                case "thoatApp": rig.Vm.Dispose(); break;
            }

            var xong = await Task.WhenAny(chay, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.True(xong == chay, "Dừng lúc chờ lượt xem cũ phải kết thúc lượt Quản lý SP ngay");
            Assert.Empty(rig.Viec);                                             // thân KHÔNG được gọi
            Assert.Empty(rig.Khoa);
            Assert.False(form.DangChay);
            Assert.Equal("Đã dừng Đồng bộ SP.", form.TrangThai);
            thaCu.SetResult();
            await luotCu;
            Assert.False(rig.Vm.DangMoHoSoXem);                                 // không có cửa sổ / khung nào được mở sau đó
        }
        finally { XemLaneHost.HanChoLuotXemThoat = truoc; }
    }

    [Fact]
    public async Task H1_DungCuaTaiKhoanKhac_KhongHuyLuotQuanLySpDangCho()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var khac = rig.ThemTaiKhoan("b@mail.com");
        rig.Chon(a);
        var ct = new TaskCompletionSource();
        rig.RotQuanLySp(async (phien, viec, khoa, tienDo, khiXong, token) =>
        {
            ct.TrySetResult();
            await Task.Delay(300, CancellationToken.None);
            token.ThrowIfCancellationRequested();
            return new KetQuaQuanLySp([], 0, false, null, null);
        });
        var form = await rig.MoFormAsync(a);
        var chay = rig.Vm.ChayQuanLySpAsync(a, ViecQuanLySp.DongBo);
        await ct.Task;
        ((ICuaSoXemGuard)rig.Vm).DongCuaTaiKhoan(khac);   // guard của tài khoản KHÁC
        await chay;
        Assert.DoesNotContain("Đã dừng", form.TrangThai);
    }

    [Fact]
    public async Task L3_FormCuCuaTaiKhoanTruoc_BamViec_BaoRoRang_KhongImLang()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        rig.RotQuanLySp();
        var formA = await rig.MoFormAsync(a);
        rig.Chon(b);
        rig.ChuanBiDangChon();                              // form A đang rảnh: form mới thuộc B thay VM
        var formB = rig.Luot!;
        Assert.NotSame(formA, formB);
        Assert.Equal(b, formB.AccountId);

        await rig.Vm.ChayQuanLySpAsync(a, ViecQuanLySp.DongBo);                  // chạy cho tài khoản A khi VM hiện tại thuộc B (form CŨ)
        await Task.Delay(100);

        Assert.Empty(rig.Viec);                                                  // không chạy gì
        Assert.Contains("thuộc tài khoản khác", rig.Vm.TrangThai);
        Assert.Contains("thuộc tài khoản khác", Nhat(rig, "a@mail.com"));
    }

    // ═════════════ Vòng sửa phản biện (2026-12-10): khoá xoá, đóng cửa sổ sau Xoá bản nháp, tài khoản không còn, kết cục Mở list shop ═════════════

    private static async Task<bool> DoiAsync(Func<bool> dieuKien, int ms = 5000)
    {
        var han = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < han) { if (dieuKien()) { return true; } await Task.Delay(20); }
        return dieuKien();
    }

    private static void DatCoXoaNhap(XemLaneHost vm, bool v)
        => typeof(XemLaneHost).GetField("_xemChoXoaNhap", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, v);

    [Fact]
    public async Task XoaNhap_CoCuaSoXoaChiTrongLuotXoa_DongBoVaMoListShopKhongCo()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var coLucThan = new List<(ViecQuanLySp, bool)>();
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            coLucThan.Add((viec, rig.Vm.CuaSoXemChoXoaNhap));
            phien.Process = rig.TaoCuaSo().TienTrinh;
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };

        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.Video);
        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);

        Assert.Equal(new[] { (ViecQuanLySp.DongBo, false), (ViecQuanLySp.Video, false), (ViecQuanLySp.XoaNhap, true) }, coLucThan.ToArray());
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);
        rig.RotMoListShop(rig.TaoCuaSo());
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);                      // Mở list shop không bao giờ mang cờ xoá
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
    }

    [Fact]
    public async Task XoaNhap_LoiVaDung_CungDongCuaSoXem()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cs = rig.TaoCuaSo();
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            phien.Process = cs.TienTrinh;
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, "Không đọc được shop nào."));   // lỗi trước khi chạy shop nào
        };
        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(await DoiAsync(() => !cs.Song));

        var cs2 = rig.TaoCuaSo();
        var batDau = new TaskCompletionSource();
        rig.Vm.ThanQuanLySp = async (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            phien.Process = cs2.TienTrinh;
            batDau.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        };
        using var huy = new CancellationTokenSource();
        var chay = rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap, huy.Token);
        await batDau.Task;
        huy.Cancel();
        await chay;
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);
        Assert.True(await DoiAsync(() => !cs2.Song));
    }

    [Fact]
    public async Task XoaNhap_KhungDangBan_KhongDongCuaSoCuaLuotKhac()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        // Một lượt xem KHÁC (Mở list shop) đang kẹt và không chịu thoát ⇒ lượt xoá hết hạn chờ, không chạy: không được đóng gì của lượt kia.
        var bat = new TaskCompletionSource();
        var thoat = new TaskCompletionSource();
        rig.Vm.ThanMoListShop = async (phien, login, ct) => { bat.TrySetResult(); await thoat.Task; return null!; };
        var luotCu = rig.Vm.MoListShopChoTaiKhoanAsync(null, null);
        await bat.Task;
        var cu = XemLaneHost.HanChoLuotXemThoat;
        XemLaneHost.HanChoLuotXemThoat = TimeSpan.FromMilliseconds(150);
        try
        {
            rig.RotQuanLySp();
            var (_, cau) = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);
            Assert.Contains("chưa thoát", cau);
            Assert.Empty(rig.Viec);
            Assert.True(rig.Vm.DangMoHoSoXem);                        // lượt cũ vẫn sống, không bị lượt xoá "đóng nhầm"
        }
        finally { XemLaneHost.HanChoLuotXemThoat = cu; thoat.TrySetResult(); await luotCu; }
    }

    [Fact]
    public async Task MoListShop_CuaSoCoCoXoa_KhongBaoGioDungLai_DongRoiMoMoiKhongCo()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cuaSoCu = rig.TaoCuaSo();
        rig.RotMoListShop(cuaSoCu);
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);
        rig.TatSuKienThoatXem();
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);

        // Đối chứng: không cờ ⇒ bấm lại chỉ đưa cửa sổ cũ lên trước (không mở lại, không giết).
        var (daMo0, cau0) = await rig.Vm.MoListShopChoTuDongAsync(id);
        Assert.True(daMo0);
        Assert.Contains("KHÔNG mở lại", cau0);
        Assert.True(cuaSoCu.Song);

        // Có cờ xoá (cửa sổ này được mở cho lượt Xoá bản nháp mà chưa kịp đóng): TỪ CHỐI dùng lại ⇒ đóng nó, mở cửa sổ MỚI không cờ.
        DatCoXoaNhap(rig.Vm, true);
        var cuaSoMoi = rig.TaoCuaSo();
        rig.RotMoListShop(cuaSoMoi);
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);
        Assert.True(await DoiAsync(() => !cuaSoCu.Song));
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(cuaSoMoi.Song);
    }

    [Fact]
    public async Task L_d_TaiKhoanDaChonKhongConTrongDanhSach_TuChoiRoRang_KhongRoiVeEditEmail()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        rig.Chon(a);                                                // màn Tài khoản đang ở A (EditEmail = a@mail.com)
        rig.Services.Accounts.Delete(b);                            // ribbon vẫn đang chọn B (đã bị xoá)
        rig.RotQuanLySp();
        var mo = new List<long?>();
        rig.Vm.ThanMoListShop = (phien, login, ct) => { mo.Add(1); return Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null)); };

        Assert.Equal(XemLaneHost.KhongConTaiKhoan, rig.Vm.ChuanBiLuotTuDong(b));
        var (daChay, cau) = await rig.Vm.ChayTuDongAsync(b, ViecQuanLySp.DongBo);
        var (daMo, cauMo) = await rig.Vm.MoListShopChoTuDongAsync(b);

        Assert.False(daChay);
        Assert.Equal(XemLaneHost.KhongConTaiKhoan, cau);
        Assert.False(daMo);
        Assert.Contains("không còn trong danh sách", cauMo);
        Assert.Empty(rig.Viec);
        Assert.Empty(mo);                                           // không phóng gì
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.Null(rig.Luot);
    }

    [Fact]
    public void L_c_AnhXaKetCucMoListShop_DangBanKhongPhaiDaMo_ConLaiDungNghia()
    {
        var map = (KieuKetCuc k, string? t) => XemLaneHost.AnhXaKetCucMoListShop(new KetCuc(k, t), "BUSY");
        var dangBan = map(KieuKetCuc.DangBan, "Tự động Product Man — Đồng bộ SP");
        Assert.False(dangBan.DaMo);
        Assert.Contains("Cửa sổ xem đang bận (Tự động Product Man — Đồng bộ SP)", dangBan.Cau);
        Assert.DoesNotContain("BUSY", dangBan.Cau);
        Assert.False(map(KieuKetCuc.KhongCoTaiKhoan, "chưa chọn tài khoản").DaMo);
        Assert.False(map(KieuKetCuc.BiHuy, null).DaMo);
        var loi = map(KieuKetCuc.Loi, "hỏng");
        Assert.False(loi.DaMo);
        Assert.Contains("hỏng", loi.Cau);
        var xong = map(KieuKetCuc.HoanTat, "ok");
        Assert.True(xong.DaMo);
        Assert.Equal("BUSY", xong.Cau);
        Assert.True(XemLaneHost.AnhXaKetCucMoListShop(null, null).DaMo);
    }

    [Fact]
    public async Task L_c_MoListShopChoTuDong_LuotXemKhacDangChay_BaoDangBan_KhongPhaiDaMo()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var bat = new TaskCompletionSource();
        var thoat = new TaskCompletionSource();
        rig.Vm.ThanMoListShop = async (phien, login, ct) => { bat.TrySetResult(); await thoat.Task; return null!; };
        var luotCu = rig.Vm.MoListShopChoTaiKhoanAsync(null, null);
        await bat.Task;
        try
        {
            var (daMo, cau) = await rig.Vm.MoListShopChoTuDongAsync(id);
            Assert.False(daMo);
            Assert.Contains("Cửa sổ xem đang bận", cau);
        }
        finally { thoat.TrySetResult(); await luotCu; }
    }

    [Fact]
    public async Task TienDoThat_ChayTuDongChuyenCauTungShopChoNguoiGoi()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            phien.Process = rig.TaoCuaSo().TienTrinh;
            tienDo(new TienDoQuanLySp(2, 5, "Shop Hai", "Đang đọc SP"));
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };
        var nhan = new List<string>();

        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo, CancellationToken.None, nhan.Add);

        Assert.Equal(new[] { "[2/5] Shop Hai: Đang đọc SP" }, nhan.ToArray());
    }
}
