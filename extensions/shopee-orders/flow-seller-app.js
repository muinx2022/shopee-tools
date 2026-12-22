// "Tự động Product Man" — app nhờ extension Product Man (shopee-seller-sync) trong CỬA SỔ XEM chạy Đồng bộ SP / Gắn video / Xoá bản nháp cho shop đang mở (plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md, plans/2026-12-10-auto-product-man-ribbon.md).
//
// Extension này KHÔNG tự làm việc SP: nó chỉ là cái ống. Với mỗi lệnh `sellerApp` nó tiêm (world ISOLATED, mỗi lần một lệnh) một hàm vào tab shop, hàm đó bắn `window.postMessage({__ssApp:true, id, khoa, cmd})`
// và chờ `{__ssAppReply:true, id, …}` do content script của Product Man (app-drive.js) trả. DOM/`window` của trang dùng chung giữa hai world ISOLATED nên hai content script nghe được tin của nhau.
// `khoa` = `appDriveKey` do C# sinh mỗi lần mở cửa sổ xem và ghi vào app-config.json của bản chép Product Man (chỉ làn Xem) — không có khoá khớp thì Product Man im lặng.
//
// Lệnh: {action:"sellerApp", token, viec:"sync"|"video"|"deleteDrafts"|"deleteLive", khoa, shopId?}  — chạy cho tab shop HIỆN TẠI (orderTabIdStrict), không bao giờ mở tab.
//       {action:"sellerAppStop", token, viec?, khoa?}                    — huỷ: gửi `videoStop` (nếu là video) và dừng hỏi; KHÔNG trả lời gì.
// Các bước của `sellerApp`: ping (thử lại tới HAN.choPingMs chờ content Product Man nạp) → `syncStart` | `videoStart` | `deleteDraftsStart` | `deleteLiveStart` (trả NGAY, việc dài chạy nền trong trang) → hỏi `…Status` mỗi HAN.nhipHoiMs (mỗi lần MỘT
// executeScript mới: tab có thể đang chuyển trang — gắn video chuyển trang liên tục; không trả lời = tạm thời, im quá HAN.imLangToiDaMs liền ⇒ kết thúc lỗi).
//
// Gói gửi về C# (đều kèm `token`, đúng khuôn các gói pageData khác):
//   {action:"pageData", kind:"sellerAppTienDo",  token, data:{text}}                                    (chỉ khi chữ đổi, hoặc mỗi HAN.nhipSongMs làm nhịp sống)
//   {action:"pageData", kind:"sellerAppKetQua", token, data:{ok, viec, tomTat, loai?}}                  (ĐÚNG MỘT gói; loai ∈ no-app | hub | no-ext | rate-limit | login | captcha | other khi ok=false)
// ⚠ KHÔNG BAO GIỜ gửi `{action:"error"}` (gói `error` fault chặng đang chờ phía C# — xem flow-product-sync.js): mọi kết cục, kể cả ngoại lệ, thành MỘT gói sellerAppKetQua. Lệnh bị huỷ thì im lặng — trừ deleteLive (chờ trang báo kết thúc rồi gửi một gói dừng) và publishDrafts (gửi ngay một gói «đã dừng theo yêu cầu», không chờ).

import { ctx, send, orderTabIdStrict, LOI_MAT_TAB_SHOP } from "./core.js";
import { phanLoaiUrlTab } from "./flow-product-sync.js";
import { waitForTabComplete } from "./shared/tab-wait.js";

/** Các HẠN (ms) gom một chỗ — test rút ngắn bằng `Object.assign(HAN_SELLER_APP, …)`, production không đổi. */
export const HAN_SELLER_APP = {
  choPingMs: 60_000,        // chờ content script Product Man nạp + trả lời ping
  moiPingMs: 3_000,         // chờ trả lời MỘT lần ping
  nhipPingMs: 2_000,        // nghỉ giữa hai lần ping
  motTinMs: 20_000,         // chờ trả lời một lệnh start / status / stop
  nhipHoiMs: 5_000,         // hỏi trạng thái
  nhipSongMs: 60_000,       // nhịp sống của gói tiến độ khi chữ không đổi
  imLangToiDaMs: 300_000,   // không nhận được câu trả lời nào liền chừng này ⇒ kết thúc lỗi
  choDungXoaLiveMs: 60_000, // sau "Dừng" lượt xoá SP đang bán: chờ trang báo lượt xoá KẾT THÚC (lô dở xong + đã báo Hub) tối đa chừng này rồi mới để app đóng Brave
  nhipDungXoaLiveMs: 1_500, // nhịp hỏi deleteLiveStatus trong lúc chờ đó
  videoListMs: 86_400_000,  // trần đếm SP một shop: cùng cỡ SellerAppTranVideo C# (24h); hạn thật là im lặng + nhịp i/n
};

export const LOAI_KET_QUA = Object.freeze(["no-app", "hub", "no-ext", "rate-limit", "login", "captcha", "other"]);

/** Khoá điều khiển hợp lệ (cùng luật `APP_DRIVE_KEY_RE` của Product Man). */
export const KHOA_HOP_LE = /^[0-9a-f]{16,128}$/;

/** Lượt đang chạy theo token: { huy, tabId, viec, khoa }. */
const luot = new Map();

const cat = (s, n = 400) => String(s ?? "").slice(0, n);
const ngu = (ms) => new Promise((r) => setTimeout(r, ms));

