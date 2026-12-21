// Service worker của Shopee Seller Sync: đọc cookie Seller Centre cho content script (chrome.cookies chỉ có ở đây), gửi ảnh chụp lên Hub
// (content script không gọi được Hub khác origin), kiểm kết nối Hub, nhớ kết quả lần đồng bộ gần nhất cho popup.
// Cookie chỉ đi về content script để gọi CHÍNH Shopee — không bao giờ gửi lên Hub.
import { pushSnapshot, testHub, getDeletePending, getDeleteCurrent, getDeleteUnconfirmed, reportDeleteResult, claimDeleteRequest, createResultQueue, PENDING_RESULTS_KEY } from "./hub-client.js";
import { createLockManager, memoryStore, HEARTBEAT_MS } from "./lock.js";
import { postVideoPlan, fetchVideoFile, getVideoKnown, postVideoKnown, APP_SETTINGS_KEY } from "./video-client.js";
import { createVideoRunner, ALARM_NAME as VIDEO_ALARM } from "./video-run.js";
import { createAppConfig, APP_CONFIG_FILE, appConfigPermissionPattern, missingHostPermissionReason } from "./app-config.js";

const SETTINGS_KEY = "hubSettings";
const LAST_KEY = "lastSync";
const SELLER_URL = "https://banhang.shopee.vn/";

// Khoá chung giữa các tab (xoá / hiển thị bản nháp / đồng bộ; `kind` do content script đặt): lưu trong chrome.storage.session để sống sót khi service worker bị tạm dừng.
const LOCK_KEY = "seller-sync-lock";
const lockStore = chrome.storage?.session
  ? { get: async () => (await chrome.storage.session.get(LOCK_KEY))[LOCK_KEY] ?? null, set: async (v) => (v === null ? chrome.storage.session.remove(LOCK_KEY) : chrome.storage.session.set({ [LOCK_KEY]: v })) }
  : memoryStore();
const lock = createLockManager(lockStore);
chrome.tabs.onRemoved.addListener((tabId) => { lock.releaseOwner(tabId).catch(() => {}); });

// Lượt "Gắn video" (GĐ11b): đi qua NHIỀU lần chuyển trang của một tab nên do background giữ (video-run.js) — trạng thái lượt trong chrome.storage.session (sống sót khi service worker bị tắt),
// khoá chung do background giữ và tự gia hạn suốt lượt. Gọi app Shopee Upload (127.0.0.1) cũng ở đây (content script không gọi được: CORS / quyền mạng cục bộ).
const sessionKv = chrome.storage?.session
  ? {
    get: async (k) => (await chrome.storage.session.get(k))[k] ?? null,
    set: async (k, v) => (v === null ? chrome.storage.session.remove(k) : chrome.storage.session.set({ [k]: v })),
  }
  : (() => { const m = new Map(); return { get: async (k) => m.get(k) ?? null, set: async (k, v) => { if (v === null) m.delete(k); else m.set(k, v); } }; })();
