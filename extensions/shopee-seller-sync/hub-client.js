// Gọi Hub (Shopee.Hub.Web) từ extension Seller Sync — route /api/seller-shops (GĐ10), header X-Api-Token như HubClient C#.
// KHÔNG chứa URL / token mặc định: người dùng nhập ở trang Cài đặt (chrome.storage.local "hubSettings").
// KHÔNG gửi cookie / header phiên Shopee lên Hub — chỉ gửi dữ liệu SP đã chuẩn hoá.
// Không đụng chrome.* — fetch truyền vào được (test Node).

export const SELLER_SHOPS = "/api/seller-shops";

/** Số SP mỗi phần gửi (Hub nhận tối đa 10.000) — phần nhỏ cho body vừa phải qua tunnel. */
export const PART_SIZE = 2000;

export const PART_TIMEOUT_MS = 60_000;
export const TEST_TIMEOUT_MS = 8_000;

/**
 * URL gốc Hub đã chuẩn hoá ("https://host[:port]") hoặc null. Chỉ nhận https, hoặc http tới localhost / 127.0.0.1 — không gửi token
 * qua http trơn ra ngoài máy (như extension Harvest).
 */
export function normalizeHubUrl(url) {
  if (typeof url !== "string" || !url.trim()) return null;
  let u;
  try { u = new URL(url.trim()); } catch (_) { return null; }
  const local = u.hostname === "localhost" || u.hostname === "127.0.0.1";
  if (u.protocol !== "https:" && !(u.protocol === "http:" && local)) return null;
  return u.origin;
}

/** Mẫu quyền host cho chrome.permissions ("https://host/*" — Chrome không tính cổng trong mẫu). */
export function hubPermissionPattern(url) {
  const origin = normalizeHubUrl(url);
  if (!origin) return null;
  const u = new URL(origin);
  return `${u.protocol}//${u.hostname}/*`;
}

/** Cấu hình đủ để gửi: URL hợp lệ + token. */
export function isHubConfigured(cfg) {
  return Boolean(cfg && normalizeHubUrl(cfg.url) && typeof cfg.token === "string" && cfg.token.trim());
}

const headers = (cfg) => ({
  "Content-Type": "application/json",
  "X-Api-Token": cfg.token.trim(),
  "X-Machine-Id": "ext-seller-sync",
});

async function call(cfg, method, route, body, { fetchImpl = globalThis.fetch, timeoutMs }) {
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), timeoutMs);
  try {
    const res = await fetchImpl(normalizeHubUrl(cfg.url) + route, { method, headers: headers(cfg), body, signal: ctrl.signal });
    let json = null;
    try { json = await res.json(); } catch (_) {}
    return { status: res.status, json };
  } finally {
    clearTimeout(timer);
  }
}

/** Phản hồi Hub: ok (200) / auth (401, 403) / temp (mạng, 5xx, 408, 429) / bad (4xx khác, kèm mã lỗi của Hub). */
export function classifyHttp(status, json) {
  const code = json && typeof json.error === "string" ? json.error : "";
  if (status === 200) return { kind: "ok" };
  if (status === 401 || status === 403) return { kind: "auth", status, reason: `Hub từ chối token (HTTP ${status})` };
  if (status === 408 || status === 429 || status >= 500 || status === 0) {
    return { kind: "temp", status, reason: `Hub tạm lỗi (HTTP ${status}${code ? ` ${code}` : ""}) — thử lại sau` };
  }
  const detail = json && typeof json.reason === "string" ? ` mục ${json.index}: ${json.reason}` : "";
  return { kind: "bad", status, error: code, reason: `Hub từ chối dữ liệu (HTTP ${status}${code ? ` ${code}` : ""}${detail})` };
}

/** Mã lượt mới (32 hex) — mỗi lượt đồng bộ một mã. */
export const newSyncId = (rnd = globalThis.crypto) => rnd.randomUUID().replace(/-/g, "");

/** Chia ảnh chụp thành các phần body gửi Hub (luôn ít nhất một phần — shop không có SP cũng phải chốt để Hub đánh dấu SP đã mất). */
export function buildParts(snapshot, syncId, partSize = PART_SIZE) {
  const items = snapshot.items || [];
  const parts = [];
  for (let i = 0; i === 0 || i < items.length; i += partSize) parts.push(items.slice(i, i + partSize));
  return parts.map((chunk, index) => {
    const final = index === parts.length - 1;
    return {
      syncId, part: index, final,
      shopName: snapshot.shopName ?? null,
      shopUserId: snapshot.shopUserId ?? null,
      completeStatuses: final ? snapshot.completeStatuses : null,
      // Danh sách "Hạn chế hiển thị" không đọc đủ → Hub GIỮ cờ hạn chế đang có trên SP đang bán (không xoá). Chỉ gửi khi true (body y hệt bản cũ nếu không).
      ...(snapshot.keepDeboostedFlags === true ? { keepDeboostedFlags: true } : {}),
      items: chunk,
    };
  });
}