/** Phân loại câu lỗi tiếng Việt của Product Man → loai (cùng luật `classifyError` ở app-drive.js; hai bản có test khoá cùng bộ ca). */
export function phanLoaiLoi(text) {
  const s = String(text ?? "");
  const cuaBenKhac = /\bHub\b|Shopee Upload/i.test(s);
  if (/Chưa mở app Shopee Upload|sai cổng/i.test(s)) return "no-app";   // chỉ lỗi KẾT NỐI app; app Shopee Upload TỪ CHỐI (HTTP 4xx) là lỗi của riêng shop
  if (/\bHub\b.*(token|HTTP \d{3}|không phản hồi|mạng)|token Hub/i.test(s) && !/Shopee Upload/i.test(s)) return "hub";
  if (/Shopee đang giới hạn tần suất|rate.?limit|too many|quá nhiều yêu cầu/i.test(s) || (!cuaBenKhac && /\b429\b/.test(s))) return "rate-limit";
  if (/captcha|\/verify|xác minh/i.test(s)) return "captcha";
  if (/đăng nhập|chưa login|not login|dang-nhap/i.test(s) || (!cuaBenKhac && /\b401\b/.test(s))) return "login";
  return "other";
}

/** Chữ tóm tắt kết quả gắn video từ câu trả lời `videoStatus` đã xong. */
export function tomTatVideo(r) {
  if (r.nothing === true) return cat(r.report || "Không có SP nào cần gắn video.");
  const phan = [`gắn ${r.attached ?? 0}`, `lỗi ${r.failed ?? 0}`, `bỏ qua ${r.skipped ?? 0}`];
  if ((r.unverified ?? 0) > 0) phan.push(`chưa xác minh ${r.unverified}`);
  const dau = r.success === false ? "Gắn video dừng giữa chừng" : "Gắn video xong";
  return cat(`${dau}: ${phan.join(", ")}.` + (r.reason ? ` Lý do: ${r.reason}.` : "") + (r.report ? " " + String(r.report).split("\n")[0] : ""));
}

/** Chữ tóm tắt kết quả xoá bản nháp từ câu trả lời `deleteDraftsStatus` đã xong (thành công). */
export function tomTatXoaNhap(r) {
  if (r.nothing === true) return cat("Shop không có bản nháp nào để xoá.");
  return cat(r.text || `Đã xoá ${r.count ?? "các"} bản nháp.`);
}

/** Chữ tóm tắt kết quả xoá SP ĐANG BÁN theo yêu cầu từ câu trả lời `deleteLiveStatus` đã xong (thành công). */
export function tomTatXoaLive(r) {
  if (Array.isArray(r.khoaIds) && r.khoaIds.length > 0 && r.ghiChu) return cat(r.ghiChu);   // lượt xong nhưng có SP bị Shopee khoá (đang khuyến mãi…)
  if (r.nothing === true) return cat(r.text || "Shop không có yêu cầu xoá SP nào cần làm.");
  return cat(r.text || `Đã xoá ${r.count ?? "các"} SP đang bán.`);
}

/** Chữ tóm tắt kết quả hiển thị bản nháp từ câu trả lời `publishStatus` đã xong (thành công). */
export function tomTatHienThiNhap(r) {
  if (r.nothing === true) return cat(r.text || "Không có bản nháp nào cần hiển thị.");
  const firstLine = typeof r.text === "string" ? r.text.split("\n").map((s) => s.trim()).filter(Boolean).slice(0, 2).join(" · ") : "";
  return cat(firstLine || "Đã hiển thị bản nháp.");
}

/** Việc KHÔNG HOÀN TÁC: bắt buộc có shopId đã xác minh ở phía app và tab phải báo ĐÚNG shop đó. */
const VIEC_XOA = new Set(["deleteDrafts", "deleteLive"]);

/** Lệnh Product Man ứng với từng việc: [start, status, stop|null]. */
const LENH_THEO_VIEC = {
  sync: ["syncStart", "syncStatus", null],
  video: ["videoStart", "videoStatus", "videoStop"],
  deleteDrafts: ["deleteDraftsStart", "deleteDraftsStatus", "deleteDraftsStop"],
  deleteLive: ["deleteLiveStart", "deleteLiveStatus", "deleteLiveStop"],
  publishDrafts: ["publishStart", "publishStatus", "publishStop"],
};

/** Chữ tiến độ từ câu trả lời `…Status` đang chạy. */
export function chuTienDo(viec, r) {
  if (viec === "deleteDrafts") {
    if (r.phase === "preparing") return cat("Đang chuẩn bị xoá bản nháp…", 200);
    if (r.phase === "navigating") return cat(r.text || "Đang chuyển sang trang Bản nháp…", 200);
    return cat(`Đang xoá bản nháp${r.text ? ": " + r.text : "…"}`, 200);
  }
  if (viec === "deleteLive") return cat(r.phase === "preparing" ? "Đang đọc yêu cầu xoá + SP đang bán để lập kế hoạch…" : `Đang xoá SP đang bán${r.text ? ": " + r.text : "…"}`, 200);
  if (viec === "publishDrafts") {
    if (r.phase === "preparing") return cat("Đang chuẩn bị hiển thị bản nháp…", 200);
    if (r.phase === "navigating") return cat(r.text || "Đang chuyển sang trang Bản nháp…", 200);
    return cat(`Đang hiển thị bản nháp${r.text ? ": " + r.text : "…"}`, 200);
  }
  if (viec === "sync") return cat(r.text || "Đang đồng bộ SP…", 200);
  const dau = r.phase === "preparing" ? "Đang lập kế hoạch gắn video" : r.phase === "starting" ? "Đang bắt đầu gắn video" : "Đang gắn video";
  const dot = r.batch > 1 ? ` (đợt ${r.batch})` : "";
  return cat(`${dau}${dot}${r.text ? ": " + r.text : "…"}`, 200);
}

