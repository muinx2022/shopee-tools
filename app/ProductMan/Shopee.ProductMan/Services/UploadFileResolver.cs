using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Shopee.Core.MassUpload.Export;

namespace Shopee.Upload.Services;

/// <summary>Thông tin một shop đã cấu hình ở Product Man dùng để khớp file xuất theo tên shop / sheet / shop_id.</summary>
public sealed record UploadShopDescriptor(
    string Id,
    string Label,
    string? Sheet,
    string? ShopeeLogin,
    long? ShopeeShopId,
    string? HubShopName = null);

/// <summary>Bản chụp cấu hình xuất của Product Man (thư mục xuất + danh sách shop) tại thời điểm chạy Upload sản phẩm.</summary>
public sealed record UploadCatalog(
    string ExportDirectory,
    IReadOnlyList<UploadShopDescriptor> Shops);

/// <summary>
/// Tìm và sắp xếp các file <c>.xlsx</c> trong thư mục xuất của Product Man cho từng shop trên list shop.
/// <para>Hỗ trợ cả file do Product Man xuất (<c>&lt;shop&gt;_&lt;ngành&gt;_&lt;ngày giờ&gt;_&lt;n&gt;.xlsx</c>), file đặt theo tên shop / sheet
/// (<c>&lt;tên&gt;.xlsx</c>, <c>&lt;tên&gt;_1.xlsx</c>, <c>&lt;tên&gt;-1.xlsx</c>, <c>&lt;tên&gt; 1.xlsx</c>) và thư mục con mang tên shop / sheet.
/// Sắp xếp tự nhiên theo số thứ tự (<c>1, 2, 3, ..., 10, 11</c>).</para>
/// </summary>
public static partial class UploadFileResolver
{
    private static readonly HashSet<string> IgnoredSubdirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "da-upload",
        "uploaded",
        "done",
    };

    /// <summary>Kiểm tra thư mục xuất đã sẵn sàng trước khi mở trình duyệt chưa. Trả <c>null</c> = sẵn sàng; khác null = câu lý do.</summary>
    public static string? CheckReady(string? exportDirectory)
    {
        var dir = (exportDirectory ?? string.Empty).Trim();
        if (dir.Length == 0)
        {
            return "Chưa cấu hình \"Thư mục ghi file xuất\" ở tab Cấu hình của Product Man — chọn thư mục chứa file .xlsx rồi chạy lại.";
        }
        if (!Directory.Exists(dir))
        {
            return $"Thư mục xuất không tồn tại: {dir} — kiểm tra lại \"Thư mục ghi file xuất\" ở tab Cấu hình của Product Man.";
        }
        if (!HasAnyXlsx(dir))
        {
            return $"Thư mục xuất chưa có file .xlsx nào: {dir}.";
        }
        return null;
    }

    /// <summary>Thư mục (hoặc thư mục con trực tiếp không ẩn) có ít nhất một file <c>.xlsx</c> (bỏ qua file tạm <c>~$*</c>) không.</summary>
    public static bool HasAnyXlsx(string exportDirectory)
    {
        if (string.IsNullOrWhiteSpace(exportDirectory) || !Directory.Exists(exportDirectory)) return false;
        try
        {
            if (EnumerateXlsxFiles(exportDirectory).Any()) return true;
            foreach (var sub in Directory.EnumerateDirectories(exportDirectory))
            {
                var name = Path.GetFileName(sub);
                if (IsIgnoredSubdir(name)) continue;
                if (EnumerateXlsxFiles(sub).Any()) return true;
            }
        }
        catch { /* bỏ qua lỗi truy cập một thư mục con */ }
        return false;
    }

    /// <summary>
    /// Tìm danh sách file <c>.xlsx</c> của MỘT shop trên picker (<paramref name="pickerShopId"/>, <paramref name="pickerShopName"/>,
    /// <paramref name="pickerLoginName"/>, kèm <paramref name="verifiedSpShopId"/> nếu đã xác minh trong DB) trong <paramref name="catalog"/>.
    /// Trả danh sách đường dẫn đầy đủ đã sắp xếp tăng dần theo số thứ tự tự nhiên (<c>1, 2, 3, ..., 10</c>).
    /// </summary>
    public static IReadOnlyList<string> FindShopFiles(
        UploadCatalog? catalog,
        string? pickerShopId,
        string? pickerShopName,
        string? pickerLoginName,
        string? verifiedSpShopId = null)
    {
        if (catalog is null || string.IsNullOrWhiteSpace(catalog.ExportDirectory) || !Directory.Exists(catalog.ExportDirectory))
        {
            return Array.Empty<string>();
        }

        var matched = MatchDescriptor(catalog.Shops, pickerShopId, pickerShopName, pickerLoginName, verifiedSpShopId);
        var candidates = BuildCandidates(matched, pickerShopName, pickerLoginName);
        if (candidates.Count == 0) return Array.Empty<string>();

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var file in EnumerateXlsxFiles(catalog.ExportDirectory))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                if (MatchesAnyCandidate(stem, candidates))
                {
                    found.Add(file);
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(catalog.ExportDirectory))
            {
                var dirName = Path.GetFileName(sub);
                if (IsIgnoredSubdir(dirName)) continue;
                if (!candidates.Any(c => string.Equals(dirName, c, StringComparison.OrdinalIgnoreCase))) continue;
                foreach (var file in EnumerateXlsxFiles(sub))
                {
                    found.Add(file);
                }
            }
        }
        catch { /* lỗi đọc đĩa: trả những gì đã thấy */ }

        var list = found.ToList();
        list.Sort(NaturalFilePathComparer.Instance);
        return list;
    }

    /// <summary>Khớp shop trên picker với bản ghi <see cref="UploadShopDescriptor"/> của Product Man theo ưu tiên:
    /// (1) <c>ShopeeShopId</c> khớp <paramref name="verifiedSpShopId"/> / <paramref name="pickerShopId"/>;
    /// (2) tên chuẩn hoá (<see cref="BulkExportSheetMatcher.Normalize"/>) của Label / HubShopName / ShopeeLogin / Sheet;
    /// (3) tên file an toàn (<see cref="MassUploadExporter.SafeFileName"/>).</summary>
    internal static UploadShopDescriptor? MatchDescriptor(
        IReadOnlyList<UploadShopDescriptor>? shops,
        string? pickerShopId,
        string? pickerShopName,
        string? pickerLoginName,
        string? verifiedSpShopId)
    {
        if (shops is null || shops.Count == 0) return null;

        // 1. Khớp chắc chắn theo shop_id Shopee (từ sp_shop_id đã xác minh hoặc shopId của picker).
        foreach (var rawId in new[] { verifiedSpShopId, pickerShopId })
        {
            if (long.TryParse((rawId ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sid) && sid > 0)
            {
                var byId = shops.FirstOrDefault(s => s.ShopeeShopId == sid);
                if (byId is not null) return byId;
            }
        }

        // 2. Khớp theo tên chuẩn hoá (giống BulkExportSheetMatcher).
        var pickerNorms = new[] { pickerShopName, pickerLoginName }
            .Select(BulkExportSheetMatcher.Normalize)
            .Where(s => s.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (pickerNorms.Count > 0)
        {
            foreach (var s in shops)
            {
                if (MatchesNormalized(pickerNorms, s.Label, s.HubShopName, s.ShopeeLogin, s.Sheet))
                {
                    return s;
                }
            }
        }

        // 3. Khớp theo SafeFileName (vd "Shop A" ↔ "Shop-A").
        var pickerSafes = new[] { pickerShopName, pickerLoginName }
            .Select(SafeOrEmpty)
            .Where(s => s.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (pickerSafes.Count > 0)
        {
            foreach (var s in shops)
            {
                if (new[] { s.Label, s.HubShopName, s.ShopeeLogin, s.Sheet }.Select(SafeOrEmpty).Any(k => k.Length > 0 && pickerSafes.Contains(k)))
                {
                    return s;
                }
            }
        }

        return null;
    }

    private static bool MatchesNormalized(HashSet<string> targets, params string?[] values)
    {
        foreach (var v in values)
        {
            var n = BulkExportSheetMatcher.Normalize(v);
            if (n.Length > 0 && targets.Contains(n)) return true;
        }
        return false;
    }

    /// <summary>Gom mọi tên đại diện có thể xuất hiện ở đầu tên file của shop (Label, Label-Id khi xuất hàng loạt trùng nhãn, Sheet, HubShopName, ShopeeLogin, picker ShopName/LoginName và dạng SafeFileName).</summary>
    internal static IReadOnlyList<string> BuildCandidates(UploadShopDescriptor? desc, string? pickerShopName, string? pickerLoginName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void Add(string? raw)
        {
            var t = (raw ?? string.Empty).Trim();
            if (t.Length > 0 && seen.Add(t)) result.Add(t);
            var safe = SafeOrEmpty(t);
            if (safe.Length > 0 && seen.Add(safe)) result.Add(safe);
        }

        if (desc is not null)
        {
            Add(desc.Label);
            if (!string.IsNullOrWhiteSpace(desc.Id))
            {
                var baseName = string.IsNullOrWhiteSpace(desc.Label) ? desc.Id.Trim() : desc.Label.Trim();
                Add($"{baseName}-{desc.Id.Trim()}");
            }
            Add(desc.Sheet);
            Add(desc.HubShopName);
            Add(desc.ShopeeLogin);
        }

        Add(pickerShopName);
        Add(pickerLoginName);
        return result;
    }

    /// <summary>
    /// Tên file (không đuôi <c>.xlsx</c>) có thuộc ứng viên <paramref name="candidate"/> không:
    /// khớp đúng (<c>shop.xlsx</c>), tiền tố ngăn bằng <c>_</c> (<c>shop_Nganh_20261215_1.xlsx</c>, <c>shop_1.xlsx</c>),
    /// hoặc hậu tố số sau <c>-</c> / dấu cách (<c>shop-1.xlsx</c>, <c>shop 2.xlsx</c>).
    /// Không khớp tiền tố tuỳ tiện (tránh <c>shop-a</c> khớp nhầm <c>shop-a-vip_1.xlsx</c>).
    /// </summary>
    internal static bool MatchesCandidate(string stem, string candidate)
    {
        if (string.IsNullOrWhiteSpace(stem) || string.IsNullOrWhiteSpace(candidate)) return false;
        if (string.Equals(stem, candidate, StringComparison.OrdinalIgnoreCase)) return true;
        if (stem.Length <= candidate.Length || !stem.StartsWith(candidate, StringComparison.OrdinalIgnoreCase)) return false;

        var sep = stem[candidate.Length];
        if (sep == '_') return true;
        if (sep is '-' or ' ')
        {
            var rest = stem[(candidate.Length + 1)..];
            return TrailingDigitsOnly().IsMatch(rest);
        }
        return false;
    }

    private static bool MatchesAnyCandidate(string stem, IReadOnlyList<string> candidates)
    {
        foreach (var c in candidates)
        {
            if (MatchesCandidate(stem, c)) return true;
        }
        return false;
    }

    private static string SafeOrEmpty(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return MassUploadExporter.SafeFileName(raw, string.Empty);
    }

    private static bool IsIgnoredSubdir(string? name)
        => string.IsNullOrWhiteSpace(name) || name.StartsWith('.') || IgnoredSubdirs.Contains(name);

    private static IEnumerable<string> EnumerateXlsxFiles(string dir)
    {
        foreach (var path in Directory.EnumerateFiles(dir, "*.xlsx", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith("~$", StringComparison.Ordinal)) continue;
            yield return path;
        }
    }

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex TrailingDigitsOnly();

    /// <summary>So sánh đường dẫn file theo tên không đuôi dạng tự nhiên (<c>_1</c> &lt; <c>_2</c> &lt; <c>_10</c>).</summary>
    internal sealed class NaturalFilePathComparer : IComparer<string>
    {
        public static readonly NaturalFilePathComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var nx = Path.GetFileNameWithoutExtension(x);
            var ny = Path.GetFileNameWithoutExtension(y);
            var cmp = CompareNatural(nx, ny);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(x, y);
        }

        internal static int CompareNatural(string a, string b)
        {
            int ia = 0, ib = 0;
            while (ia < a.Length && ib < b.Length)
            {
                var da = char.IsAsciiDigit(a[ia]);
                var db = char.IsAsciiDigit(b[ib]);
                if (da && db)
                {
                    var sa = ia;
                    while (ia < a.Length && char.IsAsciiDigit(a[ia])) ia++;
                    var sb = ib;
                    while (ib < b.Length && char.IsAsciiDigit(b[ib])) ib++;

                    var na = a.AsSpan(sa, ia - sa).TrimStart('0');
                    var nb = b.AsSpan(sb, ib - sb).TrimStart('0');
                    var lenCmp = na.Length.CompareTo(nb.Length);
                    if (lenCmp != 0) return lenCmp;
                    var numCmp = na.CompareTo(nb, StringComparison.Ordinal);
                    if (numCmp != 0) return numCmp;
                    // Cùng giá trị số (vd "01" vs "1"): chuỗi ngắn hơn đứng trước.
                    var rawLenCmp = (ia - sa).CompareTo(ib - sb);
                    if (rawLenCmp != 0) return rawLenCmp;
                }
                else
                {
                    var ca = char.ToUpperInvariant(a[ia++]);
                    var cb = char.ToUpperInvariant(b[ib++]);
                    if (ca != cb) return ca.CompareTo(cb);
                }
            }
            return a.Length.CompareTo(b.Length);
        }
    }
}
