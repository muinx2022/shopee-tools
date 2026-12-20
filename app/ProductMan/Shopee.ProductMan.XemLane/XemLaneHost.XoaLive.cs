using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>Tự xoá SP đang bán theo yêu cầu</b> (plans/2026-12-11-tu-xoa-sp-theo-yeu-cau.md). Product Man báo shop có yêu cầu xoá ĐÃ bật <c>autoDelete</c> + xác nhận số (<see cref="IAutoProductMan.RequestAutoDeleteLive"/>);
/// host xếp vào hàng, rồi chạy việc <see cref="ViecQuanLySp.XoaSpDangBan"/> (cùng khung <see cref="ChayQuanLySpAsync"/> của Xoá bản nháp: cửa sổ xem mới mang cờ <c>deleteLive</c>, đóng khi xong).
/// Đang có việc tự động khác ⇒ xếp hàng, chạy ngay sau việc đó (<see cref="TiepTucHangXoaLiveSauViec"/>).
/// <para><b>Vòng sửa phản biện</b> (cùng plan, mục 5): (1) chỉ yêu cầu <c>autoDelete</c> mới tự xoá (Hub + Product Man + extension); (2) yêu cầu không tiến được KHÔNG thử lại vô hạn — đếm lỗi THEO yêu cầu, lùi nhịp
/// 30′ / 1h / 2h / 4h, dừng tự xoá sau <see cref="XoaLiveSoLanToiDa"/> lần, lưu bền (<see cref="IXemLaneServices.ThuMucTrangThai"/>); (3) nhịp nền KHÔNG BAO GIỜ đóng cửa sổ list shop của người dùng — xếp hàng, chạy khi cửa sổ đóng
/// (<see cref="CuaSoDoi"/>); (4) Dừng = dấu bền THEO yêu cầu; (5) Dừng giữa lượt xoá: chờ extension báo lượt kết thúc rồi mới đóng Brave.</para>
/// </summary>
public sealed partial class XemLaneHost
{
    /// <summary>Sau một lượt chạy xong (kể cả thành công) nhịp nền không chạm lại yêu cầu đó trong chừng này (yêu cầu còn pending nghĩa là còn dở việc).</summary>
    internal static readonly TimeSpan XoaLiveNghiThuLai = TimeSpan.FromMinutes(30);

    /// <summary>Số lần lỗi liên tiếp của MỘT yêu cầu thì app thôi tự xoá yêu cầu đó (người dùng xoá tay / huỷ / bấm "Chạy lại tự xoá").</summary>
    internal const int XoaLiveSoLanToiDa = 5;

    /// <summary>Lùi nhịp sau lần lỗi thứ <paramref name="soLanLoi"/> (1-based): 30′, 1h, 2h, 4h, … trần 6h.</summary>
    internal static TimeSpan LuiNhipXoaLive(int soLanLoi)
    {
        var n = Math.Clamp(soLanLoi, 1, 10);
        var phut = 30.0 * Math.Pow(2, n - 1);
        return TimeSpan.FromMinutes(Math.Min(phut, 6 * 60));
    }

    /// <summary>Hạn chờ extension báo lượt xoá kết thúc sau khi người dùng Dừng, trước khi app giết Brave (extension chờ 60s, session chờ 70s).</summary>
    internal static TimeSpan HanChoXoaLiveDung { get; set; } = TimeSpan.FromSeconds(80);

    /// <summary>Hạn chờ tương tự lúc thoát app (ngắn hơn: thoát còn nhiều việc khác và Windows chỉ cho một khoảng ân hạn). Quá hạn thì Brave bị đóng như cũ, yêu cầu vẫn nằm trên Hub.</summary>
    internal static TimeSpan HanChoXoaLiveKhiThoat { get; set; } = TimeSpan.FromSeconds(25);

    private sealed record MucXoaLive(long AccountId, string ShopLogin, long SellerShopId, long RequestId, int ConfirmedCount, string? Ten)
    {
        public long Khoa => KhoaYeuCauXoa(SellerShopId, RequestId);
    }

    /// <summary>Khoá theo yêu cầu: requestId; không biết (target dựng thiếu) thì dùng -shopId.</summary>
    private static long KhoaYeuCauXoa(long shopId, long requestId) => requestId != 0 ? requestId : -shopId;

    /// <summary>Trạng thái bền của MỘT yêu cầu tự xoá (lỗi / lùi nhịp / Dừng).</summary>
    internal sealed class TrangThaiXoaLive
    {
        public long ShopId { get; set; }
        public long RequestId { get; set; }
        public int ConfirmedCount { get; set; }
        public int SoLanLoi { get; set; }
        public DateTime? ThuLaiTu { get; set; }
        public bool NguoiDungDung { get; set; }
        public string? LyDoCuoi { get; set; }
        public DateTime CapNhat { get; set; }
    }

