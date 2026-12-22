using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>Host của cửa sổ list shop (làn Xem)</b> — MỘT instance cho cả process (cổng 47822 cố định, cả máy một cửa sổ xem). Trước đây nằm trong <c>AccountsViewModel</c> của check đơn
/// (<c>.HoSoXem/.QuanLySp/.MoShop/.Phien</c>); từ 10/12/2026 thuộc Product Man (plans/2026-12-10-cua-so-list-shop-ve-product-man.md). Check đơn KHÔNG còn dừng / đóng nó (bỏ H1).
/// <para>Chạy "Mở list shop" / "Mở shop" / "Tự động" (Đồng bộ · Gắn video · Xoá bản nháp) trên hồ sơ Brave THỨ HAI của tài khoản
/// (<c>BrowserProfilePaths.ForAccountXem</c>) + làn cầu nối <see cref="LanCauNoi.Xem"/> (cổng 47822), không mượn hồ sơ chính, không xin khoá xuyên máy.</para>
/// <para>Cài <see cref="IMoCuaSoXem"/> + <see cref="IAutoProductMan"/> (cho Product Man), <see cref="IMoShopXuLy"/> (giao thức cũ) và <see cref="ICuaSoXemGuard"/> (cho check đơn hỏi "cửa sổ này có đang giữ hồ sơ của tài khoản X không").
/// Phụ thuộc vào check đơn chỉ qua <see cref="IXemLaneServices"/>.</para>
/// <para>Chia file (partial): file này = KHUNG (<see cref="MoTrenHoSoXemAsync"/>, đóng cửa sổ, dọn tạm, dựng phiên); <c>.TuDong</c> = Tự động Product Man + cửa sổ tiến độ; <c>.MoShop</c> = Mở shop / mở trang; <c>.ListShop</c> = Mở list shop; <c>.HopDong</c> = cài hợp đồng Product Man.</para>
/// </summary>
public sealed partial class XemLaneHost : IMoShopXuLy, ICuaSoXemGuard, IDisposable
{
    private readonly IXemLaneServices _svc;

    public XemLaneHost(IXemLaneServices services)
    {
        _svc = services ?? throw new ArgumentNullException(nameof(services));
        _tepNhatKy = new XemLaneFileLog(_svc.ThuMucNhatKy);
        // Gán ở ctor (không phải field initializer): hàm chọn shop của Auto Upload là instance method.
        ThanAutoUploadPipeline = (phien, login, khoa, tienDo, khiXong, khiXacMinh, pipeline, ct) =>
            phien.ChayQuanLySpMoiShopAsync(login, ViecQuanLySp.UploadSp, khoa, tienDo, ct, khiXong, khiXacMinh, chonShop: ChonShopChoBangUpload, uploadPipeline: pipeline);
        DonTamLanXem = moc =>
        {
            OrdersBridgeSession.DonBanChepTamCuaLan(LanCauNoi.Xem, moc);
            if (_dangNhieuTienTrinh || ConWorkerSong()) return;
            for (var slot = 1; slot <= ChiaViecTienTrinh.TranTienTrinh; slot++)
                OrdersBridgeSession.DonBanChepTamCuaLan(LanCauNoi.XemWorker(slot), moc);
        };
        CuaSoDoi += KhiCuaSoDoiXoaLive;   // tự xoá SP đang bán xếp hàng chờ cửa sổ list shop của người dùng đóng thì chạy khi nó đóng
    }

    /// <summary>Nhật ký bền theo ngày của làn Xem (<see cref="IXemLaneServices.ThuMucNhatKy"/>); không có thư mục = không ghi.</summary>
    private readonly XemLaneFileLog _tepNhatKy;

    /// <summary>Email của dòng log có tài khoản gần nhất — dòng không gắn tài khoản (Đóng list shop...) mượn để file log vẫn có email.</summary>
    private string _emailLogGanNhat = string.Empty;

    // ═════════ Nhật ký / trạng thái phía PRODUCT MAN (không vào ActivityLog check đơn) ═════════

    /// <summary>Dòng trạng thái gần nhất của làn Xem (thay <c>BusyStatus</c> của check đơn).</summary>
    public string TrangThai { get; private set; } = string.Empty;

    /// <summary>Phát mỗi khi <see cref="TrangThai"/> đổi (luồng bất kỳ).</summary>
    public event Action<string>? TrangThaiDoi;