/**
 * Gửi ảnh chụp lên Hub theo phần, LẦN LƯỢT. Phần nào lỗi thì DỪNG, không gửi các phần sau (nhất là phần cuối): Hub chỉ chốt — đánh dấu SP
 * đã mất — khi nhận đủ mọi phần, nên dừng giữa chừng không làm sai dữ liệu. Trả { kind:"ok", response, parts } (response = phản hồi phần
 * cuối: counts, gone…) hoặc { kind, reason, sentParts } như classifyHttp / "nocfg" / "temp" khi mất mạng.
 */
export async function pushSnapshot(cfg, snapshot, { fetchImpl, partSize = PART_SIZE, syncId = newSyncId(), timeoutMs = PART_TIMEOUT_MS } = {}) {
  if (!isHubConfigured(cfg)) return { kind: "nocfg", reason: "Chưa cấu hình Hub (URL / token) — mở Cài đặt của extension." };
  if (!Number.isSafeInteger(snapshot?.shopId) || snapshot.shopId <= 0) return { kind: "bad", reason: "Ảnh chụp thiếu shop_id." };
  const parts = buildParts(snapshot, syncId, partSize);
  const route = `${SELLER_SHOPS}/${snapshot.shopId}/sync`;
  let last = null;
  for (const body of parts) {
    let r;
    try {
      r = await call(cfg, "POST", route, JSON.stringify(body), { fetchImpl, timeoutMs });
    } catch (e) {
      return { kind: "temp", status: 0, sentParts: body.part, reason: `Không kết nối được Hub (${e?.name === "AbortError" ? "quá giờ" : e?.message || e})` };
    }
    const c = classifyHttp(r.status, r.json);
    if (c.kind !== "ok") return { ...c, sentParts: body.part };
    last = r.json;
  }
  if (!last || last.finalized !== true) return { kind: "bad", sentParts: parts.length, reason: "Hub không chốt lượt đồng bộ." };
  return { kind: "ok", response: last, parts: parts.length, syncId };
}

/** Kiểm URL + token: GET danh sách shop. */
export async function testHub(cfg, { fetchImpl, timeoutMs = TEST_TIMEOUT_MS } = {}) {
  if (!isHubConfigured(cfg)) return { kind: "nocfg", reason: "Chưa cấu hình Hub (URL / token)." };
  try {
    const r = await call(cfg, "GET", SELLER_SHOPS, undefined, { fetchImpl, timeoutMs });
    return classifyHttp(r.status, r.json);
  } catch (e) {
    return { kind: "temp", status: 0, reason: `Không kết nối được Hub (${e?.name === "AbortError" ? "quá giờ" : e?.message || e})` };
  }
}

// ── GĐ15 đợt 2: yêu cầu xoá SP đang bán (app tạo trên Hub, extension lấy về xoá rồi báo kết quả) ──────────────────────────────────────────────────────────────

/** Khoá chrome.storage.local giữ các kết quả xoá CHƯA báo được Hub (hàng đợi gửi lại). */
export const PENDING_RESULTS_KEY = "pendingDeleteResults";
/** Nghỉ trước lần thử lại thứ 2, thứ 3 khi báo kết quả (tối đa 3 lần: lỗi mạng / 5xx / 408 / 429). */
export const RESULT_RETRY_DELAYS_MS = [2000, 5000];
/** Trần số kết quả giữ trong hàng đợi (vượt thì bỏ cái cũ nhất, kèm cờ dropped). */
export const MAX_QUEUED_RESULTS = 100;
const MAX_RESULT_IDS = 5000;
const MAX_RESULT_MESSAGE = 500;
const MAX_EXECUTOR = 80;

const isSafeId = (v) => typeof v === "number" && Number.isSafeInteger(v) && v > 0;
const idArray = (v, what) => {
  if (!Array.isArray(v)) throw new Error(`${what} không phải mảng`);
  if (v.length > MAX_RESULT_IDS) throw new Error(`${what} quá ${MAX_RESULT_IDS} id`);
  const bad = v.find((x) => !isSafeId(x));
  if (bad !== undefined) throw new Error(`${what} có id không hợp lệ: ${JSON.stringify(bad)}`);
  return [...new Set(v)];
};

