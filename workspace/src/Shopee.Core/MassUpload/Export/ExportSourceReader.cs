using ClosedXML.Excel;
using Shopee.Core.Harvest;

namespace Shopee.Core.MassUpload.Export;

/// <summary>Một dòng nguồn có link SP tách được itemId. <see cref="ExcelRow"/> = số dòng Excel thật (như user thấy). <see cref="Sku"/> =
/// SKU sản phẩm của dòng (cột "SKU" của file nguồn, dạng <c>B#####</c>) — GĐ10: khoá nối SP giữa file nguồn, file xuất (cột SKU sản phẩm)
/// và SP trên shop Shopee (chống trùng theo (shop, SKU)). Cùng một SP thì SKU giống nhau ở mọi shop.</summary>
public sealed record ExportSourceRow(int ExcelRow, string Link, long ItemId, string Sku, ExportRowEdit? Edit = null);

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

/// <summary>
/// Đọc nguồn của lượt xuất (plan GĐ8 mục 2) theo ĐÚNG luật của app Harvest: <see cref="HarvestWorkbookReader"/> (cột link tự dò, tiêu đề
/// tự nhận, chia sẻ đọc-ghi với Excel đang mở, chờ khoá của app Update) → <see cref="HarvestRowRange.Restrict"/> (dải "Từ dòng / Đến dòng"
/// là số dòng Excel thật, Đến = 0 là tới hết) → <see cref="HarvestItemKey.FromLink"/> + <see cref="HarvestSource.ItemIdOfKey"/> lấy itemId.
/// GĐ10: đọc thêm cột SKU (<see cref="FindSkuColumn"/>). GĐ8d: đọc thêm các cột "dữ liệu đã sửa" (<see cref="ExportEdits.Find"/>) từ CÙNG bản
/// byte, CÙNG lần đọc sheet, nên dòng sửa luôn là dòng của SP đó. Không đọc Hub ở đây.
/// </summary>
public static class ExportSourceReader
{
    /// <summary>Cột SKU khi sheet KHÔNG có dòng tiêu đề: cột D, như <c>BigSellerColumnMap.SkuColumn</c>.</summary>
    public const int DefaultSkuColumn = 4;

    /// <param name="readEdits">false = bỏ qua các cột "dữ liệu đã sửa" (GĐ8d): không dò cột, không phát hiện cột trùng, <see cref="ExportSource.Edit"/> = null. Dành cho
    /// chỗ chỉ cần link + SKU (màn đồng bộ Shopee) — sheet trùng cột sửa không được làm hỏng đường đó. Luồng xuất để mặc định true.</param>
    public static async Task<ExportSource> ReadAsync(string workbookPath, string sheet, int fromRow, int toRow, CancellationToken ct,
        bool readEdits = true)
    {
        if (string.IsNullOrWhiteSpace(workbookPath)) throw new InvalidOperationException("Chưa chọn file Excel nguồn.");
        if (!File.Exists(workbookPath)) throw new InvalidOperationException($"Không thấy file Excel nguồn: {workbookPath}");
        if (string.IsNullOrWhiteSpace(sheet)) throw new InvalidOperationException("Chưa chọn sheet.");
        if (!HarvestRowRange.IsValid(HarvestRowRange.ClampFrom(fromRow, 1), HarvestRowRange.ClampTo(toRow)))
            throw new InvalidOperationException($"Dải dòng sai: đến dòng {toRow} < từ dòng {fromRow}.");
        // Cùng một bản byte cho cả dải link lẫn tiêu đề cột (đọc chia sẻ + chờ khoá Update như ReadSheetAsync của Harvest).
        var bytes = await HarvestWorkbookReader.ReadAllSharedAsync(workbookPath, ct).ConfigureAwait(false);
        var (range, skuKey, editCols, hasHeader) = await Task.Run(() =>
        {
            using var wb = new XLWorkbook(new MemoryStream(bytes, writable: false));
            var name = sheet.Trim();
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
            if (!readEdits) return (r, key, (ExportEditColumns?)null, hasHeader);
            // Tiêu đề THÔ của dòng 1 (Layout đổi tiêu đề trùng thành chữ cột → sẽ che mất hai cột cùng khớp một loại).
            var raw = new string?[layout.Headers.Length];
            if (hasHeader)
                for (var c = 1; c < raw.Length; c++) raw[c] = ws.Cell(1, c).GetString().Trim();
            var edit = ExportEdits.Find(raw, hasHeader, name);
            UseExcelNumbers(ws, layout.Headers, r, edit);
            return (r, key, (ExportEditColumns?)edit, hasHeader);
        }, ct).ConfigureAwait(false);
        return FromRange(HarvestRowRange.Restrict(range, fromRow, toRow), skuKey, editCols, hasHeader);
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
    /// thiếu SKU. Luật SKU (GĐ10): thiếu SKU → không xuất; cùng itemId khác SKU → giữ dòng đầu + cảnh báo; cùng SKU mà khác itemId → không
    /// xuất MỌI dòng của SKU đó (không đoán dòng nào đúng). GĐ8d: <paramref name="edit"/> khác null → mỗi SP giữ lại mang
    /// <see cref="ExportSourceRow.Edit"/> của DÒNG ĐẦU của SP; <paramref name="hasHeaderRow"/> chỉ để báo thiếu cột.</summary>
    public static ExportSource FromRange(HarvestWorkbookRange range, string? skuKey, ExportEditColumns? edit = null, bool hasHeaderRow = true)
    {
        var kept = new List<ExportSourceRow>();
        var noId = new List<ExportSourceLink>();
        var missingSku = new List<ExportSourceSkuNote>();
        var warnings = new List<ExportSourceSkuNote>();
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
        return new ExportSource(items, noId, duplicates, Math.Max(0, range.DenseEnd - range.DenseStart + 1), missingSku,
            conflicts.OrderBy(c => c.ExcelRow).ToList(), warnings, skuKey,
            edit is null ? null : new ExportEditSheet(hasHeaderRow, edit.Name is not null, edit.Description is not null, edit.Sell is not null,
                edit.Original is not null));
    }
}