    /// <summary>Phát mỗi dòng nhật ký của làn Xem (luồng bất kỳ). Tệp nhật ký + <see cref="Trace"/> nhận đủ; log Product Man (<see cref="NhatKyTuDong"/>) chỉ nhận sự kiện đã chọn.</summary>
    public event Action<string>? NhatKyMoi;

    /// <summary>Phát khi cửa sổ xem mở / đóng / đang mở dở (để UI làm mới nút).</summary>
    public event Action? CuaSoDoi;

    private void DatTrangThai(string cau)
    {
        TrangThai = cau;
        try { TrangThaiDoi?.Invoke(cau); } catch { /* người nghe hỏng không được làm vỡ khung */ }
    }

    private void Log(string? taiKhoan, string cau, bool vaoLogProductMan = true)
    {
        var dong = string.IsNullOrWhiteSpace(taiKhoan) ? cau : $"[{taiKhoan}] {cau}";
        if (!string.IsNullOrWhiteSpace(taiKhoan)) { _emailLogGanNhat = taiKhoan!; }
        Trace.WriteLine("[XemLane] " + dong);
        _tepNhatKy.Ghi(string.IsNullOrWhiteSpace(taiKhoan) ? _emailLogGanNhat : taiKhoan, cau);
        if (vaoLogProductMan && LaDongSuKienTuDong(cau)) { PhatNhatKyTuDong(taiKhoan, cau); }
        try { NhatKyMoi?.Invoke(dong); } catch { /* người nghe hỏng không được làm vỡ khung */ }
    }

    private string EmailCua(long? id) => (id is long i ? _svc.GetAccount(i)?.Email : null) ?? string.Empty;

    private void BaoCoDoiCuaSo()
    {
        try { CuaSoDoi?.Invoke(); } catch { /* bỏ qua */ }
    }

    // ═════════ Trạng thái khung xem (ngăn RIÊNG — không dính ngăn chính của check đơn) ═════════

    /// <summary>Phiên cầu nối (làn Xem) của lượt xem đang chạy; null = không có.</summary>
    private OrdersBridgeSession? _xemPhien;

    /// <summary>Nguồn huỷ của lượt xem đang chạy (Dừng / Đóng list shop → cancel).</summary>
    private CancellationTokenSource? _xemCts;

    /// <summary>Đang chạy khung xem (từ lúc nhận lệnh tới khi thân lệnh xong) → chặn mở đúp.</summary>
    private bool _xemDangMo;

    /// <summary>Hoàn tất khi lượt xem đang chạy THOÁT HẲN (cuối <c>finally</c> của <see cref="MoTrenHoSoXemAsync"/>) — "Tự động" huỷ lượt cũ rồi chờ nó thoát trước khi mở lượt mới (kẻo bị <c>DangBan</c>).</summary>
    private TaskCompletionSource? _xemThoatTcs;

    /// <summary>Tên việc của lượt xem đang chạy — câu "đang bận" của lượt bấm đúp / Mở shop dùng.</summary>
    private string? _xemTenViec;

    /// <summary>Tài khoản của cửa sổ xem đang mở / đang mở dở; null = không có. Đặt TRƯỚC khi phóng trình duyệt.</summary>
    private long? _xemTaiKhoan;

    /// <summary>Shop Product Man (<c>sellerShopId</c>) mà "Mở shop" vừa đưa cửa sổ tới; null = không do "Mở shop" mở thành công. Product Man chỉ được mở link SP lên cửa sổ khi khớp shop này.</summary>
    private long? _xemSellerShopId;

    /// <summary>Tiến trình Brave của cửa sổ xem còn để lại cho người dùng thao tác.</summary>
    private Process? _xemCuaSo;

    /// <summary>
    /// Đường hồ sơ xem của lần <see cref="TaoPhienCauNoi"/> gần nhất. Sau lượt, <see cref="_xemPhien"/> bị thả nhưng cửa sổ còn:
    /// Dừng / Đóng list shop giải phóng đúng thư mục này khi không còn session (handle launcher đã exit thì Kill trượt).
    /// </summary>
    private string? _duongHoSoXem;

    /// <summary>
    /// CHỖ NỐI TEST: thay <see cref="OrdersBridgeSession.DongTrinhDuyetSach"/> khi còn phiên. Null = gọi thật
    /// (Kill handle rồi <see cref="OrdersBridgeSession.GiaiPhongHoSoXem"/>). Test đếm lần gọi, không chạy PowerShell.
    /// </summary>
    internal Action<OrdersBridgeSession>? DongTrinhDuyetCuaPhien { get; set; }