    private sealed class TepTrangThaiXoaLive
    {
        public List<TrangThaiXoaLive> Requests { get; set; } = new();
    }

    private readonly object _khoaHangXoaLive = new();
    private readonly List<MucXoaLive> _hangXoaLive = new();
    private Dictionary<long, TrangThaiXoaLive>? _trangThaiXoa;
    private bool _xoaLiveDangChay;
    private bool _xoaLiveChoPhepDongCuaSo;
    private bool _luotCuoiBiDung;
    private bool _nguoiDungDungLuot;
    private bool _xoaLiveDaCoTienDo;
    private ViecQuanLySp? _viecDangChay;
    private Action<KetQuaQuanLySpMotShop>? _khiXongShopXoaLive;

    /// <summary>CHỖ NỐI TEST: đồng hồ của việc tự xoá (UTC).</summary>
    internal Func<DateTime> GioXoaLive { get; set; } = () => DateTime.UtcNow;

    /// <summary>Số shop đang chờ trong hàng tự xoá (chỉ để test soi).</summary>
    internal int SoMucHangXoaLive { get { lock (_khoaHangXoaLive) { return _hangXoaLive.Count; } } }

    /// <summary>Bản sao trạng thái bền của một yêu cầu (test soi); null = chưa có.</summary>
    internal TrangThaiXoaLive? TrangThaiYeuCauXoa(long requestId)
    {
        lock (_khoaHangXoaLive)
        {
            var d = DocTrangThaiXoa();
            return d.TryGetValue(requestId, out var t) ? Sao(t) : null;
        }
    }

    private static TrangThaiXoaLive Sao(TrangThaiXoaLive t) => new()
    {
        ShopId = t.ShopId, RequestId = t.RequestId, ConfirmedCount = t.ConfirmedCount, SoLanLoi = t.SoLanLoi, ThuLaiTu = t.ThuLaiTu,
        NguoiDungDung = t.NguoiDungDung, LyDoCuoi = t.LyDoCuoi, CapNhat = t.CapNhat,
    };

    public event Action<AutoDeleteLiveStatus>? AutoDeleteLiveStatusChanged;

    public bool DangXoaSpTuDong => _xoaLiveDangChay;

    /// <summary>Cửa sổ list shop đang sống mà là của người dùng (không phải lượt tự động / việc mở dở nào đang giữ nó).</summary>
    public bool CuaSoListShopCuaNguoiDung => CuaSoHoSoXemDangMo && !DangMoHoSoXem && !DangChayTuDong && !_xoaLiveDangChay;

    private void BaoTrangThaiXoaLive(string cau, bool xong, bool vaoLog = true)
    {
        DatTrangThai(cau);
        if (vaoLog) { PhatNhatKyTuDong(null, TienToCu + " " + cau); }
        try { AutoDeleteLiveStatusChanged?.Invoke(new AutoDeleteLiveStatus(cau, xong)); } catch { /* người nghe hỏng không được làm vỡ việc */ }
    }

    // ═════════ Trạng thái bền theo yêu cầu ═════════

    private string? DuongDanTrangThaiXoa()
    {
        try
        {
            var thuMuc = _svc.ThuMucTrangThai;
            return string.IsNullOrWhiteSpace(thuMuc) ? null : Path.Combine(thuMuc, "tu-xoa-sp-trang-thai.json");
        }
        catch { return null; }
    }

    /// <summary>Đọc (một lần) trạng thái bền; hỏng / không có ⇒ rỗng. GỌI TRONG <c>_khoaHangXoaLive</c>.</summary>
    private Dictionary<long, TrangThaiXoaLive> DocTrangThaiXoa()
    {
        if (_trangThaiXoa is not null) { return _trangThaiXoa; }
        var d = new Dictionary<long, TrangThaiXoaLive>();
        try
        {
            var p = DuongDanTrangThaiXoa();
            if (p is not null && File.Exists(p))
            {
                var tep = JsonSerializer.Deserialize<TepTrangThaiXoaLive>(File.ReadAllText(p));
                var gioi = GioXoaLive() - TimeSpan.FromDays(30);
                foreach (var t in tep?.Requests ?? new List<TrangThaiXoaLive>())
                {
                    if (t.CapNhat < gioi) { continue; }   // yêu cầu cũ hơn 30 ngày: bỏ (đã xong / huỷ từ lâu)
                    d[KhoaYeuCauXoa(t.ShopId, t.RequestId)] = t;
                }
            }
        }
        catch (Exception ex) { Log(null, "[Tự xoá SP đang bán] không đọc được trạng thái đã lưu (bỏ qua, bắt đầu rỗng): " + ex.Message); }
        return _trangThaiXoa = d;
    }

