using System.Globalization;

namespace Shopee.Upload.Services;

/// <summary>Phân trang + lọc theo ô "Tên" / "SKU" của lưới SP trên màn "Đồng bộ Shopee". Hàm thuần (không WPF).</summary>
public static class PhanTrangSp
{
    /// <summary>Các cỡ trang chọn được.</summary>
    public static readonly IReadOnlyList<int> CoTrang = [50, 100, 200];

    public const int MacDinh = 100;

    /// <summary>Cỡ trang hợp lệ (không thuộc <see cref="CoTrang"/> thì lấy <see cref="MacDinh"/>).</summary>
    public static int ChuanCoTrang(int size) => CoTrang.Contains(size) ? size : MacDinh;

    /// <summary>Số trang (tối thiểu 1, kể cả khi không có SP nào).</summary>
    public static int SoTrang(int tong, int coTrang)
    {
        coTrang = ChuanCoTrang(coTrang);
        return tong <= 0 ? 1 : (tong + coTrang - 1) / coTrang;
    }

    /// <summary>Đưa số trang về trong khoảng 1..<see cref="SoTrang"/>.</summary>
    public static int KepTrang(int trang, int tong, int coTrang) => Math.Clamp(trang, 1, SoTrang(tong, coTrang));

    /// <summary>Các phần tử của trang <paramref name="trang"/> (đã kẹp).</summary>
    public static List<T> Cat<T>(IReadOnlyList<T> tatCa, int trang, int coTrang)
    {
        coTrang = ChuanCoTrang(coTrang);
        var t = KepTrang(trang, tatCa.Count, coTrang);
        return tatCa.Skip((t - 1) * coTrang).Take(coTrang).ToList();
    }

    /// <summary>Ô "Tên": tên SP chứa chuỗi (không phân biệt hoa thường). Ô trống = khớp hết.</summary>
    public static bool KhopTen(string? ten, string? q) =>
        string.IsNullOrWhiteSpace(q) || (ten ?? "").Contains(q.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Ô "SKU": SKU chứa chuỗi (không phân biệt hoa thường), hoặc itemId mới / gốc chứa chuỗi. Ô trống = khớp hết.</summary>
    public static bool KhopSku(string? sku, long itemId, long? itemIdGoc, string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return true;
        q = q.Trim();
        return (sku ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
               || itemId.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal)
               || (itemIdGoc?.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal) ?? false);
    }
}
