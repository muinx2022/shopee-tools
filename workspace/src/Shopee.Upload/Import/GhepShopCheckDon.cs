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

    /// <summary>Kết quả <see cref="KeHoachDonShopKhongCoBenCheckDon"/>: <see cref="Xoa"/> = mã tài khoản nên tự xoá; <see cref="GoiY"/> = mã chỉ gợi ý xoá
    /// (không tự xoá); <see cref="CanhBao"/> != null = đã chặn việc xoá (quá nửa danh sách).</summary>
    public sealed record KeHoachDon(List<string> Xoa, List<string> GoiY, string? CanhBao);

    /// <summary>Tài khoản có BÊN app check đơn khi: <see cref="SellerAccount.OrdersShopId"/> là shop check đơn đang có; HOẶC nhãn / tài khoản Shopee trùng
    /// username / tên một shop check đơn (trim, không phân biệt hoa thường); HOẶC <see cref="SellerAccount.ShopeeShopId"/> là shop Hub đã ghép với shop check đơn đang có.</summary>
    public static bool CoBenCheckDon(SellerAccount a, IReadOnlyCollection<SellerShopOrdersShop> ordersShops, IReadOnlyCollection<SellerShopInfo> sellerShops)
    {
        if (a.OrdersShopId is { } oid && ordersShops.Any(o => o.Id == oid)) return true;
        var keys = new[] { Khoa(a.Label), Khoa(a.ShopeeLogin) }.Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (keys.Count > 0 && ordersShops.Any(o => keys.Contains(Khoa(o.Username)) || keys.Contains(Khoa(o.Name)))) return true;
        return a.ShopeeShopId is { } sid
               && sellerShops.Any(s => s.ShopId == sid && s.OrdersShopId is { } so && ordersShops.Any(o => o.Id == so));
    }

    /// <summary>Shop trong danh sách KHÔNG có bên app check đơn (<see cref="CoBenCheckDon"/>): đã đồng bộ (shop_id có trong <paramref name="sellerShops"/>) hoặc thêm tay
    /// (<see cref="SellerAccount.ThemTay"/>) → chỉ GỢI Ý xoá; chưa đồng bộ và không thêm tay → XOÁ (trừ mã trong <paramref name="boQuaIds"/>: form đang có sửa chưa lưu
    /// — bỏ qua lượt này, không xoá cũng không gợi ý). An toàn: danh sách shop check đơn rỗng → không làm gì; ứng viên xoá (kể cả mã bỏ qua) nhiều hơn một nửa danh sách
    /// → không xoá gì, trả cảnh báo (Hub có thể trả thiếu / sai).</summary>
    public static KeHoachDon KeHoachDonShopKhongCoBenCheckDon(IEnumerable<SellerAccount> accounts, IEnumerable<SellerShopOrdersShop> ordersShops,
        IEnumerable<SellerShopInfo> sellerShops, IEnumerable<string>? boQuaIds = null)
    {
        var accs = accounts.Where(a => a is not null).ToList();
        var orders = ordersShops.Where(o => o is not null).ToList();
        var sellers = sellerShops.Where(s => s is not null).ToList();
        if (orders.Count == 0 || accs.Count == 0) return new KeHoachDon([], [], null);
        var skip = new HashSet<string>(boQuaIds ?? [], StringComparer.OrdinalIgnoreCase);
        var sellerIds = sellers.Select(s => s.ShopId).ToHashSet();

        var xoa = new List<string>();
        var goiY = new List<string>();
        foreach (var a in accs)
        {
            if (string.IsNullOrEmpty(a.Id) || CoBenCheckDon(a, orders, sellers)) continue;
            var synced = a.ShopeeShopId is { } sid && sellerIds.Contains(sid);
            if (synced || a.ThemTay == true) goiY.Add(a.Id);
            else xoa.Add(a.Id);
        }
        if (xoa.Count * 2 > accs.Count)
            return new KeHoachDon([], goiY, $"Quy tắc muốn tự xoá {xoa.Count}/{accs.Count} shop (hơn một nửa danh sách) — không xoá gì, có thể Hub trả danh sách shop check đơn thiếu / sai.");
        return new KeHoachDon(xoa.Where(id => !skip.Contains(id)).ToList(), goiY, null);
    }

    /// <summary>Tự gắn shop Shopee cho shop trong danh sách theo GHÉP SẴN TRÊN HUB (mỗi shop Shopee đã ghép với một shop check đơn qua
    /// <see cref="SellerShopInfo.OrdersShopId"/>). Hàm thuần. Với mỗi tài khoản CHƯA có <see cref="SellerAccount.ShopeeShopId"/>:
    /// (1) tìm shop check đơn của nó — theo <see cref="SellerAccount.OrdersShopId"/> nếu có, không thì shop check đơn có username / tên trùng
    /// <see cref="SellerAccount.Label"/> hoặc <see cref="SellerAccount.ShopeeLogin"/> (trim, không phân biệt hoa thường), phải ĐÚNG MỘT;
    /// (2) tìm shop Shopee trên Hub đã ghép với shop check đơn đó, phải ĐÚNG MỘT và chưa là shop_id của tài khoản khác. Không chắc → bỏ qua.
    /// Hai tài khoản cùng nhắm một shop Shopee thì bỏ cả hai (không đoán). Trả (mã tài khoản, shop_id Shopee, id shop check đơn).</summary>
    public static List<(string AccountId, long ShopeeShopId, long OrdersShopId)> KeHoachGanShopTheoGhepHub(
        IEnumerable<SellerAccount> accounts, IEnumerable<SellerShopOrdersShop> ordersShops, IEnumerable<SellerShopInfo> sellerShops)
    {
        var accs = accounts.Where(a => a is not null).ToList();
        var orders = ordersShops.Where(o => o is not null).ToList();
        var sellers = sellerShops.Where(s => s is not null).ToList();
        var used = new HashSet<long>(accs.Where(a => a.ShopeeShopId is not null).Select(a => a.ShopeeShopId!.Value));

        var found = new List<(string AccountId, long ShopeeShopId, long OrdersShopId)>();
        foreach (var a in accs)
        {
            if (a.ShopeeShopId is not null || string.IsNullOrEmpty(a.Id)) continue;
            long oid;
            if (a.OrdersShopId is { } known) oid = known;
            else
            {
                var keys = new[] { Khoa(a.Label), Khoa(a.ShopeeLogin) }.Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
                if (keys.Count == 0) continue;
                var hits = orders.Where(o => keys.Contains(Khoa(o.Username)) || keys.Contains(Khoa(o.Name)))
                    .Select(o => o.Id).Distinct().ToList();
                if (hits.Count != 1) continue;
                oid = hits[0];
            }
            var cand = sellers.Where(s => s.OrdersShopId == oid).Select(s => s.ShopId).Distinct().ToList();
            if (cand.Count != 1 || used.Contains(cand[0])) continue;
            found.Add((a.Id, cand[0], oid));
        }
        var claims = found.GroupBy(f => f.ShopeeShopId).ToDictionary(g => g.Key, g => g.Count());
        return found.Where(f => claims[f.ShopeeShopId] == 1).ToList();
    }
}
