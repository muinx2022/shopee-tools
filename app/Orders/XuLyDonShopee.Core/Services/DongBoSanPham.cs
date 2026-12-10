using System.Globalization;
using System.Text;
using System.Text.Json;

namespace XuLyDonShopee.Core.Services;

// "Đồng bộ SP" sau check đơn mỗi shop (plans/2026-11-30-dong-bo-sp-sau-check-don.md, đổi sang ĐỌC DẦN theo plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md) — PHẦN THUẦN của module Đơn hàng:
// kiểu dữ liệu SP, đọc gói của extension (một trang / một lần kiểm), luật xác minh shop, luật tự ghép, chia phần đẩy Hub. Module này KHÔNG tham chiếu
// `Shopee.Core` nên mọi kiểu ở đây là bản RIÊNG; shell Suite (OrdersModuleHost.HubPush.cs) dịch sang DTO của Hub.

/// <summary>Một SP như extension đọc được (hoặc như Hub đang giữ) (đã chuẩn hoá ở <c>seller-sync-core.js</c>). <see cref="VariationsJson"/> = mảng nhóm
/// phân loại ở dạng JSON thô (null = không có / quá lớn).</summary>
public sealed record SanPhamAnhChup(
    long ItemId, string? Name, string? ParentSku, string? Status, long? PriceMin, long? PriceMax, long? Stock,
    string? CoverImage, string? VariationsJson, DateTimeOffset? CreatedAt, DateTimeOffset? ModifiedAt);

/// <summary>Một phần của lượt đẩy lên Hub (tương ứng MỘT lần <c>POST seller-shops/{shopId}/sync</c>). <see cref="TuoiQuanSatMs"/> (đọc dần, tuỳ chọn) = TUỔI (mili giây, đo bằng đồng hồ của App, lúc gửi)
/// của lúc App ĐỌC các SP của phần này từ Shopee — Hub tự tính <c>observedAt = now() − tuổi</c> bằng đồng hồ của Hub (SP mất / gỡ cứng SAU lúc đó thì Hub bỏ qua, không cho sống lại). KHÔNG gửi giờ tuyệt đối:
/// đồng hồ máy app lệch Hub vài phút thì giờ tuyệt đối làm Hub bỏ sót / bỏ nhầm SP (vòng sửa 2, C2).</summary>
public sealed record PhanDaySanPham(
    string SyncId, int Part, bool Final, string? ShopName, long? ShopUserId,
    IReadOnlyList<string>? CompleteStatuses, IReadOnlyList<SanPhamAnhChup> Items, long? TuoiQuanSatMs = null);

/// <summary>Kết quả đẩy MỘT phần. <see cref="Finalized"/> = Hub đã CHỐT lượt (chỉ phần cuối mới có thể true).
/// <para><see cref="LoiDuongTruyen"/> (vòng sửa 1, S4) phân biệt HAI loại lỗi khi <c>Ok = false</c>: <c>true</c> = lỗi ĐƯỜNG TRUYỀN / Hub sập (mạng, 5xx, 401/403, 408, 429,
/// hết giờ) — mọi shop sau cũng sẽ hỏng ⇒ App tắt đồng bộ SP cho hết vòng; <c>false</c> = Hub từ chối RIÊNG dữ liệu của shop này (4xx khác: 400/409/422…) hoặc lỗi DỮ LIỆU khi dựng /
/// serialize yêu cầu ⇒ không tắt vòng. <b>Cả hai đều được TÍNH lần thử (vòng sửa 2, T1):</b> SP đã được đọc trọn từ Shopee rồi mới đẩy lỗi — hoàn lần thử ở đây là mỗi vòng đọc lại
/// Shopee mà sổ không đổi.</para>
/// <para><see cref="DaBoQua"/> = số SP Hub BỎ QUA nhờ <see cref="PhanDaySanPham.TuoiQuanSatMs"/>; <c>null</c> = phản hồi của Hub KHÔNG có trường <c>skipped</c> ⇒ Hub cũ chưa có luật chống sống lại SP vừa xoá (vòng sửa 2, C7).</para></summary>
public sealed record KetQuaDayPhanSp(bool Ok, bool Finalized, string? Loi, bool LoiDuongTruyen = false, int? DaBoQua = null);

/// <summary>Yêu cầu CHỐT lượt đọc dần (lệnh riêng <c>POST seller-shops/{shopId}/doc-dan-chot</c>): <see cref="TuoiBatDauMs"/> = TUỔI (mili giây, đồng hồ của App) của lúc lượt đọc BẮT ĐẦU — Hub tính
/// <c>asOf = now() − tuổi</c> bằng đồng hồ của Hub rồi ghi <c>last_sync_at = asOf</c> (vòng sửa 2, C2: không gửi giờ tuyệt đối), <see cref="IdMat"/> = SP đã kiểm "không còn" đủ luật (Hub chỉ đánh mất đúng
/// các id này), <see cref="TrangThaiDaQuet"/> = các trạng thái đã quét đủ.</summary>
public sealed record YeuCauChotDocDan(string SyncId, long TuoiBatDauMs, IReadOnlyList<long> IdMat, IReadOnlyList<string> TrangThaiDaQuet);

