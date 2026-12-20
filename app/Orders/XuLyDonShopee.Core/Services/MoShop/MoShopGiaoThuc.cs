using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace XuLyDonShopee.Core.Services.MoShop;

/// <summary>
/// Các <c>code</c> của dòng <c>result</c> trong hợp đồng "Mở shop" (plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md §3).
/// Chuỗi KHỚP TỪNG CHỮ với phía Product Man — đổi một chữ là hai app nói hai thứ tiếng; có test khoá bằng bộ JSON mẫu dùng chung.
/// </summary>
public static class MoShopMa
{
    /// <summary>Đã mở đúng shop (đã so shop_id với shop_info).</summary>
    public const string Ok = "ok";
    /// <summary>Đã mở shop nhưng KHÔNG đọc được shop_info để xác minh (ok=true).</summary>
    public const string OpenedUnverified = "opened-unverified";
    /// <summary>Không tự bấm được "Chi tiết" — đã tô sáng dòng shop trên picker (ok=true).</summary>
    public const string Highlighted = "highlighted";
    /// <summary>Không tô sáng được — cửa sổ để ở picker (ok=false).</summary>
    public const string AtPicker = "at-picker";
    public const string NotFound = "not-found";
    public const string Ambiguous = "ambiguous";
    public const string WrongShop = "wrong-shop";
    /// <summary>Lát cắt khác đang giữ cầu nối (hoặc một lượt mở shop khác đang chạy).</summary>
    public const string Busy = "busy";
    /// <summary>Gói Flash Sale đang chạy.</summary>
    public const string Flash = "flash";
    public const string Captcha = "captcha";
    public const string NeedLogin = "need-login";
    public const string Cancelled = "cancelled";
    public const string Error = "error";
    public const string BadRequest = "bad-request";

    /// <summary>Mọi code của hợp đồng (thứ tự như hợp đồng) — test duyệt hết.</summary>
    public static readonly IReadOnlyList<string> TatCa =
    [
        Ok, OpenedUnverified, Highlighted, AtPicker, NotFound, Ambiguous, WrongShop, Busy, Flash, Captcha, NeedLogin, Cancelled, Error, BadRequest,
    ];

    /// <summary>Code nào có <c>ok=true</c>: <see cref="Ok"/>, <see cref="OpenedUnverified"/>, <see cref="Highlighted"/>.</summary>
    public static bool LaThanhCong(string code) => code is Ok or OpenedUnverified or Highlighted;
}

/// <summary>Giá trị của trường <c>entry</c> (lối vào shop).</summary>
public static class MoShopLoiVao
{
    /// <summary>Tài khoản "vào thẳng banhang" (kiểu <c>VaoThang</c>).</summary>
    public const string TrucTiep = "truc-tiep";
    /// <summary>Qua tài khoản phụ (kiểu <c>Subaccount</c>: bấm "Chi tiết" trên picker).</summary>
    public const string Subacc = "subacc";
}

/// <summary>
/// Yêu cầu từ Product Man: <c>{"v":1,"op":"query"|"open","sellerShopId":123,"ordersUsername":"sub.a"|null,"ordersName":"Shop A"|null}</c>.
/// <c>OrdersUsername/OrdersName</c> lấy từ shop check đơn đã ghép trên Hub (không ghép thì null).
/// </summary>
public sealed record MoShopYeuCau(string Op, long SellerShopId, string? OrdersUsername, string? OrdersName, string? YDinh = null, long? PmAccountId = null)
{
    public const string OpQuery = "query";
    public const string OpOpen = "open";

    /// <summary>Giá trị của trường tuỳ chọn <c>intent</c> trong dòng yêu cầu: "Mở shop để xoá" — sau khi mở đúng shop, chuyển cửa sổ sang danh sách SP đang bán kèm cờ để extension Product Man mở sẵn bảng xoá. Thiếu / giá trị lạ ⇒ null (mở shop như cũ).</summary>
    public const string YDinhXoaSp = "xoa-sp";
}

