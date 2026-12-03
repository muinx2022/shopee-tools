/**
 * Shopee Seller Sync — content script trên banhang.shopee.vn: nút nổi "Đồng bộ SP" + "Xoá tất cả bản nháp" và nhận lệnh từ popup.
 * Đồng bộ CHỈ ĐỌC (fetch GET cùng origin, cookie của trang). Xoá bản nháp (GĐ14) là thao tác GHI duy nhất: POST tới ĐÚNG API xoá bản nháp qua
 * core.makePostJson, sau khi đọc hết bản nháp + live, user gõ đúng số lượng cho ĐÚNG kế hoạch (planId); trạng thái xoá (đang chạy, tiến độ, nút
 * Dừng) nằm Ở ĐÂY — đóng / mở popup không mất. Hiển thị tất cả bản nháp (publish_product) đi cùng khuôn nhưng không bắt gõ số (không mất dữ liệu): đọc hết
 * bản nháp → chia đăng được (validation_flag bit 16) / bỏ qua → user bấm Xác nhận (kèm planId) → đăng theo lô. Một cờ `busy` chung trong tab + một khoá chung
 * giữa các tab (background): đang đồng bộ / xoá / hiển thị thì không chạy việc khác, kể cả ở tab khác.
 * GĐ15 đợt 2 — "Xoá SP theo yêu cầu app": hỏi Hub yêu cầu xoá đang chờ của ĐÚNG shop của tab, đọc hết SP đang hoạt động, user gõ số SP sẽ xoá, xoá theo lô qua cầu nối
 * (id chỉ từ yêu cầu của Hub, hỏi lại Hub + đọc lại live ngay trước lô 1), đọc lại live xác nhận, BÁO KẾT QUẢ LÊN HUB TRƯỚC rồi mới đồng bộ lại.
 * GĐ11b — "Gắn video": ở đây chỉ (1) lập kế hoạch (đọc SP + hỏi app Shopee Upload qua background), (2) làm MỘT SP khi background giao việc ở trang sửa SP, (3) đồng bộ Hub cuối lượt.
 * Cả lượt (nhiều lần chuyển trang, khoá chung, hàng đợi, dừng) do BACKGROUND giữ (video-run.js) — content script chết mỗi lần chuyển trang nên không giữ được gì.
 */