    /// <summary>Ghi trạng thái bền (tạm + đổi tên). Lỗi ghi chỉ ghi nhật ký. GỌI TRONG <c>_khoaHangXoaLive</c>.</summary>
    private void LuuTrangThaiXoa()
    {
        try
        {
            var p = DuongDanTrangThaiXoa();
            if (p is null || _trangThaiXoa is null) { return; }
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            var tep = new TepTrangThaiXoaLive { Requests = _trangThaiXoa.Values.ToList() };
            var tam = p + ".tmp";
            File.WriteAllText(tam, JsonSerializer.Serialize(tep));
            File.Move(tam, p, overwrite: true);
        }
        catch (Exception ex) { Log(null, "[Tự xoá SP đang bán] không lưu được trạng thái: " + ex.Message); }
    }

    private TrangThaiXoaLive LayHoacTao(MucXoaLive m)
    {
        var d = DocTrangThaiXoa();
        if (!d.TryGetValue(m.Khoa, out var t))
        {
            t = new TrangThaiXoaLive { ShopId = m.SellerShopId, RequestId = m.RequestId, ConfirmedCount = m.ConfirmedCount };
            d[m.Khoa] = t;
        }
        return t;
    }

    private void GhiThanhCong(MucXoaLive m)
    {
        lock (_khoaHangXoaLive)
        {
            var t = LayHoacTao(m);
            t.SoLanLoi = 0;
            t.ThuLaiTu = GioXoaLive() + XoaLiveNghiThuLai;   // còn pending sau lượt chạy ok = còn dở: đừng gõ lại ngay
            t.LyDoCuoi = null;
            t.CapNhat = GioXoaLive();
            LuuTrangThaiXoa();
        }
    }

    /// <summary>
    /// Lượt xong NHƯNG có SP Shopee KHOÁ không cho xoá (vd đang khuyến mãi): đây là lượt HOÀN TẤT, KHÔNG phải lỗi — không tăng số lần lỗi, không lùi nhịp theo bậc. Hub đã chốt yêu cầu <c>done</c>
    /// (extension báo kết quả trước khi báo app); trạng thái giữ như lượt xong thường (nghỉ ngắn <see cref="XoaLiveNghiThuLai"/>, phòng khi Hub chưa nhận kết quả) và bị dọn ở nhịp nền kế
    /// (<see cref="DonTrangThaiYeuCauDaXong"/>). Ghi dòng kết quả cho người dùng.
    /// </summary>
    private void GhiHoanTatCoGhiChu(MucXoaLive m, string ghiChu)
    {
        GhiThanhCong(m);
        Log(null, $"[Tự xoá SP đang bán] {m.Ten ?? m.SellerShopId.ToString(CultureInfo.InvariantCulture)} (yêu cầu #{m.RequestId}): {ghiChu}; gỡ khỏi khuyến mãi / mở khoá trên Shopee rồi tạo yêu cầu xoá mới nếu vẫn muốn xoá.");
    }

    /// <summary>
    /// Nhịp nền hỏi Hub được danh sách yêu cầu CÒN pending (kể cả rỗng): trạng thái bền của yêu cầu KHÔNG còn trong đó (đã <c>done</c> / huỷ / thay) thì bỏ im lặng — không mở trình duyệt, không đếm lỗi,
    /// không ghi log. Không đụng yêu cầu đang chạy / vừa cập nhật (&lt; 2 phút: tránh đua với yêu cầu mới tạo).
    /// </summary>
    public void DonTrangThaiYeuCauDaXong(IReadOnlyCollection<(long ShopId, long RequestId)> conPending)
    {
        try
        {
            lock (_khoaHangXoaLive)
            {
                if (_xoaLiveDangChay) { return; }
                var d = DocTrangThaiXoa();
                var gioi = GioXoaLive() - TimeSpan.FromMinutes(2);
                var bo = d.Where(kv => kv.Value.CapNhat < gioi && kv.Value.RequestId != 0 && !conPending.Contains((kv.Value.ShopId, kv.Value.RequestId))
                                       && !_hangXoaLive.Any(m => m.Khoa == kv.Key)).Select(kv => kv.Key).ToList();
                if (bo.Count == 0) { return; }
                foreach (var k in bo) { d.Remove(k); }
                LuuTrangThaiXoa();
            }
        }
        catch (Exception ex) { Log(null, "[Tự xoá SP đang bán] không dọn được trạng thái yêu cầu đã xong: " + ex.Message); }
    }

