using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>Vòng chạy của "Tự động Product Man"</b> (plans/2026-12-11-tu-dong-chay-tiep-theo-vong.md): mỗi (tài khoản, việc) có MỘT vòng lưu bền — các shop ĐÃ TỚI LƯỢT trong vòng đang dở.
/// Shop "đã tới lượt" khi kết quả là <c>Ok</c> (kể cả cảnh báo) HOẶC Shopee từ chối riêng shop đó (<c>rate-limit</c> / <c>forbidden</c> — đã hoãn/thử lại, chạy lại ở VÒNG SAU), TRỪ shop mà kết quả
/// làm dừng cả lượt (<see cref="KetQuaQuanLySp.ShopGayDung"/>). Lỗi THƯỜNG (extension hết giờ, gửi lệnh lỗi, "sai shop", trình duyệt đóng…) KHÔNG đánh dấu: lượt sau của cùng vòng chạy lại shop đó, theo thứ tự picker.
/// Lượt chạy hết danh sách mà không dừng sớm thì vòng kết thúc (xoá trạng thái), lượt kế bắt đầu vòng mới từ shop đầu. Chốt chống kẹt: <see cref="NguongKetVong"/> lượt dừng liền ở một shop mà không tiến thêm shop nào ⇒ kết thúc vòng.
/// Hàm thuần ở đây (<see cref="TinhLaDaToiLuot"/>, <see cref="ChonShopTheoVong"/>, <see cref="QuyetDinhSauLuot"/>, <see cref="CapNhatSoLanDungKhongTien"/>, <see cref="CauShopBiTuChoi"/>) có bảng test; kho bền là <see cref="KhoVongTuDong"/>.
/// </summary>
internal static class VongTuDong
{
    /// <summary>Tên tệp trạng thái vòng trong <see cref="IXemLaneServices.ThuMucTrangThai"/>.</summary>
    internal const string TenTep = "tu-dong-vong.json";

    /// <summary>Các việc có vòng: Đồng bộ / Gắn video / Xoá bản nháp / Upload sản phẩm. <see cref="ViecQuanLySp.XoaSpDangBan"/> chạy theo bảng mục tiêu của yêu cầu xoá (đã có trạng thái bền riêng) nên KHÔNG có vòng.</summary>
    internal static bool CoVong(ViecQuanLySp viec) => viec is ViecQuanLySp.DongBo or ViecQuanLySp.Video or ViecQuanLySp.XoaNhap or ViecQuanLySp.UploadSp;

    /// <summary>
    /// Kết quả chọn shop cho lượt: danh sách chạy, có phải vòng MỚI không (không shop nào bị bỏ qua), số shop bỏ qua vì đã tới lượt trong vòng,
    /// và <paramref name="DaTungHetShopHienCo"/> = vòng cũ CÓ khoá nhưng mọi shop hiện có đều đã tới lượt (khác với "chỉ còn khoá của shop đã biến mất" hay vòng trống).
    /// </summary>
    internal sealed record KetQuaChon(IReadOnlyList<ShopListItem> Chay, bool VongMoi, int SoBoQua, bool DaTungHetShopHienCo = false);

