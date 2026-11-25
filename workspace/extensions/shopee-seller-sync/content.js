/**
 * Shopee Seller Sync — content script trên banhang.shopee.vn: nút nổi "Đồng bộ SP" + "Xoá tất cả bản nháp" và nhận lệnh từ popup.
 * Đồng bộ CHỈ ĐỌC (fetch GET cùng origin, cookie của trang). Xoá bản nháp (GĐ14) là thao tác GHI duy nhất: POST tới ĐÚNG API xoá bản nháp qua
 * core.makePostJson, sau khi đọc hết bản nháp + live, user gõ đúng số lượng cho ĐÚNG kế hoạch (planId); trạng thái xoá (đang chạy, tiến độ, nút
 * Dừng) nằm Ở ĐÂY — đóng / mở popup không mất. Một cờ `busy` chung trong tab + một khoá chung giữa các tab (background): đang đồng bộ thì không xoá và
 * ngược lại, kể cả ở tab khác.
 */
(() => {
  if (globalThis.__shopeeSellerSyncContent) return;
  globalThis.__shopeeSellerSyncContent = true;
  const core = globalThis.__shopeeSellerSyncCore;
  if (!core) return;

  let busy = false;
  let lastText = "";
  /** Kế hoạch xoá đã hiện cho user, đang chờ gõ số xác nhận: { plan, at }. Chỉ sống PENDING_MS. */
  let pending = null;
  const PENDING_MS = 3 * 60 * 1000;
  const HEARTBEAT_MS = 10_000;
  /** Mỗi lần prepare / huỷ tăng lên: prepare đang đọc dở mà bị huỷ thì bỏ kết quả. */
  let prepareToken = 0;
  const deleteSession = core.createDeleteSession();

  const fetchJson = async (url) => {
    // Chỉ gọi đúng origin Seller Centre (cookie của trang tự đi kèm), không bao giờ gửi cookie đi nơi khác.
    if (!url.startsWith(core.ORIGIN + "/")) throw new Error("URL ngoài Seller Centre");
    const res = await fetch(url, {
      method: "GET",
      credentials: "include",
      headers: { accept: "application/json, text/plain, */*", "caller-source": "local_pc", locale: "vi" },
    });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    return res.json();
  };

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

  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const send = (msg) => chrome.runtime.sendMessage(msg);
  const logTo = (lines) => (line) => { lines.push(line); console.log("[seller-sync]", line); render(line); };

  /** Khoá chung giữa các tab (background): đang có tab khác đồng bộ / xoá thì từ chối. Có heartbeat; mất khoá (hết hạn) giữa chừng thì Dừng xoá. */
  const acquireLock = async (kind) => {
    let r;
    try { r = await send({ type: "SELLER_LOCK_ACQUIRE", kind }); } catch (e) { r = { ok: false, error: e?.message || String(e) }; }
    if (!r?.ok) {
      const h = r?.holder;
      return {
        ok: false,
        error: h ? `đang chạy ở tab khác (${h.kind === "delete" ? "xoá bản nháp" : "đồng bộ"}, ${Math.round((h.ageMs ?? 0) / 1000)} giây trước) — chờ tab đó xong`
          : `không lấy được khoá chung giữa các tab (${r?.error || "background không trả lời"})`,
      };
    }
    const timer = setInterval(() => {
      send({ type: "SELLER_LOCK_HEARTBEAT", token: r.token }).then((x) => {
        if (!x?.ok) { console.log("[seller-sync] mất khoá chung giữa các tab — dừng xoá nếu đang chạy"); deleteSession.stop(); }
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
    if (busy) return { ok: false, error: "đang đồng bộ / đang xoá — chờ xong" };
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
      return { ok: r.ok, text, log: lines };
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
    if (busy || deleteSession.running) { render("✗ đang đồng bộ / đang xoá — chờ xong"); return { ok: false, error: "đang đồng bộ / đang xoá — chờ xong" }; }
    busy = true;
    pending = null;
    const token = ++prepareToken;
    render("Đang đọc toàn bộ bản nháp và SP đang hoạt động (mọi trang)…");
    const lines = [];
    try {
      const cookies = await send({ type: "SELLER_SYNC_COOKIES" });
      const r = await core.prepareDeleteDrafts({ fetchJson, cds: cookies?.cds, sleep, log: logTo(lines) });
      if (token !== prepareToken) { render("Đã huỷ — không xoá gì."); return { ok: false, error: "đã huỷ trong lúc đọc", cancelled: true }; }
      if (!r.ok) { render(`✗ Không đọc được bản nháp: ${r.error}`); return { ok: false, error: r.error }; }
      if (r.empty) {
        const text = `Shop ${r.plan.shopName ?? ""} (shop_id ${r.plan.shopId}) không có bản nháp nào để xoá` +
          (r.plan.excludedLive.length ? ` (${r.plan.excludedLive.length} id trùng SP đang hoạt động đã bị loại).` : ".");
        render(text);
        return { ok: true, empty: true, text };
      }
      pending = { plan: r.plan, at: Date.now() };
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
    prepareToken++;          // prepare đang đọc dở (nếu có) sẽ bỏ kết quả
    pending = null;
    render("Đã huỷ — không xoá gì.");
    return { ok: true, stopping: false, text: "Đã huỷ — không xoá gì." };
  };

  /** Bước 2: user đã gõ số cho kế hoạch `planId`. Xoá theo lô (có nút Dừng), đọc lại để xác nhận, rồi tự đồng bộ lên Hub. */
  const confirmDelete = async (typed, planId) => {
    // Từ chối nào cũng HIỆN trên nút nổi (đường bấm từ panel khi popup đã đóng không có chỗ nào khác để thấy lý do).
    const refuse = (extra) => { render(`✗ ${extra.error}`); return { ok: false, ...extra }; };
    if (busy || deleteSession.running) return refuse({ error: "đang đồng bộ / đang xoá — chờ xong" });
    if (!pending || Date.now() - pending.at > PENDING_MS) {
      pending = null;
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
      else if (r.stopped && r.remainingTotal === null) text = "Đã dừng: chưa gửi lô nào — không xoá gì.";
      else if (r.stopped) text = `Đã dừng: đã xoá ${r.deleted}, còn ${r.remainingTotal} bản nháp (gửi ${r.sentBatches}/${r.totalBatches} lô).${still}`;
      else if (r.ok && r.requested === 0) text = "Không còn bản nháp nào trong kế hoạch để xoá (đã mất khỏi bản nháp hoặc đã lên live).";
      else if (r.ok) text = `✓ Đã xoá ${r.deleted}/${r.requested} bản nháp của ${plan.shopName ?? ""} (shop_id ${plan.shopId}); còn ${r.remainingTotal} bản nháp.`;
      else text = `✗ ${r.error}`;
      text += shrunk;
      // Đã gửi POST nào (kể cả lô lỗi) hoặc dừng → đồng bộ lại để Hub / app thấy trạng thái thật. Shop đã đổi thì KHÔNG đồng bộ (dữ liệu shop khác).
      if ((r.sentAny || r.stopped) && !r.skipSync) {
        render(`${text}\nĐang đồng bộ lại lên Hub…`);
        try { text += "\n" + describe(await syncOnce(lines)); } catch (e) { text += `\n✗ Đồng bộ lại lỗi: ${e?.message || e}`; }
      }
      render(text);
      return { ok: Boolean(r.ok), stopped: Boolean(r.stopped), text, log: lines };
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
      pending: p ? summaryOf(p.plan) : null,
    };
  };

  // ── Nút nổi (Shadow DOM, góc dưới trái — không che nút của Seller Centre) ──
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
  /** planId của kế hoạch đang hiện trên panel nổi — xác nhận gửi kèm đúng planId này. */
  let panelPlanId = null;
  const mount = () => {
    if (host || !document.body) return;
    host = document.createElement("div");
    host.style.cssText = "position:fixed;left:12px;bottom:12px;z-index:2147483000;";
    const root = host.attachShadow({ mode: "closed" });
    root.innerHTML = `<style>
      .box{font:12px/1.4 "Segoe UI",Arial,sans-serif;background:#fff;border:1px solid #e5e1dd;border-radius:8px;padding:6px 8px;
        box-shadow:0 2px 8px rgba(0,0,0,.12);max-width:340px;color:#2c2724}
      button{font:600 12px "Segoe UI",Arial,sans-serif;background:#ee4d2d;color:#fff;border:0;border-radius:6px;padding:5px 10px;cursor:pointer}
      button:disabled{opacity:.6;cursor:default}
      .danger{background:#b91c1c}
      .grey{background:#e5e1dd;color:#2c2724}
      .note{margin-top:4px;white-space:pre-line}
      .note:empty{display:none}
      .sep{margin:12px 0 6px;border-top:1px solid #e5e1dd}
      .panel{margin-top:6px;padding:6px;border:1px solid #fca5a5;background:#fef2f2;border-radius:6px;white-space:pre-line}
      input{width:70px;font:12px "Segoe UI",Arial,sans-serif;padding:3px 5px;margin:4px 6px 0 0}
      [hidden]{display:none!important}
    </style><div class="box"><button class="sync" type="button">Đồng bộ SP</button><div class="note"></div>
      <div class="sep"></div>
      <button class="danger del" type="button">Xoá tất cả bản nháp</button>
      <div class="panel" hidden><div class="sum"></div>
        <input class="typed" type="text" inputmode="numeric" autocomplete="off" placeholder="gõ số">
        <button class="danger go" type="button">Xoá</button> <button class="grey cancel" type="button">Huỷ</button></div>
      <div style="margin-top:6px"><button class="danger stop" type="button" hidden>Dừng xoá</button></div></div>`;
    button = root.querySelector(".sync");
    note = root.querySelector(".note");
    delBtn = root.querySelector(".del");
    delPanel = root.querySelector(".panel");
    delSummary = root.querySelector(".sum");
    delInput = root.querySelector(".typed");
    delConfirm = root.querySelector(".go");
    delCancel = root.querySelector(".cancel");
    stopBtn = root.querySelector(".stop");
    button.addEventListener("click", () => { run(); });
    delBtn.addEventListener("click", async () => {
      const r = await prepareDelete();
      if (r.ok && !r.empty) syncPanel(true);
    });
    delConfirm.addEventListener("click", async () => {
      if (!panelPlanId) { render("Chưa có kế hoạch xoá trên màn hình — bấm \"Xoá tất cả bản nháp\" để đọc lại."); return; }
      const r = await confirmDelete(delInput.value, panelPlanId);
      if (!r.typedMismatch) { delInput.value = ""; syncPanel(false); }
    });
    delCancel.addEventListener("click", () => { cancelDelete(); syncPanel(false); });
    stopBtn.addEventListener("click", () => { stopDelete(); });
    document.body.appendChild(host);
  };
  const panelText = (s) => `Xoá ${s.count} bản nháp của ${s.shopName ?? ""} (shop_id ${s.shopId})?\n` + s.preview.map((n) => `• ${n}`).join("\n") +
    (s.count > s.preview.length ? "\n…" : "") + (s.unreadable > 0 ? `\n${s.unreadable} dòng không đọc được id — sẽ KHÔNG bị xoá` : "") +
    (s.excludedLive > 0 ? `\n${s.excludedLive} bản nháp trùng id SP đang hoạt động — đã LOẠI khỏi kế hoạch` : "") +
    `\nKHÔNG hoàn tác được. Gõ ${s.count} để xác nhận:`;
  /** Đồng bộ nội dung panel nổi theo `pending` (nguồn sự thật): không có kế hoạch / đang xoá → ẩn; có kế hoạch khác → hiện kế hoạch đó. */
  const syncPanel = (focus) => {
    if (!delPanel) return;
    const p = livePending();
    if (!p || deleteSession.running) { delPanel.hidden = true; panelPlanId = null; return; }
    if (panelPlanId !== p.plan.planId) {
      panelPlanId = p.plan.planId;
      delSummary.textContent = panelText(summaryOf(p.plan));
      delInput.value = "";
    }
    delPanel.hidden = false;
    if (focus) delInput.focus();
  };
  const render = (text) => {
    if (typeof text === "string") lastText = text;
    if (!host) mount();
    if (!button) return;
    const deleting = deleteSession.running;
    button.disabled = busy;
    button.textContent = busy && !deleting ? "Đang bận…" : "Đồng bộ SP";
    delBtn.disabled = busy;
    delConfirm.disabled = busy;
    delCancel.disabled = busy;
    syncPanel(false);                              // đang xoá thì ẩn panel xác nhận; kế hoạch đổi thì panel đổi theo
    stopBtn.hidden = !deleting;
    stopBtn.disabled = deleteSession.stopping;
    stopBtn.textContent = deleteSession.stopping ? "Đang dừng…" : "Dừng xoá";
    note.textContent = lastText;
  };

  chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
    switch (msg?.type) {
      case "SELLER_SYNC_RUN": run().then(sendResponse); return true;
      case "SELLER_DELETE_PREPARE": prepareDelete().then(sendResponse); return true;
      case "SELLER_DELETE_CONFIRM": confirmDelete(msg.typed, msg.planId).then(sendResponse); return true;
      case "SELLER_DELETE_CANCEL": sendResponse(cancelDelete()); return false;
      case "SELLER_DELETE_STOP": sendResponse(stopDelete()); return false;
      case "SELLER_DELETE_STATUS": sendResponse(deleteStatus()); return false;
      default: return false;
    }
  });

  mount();
  render();
})();