    private void GhiLoi(MucXoaLive m, string lyDo)
    {
        int n;
        lock (_khoaHangXoaLive)
        {
            var t = LayHoacTao(m);
            t.SoLanLoi++;
            n = t.SoLanLoi;
            t.ThuLaiTu = GioXoaLive() + LuiNhipXoaLive(n);
            t.LyDoCuoi = lyDo;
            t.CapNhat = GioXoaLive();
            LuuTrangThaiXoa();
        }
        Log(null, $"[Tự xoá SP đang bán] {m.Ten ?? m.SellerShopId.ToString(CultureInfo.InvariantCulture)} (yêu cầu #{m.RequestId}): lỗi lần {n}/{XoaLiveSoLanToiDa} — {lyDo}" +
            (n >= XoaLiveSoLanToiDa ? " — DỪNG tự xoá yêu cầu này." : $" — thử lại sau {LuiNhipXoaLive(n).TotalMinutes:0} phút."));
    }

    private void GhiNguoiDungDung(MucXoaLive m)
    {
        lock (_khoaHangXoaLive)
        {
            var t = LayHoacTao(m);
            t.NguoiDungDung = true;
            t.CapNhat = GioXoaLive();
            LuuTrangThaiXoa();
        }
    }

    /// <summary>Câu cho người dùng khi yêu cầu bị chặn chờ họ (đã Dừng / quá số lần lỗi); null = không chặn.</summary>
    private static string? CauChanXoa(TrangThaiXoaLive t, string ten)
    {
        const string lamTiep = "bấm \"Mở shop để xoá\" để xoá tay, \"Huỷ yêu cầu\" để bỏ hẳn, hoặc \"Chạy lại tự xoá\"";
        if (t.NguoiDungDung) { return $"Tự xoá {ten}: bạn đã Dừng — {lamTiep}."; }
        if (t.SoLanLoi >= XoaLiveSoLanToiDa)
        {
            return $"Tự xoá {ten}: đã thử {t.SoLanLoi} lần vẫn lỗi" + (string.IsNullOrWhiteSpace(t.LyDoCuoi) ? "" : $" ({t.LyDoCuoi})") + $" — app thôi tự thử; {lamTiep}.";
        }
        return null;
    }

    // ═════════ Nhận yêu cầu ═════════

    private bool ThuBatDauChay(bool choPhepDongCuaSo)
    {
        lock (_khoaHangXoaLive)
        {
            if (_xoaLiveDangChay) { return false; }
            _xoaLiveDangChay = true;
            _xoaLiveChoPhepDongCuaSo = choPhepDongCuaSo;
            return true;
        }
    }

