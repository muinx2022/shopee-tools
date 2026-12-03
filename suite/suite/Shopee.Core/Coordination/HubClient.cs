using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Shopee.Core.BigSeller;

namespace Shopee.Core.Coordination;

/// <summary>
/// Client HTTP gọi tới Hub (qua Cloudflare Tunnel). Gửi sẵn header X-Api-Token + X-Machine-Id.
/// Timeout ngắn để phát hiện offline nhanh; lỗi mạng → ném exception cho lớp trên xử lý (chặn việc).
/// </summary>
public sealed class HubClient : IDisposable
{
    private readonly HttpClient _http;
    /// <summary>Client riêng cho endpoint TẢI/ĐẨY dữ liệu KHỐI LỚN (kho gộp Search) — timeout dài, vì 8s của
    /// _http là để phát hiện offline nhanh cho control-plane, không đủ cho vài MB JSON qua tunnel.</summary>
    private readonly HttpClient _bulkHttp;
    private readonly string _machineId;
    public string BaseUrl { get; }

    public HubClient(HubClientConfig cfg, string machineId)
    {
        BaseUrl = (cfg.BaseUrl ?? "").TrimEnd('/');
        _machineId = machineId ?? "";
        _http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(8) };
        _bulkHttp = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromMinutes(5) };
        if (!string.IsNullOrWhiteSpace(cfg.ApiToken))
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Token", cfg.ApiToken);
            _bulkHttp.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Token", cfg.ApiToken);
        }
        if (!string.IsNullOrWhiteSpace(machineId))
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Machine-Id", machineId);
            _bulkHttp.DefaultRequestHeaders.TryAddWithoutValidation("X-Machine-Id", machineId);
        }
    }

    /// <summary>Báo Hub xoá máy này khỏi danh sách (khi người dùng chủ động Ngắt kết nối).</summary>
    public Task LeaveAsync(CancellationToken ct = default) => PostAsync(HubRoutes.MachineLeave, new MachineLeaveRequest(_machineId), ct);

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        try { return (await _http.GetAsync(HubRoutes.Health, ct)).IsSuccessStatusCode; }
        catch { return false; }
    }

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

    // ── Khoá tài khoản ──
    public async Task<AccountReserveResponse> ReserveAccountsAsync(AccountReserveRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.AccountsReserve, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<AccountReserveResponse>(ct) ?? new AccountReserveResponse([], []);
    }
    public Task ReleaseAccountsAsync(AccountReleaseRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsRelease, req, ct);
    public Task HeartbeatAccountsAsync(AccountReleaseRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsHeartbeat, req, ct);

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

    // ── Nhịp máy + bảng ──
    /// <summary>Gửi nhịp máy; TRẢ VỀ phản hồi (kênh Hub đẩy lệnh xuống client, vd lệnh update app). Lỗi HTTP/mạng
    /// GIỮ NÉM (EnsureSuccessStatusCode) — PollAsync dựa vào catch để giữ đúng hành vi offline cũ. Nhưng body RỖNG
    /// (Hub CŨ chưa nâng cấp trả 200 body rỗng) / JSON hỏng → trả null trong try/catch riêng, KHÔNG ném: không có
    /// lệnh, chứ không phải mất kết nối (kẻo nuốt luôn heartbeat vừa gửi THÀNH CÔNG thành "offline").</summary>
    public async Task<MachineHeartbeatResponse?> MachineHeartbeatAsync(MachineHeartbeatRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.MachineHeartbeat, req, ct);
        r.EnsureSuccessStatusCode();
        try { return await r.Content.ReadFromJsonAsync<MachineHeartbeatResponse>(ct); }
        catch { return null; }
    }
    /// <summary>Client báo tiến trình/kết quả tự-update app về Hub (lỗi mạng → ném theo convention PostAsync;
    /// chỗ gọi ở HttpCoordinationHub tự nuốt).</summary>
    public Task AckUpdateAsync(UpdateAckRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.MachineUpdateAck, req, ct);
    public async Task<FleetSnapshot> FleetAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<FleetSnapshot>(HubRoutes.Fleet, ct) ?? new FleetSnapshot();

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

    /// <summary>+1 "Đã bán" theo SKU khớp tuyệt đối (mọi shop) trên kho hub. Trả true = hub nhận OK (2xx);
    /// EnsureSuccessStatusCode ném khi lỗi → caller (wire ở OrdersModuleHost) bắt và trả false để lượt sync sau
    /// thử lại (đơn CHƯA đánh cờ sold_counted_at).</summary>
    public async Task<bool> MarkProductsSoldBySkuAsync(IReadOnlyList<string> skus, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsMarkSoldBySku, new ProductMarkSoldBySkuRequest(skus), ct);
        r.EnsureSuccessStatusCode();
        return true;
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

    // ── Log tập trung (tab Log gom log nhiều máy) ──
    public Task AppendLogAsync(AppendLogRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.Logs, req, ct);
    public async Task<List<LogEntry>> LogsAsync(long after, int max, CancellationToken ct = default)
        => await _http.GetFromJsonAsync<List<LogEntry>>($"{HubRoutes.Logs}?after={after}&max={max}", ct) ?? [];
    public async Task ClearLogsAsync(CancellationToken ct = default)
    { var r = await _http.PostAsync(HubRoutes.LogsClear, null, ct); r.EnsureSuccessStatusCode(); }

    // ── Client báo acc Shopee lỗi/captcha ──
    public Task ReportErroredAccountAsync(AccountErrorRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsErrored, req, ct);
    public async Task<List<AccountError>> ErroredAccountsAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<List<AccountError>>(HubRoutes.AccountsErrored, ct) ?? [];
    public Task ClearErroredAccountAsync(ClearAccountErrorRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsErroredClear, req, ct);

    // ── Upsert acc/shop BigSeller client → hub (client là nguồn phát sinh; hub gộp KHÔNG xóa) ──
    // Dùng _http (control-plane 8s): payload chỉ là danh sách acc/shop (không có workbook) → nhỏ.
    public async Task<BigSellerUpsertResult?> PostBigSellerUpsertAsync(List<BigSellerAccount> accounts, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.BigSellerUpsert, accounts, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<BigSellerUpsertResult>(ct);
    }

    // ── Nhờ Hub đăng nhập lại 1 acc BigSeller (client gặp verify code / mất phiên) ──
    // Dùng _http (control-plane 8s): payload chỉ 2 chuỗi, và POST chỉ KHỞI ĐỘNG phiên login (không chờ login xong).
    // Hub CŨ chưa có route → 404 → EnsureSuccessStatusCode/GetFromJsonAsync ném; caller
    // (BigSellerReloginCoordinator) nuốt thành null = "chưa hỏi được hub", thử lại nhịp sau.

    /// <summary>Xin Hub bắt đầu đăng nhập lại acc này. Accepted=false KHÔNG phải lỗi (đã có phiên đang chạy /
    /// hub đang bận acc khác) — cứ chờ rồi hỏi lại trạng thái.</summary>
    public async Task<BigSellerReloginResponse?> RequestBigSellerReloginAsync(string accountId, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.BigSellerRelogin, new BigSellerReloginRequest(accountId, _machineId), ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<BigSellerReloginResponse>(ct);
    }

    /// <summary>Trạng thái phiên login của acc trên Hub (chưa có phiên → Status="idle").</summary>
    public async Task<BigSellerReloginResponse?> GetBigSellerReloginAsync(string accountId, CancellationToken ct = default)
        => await _http.GetFromJsonAsync<BigSellerReloginResponse>(
            $"{HubRoutes.BigSellerRelogin}?accountId={Uri.EscapeDataString(accountId)}", ct);

    // ── Cấu hình dùng chung module Đơn hàng (khối GSheet) ──
    // Dùng _http (control-plane 8s): payload chỉ 2 chuỗi. GET trả null khi hub CŨ chưa có route (404 →
    // GetFromJsonAsync ném) hoặc body rỗng → caller (HubOrdersConfig) nuốt lỗi và KHÔNG đụng cấu hình local.
    public async Task<OrdersSharedConfig?> GetOrdersConfigAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<OrdersSharedConfig>(HubRoutes.OrdersConfig, ct);

    /// <summary>Đẩy cấu hình GSheet của máy này lên hub (hub CHỈ nhận field khác trống, KHÔNG xoá field kia).
    /// Trả true = hub nhận OK (2xx); lỗi mạng/hub cũ 404 → EnsureSuccessStatusCode ném, caller (hook ở
    /// OrdersModuleHost) bắt và trả false để màn Cài đặt báo "Hub chưa kết nối".</summary>
    public async Task<bool> PostOrdersConfigAsync(OrdersSharedConfig cfg, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.OrdersConfig, cfg, ct);
        r.EnsureSuccessStatusCode();
        return true;
    }

    // ── Gương danh bạ tài khoản Đơn hàng + ack lệnh hub giao ──
    // Dùng _http (control-plane 8s): payload là danh sách login + shop của MỘT máy (vài KB), và nhịp đẩy chậm
    // (3s gộp / 60s nền) nên không cần timeout dài. Hub CŨ chưa có route → 404 → EnsureSuccessStatusCode ném,
    // caller (worker ở OrdersModuleHost) nuốt và thử lại lượt sau.

    /// <summary>Đẩy GƯƠNG danh bạ tài khoản Đơn hàng của máy này lên hub (hub thay TOÀN BỘ danh bạ của máy đó).
    /// KHÔNG mang mật khẩu/cookie — xem <see cref="OrdersAccountsPushRequest"/>.</summary>
    public Task PushOrdersAccountsAsync(OrdersAccountsPushRequest req, CancellationToken ct = default)
        => PostAsync(HubRoutes.OrdersAccounts, req, ct);

    /// <summary>Báo kết quả thực thi một lệnh hub giao cho suất đơn hàng.</summary>
    public Task AckOrdersCommandAsync(OrdersCommandAckRequest req, CancellationToken ct = default)
        => PostAsync(HubRoutes.OrdersCommandsAck, req, ct);

    /// <summary>
    /// Đẩy HỒ SƠ KM của các tài khoản trên máy này lên hub. Hub GỘP từng dòng theo <c>KmHoSoGop</c> (không thay
    /// trọn bảng) nên lượt đẩy mang bản cũ hơn là vô hại. Hub CŨ chưa có route → 404 →
    /// <c>EnsureSuccessStatusCode</c> ném, caller (worker KmSync) nuốt và thử lượt sau.
    /// <para><b>Trả BẢN ĐÃ GỘP</b> để caller ghi đè <c>km_config</c> của chính máy này — xem
    /// <see cref="KmProfilesPushResponse"/>. Trả <c>null</c> = hub nhận OK nhưng KHÔNG đọc được bản gộp (hub CŨ
    /// trả body khác, body rỗng, JSON lạ): caller phải coi đó là "không có gì để áp" và <b>không đổi gì</b>,
    /// tuyệt đối không ném — deploy lệch bản hai phía là chuyện bình thường.</para>
    /// </summary>
    public async Task<List<KmProfileItem>?> PushKmProfilesAsync(KmProfilesPushRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.KmProfiles, req, ct);
        r.EnsureSuccessStatusCode();   // hub CŨ 404 / hub lỗi → ném, y hành vi trước: lượt sau đẩy lại
        return DocBanGopKm(await r.Content.ReadAsStringAsync(ct));
    }

    /// <summary>
    /// XIN KHUNG cho một lượt KM: hub tra ai đang giữ khoá <c>orders:&lt;login&gt;</c> và tự ra lệnh Dừng cho
    /// máy đó. Ném khi hub cũ (404) / hub lỗi — nơi gọi degrade thành "chạy như một máy".
    /// </summary>
    public async Task<KmXinKhungResponse?> XinKhungKmAsync(KmKhungRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.KmXinKhung, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<KmXinKhungResponse>(ct);
    }

    /// <summary>TRẢ KHUNG sau lượt KM: hub ra lệnh Chạy lại cho các máy đã bị dừng vì lượt này.</summary>
    public Task TraKhungKmAsync(KmKhungRequest req, CancellationToken ct = default)
        => PostAsync(HubRoutes.KmTraKhung, req, ct);

    /// <summary>
    /// (THUẦN) Đọc bản đã gộp trong body phản hồi <c>POST /orders/km</c>. <c>null</c> = KHÔNG đọc được ⇒ nơi
    /// gọi bỏ qua, KHÔNG đổi gì.
    /// <para>Tách khỏi lượt gọi mạng để cái nhánh QUAN TRỌNG NHẤT ở đây — "hub cũ / body lạ thì tuyệt đối không
    /// được ném" — khoá được bằng test mà không phải dựng HTTP. Hub cũ trả <c>{"profiles": n}</c>, một tunnel
    /// hỏng trả trang HTML: cả hai đều phải ra <c>null</c>/rỗng chứ không phải một exception làm chết nhịp đồng
    /// bộ.</para>
    /// </summary>
    internal static List<KmProfileItem>? DocBanGopKm(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return null; }
        try
        {
            return System.Text.Json.JsonSerializer
                .Deserialize<KmProfilesPushResponse>(json, JsonWeb)?.HoSoDaGop;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Cấu hình JSON khớp mặc định của ASP.NET (camelCase) — hub ghi body bằng <c>Results.Json</c>.</summary>
    private static readonly System.Text.Json.JsonSerializerOptions JsonWeb =
        new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>Kéo TOÀN BỘ hồ sơ KM trên hub. Trả <c>null</c> = KHÔNG lấy được (offline / timeout / hub CŨ chưa
    /// có route) — caller PHẢI phân biệt với list rỗng ("hub chưa có hồ sơ nào"): <c>null</c> nghĩa là "không
    /// biết" ⇒ giữ nguyên <c>km_config</c> cục bộ, degrade như một máy.</summary>
    public async Task<List<KmProfileItem>?> GetKmProfilesAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<KmProfileItem>>(HubRoutes.KmProfiles, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } // huỷ CHỦ ĐỘNG → cho xuyên
        catch { return null; }
    }

    /// <summary>Kéo DANH BẠ sub-acc Đơn hàng GỘP TỪ MỌI MÁY trên Hub (login + shop; KHÔNG mật khẩu/cookie) — máy
    /// MỚI dùng để tạo sẵn bản ghi tài khoản rỗng-mật-khẩu. Trả <c>null</c> = KHÔNG lấy được (offline / timeout /
    /// hub CŨ chưa có route) để caller phân biệt với "danh bạ rỗng" (list rỗng). Dùng _http (control-plane 8s).</summary>
    public async Task<List<OrdersDirectoryAccount>?> GetOrdersAccountsDirectoryAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<OrdersDirectoryAccount>>(HubRoutes.OrdersAccountsDirectory, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } // huỷ CHỦ ĐỘNG → cho xuyên
        catch { return null; }
    }

    /// <summary>App check đơn báo số SP đang đăng / hạn mức của một shop (<c>POST orders/shop-product-count</c>). Lỗi HTTP ném HttpRequestException (404 = Hub cũ chưa có route).
    /// Body nhỏ nên dùng _http (timeout ngắn).</summary>
    public async Task<OrdersShopProductCountResult?> PushShopProductCountAsync(OrdersShopProductCountRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.OrdersShopProductCount, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<OrdersShopProductCountResult>(ct);
    }

    // ── Đơn hàng: client đẩy lô đơn đã sync của 1 shop lên hub (hub tự đăng ký shop theo username) ──
    // Dùng _bulkHttp (timeout dài): lô đơn 1 lượt sync có thể lớn (nhiều KB JSON qua tunnel).
    public async Task<OrdersPushResult?> PushOrdersAsync(OrdersPushRequest req, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.OrdersPush, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<OrdersPushResult>(ct);
    }

    /// <summary>Dữ liệu thống kê đơn dùng chung từ Hub cho khoảng <c>[fromUtc, toUtcExclusive)</c> — hai MỐC UTC
    /// client tính SẴN từ ngày địa phương người dùng, gửi dạng ISO-8601 "o" (hub không suy diễn múi giờ). Trả null
    /// nếu hub không phản hồi / route chưa có / hub CŨ chỉ hiểu ?from=&amp;to= (BadRequest); client sẽ fallback
    /// local. Huỷ CHỦ ĐỘNG (ct) thì ném tiếp. Dùng _http vì payload nhỏ.</summary>
    public async Task<SharedOrderStatistics?> GetOrderStatisticsAsync(DateTime fromUtc, DateTime toUtcExclusive, string? shopLogin, CancellationToken ct = default)
    {
        try
        {
            var url = $"{HubRoutes.OrdersStats}?fromUtc={Uri.EscapeDataString(fromUtc.ToString("o", CultureInfo.InvariantCulture))}"
                + $"&toUtc={Uri.EscapeDataString(toUtcExclusive.ToString("o", CultureInfo.InvariantCulture))}";
            if (!string.IsNullOrWhiteSpace(shopLogin))
            {
                url += $"&shop={Uri.EscapeDataString(shopLogin)}";
            }
            return await _http.GetFromJsonAsync<SharedOrderStatistics>(url, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>Số đơn ĐÃ "chuẩn bị hàng" theo shop trong ĐÚNG một ngày (<paramref name="day"/> = <c>yyyy-MM-dd</c>
    /// giờ địa phương của máy chuẩn bị đơn) — nguồn cho cột "Chuẩn bị hàng" tab "Kết quả". Trả list RỖNG = hub bảo
    /// ngày đó chưa shop nào có đơn; trả null = KHÔNG lấy được (offline / timeout / hub CŨ chưa có route) → caller
    /// GIỮ số cục bộ. Dùng _http (control-plane 8s) như các truy vấn UI khác, KHÔNG _bulkHttp.</summary>
    public async Task<IReadOnlyList<PrepareStatItem>?> GetPrepareStatsAsync(string day, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<PrepareStatItem>>(
                $"{HubRoutes.PrepareStats}?day={Uri.EscapeDataString(day)}", ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } // huỷ CHỦ ĐỘNG → cho xuyên
        catch { return null; }
    }

    // ── Phiếu in: client đẩy LÔ file phiếu PDF (base64, ≤5) của các đơn ĐÃ lên hub → hub lưu đĩa + set slip_at.
    // Dùng _bulkHttp (timeout dài): lô ≤5 PDF ~1,5MB qua tunnel. Hub CŨ (chưa có route) → 404 →
    // EnsureSuccessStatusCode ném → hook OrdersModuleHost bắt trả null → không mark, thử lại lượt sau (an toàn).
    public async Task<OrdersSlipPushResult?> PushOrderSlipsAsync(OrdersSlipPushRequest req, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.OrdersSlip, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<OrdersSlipPushResult>(ct);
    }

    /// <summary>Báo sự kiện lỗi app (vd. không đặt địa chỉ) → Hub gửi webhook. Hub cũ chưa có route → ném → caller fallback local.</summary>
    public Task ReportOrdersAppAlertAsync(OrdersAppAlertRequest req, CancellationToken ct = default)
        => PostAsync(HubRoutes.OrdersAppAlert, req, ct);

    /// <summary>Upsert banner lỗi địa chỉ (hiện lại nếu đã dismiss). Trả <c>rev</c> Hub vừa cấp. Hub cũ → ném.</summary>
    public Task<long> UpsertPickupAlertAsync(OrdersPickupAlertRequest req, CancellationToken ct = default)
        => PostLayRevAsync(HubRoutes.OrdersPickupAlertsUpsert, req, ct);

    /// <summary>Dismiss banner lỗi địa chỉ (bấm X). Trả <c>rev</c> Hub vừa cấp. Hub cũ → ném.</summary>
    public Task<long> DismissPickupAlertAsync(OrdersPickupAlertRequest req, CancellationToken ct = default)
        => PostLayRevAsync(HubRoutes.OrdersPickupAlertsDismiss, req, ct);

    /// <summary>Kéo mọi banner của tài khoản (kể cả đã dismiss) để merge local. Hub cũ → null.</summary>
    public async Task<List<OrdersPickupAlertItem>?> GetPickupAlertsAsync(string accountLogin, CancellationToken ct = default)
    {
        try
        {
            var url = $"{HubRoutes.OrdersPickupAlerts}?accountLogin={Uri.EscapeDataString(accountLogin ?? "")}";
            return await _http.GetFromJsonAsync<List<OrdersPickupAlertItem>>(url, ct) ?? [];
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    // ── File-sync ──
    public async Task<List<FileManifestEntry>> ManifestAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<List<FileManifestEntry>>(HubRoutes.Manifest, ct) ?? [];

    public async Task<byte[]?> DownloadAsync(string name, CancellationToken ct = default)
    {
        // _bulkHttp (5') CHỨ KHÔNG _http (8s): workbook Excel vài MB tải qua Cloudflare Tunnel thường > 8s →
        // trước đây TimeoutException bị nuốt ở PullAccountsAsync → WorkbookPath KHÔNG rebase (giữ đường máy Hub)
        // → client ở XA scrape lỗi, dù client cùng LAN (tải nhanh) vẫn chạy. 8s chỉ hợp control-plane JSON nhỏ.
        var r = await _bulkHttp.GetAsync(HubRoutes.Files + EncodePath(name), ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<FilePutResponse> UploadAsync(string name, byte[] data, int? ifMatch, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, HubRoutes.Files + EncodePath(name)) { Content = new ByteArrayContent(data) };
        if (ifMatch.HasValue) req.Headers.TryAddWithoutValidation("If-Match", ifMatch.Value.ToString());
        // _bulkHttp (5'): đẩy workbook vài MB qua tunnel cũng cần timeout dài (Hub đẩy lên localhost thì nhanh,
        // nhưng client đẩy Search/handoff qua tunnel thì 8s không đủ). Đối xứng với DownloadAsync.
        var r = await _bulkHttp.SendAsync(req, ct);
        // 200 (ok) và 409 (conflict) đều trả JSON FilePutResponse; còn lại (401/5xx) body là text → trả lỗi
        // HTTP rõ ràng thay vì để ReadFromJsonAsync ném JsonException khó hiểu.
        if (!r.IsSuccessStatusCode && r.StatusCode != HttpStatusCode.Conflict)
            return new FilePutResponse(false, 0, $"http-{(int)r.StatusCode}");
        return await r.Content.ReadFromJsonAsync<FilePutResponse>(ct) ?? new FilePutResponse(false, 0, "no-response");
    }

    private async Task PostAsync<T>(string path, T body, CancellationToken ct)
    {
        var r = await _http.PostAsJsonAsync(path, body, ct);
        r.EnsureSuccessStatusCode();
    }

    /// <summary>POST rồi đọc <c>rev</c> trong body. Hub đời cũ trả body rỗng/khác dạng → 0 (coi như chưa biết
    /// rev, client sẽ nhận rev thật ở lượt GET kế) chứ KHÔNG coi là lỗi đẩy.</summary>
    private async Task<long> PostLayRevAsync<T>(string path, T body, CancellationToken ct)
    {
        var r = await _http.PostAsJsonAsync(path, body, ct);
        r.EnsureSuccessStatusCode();
        try
        {
            var ack = await r.Content.ReadFromJsonAsync<OrdersPickupAlertAck>(ct);
            return ack?.Rev ?? 0;
        }
        catch (JsonException) { return 0; }
        catch (NotSupportedException) { return 0; }
    }

    // ── "SP trên Shopee" của từng shop — CHỈ phần app check đơn (suite) cần: đẩy ảnh chụp sau check đơn + tự ghép shop (plans/2026-11-30-dong-bo-sp-sau-check-don.md).
    //    Bản đầy đủ (đọc SP, by-sku, sales, yêu cầu xoá…) nằm ở workspace/src/Shopee.Core/Coordination/HubClient.cs (app Product Man). ──

    /// <summary>Gửi MỘT phần ảnh chụp của lượt đồng bộ (<see cref="HubRoutes.SellerShops"/>/{shopId}/sync). Lỗi: non-2xx (400 body hỏng, 409 <c>sync-incomplete</c>…) →
    /// HttpRequestException (kèm <c>StatusCode</c>). Dùng _bulkHttp (body vài trăm KB qua tunnel).</summary>
    public async Task<SellerShopSyncResponse> SyncSellerShopAsync(long shopId, SellerShopSyncRequest request, CancellationToken ct = default)
    {
        // Encoder NỚI (vòng sửa 1, H5): mặc định của System.Text.Json thoát MỌI ký tự ngoài ASCII thành \\uXXXX — tiếng Việt phình gấp ~6 lần và <c>variations</c> (đo bằng ký tự
        // JSON thô) có thể vượt trần 64KB của Hub dù extension gửi dưới trần. UnsafeRelaxedJsonEscaping giữ nguyên chữ có dấu (body là JSON, không phải HTML).
        using var r = await _bulkHttp.PostAsJsonAsync(SellerShopUrl(shopId, "/sync"), request, SyncJsonOptions, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopSyncResponse>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops sync.");
    }

    /// <summary>
    /// Lệnh CHỐT RIÊNG của "đọc dần" (<c>POST {shopId}/doc-dan-chot</c>, xem <see cref="SellerShopDocDanChotRequest"/>). Phân loại phản hồi: 2xx ⇒ <see cref="SellerShopDocDanChotKetCuc.ThanhCong"/> (body không phải JSON của lệnh
    /// ⇒ <see cref="SellerShopDocDanChotKetCuc.HubChuaHoTro"/>); 409 <c>hub-newer</c> ⇒ HubMoiHon kèm mốc; 404 <c>shop-unknown</c> ⇒ ShopChuaCo; 404 / 405 / 501 KHÔNG kèm mã lỗi nhận ra ⇒ HubChuaHoTro (Hub chưa deploy);
    /// còn lại non-2xx ⇒ HttpRequestException kèm <c>StatusCode</c> (400 = Hub từ chối riêng dữ liệu, 5xx / 401 / 403 / 408 / 429 = đường truyền). Dùng _bulkHttp.
    /// </summary>
    public async Task<SellerShopDocDanChotKq> ChotDocDanSellerShopAsync(long shopId, SellerShopDocDanChotRequest request, CancellationToken ct = default)
    {
        using var r = await _bulkHttp.PostAsJsonAsync(SellerShopUrl(shopId, "/doc-dan-chot"), request, SyncJsonOptions, ct);
        if (r.IsSuccessStatusCode)
        {
            try
            {
                var ph = await r.Content.ReadFromJsonAsync<SellerShopDocDanChotResponse>(SyncJsonOptions, ct);
                return ph is { SyncId: not null } ? new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.ThanhCong, ph) : new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubChuaHoTro);
            }
            catch (JsonException) { return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubChuaHoTro); }
            catch (NotSupportedException) { return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubChuaHoTro); }
        }

        var (ma, goc) = await ReadErrorBodyAsync(r, ct);
        if (r.StatusCode == HttpStatusCode.Conflict && ma == SellerShopDocDanChotErrors.HubNewer)
        {
            DateTimeOffset? moc = goc is { } g && g.TryGetProperty("lastSyncAt", out var l) && l.ValueKind == JsonValueKind.String && l.TryGetDateTimeOffset(out var t) ? t : null;
            return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubMoiHon, null, moc);
        }

        if (r.StatusCode == HttpStatusCode.NotFound && ma == SellerShopDocDanChotErrors.ShopUnknown)
        {
            return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.ShopChuaCo);
        }

        if (r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented && ma is null)
        {
            return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubChuaHoTro);
        }

        throw new HttpRequestException($"Hub từ chối lệnh chốt đọc dần ({(int)r.StatusCode} {ma ?? r.ReasonPhrase}).", null, r.StatusCode);
    }

    /// <summary>Mã <c>error</c> + gốc JSON của body lỗi; body không phải JSON object ⇒ (null, null).</summary>
    private static async Task<(string? Ma, JsonElement? Goc)> ReadErrorBodyAsync(HttpResponseMessage r, CancellationToken ct)
    {
        try
        {
            var text = await r.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var goc = doc.RootElement.Clone();
                return (goc.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null, goc);
            }
        }
        catch (JsonException) { }
        return (null, null);
    }

    /// <summary>Các shop đã đồng bộ (GET <see cref="HubRoutes.SellerShops"/>). Lỗi: non-2xx → HttpRequestException. Dùng _http.</summary>
    public async Task<List<SellerShopInfo>> GetSellerShopsAsync(CancellationToken ct = default) =>
        (await _http.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, ct)
         ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops.")).Shops ?? [];

    /// <summary>HẾT SP của shop (lặp các trang <c>products</c>, mỗi trang ≤ <see cref="SellerShopLimits.MaxProductsPage"/>), xếp itemId tăng — bản chép của
    /// <c>workspace/src/Shopee.Core/Coordination/HubClient.cs</c> (đọc dần: pha đối chiếu + chốt cần danh sách SP Hub đang giữ, KỂ CẢ SP đã mất). <paramref name="status"/> null/rỗng = mọi trạng thái;
    /// <paramref name="includeGone"/> = kèm SP đã mất. Hub trả con trỏ không tiến → InvalidOperationException. Dùng _bulkHttp.</summary>
    public async Task<List<SellerShopProduct>> GetSellerShopProductsAsync(long shopId, string? status = null, bool includeGone = false,
        CancellationToken ct = default)
    {
        var all = new List<SellerShopProduct>();
        long after = 0;
        while (true)
        {
            var url = SellerShopUrl(shopId, "/products") + $"?includeGone={(includeGone ? "true" : "false")}"
                      + $"&afterItemId={after.ToString(CultureInfo.InvariantCulture)}"
                      + (string.IsNullOrWhiteSpace(status) ? "" : "&status=" + Uri.EscapeDataString(status.Trim()));
            var page = await _bulkHttp.GetFromJsonAsync<SellerShopProductsPage>(url, ct)
                       ?? throw new InvalidOperationException("Hub trả trang rỗng (null) cho seller-shops products.");
            all.AddRange(page.Items ?? []);
            if (page.NextAfterItemId is not { } next) return all;
            if (next <= after) throw new InvalidOperationException("Hub trả con trỏ trang không tiến.");
            after = next;
        }
    }

    /// <summary>Các shop bên app check đơn (bảng <c>shops</c> của Hub; chỉ id / tên / username) để ghép với shop bán
    /// (<see cref="HubRoutes.SellerShopOrdersShops"/>). Lỗi: non-2xx → HttpRequestException. Dùng _http.</summary>
    public async Task<List<SellerShopOrdersShop>> GetSellerShopOrdersShopsAsync(CancellationToken ct = default) =>
        (await _http.GetFromJsonAsync<SellerShopOrdersShopListResponse>(HubRoutes.SellerShopOrdersShops, ct)
         ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops orders-shops.")).Shops ?? [];

    /// <summary>Ghép shop bán <paramref name="shopId"/> với shop check đơn <paramref name="ordersShopId"/> (null = bỏ ghép) —
    /// <c>PUT {shopId}/orders-shop</c>. Lỗi: 400 <c>orders-shop-not-found</c> / 404 <c>shop-not-found</c> → HttpRequestException kèm mã
    /// lỗi của Hub trong message. Dùng _http.</summary>
    public async Task<SellerShopOrdersShopResponse> SetSellerShopOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default)
    {
        using var r = await _http.PutAsJsonAsync(SellerShopUrl(shopId, "/orders-shop"), new SellerShopOrdersShopRequest(ordersShopId), ct);
        if (!r.IsSuccessStatusCode)
            throw new HttpRequestException($"Hub từ chối ghép shop ({(int)r.StatusCode} {await ReadErrorCodeAsync(r, ct) ?? r.ReasonPhrase}).", null, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<SellerShopOrdersShopResponse>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops orders-shop.");
    }

    // ── Xoá SP đang bán theo yêu cầu của Product Man — phía APP CHECK ĐƠN tự thực thi (token Hub không rời process; extension chỉ nói chuyện với Shopee) ──

    /// <summary>App check đơn báo vừa ghé shop <paramref name="req"/> (<c>POST orders/shop-visit</c>). Lỗi HTTP ném (404 = Hub cũ). Dùng _http.</summary>
    public async Task<bool> PushOrdersShopVisitAsync(OrdersShopVisitRequest req, CancellationToken ct = default)
    {
        using var r = await _http.PostAsJsonAsync(HubRoutes.OrdersShopVisit, req, ct);
        r.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>Yêu cầu xoá MỚI NHẤT của shop (mọi trạng thái; <c>GET delete-requests/current</c>); null = chưa có (404 <c>no-delete-request</c>). Lỗi khác ném. Dùng _http.</summary>
    public async Task<SellerShopDeleteRequestInfo?> GetSellerShopDeleteCurrentAsync(long shopId, CancellationToken ct = default)
    {
        using var r = await _http.GetAsync(SellerShopUrl(shopId, "/delete-requests/current"), ct);
        if (r.StatusCode == System.Net.HttpStatusCode.NotFound && await ReadErrorCodeAsync(r, ct) == "no-delete-request") return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops delete-requests/current.");
    }

    /// <summary>Yêu cầu <c>unconfirmed</c> gần nhất của shop + id đã gửi lệnh xoá (<c>GET delete-requests/unconfirmed</c>); null = không có (404). Lỗi khác ném. Dùng _http.</summary>
    public async Task<SellerShopDeleteUnconfirmed?> GetSellerShopDeleteUnconfirmedAsync(long shopId, CancellationToken ct = default)
    {
        using var r = await _http.GetAsync(SellerShopUrl(shopId, "/delete-requests/unconfirmed"), ct);
        if (r.StatusCode == System.Net.HttpStatusCode.NotFound && await ReadErrorCodeAsync(r, ct) == "no-unconfirmed-delete-request") return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteUnconfirmed>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops delete-requests/unconfirmed.");
    }

    /// <summary>Yêu cầu <c>pending</c> của shop, Hub LỌC LẠI ngay lúc gọi (<c>GET delete-requests/pending</c>). null = không có (404) hoặc Hub CHẶN giao (409: dữ liệu đơn xấu / đổi ghép shop / days-too-short) — bên tự động coi như "không xoá".
    /// Lỗi khác (5xx, mạng) ném. Dùng _http.</summary>
    public async Task<SellerShopDeletePending?> GetSellerShopDeletePendingAsync(long shopId, CancellationToken ct = default)
    {
        using var r = await _http.GetAsync(SellerShopUrl(shopId, "/delete-requests/pending"), ct);
        if (r.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeletePending>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops delete-requests/pending.");
    }

    /// <summary>Nhận (giữ chỗ) yêu cầu xoá (<c>POST delete-requests/{id}/claim</c>) — cùng <paramref name="executor"/> gọi lại = gia hạn. Trả null khi bị bên KHÁC giữ chỗ / yêu cầu không còn pending (409), hoặc không có (404).
    /// Lỗi khác ném. Dùng _http.</summary>
    public async Task<SellerShopDeleteClaimResponse?> ClaimSellerShopDeleteAsync(long shopId, long requestId, string executor, int? leaseMinutes = null, CancellationToken ct = default)
    {
        using var r = await _http.PostAsJsonAsync(SellerShopUrl(shopId, "/delete-requests/" + requestId.ToString(CultureInfo.InvariantCulture) + "/claim"),
            new SellerShopDeleteClaimRequest(executor, leaseMinutes), ct);
        if (r.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteClaimResponse>(ct);
    }

    /// <summary>NHẢ giữ chỗ yêu cầu xoá của CHÍNH <paramref name="executor"/> (<c>DELETE delete-requests/{id}/claim?executor=</c>). true = đã nhả; false = không phải chỗ của mình / không còn pending. Lỗi khác ném. Dùng _http.</summary>
    public async Task<bool> ReleaseSellerShopDeleteClaimAsync(long shopId, long requestId, string executor, CancellationToken ct = default)
    {
        using var r = await _http.DeleteAsync(SellerShopUrl(shopId, "/delete-requests/" + requestId.ToString(CultureInfo.InvariantCulture) + "/claim?executor=" + Uri.EscapeDataString(executor)), ct);
        if (r.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict) return false;
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct)).TryGetProperty("released", out var v) && v.GetBoolean();
    }

    /// <summary>Báo kết quả xoá (<c>POST delete-requests/{id}/result</c>). 409 <c>delete-request-claimed</c> (bên khác đang giữ chỗ) → trả null. Lỗi khác ném. Dùng _bulkHttp (body có thể tới nghìn id).</summary>
    public async Task<SellerShopDeleteResultResponse?> PostSellerShopDeleteResultAsync(long shopId, long requestId, SellerShopDeleteResultRequest body, CancellationToken ct = default)
    {
        using var r = await _bulkHttp.PostAsJsonAsync(SellerShopUrl(shopId, "/delete-requests/" + requestId.ToString(CultureInfo.InvariantCulture) + "/result"), body, ct);
        if (r.StatusCode == System.Net.HttpStatusCode.Conflict) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(ct);
    }

    /// <summary>Báo kết quả MỘT LÔ xoá (<c>POST delete-requests/{id}/progress</c>) — yêu cầu vẫn <c>pending</c> (Hub tự chốt khi mọi SP đã có kết quả). 409 (bên khác giữ chỗ / không còn pending) hoặc 404 → null.
    /// Lỗi khác ném. Dùng _http (body nhỏ: ≤ 20 id).</summary>
    public async Task<SellerShopDeleteProgressResponse?> PostSellerShopDeleteProgressAsync(long shopId, long requestId, SellerShopDeleteProgressRequest body, CancellationToken ct = default)
    {
        using var r = await _http.PostAsJsonAsync(SellerShopUrl(shopId, "/delete-requests/" + requestId.ToString(CultureInfo.InvariantCulture) + "/progress"), body, ct);
        if (r.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteProgressResponse>(ct);
    }

    private static readonly JsonSerializerOptions SyncJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string SellerShopUrl(long shopId, string tail) =>
        shopId > 0 ? $"{HubRoutes.SellerShops}/{shopId.ToString(CultureInfo.InvariantCulture)}{tail}"
            : throw new ArgumentOutOfRangeException(nameof(shopId), "shop_id phải > 0");

    /// <summary>Trường <c>error</c> trong body JSON của phản hồi lỗi; body không phải JSON (proxy/Cloudflare) → null.</summary>
    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage r, CancellationToken ct)
    {
        try
        {
            var text = await r.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                return e.GetString();
        }
        catch (JsonException) { }
        return null;
    }

    /// <summary>Encode từng đoạn tên (giữ '/') để URL an toàn với tên có dấu cách/ký tự lạ.</summary>
    private static string EncodePath(string name) =>
        string.Join('/', name.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));

    /// <summary>Giải phóng 2 HttpClient nội bộ (mỗi client là instance RIÊNG, không chia sẻ) — gọi khi
    /// <see cref="CoordinationRuntime.Reconnect"/> tráo sang cấu hình mới, tránh rò handler/socket.</summary>
    public void Dispose()
    {
        _http.Dispose();
        _bulkHttp.Dispose();
    }
}
