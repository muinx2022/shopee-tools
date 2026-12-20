using Shopee.Core.Coordination;
using XuLyDonShopee.Core.Services;

namespace Shopee.Hub;

/// <summary>Một SP của shop bán để tính "bán gần nhất" — chỉ phần cần để khoá SKU. <see cref="Gone"/> = SP đã mất: không có dòng số liệu bán,
/// nhưng vẫn tính khi đo tỉ lệ khớp đơn ↔ SP (<see cref="SellerShopSalesCalc.TiLeKhop"/>).</summary>
public sealed record SellerShopSaleCandidate(long ItemId, string? Name, string? ParentSku, bool Gone = false);

/// <summary>Một đơn của shop check đơn, rút gọn cho <see cref="SellerShopSalesCalc"/>: các cột <c>orders</c> của Hub (SQLite).</summary>
public sealed record DonDeTinhBan(string? ItemsJson, string? Sku, string? Status, string? StatusDescription, string? CancelReason,
    DateTimeOffset? FirstSeenAt, DateTimeOffset? SyncedAt);

/// <summary>
/// GĐ15 — luật "bán gần nhất" của từng SP (<see cref="HubRoutes.SellerShops"/>/{shopId}/sales), HÀM THUẦN: ghép đơn của shop check
/// đơn (SQLite) với SP của shop bán (Postgres) bằng C#, khoá nối là SKU. Không đụng CSDL.
/// <list type="bullet">
/// <item>SKU của một đơn = <see cref="ShopeeShippingNav.ExtractSku"/> của TỪNG sản phẩm trong <c>items_json</c> ∪ cột <c>sku</c>;
/// so trim + không phân biệt hoa thường. Một SKU xuất hiện nhiều lần trong một đơn chỉ tính MỘT đơn.</item>
/// <item>Đơn huỷ (<see cref="ShopeeShippingNav.LaDonHuy"/>) không tính (cả số đơn lẫn mốc bán).</item>
/// <item>Giờ đơn = <c>first_seen_at</c>, thiếu thì <c>synced_at</c> (<see cref="GioDon"/>).</item>
/// <item>Khoá SP = <c>parent_sku</c>; rỗng thì SKU rút từ tên SP; vẫn rỗng → <see cref="SellerShopSaleItem.NoSku"/>.</item>
/// <item>Nhiều SP cùng SKU: SP nào cũng nhận cùng số liệu (không biết đơn rơi vào SP nào).</item>
/// </list>
/// </summary>
public static class SellerShopSalesCalc
{
    /// <summary>Thống kê bán của một SKU: mốc đơn mới nhất (null nếu mọi đơn đều thiếu giờ) + số đơn.</summary>
    public readonly record struct BanTheoSku(DateTimeOffset? GanNhat, int SoDon);

    /// <summary>SKU chuẩn hoá: trim + HOA; rỗng / null → null.</summary>
    public static string? ChuanHoaSku(string? sku)
    {
        var t = sku?.Trim();
        return string.IsNullOrEmpty(t) ? null : t.ToUpperInvariant();
    }

