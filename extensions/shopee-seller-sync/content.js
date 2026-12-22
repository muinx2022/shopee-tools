/**
 * Shopee Seller Sync — content script trên banhang.shopee.vn: nút nổi "Đồng bộ SP" + "Xoá bản nháp" và nhận lệnh từ popup.
 * Đồng bộ CHỈ ĐỌC (fetch GET cùng origin, cookie của trang). Xoá bản nháp nay LÁI GIAO DIỆN trang Bản nháp (chọn sản phẩm trên list → bấm nút "Xóa" của Shopee → lặp sau mỗi lần trang tải lại),
 * không còn POST delete_product cho nút này. User bấm Xác nhận (kèm planId), không gõ số. Trạng thái lượt xoá nằm ở sessionStorage của tab. Hàm API prepareDeleteDrafts / deleteDrafts vẫn còn trong lõi để test gọi thẳng.
 * Hiển thị bản nháp cũng lái giao diện (tick "Chọn tất cả" → bấm "Hiển thị" của Shopee → lặp lại sau mỗi lần trang tải lại) — user bấm Xác nhận (kèm planId) rồi vòng lặp tự chạy. Lượt Hiển thị không bao giờ bấm Xóa / Ẩn.
 * Một cờ `busy` chung trong tab + một khoá chung giữa các tab (background): đang đồng bộ / xoá / hiển thị thì không chạy việc khác, kể cả ở tab khác.
 * GĐ15 đợt 2 — "Xoá SP theo yêu cầu app": hỏi Hub yêu cầu xoá đang chờ của ĐÚNG shop của tab, đọc hết SP đang hoạt động, hiện tóm tắt; user bấm "Xoá các SP đã chọn" rồi "Xác nhận" (KHÔNG gõ lại số — đã gõ ở Product Man; từ 09/12/2026 check đơn không còn tự xoá, việc xoá chỉ làm ở đây, trong cửa sổ xem), xoá theo lô qua cầu nối
 * (id chỉ từ yêu cầu của Hub, hỏi lại Hub + đọc lại live ngay trước lô 1), đọc lại live xác nhận, BÁO KẾT QUẢ LÊN HUB TRƯỚC rồi mới đồng bộ lại.
 * GĐ11b — "Gắn video": ở đây chỉ (1) lập kế hoạch (đọc SP + hỏi app Shopee Upload qua background), (2) làm MỘT SP khi background giao việc ở trang sửa SP, (3) đồng bộ Hub cuối lượt.
 * Cả lượt (nhiều lần chuyển trang, khoá chung, hàng đợi, dừng) do BACKGROUND giữ (video-run.js) — content script chết mỗi lần chuyển trang nên không giữ được gì.
 */
