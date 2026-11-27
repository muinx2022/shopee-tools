/**
 * Shopee Seller Sync — cầu nối chạy trong MAIN world của trang banhang.shopee.vn (khai trong manifest: content_scripts, world "MAIN", document_start).
 *
 * Vì sao cần: POST "hiển thị bản nháp" (publish_product) phải kèm header chống bot `Af-Ac-Enc-Sz-Token`, do SDK của Shopee trong trang tự gắn vào
 * window.fetch của TRANG cho từng request. Content script chạy ở isolated world có window.fetch riêng, không có token → Shopee trả HTTP 403. Script này
 * chạy cùng world với SDK nên window.fetch ở đây là bản đã được SDK bọc.
 *
 * Giao thức (window.postMessage, cùng cửa sổ): content gửi { tag, kind:"req", id, url, body }; script trả { tag, kind:"res", id, status, text } hoặc
 * { tag, kind:"res", id, error }. Bắt tay: content gửi { tag, kind:"ping", id }, script trả { tag, kind:"pong", id } (để content biết script đã nạp trước khi gửi lô 1).
 * Chỉ làm đúng MỘT việc: POST JSON tới ĐÚNG MỘT trong HAI API — `https://banhang.shopee.vn/api/tool/mass_product/publish_product/` (hiển thị bản nháp) hoặc
 * `https://banhang.shopee.vn/api/v3/product/delete_product/` (xoá SP đang bán, GĐ15 đợt 2; query tuỳ ý, body CHỈ được là { product_id_list: [số nguyên dương…] }) (kiểm origin +
 * pathname; mọi URL khác bị từ chối) với credentials include và Content-Type application/json;charset=UTF-8. Lệnh xoá SP đang bán gửi thêm ĐÚNG 4 header: caller-source: local_pc, locale: vi (cố định, do cầu nối đặt) và sc-fe-session / sc-fe-ver (nếu content gửi sang, kiểm lại kiểu / độ dài); header nào khác bị bỏ. Chỉ nhận tin từ chính cửa sổ này
 * (event.source === window, cùng origin). Fetch tự huỷ sau TIMEOUT_MS.
 *
 * Không import được gì (content script / main world thường): các hằng ORIGIN / PATH / TAG lặp lại từ sync-core.js — test extension-files kiểm khớp nhau.
 * Không đọc / ghi gì khác của trang, không chuyển cookie hay token ra ngoài (chỉ trả status + body response cho content script của extension).
 */
(() => {
  if (window.__shopeeSellerSyncBridge) return;
  Object.defineProperty(window, "__shopeeSellerSyncBridge", { value: true });

  const TAG = "shopee-seller-sync/bridge/v1";
  const ORIGIN = "https://banhang.shopee.vn";
  const PATH = "/api/tool/mass_product/publish_product/";
  const PATH_DELETE_LIVE = "/api/v3/product/delete_product/";
  const MAX_DELETE_LIVE_IDS = 100;
  const TIMEOUT_MS = 60_000;

  const reply = (id, kind, payload) => window.postMessage({ tag: TAG, kind, id, ...payload }, window.location.origin);

  const checkUrl = (url) => {
    if (typeof url !== "string") throw new Error("URL không hợp lệ");
    let u;
    try { u = new URL(url); } catch (_) { throw new Error("URL không hợp lệ"); }
    if (u.origin !== ORIGIN || (u.pathname !== PATH && u.pathname !== PATH_DELETE_LIVE)) throw new Error("URL ngoài API hiển thị bản nháp / xoá SP đang bán của Seller Centre");
    return u.pathname;
  };

  /** Body xoá SP đang bán: đúng một khoá product_id_list, mảng 1..MAX số nguyên dương an toàn — không nhận gì khác (lớp chặn cuối, ngoài các chốt của content script). */
  const checkDeleteLiveBody = (body) => {
    const ids = body.product_id_list;
    if (Object.keys(body).join() !== "product_id_list" || !Array.isArray(ids) || ids.length === 0 || ids.length > MAX_DELETE_LIVE_IDS ||
        ids.some((id) => typeof id !== "number" || !Number.isSafeInteger(id) || id <= 0)) throw new Error("body xoá SP đang bán không hợp lệ");
  };

  /** Header riêng của lệnh xoá SP đang bán: caller-source / locale CỐ ĐỊNH, cộng sc-fe-session / sc-fe-ver nếu content đọc được (chuỗi 1–2048 ký tự, không xuống dòng). Header khác content gửi sang đều bị BỎ. */
  const deleteLiveHeaders = (h) => {
    const out = { "caller-source": "local_pc", locale: "vi" };
    if (h !== null && typeof h === "object" && !Array.isArray(h)) {
      for (const k of ["sc-fe-session", "sc-fe-ver"]) {
        const v = h[k];
        if (typeof v === "string" && v.length > 0 && v.length <= 2048 && !/[\r\n]/.test(v)) out[k] = v;
      }
    }
    return out;
  };

  window.addEventListener("message", async (ev) => {
    if (ev.source !== window || ev.origin !== window.location.origin) return;
    const d = ev.data;
    if (d === null || typeof d !== "object" || d.tag !== TAG || (d.kind !== "req" && d.kind !== "ping") || typeof d.id !== "string" || d.id === "") return;
    const id = d.id;
    if (d.kind === "ping") { reply(id, "pong", {}); return; }
    let timer = null;
    try {
      const path = checkUrl(d.url);
      if (d.body === null || typeof d.body !== "object" || Array.isArray(d.body)) throw new Error("body không hợp lệ");
      if (path === PATH_DELETE_LIVE) checkDeleteLiveBody(d.body);
      const headers = { "Content-Type": "application/json;charset=UTF-8" };
      if (path === PATH_DELETE_LIVE) Object.assign(headers, deleteLiveHeaders(d.headers));
      const ctl = new AbortController();
      timer = setTimeout(() => ctl.abort(), TIMEOUT_MS);
      const res = await window.fetch(d.url, {
        method: "POST",
        credentials: "include",
        headers,
        body: JSON.stringify(d.body),
        signal: ctl.signal,
      });
      const text = await res.text();
      reply(id, "res", { status: res.status, text });
    } catch (e) {
      reply(id, "res", { error: String(e?.message || e) });
    } finally {
      clearTimeout(timer);
    }
  });
})();