/// <summary>Kết cục lệnh chốt phía Hub (hook <c>ChotDocDanLenHub</c>): ThanhCong (finalized) · HubMoiHon (Product Man / máy khác đã chốt sau <c>asOf</c>) · ShopChuaCo (Hub chưa có dòng shop — chưa đẩy gì) ·
/// HubChuaHoTro (Hub CHƯA deploy lệnh chốt) · LoiRieng (Hub từ chối riêng dữ liệu shop) · LoiDuongTruyen (mạng / 5xx / 401 / 403 / 404 lạ / 408 / 429 / hết giờ).</summary>
public enum KetCucChotTrenHub { ThanhCong, HubMoiHon, ShopChuaCo, HubChuaHoTro, LoiRieng, LoiDuongTruyen }

/// <summary>Kết quả lệnh chốt: <see cref="SoMat"/> = số SP Hub vừa đánh mất; <see cref="MocHubUtc"/> = <c>lastSyncAt</c> khi HubMoiHon; <see cref="Loi"/> = lý do khi LoiRieng / LoiDuongTruyen.</summary>
public sealed record KetQuaChotDocDan(KetCucChotTrenHub Loai, int SoMat = 0, DateTime? MocHubUtc = null, string? Loi = null);

/// <summary>Một seller shop như Hub giữ (GET seller-shops). <see cref="SoSpConLai"/> = tổng SP còn trên Hub (mọi trạng thái).
/// <see cref="SoTheoTrangThai"/> = số SP còn THEO trạng thái ("live", "draft"…; null = hook không cho biết). <see cref="SoLive"/> là số SP ĐANG BÁN Hub giữ —
/// null = không biết (không đối chiếu được ⇒ không đẩy, xem <see cref="DongBoSanPham.LyDoTuChoiTheoSoLive"/>).</summary>
public sealed record SellerShopTrenHub(
    long ShopId, string? Name, DateTimeOffset? LastSyncAt, long? OrdersShopId, long SoSpConLai,
    IReadOnlyDictionary<string, long>? SoTheoTrangThai = null)
{
    public long? SoLive => SoTheoTrangThai is null ? null : SoTheoTrangThai.GetValueOrDefault("live");
}

/// <summary>Kết quả pha 1 (<c>readSyncShop</c>): <c>shop_info</c> của shop đang mở — shop_id + tên đọc được.</summary>
public sealed record KetQuaDocShop(bool Ok, string? Loai, string? Loi, long ShopId, string? ShopName);

/// <summary>Một shop bên check đơn trên Hub (GET seller-shops/orders-shops).</summary>
public sealed record ShopCheckDonTrenHub(long Id, string Name, string? Username);

/// <summary>Một dòng <c>account_shops</c> rút gọn cho <see cref="DongBoSanPham.XacMinhShop"/>. <see cref="ShopId"/> = shop_id kiểu "vào thẳng" (có thể null);
/// <see cref="SpShopId"/> = shop_id đã xác minh qua đường đồng bộ SP (có thể null).</summary>
public sealed record DongShopTaiKhoan(string ShopLogin, string? ShopName, string? ShopId, string? SpShopId);

/// <summary>Kết quả xác minh: <see cref="Loi"/> khác null khi từ chối (nói rõ cả hai bên). <see cref="TenKhop"/> = <c>shop_info.name</c> khớp tên đăng nhập hoặc tên
/// hiển thị DUY NHẤT của tài khoản — điều kiện để được TỰ GHÉP (đẩy thì chỉ cần shop_id trùng bản đã lưu; vòng sửa 1, S1).</summary>
public readonly record struct KetQuaXacMinhShop(bool DuocPhep, string? Loi, bool TenKhop = false);

public enum KetQuaTuGhep
{
    /// <summary>GHÉP: seller shop ↔ <see cref="PhanQuyetTuGhep.OrdersShopId"/>.</summary>
    Ghep,

    /// <summary>Seller shop đã có ghép (của người dùng hoặc lần trước) — KHÔNG BAO GIỜ ghi đè.</summary>
    DaCoGhep,

    /// <summary>Đã tự ghép một lần rồi (người dùng bỏ ghép thì không ghép lại).</summary>
    DaTuGhepTruocDo,

    /// <summary>Hub không liệt kê seller shop này (chưa chốt lượt đồng bộ nào?).</summary>
    KhongThaySellerShop,

    /// <summary>Chưa có dòng shop check đơn nào mang đúng username — báo danh chạy nền chưa xong: lần sau thử lại.</summary>
    ChuaCoDongTrenHub,

    /// <summary>Hơn một dòng trùng username — không đoán.</summary>
    NhieuUngVien,

    /// <summary>Ứng viên đang được seller shop KHÁC ghép — không giành.</summary>
    UngVienDaCoNguoiGhep,
}

public readonly record struct PhanQuyetTuGhep(KetQuaTuGhep Kq, long? OrdersShopId);

