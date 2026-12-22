using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>Kết quả bước chuẩn bị lượt nhiều tiến trình: shop đã lọc vòng. Gắn video đếm SP từng shop sau bước này; <see cref="Sp"/> chỉ còn cho test giả trả sẵn danh sách.</summary>
internal sealed record ChuanBiTienTrinhKetQua(
    IReadOnlyList<ShopListItem> Shops,
    IReadOnlyList<ShopListItem> ShopHienCo,
    IReadOnlyList<SpCanGan> Sp,
    string? Loi,
    bool Captcha,
    int SoBoQuaLuot,
    bool DanhSachDayDu = true);

/// <summary>
/// Lượt tự động nhiều tiến trình (plans/2026-12-19-so-tien-trinh-auto.md, Gắn video từng shop: plans/2026-12-19-gan-video-tung-shop.md). N = 1 và ô SP trống không vào đây.
/// </summary>
public sealed partial class XemLaneHost
{
    internal int _soTienTrinhLuot = 1;
    internal int? _soTabMoiShopLuot;
    internal int? _soSpMoiTienTrinhLuot;
    private bool _dangNhieuTienTrinh;
    private bool _daNapLuoiVaCoCauTienDo;
    private int _soLanTaoPhienXem;
    private int _soLanTaoPhienWorker;
    private int _soLanChepHoSoXem;
    private int _soLanKhoiDongTienTrinhSau;
    private OrdersBridgeSession? _phienTienTrinh1;
    private TaskCompletionSource? _tienTrinh1DaBatDauGan;
    private readonly Dictionary<int, string> _shopDangLamTheoSlot = new();
    private readonly object _khoaWorker = new();
    private long? _workerAccountId;
    private readonly Dictionary<int, OrdersBridgeSession> _workerPhien = new();
    private readonly Dictionary<int, string> _workerHoSo = new();
    private readonly Dictionary<int, LanCauNoi> _workerLan = new();
    private readonly Dictionary<int, string> _khoaDieuKhienWorker = new();
    private readonly HashSet<int> _workerDaVaoPicker = new();
    private readonly HashSet<int> _phienDaNhanLenhSellerApp = new();
    private bool _tienTrinh1DaThuMoLai;
    private bool _slot1DungHoSoXem;
    private int _soLoiMoLaiTienTrinh1LienTiep;
    private readonly Dictionary<string, string?> _loaiLoiShopVideo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _tomTatLoiShopVideo = new(StringComparer.Ordinal);
    private readonly object _khoaLoaiLoiShopVideo = new();
    private bool _giuCuaSoCaptcha;
    private string? _loaiDungTienTrinh;
    private string? _tomTatDungTienTrinh;
    private readonly HashSet<int> _slotTamNgat = new();
    private readonly Dictionary<int, int> _soLoiChuanBiLienTiep = new();
    private readonly Dictionary<int, string?> _loaiLoiLanTheoSlot = new();
    private HangDoiTienTrinh? _hangDoiHienTai;
    private int _so429LienTiepVideo;
    private int _soLanCho429Video;
    private readonly List<string> _ten429LienTiepVideo = new();
    private static readonly TimeSpan ChoThuLaiCuoiLuotChiaShop = TimeSpan.FromMinutes(3);
    private const int SoLanChoRateLimitChiaShopToiDa = 2;

    private sealed class TrangThaiChiaShopLuot
    {
        public TrangThaiChiaShopLuot(
            long accountId,
            string email,
            ViecQuanLySp viec,
            IReadOnlyList<ShopListItem> shops,
            IReadOnlyList<ShopListItem>? shopHienCo,
            bool danhSachDayDu,
            int soBoQuaLuot)
        {
            AccountId = accountId;
            Email = email;
            Viec = viec;
            Shops = shops.ToList();
            KhoaShops = new HashSet<string>(Shops.Select(OrdersBridgeSession.KhoaShop), StringComparer.Ordinal);
            ShopHienCo = shopHienCo;
            DanhSachDayDu = danhSachDayDu;
            SoBoQuaLuot = soBoQuaLuot;
        }

        public readonly object Khoa = new();
        public long AccountId { get; }
        public string Email { get; }
        public ViecQuanLySp Viec { get; }
        public int So429LienTiep;
        public int SoLanCho429;
        public Task? CongChoNguoi429;
        public string? ShopGayDung;
        public readonly List<string> Ten429LienTiep = new();
        public readonly List<ShopListItem> HoanCuoiLuot = new();
        public readonly HashSet<string> KhoaHoanCuoiLuot = new(StringComparer.Ordinal);
        public readonly Dictionary<string, string> LoaiHoanCuoiLuot = new(StringComparer.Ordinal);
        public bool DangThuLaiCuoiLuot;
        public int So429CuoiLuot;
        public bool DungThuLaiCuoiLuot;
        public readonly List<ShopListItem> ShopMoiPhatHienPha2 = new();
        public int PhienBanDanhSach;
        public readonly List<ShopListItem> Shops;
        public readonly HashSet<string> KhoaShops;
        public IReadOnlyList<ShopListItem>? ShopHienCo;
        public bool DanhSachDayDu;
        public int SoBoQuaLuot;
        public HangDoiTienTrinh? Hang;
        public readonly HashSet<string> ShopDaXongOk = new(StringComparer.Ordinal);
    }

    private AutoUploadPlan? _uploadPlanLuot;
    private IAutoUploadRunner? _uploadRunnerLuot;
    private AutoUploadShopPipeline? _uploadPipelineLuot;
    private string? _uploadTplRootLuot;
    private ConcurrentDictionary<string, string>? _uploadSpShopIdsLuot;
    private TrangThaiChiaShopLuot? _trangThaiChiaShopLuot;
    private readonly SemaphoreSlim _khoaXuatUpload = new(1, 1);
    private readonly SemaphoreSlim _khoaKhoiDongWorker = new(1, 1);
    private readonly AsyncLocal<bool> _dangGiuKhoaKhoiDongWorker = new();
    /// <summary>Cổng điều tiết mở Chi tiết + bắt đầu lập kế hoạch gắn video giữa N tiến trình trên cùng một shop (mỗi shop một instance mới).</summary>
    private SemaphoreSlim _khoaVaoShopVideo = new(1, 1);
    private readonly object _khoaXepHangVaoShop = new();
    private Dictionary<int, (Task? DoiTruoc, TaskCompletionSource CuaMinh)>? _xepHangVaoShopDau;
    private BoDemGanVideoShop? _boDemGanVideoHienTai;
    internal static TimeSpan GianCachVaoShopGanVideo { get; set; } = TimeSpan.FromSeconds(12);
    internal static TimeSpan NghiSauDemTruocGanVideo { get; set; } = TimeSpan.FromSeconds(2.5);
    private readonly object _khoaTienDoLuot = new();
    private bool _chiaShopLuot;
    private int _tongSpLuot;
    private int _soSpXongLuot;
    private int _soShopXongLuot;
    private int _soShopLuot;
    private string? _tenShopDangGan;
    private string? _khoaShopDangGan;
    private int _spShopDangGan;
    private readonly Dictionary<string, int> _spTongLuot = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _spXongLuot = new(StringComparer.Ordinal);
    /// <summary>Số SP extension đã báo <c>đã gắn N</c> trên từng slot, chưa chốt vào <see cref="_spXongLuot"/>.</summary>
    private readonly Dictionary<(string KhoaShop, int Slot), int> _spDangGanTheoSlot = new();
    private readonly Dictionary<string, HashSet<int>> _slotTheoShop = new(StringComparer.Ordinal);

    /// <summary>Số lần dựng phiên làn Xem (cửa sổ chính). Test N = 1 khoá đúng 1.</summary>
    internal int SoLanTaoPhienXem => _soLanTaoPhienXem;

    /// <summary>Số lần dựng phiên worker.</summary>
    internal int SoLanTaoPhienWorker => _soLanTaoPhienWorker;

    /// <summary>Số lần thật sự gọi <see cref="ChepHoSoXem.Chep"/> (chép hồ sơ xem sang worker).</summary>
    internal int SoLanChepHoSoXem => _soLanChepHoSoXem;

    /// <summary>Số lần host mở cổng cho tiến trình 2…N (sau khi tiến trình 1 đã bắt đầu gắn).</summary>
    internal int SoLanKhoiDongTienTrinhSau => _soLanKhoiDongTienTrinhSau;

    /// <summary>Test: tiến trình 1 giả phải tự báo đã bắt đầu gắn. Mặc định host tự báo khi giao việc cho slot 1.</summary>
    internal bool ChoBaoGanThuCong { get; set; }

    /// <summary>Tiến trình 1 đã gửi lệnh gắn / đã vào shop. Mở tiến trình 2…N.</summary>
    internal void BaoTienTrinh1DaBatDauGan()
    {
        _tienTrinh1DaBatDauGan?.TrySetResult();
    }

    /// <summary>CHỖ NỐI TEST: chuẩn bị shop / đếm SP, không Brave. Null = đường thật.</summary>
    internal Func<long, ViecQuanLySp, CancellationToken, Task<ChuanBiTienTrinhKetQua>>? ThanChuanBiTienTrinh { get; set; }

    /// <summary>CHỖ NỐI TEST: mô phỏng danh sách shop Tiến trình 1 đọc lại khi mở cửa sổ (để kiểm nâng cấp khi bước chuẩn bị nhận <c>DanhSachDayDu = false</c> mà không cần mở Brave).</summary>
    internal Func<Task<(IReadOnlyList<ShopListItem> Shops, bool DanhSachDayDu)>>? DocLaiShopTienTrinh1ChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: thân một việc trên một slot. Null = mở worker thật.</summary>
    internal Func<int, ViecHangDoi, ViecQuanLySp, CancellationToken, Task<KetCucViecTienTrinh>>? ThanWorkerTienTrinh { get; set; }

    /// <summary>
    /// CHỖ NỐI TEST: thân Core của đường worker thật (vẫn dựng phiên, vẫn đi <see cref="ChayViecWorkerThatAsync"/>).
    /// Null = gọi <see cref="OrdersBridgeSession.ChayQuanLySpMoiShopAsync"/>. Không Brave.
    /// Tham số cuối trước token: callback ngay sau khi gửi lệnh gắn video.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, ViecQuanLySp, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, Action<ShopListItem, string, string?>, Func<IReadOnlyList<ShopListItem>, IReadOnlyList<ShopListItem>>?, IReadOnlyDictionary<string, IReadOnlyList<string>>?, Action, CancellationToken, Task<KetQuaQuanLySp>>? ThanChayQuanLySpTienTrinh { get; set; }

    /// <summary>CHỖ NỐI TEST: gắn video một shop trên phiên đang mở. Null = <see cref="OrdersBridgeSession.GanVideoMotShopTrenPhienDangMoAsync"/>.</summary>
    internal Func<OrdersBridgeSession, ShopListItem, string, IReadOnlyList<string>?, Action<TienDoQuanLySp>, Action, CancellationToken, Task<KetQuaGanVideoMotShop>>? ThanGanVideoTrenPhien { get; set; }

    /// <summary>CHỖ NỐI TEST: nhận gói <see cref="KeHoachGanVideoPreplanned"/> mà host vừa cắt từ bộ đệm cho từng lô.</summary>
    internal Action<int, ShopListItem, KeHoachGanVideoPreplanned?>? KhiChuanBiLoPreplannedChoTest { get; set; }

    /// <summary>Bộ đệm gắn video hiện tại của shop đang xử lý (test).</summary>
    internal BoDemGanVideoShop? BoDemGanVideoHienTaiChoTest => _boDemGanVideoHienTai;

    /// <summary>
    /// CHỖ NỐI TEST: chạy một shop (Đồng bộ / Xoá bản nháp / Auto Upload) trên phiên đang mở. Null = <see cref="OrdersBridgeSession.ChayMotShopTrenPhienDangMoAsync"/>.
    /// </summary>
    internal Func<OrdersBridgeSession, ShopListItem, ViecQuanLySp, string, AutoUploadShopPipeline?, Action<TienDoQuanLySp>, Action<ShopListItem, string, string?>, bool, CancellationToken, Task<KetQuaMotShopTrenPhien>>? ThanMotShopTrenPhien { get; set; }

    private bool _daLocTheoTickLuot;

    /// <summary>CHỖ NỐI TEST: hồ sơ xem còn tiến trình Brave không. Null = kiểm khoá Chromium trên đĩa.</summary>
    internal Func<string, bool>? HoSoXemConSongChoTest { get; set; }

    /// <summary>
    /// CHỖ NỐI TEST: đếm SP cần gắn của MỘT shop. Null = đường thật <c>videoList</c> trên phiên tiến trình 1,
    /// hoặc (khi chuẩn bị giả đã trả <c>Sp</c>) lọc SP của shop đó.
    /// </summary>
    internal Func<ShopListItem, int, int, CancellationToken, Task<KetQuaDemSpGanVideo>>? ThanDemSpMotShopTienTrinh { get; set; }

    /// <summary>CHỖ NỐI TEST: nghỉ giữa shop. Null = nghỉ thật trên phiên tiến trình 1.</summary>
    internal Func<CancellationToken, Task>? NghiGiuaShopTienTrinhChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: chờ nguội 429. Null = chờ thật.</summary>
    internal Func<TimeSpan, CancellationToken, Task>? ChoNguoiTienTrinhChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: chờ giãn cách giữa các tiến trình khi vào cùng shop gắn video (và nghỉ ngắn sau đếm SP). Null = chỉ chờ thật trên đường trình duyệt thật.</summary>
    internal Func<TimeSpan, CancellationToken, Task>? ChoGianCachVaoShopVideoChoTest { get; set; }

    /// <summary>Test: worker slot đã vào picker chưa.</summary>
    internal bool WorkerDaVaoPickerChoTest(int slot)
    {
        lock (_khoaWorker) return _workerDaVaoPicker.Contains(slot);
    }

    private string? _khoaTienTrinh1;
    private IReadOnlyList<SpCanGan> _spChuanBiGia = Array.Empty<SpCanGan>();

    /// <summary>Khoá điều khiển tiến trình 1 của lượt (test: đếm và gắn phải cùng khoá).</summary>
    internal string? KhoaTienTrinh1ChoTest => _khoaTienTrinh1;

    /// <summary>Khoá điều khiển worker slot (test).</summary>
    internal string? KhoaWorkerChoTest(int slot)
    {
        lock (_khoaWorker) return _khoaDieuKhienWorker.TryGetValue(slot, out var k) ? k : null;
    }

    /// <summary>Làn của phiên worker slot (test) — host nhớ làn lúc dựng, không đọc <c>OrdersBridgeSession.Lan</c> (internal Core).</summary>
    internal LanCauNoi? LanWorkerChoTest(int slot)
    {
        lock (_khoaWorker) return _workerLan.TryGetValue(slot, out var lan) ? lan : null;
    }

    /// <summary>Loại lỗi gắn video còn giữ của shop (test).</summary>
    internal string? LoaiLoiShopVideoChoTest(string khoaShop)
    {
        lock (_khoaLoaiLoiShopVideo) return _loaiLoiShopVideo.TryGetValue(khoaShop, out var loai) ? loai : null;
    }

    /// <summary>Số shop 429 liên tiếp của lượt gắn video (test).</summary>
    internal int So429LienTiepVideoChoTest => _so429LienTiepVideo;

    /// <summary>Worker phụ đã tạm ngắt cả lượt (test).</summary>
    internal bool SlotTamNgatChoTest(int slot)
    {
        lock (_khoaWorker) return _slotTamNgat.Contains(slot);
    }

    private async Task<string?> ChayNhieuTienTrinhAsync(long accountId, ViecQuanLySp viec)
    {
        var vm = _luotTuDong;
        if (vm is null || vm.AccountId != accountId)
        {
            var cau = "Lượt Tự động Product Man này thuộc tài khoản khác với tài khoản đang chọn — bấm lại nút trên ribbon Product Man.";
            DatTrangThai(cau);
            Log(EmailCua(accountId), "[Tự động Product Man] " + cau);
            return cau;
        }
        if (vm.DangChay) return null;

        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            Log(null, "[Tự động Product Man] " + KhongConTaiKhoan);
            DatTrangThai(KhongConTaiKhoan);
            return KhongConTaiKhoan;
        }

        var email = acc.Email;
        var ten = viec.TenViec();
        var n = Math.Clamp(_soTienTrinhLuot, 1, ChiaViecTienTrinh.TranTienTrinh);
        var chiaShop = ChiaViecTienTrinh.LaViecChiaShop(viec);
        var k = chiaShop ? null : _soSpMoiTienTrinhLuot;   // Đồng bộ / Xoá nháp / Upload bỏ qua ô SP
        var coVong = VongTuDong.CoVong(viec) && !(viec == ViecQuanLySp.UploadSp && _uploadPlanLuot is not null);
        var coTruoc = DangChayTuDong;
        vm.BatDau(viec);
        if (LaViecCoBangTienDo(viec)) BatDauBangTienDo(ten, email, BangTienDoVong.CauDangMoListShop, n);
        PhatTuDongDoiNeuDoi(coTruoc);
        _viecDangChay = viec;
        _dangNhieuTienTrinh = true;
        _daNapLuoiVaCoCauTienDo = false;
        _daLocTheoTickLuot = false;
        _soLanKhoiDongTienTrinhSau = 0;
        _soLanChepHoSoXem = 0;
        _phienTienTrinh1 = null;
        _khoaTienTrinh1 = null;
        _slot1DungHoSoXem = false;
        _tienTrinh1DaThuMoLai = false;
        _soLoiMoLaiTienTrinh1LienTiep = 0;
        _boDemGanVideoHienTai = null;
        _spChuanBiGia = Array.Empty<SpCanGan>();
        lock (_khoaWorker)
        {
            _khoaDieuKhienWorker.Clear();
            _workerDaVaoPicker.Clear();
        }
        lock (_khoaWorker) _phienDaNhanLenhSellerApp.Clear();
        lock (_khoaLoaiLoiShopVideo) { _loaiLoiShopVideo.Clear(); _tomTatLoiShopVideo.Clear(); }
        _giuCuaSoCaptcha = false;
        _loaiDungTienTrinh = null;
        _tomTatDungTienTrinh = null;
        lock (_khoaWorker)
        {
            _slotTamNgat.Clear();
            _soLoiChuanBiLienTiep.Clear();
            _loaiLoiLanTheoSlot.Clear();
        }
        _so429LienTiepVideo = 0;
        _soLanCho429Video = 0;
        _ten429LienTiepVideo.Clear();
        _tenShopDangGan = null;
        _khoaShopDangGan = null;
        _spShopDangGan = 0;
        _shopDangLamTheoSlot.Clear();
        Log(email, chiaShop
            ? $"[Tự động Product Man] {ten}: mở lượt {n} tiến trình, mỗi tiến trình một shop."
            : $"[Tự động Product Man] {ten}: mở lượt {n} tiến trình, {(k is int kk ? kk + " SP / tiến trình" : "chia đều")}.");

