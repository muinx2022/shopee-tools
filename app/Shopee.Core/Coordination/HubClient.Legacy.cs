using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;

namespace Shopee.Core.Coordination;

// CHỈ CÓ Ở Shopee.Core của workspace — KHÔNG nằm trong bản suite. Các lệnh gọi Hub app cũ (khoá việc / sổ hoàn thành / vai trò /
// giao việc / search-products / kho SP /products/* / harvested-products/rows) mà Hub ĐÃ GỠ (47b472f) — mã chết chờ dọn ở GĐ2b.
public sealed partial class HubClient
{

    // ── Khoá việc ──
    public async Task<LeaseAcquireResponse> AcquireAsync(LeaseAcquireRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.LeasesAcquire, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<LeaseAcquireResponse>(ct) ?? new LeaseAcquireResponse(false, null);
    }
    public Task HeartbeatLeaseAsync(string key, string machineId, CancellationToken ct = default)
        => PostAsync(HubRoutes.LeasesHeartbeat, new LeaseHeartbeatRequest(key, machineId), ct);
    public Task ReleaseLeaseAsync(string key, string machineId, CancellationToken ct = default)
        => PostAsync(HubRoutes.LeasesRelease, new LeaseReleaseRequest(key, machineId), ct);

    // ── Affinity tk↔máy (Scrape): ghi "nhà" + đọc home + cờ binding ──
    public Task SetAccountHomeAsync(SetAccountHomeRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsHome, req, ct);
    public async Task<List<AccountHomeItem>> GetAccountHomesAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<List<AccountHomeItem>>(HubRoutes.AccountsHome, ct) ?? [];

    // ── Sổ hoàn thành ──
    public Task PublishLedgerAsync(WorkLedgerRecord rec, CancellationToken ct = default) => PostAsync(HubRoutes.Ledger, rec, ct);
    public Task SetLedgerStatusAsync(SetLedgerStatusRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.LedgerSet, req, ct);
    /// <summary>Mở lại dòng đã bỏ qua trên sổ Hub. PostAsync NÉM khi lỗi HTTP/mạng — CÓ CHỦ ĐÍCH: caller
    /// (<c>HttpCoordinationHub.ReopenSkippedAsync</c>) phải phân biệt được "hub đã nhận" với "chưa gọi tới nơi".</summary>
    public Task ReopenSkippedLedgerAsync(ReopenSkippedRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.LedgerReopenSkipped, req, ct);
    public async Task<List<WorkLedgerRecord>> AllLedgerAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<List<WorkLedgerRecord>>(HubRoutes.Ledger, ct) ?? [];