/// <summary>
/// PHẦN THUẦN của bước "Đồng bộ SP": đọc gói extension, xác minh shop trước khi đẩy, luật tự ghép, chia phần đẩy Hub.
/// Mọi luật ở đây đều theo nguyên tắc "KHÔNG CHẮC THÌ KHÔNG ĐẨY, KHÔNG GHÉP": đẩy SP vào nhầm shop làm Hub đánh dấu SP thật là "không còn"
/// và bộ lọc SP ế xoá nhầm hàng thật.
/// </summary>
public static class DongBoSanPham
{
    // ── Hằng có tên ─────────────────────────────────────────────────────────────────────────────────────────

    public const string LoiTamBeo = "429";
    public const string LoiBiChan = "403";
    public const string LoiCaptcha = "captcha";
    public const string LoiDangNhap = "dang-nhap";
    public const string LoiQuaGio = "qua-gio";
    public const string LoiMatTab = "mat-tab";
    public const string LoiNgoaiSeller = "ngoai-seller";
    public const string LoiDocThieu = "doc-thieu";
    public const string LoiChanBot = "chan-bot";
    public const string LoiKhacShop = "khac-shop";

    /// <summary>Con trỏ trang không dùng được nữa (Shopee trả code ≠ 0 với con trỏ cũ / trang rỗng mà còn con trỏ / con trỏ lặp) — xem <c>readProductPage</c>.</summary>
    public const string LoiConTro = "con-tro";
    public const string LoiKhac = "khac";

    /// <summary>Mọi mã <c>loai</c> hợp lệ của gói lỗi (khớp <c>LOAI_LOI_DONG_BO</c> trong <c>flow-product-sync.js</c>).</summary>
    public static readonly IReadOnlyList<string> CacLoaiLoi =
        [LoiTamBeo, LoiBiChan, LoiCaptcha, LoiDangNhap, LoiChanBot, LoiQuaGio, LoiMatTab, LoiNgoaiSeller, LoiDocThieu, LoiKhacShop, LoiConTro, LoiKhac];

    /// <summary>Số SP tối đa mỗi PHẦN đẩy Hub (Hub nhận tới 10.000; chia nhỏ cho body vừa phải qua tunnel — khớp <c>PART_SIZE</c> của seller-sync).</summary>
    public const int TranSpMoiPhanHub = 2000;

    /// <summary>Hai trạng thái PHẢI có trong <c>completeStatuses</c>: ảnh chụp thiếu một trong hai thì Hub không đánh dấu "không còn" đủ — và
    /// quan trọng hơn: đó là dấu hiệu extension đã đổi hành vi, không đẩy.</summary>
    private static readonly string[] CacTrangThaiBatBuoc = ["live", "draft"];

    /// <summary>
    /// Lỗi nào thì KHÔNG nên đụng Shopee nữa trong phần còn lại của vòng, TẮT NGAY (vòng sửa 2, T8): <c>429, 403, captcha, dang-nhap, chan-bot</c> — những lỗi mà
    /// shop kế tiếp (cùng trình duyệt, cùng phiên) chắc chắn dính y hệt, và nã thêm request vào một Seller Centre đang nghi bot chỉ tệ thêm.
    /// KHÔNG tắt (lỗi của riêng shop / tab): <c>mat-tab, ngoai-seller, doc-thieu, khac-shop</c>. <c>khac</c> và <c>qua-gio</c> xem <see cref="LaLoiLapThiTatVong"/>.
    /// </summary>
    public static bool LaLoiTatVongNgay(string? loai)
        => loai is LoiTamBeo or LoiBiChan or LoiCaptcha or LoiDangNhap or LoiChanBot;

    /// <summary>
    /// Lỗi của RIÊNG shop nhưng nếu lặp lại ở hai shop LIÊN TIẾP trong một vòng thì coi là lỗi chung và tắt vòng (vòng sửa 2, T8): <c>khac</c> và <c>qua-gio</c>. Một shop
    /// hỏng riêng lẻ (gói lỗi lạ, hết giờ một lần) không được cướp lượt của 15 shop còn lại.
    /// </summary>
    public static bool LaLoiLapThiTatVong(string? loai) => loai is LoiKhac or LoiQuaGio;

    /// <summary>
    /// Lỗi mà Shopee KHÔNG trả lời bình thường nên không nói được gì về "hai shop liên tiếp" (vòng sửa 3, U4): <c>mat-tab</c>, <c>ngoai-seller</c>, <c>doc-thieu</c> — bộ đếm lỗi lặp
    /// (<see cref="LaLoiLapThiTatVong"/>) được GIỮ NGUYÊN (không tăng, không về 0). Mọi kết cục còn lại không thuộc nhóm lặp (<c>khac-shop</c>, thành công, xác minh từ chối…) đưa bộ đếm về 0.
    /// </summary>
    public static bool LaLoiGiuNguyenDem(string? loai) => loai is LoiMatTab or LoiNgoaiSeller or LoiDocThieu;

    /// <summary>Câu mô tả ngắn cho người đọc của từng mã lỗi.</summary>
    public static string MoTaLoi(string? loai) => loai switch
    {
        LoiTamBeo => "Shopee giới hạn tần suất (429)",
        LoiBiChan => "Shopee chặn lệnh (403)",
        LoiCaptcha => "gặp trang xác minh/captcha",
        LoiDangNhap => "chưa đăng nhập Seller Centre",
        LoiChanBot => "Shopee nghi bot và chặn (HTTP 418 / mã lỗi chặn)",
        LoiKhacShop => "tab đang đứng ở shop KHÁC shop cần đọc",
        LoiQuaGio => "hết thời gian",
        LoiMatTab => "mất tab shop",
        LoiNgoaiSeller => "tab không ở Seller Centre",
        LoiDocThieu => "đọc danh sách SP chưa đủ",
        LoiConTro => "con trỏ trang không dùng được nữa",
        _ => "lỗi",
    };