(() => {
  if (globalThis.__shopeeSellerSyncContent) return;
  globalThis.__shopeeSellerSyncContent = true;
  const core = globalThis.__shopeeSellerSyncCore;
  if (!core) return;

  let busy = false;
  let lastText = "";
  /** Kế hoạch đã hiện cho user, đang chờ xác nhận (xoá: gõ số; hiển thị: bấm Xác nhận): { kind: "delete" | "publish" | "deleteLive", plan, at }. Chỉ MỘT kế hoạch
   * một lúc (đọc kế hoạch mới thì bỏ kế hoạch cũ); chỉ sống PENDING_MS. */
  let pending = null;
  const PENDING_MS = 3 * 60 * 1000;
  const HEARTBEAT_MS = 10_000;
  /** Mỗi lần prepare / huỷ (của từng việc) tăng lên: prepare đang đọc dở mà bị huỷ thì bỏ kết quả. */
  const prepareTokens = { delete: 0, publish: 0, deleteLive: 0, video: 0 };
  const deleteSession = core.createDeleteSession();
  const publishSession = core.createPublishSession();
  const deleteLiveSession = core.createDeleteLiveSession();
  /** Đang có lượt GHI nào chạy (xoá bản nháp / hiển thị / xoá SP đang bán) — chỉ một lượt một lúc. */
  const anyWriteRunning = () => deleteSession.running || publishSession.running || deleteLiveSession.running;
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
      if (res.status === 429) throw new Error(core.RATE_LIMIT_MSG);
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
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
  // Hiển thị bản nháp POST qua cầu nối sang main world của trang (page-bridge.js): header chống bot Af-Ac-Enc-Sz-Token chỉ có ở window.fetch của TRANG.
  const bridgeTimers = { win: globalThis, setTimer: (f, ms) => setTimeout(f, ms), clearTimer: (h) => clearTimeout(h) };
  const publishPostJson = core.makeBridgePostJson(bridgeTimers);
  const bridgePing = core.makeBridgePing(bridgeTimers);                  // bắt tay trước lô 1: page-bridge.js đã nạp chưa
  // Xoá SP đang bán cũng đi qua cầu nối (cùng lý do: header chống bot của trang), nhưng một hàm riêng chỉ gửi được ĐÚNG path xoá.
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
  const acquireLock = async (kind) => {
    let r;
    try { r = await send({ type: "SELLER_LOCK_ACQUIRE", kind }); } catch (e) { r = { ok: false, error: e?.message || String(e) }; }
    if (!r?.ok) {
      const h = r?.holder;
      if (h) {
        return {
          ok: false,
          error: `đang chạy ở tab khác (${LOCK_LABELS[h.kind] ?? "đồng bộ"}, ${Math.round((h.ageMs ?? 0) / 1000)} giây trước) — chờ tab đó xong`,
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
        if (!x?.ok) { console.log("[seller-sync] mất khoá chung giữa các tab — dừng xoá / hiển thị nếu đang chạy"); deleteSession.stop(); publishSession.stop(); deleteLiveSession.stop(); }
      }).catch(() => {});
    }, HEARTBEAT_MS);
    return { ok: true, release: async () => { clearInterval(timer); await send({ type: "SELLER_LOCK_RELEASE", token: r.token }).catch(() => {}); } };
  };

  const describe = (r) => {
    if (!r.ok) return `✗ Không đồng bộ: ${r.error}${r.pushed ? "" : " (chưa gửi gì lên Hub)"}`;
    const s = r.snapshot.stats;
    const secs = ((r.snapshot.finishedAt - r.snapshot.startedAt) / 1000).toFixed(1);
    return `✓ Đã đồng bộ ${r.snapshot.shopName ?? ""} (shop_id ${r.snapshot.shopId}): ${s.live} đang hoạt động, ${s.draft} bản nháp` +
      (s.unreadable ? `, ${s.unreadable} không đọc được` : "") + (s.noSku ? `, ${s.noSku} không có SKU` : "") +
      `; Hub đánh dấu ${r.push?.response?.gone ?? 0} SP không còn · ${secs} giây`;
  };

  /** Một lượt đồng bộ (không đụng cờ busy / khoá — người gọi giữ). */
  const syncOnce = async (lines) => {
    const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
    const r = await core.syncAndPush({
      fetchJson, cds: cookies?.cds, shopUserId: cookies?.shopUserId, sleep, log: logTo(lines),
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

  // ── Xoá tất cả bản nháp (GĐ14) ──

  const summaryOf = (plan) => ({
    planId: plan.planId, shopName: plan.shopName, shopId: plan.shopId, count: plan.items.length, preview: plan.preview, unreadable: plan.unreadable,
    excludedLive: plan.excludedLive?.length ?? 0,
  });

  /** Bước 1: đọc hết bản nháp + live (đủ chốt "đọc đủ"), giữ kế hoạch chờ user gõ số. Chưa xoá gì. */
  const prepareDelete = async () => {
    if (reloadingNow) { render(`✗ ${RELOADING_MSG}`); return { ok: false, error: RELOADING_MSG }; }
    if (busy || anyWriteRunning()) { render(`✗ ${BUSY_MSG}`); return { ok: false, error: BUSY_MSG }; }
    busy = true;
    pending = null;
    const token = ++prepareTokens.delete;
    render("Đang đọc toàn bộ bản nháp và SP đang hoạt động (mọi trang)…");
    const lines = [];
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await core.prepareDeleteDrafts({ fetchJson, cds: cookies?.cds, sleep, log: logTo(lines) });
      if (token !== prepareTokens.delete) { render("Đã huỷ — không xoá gì."); return { ok: false, error: "đã huỷ trong lúc đọc", cancelled: true }; }
      if (!r.ok) { render(`✗ Không đọc được bản nháp: ${r.error}`); return { ok: false, error: r.error }; }
      if (r.empty) {
        const text = `Shop ${r.plan.shopName ?? ""} (shop_id ${r.plan.shopId}) không có bản nháp nào để xoá` +
          (r.plan.excludedLive.length ? ` (${r.plan.excludedLive.length} id trùng SP đang hoạt động đã bị loại).` : ".");
        render(text);
        return { ok: true, empty: true, text };
      }
      pending = { kind: "delete", plan: r.plan, at: Date.now() };
      const summary = summaryOf(r.plan);
      if (summary.unreadable > 0) console.log("[seller-sync]", `${summary.unreadable} dòng bản nháp không đọc được id — sẽ KHÔNG bị xoá`);
      render(`Sẵn sàng xoá ${summary.count} bản nháp của ${summary.shopName ?? ""} (shop_id ${summary.shopId}) — gõ ${summary.count} để xác nhận.`);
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

  /** Huỷ. Đang xoá (kể cả vừa bấm Xoá, chưa kịp gửi lô nào) → KHÔNG được báo "không xoá gì": chuyển thành Dừng xoá. */
  const cancelDelete = () => {
    if (deleteSession.running) {
      deleteSession.stop();
      const text = "Đang xoá — Huỷ đã chuyển thành Dừng xoá (lô đang gửi dở sẽ chạy xong, từ lô sau không gửi gì).";
      render(text);
      return { ok: true, stopping: true, text };
    }
    prepareTokens.delete++;  // prepare đang đọc dở (nếu có) sẽ bỏ kết quả
    if (pending?.kind === "delete") pending = null;
    render("Đã huỷ — không xoá gì.");
    return { ok: true, stopping: false, text: "Đã huỷ — không xoá gì." };
  };

  /** Bước 2: user đã gõ số cho kế hoạch `planId`. Xoá theo lô (có nút Dừng), đọc lại để xác nhận, rồi tự đồng bộ lên Hub. */
  const confirmDelete = async (typed, planId) => {
    // Từ chối nào cũng HIỆN trên nút nổi (đường bấm từ panel khi popup đã đóng không có chỗ nào khác để thấy lý do).
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning()) return refuse({ error: BUSY_MSG });
    if (livePending()?.kind !== "delete") {                      // chưa có / quá hạn (livePending dọn) / đang giữ kế hoạch hiển thị
      return refuse({ error: "kế hoạch xoá đã quá hạn (3 phút) hoặc chưa có — bấm \"Xoá tất cả bản nháp\" để đọc lại danh sách" });
    }
    if (typeof planId !== "string" || planId !== pending.plan.planId) {
      return refuse({
        stalePlan: true,
        error: `kế hoạch đang hiện trên màn hình không phải kế hoạch hiện tại (shop ${pending.plan.shopName ?? ""}, shop_id ${pending.plan.shopId}, ` +
          `${pending.plan.items.length} bản nháp) — không xoá gì; đọc lại danh sách rồi gõ xác nhận`,
      });
    }
    busy = true;
    const handle = deleteSession.begin();          // cờ dừng có NGAY (trước mọi await): Huỷ / Dừng bấm ngay sau Xoá vẫn có tác dụng
    render("Đang chuẩn bị xoá…");
    const plan = pending.plan;
    const lines = [];
    let lock = null;
    try {
      lock = await acquireLock("delete");
      if (!lock.ok) { const text = `✗ ${lock.error}`; render(text); return { ok: false, error: lock.error, text }; }
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await handle.run({
        fetchJson, postJson, cds: cookies?.cds, sleep, log: logTo(lines), progress: (p) => render(progressText(p)),
      }, plan, typed);
      if (r.typedMismatch) {                       // gõ sai: chưa xoá gì, kế hoạch còn nguyên để gõ lại
        render(`✗ ${r.error}`);
        return { ok: false, text: `✗ ${r.error}`, typedMismatch: true };
      }
      pending = null;
      let text;
      const still = r.remainingIds?.length ? `\nid đã gửi xoá mà vẫn còn: ${core.idList(r.remainingIds)}` : "";
      if (still) console.log("[seller-sync] id đã gửi xoá mà vẫn còn (đủ danh sách):", r.remainingIds.join(", "));
      const shrunk = r.shrunk
        ? `\nKế hoạch ${r.shrunk.planned} → chỉ gửi ${r.shrunk.toSend} (không còn trong bản nháp: ${r.shrunk.notInDrafts}, đã lên live: ${r.shrunk.nowLive}).` : "";
      if (r.shopChanged || (!r.ok && !r.sentAny && !r.stopped)) text = `✗ ${r.error}`;
      else if (r.stopped && !r.sentAny && r.remainingTotal === null) text = "Đã dừng: chưa gửi lô nào — không xoá gì.";
      // Đã gửi POST rồi dừng mà đọc lại xác nhận lỗi: không biết còn bao nhiêu — KHÔNG được báo "không xoá gì".
      else if (r.stopped && r.remainingTotal === null) text = `Đã dừng: đã gửi ${r.sentBatches}/${r.totalBatches} lô (${r.sentIds} id) nhưng không xác nhận được còn bao nhiêu bản nháp (${r.error}) — bấm Đồng bộ SP để kiểm tra.`;
      else if (r.stopped) text = `Đã dừng: đã xoá ${r.deleted}, còn ${r.remainingTotal} bản nháp (gửi ${r.sentBatches}/${r.totalBatches} lô).${still}`;
      else if (r.ok && r.requested === 0) text = "Không còn bản nháp nào trong kế hoạch để xoá (đã mất khỏi bản nháp hoặc đã lên live).";
      else if (r.ok) text = `✓ Đã xoá ${r.deleted}/${r.requested} bản nháp của ${plan.shopName ?? ""} (shop_id ${plan.shopId}); còn ${r.remainingTotal} bản nháp.`;
      else text = `✗ ${r.error}`;
      text += shrunk;
      // Đã gửi POST nào (kể cả lô lỗi) hoặc dừng → đồng bộ lại để Hub / app thấy trạng thái thật. Shop đã đổi thì KHÔNG đồng bộ (dữ liệu shop khác).
      let syncOk = false;
      if ((r.sentAny || r.stopped) && !r.skipSync) {
        render(`${text}\nĐang đồng bộ lại lên Hub…`);
        try { const s = await syncOnce(lines); syncOk = s.ok === true; text += "\n" + describe(s); } catch (e) { text += `\n✗ Đồng bộ lại lỗi: ${e?.message || e}`; }
      }
      render(text);
      return withReload({ ok: Boolean(r.ok), stopped: Boolean(r.stopped), text, log: lines }, "delete", writeFlags(r, { syncOk }));
    } catch (e) {
      pending = null;
      const text = `✗ Lỗi: ${e?.message || e}`;
      render(text);
      return { ok: false, text };
    } finally {
      handle?.release();
      await lock?.release?.();
      busy = false;
      render();
    }
  };

  const progressText = (p) => p?.text ?? "";

  /** Nút "Dừng xoá": chỉ có tác dụng khi đang có lượt xoá chạy. Lô đang gửi dở chạy xong; từ lô sau không gửi gì. */
  const stopDelete = () => {
    const stopped = deleteSession.stop();
    if (stopped) render(progressText(deleteSession.progress) || "Đang dừng…");
    return { ok: stopped, text: stopped ? "Đã nhận lệnh dừng — lô đang gửi dở sẽ chạy xong." : "Không có lượt xoá nào đang chạy." };
  };

  /** Kế hoạch còn hiệu lực (chưa quá hạn) hay null — dọn luôn kế hoạch quá hạn. */
  const livePending = () => {
    if (pending && Date.now() - pending.at > PENDING_MS) pending = null;
    return pending;
  };

  const deleteStatus = () => {
    const p = livePending();
    return {
      running: deleteSession.running, stopping: deleteSession.stopping, progress: deleteSession.progress ? progressText(deleteSession.progress) : null,
      pending: p?.kind === "delete" ? summaryOf(p.plan) : null,
    };
  };

  // ── Hiển thị tất cả bản nháp (đăng hàng loạt) — cùng khuôn với xoá, không bắt gõ số ──

  const publishSummaryOf = (plan) => {
    const s = {
      planId: plan.planId, shopName: plan.shopName, shopId: plan.shopId, count: plan.items.length, skippedCount: plan.skipped.length,
      skippedPreview: plan.skippedLabels.slice(0, core.LIMITS.previewNames),
      noFlag: plan.noFlag, excludedLive: plan.excludedLive.length, unreadable: plan.unreadable,
    };
    return { ...s, text: publishText(s) };
  };
  const skippedLine = (s) => `SKU bỏ qua: ${s.skippedPreview.join(", ")}${s.skippedCount > s.skippedPreview.length ? ` và ${s.skippedCount - s.skippedPreview.length} SP khác` : ""}`;
  /** Nội dung hộp xác nhận (popup và nút nổi dùng chung một chuỗi). */
  const publishText = (s) => [
    `Sẽ hiển thị ${s.count} SP của ${s.shopName ?? ""} (shop_id ${s.shopId}); bỏ qua ${s.skippedCount} SP chưa đủ điều kiện (link Hiển thị mờ).`,
    ...(s.skippedCount > 0 ? [skippedLine(s)] : []),
    ...(s.noFlag > 0 ? [`${s.noFlag} dòng không có validation_flag — coi là chưa đủ điều kiện`] : []),
    ...(s.excludedLive > 0 ? [`Bỏ qua ${s.excludedLive} bản nháp trùng id SP đang bán`] : []),
    ...(s.unreadable > 0 ? [`${s.unreadable} dòng không đọc được id — sẽ KHÔNG bị đăng`] : []),
    "Bấm Xác nhận để hiển thị.",
  ].join("\n");

  /** Bước 1: đọc hết bản nháp (đủ chốt "đọc đủ"), chia đăng được / bỏ qua, giữ kế hoạch chờ bấm Xác nhận. Chưa đăng gì. */
  const preparePublish = async () => {
    if (reloadingNow) { render(`✗ ${RELOADING_MSG}`); return { ok: false, error: RELOADING_MSG }; }
    if (busy || anyWriteRunning()) { render(`✗ ${BUSY_MSG}`); return { ok: false, error: BUSY_MSG }; }
    busy = true;
    pending = null;
    const token = ++prepareTokens.publish;
    render("Đang đọc toàn bộ bản nháp (mọi trang)…");
    const lines = [];
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await core.preparePublishDrafts({ fetchJson, cds: cookies?.cds, sleep, log: logTo(lines) });
      if (token !== prepareTokens.publish) { render("Đã huỷ — không hiển thị gì."); return { ok: false, error: "đã huỷ trong lúc đọc", cancelled: true }; }
      if (!r.ok) { render(`✗ Không đọc được bản nháp: ${r.error}`); return { ok: false, error: r.error }; }
      const summary = publishSummaryOf(r.plan);
      if (r.empty) {
        const text = `Shop ${r.plan.shopName ?? ""} (shop_id ${r.plan.shopId}) không có bản nháp nào đủ điều kiện để hiển thị` +
          (summary.skippedCount > 0 ? `; ${summary.skippedCount} SP bị bỏ qua (link Hiển thị mờ). ${skippedLine(summary)}` : ".") +
          (summary.excludedLive > 0 ? ` Bỏ qua ${summary.excludedLive} bản nháp trùng id SP đang bán.` : "");
        render(text);
        return { ok: true, empty: true, text };
      }
      pending = { kind: "publish", plan: r.plan, at: Date.now() };
      render(`Sẵn sàng hiển thị ${summary.count} SP của ${summary.shopName ?? ""} (shop_id ${summary.shopId}); bỏ qua ${summary.skippedCount} — bấm Xác nhận.`);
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

  /** Huỷ. Đang hiển thị (kể cả vừa bấm Xác nhận, chưa kịp gửi lô nào) → chuyển thành Dừng, KHÔNG báo "không hiển thị gì" khi vẫn đang đăng. */
  const cancelPublish = () => {
    if (publishSession.running) {
      publishSession.stop();
      const text = "Đang hiển thị — Huỷ đã chuyển thành Dừng hiển thị (lô đang gửi dở sẽ chạy xong, từ lô sau không gửi gì).";
      render(text);
      return { ok: true, stopping: true, text };
    }
    prepareTokens.publish++;
    if (pending?.kind === "publish") pending = null;
    render("Đã huỷ — không hiển thị gì.");
    return { ok: true, stopping: false, text: "Đã huỷ — không hiển thị gì." };
  };

  /** Câu kết quả cuối của một lượt hiển thị (kèm gộp lỗi theo SP: "12 SP: …"). */
  const publishResultText = (r, plan) => {
    const failed = r.failedItems ?? [];
    const tail = failed.length > 0 ? ` (${failed.length} lỗi: ${r.errorGroups.map((g) => `${g.count} SP: ${g.message}`).join("; ")})` : "";
    const failedSet = new Set(failed.map((f) => f.id));
    const unconfirmed = (r.remainingIds ?? []).filter((id) => !failedSet.has(id));
    const still = unconfirmed.length > 0 ? `\n${unconfirmed.length} SP response báo thành công nhưng vẫn còn trong bản nháp: ${core.idList(unconfirmed)}` : "";
    if (failed.length > 0) console.log("[seller-sync] SP hiển thị lỗi (đủ danh sách):", failed.map((f) => `${f.id}: ${f.message}`).join(" | "));
    if (unconfirmed.length > 0) console.log("[seller-sync] id đã gửi hiển thị mà vẫn còn trong bản nháp (đủ danh sách):", unconfirmed.join(", "));
    let text;
    if (r.shopChanged || (!r.ok && !r.sentAny && !r.stopped)) text = `✗ ${r.error}`;
    else if (r.stopped && !r.sentAny && r.remainingTotal === null) text = "Đã dừng: chưa gửi lô nào — không hiển thị gì.";
    else if (r.remainingTotal === null) text = `✗ ${r.error}${tail ? `\n${tail.trim()}` : ""}`;                  // đã gửi POST nhưng không đọc lại được
    else if (r.stopped) text = `Đã dừng: đã hiển thị ${r.published}/${r.requested} SP, còn ${r.remainingTotal} bản nháp (gửi ${r.sentBatches}/${r.totalBatches} lô)${tail}.${still}`;
    else if (r.failedBatch) text = `✗ ${r.error}${tail ? `\n${tail.trim()}` : ""}`;
    else if (r.ok && r.requested === 0) text = "Không còn bản nháp nào trong kế hoạch đủ điều kiện để hiển thị (đã mất khỏi bản nháp hoặc không còn đủ điều kiện).";
    else text = `${r.ok ? "✓" : "✗"} Đã hiển thị ${r.published}/${r.requested} SP của ${plan.shopName ?? ""} (shop_id ${plan.shopId}); còn ${r.remainingTotal} bản nháp${tail}.${still}`;
    if (r.shrunk) {
      text += `\nKế hoạch ${r.shrunk.planned} → chỉ gửi ${r.shrunk.toSend} (không còn trong bản nháp: ${r.shrunk.notInDrafts}, trùng SP đang bán: ${r.shrunk.nowLive}, không còn đủ điều kiện: ${r.shrunk.notEligible}).`;
    }
    return text;
  };

  /** Bước 2: user bấm Xác nhận cho kế hoạch `planId` (kế hoạch khác / quá hạn bị từ chối). Đăng theo lô (có nút Dừng), đọc lại để xác nhận, rồi tự đồng bộ lên Hub. */
  const confirmPublish = async (planId) => {
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning()) return refuse({ error: BUSY_MSG });
    const cur = livePending();
    if (cur?.kind !== "publish") {
      return refuse({ error: "kế hoạch hiển thị đã quá hạn (3 phút) hoặc chưa có — bấm \"Hiển thị tất cả bản nháp\" để đọc lại danh sách" });
    }
    if (typeof planId !== "string" || planId !== cur.plan.planId) {
      return refuse({
        stalePlan: true,
        error: `kế hoạch đang hiện trên màn hình không phải kế hoạch hiện tại (shop ${cur.plan.shopName ?? ""}, shop_id ${cur.plan.shopId}, ` +
          `${cur.plan.items.length} SP sẽ hiển thị) — không hiển thị gì; đọc lại danh sách rồi xác nhận`,
      });
    }
    busy = true;
    const handle = publishSession.begin();         // cờ dừng có NGAY (trước mọi await): Huỷ / Dừng bấm ngay sau Xác nhận vẫn có tác dụng
    render("Đang chuẩn bị hiển thị…");
    const plan = cur.plan;
    const lines = [];
    let lock = null;
    try {
      lock = await acquireLock("publish");
      if (!lock.ok) { const text = `✗ ${lock.error}`; render(text); return { ok: false, error: lock.error, text }; }
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await handle.run({
        fetchJson, postJson: publishPostJson, bridgePing, cds: cookies?.cds, sleep, log: logTo(lines), progress: (p) => render(progressText(p)),
      }, plan);
      pending = null;
      let text = publishResultText(r, plan);
      // Đã gửi POST nào (kể cả lô lỗi) hoặc dừng → đồng bộ lại để Hub / app thấy trạng thái thật. Shop đã đổi thì KHÔNG đồng bộ (dữ liệu shop khác).
      let syncOk = false;
      if ((r.sentAny || r.stopped) && !r.skipSync) {
        render(`${text}\nĐang đồng bộ lại lên Hub…`);
        try { const s = await syncOnce(lines); syncOk = s.ok === true; text += "\n" + describe(s); } catch (e) { text += `\n✗ Đồng bộ lại lỗi: ${e?.message || e}`; }
      }
      render(text);
      return withReload({ ok: Boolean(r.ok), stopped: Boolean(r.stopped), text, log: lines }, "publish", writeFlags(r, { syncOk }));
    } catch (e) {
      pending = null;
      const text = `✗ Lỗi: ${e?.message || e}`;
      render(text);
      return { ok: false, text };
    } finally {
      handle?.release();
      await lock?.release?.();
      busy = false;
      render();
    }
  };

  /** Nút "Dừng hiển thị": chỉ có tác dụng khi đang có lượt hiển thị chạy. Lô đang gửi dở chạy xong; từ lô sau không gửi gì. */
  const stopPublish = () => {
    const stopped = publishSession.stop();
    if (stopped) render(progressText(publishSession.progress) || "Đang dừng…");
    return { ok: stopped, text: stopped ? "Đã nhận lệnh dừng — lô đang gửi dở sẽ chạy xong." : "Không có lượt hiển thị nào đang chạy." };
  };

  const publishStatus = () => {
    const p = livePending();
    return {
      running: publishSession.running, stopping: publishSession.stopping, progress: publishSession.progress ? progressText(publishSession.progress) : null,
      pending: p?.kind === "publish" ? publishSummaryOf(p.plan) : null,
    };
  };

  /** Danh sách ĐỦ nhãn (SKU / tên) các SP bị bỏ qua của kế hoạch hiển thị đang chờ — để popup / nút nổi chép vào clipboard. */
  const publishSkippedLabels = () => {
    const p = livePending();
    return p?.kind === "publish" ? { ok: true, labels: p.plan.skippedLabels } : { ok: false, labels: [], error: "không có kế hoạch hiển thị nào đang chờ" };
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
    `Xoá trên Shopee KHÔNG hoàn tác được. Gõ ${s.count} để xác nhận:`,
  ].join("\n");
  const delLiveSummaryOf = (plan) => {
    const s = {
      planId: plan.planId, requestId: plan.requestId, mode: plan.mode, shopName: plan.shopName, shopId: plan.shopId, count: plan.items.length, requested: plan.requested,
      notLive: plan.notLive, excludedCount: plan.excludedCount, excludedReasons: plan.excludedReasons, preview: plan.preview, days: plan.days,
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
    return r.quiet === true;
  };
  let quietNow;                                           // undefined = chưa có câu trả lời
  const quietReady = loadQuiet().then((q) => { quietNow = q; try { render(); } catch (_) { /* nút nổi chưa dựng */ } return q; });

  /** Chỉ HỎI Hub (không đọc live, không xoá): shop của tab có yêu cầu xoá đang chờ không. Gọi khi vào trang / mở popup; không đụng cờ busy.
   * `manual`: do người dùng bấm / nối tiếp thao tác của họ (nút "Kiểm yêu cầu xoá" ở popup, sau khi xoá xong); ở chế độ im lặng chỉ `manual` mới được gọi. */
  const checkDeleteLive = async ({ manual = false } = {}) => {
    if (checking || busy || anyWriteRunning()) return { ok: true, request: delLiveRequest, unconfirmed: delLiveUnconfirmed, queuedResults: lastQueued, skipped: true };
    checking = true;
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });   // tin cục bộ tới background (đọc cookie), chưa ra mạng
      // Chế độ im lặng: lượt TỰ ĐỘNG (không `manual`) dừng ngay đây — chưa gọi Shopee / Hub. Câu trả lời đã có từ lúc nạp trang (hỏi song song); chưa có thì chờ.
      if (!manual) { if (quietNow === undefined) await quietReady; if (quietNow !== false) return { ok: true, request: delLiveRequest, unconfirmed: delLiveUnconfirmed, queuedResults: lastQueued, skipped: true }; }
      const r = await core.checkDeleteLiveRequest({ fetchJson, cds: cookies?.cds, getPending });
      if (!r.ok) delLiveRequest = { state: "error", error: r.error };
      else if (r.none) delLiveRequest = { state: "none", shopId: r.shopId, shopName: r.shopName };
      else delLiveRequest = { state: "pending", shopId: r.shopId, shopName: r.shopName, ...r.request };
      // Lần xoá trước chưa xác nhận được? Hỏi ĐỘC LẬP với `pending` (S4): pending trả 409 (cảnh báo dữ liệu / đổi ghép shop) hay lỗi thì nút "Xác nhận lại" vẫn phải hiện.
      // Chính hỏi này lỗi thì giữ nguyên trạng thái cũ (không biết) — không tự ẩn nút.
      const u = await core.checkUnconfirmedRequest({ fetchJson, cds: cookies?.cds, getUnconfirmed });
      if (u.ok) delLiveUnconfirmed = u.none ? null : u.request;
    } catch (e) {
      delLiveRequest = { state: "error", error: e?.message || String(e) };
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
        return { ok: true, empty: true, text };
      }
      pending = { kind: "deleteLive", plan: r.plan, at: Date.now() };
      const summary = delLiveSummaryOf(r.plan);
      render(`Sẵn sàng xoá ${summary.count} SP đang bán của ${summary.shopName ?? ""} (shop_id ${summary.shopId}) theo yêu cầu app — gõ ${summary.count} để xác nhận.`);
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
    else if (r.stopped) text = `Đã dừng${r.stopReason ? ` (${r.stopReason})` : ""}: đã xoá ${r.deleted}/${r.requested} SP của ${plan.shopName ?? ""} (shop_id ${plan.shopId}); ${remaining.length} còn trên Shopee (gửi ${r.sentBatches}/${r.totalBatches} lô).`;
    else if (r.failedBatch) text = `✗ ${r.error}`;
    else if (r.ok && r.requested === 0) text = "Không còn SP nào trong yêu cầu để xoá (đã không còn đang bán, hoặc Hub đã bỏ khỏi yêu cầu).";
    else text = `${remaining.length === 0 ? "✓" : "✗"} Đã xoá ${r.deleted}/${r.requested} SP của ${plan.shopName ?? ""} (shop_id ${plan.shopId}); ${remaining.length} còn trên Shopee` +
      `${remaining.length > 0 ? ` (id: ${core.idList(remaining)})` : ""}.`;
    if (r.shrunk) {
      text += `\nKế hoạch ${r.shrunk.planned} → chỉ gửi ${r.shrunk.toSend} (không còn đang bán: ${r.shrunk.notLive}, Hub đã bỏ khỏi yêu cầu: ${r.shrunk.droppedByHub}).`;
    }
    return text;
  };

  /** Bước 2: user đã gõ số cho kế hoạch `planId`. Xoá theo lô (nút Dừng), đọc lại live xác nhận, BÁO HUB, rồi mới đồng bộ lại. */
  const confirmDeleteLive = async (typed, planId) => {
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning()) return refuse({ error: BUSY_MSG });
    const cur = livePending();
    if (cur?.kind !== "deleteLive") {
      return refuse({ error: "kế hoạch xoá SP đang bán đã quá hạn (3 phút) hoặc chưa có — bấm \"Xem & xoá\" để đọc lại yêu cầu từ app" });
    }
    if (typeof planId !== "string" || planId !== cur.plan.planId) {
      return refuse({
        stalePlan: true,
        error: `kế hoạch đang hiện trên màn hình không phải kế hoạch hiện tại (shop ${cur.plan.shopName ?? ""}, shop_id ${cur.plan.shopId}, ` +
          `${cur.plan.items.length} SP sẽ xoá) — không xoá gì; đọc lại yêu cầu rồi gõ xác nhận`,
      });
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
      }, plan, typed);
      if (r.typedMismatch) {                       // gõ sai: chưa xoá gì, kế hoạch còn nguyên để gõ lại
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
        try { const s = await syncOnce(lines); syncOk = s.ok === true; text += "\n" + describe(s); } catch (e) { text += `\n✗ Đồng bộ lại lỗi: ${e?.message || e}`; }
      }
      render(text);
      return withReload({ ok: Boolean(r.ok), stopped: Boolean(r.stopped), text, log: lines, reported: r.report ? r.report : null }, "deleteLive", writeFlags(r, { report: r.report, reportedOk, syncOk }));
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
      try { const s = await syncOnce(lines); syncOk = s.ok === true; text += "\n" + describe(s); } catch (e) { text += `\n✗ Đồng bộ lại lỗi: ${e?.message || e}`; }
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

  /** Bước 1: đọc SP đang bán + bản nháp, hỏi app, kiểm get_product_info → kế hoạch chờ Xác nhận. Chưa làm gì trên Shopee. */
  const prepareVideo = async () => {
    if (reloadingNow) { render(`✗ ${RELOADING_MSG}`); return { ok: false, error: RELOADING_MSG }; }
    if (busy || anyWriteRunning() || videoWorking) { render(`✗ ${BUSY_MSG}`); return { ok: false, error: BUSY_MSG }; }
    if ((await refreshVideoState()).active) { const error = "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video"; render(`✗ ${error}`); return { ok: false, error }; }
    busy = true;
    pending = null;
    const token = ++prepareTokens.video;
    render("Đang đọc SP đang bán + bản nháp rồi hỏi app Shopee Upload về video…");
    const lines = [];
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await core.prepareAttachVideo({
        fetchJson, cds: cookies?.cds, sleep, log: logTo(lines), videoPlan, progress: (p) => render(p.text), cancelled: () => token !== prepareTokens.video,
      });
      if (token !== prepareTokens.video) { render("Đã huỷ — không gắn video."); return { ok: false, error: "đã huỷ trong lúc đọc", cancelled: true }; }
      if (!r.ok) { render(`✗ Không lập được kế hoạch gắn video: ${r.error}`); return { ok: false, error: r.error }; }
      pending = { kind: "video", plan: r.plan, at: Date.now() };       // kể cả kế hoạch rỗng: để còn chép được danh sách bỏ qua
      const summary = core.summarizeVideoPlan(r.plan);
      if (r.plan.skipped.length > 0) console.log("[seller-sync]", "gắn video: bỏ qua (đủ danh sách):", core.videoSkipLines(r.plan.skipped).join(" | "));
      render(r.empty ? summary.text : `Sẵn sàng gắn video cho ${summary.count} SP của ${summary.shopName ?? ""} (shop_id ${summary.shopId}); bỏ qua ${summary.skippedCount} — bấm Xác nhận.`);
      return { ok: true, empty: r.empty, text: summary.text, summary };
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
  const confirmVideo = async (planId) => {
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (reloadingNow) return refuse({ error: RELOADING_MSG });
    if (busy || anyWriteRunning() || videoWorking) return refuse({ error: BUSY_MSG });
    const cur = livePending();
    if (cur?.kind !== "video") return refuse({ error: "kế hoạch gắn video đã quá hạn (3 phút) hoặc chưa có — bấm \"Gắn video cho SP có video\" để đọc lại" });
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
      const r = await send({ type: "SELLER_VIDEO_START", plan: { shopId: plan.shopId, shopName: plan.shopName, items: plan.items, skipped: plan.skipped } });
      if (!r?.ok) {
        const h = r?.holder;
        return refuse({ error: h ? `đang chạy ở tab khác (${LOCK_LABELS[h.kind] ?? "đồng bộ"}, ${Math.round((h.ageMs ?? 0) / 1000)} giây trước) — chờ tab đó xong` : (r?.error || r?.reason || "background không trả lời") });
      }
      pending = null;
      const text = `Đã bắt đầu gắn video cho ${r.total} SP của ${plan.shopName ?? ""} (shop_id ${plan.shopId}): tab này sẽ lần lượt chuyển sang trang sửa từng SP. Đừng đóng tab; có thể đóng popup, tiến độ hiện ở nút nổi góc dưới trái.`;
      render(text);
      await refreshVideoState();
      return { ok: true, started: true, text };
    } catch (e) {
      return refuse({ error: `không bắt đầu được lượt gắn video: ${e?.message || e}` });
    } finally {
      busy = false;
      render();
    }
  };

  /** Nút "Dừng gắn video": SP đang làm chạy cho xong, không sang SP kế (background quyết định). */
  const stopVideo = async () => {
    let r;
    try { r = await send({ type: "SELLER_VIDEO_STOP" }); } catch (e) { r = { ok: false, text: `Không gọi được background (${e?.message || e})` }; }
    const text = r?.text || (r?.ok ? "Đã nhận lệnh dừng." : "Không có lượt gắn video nào đang chạy.");
    await refreshVideoState();
    render(text);
    return { ok: r?.ok === true, text };
  };

  const videoSummaryOf = (plan) => core.summarizeVideoPlan(plan);
  const videoStatus = async () => {
    const st = await refreshVideoState();
    const p = livePending();
    return {
      running: st.active === true, stopping: st.stopping === true, progress: st.active ? st.text : null, report: st.active ? null : (st.report ?? null),
      pending: p?.kind === "video" ? videoSummaryOf(p.plan) : null,
    };
  };
  /** Danh sách để chép: "skipped" = SP bị bỏ qua (kế hoạch đang chờ nếu có, không thì báo cáo cuối); "errors" = SP lỗi của lượt cuối. Mỗi dòng "SKU<TAB>lý do". */
  const videoLabels = async (which) => {
    const p = livePending();
    if (which === "skipped" && p?.kind === "video") return { ok: true, lines: core.videoSkipLines(p.plan.skipped) };
    try { return await send({ type: "SELLER_VIDEO_LABELS", which: which === "errors" || which === "unverified" ? which : "skipped" }); } catch (e) { return { ok: false, lines: [], error: e?.message || String(e) }; }
  };

  /** Theo dõi tiến độ lượt gắn video đang chạy (ở trang nào cũng thấy): chỉ bật khi biết lượt đang chạy; tự tắt khi lượt xong. */
  const startVideoPoll = () => {
    if (videoPoll !== null) return;
    videoPoll = setInterval(async () => {
      const was = videoState.active;
      const st = await refreshVideoState();
      if (st.active) { if (!videoWorking) render(st.text); return; }
      clearInterval(videoPoll);
      videoPoll = null;
      render(was && st.report?.text ? st.report.text : undefined);
    }, 3000);
  };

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
    let res;
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const cds = cookies?.cds;
      res = await core.attachVideoStep({
        ui: core.makeVideoUi({ document: globalThis.document, DataTransfer: globalThis.DataTransfer, File: globalThis.File, Event: globalThis.Event, getComputedStyle: typeof globalThis.getComputedStyle === "function" ? (el) => globalThis.getComputedStyle(el) : undefined }),
        events, bridgePing, getUrl: () => globalThis.location.href, aborted: () => lost,
        readShop: async () => (await core.readShopInfo(fetchJsonTimed, cds)).shopId,
        getInfo: (id, isDraft) => core.readProductInfo(fetchJsonTimed, cds, id, isDraft),
        fetchVideo: (j) => core.downloadVideoBytes(send, d.index, j.bytes),
        sleep, log: logTo(lines), progress: (t) => render(`Gắn video SP ${d.index + 1} (${d.job.sku}): ${t}`),
        onPhase: (phase) => send({ type: "SELLER_VIDEO_PHASE", index: d.index, phase }),
        onSaved: (productId) => send({ type: "SELLER_VIDEO_PHASE", index: d.index, phase: "saving", savedProductId: productId }),
      }, { ...d.job, shopId: d.shopId });
    } catch (e) {
      res = { status: "failed", reason: `lỗi: ${e?.message || e}` };
    } finally {
      clearInterval(beat);
      events.dispose();
      videoWorking = false;
      busy = false;
    }
    console.log("[seller-sync]", `gắn video SP ${d.index + 1} (${d.job.sku}): ${res.status}${res.reason ? ` — ${res.reason}` : ""}`);
    await send({ type: "SELLER_VIDEO_RESULT", index: d.index, status: res.status, reason: res.reason ?? null, shopChanged: res.shopChanged === true, clicked: res.clicked === true }).catch(() => {});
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
      const cds = cookies?.cds;
      // SP đang bán: luôn kiểm theo id của chính SP. Bản nháp: theo product_id trong response lưu (SP mới) nếu có; không có thì thử theo id nháp, không kết luận được → "chưa xác minh" (không phải lỗi).
      res = await core.verifyAfterSave({ getInfo: (pid, isDraft) => core.readProductInfo(fetchJsonTimed, cds, pid, isDraft), sleep }, d.job, d.savedProductId ?? null);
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
      const s = await syncOnce(lines);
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

  // ── Nút nổi (Shadow DOM, dock giữa đáy trang: panel / thông báo xếp chồng phía trên, hàng nút luôn ở đáy; thu gọn được để bấm phần trang bị che) ──
  let host;
  let button;
  let note;
  let delBtn;
  let delPanel;
  let delSummary;
  let delInput;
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
  let vCopy;
  let vCancel;
  let vStopBtn;
  let vErrBtn;
  let vUnvBtn;
  // Bố cục dock (nút nổi giữa đáy): ô nhãn của nút Đồng bộ (đổi chữ KHÔNG xoá icon), ô thông báo + nút ×, vùng xếp chồng, hàng nút, nút thu gọn / mở.
  let syncLbl;
  let noteBox;
  let noteClose;
  let stackBox;
  let btnsBox;
  let foldBtn;
  let foldDown;
  let foldUp;
  let foldLbl;
  let foldDot;
  /** Người dùng bấm × ở thông báo hiện tại: ẩn cho tới khi `render` mang chữ KHÁC tới. */
  let noteDismissed = false;
  /** Dock đang thu gọn (chỉ còn nút nhỏ ở đáy giữa). Nhớ trong sessionStorage của tab để qua các lần chuyển trang của lượt gắn video; tự mở khi có panel xác nhận / lượt chạy. */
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
    // Dock giữa đáy trang: host rộng hết chiều ngang nhưng KHÔNG nhận chuột (pointer-events:none) — chỉ hàng nút / ô thông báo / panel bên trong nhận, nên thanh Lưu / Hiển thị của Seller Centre phía sau vẫn bấm được ở chỗ không bị che.
    host.style.cssText = "position:fixed;left:0;right:0;bottom:12px;display:flex;justify-content:center;pointer-events:none;z-index:2147483000;";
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
      .sum,.lsum,.psum,.vsum{white-space:pre-line}
      input{width:70px;font:12px "Segoe UI",Arial,sans-serif;padding:3px 5px;margin:4px 6px 0 0}
      [hidden]{display:none!important}
      .title{font-weight:700;margin:0 0 4px}
      .t-req{color:#991b1b}
    </style><div class="dock">
      <div class="stack">
        <div class="card lblock" hidden>
          <div class="title t-req">Yêu cầu từ app</div>
          <div class="lreq" hidden><div class="lreqtxt"></div><button class="danger lview" type="button">Xem &amp; xoá</button></div>
          <div class="lwarn" hidden></div>
          <div class="lunc" hidden><div class="lunctxt"></div><button class="danger lreconf" type="button">Xác nhận lại lần xoá trước</button></div>
          <div class="lpanel" hidden><div class="lsum"></div>
            <input class="ltyped" type="text" inputmode="numeric" autocomplete="off" placeholder="gõ số">
            <button class="danger lgo" type="button">Xoá SP</button> <button class="grey lcancel" type="button">Huỷ</button></div>
          <div class="acts"><button class="danger lstop" type="button" hidden>Dừng xoá SP</button></div>
        </div>
        <div class="panel" hidden><div class="sum"></div>
          <input class="typed" type="text" inputmode="numeric" autocomplete="off" placeholder="gõ số">
          <button class="danger go" type="button">Xoá</button> <button class="grey cancel" type="button">Huỷ</button></div>
        <div class="acts"><button class="danger stop" type="button" hidden>Dừng xoá</button></div>
        <div class="ppanel" hidden><div class="psum"></div>
          <button class="ok pgo" type="button">Xác nhận</button> <button class="grey pcopy" type="button" hidden>Chép SKU bỏ qua</button> <button class="grey pcancel" type="button">Huỷ</button></div>
        <div class="acts"><button class="ok pstop" type="button" hidden>Dừng hiển thị</button></div>
        <div class="vpanel" hidden><div class="vsum"></div>
          <button class="vid vgo" type="button">Xác nhận</button> <button class="grey vcopy" type="button" hidden>Chép danh sách bỏ qua</button> <button class="grey vcancel" type="button">Huỷ</button></div>
        <div class="acts"><button class="vid vstop" type="button" hidden>Dừng gắn video</button> <button class="grey verr" type="button" hidden>Chép lỗi</button> <button class="grey vunv" type="button" hidden>Chép chưa xác minh</button></div>
        <div class="card notebox" hidden><div class="note"></div>
          <button class="noteclose" type="button" title="Đóng thông báo" aria-label="Đóng thông báo">${ICONS.close}</button></div>
      </div>
      <div class="bar">
        <div class="btns">
          <button class="sync" type="button" title="Đồng bộ danh sách SP của shop này lên app (chỉ đọc)">${ICONS.sync}<span class="lbl sync-lbl">Đồng bộ SP</span></button>
          <button class="ok pub" type="button" title="Đọc các bản nháp đăng được rồi hiển thị lên Shopee (có bước xác nhận)">${ICONS.eye}<span class="lbl">Hiển thị tất cả bản nháp</span></button>
          <button class="vid vbtn" type="button" title="Gắn video từ app cho các SP đã có video (có bước xác nhận)">${ICONS.video}<span class="lbl">Gắn video cho SP có video</span></button>
          <span class="vsep"></span>
          <button class="danger del" type="button" title="Xoá tất cả bản nháp của shop này — không hoàn tác được, phải gõ số lượng để xác nhận">${ICONS.trash}<span class="lbl">Xoá tất cả bản nháp</span></button>
        </div>
        <button class="foldbtn" type="button" title="Thu gọn để xem phần trang bị che"><span class="ic ic-down">${ICONS.down}</span><span class="ic ic-up" hidden>${ICONS.up}</span><span class="foldlbl" hidden>Product Man</span><span class="folddot" hidden></span></button>
      </div></div>`;
    syncLbl = root.querySelector(".sync-lbl");
    noteBox = root.querySelector(".notebox");
    noteClose = root.querySelector(".noteclose");
    stackBox = root.querySelector(".stack");
    btnsBox = root.querySelector(".btns");
    foldBtn = root.querySelector(".foldbtn");
    foldDown = root.querySelector(".ic-down");
    foldUp = root.querySelector(".ic-up");
    foldLbl = root.querySelector(".foldlbl");
    foldDot = root.querySelector(".folddot");
    collapsed = readFold();
    button = root.querySelector(".sync");
    note = root.querySelector(".note");
    delBtn = root.querySelector(".del");
    delPanel = root.querySelector(".panel");
    delSummary = root.querySelector(".sum");
    delInput = root.querySelector(".typed");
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
      if (!pubPanelPlanId) { render("Chưa có kế hoạch hiển thị trên màn hình — bấm \"Hiển thị tất cả bản nháp\" để đọc lại."); return; }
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
      if (!vPanelPlanId) { render("Chưa có kế hoạch gắn video trên màn hình — bấm \"Gắn video cho SP có video\" để đọc lại."); return; }
      await confirmVideo(vPanelPlanId);
      syncPanel(false);
    });
    vCancel.addEventListener("click", () => { cancelVideo(); syncPanel(false); });
    vCopy.addEventListener("click", async () => { await copyVideoLines("skipped"); });
    vErrBtn.addEventListener("click", async () => { await copyVideoLines("errors"); });
    vUnvBtn.addEventListener("click", async () => { await copyVideoLines("unverified"); });
    vStopBtn.addEventListener("click", async () => { await stopVideo(); });
    delBtn.addEventListener("click", async () => {
      const r = await prepareDelete();
      if (r.ok && !r.empty) syncPanel(true);
    });
    delConfirm.addEventListener("click", async () => {
      if (!panelPlanId) { render("Chưa có kế hoạch xoá trên màn hình — bấm \"Xoá tất cả bản nháp\" để đọc lại."); return; }
      const r = await floatAction(() => confirmDelete(delInput.value, panelPlanId));
      if (!r.typedMismatch) { delInput.value = ""; syncPanel(false); }
    });
    delCancel.addEventListener("click", () => { cancelDelete(); syncPanel(false); });
    stopBtn.addEventListener("click", () => { stopDelete(); });
    lView.addEventListener("click", async () => {
      const r = await prepareDeleteLive();
      if (r.ok && !r.empty && !r.none) syncPanel(true);
    });
    lConfirm.addEventListener("click", async () => {
      if (!lPanelPlanId) { render("Chưa có kế hoạch xoá SP trên màn hình — bấm \"Xem & xoá\" để đọc lại yêu cầu từ app."); return; }
      const r = await floatAction(() => confirmDeleteLive(lInput.value, lPanelPlanId));
      if (!r.typedMismatch) { lInput.value = ""; syncPanel(false); }
    });
    lCancel.addEventListener("click", () => { cancelDeleteLive(); syncPanel(false); });
    lStop.addEventListener("click", () => { stopDeleteLive(); });
    lReconf.addEventListener("click", async () => { await floatAction(reconfirmDeleteLive); });
    document.body.appendChild(host);
  };
  /** Có panel xác nhận đang mở hoặc lượt nào đang chạy (đồng bộ / xoá / hiển thị / xoá SP theo yêu cầu / gắn video) — lúc đó dock KHÔNG được thu gọn. */
  const foldEngaged = () => busy || anyWriteRunning() || videoState.active === true || !delPanel.hidden || !pubPanel.hidden || !lPanel.hidden || !vPanel.hidden;
  /** Áp trạng thái thu gọn lên dock. Đang có panel / lượt chạy mà đang thu gọn ⇒ tự mở (và nhớ là đã mở, để sau khi tải lại trang thấy luôn kết quả). */
  const applyFold = () => {
    if (!foldBtn) return;
    const engaged = foldEngaged();
    if (collapsed && engaged) { collapsed = false; writeFold(); }
    stackBox.hidden = collapsed;
    btnsBox.hidden = collapsed;
    foldDown.hidden = collapsed;
    foldUp.hidden = !collapsed;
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
  const panelText = (s) => `Xoá ${s.count} bản nháp của ${s.shopName ?? ""} (shop_id ${s.shopId})?\n` + s.preview.map((n) => `• ${n}`).join("\n") +
    (s.count > s.preview.length ? "\n…" : "") + (s.unreadable > 0 ? `\n${s.unreadable} dòng không đọc được id — sẽ KHÔNG bị xoá` : "") +
    (s.excludedLive > 0 ? `\n${s.excludedLive} bản nháp trùng id SP đang hoạt động — đã LOẠI khỏi kế hoạch` : "") +
    `\nKHÔNG hoàn tác được. Gõ ${s.count} để xác nhận:`;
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
        lInput.value = "";
      }
      lPanel.hidden = false;
      if (focus) lInput.focus();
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
    if (!dp || deleteSession.running) { delPanel.hidden = true; panelPlanId = null; }
    else {
      if (panelPlanId !== dp.plan.planId) {
        panelPlanId = dp.plan.planId;
        delSummary.textContent = panelText(summaryOf(dp.plan));
        delInput.value = "";
      }
      delPanel.hidden = false;
      if (focus) delInput.focus();
    }
    const vp = p?.kind === "video" ? p : null;
    if (!vp) { vPanel.hidden = true; vPanelPlanId = null; }
    else {
      if (vPanelPlanId !== vp.plan.planId) {
        vPanelPlanId = vp.plan.planId;
        const vs = videoSummaryOf(vp.plan);
        vSummary.textContent = vs.text;
        vConfirm.hidden = vs.count === 0;
        vCopy.hidden = vs.skippedCount === 0;
      }
      vPanel.hidden = false;
    }
    const pp = p?.kind === "publish" ? p : null;
    if (!pp || publishSession.running) { pubPanel.hidden = true; pubPanelPlanId = null; applyFold(); return; }
    if (pubPanelPlanId !== pp.plan.planId) {
      pubPanelPlanId = pp.plan.planId;
      const sum = publishSummaryOf(pp.plan);
      pubSummary.textContent = sum.text;
      pubCopy.hidden = sum.skippedCount === 0;
    }
    pubPanel.hidden = false;
    applyFold();
  };
  const render = (text) => {
    if (typeof text === "string") {
      if (text !== lastText) noteDismissed = false;   // chữ MỚI thì hiện lại dù đã bấm ×
      lastText = text;
    }
    if (!host) mount();
    if (!button) return;
    const deleting = deleteSession.running;
    const publishing = publishSession.running;
    button.disabled = busy;
    syncLbl.textContent = busy && !deleting && !publishing && !deleteLiveSession.running ? "Đang bận…" : "Đồng bộ SP";   // chỉ đổi ô nhãn: icon trong nút còn nguyên
    delBtn.disabled = busy;
    delConfirm.disabled = busy;
    delCancel.disabled = busy;
    pubBtn.disabled = busy;
    pubConfirm.disabled = busy;
    pubCancel.disabled = busy;
    lView.disabled = busy;
    lReconf.disabled = busy;
    lConfirm.disabled = busy;
    lCancel.disabled = busy;
    vBtn.disabled = busy || videoState.active === true;
    vConfirm.disabled = busy;
    vCancel.disabled = busy;
    vStopBtn.hidden = videoState.active !== true;
    vStopBtn.disabled = videoState.stopping === true;
    vStopBtn.textContent = videoState.stopping === true ? "Đang dừng…" : "Dừng gắn video";
    vErrBtn.hidden = videoState.active === true || !(videoState.report?.errorCount > 0);
    vUnvBtn.hidden = videoState.active === true || !(videoState.report?.unverified > 0);
    lStop.hidden = !deleteLiveSession.running;
    lStop.disabled = deleteLiveSession.stopping;
    lStop.textContent = deleteLiveSession.stopping ? "Đang dừng…" : "Dừng xoá SP";
    pubStopBtn.hidden = !publishing;
    pubStopBtn.disabled = publishSession.stopping;
    pubStopBtn.textContent = publishSession.stopping ? "Đang dừng…" : "Dừng hiển thị";
    syncPanel(false);                              // đang xoá thì ẩn panel xác nhận; kế hoạch đổi thì panel đổi theo
    stopBtn.hidden = !deleting;
    stopBtn.disabled = deleteSession.stopping;
    stopBtn.textContent = deleteSession.stopping ? "Đang dừng…" : "Dừng xoá";
    note.textContent = lastText;
    noteBox.hidden = !lastText || noteDismissed;
    applyFold();
  };

  chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
    switch (msg?.type) {
      case "SELLER_SYNC_RUN": respond(run(), sendResponse); return true;
      case "SELLER_DELETE_PREPARE": prepareDelete().then(sendResponse); return true;
      case "SELLER_DELETE_CONFIRM": respond(confirmDelete(msg.typed, msg.planId), sendResponse); return true;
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
      case "SELLER_DELLIVE_CONFIRM": respond(confirmDeleteLive(msg.typed, msg.planId), sendResponse); return true;
      case "SELLER_DELLIVE_CANCEL": sendResponse(cancelDeleteLive()); return false;
      case "SELLER_DELLIVE_STOP": sendResponse(stopDeleteLive()); return false;
      case "SELLER_DELLIVE_STATUS": sendResponse(deleteLiveStatus()); return false;
      case "SELLER_DELLIVE_RECONFIRM": respond(reconfirmDeleteLive(), sendResponse); return true;
      case "SELLER_VIDEO_PREPARE": prepareVideo().then(sendResponse); return true;
      case "SELLER_VIDEO_CONFIRM": confirmVideo(msg.planId).then(sendResponse); return true;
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
  /** Tự bước 1 của xoá SP theo yêu cầu app (hỏi Hub + đọc hết SP đang hoạt động) rồi mở bảng gõ số lượng. KHÔNG xoá gì. */
  const autoOpenDeleteLive = async () => {
    const r = await prepareDeleteLive();
    if (r?.ok && !r.empty && !r.none) syncPanel(true);
    return r;
  };

  mount();
  render();
  showSavedResult();                               // sau khi tải lại: hiện lại kết quả thao tác trước (≤ 2 phút) rồi xoá — KHÔNG tự chạy thao tác nào
  videoHello().catch(() => {});                    // vào trang khu SP: background có việc gắn video cho trang này không? (chỉ khi background xác nhận tab + đúng SP đang chờ mới làm gì)
  checkDeleteLive().catch(() => {});               // vào trang: Hub có yêu cầu xoá SP của shop này không? (chỉ hỏi — hiện nút "Xem & xoá", không đọc / xoá gì). Chế độ im lặng (app check đơn): KHÔNG hỏi — người dùng bấm "Kiểm yêu cầu xoá" ở popup
  // Cờ "Mở shop để xoá" (Product Man → app check đơn mở shop, rồi chuyển cửa sổ tới danh sách SP đang bán kèm `#shopee-tools=xoa-sp`): CHỈ khi URL có cờ này, kể cả ở chế độ im lặng, extension TỰ đọc yêu cầu xoá + SP đang bán
  // (chỉ đọc) và mở sẵn bảng xoá để người dùng gõ số lượng. Vẫn KHÔNG tự xoá gì. Không có cờ ⇒ im lặng như cũ.
  if (hasDeleteMarker(location.hash)) autoOpenDeleteLive().catch(() => {});

})();