/// <summary>
/// Dòng <c>result</c>: <c>{"v":1,"type":"result","ok","code","message","entry","account","stopsCheck","closesWindow","windowOpen","pendingRun","running"}</c>.
/// <para><b>Từ 2026-12 <see cref="StopsCheck"/> LUÔN <c>false</c></b> — cửa sổ xem chạy ở hồ sơ Brave riêng + cổng riêng, không dừng check đơn / KM / Flash; <see cref="ClosesWindow"/> = đang có cửa sổ xem (sẽ bị thay);
/// mã <c>flash</c> không còn được trả (hằng <c>MoShopMa.Flash</c> giữ để tương thích); <see cref="PendingRun"/>/<see cref="Running"/> luôn <c>null</c>. Các mô tả dưới đây là hợp đồng cũ, giữ cho client cũ.</para>
/// <para><c>query</c>: <see cref="StopsCheck"/> = đang có phiên check đơn (mở shop sẽ DỪNG nó), <see cref="ClosesWindow"/> = đang có cửa sổ để lại (sẽ bị đóng); <see cref="WindowOpen"/> luôn <c>null</c>.
/// <c>open</c>: <see cref="ClosesWindow"/> = lượt này đã đóng một cửa sổ cũ (đo ngay trước khi mượn hồ sơ); <b>Z3</b> — <see cref="WindowOpen"/> = SAU lượt này còn một cửa sổ Brave để lại không
/// (<c>true</c>/<c>false</c>; <c>null</c> = chưa kết luận được, vd không tìm thấy tài khoản / yêu cầu hỏng) và <see cref="StopsCheck"/> = check đơn CÒN đang bị dừng vì cửa sổ đó
/// (không còn cửa sổ thì <c>false</c>: lượt trả hồ sơ đã chạy lại check đơn). Trường <c>windowOpen</c> TUỲ CHỌN với người nhận: thiếu / không phải bool ⇒ coi là <c>null</c> (cũng như trường lạ, bỏ qua).
/// <b>N5</b> — <c>stopsCheck</c> của <c>open</c> chỉ tính phiên check đơn THẬT SỰ bị dừng (chạy / xếp hàng / đã bị lượt mượn tạm dừng chờ cửa sổ), KHÔNG tính lượt HẸN chạy lại (nó chưa dừng gì).</para>
/// <para><b>N5/N11 — chỉ <c>query</c>, TUỲ CHỌN với người nhận (thiếu / sai kiểu ⇒ <c>null</c>):</b> <see cref="PendingRun"/> = giờ <c>"HH:mm"</c> check đơn đang hẹn chạy lại (có lượt hẹn sống VÀ biết mốc; không thì <c>null</c>);
/// <see cref="Running"/> = có phiên check đơn THẬT SỰ đang chạy / xếp hàng / đã bị tạm dừng chờ cửa sổ (<c>true</c>/<c>false</c>). Hai trường này để Product Man phân biệt "chỉ có lượt hẹn" với "đang chạy thật".
/// Kết quả <c>open</c> và các lỗi sớm: <c>null</c>.</para>
/// </summary>
public sealed record MoShopTraLoi(
    bool Ok, string Code, string Message, string? Entry, string? Account, bool StopsCheck, bool ClosesWindow, bool? WindowOpen = null,
    string? PendingRun = null, bool? Running = null)
{
    /// <summary>Dựng một kết quả, <c>ok</c> suy ra từ <paramref name="code"/> (<see cref="MoShopMa.LaThanhCong"/>) — không có đường nào đặt ok lệch code.</summary>
    public static MoShopTraLoi Tao(
        string code, string message, string? entry = null, string? account = null, bool stopsCheck = false, bool closesWindow = false, bool? windowOpen = null,
        string? pendingRun = null, bool? running = null)
        => new(MoShopMa.LaThanhCong(code), code, message, entry, account, stopsCheck, closesWindow, windowOpen, pendingRun, running);
}

/// <summary>Cầu nối giữa server pipe (Core) và ViewModel (App): <c>query</c> không đổi gì trên máy; <c>open</c> mở shop thật.</summary>
public interface IMoShopXuLy
{
    /// <summary>Trả lời <c>query</c>. Không ném (lỗi bất ngờ → code <c>error</c>).</summary>
    Task<MoShopTraLoi> HoiAsync(MoShopYeuCau yeuCau, CancellationToken ct);

    /// <summary>
    /// Chạy <c>open</c>. <paramref name="tienDo"/> nhận các câu tiến độ (có thể gọi từ mọi luồng). Trả ĐÚNG MỘT kết quả ở mọi lối ra;
    /// không ném (lỗi bất ngờ → code <c>error</c>).
    /// </summary>
    Task<MoShopTraLoi> MoAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct);
}

