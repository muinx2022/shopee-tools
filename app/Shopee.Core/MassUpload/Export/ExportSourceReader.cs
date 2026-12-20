using ClosedXML.Excel;
using Shopee.Core.Harvest;

namespace Shopee.Core.MassUpload.Export;

/// <summary>Một dòng nguồn có link SP tách được itemId. <see cref="ExcelRow"/> = số dòng Excel thật (như user thấy). <see cref="Sku"/> =
/// SKU sản phẩm của dòng (cột "SKU" của file nguồn, dạng <c>B#####</c> hoặc 5 số + 1 chữ; nếu trùng sẽ tự gắn thêm chữ cái) — GĐ10: khoá nối SP giữa file nguồn, file xuất (cột SKU sản phẩm)
/// và SP trên shop Shopee (chống trùng theo (shop, SKU)). <see cref="DuplicateIndex"/> = thứ tự xuất hiện của <see cref="ItemId"/>
/// trong sheet (0 = dòng đầu, 1 = dòng trùng thứ nhất, 2 = dòng trùng thứ hai…) để đổi MD5 ảnh riêng cho từng dòng.</summary>
public sealed record ExportSourceRow(int ExcelRow, string Link, long ItemId, string Sku, ExportRowEdit? Edit = null, int DuplicateIndex = 0);

/// <summary>Một dòng nguồn có link mà không tách được itemId (link shop, link rút gọn chưa mở…), hoặc bị loại vì SKU.</summary>
public sealed record ExportSourceLink(int ExcelRow, string Link);

/// <summary>Dòng nguồn bị loại / cảnh báo vì SKU (GĐ10), kèm câu giải thích.</summary>
public sealed record ExportSourceSkuNote(int ExcelRow, string Link, long ItemId, string Sku, string Text);

/// <summary>Nguồn của một lượt xuất: các SP (đã khử trùng theo itemId, giữ dòng đầu tiên), các link không tách được id, số dòng bị
/// gộp vì trùng SP, số dòng dữ liệu trong dải. GĐ10: <see cref="MissingSku"/> = dòng có link SP mà thiếu SKU (không xuất);
/// <see cref="SkuConflicts"/> = dòng có SKU trùng dòng của SP KHÁC (không xuất cả các dòng đó); <see cref="SkuWarnings"/> = cùng SP mà dòng
/// sau khác SKU dòng đầu (giữ dòng đầu); <see cref="SkuColumn"/> = tên cột SKU đã dùng (null = không có cột). GĐ8d: <see cref="Edit"/> = tình
/// trạng các cột "dữ liệu đã sửa" của sheet (null = nguồn không đọc cột sửa, mọi <see cref="ExportSourceRow.Edit"/> cũng null).</summary>
public sealed record ExportSource(IReadOnlyList<ExportSourceRow> Items, IReadOnlyList<ExportSourceLink> NoItemId, int DuplicateRows,
    int RowsInRange, IReadOnlyList<ExportSourceSkuNote>? MissingSku = null, IReadOnlyList<ExportSourceSkuNote>? SkuConflicts = null,
    IReadOnlyList<ExportSourceSkuNote>? SkuWarnings = null, string? SkuColumn = null, ExportEditSheet? Edit = null);

/// <summary>Kết quả đọc một sheet trong <see cref="ExportSourceReader.ReadManyAsync"/>: thành công thì có <see cref="Source"/>, lỗi thì có <see cref="Error"/>.</summary>
public sealed record ExportSourceReadResult(ExportSource? Source, string? Error);

/// <summary>
/// Đọc nguồn của lượt xuất (plan GĐ8 mục 2) theo ĐÚNG luật của app Harvest: <see cref="HarvestWorkbookReader"/> (cột link tự dò, tiêu đề
/// tự nhận, chia sẻ đọc-ghi với Excel đang mở, chờ khoá của app Update) → <see cref="HarvestRowRange.Restrict"/> (dải "Từ dòng / Đến dòng"
/// là số dòng Excel thật, Đến = 0 là tới hết) → <see cref="HarvestItemKey.FromLink"/> + <see cref="HarvestSource.ItemIdOfKey"/> lấy itemId.
/// GĐ10: đọc thêm cột SKU (<see cref="FindSkuColumn"/>). GĐ8d: đọc thêm các cột "dữ liệu đã sửa" (<see cref="ExportEdits.Find"/>) từ CÙNG bản
/// byte, CÙNG lần đọc sheet, nên dòng sửa luôn là dòng của SP đó. Không đọc Hub ở đây.
/// </summary>
public static class ExportSourceReader
{
    /// <summary>Cột SKU khi sheet KHÔNG có dòng tiêu đề: cột D, như mã cũ.</summary>
    public const int DefaultSkuColumn = 4;