/**
 * Kiểm + chuẩn hoá tin SELLER_DEL_REQ_RESULT từ content script → { shopId, requestId, body } (body đúng hợp đồng Hub: deletedItemIds, notDeletedItemIds, attemptedItemIds, verified,
 * stopped, message). Sai dạng (id không phải số nguyên dương, một id vừa "đã xoá" vừa "chưa xoá", stopped / verified không phải boolean) → ném Error: không gửi gì lên Hub.
 * Bất biến: verified:false thì deletedItemIds / notDeletedItemIds PHẢI rỗng (chưa xác nhận thì không được nói SP nào đã xoá); mọi id báo phải nằm trong attemptedItemIds; verified:true thì
 * hai danh sách chia ĐÚNG attemptedItemIds (không id nào bị bỏ sót).
 */
export function normalizeDeleteResult(msg) {
  if (!msg || typeof msg !== "object") throw new Error("tin báo kết quả sai dạng");
  if (!isSafeId(msg.shopId)) throw new Error("thiếu shopId");
  if (!isSafeId(msg.requestId)) throw new Error("thiếu requestId");
  const deletedItemIds = idArray(msg.deletedItemIds, "deletedItemIds");
  const notDeletedItemIds = idArray(msg.notDeletedItemIds, "notDeletedItemIds");
  const deleted = new Set(deletedItemIds);
  const both = notDeletedItemIds.find((id) => deleted.has(id));
  if (both !== undefined) throw new Error(`id ${both} nằm trong cả deletedItemIds lẫn notDeletedItemIds`);
  const attemptedItemIds = idArray(msg.attemptedItemIds, "attemptedItemIds");
  if (typeof msg.verified !== "boolean") throw new Error("verified không phải boolean");
  const attempted = new Set(attemptedItemIds);
  const stray = [...deletedItemIds, ...notDeletedItemIds].find((id) => !attempted.has(id));
  if (stray !== undefined) throw new Error(`id ${stray} được báo kết quả mà không nằm trong attemptedItemIds`);
  if (!msg.verified && (deletedItemIds.length > 0 || notDeletedItemIds.length > 0)) throw new Error("verified:false mà vẫn báo deleted / notDeleted — chưa xác nhận thì không được nói SP nào đã xoá");
  if (msg.verified && deletedItemIds.length + notDeletedItemIds.length !== attempted.size) throw new Error("verified:true nhưng deleted + notDeleted không chia đúng attemptedItemIds");
  if (typeof msg.stopped !== "boolean") throw new Error("stopped không phải boolean");
  const message = typeof msg.message === "string" && msg.message.trim() ? msg.message.trim().slice(0, MAX_RESULT_MESSAGE) : null;
  const executor = typeof msg.executor === "string" && msg.executor.trim() ? msg.executor.trim().slice(0, MAX_EXECUTOR) : null;   // bên thực thi giữ chỗ (claim) — Hub chỉ nhận kết quả từ bên đang giữ
  return { shopId: msg.shopId, requestId: msg.requestId, body: { deletedItemIds, notDeletedItemIds, attemptedItemIds, verified: msg.verified, stopped: msg.stopped, message, ...(executor ? { executor } : {}) } };
}

/**
 * GET yêu cầu xoá `pending` của shop. Trả { kind:"ok", pending } (body Hub nguyên văn) / { kind:"none" } (404 no-pending-delete-request) /
 * { kind:"bad", error:"orders-shop-not-linked", reason } (409: shop chưa ghép shop check đơn) / như classifyHttp ("nocfg" / "auth" / "temp" / "bad").
 * 404 KHÔNG có mã no-pending-delete-request (Hub bản cũ chưa có route) là lỗi, không phải "không có yêu cầu".
 */
