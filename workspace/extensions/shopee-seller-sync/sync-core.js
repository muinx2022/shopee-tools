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
    // GĐ14: API GHI duy nhất của extension (xoá bản nháp theo lô). Chỉ đường dẫn này được POST (makePostJson).
    deleteDraft: "/api/tool/mass_product/delete_product/",
  });
  const STATUS = Object.freeze({ live: "live", draft: "draft" });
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
    deleteBatch: 20,          // GĐ14: số id bản nháp mỗi lô xoá
    deleteDelayMinMs: 1000,   // nghỉ ngẫu nhiên giữa các lô xoá
    deleteDelayMaxMs: 2000,
    previewNames: 5,          // số tên bản nháp hiện cho user trước khi xoá
  });

  class SyncError extends Error {}
  /** Đọc thiếu so với total (thường do thứ tự trang bị xáo khi SP mới chen lên đầu) — cả lượt được thử lại MỘT lần. */
  class ShortReadError extends SyncError {}
  /** Số user gõ không khớp số bản nháp — chưa xoá gì, kế hoạch còn nguyên để gõ lại. */
  class ConfirmMismatchError extends SyncError {}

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

  // ══ GĐ14: xoá TẤT CẢ bản nháp — thao tác GHI duy nhất của extension, KHÔNG hoàn tác được ═══════════════════════════════════════════════
  // Chốt an toàn (mỗi chốt có test): (1) đọc HẾT các trang bản nháp bằng đúng hàm đọc của GĐ10 (đủ chốt "đọc đủ" + thử lại) — đọc thiếu thì
  // KHÔNG xoá gì; (2) user phải gõ đúng số lượng N; (3) gọi lại shop_info ngay trước khi xoá, shop đổi thì huỷ; (4) chỉ gửi id lấy từ danh sách
  // bản nháp vừa đọc (buildDeleteBatches kiểm id), không bao giờ đọc / gửi id SP đang hoạt động; (5) lô lỗi thì dừng ngay; (6) xoá xong đọc lại
  // (cũng hết các trang) để xác nhận, id đã gửi mà còn thì liệt kê.

  /** Hàm GHI duy nhất: POST JSON tới ĐÚNG API xoá bản nháp của Seller Centre (cùng origin, cookie của trang tự đi kèm). Kiểm origin + đường dẫn
   * như fetchJson, chặn mọi URL khác. extraHeaders() = header phụ trang đang gửi (sc-fe-session / sc-fe-ver) nếu lấy được. Trả { status, json }
   * (json = null nếu body không phải JSON). Ném lỗi mạng. */
  const makePostJson = (fetchImpl, extraHeaders = () => ({})) => async (url, body) => {
    let u;
    try { u = new URL(url); } catch (_) { throw new Error("URL không hợp lệ"); }
    if (u.origin !== ORIGIN || u.pathname !== API.deleteDraft) throw new Error("URL ngoài API xoá bản nháp của Seller Centre");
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

  /** Chia id bản nháp thành các lô ≤ LIMITS.deleteBatch. Mỗi id PHẢI là số nguyên dương (kiểu number) — sai là ném, không lặng lẽ bỏ. Khử trùng,
   * giữ thứ tự. Chỉ nhận id bản nháp; không có đường nào nhận id từ danh sách live. */
  const buildDeleteBatches = (draftIds, size = LIMITS.deleteBatch) => {
    if (!Array.isArray(draftIds)) throw new SyncError("danh sách id xoá không phải mảng");
    const at = draftIds.findIndex((id) => !(typeof id === "number" && Number.isSafeInteger(id) && id > 0));
    if (at >= 0) throw new SyncError(`id xoá không hợp lệ (cần số nguyên dương): ${String(JSON.stringify(draftIds[at]))}`);
    const ids = [...new Set(draftIds)];
    const batches = [];
    for (let i = 0; i < ids.length; i += size) batches.push(ids.slice(i, i + size));
    return batches;
  };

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
    if (withLive) {
      const live = await collectLive(deps);
      checkReadableIds(live.products);                       // id live đọc "rộng tay" (id / item_id / product_id): loại được nhiều hơn
      checkComplete("live_all", live);
      liveIds = new Set(live.products.map(rawId).filter((id) => id !== null));
    }
    const items = [];
    const seen = new Set();
    let unreadable = 0;
    for (const raw of drafts.products) {
      const id = draftId(raw);
      if (id === null) { unreadable++; continue; }
      if (seen.has(id)) continue;
      seen.add(id);
      items.push({ id, name: isObj(raw) ? (text(raw.name ?? raw.item_name) ?? "") : "" });
    }
    return { shop, items, unreadable, rows: drafts.products.length, liveIds };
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
   * Bước 2: xoá. `plan` = kết quả prepareDeleteDrafts; `typed` = chữ user gõ. Thứ tự: kiểm số gõ → đọc LẠI hết bản nháp + live (shop đổi → huỷ) và chỉ
   * lấy phần giao giữa kế hoạch với bản nháp mới, trừ id đã lên live (ít hơn kế hoạch thì báo rõ nhưng vẫn xoá phần giao) → chia lô → gửi lần lượt
   * (trước mỗi lô gọi shop_info: shop đổi → dừng; nghỉ 1–2 giây giữa các lô; dừng ở lô lỗi) → nghỉ → đọc lại HẾT các trang bản nháp để xác nhận. Đã gửi
   * POST nào (kể cả lỗi) thì LUÔN đọc lại. Trả { ok, error?, sentAny (= đã gửi POST), postsIssued, sentBatches, sentIds, totalBatches, deleted,
   * remainingIds, remainingTotal, failedIds, shrunk?, shopChanged?, skipSync? }. skipSync = đừng đồng bộ (shop đã đổi — dữ liệu shop khác).
   * deps: fetchJson, postJson, cds, sleep, random, log, progress({done,total,text}), control.
   */
  const deleteDrafts = async (deps, plan, typed) => {
    const { cds, postJson, sleep, random = Math.random, log } = deps;
    const control = deps.control ?? makeStopControl();
    const progress = (p) => { try { deps.progress?.(p); } catch (_) { /* lỗi giao diện không được làm hỏng lượt xoá */ } };
    const base = { ok: false, sentAny: false, postsIssued: 0, sentBatches: 0, sentIds: 0, totalBatches: 0, deleted: null, remainingIds: [], remainingTotal: null, failedIds: [] };
    let postsIssued = 0;
    const attempted = new Set();   // id của MỌI POST đã gửi đi — kể cả POST lỗi (Shopee có thể đã xoá rồi)
    let batches = [];
    let stopped = false;
    let shrunk = null;
    let planned = new Set();
    const delay = () => LIMITS.deleteDelayMinMs + Math.floor(random() * (LIMITS.deleteDelayMaxMs - LIMITS.deleteDelayMinMs + 1));

    // Đọc lại để xác nhận (cũng hết các trang) — LUÔN làm khi đã gửi POST nào hoặc bị dừng. Không ném.
    const finalize = async (failure) => {
      const failText = failure ? `Dừng do lỗi lô ${failure.i + 1}/${batches.length} (${failure.reason})` : null;
      const sentAny = postsIssued > 0;
      progress({ done: base.sentBatches, total: batches.length, stopping: stopped,
        text: `${failure ? `Dừng do lỗi lô ${failure.i + 1}/${batches.length}` : stopped ? `Đã dừng sau ${base.sentBatches}/${batches.length} lô` : "Đã gửi hết các lô"} — đang đọc lại để xác nhận… Đừng đóng hay F5 tab này.` });
      let after;
      try {
        await sleep(delay());
        after = await readDrafts(deps);
      } catch (e) {
        return { ...base, sentAny, postsIssued, stopped, shrunk, error: `${failText ?? "Đã gửi"} — đã gửi ${postsIssued} POST nhưng KHÔNG đọc lại được danh sách để xác nhận: ${e instanceof SyncError ? e.message : e?.message || e}` };
      }
      if (after.shop.shopId !== plan.shopId) {
        return { ...base, sentAny, postsIssued, stopped, shrunk, shopChanged: true, skipSync: true, error: `đã gửi ${postsIssued} POST nhưng khi đọc lại shop là ${after.shop.shopId} (khác ${plan.shopId}) — không xác nhận được, không đồng bộ` };
      }
      const remainingIds = after.items.map((i) => i.id).filter((id) => attempted.has(id));
      const deleted = attempted.size - remainingIds.length;
      const result = { ...base, sentAny, postsIssued, stopped, shrunk, deleted, remainingIds, remainingTotal: after.items.length, requested: planned.size };
      if (failure) {
        result.error = `${failText}: thực tế đã mất ${deleted}, còn ${after.items.length} bản nháp` +
          (remainingIds.length > 0 ? `; id đã gửi xoá mà còn: ${idList(remainingIds)}` : "") + "; không gửi các lô sau";
        return result;
      }
      if (remainingIds.length > 0) {
        result.error = `đã gửi xoá ${attempted.size} bản nháp nhưng đọc lại còn ${remainingIds.length} id: ${idList(remainingIds)}`;
        return result;
      }
      return { ...result, ok: true };
    };

    try {
      if (!plan || !Array.isArray(plan.items) || !Number.isSafeInteger(plan.shopId)) throw new SyncError("chưa có kế hoạch xoá — đọc danh sách bản nháp lại");
      if (plan.items.length === 0) throw new SyncError("không có bản nháp nào để xoá");
      if (!confirmMatches(typed, plan.items.length)) {
        throw new ConfirmMismatchError(`số gõ vào (${JSON.stringify(String(typed ?? ""))}) không khớp số bản nháp (${plan.items.length}) của shop ${plan.shopName ?? ""} (shop_id ${plan.shopId}) — không xoá gì`);
      }
      if (typeof cds !== "string" || !cds) throw new SyncError("không đọc được cookie SPC_CDS — không xoá");
      buildDeleteBatches(plan.items.map((i) => i.id));         // kiểm id của kế hoạch NGAY (kế hoạch bị tráo → ném, không gửi gì)
      // Đã bấm Dừng ngay từ lúc bắt đầu (trước cả lần đọc lại): không làm gì.
      if (control.stopped) return { ...base, ok: true, stopped: true, deleted: 0, requested: plan.items.length };

      // Ngay sau khi user xác nhận, trước lô đầu: đọc LẠI hết bản nháp + live. Chỉ gửi phần giao giữa kế hoạch và bản nháp mới, trừ id đã lên live.
      const fresh = await readDrafts(deps, true);
      if (fresh.shop.shopId !== plan.shopId) {
        throw new SyncError(`shop đã đổi (lúc đọc ${plan.shopId}, bây giờ ${fresh.shop.shopId}) — huỷ, không xoá gì`);
      }
      const freshDraft = new Set(fresh.items.map((i) => i.id));
      const planIds = plan.items.map((i) => i.id);
      const toSend = planIds.filter((id) => freshDraft.has(id) && !fresh.liveIds.has(id));
      if (toSend.length < planIds.length) {
        shrunk = {
          planned: planIds.length, toSend: toSend.length,
          notInDrafts: planIds.filter((id) => !freshDraft.has(id)).length, nowLive: planIds.filter((id) => fresh.liveIds.has(id)).length,
        };
        log?.(`xoá bản nháp: kế hoạch ${shrunk.planned} → chỉ gửi ${shrunk.toSend} (không còn trong bản nháp: ${shrunk.notInDrafts}, đã lên live: ${shrunk.nowLive})`);
      }
      batches = buildDeleteBatches(toSend);
      planned = new Set(toSend);
      base.totalBatches = batches.length;
      if (toSend.length === 0) return { ...base, ok: true, shrunk, deleted: 0, requested: 0, remainingTotal: fresh.items.length };

      const url = `${ORIGIN}${API.deleteDraft}?${cdsQuery(cds)}`;
      let failure = null;          // lô lỗi / chưa xác nhận / lỗi mạng: { i, reason }
      for (let i = 0; i < batches.length; i++) {
        if (control.stopped) { stopped = true; break; }
        if (i > 0) {
          await control.wait(sleep, delay());
          if (control.stopped) { stopped = true; break; }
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
        progress({ done: i, total: batches.length, stopping: false, text: `Đang xoá lô ${i + 1}/${batches.length} (${batches[i].length} bản nháp)… Đừng đóng hay F5 tab này.` });
        postsIssued++;
        for (const id of batches[i]) attempted.add(id);   // tính TRƯỚC khi chờ phản hồi
        let r;
        try {
          r = await postJson(url, { unpublished_ids: batches[i] });
        } catch (e) {
          failure = { i, reason: `lỗi mạng: ${e?.message || e} — chưa rõ lô này đã xoá chưa` };
          break;
        }
        if (i === 0) log?.(`delete_product lô 1 response (HTTP ${r.status}): ${trunc(r.json)}`);
        const o = deleteOutcome(r.status, r.json);
        if (!o.ok) { failure = { i, reason: o.reason }; base.failedIds = o.failedIds; break; }
        base.sentBatches++;
        base.sentIds += batches[i].length;
        if (o.failedIds.length > 0) base.failedIds.push(...o.failedIds);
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

  /** Phiên xoá giữ TRẠNG THÁI ở nơi gọi (content script — không nằm trong popup, đóng / mở popup không mất): đang chạy không, tiến độ gần nhất, và
   * stop() — chỉ có tác dụng khi đang có lượt xoá chạy (không thì không làm gì, trả false). Một phiên chỉ chạy một lượt xoá một lúc.
   * begin() tạo cờ dừng NGAY (đồng bộ, trước mọi await của người gọi) → bấm Huỷ / Dừng ngay sau Xoá vẫn dừng được; handle.run() chạy lượt xoá,
   * handle.release() nhả phiên nếu không chạy. */
  const createDeleteSession = () => {
    let control = null;
    let lastProgress = null;
    const release = () => { control = null; lastProgress = null; };
    const begin = () => {
      if (control !== null) return null;
      const mine = makeStopControl();
      control = mine;
      lastProgress = { done: 0, total: 0, stopping: false, text: "Đang chuẩn bị xoá…" };
      return {
        async run(deps, plan, typed) {
          try {
            return await deleteDrafts({
              ...deps, control: mine,
              progress: (p) => { lastProgress = mine.stopped ? { ...p, stopping: true } : p; deps.progress?.(lastProgress); },
            }, plan, typed);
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
      async run(deps, plan, typed) {
        const h = begin();
        if (!h) return { ok: false, sentAny: false, error: "đang có lượt xoá chạy — chờ xong hoặc bấm Dừng xoá" };
        return h.run(deps, plan, typed);
      },
    };
  };

  Object.defineProperty(globalThis, "__shopeeSellerSyncCore", {
    value: Object.freeze({
      ORIGIN, API, STATUS, LIMITS, SyncError, normalizeProduct, readShopInfo, collectLive, collectDrafts, runSync, syncAndPush, keysOf,
      idList, draftId, makePostJson, buildDeleteBatches, confirmMatches, deleteOutcome, prepareDeleteDrafts, deleteDrafts, makeStopControl, createDeleteSession,
    }),
  });
})();