    /// <summary>Loại lạ ⇒ <see cref="LoiKhac"/>.</summary>
    public static string ChuanLoai(string? loai) => loai is not null && CacLoaiLoi.Contains(loai) ? loai : LoiKhac;

    public static KetQuaTrangSp LoiTrang(string? loai, string loi)
        => new(false, ChuanLoai(loai), loi, [], null, null, 0, 0, 0, 0, null);

    public static KetQuaKiemSp LoiKiem(string? loai, string loi) => new(false, ChuanLoai(loai), loi, null, null);

    // ── Đọc gói của extension ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Đọc gói <c>productPage</c> (<paramref name="duLieu"/> = JSON <c>data</c>): <c>{ok:true, items, next, pageInfo, total, size, soDong, soKhongDocDuoc, soThieuKhoaSku}</c> hoặc <c>{ok:false, loai, error}</c>.
    /// KHÔNG BAO GIỜ ném. Gói thiếu / sai dạng ⇒ lỗi (không có dữ liệu trang). Dòng SP không đọc được <c>itemId</c> ⇒ lỗi cả trang (extension đã lọc dòng không đọc được rồi — dòng lọt tới đây là dữ liệu hỏng).
    /// </summary>
    public static KetQuaTrangSp PhanTichTrang(string? duLieu)
    {
        if (string.IsNullOrWhiteSpace(duLieu))
        {
            return LoiTrang(LoiKhac, "extension không trả dữ liệu trang SP");
        }

        try
        {
            using var doc = JsonDocument.Parse(duLieu);
            var goc = doc.RootElement;
            if (goc.ValueKind != JsonValueKind.Object)
            {
                return LoiTrang(LoiKhac, "gói trang SP không phải object");
            }

            if (!(goc.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True))
            {
                return LoiTrang(DocChuoi(goc, "loai"), DocChuoi(goc, "error") ?? "extension báo lỗi đọc trang SP (không kèm lý do)");
            }

            if (!goc.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                return LoiTrang(LoiKhac, "gói trang SP không có danh sách items");
            }

            var items = new List<SanPhamAnhChup>();
            if (!ThemSanPham(arr, items, new HashSet<long>(), out var loiSp))
            {
                return LoiTrang(LoiKhac, loiSp!);
            }

            string? tiep = null;
            if (goc.TryGetProperty("next", out var nx))
            {
                if (nx.ValueKind == JsonValueKind.String)
                {
                    tiep = string.IsNullOrEmpty(nx.GetString()) ? null : nx.GetString();
                }
                else if (nx.ValueKind == JsonValueKind.Number && nx.TryGetInt64(out var so))
                {
                    tiep = so.ToString(CultureInfo.InvariantCulture);
                }
            }

            var size = goc.TryGetProperty("size", out var sz) && LaSoNguyen(sz, out var s) && s is > 0 and < 100_000 ? (int)s : 0;
            return new KetQuaTrangSp(true, null, null, items, tiep, DocSo(goc, "total"), size, DocSoNguyenKep(goc, "soDong"),
                DocSoNguyenKep(goc, "soKhongDocDuoc"), DocSoNguyenKep(goc, "soThieuKhoaSku"), DocChuoi(goc, "pageInfo"));
        }
        catch (Exception ex)
        {
            return LoiTrang(LoiKhac, "gói trang SP không đọc được: " + ex.Message);
        }
    }