export async function getDeletePending(cfg, shopId, { fetchImpl, timeoutMs = PART_TIMEOUT_MS } = {}) {
  if (!isHubConfigured(cfg)) return { kind: "nocfg", reason: "Chưa cấu hình Hub (URL / token) — mở Cài đặt của extension." };
  if (!isSafeId(shopId)) return { kind: "bad", reason: "Thiếu shop_id." };
  let r;
  try {
    r = await call(cfg, "GET", `${SELLER_SHOPS}/${shopId}/delete-requests/pending`, undefined, { fetchImpl, timeoutMs });
  } catch (e) {
    return { kind: "temp", status: 0, reason: `Không kết nối được Hub (${e?.name === "AbortError" ? "quá giờ" : e?.message || e})` };
  }
  const code = r.json && typeof r.json.error === "string" ? r.json.error : "";
  if (r.status === 404 && code === "no-pending-delete-request") return { kind: "none" };
  if (r.status === 409 && code === "orders-shop-not-linked") {
    return { kind: "bad", status: 409, error: code, reason: "Shop này chưa ghép với shop bên check đơn trên Hub — ghép trong app rồi thử lại" };
  }
  if (r.status === 409 && code === "sales-data-warning") {
    const warnings = Array.isArray(r.json?.warnings) ? r.json.warnings.filter((w) => w && typeof w === "object").map((w) => ({ kind: String(w.kind ?? ""), text: String(w.text ?? "") })) : [];
    const texts = warnings.map((w) => w.text).filter(Boolean);
    return { kind: "bad", status: 409, error: code, warnings, reason: `Hub CHẶN xoá vì dữ liệu bán hàng đang có cảnh báo: ${texts.length > 0 ? texts.join("; ") : "(không có chi tiết)"} — kiểm lại trên app` };
  }
  if (r.status === 409 && code === "orders-shop-changed") {
    return { kind: "bad", status: 409, error: code, reason: "Ghép shop check đơn đã bị đổi từ lúc tạo yêu cầu — tạo lại yêu cầu trên app" };
  }
  if (r.status === 409 && code === "days-too-short") {   // T5: yêu cầu cũ lọc dưới ngưỡng tối thiểu của Hub
    const num = (v) => (typeof v === "number" && Number.isFinite(v) ? v : "?");
    return { kind: "bad", status: 409, error: code, days: r.json?.days ?? null, min: r.json?.min ?? null, reason: `Yêu cầu này lọc ${num(r.json?.days)} ngày — chỉ xoá được khi lọc từ ${num(r.json?.min)} ngày trở lên; tạo lại yêu cầu trên app` };
  }
  const c = classifyHttp(r.status, r.json);
  if (c.kind !== "ok") return c;
  if (!r.json || typeof r.json !== "object" || Array.isArray(r.json)) return { kind: "bad", status: 200, reason: "Hub trả yêu cầu xoá sai dạng (không phải JSON object)" };
  return { kind: "ok", pending: r.json };
}

/** GET một trạng thái yêu cầu xoá của shop (dùng chung cho current / unconfirmed). 404 + noneCode → none; còn lại như classifyHttp. */
async function getDeleteState(cfg, shopId, suffix, noneCode, field, { fetchImpl, timeoutMs = PART_TIMEOUT_MS } = {}) {
  if (!isHubConfigured(cfg)) return { kind: "nocfg", reason: "Chưa cấu hình Hub (URL / token) — mở Cài đặt của extension." };
  if (!isSafeId(shopId)) return { kind: "bad", reason: "Thiếu shop_id." };
  let r;
  try {
    r = await call(cfg, "GET", `${SELLER_SHOPS}/${shopId}/delete-requests/${suffix}`, undefined, { fetchImpl, timeoutMs });
  } catch (e) {
    return { kind: "temp", status: 0, reason: `Không kết nối được Hub (${e?.name === "AbortError" ? "quá giờ" : e?.message || e})` };
  }
  const code = r.json && typeof r.json.error === "string" ? r.json.error : "";
  if (r.status === 404 && code === noneCode) return { kind: "none" };
  const c = classifyHttp(r.status, r.json);
  if (c.kind !== "ok") return c;
  if (!r.json || typeof r.json !== "object" || Array.isArray(r.json)) return { kind: "bad", status: 200, reason: "Hub trả sai dạng (không phải JSON object)" };
  return { kind: "ok", [field]: r.json };
}

/** GET yêu cầu xoá MỚI NHẤT của shop (mọi trạng thái) — extension hỏi trước MỖI lô: còn pending và đúng requestId không. 404 no-delete-request → none. */
export const getDeleteCurrent = (cfg, shopId, opts) => getDeleteState(cfg, shopId, "current", "no-delete-request", "current", opts);
/** GET yêu cầu unconfirmed gần nhất của shop (kèm attemptedItemIds) cho luồng "Xác nhận lại lần xoá trước". 404 no-unconfirmed-delete-request → none. */
export const getDeleteUnconfirmed = (cfg, shopId, opts) => getDeleteState(cfg, shopId, "unconfirmed", "no-unconfirmed-delete-request", "unconfirmed", opts);