        string? cauCuoi = null;
        using var cts = new CancellationTokenSource();
        _quanLySpCts = cts;
        _quanLySpAccountId = accountId;
        IReadOnlyList<ShopListItem>? shopHienCo = null;
        var danhSachDayDu = true;
        var daDanhDauLuot = new HashSet<string>(StringComparer.Ordinal);
        TrangThaiChiaShopLuot? stChia = null;
        try
        {
            DongCuaSoHoSoXem();
            var thoat = await ChoLuotXemThoatAsync(cts.Token);
            if (cts.IsCancellationRequested)
            {
                cauCuoi = $"Đã dừng {ten}.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }
            if (!thoat)
            {
                cauCuoi = "Lượt xem cũ chưa thoát được — đợi vài giây rồi bấm lại.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            if (viec == ViecQuanLySp.Video)
            {
                var (proxyOk, proxyLoi) = await BatDauPhienProxyGanVideoAsync(email, n, cts.Token);
                if (!proxyOk)
                {
                    cauCuoi = proxyLoi ?? "Không khởi tạo được proxy cho lượt Gắn video.";
                    Log(email, "[Tự động Product Man] " + cauCuoi);
                    return cauCuoi;
                }
            }

            ChuanBiTienTrinhKetQua chuanBi;
            if (ThanChuanBiTienTrinh is { } gia)
            {
                chuanBi = await gia(accountId, viec, cts.Token);
            }
            else
            {
                chuanBi = await ChuanBiThatAsync(accountId, email, viec, cts.Token);
            }

            shopHienCo = chuanBi.ShopHienCo;
            danhSachDayDu = chuanBi.DanhSachDayDu;
            if (cts.IsCancellationRequested)
            {
                cauCuoi = $"Đã dừng {ten}.";
                return cauCuoi;
            }
            if (chuanBi.Captcha)
            {
                cauCuoi = chuanBi.Loi ?? "Rơi vào trang verify/captcha.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }
            if (chuanBi.Loi is not null)
            {
                cauCuoi = chuanBi.Loi;
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            var shops = chuanBi.Shops;
            if (ThanChuanBiTienTrinh is not null && viec == ViecQuanLySp.UploadSp && _uploadPlanLuot is { } planGia)
            {
                var spShopIdsGia = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
                shops = shops.Where(s =>
                {
                    spShopIdsGia.TryGetValue(OrdersBridgeSession.KhoaShop(s), out var verifiedId);
                    return MatchAutoUploadShopTarget(planGia.Shops, s, verifiedId) is not null;
                }).ToList();
                chuanBi = chuanBi with { Shops = shops };
            }
            if (ThanChuanBiTienTrinh is not null && viec == ViecQuanLySp.Video && _chiChayKhoaShopVideoLuot is { } tapChonGia)
            {
                if (KhoVong.Doc(accountId, viec) is null)
                    KhoVong.BatDauVongMoi(accountId, viec, GioVongTuDong());
                var daXongGia = new HashSet<string>(KhoVong.Doc(accountId, viec)?.DaXong ?? Array.Empty<string>(), StringComparer.Ordinal);
                var spShopIdsGia = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
                var tenTrungGia = TimTenShopTrungTrenPicker(shopHienCo ?? shops);
                if (shopHienCo is not null)
                    _daLocTheoTickLuot = shopHienCo.Any(s => !KhopKhoaShopChon(s, tapChonGia, spShopIdsGia, tenTrungGia) && !daXongGia.Contains(OrdersBridgeSession.KhoaShop(s)));
                shops = shops.Where(s => KhopKhoaShopChon(s, tapChonGia, spShopIdsGia, tenTrungGia)).ToList();
                var khoaChon = shops.Select(OrdersBridgeSession.KhoaShop).ToHashSet(StringComparer.Ordinal);
                chuanBi = chuanBi with
                {
                    Shops = shops,
                    Sp = (chuanBi.Sp ?? Array.Empty<SpCanGan>()).Where(sp => khoaChon.Contains(sp.KhoaShop) || tapChonGia.Contains(sp.KhoaShop)).ToList(),
                };
            }
            if (LaViecCoBangTienDo(viec) && shopHienCo is not null)
            {
                var daCoLuoi = false;
                lock (_khoaBang) { daCoLuoi = _banTienDo?.Dong is { Count: > 0 }; }
                if (!daCoLuoi)
                    NapLuoiSauDocShop(accountId, viec, shopHienCo, shops);
            }

            if (!chiaShop)
            {
                if (shops.Count == 0 && danhSachDayDu && DocLaiShopTienTrinh1ChoTest is null)
                {
                    cauCuoi = $"{ten}: không còn shop nào để chạy.";
                    Log(email, "[Tự động Product Man] " + cauCuoi);
                    return cauCuoi;
                }
                _spChuanBiGia = chuanBi.Sp ?? Array.Empty<SpCanGan>();
                cauCuoi = await ChayGanVideoTungShopAsync(
                    accountId, email, ten, n, k, shops, shopHienCo, coVong, daDanhDauLuot, chuanBi.SoBoQuaLuot, cts, danhSachDayDu);
                return cauCuoi;
            }

            var tongSp = chuanBi.Sp.Count;
            stChia = new TrangThaiChiaShopLuot(accountId, email, viec, shops, shopHienCo, danhSachDayDu, chuanBi.SoBoQuaLuot);
            _trangThaiChiaShopLuot = stChia;
            if (!stChia.DanhSachDayDu && DocLaiShopTienTrinh1ChoTest is { } docLaiChiaShopGia)
            {
                var (dsDocLai, dayDuDocLai) = await docLaiChiaShopGia();
                GopShopBoSungChiaShop(stChia, dsDocLai, dayDuDocLai);
            }
            lock (stChia.Khoa)
            {
                shops = stChia.Shops.ToList();
                shopHienCo = stChia.ShopHienCo;
                danhSachDayDu = stChia.DanhSachDayDu;
            }
            var coTheDocBuPicker = !danhSachDayDu && ThanWorkerTienTrinh is null && ThanMotShopTrenPhien is null;
            if (shops.Count == 0 && !coTheDocBuPicker)
            {
                cauCuoi = !danhSachDayDu
                    ? $"{ten}: bảng chọn shop chưa đọc đủ các trang ({shopHienCo?.Count ?? 0} shop) và chưa thấy shop cần chạy ở các trang vừa đọc — thử chạy lại."
                    : $"{ten}: không còn shop nào để chạy.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            if (ThanWorkerTienTrinh is null)
            {
                var hoSoChoChep = _duongHoSoXem;
                Process? cuaChoChep = null;
                try { cuaChoChep = _xemCuaSo ?? _xemPhien?.Process; } catch { cuaChoChep = _xemCuaSo; }
                DongCuaSoHoSoXem();
                await ChoLuotXemThoatAsync(CancellationToken.None);
                var braveDaThoat = await ChoBraveThoatAsync(cts.Token, hoSoChoChep, cuaChoChep);
                var soChep = 0;
                if (!braveDaThoat)
                {
                    Log(email, "[Tự động Product Man] Brave hồ sơ xem chưa thoát hẳn — không chép hồ sơ lúc này.");
                }
                else
                {
                    soChep = ChepHoSoChoWorker(accountId, n, slotTu: 1, email);
                }

                if (soChep > 0)
                {
                    if (soChep < n)
                    {
                        Log(email, $"[Tự động Product Man] Chép hồ sơ lỗi — giảm còn {soChep} tiến trình.");
                        n = soChep;
                        _soTienTrinhLuot = soChep;
                        GioiHanSoSlotTienDo(soChep);
                    }
                    if (coTheDocBuPicker && ThanChuanBiTienTrinh is null)
                    {
                        var acc1 = _svc.GetAccount(accountId)!;
                        var login1 = VaoThangBanHang.DungLoginChoVong(acc1, _svc.Results);
                        var phien1 = PhienWorker(accountId, 1, email);
                        var khoa1 = LayKhoaDieuKhienSlot(1, batBuocMoi: false);
                        var (ds1, err1, cap1) = await phien1.ChuanBiVaDocShopQuanLySpAsync(login1, khoa1, viec == ViecQuanLySp.XoaNhap, cts.Token);
                        if (cap1)
                        {
                            _giuCuaSoCaptcha = true;
                            cauCuoi = err1 ?? "Rơi vào trang verify/captcha.";
                            Log(email, "[Tự động Product Man] " + cauCuoi);
                            return cauCuoi;
                        }
                        if (err1 is not null)
                        {
                            Log(email, $"[Tự động Product Man] Đọc bù danh sách shop trên tiến trình 1 lỗi: {err1}");
                        }
                        else
                        {
                            lock (_khoaWorker) _workerDaVaoPicker.Add(1);
                            GopShopBoSungChiaShop(stChia, ds1, phien1.DanhSachShopDayDu);
                        }
                    }
                }
                else
                {
                    Log(email, "[Tự động Product Man] Chưa chép được hồ sơ sang worker — giảm còn 1 tiến trình trên hồ sơ xem.");
                    n = 1;
                    _soTienTrinhLuot = 1;
                    _slot1DungHoSoXem = true;
                    GioiHanSoSlotTienDo(1);
                    var (_, loiMo1, capMo1) = await MoLaiCuaSoTienTrinh1Async(accountId, email, OrdersBridgeSession.SinhKhoaDieuKhien(), cts, viec == ViecQuanLySp.XoaNhap, viec.TenViec());
                    if (capMo1 || loiMo1 is not null)
                    {
                        cauCuoi = loiMo1 ?? "Rơi vào trang verify/captcha.";
                        Log(email, "[Tự động Product Man] " + cauCuoi);
                        return cauCuoi;
                    }
                }
                lock (stChia.Khoa)
                {
                    shops = stChia.Shops.ToList();
                    shopHienCo = stChia.ShopHienCo;
                    danhSachDayDu = stChia.DanhSachDayDu;
                }
                if (shops.Count == 0)
                {
                    cauCuoi = !danhSachDayDu
                        ? $"{ten}: bảng chọn shop chưa đọc đủ các trang ({shopHienCo?.Count ?? 0} shop) và chưa thấy shop cần chạy ở các trang vừa đọc — thử chạy lại."
                        : $"{ten}: không còn shop nào để chạy.";
                    Log(email, "[Tự động Product Man] " + cauCuoi);
                    return cauCuoi;
                }
                if (viec == ViecQuanLySp.UploadSp)
                    ChuanBiPipelineUploadLuot(accountId);
            }

            List<ViecHangDoi> hangViec = shops.Select(s =>
            {
                var khoaShop = OrdersBridgeSession.KhoaShop(s);
                return new ViecHangDoi("shop-" + khoaShop, khoaShop);
            }).ToList();

            if (hangViec.Count == 0)
            {
                cauCuoi = $"{ten}: không còn shop nào để chạy.";
                return cauCuoi;
            }

            var hang = new HangDoiTienTrinh(hangViec);
            stChia.Hang = hang;
            _tienTrinh1DaBatDauGan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _tienTrinh1DaBatDauGan.TrySetResult();
            var ketShop = new Dictionary<string, KetQuaQuanLySpMotShop>(StringComparer.Ordinal);
            var spXongShop = new Dictionary<string, int>(StringComparer.Ordinal);
            var spTongShop = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var g in chuanBi.Sp.GroupBy(s => s.KhoaShop, StringComparer.Ordinal))
                spTongShop[g.Key] = g.Count();

            KhoiTaoTienDoLuot(chiaShop, tongSp, shops, chuanBi.Sp);
            BaoTienDoLuot();

            async Task<KetQuaLamViec> Lam(int slot, ViecHangDoi v, CancellationToken ct)
            {
                lock (_khoaWorker) _loaiLoiLanTheoSlot.Remove(slot);
                if (slot > 1)
                    Interlocked.CompareExchange(ref _soLanKhoiDongTienTrinhSau, 1, 0);
                Log(email, $"[Tự động Product Man] giao việc {v.Id} cho tiến trình {slot}");
                var khoaGiao = KhoaShopCuaViec(v, chiaShop).ToList();
                IReadOnlyList<ShopListItem> shopsSnap;
                bool boQuaDoDungThuLai;
                lock (stChia.Khoa)
                {
                    shopsSnap = stChia.Shops.ToList();
                    boQuaDoDungThuLai = stChia.DangThuLaiCuoiLuot && stChia.DungThuLaiCuoiLuot;
                }
                if (!boQuaDoDungThuLai)
                    BaoBatDauViecTienTrinh(slot, v, shopsSnap);
                KetCucViecTienTrinh kc;
                try
                {
                    if (ThanWorkerTienTrinh is { } thanGia)
                    {
                        kc = await thanGia(slot, v, viec, ct);
                        BaoKetThucViecGia(slot, v, kc, chiaShop, shopsSnap, spXongShop);
                        BaoRoiSlotTienTrinh(slot, khoaGiao, kc, chiaShop);
                        return BocKetQuaLam(slot, kc, v);
                    }

                    kc = await ChayViecWorkerThatAsync(accountId, email, viec, slot, v, shopsSnap, ketShop, spXongShop, spTongShop,
                        () => { },
                        mot =>
                        {
                            Log(email, $"[Tự động Product Man] {mot.ShopName}: " + (mot.Ok ? "xong — " : "LỖI — ") + mot.TomTat);
                            lock (ketShop) { ketShop[mot.ShopLogin] = mot; }
                            if (chiaShop)
                            {
                                if (mot.Ok)
                                {
                                    bool moiOk;
                                    lock (stChia.Khoa) moiOk = stChia.ShopDaXongOk.Add(mot.ShopLogin);
                                    if (moiOk)
                                    {
                                        Interlocked.Increment(ref _soShopXongLuot);
                                        BaoTienDoLuot();
                                    }
                                }
                                if (coVong)
                                {
                                    try
                                    {
                                        if (VongTuDong.GhiKetQuaShop(KhoVong, accountId, viec, mot, GioVongTuDong()))
                                            lock (daDanhDauLuot) { daDanhDauLuot.Add(mot.ShopLogin); }
                                    }
                                    catch { /* phụ */ }
                                }
                                if (LaViecCoBangTienDo(viec)) GhiKetQuaTienDo(mot);
                                if (_uploadPlanLuot is not null)
                                {
                                    var formId = TimAccountFormIdUpload(accountId, _uploadPlanLuot, mot.ShopName, mot.ShopLogin, spShopIdsLuot: _uploadSpShopIdsLuot);
                                    try { _tienDoTuDong?.Invoke(AutoUploadTienDoTin.XongShop(mot.Ok, mot.ShopName, mot.ShopLogin, formId, mot.TomTat)); } catch { /* phụ */ }
                                }
                            }
                        },
                        (dong, spId, tenShop) =>
                        {
                            var lyDo = _svc.OnShopVerified(accountId, OrdersBridgeSession.KhoaShop(dong), spId, tenShop, KhopChiTheoTen(dong, spId));
                            if (lyDo is null && _uploadSpShopIdsLuot is { } map && !string.IsNullOrWhiteSpace(spId))
                                map[OrdersBridgeSession.KhoaShop(dong)] = spId.Trim();
                            if (lyDo is not null) Log(email, $"[Tự động Product Man] {dong.ShopName}: KHÔNG ghi sp_shop_id — {lyDo}");
                        },
                        ct);
                    BaoRoiSlotTienTrinh(slot, khoaGiao, kc, chiaShop);
                    var conViecNghi = false;
                    if (chiaShop && stChia is not null)
                    {
                        lock (stChia.Khoa)
                            conViecNghi = !(stChia.DangThuLaiCuoiLuot && stChia.DungThuLaiCuoiLuot) && (stChia.Hang?.SoViecConLai > 0);
                    }
                    else if (chiaShop)
                    {
                        conViecNghi = hang.SoViecConLai > 0;
                    }
                    if (kc == KetCucViecTienTrinh.Xong && conViecNghi)
                    {
                        try
                        {
                            CapNhatSlotTienDo(slot, "Đang nghỉ", "—", "Nghỉ giữa hai shop…");
                            if (NghiGiuaShopTienTrinhChoTest is { } nghiGia)
                            {
                                await nghiGia(ct);
                            }
                            else
                            {
                                OrdersBridgeSession? phienNghi;
                                if (slot == 1 && _slot1DungHoSoXem)
                                {
                                    phienNghi = _phienTienTrinh1;
                                }
                                else
                                {
                                    lock (_khoaWorker) _workerPhien.TryGetValue(slot, out phienNghi);
                                }
                                if (phienNghi is not null)
                                    await phienNghi.NghiGiuaShopQuanLySpChoWorkerAsync(viec, ct);
                                else
                                    await Task.Delay(Random.Shared.Next(30_000, 60_001), ct);
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { /* nghỉ là phụ; shop đã xong */ }
                    }
                    if (chiaShop && kc != KetCucViecTienTrinh.DungCaLuot)
                        return new KetQuaLamViec(kc, null, null, v.CoTienTrienLanNay);
                    return BocKetQuaLam(slot, kc, v);
                }
                catch
                {
                    BaoRoiSlotTienTrinh(slot, khoaGiao, KetCucViecTienTrinh.LoiGiaoLai, chiaShop);
                    throw;
                }
            }

            int xong, loi;
            bool dungCa;
            string? lyDoDung;
            _hangDoiHienTai = hang;
            try
            {
            (xong, loi, dungCa, lyDoDung) = await HangDoiTienTrinh.ChayAsync(
                hang, n, Lam, m => Log(email, m.StartsWith("[Tự động]", StringComparison.Ordinal) ? "[Tự động Product Man]" + m["[Tự động]".Length..] : m), cts.Token,
                null);
            }
            finally { if (ReferenceEquals(_hangDoiHienTai, hang)) _hangDoiHienTai = null; }

            var daThuHoan = 0;
            while (!cts.IsCancellationRequested && !dungCa)
            {
                List<ShopListItem>? shopVetMoi = null;
                List<ShopListItem>? dotHoan = null;
                string loaiChu = "403";
                lock (stChia.Khoa)
                {
                    if (stChia.ShopMoiPhatHienPha2.Count > 0)
                    {
                        shopVetMoi = stChia.ShopMoiPhatHienPha2.ToList();
                        stChia.ShopMoiPhatHienPha2.Clear();
                    }
                    else if (daThuHoan < stChia.HoanCuoiLuot.Count)
                    {
                        dotHoan = stChia.HoanCuoiLuot.Skip(daThuHoan).ToList();
                        daThuHoan += dotHoan.Count;
                        var co429 = dotHoan.Any(s => stChia.LoaiHoanCuoiLuot.TryGetValue(OrdersBridgeSession.KhoaShop(s), out var l) && l == "rate-limit");
                        var co403 = dotHoan.Any(s => !stChia.LoaiHoanCuoiLuot.TryGetValue(OrdersBridgeSession.KhoaShop(s), out var l) || l != "rate-limit");
                        loaiChu = co429 && co403 ? "403 và 429" : co429 ? "429" : "403";
                    }
                }

                if (shopVetMoi is not null)
                {
                    var hangVetMoi = new HangDoiTienTrinh(shopVetMoi.Select(s =>
                    {
                        var kShop = OrdersBridgeSession.KhoaShop(s);
                        return new ViecHangDoi("shop-" + kShop, kShop);
                    }));
                    lock (stChia.Khoa)
                    {
                        stChia.DangThuLaiCuoiLuot = false;
                        stChia.DungThuLaiCuoiLuot = false;
                        stChia.Hang = hangVetMoi;
                    }
                    _hangDoiHienTai = hangVetMoi;
                    try
                    {
                        var (_, _, dungVet, lyDoVet) = await HangDoiTienTrinh.ChayAsync(
                            hangVetMoi, n, Lam, m => Log(email, m.StartsWith("[Tự động]", StringComparison.Ordinal) ? "[Tự động Product Man]" + m["[Tự động]".Length..] : m), cts.Token,
                            null, SlotTamNgatHienTai());
                        if (dungVet)
                        {
                            dungCa = true;
                            lyDoDung ??= lyDoVet;
                        }
                    }
                    finally { if (ReferenceEquals(_hangDoiHienTai, hangVetMoi)) _hangDoiHienTai = null; }
                    continue;
                }

                if (dotHoan is not null)
                {
                    var cauCho = $"{dotHoan.Count} shop bị Shopee từ chối ({loaiChu}) — chờ {(int)ChoThuLaiCuoiLuotChiaShop.TotalMinutes} phút rồi thử lại";
                    Log(email, "[Tự động Product Man] " + cauCho + ": " + string.Join(", ", dotHoan.Select(s => s.ShopName)) + ".");
                    BaoCauTienDo(cauCho);
                    await ChoNguoiChiaShopAsync(1, "Chờ thử lại", cauCho, ChoThuLaiCuoiLuotChiaShop, cts.Token);

                    var hangThuLai = new HangDoiTienTrinh(dotHoan.Select(s =>
                    {
                        var kShop = OrdersBridgeSession.KhoaShop(s);
                        return new ViecHangDoi("shop-" + kShop, kShop);
                    }));
                    lock (stChia.Khoa)
                    {
                        stChia.DangThuLaiCuoiLuot = true;
                        stChia.So429CuoiLuot = 0;
                        stChia.DungThuLaiCuoiLuot = false;
                        stChia.Hang = hangThuLai;
                    }
                    _hangDoiHienTai = hangThuLai;
                    try
                    {
                        var (_, _, dungLai, lyDoLai) = await HangDoiTienTrinh.ChayAsync(
                            hangThuLai, n, Lam, m => Log(email, m.StartsWith("[Tự động]", StringComparison.Ordinal) ? "[Tự động Product Man]" + m["[Tự động]".Length..] : m), cts.Token,
                            null, SlotTamNgatHienTai());
                        if (dungLai)
                        {
                            dungCa = true;
                            lyDoDung ??= lyDoLai;
                        }
                    }
                    finally { if (ReferenceEquals(_hangDoiHienTai, hangThuLai)) _hangDoiHienTai = null; }
                    continue;
                }

                break;
            }

            if (!chiaShop)
            {
                foreach (var shop in shops)
                {
                    var khoaShop = OrdersBridgeSession.KhoaShop(shop);
                    spTongShop.TryGetValue(khoaShop, out var tong);
                    spXongShop.TryGetValue(khoaShop, out var xongSp);
                    if (tong > 0 && xongSp >= tong)
                    {
                        var mot = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName, true, $"gắn xong {xongSp}/{tong} SP");
                        try
                        {
                            if (VongTuDong.GhiKetQuaShop(KhoVong, accountId, viec, mot, GioVongTuDong()))
                                lock (daDanhDauLuot) { daDanhDauLuot.Add(khoaShop); }
                        }
                        catch { /* phụ */ }
                        if (LaViecCoBangTienDo(viec)) GhiKetQuaTienDo(mot);
                    }
                }
            }

            int tongShopCuoi;
            int soBoQuaCuoi;
            lock (stChia.Khoa)
            {
                tongShopCuoi = stChia.Shops.Count;
                shopHienCo = stChia.ShopHienCo;
                danhSachDayDu = stChia.DanhSachDayDu;
                soBoQuaCuoi = stChia.SoBoQuaLuot;
            }
            if (cts.IsCancellationRequested)
                cauCuoi = $"Đã dừng {ten}.";
            else if (dungCa)
                cauCuoi = lyDoDung ?? $"{ten} dừng cả lượt.";
            else if (chiaShop && ThanWorkerTienTrinh is null)
            {
                List<KetQuaQuanLySpMotShop> tatCaKq;
                lock (ketShop) tatCaKq = ketShop.Values.ToList();
                var soOk = tatCaKq.Count(m => m.Ok);
                var dsHong = tatCaKq.Where(m => !m.Ok).ToList();
                var chuaCoKq = Math.Max(0, tongShopCuoi - tatCaKq.Count);
                var tongLoi = dsHong.Count + chuaCoKq;
                cauCuoi = tongLoi == 0
                    ? $"{ten} xong {soOk}/{tongShopCuoi} shop ({n} tiến trình)."
                    : $"{ten} xong {soOk}/{tongShopCuoi} shop, lỗi {tongLoi}"
                      + (dsHong.Count > 0
                          ? ": " + string.Join("; ", dsHong.Take(3).Select(s => $"{s.ShopName} ({s.TomTat})"))
                            + (dsHong.Count > 3 ? $"; … (+{dsHong.Count - 3})" : "")
                          : "")
                      + $" ({n} tiến trình).";
            }
            else
                cauCuoi = chiaShop
                    ? $"{ten} xong {xong}/{tongShopCuoi} shop" + (loi > 0 ? $", lỗi {loi}" : "") + $" ({n} tiến trình)."
                    : $"{ten} xong {xong} việc" + (loi > 0 ? $", lỗi {loi}" : "") + $" ({n} tiến trình).";

            if (shopHienCo is not null && coVong)
            {
                List<KetQuaQuanLySpMotShop> tatCaKqChoVong;
                string? shopGayDung;
                lock (ketShop) tatCaKqChoVong = ketShop.Values.ToList();
                lock (stChia.Khoa) shopGayDung = stChia.ShopGayDung;
                var kqGia = new KetQuaQuanLySp(
                    tatCaKqChoVong,
                    tongShopCuoi,
                    dungCa && (lyDoDung?.Contains("captcha", StringComparison.OrdinalIgnoreCase) ?? false),
                    dungCa ? cauCuoi : null,
                    null,
                    ShopGayDung: shopGayDung);
                KetThucLuotVong(accountId, email, viec, shopHienCo, VongTuDong.QuyetDinhSauLuot(cts.IsCancellationRequested, kqGia), kqGia.ShopGayDung, DaDanhDauThem(daDanhDauLuot, kqGia.ShopGayDung), kqGia, cts.IsCancellationRequested, danhSachDayDu);
            }
            if (soBoQuaCuoi > 0) cauCuoi += $" (chạy tiếp vòng dở: bỏ qua {soBoQuaCuoi} shop đã chạy từ lượt trước)";
            Log(email, "[Tự động Product Man] " + cauCuoi);
            return cauCuoi;
        }
        catch (OperationCanceledException)
        {
            cauCuoi = $"Đã dừng {ten}.";
            Log(email, "[Tự động Product Man] " + cauCuoi);
            string? shopGayDung = null;
            if (stChia is not null)
            {
                lock (stChia.Khoa)
                {
                    shopHienCo = stChia.ShopHienCo;
                    danhSachDayDu = stChia.DanhSachDayDu;
                    shopGayDung = stChia.ShopGayDung;
                }
            }
            if (shopHienCo is not null && coVong)
                KetThucLuotVong(accountId, email, viec, shopHienCo, false, shopGayDung, DaDanhDauThem(daDanhDauLuot, shopGayDung), null, true, danhSachDayDu);
            return cauCuoi;
        }
        catch (Exception ex)
        {
            cauCuoi = $"Lỗi {ten}: {ex.Message}";
            Log(email, "[Tự động Product Man] " + cauCuoi);
            return cauCuoi;
        }
        finally
        {
            await DongKhungTienTrinh1Async();
            if (!_giuCuaSoCaptcha)
            {
                DongMoiWorkerTienTrinh();
                try { DongCuaSoHoSoXem(); } catch { /* đóng cửa sổ đếm / tiến trình 1 là best-effort */ }
                if (viec == ViecQuanLySp.Video) KetThucPhienProxyGanVideo();
            }
            DonPipelineUploadLuot();
            _trangThaiChiaShopLuot = null;
            _dangNhieuTienTrinh = false;
            if (!_giuCuaSoCaptcha)
            {
                try { DonTamLanXemNenSau(); } catch { /* dọn tạm sau lượt là best-effort */ }
            }
            _daNapLuoiVaCoCauTienDo = false;
            _phienTienTrinh1 = null;
            _boDemGanVideoHienTai = null;
            _slot1DungHoSoXem = false;
            if (ReferenceEquals(_quanLySpCts, cts)) { _quanLySpCts = null; _quanLySpAccountId = null; }
            _viecDangChay = null;
            var biDung = cts.IsCancellationRequested;
            _luotCuoiBiDung = biDung;
            var coTruocKet = DangChayTuDong;
            vm.KetThuc(cauCuoi);
            if (LaViecCoBangTienDo(viec)) KetThucBangTienDo(cauCuoi);
            PhatTuDongDoiNeuDoi(coTruocKet);
            TiepTucHangXoaLiveSauViec(biDung);
        }
    }

    /// <summary>
    /// Gắn video nhiều tiến trình: đếm một shop, chia SP shop đó, tiến trình 1 gắn trên cửa sổ đã đếm,
    /// tiến trình 2…N vào cùng shop sau <c>khiDaGuiLenhGanVideo</c>. Shop xong mới đếm shop kế. Worker giữ phiên giữa các shop.
    /// </summary>
    private async Task<string?> ChayGanVideoTungShopAsync(
        long accountId,
        string email,
        string ten,
        int n,
        int? k,
        IReadOnlyList<ShopListItem> shops,
        IReadOnlyList<ShopListItem>? shopHienCo,
        bool coVong,
        HashSet<string> daDanhDauLuot,
        int soBoQuaLuot,
        CancellationTokenSource cts,
        bool danhSachDayDu = true)
    {
        var viec = ViecQuanLySp.Video;
        string? loiMoTienTrinh1 = null;
        var captchaMo = false;
        IReadOnlyList<ShopListItem>? dsDocLai = null;
        var dayDuDocLai = false;
        try
        {
            (n, loiMoTienTrinh1, captchaMo, dsDocLai, dayDuDocLai) = await ChepHoSoVaMoTienTrinh1Async(accountId, email, n, cts);
        }
        catch (OperationCanceledException)
        {
            loiMoTienTrinh1 = $"Đã dừng {ten}.";
        }
        if (cts.IsCancellationRequested)
        {
            if (shopHienCo is not null && coVong)
                KetThucLuotVong(accountId, email, viec, shopHienCo, false, null, DaDanhDauThem(daDanhDauLuot, null), null, true, danhSachDayDu);
            return $"Đã dừng {ten}.";
        }
        if (captchaMo || loiMoTienTrinh1 is not null)
        {
            var cauMo = loiMoTienTrinh1 ?? "Rơi vào trang verify/captcha.";
            Log(email, "[Tự động Product Man] " + cauMo);
            if (shopHienCo is not null && coVong)
            {
                var kqMo = new KetQuaQuanLySp(Array.Empty<KetQuaQuanLySpMotShop>(), shops.Count, captchaMo, captchaMo ? cauMo : null, captchaMo ? null : cauMo);
                KetThucLuotVong(accountId, email, viec, shopHienCo, VongTuDong.QuyetDinhSauLuot(false, kqMo), kqMo.ShopGayDung, DaDanhDauThem(daDanhDauLuot, kqMo.ShopGayDung), kqMo, false, danhSachDayDu);
            }
            return cauMo;
        }

        if (!danhSachDayDu && dsDocLai is { Count: > 0 })
        {
            var daCapNhat = false;
            if (dayDuDocLai)
            {
                shopHienCo = dsDocLai;
                danhSachDayDu = true;
                daCapNhat = true;
                Log(email, $"[Tự động Product Man] Tiến trình 1 đã đọc đủ bảng chọn shop ({dsDocLai.Count} shop) — cập nhật lại danh sách và bảng tiến độ.");
            }
            else
            {
                var gop = OrdersBridgeSession.GopDanhSachShopPicker(shopHienCo ?? Array.Empty<ShopListItem>(), dsDocLai);
                if (gop.Count > (shopHienCo?.Count ?? 0))
                {
                    shopHienCo = gop;
                    daCapNhat = true;
                    Log(email, $"[Tự động Product Man] Tiến trình 1 đọc thêm shop (gộp được {gop.Count} shop, vẫn chưa đủ trang) — cập nhật lại danh sách và bảng tiến độ.");
                }
            }
            if (daCapNhat && shopHienCo is not null)
            {
                shops = LocShopSauDocPicker(accountId, email, viec, shopHienCo, danhSachDayDu, out soBoQuaLuot);
                NapLuoiSauDocShop(accountId, viec, shopHienCo, shops);
            }
        }
        if (shops.Count == 0)
        {
            var cauTrong = !danhSachDayDu
                ? $"{ten}: bảng chọn shop chưa đọc đủ các trang ({shopHienCo?.Count ?? 0} shop) và chưa thấy shop cần chạy ở các trang vừa đọc — thử chạy lại."
                : $"{ten}: không còn shop nào để chạy.";
            if (shopHienCo is not null && coVong && !danhSachDayDu)
                KetThucLuotVong(accountId, email, viec, shopHienCo, false, null, DaDanhDauThem(daDanhDauLuot, null), null, nguoiDungHuy: true, danhSachDayDu: false);
            Log(email, "[Tự động Product Man] " + cauTrong);
            return cauTrong;
        }

        KhoiTaoTienDoLuot(chiaShop: false, tongSp: 0, shops, Array.Empty<SpCanGan>());

        var ketShop = new Dictionary<string, KetQuaQuanLySpMotShop>(StringComparer.Ordinal);
        var spXongShop = new Dictionary<string, int>(StringComparer.Ordinal);
        var spTongShop = new Dictionary<string, int>(StringComparer.Ordinal);
        var soShopXong = 0;
        var soShopLoi = 0;
        var dungCa = false;
        string? lyDoDung = null;
        var tongSpCanGan = 0;
        Action<ShopListItem, string, string?> baoXacMinhShop = (dong, spId, tenShop) =>
        {
            var khoaDong = OrdersBridgeSession.KhoaShop(dong);
            if (_boDemGanVideoHienTai is { } bd && string.Equals(bd.KhoaShop, khoaDong, StringComparison.Ordinal))
                bd.CapNhatShopIdDaXacMinh(spId);
            var lyDo = _svc.OnShopVerified(accountId, khoaDong, spId, tenShop, KhopChiTheoTen(dong, spId));
            if (lyDo is not null) Log(email, $"[Tự động Product Man] {dong.ShopName}: KHÔNG ghi sp_shop_id — {lyDo}");
        };

        try
        {
            try
            {
            for (var i = 0; i < shops.Count; i++)
            {
                if (cts.IsCancellationRequested) break;
                var shop = shops[i];
                var khoaShop = OrdersBridgeSession.KhoaShop(shop);
                var iDem = i + 1;
                if (i > 0) await NghiGiuaShopVideoAsync(cts.Token);

                var slotDemBanDau = !SlotTamNgatChoTest(1) ? 1 : (TimSlotKhoeDeDem(n) ?? 1);
                var (chonProxyOk, loiChonProxy) = await ChonProxyChoShopGanVideoAsync(slotDemBanDau, shop, email, cts.Token, soRelayCungShop: Math.Max(1, n));
                if (!chonProxyOk)
                {
                    dungCa = true;
                    lyDoDung = loiChonProxy ?? $"Không có proxy hoạt động cho shop {shop.ShopName}.";
                    DatDungTienTrinh("other", lyDoDung);
                    break;
                }
                Log(email, $"[Tự động Product Man] Đếm shop {iDem}/{shops.Count}: {shop.ShopName}");
                BaoDangDemMotShop(iDem, shops.Count, shop, null, slotDemBanDau);
                _boDemGanVideoHienTai = null;
                var daThuLai429Dem = false;
                var daThuDem = new HashSet<int>();
                var slotDemCuoi = slotDemBanDau;
                KetQuaDemSpGanVideo dem = new(false, Array.Empty<SpCanGanVideo>(), "chưa đếm SP", "other", false);
                var coSlotDemDuoc = true;
            demLai:
                daThuDem.Clear();
                while (true)
                {
                    if (cts.IsCancellationRequested) break;
                    int slotDem;
                    if (!SlotTamNgatChoTest(1) && !daThuDem.Contains(1))
                    {
                        slotDem = 1;
                    }
                    else if (TimSlotKhoeDeDem(n, daThuDem) is int slotPhu)
                    {
                        slotDem = slotPhu;
                    }
                    else
                    {
                        coSlotDemDuoc = false;
                        break;
                    }
                    slotDemCuoi = slotDem;
                    daThuDem.Add(slotDem);
                    if (slotDem > 1)
                    {
                        Log(email, $"[Tự động Product Man] Chuyển sang tiến trình {slotDem} để đếm shop {iDem}/{shops.Count}: {shop.ShopName}");
                        BaoDangDemMotShop(iDem, shops.Count, shop, null, slotDem);
                    }

                    if (slotDem == 1)
                    {
                        if (_slot1DungHoSoXem && _phienTienTrinh1 is null && ThanWorkerTienTrinh is null)
                        {
                            var boQuaMo1 = ThanChayQuanLySpTienTrinh is not null
                                || ThanGanVideoTrenPhien is not null
                                || ThanDemSpMotShopTienTrinh is not null
                                || ThanChuanBiTienTrinh is not null;
                            var mo1 = await DamBaoTienTrinh1MoAsync(accountId, email, viec, boQuaMo1, cts.Token);
                            if (!mo1.Ok)
                            {
                                if (mo1.Captcha || LaDungCaLuotTheoLoai(null, mo1.Loi))
                                {
                                    dungCa = true;
                                    if (mo1.Captcha)
                                    {
                                        _giuCuaSoCaptcha = true;
                                        lyDoDung = "captcha ở tiến trình 1: " + (mo1.Loi ?? "Rơi vào trang verify/captcha.");
                                    }
                                    else
                                    {
                                        lyDoDung = mo1.Loi ?? "Không mở lại được cửa sổ tiến trình 1.";
                                    }
                                    break;
                                }
                                await DongTienTrinh1KhiLoiAsync(email, cts.Token);
                                if (TamNgatSlot1NeuConSlotKhac(email, mo1.Loi ?? "Không mở lại được cửa sổ tiến trình 1."))
                                    continue;
                                dungCa = true;
                                lyDoDung = mo1.Loi ?? "Không mở lại được cửa sổ tiến trình 1.";
                                break;
                            }
                        }
                        dem = await DemSpMotShopTienTrinhAsync(shop, iDem, shops.Count, cts.Token, baoXacMinhShop);
                        if (cts.IsCancellationRequested) break;
                        if (!dem.Ok && await LaKenhTienTrinh1ChetAsync(cts.Token))
                        {
                            var moLai = await ThuMoLaiTienTrinh1Async(accountId, email, cts.Token);
                            if (!moLai.Ok)
                            {
                                if (moLai.Captcha || LaDungCaLuotTheoLoai(null, moLai.Loi))
                                {
                                    dungCa = true;
                                    if (moLai.Captcha)
                                    {
                                        _giuCuaSoCaptcha = true;
                                        lyDoDung = "captcha ở tiến trình 1: " + (moLai.Loi ?? "Rơi vào trang verify/captcha.");
                                    }
                                    else
                                    {
                                        lyDoDung = moLai.Loi ?? "Cửa sổ tiến trình 1 chết giữa lượt.";
                                    }
                                    break;
                                }
                                await DongTienTrinh1KhiLoiAsync(email, cts.Token);
                                if (TamNgatSlot1NeuConSlotKhac(email, moLai.Loi ?? "Cửa sổ tiến trình 1 chết giữa lượt."))
                                    continue;
                                dungCa = true;
                                lyDoDung = moLai.Loi ?? "Cửa sổ tiến trình 1 chết giữa lượt.";
                                break;
                            }
                            dem = await DemSpMotShopTienTrinhAsync(shop, iDem, shops.Count, cts.Token, baoXacMinhShop);
                            if (cts.IsCancellationRequested) break;
                            if (!dem.Ok && await LaKenhTienTrinh1ChetAsync(cts.Token))
                            {
                                await DongTienTrinh1KhiLoiAsync(email, cts.Token);
                                if (TamNgatSlot1NeuConSlotKhac(email, dem.Loi ?? "Cửa sổ tiến trình 1 vẫn chết sau khi vào lại picker."))
                                    continue;
                                dungCa = true;
                                lyDoDung = dem.Loi ?? "Cửa sổ tiến trình 1 vẫn chết sau khi vào lại picker.";
                                break;
                            }
                        }
                        if (dem.Ok && !dem.VePickerOk)
                        {
                            var moLaiPicker = await ThuMoLaiTienTrinh1Async(accountId, email, cts.Token);
                            if (!moLaiPicker.Ok)
                            {
                                if (moLaiPicker.Captcha || LaDungCaLuotTheoLoai(null, moLaiPicker.Loi))
                                {
                                    dungCa = true;
                                    if (moLaiPicker.Captcha)
                                    {
                                        _giuCuaSoCaptcha = true;
                                        lyDoDung = "captcha ở tiến trình 1: " + (moLaiPicker.Loi ?? "Rơi vào trang verify/captcha.");
                                    }
                                    else
                                    {
                                        lyDoDung = moLaiPicker.Loi ?? "Không về được trang chọn shop sau khi đếm.";
                                    }
                                    break;
                                }
                                await DongTienTrinh1KhiLoiAsync(email, cts.Token);
                                TamNgatSlot1NeuConSlotKhac(email, moLaiPicker.Loi ?? "Không về được trang chọn shop sau khi đếm.");
                            }
                        }
                        if (dem.Captcha)
                        {
                            dungCa = true;
                            _giuCuaSoCaptcha = true;
                            lyDoDung = "captcha ở tiến trình 1: " + (dem.Loi ?? "Rơi vào trang verify/captcha.");
                            var motCap = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, dem.Loi ?? "captcha", "captcha");
                            lock (ketShop) { ketShop[khoaShop] = motCap; }
                            if (LaViecCoBangTienDo(viec)) GhiKetQuaTienDo(motCap);
                            break;
                        }
                        if (dem.Ok && dem.VePickerOk)
                        {
                            _tienTrinh1DaThuMoLai = false;
                            _soLoiMoLaiTienTrinh1LienTiep = 0;
                        }
                        break;
                    }

                    var (demWorker, loiHaTangWorker) = await DemSpBangWorkerSlotAsync(
                        accountId, email, slotDem, shop, iDem, shops.Count, cts.Token, baoXacMinhShop);
                    if (cts.IsCancellationRequested) break;
                    dem = demWorker;
                    if (dem.Captcha)
                    {
                        dungCa = true;
                        _giuCuaSoCaptcha = true;
                        lyDoDung = $"captcha ở tiến trình {slotDem}: " + (dem.Loi ?? "Rơi vào trang verify/captcha.");
                        var motCap = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, dem.Loi ?? "captcha", "captcha");
                        lock (ketShop) { ketShop[khoaShop] = motCap; }
                        if (LaViecCoBangTienDo(viec)) GhiKetQuaTienDo(motCap);
                        break;
                    }
                    if (loiHaTangWorker && TimSlotKhoeDeDem(n, daThuDem) is not null)
                        continue;
                    break;
                }
                if (cts.IsCancellationRequested || dungCa) break;
                if (!coSlotDemDuoc)
                {
                    dungCa = true;
                    lyDoDung = dem.Loi ?? $"Không còn tiến trình nào hoạt động để đếm shop {shop.ShopName}.";
                    break;
                }
                if (!dem.Ok || dem.SoLoiDoc > 0)
                {
                    var loaiDem = dem.Loai;
                    if (dem.SoLoiDoc > 0 && string.IsNullOrEmpty(loaiDem))
                        loaiDem = OrdersBridgeSession.PhanLoaiTheoTomTat(null, dem.Loi ?? "");
                    if (LaDungCaLuotTheoLoai(loaiDem, dem.Loi))
                    {
                        dungCa = true;
                        var loaiDungDem = SuyLoaiDung(loaiDem, dem.Loi);
                        DatDungTienTrinh(loaiDungDem, dem.Loi);
                        lyDoDung = loaiDungDem == "captcha"
                            ? $"captcha ở tiến trình {slotDemCuoi}: " + (dem.Loi ?? "Rơi vào trang verify/captcha.")
                            : $"{loaiDungDem} ở tiến trình {slotDemCuoi}: " + (dem.Loi ?? $"Không đếm được SP cần gắn video của shop {shop.ShopName}.");
                        var motDungDem = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, dem.Loi ?? lyDoDung, loaiDungDem);
                        lock (ketShop) { ketShop[khoaShop] = motDungDem; }
                        if (LaViecCoBangTienDo(viec)) GhiKetQuaTienDo(motDungDem);
                        break;
                    }
                    var so429TruocDem = _so429LienTiepVideo;
                    var hanhDongDem = OrdersBridgeSession.QuyetDinhSauLoaiLoi(loaiDem, so429TruocDem, _soLanCho429Video, daThuLai429Dem);
                    if (hanhDongDem == OrdersBridgeSession.HanhDongSauLoi.DungCaLuot)
                    {
                        dungCa = true;
                        lyDoDung = loaiDem == "rate-limit"
                            ? OrdersBridgeSession.LyDoDungRateLimitLienTiep(_ten429LienTiepVideo.Append(shop.ShopName ?? khoaShop).ToList(), _soLanCho429Video)
                            : (dem.Loi ?? $"Không đếm được SP cần gắn video của shop {shop.ShopName}.");
                        var mot429Dem = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, dem.Loi ?? lyDoDung, loaiDem);
                        lock (ketShop) { ketShop[khoaShop] = mot429Dem; }
                        if (LaViecCoBangTienDo(viec)) GhiKetQuaTienDo(mot429Dem);
                        break;
                    }
                    if (hanhDongDem == OrdersBridgeSession.HanhDongSauLoi.ChoRoiThuLai)
                    {
                        _soLanCho429Video++;
                        await ChoNguoiVideoAsync(OrdersBridgeSession.ChoSauRateLimit, cts.Token);
                        daThuLai429Dem = true;
                        goto demLai;
                    }
                    var motDemLoi = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false,
                        dem.Loi ?? (dem.SoLoiDoc > 0 ? $"không đọc được thông tin {dem.SoLoiDoc} SP" : $"Không đếm được SP cần gắn video của shop {shop.ShopName}."), loaiDem);
                    lock (ketShop) { ketShop[khoaShop] = motDemLoi; }
                    GhiVongVaBangShopVideo(accountId, email, viec, motDemLoi, coVong, daDanhDauLuot);
                    soShopLoi++;
                    CapNhatBoDem429Video(loaiDem, shop.ShopName ?? khoaShop);
                    continue;
                }

                string? verifiedFallback = null;
                _svc.Results.DocSpShopIdTheoTaiKhoan(accountId).TryGetValue(khoaShop, out verifiedFallback);
                _boDemGanVideoHienTai = BoDemGanVideoShop.TuKetQuaDem(shop, khoaShop, dem, verifiedFallback);
                var dsSp = dem.Items
                    .Select(it => new SpCanGan(khoaShop, shop.ShopName ?? "", it.Kind, it.ProductId))
                    .ToList();
                BaoXongDemMotShop(shop, dsSp.Count, slotDemCuoi);
                if (dsSp.Count <= 0)
                {
                    Log(email, dem.TongSpDangBan is int tongLive0
                        ? $"[Tự động Product Man] {shop.ShopName}: bộ đệm {tongLive0} SP đang bán — không còn SP cần gắn" + (dem.SoBoQua is int bq0 ? $" (bỏ qua {bq0})" : "")
                        : $"[Tự động Product Man] {shop.ShopName}: không còn SP cần gắn");
                }
                else
                {
                    Log(email, dem.TongSpDangBan is int tongLive
                        ? $"[Tự động Product Man] {shop.ShopName}: bộ đệm {tongLive} SP đang bán, cần gắn {dsSp.Count} SP" + (dem.SoBoQua is int bq ? $" (bỏ qua {bq})" : "")
                        : $"[Tự động Product Man] {shop.ShopName}: cần gắn {dsSp.Count} SP");
                }

                lock (_khoaTienDoLuot)
                {
                    _spTongLuot[khoaShop] = dsSp.Count;
                    _tongSpLuot += dsSp.Count;
                }
                spTongShop[khoaShop] = dsSp.Count;
                tongSpCanGan += dsSp.Count;

                if (dsSp.Count == 0)
                {
                    var mot0 = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", true, "không còn SP cần gắn");
                    lock (ketShop) { ketShop[khoaShop] = mot0; }
                    GhiVongVaBangShopVideo(accountId, email, viec, mot0, coVong, daDanhDauLuot);
                    soShopXong++;
                    CapNhatBoDem429Video(null, shop.ShopName ?? khoaShop);
                    _tienTrinh1DaThuMoLai = false;
                    continue;
                }

                // Tiến trình 1 vừa gọi ~20+ request đọc SP + need_optimized lúc đếm: nghỉ ngắn trước khi mở lại shop để bắt đầu gắn, tránh dồn request liên tiếp.
                var duongTrinhDuyetThat = ThanWorkerTienTrinh is null
                    && ThanGanVideoTrenPhien is null
                    && ThanDemSpMotShopTienTrinh is null
                    && ThanChuanBiTienTrinh is null
                    && ThanChayQuanLySpTienTrinh is null;
                if (duongTrinhDuyetThat || ChoGianCachVaoShopVideoChoTest is not null)
                    await ChoGianCachVaoShopAsync(NghiSauDemTruocGanVideo, cts.Token);

                var slotsHoatDong = Enumerable.Range(1, n).Where(s => !SlotTamNgatChoTest(s)).ToList();
                var soSlotSong = Math.Max(1, slotsHoatDong.Count);
                var hangViec = ChiaViecTienTrinh.TaoHangViecSpChoShop(khoaShop, dsSp, soSlotSong, k);
                Log(email, $"[Tự động Product Man] {shop.ShopName}: chia {dsSp.Count} SP thành {hangViec.Count} phần ({string.Join("+", hangViec.Select(x => x.SpConLai.Count))} SP) cho {soSlotSong} tiến trình.");
                for (var idx = hangViec.Count; idx < slotsHoatDong.Count; idx++)
                {
                    CapNhatSlotTienDo(slotsHoatDong[idx], "Chờ shop kế", "—", $"Shop chỉ có {dsSp.Count} SP — chờ shop kế…");
                }

                lock (_khoaTienDoLuot)
                {
                    _tenShopDangGan = shop.ShopName;
                    _khoaShopDangGan = khoaShop;
                    _spShopDangGan = dsSp.Count;
                }
                BaoTienDoLuot();

                lock (_khoaLoaiLoiShopVideo)
                {
                    _loaiLoiShopVideo.Remove(khoaShop);
                    _tomTatLoiShopVideo.Remove(khoaShop);
                }
                var hang = new HangDoiTienTrinh(hangViec);
                _khoaVaoShopVideo = new SemaphoreSlim(1, 1);
                KhoiTaoXepHangVaoShop(slotsHoatDong, hangViec.Count);
                _tienTrinh1DaBatDauGan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var choBaoThuCong = ThanChayQuanLySpTienTrinh is not null || ChoBaoGanThuCong;
                if (n <= 1 || !choBaoThuCong)
                    _tienTrinh1DaBatDauGan.TrySetResult();

                async Task<KetQuaLamViec> Lam(int slot, ViecHangDoi v, CancellationToken ct)
                {
                    lock (_khoaWorker) _loaiLoiLanTheoSlot.Remove(slot);
                    if (slot > 1)
                        Interlocked.CompareExchange(ref _soLanKhoiDongTienTrinhSau, 1, 0);
                    Log(email, $"[Tự động Product Man] giao việc {v.Id} cho tiến trình {slot}");
                    var khoaGiao = KhoaShopCuaViec(v, chiaShop: false).ToList();
                    BaoBatDauViecTienTrinh(slot, v, shops);
                    if (slot == 1 && ThanWorkerTienTrinh is not null && !ChoBaoGanThuCong)
                        BaoTienTrinh1DaBatDauGan();
                    KetCucViecTienTrinh kc;
                    try
                    {
                        if (ThanWorkerTienTrinh is { } thanGia)
                        {
                            kc = await thanGia(slot, v, viec, ct);
                            BaoKetThucViecGia(slot, v, kc, chiaShop: false, shops, spXongShop);
                            BaoRoiSlotTienTrinh(slot, khoaGiao, kc, chiaShop: false, v);
                            return TraKetQuaLam(hang, slot, kc, v);
                        }

                        kc = await ChayViecWorkerThatAsync(accountId, email, viec, slot, v, shops, ketShop, spXongShop, spTongShop,
                            () => { },
                            mot =>
                            {
                                Log(email, $"[Tự động Product Man] {mot.ShopName}: " + (mot.Ok ? "xong — " : "LỖI — ") + mot.TomTat);
                                lock (ketShop) { ketShop[mot.ShopLogin] = mot; }
                            },
                            baoXacMinhShop,
                            ct);
                        BaoRoiSlotTienTrinh(slot, khoaGiao, kc, chiaShop: false, v);
                        return TraKetQuaLam(hang, slot, kc, v);
                    }
                    catch
                    {
                        BaoRoiSlotTienTrinh(slot, khoaGiao, KetCucViecTienTrinh.LoiGiaoLai, chiaShop: false, v);
                        throw;
                    }
                    finally
                    {
                        MoTinHieuXepHangVaoShop(slot);
                    }
                }

                _hangDoiHienTai = hang;
                int xongViec, loiViec;
                bool dungShop;
                string? lyDoShop;
                try
                {
                (xongViec, loiViec, dungShop, lyDoShop) = await HangDoiTienTrinh.ChayAsync(
                    hang, n, Lam,
                    m => Log(email, m.StartsWith("[Tự động]", StringComparison.Ordinal) ? "[Tự động Product Man]" + m["[Tự động]".Length..] : m),
                    cts.Token,
                    n > 1 ? _tienTrinh1DaBatDauGan.Task : null,
                    SlotTamNgatHienTai());
                }
                finally
                {
                    if (ReferenceEquals(_hangDoiHienTai, hang)) _hangDoiHienTai = null;
                    DonXepHangVaoShop();
                }

                if (cts.IsCancellationRequested) break;
                if (dungShop)
                {
                    dungCa = true;
                    lyDoDung = lyDoShop ?? $"{ten} dừng cả lượt.";
                    if (_loaiDungTienTrinh == "captcha" || _giuCuaSoCaptcha)
                        _giuCuaSoCaptcha = true;
                    break;
                }

                spXongShop.TryGetValue(khoaShop, out var xongSp);
                if (xongSp < dsSp.Count)
                {
                    string? loaiGanThu;
                    lock (_khoaLoaiLoiShopVideo) _loaiLoiShopVideo.TryGetValue(khoaShop, out loaiGanThu);
                    if (loaiGanThu == "rate-limit"
                        && OrdersBridgeSession.QuyetDinhSauLoaiLoi(loaiGanThu, _so429LienTiepVideo, _soLanCho429Video, false)
                            == OrdersBridgeSession.HanhDongSauLoi.ChoRoiThuLai)
                    {
                        _soLanCho429Video++;
                        await ChoNguoiVideoAsync(OrdersBridgeSession.ChoSauRateLimit, cts.Token);
                        lock (_khoaLoaiLoiShopVideo) { _loaiLoiShopVideo.Remove(khoaShop); _tomTatLoiShopVideo.Remove(khoaShop); }
                        var conLai = hangViec.SelectMany(x => x.SpConLai).ToList();
                        if (conLai.Count > 0)
                        {
                            var slotsHoatDongLai = Enumerable.Range(1, n).Where(s => !SlotTamNgatChoTest(s)).ToList();
                            var soSlotSongLai = Math.Max(1, slotsHoatDongLai.Count);
                            hangViec = ChiaViecTienTrinh.TaoHangViecSpChoShop(khoaShop, conLai, soSlotSongLai, k, "-lai");
                            Log(email, $"[Tự động Product Man] {shop.ShopName}: chia lại {conLai.Count} SP thành {hangViec.Count} phần ({string.Join("+", hangViec.Select(x => x.SpConLai.Count))} SP) cho {soSlotSongLai} tiến trình.");
                            for (var idx = hangViec.Count; idx < slotsHoatDongLai.Count; idx++)
                            {
                                CapNhatSlotTienDo(slotsHoatDongLai[idx], "Chờ shop kế", "—", $"Shop chỉ còn {conLai.Count} SP — chờ shop kế…");
                            }
                            hang = new HangDoiTienTrinh(hangViec);
                            _khoaVaoShopVideo = new SemaphoreSlim(1, 1);
                            KhoiTaoXepHangVaoShop(slotsHoatDongLai, hangViec.Count);
                            _tienTrinh1DaBatDauGan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            _tienTrinh1DaBatDauGan.TrySetResult();
                            _hangDoiHienTai = hang;
                            try
                            {
                            (xongViec, loiViec, dungShop, lyDoShop) = await HangDoiTienTrinh.ChayAsync(
                                hang, n, Lam,
                                m => Log(email, m.StartsWith("[Tự động]", StringComparison.Ordinal) ? "[Tự động Product Man]" + m["[Tự động]".Length..] : m),
                                cts.Token, null, SlotTamNgatHienTai());
                            }
                            finally
                            {
                                if (ReferenceEquals(_hangDoiHienTai, hang)) _hangDoiHienTai = null;
                                DonXepHangVaoShop();
                            }
                            if (cts.IsCancellationRequested) break;
                            if (dungShop)
                            {
                                dungCa = true;
                                lyDoDung = lyDoShop ?? $"{ten} dừng cả lượt.";
                                if (_loaiDungTienTrinh == "captcha" || _giuCuaSoCaptcha)
                                    _giuCuaSoCaptcha = true;
                                break;
                            }
                            spXongShop.TryGetValue(khoaShop, out xongSp);
                        }
                    }
                }
                KetQuaQuanLySpMotShop mot;
                if (xongSp >= dsSp.Count)
                {
                    mot = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", true, $"gắn xong {xongSp}/{dsSp.Count} SP");
                    soShopXong++;
                    CapNhatBoDem429Video(null, shop.ShopName ?? khoaShop);
                    lock (_khoaLoaiLoiShopVideo) { _loaiLoiShopVideo.Remove(khoaShop); _tomTatLoiShopVideo.Remove(khoaShop); }
                    _tienTrinh1DaThuMoLai = false;
                }
                else
                {
                    string? loaiGan;
                    string? tomLoiGan;
                    lock (_khoaLoaiLoiShopVideo)
                    {
                        _loaiLoiShopVideo.TryGetValue(khoaShop, out loaiGan);
                        _tomTatLoiShopVideo.TryGetValue(khoaShop, out tomLoiGan);
                    }
                    var tomGanLoi = string.IsNullOrWhiteSpace(tomLoiGan)
                        ? $"gắn {xongSp}/{dsSp.Count} SP"
                        : $"gắn {xongSp}/{dsSp.Count} SP — {tomLoiGan}";
                    var so429TruocGan = _so429LienTiepVideo;
                    var hanhDongGan = OrdersBridgeSession.QuyetDinhSauLoaiLoi(loaiGan, so429TruocGan, _soLanCho429Video, false);
                    if (hanhDongGan == OrdersBridgeSession.HanhDongSauLoi.DungCaLuot)
                    {
                        dungCa = true;
                        lyDoDung = loaiGan == "rate-limit"
                            ? OrdersBridgeSession.LyDoDungRateLimitLienTiep(_ten429LienTiepVideo.Append(shop.ShopName ?? khoaShop).ToList(), _soLanCho429Video)
                            : $"Gắn video shop {shop.ShopName} lỗi ({loaiGan}).";
                        mot = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, tomGanLoi, loaiGan);
                        lock (ketShop) { ketShop[khoaShop] = mot; }
                        if (LaViecCoBangTienDo(viec)) GhiKetQuaTienDo(mot);
                        break;
                    }
                    mot = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, tomGanLoi, loaiGan);
                    soShopLoi++;
                    CapNhatBoDem429Video(loaiGan, shop.ShopName ?? khoaShop);
                    if (LaViecCoBangTienDo(viec))
                        GhiKetQuaTienDo(mot);
                }
                lock (ketShop) { ketShop[khoaShop] = mot; }
                if (mot.Ok)
                    GhiVongVaBangShopVideo(accountId, email, viec, mot, coVong, daDanhDauLuot);
                else if (coVong)
                {
                    try
                    {
                        if (VongTuDong.GhiKetQuaShop(KhoVong, accountId, viec, mot, GioVongTuDong()))
                            lock (daDanhDauLuot) { daDanhDauLuot.Add(khoaShop); }
                    }
                    catch { /* phụ */ }
                }

                _ = xongViec;
                _ = loiViec;
            }
            }
            catch (OperationCanceledException)
            {
                /* Dừng giữa lượt: vẫn chạy KetThucLuotVong bên dưới */
            }
        }
        finally
        {
            await DongKhungTienTrinh1Async();
        }

        string? cauCuoi;
        if (cts.IsCancellationRequested)
            cauCuoi = $"Đã dừng {ten}.";
        else if (dungCa)
            cauCuoi = lyDoDung ?? $"{ten} dừng cả lượt.";
        else if (tongSpCanGan == 0 && soShopLoi == 0)
            cauCuoi = "không có SP nào cần gắn video";
        else
            cauCuoi = $"{ten} xong {soShopXong}/{shops.Count} shop" + (soShopLoi > 0 ? $", lỗi {soShopLoi}" : "") + $" ({n} tiến trình).";

        if (shopHienCo is not null && coVong)
        {
            var kqGia = new KetQuaQuanLySp(ketShop.Values.ToList(), shops.Count, dungCa && (lyDoDung?.Contains("captcha") ?? false), dungCa ? cauCuoi : null, null);
            var ketThucVong = !_daLocTheoTickLuot && VongTuDong.QuyetDinhSauLuot(cts.IsCancellationRequested, kqGia);
            var khongTinhDungSom = cts.IsCancellationRequested || (_daLocTheoTickLuot && VongTuDong.QuyetDinhSauLuot(cts.IsCancellationRequested, kqGia));
            KetThucLuotVong(accountId, email, viec, shopHienCo, ketThucVong, kqGia.ShopGayDung, DaDanhDauThem(daDanhDauLuot, kqGia.ShopGayDung), kqGia, khongTinhDungSom, danhSachDayDu);
        }
        if (soBoQuaLuot > 0) cauCuoi += $" (chạy tiếp vòng dở: bỏ qua {soBoQuaLuot} shop đã chạy từ lượt trước)";
        Log(email, "[Tự động Product Man] " + cauCuoi);
        return cauCuoi;
    }

    private async Task<(int N, string? Loi, bool Captcha, IReadOnlyList<ShopListItem>? ShopsDocLai, bool DanhSachDayDuDocLai)> ChepHoSoVaMoTienTrinh1Async(long accountId, string email, int n, CancellationTokenSource cts)
    {
        IReadOnlyList<ShopListItem>? dsDocLai = null;
        var dayDuDocLai = false;
        if (ThanWorkerTienTrinh is null)
        {
            _slot1DungHoSoXem = true;
            var hoSoChoChep = _duongHoSoXem;
            Process? cuaChoChep = null;
            try { cuaChoChep = _xemCuaSo ?? _xemPhien?.Process; } catch { cuaChoChep = _xemCuaSo; }
            DongCuaSoHoSoXem();
            await ChoLuotXemThoatAsync(CancellationToken.None);
            var braveDaThoat = await ChoBraveThoatAsync(cts.Token, hoSoChoChep, cuaChoChep);
            if (!braveDaThoat)
            {
                Log(email, "[Tự động Product Man] Brave hồ sơ xem chưa thoát hẳn — không chép hồ sơ lúc này.");
                if (n > 1)
                {
                    Log(email, "[Tự động Product Man] Giảm còn 1 tiến trình vì chưa chép được hồ sơ. Tiến trình 1 vẫn gắn.");
                    n = 1;
                    _soTienTrinhLuot = 1;
                    if (_soTabMoiShopLuot is int kTab1)
                        DatLaiSoProfileDaTabTrenBang(1, kTab1);
                    else
                        GioiHanSoSlotTienDo(1);
                }
            }
            else
            {
                var soChep = ChepHoSoChoWorker(accountId, n, slotTu: 2, email);
                var nSau = 1 + soChep;
                if (nSau < n)
                {
                    Log(email, $"[Tự động Product Man] Chép hồ sơ lỗi — giảm còn {nSau} tiến trình. Tiến trình 1 vẫn gắn.");
                    n = nSau;
                    _soTienTrinhLuot = nSau;
                    if (_soTabMoiShopLuot is int kTabSau)
                        DatLaiSoProfileDaTabTrenBang(nSau, kTabSau);
                    else
                        GioiHanSoSlotTienDo(nSau);
                }
            }

            var phienSan = new TaskCompletionSource<OrdersBridgeSession>(TaskCreationOptions.RunContinuationsAsynchronously);
            var giu = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _giuPhienTienTrinh1 = giu;
            _khoaTienTrinh1 = OrdersBridgeSession.SinhKhoaDieuKhien();
            var khoa = _khoaTienTrinh1;
            _moTienTrinh1 = MoTrenHoSoXemAsync(
                tenViec: "Tự động Product Man — Gắn video",
                cauBatDau: "[Tự động Product Man] Mở lại đúng một cửa sổ làn Xem làm tiến trình 1 rồi đếm và gắn từng shop.",
                trangThaiBatDau: "Tự động Product Man: tiến trình 1 đang đếm và gắn video…",
                than: async (phien, login, ctKhung) =>
                {
                    using var lienKet = CancellationTokenSource.CreateLinkedTokenSource(ctKhung, cts.Token);
                    _phienTienTrinh1 = phien;
                    try
                    {
                        if (ThanChayQuanLySpTienTrinh is null && ThanGanVideoTrenPhien is null && ThanDemSpMotShopTienTrinh is null && ThanChuanBiTienTrinh is null && !CoHookDaTabChoTest)
                        {
                            var (ds1, err, cap) = await phien.ChuanBiVaDocShopQuanLySpAsync(login, khoa, false, lienKet.Token);
                            if (cap)
                            {
                                phienSan.TrySetException(new InvalidOperationException(err ?? "Rơi vào trang verify/captcha."));
                                return KetLuan.Chung("[Tự động Product Man] " + (err ?? "captcha"));
                            }
                            if (err is not null)
                            {
                                phienSan.TrySetException(new InvalidOperationException(err));
                                return KetLuan.Chung("[Tự động Product Man] " + err);
                            }
                            dsDocLai = ds1;
                            dayDuDocLai = phien.DanhSachShopDayDu;
                        }
                        else if (DocLaiShopTienTrinh1ChoTest is { } docLaiGia)
                        {
                            (dsDocLai, dayDuDocLai) = await docLaiGia();
                        }
                        phienSan.TrySetResult(phien);
                        try { await giu.Task.WaitAsync(lienKet.Token); }
                        catch (OperationCanceledException) { /* Dừng */ }
                        return KetLuan.Chung("[Tự động Product Man] Tiến trình 1 kết thúc.");
                    }
                    catch (Exception ex)
                    {
                        phienSan.TrySetException(ex);
                        throw;
                    }
                },
                accountIdChiDinh: accountId);
            _ = _moTienTrinh1.ContinueWith(t =>
            {
                if (!phienSan.Task.IsCompleted)
                    phienSan.TrySetException(t.Exception?.GetBaseException() ?? new InvalidOperationException("Không mở được cửa sổ tiến trình 1."));
            }, TaskScheduler.Default);
            try
            {
                await phienSan.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                await DonMoTienTrinh1LoiAsync();
                throw;
            }
            catch (Exception ex)
            {
                await DonMoTienTrinh1LoiAsync();
                var cau = ex.GetBaseException().Message;
                var cap = cau.Contains("captcha", StringComparison.OrdinalIgnoreCase)
                    || cau.Contains("verify", StringComparison.OrdinalIgnoreCase);
                return (n, cap ? (cau.Contains("captcha", StringComparison.OrdinalIgnoreCase) ? cau : "Rơi vào trang verify/captcha.") : cau, cap, null, false);
            }
        }
        else
        {
            if (_khoaTienTrinh1 is null)
                _khoaTienTrinh1 = OrdersBridgeSession.SinhKhoaDieuKhien();
            if (DocLaiShopTienTrinh1ChoTest is { } docLaiGia)
                (dsDocLai, dayDuDocLai) = await docLaiGia();
        }
        return (n, null, false, dsDocLai, dayDuDocLai);
    }

    private async Task DonMoTienTrinh1LoiAsync()
    {
        _giuPhienTienTrinh1?.TrySetResult();
        if (_moTienTrinh1 is not null)
        {
            try { await _moTienTrinh1; } catch { /* khung xem */ }
        }
        _moTienTrinh1 = null;
        _giuPhienTienTrinh1 = null;
        _phienTienTrinh1 = null;
    }

    private Task? _moTienTrinh1;
    private TaskCompletionSource? _giuPhienTienTrinh1;

    private async Task DongKhungTienTrinh1Async()
    {
        _giuPhienTienTrinh1?.TrySetResult();
        if (_moTienTrinh1 is not null)
        {
            try { await _moTienTrinh1; } catch { /* khung xem đóng ở finally lượt */ }
        }
        _moTienTrinh1 = null;
        _giuPhienTienTrinh1 = null;
        _phienTienTrinh1 = null;
    }

    private async Task<KetQuaDemSpGanVideo> DemSpMotShopTienTrinhAsync(
        ShopListItem shop,
        int i,
        int nShop,
        CancellationToken ct,
        Action<ShopListItem, string, string?>? khiXacMinhShop = null)
    {
        if (ThanDemSpMotShopTienTrinh is { } gia)
        {
            var demGia = await gia(shop, i, nShop, ct);
            return demGia;
        }

        if (ThanChuanBiTienTrinh is not null)
        {
            var khoaShop = OrdersBridgeSession.KhoaShop(shop);
            var items = _spChuanBiGia
                .Where(s => string.Equals(s.KhoaShop, khoaShop, StringComparison.Ordinal))
                .Select(s => new SpCanGanVideo(s.Kind, s.ProductId))
                .ToList();
            BaoDangDemMotShop(i, nShop, shop, null);
            return new KetQuaDemSpGanVideo(true, items, null, null, false);
        }

        if (_phienTienTrinh1 is null)
            return new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "Chưa mở cửa sổ tiến trình 1 để đếm SP.", "other", false);

        if (string.IsNullOrEmpty(_khoaTienTrinh1))
            return new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "Thiếu khoá điều khiển tiến trình 1.", "other", false);

        return await _phienTienTrinh1.DemSpGanVideoMotShopAsync(shop, _khoaTienTrinh1, ct,
            text => BaoDangDemMotShop(i, nShop, shop, text),
            khiXacMinhShop);
    }

    private async Task<(KetQuaDemSpGanVideo Dem, bool LoiHaTangWorker)> DemSpBangWorkerSlotAsync(
        long accountId,
        string email,
        int slot,
        ShopListItem shop,
        int iDem,
        int nShop,
        CancellationToken ct,
        Action<ShopListItem, string, string?>? khiXacMinhShop)
    {
        CapNhatSlotTienDo(slot, "Đang đếm SP", shop.ShopName ?? "—", $"Đếm shop {iDem}/{nShop}…");
        if (ThanDemSpMotShopTienTrinh is { } gia)
        {
            var demGia = await gia(shop, iDem, nShop, ct);
            return (demGia, false);
        }

        if (ThanChuanBiTienTrinh is not null)
        {
            var khoaShop = OrdersBridgeSession.KhoaShop(shop);
            var items = _spChuanBiGia
                .Where(s => string.Equals(s.KhoaShop, khoaShop, StringComparison.Ordinal))
                .Select(s => new SpCanGanVideo(s.Kind, s.ProductId))
                .ToList();
            BaoDangDemMotShop(iDem, nShop, shop, null, slot);
            return (new KetQuaDemSpGanVideo(true, items, null, null, false), false);
        }

        OrdersBridgeSession? phienCu = null;
        lock (_khoaWorker) _workerPhien.TryGetValue(slot, out phienCu);
        OrdersBridgeSession phien;
        try
        {
            phien = PhienWorker(accountId, slot, email);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            await DongMotWorkerTrietDeAsync(slot, ct);
            GhiNhanLoiChuanBi(slot, email);
            return (new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), $"Không mở được tiến trình {slot} để đếm SP: {ex.Message}", "other", false), true);
        }
        var workerVuaMoLai = phienCu is not null && !ReferenceEquals(phienCu, phien);
        var khoa = LayKhoaDieuKhienSlot(slot, batBuocMoi: workerVuaMoLai);
        var boQuaChuanBiThat = ThanGanVideoTrenPhien is not null || ThanChuanBiTienTrinh is not null;
        bool daPicker;
        lock (_khoaWorker) daPicker = _workerDaVaoPicker.Contains(slot);

        if (!boQuaChuanBiThat && (!daPicker || workerVuaMoLai || !phien.KenhConSong))
        {
            var acc = _svc.GetAccount(accountId)!;
            var login = VaoThangBanHang.DungLoginChoVong(acc, _svc.Results);
            await _khoaKhoiDongWorker.WaitAsync(ct);
            try
            {
                CapNhatSlotTienDo(slot, "Đang vào picker", "—", "Khởi động để đếm SP…");
                var (_, err, cap) = await phien.ChuanBiVaDocShopQuanLySpAsync(login, khoa, false, ct);
                if (cap)
                    return (new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), err ?? "Rơi vào trang verify/captcha.", "captcha", true), false);
                if (err is not null)
                {
                    if (LaDungCaLuotTheoLoai(null, err))
                        return (new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), err, SuyLoaiDung(null, err), false), false);
                    await DongMotWorkerTrietDeAsync(slot, ct);
                    GhiNhanLoiChuanBi(slot, email);
                    return (new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), err, "other", false), true);
                }
                DatLaiLoiChuanBi(slot);
                lock (_khoaWorker) _workerDaVaoPicker.Add(slot);
            }
            finally
            {
                _khoaKhoiDongWorker.Release();
            }
        }
        else if (boQuaChuanBiThat)
        {
            lock (_khoaWorker) _workerDaVaoPicker.Add(slot);
        }

        var kq = await phien.DemSpGanVideoMotShopAsync(shop, khoa, ct,
            text => BaoDangDemMotShop(iDem, nShop, shop, text, slot),
            khiXacMinhShop);
        var loiHaTang = false;
        if (!kq.Ok && !kq.Captcha && !LaDungCaLuotTheoLoai(kq.Loai, kq.Loi) && !boQuaChuanBiThat && !phien.KenhConSong)
        {
            loiHaTang = true;
            await DongMotWorkerTrietDeAsync(slot, ct);
            GhiNhanLoiChuanBi(slot, email);
        }
        else if (kq.Ok && !kq.VePickerOk)
        {
            await DongMotWorkerTrietDeAsync(slot, ct);
        }
        return (kq, loiHaTang);
    }

    private static bool LaDungCaLuotTheoLoai(string? loai, string? loi)
    {
        if (loai is "captcha" or "login" or "no-app" or "hub" or "no-ext") return true;
        var s = (loi ?? "") + " " + (loai ?? "");
        return s.Contains("captcha", StringComparison.OrdinalIgnoreCase)
            || s.Contains("đăng nhập", StringComparison.OrdinalIgnoreCase)
            || s.Contains("no-app", StringComparison.OrdinalIgnoreCase)
            || s.Contains("no-ext", StringComparison.OrdinalIgnoreCase);
    }

    private static string SuyLoaiDung(string? loai, string? loi)
    {
        if (loai is "captcha" or "login" or "no-app" or "hub" or "no-ext") return loai;
        var s = (loi ?? "") + " " + (loai ?? "");
        if (s.Contains("captcha", StringComparison.OrdinalIgnoreCase)) return "captcha";
        if (s.Contains("đăng nhập", StringComparison.OrdinalIgnoreCase)) return "login";
        if (s.Contains("no-app", StringComparison.OrdinalIgnoreCase)) return "no-app";
        if (s.Contains("no-ext", StringComparison.OrdinalIgnoreCase)) return "no-ext";
        if (s.Contains("hub", StringComparison.OrdinalIgnoreCase)) return "hub";
        return loai ?? "other";
    }

    private void DatDungTienTrinh(string? loai, string? tomTat)
    {
        _loaiDungTienTrinh = loai;
        _tomTatDungTienTrinh = tomTat;
        if (loai == "captcha") _giuCuaSoCaptcha = true;
    }

    private int[] SlotTamNgatHienTai()
    {
        lock (_khoaWorker) return _slotTamNgat.ToArray();
    }

    private void DatLaiLoiChuanBi(int slot)
    {
        lock (_khoaWorker) _soLoiChuanBiLienTiep[slot] = 0;
    }

    private bool ConSlotKhacHoatDong(int slotTru)
    {
        var tong = Math.Max(1, _soTienTrinhLuot);
        lock (_khoaWorker)
        {
            for (var s = 1; s <= tong; s++)
            {
                if (s != slotTru && !_slotTamNgat.Contains(s)) return true;
            }
            return false;
        }
    }

    private bool ConSlotHoatDong()
    {
        var tong = Math.Max(1, _soTienTrinhLuot);
        lock (_khoaWorker)
        {
            for (var s = 1; s <= tong; s++)
            {
                if (!_slotTamNgat.Contains(s)) return true;
            }
            return false;
        }
    }

    private int? TimSlotKhoeDeDem(int n, HashSet<int>? loaiTru = null)
    {
        lock (_khoaWorker)
        {
            for (var s = 2; s <= n; s++)
            {
                if (!_slotTamNgat.Contains(s) && (loaiTru is null || !loaiTru.Contains(s))) return s;
            }
        }
        return null;
    }

    private bool TamNgatSlot1NeuConSlotKhac(string email, string lyDo)
    {
        if (!ConSlotKhacHoatDong(1)) return false;
        lock (_khoaWorker) _slotTamNgat.Add(1);
        _hangDoiHienTai?.TamNgatSlot(1);
        CapNhatSlotTienDo(1, "Tạm ngắt", "—", lyDo);
        Log(email, $"[Tự động Product Man] tiến trình 1 tạm ngắt ({lyDo}) — nhường việc cho các tiến trình còn lại.");
        return true;
    }

    private async Task<T> ChayCoKhoaKhoiDongAsync<T>(bool canKhoa, CancellationToken ct, Func<Task<T>> action)
    {
        if (!canKhoa || _dangGiuKhoaKhoiDongWorker.Value)
            return await action();
        await _khoaKhoiDongWorker.WaitAsync(ct);
        _dangGiuKhoaKhoiDongWorker.Value = true;
        try
        {
            return await action();
        }
        finally
        {
            _dangGiuKhoaKhoiDongWorker.Value = false;
            _khoaKhoiDongWorker.Release();
        }
    }

    /// <summary>Hai lỗi vào picker / mở liên tiếp: tạm ngắt tiến trình đó cả lượt khi còn tiến trình khác hoạt động.</summary>
    private void GhiNhanLoiChuanBi(int slot, string email)
    {
        int lan;
        var ngat = false;
        lock (_khoaWorker)
        {
            lan = _soLoiChuanBiLienTiep.TryGetValue(slot, out var n) ? n + 1 : 1;
            _soLoiChuanBiLienTiep[slot] = lan;
            var tong = Math.Max(1, _soTienTrinhLuot);
            var conKhac = false;
            for (var s = 1; s <= tong; s++)
            {
                if (s != slot && !_slotTamNgat.Contains(s)) { conKhac = true; break; }
            }
            if (lan >= 2 && (slot > 1 || conKhac))
            {
                _slotTamNgat.Add(slot);
                ngat = true;
            }
        }
        if (ngat)
        {
            _hangDoiHienTai?.TamNgatSlot(slot);
            CapNhatSlotTienDo(slot, "Tạm ngắt", "—", "Lỗi mở trình duyệt liên tiếp — dồn việc sang tiến trình còn lại");
            Log(email, $"[Tự động Product Man] tiến trình {slot} lỗi chuẩn bị {lan} lần liên tiếp — tạm ngắt cả lượt, việc dồn sang tiến trình còn lại.");
        }
    }

    private KetQuaLamViec BocKetQuaLam(int slot, KetCucViecTienTrinh kc, ViecHangDoi v)
    {
        if (kc == KetCucViecTienTrinh.DungCaLuot)
        {
            var loai = _loaiDungTienTrinh;
            var ly = loai == "captcha" || _giuCuaSoCaptcha
                ? $"captcha ở tiến trình {slot}"
                : string.IsNullOrWhiteSpace(_tomTatDungTienTrinh)
                    ? $"{loai ?? "lỗi"} ở tiến trình {slot}"
                    : $"{loai ?? "lỗi"} ở tiến trình {slot}: {_tomTatDungTienTrinh}";
            return new KetQuaLamViec(kc, ly, loai);
        }
        string? loaiLan = null;
        lock (_khoaWorker) _loaiLoiLanTheoSlot.TryGetValue(slot, out loaiLan);
        return new KetQuaLamViec(kc, null, loaiLan, v.CoTienTrienLanNay);
    }

    /// <summary>429 / 403: ngừng rút lô ngay khi Lam trả, trước khi worker khác kịp lấy lô kế.</summary>
    private KetQuaLamViec TraKetQuaLam(HangDoiTienTrinh hang, int slot, KetCucViecTienTrinh kc, ViecHangDoi v)
    {
        var kq = BocKetQuaLam(slot, kc, v);
        if (kq.Loai is "rate-limit" or "forbidden")
            hang.NgungRutLoMoi();
        return kq;
    }

    private async Task<bool> LaKenhTienTrinh1ChetAsync(CancellationToken ct)
    {
        if (ThanDemSpMotShopTienTrinh is not null || ThanChuanBiTienTrinh is not null) return false;
        if (_phienTienTrinh1 is null) return true;
        try
        {
            if (_phienTienTrinh1.KenhConSong) return false;
            return !await _phienTienTrinh1.ChoKenhSongLaiAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch { return true; }
    }

    private async Task NghiGiuaShopVideoAsync(CancellationToken ct)
    {
        DatSlot1VaPhuKhiNghiGiuaShop("Đang nghỉ", "Nghỉ giữa hai shop…", "Chờ shop kế", "Đợi tiến trình 1 sang shop kế…");
        if (NghiGiuaShopTienTrinhChoTest is { } gia)
        {
            await gia(ct);
            return;
        }
        OrdersBridgeSession? phienNghi = _phienTienTrinh1;
        if (phienNghi is null)
        {
            lock (_khoaWorker)
            {
                foreach (var p in _workerPhien.Values)
                {
                    try { if (p.KenhConSong) { phienNghi = p; break; } } catch { /* bỏ qua */ }
                }
            }
        }
        if (phienNghi is not null)
            await phienNghi.NghiGiuaShopQuanLySpChoWorkerAsync(ViecQuanLySp.Video, ct);
        else
            await Task.Delay(Random.Shared.Next(60_000, 120_001), ct);
    }

    private async Task ChoNguoiChiaShopAsync(int slot, string trangThai, string chiTiet, TimeSpan thoiGian, CancellationToken ct)
    {
        CapNhatSlotTienDo(slot, trangThai, "—", chiTiet);
        if (ChoNguoiTienTrinhChoTest is { } gia)
        {
            await gia(thoiGian, ct);
            return;
        }
        await Task.Delay(thoiGian, ct);
    }

    internal void GopShopBoSungDangChayChoTest(IReadOnlyList<ShopListItem> dsMoi, bool dayDuMoi)
    {
        if (_trangThaiChiaShopLuot is { } st)
            GopShopBoSungChiaShop(st, dsMoi, dayDuMoi);
    }

    private IReadOnlyList<ShopListItem> LocShopBoSungGiuaLuot(
        long accountId,
        ViecQuanLySp viec,
        IReadOnlyList<ShopListItem> ds)
    {
        if (viec == ViecQuanLySp.UploadSp && _uploadPlanLuot is { } planUp)
        {
            var spShopIds = _uploadSpShopIdsLuot as IReadOnlyDictionary<string, string>
                ?? _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
            return ds.Where(s =>
            {
                spShopIds.TryGetValue(OrdersBridgeSession.KhoaShop(s), out var verifiedId);
                return MatchAutoUploadShopTarget(planUp.Shops, s, verifiedId) is not null;
            }).ToList();
        }
        if (viec == ViecQuanLySp.Video && _chiChayKhoaShopVideoLuot is { } tapChon)
        {
            var spShopIdsChon = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
            var tenTrung = TimTenShopTrungTrenPicker(ds);
            return ds.Where(s => KhopKhoaShopChon(s, tapChon, spShopIdsChon, tenTrung)).ToList();
        }
        if (!VongTuDong.CoVong(viec))
            return ds;

        var daXong = new HashSet<string>(KhoVong.Doc(accountId, viec)?.DaXong ?? Array.Empty<string>(), StringComparer.Ordinal);
        var demKhoa = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in ds)
        {
            var k = OrdersBridgeSession.KhoaShop(s) ?? "";
            if (k.Length == 0) continue;
            demKhoa[k] = demKhoa.TryGetValue(k, out var c) ? c + 1 : 1;
        }
        return ds.Where(s =>
        {
            var k = OrdersBridgeSession.KhoaShop(s) ?? "";
            if (k.Length == 0 || (demKhoa.TryGetValue(k, out var c) && c > 1)) return true;
            return !daXong.Contains(k);
        }).ToList();
    }

    private void GopShopBoSungChiaShop(TrangThaiChiaShopLuot st, IReadOnlyList<ShopListItem> dsMoi, bool dayDuMoi)
    {
        if (dsMoi is null || dsMoi.Count == 0) return;
        IReadOnlyList<ShopListItem>? dsHienCoSnap;
        bool laDayDu;
        int ver;
        bool hangDaMo;
        var capNhat = false;
        lock (st.Khoa)
        {
            if (st.DanhSachDayDu) return;
            if (dayDuMoi)
            {
                st.ShopHienCo = dsMoi;
                st.DanhSachDayDu = true;
                capNhat = true;
            }
            else
            {
                var gop = OrdersBridgeSession.GopDanhSachShopPicker(st.ShopHienCo ?? Array.Empty<ShopListItem>(), dsMoi);
                if (gop.Count > (st.ShopHienCo?.Count ?? 0))
                {
                    st.ShopHienCo = gop;
                    capNhat = true;
                }
            }
            if (!capNhat) return;
            ver = ++st.PhienBanDanhSach;
            dsHienCoSnap = st.ShopHienCo;
            laDayDu = st.DanhSachDayDu;
            hangDaMo = st.Hang is not null;
        }
        if (dsHienCoSnap is null) return;

        int? soBoQuaMoi = null;
        IReadOnlyList<ShopListItem> locMoi;
        if (hangDaMo)
        {
            locMoi = LocShopBoSungGiuaLuot(st.AccountId, st.Viec, dsHienCoSnap);
        }
        else
        {
            locMoi = LocShopSauDocPicker(st.AccountId, st.Email, st.Viec, dsHienCoSnap, laDayDu, out var sb);
            soBoQuaMoi = sb;
        }
        var them = new List<ShopListItem>();
        IReadOnlyList<ShopListItem> shopsSnap;
        HangDoiTienTrinh? hang;
        bool dangPha2;
        bool laBanMoiNhat;
        lock (st.Khoa)
        {
            foreach (var s in locMoi)
            {
                var k = OrdersBridgeSession.KhoaShop(s);
                if (st.KhoaShops.Add(k))
                {
                    st.Shops.Add(s);
                    them.Add(s);
                }
            }
            laBanMoiNhat = ver == st.PhienBanDanhSach;
            if (laBanMoiNhat && soBoQuaMoi is int sbVal)
                st.SoBoQuaLuot = sbVal;
            shopsSnap = st.Shops.ToList();
            hang = st.Hang;
            dangPha2 = st.DangThuLaiCuoiLuot;
            if (hang is not null && dangPha2 && them.Count > 0)
                st.ShopMoiPhatHienPha2.AddRange(them);
        }
        if (them.Count == 0 && !laDayDu) return;

        Log(st.Email, laDayDu
            ? $"[Tự động Product Man] Đã đọc đủ bảng chọn shop ({dsHienCoSnap.Count} shop) — cập nhật danh sách ({shopsSnap.Count} shop cần chạy)."
            : $"[Tự động Product Man] Đọc thêm shop (gộp {dsHienCoSnap.Count} shop, vẫn chưa đủ trang) — bổ sung {them.Count} shop cần chạy.");

        if (hang is not null)
        {
            if (!dangPha2)
            {
                foreach (var s in them)
                {
                    var k = OrdersBridgeSession.KhoaShop(s);
                    hang.ThemViecMoi(new ViecHangDoi("shop-" + k, k));
                }
            }
            if (them.Count > 0)
            {
                lock (_khoaTienDoLuot) _soShopLuot = shopsSnap.Count;
                if (LaViecCoBangTienDo(st.Viec))
                {
                    try
                    {
                        TienDoVongTuDong? ban = null;
                        lock (_khoaBang)
                        {
                            if (_banTienDo is { DangChay: true } hien)
                            {
                                var dongCu = (hien.Dong ?? Array.Empty<DongTienDoShop>()).ToList();
                                var daCo = new HashSet<string>(dongCu.Select(d => d.KhoaShop), StringComparer.Ordinal);
                                foreach (var s in them)
                                {
                                    var k = OrdersBridgeSession.KhoaShop(s) ?? "";
                                    if (!daCo.Add(k)) continue;
                                    dongCu.Add(new DongTienDoShop(dongCu.Count + 1, s.ShopName ?? "", k, TrangThaiShopTienDo.ChuaToi, ""));
                                    if (!_shopSeChay.Any(x => string.Equals(OrdersBridgeSession.KhoaShop(x), k, StringComparison.Ordinal)))
                                        _shopSeChay.Add(s);
                                }
                                ban = SaoBang_NoLock(hien with { Dong = dongCu });
                                _banTienDo = ban;
                            }
                        }
                        if (ban is not null) GoiTienDo(ban);
                    }
                    catch { /* bảng tiến độ là phụ */ }
                }
                BaoTienDoLuot();
            }
        }
        else if (laBanMoiNhat && LaViecCoBangTienDo(st.Viec))
        {
            NapLuoiSauDocShop(st.AccountId, st.Viec, dsHienCoSnap, shopsSnap);
        }
    }

    private static KetQuaQuanLySpMotShop GanTienToThuLai(KetQuaQuanLySpMotShop mot)
        => mot.TomTat.StartsWith("thử lại: ", StringComparison.OrdinalIgnoreCase)
            ? mot
            : mot with { TomTat = "thử lại: " + mot.TomTat };

    private async Task ChoNguoiVideoAsync(TimeSpan thoiGian, CancellationToken ct)
    {
        var phut = Math.Max(1, (int)Math.Round(thoiGian.TotalMinutes));
        DatSlot1VaPhuKhiNghiGiuaShop("Chờ nguội 429", $"Chờ {phut} phút sau rate-limit…", "Chờ nguội 429", $"Đợi hết {phut} phút chờ nguội…");
        if (ChoNguoiTienTrinhChoTest is { } gia)
        {
            await gia(thoiGian, ct);
            return;
        }
        await Task.Delay(thoiGian, ct);
    }

    private async Task ChoGianCachVaoShopAsync(TimeSpan thoiGian, CancellationToken ct)
    {
        if (ChoGianCachVaoShopVideoChoTest is { } gia)
        {
            await gia(thoiGian, ct);
            return;
        }
        if (thoiGian > TimeSpan.Zero)
            await Task.Delay(thoiGian, ct);
    }

    private void CapNhatBoDem429Video(string? loai, string tenShop)
    {
        _so429LienTiepVideo = OrdersBridgeSession.CapNhatBoDem429(loai, _so429LienTiepVideo);
        if (loai == "rate-limit") _ten429LienTiepVideo.Add(tenShop);
        else if (loai != "forbidden") _ten429LienTiepVideo.Clear();
    }

    private long? WorkerAccountIdHienTai()
    {
        lock (_khoaWorker)
        {
            return (_workerPhien.Count > 0 || _workerHoSo.Count > 0) ? _workerAccountId : null;
        }
    }

    private bool ConWorkerSong()
    {
        lock (_khoaWorker)
        {
            foreach (var p in _workerPhien.Values)
            {
                try { if (p.KenhConSong) return true; } catch { /* bỏ qua */ }
            }
            return _workerPhien.Count > 0 || _workerHoSo.Count > 0;
        }
    }

    private async Task DongTienTrinh1KhiLoiAsync(string email, CancellationToken ct = default)
    {
        _ = ct;
        var p1Cu = _phienTienTrinh1;
        var hoSo = _duongHoSoXem;
        Process? procCu = null;
        try { procCu = p1Cu?.Process ?? _xemCuaSo; } catch { procCu = _xemCuaSo; }
        var dungSeamTest = DongTrinhDuyetCuaPhien is not null || GiaiPhongHoSoXemCuaHost is not null;
        var daDongTrietDeBangPhien = false;
        if (p1Cu is not null)
        {
            try
            {
                if (DongTrinhDuyetCuaPhien is { } thay) thay(p1Cu);
                else { p1Cu.DongTrinhDuyetTrietDe(); daDongTrietDeBangPhien = true; }
            }
            catch { /* bỏ qua */ }
        }
        await DongKhungTienTrinh1Async();
        if (!dungSeamTest)
            _duongHoSoXem = null; // tránh DongCuaSoHoSoXemCu quét CIM trùng lần 2
        DongCuaSoHoSoXemCu();
        if (!dungSeamTest && !string.IsNullOrWhiteSpace(hoSo))
        {
            try
            {
                if (!daDongTrietDeBangPhien)
                    OrdersBridgeSession.GiaiPhongTrietDeHoSoTheoLan(hoSo, LanCauNoi.Xem, m => Log(email, "[Cửa sổ xem] " + m));
                using var ctsCho = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var daThoat = await ChoBraveThoatAsync(ctsCho.Token, hoSo, procCu, kiemCuaSoXem: true);
                if (!daThoat)
                    Log(email, "[Tự động Product Man] tiến trình 1 chưa thấy giải phóng hết dấu khoá hồ sơ sau 5s.");
            }
            catch { /* best-effort */ }
        }
        lock (_khoaWorker) _phienDaNhanLenhSellerApp.Remove(1);
        _khoaTienTrinh1 = null;
        Log(email, "[Tự động Product Man] tiến trình 1 gặp lỗi giữa chừng — đóng trình duyệt cũ để mở tiến trình mới.");
    }

    private async Task<(bool Ok, string? Loi, bool Captcha)> DamBaoTienTrinh1MoAsync(
        long accountId, string email, ViecQuanLySp viec, bool boQuaChuanBiThat, CancellationToken ct)
    {
        if (_phienTienTrinh1 is { } p1Hien)
        {
            var song = boQuaChuanBiThat;
            if (!song)
            {
                try { song = p1Hien.KenhConSong || await p1Hien.ChoKenhSongLaiAsync(ct); }
                catch (OperationCanceledException) { throw; }
                catch { song = false; }
            }
            if (song) return (true, null, false);
            await DongTienTrinh1KhiLoiAsync(email, ct);
        }

        var khoaMoi = OrdersBridgeSession.SinhKhoaDieuKhien();
        using var ctsLienKet = _quanLySpCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(ct)
            : CancellationTokenSource.CreateLinkedTokenSource(_quanLySpCts.Token, ct);
        try
        {
            var (_, loi, cap) = await ChayCoKhoaKhoiDongAsync(!boQuaChuanBiThat, ct, () => MoLaiCuaSoTienTrinh1Async(
                accountId, email, khoaMoi, ctsLienKet,
                choPhepXoaNhap: viec == ViecQuanLySp.XoaNhap,
                tenViecHienThi: viec.TenViec()));
            if (cap)
            {
                _giuCuaSoCaptcha = true;
                return (false, loi ?? "Rơi vào trang verify/captcha.", true);
            }
            if (loi is not null || _phienTienTrinh1 is null || (!boQuaChuanBiThat && !await _phienTienTrinh1.ChoKenhSongLaiAsync(ct)))
            {
                if (_phienTienTrinh1 is not null)
                    await DongTienTrinh1KhiLoiAsync(email, ct);
                else
                    _khoaTienTrinh1 = null;
                _soLoiMoLaiTienTrinh1LienTiep++;
                return (false, loi ?? "Không mở lại được cửa sổ tiến trình 1.", false);
            }
            _soLoiMoLaiTienTrinh1LienTiep = 0;
            _tienTrinh1DaThuMoLai = false;
            lock (_khoaWorker) _phienDaNhanLenhSellerApp.Remove(1);
            return (true, null, false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (_phienTienTrinh1 is not null)
                await DongTienTrinh1KhiLoiAsync(email, ct);
            else
                _khoaTienTrinh1 = null;
            _soLoiMoLaiTienTrinh1LienTiep++;
            return (false, ex.Message, false);
        }
    }

    private async Task<(bool Ok, string? Loi, bool Captcha)> ThuMoLaiTienTrinh1Async(
        long accountId, string email, CancellationToken ct, ViecQuanLySp viec = ViecQuanLySp.Video)
    {
        if (_tienTrinh1DaThuMoLai)
            return (false, "Cửa sổ tiến trình 1 chết giữa lượt.", false);
        _tienTrinh1DaThuMoLai = true;
        Log(email, "[Tự động Product Man] Cửa sổ tiến trình 1 chết — vào lại picker một lần rồi đếm lại.");
        await DongTienTrinh1KhiLoiAsync(email, ct);
        var khoa = OrdersBridgeSession.SinhKhoaDieuKhien();
        _khoaTienTrinh1 = khoa;
        var canKhoa = ThanChayQuanLySpTienTrinh is null
            && ThanGanVideoTrenPhien is null
            && ThanMotShopTrenPhien is null
            && ThanDemSpMotShopTienTrinh is null
            && ThanChuanBiTienTrinh is null
            && !CoHookDaTabChoTest;
        using var ctsLienKet = _quanLySpCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(ct)
            : CancellationTokenSource.CreateLinkedTokenSource(_quanLySpCts.Token, ct);
        try
        {
            var (_, loi, cap) = await ChayCoKhoaKhoiDongAsync(canKhoa, ct, () => MoLaiCuaSoTienTrinh1Async(
                accountId, email, khoa, ctsLienKet,
                choPhepXoaNhap: viec == ViecQuanLySp.XoaNhap,
                tenViecHienThi: viec.TenViec()));
            if (cap)
            {
                _giuCuaSoCaptcha = true;
                return (false, loi ?? "Rơi vào trang verify/captcha.", true);
            }
            if (loi is not null)
            {
                _khoaTienTrinh1 = null;
                return (false, loi, false);
            }
            if (_phienTienTrinh1 is null || !await _phienTienTrinh1.ChoKenhSongLaiAsync(ct))
            {
                _khoaTienTrinh1 = null;
                return (false, "Cửa sổ tiến trình 1 vẫn chết sau khi vào lại picker.", false);
            }
            lock (_khoaWorker) _phienDaNhanLenhSellerApp.Remove(1);
            return (true, null, false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _khoaTienTrinh1 = null;
            return (false, ex.Message, false);
        }
    }

    /// <summary>Mở lại đúng một cửa sổ tiến trình 1 với khoá đã có. Không chép lại hồ sơ.</summary>
    private async Task<(int N, string? Loi, bool Captcha)> MoLaiCuaSoTienTrinh1Async(
        long accountId, string email, string khoa, CancellationTokenSource cts, bool choPhepXoaNhap = false, string? tenViecHienThi = null)
    {
        var n = _soTienTrinhLuot;
        var phienSan = new TaskCompletionSource<OrdersBridgeSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var giu = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _giuPhienTienTrinh1 = giu;
        _khoaTienTrinh1 = khoa;
        _moTienTrinh1 = MoTrenHoSoXemAsync(
            tenViec: $"Tự động Product Man — {tenViecHienThi ?? "Gắn video"}",
            cauBatDau: "[Tự động Product Man] Mở lại cửa sổ tiến trình 1 sau khi kênh chết.",
            trangThaiBatDau: "Tự động Product Man: tiến trình 1 đang vào lại picker…",
            than: async (phien, login, ctKhung) =>
            {
                using var lienKet = CancellationTokenSource.CreateLinkedTokenSource(ctKhung, cts.Token);
                _phienTienTrinh1 = phien;
                try
                {
                    if (ThanChayQuanLySpTienTrinh is null && ThanGanVideoTrenPhien is null && ThanMotShopTrenPhien is null && ThanDemSpMotShopTienTrinh is null && ThanChuanBiTienTrinh is null && !CoHookDaTabChoTest)
                    {
                        var (dsMoi, err, cap) = await phien.ChuanBiVaDocShopQuanLySpAsync(login, khoa, choPhepXoaNhap, lienKet.Token);
                        if (cap || err is not null)
                        {
                            phienSan.TrySetException(new InvalidOperationException(err ?? "Rơi vào trang verify/captcha."));
                            return KetLuan.Chung("[Tự động Product Man] " + (err ?? "captcha"));
                        }
                        if (_trangThaiChiaShopLuot is { DanhSachDayDu: false } stChia && dsMoi.Count > 0)
                            GopShopBoSungChiaShop(stChia, dsMoi, phien.DanhSachShopDayDu);
                    }
                    phienSan.TrySetResult(phien);
                    try { await giu.Task.WaitAsync(lienKet.Token); }
                    catch (OperationCanceledException) { /* Dừng */ }
                    return KetLuan.Chung("[Tự động Product Man] Tiến trình 1 kết thúc.");
                }
                catch (Exception ex)
                {
                    phienSan.TrySetException(ex);
                    throw;
                }
            },
            accountIdChiDinh: accountId);
        _ = _moTienTrinh1.ContinueWith(t =>
        {
            if (!phienSan.Task.IsCompleted)
                phienSan.TrySetException(t.Exception?.GetBaseException() ?? new InvalidOperationException("Không mở lại được cửa sổ tiến trình 1."));
        }, TaskScheduler.Default);
        try
        {
            await phienSan.Task.WaitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            await DonMoTienTrinh1LoiAsync();
            throw;
        }
        catch (Exception ex)
        {
            await DonMoTienTrinh1LoiAsync();
            var cau = ex.GetBaseException().Message;
            var cap = cau.Contains("captcha", StringComparison.OrdinalIgnoreCase)
                || cau.Contains("verify", StringComparison.OrdinalIgnoreCase);
            return (n, cap ? (cau.Contains("captcha", StringComparison.OrdinalIgnoreCase) ? cau : "Rơi vào trang verify/captcha.") : cau, cap);
        }
        return (n, null, false);
    }

    private void GhiVongVaBangShopVideo(
        long accountId, string email, ViecQuanLySp viec, KetQuaQuanLySpMotShop mot, bool coVong, HashSet<string> daDanhDauLuot)
    {
        Log(email, $"[Tự động Product Man] {mot.ShopName}: " + (mot.Ok ? "xong — " : "LỖI — ") + mot.TomTat);
        if (coVong)
        {
            try
            {
                if (VongTuDong.GhiKetQuaShop(KhoVong, accountId, viec, mot, GioVongTuDong()))
                    lock (daDanhDauLuot) { daDanhDauLuot.Add(mot.ShopLogin); }
            }
            catch { /* phụ */ }
        }
        if (LaViecCoBangTienDo(viec)) GhiKetQuaTienDo(mot);
    }

    private IReadOnlyList<ShopListItem> LocShopSauDocPicker(
        long accountId,
        string email,
        ViecQuanLySp viec,
        IReadOnlyList<ShopListItem> ds,
        bool danhSachDayDu,
        out int soBoQua)
    {
        if (viec == ViecQuanLySp.UploadSp && _uploadPlanLuot is { } planUp)
        {
            var spShopIds = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
            soBoQua = 0;
            return ds.Where(s =>
            {
                spShopIds.TryGetValue(OrdersBridgeSession.KhoaShop(s), out var verifiedId);
                return MatchAutoUploadShopTarget(planUp.Shops, s, verifiedId) is not null;
            }).ToList();
        }
        if (viec == ViecQuanLySp.Video && _chiChayKhoaShopVideoLuot is { } tapChon)
        {
            if (KhoVong.Doc(accountId, viec) is null)
                KhoVong.BatDauVongMoi(accountId, viec, GioVongTuDong());
            var daXongSet = new HashSet<string>(KhoVong.Doc(accountId, viec)?.DaXong ?? Array.Empty<string>(), StringComparer.Ordinal);
            var spShopIdsChon = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
            var tenTrung = TimTenShopTrungTrenPicker(ds);
            var daLoc = ds.Where(s => KhopKhoaShopChon(s, tapChon, spShopIdsChon, tenTrung)).ToList();
            _daLocTheoTickLuot = ds.Any(s => !KhopKhoaShopChon(s, tapChon, spShopIdsChon, tenTrung) && !daXongSet.Contains(OrdersBridgeSession.KhoaShop(s)));
            soBoQua = 0;
            Log(email, $"[Tự động Product Man] {viec.TenViec()}: chạy {daLoc.Count}/{ds.Count} shop đã chọn trên màn Gắn video.");
            return daLoc;
        }
        var chon = ChonShopChoVong(accountId, email, viec, ds, danhSachDayDu);
        soBoQua = chon.SoBoQua;
        return chon.Chay;
    }

    private async Task<ChuanBiTienTrinhKetQua> ChuanBiThatAsync(long accountId, string email, ViecQuanLySp viec, CancellationToken ct)
    {
        IReadOnlyList<ShopListItem> shops = Array.Empty<ShopListItem>();
        IReadOnlyList<ShopListItem> shopHienCo = Array.Empty<ShopListItem>();
        string? loi = null;
        var captcha = false;
        var soBoQua = 0;
        var dayDu = true;
        var khoa = OrdersBridgeSession.SinhKhoaDieuKhien();

        await MoTrenHoSoXemAsync(
            tenViec: $"Tự động Product Man — {viec.TenViec()}",
            cauBatDau: "[Tự động Product Man] Đăng nhập một lần trên hồ sơ xem rồi đọc shop.",
            trangThaiBatDau: "Tự động Product Man: đang mở list shop để đọc danh sách…",
            than: async (phien, login, ctKhung) =>
            {
                using var lienKet = CancellationTokenSource.CreateLinkedTokenSource(ctKhung, ct);
                var (ds, err, cap) = await phien.ChuanBiVaDocShopQuanLySpAsync(login, khoa, viec == ViecQuanLySp.XoaNhap, lienKet.Token);
                captcha = cap;
                if (err is not null) { loi = err; return KetLuan.Chung("[Tự động Product Man] " + err); }
                dayDu = phien.DanhSachShopDayDu;
                shopHienCo = ds;
                shops = LocShopSauDocPicker(accountId, email, viec, ds, dayDu, out soBoQua);
                NapLuoiSauDocShop(accountId, viec, ds, shops);
                return KetLuan.Chung("[Tự động Product Man] Đã đọc xong danh sách.");
            },
            accountIdChiDinh: accountId);

        return new ChuanBiTienTrinhKetQua(shops, shopHienCo, Array.Empty<SpCanGan>(), loi, captcha, soBoQua, dayDu);
    }

    /// <summary>Chờ Brave hồ sơ xem thoát. Không dựa vào <c>_xemCuaSo</c> (đóng cửa sổ đã gán null). True = đã thoát.</summary>
    internal int SoLanHoiBraveConSongChoTest { get; private set; }

    internal async Task<bool> ChoBraveThoatAsync(CancellationToken ct, string? duongHoSo = null, Process? cuaSo = null, bool kiemCuaSoXem = true)
    {
        SoLanHoiBraveConSongChoTest = 0;
        for (var i = 0; i < 40; i++)
        {
            if (!BraveHoSoXemConSong(duongHoSo, cuaSo, kiemCuaSoXem)) return true;
            SoLanHoiBraveConSongChoTest++;
            try { await Task.Delay(150, ct); } catch (OperationCanceledException) { return !BraveHoSoXemConSong(duongHoSo, cuaSo, kiemCuaSoXem); }
        }
        return !BraveHoSoXemConSong(duongHoSo, cuaSo, kiemCuaSoXem);
    }

    private bool BraveHoSoXemConSong(string? duongHoSo, Process? cuaSo, bool kiemCuaSoXem = true)
    {
        if (kiemCuaSoXem && CuaSoHoSoXemDangMo) return true;
        try { if (cuaSo is { HasExited: false }) return true; } catch { /* hỏi handle là phụ */ }
        if (string.IsNullOrWhiteSpace(duongHoSo)) return false;
        if (HoSoXemConSongChoTest is { } gia) return gia(duongHoSo);
        return HoSoChromiumConKhoa(duongHoSo);
    }

    /// <summary>Chromium còn giữ hồ sơ: SingletonLock / lockfile. Không quét Brave cả máy.</summary>
    internal static bool HoSoChromiumConKhoa(string duongHoSo)
    {
        try
        {
            if (!Directory.Exists(duongHoSo)) return false;
            if (File.Exists(Path.Combine(duongHoSo, "SingletonLock"))) return true;
            if (File.Exists(Path.Combine(duongHoSo, "SingletonCookie"))) return true;
            if (File.Exists(Path.Combine(duongHoSo, "lockfile"))) return true;
        }
        catch { /* đĩa lỗi thì coi như không khoá thêm được */ }
        return false;
    }

    /// <summary>
    /// Hồ sơ xem còn bị giữ: cửa sổ đã gán, khung <see cref="MoTrenHoSoXemAsync"/> đang chạy thân,
    /// phiên tiến trình 1, handle Brave, hoặc khoá Chromium trên đĩa.
    /// Không chỉ dựa vào <see cref="CuaSoHoSoXemDangMo"/> — <c>_xemCuaSo</c> chỉ gán sau khi thân xong.
    /// </summary>
    internal bool HoSoXemDangBiGiu(long accountId)
    {
        if (CuaSoHoSoXemDangMo) return true;
        if (_xemDangMo) return true;
        if (_phienTienTrinh1 is not null) return true;
        try { if (_xemPhien?.Process is { HasExited: false }) return true; } catch { /* hỏi handle là phụ */ }
        try { if (_phienTienTrinh1?.Process is { HasExited: false }) return true; } catch { /* hỏi handle là phụ */ }
        var hoSo = _duongHoSoXem;
        if (string.IsNullOrWhiteSpace(hoSo))
            hoSo = BrowserProfilePaths.ForAccountXem(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo);
        if (HoSoXemConSongChoTest is { } gia) return gia(hoSo);
        return HoSoChromiumConKhoa(hoSo);
    }

    /// <summary>True = được chép hồ sơ xem. False = Brave / tiến trình 1 còn giữ <c>profiles/xem</c>.</summary>
    internal bool CoTheChepHoSoXem(long accountId) => !HoSoXemDangBiGiu(accountId);

    private void ChepHoSoXemMotLan(string nguon, string dich)
    {
        Interlocked.Increment(ref _soLanChepHoSoXem);
        ChepHoSoXem.Chep(nguon, dich);
    }

    /// <summary>Chép hồ sơ từng slot. Trả số slot chép được liên tiếp từ <paramref name="slotTu"/>. Lỗi một slot thì dừng, không ném.</summary>
    private int ChepHoSoChoWorker(long accountId, int n, int slotTu, string email)
    {
        if (!CoTheChepHoSoXem(accountId))
        {
            Log(email, "[Tự động Product Man] Hồ sơ xem còn đang được giữ — không chép hồ sơ lúc này.");
            return 0;
        }
        var nguon = BrowserProfilePaths.ForAccountXem(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo);
        var soChep = 0;
        for (var slot = Math.Max(1, slotTu); slot <= n; slot++)
        {
            var dich = BrowserProfilePaths.ForAccountXemWorker(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo, slot);
            try
            {
                ChepHoSoXemMotLan(nguon, dich);
                soChep++;
            }
            catch (Exception ex)
            {
                Log(email, $"[Tự động Product Man] Không chép được hồ sơ cho tiến trình {slot}: {ex.Message}");
                break;
            }
        }
        return soChep;
    }

    private OrdersBridgeSession TaoPhienWorker(long accountId, int slot, string email)
    {
        var userDataDir = BrowserProfilePaths.ForAccountXemWorker(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo, slot);
        var acc = _svc.GetAccount(accountId);
        OrdersBridgeSession? phien = null;
        phien = new OrdersBridgeSession(userDataDir,
            m => Log(email, $"[Worker {slot}] " + m),
            _svc.InvoiceDir, acc?.PickupAddress,
            layCauHinhHub: () => _svc.LayCauHinhHub(),
            lan: LanCauNoi.XemWorker(slot),
            layProxyServer: () => LayProxyUrlChoWorker(slot));
        Interlocked.Increment(ref _soLanTaoPhienWorker);
        lock (_khoaWorker)
        {
            _workerAccountId = accountId;
            _workerPhien[slot] = phien;
            _workerHoSo[slot] = userDataDir;
            _workerLan[slot] = LanCauNoi.XemWorker(slot);
        }
        BaoCoDoiCuaSo();
        PhienCauNoiDuocDungChoTest?.Invoke(phien);
        return phien;
    }

    private OrdersBridgeSession PhienWorker(long accountId, int slot, string email)
    {
        OrdersBridgeSession? cu = null;
        lock (_khoaWorker)
        {
            if (_workerPhien.TryGetValue(slot, out var co))
            {
                var chet = false;
                try { chet = !co.KenhConSong; } catch { chet = true; }
                if (!chet) return co;
                cu = co;
                _workerPhien.Remove(slot);
                _workerHoSo.Remove(slot);
                _workerLan.Remove(slot);
                _khoaDieuKhienWorker.Remove(slot);
                _workerDaVaoPicker.Remove(slot);
                _phienDaNhanLenhSellerApp.Remove(slot);
            }
        }
        if (cu is not null)
        {
            try
            {
                if (DongTrinhDuyetCuaPhien is { } thay) thay(cu);
                else cu.DongTrinhDuyetTrietDe();
            }
            catch { /* bỏ qua */ }
            try { cu.Dispose(); } catch { /* bỏ qua */ }
            var dich = BrowserProfilePaths.ForAccountXemWorker(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo, slot);
            if (!CoTheChepHoSoXem(accountId))
            {
                Log(email, $"[Tự động Product Man] Hồ sơ xem còn đang được giữ — không chép. Giữ hồ sơ worker {slot} hiện có.");
                if (!Directory.Exists(dich))
                    throw new InvalidOperationException($"Không mở lại được tiến trình {slot}: hồ sơ xem đang bị giữ và chưa có hồ sơ worker.");
            }
            else
            {
                try
                {
                    var nguon = BrowserProfilePaths.ForAccountXem(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo);
                    ChepHoSoXemMotLan(nguon, dich);
                }
                catch (Exception ex)
                {
                    Log(email, $"[Tự động Product Man] Không chép lại được hồ sơ tiến trình {slot}: {ex.Message}");
                    if (!Directory.Exists(dich))
                        throw;
                    Log(email, $"[Tự động Product Man] Giữ hồ sơ worker {slot} cũ.");
                }
            }
        }
        return TaoPhienWorker(accountId, slot, email);
    }

    private async Task<KetCucViecTienTrinh> ChayViecWorkerThatAsync(
        long accountId, string email, ViecQuanLySp viec, int slot, ViecHangDoi v,
        IReadOnlyList<ShopListItem> shopsLuot,
        Dictionary<string, KetQuaQuanLySpMotShop> ketShop,
        Dictionary<string, int> spXongShop,
        Dictionary<string, int> spTongShop,
        Action khiXongMotSpNhom,
        Action<KetQuaQuanLySpMotShop> baoShop,
        Action<ShopListItem, string, string?> baoXacMinh,
        CancellationToken ct)
    {
        var chiaShopDau = ChiaViecTienTrinh.LaViecChiaShop(viec);
        if (chiaShopDau && _trangThaiChiaShopLuot is { } stSkip)
        {
            bool boQuaThuLai;
            lock (stSkip.Khoa) boQuaThuLai = stSkip.DangThuLaiCuoiLuot && stSkip.DungThuLaiCuoiLuot;
            if (boQuaThuLai)
            {
                const string hauTo = " — không thử lại cuối lượt (hai shop thử lại liền trước đó vẫn bị 429)";
                foreach (var khoaSkip in v.ShopConLai.ToList())
                {
                    var shopSkip = shopsLuot.FirstOrDefault(s => string.Equals(OrdersBridgeSession.KhoaShop(s), khoaSkip, StringComparison.Ordinal));
                    KetQuaQuanLySpMotShop capNhat;
                    lock (ketShop)
                    {
                        if (ketShop.TryGetValue(khoaSkip, out var cu))
                        {
                            var tomMoi = cu.TomTat.Contains(hauTo, StringComparison.Ordinal) ? cu.TomTat : cu.TomTat + hauTo;
                            capNhat = cu with { TomTat = tomMoi };
                        }
                        else
                        {
                            capNhat = new KetQuaQuanLySpMotShop(khoaSkip, shopSkip?.ShopName ?? khoaSkip, false, "bỏ qua thử lại" + hauTo, "rate-limit");
                        }
                        ketShop[khoaSkip] = capNhat;
                    }
                    baoShop(capNhat);
                    v.ShopConLai.RemoveAll(s => string.Equals(s, khoaSkip, StringComparison.Ordinal));
                }
                return KetCucViecTienTrinh.Xong;
            }
        }
        var dungPhienXem = slot == 1 && _slot1DungHoSoXem;
        OrdersBridgeSession? phienTruoc = null;
        if (!dungPhienXem)
        {
            lock (_khoaWorker) _workerPhien.TryGetValue(slot, out phienTruoc);
            if (phienTruoc is not null && !phienTruoc.KenhConSong)
            {
                try { await phienTruoc.ChoKenhSongLaiAsync(ct); } catch (OperationCanceledException) { throw; } catch { /* kết luận chết ở PhienWorker */ }
            }
        }
        else
        {
            var boQuaChuanBiThat = (viec == ViecQuanLySp.Video
                    ? (ThanGanVideoTrenPhien is not null || ThanDemSpMotShopTienTrinh is not null)
                    : ThanMotShopTrenPhien is not null)
                || ThanChuanBiTienTrinh is not null
                || ThanChayQuanLySpTienTrinh is not null;
            if (_phienTienTrinh1 is null || (!boQuaChuanBiThat && !_phienTienTrinh1.KenhConSong))
            {
                var mo1 = await DamBaoTienTrinh1MoAsync(accountId, email, viec, boQuaChuanBiThat, ct);
                if (!mo1.Ok)
                {
                    if (mo1.Captcha || LaDungCaLuotTheoLoai(null, mo1.Loi))
                    {
                        DatDungTienTrinh(mo1.Captcha ? "captcha" : SuyLoaiDung(null, mo1.Loi), mo1.Loi ?? "Không mở lại được cửa sổ tiến trình 1.");
                        return KetCucViecTienTrinh.DungCaLuot;
                    }
                    await DongTienTrinh1KhiLoiAsync(email, ct);
                    GhiNhanLoiChuanBi(1, email);
                    if (!ConSlotHoatDong() || (!ConSlotKhacHoatDong(1) && _soLoiMoLaiTienTrinh1LienTiep >= 2))
                    {
                        DatDungTienTrinh(SuyLoaiDung(null, mo1.Loi), mo1.Loi ?? "Không mở lại được cửa sổ tiến trình 1.");
                        return KetCucViecTienTrinh.DungCaLuot;
                    }
                    return KetCucViecTienTrinh.LoiGiaoLai;
                }
            }
        }
        OrdersBridgeSession phien;
        try
        {
            phien = dungPhienXem ? _phienTienTrinh1! : PhienWorker(accountId, slot, email);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            if (dungPhienXem)
            {
                await DongTienTrinh1KhiLoiAsync(email, ct);
                GhiNhanLoiChuanBi(1, email);
            }
            else
            {
                await DongMotWorkerTrietDeAsync(slot, ct);
                GhiNhanLoiChuanBi(slot, email);
            }
            return KetCucViecTienTrinh.LoiGiaoLai;
        }
        var workerVuaMoLai = !dungPhienXem && phienTruoc is not null && !ReferenceEquals(phienTruoc, phien);
        var acc = _svc.GetAccount(accountId)!;
        var login = VaoThangBanHang.DungLoginChoVong(acc, _svc.Results);
        var chiaShop = ChiaViecTienTrinh.LaViecChiaShop(viec);
        var khoa = viec == ViecQuanLySp.Video || (chiaShop && (ThanMotShopTrenPhien is not null || ThanChayQuanLySpTienTrinh is null))
            ? LayKhoaDieuKhienSlot(slot, workerVuaMoLai)
            : OrdersBridgeSession.SinhKhoaDieuKhien();

        List<string> khoaShopViec;
        IReadOnlyDictionary<string, IReadOnlyList<string>>? itemIds = null;
        if (chiaShop)
        {
            khoaShopViec = v.ShopConLai.ToList();
        }
        else
        {
            khoaShopViec = v.SpConLai.Select(s => s.KhoaShop).Distinct(StringComparer.Ordinal).ToList();
            itemIds = v.SpConLai.GroupBy(s => s.KhoaShop, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.KhoaSp).ToList(), StringComparer.Ordinal);
        }
        var shopsViec = shopsLuot.Where(s => khoaShopViec.Contains(OrdersBridgeSession.KhoaShop(s), StringComparer.Ordinal)).ToList();
        if (shopsViec.Count == 0)
            return KetCucViecTienTrinh.LoiGiaoLai;

        Action<TienDoQuanLySp> baoTienDo = p =>
        {
            try { _luotTuDong?.CapNhatTienDo(p); } catch { /* phụ */ }
            if (_uploadPlanLuot is not null && p.Text.Contains("đang mở shop", StringComparison.OrdinalIgnoreCase))
            {
                var formId = TimAccountFormIdUpload(accountId, _uploadPlanLuot, p.ShopName, spShopIdsLuot: _uploadSpShopIdsLuot);
                try { _tienDoTuDong?.Invoke(AutoUploadTienDoTin.DangShop(p.ShopName, null, formId)); } catch { /* phụ */ }
            }
            if (LaViecCoBangTienDo(viec))
            {
                CapNhatSlotTienDo(slot, viec == ViecQuanLySp.Video ? "Đang gắn video" : "Đang chạy", p.ShopName, p.Text, phat: false);
                DanhDauTienDoTienTrinh(slot, p);
            }
        };
        Action khiDaGuiLenhGanVideo = () =>
        {
            if (viec == ViecQuanLySp.Video) BaoTienTrinh1DaBatDauGan();
        };

        if (viec == ViecQuanLySp.Video && ThanChayQuanLySpTienTrinh is null)
        {
            return await GanVideoTrenPhienDangMoAsync(
                accountId, email, slot, v, shopsViec, itemIds, phien, login, khoa,
                dungPhienXem, workerVuaMoLai, spXongShop, khiXongMotSpNhom, baoShop, baoTienDo, baoXacMinh, khiDaGuiLenhGanVideo, ct);
        }

        if (chiaShop && (ThanMotShopTrenPhien is not null || ThanChayQuanLySpTienTrinh is null))
        {
            return await ChayChiaShopTrenPhienDangMoAsync(
                accountId, email, viec, slot, v, shopsViec, phien, login, khoa,
                dungPhienXem, workerVuaMoLai, baoShop, baoTienDo, baoXacMinh, ct);
        }

        KetQuaQuanLySp kq;
        try
        {
            Action<KetQuaQuanLySpMotShop> khiXongShop = mot =>
            {
                baoShop(mot);
                if (chiaShop)
                {
                    // Lỗi thường: giữ shop trong hàng để giao lại. 429/403 tính đã tới lượt, không làm lại.
                    if (VongTuDong.TinhLaDaToiLuot(mot))
                        v.ShopConLai.RemoveAll(s => string.Equals(s, mot.ShopLogin, StringComparison.Ordinal));
                }
                else if (mot.Ok)
                {
                    var nSp = v.SpConLai.Count(s => string.Equals(s.KhoaShop, mot.ShopLogin, StringComparison.Ordinal));
                    lock (spXongShop)
                    {
                        spXongShop.TryGetValue(mot.ShopLogin, out var cu);
                        spXongShop[mot.ShopLogin] = cu + nSp;
                    }
                    for (var i = 0; i < nSp; i++) khiXongMotSpNhom();
                    BaoXongNhomSp(mot.ShopLogin, mot.ShopName, nSp);
                    v.SpConLai.RemoveAll(s => string.Equals(s.KhoaShop, mot.ShopLogin, StringComparison.Ordinal));
                    BaoRoiMotShopTienTrinh(slot, mot.ShopLogin, chiaShop: false);
                }
                else if (!chiaShop)
                {
                    GhiNhanLoiShopVideo(mot.ShopLogin, mot.Loai, mot.TomTat);
                    BaoShopVideoLoi(mot);
                    BaoRoiMotShopTienTrinh(slot, mot.ShopLogin, chiaShop: false);
                }
            };
            Func<IReadOnlyList<ShopListItem>, IReadOnlyList<ShopListItem>> chonShop = _ => shopsViec;
            if (ThanChayQuanLySpTienTrinh is { } thanGia)
            {
                kq = await thanGia(phien, login, viec, khoa, baoTienDo, khiXongShop, baoXacMinh, chonShop, itemIds, khiDaGuiLenhGanVideo, ct);
            }
            else
            {
                kq = await phien.ChayQuanLySpMoiShopAsync(login, viec, khoa,
                    baoTienDo, ct,
                    khiXongShop: khiXongShop,
                    khiXacMinhShop: baoXacMinh,
                    chonShop: chonShop,
                    uploadPipeline: chiaShop && viec == ViecQuanLySp.UploadSp ? _uploadPipelineLuot : null,
                    itemIdsTheoShop: itemIds,
                    khiDaGuiLenhGanVideo: khiDaGuiLenhGanVideo);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            if (!dungPhienXem)
            {
                await DongMotWorkerTrietDeAsync(slot, ct);
                GhiNhanLoiChuanBi(slot, email);
            }
            return KetCucViecTienTrinh.LoiGiaoLai;
        }

        if (kq.Captcha || LaDungCaLuot(kq))
        {
            var loaiDung = kq.Captcha ? "captcha" : kq.Shops.Select(x => x.Loai).FirstOrDefault(l => l is "captcha" or "login" or "no-app" or "hub" or "no-ext");
            DatDungTienTrinh(loaiDung ?? SuyLoaiDung(null, kq.LyDoDung ?? kq.Loi), kq.LyDoDung ?? kq.Loi);
            return KetCucViecTienTrinh.DungCaLuot;
        }
        if (kq.Loi is not null && kq.Shops.Count == 0)
        {
            if (!dungPhienXem) await DongMotWorkerTrietDeAsync(slot, ct);
            return KetCucViecTienTrinh.LoiGiaoLai;
        }
        if (chiaShop)
            return v.ShopConLai.Count == 0 ? KetCucViecTienTrinh.Xong : KetCucViecTienTrinh.LoiGiaoLai;
        return v.SpConLai.Count == 0 ? KetCucViecTienTrinh.Xong : KetCucViecTienTrinh.LoiGiaoLai;
    }

    /// <summary>
    /// Chạy một shop (Đồng bộ / Xoá bản nháp / Auto Upload) trên phiên worker ĐANG MỞ:
    /// lần đầu worker vào picker một lần; các shop sau mở thẳng Chi tiết shop trên cùng cửa sổ Brave rồi đóng tab về picker (không tắt/mở lại Brave, không đọc lại list shop).
    /// </summary>
    private async Task<KetCucViecTienTrinh> ChayChiaShopTrenPhienDangMoAsync(
        long accountId, string email, ViecQuanLySp viec, int slot, ViecHangDoi v,
        IReadOnlyList<ShopListItem> shopsViec,
        OrdersBridgeSession phien, OrdersLoginParams login, string khoa,
        bool dungPhienXem, bool workerVuaMoLai,
        Action<KetQuaQuanLySpMotShop> baoShop,
        Action<TienDoQuanLySp> baoTienDo,
        Action<ShopListItem, string, string?> baoXacMinh,
        CancellationToken ct)
    {
        var boQuaChuanBiThat = ThanMotShopTrenPhien is not null || ThanChuanBiTienTrinh is not null;
        try
        {
            if (!dungPhienXem)
            {
                var daPicker = false;
                lock (_khoaWorker) daPicker = _workerDaVaoPicker.Contains(slot);
                if (!phien.KenhConSong)
                {
                    try { await phien.ChoKenhSongLaiAsync(ct); } catch (OperationCanceledException) { throw; } catch { /* kiểm lại bên dưới */ }
                }
                if (!daPicker || workerVuaMoLai || !phien.KenhConSong)
                {
                    if (!boQuaChuanBiThat)
                    {
                        await _khoaKhoiDongWorker.WaitAsync(ct);
                        try
                        {
                            CapNhatSlotTienDo(slot, "Đang vào picker", "—", "Khởi động cửa sổ trình duyệt…");
                            var (dsMoi, err, cap) = await phien.ChuanBiVaDocShopQuanLySpAsync(login, khoa, viec == ViecQuanLySp.XoaNhap, ct);
                            if (cap)
                            {
                                DatDungTienTrinh("captcha", err ?? "Rơi vào trang verify/captcha.");
                                return KetCucViecTienTrinh.DungCaLuot;
                            }
                            if (err is not null)
                            {
                                if (LaDungCaLuotTheoLoai(null, err))
                                {
                                    DatDungTienTrinh(SuyLoaiDung(null, err), err);
                                    return KetCucViecTienTrinh.DungCaLuot;
                                }
                                await DongMotWorkerTrietDeAsync(slot, ct);
                                GhiNhanLoiChuanBi(slot, email);
                                return KetCucViecTienTrinh.LoiGiaoLai;
                            }
                            if (_trangThaiChiaShopLuot is { DanhSachDayDu: false } stPicker && dsMoi.Count > 0)
                                GopShopBoSungChiaShop(stPicker, dsMoi, phien.DanhSachShopDayDu);
                            DatLaiLoiChuanBi(slot);
                        }
                        finally
                        {
                            _khoaKhoiDongWorker.Release();
                        }
                    }
                    lock (_khoaWorker) _workerDaVaoPicker.Add(slot);
                }
            }
            else if (!phien.KenhConSong && !boQuaChuanBiThat)
            {
                try { await phien.ChoKenhSongLaiAsync(ct); } catch (OperationCanceledException) { throw; } catch { /* mở lại */ }
                if (!phien.KenhConSong)
                {
                    var moLai = await ThuMoLaiTienTrinh1Async(accountId, email, ct, viec);
                    if (!moLai.Ok)
                    {
                        if (moLai.Captcha || LaDungCaLuotTheoLoai(null, moLai.Loi))
                        {
                            DatDungTienTrinh(moLai.Captcha ? "captcha" : SuyLoaiDung(null, moLai.Loi), moLai.Loi ?? "Rơi vào trang verify/captcha.");
                            return KetCucViecTienTrinh.DungCaLuot;
                        }
                        await DongTienTrinh1KhiLoiAsync(email, ct);
                        if (TamNgatSlot1NeuConSlotKhac(email, moLai.Loi ?? "Không mở lại được tiến trình 1."))
                            return KetCucViecTienTrinh.LoiGiaoLai;
                        DatDungTienTrinh(SuyLoaiDung(null, moLai.Loi), moLai.Loi ?? "Không mở lại được tiến trình 1.");
                        return KetCucViecTienTrinh.DungCaLuot;
                    }
                    phien = _phienTienTrinh1!;
                    khoa = _khoaTienTrinh1 ?? khoa;
                }
            }

            foreach (var shop in shopsViec)
            {
                var khoaShop = OrdersBridgeSession.KhoaShop(shop);
                var formId = _uploadPlanLuot is not null
                    ? TimAccountFormIdUpload(accountId, _uploadPlanLuot, shop.ShopName, khoaShop, shop, spShopIdsLuot: _uploadSpShopIdsLuot)
                    : null;
                if (_uploadPlanLuot is not null)
                {
                    try { _tienDoTuDong?.Invoke(AutoUploadTienDoTin.DangShop(shop.ShopName ?? "", khoaShop, formId)); } catch { /* icon quay là phụ */ }
                }
                bool canHan;
                lock (_khoaWorker) canHan = !_phienDaNhanLenhSellerApp.Contains(slot);
                var daNhanLenhShopNay = false;
                Action<TienDoQuanLySp> baoTienDoShop = td =>
                {
                    daNhanLenhShopNay = true;
                    baoTienDo(td);
                    if (_uploadPlanLuot is not null && !string.IsNullOrWhiteSpace(td.Text))
                    {
                        var n = Math.Clamp(_soTienTrinhLuot, 1, ChiaViecTienTrinh.TranTienTrinh);
                        int xongShop, tongShop;
                        lock (_khoaTienDoLuot) { xongShop = _soShopXongLuot; tongShop = _soShopLuot; }
                        try { _tienDoTuDong?.Invoke($"{n} tiến trình · xong {xongShop}/{tongShop} shop · [P{slot}] {shop.ShopName}: {td.Text}"); } catch { /* phụ */ }
                    }
                };

                KetQuaMotShopTrenPhien kqShop;
                try
                {
                    if (ThanMotShopTrenPhien is { } thanGia)
                    {
                        kqShop = await thanGia(
                            phien, shop, viec, khoa,
                            viec == ViecQuanLySp.UploadSp ? _uploadPipelineLuot : null,
                            baoTienDoShop, baoXacMinh, canHan, ct);
                    }
                    else
                    {
                        kqShop = await phien.ChayMotShopTrenPhienDangMoAsync(
                            shop, viec, khoa,
                            uploadPipeline: viec == ViecQuanLySp.UploadSp ? _uploadPipelineLuot : null,
                            tienDo: baoTienDoShop,
                            khiXacMinhShop: baoXacMinh,
                            canHanNhanLenh: canHan,
                            ct: ct);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    if (_uploadPlanLuot is not null)
                    {
                        try { _tienDoTuDong?.Invoke(AutoUploadTienDoTin.XongShop(false, shop.ShopName ?? "", khoaShop, formId, ex.Message)); } catch { /* tắt quay khi lỗi */ }
                    }
                    throw;
                }
                if (kqShop.Mot.Ok || daNhanLenhShopNay)
                {
                    lock (_khoaWorker) _phienDaNhanLenhSellerApp.Add(slot);
                }

                var stChia = _trangThaiChiaShopLuot;
                var dangThuLai = false;
                if (stChia is not null)
                {
                    lock (stChia.Khoa) dangThuLai = stChia.DangThuLaiCuoiLuot;
                }
                var mot = dangThuLai ? GanTienToThuLai(kqShop.Mot) : kqShop.Mot;
                baoShop(mot);
                lock (_khoaWorker) _loaiLoiLanTheoSlot[slot] = kqShop.Loai;
                if (kqShop.Captcha || kqShop.Loai == "captcha")
                {
                    if (stChia is not null) { lock (stChia.Khoa) stChia.ShopGayDung ??= khoaShop; }
                    DatDungTienTrinh("captcha", kqShop.DungCaLuot ?? mot.TomTat);
                    return KetCucViecTienTrinh.DungCaLuot;
                }
                if (kqShop.DungCaLuot is not null || LaDungCaLuotTheoLoai(kqShop.Loai, mot.TomTat))
                {
                    if (stChia is not null) { lock (stChia.Khoa) stChia.ShopGayDung ??= khoaShop; }
                    DatDungTienTrinh(SuyLoaiDung(kqShop.Loai, kqShop.DungCaLuot ?? mot.TomTat), kqShop.DungCaLuot ?? mot.TomTat);
                    return KetCucViecTienTrinh.DungCaLuot;
                }

                if (stChia is null)
                {
                    var daToiLuot = VongTuDong.TinhLaDaToiLuot(mot);
                    if (daToiLuot)
                        v.ShopConLai.RemoveAll(s => string.Equals(s, mot.ShopLogin, StringComparison.Ordinal));
                    if (!kqShop.VePickerOk || !daToiLuot)
                    {
                        if (dungPhienXem)
                        {
                            await DongTienTrinh1KhiLoiAsync(email);
                        }
                        else
                        {
                            await DongMotWorkerTrietDeAsync(slot, ct);
                            Log(email, $"[Tự động Product Man] tiến trình {slot} gặp lỗi giữa chừng — đóng trình duyệt cũ để mở tiến trình mới.");
                        }
                        break;
                    }
                    continue;
                }

                if (dangThuLai)
                {
                    var dungThuLaiMoi = false;
                    lock (stChia.Khoa)
                    {
                        stChia.So429CuoiLuot = OrdersBridgeSession.CapNhatBoDem429(kqShop.Loai, stChia.So429CuoiLuot);
                        if (stChia.So429CuoiLuot >= 2)
                        {
                            stChia.DungThuLaiCuoiLuot = true;
                            dungThuLaiMoi = true;
                        }
                    }
                    if (dungThuLaiMoi)
                        Log(email, "[Tự động Product Man] Hai shop thử lại liền vẫn bị 429 — dừng thử lại các shop còn lại để khỏi dồn dập Shopee.");
                    v.ShopConLai.RemoveAll(s => string.Equals(s, mot.ShopLogin, StringComparison.Ordinal) || string.Equals(s, khoaShop, StringComparison.Ordinal));
                    if (!kqShop.VePickerOk)
                    {
                        if (dungPhienXem)
                            await DongTienTrinh1KhiLoiAsync(email);
                        else
                        {
                            await DongMotWorkerTrietDeAsync(slot, ct);
                            Log(email, $"[Tự động Product Man] tiến trình {slot} gặp lỗi giữa chừng — đóng trình duyệt cũ để mở tiến trình mới.");
                        }
                        break;
                    }
                    continue;
                }

                var daThuLaiSauCho = false;
                var boChonVePicker = !kqShop.VePickerOk;
                while (true)
                {
                    OrdersBridgeSession.HanhDongSauLoi hanhDong;
                    var lanChoHien = 0;
                    List<string>? tenDung = null;
                    Task? congCho = null;
                    TaskCompletionSource? tcsCho = null;
                    var laNguoiMoCong = false;
                    lock (stChia.Khoa)
                    {
                        var so429Truoc = stChia.So429LienTiep;
                        hanhDong = OrdersBridgeSession.QuyetDinhSauLoaiLoi(kqShop.Loai, so429Truoc, stChia.SoLanCho429, daThuLaiSauCho);
                        if (hanhDong == OrdersBridgeSession.HanhDongSauLoi.ChoRoiThuLai)
                        {
                            if (stChia.CongChoNguoi429 is { IsCompleted: false } congDangCho)
                            {
                                congCho = congDangCho;
                                laNguoiMoCong = false;
                                lanChoHien = stChia.SoLanCho429;
                            }
                            else if (stChia.SoLanCho429 < SoLanChoRateLimitChiaShopToiDa)
                            {
                                stChia.SoLanCho429++;
                                lanChoHien = stChia.SoLanCho429;
                                tcsCho = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                                stChia.CongChoNguoi429 = tcsCho.Task;
                                congCho = tcsCho.Task;
                                laNguoiMoCong = true;
                            }
                            else
                            {
                                hanhDong = OrdersBridgeSession.HanhDongSauLoi.DungCaLuot;
                            }
                        }
                        if (hanhDong == OrdersBridgeSession.HanhDongSauLoi.DungCaLuot)
                        {
                            lanChoHien = stChia.SoLanCho429;
                            tenDung = stChia.Ten429LienTiep.Append(shop.ShopName ?? khoaShop).ToList();
                            stChia.ShopGayDung ??= khoaShop;
                        }
                        else if (hanhDong == OrdersBridgeSession.HanhDongSauLoi.ThuLaiCuoiLuot)
                        {
                            if (stChia.KhoaHoanCuoiLuot.Add(khoaShop))
                            {
                                stChia.HoanCuoiLuot.Add(shop);
                                stChia.LoaiHoanCuoiLuot[khoaShop] = kqShop.Loai ?? "forbidden";
                            }
                            stChia.So429LienTiep = OrdersBridgeSession.CapNhatBoDem429(kqShop.Loai, so429Truoc);
                            if (kqShop.Loai == "rate-limit") stChia.Ten429LienTiep.Add(shop.ShopName ?? khoaShop);
                            else if (kqShop.Loai != "forbidden") stChia.Ten429LienTiep.Clear();
                        }
                        else if (hanhDong == OrdersBridgeSession.HanhDongSauLoi.DiTiep)
                        {
                            stChia.So429LienTiep = OrdersBridgeSession.CapNhatBoDem429(kqShop.Loai, so429Truoc);
                            if (kqShop.Loai != "forbidden") stChia.Ten429LienTiep.Clear();
                        }
                    }

                    if (hanhDong == OrdersBridgeSession.HanhDongSauLoi.DungCaLuot)
                    {
                        var lyDo429 = kqShop.Loai == "rate-limit"
                            ? OrdersBridgeSession.LyDoDungRateLimitLienTiep(tenDung ?? [shop.ShopName ?? khoaShop], lanChoHien)
                            : (kqShop.DungCaLuot ?? mot.TomTat);
                        lock (stChia.Khoa) stChia.ShopGayDung ??= khoaShop;
                        DatDungTienTrinh(SuyLoaiDung(kqShop.Loai, lyDo429), lyDo429);
                        return KetCucViecTienTrinh.DungCaLuot;
                    }
                    if (hanhDong == OrdersBridgeSession.HanhDongSauLoi.ThuLaiCuoiLuot)
                    {
                        if (kqShop.Loai == "rate-limit")
                            Log(email, $"[Tự động Product Man] {shop.ShopName}: Shopee từ chối riêng shop này (429) — hoãn thử lại cuối lượt, không chờ nguội.");
                        else
                            Log(email, $"[Tự động Product Man] {shop.ShopName}: Shopee chặn 403 — hoãn thử lại cuối lượt.");
                        v.ShopConLai.RemoveAll(s => string.Equals(s, mot.ShopLogin, StringComparison.Ordinal) || string.Equals(s, khoaShop, StringComparison.Ordinal));
                        break;
                    }
                    if (hanhDong == OrdersBridgeSession.HanhDongSauLoi.DiTiep)
                    {
                        if (mot.Ok)
                            v.ShopConLai.RemoveAll(s => string.Equals(s, mot.ShopLogin, StringComparison.Ordinal) || string.Equals(s, khoaShop, StringComparison.Ordinal));
                        break;
                    }

                    var phutCho = Math.Max(1, (int)Math.Round(OrdersBridgeSession.ChoSauRateLimit.TotalMinutes));
                    if (laNguoiMoCong)
                    {
                        Log(email, $"[Tự động Product Man] {shop.ShopName}: chờ nguội {phutCho} phút sau 429 rồi thử lại (lần chờ {lanChoHien}/{SoLanChoRateLimitChiaShopToiDa}).");
                        try
                        {
                            await ChoNguoiChiaShopAsync(slot, "Chờ nguội 429", $"Chờ {phutCho} phút sau 429 (lần {lanChoHien}/{SoLanChoRateLimitChiaShopToiDa})…", OrdersBridgeSession.ChoSauRateLimit, ct);
                        }
                        finally
                        {
                            tcsCho!.TrySetResult();
                        }
                    }
                    else
                    {
                        Log(email, $"[Tự động Product Man] {shop.ShopName}: chờ chung đợt nguội 429 đang diễn ra (lần chờ {lanChoHien}/{SoLanChoRateLimitChiaShopToiDa}).");
                        CapNhatSlotTienDo(slot, "Chờ nguội 429", "—", $"Đợi hết đợt chờ nguội 429 đang diễn ra (lần {lanChoHien}/{SoLanChoRateLimitChiaShopToiDa})…");
                        await congCho!.WaitAsync(ct);
                    }

                    if (boChonVePicker)
                    {
                        if (dungPhienXem)
                        {
                            await DongTienTrinh1KhiLoiAsync(email, ct);
                            var mo1 = await DamBaoTienTrinh1MoAsync(accountId, email, viec, boQuaChuanBiThat, ct);
                            if (!mo1.Ok)
                            {
                                if (mo1.Captcha || LaDungCaLuotTheoLoai(null, mo1.Loi))
                                {
                                    lock (stChia.Khoa) stChia.ShopGayDung ??= khoaShop;
                                    DatDungTienTrinh(mo1.Captcha ? "captcha" : SuyLoaiDung(null, mo1.Loi), mo1.Loi ?? "Rơi vào trang verify/captcha.");
                                    return KetCucViecTienTrinh.DungCaLuot;
                                }
                                await DongTienTrinh1KhiLoiAsync(email, ct);
                                if (TamNgatSlot1NeuConSlotKhac(email, mo1.Loi ?? "Không mở lại được tiến trình 1."))
                                    return KetCucViecTienTrinh.LoiGiaoLai;
                                lock (stChia.Khoa) stChia.ShopGayDung ??= khoaShop;
                                DatDungTienTrinh(SuyLoaiDung(null, mo1.Loi), mo1.Loi ?? "Không mở lại được tiến trình 1.");
                                return KetCucViecTienTrinh.DungCaLuot;
                            }
                            phien = _phienTienTrinh1!;
                            khoa = _khoaTienTrinh1 ?? khoa;
                        }
                        else
                        {
                            await DongMotWorkerTrietDeAsync(slot, ct);
                            phien = PhienWorker(accountId, slot, email);
                            khoa = LayKhoaDieuKhienSlot(slot, batBuocMoi: true);
                            if (!boQuaChuanBiThat)
                            {
                                await _khoaKhoiDongWorker.WaitAsync(ct);
                                try
                                {
                                    CapNhatSlotTienDo(slot, "Đang vào picker", "—", "Mở lại trình duyệt sau 429…");
                                    var (dsMoiLai, errLai, capLai) = await phien.ChuanBiVaDocShopQuanLySpAsync(login, khoa, viec == ViecQuanLySp.XoaNhap, ct);
                                    if (capLai)
                                    {
                                        lock (stChia.Khoa) stChia.ShopGayDung ??= khoaShop;
                                        DatDungTienTrinh("captcha", errLai ?? "Rơi vào trang verify/captcha.");
                                        return KetCucViecTienTrinh.DungCaLuot;
                                    }
                                    if (errLai is not null)
                                    {
                                        if (LaDungCaLuotTheoLoai(null, errLai))
                                        {
                                            lock (stChia.Khoa) stChia.ShopGayDung ??= khoaShop;
                                            DatDungTienTrinh(SuyLoaiDung(null, errLai), errLai);
                                            return KetCucViecTienTrinh.DungCaLuot;
                                        }
                                        await DongMotWorkerTrietDeAsync(slot, ct);
                                        GhiNhanLoiChuanBi(slot, email);
                                        return KetCucViecTienTrinh.LoiGiaoLai;
                                    }
                                    if (_trangThaiChiaShopLuot is { DanhSachDayDu: false } stPickerLai && dsMoiLai.Count > 0)
                                        GopShopBoSungChiaShop(stPickerLai, dsMoiLai, phien.DanhSachShopDayDu);
                                    DatLaiLoiChuanBi(slot);
                                }
                                finally
                                {
                                    _khoaKhoiDongWorker.Release();
                                }
                            }
                            lock (_khoaWorker) _workerDaVaoPicker.Add(slot);
                        }
                    }

                    if (_uploadPlanLuot is not null)
                    {
                        try { _tienDoTuDong?.Invoke(AutoUploadTienDoTin.DangShop(shop.ShopName ?? "", khoaShop, formId)); } catch { /* phụ */ }
                    }
                    lock (_khoaWorker) canHan = !_phienDaNhanLenhSellerApp.Contains(slot);
                    daNhanLenhShopNay = false;
                    try
                    {
                        if (ThanMotShopTrenPhien is { } thanGiaLai)
                        {
                            kqShop = await thanGiaLai(
                                phien, shop, viec, khoa,
                                viec == ViecQuanLySp.UploadSp ? _uploadPipelineLuot : null,
                                baoTienDoShop, baoXacMinh, canHan, ct);
                        }
                        else
                        {
                            kqShop = await phien.ChayMotShopTrenPhienDangMoAsync(
                                shop, viec, khoa,
                                uploadPipeline: viec == ViecQuanLySp.UploadSp ? _uploadPipelineLuot : null,
                                tienDo: baoTienDoShop,
                                khiXacMinhShop: baoXacMinh,
                                canHanNhanLenh: canHan,
                                ct: ct);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        if (_uploadPlanLuot is not null)
                        {
                            try { _tienDoTuDong?.Invoke(AutoUploadTienDoTin.XongShop(false, shop.ShopName ?? "", khoaShop, formId, ex.Message)); } catch { /* phụ */ }
                        }
                        throw;
                    }
                    if (kqShop.Mot.Ok || daNhanLenhShopNay)
                        lock (_khoaWorker) _phienDaNhanLenhSellerApp.Add(slot);
                    mot = GanTienToThuLai(kqShop.Mot);
                    daThuLaiSauCho = true;
                    boChonVePicker = !kqShop.VePickerOk;
                    baoShop(mot);
                    lock (_khoaWorker) _loaiLoiLanTheoSlot[slot] = kqShop.Loai;
                    if (kqShop.Captcha || kqShop.Loai == "captcha")
                    {
                        lock (stChia.Khoa) stChia.ShopGayDung ??= khoaShop;
                        DatDungTienTrinh("captcha", kqShop.DungCaLuot ?? mot.TomTat);
                        return KetCucViecTienTrinh.DungCaLuot;
                    }
                    if (kqShop.DungCaLuot is not null || LaDungCaLuotTheoLoai(kqShop.Loai, mot.TomTat))
                    {
                        lock (stChia.Khoa) stChia.ShopGayDung ??= khoaShop;
                        DatDungTienTrinh(SuyLoaiDung(kqShop.Loai, kqShop.DungCaLuot ?? mot.TomTat), kqShop.DungCaLuot ?? mot.TomTat);
                        return KetCucViecTienTrinh.DungCaLuot;
                    }
                }
                if (boChonVePicker || v.ShopConLai.Contains(mot.ShopLogin, StringComparer.Ordinal))
                {
                    if (dungPhienXem)
                    {
                        await DongTienTrinh1KhiLoiAsync(email);
                    }
                    else
                    {
                        await DongMotWorkerTrietDeAsync(slot, ct);
                        Log(email, $"[Tự động Product Man] tiến trình {slot} gặp lỗi giữa chừng — đóng trình duyệt cũ để mở tiến trình mới.");
                    }
                    break;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            if (!dungPhienXem)
            {
                await DongMotWorkerTrietDeAsync(slot, ct);
                GhiNhanLoiChuanBi(slot, email);
            }
            return KetCucViecTienTrinh.LoiGiaoLai;
        }

        return v.ShopConLai.Count == 0 ? KetCucViecTienTrinh.Xong : KetCucViecTienTrinh.LoiGiaoLai;
    }

    private void KhoiTaoXepHangVaoShop(IReadOnlyList<int> slotsHoatDong, int soLo)
    {
        var bang = new Dictionary<int, (Task? DoiTruoc, TaskCompletionSource CuaMinh)>();
        Task? truoc = null;
        var dem = Math.Min(slotsHoatDong.Count, soLo);
        for (var i = 0; i < dem; i++)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bang[slotsHoatDong[i]] = (truoc, tcs);
            truoc = tcs.Task;
        }
        lock (_khoaXepHangVaoShop) _xepHangVaoShopDau = bang;
    }

    private (Task? DoiTruoc, TaskCompletionSource? CuaMinh) LayTinHieuXepHangVaoShop(int slot)
    {
        lock (_khoaXepHangVaoShop)
        {
            if (_xepHangVaoShopDau is null || !_xepHangVaoShopDau.Remove(slot, out var cap))
                return (null, null);
            return cap;
        }
    }

    private void MoTinHieuXepHangVaoShop(int slot)
    {
        var (_, tcs) = LayTinHieuXepHangVaoShop(slot);
        tcs?.TrySetResult();
    }

    private void DonXepHangVaoShop()
    {
        Dictionary<int, (Task? DoiTruoc, TaskCompletionSource CuaMinh)>? bang;
        lock (_khoaXepHangVaoShop)
        {
            bang = _xepHangVaoShopDau;
            _xepHangVaoShopDau = null;
        }
        if (bang is null) return;
        foreach (var cap in bang.Values)
            cap.CuaMinh.TrySetResult();
    }

    private string LayKhoaDieuKhienSlot(int slot, bool batBuocMoi)
    {
        if (slot == 1)
        {
            if (batBuocMoi || string.IsNullOrEmpty(_khoaTienTrinh1))
                _khoaTienTrinh1 = OrdersBridgeSession.SinhKhoaDieuKhien();
            return _khoaTienTrinh1!;
        }
        lock (_khoaWorker)
        {
            if (!batBuocMoi && _khoaDieuKhienWorker.TryGetValue(slot, out var cu) && !string.IsNullOrEmpty(cu))
                return cu;
            var k = OrdersBridgeSession.SinhKhoaDieuKhien();
            _khoaDieuKhienWorker[slot] = k;
            return k;
        }
    }

    private async Task<KetCucViecTienTrinh> GanVideoTrenPhienDangMoAsync(
        long accountId, string email, int slot, ViecHangDoi v,
        IReadOnlyList<ShopListItem> shopsViec,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? itemIds,
        OrdersBridgeSession phien, OrdersLoginParams login, string khoa,
        bool dungPhienXem, bool workerVuaMoLai,
        Dictionary<string, int> spXongShop,
        Action khiXongMotSpNhom,
        Action<KetQuaQuanLySpMotShop> baoShop,
        Action<TienDoQuanLySp> baoTienDo,
        Action<ShopListItem, string, string?> baoXacMinh,
        Action khiDaGuiLenhGanVideo,
        CancellationToken ct)
    {
        var boQuaChuanBiThat = ThanGanVideoTrenPhien is not null || ThanDemSpMotShopTienTrinh is not null || ThanChuanBiTienTrinh is not null;
        var (taskDoiSlotTruoc, tcsXepHangCuaMinh) = LayTinHieuXepHangVaoShop(slot);
        var daXuLyTinHieuXepHang = false;
        try
        {
            if (!dungPhienXem)
            {
                var daPicker = false;
                lock (_khoaWorker) daPicker = _workerDaVaoPicker.Contains(slot);
                if (!phien.KenhConSong)
                {
                    try { await phien.ChoKenhSongLaiAsync(ct); } catch (OperationCanceledException) { throw; } catch { /* kiểm lại bên dưới */ }
                }
                if (!daPicker || workerVuaMoLai || !phien.KenhConSong)
                {
                    if (!boQuaChuanBiThat)
                    {
                        var tenHien = shopsViec.FirstOrDefault()?.ShopName ?? _tenShopDangGan ?? "—";
                        if (_khoaKhoiDongWorker.CurrentCount == 0)
                            CapNhatSlotTienDo(slot, "Đợi khởi động", tenHien, "Đợi tiến trình trước mở trình duyệt xong…");
                        await _khoaKhoiDongWorker.WaitAsync(ct);
                        try
                        {
                            CapNhatSlotTienDo(slot, "Đang vào picker", tenHien, "Khởi động cửa sổ trình duyệt…");
                            var (_, err, cap) = await phien.ChuanBiVaDocShopQuanLySpAsync(login, khoa, false, ct);
                            if (cap)
                            {
                                DatDungTienTrinh("captcha", err ?? "Rơi vào trang verify/captcha.");
                                return KetCucViecTienTrinh.DungCaLuot;
                            }
                            if (err is not null)
                            {
                                if (LaDungCaLuotTheoLoai(null, err))
                                {
                                    DatDungTienTrinh(SuyLoaiDung(null, err), err);
                                    return KetCucViecTienTrinh.DungCaLuot;
                                }
                                await DongMotWorkerTrietDeAsync(slot, ct);
                                GhiNhanLoiChuanBi(slot, email);
                                return KetCucViecTienTrinh.LoiGiaoLai;
                            }
                            DatLaiLoiChuanBi(slot);
                        }
                        finally
                        {
                            _khoaKhoiDongWorker.Release();
                        }
                    }
                    lock (_khoaWorker) _workerDaVaoPicker.Add(slot);
                }
            }
            else if (!phien.KenhConSong && !boQuaChuanBiThat)
            {
                try { if (!await phien.ChoKenhSongLaiAsync(ct)) { /* mở lại */ } }
                catch (OperationCanceledException) { throw; }
                catch { /* mở lại */ }
                if (!phien.KenhConSong)
                {
                    var moLai = await ThuMoLaiTienTrinh1Async(accountId, email, ct);
                    if (!moLai.Ok)
                    {
                        if (moLai.Captcha || LaDungCaLuotTheoLoai(null, moLai.Loi))
                        {
                            DatDungTienTrinh(moLai.Captcha ? "captcha" : SuyLoaiDung(null, moLai.Loi), moLai.Loi ?? "Rơi vào trang verify/captcha.");
                            return KetCucViecTienTrinh.DungCaLuot;
                        }
                        await DongTienTrinh1KhiLoiAsync(email, ct);
                        if (TamNgatSlot1NeuConSlotKhac(email, moLai.Loi ?? "Không mở lại được tiến trình 1."))
                            return KetCucViecTienTrinh.LoiGiaoLai;
                        DatDungTienTrinh(SuyLoaiDung(null, moLai.Loi), moLai.Loi ?? "Không mở lại được tiến trình 1.");
                        return KetCucViecTienTrinh.DungCaLuot;
                    }
                    phien = _phienTienTrinh1!;
                    khoa = _khoaTienTrinh1 ?? khoa;
                }
            }

            foreach (var shop in shopsViec)
            {
                var khoaShop = OrdersBridgeSession.KhoaShop(shop);
                IReadOnlyList<string>? ids = null;
                itemIds?.TryGetValue(khoaShop, out ids);
                bool canHan;
                lock (_khoaWorker) canHan = !_phienDaNhanLenhSellerApp.Contains(slot);
                var daNhanLenhShopNay = false;
                Action<TienDoQuanLySp> baoTienDoGan = td =>
                {
                    daNhanLenhShopNay = true;
                    baoTienDo(td);
                    GhiNhanSpDangGanTuTienDo(khoaShop, slot, td.Text, ids?.Count);
                };
                var canDieuTietVaoShop = !boQuaChuanBiThat || ChoGianCachVaoShopVideoChoTest is not null;
                var khoaVao = _khoaVaoShopVideo;
                var giuKhoaVao = 0;
                var daBatHenNha = 0;
                void NhaKhoaVaoMotLan()
                {
                    if (Interlocked.Exchange(ref giuKhoaVao, 0) == 1)
                        khoaVao.Release();
                }
                Action khiDaGuiThuc = () =>
                {
                    khiDaGuiLenhGanVideo();
                    if (Volatile.Read(ref giuKhoaVao) == 1 && Interlocked.Exchange(ref daBatHenNha, 1) == 0)
                    {
                        _ = Task.Run(async () =>
                        {
                            try { await ChoGianCachVaoShopAsync(GianCachVaoShopGanVideo, ct).ConfigureAwait(false); }
                            catch { /* huỷ lượt */ }
                            finally { NhaKhoaVaoMotLan(); }
                        }, CancellationToken.None);
                    }
                };
                KetQuaGanVideoMotShop gan;
                try
                {
                    if (canDieuTietVaoShop)
                    {
                        if (slot > 1)
                            CapNhatSlotTienDo(slot, "Đang gắn video", shop.ShopName ?? "—", "Đợi giãn cách vào shop…", phat: false);
                        if (!daXuLyTinHieuXepHang)
                        {
                            daXuLyTinHieuXepHang = true;
                            if (taskDoiSlotTruoc is not null)
                                await taskDoiSlotTruoc.WaitAsync(ct);
                            var taskChoKhoa = khoaVao.WaitAsync(ct);
                            tcsXepHangCuaMinh?.TrySetResult();
                            await taskChoKhoa;
                        }
                        else
                        {
                            await khoaVao.WaitAsync(ct);
                        }
                        Volatile.Write(ref giuKhoaVao, 1);
                    }
                    else if (!daXuLyTinHieuXepHang)
                    {
                        daXuLyTinHieuXepHang = true;
                        tcsXepHangCuaMinh?.TrySetResult();
                    }
                    if (_hangDoiHienTai?.DangNgungRutLoMoi == true)
                    {
                        BaoRoiMotShopTienTrinh(slot, khoaShop, chiaShop: false);
                        return KetCucViecTienTrinh.LoiGiaoLai;
                    }
                    var preplanned = _boDemGanVideoHienTai?.LayKeHoachLo(ids);
                    KhiChuanBiLoPreplannedChoTest?.Invoke(slot, shop, preplanned);
                    if (ThanGanVideoTrenPhien is { } thanGia)
                    {
                        gan = await thanGia(phien, shop, khoa, ids, baoTienDoGan, khiDaGuiThuc, ct);
                    }
                    else
                    {
                        var skipSyncLoNay = _hangDoiHienTai?.DanhDauBatDauGanVaConLoChuaBatDau(v) ?? false;
                        gan = await phien.GanVideoMotShopTrenPhienDangMoAsync(
                            shop, khoa, ids, ct,
                            text => baoTienDoGan(new TienDoQuanLySp(0, 0, shop.ShopName ?? "", text)),
                            khiDaGuiThuc,
                            canHanNhanLenh: canHan,
                            khiXacMinhShop: baoXacMinh,
                            skipSync: skipSyncLoNay,
                            preplanned: preplanned);
                    }
                }
                finally
                {
                    if (Volatile.Read(ref daBatHenNha) == 0 || ct.IsCancellationRequested)
                        NhaKhoaVaoMotLan();
                    // Xoá số tạm trước khi BaoXongNhomSp cộng lô đã chốt — tránh cộng đúp; lô lỗi/huỷ không kẹt số tạm.
                    XoaSpDangGanCuaSlot(khoaShop, slot);
                }
                if (gan.Ok || daNhanLenhShopNay || gan.CoDanhSach)
                {
                    lock (_khoaWorker) _phienDaNhanLenhSellerApp.Add(slot);
                }

                var mot = gan.ThanhMotShop(khoaShop, shop.ShopName ?? "");
                baoShop(mot);
                lock (_khoaWorker) _loaiLoiLanTheoSlot[slot] = gan.Loai;
                if (gan.Captcha || gan.Loai == "captcha")
                {
                    DatDungTienTrinh("captcha", gan.TomTat);
                    return KetCucViecTienTrinh.DungCaLuot;
                }
                if (LaDungCaLuotTheoLoai(gan.Loai, gan.TomTat))
                {
                    DatDungTienTrinh(SuyLoaiDung(gan.Loai, gan.TomTat), gan.TomTat);
                    return KetCucViecTienTrinh.DungCaLuot;
                }

                var nTru = TruSpDaXongKhoiViec(v, khoaShop, gan);
                if (nTru > 0)
                {
                    v.CoTienTrienLanNay = true;
                    lock (spXongShop)
                    {
                        spXongShop.TryGetValue(khoaShop, out var cu);
                        spXongShop[khoaShop] = cu + nTru;
                    }
                    for (var i = 0; i < nTru; i++) khiXongMotSpNhom();
                    BaoXongNhomSp(khoaShop, shop.ShopName, nTru);
                }
                if (gan.LoiSp.Count > 0)
                {
                    var mau = string.Join("; ", gan.LoiSp.Take(3).Select(x =>
                        string.IsNullOrWhiteSpace(x.LyDo) ? x.KhoaSp : $"{x.KhoaSp}: {x.LyDo}"));
                    Log(email, $"[Tự động Product Man] {shop.ShopName} (tiến trình {slot}): {gan.LoiSp.Count} SP lỗi ({mau})");
                }
                var conSpShop = v.SpConLai.Any(s => string.Equals(s.KhoaShop, khoaShop, StringComparison.Ordinal));
                var laTuChoiShop = gan.Loai is "rate-limit" or "forbidden";
                if (conSpShop)
                    GhiNhanLoiShopVideo(khoaShop, gan.Loai, gan.TomTat);
                BaoRoiMotShopTienTrinh(slot, khoaShop, chiaShop: false);
                var canGiaiPhongTrinhDuyet = !gan.VePickerOk
                    || (!boQuaChuanBiThat && !phien.KenhConSong)
                    || (conSpShop && !laTuChoiShop && nTru == 0);
                if (canGiaiPhongTrinhDuyet)
                {
                    if (dungPhienXem)
                    {
                        await DongTienTrinh1KhiLoiAsync(email, ct);
                    }
                    else
                    {
                        await DongMotWorkerTrietDeAsync(slot, ct);
                        Log(email, $"[Tự động Product Man] tiến trình {slot} gặp lỗi phiên/lô 0 SP — đã giải phóng triệt để trình duyệt cũ trước khi mở tiến trình mới.");
                    }
                    if (!boQuaChuanBiThat)
                        await ChoGianCachVaoShopAsync(TimeSpan.FromSeconds(1.5), ct);
                    break;
                }
                if (conSpShop && !laTuChoiShop)
                {
                    Log(email, $"[Tự động Product Man] tiến trình {slot} vẫn khoẻ (đã gắn {nTru} SP, về picker êm) — giữ trình duyệt và giao lại phần SP lỗi còn lại.");
                    break;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            if (dungPhienXem)
            {
                await DongTienTrinh1KhiLoiAsync(email, ct);
                GhiNhanLoiChuanBi(1, email);
            }
            else
            {
                await DongMotWorkerTrietDeAsync(slot, ct);
                GhiNhanLoiChuanBi(slot, email);
            }
            return KetCucViecTienTrinh.LoiGiaoLai;
        }
        finally
        {
            tcsXepHangCuaMinh?.TrySetResult();
        }

        return v.SpConLai.Count == 0 ? KetCucViecTienTrinh.Xong : KetCucViecTienTrinh.LoiGiaoLai;
    }

    /// <summary>Chỉ trừ SP đã gắn hoặc bỏ qua vì đã có video. Thiếu danh sách / lỗi / unverified / không đọc được: giao lại (xoay xuống cuối lô).</summary>
    private static int TruSpDaXongKhoiViec(ViecHangDoi v, string khoaShop, KetQuaGanVideoMotShop gan)
    {
        var xong = gan.DaGan.Select(x => x.KhoaSp)
            .Concat(gan.BoQua.Where(x => x.LaDaCoVideo).Select(x => x.KhoaSp))
            .ToHashSet(StringComparer.Ordinal);
        var tru = v.SpConLai.Where(s => string.Equals(s.KhoaShop, khoaShop, StringComparison.Ordinal) && xong.Contains(s.KhoaSp)).ToList();
        foreach (var sp in tru) v.SpConLai.Remove(sp);

        var loiHoacChuaXong = gan.LoiSp.Select(x => x.KhoaSp)
            .Concat(gan.ChuaXacMinhSp.Select(x => x.KhoaSp))
            .Concat(gan.BoQua.Where(x => !x.LaDaCoVideo).Select(x => x.KhoaSp))
            .ToHashSet(StringComparer.Ordinal);
        if (loiHoacChuaXong.Count > 0)
        {
            var chuaLam = new List<SpCanGan>();
            var duaXuongCuoi = new List<SpCanGan>();
            var viTri = new List<int>();
            for (var i = 0; i < v.SpConLai.Count; i++)
            {
                var sp = v.SpConLai[i];
                if (!string.Equals(sp.KhoaShop, khoaShop, StringComparison.Ordinal)) continue;
                viTri.Add(i);
                if (loiHoacChuaXong.Contains(sp.KhoaSp)) duaXuongCuoi.Add(sp);
                else chuaLam.Add(sp);
            }
            if (duaXuongCuoi.Count > 0 && chuaLam.Count > 0)
            {
                var idx = 0;
                foreach (var sp in chuaLam) v.SpConLai[viTri[idx++]] = sp;
                foreach (var sp in duaXuongCuoi) v.SpConLai[viTri[idx++]] = sp;
            }
        }
        return tru.Count;
    }

    private void ChuanBiPipelineUploadLuot(long accountId)
    {
        if (_uploadPlanLuot is not { } plan || _uploadRunnerLuot is not { } runner) return;
        var spShopIds = new ConcurrentDictionary<string, string>(_svc.Results.DocSpShopIdTheoTaiKhoan(accountId), StringComparer.Ordinal);
        _uploadSpShopIdsLuot = spShopIds;
        var tempTplRoot = Path.Combine(
            string.IsNullOrWhiteSpace(runner.ExportDirectory) ? Path.GetTempPath() : runner.ExportDirectory,
            ".auto-upload-tpl",
            $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");
        _uploadTplRootLuot = tempTplRoot;

        AutoUploadShopTarget? KhopShop(ShopListItem picker, string? liveVerifiedId = null)
        {
            var k = OrdersBridgeSession.KhoaShop(picker);
            string? verifiedId = null;
            if (!string.IsNullOrWhiteSpace(liveVerifiedId))
            {
                verifiedId = liveVerifiedId.Trim();
                if (!string.IsNullOrWhiteSpace(k)) spShopIds[k] = verifiedId;
            }
            else if (!string.IsNullOrWhiteSpace(k))
            {
                spShopIds.TryGetValue(k, out verifiedId);
            }
            return MatchAutoUploadShopTarget(plan.Shops, picker, verifiedId);
        }

        _uploadPipelineLuot = new AutoUploadShopPipeline(
            CategoryName: plan.CategoryName,
            TempTemplateRootDir: tempTplRoot,
            MatchSelectedShop: s => KhopShop(s) is not null,
            ExportForShopAsync: async (picker, tplPath, verifiedIdStr, onProg, shopCt) =>
            {
                var target = KhopShop(picker, verifiedIdStr);
                if (target is null)
                    return new AutoUploadExportOutcome(false, Array.Empty<string>(), $"Không tìm thấy cấu hình của shop {picker.ShopName} trong danh sách đã chọn.");
                long? verifiedShopId = long.TryParse(verifiedIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sid) && sid > 0
                    ? sid
                    : null;
                await _khoaXuatUpload.WaitAsync(shopCt).ConfigureAwait(false);
                try
                {
                    var expRes = await runner.ExportShopAsync(target, tplPath, verifiedShopId, onProg, shopCt).ConfigureAwait(false);
                    return new AutoUploadExportOutcome(expRes.Ok, expRes.Files, expRes.Summary, expRes.NothingToUpload);
                }
                finally { _khoaXuatUpload.Release(); }
            },
            OnShopUploaded: picker =>
            {
                if (KhopShop(picker) is { } target)
                    runner.MarkShopUploaded(target.AccountFormId);
            });
    }

    private void DonPipelineUploadLuot()
    {
        _uploadPipelineLuot = null;
        _uploadSpShopIdsLuot = null;
        var root = _uploadTplRootLuot;
        _uploadTplRootLuot = null;
        if (string.IsNullOrWhiteSpace(root)) return;
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { /* dọn tạm best-effort */ }
    }

    private static bool LaDungCaLuot(KetQuaQuanLySp kq)
    {
        if (kq.LyDoDung is null) return false;
        var s = kq.LyDoDung + " " + (kq.Loi ?? "");
        return s.Contains("captcha", StringComparison.OrdinalIgnoreCase)
            || s.Contains("đăng nhập", StringComparison.OrdinalIgnoreCase)
            || s.Contains("no-app", StringComparison.OrdinalIgnoreCase)
            || s.Contains("no-ext", StringComparison.OrdinalIgnoreCase)
            || kq.Shops.Any(x => x.Loai is "captcha" or "login" or "no-app" or "hub" or "no-ext");
    }

    private (OrdersBridgeSession? Phien, string? HoSo, LanCauNoi? Lan, Process? ProcCu, bool HetWorker) ThaoWorkerKhoiSo(int slot)
    {
        OrdersBridgeSession? phien;
        string? hoSo;
        LanCauNoi? lan;
        var hetWorker = false;
        lock (_khoaWorker)
        {
            _workerPhien.TryGetValue(slot, out phien);
            _workerHoSo.TryGetValue(slot, out hoSo);
            _workerLan.TryGetValue(slot, out lan);
            _workerPhien.Remove(slot);
            _workerHoSo.Remove(slot);
            _workerLan.Remove(slot);
            _khoaDieuKhienWorker.Remove(slot);
            _workerDaVaoPicker.Remove(slot);
            _phienDaNhanLenhSellerApp.Remove(slot);
            if (_workerPhien.Count == 0 && _workerHoSo.Count == 0)
            {
                _workerAccountId = null;
                hetWorker = true;
            }
        }
        Process? procCu = null;
        try { procCu = phien?.Process; } catch { /* bỏ qua */ }
        return (phien, hoSo, lan, procCu, hetWorker);
    }

    private async Task DongMotWorkerTrietDeAsync(int slot, CancellationToken ct = default)
    {
        _ = ct;
        var (phien, hoSo, lan, procCu, hetWorker) = ThaoWorkerKhoiSo(slot);
        var dungSeamTest = DongTrinhDuyetCuaPhien is not null || GiaiPhongHoSoXemCuaHost is not null;
        try
        {
            if (phien is not null)
            {
                if (DongTrinhDuyetCuaPhien is { } thay) thay(phien);
                else phien.DongTrinhDuyetTrietDe();
                try { phien.Dispose(); } catch { /* bỏ qua */ }
            }
            else if (!string.IsNullOrWhiteSpace(hoSo))
            {
                if (GiaiPhongHoSoXemCuaHost is { } thay) thay(hoSo!);
                else OrdersBridgeSession.GiaiPhongTrietDeHoSoTheoLan(hoSo!, lan ?? LanCauNoi.XemWorker(slot), null);
            }
            if (!dungSeamTest && !string.IsNullOrWhiteSpace(hoSo))
            {
                using var ctsCho = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var daThoat = await ChoBraveThoatAsync(ctsCho.Token, hoSo, procCu, kiemCuaSoXem: false);
                if (!daThoat)
                    Log(null, $"[Tự động Product Man] tiến trình {slot} chưa thấy giải phóng hết dấu khoá hồ sơ sau 5s.");
            }
        }
        catch { /* bỏ qua */ }
        if (hetWorker) BaoCoDoiCuaSo();
    }

    /// <summary>Đóng một worker (Brave chết / hồ sơ hỏng) để lần giao sau mở lại cùng slot.</summary>
    private void DongMotWorker(int slot)
    {
        var (phien, hoSo, lan, _, hetWorker) = ThaoWorkerKhoiSo(slot);
        try
        {
            if (phien is not null)
            {
                if (DongTrinhDuyetCuaPhien is { } thay) thay(phien);
                else phien.DongTrinhDuyetTrietDe();
                try { phien.Dispose(); } catch { /* bỏ qua */ }
            }
            else if (!string.IsNullOrWhiteSpace(hoSo))
            {
                if (GiaiPhongHoSoXemCuaHost is { } thay) thay(hoSo!);
                else OrdersBridgeSession.GiaiPhongTrietDeHoSoTheoLan(hoSo!, lan ?? LanCauNoi.XemWorker(slot), null);
            }
        }
        catch { /* bỏ qua */ }
        if (hetWorker) BaoCoDoiCuaSo();
    }

    /// <summary>Đóng mọi worker của lượt (Dừng / hết lượt / thoát). Từng hồ sơ một, không dùng dấu giết chung của làn Xem.</summary>
    internal void DongMoiWorkerTienTrinh()
    {
        List<(int Slot, OrdersBridgeSession? Phien, string? HoSo, LanCauNoi? Lan)> ds;
        bool coDong;
        lock (_khoaWorker)
        {
            ds = _workerPhien.Keys.Union(_workerHoSo.Keys).Distinct()
                .Select(s => (
                    s,
                    _workerPhien.TryGetValue(s, out var p) ? p : null,
                    _workerHoSo.TryGetValue(s, out var h) ? h : null,
                    _workerLan.TryGetValue(s, out var l) ? l : null))
                .ToList();
            coDong = ds.Count > 0 || _workerAccountId is not null;
            _workerAccountId = null;
            _workerPhien.Clear();
            _workerHoSo.Clear();
            _workerLan.Clear();
            _khoaDieuKhienWorker.Clear();
            _workerDaVaoPicker.Clear();
            _phienDaNhanLenhSellerApp.Clear();
        }
        foreach (var (slot, phien, hoSo, lan) in ds)
        {
            try
            {
                if (phien is not null)
                {
                    if (DongTrinhDuyetCuaPhien is { } thay) thay(phien);
                    else phien.DongTrinhDuyetTrietDe();
                    try { phien.Dispose(); } catch { /* bỏ qua */ }
                }
                else if (!string.IsNullOrWhiteSpace(hoSo))
                {
                    if (GiaiPhongHoSoXemCuaHost is { } thay) thay(hoSo!);
                    else OrdersBridgeSession.GiaiPhongTrietDeHoSoTheoLan(hoSo!, lan ?? LanCauNoi.XemWorker(slot), null);
                }
            }
            catch { /* bỏ qua */ }
        }
        if (coDong) BaoCoDoiCuaSo();
        KetThucPhienProxyGanVideoNeuKhongConCuaSo();
    }

    private void KhoiTaoTienDoLuot(bool chiaShop, int tongSp, IReadOnlyList<ShopListItem> shops, IReadOnlyList<SpCanGan> dsSp)
    {
        lock (_khoaTienDoLuot)
        {
            _chiaShopLuot = chiaShop;
            _tongSpLuot = tongSp;
            _soSpXongLuot = 0;
            _soShopXongLuot = 0;
            _soShopLuot = shops.Count;
            _spTongLuot.Clear();
            _spXongLuot.Clear();
            _spDangGanTheoSlot.Clear();
            _slotTheoShop.Clear();
            foreach (var g in dsSp.GroupBy(s => s.KhoaShop, StringComparer.Ordinal))
                _spTongLuot[g.Key] = g.Count();
        }
    }

    private void BaoTienDoLuot()
    {
        string chu;
        lock (_khoaTienDoLuot)
        {
            var n = Math.Clamp(_soTienTrinhLuot, 1, ChiaViecTienTrinh.TranTienTrinh);
            if (_chiaShopLuot)
                chu = $"{n} tiến trình · xong {_soShopXongLuot}/{_soShopLuot} shop";
            else if (_soTabMoiShopLuot is int kTab)
            {
                var moTa = kTab > 1 ? $"{n} profile × {kTab} tab" : $"{n} tiến trình";
                var soSpXong = _soSpXongLuot + TongSpDangGanLuot_NoLock();
                if (_tongSpLuot > 0 && soSpXong > _tongSpLuot) soSpXong = _tongSpLuot;
                if (n == 1 && !string.IsNullOrEmpty(_khoaShopDangGan))
                {
                    var tenShop = string.IsNullOrWhiteSpace(_tenShopDangGan) ? "" : _tenShopDangGan + " · ";
                    _spXongLuot.TryGetValue(_khoaShopDangGan, out var aShop);
                    aShop += TongSpDangGanCuaShop_NoLock(_khoaShopDangGan);
                    var tShop = _spShopDangGan;
                    if (_spTongLuot.TryGetValue(_khoaShopDangGan, out var t) && t > 0) tShop = t;
                    if (tShop > 0 && aShop > tShop) aShop = tShop;
                    chu = $"{moTa} · {tenShop}gắn xong {aShop}/{tShop} SP · cả lượt {soSpXong}/{_tongSpLuot} SP";
                }
                else
                {
                    chu = $"{moTa} · xong {_soShopXongLuot}/{_soShopLuot} shop · cả lượt {soSpXong}/{_tongSpLuot} SP";
                }
            }
            else
            {
                var tenShop = string.IsNullOrWhiteSpace(_tenShopDangGan) ? "" : _tenShopDangGan + " · ";
                int aShop = 0, tShop = _spShopDangGan;
                if (!string.IsNullOrEmpty(_khoaShopDangGan))
                {
                    _spXongLuot.TryGetValue(_khoaShopDangGan, out aShop);
                    aShop += TongSpDangGanCuaShop_NoLock(_khoaShopDangGan);
                    if (_spTongLuot.TryGetValue(_khoaShopDangGan, out var t) && t > 0) tShop = t;
                    if (tShop > 0 && aShop > tShop) aShop = tShop;
                }
                var soSpXong = _soSpXongLuot + TongSpDangGanLuot_NoLock();
                if (_tongSpLuot > 0 && soSpXong > _tongSpLuot) soSpXong = _tongSpLuot;
                chu = $"{n} tiến trình · {tenShop}gắn xong {aShop}/{tShop} SP · cả lượt {soSpXong}/{_tongSpLuot} SP";
            }
        }
        BaoCauTienDo(chu);
    }

    private static IEnumerable<string> KhoaShopCuaViec(ViecHangDoi v, bool chiaShop)
        => chiaShop
            ? v.ShopConLai
            : v.SpConLai.Select(s => s.KhoaShop).Distinct(StringComparer.Ordinal);

    private void BaoBatDauViecTienTrinh(int slot, ViecHangDoi v, IReadOnlyList<ShopListItem> shops)
    {
        var chiaShop = _chiaShopLuot;
        // Chia shop: một việc = một shop, giao việc là vào shop đó.
        // Gắn video: không đánh mọi shop trong phần. Chỉ shop tiến trình thật sự vào (nhịp mở shop / thân giả vào shop đầu).
        if (chiaShop)
        {
            foreach (var khoa in KhoaShopCuaViec(v, true).ToList())
            {
                var ten = shops.FirstOrDefault(s => string.Equals(OrdersBridgeSession.KhoaShop(s), khoa, StringComparison.Ordinal))?.ShopName ?? khoa;
                CapNhatSlotTienDo(slot, "Đang chạy", ten, "Đang mở shop…", phat: false);
                BaoVaoShopTienTrinh(slot, khoa, ten, chiaShop: true);
            }
        }
        else if (ThanWorkerTienTrinh is not null)
        {
            var khoa = v.SpConLai.Select(s => s.KhoaShop).FirstOrDefault();
            if (!string.IsNullOrEmpty(khoa))
            {
                var ten = v.SpConLai.First(s => string.Equals(s.KhoaShop, khoa, StringComparison.Ordinal)).TenShop;
                CapNhatSlotTienDo(slot, "Đang gắn video", ten, $"Đang gắn {v.SpConLai.Count} SP", phat: false);
                BaoVaoShopTienTrinh(slot, khoa, ten, chiaShop: false);
            }
        }
        else
        {
            var ten = v.SpConLai.Select(s => s.TenShop).FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? _tenShopDangGan ?? "—";
            CapNhatSlotTienDo(slot, "Đang gắn video", ten, $"Chuẩn bị gắn {v.SpConLai.Count} SP", phat: false);
        }
        BaoTienDoLuot();
    }

    private void DanhDauTienDoTienTrinh(int slot, TienDoQuanLySp p)
    {
        var ten = p.ShopName ?? "";
        string khoa = "";
        if (!_chiaShopLuot && !string.IsNullOrEmpty(_khoaShopDangGan))
            khoa = _khoaShopDangGan;
        if (string.IsNullOrEmpty(khoa) && p.ShopSo >= 1)
        {
            lock (_khoaBang)
            {
                if (p.ShopSo <= _shopSeChay.Count)
                    khoa = OrdersBridgeSession.KhoaShop(_shopSeChay[p.ShopSo - 1]);
            }
        }
        if (string.IsNullOrEmpty(khoa) && !string.IsNullOrEmpty(ten))
        {
            lock (_khoaBang)
            {
                khoa = _shopSeChay.FirstOrDefault(s => string.Equals(s.ShopName, ten, StringComparison.Ordinal)) is { } s
                    ? OrdersBridgeSession.KhoaShop(s)
                    : "";
            }
        }
        if (string.IsNullOrEmpty(khoa) && string.IsNullOrEmpty(ten)) return;
        if (string.IsNullOrEmpty(khoa)) khoa = ten;
        BaoVaoShopTienTrinh(slot, khoa, ten, _chiaShopLuot);
        DanhDauTienDo(p with { ShopSo = 0 });
    }

    private void BaoVaoShopTienTrinh(int slot, string khoa, string? ten, bool chiaShop)
    {
        string? shopCu = null;
        lock (_khoaTienDoLuot)
        {
            if (_shopDangLamTheoSlot.TryGetValue(slot, out var cu) && !string.Equals(cu, khoa, StringComparison.Ordinal))
                shopCu = cu;
            _shopDangLamTheoSlot[slot] = khoa;
            if (!_slotTheoShop.TryGetValue(khoa, out var slots))
                _slotTheoShop[khoa] = slots = new HashSet<int>();
            slots.Add(slot);
        }
        if (shopCu is not null)
            BaoRoiMotShopTienTrinh(slot, shopCu, chiaShop);

        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                var tom = chiaShop ? "" : TomTatGanShop(khoa);
                var tien = ChuSlotShop(khoa);
                ban = SaoBang_NoLock(BangTienDoVong.DanhDauDangLam(hien, khoa, ten, hien.Cau, nhieuShopDangLam: true, tomTat: tom, tienTrinh: tien, moLaiLoi: true));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
    }

    private void BaoRoiMotShopTienTrinh(int slot, string khoa, bool chiaShop)
    {
        var conSlot = false;
        lock (_khoaTienDoLuot)
        {
            if (_shopDangLamTheoSlot.TryGetValue(slot, out var dang) && string.Equals(dang, khoa, StringComparison.Ordinal))
                _shopDangLamTheoSlot.Remove(slot);
            if (_slotTheoShop.TryGetValue(khoa, out var slots))
            {
                slots.Remove(slot);
                conSlot = slots.Count > 0;
                if (!conSlot) _slotTheoShop.Remove(khoa);
            }
        }
        if (conSlot)
        {
            CapNhatDongShopDangLam(khoa, chiaShop);
            return;
        }
        int a, tong;
        lock (_khoaTienDoLuot)
        {
            _spXongLuot.TryGetValue(khoa, out a);
            _spTongLuot.TryGetValue(khoa, out tong);
        }
        if (!chiaShop && tong > 0 && a >= tong) return;
        if (!chiaShop && tong > 0 && a < tong)
        {
            CapNhatDongShopDangLam(khoa, chiaShop: false);
            return;
        }
        TraShopVeCho(khoa, !chiaShop && tong > 0 ? $"gắn {a}/{tong} SP" : "");
    }

    private void BaoXongNhomSp(string khoaShop, string? tenShop, int nSp)
    {
        if (nSp <= 0) return;
        lock (_khoaTienDoLuot)
        {
            _spXongLuot.TryGetValue(khoaShop, out var cu);
            _spXongLuot[khoaShop] = cu + nSp;
            _soSpXongLuot += nSp;
        }
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                int a, k;
                lock (_khoaTienDoLuot)
                {
                    _spXongLuot.TryGetValue(khoaShop, out a);
                    _spTongLuot.TryGetValue(khoaShop, out k);
                }
                var tom = TomTatGanShop(khoaShop);
                var tien = ChuSlotShop(khoaShop);
                if (k > 0 && a >= k)
                    ban = SaoBang_NoLock(BangTienDoVong.GhiKetQua(hien, khoaShop, tenShop, true, null, $"gắn {a}/{k} SP"));
                else
                    ban = SaoBang_NoLock(BangTienDoVong.CapNhatTomTat(
                        BangTienDoVong.DanhDauDangLam(hien, khoaShop, tenShop, hien.Cau, nhieuShopDangLam: true, tomTat: tom, tienTrinh: tien),
                        khoaShop, tenShop, tom, tien));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
        BaoTienDoLuot();
    }

    private void BaoShopVideoLoi(KetQuaQuanLySpMotShop mot)
    {
        int a, k;
        lock (_khoaTienDoLuot)
        {
            _spXongLuot.TryGetValue(mot.ShopLogin, out a);
            _spTongLuot.TryGetValue(mot.ShopLogin, out k);
        }
        var tom = k > 0 ? $"gắn {a}/{k} SP" + (string.IsNullOrWhiteSpace(mot.TomTat) ? "" : " — " + mot.TomTat) : mot.TomTat;
        if (LaViecCoBangTienDo(ViecQuanLySp.Video))
            GhiKetQuaTienDo(mot with { Ok = false, TomTat = tom ?? mot.TomTat });
    }

    private static int UuTienLoaiLoiVideo(string? loai) => loai switch
    {
        "rate-limit" => 3,
        "forbidden" => 2,
        { Length: > 0 } => 1,
        _ => 0,
    };

    private void GhiNhanLoiShopVideo(string khoaShop, string? loai, string? tomTat)
    {
        lock (_khoaLoaiLoiShopVideo)
        {
            _loaiLoiShopVideo.TryGetValue(khoaShop, out var cu);
            var uuMoi = UuTienLoaiLoiVideo(loai);
            var uuCu = UuTienLoaiLoiVideo(cu);
            if (uuMoi >= uuCu)
            {
                if (!string.IsNullOrEmpty(loai))
                    _loaiLoiShopVideo[khoaShop] = loai;
                if (!string.IsNullOrWhiteSpace(tomTat))
                    _tomTatLoiShopVideo[khoaShop] = tomTat;
            }
            else if (!_tomTatLoiShopVideo.TryGetValue(khoaShop, out var tomCu) || string.IsNullOrWhiteSpace(tomCu))
            {
                if (!string.IsNullOrWhiteSpace(tomTat))
                    _tomTatLoiShopVideo[khoaShop] = tomTat;
            }
        }
    }

    private void BaoRoiSlotTienTrinh(int slot, IReadOnlyList<string> khoaShops, KetCucViecTienTrinh kc, bool chiaShop, ViecHangDoi? viec = null)
    {
        var tamNgat = false;
        lock (_khoaBang)
        {
            tamNgat = _trangThaiSlot.TryGetValue(slot, out var st) && st.TrangThai == "Tạm ngắt";
        }
        if (!tamNgat)
        {
            string trangThaiSlot;
            string chiTietSlot;
            if (kc == KetCucViecTienTrinh.Xong)
            {
                trangThaiSlot = "Chờ việc kế";
                chiTietSlot = "Đã xong phần việc";
            }
            else
            {
                string? loaiSlot = null;
                lock (_khoaWorker) _loaiLoiLanTheoSlot.TryGetValue(slot, out loaiSlot);
                if (loaiSlot is "rate-limit" or "forbidden")
                {
                    trangThaiSlot = "Shopee từ chối";
                    chiTietSlot = loaiSlot == "rate-limit"
                        ? "Gặp HTTP 429 — ngừng rút thêm lô"
                        : "Gặp HTTP 403 — ngừng rút thêm lô";
                }
                else if (_hangDoiHienTai?.DangNgungRutLoMoi == true)
                {
                    trangThaiSlot = "Chờ shop kế";
                    chiTietSlot = "Shop gặp 429/403 — không mở thêm tab";
                }
                else if (viec is not null && !viec.CoTienTrienLanNay && viec.SoLanGiao >= ChiaViecTienTrinh.TranGiaoLai)
                {
                    trangThaiSlot = "Chờ shop kế";
                    chiTietSlot = !chiaShop && viec.SpConLai.Count > 0
                        ? $"Còn {viec.SpConLai.Count} SP lỗi sau {viec.SoLanGiao} lần thử — bỏ qua"
                        : $"Đã thử {viec.SoLanGiao} lần vẫn lỗi — bỏ qua";
                }
                else
                {
                    var doiLoKhacXong = _hangDoiHienTai is { SoViecConLai: 0 };
                    trangThaiSlot = "Chờ đổi lô";
                    chiTietSlot = !chiaShop && viec is { SpConLai.Count: > 0 }
                        ? (doiLoKhacXong
                            ? $"Còn {viec.SpConLai.Count} SP lỗi — đợi tiến trình khác xong lô hiện tại để nhận làm lại"
                            : $"Còn {viec.SpConLai.Count} SP lỗi — chuyển tiến trình khác làm lại")
                        : (doiLoKhacXong
                            ? "Lỗi — đợi tiến trình khác rảnh để nhận làm lại"
                            : "Lỗi — chuyển tiến trình khác");
                }
            }
            CapNhatSlotTienDo(slot, trangThaiSlot, "—", chiTietSlot, phat: false);
        }
        lock (_khoaTienDoLuot)
        {
            if (_shopDangLamTheoSlot.TryGetValue(slot, out _))
                _shopDangLamTheoSlot.Remove(slot);
        }
        foreach (var khoa in khoaShops.Distinct(StringComparer.Ordinal).ToList())
        {
            var conSlot = false;
            lock (_khoaTienDoLuot)
            {
                if (_slotTheoShop.TryGetValue(khoa, out var slots))
                {
                    slots.Remove(slot);
                    conSlot = slots.Count > 0;
                    if (!conSlot) _slotTheoShop.Remove(khoa);
                }
            }
            if (conSlot)
            {
                CapNhatDongShopDangLam(khoa, chiaShop);
                continue;
            }
            if (chiaShop)
            {
                if (kc == KetCucViecTienTrinh.Xong) continue;
                TraShopVeCho(khoa, "");
            }
            else
            {
                int a, tong;
                lock (_khoaTienDoLuot)
                {
                    _spXongLuot.TryGetValue(khoa, out a);
                    _spTongLuot.TryGetValue(khoa, out tong);
                }
                if (tong > 0 && a >= tong) continue;
                if (tong > 0 && a < tong)
                {
                    CapNhatDongShopDangLam(khoa, chiaShop: false);
                    continue;
                }
                TraShopVeCho(khoa, tong > 0 ? $"gắn {a}/{tong} SP" : "");
            }
        }
    }

    private void BaoKetThucViecGia(int slot, ViecHangDoi v, KetCucViecTienTrinh kc, bool chiaShop, IReadOnlyList<ShopListItem> shops, Dictionary<string, int> spXongShop)
    {
        if (kc == KetCucViecTienTrinh.Xong)
        {
            if (chiaShop)
            {
                foreach (var khoa in v.ShopConLai.ToList())
                {
                    var shop = shops.FirstOrDefault(s => string.Equals(OrdersBridgeSession.KhoaShop(s), khoa, StringComparison.Ordinal));
                    Interlocked.Increment(ref _soShopXongLuot);
                    if (LaViecCoBangTienDo(_viecDangChay ?? ViecQuanLySp.DongBo))
                        GhiKetQuaTienDo(new KetQuaQuanLySpMotShop(khoa, shop?.ShopName ?? khoa, true, "xong"));
                    v.ShopConLai.RemoveAll(s => string.Equals(s, khoa, StringComparison.Ordinal));
                }
                BaoTienDoLuot();
            }
            else
            {
                foreach (var g in v.SpConLai.GroupBy(s => s.KhoaShop, StringComparer.Ordinal).ToList())
                {
                    var nSp = g.Count();
                    lock (spXongShop)
                    {
                        spXongShop.TryGetValue(g.Key, out var cu);
                        spXongShop[g.Key] = cu + nSp;
                    }
                    BaoXongNhomSp(g.Key, g.First().TenShop, nSp);
                }
                v.SpConLai.Clear();
            }
        }
    }

    private void CapNhatDongShopDangLam(string khoa, bool chiaShop)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                if (hien.Dong?.Any(d => string.Equals(d.KhoaShop, khoa, StringComparison.Ordinal) && d.TrangThai == TrangThaiShopTienDo.Xong) == true)
                    return;
                if (!chiaShop)
                {
                    lock (_khoaTienDoLuot)
                    {
                        if (_spTongLuot.TryGetValue(khoa, out var k) && k > 0
                            && _spXongLuot.TryGetValue(khoa, out var a) && a >= k)
                            return;
                    }
                }
                var tom = chiaShop ? "" : TomTatGanShop(khoa);
                var tien = ChuSlotShop(khoa);
                ban = SaoBang_NoLock(BangTienDoVong.CapNhatTomTat(hien, khoa, "", tomTat: chiaShop ? null : tom, tienTrinh: tien));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
    }

    private void TraShopVeCho(string khoa, string tom)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                ban = SaoBang(BangTienDoVong.TraVeChuaToi(hien, khoa, "", tom));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
    }

    private string TomTatGanShop(string khoa)
    {
        int a, k;
        string slots;
        int? kTab;
        lock (_khoaTienDoLuot)
        {
            _spXongLuot.TryGetValue(khoa, out a);
            a += TongSpDangGanCuaShop_NoLock(khoa);
            _spTongLuot.TryGetValue(khoa, out k);
            if (k > 0 && a > k) a = k;
            slots = ChuSlotShop_NoLock(khoa);
            kTab = _soTabMoiShopLuot;
        }
        var gan = k > 0 ? $"gắn {a}/{k} SP" : (a > 0 ? $"gắn {a} SP" : "cần gắn 0 SP");
        if (string.IsNullOrEmpty(slots)) return gan;
        return kTab is > 1 ? $"{slots} · {gan}" : $"tiến trình {slots} · {gan}";
    }

    /// <summary>Đọc số nguyên không âm sau cụm <c>đã gắn </c> (không phân biệt hoa thường). Không khớp → <c>null</c>.</summary>
    internal static int? DocSoDaGanTuTienDo(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        const string cum = "đã gắn ";
        var i = text.IndexOf(cum, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var start = i + cum.Length;
        while (start < text.Length && text[start] == ' ') start++;
        if (start >= text.Length || !char.IsDigit(text[start])) return null;
        var end = start;
        while (end < text.Length && char.IsDigit(text[end])) end++;
        if (!int.TryParse(text.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            return null;
        return n;
    }

    private void GhiNhanSpDangGanTuTienDo(string khoaShop, int slot, string? text, int? tranLo = null)
    {
        if (DocSoDaGanTuTienDo(text) is not int n || n <= 0) return;
        if (tranLo is int max)
        {
            if (max <= 0) return;
            if (n > max) n = max;
        }
        var doi = false;
        lock (_khoaTienDoLuot)
        {
            _spDangGanTheoSlot.TryGetValue((khoaShop, slot), out var cu);
            if (n > cu)
            {
                _spDangGanTheoSlot[(khoaShop, slot)] = n;
                doi = true;
            }
        }
        if (!doi) return;
        // Chỉ cập nhật tóm tắt khi shop đang chạy — CapNhatTomTat không đè dòng đã xong.
        CapNhatDongShopDangLam(khoaShop, chiaShop: false);
        BaoTienDoLuot();
    }

    private void XoaSpDangGanCuaSlot(string khoaShop, int slot)
    {
        var co = false;
        lock (_khoaTienDoLuot)
            co = _spDangGanTheoSlot.Remove((khoaShop, slot));
        if (!co) return;
        CapNhatDongShopDangLam(khoaShop, chiaShop: false);
        BaoTienDoLuot();
    }

    private int TongSpDangGanCuaShop_NoLock(string khoa)
    {
        var t = 0;
        foreach (var kv in _spDangGanTheoSlot)
        {
            if (string.Equals(kv.Key.KhoaShop, khoa, StringComparison.Ordinal))
                t += kv.Value;
        }
        return t;
    }

    private int TongSpDangGanLuot_NoLock()
    {
        var t = 0;
        foreach (var kv in _spDangGanTheoSlot)
            t += kv.Value;
        return t;
    }

    private string ChuSlotShop(string khoa)
    {
        lock (_khoaTienDoLuot) return ChuSlotShop_NoLock(khoa);
    }

    private string ChuSlotShop_NoLock(string khoa)
    {
        if (!_slotTheoShop.TryGetValue(khoa, out var slots) || slots.Count == 0) return "";
        if (_soTabMoiShopLuot is int kTab && kTab > 1)
        {
            var m = Math.Clamp(_soTienTrinhLuot, 1, ChiaViecTienTrinh.TranTienTrinh);
            if (m <= 1)
            {
                var tabs = slots.Select(s => ((s - 1) % kTab) + 1).Distinct().OrderBy(x => x);
                return "Tab " + string.Join(", ", tabs);
            }
            var theoProfile = slots
                .GroupBy(s => ((s - 1) / kTab) + 1)
                .OrderBy(g => g.Key)
                .Select(g => $"P{g.Key} ({g.Select(s => ((s - 1) % kTab) + 1).Distinct().Count()} tab)");
            return string.Join(", ", theoProfile);
        }
        return string.Join(", ", slots.OrderBy(x => x));
    }
}