    /// <summary>
    /// CHỖ NỐI TEST: thay <see cref="OrdersBridgeSession.GiaiPhongHoSoXem"/> khi phiên đã thả. Null = gọi thật
    /// (<c>alsoMatchBridgeExtension: false</c>, không dấu giết cả máy).
    /// </summary>
    internal Action<string>? GiaiPhongHoSoXemCuaHost { get; set; }

    /// <summary>Còn cửa sổ Brave của hồ sơ xem đang sống không. Nuốt lỗi (property có thể bị binding đọc).</summary>
    public bool CuaSoHoSoXemDangMo
    {
        get
        {
            try { return _xemCuaSo is { HasExited: false }; }
            catch { return false; }
        }
    }

    /// <summary>Khung xem đang chạy (mở dở / chờ đăng nhập / chờ nhập mã) — chưa chắc đã có cửa sổ.</summary>
    internal bool DangMoHoSoXem => _xemDangMo;

    /// <summary>Tài khoản đang giữ cửa sổ xem (hoặc đang mở dở nó); null = không ai.</summary>
    internal long? TaiKhoanCuaSoHoSoXem => _xemTaiKhoan;

    /// <summary>Tài khoản đang được làn Xem / các worker của làn Xem sử dụng; null = rảnh.</summary>
    private long? TaiKhoanDangDungHienTai
    {
        get
        {
            if ((CuaSoHoSoXemDangMo || _xemDangMo) && _xemTaiKhoan is long idXem) return idXem;
            if (_quanLySpAccountId is long idQl) return idQl;
            if (_giuChoAccountId is long idGc) return idGc;
            if (_luotTuDong is { DangChay: true, AccountId: var idLuot }) return idLuot;
            return WorkerAccountIdHienTai();
        }
    }

    /// <summary>Email tài khoản đang giữ cửa sổ xem / worker (hoặc đang mở dở nó); null = không ai. Dùng để chống race theo Email với tab Marketing.</summary>
    public string? EmailTaiKhoanDangDung => TaiKhoanDangDungHienTai is long id ? _svc.GetAccount(id)?.Email : null;

    /// <summary>Ngăn xem đang có thứ gì cần đóng không: cửa sổ xem còn sống, khung đang mở dở, HOẶC còn cửa sổ worker đang mở.</summary>
    private bool NganXemDangDung => CuaSoHoSoXemDangMo || _xemDangMo || ConWorkerSong();

    /// <summary>Cửa sổ xem / worker / lượt tự động hiện thuộc về <paramref name="accountId"/>.</summary>
    private bool CuaSoHoSoXemThuocTaiKhoan(long accountId)
        => (_xemTaiKhoan == accountId && (CuaSoHoSoXemDangMo || _xemDangMo))
           || _quanLySpAccountId == accountId
           || _giuChoAccountId == accountId
           || (_luotTuDong is { DangChay: true } l && l.AccountId == accountId)
           || WorkerAccountIdHienTai() == accountId;

    /// <summary>CHỖ NỐI TEST: thân việc "Mở list shop". Mặc định = đường THẬT, phóng Brave. Test PHẢI thay bằng bản giả.</summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, CancellationToken, Task<OrdersBridgeSliceResult>> ThanMoListShop { get; set; }
        = (phien, login, ct) => phien.MoDenDanhSachShopAsync(login, napProductMan: true, ct);

    /// <summary>CHỖ NỐI TEST: đưa cửa sổ Brave của hồ sơ xem ra trước. Mặc định = <see cref="WindowFocus.BringToFront"/>.</summary>
    internal Action<Process?> DuaCuaSoXemLenTruoc { get; set; } = WindowFocus.BringToFront;

    /// <summary>
    /// Đã TỪNG có lượt xem chạy trong host này. Dọn bản chép tạm làn Xem chỉ khi cờ này bật: gốc tạm <c>od-ho-so-xem-*</c> là của CẢ MÁY — host chưa từng mở cửa sổ xem
    /// (host test, thoát app khi chưa mở gì) mà xoá nó thì có thể xoá bản chép của một cửa sổ xem đang chạy ở tiến trình khác. (Gate <c>_xemTungChay</c>.)
    /// </summary>
    private bool _xemTungChay;

    /// <summary>Cửa sổ xem hiện có được mở RIÊNG cho một lượt "Xoá bản nháp" (app-config có cờ <c>deleteDrafts</c> + khoá điều khiển) — KHÔNG BAO GIỜ dùng lại cho việc khác và bị ĐÓNG ngay khi lượt xoá kết thúc.</summary>
    private bool _xemChoXoaNhap;