/** Mặc định giữ chỗ yêu cầu xoá (phút) — gia hạn lại trước mỗi lô, nên không cần dài.
 */
export const CLAIM_LEASE_MINUTES = 15;

/**
 * Giữ chỗ (claim) yêu cầu xoá `pending` trước khi xoá: POST delete-requests/{id}/claim { executor, leaseMinutes }. Cùng executor gọi lại = gia hạn. Trả { kind:"ok", claim } |
 * { kind:"claimed", reason, claimedBy } (409 delete-request-claimed: bên khác — vd app check đơn — đang xoá) | { kind:"bad", error, reason } (404 / 409 không còn pending / 400) | như classifyHttp.
 */
export async function claimDeleteRequest(cfg, shopId, requestId, executor, { fetchImpl, timeoutMs = PART_TIMEOUT_MS } = {}) {
  if (!isHubConfigured(cfg)) return { kind: "nocfg", reason: "Chưa cấu hình Hub (URL / token) — mở Cài đặt của extension." };
  if (!isSafeId(shopId) || !isSafeId(requestId)) return { kind: "bad", reason: "Thiếu shop_id / requestId." };
  if (typeof executor !== "string" || !executor.trim()) return { kind: "bad", reason: "Thiếu tên bên thực thi." };
  let r;
  try {
    r = await call(cfg, "POST", `${SELLER_SHOPS}/${shopId}/delete-requests/${requestId}/claim`, JSON.stringify({ executor: executor.trim().slice(0, MAX_EXECUTOR), leaseMinutes: CLAIM_LEASE_MINUTES }), { fetchImpl, timeoutMs });
  } catch (e) {
    return { kind: "temp", status: 0, reason: `Không kết nối được Hub (${e?.name === "AbortError" ? "quá giờ" : e?.message || e})` };
  }
  const code = r.json && typeof r.json.error === "string" ? r.json.error : "";
  if (r.status === 409 && code === "delete-request-claimed") {
    return { kind: "claimed", status: 409, error: code, claimedBy: typeof r.json?.claimedBy === "string" ? r.json.claimedBy : null, reason: `Yêu cầu xoá đang được bên khác xử lý${typeof r.json?.claimedBy === "string" ? ` (${r.json.claimedBy})` : ""} — không xoá song song; chờ nó xong hoặc hết hạn giữ chỗ` };
  }
  if (r.status === 409 && code === "delete-request-not-pending") return { kind: "bad", status: 409, error: code, reason: "Yêu cầu xoá không còn chờ (đã xong / huỷ / hết hạn)" };
  const c = classifyHttp(r.status, r.json);
  if (c.kind !== "ok") return c;
  return { kind: "ok", claim: r.json };
}

const defaultSleep = (ms) => new Promise((r) => setTimeout(r, ms));

/** Một lần POST kết quả (không thử lại). { kind:"ok", response } hoặc { kind, reason } như classifyHttp / "temp" khi mất mạng. */
async function postResultOnce(cfg, shopId, requestId, body, { fetchImpl, timeoutMs = PART_TIMEOUT_MS } = {}) {
  if (!isHubConfigured(cfg)) return { kind: "nocfg", reason: "Chưa cấu hình Hub (URL / token) — mở Cài đặt của extension." };
  let r;
  try {
    r = await call(cfg, "POST", `${SELLER_SHOPS}/${shopId}/delete-requests/${requestId}/result`, JSON.stringify(body), { fetchImpl, timeoutMs });
  } catch (e) {
    return { kind: "temp", status: 0, reason: `Không kết nối được Hub (${e?.name === "AbortError" ? "quá giờ" : e?.message || e})` };
  }
  const c = classifyHttp(r.status, r.json);
  return c.kind === "ok" ? { kind: "ok", response: r.json } : c;
}

/** Lỗi nào còn hy vọng gửi lại được sau (mạng / 5xx / token chưa đúng / chưa cấu hình) — các lỗi này được xếp vào hàng đợi; "bad" (4xx: id không thuộc shop, body sai) thì không. */
export const isRetryableResult = (kind) => kind === "temp" || kind === "auth" || kind === "nocfg";

/**
 * Báo kết quả xoá lên Hub. Thử tối đa 1 + delaysMs.length lần (chỉ lỗi tạm: mạng / 5xx / 408 / 429 mới thử lại; nghỉ 2 s rồi 5 s). Trả { kind:"ok", response, attempts } hoặc
 * { kind, reason, attempts } của lần cuối.
 */
