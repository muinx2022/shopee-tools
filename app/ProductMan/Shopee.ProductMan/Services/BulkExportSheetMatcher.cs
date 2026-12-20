using System.Text.RegularExpressions;

namespace Shopee.Upload.Services;

/// <summary>
/// Khớp tự động tên sheet trong file Excel gốc dùng chung với một shop (hàm thuần, dễ test).
/// So khớp chính xác sau khi trim + gom nhiều khoảng trắng thành 1 dấu cách + không phân biệt hoa thường
/// (KHÔNG đoán theo chuỗi con để tránh shop "abc" khớp nhầm sheet "abc1").
/// </summary>
public static partial class BulkExportSheetMatcher
{
    /// <summary>Tìm tên sheet khớp với các tên đại diện của shop theo thứ tự ưu tiên:
    /// nhãn shop (<paramref name="label"/>) → tên shop đã đồng bộ trên Hub (<paramref name="hubShopName"/>) →
    /// tên shop của tài khoản Product Man (<paramref name="pmShopLogin"/>) → tài khoản đăng nhập (<paramref name="shopeeLogin"/>).
    /// Trả đúng tên gốc của sheet trong file Excel, hoặc null nếu không khớp.</summary>
    public static string? MatchSheet(IReadOnlyList<string> sheetNames, string? label, string? hubShopName = null, string? shopeeLogin = null, string? pmShopLogin = null)
    {
        if (sheetNames.Count == 0) return null;
        var byNorm = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sheetNames)
        {
            var norm = Normalize(s);
            if (norm.Length > 0) byNorm.TryAdd(norm, s);
        }
        if (byNorm.Count == 0) return null;

        foreach (var candidate in new[] { label, hubShopName, pmShopLogin, shopeeLogin })
        {
            var norm = Normalize(candidate);
            if (norm.Length > 0 && byNorm.TryGetValue(norm, out var hit))
                return hit;
        }
        return null;
    }

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return MultiSpace().Replace(value.Trim(), " ");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpace();
}