/**
 * HÀM CHẠY TRONG TRANG (executeScript, world ISOLATED) — phải TỰ CHỨA (được serialize độc lập). Bắn một tin cho Product Man và chờ câu trả lời cùng `id`; hết `hanMs` ⇒ `{ok:false, khongTraLoi:true}`.
 * Không đọc / ghi gì khác của trang.
 */
export function pageGuiLenhSellerApp(khoa, cmd, hanMs, shopId, itemIds, skipSync, preplanned, multiTab) {
  return new Promise((resolve) => {
    const id = "ssapp-" + Math.random().toString(36).slice(2) + Date.now().toString(36);
    let xong = false;
    let timer = null;
    const nghe = (ev) => {
      const d = ev && ev.data;
      if (ev.source === window && d && typeof d === "object" && d.__ssAppReply === true && d.id === id) ket(d);
    };
    const ket = (v) => {
      if (xong) return;
      xong = true;
      try { window.removeEventListener("message", nghe); } catch (e) { /* bỏ */ }
      try { clearTimeout(timer); } catch (e) { /* bỏ */ }
      resolve(v);
    };
    timer = setTimeout(() => ket({ ok: false, khongTraLoi: true }), hanMs);
    window.addEventListener("message", nghe);
    const tin = { __ssApp: true, id, khoa, cmd };
    if (shopId) tin.shopId = shopId;
    if (Array.isArray(itemIds) && itemIds.length > 0) tin.itemIds = itemIds;
    if (skipSync === true) tin.skipSync = true;
    if (preplanned && typeof preplanned === "object") tin.preplanned = preplanned;
    if (multiTab === true) tin.multiTab = true;
    window.postMessage(tin, window.location.origin);
  });
}

/** Một lần bắn lệnh vào tab; mọi lỗi (tab đang chuyển trang, bị đóng, discard…) ⇒ null = "tạm thời không trả lời". */
async function guiLenh(tabId, khoa, cmd, hanMs, shopId, itemIds, skipSync, preplanned, multiTab) {
  try {
    const args = [khoa, cmd, hanMs];
    const coMultiTab = multiTab === true;
    const coPreplanned = preplanned && typeof preplanned === "object";
    const coItemIds = Array.isArray(itemIds) && itemIds.length > 0;
    if (coMultiTab) {
      args.push(shopId || null, coItemIds ? itemIds : null, skipSync === true, coPreplanned ? preplanned : null, true);
    } else if (coPreplanned) {
      args.push(shopId || null, coItemIds ? itemIds : null, skipSync === true, preplanned);
    } else if (shopId || coItemIds || skipSync === true) {
      args.push(shopId || null);
      if (coItemIds || skipSync === true) {
        args.push(coItemIds ? itemIds : null);
        if (skipSync === true) args.push(true);
      }
    }
    const res = await chrome.scripting.executeScript({ target: { tabId }, world: "ISOLATED", func: pageGuiLenhSellerApp, args });
    const r = res && res[0] ? res[0].result : null;
    if (!r || typeof r !== "object" || r.khongTraLoi === true) return null;
    return r;
  } catch (_) {
    return null;
  }
}

const dangMoTabPhu = new Map();
async function ensureWorkerShopTab(tabSlot) {
  if (ctx.shopTabId == null) return null;
  const slotKey = String(tabSlot);
  const inflight = dangMoTabPhu.get(slotKey);
  if (inflight) return inflight;
  const p = (async () => {
    if (ctx.shopTabId == null) return null;
    if (!ctx.workerShopTabs || typeof ctx.workerShopTabs !== "object") ctx.workerShopTabs = {};
    const existingId = ctx.workerShopTabs[slotKey];
    if (existingId != null) {
      let existing = null;
      try { existing = await chrome.tabs.get(existingId); } catch (_) { existing = null; }
      if (existing) {
        const url = existing.url || existing.pendingUrl || "";
        const loaiUrl = phanLoaiUrlTab(url);
        if (loaiUrl === null || loaiUrl === "captcha") return existingId;
        if (existingId !== ctx.shopTabId && existingId !== ctx.listTabId) {
          try { await chrome.tabs.remove(existingId); } catch (_) { /* bỏ qua */ }
        }
      }
    }
    let windowId = null;
    try {
      const mainTab = await chrome.tabs.get(ctx.shopTabId);
      if (mainTab && mainTab.windowId != null) windowId = mainTab.windowId;
    } catch (_) { /* bỏ qua */ }
    const created = await chrome.tabs.create({
      ...(windowId != null ? { windowId } : {}),
      url: "https://banhang.shopee.vn/portal/product/list/all",
      active: false,
    });
    if (!created || created.id == null) return null;
    ctx.theHeWorkerTabs = (ctx.theHeWorkerTabs || 0) + 1;
    ctx.workerShopTabs[slotKey] = created.id;
    try { chrome.storage.session.set({ workerShopTabs: { ...ctx.workerShopTabs } }); } catch (_) {}
    await waitForTabComplete(created.id, 30_000);
    return created.id;
  })();
  dangMoTabPhu.set(slotKey, p);
  try {
    return await p;
  } finally {
    if (dangMoTabPhu.get(slotKey) === p) dangMoTabPhu.delete(slotKey);
  }
}

