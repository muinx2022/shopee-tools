using System;
using System.Collections.Generic;
using System.Linq;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>Một SP cần gắn video: shop chứa nó + khoá <c>kind:productId</c>.</summary>
internal readonly record struct SpCanGan(string KhoaShop, string TenShop, string Kind, string ProductId)
{
    /// <summary>Khoá extension dùng: <c>live:123</c> / <c>draft:456</c>.</summary>
    public string KhoaSp => $"{Kind}:{ProductId}";
}

/// <summary>Một phần việc chia đều: các SP (Gắn video) hoặc các shop (Đồng bộ / Xoá bản nháp) của MỘT tiến trình.</summary>
internal sealed record PhanViecTienTrinh(
    int ChiSo,
    IReadOnlyList<SpCanGan> Sp,
    IReadOnlyList<string> KhoaShop);

/// <summary>Một lô khi có hạn mức K: tối đa K SP, không trộn hai shop.</summary>
internal sealed record LoSpTienTrinh(
    int ChiSo,
    string KhoaShop,
    string TenShop,
    IReadOnlyList<SpCanGan> Sp);

/// <summary>
/// Hàm thuần chia việc cho nhiều tiến trình (plans/2026-12-19-so-tien-trinh-auto.md mục 3.2).
/// Host chỉ gọi; không đụng trình duyệt.
/// </summary>
internal static class ChiaViecTienTrinh
{
    /// <summary>Trần số tiến trình (profile) trên ribbon / màn Gắn video.</summary>
    internal const int TranTienTrinh = 8;

    /// <summary>Trần số tab gắn video song song trong cùng một shop.</summary>
    internal const int TranTabMoiShop = 6;

    /// <summary>Trần tổng số luồng gắn video đồng thời (<c>Số profile × Số tab/shop ≤ 16</c>).</summary>
    internal const int TranTongLuongGanVideo = 16;

    /// <summary>Số lần giao lại tối đa cho một việc lỗi.</summary>
    internal const int TranGiaoLai = 3;

    /// <summary>N = 1 và ô SP trống: đường một cửa sổ xem cũ (Gắn video).</summary>
    internal static bool LaDuongMotCuaSo(int soTienTrinh, int? soSpMoiTienTrinh)
        => soTienTrinh == 1 && soSpMoiTienTrinh is null;

    /// <summary>M = 1 profile, K = 1 tab/shop và ô SP/tab trống: đường một cửa sổ một tab cũ.</summary>
    internal static bool LaDuongMotCuaSoDaTab(int soProfile, int soTabMoiShop, int? soSpMoiTab)
        => soProfile == 1 && soTabMoiShop == 1 && soSpMoiTab is null;

    /// <summary>Nhãn dòng trạng thái trực tiếp cho (profileSlot, tabSlot). Null = để UI hiện <c>"Tiến trình {Slot}"</c>.</summary>
    internal static string? NhanSlotGanVideo(int soProfile, int soTabMoiShop, int profileSlot, int tabSlot)
    {
        if (soTabMoiShop <= 1) return null;
        return soProfile <= 1 ? $"Tab {tabSlot}" : $"P{profileSlot} · Tab {tabSlot}";
    }

    /// <summary>
    /// Việc này có vào đường nhiều tiến trình không.
    /// Gắn video: N &gt; 1 hoặc K có số. Đồng bộ / Xoá bản nháp / Auto Upload: chỉ N &gt; 1 (bỏ qua K).
    /// Mở list shop và tự xoá SP đang bán: luôn một cửa sổ.
    /// </summary>
    internal static bool CanNhieuTienTrinh(ViecQuanLySp viec, int soTienTrinh, int? soSpMoiTienTrinh)
    {
        if (viec == ViecQuanLySp.Video)
            return !LaDuongMotCuaSo(soTienTrinh, soSpMoiTienTrinh);
        if (viec is ViecQuanLySp.DongBo or ViecQuanLySp.XoaNhap or ViecQuanLySp.UploadSp)
            return soTienTrinh > 1;
        return false;
    }

    /// <summary>Việc chia theo shop (mỗi việc một shop), bỏ qua ô SP/tiến trình.</summary>
    internal static bool LaViecChiaShop(ViecQuanLySp viec)
        => viec is ViecQuanLySp.DongBo or ViecQuanLySp.XoaNhap or ViecQuanLySp.UploadSp;

    /// <summary>
    /// Chia <paramref name="tong"/> phần tử liên tiếp thành <paramref name="soPhan"/> khúc; phần dư rải từ khúc đầu
    /// (500 / 5 → 100 mỗi khúc; 500 / 3 → 167, 167, 166).
    /// </summary>
    internal static IReadOnlyList<(int BatDau, int SoLuong)> ChiaDeuChiSo(int tong, int soPhan)
    {
        if (tong < 0) throw new ArgumentOutOfRangeException(nameof(tong));
        if (soPhan < 1) throw new ArgumentOutOfRangeException(nameof(soPhan));
        if (tong == 0) return Array.Empty<(int, int)>();
        var n = Math.Min(soPhan, tong);
        var coBan = tong / n;
        var du = tong % n;
        var ds = new List<(int, int)>(n);
        var i = 0;
        for (var p = 0; p < n; p++)
        {
            var sl = coBan + (p < du ? 1 : 0);
            ds.Add((i, sl));
            i += sl;
        }
        return ds;
    }

