using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing;

/// <summary>
/// <b>Host của Tab Marketing (làn thứ 3, cổng 47823)</b> — một thể hiện cho cả tiến trình.
/// <para>Chạy KM của Shop, Combo Khuyến Mãi, Flash Sale (cả bấm tay lẫn lịch tự động cả ngày) và Dò DOM chẩn đoán
/// trên hồ sơ Brave RIÊNG (<c>BrowserProfilePaths.ForAccountMarketing</c>) + làn cầu nối <see cref="LanCauNoi.Marketing"/>
/// (cổng 47823) — <b>độc lập 100% với Check đơn</b> (không tạm dừng check đơn, không xin khoá xuyên máy
/// <c>orders:&lt;login&gt;</c>, không xin/trả khung Hub).</para>
/// <para>Phối hợp với Product Man (làn Xem) qua chốt theo tài khoản (<see cref="IMarketingServices.TaiKhoanDangBanBenProductMan"/>
/// và <see cref="ICuaSoXemGuard"/>): bảo đảm tối đa 2 phiên Shopee/tài khoản (Check đơn + 1 trong 2) để tránh race
/// dữ liệu/SSO/anti-bot, nhưng 2 tài khoản KHÁC nhau vẫn chạy song song thoải mái.</para>
/// </summary>
public sealed partial class MarketingHost : ICuaSoXemGuard, IDisposable
{
    private readonly IMarketingServices _svc;
    private readonly MarketingFileLog _log;
    private readonly KmTienDoStore _tienDo;
    private readonly FlashSkuProgressStore _skuProgress;
    private readonly Timer? _timerLich;
    private bool _disposed;

