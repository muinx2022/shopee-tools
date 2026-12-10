namespace Shopee.Core.Coordination;

/// <summary>
/// Bảng hằng đường dẫn (route) của API Hub — nguồn sự thật cho <see cref="HubClient"/> (phía client) và,
/// khi không vướng file WIP, cho ClientApiEndpoints (phía server) để 2 đầu KHÔNG lệch literal. Toàn bộ là
/// path tương đối gốc "/". Endpoint có tham số động (file theo tên, log theo query) chỉ để phần TĨNH ở đây,
/// caller tự nối phần động.
/// </summary>
public static class HubRoutes
{
    public const string Health = "/health";

    // ── Máy ──
    public const string MachineLeave = "/machines/leave";
    public const string MachineHeartbeat = "/machines/heartbeat";
    public const string MachineUpdateAck = "/machines/update-ack";
    public const string Fleet = "/fleet";
    public const string Roles = "/roles";

    // ── Khoá việc (lease) ──
    public const string LeasesAcquire = "/leases/acquire";
    public const string LeasesHeartbeat = "/leases/heartbeat";
    public const string LeasesRelease = "/leases/release";

    // ── Khoá tài khoản ──
    public const string AccountsReserve = "/accounts/reserve";
    public const string AccountsRelease = "/accounts/release";
    public const string AccountsHeartbeat = "/accounts/heartbeat";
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

    // ── Log tập trung ──
    public const string Logs = "/logs";
    public const string LogsClear = "/logs/clear";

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
    /// <summary>+1 "Đã bán" theo SKU khớp tuyệt đối (mọi shop) — module Đơn hàng gọi khi đơn chuyển sang đã-giao.</summary>
    public const string ProductsMarkSoldBySku = "/products/mark-sold-by-sku";
    public const string ProductsResetSold = "/products/reset-sold";
    public const string ProductsRegenSkus = "/products/regen-skus";
    public const string ProductsDeleteRows = "/products/rows/delete";
    public const string ProductsUpdateRow = "/products/rows/update";
    public const string ProductsInsertRow = "/products/rows/insert";
    public const string ProductsSkuExists = "/products/sku-exists";
    /// <summary>POST — tra SKU → dòng Product Man của MỌI shop (<see cref="ProductBySkusRequest"/> → <see cref="ProductBySkusResponse"/>); khớp tuyệt đối upper(btrim(sku)); &gt; 2000 SKU → 400 <c>too-many-skus</c>.</summary>
    public const string ProductsBySkus = "/products/by-skus";