/** Tab còn ở Seller Centre đã đăng nhập không: trả null (ổn / đang tải) hoặc { loai, tomTat } để kết thúc lượt. */
async function kiemTab(tabId) {
  let tab = null;
  try { tab = await chrome.tabs.get(tabId); } catch (_) { /* tab không còn */ }
  if (!tab) return { loai: "other", tomTat: LOI_MAT_TAB_SHOP };
  const url = tab.url || tab.pendingUrl || "";
  if (!url) return null;                                   // đang tải, chưa có URL
  const l = phanLoaiUrlTab(url);
  if (l === null) return null;
  if (l === "captcha") return { loai: "captcha", tomTat: "Shopee hiện trang xác minh/captcha trong tab shop." };
  if (l === "dang-nhap" || l === "ngoai-seller") return { loai: "login", tomTat: "Tab shop bị đưa ra trang đăng nhập / ngoài Seller Centre (" + cat(String(url).split("?")[0], 120) + ")." };
  return { loai: "other", tomTat: LOI_MAT_TAB_SHOP };
}

/**
 * `{action:"sellerApp", token, viec, khoa, shopId?}` — KHÔNG BAO GIỜ ném, không gửi `error`: mọi kết cục là MỘT gói `sellerAppKetQua` (trừ khi bị huỷ).
 */
