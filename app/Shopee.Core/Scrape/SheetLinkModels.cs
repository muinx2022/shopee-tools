namespace Shopee.Core.Scrape;

/// <summary>Một dòng link đã lấy được từ nguồn dữ liệu (workbook Excel hoặc kho Hub).</summary>
public sealed record SheetLinkItem(
    int RowNumber,
    Dictionary<string, object?> RowData,
    string Link);

/// <summary>Kết quả lấy link của một khoảng dòng (+ thống kê dòng bị bỏ qua ở phía Excel).</summary>
public sealed record SheetLinkFetchResult(
    List<SheetLinkItem> Items,
    int SkippedMissingProductName,
    int SkippedMissingLink);
