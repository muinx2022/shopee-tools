using Shopee.Core.Coordination;

namespace Shopee.Hub;

/// <summary>Một SP của shop bán như luật xoá cần: cột của <c>seller_shop_products</c> (<see cref="GoneAt"/> = đã mất; <see cref="FirstSeenAt"/> = "về app").</summary>
public sealed record SellerShopDeleteProduct(long ItemId, string? Name, string? ParentSku, string Status, DateTimeOffset? GoneAt,
    DateTimeOffset? FirstSeenAt);

/// <summary>Kết quả <see cref="SellerShopDeleteRules.Loc"/>: SP còn đủ điều kiện xoá (giữ thứ tự đầu vào) + SP bị loại kèm lý do.</summary>
public sealed record SellerShopDeleteVerdict(IReadOnlyList<long> Eligible, IReadOnlyList<SellerShopDeleteExcluded> Excluded);

/// <summary>
/// GĐ15 đợt 2 — luật "còn đủ điều kiện xoá" của một SP trong yêu cầu xoá, HÀM THUẦN (không đụng CSDL). Dùng cho CẢ lúc tạo yêu cầu lẫn lúc
/// extension lấy yêu cầu (<c>delete-requests/pending</c>) — cùng một luật, tính lại bằng số liệu bán mới (<see cref="SellerShopSalesCalc.Tinh"/>) của
/// <c>Days</c> trong yêu cầu, ở thời điểm gọi: SP vừa có đơn mới thì <c>LastSoldAt</c> rơi vào cửa sổ nên bị loại mà không cần lưu "mốc đọc số liệu".
/// Lý do (<see cref="SellerShopDeleteReasons"/>), kiểm theo thứ tự:
/// <list type="number">
/// <item><c>not-found</c>: không còn dòng trong <c>seller_shop_products</c> (hoặc dòng có mà số liệu bán không có SP đó — SP mới xuất hiện giữa hai lần đọc, chưa chắc bán);</item>
/// <item><c>gone</c>: <c>gone_at</c> khác null; <c>not-live</c>: trạng thái khác <see cref="SellerShopStatuses.Live"/>;</item>
/// <item><c>no-sku</c> / <c>sku-mismatch</c>: cờ <see cref="SellerShopSaleItem.NoSku"/> / <see cref="SellerShopSaleItem.NameSkuMismatch"/> (không biết bán hay chưa);</item>
/// <item><c>sold-unknown-time</c>: có đơn (<c>OrderCount &gt; 0</c>) mà <c>LastSoldAt</c> null;</item>
/// <item><c>sold-recently</c>: <c>LastSoldAt ≥ now − Days</c> (biên ĐÚNG N ngày coi là có bán);</item>
/// <item><c>too-new</c>: <c>first_seen_at</c> null hoặc <c>&gt; now − Days</c> (biên ĐÚNG N ngày thì đủ tuổi). Khớp luật lọc của app (<c>LocSpKhongBanDuoc</c>).</item>
/// </list>
/// </summary>
public static class SellerShopDeleteRules
{
    /// <summary>Lý do loại một SP; null = còn đủ điều kiện xoá. <paramref name="sp"/> null = không còn dòng. <paramref name="ban"/> = số liệu bán của SP
    /// (null = Hub không tính ra: SP đã mất / mới xuất hiện).</summary>
    public static string? LyDoLoai(SellerShopDeleteProduct? sp, SellerShopSaleItem? ban, int soNgay, DateTimeOffset bayGio)
    {
        if (sp is null) return SellerShopDeleteReasons.NotFound;
        if (sp.GoneAt is not null) return SellerShopDeleteReasons.Gone;
        if (sp.Status != SellerShopStatuses.Live) return SellerShopDeleteReasons.NotLive;
        if (ban is null) return SellerShopDeleteReasons.NotFound;
        if (ban.NoSku) return SellerShopDeleteReasons.NoSku;
        if (ban.NameSkuMismatch) return SellerShopDeleteReasons.SkuMismatch;
        if (ban.LastSoldAt is null && ban.OrderCount > 0) return SellerShopDeleteReasons.SoldUnknownTime;
        var moc = bayGio.AddDays(-soNgay);
        if (ban.LastSoldAt is { } luc && luc >= moc) return SellerShopDeleteReasons.SoldRecently;
        if (sp.FirstSeenAt is not { } veApp || veApp > moc) return SellerShopDeleteReasons.TooNew;
        return null;
    }

    /// <summary>Lý do loại ở chế độ <c>manual</c> (đợt 2b) — chỉ phần KHÔNG cần số liệu bán: <c>not-found</c> / <c>gone</c> / <c>not-live</c>. null = còn đủ điều kiện (không kiểm đơn, tuổi, SKU).</summary>
    public static string? LyDoLoaiThuCong(SellerShopDeleteProduct? sp)
    {
        if (sp is null) return SellerShopDeleteReasons.NotFound;
        if (sp.GoneAt is not null) return SellerShopDeleteReasons.Gone;
        if (sp.Status != SellerShopStatuses.Live) return SellerShopDeleteReasons.NotLive;
        return null;
    }

    /// <summary>Lọc danh sách id cho chế độ <c>manual</c>: chỉ <see cref="LyDoLoaiThuCong"/> (giữ thứ tự đầu vào).</summary>
    public static SellerShopDeleteVerdict LocThuCong(IEnumerable<long> itemIds, IReadOnlyDictionary<long, SellerShopDeleteProduct> sanPham)
    {
        var duoc = new List<long>();
        var loai = new List<SellerShopDeleteExcluded>();
        foreach (var id in itemIds)
        {
            sanPham.TryGetValue(id, out var sp);
            if (LyDoLoaiThuCong(sp) is { } lyDo) loai.Add(new SellerShopDeleteExcluded(id, lyDo));
            else duoc.Add(id);
        }
        return new SellerShopDeleteVerdict(duoc, loai);
    }

    /// <summary>Lọc cả danh sách id (đã khử trùng, giữ thứ tự). <paramref name="sanPham"/> / <paramref name="ban"/> theo itemId.</summary>
    public static SellerShopDeleteVerdict Loc(IEnumerable<long> itemIds, IReadOnlyDictionary<long, SellerShopDeleteProduct> sanPham,
        IReadOnlyDictionary<long, SellerShopSaleItem> ban, int soNgay, DateTimeOffset bayGio)
    {
        var duoc = new List<long>();
        var loai = new List<SellerShopDeleteExcluded>();
        foreach (var id in itemIds)
        {
            sanPham.TryGetValue(id, out var sp);
            ban.TryGetValue(id, out var b);
            if (LyDoLoai(sp, b, soNgay, bayGio) is { } lyDo) loai.Add(new SellerShopDeleteExcluded(id, lyDo));
            else duoc.Add(id);
        }
        return new SellerShopDeleteVerdict(duoc, loai);
    }
}