    /// <summary>Chia đều danh sách SP thành N phần liên tiếp; trong một shop giữ thứ tự SP. Gắn video nhiều tiến trình gọi trên SP của TỪNG shop.</summary>
    internal static IReadOnlyList<PhanViecTienTrinh> ChiaDeuSp(IReadOnlyList<SpCanGan> ds, int soTienTrinh)
    {
        ds ??= Array.Empty<SpCanGan>();
        var cat = ChiaDeuChiSo(ds.Count, soTienTrinh);
        var kq = new List<PhanViecTienTrinh>(cat.Count);
        for (var i = 0; i < cat.Count; i++)
        {
            var (bd, sl) = cat[i];
            var phan = new SpCanGan[sl];
            for (var j = 0; j < sl; j++) phan[j] = ds[bd + j];
            kq.Add(new PhanViecTienTrinh(i, phan, phan.Select(s => s.KhoaShop).Distinct(StringComparer.Ordinal).ToArray()));
        }
        return kq;
    }

    /// <summary>Chia đều danh sách shop thành N phần liên tiếp.</summary>
    internal static IReadOnlyList<PhanViecTienTrinh> ChiaDeuShop(IReadOnlyList<string> khoaShop, int soTienTrinh)
    {
        khoaShop ??= Array.Empty<string>();
        var cat = ChiaDeuChiSo(khoaShop.Count, soTienTrinh);
        var kq = new List<PhanViecTienTrinh>(cat.Count);
        for (var i = 0; i < cat.Count; i++)
        {
            var (bd, sl) = cat[i];
            var phan = new string[sl];
            for (var j = 0; j < sl; j++) phan[j] = khoaShop[bd + j];
            kq.Add(new PhanViecTienTrinh(i, Array.Empty<SpCanGan>(), phan));
        }
        return kq;
    }

    /// <summary>
    /// Cắt danh sách SP thành lô liên tiếp, mỗi lô tối đa <paramref name="soSpMoiLo"/> SP,
    /// không trộn hai shop trong một lô. Shop còn 30 SP và K = 50 thì lô đó 30.
    /// Gắn video nhiều tiến trình cắt lô trên SP của từng shop.
    /// </summary>
    internal static IReadOnlyList<LoSpTienTrinh> CatLoSp(IReadOnlyList<SpCanGan> ds, int soSpMoiLo)
    {
        if (soSpMoiLo < 1) throw new ArgumentOutOfRangeException(nameof(soSpMoiLo));
        ds ??= Array.Empty<SpCanGan>();
        var kq = new List<LoSpTienTrinh>();
        var i = 0;
        while (i < ds.Count)
        {
            var shop = ds[i].KhoaShop;
            var ten = ds[i].TenShop;
            var lo = new List<SpCanGan>();
            while (i < ds.Count && lo.Count < soSpMoiLo && string.Equals(ds[i].KhoaShop, shop, StringComparison.Ordinal))
            {
                lo.Add(ds[i]);
                i++;
            }
            kq.Add(new LoSpTienTrinh(kq.Count, shop, ten, lo));
        }
        return kq;
    }

    /// <summary>
    /// Chia danh sách SP của một shop cho <paramref name="soTienTrinhHoatDong"/> tiến trình đang hoạt động với trần mỗi lô <paramref name="soSpToiDaMoiLo"/>.
    /// - Khi K trống, hoặc khi số tiến trình hoạt động &gt; 1 và tổng SP &lt;= m * K: chia đều thành tối đa m phần (mỗi phần chắc chắn &lt;= K, mọi tiến trình hoạt động đều có việc ngang nhau: vd 36 SP, N=3, K=50 → 12, 12, 12).
    /// - Khi m == 1 hoặc tổng SP &gt; m * K: cắt theo lô tối đa K SP (<see cref="CatLoSp"/>) để không lô nào vượt trần K (vd 200 SP, N=3, K=50 → 50, 50, 50, 50; 50 SP, N=2, K=20 → 20, 20, 10).
    /// </summary>
    internal static List<ViecHangDoi> TaoHangViecSpChoShop(
        string khoaShop,
        IReadOnlyList<SpCanGan> ds,
        int soTienTrinhHoatDong,
        int? soSpToiDaMoiLo,
        string hauToId = "")
    {
        ds ??= Array.Empty<SpCanGan>();
        var m = Math.Max(1, soTienTrinhHoatDong);
        if (soSpToiDaMoiLo is int han)
        {
            if (han < 1) throw new ArgumentOutOfRangeException(nameof(soSpToiDaMoiLo));
            if (m > 1 && ds.Count <= (long)m * han)
            {
                return ChiaDeuSp(ds, m)
                    .Select(p => new ViecHangDoi($"shop-{khoaShop}-phan-{p.ChiSo}{hauToId}", p, null))
                    .ToList();
            }
            return CatLoSp(ds, han)
                .Select(lo => new ViecHangDoi($"shop-{khoaShop}-lo-{lo.ChiSo}{hauToId}", null, lo))
                .ToList();
        }
        return ChiaDeuSp(ds, m)
            .Select(p => new ViecHangDoi($"shop-{khoaShop}-phan-{p.ChiSo}{hauToId}", p, null))
            .ToList();
    }
}
