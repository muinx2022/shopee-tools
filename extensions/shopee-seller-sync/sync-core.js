/**
 * Shopee Seller Sync — phần THUẦN (không đụng DOM / chrome.*): gọi các API danh sách SP của Seller Centre qua hàm fetchJson truyền vào,
 * chuẩn hoá từng SP về dạng Hub nhận (SellerShopProductItem), dựng ẢNH CHỤP ĐẦY ĐỦ một lượt đồng bộ.
 *
 * Luật quan trọng nhất: lỗi mạng / HTTP / code != 0 / phân trang bất thường ở BẤT KỲ trang nào → cả lượt thất bại, KHÔNG có ảnh chụp
 * (gửi ảnh chụp thiếu thì Hub đánh dấu nhầm các SP không đọc tới là "không còn").
 *
 * Content script thường (không import được module) → đặt lên globalThis của world ISOLATED; test Node nạp file qua vm.
 */
(() => {
  if (globalThis.__shopeeSellerSyncCore) return;

  const ORIGIN = "https://banhang.shopee.vn";
  const API = Object.freeze({
    shopInfo: "/api/selleraccount/shop_info/",
    live: "/api/v3/opt/mpsku/list/v2/search_product_list",
    draft: "/api/v3/mpsku/list/v2/get_draft_product_list",
    // Danh sách TUỲ CHỌN "Vi phạm" + "Chờ duyệt bởi Shopee" (2026-12-11; URL user xác nhận bằng DevTools, cùng kiểu query SPC_CDS + page_number + page_size + list_type):
    // Đã tạm khoá + Đã xoá bởi Shopee = get_banned_product_list (list_type=banned / deleted); Hạn chế hiển thị = search_deboosted_product_list (list_type=deboosted); Chờ duyệt = get_reviewing_product_list (list_type=reviewing).
    banned: "/api/v3/mpsku/list/v2/get_banned_product_list",
    deboosted: "/api/v3/mpsku/list/v2/search_deboosted_product_list",
    reviewing: "/api/v3/mpsku/list/v2/get_reviewing_product_list",
    // API GHI của extension: xoá bản nháp theo lô (GĐ14) và xoá SP đang bán. KHÔNG còn gọi API hiển thị (publish_product): hiển thị bản nháp nay lái giao diện Seller Centre (xem DRAFT_UI).
    deleteDraft: "/api/tool/mass_product/delete_product/",
    // GĐ15 đợt 2: xoá SP ĐANG BÁN theo yêu cầu của app — chỉ đi qua cầu nối main world (makeBridgePostJson với path này), id chỉ từ yêu cầu của Hub.
    deleteLive: "/api/v3/product/delete_product/",
    // GĐ11b: ĐỌC thông tin một SP (parent_sku + video_list) — để biết SP đã có video chưa và SKU trên trang đúng kế hoạch.
    getProductInfo: "/api/v3/product/get_product_info",
    // Lập kế hoạch gắn video: danh sách SP "Cần cải thiện" (trang portal/product/list/live/need_optimized). Mỗi SP có content_quality.task_list[];
    // mục id 25 name "video_include": finished false = chưa có video, true = đã có. SP đang bán vắng mặt = đã có video.
    needOptimized: "/api/v3/opt/mpsku/list/v2/search_need_optimized_product_list",
    // ĐỌC hạn mức đăng bán của shop: data.current_published (đang dùng suất) + data.publish_limit (giới hạn; chỉ tin khi số ≥ 50).
    productCountLimit: "/api/v3/opt/mpsku/list/get_product_count_limit",
  });
  /** Query phụ của API xoá SP đang bán (đứng trước SPC_CDS như request thật của Seller Centre). */
  const DELETE_LIVE_QUERY = "version=3.1.0";
  const STATUS = Object.freeze({ live: "live", draft: "draft", violation: "violation", reviewing: "reviewing" });
  /** Các danh sách TUỲ CHỌN đọc thêm sau live + draft. `type` = loại con vi phạm gửi Hub (violationType); `listType` = tham số list_type (null = không gửi). */
  const EXTRA_LISTS = Object.freeze([
    Object.freeze({ key: "banned", label: "vi phạm / đã tạm khoá", path: API.banned, listType: "banned", status: STATUS.violation, type: "banned" }),
    Object.freeze({ key: "deboosted", label: "vi phạm / hạn chế hiển thị", path: API.deboosted, listType: "deboosted", status: STATUS.violation, type: "deboosted" }),
    Object.freeze({ key: "deleted", label: "vi phạm / đã xoá bởi Shopee", path: API.banned, listType: "deleted", status: STATUS.violation, type: "deleted" }),
    Object.freeze({ key: "reviewing", label: "chờ duyệt", path: API.reviewing, listType: "reviewing", status: STATUS.reviewing, type: null }),
  ]);
  /** Định danh tin nhắn giữa content script (isolated) và page-bridge.js (main world) — phải khớp hằng cùng tên trong page-bridge.js (có test). */
  const BRIDGE_TAG = "shopee-seller-sync/bridge/v1";
  const BRIDGE_TIMEOUT_MS = 65_000;       // content chờ trả lời; page-bridge tự huỷ fetch ở 60 giây
  const BRIDGE_PING_TIMEOUT_MS = 3_000;   // bắt tay cầu nối trước lô 1: không có pong trong chừng này thì coi như page-bridge.js chưa nạp
  const BRIDGE_MISSING_MSG = "Cầu nối trong trang chưa nạp — F5 tab Seller Centre rồi chạy lại";
  const RATE_LIMIT_MSG = "Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút rồi chạy lại phần còn lại";
  const FORBIDDEN_MSG = "Shopee chặn lệnh (403) — thử F5 tab Seller Centre rồi chạy lại";
  const LIMITS = Object.freeze({
    maxPages: 400,            // trần số trang mỗi danh sách (48 SP/trang → ~19.000 SP)
    pageSizes: [48, 12],      // live: thử 48, Shopee từ chối thì 12
    draftPageSizes: [48, 20], // bản nháp: thử 48, từ chối thì 20 (cỡ trang của chính Seller Centre)
    extraPageSizes: [48, 12], // vi phạm / chờ duyệt: thử 48, từ chối (code != 0) thì 12 (cỡ trang của chính Seller Centre) — như bản nháp
    delayMinMs: 300,
    delayMaxMs: 800,
    draftDelayMinMs: 2000,    // nghỉ giữa hai TRANG bản nháp: danh sách Shopee siết nhất (shop 266 nháp bị 429 ở trang 4 khi nghỉ 0,3–0,8 giây) — chậm hơn live / vi phạm / chờ duyệt
    draftDelayMaxMs: 4000,
    syncRateLimitWaitsMs: Object.freeze([30_000, 60_000, 120_000]),   // ĐỒNG BỘ: một lần ĐỌC danh sách gặp HTTP 429 thì chờ chừng này rồi đọc lại CÙNG URL (tối đa 3 lần), hết lượt mới ném RATE_LIMIT_MSG; chỉ phía đọc của đồng bộ (xoá / hiển thị / gắn video không dùng)
    shopInfoSettleWaitsMs: Object.freeze([1_500, 3_000, 4_500]),      // Mở tab shop từ Subaccount (/portal/shop → Chi tiết): SPA có thể trả HTTP 403 ở shop_info trong vài giây đầu khi chưa hoàn tất bắt tay cnsc_shop_id / đổi SPC_CDS
    maxText: 500,             // khớp SellerShopLimits.MaxTextLength của Hub
    maxSku: 200,              // khớp SellerShopLimits.MaxSkuLength
    maxVariationsJson: 64 * 1024,
    maxBadRatio: 0.05,        // quá max(5 SP, 5%) thiếu KHOÁ SKU / không đọc được id → không chốt (có thể Shopee đổi tên trường)
    maxBadMin: 5,
    deleteBatch: 20,          // GĐ14: số id mỗi lô xoá (bản nháp / SP đang bán)
    deleteDelayMinMs: 1000,   // nghỉ ngẫu nhiên giữa các lô xoá (chỉ xoá; hiển thị dùng publishDelay* bên dưới)
    deleteDelayMaxMs: 2000,
    publishDelayMinMs: 5000,  // nghỉ ngẫu nhiên giữa các vòng hiển thị bằng giao diện (5–10 giây)
    publishDelayMaxMs: 10000,
    maxLiveDelete: 1000,      // GĐ15 đợt 2: trần số SP một yêu cầu xoá SP đang bán (khớp SellerShopLimits.MaxDeleteItems của Hub) — Hub trả nhiều hơn thì từ chối
    settleTries: 2,           // xoá SP đang bán: đọc lại xác nhận mà còn id đã gửi vẫn hiện → chờ rồi đọc lại tối đa chừng này lần (Shopee cập nhật danh sách chậm)
    settleMs: 3000,
    previewNames: 5,          // số tên bản nháp hiện cho user trước khi xoá / số SKU bị bỏ qua hiện khi hiển thị
  });

  class SyncError extends Error {}
  /** Đường dẫn API (CHỈ path, KHÔNG query — query mang SPC_CDS và id) của một URL Seller Centre; không đọc được ⇒ "". */
  const apiPathOf = (url) => {
    const s = String(url ?? "");
    if (!s) return "";
    try { return new URL(s, ORIGIN).pathname; } catch (_) { return s.startsWith("/") ? s.split(/[?#]/)[0] : ""; }
  };
  /** Gắn path của lệnh bị Shopee từ chối vào Error (thuộc tính `apiPath`) — KHÔNG đổi `message` (nhiều chỗ so sánh nguyên văn với RATE_LIMIT_MSG / "HTTP 403"). Trả chính lỗi đó. */
  const tagApiPath = (err, url) => {
    const p = apiPathOf(url);
    if (p && err instanceof Error) err.apiPath = p;
    return err;
  };
  /** Câu mô tả lỗi cho CHỮ HIỆN RA: message + " [lệnh: /api/…]" nếu lỗi mang `apiPath`. Chỉ dùng khi ghép câu cuối cho người dùng, không dùng để so sánh. */
  const describeErr = (e) => {
    const m = String(e?.message || e);
    const p = typeof e?.apiPath === "string" ? e.apiPath : "";
    return p && !m.includes(p) ? `${m} [lệnh: ${p}]` : m;
  };
  /** Đọc thiếu so với total (thường do thứ tự trang bị xáo khi SP mới chen lên đầu) — cả lượt được thử lại MỘT lần. */
  class ShortReadError extends SyncError {}
  /** Số user gõ không khớp số bản nháp — chưa xoá gì, kế hoạch còn nguyên để gõ lại. */
  class ConfirmMismatchError extends SyncError {}
  /** Lớp chặn trước POST (vd id ngoài danh sách được phép) từ chối lô: CHƯA gửi gì — engine không tính lô đó là đã gửi. */
  class GuardBlockedError extends SyncError {}

  /** Query chung của các API Seller Centre: SPC_CDS lấy từ cookie (chỉ đưa vào URL gọi chính Shopee). */
  const cdsQuery = (cds) => `SPC_CDS=${encodeURIComponent(cds)}&SPC_CDS_VER=2`;

  const isObj = (v) => v !== null && typeof v === "object" && !Array.isArray(v);

  /** Phản hồi API Shopee hợp lệ: object có code === 0 và data là object. Khác đi → ném SyncError kèm mô tả. */
  const checkOk = (json, what) => {
    if (!isObj(json)) throw new SyncError(`${what}: phản hồi không phải JSON object`);
    if (json.code !== 0) {
      throw new SyncError(`${what}: code=${JSON.stringify(json.code)}${json.message ? ` (${json.message})` : ""}`);
    }
    if (!isObj(json.data)) throw new SyncError(`${what}: thiếu data`);
    return json.data;
  };

  /** Số nguyên dương an toàn (số hoặc chuỗi chữ số) → Number; khác đi → null. */
  const toId = (v) => {
    const s = typeof v === "number" ? (Number.isInteger(v) ? String(v) : "") : typeof v === "string" ? v.trim() : "";
    if (!/^\d+$/.test(s)) return null;
    const n = Number(s);
    return n > 0 && Number.isSafeInteger(n) ? n : null;
  };

  /** Giá / tồn: số hoặc chuỗi số ("199000", "199000.00") → số nguyên (làm tròn); khác → null. */
  const toInt = (v) => {
    if (typeof v === "number" && Number.isFinite(v)) return Math.round(v);
    if (typeof v === "string" && /^\s*-?\d+(\.\d+)?\s*$/.test(v)) return Math.round(Number(v));
    return null;
  };

  /**
   * Mốc thời gian Shopee → chuỗi ISO, hoặc null. Nhận số / chuỗi chữ số: dưới 1e11 coi là GIÂY unix, lớn hơn là mili-giây; ngoài khoảng
   * 2000–2100 coi là không đọc được. Tên trường (create_time / modify_time…) là ĐOÁN — chưa thấy response thật có trường này.
   */
  const toTime = (v) => {
    const n = typeof v === "number" ? v : typeof v === "string" && /^\s*\d+\s*$/.test(v) ? Number(v) : NaN;
    if (!Number.isFinite(n) || n <= 0) return null;
    const ms = n < 1e11 ? n * 1000 : n;
    if (ms < Date.UTC(2000, 0, 1) || ms > Date.UTC(2100, 0, 1)) return null;
    return new Date(ms).toISOString();
  };

  const text = (v) => {
    if (typeof v !== "string") return null;
    const t = v.trim();
    if (!t) return null;
    return t.length > LIMITS.maxText ? t.slice(0, LIMITS.maxText) : t;
  };

  /** std_tier_variation_list → [{id, name, values:[{id, name, imageId}]}] (bỏ trường lạ). Không phải mảng → null. */
  const variations = (list) => {
    if (!Array.isArray(list)) return null;
    const out = list.filter(isObj).map((g) => ({
      id: toId(g.id) ?? 0,
      name: typeof g.custom_value === "string" ? g.custom_value : (typeof g.name === "string" ? g.name : null),
      values: Array.isArray(g.value_list) ? g.value_list.filter(isObj).map((v) => ({
        id: toId(v.id) ?? 0,
        name: typeof v.custom_value === "string" ? v.custom_value : (typeof v.name === "string" ? v.name : null),
        imageId: typeof v.image_id === "string" && v.image_id ? v.image_id : null,
      })) : [],
    }));
    return JSON.stringify(out).length > LIMITS.maxVariationsJson ? null : out;
  };

  /**
   * Một SP thô của Shopee → { item } (dạng Hub) hoặc { problem } (không đọc được — không gửi). Đọc PHÒNG THỦ: dạng `products` của
   * live_all chưa biết chắc (giả định giống bản nháp, có vài tên dự phòng). Thiếu id → không đọc được. Thiếu / quá dài SKU → vẫn gửi với
   * parentSku = null (noSku = true): bỏ SP đó khỏi ảnh chụp thì Hub sẽ đánh nhầm nó là "không còn".
   */
  const normalizeProduct = (raw, status) => {
    if (!isObj(raw)) return { problem: "không phải object" };
    const itemId = toId(raw.id ?? raw.item_id ?? raw.product_id);
    if (itemId === null) return { problem: "thiếu id" };
    let sku = typeof raw.parent_sku === "string" ? raw.parent_sku.trim() : (typeof raw.sku === "string" ? raw.sku.trim() : "");
    const skuTooLong = sku.length > LIMITS.maxSku;
    if (skuTooLong) sku = "";
    const price = isObj(raw.price_detail) ? raw.price_detail : isObj(raw.price_info) ? raw.price_info : {};
    const stock = isObj(raw.stock_detail) ? raw.stock_detail : {};
    const item = {
      itemId,
      name: text(raw.name ?? raw.item_name),
      parentSku: sku || null,
      status,
      priceMin: toInt(price.price_min ?? price.min_price),
      priceMax: toInt(price.price_max ?? price.max_price),
      stock: toInt(stock.total_seller_stock ?? stock.total_available_stock ?? raw.stock),
      coverImage: text(raw.cover_image ?? raw.image),
      variations: variations(raw.std_tier_variation_list),
      createdAt: toTime(raw.create_time ?? raw.ctime ?? raw.created_at ?? raw.create_at),
      modifiedAt: toTime(raw.modify_time ?? raw.mtime ?? raw.update_time ?? raw.modified_at ?? raw.update_at),
    };
    // noSku = SP thật không có SKU (ô rỗng — vẫn gửi). noSkuKey = object KHÔNG có khoá parent_sku / sku nào (có thể Shopee đổi tên trường SKU).
    const noSkuKey = !("parent_sku" in raw) && !("sku" in raw);
    return { item, noSku: !sku, noSkuKey, skuTooLong };
  };

  /** Bước đầu: shop_info → { shopId, name }. Lỗi / thiếu shop_id → SyncError (KHÔNG đồng bộ). */
  const readShopInfo = async (fetchJson, cds) => {
    const data = checkOk(await fetchJson(`${ORIGIN}${API.shopInfo}?${cdsQuery(cds)}`), "shop_info");
    const shopId = toId(data.shop_id);
    if (shopId === null) throw new SyncError("shop_info: thiếu shop_id");
    return { shopId, name: typeof data.name === "string" && data.name.trim() ? data.name.trim() : null };
  };

  /**
   * Đọc shop_info có chờ ổn định khi tab shop vừa mở từ Subaccount (/portal/shop → Chi tiết): trong vài giây đầu SPA chưa hoàn tất bắt tay
   * cnsc_shop_id / xoay SPC_CDS nên shop_info có thể trả HTTP 403 tạm thời. Gặp 403 ⇒ chờ LIMITS.shopInfoSettleWaitsMs[k], đọc lại SPC_CDS mới
   * (qua deps.getCds nếu có) rồi gọi lại shop_info; hết lượt vẫn 403 ⇒ ném nguyên lỗi gốc (giữ apiPath).
   */
  const readShopInfoSettled = async (deps, cancelErr = null) => {
    let curCds = deps.cds;
    const waits = deps.rateLimitRetry === false ? [] : LIMITS.shopInfoSettleWaitsMs;
    for (let k = 0; ; k++) {
      try {
        if (typeof curCds !== "string" || !curCds) throw new SyncError("không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại");
        const shop = await readShopInfo(deps.fetchJson, curCds);
        return { shop, cds: curCds };
      } catch (e) {
        const is403 = e instanceof Error && !(e instanceof SyncError) && (/^HTTP 403\b/.test(e.message) || e.message === FORBIDDEN_MSG);
        if (!is403 || k >= waits.length || typeof deps.sleep !== "function") throw e;
        const waitMs = waits[k];
        const text = `Tab shop đang hoàn tất chuyển quyền (shop_info 403) — chờ ${(waitMs / 1000).toFixed(1)} giây rồi đọc lại (lần ${k + 1}/${waits.length})…`;
        deps.log?.(text);
        try { deps.progress?.({ text }); } catch (_) { /* tiến độ là phụ */ }
        for (let left = waitMs; left > 0; left -= 500) {
          if (deps.cancelled?.()) throw cancelErr ?? new SyncError("đã huỷ trong lúc chờ tab shop ổn định");
          await deps.sleep(Math.min(500, left));
        }
        if (deps.cancelled?.()) throw cancelErr ?? new SyncError("đã huỷ trong lúc chờ tab shop ổn định");
        if (typeof deps.getCds === "function") {
          try {
            const fresh = await deps.getCds();
            if (typeof fresh === "string" && fresh) curCds = fresh;
          } catch (_) { /* giữ curCds hiện tại */ }
        }
      }
    }
  };

  const pause = async (sleep, random) =>
    sleep(LIMITS.delayMinMs + Math.floor(random() * (LIMITS.delayMaxMs - LIMITS.delayMinMs + 1)));
  /** Nghỉ giữa hai trang BẢN NHÁP (chậm hơn `pause`). */
  const pauseDraft = async (sleep, random) =>
    sleep(LIMITS.draftDelayMinMs + Math.floor(random() * (LIMITS.draftDelayMaxMs - LIMITS.draftDelayMinMs + 1)));

  /** Tên danh sách (cho câu tiến độ) của URL đang đọc: bản nháp kèm số trang, live, còn lại thì path. */
  const listLabelOf = (url) => {
    const u = String(url ?? "");
    const path = apiPathOf(u);
    if (path === API.draft) { const n = /[?&]page_number=(\d+)/.exec(u)?.[1]; return n ? `danh sách bản nháp trang ${n}` : "danh sách bản nháp"; }
    if (path === API.live) return "danh sách SP đang bán";
    return path || "Seller Centre";
  };

  /**
   * ĐỒNG BỘ — bọc fetchJson: gặp HTTP 429 (RATE_LIMIT_MSG) thì chờ LIMITS.syncRateLimitWaitsMs[k] rồi đọc lại ĐÚNG URL đó (các trang đã đọc được giữ nguyên, không đọc lại từ trang 1);
   * hết lượt vẫn 429 ⇒ ném lại chính lỗi 429 (mang apiPath) để app áp luật "429 liên tiếp". Lỗi khác ném ngay. Chờ theo từng giây: `deps.cancelled()` thì thôi ngay (SyncError), và mỗi lần chờ phát
   * `deps.progress({text})` (content.js nối vào render ⇒ app-drive syncStatus ⇒ gói sellerAppTienDo làm mới hạn im lặng của app).
   */
  const withSyncRateLimitRetry = (deps) => {
    const raw = deps.fetchJson;
    return async (url, ...rest) => {
      const waits = LIMITS.syncRateLimitWaitsMs;
      for (let k = 0; ; k++) {
        try {
          return await raw(url, ...rest);
        } catch (e) {
          if (e?.message !== RATE_LIMIT_MSG || k >= waits.length) throw e;
          const nhan = listLabelOf(url);
          const text = `Shopee giới hạn tần suất ở ${nhan} — chờ ${Math.round(waits[k] / 1000)} giây rồi đọc tiếp (lần ${k + 1}/${waits.length})`;
          deps.log?.(text);
          try { deps.progress?.({ text }); } catch (_) { /* tiến độ là phụ */ }
          for (let left = waits[k]; left > 0; left -= 1000) {
            if (deps.cancelled?.()) throw new SyncError("đã huỷ trong lúc chờ Shopee hết giới hạn tần suất");
            await deps.sleep(Math.min(1000, left));
          }
          if (deps.cancelled?.()) throw new SyncError("đã huỷ trong lúc chờ Shopee hết giới hạn tần suất");
          const tiep = `Đang đọc tiếp ${nhan}…`;   // hết chờ: bỏ câu "chờ N giây" cũ khỏi dòng tiến độ
          deps.log?.(tiep);
          try { deps.progress?.({ text: tiep }); } catch (_) { /* tiến độ là phụ */ }
        }
      }
    };
  };

  /** Trang đầu thử lần lượt các cỡ trang: code != 0 với cỡ lớn thì thử cỡ nhỏ hơn; mọi cỡ đều lỗi → ném lỗi của cỡ cuối. */
  const firstPage = async (fetchJson, makeUrl, sizes, what, log) => {
    let last;
    for (const size of sizes) {
      try {
        const data = checkOk(await fetchJson(makeUrl(size)), what);
        return { data, size };
      } catch (e) {
        if (!(e instanceof SyncError)) throw e;   // lỗi mạng / HTTP: không thử cỡ khác, dừng luôn
        last = e;
        log?.(`${what}: cỡ trang ${size} bị từ chối (${e.message})`);
      }
    }
    throw last;
  };

  /** page_info rút gọn (≤ 300 ký tự) để in vào lỗi / log — biết dạng thật Shopee trả. */
  const pageInfoText = (data) => {
    let t;
    try { t = JSON.stringify(data.page_info); } catch (_) { t = undefined; }
    t = t === undefined ? "(không có)" : t;
    return t.length > 300 ? `${t.slice(0, 300)}…` : t;
  };

  /** total = 0 (số hoặc chuỗi "0") trong page_info. */
  const totalIsZero = (data) => isObj(data.page_info) && (data.page_info.total === 0 || data.page_info.total === "0");

  /** data.products: mảng; null = shop không có SP. VẮNG khoá: chỉ hợp lệ khi page_info.total = 0 (Shopee bỏ khoá products khi shop không có SP —
   * đã gặp ở shop 0 SP live); còn lại (total > 0 hoặc không có total — Shopee đổi tên khoá?) / sai kiểu → lỗi kèm các khoá + page_info đang có,
   * không được coi là "0 SP" (chốt lượt rỗng là Hub đánh dấu mọi SP "không còn"). */
  const productsOf = (data, what) => {
    if (data.products === null) return [];
    if (data.products === undefined) {
      if (totalIsZero(data)) return [];
      throw new SyncError(`${what}: không thấy danh sách SP (data.products) — data có các khoá: ${Object.keys(data).join(", ") || "(rỗng)"}; ` +
        `page_info: ${pageInfoText(data)}`);
    }
    if (!Array.isArray(data.products)) throw new SyncError(`${what}: products không phải mảng`);
    return data.products;
  };

  const totalOf = (data) => {
    if (!isObj(data.page_info)) return null;
    const t = data.page_info.total;
    if (typeof t === "string" && /^\d+$/.test(t.trim())) return Number(t);
    return Number.isFinite(t) ? t : null;
  };

  /** Trang >= 2 khi tổng SP chia hết cỡ trang (48, 480...): Shopee bỏ khoá data.products và trả cursor rỗng.
   * Chỉ hợp lệ khi không có khoá products, không còn cursor, không chứa mảng nào dưới tên khoá khác, và biết total > 0
   * để checkComplete ngay sau đó chặn nếu đọc thiếu thật. */
  const isEmptyTailPage = (data, knownTotal) => {
    if (!isObj(data) || data.products !== undefined) return false;
    if (!isObj(data.page_info)) return false;
    const next = data.page_info.cursor;
    if (next !== "" && next !== null && next !== undefined) return false;
    if (Object.values(data).some(Array.isArray)) return false;
    const pageTotal = totalOf(data);
    const effTotal = pageTotal !== null && (knownTotal === null || pageTotal > knownTotal) ? pageTotal : knownTotal;
    return effTotal !== null && effTotal > 0;
  };

  /** Tab "Đang hoạt động" (live_all), phân trang theo data.page_info.cursor (rỗng = hết). Trả { products, total }. Trang rỗng mà total > 0
   * hoặc còn cursor → lỗi (không coi là hết). */
  const collectLive = async ({ fetchJson, cds, sleep, random = Math.random, log, maxPages = LIMITS.maxPages }) => {
    const base = (size) => `${ORIGIN}${API.live}?${cdsQuery(cds)}&page_size=${size}&list_type=live_all&request_attribute=` +
      "&operation_sort_by=recommend_v2&need_ads=true";
    const first = await firstPage(fetchJson, base, LIMITS.pageSizes, "live_all trang 1", log);
    log?.(`live_all trang 1 page_info: ${pageInfoText(first.data)}`);   // giữ log này: biết dạng thật Shopee trả
    const all = [...productsOf(first.data, "live_all trang 1")];
    let total = totalOf(first.data);
    let cursor = isObj(first.data.page_info) ? first.data.page_info.cursor : "";
    if (all.length === 0 && ((total ?? 0) > 0 || (typeof cursor === "string" && cursor !== ""))) {
      throw new SyncError(`live_all trang 1: không có SP nào dù total=${total ?? "?"}, cursor=${JSON.stringify(cursor ?? "")} — dừng, không gửi`);
    }
    const seen = new Set();
    let page = 1;
    while (typeof cursor === "string" && cursor !== "") {
      if (seen.has(cursor)) throw new SyncError(`live_all: con trỏ trang lặp lại (${cursor}) — dừng`);
      seen.add(cursor);
      if (++page > maxPages) throw new SyncError(`live_all: quá ${maxPages} trang — dừng, không gửi`);
      await pause(sleep, random);
      const what = `live_all trang ${page}`;
      const json = await fetchJson(`${base(first.size)}&cursor=${encodeURIComponent(cursor)}`);
      if (isObj(json) && json.code === 0 && !isObj(json.data) && total !== null && total > 0 && distinctIds(all) >= total) {
        log?.(`${what}: Shopee trả không có data, đã đủ ${distinctIds(all)}/${total} SP — coi là hết trang`);
        break;
      }
      const data = checkOk(json, what);
      const pageTotal = totalOf(data);
      if (pageTotal !== null && (total === null || pageTotal > total)) total = pageTotal;
      let products;
      if (isEmptyTailPage(data, total)) {
        log?.(`${what}: Shopee bỏ khoá products ở trang đuôi (đã đọc ${distinctIds(all)}/${total} SP) — coi là hết trang`);
        products = [];
      } else {
        products = productsOf(data, what);
      }
      all.push(...products);
      const next = isObj(data.page_info) ? data.page_info.cursor : "";
      if (products.length === 0 && typeof next === "string" && next !== "") {
        throw new SyncError(`${what}: trang rỗng mà vẫn còn cursor — dừng, không gửi`);
      }
      cursor = products.length === 0 ? "" : next;
    }
    return { products: all, total };
  };

  /** Tab "Bản nháp", phân trang theo page_number: đọc tới khi gặp trang NGẮN hơn cỡ trang (không dừng sớm theo total — SP mới chen lên đầu
   * làm trang sau lặp lại SP cũ). Trả { products, total }. */
  const collectDrafts = async ({ fetchJson, cds, sleep, random = Math.random, log, maxPages = LIMITS.maxPages }) => {
    const url = (size, n) => `${ORIGIN}${API.draft}?${cdsQuery(cds)}&page_number=${n}&page_size=${size}&qc_status=all`;
    const first = await firstPage(fetchJson, (size) => url(size, 1), LIMITS.draftPageSizes, "bản nháp trang 1", log);
    log?.(`bản nháp trang 1 page_info: ${pageInfoText(first.data)}`);
    const all = [...productsOf(first.data, "bản nháp trang 1")];
    let total = totalOf(first.data);
    if (all.length === 0 && (total ?? 0) > 0) throw new SyncError(`bản nháp trang 1: không có SP nào dù total=${total} — dừng, không gửi`);
    // Shopee có thể tự giảm page_size (xin 48, trả 20/trang): trang đầu ngắn mà total còn nhiều → cỡ trang thật = số SP của trang đầu.
    let pageSize = first.size;
    if (all.length > 0 && all.length < first.size && (total === null || total > all.length)) pageSize = all.length;
    let page = 1;
    let last = all.length;
    while (last > 0 && last >= pageSize) {
      if (++page > maxPages) throw new SyncError(`bản nháp: quá ${maxPages} trang — dừng, không gửi`);
      await pauseDraft(sleep, random);
      const what = `bản nháp trang ${page}`;
      const json = await fetchJson(url(first.size, page));
      // Số bản nháp chia hết cỡ trang: trang kế (quá cuối) Shopee trả code 0 mà không có data. Chỉ coi là hết khi đã đọc đủ total SP khác nhau.
      if (isObj(json) && json.code === 0 && !isObj(json.data) && total !== null && total > 0 && distinctIds(all) >= total) {
        log?.(`${what}: Shopee trả không có data, đã đủ ${distinctIds(all)}/${total} SP — coi là hết trang`);
        break;
      }
      let data;
      try { data = checkOk(json, what); } catch (e) {
        if (e instanceof SyncError && e.message === `${what}: thiếu data`) throw new SyncError(`${e.message} (phản hồi: ${trunc(json, 200)})`);
        throw e;
      }
      const pageTotal = totalOf(data);
      if (pageTotal !== null && (total === null || pageTotal > total)) total = pageTotal;
      let products;
      if (isEmptyTailPage(data, total)) {
        log?.(`${what}: Shopee bỏ khoá products ở trang đuôi (đã đọc ${distinctIds(all)}/${total} SP) — coi là hết trang`);
        products = [];
      } else {
        products = productsOf(data, what);
      }
      all.push(...products);
      last = products.length;
    }
    return { products: all, total };
  };

  const rawId = (p) => (isObj(p) ? toId(p.id ?? p.item_id ?? p.product_id) : null);

  /** Số SP KHÁC NHAU đọc được id trong danh sách thô (trang xáo / lặp thì số dòng thô lớn hơn số SP thật). Dòng không đọc được id KHÔNG
   * tính — không được dùng để bù cho đủ total. */
  const distinctIds = (products, idFn = rawId) => new Set(products.map(idFn).filter((id) => id !== null)).size;

  /** Đọc đủ chưa: total > 0 mà không có SP hợp lệ nào → lỗi (không thử lại); số itemId khác nhau &lt; total → ShortReadError (thử lại cả lượt
   * một lần). */
  const checkComplete = (what, list, idFn = rawId) => {
    const n = distinctIds(list.products, idFn);
    if (list.total !== null && list.total > 0 && n === 0) {
      throw new SyncError(`${what}: Shopee báo ${list.total} SP nhưng không đọc được id của SP nào — dừng, không gửi`);
    }
    if (list.total !== null && n < list.total) {
      throw new ShortReadError(`${what}: chỉ đọc được ${n}/${list.total} SP khác nhau — dừng, không gửi`);
    }
  };

  /** Dòng không đọc được id: quá max(5, 5%) tổng số dòng đọc về, hoặc có mà không SP nào hợp lệ → lỗi kèm khoá của dòng
   * hỏng đầu tiên (có thể Shopee đổi tên trường id) — KHÔNG chốt ảnh chụp (chốt 0 SP là Hub đánh dấu cả shop "Không còn"). */
  /** Ngưỡng "đổi tên trường": max(5, 5% tổng) — shop nhỏ có vài SP lạ không bị chặn oan, shop lớn mất cả khoá thì chặn. */
  const badLimit = (total) => Math.max(LIMITS.maxBadMin, total * LIMITS.maxBadRatio);

  const checkReadableIds = (rows, idFn = rawId) => {
    const bad = rows.filter((p) => idFn(p) === null);
    if (bad.length === 0) return;
    const valid = rows.length - bad.length;
    if (valid === 0 || bad.length > badLimit(rows.length)) {
      const first = bad[0];
      throw new SyncError(`${bad.length}/${rows.length} dòng không đọc được id SP — có thể Shopee đã đổi tên trường id; không chốt lượt ` +
        `(khoá dòng hỏng đầu tiên: ${isObj(first) ? Object.keys(first).join(", ") || "(rỗng)" : typeof first})`);
    }
  };

  /** Mọi khoá có trong các SP thô (log để biết dạng thật của live_all). */
  const keysOf = (products) => [...new Set(products.filter(isObj).flatMap((p) => Object.keys(p)))].sort();


  // ══ Danh sách TUỲ CHỌN: Vi phạm (banned / deboosted / deleted) + Chờ duyệt ═══════════════════════════════════════════════════════════════════════════════
  // Chưa có mẫu JSON thật ⇒ đọc PHÒNG THỦ (dò mảng SP + tổng), ghi TÊN khoá (không bao giờ giá trị) của trang đầu vào log. Lỗi / 4xx / dạng lạ ⇒ BỎ danh sách đó (cảnh báo), đồng bộ live + bản nháp vẫn chạy
  // như cũ; riêng HTTP 429 vẫn ném (luật hiện có). Danh sách bỏ thì trạng thái của nó KHÔNG vào completeStatuses ⇒ Hub không đánh "không còn" SP của nó.

  const PRODUCT_ARRAY_KEYS = ["products", "list", "product_list", "item_list", "items", "banned_product_list", "deboosted_product_list", "reviewing_product_list", "violation_list"];
  // KHÔNG có "count": khoá chung chung dễ là số khác (số trang / số dòng của trang) — tổng giả làm "đọc đủ" nên Hub đánh nhầm "không còn".
  const TOTAL_KEYS = ["total", "total_count", "total_num"];

  /** Tìm mảng SP trong data: các tên khoá quen thuộc trước, rồi mảng object đầu tiên bất kỳ. Trả { rows, key } hoặc null (không thấy mảng nào). */
  const locateRows = (data) => {
    for (const k of PRODUCT_ARRAY_KEYS) if (Array.isArray(data[k])) return { rows: data[k], key: k };
    // Mảng dự phòng (tên khoá lạ): phải KHÔNG rỗng và PHẦN LỚN phần tử đọc được id (mảng rỗng / mảng không phải SP không được nhận nhầm là "danh sách rỗng").
    for (const [k, v] of Object.entries(data)) {
      if (!Array.isArray(v) || v.length === 0 || !v.every(isObj)) continue;
      const withId = v.filter((r) => rawId(flattenRow(r)) !== null).length;
      if (withId * 2 > v.length) return { rows: v, key: k };
    }
    return null;
  };
  /** Tổng số: page_info.total (…) rồi data.total (…); không thấy → null. */
  const locateTotal = (data) => {
    const num = (t) => (typeof t === "string" && /^\d+$/.test(t.trim()) ? Number(t) : Number.isFinite(t) && t >= 0 ? t : null);
    for (const src of [isObj(data.page_info) ? data.page_info : null, data]) {
      if (!src) continue;
      for (const k of TOTAL_KEYS) { const n = num(src[k]); if (n !== null) return n; }
    }
    return null;
  };
  /** Dòng SP có thể bọc SP thật trong một object con (product / item…): không đọc được id ở ngoài mà trong con có thì trộn con lên (con thắng). */
  const flattenRow = (raw) => {
    if (!isObj(raw) || rawId(raw) !== null) return raw;
    for (const k of ["product", "item", "product_info", "item_info", "main_product", "product_detail"]) {
      if (isObj(raw[k]) && rawId(raw[k]) !== null) return { ...raw, ...raw[k] };
    }
    return raw;
  };
  const REASON_KEY = /reason|violation|banned/i;
  const REASON_TEXT_KEYS = ["reason", "reason_text", "name", "title", "desc", "description", "message", "text", "content"];
  /** Chuỗi lý do từ một giá trị: chuỗi / mảng chuỗi / object có khoá chữ quen thuộc / mảng object. Rỗng → null. */
  const reasonText = (v, depth = 0) => {
    if (typeof v === "string") return v.trim() || null;
    if (depth >= 2) return null;
    if (Array.isArray(v)) { const parts = v.map((x) => reasonText(x, depth + 1)).filter(Boolean); return parts.length ? [...new Set(parts)].join("; ") : null; }
    if (isObj(v)) {
      for (const k of REASON_TEXT_KEYS) { const t = reasonText(v[k], depth + 1); if (t) return t; }
    }
    return null;
  };
  /** Cặp [khoá, giá trị] của dòng SP + của object con (hoặc phần tử object đầu của mảng) — vd violation_info{reason, type, deadline}. Khoá ngoài đứng trước. */
  const flatEntries = (raw) => {
    const out = [];
    if (!isObj(raw)) return out;
    for (const [k, v] of Object.entries(raw)) {
      out.push([k, v]);
    }
    for (const [k, v] of Object.entries(raw)) {
      const sub = isObj(v) ? v : Array.isArray(v) && isObj(v[0]) ? v[0] : null;
      if (sub) for (const [k2, v2] of Object.entries(sub)) out.push([`${k}.${k2}`, v2]);
    }
    return out;
  };
  /** Đuôi tên khoá (sau dấu chấm của khoá con). */
  const leaf = (k) => k.slice(k.lastIndexOf(".") + 1);
  const TIME_KEY = /time|date|deadline|_at$|ts$/i;
  /**
   * Ngăn cách giữa LÝ DO NGẮN và HƯỚNG DẪN CHI TIẾT trong `violationReason` gửi Hub (Hub không có cột riêng; nó giữ nguyên xuống dòng — `Cut` chỉ bỏ chuỗi toàn khoảng trắng và cắt ở 500).
   * PHẢI bằng `SellerShopViolation.DetailSeparator` (app/Shopee.Core/Coordination/SellerShopDtos.cs — Product Man tách giá trị ở đây: ô lưới = dòng đầu, tooltip = phần sau); mỗi bên có test ghim cùng một chuỗi.
   */
  const VIOLATION_DETAIL_SEP = "\n";
  /** Danh sách lý do CÓ CẤU TRÚC của SP vi phạm: object con (hoặc chính dòng SP) có mảng `reasons` mà phần tử là object có `description` chữ — vd `banned_info.reasons[]` của get_banned_product_list
   * (cùng cấu trúc được chấp nhận ở các danh sách khác: tên khoá bọc chưa biết). Rỗng → []. Mỗi phần tử: { id, description, explanation, daysToFix, deadlineToFix }. */
  const structuredReasons = (raw) => {
    if (!isObj(raw)) return [];
    const out = [];
    for (const c of [raw, ...Object.values(raw).filter(isObj)]) {
      if (!Array.isArray(c.reasons)) continue;
      for (const r of c.reasons) {
        if (!isObj(r)) continue;
        const description = typeof r.description === "string" ? r.description.trim() : "";
        out.push({
          id: typeof r.id === "string" || typeof r.id === "number" ? String(r.id).trim() : "",
          description,
          explanation: typeof r.explanation === "string" ? r.explanation : "",
          daysToFix: typeof r.days_to_fix === "number" ? r.days_to_fix : null,
          deadlineToFix: r.deadline_to_fix,
        });
      }
    }
    return out;
  };
  /** Chữ hướng dẫn gọn một dòng: mẫu {{text: 'X', url: 'U'}} → X, mọi dãy khoảng trắng / xuống dòng → một dấu cách. */
  const cleanExplanation = (v) => String(v ?? "")
    .replace(/\{\{\s*text\s*:\s*(['"])([\s\S]*?)\1\s*,\s*url\s*:\s*(['"])[\s\S]*?\3\s*\}\}/g, "$2")
    .replace(/\{\{[\s\S]*?\}\}/g, "")
    .replace(/\s+/g, " ")
    .trim();
  /** Lý do vi phạm ghép từ `reasons[]`: "mô tả; mô tả" (ngắn — KHÔNG BAO GIỜ cắt trừ khi một mình vượt trần) + `VIOLATION_DETAIL_SEP` + "hướng dẫn | hướng dẫn" (cắt "…" cho vừa LIMITS.maxText). Không có mô tả dùng được → null. */
  const reasonFromStructured = (rs) => {
    const descs = [...new Set(rs.map((r) => r.description).filter(Boolean))];
    if (descs.length === 0) return null;
    const short = text(descs.join("; "));
    const expls = [...new Set(rs.map((r) => cleanExplanation(r.explanation)).filter(Boolean))];
    if (!short || expls.length === 0) return short;
    const room = LIMITS.maxText - short.length - VIOLATION_DETAIL_SEP.length;
    if (room < 2) return short;
    let detail = expls.join(" | ");
    if (detail.length > room) detail = detail.slice(0, room - 1).trimEnd() + "…";
    return short + VIOLATION_DETAIL_SEP + detail;
  };
  /** Lý do vi phạm: ưu tiên `reasons[].description` (chữ Shopee hiện ở trang của họ, vd "BPPB - Hàng giả/nhái") + hướng dẫn; không có thì ĐOÁN theo tên khoá (khoá chứa "reason" trước, rồi "violation" / "banned";
   * bỏ khoá kiểu type / category / thời gian / trạng thái / số; chỉ lấy giá trị chữ — có thể là MÃ như "4935"); cuối cùng mới tới mã `reasons[].id`. Không thấy → null. */
  const violationReasonOf = (raw) => {
    const rs = structuredReasons(raw);
    const fromDesc = reasonFromStructured(rs);
    if (fromDesc) return fromDesc;
    const entries = flatEntries(raw);
    const pick = (re, skip) => {
      for (const [k, v] of entries) {
        if (!re.test(leaf(k)) || (skip && skip.test(leaf(k)))) continue;
        const t = text(reasonText(v));
        if (t) return t;
      }
      return null;
    };
    return pick(/reason/i, TIME_KEY) ?? pick(/violation|banned/i, /type|category|kind|status|count|id$|^is_|_flag$|time|date|deadline|_at$|ts$/i)
      ?? text([...new Set(rs.map((r) => r.id).filter(Boolean))].join("; "));
  };
  /** Loại vi phạm (danh mục do Shopee ghi, vd "Hàng cấm"): khoá kiểu violation_type / violation_category / punish_type… giá trị CHỮ (số = mã enum, bỏ). Không thấy → null. */
  const violationKindOf = (raw) => {
    for (const [k, v] of flatEntries(raw)) {
      if (/^(violation|punish\w*|banned?|suspend\w*)_?(type|category|kind|class)(_name|_text|_desc)?$/i.test(leaf(k)) || /^(type|category|kind)_?(of_)?violation$/i.test(leaf(k))) {
        const t = text(reasonText(v));
        if (t) return t;
      }
    }
    return null;
  };
  /** Hạn sửa / khiếu nại: khoá kiểu deadline / due_time / appeal_time / fix_deadline / expire_time có giá trị mốc thời gian (số giây / mili-giây). Không thấy → null. */
  const violationDeadlineOf = (raw) => {
    // `reasons[]` có days_to_fix: chỉ days_to_fix > 0 mới có hạn thật (= deadline_to_fix; days_to_fix 0 thì deadline_to_fix chỉ bằng banned_time — KHÔNG phải hạn). Lấy hạn SỚM nhất.
    const rs = structuredReasons(raw).filter((r) => r.daysToFix !== null);
    if (rs.length > 0) {
      const ts = rs.filter((r) => r.daysToFix > 0).map((r) => toTime(r.deadlineToFix)).filter(Boolean).sort();
      return ts[0] ?? null;
    }
    for (const [k, v] of flatEntries(raw)) {
      if (/deadline|^due_?(time|date)|appeal\w*_?(time|date|deadline)|(rectif|fix|edit|revis|modif)\w*_?(deadline|due)|expire/i.test(leaf(k))) {
        const t = toTime(v);
        if (t) return t;
      }
    }
    return null;
  };
  /** Mốc cập nhật của Shopee (dự phòng khi normalizeProduct không thấy modify_time…): khoá kiểu update_time / last_update_time / mtime. */
  const updatedAtOf = (raw) => {
    for (const [k, v] of flatEntries(raw)) {
      if (/^(last_)?(update|modif)\w*_?(time|at|date)$|^mtime$/i.test(leaf(k))) { const t = toTime(v); if (t) return t; }
    }
    return null;
  };
  /** Tên khoá (KHÔNG giá trị) của dòng SP: khoá ngoài + "khoá{con}" cho giá trị object / mảng object — để chỉnh lại sau lần chạy thật. */
  const shapeKeys = (rows) => {
    const out = new Set();
    for (const r of rows.filter(isObj)) {
      for (const [k, v] of Object.entries(r)) {
        const sub = isObj(v) ? v : Array.isArray(v) && isObj(v[0]) ? v[0] : null;
        out.add(sub ? `${k}{${Object.keys(sub).sort().join(",")}}` : k);
      }
    }
    return [...out].sort();
  };

  /**
   * Đọc MỘT danh sách tuỳ chọn (xem khối chú thích trên). Phân trang page_number (lật tới trang NGẮN hơn cỡ trang / không thêm id mới / đủ total); nếu page_info có cursor chuỗi không rỗng thì lật theo cursor.
   * Ném SyncError (dạng lạ / lỗi code) hoặc lỗi mạng — caller (readExtraList) bắt và bỏ danh sách. Trả { rows, total, shape }.
   */
  const collectExtra = async (spec, { fetchJson, cds, sleep, random = Math.random, log, maxPages = LIMITS.maxPages }) => {
    const what0 = `${spec.label} trang 1`;
    const url = (size, n, cursor) => `${ORIGIN}${spec.path}?${cdsQuery(cds)}&page_number=${n}&page_size=${size}` +
      (spec.listType ? `&list_type=${spec.listType}` : "") + (cursor ? `&cursor=${encodeURIComponent(cursor)}` : "");
    const first = await firstPage(fetchJson, (size) => url(size, 1), LIMITS.extraPageSizes, what0, log);
    const located = locateRows(first.data);
    const topKeys = Object.keys(first.data).sort().join(", ") || "(rỗng)";
    const pageInfoKeys = isObj(first.data.page_info) ? Object.keys(first.data.page_info).sort().join(", ") : "(không có)";
    const total = locateTotal(first.data);
    if (!located) {
      if (total === 0) { log?.(`${what0}: khoá data: ${topKeys}; total 0 — danh sách rỗng`); return { rows: [], total, shape: { topKeys, rowKeys: [] } }; }
      throw new SyncError(`${what0}: không thấy mảng SP — khoá data: ${topKeys}; khoá page_info: ${pageInfoKeys}`);
    }
    const rowKeys = shapeKeys(located.rows);
    log?.(`${what0}: khoá data: ${topKeys}; mảng SP = "${located.key}" (${located.rows.length} dòng); khoá page_info: ${pageInfoKeys}; total ${total ?? "?"}; khoá SP: ${rowKeys.join(", ") || "(không có SP)"}`);
    const all = [...located.rows];
    if (all.length === 0 && (total ?? 0) > 0) throw new SyncError(`${what0}: không có SP nào dù total=${total}`);
    let pageSize = first.size;
    if (all.length > 0 && all.length < first.size && (total === null || total > all.length)) pageSize = all.length;
    let cursor = isObj(first.data.page_info) && typeof first.data.page_info.cursor === "string" ? first.data.page_info.cursor : "";
    const seenIds = new Set(all.map(rawId).filter((i) => i !== null));
    const seenCursors = new Set();
    let page = 1;
    let last = all.length;
    while (last > 0 && (cursor !== "" || last >= pageSize)) {
      // KHÔNG dừng vì "đủ total": đọc tới trang NGẮN / không thêm id mới (như collectDrafts) — total sai / quá nhỏ không được cắt cụt danh sách.
      if (++page > maxPages) throw new SyncError(`${spec.label}: quá ${maxPages} trang`);
      if (cursor !== "") { if (seenCursors.has(cursor)) throw new SyncError(`${spec.label}: con trỏ trang lặp lại`); seenCursors.add(cursor); }
      await pause(sleep, random);
      const what = `${spec.label} trang ${page}`;
      const json = await fetchJson(url(first.size, page, cursor));
      if (isObj(json) && json.code === 0 && !isObj(json.data) && total !== null && seenIds.size >= total) break;   // quá cuối mà đủ total: hết
      const data = checkOk(json, what);
      const rows = locateRows(data)?.rows ?? [];
      const before = seenIds.size;
      all.push(...rows);
      for (const r of rows) { const id = rawId(r); if (id !== null) seenIds.add(id); }
      last = rows.length;
      const next = isObj(data.page_info) && typeof data.page_info.cursor === "string" ? data.page_info.cursor : "";
      cursor = rows.length === 0 ? "" : next;
      if (rows.length > 0 && seenIds.size === before && cursor === "") break;   // trang không thêm SP mới (API bỏ qua page_number): dừng, không lặp mãi
    }
    return { rows: all, total, shape: { topKeys, rowKeys } };
  };

  /** Đọc + chuẩn hoá một danh sách tuỳ chọn. Trả { ok:true, spec, items, total, shape, unreadable, complete } hoặc { ok:false, spec, error } (BỎ danh sách). 429 và 403 thì ném (hỏng cả lượt: 403 để app phân loại "forbidden" và thử lại shop cuối lượt).
   * `complete` = ĐỌC ĐỦ có bằng chứng: tìm được tổng SỐ (page_info.total / data.total) VÀ số id khác nhau ≥ tổng. Không có tổng / đọc thiếu ⇒ vẫn trả items (SP thật, upsert được) nhưng complete=false ⇒ trạng thái của danh sách KHÔNG vào completeStatuses. */
  const readExtraList = async (spec, deps) => {
    const { log } = deps;
    try {
      const r = await collectExtra(spec, deps);
      const rows = r.rows.map(flattenRow);
      const n = distinctIds(rows);
      if (r.total !== null && r.total > 0 && n === 0) throw new SyncError(`${spec.label}: Shopee báo ${r.total} SP nhưng không đọc được id của SP nào`);
      const bad = rows.filter((x) => rawId(x) === null);
      if (bad.length > 0 && (bad.length === rows.length || bad.length > badLimit(rows.length))) {
        throw new SyncError(`${spec.label}: ${bad.length}/${rows.length} dòng không đọc được id (khoá dòng đầu: ${isObj(bad[0]) ? Object.keys(bad[0]).join(", ") : typeof bad[0]})`);
      }
      const complete = r.total !== null && n >= r.total;
      if (!complete) log?.(`CẢNH BÁO: ${spec.label} ${r.total === null ? "không thấy tổng số" : `chỉ đọc được ${n}/${r.total} SP`} — vẫn gửi SP đọc được nhưng KHÔNG coi là đọc đủ (Hub không đánh "không còn" theo danh sách này)`);
      const items = [];
      const ids = new Set();
      for (const raw of rows) {
        const x = normalizeProduct(raw, spec.status);
        if (!x.item || ids.has(x.item.itemId)) continue;
        ids.add(x.item.itemId);
        const it = x.item;
        if (it.name === null) it.name = text(raw.product_name ?? raw.title);
        if (it.coverImage === null) it.coverImage = text(Array.isArray(raw.images) ? raw.images[0] : Array.isArray(raw.image_list) ? raw.image_list[0] : raw.cover);
        if (it.modifiedAt === null) it.modifiedAt = updatedAtOf(raw);
        if (spec.type) {
          it.violationType = spec.type;
          it.violationReason = violationReasonOf(raw);
          it.violationKind = violationKindOf(raw);
          it.violationDeadline = violationDeadlineOf(raw);
        }
        items.push(it);
      }
      return { ok: true, spec, items, total: r.total, shape: r.shape, unreadable: bad.length, complete };
    } catch (e) {
      if (e instanceof Error && e.message === RATE_LIMIT_MSG) throw e;   // 429: như đồng bộ hiện tại — hỏng cả lượt
      // 403 (HTTP 403 / FORBIDDEN_MSG): như live — hỏng cả lượt, dừng đọc các danh sách còn lại; app (OrdersBridgeSession.PhanLoaiTheoTomTat) nhận ra "HTTP 403" ⇒ shop "forbidden", thử lại cuối lượt.
      if (e instanceof Error && !(e instanceof SyncError) && (/^HTTP 403\b/.test(e.message) || e.message === FORBIDDEN_MSG)) throw e;
      const error = e instanceof SyncError ? e.message : `lỗi gọi Shopee: ${describeErr(e)}`;
      log?.(`CẢNH BÁO: bỏ danh sách ${spec.label} (${error}) — live + bản nháp vẫn đồng bộ`);
      return { ok: false, spec, error };
    }
  };

  /** Đọc tuần tự mọi danh sách tuỳ chọn (nghỉ giữa các danh sách). Mỗi trạng thái (violation / reviewing) chỉ "đọc đủ" (vào completeStatuses) khi MỌI danh sách của nó đọc được VÀ đủ (ok && complete).
   * `deboostedComplete` = danh sách "Hạn chế hiển thị" đọc đủ — chỉ để Hub biết có được XOÁ cờ hạn chế trên SP đang bán hay không (`keepDeboostedFlags`). */
  const readExtraLists = async (deps) => {
    const results = [];
    for (const spec of EXTRA_LISTS) {
      await pause(deps.sleep, deps.random ?? Math.random);
      results.push(await readExtraList(spec, deps));
    }
    const complete = [];
    for (const status of [STATUS.violation, STATUS.reviewing]) {
      const mine = results.filter((r) => r.spec.status === status);
      if (mine.length > 0 && mine.every((r) => r.ok && r.complete)) complete.push(status);
    }
    const deb = results.find((r) => r.spec.type === "deboosted");
    return { results, complete, deboostedComplete: !!deb && deb.ok && deb.complete };
  };

  /** Trộn SP của danh sách phụ lên bản live / nháp cùng id: nền = bản live / nháp (đầy đủ trường), chỉ ghi đè bằng giá trị KHÔNG null của bản phụ (kèm status + trường vi phạm). */
  const mergeOver = (base, over) => {
    const out = { ...base };
    for (const [k, v] of Object.entries(over)) if (v !== null && v !== undefined) out[k] = v;
    if (over.status !== STATUS.violation) for (const k of ["violationType", "violationKind", "violationReason", "violationDeadline"]) delete out[k];
    return out;
  };
  const VIOLATION_FIELDS = ["violationType", "violationKind", "violationReason", "violationDeadline"];

  /** Một lần đọc đủ cả lượt (xem runSync). Ném SyncError / ShortReadError / lỗi mạng. */
  const attempt = async (deps) => {
    const { cds, log } = deps;
    const settled = await readShopInfoSettled(deps);
    const curDeps = settled.cds !== cds ? { ...deps, cds: settled.cds } : deps;
    const shop = settled.shop;
    log?.(`shop_info: shop_id ${shop.shopId}, tên ${shop.name ?? "(không có)"}`);
    const live = await collectLive(curDeps);
    log?.(`live_all: ${live.products.length} dòng, total ${live.total ?? "?"}; khoá: ${keysOf(live.products).join(", ") || "(không có SP)"}`);
    const drafts = await collectDrafts(curDeps);
    log?.(`bản nháp: ${drafts.products.length} dòng, total ${drafts.total ?? "?"}; khoá: ${keysOf(drafts.products).join(", ") || "(không có SP)"}`);
    checkReadableIds([...live.products, ...drafts.products]);
    checkComplete("live_all", live);
    checkComplete("bản nháp", drafts);
    // Danh sách tuỳ chọn (Vi phạm / Chờ duyệt): lỗi thì bỏ, không phá lượt (xem readExtraLists).
    const extra = curDeps.extraLists === false ? { results: [], complete: [], deboostedComplete: false } : await readExtraLists(curDeps);
    // Ưu tiên khi trùng id: tạm khoá / đã xoá (violation) > chờ duyệt. "Hạn chế hiển thị" (deboosted) là CỜ trên SP đang bán (vẫn bán được): không đổi status live, chỉ gắn violationType = deboosted
    // (+ lý do / hạn) lên bản live; SP chỉ có ở danh sách deboosted mà không ở live → dự phòng gửi status violation / deboosted. Mọi trùng id khác: TRỘN lên bản live / nháp (mergeOver), không thay cả bản ghi.
    const rank = { [STATUS.violation]: 0, [STATUS.reviewing]: 1 };
    const extraById = new Map();
    const deboostedById = new Map();
    for (const r of extra.results) {
      if (!r.ok) continue;
      for (const it of r.items) {
        if (r.spec.type === "deboosted") { if (!deboostedById.has(it.itemId)) deboostedById.set(it.itemId, it); continue; }
        const cur = extraById.get(it.itemId);
        if (!cur || rank[it.status] < rank[cur.status]) extraById.set(it.itemId, it);
      }
    }

    const items = [];
    const ids = new Set();
    const stats = { live: 0, draft: 0, violation: 0, reviewing: 0, unreadable: 0, noSku: 0, noSkuKey: 0, duplicate: 0, overridden: 0, deboostedFlag: 0 };
    const used = new Set();
    for (const [list, status] of [[live.products, STATUS.live], [drafts.products, STATUS.draft]]) {
      for (const raw of list) {
        const r = normalizeProduct(raw, status);
        if (!r.item) {
          stats.unreadable++;
          log?.(`${status}: bỏ 1 SP không đọc được (${r.problem}); khoá: ${isObj(raw) ? Object.keys(raw).join(", ") : typeof raw}`);
          continue;
        }
        if (ids.has(r.item.itemId)) { stats.duplicate++; continue; }   // cùng id: trang lặp, hoặc ở cả hai tab — giữ bản đầu (live)
        ids.add(r.item.itemId);
        if (r.noSku) stats.noSku++;
        if (r.noSkuKey) stats.noSkuKey++;
        let item = r.item;
        const id = item.itemId;
        if (extraById.has(id)) { item = mergeOver(item, extraById.get(id)); stats.overridden++; used.add(id); }
        else if (deboostedById.has(id)) {
          const d = deboostedById.get(id);
          used.add(id);
          if (status === STATUS.live) { for (const k of VIOLATION_FIELDS) item[k] = d[k] ?? null; stats.deboostedFlag++; }   // cờ trên SP đang bán: giữ nguyên mọi trường live
          else { item = mergeOver(item, d); stats.overridden++; }                                                               // bản nháp mà Shopee báo hạn chế: dự phòng như vi phạm (trộn lên nháp)
        }
        stats[item.status]++;
        items.push(item);
      }
    }
    for (const it of [...extraById.values(), ...deboostedById.values()]) {
      if (used.has(it.itemId) || ids.has(it.itemId)) continue;
      used.add(it.itemId);
      stats[it.status]++;
      items.push(it);
    }
    const extraSummary = extra.results.map((r) => (r.ok
      ? { key: r.spec.key, ok: true, count: r.items.length, total: r.total, complete: r.complete, unreadable: r.unreadable, topKeys: r.shape.topKeys, rowKeys: r.shape.rowKeys }
      : { key: r.spec.key, ok: false, error: r.error }));
    // Chỉ SP KHÔNG có khoá SKU nào mới tính vào ngưỡng (SKU rỗng = SP thật không có SKU: vẫn gửi, đếm riêng vào noSku).
    if (items.length > 0 && stats.noSkuKey > badLimit(items.length)) {
      throw new SyncError(`${stats.noSkuKey}/${items.length} SP không có khoá SKU (parent_sku / sku) — có thể Shopee đã đổi tên trường SKU; ` +
        "không chốt lượt (khoá SP: " + keysOf([...live.products, ...drafts.products]).join(", ") + ")");
    }
    // Đổi shop giữa chừng (đăng nhập shop khác ở tab khác): ảnh chụp lẫn hai shop → huỷ.
    const end = await readShopInfo(curDeps.fetchJson, curDeps.cds);
    if (end.shopId !== shop.shopId) {
      throw new SyncError(`shop đã đổi giữa lượt (đầu ${shop.shopId}, cuối ${end.shopId}) — huỷ, không chốt`);
    }
    return { shop, items, stats, completeStatuses: [STATUS.live, STATUS.draft, ...extra.complete], extraLists: extraSummary, keepDeboostedFlags: !extra.deboostedComplete };
  };

  /**
   * Một lượt đồng bộ (CHỈ ĐỌC Shopee): shop_info → live_all → bản nháp → kiểm đủ (số itemId khác nhau ≥ total) → chuẩn hoá → kiểm tỷ lệ SP
   * không SKU → shop_info lần nữa (shop không đổi). Đọc thiếu do trang xáo thì thử lại cả lượt MỘT lần. Trả { ok:true, snapshot } hoặc
   * { ok:false, error } — lỗi ở bất kỳ bước nào thì KHÔNG có snapshot.
   * deps: fetchJson(url) → JSON (ném khi lỗi mạng / HTTP), cds (cookie SPC_CDS), shopUserId (SPC_U, có thể null), sleep(ms), random(),
   * log(line), now().
   */
  const runSync = async (deps0) => {
    const deps = deps0.rateLimitRetry === false ? deps0 : { ...deps0, fetchJson: withSyncRateLimitRetry(deps0) };   // chỉ lượt đồng bộ do người dùng / app bấm được thử lại tại chỗ khi 429; các lần đồng bộ lại SAU việc khác (rateLimitRetry:false) giữ hành vi cũ
    const { cds, log, now = Date.now } = deps;
    const started = now();
    try {
      if (typeof cds !== "string" || !cds) throw new SyncError("không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại");
      let r;
      try {
        r = await attempt(deps);
      } catch (e) {
        if (!(e instanceof ShortReadError)) throw e;
        log?.(`${e.message} — thử lại cả lượt một lần`);
        r = await attempt(deps);
      }
      return {
        ok: true,
        snapshot: {
          shopId: r.shop.shopId, shopName: r.shop.name, shopUserId: toId(deps.shopUserId),
          completeStatuses: r.completeStatuses, keepDeboostedFlags: r.keepDeboostedFlags, extraLists: r.extraLists, items: r.items, stats: r.stats, startedAt: started, finishedAt: now(),
        },
      };
    } catch (e) {
      const error = e instanceof SyncError ? e.message : `lỗi gọi Shopee: ${describeErr(e)}`;
      log?.(`DỪNG: ${error}`);
      return { ok: false, error };
    }
  };

  /** Chạy một lượt rồi CHỈ khi đọc đủ mới gửi Hub (push(snapshot)). Trả { ok, error?, snapshot?, push? }. */
  const syncAndPush = async (deps, push) => {
    const r = await runSync(deps);
    if (!r.ok) return { ok: false, error: r.error, pushed: false };
    const pushed = await push(r.snapshot);
    return { ok: pushed?.kind === "ok", error: pushed?.kind === "ok" ? null : pushed?.reason || "Hub không nhận", snapshot: r.snapshot, push: pushed, pushed: true };
  };

  // ══ GĐ14: xoá TẤT CẢ bản nháp — thao tác GHI của extension (cùng hiển thị bản nháp, ở dưới), KHÔNG hoàn tác được ═══════════════════════════════════════════════
  // Chốt an toàn (mỗi chốt có test): (1) đọc HẾT các trang bản nháp bằng đúng hàm đọc của GĐ10 (đủ chốt "đọc đủ" + thử lại) — đọc thiếu thì
  // KHÔNG xoá gì; (2) user phải gõ đúng số lượng N; (3) gọi lại shop_info ngay trước khi xoá, shop đổi thì huỷ; (4) chỉ gửi id lấy từ danh sách
  // bản nháp vừa đọc (buildDeleteBatches kiểm id), không bao giờ đọc / gửi id SP đang hoạt động; (5) lô lỗi thì dừng ngay; (6) xoá xong đọc lại
  // (cũng hết các trang) để xác nhận, id đã gửi mà còn thì liệt kê.

  /** Hàm GHI duy nhất (chỉ MỘT chỗ gọi fetch bằng POST): POST JSON tới ĐÚNG MỘT API ghi của Seller Centre (cùng origin, cookie của trang tự đi kèm) —
   * allowedPath. Kiểm origin + đường dẫn như fetchJson, chặn mọi URL khác (kể cả API ghi kia). extraHeaders() = header phụ trang đang gửi (sc-fe-session / sc-fe-ver) nếu lấy được. Trả { status, json }
   * (json = null nếu body không phải JSON). Ném lỗi mạng. */
  const assertWriteUrl = (url, allowedPath, what) => {
    let u;
    try { u = new URL(url); } catch (_) { throw new Error("URL không hợp lệ"); }
    if (u.origin !== ORIGIN || u.pathname !== allowedPath) throw new Error(`URL ngoài API ${what} của Seller Centre`);
  };
  const makePostTo = (allowedPath, what) => (fetchImpl, extraHeaders = () => ({})) => async (url, body) => {
    assertWriteUrl(url, allowedPath, what);
    const res = await fetchImpl(url, {
      method: "POST",
      credentials: "include",
      headers: {
        accept: "application/json, text/plain, */*", "content-type": "application/json;charset=UTF-8", "caller-source": "local_pc", locale: "vi",
        ...extraHeaders(),
      },
      body: JSON.stringify(body),
    });
    let json = null;
    try { json = await res.json(); } catch (_) { /* body rỗng / không phải JSON */ }
    return { status: res.status, json };
  };
  /** POST tới API xoá bản nháp — gửi thẳng từ content script (isolated world). Không POST được tới API hiển thị. */
  const makePostJson = makePostTo(API.deleteDraft, "xoá bản nháp");

  let bridgeSeq = 0;
  /**
   * Bắt tay cầu nối trước lô đầu: gửi { tag, kind:"ping", id }, chờ { tag, kind:"pong", id } (cùng cửa sổ, cùng origin, đúng id) tối đa timeoutMs.
   * Trả true (page-bridge.js đã nạp) / false (không có pong — script chưa nạp, vd tab chưa F5 sau khi cập nhật extension). Không ném.
   */
  const makeBridgePing = ({ win, setTimer, clearTimer, timeoutMs = BRIDGE_PING_TIMEOUT_MS }) => () => new Promise((resolve) => {
    const id = `ping${++bridgeSeq}-${Date.now().toString(36)}-${Math.floor(Math.random() * 1e9).toString(36)}`;
    let timer = null;
    const finish = (v) => { win.removeEventListener("message", onMessage); clearTimer(timer); resolve(v); };
    const onMessage = (ev) => {
      if (ev.source !== win || ev.origin !== win.location.origin) return;
      const d = ev.data;
      if (isObj(d) && d.tag === BRIDGE_TAG && d.kind === "pong" && d.id === id) finish(true);
    };
    win.addEventListener("message", onMessage);
    timer = setTimer(() => finish(false), timeoutMs);
    try { win.postMessage({ tag: BRIDGE_TAG, kind: "ping", id }, win.location.origin); } catch (_) { finish(false); }
  });
  /** API duy nhất được phép đi qua cầu nối (page-bridge.js có danh sách y hệt): xoá SP đang bán. (Hiển thị bản nháp KHÔNG còn đi qua đây — lái giao diện.) */
  const BRIDGE_PATHS = Object.freeze({ [API.deleteLive]: "xoá SP đang bán" });
  /**
   * POST tới API xoá SP đang bán qua CẦU NỐI sang main world của trang. Vì sao không POST thẳng từ content script: Shopee đòi header chống bot
   * `Af-Ac-Enc-Sz-Token` do SDK trong trang tự gắn vào window.fetch của TRANG (isolated world không có) — thiếu thì HTTP 403.
   * Cách làm: kiểm URL (đúng origin + đường dẫn xoá SP đang bán — page-bridge.js kiểm lại lần nữa), gửi window.postMessage { tag, kind:"req", id, url, body }
   * cho page-bridge.js; chỉ nhận trả lời { tag, kind:"res", id } khớp ĐÚNG id, đến từ chính cửa sổ này (event.source === win, cùng origin); hết hạn thì ném.
   * Trả { status, json } như makePostTo (json = null nếu body không phải JSON). Ném lỗi mạng / hết hạn.
   * deps: win (cửa sổ: addEventListener / removeEventListener / postMessage / location.origin), setTimer / clearTimer, timeoutMs,
   * path (mặc định và duy nhất: API.deleteLive — mỗi hàm tạo ra chỉ gửi được ĐÚNG MỘT path, path khác bị chặn trước khi gửi tin),
   * extraHeaders() (header phụ trang đang gửi: sc-fe-session / sc-fe-ver; CHỈ dùng cho path xoá SP đang bán — tin gửi kèm `headers` = caller-source: local_pc, locale: vi + hai header này nếu có).
   */
  const makeBridgePostJson = ({ win, setTimer, clearTimer, timeoutMs = BRIDGE_TIMEOUT_MS, path = API.deleteLive, extraHeaders = () => ({}) }) => async (url, body) => {
    if (!Object.hasOwn(BRIDGE_PATHS, path)) throw new Error("path không được phép đi qua cầu nối");
    assertWriteUrl(url, path, BRIDGE_PATHS[path]);
    const id = `b${++bridgeSeq}-${Date.now().toString(36)}-${Math.floor(Math.random() * 1e9).toString(36)}`;
    return new Promise((resolve, reject) => {
      let timer = null;
      const finish = (fn, v) => { win.removeEventListener("message", onMessage); clearTimer(timer); fn(v); };
      const onMessage = (ev) => {
        if (ev.source !== win || ev.origin !== win.location.origin) return;           // chỉ chính cửa sổ này, cùng origin
        const d = ev.data;
        if (!isObj(d) || d.tag !== BRIDGE_TAG || d.kind !== "res" || d.id !== id) return;   // tin lạ / trả lời của yêu cầu khác: bỏ qua
        if (typeof d.error === "string") { finish(reject, new Error(d.error)); return; }
        let json = null;
        try { json = typeof d.text === "string" ? JSON.parse(d.text) : null; } catch (_) { /* body rỗng / không phải JSON */ }
        finish(resolve, { status: d.status, json });
      };
      win.addEventListener("message", onMessage);
      timer = setTimer(() => finish(reject, new Error(`trang không trả lời sau ${Math.round(timeoutMs / 1000)} giây — thử F5 tab Seller Centre`)), timeoutMs);
      const msg = { tag: BRIDGE_TAG, kind: "req", id, url, body };
      if (path === API.deleteLive) {
        const extra = (() => { try { return extraHeaders() ?? {}; } catch (_) { return {}; } })();
        msg.headers = { "caller-source": "local_pc", locale: "vi" };
        for (const k of ["sc-fe-session", "sc-fe-ver"]) if (typeof extra[k] === "string" && extra[k]) msg.headers[k] = extra[k];
      }
      try { win.postMessage(msg, win.location.origin); } catch (e) { finish(reject, e); }
    });
  };

  /** Chia id bản nháp thành các lô ≤ size. Mỗi id PHẢI là số nguyên dương (kiểu number) — sai là ném, không lặng lẽ bỏ. Khử trùng, giữ thứ tự.
   * `what` = tên việc ("xoá" / "hiển thị") để báo lỗi. Chỉ nhận id bản nháp; không có đường nào nhận id từ danh sách live. */
  const buildIdBatches = (draftIds, size = LIMITS.deleteBatch, what = "xoá") => {
    if (!Array.isArray(draftIds)) throw new SyncError(`danh sách id ${what} không phải mảng`);
    const at = draftIds.findIndex((id) => !(typeof id === "number" && Number.isSafeInteger(id) && id > 0));
    if (at >= 0) throw new SyncError(`id ${what} không hợp lệ (cần số nguyên dương): ${String(JSON.stringify(draftIds[at]))}`);
    const ids = [...new Set(draftIds)];
    const batches = [];
    for (let i = 0; i < ids.length; i += size) batches.push(ids.slice(i, i + size));
    return batches;
  };
  const buildDeleteBatches = (draftIds, size = LIMITS.deleteBatch) => buildIdBatches(draftIds, size, "xoá");

  /** Gõ đúng số lượng N (chỉ chữ số, bỏ khoảng trắng hai đầu) thì mới được xoá. */
  const confirmMatches = (typed, n) => typeof typed === "string" && /^\d+$/.test(typed.trim()) && Number(typed.trim()) === n && n > 0;

  const trunc = (v, n = 300) => {
    let t;
    try { t = typeof v === "string" ? v : JSON.stringify(v); } catch (_) { t = String(v); }
    t = t === undefined ? "(không có)" : t;
    return t.length > n ? `${t.slice(0, n)}…` : t;
  };

  /**
   * Phản hồi API xoá có thành công không. Thành công CHỈ khi HTTP 200 VÀ có `code === 0` hoặc `error === 0` (khoá kia, nếu có, không được khác 0).
   * Response không có hai khoá đó (vd `{}` hay `{message:"success"}`) là "chưa xác nhận" → lỗi, dừng các lô sau. Danh sách lỗi theo id (tên khoá chưa
   * biết) không rỗng → lỗi, ghi lại id. Body không phải JSON → lỗi (không biết đã xoá chưa).
   */
  /** Danh sách id rút gọn cho thông báo: 10 id đầu + "và N id khác". */
  const idList = (ids, n = 10) => (ids.length <= n ? ids.join(", ") : `${ids.slice(0, n).join(", ")} và ${ids.length - n} id khác`);

  const deleteOutcome = (status, json) => {
    if (status !== 200) return { ok: false, reason: `HTTP ${status}`, failedIds: [] };
    if (!isObj(json)) return { ok: false, reason: "response không phải JSON object", failedIds: [] };
    const has = (v) => v !== undefined && v !== null && v !== "";
    const failedIds = [];
    for (const holder of [json, isObj(json.data) ? json.data : {}]) {
      for (const key of ["failed_ids", "fail_ids", "failed_list", "fail_list", "failed", "failures", "errors", "error_list", "error_ids"]) {
        const list = holder[key];
        if (Array.isArray(list) && list.length > 0) {
          for (const e of list) {
            const id = isObj(e) ? toId(e.id ?? e.unpublished_id ?? e.product_id ?? e.item_id) : toId(e);
            failedIds.push(id ?? trunc(e, 60));
          }
        }
      }
    }
    let reason = null;
    if (has(json.code) && json.code !== 0) reason = `code=${trunc(json.code, 40)}${has(json.message) ? ` (${trunc(json.message, 120)})` : ""}`;
    else if (has(json.error) && json.error !== 0) reason = `error=${trunc(json.error, 40)}${has(json.message) ? ` (${trunc(json.message, 120)})` : ""}`;
    else if (!has(json.code) && !has(json.error)) {
      for (const k of ["message", "msg", "error_msg", "err_msg", "errmsg"]) {
        const m = json[k];
        if (typeof m === "string" && m.trim() && !/^(succ(ess)?|ok)$/i.test(m.trim())) { reason = `${k}: ${trunc(m, 120)}`; break; }
      }
      // Không có code / error và không có message lỗi: CHƯA XÁC NHẬN (thành công phải có code === 0 hoặc error === 0) — coi như lỗi, dừng.
      if (reason === null) reason = `chưa xác nhận: response không có code === 0 hoặc error === 0 (${trunc(json, 120)})`;
    }
    if (reason === null && failedIds.length > 0) reason = `response báo lỗi theo id: ${idList(failedIds)}`;
    return reason === null ? { ok: true, reason: null, failedIds } : { ok: false, reason, failedIds };
  };

  /** Cờ dừng dùng chung (nút "Dừng xoá"): stop() đặt cờ VÀ đánh thức mọi lần nghỉ đang chờ ngay lập tức (không đợi hết 1–2 giây). Request đang
   * gửi dở thì để chạy xong — không cắt ngang được một request đã đi. */
  const makeStopControl = () => {
    let stopped = false;
    const waiters = new Set();
    return {
      get stopped() { return stopped; },
      stop() { stopped = true; for (const w of [...waiters]) w(); },
      /** Nghỉ `ms` bằng sleepFn, nhưng thoát ngay khi stop(); đã dừng rồi thì không nghỉ. */
      wait(sleepFn, ms) {
        if (stopped) return Promise.resolve();
        return new Promise((resolve) => {
          const done = () => { waiters.delete(done); resolve(); };
          waiters.add(done);
          Promise.resolve(sleepFn(ms)).then(done, done);
        });
      },
    };
  };

  /** id bản nháp cho thao tác GHI: CHỈ khoá `id` (khoá đã thấy trong dữ liệu thật của get_draft_product_list) — không dùng product_id / item_id dự phòng
   * như đường đọc. Dòng không có `id` hợp lệ coi là không đọc được, KHÔNG bị xoá. */
  const draftId = (p) => (isObj(p) ? toId(p.id) : null);

  let planSeq = 0;
  const newPlanId = () => `p${++planSeq}-${Date.now().toString(36)}-${Math.floor(Math.random() * 1e9).toString(36)}`;

  /** Một lần đọc để xoá: shop_info + đọc HẾT các trang bản nháp (collectDrafts) + chốt đọc đủ y như đồng bộ. withLive: đọc thêm HẾT danh sách live
   * (collectLive, cùng chốt) để loại bản nháp trùng id SP đang hoạt động. Id bản nháp CHỈ từ khoá `id` (draftId). */
  const draftsAttempt = async (deps, withLive) => {
    const shop = await readShopInfo(deps.fetchJson, deps.cds);
    const drafts = await collectDrafts(deps);
    checkReadableIds(drafts.products, draftId);
    checkComplete("bản nháp", drafts, draftId);
    let liveIds = null;
    let liveItems = null;
    if (withLive) {
      const live = await collectLive(deps);
      checkReadableIds(live.products);                       // id live đọc "rộng tay" (id / item_id / product_id): loại được nhiều hơn
      checkComplete("live_all", live);
      liveIds = new Set(live.products.map(rawId).filter((id) => id !== null));
      // id + SKU + tên của SP đang bán (chỉ luồng gắn video dùng; xoá / hiển thị bản nháp chỉ cần liveIds).
      liveItems = [];
      const seenLive = new Set();
      for (const raw of live.products) {
        const id = rawId(raw);
        if (id === null || seenLive.has(id)) continue;
        seenLive.add(id);
        const sku = typeof raw.parent_sku === "string" ? raw.parent_sku.trim() : (typeof raw.sku === "string" ? raw.sku.trim() : "");
        liveItems.push({ id, name: text(raw.name ?? raw.item_name) ?? "", sku: sku || null });
      }
    }
    const items = [];
    const seen = new Set();
    let unreadable = 0;
    for (const raw of drafts.products) {
      const id = draftId(raw);
      if (id === null) { unreadable++; continue; }
      if (seen.has(id)) continue;
      seen.add(id);
      // sku / flag (validation_flag) chỉ để luồng hiển thị bản nháp chọn SP đăng được; luồng xoá không dùng.
      items.push({
        id, name: isObj(raw) ? (text(raw.name ?? raw.item_name) ?? "") : "",
        sku: isObj(raw) && typeof raw.parent_sku === "string" && raw.parent_sku.trim() ? raw.parent_sku.trim() : null,
        flag: isObj(raw) ? toInt(raw.validation_flag) : null,
      });
    }
    return { shop, items, unreadable, rows: drafts.products.length, liveIds, liveItems };
  };

  /** draftsAttempt + thử lại cả lượt MỘT lần khi đọc thiếu (trang xáo) — cùng cơ chế với đồng bộ.
   * Phát tiến độ kèm số trang để chữ đổi thật khi shop nhiều trang (hạn im lặng 15 phút phía app). */
  const readDrafts = async (deps, withLive = false) => {
    const fetchGoc = deps.fetchJson;
    let trangLive = 0;
    const baoTrang = (text) => { try { deps.progress?.({ text }); } catch (_) { /* tiến độ là phụ */ } };
    const depsDoc = {
      ...deps,
      fetchJson: async (url, ...rest) => {
        try {
          const path = new URL(url, ORIGIN).pathname;
          if (path === API.draft) {
            const n = /[?&]page_number=(\d+)/.exec(String(url))?.[1] || "1";
            baoTrang(`Đang đọc bản nháp trang ${n}…`);
          } else if (path === API.live) {
            trangLive += 1;
            baoTrang(`Đang đọc SP đang bán trang ${trangLive}…`);
          }
        } catch (_) { /* tiến độ là phụ */ }
        return fetchGoc(url, ...rest);
      },
    };
    try {
      return await draftsAttempt(depsDoc, withLive);
    } catch (e) {
      if (!(e instanceof ShortReadError)) throw e;
      deps.log?.(`${e.message} — thử lại cả lượt một lần`);
      trangLive = 0;
      return draftsAttempt(depsDoc, withLive);
    }
  };

  /** Bước 1 của xoá: đọc hết bản nháp VÀ hết danh sách live, trả kế hoạch để HIỆN cho user (planId, tên shop, shop_id, số lượng, 5 tên đầu). Bản nháp
   * trùng id SP đang hoạt động bị LOẠI khỏi kế hoạch (excludedLive). Chưa xoá gì. N = 0 → empty:true. Đọc thiếu / lỗi → { ok:false, error }. */
  const prepareDeleteDrafts = async (deps) => {
    try {
      if (typeof deps.cds !== "string" || !deps.cds) throw new SyncError("không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại");
      const r = await readDrafts(deps, true);
      const excludedLive = r.items.filter((i) => r.liveIds.has(i.id)).map((i) => i.id);
      const items = r.items.filter((i) => !r.liveIds.has(i.id));
      deps.log?.(`xoá bản nháp: đọc ${r.rows} dòng, ${r.items.length} bản nháp, ${r.liveIds.size} SP live; loại ${excludedLive.length} id trùng live; kế hoạch ${items.length} (shop_id ${r.shop.shopId})`);
      if (excludedLive.length > 0) deps.log?.(`xoá bản nháp: id bản nháp trùng SP đang hoạt động (loại khỏi kế hoạch): ${idList(excludedLive)}`);
      return {
        ok: true,
        empty: items.length === 0,
        plan: {
          planId: newPlanId(), shopId: r.shop.shopId, shopName: r.shop.name, items, unreadable: r.unreadable, excludedLive,
          preview: items.slice(0, LIMITS.previewNames).map((i) => i.name || `(id ${i.id})`),
        },
      };
    } catch (e) {
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi gọi Shopee: ${describeErr(e)}` };
    }
  };

  /**
   * Bộ máy CHUNG của mọi thao tác GHI theo lô lên bản nháp (xoá bản nháp — GĐ14; xoá SP đang bán). `spec` mô tả phần riêng của từng việc:
   *   doneKey (tên khoá kết quả "đã làm được": deleted), api (đường dẫn), verb ("xoá" / "hiển thị") + did ("đã mất" / "đã hiển thị") cho câu báo,
   *   logLabel (tên log response lô đầu), prepare(plan, typed, deps) (đồng bộ, ném khi kế hoạch / số gõ sai — chạy TRƯỚC mọi lần đọc), body(ids),
   *   outcome(status, json, ids) → { ok, reason, failedIds },
   *   preflight?(deps) → chuỗi lỗi hoặc null (chạy trước mọi lần đọc / POST),
   *   fresh(deps, plan) (đọc LẠI ngay trước lô đầu → { toSend, shrunk, total }; shop đổi thì ném),
   *   query? (query phụ đứng trước SPC_CDS), noun? (tên đối tượng trong câu báo, mặc định "bản nháp"),
   *   reread?(deps) → { shop, items:[{id}] } (đọc lại để xác nhận; mặc định đọc lại bản nháp — xoá SP đang bán đọc lại danh sách live).
   *   beforeBatch?(deps, plan, i) → chuỗi lý do dừng (như bấm Dừng; chưa gửi lô nào thì huỷ gọn) hoặc null — gọi trước MỖI lô; ném cũng là dừng,
   *   settleTries? / settleMs? (đọc lại xác nhận mà còn id đã gửi → chờ settleMs rồi đọc lại, tối đa settleTries lần — Shopee cập nhật danh sách chậm).
   *   Kết quả luôn có attemptedIds (mọi id đã gửi POST) và, nếu bị beforeBatch dừng, stopReason.
   *   Kết quả đọc lại thành công có thêm goneIds (id đã gửi mà không còn) — dùng để báo Hub; đọc lại lỗi / thiếu thì KHÔNG có goneIds.
   * Thứ tự: prepare → đọc lại (fresh) → chia lô → gửi lần lượt (trước mỗi lô gọi shop_info: shop đổi → dừng; nghỉ giữa các lô: xoá 1–2 giây, hiển thị 5–10 giây (spec.delayMinMs/MaxMs); dừng ở lô lỗi)
   * → nghỉ → đọc lại HẾT các trang bản nháp để xác nhận. Đã gửi POST nào (kể cả lỗi) thì LUÔN đọc lại. Trả { ok, error?, sentAny (= đã gửi POST),
   * postsIssued, sentBatches, sentIds, totalBatches, [doneKey], remainingIds, remainingTotal, failedIds, failedBatch?, shrunk?, shopChanged?, skipSync? }.
   * skipSync = đừng đồng bộ (shop đã đổi — dữ liệu shop khác).
   */
  const runWriteBatches = async (deps, plan, spec, typed) => {
    const attempted = new Set();   // id của MỌI POST đã gửi đi — kể cả POST lỗi (Shopee có thể đã làm rồi)
    const r = await runWriteBatchesCore(deps, plan, spec, typed, attempted);
    return { ...r, attemptedIds: [...attempted] };   // luôn kèm mọi id đã gửi (kể cả khi không đọc lại được) — báo Hub để xác nhận lại sau
  };
  const runWriteBatchesCore = async (deps, plan, spec, typed, attempted) => {
    const { cds, postJson, sleep, random = Math.random, log } = deps;
    const control = deps.control ?? makeStopControl();
    const progress = (p) => { try { deps.progress?.(p); } catch (_) { /* lỗi giao diện không được làm hỏng lượt ghi */ } };
    const done = spec.doneKey;
    const base = { ok: false, sentAny: false, postsIssued: 0, sentBatches: 0, sentIds: 0, totalBatches: 0, [done]: null, remainingIds: [], remainingTotal: null, failedIds: [] };
    let postsIssued = 0;
    const noSettle = new Set();   // id Shopee NÊU là SP bị khoá: không cần chờ "Shopee cập nhật chậm" ở vòng settle cuối (các id khác — kể cả lô bị từ chối lạ — vẫn chờ như trước)
    const explicitFailed = new Set();   // id của lô Shopee TỪ CHỐI RÕ RÀNG (outcome.definite: HTTP 200 + code / error là số khác 0, hoặc 429 / 403): chắc chắn chưa xoá. 5xx, body không phải JSON, 200 thiếu code, lỗi mạng / hết hạn cầu nối, lô báo thành công: KHÔNG nằm ở đây (có thể đã xoá).
    let batches = [];
    let stopped = false;
    let shrunk = null;
    let planned = new Set();
    // Shopee KHOÁ từng SP (spec.lockRefusal, vd SP đang khuyến mãi): id bị khoá → lý do; số lần chịu khoá tối đa (maxLock = số lô gốc + 1); lô bổ sung gửi lại phần còn lại (xem handleLock).
    const lockedMap = new Map();
    let lockRefusals = 0;
    let maxLock = 0;
    let lockCapHit = false;   // đã chạm trần số lần khoá: dừng gửi, báo "xong kèm ghi chú" (yêu cầu vẫn done trên Hub)
    // Cỡ lô + khoảng nghỉ riêng từng việc (spec.batchSize / delayMinMs / delayMaxMs); mặc định = thông số xoá.
    const batchSize = deps.batchSizeOverride ?? spec.batchSize ?? LIMITS.deleteBatch;   // batchSizeOverride: chỉ để test ép lô nhỏ, không dùng ở production
    const dMin = spec.delayMinMs ?? LIMITS.deleteDelayMinMs;
    const dMax = spec.delayMaxMs ?? LIMITS.deleteDelayMaxMs;
    const delay = () => dMin + Math.floor(random() * (dMax - dMin + 1));
    const noun = spec.noun ?? "bản nháp";

    // Đọc lại để xác nhận (cũng hết các trang) — LUÔN làm khi đã gửi POST nào hoặc bị dừng. Không ném.
    const finalize = async (failure) => {
      const failText = failure ? `Dừng do lỗi lô ${failure.i + 1}/${batches.length} (${failure.reason})` : null;
      const sentAny = postsIssued > 0;
      progress({ done: base.sentBatches, total: batches.length, stopping: stopped,
        text: `${failure ? `Dừng do lỗi lô ${failure.i + 1}/${batches.length}` : stopped ? `Đã dừng sau ${base.sentBatches}/${batches.length} lô` : "Đã gửi hết các lô"} — đang đọc lại để xác nhận… Đừng đóng hay F5 tab này.` });
      const failedBatch = failure ? failure.i + 1 : null;
      const remainingOf = (a) => a.items.map((i) => i.id).filter((id) => attempted.has(id));
      let after;
      let remainingIds;
      try {
        await sleep(delay());
        after = await (spec.reread ?? readDrafts)(deps);
        remainingIds = remainingOf(after);
        // Shopee có thể cập nhật danh sách chậm: còn id đã gửi vẫn hiện thì chờ rồi đọc lại (tối đa spec.settleTries lần) trước khi kết luận "chưa xoá".
        for (let k = 0; k < (spec.settleTries ?? 0) && remainingIds.some((id) => !noSettle.has(id)) && after.shop.shopId === plan.shopId; k++) {   // chỉ id SP bị khoá (Shopee nêu tên) khỏi chờ; còn lại chờ như mọi lô
          progress({ done: base.sentBatches, total: batches.length, stopping: stopped, text: `Còn ${remainingIds.length} ${noun} đã gửi ${spec.verb} vẫn hiện — chờ Shopee cập nhật rồi đọc lại (${k + 1}/${spec.settleTries})… Đừng đóng hay F5 tab này.` });
          await sleep(spec.settleMs ?? 3000);
          after = await (spec.reread ?? readDrafts)(deps);
          remainingIds = remainingOf(after);
        }
      } catch (e) {
        return { ...base, sentAny, postsIssued, stopped, shrunk, failedBatch, error: `${failText ?? "Đã gửi"} — đã gửi ${postsIssued} POST nhưng KHÔNG đọc lại được danh sách để xác nhận: ${e instanceof SyncError ? e.message : describeErr(e)}` };
      }
      if (after.shop.shopId !== plan.shopId) {
        return { ...base, sentAny, postsIssued, stopped, shrunk, failedBatch, shopChanged: true, skipSync: true, error: `đã gửi ${postsIssued} POST nhưng khi đọc lại shop là ${after.shop.shopId} (khác ${plan.shopId}) — không xác nhận được, không đồng bộ` };
      }
      const remainingSet = new Set(remainingIds);
      const goneIds = [...attempted].filter((id) => !remainingSet.has(id));   // đã gửi và đọc lại KHÔNG còn — chỉ có khi đọc lại thành công
      const gone = attempted.size - remainingIds.length;
      const result = {
        ...base, sentAny, postsIssued, stopped, shrunk, [done]: gone, remainingIds, goneIds, remainingTotal: after.items.length, requested: planned.size,
        // Còn hiện sau khi chờ mà KHÔNG phải lô Shopee trả lỗi (Shopee báo xoá xong, hoặc mất response): chưa kết luận được — có thể Shopee chỉ cập nhật chậm.
        uncertainIds: remainingIds.filter((id) => !explicitFailed.has(id)),
        failedBatch,
      };
      // Id bị Shopee khoá mà đọc lại vẫn còn (id đã mất thì tin đọc lại: không tính là khoá).
      const lockedItems = [...lockedMap].filter(([id]) => remainingSet.has(id)).map(([id, msg]) => ({ id, msg }));
      if (lockedMap.size > 0) { result.lockedItems = lockedItems; result.lockRefusals = lockRefusals; if (lockCapHit) result.lockCapHit = true; }
      if (failure) {
        result.error = `${failText}: thực tế ${spec.did} ${gone}, còn ${after.items.length} ${noun}` +
          (remainingIds.length > 0 ? `; id đã gửi ${spec.verb} mà còn: ${idList(remainingIds)}` : "") + "; không gửi các lô sau";
        return result;
      }
      if (remainingIds.length > 0) {
        // Phần còn lại CHỈ gồm SP Shopee khoá rõ ràng (và không có gì chưa kết luận) = lượt đã chạy trọn, kèm ghi chú: không phải lỗi.
        const lockedSet = new Set(lockedItems.map((l) => l.id));
        // Chạm trần số lần khoá (lockCapHit): phần còn lại + chưa gửi là "SP khác chưa xoá" — vẫn là lượt XONG kèm ghi chú (Hub đã chốt done), KHÔNG phải lỗi để thử lại.
        if ((remainingIds.every((id) => lockedSet.has(id)) || lockCapHit) && result.uncertainIds.length === 0) return { ...result, ok: true };
        result.error = `đã gửi ${spec.verb} ${attempted.size} ${noun} nhưng đọc lại còn ${remainingIds.length} id: ${idList(remainingIds)}`;
        return result;
      }
      return { ...result, ok: true };
    };

    // Shopee TỪ CHỐI CẢ LÔ vì khoá từng SP (spec.lockRefusal nhận ra): id được nêu = chắc chắn chưa xoá, KHÔNG dừng các lô sau. Đọc lại (chờ Shopee cập nhật) để biết SP khác của lô có mất không
    // (lô thật: SP còn lại VẪN bị xoá dù có lỗi); SP không bị nêu mà còn → gửi lại ở lô bổ sung ngay sau (chắc bị bỏ qua cùng SP khoá), CÒN BỊ TỪ CHỐI VÌ KHOÁ NỮA thì lặp lại với phần còn lại.
    // HỮU HẠN: mỗi lần khoá nêu ≥ 1 id MỚI của lô vừa gửi (parseLockRefusal bắt buộc id ∈ lô; lô bổ sung không chứa id đã khoá) nên lô bổ sung co lại ngặt ⇒ tổng số lần khoá ≤ số SP gửi; maxLock (số SP + 1, tối đa 200)
    // chỉ là chốt dự phòng. Lô bổ sung đi qua ĐÚNG đầu vòng lặp như mọi lô (Dừng, hỏi lại Hub, giữ chỗ, shop_info) và chỉ gồm id đã nằm trong `allowed`. Lỗi đọc lại / đổi shop → dừng như lỗi lô.
    const handleLock = async (i, locks) => {
      lockRefusals++;
      for (const l of locks) { lockedMap.set(l.id, l.msg); explicitFailed.add(l.id); noSettle.add(l.id); }   // CHỈ id Shopee nêu tên mới chắc chắn "chưa xoá" ngay lúc này
      base.sentBatches++;
      base.sentIds += batches[i].length;
      const watch = batches[i].filter((id) => !lockedMap.has(id));
      // SP không bị nêu: Shopee thật vẫn XOÁ chúng dù lô bị từ chối (danh sách có thể trễ 1–2 lần đọc) ⇒ KHÔNG kết luận "chưa xoá" khi chưa đọc lại đủ.
      if (watch.length === 0) { if (control.stopped) stopped = true; return lockRefusals > maxLock ? (lockCapHit = true, { stop: true }) : {}; }
      if (control.stopped) { stopped = true; return {}; }   // đã bấm Dừng: khỏi đọc lại thêm — để kiểm cuối lượt (có vòng chờ) kết luận; lô cuối bị khoá lúc Dừng vẫn tính là Dừng
      let present;
      let settled = true;   // vòng chờ chạy đủ (không bị Dừng cắt ngang) — chỉ khi đó "còn hiện" mới đủ để coi là Shopee chưa xoá
      try {
        progress({ done: i + 1, total: batches.length, stopping: false, text: `Shopee khoá ${locks.length} ${noun} ở lô ${i + 1} — đang đọc lại để biết SP còn lại có mất không… Đừng đóng hay F5 tab này.` });
        await control.wait(sleep, delay());
        let after = await (spec.reread ?? readDrafts)(deps);
        present = new Set(after.items.map((x) => x.id));
        for (let k = 0; k < (spec.settleTries ?? 0) && watch.some((id) => present.has(id)) && after.shop.shopId === plan.shopId; k++) {
          if (control.stopped) { settled = false; break; }
          await sleep(spec.settleMs ?? 3000);
          after = await (spec.reread ?? readDrafts)(deps);
          present = new Set(after.items.map((x) => x.id));
        }
        if (after.shop.shopId !== plan.shopId) {
          return { ret: { ...base, sentAny: true, postsIssued, shrunk, shopChanged: true, skipSync: true, error: `đã gửi ${postsIssued} POST nhưng khi đọc lại shop là ${after.shop.shopId} (khác ${plan.shopId}) — không xác nhận được, không đồng bộ` } };
        }
      } catch (e) {
        return { failure: { i, reason: `Shopee khoá SP ở lô này nhưng không đọc lại được để xác nhận: ${e instanceof SyncError ? e.message : describeErr(e)}` } };
      }
      if (control.stopped) stopped = true;
      const leftover = watch.filter((id) => present.has(id));
      // Còn hiện SAU vòng chờ đủ = Shopee không xoá: đánh dấu (để gửi lại ở lô bổ sung; dấu bị bỏ ngay khi lô bổ sung ĐƯỢC GỬI — xem vòng lặp). Vòng chờ bị Dừng cắt thì không đánh dấu.
      if (settled) for (const id of leftover) explicitFailed.add(id);
      if (lockRefusals > maxLock) { lockCapHit = true; return { stop: true }; }
      if (leftover.length > 0) {
        batches.splice(i + 1, 0, leftover);
        base.totalBatches = batches.length;
      }
      return {};
    };

    try {
      spec.prepare(plan, typed, deps);                        // kế hoạch / số gõ sai → ném; kế hoạch bị tráo id → ném, không gửi gì
      // Đã bấm Dừng ngay từ lúc bắt đầu (trước cả lần đọc lại): không làm gì.
      if (control.stopped) return { ...base, ok: true, stopped: true, [done]: 0, requested: plan.items.length };

      // Kiểm tra điều kiện gửi (vd cầu nối trang đã nạp chưa) TRƯỚC mọi lần đọc / POST: lỗi thì không gửi gì, không tính là đã gửi POST.
      if (spec.preflight) {
        const problem = await spec.preflight(deps);
        if (problem) return { ...base, error: problem };
      }

      // Ngay sau khi user xác nhận, trước lô đầu: đọc LẠI và chỉ gửi phần giao giữa kế hoạch với bản nháp mới (spec.fresh quyết định thế nào là "giao").
      const fresh = await spec.fresh(deps, plan);
      shrunk = fresh.shrunk;
      batches = buildIdBatches(fresh.toSend, batchSize, spec.verb);
      planned = new Set(fresh.toSend);
      base.totalBatches = batches.length;
      maxLock = deps.lockRefusalCapOverride ?? Math.min(fresh.toSend.length + 1, 200);   // lockRefusalCapOverride: chỉ để test ép trần thấp
      if (fresh.toSend.length === 0) return { ...base, ok: true, shrunk, [done]: 0, requested: 0, remainingTotal: fresh.total };

      const url = `${ORIGIN}${spec.api}?${spec.query ? `${spec.query}&` : ""}${cdsQuery(cds)}`;
      let failure = null;          // lô lỗi / chưa xác nhận / lỗi mạng: { i, reason }
      for (let i = 0; i < batches.length; i++) {
        if (control.stopped) { stopped = true; break; }
        if (i > 0) {
          await control.wait(sleep, delay());
          if (control.stopped) { stopped = true; break; }
        }
        // Trước MỖI lô: nơi giao việc (Hub) còn muốn lượt này chạy không? spec.beforeBatch(deps, plan, i) → chuỗi lý do (dừng như bấm Dừng) hoặc null. Ném / lỗi → dừng (phía an toàn).
        if (spec.beforeBatch) {
          let why = null;
          try { why = await spec.beforeBatch(deps, plan, i); } catch (e) { why = `không kiểm được yêu cầu trước lô ${i + 1}: ${e?.message || e}`; }
          if (why) {
            if (postsIssued === 0) return { ...base, shrunk, stopReason: why, error: why };   // chưa gửi gì: huỷ gọn, không đọc lại
            stopped = true;
            base.stopReason = why;
            break;
          }
        }
        // Trước MỖI lô: shop vẫn là shop đã xác nhận? Đổi → dừng ngay, không gửi nữa, không đồng bộ (dữ liệu shop khác).
        try {
          const now = await readShopInfo(deps.fetchJson, cds);
          if (now.shopId !== plan.shopId) {
            return {
              ...base, sentAny: postsIssued > 0, postsIssued, shrunk, shopChanged: true, skipSync: true,
              error: `shop đã đổi giữa lượt — dừng (lúc đọc ${plan.shopId}, bây giờ ${now.shopId}); đã gửi ${postsIssued} POST cho shop ${plan.shopId}; ` +
                "không gửi các lô sau, không đồng bộ shop mới",
            };
          }
        } catch (e) {
          failure = { i, reason: `không kiểm được shop trước lô: ${e?.message || e}` };
          break;
        }
        progress({ done: i, total: batches.length, stopping: false, text: `Đang ${spec.verb} lô ${i + 1}/${batches.length} (${batches[i].length} ${noun})… Đừng đóng hay F5 tab này.` });
        postsIssued++;
        for (const id of batches[i]) attempted.add(id);   // tính TRƯỚC khi chờ phản hồi
        const daDanhDau = batches[i].filter((id) => explicitFailed.has(id));   // dấu "Shopee từ chối" của lần khoá trước (lô bổ sung): lô này được GỬI nên dấu hết nghĩa — lỗi mạng / 5xx để lại "chưa kết luận" như lô thường
        for (const id of daDanhDau) explicitFailed.delete(id);
        let r;
        try {
          r = await postJson(url, spec.body(batches[i]));
        } catch (e) {
          if (e instanceof GuardBlockedError) {   // bị chặn TRƯỚC khi gửi: không tính là đã gửi POST, id lô này không vào danh sách "đã gửi"
            postsIssued--;
            for (const id of batches[i]) attempted.delete(id);
            for (const id of daDanhDau) explicitFailed.add(id);   // chưa gửi thật: trả lại dấu
            failure = { i, reason: e.message };
            break;
          }
          failure = { i, reason: `lỗi mạng: ${describeErr(e)} — chưa rõ lô này đã ${spec.verb} chưa` };
          break;
        }
        if (i === 0) log?.(`${spec.logLabel} lô 1 response (HTTP ${r.status}): ${trunc(r.json)}`);
        const o = spec.outcome(r.status, r.json, batches[i]);
        if (!o.ok && spec.lockRefusal) {
          let locks = null;
          try { locks = spec.lockRefusal(r.status, r.json, batches[i]); } catch (_) { locks = null; }
          if (locks) {
            const h = await handleLock(i, locks);
            if (h.ret) return h.ret;
            if (h.failure) { failure = h.failure; break; }
            if (h.stop) break;
            if (stopped) break;
            continue;
          }
        }
        if (!o.ok) { if (o.definite === true) for (const id of batches[i]) explicitFailed.add(id); failure = { i, reason: (r.status === 429 || r.status === 403) ? `${o.reason} [lệnh: ${apiPathOf(url)}]` : o.reason }; base.failedIds.push(...o.failedIds); break; }   // NỐI thêm: không làm mất id lỗi của các lô trước
        base.sentBatches++;
        base.sentIds += batches[i].length;
        if (o.failedIds.length > 0) base.failedIds.push(...o.failedIds);
      }
      // Chưa gửi POST nào và không bị dừng: không có gì để xác nhận.
      if (postsIssued === 0 && !stopped) return { ...base, shrunk, error: failure ? `Dừng do lỗi lô ${failure.i + 1}/${batches.length} (${failure.reason}) — chưa gửi POST nào` : "không gửi lô nào" };
      return await finalize(failure);
    } catch (e) {
      const typedMismatch = e instanceof ConfirmMismatchError;
      const raw = e instanceof SyncError ? (e.message || String(e)) : describeErr(e);
      const message = e instanceof SyncError ? raw : `lỗi: ${raw}`;
      // Lỗi bất ngờ SAU khi đã gửi POST: vẫn đọc lại để báo số thật + để người gọi đồng bộ lại.
      if (postsIssued > 0) {
        const r = await finalize({ i: base.sentBatches, reason: `lỗi bất ngờ: ${raw}` }).catch(() => null);
        if (r) return r;
      }
      return { ...base, typedMismatch, sentAny: postsIssued > 0, postsIssued, shrunk, error: message };
    }
  };

  /**
   * Bước 2 của xoá: `plan` = kết quả prepareDeleteDrafts; `typed` = chữ user gõ. Kiểm số gõ → đọc LẠI hết bản nháp + live (shop đổi → huỷ) và chỉ lấy phần
   * giao giữa kế hoạch với bản nháp mới, trừ id đã lên live (ít hơn kế hoạch thì báo rõ nhưng vẫn xoá phần giao) → các bước còn lại ở runWriteBatches.
   * Kết quả có thêm `deleted` (số id đã gửi mà đọc lại không còn). deps: fetchJson, postJson, cds, sleep, random, log, progress({done,total,text}), control.
   */
  const deleteSpec = {
    doneKey: "deleted", api: API.deleteDraft, verb: "xoá", did: "đã mất", logLabel: "delete_product",
    prepare: (plan, typed, deps) => {
      if (!plan || !Array.isArray(plan.items) || !Number.isSafeInteger(plan.shopId)) throw new SyncError("chưa có kế hoạch xoá — đọc danh sách bản nháp lại");
      if (plan.items.length === 0) throw new SyncError("không có bản nháp nào để xoá");
      if (!confirmMatches(typed, plan.items.length)) {
        throw new ConfirmMismatchError(`số gõ vào (${JSON.stringify(String(typed ?? ""))}) không khớp số bản nháp (${plan.items.length}) của shop ${plan.shopName ?? ""} (shop_id ${plan.shopId}) — không xoá gì`);
      }
      if (typeof deps.cds !== "string" || !deps.cds) throw new SyncError("không đọc được cookie SPC_CDS — không xoá");
      buildDeleteBatches(plan.items.map((i) => i.id));         // kiểm id của kế hoạch NGAY (kế hoạch bị tráo → ném, không gửi gì)
    },
    body: (ids) => ({ unpublished_ids: ids }),
    outcome: (status, json) => deleteOutcome(status, json),
    fresh: async (deps, plan) => {
      const fresh = await readDrafts(deps, true);
      if (fresh.shop.shopId !== plan.shopId) {
        throw new SyncError(`shop đã đổi (lúc đọc ${plan.shopId}, bây giờ ${fresh.shop.shopId}) — huỷ, không xoá gì`);
      }
      const freshDraft = new Set(fresh.items.map((i) => i.id));
      const planIds = plan.items.map((i) => i.id);
      const toSend = planIds.filter((id) => freshDraft.has(id) && !fresh.liveIds.has(id));
      let shrunk = null;
      if (toSend.length < planIds.length) {
        shrunk = {
          planned: planIds.length, toSend: toSend.length,
          notInDrafts: planIds.filter((id) => !freshDraft.has(id)).length, nowLive: planIds.filter((id) => fresh.liveIds.has(id)).length,
        };
        deps.log?.(`xoá bản nháp: kế hoạch ${shrunk.planned} → chỉ gửi ${shrunk.toSend} (không còn trong bản nháp: ${shrunk.notInDrafts}, đã lên live: ${shrunk.nowLive})`);
      }
      return { toSend, shrunk, total: fresh.items.length };
    },
  };
  const deleteDrafts = (deps, plan, typed) => runWriteBatches(deps, plan, deleteSpec, typed);

  // ══ Hiển thị (đăng) tất cả bản nháp — extension LÁI GIAO DIỆN Seller Centre, KHÔNG gọi API publish_product ══════════════════════════════════════════════
  // Trước đây POST publish_product theo lô 100 qua cầu nối nhưng Shopee trả HTTP 429 dù nghỉ 5–10 giây. Bây giờ: ở trang Bản nháp tick "Chọn tất cả" → bấm nút "Hiển thị" của chính Shopee →
  // Shopee tự tải lại / làm mới danh sách → lặp lại tới khi hết. Trạng thái lượt chạy nằm trong sessionStorage của TAB (sống qua lần tải lại trang), phần thuần ở đây:
  // bộ chuyển DOM (makeDraftListUi), MỘT bước (publishUiStep) và vòng lặp (runPublishUi) nhận adapter + sleep + đồng hồ nên test được bằng DOM giả.

  const PUBLISH_FLAG_MASK = 1 | 2 | 4 | 8 | 16;
  /** validation_flag có ĐỦ 5 bit (cơ bản 1, bán hàng 2, hình ảnh 4, vận chuyển 8, khác 16 — computedProcessStatus của Seller Centre): (flag & 31) === 31.
   *  Thiếu / không phải số → không đăng được (bỏ qua, không đoán). Dùng cho kế hoạch gắn video. */
  const publishableFlag = (flag) => typeof flag === "number" && Number.isFinite(flag) && flag >= 0 && Number.isInteger(flag) && (flag % 32) === PUBLISH_FLAG_MASK;

  /** Selector của trang Bản nháp (đã chụp từ trang thật, Vue + "eds"). Nút "Xóa" / "Ẩn" cùng thanh KHÔNG bao giờ được bấm: nút Hiển thị chỉ nhận theo ĐÚNG chữ + class primary. */
  const DRAFT_UI = Object.freeze({
    path: "/portal/product/list/unpublished/draft",
    header: ".draft-product-list-table-header label.eds-checkbox.product-checkbox",
    headerBox: ".draft-product-list-table-header label.eds-checkbox.product-checkbox input.eds-checkbox__input",
    row: ".draft-product-list-table-row",
    rowBox: ".product-checkbox input.eds-checkbox__input",
    rowLink: "a[href^=\"/portal/product/unpublished/\"]",
    rowAction: ".draft-product-list-table-action button",
    popover: ".eds-popover",
    popoverContent: ".eds-popover__content",
    loading: ".eds-table__loading",
    empty: ".eds-table__empty",
    footer: ".fix-footer",
    selectedCount: ".fix-footer .fix-selected-text .count",
    footerButtons: ".fix-footer .fix-operation button",
    publishText: "Hiển thị",
    primaryClass: "eds-button--primary",
    modal: ".eds-modal",
    modalButton: "button",
    modalClose: ".eds-modal__close",
    notice: ".eds-message, .eds-toast, .eds-notification",
    pagerNext: ".eds-pagination.product-list-pagination .eds-pager__button-next",
    pagerPrev: ".eds-pagination.product-list-pagination .eds-pager__button-prev",
  });
  /** Tham số của lượt hiển thị bằng giao diện (đơn vị mili giây). */
  const PUBLISH_UI = Object.freeze({
    readyTimeoutMs: 45_000,    // chờ bảng tải xong (có dòng hoặc chữ "Không có dữ liệu")
    selectTimeoutMs: 8_000,    // chờ tick xong / thanh dưới hiện
    buttonTimeoutMs: 3_000,    // chờ nút Hiển thị của thanh dưới hết mờ sau khi tick
    modalWaitMs: 4_000,        // sau khi bấm Hiển thị: chờ hộp thoại xác nhận
    modalNextMs: 2_500,        // sau khi bấm nút trong hộp: chờ hộp kế tiếp (hộp kết quả)
    refreshTimeoutMs: 60_000,  // chờ Shopee làm mới danh sách (không thấy → vòng không tiến triển)
    pageTimeoutMs: 20_000,     // chờ danh sách đổi sau khi bấm trang sau
    pollMs: 300,
    settleMs: 500,
    walkSettleMs: 800,         // chọn dần: nghỉ sau mỗi lần tick (trang 100 dòng cập nhật chậm) trước khi đọc nút thanh dưới
    confirmMs: 1200,           // nút sáng rồi vẫn đọc lại sau chừng này để chắc không phải trạng thái cũ
    maxRounds: 500,
    noProgressStop: 2,         // chừng này vòng LIÊN TIẾP không SP nào rời danh sách thì dừng
    repeatLimit: 3,            // cùng một bộ id bị bấm quá chừng này lần thì dừng
    maxModals: 3,
    maxAgeMs: 30 * 60_000,     // trạng thái lượt chạy cũ hơn thế (không hoạt động) thì bỏ
    logTail: 30,
  });
  const PUBLISH_RUN_KEY = "seller-sync-ui-publish-run";
  const DRAFT_LIST_URL = `${ORIGIN}${DRAFT_UI.path}`;
  /** URL này có đúng là trang Bản nháp (danh sách) của Seller Centre không (bỏ query / hash / dấu / cuối)? */
  const isDraftListUrl = (url) => {
    try {
      const u = new URL(String(url));
      return u.origin === ORIGIN && u.pathname.replace(/\/+$/, "") === DRAFT_UI.path;
    } catch (_) { return false; }
  };

  /** Đọc hạn mức đăng bán của shop (GET, chỉ đọc). Trả { ok:true, limit, used, left } hoặc { ok:false, reason } — KHÔNG BAO GIỜ ném (lỗi / 429 / code ≠ 0 / thiếu trường → không rõ). */
  const readPublishQuota = async (fetchJson, cds) => {
    try {
      if (typeof cds !== "string" || !cds) return { ok: false, reason: "không đọc được cookie SPC_CDS" };
      const json = await fetchJson(`${ORIGIN}${API.productCountLimit}?${cdsQuery(cds)}`);
      if (!isObj(json) || json.code !== 0) return { ok: false, reason: `Shopee trả code ${isObj(json) ? json.code : "?"}` };
      const d = json.data;
      const used = isObj(d) ? d.current_published : null;
      const limit = isObj(d) ? d.publish_limit : null;
      if (typeof used !== "number" || !Number.isFinite(used) || used < 0) return { ok: false, reason: "thiếu current_published" };
      if (typeof limit !== "number" || !Number.isFinite(limit) || limit < 50) return { ok: false, reason: "thiếu / không tin publish_limit" };
      return { ok: true, limit, used, left: Math.max(0, limit - used) };
    } catch (e) {
      return { ok: false, reason: String(e?.message || e) };
    }
  };
  /** Chữ báo giới hạn shop cho hộp xác nhận (quota = kết quả readPublishQuota hoặc null). */
  const publishQuotaText = (q) => {
    if (!q || !q.ok) return "(không đọc được giới hạn shop — sẽ dựa vào nút Hiển thị của Shopee)";
    if (q.left <= 0) return `Shop đã hết suất (${q.used}/${q.limit}) — không hiển thị được thêm SP nào.`;
    return `Giới hạn shop: ${q.limit} SP, đang dùng ${q.used}, còn trống ${q.left} → lượt này hiển thị tối đa ${q.left} SP.`;
  };

  /** Trạng thái một lượt hiển thị (lưu sessionStorage của tab, sống qua tải lại trang). */
  const newPublishRun = (now, shopId = null) => ({
    v: 1, active: true, startedAt: now, updatedAt: now, round: 0, clicks: 0, removed: 0, lastIds: [], noProgress: 0, stopRequested: false,
    navigating: false, shopId, before: null, lastNote: null, clicked: {}, log: [], quota: null, quotaBase: 0,
  });
  /** Đọc lại chuỗi đã lưu: trả trạng thái còn dùng được (đúng dạng, đang hoạt động, không quá PUBLISH_UI.maxAgeMs kể từ lần cập nhật cuối) hoặc null. */
  const parsePublishRun = (raw, now) => {
    if (typeof raw !== "string" || !raw) return null;
    let v;
    try { v = JSON.parse(raw); } catch (_) { return null; }
    if (!isObj(v) || v.v !== 1 || v.active !== true) return null;
    const num = (x) => typeof x === "number" && Number.isFinite(x);
    if (!num(v.startedAt) || !num(v.updatedAt) || !num(v.round) || !num(v.clicks) || !Array.isArray(v.lastIds) || !Array.isArray(v.log)) return null;
    if (now - v.updatedAt > PUBLISH_UI.maxAgeMs || v.updatedAt - now > 60_000) return null;
    return {
      ...v, removed: num(v.removed) ? v.removed : 0, noProgress: num(v.noProgress) ? v.noProgress : 0, stopRequested: v.stopRequested === true, navigating: v.navigating === true,
      lastIds: v.lastIds.filter((id) => toId(id) !== null), clicked: isObj(v.clicked) ? v.clicked : {}, before: isObj(v.before) ? v.before : null,
      quota: isObj(v.quota) && num(v.quota.limit) && num(v.quota.used) && num(v.quota.left) ? v.quota : null, quotaBase: num(v.quotaBase) ? v.quotaBase : 0,
      lastNote: typeof v.lastNote === "string" ? v.lastNote : null, shopId: v.shopId ?? null, log: v.log.filter((l) => typeof l === "string"),
    };
  };

  /**
   * Bộ chuyển DOM của trang Bản nháp (selector trong DRAFT_UI). env = { document, getComputedStyle? } — truyền vào để test bằng DOM giả.
   * Chỉ dùng: querySelector(All), textContent, className, disabled, checked, name, click(), closest(), getClientRects() (nếu có).
   */
  const makeDraftListUi = (env) => {
    const doc = env.document;
    const visible = (el) => (typeof el.getClientRects === "function" ? el.getClientRects().length > 0 : !el.hidden);
    const all = (sel, root = doc) => [...root.querySelectorAll(sel)];
    const one = (sel, root = doc) => root.querySelector(sel) ?? null;
    const computedOf = (el) => {
      try {
        const gcs = env.getComputedStyle ?? doc.defaultView?.getComputedStyle?.bind(doc.defaultView);
        return typeof gcs === "function" ? gcs(el) : null;
      } catch (_) { return null; }
    };
    /** Phần tử có DIỆN TÍCH thật trên màn hình (rộng > 0 và cao > 0, không display:none / visibility:hidden / opacity 0)? Hộp thoại Shopee luôn gắn sẵn trong DOM với cao 0 nên getClientRects() không đủ. Không có getBoundingClientRect (DOM giả cũ) → quay về visible. */
    const hasArea = (el) => {
      if (!visible(el)) return false;
      if (typeof el.getBoundingClientRect === "function") {
        const r = el.getBoundingClientRect();
        if (!(r && r.width > 0 && r.height > 0)) return false;
      }
      const cs = computedOf(el);
      if (cs && (cs.display === "none" || cs.visibility === "hidden" || Number(cs.opacity) === 0)) return false;
      return true;
    };
    /** Hộp thoại mở thật: chính nó có diện tích, hoặc có phần tử con (hộp / nội dung / nút) có diện tích. Lớp phủ .eds-modal__mask không tính. */
    const modalOpen = (m) => {
      if (!visible(m)) return false;
      if (hasArea(m)) return true;
      return all(".eds-modal__box, .eds-modal__container, .eds-modal__content, button", m).some(hasArea);
    };
    const classes = (el) => String(el?.className ?? "").split(/\s+/).filter(Boolean);
    /** Mờ khi disabled, token class "disabled" / "eds-button--disabled" / "eds-checkbox--disabled", attribute disabled, hoặc aria-disabled. Khớp từng token, không includes cả chuỗi className. */
    const isDisabled = (el) => el.disabled === true || classes(el).includes("disabled") || classes(el).includes("eds-button--disabled") || classes(el).includes("eds-checkbox--disabled") ||
      (typeof el.getAttribute === "function" && (el.getAttribute("disabled") !== null && el.getAttribute("disabled") !== undefined)) ||
      (typeof el.getAttribute === "function" && el.getAttribute("aria-disabled") === "true");
    /** Lý do Shopee ghi ở popover quanh nút (nút mờ): chữ của .eds-popover__content trong cùng .eds-popover, hoặc null. */
    const reasonOf = (btn) => {
      let pop = null;
      try { pop = typeof btn.closest === "function" ? btn.closest(DRAFT_UI.popover) : null; } catch (_) { pop = null; }
      if (!pop) return null;
      for (const c of all(DRAFT_UI.popoverContent, pop)) { const t = normText(c.textContent); if (t) return t; }
      return null;
    };
    const actionOf = (btn) => ({ el: btn, enabled: !isDisabled(btn), reason: reasonOf(btn) });
    const publishBtn = (btns) => btns.find((b) => normText(b.textContent) === DRAFT_UI.publishText && classes(b).includes(DRAFT_UI.primaryClass) && visible(b)) ?? null;
    /** Nút Xóa của thanh dưới: ĐÚNG chữ "Xóa" (không "Xoá" / "Ẩn" / "Hiển thị"), đang hiện. Không đòi class primary — nút thật là eds-button--normal. */
    const deleteBtn = (btns) => btns.find((b) => normText(b.textContent) === "Xóa" && visible(b)) ?? null;
    const ui = {
      /** Bảng đang tải? */
      loading: () => all(DRAFT_UI.loading).some(visible),
      /** Bảng báo trống ("Không có dữ liệu")? */
      empty: () => all(DRAFT_UI.empty).some(visible),
      /** Các dòng đang hiện: { id, row, input, label, checked, boxDisabled, sku, action: { el, enabled, reason } | null }. boxDisabled: ô tick (input hoặc label) đang khóa; không có input → false. */
      rows: () => all(DRAFT_UI.row).filter(visible).map((row) => {
        const input = one(DRAFT_UI.rowBox, row);
        let id = input ? toId(input.name ?? (typeof input.getAttribute === "function" ? input.getAttribute("name") : null)) : null;
        if (id === null) {
          const href = one(DRAFT_UI.rowLink, row)?.getAttribute?.("href") ?? "";
          const m = /\/portal\/product\/unpublished\/(\d+)/.exec(href);
          id = m ? toId(m[1]) : null;
        }
        const btn = all(DRAFT_UI.rowAction, row).find((b) => normText(b.textContent) === DRAFT_UI.publishText) ?? null;
        const delAct = all(DRAFT_UI.rowAction, row).find((b) => normText(b.textContent) === "Xóa") ?? null;
        let label = input;
        try { label = (typeof input?.closest === "function" ? input.closest("label") : null) ?? input; } catch (_) { label = input; }
        const boxDisabled = Boolean(input) && (isDisabled(input) || (Boolean(label) && isDisabled(label)));
        return { id, row, input, label, checked: input?.checked === true, boxDisabled, sku: normText(one(".product-sku", row)?.textContent) || null, action: btn ? actionOf(btn) : null, deleteAction: delAct ? actionOf(delAct) : null };
      }),
      /** Số dòng + tổng "N Sản Phẩm" nếu đọc được (total null nếu không thấy). */
      draftCount: () => {
        let total = null;
        try {
          // Ưu tiên phần tử LÁ có chữ đúng "2.527 Sản Phẩm" (trên bảng); không có thì tìm trong cả trang nhưng PHÂN BIỆT HOA THƯỜNG để không dính nút "Thêm 1 sản phẩm mới".
          const leaf = all("*").find((el) => (el.children?.length ?? 0) === 0 && /^\d[\d.]*\s+Sản Phẩm$/.test(normText(el.textContent)));
          const m = leaf ? /^(\d[\d.]*)/.exec(normText(leaf.textContent)) : /(\d[\d.,]*)\s*Sản Phẩm/.exec(String(doc.body?.textContent ?? ""));
          if (m) { const n = Number(m[1].replace(/[.,]/g, "")); total = Number.isSafeInteger(n) ? n : null; }
        } catch (_) { total = null; }
        return { total, rows: ui.rows().length };
      },
      /** Dấu vân tay danh sách (id các dòng) — đổi nghĩa là danh sách đã làm mới / đổi trang. */
      signature: () => ui.rows().map((r) => r.id ?? "?").join(","),
      /** Tick / bỏ tick "Chọn tất cả" ở đầu bảng (bấm vào nhãn). false nếu không thấy. */
      clickHeader: () => {
        const el = all(DRAFT_UI.header).find(visible);
        if (!el) return false;
        el.click();
        return true;
      },
      /** Bấm nhãn tick của MỘT dòng. */
      clickRow: (r) => { if (!r?.label) return false; r.label.click(); return true; },
      /** Thanh dưới: { shown, selected, button: { el, enabled, reason } | null }. button = nút "Hiển thị" (đúng chữ + class primary) trong .fix-operation. */
      footer: () => {
        const f = one(DRAFT_UI.footer);
        const shown = Boolean(f) && visible(f);
        const sel = parseInt(normText(one(DRAFT_UI.selectedCount)?.textContent), 10);
        const btn = shown ? publishBtn(all(DRAFT_UI.footerButtons)) : null;
        return { shown, selected: Number.isFinite(sel) ? sel : null, button: btn ? actionOf(btn) : null };
      },
      /** Bấm nút Hiển thị của thanh dưới: CHỈ khi tìm được đúng nút (chữ "Hiển thị" + primary) và nó không mờ. */
      clickFooterPublish: () => {
        const f = ui.footer();
        if (!f.button || !f.button.enabled) return false;
        f.button.el.click();
        return true;
      },
      /** Thanh dưới cho lượt xoá: button = nút chữ đúng "Xóa" (không primary) trong .fix-operation. */
      footerDelete: () => {
        const f = one(DRAFT_UI.footer);
        const shown = Boolean(f) && visible(f);
        const sel = parseInt(normText(one(DRAFT_UI.selectedCount)?.textContent), 10);
        const btn = shown ? deleteBtn(all(DRAFT_UI.footerButtons)) : null;
        return { shown, selected: Number.isFinite(sel) ? sel : null, button: btn ? actionOf(btn) : null };
      },
      /** Bấm nút Xóa của thanh dưới: CHỈ khi tìm được đúng chữ "Xóa" đang hiện và nó không mờ. Không bấm Ẩn / Hiển thị. */
      clickFooterDelete: () => {
        const f = ui.footerDelete();
        if (!f.button || !f.button.enabled) return false;
        f.button.el.click();
        return true;
      },
      /** Hộp thoại đang hiện (cái cuối): { el, text, buttons: [{ el, text, primary, disabled }], close } hoặc null. */
      modal: () => {
        const m = all(DRAFT_UI.modal).filter(modalOpen).pop();
        if (!m) return null;
        return {
          el: m, text: normText(m.textContent),
          buttons: all(DRAFT_UI.modalButton, m).filter(hasArea).map((el) => ({ el, text: normText(el.textContent), primary: classes(el).includes(DRAFT_UI.primaryClass), disabled: isDisabled(el) })),
          close: all(DRAFT_UI.modalClose, m).find(hasArea) ?? null,
        };
      },
      clickModalButton: (b) => { if (!b?.el) return false; b.el.click(); return true; },
      /** Chữ thông báo nhanh (toast) đang hiện, hoặc null. */
      notice: () => all(DRAFT_UI.notice).filter(hasArea).map((el) => normText(el.textContent)).find(Boolean) ?? null,
      /** Câu «exceeds shop listing limit» trên chữ ĐANG HIỆN. Chỉ xét phần tử khi chính nó và mọi tổ tiên đều hasArea (không có parentElement thì chỉ chính nó). Chữ đang hiện = text node của chính nó + chữ đang hiện của con cũng hasArea; con không hasArea thì bỏ. Không có childNodes (thanh giả một nút) → textContent của chính nó. Nhiều phần tử khớp → chữ ngắn nhất, cắt 300. Không thấy → null. */
      shopListingLimit: () => {
        const re = /exceeds shop listing limit/i;
        const shownChain = (el) => {
          for (let cur = el; cur; cur = cur.parentElement ?? null) {
            if (!hasArea(cur)) return false;
          }
          return true;
        };
        const shownRaw = (el) => {
          const nodes = el.childNodes;
          if (nodes == null) return String(el.textContent ?? "");
          let raw = "";
          for (const node of nodes) {
            if (node.nodeType === 3) raw += String(node.textContent ?? "");
            else if (node.nodeType === 1 && hasArea(node)) raw += shownRaw(node);
          }
          return raw;
        };
        let best = null;
        for (const el of all("*")) {
          if (!shownChain(el)) continue;
          const t = normText(shownRaw(el));
          if (!re.test(t)) continue;
          if (best === null || t.length < best.length) best = t;
        }
        return best === null ? null : best.slice(0, 300);
      },
      /** Bấm "trang sau" (SPA, không tải lại) nếu còn và không mờ. */
      nextPage: () => {
        const el = one(DRAFT_UI.pagerNext);
        if (!el || !visible(el) || isDisabled(el)) return false;
        el.click();
        return true;
      },
      /** Bấm "trang trước" nếu còn và không mờ. Cùng luật enabled với nextPage. Chỉ vòng xoá gọi khi bảng đang hiện trống. */
      prevPage: () => {
        const el = one(DRAFT_UI.pagerPrev);
        if (!el || !visible(el) || isDisabled(el)) return false;
        el.click();
        return true;
      },
    };
    return ui;
  };

  const MODAL_DANGER = /(^|\s)(xóa|xoá|ẩn|huỷ|hủy|hủy bỏ|huỷ bỏ|cancel|delete|hide|remove)(\s|$)/i;
  const MODAL_DANGER_TEXT = /xóa|xoá|\bdelete\b/i;
  const MODAL_CONFIRM = /^(xác nhận|hiển thị|đồng ý|ok|tiếp tục|đăng|đã hiểu|đóng|xong|got it)$/i;
  const MODAL_CLOSE = /^(đóng|ok|đã hiểu|xong|close|got it)$/i;
  /** Chọn nút AN TOÀN để bấm trong hộp thoại: nút primary có chữ xác nhận (Xác nhận / Hiển thị / Đồng ý / OK…), hoặc nút đóng; không bao giờ nút Xóa / Ẩn / Huỷ. Hộp có chữ "xoá" → { danger:true }. */
  const pickModalButton = (m) => {
    if (MODAL_DANGER_TEXT.test(m.text)) return { danger: true, btn: null };
    const ok = m.buttons.filter((b) => !b.disabled && !MODAL_DANGER.test(b.text));
    const confirm = ok.find((b) => b.primary && MODAL_CONFIRM.test(b.text));
    if (confirm) return { danger: false, btn: confirm };
    const close = ok.find((b) => MODAL_CLOSE.test(b.text));
    if (close) return { danger: false, btn: close };
    if (m.close) return { danger: false, btn: { el: m.close, text: "×", primary: false, disabled: false } };
    return { danger: false, btn: null };
  };

  /** Chờ fn() trả giá trị thật tối đa timeoutMs (đo bằng deps.now, nghỉ deps.sleep); hết hạn / bị dừng → null. */
  const pollUntil = async (deps, fn, timeoutMs) => {
    const t0 = deps.now();
    for (;;) {
      if (deps.aborted?.()) return null;
      const v = await fn();
      if (v) return v;
      if (deps.now() - t0 >= timeoutMs) return null;
      await deps.sleep(PUBLISH_UI.pollMs);
    }
  };
  /** Nghỉ ms nhưng thoát ngay khi bị dừng (cắt nhỏ từng 500 ms). */
  const sleepAbortable = async (deps, ms) => {
    for (let left = ms; left > 0 && !deps.aborted?.(); left -= 500) await deps.sleep(Math.min(500, left));
  };
  /** Bảng đã tải xong: "rows" (có dòng) / "empty" / null (hết hạn). */
  const waitListReady = (deps, timeoutMs) => pollUntil(deps, () => {
    if (deps.ui.loading()) return null;
    if (deps.ui.rows().length > 0) return "rows";
    return deps.ui.empty() ? "empty" : null;
  }, timeoutMs);

  /** Ghi trạng thái (cập nhật updatedAt + lưu) và log một dòng (giữ PUBLISH_UI.logTail dòng cuối). `label` chỉ để phân biệt dòng log (hiển thị / xoá). */
  const touchRun = (deps, run) => { run.updatedAt = deps.now(); deps.save?.(run); };
  const sayRun = (deps, run, text, label = "hiển thị bản nháp (giao diện)") => {
    run.log.push(`${new Date(deps.now()).toISOString().slice(11, 19)} ${text}`);
    if (run.log.length > PUBLISH_UI.logTail) run.log.splice(0, run.log.length - PUBLISH_UI.logTail);
    deps.log?.(`${label}: ${text}`);
    deps.progress?.(text);
    touchRun(deps, run);
  };
  const finish = (ok, reason, extra = {}) => ({ end: { ok, reason, stopped: false, ...extra } });

  /** Tick (want = true) hoặc bỏ tick (false) TẤT CẢ dòng của trang bằng nhãn "Chọn tất cả" (tối đa 3 lần bấm). true nếu đạt. */
  const setAllChecked = async (deps, want) => {
    const state = () => { const rs = deps.ui.rows(); return rs.length > 0 && rs.every((r) => r.checked === want); };
    for (let i = 0; i < 3; i++) {
      if (deps.aborted?.()) return false;
      const rs = deps.ui.rows();
      if (rs.length === 0) return false;
      if (want ? rs.every((r) => r.checked) : rs.every((r) => !r.checked)) return true;
      if (!deps.ui.clickHeader()) return false;
      if (await pollUntil(deps, state, PUBLISH_UI.selectTimeoutMs)) return true;
    }
    const rs = deps.ui.rows();
    return rs.length > 0 && (want ? rs.every((r) => r.checked) : rs.every((r) => !r.checked));
  };

  /** Xử lý hộp thoại sau khi bấm Hiển thị: ghi chữ vào run.lastNote; hộp xác nhận → bấm nút primary MỘT lần; hộp chỉ báo kết quả → đóng. Trả { danger } nếu hộp có chữ "xoá". */
  const handleModals = async (deps, run) => {
    let waitMs = PUBLISH_UI.modalWaitMs;
    let lastText = null;
    for (let handled = 0; handled < PUBLISH_UI.maxModals; handled++) {
      const m = await pollUntil(deps, () => deps.ui.modal(), waitMs);
      if (!m) return { danger: false };
      if (m.text === lastText) { sayRun(deps, run, "Hộp thoại vẫn còn sau khi bấm — bỏ qua."); return { danger: false }; }
      lastText = m.text;
      run.lastNote = m.text.length > 300 ? m.text.slice(0, 300) : m.text;
      sayRun(deps, run, `Hộp thoại: ${run.lastNote}`);
      const pick = pickModalButton(m);
      if (pick.danger) return { danger: true };
      if (!pick.btn) { sayRun(deps, run, "Hộp thoại không có nút an toàn để bấm — bỏ qua."); return { danger: false }; }
      sayRun(deps, run, `Bấm "${pick.btn.text}" trong hộp thoại.`);
      deps.ui.clickModalButton(pick.btn);
      await deps.sleep(PUBLISH_UI.settleMs);
      waitMs = PUBLISH_UI.modalNextMs;
    }
    return { danger: false };
  };

  /** Sau khi bấm: chờ danh sách làm mới — đã thấy "đang tải" rồi tải xong, hoặc dấu vân tay đổi, hoặc bảng trống. true / false (hết hạn). */
  const waitRefreshed = async (deps, sigBefore, timeoutMs) => {
    let sawLoading = false;
    const ok = await pollUntil(deps, () => {
      if (deps.ui.loading()) { sawLoading = true; return null; }
      const sig = deps.ui.signature();
      if (sig === "") return deps.ui.empty() ? true : null;
      if (sig !== sigBefore) return true;
      return sawLoading ? true : null;
    }, timeoutMs);
    if (ok) await deps.sleep(PUBLISH_UI.settleMs);
    return Boolean(ok);
  };

  /**
   * MỘT vòng: (1) kiểm tiến triển của lần bấm trước (run.lastIds so với các dòng đang hiện) (2) nghỉ 5–10 giây (3) tick + bấm Hiển thị (4) xử lý hộp thoại (5) chờ danh sách làm mới.
   * Thấy câu «exceeds shop listing limit» trên phần tử đang hiện thì dừng ngay (sau bước 1, ngay sau cú bấm, và trong lúc chờ làm mới) — không tick / không bấm vòng sau.
   * Trả { end: null } (còn vòng sau) hoặc { end: { ok, reason, stopped } }. Mọi thay đổi trạng thái đi qua `run` và được lưu bằng deps.save (sống qua tải lại trang).
   * deps: ui (makeDraftListUi), sleep, now, random, aborted(), save(run), log, progress.
   */
  const publishUiStep = async (deps, run) => {
    const { ui } = deps;
    /** Dừng: nếu bảng đang ở trạng thái đọc được thì tính nốt số SP của lần bấm trước đã rời danh sách (để tóm tắt đúng), rồi kết thúc. */
    const stopped = () => {
      if (run.lastIds.length > 0 && !ui.loading() && (ui.rows().length > 0 || ui.empty())) {
        const present = new Set(ui.rows().map((r) => r.id));
        run.removed += run.lastIds.filter((id) => !present.has(id)).length;
        run.lastIds = [];
      }
      return { end: { ok: true, reason: "đã dừng theo yêu cầu", stopped: true } };
    };
    const halted = () => deps.aborted?.() === true || run.stopRequested === true;
    /** Thanh vượt hạn niêm yết đang hiện. lastIds còn (bước 1 vòng sau chưa cộng) thì cộng id đã rời list, không cộng id vẫn còn, rồi xóa lastIds. lastIds rỗng thì không cộng lại. ok = removed > 0. */
    const finishListingLimit = (text) => {
      run.lastNote = text;
      if (run.lastIds.length > 0) {
        const present = new Set(ui.rows().map((r) => r.id));
        run.removed += run.lastIds.filter((id) => !present.has(id)).length;
        run.lastIds = [];
      }
      return finish(run.removed > 0, `Shopee không cho hiển thị: ${text}`);
    };
    if (halted()) return stopped();
    if (run.round >= PUBLISH_UI.maxRounds) return finish(false, `đã đạt trần ${PUBLISH_UI.maxRounds} vòng — dừng`);
    const ready = await waitListReady(deps, PUBLISH_UI.readyTimeoutMs);
    if (halted()) return stopped();
    if (ready === null) return finish(false, `danh sách bản nháp không tải xong sau ${PUBLISH_UI.readyTimeoutMs / 1000} giây`);
    if (run.before === null) { run.before = ui.draftCount(); touchRun(deps, run); }

    // (1) kiểm tiến triển của lần bấm trước
    if (run.lastIds.length > 0) {
      const present = new Set(ui.rows().map((r) => r.id));
      const gone = run.lastIds.filter((id) => !present.has(id));
      const asked = run.lastIds.length;
      run.lastIds = [];
      if (gone.length > 0) {
        run.noProgress = 0;
        run.removed += gone.length;
        sayRun(deps, run, `${gone.length}/${asked} SP vừa chọn đã rời danh sách bản nháp.`);
      } else {
        run.noProgress++;
        sayRun(deps, run, `Không SP nào rời danh sách sau lần bấm (lần ${run.noProgress}/${PUBLISH_UI.noProgressStop}).`);
        if (run.noProgress >= PUBLISH_UI.noProgressStop) {
          return finish(false, `${run.noProgress} vòng liền không SP nào rời danh sách bản nháp` + (run.lastNote ? ` — Shopee báo: ${run.lastNote}` : ""));
        }
      }
    }
    if (ready === "empty" || ui.rows().length === 0) return finish(true, "đã hết bản nháp");
    const limitBefore = ui.shopListingLimit();
    if (limitBefore) return finishListingLimit(limitBefore);

    // (2) nghỉ giữa các vòng (chỉ khi đã bấm ít nhất một lần)
    if (run.clicks > 0) {
      const lo = LIMITS.publishDelayMinMs;
      const wait = lo + Math.floor((deps.random ?? Math.random)() * (LIMITS.publishDelayMaxMs - lo + 1));
      sayRun(deps, run, `Nghỉ ${Math.round(wait / 1000)} giây trước vòng sau…`);
      await sleepAbortable(deps, wait);
      if (halted()) return stopped();
      const again = await waitListReady(deps, PUBLISH_UI.readyTimeoutMs);
      if (halted()) return stopped();
      if (again === null) return finish(false, `danh sách bản nháp không tải xong sau ${PUBLISH_UI.readyTimeoutMs / 1000} giây`);
      if (again === "empty") return finish(true, "đã hết bản nháp");
    }
    const limitAfterRest = ui.shopListingLimit();
    if (limitAfterRest) return finishListingLimit(limitAfterRest);

    // (3) tick + bấm Hiển thị (đổi trang nếu trang này không có SP nào hiển thị được)
    let seenReason = null;
    const rowOf = (id) => ui.rows().find((r) => r.id === id) ?? null;
    const footerOn = () => ui.footer().button?.enabled === true;
    /** Chờ nút thanh dưới sáng (sau nghỉ settle để Vue kịp cập nhật); sáng thì đọc lại lần nữa sau confirmMs để không nhầm trạng thái cũ. */
    const footerSettledOn = async () => {
      await deps.sleep(PUBLISH_UI.walkSettleMs);
      if (!(await pollUntil(deps, footerOn, PUBLISH_UI.buttonTimeoutMs))) return false;
      await deps.sleep(PUBLISH_UI.confirmMs);
      return footerOn();
    };
    const untick = async (id) => {
      const r = rowOf(id);
      if (r?.checked) ui.clickRow(r);
      return Boolean(await pollUntil(deps, () => rowOf(id)?.checked !== true, PUBLISH_UI.selectTimeoutMs));
    };
    const tickAll = async (ids) => {
      for (const id of ids) { const r = rowOf(id); if (r && !r.checked) ui.clickRow(r); }
      return Boolean(await pollUntil(deps, () => ids.every((id) => rowOf(id)?.checked === true), PUBLISH_UI.selectTimeoutMs));
    };
    /** Số "tối đa N sản phẩm" trong lý do của Shopee, hoặc null. */
    const reasonN = (text) => {
      const m = /tối đa\s+([\d.]+)\s+sản phẩm/i.exec(text ?? "");
      if (!m) return null;
      const n = Number(m[1].replace(/\./g, ""));
      return Number.isSafeInteger(n) ? n : null;
    };
    /** Số suất còn trống theo cách đếm của ta (đọc lúc bắt đầu − số SP đã rời bản nháp từ đó), hoặc null nếu không biết. */
    const quotaCap = () => (run.quota && typeof run.quota.left === "number" ? run.quota.left - Math.max(0, run.removed - (run.quotaBase ?? 0)) : null);
    const blocked = () => finish(run.removed > 0, `Shopee không cho hiển thị${seenReason ? `: ${seenReason}` : ' (nút "Hiển thị" vẫn mờ)'}`);
    /** Nút còn mờ (đọc trạng thái cũ / số thật nhỏ hơn số đoán) → bỏ tick lần lượt từ DƯỚI LÊN tới khi sáng. Ô khóa không bỏ được mà nút vẫn mờ → dừng, không bấm Hiển thị. Trả null (xong, picked còn ≥ 1) hoặc { end }. */
    const backOff = async (picked) => {
      let on = await footerSettledOn();
      while (!on && picked.length > 0) {
        if (halted()) return stopped();
        const why = ui.footer().button?.reason;
        if (why) { seenReason = why; run.lastNote = why; }
        const id = picked[picked.length - 1];
        const before = rowOf(id);
        if (before?.checked === true && before.boxDisabled === true) return blocked();
        picked.pop();
        const cleared = await untick(id);
        if (!cleared && rowOf(id)?.boxDisabled === true && !footerOn()) return blocked();
        if (picked.length > 0) on = await footerSettledOn();
      }
      if (picked.length === 0) return blocked();
      return null;
    };
    /** Cùng luật vòng chọn dần: ô khóa sẵn thì dừng, giữ dòng trên; dòng vừa làm nút mờ hoặc khóa ô thì bỏ tick đúng dòng đó. Trả { picked } hoặc { end }. */
    const walkPublishable = async (ids) => {
      const picked = [];
      for (const id of ids) {
        if (halted()) return stopped();
        const r0 = rowOf(id);
        if (!r0 || r0.action?.enabled !== true) continue;
        if (r0.boxDisabled) break;
        if (!r0.checked) ui.clickRow(r0);
        const became = await pollUntil(deps, () => rowOf(id)?.checked === true, PUBLISH_UI.selectTimeoutMs);
        if (!became) {
          if (rowOf(id)?.boxDisabled === true) break;
          return finish(false, "không tick được dòng để chọn dần");
        }
        picked.push(id);
        await deps.sleep(PUBLISH_UI.walkSettleMs);
        const btnOn = await pollUntil(deps, footerOn, PUBLISH_UI.buttonTimeoutMs);
        if (btnOn && rowOf(id)?.boxDisabled !== true) continue;
        const why = ui.footer().button?.reason ?? seenReason;
        if (why) { seenReason = why; run.lastNote = why; }
        picked.pop();
        const cleared = await untick(id);
        if (!cleared && rowOf(id)?.boxDisabled === true && !footerOn()) return blocked();
        break;
      }
      if (picked.length === 0) return blocked();
      const bo = await backOff(picked);
      if (bo) return bo;
      return { picked };
    };
    /** Tick N dòng đầu có nút riêng sáng (không kiểm từng dòng) rồi chờ / lùi cho tới khi nút thanh dưới sáng. Tick không đủ vì ô khóa: giữ phần đang làm nút bấm được, không thì bỏ tick rồi chọn dần. Trả { picked } hoặc { end }. */
    const pickByLimit = async (n, can, label) => {
      const want = can.slice(0, n);
      if (!(await tickAll(want))) {
        const lockedLeft = want.some((id) => {
          const r = rowOf(id);
          return Boolean(r) && r.checked !== true && r.boxDisabled === true;
        });
        if (!lockedLeft) return finish(false, "không tick được các dòng theo giới hạn");
        const on = await footerSettledOn();
        const kept = ui.rows().filter((r) => r.checked && r.id !== null).map((r) => r.id);
        if (on && kept.length >= 1) {
          sayRun(deps, run, `Chọn ${kept.length} dòng ${label}.`);
          return { picked: kept };
        }
        if (!(await setAllChecked(deps, false))) return finish(false, 'không bỏ tick được "Chọn tất cả"');
        const walked = await walkPublishable(can);
        if (walked.end) return walked;
        sayRun(deps, run, `Chọn ${walked.picked.length} dòng ${label}.`);
        return { picked: walked.picked };
      }
      sayRun(deps, run, `Chọn ${want.length} dòng ${label}.`);
      const bo = await backOff(want);
      return bo ?? { picked: want };
    };
    for (;;) {
      if (halted()) return stopped();
      // Biết số suất còn trống (đọc từ Shopee) mà ít hơn số dòng hiển thị được ở trang này → KHÔNG "Chọn tất cả": tick thẳng chừng đó dòng đầu. cap ≤ 0 do ta đếm thì vẫn để giao diện Shopee quyết (ta đếm có thể lệch).
      const cap0 = quotaCap();
      if (cap0 !== null && cap0 > 0) {
        const can0 = ui.rows().filter((r) => r.action?.enabled === true && r.id !== null).map((r) => r.id);
        if (can0.length > cap0) {
          if (!(await setAllChecked(deps, false))) return finish(false, 'không bỏ tick được "Chọn tất cả"');
          sayRun(deps, run, `Còn trống ~${cap0} suất (giới hạn ${run.quota.limit}) → chọn ${cap0} dòng.`);
          const tn = reasonN(seenReason);
          const res = await pickByLimit(tn !== null ? Math.min(tn, cap0) : cap0, can0, `theo số suất còn trống (~${cap0})`);
          if (res.end) return res;
          break;
        }
      }
      const allOn = await setAllChecked(deps, true);
      await pollUntil(deps, () => ui.footer().button, PUBLISH_UI.selectTimeoutMs);
      let f = ui.footer();
      const rsNow = ui.rows();
      const uncheckedLocked = rsNow.some((r) => r.checked !== true && r.boxDisabled === true);
      const someCheckedBtnOff = rsNow.some((r) => r.checked === true) && Boolean(f.button) && f.button.enabled !== true;
      const walkBecauseSelectFailed = !allOn && (uncheckedLocked || someCheckedBtnOff);
      if (!allOn && !walkBecauseSelectFailed) return finish(false, 'không tick được "Chọn tất cả" trên trang Bản nháp');
      if (allOn && !f.button) return finish(false, 'không thấy nút "Hiển thị" ở thanh dưới sau khi tick "Chọn tất cả"');
      const buttonOff = Boolean(f.button) && f.button.enabled !== true;
      if (buttonOff || walkBecauseSelectFailed) {
        // Nút mờ (kể cả chỉ class eds-button--disabled) hoặc "Chọn tất cả" không tick hết vì ô khóa: bỏ tick hết rồi CHỌN DẦN từ trên xuống, CHỈ dòng có nút "Hiển thị" riêng không mờ.
        // Ô tick đã khóa trước khi bấm → dừng, giữ các dòng trên. Vừa tick mà nút thanh dưới mờ hoặc chính ô đó khóa → bỏ tick đúng dòng đó rồi dừng.
        if (f.button && f.button.enabled !== true) {
          seenReason = f.button.reason ?? seenReason;
          if (f.button.reason) run.lastNote = f.button.reason;
          sayRun(deps, run, `Nút Hiển thị bị mờ${f.button.reason ? ` (${f.button.reason})` : ""} — chọn dần từng SP hiển thị được.`);
        } else {
          sayRun(deps, run, `Không tick hết được "Chọn tất cả" vì có ô tick bị khóa — chọn dần từng SP hiển thị được.`);
        }
        if (!(await setAllChecked(deps, false))) return finish(false, 'không bỏ tick được "Chọn tất cả"');
        const can = ui.rows().filter((r) => r.action?.enabled === true && r.id !== null).map((r) => r.id);
        if (can.length === 0) {
          const rowReason = ui.rows().map((r) => r.action?.reason).find(Boolean) ?? null;
          seenReason = seenReason ?? rowReason;
          const sig0 = ui.signature();
          if (ui.nextPage()) {
            sayRun(deps, run, "Trang này không có SP nào hiển thị được — sang trang sau.");
            const moved = await waitRefreshed(deps, sig0, PUBLISH_UI.pageTimeoutMs);
            if (halted()) return stopped();
            if (!moved) return finish(false, "bấm trang sau mà danh sách không đổi");
            const rdy = await waitListReady(deps, PUBLISH_UI.readyTimeoutMs);
            if (rdy === null) return finish(false, `danh sách bản nháp không tải xong sau ${PUBLISH_UI.readyTimeoutMs / 1000} giây`);
            continue;
          }
          return finish(run.removed > 0, `Shopee không cho hiển thị${seenReason ? `: ${seenReason}` : " (không SP nào có nút Hiển thị bấm được)"}`);
        }
        let picked = [];                                         // id đang tick, theo thứ tự trên → dưới
        const tipN = reasonN(seenReason);
        const capNow = quotaCap();
        const limitN = tipN !== null && capNow !== null && capNow > 0 ? Math.min(tipN, capNow) : tipN;
        if (limitN !== null) {
          // Shopee báo rõ số tối đa (và / hoặc ta biết số suất còn trống) → tick luôn chừng đó dòng đầu hiển thị được (không kiểm nút từng dòng), rồi chờ nút sáng.
          if (limitN === 0) return finish(run.removed > 0, `Shopee không cho hiển thị: ${seenReason}`);
          const res = await pickByLimit(limitN, can, `theo giới hạn Shopee báo (tối đa ${limitN})`);
          if (res.end) return res;
          picked = res.picked;
        } else {
          for (const id of can) {
            if (halted()) return stopped();
            const r0 = rowOf(id);
            if (!r0 || r0.action?.enabled !== true) continue;      // dòng đã đổi / nút riêng đã mờ — không bao giờ tick dòng mờ
            if (r0.boxDisabled) break;                             // ô đã khóa sẵn — giữ các dòng trên, không bỏ dòng hợp lệ cuối
            if (!r0.checked) ui.clickRow(r0);
            const became = await pollUntil(deps, () => rowOf(id)?.checked === true, PUBLISH_UI.selectTimeoutMs);
            if (!became) {
              if (rowOf(id)?.boxDisabled === true) break;          // vừa khóa nên không tick được — giữ các dòng trước, không hủy cả lượt
              return finish(false, "không tick được dòng để chọn dần");
            }
            picked.push(id);
            await deps.sleep(PUBLISH_UI.walkSettleMs);            // 100 dòng/trang: Vue cập nhật chậm — cho nút thanh dưới kịp theo số dòng đã tick
            const btnOn = await pollUntil(deps, footerOn, PUBLISH_UI.buttonTimeoutMs);
            if (btnOn && rowOf(id)?.boxDisabled !== true) continue;
            const why = ui.footer().button?.reason ?? seenReason;
            if (why) { seenReason = why; run.lastNote = why; }
            picked.pop();
            const cleared = await untick(id);
            if (!cleared && rowOf(id)?.boxDisabled === true && !footerOn()) return blocked();
            break;
          }
          if (picked.length === 0) return blocked();
          const bo = await backOff(picked);
          if (bo) return bo;
        }
        sayRun(deps, run, `Chọn dần: giữ ${picked.length}/${can.length} dòng (Shopee chỉ cho hiển thị thêm chừng này).`);
      }
      break;
    }
    const ids = ui.rows().filter((r) => r.checked && r.id !== null).map((r) => r.id);
    if (ids.length === 0) return finish(false, "không có dòng nào được tick");
    if (ids.every((id) => (run.clicked[id] ?? 0) >= PUBLISH_UI.repeatLimit)) {
      return finish(false, `${ids.length} SP đã bị bấm Hiển thị ${PUBLISH_UI.repeatLimit} lần mà vẫn còn ở bản nháp` + (run.lastNote ? ` — Shopee báo: ${run.lastNote}` : ""));
    }
    for (const id of ids) run.clicked[id] = (run.clicked[id] ?? 0) + 1;
    const sigBefore = ui.signature();
    run.lastIds = ids;
    run.round++;
    run.clicks++;
    sayRun(deps, run, `Vòng ${run.round}: bấm Hiển thị cho ${ids.length} SP.`);   // đã lưu lastIds TRƯỚC khi bấm: trang tải lại thì bản chạy tiếp vẫn biết cần kiểm gì
    if (!ui.clickFooterPublish()) return finish(false, 'không bấm được nút "Hiển thị" ở thanh dưới');
    const limitClicked = ui.shopListingLimit();
    if (limitClicked) return finishListingLimit(limitClicked);

    // (4) hộp thoại
    const m = await handleModals(deps, run);
    if (m.danger) return finish(false, 'hộp thoại có chữ "xoá" — dừng, không bấm gì để tránh xoá nhầm' + (run.lastNote ? ` (${run.lastNote})` : ""));
    const toast = ui.notice();
    if (toast) { run.lastNote = toast.length > 300 ? toast.slice(0, 300) : toast; sayRun(deps, run, `Thông báo: ${run.lastNote}`); }

    // (5) chờ làm mới của riêng vòng hiển thị. Cùng dấu «đã làm mới» với waitRefreshed (đang tải rồi xong, dấu vân tay đổi, hoặc bảng trống) nhưng mỗi vòng poll thấy câu vượt hạn thì dừng ngay — không sửa waitRefreshed vì vòng xoá dùng chung.
    const waitPublishRefreshed = async (sig0, timeoutMs) => {
      let sawLoading = false;
      const t0 = deps.now();
      for (;;) {
        if (deps.aborted?.()) return { ok: false, limit: null };
        const limit = ui.shopListingLimit();
        if (limit) return { ok: false, limit };
        if (ui.loading()) sawLoading = true;
        else {
          const sig = ui.signature();
          const ready = sig === "" ? ui.empty() === true : (sig !== sig0 || sawLoading);
          if (ready) {
            await deps.sleep(PUBLISH_UI.settleMs);
            return { ok: true, limit: null };
          }
        }
        if (deps.now() - t0 >= timeoutMs) return { ok: false, limit: null };
        await deps.sleep(PUBLISH_UI.pollMs);
      }
    };
    const waited = await waitPublishRefreshed(sigBefore, PUBLISH_UI.refreshTimeoutMs);
    if (waited.limit) return finishListingLimit(waited.limit);
    if (halted()) return stopped();
    if (!waited.ok) sayRun(deps, run, `Chưa thấy danh sách làm mới sau ${PUBLISH_UI.refreshTimeoutMs / 1000} giây — tính là vòng không tiến triển nếu SP còn nguyên.`);
    return { end: null };
  };

  /** Vòng lặp: chạy publishUiStep tới khi có kết thúc. Trả { ok, reason, stopped }. Ném lỗi lạ thì người gọi bắt. */
  const runPublishUi = async (deps, run) => {
    for (;;) {
      const r = await publishUiStep(deps, run);
      if (r.end) return r.end;
    }
  };

  /** Câu tóm tắt cuối lượt. after = deps.ui.draftCount() lúc kết thúc (hoặc null nếu không đọc được). */
  const buildPublishUiSummary = (run, end, after, now = Date.now()) => {
    const b = run.before;
    const num = (c) => (c && c.total !== null && c.total !== undefined ? String(c.total) : c && typeof c.rows === "number" ? `${c.rows} dòng ở trang đầu` : "?");
    const secs = Math.max(0, Math.round((now - run.startedAt) / 1000));
    const lines = [
      `${end.stopped ? "Đã dừng" : end.ok ? "✓ Xong" : "✗ Dừng"}: ${end.reason}.`,
      `${run.round} vòng, ${run.clicks} lần bấm Hiển thị, ${run.removed} SP đã rời bản nháp · ${secs} giây.`,
      `Bản nháp: ${num(b)} → ${num(after)}.`,
    ];
    if (!end.ok && run.lastNote && !end.reason.includes(run.lastNote)) lines.push(`Shopee báo: ${run.lastNote}`);
    if (run.quota) lines.push(`Giới hạn shop ${run.quota.limit}; lúc bắt đầu đã dùng ${run.quota.used}, còn trống ${run.quota.left}; đã hiển thị ${run.removed}.`);
    if (end.reason.startsWith("Shopee không cho hiển thị") && run.removed > 0) lines.push(`Đã hiển thị ${run.removed} SP trước khi Shopee chặn (hết số lượt được hiển thị).`);
    return lines.join("\n");
  };

  // ══ Xoá bản nháp — LÁI GIAO DIỆN, tách khỏi vòng Hiển thị. Không gọi pickModalButton (hộp có chữ xoá vẫn là nguy hiểm với lượt Hiển thị). Không bấm Ẩn / Hiển thị. ══
  const DELETE_RUN_KEY = "seller-sync-ui-delete-run";
  const DELETE_SAY = "xoá bản nháp (giao diện)";
  const DELETE_RESULT_BTN = /^(đóng|ok|đã hiểu|xong)$/i;
  /** Trạng thái một lượt xoá bằng giao diện (sessionStorage của tab, khoá riêng, sống qua tải lại trang). Không có hạn mức đăng bán. */
  const newDeleteRun = (now, shopId = null) => ({
    v: 1, active: true, startedAt: now, updatedAt: now, round: 0, clicks: 0, removed: 0, lastIds: [], noProgress: 0, stopRequested: false,
    navigating: false, shopId, before: null, countBefore: null, lastNote: null, clicked: {}, log: [],
  });
  const parseDeleteRun = (raw, now) => {
    if (typeof raw !== "string" || !raw) return null;
    let v;
    try { v = JSON.parse(raw); } catch (_) { return null; }
    if (!isObj(v) || v.v !== 1 || v.active !== true) return null;
    const num = (x) => typeof x === "number" && Number.isFinite(x);
    if (!num(v.startedAt) || !num(v.updatedAt) || !num(v.round) || !num(v.clicks) || !Array.isArray(v.lastIds) || !Array.isArray(v.log)) return null;
    if (now - v.updatedAt > PUBLISH_UI.maxAgeMs || v.updatedAt - now > 60_000) return null;
    return {
      ...v, removed: num(v.removed) ? v.removed : 0, noProgress: num(v.noProgress) ? v.noProgress : 0, stopRequested: v.stopRequested === true, navigating: v.navigating === true,
      lastIds: v.lastIds.filter((id) => toId(id) !== null), clicked: isObj(v.clicked) ? v.clicked : {}, before: isObj(v.before) ? v.before : null,
      countBefore: num(v.countBefore) ? v.countBefore : v.countBefore === 0 ? 0 : null,
      lastNote: typeof v.lastNote === "string" ? v.lastNote : null, shopId: v.shopId ?? null, log: v.log.filter((l) => typeof l === "string"),
    };
  };
  /**
   * Nút trong hộp thoại SAU KHI bấm Xóa. Không gọi pickModalButton.
   * Ưu tiên chữ đúng "Xóa", không có thì chữ đúng "Xác nhận" (đang hiện, không disabled). Hộp kết quả (Đóng / OK / Đã hiểu / Xong) → nút đó để đóng.
   * Không bấm Huỷ / Hủy / Cancel / Ẩn / Hiển thị. Thiếu cả Xóa lẫn Xác nhận và không phải hộp kết quả → { stop:true } (người gọi không bấm nút nào).
   */
  const pickDeleteModalButton = (m) => {
    const live = (m?.buttons ?? []).filter((b) => b && b.disabled !== true);
    const exact = (t) => live.find((b) => b.text === t) ?? null;
    const xoa = exact("Xóa");
    if (xoa) return { stop: false, btn: xoa };
    const xn = exact("Xác nhận");
    if (xn) return { stop: false, btn: xn };
    const close = live.find((b) => DELETE_RESULT_BTN.test(b.text));
    if (close) return { stop: false, btn: close };
    return { stop: true, btn: null };
  };
  const sayDelete = (deps, run, text) => sayRun(deps, run, text, DELETE_SAY);
  /** Hộp thoại sau nút Xóa: bấm Xóa hoặc Xác nhận, đóng hộp kết quả, tối đa PUBLISH_UI.maxModals hộp. { stop:true } = không có nút được phép — chưa bấm nút nào của hộp đó. */
  const handleDeleteModals = async (deps, run) => {
    let waitMs = PUBLISH_UI.modalWaitMs;
    let lastText = null;
    for (let handled = 0; handled < PUBLISH_UI.maxModals; handled++) {
      const m = await pollUntil(deps, () => deps.ui.modal(), waitMs);
      if (!m) return { stop: false };
      if (m.text === lastText) { sayDelete(deps, run, "Hộp thoại vẫn còn sau khi bấm — bỏ qua."); return { stop: false }; }
      lastText = m.text;
      run.lastNote = m.text.length > 300 ? m.text.slice(0, 300) : m.text;
      sayDelete(deps, run, `Hộp thoại: ${run.lastNote}`);
      const pick = pickDeleteModalButton(m);
      if (pick.stop || !pick.btn) { sayDelete(deps, run, "Hộp thoại không có nút Xóa hoặc Xác nhận — dừng, không bấm."); return { stop: true }; }
      sayDelete(deps, run, `Bấm "${pick.btn.text}" trong hộp thoại.`);
      deps.ui.clickModalButton(pick.btn);
      await deps.sleep(PUBLISH_UI.settleMs);
      waitMs = PUBLISH_UI.modalNextMs;
    }
    return { stop: false };
  };

  /**
   * MỘT vòng xoá: kiểm id lần trước đã rời list chưa → nghỉ 5–10 giây từ vòng thứ hai → chọn list (không lọc nút Hiển thị, không hạn mức) → lưu lastIds → bấm nút Xóa → hộp thoại riêng → chờ danh sách làm mới.
   * Trả { end: null } hoặc { end: { ok, reason, stopped } }.
   */
  const deleteUiStep = async (deps, run) => {
    const { ui } = deps;
    const say = (text) => sayDelete(deps, run, text);
    /**
     * Số id của lần bấm trước đã rời list. Còn ít nhất một id trên trang đang hiện → chỉ id vắng tính đã rời.
     * Không id nào còn: chỉ cộng khi tổng «N Sản Phẩm» giảm so với countBefore (lưu ngay trước cú bấm), không quá mức giảm và không quá số id vừa bấm.
     * Không đọc được tổng, hoặc tổng không giảm → 0 (vòng không tiến triển). Xoá lastIds / countBefore.
     */
    const leftCount = () => {
      const asked = run.lastIds;
      if (asked.length === 0) return 0;
      const present = new Set(ui.rows().map((r) => r.id));
      const still = asked.filter((id) => present.has(id));
      const gone = asked.filter((id) => !present.has(id));
      const before = typeof run.countBefore === "number" ? run.countBefore : null;
      run.lastIds = [];
      run.countBefore = null;
      if (still.length > 0) return gone.length;
      const nowTotal = ui.draftCount().total;
      if (before === null || typeof nowTotal !== "number" || nowTotal >= before) return 0;
      return Math.min(before - nowTotal, asked.length);
    };
    const stopped = () => {
      if (run.lastIds.length > 0 && !ui.loading() && (ui.rows().length > 0 || ui.empty())) {
        const n = leftCount();
        if (n > 0) run.removed += n;
      }
      return { end: { ok: true, reason: "đã dừng theo yêu cầu", stopped: true } };
    };
    const halted = () => deps.aborted?.() === true || run.stopRequested === true;
    if (halted()) return stopped();
    if (run.round >= PUBLISH_UI.maxRounds) return finish(false, `đã đạt trần ${PUBLISH_UI.maxRounds} vòng — dừng`);
    const ready = await waitListReady(deps, PUBLISH_UI.readyTimeoutMs);
    if (halted()) return stopped();
    if (ready === null) return finish(false, `danh sách bản nháp không tải xong sau ${PUBLISH_UI.readyTimeoutMs / 1000} giây`);
    if (run.before === null) { run.before = ui.draftCount(); touchRun(deps, run); }

    if (run.lastIds.length > 0) {
      const asked = run.lastIds.length;
      const n = leftCount();
      if (n > 0) {
        run.noProgress = 0;
        run.removed += n;
        say(`${n}/${asked} SP vừa chọn đã rời danh sách bản nháp.`);
      } else {
        run.noProgress++;
        say(`Không SP nào rời danh sách sau lần bấm (lần ${run.noProgress}/${PUBLISH_UI.noProgressStop}).`);
        if (run.noProgress >= PUBLISH_UI.noProgressStop) {
          return finish(false, `${run.noProgress} vòng liền không SP nào rời danh sách bản nháp` + (run.lastNote ? ` — Shopee báo: ${run.lastNote}` : ""));
        }
      }
    }
    /** Trang đang hiện trống chưa phải hết shop. Tổng > 0 thì không ok; có nút trang trước thì bấm một lần để vòng sau xử lý. Tổng 0 → hết. Không đọc được tổng → hết chỉ khi không bấm được trang trước. */
    const onEmptyPage = async () => {
      const total = ui.draftCount().total;
      const known = typeof total === "number";
      if (known && total <= 0) return finish(true, "đã hết bản nháp");
      const sig0 = ui.signature();
      if (!ui.prevPage()) {
        if (!known) return finish(true, "đã hết bản nháp");
        return finish(false, `trang đang hiện trống nhưng còn ${total} sản phẩm trong bản nháp`);
      }
      say(known ? `Trang đang hiện trống nhưng còn ${total} sản phẩm — bấm trang trước.` : "Trang đang hiện trống, không đọc được tổng — bấm trang trước.");
      const moved = await pollUntil(deps, () => {
        if (ui.loading()) return null;
        return ui.signature() !== sig0 ? true : null;
      }, PUBLISH_UI.pageTimeoutMs);
      if (moved) await deps.sleep(PUBLISH_UI.settleMs);
      if (halted()) return stopped();
      if (!moved) {
        return finish(false, known
          ? `bấm trang trước mà danh sách không đổi — còn ${total} sản phẩm trong bản nháp`
          : "bấm trang trước mà danh sách không đổi — không kết luận được đã hết bản nháp");
      }
      const rdy = await waitListReady(deps, PUBLISH_UI.readyTimeoutMs);
      if (halted()) return stopped();
      if (rdy === null) return finish(false, `danh sách bản nháp không tải xong sau ${PUBLISH_UI.readyTimeoutMs / 1000} giây`);
      return { end: null };
    };
    if (ready === "empty" || ui.rows().length === 0) return onEmptyPage();

    if (run.clicks > 0) {
      const lo = LIMITS.publishDelayMinMs;
      const wait = lo + Math.floor((deps.random ?? Math.random)() * (LIMITS.publishDelayMaxMs - lo + 1));
      say(`Nghỉ ${Math.round(wait / 1000)} giây trước vòng sau…`);
      await sleepAbortable(deps, wait);
      if (halted()) return stopped();
      const again = await waitListReady(deps, PUBLISH_UI.readyTimeoutMs);
      if (halted()) return stopped();
      if (again === null) return finish(false, `danh sách bản nháp không tải xong sau ${PUBLISH_UI.readyTimeoutMs / 1000} giây`);
      if (again === "empty") return onEmptyPage();
    }

    let seenReason = null;
    const rowOf = (id) => ui.rows().find((r) => r.id === id) ?? null;
    const footerOn = () => ui.footerDelete().button?.enabled === true;
    const footerSettledOn = async () => {
      await deps.sleep(PUBLISH_UI.walkSettleMs);
      if (!(await pollUntil(deps, footerOn, PUBLISH_UI.buttonTimeoutMs))) return false;
      await deps.sleep(PUBLISH_UI.confirmMs);
      return footerOn();
    };
    const untick = async (id) => {
      const r = rowOf(id);
      if (r?.checked) ui.clickRow(r);
      return Boolean(await pollUntil(deps, () => rowOf(id)?.checked !== true, PUBLISH_UI.selectTimeoutMs));
    };
    /** Dòng có nút hành động riêng chữ "Xóa" đang mờ thì không tick. Không có nút đó, hoặc nút Hiển thị của dòng đang mờ, vẫn tick được. Dòng "sản phẩm có rủi ro" không loại. */
    const rowDeletable = (r) => r.id !== null && !(r.deleteAction && r.deleteAction.enabled !== true);
    const backOff = async (picked) => {
      let on = await footerSettledOn();
      while (!on && picked.length > 0) {
        if (halted()) return stopped();
        const why = ui.footerDelete().button?.reason;
        if (why) { seenReason = why; run.lastNote = why; }
        if (!(await untick(picked.pop()))) return finish(false, 'không bỏ tick được dòng vừa làm nút "Xóa" mờ');
        if (picked.length > 0) on = await footerSettledOn();
      }
      if (picked.length === 0) return finish(false, `Shopee không cho xoá${seenReason ? `: ${seenReason}` : ' (nút "Xóa" vẫn mờ)'}`);
      return null;
    };
    for (;;) {
      if (halted()) return stopped();
      if (!(await setAllChecked(deps, true))) return finish(false, 'không tick được "Chọn tất cả" trên trang Bản nháp');
      for (const r of ui.rows()) {
        if (halted()) return stopped();
        if (r.checked && r.deleteAction && r.deleteAction.enabled !== true) {
          if (!(await untick(r.id))) return finish(false, 'không bỏ tick được dòng có nút "Xóa" đang mờ');
        }
      }
      await pollUntil(deps, () => ui.footerDelete().button, PUBLISH_UI.selectTimeoutMs);
      const f = ui.footerDelete();
      if (!f.button && ui.rows().some((r) => r.checked)) return finish(false, 'không thấy nút "Xóa" ở thanh dưới sau khi tick "Chọn tất cả"');
      if (!f.button || !f.button.enabled) {
        seenReason = f.button?.reason ?? seenReason;
        if (f.button?.reason) run.lastNote = f.button.reason;
        say(`Nút Xóa ${f.button ? "bị mờ" : "chưa hiện"}${f.button?.reason ? ` (${f.button.reason})` : ""} — chọn dần từng SP.`);
        if (!(await setAllChecked(deps, false))) return finish(false, 'không bỏ tick được "Chọn tất cả"');
        const can = ui.rows().filter(rowDeletable).map((r) => r.id);
        if (can.length === 0) {
          const rowReason = ui.rows().map((r) => r.deleteAction?.reason).find(Boolean) ?? null;
          seenReason = seenReason ?? rowReason;
          const sig0 = ui.signature();
          if (ui.nextPage()) {
            say("Trang này không có SP nào xoá được — sang trang sau.");
            const moved = await waitRefreshed(deps, sig0, PUBLISH_UI.pageTimeoutMs);
            if (halted()) return stopped();
            if (!moved) return finish(false, "bấm trang sau mà danh sách không đổi");
            const rdy = await waitListReady(deps, PUBLISH_UI.readyTimeoutMs);
            if (rdy === null) return finish(false, `danh sách bản nháp không tải xong sau ${PUBLISH_UI.readyTimeoutMs / 1000} giây`);
            continue;
          }
          return finish(false, `Shopee không cho xoá${seenReason ? `: ${seenReason}` : ' (nút "Xóa" vẫn mờ)'}`);
        }
        const picked = [];
        for (const id of can) {
          if (halted()) return stopped();
          const r0 = rowOf(id);
          if (!r0 || (r0.deleteAction && r0.deleteAction.enabled !== true)) continue;
          if (!r0.checked) ui.clickRow(r0);
          if (!(await pollUntil(deps, () => rowOf(id)?.checked === true, PUBLISH_UI.selectTimeoutMs))) return finish(false, "không tick được dòng để chọn dần");
          picked.push(id);
          await deps.sleep(PUBLISH_UI.walkSettleMs);
          if (await pollUntil(deps, footerOn, PUBLISH_UI.buttonTimeoutMs)) continue;
          const why = ui.footerDelete().button?.reason ?? seenReason;
          if (why) { seenReason = why; run.lastNote = why; }
          picked.pop();
          if (!(await untick(id))) return finish(false, 'không bỏ tick được dòng vừa làm nút "Xóa" mờ');
          if (picked.length > 0 && !(await pollUntil(deps, footerOn, PUBLISH_UI.buttonTimeoutMs))) {
            const bo = await backOff(picked);
            if (bo) return bo;
          }
        }
        if (picked.length === 0) return finish(false, `Shopee không cho xoá${seenReason ? `: ${seenReason}` : ' (nút "Xóa" vẫn mờ)'}`);
        const bo = await backOff(picked);
        if (bo) return bo;
        say(`Chọn dần: giữ ${picked.length}/${can.length} dòng.`);
      }
      break;
    }
    const ids = ui.rows().filter((r) => r.checked && r.id !== null).map((r) => r.id);
    if (ids.length === 0) return finish(false, "không có dòng nào được tick");
    if (ids.every((id) => (run.clicked[id] ?? 0) >= PUBLISH_UI.repeatLimit)) {
      return finish(false, `${ids.length} SP đã bị bấm Xóa ${PUBLISH_UI.repeatLimit} lần mà vẫn còn ở bản nháp` + (run.lastNote ? ` — Shopee báo: ${run.lastNote}` : ""));
    }
    if (ui.rows().some((r) => r.checked && r.deleteAction && r.deleteAction.enabled !== true)) {
      return finish(false, 'còn dòng đang tick mà nút "Xóa" riêng đang mờ — không bấm');
    }
    for (const id of ids) run.clicked[id] = (run.clicked[id] ?? 0) + 1;
    const sigBefore = ui.signature();
    run.countBefore = ui.draftCount().total;
    run.lastIds = ids;
    run.round++;
    run.clicks++;
    say(`Vòng ${run.round}: bấm Xóa cho ${ids.length} SP.`);
    if (!ui.clickFooterDelete()) return finish(false, 'không bấm được nút "Xóa" ở thanh dưới');

    const m = await handleDeleteModals(deps, run);
    if (m.stop) return finish(false, 'hộp thoại không có nút "Xóa" hoặc "Xác nhận" — dừng, không bấm' + (run.lastNote ? ` (${run.lastNote})` : ""));
    const toast = ui.notice();
    if (toast) { run.lastNote = toast.length > 300 ? toast.slice(0, 300) : toast; say(`Thông báo: ${run.lastNote}`); }

    const refreshed = await waitRefreshed(deps, sigBefore, PUBLISH_UI.refreshTimeoutMs);
    if (halted()) return stopped();
    if (!refreshed) say(`Chưa thấy danh sách làm mới sau ${PUBLISH_UI.refreshTimeoutMs / 1000} giây — tính là vòng không tiến triển nếu SP còn nguyên.`);
    return { end: null };
  };

  const runDeleteUi = async (deps, run) => {
    for (;;) {
      const r = await deleteUiStep(deps, run);
      if (r.end) return r.end;
    }
  };

  const buildDeleteUiSummary = (run, end, after, now = Date.now()) => {
    const b = run.before;
    const num = (c) => (c && c.total !== null && c.total !== undefined ? String(c.total) : c && typeof c.rows === "number" ? `${c.rows} dòng ở trang đầu` : "?");
    const secs = Math.max(0, Math.round((now - run.startedAt) / 1000));
    const lines = [
      `${end.stopped ? "Đã dừng" : end.ok ? "✓ Xong" : "✗ Dừng"}: ${end.reason}.`,
      `${run.round} vòng, ${run.clicks} lần bấm Xóa, ${run.removed} SP đã rời bản nháp · ${secs} giây.`,
      `Bản nháp: ${num(b)} → ${num(after)}.`,
    ];
    if (!end.ok && run.lastNote && !end.reason.includes(run.lastNote)) lines.push(`Shopee báo: ${run.lastNote}`);
    return lines.join("\n");
  };

  /** Phiên ghi (xoá bản nháp API còn để test gọi thẳng / xoá SP đang bán) giữ TRẠNG THÁI ở nơi gọi (content script — không nằm trong popup, đóng / mở popup không mất): đang chạy không, tiến độ gần
   * nhất, và stop() — chỉ có tác dụng khi đang có lượt chạy (không thì không làm gì, trả false). Một phiên chỉ chạy một lượt một lúc.
   * begin() tạo cờ dừng NGAY (đồng bộ, trước mọi await của người gọi) → bấm Huỷ / Dừng ngay sau Xác nhận vẫn dừng được; handle.run() chạy lượt,
   * handle.release() nhả phiên nếu không chạy. `flow(deps, ...args)` = deleteDrafts / deleteLive; `labels` = câu báo riêng của từng việc. */
  const createWriteSession = (flow, labels) => {
    let control = null;
    let lastProgress = null;
    const release = () => { control = null; lastProgress = null; };
    const begin = () => {
      if (control !== null) return null;
      const mine = makeStopControl();
      control = mine;
      lastProgress = { done: 0, total: 0, stopping: false, text: labels.preparing };
      return {
        async run(deps, ...args) {
          try {
            return await flow({
              ...deps, control: mine,
              progress: (p) => { lastProgress = mine.stopped ? { ...p, stopping: true } : p; deps.progress?.(lastProgress); },
            }, ...args);
          } finally {
            if (control === mine) release();
          }
        },
        release() { if (control === mine) release(); },
      };
    };
    return {
      get running() { return control !== null; },
      get stopping() { return control?.stopped === true; },
      get progress() { return lastProgress; },
      begin,
      stop() {
        if (control === null) return false;
        control.stop();
        if (lastProgress) lastProgress = { ...lastProgress, stopping: true, text: `Đang dừng… (lô đang gửi dở sẽ chạy xong) ${lastProgress.text ?? ""}`.trim() };
        return true;
      },
      async run(deps, ...args) {
        const h = begin();
        if (!h) return { ok: false, sentAny: false, error: labels.busy };
        return h.run(deps, ...args);
      },
    };
  };
  const createDeleteSession = () => createWriteSession(deleteDrafts, { preparing: "Đang chuẩn bị xoá…", busy: "đang có lượt xoá chạy — chờ xong hoặc bấm Dừng xoá" });

  // ══ GĐ15 đợt 2: xoá SP ĐANG BÁN theo yêu cầu của app — thao tác GHI nguy hiểm nhất của extension, KHÔNG hoàn tác được ══════════════════════════════════════
  // Chốt an toàn (mỗi chốt có test): (1) id CHỈ lấy từ yêu cầu `pending` của Hub (Hub đã lọc: đang bán, không có đơn gần đây) — danh sách live chỉ để LOẠI bớt,
  // không bao giờ để THÊM id; (2) chỉ gửi id ∈ kế hoạch ∩ Items của Hub hỏi LẠI ngay trước lô 1 ∩ live đọc LẠI ngay trước lô 1 (kèm guard ngay trước POST);
  // (3) yêu cầu của shop khác shop của tab → từ chối; yêu cầu bị huỷ / thay (requestId đổi) trước lô 1 → huỷ; (4) user gõ đúng số SP sẽ xoá; (5) mỗi lô kiểm lại shop_info;
  // (6) kết luận "đã xoá" CHỈ lấy từ lần đọc lại HẾT danh sách live sau khi xoá — đọc lại lỗi / thiếu thì không báo id nào đã xoá; (7) lô lỗi / 429 / 403 / bấm Dừng → dừng ngay.

  /** Đọc hết danh sách live (cùng chốt "đọc đủ" như đồng bộ; shop_info đầu và cuối phải cùng shop). Id live đọc "rộng tay" (id / item_id / product_id) — dùng để LOẠI. */
  const liveAttempt = async (deps) => {
    const shop = await readShopInfo(deps.fetchJson, deps.cds);
    const live = await collectLive(deps);
    checkReadableIds(live.products);
    checkComplete("live_all", live);
    const end = await readShopInfo(deps.fetchJson, deps.cds);
    if (end.shopId !== shop.shopId) throw new SyncError(`shop đã đổi giữa lúc đọc danh sách SP đang bán (đầu ${shop.shopId}, cuối ${end.shopId}) — huỷ`);
    const readable = live.products.map(rawId).filter((id) => id !== null);
    return { shop, liveIds: new Set(readable), rows: live.products.length, unreadable: live.products.length - readable.length };
  };
  /** liveAttempt + thử lại cả lượt MỘT lần khi đọc thiếu (trang xáo) — cùng cơ chế với đồng bộ. */
  const readLive = async (deps) => {
    try {
      return await liveAttempt(deps);
    } catch (e) {
      if (!(e instanceof ShortReadError)) throw e;
      deps.log?.(`${e.message} — thử lại cả lượt một lần`);
      return liveAttempt(deps);
    }
  };

  /** Chế độ yêu cầu xoá (GĐ15 đợt 2b): "unsold" = đường lọc "không bán được" (Hub đã lọc theo số bán); "manual" = xoá thủ công theo ý user (Hub KHÔNG kiểm số bán, SP đang bán chạy cũng có thể nằm trong Items). */
  const DELETE_MODES = Object.freeze(["unsold", "manual"]);
  /** `mode` Hub trả: thiếu / null = "unsold" (Hub cũ chưa có trường này); giá trị lạ → ném (từ chối cả yêu cầu, không xoá gì — không đoán được Hub đã kiểm gì). */
  const parseDeleteMode = (v) => {
    if (v === undefined || v === null) return "unsold";
    if (typeof v === "string" && DELETE_MODES.includes(v)) return v;
    throw new SyncError(`Hub trả chế độ xoá lạ (${trunc(v, 40)}) — từ chối, không xoá gì (extension chỉ biết: ${DELETE_MODES.join(", ")})`);
  };

  /** Số đã gõ xác nhận ở Product Man (Hub lưu `confirmedCount`): chỉ nhận số nguyên dương an toàn; thiếu / 0 / âm / chuỗi / số lẻ → null ("chưa xác nhận số lượng"). */
  const parseConfirmedCount = (v) => (typeof v === "number" && Number.isSafeInteger(v) && v > 0 ? v : null);
  /**
   * Được xoá MỘT CHẠM (nút "Xác nhận", không gõ lại số) hay không? Mirror luật `DuocXoaTuDong` của app check đơn cũ: CHỈ khi Hub có `confirmedCount` nguyên dương VÀ số SP sẽ xoá ≤ số đã gõ.
   * WHY: Hub vẫn nhận yêu cầu xoá không kèm `confirmedCount` (Product Man cũ / client khác) — bỏ ô gõ số ở extension mà không kiểm thì yêu cầu chưa từng được gõ xác nhận vẫn xoá được.
   * Không đủ điều kiện → { ok:false, why } để panel quay về ô gõ số (user gõ đúng số SP sẽ xoá).
   */
  const oneClickCheck = (confirmedCount, count) => {
    if (!(Number.isSafeInteger(confirmedCount) && confirmedCount > 0)) return { ok: false, why: "Yêu cầu chưa được gõ xác nhận số lượng ở Product Man" };
    if (!(count > 0) || count > confirmedCount) return { ok: false, why: `số SP sẽ xoá (${count}) lớn hơn số đã xác nhận ở Product Man (${confirmedCount})` };
    return { ok: true, why: null };
  };

  /**
   * Kiểm yêu cầu xoá Hub trả (GET delete-requests/pending, 200). Sai dạng → ném SyncError (không đoán). itemId PHẢI là số nguyên dương an toàn (kiểu number), không trùng.
   * Trả { requestId, shopId, createdAt, days, mode, confirmedCount (số nguyên dương | null), autoDelete (true CHỈ khi Hub gửi đúng `autoDelete:true` — client cũ / Hub cũ ⇒ false ⇒ app KHÔNG tự xoá), items: [{ id, sku, name }], excluded: [{ id, reason }] }. `mode` lạ → ném.
   */
  const parseDeletePending = (json) => {
    const bad = (why) => new SyncError(`Hub trả yêu cầu xoá sai dạng: ${why}`);
    if (!isObj(json)) throw bad("không phải object");
    const mode = parseDeleteMode(json.mode);
    const requestId = toId(json.requestId);
    const shopId = toId(json.shopId);
    if (requestId === null) throw bad("thiếu requestId");
    if (shopId === null) throw bad("thiếu shopId");
    if (!Array.isArray(json.items)) throw bad("thiếu danh sách items");
    if (json.items.length > LIMITS.maxLiveDelete) throw bad(`${json.items.length} SP, quá trần ${LIMITS.maxLiveDelete} SP một yêu cầu`);
    const seen = new Set();
    const items = [];
    for (const e of json.items) {
      const id = isObj(e) && typeof e.itemId === "number" ? toId(e.itemId) : null;
      if (id === null) throw bad(`itemId không hợp lệ: ${trunc(isObj(e) ? e.itemId : e, 60)}`);
      if (seen.has(id)) throw bad(`itemId trùng: ${id}`);
      seen.add(id);
      items.push({ id, sku: text(e.sku), name: text(e.name) });
    }
    const excluded = Array.isArray(json.excluded)
      ? json.excluded.filter(isObj).map((e) => ({ id: toId(e.itemId), reason: typeof e.reason === "string" && e.reason ? e.reason : "?" })) : [];
    return { requestId, shopId, createdAt: typeof json.createdAt === "string" ? json.createdAt : null, days: toId(json.days), mode, confirmedCount: parseConfirmedCount(json.confirmedCount), autoDelete: json.autoDelete === true, items, excluded };
  };

  /** Hỏi Hub yêu cầu xoá `pending` của shop (deps.getPending(shopId) → { ok:true, none:true } | { ok:true, pending } | { ok:false, reason }). Hub không có yêu cầu → null.
   * Lỗi Hub / sai dạng / yêu cầu của shop khác → ném SyncError (kèm cả hai shop_id khi lệch). */
  const fetchDeletePending = async (deps, shopId) => {
    if (typeof deps.getPending !== "function") throw new SyncError("thiếu đường hỏi Hub — không xoá");
    let r;
    try { r = await deps.getPending(shopId); } catch (e) { throw new SyncError(`không hỏi được Hub: ${e?.message || e}`); }
    if (!isObj(r)) throw new SyncError("không hỏi được Hub: background không trả lời");
    if (r.ok !== true) throw new SyncError(`không hỏi được Hub: ${r.reason || r.error || "lỗi không rõ"}`);
    if (r.none === true) return null;
    const p = parseDeletePending(r.pending);
    if (p.shopId !== shopId) throw new SyncError(`yêu cầu xoá này của shop_id ${p.shopId}, còn tab Seller Centre đang mở shop_id ${shopId} — từ chối, không xoá gì`);
    return p;
  };

  /** Chỉ HỎI (không đọc live, không xoá): shop của tab có yêu cầu xoá đang chờ không. Dùng khi mở popup / vào trang. */
  const checkDeleteLiveRequest = async (deps) => {
    try {
      if (typeof deps.cds !== "string" || !deps.cds) throw new SyncError("không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại");
      const shop = await readShopInfo(deps.fetchJson, deps.cds);
      const p = await fetchDeletePending(deps, shop.shopId);
      if (p === null) return { ok: true, none: true, shopId: shop.shopId, shopName: shop.name };
      return {
        ok: true, none: false, shopId: shop.shopId, shopName: shop.name,
        request: { requestId: p.requestId, createdAt: p.createdAt, days: p.days, mode: p.mode, count: p.items.length + p.excluded.length, itemCount: p.items.length, excludedCount: p.excluded.length },
      };
    } catch (e) {
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi: ${describeErr(e)}` };
    }
  };

  /** Gộp lý do Hub loại SP: [{ reason, count }] nhiều nhất trước. */
  const groupReasons = (excluded) => {
    const m = new Map();
    for (const e of excluded) m.set(e.reason, (m.get(e.reason) ?? 0) + 1);
    return [...m].map(([reason, count]) => ({ reason, count })).sort((a, b) => b.count - a.count);
  };

  /**
   * Bước 1 của xoá SP đang bán: shop_info → hỏi Hub yêu cầu `pending` (shop lệch → từ chối) → đọc HẾT danh sách live → kế hoạch = Items của Hub ∩ live. Chưa xoá gì.
   * Trả { ok:true, none:true } (Hub không có yêu cầu) | { ok:true, empty:true, plan } (không SP nào còn đang bán để xoá) | { ok:true, plan } | { ok:false, error }.
   * plan = { planId, requestId, shopId, shopName, createdAt, days, confirmedCount, autoDelete (bool, Hub opt-in tự xoá), hubItemIds (id Hub còn cho phép), oneClick (bool), oneClickWhy (lý do phải gõ lại số, null nếu oneClick), items: [{ id, sku, name }] (SẼ xoá), requested (Items + bị Hub loại), notLive (Items không còn đang bán),
   * excludedCount, excludedReasons, preview (≤ 5 SKU đầu sẽ xoá) }.
   */
  const prepareDeleteLive = async (deps) => {
    try {
      if (typeof deps.cds !== "string" || !deps.cds) throw new SyncError("không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại");
      const shop = await readShopInfo(deps.fetchJson, deps.cds);
      const hub = await fetchDeletePending(deps, shop.shopId);
      if (hub === null) return { ok: true, none: true, shopId: shop.shopId, shopName: shop.name };
      const live = await readLive(deps);
      if (live.shop.shopId !== shop.shopId) throw new SyncError(`shop đã đổi giữa lúc đọc (đầu ${shop.shopId}, sau ${live.shop.shopId}) — huỷ`);
      const items = hub.items.filter((i) => live.liveIds.has(i.id));
      const notLive = hub.items.length - items.length;
      const oneClick = oneClickCheck(hub.confirmedCount, items.length);   // quyết định "Xác nhận một chạm" hay phải gõ lại số — xem oneClickCheck
      deps.log?.(`xoá SP đang bán: yêu cầu #${hub.requestId} (shop_id ${shop.shopId}): ${hub.items.length} SP của Hub + ${hub.excluded.length} bị Hub loại; live ${live.liveIds.size}; ` +
        `sẽ xoá ${items.length}, không còn đang bán ${notLive}`);
      return {
        ok: true,
        empty: items.length === 0,
        plan: {
          planId: newPlanId(), requestId: hub.requestId, shopId: shop.shopId, shopName: shop.name, createdAt: hub.createdAt, days: hub.days, mode: hub.mode, items,
          confirmedCount: hub.confirmedCount, autoDelete: hub.autoDelete === true, hubItemIds: hub.items.map((i) => i.id), oneClick: oneClick.ok, oneClickWhy: oneClick.why,
          requested: hub.items.length + hub.excluded.length, notLive, excludedCount: hub.excluded.length, excludedReasons: groupReasons(hub.excluded),
          preview: items.slice(0, LIMITS.previewNames).map((i) => i.sku || i.name || `(id ${i.id})`),
        },
      };
    } catch (e) {
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi gọi Shopee / Hub: ${describeErr(e)}` };
    }
  };

  /**
   * Nội dung báo Hub để CHỐT một yêu cầu TỰ XOÁ "không còn gì để xoá" (kế hoạch rỗng: SP không còn đang bán / Hub đã loại hết) — app khỏi thử lại vô hạn. Hàm thuần: p = kết quả
   * `prepareDeleteLive` thể rỗng ({ autoDelete, requestId, shopId, hubItemIds }). CHỈ yêu cầu `autoDelete === true` (Hub opt-in); khác → null (không chốt). verified:true, 0 SP đã xoá;
   * các SP Hub còn cho phép mà không còn đang bán → notDeleted (cũng nằm trong attempted, đúng luật của normalizeDeleteResult).
   */
  const buildFinalizeEmptyReport = (p) => {
    if (!isObj(p) || p.autoDelete !== true || !Number.isSafeInteger(p.shopId) || p.shopId <= 0 || !Number.isSafeInteger(p.requestId) || p.requestId <= 0) return null;
    const ids = [...new Set((Array.isArray(p.hubItemIds) ? p.hubItemIds : []).filter((n) => Number.isSafeInteger(n) && n > 0))];
    return {
      shopId: p.shopId, requestId: p.requestId, deletedItemIds: [], notDeletedItemIds: ids, attemptedItemIds: ids, verified: true, stopped: false,
      message: "tự xoá: không còn SP nào đang bán / đủ điều kiện để xoá — app chốt yêu cầu",
    };
  };

  /** Mã lỗi Shopee khi KHOÁ từng SP không cho xoá (vd SP đang trong chương trình khuyến mãi): HTTP 200 + code này + message "…lock: {itemID: N, [lockID: K, msg: …]}". */
  const SHOPEE_LOCK_CODE = 1000105005;
  const LOCK_PROMOTION_REASON = "SP đang trong chương trình khuyến mãi — gỡ khỏi khuyến mãi trên Shopee rồi tạo yêu cầu xoá mới";
  /** Lý do dễ hiểu cho một `msg` khoá của Shopee ("MPSKU has promotion…" ⇒ khuyến mãi; khác ⇒ nguyên văn). */
  const lockReason = (msg) => {
    const m = String(msg ?? "").trim();
    if (/has promotion/i.test(m)) return LOCK_PROMOTION_REASON;
    return m ? `Shopee khoá không cho xoá (${m})` : "Shopee khoá không cho xoá";
  };
  /**
   * Nhận ra lỗi KHOÁ TỪNG SP của Shopee ở một lô xoá. Hàm thuần, thận trọng: chỉ trả mảng [{ id, msg }] khi HTTP 200, (code === SHOPEE_LOCK_CODE HOẶC message chứa "lock:"),
   * message nêu ít nhất một `itemID: <số>` và MỌI id nêu đều thuộc lô vừa gửi (id lạ ⇒ không tin cách đọc ⇒ null ⇒ dừng như lỗi thường). Không đọc được ⇒ null.
   */
  const parseLockRefusal = (status, json, batchIds) => {
    if (status !== 200 || !isObj(json) || !Array.isArray(batchIds)) return null;
    let text = null;
    for (const h of [json, isObj(json.data) ? json.data : {}]) {
      for (const k of ["message", "msg", "error_msg", "err_msg", "errmsg"]) if (text === null && typeof h[k] === "string" && h[k].trim()) text = h[k];
    }
    if (text === null) return null;
    if (json.code !== SHOPEE_LOCK_CODE || !/\block\s*:/i.test(text)) return null;   // CẢ HAI: đúng mã khoá VÀ chữ "lock:" (không nhận "unlock:", "block:"…)
    const inBatch = new Set(batchIds);
    const hits = [...text.matchAll(/itemID\s*:\s*(\d+)/gi)];
    if (hits.length === 0) return null;
    const found = new Map();   // id → các msg
    for (let n = 0; n < hits.length; n++) {
      const id = toId(Number(hits[n][1]));
      if (id === null || !inBatch.has(id)) return null;
      const seg = text.slice(hits[n].index + hits[n][0].length, n + 1 < hits.length ? hits[n + 1].index : text.length);
      const list = found.get(id) ?? [];
      for (const m of seg.matchAll(/msg\s*:\s*([^\]]*)/gi)) { const v = m[1].replace(/[\s})]+$/, "").trim(); if (v && !list.includes(v)) list.push(v); }
      if (list.length === 0) return null;   // mọi id nêu phải có lý do (msg) đọc được — không thì không tin cách đọc
      found.set(id, list);
    }
    return [...found].map(([id, msgs]) => ({ id, msg: msgs.join("; ") }));
  };

  /** Phản hồi API xoá SP đang bán: như deleteOutcome (HTTP 200 + code === 0 / error === 0), riêng 429 / 403 dùng câu báo của hiển thị bản nháp (cùng cầu nối). */
  const deleteLiveOutcome = (status, json, ids) => {
    if (status === 429) return { ok: false, reason: RATE_LIMIT_MSG, failedIds: [], definite: true };
    if (status === 403) return { ok: false, reason: FORBIDDEN_MSG, failedIds: [], definite: true };
    const o = deleteOutcome(status, json, ids);
    // definite = Shopee TỪ CHỐI RÕ (chắc chắn chưa xoá): chỉ HTTP 200 + `code` hoặc `error` là SỐ khác 0. Mọi lỗi khác (5xx, không phải JSON, 200 thiếu code — chưa có response mẫu —,
    // code 0 nhưng kèm danh sách lỗi theo id) không chứng minh được "chưa xoá": lô có thể đã xoá rồi mà response hỏng — id còn hiện sau khi chờ thì CHƯA kết luận.
    const definite = !o.ok && status === 200 && isObj(json) && [json.code, json.error].some((v) => typeof v === "number" && Number.isFinite(v) && v !== 0);
    return { ...o, definite };
  };

  /** Gom SP bị khoá theo lý do: "<lý do> (id a, b); <lý do khác> (id c)". */
  const lockSummary = (locked) => {
    const groups = new Map();
    for (const l of locked) { const why = lockReason(l.msg); groups.set(why, [...(groups.get(why) ?? []), l.id]); }
    return [...groups].map(([why, ids]) => `${why} (id ${idList(ids)})`).join("; ");
  };
  /** Ghi chú ngắn cho APP khi lượt xoá chạy trọn mà có SP bị khoá: "đã xoá 1/2 — 1 SP không xoá được: <lý do> (id …)". Không có SP khoá ⇒ null. */
  const buildLockNote = (r) => {
    const locked = Array.isArray(r?.lockedItems) ? r.lockedItems : [];
    if (locked.length === 0) return null;
    const gone = r.deleted ?? 0;
    const others = Math.max(0, (r.requested ?? 0) - gone - locked.length);
    return trunc(`đã xoá ${gone}/${r.requested ?? 0} — ${locked.length} SP không xoá được: ${lockSummary(locked)}${others > 0 ? `; ${others} SP khác chưa xoá — tạo yêu cầu mới cho phần còn lại` : ""}`, 400);
  };

  /**
   * Từ kết quả runWriteBatches → nội dung báo Hub (POST …/result) hoặc null (chưa gửi POST nào → không có gì để báo; yêu cầu vẫn `pending`).
   * LUÔN kèm attemptedItemIds (mọi id đã gửi POST). Đọc lại xác nhận được (verified:true): deletedItemIds = id đã gửi mà vắng ở CẢ live lẫn bản nháp,
   * notDeletedItemIds = id đã gửi mà còn ở một trong hai (hai danh sách chia đúng attemptedItemIds). Đọc lại lỗi / thiếu / shop đã đổi (verified:false): KHÔNG báo id nào
   * là đã xoá / chưa xoá — Hub giữ yêu cầu ở trạng thái "unconfirmed" để xác nhận lại sau, không gỡ dòng nào.
   */
  const buildDeleteLiveReport = (r) => {
    if (!(r.postsIssued > 0)) return null;
    const attemptedItemIds = [...(r.attemptedIds ?? [])];
    const readOk = r.remainingTotal !== null && r.remainingTotal !== undefined && !r.shopChanged && Array.isArray(r.goneIds);
    // S3: id thuộc lô Shopee báo xoá xong (hoặc mất response) mà sau khi chờ vẫn còn hiện → chưa kết luận (Shopee có thể chỉ cập nhật chậm): cả lượt verified:false để xác nhận lại sau.
    const uncertain = readOk ? (r.uncertainIds ?? []).length : 0;
    const verified = readOk && uncertain === 0;
    const incomplete = Boolean(r.stopped) || r.failedBatch != null || r.sentBatches < r.totalBatches;   // gồm cả lượt bị cắt vì đổi shop giữa các lô
    if (!verified) {
      return {
        deletedItemIds: [], notDeletedItemIds: [], attemptedItemIds, verified: false, stopped: incomplete,
        message: trunc(uncertain > 0
          ? `chưa kết luận: ${uncertain} SP Shopee báo đã xoá nhưng vẫn còn hiện sau khi chờ (đã gửi ${r.postsIssued} lô, ${attemptedItemIds.length} id)${r.stopReason ? `; dừng: ${r.stopReason}` : ""} — xác nhận lại sau vài phút`
          : `chưa xác nhận được kết quả xoá (đã gửi ${r.postsIssued} lô, ${attemptedItemIds.length} id)${r.stopReason ? `; dừng: ${r.stopReason}` : ""}: ${r.error ?? "không đọc lại được danh sách"}`, 500),
      };
    }
    const locked = Array.isArray(r.lockedItems) ? r.lockedItems : [];
    const otherLeft = Math.max(0, r.requested - r.goneIds.length - locked.length);   // gồm cả SP chưa kịp gửi (chạm trần / dừng)
    const parts = locked.length > 0
      ? [`đã xoá ${r.goneIds.length}/${r.requested}`, `${locked.length} SP Shopee khoá không xoá được: ${lockSummary(locked)}`, ...(otherLeft > 0 ? [`${otherLeft} SP khác chưa xoá — tạo yêu cầu mới cho phần còn lại`] : [])]
      : [`đã xoá ${r.goneIds.length}/${r.requested}`, `còn ${r.remainingIds.length} chưa xoá`];
    if (r.stopped) parts.push(r.stopReason ? `dừng: ${r.stopReason}` : "dừng giữa chừng");
    if (r.failedBatch) parts.push(`lỗi ở lô ${r.failedBatch}`);
    return {
      deletedItemIds: [...r.goneIds], notDeletedItemIds: [...r.remainingIds], attemptedItemIds, verified: true, stopped: incomplete,
      message: trunc(parts.join("; ") + (r.error && r.failedBatch ? ` — ${r.error}` : ""), 500),
    };
  };

  /** Lớp chặn CUỐI trước mỗi POST xoá SP đang bán: body chỉ có khoá product_id_list (mảng không rỗng) và MỌI id ∈ `allowed` (Set; null = chưa được phép gửi gì). Sai → ném SyncError. */
  const assertDeleteLiveBody = (body, allowed) => {
    const ids = isObj(body) ? body.product_id_list : null;
    if (!(allowed instanceof Set) || !isObj(body) || Object.keys(body).join() !== "product_id_list" || !Array.isArray(ids) || ids.length === 0 || ids.some((id) => !allowed.has(id))) {
      throw new GuardBlockedError("chặn: lô xoá có id ngoài danh sách được phép (kế hoạch ∩ yêu cầu của Hub ∩ đang bán) — không gửi");
    }
  };

  /** Đọc lại để XÁC NHẬN sau khi xoá: danh sách live + danh sách bản nháp, CẢ HAI phải đầy đủ (cùng chốt "đọc đủ", không dòng nào thiếu id, cùng shop). Id chỉ được coi là đã mất
   * khi vắng ở cả hai (SP có thể chuyển sang bản nháp chứ không mất). Rủi ro còn lại: SP chuyển sang tab Vi phạm / Đã ẩn (đồng bộ không quét các tab đó). */
  const rereadLiveAndDrafts = async (d) => {
    const l = await readLive(d);
    if (l.unreadable > 0) throw new SyncError(`danh sách đang bán có ${l.unreadable} dòng không đọc được id — không xác nhận được`);
    const dr = await readDrafts(d, false);
    if (dr.unreadable > 0) throw new SyncError(`bản nháp có ${dr.unreadable} dòng không đọc được id — không xác nhận được`);
    if (dr.shop.shopId !== l.shop.shopId) throw new SyncError(`shop đã đổi giữa lúc đọc đang bán (${l.shop.shopId}) và bản nháp (${dr.shop.shopId}) — không xác nhận được`);
    const ids = new Set([...l.liveIds, ...dr.items.map((i) => i.id)]);
    return { shop: l.shop, items: [...ids].map((id) => ({ id })), liveCount: l.liveIds.size, draftCount: dr.items.length };
  };

  /** Phản hồi GET delete-requests/current của Hub (qua background) → { requestId, shopId, status }; sai dạng → ném. */
  const parseDeleteCurrent = (json) => {
    if (!isObj(json)) throw new SyncError("Hub trả trạng thái yêu cầu xoá sai dạng (không phải object)");
    const requestId = typeof json.requestId === "number" ? toId(json.requestId) : null;   // số thật (hợp đồng JSON), không nhận chuỗi
    const shopId = typeof json.shopId === "number" ? toId(json.shopId) : null;
    if (requestId === null || shopId === null || typeof json.status !== "string") throw new SyncError("Hub trả trạng thái yêu cầu xoá sai dạng (thiếu requestId / shopId / status)");
    return { requestId, shopId, status: json.status, mode: parseDeleteMode(json.mode), confirmedCount: parseConfirmedCount(json.confirmedCount) };   // mode lạ → ném → judgeDeleteCurrent dừng
  };

  /**
   * Trước MỖI lô: Hub còn muốn lượt xoá này chạy không? r = trả lời của deps.getCurrent(shopId) ({ ok:true, current } | { ok:true, none:true } | { ok:false, reason }).
   * Trả null (cứ gửi) khi yêu cầu mới nhất của shop đúng là #plan.requestId và còn `pending`; còn lại trả câu lý do để DỪNG — gồm Hub lỗi tạm / trả sai dạng (phía an toàn).
   */
  const judgeDeleteCurrent = (r, plan, i) => {
    if (!isObj(r)) return `không hỏi được Hub trước lô ${i + 1} (background không trả lời) — dừng`;
    if (r.ok !== true) return `không hỏi được Hub trước lô ${i + 1} (${r.reason || r.error || "lỗi không rõ"}) — dừng`;
    if (r.none === true) return "yêu cầu đã bị huỷ / thay trên app (Hub không còn yêu cầu nào của shop này)";
    let cur;
    try { cur = parseDeleteCurrent(r.current); } catch (e) { return `${e.message} — dừng`; }
    if (cur.shopId !== plan.shopId) return `yêu cầu đã bị huỷ / thay trên app (Hub trả yêu cầu của shop_id ${cur.shopId}, lượt này của shop_id ${plan.shopId})`;
    if (cur.requestId !== plan.requestId) return `yêu cầu đã bị huỷ / thay trên app (lượt này #${plan.requestId}, Hub đang có #${cur.requestId})`;
    if (cur.status !== "pending") return `yêu cầu đã bị huỷ / thay trên app (trạng thái trên Hub: ${cur.status})`;
    // Cùng #requestId mà chế độ đổi (unsold ↔ manual) = không còn là yêu cầu user đã xác nhận (Hub đã kiểm / không kiểm số bán khác đi) → dừng.
    if (cur.mode !== plan.mode) return `yêu cầu đã bị thay trên app (chế độ lúc xác nhận: ${plan.mode}, Hub đang có: ${cur.mode})`;
    // Kế hoạch đang đi đường MỘT CHẠM mà Hub (nếu có trả số) giờ ghi số đã xác nhận nhỏ hơn số SP của kế hoạch → không còn đủ căn cứ bỏ bước gõ số → dừng. `current` không trả số (null) thì thôi: `fresh` đã kiểm chặt từ `pending`.
    if (plan.oneClick === true && cur.confirmedCount !== null && cur.confirmedCount !== undefined && !oneClickCheck(cur.confirmedCount, plan.items.length).ok) {
      return `số đã xác nhận ở Product Man (${cur.confirmedCount}) nhỏ hơn số SP của kế hoạch (${plan.items.length}) — yêu cầu đã bị đổi trên app, dừng`;
    }
    return null;
  };

  /**
   * Bước 2 của xoá SP đang bán: `plan` = kết quả prepareDeleteLive; `typed` = chữ user gõ (phải đúng số SP sẽ xoá). Chạy trên runWriteBatches (lô 20, nghỉ 1–2 giây, Dừng,
   * 429 / 403 / lỗi lô thì dừng, shop_info mỗi lô). Trước lô 1: đọc live LẠI + hỏi Hub LẠI (yêu cầu mất / requestId đổi / shop lệch → huỷ, không gửi gì); chỉ gửi
   * id ∈ kế hoạch ∩ Items mới của Hub ∩ live mới. Sau khi xoá: đọc lại HẾT danh sách live → deleted / remainingIds / goneIds. Kết quả có thêm `report` (xem buildDeleteLiveReport).
   * deps: fetchJson, postJson (cầu nối, path deleteLive), bridgePing, getPending(shopId), cds, sleep, random, log, progress, control.
   */
  const deleteLive = async (deps, plan, typed, opts = {}) => {
    let allowed = null;   // id ĐƯỢC PHÉP gửi — do `fresh` đặt (kế hoạch ∩ Items mới của Hub ∩ live mới); chưa đặt thì không gửi được gì
    const baseSpec = {
      doneKey: "deleted", api: API.deleteLive, query: DELETE_LIVE_QUERY, verb: "xoá", did: "đã mất", noun: "SP đang bán", logLabel: "delete_product (live)",
      prepare: (p, t, d) => {
        if (!p || !Array.isArray(p.items) || !Number.isSafeInteger(p.shopId) || !Number.isSafeInteger(p.requestId) || !DELETE_MODES.includes(p.mode)) throw new SyncError("chưa có kế hoạch xoá SP đang bán (hoặc thiếu chế độ xoá) — đọc yêu cầu từ app lại");
        if (p.items.length === 0) throw new SyncError("không có SP nào để xoá");
        if (!confirmMatches(t, p.items.length)) {
          throw new ConfirmMismatchError(`số gõ vào (${JSON.stringify(String(t ?? ""))}) không khớp số SP sẽ xoá (${p.items.length}) của shop ${p.shopName ?? ""} (shop_id ${p.shopId}) — không xoá gì`);
        }
        if (typeof d.cds !== "string" || !d.cds) throw new SyncError("không đọc được cookie SPC_CDS — không xoá");
        if (typeof d.getPending !== "function" || typeof d.getCurrent !== "function") throw new SyncError("thiếu đường hỏi Hub — không xoá");
        buildIdBatches(p.items.map((i) => i.id), LIMITS.deleteBatch, "xoá");   // kiểm id của kế hoạch NGAY (kế hoạch bị tráo → ném, không gửi gì)
      },
      preflight: async (d) => (typeof d.bridgePing === "function" && (await d.bridgePing()) ? null : BRIDGE_MISSING_MSG),
      body: (ids) => ({ product_id_list: ids }),
      outcome: deleteLiveOutcome,
      lockRefusal: parseLockRefusal,
      reread: rereadLiveAndDrafts,
      settleTries: LIMITS.settleTries, settleMs: LIMITS.settleMs,
      beforeBatch: async (d, p, i) => {
        let r;
        try { r = await d.getCurrent(p.shopId); } catch (e) { return `không hỏi được Hub trước lô ${i + 1} (${e?.message || e}) — dừng`; }
        const bad = judgeDeleteCurrent(r, p, i);
        if (bad) return bad;
        // Gia hạn giữ chỗ (lease) trước MỖI lô: bên khác (check đơn) không được chen vào giữa lượt xoá của extension.
        if (typeof d.claim === "function") {
          let c;
          try { c = await d.claim(p.shopId, p.requestId); } catch (e) { return `không gia hạn được giữ chỗ yêu cầu trước lô ${i + 1} (${e?.message || e}) — dừng`; }
          if (!isObj(c) || c.ok !== true) return `không giữ chỗ được yêu cầu trước lô ${i + 1} (${isObj(c) ? c.reason || c.error || "lỗi không rõ" : "background không trả lời"}) — dừng`;
        }
        return null;
      },
      fresh: async (d, p) => {
        const live = await readLive(d);
        if (live.shop.shopId !== p.shopId) throw new SyncError(`shop đã đổi (lúc đọc ${p.shopId}, bây giờ ${live.shop.shopId}) — huỷ, không xoá gì`);
        // Hỏi Hub LẠI sau lần đọc live (dài) — ngay trước lô 1: yêu cầu còn không, còn là CÙNG yêu cầu không, Items hiện giờ là gì.
        const hub = await fetchDeletePending(d, p.shopId);
        if (hub === null) throw new SyncError("yêu cầu xoá đã bị huỷ hoặc không còn trên app — không xoá gì");
        if (hub.requestId !== p.requestId) {
          throw new SyncError(`yêu cầu xoá đã bị huỷ / thay trên app (lúc đọc #${p.requestId}, bây giờ #${hub.requestId}) — không xoá gì; đọc lại yêu cầu từ app`);
        }
        if (hub.mode !== p.mode) throw new SyncError(`yêu cầu xoá đã bị thay trên app (chế độ lúc xác nhận: ${p.mode}, bây giờ: ${hub.mode}) — không xoá gì; đọc lại yêu cầu từ app`);
        // Panel đã cho bấm MỘT CHẠM (không gõ số) dựa trên `confirmedCount` lúc đọc kế hoạch; Hub hỏi lại thấy số đó giảm / mất (yêu cầu bị thay tại chỗ) → căn cứ không còn → không xoá, user đọc lại để gõ số.
        if (p.oneClick === true) {
          const c = oneClickCheck(hub.confirmedCount, p.items.length);
          if (!c.ok) throw new SyncError(`yêu cầu xoá không còn đủ điều kiện xác nhận một chạm (${c.why}) — không xoá gì; đọc lại yêu cầu từ app rồi gõ số SP`);
        }
        // GIỮ CHỖ yêu cầu trên Hub TRƯỚC khi gửi lô nào: bên khác (phiên xoá ở cửa sổ xem khác) đang giữ ⇒ KHÔNG xoá (không xoá song song). Không có deps.claim (test cũ) ⇒ bỏ qua bước này.
        if (typeof d.claim === "function") {
          const c = await d.claim(p.shopId, p.requestId);
          if (!isObj(c) || c.ok !== true) throw new SyncError(`không giữ chỗ được yêu cầu xoá (${isObj(c) ? c.reason || c.error || "lỗi không rõ" : "background không trả lời"}) — không xoá gì`);
        }
        const hubIds = new Set(hub.items.map((i) => i.id));
        const planIds = p.items.map((i) => i.id);
        const toSend = planIds.filter((id) => hubIds.has(id) && live.liveIds.has(id));
        allowed = new Set(toSend);
        let shrunk = null;
        if (toSend.length < planIds.length) {
          shrunk = {
            planned: planIds.length, toSend: toSend.length,
            notLive: planIds.filter((id) => !live.liveIds.has(id)).length, droppedByHub: planIds.filter((id) => !hubIds.has(id)).length,
          };
          d.log?.(`xoá SP đang bán: kế hoạch ${shrunk.planned} → chỉ gửi ${shrunk.toSend} (không còn đang bán: ${shrunk.notLive}, Hub đã bỏ khỏi yêu cầu: ${shrunk.droppedByHub})`);
        }
        return { toSend, shrunk, total: live.liveIds.size };
      },
    };
    // opts.patchSpec: CHỈ để test dây nối (cho test giả lập lỗi của engine / fresh rồi xem lớp chặn bên dưới còn giữ được không).
    const spec = typeof opts.patchSpec === "function" ? opts.patchSpec(baseSpec, () => allowed) : baseSpec;
    // Guard CUỐI, ngay trước POST: body chỉ có product_id_list, mọi id ∈ allowed (không thì ném, không gửi).
    const guarded = {
      ...deps,
      postJson: async (url, body) => {
        assertDeleteLiveBody(body, allowed);
        return deps.postJson(url, body);
      },
    };
    const r = await runWriteBatches(guarded, plan, spec, typed);
    return { ...r, report: buildDeleteLiveReport(r) };
  };
  // ── "Xác nhận lại lần xoá trước": lần xoá đã gửi POST nhưng đọc lại lỗi / thiếu → Hub giữ yêu cầu ở trạng thái `unconfirmed` cùng danh sách id đã gửi. Luồng này KHÔNG gửi lệnh xoá nào:
  // chỉ đọc lại HẾT live + bản nháp rồi báo kết quả thật (verified:true). Id vắng ở cả hai danh sách → deleted; còn ở một trong hai → notDeleted. ──

  /** Kiểm yêu cầu `unconfirmed` Hub trả (GET delete-requests/unconfirmed, 200): { requestId, shopId, createdAt, attemptedItemIds } → { requestId, shopId, createdAt, attempted }. Sai dạng → ném. */
  const parseDeleteUnconfirmed = (json) => {
    const bad = (why) => new SyncError(`Hub trả yêu cầu cần xác nhận lại sai dạng: ${why}`);
    if (!isObj(json)) throw bad("không phải object");
    const requestId = toId(json.requestId);
    const shopId = toId(json.shopId);
    if (requestId === null) throw bad("thiếu requestId");
    if (shopId === null) throw bad("thiếu shopId");
    if (!Array.isArray(json.attemptedItemIds) || json.attemptedItemIds.length === 0) throw bad("thiếu danh sách id đã gửi xoá");
    if (json.attemptedItemIds.length > LIMITS.maxLiveDelete * 5) throw bad(`${json.attemptedItemIds.length} id, quá nhiều`);
    const seen = new Set();
    for (const v of json.attemptedItemIds) {
      const id = typeof v === "number" ? toId(v) : null;
      if (id === null) throw bad(`id không hợp lệ: ${trunc(v, 60)}`);
      seen.add(id);
    }
    return { requestId, shopId, createdAt: typeof json.createdAt === "string" ? json.createdAt : null, attempted: [...seen] };
  };

  /** Hỏi Hub yêu cầu `unconfirmed` của shop (deps.getUnconfirmed(shopId) → { ok:true, none:true } | { ok:true, unconfirmed } | { ok:false, reason }). Không có → null; shop lệch → ném. */
  const fetchDeleteUnconfirmed = async (deps, shopId) => {
    if (typeof deps.getUnconfirmed !== "function") throw new SyncError("thiếu đường hỏi Hub — không xác nhận lại");
    let r;
    try { r = await deps.getUnconfirmed(shopId); } catch (e) { throw new SyncError(`không hỏi được Hub: ${e?.message || e}`); }
    if (!isObj(r)) throw new SyncError("không hỏi được Hub: background không trả lời");
    if (r.ok !== true) throw new SyncError(`không hỏi được Hub: ${r.reason || r.error || "lỗi không rõ"}`);
    if (r.none === true) return null;
    const u = parseDeleteUnconfirmed(r.unconfirmed);
    if (u.shopId !== shopId) throw new SyncError(`yêu cầu cần xác nhận lại này của shop_id ${u.shopId}, còn tab Seller Centre đang mở shop_id ${shopId} — từ chối`);
    return u;
  };

  /** Chỉ HỎI: shop của tab có lần xoá nào đang chờ xác nhận lại không. → { ok:true, none:true } | { ok:true, none:false, request:{ requestId, createdAt, count } } | { ok:false, error }. */
  const checkUnconfirmedRequest = async (deps) => {
    try {
      if (typeof deps.cds !== "string" || !deps.cds) throw new SyncError("không đọc được cookie SPC_CDS");
      const shop = await readShopInfo(deps.fetchJson, deps.cds);
      const u = await fetchDeleteUnconfirmed(deps, shop.shopId);
      return u === null ? { ok: true, none: true } : { ok: true, none: false, request: { requestId: u.requestId, createdAt: u.createdAt, count: u.attempted.length } };
    } catch (e) {
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi: ${describeErr(e)}` };
    }
  };

  /**
   * Xác nhận lại lần xoá trước (KHÔNG gửi lệnh xoá nào): hỏi Hub yêu cầu unconfirmed (shop lệch → từ chối) → đọc hết live + bản nháp (cả hai phải đầy đủ) → chia id đã gửi.
   * Trả { ok:true, none:true } | { ok:true, requestId, shopId, shopName, attempted, deleted, notDeleted, report } (report = body báo Hub, verified:true) | { ok:false, error } (đọc lỗi / thiếu → KHÔNG có báo cáo,
   * yêu cầu vẫn unconfirmed để thử lại).
   */
  const reconfirmDeleteLive = async (deps) => {
    try {
      if (typeof deps.cds !== "string" || !deps.cds) throw new SyncError("không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại");
      const shop = await readShopInfo(deps.fetchJson, deps.cds);
      const u = await fetchDeleteUnconfirmed(deps, shop.shopId);
      if (u === null) return { ok: true, none: true, shopId: shop.shopId, shopName: shop.name };
      const after = await rereadLiveAndDrafts(deps);
      if (after.shop.shopId !== shop.shopId) throw new SyncError(`shop đã đổi giữa lúc đọc (đầu ${shop.shopId}, sau ${after.shop.shopId}) — huỷ`);
      const present = new Set(after.items.map((i) => i.id));
      const notDeletedItemIds = u.attempted.filter((id) => present.has(id));
      const deletedItemIds = u.attempted.filter((id) => !present.has(id));
      deps.log?.(`xác nhận lại yêu cầu #${u.requestId} (shop_id ${shop.shopId}): đã gửi ${u.attempted.length}; đang bán ${after.liveCount}, bản nháp ${after.draftCount}; đã xoá ${deletedItemIds.length}, còn ${notDeletedItemIds.length}`);
      return {
        ok: true, requestId: u.requestId, shopId: shop.shopId, shopName: shop.name, attempted: u.attempted.length, deleted: deletedItemIds.length, notDeleted: notDeletedItemIds.length,
        report: {
          deletedItemIds, notDeletedItemIds, attemptedItemIds: [...u.attempted], verified: true, stopped: false,
          message: trunc(`xác nhận lại: đã xoá ${deletedItemIds.length}/${u.attempted.length}, còn ${notDeletedItemIds.length} (vắng ở cả danh sách đang bán lẫn bản nháp mới tính là đã xoá)`, 500),
        },
      };
    } catch (e) {
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi gọi Shopee / Hub: ${describeErr(e)}` };
    }
  };

  // ══ Đợt 2c: tải lại trang Seller Centre sau thao tác THÀNH CÔNG trọn vẹn (hàm thuần — content.js chỉ gọi) ═════════════════════════════════════════════════
  /** Khoá sessionStorage giữ chữ kết quả qua lần tải lại; hiện lại ≤ RELOAD_NOTE_MAX_AGE_MS rồi xoá. */
  const RELOAD_NOTE_KEY = "shopeeSellerSyncLastResult";
  const RELOAD_NOTE_MAX_AGE_MS = 2 * 60 * 1000;
  /** Chờ chừng này (mili giây) sau khi đã trả lời popup + lưu kết quả thì mới tải lại — cho user kịp thấy kết quả. */
  const RELOAD_DELAY_MS = 1500;

  /** Lượt ghi theo lô chạy TRỌN: đã gửi POST, không dừng, không đổi shop, không lô lỗi, đọc lại được, gửi hết các lô. */
  const completedWrite = (r) => r.sentAny === true && !r.stopped && !r.shopChanged && (r.failedBatch === null || r.failedBatch === undefined) &&
    r.remainingTotal !== null && r.remainingTotal !== undefined && r.totalBatches > 0 && r.sentBatches === r.totalBatches;

  /**
   * Có nên tải lại trang sau thao tác `op` do user bấm không? op: "sync" | "delete" | "deleteLive" | "reconfirm" (hiển thị bản nháp bằng giao diện KHÔNG tải lại trang: nó tự lo vòng lặp qua các lần tải lại). r = dữ liệu kết quả (xem từng nhánh); ctx = { busy, sessionRunning,
   * otherPlan, auto } tại THỜI ĐIỂM QUYẾT ĐỊNH (sau khi đã nhả khoá / phiên): đang bận, có phiên ghi đang chạy, có kế hoạch khác đang chờ, hay việc tự chạy → KHÔNG. Chỉ true khi kết quả TRỌN VẸN:
   * không dừng giữa chừng, không lỗi, không verified:false, và đồng bộ lại sau đó (syncOk) cũng ok (riêng "sync" thì chính nó ok).
   *  - sync: { ok }
   *  - delete: kết quả runWriteBatches + syncOk
   *  - deleteLive: kết quả deleteLive (report.verified true, không dừng, không id chưa xoá) + reportedOk (báo Hub ok) + syncOk
   *  - reconfirm: { ok, report (verified:true, không còn notDeleted), reportedOk, syncOk }
   */
  const shouldReloadAfter = (op, r, ctx = {}) => {
    if (!isObj(r) || !isObj(ctx)) return false;
    if (ctx.busy || ctx.sessionRunning || ctx.otherPlan || ctx.auto) return false;
    switch (op) {
      case "sync": return r.ok === true;
      case "delete": return r.ok === true && completedWrite(r) && r.requested > 0 && r.syncOk === true;
      case "deleteLive":
        return r.ok === true && completedWrite(r) && r.requested > 0 && isObj(r.report) && r.report.verified === true && r.report.stopped === false &&
          (r.report.notDeletedItemIds ?? []).length === 0 && r.reportedOk === true && r.syncOk === true;
      case "reconfirm": // verified:true NHƯNG còn id chưa xoá (notDeleted) thì không tải lại — thống nhất với deleteLive: user cần đọc kết quả
        return r.ok === true && isObj(r.report) && r.report.verified === true && (r.report.notDeletedItemIds ?? []).length === 0 && r.reportedOk === true && r.syncOk === true;
      default: return false;
    }
  };

  /** Số kết quả gần nhất giữ lại khi nhiều thao tác nối tiếp nhau trong lúc chờ tải lại (mỗi cái một đoạn). */
  const RELOAD_NOTE_MAX_ITEMS = 3;
  /** Đọc các mục còn hạn (≤ 2 phút, không ở tương lai quá 5 giây, đúng dạng) từ chuỗi đã lưu — dạng mới { items: [{ text, op, at }] } hoặc dạng cũ một mục { text, op, at }. */
  const readReloadNotes = (raw, now) => {
    if (typeof raw !== "string" || !raw) return [];
    let v;
    try { v = JSON.parse(raw); } catch (_) { return []; }
    const list = isObj(v) && Array.isArray(v.items) ? v.items : [v];
    return list.filter((i) => isObj(i) && typeof i.text === "string" && i.text !== "" && typeof i.at === "number" && Number.isFinite(i.at) && now - i.at <= RELOAD_NOTE_MAX_AGE_MS && now - i.at >= -5000)
      .map((i) => ({ text: i.text, op: typeof i.op === "string" ? i.op : "", at: i.at }));
  };
  /**
   * Chuỗi lưu vào sessionStorage: { items: [{ text, op, at }] }. `prevRaw` = chuỗi đã có (thao tác trước chưa kịp tải lại) → NỐI thêm, giữ tối đa RELOAD_NOTE_MAX_ITEMS kết quả gần nhất còn hạn;
   * không có thì chỉ một mục.
   */
  const packReloadNote = ({ text, op }, now, prevRaw = null) => {
    const prev = readReloadNotes(prevRaw, now);
    return JSON.stringify({ items: [...prev, { text: String(text ?? ""), op: String(op ?? ""), at: now }].slice(-RELOAD_NOTE_MAX_ITEMS) });
  };
  /** Đọc lại chuỗi đã lưu: { text (các kết quả còn hạn, cách nhau một dòng trống), op (của kết quả mới nhất) } hoặc null nếu không còn mục nào hợp lệ. */
  const unpackReloadNote = (raw, now) => {
    const items = readReloadNotes(raw, now);
    return items.length === 0 ? null : { text: items.map((i) => i.text).join("\n\n"), op: items[items.length - 1].op };
  };
  /** Bỏ các mục có `at` thuộc `ats` khỏi chuỗi đã lưu (một lượt hẹn tải lại gặp bận chỉ xoá chữ CỦA MÌNH, không động tới mục khác). Trả chuỗi mới, hoặc null nếu hết mục. */
  const removeReloadNotes = (raw, ats, now) => {
    const drop = new Set(ats);
    const left = readReloadNotes(raw, now).filter((i) => !drop.has(i.at));
    return left.length === 0 ? null : JSON.stringify({ items: left });
  };

  const createDeleteLiveSession = () => createWriteSession(deleteLive, { preparing: "Đang chuẩn bị xoá SP đang bán…", busy: "đang có lượt xoá SP đang bán chạy — chờ xong hoặc bấm Dừng xoá" });

  // ══ GĐ11b: gắn video cho SP — extension LÁI giao diện sửa SP của Seller Centre (gán file vào ô video, bấm Xác nhận ở hộp cắt, chờ xử lý, bấm Cập nhật / Hiển thị) ═════════
  // Không tự dựng body lưu SP. Phần THUẦN ở đây: đọc kế hoạch (hỏi app qua deps.videoPlan), một bước một SP trên trang sửa (qua bộ chuyển DOM `ui` truyền vào), chuyển bytes theo mẩu,
  // báo cáo. Điều phối nhiều lần chuyển trang nằm ở background (video-run.js); content.js chỉ nối dây. Chốt an toàn: KHÔNG BAO GIỜ gắn đè video (kiểm get_product_info ở kế hoạch, lại ở
  // đầu bước, lại ở DOM); SKU trên trang phải đúng kế hoạch; shop phải đúng; xác nhận cuối cùng bằng get_product_info (video_list không rỗng), không tin riêng response lưu.

  const VIDEO = Object.freeze({
    chunkBytes: 1024 * 1024,           // bytes video chuyển background → content mỗi mẩu (tối đa)
    maxBytes: 30 * 1024 * 1024,        // trần cỡ file (app đã kiểm "quá 30 MB"; extension kiểm lại)
    planBatch: 1000,                   // số dòng mỗi lần hỏi POST /api/video/plan (app nhận tối đa 1000)
    inputWaitMs: 45_000,               // chờ ô video xuất hiện
    modalWaitMs: 20_000,               // chờ hộp "Chỉnh sửa Video"
    confirmWaitMs: 30_000,             // chờ nút "Xác nhận" trong hộp đó hết disabled (Shopee tải xem trước / thanh cắt video trước)
    processWaitMs: 180_000,            // chờ Shopee xử lý video xong
    saveButtonWaitMs: 30_000,          // chờ nút Cập nhật / Hiển thị hiện + bật
    resultWaitMs: 60_000,              // chờ response lưu sau khi bấm
    pollMs: 500,
    problemGraceMs: 3000,              // thấy lỗi (response code ≠ 0 / thông báo đỏ) mà chưa có tin tốt thì chờ chừng này rồi mới kết luận lỗi
    stableChecks: 3,                   // trạng thái "xong xử lý" phải đúng liên tiếp chừng này lần kiểm …
    stableGapMs: 1000,                 // … cách nhau ít nhất chừng này (đo bằng deps.now), rồi mới bấm lưu
    verifyTries: 6,                    // đọc lại get_product_info sau khi lưu (Shopee có thể chậm commit video_list — 5 nhịp nghỉ × 3s = 15s)
    verifyGapMs: 3000,
    pauseMinMs: 10000,                 // background nghỉ NGẪU NHIÊN 10–20 giây giữa hai SP đã làm thật (cho giống người làm, không chạy dồn dập)
    pauseMaxMs: 20000,
    maxConsecutiveFails: 3,            // chừng này SP lỗi liên tiếp thì tự dừng
    fetchTimeoutMs: 30_000,            // mỗi lần đọc API Seller Centre trong bước gắn video (shop_info / get_product_info / kiểm lại) — quá hạn là lỗi có lý do, không treo mãi
    rateLimitWaitsMs: Object.freeze([30_000, 60_000, 120_000, 180_000]),   // Lập kế hoạch: gặp HTTP 429 thì chờ chừng này rồi thử lại CÙNG URL (4 lần), hết lượt mới bỏ cuộc
    infoPauseMinMs: 1000,              // Lập kế hoạch: nghỉ giữa hai lần get_product_info (chậm hơn nhịp chung để khỏi bị 429)
    infoPauseMaxMs: 2000,
    maxPlanItems: 100,                 // Mỗi lần lập kế hoạch dừng kiểm khi đã gom đủ chừng này SP chưa có video; phần còn lại chạy lại sau
    batchPauseMinMs: 60_000,           // Tự chạy tiếp các đợt: nghỉ NGẪU NHIÊN 60–120 giây giữa hai đợt (sau khi đợt trước đã đồng bộ Hub) rồi mới lập kế hoạch đợt kế
    batchPauseMaxMs: 120_000,
    maxBatches: 30,                    // Trần cứng số đợt của MỘT lượt tự chạy (đề phòng vòng lặp vô tận do một trạng thái hỏng chưa lường tới)
    knownMax: 50_000,                  // trần số id SP "đã có video" nhớ cho MỖI shop (chrome.storage.local)
  });
  const VIDEO_KNOWN_PREFIX = "videoKnown:";
  /**
   * Nhớ id SP đã có video theo shop (kv = { get(key), set(key, value) } — chrome.storage.local bọc ngoài, test truyền Map giả).
   * get(shopId) → Set<number>; add(shopId, ids) gộp thêm, giữ tối đa VIDEO.knownMax id mới nhất. Lỗi storage KHÔNG ném (bộ nhớ chỉ để tiết kiệm lần gọi Shopee).
   */
  const makeVideoKnown = (kv) => ({
    get: async (shopId) => {
      try { const v = await kv.get(`${VIDEO_KNOWN_PREFIX}${shopId}`); return new Set(Array.isArray(v) ? v.filter((x) => typeof x === "number") : []); } catch (_) { return new Set(); }
    },
    add: async (shopId, ids) => {
      try {
        const add = [...ids].filter((x) => typeof x === "number");
        if (add.length === 0) return;
        const cur = await kv.get(`${VIDEO_KNOWN_PREFIX}${shopId}`);
        const merged = new Set(Array.isArray(cur) ? cur : []);
        for (const id of add) { merged.delete(id); merged.add(id); }          // id mới nhất nằm cuối
        await kv.set(`${VIDEO_KNOWN_PREFIX}${shopId}`, [...merged].slice(-VIDEO.knownMax));
      } catch (_) { /* không ghi được: bỏ qua */ }
    },
  });
  /** Phần tử của trang sửa SP (đã kiểm trên shop thật 2026-11-27, trừ errorSelectors là ĐOÁN — chỉ để báo sớm; chốt chặn thật là các hạn chờ + get_product_info). */
  const VIDEO_UI = Object.freeze({
    input: ".video-manager input[type=file][accept=\"video/mp4\"]",
    block: ".video-manager",
    duration: ".video-manager .video-duration",
    modal: ".eds-modal",
    modalTitle: "Chỉnh sửa Video",
    modalConfirm: "button.eds-button--primary",
    confirmText: "Xác nhận",
    buttonBar: ".product-detail-button-container",
    bidModalBox: ".eds-modal__box",
    bidModalContent: ".bid-confirm-content",
    saveOnlyModalText: "Chỉ cập nhật giá gốc",
    dragHint: "Kéo để chọn cắt video",      // chữ gợi ý (đầu câu) trong hộp — không phải cảnh báo
    termsText: "Điều khoản",                // ô đồng ý "Tôi đồng ý với Điều khoản và Điều kiện" ở chân trang (chẩn đoán)
    keyButtonTexts: Object.freeze(["Hiển thị", "Cập nhật", "Cập nhập & Đấu giá", "Cập nhật & Đấu giá", "Chỉ cập nhật giá gốc", "Ẩn", "Hủy", "Huỷ", "Lưu & Ẩn"]),
    formErrorSelector: ".eds-form-item__error, [class*=\"form-item\"][class*=\"error\"], [class*=\"error-msg\"], [class*=\"error-text\"]",   // ĐOÁN: chữ đỏ báo lỗi trường (chẩn đoán)
    footerButtons: ".product-detail-button-container button, [class*=\"footer\"] button, [class*=\"bottom\"] button",   // nút ở thanh dưới trang sửa SP (chẩn đoán khi không thấy nút lưu)
    processingText: "Đang xử lý",
    emptyText: "Thêm video",
    /** Dấu hiệu "còn đang tải / xử lý" ngoài chữ "Đang xử lý": phần tử tiến độ / quay / lớp phủ đang hiện TRONG khối video, hoặc chữ phần trăm. ĐOÁN (chưa kiểm trên shop thật, như errorSelectors) —
     * thấy dấu hiệu nào thì lý do hết hạn ghi rõ dấu hiệu đó để sửa danh sách này. */
    busySelectors: Object.freeze(["[class*=\"progress\"]", "[class*=\"loading\"]", "[class*=\"spinner\"]", "[class*=\"overlay\"]", "[class*=\"uploading\"]"]),
    errorSelectors: Object.freeze(["[class*=\"toast\"][class*=\"error\"]", "[class*=\"notification\"][class*=\"error\"]", ".video-manager [class*=\"error\"]:not(.error-unactive)"]),
  });
  /** Nút lưu theo loại SP: SP đang bán → "Cập nhật" (update_product_info); bản nháp → "Hiển thị" (đăng luôn — trang nháp không có nút lưu nháp). */
  const VIDEO_SAVE_LABEL = Object.freeze({ live: "Cập nhật", draft: "Hiển thị" });
  const VIDEO_LIST_URL = `${ORIGIN}/portal/product/list/all`;
  /** page-bridge.js (khi đang nghe) báo mọi POST tới `/api/…` của Seller Centre trừ path chứa một trong VIDEO_WATCH_SKIP (đọc / tìm / kiểm — không phải ghi). Path nút "Hiển thị" của bản nháp chưa biết nên nghe rộng. */
  const VIDEO_WATCH_PREFIX = "/api/";
  const VIDEO_WATCH_SKIP = Object.freeze(["/get_", "/search_", "/check_"]);
  /** Đuôi path của lần lưu SP đang bán (nút "Cập nhật"). */
  const VIDEO_LIVE_SAVE_SUFFIX = "update_product_info";

  const VIDEO_DUP_SKU_REASON = "SKU trùng nhiều SP trên shop";
  /** Bản nháp đã bấm "Hiển thị" nhưng chưa kiểm được video (path lưu chưa biết / SP mới có id khác): KHÔNG phải lỗi — chưa có bằng chứng lỗi. */
  const VIDEO_UNVERIFIED_REASON = "đã bấm Hiển thị, chưa xác minh được video — xem console / kiểm lại trên Seller Centre";
  const normText = (v) => String(v ?? "").replace(/\s+/g, " ").trim();
  const videoEditPath = (job) => `/portal/product/${job.kind === "draft" ? "unpublished/" : ""}${job.productId}`;
  const videoEditUrl = (job) => `${ORIGIN}${videoEditPath(job)}`;
  /** URL hiện tại đúng là trang sửa của SP `job` (cùng origin, đúng đường dẫn; query / dấu "/" cuối bỏ qua). */
  const videoUrlMatches = (job, url) => {
    let u;
    try { u = new URL(url); } catch (_) { return false; }
    return u.origin === ORIGIN && u.pathname.replace(/\/+$/, "") === videoEditPath(job);
  };
  const isVideoListUrl = (url) => {
    try { const u = new URL(url); return u.origin === ORIGIN && /^\/portal\/product\/list(\/|$)/.test(u.pathname); } catch (_) { return false; }
  };

  /** Một việc trong hàng đợi gắn video hợp lệ: id / SKU / loại / id gốc / cỡ file. */
  const isVideoJob = (j) => isObj(j) && typeof j.productId === "number" && toId(j.productId) !== null && typeof j.sku === "string" && j.sku.trim() !== "" &&
    (j.kind === "live" || j.kind === "draft") && typeof j.itemIdGoc === "number" && toId(j.itemIdGoc) !== null &&
    Number.isInteger(j.bytes) && j.bytes > 0 && j.bytes <= VIDEO.maxBytes;

  /** Khoá so SKU giữa các SP: trim + chữ hoa ("" nếu không có SKU). */
  const videoSkuKey = (sku) => String(sku ?? "").trim().toUpperCase();

  /**
   * Đọc shop_info + HẾT SP đang bán (không đọc bản nháp). Gắn video chỉ xử lý SP đang bán.
   * Phát tiến độ theo trang live; đọc thiếu thì thử lại cả lượt một lần như readDrafts.
   */
  const readLiveForVideo = async (deps) => {
    const fetchGoc = deps.fetchJson;
    let trangLive = 0;
    const baoTrang = (text) => { try { deps.progress?.({ text }); } catch (_) { /* tiến độ là phụ */ } };
    const depsDoc = {
      ...deps,
      fetchJson: async (url, ...rest) => {
        try {
          if (new URL(url, ORIGIN).pathname === API.live) {
            trangLive += 1;
            baoTrang(`Đang đọc SP đang bán trang ${trangLive}…`);
          }
        } catch (_) { /* tiến độ là phụ */ }
        return fetchGoc(url, ...rest);
      },
    };
    const once = async () => {
      const settled = await readShopInfoSettled(depsDoc, depsDoc._cancelToken ?? null);
      const curDeps = settled.cds !== depsDoc.cds ? { ...depsDoc, cds: settled.cds } : depsDoc;
      const shop = settled.shop;
      const live = await collectLive(curDeps);
      checkReadableIds(live.products);
      checkComplete("live_all", live);
      const liveItems = [];
      const seenLive = new Set();
      for (const raw of live.products) {
        const id = rawId(raw);
        if (id === null || seenLive.has(id)) continue;
        seenLive.add(id);
        const sku = typeof raw.parent_sku === "string" ? raw.parent_sku.trim() : (typeof raw.sku === "string" ? raw.sku.trim() : "");
        liveItems.push({ id, name: text(raw.name ?? raw.item_name) ?? "", sku: sku || null });
      }
      return { shop, liveItems, cds: settled.cds };
    };
    try {
      return await once();
    } catch (e) {
      if (e instanceof ShortReadError) {
        deps.log?.(`${e.message} — thử lại cả lượt một lần`);
        trangLive = 0;
        return once();
      }
      if (/\bcode=10000\b/i.test(String(e?.message ?? "")) && !deps.cancelled?.()) {
        deps.log?.(`${e.message} — nghỉ ngắn rồi thử lại cả lượt một lần`);
        if (typeof deps.sleep === "function") await deps.sleep(2500);
        if (deps.cancelled?.()) throw deps._cancelToken ?? e;
        trangLive = 0;
        return once();
      }
      throw e;
    }
  };

  /**
   * Chia SP đang bán thành ứng viên hỏi app và nhóm bỏ qua. Bản nháp không gắn video nên không vào đây.
   * Đang bán: không SKU → bỏ qua. SKU trùng nhiều SP đang bán → bỏ qua tất cả các SP đó.
   */
  const planVideoCandidates = (r) => {
    const candidates = [];
    const skipped = [];
    const skip = (kind, i, reason) => skipped.push({ productId: i.id, sku: i.sku ?? null, name: i.name ?? "", kind, reason });
    for (const i of r.liveItems ?? []) {
      if (!i.sku) skip("live", i, "không có SKU");
      else candidates.push({ id: i.id, sku: i.sku, name: i.name, kind: "live" });
    }
    // Nhiều SP đang bán có CÙNG SKU: app ghép video theo SKU nên không biết video của SP nào → bỏ qua TẤT CẢ. So SKU sau trim, không phân biệt hoa thường.
    const perSku = new Map();
    for (const i of r.liveItems ?? []) {
      const k = videoSkuKey(i.sku);
      if (k) { if (!perSku.has(k)) perSku.set(k, new Set()); perSku.get(k).add(i.id); }
    }
    const unique = [];
    for (const c of candidates) {
      if (perSku.get(videoSkuKey(c.sku)).size > 1) skip(c.kind, { id: c.id, sku: c.sku, name: c.name }, VIDEO_DUP_SKU_REASON);
      else unique.push(c);
    }
    return { candidates: unique, skipped };
  };

  /** Ghép trả lời của app với các ứng viên đã hỏi → { ready: [{...ứng viên, itemIdGoc, bytes, durationSec}], skipped: [{..., reason}] }. Thiếu / sai dạng → bỏ qua kèm lý do, không bao giờ coi là sẵn sàng. */
  const matchVideoPlan = (asked, respItems) => {
    const byKey = new Map();
    for (const e of Array.isArray(respItems) ? respItems : []) {
      if (isObj(e) && typeof e.productId === "number" && typeof e.sku === "string") byKey.set(`${e.productId}|${e.sku}`, e);
    }
    const ready = [];
    const skipped = [];
    for (const c of asked) {
      const base = { productId: c.id, sku: c.sku, name: c.name, kind: c.kind };
      const e = byKey.get(`${c.id}|${c.sku}`);
      if (!e) { skipped.push({ ...base, reason: "app không trả kết quả cho SP này" }); continue; }
      if (e.status === "skip") { skipped.push({ ...base, reason: typeof e.reason === "string" && e.reason.trim() ? trunc(e.reason.trim(), 200) : "app bỏ qua (không nêu lý do)" }); continue; }
      if (e.status !== "ready") { skipped.push({ ...base, reason: `app trả trạng thái lạ (${trunc(e.status, 40)})` }); continue; }
      const itemIdGoc = typeof e.itemIdGoc === "number" ? toId(e.itemIdGoc) : null;
      if (itemIdGoc === null || !Number.isInteger(e.bytes) || e.bytes <= 0 || e.bytes > VIDEO.maxBytes) { skipped.push({ ...base, reason: "app trả dữ liệu video sai dạng (itemIdGoc / bytes)" }); continue; }
      ready.push({ ...base, itemIdGoc, bytes: e.bytes, durationSec: typeof e.durationSec === "number" && Number.isFinite(e.durationSec) ? e.durationSec : null });
    }
    return { ready, skipped };
  };

  const VIDEO_INCLUDE_TASK_ID = 25;
  const VIDEO_INCLUDE_TASK_NAME = "video_include";
  /** HTTP 403 của fetchJson (message "HTTP 403" / FORBIDDEN_MSG) — không rơi về đường cũ. */
  const isForbiddenRead = (e) => e instanceof Error && !(e instanceof SyncError) && (/^HTTP 403\b/.test(e.message) || e.message === FORBIDDEN_MSG);

  const SIBLING_ISSUE_LIST_KEYS = Object.freeze(["image_issue_list", "other_issue_list", "wrong_information_issue_list"]);
  const findLackKeyInfoList = (raw) => {
    if (!isObj(raw)) return null;
    if (Array.isArray(raw.lack_of_key_information_issue_list)) return raw.lack_of_key_information_issue_list;
    if (isObj(raw.content_quality) && Array.isArray(raw.content_quality.lack_of_key_information_issue_list)) {
      return raw.content_quality.lack_of_key_information_issue_list;
    }
    const lackMissing = raw.lack_of_key_information_issue_list === undefined
      && (!isObj(raw.content_quality) || raw.content_quality.lack_of_key_information_issue_list === undefined);
    if (lackMissing) {
      const siblingArrays = [];
      for (const k of SIBLING_ISSUE_LIST_KEYS) {
        if (Array.isArray(raw[k])) siblingArrays.push(raw[k]);
        if (isObj(raw.content_quality) && Array.isArray(raw.content_quality[k])) siblingArrays.push(raw.content_quality[k]);
      }
      if (siblingArrays.some((a) => a.length > 0) && !siblingArrays.some((a) => a.some(isVideoLackIssue))) {
        return [];
      }
    }
    return null;
  };
  const isVideoLackIssue = (it) => {
    if (it === VIDEO_INCLUDE_TASK_ID || it === "25" || it === VIDEO_INCLUDE_TASK_NAME) return true;
    if (!isObj(it)) return false;
    return [it.id, it.issue_id, it.issue_type, it.task_id, it.code, it.type].some((v) => v === VIDEO_INCLUDE_TASK_ID || v === "25")
      || [it.name, it.key, it.type, it.field].some((v) => v === VIDEO_INCLUDE_TASK_NAME);
  };
  const isKnownLackIssueShape = (it) => {
    if (typeof it === "string") return !/video/i.test(it);
    if (typeof it === "number") return Number.isInteger(it);
    if (!isObj(it)) return false;
    if ([it.name, it.key, it.type, it.field, it.desc, it.description, it.title].some((v) => typeof v === "string" && /video/i.test(v))) {
      return false;
    }
    return [it.id, it.issue_id, it.issue_type, it.task_id, it.code]
      .some((v) => Number.isInteger(v) || (typeof v === "string" && /^\d+$/.test(v)));
  };
  const isVideoConfirmedByNeedRow = (raw) => {
    if (!isObj(raw)) return false;
    if ((Array.isArray(raw.video_list) && raw.video_list.length > 0) || (Array.isArray(raw.videos) && raw.videos.length > 0)) return true;
    const task = isObj(raw.content_quality) && Array.isArray(raw.content_quality.task_list)
      ? raw.content_quality.task_list.find((t) => isObj(t) && (t.id === VIDEO_INCLUDE_TASK_ID || t.id === "25" || t.name === VIDEO_INCLUDE_TASK_NAME))
      : null;
    return task?.finished === true;
  };

  /**
   * Gợi ý video từ một dòng need_optimized:
   * - Đã có video_list/videos không rỗng hoặc task 25 finished === true → "has".
   * - Có trường lack_of_key_information_issue_list: rỗng hoặc không chứa lỗi video (mọi phần tử nhận diện được) → "has" (kể cả khi task 90 ngày còn finished:false); chứa 25 / "video_include" → "missing"; khuôn lạ → "unknown".
   * - Không có lack_of_key_information_issue_list (tương thích dữ liệu cũ): task 25 finished === false → "missing", còn lại → "unknown".
   */
  const needOptimizedVideoHint = (raw) => {
    if (!isObj(raw)) return "unknown";
    if ((Array.isArray(raw.video_list) && raw.video_list.length > 0) || (Array.isArray(raw.videos) && raw.videos.length > 0)) return "has";
    const task = isObj(raw.content_quality) && Array.isArray(raw.content_quality.task_list)
      ? raw.content_quality.task_list.find((t) => isObj(t) && (t.id === VIDEO_INCLUDE_TASK_ID || t.id === "25" || t.name === VIDEO_INCLUDE_TASK_NAME))
      : null;
    if (task?.finished === true) return "has";
    const lackList = findLackKeyInfoList(raw);
    if (lackList !== null) {
      if (lackList.length === 0) return "has";
      if (lackList.some(isVideoLackIssue)) return "missing";
      if (lackList.every(isKnownLackIssueShape)) return "has";
      return "unknown";
    }
    if (task?.finished === false) return "missing";
    return "unknown";
  };

  /**
   * Đọc HẾT search_need_optimized_product_list, phân trang cursor như collectLive (trang lặp / trang rỗng còn cursor = lỗi).
   * URL: cdsQuery + page_size=48, trang sau thêm &cursor=. Trả { products, total }.
   */
  const collectNeedOptimized = async ({ fetchJson, cds, sleep, random = Math.random, log, progress, cancelled, maxPages = LIMITS.maxPages }) => {
    const size = 48;
    const base = `${ORIGIN}${API.needOptimized}?${cdsQuery(cds)}&page_size=${size}`;
    const bao = (page) => { try { progress?.({ text: `Đang đọc danh sách cần cải thiện trang ${page}…` }); } catch (_) { /* tiến độ là phụ */ } };
    const huy = () => { if (cancelled?.()) { const e = new Error("đã huỷ trong lúc đọc"); e.cancelled = true; throw e; } };
    huy();
    bao(1);
    const firstData = checkOk(await fetchJson(base), "need_optimized trang 1");
    log?.(`need_optimized trang 1 page_info: ${pageInfoText(firstData)}`);
    const all = [...productsOf(firstData, "need_optimized trang 1")];
    let total = totalOf(firstData);
    let cursor = isObj(firstData.page_info) ? firstData.page_info.cursor : "";
    if (all.length === 0 && ((total ?? 0) > 0 || (typeof cursor === "string" && cursor !== ""))) {
      throw new SyncError(`need_optimized trang 1: không có SP nào dù total=${total ?? "?"}, cursor=${JSON.stringify(cursor ?? "")} — dừng`);
    }
    const seen = new Set();
    let page = 1;
    while (typeof cursor === "string" && cursor !== "") {
      if (seen.has(cursor)) throw new SyncError(`need_optimized: con trỏ trang lặp lại (${cursor}) — dừng`);
      seen.add(cursor);
      if (++page > maxPages) throw new SyncError(`need_optimized: quá ${maxPages} trang — dừng`);
      huy();
      await pause(sleep, random);
      huy();
      bao(page);
      const what = `need_optimized trang ${page}`;
      const json = await fetchJson(`${base}&cursor=${encodeURIComponent(cursor)}`);
      if (isObj(json) && json.code === 0 && !isObj(json.data) && total !== null && total > 0 && distinctIds(all) >= total) {
        log?.(`${what}: Shopee trả không có data, đã đủ ${distinctIds(all)}/${total} SP — coi là hết trang`);
        break;
      }
      const data = checkOk(json, what);
      const pageTotal = totalOf(data);
      if (pageTotal !== null && (total === null || pageTotal > total)) total = pageTotal;
      let products;
      if (isEmptyTailPage(data, total)) {
        log?.(`${what}: Shopee bỏ khoá products ở trang đuôi (đã đọc ${distinctIds(all)}/${total} SP) — coi là hết trang`);
        products = [];
      } else {
        products = productsOf(data, what);
      }
      all.push(...products);
      const next = isObj(data.page_info) ? data.page_info.cursor : "";
      if (products.length === 0 && typeof next === "string" && next !== "") {
        throw new SyncError(`${what}: trang rỗng mà vẫn còn cursor — dừng`);
      }
      cursor = products.length === 0 ? "" : next;
    }
    return { products: all, total };
  };

  /** get_product_info → { sku (parent_sku đã trim, "" nếu thiếu), videoCount }. Thiếu product_info / video_list (không biết đã có video chưa) → ném: không đoán, KHÔNG gắn. */
  const readProductInfo = async (fetchJson, cds, productId, isDraft) => {
    const url = `${ORIGIN}${API.getProductInfo}?product_id=${encodeURIComponent(productId)}&is_draft=${isDraft ? "true" : "false"}&${cdsQuery(cds)}`;
    const data = checkOk(await fetchJson(url), "get_product_info");
    const info = data.product_info;
    if (!isObj(info)) throw new SyncError("get_product_info: thiếu product_info");
    if (!Array.isArray(info.video_list)) throw new SyncError("get_product_info: không có video_list — không biết SP đã có video chưa, không gắn");
    return { sku: typeof info.parent_sku === "string" ? info.parent_sku.trim() : "", videoCount: info.video_list.length };
  };

  const videoLabel = (i) => i.sku || i.name || `(id ${i.productId})`;

  /**
   * Bước 1 của gắn video: shop_info + đọc HẾT SP đang bán (KHÔNG đọc bản nháp) → chia ứng viên → hỏi app (deps.videoPlan(shopId, items) →
   * { ok:true, items } | { ok:false, reason }; theo cụm VIDEO.planBatch) → đọc need_optimized (task 25 / vắng mặt) để biết đã có video chưa, KHÔNG gọi get_product_info khi đọc được; thiếu task 25 thì get_product_info riêng SP đó; đọc need_optimized lỗi thường thì get_product_info cả shop (nghỉ 1–2 giây giữa các lần; tối đa VIDEO.maxPlanItems SP chưa có video mỗi lần, phần còn lại → plan.remaining; SP đã biết có video (deps.videoKnown) bỏ qua không gọi Shopee; 429 → chờ + thử lại): video_list không rỗng → bỏ qua "đã có video".
   * deps.progress({ text }), deps.cancelled() (bấm Huỷ trong lúc đọc → { ok:false, cancelled:true }). Chưa làm gì trên Shopee. App không trả lời → { ok:false, error }.
   * Trả { ok:true, empty, plan: { planId, shopId, shopName, items (sẽ gắn), skipped, liveCount, draftCount, skipReasons } } | { ok:false, error }.
   */
  const prepareAttachVideo = async (deps) => {
    const cancelled = () => Boolean(deps.cancelled?.());
    const CANCEL = new Error("đã huỷ trong lúc đọc");                      // dấu hiệu nội bộ: huỷ giữa lúc chờ 429
    // Mọi lần ĐỌC của bước lập kế hoạch (trang danh sách, need_optimized, shop_info, get_product_info): gặp HTTP 429 thì chờ 30 / 60 / 120 / 180 giây rồi thử lại CÙNG URL; hết lượt mới ném lỗi 429.
    const rawFetch = deps.fetchJson;
    const fetchWithBackoff = async (url, ...rest) => {
      const waits = VIDEO.rateLimitWaitsMs;
      for (let k = 0; ; k++) {
        try {
          return await rawFetch(url, ...rest);
        } catch (e) {
          if (e?.message !== RATE_LIMIT_MSG || k >= waits.length) throw e;
          for (let left = waits[k]; left > 0; left -= 1000) {
            if (cancelled()) throw CANCEL;
            deps.progress?.({ text: `Shopee đang giới hạn tần suất — chờ ${Math.ceil(left / 1000)} giây rồi thử lại (lần ${k + 1}/${waits.length})…` });
            await deps.sleep(Math.min(1000, left));
          }
          if (cancelled()) throw CANCEL;
        }
      }
    };
    try {
      if (typeof deps.cds !== "string" || !deps.cds) throw new SyncError("không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại");
      if (typeof deps.videoPlan !== "function") throw new SyncError("thiếu đường gọi app Shopee Upload — không gắn video");
      deps = { ...deps, fetchJson: fetchWithBackoff };
      deps.progress?.({ text: "Đang đọc toàn bộ SP đang bán (mọi trang)…" });
      const r = await readLiveForVideo({ ...deps, _cancelToken: CANCEL });
      if (typeof r.cds === "string" && r.cds && r.cds !== deps.cds) deps = { ...deps, cds: r.cds };
      const { candidates, skipped } = planVideoCandidates(r);
      deps.log?.(`gắn video: đọc ${r.liveItems.length} SP đang bán; ứng viên ${candidates.length}, bỏ qua ${skipped.length} (shop_id ${r.shop.shopId})`);
      const ready = [];
      for (let i = 0; i < candidates.length; i += VIDEO.planBatch) {
        if (cancelled()) return { ok: false, cancelled: true, error: "đã huỷ trong lúc đọc" };
        const chunk = candidates.slice(i, i + VIDEO.planBatch);
        deps.progress?.({ text: `Đang hỏi app Shopee Upload về video của ${Math.min(i + VIDEO.planBatch, candidates.length)}/${candidates.length} SP…` });
        let resp;
        try { resp = await deps.videoPlan(r.shop.shopId, chunk.map((c) => ({ productId: c.id, sku: c.sku, kind: c.kind }))); } catch (e) { throw new SyncError(`không gọi được app Shopee Upload: ${e?.message || e}`); }
        if (!isObj(resp) || resp.ok !== true) throw new SyncError(isObj(resp) && typeof resp.reason === "string" && resp.reason ? resp.reason : "Chưa mở app Shopee Upload / sai cổng");
        const m = matchVideoPlan(chunk, resp.items);
        ready.push(...m.ready);
        skipped.push(...m.skipped);
      }
      // Lượt tự chạy nhiều đợt (deps.excludeIds = ["kind:productId", …]): SP đã được làm ở đợt trước của CHÍNH lượt này mà không gắn được (lỗi / bỏ qua / chưa xác minh) KHÔNG được lập kế hoạch lại —
      // nếu không, một SP lỗi vĩnh viễn sẽ chiếm chỗ mãi và chuỗi không bao giờ hết. Bấm tay lần sau (lượt mới, không có danh sách này) thì thử lại bình thường.
      const excludedIds = new Set(Array.isArray(deps.excludeIds) ? deps.excludeIds : []);
      if (excludedIds.size > 0) {
        const keep = [];
        for (const c of ready) {
          if (excludedIds.has(`${c.kind}:${c.productId}`)) skipped.push({ productId: c.productId, sku: c.sku, name: c.name, kind: c.kind, reason: "đã thử ở đợt trước của lượt tự chạy" });
          else keep.push(c);
        }
        ready.splice(0, ready.length, ...keep);
      }
      // Lượt nhiều tiến trình: chỉ lập kế hoạch các SP được giao (kind:productId). SP ngoài danh sách không vào items / remaining.
      const includeIds = Array.isArray(deps.includeIds) && deps.includeIds.length > 0 ? new Set(deps.includeIds.map(String)) : null;
      if (includeIds) {
        const keep = [];
        for (const c of ready) {
          if (includeIds.has(`${c.kind}:${c.productId}`)) keep.push(c);
        }
        ready.splice(0, ready.length, ...keep);
        const daCo = new Set([
          ...ready.map((c) => `${c.kind}:${c.productId}`),
          ...skipped.map((s) => `${s.kind === "draft" ? "draft" : "live"}:${s.productId}`),
        ]);
        for (const id of includeIds) {
          if (daCo.has(id)) continue;
          const cat = String(id).indexOf(":");
          const kind = cat > 0 && String(id).slice(0, cat) === "draft" ? "draft" : "live";
          const productId = cat > 0 ? String(id).slice(cat + 1) : String(id);
          skipped.push({ productId, sku: null, name: "", kind, reason: kind === "draft" ? "bản nháp không gắn video" : "SP không còn trong danh sách shop" });
          daCo.add(id);
        }
      }
      const items = [];
      // SP đã biết có video (nhớ theo shop): bỏ qua KHÔNG gọi Shopee. Thiếu deps.videoKnown / lỗi đọc → coi như chưa biết gì.
      let known = new Set();
      try { if (deps.videoKnown) known = (await deps.videoKnown.get(r.shop.shopId)) ?? new Set(); } catch (_) { known = new Set(); }
      const foundWithVideo = [];
      let remaining = 0;
      let called = 0;
      const skipHasVideo = (c) => {
        foundWithVideo.push(c.productId);
        skipped.push({ productId: c.productId, sku: c.sku, name: c.name, kind: c.kind, reason: "đã có video" });
      };
      // Vắng mặt trong need_optimized: bỏ qua «đã có video» nhưng KHÔNG nhớ vào videoKnown (SP mới có thể chưa được Shopee chấm chất lượng).
      let absentAsHasVideo = 0;
      const skipAbsentHasVideo = (c) => {
        absentAsHasVideo++;
        skipped.push({ productId: c.productId, sku: c.sku, name: c.name, kind: c.kind, reason: "đã có video" });
      };
      // Suy đoán từ lack_of_key_information_issue_list: bỏ qua trong lượt này nhưng KHÔNG nhớ vĩnh viễn vào videoKnown.
      let lackAsHasVideo = 0;
      const skipLackHasVideo = (c) => {
        lackAsHasVideo++;
        skipped.push({ productId: c.productId, sku: c.sku, name: c.name, kind: c.kind, reason: "đã có video" });
      };
      // SP đang bán: đọc need_optimized một lần. null = chưa đọc / không có SP đang bán ready; Map = đọc được; false = lỗi thường → cả shop đi get_product_info.
      let needMap = null;
      const needConfirmed = new Set();
      if (ready.some((c) => c.kind === "live" && !known.has(c.productId))) {
        try {
          const listed = await collectNeedOptimized(deps);
          checkReadableIds(listed.products);
          checkComplete("need_optimized", listed);
          needMap = new Map();
          for (const raw of listed.products) {
            const id = rawId(raw);
            if (id === null || needMap.has(id)) continue;
            needMap.set(id, needOptimizedVideoHint(raw));
            if (isVideoConfirmedByNeedRow(raw)) needConfirmed.add(id);
          }
          let hMissing = 0; let hHas = 0; let hUnknown = 0;
          for (const h of needMap.values()) {
            if (h === "missing") hMissing++;
            else if (h === "has") hHas++;
            else hUnknown++;
          }
          deps.log?.(`gắn video: need_optimized (${needMap.size} SP): missing=${hMissing}, has=${hHas}, unknown=${hUnknown}`);
          const vang = (r.liveItems ?? []).filter((i) => !needMap.has(i.id)).length;
          deps.log?.(`gắn video: ${vang} SP đang bán đã có video do vắng mặt trong danh sách cần cải thiện`);
        } catch (e) {
          if (e === CANCEL || e?.cancelled || cancelled()) throw CANCEL;
          if (e?.message === RATE_LIMIT_MSG) throw e;
          if (isForbiddenRead(e)) throw e;
          deps.log?.(`gắn video: đọc danh sách cần cải thiện lỗi (${describeErr(e)}) — kiểm video từng SP đang bán như cũ`);
          needMap = false;
        }
      }
      /** Gợi ý need_optimized cho SP đang bán: "missing" | "has" | "unknown" | "absent" | null (chưa có map / fallback cả shop). */
      const liveHint = (c) => {
        if (c.kind !== "live" || needMap === null || needMap === false) return null;
        if (!needMap.has(c.productId)) return "absent";
        return needMap.get(c.productId);
      };
      try {
        for (let i = 0; i < ready.length; i++) {
          if (cancelled()) return { ok: false, cancelled: true, error: "đã huỷ trong lúc đọc" };
          const c = ready[i];
          if (known.has(c.productId)) { skipped.push({ productId: c.productId, sku: c.sku, name: c.name, kind: c.kind, reason: "đã có video" }); continue; }
          const hint = liveHint(c);
          if (hint === "has") {
            if (needConfirmed.has(c.productId)) skipHasVideo(c);
            else skipLackHasVideo(c);
            continue;
          }
          if (hint === "absent") { skipAbsentHasVideo(c); continue; }
          const tranDot = deps.listAll === true ? Number.POSITIVE_INFINITY : VIDEO.maxPlanItems;
          if (items.length >= tranDot) {            // đủ một đợt: phần chưa kiểm KHÔNG vào skipped, chỉ đếm để báo "còn N SP"
            for (let j = i; j < ready.length; j++) {
              const x = ready[j];
              if (known.has(x.productId)) { skipped.push({ productId: x.productId, sku: x.sku, name: x.name, kind: x.kind, reason: "đã có video" }); continue; }
              const h = liveHint(x);
              if (h === "has") {
                if (needConfirmed.has(x.productId)) skipHasVideo(x);
                else skipLackHasVideo(x);
              }
              else if (h === "absent") skipAbsentHasVideo(x);
              else remaining++;
            }
            break;
          }
          deps.progress?.({ text: `Đang kiểm SP đã có video chưa: ${i + 1}/${ready.length}…` });
          if (hint === "missing") { items.push(c); continue; }   // chưa có video theo need_optimized: không gọi get_product_info ở bước lập kế hoạch
          if (called > 0) await deps.sleep(VIDEO.infoPauseMinMs + Math.floor((deps.random ?? Math.random)() * (VIDEO.infoPauseMaxMs - VIDEO.infoPauseMinMs + 1)));
          called++;
          let info;
          try {
            info = await readProductInfo(deps.fetchJson, deps.cds, c.productId, false);
          } catch (e) {
            if (e === CANCEL) throw e;
            if (e?.message === RATE_LIMIT_MSG) throw new SyncError(`${describeErr(e)} — dừng, chưa kiểm xong`);
            skipped.push({ productId: c.productId, sku: c.sku, name: c.name, kind: c.kind, reason: `không đọc được thông tin SP (${trunc(e?.message || e, 120)})` });
            continue;
          }
          if (info.videoCount > 0) { skipHasVideo(c); continue; }
          items.push(c);
        }
      } finally {
        if (foundWithVideo.length > 0 && deps.videoKnown) { try { await deps.videoKnown.add(r.shop.shopId, foundWithVideo); } catch (_) { /* không nhớ được: bỏ qua */ } }
      }
      const end = await readShopInfo(deps.fetchJson, deps.cds);
      if (end.shopId !== r.shop.shopId) throw new SyncError(`shop đã đổi giữa lượt (đầu ${r.shop.shopId}, cuối ${end.shopId}) — huỷ`);
      if (absentAsHasVideo > 0) deps.log?.(`gắn video: ${absentAsHasVideo} SP đang bán bỏ qua vì vắng mặt trong danh sách cần cải thiện (không nhớ vào videoKnown)`);
      if (lackAsHasVideo > 0) deps.log?.(`gắn video: ${lackAsHasVideo} SP đang bán bỏ qua nhờ lack_of_key_information_issue_list (không nhớ vào videoKnown)`);
      deps.log?.(`gắn video: sẽ gắn ${items.length} SP đang bán, bỏ qua ${skipped.length}`);
      return {
        ok: true,
        empty: items.length === 0,
        plan: {
          planId: newPlanId(), shopId: r.shop.shopId, shopName: r.shop.name, items, skipped,
          liveCount: items.length, draftCount: 0, totalLiveCount: r.liveItems.length, skipReasons: groupReasons(skipped), remaining,
        },
      };
    } catch (e) {
      if (e === CANCEL) return { ok: false, cancelled: true, error: "đã huỷ trong lúc đọc" };
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi gọi Shopee / app: ${describeErr(e)}` };
    }
  };

  /** Tóm tắt kế hoạch gắn video cho user (popup và nút nổi dùng chung `text`). */
  const summarizeVideoPlan = (plan) => {
    const s = {
      planId: plan.planId, shopName: plan.shopName, shopId: plan.shopId, count: plan.items.length, liveCount: plan.liveCount, draftCount: plan.draftCount,
      skippedCount: plan.skipped.length, skipReasons: plan.skipReasons, remaining: Number.isInteger(plan.remaining) && plan.remaining > 0 ? plan.remaining : 0,
    };
    const lines = [
      s.count === 0
        ? `Không có SP nào đủ điều kiện để gắn video của ${s.shopName ?? ""} (shop_id ${s.shopId}); bỏ qua ${s.skippedCount}.`
        : `Sẽ gắn video cho ${s.count} SP đang bán của ${s.shopName ?? ""} (shop_id ${s.shopId}); bỏ qua ${s.skippedCount}.`,
      ...(s.skipReasons.length > 0 ? [`Bỏ qua theo lý do: ${s.skipReasons.map((g) => `${g.reason} ×${g.count}`).join("; ")}`] : []),
      ...(s.remaining > 0 ? [`Còn ${s.remaining} SP chưa kiểm — chạy lại sau khi xong đợt này để gắn tiếp.`] : []),
      ...(s.count > 0 ? ["Bấm Xác nhận để gắn video."] : []),
    ];
    return { ...s, text: lines.join("\n") };
  };
  /** Danh sách bỏ qua để chép: mỗi dòng "SKU<TAB>lý do" (không SKU thì tên / id). */
  const videoSkipLines = (skipped) => skipped.map((i) => `${videoLabel(i)}\t${i.reason}`);

  // ── Một bước một SP trên trang sửa ──
  /** Chờ fn() trả giá trị thật (truthy) tối đa timeoutMs (đo bằng deps.now, nghỉ deps.sleep); hết hạn → null. deps.aborted() trả true (background không còn giao việc này) → null ngay. */
  const waitUntil = async (fn, timeoutMs, deps) => {
    const now = deps.now ?? Date.now;
    const t0 = now();
    for (;;) {
      if (deps.aborted?.()) return null;
      const v = await fn();
      if (v) return v;
      if (now() - t0 >= timeoutMs) return null;
      await deps.sleep(VIDEO.pollMs);
    }
  };

  /** Response lưu tốt: HTTP 200 + code === 0 (tin của page-bridge.js đã lọc bớt, chỉ có path / status / code / product_id). */
  const isOkSaveEvent = (e) => e.status === 200 && e.code === 0;
  /**
   * Tin này có phải của lần LƯU SP `kind` không? SP đang bán: chỉ path kết thúc bằng update_product_info (nút "Cập nhật"). Bản nháp: path của nút "Hiển thị" CHƯA biết → nhận mọi path có chữ "product"
   * (bridge đã bỏ get_ / search_ / check_); tin khác (tracking…) vẫn được log nhưng không quyết định gì.
   */
  const isSaveEventFor = (kind, e) => (kind === "live" ? e.path.endsWith(VIDEO_LIVE_SAVE_SUFFIX) : e.path.includes("product"));

  /** Sau khi lưu: đọc lại get_product_info(productId, is_draft=false) tối đa VIDEO.verifyTries lần; video_list không rỗng mới là đã gắn. */
  const verifyVideoSaved = async (deps, productId) => {
    if (toId(productId) === null) return { status: "failed", reason: "đã lưu nhưng response không có product_id để kiểm lại video" };
    let last = "đã lưu nhưng chưa thấy video";
    for (let i = 0; i < VIDEO.verifyTries; i++) {
      if (i > 0) await deps.sleep(VIDEO.verifyGapMs);
      try {
        const info = await deps.getInfo(productId, false);
        if (info.videoCount > 0) return { status: "attached", productId };
        last = "đã lưu nhưng chưa thấy video";
      } catch (e) {
        last = `đã lưu nhưng không đọc lại được SP để kiểm video: ${trunc(e?.message || e, 120)}`;
      }
    }
    return { status: "failed", reason: last, productId };
  };

  /**
   * Kiểm lại video sau khi lưu. SP đang bán: luôn theo job.productId (attached | failed). Bản nháp: response có product_id (savedProductId, SP mới) → kiểm theo id đó như SP đang bán; KHÔNG có product_id (hoặc không
   * có response nào) → thử get_product_info(id nháp, is_draft=false): thấy video_list → attached; không kết luận được → "unverified" (trung tính, KHÔNG phải lỗi — chưa có bằng chứng lỗi).
   */
  const verifyAfterSave = async (deps, job, savedProductId) => {
    if (job.kind === "live") return verifyVideoSaved(deps, job.productId);
    if (toId(savedProductId) !== null) return verifyVideoSaved(deps, savedProductId);
    const r = await verifyVideoSaved(deps, job.productId);
    if (r.status === "attached") return r;
    return { status: "unverified", reason: VIDEO_UNVERIFIED_REASON, productId: job.productId };
  };

  /**
   * Làm MỘT SP trên trang sửa đang mở. job = { productId, sku, kind, itemIdGoc, bytes, shopId }. deps:
   *   ui (xem makeVideoUi), readShop() → shop_id, getInfo(productId, isDraft) → { sku, videoCount }, fetchVideo(job) → Uint8Array,
   *   getUrl() → URL trang hiện tại (kiểm lại ngay trước khi gán file và ngay trước khi bấm lưu; không có / lệch → failed, không động tới trang),
   *   events { mark(), since(mark) } (tin của page-bridge), sleep, now, log(line), progress(text),
   *   onPhase(phase) (báo background TRƯỚC khi bấm lưu; phải trả { ok:true } — không thì lượt đã kết thúc / mất khoá → không bấm), onSaved(productId),
   *   aborted() (background không còn giao việc này — vd nhịp BEAT bị từ chối → dừng bước ngay, không gán file, không bấm).
   * Trả { status: "attached" | "skipped" | "failed" | "unverified" (chỉ bản nháp), reason?, productId?, shopChanged?, clicked? }. Mọi hạn chờ khai ở VIDEO.
   */
  const attachVideoStep = async (deps, job) => {
    const { ui, events } = deps;
    const now = deps.now ?? Date.now;
    const failed = (reason, extra = {}) => ({ status: "failed", reason, ...extra });
    const skipped = (reason) => ({ status: "skipped", reason });
    const say = (t) => { try { deps.progress?.(t); } catch (_) { /* lỗi giao diện không được làm hỏng bước */ } };
    /** Background không còn giao việc này nữa → dừng, không làm gì thêm trên trang. */
    const gone = () => (deps.aborted?.() ? failed("lượt đã kết thúc / mất khoá chung (background không còn giao SP này) — dừng, không làm tiếp", { aborted: true }) : null);
    /** Trang hiện tại phải ĐÚNG trang sửa của SP này (kiểm lại ngay trước mỗi thao tác không hoàn tác được: gán file, bấm lưu). Không đọc được URL → coi như lệch. */
    const wrongPage = () => {
      let url = null;
      try { url = deps.getUrl?.() ?? null; } catch (_) { /* coi như lệch */ }
      if (url !== null && videoUrlMatches(job, url)) return null;
      let where = String(url ?? "?");
      try { where = new URL(url).pathname; } catch (_) { /* giữ nguyên */ }
      return failed(`trang đã đổi sang SP khác (đang ở ${trunc(where, 100)}, cần ${videoEditPath(job)}) — không làm gì thêm`);
    };

    const isHardReadFailure = (e) =>
      e?.message === RATE_LIMIT_MSG
      || isForbiddenRead(e)
      || (!(e instanceof SyncError) && typeof e?.message === "string" && (/^HTTP 403\b/.test(e.message) || e.message === FORBIDDEN_MSG));
    { const g = gone() ?? wrongPage(); if (g) return g; }

    let shopChecked = false;
    let earlyInfo = null;
    let lastInfoTryAt = null;
    if (typeof deps.readShop === "function" || typeof deps.getInfo === "function") {
      say("Đang kiểm thông tin SP…");
      if (typeof deps.readShop === "function") {
        try {
          const preShopId = await deps.readShop();
          if (preShopId !== job.shopId) return failed(`shop đã đổi giữa lượt (kế hoạch ${job.shopId}, bây giờ ${preShopId})`, { shopChanged: true });
          shopChecked = true;
        } catch (e) {
          if (isHardReadFailure(e)) return failed(`không kiểm được shop: ${trunc(e?.message || e, 120)}`);
          /* lỗi đọc shop tạm lúc trang vừa mở: để kiểm lại sau */
        }
        { const g = gone(); if (g) return g; }
      }
      if ((shopChecked || typeof deps.readShop !== "function") && typeof deps.getInfo === "function") {
        lastInfoTryAt = now();
        try {
          earlyInfo = await deps.getInfo(job.productId, job.kind === "draft");
        } catch (e) {
          if (isHardReadFailure(e)) return failed(`không đọc được thông tin SP: ${trunc(e?.message || e, 120)}`);
          earlyInfo = null;
        }
        { const g = gone(); if (g) return g; }
        if (earlyInfo) {
          if (earlyInfo.sku !== job.sku) return skipped(`SKU trên Shopee (${earlyInfo.sku || "trống"}) khác kế hoạch (${job.sku}) — bỏ SP này`);
          if (earlyInfo.videoCount > 0) return { status: "skipped", reason: "đã có video", confirmedHasVideo: true };
        }
      }
    }

    say("Đang chờ ô video…");
    let infoFailRetries = 0;
    const MAX_INFO_FAIL_RETRIES = 3;
    let domRechecked = false;
    const slot = await waitUntil(async () => {
      const inp = ui.fileInput();
      if (inp) return { input: inp };
      const domHint = ui.hasVideo();
      const needRetry = (earlyInfo === null && infoFailRetries < MAX_INFO_FAIL_RETRIES) || (earlyInfo !== null && domHint && !domRechecked);
      if (typeof deps.getInfo === "function" && needRetry) {
        const retryGapMs = earlyInfo !== null ? 2500 : 5000;
        if (lastInfoTryAt === null || now() - lastInfoTryAt >= retryGapMs) {
          lastInfoTryAt = now();
          if (earlyInfo !== null) domRechecked = true;
          else infoFailRetries += 1;
          try {
            if (!shopChecked && typeof deps.readShop === "function") {
              const sId = await deps.readShop();
              if (sId !== job.shopId) return { shopChangedTo: sId };
              shopChecked = true;
            }
            const inf = await deps.getInfo(job.productId, job.kind === "draft");
            if (inf) {
              earlyInfo = inf;
              if (inf.sku !== job.sku) return { skuMismatch: inf.sku };
              if (inf.videoCount > 0) return { confirmedHasVideo: true };
            }
          } catch (e) {
            if (isHardReadFailure(e)) {
              return {
                hardFail: !shopChecked
                  ? `không kiểm được shop: ${trunc(e?.message || e, 120)}`
                  : `không đọc được thông tin SP: ${trunc(e?.message || e, 120)}`,
              };
            }
            /* lỗi mạng tạm: thử lại ở nhịp kế */
          }
        }
      }
      if (domHint && typeof deps.getInfo !== "function") return { domHasVideo: true };
      return null;
    }, VIDEO.inputWaitMs, deps);
    { const g = gone(); if (g) return g; }
    if (!slot) return failed(`không thấy ô video sau ${VIDEO.inputWaitMs / 1000} giây — nghi giao diện Shopee đổi`);
    if (slot.hardFail) return failed(slot.hardFail);
    if ("shopChangedTo" in slot) return failed(`shop đã đổi giữa lượt (kế hoạch ${job.shopId}, bây giờ ${slot.shopChangedTo})`, { shopChanged: true });
    if ("skuMismatch" in slot) return skipped(`SKU trên Shopee (${slot.skuMismatch || "trống"}) khác kế hoạch (${job.sku}) — bỏ SP này`);
    if (slot.confirmedHasVideo) return { status: "skipped", reason: "đã có video", confirmedHasVideo: true };
    if (slot.domHasVideo) return skipped("đã có video");
    if (deps.bridgePing && !(await deps.bridgePing())) return failed(BRIDGE_MISSING_MSG);   // cầu nối chưa nạp (tab chưa F5 sau khi cập nhật extension): không có tin response thì không xác nhận được lưu

    if (!shopChecked) {
      let shopId;
      try { shopId = await deps.readShop(); } catch (e) { return failed(`không kiểm được shop: ${trunc(e?.message || e, 120)}`); }
      if (shopId !== job.shopId) return failed(`shop đã đổi giữa lượt (kế hoạch ${job.shopId}, bây giờ ${shopId})`, { shopChanged: true });
    }

    let info = earlyInfo;
    if (!info) {
      try { info = await deps.getInfo(job.productId, job.kind === "draft"); } catch (e) { return failed(`không đọc được thông tin SP: ${trunc(e?.message || e, 120)}`); }
    }
    if (info.sku !== job.sku) return skipped(`SKU trên Shopee (${info.sku || "trống"}) khác kế hoạch (${job.sku}) — bỏ SP này`);
    if (info.videoCount > 0) return { status: "skipped", reason: "đã có video", confirmedHasVideo: true };
    if (slot.input && ui.hasVideo()) return skipped("đã có video");
    const input = slot.input;
    { const g = gone() ?? wrongPage(); if (g) return g; }

    say("Đang tải video từ app…");
    let bytes;
    try { bytes = await deps.fetchVideo(job); } catch (e) { return failed(`không tải được video từ app: ${trunc(e?.message || e, 160)}`); }
    if (!bytes || bytes.length !== job.bytes) return failed(`video nhận về ${bytes?.length ?? 0} byte, kế hoạch ${job.bytes} byte`);

    // Tải video có thể mất lâu: trang có thể đã đổi sang SP khác (hoặc lượt đã kết thúc) trong lúc đó → kiểm lại ngay trước khi gán file.
    { const g = gone() ?? wrongPage(); if (g) return g; }
    say("Đang gán video vào ô video…");
    try { ui.assignFile(input, bytes, `${job.sku}.mp4`); } catch (e) { return failed(`không gán được file vào ô video: ${trunc(e?.message || e, 120)}`); }
    const modal = await waitUntil(() => ui.editModal(), VIDEO.modalWaitMs, deps);
    { const g = gone(); if (g) return g; }
    if (!modal) return failed(`không thấy hộp "${VIDEO_UI.modalTitle}" sau ${VIDEO.modalWaitMs / 1000} giây`);
    // Nút "Xác nhận" có thể còn disabled lúc hộp vừa hiện (Shopee đang tải xem trước / thanh cắt) → chờ nó bấm được rồi mới bấm.
    say("Đang chờ nút Xác nhận bấm được…");
    const confirmBtn = await waitUntil(() => ui.confirmButton(modal), VIDEO.confirmWaitMs, deps);
    { const g = gone(); if (g) return g; }
    if (!confirmBtn) {
      let diag = null;
      try { diag = typeof ui.modalDiag === "function" ? ui.modalDiag(modal) : null; } catch (_) { /* chẩn đoán lỗi không được che lý do chính */ }
      if (diag) deps.log?.(`gắn video: nút "${VIDEO_UI.confirmText}" không bấm được sau ${VIDEO.confirmWaitMs / 1000} giây — ${diag.full}`);
      return failed(`không bấm được nút "${VIDEO_UI.confirmText}" trong hộp "${VIDEO_UI.modalTitle}" sau ${VIDEO.confirmWaitMs / 1000} giây${diag ? ` — ${diag.short}` : ""}`);
    }
    ui.click(confirmBtn);

    say("Shopee đang xử lý video…");
    let uploadProblemAt = null;
    let stable = 0;                  // số lần kiểm liên tiếp thấy "xong xử lý"
    let lastCheckAt = null;
    let lastBusy = null;
    const processed = await waitUntil(() => {
      const busy = ui.processing() ? `chữ "${VIDEO_UI.processingText}"` : ui.busy();
      lastBusy = busy || null;
      // "Xong" = có thời lượng, không còn chữ "Đang xử lý", không còn tiến độ / lớp phủ / phần trăm trong khối video — và phải GIỮ NGUYÊN qua VIDEO.stableChecks lần kiểm cách nhau VIDEO.stableGapMs
      // (một nhịp "thấy xong" thoáng qua trong lúc Shopee đang chuyển trạng thái không đủ để bấm lưu).
      if (ui.duration() && !busy) {
        const t = now();
        if (lastCheckAt === null || t - lastCheckAt >= VIDEO.stableGapMs) { stable++; lastCheckAt = t; }
        if (stable >= VIDEO.stableChecks) return { ok: true };
        return null;
      }
      stable = 0;
      lastCheckAt = null;
      // Đang xử lý (chữ "Đang xử lý" / tiến độ) thì ui.uploadError() đã bỏ qua mọi phần tử chỉ mang chữ tiến độ; chỉ chữ lỗi thật ("Tải lên thất bại"…) mới khởi động hạn ân hạn.
      const e = ui.uploadError();
      if (e) {
        uploadProblemAt ??= now();
        if (now() - uploadProblemAt >= VIDEO.problemGraceMs) return { error: e };
      } else uploadProblemAt = null;
      return null;
    }, VIDEO.processWaitMs, deps);
    { const g = gone(); if (g) return g; }
    if (!processed) {
      // chẩn đoán cho lần chạy thật: những phần tử nào còn khớp busySelectors (tag + class) — để sửa danh sách selector đoán
      const left = (typeof ui.busyList === "function" ? ui.busyList() : []);
      deps.log?.(`gắn video: hết hạn chờ xử lý (${VIDEO.processWaitMs / 1000} giây), còn thấy: ${left.length > 0 ? left.join("; ") : "(không phần tử nào khớp)"}`);
      return failed(`video chưa xử lý xong sau ${VIDEO.processWaitMs / 1000} giây${lastBusy ? ` (còn thấy ${lastBusy})` : ""}`);
    }
    if (processed.error) return failed(`Shopee báo lỗi khi tải video: ${processed.error}`);

    const label = VIDEO_SAVE_LABEL[job.kind];
    if (!ui.findButton(label)) say(`Đang chờ nút "${label}"…`);
    const button = await waitUntil(() => ui.findButton(label), VIDEO.saveButtonWaitMs, deps);
    { const g = gone(); if (g) return g; }
    if (!button) {
      let diag = null;
      try { diag = typeof ui.footerDiag === "function" ? ui.footerDiag() : null; } catch (_) { /* chẩn đoán lỗi không được che lý do chính */ }
      if (diag) deps.log?.(`gắn video: không thấy nút "${label}" (hiện và bật) sau ${VIDEO.saveButtonWaitMs / 1000} giây — ${diag.full}`);
      return failed(`không thấy nút "${label}" (hiện và bật) sau ${VIDEO.saveButtonWaitMs / 1000} giây${diag ? ` — ${diag.short}` : ""}`);
    }
    { const g = wrongPage(); if (g) return g; }
    // Báo background TRƯỚC khi bấm (trang chuyển đi giữa chừng thì background biết đã bấm lưu). Không trả ok:true = lượt đã kết thúc / mất khoá / SP này đã bị ghi lỗi → TUYỆT ĐỐI không bấm lưu.
    let ph;
    try { ph = await deps.onPhase?.("saving"); } catch (e) { return failed(`không báo được background trước khi lưu (${trunc(e?.message || e, 100)}) — không bấm lưu`); }
    if (deps.onPhase && !(ph && ph.ok === true)) return failed("lượt đã kết thúc / mất khoá chung (background không nhận báo 'saving') — không bấm lưu");
    { const g = gone() ?? wrongPage(); if (g) return g; }                                   // lần cuối, ngay trước khi bấm
    const mark = events.mark();
    say(`Đang bấm "${label}"…`);
    ui.click(button);

    const BID_MODAL_MAX_CLICKS = 2;
    const BID_MODAL_RETRY_GAP_MS = 5_000;
    const logged = new Set();
    let problemAt = null;
    let bidModalClicks = 0;
    let lastBidModalClickAt = null;
    const outcome = await waitUntil(() => {
      const evs = events.since(mark);
      for (const e of evs) if (!logged.has(e.seq)) { logged.add(e.seq); deps.log?.(`gắn video lưu: POST ${e.path} HTTP ${e.status ?? "?"} code ${e.code ?? "?"} product_id ${e.productId ?? "?"}`); }
      const mine = evs.filter((e) => isSaveEventFor(job.kind, e));
      const good = mine.find(isOkSaveEvent);
      if (good) return { good };
      const bad = mine.find((e) => !isOkSaveEvent(e));
      if (!bad) {
        const onlyBtn = typeof ui.saveOnlyModalButton === "function" ? ui.saveOnlyModalButton() : null;
        if (onlyBtn) {
          if (gone() || wrongPage()) return null;
          const t = now();
          let clickedNow = false;
          if (bidModalClicks < BID_MODAL_MAX_CLICKS && (lastBidModalClickAt === null || t - lastBidModalClickAt >= BID_MODAL_RETRY_GAP_MS)) {
            bidModalClicks++;
            lastBidModalClickAt = t;
            clickedNow = true;
            const btnText = normText(onlyBtn.textContent) || VIDEO_UI.saveOnlyModalText;
            deps.log?.(`gắn video lưu: gặp hộp thoại đấu giá — bấm "${btnText}"`);
            say(`Đang bấm "${btnText}"…`);
            ui.click(onlyBtn);
          }
          if (clickedNow || bidModalClicks < BID_MODAL_MAX_CLICKS || (lastBidModalClickAt !== null && t - lastBidModalClickAt < BID_MODAL_RETRY_GAP_MS)) {
            problemAt = null;
            return null;
          }
        }
      }
      const problem = bad ? `Shopee trả HTTP ${bad.status ?? "?"}, code ${bad.code ?? "?"} (${bad.path})` : ui.errorText();
      if (problem) {
        problemAt ??= now();
        if (now() - problemAt >= VIDEO.problemGraceMs) return { problem };
      } else problemAt = null;
      return null;
    }, VIDEO.resultWaitMs, deps);
    if (!outcome) {
      const g = gone();
      if (g) return { ...g, clicked: true };
      const hint = ui.errorText();
      // Bản nháp: path của nút "Hiển thị" chưa biết nên "không thấy response" KHÔNG phải bằng chứng lỗi → thử kiểm lại theo id nháp; không kết luận được thì "chưa xác minh" (trung tính), không phải lỗi.
      if (job.kind === "draft") {
        say("Chưa thấy response lưu — thử kiểm lại video theo id bản nháp…");
        deps.log?.(`gắn video lưu: không thấy response nào sau ${VIDEO.resultWaitMs / 1000} giây (bản nháp) — thử kiểm get_product_info(${job.productId}, is_draft=false)`);
        return { ...(await verifyAfterSave(deps, job, null)), clicked: true };
      }
      return failed(`không thấy response lưu — xem console ("[seller-sync] gắn video lưu"; đã chờ ${VIDEO.resultWaitMs / 1000} giây)${hint ? ` (trang báo: ${hint})` : ""}`, { clicked: true });
    }
    if (outcome.problem) return failed(`lưu không thành công: ${outcome.problem}`, { clicked: true });

    // Kiểm lại bằng get_product_info(is_draft=false). SP đang bán: LUÔN theo job.productId (id không đổi sau khi lưu). Bản nháp: theo product_id trong response (SP mới sau khi hiển thị), thiếu thì thử theo job.productId.
    const savedId = job.kind === "live" ? job.productId : (outcome.good.productId ?? null);
    try { await deps.onSaved?.(savedId); } catch (_) { /* báo background lỗi: vẫn kiểm video ở trang này */ }
    say("Đã lưu — đang kiểm lại video trên Shopee…");
    return { ...(await verifyAfterSave(deps, job, savedId)), clicked: true };
  };

  /** Bộ chuyển DOM của trang sửa SP (selector trong VIDEO_UI). env = { document, DataTransfer, File, Event } — truyền vào để test bằng DOM giả. */
  const makeVideoUi = (env) => {
    const doc = env.document;
    const visible = (el) => Boolean(el) && (typeof el.getClientRects === "function" ? el.getClientRects().length > 0 : !el.hidden);
    const visibleBox = (el) => {
      if (!visible(el)) return false;
      if (typeof el.getBoundingClientRect === "function") {
        const r = el.getBoundingClientRect();
        if (!r || !(r.width > 0 && r.height > 0)) return false;
      }
      if (typeof env.getComputedStyle === "function" && (typeof el.getBoundingClientRect === "function" || typeof el.tagName === "string" || el.style !== undefined)) {
        for (let n = el; n && n !== doc && n !== doc.documentElement; n = n.parentElement) {
          let st = null;
          try { st = env.getComputedStyle(n); } catch (_) { st = null; }
          if (!st) continue;
          if (st.display === "none" || st.visibility === "hidden" || parseFloat(st.opacity) === 0) return false;
        }
      }
      return true;
    };
    const isBtnDisabled = (b) =>
      !b
      || Boolean(b.disabled)
      || b.getAttribute?.("aria-disabled") === "true"
      || (typeof b.getAttribute === "function" && b.getAttribute("disabled") !== null && b.getAttribute("disabled") !== undefined)
      || String(b.className ?? b.getAttribute?.("class") ?? "").split(/\s+/).some((c) => c === "disabled" || c === "eds-button--disabled");
    const all = (sel, root = doc) => (typeof root?.querySelectorAll === "function" ? [...root.querySelectorAll(sel)] : []);
    const block = () => doc.querySelector(VIDEO_UI.block);
    const inModal = (b) => {
      if (typeof b?.closest === "function" && b.closest(`${VIDEO_UI.modal}, ${VIDEO_UI.bidModalBox}`)) return true;
      for (const m of [...all(VIDEO_UI.modal), ...all(VIDEO_UI.bidModalBox)]) {
        if (m === b || (typeof m?.contains === "function" && m.contains(b)) || all("button", m).includes(b)) return true;
      }
      return false;
    };
    const firstError = () => {
      for (const sel of VIDEO_UI.errorSelectors) {
        for (const el of all(sel)) {
          const t = visible(el) ? normText(el.textContent) : "";
          // "Đang xử lý" hoặc chuỗi chỉ mang phần trăm tiến độ ("0%", "8%", "40%", "100%"…) là TRẠNG THÁI tiến độ của Shopee (có phần tử class chứa "error" mang chữ này lúc tải/xử lý video), không phải lỗi → bỏ qua.
          if (!t || t.includes(VIDEO_UI.processingText) || /^\d{1,3}(?:[.,]\d+)?\s*%$/.test(t)) continue;
          return t.length > 200 ? t.slice(0, 200) : t;
        }
      }
      return null;
    };
    /** Phần tử còn HIỆN thật: có hộp hiển thị, và (nếu có getComputedStyle) chính nó + tổ tiên tới khối video không display:none / visibility:hidden / opacity 0 (lớp phủ "hiện khi rê chuột" thường opacity 0). */
    const shown = (el, root) => {
      if (!visible(el)) return false;
      if (typeof env.getComputedStyle !== "function") return true;
      for (let n = el; n && n !== root; n = n.parentElement) {
        let st = null;
        try { st = env.getComputedStyle(n); } catch (_) { st = null; }
        if (!st) continue;
        if (st.display === "none" || st.visibility === "hidden" || parseFloat(st.opacity) === 0) return false;
      }
      return true;
    };
    const buttonsByText = (label, root = doc, selector = "button") =>
      all(selector, root).filter((b) => normText(b.textContent) === label && visibleBox(b) && !isBtnDisabled(b));
    /** Mô tả nút cho chẩn đoán: chữ (cắt 40) + [tắt] nếu disabled / aria-disabled / eds-button--disabled; withClass → thêm class (cắt 50). */
    const describeButton = (b, withClass) => {
      const off = isBtnDisabled(b);
      const cls = normText(b.className ?? b.getAttribute?.("class") ?? "");
      return `"${trunc(normText(b.textContent), 40)}"${off ? "[tắt]" : ""}${withClass && cls ? `{${trunc(cls, 50)}}` : ""}`;
    };
    const matchSaveBtn = (b, label) => {
      const txt = normText(b.textContent);
      return txt === label && !/đấu\s*giá/i.test(txt) && !inModal(b) && visibleBox(b) && !isBtnDisabled(b);
    };
    return {
      fileInput: () => doc.querySelector(VIDEO_UI.input) ?? doc.querySelector('.video-manager input[type=file][accept*="video"], .video-manager input[type=file][accept*=".mp4"]'),
      /** Khối video đã có video: có thời lượng / thẻ video, hoặc có ảnh mà khối không còn chữ "Thêm video". */
      hasVideo: () => {
        const b = block();
        if (!b) return false;
        if (b.querySelector(".video-duration") || b.querySelector("video")) return true;
        return Boolean(b.querySelector("img")) && !normText(b.textContent).includes(VIDEO_UI.emptyText);
      },
      editModal: () => all(VIDEO_UI.modal).find((m) => visible(m) && normText(m.textContent).includes(VIDEO_UI.modalTitle)) ?? null,
      /** Nút "Xác nhận" bấm được TRONG đúng hộp đó: ưu tiên button.eds-button--primary, không có thì bất kỳ button nào của hộp mang chữ "Xác nhận" (hiện, không disabled); không có → null. */
      confirmButton: (modal) => buttonsByText(VIDEO_UI.confirmText, modal, VIDEO_UI.modalConfirm)[0] ?? buttonsByText(VIDEO_UI.confirmText, modal)[0] ?? null,
      /** Bấm "Xác nhận" TRONG đúng hộp đó bằng button.click() (một lần kiểm, không chờ). */
      confirmModal: (modal) => {
        const btn = buttonsByText(VIDEO_UI.confirmText, modal, VIDEO_UI.modalConfirm)[0];
        if (!btn) return false;
        btn.click();
        return true;
      },
      /** Chẩn đoán hộp khi "Xác nhận" không bấm được: { short, full } — các nút của hộp (chữ, tắt, class) + chữ cảnh báo trong hộp (không tính tiêu đề, gợi ý "Kéo để chọn cắt video…", chữ nút; tối đa ~200 ký tự). */
      modalDiag: (modal) => {
        const btns = all("button", modal);
        const btnTexts = new Set(btns.map((b) => normText(b.textContent)));
        const warns = [];
        for (const el of all("*", modal)) {
          if (el.children?.length) continue;                                                // chỉ phần tử lá (chữ không bị lặp ở tổ tiên)
          const t = normText(el.textContent);
          if (!t || t === VIDEO_UI.modalTitle || t.startsWith(VIDEO_UI.dragHint) || btnTexts.has(t) || warns.includes(t)) continue;
          warns.push(t);
        }
        const warn = trunc(warns.join(" | "), 200);
        const list = (withClass) => (btns.length > 0 ? btns.map((b) => describeButton(b, withClass)).join(", ") : "(không có nút)");
        const tail = warn ? `; chữ khác trong hộp: ${warn}` : "";
        return { short: `nút trong hộp: ${list(true)}${tail}`, full: `nút trong hộp: ${list(true)}${tail}` };
      },
      /** Chẩn đoán khi không thấy nút lưu: các nút ĐANG HIỆN ở thanh dưới / chân trang (nếu không nhận ra thanh dưới thì mọi nút đang hiện) — chữ + [tắt]. { short (≤ ~200 ký tự), full }. */
      footerDiag: () => {
        let btns = all(VIDEO_UI.footerButtons).filter((b) => visible(b) && normText(b.textContent));
        let where = "thanh dưới";
        if (btns.length === 0) { btns = all("button").filter((b) => visible(b) && normText(b.textContent)); where = "toàn trang (không nhận ra thanh dưới)"; }
        const full = `nút đang hiện ở ${where}: ${btns.length > 0 ? btns.map((b) => describeButton(b, true)).join(", ") : "(không có)"}`;
        // Nguyên nhân có thể: ô đồng ý "Điều khoản" chưa tick (nút bị tắt), video còn xử lý, thiếu trường bắt buộc → báo thêm 3 thứ (CHỈ chẩn đoán, không tự tick gì).
        const agree = (() => {
          const hasTerms = (el) => { for (let n = el, d = 0; n && d < 4; n = n.parentElement, d++) if (normText(n.textContent).includes(VIDEO_UI.termsText)) return true; return false; };
          const box = all("input[type=checkbox]").find(hasTerms);
          if (box) return box.checked === true || box.getAttribute?.("aria-checked") === "true" ? "đã tick" : "CHƯA tick";
          const fake = all("[class*=\"checkbox\"]").find((el) => normText(el.textContent).includes(VIDEO_UI.termsText));
          if (fake) return /(^|[ _-])checked/.test(normText(fake.className)) && !/unchecked/.test(normText(fake.className)) ? "đã tick" : "CHƯA tick (đoán theo class)";
          return "không thấy ô";
        })();
        const key = all("button").filter((b) => VIDEO_UI.keyButtonTexts.includes(normText(b.textContent)))
          .map((b) => `"${normText(b.textContent)}"${visibleBox(b) ? "" : "[ẩn]"}${isBtnDisabled(b) ? "[tắt]" : ""}`);
        const reds = [];
        for (const el of all(VIDEO_UI.formErrorSelector)) { const t = normText(el.textContent); if (t && visible(el) && !reds.includes(t)) reds.push(trunc(t, 60)); if (reds.length >= 3) break; }
        const extra = `; ô "Điều khoản": ${agree}; nút chính: ${key.length > 0 ? key.join(", ") : "(không thấy)"}; lỗi đỏ: ${reds.length > 0 ? reds.join(" | ") : "(không)"}`;
        return { short: trunc((btns.length > 0 ? `nút đang hiện ở ${where}: ${btns.map((b) => describeButton(b, false)).join(", ")}` : full) + extra, 450), full: full + extra };
      },
      processing: () => normText(block()?.textContent).includes(VIDEO_UI.processingText),
      /** Còn dấu hiệu đang tải / xử lý ngoài chữ "Đang xử lý" (chữ phần trăm, hoặc phần tử tiến độ / quay / lớp phủ ĐANG HIỆN trong khối video)? → mô tả dấu hiệu, hoặc null. */
      busy: () => {
        const b = block();
        if (!b) return null;
        if (/\d{1,3}\s*%/.test(normText(b.textContent))) return "chữ phần trăm";
        for (const sel of VIDEO_UI.busySelectors) if (all(sel, b).some((el) => shown(el, b))) return `phần tử ${sel}`;
        return null;
      },
      /** Mọi dấu hiệu "còn bận" đang khớp (log chẩn đoán khi hết hạn chờ xử lý): chữ "Đang xử lý" / phần trăm và từng phần tử đang hiện dạng `tag.class (selector)`. */
      busyList: () => {
        const b = block();
        if (!b) return [];
        const out = [];
        if (normText(b.textContent).includes(VIDEO_UI.processingText)) out.push(`chữ "${VIDEO_UI.processingText}"`);
        if (/\d{1,3}\s*%/.test(normText(b.textContent))) out.push("chữ phần trăm");
        for (const sel of VIDEO_UI.busySelectors) for (const el of all(sel, b)) if (shown(el, b)) out.push(`${String(el.tagName ?? "?").toLowerCase()}.${normText(el.className).replace(/ /g, ".").slice(0, 80)} (${sel})`);
        return out.slice(0, 20);
      },
      duration: () => normText(doc.querySelector(VIDEO_UI.duration)?.textContent) || null,
      uploadError: firstError,
      errorText: firstError,
      /** Nút lưu ở thanh dưới theo ĐÚNG chữ, đang hiện và không disabled; loại trừ mọi nút trong modal và nút chứa "đấu giá". */
      findButton: (label) => {
        if (!label || /đấu\s*giá/i.test(label)) return null;
        const bar = doc.querySelector?.(VIDEO_UI.buttonBar) ?? null;
        if (bar && visibleBox(bar)) {
          const barBtns = all("button", bar);
          const inBar = barBtns.find((b) => matchSaveBtn(b, label));
          if (inBar) return inBar;
          const presentInBar = barBtns.some((b) => {
            const txt = normText(b.textContent);
            return txt === label && !/đấu\s*giá/i.test(txt) && !inModal(b) && visibleBox(b);
          });
          if (presentInBar) return null;
        }
        return all("button").find((b) => matchSaveBtn(b, label)) ?? null;
      },
      /** Nút "Chỉ cập nhật giá gốc" trong hộp thoại gợi ý tham gia Đấu Giá Rẻ Vô Địch sau khi bấm "Cập nhật" (hoặc null nếu không có hộp thoại đó đang mở). */
      saveOnlyModalButton: () => {
        const uniq = [...new Set([...all(VIDEO_UI.modal), ...all(VIDEO_UI.bidModalBox)])];
        const boxes = uniq.filter((m) => !uniq.some((c) => c !== m && typeof m?.contains === "function" && m.contains(c)));
        for (let i = boxes.length - 1; i >= 0; i--) {
          const m = boxes[i];
          const txt = normText(m?.textContent);
          if (txt.includes(VIDEO_UI.modalTitle)) continue;
          const btns = all("button", m);
          if (!visibleBox(m) && !btns.some(visibleBox)) continue;
          const isBidModal =
            (typeof m?.querySelector === "function" && Boolean(m.querySelector(VIDEO_UI.bidModalContent)))
            || /đấu\s*giá/i.test(txt)
            || btns.some((b) => /^chỉ\s+cập\s+nhật\b/i.test(normText(b.textContent)));
          if (!isBidModal) continue;
          const safeBtns = btns.filter((b) => {
            if (!visibleBox(b) || isBtnDisabled(b)) return false;
            const cls = String(b.className ?? b.getAttribute?.("class") ?? "");
            if (cls.includes("eds-modal__close")) return false;
            const bt = normText(b.textContent);
            return Boolean(bt) && !/đấu\s*giá|xóa|xoá|ẩn|hủy|huỷ|cancel|delete/i.test(bt);
          });
          const exact = safeBtns.find((b) => normText(b.textContent) === VIDEO_UI.saveOnlyModalText);
          if (exact) return exact;
          const fallback = safeBtns.find((b) => /^chỉ\s+cập\s+nhật\b/i.test(normText(b.textContent)));
          if (fallback) return fallback;
        }
        return null;
      },
      click: (el) => el.click(),
      /** Gán file vào ô video như người dùng chọn file: DataTransfer → input.files → change (bubbles). */
      assignFile: (input, bytes, filename) => {
        const file = new env.File([bytes], filename, { type: "video/mp4" });
        const dt = new env.DataTransfer();
        dt.items.add(file);
        input.files = dt.files;
        input.dispatchEvent(new env.Event("change", { bubbles: true }));
      },
    };
  };

  // ── Tin của page-bridge.js (phần NGHE): chỉ { path, status, code, product_id } của POST /api/… không phải get_ / search_ / check_ ──
  /** Tin "evt" từ cầu nối → { path, status, code, productId } hoặc null (tin lạ / path ngoài tiền tố / path đọc get_ search_ check_). Không nhận gì khác. */
  const parseBridgeEvent = (d) => {
    if (!isObj(d) || d.tag !== BRIDGE_TAG || d.kind !== "evt") return null;
    const path = typeof d.path === "string" ? d.path : "";
    if (path.length > 200 || !path.startsWith(VIDEO_WATCH_PREFIX) || VIDEO_WATCH_SKIP.some((s) => path.includes(s))) return null;
    return {
      path, status: Number.isInteger(d.status) ? d.status : null, code: Number.isInteger(d.code) ? d.code : null,
      productId: typeof d.product_id === "number" ? toId(d.product_id) : null,
    };
  };
  /** Nghe các tin "evt" trên cửa sổ `win` (chỉ chính cửa sổ này, cùng origin). mark() = mốc hiện tại; since(mark) = các tin sau mốc; dispose() ngừng nghe. */
  const makeBridgeEventLog = (win) => {
    const events = [];
    let seq = 0;
    const onMessage = (ev) => {
      if (ev.source !== win || ev.origin !== win.location.origin) return;
      const e = parseBridgeEvent(ev.data);
      if (!e) return;
      events.push({ ...e, seq: ++seq });
      if (events.length > 100) events.shift();
    };
    win.addEventListener("message", onMessage);
    const watch = (on) => { try { win.postMessage({ tag: BRIDGE_TAG, kind: "watch", on }, win.location.origin); } catch (_) { /* cầu nối không nghe được: không có tin → bước báo lỗi hết hạn */ } };
    watch(true);                                   // cầu nối chỉ báo tin khi được bật; tắt lại khi xong
    return { mark: () => seq, since: (mark) => events.filter((e) => e.seq > mark), dispose: () => { watch(false); win.removeEventListener("message", onMessage); } };
  };

  // ── Chuyển bytes video background → content theo mẩu ≤ VIDEO.chunkBytes (tin nhắn extension chỉ mang JSON → base64) ──
  const B64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
  const B64_INDEX = (() => { const m = {}; for (let i = 0; i < 64; i++) m[B64[i]] = i; return m; })();
  const bytesToBase64 = (u8) => {
    const out = [];
    for (let i = 0; i < u8.length; i += 3) {
      const a = u8[i];
      const b = i + 1 < u8.length ? u8[i + 1] : 0;
      const c = i + 2 < u8.length ? u8[i + 2] : 0;
      const n = (a << 16) | (b << 8) | c;
      out.push(B64[(n >> 18) & 63], B64[(n >> 12) & 63], i + 1 < u8.length ? B64[(n >> 6) & 63] : "=", i + 2 < u8.length ? B64[n & 63] : "=");
    }
    return out.join("");
  };
  const base64ToBytes = (s) => {
    if (typeof s !== "string" || s.length % 4 !== 0 || !/^[A-Za-z0-9+/]*={0,2}$/.test(s)) throw new Error("base64 sai dạng");
    const pad = s.endsWith("==") ? 2 : s.endsWith("=") ? 1 : 0;
    const out = new Uint8Array((s.length / 4) * 3 - pad);
    let o = 0;
    for (let i = 0; i < s.length; i += 4) {
      const n = (B64_INDEX[s[i]] << 18) | (B64_INDEX[s[i + 1]] << 12) | ((B64_INDEX[s[i + 2]] ?? 0) << 6) | (B64_INDEX[s[i + 3]] ?? 0);
      if (o < out.length) out[o++] = (n >> 16) & 255;
      if (o < out.length) out[o++] = (n >> 8) & 255;
      if (o < out.length) out[o++] = n & 255;
    }
    return out;
  };
  /** Số mẩu để chuyển `total` byte. */
  const chunkCount = (total, size = VIDEO.chunkBytes) => Math.ceil(total / size);
  /** Ghép các mẩu (Uint8Array) lại; tổng phải đúng `expected` byte, không thì ném. */
  const assembleChunks = (parts, expected) => {
    const total = parts.reduce((n, p) => n + p.length, 0);
    if (total !== expected) throw new Error(`ghép mẩu: ${total} byte, cần ${expected}`);
    const out = new Uint8Array(total);
    let o = 0;
    for (const p of parts) { out.set(p, o); o += p.length; }
    return out;
  };
  /** Tải bytes video của việc `index` từ background theo mẩu (send = chrome.runtime.sendMessage). Ném khi thiếu / sai cỡ. */
  const downloadVideoBytes = async (send, index, expected) => {
    const info = await send({ type: "SELLER_VIDEO_FILE_INFO", index });
    if (!isObj(info) || info.ok !== true) throw new Error(isObj(info) && info.reason ? info.reason : "không lấy được thông tin file video từ background");
    if (info.bytes !== expected || !Number.isInteger(info.chunks) || info.chunks !== chunkCount(expected)) throw new Error(`background báo ${info.bytes} byte / ${info.chunks} mẩu, kế hoạch ${expected} byte`);
    const parts = [];
    for (let n = 0; n < info.chunks; n++) {
      const r = await send({ type: "SELLER_VIDEO_FILE_CHUNK", index, n });
      if (!isObj(r) || r.ok !== true) throw new Error(isObj(r) && r.reason ? r.reason : `không lấy được mẩu ${n + 1}/${info.chunks}`);
      const bytes = base64ToBytes(r.data);
      if (bytes.length > VIDEO.chunkBytes) throw new Error(`mẩu ${n + 1} lớn hơn ${VIDEO.chunkBytes} byte`);
      parts.push(bytes);
    }
    return assembleChunks(parts, expected);
  };

  // ── Báo cáo lượt (background dựng từ trạng thái lượt) ──
  /**
   * run = { jobs, results: [{ index, sku, kind, status: "attached"|"skipped"|"failed", reason }], skippedPlan: [{ sku, name, kind, reason, productId }], stopReason, interrupted, syncText }.
   * Trả { at, attached, failed, skipped, notDone, text, errors: [{ sku, kind, reason }], skippedList: [...], errorLines, skippedLines }.
   */
  const buildVideoReport = (run, at = Date.now()) => {
    const res = run.results ?? [];
    const attached = res.filter((r) => r.status === "attached").length;
    const failedList = res.filter((r) => r.status === "failed");
    const unverifiedList = res.filter((r) => r.status === "unverified");   // bản nháp đã bấm Hiển thị, chưa xác minh được video — KHÔNG phải lỗi
    const skippedRun = res.filter((r) => r.status === "skipped");
    const skippedList = [...(run.skippedPlan ?? []), ...skippedRun.map((r) => ({ productId: r.productId ?? null, sku: r.sku, name: "", kind: r.kind, reason: r.reason }))];
    const notDone = Math.max(0, (run.jobs?.length ?? 0) - res.length);
    const reason = run.interrupted ?? run.stopReason ?? null;
    // Lượt tự chạy nhiều đợt (run.batchCount > 1): số liệu là TỔNG các đợt, đầu dòng ghi rõ "Đợt 1–k".
    const batches = Number.isInteger(run.batchCount) && run.batchCount > 1 ? run.batchCount : 0;
    const head = `${reason || failedList.length > 0 ? "✗" : unverifiedList.length > 0 ? "⚠" : "✓"} ${batches > 0 ? `Đợt 1–${batches}: đã` : "Đã"} gắn ${attached}, lỗi ${failedList.length}, bỏ qua ${skippedList.length}${unverifiedList.length > 0 ? `, chưa xác minh ${unverifiedList.length}` : ""}`;
    const unverifiedLines = unverifiedList.map((r) => `${r.sku}	${r.reason}`);
    const shownUnv = unverifiedList.slice(0, 10).map((r) => `• ${r.sku}`);
    const errors = failedList.map((r) => ({ sku: r.sku, kind: r.kind, reason: r.reason }));
    const errorLines = errors.map((e) => `${e.sku}\t${e.reason}`);
    const shown = errors.slice(0, 10).map((e) => `• ${e.sku}: ${e.reason}`);
    const text = [
      head + (notDone > 0 ? `; chưa làm ${notDone} SP` : ""),
      ...(reason ? [`Dừng: ${reason}`] : []),
      ...(typeof run.chainNote === "string" && run.chainNote ? [run.chainNote] : []),      // lý do kết thúc BÌNH THƯỜNG của lượt tự chạy (vd hết SP cần gắn) — không phải lỗi nên không đánh dấu ✗
      ...shown, ...(errors.length > shown.length ? [`… và ${errors.length - shown.length} lỗi khác (bấm "Chép lỗi" để lấy đủ)`] : []),
      ...(unverifiedList.length > 0 ? [`Chưa xác minh ${unverifiedList.length} SP (đã bấm Hiển thị, chưa kiểm được video — kiểm lại trên Seller Centre; nút "Chép chưa xác minh" lấy đủ danh sách):`, ...shownUnv, ...(unverifiedList.length > shownUnv.length ? [`… và ${unverifiedList.length - shownUnv.length} SP khác`] : [])] : []),
      ...(run.syncText ? [run.syncText] : []),
    ].join("\n");
    const idSp = (r) => ({ kind: r.kind === "draft" ? "draft" : "live", productId: r.productId ?? null, reason: r.reason ?? null });
    const attachedItems = res.filter((r) => r.status === "attached").map(idSp);
    const failedItems = failedList.map(idSp);
    const skippedItems = skippedList.map(idSp);
    const unverifiedItems = unverifiedList.map(idSp);
    return { at, attached, failed: failedList.length, unverified: unverifiedList.length, skipped: skippedList.length, notDone, interrupted: run.interrupted ?? null, stopReason: run.stopReason ?? null, text, errors, skippedList, errorLines, unverifiedLines, skippedLines: videoSkipLines(skippedList), attachedItems, failedItems, skippedItems, unverifiedItems };
  };

  Object.defineProperty(globalThis, "__shopeeSellerSyncCore", {
    value: Object.freeze({
      ORIGIN, API, STATUS, EXTRA_LISTS, LIMITS, SyncError, normalizeProduct, collectExtra, readExtraLists, violationReasonOf, violationKindOf, violationDeadlineOf, VIOLATION_DETAIL_SEP, locateRows, readShopInfo, readShopInfoSettled, collectLive, collectDrafts, withSyncRateLimitRetry, runSync, syncAndPush, keysOf,
      idList, draftId, apiPathOf, tagApiPath, describeErr, makePostJson, makeBridgePostJson, makeBridgePing, BRIDGE_TAG, BRIDGE_MISSING_MSG, RATE_LIMIT_MSG, FORBIDDEN_MSG, buildDeleteBatches, buildIdBatches, confirmMatches, deleteOutcome, prepareDeleteDrafts, deleteDrafts,
      makeStopControl, createDeleteSession, publishableFlag,
      DRAFT_UI, PUBLISH_UI, PUBLISH_RUN_KEY, DRAFT_LIST_URL, isDraftListUrl, newPublishRun, parsePublishRun, makeDraftListUi, readPublishQuota, publishQuotaText, pickModalButton, publishUiStep, runPublishUi, buildPublishUiSummary,
      DELETE_RUN_KEY, newDeleteRun, parseDeleteRun, pickDeleteModalButton, deleteUiStep, runDeleteUi, buildDeleteUiSummary,
      parseDeletePending, parseConfirmedCount, oneClickCheck, DELETE_MODES, checkDeleteLiveRequest, prepareDeleteLive, buildFinalizeEmptyReport, deleteLive, deleteLiveOutcome, buildDeleteLiveReport, buildLockNote, parseLockRefusal, lockReason, SHOPEE_LOCK_CODE, assertDeleteLiveBody, createDeleteLiveSession,
      shouldReloadAfter, packReloadNote, unpackReloadNote, removeReloadNotes, RELOAD_NOTE_MAX_ITEMS, RELOAD_NOTE_KEY, RELOAD_NOTE_MAX_AGE_MS, RELOAD_DELAY_MS,
      judgeDeleteCurrent, parseDeleteUnconfirmed, checkUnconfirmedRequest, reconfirmDeleteLive,
      VIDEO_DUP_SKU_REASON, VIDEO_UNVERIFIED_REASON, verifyAfterSave, VIDEO, VIDEO_UI, VIDEO_SAVE_LABEL, VIDEO_LIST_URL, VIDEO_WATCH_PREFIX, VIDEO_WATCH_SKIP, VIDEO_LIVE_SAVE_SUFFIX, isSaveEventFor, videoSkuKey, normText, videoEditPath, videoEditUrl, videoUrlMatches, isVideoListUrl, isVideoJob, planVideoCandidates, matchVideoPlan,
      readProductInfo, collectNeedOptimized, needOptimizedVideoHint, isForbiddenRead, readLiveForVideo, makeVideoKnown, prepareAttachVideo, summarizeVideoPlan, videoSkipLines, videoLabel, waitUntil, isOkSaveEvent, verifyVideoSaved, attachVideoStep, makeVideoUi, parseBridgeEvent, makeBridgeEventLog,
      bytesToBase64, base64ToBytes, chunkCount, assembleChunks, downloadVideoBytes, buildVideoReport,
    }),
  });
})();