    // ── Kho dữ liệu SP Shopee do app Harvest cào (JSON PDP get_pc) ── (prefix /api như nhóm đơn hàng: tránh đụng
    //    route trang Blazor)
    /// <summary>POST: upsert tối đa <see cref="HarvestedProductLimits.MaxBatch"/> SP/lần, idempotent theo
    /// <c>rawHash</c>. Body bắt buộc <c>clientNow</c> (thiếu → 400). Trả <c>results[{index, itemId, ok, applied, reason?}]</c> đúng thứ tự + đủ số mục của request (khoá
    /// theo CHỈ SỐ mục, không theo itemId); mục trùng hash hoặc cũ hơn bản Hub đang giữ (<c>harvestedAt</c>) cũng là
    /// <c>ok=true</c> → client xoá đúng mục đó khỏi hàng đợi. Lỗi Postgres lớp 22/23/54 → <c>ok=false</c> cho mục đó;
    /// lỗi phía Hub (mất kết nối Postgres, lớp 53/57/08/40) → 503 <c>pg-unavailable</c> CẢ lô; lớp còn lại → 500 CẢ lô.
    /// Client giữ lô, lùi dần; chỉ SP gửi lẻ bị 500 lặp (có SP khác vào xen giữa) mới bị đánh lỗi.</summary>
    public const string HarvestedProductsBatch = "/api/harvested-products/batch";
    /// <summary>POST body <see cref="HarvestedKnownRequest"/> (≤ <see cref="HarvestedKnownLimits.MaxItems"/> itemId, trùng thì
    /// khử; <c>maxAgeDays</c> 1..<see cref="HarvestedKnownLimits.MaxAgeDays"/>) → <see cref="HarvestedKnownResponse"/>: các itemId
    /// ĐÃ có dữ liệu với mốc lấy gần nhất (<c>harvested_products.harvested_at</c>, đồng hồ Hub) còn trong hạn. KHÔNG trả raw.
    /// App Harvest dùng để bỏ qua SP đã có (không mở trang). Thiếu itemIds → 400 <c>item-ids-required</c>; quá trần → 400
    /// <c>too-many-ids</c>; maxAgeDays sai → 400 <c>max-age-days</c>.</summary>
    public const string HarvestedProductsKnown = "/api/harvested-products/known";
    /// <summary>GET <c>?account=&amp;sheet=</c> → số dòng nguồn đã có dữ liệu + số SP khác nhau.</summary>
    public const string HarvestedProductsStats = "/api/harvested-products/stats";
    /// <summary>GET <c>?account=&amp;sheet=&amp;from=&amp;to=&amp;afterRow=&amp;afterItemId=&amp;limit=</c> → 1 trang
    /// <see cref="HarvestedRowsPage"/>: các liên kết trong dải [from..to] của ĐÚNG (account, sheet) (so khớp CHÍNH XÁC,
    /// phân biệt hoa thường — như batch đã lưu) đã nối SP có dữ liệu, sắp theo (rowNo, itemId). from/to/rowNo là CHỈ SỐ
    /// DÒNG NÉN theo Harvest, CÓ THỂ CŨ sau chèn/xoá dòng — chỉ để tra cứu/thống kê, KHÔNG dùng để đăng SP (dùng
    /// <see cref="HarvestedProductsByItems"/>). Mỗi trang tối đa
    /// <see cref="HarvestedProductLimits.MaxRowsPage"/>. Trang kế: gửi lại <c>afterRow</c>/<c>afterItemId</c> lấy từ
    /// <c>next</c>; <c>next</c> null = hết. Thiếu account/sheet → 400 <c>account-sheet-required</c>; to &lt; from → 400
    /// <c>bad-range</c>. Client: <c>HubClient.GetHarvestedRowsAsync</c> (workspace).</summary>
    public const string HarvestedProductsRows = "/api/harvested-products/rows";
    /// <summary>POST body <see cref="HarvestedByItemsRequest"/> (≤ <see cref="HarvestedProductLimits.MaxByItems"/> itemId,
    /// trùng thì khử) → <see cref="HarvestedByItemsResponse"/>: SP có dữ liệu kèm raw (JSON lồng); id chưa có thì không
    /// trả. Thiếu itemIds → 400 <c>item-ids-required</c>; quá trần → 400 <c>too-many-ids</c>; mảng rỗng → 200 rỗng.
    /// Đây là đường bước đăng SP dùng. Client: <c>HubClient.GetHarvestedByItemsAsync</c> (workspace).</summary>
    public const string HarvestedProductsByItems = "/api/harvested-products/by-items";

    // ── Kho ảnh CÔNG KHAI có hạn (bước đăng SP Shopee kéo ảnh qua URL KHÔNG kèm token) ──
    /// <summary>PUT (auth Client): body = bytes 1 ảnh JPG/PNG ≤ <see cref="PublicMediaLimits.MaxBytes"/> → 200
    /// <see cref="PublicMediaUploadResponse"/>. GET/HEAD <c>PublicMedia + "/" + tên</c> KHÔNG auth (tên lấy từ
    /// <c>path</c> trả về); DELETE cùng đường (auth Client) xoá ảnh. Client: <c>HubClient.UploadPublicMediaAsync</c> /
    /// <c>DeletePublicMediaAsync</c> (workspace).</summary>
    public const string PublicMedia = "/api/media";

