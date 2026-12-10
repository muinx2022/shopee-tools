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

    // ── Client báo acc Shopee lỗi/captcha ──
    public Task ReportErroredAccountAsync(AccountErrorRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsErrored, req, ct);
    public async Task<List<AccountError>> ErroredAccountsAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<List<AccountError>>(HubRoutes.AccountsErrored, ct) ?? [];
    public Task ClearErroredAccountAsync(ClearAccountErrorRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsErroredClear, req, ct);
}
