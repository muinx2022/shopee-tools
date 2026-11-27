// Service worker của Shopee Seller Sync: đọc cookie Seller Centre cho content script (chrome.cookies chỉ có ở đây), gửi ảnh chụp lên Hub
// (content script không gọi được Hub khác origin), kiểm kết nối Hub, nhớ kết quả lần đồng bộ gần nhất cho popup.
// Cookie chỉ đi về content script để gọi CHÍNH Shopee — không bao giờ gửi lên Hub.
import { pushSnapshot, testHub, getDeletePending, getDeleteCurrent, getDeleteUnconfirmed, reportDeleteResult, createResultQueue, PENDING_RESULTS_KEY } from "./hub-client.js";
import { createLockManager, memoryStore } from "./lock.js";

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

// Kết quả xoá SP đang bán (GĐ15 đợt 2) chưa báo được Hub: giữ ở chrome.storage.local, gửi lại ở lần hỏi yêu cầu xoá / đồng bộ sau.
const resultQueue = createResultQueue({
  get: async () => (await chrome.storage.local.get(PENDING_RESULTS_KEY))[PENDING_RESULTS_KEY],
  set: async (v) => chrome.storage.local.set({ [PENDING_RESULTS_KEY]: v }),
});
const fromSeller = (sender) => Boolean(sender?.tab?.url?.startsWith(SELLER_URL));

const hubSettings = async () => (await chrome.storage.local.get(SETTINGS_KEY))[SETTINGS_KEY] || {};

const cookie = async (name) => {
  try { return (await chrome.cookies.get({ url: SELLER_URL, name }))?.value || null; } catch (_) { return null; }
};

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
    case "SELLER_DEL_REQ_RESULT": {
      // Báo kết quả xoá SP đang bán: thử lại 3 lần (2 s, 5 s); vẫn lỗi tạm thì xếp hàng đợi (queued:true) — content báo rõ cho user.
      if (!fromSeller(sender)) return { ok: false, queued: false, reason: "Không phải trang Seller Centre." };
      try {
        return await reportDeleteResult(await hubSettings(), resultQueue, msg);
      } catch (e) {
        return { ok: false, queued: false, reason: `tin báo kết quả sai dạng: ${e?.message || e}` };
      }
    }
    case "SELLER_LOCK_ACQUIRE": {
      if (!sender?.tab?.url?.startsWith(SELLER_URL)) return { ok: false, error: "không phải trang Seller Centre" };
      return lock.acquire({ owner: sender.tab.id, kind: String(msg.kind || "") });
    }
    case "SELLER_LOCK_HEARTBEAT": return { ok: await lock.heartbeat(String(msg.token || "")) };
    case "SELLER_LOCK_RELEASE": return { ok: await lock.release(String(msg.token || "")) };
    case "HUB_TEST":
      return testHub(await hubSettings());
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