    /// <summary>
    /// PURE — danh sách shop SẼ chạy = các shop vừa đọc mà khoá (<see cref="OrdersBridgeSession.KhoaShop"/>) CHƯA nằm trong <paramref name="daToiLuot"/>, giữ đúng thứ tự picker.
    /// Khoá RỖNG hoặc khoá xuất hiện NHIỀU HƠN MỘT LẦN trong danh sách hiện tại (hai shop cùng nhãn picker — không phân biệt được) KHÔNG BAO GIỜ bị bỏ qua: luôn chạy mọi shop mang khoá đó.
    /// Vòng trống, hoặc không shop nào bị bỏ qua (kể cả mọi shop hiện có đều đã tới lượt, hoặc chỉ còn khoá của shop đã biến mất) ⇒ vòng MỚI: chạy tất cả. Shop mới xuất hiện giữa vòng ⇒ chưa tới lượt ⇒ chạy; shop đã biến mất ⇒ bỏ qua.
    /// </summary>
    internal static KetQuaChon ChonShopTheoVong(IReadOnlyList<ShopListItem> shops, IReadOnlyCollection<string> daToiLuot)
    {
        var set = daToiLuot as ISet<string> ?? new HashSet<string>(daToiLuot, StringComparer.Ordinal);
        var soLan = shops.GroupBy(OrdersBridgeSession.KhoaShop, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        bool BoQua(ShopListItem s)
        {
            var k = OrdersBridgeSession.KhoaShop(s);
            return !string.IsNullOrEmpty(k) && soLan[k] == 1 && set.Contains(k);
        }
        var chay = shops.Where(s => !BoQua(s)).ToList();
        var soBoQua = shops.Count - chay.Count;
        if (chay.Count == 0) { return new KetQuaChon(shops.ToList(), true, 0, DaTungHetShopHienCo: set.Count > 0); }
        if (soBoQua == 0) { return new KetQuaChon(shops.ToList(), true, 0); }
        return new KetQuaChon(chay, false, soBoQua);
    }

    /// <summary>
    /// PURE — kết quả MỘT shop có tính là "đã tới lượt trong vòng" không: <c>Ok</c> (kể cả <c>CanhBao</c>), hoặc lỗi <c>Loai</c> "rate-limit" / "forbidden" (Shopee từ chối riêng shop — đã hoãn / thử lại cuối lượt).
    /// Lỗi thường (<c>Loai</c> null hoặc loại khác) ⇒ false: lượt sau của vòng chạy lại. Quy ước khi kết quả thử lại thay kết quả cũ: shop đã được đánh dấu vì 429/403 thì GIỮ dấu cho tới hết vòng
    /// (thử lại lại gặp lỗi thường cũng không bỏ dấu); thử lại <c>Ok</c> thì gỡ khỏi danh sách "bị từ chối".
    /// </summary>
    internal static bool TinhLaDaToiLuot(KetQuaQuanLySpMotShop mot) => mot.Ok || mot.Loai is "rate-limit" or "forbidden";

    /// <summary>Số lượt LIỀN dừng sớm mà không đánh dấu thêm shop nào khiến vòng bị coi là kẹt và kết thúc. 3 (không phải 2) để hai lần dừng tạm thời toàn tài khoản (Product Man chưa sẵn sàng, captcha) không làm mất vị trí chạy tiếp.</summary>
    internal const int NguongKetVong = 3;

    /// <summary>
    /// PURE — bộ đếm <c>SoLanDungKhongTien</c> sau một lượt: lượt đánh dấu thêm ít nhất một shop ⇒ 0; lượt DỪNG SỚM (<c>LyDoDung</c> / <c>Loi</c> / captcha — dù có hay không <c>ShopGayDung</c>) mà không đánh dấu thêm shop nào ⇒ +1;
    /// lượt khác (người dùng Dừng, hết danh sách…) không có tiến mà cũng không dừng sớm ⇒ giữ nguyên (huỷ không tăng, không đặt lại).
    /// </summary>
    internal static int CapNhatSoLanDungKhongTien(int cu, bool daDanhDauThem, bool dungSom)
        => daDanhDauThem ? 0 : dungSom ? cu + 1 : cu;

    /// <summary>PURE — câu nói Shopee từ chối bao nhiêu shop trong vòng này (tên giới hạn như <c>CauTongKet</c>: 3 tên đầu rồi "… (+N)"); rỗng khi không có.</summary>
    internal static string CauShopBiTuChoi(IReadOnlyCollection<string> tenShopBiTuChoi)
    {
        if (tenShopBiTuChoi.Count == 0) { return string.Empty; }
        return $"Shopee từ chối {tenShopBiTuChoi.Count} shop trong vòng này (429/403): " + string.Join("; ", tenShopBiTuChoi.Take(3))
            + (tenShopBiTuChoi.Count > 3 ? $"; … (+{tenShopBiTuChoi.Count - 3})" : string.Empty) + " — sẽ chạy lại ở vòng sau.";
    }

    /// <summary>PURE — câu nói các shop lỗi THƯỜNG (không phải Shopee từ chối) ở lượt hết danh sách: không đánh dấu, vòng kết thúc nên chạy lại ở vòng sau. Rỗng khi không có.</summary>
    internal static string CauShopLoiThuong(IReadOnlyCollection<string> tenShopLoi)
    {
        if (tenShopLoi.Count == 0) { return string.Empty; }
        return $"{tenShopLoi.Count} shop lỗi (không xong): " + string.Join("; ", tenShopLoi.Take(3))
            + (tenShopLoi.Count > 3 ? $"; … (+{tenShopLoi.Count - 3})" : string.Empty) + " — sẽ chạy lại ở vòng sau.";
    }

    /// <summary>
    /// PURE — sau lượt: vòng KẾT THÚC (xoá trạng thái) khi lượt chạy hết danh sách mà không dừng sớm — không bị huỷ, không <c>LyDoDung</c>, không <c>Loi</c>, không captcha — dù còn shop lỗi
    /// (shop lỗi vĩnh viễn không được giữ vòng kẹt mãi). Mọi trường hợp khác (Dừng / huỷ / dừng sớm / lỗi trước khi chạy shop nào) ⇒ GIỮ vòng.
    /// </summary>
    internal static bool QuyetDinhSauLuot(bool biHuy, KetQuaQuanLySp kq)
        => !biHuy && !kq.Captcha && kq.LyDoDung is null && kq.Loi is null;

    /// <summary>
    /// Ghi kết quả MỘT shop vào vòng theo luật <see cref="TinhLaDaToiLuot"/> (lỗi thường ⇒ không ghi). Trả true khi shop MỚI được đánh dấu (chưa có trong vòng).
    /// Host và test Core dùng CHUNG hàm này nên luật không thể lệch nhau.
    /// </summary>
    internal static bool GhiKetQuaShop(KhoVongTuDong kho, long accountId, ViecQuanLySp viec, KetQuaQuanLySpMotShop mot, DateTime bayGioUtc)
        => TinhLaDaToiLuot(mot) && kho.GhiToiLuot(accountId, viec, mot.ShopLogin, bayGioUtc, mot.ShopName, mot.Ok);

    /// <summary>Đầu lượt: đọc vòng, chọn shop (<see cref="ChonShopTheoVong"/>), mở (và ghi) vòng mới nếu cần; <paramref name="dongLog"/> = dòng log đầu lượt (chưa có tiền tố).</summary>
    internal static KetQuaChon ChonVaGhiVong(KhoVongTuDong kho, long accountId, ViecQuanLySp viec, IReadOnlyList<ShopListItem> shops, DateTime bayGioUtc, out string dongLog, bool danhSachDayDu = true)
    {
        var ten = viec.TenViec();
        var vong = kho.Doc(accountId, viec);
        var chon = ChonShopTheoVong(shops, vong?.DaXong ?? Array.Empty<string>());
        if (!danhSachDayDu && chon.VongMoi && vong is not null && vong.DaXong.Count > 0)
        {
            if (chon.DaTungHetShopHienCo)
            {
                dongLog = $"{ten}: bảng chọn shop chưa đọc đủ các trang ({shops.Count} shop) và các shop đọc được đều đã chạy trong vòng — giữ nguyên vòng để lần chạy sau chạy tiếp các trang còn lại.";
                return new KetQuaChon(Array.Empty<ShopListItem>(), VongMoi: false, SoBoQua: shops.Count, DaTungHetShopHienCo: true);
            }
            var luc = vong.BatDau.ToLocalTime().ToString("HH:mm dd/MM", System.Globalization.CultureInfo.InvariantCulture);
            dongLog = $"{ten}: bảng chọn shop chưa đọc đủ các trang ({shops.Count} shop) — giữ nguyên vòng đang dở ({vong.DaXong.Count} shop đã chạy từ vòng bắt đầu {luc}) và chạy {chon.Chay.Count} shop chưa tới lượt ở các trang vừa đọc.";
            return new KetQuaChon(chon.Chay, VongMoi: false, SoBoQua: chon.SoBoQua, DaTungHetShopHienCo: false);
        }
        if (chon.VongMoi)
        {
            kho.BatDauVongMoi(accountId, viec, bayGioUtc);
            dongLog = $"{ten}: vòng mới — {shops.Count} shop" + (chon.DaTungHetShopHienCo ? " (vòng trước: mọi shop hiện có đều đã tới lượt)." : ".");
        }
        else
        {
            var luc = vong!.BatDau.ToLocalTime().ToString("HH:mm dd/MM", System.Globalization.CultureInfo.InvariantCulture);
            dongLog = $"{ten}: chạy tiếp vòng dở — còn {chon.Chay.Count}/{shops.Count} shop, {chon.SoBoQua} shop đã chạy từ lượt trước (vòng bắt đầu {luc}), bắt đầu từ {chon.Chay[0].ShopName}."
                + (viec == ViecQuanLySp.XoaNhap ? " Lượt này chỉ xoá bản nháp của các shop còn lại trong vòng, không phải mọi shop." : string.Empty);
        }
        return chon;
    }

    /// <summary>
    /// Cuối lượt có vòng; trả dòng log (chưa có tiền tố). <paramref name="shopGayDung"/> (từ <see cref="KetQuaQuanLySp.ShopGayDung"/>, hoặc <c>OrdersBridgeSession.ShopGayDungLuotNay</c> khi lượt bị huỷ) được bỏ khỏi các shop đã tới lượt — lượt sau bắt đầu lại ở đó.
    /// Chốt chống kẹt: lượt dừng SỚM (có hay không shop gây dừng) mà không đánh dấu thêm shop nào (<paramref name="daDanhDauThem"/> = false) tăng bộ đếm; tới <see cref="NguongKetVong"/> thì kết thúc vòng. <paramref name="nguoiDungHuy"/> = người dùng Dừng (không tăng, không đặt lại).
    /// <paramref name="ketThuc"/> (theo <see cref="QuyetDinhSauLuot"/>): hết vòng thì xoá trạng thái. Còn dở: số "còn N shop" lấy từ CHÍNH <see cref="ChonShopTheoVong"/> của lượt sau (luôn khớp dòng đầu lượt sau);
    /// nếu hàm đó cho "vòng mới" thì cũng xoá trạng thái (đúng như câu log). <paramref name="kq"/> null khi lượt bị huỷ.
    /// </summary>
    internal static string KetThucLuot(KhoVongTuDong kho, long accountId, ViecQuanLySp viec, IReadOnlyList<ShopListItem> shopHienCo, bool ketThuc, string? shopGayDung, bool daDanhDauThem, KetQuaQuanLySp? kq, bool nguoiDungHuy = false, bool danhSachDayDu = true)
    {
        var ten = viec.TenViec();
        ketThuc = ketThuc && danhSachDayDu;
        var coLoiDungSom = kq is not null && (kq.Captcha || kq.LyDoDung is not null || kq.Loi is not null);
        var dungSom = !nguoiDungHuy && ((!ketThuc && danhSachDayDu && kq is not null) || (!danhSachDayDu && coLoiDungSom));   // dừng sớm = có kết quả mà không chạy hết (LyDoDung / Loi / captcha); khi thiếu trang chỉ tính khi thật sự có lỗi dừng sớm
        var coShopGay = !string.IsNullOrEmpty(shopGayDung);
        if (coShopGay) { kho.BoToiLuot(accountId, viec, shopGayDung!); }
        var vong = kho.Doc(accountId, viec);
        var cauTuChoi = CauShopBiTuChoi((vong?.BiTuChoi.Values ?? Enumerable.Empty<string>()).ToList());
        static string Them(string c) => string.IsNullOrEmpty(c) ? string.Empty : " " + c;
        if (ketThuc)
        {
            var loiThuong = kq is null ? new List<string>() : kq.Shops.Where(s => !TinhLaDaToiLuot(s)).Select(s => s.ShopName).ToList();
            kho.Xoa(accountId, viec);
            return $"{ten}: hết vòng — lần chạy sau bắt đầu vòng mới." + Them(cauTuChoi) + Them(CauShopLoiThuong(loiThuong));
        }
        var n = kho.CapNhatSoLanDungKhongTien(accountId, viec, daDanhDauThem, dungSom);
        if (dungSom && n >= NguongKetVong)
        {
            var tenKet = coShopGay ? (shopHienCo.FirstOrDefault(s => OrdersBridgeSession.KhoaShop(s) == shopGayDung)?.ShopName ?? shopGayDung) : null;
            kho.Xoa(accountId, viec);
            return $"{ten}: vòng bị kẹt — {n} lượt liền dừng sớm mà không chạy thêm được shop nào" + (tenKet is null ? string.Empty : $" (lần cuối dừng ở shop {tenKet})")
                + " — kết thúc vòng, lần chạy sau bắt đầu vòng mới từ shop đầu." + Them(cauTuChoi);
        }
        var chon = ChonShopTheoVong(shopHienCo, vong?.DaXong ?? Array.Empty<string>());
        if (!chon.VongMoi) { return $"{ten}: vòng còn dở {chon.Chay.Count} shop — lần chạy sau chạy tiếp." + Them(cauTuChoi); }
        if (vong is not null && vong.DaXong.Count > 0)
        {
            if (!danhSachDayDu)
            {
                return $"{ten}: bảng chọn shop chưa đọc đủ các trang (mới thấy {shopHienCo.Count} shop) — giữ vòng để lần chạy sau chạy tiếp các trang còn lại." + Them(cauTuChoi);
            }
            kho.Xoa(accountId, viec);   // trạng thái phải khớp câu log: lượt sau là vòng mới
            return (chon.DaTungHetShopHienCo
                ? $"{ten}: không còn shop nào chưa tới lượt trong vòng — lần chạy sau bắt đầu vòng mới."
                : $"{ten}: không có shop nào của vòng bỏ qua được ở lượt sau (vd chỉ còn shop trùng nhãn, hoặc shop đã biến mất) — lần chạy sau bắt đầu vòng mới từ shop đầu.") + Them(cauTuChoi);
        }
        return $"{ten}: chưa shop nào của vòng xong — lần chạy sau chạy lại từ shop đầu.";
    }
}

/// <summary>Vòng đang dở của một (tài khoản, việc): lúc bắt đầu (UTC) + khoá các shop đã tới lượt. Bản sao khi đọc.</summary>
/// <param name="BiTuChoi">Khoá shop → tên hiển thị của các shop đã tới lượt NHƯNG bị Shopee từ chối (429/403) chứ không Ok; gỡ khi shop sau đó Ok.</param>
/// <param name="SoLanDungKhongTien">Số lượt liền dừng sớm (có hay không shop gây dừng) mà không đánh dấu thêm shop nào (chốt chống kẹt).</param>
internal sealed record VongDo(DateTime BatDau, IReadOnlyCollection<string> DaXong, IReadOnlyDictionary<string, string> BiTuChoi, int SoLanDungKhongTien);

/// <summary>
/// Kho trạng thái vòng: bộ nhớ + tệp <c>tu-dong-vong.json</c> (ghi tệp tạm rồi đổi tên, cùng cách <c>tu-xoa-sp-trang-thai.json</c>). Tệp hỏng / không đọc được ⇒ coi như chưa có vòng, không ném.
/// Không có thư mục (null) ⇒ chỉ nhớ trong bộ nhớ của host. Có khoá để gọi từ nhiều luồng (kết quả từng shop về từ luồng bất kỳ).
/// Mọi thay đổi đều được ghi tệp ngay; ghi lỗi (tệp bị khoá…) thì nhớ lại và ghi lại ở thao tác kế tiếp, kẻo vòng đã kết thúc trong bộ nhớ lại "sống dậy" từ tệp cũ sau khi khởi động lại.
/// Trường JSON <c>DaXong</c> mang nghĩa "đã tới lượt trong vòng" (giữ tên cho tương thích).
/// </summary>
internal sealed class KhoVongTuDong
{
    private sealed class MucVong
    {
        public long AccountId { get; set; }
        public string Viec { get; set; } = string.Empty;
        public DateTime BatDau { get; set; }
        public List<string> DaXong { get; set; } = new();
        public Dictionary<string, string> BiTuChoi { get; set; } = new();
        public int SoLanDungKhongTien { get; set; }
    }