const appSettings = async () => (await chrome.storage.local.get(APP_SETTINGS_KEY))[APP_SETTINGS_KEY] || {};
// Kho nhớ id SP đã có video theo shop: gộp chrome.storage.local + kho bền cục bộ của app (GET/POST /api/video/known) để sống sót khi đổi profile / thư mục extension.
const localKnown = globalThis.__shopeeSellerSyncCore.makeVideoKnown({
  get: async (k) => (await chrome.storage.local.get(k))[k],
  set: async (k, v) => chrome.storage.local.set({ [k]: v }),
});
let knownChain = Promise.resolve();
const serialKnown = (fn) => {
  const p = knownChain.then(fn, fn);
  knownChain = p.catch(() => {});
  return p;
};
const sharedKnown = {
  get: (shopId) => serialKnown(async () => {
    const loc = await localKnown.get(shopId);
    if (!Number.isSafeInteger(shopId) || shopId <= 0) return loc;
    try {
      const rem = await getVideoKnown(await hubSettings(), await appSettings(), shopId);
      if (rem.ok && rem.ids.length > 0) {
        await localKnown.add(shopId, rem.ids);
        for (const id of rem.ids) loc.add(id);
      }
    } catch (_) { /* app cũ / mất kết nối: vẫn dùng bộ nhớ cục bộ */ }
    return loc;
  }),
  add: (shopId, ids) => serialKnown(async () => {
    if (!Number.isSafeInteger(shopId) || shopId <= 0) return;
    const clean = ids ? [...ids].filter((x) => Number.isSafeInteger(x) && x > 0) : [];
    if (clean.length === 0) return;
    await localKnown.add(shopId, clean);
    try { await postVideoKnown(await hubSettings(), await appSettings(), shopId, clean); } catch (_) { /* bỏ qua */ }
  }),
};
const videoRunner = createVideoRunner({
  store: sessionKv, lock,
  app: { file: async (shopId, itemId, productId) => fetchVideoFile(await hubSettings(), await appSettings(), shopId, itemId, { productId }) },
  navigate: (tabId, url) => chrome.tabs.update(tabId, { url }),
  // SP gắn video xong → nhớ id theo shop cả cục bộ lẫn kho bền của app (cùng khoá videoKnown:<shopId>).
  known: sharedKnown,
  // Báo thức đánh thức service worker khi nghỉ 10–20 giây giữa hai SP (timer mất nếu service worker bị tắt giữa chừng) — xem ALARM_NAME ở video-run.js.
  alarms: chrome.alarms ? { set: (name, when) => chrome.alarms.create(name, { when }), clear: (name) => chrome.alarms.clear(name) } : null,
  log: (line) => console.log("[seller-sync]", line),
});
chrome.alarms?.onAlarm.addListener((a) => { if (a?.name === VIDEO_ALARM) videoRunner.resume().catch(() => {}); });
chrome.tabs.onRemoved.addListener((tabId) => { videoRunner.tabClosed(tabId).catch(() => {}); });
// Service worker vừa dậy: đọc tiếp lượt đang dở (hoặc kết thúc "bị ngắt" nếu đã im quá lâu). Nhịp 10 giây gia hạn khoá khi service worker còn sống (khi nó ngủ, nhịp do tin của content script).
videoRunner.resume().catch(() => {});
setInterval(() => { videoRunner.heartbeat().catch(() => {}); }, HEARTBEAT_MS)?.unref?.();

// Kết quả xoá SP đang bán (GĐ15 đợt 2) chưa báo được Hub: giữ ở chrome.storage.local, gửi lại ở lần hỏi yêu cầu xoá / đồng bộ sau.
const resultQueue = createResultQueue({
  get: async () => (await chrome.storage.local.get(PENDING_RESULTS_KEY))[PENDING_RESULTS_KEY],
  set: async (v) => chrome.storage.local.set({ [PENDING_RESULTS_KEY]: v }),
});
const fromSeller = (sender) => Boolean(sender?.tab?.url?.startsWith(SELLER_URL));

// Tên bên thực thi gửi Hub khi giữ chỗ / báo kết quả xoá: `seller-sync:<mã ngẫu nhiên>` sinh MỘT lần và nhớ ở chrome.storage.local (bền qua lần service worker tắt/bật — kết quả nằm trong hàng đợi vẫn đúng tên).
const EXECUTOR_KEY = "executorId";
const executorName = async () => {
  try {
    const v = (await chrome.storage.local.get(EXECUTOR_KEY))[EXECUTOR_KEY];
    if (typeof v === "string" && /^seller-sync:[0-9a-f]{8,32}$/.test(v)) return v;
    const id = `seller-sync:${globalThis.crypto.randomUUID().replace(/-/g, "").slice(0, 16)}`;
    await chrome.storage.local.set({ [EXECUTOR_KEY]: id });
    return id;
  } catch (_) { return `seller-sync:${globalThis.crypto.randomUUID().replace(/-/g, "").slice(0, 16)}`; }
};

