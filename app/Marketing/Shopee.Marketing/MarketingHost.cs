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
    private int _disposed;
    private bool DaDispose => Volatile.Read(ref _disposed) != 0;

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

    // ═════════ Trạng thái khung Marketing (hỗ trợ 1..4 luồng song song theo tài khoản) ═════════

    private sealed class LuongChayMarketing
    {
        public LuongChayMarketing(int slot, LanCauNoi lan, long accountId, string tenViec, CancellationTokenSource cts)
        {
            Slot = slot;
            Lan = lan;
            AccountId = accountId;
            TenViec = tenViec;
            Cts = cts;
            DangChay = true;
        }

        public int Slot { get; }
        public LanCauNoi Lan { get; }
        public long AccountId { get; }
        public string TenViec { get; }
        public CancellationTokenSource Cts { get; }
        public TaskCompletionSource HoanTat { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public OrdersBridgeSession? Phien { get; set; }
        public Process? CuaSo { get; set; }
        public bool DangChay { get; set; }
    }

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _khoaDangNhapPlaywright = new(1, 1);
    private readonly Dictionary<long, LuongChayMarketing> _luongTheoTaiKhoan = new();
    private readonly Dictionary<long, Process> _cuaSoDeMo = new();
    private readonly Dictionary<long, (string UserDataDir, LanCauNoi Lan)> _hoSoDeMoCanDon = new();
    private readonly List<Task> _tacVuChuoiTay = new();
    private readonly List<Task> _tacVuDonHoSo = new();
    private readonly Dictionary<long, Task> _tacVuDonHoSoTheoTaiKhoan = new();
    private readonly Dictionary<long, TaskCompletionSource> _tcsTuDongTuanTu = new();
    private readonly HashSet<int> _slotDangDung = new();
    private readonly Dictionary<long, CancellationTokenSource> _ctsTuDongTheoTaiKhoan = new();
    private readonly Dictionary<long, CancellationTokenSource> _ctsChuoiTheoTaiKhoan = new();
    private readonly List<Task> _tacVuTuDongNen = new();
    private CancellationTokenSource? _ctsChuoiTay;
    private CancellationTokenSource? _ctsLichNen;
    private bool _dangChayChuoiTay;
    private long? _taiKhoanDangChayDon;
    private bool _tungChay;
    private bool _tungChayWorker;

    /// <summary>Còn ít nhất một hồ sơ để mở (Dò DOM) chờ dọn triệt để tiến trình Brave đã fork PID.</summary>
    public bool CoHoSoDeMoCanDon
    {
        get { lock (_stateLock) { return _hoSoDeMoCanDon.Count > 0; } }
    }

    /// <summary>Số Subaccount Marketing tối đa được phép chạy song song (kẹp 1..4).</summary>
    public int SoLuongSongSong
        => Math.Clamp(_svc.GetSoLuongSongSong(),
            MarketingAccountStore.SoLuongSongSongToiThieu,
            MarketingAccountStore.SoLuongSongSongToiDa);

    /// <summary>Số luồng Marketing đang thực thi hoặc đang giữ lượt (tay/tự động) đồng thời.</summary>
    public int SoLuongDangChay
    {
        get { lock (_stateLock) { return DemTaiKhoanDangChayLocked(); } }
    }

    /// <summary>Làn Marketing đang chạy hoặc đang giữ lượt cho ít nhất một tài khoản (tay hoặc tự động).</summary>
    public bool DangChay
    {
        get
        {
            lock (_stateLock)
            {
                return _luongTheoTaiKhoan.Count > 0
                       || _ctsTuDongTheoTaiKhoan.Count > 0
                       || _ctsChuoiTheoTaiKhoan.Count > 0;
            }
        }
    }

    /// <summary>Làn Marketing đang chạy chuỗi tay ("Chạy đã chọn" / "Chạy các tài khoản đã chọn").</summary>
    public bool DangChayChuoiTay
    {
        get { lock (_stateLock) { return _dangChayChuoiTay; } }
    }

    /// <summary>Làn Marketing đang bận chạy (có ít nhất một luồng, chuỗi tay, hoặc lượt tự động đang mở/chờ).</summary>
    public bool DangBanChay
    {
        get
        {
            lock (_stateLock)
            {
                return _luongTheoTaiKhoan.Count > 0
                       || _dangChayChuoiTay
                       || _ctsTuDongTheoTaiKhoan.Count > 0
                       || _ctsChuoiTheoTaiKhoan.Count > 0;
            }
        }
    }

    /// <summary>Một tài khoản đang chạy / giữ cửa sổ Marketing (tương thích ngược); null = rảnh.</summary>
    public long? TaiKhoanDangChay
    {
        get
        {
            List<(long Id, Process Proc)> cuaSoSnap;
            lock (_stateLock)
            {
                if (_luongTheoTaiKhoan.Count > 0)
                {
                    return _luongTheoTaiKhoan.Keys.First();
                }
                if (_ctsChuoiTheoTaiKhoan.Count > 0)
                {
                    return _ctsChuoiTheoTaiKhoan.Keys.First();
                }
                if (_ctsTuDongTheoTaiKhoan.Count > 0)
                {
                    return _ctsTuDongTheoTaiKhoan.Keys.First();
                }
                if (_taiKhoanDangChayDon is long idDon)
                {
                    return idDon;
                }
                if (_cuaSoDeMo.Count == 0) { return null; }
                cuaSoSnap = _cuaSoDeMo.Select(kv => (kv.Key, kv.Value)).ToList();
            }
            foreach (var (id, proc) in cuaSoSnap)
            {
                if (ProcessConSong(proc)) { return id; }
            }
            return null;
        }
    }

    /// <summary>Danh sách mọi tài khoản đang chạy hoặc còn cửa sổ Marketing đang mở.</summary>
    public IReadOnlyCollection<long> CacTaiKhoanDangChay
    {
        get
        {
            List<long> ids;
            HashSet<long> daCo;
            List<(long Id, Process Proc)> cuaSoSnap;
            lock (_stateLock)
            {
                ids = new List<long>(
                    _luongTheoTaiKhoan.Count + _ctsChuoiTheoTaiKhoan.Count
                    + _ctsTuDongTheoTaiKhoan.Count + _cuaSoDeMo.Count + 1);
                daCo = new HashSet<long>();
                foreach (var id in _luongTheoTaiKhoan.Keys)
                {
                    if (daCo.Add(id)) { ids.Add(id); }
                }
                foreach (var id in _ctsChuoiTheoTaiKhoan.Keys)
                {
                    if (daCo.Add(id)) { ids.Add(id); }
                }
                foreach (var id in _ctsTuDongTheoTaiKhoan.Keys)
                {
                    if (daCo.Add(id)) { ids.Add(id); }
                }
                if (_taiKhoanDangChayDon is long idDon && daCo.Add(idDon))
                {
                    ids.Add(idDon);
                }
                cuaSoSnap = _cuaSoDeMo.Count == 0
                    ? new List<(long, Process)>()
                    : _cuaSoDeMo.Select(kv => (kv.Key, kv.Value)).ToList();
            }
            foreach (var (id, proc) in cuaSoSnap)
            {
                if (ProcessConSong(proc) && daCo.Add(id)) { ids.Add(id); }
            }
            return ids;
        }
    }

    /// <summary>Tài khoản <paramref name="accountId"/> có đang có luồng hoặc đang giữ lượt Marketing ngay lúc này không.</summary>
    public bool DangChayTaiKhoan(long accountId)
    {
        lock (_stateLock)
        {
            return _luongTheoTaiKhoan.ContainsKey(accountId)
                   || _ctsTuDongTheoTaiKhoan.ContainsKey(accountId)
                   || _ctsChuoiTheoTaiKhoan.ContainsKey(accountId);
        }
    }

    /// <summary>Tên việc đang chạy (tương thích ngược: trả tên việc đầu tiên); null = rảnh.</summary>
    public string? TenViecDangChay
    {
        get
        {
            lock (_stateLock) { return LayTenViecLocked(); }
        }
    }

    /// <summary>Còn bất kỳ cửa sổ Brave nào của làn Marketing (đơn hoặc worker) đang sống không.</summary>
    public bool CuaSoDangMo
    {
        get
        {
            List<Process?> danhSach;
            lock (_stateLock)
            {
                danhSach = new List<Process?>(_luongTheoTaiKhoan.Count * 2 + _cuaSoDeMo.Count);
                foreach (var l in _luongTheoTaiKhoan.Values)
                {
                    danhSach.Add(l.Phien?.Process);
                    danhSach.Add(l.CuaSo);
                }
                foreach (var p in _cuaSoDeMo.Values)
                {
                    danhSach.Add(p);
                }
            }
            foreach (var p in danhSach)
            {
                if (ProcessConSong(p)) { return true; }
            }
            return false;
        }
    }

    /// <summary>Có thứ gì đang chạy hoặc cửa sổ còn sống cần đóng không.</summary>
    public bool NganMarketingDangDung
    {
        get
        {
            bool dangBan;
            lock (_stateLock)
            {
                dangBan = _luongTheoTaiKhoan.Count > 0
                          || _dangChayChuoiTay
                          || _ctsTuDongTheoTaiKhoan.Count > 0
                          || _ctsChuoiTheoTaiKhoan.Count > 0;
            }
            return dangBan || CuaSoDangMo;
        }
    }

    /// <summary>CHỖ NỐI TEST: khoảng giãn khởi động giữa các luồng chạy song song (mặc định 15 giây).</summary>
    internal TimeSpan GianKhoiDongSongSong { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>CHỖ NỐI TEST: dọn bản chép extension tạm của làn Marketing đơn.</summary>
    internal Action<DateTime> DonTamLanMarketing { get; set; }
        = moc => OrdersBridgeSession.DonBanChepTamCuaLan(LanCauNoi.Marketing, moc);

    /// <summary>CHỖ NỐI TEST: dọn bản chép extension tạm của làn worker Marketing.</summary>
    internal Action<LanCauNoi, DateTime> DonTamLanWorker { get; set; }
        = (lan, moc) => OrdersBridgeSession.DonBanChepTamCuaLan(lan, moc);

    /// <summary>CHỖ NỐI TEST: giải phóng triệt để hồ sơ để mở (Dò DOM) khi Brave có thể đã fork PID.</summary>
    internal Action<string, LanCauNoi> GiaiPhongHoSoDeMo { get; set; }
        = (dir, lan) => OrdersBridgeSession.GiaiPhongTrietDeHoSoTheoLan(dir, lan);

    /// <summary>CHỖ NỐI TEST: gọi ngay sau khi <see cref="TaoPhienCauNoi"/> dựng xong phiên.</summary>
    internal Action<OrdersBridgeSession>? PhienCauNoiDuocDungChoTest { get; set; }

    private int DemTaiKhoanDangChayLocked(long? excludeAccountId = null)
    {
        var ids = new HashSet<long>();
        foreach (var id in _luongTheoTaiKhoan.Keys)
        {
            if (id != excludeAccountId) { ids.Add(id); }
        }
        foreach (var id in _ctsChuoiTheoTaiKhoan.Keys)
        {
            if (id != excludeAccountId) { ids.Add(id); }
        }
        foreach (var id in _ctsTuDongTheoTaiKhoan.Keys)
        {
            if (id != excludeAccountId) { ids.Add(id); }
        }
        return ids.Count;
    }

    private int DemTaiKhoanKhacDangChay(long excludeAccountId)
    {
        lock (_stateLock) { return DemTaiKhoanDangChayLocked(excludeAccountId); }
    }

    private void DatTrangThaiKetThucLuot(long accountId, string? email, string trangThai)
    {
        var conLai = DemTaiKhoanKhacDangChay(accountId);
        if (conLai > 0 && !string.IsNullOrWhiteSpace(email))
        {
            DatTrangThai($"[{email}] {trangThai} (còn {conLai} tài khoản đang chạy)");
            return;
        }
        DatTrangThai(trangThai);
    }

    private static bool ProcessConSong(Process? p)
    {
        try { return p is { HasExited: false }; }
        catch { return false; }
    }

    private static bool LaLanMarketingWorker(LanCauNoi lan)
        => lan.Ten.StartsWith(LanCauNoi.TienToTenMarketingWorker, StringComparison.Ordinal);

    private string? LayTenViecLocked()
        => _luongTheoTaiKhoan.Values.FirstOrDefault()?.TenViec;

    private bool ConLuongHoacCuaSoCuaLanMarketingLocked()
    {
        foreach (var l in _luongTheoTaiKhoan.Values)
        {
            if (!LaLanMarketingWorker(l.Lan)) { return true; }
        }
        foreach (var p in _cuaSoDeMo.Values)
        {
            if (ProcessConSong(p)) { return true; }
        }
        foreach (var h in _hoSoDeMoCanDon.Values)
        {
            if (!LaLanMarketingWorker(h.Lan)) { return true; }
        }
        return false;
    }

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

    internal void GhiLogLo(IEnumerable<string?>? accountEmails, string cau)
    {
        Trace.WriteLine("[Marketing] " + cau);
        _log.AppendBatch(accountEmails, cau);
    }

    private void BaoCuaSoDoi()
    {
        try { CuaSoDoi?.Invoke(); } catch { /* bỏ qua */ }
    }

    private static string ThuongHoaChuDau(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];

    /// <summary>
    /// <b>Khung chạy trên làn Marketing</b>: mở Brave sạch trên <c>profiles/marketing/&lt;id&gt;-&lt;kind&gt;</c>
    /// + cổng làn tương ứng (<c>47823</c> hoặc worker <c>47840 + slot</c>), KHÔNG đụng check đơn, KHÔNG xin khoá
    /// xuyên máy, và đóng cửa sổ khi xong mà không giết nhầm các Subaccount khác đang chạy song song.
    /// </summary>
    internal async Task<KetCucMarketing> MoTrenHoSoMarketingAsync(
        long accountId,
        string tenViec,
        string cauBatDau,
        string trangThaiBatDau,
        Func<OrdersBridgeSession, OrdersLoginParams, CancellationToken, Task<KetLuanMarketing>> than,
        Action<IReadOnlyList<ShopListItem>>? khiDocShopList = null,
        bool dongCuaSoKhiXong = true,
        bool tuChuoiTay = false,
        LanCauNoi? lan = null,
        int slot = 0)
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

        var lanDung = lan ?? LanCauNoi.Marketing;
        var laWorker = LaLanMarketingWorker(lanDung);
        var soLuongToiDa = SoLuongSongSong;
        var userDataDir = BrowserProfilePaths.ForAccountMarketing(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo);

        LuongChayMarketing? luong = null;
        CancellationTokenSource? cts = null;
        string? viecDangBan = null;
        var daGiu = false;
        var biHuyTruocKhiMo = false;
        lock (_stateLock)
        {
            if (_luongTheoTaiKhoan.TryGetValue(accountId, out var luongTrung))
            {
                viecDangBan = luongTrung.TenViec;
            }
            else if (!tuChuoiTay && _dangChayChuoiTay)
            {
                viecDangBan = LayTenViecLocked() ?? "chuỗi chạy tay";
            }
            else if (!tuChuoiTay && slot == 0 && (_luongTheoTaiKhoan.Count > 0 || _ctsTuDongTheoTaiKhoan.Any(kv => kv.Key != accountId)))
            {
                viecDangBan = LayTenViecLocked() ?? "lịch tự động";
            }
            else if (!tuChuoiTay && slot > 0 && _luongTheoTaiKhoan.Count >= soLuongToiDa)
            {
                viecDangBan = LayTenViecLocked() ?? "lịch tự động";
            }
            else
            {
                try
                {
                    if (tuChuoiTay)
                    {
                        if (_ctsChuoiTheoTaiKhoan.TryGetValue(accountId, out var ctsAcc))
                        {
                            if (ctsAcc.IsCancellationRequested)
                            {
                                biHuyTruocKhiMo = true;
                            }
                            else
                            {
                                cts = CancellationTokenSource.CreateLinkedTokenSource(ctsAcc.Token);
                            }
                        }
                        else if (_ctsChuoiTay is { } ctsChuoi)
                        {
                            if (ctsChuoi.IsCancellationRequested)
                            {
                                biHuyTruocKhiMo = true;
                            }
                            else
                            {
                                cts = CancellationTokenSource.CreateLinkedTokenSource(ctsChuoi.Token);
                            }
                        }
                        else
                        {
                            cts = new CancellationTokenSource();
                        }
                    }
                    else if (_ctsTuDongTheoTaiKhoan.TryGetValue(accountId, out var ctsTd))
                    {
                        if (ctsTd.IsCancellationRequested)
                        {
                            biHuyTruocKhiMo = true;
                        }
                        else
                        {
                            cts = CancellationTokenSource.CreateLinkedTokenSource(ctsTd.Token);
                        }
                    }
                    else if (slot > 0 && _ctsLichNen is { } ctsLich)
                    {
                        if (ctsLich.IsCancellationRequested)
                        {
                            biHuyTruocKhiMo = true;
                        }
                        else
                        {
                            cts = CancellationTokenSource.CreateLinkedTokenSource(ctsLich.Token);
                        }
                    }
                    else
                    {
                        cts = new CancellationTokenSource();
                    }
                }
                catch (ObjectDisposedException)
                {
                    biHuyTruocKhiMo = true;
                }

                if (!biHuyTruocKhiMo && cts is not null)
                {
                    _tungChay = true;
                    if (laWorker) { _tungChayWorker = true; }
                    luong = new LuongChayMarketing(slot, lanDung, accountId, tenViec, cts);
                    _luongTheoTaiKhoan[accountId] = luong;
                    daGiu = true;
                }
            }
        }
        if (biHuyTruocKhiMo)
        {
            var cau = $"Đã dừng {ThuongHoaChuDau(tenViec)}.";
            GhiLog(email, cau);
            DatTrangThaiKetThucLuot(accountId, email, cau);
            if (!tuChuoiTay)
            {
                try { TaiKhoanXong?.Invoke(accountId); } catch { /* bỏ qua */ }
            }
            return new KetCucMarketing(KieuKetCucMarketing.BiHuy, cau, DungChuoi: true);
        }
        if (!daGiu || cts is null || luong is null)
        {
            var cau = $"Marketing đang chạy {viecDangBan ?? "một lượt khác"} — đợi xong hoặc bấm Dừng.";
            GhiLog(email, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.DangBan, viecDangBan);
        }
        BaoCuaSoDoi();

        OrdersBridgeSession? session = null;
        var daDongTrietDe = false;
        var ketCuc = new KetCucMarketing(KieuKetCucMarketing.Loi, "lượt kết thúc không rõ lý do");
        try
        {
            var taskDonCu = DongCuaSoCuCuaTaiKhoan(accountId);
            if (taskDonCu is not null)
            {
                try { await taskDonCu.WaitAsync(cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw; }
                catch { /* bỏ qua */ }
            }
            session = TaoPhienCauNoi(accountId, acc.PickupAddress, email, khiDocShopList, lanDung);
            lock (_stateLock) { luong.Phien = session; }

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
                    if (laWorker)
                    {
                        try { session.DongTrinhDuyetTrietDe(); } catch { /* bỏ qua */ }
                        daDongTrietDe = true;
                    }
                    else
                    {
                        try { session.DongTrinhDuyetSach(); } catch { /* bỏ qua */ }
                        try { if (session.Process is { HasExited: false } p) { p.Kill(entireProcessTree: true); } }
                        catch { /* bỏ qua */ }
                    }
                    lock (_stateLock)
                    {
                        luong.CuaSo = null;
                        _cuaSoDeMo.Remove(accountId);
                        _hoSoDeMoCanDon.Remove(accountId);
                    }
                }
                else
                {
                    var proc = session.Process;
                    lock (_stateLock)
                    {
                        luong.CuaSo = proc;
                        if (proc is not null) { _cuaSoDeMo[accountId] = proc; }
                        _hoSoDeMoCanDon[accountId] = (userDataDir, lanDung);
                    }
                    TheoDoiCuaSoThoat(accountId, proc);
                }
            }

            GhiLog(email, ketLuan.Nhat);
            DatTrangThaiKetThucLuot(accountId, email, ketLuan.TrangThai);
            ketCuc = new KetCucMarketing(KieuKetCucMarketing.HoanTat, ketLuan.Nhat, DungChuoi: ketLuan.DungChuoi);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            var cau = $"Đã dừng {ThuongHoaChuDau(tenViec)}.";
            GhiLog(email, cau);
            DatTrangThaiKetThucLuot(accountId, email, cau);
            ketCuc = new KetCucMarketing(KieuKetCucMarketing.BiHuy, cau, DungChuoi: true);
        }
        catch (Exception ex)
        {
            var cau = $"Lỗi {ThuongHoaChuDau(tenViec)}: {ex.Message}";
            GhiLog(email, cau);
            DatTrangThaiKetThucLuot(accountId, email, cau);
            ketCuc = new KetCucMarketing(KieuKetCucMarketing.Loi, ex.Message, DungChuoi: true);
        }
        finally
        {
            try { session?.Dispose(); } catch { /* bỏ qua */ }
            lock (_stateLock) { luong.Phien = null; }
            var nenDonWorker = laWorker && !daDongTrietDe && (dongCuaSoKhiXong || cts.IsCancellationRequested);
            try { cts.Dispose(); } catch { /* bỏ qua */ }

            bool canEmitXong;
            bool shouldClean;
            lock (_stateLock)
            {
                luong.DangChay = false;
                if (_luongTheoTaiKhoan.TryGetValue(accountId, out var cur) && ReferenceEquals(cur, luong))
                {
                    _luongTheoTaiKhoan.Remove(accountId);
                }
                canEmitXong = !tuChuoiTay;
                shouldClean = (!laWorker && !_dangChayChuoiTay && !ConLuongHoacCuaSoCuaLanMarketingLocked())
                              || (laWorker && (!_dangChayChuoiTay || !_slotDangDung.Contains(slot)));
            }
            if (nenDonWorker)
            {
                var donWorker = DonTamLanWorker;
                var moc = DateTime.UtcNow;
                _ = Task.Run(() =>
                {
                    try { donWorker(lanDung, moc); }
                    catch { /* best-effort */ }
                });
            }
            if (shouldClean) { DonTamNenSau(); }
            BaoCuaSoDoi();
            if (canEmitXong)
            {
                try { TaiKhoanXong?.Invoke(accountId); } catch { /* bỏ qua */ }
            }
            luong.HoanTat.TrySetResult();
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

    /// <summary>Dừng mọi lượt Marketing đang chạy (chuỗi tay, song song, lịch tự động nền) và đóng mọi cửa sổ Brave làn Marketing. Không chặn UI thread.</summary>
    public void Dung()
    {
        CancellationTokenSource? ctsChuoi;
        CancellationTokenSource? ctsLich;
        List<CancellationTokenSource> cacCtsTuDong;
        List<CancellationTokenSource> cacCtsChuoiAcc;
        List<LuongChayMarketing> cacLuong;
        List<Process?> cacProcLuong;
        List<Process> cacCuaSoDeMo;
        List<(long Id, string UserDataDir, LanCauNoi Lan)> cacHoSoDeMo;
        lock (_stateLock)
        {
            ctsChuoi = _ctsChuoiTay;
            ctsLich = _ctsLichNen;
            _ctsLichNen = null;
            cacCtsTuDong = _ctsTuDongTheoTaiKhoan.Values.ToList();
            cacCtsChuoiAcc = _ctsChuoiTheoTaiKhoan.Values.ToList();
            cacLuong = _luongTheoTaiKhoan.Values.ToList();
            cacProcLuong = _luongTheoTaiKhoan.Values.Select(l => l.Phien?.Process).ToList();
            cacCuaSoDeMo = _cuaSoDeMo.Values.ToList();
            _cuaSoDeMo.Clear();
            cacHoSoDeMo = _hoSoDeMoCanDon.Select(kv => (kv.Key, kv.Value.UserDataDir, kv.Value.Lan)).ToList();
            _hoSoDeMoCanDon.Clear();
        }
        try { ctsChuoi?.Cancel(); } catch { /* bỏ qua */ }
        try { ctsLich?.Cancel(); } catch { /* bỏ qua */ }
        foreach (var ctsTd in cacCtsTuDong)
        {
            try { ctsTd.Cancel(); } catch { /* bỏ qua */ }
        }
        foreach (var ctsAcc in cacCtsChuoiAcc)
        {
            try { ctsAcc.Cancel(); } catch { /* bỏ qua */ }
        }
        foreach (var l in cacLuong)
        {
            try { l.Cts.Cancel(); } catch { /* bỏ qua */ }
        }
        foreach (var dangMo in cacProcLuong)
        {
            try { if (dangMo is { HasExited: false }) { dangMo.Kill(entireProcessTree: true); } }
            catch { /* bỏ qua */ }
        }
        foreach (var p in cacCuaSoDeMo)
        {
            try { if (p is { HasExited: false }) { p.Kill(entireProcessTree: true); } }
            catch { /* bỏ qua */ }
        }
        foreach (var (id, dir, lan) in cacHoSoDeMo)
        {
            LenLichDonHoSo(id, dir, lan);
        }
        DonTamNenSau();
        BaoCuaSoDoi();
    }

    /// <summary>Gọi <see cref="Dung"/> rồi chờ mọi luồng Marketing, chuỗi tay, tác vụ lịch tự động và tác vụ dọn hồ sơ thoát sạch (không bao giờ ném).</summary>
    public async Task DungVaChoThoatAsync(TimeSpan? timeout = null)
    {
        try
        {
            Dung();
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
            while (true)
            {
                List<Task> tasks;
                lock (_stateLock)
                {
                    tasks = new List<Task>(
                        _luongTheoTaiKhoan.Count + _tacVuChuoiTay.Count + _tacVuTuDongNen.Count + _tacVuDonHoSo.Count);
                    foreach (var l in _luongTheoTaiKhoan.Values)
                    {
                        tasks.Add(l.HoanTat.Task);
                    }
                    tasks.AddRange(_tacVuChuoiTay);
                    tasks.AddRange(_tacVuTuDongNen);
                    tasks.AddRange(_tacVuDonHoSo);
                }
                if (tasks.Count == 0) { return; }
                var conLai = deadline - DateTime.UtcNow;
                if (conLai <= TimeSpan.Zero) { return; }
                var allTask = Task.WhenAll(tasks);
                var winner = await Task.WhenAny(allTask, Task.Delay(conLai)).ConfigureAwait(false);
                if (winner != allTask) { return; }
            }
        }
        catch { /* không bao giờ ném */ }
    }

    private Task LenLichDonHoSo(long accountId, string dir, LanCauNoi lan)
    {
        var giaiPhong = GiaiPhongHoSoDeMo;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? taskCu;
        lock (_stateLock)
        {
            _tacVuDonHoSoTheoTaiKhoan.TryGetValue(accountId, out taskCu);
            _tacVuDonHoSo.Add(tcs.Task);
            _tacVuDonHoSoTheoTaiKhoan[accountId] = tcs.Task;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (taskCu is not null)
                {
                    try { await taskCu.ConfigureAwait(false); } catch { /* bỏ qua */ }
                }
                try { giaiPhong(dir, lan); } catch { /* bỏ qua */ }
            }
            finally
            {
                lock (_stateLock)
                {
                    _tacVuDonHoSo.Remove(tcs.Task);
                    if (_tacVuDonHoSoTheoTaiKhoan.TryGetValue(accountId, out var cur) && ReferenceEquals(cur, tcs.Task))
                    {
                        _tacVuDonHoSoTheoTaiKhoan.Remove(accountId);
                    }
                }
                tcs.TrySetResult();
            }
        });
        return tcs.Task;
    }

    private Task? DongCuaSoCuCuaTaiKhoan(long accountId)
    {
        Process? cuaSoCu;
        (string UserDataDir, LanCauNoi Lan)? hoSoCu = null;
        Task? taskDonCu = null;
        lock (_stateLock)
        {
            _cuaSoDeMo.Remove(accountId, out cuaSoCu);
            if (_hoSoDeMoCanDon.Remove(accountId, out var hs))
            {
                hoSoCu = hs;
            }
            else
            {
                _tacVuDonHoSoTheoTaiKhoan.TryGetValue(accountId, out taskDonCu);
            }
        }
        if (cuaSoCu is null && hoSoCu is null) { return taskDonCu; }
        try { if (cuaSoCu is { HasExited: false }) { cuaSoCu.Kill(entireProcessTree: true); } }
        catch { /* bỏ qua */ }
        var taskMoi = hoSoCu is var (dir, lan) ? LenLichDonHoSo(accountId, dir, lan) : taskDonCu;
        BaoCuaSoDoi();
        return taskMoi;
    }

    private void DonTamNenSau()
    {
        bool donLanChinh;
        List<int>? slotsWorkerCanDon = null;
        lock (_stateLock)
        {
            donLanChinh = _tungChay && !_dangChayChuoiTay && !ConLuongHoacCuaSoCuaLanMarketingLocked();
            if (_tungChayWorker)
            {
                for (var slot = 1; slot <= MarketingAccountStore.SoLuongSongSongToiDa; slot++)
                {
                    if (!_slotDangDung.Contains(slot) && !_luongTheoTaiKhoan.Values.Any(l => l.Slot == slot))
                    {
                        slotsWorkerCanDon ??= new List<int>();
                        slotsWorkerCanDon.Add(slot);
                    }
                }
            }
        }
        var moc = DateTime.UtcNow;
        if (donLanChinh)
        {
            var don = DonTamLanMarketing;
            _ = Task.Run(() =>
            {
                try { don(moc); }
                catch { /* best-effort */ }
            });
        }
        if (slotsWorkerCanDon is not null)
        {
            var donWorker = DonTamLanWorker;
            foreach (var slot in slotsWorkerCanDon)
            {
                var lan = LanCauNoi.MarketingWorker(slot);
                _ = Task.Run(() =>
                {
                    try { donWorker(lan, moc); }
                    catch { /* best-effort */ }
                });
            }
        }
    }

    private void TheoDoiCuaSoThoat(long accountId, Process? p)
    {
        if (p is null) { return; }
        try
        {
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => MarketingUi.Chay(() =>
            {
                var daGo = false;
                lock (_stateLock)
                {
                    if (_cuaSoDeMo.TryGetValue(accountId, out var cur) && ReferenceEquals(cur, p))
                    {
                        _cuaSoDeMo.Remove(accountId);
                        daGo = true;
                    }
                }
                if (!daGo) { return; }
                BaoCuaSoDoi();
                DonTamNenSau();
            });
        }
        catch { /* bỏ qua */ }
    }

    private OrdersBridgeSession TaoPhienCauNoi(
        long accountId, string? province, string email,
        Action<IReadOnlyList<ShopListItem>>? khiDocShopList,
        LanCauNoi? lan = null)
    {
        var lanDung = lan ?? LanCauNoi.Marketing;
        var userDataDir = BrowserProfilePaths.ForAccountMarketing(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo);
        OrdersBridgeSession? phien = null;
        phien = new OrdersBridgeSession(
            userDataDir,
            m =>
            {
                GhiLog(email, "[Marketing] " + m);
                if (DangChayTaiKhoan(accountId))
                {
                    var trangThai = DemTaiKhoanKhacDangChay(accountId) > 0 && !string.IsNullOrWhiteSpace(email)
                        ? $"[Marketing · {email}] {m}"
                        : "[Marketing] " + m;
                    DatTrangThai(trangThai);
                }
            },
            _svc.InvoiceDir,
            province,
            onShopListRead: shops =>
            {
                try
                {
                    _svc.OnShopListRead(accountId, shops, phien?.DanhSachShopDayDu ?? true);
                }
                catch (Exception ex)
                {
                    GhiLog(email, "Lỗi lưu danh sách shop: " + ex.Message);
                }
                try { khiDocShopList?.Invoke(shops); } catch { /* bỏ qua */ }
                try { ShopListChanged?.Invoke(accountId); } catch { /* bỏ qua */ }
            },
            onShopChuongTrinh: (loai, shopLabel, dangChay, soSp) =>
            {
                _svc.OnShopProgram(accountId, loai, shopLabel, dangChay, soSp);
                try { ShopProgramChanged?.Invoke(accountId, shopLabel, loai, dangChay, soSp); }
                catch { /* bỏ qua */ }
            },
            lan: lanDung);
        phien.KhoaDangNhapPlaywright = _khoaDangNhapPlaywright;
        PhienCauNoiDuocDungChoTest?.Invoke(phien);
        return phien;
    }

    // ═════════ ICuaSoXemGuard — Check đơn & Product Man hỏi theo từng tài khoản ═════════

    public bool ThuocTaiKhoan(long accountId)
    {
        Process? cuaSoDeMo;
        lock (_stateLock)
        {
            if (_luongTheoTaiKhoan.ContainsKey(accountId)) { return true; }
            if (_ctsTuDongTheoTaiKhoan.ContainsKey(accountId)) { return true; }
            if (_ctsChuoiTheoTaiKhoan.ContainsKey(accountId)) { return true; }
            if (_hoSoDeMoCanDon.ContainsKey(accountId)) { return true; }
            if (_taiKhoanDangChayDon == accountId && _dangChayChuoiTay) { return true; }
            _cuaSoDeMo.TryGetValue(accountId, out cuaSoDeMo);
        }
        return ProcessConSong(cuaSoDeMo);
    }

    public void DongCuaTaiKhoan(long accountId)
    {
        try
        {
            LuongChayMarketing? luong;
            Process? dangMoLuong;
            CancellationTokenSource? ctsChuoiAcc;
            CancellationTokenSource? ctsTuDongAcc;
            Process? cuaSoDeMo;
            (string UserDataDir, LanCauNoi Lan)? hoSoDeMo = null;
            CancellationTokenSource? ctsChuoiDon = null;
            lock (_stateLock)
            {
                _luongTheoTaiKhoan.TryGetValue(accountId, out luong);
                dangMoLuong = luong?.Phien?.Process;
                _ctsChuoiTheoTaiKhoan.TryGetValue(accountId, out ctsChuoiAcc);
                _ctsTuDongTheoTaiKhoan.TryGetValue(accountId, out ctsTuDongAcc);
                _cuaSoDeMo.Remove(accountId, out cuaSoDeMo);
                if (_hoSoDeMoCanDon.Remove(accountId, out var hs))
                {
                    hoSoDeMo = hs;
                }
                if (_taiKhoanDangChayDon == accountId && _dangChayChuoiTay)
                {
                    ctsChuoiDon = _ctsChuoiTay;
                }
            }
            if (luong is null && ctsChuoiAcc is null && ctsTuDongAcc is null
                && cuaSoDeMo is null && hoSoDeMo is null && ctsChuoiDon is null)
            {
                return;
            }

            try { ctsChuoiDon?.Cancel(); } catch { /* bỏ qua */ }
            try { ctsChuoiAcc?.Cancel(); } catch { /* bỏ qua */ }
            try { ctsTuDongAcc?.Cancel(); } catch { /* bỏ qua */ }
            try { luong?.Cts.Cancel(); } catch { /* bỏ qua */ }
            try
            {
                if (dangMoLuong is { HasExited: false }) { dangMoLuong.Kill(entireProcessTree: true); }
            }
            catch { /* bỏ qua */ }
            try
            {
                if (cuaSoDeMo is { HasExited: false }) { cuaSoDeMo.Kill(entireProcessTree: true); }
            }
            catch { /* bỏ qua */ }
            if (hoSoDeMo is var (dir, lan))
            {
                LenLichDonHoSo(accountId, dir, lan);
            }

            if (luong is null && ctsChuoiDon is null && ctsChuoiAcc is null && ctsTuDongAcc is null)
            {
                DonTamNenSau();
            }
            BaoCuaSoDoi();
        }
        catch { /* best-effort */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) { return; }
        try { _timerLich?.Dispose(); } catch { /* bỏ qua */ }
        try
        {
            if (NganMarketingDangDung || CoHoSoDeMoCanDon) { Dung(); }
        }
        catch { /* bỏ qua */ }
    }
}