    // ── Kho ẢNH GỐC (GĐ9): ảnh SP Shopee nguyên bytes theo mã ảnh, app Harvest đẩy lên lúc cào. KHÔNG công khai (cần
    //    token Client), KHÔNG tự xoá. DTO + luật id ở SourceImageDtos.cs. ──
    /// <summary>Gốc kho ảnh gốc. <c>PUT/GET/HEAD/DELETE SourceImages + "/" + id</c> (auth Client): PUT body = bytes 1 ảnh
    /// JPEG/PNG dùng được, ≤ <see cref="SourceImageLimits.MaxBytes"/> → 200 <see cref="SourceImagePutResponse"/> (id đã có ảnh
    /// dùng được → <c>existed=true</c>, không ghi lại; có file hỏng → <c>replaced=true</c>); GET/HEAD → bytes gốc (404 nếu
    /// chưa có); DELETE → xoá 1 ảnh (200 / 404). <c>DELETE SourceImages</c> body
    /// <see cref="SourceImageDeleteAllRequest"/> → xoá SẠCH kho gốc (KHÔNG đụng kho ảnh tạm <see cref="PublicMedia"/>) →
    /// <see cref="SourceImageDeleteAllResponse"/>. Client: <c>HubClient.PutSourceImageAsync</c> /
    /// <c>DeleteAllSourceImagesAsync</c> (workspace).</summary>
    public const string SourceImages = "/api/source-images";
    /// <summary>POST <see cref="SourceImageIdsRequest"/> → <see cref="SourceImageMissingResponse"/>: các id kho gốc CHƯA có
    /// ảnh dùng được (kể cả có file mà hỏng).
    /// Client: <c>HubClient.GetMissingSourceImagesAsync</c> (workspace).</summary>
    public const string SourceImagesMissing = "/api/source-images/missing";
    /// <summary>POST <see cref="SourceImageLinksRequest"/> → <see cref="SourceImageLinksResponse"/>: link công khai
    /// <see cref="PublicSourceImage"/> (đã ký) cho từng ảnh gốc theo shop. Không ghi gì. Client:
    /// <c>HubClient.GetSourceImageLinksAsync</c> (workspace).</summary>
    public const string SourceImagesLinks = "/api/source-images/links";
    /// <summary>GET → <see cref="SourceImageStatsResponse"/>: dung lượng ổ đĩa Hub, kho gốc, kho ảnh tạm. Client:
    /// <c>HubClient.GetSourceImageStatsAsync</c> (workspace).</summary>
    public const string SourceImagesStats = "/api/source-images/stats";
    /// <summary>GET/HEAD <c>PublicSourceImage + "/" + token + "." + jpg|png</c> KHÔNG auth (Shopee kéo ảnh): token MÃ HOÁ
    /// (shop, id, dấu vân tay nội dung); Hub giải + kiểm, đổi MD5 ảnh gốc theo (shop, id) ngay lúc gọi rồi trả bytes. Token
    /// sai / ảnh không có / ảnh đã bị thay / có query string → 404; quá tần suất → 429. Link lấy từ
    /// <see cref="SourceImagesLinks"/>, KHÔNG tự ghép.</summary>
    public const string PublicSourceImage = "/api/v";