    /// <summary>Cửa sổ xem hiện có đang mang quyền xoá bản nháp không (chỉ để test soi).</summary>
    internal bool CuaSoXemChoXoaNhap => _xemChoXoaNhap;

    /// <summary>CHỖ NỐI TEST: dọn bản chép extension tạm của làn Xem (có token Hub). Tham số = mốc UTC lúc lên lịch dọn: chỉ xoá thư mục tạo TRƯỚC mốc.</summary>
    internal Action<DateTime> DonTamLanXem { get; set; } = _ => { };

    /// <summary>CHỖ NỐI TEST: gọi ngay sau khi <see cref="TaoPhienCauNoi"/> dựng xong phiên (test cho phiên ném trước khi phóng Brave).</summary>
    internal Action<OrdersBridgeSession>? PhienCauNoiDuocDungChoTest { get; set; }

    private static string ThuongHoaChuDau(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];

    /// <summary>Câu phiên cầu nối về đăng nhập / OTP / captcha — vẫn lên ribbon khi cửa sổ tiến trình 1 mở lại.</summary>
    internal static bool LaCauDangNhapOtpCaptcha(string? m)
    {
        if (string.IsNullOrWhiteSpace(m)) return false;
        if (m.Contains("không captcha", StringComparison.OrdinalIgnoreCase)) return false;
        return m.Contains("đăng nhập", StringComparison.OrdinalIgnoreCase)
            || m.Contains("OTP", StringComparison.OrdinalIgnoreCase)
            || m.Contains("captcha", StringComparison.OrdinalIgnoreCase)
            || m.Contains("verify", StringComparison.OrdinalIgnoreCase)
            || m.Contains("nhập mã", StringComparison.OrdinalIgnoreCase)
            || m.Contains("mã xác minh", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Đuôi câu cho nhánh lỗi/captcha: HỎI tiến trình xem cửa sổ còn không rồi mới nói (xem phản biện 18/08/2026 của check đơn).</summary>
    private static string DuoiCauTheoCuaSo(OrdersBridgeSession phien)
    {
        bool conCuaSo;
        try { conCuaSo = phien.Process is { HasExited: false }; }
        catch { conCuaSo = false; }

        return conCuaSo
            ? " — cửa sổ Brave để nguyên để bạn xem nó đang kẹt ở đâu."
            : " — trình duyệt đã đóng, không còn cửa sổ nào để xem.";
    }

    private static void BaoKetCuc(Action<KetCuc>? baoKetCuc, KetCuc ketCuc)
    {
        if (baoKetCuc is null) { return; }
        try { baoKetCuc(ketCuc); }
        catch { /* callback của người gọi hỏng không được làm hỏng khung */ }
    }

    /// <summary>
    /// <b>Khung xem</b>: mở một lượt trên hồ sơ xem + làn Xem rồi để cửa sổ lại cho người dùng.
    /// <para><b>KHÔNG mượn hồ sơ chính</b>, <b>KHÔNG xin khoá xuyên máy</b> <c>orders:&lt;login&gt;</c> (xin khoá là SAI: phiên check đơn cùng máy giữ cùng khoá — hub cấp lại cho cùng <c>machine_id</c> rồi lượt nhả của bên đi trước xoá dòng của bên kia).</para>
    /// <para>Chỉ chốt trong chính ngăn xem: đang có lượt xem khác ⇒ <see cref="KieuKetCuc.DangBan"/>. Mở cho tài khoản khác khi cửa sổ cũ còn ⇒ cửa sổ cũ bị đóng (cả máy một cửa sổ xem, cổng cố định).</para>
    /// <para><paramref name="dungLaiCuaSoCungTaiKhoan"/> (chỉ "Mở list shop"): cửa sổ xem còn sống, đúng tài khoản này và không mang quyền xoá ⇒ chỉ đưa lên trước, không phóng lại, không giết.</para>
    /// </summary>
    internal async Task MoTrenHoSoXemAsync(
        string tenViec,
        string cauBatDau,
        string trangThaiBatDau,
        Func<OrdersBridgeSession, OrdersLoginParams, CancellationToken, Task<KetLuan>> than,
        long? accountIdChiDinh = null,
        Action<KetCuc>? baoKetCuc = null,
        bool dungLaiCuaSoCungTaiKhoan = false)
    {
        if ((accountIdChiDinh ?? _svc.DefaultAccountId) is not long accountId)
        {
            BaoKetCuc(baoKetCuc, new KetCuc(KieuKetCuc.KhongCoTaiKhoan, "chưa chọn tài khoản"));
            return;
        }

        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            // Tài khoản được chọn mà không còn trong danh sách (đã xoá sau khi chọn): TỪ CHỐI, không mở nhầm tài khoản khác.
            Log(null, KhongConTaiKhoan);
            DatTrangThai(KhongConTaiKhoan);
            BaoKetCuc(baoKetCuc, new KetCuc(KieuKetCuc.KhongCoTaiKhoan, KhongConTaiKhoan));
            return;
        }
        var email = acc.Email;

        if (_xemDangMo)
        {
            Log(email, $"Đang {ThuongHoaChuDau(_xemTenViec ?? tenViec)} rồi — đợi xong hoặc bấm 'Đóng list shop'.");
            BaoKetCuc(baoKetCuc, new KetCuc(KieuKetCuc.DangBan, _xemTenViec));
            return;
        }

        if (_svc.TaiKhoanDangChayMarketing(accountId))
        {
            const string cauMkt = "Tài khoản này đang chạy Marketing (KM / Combo / Flash Sale) — chờ xong hoặc bấm Dừng ở tab Marketing để tránh xung đột trên Shopee.";
            Log(email, cauMkt);
            DatTrangThai(cauMkt);
            BaoKetCuc(baoKetCuc, new KetCuc(KieuKetCuc.DangBan, "Marketing (KM / Combo / Flash Sale)"));
            return;
        }

        // Cửa sổ xem của CHÍNH tài khoản này còn sống ⇒ KHÔNG phóng lại (phóng lại = giết nó): người dùng hay dùng cửa sổ này cho việc thủ công dài.
        // Cửa sổ mang quyền xoá hoặc đang gắn proxy Gắn video thì không được dùng lại cho "Mở list shop" (phải đi IP máy).
        if (dungLaiCuaSoCungTaiKhoan && CuaSoHoSoXemDangMo && _xemTaiKhoan == accountId && !_xemChoXoaNhap && !_xemMoVoiProxy)
        {
            DuaCuaSoXemLenTruoc(_xemCuaSo);
            const string nhat = "Cửa sổ xem của tài khoản này đang mở — đưa lên trước, KHÔNG mở lại (muốn mở mới thì bấm 'Đóng list shop' trước).";
            Log(email, nhat);
            DatTrangThai(nhat);
            BaoKetCuc(baoKetCuc, new KetCuc(KieuKetCuc.HoanTat, nhat));
            return;
        }

        _xemDangMo = true;
        _xemThoatTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thoatTcs = _xemThoatTcs;
        _xemTungChay = true;
        _xemTenViec = tenViec;
        _xemSellerShopId = null;
        var cts = new CancellationTokenSource();
        _xemCts = cts;
        BaoCoDoiCuaSo();

        OrdersBridgeSession? session = null;
        var ketCuc = new KetCuc(KieuKetCuc.Loi, "lượt xem kết thúc mà không rõ lý do");
        try
        {
            // Cửa sổ xem CŨ (cả máy chỉ một cửa sổ xem): đóng, quên chủ — KHÔNG huỷ token (token vừa tạo là của lượt này).
            DongCuaSoHoSoXemCu();

            // Đặt TRƯỚC khi phóng: từ giây này cửa sổ "thuộc về" accountId và guard / nút Đóng thấy nó.
            _xemTaiKhoan = accountId;

            session = TaoPhienCauNoi(accountId, acc.PickupAddress, email);
            _xemPhien = session;

            Log(email, cauBatDau);
            DatTrangThai(trangThaiBatDau);

            var login = VaoThangBanHang.DungLoginChoVong(acc, _svc.Results);

            KetLuan ketLuan;
            try
            {
                ketLuan = await than(session, login, cts.Token);
            }
            finally
            {
                if (cts.IsCancellationRequested)
                {
                    // Đóng/Dừng giữa than: DongCuaSoHoSoXemCu đã quét và quên _duongHoSoXem. Brave có thể phóng
                    // (rồi fork, handle launcher đã exit) SAU lần quét đó — chỉ Kill khi HasExited == false thì
                    // cửa sổ mồ côi sống, lần Dừng sau không còn đường hồ sơ để quét. Quét lại đúng hồ sơ phiên
                    // (Kill handle còn sống rồi FreeProfile, không match shopee-orders). Seam test thay lời gọi thật.
                    try
                    {
                        if (session is { } phien)
                        {
                            if (DongTrinhDuyetCuaPhien is { } thay) thay(phien);
                            else phien.DongTrinhDuyetSach();
                        }
                    }
                    catch { /* bỏ qua */ }
                }
                else
                {
                    // Gán lại CẢ CẶP: đóng giữa lúc đang phóng thì Cu đã xoá chủ mà Process vừa được gán.
                    _xemCuaSo = session.Process;
                    _xemTaiKhoan = accountId;
                    TheoDoiCuaSoHoSoXemThoat(_xemCuaSo);
                }
                BaoCoDoiCuaSo();
            }

            Log(email, ketLuan.Nhat);
            DatTrangThai(ketLuan.TrangThai);
            ketCuc = new KetCuc(KieuKetCuc.HoanTat, ketLuan.Nhat);
        }
        catch (OperationCanceledException)
        {
            Log(email, $"Đã hủy {ThuongHoaChuDau(tenViec)}.");
            DatTrangThai($"Đã hủy {ThuongHoaChuDau(tenViec)}.");
            ketCuc = new KetCuc(KieuKetCuc.BiHuy, null);
        }
        catch (Exception ex)
        {
            Log(email, $"Lỗi {ThuongHoaChuDau(tenViec)}: " + ex.Message);
            DatTrangThai($"Lỗi {ThuongHoaChuDau(tenViec)}: " + ex.Message);
            ketCuc = new KetCuc(KieuKetCuc.Loi, ex.Message);
        }
        finally
        {
            // Nhả cổng 47822 (kênh WS chết dù cửa sổ còn sống; extension chỉ nối lại lúc lượt sau mở cổng).
            try { session?.Dispose(); } catch { /* bỏ qua */ }
            _xemPhien = null;
            try { cts.Dispose(); } catch { /* bỏ qua */ }
            if (ReferenceEquals(_xemCts, cts)) { _xemCts = null; }

            _xemDangMo = false;
            _xemTenViec = null;
            if (!CuaSoHoSoXemDangMo)
            {
                // Không còn cửa sổ nào (lỗi trước lúc mở / bị đóng giữa chừng): quên chủ + dọn bản chép tạm.
                _xemCuaSo = null;
                _xemTaiKhoan = null;
                _xemChoXoaNhap = false;
                _xemMoVoiProxy = false;
                KetThucPhienProxyGanVideoNeuKhongConCuaSo();
                DonTamLanXemNenSau();
            }
            BaoCoDoiCuaSo();

            // CUỐI CÙNG, sau mọi dọn dẹp.
            BaoKetCuc(baoKetCuc, ketCuc);
            thoatTcs.TrySetResult();
        }
    }

    /// <summary>Câu từ chối khi tài khoản chọn ở ô ribbon không còn trong danh sách.</summary>
    internal const string KhongConTaiKhoan = "Tài khoản đã chọn không còn trong danh sách (đã bị xoá?) — chọn lại tài khoản ở ô chọn rồi bấm lại.";

    /// <summary>Hạn chờ lượt xem cũ thoát hẳn sau khi huỷ. Lượt bị huỷ thoát trong vài giây; quá hạn là có gì đó kẹt.</summary>
    internal static TimeSpan HanChoLuotXemThoat { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Chờ lượt xem đang chạy (nếu có) THOÁT HẲN. <c>true</c> = không còn lượt nào; <c>false</c> = quá hạn mà vẫn chưa thoát. Gọi sau <see cref="DongCuaSoHoSoXem"/>.</summary>
    internal async Task<bool> ChoLuotXemThoatAsync(CancellationToken ct = default)
    {
        if (!_xemDangMo || _xemThoatTcs is not { } tcs) { return true; }
        var xong = await Task.WhenAny(tcs.Task, Task.Delay(HanChoLuotXemThoat, ct)).ConfigureAwait(true);
        return ReferenceEquals(xong, tcs.Task) || !_xemDangMo;
    }

    /// <summary>
    /// <b>Huỷ lượt xem đang chạy + đóng cửa sổ xem</b> — đường của "Đóng list shop" / Dừng của Product Man và của việc thoát app. Dọn bản chép extension tạm của làn Xem (nền, best-effort) để token Hub không nằm lại.
    /// Huỷ token TRƯỚC, rồi mới giết Brave / giải phóng hồ sơ (dọn có thể vài giây).
    /// </summary>
    internal void DongCuaSoHoSoXem()
    {
        try { _xemCts?.Cancel(); } catch { /* bỏ qua */ }
        DongMoiWorkerTienTrinh();
        DongCuaSoHoSoXemCu();
        KetThucPhienProxyGanVideoNeuKhongConCuaSo();
        DonTamLanXemNenSau();
    }

    /// <summary>
    /// CHỈ đóng cửa sổ xem còn sót rồi quên chủ — không huỷ token (khung cần đúng phần này lúc mở lượt mới).
    /// Còn phiên thì <see cref="OrdersBridgeSession.DongTrinhDuyetSach"/> (Kill handle rồi quét đúng hồ sơ phiên, không match <c>shopee-orders</c>).
    /// Phiên đã thả mà cửa sổ để lại: Kill handle nếu còn sống, rồi <see cref="OrdersBridgeSession.GiaiPhongHoSoXem"/> theo đường đã nhớ — không dùng <c>FreeProfile</c> theo làn (dấu giết cả máy).
    /// </summary>
    private void DongCuaSoHoSoXemCu()
    {
        // Kill handle còn sống (launcher). HasExited thì bỏ qua — Brave fork sống ở PID khác, bước giải phóng hồ sơ bắt.
        try { if (_xemPhien?.Process is { HasExited: false } dangMo) dangMo.Kill(entireProcessTree: true); }
        catch { /* bỏ qua */ }
        try { if (_xemCuaSo is { HasExited: false } cua) cua.Kill(entireProcessTree: true); }
        catch { /* bỏ qua */ }

        var hoSo = _duongHoSoXem;
        var email = EmailCua(_xemTaiKhoan);
        if (_xemPhien is { } phien)
        {
            try
            {
                if (DongTrinhDuyetCuaPhien is { } thay) thay(phien);
                else phien.DongTrinhDuyetSach();
            }
            catch { /* bỏ qua */ }
        }
        else if (!string.IsNullOrWhiteSpace(hoSo))
        {
            try
            {
                if (GiaiPhongHoSoXemCuaHost is { } thay) thay(hoSo);
                else OrdersBridgeSession.GiaiPhongHoSoXem(hoSo, m => Log(email, "[Cửa sổ xem] " + m));
            }
            catch { /* bỏ qua */ }
        }

        _xemCuaSo = null;
        _xemTaiKhoan = null;
        _xemChoXoaNhap = false;   // cửa sổ mang quyền xoá đã đóng / quên chủ: lượt kế phải mở bản mới (không cờ)
        _xemMoVoiProxy = false;
        _duongHoSoXem = null;
        KetThucPhienProxyGanVideoNeuKhongConCuaSo();
        BaoCoDoiCuaSo();
    }

    /// <summary>
    /// Dọn bản chép tạm làn Xem trong nền, best-effort. Bỏ qua khi host chưa từng chạy lượt xem (<c>_xemTungChay</c>) / lượt khác đang mở / cửa sổ còn sống.
    /// Quyết định TRÊN LUỒNG UI (nơi các trường này được ghi); mốc <c>moc</c> chặn khe còn lại: lượt mở xen vào SAU lúc này tạo thư mục mới hơn mốc ⇒ sống sót.
    /// </summary>
    private void DonTamLanXemNenSau()
    {
        if (!_xemTungChay || _xemDangMo || CuaSoHoSoXemDangMo || ConWorkerSong()) { return; }
        if (_dangNhieuTienTrinh) { return; }
        var don = DonTamLanXem;
        var moc = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            try { don(moc); }
            catch { /* best-effort */ }
        });
    }

