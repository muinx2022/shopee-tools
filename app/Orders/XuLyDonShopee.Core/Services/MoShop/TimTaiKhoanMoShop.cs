using System.Globalization;
using XuLyDonShopee.Core.Models;

namespace XuLyDonShopee.Core.Services.MoShop;

/// <summary>Một dòng <c>account_shops</c> kèm tài khoản chủ — đầu vào của <see cref="TimTaiKhoanMoShop.Tim"/>.</summary>
/// <param name="AccountId">Mã tài khoản.</param>
/// <param name="Account">Nhãn tài khoản (đăng nhập) — hiện cho người dùng trong trả lời.</param>
/// <param name="Kieu">Kiểu đăng nhập của tài khoản: quyết định <c>entry</c> (<c>truc-tiep</c> / <c>subacc</c>).</param>
/// <param name="ShopLogin">Nhãn shop trong <c>account_shops</c> (khoá cùng <paramref name="AccountId"/>): login của shop trên picker, hoặc tên đăng nhập (kiểu vào thẳng).</param>
/// <param name="ShopId"><c>account_shops.shop_id</c> — chỉ có với kiểu vào thẳng (shop_info).</param>
/// <param name="SpShopId"><c>account_shops.sp_shop_id</c> — shop_id Shopee ĐÃ XÁC MINH qua Product Man → Tự động (Đồng bộ / Gắn video / Xoá bản nháp).</param>
public sealed record ShopTaiKhoanMoShop(
    long AccountId, string Account, KieuDangNhap Kieu, string ShopLogin, string? ShopId, string? SpShopId);

/// <summary>Kết quả S1. <see cref="Code"/> ∈ <c>ok</c> · <c>not-found</c> · <c>ambiguous</c> · <c>wrong-shop</c>; chỉ <c>ok</c> mới có tài khoản/lối vào.</summary>
public sealed record KetQuaTimTaiKhoan(
    string Code, string Message, long? AccountId, string? Account, string? Entry, string? ShopLogin);

/// <summary>
/// <b>S1 — tìm tài khoản check đơn giữ shop Shopee <c>sellerShopId</c></b> (hàm THUẦN, test ma trận).
/// <para>Duyệt <c>account_shops</c> của MỌI tài khoản, khớp theo thứ tự và DỪNG ở bậc đầu tiên có kết quả:
/// (a) <c>shop_id</c> = sellerShopId · (b) <c>sp_shop_id</c> = sellerShopId · (c) <c>shop_login</c> = ordersUsername (Ordinal, bỏ hoa thường).
/// Một bậc ra hơn một TÀI KHOẢN → <c>ambiguous</c> (không chọn bừa: mở nhầm shop là hỏng nặng nhất).</para>
/// <para><b>Bậc (c) yếu nhất</b> (chỉ khớp theo tên): dòng đã mang <c>shop_id</c>/<c>sp_shop_id</c> KHÁC sellerShopId là bằng chứng ghép sai
/// → dòng đó KHÔNG được nhận. Còn dòng sạch thì dùng; hết dòng sạch mà có dòng bị loại → <c>wrong-shop</c> (không phải not-found: nhãn có thật
/// nhưng thuộc shop khác, và câu trả lời phải nói thế).</para>
/// </summary>
public static class TimTaiKhoanMoShop
{
    /// <summary>Câu <c>not-found</c> (X3). Thứ tự có chủ đích: cách CHẮC nhất và đúng với MỌI kiểu tài khoản (ghép shop trong Product Man) đứng TRƯỚC; "chạy check đơn một lần" chỉ có tác dụng với tài khoản
    /// VÀO THẲNG (check đơn ghi <c>shop_id</c> từ shop_info), còn tài khoản PHỤ thì picker không cho shop_id nên phải chạy Product Man → Tự động → Đồng bộ một lần (xác minh shop → ghi <c>sp_shop_id</c>).</summary>
    public const string CauKhongThay =
        "Chưa biết tài khoản check đơn nào giữ shop này. Cách chắc nhất: ghép shop này với shop check đơn trong Product Man (Dùng gợi ý / Ghép). "
        + "Hoặc để app tự biết: với tài khoản VÀO THẲNG, chạy check đơn một lần là đủ; với tài khoản PHỤ chạy check đơn không đủ — cần chạy Product Man → Tự động → Đồng bộ một lần (nó ghi shop_id đã xác minh), hoặc ghép shop thủ công (nút \"Ghép\") trong Product Man. "
        + "Xong thì thử lại.";