    // ── Kho "SP TRÊN SHOPEE" của từng shop (GĐ10): extension shopee-seller-sync đẩy ảnh chụp danh sách SP trên Seller Centre, app
    //    Upload đọc để xem + chống xuất trùng. Khoá shop = shop_id Shopee. Auth Client. DTO + luật ở SellerShopDtos.cs. ──
    /// <summary>GET → <see cref="SellerShopListResponse"/>: các shop đã đồng bộ (shop_id, tên, số SP theo trạng thái, lần chốt cuối).
    /// Con đường dưới gốc này (shopId &gt; 0, sai → 400 <c>shop-id</c>):
    /// <list type="bullet">
    /// <item><c>POST {shopId}/sync</c> body <see cref="SellerShopSyncRequest"/> → <see cref="SellerShopSyncResponse"/>. SP gửi lên: upsert
    /// (SP đã mất mà xuất hiện lại → bỏ mất). Phần cuối (<c>final</c>) mà đã đủ phần 0..part → chốt: SP thuộc <c>completeStatuses</c> không
    /// được ghi từ lúc lượt bắt đầu → đặt <c>gone_at</c>; thiếu phần → 409 <c>sync-incomplete</c>. Lỗi body → 400 (<c>sync-id</c>,
    /// <c>part</c>, <c>items-required</c>, <c>too-many-items</c>, <c>complete-statuses</c>, <c>bad-item</c> kèm <c>index</c> +
    /// <c>reason</c>) — cả phần không ghi gì.</item>
    /// <item>Đọc dần (app check đơn): <c>sync</c> nhận thêm <see cref="SellerShopSyncRequest.ObservedAgeMs"/> (tuổi của lúc đọc, mili giây; Hub tính observedAt = now() − tuổi; bỏ qua SP mất / gỡ cứng sau lúc đó, trả <c>skipped</c>; sai tuổi → 400 <c>observed-age</c>);
    /// <c>POST {shopId}/doc-dan-chot</c> body <see cref="SellerShopDocDanChotRequest"/> → <see cref="SellerShopDocDanChotResponse"/>: lệnh CHỐT riêng, đánh mất theo DANH SÁCH id đích danh
    /// và ghi <c>last_sync_at = asOf</c> (asOf = now() − <see cref="SellerShopDocDanChotRequest.AsOfAgeMs"/>), một transaction (dọn luôn các lượt <c>sync</c> bỏ dở quá 2 ngày của shop), khoá dòng shop (<c>SELECT … FOR UPDATE</c>); 404 <c>shop-unknown</c>, 409 <c>hub-newer</c> (kèm <c>lastSyncAt</c>), 400 <c>sync-id</c> /
    /// <c>as-of</c> / <c>gone-ids</c> / <c>too-many-gone-ids</c> / <c>complete-statuses</c> — xem <see cref="SellerShopDocDanChotErrors"/>.</item>
    /// <item><c>GET {shopId}/products?status=&amp;includeGone=&amp;afterItemId=&amp;limit=</c> → <see cref="SellerShopProductsPage"/>.</item>
    /// <item><c>POST {shopId}/by-sku</c> body <see cref="SellerShopBySkuRequest"/> → <see cref="SellerShopBySkuResponse"/>: SP khớp SKU
    /// (trim, không phân biệt hoa thường), KỂ CẢ SP đã mất (quá trần → 400 <c>too-many-skus</c>).</item>
    /// <item>GĐ15 — <c>PUT {shopId}/orders-shop</c> body <see cref="SellerShopOrdersShopRequest"/> → <see cref="SellerShopOrdersShopResponse"/>:
    /// ghép shop này với shop bên app check đơn (bảng <c>shops</c> của Hub); <c>ordersShopId</c> null = bỏ ghép; id không có trong
    /// <c>shops</c> → 400 <c>orders-shop-not-found</c>; shop chưa từng đồng bộ → 404 <c>shop-not-found</c>.</item>
    /// <item>GĐ15 — <c>GET {shopId}/sales?days=N</c> → <see cref="SellerShopSalesResponse"/>: "bán gần nhất" + số đơn của từng SP CHƯA MẤT, tính
    /// từ đơn (không huỷ) của shop check đơn đã ghép, khớp theo SKU; kèm mốc đơn đầu / cuối, lần gần nhất Hub nhận đơn, khoảng trống đơn dài
    /// nhất và tỉ lệ khớp đơn ↔ SP trong cửa sổ N ngày (<c>days</c> 1..<see cref="SellerShopLimits.MaxSalesWindowDays"/>, sai → 400 <c>days</c>;
    /// bỏ qua thì không tính khoảng trống / tỉ lệ khớp); kèm username shop check đơn + các shop bán khác cùng ghép với nó. Chưa ghép → 409 <c>orders-shop-not-linked</c>; shop không có → 404.</item>
    /// <item>GĐ15 đợt 2 — yêu cầu xoá SP đang hoạt động (app tạo → extension xoá trên Seller Centre → báo kết quả), tối đa MỘT yêu cầu
    /// <c>pending</c> mỗi shop (tạo mới thì yêu cầu <c>pending</c> cũ thành <c>cancelled</c>; <c>unconfirmed</c> không tính là pending). Luật "còn đủ điều kiện xoá"
    /// (Hub tính lại bằng <c>sales</c> với <c>Days</c> của yêu cầu, ở thời điểm gọi): <see cref="SellerShopDeleteReasons"/>. Hub còn TỰ CHẶN khi dữ liệu đơn xấu
    /// (<see cref="SellerShopDeleteWarningKinds"/>; MỌI cảnh báo đều chặn, không có ngoại lệ): 409 <c>sales-data-warning</c> body <c>{error, warnings:[{kind, text}]}</c>.
    /// Yêu cầu <c>pending</c> tạo quá <see cref="SellerShopLimits.DeleteRequestTtlHours"/> giờ tự thành <c>cancelled</c> (message "hết hạn sau 24 giờ").
    /// Đợt 2b: <c>mode</c> = <see cref="SellerShopDeleteModes"/> (<c>unsold</c> mặc định / <c>manual</c> = xoá thủ công không qua lọc: không cần ghép shop, không đọc sales, không cảnh báo dữ liệu, không kiểm Days;
    /// mode lạ → 400 <c>mode</c>); <see cref="SellerShopDeleteRequestInfo"/> và <see cref="SellerShopDeletePending"/> trả thêm <c>mode</c>.
    /// <c>POST {shopId}/delete-requests</c> body <see cref="SellerShopDeleteCreateRequest"/> → <see cref="SellerShopDeleteRequestInfo"/>
    /// (lọc lại, chỉ lưu SP đủ điều kiện; 400 <c>items-required</c> / <c>too-many-items</c> / <c>days</c> / <c>item-id</c> / <c>duplicate-items</c> / <c>days-too-short</c> (Days &lt; <see cref="SellerShopLimits.MinDeleteDays"/>) /
    /// <c>items-not-in-shop</c>, 404 <c>shop-not-found</c>, 409 <c>orders-shop-not-linked</c> / <c>sales-data-warning</c> / <c>no-eligible-items</c>);
    /// <c>GET {shopId}/delete-requests/current</c> → <see cref="SellerShopDeleteRequestInfo"/> (yêu cầu mới nhất mọi trạng thái, RẺ: không lọc lại; 404 <c>no-delete-request</c>);
    /// <c>GET {shopId}/delete-requests/pending</c> → <see cref="SellerShopDeletePending"/> (lọc lại ngay lúc gọi; 404 <c>no-pending-delete-request</c>,
    /// 409 <c>days-too-short</c> (yêu cầu cũ có Days &lt; MinDeleteDays) / <c>orders-shop-not-linked</c> / <c>orders-shop-changed</c> (ghép đã đổi so với lúc tạo) / <c>sales-data-warning</c>, các 409 này KHÔNG trả <c>Items</c>);
    /// <c>GET {shopId}/delete-requests/unconfirmed</c> → <see cref="SellerShopDeleteUnconfirmed"/> (yêu cầu <c>unconfirmed</c> gần nhất + id đã gửi lệnh xoá; 404 <c>no-unconfirmed-delete-request</c>);
    /// <c>POST {shopId}/delete-requests</c> với <c>mergeWithPending=true</c>: gộp phần SP MỚI với phần CÒN LẠI (chưa có kết quả) của yêu cầu pending đang chờ thành yêu cầu mới (cũ → <c>cancelled</c> "đã gộp vào #N"); <c>confirmedCount</c> = tổng của tập gộp.
    /// <c>POST {shopId}/delete-requests/{id}/progress</c> body <see cref="SellerShopDeleteProgressRequest"/> → <see cref="SellerShopDeleteProgressResponse"/> (check đơn báo từng lô; yêu cầu vẫn <c>pending</c> tới khi mọi SP có kết quả; 409 khi bên khác giữ chỗ / không còn pending).
    /// <c>POST {shopId}/delete-requests/{id}/result</c> body <see cref="SellerShopDeleteResultRequest"/> → <see cref="SellerShopDeleteResultResponse"/>
    /// (<c>verified=true</c>: gỡ hẳn dòng SP đã xoá, → <c>done</c>; <c>verified=false</c>: chỉ ghi <c>attempted</c>, → <c>unconfirmed</c>, không gỡ dòng; gửi lại vô hại;
    /// 404 <c>delete-request-not-found</c>, 400 <c>ids-overlap</c> / <c>too-many-items</c>);
    /// <c>DELETE {shopId}/delete-requests/{id}</c> → <see cref="SellerShopDeleteRequestInfo"/> (huỷ yêu cầu <c>pending</c>; 404 <c>delete-request-not-found</c>,
    /// 409 <c>delete-request-not-pending</c>).</item>
    /// </list>
    /// Client: <c>HubClient.SyncSellerShopAsync</c> / <c>GetSellerShopsAsync</c> / <c>GetSellerShopProductsAsync</c> /
    /// <c>GetSellerShopBySkuAsync</c> / <c>SetSellerShopOrdersShopAsync</c> / <c>GetSellerShopSalesAsync</c> /
    /// <c>GetSellerShopOrdersShopsAsync</c> / <c>CreateSellerShopDeleteRequestAsync</c> / <c>GetSellerShopDeleteCurrentAsync</c> /
    /// <c>CancelSellerShopDeleteRequestAsync</c> (workspace); đọc dần (app check đơn, suite): <c>HubClient.ChotDocDanSellerShopAsync</c> + <c>SyncSellerShopAsync</c> (kèm <c>observedAt</c>);
    /// extension <c>workspace/extensions/shopee-seller-sync</c>.</summary>
    public const string SellerShops = "/api/seller-shops";