    /// <summary>Người dùng tự bấm X ⇒ quên cửa sổ, báo đổi, dọn bản chép tạm. Chốt danh tính: chỉ dọn khi <c>_xemCuaSo</c> VẪN là tiến trình vừa thoát.</summary>
    private void TheoDoiCuaSoHoSoXemThoat(Process? p)
    {
        if (p is null) { return; }
        try
        {
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => XemLaneUi.Chay(() =>
            {
                if (!ReferenceEquals(_xemCuaSo, p)) { return; }
                _xemCuaSo = null;
                if (!_xemDangMo) { _xemTaiKhoan = null; _xemChoXoaNhap = false; _xemMoVoiProxy = false; }
                KetThucPhienProxyGanVideoNeuKhongConCuaSo();
                BaoCoDoiCuaSo();
                DonTamLanXemNenSau();
            });
        }
        catch { /* tiến trình có thể đã chết / không gắn được */ }
    }

    /// <summary>
    /// Dựng <see cref="OrdersBridgeSession"/> làn Xem. Hồ sơ = <c>BrowserProfilePaths.ForAccountXem(BaseDir, id, BrowserLocator.LoaiHoSo)</c> — GIỮ NGUYÊN công thức cũ
    /// (baseDir = <c>dirname(Database.Path)</c> của check đơn): lệch hồ sơ nghĩa là mở NHẦM profile, mất cookie, đăng nhập lại từ đầu.
    /// </summary>
    private OrdersBridgeSession TaoPhienCauNoi(long accountId, string? province, string email)
    {
        var userDataDir = BrowserProfilePaths.ForAccountXem(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo);
        _duongHoSoXem = userDataDir;
        OrdersBridgeSession? phien = null;
        phien = new OrdersBridgeSession(userDataDir,
            m =>
            {
                Log(email, "[Cửa sổ xem] " + m);   // tệp nhật ký + Trace: đủ mọi dòng
                PhatDongPhien(email, m);           // log Product Man: chỉ sự kiện đã chọn (bắt đầu shop, nghỉ / chờ, lỗi cả lượt…)
                // Đăng nhập / mã OTP / captcha có thể kéo dài vài phút: dòng mới nhất hiện ở trạng thái (ribbon Product Man) — chỉ khi lượt còn chạy, kẻo đè câu kết cục.
                // Lượt nhiều tiến trình: chặn câu [Cửa sổ xem] đè ribbon sau khi đã nạp lưới, TRỪ đăng nhập / OTP / captcha
                // (kể cả lúc mở lại cửa sổ tiến trình 1 sau khi chép hồ sơ).
                if (_xemDangMo && (!_dangNhieuTienTrinh || !_daNapLuoiVaCoCauTienDo || LaCauDangNhapOtpCaptcha(m))) { DatTrangThai("[Cửa sổ xem] " + m); }
            }, _svc.InvoiceDir, province,
            onShopListRead: shops => _svc.OnShopListRead(accountId, shops, phien?.DanhSachShopDayDu ?? true),
            // Cấu hình Hub cấp cho extension Product Man (phiên làn Xem nạp Product Man) — hỏi TƯƠI mỗi lần phóng.
            layCauHinhHub: () => _svc.LayCauHinhHub(),
            onProductCountRead: (shopLogin, tongSp, gioiHanSp) =>
                _svc.OnProductCount(accountId, shopLogin, tongSp, gioiHanSp, m => Log(email, m)),
            lan: LanCauNoi.Xem,
            layProxyServer: LayProxyUrlChoPhienXem);
        Interlocked.Increment(ref _soLanTaoPhienXem);
        PhienCauNoiDuocDungChoTest?.Invoke(phien);
        return phien;
    }