    public static KetQuaTimTaiKhoan Tim(long sellerShopId, string? ordersUsername, IReadOnlyList<ShopTaiKhoanMoShop> dong)
    {
        var id = sellerShopId.ToString(CultureInfo.InvariantCulture);

        // (a) shop_id
        var a = dong.Where(r => Bang(r.ShopId, id)).ToList();
        if (a.Count > 0) { return Chot(a, "shop_id đã lưu"); }

        // (b) sp_shop_id
        var b = dong.Where(r => Bang(r.SpShopId, id)).ToList();
        if (b.Count > 0) { return Chot(b, "shop_id đã xác minh qua Product Man (Tự động → Đồng bộ)"); }

        // (c) shop_login = ordersUsername
        var nhan = ordersUsername?.Trim();
        if (!string.IsNullOrEmpty(nhan))
        {
            var c = dong.Where(r => string.Equals(r.ShopLogin?.Trim(), nhan, StringComparison.OrdinalIgnoreCase)).ToList();
            if (c.Count > 0)
            {
                var sach = c.Where(r => !XungDot(r, id)).ToList();
                if (sach.Count > 0) { return Chot(sach, "tên đăng nhập shop trùng"); }

                var xd = c.First(r => XungDot(r, id));
                var daCo = !string.IsNullOrWhiteSpace(xd.ShopId) ? xd.ShopId!.Trim() : xd.SpShopId!.Trim();
                return new KetQuaTimTaiKhoan(MoShopMa.WrongShop,
                    $"Shop check đơn \"{nhan}\" (tài khoản {xd.Account}) đã lưu shop_id {daCo}, KHÁC shop {id} đang chọn — có thể ghép sai. "
                    + "Không mở để khỏi vào nhầm shop; kiểm lại phần ghép shop trong Product Man.",
                    null, null, null, null);
            }
        }

        return new KetQuaTimTaiKhoan(MoShopMa.NotFound, CauKhongThay, null, null, null, null);
    }

    private static KetQuaTimTaiKhoan Chot(List<ShopTaiKhoanMoShop> ung, string theoGi)
    {
        var taiKhoan = ung.Select(r => r.AccountId).Distinct().ToList();
        if (taiKhoan.Count > 1)
        {
            var ten = string.Join(", ", ung.Select(r => r.Account).Distinct(StringComparer.OrdinalIgnoreCase));
            return new KetQuaTimTaiKhoan(MoShopMa.Ambiguous,
                $"Có {taiKhoan.Count} tài khoản check đơn cùng khớp shop này ({theoGi}: {ten}) — không chọn bừa. Dọn lại dữ liệu để chỉ còn một tài khoản giữ shop.",
                null, null, null, null);
        }

        var r0 = ung[0];
        var entry = r0.Kieu == KieuDangNhap.VaoThang ? MoShopLoiVao.TrucTiep : MoShopLoiVao.Subacc;
        return new KetQuaTimTaiKhoan(MoShopMa.Ok, $"Tài khoản {r0.Account} ({theoGi}).", r0.AccountId, r0.Account, entry, r0.ShopLogin);
    }

    private static bool Bang(string? a, string b) => !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b, StringComparison.Ordinal);

    /// <summary>Dòng đã mang shop_id / sp_shop_id (không rỗng) mà KHÁC <paramref name="id"/>.</summary>
    private static bool XungDot(ShopTaiKhoanMoShop r, string id)
        => (!string.IsNullOrWhiteSpace(r.ShopId) && !string.Equals(r.ShopId.Trim(), id, StringComparison.Ordinal))
           || (!string.IsNullOrWhiteSpace(r.SpShopId) && !string.Equals(r.SpShopId.Trim(), id, StringComparison.Ordinal));
}