    public AutoDeleteLiveAck RequestAutoDeleteLive(IReadOnlyList<AutoDeleteLiveTarget> targets, bool userInitiated, bool dongCuaSoDangMo = false)
    {
        try
        {
            var now = GioXoaLive();
            var dong = _svc.Results.LayShopChoMoShop();
            var nhan = new List<long>();
            var boQua = new List<string>();
            var chan = new List<string>();
            foreach (var t in targets.GroupBy(x => x.SellerShopId).Select(g => g.OrderByDescending(x => x.RequestId).First()))
            {
                var ten = string.IsNullOrWhiteSpace(t.ShopName) ? t.SellerShopId.ToString(CultureInfo.InvariantCulture) : t.ShopName!;
                var khoa = KhoaYeuCauXoa(t.SellerShopId, t.RequestId);
                lock (_khoaHangXoaLive)
                {
                    var d = DocTrangThaiXoa();
                    // Yêu cầu khác của CÙNG shop (đã bị thay / gộp) thì trạng thái của nó hết nghĩa.
                    foreach (var cu in d.Where(kv => kv.Value.ShopId == t.SellerShopId && kv.Key != khoa).Select(kv => kv.Key).ToList()) { d.Remove(cu); }
                    if (d.TryGetValue(khoa, out var tt))
                    {
                        if (userInitiated || (t.ConfirmedCount > 0 && tt.ConfirmedCount > 0 && tt.ConfirmedCount != t.ConfirmedCount))
                        {
                            // Người dùng tạo / gộp / bấm "Chạy lại" (hoặc số xác nhận đổi): làm lại từ đầu CHO ĐÚNG yêu cầu này.
                            tt.SoLanLoi = 0; tt.ThuLaiTu = null; tt.NguoiDungDung = false; tt.LyDoCuoi = null; tt.ConfirmedCount = t.ConfirmedCount; tt.CapNhat = now;
                        }
                        else
                        {
                            if (CauChanXoa(tt, ten) is { } cau) { chan.Add(cau); continue; }
                            if (tt.ThuLaiTu is { } tu && now < tu) { continue; }   // đang lùi nhịp / mới thử xong
                        }
                    }
                    LuuTrangThaiXoa();
                    if (_hangXoaLive.Any(m => m.SellerShopId == t.SellerShopId)) { nhan.Add(t.SellerShopId); continue; }
                }
                var tim = TimTaiKhoanMoShop.Tim(t.SellerShopId, t.OrdersUsername, dong);
                if (tim.Code != MoShopMa.Ok || tim.AccountId is not long accountId || string.IsNullOrWhiteSpace(tim.ShopLogin))
                {
                    boQua.Add($"{ten}: chưa biết tài khoản check đơn giữ shop (ghép shop trong Product Man) — xoá tay");
                    continue;
                }
                lock (_khoaHangXoaLive) { _hangXoaLive.Add(new MucXoaLive(accountId, tim.ShopLogin!, t.SellerShopId, t.RequestId, t.ConfirmedCount, ten)); }
                nhan.Add(t.SellerShopId);
            }
            foreach (var b in boQua) { Log(null, "[Tự xoá SP đang bán] " + b); }
            foreach (var c in chan) { Log(null, "[Tự xoá SP đang bán] " + c); }

            if (nhan.Count == 0)
            {
                var cau = chan.Count > 0 ? string.Join(" ", chan.Take(2))
                    : boQua.Count > 0 ? "Tự xoá SP không nhận shop nào — " + string.Join("; ", boQua.Take(2))
                    : "Không có shop nào cần tự xoá lúc này.";
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Nothing, cau, nhan, Blocked: chan.Count > 0);
            }
            var duoiChan = chan.Count > 0 ? " " + string.Join(" ", chan.Take(2)) : "";

            if (_xoaLiveDangChay || DangChayTuDong)
            {
                var cau = $"Đã xếp hàng xoá SP của {nhan.Count} shop — sẽ tự xoá ngay sau khi việc tự động đang chạy xong.{duoiChan}";
                BaoTrangThaiXoaLive(cau, false);
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Queued, cau, nhan, Blocked: chan.Count > 0);
            }
            if (DangMoHoSoXem)
            {
                var cau = $"Đã xếp hàng xoá SP của {nhan.Count} shop — cửa sổ xem đang bận mở shop, lượt tự xoá kế tiếp sẽ chạy khi nó xong.{duoiChan}";
                BaoTrangThaiXoaLive(cau, false);
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Queued, cau, nhan, Blocked: chan.Count > 0);
            }
            var choDong = userInitiated && dongCuaSoDangMo;
            if ((CuaSoHoSoXemDangMo || ConWorkerSong()) && !choDong)
            {
                // Cửa sổ list shop do NGƯỜI DÙNG mở: nhịp nền KHÔNG BAO GIỜ đóng nó; người dùng không đồng ý đóng ⇒ cũng vậy. Xếp hàng, chạy khi cửa sổ đóng (KhiCuaSoDoiXoaLive).
                var cau = userInitiated
                    ? $"Đã xếp hàng xoá SP của {nhan.Count} shop — cửa sổ list shop đang mở nên chưa tự xoá; sẽ chạy ngay khi bạn đóng cửa sổ đó (hoặc bấm \"Chạy lại tự xoá\" rồi đồng ý đóng).{duoiChan}"
                    : $"Đã xếp hàng xoá SP của {nhan.Count} shop — cửa sổ list shop của bạn đang mở nên app KHÔNG tự đóng; sẽ tự xoá khi bạn đóng cửa sổ đó.{duoiChan}";
                BaoTrangThaiXoaLive(cau, false);
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Queued, cau, nhan, Blocked: chan.Count > 0);
            }

            bool tatCaBanMarketing;
            lock (_khoaHangXoaLive)
            {
                tatCaBanMarketing = _hangXoaLive.Count > 0
                    && _hangXoaLive.All(m => _svc.TaiKhoanDangChayMarketing(m.AccountId));
            }
            if (tatCaBanMarketing)
            {
                var cau = $"Đã xếp hàng xoá SP của {nhan.Count} shop — tài khoản đang chạy Marketing (KM / Combo / Flash Sale), sẽ tự xoá ngay khi Marketing xong.{duoiChan}";
                BaoTrangThaiXoaLive(cau, false);
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Queued, cau, nhan, Blocked: chan.Count > 0);
            }

            if (!ThuBatDauChay(choDong))
            {
                var cau = $"Đã xếp hàng xoá SP của {nhan.Count} shop — sẽ tự xoá ngay sau khi việc tự động đang chạy xong.{duoiChan}";
                BaoTrangThaiXoaLive(cau, false);
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Queued, cau, nhan, Blocked: chan.Count > 0);
            }
            var batDau = $"Bắt đầu tự xoá SP đang bán của {nhan.Count} shop...{duoiChan}";
            BaoTrangThaiXoaLive(batDau, false);
            XemLaneUi.XepHang(() => { _ = ChayHangXoaLiveAsync(); });
            return new AutoDeleteLiveAck(AutoDeleteLiveState.Started, batDau, nhan, Blocked: chan.Count > 0);
        }
        catch (Exception ex)
        {
            Log(null, "[Tự xoá SP đang bán] lỗi: " + ex);
            return new AutoDeleteLiveAck(AutoDeleteLiveState.Nothing, "Tự xoá SP lỗi: " + ex.Message, Array.Empty<long>());
        }
    }

    /// <summary>Tab Marketing vừa chạy xong cho <paramref name="accountId"/>: nếu hàng tự xoá SP đang có mục chờ tài khoản rảnh ⇒ đánh thức ngay.</summary>
    public void KhiMarketingXongTaiKhoan(long accountId)
    {
        try
        {
            if (_xoaLiveDangChay || DangChayTuDong || DangMoHoSoXem || CuaSoHoSoXemDangMo || ConWorkerSong()) { return; }
            lock (_khoaHangXoaLive)
            {
                if (!_hangXoaLive.Any(m => !_svc.TaiKhoanDangChayMarketing(m.AccountId))) { return; }
            }
            if (!ThuBatDauChay(choPhepDongCuaSo: false)) { return; }
            BaoTrangThaiXoaLive("Marketing đã chạy xong — bắt đầu tự xoá SP đang bán đã xếp hàng...", false);
            XemLaneUi.XepHang(() => { _ = ChayHangXoaLiveAsync(); });
        }
        catch (Exception ex) { Log(null, "[Tự xoá SP đang bán] lỗi: " + ex); }
    }

    /// <summary>Cửa sổ list shop vừa đổi (đóng / mở): còn hàng chờ cửa sổ người dùng đóng và giờ không còn cửa sổ nào ⇒ chạy. Gọi từ luồng bất kỳ; không ném.</summary>
    private void KhiCuaSoDoiXoaLive()
    {
        try
        {
            if (_xoaLiveDangChay || DangChayTuDong || DangMoHoSoXem || CuaSoHoSoXemDangMo || ConWorkerSong()) { return; }
            lock (_khoaHangXoaLive) { if (!_hangXoaLive.Any(m => !_svc.TaiKhoanDangChayMarketing(m.AccountId))) { return; } }
            if (!ThuBatDauChay(choPhepDongCuaSo: false)) { return; }
            BaoTrangThaiXoaLive("Cửa sổ list shop đã đóng — bắt đầu tự xoá SP đang bán đã xếp hàng...", false);
            XemLaneUi.XepHang(() => { _ = ChayHangXoaLiveAsync(); });
        }
        catch (Exception ex) { Log(null, "[Tự xoá SP đang bán] lỗi: " + ex); }
    }

    /// <summary>Gọi cuối mỗi việc tự động KHÁC (sau khi lượt tự động báo xong): còn hàng tự xoá ⇒ chạy ngay (cửa sổ còn lại là của việc vừa xong, được đóng); việc vừa bị Dừng ⇒ bỏ lượt hàng này
    /// (KHÔNG tạm dừng gì thêm: nhịp nền kế tiếp nạp lại các yêu cầu còn pending).</summary>
    private void TiepTucHangXoaLiveSauViec(bool biDung)
    {
        try
        {
            if (!biDung && _giuCuaSoCaptcha && ConWorkerSong()) { return; }
            lock (_khoaHangXoaLive)
            {
                if (_hangXoaLive.Count == 0) { return; }
                if (biDung) { _hangXoaLive.Clear(); }
                else if (_xoaLiveDangChay) { return; }
                else { _xoaLiveDangChay = true; _xoaLiveChoPhepDongCuaSo = true; }
            }
            if (biDung)
            {
                BaoTrangThaiXoaLive("Đã bỏ hàng tự xoá SP lần này vì việc tự động bị dừng — nhịp nền kế tiếp sẽ nạp lại các yêu cầu còn chờ.", true);
                return;
            }
            XemLaneUi.XepHang(() => { _ = ChayHangXoaLiveAsync(); });
        }
        catch (Exception ex) { Log(null, "[Tự xoá SP đang bán] lỗi: " + ex); }
    }

    /// <summary>Vòng xử lý hàng (đã đặt <c>_xoaLiveDangChay</c>): mỗi tài khoản một lượt <see cref="ViecQuanLySp.XoaSpDangBan"/>. Không ném.</summary>
    private async Task ChayHangXoaLiveAsync()
    {
        string cauCuoi = "Tự xoá SP đang bán: không có gì để chạy.";
        try
        {
            while (true)
            {
                List<MucXoaLive> nhom;
                var choPhepDong = _xoaLiveChoPhepDongCuaSo;
                lock (_khoaHangXoaLive)
                {
                    if (_hangXoaLive.Count == 0) { break; }
                    var sanSang = _hangXoaLive.FirstOrDefault(m => !_svc.TaiKhoanDangChayMarketing(m.AccountId));
                    if (sanSang is null)
                    {
                        cauCuoi = "Tài khoản đang chạy Marketing — tự xoá SP tạm chờ Marketing xong rồi chạy tiếp.";
                        break;
                    }
                    var acc = sanSang.AccountId;
                    nhom = _hangXoaLive.Where(m => m.AccountId == acc).ToList();
                    _hangXoaLive.RemoveAll(m => m.AccountId == acc);
                }
                _xoaLiveChoPhepDongCuaSo = false;   // các tài khoản kế trong cùng đợt: cửa sổ còn lại (nếu có) KHÔNG phải của ta
                var accountId = nhom[0].AccountId;
                if (DangChayTuDong)
                {
                    // Có việc khác đang chạy hoặc đang giữ chỗ (đọc Excel / mở list shop): trả lại hàng, việc đó xong sẽ gọi tiếp.
                    lock (_khoaHangXoaLive) { _hangXoaLive.InsertRange(0, nhom); }
                    cauCuoi = "Đang có việc tự động khác — tự xoá SP chạy ngay sau khi nó xong.";
                    break;
                }
                if ((CuaSoHoSoXemDangMo || ConWorkerSong()) && !choPhepDong)
                {
                    // Cửa sổ list shop của NGƯỜI DÙNG đang mở: không đóng — trả lại hàng, chạy khi nó đóng.
                    lock (_khoaHangXoaLive) { _hangXoaLive.InsertRange(0, nhom); }
                    cauCuoi = "Cửa sổ list shop của bạn đang mở — tự xoá SP chờ bạn đóng nó (app không tự đóng).";
                    break;
                }
                var loi = ChuanBiLuotTuDong(accountId);
                if (loi is not null)
                {
                    cauCuoi = "Tự xoá SP không chạy được: " + loi;
                    Log(EmailCua(accountId), "[Tự xoá SP đang bán] " + cauCuoi);
                    foreach (var m in nhom) { GhiLoi(m, loi); }
                    continue;
                }

                // Hai shop cùng nhãn picker trong một tài khoản: bảng mục tiêu theo nhãn không phân biệt được ⇒ chỉ shop đầu chạy lượt này, shop kia XẾP LẠI cho lượt sau (không đánh dấu đã thử).
                var mucTieu = new Dictionary<string, string>(StringComparer.Ordinal);
                var chay = new List<MucXoaLive>();
                var hoan = new List<MucXoaLive>();
                foreach (var m in nhom)
                {
                    if (mucTieu.TryAdd(m.ShopLogin, m.SellerShopId.ToString(CultureInfo.InvariantCulture))) { chay.Add(m); }
                    else
                    {
                        hoan.Add(m);
                        Log(EmailCua(accountId), $"[Tự xoá SP đang bán] hai shop cùng nhãn picker \"{m.ShopLogin}\" — shop {m.SellerShopId} xếp lại cho lượt sau.");
                    }
                }
                if (hoan.Count > 0) { lock (_khoaHangXoaLive) { _hangXoaLive.AddRange(hoan); } }

                _luotCuoiBiDung = false;
                _nguoiDungDungLuot = false;
                _xoaLiveDaCoTienDo = false;
                var ketQuaShop = new Dictionary<string, KetQuaQuanLySpMotShop>(StringComparer.Ordinal);
                _khiXongShopXoaLive = mot => { lock (ketQuaShop) { ketQuaShop[mot.ShopLogin] = mot; } };
                BaoTrangThaiXoaLive($"Tự xoá SP đang bán: mở list shop để xoá {mucTieu.Count} shop của tài khoản {EmailCua(accountId)}...", false);
                string? cau;
                try { cau = await ChayQuanLySpAsync(accountId, ViecQuanLySp.XoaSpDangBan, mucTieu); }
                finally { _khiXongShopXoaLive = null; }
                if (cau is null)
                {
                    // Race: việc khác chiếm lượt giữa lúc kiểm tra và lúc chạy ⇒ lượt này KHÔNG chạy gì: trả lại hàng, không đánh dấu đã thử.
                    lock (_khoaHangXoaLive) { _hangXoaLive.InsertRange(0, chay); }
                    cauCuoi = "Đang có việc tự động khác — tự xoá SP chạy ngay sau khi nó xong.";
                    break;
                }
                if (!string.IsNullOrWhiteSpace(cau)) { cauCuoi = cau; }

                var dung = _nguoiDungDungLuot;
                foreach (var m in chay)
                {
                    KetQuaQuanLySpMotShop? mot;
                    lock (ketQuaShop) { ketQuaShop.TryGetValue(m.ShopLogin, out mot); }
                    // Shop 403 / 429 đã HOÃN cuối lượt mà lượt bị huỷ TRƯỚC khi nó được thử lại (Dừng giữa quãng chờ cuối lượt): chưa có kết quả thật ⇒ Dừng của người dùng ghi dấu Dừng (không ghi lỗi,
                    // kẻo nhịp nền thử lại sau 30'); huỷ không do người dùng (đóng tài khoản / thoát app) thì không ghi gì để nhịp nền nạp lại.
                    var hoanChuaThuLai = mot is { LaHoanChuaThuLai: true } && _luotCuoiBiDung;
                    if (hoanChuaThuLai) { if (dung) { GhiNguoiDungDung(m); } }
                    else if (mot is not null) { if (mot.Ok && mot.CanhBao) { GhiHoanTatCoGhiChu(m, mot.TomTat); } else if (mot.Ok) { GhiThanhCong(m); } else { GhiLoi(m, mot.TomTat); } }
                    else if (dung) { GhiNguoiDungDung(m); }
                    else if (!_luotCuoiBiDung) { GhiLoi(m, "lượt chạy dừng sớm trước khi tới shop này"); }
                    // _luotCuoiBiDung mà không phải người dùng Dừng (đóng tài khoản / thoát app): không ghi gì, nhịp nền nạp lại.
                }
                if (_luotCuoiBiDung)
                {
                    lock (_khoaHangXoaLive) { _hangXoaLive.Clear(); }
                    cauCuoi += dung
                        ? " Bạn đã Dừng — yêu cầu bị dừng tự xoá (bấm \"Chạy lại tự xoá\", \"Mở shop để xoá\" làm tay, hoặc \"Huỷ yêu cầu\")."
                        : " Lượt bị huỷ — nhịp nền sẽ nạp lại yêu cầu còn chờ.";
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            cauCuoi = "Tự xoá SP đang bán lỗi: " + ex.Message;
            Log(null, "[Tự xoá SP đang bán] " + ex);
        }
        finally
        {
            lock (_khoaHangXoaLive) { _xoaLiveDangChay = false; }
            BaoTrangThaiXoaLive(cauCuoi, true);
        }
        // Còn hàng chờ (cửa sổ người dùng mở xen vào / race): nếu bây giờ chạy được thì chạy tiếp.
        KhiCuaSoDoiXoaLive();
    }

    // ═════════ Dừng / thoát giữa lượt xoá ═════════

    /// <summary>Lượt xoá SP đang bán đã gửi lệnh xuống extension và còn chạy: Dừng / thoát phải chờ extension báo kết thúc (lô dở xong + báo Hub) rồi mới giết Brave.</summary>
    private bool DangXoaLiveGiuaChung => _xoaLiveDangChay && _viecDangChay == ViecQuanLySp.XoaSpDangBan && _xoaLiveDaCoTienDo && _quanLySpCts is not null;

    /// <summary>
    /// Dừng của người dùng (nút Dừng / "Đóng list shop" của ribbon Product Man — cùng một đường, cả lượt do ribbon lẫn lượt host tự chạy): ghi dấu "người dùng Dừng" (lượt xoá ghi bền THEO yêu cầu) rồi
    /// — đang giữa lượt xoá ⇒ chỉ huỷ token lượt (session gửi <c>sellerAppStop</c> và CHỜ extension báo kết thúc ≤ <see cref="HanChoXoaLiveDung"/>), giết Brave khi lượt thoát hoặc hết hạn;
    /// — còn lại ⇒ đóng ngay như cũ.
    /// </summary>
    private void DungCoChoXoaLive()
    {
        _nguoiDungDungLuot = true;
        if (!DangXoaLiveGiuaChung) { HuyQuanLySp(); DongMoiWorkerTienTrinh(); DongCuaSoHoSoXem(); return; }
        var tcs = _xemThoatTcs;
        try { _quanLySpCts?.Cancel(); } catch { /* bỏ qua */ }
        if (tcs is null || !_xemDangMo) { DongCuaSoHoSoXem(); return; }
        _ = Task.Run(async () =>
        {
            try { await Task.WhenAny(tcs.Task, Task.Delay(HanChoXoaLiveDung)).ConfigureAwait(false); } catch { /* bỏ qua */ }
            XemLaneUi.XepHang(() =>
            {
                try { if (NganXemDangDung) { Log(null, "[Tự xoá SP đang bán] hết hạn chờ lượt xoá kết thúc — đóng cửa sổ."); DongCuaSoHoSoXem(); } } catch { /* best-effort */ }
            });
        });
    }

    /// <summary>Thoát app: nếu đang giữa lượt xoá thì huỷ lượt và CHỜ có hạn (<see cref="HanChoXoaLiveKhiThoat"/>) lượt thoát hẳn (Brave đóng bởi chính khung) — không treo thoát quá hạn đó.</summary>
    private void ChoLuotXoaKhiThoat()
    {
        try
        {
            if (!DangXoaLiveGiuaChung) { return; }
            var tcs = _xemThoatTcs;
            try { _quanLySpCts?.Cancel(); } catch { /* bỏ qua */ }
            if (tcs is null || !_xemDangMo) { return; }
            try { tcs.Task.Wait(HanChoXoaLiveKhiThoat); } catch { /* bỏ qua */ }
        }
        catch { /* thoát: nuốt */ }
    }
}