// MỌI chỗ cần cấu hình Hub đều đi qua hàm này: cấu hình người dùng tự nhập (storage) thắng; không có thì lấy cấu hình do app check đơn cấp (app-config.json) — xem app-config.js.
const appConfig = createAppConfig({
  readStored: async () => (await chrome.storage.local.get(SETTINGS_KEY))[SETTINGS_KEY],
  readAppFile: async () => { const r = await fetch(chrome.runtime.getURL(APP_CONFIG_FILE)); return r.ok ? r.text() : null; },
  log: (line) => console.warn("[seller-sync]", line),
});
const hubSettings = appConfig.hubSettings;

const cookie = async (name) => {
  try { return (await chrome.cookies.get({ url: SELLER_URL, name }))?.value || null; } catch (_) { return null; }
};

const ENSURE_VISIBLE_HOLD_MS = 1_200;
let ensureVisibleChain = Promise.resolve();

const handle = async (msg, sender) => {
  switch (msg?.type) {
    case "SELLER_SYNC_COOKIES":
      return { cds: await cookie("SPC_CDS"), shopUserId: await cookie("SPC_U") };
    case "SELLER_SYNC_PUSH": {
      // Chỉ nhận từ content script trên Seller Centre.
      if (!sender?.tab?.url?.startsWith(SELLER_URL)) return { kind: "bad", reason: "Không phải trang Seller Centre." };
      const cfg = await hubSettings();
      const r = await pushSnapshot(cfg, msg.snapshot);
      if (r.kind === "ok") await resultQueue.flush(cfg).catch(() => {});   // Hub đang nhận được → gửi nốt các kết quả xoá còn nằm trong hàng đợi
      const s = msg.snapshot || {};
      await chrome.storage.local.set({
        [LAST_KEY]: {
          at: Date.now(), ok: r.kind === "ok", shopId: s.shopId ?? null, shopName: s.shopName ?? null, stats: s.stats ?? null,
          durationMs: s.finishedAt && s.startedAt ? s.finishedAt - s.startedAt : null,
          gone: r.response?.gone ?? null, counts: r.response?.counts ?? null, reason: r.kind === "ok" ? null : r.reason,
        },
      });
      return r;
    }
    case "SELLER_SYNC_FAILED":
      await chrome.storage.local.set({ [LAST_KEY]: { at: Date.now(), ok: false, reason: String(msg.error || "lỗi") } });
      return { ok: true };
    case "SELLER_DEL_REQ_PENDING": {
      // Hỏi Hub yêu cầu xoá SP đang bán của shop (chỉ từ content script trên Seller Centre). Gửi nốt kết quả cũ trong hàng đợi TRƯỚC, để Hub đã gỡ các SP đó khỏi yêu cầu.
      if (!fromSeller(sender)) return { ok: false, reason: "Không phải trang Seller Centre." };
      if (!Number.isSafeInteger(msg.shopId) || msg.shopId <= 0) return { ok: false, reason: "Thiếu shop_id." };
      const cfg = await hubSettings();
      await resultQueue.flush(cfg).catch(() => {});
      const r = await getDeletePending(cfg, msg.shopId);
      const queuedResults = await resultQueue.count();
      if (r.kind === "ok") return { ok: true, pending: r.pending, queuedResults };
      if (r.kind === "none") return { ok: true, none: true, queuedResults };
      return { ok: false, kind: r.kind, error: r.error ?? null, reason: r.reason, warnings: r.warnings ?? null, queuedResults };
    }
    case "SELLER_DEL_REQ_CURRENT": {
      // Trước MỖI lô xoá: trạng thái yêu cầu xoá mới nhất của shop trên Hub (không lọc lại, không gửi hàng đợi — gọi dày, phải rẻ).
      if (!fromSeller(sender)) return { ok: false, reason: "Không phải trang Seller Centre." };
      if (!Number.isSafeInteger(msg.shopId) || msg.shopId <= 0) return { ok: false, reason: "Thiếu shop_id." };
      const r = await getDeleteCurrent(await hubSettings(), msg.shopId);
      if (r.kind === "ok") return { ok: true, current: r.current };
      if (r.kind === "none") return { ok: true, none: true };
      return { ok: false, kind: r.kind, error: r.error ?? null, reason: r.reason };
    }
    case "SELLER_DEL_REQ_UNCONFIRMED": {
      // Lần xoá trước đã gửi POST nhưng chưa xác nhận được: Hub trả danh sách id đã gửi. Gửi nốt kết quả cũ trong hàng đợi TRƯỚC (có thể chính nó là cái cần).
      if (!fromSeller(sender)) return { ok: false, reason: "Không phải trang Seller Centre." };
      if (!Number.isSafeInteger(msg.shopId) || msg.shopId <= 0) return { ok: false, reason: "Thiếu shop_id." };
      const cfg = await hubSettings();
      await resultQueue.flush(cfg).catch(() => {});
      const r = await getDeleteUnconfirmed(cfg, msg.shopId);
      const queuedResults = await resultQueue.count();
      if (r.kind === "ok") return { ok: true, unconfirmed: r.unconfirmed, queuedResults };
      if (r.kind === "none") return { ok: true, none: true, queuedResults };
      return { ok: false, kind: r.kind, error: r.error ?? null, reason: r.reason, queuedResults };
    }
    case "SELLER_DEL_REQ_CLAIM": {
      // Giữ chỗ (hoặc gia hạn) yêu cầu xoá trước khi xoá / trước mỗi lô: bên khác (app check đơn) đang giữ ⇒ { ok:false, claimed:true } — content KHÔNG xoá.
      if (!fromSeller(sender)) return { ok: false, reason: "Không phải trang Seller Centre." };
      if (!Number.isSafeInteger(msg.shopId) || msg.shopId <= 0 || !Number.isSafeInteger(msg.requestId) || msg.requestId <= 0) return { ok: false, reason: "Thiếu shop_id / requestId." };
      const r = await claimDeleteRequest(await hubSettings(), msg.shopId, msg.requestId, await executorName());
      if (r.kind === "ok") return { ok: true, claim: r.claim };
      return { ok: false, claimed: r.kind === "claimed", kind: r.kind, error: r.error ?? null, reason: r.reason };
    }
    case "SELLER_DEL_REQ_RESULT": {
      // Báo kết quả xoá SP đang bán: thử lại 3 lần (2 s, 5 s); vẫn lỗi tạm thì xếp hàng đợi (queued:true) — content báo rõ cho user.
      if (!fromSeller(sender)) return { ok: false, queued: false, reason: "Không phải trang Seller Centre." };
      try {
        return await reportDeleteResult(await hubSettings(), resultQueue, { ...msg, executor: await executorName() });
      } catch (e) {
        return { ok: false, queued: false, reason: `tin báo kết quả sai dạng: ${e?.message || e}` };
      }
    }
    case "SELLER_LOCK_ACQUIRE": {
      if (!sender?.tab?.url?.startsWith(SELLER_URL)) return { ok: false, error: "không phải trang Seller Centre" };
      const r = await lock.acquire({ owner: sender.tab.id, kind: String(msg.kind || "") });
      return r.ok ? r : { ...r, holder: { ...r.holder, sameTab: r.holder.owner === sender.tab.id } };    // sameTab: chỉ xảy ra với lượt gắn video của chính tab này
    }
    case "SELLER_LOCK_HEARTBEAT": return { ok: await lock.heartbeat(String(msg.token || "")) };
    case "SELLER_LOCK_RELEASE": return { ok: await lock.release(String(msg.token || "")) };
    case "SELLER_VIDEO_PLAN": {
      // Hỏi app Shopee Upload (cục bộ) kế hoạch video cho các SP đã đọc trên Seller Centre. Token = token Hub; cổng = Cài đặt.
      if (!fromSeller(sender)) return { ok: false, reason: "Không phải trang Seller Centre." };
      if (!Number.isSafeInteger(msg.shopId) || msg.shopId <= 0 || !Array.isArray(msg.items)) return { ok: false, reason: "Thiếu shop_id / danh sách SP." };
      const r = await postVideoPlan(await hubSettings(), await appSettings(), msg.shopId, msg.items);
      return r.ok ? { ok: true, items: r.items } : { ok: false, kind: r.kind, reason: r.reason };
    }
    case "SELLER_VIDEO_START":
      if (!fromSeller(sender)) return { ok: false, error: "Không phải trang Seller Centre." };
      return videoRunner.start({ tabId: sender.tab.id, plan: msg.plan, autoContinue: msg.autoContinue === true, includeIds: Array.isArray(msg.includeIds) ? msg.includeIds : null, skipSync: msg.skipSync === true, multiTab: msg.multiTab === true });
    case "SELLER_VIDEO_NEXT_PLAN":
      // Lượt tự chạy: kế hoạch đợt kế do content (trang danh sách) lập sau khi nghỉ giữa hai đợt; background tự chạy đợt kế hoặc kết thúc (không có bước xác nhận).
      if (!fromSeller(sender)) return { ok: false };
      return videoRunner.nextBatch({ tabId: sender.tab.id, plan: msg.plan, error: msg.error });
    case "SELLER_VIDEO_HELLO":
      if (!fromSeller(sender)) return { action: "none" };
      return videoRunner.hello({ tabId: sender.tab.id, url: sender.tab.url });
    case "SELLER_VIDEO_PHASE":
      if (!fromSeller(sender)) return { ok: false };
      return videoRunner.phase({ tabId: sender.tab.id, index: msg.index, phase: msg.phase, savedProductId: msg.savedProductId });
    case "SELLER_VIDEO_BEAT":
      if (!fromSeller(sender)) return { ok: false };
      return videoRunner.beat({ tabId: sender.tab.id, index: msg.index, sync: msg.sync, chain: msg.chain });
    case "SELLER_VIDEO_RESULT":
      if (!fromSeller(sender)) return { ok: false };
      return videoRunner.result({ tabId: sender.tab.id, index: msg.index, status: msg.status, reason: msg.reason, shopChanged: msg.shopChanged, clicked: msg.clicked, confirmedHasVideo: msg.confirmedHasVideo === true });
    case "SELLER_VIDEO_SYNCED":
      if (!fromSeller(sender)) return { ok: false };
      return videoRunner.synced({ tabId: sender.tab.id, ok: msg.ok === true, text: msg.text });
    case "SELLER_VIDEO_FILE_INFO":
      if (!fromSeller(sender)) return { ok: false, reason: "Không phải trang Seller Centre." };
      return videoRunner.fileInfo({ tabId: sender.tab.id, index: msg.index });
    case "SELLER_VIDEO_FILE_CHUNK":
      if (!fromSeller(sender)) return { ok: false, reason: "Không phải trang Seller Centre." };
      return videoRunner.fileChunk({ tabId: sender.tab.id, index: msg.index, n: msg.n });
    case "SELLER_VIDEO_STOP":
      if (!fromSeller(sender)) return { ok: false, text: "Không phải trang Seller Centre." };
      return videoRunner.stop({ tabId: sender.tab?.id, tabOnly: msg.tabOnly === true });
    case "SELLER_VIDEO_GET":
      if (!fromSeller(sender)) return { active: false, report: null };
      return videoRunner.status({ tabId: sender.tab?.id });
    case "SELLER_VIDEO_LABELS":
      if (!fromSeller(sender)) return { ok: false, lines: [] };
      return videoRunner.labels({ which: msg.which === "errors" || msg.which === "unverified" ? msg.which : "skipped", tabId: sender.tab?.id });
    case "SELLER_VIDEO_ENSURE_VISIBLE": {
      if (!fromSeller(sender) || !Number.isSafeInteger(sender?.tab?.id)) return { ok: false };
      if (sender.tab.active === false && chrome.tabs?.update) {
        const tabId = sender.tab.id;
        return new Promise((resolve) => {
          ensureVisibleChain = ensureVisibleChain
            .catch(() => {})
            .then(async () => {
              try {
                await chrome.tabs.update(tabId, { active: true });
                resolve({ ok: true, promoted: true });
              } catch (_) {
                resolve({ ok: true, promoted: false });
                return;
              }
              await new Promise((r) => {
                const h = setTimeout(r, ENSURE_VISIBLE_HOLD_MS);
                h?.unref?.();
              });
            });
        });
      }
      return { ok: true, promoted: false };
    }
    case "SELLER_VIDEO_PREPARE_SYNC": {
      if (!fromSeller(sender)) return { ok: false };
      await videoRunner.prepareForSync({ tabId: sender?.tab?.id }).catch(() => {});
      if (typeof chrome.tabs?.get === "function" && typeof lock.holders === "function") {
        const held = await lock.holders().catch(() => []);
        for (const h of held) {
          if (h?.kind !== "attachVideo" || !Number.isSafeInteger(h.owner)) continue;
          let aliveTab = false;
          try { aliveTab = Boolean(await chrome.tabs.get(h.owner)); } catch (_) { aliveTab = false; }
          if (!aliveTab) {
            await videoRunner.tabClosed(h.owner).catch(() => {});
            await lock.releaseOwner(h.owner).catch(() => {});
          }
        }
      }
      return { ok: true };
    }
    case "SELLER_VIDEO_KNOWN_GET":
      if (!fromSeller(sender) || !Number.isSafeInteger(msg.shopId) || msg.shopId <= 0) return { ok: false, ids: [] };
      return { ok: true, ids: [...(await sharedKnown.get(msg.shopId))] };
    case "SELLER_VIDEO_KNOWN_ADD":
      if (!fromSeller(sender) || !Number.isSafeInteger(msg.shopId) || msg.shopId <= 0 || !Array.isArray(msg.ids)) return { ok: false };
      await sharedKnown.add(msg.shopId, msg.ids);
      return { ok: true };
    // Chế độ im lặng do app check đơn bật (app-config.json): content script không đọc được file trong gói extension nên hỏi ở đây. Chỉ đọc file cục bộ — không gọi mạng.
    case "SELLER_APP_MODE":
      {
        const quiet = await appConfig.isQuiet();
        const deleteCheck = await appConfig.isDeleteCheck();           // chỉ cửa sổ xem: được tự hỏi Hub yêu cầu xoá khi vào shop (xem content.js autoDeleteCheckAllowed)
        let queued = null;                                           // queued: kết quả xoá chưa báo được Hub còn trong hàng đợi (storage cục bộ). Đếm lỗi KHÔNG được làm hỏng câu trả lời chế độ.
        try { queued = await resultQueue.count(); } catch (_) { /* giữ null */ }
        const appDriveKey = quiet && deleteCheck ? await appConfig.appDriveKey() : null;   // khoá "Quản lý SP" (app Suite điều khiển qua window.postMessage) — CHỈ cửa sổ xem của app có; nơi khác null
        const deleteDrafts = appDriveKey ? await appConfig.isDeleteDrafts() : false;      // cờ "cửa sổ này mở RIÊNG cho lượt Xoá bản nháp" — thiếu ⇒ app-drive.js từ chối deleteDraftsStart
        const deleteLive = appDriveKey ? await appConfig.isDeleteLive() : false;          // cờ RIÊNG "cửa sổ này mở cho lượt Xoá SP đang bán theo yêu cầu" — thiếu ⇒ app-drive.js từ chối deleteLiveStart
        return { quiet, queued, deleteCheck, appDriveKey, deleteDrafts, deleteLive };
      }
    // Popup / trang Cài đặt: cấu hình Hub đang dùng có phải do app cấp không (không có token).
    case "HUB_INFO":
      return appConfig.info();
    case "HUB_TEST": {
      const cfg = await hubSettings();
      // Cấu hình do app cấp mà URL ngoài quyền host của manifest: nói thẳng, đừng để fetch rớt thành "lỗi mạng" mơ hồ.
      const pattern = appConfigPermissionPattern(cfg);
      if (pattern && !(await chrome.permissions.contains({ origins: [pattern] }).catch(() => true))) return { kind: "bad", reason: missingHostPermissionReason(cfg) };
      return testHub(cfg);
    }
    case "OPEN_OPTIONS":
      await chrome.runtime.openOptionsPage();
      return { ok: true };
    default:
      return { kind: "bad", reason: "lệnh lạ" };
  }
};

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  handle(msg, sender).then(sendResponse, (e) => sendResponse({ kind: "bad", reason: e?.message || String(e) }));
  return true;
});
