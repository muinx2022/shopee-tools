// Điều phối LƯỢT "Gắn video" (GĐ11b) ở background. Lượt đi qua NHIỀU lần chuyển trang của CHÍNH một tab Seller Centre (mỗi SP một trang sửa), nên mọi thứ sống sót qua chuyển trang
// nằm ở đây, không ở content script:
//   - trạng thái lượt (tab, shop, hàng đợi, kết quả, cờ dừng, SP đang làm) lưu qua `store` (chrome.storage.session) — service worker MV3 bị tắt rồi dậy lại thì đọc tiếp được, hoặc kết thúc
//     RÕ RÀNG ("lượt bị ngắt") chứ không treo im;
//   - KHOÁ chung giữa các tab (lock.js, kind "attachVideo") do background giữ suốt lượt và tự gia hạn (heartbeat) — nhả khi lượt xong / dừng / tab đóng / bị ngắt;
//   - content script ở trang sửa SP chỉ làm việc khi background xác nhận (HELLO): tab này đang có lượt VÀ URL đúng trang sửa của SP đang chờ — trang khác không bao giờ được động vào ô video;
//   - bytes video: background tải từ app (video-client.js), chuyển cho content theo mẩu ≤ 1 MB (base64 — tin nhắn extension chỉ mang JSON).
// Vòng đời một SP: navigating (tab đang sang trang sửa) → working (content đã nhận việc) → saving (đã bấm lưu / sắp bấm) → [RESULT] → pausing (nghỉ ngẫu nhiên 10–20 giây; có chrome.alarms đánh thức service worker) → navigating SP kế …;
// Canh trang im: working / saving mà không có tin nào TỪ TRANG (BEAT / PHASE / HELLO) quá WORK_WATCH_MS → SP đó lỗi "trang không phản hồi" (tính vào đếm 3 lỗi) rồi đi tiếp; heartbeat của background chỉ gia hạn khoá, KHÔNG làm mới mốc này;
// hết hàng đợi / dừng / lỗi → returning (tab về danh sách SP) → syncing (content đồng bộ lên Hub như bấm "Đồng bộ SP") → done (báo cáo nằm ở REPORT_KEY, lấy được sau khi chuyển trang).
// TỰ CHẠY TIẾP CÁC ĐỢT (run.chain, chỉ khi user tick ô "Tự chạy tiếp các đợt sau đến hết" lúc Xác nhận; chuỗi gắn với ĐÚNG shop + tab của lượt): sau khi một đợt xong BÌNH THƯỜNG và đã đồng bộ Hub, nếu kế hoạch đợt đó
// báo còn SP chưa kiểm (remaining > 0) thì → batchPause (nghỉ ngẫu nhiên 60–120 giây, timer + chrome.alarms như nghỉ giữa hai SP, sống qua service worker tắt nhờ trạng thái lưu) → planning (content ở trang danh sách lập
// kế hoạch đợt kế qua SELLER_VIDEO_NEXT_PLAN, KHÔNG hiện panel xác nhận; SP đã làm ở các đợt trước của chuỗi bị loại khỏi kế hoạch) → navigating … như một đợt mới. Chuỗi dừng khi: Dừng (cả lúc nghỉ / lập kế hoạch),
// đợt bị dừng / ngắt / shop đổi, kế hoạch kế không còn SP, đợt gắn 0 mà lỗi ≥ 1, tab sang shop khác, đủ VIDEO.maxBatches đợt, lập kế hoạch lỗi. Báo cáo cuối là TỔNG các đợt.
// Không đụng chrome.* — store / lock / app / navigate / đồng hồ truyền vào được (test Node).
import "./sync-core.js";

const core = globalThis.__shopeeSellerSyncCore;

export const RUN_KEY = "seller-sync-video-run";
export const REPORT_KEY = "seller-sync-video-report";
/** Danh sách SP bị bỏ qua lúc lập kế hoạch (có thể dài hàng nghìn dòng): ghi MỘT lần khi bắt đầu lượt, không nằm trong trạng thái lượt (được ghi lại mỗi nhịp). */
export const SKIPPED_KEY = "seller-sync-video-skipped";
/** Danh sách tabId đang có lượt gắn video đa tab (`multiTab: true`). */
export const TABS_KEY = "seller-sync-video-tabs";
/** Lượt không có hoạt động nào TỪ TRANG (HELLO / BEAT / PHASE / RESULT…; nhịp heartbeat của background KHÔNG tính) quá chừng này → coi như bị ngắt (service worker / tab chết). Áp cho mọi giai đoạn trừ working / saving. */
export const STALL_MS = 3 * 60_000;
/** Giai đoạn working / saving: content gửi BEAT mỗi 10 giây, nên quá chừng này không có tin nào từ trang (BEAT / PHASE / HELLO) → SP đó lỗi "trang không phản hồi" rồi đi tiếp. */
export const WORK_WATCH_MS = 5 * 60_000;
/** TRẦN CỨNG cho mỗi SP, tính từ lúc SP vào pha working: BEAT vẫn đều khi bước kẹt ở một await (vd fetch treo) nên canh "trang im" không đủ → chạm trần là SP đó lỗi "quá thời gian một SP", BEAT sau đó trả ok:false để bước tự thoát. */
export const WORK_CAP_MS = 12 * 60_000;
/** Đã bấm Dừng mà SP đang làm vẫn chưa xong sau chừng này → BEAT trả ok:false và lượt kết thúc (Dừng không bao giờ bị kẹt mãi). */
export const STOP_GRACE_MS = 3 * 60_000;
/** Tab được chuyển sang trang sửa mà content không báo (HELLO) trong chừng này → SP đó lỗi. */
export const NAV_WATCH_MS = 60_000;
/** Về trang danh sách mà content không đồng bộ xong trong chừng này → kết thúc không đồng bộ. */
export const SYNC_WATCH_MS = 120_000;
/** Chờ chừng này trước khi chuyển trang (để tin trả lời cuối kịp về content). */
export const NAV_DELAY_MS = 300;
/** Tên báo thức chrome.alarms đánh thức service worker khi nghỉ giữa hai SP. Timer setTimeout KHÔNG sống qua lúc service worker MV3 bị tắt (~30 giây im), mà nghỉ 10–20 giây (đúng cỡ hạn ~30 giây im thì tắt) thì content không còn gửi BEAT
 * (BEAT chỉ có lúc working / saving) nên không tin nhắn nào đánh thức nó — báo thức là đường dự phòng; timer vẫn là đường chính khi service worker còn sống. */
export const ALARM_NAME = "seller-sync-video-advance";
/** chrome.alarms không báo sớm hơn ~30 giây kể từ lúc đặt: báo thức chỉ là DỰ PHÒNG đặt ở max(giờ sang SP kế, bây giờ + chừng này) — trễ vài giây vẫn được; timer là đường chính. */
const ALARM_MIN_DELAY_MS = 30_000;
export const MAX_JOBS = 5000;
export const MAX_SKIPPED = 30_000;

const ACTIVE_PHASES = new Set(["navigating", "working", "saving", "pausing", "returning", "syncing", "batchPause", "planning"]);
const PHASE_LABEL = { navigating: "đang mở trang sửa", working: "đang làm", saving: "đang lưu", pausing: "nghỉ giữa hai SP", returning: "đang về danh sách", syncing: "đang đồng bộ lại lên Hub", batchPause: "nghỉ trước đợt kế", planning: "đang lập kế hoạch đợt kế" };

const isActive = (run) => Boolean(run) && ACTIVE_PHASES.has(run.phase);
const inWork = (run) => run.phase === "working" || run.phase === "saving";
/** Giữa hai đợt của lượt tự chạy: nghỉ (batchPause) hoặc content đang lập kế hoạch đợt kế (planning). Lúc này tab đứng yên ở trang danh sách, content là bên duy nhất còn sống để báo "còn sống". */
const inChainWait = (run) => run.phase === "batchPause" || run.phase === "planning";
const resultKey = (r) => `${r.kind}:${r.productId}`;
const skipKey = (s) => `${s.kind}:${s.productId ?? s.sku}`;
/** Kết quả của MỌI đợt đã xong trong chuỗi (run.chain.prior) + đợt hiện tại (run.results). Không có chuỗi → chỉ run.results như cũ. */
const allResults = (run) => [...(run.chain?.prior ?? []), ...(run.results ?? [])];
/** Mọi SP đã được làm trong chuỗi (gắn được / lỗi / bỏ qua / chưa xác minh): đợt sau KHÔNG lập kế hoạch lại chúng (SP lỗi vĩnh viễn không được chiếm chỗ mãi). Lần bấm tay sau thử lại bình thường. */
const chainExcluded = (run) => [...new Set(allResults(run).map(resultKey))];
const posInt = (v) => (typeof v === "number" && Number.isSafeInteger(v) && v > 0 ? v : null);
const trim = (s, n) => (typeof s === "string" && s.length > n ? `${s.slice(0, n)}…` : s);

