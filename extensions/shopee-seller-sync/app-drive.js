// "QUẢN LÝ SP" — app Shopee Suite điều khiển extension này qua `window.postMessage` (plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md).
//
// Luồng: app C# → extension Đơn hàng (lệnh `sellerApp`) → script tiêm vào tab shop → `window.postMessage({__ssApp:true, id, khoa, cmd})` → file này (content script, cùng trang) → trả lời bằng
// `window.postMessage({__ssAppReply:true, id, …})`. Việc thật (đồng bộ SP / gắn video) vẫn do content.js làm bằng ĐÚNG hàm của các nút bấm tay — file này chỉ là cái cổng + sổ trạng thái.
//
// KHOÁ: chỉ nhận lệnh khi app-config.json (bản chép Product Man của CỬA SỔ XEM, `quietAuto` + `deleteCheck` + `appDriveKey`) cho khoá và tin mang ĐÚNG khoá đó. Brave check đơn (làn Chính) không có khoá ⇒ im lặng
// với mọi tin. Tin lạ / sai khoá / sai nguồn ⇒ BỎ QUA im lặng (không trả lời gì: không cho trang dò khoá). Trang Shopee có thể thấy tin postMessage kể cả khoá — chấp nhận: lệnh chỉ làm những việc người dùng
// tự bấm được, và khoá đổi mỗi lần mở cửa sổ xem.
//
// Lệnh (cmd): ping · syncStart · syncStatus · videoStart · videoStatus · videoStop · deleteDraftsStart · deleteDraftsStatus · deleteDraftsStop · deleteLiveStart · deleteLiveStatus · deleteLiveStop. Việc dài (đồng bộ, lập kế hoạch video) chạy NỀN trong trang; `…Start` trả NGAY `{ok:true, started:true}`,
// kết cục đọc bằng `…Status` (trang đổi URL liên tục khi gắn video nên không giữ được một lời hứa dài qua các lần chuyển trang). Trạng thái lượt gần nhất nằm trong sessionStorage của tab:
// sống qua tải lại trang. Lượt đồng bộ / video / xoá SP đang bán: một lượt "đang chạy" mà trang đã được nạp lại (instance khác) coi là bị ngắt.
// Lượt XOÁ BẢN NHÁP lái giao diện thì KHÁC: tải lại giữa chừng là bình thường (như Hiển thị) — còn trạng thái vòng lặp trong sessionStorage thì vẫn đang chạy, không phải ngắt.
//
// Classic script (không import) — nạp TRƯỚC content.js. Không đụng chrome.* — mọi thứ ngoài rót qua `create(...)` (test Node).
(() => {
  if (globalThis.__shopeeSellerAppDrive) return;

  const SYNC_KEY = "seller-sync-appdrive-sync";
  const VIDEO_KEY = "seller-sync-appdrive-video";
  const DELETE_KEY = "seller-sync-appdrive-delete";
  const DELETE_RESULT_KEY = "seller-sync-appdrive-delete-result";
  const DELETE_UI_RUN_KEY = "seller-sync-ui-delete-run";
  const DELETE_LIVE_KEY = "seller-sync-appdrive-deletelive";
  const PUBLISH_KEY = "seller-sync-appdrive-publish";
  const PUBLISH_RESULT_KEY = "seller-sync-appdrive-publish-result";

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
   * Shop của tab: ƯU TIÊN `cnsc_shop_id` trong URL, THIẾU thì lấy từ Shopee shop_info của tab (`ops.shopId()` → `{id, error}` — cùng nguồn panel tin; sau khi app bấm "Chi tiết" ở trang chọn shop URL có thể KHÔNG còn cnsc_shop_id).
   * Cả hai cùng có mà KHÁC nhau ⇒ `mismatch` (không tin bên nào). Không có nguồn nào ⇒ id null (kèm `loi` nếu shop_info lỗi). URL có id mà shop_info LỖI ⇒ dùng URL (như cũ). Trang chọn shop ⇒ ops.shopId trả id null ⇒ từ chối.
   * KHÔNG nhớ kết quả: mỗi lần gọi đọc mới (ops.shopId chỉ gộp các lần gọi đang bay).
   */
  const tabShop = async (ops) => {
    const url = shopIdOfUrl(ops.url());
    let info = null;
    let loi = null;
    if (typeof ops.shopId === "function") {
      try {
        const v = await ops.shopId();
        const raw = v !== null && typeof v === "object" ? v.id : v;
        info = /^\d+$/.test(String(raw ?? "")) ? String(raw) : null;
        if (v !== null && typeof v === "object" && typeof v.error === "string" && v.error) loi = v.error;
      } catch (e) { loi = (e && e.message) || String(e); }
    }
    if (url !== null && info !== null && url !== info) return { id: null, mismatch: true, url, info, loi: null, nguon: "xung-dot" };
    if (url !== null) return { id: url, mismatch: false, url, info, loi: null, nguon: "url" };
    return { id: info, mismatch: false, url, info, loi: info === null ? loi : null, nguon: info !== null ? "shop_info" : null };
  };

  /** Lý do từ chối bắt đầu việc xoá khi shop của tab không khớp lệnh (null = khớp). */
  const lyDoShopLech = (t, yeuCau) => {
    if (!/^\d+$/.test(yeuCau)) return { reason: "shop-mismatch", detail: "lệnh thiếu shopId hợp lệ" };
    if (t.mismatch) return { reason: "shop-mismatch", detail: `sai shop — tab ở shop ${t.info} theo shop_info, URL ${t.url}, yêu cầu ${yeuCau} — không xoá gì` };
    if (t.id === null) return t.loi ? { reason: "shop-mismatch", detail: `không đọc được shop_info của tab: ${t.loi}` } : { reason: "shop-mismatch", detail: "tab không ở shop nào (trang chọn shop / không có shop_id)" };
    if (t.id !== yeuCau) return { reason: "shop-mismatch", detail: `sai shop — tab ở shop ${t.id}, yêu cầu ${yeuCau} — không xoá gì` };
    return null;
  };

  /**
   * @param {object} o
   * @param {object} o.win        cửa sổ trang: addEventListener / postMessage (+ location.origin).
   * @param {() => Promise<string|null>} o.getKey   khoá hợp lệ của cửa sổ này, hoặc null (không được điều khiển).
   * @param {() => Promise<boolean>} [o.canDelete]   cửa sổ này có được XOÁ bản nháp không (cờ `deleteDrafts` của app-config.json — chỉ cửa sổ xem mở riêng cho lượt Xoá bản nháp). Mặc định: không.
   * @param {() => Promise<boolean>} [o.canDeleteLive]   cửa sổ này có được XOÁ SP ĐANG BÁN theo yêu cầu không (cờ RIÊNG `deleteLive` của app-config.json — chỉ cửa sổ xem mở riêng cho lượt tự xoá; KHÔNG dùng chung cờ xoá nháp). Mặc định: không.
   * @param {object} o.ops        việc thật của content.js: url(), shopId() → Promise<{id: string|null, error: string|null}> (shop_info của tab; tuỳ chọn; null ở trang chọn shop), text(), run(), prepareVideo(), livePlanId(), confirmVideo(planId, {autoContinue}), cancelVideo(), stopVideo(), videoGet(),
   *                              prepareDelete(), liveDeletePlan() → {planId}|null, confirmDelete(planId), cancelDelete(), stopDelete(), deleteGet() → {running, stopping, progress, hasRun, navigating, removed};
   *                              xoá SP đang bán (CHÍNH hàm của panel): prepareDeleteLive(), liveDeleteLivePlan() → {planId, count, shopId, requestId, oneClick, confirmedCount, autoDelete}|null, confirmDeleteLive(planId, typed), finalizeDeleteLiveEmpty(p) → {ok, error?} (chốt yêu cầu autoDelete rỗng trên Hub), cancelDeleteLive(), stopDeleteLive(), deleteLiveGet() → {running, progress}.
   * @param {{get:(k:string)=>string|null,set:(k:string,v:string)=>void}} o.storage  sessionStorage (đã bọc try).
   * @param {() => number} [o.now]
   */
  const create = ({ win, getKey, canDelete = async () => false, canDeleteLive = async () => false, ops, storage, now = () => Date.now() }) => {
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
    const dsSpBoQua = (ds) => (Array.isArray(ds) ? ds : []).map((s) => ({
      kind: s?.kind === "draft" ? "draft" : "live",
      productId: s?.productId != null ? String(s.productId) : null,
      reason: typeof s?.reason === "string" ? s.reason : null,
    }));
    const laLoiDocSp = (s) => /không đọc được thông tin SP/i.test(String(s?.reason ?? ""));
    const khopRunId = (b, s) => !(typeof s?.runId === "string" && s.runId && typeof b?.runId === "string" && b.runId) || s.runId === b.runId;
    const khopCheDoBg = (b, s) => (b?.multiTab === undefined || Boolean(b.multiTab) === Boolean(s?.multiTab)) && khopRunId(b, s);
    /** Lượt này còn được ghi VIDEO_KEY không: inst khác ⇒ trang / lệnh khác đã nhận sổ; background còn active khớp chế độ/runId ⇒ lượt gắn thật đang chạy, không được failVideo đè lên. */
    const conDuocGhiVideo = async () => {
      const cur = read(VIDEO_KEY);
      if (cur?.inst !== inst) return false;
      try {
        const bg = await ops.videoGet();
        if (bg?.active === true && khopCheDoBg(bg, cur)) return false;
      } catch (_) { /* background không trả lời: vẫn được ghi lỗi của lượt này */ }
      return true;
    };
    const failVideoNeuConLuotNay = async (reason) => { if (await conDuocGhiVideo()) failVideo(reason); };
    const laLuotGanAppDrive = (s) => Boolean(s) && (s.state === "preparing" || s.state === "confirming" || s.state === "started");
    const BUSY_VIDEO_ERR = "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video";
    const videoPipeline = async (itemIds, skipSync = false, multiTab = false, startedAt = now()) => {
      const coItemIds = !!(itemIds && itemIds.length);
      const multiTabFlag = multiTab === true ? { multiTab: true } : {};
      const prepOpts = coItemIds || multiTab === true
        ? { ...(coItemIds ? { itemIds } : {}), ...multiTabFlag }
        : undefined;
      const p = await ops.prepareVideo(prepOpts);
      if (!p?.ok) { await failVideoNeuConLuotNay(p?.error); return; }
      if (read(VIDEO_KEY)?.inst !== inst) return;   // sổ đã sang inst khác: không ghi đè nothing / confirming
      if (p.empty === true || !(p.summary?.count > 0)) {
        write(VIDEO_KEY, {
          state: "nothing", inst, coItemIds, ...multiTabFlag,
          text: typeof p.text === "string" ? p.text : "không có SP nào cần gắn video",
          skippedItems: dsSpBoQua(p.skipped),
          attachedItems: [], failedItems: [], unverifiedItems: [],
          startedAt,
          at: now(),
        });
        return;
      }
      const planId = ops.livePlanId();
      write(VIDEO_KEY, { state: "confirming", inst, coItemIds, ...multiTabFlag, startedAt, at: now() });   // ghi TRƯỚC khi xác nhận: xác nhận xong background chuyển tab đi, lệnh ghi sau có thể không kịp
      const c = await ops.confirmVideo(planId, { autoContinue: true, ...(skipSync === true ? { skipSync: true } : {}), ...multiTabFlag });
      if (!c?.ok) { await failVideoNeuConLuotNay(c?.error); return; }
      if (read(VIDEO_KEY)?.inst !== inst) return;
      const runIdFlag = typeof c.runId === "string" && c.runId ? { runId: c.runId } : {};
      write(VIDEO_KEY, { state: "started", inst, coItemIds, ...multiTabFlag, ...runIdFlag, startedAt, at: now() });
    };
    let stopTruocAt = null;   // Dừng tới TRƯỚC videoStart (chưa có lượt nào để dừng): videoStart kế tiếp (trong STOP_TRUOC_MS) bị từ chối ĐÚNG MỘT lần
    const videoStart = async (d) => {
      if (stopTruocAt !== null) {
        const moi = now() - stopTruocAt <= STOP_TRUOC_MS;
        stopTruocAt = null;
        if (moi) return { ok: false, reason: "stopped" };
      }
      const multiTab = d?.multiTab === true;
      const multiTabFlag = multiTab ? { multiTab: true } : {};
      const khopLuotBg = (b, s) => laLuotGanAppDrive(s) && Boolean(s.multiTab) === multiTab && khopCheDoBg(b, s);
      // Background còn lượt gắn (kể cả trang đã tải lại / inst khác): chỉ coi là already khi đúng là lượt app-drive đang khớp chế độ multiTab / runId.
      const bg = await ops.videoGet();
      const st = read(VIDEO_KEY);
      if (bg?.active === true) return khopLuotBg(bg, st) ? { ok: true, started: true, already: true } : { ok: false, error: BUSY_VIDEO_ERR };
      if (st && st.inst === inst) {
        // Câu trả lời của lệnh trước bị mất rồi app gửi lại: chỉ coi đã nhận khi cùng chế độ multiTab; lệch chế độ thì từ chối không ghi đè VIDEO_KEY.
        if (st.state === "preparing" || st.state === "confirming") {
          return Boolean(st.multiTab) === multiTab
            ? { ok: true, started: true, already: true }
            : { ok: false, error: BUSY_VIDEO_ERR };
        }
        if (st.state === "started") {
          const bgLai = await ops.videoGet();
          if (bgLai?.active === true) {
            return khopLuotBg(bgLai, st)
              ? { ok: true, started: true, already: true }
              : { ok: false, error: BUSY_VIDEO_ERR };
          }
        }
      }
      const itemIds = Array.isArray(d?.itemIds) ? d.itemIds.map(String) : null;
      const skipSync = d?.skipSync === true;
      const startedAt = now();
      const preplanned = d?.preplanned && typeof d.preplanned === "object" && Array.isArray(d.preplanned.items) && d.preplanned.items.length > 0 ? d.preplanned : null;
      if (preplanned && typeof ops.startPreplannedVideo === "function") {
        // Kiểm lại background ngay trước khi ghi VIDEO_KEY để không đè lượt attachVideo vừa bật lên giữa hai await.
        const bgPre = await ops.videoGet();
        if (bgPre?.active === true) return khopLuotBg(bgPre, read(VIDEO_KEY)) ? { ok: true, started: true, already: true } : { ok: false, error: BUSY_VIDEO_ERR };
        // Ghi VIDEO_KEY trước khi gọi startPreplannedVideo: SELLER_VIDEO_START điều hướng tab sang trang sửa SP ngay.
        write(VIDEO_KEY, { state: "confirming", inst, coItemIds: true, ...multiTabFlag, startedAt, at: startedAt });
        Promise.resolve()
          .then(() => ops.startPreplannedVideo(preplanned, { skipSync, ...multiTabFlag }))
          .then(async (c) => {
            if (!c?.ok) {
              if (c?.invalidPreplanned === true && Array.isArray(itemIds) && itemIds.length > 0 && read(VIDEO_KEY)?.inst === inst) {
                const bgFb = await ops.videoGet();
                if (bgFb?.active === true) {
                  if (khopLuotBg(bgFb, read(VIDEO_KEY))) return;
                  await failVideoNeuConLuotNay(BUSY_VIDEO_ERR);
                  return;
                }
                if (read(VIDEO_KEY)?.inst !== inst) return;
                write(VIDEO_KEY, { state: "preparing", inst, coItemIds: true, ...multiTabFlag, startedAt, at: now() });
                return videoPipeline(itemIds, skipSync, multiTab, startedAt);
              }
              await failVideoNeuConLuotNay(c?.error);
              return;
            }
            if (read(VIDEO_KEY)?.inst !== inst) return;
            const runIdFlag = typeof c.runId === "string" && c.runId ? { runId: c.runId } : {};
            write(VIDEO_KEY, { state: "started", inst, coItemIds: true, ...multiTabFlag, ...runIdFlag, startedAt, at: now() });
          })
          .catch((e) => { failVideoNeuConLuotNay(msgOf(e)).catch(() => {}); });
        return { ok: true, started: true };
      }
      write(VIDEO_KEY, { state: "preparing", inst, coItemIds: !!(itemIds && itemIds.length), ...multiTabFlag, startedAt, at: startedAt });
      videoPipeline(itemIds, skipSync, multiTab, startedAt).catch((e) => { failVideoNeuConLuotNay(msgOf(e)).catch(() => {}); });
      return { ok: true, started: true };
    };
    const videoList = () => {
      const st = read(VIDEO_KEY);
      if (st && st.inst === inst && (st.state === "listing" || st.state === "preparing" || st.state === "confirming" || st.state === "started")) {
        return { ok: false, reason: "busy" };
      }
      write(VIDEO_KEY, { state: "listing", inst, at: now() });
      Promise.resolve().then(() => ops.prepareVideo({ listAll: true })).then(
        (p) => {
          const cur = read(VIDEO_KEY);
          if (!cur || cur.inst !== inst || cur.state !== "listing") return;
          if (!p?.ok) { failVideo(p?.error || "không đếm được SP cần gắn video"); return; }
          if (!Array.isArray(p.items)) { failVideo("đếm SP không trả danh sách"); return; }
          const items = p.items;
          const skipped = dsSpBoQua(p.skipped);
          const loiDoc = skipped.filter(laLoiDocSp);
          if (loiDoc.length > 0) {
            const ly = `không đọc được thông tin ${loiDoc.length} SP` + (loiDoc.some((s) => /\b403\b/.test(String(s.reason ?? ""))) ? " (HTTP 403)" : "");
            failVideo(ly);
            return;
          }
          const shopId = Number.isSafeInteger(p.shopId) ? p.shopId : (Number.isSafeInteger(p.summary?.shopId) ? p.summary.shopId : null);
          const shopName = typeof p.shopName === "string" ? p.shopName : (typeof p.summary?.shopName === "string" ? p.summary.shopName : null);
          const totalLiveCount = Number.isInteger(p.totalLiveCount) ? p.totalLiveCount : null;
          write(VIDEO_KEY, {
            state: "listed", inst, items, skippedItems: skipped, soLoiDoc: 0,
            shopId, shopName, totalLiveCount, skippedCount: skipped.length,
            text: typeof p.text === "string" ? p.text : `Còn ${items.length} SP cần gắn video.`, at: now(),
          });
        },
        (e) => {
          const cur = read(VIDEO_KEY);
          if (!cur || cur.inst !== inst || cur.state !== "listing") return;
          failVideo(msgOf(e));
        },
      );
      return { ok: true, started: true };
    };
    const videoListStatus = () => {
      const st = read(VIDEO_KEY);
      if (!st) return { ok: true, running: false, done: false };
      if (st.state === "listing") {
        if (st.inst !== inst) return { ok: true, running: false, done: true, success: false, reason: "trang tải lại giữa lúc đếm SP — lượt bị ngắt", loai: "other" };
        return { ok: true, running: true, done: false, phase: "listing", text: typeof ops.text === "function" ? ops.text() : null };
      }
      if (st.state === "listed") {
        const items = Array.isArray(st.items) ? st.items : [];
        const skippedItems = Array.isArray(st.skippedItems) ? st.skippedItems : [];
        return {
          ok: true, running: false, done: true, success: true, items, skippedItems,
          soLoiDoc: Number(st.soLoiDoc) || 0, remaining: 0,
          shopId: Number.isSafeInteger(st.shopId) ? st.shopId : null,
          shopName: typeof st.shopName === "string" ? st.shopName : null,
          totalLiveCount: Number.isInteger(st.totalLiveCount) ? st.totalLiveCount : null,
          skippedCount: Number.isInteger(st.skippedCount) ? st.skippedCount : skippedItems.length,
          text: st.text ?? `Còn ${items.length} SP cần gắn video.`,
        };
      }
      if (st.state === "failed") {
        return { ok: true, running: false, done: true, success: false, reason: st.reason ?? "không đếm được SP cần gắn video", loai: st.loai ?? "other" };
      }
      return { ok: true, running: false, done: false };
    };
    const reportFields = (rep) => ({
      attached: rep?.attached ?? 0, failed: rep?.failed ?? 0, skipped: rep?.skipped ?? 0, unverified: rep?.unverified ?? 0, report: typeof rep?.text === "string" ? rep.text : null,
      attachedItems: Array.isArray(rep?.attachedItems) ? rep.attachedItems : [],
      failedItems: Array.isArray(rep?.failedItems) ? rep.failedItems : [],
      skippedItems: Array.isArray(rep?.skippedItems) ? rep.skippedItems : [],
      unverifiedItems: Array.isArray(rep?.unverifiedItems) ? rep.unverifiedItems : [],
    });
    /** Lượt xong (background không còn active): không báo cáo ⇒ lỗi; interrupted / stopReason ⇒ không thành công.
     *  Điều kiện failed > 0 chỉ áp khi lệnh có itemIds (nhiều tiến trình). N = 1 không itemIds giữ hành vi cũ. */
    const finishedVideo = (rep, st) => {
      if (!rep) return { ok: true, running: false, done: true, success: false, ...reportFields(null), reason: "không có báo cáo của lượt gắn video", loai: "other" };
      if (typeof st?.startedAt === "number" && typeof rep.at === "number" && rep.at < st.startedAt) {
        return { ok: true, running: false, done: true, success: false, ...reportFields(null), reason: "trang tải lại trước khi bắt đầu lượt gắn video — lượt bị ngắt", loai: "other" };
      }
      const why = rep.interrupted || rep.stopReason || null;
      const failed = Number(rep.failed) || 0;
      const coItemIds = st?.coItemIds === true;
      const success = !why && (!coItemIds || failed === 0);
      const reason = why ? String(why) : (coItemIds && failed > 0 ? `còn ${failed} SP gắn lỗi` : null);
      return { ok: true, running: false, done: true, success, ...reportFields(rep), reason, loai: reason ? classifyError(reason) : "other" };
    };
    const videoStatus = async () => {
      const bg = await ops.videoGet();
      if (!bg) return { ok: false, reason: "background không trả lời" };
      const st = read(VIDEO_KEY);
      if (bg.active === true && laLuotGanAppDrive(st) && khopCheDoBg(bg, st)) {
        return { ok: true, running: true, done: false, phase: bg.phase ?? null, text: typeof bg.text === "string" ? bg.text : null, batch: bg.chain?.batch ?? 1, index: bg.index ?? null, total: bg.total ?? null, stopping: bg.stopping === true };
      }
      if (!st) return { ok: true, running: false, done: false };
      switch (st.state) {
        case "preparing":
          if (st.inst === inst) return { ok: true, running: true, done: false, phase: "preparing", text: ops.text() };
          return { ok: true, running: false, done: true, success: false, reason: "trang tải lại giữa lúc lập kế hoạch — lượt bị ngắt", loai: "other" };
        case "confirming":
          if (st.inst === inst) return { ok: true, running: true, done: false, phase: "starting", text: null };
          // trang đã đổi (lượt đã chuyển tab đi) mà background không còn active: lượt xong rất nhanh hoặc đã dừng → lấy báo cáo
          return finishedVideo(bg.report, st);
        case "started":
          return finishedVideo(bg.report, st);
        case "nothing":
          return { ok: true, running: false, done: true, success: true, nothing: true, ...reportFields(st), report: st.text ?? null };
        case "failed":
          return { ok: true, running: false, done: true, success: false, reason: st.reason ?? "không rõ lý do", loai: st.loai ?? "other" };
        default:
          return { ok: true, running: false, done: false };
      }
    };
    const videoStop = async () => {
      const st = read(VIDEO_KEY);
      if ((st?.state === "preparing" || st?.state === "listing") && st.inst === inst) { ops.cancelVideo(); failVideo("đã dừng theo yêu cầu của app"); return { ok: true, text: "Đã huỷ lúc lập kế hoạch." }; }
      const r = await ops.stopVideo({ tabOnly: true });
      if (r?.ok !== true) stopTruocAt = now();   // chưa có lượt nào để dừng: nhớ để videoStart tới sau không khởi động lượt đã bị huỷ
      return { ok: r?.ok === true, text: r?.text ?? null };
    };

    // ── xoá bản nháp bằng GIAO DIỆN (chọn list trang Bản nháp → bấm «Xóa» của Shopee). Không đọc API, không gõ số. ──
    // Tái dùng đúng nút: prepareDelete() rồi confirmDelete(planId). confirmDelete có thể location.assign sang trang Bản nháp và vòng lặp
    // runDeleteUi trải qua nhiều lần tải lại. Kết cục do content.js ghi vào DELETE_RESULT_KEY; vòng đang sống nằm ở DELETE_UI_RUN_KEY.
    const DELETE_UI_MAX_AGE_MS = 30 * 60 * 1000;
    const uiDeleteAlive = () => {
      const v = read(DELETE_UI_RUN_KEY);
      if (!v || v.active !== true || typeof v.updatedAt !== "number" || !Number.isFinite(v.updatedAt)) return false;
      const age = now() - v.updatedAt;
      return age <= DELETE_UI_MAX_AGE_MS && v.updatedAt - now() <= 60_000;
    };
    const failDelete = (reason) => write(DELETE_KEY, { state: "failed", inst, reason: String(reason ?? "không rõ lý do"), loai: classifyError(reason), at: now() });
    const deletePipeline = async () => {
      const p = await ops.prepareDelete();
      if (!p?.ok) { failDelete(p?.error); return; }
      if (p.empty === true) {
        write(DELETE_KEY, { state: "nothing", inst, count: 0, text: typeof p.text === "string" ? p.text : "Shop không có bản nháp nào để xoá.", at: now() });
        return;
      }
      const live = typeof ops.liveDeletePlan === "function" ? ops.liveDeletePlan() : null;
      const planId = p.summary?.planId ?? null;
      if (!live || typeof live.planId !== "string" || live.planId !== planId) {
        failDelete("kế hoạch xoá bản nháp không còn hiệu lực (đã quá hạn hoặc bị thay) — không xoá gì");
        return;
      }
      write(DELETE_KEY, { state: "started", inst, startedAt: now(), at: now() });   // ghi TRƯỚC confirmDelete: có thể location.assign rời trang ngay
      const c = await ops.confirmDelete(planId);
      if (c?.ok !== true) { failDelete(c?.error ?? c?.text ?? "không bắt đầu được lượt xoá bản nháp"); return; }
      if (c.stopped === true) failDelete(c.text ?? "đã dừng theo yêu cầu");
    };
    const deleteStart = async (d) => {
      // Cổng XOÁ (một lần / shop): cần cờ deleteDrafts của cửa sổ + shopId MÀ APP ĐÃ XÁC MINH khớp shop của tab này. Thiếu / lệch ⇒ từ chối, không bấm gì.
      if ((await canDelete()) !== true) return { ok: false, reason: "delete-not-enabled" };
      const yeuCau = typeof d?.shopId === "string" || typeof d?.shopId === "number" ? String(d.shopId) : "";
      const lech = lyDoShopLech(await tabShop(ops), yeuCau);
      if (lech) return { ok: false, ...lech };
      const g = ops.deleteGet?.() ?? {};
      if (g.running === true || g.hasRun === true || uiDeleteAlive()) return { ok: true, started: true, already: true };
      const st = read(DELETE_KEY);
      if (st && st.inst === inst && (st.state === "preparing" || st.state === "started" || st.state === "deleting")) return { ok: true, started: true, already: true };
      const startedAt = now();
      write(DELETE_RESULT_KEY, null);
      write(DELETE_KEY, { state: "preparing", inst, startedAt, at: startedAt });
      deletePipeline().catch((e) => failDelete(msgOf(e)));
      return { ok: true, started: true };
    };
    const deleteStatus = async () => {
      const g = ops.deleteGet?.() ?? {};
      if (g.running === true) {
        return { ok: true, running: true, done: false, phase: g.navigating === true ? "navigating" : "deleting", text: g.progress ?? ops.text(), count: typeof g.removed === "number" ? g.removed : null };
      }
      if (g.hasRun === true || uiDeleteAlive()) {
        return { ok: true, running: true, done: false, phase: "navigating", text: g.progress ?? "Đang chuyển sang trang Bản nháp…", count: typeof g.removed === "number" ? g.removed : null };
      }
      const st = read(DELETE_KEY);
      if (!st) return { ok: true, running: false, done: false };
      const res = read(DELETE_RESULT_KEY);
      if (res && res.done === true && typeof res.at === "number" && res.at >= (st.startedAt ?? st.at ?? 0)) {
        if (res.nothing === true) {
          return { ok: true, running: false, done: true, success: true, nothing: true, count: 0, text: typeof res.text === "string" ? res.text : "Shop không có bản nháp nào để xoá." };
        }
        const ok = res.ok === true && res.stopped !== true;
        return {
          ok: true, running: false, done: true, success: ok, nothing: false,
          count: typeof res.count === "number" ? res.count : null,
          text: typeof res.text === "string" ? res.text : null,
          reason: ok ? null : String(res.reason ?? res.text ?? "xoá bản nháp không thành công"),
          loai: ok ? "other" : classifyError(res.reason ?? res.text),
        };
      }
      switch (st.state) {
        case "preparing":
          if (st.inst === inst) return { ok: true, running: true, done: false, phase: "preparing", text: ops.text() };
          return { ok: true, running: false, done: true, success: false, reason: "trang tải lại giữa lúc lập kế hoạch xoá — lượt bị ngắt (chưa xoá gì)", loai: "other" };
        case "started":
        case "deleting":
          if (st.inst === inst) return { ok: true, running: true, done: false, phase: st.state === "deleting" ? "deleting" : "navigating", text: ops.text(), count: st.count ?? null };
          return { ok: true, running: false, done: true, success: false, reason: "lượt xoá bản nháp bị ngắt giữa chừng", loai: "other" };
        case "nothing":
          return { ok: true, running: false, done: true, success: true, nothing: true, count: 0, text: st.text ?? null };
        case "failed":
          return { ok: true, running: false, done: true, success: false, reason: st.reason ?? "không rõ lý do", loai: st.loai ?? "other" };
        default:
          return { ok: true, running: false, done: false };
      }
    };
    const deleteStop = async () => {
      const st = read(DELETE_KEY);
      if (st?.state === "preparing" && st.inst === inst) { ops.cancelDelete(); failDelete("đã dừng theo yêu cầu của app"); return { ok: true, text: "Đã huỷ lúc lập kế hoạch xoá." }; }
      const r = ops.stopDelete();   // đang xoá: dừng vòng giao diện, không bấm thêm
      return { ok: r?.ok === true, text: r?.text ?? null };
    };

    // ── XOÁ SP ĐANG BÁN theo YÊU CẦU XOÁ đã xác nhận ở Product Man (tự xoá) ──
    // Tái dùng ĐÚNG hàm của panel: prepareDeleteLive (= bấm "Xoá các SP đã chọn": đọc yêu cầu Hub của shop tab + đọc hết SP đang bán → kế hoạch) rồi confirmDeleteLive (= bấm "Xác nhận": claim, xoá theo lô 20,
    // kiểm lại yêu cầu trên Hub trước MỖI lô, đọc lại live, báo Hub). Không có lõi xoá thứ hai. Chốt riêng của đường tự động: (1) cờ deleteLive + khoá; (2) shopId của lệnh = shop của tab (cnsc_shop_id) = shop của kế hoạch;
    // (3) kế hoạch PHẢI oneClick (Product Man đã gõ số xác nhận ≥ số SP sẽ xoá) — yêu cầu cũ thiếu số xác nhận KHÔNG tự xoá (người dùng xoá tay bằng panel).
    const failDeleteLive = (reason) => write(DELETE_LIVE_KEY, { state: "failed", inst, reason: String(reason ?? "không rõ lý do"), loai: classifyError(reason), at: now() });
    const deleteLivePipeline = async (shopIdLenh) => {
      const p = await ops.prepareDeleteLive();
      if (!p?.ok) { failDeleteLive(p?.error); return; }
      const textNothing = typeof p.text === "string" ? p.text : "Shop không có yêu cầu xoá SP nào cần làm";
      if (p.empty === true) {
        // Kế hoạch RỖNG (SP không còn đang bán / Hub đã loại hết): yêu cầu autoDelete KHÔNG thể tiến thêm ⇒ CHỐT trên Hub để app khỏi thử lại vô hạn. Chốt lỗi (mạng / 429 / 403 / bên khác giữ chỗ) ⇒ báo THẤT BẠI (app thử lại có lùi nhịp), KHÔNG coi là xong.
        if (p.autoDelete !== true) { write(DELETE_LIVE_KEY, { state: "nothing", inst, text: textNothing, at: now() }); return; }
        const f = await ops.finalizeDeleteLiveEmpty?.(p);
        if (f?.ok === true) write(DELETE_LIVE_KEY, { state: "nothing", inst, text: `${textNothing} Đã chốt yêu cầu trên Hub.`, finalized: true, at: now() });
        else failDeleteLive(`không chốt được yêu cầu trên Hub: ${f?.error ?? "extension không hỗ trợ chốt"}`);
        return;
      }
      if (p.none === true || !p.summary) { write(DELETE_LIVE_KEY, { state: "nothing", inst, text: textNothing, at: now() }); return; }
      const live = ops.liveDeleteLivePlan();
      if (!live || typeof live.planId !== "string" || live.planId !== p.summary.planId || !(live.count > 0)) { failDeleteLive("kế hoạch xoá SP không còn hiệu lực (đã quá hạn hoặc bị thay) — không xoá gì"); return; }
      if (live.autoDelete !== true) {
        // Opt-in tự xoá: yêu cầu do client CŨ tạo (Hub không đánh dấu autoDelete) KHÔNG bao giờ được tự xoá, dù tab / lệnh hợp lệ — chỉ panel (người dùng bấm tay) xoá được.
        ops.cancelDeleteLive();
        failDeleteLive("yêu cầu xoá này không bật tự xoá (do Product Man cũ tạo) — KHÔNG tự xoá; xoá tay bằng nút \"Xoá các SP đã chọn\" của extension");
        return;
      }
      if (String(live.shopId) !== shopIdLenh) { ops.cancelDeleteLive(); failDeleteLive(`sai shop — yêu cầu xoá thuộc shop ${live.shopId}, lệnh nhắm shop ${shopIdLenh} — không xoá gì`); return; }
      if (live.oneClick !== true || !Number.isSafeInteger(live.confirmedCount) || !(live.confirmedCount >= live.count)) {
        ops.cancelDeleteLive();
        failDeleteLive(`yêu cầu xoá chưa được xác nhận số lượng ở Product Man${live.oneClickWhy ? ` (${live.oneClickWhy})` : ""} — KHÔNG tự xoá; xoá tay bằng nút "Xoá các SP đã chọn" của extension`);
        return;
      }
      write(DELETE_LIVE_KEY, { state: "deleting", inst, count: live.count, at: now() });
      const c = await ops.confirmDeleteLive(live.planId, String(live.count));
      const text = typeof c?.text === "string" ? c.text : null;
      if (c?.ok === true && c.stopped !== true) {
        // Lượt chạy trọn mà có SP bị Shopee KHOÁ không cho xoá (đang khuyến mãi…): vẫn là "xong", kèm id + ghi chú để app không coi là lỗi / không thử lại.
        const khoaIds = Array.isArray(c.lockedIds) ? c.lockedIds.filter((n) => Number.isSafeInteger(n)) : [];
        write(DELETE_LIVE_KEY, { state: "done", inst, count: live.count, text, ...(khoaIds.length > 0 ? { khoaIds, ghiChu: typeof c.lockNote === "string" ? c.lockNote : null } : {}), at: now() });
        return;
      }
      failDeleteLive(c?.stopped === true ? (text ?? "đã dừng theo yêu cầu") : (c?.error ?? text ?? "xoá SP đang bán không thành công"));
    };
    const deleteLiveStart = async (d) => {
      if ((await canDeleteLive()) !== true) return { ok: false, reason: "delete-not-enabled" };
      const yeuCau = typeof d?.shopId === "string" || typeof d?.shopId === "number" ? String(d.shopId) : "";
      const lech = lyDoShopLech(await tabShop(ops), yeuCau);
      if (lech) return { ok: false, ...lech };
      const st = read(DELETE_LIVE_KEY);
      if (st && st.inst === inst && (st.state === "preparing" || st.state === "deleting")) return { ok: true, started: true, already: true };
      write(DELETE_LIVE_KEY, { state: "preparing", inst, at: now() });
      deleteLivePipeline(yeuCau).catch((e) => failDeleteLive(msgOf(e)));
      return { ok: true, started: true };
    };
    const deleteLiveStatus = async () => {
      const st = read(DELETE_LIVE_KEY);
      if (!st) return { ok: true, running: false, done: false };
      switch (st.state) {
        case "preparing":
          if (st.inst === inst) return { ok: true, running: true, done: false, phase: "preparing", text: ops.text() };
          return { ok: true, running: false, done: true, success: false, reason: "trang tải lại giữa lúc lập kế hoạch xoá SP — lượt bị ngắt (chưa xoá gì)", loai: "other" };
        case "deleting": {
          if (st.inst === inst) { const g = ops.deleteLiveGet?.() ?? {}; return { ok: true, running: true, done: false, phase: "deleting", text: g.progress ?? ops.text(), count: st.count ?? null }; }
          return { ok: true, running: false, done: true, success: false, reason: "trang tải lại giữa lúc xoá SP đang bán — lượt bị ngắt (có thể đã xoá một phần; Hub vẫn giữ yêu cầu để làm tiếp)", loai: "other" };
        }
        case "nothing":
          return { ok: true, running: false, done: true, success: true, nothing: true, finalized: st.finalized === true, count: 0, text: st.text ?? null };
        case "done":
          return { ok: true, running: false, done: true, success: true, nothing: false, count: st.count ?? null, text: st.text ?? null, ...(Array.isArray(st.khoaIds) && st.khoaIds.length > 0 ? { khoaIds: st.khoaIds, ghiChu: st.ghiChu ?? null } : {}) };
        case "failed":
          return { ok: true, running: false, done: true, success: false, reason: st.reason ?? "không rõ lý do", loai: st.loai ?? "other" };
        default:
          return { ok: true, running: false, done: false };
      }
    };
    const deleteLiveStop = async () => {
      const st = read(DELETE_LIVE_KEY);
      if (st?.state === "preparing" && st.inst === inst) { ops.cancelDeleteLive(); failDeleteLive("đã dừng theo yêu cầu của app"); return { ok: true, text: "Đã huỷ lúc lập kế hoạch xoá SP." }; }
      const r = ops.stopDeleteLive();   // đang xoá: lô đang gửi dở chạy xong, từ lô sau không gửi gì
      return { ok: r?.ok === true, text: r?.text ?? null };
    };

    // ── HIỂN THỊ BẢN NHÁP (sau Auto Upload): tái dùng đúng nút "Hiển thị bản nháp" (preparePublish + confirmPublish) ──
    // Lưu ý: confirmPublish có thể điều hướng tới trang Bản nháp (location.assign) và vòng lặp runPublishUi trải qua nhiều lần
    // trang tải lại. Trạng thái nằm ở sessionStorage (PUBLISH_KEY + PUBLISH_RESULT_KEY do content.js ghi khi lượt kết thúc).
    const failPublish = (reason) => write(PUBLISH_KEY, { state: "failed", inst, reason: String(reason ?? "không rõ lý do"), loai: classifyError(reason), at: now() });
    const publishPipeline = async () => {
      if (typeof ops.preparePublish !== "function" || typeof ops.confirmPublish !== "function") {
        failPublish("extension chưa hỗ trợ hiển thị bản nháp tự động");
        return;
      }
      const p = await ops.preparePublish();
      if (!p?.ok) { failPublish(p?.error ?? "không chuẩn bị được lượt hiển thị bản nháp"); return; }
      if (p.empty === true) {
        write(PUBLISH_KEY, { state: "nothing", inst, text: typeof p.text === "string" ? p.text : "Không có bản nháp nào hiển thị được.", at: now() });
        return;
      }
      const live = typeof ops.livePublishPlan === "function" ? ops.livePublishPlan() : null;
      const planId = live?.planId ?? p.summary?.planId ?? null;
      if (typeof planId !== "string" || !planId) { failPublish("không có planId hợp lệ để hiển thị bản nháp"); return; }
      // Ghi TRƯỚC khi confirmPublish (có thể gọi location.assign rời trang ngay).
      write(PUBLISH_KEY, { state: "started", inst, at: now() });
      const c = await ops.confirmPublish(planId);
      if (c?.ok !== true) { failPublish(c?.error ?? c?.text ?? "không bắt đầu được lượt hiển thị bản nháp"); return; }
      if (c.stopped === true) { failPublish(c.text ?? "đã dừng theo yêu cầu"); }
    };
    const publishStart = async () => {
      const g = typeof ops.publishGet === "function" ? ops.publishGet() : null;
      if (g?.running === true || g?.hasRun === true) return { ok: true, started: true, already: true };
      const st = read(PUBLISH_KEY);
      if (st && st.inst === inst && st.state === "preparing") return { ok: true, started: true, already: true };
      const startedAt = now();
      write(PUBLISH_RESULT_KEY, null);
      write(PUBLISH_KEY, { state: "preparing", inst, startedAt, at: startedAt });
      publishPipeline().catch((e) => failPublish(msgOf(e)));
      return { ok: true, started: true };
    };
    const publishStatus = async () => {
      // Kết quả cuối thắng running/hasRun: vòng UI đã xong thì app nhận done ngay, dù publishGet còn báo đang đồng bộ Hub.
      const st = read(PUBLISH_KEY);
      const res = read(PUBLISH_RESULT_KEY);
      const startedAt = st ? (st.startedAt ?? st.at ?? 0) : null;
      if (res && res.done === true && typeof res.at === "number" && startedAt !== null && res.at >= startedAt) {
        const ok = res.ok === true && res.stopped !== true;
        return {
          ok: true,
          running: false,
          done: true,
          success: ok,
          text: typeof res.text === "string" ? res.text : null,
          reason: ok ? null : String(res.reason ?? res.text ?? "hiển thị bản nháp không thành công"),
          loai: ok ? "other" : classifyError(res.reason ?? res.text),
        };
      }
      const g = typeof ops.publishGet === "function" ? ops.publishGet() : null;
      if (g?.running === true) {
        return { ok: true, running: true, done: false, phase: "publishing", text: g.progress ?? ops.text() };
      }
      if (g?.hasRun === true) {
        return { ok: true, running: true, done: false, phase: "navigating", text: g.progress ?? "Đang chuyển sang trang Bản nháp…" };
      }
      if (!st) return { ok: true, running: false, done: false };
      switch (st.state) {
        case "preparing":
          if (st.inst === inst) return { ok: true, running: true, done: false, phase: "preparing", text: ops.text() };
          return { ok: true, running: false, done: true, success: false, reason: "trang tải lại giữa lúc chuẩn bị hiển thị bản nháp — lượt bị ngắt", loai: "other" };
        case "started":
          if (st.inst === inst) return { ok: true, running: true, done: false, phase: "navigating", text: ops.text() };
          return { ok: true, running: false, done: true, success: false, reason: "lượt hiển thị bản nháp bị ngắt giữa chừng", loai: "other" };
        case "nothing":
          return { ok: true, running: false, done: true, success: true, nothing: true, text: st.text ?? null };
        case "failed":
          return { ok: true, running: false, done: true, success: false, reason: st.reason ?? "không rõ lý do", loai: st.loai ?? "other" };
        default:
          return { ok: true, running: false, done: false };
      }
    };
    const publishStop = async () => {
      const st = read(PUBLISH_KEY);
      if (st?.state === "preparing" && st.inst === inst) { ops.cancelPublish?.(); failPublish("đã dừng theo yêu cầu của app"); return { ok: true, text: "Đã huỷ chuẩn bị hiển thị bản nháp." }; }
      const r = ops.stopPublish?.();
      return { ok: r?.ok === true, text: r?.text ?? null };
    };

    const dispatch = async (cmd, d) => {
      switch (cmd) {
        case "ping": return { ok: true, shopId: shopIdOfUrl(ops.url()) };   // NHANH: chỉ URL (không gọi mạng) — app ping mỗi 3 giây
        case "shopId": { const t = await tabShop(ops); return { ok: true, shopId: t.id, nguon: t.nguon, mismatch: t.mismatch, urlShopId: t.url, infoShopId: t.info, error: t.loi }; }   // CHẬM (shop_info ≤30s): app chỉ hỏi khi ping không có id và việc là xoá
        case "syncStart": return syncStart();
        case "syncStatus": return syncStatus();
        case "videoStart": return videoStart(d);
        case "videoList": return videoList();
        case "videoListStatus": return videoListStatus();
        case "videoStatus": return videoStatus();
        case "videoStop": return videoStop();
        case "deleteDraftsStart": return deleteStart(d);
        case "deleteDraftsStatus": return deleteStatus();
        case "deleteDraftsStop": return deleteStop();
        case "deleteLiveStart": return deleteLiveStart(d);
        case "deleteLiveStatus": return deleteLiveStatus();
        case "deleteLiveStop": return deleteLiveStop();
        case "publishStart": return publishStart();
        case "publishStatus": return publishStatus();
        case "publishStop": return publishStop();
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
      try { out = await dispatch(d.cmd, d); } catch (e) { out = { ok: false, reason: msgOf(e) }; }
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

  globalThis.__shopeeSellerAppDrive = { create, classifyError, shopIdOfUrl, SYNC_KEY, VIDEO_KEY, DELETE_KEY, DELETE_RESULT_KEY, DELETE_UI_RUN_KEY, DELETE_LIVE_KEY, PUBLISH_KEY, PUBLISH_RESULT_KEY };
})();