    // ── Vai trò máy + giao việc ──
    public Task SetRoleAsync(SetRoleRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.Roles, req, ct);
    public async Task<Assignment> CreateAssignmentAsync(CreateAssignmentRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.Assignments, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<Assignment>(ct) ?? new Assignment();
    }
    public async Task<List<Assignment>> ClaimAssignmentsAsync(ClaimAssignmentsRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.AssignmentsClaim, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<List<Assignment>>(ct) ?? [];
    }
    public Task ReportAssignmentAsync(AssignmentStatusRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AssignmentsStatus, req, ct);
    public Task CancelAssignmentAsync(CancelAssignmentRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AssignmentsCancel, req, ct);
    public async Task<string?> ResumeAssignmentAsync(ResumeAssignmentRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.AssignmentsResume, req, ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ResumeAssignmentResponse>(ct))?.Error;
    }
    public async Task<int> ResumeMineAsync(ResumeMineRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.AssignmentsResumeMine, req, ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ResumeMineResponse>(ct))?.Requeued ?? 0;
    }

    // ── Kho gộp kết quả Search ── (dùng _bulkHttp timeout dài cho push/fetch khối lớn)
    public async Task PushSearchProductsAsync(SearchProductsPushRequest req, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.SearchProducts, req, ct);
        r.EnsureSuccessStatusCode();
    }

    // ── Kho sản phẩm (Postgres — thay dần workbook Excel) ── (dùng _bulkHttp: payload dòng có thể vài MB qua tunnel)
    // Lỗi theo convention GET/POST hiện có: non-2xx → HttpRequestException (kèm StatusCode → 503 pg-not-ready
    // phân biệt được với mất kết nối StatusCode=null); timeout → TaskCanceledException. Lớp trên tự nuốt/chặn việc.
    // Sheet có thể chứa dấu cách/ký tự Việt → Uri.EscapeDataString từng tham số.
    public async Task<List<ProductSheetInfo>?> GetProductSheetsAsync(string acct, CancellationToken ct = default)
        => await _bulkHttp.GetFromJsonAsync<List<ProductSheetInfo>>(
            $"{HubRoutes.ProductsSheets}?acct={Uri.EscapeDataString(acct)}", ct);

    public async Task<List<ProductLinkRow>?> GetProductLinksAsync(string acct, string sheet, int fromDense, int toDense, CancellationToken ct = default)
        => await _bulkHttp.GetFromJsonAsync<List<ProductLinkRow>>(
            $"{HubRoutes.ProductsLinks}?acct={Uri.EscapeDataString(acct)}&sheet={Uri.EscapeDataString(sheet)}&fromDense={fromDense}&toDense={toDense}", ct);

    public async Task<List<ProductRecordRow>?> GetProductRecordMapAsync(string acct, string sheet, int fromRow, int toRow, CancellationToken ct = default)
        => await _bulkHttp.GetFromJsonAsync<List<ProductRecordRow>>(
            $"{HubRoutes.ProductsRecordMap}?acct={Uri.EscapeDataString(acct)}&sheet={Uri.EscapeDataString(sheet)}&fromRow={fromRow}&toRow={toRow}", ct);

    public async Task<List<ProductImportIdRow>?> GetProductImportIdsAsync(string acct, string sheet, int fromRow, int toRow, CancellationToken ct = default)
        => await _bulkHttp.GetFromJsonAsync<List<ProductImportIdRow>>(
            $"{HubRoutes.ProductsImportIds}?acct={Uri.EscapeDataString(acct)}&sheet={Uri.EscapeDataString(sheet)}&fromRow={fromRow}&toRow={toRow}", ct);

    public async Task<List<ProductRewritePendingRow>?> GetProductRewritePendingAsync(string acct, string sheet, int fromRow, int toRow, CancellationToken ct = default)
        => await _bulkHttp.GetFromJsonAsync<List<ProductRewritePendingRow>>(
            $"{HubRoutes.ProductsRewritePending}?acct={Uri.EscapeDataString(acct)}&sheet={Uri.EscapeDataString(sheet)}&fromRow={fromRow}&toRow={toRow}", ct);

    public async Task<ProductRewrittenResponse?> PostProductRewrittenAsync(ProductRewrittenRequest req, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsRewritten, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<ProductRewrittenResponse>(ct);
    }

    // ── RESUME per-SP: báo Hub đã Import / đã Update N itemId (tối ưu lọc lượt sau). Lỗi mạng → ném theo convention;
    //    chỗ GỌI ở runner tự try/catch nuốt (store local là nguồn chính, mark-* thất bại KHÔNG làm hỏng lượt chạy). ──
    public async Task<int> MarkProductImportedAsync(string acct, string sheet, string[] itemIds, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsMarkImported, new ProductMarkStoreRequest(acct, sheet, itemIds), ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ProductMarkStoreResponse>(ct))?.Updated ?? 0;
    }

    public async Task<int> MarkProductUpdatedAsync(string acct, string sheet, string[] itemIds, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsMarkUpdated, new ProductMarkStoreRequest(acct, sheet, itemIds), ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ProductMarkStoreResponse>(ct))?.Updated ?? 0;
    }

    public async Task<int> ResetProductStoreProgressAsync(string acct, string sheet, string op, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsResetStoreProgress, new ProductResetStoreRequest(acct, sheet, op), ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ProductResetStoreResponse>(ct))?.Reset ?? 0;
    }

    // ── Trang "📦 Dữ liệu" (mọi shop) — client desktop thao tác qua HTTP ──
    public async Task<AllDataPage?> QueryProductAllDataAsync(AllDataQueryRequest req, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsAllData, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<AllDataPage>(ct);
    }

    public async Task<int> MarkProductsSoldAsync(List<ProductRowKey> keys, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsMarkSold, new ProductKeysRequest(keys), ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ProductCountResponse>(ct))?.Count ?? 0;
    }

    public async Task<int> ResetProductsSoldAsync(List<ProductRowKey> keys, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsResetSold, new ProductKeysRequest(keys), ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ProductCountResponse>(ct))?.Count ?? 0;
    }

    public async Task<int> RegenProductSkusAsync(List<ProductRowKey> keys, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsRegenSkus, new ProductKeysRequest(keys), ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ProductCountResponse>(ct))?.Count ?? 0;
    }

    public async Task<int> DeleteProductRowsAsync(List<ProductRowKey> keys, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsDeleteRows, new ProductKeysRequest(keys), ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ProductCountResponse>(ct))?.Count ?? 0;
    }

    public async Task<bool> UpdateProductRowAsync(ProductUpdateRowRequest req, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsUpdateRow, req, ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ProductUpdateRowResponse>(ct))?.Ok ?? false;
    }

    public async Task<ProductInsertRowResponse?> InsertProductRowAsync(ProductInsertRowRequest req, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsInsertRow, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<ProductInsertRowResponse>(ct);
    }

    public async Task<bool> ProductSkuExistsAsync(string acct, string sheet, string sku, int excludeRowNo, CancellationToken ct = default)
    {
        var url = $"{HubRoutes.ProductsSkuExists}?acct={Uri.EscapeDataString(acct)}&sheet={Uri.EscapeDataString(sheet)}"
                + $"&sku={Uri.EscapeDataString(sku)}&excludeRowNo={excludeRowNo}";
        return (await _bulkHttp.GetFromJsonAsync<ProductSkuExistsResponse>(url, ct))?.Exists ?? false;
    }

    // ── Client báo acc Shopee lỗi/captcha ──
    public Task ReportErroredAccountAsync(AccountErrorRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsErrored, req, ct);
    public async Task<List<AccountError>> ErroredAccountsAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<List<AccountError>>(HubRoutes.AccountsErrored, ct) ?? [];
    public Task ClearErroredAccountAsync(ClearAccountErrorRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsErroredClear, req, ct);

    // ── Kho dữ liệu SP Harvest: ĐỌC theo dòng nguồn — CHỈ TRA CỨU ──
    /// <summary>Đọc HẾT các liên kết trong dải [<paramref name="fromRow"/>..<paramref name="toRow"/>] của (account,
    /// sheet) đã có SP, lặp qua các trang của <see cref="HubRoutes.HarvestedProductsRows"/> (mỗi trang ≤
    /// <see cref="HarvestedProductLimits.MaxRowsPage"/> dòng, ~4 MB). from/to/RowNo là CHỈ SỐ DÒNG NÉN theo Harvest, có
    /// thể CŨ sau chèn/xoá dòng — KHÔNG dùng để đăng SP (dùng <see cref="GetHarvestedByItemsAsync"/>). Khử trùng theo
    /// (RowNo, ItemId) phòng trang chồng nhau. <paramref name="toRow"/> null = tới hết sheet. Dùng _bulkHttp. Lỗi:
    /// non-2xx → HttpRequestException; Hub trả con trỏ không tiến → InvalidOperationException (không lặp vô hạn).</summary>
    public async Task<List<HarvestedSourceRow>> GetHarvestedRowsAsync(string account, string sheet, int fromRow, int? toRow,
        CancellationToken ct = default)
    {
        var all = new List<HarvestedSourceRow>();
        var seen = new HashSet<(int, long)>();
        HarvestedRowsCursor? after = null;
        while (true)
        {
            var url = $"{HubRoutes.HarvestedProductsRows}?account={Uri.EscapeDataString(account)}&sheet={Uri.EscapeDataString(sheet)}"
                      + $"&from={fromRow.ToString(CultureInfo.InvariantCulture)}";
            if (toRow is int to) url += $"&to={to.ToString(CultureInfo.InvariantCulture)}";
            if (after is not null)
                url += $"&afterRow={after.AfterRow.ToString(CultureInfo.InvariantCulture)}"
                       + $"&afterItemId={after.AfterItemId.ToString(CultureInfo.InvariantCulture)}";
            var page = await _bulkHttp.GetFromJsonAsync<HarvestedRowsPage>(url, ct)
                       ?? throw new InvalidOperationException("Hub trả trang rỗng (null).");
            foreach (var row in page.Rows ?? [])
                if (seen.Add((row.RowNo, row.ItemId))) all.Add(row);
            if (page.Next is null) return all;
            if (after is not null && (page.Next.AfterRow, page.Next.AfterItemId).CompareTo((after.AfterRow, after.AfterItemId)) <= 0)
                throw new InvalidOperationException("Hub trả con trỏ trang không tiến.");
            after = page.Next;
        }
    }
}