    /// <summary>GET → <see cref="SellerShopOrdersShopListResponse"/>: các shop bên app check đơn (id, tên, username của bảng <c>shops</c> trên
    /// Hub) để app Product Man cho user ghép (<see cref="SellerShops"/>/{shopId}/orders-shop). Route mới thay vì dùng <see cref="Shops"/>
    /// (đã đánh dấu legacy, đang soak để gỡ). Auth Client.</summary>
    public const string SellerShopOrdersShops = "/api/seller-shops/orders-shops";

    // ── Cấu hình BigSeller (client → hub upsert) ──
    /// <summary>Client đẩy (upsert) acc/shop BigSeller của máy mình lên hub — client giờ là nguồn phát sinh
    /// acc/shop; hub gộp KHÔNG XÓA (kẻo lượt pull mirror-xoá acc client vừa thêm).</summary>
    public const string BigSellerUpsert = "/bigseller/upsert";

    /// <summary>POST = client NHỜ hub đăng nhập lại 1 acc BigSeller (gặp verify code / mất phiên) — hub tự login
    /// (captcha AI + tự đọc mã OTP từ hòm thư) rồi ghi cookie vào kho, client kéo về. GET <c>?accountId=</c> = đọc
    /// trạng thái phiên login đó. Như <see cref="BigSellerUpsert"/>, CỐ Ý nằm ngoài tiền tố <c>config/</c> nên
    /// không dính chặn <c>AllowClientConfigPush</c>. Mật khẩu KHÔNG đi qua dây — client chỉ gửi AccountId.</summary>
    public const string BigSellerRelogin = "/bigseller/relogin";

