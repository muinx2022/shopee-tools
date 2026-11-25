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
