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
 * GĐ11b (gắn video): thêm phần NGHE — CHỈ khi content bật (kind "watch", on:true) mới bọc window.fetch / XMLHttpRequest.prototype.open / send của trang để báo { path, status, code, product_id } của POST /api/… (trừ path đọc
 * get_ / search_ / check_); khi tắt (on:false) gỡ về ĐÚNG hàm gốc đã lưu lúc cài. Ngoài lúc nghe, các hàm đó là đối tượng gốc của trang (không wrapper nào của extension). Không đổi đường POST ở trên.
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

  // ── Phần NGHE (gắn video, GĐ11b): chỉ NGHE các POST của Seller Centre tới `/api/…` (trừ path đọc: chứa /get_, /search_, /check_) và báo cho content { path, status, code, product_id } —
  // để biết nút "Cập nhật" / "Hiển thị" của chính trang đã lưu được chưa (path của nút "Hiển thị" bản nháp chưa biết nên nghe rộng; content lọc lại). KHÔNG chuyển body, header, cookie hay chữ nào khác;
  // không đổi gì của request / response (chỉ gắn thêm bộ nghe, đọc BẢN SAO response); mọi lỗi trong phần này bị nuốt, không bao giờ ném vào code của trang. Không đụng tới đường POST của cầu nối ở dưới.
  const WATCH_PREFIX = "/api/";
  const WATCH_SKIP = ["/get_", "/search_", "/check_"];
  const MAX_WATCH_PATH = 200;
  /** Chỉ BẬT khi content gửi { kind:"watch", on:true } (lúc một bước gắn video bắt đầu) và TẮT khi { on:false }: ngoài lúc đó không báo gì — các POST của chính cầu nối (xoá SP…) cũng không bao giờ thành tin. */
  let watching = false;
  /** > 0 trong lúc cầu nối tự gọi window.fetch (đồng bộ, ngay trong lệnh gọi): wrapper thấy thì không nghe request đó. */
  let ownCalls = 0;
  /** Bản đã cài của phần nghe (null = chưa cài): { fetch: { orig, wrapper }, xhr: { open: {orig, wrapper}, send: {orig, wrapper} } }. */
  let installed = null;

  /** Đường dẫn cần nghe nếu (method, url) là POST cùng origin tới WATCH_PREFIX và path không chứa WATCH_SKIP; không thì null. */
  const watchedPath = (method, url) => {
    try {
      if (String(method).toUpperCase() !== "POST") return null;
      const u = new URL(String(url), window.location.href);
      if (u.origin !== ORIGIN || !u.pathname.startsWith(WATCH_PREFIX) || u.pathname.length > MAX_WATCH_PATH) return null;
      if (WATCH_SKIP.some((s) => u.pathname.includes(s))) return null;
      return u.pathname;
    } catch (_) { return null; }
  };
  const posInt = (v) => (typeof v === "number" && Number.isSafeInteger(v) && v > 0 ? v : null);
  /** Từ chữ response: { code, productId } (code = số nguyên cấp ngoài; productId = số nguyên dương đầu tiên ở data.product_id / data.id / data.result[0].product_id / product_id). */
  const readSaveFields = (text) => {
    try {
      const j = JSON.parse(text);
      const d = j !== null && typeof j === "object" ? j.data : null;
      const first = d !== null && typeof d === "object" && Array.isArray(d.result) ? d.result[0] : null;
      const cands = [d?.product_id, d?.id, first?.product_id, j?.product_id];
      return { code: Number.isInteger(j?.code) ? j.code : null, productId: cands.map(posInt).find((v) => v !== null) ?? null };
    } catch (_) { return { code: null, productId: null }; }
  };
  const emitSave = (path, status, text) => {
    try {
      if (!watching) return;
      const f = readSaveFields(text);
      window.postMessage({ tag: TAG, kind: "evt", path, status: Number.isInteger(status) ? status : null, code: f.code, product_id: f.productId }, window.location.origin);
    } catch (_) { /* nuốt */ }
  };

  /**
   * Cài phần nghe: bọc window.fetch và XMLHttpRequest.prototype.open / send — CHỈ khi content bật (watch on). Lưu đúng hàm gốc đang có LÚC CÀI (có thể đã là bản SDK của trang bọc) để gỡ về đúng nó.
   * Ngoài lúc nghe, trang chạy với đúng các hàm gốc (không có wrapper của extension nào chen vào request nào của trang).
   */
  const install = () => {
    if (installed !== null) return;
    const inst = { fetch: null, xhr: null };
    installed = inst;
    try {
      const orig = window.fetch;
      if (typeof orig === "function") {
        const wrapper = function (...args) {
          const p = orig.apply(this, args);
          try {
            if (!watching || ownCalls > 0) return p;
            const req = args[0];
            const method = args[1]?.method ?? (typeof req === "object" && req !== null ? req.method : "GET");
            const path = watchedPath(method, typeof req === "object" && req !== null && "url" in req ? req.url : req);
            if (path !== null && p !== null && typeof p === "object" && typeof p.then === "function") {
              p.then((res) => {
                if (res && typeof res.clone === "function") res.clone().text().then((t) => emitSave(path, res.status, t), () => emitSave(path, res.status, ""));
                else emitSave(path, res?.status, "");
              }, () => emitSave(path, null, ""));
            }
          } catch (_) { /* nuốt */ }
          return p;
        };
        window.fetch = wrapper;
        inst.fetch = { orig, wrapper };
      }
    } catch (_) { /* không bọc được fetch: chỉ mất phần nghe */ }

    try {
      const XHR = window.XMLHttpRequest;
      if (typeof XHR === "function" && XHR.prototype) {
        const meta = new WeakMap();
        const origOpen = XHR.prototype.open;
        const origSend = XHR.prototype.send;
        const open = function (method, url) {
          try { meta.set(this, { method, url }); } catch (_) { /* nuốt */ }
          return origOpen.apply(this, arguments);
        };
        const send = function () {
          try {
            const m = watching ? meta.get(this) : null;
            const path = m ? watchedPath(m.method, m.url) : null;
            if (path !== null) {
              this.addEventListener("loadend", () => {
                try {
                  const t = this.responseType === "" || this.responseType === "text" ? this.responseText : this.responseType === "json" ? JSON.stringify(this.response) : "";
                  emitSave(path, this.status, t);
                } catch (_) { emitSave(path, null, ""); }
              });
            }
          } catch (_) { /* nuốt */ }
          return origSend.apply(this, arguments);
        };
        XHR.prototype.open = open;
        XHR.prototype.send = send;
        inst.xhr = { XHR, open: { orig: origOpen, wrapper: open }, send: { orig: origSend, wrapper: send } };
      }
    } catch (_) { /* không bọc được XHR: chỉ mất phần nghe */ }
  };

  /**
   * Gỡ phần nghe: trả window.fetch / XHR.prototype.open / send về ĐÚNG hàm gốc đã lưu lúc cài. Chỉ gỡ cái nào vẫn đang là wrapper của mình — nếu trang đã bọc chồng lên (SDK bọc lại) thì để yên
   * (gỡ sẽ làm mất wrapper của trang); wrapper của mình còn sót lại lúc đó chỉ chuyển thẳng (watching = false nên không nghe gì).
   */
  const uninstall = () => {
    const inst = installed;
    installed = null;
    if (inst === null) return;
    try { if (inst.fetch && window.fetch === inst.fetch.wrapper) window.fetch = inst.fetch.orig; } catch (_) { /* nuốt */ }
    try {
      const x = inst.xhr;
      if (x) {
        if (x.XHR.prototype.open === x.open.wrapper) x.XHR.prototype.open = x.open.orig;
        if (x.XHR.prototype.send === x.send.wrapper) x.XHR.prototype.send = x.send.orig;
      }
    } catch (_) { /* nuốt */ }
  };

  window.addEventListener("message", async (ev) => {
    if (ev.source !== window || ev.origin !== window.location.origin) return;
    const d = ev.data;
    if (d !== null && typeof d === "object" && d.tag === TAG && d.kind === "watch") { watching = d.on === true; if (watching) install(); else uninstall(); return; }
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
      ownCalls++;                                       // đang gọi fetch của CHÍNH cầu nối: phần nghe không được biến request này thành tin (xem wrapper fetch ở trên)
      let sent;
      try {
        sent = window.fetch(d.url, {
          method: "POST",
          credentials: "include",
          headers,
          body: JSON.stringify(d.body),
          signal: ctl.signal,
        });
      } finally { ownCalls--; }
      const res = await sent;
      const text = await res.text();
      reply(id, "res", { status: res.status, text });
    } catch (e) {
      reply(id, "res", { error: String(e?.message || e) });
    } finally {
      clearTimeout(timer);
    }
  });
})();