    public MarketingHost(IMarketingServices services, bool batLichTuDong = true)
    {
        _svc = services ?? throw new ArgumentNullException(nameof(services));
        _log = new MarketingFileLog(_svc.ThuMucNhatKy, () => GioHienTai());
        _tienDo = new KmTienDoStore(() => _svc.ThuMucTrangThai, m => GhiLog(null, m));
        _skuProgress = new FlashSkuProgressStore(() => _svc.ThuMucTrangThai, m => GhiLog(null, m));

        if (batLichTuDong)
        {
            // Nhịp 60 giây: bắt đầu sau 30 giây kể từ lúc mở app để UI + đồng bộ Hub kịp ổn định.
            _timerLich = new Timer(_ => _ = NhipTimerLichAsync(), null,
                TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60));
        }
    }

    /// <summary>Nhật ký bền + bộ đệm theo tài khoản cho ô Log của <see cref="MarketingView"/>.</summary>
    public MarketingFileLog LogStore => _log;

    /// <summary>Kho tiến độ shop đã xong (internal cho test).</summary>
    internal KmTienDoStore TienDoStore => _tienDo;

    /// <summary>Kho tiến độ SP đã chạy Flash Sale chế độ Theo SKU (internal cho test).</summary>
    internal FlashSkuProgressStore SkuProgressStore => _skuProgress;

    /// <summary>CHỖ NỐI TEST: đồng hồ hệ thống (mặc định <c>DateTime.Now</c>).</summary>
    internal Func<DateTime> GioHienTai { get; set; } = () => DateTime.Now;

    /// <summary>Dòng trạng thái gần nhất của làn Marketing.</summary>
    public string TrangThai { get; private set; } = string.Empty;

    /// <summary>Phát mỗi khi <see cref="TrangThai"/> hoặc cờ <see cref="DangChay"/> đổi.</summary>
    public event Action<string>? TrangThaiDoi;

    /// <summary>Phát khi trạng thái chạy / cửa sổ đổi (để UI làm mới nút Dừng / Đóng cửa sổ / danh sách tài khoản).</summary>
    public event Action? CuaSoDoi;

    /// <summary>Phát khi một lượt Marketing cho <c>accountId</c> vừa kết thúc và đóng cửa sổ — để Product Man (hàng Tự xoá SP) đánh thức ngay.</summary>
    public event Action<long>? TaiKhoanXong;

    /// <summary>Phát khi tiến độ chương trình của một shop thay đổi (để bảng 4 cột ở <see cref="MarketingView"/> cập nhật live).</summary>
    public event Action<long, string, LoaiChuongTrinh, bool, int?>? ShopProgramChanged;

    /// <summary>Phát khi danh sách shop của tài khoản vừa được đọc lại từ picker.</summary>
    public event Action<long>? ShopListChanged;

    /// <summary>Phát khi cấu hình <c>km_config</c> của một tài khoản vừa thay đổi (lưu form hoặc chốt mốc chạy).</summary>
    public event Action<long>? KmConfigChanged;

    // ═════════ Trạng thái khung Marketing (làn riêng — cổng 47823) ═════════

    private readonly object _stateLock = new();
    private OrdersBridgeSession? _phien;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _ctsChuoiTay;
    private bool _dangChay;
    private bool _dangChayChuoiTay;
    private string? _tenViec;
    private long? _taiKhoanDangChay;
    private Process? _cuaSo;
    private bool _tungChay;

    /// <summary>Làn Marketing đang chạy lượt (tay hoặc tự động).</summary>
    public bool DangChay
    {
        get { lock (_stateLock) { return _dangChay; } }
    }

    /// <summary>Làn Marketing đang chạy chuỗi tay nhiều mục ("Chạy đã chọn").</summary>
    public bool DangChayChuoiTay
    {
        get { lock (_stateLock) { return _dangChayChuoiTay; } }
    }

    /// <summary>Làn Marketing đang bận chạy (một lượt đơn hoặc giữa các mục của chuỗi tay).</summary>
    public bool DangBanChay
    {
        get { lock (_stateLock) { return _dangChay || _dangChayChuoiTay; } }
    }

    /// <summary>Tài khoản đang chạy / giữ cửa sổ Marketing; null = rảnh.</summary>
    public long? TaiKhoanDangChay
    {
        get { lock (_stateLock) { return _taiKhoanDangChay; } }
    }

    /// <summary>Tên việc đang chạy (vd "KM của Shop", "Combo Khuyến Mãi", "Flash Sale"); null = rảnh.</summary>
    public string? TenViecDangChay
    {
        get { lock (_stateLock) { return _tenViec; } }
    }

    /// <summary>Còn cửa sổ Brave của làn Marketing đang sống không.</summary>
    public bool CuaSoDangMo
    {
        get
        {
            try { return _cuaSo is { HasExited: false }; }
            catch { return false; }
        }
    }

    /// <summary>Có thứ gì đang chạy hoặc cửa sổ còn sống cần đóng không.</summary>
    public bool NganMarketingDangDung
    {
        get
        {
            bool dangBan;
            lock (_stateLock) { dangBan = _dangChay || _dangChayChuoiTay; }
            return dangBan || CuaSoDangMo;
        }
    }

    /// <summary>CHỖ NỐI TEST: dọn bản chép extension tạm của làn Marketing.</summary>
    internal Action<DateTime> DonTamLanMarketing { get; set; }
        = moc => OrdersBridgeSession.DonBanChepTamCuaLan(LanCauNoi.Marketing, moc);

    /// <summary>CHỖ NỐI TEST: gọi ngay sau khi <see cref="TaoPhienCauNoi"/> dựng xong phiên.</summary>
    internal Action<OrdersBridgeSession>? PhienCauNoiDuocDungChoTest { get; set; }

    private void DatTrangThai(string cau)
    {
        TrangThai = cau;
        try { TrangThaiDoi?.Invoke(cau); } catch { /* người nghe hỏng không được làm vỡ khung */ }
    }

    internal void GhiLog(string? email, string cau)
    {
        var dong = string.IsNullOrWhiteSpace(email) ? cau : $"[{email}] {cau}";
        Trace.WriteLine("[Marketing] " + dong);
        _log.Append(email, cau);
    }

    private void BaoCuaSoDoi()
    {
        try { CuaSoDoi?.Invoke(); } catch { /* bỏ qua */ }
    }

    private static string ThuongHoaChuDau(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];

    /// <summary>
    /// <b>Khung chạy trên làn Marketing</b>: mở Brave sạch trên <c>profiles/marketing/&lt;id&gt;-&lt;kind&gt;</c>
    /// + cổng <c>47823</c>, KHÔNG đụng check đơn, KHÔNG xin khoá xuyên máy, và đóng cửa sổ khi xong.
    /// </summary>
    internal async Task<KetCucMarketing> MoTrenHoSoMarketingAsync(
        long accountId,
        string tenViec,
        string cauBatDau,
        string trangThaiBatDau,
        Func<OrdersBridgeSession, OrdersLoginParams, CancellationToken, Task<KetLuanMarketing>> than,
        Action<IReadOnlyList<ShopListItem>>? khiDocShopList = null,
        bool dongCuaSoKhiXong = true,
        bool tuChuoiTay = false)
    {
        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            const string cau = "Tài khoản không còn trong danh sách.";
            GhiLog(null, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.KhongCoTaiKhoan, cau);
        }
        var email = acc.Email;

        if (VaoThangBanHang.CauChanTinhNang(acc.KieuDangNhap, tenViec) is { } cauChan)
        {
            GhiLog(email, cauChan);
            DatTrangThai(cauChan);
            return new KetCucMarketing(KieuKetCucMarketing.BiChanTinhNang, cauChan);
        }

        if (_svc.TaiKhoanDangBanBenProductMan(accountId))
        {
            var cau = $"Tài khoản {email} đang mở/chạy trên Product Man (cửa sổ list shop) — đóng bên Product Man hoặc chọn tài khoản khác để tránh xung đột trên Shopee.";
            GhiLog(email, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.BanBenProductMan, cau);
        }

        CancellationTokenSource? cts = null;
        string? viecDangBan = null;
        var daGiu = false;
        lock (_stateLock)
        {
            if (_dangChay || (!tuChuoiTay && _dangChayChuoiTay))
            {
                viecDangBan = _tenViec;
            }
            else
            {
                _dangChay = true;
                _tungChay = true;
                _tenViec = tenViec;
                _taiKhoanDangChay = accountId;
                var ctsChuoi = tuChuoiTay ? _ctsChuoiTay : null;
                cts = ctsChuoi is not null
                    ? CancellationTokenSource.CreateLinkedTokenSource(ctsChuoi.Token)
                    : new CancellationTokenSource();
                _cts = cts;
                daGiu = true;
            }
        }
        if (!daGiu || cts is null)
        {
            var cau = $"Marketing đang chạy {viecDangBan ?? "một lượt khác"} — đợi xong hoặc bấm Dừng.";
            GhiLog(email, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.DangBan, viecDangBan);
        }
        BaoCuaSoDoi();

        OrdersBridgeSession? session = null;
        var ketCuc = new KetCucMarketing(KieuKetCucMarketing.Loi, "lượt kết thúc không rõ lý do");
        try
        {
            DongCuaSoCu();
            session = TaoPhienCauNoi(accountId, acc.PickupAddress, email, khiDocShopList);
            _phien = session;

            GhiLog(email, cauBatDau);
            DatTrangThai(trangThaiBatDau);

            var login = VaoThangBanHang.DungLoginChoVong(acc, _svc.Results);

            KetLuanMarketing ketLuan;
            try
            {
                ketLuan = await than(session, login, cts.Token);
            }
            finally
            {
                if (dongCuaSoKhiXong || cts.IsCancellationRequested)
                {
                    try { session.DongTrinhDuyetSach(); } catch { /* bỏ qua */ }
                    try { if (session.Process is { HasExited: false } p) { p.Kill(entireProcessTree: true); } }
                    catch { /* bỏ qua */ }
                    _cuaSo = null;
                }
                else
                {
                    _cuaSo = session.Process;
                    TheoDoiCuaSoThoat(_cuaSo);
                }
            }

            GhiLog(email, ketLuan.Nhat);
            DatTrangThai(ketLuan.TrangThai);
            ketCuc = new KetCucMarketing(KieuKetCucMarketing.HoanTat, ketLuan.Nhat, DungChuoi: ketLuan.DungChuoi);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            var cau = $"Đã dừng {ThuongHoaChuDau(tenViec)}.";
            GhiLog(email, cau);
            DatTrangThai(cau);
            ketCuc = new KetCucMarketing(KieuKetCucMarketing.BiHuy, cau, DungChuoi: true);
        }
        catch (Exception ex)
        {
            var cau = $"Lỗi {ThuongHoaChuDau(tenViec)}: {ex.Message}";
            GhiLog(email, cau);
            DatTrangThai(cau);
            ketCuc = new KetCucMarketing(KieuKetCucMarketing.Loi, ex.Message, DungChuoi: true);
        }
        finally
        {
            try { session?.Dispose(); } catch { /* bỏ qua */ }
            _phien = null;
            try { cts.Dispose(); } catch { /* bỏ qua */ }

            bool canEmitXong;
            bool shouldClean;
            var conCuaSo = CuaSoDangMo;
            lock (_stateLock)
            {
                if (ReferenceEquals(_cts, cts)) { _cts = null; }
                _dangChay = false;
                _tenViec = null;
                canEmitXong = !_dangChayChuoiTay;
                shouldClean = !_dangChayChuoiTay && !conCuaSo;
                if (shouldClean)
                {
                    _cuaSo = null;
                    _taiKhoanDangChay = null;
                }
            }
            if (shouldClean) { DonTamNenSau(); }
            BaoCuaSoDoi();
            if (canEmitXong)
            {
                try { TaiKhoanXong?.Invoke(accountId); } catch { /* bỏ qua */ }
            }
        }

        return ketCuc;
    }

    /// <summary>Xóa toàn bộ tiến độ, bộ đếm lượt ngày và mốc log chờ Product Man của một tài khoản (khi xóa tài khoản hoặc đổi tên đăng nhập).</summary>
    public void XoaTienDoTaiKhoan(long accountId)
    {
        _tienDo.XoaTaiKhoan(accountId);
        _skuProgress.XoaTaiKhoan(accountId);
        lock (_stateLock)
        {
            foreach (var k in _soLuotDaMoTrongNgay.Keys.Where(k => k.AccountId == accountId).ToList())
            {
                _soLuotDaMoTrongNgay.Remove(k);
            }
            _mocLogChoPm.Remove(accountId);
        }
    }

    /// <summary>Dừng lượt Marketing đang chạy và đóng cửa sổ Brave làn Marketing.</summary>
    public void Dung()
    {
        CancellationTokenSource? ctsChuoi;
        CancellationTokenSource? cts;
        lock (_stateLock)
        {
            ctsChuoi = _ctsChuoiTay;
            cts = _cts;
        }
        try { ctsChuoi?.Cancel(); } catch { /* bỏ qua */ }
        try { cts?.Cancel(); } catch { /* bỏ qua */ }
        DongCuaSoCu();
        DonTamNenSau();
    }

    private void DongCuaSoCu()
    {
        var dangMo = _phien?.Process;
        try { if (dangMo is { HasExited: false }) { dangMo.Kill(entireProcessTree: true); } }
        catch { /* bỏ qua */ }

        try { if (_cuaSo is { HasExited: false }) { _cuaSo.Kill(entireProcessTree: true); } }
        catch { /* bỏ qua */ }

        lock (_stateLock)
        {
            _cuaSo = null;
            if (!_dangChay && !_dangChayChuoiTay) { _taiKhoanDangChay = null; }
        }
        BaoCuaSoDoi();
    }

    private void DonTamNenSau()
    {
        bool boQua;
        lock (_stateLock) { boQua = !_tungChay || _dangChay || _dangChayChuoiTay; }
        if (boQua || CuaSoDangMo) { return; }
        var don = DonTamLanMarketing;
        var moc = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            try { don(moc); }
            catch { /* best-effort */ }
        });
    }

    private void TheoDoiCuaSoThoat(Process? p)
    {
        if (p is null) { return; }
        try
        {
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => MarketingUi.Chay(() =>
            {
                if (!ReferenceEquals(_cuaSo, p)) { return; }
                lock (_stateLock)
                {
                    _cuaSo = null;
                    if (!_dangChay && !_dangChayChuoiTay) { _taiKhoanDangChay = null; }
                }
                BaoCuaSoDoi();
                DonTamNenSau();
            });
        }
        catch { /* bỏ qua */ }
    }

    private OrdersBridgeSession TaoPhienCauNoi(
        long accountId, string? province, string email,
        Action<IReadOnlyList<ShopListItem>>? khiDocShopList)
    {
        var userDataDir = BrowserProfilePaths.ForAccountMarketing(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo);
        OrdersBridgeSession? phien = null;
        phien = new OrdersBridgeSession(
            userDataDir,
            m =>
            {
                GhiLog(email, "[Marketing] " + m);
                if (_dangChay) { DatTrangThai("[Marketing] " + m); }
            },
            _svc.InvoiceDir,
            province,
            onShopListRead: shops =>
            {
                _svc.OnShopListRead(accountId, shops, phien?.DanhSachShopDayDu ?? true);
                try { khiDocShopList?.Invoke(shops); } catch { /* bỏ qua */ }
                try { ShopListChanged?.Invoke(accountId); } catch { /* bỏ qua */ }
            },
            onShopChuongTrinh: (loai, shopLabel, dangChay, soSp) =>
            {
                _svc.OnShopProgram(accountId, loai, shopLabel, dangChay, soSp);
                try { ShopProgramChanged?.Invoke(accountId, shopLabel, loai, dangChay, soSp); }
                catch { /* bỏ qua */ }
            },
            lan: LanCauNoi.Marketing);
        PhienCauNoiDuocDungChoTest?.Invoke(phien);
        return phien;
    }

    // ═════════ ICuaSoXemGuard — Check đơn & Product Man hỏi theo từng tài khoản ═════════

    public bool ThuocTaiKhoan(long accountId)
    {
        bool trungVaDangChay;
        lock (_stateLock)
        {
            trungVaDangChay = _taiKhoanDangChay == accountId && (_dangChay || _dangChayChuoiTay);
        }
        if (trungVaDangChay) { return true; }
        lock (_stateLock) { return _taiKhoanDangChay == accountId && CuaSoDangMo; }
    }

    public void DongCuaTaiKhoan(long accountId)
    {
        try
        {
            if (!ThuocTaiKhoan(accountId)) { return; }
            Dung();
        }
        catch { /* best-effort */ }
    }

    public void Dispose()
    {
        if (_disposed) { return; }
        _disposed = true;
        try { _timerLich?.Dispose(); } catch { /* bỏ qua */ }
        try
        {
            if (NganMarketingDangDung) { Dung(); }
        }
        catch { /* bỏ qua */ }
    }
}