    /// <summary>Đọc gói <c>productCheck</c>: <c>{ok:true, ton:true|false|null, code}</c> hoặc <c>{ok:false, loai, error}</c>. KHÔNG BAO GIỜ ném; thiếu / sai dạng ⇒ <c>Ton = null</c> (không biết) — KHÔNG BAO GIỜ suy ra "không còn" từ gói hỏng.</summary>
    public static KetQuaKiemSp PhanTichKiem(string? duLieu)
    {
        if (string.IsNullOrWhiteSpace(duLieu))
        {
            return new KetQuaKiemSp(true, null, null, null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(duLieu);
            var goc = doc.RootElement;
            if (goc.ValueKind != JsonValueKind.Object)
            {
                return new KetQuaKiemSp(true, null, null, null, null);
            }

            if (!(goc.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True))
            {
                return LoiKiem(DocChuoi(goc, "loai"), DocChuoi(goc, "error") ?? "extension báo lỗi kiểm SP (không kèm lý do)");
            }

            bool? ton = goc.TryGetProperty("ton", out var t) && (t.ValueKind == JsonValueKind.True || t.ValueKind == JsonValueKind.False) ? t.ValueKind == JsonValueKind.True : null;
            int? code = goc.TryGetProperty("code", out var c) && LaSoNguyen(c, out var cn) && cn >= int.MinValue && cn <= int.MaxValue ? (int)cn : null;
            return new KetQuaKiemSp(true, null, null, ton, code, DinhDangTrangThai(goc));
        }
        catch (Exception)
        {
            return new KetQuaKiemSp(true, null, null, null, null);
        }
    }

    /// <summary>Định dạng khoá <c>trangThai</c> của gói <c>productCheck</c> (object phẳng vài trường vô hướng) thành <c>{status:4, deleted:false}</c> để ghi nhật ký; không có / hỏng ⇒ null. Chỉ số / boolean / chuỗi ngắn, tối đa 10 khoá (đề phòng extension cũ gửi thừa).</summary>
    internal static string? DinhDangTrangThai(JsonElement goc)
    {
        if (!goc.TryGetProperty("trangThai", out var tt) || tt.ValueKind != JsonValueKind.Object) { return null; }
        var cac = new List<string>();
        foreach (var p in tt.EnumerateObject())
        {
            if (cac.Count >= 10) { break; }
            var v = p.Value;
            switch (v.ValueKind)
            {
                case JsonValueKind.Number: cac.Add(p.Name + ":" + v.GetRawText()); break;
                case JsonValueKind.True: cac.Add(p.Name + ":true"); break;
                case JsonValueKind.False: cac.Add(p.Name + ":false"); break;
                case JsonValueKind.String when (v.GetString()?.Length ?? 99) <= 40: cac.Add(p.Name + ":\"" + v.GetString() + "\""); break;
            }
        }

        return cac.Count == 0 ? null : "{" + string.Join(", ", cac) + "}";
    }

    private static int DocSoNguyenKep(JsonElement e, string ten)
        => DocSo(e, ten) is { } n && n >= 0 && n <= int.MaxValue ? (int)n : 0;

    /// <summary>
    /// Đọc gói pha 1 (<c>productShop</c>): <c>{ok:true, shopId, shopName}</c> hoặc <c>{ok:false, loai, error}</c>. KHÔNG BAO GIỜ ném. Thiếu / sai shop_id ⇒ lỗi.
    /// </summary>
    public static KetQuaDocShop PhanTichShop(string? duLieu)
    {
        static KetQuaDocShop L(string loai, string loi) => new(false, CacLoaiLoi.Contains(loai) ? loai : LoiKhac, loi, 0, null);

        if (string.IsNullOrWhiteSpace(duLieu))
        {
            return L(LoiKhac, "extension không trả thông tin shop");
        }

        try
        {
            using var doc = JsonDocument.Parse(duLieu);
            var goc = doc.RootElement;
            if (goc.ValueKind != JsonValueKind.Object)
            {
                return L(LoiKhac, "gói thông tin shop không phải object");
            }

            if (!(goc.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True))
            {
                return L(DocChuoi(goc, "loai") ?? LoiKhac, DocChuoi(goc, "error") ?? "extension báo lỗi đọc shop (không kèm lý do)");
            }

            if (!goc.TryGetProperty("shopId", out var idEl) || !LaSoNguyen(idEl, out var shopId) || shopId <= 0)
            {
                return L(LoiKhac, "gói thông tin shop thiếu shop_id hợp lệ");
            }

            return new KetQuaDocShop(true, null, null, shopId, DocChuoi(goc, "shopName"));
        }
        catch (Exception ex)
        {
            return L(LoiKhac, "gói thông tin shop không đọc được: " + ex.Message);
        }
    }

    private static bool ThemSanPham(JsonElement mang, List<SanPhamAnhChup> dich, HashSet<long> daThay, out string? loi)
    {
        loi = null;
        foreach (var e in mang.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("itemId", out var idEl) || !LaSoNguyen(idEl, out var id) || id <= 0)
            {
                loi = "danh sách SP có dòng không đọc được itemId — không đẩy";
                return false;
            }

            if (!daThay.Add(id))
            {
                continue; // trùng itemId giữa các phần: giữ bản đầu (Hub cũng khử trùng)
            }

            string? bienThe = null;
            if (e.TryGetProperty("variations", out var v) && v.ValueKind == JsonValueKind.Array)
            {
                // Vòng sửa 2, T1: phân loại có surrogate lẻ (\ud83d không có nửa sau) KHÔNG serialize được lên Hub — bỏ RIÊNG biến thể của SP đó (Hub chỉ lưu để xem),
                // không để một SP làm hỏng cả shop (trước đây lỗi này bị coi là "lỗi đường truyền": hoàn lần thử vô hạn và tắt cả vòng).
                var tho = v.GetRawText();
                bienThe = CoSurrogateLe(tho) ? null : tho;
            }

            dich.Add(new SanPhamAnhChup(
                id, DocChuoi(e, "name"), DocChuoi(e, "parentSku"), DocChuoi(e, "status"),
                DocSo(e, "priceMin"), DocSo(e, "priceMax"), DocSo(e, "stock"), DocChuoi(e, "coverImage"),
                bienThe, DocThoiGian(e, "createdAt"), DocThoiGian(e, "modifiedAt")));
        }

        return true;
    }

