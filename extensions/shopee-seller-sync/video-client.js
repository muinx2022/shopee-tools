// Gọi MÁY CHỦ VIDEO CỤC BỘ của app Shopee Upload (GĐ11a) từ background của extension: POST /api/video/plan (SKU → video trên ổ) và GET /api/video/file (mp4 đã đổi MD5 theo shop).
// Chỉ background gọi được (host_permissions có http://127.0.0.1/* — Chrome không tính cổng trong mẫu); content script gọi thẳng từ trang https sẽ vướng CORS / quyền mạng cục bộ.
// Header X-Api-Token = token Hub sẵn có (hubSettings.token). Cổng lấy từ trang Cài đặt (chrome.storage.local "appSettings", mặc định 17890). Chỉ nói chuyện với 127.0.0.1.
// Không đụng chrome.* — fetch truyền vào được (test Node).

export const DEFAULT_APP_PORT = 17890;
export const APP_SETTINGS_KEY = "appSettings";
export const PLAN_TIMEOUT_MS = 120_000;
export const FILE_TIMEOUT_MS = 120_000;
export const KNOWN_TIMEOUT_MS = 3_000;
/** Trần cỡ file nhận từ app (30 MB + dư): lớn hơn thì bỏ, không đọc nốt. */
export const MAX_FILE_BYTES = 31 * 1024 * 1024;

/** Cổng hợp lệ (số nguyên 1024–65535, nhận số hoặc chuỗi số) → số; rỗng / thiếu → null (dùng mặc định); sai → undefined. */
export function parsePort(v) {
  if (v === undefined || v === null || (typeof v === "string" && v.trim() === "")) return null;
  const s = typeof v === "number" ? String(v) : typeof v === "string" ? v.trim() : "";
  if (!/^\d+$/.test(s)) return undefined;
  const n = Number(s);
  return n >= 1024 && n <= 65535 ? n : undefined;
}

/** Cổng dùng thật từ cài đặt đã lưu: hợp lệ thì lấy, không thì mặc định. */
export const effectivePort = (settings) => {
  const p = parsePort(settings?.port);
  return typeof p === "number" ? p : DEFAULT_APP_PORT;
};

const base = (port) => `http://127.0.0.1:${port}`;
const unreachable = (port, e) => ({
  ok: false, kind: "unreachable",
  reason: `Chưa mở app Shopee Upload / sai cổng (127.0.0.1:${port}${e?.name === "AbortError" ? ", quá giờ" : ""}) — mở app rồi thử lại, hoặc kiểm cổng ở Cài đặt của extension`,
});

const configured = (cfg) => typeof cfg?.token === "string" && cfg.token.trim() !== "";

/** Lý do từ phản hồi lỗi của app: thân JSON { reason | error | message } hoặc chữ thô, cắt ngắn. */
async function reasonOf(res) {
  let t = "";
  try { t = await res.text(); } catch (_) { /* bỏ */ }
  let r = t;
  try { const j = JSON.parse(t); r = j?.reason ?? j?.error ?? j?.message ?? t; } catch (_) { /* chữ thô */ }
  r = typeof r === "string" ? r.trim() : "";
  return r.length > 300 ? `${r.slice(0, 300)}…` : r;
}

const authFail = (status) => ({ ok: false, kind: "auth", status, reason: `App Shopee Upload từ chối token (HTTP ${status}) — token Hub của extension khác token của app` });

/**
 * Hỏi kế hoạch video: body { shopId, items:[{ productId, sku, kind }] } → { ok:true, items:[{ productId, sku, status, reason, itemIdGoc, bytes, durationSec }] } |
 * { ok:false, kind, reason } (unreachable / auth / bad). `cfg` = hubSettings (token), `settings` = appSettings (port).
 */
export async function postVideoPlan(cfg, settings, shopId, items, { fetchImpl = globalThis.fetch, timeoutMs = PLAN_TIMEOUT_MS } = {}) {
  const port = effectivePort(settings);
  if (!configured(cfg)) return { ok: false, kind: "nocfg", reason: "Chưa cấu hình token Hub (Cài đặt của extension) — token này cũng là token gọi app Shopee Upload." };
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), timeoutMs);
  try {
    let res;
    try {
      res = await fetchImpl(`${base(port)}/api/video/plan`, {
        method: "POST", headers: { "Content-Type": "application/json", "X-Api-Token": cfg.token.trim() }, body: JSON.stringify({ shopId, items }), signal: ctrl.signal,
      });
    } catch (e) { return unreachable(port, e); }
    if (res.status === 401 || res.status === 403) return authFail(res.status);
    if (res.status !== 200) return { ok: false, kind: "bad", status: res.status, reason: `App Shopee Upload từ chối kế hoạch video (HTTP ${res.status}${await reasonOf(res).then((r) => (r ? `: ${r}` : ""))})` };
    let json = null;
    try { json = await res.json(); } catch (_) { /* không phải JSON */ }
    if (json === null || typeof json !== "object" || !Array.isArray(json.items)) return { ok: false, kind: "bad", status: 200, reason: "App Shopee Upload trả sai dạng (thiếu items)" };
    return { ok: true, items: json.items };
  } finally {
    clearTimeout(timer);
  }
}

