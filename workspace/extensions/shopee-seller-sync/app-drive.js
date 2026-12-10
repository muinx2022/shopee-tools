// "QUẢN LÝ SP" — app Shopee Suite điều khiển extension này qua `window.postMessage` (plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md).
//
// Luồng: app C# → extension Đơn hàng (lệnh `sellerApp`) → script tiêm vào tab shop → `window.postMessage({__ssApp:true, id, khoa, cmd})` → file này (content script, cùng trang) → trả lời bằng
// `window.postMessage({__ssAppReply:true, id, …})`. Việc thật (đồng bộ SP / gắn video) vẫn do content.js làm bằng ĐÚNG hàm của các nút bấm tay — file này chỉ là cái cổng + sổ trạng thái.
//
// KHOÁ: chỉ nhận lệnh khi app-config.json (bản chép Product Man của CỬA SỔ XEM, `quietAuto` + `deleteCheck` + `appDriveKey`) cho khoá và tin mang ĐÚNG khoá đó. Brave check đơn (làn Chính) không có khoá ⇒ im lặng
// với mọi tin. Tin lạ / sai khoá / sai nguồn ⇒ BỎ QUA im lặng (không trả lời gì: không cho trang dò khoá). Trang Shopee có thể thấy tin postMessage kể cả khoá — chấp nhận: lệnh chỉ làm những việc người dùng
// tự bấm được, và khoá đổi mỗi lần mở cửa sổ xem.
//
// Lệnh (cmd): ping · syncStart · syncStatus · videoStart · videoStatus · videoStop. Việc dài (đồng bộ, lập kế hoạch video) chạy NỀN trong trang; `…Start` trả NGAY `{ok:true, started:true}`,
// kết cục đọc bằng `…Status` (trang đổi URL liên tục khi gắn video nên không giữ được một lời hứa dài qua các lần chuyển trang). Trạng thái lượt gần nhất nằm trong sessionStorage của tab:
// sống qua tải lại trang; một lượt "đang chạy" mà trang đã được nạp lại (instance khác) coi là bị ngắt.
//
// Classic script (không import) — nạp TRƯỚC content.js. Không đụng chrome.* — mọi thứ ngoài rót qua `create(...)` (test Node).
(() => {
  if (globalThis.__shopeeSellerAppDrive) return;

  const SYNC_KEY = "seller-sync-appdrive-sync";
  const VIDEO_KEY = "seller-sync-appdrive-video";

  const STOP_TRUOC_MS = 30_000;

  /**
   * Phân loại câu lỗi (tiếng Việt do extension tự sinh) → "no-app" | "hub" | "rate-limit" | "login" | "captcha" | "other". App C# dừng cả lượt ở no-app / hub / rate-limit / login / captcha.
   * no-app CHỈ cho lỗi KẾT NỐI app Shopee Upload ("Chưa mở app… / sai cổng"); app Shopee Upload TỪ CHỐI (HTTP 4xx) là lỗi của riêng shop (other). Lỗi Hub (token / HTTP) là loại riêng "hub".
   * Mã 429 / 401 chỉ tính là của SHOPEE khi câu lỗi không nói về Hub / app Shopee Upload.
   */
  const classifyError = (text) => {
    const s = String(text ?? "");
    const cuaBenKhac = /\bHub\b|Shopee Upload/i.test(s);
    if (/Chưa mở app Shopee Upload|sai cổng/i.test(s)) return "no-app";
    if (/\bHub\b.*(token|HTTP \d{3}|không phản hồi|mạng)|token Hub/i.test(s) && !/Shopee Upload/i.test(s)) return "hub";
    if (/Shopee đang giới hạn tần suất|rate.?limit|too many|quá nhiều yêu cầu/i.test(s) || (!cuaBenKhac && /\b429\b/.test(s))) return "rate-limit";
    if (/captcha|\/verify|xác minh/i.test(s)) return "captcha";
    if (/đăng nhập|chưa login|not login|dang-nhap/i.test(s) || (!cuaBenKhac && /\b401\b/.test(s))) return "login";
    return "other";
  };

  /** shop_id trong URL (`cnsc_shop_id=<số>`), không có → null. */
  const shopIdOfUrl = (url) => {
    try { const v = new URL(String(url)).searchParams.get("cnsc_shop_id"); return /^\d+$/.test(v ?? "") ? v : null; } catch (_) { return null; }
  };

  /**
   * @param {object} o
   * @param {object} o.win        cửa sổ trang: addEventListener / postMessage (+ location.origin).
   * @param {() => Promise<string|null>} o.getKey   khoá hợp lệ của cửa sổ này, hoặc null (không được điều khiển).
   * @param {object} o.ops        việc thật của content.js: url(), text(), run(), prepareVideo(), livePlanId(), confirmVideo(planId, {autoContinue}), cancelVideo(), stopVideo(), videoGet().
   * @param {{get:(k:string)=>string|null,set:(k:string,v:string)=>void}} o.storage  sessionStorage (đã bọc try).
   * @param {() => number} [o.now]
   */
  const create = ({ win, getKey, ops, storage, now = () => Date.now() }) => {
    const inst = `${now().toString(36)}-${Math.floor(Math.random() * 1e9).toString(36)}`;   // mỗi lần nạp trang một giá trị
    const read = (k) => { try { const t = storage.get(k); return t ? JSON.parse(t) : null; } catch (_) { return null; } };
    const write = (k, v) => { try { storage.set(k, JSON.stringify(v)); } catch (_) { /* hết chỗ / bị chặn: bỏ — trạng thái chỉ để hỏi lại */ } };
    const msgOf = (e) => (e && e.message) || String(e);

    // ── đồng bộ SP ──
    const syncStart = () => {
      const st = read(SYNC_KEY);
      if (st?.running && st.inst === inst) return { ok: false, reason: "busy" };
      write(SYNC_KEY, { running: true, inst, at: now() });
      Promise.resolve().then(() => ops.run()).then(
        (r) => write(SYNC_KEY, { running: false, done: true, inst, ok: r?.ok === true, text: typeof r?.text === "string" ? r.text : null, error: r?.ok === true ? null : String(r?.error ?? r?.text ?? "đồng bộ không thành công"), at: now() }),
        (e) => write(SYNC_KEY, { running: false, done: true, inst, ok: false, text: null, error: msgOf(e), at: now() }),
      );
      return { ok: true, started: true };
    };
    const syncStatus = () => {
      const st = read(SYNC_KEY);
      if (!st) return { ok: true, running: false, done: false };
      if (st.running) {
        if (st.inst !== inst) return { ok: true, running: false, done: true, result: { ok: false, text: null }, error: "trang tải lại giữa lúc đồng bộ — lượt bị ngắt" };
        return { ok: true, running: true, done: false, text: ops.text() };
      }
      return { ok: true, running: false, done: true, result: { ok: st.ok === true, text: st.text ?? null }, error: st.ok === true ? null : (st.error ?? "đồng bộ không thành công") };
    };

    // ── gắn video ──
    const failVideo = (reason) => write(VIDEO_KEY, { state: "failed", inst, reason: String(reason ?? "không rõ lý do"), loai: classifyError(reason), at: now() });
    const videoPipeline = async () => {
      const p = await ops.prepareVideo();
      if (!p?.ok) { failVideo(p?.error); return; }
      if (p.empty === true || !(p.summary?.count > 0)) { write(VIDEO_KEY, { state: "nothing", inst, text: typeof p.text === "string" ? p.text : "không có SP nào cần gắn video", at: now() }); return; }
      const planId = ops.livePlanId();
      write(VIDEO_KEY, { state: "confirming", inst, at: now() });   // ghi TRƯỚC khi xác nhận: xác nhận xong background chuyển tab đi, lệnh ghi sau có thể không kịp
      const c = await ops.confirmVideo(planId, { autoContinue: true });
      if (!c?.ok) { failVideo(c?.error); return; }
      write(VIDEO_KEY, { state: "started", inst, at: now() });
    };
    let stopTruocAt = null;   // Dừng tới TRƯỚC videoStart (chưa có lượt nào để dừng): videoStart kế tiếp (trong STOP_TRUOC_MS) bị từ chối ĐÚNG MỘT lần
    const videoStart = async () => {
      if (stopTruocAt !== null) {
        const moi = now() - stopTruocAt <= STOP_TRUOC_MS;
        stopTruocAt = null;
        if (moi) return { ok: false, reason: "stopped" };
      }
      const st = read(VIDEO_KEY);
      if (st && st.inst === inst) {
        // Câu trả lời của lệnh trước bị mất rồi app gửi lại: lượt của CHÍNH instance này đang chạy ⇒ coi như đã nhận (không chạy đường ống thứ hai, không ghi đè trạng thái).
        if (st.state === "preparing" || st.state === "confirming") return { ok: true, started: true, already: true };
        if (st.state === "started") { const bg = await ops.videoGet(); if (bg?.active === true) return { ok: true, started: true, already: true }; }
      }
      write(VIDEO_KEY, { state: "preparing", inst, at: now() });
      videoPipeline().catch((e) => failVideo(msgOf(e)));
      return { ok: true, started: true };
    };
    const reportFields = (rep) => ({
      attached: rep?.attached ?? 0, failed: rep?.failed ?? 0, skipped: rep?.skipped ?? 0, unverified: rep?.unverified ?? 0, report: typeof rep?.text === "string" ? rep.text : null,
    });
    /** Lượt xong (background không còn active): không báo cáo ⇒ lỗi; báo cáo có interrupted / stopReason (bị ngắt, bấm Dừng, lỗi liên tiếp, shop đổi…) ⇒ KHÔNG phải thành công, loai suy từ lý do đó. */
    const finishedVideo = (rep) => {
      if (!rep) return { ok: true, running: false, done: true, success: false, ...reportFields(null), reason: "không có báo cáo của lượt gắn video", loai: "other" };
      const why = rep.interrupted || rep.stopReason || null;
      return { ok: true, running: false, done: true, success: !why, ...reportFields(rep), reason: why ? String(why) : null, loai: why ? classifyError(why) : "other" };
    };
    const videoStatus = async () => {
      const bg = await ops.videoGet();
      if (!bg) return { ok: false, reason: "background không trả lời" };
      if (bg.active === true) {
        return { ok: true, running: true, done: false, phase: bg.phase ?? null, text: typeof bg.text === "string" ? bg.text : null, batch: bg.chain?.batch ?? 1, index: bg.index ?? null, total: bg.total ?? null, stopping: bg.stopping === true };
      }
      const st = read(VIDEO_KEY);
      if (!st) return { ok: true, running: false, done: false };
      switch (st.state) {
        case "preparing":
          if (st.inst === inst) return { ok: true, running: true, done: false, phase: "preparing", text: ops.text() };
          return { ok: true, running: false, done: true, success: false, reason: "trang tải lại giữa lúc lập kế hoạch — lượt bị ngắt", loai: "other" };
        case "confirming":
          if (st.inst === inst) return { ok: true, running: true, done: false, phase: "starting", text: null };
          // trang đã đổi (lượt đã chuyển tab đi) mà background không còn active: lượt xong rất nhanh hoặc đã dừng → lấy báo cáo
          return finishedVideo(bg.report);
        case "started":
          return finishedVideo(bg.report);
        case "nothing":
          return { ok: true, running: false, done: true, success: true, nothing: true, ...reportFields(null), report: st.text ?? null };
        case "failed":
          return { ok: true, running: false, done: true, success: false, reason: st.reason ?? "không rõ lý do", loai: st.loai ?? "other" };
        default:
          return { ok: true, running: false, done: false };
      }
    };
    const videoStop = async () => {
      const st = read(VIDEO_KEY);
      if (st?.state === "preparing" && st.inst === inst) { ops.cancelVideo(); failVideo("đã dừng theo yêu cầu của app"); return { ok: true, text: "Đã huỷ lúc lập kế hoạch." }; }
      const r = await ops.stopVideo();
      if (r?.ok !== true) stopTruocAt = now();   // chưa có lượt nào để dừng: nhớ để videoStart tới sau không khởi động lượt đã bị huỷ
      return { ok: r?.ok === true, text: r?.text ?? null };
    };

    const dispatch = async (cmd) => {
      switch (cmd) {
        case "ping": return { ok: true, shopId: shopIdOfUrl(ops.url()) };
        case "syncStart": return syncStart();
        case "syncStatus": return syncStatus();
        case "videoStart": return videoStart();
        case "videoStatus": return videoStatus();
        case "videoStop": return videoStop();
        default: return null;      // lệnh lạ: im lặng
      }
    };

    const reply = (id, out) => {
      let origin = "*";
      try { if (typeof win.location?.origin === "string" && win.location.origin.startsWith("https://")) origin = win.location.origin; } catch (_) { /* giữ "*" */ }
      try { win.postMessage({ __ssAppReply: true, id, ...out }, origin); } catch (_) { /* trang đang đóng */ }
    };

    const handle = async (d) => {
      const key = await getKey();
      if (typeof key !== "string" || key === "" || d.khoa !== key) return;   // không khoá / sai khoá: IM LẶNG
      if (typeof d.id !== "string" || d.id === "" || d.id.length > 80 || typeof d.cmd !== "string") return;
      let out;
      try { out = await dispatch(d.cmd); } catch (e) { out = { ok: false, reason: msgOf(e) }; }
      if (out) reply(d.id, out);
    };

    const onMessage = (ev) => {
      const d = ev?.data;
      if (!d || typeof d !== "object" || d.__ssApp !== true) return;
      if (ev.source !== win) return;                                         // chỉ tin do CHÍNH trang này bắn (script tiêm / trang), không phải iframe / cửa sổ khác
      handle(d).catch(() => {});
    };
    win.addEventListener("message", onMessage);
    return { instanceId: inst, onMessage, dispatch };
  };

  globalThis.__shopeeSellerAppDrive = { create, classifyError, shopIdOfUrl, SYNC_KEY, VIDEO_KEY };
})();