    /// <param name="readEdits">false = bỏ qua các cột "dữ liệu đã sửa" (GĐ8d): không dò cột, không phát hiện cột trùng, <see cref="ExportSource.Edit"/> = null. Dành cho
    /// chỗ chỉ cần link + SKU (màn đồng bộ Shopee) — sheet trùng cột sửa không được làm hỏng đường đó. Luồng xuất để mặc định true.</param>
    /// <param name="allowDuplicateLinks">true (mặc định) = giữ mọi dòng trùng link (cùng itemId); nếu trùng SKU thì tự gắn thêm 1 chữ cái
    /// (A, B, …, Z, AA…), tính tất định trên toàn sheet trước khi cắt dải dòng. false = hành vi cũ (khử trùng theo itemId, giữ dòng đầu).</param>
    public static async Task<ExportSource> ReadAsync(string workbookPath, string sheet, int fromRow, int toRow, CancellationToken ct,
        bool readEdits = true, bool allowDuplicateLinks = true)
    {
        if (string.IsNullOrWhiteSpace(workbookPath)) throw new InvalidOperationException("Chưa chọn file Excel nguồn.");
        if (!File.Exists(workbookPath)) throw new InvalidOperationException($"Không thấy file Excel nguồn: {workbookPath}");
        if (string.IsNullOrWhiteSpace(sheet)) throw new InvalidOperationException("Chưa chọn sheet.");
        if (!HarvestRowRange.IsValid(HarvestRowRange.ClampFrom(fromRow, 1), HarvestRowRange.ClampTo(toRow)))
            throw new InvalidOperationException($"Dải dòng sai: đến dòng {toRow} < từ dòng {fromRow}.");
        // Cùng một bản byte cho cả dải link lẫn tiêu đề cột (đọc chia sẻ + chờ khoá Update như ReadSheetAsync của Harvest).
        var bytes = await HarvestWorkbookReader.ReadAllSharedAsync(workbookPath, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var wb = new XLWorkbook(new MemoryStream(bytes, writable: false));
            return ReadWorksheet(wb, sheet.Trim(), fromRow, toRow, readEdits, allowDuplicateLinks);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Đọc NHIỀU sheet từ CÙNG một file Excel (mở workbook MỘT lần duy nhất để tránh đọc lại file lớn cho từng shop).
    /// Lỗi mở file / sai dải dòng → ném như <see cref="ReadAsync"/>; lỗi riêng từng sheet (không thấy sheet, thiếu cột SKU…) trả <see cref="ExportSourceReadResult.Error"/> cho đúng sheet đó.</summary>
    public static async Task<IReadOnlyDictionary<string, ExportSourceReadResult>> ReadManyAsync(
        string workbookPath, IEnumerable<string> sheets, int fromRow, int toRow, CancellationToken ct, bool readEdits = true,
        bool allowDuplicateLinks = true)
    {
        if (string.IsNullOrWhiteSpace(workbookPath)) throw new InvalidOperationException("Chưa chọn file Excel nguồn.");
        if (!File.Exists(workbookPath)) throw new InvalidOperationException($"Không thấy file Excel nguồn: {workbookPath}");
        if (!HarvestRowRange.IsValid(HarvestRowRange.ClampFrom(fromRow, 1), HarvestRowRange.ClampTo(toRow)))
            throw new InvalidOperationException($"Dải dòng sai: đến dòng {toRow} < từ dòng {fromRow}.");
        var names = sheets.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var results = new Dictionary<string, ExportSourceReadResult>(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return results;
        var bytes = await HarvestWorkbookReader.ReadAllSharedAsync(workbookPath, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var wb = new XLWorkbook(new MemoryStream(bytes, writable: false));
            foreach (var name in names)
            {
                ct.ThrowIfCancellationRequested();
                try { results[name] = new ExportSourceReadResult(ReadWorksheet(wb, name, fromRow, toRow, readEdits, allowDuplicateLinks), null); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    results[name] = new ExportSourceReadResult(null, ex.Message);
                }
            }
            return (IReadOnlyDictionary<string, ExportSourceReadResult>)results;
        }, ct).ConfigureAwait(false);
    }

    private static ExportSource ReadWorksheet(XLWorkbook wb, string name, int fromRow, int toRow, bool readEdits, bool allowDuplicateLinks)
    {
        var r = HarvestWorkbookReader.ReadSheet(wb, name);
        var ws = wb.TryGetWorksheet(name, out var w) ? w : throw new InvalidOperationException($"Không tìm thấy sheet \"{name}\".");
        var layout = HarvestWorkbookReader.Layout(ws);
        var hasHeader = layout.FirstDataRow > 1;
        var key = FindSkuColumn(layout.Headers, hasHeader);
        // Có dòng tiêu đề mà không có cột "SKU": KHÔNG đoán cột D (có thể là cột giá…) — dừng, báo các cột đang có.
        if (key is null && hasHeader)
            throw new InvalidOperationException(
                $"Sheet \"{name}\" có dòng tiêu đề nhưng không có cột \"SKU\" — các cột: " +
                string.Join(", ", layout.Headers.Skip(1).Select(h => $"\"{h}\"")) + ". Thêm cột tiêu đề \"SKU\" rồi xuất lại.");
        ExportEditColumns? edit = null;
        if (readEdits)
        {
            // Tiêu đề THÔ của dòng 1 (Layout đổi tiêu đề trùng thành chữ cột → sẽ che mất hai cột cùng khớp một loại).
            var raw = new string?[layout.Headers.Length];
            if (hasHeader)
                for (var c = 1; c < raw.Length; c++) raw[c] = ws.Cell(1, c).GetString().Trim();
            edit = ExportEdits.Find(raw, hasHeader, name);
            UseExcelNumbers(ws, layout.Headers, r, edit);
        }
        var restricted = HarvestRowRange.Restrict(r, fromRow, toRow);
        if (!allowDuplicateLinks || (restricted.DenseStart == r.DenseStart && restricted.DenseEnd == r.DenseEnd))
            return FromRange(restricted, key, edit, hasHeader, allowDuplicateLinks);

        // Khi giữ dòng trùng link + cắt dải dòng (vd xuất dòng 1..250 rồi 251..494): tính hậu tố SKU và DuplicateIndex trên
        // TOÀN BỘ sheet trước rồi mới lọc theo dải dòng, để SKU và MD5 ảnh của dòng 300 luôn nhất quán bất kể xuất gộp hay chia dải.
        var full = FromRange(r, key, edit, hasHeader, allowDuplicateLinks: true);
        var allowedRows = new HashSet<int>((restricted.Links?.Items ?? []).Select(l => ExcelRowOf(restricted, l)));
        return new ExportSource(
            full.Items.Where(x => allowedRows.Contains(x.ExcelRow)).ToList(),
            full.NoItemId.Where(x => allowedRows.Contains(x.ExcelRow)).ToList(),
            0,
            Math.Max(0, restricted.DenseEnd - restricted.DenseStart + 1),
            full.MissingSku?.Where(x => allowedRows.Contains(x.ExcelRow)).ToList(),
            full.SkuConflicts?.Where(x => allowedRows.Contains(x.ExcelRow)).ToList(),
            full.SkuWarnings?.Where(x => allowedRows.Contains(x.ExcelRow)).ToList(),
            full.SkuColumn,
            full.Edit);
    }

    /// <summary>Ô giá là SỐ Excel (kể cả công thức ra số): thay chữ trong <c>Values</c> bằng số nguyên chuẩn, để chữ "1.500" (một nghìn năm
    /// trăm theo kiểu Việt) không lẫn với số 1,5 mà <c>GetString</c> trả cùng dạng. Chỉ đụng hai cột giá, trên bản đọc vừa dựng.</summary>
    private static void UseExcelNumbers(IXLWorksheet ws, string[] headers, HarvestWorkbookRange range, ExportEditColumns edit)
    {
        foreach (var key in new[] { edit.Sell, edit.Original })
        {
            if (key is null) continue;
            var column = Array.IndexOf(headers, key);
            if (column < 1) continue;
            foreach (var link in range.Links?.Items ?? [])
                if (ws.Cell(ExcelRowOf(range, link), column).Value is { IsNumber: true } v)
                    link.Values[key] = ExportEdits.NumberText(v.GetNumber());
        }
    }

    /// <summary>Số dòng Excel thật của một dòng nén trong dải.</summary>
    private static int ExcelRowOf(HarvestWorkbookRange range, Shopee.Core.Scrape.ScrapeLinkItem link) =>
        range.ExcelRows is { } rows && link.RowNumber - 1 < rows.Count ? rows[link.RowNumber - 1] : link.RowNumber + range.FirstDataRow - 1;

    /// <summary>Khoá (trong <c>ScrapeLinkItem.Values</c>) của cột SKU. Sheet CÓ dòng tiêu đề (<paramref name="hasHeaderRow"/>): cột có tiêu đề
    /// "SKU" (không phân biệt hoa thường, bỏ mọi khoảng trắng); không có → null (người gọi dừng lượt, không đoán). Sheet KHÔNG có dòng tiêu
    /// đề: cột <see cref="DefaultSkuColumn"/> (D); sheet ít cột hơn thế → null. <paramref name="headers"/> đánh số từ 1 như
    /// <c>HarvestWorkbookReader.Layout</c> (ô 0 bỏ trống; không tiêu đề thì là chữ cột).</summary>
    public static string? FindSkuColumn(IReadOnlyList<string?> headers, bool hasHeaderRow)
    {
        if (!hasHeaderRow) return headers.Count > DefaultSkuColumn ? headers[DefaultSkuColumn] : null;
        for (var c = 1; c < headers.Count; c++)
            if (headers[c] is { } h && string.Concat(h.Where(ch => !char.IsWhiteSpace(ch))).Equals("SKU", StringComparison.OrdinalIgnoreCase))
                return h;
        return null;
    }

    /// <summary>Dải đã thu gọn → nguồn (hàm thuần). <paramref name="skuKey"/> = khoá cột SKU (<see cref="FindSkuColumn"/>); null = mọi dòng
    /// thiếu SKU. Khi <paramref name="allowDuplicateLinks"/> = true (mặc định): giữ MỌI dòng trùng link (cùng itemId), gắn
    /// <see cref="ExportSourceRow.DuplicateIndex"/> tăng dần (0, 1, 2…); nếu SKU bị trùng với dòng trước thì tự gắn thêm 1 chữ cái in hoa
    /// (<c>A</c>..<c>Z</c>, <c>AA</c>…), bỏ qua mọi SKU đã có sẵn trong dải, và ghi chú vào <see cref="ExportSource.SkuWarnings"/>.
    /// Khi <paramref name="allowDuplicateLinks"/> = false: giữ hành vi cũ (khử trùng theo itemId, giữ dòng đầu; cùng SKU khác SP → không xuất).</summary>
    public static ExportSource FromRange(HarvestWorkbookRange range, string? skuKey, ExportEditColumns? edit = null,
        bool hasHeaderRow = true, bool allowDuplicateLinks = true)
    {
        var kept = new List<ExportSourceRow>();
        var noId = new List<ExportSourceLink>();
        var missingSku = new List<ExportSourceSkuNote>();
        var warnings = new List<ExportSourceSkuNote>();
        var rowsInRange = Math.Max(0, range.DenseEnd - range.DenseStart + 1);
        var editSheet = edit is null
            ? null
            : new ExportEditSheet(hasHeaderRow, edit.Name is not null, edit.Description is not null, edit.Sell is not null,
                edit.Original is not null);

        if (allowDuplicateLinks)
        {
            var rawItems = range.Links?.Items ?? [];
            // Đặt chỗ toàn bộ SKU thô đang có trong dải để hậu tố tự sinh không bao giờ đè lên SKU nguyên bản của dòng đứng sau.
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (skuKey is not null)
                foreach (var l in rawItems)
                    if (l.Values.TryGetValue(skuKey, out var rv) && !string.IsNullOrWhiteSpace(rv))
                        reserved.Add(rv.Trim());
            var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var itemCounts = new Dictionary<long, int>();

            foreach (var link in rawItems)
            {
                var excelRow = ExcelRowOf(range, link);
                if (HarvestSource.ItemIdOfKey(HarvestItemKey.FromLink(link.Link)) is not long id)
                {
                    noId.Add(new ExportSourceLink(excelRow, link.Link));
                    continue;
                }
                var rawSku = skuKey is not null && link.Values.TryGetValue(skuKey, out var v) ? v.Trim() : "";
                if (rawSku.Length == 0)
                {
                    missingSku.Add(new ExportSourceSkuNote(excelRow, link.Link, id, "", $"thiếu SKU — dòng {excelRow}"));
                    continue;
                }
                itemCounts.TryGetValue(id, out var dupIndex);
                itemCounts[id] = dupIndex + 1;

                string sku;
                if (assigned.Add(rawSku)) sku = rawSku;
                else
                {
                    sku = NextUniqueSku(rawSku, reserved, assigned);
                    warnings.Add(new ExportSourceSkuNote(excelRow, link.Link, id, sku,
                        $"trùng SKU {rawSku} → tự gắn thành {sku}"));
                }
                kept.Add(new ExportSourceRow(excelRow, link.Link, id, sku,
                    edit is null ? null : ExportEdits.BuildRowEdit(link.Values, edit), dupIndex));
            }
            return new ExportSource(kept, noId, 0, rowsInRange, missingSku, [], warnings, skuKey, editSheet);
        }

        var firstSku = new Dictionary<long, string>();
        var duplicates = 0;
        foreach (var link in range.Links?.Items ?? [])
        {
            var excelRow = ExcelRowOf(range, link);
            if (HarvestSource.ItemIdOfKey(HarvestItemKey.FromLink(link.Link)) is not long id)
            {
                noId.Add(new ExportSourceLink(excelRow, link.Link));
                continue;
            }
            var sku = skuKey is not null && link.Values.TryGetValue(skuKey, out var v) ? v.Trim() : "";
            if (firstSku.TryGetValue(id, out var first))
            {
                duplicates++;
                if (sku.Length > 0 && !string.Equals(sku, first, StringComparison.OrdinalIgnoreCase))
                    warnings.Add(new ExportSourceSkuNote(excelRow, link.Link, id, sku,
                        $"cùng SP {id} với dòng trước nhưng SKU {sku} ≠ {(first.Length == 0 ? "(trống)" : first)} — dùng dòng đầu"));
                continue;
            }
            firstSku[id] = sku;
            if (sku.Length == 0)
            {
                missingSku.Add(new ExportSourceSkuNote(excelRow, link.Link, id, "", $"thiếu SKU — dòng {excelRow}"));
                continue;
            }
            kept.Add(new ExportSourceRow(excelRow, link.Link, id, sku, edit is null ? null : ExportEdits.BuildRowEdit(link.Values, edit)));
        }
        // Cùng SKU mà khác SP: không biết dòng nào đúng → không xuất dòng nào của SKU đó. So SKU KHÔNG phân biệt hoa thường (trim sẵn)
        // ở mọi chỗ — "b24527" và "B24527" là một.
        var conflicts = new List<ExportSourceSkuNote>();
        var bad = kept.GroupBy(r => r.Sku, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.ToList(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var (sku, group) in bad)
            foreach (var r in group)
                conflicts.Add(new ExportSourceSkuNote(r.ExcelRow, r.Link, r.ItemId, sku,
                    $"SKU {sku} trùng ở dòng {string.Join(", ", group.Select(x => x.ExcelRow))} (SP khác nhau) — không xuất"));
        var items = kept.Where(r => !bad.ContainsKey(r.Sku)).ToList();
        return new ExportSource(items, noId, duplicates, rowsInRange, missingSku,
            conflicts.OrderBy(c => c.ExcelRow).ToList(), warnings, skuKey, editSheet);
    }

    /// <summary>Sinh SKU mới bằng cách gắn hậu tố chữ cái in hoa (<c>A</c>..<c>Z</c>, <c>AA</c>, <c>AB</c>…) sau <paramref name="baseSku"/>
    /// sao cho không đụng tập <paramref name="reserved"/> (SKU nguyên bản của sheet) lẫn <paramref name="assigned"/> (đã cấp), đồng thời
    /// ghi luôn vào <paramref name="assigned"/>.</summary>
    internal static string NextUniqueSku(string baseSku, IReadOnlySet<string> reserved, HashSet<string> assigned)
    {
        for (var n = 0; ; n++)
        {
            var candidate = baseSku + LetterSuffix(n);
            if (!reserved.Contains(candidate) && assigned.Add(candidate))
                return candidate;
        }
    }

    /// <summary>0 → "A", 1 → "B", …, 25 → "Z", 26 → "AA", 27 → "AB"…</summary>
    internal static string LetterSuffix(int index)
    {
        var chars = new List<char>(4);
        var n = index;
        while (n >= 0)
        {
            chars.Add((char)('A' + (n % 26)));
            n = n / 26 - 1;
        }
        chars.Reverse();
        return new string(chars.ToArray());
    }
}
