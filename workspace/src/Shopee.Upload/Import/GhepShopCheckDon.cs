using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;

namespace Shopee.Upload.Import;

/// <summary>
/// Tự thêm shop của app check đơn vào danh sách shop của Product Man. Hàm thuần (không WPF, không đọc đĩa): so danh sách shop check đơn trên
/// Hub với các shop đã có và trả những shop CẦN THÊM.
/// </summary>
public static class GhepShopCheckDon
{
    private static string Khoa(string? s) => (s ?? "").Trim().ToUpperInvariant();

    /// <summary>Nhãn của tài khoản mới: username nếu có, không thì tên shop.</summary>
    public static string NhanShop(SellerShopOrdersShop o) =>
        !string.IsNullOrWhiteSpace(o.Username) ? o.Username.Trim() : (o.Name ?? "").Trim();

    /// <summary>Shop check đơn nào cần thêm. Một shop coi là ĐÃ CÓ khi: có tài khoản mang cùng <see cref="SellerAccount.OrdersShopId"/>, hoặc
    /// <see cref="SellerAccount.Label"/> / <see cref="SellerAccount.ShopeeLogin"/> trùng username hoặc tên của nó (trim, không phân biệt hoa
    /// thường). Bỏ shop không có cả username lẫn tên, shop nằm trong <paramref name="boQuaIds"/> (user đã xoá), và shop trùng nhau trong chính
    /// danh sách Hub (chỉ lấy cái đầu). Có <paramref name="sellerShops"/>: tài khoản có <see cref="SellerAccount.ShopeeShopId"/> = X mà shop Shopee X trên Hub đã ghép shop check đơn Y thì Y cũng là đã có. Giữ thứ tự của Hub.</summary>
    public static List<SellerShopOrdersShop> KeHoachThemShopTuCheckDon(IEnumerable<SellerAccount> existingAccounts,
        IEnumerable<SellerShopOrdersShop> ordersShops, IEnumerable<long> boQuaIds, IEnumerable<SellerShopInfo>? sellerShops = null)
    {
        var ids = new HashSet<long>();
        // Shop Shopee (Hub) → shop check đơn đã ghép: tài khoản gắn shop Shopee X mà X đã ghép shop check đơn Y thì Y coi như ĐÃ CÓ (dù khác tên).
        var ghep = new Dictionary<long, long>();
        foreach (var s in sellerShops ?? [])
            if (s.OrdersShopId is { } oid) ghep[s.ShopId] = oid;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in existingAccounts)
        {
            if (a.OrdersShopId is { } id) ids.Add(id);
            if (a.ShopeeShopId is { } sid && ghep.TryGetValue(sid, out var linked)) ids.Add(linked);
            if (Khoa(a.Label) is { Length: > 0 } l) names.Add(l);
            if (Khoa(a.ShopeeLogin) is { Length: > 0 } s) names.Add(s);
        }
        var skip = new HashSet<long>(boQuaIds);
        var result = new List<SellerShopOrdersShop>();
        foreach (var o in ordersShops)
        {
            if (o is null || skip.Contains(o.Id) || ids.Contains(o.Id)) continue;
            var user = Khoa(o.Username);
            var name = Khoa(o.Name);
            if (user.Length == 0 && name.Length == 0) continue;
            if ((user.Length > 0 && names.Contains(user)) || (name.Length > 0 && names.Contains(name))) continue;
            result.Add(o);
            ids.Add(o.Id);                                   // hai dòng Hub trùng id / trùng tên: chỉ thêm một
            if (user.Length > 0) names.Add(user);
            if (name.Length > 0) names.Add(name);
        }
        return result;
    }
}
