// Service worker của Shopee Seller Sync: đọc cookie Seller Centre cho content script (chrome.cookies chỉ có ở đây), gửi ảnh chụp lên Hub
// (content script không gọi được Hub khác origin), kiểm kết nối Hub, nhớ kết quả lần đồng bộ gần nhất cho popup.
// Cookie chỉ đi về content script để gọi CHÍNH Shopee — không bao giờ gửi lên Hub.
import { pushSnapshot, testHub } from "./hub-client.js";
import { createLockManager, memoryStore } from "./lock.js";

const SETTINGS_KEY = "hubSettings";
const LAST_KEY = "lastSync";
const SELLER_URL = "https://banhang.shopee.vn/";

// Khoá chung giữa các tab (xoá / đồng bộ): lưu trong chrome.storage.session để sống sót khi service worker bị tạm dừng.
const LOCK_KEY = "seller-sync-lock";
const lockStore = chrome.storage?.session
  ? { get: async () => (await chrome.storage.session.get(LOCK_KEY))[LOCK_KEY] ?? null, set: async (v) => (v === null ? chrome.storage.session.remove(LOCK_KEY) : chrome.storage.session.set({ [LOCK_KEY]: v })) }
  : memoryStore();
const lock = createLockManager(lockStore);
chrome.tabs.onRemoved.addListener((tabId) => { lock.releaseOwner(tabId).catch(() => {}); });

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
      const r = await pushSnapshot(await hubSettings(), msg.snapshot);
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
