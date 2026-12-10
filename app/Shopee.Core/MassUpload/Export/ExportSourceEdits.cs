using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Shopee.Core.MassUpload.Export;

/// <summary>Giá user sửa của một dòng nguồn (đã đọc được): <see cref="Sell"/> = giá bán; <see cref="Original"/> = giá gốc (null =
/// sheet KHÔNG có cột giá gốc → mọi phân loại lấy <see cref="Sell"/>; có → cộng chênh <c>Sell − Original</c> (≥ 0) vào giá cào từng phân loại).</summary>
public sealed record ExportRowPrice(long Sell, long? Original);

/// <summary>
/// Dữ liệu user sửa ở file Excel nguồn cho MỘT SP (GĐ8d), lấy từ đúng dòng của SP (dòng đầu khi SP trùng dòng). <see cref="Name"/> /
/// <see cref="Description"/> null = ô rỗng (dùng dữ liệu cào). <see cref="Price"/> null = không dùng giá Excel: do ô giá bán rỗng (user không sửa giá —
/// không phải lỗi, không cảnh báo) hoặc do ô giá có chữ mà đọc không ra, khi đó <see cref="PriceProblem"/> là câu cảnh báo (giá cào được dùng).
/// </summary>
public sealed record ExportRowEdit(string? Name, string? Description, ExportRowPrice? Price, string? PriceProblem);

/// <summary>Khoá cột (đúng chữ tiêu đề trong <c>ScrapeLinkItem.Values</c>) của các cột sửa; null = sheet không có cột đó.</summary>
public sealed record ExportEditColumns(string? Name, string? Description, string? Sell, string? Original);

/// <summary>Tình trạng cột sửa của sheet nguồn, kèm theo <see cref="ExportSource"/>: để báo thiếu cột MỘT lần cho cả lượt.
/// <see cref="HasHeaderRow"/> false = sheet không có dòng tiêu đề (không tìm được cột nào).</summary>
public sealed record ExportEditSheet(bool HasHeaderRow, bool HasName, bool HasDescription, bool HasSell, bool HasOriginal);

/// <summary>Phần nào của SP đã dùng dữ liệu Excel (sau khi áp vào listing).</summary>
public readonly record struct ExportEditUse(bool Name, bool Description, bool Price);

/// <summary>Số SP đã xuất dùng dữ liệu Excel, theo từng phần; phần còn lại rơi về dữ liệu cào. <see cref="AllFromExcel"/> = SP dùng Excel cả
/// tên, mô tả lẫn giá.</summary>
public sealed record ExportEditReport(int Products, int NameFromExcel, int DescriptionFromExcel, int PriceFromExcel, int AllFromExcel)
{
    public int NameFallback => Products - NameFromExcel;
    public int DescriptionFallback => Products - DescriptionFromExcel;
    public int PriceFallback => Products - PriceFromExcel;

    /// <summary>SP có ít nhất một phần (tên / mô tả / giá) rơi về dữ liệu cào.</summary>
    public int FallbackProducts => Products - AllFromExcel;
}

/// <summary>
/// GĐ8d — "dữ liệu đã sửa" nằm ngay trong file Excel nguồn (cùng sheet, cùng dòng với SP). Hàm thuần: tìm cột theo tiêu đề, đọc giá kiểu
/// Việt Nam, dựng dòng sửa, áp vào <see cref="ShopeeListing"/> trước khi map. Làm sạch / cắt giới hạn tên – mô tả vẫn do
/// <see cref="MassUploadMapper"/> làm (một luật duy nhất).
/// </summary>
public static class ExportEdits
{
    public const string NameHeader = "Tên sp đã sửa";
    public const string DescriptionHeader = "Mô tả sản phẩm";
    public const string SellHeader = "giá bán";
    public const string OriginalHeader = "giá gốc";