    /// <summary><c>TryGetInt64</c> NÉM <see cref="InvalidOperationException"/> khi phần tử không phải số — gói của extension là dữ liệu NGOÀI, không được tin kiểu.</summary>
    private static bool LaSoNguyen(JsonElement e, out long n)
    {
        n = 0;
        return e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out n);
    }

    private static string? DocChuoi(JsonElement e, string ten)
    {
        if (!e.TryGetProperty(ten, out var v) || v.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? s;
        try
        {
            s = v.GetString();
        }
        catch (InvalidOperationException)
        {
            // Chuỗi UTF-16 hỏng (surrogate lẻ, vd tên SP cắt đôi một emoji): thay đúng ký tự lẻ bằng U+FFFD, GIỮ phần còn lại — vòng sửa 2, T1. (Bản trước bỏ cả trường ⇒ SP mất tên.)
            s = GiaiMaChuoiThoThayLe(v.GetRawText());
        }

        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    /// <summary>Chuỗi JSON thô (đã escape) có chứa surrogate CAO (\uD800–\uDBFF) không đi liền surrogate THẤP (\uDC00–\uDFFF), hoặc surrogate thấp đứng một mình không.</summary>
    internal static bool CoSurrogateLe(string jsonTho)
    {
        for (var i = 0; i < jsonTho.Length; i++)
        {
            if (jsonTho[i] != '\\')
            {
                continue;
            }

            if (!TryDocU(jsonTho, i, out var u))
            {
                i++; // \" \\ \/ \n … : bỏ ký tự đi sau dấu gạch chéo
                continue;
            }

            if (u is >= 0xD800 and <= 0xDBFF)
            {
                if (TryDocU(jsonTho, i + 6, out var thap) && thap is >= 0xDC00 and <= 0xDFFF)
                {
                    i += 11; // đủ cặp: bỏ qua cả hai
                    continue;
                }

                return true;
            }

            if (u is >= 0xDC00 and <= 0xDFFF)
            {
                return true;
            }

            i += 5;
        }

        return false;
    }

    /// <summary><paramref name="s"/>[<paramref name="i"/>..] có phải <c>\uXXXX</c> (bốn chữ số hex) không.</summary>
    private static bool TryDocU(string s, int i, out int giaTri)
    {
        giaTri = 0;
        return i >= 0 && i + 6 <= s.Length && s[i] == '\\' && s[i + 1] == 'u'
               && int.TryParse(s.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out giaTri);
    }

    /// <summary>Giải mã literal chuỗi JSON thô (có nháy hai đầu) sang chuỗi .NET, THAY surrogate lẻ bằng U+FFFD (cặp surrogate đủ đôi được giữ nguyên).</summary>
    internal static string GiaiMaChuoiThoThayLe(string tho)
    {
        var noi = tho.Length >= 2 && tho[0] == '"' && tho[^1] == '"' ? tho[1..^1] : tho;
        var sb = new StringBuilder(noi.Length);
        for (var i = 0; i < noi.Length; i++)
        {
            var c = noi[i];
            if (c != '\\' || i + 1 >= noi.Length)
            {
                sb.Append(char.IsSurrogate(c) ? '\uFFFD' : c);
                continue;
            }

            if (TryDocU(noi, i, out var u))
            {
                if (u is >= 0xD800 and <= 0xDBFF && TryDocU(noi, i + 6, out var thap) && thap is >= 0xDC00 and <= 0xDFFF)
                {
                    sb.Append((char)u).Append((char)thap);
                    i += 11;
                }
                else
                {
                    sb.Append(u is >= 0xD800 and <= 0xDFFF ? '\uFFFD' : (char)u);
                    i += 5;
                }

                continue;
            }

            var k = noi[++i];
            sb.Append(k switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => k });   // \" \\ \/ giữ nguyên ký tự
        }

        return sb.ToString();
    }

    private static long? DocSo(JsonElement e, string ten)
        => e.TryGetProperty(ten, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    private static DateTimeOffset? DocThoiGian(JsonElement e, string ten)
        => DocChuoi(e, ten) is { } s
           && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)
            ? t
            : null;

    // ── Chia phần đẩy Hub ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Chia danh sách SP thành các phần ≤ <paramref name="tran"/>; LUÔN có ít nhất MỘT phần (shop 0 SP vẫn phải đẩy một phần cuối rỗng để Hub
    /// chốt — nhưng xem <see cref="LyDoTuChoiTheoSoLive"/>: ảnh chụp 0 SP đang bán chỉ được đẩy khi Hub cũng đang giữ 0 SP đang bán).
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<SanPhamAnhChup>> ChiaPhanDayHub(IReadOnlyList<SanPhamAnhChup> items, int tran = TranSpMoiPhanHub)
    {
        var co = Math.Max(1, tran);
        var phan = new List<IReadOnlyList<SanPhamAnhChup>>();
        for (var i = 0; i == 0 || i < items.Count; i += co)
        {
            phan.Add(items.Skip(i).Take(co).ToList());
        }

        return phan;
    }

    /// <summary>Hub đang giữ từ chừng này SP ĐANG BÁN trở lên thì ảnh chụp mà số SP đang bán tụt xuống dưới <see cref="TyLeLiveToiThieu"/> bị từ chối.</summary>
    public const int NguongHubGiuLiveDeSoTyLe = 10;

    /// <summary>Tỉ lệ tối thiểu (ảnh live / Hub live) khi Hub giữ ≥ <see cref="NguongHubGiuLiveDeSoTyLe"/> SP đang bán.</summary>
    public const double TyLeLiveToiThieu = 0.5;

    /// <summary>
    /// <b>CHỐT CHỐNG ẢNH CHỤP HỎNG</b> (vòng sửa 1, S3): xét RIÊNG số SP ĐANG BÁN (live). Chốt một ảnh live thiếu là Hub đánh dấu "không còn" mọi SP live không có mặt, rồi
    /// bộ lọc SP ế xoá nhầm hàng thật. Từ chối khi: Hub không cho biết số live (không đối chiếu được ⇒ KHÔNG đẩy); Hub giữ live ≥ 1 mà ảnh live = 0; Hub giữ live ≥ 10 mà
    /// ảnh live &lt; 50%. Bản nháp KHÔNG xét (số nháp tụt về 0 là bình thường sau khi đăng/xoá nháp). Trả <c>null</c> = được; ngược lại câu lỗi nói HAI con số và hướng dẫn.
    /// </summary>
    public static string? LyDoTuChoiTheoSoLive(int soLiveTrenAnh, long? soLiveHubGiu)
    {
        const string HuongDan = "Nếu đúng là đã xoá bớt SP đang bán thì bấm \"Đồng bộ SP\" của extension Product Man để chốt lại.";
        if (soLiveHubGiu is null)
        {
            return "Không biết Hub đang giữ bao nhiêu SP đang bán của shop này nên không đối chiếu được ảnh chụp (" + soLiveTrenAnh + " SP đang bán) — không đẩy. " + HuongDan;
        }

        var hub = soLiveHubGiu.Value;
        if (hub >= 1 && soLiveTrenAnh == 0)
        {
            return $"Ảnh chụp có 0 SP đang bán nhưng Hub đang giữ {hub} — nghi đọc hỏng, không đẩy. " + HuongDan;
        }

        if (hub >= NguongHubGiuLiveDeSoTyLe && soLiveTrenAnh < hub * TyLeLiveToiThieu)
        {
            return $"Ảnh chụp chỉ có {soLiveTrenAnh} SP đang bán, ít hơn một nửa số Hub đang giữ ({hub}) — nghi đọc thiếu, không đẩy. " + HuongDan;
        }

        return null;
    }

    // ── Xác minh shop trước khi đẩy ─────────────────────────────────────────────────────────────────────────

    /// <summary>Chuẩn so tên: bỏ hoa thường, cắt đầu/cuối, gộp khoảng trắng lặp, chuẩn Unicode (dấu tiếng Việt).</summary>
    public static string ChuanTen(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        var truocLaCach = false;
        foreach (var ch in s.Normalize(NormalizationForm.FormC).Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!truocLaCach) { sb.Append(' '); }
                truocLaCach = true;
            }
            else
            {
                sb.Append(char.ToLowerInvariant(ch));
                truocLaCach = false;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// XÁC MINH ảnh chụp có đúng là của shop này không — TRƯỚC khi đẩy. Từ chối (không đẩy gì) khi:
    /// <list type="bullet">
    /// <item><c>snapshot.shopId</c> khác <c>account_shops.shop_id</c> đã lưu (kiểu vào thẳng), hoặc khác <c>sp_shop_id</c> đã lưu;</item>
    /// <item><c>snapshot.shopId</c> đã là <c>sp_shop_id</c> (hoặc shop_id) của dòng shop KHÁC cùng tài khoản;</item>
    /// <item>chưa có <c>sp_shop_id</c> mà tên <c>shop_info.name</c> không khớp: khớp = bằng <c>shop_login</c>, hoặc bằng <c>shop_name</c> khi
    /// <c>shop_name</c> đó là DUY NHẤT trong tài khoản (CHỈ kiểu subaccount — xem ghi chú ở thân hàm). Kiểu vào thẳng đã có <c>shop_id</c> trùng thì ĐẨY được không cần tên,
    /// nhưng <see cref="KetQuaXacMinhShop.TenKhop"/> (điều kiện để TỰ GHÉP) chỉ bật khi tên bằng <c>shop_login</c>.</item>
    /// </list>
    /// Mọi lời từ chối nói RÕ cả hai bên (đọc được gì / đã lưu gì).
    /// </summary>
    public static KetQuaXacMinhShop XacMinhShop(
        long snapShopId, string? snapTen, DongShopTaiKhoan shop, IReadOnlyList<DongShopTaiKhoan> cacShopCuaTaiKhoan)
    {
        var docDuoc = $"shop_id {snapShopId}, tên \"{snapTen ?? "(không có)"}\"";
        var cuaMinh = $"shop \"{shop.ShopLogin}\"" + (string.IsNullOrWhiteSpace(shop.ShopName) ? "" : $" (tên hiển thị \"{shop.ShopName}\")");
        var id = snapShopId.ToString(CultureInfo.InvariantCulture);

        // Tên khớp (độc lập với việc được phép ĐẨY): quyết định có được TỰ GHÉP không.
        var ten = ChuanTen(snapTen);
        // ⚠ Tên HIỂN THỊ chỉ là bằng chứng ĐỘC LẬP khi shop thuộc kiểu subaccount (tên lấy từ dòng của trang chọn shop, KHÁC nguồn với shop_info.name). Kiểu "vào thẳng"
        // (dòng có account_shops.shop_id) thì shop_name CHÍNH LÀ shop_info.name đã đọc lúc báo danh — so shop_info.name với nó là so một thứ với bản sao của chính nó, luôn
        // "khớp", kể cả khi đăng nhập NHẦM shop. Vào thẳng chỉ khớp tên khi bằng tên đăng nhập (shop_login).
        var tenHienThi = ChuanId(shop.ShopId) is null ? ChuanTen(shop.ShopName) : string.Empty;
        var tenKhop = ten.Length > 0
            && (ten == ChuanTen(shop.ShopLogin)
                || (tenHienThi.Length > 0 && ten == tenHienThi && cacShopCuaTaiKhoan.Count(s => ChuanTen(s.ShopName) == tenHienThi) == 1));

        var shopIdVaoThang = ChuanId(shop.ShopId);
        if (shopIdVaoThang is not null && shopIdVaoThang != id)
        {
            return Tu($"Tab đang đọc {docDuoc} KHÁC shop_id {shopIdVaoThang} đã lưu của {cuaMinh} — không đẩy.");
        }

        var spShopId = ChuanId(shop.SpShopId);
        if (spShopId is not null && spShopId != id)
        {
            return Tu($"Tab đang đọc {docDuoc} KHÁC shop_id {spShopId} đã xác minh trước đó cho {cuaMinh} — không đẩy.");
        }

        foreach (var khac in cacShopCuaTaiKhoan)
        {
            if (string.Equals(khac.ShopLogin, shop.ShopLogin, StringComparison.Ordinal))
            {
                continue;
            }

            if (ChuanId(khac.SpShopId) == id || ChuanId(khac.ShopId) == id)
            {
                return Tu($"Tab đang đọc {docDuoc} đã là shop_id của shop KHÁC trong tài khoản (\"{khac.ShopLogin}\") — không đẩy cho {cuaMinh}.");
            }
        }

        if (spShopId is not null || shopIdVaoThang is not null)
        {
            return new(true, null, tenKhop); // shop_id trùng bản đã lưu/đã xác minh — đủ chắc để ĐẨY, không cần so tên (nhưng TenKhop vẫn báo để quyết định GHÉP)
        }

        if (ten.Length == 0)
        {
            return Tu($"Tab đang đọc {docDuoc}: không có tên shop để đối chiếu với {cuaMinh} — không đẩy.");
        }

        if (tenKhop)
        {
            return new(true, null, true);
        }

        return Tu($"Tab đang đọc {docDuoc} KHÔNG khớp {cuaMinh}: tên không bằng tên đăng nhập"
                  + (tenHienThi.Length > 0 ? ", và không bằng tên hiển thị duy nhất của shop" : "") + " — không đẩy.");

        static KetQuaXacMinhShop Tu(string loi) => new(false, loi, false);
    }

    private static string? ChuanId(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ── Tự ghép ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Có TỰ GHÉP seller shop <paramref name="sellerShopId"/> với một shop check đơn không. Danh sách phải là bản ĐỌC TƯƠI từ Hub.
    /// Ứng viên = dòng shop check đơn có <c>username</c> bằng <paramref name="shopLogin"/> (bỏ hoa thường, cắt trắng). KHÔNG BAO GIỜ ghi đè ghép đã có.
    /// Thứ tự: không thấy seller shop → đã có ghép → đã tự ghép một lần → ứng viên (0 → chưa có dòng; &gt;1 → mơ hồ) → ứng viên đang được
    /// seller shop khác ghép → GHÉP.
    /// </summary>
    public static PhanQuyetTuGhep QuyetDinhTuGhep(
        long sellerShopId, bool daTuGhep, string shopLogin,
        IReadOnlyList<SellerShopTrenHub>? sellerShops, IReadOnlyList<ShopCheckDonTrenHub>? ordersShops)
    {
        var dong = sellerShops?.FirstOrDefault(s => s.ShopId == sellerShopId);
        if (dong is null)
        {
            return new(KetQuaTuGhep.KhongThaySellerShop, null);
        }

        if (dong.OrdersShopId is not null)
        {
            return new(KetQuaTuGhep.DaCoGhep, null);
        }

        if (daTuGhep)
        {
            return new(KetQuaTuGhep.DaTuGhepTruocDo, null);
        }

        var nhan = ChuanTen(shopLogin);
        var ungVien = nhan.Length == 0
            ? new List<ShopCheckDonTrenHub>()
            : (ordersShops ?? []).Where(o => ChuanTen(o.Username) == nhan).ToList();
        if (ungVien.Count == 0)
        {
            return new(KetQuaTuGhep.ChuaCoDongTrenHub, null);
        }

        if (ungVien.Count > 1)
        {
            return new(KetQuaTuGhep.NhieuUngVien, null);
        }

        var ung = ungVien[0];
        if (sellerShops!.Any(s => s.ShopId != sellerShopId && s.OrdersShopId == ung.Id))
        {
            return new(KetQuaTuGhep.UngVienDaCoNguoiGhep, null);
        }

        return new(KetQuaTuGhep.Ghep, ung.Id);
    }
}