    private sealed class TepVong
    {
        public List<MucVong?>? Vong { get; set; } = new();
    }

    private readonly Func<string?> _thuMuc;
    private readonly Action<string> _ghiLog;
    private readonly object _khoa = new();
    private Dictionary<(long, string), MucVong>? _vong;
    private bool _canLuuLai;

    /// <param name="thuMuc">Cho biết thư mục lưu (null / rỗng = không ghi tệp).</param>
    /// <param name="ghiLog">Nhận câu lỗi đọc / ghi tệp (chỉ để lại dấu vết).</param>
    public KhoVongTuDong(Func<string?> thuMuc, Action<string> ghiLog) { _thuMuc = thuMuc; _ghiLog = ghiLog; }

    /// <summary>Lần ghi tệp gần nhất còn lỗi, chờ thao tác kế tiếp ghi lại (test soi).</summary>
    internal bool CanLuuLai { get { lock (_khoa) { return _canLuuLai; } } }

    private string? DuongDan()
    {
        try
        {
            var t = _thuMuc();
            return string.IsNullOrWhiteSpace(t) ? null : Path.Combine(t, VongTuDong.TenTep);
        }
        catch { return null; }
    }

    private Dictionary<(long, string), MucVong> Nap()
    {
        if (_vong is not null) { return _vong; }
        var d = new Dictionary<(long, string), MucVong>();
        try
        {
            var p = DuongDan();
            if (p is not null && File.Exists(p))
            {
                var tep = JsonSerializer.Deserialize<TepVong>(File.ReadAllText(p));
                foreach (var m in tep?.Vong ?? new List<MucVong?>())
                {
                    if (m is null || string.IsNullOrWhiteSpace(m.Viec)) { continue; }
                    m.DaXong = (m.DaXong ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                    m.BiTuChoi = (m.BiTuChoi ?? new Dictionary<string, string>()).Where(kv => !string.IsNullOrWhiteSpace(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value ?? kv.Key);
                    if (m.SoLanDungKhongTien < 0) { m.SoLanDungKhongTien = 0; }
                    d[(m.AccountId, m.Viec)] = m;
                }
            }
        }
        catch (Exception ex)
        {
            d.Clear();
            _ghiLog("[Tự động Product Man] không đọc được trạng thái vòng đã lưu (coi như chưa có vòng): " + ex.Message);
        }
        return _vong = d;
    }

    /// <summary>Ghi tệp. Lỗi ⇒ nhớ <see cref="_canLuuLai"/> để thao tác sau ghi lại. GỌI TRONG KHOÁ.</summary>
    private void Luu()
    {
        try
        {
            var p = DuongDan();
            if (p is null || _vong is null) { _canLuuLai = false; return; }
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            var tam = p + ".tmp";
            File.WriteAllText(tam, JsonSerializer.Serialize(new TepVong { Vong = _vong.Values.Cast<MucVong?>().ToList() }));
            File.Move(tam, p, overwrite: true);
            _canLuuLai = false;
        }
        catch (Exception ex)
        {
            _canLuuLai = true;
            _ghiLog("[Tự động Product Man] không lưu được trạng thái vòng (sẽ thử ghi lại ở lần sau): " + ex.Message);
        }
    }

    /// <summary>Đầu mỗi thao tác: lần ghi trước lỗi thì ghi lại bộ nhớ hiện tại. GỌI TRONG KHOÁ, sau <see cref="Nap"/>.</summary>
    private void GhiLaiNeuCan()
    {
        if (_canLuuLai) { Luu(); }
    }

    private static (long, string) Khoa(long accountId, ViecQuanLySp viec) => (accountId, viec.ToString());

    /// <summary>Vòng đang dở (bản sao); null = chưa có vòng.</summary>
    public VongDo? Doc(long accountId, ViecQuanLySp viec)
    {
        lock (_khoa)
        {
            var d = Nap();
            GhiLaiNeuCan();
            return d.TryGetValue(Khoa(accountId, viec), out var m) ? new VongDo(m.BatDau, m.DaXong.ToList(), new Dictionary<string, string>(m.BiTuChoi), m.SoLanDungKhongTien) : null;
        }
    }

    /// <summary>Bắt đầu vòng mới (bỏ vòng cũ nếu có) và GHI TỆP ngay — bộ nhớ và tệp không được lệch nhau.</summary>
    public void BatDauVongMoi(long accountId, ViecQuanLySp viec, DateTime batDauUtc)
    {
        lock (_khoa)
        {
            var d = Nap();
            d[Khoa(accountId, viec)] = new MucVong { AccountId = accountId, Viec = viec.ToString(), BatDau = batDauUtc };
            Luu();
        }
    }

    /// <summary>
    /// Ghi NGAY shop <paramref name="khoaShop"/> đã tới lượt trong vòng (tạo vòng nếu chưa có). <paramref name="ok"/> false ⇒ shop bị Shopee từ chối: nhớ tên <paramref name="tenShop"/> để báo cuối vòng;
    /// <paramref name="ok"/> true ⇒ gỡ tên đó. Trả true khi shop MỚI được đánh dấu (chưa có trong vòng) — để biết lượt có tiến thêm không.
    /// </summary>
    public bool GhiToiLuot(long accountId, ViecQuanLySp viec, string khoaShop, DateTime bayGioUtc, string? tenShop = null, bool ok = true)
    {
        if (string.IsNullOrWhiteSpace(khoaShop)) { return false; }
        lock (_khoa)
        {
            var d = Nap();
            GhiLaiNeuCan();
            if (!d.TryGetValue(Khoa(accountId, viec), out var m))
            {
                m = new MucVong { AccountId = accountId, Viec = viec.ToString(), BatDau = bayGioUtc };
                d[Khoa(accountId, viec)] = m;
            }
            var moi = !m.DaXong.Contains(khoaShop, StringComparer.Ordinal);
            if (moi) { m.DaXong.Add(khoaShop); }
            var doiTen = ok ? m.BiTuChoi.Remove(khoaShop) : !m.BiTuChoi.TryGetValue(khoaShop, out var tenCu) || tenCu != (tenShop ?? khoaShop);
            if (!ok) { m.BiTuChoi[khoaShop] = tenShop ?? khoaShop; }
            if (moi || doiTen) { Luu(); }
            return moi;
        }
    }

    /// <summary>Bỏ shop <paramref name="khoaShop"/> khỏi các shop đã tới lượt (shop mà kết quả làm dừng cả lượt: lượt sau bắt đầu lại ở đó). Ghi tệp ngay nếu có đổi.</summary>
    public void BoToiLuot(long accountId, ViecQuanLySp viec, string khoaShop)
    {
        lock (_khoa)
        {
            var d = Nap();
            GhiLaiNeuCan();
            if (d.TryGetValue(Khoa(accountId, viec), out var m))
            {
                var doi = m.DaXong.RemoveAll(x => string.Equals(x, khoaShop, StringComparison.Ordinal)) > 0;
                doi |= m.BiTuChoi.Remove(khoaShop);   // shop sẽ chạy lại ngay lượt sau ⇒ không còn "bị từ chối trong vòng này"
                if (doi) { Luu(); }
            }
        }
    }

    /// <summary>Cập nhật bộ đếm chống kẹt sau lượt (xem <see cref="VongTuDong.CapNhatSoLanDungKhongTien"/>) và ghi tệp; trả giá trị mới (0 nếu chưa có vòng).</summary>
    public int CapNhatSoLanDungKhongTien(long accountId, ViecQuanLySp viec, bool daDanhDauThem, bool dungSom)
    {
        lock (_khoa)
        {
            var d = Nap();
            GhiLaiNeuCan();
            if (!d.TryGetValue(Khoa(accountId, viec), out var m)) { return 0; }
            var moi = VongTuDong.CapNhatSoLanDungKhongTien(m.SoLanDungKhongTien, daDanhDauThem, dungSom);
            if (moi != m.SoLanDungKhongTien) { m.SoLanDungKhongTien = moi; Luu(); }
            return moi;
        }
    }

    /// <summary>Kết thúc vòng: xoá trạng thái (bộ nhớ + tệp).</summary>
    public void Xoa(long accountId, ViecQuanLySp viec)
    {
        lock (_khoa)
        {
            var d = Nap();
            if (d.Remove(Khoa(accountId, viec))) { Luu(); } else { GhiLaiNeuCan(); }
        }
    }
}