    // ── Cấu hình DÙNG CHUNG của module Đơn hàng (khối GSheet) ──
    /// <summary>GET = client kéo cấu hình GSheet dùng chung về; POST = client đẩy bản vừa sửa ở Cài đặt lên.
    /// CỐ Ý đặt NGOÀI tiền tố <c>config/</c> (đường file) để không dính chặn <c>AllowClientConfigPush</c> —
    /// đây là đường hợp lệ để client góp cấu hình, như <see cref="BigSellerUpsert"/>.</summary>
    public const string OrdersConfig = "/orders-config";

    // ── Gương danh bạ tài khoản Đơn hàng + lệnh hub → suất đơn hàng ──
    /// <summary>Client đẩy GƯƠNG danh bạ tài khoản Đơn hàng của máy mình (login + shop con + trạng thái phiên +
    /// 3 ô đăng nhập từ 11/08/2026; KHÔNG cookie). Hub thay TOÀN BỘ danh bạ của đúng máy đó — trừ 3 ô đăng nhập,
    /// nơi ô rỗng không xoá giá trị đang giữ. Như <see cref="BigSellerUpsert"/>, CỐ Ý nằm ngoài tiền tố
    /// <c>config/</c> nên không dính chặn <c>AllowClientConfigPush</c>.</summary>
    public const string OrdersAccounts = "/orders/accounts";

    /// <summary>GET: máy MỚI kéo DANH BẠ sub-acc Đơn hàng GỘP TỪ MỌI MÁY (login + shop con + 3 ô đăng nhập;
    /// KHÔNG cookie). Máy mới tạo sẵn bản ghi tài khoản dùng được ngay; ô nào chưa máy nào nhập thì về rỗng và
    /// người dùng tự nhập. CỐ Ý nằm ngoài tiền tố <c>config/</c> nên không dính chặn
    /// <c>AllowClientConfigPush</c>.</summary>
    public const string OrdersAccountsDirectory = "/orders/accounts/directory";

    /// <summary>Client báo kết quả thực thi một lệnh hub giao (lệnh ĐI trong phản hồi heartbeat, không có route
    /// riêng để lấy).</summary>
    public const string OrdersCommandsAck = "/orders/commands/ack";