    /// <summary>Tập SKU (đã chuẩn hoá) của một đơn: SKU rút từ tên từng sản phẩm trong <paramref name="itemsJson"/> ∪ <paramref name="cotSku"/>.
    /// JSON rỗng / hỏng → chỉ còn cột sku.</summary>
    public static HashSet<string> SkuCuaDon(string? itemsJson, string? cotSku)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sp in SanPhamDonParser.Parse(itemsJson))
            if (ChuanHoaSku(ShopeeShippingNav.ExtractSku(sp.Ten)) is { } k) set.Add(k);
        if (ChuanHoaSku(cotSku) is { } c) set.Add(c);
        return set;
    }

    /// <summary>Giờ của đơn: <c>first_seen_at</c>, thiếu thì <c>synced_at</c>; cả hai thiếu → null.</summary>
    public static DateTimeOffset? GioDon(DateTimeOffset? firstSeenAt, DateTimeOffset? syncedAt) => firstSeenAt ?? syncedAt;

    /// <summary>Giờ đơn SỚM nhất của shop (kể cả đơn huỷ — chỉ để biết dữ liệu đơn Hub có từ khi nào); không có đơn nào / đều thiếu giờ → null.</summary>
    public static DateTimeOffset? DonSomNhat(IEnumerable<DonDeTinhBan> dons)
    {
        DateTimeOffset? min = null;
        foreach (var d in dons)
            if (GioDon(d.FirstSeenAt, d.SyncedAt) is { } t && (min is null || t < min)) min = t;
        return min;
    }

    /// <summary>Gom đơn (bỏ đơn huỷ) theo SKU: mốc mới nhất + số đơn.</summary>
    public static Dictionary<string, BanTheoSku> GomTheoSku(IEnumerable<DonDeTinhBan> dons)
    {
        var gom = new Dictionary<string, BanTheoSku>(StringComparer.Ordinal);
        foreach (var d in dons)
        {
            if (ShopeeShippingNav.LaDonHuy(d.Status, d.StatusDescription, d.CancelReason)) continue;
            var gio = GioDon(d.FirstSeenAt, d.SyncedAt);
            foreach (var sku in SkuCuaDon(d.ItemsJson, d.Sku))
            {
                gom.TryGetValue(sku, out var cu);
                var gan = gio is { } g && (cu.GanNhat is not { } o || g > o) ? gio : cu.GanNhat;
                gom[sku] = new BanTheoSku(gan, cu.SoDon + 1);
            }
        }
        return gom;
    }

    /// <summary>Khoá SKU của SP: <c>parent_sku</c> (chuẩn hoá), rỗng thì SKU rút từ tên SP; vẫn không có → null.</summary>
    public static string? KhoaSanPham(string? parentSku, string? name) =>
        ChuanHoaSku(parentSku) ?? ChuanHoaSku(ShopeeShippingNav.ExtractSku(name));

    /// <summary>Số liệu bán cho từng SP (đúng thứ tự <paramref name="sanPham"/>). SP không có SKU → <c>NoSku = true</c>, không có đơn.</summary>
    public static List<SellerShopSaleItem> TinhChoSanPham(IEnumerable<SellerShopSaleCandidate> sanPham,
        IReadOnlyDictionary<string, BanTheoSku> gom)
    {
        var ds = new List<SellerShopSaleItem>();
        foreach (var sp in sanPham)
        {
            if (KhoaSanPham(sp.ParentSku, sp.Name) is not { } key) { ds.Add(new SellerShopSaleItem(sp.ItemId, null, 0, NoSku: true)); continue; }
            // Đơn chỉ có SKU rút từ TÊN sản phẩm. SP có parent_sku mà SKU rút từ tên SP không trùng khoá đó (tên không kết thúc bằng đúng SKU,
            // hoặc không rút được SKU) thì đơn của nó không bao giờ khớp parent_sku → "chưa có đơn" ở đây là giả: gắn cờ để app không lọc ra.
            var lech = ChuanHoaSku(sp.ParentSku) is { } parent && ChuanHoaSku(ShopeeShippingNav.ExtractSku(sp.Name)) != parent;
            ds.Add(gom.TryGetValue(key, out var b)
                ? new SellerShopSaleItem(sp.ItemId, b.GanNhat, b.SoDon, NameSkuMismatch: lech)
                : new SellerShopSaleItem(sp.ItemId, null, 0, NameSkuMismatch: lech));
        }
        return ds;
    }

    /// <summary>Giờ đơn KHÔNG huỷ MỚI nhất của shop mà giờ ≤ <paramref name="bayGio"/> (vòng sửa 3, <c>stale-orders</c>): đơn huỷ không tính (chỉ còn đơn huỷ đổ về thì
    /// "đơn dừng từ lâu" vẫn lộ ra) và đơn mang giờ TƯƠNG LAI không tính (một đơn giờ sai không được che việc dừng thật). Không có đơn nào như vậy / đều thiếu giờ → null.</summary>
    public static DateTimeOffset? DonKhongHuyMoiNhat(IEnumerable<DonDeTinhBan> dons, DateTimeOffset bayGio)
    {
        DateTimeOffset? max = null;
        foreach (var d in dons)
        {
            if (ShopeeShippingNav.LaDonHuy(d.Status, d.StatusDescription, d.CancelReason)) continue;
            if (GioDon(d.FirstSeenAt, d.SyncedAt) is { } t && t <= bayGio && (max is null || t > max)) max = t;
        }
        return max;
    }

    /// <summary>Lần gần nhất Hub NHẬN đơn của shop = <c>max(synced_at)</c> (thiếu thì <c>first_seen_at</c>). Hub không có mốc đẩy riêng theo
    /// shop, nên đây là mốc thay thế: mỗi lần client đẩy một đơn (kể cả đơn cũ đẩy lại) <c>synced_at</c> của đơn đó được đặt lại.</summary>
    public static DateTimeOffset? LanDayGanNhat(IEnumerable<DonDeTinhBan> dons)
    {
        DateTimeOffset? max = null;
        foreach (var d in dons)
            if ((d.SyncedAt ?? d.FirstSeenAt) is { } t && (max is null || t > max)) max = t;
        return max;
    }

    /// <summary>Khoảng trống dài nhất giữa hai mốc liên tiếp trong cửa sổ <paramref name="soNgay"/> ngày tính tới <paramref name="bayGio"/>.
    /// Mốc = đầu cửa sổ (hoặc <paramref name="donSom"/> nếu muộn hơn — trước đó Hub chưa có đơn, đó là chuyện của cảnh báo "đơn mới có từ"),
    /// mọi đơn KHÔNG huỷ trong cửa sổ, và <paramref name="bayGio"/> (nên đơn dừng từ lâu hiện ra là khoảng trống cuối). Bằng nhau thì lấy khoảng
    /// ĐẦU TIÊN. Chưa có đơn (<paramref name="donSom"/> null) hoặc đầu cửa sổ sau <paramref name="bayGio"/> → null.</summary>
    public static SellerShopOrderGap? KhoangTrongDaiNhat(IEnumerable<DonDeTinhBan> dons, DateTimeOffset bayGio, int soNgay,
        DateTimeOffset? donSom)
    {
        if (donSom is not { } som) return null;
        var dauCuaSo = bayGio.AddDays(-soNgay);
        var dau = som > dauCuaSo ? som : dauCuaSo;
        if (dau > bayGio) return null;
        var moc = new List<DateTimeOffset> { dau };
        moc.AddRange(dons.Where(d => !ShopeeShippingNav.LaDonHuy(d.Status, d.StatusDescription, d.CancelReason))
            .Select(d => GioDon(d.FirstSeenAt, d.SyncedAt))
            .Where(t => t is { } v && v >= dau && v <= bayGio).Select(t => t!.Value).Order());
        moc.Add(bayGio);
        SellerShopOrderGap? dai = null;
        for (var i = 1; i < moc.Count; i++)
            if (dai is null || moc[i] - moc[i - 1] > dai.To - dai.From) dai = new SellerShopOrderGap(moc[i - 1], moc[i]);
        return dai;
    }

    /// <summary>Tỉ lệ khớp đơn ↔ SP: trên đơn KHÔNG huỷ có giờ &gt;= <paramref name="tuLuc"/> (null = mọi đơn, kể cả đơn thiếu giờ). Nếu có <paramref name="denLuc"/> (Tinh truyền "bây giờ") thì đơn mang giờ TƯƠNG LAI (&gt; <paramref name="denLuc"/>) cũng bị bỏ — như cách <see cref="DonKhongHuyMoiNhat"/> và <see cref="KhoangTrongDaiNhat"/> lọc; không thì đơn giờ sai làm phồng số đơn "đã xét" và lách ngưỡng "quá ít đơn". Khớp = SKU của
    /// đơn trùng khoá của ít nhất một SP của shop bán, <b>kể cả SP đã mất</b> (SP đã xoá không được làm tụt tỉ lệ).</summary>
    public static SellerShopOrderMatch TiLeKhop(IEnumerable<DonDeTinhBan> dons, IEnumerable<SellerShopSaleCandidate> sanPham,
        DateTimeOffset? tuLuc, DateTimeOffset? denLuc = null)
    {
        var khoa = sanPham.Select(sp => KhoaSanPham(sp.ParentSku, sp.Name)).Where(k => k is not null).ToHashSet(StringComparer.Ordinal);
        int xet = 0, coSku = 0, khop = 0;
        foreach (var d in dons)
        {
            if (ShopeeShippingNav.LaDonHuy(d.Status, d.StatusDescription, d.CancelReason)) continue;
            if (tuLuc is { } tu && !(GioDon(d.FirstSeenAt, d.SyncedAt) is { } t && t >= tu)) continue;
            if (denLuc is { } den && GioDon(d.FirstSeenAt, d.SyncedAt) is { } tg && tg > den) continue;
            xet++;
            var skus = SkuCuaDon(d.ItemsJson, d.Sku);
            if (skus.Count == 0) continue;
            coSku++;
            if (skus.Any(khoa.Contains!)) khop++;
        }
        return new SellerShopOrderMatch(xet, coSku, khop);
    }

    /// <summary>Cả luật: đơn của shop check đơn + SP của shop bán → <see cref="SellerShopSalesResponse"/>. <paramref name="soNgay"/> null =
    /// không tính khoảng trống / tỉ lệ khớp (client không gửi <c>days</c>).</summary>
    public static SellerShopSalesResponse Tinh(long ordersShopId, IReadOnlyList<DonDeTinhBan> dons,
        IReadOnlyCollection<SellerShopSaleCandidate> sanPham, DateTimeOffset bayGio, int? soNgay = null)
    {
        var som = DonSomNhat(dons);
        return new SellerShopSalesResponse(ordersShopId, som, TinhChoSanPham(sanPham.Where(sp => !sp.Gone), GomTheoSku(dons)),
            OrdersTo: DonKhongHuyMoiNhat(dons, bayGio), LastPushAt: LanDayGanNhat(dons),
            LongestGap: soNgay is { } n ? KhoangTrongDaiNhat(dons, bayGio, n, som) : null,
            Match: soNgay is { } m ? TiLeKhop(dons, sanPham, bayGio.AddDays(-m), bayGio) : null, WindowDays: soNgay);
    }
}