/**
 * Tải mp4 của một SP gốc (đã đổi MD5 theo shop, và theo productId trên shop nếu có): GET /api/video/file?shopId=&itemId=[&productId=]
 * → { ok:true, bytes: Uint8Array } | { ok:false, kind, status?, reason }
 * (409 = app chạy lại các kiểm và không đạt: reason lấy từ thân phản hồi). Lớn hơn MAX_FILE_BYTES thì từ chối.
 */
export async function fetchVideoFile(cfg, settings, shopId, itemId, { productId = null, fetchImpl = globalThis.fetch, timeoutMs = FILE_TIMEOUT_MS } = {}) {
  const port = effectivePort(settings);
  if (!configured(cfg)) return { ok: false, kind: "nocfg", reason: "Chưa cấu hình token Hub (Cài đặt của extension)." };
  const pid = productId === null || productId === undefined ? "" : String(productId).trim();
  const url = `${base(port)}/api/video/file?shopId=${encodeURIComponent(shopId)}&itemId=${encodeURIComponent(itemId)}${pid ? `&productId=${encodeURIComponent(pid)}` : ""}`;
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), timeoutMs);
  try {
    let res;
    try {
      res = await fetchImpl(url, {
        method: "GET", headers: { "X-Api-Token": cfg.token.trim() }, signal: ctrl.signal,
      });
    } catch (e) { return unreachable(port, e); }
    if (res.status === 401 || res.status === 403) return authFail(res.status);
    if (res.status === 409) return { ok: false, kind: "refused", status: 409, reason: `App không cho gắn video này: ${(await reasonOf(res)) || "không nêu lý do"}` };
    if (res.status !== 200) return { ok: false, kind: "bad", status: res.status, reason: `App Shopee Upload trả HTTP ${res.status}${await reasonOf(res).then((r) => (r ? `: ${r}` : ""))}` };
    let buf;
    try { buf = new Uint8Array(await res.arrayBuffer()); } catch (e) { return unreachable(port, e); }
    if (buf.length === 0) return { ok: false, kind: "bad", status: 200, reason: "App trả file video rỗng" };
    if (buf.length > MAX_FILE_BYTES) return { ok: false, kind: "bad", status: 200, reason: `App trả file video quá lớn (${buf.length} byte)` };
    return { ok: true, bytes: buf };
  } finally {
    clearTimeout(timer);
  }
}

/**
 * Đọc danh sách productId đã biết có video theo shop từ kho bền cục bộ của app: GET /api/video/known?shopId=.
 * Lỗi mạng / app cũ chưa hỗ trợ / non-200 / thiếu token → trả { ok:false, ids:[] } (không ném).
 */
export async function getVideoKnown(cfg, settings, shopId, { fetchImpl = globalThis.fetch, timeoutMs = KNOWN_TIMEOUT_MS } = {}) {
  const port = effectivePort(settings);
  if (!configured(cfg) || !Number.isSafeInteger(shopId) || shopId <= 0) return { ok: false, ids: [] };
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), timeoutMs);
  try {
    let res;
    try {
      res = await fetchImpl(`${base(port)}/api/video/known?shopId=${encodeURIComponent(shopId)}`, {
        method: "GET", headers: { "X-Api-Token": cfg.token.trim() }, signal: ctrl.signal,
      });
    } catch (_) { return { ok: false, ids: [] }; }
    if (res.status !== 200) return { ok: false, ids: [] };
    let json = null;
    try { json = await res.json(); } catch (_) { return { ok: false, ids: [] }; }
    if (!json || typeof json !== "object" || !Array.isArray(json.ids)) return { ok: false, ids: [] };
    return { ok: true, ids: json.ids.filter((x) => Number.isSafeInteger(x) && x > 0) };
  } finally {
    clearTimeout(timer);
  }
}

/**
 * Ghi thêm productId đã biết có video theo shop vào kho bền cục bộ của app: POST /api/video/known { shopId, ids }.
 * Lỗi mạng / app cũ chưa hỗ trợ / non-200 / thiếu token → trả { ok:false } (không ném).
 */
export async function postVideoKnown(cfg, settings, shopId, ids, { fetchImpl = globalThis.fetch, timeoutMs = KNOWN_TIMEOUT_MS } = {}) {
  const port = effectivePort(settings);
  const clean = Array.isArray(ids) ? ids.filter((x) => Number.isSafeInteger(x) && x > 0) : [];
  if (!configured(cfg) || !Number.isSafeInteger(shopId) || shopId <= 0) return { ok: false };
  if (clean.length === 0) return { ok: true, count: 0 };
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), timeoutMs);
  try {
    let res;
    try {
      res = await fetchImpl(`${base(port)}/api/video/known`, {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-Api-Token": cfg.token.trim() },
        body: JSON.stringify({ shopId, ids: clean }),
        signal: ctrl.signal,
      });
    } catch (_) { return { ok: false }; }
    if (res.status !== 200) return { ok: false };
    let json = null;
    try { json = await res.json(); } catch (_) { /* không bắt buộc */ }
    return { ok: true, count: Number.isInteger(json?.count) ? json.count : clean.length };
  } finally {
    clearTimeout(timer);
  }
}