    // ═════════ ICuaSoXemGuard — check đơn hỏi trước khi đụng hồ sơ ═════════

    /// <inheritdoc/>
    public bool ThuocTaiKhoan(long accountId) => CuaSoHoSoXemThuocTaiKhoan(accountId);

    /// <inheritdoc/>
    public void DongCuaTaiKhoan(long accountId)
    {
        try
        {
            HuyQuanLySp(accountId);   // lượt tự động của tài khoản này (kể cả lúc còn CHỜ lượt xem cũ thoát — chưa có cửa sổ nào để đóng)
            if (!CuaSoHoSoXemThuocTaiKhoan(accountId)) { return; }
            if (WorkerAccountIdHienTai() == accountId) { DongMoiWorkerTienTrinh(); }
            if (_xemTaiKhoan == accountId && (CuaSoHoSoXemDangMo || _xemDangMo)) { DongCuaSoHoSoXem(); }
        }
        catch { /* best-effort */ }
    }

    /// <summary>
    /// Thoát app: huỷ lượt tự động + đóng cửa sổ xem (giết Brave làn Xem + dọn bản chép tạm). Idempotent, không ném. Job Object <c>KILL_ON_JOB_CLOSE</c> vẫn là lưới cuối nếu app chết cứng.
    /// Chỉ làm khi ngăn xem THẬT SỰ đang dùng (host chưa mở gì thì không đụng gốc tạm dùng chung của cả máy).
    /// </summary>
    public void Dispose()
    {
        try
        {
            ChoLuotXoaKhiThoat();   // đang giữa lượt xoá SP đang bán: huỷ + chờ CÓ HẠN extension báo kết thúc (kẻo SP đã xoá mà Hub không biết)
            HuyQuanLySp();
            DongMoiWorkerTienTrinh();
            if (NganXemDangDung) { DongCuaSoHoSoXem(); }
            KetThucPhienProxyGanVideo();
        }
        catch { /* bỏ qua khi thoát */ }
    }
}