    /// <summary>Tìm các cột sửa theo TIÊU ĐỀ (bỏ dấu, không phân biệt hoa thường, bỏ mọi khoảng trắng): "Tên sp đã sửa" và "Mô tả sản
    /// phẩm" khớp nguyên cả tiêu đề; "giá bán…" / "giá gốc…" khớp phần ĐẦU tiêu đề ("giá bán (giá gốc +150k)" là cột giá bán, không phải giá
    /// gốc). Hai cột cùng khớp MỘT loại → NÉM <see cref="InvalidOperationException"/> nêu tên các cột trùng (không tự chọn cột trái; người gọi
    /// dừng lượt như khi thiếu cột SKU). <paramref name="headers"/> đánh số từ 1 như <c>HarvestWorkbookReader.Layout</c> nhưng phải là tiêu đề
    /// THÔ của dòng 1 (Layout đổi tiêu đề trùng thành chữ cột, sẽ che mất cột trùng); sheet không có dòng tiêu đề thì không cột nào.</summary>
    public static ExportEditColumns Find(IReadOnlyList<string?> headers, bool hasHeaderRow, string sheetName = "")
    {
        if (!hasHeaderRow) return new ExportEditColumns(null, null, null, null);
        List<string> name = [], description = [], sell = [], original = [];
        for (var c = 1; c < headers.Count; c++)
        {
            if (headers[c] is not { Length: > 0 } h) continue;
            var key = Fold(h);
            if (key == Fold(NameHeader)) name.Add(h);
            else if (key == Fold(DescriptionHeader)) description.Add(h);
            else if (key.StartsWith(Fold(SellHeader), StringComparison.Ordinal)) sell.Add(h);
            else if (key.StartsWith(Fold(OriginalHeader), StringComparison.Ordinal)) original.Add(h);
        }
        var clashes = new[] { (NameHeader, name), (DescriptionHeader, description), (SellHeader + "…", sell), (OriginalHeader + "…", original) }
            .Where(x => x.Item2.Count > 1)
            .Select(x => $"\"{x.Item1}\": " + string.Join(", ", x.Item2.Select(h => $"\"{h}\"")));
        if (clashes.ToList() is { Count: > 0 } list)
            throw new InvalidOperationException(
                $"Sheet \"{sheetName}\" có nhiều cột cùng khớp một cột dữ liệu sửa — {string.Join("; ", list)}. Giữ lại một cột rồi xuất lại.");
        return new ExportEditColumns(name.FirstOrDefault(), description.FirstOrDefault(), sell.FirstOrDefault(), original.FirstOrDefault());
    }

