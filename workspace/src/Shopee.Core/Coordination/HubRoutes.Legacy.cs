namespace Shopee.Core.Coordination;

// CHỈ CÓ Ở Shopee.Core của workspace — KHÔNG biên dịch trong Hub, KHÔNG nằm trong bản suite.
// Route của app cũ (giao việc / khoá việc / sổ hoàn thành / vai trò / search-products / kho SP /products/* / harvested-products/rows)
// mà Hub ĐÃ GỠ. Mã chết chờ dọn ở GĐ2b; tách riêng để HubRoutes.cs (Hub link) giữ đúng bảng route Hub phục vụ.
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

    // ── Kho gộp kết quả Search ──
    public const string SearchProducts = "/search-products";
    public const string SearchProductsCount = "/search-products/count";
    public const string SearchProductsClear = "/search-products/clear";

    // ── Kho sản phẩm (Postgres — thay dần workbook Excel) ──
    public const string ProductsSheets = "/products/sheets";
    public const string ProductsLinks = "/products/links";
    public const string ProductsRecordMap = "/products/record-map";
    public const string ProductsImportIds = "/products/import-ids";
    public const string ProductsRewritePending = "/products/rewrite-pending";
    public const string ProductsRewritten = "/products/rewritten";
    public const string ProductsAppend = "/products/rows/append";
    // ── RESUME per-SP (tiến độ Import/Update bền xuyên kill) ──
    public const string ProductsMarkImported = "/products/mark-imported";
    public const string ProductsMarkUpdated = "/products/mark-updated";
    public const string ProductsResetStoreProgress = "/products/reset-store-progress";
    // ── Trang "📦 Dữ liệu" (mọi shop) — client desktop thao tác qua các route này ──
    public const string ProductsAllData = "/products/all-data";
    public const string ProductsMarkSold = "/products/mark-sold";
    public const string ProductsResetSold = "/products/reset-sold";
    public const string ProductsRegenSkus = "/products/regen-skus";
    public const string ProductsDeleteRows = "/products/rows/delete";
    public const string ProductsUpdateRow = "/products/rows/update";
    public const string ProductsInsertRow = "/products/rows/insert";
    public const string ProductsSkuExists = "/products/sku-exists";
    /// <summary>GET <c>?account=&amp;sheet=&amp;from=&amp;to=&amp;afterRow=&amp;afterItemId=&amp;limit=</c> → 1 trang
    /// <see cref="HarvestedRowsPage"/>: các liên kết trong dải [from..to] của ĐÚNG (account, sheet) (so khớp CHÍNH XÁC,
    /// phân biệt hoa thường — như batch đã lưu) đã nối SP có dữ liệu, sắp theo (rowNo, itemId). from/to/rowNo là CHỈ SỐ
    /// DÒNG NÉN theo Harvest, CÓ THỂ CŨ sau chèn/xoá dòng — chỉ để tra cứu/thống kê, KHÔNG dùng để đăng SP (dùng
    /// <see cref="HarvestedProductsByItems"/>). Mỗi trang tối đa
    /// <see cref="HarvestedProductLimits.MaxRowsPage"/>. Trang kế: gửi lại <c>afterRow</c>/<c>afterItemId</c> lấy từ
    /// <c>next</c>; <c>next</c> null = hết. Thiếu account/sheet → 400 <c>account-sheet-required</c>; to &lt; from → 400
    /// <c>bad-range</c>. Client: <c>HubClient.GetHarvestedRowsAsync</c> (workspace).</summary>
    public const string HarvestedProductsRows = "/api/harvested-products/rows";
}
