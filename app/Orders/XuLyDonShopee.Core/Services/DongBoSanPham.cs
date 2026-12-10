using System.Globalization;
using System.Text;
using System.Text.Json;

namespace XuLyDonShopee.Core.Services;

// Đọc gói <c>productShop</c> (lệnh extension <c>readSyncShop</c> = <c>shop_info</c> của shop đang mở) — chỗ DUY NHẤT còn lại của bộ "Đồng bộ SP" cũ, dùng cho "Mở shop" / xác minh shop trước khi xoá
// bản nháp (OrdersBridgeSession.MoShop / QuanLySp). Việc đọc dần danh sách SP + đẩy Hub đã BỎ khỏi vòng check đơn (10/12/2026, plans/2026-12-10-bo-dong-bo-sp-khoi-check-don.md): đồng bộ SP chỉ còn ở Product Man.

/// <summary>Kết quả đọc <c>readSyncShop</c>: <c>shop_info</c> của shop đang mở — shop_id + tên đọc được.</summary>
public sealed record KetQuaDocShop(bool Ok, string? Loai, string? Loi, long ShopId, string? ShopName);

/// <summary>Luật thuần đọc gói <c>productShop</c> của extension.</summary>
public static class DongBoSanPham
{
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
    public const string LoiConTro = "con-tro";
    public const string LoiKhac = "khac";

    /// <summary>Mọi mã <c>loai</c> hợp lệ của gói lỗi (khớp <c>LOAI_LOI_DONG_BO</c> trong <c>flow-product-sync.js</c>).</summary>
    public static readonly IReadOnlyList<string> CacLoaiLoi =
        [LoiTamBeo, LoiBiChan, LoiCaptcha, LoiDangNhap, LoiChanBot, LoiQuaGio, LoiMatTab, LoiNgoaiSeller, LoiDocThieu, LoiKhacShop, LoiConTro, LoiKhac];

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
}
