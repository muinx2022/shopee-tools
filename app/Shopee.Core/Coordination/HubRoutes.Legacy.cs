namespace Shopee.Core.Coordination;

// CHỈ CÓ Ở Shopee.Core của workspace — KHÔNG biên dịch trong Hub, KHÔNG nằm trong bản suite.
// Route của app cũ (giao việc / khoá việc / sổ hoàn thành / vai trò / kho SP /products/sheets|links|rewritten) mà Hub ĐÃ GỠ.
// Tách riêng để HubRoutes.cs (Hub link) giữ đúng bảng route Hub phục vụ. GĐ2b đã bỏ route search-products, harvested-products/rows và phần kho SP không còn ai gọi.
public static partial class HubRoutes
{
    public const string Roles = "/roles";

    // ── Khoá việc (lease) ──
    public const string LeasesAcquire = "/leases/acquire";
    public const string LeasesHeartbeat = "/leases/heartbeat";
    public const string LeasesRelease = "/leases/release";
    public const string AccountsErrored = "/accounts/errored";
    public const string AccountsErroredClear = "/accounts/errored/clear";
    /// <summary>Affinity tk↔máy (Scrape): POST ghi "nhà" máy này cho các tk; GET đọc danh sách home + cờ binding.</summary>
    public const string AccountsHome = "/accounts/home";

    // ── Sổ hoàn thành (ledger) ──
    public const string Ledger = "/ledger";
    public const string LedgerSet = "/ledger/set";
    /// <summary>POST: mở lại các dòng ĐÃ BỎ QUA của 1 việc — bỏ chúng khỏi vùng phủ + xoá sổ + status về
    /// stopped. Route MỚI (08/2026): client cũ không gọi nên hub mới deploy trước là vô hại.</summary>
    public const string LedgerReopenSkipped = "/ledger/reopen-skipped";

    // ── Vai trò máy + giao việc ──
    public const string Assignments = "/assignments";
    public const string AssignmentsClaim = "/assignments/claim";
    public const string AssignmentsStatus = "/assignments/status";
    public const string AssignmentsCancel = "/assignments/cancel";
    public const string AssignmentsResume = "/assignments/resume";
    public const string AssignmentsResumeMine = "/assignments/resume-mine";

    // ── Kho sản phẩm (Postgres — thay dần workbook Excel) ──
    public const string ProductsSheets = "/products/sheets";
    public const string ProductsLinks = "/products/links";
    public const string ProductsRewritten = "/products/rewritten";
    // ── RESUME per-SP (tiến độ Import/Update bền xuyên kill) ──
    // ── Trang "📦 Dữ liệu" (mọi shop) — client desktop thao tác qua các route này ──
}