    /// <summary>HỒ SƠ KM của Shop dùng chung (khoá <c>login</c>). <c>GET</c> = kéo TOÀN BỘ hồ sơ về;
    /// <c>POST</c> = đẩy một lô hồ sơ của máy mình lên, hub GỘP từng dòng theo <c>KmHoSoGop</c> (không thay trọn
    /// bảng). Như <see cref="OrdersAccounts"/>, CỐ Ý nằm ngoài tiền tố <c>config/</c> nên không dính chặn
    /// <c>AllowClientConfigPush</c> — đây là đường hợp lệ để client góp dữ liệu của chính nó.</summary>
    public const string KmProfiles = "/orders/km";

    /// <summary>POST: máy sắp chạy lượt KM xin KHUNG cho một tài khoản. Hub tra ai đang giữ khoá
    /// <c>orders:&lt;login&gt;</c>; máy khác giữ ⇒ hub tự tạo lệnh Dừng cho máy đó và ghi sổ để còn trả lại.
    /// CỐ Ý để hub quyết: client không được tuỳ ý ra lệnh cho client khác.</summary>
    public const string KmXinKhung = "/orders/km/xin-khung";

    /// <summary>POST: lượt KM xong (hoặc lỗi/huỷ) ⇒ hub ra lệnh Chạy lại cho đúng các máy đã bị dừng vì lượt
    /// này. Máy chủ trì chết giữa chừng thì lượt quét quá hạn của hub lo thay.</summary>
    public const string KmTraKhung = "/orders/km/tra-khung";

    // ── Nghiệp vụ đơn hàng ── (prefix /api BẮT BUỘC: tránh AmbiguousMatchException với trang Blazor /shops, /orders)
    public const string Shops = "/api/shops";
    public const string Orders = "/api/orders";
    public const string OrdersStats = "/api/orders/stats";
    public const string OrdersPush = "/api/orders/push";
    /// <summary>POST — app check đơn báo số SP đang đăng / hạn mức của MỘT shop (<see cref="OrdersShopProductCountRequest"/>). Cùng khoá shop + cùng quyền "Client" như <see cref="OrdersPush"/>.</summary>
    public const string OrdersShopProductCount = "/api/orders/shop-product-count";
    /// <summary>POST — app check đơn báo vừa GHÉ một shop (<see cref="OrdersShopVisitRequest"/>): nguồn của cờ "shop đang trong vòng check đơn" (<see cref="SellerShopOrdersShop.LastVisitAt"/>). Quyền "Client".</summary>
    public const string OrdersShopVisit = "/api/orders/shop-visit";
    /// <summary>Client đẩy file phiếu PDF (base64, lô ≤5) của các đơn ĐÃ lên hub → hub lưu đĩa + đặt slip_at.</summary>
    public const string OrdersSlip = "/api/orders/slip";
    /// <summary>Client báo sự kiện lỗi app (vd. không đặt được địa chỉ) → Hub quyết định gửi webhook lỗi app.</summary>
    public const string OrdersAppAlert = "/api/orders/app-alert";
    /// <summary>POST upsert / POST dismiss / GET ?accountLogin= — banner lỗi địa chỉ bền, khóa theo tài khoản+shop.</summary>
    public const string OrdersPickupAlerts = "/api/orders/pickup-alerts";
    public const string OrdersPickupAlertsUpsert = "/api/orders/pickup-alerts/upsert";
    public const string OrdersPickupAlertsDismiss = "/api/orders/pickup-alerts/dismiss";
    /// <summary>GET <c>?day=yyyy-MM-dd</c> → số đơn ĐÃ "chuẩn bị hàng" theo shop trong ngày đó, hub đếm THẲNG từ
    /// bảng đơn (mỗi đơn 1 dòng) nên là số CHUNG toàn hệ thống, không cộng trùng dù nhiều máy cùng chạy.</summary>
    public const string PrepareStats = "/prepare-stats";

    // ── File-sync ──
    public const string Manifest = "/manifest";

    /// <summary>Tiền tố endpoint file — nối tên đã encode: <c>HubRoutes.Files + EncodePath(name)</c>.</summary>
    public const string Files = "/files/";
}