export async function doSellerApp(cmd) {
  const token = String((cmd && cmd.token) || "");
  if (!token) { send({ action: "progress", message: "Quản lý SP: lệnh không có token — bỏ." }); return; }
  const viec = cmd.viec === "video" ? "video" : cmd.viec === "videoList" ? "videoList" : cmd.viec === "sync" ? "sync" : cmd.viec === "deleteDrafts" ? "deleteDrafts" : cmd.viec === "deleteLive" ? "deleteLive" : cmd.viec === "publishDrafts" ? "publishDrafts" : null;
  const khoa = String(cmd.khoa || "");
  if (luot.has(token)) { send({ action: "progress", message: "Quản lý SP: lượt token này đang chạy — bỏ lệnh trùng." }); return; }

  const tabSlot = Number.isInteger(cmd.tabSlot) && cmd.tabSlot >= 2 ? cmd.tabSlot : 1;
  const multiTab = cmd.multiTab === true || tabSlot >= 2;
  let daGui = false;
  const run = { huy: false, tabId: null, viec, khoa, daGui: false, tabSlot };
  let daGuiStart = false;   // đã gửi (hoặc định gửi) videoStart / deleteDraftsStart: lượt video / xoá nháp có thể đang chạy trong trang
    const chot = async (ok, tomTat, loai, canhBao, them) => {
    if (daGui || run.huy) return;
    daGui = true;
    run.daGui = true;
    // Mọi đường lỗi của lượt VIDEO / XOÁ NHÁP phải bảo Product Man dừng (lệnh start có thể đã tới nơi dù câu trả lời bị mất) — làm TRƯỚC khi báo app, kẻo app chuyển tab đi.
    const lenhDung = viec === "videoList" ? "videoStop" : (viec && LENH_THEO_VIEC[viec] ? LENH_THEO_VIEC[viec][2] : null);
    if (!ok && lenhDung && daGuiStart && run.tabId != null && KHOA_HOP_LE.test(khoa)) {
      try { await guiLenh(run.tabId, khoa, lenhDung, HAN_SELLER_APP.motTinMs); } catch (_) { /* best-effort */ }
    }
    const data = { ok, viec: viec || String(cmd.viec || ""), tomTat: cat(tomTat) };
    if (!ok) data.loai = LOAI_KET_QUA.includes(loai) ? loai : "other";
    if (ok && canhBao) data.canhBao = canhBao;   // ok:true KÈM cảnh báo: lượt xong nhưng không xoá hết vì lý do KHÔNG phải lỗi (SP bị Shopee khoá). App cũ bỏ qua trường lạ ⇒ coi là xong.
    if (ok && Array.isArray(run.items)) data.items = run.items;
    if (them && typeof them === "object") {
      if (Array.isArray(them.attachedItems)) data.attachedItems = them.attachedItems;
      if (Array.isArray(them.failedItems)) data.failedItems = them.failedItems;
      if (Array.isArray(them.skippedItems)) data.skippedItems = them.skippedItems;
      if (Array.isArray(them.unverifiedItems)) data.unverifiedItems = them.unverifiedItems;
      if (Array.isArray(them.items)) data.items = them.items;
      if (Number.isFinite(them.soLoiDoc)) data.soLoiDoc = them.soLoiDoc;
      if (Number.isSafeInteger(them.shopId) && them.shopId > 0) data.shopId = them.shopId;
      if (typeof them.shopName === "string") data.shopName = them.shopName;
      if (Number.isInteger(them.totalLiveCount) && them.totalLiveCount >= 0) data.totalLiveCount = them.totalLiveCount;
      if (Number.isInteger(them.skippedCount) && them.skippedCount >= 0) data.skippedCount = them.skippedCount;
    }
    send({ action: "pageData", kind: "sellerAppKetQua", token, data });
  };
  const metaVideoList = (r) => ({
    ...(Number.isSafeInteger(r?.shopId) && r.shopId > 0 ? { shopId: r.shopId } : {}),
    ...(typeof r?.shopName === "string" ? { shopName: r.shopName } : {}),
    ...(Number.isInteger(r?.totalLiveCount) && r.totalLiveCount >= 0 ? { totalLiveCount: r.totalLiveCount } : {}),
    ...(Number.isInteger(r?.skippedCount) && r.skippedCount >= 0 ? { skippedCount: r.skippedCount } : {}),
  });
  const dsSpVideo = (r) => ({
    attachedItems: Array.isArray(r?.attachedItems) ? r.attachedItems : undefined,
    failedItems: Array.isArray(r?.failedItems) ? r.failedItems : undefined,
    skippedItems: Array.isArray(r?.skippedItems) ? r.skippedItems : undefined,
    unverifiedItems: Array.isArray(r?.unverifiedItems) ? r.unverifiedItems : undefined,
  });

  try {
    if (!viec) { await chot(false, "việc không hợp lệ: " + cat(cmd.viec, 40), "other"); return; }
    if (!KHOA_HOP_LE.test(khoa)) { await chot(false, "thiếu / sai khoá điều khiển cửa sổ xem", "other"); return; }
    if (orderTabIdStrict() == null) { await chot(false, LOI_MAT_TAB_SHOP, "other"); return; }
    luot.set(token, run);
    send({ action: "pageData", kind: "sellerAppTienDo", token, data: { text: "Extension đã nhận lệnh Quản lý SP", nhan: true } });   // gói NHẬN LỆNH: app biết extension này hiểu lệnh `sellerApp` (bản cũ không biết ⇒ im lặng ⇒ app dừng lượt sau hạn nhận lệnh)
    const tabId = tabSlot >= 2 ? await ensureWorkerShopTab(tabSlot) : orderTabIdStrict();
    if (run.huy) return;
    if (tabId == null) { await chot(false, LOI_MAT_TAB_SHOP, "other"); return; }
    run.tabId = tabId;
    const shopYeuCau = cmd.shopId == null ? null : (String(cmd.shopId).replace(/\D/g, "") || null);

    // ── 1. ping: chờ content Product Man nạp ──
    const hanPing = Date.now() + HAN_SELLER_APP.choPingMs;
    let pong = null;
    while (!run.huy) {
      const loi = await kiemTab(tabId);
      if (loi) { await chot(false, loi.tomTat, loi.loai); return; }
      const r = await guiLenh(tabId, khoa, "ping", HAN_SELLER_APP.moiPingMs);
      if (r && r.ok === true) { pong = r; break; }
      if (Date.now() >= hanPing) { await chot(false, "extension Product Man (seller-sync) không phản hồi trong " + Math.round(HAN_SELLER_APP.choPingMs / 1000) + " giây — chưa nạp vào cửa sổ xem, hoặc bản chép cũ không có cổng điều khiển.", "no-ext"); return; }
      await ngu(HAN_SELLER_APP.nhipPingMs);
    }
    if (run.huy) return;
    // Sau "Chi tiết" ở trang chọn shop URL của tab có thể KHÔNG còn cnsc_shop_id ⇒ ping (chỉ đọc URL, nhanh) không có shopId. Việc XOÁ khi đó hỏi lệnh `shopId` (Product Man đọc Shopee shop_info của tab; lệnh CHẬM nên dùng hạn
    // motTinMs = 20 giây của một lệnh, không phải moiPingMs của ping). Không trả lời ⇒ thử lại (tối đa 3 lần). shop_info LỖI ⇒ phân loại bằng phanLoaiLoi: 429 / captcha / đăng nhập dừng NGAY với loại đó (app áp luật nghỉ / dừng như mọi lỗi
    // của shop), lỗi tạm khác thử lại trong 3 lần rồi báo kèm nguyên văn lỗi (chứa "HTTP 403" thì app tự suy "forbidden"). URL ≠ shop_info ⇒ sai shop, báo cả hai id.
    if (VIEC_XOA.has(viec) && shopYeuCau && !pong.shopId) {
      let loiShopInfo = null;
      for (let lan = 0; lan < 3 && !run.huy; lan++) {
        const r = await guiLenh(tabId, khoa, "shopId", HAN_SELLER_APP.motTinMs);
        if (r && r.ok === true) {
          if (r.mismatch === true) { await chot(false, `sai shop — không xoá (tab ở shop ${r.infoShopId || "không rõ"} theo shop_info, URL ${r.urlShopId || "không rõ"}, yêu cầu ${shopYeuCau}).`, "other"); return; }
          if (r.shopId) { pong = { ...pong, shopId: String(r.shopId) }; loiShopInfo = null; break; }
          if (!r.error) break;                                  // tab không ở shop nào (trang chọn shop): từ chối bên dưới
          loiShopInfo = String(r.error);
          const loai = phanLoaiLoi(loiShopInfo);
          if (loai !== "other") { await chot(false, `không đọc được shop_info của tab: ${loiShopInfo}`, loai); return; }
        }
        await ngu(HAN_SELLER_APP.nhipPingMs);
      }
      if (run.huy) return;
      if (loiShopInfo) { await chot(false, `không đọc được shop_info của tab: ${loiShopInfo}`, "other"); return; }
    }
    // XOÁ BẢN NHÁP là việc không hoàn tác: BẮT BUỘC có shopId đã xác minh phía app VÀ tab báo đúng shop đó (không "im lặng cho qua" khi tab không báo shop).
    if (VIEC_XOA.has(viec) && (!shopYeuCau || !pong.shopId || String(pong.shopId) !== shopYeuCau)) {
      await chot(false, !shopYeuCau ? (viec === "deleteLive" ? "xoá SP đang bán thiếu shopId đã xác minh — không xoá gì." : "xoá bản nháp thiếu shopId đã xác minh — không xoá gì.") : `sai shop — không xoá (tab ở shop ${pong.shopId || "không rõ"}, yêu cầu ${shopYeuCau}).`, "other");
      return;
    }
    if (shopYeuCau && pong.shopId && String(pong.shopId) !== shopYeuCau) {
      await chot(false, `tab đang ở shop ${pong.shopId}, KHÁC shop yêu cầu ${shopYeuCau} — không chạy gì.`, "other");
      return;
    }

    // Đếm SP cần gắn video: videoList trả ngay (started), hỏi videoListStatus như lúc gắn — chuyển nhịp i/n về app.
    if (viec === "videoList") {
      send({ action: "pageData", kind: "sellerAppTienDo", token, data: { text: "Đang đếm SP cần gắn video…" } });
      let ds = null;
      for (let lan = 0; lan < 3 && !run.huy; lan++) {
        ds = await guiLenh(tabId, khoa, "videoList", HAN_SELLER_APP.motTinMs);
        if (ds) break;
        send({ action: "pageData", kind: "sellerAppTienDo", token, data: { text: "Đang đếm SP cần gắn video…" } });
        await ngu(HAN_SELLER_APP.nhipPingMs);
      }
      if (run.huy) return;
      if (!ds) { await chot(false, "Product Man không trả lời lệnh đếm SP gắn video.", "no-app"); return; }
      if (ds.ok !== true && !(ds.reason === "busy")) {
        const ly = String(ds.error || ds.reason || "không đếm được SP cần gắn video");
        await chot(false, ly, ds.loai || phanLoaiLoi(ly));
        return;
      }
      // Bản cũ trả items ngay trên videoList: giữ đường đó.
      if (Array.isArray(ds.items) && ds.started !== true) {
        const soLoiDoc = Number(ds.soLoiDoc) || 0;
        if (soLoiDoc > 0) {
          const ly = String(ds.reason || ds.error || `không đọc được thông tin ${soLoiDoc} SP`);
          await chot(false, ly, ds.loai || phanLoaiLoi(ly), undefined, { items: ds.items, soLoiDoc, skippedItems: ds.skippedItems, ...metaVideoList(ds) });
          return;
        }
        run.items = ds.items;
        await chot(true, `Còn ${run.items.length} SP cần gắn video.`, undefined, undefined, { items: run.items, soLoiDoc: 0, skippedItems: ds.skippedItems, ...metaVideoList(ds) });
        return;
      }
      daGuiStart = true;
      const hanDem = Date.now() + HAN_SELLER_APP.videoListMs;
      let lanCuoiThay = Date.now();
      let chuCuoi = null;
      let lanBaoCuoi = 0;
      while (!run.huy) {
        await ngu(HAN_SELLER_APP.nhipHoiMs);
        if (run.huy) return;
        const loi = await kiemTab(tabId);
        if (loi) { await chot(false, loi.tomTat, loi.loai); return; }
        const r = await guiLenh(tabId, khoa, "videoListStatus", HAN_SELLER_APP.motTinMs);
        const bay = Date.now();
        if (r && r.ok === true) {
          lanCuoiThay = bay;
          if (r.done === true) {
            if (r.success === true) {
              if (!Array.isArray(r.items)) {
                daGuiStart = false;
                await chot(false, "đếm SP không trả danh sách", "other");
                return;
              }
              const soLoiDoc = Number(r.soLoiDoc) || 0;
              if (soLoiDoc > 0) {
                daGuiStart = false;
                const ly = String(r.reason || r.error || `không đọc được thông tin ${soLoiDoc} SP`);
                await chot(false, ly, r.loai || phanLoaiLoi(ly), undefined, { items: r.items, soLoiDoc, skippedItems: r.skippedItems, ...metaVideoList(r) });
                return;
              }
              run.items = r.items;
              await chot(true, `Còn ${run.items.length} SP cần gắn video.`, undefined, undefined, { items: run.items, soLoiDoc: 0, skippedItems: r.skippedItems, ...metaVideoList(r) });
            } else {
              daGuiStart = false;
              const ly = String(r.reason || r.error || "không đếm được SP cần gắn video");
              await chot(false, ly, r.loai || phanLoaiLoi(ly));
            }
            return;
          }
          const chu = (typeof r.text === "string" && r.text.trim()) ? r.text.trim() : "Đang đếm SP cần gắn video…";
          // Chỉ gửi nhịp khi i/n (chữ tiến độ) đổi — không heartbeat đứng yên, để hạn im lặng 15 phút phía C# còn tác dụng.
          if (chu !== chuCuoi) {
            chuCuoi = chu;
            lanBaoCuoi = bay;
            if (!run.huy) send({ action: "pageData", kind: "sellerAppTienDo", token, data: { text: chu } });
          }
        } else if (bay - lanCuoiThay > HAN_SELLER_APP.imLangToiDaMs) {
          await chot(false, "Product Man không phản hồi suốt " + Math.round(HAN_SELLER_APP.imLangToiDaMs / 60000) + " phút (tab đang treo / đã đóng?).", "other");
          return;
        }
        if (bay >= hanDem) {
          await chot(false, "Đếm SP cần gắn video quá hạn.", "other");
          return;
        }
      }
      return;
    }

    // ── 2. start (trả ngay) ──
    const lenhStart = LENH_THEO_VIEC[viec][0];
    const itemIds = Array.isArray(cmd.itemIds) ? cmd.itemIds : null;
    const preplanned = viec === "video" && cmd.preplanned && typeof cmd.preplanned === "object" && Array.isArray(cmd.preplanned.items) && cmd.preplanned.items.length > 0 ? cmd.preplanned : null;
    const coItemIds = (Array.isArray(itemIds) && itemIds.length > 0) || preplanned !== null;
    const skipSync = viec === "video" && cmd.skipSync === true;
    let soLanGuiStart = 0;
    let batDau = null;
    daGuiStart = true;
    for (let lan = 0; lan < 3 && !run.huy; lan++) {
      const r = await guiLenh(tabId, khoa, lenhStart, HAN_SELLER_APP.motTinMs, VIEC_XOA.has(viec) ? shopYeuCau : null, viec === "video" ? itemIds : null, skipSync, preplanned, viec === "video" && multiTab);
      soLanGuiStart++;
      if (r) { batDau = r; break; }
      await ngu(HAN_SELLER_APP.nhipPingMs);
    }
    if (run.huy) return;
    if (!batDau) { await chot(false, "Product Man không trả lời lệnh bắt đầu.", "other"); return; }
    if (batDau.ok !== true) {
      // "busy" ở lần gửi THỨ HAI trở đi (lần trước không nhận được câu trả lời — start của chính mình đã chạy) ⇒ coi như đã bắt đầu; ngoài ra là lỗi thật.
      if (!(batDau.reason === "busy" && soLanGuiStart > 1)) {
        if (soLanGuiStart === 1) daGuiStart = false;
        const ly = String(batDau.detail ?? batDau.reason ?? batDau.error ?? "không bắt đầu được");
        await chot(false, batDau.reason === "busy" ? "Product Man đang bận một lượt khác trong tab này." : ly, batDau.loai || phanLoaiLoi(ly));
        return;
      }
    }

    // ── 3. hỏi trạng thái tới khi xong ──
    const lenhHoi = LENH_THEO_VIEC[viec][1];
    let lanCuoiThay = Date.now();
    let chuCuoi = null;
    let lanBaoCuoi = 0;
    while (!run.huy) {
      await ngu(HAN_SELLER_APP.nhipHoiMs);
      if (run.huy) return;
      const loi = await kiemTab(tabId);
      if (loi) { await chot(false, loi.tomTat, loi.loai); return; }
      const r = await guiLenh(tabId, khoa, lenhHoi, HAN_SELLER_APP.motTinMs);
      const bay = Date.now();
      if (r && r.ok === true) {
        lanCuoiThay = bay;
        if (r.done === true) {
          if (viec === "sync") {
            if (r.result && r.result.ok === true) await chot(true, r.result.text || "Đã đồng bộ SP.");
            else { const ly = String(r.error || (r.result && r.result.text) || "đồng bộ không thành công"); await chot(false, ly, phanLoaiLoi(ly)); }
          } else if (viec === "deleteLive") {
            if (r.success === true) await chot(true, tomTatXoaLive(r), undefined, Array.isArray(r.khoaIds) && r.khoaIds.length > 0 && r.ghiChu ? "sp-bi-khoa" : undefined);
            else {
              daGuiStart = false;                                  // Product Man đã báo xong (thất bại): không còn lượt nào để dừng
              const ly = String(r.reason || "xoá SP đang bán không thành công");
              await chot(false, ly, LOAI_KET_QUA.includes(r.loai) && r.loai !== "other" ? r.loai : phanLoaiLoi(ly));
            }
          } else if (viec === "deleteDrafts") {
            if (r.success === true) await chot(true, tomTatXoaNhap(r));
            else {
              daGuiStart = false;                                  // Product Man đã báo xong (thất bại): không còn lượt nào để dừng
              const ly = String(r.reason || "xoá bản nháp không thành công");
              await chot(false, ly, LOAI_KET_QUA.includes(r.loai) && r.loai !== "other" ? r.loai : phanLoaiLoi(ly));
            }
          } else if (viec === "publishDrafts") {
            if (r.success === true) await chot(true, tomTatHienThiNhap(r));
            else {
              daGuiStart = false;
              const ly = String(r.reason || r.text || "hiển thị bản nháp không thành công");
              await chot(false, ly, LOAI_KET_QUA.includes(r.loai) && r.loai !== "other" ? r.loai : phanLoaiLoi(ly));
            }
          } else if (r.success === true && (!coItemIds || (r.failed ?? 0) === 0)) {
            await chot(true, tomTatVideo(r), undefined, undefined, dsSpVideo(r));
          } else {
            daGuiStart = false;                                    // Product Man đã báo xong (thất bại): không còn lượt nào để dừng
            const ly = String(r.reason || ((r.failed ?? 0) > 0 ? `còn ${r.failed} SP gắn lỗi` : "gắn video không thành công"));
            await chot(false, r.attached != null ? tomTatVideo({ ...r, success: false }) : ly, LOAI_KET_QUA.includes(r.loai) && r.loai !== "other" ? r.loai : phanLoaiLoi(ly), undefined, dsSpVideo(r));
          }
          return;
        }
        const chu = chuTienDo(viec, r);
        if (chu !== chuCuoi || bay - lanBaoCuoi >= HAN_SELLER_APP.nhipSongMs) {
          chuCuoi = chu;
          lanBaoCuoi = bay;
          if (!run.huy) send({ action: "pageData", kind: "sellerAppTienDo", token, data: { text: chu } });
        }
      } else if (bay - lanCuoiThay > HAN_SELLER_APP.imLangToiDaMs) {
        await chot(false, "Product Man không phản hồi suốt " + Math.round(HAN_SELLER_APP.imLangToiDaMs / 60000) + " phút (tab đang treo / đã đóng?).", "other");
        return;
      }
    }
  } catch (e) {
    await chot(false, "lỗi extension: " + cat((e && e.message) || e, 200), "other");
  } finally {
    luot.delete(token);
  }
}