/**
 * @param {{ store: { get(key): Promise<any>, set(key, value|null): Promise<void> }, lock: ReturnType<import("./lock.js").createLockManager>,
 *           app: { file(shopId, itemId, productId?): Promise<{ ok, bytes?, reason? }> }, navigate(tabId, url): Promise<void>,
 *           now?: () => number, random?: () => number, setTimer?, clearTimer?, log?: (line) => void,
 *           alarms?: { set(name, whenMs): Promise|void, clear(name): Promise|void } | null }} deps
 */
export function createVideoRunner({ store, lock, app, navigate, now = Date.now, random = Math.random, setTimer = setTimeout, clearTimer = clearTimeout, log = () => {}, known = null, alarms = null }) {
  let runSeq = 0;
  let chain = Promise.resolve();
  const serial = (fn) => {
    const run = chain.then(fn, fn);
    chain = run.then(() => {}, () => {});
    return run;
  };
  const timersBySlot = new Map();
  const navTimersByTab = new Map();
  const slotTimers = (slotKey) => {
    let t = timersBySlot.get(slotKey);
    if (!t) {
      t = { advance: null, watch: null, nav: null, alarmDue: null };
      timersBySlot.set(slotKey, t);
    }
    return t;
  };
  /** Lỗi báo thức không bao giờ làm hỏng lượt (timer vẫn chạy khi service worker còn sống). */
  const alarmSet = (whenMs) => { if (alarms) { try { Promise.resolve(alarms.set(ALARM_NAME, whenMs)).catch((e) => log(`gắn video: không đặt được báo thức: ${e?.message || e}`)); } catch (e) { log(`gắn video: không đặt được báo thức: ${e?.message || e}`); } } };
  const alarmClear = () => { if (alarms) { try { Promise.resolve(alarms.clear(ALARM_NAME)).catch(() => {}); } catch (_) { /* bỏ qua */ } } };
  const refreshAlarm = (clearWhenEmpty = true) => {
    let minDue = null;
    for (const st of timersBySlot.values()) {
      if (typeof st.alarmDue === "number" && (minDue === null || st.alarmDue < minDue)) minDue = st.alarmDue;
    }
    if (minDue !== null) alarmSet(minDue);
    else if (clearWhenEmpty) alarmClear();
  };
  const clearNav = (tabId) => {
    if (!Number.isSafeInteger(tabId)) return;
    const h = navTimersByTab.get(tabId);
    if (h !== undefined && h !== null) clearTimer(h);
    navTimersByTab.delete(tabId);
  };
  const clearTimers = (slotKey = "single", tabId = null) => {
    const t = slotTimers(slotKey);
    if (t.advance !== null) clearTimer(t.advance);
    if (t.watch !== null) clearTimer(t.watch);
    if (t.nav !== null) clearTimer(t.nav);
    t.advance = t.watch = t.nav = t.alarmDue = null;
    if (tabId !== null) clearNav(tabId);
    refreshAlarm(true);
  };
  /** Bytes video đang giữ trong bộ nhớ: `${run.id}:${index}` → Promise<{ ok, bytes?, reason? }>. Mất khi service worker tắt — tải lại được (file đổi MD5 là xác định, cùng bytes). */
  const fileLoads = new Map();
  const clearRunFiles = (runId) => {
    if (!runId) return;
    const prefix = `${runId}:`;
    for (const k of [...fileLoads.keys()]) {
      if (k.startsWith(prefix)) fileLoads.delete(k);
    }
  };

  const tabRunKey = (tabId) => `${RUN_KEY}:${tabId}`;
  const tabReportKey = (tabId) => `${REPORT_KEY}:${tabId}`;
  const tabSkippedKey = (tabId) => `${SKIPPED_KEY}:${tabId}`;
  const keysOf = (run) => (run?.multiTab === true
    ? { slot: `tab:${run.tabId}`, runKey: tabRunKey(run.tabId), reportKey: tabReportKey(run.tabId), skippedKey: tabSkippedKey(run.tabId) }
    : { slot: "single", runKey: RUN_KEY, reportKey: REPORT_KEY, skippedKey: SKIPPED_KEY });

  const loadSingle = async () => (await store.get(RUN_KEY)) ?? null;
  const loadTab = async (tabId) => (Number.isSafeInteger(tabId) ? ((await store.get(tabRunKey(tabId))) ?? null) : null);
  const loadForTab = async (tabId) => {
    const tr = await loadTab(tabId);
    if (isActive(tr)) return tr;
    const sr = await loadSingle();
    if (sr && sr.tabId === tabId) return sr;
    return tr ?? sr;
  };
  const save = async (run) => { run.updatedAt = now(); const { runKey } = keysOf(run); await store.set(runKey, run); };
  const loadTabs = async () => {
    try {
      const raw = await store.get(TABS_KEY);
      return Array.isArray(raw) ? [...new Set(raw.filter((id) => Number.isSafeInteger(id)))] : [];
    } catch (_) {
      return [];
    }
  };
  const saveTabs = async (ids) => {
    const clean = [...new Set(ids.filter((id) => Number.isSafeInteger(id)))];
    try { await store.set(TABS_KEY, clean.length > 0 ? clean : null); } catch (e) { log(`gắn video: không lưu được danh sách tab: ${e?.message || e}`); }
  };
  const addActiveTab = async (tabId) => {
    const cur = await loadTabs();
    if (!cur.includes(tabId)) { cur.push(tabId); await saveTabs(cur); }
  };
  const removeActiveTab = async (tabId) => {
    const cur = await loadTabs();
    if (cur.includes(tabId)) await saveTabs(cur.filter((id) => id !== tabId));
  };
  /** Mốc "có hoạt động" — CHỈ tin từ trang (và bước chuyển giai đoạn do chính background làm) mới làm mới nó; heartbeat của background chỉ gia hạn khoá chung. */
  const idleMs = (run) => now() - (run.activityAt ?? run.updatedAt ?? 0);
  const isStalled = (run) => idleMs(run) > (inWork(run) ? WORK_WATCH_MS : STALL_MS);
  const loadReportSingle = async () => (await store.get(REPORT_KEY)) ?? null;
  const loadReportTab = async (tabId) => (Number.isSafeInteger(tabId) ? ((await store.get(tabReportKey(tabId))) ?? null) : null);
  const go = (tabId, url, slotKey = "single") => {
    clearNav(tabId);
    const t = slotTimers(slotKey);
    if (t.nav !== null) { clearTimer(t.nav); t.nav = null; }
    const h = setTimer(() => {
      if (navTimersByTab.get(tabId) === h) navTimersByTab.delete(tabId);
      if (t.nav === h) t.nav = null;
      Promise.resolve().then(() => navigate(tabId, url)).catch((e) => log(`gắn video: không chuyển được tab ${tabId} tới ${url}: ${e?.message || e}`));
    }, NAV_DELAY_MS);
    navTimersByTab.set(tabId, h);
    t.nav = h;
  };

  const counts = (run) => {
    const res = allResults(run);
    return {
      attached: res.filter((r) => r.status === "attached").length,
      failed: res.filter((r) => r.status === "failed").length,
      unverified: res.filter((r) => r.status === "unverified").length,
      skipped: (run.skippedPlanCount ?? 0) + res.filter((r) => r.status === "skipped").length,
    };
  };
  const progressText = (run) => {
    const c = counts(run);
    const job = run.jobs[run.index];
    const pos = Math.min(run.index + 1, run.jobs.length);
    // Nghỉ 10–20 giây giữa hai SP: nói rõ đang nghỉ + còn bao lâu + SP kế (popup / nút nổi hỏi lại mỗi vài giây nên số đếm lùi theo); hết nghỉ thì pha đổi nên dòng này tự biến mất.
    // Nghỉ 60–120 giây giữa hai ĐỢT (lượt tự chạy): "đợt k" là số đợt SẮP chạy.
    const head = run.phase === "pausing" && typeof run.nextAt === "number"
      ? `Đang tạm nghỉ giữa các SP (còn ${Math.max(1, Math.ceil((run.nextAt - now()) / 1000))} giây) — SP kế: ${Math.min(run.index + 2, run.jobs.length)}/${run.jobs.length}`
      : run.phase === "batchPause" && typeof run.nextAt === "number"
        ? `Đang tạm nghỉ trước đợt kế (còn ${Math.max(1, Math.ceil((run.nextAt - now()) / 1000))} giây) — đợt ${(run.chain?.batch ?? 0) + 1}`
        : run.phase === "planning"
          ? `Đang đọc SP và lập kế hoạch đợt ${(run.chain?.batch ?? 0) + 1} (không cần xác nhận)`
          : `Gắn video${run.chain ? ` (đợt ${run.chain.batch})` : ""}: SP ${pos}/${run.jobs.length}${job ? ` — ${job.sku}` : ""} (${PHASE_LABEL[run.phase] ?? run.phase})`;
    return `${head}; đã gắn ${c.attached}, lỗi ${c.failed}, bỏ qua ${c.skipped}${c.unverified > 0 ? `, chưa xác minh ${c.unverified}` : ""}` +
      `${run.stop ? " — đang dừng…" : ""}. Đừng đóng tab Seller Centre này.`;
  };
  const linesOf = (rep, which) => (which === "errors" ? rep.errorLines : which === "unverified" ? rep.unverifiedLines : rep.skippedLines) ?? [];
  const slimReport = (rep) => (rep ? { at: rep.at, text: rep.text, attached: rep.attached, failed: rep.failed, unverified: rep.unverified ?? 0, skipped: rep.skipped, notDone: rep.notDone, errorCount: rep.errors?.length ?? 0, skippedCount: rep.skipped ?? 0, truncated: rep.truncated === true, interrupted: rep.interrupted ?? null, stopReason: rep.stopReason ?? null, attachedItems: Array.isArray(rep.attachedItems) ? rep.attachedItems : [], failedItems: Array.isArray(rep.failedItems) ? rep.failedItems : [], skippedItems: Array.isArray(rep.skippedItems) ? rep.skippedItems : [], unverifiedItems: Array.isArray(rep.unverifiedItems) ? rep.unverifiedItems : [] } : null);

  /** Rút gọn báo cáo khi chrome.storage.session hết dung lượng: mức 1 cắt các danh sách dài (giữ đếm + chữ), mức 2 chỉ còn số + chữ ngắn. Luôn ghi rõ "đã cắt". */
  const shrinkReport = (rep, level) => {
    const cut = (arr, n) => (Array.isArray(arr) && arr.length > n ? [...arr.slice(0, n), `… đã cắt (${arr.length - n} dòng nữa)`] : (arr ?? []));
    if (level === 1) {
      return { ...rep, errors: (rep.errors ?? []).slice(0, 50), errorLines: cut(rep.errorLines, 200), skippedLines: cut(rep.skippedLines, 200), unverifiedLines: cut(rep.unverifiedLines, 200),
        text: `${rep.text}\n(danh sách dài đã bị cắt vì hết dung lượng lưu tạm)`, truncated: true };
    }
    return { at: rep.at, attached: rep.attached, failed: rep.failed, unverified: rep.unverified ?? 0, skipped: rep.skipped, notDone: rep.notDone, interrupted: rep.interrupted ?? null, stopReason: rep.stopReason ?? null, tabId: rep.tabId, delivered: false, errors: [], errorLines: [], skippedLines: [], unverifiedLines: [],
      text: `${String(rep.text).split("\n").slice(0, 3).join("\n").slice(0, 600)}\n(báo cáo đã cắt gọn vì hết dung lượng lưu tạm)`, truncated: true };
  };

  /** Đầu vào của buildVideoReport: lượt thường = chính run; lượt tự chạy = tổng các đợt (kết quả cộng dồn, danh sách bỏ qua gộp qua các kế hoạch, bỏ những SP về sau đã gắn / đã làm ở đợt khác). */
  const reportInput = (run, skippedPlan) => {
    if (!run.chain) return { ...run, skippedPlan };
    const done = new Set(chainExcluded(run));
    return { ...run, results: allResults(run), jobs: { length: run.chain.prior.length + run.jobs.length }, batchCount: run.chain.batch, skippedPlan: skippedPlan.filter((s) => !done.has(`${s.kind}:${s.productId}`)) };
  };
  /** Gộp danh sách bỏ qua của kế hoạch đợt kế vào skippedKey (không trùng); trả số dòng còn lại sau khi bỏ SP đã làm. */
  const mergeSkipped = async (run, skippedNew) => {
    const { skippedKey } = keysOf(run);
    let prev = [];
    try { prev = (await store.get(skippedKey)) ?? []; } catch (_) { prev = []; }
    const seen = new Set(prev.map(skipKey));
    for (const s of skippedNew) { if (prev.length >= MAX_SKIPPED) break; const k = skipKey(s); if (!seen.has(k)) { seen.add(k); prev.push(s); } }
    try { await store.set(skippedKey, prev); } catch (e) { log(`gắn video: không gộp được danh sách bỏ qua của đợt kế: ${e?.message || e}`); }
    const done = new Set(chainExcluded(run));
    return prev.filter((s) => !done.has(`${s.kind}:${s.productId}`)).length;
  };

  // ── Kết thúc ──
  /**
   * Đóng lượt: ghi báo cáo, lưu pha done, nhả khoá. chrome.storage.session có hạn mức: danh sách bỏ qua (SKIPPED_KEY) được XOÁ TRƯỚC khi ghi báo cáo; ghi báo cáo lỗi thì thử bản rút gọn;
   * lưu trạng thái lượt lỗi thì xoá luôn trạng thái lượt (không còn "active"); và KHOÁ LUÔN được nhả (finally) — lượt không bao giờ giữ khoá mãi vì lỗi lưu.
   */
  const complete = async (run, { syncText = null, interrupted = null } = {}) => {
    if (syncText) run.syncText = syncText;
    if (interrupted) run.interrupted = interrupted;
    run.phase = "done";
    const { slot, runKey, reportKey, skippedKey } = keysOf(run);
    clearTimers(slot, run.tabId);
    clearRunFiles(run.id);
    let report = null;
    try {
      let skippedPlan = [];
      try { skippedPlan = (await store.get(skippedKey)) ?? []; } catch (e) { log(`gắn video: không đọc được danh sách bỏ qua: ${e?.message || e}`); }
      try { await store.set(skippedKey, null); } catch (e) { log(`gắn video: không xoá được danh sách bỏ qua: ${e?.message || e}`); }
      const full = core.buildVideoReport(reportInput(run, skippedPlan), now());
      const { skippedList, ...rest } = full;                 // danh sách đối tượng bỏ qua có thể rất dài: báo cáo chỉ giữ dạng dòng chữ
      void skippedList;
      report = { ...rest, tabId: run.tabId, delivered: false };
      let written = false;
      for (const level of [0, 1, 2]) {
        const candidate = level === 0 ? report : shrinkReport(report, level);
        try { await store.set(reportKey, candidate); report = candidate; written = true; break; } catch (e) { log(`gắn video: không ghi được báo cáo (mức ${level}): ${e?.message || e}`); }
      }
      if (!written) report = shrinkReport(report, 2);
      if (run.multiTab === true) {
        try { await store.set(runKey, null); } catch (e) { log(`gắn video: không xoá được trạng thái lượt tab ${run.tabId}: ${e?.message || e}`); }
        await removeActiveTab(run.tabId);
        try { await store.set(REPORT_KEY, { ...report, delivered: true }); } catch (_) { /* bản sao báo cáo mới nhất cho status() không tabId */ }
      } else {
        try { await save(run); } catch (e) {
          log(`gắn video: không lưu được pha done, xoá trạng thái lượt: ${e?.message || e}`);
          try { await store.set(RUN_KEY, null); } catch (e2) { log(`gắn video: không xoá được trạng thái lượt: ${e2?.message || e2}`); }
        }
      }
    } finally {
      if (run.lockToken) await lock.release(run.lockToken).catch(() => {});
    }
    return report;
  };
  const interrupt = async (run, reason) => { await complete(run, { interrupted: reason }); };

  const armWatch = (run) => {
    const { slot } = keysOf(run);
    const t = slotTimers(slot);
    if (t.watch !== null) clearTimer(t.watch);
    const work = inWork(run);
    const sync = run.phase === "returning" || run.phase === "syncing";
    const chainWait = inChainWait(run);
    const expect = { slot, tabId: run.tabId, multiTab: run.multiTab === true, id: run.id, index: run.index, phase: run.phase, navAt: run.navAt, work, sync, chainWait };
    const ms = work ? Math.max(1000, workDeadlineIn(run)) : sync ? Math.max(1000, SYNC_WATCH_MS - idleMs(run)) : chainWait ? Math.max(1000, STALL_MS - idleMs(run) + 1000) : NAV_WATCH_MS;
    t.watch = setTimer(() => { serial(() => watchFired(expect)).catch((e) => log(`gắn video: watchdog lỗi: ${e?.message || e}`)); }, ms);
  };
  /** Lý do SP đang làm (working / saving) phải bị bỏ ngay bây giờ, hoặc null: quá TRẦN CỨNG WORK_CAP_MS kể từ lúc vào working (kể cả khi trang vẫn BEAT đều — bước có thể kẹt ở một await); đã bấm Dừng mà
   * SP chưa xong sau STOP_GRACE_MS; trang im quá WORK_WATCH_MS (không BEAT / PHASE). */
  const workExpiry = (run) => {
    const t = now();
    if (t - (run.workStartAt ?? run.navAt ?? t) >= WORK_CAP_MS) return `quá thời gian một SP (${WORK_CAP_MS / 60_000} phút kể từ lúc bắt đầu làm)`;
    if (run.stop === true && run.stopAt != null && t - run.stopAt >= STOP_GRACE_MS) return `đã bấm Dừng nhưng SP đang làm chưa xong sau ${STOP_GRACE_MS / 60_000} phút`;
    if (idleMs(run) >= WORK_WATCH_MS) return `trang không phản hồi (không có tin từ trang quá ${WORK_WATCH_MS / 60_000} phút)`;
    return null;
  };
  /** Còn bao lâu (ms) tới mốc gần nhất mà workExpiry có thể khác null — để hẹn giờ canh. */
  const workDeadlineIn = (run) => {
    const t = now();
    const cands = [WORK_WATCH_MS - idleMs(run), WORK_CAP_MS - (t - (run.workStartAt ?? run.navAt ?? t))];
    if (run.stop === true && run.stopAt != null) cands.push(STOP_GRACE_MS - (t - run.stopAt));
    return Math.min(...cands);
  };
  /** SP đang làm hết hạn (xem workExpiry): ghi lỗi (tính vào đếm lỗi liên tiếp; đã bấm Dừng thì recordResult kết thúc lượt) rồi đi tiếp — không bao giờ treo. */
  const workStalled = (run, why = workExpiry(run)) => recordResult(run, { index: run.index, status: "failed", reason: why ?? "SP đang làm hết hạn" });
  const watchFired = async (expect) => {
    const run = expect.multiTab ? await loadTab(expect.tabId) : await loadSingle();
    if (!isActive(run) || run.id !== expect.id || run.index !== expect.index) return;
    if (expect.work) {
      // working ↔ saving đổi qua lại không phải lý do bỏ canh; trang có tin gần đây thì canh tiếp phần còn lại.
      if (!inWork(run)) return;
      const why = workExpiry(run);
      if (why) await workStalled(run, why); else armWatch(run);
      return;
    }
    if (expect.sync) {
      // Về danh sách / đang đồng bộ: content gửi BEAT (sync) mỗi 10 giây trong lúc đồng bộ → canh tính từ LẦN HOẠT ĐỘNG CUỐI, không cố định kể từ lúc bắt đầu (shop lớn đồng bộ vài phút không bị cắt;
      // content chết thì im SYNC_WATCH_MS là bị gỡ).
      if (run.phase !== "returning" && run.phase !== "syncing") return;
      if (idleMs(run) >= SYNC_WATCH_MS) {
        if (run.chain?.on && !run.stopReason) run.stopReason = "trang danh sách không phản hồi — không chạy tiếp các đợt sau";
        await complete(run, { syncText: "Chưa đồng bộ lên Hub (trang danh sách không phản hồi) — bấm Đồng bộ SP." });
      } else armWatch(run);
      return;
    }
    if (expect.chainWait) {
      // Nghỉ / lập kế hoạch giữa hai đợt: content ở trang danh sách gửi BEAT {chain:true} mỗi 10 giây; im quá STALL_MS (tab đóng / chuyển trang / service worker + content cùng chết) → kết thúc chuỗi, không treo.
      if (!inChainWait(run)) return;
      if (idleMs(run) > STALL_MS) await interrupt(run, "chuỗi tự chạy bị ngắt — tab Seller Centre không còn hoạt động giữa hai đợt quá 3 phút (đã đóng hoặc chuyển trang?)");
      else armWatch(run);
      return;
    }
    if (run.phase !== expect.phase || run.navAt !== expect.navAt) return;
    if (run.phase === "navigating") {
      await recordResult(run, { index: run.index, status: "failed", reason: `trang sửa SP không nạp được sau ${NAV_WATCH_MS / 1000} giây (tab không tới trang sửa, hoặc chưa đăng nhập)` });
    }
  };

  /** Kết thúc phần việc (hết hàng đợi / dừng / lỗi): cần đồng bộ lại Hub thì tab về danh sách chờ content đồng bộ (phase returning); không thì báo cáo luôn và vẫn về danh sách. */
  const finish = async (run, reason = null) => {
    if (reason && !run.stopReason) run.stopReason = reason;
    const { slot } = keysOf(run);
    clearTimers(slot, run.tabId);
    const attached = (run.results ?? []).filter((r) => r.status === "attached").length;       // chỉ ĐỢT HIỆN TẠI (counts() là tổng các đợt)
    const needSync = !run.skipSync && !run.shopChanged && (attached > 0 || run.clicked === true);
    if (needSync) {
      run.phase = "returning";
      run.navAt = now();
      run.activityAt = run.navAt;
      await save(run);
      go(run.tabId, core.VIDEO_LIST_URL, slot);
      armWatch(run);
      return;
    }
    await endBatch(run);
    if (!(run.multiTab === true && run.skipSync === true)) {
      go(run.tabId, core.VIDEO_LIST_URL, slot);
    }
  };

  /**
   * Một đợt đã xong phần việc (và đã đồng bộ Hub nếu cần). Lượt thường → đóng lượt (complete) trả báo cáo. Lượt tự chạy → quyết định: kết thúc (báo cáo cuối = TỔNG các đợt) hoặc nghỉ 60–120 giây rồi chạy đợt kế
   * (trả null: lượt còn tiếp). Chỉ chạy tiếp khi đợt kết thúc BÌNH THƯỜNG: không có stopReason / interrupted / shop đổi / Dừng, kế hoạch đợt này còn SP chưa kiểm, không phải đợt gắn 0 mà có lỗi, chưa đủ maxBatches đợt.
   */
  const endBatch = async (run, syncText = null) => {
    if (!run.chain?.on) return complete(run, { syncText });
    if (syncText) run.syncText = syncText;
    const k = run.chain.batch;
    if (run.stop && !run.stopReason) run.stopReason = "đã dừng theo yêu cầu";
    if (!run.stopReason && !run.interrupted) {
      const res = run.results ?? [];
      const attached = res.filter((r) => r.status === "attached").length;
      const failed = res.filter((r) => r.status === "failed").length;
      if (!(run.chain.remaining > 0)) run.chainNote = "Đã chạy hết: không còn SP nào chưa kiểm.";
      else if (attached === 0 && failed >= 1) run.stopReason = `đợt ${k} không gắn được SP nào và có ${failed} SP lỗi — dừng, không chạy tiếp các đợt sau`;
      else if (k >= core.VIDEO.maxBatches) run.stopReason = `đã chạy ${k} đợt (trần ${core.VIDEO.maxBatches} đợt) — bấm "Gắn video cho SP" để gắn tiếp`;
    }
    if (run.stopReason || run.interrupted || run.chainNote) return complete(run);
    const delay = core.VIDEO.batchPauseMinMs + Math.floor(random() * (core.VIDEO.batchPauseMaxMs - core.VIDEO.batchPauseMinMs + 1));
    run.phase = "batchPause";
    run.nextAt = now() + delay;
    run.activityAt = now();
    await save(run);
    scheduleAdvance(run, delay);
    armWatch(run);
    return null;
  };

  const scheduleAdvance = (run, ms) => {
    const { slot } = keysOf(run);
    const t = slotTimers(slot);
    if (t.advance !== null) clearTimer(t.advance);
    t.alarmDue = ms > 0 ? now() + Math.max(ms, ALARM_MIN_DELAY_MS) : null;
    refreshAlarm(true);
    const tabId = run.tabId;
    const multiTab = run.multiTab === true;
    t.advance = setTimer(() => { t.advance = null; serial(() => advance(slot, tabId, multiTab)).catch((e) => log(`gắn video: không sang SP kế: ${e?.message || e}`)); }, Math.max(0, ms));
  };
  const advance = async (slot, tabId, multiTab) => {
    const t = slotTimers(slot);
    t.alarmDue = null;
    refreshAlarm(true);                                              // đã tới giờ (timer hoặc báo thức) — cập nhật / xoá báo thức
    const run = multiTab ? await loadTab(tabId) : await loadSingle();
    if (isActive(run) && run.phase === "batchPause") {
      // Hết nghỉ giữa hai đợt: content (ở trang danh sách, nó hỏi trạng thái mỗi 3 giây) thấy phase "planning" thì lập kế hoạch đợt kế rồi báo qua nextBatch.
      if (run.stop) { run.stopReason ??= "đã dừng theo yêu cầu"; await complete(run); return; }
      run.phase = "planning";
      run.navAt = now();
      run.activityAt = run.navAt;
      await save(run);
      armWatch(run);
      return;
    }
    if (!isActive(run) || run.phase !== "pausing") return;
    if (run.stop) { await finish(run, "đã dừng theo yêu cầu"); return; }
    run.index += 1;
    run.phase = "navigating";
    run.navAt = now();
    run.activityAt = run.navAt;
    run.workStartAt = null;
    run.stopAt = null;
    run.savedProductId = null;
    await save(run);
    go(run.tabId, core.videoEditUrl(run.jobs[run.index]), slot);
    armWatch(run);
  };

  /** Ghi kết quả một SP rồi quyết định: dừng (cờ dừng / 3 lỗi liên tiếp / shop đổi / hết hàng đợi) hay nghỉ rồi sang SP kế. */
  const recordResult = async (run, { index, status, reason = null, shopChanged = false, clicked = false, confirmedHasVideo = false }) => {
    const job = run.jobs[index];
    // Bản nháp "đã bấm Hiển thị mà chưa xác minh được video" (status "unverified"): chưa có bằng chứng lỗi nên KHÔNG phải lỗi và KHÔNG tính vào đếm lỗi liên tiếp (không cộng, không xoá).
    run.activityAt = now();
    run.results.push({ index, sku: job.sku, kind: job.kind, productId: job.productId, status, reason: typeof reason === "string" ? trim(reason, 300) : null, at: now() });
    if (clicked || status === "attached") run.clicked = true;
    // SP vừa gắn video xong (hoặc API xác nhận đã có video lúc chạy): nhớ theo shop để lần lập kế hoạch sau bỏ qua không gọi Shopee.
    if ((status === "attached" || (status === "skipped" && reason === "đã có video" && confirmedHasVideo === true && job.kind === "live")) && known) { try { await known.add(run.shopId, [job.productId]); } catch (_) { /* bỏ qua */ } }
    if (status === "failed") run.fails += 1;
    else if (status === "attached") run.fails = 0;
    if (shopChanged) { run.shopChanged = true; run.stopReason ??= "shop đã đổi giữa lượt"; }
    else if (status === "failed" && run.fails >= core.VIDEO.maxConsecutiveFails) run.stopReason ??= `${run.fails} SP lỗi liên tiếp — nghi giao diện Shopee đổi`;
    run.savedProductId = null;
    clearRunFiles(run.id);
    const last = index + 1 >= run.jobs.length;
    if (run.stopReason || last) { await finish(run); return { ok: true, finished: true }; }
    if (run.stop) { await finish(run, "đã dừng theo yêu cầu"); return { ok: true, finished: true }; }
    const delay = status === "skipped" ? 0 : core.VIDEO.pauseMinMs + Math.floor(random() * (core.VIDEO.pauseMaxMs - core.VIDEO.pauseMinMs + 1));
    run.phase = "pausing";
    run.nextAt = now() + delay;
    await save(run);
    scheduleAdvance(run, delay);
    return { ok: true, finished: false };
  };

  /** Gia hạn khoá chung; `active` (mặc định) = tin này đến TỪ TRANG nên đồng thời đánh dấu "có hoạt động". Heartbeat của background gọi với active:false — nếu không, trang chết mà service worker
   * còn sống thì lượt không bao giờ phát hiện được. Mất khoá (hết hạn / tab khác chen vào) → lượt bị ngắt, trả false. */
  const touch = async (run, active = true) => {
    const ok = await lock.heartbeat(run.lockToken).catch(() => false);
    if (!ok) { await interrupt(run, "mất khoá chung giữa các tab (hết hạn hoặc việc khác chen vào) — lượt bị ngắt"); return false; }
    if (active) run.activityAt = now();
    await save(run);
    return true;
  };
  /** Lượt im quá hạn của giai đoạn hiện tại? working / saving → SP đó lỗi (rồi đi tiếp); giai đoạn khác → kết thúc "bị ngắt". Trả true nếu đã xử lý. */
  const handleStall = async (run) => {
    if (inWork(run)) {
      const why = workExpiry(run);
      if (!why) return false;
      await workStalled(run, why);
      return true;
    }
    if (idleMs(run) <= STALL_MS) return false;
    await interrupt(run, "lượt bị ngắt — không có hoạt động từ trang quá 3 phút (service worker hoặc tab có thể đã bị tắt)");
    return true;
  };

  /** Kiểm + chuẩn hoá kế hoạch từ content → { jobs, skippedPlan } | { error }. allowEmpty: kế hoạch không có SP (chỉ hợp lệ ở đợt kế của lượt tự chạy: nghĩa là đã hết). */
  const parsePlan = (plan, allowEmpty = false) => {
    if (!plan || typeof plan !== "object" || !Number.isSafeInteger(plan.shopId) || plan.shopId <= 0 || !Array.isArray(plan.items)) return { error: "kế hoạch sai dạng" };
    if ((plan.items.length === 0 && !allowEmpty) || plan.items.length > MAX_JOBS) return { error: `kế hoạch có ${plan.items.length} SP (cần 1–${MAX_JOBS})` };
    const jobs = [];
    const seen = new Set();
    for (const it of plan.items) {
      if (!core.isVideoJob(it)) return { error: `kế hoạch có SP sai dạng (${trim(JSON.stringify(it), 100)})` };
      const key = `${it.kind}:${it.productId}`;
      if (seen.has(key)) return { error: `kế hoạch có SP trùng (${key})` };
      seen.add(key);
      jobs.push({ productId: it.productId, sku: it.sku.trim(), kind: it.kind, name: typeof it.name === "string" ? trim(it.name, 120) : "", itemIdGoc: it.itemIdGoc, bytes: it.bytes, durationSec: typeof it.durationSec === "number" ? it.durationSec : null });
    }
    const skippedPlan = (Array.isArray(plan.skipped) ? plan.skipped : []).slice(0, MAX_SKIPPED).map((s) => ({
      productId: posInt(s?.productId), sku: typeof s?.sku === "string" ? s.sku : null, name: typeof s?.name === "string" ? trim(s.name, 60) : "", kind: s?.kind === "draft" ? "draft" : "live",
      reason: typeof s?.reason === "string" ? trim(s.reason, 200) : "?",
    }));
    return { jobs, skippedPlan };
  };
  /** Số SP chưa kiểm mà kế hoạch báo (plan.remaining), 0 nếu thiếu / sai dạng. */
  const remainingOf = (plan) => (Number.isSafeInteger(plan?.remaining) && plan.remaining > 0 ? plan.remaining : 0);

  const owned = (run, tabId, index) => isActive(run) && run.tabId === tabId && (index === undefined || run.index === index);

  const activeStatusOf = (run) => {
    const c = counts(run);
    return {
      active: true, runId: run.id, multiTab: run.multiTab === true, phase: run.phase, index: run.index, total: run.jobs.length, sku: run.jobs[run.index]?.sku ?? null, tabId: run.tabId, stopping: run.stop === true, ...c, text: progressText(run), report: null,
      // Lượt tự chạy: content cần biết khi nào tới lúc lập kế hoạch đợt kế (phase "planning") và loại những SP nào ra khỏi kế hoạch.
      chain: run.chain?.on ? { batch: run.chain.batch, shopId: run.shopId, ...(Array.isArray(run.chain.includeIds) ? { includeIds: run.chain.includeIds } : {}), ...(run.phase === "planning" ? { excludeIds: chainExcluded(run) } : {}) } : null,
    };
  };
  const stopOne = async (run) => {
    if (!isActive(run)) return null;
    const { slot } = keysOf(run);
    if (run.phase === "returning" || run.phase === "syncing") {
      if (!run.chain?.on) return { ok: true, text: "Lượt đã xong phần việc, đang đồng bộ lại lên Hub." };
      run.stop = true;                                                 // chuỗi tự chạy: đợt này đã xong, đồng bộ nốt rồi KHÔNG chạy đợt kế (endBatch đọc cờ này)
      await save(run);
      return { ok: true, text: "Đã nhận lệnh dừng — đợt này đang đồng bộ lại lên Hub, xong sẽ không chạy đợt kế." };
    }
    if (inChainWait(run)) {                                            // nghỉ / đang lập kế hoạch giữa hai đợt: dừng ngay (content đang lập kế hoạch bị BEAT ok:false làm huỷ)
      run.stop = true;
      run.stopReason ??= "đã dừng theo yêu cầu";
      clearTimers(slot, run.tabId);
      await complete(run);
      return { ok: true, text: "Đã dừng." };
    }
    run.stop = true;
    if (inWork(run)) run.stopAt ??= now();                           // mốc của STOP_GRACE_MS: SP đang làm phải xong trong chừng đó
    if (run.phase === "navigating" || run.phase === "pausing") {
      await finish(run, "đã dừng theo yêu cầu");
      return { ok: true, text: "Đã dừng." };
    }
    await save(run);
    return { ok: true, text: "Đã nhận lệnh dừng — SP đang làm sẽ chạy xong, không sang SP kế." };
  };

  // ── API ──
  const api = {
    /** Bắt đầu lượt cho kế hoạch `plan` (từ content: { shopId, shopName, items, skipped }) trên tab `tabId`. Lấy khoá chung; đang có lượt khác / khoá bị giữ → { ok:false, error, holder? }. */
    start: ({ tabId, plan, autoContinue = false, includeIds = null, skipSync = false, multiTab = false }) => serial(async () => {
      if (!Number.isSafeInteger(tabId)) return { ok: false, error: "không biết tab nào" };
      const isMulti = multiTab === true;
      const curSingle = await loadSingle();
      if (isActive(curSingle)) {
        if (!isStalled(curSingle)) return { ok: false, error: "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video" };
        await interrupt(curSingle, "lượt trước bị ngắt (không có hoạt động từ trang quá hạn)");
      }
      if (isMulti) {
        const own = await loadTab(tabId);
        if (isActive(own)) {
          if (!isStalled(own)) return { ok: false, error: "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video" };
          await interrupt(own, "lượt trước bị ngắt (không có hoạt động từ trang quá hạn)");
        }
      } else {
        const tabIds = await loadTabs();
        for (const tid of tabIds) {
          const tr = await loadTab(tid);
          if (!isActive(tr)) { await removeActiveTab(tid); continue; }
          if (!isStalled(tr)) return { ok: false, error: "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video" };
          await interrupt(tr, "lượt trước bị ngắt (không có hoạt động từ trang quá hạn)");
        }
      }
      const parsed = parsePlan(plan);
      if (parsed.error) return { ok: false, error: parsed.error };
      const { jobs, skippedPlan } = parsed;
      const acq = await lock.acquire({ owner: tabId, kind: "attachVideo", shared: isMulti });
      if (!acq.ok) return { ok: false, error: "đang có việc khác chạy (khoá chung giữa các tab)", holder: acq.holder };
      const t = now();
      const run = {
        id: `v${t.toString(36)}-${tabId}-${++runSeq}-${Math.floor(random() * 1e9).toString(36)}`, tabId, shopId: plan.shopId, shopName: typeof plan.shopName === "string" ? trim(plan.shopName, 120) : null,
        lockToken: acq.token, startedAt: t, updatedAt: t, activityAt: t, jobs, skippedPlanCount: skippedPlan.length, index: 0, phase: "navigating", navAt: t, results: [], fails: 0, stop: false, stopReason: null,
        shopChanged: false, clicked: false, savedProductId: null, nextAt: null, syncText: null, interrupted: null, chainNote: null,
        ...(skipSync === true ? { skipSync: true } : {}),
        ...(isMulti ? { multiTab: true } : {}),
        // Tự chạy tiếp các đợt (user tick lúc Xác nhận): gắn với đúng shop + tab này. batch = số đợt đang chạy; remaining = SP chưa kiểm của kế hoạch đợt đó; prior = kết quả (rút gọn) của các đợt đã xong.
        chain: autoContinue === true ? { on: true, batch: 1, remaining: remainingOf(plan), prior: [], ...(Array.isArray(includeIds) && includeIds.length > 0 ? { includeIds: includeIds.map(String) } : {}) } : null,
      };
      const { slot, reportKey, skippedKey } = keysOf(run);
      clearTimers(slot, tabId);
      await store.set(reportKey, null);
      if (isMulti) {
        if ((await loadReportSingle())?.tabId === tabId) {
          try { await store.set(REPORT_KEY, null); } catch (_) { /* bỏ qua */ }
        }
      } else {
        await store.set(tabReportKey(tabId), null);
      }
      await store.set(skippedKey, skippedPlan);
      await save(run);
      if (isMulti) await addActiveTab(tabId);
      go(tabId, core.videoEditUrl(jobs[0]), slot);
      armWatch(run);
      return { ok: true, total: jobs.length, runId: run.id };
    }),

    /** Lượt tự chạy, phase "planning": content (trang danh sách) báo kế hoạch đợt kế { shopId, shopName, items, skipped, remaining } hoặc lỗi lập kế hoạch (error). Kế hoạch hợp lệ có SP → chạy đợt kế luôn (KHÔNG có bước xác nhận);
     * không có SP → kết thúc bình thường; lỗi / shop khác shop của chuỗi → kết thúc kèm lý do. Báo lúc không còn "planning" (đã bấm Dừng / lượt đã kết thúc) → bỏ qua. */
    nextBatch: ({ tabId, plan, error }) => serial(async () => {
      const run = await loadForTab(tabId);
      if (!isActive(run) || run.tabId !== tabId || run.phase !== "planning" || run.chain?.on !== true) return { ok: false, ignored: true };
      const { slot } = keysOf(run);
      const k = run.chain.batch + 1;
      const end = async (patch) => { Object.assign(run, patch); clearTimers(slot, run.tabId); await complete(run); return { ok: true, ended: true }; };
      if (run.stop) return end({ stopReason: run.stopReason ?? "đã dừng theo yêu cầu" });
      if (typeof error === "string" && error) return end({ stopReason: `không lập được kế hoạch đợt ${k}: ${trim(error, 300)}` });
      if (!plan || typeof plan !== "object") return end({ stopReason: `kế hoạch đợt ${k} sai dạng` });
      if (plan.shopId !== run.shopId) return end({ stopReason: `shop trong tab (shop_id ${plan.shopId}) khác shop của lượt (shop_id ${run.shopId}) — dừng, không gắn đợt ${k}` });
      const parsed = parsePlan(plan, true);
      if (parsed.error) return end({ stopReason: `kế hoạch đợt ${k}: ${parsed.error}` });
      if (parsed.jobs.length === 0) { await mergeSkipped(run, parsed.skippedPlan); return end({ chainNote: "Đã chạy hết: lần lập kế hoạch cuối không còn SP nào cần gắn video." }); }
      if (!(await touch(run))) return { ok: false, ended: true };       // mất khoá giữa chừng: touch đã kết thúc lượt "bị ngắt"
      // Đợt vừa xong được cất gọn vào chain.prior (báo cáo cộng dồn; chainExcluded dùng cho kế hoạch sau), rồi bắt đầu đợt mới như start().
      run.chain.prior.push(...run.results.map((r) => ({ sku: r.sku, kind: r.kind, productId: r.productId, status: r.status, reason: typeof r.reason === "string" ? trim(r.reason, 200) : null, batch: run.chain.batch })));
      run.chain.batch = k;
      run.chain.remaining = remainingOf(plan);
      Object.assign(run, { jobs: parsed.jobs, index: 0, results: [], fails: 0, clicked: false, savedProductId: null, workStartAt: null, stopAt: null, nextAt: null, phase: "navigating", navAt: now(), activityAt: now() });
      run.skippedPlanCount = await mergeSkipped(run, parsed.skippedPlan);
      await save(run);
      go(run.tabId, core.videoEditUrl(parsed.jobs[0]), slot);
      armWatch(run);
      return { ok: true, total: parsed.jobs.length, batch: k };
    }),

    /** Content vừa nạp trang hỏi: có việc cho trang này không? → { action: "work", index, shopId, job } | { action: "verify", … } | { action: "sync" } | { action: "none", report? }. */
    hello: ({ tabId, url }) => serial(async () => {
      const run = await loadForTab(tabId);
      if (!isActive(run)) {
        const tabRep = await loadReportTab(tabId);
        if (tabRep && tabRep.tabId === tabId && tabRep.delivered === false) {
          tabRep.delivered = true;
          await store.set(tabReportKey(tabId), tabRep);
          return { action: "none", report: slimReport(tabRep) };
        }
        if (!run) return { action: "none" };
        const rep = await loadReportSingle();
        if (rep && rep.tabId === tabId && rep.delivered === false) { rep.delivered = true; await store.set(REPORT_KEY, rep); return { action: "none", report: slimReport(rep) }; }
        return { action: "none" };
      }
      if (run.tabId !== tabId) return { action: "none" };
      if (!(await touch(run))) return { action: "none" };
      const job = run.jobs[run.index];
      const here = Boolean(job) && core.videoUrlMatches(job, url);
      if (run.phase === "navigating" && here) {
        run.phase = "working";
        run.workStartAt = now();                                         // mốc của TRẦN CỨNG mỗi SP
        await save(run);
        armWatch(run);                                                   // canh trang im: content chết giữa chừng thì SP này lỗi sau WORK_WATCH_MS, không treo
        return { action: "work", index: run.index, shopId: run.shopId, job };
      }
      if (run.phase === "working" && job) {
        if (here) return { action: "work", index: run.index, shopId: run.shopId, job };          // tải lại đúng trang đó giữa việc: giao lại (bắt đầu lại SP này)
        // Tab của lượt (đúng tab) nạp một trang KHÔNG phải trang sửa của SP đang làm (đăng nhập, danh sách, trang lỗi, SP khác…) khi chưa bấm lưu: SP này không làm được nữa.
        let where = url;
        try { where = new URL(url).pathname; } catch (_) { /* giữ nguyên chuỗi */ }
        await recordResult(run, { index: run.index, status: "failed", reason: `trang bị chuyển đi giữa chừng (đang ở ${trim(String(where), 100)})` });
        return { action: "none", active: true };
      }
      // Đã bấm lưu (saving): trang bị chuyển đi là chuyện thường (lưu xong Shopee tự về danh sách) → kiểm lại video ở trang mới, bất kể URL.
      if (run.phase === "saving" && job) return { action: "verify", index: run.index, shopId: run.shopId, job, savedProductId: run.savedProductId };
      if ((run.phase === "returning" || run.phase === "syncing") && core.isVideoListUrl(url)) {
        if (run.phase === "returning") { run.phase = "syncing"; run.navAt = now(); await save(run); armWatch(run); }
        return { action: "sync" };
      }
      return { action: "none", active: true };
    }),

    /** Content báo giai đoạn: "saving" (sắp bấm / đã bấm lưu) kèm product_id trong response nếu có. */
    phase: ({ tabId, index, phase, savedProductId }) => serial(async () => {
      const run = await loadForTab(tabId);
      if (!owned(run, tabId, index) || (run.phase !== "working" && run.phase !== "saving")) return { ok: false };
      if (phase === "saving") { run.phase = "saving"; run.clicked = true; }
      const pid = posInt(savedProductId);
      if (pid !== null) run.savedProductId = pid;
      if (!(await touch(run))) return { ok: false };
      return { ok: true };
    }),

    /** Nhịp 10 giây của content khi đang làm một SP, kiểm lại video sau khi lưu, hoặc (sync:true) đồng bộ Hub cuối lượt (giữ khoá + đánh dấu còn sống). */
    beat: ({ tabId, index, sync, chain }) => serial(async () => {
      const run = await loadForTab(tabId);
      if (chain === true) {                                              // nghỉ / lập kế hoạch giữa hai đợt: content ở trang danh sách báo "còn sống" + giữ khoá (service worker có thể đã ngủ trong lúc nghỉ)
        if (!isActive(run) || run.tabId !== tabId || !inChainWait(run)) return { ok: false };
        return { ok: await touch(run) };
      }
      if (sync === true) {                                               // đồng bộ cuối lượt: không gắn với SP nào, chỉ cần đúng tab và đang returning / syncing
        if (!isActive(run) || run.tabId !== tabId || (run.phase !== "returning" && run.phase !== "syncing")) return { ok: false };
        return { ok: await touch(run) };
      }
      // ok:false = background không còn giao SP này cho trang (lượt đã kết thúc / mất khoá / SP đã bị ghi lỗi / chuyển giai đoạn) → content PHẢI dừng bước ngay.
      if (!owned(run, tabId, index) || !inWork(run)) return { ok: false };
      if (await handleStall(run)) return { ok: false };               // SP này vừa hết hạn (trần cứng / Dừng quá 3 phút / im): đã ghi lỗi → bước tự thoát
      return { ok: await touch(run) };
    }),

    /** Kết quả một SP từ content: status "attached" | "skipped" | "failed" | "unverified" (chỉ bản nháp). Chỉ nhận khi đang làm đúng SP đó (index khớp, phase working / saving) — tin cũ / trùng bị bỏ qua. */
    result: ({ tabId, index, status, reason, shopChanged, clicked, confirmedHasVideo = false }) => serial(async () => {
      const run = await loadForTab(tabId);
      if (!owned(run, tabId, index) || (run.phase !== "working" && run.phase !== "saving")) return { ok: true, ignored: true };
      if (status !== "attached" && status !== "skipped" && status !== "failed" && status !== "unverified") return { ok: false, error: "status lạ" };
      // "chưa xác minh" chỉ có nghĩa với BẢN NHÁP vừa bấm Hiển thị; SP đang bán (có path lưu đã biết) mà tới đây thì là lỗi thường.
      if (status === "unverified" && run.jobs[index]?.kind !== "draft") status = "failed";
      return recordResult(run, { index, status, reason, shopChanged: shopChanged === true, clicked: clicked === true, confirmedHasVideo: confirmedHasVideo === true });
    }),

    /** Content đã đồng bộ lại Hub xong (kết thúc lượt) → dựng báo cáo, nhả khoá. Trả báo cáo để content hiện luôn. */
    synced: ({ tabId, ok, text }) => serial(async () => {
      const run = await loadForTab(tabId);
      if (!isActive(run) || run.tabId !== tabId || (run.phase !== "returning" && run.phase !== "syncing")) return { ok: false };
      const { reportKey } = keysOf(run);
      const report = await endBatch(run, typeof text === "string" ? trim(text, 600) : (ok ? "Đã đồng bộ lại lên Hub." : "Chưa đồng bộ lên Hub."));
      if (!report) return { ok: true, report: null, continuing: true };      // lượt tự chạy: đợt này xong, đang nghỉ trước đợt kế
      report.delivered = true;
      await store.set(reportKey, report);
      return { ok: true, report: slimReport(report) };
    }),

    /** Bấm Dừng: tabOnly:true chỉ dừng đúng tabId; ngược lại dừng lượt đơn và mọi lượt đa tab đang chạy. */
    stop: (opts = {}) => serial(async () => {
      if (opts?.tabOnly === true && Number.isSafeInteger(opts.tabId)) {
        const tr = await loadTab(opts.tabId);
        if (isActive(tr)) return stopOne(tr);
        const sr = await loadSingle();
        if (isActive(sr) && sr.tabId === opts.tabId) return stopOne(sr);
        return { ok: false, text: "Không có lượt gắn video nào đang chạy." };
      }
      let firstReply = null;
      const sr = await loadSingle();
      if (isActive(sr)) firstReply = await stopOne(sr);
      const tabIds = await loadTabs();
      for (const tid of tabIds) {
        const tr = await loadTab(tid);
        if (isActive(tr)) {
          const r = await stopOne(tr);
          firstReply ??= r;
        } else {
          await removeActiveTab(tid);
        }
      }
      return firstReply ?? { ok: false, text: "Không có lượt gắn video nào đang chạy." };
    }),

    /** Trạng thái cho popup / nút nổi / app-drive. Lượt im quá hạn (xem handleStall) thì được xử lý ngay ở đây: không treo im. */
    status: (opts = {}) => serial(async () => {
      let single = await loadSingle();
      if (isActive(single) && await handleStall(single)) single = await loadSingle();

      if (Number.isSafeInteger(opts?.tabId)) {
        const tid = opts.tabId;
        if (isActive(single) && single.tabId === tid) return activeStatusOf(single);
        let tr = await loadTab(tid);
        if (isActive(tr) && await handleStall(tr)) tr = await loadTab(tid);
        if (isActive(tr)) return activeStatusOf(tr);
        const otherExtra = isActive(single) ? { otherSingle: activeStatusOf(single) } : {};
        const tabRep = await loadReportTab(tid);
        if (tabRep) return { active: false, report: slimReport(tabRep), ...otherExtra };
        const singleRep = await loadReportSingle();
        if (singleRep && singleRep.tabId === tid) return { active: false, report: slimReport(singleRep), ...otherExtra };
        return { active: false, report: null, ...otherExtra };
      }

      if (isActive(single)) return activeStatusOf(single);
      const tabIds = await loadTabs();
      for (const tid of tabIds) {
        let tr = await loadTab(tid);
        if (isActive(tr) && await handleStall(tr)) tr = await loadTab(tid);
        if (isActive(tr)) return activeStatusOf(tr);
        await removeActiveTab(tid);
      }
      return { active: false, report: slimReport(await loadReportSingle()) };
    }),

    /** Danh sách để chép: which = "errors" | "skipped" | "unverified" → mảng dòng "SKU<TAB>lý do". Đang chạy thì dựng từ trạng thái hiện tại, không thì từ báo cáo cuối. */
    labels: ({ which, tabId } = {}) => serial(async () => {
      if (Number.isSafeInteger(tabId)) {
        const tr = await loadTab(tabId);
        if (isActive(tr)) {
          const rep = core.buildVideoReport(reportInput(tr, (await store.get(tabSkippedKey(tabId))) ?? []), now());
          return { ok: true, lines: linesOf(rep, which) };
        }
        const sr = await loadSingle();
        if (isActive(sr) && sr.tabId === tabId) {
          const rep = core.buildVideoReport(reportInput(sr, (await store.get(SKIPPED_KEY)) ?? []), now());
          return { ok: true, lines: linesOf(rep, which) };
        }
        const tabRep = await loadReportTab(tabId);
        if (tabRep) return { ok: true, lines: linesOf(tabRep, which) };
        const singleRep = await loadReportSingle();
        if (singleRep && singleRep.tabId === tabId) return { ok: true, lines: linesOf(singleRep, which) };
        return { ok: false, lines: [], error: "chưa có báo cáo gắn video nào" };
      }
      const sr = await loadSingle();
      if (isActive(sr)) {
        const rep = core.buildVideoReport(reportInput(sr, (await store.get(SKIPPED_KEY)) ?? []), now());
        return { ok: true, lines: linesOf(rep, which) };
      }
      const tabIds = await loadTabs();
      for (const tid of tabIds) {
        const tr = await loadTab(tid);
        if (isActive(tr)) {
          const rep = core.buildVideoReport(reportInput(tr, (await store.get(tabSkippedKey(tid))) ?? []), now());
          return { ok: true, lines: linesOf(rep, which) };
        }
      }
      const rep = await loadReportSingle();
      if (!rep) return { ok: false, lines: [], error: "chưa có báo cáo gắn video nào" };
      return { ok: true, lines: linesOf(rep, which) };
    }),

    /** Dọn dẹp trước khi chạy đồng bộ cuối shop: huỷ timer điều hướng trễ còn treo của tab này và kết thúc mọi lượt đã nhận lệnh dừng (`stop: true`) để nhả khoá attachVideo ngay. */
    prepareForSync: ({ tabId } = {}) => serial(async () => {
      if (Number.isSafeInteger(tabId)) {
        clearNav(tabId);
        const t = timersBySlot.get(`tab:${tabId}`);
        if (t && t.nav !== null) { clearTimer(t.nav); t.nav = null; }
      }
      const single = await loadSingle();
      if (isActive(single) && single.stop === true) {
        await interrupt(single, "đã dừng để đồng bộ cuối shop");
      }
      const seen = new Set();
      const candidates = [...(Number.isSafeInteger(tabId) ? [tabId] : []), ...(await loadTabs())];
      for (const tid of candidates) {
        if (!Number.isSafeInteger(tid) || seen.has(tid)) continue;
        seen.add(tid);
        const tr = await loadTab(tid);
        if (!isActive(tr)) {
          await removeActiveTab(tid);
          continue;
        }
        if (tr.stop === true) {
          await interrupt(tr, "đã dừng để đồng bộ cuối shop");
        }
      }
      return { ok: true };
    }),

    /** Tab đóng: lượt của tab đó kết thúc (lần sau đọc lại từ đầu; SP đã có video tự bị bỏ qua nhờ get_product_info) và dọn sạch dữ liệu tạm theo tabId của chế độ đa tab. */
    tabClosed: (tabId) => serial(async () => {
      const tr = await loadTab(tabId);
      if (owned(tr, tabId)) await interrupt(tr, "tab Seller Centre đã bị đóng giữa lượt");
      const sr = await loadSingle();
      if (owned(sr, tabId)) await interrupt(sr, "tab Seller Centre đã bị đóng giữa lượt");
      if (Number.isSafeInteger(tabId)) {
        clearNav(tabId);
        await removeActiveTab(tabId);
        try { await store.set(tabReportKey(tabId), null); } catch (_) { /* bỏ qua */ }
        try { await store.set(tabSkippedKey(tabId), null); } catch (_) { /* bỏ qua */ }
      }
    }),

    /** Gia hạn khoá theo nhịp của background (setInterval 10 giây khi service worker còn sống). CHỈ gia hạn khoá — không làm mới mốc "có hoạt động" (xem touch). Đang working / saving mà trang
     * đã im quá WORK_WATCH_MS thì xử lý luôn (lưới an toàn khi hẹn giờ canh không còn). */
    heartbeat: () => serial(async () => {
      const checkOne = async (run) => {
        if (!isActive(run)) return;
        if (!(await touch(run, false))) return;
        if (inWork(run)) { const why = workExpiry(run); if (why) await workStalled(run, why); }
      };
      await checkOne(await loadSingle());
      const tabIds = await loadTabs();
      for (const tid of tabIds) {
        const tr = await loadTab(tid);
        if (!isActive(tr)) { await removeActiveTab(tid); continue; }
        await checkOne(tr);
      }
    }),

    /** Service worker vừa dậy: đọc tiếp lượt đang dở — nghỉ giữa hai SP thì tiếp tục sang SP kế; đang chờ trang thì canh lại; im quá lâu thì SP đang làm lỗi / kết thúc "bị ngắt". */
    resume: () => serial(async () => {
      const resumeOne = async (run) => {
        if (!isActive(run)) return;
        if (await handleStall(run)) return;
        if (run.phase === "pausing" || run.phase === "batchPause") scheduleAdvance(run, (run.nextAt ?? now()) - now());
        else armWatch(run);
      };
      await resumeOne(await loadSingle());
      const tabIds = await loadTabs();
      for (const tid of tabIds) {
        const tr = await loadTab(tid);
        if (!isActive(tr)) { await removeActiveTab(tid); continue; }
        await resumeOne(tr);
      }
    }),

    /** Thông tin file của việc `index` (tải từ app nếu chưa có): { ok, bytes, chunks }. */
    fileInfo: ({ tabId, index }) => fileOf({ tabId, index }).then((r) => (r.ok ? { ok: true, bytes: r.bytes.length, chunks: core.chunkCount(r.bytes.length) } : { ok: false, reason: r.reason })),
    /** Mẩu thứ `n` (≤ 1 MB) của file việc `index`, dạng base64. */
    fileChunk: ({ tabId, index, n }) => fileOf({ tabId, index }).then((r) => {
      if (!r.ok) return { ok: false, reason: r.reason };
      const size = core.VIDEO.chunkBytes;
      if (!Number.isInteger(n) || n < 0 || n >= core.chunkCount(r.bytes.length)) return { ok: false, reason: "mẩu ngoài phạm vi" };
      return { ok: true, data: core.bytesToBase64(r.bytes.subarray(n * size, (n + 1) * size)) };
    }),
  };

  /** Bytes video của việc `index` — CHỈ cho tab đang có lượt và đúng SP đang làm; tải từ app NGOÀI mutex (file lớn không được chặn Dừng / nhịp sống). */
  const fileOf = async ({ tabId, index }) => {
    const snap = await serial(async () => {
      const run = await loadForTab(tabId);
      if (!owned(run, tabId, index) || (run.phase !== "working" && run.phase !== "saving")) return null;
      return { runId: run.id, key: `${run.id}:${index}`, shopId: run.shopId, job: run.jobs[index] };
    });
    if (!snap) return { ok: false, reason: "không có lượt gắn video cho trang này" };
    let p = fileLoads.get(snap.key);
    if (!p) {
      p = (async () => {
        const r = await app.file(snap.shopId, snap.job.itemIdGoc, snap.job.productId);
        if (!r.ok) return { ok: false, reason: r.reason };
        if (r.bytes.length !== snap.job.bytes) return { ok: false, reason: `app trả ${r.bytes.length} byte, kế hoạch ${snap.job.bytes} byte` };
        return { ok: true, bytes: r.bytes };
      })();
      clearRunFiles(snap.runId);
      fileLoads.set(snap.key, p);
      p.then((r) => { if (!r.ok && fileLoads.get(snap.key) === p) fileLoads.delete(snap.key); });   // lỗi thì lần sau tải lại
    }
    return p;
  };

  return api;
}
