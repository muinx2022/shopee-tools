using System;
using System.Collections.Generic;
using System.Globalization;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Bộ đệm danh sách SP cần gắn video của shop hiện tại (nạp 1 lần từ <c>videoList</c>).
/// Các tiến trình ngang hàng 1…N rút lát cắt <see cref="KeHoachGanVideoPreplanned"/> từ đây theo <c>itemIds</c>
/// để chạy thẳng <c>SELLER_VIDEO_START</c>, không quét lại danh sách SP.
/// </summary>
internal sealed class BoDemGanVideoShop
{
    private readonly object _khoa = new();
    private readonly Dictionary<string, SpCanGanVideo> _theoKhoa = new(StringComparer.Ordinal);
    private long? _shopIdNumeric;

    private BoDemGanVideoShop(
        string khoaShop,
        string? shopName,
        long? shopIdNumeric,
        int? tongSpDangBan,
        int soCanGanBanDau,
        int? soBoQua,
        IReadOnlyList<SpCanGanVideo> items)
    {
        KhoaShop = khoaShop;
        ShopName = shopName;
        _shopIdNumeric = shopIdNumeric is > 0 ? shopIdNumeric : null;
        TongSpDangBan = tongSpDangBan;
        SoCanGanBanDau = soCanGanBanDau;
        SoBoQua = soBoQua;
        foreach (var it in items)
        {
            _theoKhoa[it.KhoaSp] = it;
        }
    }

    public string KhoaShop { get; }
    public string? ShopName { get; }
    public long? ShopIdNumeric { get { lock (_khoa) return _shopIdNumeric; } }
    public int? TongSpDangBan { get; }
    public int SoCanGanBanDau { get; }
    public int? SoBoQua { get; }

    public int SoPhanTuPreplanned
    {
        get
        {
            lock (_khoa)
            {
                var n = 0;
                foreach (var sp in _theoKhoa.Values)
                {
                    if (sp.CoDuLieuPreplanned) n++;
                }
                return n;
            }
        }
    }

    public static BoDemGanVideoShop TuKetQuaDem(
        ShopListItem shop,
        string khoaShop,
        KetQuaDemSpGanVideo dem,
        string? verifiedShopIdFallback = null)
    {
        var shopId = dem.ShopIdNumeric is > 0 ? dem.ShopIdNumeric : ParseLongDuong(verifiedShopIdFallback);
        var shopName = !string.IsNullOrWhiteSpace(dem.ShopName) ? dem.ShopName : shop.ShopName;
        return new BoDemGanVideoShop(
            khoaShop,
            shopName,
            shopId,
            dem.TongSpDangBan,
            dem.Items.Count,
            dem.SoBoQua,
            dem.Items);
    }

    public void CapNhatShopIdDaXacMinh(string? spShopId)
    {
        var id = ParseLongDuong(spShopId);
        if (id is null) return;
        lock (_khoa)
        {
            _shopIdNumeric ??= id;
        }
    }

    /// <summary>
    /// Cắt gói <see cref="KeHoachGanVideoPreplanned"/> đúng thứ tự <paramref name="itemIds"/> của lô.
    /// Trả <c>null</c> nếu thiếu <c>shopId</c> số hoặc có bất kỳ SP nào thiếu trường <c>VideoJob</c> (rơi êm về <c>itemIds</c> cũ).
    /// </summary>
    public KeHoachGanVideoPreplanned? LayKeHoachLo(IReadOnlyList<string>? itemIds, string? verifiedShopIdFallback = null)
    {
        if (itemIds is null || itemIds.Count == 0) return null;
        lock (_khoa)
        {
            var shopId = _shopIdNumeric ?? ParseLongDuong(verifiedShopIdFallback);
            if (shopId is null or <= 0 or > SpCanGanVideo.MaxSafeJsInt) return null;
            var ds = new List<SpCanGanVideo>(itemIds.Count);
            var daCo = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in itemIds)
            {
                if (!_theoKhoa.TryGetValue(id, out var sp) || !sp.CoDuLieuPreplanned)
                    return null;
                if (daCo.Add(sp.KhoaSp))
                    ds.Add(sp);
            }
            return ds.Count == 0 ? null : new KeHoachGanVideoPreplanned(shopId.Value, ShopName, ds);
        }
    }

    private static long? ParseLongDuong(string? s)
        => long.TryParse(s?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
}