/** `{action:"sellerAppStop", token, viec?, khoa?}` — huỷ lượt: dừng hỏi + bảo Product Man dừng. publishDrafts gửi ngay MỘT gói «đã dừng» (không chờ). deleteLive vẫn chờ trang báo kết thúc rồi mới gửi gói. Việc khác im lặng. Không ném. */
export async function doSellerAppStop(cmd) {
  try {
    const token = String((cmd && cmd.token) || "");
    const run = luot.get(token);
    let tabId = null;
    let khoa = String((cmd && cmd.khoa) || "");
    let viec = cmd && cmd.viec === "video" ? "video" : cmd && cmd.viec === "videoList" ? "videoList" : cmd && cmd.viec === "deleteDrafts" ? "deleteDrafts" : cmd && cmd.viec === "deleteLive" ? "deleteLive" : cmd && cmd.viec === "publishDrafts" ? "publishDrafts" : null;
    if (run) {
      run.huy = true;
      tabId = run.tabId;
      khoa = run.khoa;
      viec = run.viec;
    }
    if (tabId == null) {
      const slot = cmd && Number.isInteger(cmd.tabSlot) && cmd.tabSlot >= 2 ? String(cmd.tabSlot) : null;
      tabId = slot && ctx.workerShopTabs && ctx.workerShopTabs[slot] != null ? ctx.workerShopTabs[slot] : orderTabIdStrict();
    }
    const lenhDung = viec === "videoList" ? "videoStop" : (viec && LENH_THEO_VIEC[viec] ? LENH_THEO_VIEC[viec][2] : null);
    if (lenhDung && tabId != null && KHOA_HOP_LE.test(khoa)) {
      await guiLenh(tabId, khoa, lenhDung, HAN_SELLER_APP.motTinMs);
    }
    // HIỂN THỊ BẢN NHÁP: vòng UI có thể đã xong và đang đồng bộ Hub. Không chờ (không phải lô xoá) — một gói để app khỏi ngồi im lặng. chot khi run.huy vẫn im (khỏi đua với deleteLive).
    if (run && viec === "publishDrafts" && run.daGui !== true && token) {
      run.daGui = true;
      send({
        action: "pageData", kind: "sellerAppKetQua", token,
        data: { ok: false, viec: "publishDrafts", tomTat: cat("đã dừng theo yêu cầu"), loai: "other" },
      });
    }
    // XOÁ SP ĐANG BÁN (không hoàn tác, lô dở + báo Hub chạy trong trang): KHÔNG để app giết Brave ngay — chờ trang báo lượt xoá KẾT THÚC (deleteLiveStatus done) tối đa choDungXoaLiveMs rồi
    // gửi MỘT gói kết quả (ok:false, "đã dừng") để app biết mà đóng cửa sổ. Hết hạn mà chưa xong: vẫn gói, nói rõ chưa xác nhận được.
    if (run && viec === "deleteLive" && tabId != null && KHOA_HOP_LE.test(khoa) && String(token)) {
      const han = Date.now() + HAN_SELLER_APP.choDungXoaLiveMs;
      let st = null;
      while (Date.now() < han) {
        st = await guiLenh(tabId, khoa, "deleteLiveStatus", HAN_SELLER_APP.motTinMs);
        if (st && st.ok === true && st.done === true) break;
        await ngu(HAN_SELLER_APP.nhipDungXoaLiveMs);
      }
      const xong = !!(st && st.ok === true && st.done === true);
      send({
        action: "pageData", kind: "sellerAppKetQua", token,
        data: { ok: false, viec: "deleteLive", tomTat: cat(xong ? `đã dừng theo yêu cầu${st.text || st.reason ? ": " + (st.text || st.reason) : ""}` : "đã dừng — hết hạn chờ lượt xoá báo kết thúc (chưa xác nhận được; Hub giữ yêu cầu)"), loai: "other" },
      });
    }
  } catch (_) { /* huỷ là best-effort */ }
}
