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
    // API GHI của extension: xoá bản nháp theo lô (GĐ14) và hiển thị (đăng) bản nháp theo lô. Chỉ hai đường dẫn này được POST, mỗi đường
    // một hàm riêng (makePostJson / makePublishPostJson) — hàm của đường này chặn đường kia.
    deleteDraft: "/api/tool/mass_product/delete_product/",
    publishDraft: "/api/tool/mass_product/publish_product/",
    // GĐ15 đợt 2: xoá SP ĐANG BÁN theo yêu cầu của app — chỉ đi qua cầu nối main world (makeBridgePostJson với path này), id chỉ từ yêu cầu của Hub.
    deleteLive: "/api/v3/product/delete_product/",
    // GĐ11b: ĐỌC thông tin một SP (parent_sku + video_list) — để biết SP đã có video chưa và SKU trên trang đúng kế hoạch.
    getProductInfo: "/api/v3/product/get_product_info",
  });
  /** Query phụ của API xoá SP đang bán (đứng trước SPC_CDS như request thật của Seller Centre). */
  const DELETE_LIVE_QUERY = "version=3.1.0";
  const STATUS = Object.freeze({ live: "live", draft: "draft" });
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
    delayMinMs: 300,
    delayMaxMs: 800,
    maxText: 500,             // khớp SellerShopLimits.MaxTextLength của Hub
    maxSku: 200,              // khớp SellerShopLimits.MaxSkuLength
    maxVariationsJson: 64 * 1024,
    maxBadRatio: 0.05,        // quá max(5 SP, 5%) thiếu KHOÁ SKU / không đọc được id → không chốt (có thể Shopee đổi tên trường)
    maxBadMin: 5,
    deleteBatch: 20,          // GĐ14: số id bản nháp mỗi lô xoá (cũng là cỡ lô khi hiển thị bản nháp)
    deleteDelayMinMs: 1000,   // nghỉ ngẫu nhiên giữa các lô xoá (cũng áp cho hiển thị)
    deleteDelayMaxMs: 2000,
    earlyStopBatches: 2,      // hiển thị: chừng này lô LIÊN TIẾP không SP nào lên và cùng code ngoài khác 0 thì dừng sớm
    maxLiveDelete: 1000,      // GĐ15 đợt 2: trần số SP một yêu cầu xoá SP đang bán (khớp SellerShopLimits.MaxDeleteItems của Hub) — Hub trả nhiều hơn thì từ chối
    settleTries: 2,           // xoá SP đang bán: đọc lại xác nhận mà còn id đã gửi vẫn hiện → chờ rồi đọc lại tối đa chừng này lần (Shopee cập nhật danh sách chậm)
    settleMs: 3000,
    previewNames: 5,          // số tên bản nháp hiện cho user trước khi xoá / số SKU bị bỏ qua hiện khi hiển thị
  });

  class SyncError extends Error {}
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

  const pause = async (sleep, random) =>
    sleep(LIMITS.delayMinMs + Math.floor(random() * (LIMITS.delayMaxMs - LIMITS.delayMinMs + 1)));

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

  /** Tab "Đang hoạt động" (live_all), phân trang theo data.page_info.cursor (rỗng = hết). Trả { products, total }. Trang rỗng mà total > 0
   * hoặc còn cursor → lỗi (không coi là hết). */
  const collectLive = async ({ fetchJson, cds, sleep, random = Math.random, log, maxPages = LIMITS.maxPages }) => {
    const base = (size) => `${ORIGIN}${API.live}?${cdsQuery(cds)}&page_size=${size}&list_type=live_all&request_attribute=` +
      "&operation_sort_by=recommend_v2&need_ads=true";
    const first = await firstPage(fetchJson, base, LIMITS.pageSizes, "live_all trang 1", log);
    log?.(`live_all trang 1 page_info: ${pageInfoText(first.data)}`);   // giữ log này: biết dạng thật Shopee trả
    const all = [...productsOf(first.data, "live_all trang 1")];
    const total = totalOf(first.data);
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
      const data = checkOk(await fetchJson(`${base(first.size)}&cursor=${encodeURIComponent(cursor)}`), what);
      const products = productsOf(data, what);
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
    const total = totalOf(first.data);
    if (all.length === 0 && (total ?? 0) > 0) throw new SyncError(`bản nháp trang 1: không có SP nào dù total=${total} — dừng, không gửi`);
    // Shopee có thể tự giảm page_size (xin 48, trả 20/trang): trang đầu ngắn mà total còn nhiều → cỡ trang thật = số SP của trang đầu.
    let pageSize = first.size;
    if (all.length > 0 && all.length < first.size && (total === null || total > all.length)) pageSize = all.length;
    let page = 1;
    let last = all.length;
    while (last > 0 && last >= pageSize) {
      if (++page > maxPages) throw new SyncError(`bản nháp: quá ${maxPages} trang — dừng, không gửi`);
      await pause(sleep, random);
      const what = `bản nháp trang ${page}`;
      const products = productsOf(checkOk(await fetchJson(url(first.size, page)), what), what);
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

  /** Một lần đọc đủ cả lượt (xem runSync). Ném SyncError / ShortReadError / lỗi mạng. */
  const attempt = async (deps) => {
    const { cds, log } = deps;
    const shop = await readShopInfo(deps.fetchJson, cds);
    log?.(`shop_info: shop_id ${shop.shopId}, tên ${shop.name ?? "(không có)"}`);
    const live = await collectLive(deps);
    log?.(`live_all: ${live.products.length} dòng, total ${live.total ?? "?"}; khoá: ${keysOf(live.products).join(", ") || "(không có SP)"}`);
    const drafts = await collectDrafts(deps);
    log?.(`bản nháp: ${drafts.products.length} dòng, total ${drafts.total ?? "?"}; khoá: ${keysOf(drafts.products).join(", ") || "(không có SP)"}`);
    checkReadableIds([...live.products, ...drafts.products]);
    checkComplete("live_all", live);
    checkComplete("bản nháp", drafts);

    const items = [];
    const ids = new Set();
    const stats = { live: 0, draft: 0, unreadable: 0, noSku: 0, noSkuKey: 0, duplicate: 0 };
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
        stats[status]++;
        items.push(r.item);
      }
    }
    // Chỉ SP KHÔNG có khoá SKU nào mới tính vào ngưỡng (SKU rỗng = SP thật không có SKU: vẫn gửi, đếm riêng vào noSku).
    if (items.length > 0 && stats.noSkuKey > badLimit(items.length)) {
      throw new SyncError(`${stats.noSkuKey}/${items.length} SP không có khoá SKU (parent_sku / sku) — có thể Shopee đã đổi tên trường SKU; ` +
        "không chốt lượt (khoá SP: " + keysOf([...live.products, ...drafts.products]).join(", ") + ")");
    }
    // Đổi shop giữa chừng (đăng nhập shop khác ở tab khác): ảnh chụp lẫn hai shop → huỷ.
    const end = await readShopInfo(deps.fetchJson, cds);
    if (end.shopId !== shop.shopId) {
      throw new SyncError(`shop đã đổi giữa lượt (đầu ${shop.shopId}, cuối ${end.shopId}) — huỷ, không chốt`);
    }
    return { shop, items, stats };
  };

  /**
   * Một lượt đồng bộ (CHỈ ĐỌC Shopee): shop_info → live_all → bản nháp → kiểm đủ (số itemId khác nhau ≥ total) → chuẩn hoá → kiểm tỷ lệ SP
   * không SKU → shop_info lần nữa (shop không đổi). Đọc thiếu do trang xáo thì thử lại cả lượt MỘT lần. Trả { ok:true, snapshot } hoặc
   * { ok:false, error } — lỗi ở bất kỳ bước nào thì KHÔNG có snapshot.
   * deps: fetchJson(url) → JSON (ném khi lỗi mạng / HTTP), cds (cookie SPC_CDS), shopUserId (SPC_U, có thể null), sleep(ms), random(),
   * log(line), now().
   */
  const runSync = async (deps) => {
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
          completeStatuses: [STATUS.live, STATUS.draft], items: r.items, stats: r.stats, startedAt: started, finishedAt: now(),
        },
      };
    } catch (e) {
      const error = e instanceof SyncError ? e.message : `lỗi gọi Shopee: ${e?.message || e}`;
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
  /** Hai API được phép đi qua cầu nối (page-bridge.js có danh sách y hệt): hiển thị bản nháp (mặc định) và xoá SP đang bán (phải nói rõ path). */
  const BRIDGE_PATHS = Object.freeze({ [API.publishDraft]: "hiển thị bản nháp", [API.deleteLive]: "xoá SP đang bán" });
  /**
   * POST tới API HIỂN THỊ bản nháp qua CẦU NỐI sang main world của trang. Vì sao không POST thẳng từ content script như xoá: Shopee đòi header chống bot
   * `Af-Ac-Enc-Sz-Token` do SDK trong trang tự gắn vào window.fetch của TRANG (isolated world không có) — thiếu thì HTTP 403.
   * Cách làm: kiểm URL (đúng origin + đường dẫn publish_product — page-bridge.js kiểm lại lần nữa), gửi window.postMessage { tag, kind:"req", id, url, body }
   * cho page-bridge.js; chỉ nhận trả lời { tag, kind:"res", id } khớp ĐÚNG id, đến từ chính cửa sổ này (event.source === win, cùng origin); hết hạn thì ném.
   * Trả { status, json } như makePostTo (json = null nếu body không phải JSON). Ném lỗi mạng / hết hạn.
   * deps: win (cửa sổ: addEventListener / removeEventListener / postMessage / location.origin), setTimer / clearTimer, timeoutMs,
   * path (mặc định API hiển thị; API.deleteLive cho xoá SP đang bán — mỗi hàm tạo ra chỉ gửi được ĐÚNG MỘT path, path khác bị chặn trước khi gửi tin),
   * extraHeaders() (header phụ trang đang gửi: sc-fe-session / sc-fe-ver; CHỈ dùng cho path xoá SP đang bán — tin gửi kèm `headers` = caller-source: local_pc, locale: vi + hai header này nếu có).
   */
  const makeBridgePostJson = ({ win, setTimer, clearTimer, timeoutMs = BRIDGE_TIMEOUT_MS, path = API.publishDraft, extraHeaders = () => ({}) }) => async (url, body) => {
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

  /** draftsAttempt + thử lại cả lượt MỘT lần khi đọc thiếu (trang xáo) — cùng cơ chế với đồng bộ. */
  const readDrafts = async (deps, withLive = false) => {
    try {
      return await draftsAttempt(deps, withLive);
    } catch (e) {
      if (!(e instanceof ShortReadError)) throw e;
      deps.log?.(`${e.message} — thử lại cả lượt một lần`);
      return draftsAttempt(deps, withLive);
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
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi gọi Shopee: ${e?.message || e}` };
    }
  };

  /**
   * Bộ máy CHUNG của mọi thao tác GHI theo lô lên bản nháp (xoá — GĐ14; hiển thị). `spec` mô tả phần riêng của từng việc:
   *   doneKey (tên khoá kết quả "đã làm được": deleted / published), api (đường dẫn), verb ("xoá" / "hiển thị") + did ("đã mất" / "đã hiển thị") cho câu báo,
   *   logLabel (tên log response lô đầu), prepare(plan, typed, deps) (đồng bộ, ném khi kế hoạch / số gõ sai — chạy TRƯỚC mọi lần đọc), body(ids),
   *   outcome(status, json, ids) → { ok, reason, failedIds }, collect?(outcome) (gom kết quả từng lô thành công), earlyStop?(outcome) → chuỗi lý do
   *   hoặc null (gọi sau mỗi lô gửi được, còn lô sau: trả lý do thì dừng sớm), preflight?(deps) → chuỗi lỗi hoặc null (chạy trước mọi lần đọc / POST),
   *   fresh(deps, plan) (đọc LẠI ngay trước lô đầu → { toSend, shrunk, total }; shop đổi thì ném),
   *   query? (query phụ đứng trước SPC_CDS), noun? (tên đối tượng trong câu báo, mặc định "bản nháp"),
   *   reread?(deps) → { shop, items:[{id}] } (đọc lại để xác nhận; mặc định đọc lại bản nháp — xoá SP đang bán đọc lại danh sách live).
   *   beforeBatch?(deps, plan, i) → chuỗi lý do dừng (như bấm Dừng; chưa gửi lô nào thì huỷ gọn) hoặc null — gọi trước MỖI lô; ném cũng là dừng,
   *   settleTries? / settleMs? (đọc lại xác nhận mà còn id đã gửi → chờ settleMs rồi đọc lại, tối đa settleTries lần — Shopee cập nhật danh sách chậm).
   *   Kết quả luôn có attemptedIds (mọi id đã gửi POST) và, nếu bị beforeBatch dừng, stopReason.
   *   Kết quả đọc lại thành công có thêm goneIds (id đã gửi mà không còn) — dùng để báo Hub; đọc lại lỗi / thiếu thì KHÔNG có goneIds.
   * Thứ tự: prepare → đọc lại (fresh) → chia lô → gửi lần lượt (trước mỗi lô gọi shop_info: shop đổi → dừng; nghỉ 1–2 giây giữa các lô; dừng ở lô lỗi)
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
    const explicitFailed = new Set();   // id của lô Shopee TỪ CHỐI RÕ RÀNG (outcome.definite: HTTP 200 + code / error là số khác 0, hoặc 429 / 403): chắc chắn chưa xoá. 5xx, body không phải JSON, 200 thiếu code, lỗi mạng / hết hạn cầu nối, lô báo thành công: KHÔNG nằm ở đây (có thể đã xoá).
    let batches = [];
    let stopped = false;
    let shrunk = null;
    let planned = new Set();
    const delay = () => LIMITS.deleteDelayMinMs + Math.floor(random() * (LIMITS.deleteDelayMaxMs - LIMITS.deleteDelayMinMs + 1));
    const noun = spec.noun ?? "bản nháp";

    // Đọc lại để xác nhận (cũng hết các trang) — LUÔN làm khi đã gửi POST nào hoặc bị dừng. Không ném.
    const finalize = async (failure) => {
      const failText = failure ? (failure.early ? failure.reason : `Dừng do lỗi lô ${failure.i + 1}/${batches.length} (${failure.reason})`) : null;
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
        for (let k = 0; k < (spec.settleTries ?? 0) && remainingIds.length > 0 && after.shop.shopId === plan.shopId; k++) {
          progress({ done: base.sentBatches, total: batches.length, stopping: stopped, text: `Còn ${remainingIds.length} ${noun} đã gửi ${spec.verb} vẫn hiện — chờ Shopee cập nhật rồi đọc lại (${k + 1}/${spec.settleTries})… Đừng đóng hay F5 tab này.` });
          await sleep(spec.settleMs ?? 3000);
          after = await (spec.reread ?? readDrafts)(deps);
          remainingIds = remainingOf(after);
        }
      } catch (e) {
        return { ...base, sentAny, postsIssued, stopped, shrunk, failedBatch, error: `${failText ?? "Đã gửi"} — đã gửi ${postsIssued} POST nhưng KHÔNG đọc lại được danh sách để xác nhận: ${e instanceof SyncError ? e.message : e?.message || e}` };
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
      if (failure) {
        result.error = `${failText}: thực tế ${spec.did} ${gone}, còn ${after.items.length} ${noun}` +
          (remainingIds.length > 0 ? `; id đã gửi ${spec.verb} mà còn: ${idList(remainingIds)}` : "") + "; không gửi các lô sau";
        return result;
      }
      if (remainingIds.length > 0) {
        result.error = `đã gửi ${spec.verb} ${attempted.size} ${noun} nhưng đọc lại còn ${remainingIds.length} id: ${idList(remainingIds)}`;
        return result;
      }
      return { ...result, ok: true };
    };

    try {
      spec.prepare(plan, typed, deps);                          // kế hoạch / số gõ sai → ném; kế hoạch bị tráo id → ném, không gửi gì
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
      batches = buildIdBatches(fresh.toSend, LIMITS.deleteBatch, spec.verb);
      planned = new Set(fresh.toSend);
      base.totalBatches = batches.length;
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
        let r;
        try {
          r = await postJson(url, spec.body(batches[i]));
        } catch (e) {
          if (e instanceof GuardBlockedError) {   // bị chặn TRƯỚC khi gửi: không tính là đã gửi POST, id lô này không vào danh sách "đã gửi"
            postsIssued--;
            for (const id of batches[i]) attempted.delete(id);
            failure = { i, reason: e.message };
            break;
          }
          failure = { i, reason: `lỗi mạng: ${e?.message || e} — chưa rõ lô này đã ${spec.verb} chưa` };
          break;
        }
        if (i === 0) log?.(`${spec.logLabel} lô 1 response (HTTP ${r.status}): ${trunc(r.json)}`);
        const o = spec.outcome(r.status, r.json, batches[i]);
        if (!o.ok) { if (o.definite === true) for (const id of batches[i]) explicitFailed.add(id); failure = { i, reason: o.reason }; base.failedIds.push(...o.failedIds); break; }   // NỐI thêm: không làm mất id lỗi của các lô trước
        spec.collect?.(o);
        base.sentBatches++;
        base.sentIds += batches[i].length;
        if (o.failedIds.length > 0) base.failedIds.push(...o.failedIds);
        const early = i + 1 < batches.length ? spec.earlyStop?.(o) : null;     // dừng sớm khi các lô liền nhau đều thất bại y hệt
        if (early) { failure = { i, reason: early, early: true }; break; }
      }
      // Chưa gửi POST nào và không bị dừng: không có gì để xác nhận.
      if (postsIssued === 0 && !stopped) return { ...base, shrunk, error: failure ? `Dừng do lỗi lô ${failure.i + 1}/${batches.length} (${failure.reason}) — chưa gửi POST nào` : "không gửi lô nào" };
      return await finalize(failure);
    } catch (e) {
      const typedMismatch = e instanceof ConfirmMismatchError;
      const raw = e?.message || String(e);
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

  // ══ Hiển thị (đăng) tất cả bản nháp ═══════════════════════════════════════════════════════════════════════════════════════════════════
  // Cùng khuôn với xoá (đọc hết → kế hoạch có planId → user bấm Xác nhận → đọc lại trước lô đầu → lô 20 → đọc lại xác nhận), khác: không mất dữ liệu nên
  // không bắt gõ số; chỉ đăng bản nháp có validation_flag bit 16 (link "Hiển thị" của Seller Centre không mờ — đã kiểm trên SP thật: bit tắt ↔ Shopee từ chối);
  // lỗi theo TỪNG SP (data.result[].code) không dừng lượt, chỉ lỗi cả lô (HTTP / response sai dạng / lỗi mạng) mới dừng.

  const PUBLISH_FLAG_BIT = 16;
  /** validation_flag có bit 16 bật. Thiếu / không phải số → không đăng được (bỏ qua, không đoán). */
  const publishableFlag = (flag) => typeof flag === "number" && Number.isFinite(flag) && flag >= 0 && Math.floor(flag / PUBLISH_FLAG_BIT) % 2 === 1;

  /** Gộp lỗi theo thông báo: [{ message, count }] nhiều nhất trước. */
  const groupErrors = (failed) => {
    const m = new Map();
    for (const f of failed) m.set(f.message, (m.get(f.message) ?? 0) + 1);
    return [...m].map(([message, count]) => ({ message, count })).sort((a, b) => b.count - a.count);
  };

  /**
   * Phản hồi API hiển thị. Cả lô lỗi (ok:false → dừng): HTTP 429 (Shopee giới hạn tần suất) / 403 (Shopee chặn lệnh) / khác 200, không phải JSON object,
   * KHÔNG có kết quả theo SP dùng được: `data.result` không phải mảng, hoặc mảng RỖNG mà `code` / `error` cấp ngoài khác 0 (như deleteOutcome) — câu báo
   * nêu code / error ngoài; không có `code` / `error` ngoài lỗi thì là "response sai dạng".
   * Có `data.result` (mảng không rỗng) thì dùng kết quả TỪNG id dù `code` ngoài khác 0 (vd 1000100006 "all failed" hay thất bại một phần là lỗi theo SP, không
   * phải lỗi lô): ok:true; data.result[].code === 0 → thành công; khác → lỗi, message = user_message || message. Id có trong lô mà response không nhắc tới → lỗi
   * "response không có kết quả cho SP này" (kèm câu code / error ngoài nếu có; không tính là đã đăng). Entry của id ngoài lô bị bỏ qua; code / error ngoài khác 0
   * mà không entry nào khớp id của lô → lỗi lô. Trả thêm outer (câu mô tả code / error ngoài hoặc null) và outerKey (để phát hiện các lô liền nhau lỗi y hệt).
   */
  const MISSING_RESULT = "response không có kết quả cho SP này";
  const publishOutcome = (status, json, ids) => {
    const bad = (reason) => ({ ok: false, reason, okIds: [], failed: [], failedIds: [] });
    if (status === 429) return bad(RATE_LIMIT_MSG);
    if (status === 403) return bad(FORBIDDEN_MSG);
    if (status !== 200) return bad(`HTTP ${status}`);
    if (!isObj(json)) return bad("response không phải JSON object");
    const has = (v) => v !== undefined && v !== null && v !== "";
    const msgOf = has(json.message) ? ` (${trunc(json.message, 120)})` : "";
    const outer = has(json.code) && json.code !== 0 ? `code=${trunc(json.code, 40)}${msgOf}`
      : has(json.error) && json.error !== 0 ? `error=${trunc(json.error, 40)}${msgOf}` : null;
    const outerKey = outer === null ? null : has(json.code) && json.code !== 0 ? `code:${json.code}` : `error:${json.error}`;
    const result = isObj(json.data) ? json.data.result : undefined;
    if (!Array.isArray(result)) return bad(outer ?? `response sai dạng: thiếu data.result (${trunc(json, 120)})`);
    const inBatch = new Set(ids);
    const byId = new Map();
    for (const e of result) {
      const id = isObj(e) ? toId(e.unpublished_id) : null;
      if (id !== null && inBatch.has(id) && !byId.has(id)) byId.set(id, e);
    }
    // code / error ngoài khác 0 mà result không có kết quả cho BẤT KỲ id nào của lô (rỗng, thiếu unpublished_id, id ngoài lô) → lỗi lô, giữ nguyên câu của Shopee.
    if (outer !== null && byId.size === 0) return bad(outer);
    const okIds = [];
    const failed = [];
    for (const id of ids) {
      const e = byId.get(id);
      if (e === undefined) { failed.push({ id, code: null, missing: true, message: outer === null ? MISSING_RESULT : `${MISSING_RESULT} — ${outer}` }); continue; }
      if (e.code === 0) { okIds.push(id); continue; }
      const msg = [e.user_message, e.message].find((m) => typeof m === "string" && m.trim());
      failed.push({ id, code: has(e.code) ? e.code : null, message: msg ? trunc(msg.trim(), 120) : `code=${trunc(e.code, 40)}` });
    }
    return { ok: true, reason: null, okIds, failed, failedIds: failed.map((f) => f.id), outer, outerKey };
  };

  /** Nhãn cho user: SKU, không có thì tên, không có nữa thì id. */
  const draftLabel = (i) => i.sku || i.name || `(id ${i.id})`;

  /** Bước 1 của hiển thị: shop_info + đọc HẾT các trang bản nháp VÀ hết danh sách live (cùng chốt "đọc đủ" như xoá; live chỉ để loại id trùng) rồi chia theo bit 16.
   * Trả { ok, empty (không có SP nào đăng được), plan: { planId, shopId, shopName, items (đăng được), skipped (chưa đủ điều kiện), skippedLabels,
   * noFlag (dòng không có validation_flag), excludedLive (id bản nháp trùng SP đang hoạt động — loại như luồng xoá), unreadable } }. Chưa đăng gì. Đọc thiếu / lỗi → { ok:false, error }. */
  const preparePublishDrafts = async (deps) => {
    try {
      if (typeof deps.cds !== "string" || !deps.cds) throw new SyncError("không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại");
      const r = await readDrafts(deps, true);                  // đọc cả danh sách đang hoạt động: bản nháp trùng id SP đang bán bị LOẠI, như luồng xoá (GĐ14)
      const excludedLive = r.items.filter((i) => r.liveIds.has(i.id)).map((i) => i.id);
      const cand = r.items.filter((i) => !r.liveIds.has(i.id));
      const items = cand.filter((i) => publishableFlag(i.flag)).map(({ id, name, sku }) => ({ id, name, sku }));
      const skipped = cand.filter((i) => !publishableFlag(i.flag)).map(({ id, name, sku, flag }) => ({ id, name, sku, flag, label: draftLabel({ id, name, sku }) }));
      const noFlag = cand.filter((i) => i.flag === null).length;
      deps.log?.(`hiển thị bản nháp: đọc ${r.rows} dòng, ${r.items.length} bản nháp, ${r.liveIds.size} SP live; loại ${excludedLive.length} id trùng live; đăng được (bit ${PUBLISH_FLAG_BIT}) ${items.length}, bỏ qua ${skipped.length}` +
        `${noFlag ? ` (trong đó ${noFlag} dòng không có validation_flag)` : ""} (shop_id ${r.shop.shopId})`);
      if (excludedLive.length > 0) deps.log?.(`hiển thị bản nháp: id bản nháp trùng SP đang hoạt động (loại khỏi kế hoạch): ${idList(excludedLive)}`);
      if (skipped.length > 0) deps.log?.(`hiển thị bản nháp: chưa đủ điều kiện (đủ danh sách): ${skipped.map((s) => s.label).join(", ")}`);
      return {
        ok: true,
        empty: items.length === 0,
        plan: {
          planId: newPlanId(), shopId: r.shop.shopId, shopName: r.shop.name, items, skipped, skippedLabels: skipped.map((s) => s.label), noFlag, excludedLive, unreadable: r.unreadable,
        },
      };
    } catch (e) {
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi gọi Shopee: ${e?.message || e}` };
    }
  };

  /**
   * Bước 2 của hiển thị: `plan` = kết quả preparePublishDrafts (planId do người gọi kiểm). Đọc LẠI hết bản nháp + live trước lô đầu (shop đổi → huỷ), chỉ gửi id có trong
   * kế hoạch VÀ vẫn là bản nháp VÀ không trùng id SP đang bán VÀ vẫn có bit 16 → runWriteBatches. Kết quả có thêm: published (số id đã gửi mà đọc lại không còn trong bản nháp),
   * okCount (số SP response báo code 0), failedItems [{ id, code, message }] (lỗi theo từng SP), errorGroups [{ message, count }].
   */
  const publishDrafts = async (deps, plan) => {
    const okIds = [];
    const failedItems = [];
    let streak = { key: null, n: 0 };         // các lô liên tiếp không SP nào lên và cùng code ngoài khác 0
    const spec = {
      doneKey: "published", api: API.publishDraft, verb: "hiển thị", did: "đã hiển thị", logLabel: "publish_product",
      prepare: (p, _typed, d) => {
        if (!p || !Array.isArray(p.items) || !Number.isSafeInteger(p.shopId)) throw new SyncError("chưa có kế hoạch hiển thị — đọc danh sách bản nháp lại");
        if (p.items.length === 0) throw new SyncError("không có bản nháp nào đủ điều kiện để hiển thị");
        if (typeof d.cds !== "string" || !d.cds) throw new SyncError("không đọc được cookie SPC_CDS — không hiển thị");
        buildIdBatches(p.items.map((i) => i.id), LIMITS.deleteBatch, "hiển thị");
      },
      body: (ids) => ({ unpublished_ids: ids, unlisted: false }),
      outcome: publishOutcome,
      collect: (o) => { okIds.push(...o.okIds); failedItems.push(...o.failed); },
      preflight: async (d) => (d.bridgePing && !(await d.bridgePing()) ? BRIDGE_MISSING_MSG : null),
      earlyStop: (o) => {
        streak = o.okIds.length === 0 && o.outerKey !== null ? { key: o.outerKey, n: o.outerKey === streak.key ? streak.n + 1 : 1 } : { key: null, n: 0 };
        return streak.n >= LIMITS.earlyStopBatches ? `Dừng sớm: ${streak.n} lô liền đều lỗi (${o.outer}) — kiểm lại các SP rồi chạy lại` : null;
      },
      fresh: async (d, p) => {
        const fresh = await readDrafts(d, true);
        if (fresh.shop.shopId !== p.shopId) {
          throw new SyncError(`shop đã đổi (lúc đọc ${p.shopId}, bây giờ ${fresh.shop.shopId}) — huỷ, không hiển thị gì`);
        }
        const byId = new Map(fresh.items.map((i) => [i.id, i]));
        const planIds = p.items.map((i) => i.id);
        const toSend = planIds.filter((id) => byId.has(id) && !fresh.liveIds.has(id) && publishableFlag(byId.get(id).flag));
        let shrunk = null;
        if (toSend.length < planIds.length) {
          shrunk = {
            planned: planIds.length, toSend: toSend.length, notInDrafts: planIds.filter((id) => !byId.has(id)).length,
            nowLive: planIds.filter((id) => byId.has(id) && fresh.liveIds.has(id)).length,
            notEligible: planIds.filter((id) => byId.has(id) && !fresh.liveIds.has(id) && !publishableFlag(byId.get(id).flag)).length,
          };
          d.log?.(`hiển thị bản nháp: kế hoạch ${shrunk.planned} → chỉ gửi ${shrunk.toSend} (không còn trong bản nháp: ${shrunk.notInDrafts}, trùng SP đang bán: ${shrunk.nowLive}, không còn đủ điều kiện: ${shrunk.notEligible})`);
        }
        return { toSend, shrunk, total: fresh.items.length };
      },
    };
    const r = await runWriteBatches(deps, plan, spec);
    // "Thiếu kết quả" chỉ là nghi ngờ của response: đọc lại thấy id đã rời bản nháp thì SP đã lên → không báo lỗi (tránh "✓ 3/3 (1 lỗi …)"). Lỗi có code != 0 từ Shopee
    // thì GIỮ NGUYÊN dù SP vẫn rời bản nháp. Chưa đọc lại được (remainingTotal null) thì giữ hết.
    const stillDraft = new Set(r.remainingIds);
    const failed = r.remainingTotal === null ? failedItems : failedItems.filter((f) => !f.missing || stillDraft.has(f.id));
    const failedSet = new Set(failed.map((f) => f.id));
    return { ...r, failedIds: r.failedIds.filter((id) => failedSet.has(id)), okCount: okIds.length, failedItems: failed, errorGroups: groupErrors(failed) };
  };

  /** Phiên ghi (xoá / hiển thị) giữ TRẠNG THÁI ở nơi gọi (content script — không nằm trong popup, đóng / mở popup không mất): đang chạy không, tiến độ gần
   * nhất, và stop() — chỉ có tác dụng khi đang có lượt chạy (không thì không làm gì, trả false). Một phiên chỉ chạy một lượt một lúc.
   * begin() tạo cờ dừng NGAY (đồng bộ, trước mọi await của người gọi) → bấm Huỷ / Dừng ngay sau Xác nhận vẫn dừng được; handle.run() chạy lượt,
   * handle.release() nhả phiên nếu không chạy. `flow(deps, ...args)` = deleteDrafts / publishDrafts; `labels` = câu báo riêng của từng việc. */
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
  const createPublishSession = () => createWriteSession(publishDrafts, { preparing: "Đang chuẩn bị hiển thị…", busy: "đang có lượt hiển thị chạy — chờ xong hoặc bấm Dừng hiển thị" });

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

  /**
   * Kiểm yêu cầu xoá Hub trả (GET delete-requests/pending, 200). Sai dạng → ném SyncError (không đoán). itemId PHẢI là số nguyên dương an toàn (kiểu number), không trùng.
   * Trả { requestId, shopId, createdAt, days, mode, items: [{ id, sku, name }], excluded: [{ id, reason }] }. `mode` lạ → ném.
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
    return { requestId, shopId, createdAt: typeof json.createdAt === "string" ? json.createdAt : null, days: toId(json.days), mode, items, excluded };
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
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi: ${e?.message || e}` };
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
   * plan = { planId, requestId, shopId, shopName, createdAt, days, items: [{ id, sku, name }] (SẼ xoá), requested (Items + bị Hub loại), notLive (Items không còn đang bán),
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
      deps.log?.(`xoá SP đang bán: yêu cầu #${hub.requestId} (shop_id ${shop.shopId}): ${hub.items.length} SP của Hub + ${hub.excluded.length} bị Hub loại; live ${live.liveIds.size}; ` +
        `sẽ xoá ${items.length}, không còn đang bán ${notLive}`);
      return {
        ok: true,
        empty: items.length === 0,
        plan: {
          planId: newPlanId(), requestId: hub.requestId, shopId: shop.shopId, shopName: shop.name, createdAt: hub.createdAt, days: hub.days, mode: hub.mode, items,
          requested: hub.items.length + hub.excluded.length, notLive, excludedCount: hub.excluded.length, excludedReasons: groupReasons(hub.excluded),
          preview: items.slice(0, LIMITS.previewNames).map((i) => i.sku || i.name || `(id ${i.id})`),
        },
      };
    } catch (e) {
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi gọi Shopee / Hub: ${e?.message || e}` };
    }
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
    const parts = [`đã xoá ${r.goneIds.length}/${r.requested}`, `còn ${r.remainingIds.length} chưa xoá`];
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
    return { requestId, shopId, status: json.status, mode: parseDeleteMode(json.mode) };   // mode lạ → ném → judgeDeleteCurrent dừng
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
        // GIỮ CHỖ yêu cầu trên Hub TRƯỚC khi gửi lô nào: bên khác (app check đơn tự xoá) đang giữ ⇒ KHÔNG xoá (không xoá song song). Không có deps.claim (test cũ) ⇒ bỏ qua bước này.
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
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi: ${e?.message || e}` };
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
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi gọi Shopee / Hub: ${e?.message || e}` };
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
   * Có nên tải lại trang sau thao tác `op` do user bấm không? op: "sync" | "publish" | "delete" | "deleteLive" | "reconfirm". r = dữ liệu kết quả (xem từng nhánh); ctx = { busy, sessionRunning,
   * otherPlan, auto } tại THỜI ĐIỂM QUYẾT ĐỊNH (sau khi đã nhả khoá / phiên): đang bận, có phiên ghi đang chạy, có kế hoạch khác đang chờ, hay việc tự chạy → KHÔNG. Chỉ true khi kết quả TRỌN VẸN:
   * không dừng giữa chừng, không lỗi, không verified:false, và đồng bộ lại sau đó (syncOk) cũng ok (riêng "sync" thì chính nó ok).
   *  - sync: { ok }
   *  - publish / delete: kết quả runWriteBatches + syncOk (publish: có SP lỗi riêng (failedItemIds) hoặc còn id nào ở bản nháp → KHÔNG tải lại, để user đọc danh sách lỗi)
   *  - deleteLive: kết quả deleteLive (report.verified true, không dừng, không id chưa xoá) + reportedOk (báo Hub ok) + syncOk
   *  - reconfirm: { ok, report (verified:true, không còn notDeleted), reportedOk, syncOk }
   */
  const shouldReloadAfter = (op, r, ctx = {}) => {
    if (!isObj(r) || !isObj(ctx)) return false;
    if (ctx.busy || ctx.sessionRunning || ctx.otherPlan || ctx.auto) return false;
    switch (op) {
      case "sync": return r.ok === true;
      case "publish": {
        if (!completedWrite(r) || r.syncOk !== true) return false;
        // Có SP bị Shopee từ chối riêng → KHÔNG tải lại (giữ danh sách lỗi trên console và trong ô kết quả cho user đọc); còn id ở bản nháp mà không rõ vì sao cũng vậy.
        if ((Array.isArray(r.failedItemIds) ? r.failedItemIds : []).length > 0) return false;
        return (Array.isArray(r.remainingIds) ? r.remainingIds : []).length === 0;
      }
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
    processWaitMs: 180_000,            // chờ Shopee xử lý video xong
    saveButtonWaitMs: 30_000,          // chờ nút Cập nhật / Hiển thị hiện + bật
    resultWaitMs: 60_000,              // chờ response lưu sau khi bấm
    pollMs: 500,
    problemGraceMs: 3000,              // thấy lỗi (response code ≠ 0 / thông báo đỏ) mà chưa có tin tốt thì chờ chừng này rồi mới kết luận lỗi
    stableChecks: 3,                   // trạng thái "xong xử lý" phải đúng liên tiếp chừng này lần kiểm …
    stableGapMs: 1000,                 // … cách nhau ít nhất chừng này (đo bằng deps.now), rồi mới bấm lưu
    verifyTries: 3,                    // đọc lại get_product_info sau khi lưu (Shopee có thể chậm)
    verifyGapMs: 3000,
    pauseMinMs: 3000,                  // background nghỉ giữa hai SP đã làm thật
    pauseMaxMs: 6000,
    maxConsecutiveFails: 3,            // chừng này SP lỗi liên tiếp thì tự dừng
    fetchTimeoutMs: 30_000,            // mỗi lần đọc API Seller Centre trong bước gắn video (shop_info / get_product_info / kiểm lại) — quá hạn là lỗi có lý do, không treo mãi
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
   * Chia SP đọc được (r = kết quả readDrafts(deps, true) có liveItems) thành ứng viên hỏi app và nhóm bỏ qua.
   * Đang bán: không SKU → bỏ qua. Bản nháp: trùng id SP đang bán → bỏ qua; không có bit 16 (link "Hiển thị" mờ) → bỏ qua; không SKU → bỏ qua (cùng luật GĐ13).
   */
  const planVideoCandidates = (r) => {
    const candidates = [];
    const skipped = [];
    const skip = (kind, i, reason) => skipped.push({ productId: i.id, sku: i.sku ?? null, name: i.name ?? "", kind, reason });
    for (const i of r.liveItems ?? []) {
      if (!i.sku) skip("live", i, "không có SKU");
      else candidates.push({ id: i.id, sku: i.sku, name: i.name, kind: "live" });
    }
    for (const i of r.items) {
      if (r.liveIds.has(i.id)) skip("draft", i, "trùng id SP đang bán");
      else if (!publishableFlag(i.flag)) skip("draft", i, "chưa đủ điều kiện hiển thị");
      else if (!i.sku) skip("draft", i, "không có SKU");
      else candidates.push({ id: i.id, sku: i.sku, name: i.name, kind: "draft" });
    }
    // Nhiều SP của shop có CÙNG SKU: app ghép video theo SKU nên không biết video của SP nào → bỏ qua TẤT CẢ ứng viên mang SKU đó, không gắn cái nào. Đếm trên MỌI SP của shop — SP đang bán và MỌI bản nháp,
    // kể cả bản nháp đã bị loại ở trên (thiếu bit 16, trùng id SP đang bán): nó vẫn là SP có thật mang SKU đó. So SKU sau trim, không phân biệt hoa thường (app: VideoService.cs dùng ToUpperInvariant).
    const perSku = new Map();
    // Đếm theo số ID KHÁC NHAU, không theo số dòng: bản nháp trùng id với SP đang bán là CÙNG MỘT SP (không phải hai SP trùng SKU).
    for (const i of [...(r.liveItems ?? []), ...r.items]) {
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
   * Bước 1 của gắn video: shop_info + đọc HẾT SP đang bán và bản nháp (cùng hàm đọc / chốt "đọc đủ" như GĐ13) → chia ứng viên → hỏi app (deps.videoPlan(shopId, items) →
   * { ok:true, items } | { ok:false, reason }; theo cụm VIDEO.planBatch) → với dòng "ready" gọi get_product_info (nghỉ 0,3–0,8 giây giữa các lần): video_list không rỗng → bỏ qua "đã có video".
   * deps.progress({ text }), deps.cancelled() (bấm Huỷ trong lúc đọc → { ok:false, cancelled:true }). Chưa làm gì trên Shopee. App không trả lời → { ok:false, error }.
   * Trả { ok:true, empty, plan: { planId, shopId, shopName, items (sẽ gắn), skipped, liveCount, draftCount, skipReasons } } | { ok:false, error }.
   */
  const prepareAttachVideo = async (deps) => {
    const cancelled = () => Boolean(deps.cancelled?.());
    try {
      if (typeof deps.cds !== "string" || !deps.cds) throw new SyncError("không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại");
      if (typeof deps.videoPlan !== "function") throw new SyncError("thiếu đường gọi app Shopee Upload — không gắn video");
      deps.progress?.({ text: "Đang đọc toàn bộ SP đang bán và bản nháp (mọi trang)…" });
      const r = await readDrafts(deps, true);
      const { candidates, skipped } = planVideoCandidates(r);
      deps.log?.(`gắn video: đọc ${r.liveItems.length} SP đang bán, ${r.items.length} bản nháp; ứng viên ${candidates.length}, bỏ qua ${skipped.length} (shop_id ${r.shop.shopId})`);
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
      const items = [];
      for (let i = 0; i < ready.length; i++) {
        if (cancelled()) return { ok: false, cancelled: true, error: "đã huỷ trong lúc đọc" };
        if (i > 0) await pause(deps.sleep, deps.random ?? Math.random);
        deps.progress?.({ text: `Đang kiểm SP đã có video chưa: ${i + 1}/${ready.length}…` });
        const c = ready[i];
        let info;
        try {
          info = await readProductInfo(deps.fetchJson, deps.cds, c.productId, c.kind === "draft");
        } catch (e) {
          if (e?.message === RATE_LIMIT_MSG) throw new SyncError(`${RATE_LIMIT_MSG} — dừng, chưa kiểm xong`);
          skipped.push({ productId: c.productId, sku: c.sku, name: c.name, kind: c.kind, reason: `không đọc được thông tin SP (${trunc(e?.message || e, 120)})` });
          continue;
        }
        if (info.videoCount > 0) { skipped.push({ productId: c.productId, sku: c.sku, name: c.name, kind: c.kind, reason: "đã có video" }); continue; }
        items.push(c);
      }
      const end = await readShopInfo(deps.fetchJson, deps.cds);
      if (end.shopId !== r.shop.shopId) throw new SyncError(`shop đã đổi giữa lượt (đầu ${r.shop.shopId}, cuối ${end.shopId}) — huỷ`);
      deps.log?.(`gắn video: sẽ gắn ${items.length} SP (${items.filter((i) => i.kind === "live").length} đang bán, ${items.filter((i) => i.kind === "draft").length} bản nháp), bỏ qua ${skipped.length}`);
      return {
        ok: true,
        empty: items.length === 0,
        plan: {
          planId: newPlanId(), shopId: r.shop.shopId, shopName: r.shop.name, items, skipped,
          liveCount: items.filter((i) => i.kind === "live").length, draftCount: items.filter((i) => i.kind === "draft").length, skipReasons: groupReasons(skipped),
        },
      };
    } catch (e) {
      return { ok: false, error: e instanceof SyncError ? e.message : `lỗi gọi Shopee / app: ${e?.message || e}` };
    }
  };

  /** Tóm tắt kế hoạch gắn video cho user (popup và nút nổi dùng chung `text`). */
  const summarizeVideoPlan = (plan) => {
    const s = {
      planId: plan.planId, shopName: plan.shopName, shopId: plan.shopId, count: plan.items.length, liveCount: plan.liveCount, draftCount: plan.draftCount,
      skippedCount: plan.skipped.length, skipReasons: plan.skipReasons,
    };
    const lines = [
      s.count === 0
        ? `Không có SP nào đủ điều kiện để gắn video của ${s.shopName ?? ""} (shop_id ${s.shopId}); bỏ qua ${s.skippedCount}.`
        : `Sẽ gắn video cho ${s.count} SP (${s.liveCount} đang bán, ${s.draftCount} bản nháp${s.draftCount > 0 ? " — bản nháp sẽ được HIỂN THỊ (đăng)" : ""}) của ${s.shopName ?? ""} (shop_id ${s.shopId}); bỏ qua ${s.skippedCount}.`,
      ...(s.skipReasons.length > 0 ? [`Bỏ qua theo lý do: ${s.skipReasons.map((g) => `${g.reason} ×${g.count}`).join("; ")}`] : []),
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

    say("Đang chờ ô video…");
    const input = await waitUntil(() => ui.fileInput(), VIDEO.inputWaitMs, deps);
    { const g = gone(); if (g) return g; }
    if (!input) return failed(`không thấy ô video sau ${VIDEO.inputWaitMs / 1000} giây — nghi giao diện Shopee đổi`);
    if (deps.bridgePing && !(await deps.bridgePing())) return failed(BRIDGE_MISSING_MSG);   // cầu nối chưa nạp (tab chưa F5 sau khi cập nhật extension): không có tin response thì không xác nhận được lưu

    let shopId;
    try { shopId = await deps.readShop(); } catch (e) { return failed(`không kiểm được shop: ${trunc(e?.message || e, 120)}`); }
    if (shopId !== job.shopId) return failed(`shop đã đổi giữa lượt (kế hoạch ${job.shopId}, bây giờ ${shopId})`, { shopChanged: true });

    let info;
    try { info = await deps.getInfo(job.productId, job.kind === "draft"); } catch (e) { return failed(`không đọc được thông tin SP: ${trunc(e?.message || e, 120)}`); }
    if (info.sku !== job.sku) return skipped(`SKU trên Shopee (${info.sku || "trống"}) khác kế hoạch (${job.sku}) — bỏ SP này`);
    if (info.videoCount > 0) return skipped("đã có video");
    if (ui.hasVideo()) return skipped("đã có video");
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
    if (!ui.confirmModal(modal)) return failed(`không bấm được nút "${VIDEO_UI.confirmText}" trong hộp "${VIDEO_UI.modalTitle}"`);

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
    const button = await waitUntil(() => ui.findButton(label), VIDEO.saveButtonWaitMs, deps);
    { const g = gone(); if (g) return g; }
    if (!button) return failed(`không thấy nút "${label}" (hiện và bật) sau ${VIDEO.saveButtonWaitMs / 1000} giây`);
    { const g = wrongPage(); if (g) return g; }
    // Báo background TRƯỚC khi bấm (trang chuyển đi giữa chừng thì background biết đã bấm lưu). Không trả ok:true = lượt đã kết thúc / mất khoá / SP này đã bị ghi lỗi → TUYỆT ĐỐI không bấm lưu.
    let ph;
    try { ph = await deps.onPhase?.("saving"); } catch (e) { return failed(`không báo được background trước khi lưu (${trunc(e?.message || e, 100)}) — không bấm lưu`); }
    if (deps.onPhase && !(ph && ph.ok === true)) return failed("lượt đã kết thúc / mất khoá chung (background không nhận báo 'saving') — không bấm lưu");
    { const g = gone() ?? wrongPage(); if (g) return g; }                                   // lần cuối, ngay trước khi bấm
    const mark = events.mark();
    say(`Đang bấm "${label}"…`);
    ui.click(button);

    const logged = new Set();
    let problemAt = null;
    const outcome = await waitUntil(() => {
      const evs = events.since(mark);
      for (const e of evs) if (!logged.has(e.seq)) { logged.add(e.seq); deps.log?.(`gắn video lưu: POST ${e.path} HTTP ${e.status ?? "?"} code ${e.code ?? "?"} product_id ${e.productId ?? "?"}`); }
      const mine = evs.filter((e) => isSaveEventFor(job.kind, e));
      const good = mine.find(isOkSaveEvent);
      if (good) return { good };
      const bad = mine.find((e) => !isOkSaveEvent(e));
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
    const visible = (el) => (typeof el.getClientRects === "function" ? el.getClientRects().length > 0 : !el.hidden);
    const all = (sel, root = doc) => [...root.querySelectorAll(sel)];
    const block = () => doc.querySelector(VIDEO_UI.block);
    const firstError = () => {
      for (const sel of VIDEO_UI.errorSelectors) {
        for (const el of all(sel)) {
          const t = visible(el) ? normText(el.textContent) : "";
          if (t) return t.length > 200 ? t.slice(0, 200) : t;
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
      all(selector, root).filter((b) => normText(b.textContent) === label && visible(b) && !b.disabled && b.getAttribute?.("aria-disabled") !== "true");
    return {
      fileInput: () => doc.querySelector(VIDEO_UI.input),
      /** Khối video đã có video: có thời lượng / thẻ video, hoặc có ảnh mà khối không còn chữ "Thêm video". */
      hasVideo: () => {
        const b = block();
        if (!b) return false;
        if (b.querySelector(".video-duration") || b.querySelector("video")) return true;
        return Boolean(b.querySelector("img")) && !normText(b.textContent).includes(VIDEO_UI.emptyText);
      },
      editModal: () => all(VIDEO_UI.modal).find((m) => visible(m) && normText(m.textContent).includes(VIDEO_UI.modalTitle)) ?? null,
      /** Bấm "Xác nhận" (button.eds-button--primary) TRONG đúng hộp đó bằng button.click(). */
      confirmModal: (modal) => {
        const btn = buttonsByText(VIDEO_UI.confirmText, modal, VIDEO_UI.modalConfirm)[0];
        if (!btn) return false;
        btn.click();
        return true;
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
      /** Nút theo ĐÚNG chữ, đang hiện và không disabled (nhiều nút cùng chữ thì lấy nút đầu). */
      findButton: (label) => buttonsByText(label)[0] ?? null,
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
    const skippedList = [...(run.skippedPlan ?? []), ...skippedRun.map((r) => ({ productId: null, sku: r.sku, name: "", kind: r.kind, reason: r.reason }))];
    const notDone = Math.max(0, (run.jobs?.length ?? 0) - res.length);
    const reason = run.interrupted ?? run.stopReason ?? null;
    const head = `${reason || failedList.length > 0 ? "✗" : unverifiedList.length > 0 ? "⚠" : "✓"} Đã gắn ${attached}, lỗi ${failedList.length}, bỏ qua ${skippedList.length}${unverifiedList.length > 0 ? `, chưa xác minh ${unverifiedList.length}` : ""}`;
    const unverifiedLines = unverifiedList.map((r) => `${r.sku}	${r.reason}`);
    const shownUnv = unverifiedList.slice(0, 10).map((r) => `• ${r.sku}`);
    const errors = failedList.map((r) => ({ sku: r.sku, kind: r.kind, reason: r.reason }));
    const errorLines = errors.map((e) => `${e.sku}\t${e.reason}`);
    const shown = errors.slice(0, 10).map((e) => `• ${e.sku}: ${e.reason}`);
    const text = [
      head + (notDone > 0 ? `; chưa làm ${notDone} SP` : ""),
      ...(reason ? [`Dừng: ${reason}`] : []),
      ...shown, ...(errors.length > shown.length ? [`… và ${errors.length - shown.length} lỗi khác (bấm "Chép lỗi" để lấy đủ)`] : []),
      ...(unverifiedList.length > 0 ? [`Chưa xác minh ${unverifiedList.length} SP (đã bấm Hiển thị, chưa kiểm được video — kiểm lại trên Seller Centre; nút "Chép chưa xác minh" lấy đủ danh sách):`, ...shownUnv, ...(unverifiedList.length > shownUnv.length ? [`… và ${unverifiedList.length - shownUnv.length} SP khác`] : [])] : []),
      ...(run.syncText ? [run.syncText] : []),
    ].join("\n");
    return { at, attached, failed: failedList.length, unverified: unverifiedList.length, skipped: skippedList.length, notDone, text, errors, skippedList, errorLines, unverifiedLines, skippedLines: videoSkipLines(skippedList) };
  };

  Object.defineProperty(globalThis, "__shopeeSellerSyncCore", {
    value: Object.freeze({
      ORIGIN, API, STATUS, LIMITS, SyncError, normalizeProduct, readShopInfo, collectLive, collectDrafts, runSync, syncAndPush, keysOf,
      idList, draftId, makePostJson, makeBridgePostJson, makeBridgePing, BRIDGE_TAG, BRIDGE_MISSING_MSG, RATE_LIMIT_MSG, FORBIDDEN_MSG, buildDeleteBatches, buildIdBatches, confirmMatches, deleteOutcome, prepareDeleteDrafts, deleteDrafts,
      makeStopControl, createDeleteSession, publishableFlag, publishOutcome, groupErrors, preparePublishDrafts, publishDrafts, createPublishSession,
      parseDeletePending, DELETE_MODES, checkDeleteLiveRequest, prepareDeleteLive, deleteLive, deleteLiveOutcome, buildDeleteLiveReport, assertDeleteLiveBody, createDeleteLiveSession,
      shouldReloadAfter, packReloadNote, unpackReloadNote, removeReloadNotes, RELOAD_NOTE_MAX_ITEMS, RELOAD_NOTE_KEY, RELOAD_NOTE_MAX_AGE_MS, RELOAD_DELAY_MS,
      judgeDeleteCurrent, parseDeleteUnconfirmed, checkUnconfirmedRequest, reconfirmDeleteLive,
      VIDEO_DUP_SKU_REASON, VIDEO_UNVERIFIED_REASON, verifyAfterSave, VIDEO, VIDEO_UI, VIDEO_SAVE_LABEL, VIDEO_LIST_URL, VIDEO_WATCH_PREFIX, VIDEO_WATCH_SKIP, VIDEO_LIVE_SAVE_SUFFIX, isSaveEventFor, videoSkuKey, normText, videoEditPath, videoEditUrl, videoUrlMatches, isVideoListUrl, isVideoJob, planVideoCandidates, matchVideoPlan,
      readProductInfo, prepareAttachVideo, summarizeVideoPlan, videoSkipLines, videoLabel, waitUntil, isOkSaveEvent, verifyVideoSaved, attachVideoStep, makeVideoUi, parseBridgeEvent, makeBridgeEventLog,
      bytesToBase64, base64ToBytes, chunkCount, assembleChunks, downloadVideoBytes, buildVideoReport,
    }),
  });
})();
