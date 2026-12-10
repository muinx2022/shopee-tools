namespace Shopee.Core.Scrape;

/// <summary>Một khoảng dòng [From..To] (đã bao gồm 2 đầu). Giữ lại vì <c>WorkLedgerRecord</c> (file hợp đồng Hub
/// link) tham chiếu.</summary>
public sealed class RowRange
{
    public int From { get; set; }
    public int To { get; set; }
}