/// <summary>
/// HỢP ĐỒNG pipe "Mở shop" giữa Product Man (client) và app check đơn (server): tên pipe, đọc/ghi dòng JSON, giới hạn.
/// <para>Một kết nối: client gửi MỘT dòng JSON UTF-8 kết thúc <c>\n</c> (≤ 8 KB) → server trả 0..n dòng <c>progress</c> (chỉ <c>open</c>) rồi ĐÚNG MỘT dòng
/// <c>result</c> (≤ 8 KB/dòng), rồi đóng. Trường lạ bỏ qua; <c>v</c> khác 1 → <c>bad-request</c>. Không token/mật khẩu/cookie trong dòng nào.</para>
/// </summary>
public static class MoShopGiaoThuc
{
    public const int PhienBan = 1;

    /// <summary>Tiền tố tên pipe; đuôi là 16 ký tự hex HOA đầu của SHA256(UTF-8(SID chuỗi của user Windows)).</summary>
    public const string TienToTenPipe = "ShopeeCheckDon.MoShop.v1.";

    /// <summary>Trần một dòng (byte, không tính <c>\n</c>) — cả yêu cầu lẫn mỗi dòng trả lời.</summary>
    public const int TranDongByte = 8 * 1024;

    /// <summary>Hạn client nối pipe (2 giây).</summary>
    public static readonly TimeSpan HanNoi = TimeSpan.FromSeconds(2);
    /// <summary>Hạn client chờ kết quả <c>query</c> (10 giây).</summary>
    public static readonly TimeSpan HanQuery = TimeSpan.FromSeconds(10);
    /// <summary>Hạn client chờ kết quả <c>open</c> (20 phút: vào thẳng phải chờ người dùng đăng nhập tới 15 phút).</summary>
    public static readonly TimeSpan HanOpen = TimeSpan.FromMinutes(20);
    /// <summary>Hạn server đọc dòng yêu cầu (5 giây) — client im / gửi dở không treo server.</summary>
    public static readonly TimeSpan HanDocYeuCau = TimeSpan.FromSeconds(5);