export async function postDeleteResult(cfg, shopId, requestId, body, { fetchImpl, sleep = defaultSleep, delaysMs = RESULT_RETRY_DELAYS_MS, timeoutMs } = {}) {
  let attempts = 0;
  let last;
  for (let i = 0; i <= delaysMs.length; i++) {
    if (i > 0) await sleep(delaysMs[i - 1]);
    attempts++;
    last = await postResultOnce(cfg, shopId, requestId, body, { fetchImpl, timeoutMs });
    if (last.kind !== "temp") break;   // ok, hoặc lỗi mà thử lại ngay cũng vô ích (auth / nocfg / bad)
  }
  return { ...last, attempts };
}

/**
 * Hàng đợi các kết quả xoá chưa báo được Hub. `store` = { get(): Promise<mảng|undefined>, set(mảng): Promise } (background: chrome.storage.local).
 * Mọi thao tác nối đuôi nhau (không mất mục khi hai tin đến cùng lúc). Mục: { shopId, requestId, body, queuedAt }.
 */
export function createResultQueue(store, now = Date.now) {
  let chain = Promise.resolve();
  const serial = (fn) => {
    const run = chain.then(fn, fn);
    chain = run.then(() => {}, () => {});
    return run;
  };
  const load = async () => { const v = await store.get(); return Array.isArray(v) ? v : []; };
  return {
    count: () => serial(async () => (await load()).length),
    /** Thêm một mục; quá MAX_QUEUED_RESULTS thì bỏ mục cũ nhất. Trả { count, dropped }. */
    enqueue: (entry) => serial(async () => {
      const list = [...(await load()), { shopId: entry.shopId, requestId: entry.requestId, body: entry.body, queuedAt: now() }];
      const dropped = Math.max(0, list.length - MAX_QUEUED_RESULTS);
      const kept = dropped > 0 ? list.slice(dropped) : list;
      await store.set(kept);
      return { count: kept.length, dropped };
    }),
    /**
     * Gửi lại các mục theo thứ tự, MỖI mục một lần (không nghỉ). Thành công → bỏ khỏi hàng đợi. Lỗi tạm (mạng / 5xx / token) → DỪNG, giữ phần còn lại. Lỗi "bad" (Hub từ chối vĩnh viễn:
     * 4xx) → bỏ mục đó (gửi lại cũng vô ích) và đếm vào rejected. Trả { sent, rejected, remaining, reason }.
     */
    flush: (cfg, opts = {}) => serial(async () => {
      const list = await load();
      let sent = 0;
      let rejected = 0;
      let reason = null;
      let i = 0;
      for (; i < list.length; i++) {
        const e = list[i];
        const r = await postResultOnce(cfg, e.shopId, e.requestId, e.body, opts);
        if (r.kind === "ok") { sent++; continue; }
        if (isRetryableResult(r.kind)) { reason = r.reason; break; }
        rejected++;   // bad: bỏ
      }
      const rest = list.slice(i);
      if (rest.length !== list.length) await store.set(rest);
      return { sent, rejected, remaining: rest.length, reason };
    }),
  };
}

/**
 * Báo kết quả xoá: thử (có thử lại) → thành công thì xả luôn hàng đợi cũ (nếu có); thất bại tạm thì XẾP VÀO HÀNG ĐỢI để gửi lại ở lần PENDING / đồng bộ sau.
 * Trả { ok:true, response, attempts, flushed } | { ok:false, queued:true, reason, queuedResults, dropped } (chưa báo được — đã lưu) | { ok:false, queued:false, reason } (Hub từ chối vĩnh viễn).
 * Tin sai dạng → ném Error (không gửi gì).
 */
export async function reportDeleteResult(cfg, queue, msg, opts = {}) {
  const { shopId, requestId, body } = normalizeDeleteResult(msg);
  const r = await postDeleteResult(cfg, shopId, requestId, body, opts);
  if (r.kind === "ok") {
    const flushed = (await queue.count()) > 0 ? await queue.flush(cfg, { fetchImpl: opts.fetchImpl, timeoutMs: opts.timeoutMs }) : null;
    return { ok: true, response: r.response, attempts: r.attempts, flushed };
  }
  if (isRetryableResult(r.kind)) {
    const q = await queue.enqueue({ shopId, requestId, body });
    return { ok: false, queued: true, reason: r.reason, attempts: r.attempts, queuedResults: q.count, dropped: q.dropped };
  }
  return { ok: false, queued: false, reason: r.reason, attempts: r.attempts };
}