    /// <summary>Bỏ dấu (NFD + bỏ dấu kết hợp, đ→d), chữ thường, bỏ MỌI khoảng trắng — chỉ để so tiêu đề. (Cùng quy tắc "Fold" của
    /// các bộ phân loại chữ trong Core; mỗi nơi giữ bản riêng.)</summary>
    private static string Fold(string text)
    {
        var d = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || char.IsWhiteSpace(c)) continue;
            sb.Append(c is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    // ── Giá kiểu Việt Nam ──────────────────────────────────────────────────────────────────────────────────────────

    private static readonly string[] CurrencySuffixes = ["vnđ", "vnd", "đồng", "dong", "₫", "đ", "d"];
    private static readonly Regex Grouped = new(@"^[1-9]\d{0,2}(?<sep>[.,])\d{3}(\k<sep>\d{3})*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex KDecimal = new(@"^(?<i>\d+)[.,](?<f>\d{1,2})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Số Excel → chữ để <see cref="ParsePrice"/> đọc: làm tròn tới đồng, bỏ phần lẻ (số Excel không mơ hồ như chữ "1.500").</summary>
    public static string NumberText(double number) =>
        Math.Round(number, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>
    /// Đọc ô giá kiểu Việt Nam → VND (&gt; 0), hoặc null khi rỗng / không chắc chắn (KHÔNG đoán). Nhận: <c>200000</c>, <c>200.000</c>,
    /// <c>200,000</c> (dấu nghìn đứng đúng nhóm 3 chữ số, một loại dấu), <c>200.000đ</c> / <c>200.000 đ</c> / <c>vnd</c> / <c>₫</c> / <c>đồng</c>,
    /// <c>200k</c> / <c>1.5k</c> / <c>1,25k</c> (k = nghìn; phần lẻ 1–2 chữ số). Từ chối: lẫn hai loại dấu, nhóm lẻ ("200.00", "1.5"), số
    /// âm, bằng 0, có chữ khác, quá lớn.
    /// </summary>
    public static long? ParsePrice(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        foreach (var suffix in CurrencySuffixes)
            if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                t = t[..^suffix.Length].TrimEnd();
                break;
            }
        if (t.Length == 0) return null;
        long? value;
        if (t[^1] is 'k' or 'K')
        {
            var body = t[..^1].TrimEnd();
            if (body.Length > 0 && body.All(char.IsAsciiDigit))
                value = long.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= long.MaxValue / 1000 ? n * 1000 : null;
            else if (KDecimal.Match(body) is { Success: true } m
                     && long.TryParse(m.Groups["i"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var whole) && whole <= long.MaxValue / 1000 - 1)
            {
                var frac = m.Groups["f"].Value;
                value = whole * 1000 + long.Parse(frac, CultureInfo.InvariantCulture) * (frac.Length == 1 ? 100 : 10);
            }
            else value = null;
        }
        else if (t.All(char.IsAsciiDigit))
            value = long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        else if (Grouped.IsMatch(t))
            value = long.TryParse(t.Replace(".", "").Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        else value = null;
        return value is > 0 ? value : null;
    }

    // ── Dòng sửa ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Dựng dòng sửa từ các ô của MỘT dòng nguồn (<paramref name="values"/> = tiêu đề → chữ ô). Ô tên / mô tả rỗng → null (dùng cào). Giá —
    /// nguyên tắc: giá Excel không chắc chắn thì KHÔNG dùng cho SP đó (dùng giá cào + <see cref="ExportRowEdit.PriceProblem"/>):
    /// <list type="bullet">
    /// <item>ô giá bán RỖNG = user không sửa giá: dùng giá cào, không cảnh báo (exporter chỉ đếm);</item>
    /// <item>giá bán / giá gốc đọc không ra, hoặc &lt; <see cref="MassUploadLimits.MinPrice"/> (0,5; 15%…) → sai;</item>
    /// <item>sheet CÓ cột giá gốc: ô giá gốc rỗng → sai (không san phẳng thành giá bán); giá bán &lt; giá gốc (chênh âm) → sai; còn lại chênh
    /// = giá bán − giá gốc;</item>
    /// <item>sheet KHÔNG có cột giá gốc: mọi phân loại lấy giá bán (đã báo một lần cho cả lượt);</item>
    /// <item>sheet không có cột giá bán: không có giá Excel, không cảnh báo theo dòng (đã báo một lần).</item>
    /// </list>
    /// </summary>
    public static ExportRowEdit BuildRowEdit(IReadOnlyDictionary<string, string> values, ExportEditColumns cols)
    {
        string Cell(string? key) => key is not null && values.TryGetValue(key, out var v) ? v ?? "" : "";
        string? Text(string? key) => Cell(key).Trim() is { Length: > 0 } t ? Cell(key) : null;

        var min = MassUploadLimits.Default.MinPrice;
        ExportRowPrice? price = null;
        string? problem = null;
        // Giá một ô: (giá, null) | (null, câu lỗi). Chỉ gọi khi ô không rỗng.
        (long? Value, string? Error) Read(string label, string text) =>
            ParsePrice(text) is not { } v ? (null, $"{label} \"{text}\" ở file nguồn không đọc được → dùng giá cào")
            : v < min ? (null, $"{label} \"{text}\" ở file nguồn nhỏ hơn {min} → dùng giá cào")
            : (v, null);

        if (cols.Sell is not null)
        {
            var sellText = Cell(cols.Sell).Trim();
            var origText = Cell(cols.Original).Trim();
            // Ô giá bán rỗng = user không sửa giá: dùng giá cào, không phải lỗi (exporter chỉ đếm).
            if (sellText.Length > 0)
            {
                var (sell, sellError) = Read("giá bán", sellText);
                if (sellError is not null) problem = sellError;
                else if (cols.Original is null) price = new ExportRowPrice(sell!.Value, null);
                else if (origText.Length == 0) problem = "ô giá gốc ở file nguồn rỗng (sheet có cột giá gốc) → dùng giá cào";
                else
                {
                    var (original, originalError) = Read("giá gốc", origText);
                    if (originalError is not null) problem = originalError;
                    else if (sell < original) problem = $"giá bán {sell} < giá gốc {original} (chênh âm) → dùng giá cào";
                    else price = new ExportRowPrice(sell!.Value, original);
                }
            }
        }
        return new ExportRowEdit(Text(cols.Name), Text(cols.Description), price, problem);
    }

    /// <summary>
    /// Áp dòng sửa vào listing để map: thay tên / mô tả (nếu có chữ sau khi làm sạch; còn lại → cảnh báo, dùng chữ cào), cộng chênh giá vào
    /// TỪNG model có giá cào &gt; 0 (hoặc đặt mọi model đó = giá bán). Model giá cào ≤ 0 giữ nguyên để mapper bỏ như cũ (không "hồi sinh").
    /// Bất kỳ model nào ra &lt; <see cref="MassUploadLimits.MinPrice"/> → KHÔNG dùng giá Excel cho cả SP (giá cào + cảnh báo); &gt;
    /// <see cref="MassUploadLimits.MaxPrice"/> → kẹp + cảnh báo. <paramref name="use"/> cho biết phần nào dùng Excel.
    /// </summary>
    public static ShopeeListing Apply(ShopeeListing listing, ExportRowEdit edit, MassUploadLimits limits, List<string> warnings,
        out ExportEditUse use)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(warnings);
        var useName = MassUploadText.Clean(edit.Name).Trim().Length > 0;
        var useDescription = MassUploadText.Clean(edit.Description).Trim().Length > 0;
        var result = listing;
        if (useName) result = result with { Title = edit.Name! };
        else if (edit.Name is not null) warnings.Add($"tên ở cột \"{NameHeader}\" không còn chữ sau khi làm sạch → dùng tên cào");
        if (useDescription) result = result with { Description = edit.Description! };
        else if (edit.Description is not null) warnings.Add($"mô tả ở cột \"{DescriptionHeader}\" không còn chữ sau khi làm sạch → dùng mô tả cào");

        var usePrice = false;
        if (edit.PriceProblem is { } problem) warnings.Add(problem);
        else if (edit.Price is { } price && listing.Models.Any(m => m.Price > 0))
        {
            var delta = price.Original is { } original ? price.Sell - original : (long?)null;
            long Wanted(ListingModel m) => delta is { } d ? m.Price + d : price.Sell;
            var priced = listing.Models.Where(m => m.Price > 0).ToList();
            var tooLow = priced.Count(m => Wanted(m) < limits.MinPrice);
            if (tooLow > 0)
                warnings.Add($"giá từ Excel: {tooLow}/{priced.Count} model ra dưới {limits.MinPrice} → không dùng giá Excel cho SP này, dùng giá cào");
            else
            {
                var clamped = 0;
                var models = listing.Models.Select(m =>
                {
                    if (m.Price <= 0) return m;
                    var wanted = Wanted(m);
                    var capped = Math.Min(wanted, limits.MaxPrice);
                    if (capped != wanted) clamped++;
                    return m with { Price = capped };
                }).ToList();
                if (clamped > 0)
                    warnings.Add($"giá từ Excel: {clamped}/{priced.Count} model vượt {limits.MaxPrice} → kẹp về {limits.MaxPrice}");
                result = result with { Models = models };
                usePrice = true;
            }
        }
        use = new ExportEditUse(useName, useDescription, usePrice);
        return result;
    }
}