    /// <summary>Tên pipe của user có SID chuỗi <paramref name="sid"/>.</summary>
    public static string TenPipe(string sid)
    {
        ArgumentNullException.ThrowIfNull(sid);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sid));
        return TienToTenPipe + Convert.ToHexString(hash)[..16]; // ToHexString → HOA
    }

    private static readonly JsonWriterOptions TuyChonViet = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Một URL trong câu: <b>có scheme bất kỳ</b> (<c>https://</c>, <c>ws://</c>, <c>chrome-extension://</c>, <c>file://</c>…) HOẶC <b>host trần có đường dẫn</b> (<c>banhang.shopee.vn/portal/shop</c>), kéo dài tới HẾT chuỗi không-khoảng-trắng
    /// (kể cả <c>)</c> <c>]</c> <c>}</c> <c>'</c> <c>|</c> <c>"</c> — chúng không phải điểm dừng của URL: token nằm sau một dấu đóng ngoặc vẫn là token). Không bắt đầu giữa một từ / sau <c>@</c> (email) / sau <c>/</c>.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex MauUrl =
        new(@"(?<![\p{L}\p{N}_@.\-/])(?:[a-z][a-z0-9+.\-]*://|(?:(?:[a-z0-9\-]+\.)+[a-z]{2,}|\d{1,3}(?:\.\d{1,3}){3}|localhost)(?::\d+)?(?=[/?#])|[a-z][a-z0-9\-]*:\d+(?=[/?#]))\S*",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// <b>X7 + Z4 — bỏ <c>?query</c> và <c>#hash</c> của MỌI URL</b> trong một câu sắp gửi ra pipe, <b>cắt trọn tới hết chuỗi không-khoảng-trắng</b> bắt đầu từ dấu <c>?</c>/<c>#</c> đầu tiên của URL.
    /// Hợp đồng: không token / cookie trong bất kỳ dòng nào, mà URL tab của Shopee có thể mang token / mã phiên ở query hoặc hash (câu lỗi của extension dán nguyên danh sách URL các tab). Bản X7 dừng URL ở
    /// <c>)</c> <c>]</c> <c>}</c> <c>'</c> <c>"</c> nên phần SAU dấu đóng ngoặc (<c>https://a.vn/x?k=1)&amp;token=SECRET</c>) lọt ra; nay mọi thứ từ <c>?</c>/<c>#</c> tới khoảng trắng kế đều bị cắt (mất cả dấu đóng ngoặc ngay sau — đổi lấy không rò).
    /// Dấu <c>?</c>/<c>#</c> trong câu thường (không thuộc URL) giữ nguyên. Cắt TẠI NƠI ghi dòng nên mọi đường (tiến độ, kết quả, lỗi lạ) đều đi qua, không phải nhớ từng chỗ.
    /// </summary>
    public static string LamSachUrl(string? cau)
        => string.IsNullOrEmpty(cau)
            ? cau ?? string.Empty
            : MauUrl.Replace(cau, m =>
            {
                var u = m.Value;
                var i = u.IndexOfAny(new[] { '?', '#' });
                return i < 0 ? u : u[..i];
            });

    /// <summary>
    /// Đọc dòng yêu cầu. Trả <c>(yêu cầu, null)</c> hoặc <c>(null, lý do)</c>. Lý do → server trả <c>bad-request</c> kèm đúng câu đó.
    /// </summary>
    public static (MoShopYeuCau? YeuCau, string? Loi) PhanTichYeuCau(string? dong)
    {
        if (string.IsNullOrWhiteSpace(dong))
        {
            return (null, "yêu cầu rỗng");
        }

        if (Encoding.UTF8.GetByteCount(dong) > TranDongByte)
        {
            return (null, "yêu cầu quá " + TranDongByte / 1024 + " KB");
        }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(dong); }
        catch (JsonException) { return (null, "yêu cầu không phải JSON hợp lệ"); }

        using (doc)
        {
            var goc = doc.RootElement;
            if (goc.ValueKind != JsonValueKind.Object)
            {
                return (null, "yêu cầu phải là một đối tượng JSON");
            }

            if (!goc.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var phienBan))
            {
                return (null, "thiếu trường v");
            }
            if (phienBan != PhienBan)
            {
                return (null, $"phiên bản giao thức v={phienBan} không được hỗ trợ (chỉ v={PhienBan})");
            }

            var op = goc.TryGetProperty("op", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
            if (op != MoShopYeuCau.OpQuery && op != MoShopYeuCau.OpOpen)
            {
                return (null, "op phải là \"query\" hoặc \"open\"");
            }

            if (!goc.TryGetProperty("sellerShopId", out var s) || s.ValueKind != JsonValueKind.Number
                || !s.TryGetInt64(out var shopId) || shopId <= 0)
            {
                return (null, "sellerShopId bắt buộc và phải là số nguyên > 0");
            }

            var yDinh = DocChuoiHoacNull(goc, "intent");
            return (new MoShopYeuCau(op, shopId, DocChuoiHoacNull(goc, "ordersUsername"), DocChuoiHoacNull(goc, "ordersName"),
                string.Equals(yDinh, MoShopYeuCau.YDinhXoaSp, StringComparison.Ordinal) ? yDinh : null), null);
        }
    }

    private static string? DocChuoiHoacNull(JsonElement goc, string ten)
    {
        if (!goc.TryGetProperty(ten, out var e) || e.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        var s = e.GetString();
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    /// <summary>Dựng dòng yêu cầu (client dùng; test dùng để quay vòng). Không kèm <c>\n</c>.</summary>
    public static string DongYeuCau(MoShopYeuCau yeuCau)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, TuyChonViet))
        {
            w.WriteStartObject();
            w.WriteNumber("v", PhienBan);
            w.WriteString("op", yeuCau.Op);
            w.WriteNumber("sellerShopId", yeuCau.SellerShopId);
            GhiChuoiHoacNull(w, "ordersUsername", yeuCau.OrdersUsername);
            GhiChuoiHoacNull(w, "ordersName", yeuCau.OrdersName);
            if (yeuCau.YDinh is not null) { w.WriteString("intent", yeuCau.YDinh); }   // chỉ ghi khi có — dòng yêu cầu cũ giữ nguyên từng chữ
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Dòng <c>progress</c> (không kèm <c>\n</c>), cắt <paramref name="message"/> cho vừa <see cref="TranDongByte"/>.</summary>
    public static string DongTienDo(string message)
        => VuaTranDong(m =>
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, TuyChonViet))
            {
                w.WriteStartObject();
                w.WriteNumber("v", PhienBan);
                w.WriteString("type", "progress");
                w.WriteString("message", m);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }, LamSachUrl(message));

    /// <summary>Dòng <c>result</c> (không kèm <c>\n</c>): luôn đủ MỌI trường (null ghi là <c>null</c>), cắt message cho vừa <see cref="TranDongByte"/>.</summary>
    public static string DongKetQua(MoShopTraLoi kq)
        => VuaTranDong(m =>
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, TuyChonViet))
            {
                w.WriteStartObject();
                w.WriteNumber("v", PhienBan);
                w.WriteString("type", "result");
                w.WriteBoolean("ok", kq.Ok);
                w.WriteString("code", kq.Code);
                w.WriteString("message", m);
                GhiChuoiHoacNull(w, "entry", kq.Entry);
                GhiChuoiHoacNull(w, "account", kq.Account);
                w.WriteBoolean("stopsCheck", kq.StopsCheck);
                w.WriteBoolean("closesWindow", kq.ClosesWindow);
                if (kq.WindowOpen is bool wo) { w.WriteBoolean("windowOpen", wo); } else { w.WriteNull("windowOpen"); }
                GhiChuoiHoacNull(w, "pendingRun", kq.PendingRun);
                if (kq.Running is bool ru) { w.WriteBoolean("running", ru); } else { w.WriteNull("running"); }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }, LamSachUrl(kq.Message));

    private static void GhiChuoiHoacNull(Utf8JsonWriter w, string ten, string? gt)
    {
        if (gt is null) { w.WriteNull(ten); } else { w.WriteString(ten, gt); }
    }

    /// <summary>Dựng dòng; vượt trần thì cắt <paramref name="message"/> (thêm "…") tới khi vừa. Trường khác (account…) ngắn, không cắt.</summary>
    private static string VuaTranDong(Func<string, string> dung, string message)
    {
        var dong = dung(message);
        while (Encoding.UTF8.GetByteCount(dong) > TranDongByte && message.Length > 0)
        {
            message = message.Length <= 64 ? string.Empty : message[..(message.Length / 2)] + "…";
            dong = dung(message);
        }
        return dong;
    }

    /// <summary>Đọc một dòng server trả (client dùng; test dùng đối chiếu bộ JSON mẫu): <c>progress</c> → message; <c>result</c> → kết quả.</summary>
    public static (string? TienDo, MoShopTraLoi? KetQua) PhanTichDongTraLoi(string dong)
    {
        using var doc = JsonDocument.Parse(dong);
        var g = doc.RootElement;
        var loai = g.TryGetProperty("type", out var tl) && tl.ValueKind == JsonValueKind.String ? tl.GetString() : null;
        if (loai == "progress")
        {
            return (ChuoiHoacNull(g, "message") ?? string.Empty, null);
        }
        if (loai != "result")
        {
            throw new FormatException("dòng trả lời có type lạ: " + loai);
        }

        static string? ChuoiHoacNull(JsonElement e, string ten)
            => e.TryGetProperty(ten, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;

        // "Nhận thiếu trường như client" (X7): trường lạ bỏ qua, trường THIẾU thì lấy mặc định — client không được ném chỉ vì server bản khác bỏ bớt một trường.
        // `ok` thiếu → suy từ code (cùng luật dựng kết quả); code thiếu → "error" (một kết quả không có code không thể coi là thành công).
        static bool CoTrue(JsonElement e, string ten) => e.TryGetProperty(ten, out var x) && x.ValueKind == JsonValueKind.True;
        var code = ChuoiHoacNull(g, "code") ?? MoShopMa.Error;
        var ok = g.TryGetProperty("ok", out var okEl) && okEl.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? okEl.ValueKind == JsonValueKind.True
            : MoShopMa.LaThanhCong(code);
        return (null, new MoShopTraLoi(
            ok,
            code,
            ChuoiHoacNull(g, "message") ?? string.Empty,
            ChuoiHoacNull(g, "entry"),
            ChuoiHoacNull(g, "account"),
            CoTrue(g, "stopsCheck"),
            CoTrue(g, "closesWindow"),
            g.TryGetProperty("windowOpen", out var woEl) && woEl.ValueKind is JsonValueKind.True or JsonValueKind.False ? woEl.ValueKind == JsonValueKind.True : null,
            ChuoiHoacNull(g, "pendingRun"),
            g.TryGetProperty("running", out var ruEl) && ruEl.ValueKind is JsonValueKind.True or JsonValueKind.False ? ruEl.ValueKind == JsonValueKind.True : null));
    }
}