(() => {
  if (globalThis.__shopeeSellerSyncContent) return;
  globalThis.__shopeeSellerSyncContent = true;
  const core = globalThis.__shopeeSellerSyncCore;
  if (!core) return;

  /** Trang chọn shop ("list shop", /portal/shop) = CHƯA mở shop nào: Seller Centre giữ "shop hiện tại" ở server (dính), thao tác ở đây sẽ tác động lên shop mở lần cuối ⇒ KHÔNG an toàn. Hàm thuần (bản sao y hệt trong popup.js — test khoá hai bản khớp nhau).
   * true = đang ở trang chọn shop. Có `cnsc_shop_id=<số>` trong URL ⇒ đã mở shop. Trang khác của banhang.shopee.vn ⇒ coi là trong shop (tài khoản đăng nhập thẳng 1 shop không có trang chọn). */
  const dangOTrangChonShop = (url) => {
    let u;
    try { u = new URL(String(url)); } catch (_) { return false; }
    if (u.hostname !== "banhang.shopee.vn") return false;
    if (/^\d+$/.test(u.searchParams.get("cnsc_shop_id") ?? "")) return false;
    return /^\/portal\/shop\/?$/.test(u.pathname);
  };
  const NO_SHOP_HINT = "Chọn một shop trong danh sách để thao tác.";
  /** URL hiện tại của tab (bản giả trong test có thể chỉ có origin + pathname). */
  let tabShopBay = null;   // { href, p, the } — lượt đọc shop_info ĐANG BAY của ops.shopId (cổng app-drive); không nhớ kết quả
  const currentUrl = () => { const l = globalThis.location; return l?.href ?? (l?.origin && l?.pathname ? l.origin + l.pathname : ""); };
  let busy = false;
  let lastText = "";
  /** Kế hoạch đã hiện cho user, đang chờ xác nhận (xoá bản nháp / hiển thị: bấm Xác nhận; xoá SP đang bán: gõ số khi chưa một chạm): { kind: "delete" | "publish" | "deleteLive", plan, at }. Chỉ MỘT kế hoạch
   * một lúc (đọc kế hoạch mới thì bỏ kế hoạch cũ); chỉ sống PENDING_MS. */
  let pending = null;
  const PENDING_MS = 3 * 60 * 1000;
  const HEARTBEAT_MS = 10_000;
  /** Mỗi lần prepare / huỷ (của từng việc) tăng lên: prepare đang đọc dở mà bị huỷ thì bỏ kết quả. */
  const prepareTokens = { delete: 0, publish: 0, deleteLive: 0, video: 0 };
  /** Lượt hiển thị bản nháp bằng giao diện (đang chạy trong tab này): running / stopping / progress (chữ gần nhất) / run (trạng thái, lưu sessionStorage). stop() chỉ có tác dụng khi đang chạy. */
  const uiPublish = {
    running: false, stopping: false, progress: null, run: null,
    stop() {
      if (!this.running) return false;
      this.stopping = true;
      if (this.run) { this.run.stopRequested = true; try { globalThis.sessionStorage?.setItem(core.PUBLISH_RUN_KEY, JSON.stringify(this.run)); } catch (_) { /* bỏ qua */ } }
      return true;
    },
  };
  /** Lượt xoá bản nháp bằng giao diện — cùng khuôn uiPublish, khoá sessionStorage riêng (DELETE_RUN_KEY). */
  const uiDelete = {
    running: false, stopping: false, progress: null, run: null,
    stop() {
      if (!this.running) return false;
      this.stopping = true;
      if (this.run) { this.run.stopRequested = true; try { globalThis.sessionStorage?.setItem(core.DELETE_RUN_KEY, JSON.stringify(this.run)); } catch (_) { /* bỏ qua */ } }
      return true;
    },
  };
  const deleteLiveSession = core.createDeleteLiveSession();
  /** Đang có lượt GHI nào chạy (xoá bản nháp / hiển thị / xoá SP đang bán) — chỉ một lượt một lúc. */
  const anyWriteRunning = () => uiDelete.running || uiPublish.running || deleteLiveSession.running;
  const BUSY_MSG = "đang đồng bộ / đang xoá / đang hiển thị — chờ xong";
  const LOCK_LABELS = { sync: "đồng bộ", delete: "xoá bản nháp", publish: "hiển thị bản nháp", deleteLive: "xoá SP đang bán", reconfirm: "xác nhận lại lần xoá SP", attachVideo: "gắn video" };

  /** timeoutMs (tuỳ chọn): quá hạn thì huỷ bằng AbortController và ném lỗi có lý do. KHÔNG truyền (mặc định) = hành vi cũ, không hạn — các luồng đồng bộ / xoá / hiển thị không đổi. */
  const fetchJson = async (url, { timeoutMs = 0 } = {}) => {
    // Chỉ gọi đúng origin Seller Centre (cookie của trang tự đi kèm), không bao giờ gửi cookie đi nơi khác.
    if (!url.startsWith(core.ORIGIN + "/")) throw new Error("URL ngoài Seller Centre");
    const ctl = timeoutMs > 0 ? new AbortController() : null;
    const timer = ctl ? setTimeout(() => ctl.abort(), timeoutMs) : null;
    try {
      const res = await fetch(url, {
        method: "GET",
        credentials: "include",
        headers: { accept: "application/json, text/plain, */*", "caller-source": "local_pc", locale: "vi" },
        ...(ctl ? { signal: ctl.signal } : {}),
      });
      // apiPath = đường dẫn (không query) của lệnh bị từ chối: chỉ để GHÉP chữ báo người dùng (core.describeErr); message giữ nguyên vì nhiều chỗ so sánh nguyên văn.
      if (res.status === 429) throw core.tagApiPath(new Error(core.RATE_LIMIT_MSG), url);
      if (!res.ok) throw core.tagApiPath(new Error(`HTTP ${res.status}`), url);
      return await res.json();                                      // đọc body CÒN trong hạn (timer chỉ tắt sau khi đọc xong)
    } catch (e) {
      if (ctl?.signal.aborted) throw new Error(`quá ${Math.round(timeoutMs / 1000)} giây không có trả lời từ Seller Centre (${url.slice(core.ORIGIN.length).split("?")[0]})`);
      throw e;
    } finally {
      if (timer !== null) clearTimeout(timer);
    }
  };
  /** fetchJson có hạn 30 giây — dùng cho bước gắn video (shop_info / get_product_info / kiểm lại): một lần đọc treo không được giữ cả lượt. */
  const fetchJsonTimed = (url) => fetchJson(url, { timeoutMs: core.VIDEO.fetchTimeoutMs });

  /** Header phụ trang thật gửi (sc-fe-session / sc-fe-ver): lấy được thì gửi theo, không thì thôi (tên nơi lưu là đoán). */
  const pageHeaders = () => {
    const h = {};
    for (const k of ["sc-fe-session", "sc-fe-ver"]) {
      try {
        const v = globalThis.localStorage?.getItem(k) ?? globalThis.sessionStorage?.getItem(k);
        if (typeof v === "string" && v) h[k] = v;
      } catch (_) { /* không đọc được storage */ }
    }
    return h;
  };
  const postJson = core.makePostJson((url, init) => fetch(url, init), pageHeaders);
  // Xoá SP đang bán POST qua cầu nối sang main world của trang (page-bridge.js): header chống bot Af-Ac-Enc-Sz-Token chỉ có ở window.fetch của TRANG.
  const bridgeTimers = { win: globalThis, setTimer: (f, ms) => setTimeout(f, ms), clearTimer: (h) => clearTimeout(h) };
  const bridgePing = core.makeBridgePing(bridgeTimers);                  // bắt tay trước lô 1: page-bridge.js đã nạp chưa
  // Hàm POST qua cầu nối chỉ gửi được ĐÚNG path xoá SP đang bán.
  // Kèm header phụ của trang (sc-fe-session / sc-fe-ver) — cầu nối tự thêm caller-source / locale và chỉ cho qua đúng 4 header này.
  const deleteLivePostJson = core.makeBridgePostJson({ ...bridgeTimers, path: core.API.deleteLive, extraHeaders: pageHeaders });

  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

  // ── Đợt 2c: tải lại trang Seller Centre sau thao tác THÀNH CÔNG trọn vẹn do user bấm (quyết định là hàm thuần core.shouldReloadAfter) ──
  /** Dữ liệu quyết định của từng kết quả trả về (WeakMap để không lẫn vào phản hồi gửi popup). */
  const reloadInputs = new WeakMap();
  const withReload = (out, op, r) => { reloadInputs.set(out, { op, r }); return out; };
  /** Các trường của kết quả ghi theo lô mà shouldReloadAfter cần (+ syncOk / reportedOk / report do từng thao tác thêm). */
  const writeFlags = (r, extra) => ({
    ok: r.ok, sentAny: r.sentAny, stopped: r.stopped, shopChanged: r.shopChanged, failedBatch: r.failedBatch, remainingTotal: r.remainingTotal, totalBatches: r.totalBatches,
    sentBatches: r.sentBatches, remainingIds: r.remainingIds, failedItemIds: (r.failedItems ?? []).map((f) => f.id), requested: r.requested, ...extra,
  });
  /** Quyết định TẠI THỜI ĐIỂM NÀY (sau khi đã nhả khoá, phiên, cờ busy): có tải lại không. */
  const decideReload = (out) => {
    const inp = out && typeof out === "object" ? reloadInputs.get(out) : null;
    if (!inp) return false;
    return core.shouldReloadAfter(inp.op, inp.r, { busy, sessionRunning: anyWriteRunning(), otherPlan: livePending() !== null });
  };
  /** Lưu chữ kết quả vào sessionStorage rồi, sau RELOAD_DELAY_MS, tải lại — trừ khi lúc đó lại đang bận / có kế hoạch chờ (khi đó bỏ cả chữ đã lưu). */
  /** Đã gọi lệnh tải lại trang: trang đang tải lại → mọi thao tác (kể cả từ popup) từ chối NGAY, không lấy khoá. */
  let reloadingNow = false;
  const RELOADING_MSG = "Trang đang tải lại — chờ vài giây rồi thao tác lại";
  /** Hẹn giờ tải lại DUY NHẤT đang chờ (thao tác mới xong trong lúc chờ thì huỷ cái cũ, đặt cái mới) + các `at` của những mục chữ do chuỗi hẹn giờ này lưu (để gặp bận chỉ xoá chữ của mình). */
  let reloadTimer = null;
  let myNoteAts = [];
  let lastNoteAt = 0;
  const readNotes = () => { try { return globalThis.sessionStorage?.getItem(core.RELOAD_NOTE_KEY) ?? null; } catch (_) { return null; } };
  const scheduleReload = (out) => {
    const inp = reloadInputs.get(out);
    const at = Math.max(Date.now(), lastNoteAt + 1);                     // mỗi mục một `at` riêng (hai thao tác trong cùng mili giây vẫn phân biệt được)
    lastNoteAt = at;
    // Nối với chữ của thao tác trước chưa kịp tải lại (tối đa vài kết quả gần nhất, còn hạn), không đè.
    try { globalThis.sessionStorage?.setItem(core.RELOAD_NOTE_KEY, core.packReloadNote({ text: out.text, op: inp?.op }, at, readNotes())); myNoteAts.push(at); } catch (_) { /* không lưu được: vẫn tải lại, chỉ mất chữ */ }
    if (reloadTimer !== null) clearTimeout(reloadTimer);                  // chỉ giữ MỘT hẹn giờ
    reloadTimer = setTimeout(() => {
      reloadTimer = null;
      if (busy || anyWriteRunning() || livePending() !== null) {          // lúc hẹn giờ lại bận / có kế hoạch chờ: bỏ tải lại, xoá chữ CỦA MÌNH (mục khác trong sessionStorage giữ nguyên)
        try {
          const left = core.removeReloadNotes(readNotes(), myNoteAts, Date.now());
          if (left === null) globalThis.sessionStorage?.removeItem(core.RELOAD_NOTE_KEY); else globalThis.sessionStorage?.setItem(core.RELOAD_NOTE_KEY, left);
        } catch (_) { /* bỏ qua */ }
        myNoteAts = [];
        return;
      }
      myNoteAts = [];
      try { globalThis.location.reload(); reloadingNow = true; } catch (_) { /* không tải lại được: thôi — cờ chỉ đặt khi lệnh tải lại đã gọi được */ }
    }, core.RELOAD_DELAY_MS);
  };
  /** Thao tác bấm từ nút nổi (không có sendResponse): xong thì quyết định tải lại. */
  const afterAction = (out) => { if (decideReload(out)) scheduleReload(out); return out; };
  /** ĐƯỜNG CHUNG của MỌI nút nổi chạy một thao tác (Đồng bộ, Xác nhận hiển thị / xoá bản nháp / xoá SP, Xác nhận lại): chạy → quyết định tải lại bằng cùng shouldReloadAfter. Nút nổi KHÔNG được gọi
   * thẳng run / confirm* / reconfirm* — luôn qua đây (có test tĩnh trong extension-files.test.mjs) để không sót nút. */
  const floatAction = async (fn) => afterAction(await fn());
  /** Thao tác nhận lệnh từ popup: nhả xong → sendResponse (kèm reloading:true nếu sẽ tải lại) → lưu kết quả → hẹn tải lại. */
  const respond = (promise, sendResponse) => promise.then((out) => {
    const will = decideReload(out);
    sendResponse(will ? { ...out, reloading: true } : out);
    if (will) scheduleReload(out);
  });
  /** Sau khi tải lại: còn chữ kết quả ≤ 2 phút thì hiện lại trong ô kết quả (thêm "(đã tải lại trang)"), luôn xoá khỏi sessionStorage. Không tự chạy thao tác nào. */
  const showSavedResult = () => {
    let raw = null;
    try { raw = globalThis.sessionStorage?.getItem(core.RELOAD_NOTE_KEY) ?? null; } catch (_) { raw = null; }
    try { globalThis.sessionStorage?.removeItem(core.RELOAD_NOTE_KEY); } catch (_) { /* bỏ qua */ }
    const note = core.unpackReloadNote(raw, Date.now());
    if (note) render(`${note.text}\n(đã tải lại trang)`);
  };
  const send = (msg) => chrome.runtime.sendMessage(msg);
  const logTo = (lines) => (line) => { lines.push(line); console.log("[seller-sync]", line); render(line); };

  /** Khoá chung giữa các tab (background): đang có tab khác đồng bộ / xoá / hiển thị thì từ chối. Có heartbeat; mất khoá (hết hạn) giữa chừng thì Dừng. */
  /** Câu báo khi khoá đang do người khác giữ. sameTab (chỉ lượt gắn video của CHÍNH tab này) → "tab này đang …". */
  const heldMsg = (h) => {
    const what = `${LOCK_LABELS[h.kind] ?? "đồng bộ"}, ${Math.round((h.ageMs ?? 0) / 1000)} giây trước`;
    return h.sameTab ? `tab này đang ${LOCK_LABELS[h.kind] ?? "chạy việc khác"} (${Math.round((h.ageMs ?? 0) / 1000)} giây trước) — chờ xong hoặc bấm Dừng` : `đang chạy ở tab khác (${what}) — chờ tab đó xong`;
  };
  const acquireLock = async (kind, { resume = false } = {}) => {
    let r;
    try { r = await send({ type: "SELLER_LOCK_ACQUIRE", kind, ...(resume ? { resume: true } : {}) }); } catch (e) { r = { ok: false, error: e?.message || String(e) }; }
    if (!r?.ok) {
      const h = r?.holder;
      if (h) {
        return {
          ok: false,
          error: heldMsg(h),
        };
      }
      // Background trả { ok:false, error } (nhánh catch ở trên) hoặc { kind:"bad", reason } (background.js); r null/undefined = không có trả lời.
      let why = r == null ? "background không trả lời"
        : (r.error || r.reason || `background trả lời lạ: ${JSON.stringify(r).slice(0, 200)}`);
      // "lệnh lạ" = background không biết SELLER_LOCK_ACQUIRE → service worker bản cũ.
      if (String(why).includes("lệnh lạ")) why += " — extension có thể đang chạy bản cũ: vào chrome://extensions bấm ↻ tải lại Shopee Seller Sync rồi F5 tab Seller Centre";
      return { ok: false, error: `không lấy được khoá chung giữa các tab (${why})` };
    }
    const timer = setInterval(() => {
      send({ type: "SELLER_LOCK_HEARTBEAT", token: r.token }).then((x) => {
        if (!x?.ok) { console.log("[seller-sync] mất khoá chung giữa các tab — dừng xoá / hiển thị nếu đang chạy"); uiDelete.stop(); uiPublish.stop(); deleteLiveSession.stop(); }
      }).catch(() => {});
    }, HEARTBEAT_MS);
    return { ok: true, release: async () => { clearInterval(timer); await send({ type: "SELLER_LOCK_RELEASE", token: r.token }).catch(() => {}); } };
  };

  const describe = (r) => {
    if (!r.ok) return `✗ Không đồng bộ: ${r.error}${r.pushed ? "" : " (chưa gửi gì lên Hub)"}`;
    const s = r.snapshot.stats;
    const secs = ((r.snapshot.finishedAt - r.snapshot.startedAt) / 1000).toFixed(1);
    return `✓ Đã đồng bộ ${r.snapshot.shopName ?? ""} (shop_id ${r.snapshot.shopId}): ${s.live} đang hoạt động, ${s.draft} bản nháp` +
      (s.violation || s.reviewing ? `, ${s.violation ?? 0} vi phạm, ${s.reviewing ?? 0} chờ duyệt` : "") +
      (s.unreadable ? `, ${s.unreadable} không đọc được` : "") + (s.noSku ? `, ${s.noSku} không có SKU` : "") +
      ((r.snapshot.extraLists ?? []).some((l) => !l.ok) ? ` (BỎ qua danh sách: ${r.snapshot.extraLists.filter((l) => !l.ok).map((l) => l.key).join(", ")} — xem console)` : "") +
      `; Hub đánh dấu ${r.push?.response?.gone ?? 0} SP không còn · ${secs} giây`;
  };

  /** Đọc lại SPC_CDS mới nhất từ background (phòng trường hợp SPA Seller Centre vừa xoay/cấp lại cookie sau bước chuyển quyền Subaccount). */
  const readFreshCds = async () => {
    try { return (await send({ type: "SELLER_SYNC_COOKIES" }))?.cds ?? null; } catch (_) { return null; }
  };

  /** Một lượt đồng bộ (không đụng cờ busy / khoá — người gọi giữ). */
  /** rateLimitRetry:false = đồng bộ lại SAU một việc khác (xoá / hiển thị / gắn video): KHÔNG chờ 429 tại chỗ (các luồng đó có luật 429 riêng, giữ khoá / trạng thái lâu thì hại). */
  const syncOnce = async (lines, { rateLimitRetry = true } = {}) => {
    const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
    const r = await core.syncAndPush({
      fetchJson, cds: cookies?.cds, getCds: readFreshCds, shopUserId: cookies?.shopUserId, sleep, log: logTo(lines), rateLimitRetry, progress: (p) => render(p.text),   // chờ 429: chữ tiến độ mới ⇒ app-drive syncStatus ⇒ gói sellerAppTienDo
    }, (snapshot) => {
      render(`Đã đọc ${snapshot.items.length} SP — đang gửi Hub…`);
      return send({ type: "SELLER_SYNC_PUSH", snapshot });
    });
    if (!r.pushed) await send({ type: "SELLER_SYNC_FAILED", error: r.error }).catch(() => {});
    return r;
  };

  const run = async () => {
    if (reloadingNow) { render(`✗ ${RELOADING_MSG}`); return { ok: false, error: RELOADING_MSG }; }
    if (busy) return { ok: false, error: BUSY_MSG };
    busy = true;
    render("Đang đọc danh sách SP…");
    const lines = [];
    let lock = null;
    try {
      lock = await acquireLock("sync");
      if (!lock.ok) { const text = `✗ ${lock.error}`; render(text); return { ok: false, error: lock.error, text }; }
      const r = await syncOnce(lines);
      const text = describe(r);
      render(text);
      return withReload({ ok: r.ok, text, log: lines }, "sync", { ok: r.ok });
    } catch (e) {
      const text = `✗ Lỗi: ${e?.message || e}`;
      render(text);
      return { ok: false, text, log: lines };
    } finally {
      await lock?.release?.();
      busy = false;
      render();
    }
  };

  // ── Xoá bản nháp — LÁI GIAO DIỆN Seller Centre (không POST delete_product; API prepareDeleteDrafts / deleteDrafts chỉ còn cho test gọi thẳng) ──
  // Ở trang Bản nháp: chọn sản phẩm trên list → bấm nút "Xóa" của thanh dưới → hộp thoại → Shopee tải lại / làm mới → lặp tới khi hết. Không bấm Ẩn, không bấm Hiển thị.

  const DELETE_PREPARE_TEXT = "Sẽ tự chọn sản phẩm trên trang Bản nháp rồi bấm nút «Xóa» của Shopee, lặp tới khi hết. Không hoàn tác được. Bấm Xác nhận để bắt đầu.";
  const DELETE_NOTHING_TEXT = "Shop không có bản nháp nào để xoá.";
  let deletePlanSeq = 0;
  const newDeletePlanId = () => `d${++deletePlanSeq}-${Date.now().toString(36)}-${Math.floor(Math.random() * 1e9).toString(36)}`;
  const deleteSummaryOf = (plan) => ({ planId: plan.planId, text: plan.text || DELETE_PREPARE_TEXT });

  const readDeleteRun = () => {
    try { return core.parseDeleteRun(globalThis.sessionStorage?.getItem(core.DELETE_RUN_KEY) ?? null, Date.now()); } catch (_) { return null; }
  };
  const writeDeleteRun = (run) => { try { globalThis.sessionStorage?.setItem(core.DELETE_RUN_KEY, JSON.stringify(run)); } catch (_) { /* không lưu được: lượt vẫn chạy, chỉ mất khả năng chạy tiếp sau tải lại */ } };
  const clearDeleteRun = () => { try { globalThis.sessionStorage?.removeItem(core.DELETE_RUN_KEY); } catch (_) { /* bỏ qua */ } };

  /** Bước 1: chỉ hiện hộp xác nhận — KHÔNG đọc list qua API, KHÔNG đòi gõ số. Giữ planId chờ bấm Xác nhận. */
  const prepareDelete = async () => {
    if (reloadingNow) { render(`✗ ${RELOADING_MSG}`); return { ok: false, error: RELOADING_MSG }; }
    if (busy || anyWriteRunning()) { render(`✗ ${BUSY_MSG}`); return { ok: false, error: BUSY_MSG }; }
    prepareTokens.delete++;
    const plan = { planId: newDeletePlanId(), text: DELETE_PREPARE_TEXT };
    pending = { kind: "delete", plan, at: Date.now() };
    const summary = deleteSummaryOf(plan);
    render(summary.text);
    return { ok: true, empty: false, summary };
  };

  /** Huỷ. Đang xoá (kể cả vừa bấm Xác nhận) → chuyển thành Dừng: không bấm thêm. */
  const cancelDelete = () => {
    if (uiDelete.running) {
      uiDelete.stop();
      const text = "Đang xoá — Huỷ đã chuyển thành Dừng xoá (vòng đang bấm dở sẽ chạy xong, không bấm thêm).";
      render(text);
      return { ok: true, stopping: true, text };
    }
    prepareTokens.delete++;
    if (pending?.kind === "delete") pending = null;
    render("Đã huỷ — không xoá gì.");
    return { ok: true, stopping: false, text: "Đã huỷ — không xoá gì." };
  };

  const DELETE_SYNC_RETRY_MS = 90_000;
  const DELETE_SYNC_RETRIES = 2;
  const DELETE_RESULT_KEY = globalThis.__shopeeSellerAppDrive?.DELETE_RESULT_KEY ?? "seller-sync-appdrive-delete-result";
  let deleteFinalizing = false;
  const writeDeleteResult = (res) => {
    try { globalThis.sessionStorage?.setItem(DELETE_RESULT_KEY, JSON.stringify({ done: true, at: Date.now(), ...res })); } catch (_) { /* bỏ qua */ }
  };

  /**
   * Chạy lượt xoá `run` trên trang Bản nháp này (đã giữ khoá `lock` loại "delete"). KHÔNG hẹn location.reload sau lượt.
   * List trống ngay từ đầu → nothing. Đã bấm Xóa ít nhất một lần → đồng bộ lại Hub (429 thì chờ 90 giây, tối đa 2 lần).
   */
  const startDeleteRun = (run, lock) => {
    uiDelete.running = true;
    uiDelete.stopping = uiDelete.stopping || run.stopRequested === true;
    if (uiDelete.stopping) run.stopRequested = true;
    uiDelete.run = run;
    busy = true;
    uiDelete.progress = uiDelete.progress ?? "Đang xoá bằng giao diện Seller Centre…";
    render(uiDelete.progress);
    return (async () => {
      const lines = [];
      const ui = core.makeDraftListUi({ document: globalThis.document });
      let end;
      try {
        end = await core.runDeleteUi({
          ui, sleep, now: () => Date.now(), random: Math.random, aborted: () => uiDelete.stopping, save: writeDeleteRun,
          log: (l) => { lines.push(l); console.log("[seller-sync]", l); }, progress: (t) => { uiDelete.progress = t; render(t); },
        }, run);
      } catch (e) {
        end = { ok: false, stopped: false, reason: `lỗi: ${e?.message || e}` };
      }
      deleteFinalizing = true;
      clearDeleteRun();
      uiDelete.running = false;
      uiDelete.stopping = false;
      uiDelete.progress = null;
      uiDelete.run = null;
      let after = null;
      try { after = ui.draftCount(); } catch (_) { after = null; }
      const nothing = end.ok === true && end.stopped !== true && run.clicks === 0 && run.removed === 0;
      let text = nothing ? DELETE_NOTHING_TEXT : core.buildDeleteUiSummary(run, end, after);
      try {
        if (run.clicks > 0) {
          render(`${text}\nĐang đồng bộ lại lên Hub…`);
          const isLimited = (x) => String(x?.error ?? x?.message ?? x ?? "").includes(core.RATE_LIMIT_MSG);
          let last = null;
          for (let attempt = 0; attempt <= DELETE_SYNC_RETRIES; attempt++) {
            if (attempt > 0) { render(`${text}
Shopee đang giới hạn tần suất — chờ ${DELETE_SYNC_RETRY_MS / 1000} giây rồi đồng bộ lại…`); await sleep(DELETE_SYNC_RETRY_MS); render(`${text}
Đang đồng bộ lại lên Hub…`); }
            try { last = { r: await syncOnce(lines, { rateLimitRetry: false }) }; } catch (e) { last = { e }; }
            if (last.r ? last.r.ok || !isLimited(last.r) : !isLimited(last.e)) break;
          }
          text += last.r ? "\n" + describe(last.r) : `\n✗ Đồng bộ lại lỗi: ${last.e?.message || last.e}`;
          if (last.r ? !last.r.ok && isLimited(last.r) : isLimited(last.e)) text += "\nChưa đồng bộ lên Hub — vài phút nữa bấm 'Đồng bộ SP'.";
        }
      } finally {
        writeDeleteResult({
          ok: Boolean(end.ok) && end.stopped !== true, nothing, stopped: Boolean(end.stopped), reason: end.reason ?? null, text, count: nothing ? 0 : run.removed,
        });
        deleteFinalizing = false;
        await lock?.release?.();
        busy = false;
        render(text);
      }
      return { ok: Boolean(end.ok), nothing, stopped: Boolean(end.stopped), text, log: lines, count: nothing ? 0 : run.removed };
    })();
  };

  /** Bước 2: đúng planId thì lấy khoá `delete`. Chưa ở trang Bản nháp → chuyển tới đó và chạy tiếp sau tải lại. Đang ở trang thì chạy runDeleteUi. Không gõ số. */
  const confirmDelete = async (planId) => {
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning()) return refuse({ error: BUSY_MSG });
    const cur = livePending();
    if (cur?.kind !== "delete") {
      return refuse({ error: "kế hoạch xoá đã quá hạn (3 phút) hoặc chưa có — bấm \"Xoá bản nháp\" để bắt đầu lại" });
    }
    if (typeof planId !== "string" || planId !== cur.plan.planId) {
      return refuse({ stalePlan: true, error: "kế hoạch đang hiện trên màn hình không phải kế hoạch hiện tại — không xoá gì; bấm lại \"Xoá bản nháp\" rồi xác nhận" });
    }
    busy = true;
    uiDelete.running = true;
    uiDelete.stopping = false;
    uiDelete.progress = "Đang chuẩn bị xoá…";
    render(uiDelete.progress);
    const reset = () => { uiDelete.running = false; uiDelete.stopping = false; uiDelete.progress = null; uiDelete.run = null; busy = false; };
    let lock = null;
    try {
      lock = await acquireLock("delete");
      if (!lock.ok) { const text = `✗ ${lock.error}`; reset(); render(text); return { ok: false, error: lock.error, text }; }
      pending = null;
      if (uiDelete.stopping) { await lock.release(); reset(); const text = "Đã dừng: chưa bấm gì — không xoá gì."; render(text); return { ok: true, stopped: true, text }; }
      let shopId = null;
      try { shopId = (await send({ type: "SELLER_SYNC_COOKIES" }))?.shopUserId ?? null; } catch (_) { shopId = null; }
      const run = core.newDeleteRun(Date.now(), shopId);
      if (!core.isDraftListUrl(globalThis.location?.href)) {
        run.navigating = true;
        writeDeleteRun(run);
        await lock.release();
        lock = null;
        try {
          globalThis.location.assign(core.DRAFT_LIST_URL);
        } catch (e) {
          clearDeleteRun();
          reset();
          const text = `✗ Không chuyển được tới trang Bản nháp (${e?.message || e}) — mở trang Bản nháp rồi bấm lại.`;
          render(text);
          return { ok: false, error: text, text };
        }
        reloadingNow = true;
        reset();
        const text = "Đang chuyển tới trang Bản nháp — sẽ tự bắt đầu xoá khi trang tải xong.";
        render(text);
        return { ok: true, navigating: true, text };
      }
      writeDeleteRun(run);
      const l = lock;
      lock = null;
      startDeleteRun(run, l).catch(() => {});
      return { ok: true, started: true, text: "Đã bắt đầu xoá bằng giao diện Seller Centre — theo dõi ở bảng nổi; bấm Dừng xoá để dừng." };
    } catch (e) {
      pending = null;
      await lock?.release?.();
      reset();
      const text = `✗ Lỗi: ${e?.message || e}`;
      render(text);
      return { ok: false, text };
    }
  };

  /** Sau tải lại: trạng thái xoá còn hạn (≤ 30 phút) và URL đúng trang Bản nháp → lấy lại khoá delete (resume cùng tab) và chạy tiếp. Không ở trang Bản nháp → bỏ trạng thái, ghi thất bại. */
  const resumeUiDelete = async () => {
    let raw = null;
    try { raw = globalThis.sessionStorage?.getItem(core.DELETE_RUN_KEY) ?? null; } catch (_) { raw = null; }
    if (raw === null) return;
    const run = readDeleteRun();
    if (!run) { clearDeleteRun(); return; }
    if (!core.isDraftListUrl(globalThis.location?.href)) {
      const msg = "Lượt xoá bị bỏ: tab không còn ở trang Bản nháp.";
      writeDeleteResult({ ok: false, nothing: false, stopped: false, reason: msg, text: msg, count: run.removed ?? 0 });
      clearDeleteRun();
      render(msg);
      return;
    }
    if (run.stopRequested) {
      const msg = "Đã dừng lượt xoá (theo yêu cầu trước khi trang tải lại).";
      writeDeleteResult({ ok: false, nothing: false, stopped: true, reason: msg, text: msg, count: run.removed ?? 0 });
      clearDeleteRun();
      render(msg);
      return;
    }
    busy = true;
    uiDelete.running = true;
    uiDelete.progress = `Đang tiếp tục xoá sau khi trang tải lại (vòng ${run.round}, đã bấm ${run.clicks} lần)…`;
    render(uiDelete.progress);
    const lock = await acquireLock("delete", { resume: true });
    if (!lock.ok) {
      const msg = `✗ Dừng xoá: ${lock.error}`;
      writeDeleteResult({ ok: false, nothing: false, stopped: false, reason: lock.error, text: msg, count: run.removed ?? 0 });
      clearDeleteRun();
      uiDelete.running = false; uiDelete.progress = null; busy = false;
      render(msg);
      return;
    }
    run.navigating = false;
    writeDeleteRun(run);
    startDeleteRun(run, lock).catch(() => {});
  };

  const progressText = (p) => p?.text ?? "";

  /** Nút "Dừng xoá": đang chạy → dừng vòng, không bấm thêm. Còn trạng thái chờ chạy tiếp → bỏ nó. */
  const stopDelete = () => {
    if (uiDelete.stop()) {
      render(uiDelete.progress ? `Đang dừng… ${uiDelete.progress}` : "Đang dừng…");
      return { ok: true, text: "Đã nhận lệnh dừng — vòng đang bấm dở chạy xong rồi dừng." };
    }
    if (readDeleteRun()) { clearDeleteRun(); render("Đã bỏ lượt xoá đang chờ chạy tiếp."); return { ok: true, text: "Đã bỏ lượt xoá đang chờ chạy tiếp." }; }
    return { ok: false, text: "Không có lượt xoá nào đang chạy." };
  };

  /** Kế hoạch còn hiệu lực (chưa quá hạn) hay null — dọn luôn kế hoạch quá hạn. */
  const livePending = () => {
    if (pending && Date.now() - pending.at > PENDING_MS) pending = null;
    return pending;
  };

  const deleteStatus = () => {
    const p = livePending();
    return {
      running: uiDelete.running || deleteFinalizing, stopping: uiDelete.stopping, progress: uiDelete.running || deleteFinalizing ? (uiDelete.progress ?? "Đang xoá…") : null,
      pending: p?.kind === "delete" ? deleteSummaryOf(p.plan) : null,
    };
  };

  // ── Hiển thị bản nháp — LÁI GIAO DIỆN Seller Centre (KHÔNG gọi API hiển thị: dù nghỉ 5–10 giây Shopee vẫn trả HTTP 429) ──
  // Ở trang Bản nháp: tick "Chọn tất cả" → bấm nút "Hiển thị" của Shopee → Shopee tải lại / làm mới danh sách → lặp lại tới khi hết. Phần thuần (bộ chuyển DOM, một vòng, vòng lặp)
  // nằm trong sync-core.js; ở đây chỉ nối dây: sessionStorage (trạng thái sống qua lần tải lại trang), khoá chung giữa các tab, hiển thị, đồng bộ Hub cuối lượt.

  const PUBLISH_PREPARE_TEXT = "Sẽ tự tick \"Chọn tất cả\" rồi bấm \"Hiển thị\" của Shopee trên trang Bản nháp, lặp lại sau mỗi lần trang tải lại cho tới khi hết bản nháp hiển thị được. Bấm Xác nhận để bắt đầu.";
  let publishPlanSeq = 0;
  const newPublishPlanId = () => `p${++publishPlanSeq}-${Date.now().toString(36)}-${Math.floor(Math.random() * 1e9).toString(36)}`;
  const publishSummaryOf = (plan) => ({ planId: plan.planId, text: `${PUBLISH_PREPARE_TEXT}
${core.publishQuotaText(plan.quota ?? null)}`, count: null, skippedCount: 0, skippedPreview: [], shopName: null, shopId: null });

  /** Trạng thái lượt hiển thị trong sessionStorage của TAB (sống qua tải lại trang). Trả null nếu không có / quá 30 phút không hoạt động / sai dạng. */
  const readPublishRun = () => {
    try { return core.parsePublishRun(globalThis.sessionStorage?.getItem(core.PUBLISH_RUN_KEY) ?? null, Date.now()); } catch (_) { return null; }
  };
  const writePublishRun = (run) => { try { globalThis.sessionStorage?.setItem(core.PUBLISH_RUN_KEY, JSON.stringify(run)); } catch (_) { /* không lưu được: lượt vẫn chạy, chỉ mất khả năng chạy tiếp sau tải lại */ } };
  const clearPublishRun = () => { try { globalThis.sessionStorage?.removeItem(core.PUBLISH_RUN_KEY); } catch (_) { /* bỏ qua */ } };

  /** Bước 1: chỉ hiện hộp xác nhận — KHÔNG đọc gì qua API, KHÔNG đụng trang. Giữ kế hoạch chờ bấm Xác nhận (planId như cũ). */
  const preparePublish = async () => {
    if (reloadingNow) { render(`✗ ${RELOADING_MSG}`); return { ok: false, error: RELOADING_MSG }; }
    if (busy || anyWriteRunning()) { render(`✗ ${BUSY_MSG}`); return { ok: false, error: BUSY_MSG }; }
    prepareTokens.publish++;
    // Đọc giới hạn shop MỘT lần (chỉ đọc): hết suất → không cho xác nhận; không đọc được → vẫn cho (dựa vào nút Hiển thị của Shopee).
    let quota = null;
    try { const c = await send({ type: "SELLER_SYNC_COOKIES" }); quota = await core.readPublishQuota(fetchJson, c?.cds); } catch (_) { quota = null; }
    if (quota?.ok && quota.left <= 0) {
      const text = core.publishQuotaText(quota);
      render(text);
      return { ok: true, empty: true, text };
    }
    const plan = { planId: newPublishPlanId(), quota };
    pending = { kind: "publish", plan, at: Date.now() };
    const summary = publishSummaryOf(plan);
    render(summary.text);
    return { ok: true, empty: false, summary };
  };

  /** Huỷ. Đang hiển thị (kể cả vừa bấm Xác nhận) → chuyển thành Dừng: không báo "không hiển thị gì" khi đã bắt đầu. */
  const cancelPublish = () => {
    if (uiPublish.running) {
      uiPublish.stop();
      const text = "Đang hiển thị — Huỷ đã chuyển thành Dừng hiển thị (vòng đang bấm dở sẽ chạy xong, không bấm thêm).";
      render(text);
      return { ok: true, stopping: true, text };
    }
    prepareTokens.publish++;
    if (pending?.kind === "publish") pending = null;
    render("Đã huỷ — không hiển thị gì.");
    return { ok: true, stopping: false, text: "Đã huỷ — không hiển thị gì." };
  };

  /**
   * Chạy lượt hiển thị `run` trên trang Bản nháp này (đã giữ khoá `lock` loại "publish"): vòng lặp core.runPublishUi → xoá trạng thái → GHI KẾT QUẢ NGAY (app đọc được, không chờ Hub) → đồng bộ lại Hub (nếu đã bấm lần nào) → nhả khoá → hiện tóm tắt.
   * KHÔNG hẹn tải lại trang sau lượt này (không có withReload / scheduleReload): chính lượt này đã đi qua nhiều lần tải lại của Shopee. Trả Promise (người gọi không cần await).
   */
  const PUBLISH_SYNC_RETRY_MS = 90_000;
  const PUBLISH_SYNC_RETRIES = 2;
  const PUBLISH_RESULT_KEY = globalThis.__shopeeSellerAppDrive?.PUBLISH_RESULT_KEY ?? "seller-sync-appdrive-publish-result";
  let publishFinalizing = false;
  /** Dừng lúc đang đồng bộ Hub sau khi vòng UI đã xong. uiPublish.running lúc đó đã false nên không dùng được cờ stopping. */
  let publishSyncAbort = false;
  /** Cắt vòng chờ 90 giây: resolve lời hứa đang ngủ + clearTimeout. */
  let publishSyncWait = null;
  const writePublishResult = (res) => {
    try { globalThis.sessionStorage?.setItem(PUBLISH_RESULT_KEY, JSON.stringify({ done: true, at: Date.now(), ...res })); } catch (_) { /* bỏ qua */ }
  };
  const choDongBoPublish = (ms) => new Promise((resolve) => {
    if (publishSyncAbort) { resolve(); return; }
    const timer = setTimeout(() => { publishSyncWait = null; resolve(); }, ms);
    publishSyncWait = () => { clearTimeout(timer); publishSyncWait = null; resolve(); };
  });
  const catChoDongBoPublish = () => {
    publishSyncAbort = true;
    const giai = publishSyncWait;
    publishSyncWait = null;
    giai?.();
  };
  const startPublishRun = (run, lock) => {
    uiPublish.running = true;
    uiPublish.stopping = uiPublish.stopping || run.stopRequested === true;     // Dừng / Huỷ bấm lúc đang lấy khoá (trước khi có run) vẫn có tác dụng
    if (uiPublish.stopping) run.stopRequested = true;
    uiPublish.run = run;
    busy = true;
    uiPublish.progress = uiPublish.progress ?? "Đang hiển thị bằng giao diện Seller Centre…";
    render(uiPublish.progress);
    return (async () => {
      const lines = [];
      const ui = core.makeDraftListUi({ document: globalThis.document });
      let end;
      try {
        end = await core.runPublishUi({
          ui, sleep, now: () => Date.now(), random: Math.random, aborted: () => uiPublish.stopping, save: writePublishRun,
          log: (l) => { lines.push(l); console.log("[seller-sync]", l); }, progress: (t) => { uiPublish.progress = t; render(t); },
        }, run);
      } catch (e) {
        end = { ok: false, stopped: false, reason: `lỗi: ${e?.message || e}` };
      }
      publishFinalizing = true;
      publishSyncAbort = false;
      clearPublishRun();
      uiPublish.running = false;
      uiPublish.stopping = false;
      uiPublish.progress = null;
      uiPublish.run = null;
      let after = null;
      try { after = ui.draftCount(); } catch (_) { after = null; }
      const ket = { ok: Boolean(end.ok), stopped: Boolean(end.stopped), reason: end.reason ?? null };
      let text = core.buildPublishUiSummary(run, end, after);
      // App đang hỏi publishStatus: ghi xong TRƯỚC đồng bộ Hub. Gói sau (nếu có) vẫn done và at mới hơn, không lùi.
      writePublishResult({ ...ket, text });
      try {
        // Đã bấm Hiển thị ít nhất một lần → đồng bộ lại để Hub thấy trạng thái thật. Không giữ lượt app (kết quả đã ghi).
        if (run.clicks > 0 && !publishSyncAbort) {
          render(`${text}\nĐang đồng bộ lại lên Hub…`);
          // Vừa lái giao diện hàng chục phút rồi đọc cả live_all + bản nháp → hay bị Shopee trả 429: chờ 90 giây rồi đồng bộ lại, tối đa 2 lần (vẫn giữ khoá publish). Dừng thì cắt vòng chờ.
          const isLimited = (x) => String(x?.error ?? x?.message ?? x ?? "").includes(core.RATE_LIMIT_MSG);
          let last = null;
          for (let attempt = 0; attempt <= PUBLISH_SYNC_RETRIES && !publishSyncAbort; attempt++) {
            if (attempt > 0) { render(`${text}
Shopee đang giới hạn tần suất — chờ ${PUBLISH_SYNC_RETRY_MS / 1000} giây rồi đồng bộ lại…`); await choDongBoPublish(PUBLISH_SYNC_RETRY_MS); if (publishSyncAbort) break; render(`${text}
Đang đồng bộ lại lên Hub…`); }
            try { last = { r: await syncOnce(lines, { rateLimitRetry: false }) }; } catch (e) { last = { e }; }
            if (publishSyncAbort) break;
            if (last.r ? last.r.ok || !isLimited(last.r) : !isLimited(last.e)) break;
          }
          if (!publishSyncAbort && last) {
            text += last.r ? "\n" + describe(last.r) : `\n✗ Đồng bộ lại lỗi: ${last.e?.message || last.e}`;
            if (last.r ? !last.r.ok && isLimited(last.r) : isLimited(last.e)) text += "\nChưa đồng bộ lên Hub — vài phút nữa bấm 'Đồng bộ SP'.";
            writePublishResult({ ...ket, text });
          }
        }
      } finally {
        publishFinalizing = false;
        publishSyncAbort = false;
        publishSyncWait = null;
        await lock?.release?.();
        busy = false;
        render(text);
      }
      return { ok: Boolean(end.ok), stopped: Boolean(end.stopped), text, log: lines };
    })();
  };

  /** Bước 2: user bấm Xác nhận cho kế hoạch `planId` (kế hoạch khác / quá hạn bị từ chối). Lấy khoá chung, lưu trạng thái, chuyển tới trang Bản nháp nếu chưa ở đó; rồi chạy vòng lặp (không chờ xong). */
  const confirmPublish = async (planId) => {
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning()) return refuse({ error: BUSY_MSG });
    const cur = livePending();
    if (cur?.kind !== "publish") {
      return refuse({ error: "kế hoạch hiển thị đã quá hạn (3 phút) hoặc chưa có — bấm \"Hiển thị bản nháp\" để bắt đầu lại" });
    }
    if (typeof planId !== "string" || planId !== cur.plan.planId) {
      return refuse({ stalePlan: true, error: "kế hoạch đang hiện trên màn hình không phải kế hoạch hiện tại — không hiển thị gì; bấm lại \"Hiển thị bản nháp\" rồi xác nhận" });
    }
    busy = true;
    uiPublish.running = true;                      // cờ có NGAY (trước mọi await): Huỷ / Dừng bấm ngay sau Xác nhận vẫn có tác dụng
    uiPublish.stopping = false;
    uiPublish.progress = "Đang chuẩn bị hiển thị…";
    render(uiPublish.progress);
    const reset = () => { uiPublish.running = false; uiPublish.stopping = false; uiPublish.progress = null; uiPublish.run = null; busy = false; };
    let lock = null;
    try {
      lock = await acquireLock("publish");
      if (!lock.ok) { const text = `✗ ${lock.error}`; reset(); render(text); return { ok: false, error: lock.error, text }; }
      pending = null;
      if (uiPublish.stopping) { await lock.release(); reset(); const text = "Đã dừng: chưa bấm gì — không hiển thị gì."; render(text); return { ok: true, stopped: true, text }; }
      let shopId = null;
      try { shopId = (await send({ type: "SELLER_SYNC_COOKIES" }))?.shopUserId ?? null; } catch (_) { shopId = null; }
      const run = core.newPublishRun(Date.now(), shopId);
      try {                                          // đọc LẠI (mới) giới hạn shop lúc bắt đầu; không đọc được = không biết (null), không phải lỗi
        const c = await send({ type: "SELLER_SYNC_COOKIES" });
        const q = await core.readPublishQuota(fetchJson, c?.cds);
        if (q.ok) { run.quota = { limit: q.limit, used: q.used, left: q.left, at: Date.now() }; run.quotaBase = 0; }
      } catch (_) { run.quota = null; }
      if (!core.isDraftListUrl(globalThis.location?.href)) {
        // Chưa ở trang Bản nháp: lưu trạng thái, nhả khoá (trang sắp chết), chuyển trang — bản chạy tiếp ở trang mới lấy lại khoá rồi vào vòng lặp.
        run.navigating = true;
        writePublishRun(run);
        await lock.release();
        lock = null;
        try {
          globalThis.location.assign(core.DRAFT_LIST_URL);
        } catch (e) {
          clearPublishRun();
          reset();
          const text = `✗ Không chuyển được tới trang Bản nháp (${e?.message || e}) — mở trang Bản nháp rồi bấm lại.`;
          render(text);
          return { ok: false, error: text, text };
        }
        reloadingNow = true;
        reset();
        const text = "Đang chuyển tới trang Bản nháp — sẽ tự bắt đầu hiển thị khi trang tải xong.";
        render(text);
        return { ok: true, navigating: true, text };
      }
      writePublishRun(run);
      const l = lock;
      lock = null;                                 // quyền giữ khoá chuyển cho startPublishRun
      startPublishRun(run, l).catch(() => {});
      return { ok: true, started: true, text: "Đã bắt đầu hiển thị bằng giao diện Seller Centre — theo dõi ở bảng nổi; bấm Dừng hiển thị để dừng." };
    } catch (e) {
      pending = null;
      await lock?.release?.();
      reset();
      const text = `✗ Lỗi: ${e?.message || e}`;
      render(text);
      return { ok: false, text };
    }
  };

  /** Sau khi trang tải lại / chuyển tới trang Bản nháp: có trạng thái lượt hiển thị còn hiệu lực (≤ 30 phút) và URL đúng trang Bản nháp → lấy lại khoá (cho phép nhận lại khoá của CHÍNH tab này
   * từ trang trước) và chạy tiếp. Khoá đang do tab khác giữ → dừng với thông báo. Không ở trang Bản nháp / trạng thái hết hạn → bỏ trạng thái. */
  const resumeUiPublish = async () => {
    let raw = null;
    try { raw = globalThis.sessionStorage?.getItem(core.PUBLISH_RUN_KEY) ?? null; } catch (_) { raw = null; }
    if (raw === null) return;
    const run = readPublishRun();
    if (!run) { clearPublishRun(); return; }
    if (!core.isDraftListUrl(globalThis.location?.href)) { const msg = "Lượt hiển thị bị bỏ: tab không còn ở trang Bản nháp."; writePublishResult({ ok: false, stopped: false, reason: msg, text: msg }); clearPublishRun(); render(msg); return; }
    if (run.stopRequested) { const msg = "Đã dừng lượt hiển thị (theo yêu cầu trước khi trang tải lại)."; writePublishResult({ ok: false, stopped: true, reason: msg, text: msg }); clearPublishRun(); render(msg); return; }
    busy = true;
    uiPublish.running = true;                      // chiếm cờ ngay: không có thao tác nào khác chen vào lúc đang lấy khoá
    uiPublish.progress = `Đang tiếp tục hiển thị sau khi trang tải lại (vòng ${run.round}, đã bấm ${run.clicks} lần)…`;
    render(uiPublish.progress);
    const lock = await acquireLock("publish", { resume: true });
    if (!lock.ok) {
      const msg = `✗ Dừng hiển thị: ${lock.error}`;
      writePublishResult({ ok: false, stopped: false, reason: lock.error, text: msg });
      clearPublishRun();
      uiPublish.running = false; uiPublish.progress = null; busy = false;
      render(msg);
      return;
    }
    run.navigating = false;
    writePublishRun(run);
    startPublishRun(run, lock).catch(() => {});
  };

  /** Nút "Dừng hiển thị": đang chạy → đặt cờ dừng (vòng đang bấm dở chạy xong rồi dừng); đang đồng bộ Hub sau khi vòng đã xong → cắt vòng chờ 90 giây; chưa chạy mà còn trạng thái chờ chạy tiếp → xoá nó. */
  const stopPublish = () => {
    if (uiPublish.stop()) {
      render(uiPublish.progress ? `Đang dừng… ${uiPublish.progress}` : "Đang dừng…");
      return { ok: true, text: "Đã nhận lệnh dừng — vòng đang bấm dở chạy xong rồi dừng." };
    }
    if (publishFinalizing) {
      catChoDongBoPublish();
      return { ok: true, text: "Đã nhận lệnh dừng — cắt đồng bộ Hub, lượt hiển thị đã xong." };
    }
    if (readPublishRun()) { clearPublishRun(); render("Đã bỏ lượt hiển thị đang chờ chạy tiếp."); return { ok: true, text: "Đã bỏ lượt hiển thị đang chờ chạy tiếp." }; }
    return { ok: false, text: "Không có lượt hiển thị nào đang chạy." };
  };

  const publishStatus = () => {
    const p = livePending();
    return {
      running: uiPublish.running, stopping: uiPublish.stopping, progress: uiPublish.running ? (uiPublish.progress ?? "Đang hiển thị…") : null,
      pending: p?.kind === "publish" ? publishSummaryOf(p.plan) : null,
    };
  };

  /** Hiển thị bằng giao diện không có danh sách SKU bị bỏ qua (Shopee tự bỏ qua SP chưa đủ điều kiện): luôn trả danh sách rỗng — nút "Chép SKU bỏ qua" ẩn. */
  const publishSkippedLabels = () => {
    const p = livePending();
    return p?.kind === "publish" ? { ok: true, labels: [] } : { ok: false, labels: [], error: "không có kế hoạch hiển thị nào đang chờ" };
  };

  // ── Xoá SP đang bán theo yêu cầu của app (GĐ15 đợt 2) — cùng khuôn với xoá bản nháp (gõ số), nhưng id chỉ đến từ yêu cầu `pending` của Hub ──

  /** Số kết quả xoá còn nằm trong hàng đợi của background (chưa báo được Hub) — lần hỏi Hub gần nhất. */
  let lastQueued = 0;
  /** Lần hỏi Hub gần nhất về yêu cầu xoá của shop đang mở: { state: "unknown" | "none" | "pending" | "error", … }. Chỉ để hiện; xoá luôn hỏi lại. */
  let delLiveRequest = { state: "unknown" };
  /** Lần xoá trước đã gửi POST mà chưa xác nhận được (Hub giữ ở `unconfirmed`): null hoặc { requestId, count, createdAt }. */
  let delLiveUnconfirmed = null;
  let checking = false;

  /** Hỏi Hub qua background (chỉ background gọi được Hub; nó gửi nốt các kết quả cũ trong hàng đợi trước). */
  const getPending = async (shopId) => {
    const r = await send({ type: "SELLER_DEL_REQ_PENDING", shopId });
    if (typeof r?.queuedResults === "number") lastQueued = r.queuedResults;
    return r;
  };

  /** Trước MỖI lô xoá: trạng thái yêu cầu xoá mới nhất của shop trên Hub (background → GET delete-requests/current). */
  const getCurrent = (shopId) => send({ type: "SELLER_DEL_REQ_CURRENT", shopId });
  /** Giữ chỗ / gia hạn giữ chỗ yêu cầu xoá trên Hub (background → POST delete-requests/{id}/claim): trước khi xoá và trước MỖI lô; bên khác đang giữ thì { ok:false } và KHÔNG xoá. */
  const claimRequest = (shopId, requestId) => send({ type: "SELLER_DEL_REQ_CLAIM", shopId, requestId });
  /** Yêu cầu `unconfirmed` của shop (kèm id đã gửi xoá) cho "Xác nhận lại lần xoá trước". */
  const getUnconfirmed = async (shopId) => {
    const r = await send({ type: "SELLER_DEL_REQ_UNCONFIRMED", shopId });
    if (typeof r?.queuedResults === "number") lastQueued = r.queuedResults;
    return r;
  };

  /** Nhãn chế độ yêu cầu xoá (mode: "unsold" | "manual") — hiện ở tóm tắt, popup và nút nổi. */
  const modeLabel = (mode) => (mode === "manual" ? "Xoá THỦ CÔNG theo yêu cầu app (không kiểm số bán)" : "Xoá SP không bán được theo yêu cầu app");
  const modeShort = (mode) => (mode === "manual" ? "thủ công" : "không bán được");
  const reasonsText = (groups) => (groups ?? []).map((g) => `${g.reason} ×${g.count}`).join(", ");
  /** Nội dung hộp xác nhận (popup và nút nổi dùng chung một chuỗi). */
  const delLiveText = (s) => [
    `${modeLabel(s.mode)}.`,
    ...(s.mode === "manual" ? ["Chế độ THỦ CÔNG: Hub KHÔNG kiểm số liệu bán — SP đang bán chạy cũng sẽ bị xoá nếu nằm trong danh sách."] : []),
    `App yêu cầu xoá ${s.requested} SP của ${s.shopName ?? ""} (shop_id ${s.shopId}); sẽ xoá ${s.count} SP đang bán.`,
    ...(s.notLive > 0 ? [`${s.notLive} SP không còn đang bán — bỏ qua`] : []),
    ...(s.excludedCount > 0 ? [`${s.excludedCount} SP bị Hub loại (${s.mode === "manual" ? "không còn trên Hub / đã mất / không còn đang bán" : "đã có đơn mới / không còn đủ điều kiện"}): ${reasonsText(s.excludedReasons)}`] : []),
    ...(s.preview.length > 0 ? [`SKU sẽ xoá: ${s.preview.join(", ")}${s.count > s.preview.length ? ` và ${s.count - s.preview.length} SP khác` : ""}`] : []),
    // Một chạm chỉ khi Product Man đã gõ số xác nhận ≥ số SP sẽ xoá (xem core.oneClickCheck); không thì panel đòi gõ lại số — đây là chốt thay cho ô gõ số cũ.
    ...(s.oneClick
      ? [`Xoá trên Shopee KHÔNG hoàn tác được. Bấm "Xác nhận" để xoá ${s.count} SP trên.`]
      : [`${s.oneClickWhy ?? "Yêu cầu chưa được xác nhận số lượng"} — cần gõ lại số SP.`, `Xoá trên Shopee KHÔNG hoàn tác được. Gõ ${s.count} rồi bấm "Xác nhận" để xoá ${s.count} SP trên.`]),
  ].join("\n");
  const delLiveSummaryOf = (plan) => {
    const s = {
      planId: plan.planId, requestId: plan.requestId, mode: plan.mode, shopName: plan.shopName, shopId: plan.shopId, count: plan.items.length, requested: plan.requested,
      notLive: plan.notLive, excludedCount: plan.excludedCount, excludedReasons: plan.excludedReasons, preview: plan.preview, days: plan.days,
      oneClick: plan.oneClick === true, oneClickWhy: plan.oneClickWhy ?? null, confirmedCount: plan.confirmedCount ?? null, autoDelete: plan.autoDelete === true,
    };
    return { ...s, text: delLiveText(s) };
  };

  /** Chế độ im lặng do app check đơn bật (app-config.json): KHÔNG tự gọi gì khi nạp trang. Content script không đọc được file trong gói extension nên hỏi background (SELLER_APP_MODE, chỉ đọc file cục bộ — không gọi mạng). Không trả lời / lỗi → false (hành vi cũ). */
  /** true = im lặng · false = Brave thường · null = KHÔNG xác định được (hỏi lỗi / không trả lời / câu trả lời không đúng khuôn `{ quiet: boolean }`, vd background lỗi trả `{kind:"bad"}`): ở Brave của check đơn nghiêng về im lặng — lượt tự kiểm bị bỏ (chỉ là tiện ích). Kèm số kết quả xoá còn kẹt trong hàng đợi (tin cục bộ). */
  const loadQuiet = async () => {
    let r;
    try { r = await send({ type: "SELLER_APP_MODE" }); } catch (_) { return null; }
    if (!r || typeof r !== "object" || typeof r.quiet !== "boolean") return null;   // CHỈ khuôn thành công { quiet: boolean } mới xác định được; {kind:"bad"} / {ok:true} / thiếu trường… ⇒ null
    if (r.quiet === true && typeof r.queued === "number" && r.queued > 0) lastQueued = r.queued;   // cảnh báo hàng đợi hiện ngay cả khi im lặng chưa kiểm Hub
    deleteCheckNow = r.quiet === true && r.deleteCheck === true;   // cờ riêng cho cửa sổ xem — xem autoDeleteCheckAllowed
    deleteDraftsNow = r.quiet === true && r.deleteCheck === true && r.deleteDrafts === true;   // chỉ cửa sổ xem mở RIÊNG cho lượt Xoá bản nháp (app-drive.js canDelete)
    deleteLiveNow = r.quiet === true && r.deleteCheck === true && r.deleteLive === true;   // chỉ cửa sổ xem mở RIÊNG cho lượt "Xoá SP đang bán theo yêu cầu" (tự xoá; app-drive.js canDeleteLive) — cờ RIÊNG, khác deleteDrafts
    appDriveKeyNow = r.quiet === true && r.deleteCheck === true && typeof r.appDriveKey === "string" && r.appDriveKey !== "" ? r.appDriveKey : null;   // khoá "Quản lý SP" — chỉ cửa sổ xem của app (xem app-drive.js)
    return r.quiet === true;
  };
  let quietNow;                                           // undefined = chưa có câu trả lời
  /** `deleteCheck: true` trong app-config.json (app check đơn CHỈ ghi cho cửa sổ xem — "Mở list shop" / "Mở shop"): ở chế độ im lặng vẫn được TỰ hỏi Hub "shop này có yêu cầu xoá đang chờ không" khi vào một shop
   * (xem autoDeleteCheckAllowed). Không có cờ (mọi nơi khác của check đơn) ⇒ im lặng hoàn toàn như cũ. */
  let deleteCheckNow = false;
  /** Khoá để app Suite điều khiển trang này qua window.postMessage ("Quản lý SP", app-drive.js): chỉ có ở cửa sổ xem của app; null = không nhận lệnh nào. */
  let appDriveKeyNow = null;
  let deleteDraftsNow = false;
  let deleteLiveNow = false;
  const quietReady = loadQuiet().then((q) => { quietNow = q; try { render(); } catch (_) { /* nút nổi chưa dựng */ } return q; });

  /** Khoá "shop" của URL cho giới hạn tự hỏi: `cnsc_shop_id` nếu có, không thì "?" (trang trong shop nhưng URL không mang id — tài khoản đăng nhập thẳng một shop). Trang chọn shop → "picker". */
  const shopKeyOfUrl = (url) => {
    if (dangOTrangChonShop(url)) return "picker";
    try { const v = new URL(String(url)).searchParams.get("cnsc_shop_id"); return /^\d+$/.test(v ?? "") ? v : "?"; } catch (_) { return "?"; }
  };
  /** Mỗi shop tự hỏi Hub tối đa một lần trong chừng này (đổi shop thì hỏi ngay; quay lại shop cũ trong khoảng này thì không). */
  const AUTO_CHECK_GAP_MS = 60_000;
  const lastAutoCheck = new Map();
  /** Kết quả hỏi Hub gần nhất theo khoá shop (request / none / error): quay lại shop cũ trong AUTO_CHECK_GAP_MS thì KHÔNG hỏi lại — phải hiện lại kết quả này chứ không xoá về "unknown" (nút "Xoá các SP đã chọn" sẽ biến mất oan). */
  const lastAutoResult = new Map();
  /** Có "đến hạn" hỏi lại shop `key` không (chỉ NHÌN, không tiêu slot — khác autoDeleteCheckAllowed). */
  const autoCheckDue = (key) => { const last = lastAutoCheck.get(key); return last === undefined || Date.now() - last >= AUTO_CHECK_GAP_MS; };
  /** CÓ ĐƯỢC tự hỏi Hub lúc này không (chỉ dùng cho lượt không `manual` ở chế độ im lặng)? Chỉ khi: im lặng + cờ `deleteCheck` (cửa sổ xem) + đang TRONG một shop (không phải trang chọn shop)
   * + shop này chưa được tự hỏi trong AUTO_CHECK_GAP_MS. Gọi là TIÊU slot (ghi mốc giờ) — chỉ gọi ngay trước khi thật sự hỏi. Việc tự hỏi chỉ là shop_info + MỘT GET Hub; không đọc danh sách SP, không xoá. */
  const autoDeleteCheckAllowed = () => {
    if (quietNow !== true || deleteCheckNow !== true) return false;
    const url = currentUrl();
    if (dangOTrangChonShop(url)) return false;
    const key = shopKeyOfUrl(url);
    const now = Date.now();
    const last = lastAutoCheck.get(key);
    if (last !== undefined && now - last < AUTO_CHECK_GAP_MS) return false;
    lastAutoCheck.set(key, now);
    return true;
  };

  /** Chỉ HỎI Hub (không đọc live, không xoá): shop của tab có yêu cầu xoá đang chờ không. Gọi khi vào trang / mở popup; không đụng cờ busy.
   * `manual`: do người dùng bấm / nối tiếp thao tác của họ (nút "Kiểm yêu cầu xoá" ở popup, sau khi xoá xong); ở chế độ im lặng chỉ `manual` mới được gọi. */
  const checkDeleteLive = async ({ manual = false } = {}) => {
    if (checking || busy || anyWriteRunning()) return { ok: true, request: delLiveRequest, unconfirmed: delLiveUnconfirmed, queuedResults: lastQueued, skipped: true };
    checking = true;
    const resultKey = shopKeyOfUrl(currentUrl());   // chốt shop lúc BẮT ĐẦU hỏi — cất kết quả đúng chỗ dù URL đổi giữa chừng
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });   // tin cục bộ tới background (đọc cookie), chưa ra mạng
      // Chế độ im lặng: lượt TỰ ĐỘNG (không `manual`) dừng ngay đây — chưa gọi Shopee / Hub. Câu trả lời đã có từ lúc nạp trang (hỏi song song); chưa có thì chờ.
      // Ngoại lệ DUY NHẤT: cửa sổ xem (cờ `deleteCheck`) trong một shop được tự hỏi Hub, tối đa một lần / shop / phút (autoDeleteCheckAllowed).
      let lite = false;                       // lượt tự hỏi của cửa sổ xem: CHỈ shop_info + một GET `pending` (bỏ qua hỏi `unconfirmed` — nút "Xác nhận lại" vẫn có khi người dùng bấm Kiểm / xoá xong)
      if (!manual) { if (quietNow === undefined) await quietReady; if (quietNow !== false) lite = true; if (quietNow !== false && !autoDeleteCheckAllowed()) return { ok: true, request: delLiveRequest, unconfirmed: delLiveUnconfirmed, queuedResults: lastQueued, skipped: true }; }
      const r = await core.checkDeleteLiveRequest({ fetchJson, cds: cookies?.cds, getPending });
      if (!r.ok) delLiveRequest = { state: "error", error: r.error };
      else if (r.none) delLiveRequest = { state: "none", shopId: r.shopId, shopName: r.shopName };
      else delLiveRequest = { state: "pending", shopId: r.shopId, shopName: r.shopName, ...r.request };
      lastAutoResult.set(resultKey, delLiveRequest);
      // Lần xoá trước chưa xác nhận được? Hỏi ĐỘC LẬP với `pending` (S4): pending trả 409 (cảnh báo dữ liệu / đổi ghép shop) hay lỗi thì nút "Xác nhận lại" vẫn phải hiện.
      // Chính hỏi này lỗi thì giữ nguyên trạng thái cũ (không biết) — không tự ẩn nút.
      if (!lite) {
        const u = await core.checkUnconfirmedRequest({ fetchJson, cds: cookies?.cds, getUnconfirmed });
        if (u.ok) delLiveUnconfirmed = u.none ? null : u.request;
      }
    } catch (e) {
      delLiveRequest = { state: "error", error: e?.message || String(e) };
      lastAutoResult.set(resultKey, delLiveRequest);
    } finally {
      checking = false;
      render();
    }
    return { ok: true, request: delLiveRequest, unconfirmed: delLiveUnconfirmed, queuedResults: lastQueued };
  };

  /** Bước 1: hỏi Hub yêu cầu xoá của shop của tab, đọc hết SP đang hoạt động, giữ kế hoạch chờ user gõ số. Chưa xoá gì. */
  const prepareDeleteLive = async () => {
    if (reloadingNow) { render(`✗ ${RELOADING_MSG}`); return { ok: false, error: RELOADING_MSG }; }
    if (busy || anyWriteRunning()) { render(`✗ ${BUSY_MSG}`); return { ok: false, error: BUSY_MSG }; }
    busy = true;
    pending = null;
    const token = ++prepareTokens.deleteLive;
    render("Đang hỏi Hub yêu cầu xoá và đọc toàn bộ SP đang hoạt động (mọi trang)…");
    const lines = [];
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await core.prepareDeleteLive({ fetchJson, cds: cookies?.cds, sleep, log: logTo(lines), getPending });
      if (token !== prepareTokens.deleteLive) { render("Đã huỷ — không xoá gì."); return { ok: false, error: "đã huỷ trong lúc đọc", cancelled: true }; }
      if (!r.ok) { render(`✗ Không chuẩn bị được yêu cầu xoá: ${r.error}`); return { ok: false, error: r.error }; }
      if (r.none) {
        delLiveRequest = { state: "none", shopId: r.shopId, shopName: r.shopName };
        const text = `Hub không có yêu cầu xoá SP nào đang chờ cho shop ${r.shopName ?? ""} (shop_id ${r.shopId}) — tạo yêu cầu trên app trước.`;
        render(text);
        return { ok: true, none: true, text };
      }
      if (r.empty) {
        const text = `Yêu cầu #${r.plan.requestId} của shop ${r.plan.shopName ?? ""} (shop_id ${r.plan.shopId}): không còn SP nào đang bán để xoá` +
          ` (${r.plan.notLive} SP không còn đang bán, ${r.plan.excludedCount} SP bị Hub loại).`;
        render(text);
        // Thêm cho đường TỰ XOÁ (app-drive.js): cờ autoDelete của Hub + id để chốt yêu cầu "không còn gì để xoá" — panel không dùng.
        return { ok: true, empty: true, text, autoDelete: r.plan.autoDelete === true, requestId: r.plan.requestId, shopId: r.plan.shopId, hubItemIds: r.plan.hubItemIds ?? [] };
      }
      pending = { kind: "deleteLive", plan: r.plan, at: Date.now() };
      const summary = delLiveSummaryOf(r.plan);
      render(`Sẵn sàng xoá ${summary.count} SP đang bán của ${summary.shopName ?? ""} (shop_id ${summary.shopId}) theo yêu cầu app — ${summary.oneClick ? 'bấm "Xác nhận" để xoá' : `gõ ${summary.count} rồi bấm "Xác nhận" để xoá (${summary.oneClickWhy})`}.`);
      return { ok: true, empty: false, summary };
    } catch (e) {
      const error = e?.message || String(e);
      render(`✗ Lỗi: ${error}`);
      return { ok: false, error };
    } finally {
      busy = false;
      render();
    }
  };

  /** Huỷ. Đang xoá (kể cả vừa bấm Xoá, chưa kịp gửi lô nào) → chuyển thành Dừng, KHÔNG báo "không xoá gì". */
  const cancelDeleteLive = () => {
    if (deleteLiveSession.running) {
      deleteLiveSession.stop();
      const text = "Đang xoá SP — Huỷ đã chuyển thành Dừng xoá (lô đang gửi dở sẽ chạy xong, từ lô sau không gửi gì).";
      render(text);
      return { ok: true, stopping: true, text };
    }
    prepareTokens.deleteLive++;
    if (pending?.kind === "deleteLive") pending = null;
    render("Đã huỷ — không xoá gì.");
    return { ok: true, stopping: false, text: "Đã huỷ — không xoá gì." };
  };

  /** Báo kết quả cho Hub (background thử lại 3 lần rồi xếp hàng đợi). Trả câu để ghép vào kết quả cuối — lỗi phải nói RÕ. */
  const reportToHub = async (plan, report) => {
    render("Đang báo kết quả xoá cho Hub…");
    let r;
    try {
      r = await send({ type: "SELLER_DEL_REQ_RESULT", shopId: plan.shopId, requestId: plan.requestId, ...report });
    } catch (e) {
      r = { ok: false, queued: false, reason: e?.message || String(e) };
    }
    if (r?.ok) {
      if (typeof r.flushed?.remaining === "number") lastQueued = r.flushed.remaining; else lastQueued = 0;
      return `✓ Đã báo Hub kết quả xoá${typeof r.response?.removed === "number" ? ` (Hub gỡ ${r.response.removed} SP khỏi danh sách shop)` : ""}.`;
    }
    if (r?.queued) {
      lastQueued = r.queuedResults ?? lastQueued;
      console.log("[seller-sync] kết quả xoá chưa báo được Hub, đã xếp hàng đợi:", r.reason);
      return `✗ Chưa báo được Hub (${r.reason ?? "lỗi không rõ"}) — app sẽ vẫn thấy các SP này cho tới khi gửi được. Đã lưu lại (${lastQueued} kết quả đang chờ), extension tự gửi lại ở lần mở popup / đồng bộ sau.`;
    }
    return `✗ Hub từ chối kết quả xoá (${r?.reason ?? "background không trả lời"}) — KHÔNG gửi lại được; kiểm tra trên app (SP đã xoá thật trên Shopee: ${report.deletedItemIds.length}).`;
  };

  /**
   * CHỐT yêu cầu TỰ XOÁ "không còn gì để xoá" (kế hoạch rỗng: SP không còn đang bán / Hub đã loại hết) để app khỏi thử lại vô hạn: báo Hub kết quả verified với 0 SP đã xoá
   * (các SP Hub còn cho phép mà không còn live → notDeleted) → yêu cầu `done`. CHỈ cho yêu cầu autoDelete. Lỗi mạng / Hub 429 / 403 / bên khác giữ chỗ → { ok:false } và KHÔNG chốt (kết quả nếu xếp hàng đợi vẫn sẽ gửi sau).
   */
  const finalizeDeleteLiveEmpty = async (p) => {
    try {
      const body = core.buildFinalizeEmptyReport(p);
      if (body === null) return { ok: false, error: "yêu cầu không bật tự xoá — không chốt" };
      const r = await send({ type: "SELLER_DEL_REQ_RESULT", ...body });
      if (r?.ok === true) return { ok: true };
      return { ok: false, error: r?.queued ? `chưa báo được Hub (${r.reason ?? "lỗi tạm"}) — thử lại sau` : `Hub không nhận kết quả chốt (${r?.reason ?? "background không trả lời"})` };
    } catch (e) { return { ok: false, error: e?.message || String(e) }; }
  };

  /** Câu kết quả cuối của một lượt xoá SP đang bán. */
  const deleteLiveResultText = (r, plan) => {
    const remaining = r.remainingIds ?? [];
    if (remaining.length > 0) console.log("[seller-sync] id đã gửi xoá mà vẫn còn trên Shopee (đủ danh sách):", remaining.join(", "));
    let text;
    if (r.shopChanged || (!r.ok && !r.sentAny && !r.stopped)) text = `✗ ${r.error}`;
    else if (r.stopped && !r.sentAny) text = "Đã dừng: chưa gửi lô nào — không xoá gì.";
    // Đã gửi POST mà đọc lại live lỗi / thiếu: KHÔNG biết SP nào đã mất — không báo "đã xoá" bất kỳ SP nào.
    else if (r.remainingTotal === null) {
      text = `✗ Đã gửi ${r.sentBatches}/${r.totalBatches} lô (${(r.attemptedIds ?? []).length} id) nhưng CHƯA xác nhận được kết quả (${r.error}) — KHÔNG SP nào được ghi là đã xoá hay chưa xoá; ` +
        "Hub giữ yêu cầu ở trạng thái chờ xác nhận. Khi mạng ổn bấm \"Xác nhận lại lần xoá trước\" (hoặc Đồng bộ SP để kiểm tra).";
    }
    // S3: Shopee báo xoá xong mà vẫn còn hiện sau khi chờ → CHƯA kết luận (có thể chỉ cập nhật chậm): cả lượt báo Hub verified:false, user xác nhận lại sau.
    else if ((r.uncertainIds ?? []).length > 0) {
      const unsure = r.uncertainIds.length;
      text = `✗ Chưa kết luận: ${unsure} SP Shopee báo đã xoá nhưng vẫn còn hiện — bấm "Xác nhận lại lần xoá trước" sau vài phút (Shopee có thể cập nhật chậm). ` +
        `Chắc chắn đã xoá: ${r.deleted}; chắc chắn chưa xoá (lô Shopee TỪ CHỐI rõ: code khác 0 / 429 / 403): ${remaining.length - unsure}${r.stopped ? `; lượt đã dừng giữa chừng${r.stopReason ? ` (${r.stopReason})` : ""}` : ""}. Hub giữ yêu cầu ở trạng thái chờ xác nhận.`;
    }
    // Lượt chạy TRỌN, chỉ còn SP Shopee KHOÁ không cho xoá (vd đang khuyến mãi): xong kèm ghi chú, không phải lỗi.
    else if (r.ok === true && !r.stopped && !r.failedBatch && (r.lockedItems ?? []).length > 0) text = `✓ ${plan.shopName ?? ""} (shop_id ${plan.shopId}): ${core.buildLockNote(r)}.`;
    else if (r.stopped) text = `Đã dừng${r.stopReason ? ` (${r.stopReason})` : ""}: đã xoá ${r.deleted}/${r.requested} SP của ${plan.shopName ?? ""} (shop_id ${plan.shopId}); ${remaining.length} còn trên Shopee (gửi ${r.sentBatches}/${r.totalBatches} lô).`;
    else if (r.failedBatch) text = `✗ ${r.error}`;
    else if (r.ok && r.requested === 0) text = "Không còn SP nào trong yêu cầu để xoá (đã không còn đang bán, hoặc Hub đã bỏ khỏi yêu cầu).";
    else text = `${remaining.length === 0 ? "✓" : "✗"} Đã xoá ${r.deleted}/${r.requested} SP của ${plan.shopName ?? ""} (shop_id ${plan.shopId}); ${remaining.length} còn trên Shopee` +
      `${remaining.length > 0 ? ` (id: ${core.idList(remaining)})` : ""}.`;
    if ((r.lockedItems ?? []).length > 0 && !(r.ok === true && !r.stopped && !r.failedBatch)) text += `\nSP bị Shopee khoá không xoá được: ${core.buildLockNote(r)}.`;
    if (r.shrunk) {
      text += `\nKế hoạch ${r.shrunk.planned} → chỉ gửi ${r.shrunk.toSend} (không còn đang bán: ${r.shrunk.notLive}, Hub đã bỏ khỏi yêu cầu: ${r.shrunk.droppedByHub}).`;
    }
    return text;
  };

  /** Bước 2: user đã bấm "Xác nhận" cho kế hoạch `planId` (đúng kế hoạch đang hiện: shop / chế độ / số SP).
   * Kế hoạch `oneClick` (Hub có `confirmedCount` ≥ số SP sẽ xoá — số đã gõ ở Product Man): KHÔNG gõ lại số, ta đưa số SP của chính kế hoạch vào làm "số gõ" cho lõi.
   * Kế hoạch KHÔNG oneClick (Hub thiếu / 0 / nhỏ hơn): bắt buộc `typed` = đúng số SP sẽ xoá, sai → từ chối ngay (typedMismatch), kế hoạch còn nguyên.
   * Ràng buộc "xác nhận gắn với ĐÚNG kế hoạch" nằm ở `planId` (kế hoạch khác / quá hạn → từ chối).
   * Xoá theo lô (nút Dừng), đọc lại live xác nhận, BÁO HUB, rồi mới đồng bộ lại. */
  const confirmDeleteLive = async (planId, typed) => {
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning()) return refuse({ error: BUSY_MSG });
    const cur = livePending();
    if (cur?.kind !== "deleteLive") {
      return refuse({ error: "kế hoạch xoá SP đang bán đã quá hạn (3 phút) hoặc chưa có — bấm \"Xoá các SP đã chọn\" để đọc lại yêu cầu từ app" });
    }
    if (typeof planId !== "string" || planId !== cur.plan.planId) {
      return refuse({
        stalePlan: true,
        error: `kế hoạch đang hiện trên màn hình không phải kế hoạch hiện tại (shop ${cur.plan.shopName ?? ""}, shop_id ${cur.plan.shopId}, ` +
          `${cur.plan.items.length} SP sẽ xoá) — không xoá gì; đọc lại yêu cầu rồi bấm Xác nhận`,
      });
    }
    const oneClick = cur.plan.oneClick === true;
    // Đường gõ số: kiểm NGAY (trước khi giữ khoá / đánh dấu bận) — gõ sai thì chưa đụng gì, user gõ lại được. Lõi vẫn kiểm lần nữa (phòng thủ nhiều lớp).
    if (!oneClick && !core.confirmMatches(typed, cur.plan.items.length)) {
      return refuse({ typedMismatch: true, error: `${cur.plan.oneClickWhy ?? "Yêu cầu chưa được xác nhận số lượng"} — gõ đúng số SP sẽ xoá (${cur.plan.items.length}) để xác nhận; số gõ vào (${JSON.stringify(String(typed ?? ""))}) không khớp — không xoá gì` });
    }
    busy = true;
    const handle = deleteLiveSession.begin();      // cờ dừng có NGAY (trước mọi await): Huỷ / Dừng bấm ngay sau Xoá vẫn có tác dụng
    render("Đang chuẩn bị xoá SP đang bán…");
    const plan = cur.plan;
    const lines = [];
    let lock = null;
    try {
      lock = await acquireLock("deleteLive");
      if (!lock.ok) { const text = `✗ ${lock.error}`; render(text); return { ok: false, error: lock.error, text }; }
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await handle.run({
        fetchJson, postJson: deleteLivePostJson, bridgePing, getPending, getCurrent, claim: claimRequest, cds: cookies?.cds, sleep, log: logTo(lines), progress: (p) => render(progressText(p)),
      }, plan, oneClick ? String(plan.items.length) : String(typed ?? ""));   // oneClick: "số gõ" = số SP của kế hoạch (lõi vẫn kiểm khớp + kiểm lại confirmedCount ở Hub trước lô 1); không thì đúng chữ user gõ
      if (r.typedMismatch) {                       // lõi vẫn từ chối (vd kế hoạch hỏng) thì chưa xoá gì, kế hoạch còn nguyên
        render(`✗ ${r.error}`);
        return { ok: false, text: `✗ ${r.error}`, typedMismatch: true };
      }
      pending = null;
      let text = deleteLiveResultText(r, plan);
      let reportedOk = false;
      let syncOk = false;
      // THỨ TỰ: báo kết quả cho Hub TRƯỚC, đồng bộ lại SAU (đồng bộ xong Hub mới thấy SP đã mất; kết quả mới là thứ gỡ hẳn dòng SP khỏi danh sách shop).
      if (r.report) {
        render(`${text}\nĐang báo kết quả cho Hub…`);
        const rep = await reportToHub(plan, r.report);
        reportedOk = rep.startsWith("✓");
        text += "\n" + rep;
      }
      // Đã gửi POST nào (kể cả lô lỗi) hoặc dừng → đồng bộ lại. Shop đã đổi thì KHÔNG đồng bộ (dữ liệu shop khác).
      if ((r.sentAny || r.stopped) && !r.skipSync) {
        render(`${text}\nĐang đồng bộ lại lên Hub…`);
        try { const s = await syncOnce(lines, { rateLimitRetry: false }); syncOk = s.ok === true; text += "\n" + describe(s); } catch (e) { text += `\n✗ Đồng bộ lại lỗi: ${e?.message || e}`; }
      }
      render(text);
      // lockedIds / lockNote: CHỈ khi lượt chạy trọn mà còn SP bị Shopee khoá VÀ Hub đã NHẬN báo cáo (yêu cầu mới chốt done ⇒ app coi là xong kèm ghi chú, không mở lại). Hub chưa nhận (xếp hàng đợi / từ chối)
      // ⇒ yêu cầu còn pending: trả LỖI (app đếm lỗi + lùi nhịp có trần) với chữ vẫn nêu SP khoá; lượt lỗi / dừng thì không có cờ.
      const lockedBase = r.ok === true && !r.stopped && !r.failedBatch && (r.lockedItems ?? []).length > 0;
      const lockedOk = lockedBase && reportedOk;
      const lockedUnreported = lockedBase && !reportedOk;
      return withReload({
        ok: Boolean(r.ok) && !lockedUnreported, stopped: Boolean(r.stopped), text, log: lines, reported: r.report ? r.report : null,
        ...(lockedOk ? { lockedIds: r.lockedItems.map((l) => l.id), lockNote: core.buildLockNote(r) } : {}),
        ...(lockedUnreported ? { error: `Hub chưa nhận kết quả xoá — ${core.buildLockNote(r)}` } : {}),
      }, "deleteLive", writeFlags(r, { report: r.report, reportedOk, syncOk }));
    } catch (e) {
      pending = null;
      const text = `✗ Lỗi: ${e?.message || e}`;
      render(text);
      return { ok: false, text };
    } finally {
      handle?.release();
      await lock?.release?.();
      busy = false;
      delLiveRequest = { state: "unknown" };
      render();
      checkDeleteLive({ manual: true }).catch(() => {});           // yêu cầu vừa xong thì khối "App yêu cầu xoá" tự ẩn
    }
  };

  /** Nút "Dừng xoá SP": chỉ có tác dụng khi đang có lượt xoá SP đang bán. Lô đang gửi dở chạy xong; từ lô sau không gửi gì. */
  const stopDeleteLive = () => {
    const stopped = deleteLiveSession.stop();
    if (stopped) render(progressText(deleteLiveSession.progress) || "Đang dừng…");
    return { ok: stopped, text: stopped ? "Đã nhận lệnh dừng — lô đang gửi dở sẽ chạy xong." : "Không có lượt xoá SP nào đang chạy." };
  };

  /** "Xác nhận lại lần xoá trước": KHÔNG gửi lệnh xoá nào. Hỏi Hub yêu cầu unconfirmed của shop, đọc hết đang bán + bản nháp, báo kết quả thật (verified) lên Hub rồi đồng bộ lại. */
  const reconfirmDeleteLive = async () => {
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning()) return refuse({ error: BUSY_MSG });
    busy = true;
    pending = null;
    render("Đang đọc lại danh sách đang bán + bản nháp để xác nhận lần xoá trước (không xoá thêm gì)…");
    const lines = [];
    let lock = null;
    try {
      lock = await acquireLock("reconfirm");
      if (!lock.ok) { const text = `✗ ${lock.error}`; render(text); return { ok: false, error: lock.error, text }; }
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await core.reconfirmDeleteLive({ fetchJson, cds: cookies?.cds, sleep, log: logTo(lines), getUnconfirmed });
      if (!r.ok) { const text = `✗ Chưa xác nhận lại được (lần xoá trước vẫn ở trạng thái chờ xác nhận): ${r.error}`; render(text); return { ok: false, error: r.error, text }; }
      if (r.none) { const text = "Hub không có lần xoá nào đang chờ xác nhận lại."; render(text); return { ok: true, none: true, text }; }
      let text = `Xác nhận lại yêu cầu #${r.requestId} của ${r.shopName ?? ""} (shop_id ${r.shopId}): trong ${r.attempted} SP đã gửi xoá, đã xoá ${r.deleted}, còn ${r.notDeleted} trên Shopee.`;
      render(`${text}\nĐang báo kết quả cho Hub…`);
      const reported = await reportToHub({ shopId: r.shopId, requestId: r.requestId }, r.report);
      text += "\n" + reported;
      render(`${text}\nĐang đồng bộ lại lên Hub…`);
      let syncOk = false;
      try { const s = await syncOnce(lines, { rateLimitRetry: false }); syncOk = s.ok === true; text += "\n" + describe(s); } catch (e) { text += `\n✗ Đồng bộ lại lỗi: ${e?.message || e}`; }
      render(text);
      return withReload({ ok: reported.startsWith("✓"), text, log: lines, reported: r.report }, "reconfirm", { ok: true, report: r.report, reportedOk: reported.startsWith("✓"), syncOk });
    } catch (e) {
      const text = `✗ Lỗi: ${e?.message || e}`;
      render(text);
      return { ok: false, text };
    } finally {
      await lock?.release?.();
      busy = false;
      delLiveUnconfirmed = null;
      render();
      checkDeleteLive({ manual: true }).catch(() => {});
    }
  };

  const deleteLiveStatus = () => {
    const p = livePending();
    return {
      running: deleteLiveSession.running, stopping: deleteLiveSession.stopping, progress: deleteLiveSession.progress ? progressText(deleteLiveSession.progress) : null,
      pending: p?.kind === "deleteLive" ? delLiveSummaryOf(p.plan) : null, request: delLiveRequest, unconfirmed: delLiveUnconfirmed, queuedResults: lastQueued,
    };
  };

  // ── Gắn video (GĐ11b) — lượt do BACKGROUND điều phối; ở đây: lập kế hoạch, làm một SP khi được giao việc, đồng bộ cuối lượt ──

  /** Trạng thái lượt gần nhất hỏi được từ background (SELLER_VIDEO_GET): { active, phase, text, stopping, report: { text, errorCount, … } | null }. Lượt nằm ở background nên trang nào cũng hỏi được. */
  let videoState = { active: false, report: null };
  /** Đang làm việc background giao trong trang này (một SP / kiểm lại / đồng bộ cuối lượt) — một việc một lúc. */
  let videoWorking = false;
  let videoPoll = null;
  /** Chỉ trang trong khu SP (/portal/product…) mới hỏi background xem có việc gắn video không. */
  const inProductArea = () => typeof globalThis.location?.pathname === "string" && globalThis.location.pathname.startsWith("/portal/product");

  const refreshVideoState = async () => {
    try {
      const r = await send({ type: "SELLER_VIDEO_GET" });
      if (r && typeof r === "object") videoState = r;
    } catch (_) { /* background không trả lời: giữ trạng thái cũ */ }
    return videoState;
  };
  /** Hỏi app Shopee Upload (qua background): kế hoạch video cho các SP đã đọc. */
  const videoPlan = (shopId, items) => send({ type: "SELLER_VIDEO_PLAN", shopId, items });
  /** Nhớ id SP đã có video theo shop: background là đầu ghi chính (chrome.storage.local + kho bền cục bộ); content chỉ fallback cục bộ khi background không trả lời. */
  const localVideoKnown = core.makeVideoKnown({
    get: async (k) => (await globalThis.chrome.storage.local.get(k))[k],
    set: async (k, v) => globalThis.chrome.storage.local.set({ [k]: v }),
  });
  const videoKnown = {
    get: async (shopId) => {
      if (!Number.isSafeInteger(shopId) || shopId <= 0) return new Set();
      try {
        const r = await send({ type: "SELLER_VIDEO_KNOWN_GET", shopId });
        if (r?.ok && Array.isArray(r.ids)) {
          return new Set(r.ids.filter((x) => Number.isSafeInteger(x) && x > 0));
        }
      } catch (_) { /* fallback cục bộ khi môi trường không có background */ }
      return localVideoKnown.get(shopId);
    },
    add: async (shopId, ids) => {
      if (!Number.isSafeInteger(shopId) || shopId <= 0) return;
      const clean = ids ? [...ids].filter((x) => Number.isSafeInteger(x) && x > 0) : [];
      if (clean.length === 0) return;
      let ok = false;
      try {
        const r = await send({ type: "SELLER_VIDEO_KNOWN_ADD", shopId, ids: clean });
        ok = r?.ok === true;
      } catch (_) { ok = false; }
      if (!ok) await localVideoKnown.add(shopId, clean);
    },
  };

  const manualVideoView = (st = videoState) => (st?.active === true ? st : (st?.otherSingle?.active === true ? st.otherSingle : st));
  /** Bước 1: đọc SP đang bán, hỏi app, kiểm video (need_optimized / get_product_info) → kế hoạch chờ Xác nhận. Bản nháp không gắn video. Chưa làm gì trên Shopee. */
  const prepareVideo = async (opts) => {
    if (reloadingNow) { render(`✗ ${RELOADING_MSG}`); return { ok: false, error: RELOADING_MSG }; }
    if (busy || anyWriteRunning() || videoWorking) { render(`✗ ${BUSY_MSG}`); return { ok: false, error: BUSY_MSG }; }
    const includeIds = Array.isArray(opts?.itemIds) && opts.itemIds.length > 0 ? opts.itemIds.map(String) : null;
    const listAll = opts?.listAll === true;
    const appDriven = listAll || includeIds !== null || opts?.multiTab === true;
    const stNow = await refreshVideoState();
    if (stNow.active || (!listAll && stNow.otherSingle?.active === true)) { const error = "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video"; render(`✗ ${error}`); return { ok: false, error }; }
    busy = true;
    pending = null;
    const token = ++prepareTokens.video;
    render("Đang đọc SP đang bán rồi hỏi app Shopee Upload về video…");
    const lines = [];
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await core.prepareAttachVideo({
        fetchJson, cds: cookies?.cds, getCds: readFreshCds, sleep, log: logTo(lines), videoPlan, videoKnown, progress: (p) => render(p.text), cancelled: () => token !== prepareTokens.video,
        ...(includeIds ? { includeIds } : {}),
        ...(listAll ? { listAll: true } : {}),
      });
      if (token !== prepareTokens.video) { render("Đã huỷ — không gắn video."); return { ok: false, error: "đã huỷ trong lúc đọc", cancelled: true }; }
      if (!r.ok) { render(`✗ Không lập được kế hoạch gắn video: ${r.error}`); return { ok: false, error: r.error }; }
      if (!listAll) pending = { kind: "video", plan: r.plan, at: Date.now(), includeIds, ...(appDriven ? { appDriven: true } : {}) };       // kể cả kế hoạch rỗng: để còn chép được danh sách bỏ qua
      const summary = core.summarizeVideoPlan(r.plan);
      if (r.plan.skipped.length > 0) console.log("[seller-sync]", "gắn video: bỏ qua (đủ danh sách):", core.videoSkipLines(r.plan.skipped).join(" | "));
      render(listAll
        ? (r.empty ? summary.text : `Đã đếm xong ${summary.count} SP cần gắn video của ${summary.shopName ?? ""} (shop_id ${summary.shopId}); bỏ qua ${summary.skippedCount}.`)
        : appDriven
          ? (r.empty ? summary.text : `Đã lập kế hoạch gắn video cho ${summary.count} SP của ${summary.shopName ?? ""} (shop_id ${summary.shopId}); bỏ qua ${summary.skippedCount} — đang tự động bắt đầu…`)
          : (r.empty ? summary.text : `Sẵn sàng gắn video cho ${summary.count} SP của ${summary.shopName ?? ""} (shop_id ${summary.shopId}); bỏ qua ${summary.skippedCount}${summary.remaining > 0 ? `; còn ${summary.remaining} SP chưa kiểm — chạy lại sau khi xong đợt này để gắn tiếp` : ""} — bấm Xác nhận.`));
      const items = (r.plan.items || []).map((it) => ({
        kind: it.kind === "draft" ? "draft" : "live",
        productId: String(it.productId),
        sku: it.sku,
        name: it.name ?? "",
        itemIdGoc: it.itemIdGoc,
        bytes: it.bytes,
        durationSec: typeof it.durationSec === "number" ? it.durationSec : null,
      }));
      const skipped = (r.plan.skipped || []).map((s) => ({
        kind: s.kind === "draft" ? "draft" : "live",
        productId: s.productId != null ? String(s.productId) : null,
        sku: s.sku ?? null,
        name: s.name ?? "",
        reason: s.reason ?? null,
      }));
      const totalLiveCount = Number.isInteger(r.plan.totalLiveCount)
        ? r.plan.totalLiveCount
        : (r.plan.items.length + r.plan.skipped.length + (r.plan.remaining || 0));
      return { ok: true, empty: r.empty, text: summary.text, summary, shopId: r.plan.shopId, shopName: r.plan.shopName ?? "", totalLiveCount, items, skipped };
    } catch (e) {
      const error = e?.message || String(e);
      render(`✗ Lỗi: ${error}`);
      return { ok: false, error };
    } finally {
      busy = false;
      render();
    }
  };

  /** Huỷ kế hoạch gắn video chưa xác nhận (lượt đã chạy thì Huỷ không dừng được — dùng Dừng gắn video). */
  const cancelVideo = () => {
    prepareTokens.video++;
    if (pending?.kind === "video") pending = null;
    render("Đã huỷ — không gắn video.");
    return { ok: true, text: "Đã huỷ — không gắn video." };
  };

  /** Bước 2: user bấm Xác nhận cho kế hoạch `planId` → giao cho background (khoá chung, hàng đợi, chuyển tab sang trang sửa SP đầu tiên). Trả ngay; tiến độ hỏi qua videoStatus. */
  const confirmVideo = async (planId, { autoContinue = false, skipSync = false, multiTab = false } = {}) => {
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning() || videoWorking) return refuse({ error: BUSY_MSG });
    const cur = livePending();
    if (cur?.kind !== "video") return refuse({ error: "kế hoạch gắn video đã quá hạn (3 phút) hoặc chưa có — bấm \"Gắn video cho SP\" để đọc lại" });
    if (typeof planId !== "string" || planId !== cur.plan.planId) {
      return refuse({
        stalePlan: true,
        error: `kế hoạch đang hiện trên màn hình không phải kế hoạch hiện tại (shop ${cur.plan.shopName ?? ""}, shop_id ${cur.plan.shopId}, ${cur.plan.items.length} SP sẽ gắn video) — không gắn gì; đọc lại rồi xác nhận`,
      });
    }
    if (cur.plan.items.length === 0) return refuse({ error: "kế hoạch không có SP nào để gắn video" });
    busy = true;
    render("Đang bắt đầu lượt gắn video…");
    try {
      const plan = cur.plan;
      // autoContinue: user tick "Tự chạy tiếp các đợt sau đến hết" — lần Xác nhận này cho phép background tự lập kế hoạch + chạy các đợt kế (đúng shop này, đúng tab này), `remaining` cho biết còn SP chưa kiểm không.
      const r = await send({ type: "SELLER_VIDEO_START", autoContinue: autoContinue === true, ...(skipSync === true ? { skipSync: true } : {}), ...(multiTab === true ? { multiTab: true } : {}), includeIds: Array.isArray(cur.includeIds) ? cur.includeIds : undefined, plan: { shopId: plan.shopId, shopName: plan.shopName, items: plan.items, skipped: plan.skipped, remaining: Number.isInteger(plan.remaining) && plan.remaining > 0 ? plan.remaining : 0 } });
      if (!r?.ok) {
        const h = r?.holder;
        return refuse({ error: h ? heldMsg(h) : (r?.error || r?.reason || "background không trả lời") });
      }
      pending = null;
      const text = `Đã bắt đầu gắn video cho ${r.total} SP của ${plan.shopName ?? ""} (shop_id ${plan.shopId}): tab này sẽ lần lượt chuyển sang trang sửa từng SP.${autoContinue === true ? " Hết đợt sẽ tự nghỉ rồi chạy tiếp các đợt sau đến hết (bấm Dừng gắn video để ngừng)." : ""} Đừng đóng tab; có thể đóng popup, tiến độ hiện ở nút nổi góc dưới trái.`;
      render(text);
      await refreshVideoState();
      return { ok: true, started: true, text, ...(typeof r.runId === "string" ? { runId: r.runId } : {}) };
    } catch (e) {
      return refuse({ error: `không bắt đầu được lượt gắn video: ${e?.message || e}` });
    } finally {
      busy = false;
      render();
    }
  };

  /** Bước 2b (chạy thẳng từ bộ đệm của lượt nhiều tiến trình): xác nhận shop_info đúng shopId rồi gửi thẳng SELLER_VIDEO_START, KHÔNG quét lại danh sách SP. */
  const startPreplannedVideo = async (preplannedPlan, { skipSync = false, multiTab = false } = {}) => {
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning() || videoWorking) return refuse({ error: BUSY_MSG });
    const stPre = await refreshVideoState();
    if (stPre.active || stPre.otherSingle?.active === true) return refuse({ error: "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video" });
    const shopId = Number(preplannedPlan?.shopId);
    if (!Number.isSafeInteger(shopId) || shopId <= 0) return refuse({ invalidPreplanned: true, error: "bộ đệm gắn video thiếu shopId hợp lệ" });
    if (!Array.isArray(preplannedPlan?.items) || preplannedPlan.items.length === 0) return refuse({ invalidPreplanned: true, error: "bộ đệm gắn video không có SP nào" });
    const items = [];
    const seen = new Set();
    for (const it of preplannedPlan.items) {
      const job = {
        productId: Number(it?.productId),
        sku: String(it?.sku ?? "").trim(),
        kind: it?.kind === "draft" ? "draft" : "live",
        name: String(it?.name ?? ""),
        itemIdGoc: Number(it?.itemIdGoc),
        bytes: Number(it?.bytes),
        durationSec: typeof it?.durationSec === "number" && Number.isFinite(it.durationSec) ? it.durationSec : null,
      };
      if (!core.isVideoJob(job)) {
        return refuse({ invalidPreplanned: true, error: "bộ đệm gắn video có SP không hợp lệ" });
      }
      const key = `${job.kind}:${job.productId}`;
      if (seen.has(key)) continue;
      seen.add(key);
      items.push(job);
    }
    if (items.length === 0) return refuse({ invalidPreplanned: true, error: "bộ đệm gắn video không có SP nào" });
    busy = true;
    render("Đang bắt đầu lượt gắn video từ bộ đệm…");
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const cds = cookies?.cds;
      if (typeof cds !== "string" || !cds) return refuse({ error: "không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại" });
      let shop;
      try {
        const settled = await core.readShopInfoSettled({ fetchJson: fetchJsonTimed, cds, getCds: readFreshCds, sleep, progress: (p) => render(p.text) });
        shop = settled.shop;
      } catch (e) {
        const msg = e instanceof core.SyncError ? e.message : `lỗi gọi Shopee / app: ${core.describeErr(e)}`;
        return refuse({ error: msg });
      }
      if (shop.shopId !== shopId) {
        return refuse({ error: `sai shop — tab ở shop_id ${shop.shopId}, bộ đệm yêu cầu shop_id ${shopId} — không gắn video` });
      }
      const shopName = typeof preplannedPlan.shopName === "string" && preplannedPlan.shopName ? preplannedPlan.shopName : (shop.name ?? "");
      const r = await send({
        type: "SELLER_VIDEO_START",
        autoContinue: false,
        ...(skipSync === true ? { skipSync: true } : {}),
        ...(multiTab === true ? { multiTab: true } : {}),
        plan: { shopId, shopName, items, skipped: [], remaining: 0 },
      });
      if (!r?.ok) {
        const h = r?.holder;
        return refuse({ error: h ? heldMsg(h) : (r?.error || r?.reason || "background không trả lời") });
      }
      pending = null;
      const text = `Đã bắt đầu gắn video cho ${r.total ?? items.length} SP của ${shopName} (shop_id ${shopId}) từ bộ đệm: tab này sẽ lần lượt chuyển sang trang sửa từng SP. Đừng đóng tab; có thể đóng popup, tiến độ hiện ở nút nổi góc dưới trái.`;
      render(text);
      await refreshVideoState();
      startVideoPoll();
      return { ok: true, started: true, text, ...(typeof r.runId === "string" ? { runId: r.runId } : {}) };
    } catch (e) {
      return refuse({ error: `không bắt đầu được lượt gắn video từ bộ đệm: ${e?.message || e}` });
    } finally {
      busy = false;
      render();
    }
  };

  /** Nút "Dừng gắn video": SP đang làm chạy cho xong, không sang SP kế (background quyết định). */
  const stopVideo = async (opts) => {
    let r;
    try { r = await send({ type: "SELLER_VIDEO_STOP", ...(opts?.tabOnly === true ? { tabOnly: true } : {}) }); } catch (e) { r = { ok: false, text: `Không gọi được background (${e?.message || e})` }; }
    const text = r?.text || (r?.ok ? "Đã nhận lệnh dừng." : "Không có lượt gắn video nào đang chạy.");
    await refreshVideoState();
    render(text);
    return { ok: r?.ok === true, text };
  };

  const videoSummaryOf = (plan) => core.summarizeVideoPlan(plan);
  const videoStatus = async () => {
    const st = await refreshVideoState();
    const vView = manualVideoView(st);
    const p = livePending();
    return {
      running: vView.active === true, stopping: vView.stopping === true, progress: vView.active ? vView.text : null, report: vView.active ? null : (st.report ?? null),
      pending: p?.kind === "video" && p.appDriven !== true ? videoSummaryOf(p.plan) : null,
    };
  };
  /** Danh sách để chép: "skipped" = SP bị bỏ qua (kế hoạch đang chờ nếu có, không thì báo cáo cuối); "errors" = SP lỗi của lượt cuối. Mỗi dòng "SKU<TAB>lý do". */
  const videoLabels = async (which) => {
    const p = livePending();
    if (which === "skipped" && p?.kind === "video" && p.appDriven !== true) return { ok: true, lines: core.videoSkipLines(p.plan.skipped) };
    try { return await send({ type: "SELLER_VIDEO_LABELS", which: which === "errors" || which === "unverified" ? which : "skipped" }); } catch (e) { return { ok: false, lines: [], error: e?.message || String(e) }; }
  };

  /** Theo dõi tiến độ lượt gắn video đang chạy (ở trang nào cũng thấy): chỉ bật khi biết lượt đang chạy; tự tắt khi lượt xong. */
  const startVideoPoll = () => {
    if (videoPoll !== null) return;
    videoPoll = setInterval(async () => {
      const was = videoState.active;
      const st = await refreshVideoState();
      if (st.active) {
        // Giữa hai đợt (phase "batchPause"): gia hạn khoá + báo trang danh sách còn sống để MV3 service worker ngủ rồi dậy không bị cắt khoá 120s.
        if (st.phase === "batchPause" && st.chain && !videoWorking && !busy) send({ type: "SELLER_VIDEO_BEAT", chain: true }).catch(() => {});
        // Lượt tự chạy hết nghỉ giữa hai đợt (phase "planning"): trang danh sách này lập kế hoạch đợt kế (KHÔNG có panel xác nhận — user đã cho phép lúc Xác nhận) rồi báo background.
        if (st.phase === "planning" && st.chain && !videoWorking && !busy) { planNextBatch(st).catch((e) => console.log("[seller-sync]", `gắn video: lỗi lập kế hoạch đợt kế: ${e?.message || e}`)); return; }
        if (!videoWorking) render(st.text);
        return;
      }
      clearInterval(videoPoll);
      videoPoll = null;
      render(was && st.report?.text ? st.report.text : undefined);
    }, 3000);
  };

  /**
   * Lượt tự chạy, giữa hai đợt: background báo phase "planning" (st.chain = { batch, shopId, excludeIds }) → lập kế hoạch đợt kế BẰNG ĐÚNG đường đọc của nút "Gắn video cho SP" (đọc SP đang bán, hỏi app,
   * get_product_info, videoKnown) nhưng loại các SP đã làm ở đợt trước của chuỗi, rồi báo kết quả cho background (nó tự kiểm shop, chạy đợt kế hoặc kết thúc). BEAT {chain:true} mỗi 10 giây: giữ khoá + báo "trang còn sống";
   * background trả ok:false (đã bấm Dừng / lượt đã kết thúc) → huỷ việc đọc ngay và không báo gì.
   */
  const planNextBatch = async (st) => {
    if (videoWorking || busy || reloadingNow) return;
    videoWorking = true;
    busy = true;
    let lost = false;
    const ping = () => { send({ type: "SELLER_VIDEO_BEAT", chain: true }).then((r) => { if (r?.ok === false) lost = true; }).catch(() => {}); };
    ping();
    const beat = setInterval(ping, HEARTBEAT_MS);
    const k = (st.chain?.batch ?? 0) + 1;
    render(`Đợt ${k}: đang đọc SP đang bán để lập kế hoạch (tự chạy, không cần xác nhận)…`);
    const lines = [];
    let msg;
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const settled = await core.readShopInfoSettled({ fetchJson: fetchJsonTimed, cds: cookies?.cds, getCds: readFreshCds, sleep, log: logTo(lines), cancelled: () => lost });
      const shop = settled.shop;
      if (shop.shopId !== st.chain?.shopId) {
        msg = { plan: { shopId: shop.shopId, shopName: null, items: [], skipped: [], remaining: 0 } };       // background so với shop của chuỗi và kết thúc kèm lý do
      } else {
        const r = await core.prepareAttachVideo({
          fetchJson, cds: settled.cds, getCds: readFreshCds, sleep, log: logTo(lines), videoPlan, videoKnown, excludeIds: Array.isArray(st.chain?.excludeIds) ? st.chain.excludeIds : [],
          ...(Array.isArray(st.chain?.includeIds) && st.chain.includeIds.length > 0 ? { includeIds: st.chain.includeIds } : {}),
          progress: (p) => render(`Đợt ${k}: ${p.text}`), cancelled: () => lost,
        });
        if (r.ok) msg = { plan: { shopId: r.plan.shopId, shopName: r.plan.shopName, items: r.plan.items, skipped: r.plan.skipped, remaining: r.plan.remaining } };
        else if (r.cancelled || lost) msg = null;
        else msg = { error: r.error };
      }
    } catch (e) {
      msg = lost ? null : { error: core.describeErr(e) };
    } finally {
      clearInterval(beat);
      videoWorking = false;
      busy = false;
    }
    if (msg && !lost) await send({ type: "SELLER_VIDEO_NEXT_PLAN", ...msg }).catch(() => {});
    await refreshVideoState();
    render();
  };

  /** Chỉ đọc lại SPC_CDS và thử lại khi gặp lỗi quyền/cookie (HTTP 403 / SPC_CDS) — không thử lại timeout hay HTTP 429. */
  const makeFreshCdsRunner = (initialCds) => {
    let curCds = initialCds ?? null;
    return async (fn) => {
      if (!curCds) curCds = await readFreshCds();
      try {
        return await fn(curCds);
      } catch (e) {
        const isCdsErr = core.isForbiddenRead?.(e) === true || /\bHTTP 403\b|SPC_CDS/i.test(String(e?.message || e));
        if (!isCdsErr) throw e;
        const next = await readFreshCds();
        if (next && next !== curCds) {
          curCds = next;
          return await fn(curCds);
        }
        throw e;
      }
    };
  };

  const HIDDEN_UI_UNSTICK_MS = 12_000;
  const HIDDEN_UI_WAIT_RE = /^Đang chờ ô video|^Đang gán video vào ô video|^Đang chờ nút |^Đang bấm "/;

  /** Làm MỘT SP background vừa giao (d = { index, shopId, job }) trên trang sửa đang mở, rồi báo kết quả. Lớp chặn thứ hai: URL trang này phải đúng trang sửa của SP đó. */
  const runVideoJob = async (d) => {
    if (videoWorking) return;           // lời gọi trùng cho việc ĐANG làm (lượt của nó sẽ tự báo kết quả) — báo lỗi ở đây sẽ ghi lỗi nhầm SP đang chạy bình thường
    // Background đã giao việc mà trang không làm được thì PHẢI báo lỗi kèm lý do (không im lặng — im lặng thì lượt phải chờ tới hạn canh trang mới biết).
    if (busy) { await failVideoJob(d, `tab đang bận việc khác (${BUSY_MSG}) — không làm được SP này`); return; }
    if (!d?.job || !core.isVideoJob(d.job) || !Number.isSafeInteger(d.shopId)) { await failVideoJob(d, "background giao việc sai dạng (thiếu SP / shop) — không làm"); return; }
    if (!core.videoUrlMatches(d.job, globalThis.location.href)) { await failVideoJob(d, `trang không phải trang sửa của SP này (đang ở ${globalThis.location.pathname}) — không làm`); return; }
    videoWorking = true;
    busy = true;
    render(`Gắn video SP ${d.index + 1}: ${d.job.sku}…`);
    /** BEAT bị background từ chối (ok:false) = lượt đã kết thúc / mất khoá / SP này đã bị ghi lỗi: bước dừng ngay (attachVideoStep kiểm `aborted` trước mỗi việc không hoàn tác được). */
    let lost = false;
    const beat = setInterval(() => { send({ type: "SELLER_VIDEO_BEAT", index: d.index }).then((r) => { if (r?.ok === false) lost = true; }).catch(() => {}); }, HEARTBEAT_MS);
    const events = core.makeBridgeEventLog(globalThis);
    const lines = [];
    let unstickTimer = null;
    let ensuredStepText = "";
    let currentStepText = "";
    const clearUnstick = () => {
      if (unstickTimer !== null) {
        clearTimeout(unstickTimer);
        unstickTimer = null;
      }
    };
    const onStepProgress = (t) => {
      const text = String(t ?? "");
      currentStepText = text;
      clearUnstick();
      if (ensuredStepText !== text && globalThis.document?.hidden === true && HIDDEN_UI_WAIT_RE.test(text)) {
        const expectedText = text;
        unstickTimer = setTimeout(() => {
          unstickTimer = null;
          if (ensuredStepText !== expectedText && !lost && videoWorking && currentStepText === expectedText && globalThis.document?.hidden === true) {
            ensuredStepText = expectedText;
            send({ type: "SELLER_VIDEO_ENSURE_VISIBLE" }).catch(() => {});
          }
        }, HIDDEN_UI_UNSTICK_MS);
      }
      render(`Gắn video SP ${d.index + 1} (${d.job.sku}): ${text}`);
    };
    let res;
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const withFreshCds = makeFreshCdsRunner(cookies?.cds);
      res = await core.attachVideoStep({
        ui: core.makeVideoUi({ document: globalThis.document, DataTransfer: globalThis.DataTransfer, File: globalThis.File, Event: globalThis.Event, getComputedStyle: typeof globalThis.getComputedStyle === "function" ? (el) => globalThis.getComputedStyle(el) : undefined }),
        events, bridgePing, getUrl: () => globalThis.location.href, aborted: () => lost,
        readShop: async () => (await withFreshCds((c) => core.readShopInfo(fetchJsonTimed, c))).shopId,
        getInfo: (id, isDraft) => withFreshCds((c) => core.readProductInfo(fetchJsonTimed, c, id, isDraft)),
        fetchVideo: (j) => core.downloadVideoBytes(send, d.index, j.bytes),
        sleep, log: logTo(lines), progress: onStepProgress,
        onPhase: (phase) => send({ type: "SELLER_VIDEO_PHASE", index: d.index, phase }),
        onSaved: (productId) => send({ type: "SELLER_VIDEO_PHASE", index: d.index, phase: "saving", savedProductId: productId }),
      }, { ...d.job, shopId: d.shopId });
    } catch (e) {
      res = { status: "failed", reason: `lỗi: ${e?.message || e}` };
    } finally {
      clearUnstick();
      clearInterval(beat);
      events.dispose();
      videoWorking = false;
      busy = false;
    }
    console.log("[seller-sync]", `gắn video SP ${d.index + 1} (${d.job.sku}): ${res.status}${res.reason ? ` — ${res.reason}` : ""}`);
    await send({ type: "SELLER_VIDEO_RESULT", index: d.index, status: res.status, reason: res.reason ?? null, shopChanged: res.shopChanged === true, clicked: res.clicked === true, confirmedHasVideo: res.confirmedHasVideo === true }).catch(() => {});
    render();
  };

  /** Việc background đã giao mà trang KHÔNG làm được (busy, URL lệch, việc sai dạng…): báo RESULT failed kèm lý do. `clicked` = đã (có thể) bấm lưu rồi. */
  const failVideoJob = async (d, reason, { clicked = false } = {}) => {
    console.log("[seller-sync]", `gắn video${Number.isInteger(d?.index) ? ` SP ${d.index + 1}` : ""}: failed — ${reason}`);
    if (Number.isInteger(d?.index)) await send({ type: "SELLER_VIDEO_RESULT", index: d.index, status: "failed", reason, shopChanged: false, clicked }).catch(() => {});
    render();
  };

  /** Trang bị chuyển đi sau khi đã bấm lưu (background còn ở giai đoạn "saving"): kiểm lại bằng get_product_info rồi báo kết quả. */
  const verifyVideoJob = async (d) => {
    if (videoWorking) return;
    if (busy) { await failVideoJob(d, `tab đang bận việc khác (${BUSY_MSG}) — không kiểm lại được video sau khi lưu`, { clicked: true }); return; }
    if (!d?.job || !core.isVideoJob(d.job)) { await failVideoJob(d, "background giao việc kiểm lại sai dạng — không làm", { clicked: true }); return; }
    videoWorking = true;
    busy = true;
    render(`Gắn video SP ${d.index + 1}: đang kiểm lại video trên Shopee…`);
    const beat = setInterval(() => { send({ type: "SELLER_VIDEO_BEAT", index: d.index }).catch(() => {}); }, HEARTBEAT_MS);   // như bước working: background biết trang còn sống (không bị canh working / saving gỡ)
    let res;
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const withFreshCds = makeFreshCdsRunner(cookies?.cds);
      // SP đang bán: luôn kiểm theo id của chính SP. Bản nháp: theo product_id trong response lưu (SP mới) nếu có; không có thì thử theo id nháp, không kết luận được → "chưa xác minh" (không phải lỗi).
      res = await core.verifyAfterSave({ getInfo: (pid, isDraft) => withFreshCds((c) => core.readProductInfo(fetchJsonTimed, c, pid, isDraft)), sleep }, d.job, d.savedProductId ?? null);
    } catch (e) {
      res = { status: "failed", reason: `lỗi: ${e?.message || e}` };
    } finally {
      clearInterval(beat);
      videoWorking = false;
      busy = false;
    }
    await send({ type: "SELLER_VIDEO_RESULT", index: d.index, status: res.status, reason: res.reason ?? null, clicked: true }).catch(() => {});
    render();
  };

  /** Hết lượt: tab đã về danh sách SP → đồng bộ lên Hub như bấm "Đồng bộ SP" (khoá chung vẫn do background giữ), rồi báo background để dựng báo cáo. */
  const syncAfterVideo = async () => {
    if (videoWorking || busy) return;
    videoWorking = true;
    busy = true;
    render("Gắn video xong — đang đồng bộ lại lên Hub…");
    // Đồng bộ shop lớn có thể mất vài phút: BEAT (sync) mỗi 10 giây để background canh theo lần hoạt động cuối (không cắt cố định 120 giây), đồng thời giữ khoá.
    const beat = setInterval(() => { send({ type: "SELLER_VIDEO_BEAT", sync: true }).catch(() => {}); }, HEARTBEAT_MS);
    const lines = [];
    let ok = false;
    let text;
    try {
      const s = await syncOnce(lines, { rateLimitRetry: false });
      ok = s.ok === true;
      text = describe(s);
    } catch (e) {
      text = `✗ Đồng bộ lại lỗi: ${e?.message || e}`;
    } finally {
      clearInterval(beat);
      videoWorking = false;
      busy = false;
    }
    const r = await send({ type: "SELLER_VIDEO_SYNCED", ok, text }).catch(() => null);
    render(r?.report?.text ?? text);
    await refreshVideoState();
  };

  /** Vừa nạp một trang khu SP: hỏi background có việc gắn video cho trang này không (SP đang chờ đúng trang này / kiểm lại / đồng bộ cuối lượt). Trang khác thì không làm gì. */
  const videoHello = async () => {
    if (!inProductArea()) return;
    let d;
    try { d = await send({ type: "SELLER_VIDEO_HELLO" }); } catch (_) { return; }
    if (!d || typeof d !== "object") return;
    if (d.report?.text) render(d.report.text);               // báo cáo cuối lượt (hiện một lần ở tab đã chạy lượt)
    if (d.action === "work" || d.action === "verify" || d.action === "sync" || d.active) { await refreshVideoState(); startVideoPoll(); }
    if (d.action === "work") await runVideoJob(d);
    else if (d.action === "verify") await verifyVideoJob(d);
    else if (d.action === "sync") await syncAfterVideo();
  };

  // ── Nút nổi (Shadow DOM, dock giữa đỉnh trang: hàng nút luôn ở trên cùng, panel / thông báo xếp chồng phía dưới nó; thu gọn được để bấm phần trang bị che) ──
  let host;
  let button;
  let note;
  let delBtn;
  let delPanel;
  let delSummary;
  let delConfirm;
  let delCancel;
  let stopBtn;
  let pubBtn;
  let pubPanel;
  let pubSummary;
  let pubConfirm;
  let pubCopy;
  let pubCancel;
  let pubStopBtn;
  let lBlock;
  let lReq;
  let lReqText;
  let lView;
  let lWarn;
  let lUnc;
  let lUncText;
  let lReconf;
  let lPanel;
  let lSummary;
  let lInput;
  let lConfirm;
  let lCancel;
  let lStop;
  let vBtn;
  let vPanel;
  let vSummary;
  let vConfirm;
  let vAuto;
  let vAutoChk;
  let vCopy;
  let vCancel;
  let vStopBtn;
  let vErrBtn;
  let vUnvBtn;
  // Bố cục dock (nút nổi giữa đỉnh trang): ô nhãn của nút Đồng bộ (đổi chữ KHÔNG xoá icon), ô thông báo + nút ×, vùng xếp chồng, hàng nút, nút thu gọn / mở.
  let syncLbl;
  let noteBox;
  let noteClose;
  let stackBox;
  let btnsBox;
  let foldBtn;
  let foldIcFold;   // chevron lên (đang mở: bấm để thu gọn lên đỉnh)
  let foldIcOpen;   // chevron xuống (đang thu gọn: bấm để mở xuống)
  let foldLbl;
  let foldDot;
  /** Người dùng bấm × ở thông báo hiện tại: ẩn cho tới khi `render` mang chữ KHÁC tới. */
  let noteDismissed = false;
  /** Dock đang thu gọn (chỉ còn nút nhỏ ở đỉnh giữa). Nhớ trong sessionStorage của tab để qua các lần chuyển trang của lượt gắn video; tự mở khi có panel xác nhận / lượt chạy. */
  let collapsed = false;
  const FOLD_KEY = "sellerSync.fold";
  const readFold = () => { try { return globalThis.sessionStorage?.getItem(FOLD_KEY) === "1"; } catch (_) { return false; } };
  const writeFold = () => { try { if (collapsed) globalThis.sessionStorage?.setItem(FOLD_KEY, "1"); else globalThis.sessionStorage?.removeItem(FOLD_KEY); } catch (_) { /* không nhớ được: chỉ mất trạng thái thu gọn qua trang */ } };
  /** Icon outline 16px viết thẳng trong shadow root (stroke = màu chữ của nút) — không font, không ảnh, không tải gì từ mạng. */
  const icon = (paths) => `<svg class="i" viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">${paths}</svg>`;
  const ICONS = {
    sync: icon('<path d="M21 12a9 9 0 0 0-15.5-6.2L3 8"/><path d="M3 3v5h5"/><path d="M3 12a9 9 0 0 0 15.5 6.2L21 16"/><path d="M21 21v-5h-5"/>'),
    eye: icon('<path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/>'),
    video: icon('<rect x="2" y="6" width="14" height="12" rx="2"/><path d="M22 8l-6 4 6 4V8z"/>'),
    trash: icon('<path d="M3 6h18"/><path d="M8 6V4h8v2"/><path d="M19 6l-1 14H6L5 6"/><path d="M10 11v6"/><path d="M14 11v6"/>'),
    down: icon('<path d="M6 9l6 6 6-6"/>'),
    up: icon('<path d="M6 15l6-6 6 6"/>'),
    close: icon('<path d="M18 6L6 18"/><path d="M6 6l12 12"/>'),
  };
  /** planId của kế hoạch đang hiện trên panel nổi — xác nhận gửi kèm đúng planId này (xoá / hiển thị mỗi bên một panel). */
  let panelPlanId = null;
  let pubPanelPlanId = null;
  let lPanelPlanId = null;
  let vPanelPlanId = null;
  const mount = () => {
    if (host || !document.body) return;
    host = document.createElement("div");
    // Dock giữa đỉnh trang: host rộng hết chiều ngang nhưng KHÔNG nhận chuột (pointer-events:none) — chỉ hàng nút / ô thông báo / panel bên trong nhận, nên thanh Lưu / Hiển thị của Seller Centre phía sau vẫn bấm được ở chỗ không bị che.
    host.style.cssText = "position:fixed;left:0;right:0;top:12px;display:flex;justify-content:center;pointer-events:none;z-index:2147483000;";
    const root = host.attachShadow({ mode: "closed" });
    root.innerHTML = `<style>
      .dock{font:12px/1.4 "Segoe UI",Arial,sans-serif;color:#2c2724;display:flex;flex-direction:column;align-items:center;gap:6px;max-width:calc(100vw - 24px);pointer-events:none}
      .stack{display:flex;flex-direction:column;align-items:stretch;gap:6px;width:min(540px,calc(100vw - 24px));max-height:calc(100vh - 96px);overflow-y:auto;pointer-events:none}
      .stack>*{pointer-events:auto;box-sizing:border-box;width:100%}
      .card{background:#fff;border:1px solid #e5e1dd;border-radius:10px;padding:8px 10px;box-shadow:0 2px 8px rgba(0,0,0,.12)}
      button{font:600 12px "Segoe UI",Arial,sans-serif;background:#ee4d2d;color:#fff;border:0;border-radius:6px;padding:5px 10px;cursor:pointer;display:inline-flex;align-items:center;justify-content:center;gap:6px;line-height:1.2;white-space:nowrap}
      button:disabled{opacity:.6;cursor:default}
      .i{width:16px;height:16px;flex:none;display:block}
      .ic{display:inline-flex;align-items:center}
      .danger{background:#b91c1c}
      .grey{background:#e5e1dd;color:#2c2724}
      .ok{background:#15803d}
      .vid{background:#4338ca}
      .bar{display:flex;align-items:center;gap:6px;padding:6px;background:#fff;border:1px solid #e5e1dd;border-radius:12px;box-shadow:0 4px 16px rgba(0,0,0,.16);max-width:calc(100vw - 24px);box-sizing:border-box;pointer-events:auto}
      .btns{display:flex;flex-wrap:wrap;align-items:center;justify-content:center;gap:6px;min-width:0}
      .btns button{padding:8px 12px;border-radius:8px}
      .vsep{align-self:stretch;width:1px;margin:0 4px;background:#e5e1dd}
      .foldbtn{position:relative;flex:none;background:#f3f1ee;color:#2c2724;padding:8px;border-radius:8px}
      .folddot{position:absolute;top:-3px;right:-3px;width:9px;height:9px;border-radius:50%;background:#ee4d2d;border:2px solid #fff;box-sizing:content-box}
      .notebox{display:flex;align-items:flex-start;gap:6px}
      .note{flex:1;min-width:0;max-height:40vh;overflow:auto;text-align:center;white-space:pre-line;overflow-wrap:anywhere}
      .note:empty{display:none}
      .noteclose{flex:none;background:transparent;color:#6b645f;padding:3px;border-radius:6px}
      .noteclose:hover:not(:disabled){background:#f3f1ee}
      .acts{display:flex;flex-wrap:wrap;justify-content:center;gap:6px}
      .acts:not(:has(button:not([hidden]))){display:none}
      .lblock{display:flex;flex-direction:column;gap:6px}
      .lwarn{color:#92400e}
      .panel,.lpanel{padding:8px 10px;border:1px solid #fca5a5;background:#fef2f2;border-radius:10px}
      .ppanel{padding:8px 10px;border:1px solid #86efac;background:#f0fdf4;border-radius:10px}
      .vpanel{padding:8px 10px;border:1px solid #a5b4fc;background:#eef2ff;border-radius:10px}
      .vauto{display:flex;align-items:center;gap:6px;margin:6px 0;cursor:pointer}
      .vauto input{width:auto;margin:0}
      .sum,.lsum,.psum,.vsum{white-space:pre-line}
      input{width:70px;font:12px "Segoe UI",Arial,sans-serif;padding:3px 5px;margin:4px 6px 0 0}
      [hidden]{display:none!important}
      .title{font-weight:700;margin:0 0 4px}
      .t-req{color:#991b1b}
    </style><div class="dock">
      <div class="bar">
        <div class="btns">
          <button class="sync" type="button" title="Đồng bộ danh sách SP của shop này lên app (chỉ đọc)">${ICONS.sync}<span class="lbl sync-lbl">Đồng bộ SP</span></button>
          <button class="ok pub" type="button" title="Đọc các bản nháp đăng được rồi hiển thị lên Shopee (có bước xác nhận)">${ICONS.eye}<span class="lbl">Hiển thị bản nháp</span></button>
          <button class="vid vbtn" type="button" title="Gắn video từ app cho các SP đã có video (có bước xác nhận)">${ICONS.video}<span class="lbl">Gắn video cho SP</span></button>
          <span class="vsep"></span>
          <button class="danger del" type="button" title="Xoá bản nháp của shop này — chọn sản phẩm trên trang Bản nháp rồi bấm nút Xóa của Shopee. Không hoàn tác được. Bấm Xác nhận để bắt đầu.">${ICONS.trash}<span class="lbl">Xoá bản nháp</span></button>
        </div>
        <button class="foldbtn" type="button" title="Thu gọn để xem phần trang bị che"><span class="ic ic-fold">${ICONS.up}</span><span class="ic ic-open" hidden>${ICONS.down}</span><span class="foldlbl" hidden>Product Man</span><span class="folddot" hidden></span></button>
      </div>
      <div class="stack">
        <div class="card lblock" hidden>
          <div class="title t-req">Yêu cầu từ app</div>
          <div class="lreq" hidden><div class="lreqtxt"></div><button class="danger lview" type="button" title="Đọc danh sách SP đang bán rồi hiện tóm tắt để bạn bấm Xác nhận (chưa xoá gì)">Xoá các SP đã chọn</button></div>
          <div class="lwarn" hidden></div>
          <div class="lunc" hidden><div class="lunctxt"></div><button class="danger lreconf" type="button">Xác nhận lại lần xoá trước</button></div>
          <div class="lpanel" hidden><div class="lsum"></div>
            <input class="ltyped" type="text" inputmode="numeric" autocomplete="off" placeholder="gõ số" hidden>
            <button class="danger lgo" type="button">Xác nhận</button> <button class="grey lcancel" type="button">Huỷ</button></div>
          <div class="acts"><button class="danger lstop" type="button" hidden>Dừng xoá SP</button></div>
        </div>
        <div class="panel" hidden><div class="sum"></div>
          <button class="danger go" type="button">Xác nhận</button> <button class="grey cancel" type="button">Huỷ</button></div>
        <div class="acts"><button class="danger stop" type="button" hidden>Dừng xoá</button></div>
        <div class="ppanel" hidden><div class="psum"></div>
          <button class="ok pgo" type="button">Xác nhận</button> <button class="grey pcopy" type="button" hidden>Chép SKU bỏ qua</button> <button class="grey pcancel" type="button">Huỷ</button></div>
        <div class="acts"><button class="ok pstop" type="button" hidden>Dừng hiển thị</button></div>
        <div class="vpanel" hidden><div class="vsum"></div>
          <label class="vauto"><input class="vautochk" type="checkbox" checked> Tự chạy tiếp các đợt sau đến hết</label>
          <button class="vid vgo" type="button">Xác nhận</button> <button class="grey vcopy" type="button" hidden>Chép danh sách bỏ qua</button> <button class="grey vcancel" type="button">Huỷ</button></div>
        <div class="acts"><button class="vid vstop" type="button" hidden>Dừng gắn video</button> <button class="grey verr" type="button" hidden>Chép lỗi</button> <button class="grey vunv" type="button" hidden>Chép chưa xác minh</button></div>
        <div class="card notebox" hidden><div class="note"></div>
          <button class="noteclose" type="button" title="Đóng thông báo" aria-label="Đóng thông báo">${ICONS.close}</button></div>
      </div></div>`;
    syncLbl = root.querySelector(".sync-lbl");
    noteBox = root.querySelector(".notebox");
    noteClose = root.querySelector(".noteclose");
    stackBox = root.querySelector(".stack");
    btnsBox = root.querySelector(".btns");
    foldBtn = root.querySelector(".foldbtn");
    foldIcFold = root.querySelector(".ic-fold");
    foldIcOpen = root.querySelector(".ic-open");
    foldLbl = root.querySelector(".foldlbl");
    foldDot = root.querySelector(".folddot");
    collapsed = readFold();
    button = root.querySelector(".sync");
    note = root.querySelector(".note");
    delBtn = root.querySelector(".del");
    delPanel = root.querySelector(".panel");
    delSummary = root.querySelector(".sum");
    delConfirm = root.querySelector(".go");
    delCancel = root.querySelector(".cancel");
    stopBtn = root.querySelector(".stop");
    pubBtn = root.querySelector(".pub");
    pubPanel = root.querySelector(".ppanel");
    pubSummary = root.querySelector(".psum");
    pubConfirm = root.querySelector(".pgo");
    pubCopy = root.querySelector(".pcopy");
    pubCancel = root.querySelector(".pcancel");
    pubStopBtn = root.querySelector(".pstop");
    lBlock = root.querySelector(".lblock");
    lReq = root.querySelector(".lreq");
    lReqText = root.querySelector(".lreqtxt");
    lView = root.querySelector(".lview");
    lWarn = root.querySelector(".lwarn");
    lUnc = root.querySelector(".lunc");
    lUncText = root.querySelector(".lunctxt");
    lReconf = root.querySelector(".lreconf");
    lPanel = root.querySelector(".lpanel");
    lSummary = root.querySelector(".lsum");
    lInput = root.querySelector(".ltyped");
    lConfirm = root.querySelector(".lgo");
    lCancel = root.querySelector(".lcancel");
    lStop = root.querySelector(".lstop");
    vBtn = root.querySelector(".vbtn");
    vPanel = root.querySelector(".vpanel");
    vSummary = root.querySelector(".vsum");
    vConfirm = root.querySelector(".vgo");
    vAuto = root.querySelector(".vauto");
    vAutoChk = root.querySelector(".vautochk");
    vCopy = root.querySelector(".vcopy");
    vCancel = root.querySelector(".vcancel");
    vStopBtn = root.querySelector(".vstop");
    vErrBtn = root.querySelector(".verr");
    vUnvBtn = root.querySelector(".vunv");
    button.addEventListener("click", async () => { await floatAction(run); });
    noteClose.addEventListener("click", () => { noteDismissed = true; noteBox.hidden = true; });
    foldBtn.addEventListener("click", () => {
      if (!collapsed && foldEngaged()) return;      // đang có panel xác nhận / lượt chạy: không thu gọn (nút Dừng / Xác nhận phải còn thấy)
      collapsed = !collapsed;
      writeFold();
      applyFold();
    });
    pubBtn.addEventListener("click", async () => {
      const r = await preparePublish();
      if (r.ok && !r.empty) syncPanel(false);
    });
    pubConfirm.addEventListener("click", async () => {
      if (!pubPanelPlanId) { render("Chưa có kế hoạch hiển thị trên màn hình — bấm \"Hiển thị bản nháp\" để đọc lại."); return; }
      await floatAction(() => confirmPublish(pubPanelPlanId));
      syncPanel(false);
    });
    pubCancel.addEventListener("click", () => { cancelPublish(); syncPanel(false); });
    pubCopy.addEventListener("click", async () => {
      const r = publishSkippedLabels();
      if (!r.ok) { render(`✗ ${r.error}`); return; }
      try { await globalThis.navigator.clipboard.writeText(r.labels.join("\n")); render(`Đã chép ${r.labels.length} SKU bị bỏ qua vào clipboard.`); }
      catch (e) { render(`✗ Không chép được (${e?.message || e}) — danh sách đủ có trong console (tiền tố [seller-sync]).`); }
    });
    pubStopBtn.addEventListener("click", () => { stopPublish(); });
    vBtn.addEventListener("click", async () => {
      const r = await prepareVideo();
      if (r.ok) syncPanel(false);
    });
    vConfirm.addEventListener("click", async () => {
      if (!vPanelPlanId) { render("Chưa có kế hoạch gắn video trên màn hình — bấm \"Gắn video cho SP\" để đọc lại."); return; }
      await confirmVideo(vPanelPlanId, { autoContinue: vAutoChk.checked });
      syncPanel(false);
    });
    vCancel.addEventListener("click", () => { cancelVideo(); syncPanel(false); });
    vCopy.addEventListener("click", async () => { await copyVideoLines("skipped"); });
    vErrBtn.addEventListener("click", async () => { await copyVideoLines("errors"); });
    vUnvBtn.addEventListener("click", async () => { await copyVideoLines("unverified"); });
    vStopBtn.addEventListener("click", async () => { await stopVideo(); });
    delBtn.addEventListener("click", async () => {
      const r = await prepareDelete();
      if (r.ok && !r.empty) syncPanel(false);
    });
    delConfirm.addEventListener("click", async () => {
      if (!panelPlanId) { render("Chưa có kế hoạch xoá trên màn hình — bấm \"Xoá bản nháp\" để bắt đầu lại."); return; }
      await floatAction(() => confirmDelete(panelPlanId));
      syncPanel(false);
    });
    delCancel.addEventListener("click", () => { cancelDelete(); syncPanel(false); });
    stopBtn.addEventListener("click", () => { stopDelete(); });
    lView.addEventListener("click", async () => {
      const r = await prepareDeleteLive();
      if (r.ok && !r.empty && !r.none) syncPanel(true);
    });
    lConfirm.addEventListener("click", async () => {
      if (!lPanelPlanId) { render("Chưa có kế hoạch xoá SP trên màn hình — bấm \"Xoá các SP đã chọn\" để đọc lại yêu cầu từ app."); return; }
      const r = await floatAction(() => confirmDeleteLive(lPanelPlanId, lInput.value));
      if (!r.typedMismatch) { lInput.value = ""; syncPanel(false); }   // gõ sai: giữ panel + ô gõ để gõ lại
    });
    lCancel.addEventListener("click", () => { cancelDeleteLive(); syncPanel(false); });
    lStop.addEventListener("click", () => { stopDeleteLive(); });
    lReconf.addEventListener("click", async () => { await floatAction(reconfirmDeleteLive); });
    document.body.appendChild(host);
  };
  /** Có panel xác nhận đang mở hoặc lượt nào đang chạy (đồng bộ / xoá / hiển thị / xoá SP theo yêu cầu / gắn video) — lúc đó dock KHÔNG được thu gọn. */
  const foldEngaged = () => busy || anyWriteRunning() || manualVideoView().active === true || !delPanel.hidden || !pubPanel.hidden || !lPanel.hidden || !vPanel.hidden;
  /** Áp trạng thái thu gọn lên dock. Đang có panel / lượt chạy mà đang thu gọn ⇒ tự mở (và nhớ là đã mở, để sau khi tải lại trang thấy luôn kết quả). */
  const applyFold = () => {
    if (!foldBtn) return;
    const engaged = foldEngaged();
    if (collapsed && engaged) { collapsed = false; writeFold(); }
    stackBox.hidden = collapsed;
    btnsBox.hidden = collapsed;
    foldIcFold.hidden = collapsed;
    foldIcOpen.hidden = !collapsed;
    foldLbl.hidden = !collapsed;
    foldDot.hidden = !(collapsed && (!lReq.hidden || !lWarn.hidden || !lUnc.hidden));   // thu gọn mà app đang có yêu cầu / còn kết quả chưa báo: chấm báo trên nút
    foldBtn.disabled = !collapsed && engaged;
    foldBtn.title = collapsed ? "Mở lại bảng điều khiển" : engaged ? "Đang có thao tác — chưa thu gọn được" : "Thu gọn để xem phần trang bị che";
  };
  /** Chép danh sách (SKU<TAB>lý do) vào clipboard từ nút nổi. */
  const copyVideoLines = async (which) => {
    const r = await videoLabels(which);
    if (!r?.ok) { render(`✗ ${r?.error || "Không lấy được danh sách."}`); return; }
    try { await globalThis.navigator.clipboard.writeText(r.lines.join("\n")); render(`Đã chép ${r.lines.length} dòng (${which === "errors" ? "SP lỗi" : which === "unverified" ? "SP chưa xác minh" : "SP bị bỏ qua"}) vào clipboard.`); }
    catch (e) { render(`✗ Không chép được (${e?.message || e}).`); }
  };
  /** Đồng bộ nội dung panel nổi theo `pending` (nguồn sự thật): không có kế hoạch / đang xoá → ẩn; có kế hoạch khác → hiện kế hoạch đó. */
  const syncPanel = (focus) => {
    if (!delPanel) return;
    const p = livePending();
    const lp = p?.kind === "deleteLive" ? p : null;
    if (!lp || deleteLiveSession.running) { lPanel.hidden = true; lPanelPlanId = null; }
    else {
      if (lPanelPlanId !== lp.plan.planId) {
        lPanelPlanId = lp.plan.planId;
        lSummary.textContent = delLiveSummaryOf(lp.plan).text;
        lInput.hidden = lp.plan.oneClick === true;     // chỉ đòi gõ số khi Product Man chưa xác nhận đủ số lượng
        lInput.value = "";
      }
      lPanel.hidden = false;
      if (focus) (lInput.hidden ? lCancel : lInput).focus();   // KHÔNG focus nút đỏ "Xác nhận": lỡ nhấn Enter / Space thì chỉ thành Huỷ, không xoá
    }
    // Khối "Xoá SP theo yêu cầu app": chỉ hiện khi Hub CÓ yêu cầu cho shop này, hoặc đang có kế hoạch / lượt xoá, hoặc còn kết quả chưa báo được Hub.
    const requestShown = delLiveRequest.state === "pending" && !lp && !deleteLiveSession.running;
    lReq.hidden = !requestShown;
    if (requestShown) lReqText.textContent = `App yêu cầu xoá ${delLiveRequest.count} SP của ${delLiveRequest.shopName ?? ""} (shop_id ${delLiveRequest.shopId}) — ${modeShort(delLiveRequest.mode)}`;
    lWarn.hidden = !(lastQueued > 0);
    if (lastQueued > 0) lWarn.textContent = quietNow === true
      ? `Còn ${lastQueued} kết quả xoá chưa gửi được lên Hub — đừng đóng cửa sổ; bấm Đồng bộ SP / Kiểm yêu cầu xoá để gửi lại.`   // bản chép extension của app check đơn mất cùng cửa sổ: đóng là mất hàng đợi
      : `Còn ${lastQueued} kết quả xoá CHƯA báo được Hub — app vẫn thấy các SP đó; extension tự gửi lại ở lần mở popup / đồng bộ sau.`;
    const uncShown = delLiveUnconfirmed !== null && !lp && !deleteLiveSession.running;
    lUnc.hidden = !uncShown;
    if (uncShown) lUncText.textContent = `Đã gửi xoá ${delLiveUnconfirmed.count} SP nhưng CHƯA xác nhận được kết quả — bấm để đọc lại và báo Hub (không xoá thêm gì).`;
    lBlock.hidden = lReq.hidden && lWarn.hidden && lUnc.hidden && lPanel.hidden && !deleteLiveSession.running;
    const dp = p?.kind === "delete" ? p : null;
    if (!dp || uiDelete.running) { delPanel.hidden = true; panelPlanId = null; }
    else {
      if (panelPlanId !== dp.plan.planId) {
        panelPlanId = dp.plan.planId;
        delSummary.textContent = dp.plan.text || DELETE_PREPARE_TEXT;
      }
      delPanel.hidden = false;
    }
    const vp = p?.kind === "video" && p.appDriven !== true ? p : null;
    if (!vp) { vPanel.hidden = true; vPanelPlanId = null; }
    else {
      if (vPanelPlanId !== vp.plan.planId) {
        vPanelPlanId = vp.plan.planId;
        const vs = videoSummaryOf(vp.plan);
        vSummary.textContent = vs.text;
        vConfirm.hidden = vs.count === 0;
        vAuto.hidden = vs.count === 0;
        vAutoChk.checked = true;                                       // mỗi kế hoạch mới: mặc định tự chạy tiếp (user bỏ tick nếu chỉ muốn một đợt)
        vCopy.hidden = vs.skippedCount === 0;
      }
      vPanel.hidden = false;
    }
    const pp = p?.kind === "publish" ? p : null;
    if (!pp || uiPublish.running) { pubPanel.hidden = true; pubPanelPlanId = null; applyFold(); return; }
    if (pubPanelPlanId !== pp.plan.planId) {
      pubPanelPlanId = pp.plan.planId;
      const sum = publishSummaryOf(pp.plan);
      pubSummary.textContent = sum.text;
      pubCopy.hidden = sum.skippedCount === 0;
    }
    pubPanel.hidden = false;
    applyFold();
  };
  /** Hỏi lại URL mỗi giây; đổi (SPA, không tải lại trang) thì vẽ lại dock. */
  const watchUrl = () => {
    let lastUrl = currentUrl();
    let lastKey = shopKeyOfUrl(lastUrl);
    setInterval(() => {
      const u = currentUrl();
      if (u === lastUrl) return;
      lastUrl = u;
      try { render(); } catch (_) { /* dock chưa dựng */ }
      // Cửa sổ xem (im lặng + cờ deleteCheck): đi từ trang chọn shop vào một shop, hoặc sang shop KHÁC ⇒ hỏi Hub shop đó có yêu cầu xoá đang chờ không (autoDeleteCheckAllowed giữ giới hạn 1 lần / shop / phút).
      // Đổi trang TRONG cùng một shop thì không hỏi lại.
      const key = shopKeyOfUrl(u);
      if (key === lastKey) return;
      lastKey = key;
      // Đổi shop (SPA): kế hoạch xoá còn CHỜ xác nhận là của shop trước — gỡ ngay, kẻo nút "Xác nhận" vẫn hiện trên shop khác. Chỉ khi không có gì đang chạy (đang xoá thì để lượt đó tự lo / user bấm Dừng).
      if (!busy && !anyWriteRunning() && pending?.kind === "deleteLive") { cancelDeleteLive(); try { syncPanel(false); } catch (_) { /* dock chưa dựng */ } }
      if (quietNow !== true || deleteCheckNow !== true) return;
      if (key === "picker") return;
      // Yêu cầu của shop trước không còn đúng cho shop này. Chỉ xoá về "unknown" khi lượt hỏi THẬT SỰ sẽ chạy (đến hạn); còn bị giới hạn 60 giây (quay lại shop cũ) thì hiện lại kết quả đã cất của shop đó — không thì nút bị ẩn oan.
      delLiveRequest = autoCheckDue(key) ? { state: "unknown" } : (lastAutoResult.get(key) ?? { state: "unknown" });
      try { render(); } catch (_) { /* dock chưa dựng */ }
      checkDeleteLive().then((r) => { if (r?.skipped) setTimeout(() => { checkDeleteLive().catch(() => {}); }, 3000); }).catch(() => {});   // đang bận lượt khác thì thử lại một lần
    }, 1000);
  };
  const render = (text) => {
    if (typeof text === "string") {
      if (text !== lastText) noteDismissed = false;   // chữ MỚI thì hiện lại dù đã bấm ×
      lastText = text;
    }
    if (!host) mount();
    if (!button) return;
    const deleting = uiDelete.running;
    const publishing = uiPublish.running;
    const noShop = dangOTrangChonShop(currentUrl());   // trang chọn shop: khoá mọi nút BẮT ĐẦU việc (nút Dừng của lượt đang chạy giữ nguyên)
    button.disabled = busy || noShop;
    syncLbl.textContent = busy && !deleting && !publishing && !deleteLiveSession.running ? "Đang bận…" : "Đồng bộ SP";   // chỉ đổi ô nhãn: icon trong nút còn nguyên
    delBtn.disabled = busy || noShop;
    delConfirm.disabled = busy || noShop;
    delCancel.disabled = busy || noShop;
    pubBtn.disabled = busy || noShop;
    pubConfirm.disabled = busy || noShop;
    pubCancel.disabled = busy || noShop;
    lView.disabled = busy || noShop;
    lReconf.disabled = busy || noShop;
    lConfirm.disabled = busy || noShop;
    lCancel.disabled = busy || noShop;
    const vView = manualVideoView();
    vBtn.disabled = busy || noShop || vView.active === true;
    vConfirm.disabled = busy || noShop;
    vCancel.disabled = busy || noShop;
    vStopBtn.hidden = vView.active !== true;
    vStopBtn.disabled = vView.stopping === true;
    vStopBtn.textContent = vView.stopping === true ? "Đang dừng…" : "Dừng gắn video";
    vErrBtn.hidden = vView.active === true || !(videoState.report?.errorCount > 0);
    vUnvBtn.hidden = vView.active === true || !(videoState.report?.unverified > 0);
    lStop.hidden = !deleteLiveSession.running;
    lStop.disabled = deleteLiveSession.stopping;
    lStop.textContent = deleteLiveSession.stopping ? "Đang dừng…" : "Dừng xoá SP";
    pubStopBtn.hidden = !publishing;
    pubStopBtn.disabled = uiPublish.stopping;
    pubStopBtn.textContent = uiPublish.stopping ? "Đang dừng…" : "Dừng hiển thị";
    syncPanel(false);                              // đang xoá thì ẩn panel xác nhận; kế hoạch đổi thì panel đổi theo
    stopBtn.hidden = !deleting;
    stopBtn.disabled = uiDelete.stopping;
    stopBtn.textContent = uiDelete.stopping ? "Đang dừng…" : "Dừng xoá";
    const shown = noShop ? (lastText ? `${NO_SHOP_HINT}\n${lastText}` : NO_SHOP_HINT) : lastText;   // trang chọn shop: gợi ý luôn hiện (× không ẩn được)
    note.textContent = shown;
    noteBox.hidden = !shown || (noteDismissed && !noShop);
    applyFold();
  };

  chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
    switch (msg?.type) {
      case "SELLER_SYNC_RUN": respond(run(), sendResponse); return true;
      case "SELLER_DELETE_PREPARE": prepareDelete().then(sendResponse); return true;
      case "SELLER_DELETE_CONFIRM": respond(confirmDelete(msg.planId), sendResponse); return true;
      case "SELLER_DELETE_CANCEL": sendResponse(cancelDelete()); return false;
      case "SELLER_DELETE_STOP": sendResponse(stopDelete()); return false;
      case "SELLER_DELETE_STATUS": sendResponse(deleteStatus()); return false;
      case "SELLER_PUBLISH_PREPARE": preparePublish().then(sendResponse); return true;
      case "SELLER_PUBLISH_CONFIRM": respond(confirmPublish(msg.planId), sendResponse); return true;
      case "SELLER_PUBLISH_CANCEL": sendResponse(cancelPublish()); return false;
      case "SELLER_PUBLISH_STOP": sendResponse(stopPublish()); return false;
      case "SELLER_PUBLISH_STATUS": sendResponse(publishStatus()); return false;
      case "SELLER_PUBLISH_LABELS": sendResponse(publishSkippedLabels()); return false;
      case "SELLER_DELLIVE_CHECK": checkDeleteLive({ manual: true }).then(sendResponse); return true;
      case "SELLER_DELLIVE_PREPARE": prepareDeleteLive().then(sendResponse); return true;
      case "SELLER_DELLIVE_CONFIRM": respond(confirmDeleteLive(msg.planId, msg.typed), sendResponse); return true;
      case "SELLER_DELLIVE_CANCEL": sendResponse(cancelDeleteLive()); return false;
      case "SELLER_DELLIVE_STOP": sendResponse(stopDeleteLive()); return false;
      case "SELLER_DELLIVE_STATUS": sendResponse(deleteLiveStatus()); return false;
      case "SELLER_DELLIVE_RECONFIRM": respond(reconfirmDeleteLive(), sendResponse); return true;
      case "SELLER_VIDEO_PREPARE": prepareVideo().then(sendResponse); return true;
      case "SELLER_VIDEO_CONFIRM": confirmVideo(msg.planId, { autoContinue: msg.autoContinue === true }).then(sendResponse); return true;
      case "SELLER_VIDEO_CANCEL": sendResponse(cancelVideo()); return false;
      case "SELLER_VIDEO_STOP": stopVideo().then(sendResponse); return true;
      case "SELLER_VIDEO_STATUS": videoStatus().then(sendResponse); return true;
      case "SELLER_VIDEO_LABELS": videoLabels(msg.which).then(sendResponse); return true;
      default: return false;
    }
  });

  /** Cờ trong URL hash báo "mở để xoá SP theo yêu cầu app" (ghép bởi app check đơn khi Product Man nhờ "Mở shop để xoá"). Hash dạng `#shopee-tools=xoa-sp` hoặc ghép với khoá khác bằng `&`. */
  const DELETE_MARKER = "shopee-tools=xoa-sp";
  const hasDeleteMarker = (hash) => typeof hash === "string" && hash.replace(/^#/, "").split("&").includes(DELETE_MARKER);
  /** Tự bước 1 của xoá SP theo yêu cầu app (hỏi Hub + đọc hết SP đang hoạt động) rồi mở bảng tóm tắt kèm nút "Xác nhận". KHÔNG xoá gì. */
  const autoOpenDeleteLive = async () => {
    const r = await prepareDeleteLive();
    if (r?.ok && !r.empty && !r.none) syncPanel(true);
    return r;
  };

  // "Tự động Product Man": app Suite điều khiển Đồng bộ SP / gắn video / xoá bản nháp qua window.postMessage (cổng + sổ trạng thái ở app-drive.js). Việc thật đi ĐÚNG hàm của nút bấm tay (run / prepareVideo / confirmVideo…).
  // Không có khoá (mọi Brave ngoài cửa sổ xem của app) ⇒ getKey trả null ⇒ mọi tin bị bỏ im lặng.
  globalThis.__shopeeSellerAppDrive?.create({
    win: globalThis,
    getKey: async () => { await quietReady; return appDriveKeyNow; },
    canDelete: async () => { await quietReady; return deleteDraftsNow === true && appDriveKeyNow !== null; },
    canDeleteLive: async () => { await quietReady; return deleteLiveNow === true && appDriveKeyNow !== null; },
    storage: {
      get: (k) => { try { return globalThis.sessionStorage?.getItem(k) ?? null; } catch (_) { return null; } },
      set: (k, v) => { try { globalThis.sessionStorage?.setItem(k, v); } catch (_) { /* bỏ */ } },
    },
    ops: {
      url: currentUrl,
      // Shop của tab theo Shopee shop_info (khi URL không còn cnsc_shop_id): CHÍNH đầu đọc của panel (core.readShopInfo + fetchJsonTimed ≤30s). Trả {id, error}; trang chọn shop ⇒ {id:null} (không có shop để nhận).
      // Chỉ GỘP các lần gọi đang bay cùng URL — KHÔNG nhớ kết quả (mỗi lượt xoá đọc mới), lỗi / ném đồng bộ cũng gỡ khỏi "đang bay".
      shopId: () => {
        const href = currentUrl();
        if (dangOTrangChonShop(href)) return Promise.resolve({ id: null, error: null });
        if (tabShopBay?.href === href) return tabShopBay.p;
        const the = {};
        const p = (async () => {
          try {
            const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
            const cds = cookies?.cds;
            if (typeof cds !== "string" || !cds) return { id: null, error: "không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại" };
            const shop = await core.readShopInfo(fetchJsonTimed, cds);
            return { id: String(shop.shopId), error: null };
          } catch (e) {
            return { id: null, error: e?.message || String(e) };
          } finally {
            if (tabShopBay?.the === the) tabShopBay = null;
          }
        })();
        tabShopBay = { href, p, the };   // IIFE luôn await ít nhất một lần ⇒ `finally` chạy SAU dòng này
        return p;
      },
      text: () => lastText,
      run: async () => {
        try { await send({ type: "SELLER_VIDEO_PREPARE_SYNC" }); } catch (_) { /* bỏ qua */ }
        let r = await run();
        for (let retry = 0; retry < 2 && r?.ok !== true && /gắn video/i.test(String(r?.error ?? r?.text ?? "")); retry++) {
          await sleep(400);
          try { await send({ type: "SELLER_VIDEO_PREPARE_SYNC" }); } catch (_) { /* bỏ qua */ }
          r = await run();
        }
        return r;
      },
      prepareVideo: (opts) => prepareVideo(opts),
      livePlanId: () => { const p = livePending(); return p?.kind === "video" ? p.plan.planId : null; },
      confirmVideo: (planId, o) => confirmVideo(planId, o),
      startPreplannedVideo: (plan, o) => startPreplannedVideo(plan, o),
      cancelVideo: () => cancelVideo(),
      stopVideo: (o) => stopVideo(o),
      prepareDelete: () => prepareDelete(),
      liveDeletePlan: () => { const p = livePending(); return p?.kind === "delete" ? { planId: p.plan.planId } : null; },
      confirmDelete: (planId) => confirmDelete(planId),
      cancelDelete: () => cancelDelete(),
      stopDelete: () => stopDelete(),
      deleteGet: () => ({
        running: uiDelete.running || deleteFinalizing,
        stopping: uiDelete.stopping,
        progress: uiDelete.progress ?? (deleteFinalizing ? lastText : null),
        hasRun: readDeleteRun() !== null,
        navigating: readDeleteRun()?.navigating === true && uiDelete.running !== true,
        removed: (uiDelete.run ?? readDeleteRun())?.removed ?? null,
      }),
      // Xoá SP ĐANG BÁN theo yêu cầu (tự xoá): CHÍNH các hàm của panel ("Xoá các SP đã chọn" = prepareDeleteLive, "Xác nhận" = confirmDeleteLive) — không có đường xoá thứ hai.
      prepareDeleteLive: () => prepareDeleteLive(),
      liveDeleteLivePlan: () => {
        const p = livePending();
        return p?.kind === "deleteLive"
          ? { planId: p.plan.planId, count: p.plan.items.length, shopId: p.plan.shopId, requestId: p.plan.requestId, oneClick: p.plan.oneClick === true, confirmedCount: p.plan.confirmedCount ?? null, oneClickWhy: p.plan.oneClickWhy ?? null, autoDelete: p.plan.autoDelete === true }
          : null;
      },
      confirmDeleteLive: (planId, typed) => confirmDeleteLive(planId, typed),
      finalizeDeleteLiveEmpty: (p) => finalizeDeleteLiveEmpty(p),
      cancelDeleteLive: () => cancelDeleteLive(),
      stopDeleteLive: () => stopDeleteLive(),
      deleteLiveGet: () => ({ running: deleteLiveSession.running, progress: deleteLiveSession.progress ? progressText(deleteLiveSession.progress) : null }),
      // Hiển thị bản nháp tự động (sau Auto Upload): tái dùng đúng nút "Hiển thị bản nháp" (preparePublish + confirmPublish).
      preparePublish: () => preparePublish(),
      livePublishPlan: () => { const p = livePending(); return p?.kind === "publish" ? { planId: p.plan.planId } : null; },
      confirmPublish: (planId) => confirmPublish(planId),
      cancelPublish: () => cancelPublish(),
      stopPublish: () => stopPublish(),
      publishGet: () => ({ running: uiPublish.running || publishFinalizing, stopping: uiPublish.stopping, progress: uiPublish.progress ?? (publishFinalizing ? lastText : null), hasRun: readPublishRun() !== null }),
      videoGet: async () => { try { const r = await send({ type: "SELLER_VIDEO_GET" }); return r && typeof r === "object" ? r : null; } catch (_) { return null; } },
    },
  });

  mount();
  render();
  // Seller Centre là SPA: URL đổi không tải lại trang ⇒ hỏi lại mỗi giây, đổi thì vẽ lại dock (bật / khoá nút theo trang chọn shop).
  watchUrl();
  showSavedResult();                               // sau khi tải lại: hiện lại kết quả thao tác trước (≤ 2 phút) rồi xoá — KHÔNG tự chạy thao tác nào
  resumeUiPublish().catch(() => {});               // đang giữa lượt hiển thị bằng giao diện (user ĐÃ bấm Xác nhận, trạng thái ≤ 30 phút trong sessionStorage của tab) và đang ở trang Bản nháp → chạy tiếp
  resumeUiDelete().catch(() => {});                // đang giữa lượt xoá bản nháp bằng giao diện (user ĐÃ bấm Xác nhận, trạng thái ≤ 30 phút) và đang ở trang Bản nháp → chạy tiếp. Không ở trang Bản nháp → bỏ trạng thái, ghi thất bại, không bấm gì
  videoHello().catch(() => {});                    // vào trang khu SP: background có việc gắn video cho trang này không? (chỉ khi background xác nhận tab + đúng SP đang chờ mới làm gì)
  checkDeleteLive().catch(() => {});               // vào trang: Hub có yêu cầu xoá SP của shop này không? (chỉ hỏi — hiện nút "Xoá các SP đã chọn", không đọc / xoá gì). Chế độ im lặng (app check đơn): KHÔNG hỏi — người dùng bấm "Kiểm yêu cầu xoá" ở popup; NGOẠI LỆ cửa sổ xem (cờ deleteCheck): tự hỏi khi đang trong một shop (autoDeleteCheckAllowed) và khi URL SPA chuyển vào shop khác (watchUrl)
  // Cờ "Mở shop để xoá" (Product Man → app check đơn mở shop, rồi chuyển cửa sổ tới danh sách SP đang bán kèm `#shopee-tools=xoa-sp`): CHỈ khi URL có cờ này, kể cả ở chế độ im lặng, extension TỰ đọc yêu cầu xoá + SP đang bán
  // (chỉ đọc) và mở sẵn bảng xoá (tóm tắt + nút "Xác nhận"). Vẫn KHÔNG tự xoá gì — phải bấm Xác nhận. Không có cờ ⇒ im lặng như cũ.
  if (hasDeleteMarker(location.hash)) autoOpenDeleteLive().catch(() => {});

})();
