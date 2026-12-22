// "Gắn video" (GĐ11b) — THÔNG SUỐT: background.js THẬT (chrome / fetch giả) + content.js THẬT + page-bridge.js THẬT (hai "world" chung một bus postMessage) + sync-core.js THẬT, nối bằng tin nhắn như trình duyệt.
// Mỗi lần background chuyển tab = nạp một trang mới (content mới hỏi HELLO). Seller Centre giả có trạng thái (video_list đổi sau khi lưu; bản nháp được hiển thị thành SP mới, id mới), app Shopee Upload giả
// (plan / file), Hub giả. Kiểm: kế hoạch → xác nhận → từng SP một qua nhiều lần chuyển trang → hết lượt về danh sách + đồng bộ Hub + báo cáo + nhả khoá; trang lạ không bị động vào; token / cổng gọi app đúng;
// lỗi lưu (code ≠ 0); Dừng; khoá chung chặn việc khác; tab không phải Seller Centre bị từ chối.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const read = (f) => readSrc(fileURLToPath(new URL(`../${f}`, import.meta.url)));
const CORE = read("sync-core.js");
const CONTENT = read("content.js");
const BRIDGE = read("page-bridge.js");
const ORIGIN = "https://banhang.shopee.vn";
const LIST = `${ORIGIN}/portal/product/list/all`;
const realST = globalThis.setTimeout;
const clone = (v) => (v === undefined ? undefined : JSON.parse(JSON.stringify(v)));
const sleepReal = (ms) => new Promise((r) => realST(r, ms));
const until = async (fn, what, ms = 15_000) => {
  const t0 = Date.now();
  while (Date.now() - t0 < ms) { if (await fn()) return; await sleepReal(10); }
  throw new Error(`hết giờ chờ: ${what}`);
};

// ── chrome giả cho background.js (đặt TRƯỚC khi import) ──
const mkKv = () => {
  const m = new Map();
  return {
    m,
    get: async (k) => (typeof k === "string" && m.has(k) ? { [k]: clone(m.get(k)) } : {}),
    set: async (o) => { for (const [k, v] of Object.entries(o)) m.set(k, clone(v)); },
    remove: async (k) => { m.delete(k); },
  };
};
const local = mkKv();
const session = mkKv();
const navs = [];
const tabActivations = [];
let bgListener = null;
const removed = [];
let onNavigate = null;
globalThis.chrome = {
  storage: { local, session },
  tabs: {
    onRemoved: { addListener: (f) => removed.push(f) },
    update: async (tabId, props) => {
      if (typeof props?.url === "string") {
        navs.push([tabId, props.url]);
        onNavigate?.(tabId, props.url);
      } else {
        tabActivations.push([tabId, clone(props), Date.now()]);
      }
      return { id: tabId, ...props };
    },
  },
  runtime: { onMessage: { addListener: (f) => { bgListener = f; } }, openOptionsPage: async () => {} },
  cookies: { get: async ({ name }) => ({ value: name === "SPC_CDS" ? "cds-abc" : "5" }) },
};

// ── mạng giả (fetch toàn cục dùng bởi background: app Shopee Upload + Hub) ──
let holdBatchPause = false;                                                                // true: nghỉ 60–120 giây giữa hai đợt chạy đúng thời gian thật (để test Dừng lúc đang nghỉ)
const net = { planCalls: [], fileCalls: [], hubCalls: [], knownByShop: new Map(), planFor: null, fileStatus: 200, appDown: false };
const BYTES = new Uint8Array(1_500_000).map((_, i) => (i * 13 + 5) & 255);                   // 1,5 MB → 2 mẩu
globalThis.fetch = async (url, init = {}) => {
  const u = new URL(url);
  const reply = (status, body) => ({ status, ok: status === 200, json: async () => body, text: async () => (typeof body === "string" ? body : JSON.stringify(body)), arrayBuffer: async () => body });
  if (u.hostname === "127.0.0.1") {
    if (net.appDown) throw new TypeError("Failed to fetch");
    if (u.pathname === "/api/video/plan") {
      const body = JSON.parse(init.body);
      net.planCalls.push({ port: u.port, token: init.headers["X-Api-Token"], body });
      return reply(200, { items: body.items.map((it) => ({ productId: it.productId, sku: it.sku, ...(net.planFor?.(it) ?? { status: "ready", reason: "", itemIdGoc: 900000 + it.productId, bytes: BYTES.length, durationSec: 18 }) })) });
    }
    if (u.pathname === "/api/video/file") {
      net.fileCalls.push({ port: u.port, token: init.headers["X-Api-Token"], shopId: u.searchParams.get("shopId"), itemId: u.searchParams.get("itemId") });
      if (net.fileStatus !== 200) return reply(net.fileStatus, { reason: "video đang ghi dở" });
      return reply(200, BYTES.buffer.slice(0));
    }
    if (u.pathname === "/api/video/known") {
      if (init.method === "GET") {
        const sid = Number(u.searchParams.get("shopId"));
        return reply(200, { ids: [...(net.knownByShop.get(sid) ?? [])] });
      }
      if (init.method === "POST") {
        const body = JSON.parse(init.body);
        const sid = Number(body.shopId);
        const s = net.knownByShop.get(sid) ?? new Set();
        for (const id of body.ids ?? []) if (Number.isSafeInteger(id) && id > 0) { s.delete(id); s.add(id); }
        net.knownByShop.set(sid, s);
        return reply(200, { ok: true, count: s.size });
      }
    }
  }
  if (u.hostname === "hub.test") {
    net.hubCalls.push({ path: u.pathname, token: init.headers["X-Api-Token"], body: JSON.parse(init.body) });
    return reply(200, { finalized: true, gone: 0, counts: {} });
  }
  throw new Error(`URL lạ ${url}`);
};

// import background THẬT; hẹn giờ ngắn (chuyển trang 0,3 giây) chạy ở 5 ms; nghỉ giữa hai SP (10–20 giây) với random cố định 0.5 = đúng 15 000 msng chạy ở 5 ms; hẹn giờ dài (canh trang 60 / 120 giây) giữ nguyên và unref
{
  const realRandom = Math.random;
  Math.random = () => 0.5;                                                                  // video-run.js giữ Math.random lúc được tạo → nghỉ = 10000 + floor(0.5 × 10001) = 25000 ms
  globalThis.setTimeout = (fn, ms, ...a) => { const quick = ms <= 10_000 || ms === 15_000 || (ms === 90_000 && !holdBatchPause); const h = realST(fn, quick ? 5 : ms, ...a); if (!quick) h.unref?.(); return h; };
  try { await import("../background.js"); } finally { globalThis.setTimeout = realST; Math.random = realRandom; }
}
assert.equal(typeof bgListener, "function");

const SELLER_SENDER = (tabId, url) => ({ tab: { id: tabId, url } });
const toBackground = (msg, sender) => new Promise((resolve) => {
  const r = bgListener(clone(msg), sender, (x) => resolve(clone(x)));
  if (r !== true) resolve(undefined);
});
const bg = (msg, tabId = 1, url = LIST) => toBackground(msg, SELLER_SENDER(tabId, url));
const status = () => bg({ type: "SELLER_VIDEO_GET" });

// ── Seller Centre giả ──
const makeWorld = ({ saveCode = 0, lastSaveFails = false } = {}) => {
  const w = { shopId: 7, live: new Map(), drafts: new Map(), clicks: [], saves: [], assigned: [], nextId: 46_000_000_000, saveCode, draftReads: 0, infoDraftCalls: 0 };
  w.addLive = (id, sku, videos = 0, extra = {}) => w.live.set(id, { id, sku, videos, ...extra });
  w.addDraft = (id, sku, flag = 31) => w.drafts.set(id, { id, sku, flag });
  w.seller = async (url) => {
    const u = new URL(url);
    const ok = (data) => ({ code: 0, message: "succ", data });
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: w.shopId, name: "shop7" });
    if (u.pathname.endsWith("/search_product_list")) return ok({ products: [...w.live.values()].map((p) => ({ id: p.id, name: `SP ${p.id}`, parent_sku: p.sku })), page_info: { cursor: "", total: w.live.size } });
    if (u.pathname.endsWith("/search_need_optimized_product_list")) {
      const rows = [...w.live.values()].map((p) => ({
        id: p.id, name: `SP ${p.id}`, parent_sku: p.sku,
        content_quality: { task_list: [{ id: 25, name: "video_include", finished: (p.videos ?? 0) > 0 }] },
      }));
      return ok({ products: rows, page_info: { cursor: "", total: rows.length } });
    }
    if (u.pathname.endsWith("/get_draft_product_list")) {
      w.draftReads++;
      const rows = [...w.drafts.values()].map((d) => ({ id: d.id, name: `Nháp ${d.id}`, parent_sku: d.sku, validation_flag: d.flag }));
      return u.searchParams.get("page_number") === "1" ? ok({ products: rows, page_info: { total: rows.length } }) : ok({ products: [], page_info: { total: rows.length } });
    }
    if (u.pathname === "/api/v3/product/get_product_info") {
      const id = Number(u.searchParams.get("product_id"));
      if (u.searchParams.get("is_draft") === "true") w.infoDraftCalls++;
      const p = u.searchParams.get("is_draft") === "true" ? w.drafts.get(id) : w.live.get(id);
      if (!p) return { code: 1, message: "not found" };
      return ok({ product_info: { parent_sku: p.sku, video_list: Array.from({ length: p.videos ?? 0 }, (_, i) => ({ vid: `v${i}` })) } });
    }
    throw new Error(`URL lạ ${url}`);
  };
  return w;
};

// ── Trang sửa SP giả (DOM của ô video) + "trang" (main world) ──
class FakeFile { constructor(parts, name, opts) { this.parts = parts; this.name = name; this.type = opts?.type; } }
class FakeDataTransfer { constructor() { this.files = []; this.items = { add: (f) => { this.files = [f]; } }; } }
class FakeEvent { constructor(type, init) { this.type = type; this.bubbles = init?.bubbles === true; } }

const makeEditDom = (world, route, pageCtx, opts = {}) => {
  const s = { assigned: false, confirmed: false, modalCalls: 0, durationCalls: 0, bidModalOpen: false, unstickStage: 0, log: [] };
  const spId = Number(route.path.match(/(\d+)$/)?.[1]);
  const bidEligible = route.kind === "live" && world.live.get(spId)?.bidEligible === true;
  const el = (extra) => Object.defineProperties({ disabled: false, textContent: "", getClientRects: () => [{}], getAttribute: () => null }, Object.getOwnPropertyDescriptors(extra));
  const input = el({ files: null, dispatchEvent: (e) => { s.assigned = true; world.assigned.push({ route: route.path, file: input.files[0].name, type: input.files[0].type, change: e.type, bubbles: e.bubbles, len: input.files[0].parts[0].length }); } });
  const confirmBtn = el({ textContent: "Xác nhận", click: () => { s.confirmed = true; s.log.push("confirm"); } });
  const modal = el({ textContent: "Chỉnh sửa Video Xác nhận", querySelectorAll: () => [confirmBtn] });
  const done = () => s.confirmed && s.durationCalls >= 3;
  const fireSaveFetch = () => {
    if (world.noResponse) return;                                                   // nút bấm được nhưng trang không phát request nào
    const path = route.kind === "live" ? "/api/v3/product/update_product_info" : "/api/v3/product/publish_product";
    pageCtx.window.fetch(`${ORIGIN}${path}?SPC_CDS=zzz`, { method: "POST", body: JSON.stringify({ secret: "BODY" }), headers: { "x-sap-sec": "HDR" } });
  };
  const button = (label, kindWanted) => el({
    textContent: label,
    get disabled() { return !done() || (opts.gatedUnstick === true && s.unstickStage < 2); },
    click: () => {
      world.clicks.push({ route: route.path, label });
      if (route.kind !== kindWanted) return;
      s.log.push(`save:${label}`);
      if (bidEligible && label === "Cập nhật") {
        s.bidModalOpen = true;
        return;
      }
      fireSaveFetch();
    },
  });
  const saveOnlyModalBtn = el({
    tagName: "BUTTON",
    className: "eds-button eds-button--normal",
    textContent: "Chỉ cập nhật giá gốc",
    click: () => {
      world.clicks.push({ route: route.path, label: "Chỉ cập nhật giá gốc" });
      s.log.push("save:Chỉ cập nhật giá gốc");
      s.bidModalOpen = false;
      fireSaveFetch();
    },
  });
  const saveAndBidModalBtn = el({
    tagName: "BUTTON",
    className: "eds-button eds-button--primary eds-button--normal",
    textContent: "Cập nhật & Đấu giá",
    click: () => {
      world.clicks.push({ route: route.path, label: "Cập nhật & Đấu giá" });
    },
  });
  const bidModalBox = el({
    tagName: "DIV",
    className: "eds-modal__box",
    textContent: "Bạn đã sẵn sàng tham gia\nĐấu Giá Rẻ Vô Địch? Chỉ cập nhật giá gốc Cập nhật & Đấu giá",
    contains: (node) => node === saveOnlyModalBtn || node === saveAndBidModalBtn,
    querySelector: (sel) => (sel === ".bid-confirm-content" ? el({ textContent: "bid-confirm" }) : null),
    querySelectorAll: (sel) => (sel === "button" ? [saveOnlyModalBtn, saveAndBidModalBtn] : []),
  });
  const barCancelBtn = el({ tagName: "BUTTON", className: "eds-button eds-button--normal eds-button--xl-large", textContent: "Hủy", click: () => world.clicks.push({ route: route.path, label: "Hủy" }) });
  const barHideBtn = el({ tagName: "BUTTON", className: "eds-button eds-button--normal eds-button--xl-large", textContent: "Ẩn", click: () => world.clicks.push({ route: route.path, label: "Ẩn" }) });
  const barUpdateBtn = button("Cập nhật", "live");
  const barBidBtn = el({
    tagName: "BUTTON",
    className: "eds-button eds-button--primary eds-button--normal eds-button--xl-large",
    textContent: "Cập nhập & Đấu giá",
    get disabled() { return !done(); },
    click: () => world.clicks.push({ route: route.path, label: "Cập nhập & Đấu giá" }),
  });
  const buttonBar = el({
    tagName: "DIV",
    className: "product-detail-button-container",
    querySelectorAll: (sel) => (sel === "button" ? [barCancelBtn, barHideBtn, barUpdateBtn, barBidBtn] : []),
  });
  const block = {
    get textContent() { return done() ? "00:18" : s.confirmed ? "Đang xử lý" : "Thêm video"; },
    querySelector: (sel) => (sel === ".video-duration" && done() ? el({ textContent: "00:18" }) : null),
    querySelectorAll: () => [],                                                       // không có phần tử tiến độ / lớp phủ
  };
  const document = {
    querySelector: (sel) => {
      if (sel === ".video-manager input[type=file][accept=\"video/mp4\"]") return opts.gatedUnstick === true && s.unstickStage < 1 ? null : input;
      if (sel === ".video-manager") return block;
      if (sel === ".video-manager .video-duration") { if (s.confirmed) s.durationCalls++; return done() ? el({ textContent: "00:18" }) : null; }
      if (bidEligible && sel === ".product-detail-button-container") return buttonBar;
      return null;
    },
    querySelectorAll: (sel) => {
      if (sel === ".eds-modal") { if (s.assigned && !s.confirmed) { s.modalCalls++; return s.modalCalls >= 2 ? [modal] : []; } return []; }
      if (sel === ".eds-modal__box") return bidEligible && s.bidModalOpen ? [bidModalBox] : [];
      if (sel === "button") {
        if (bidEligible) return [barCancelBtn, barHideBtn, barUpdateBtn, barBidBtn, ...(s.bidModalOpen ? [saveOnlyModalBtn, saveAndBidModalBtn] : [])];
        return [button("Cập nhật", "live"), button("Hiển thị", "draft"), el({ textContent: "Lưu & Ẩn", click: () => world.clicks.push({ route: route.path, label: "Lưu & Ẩn" }) })];
      }
      return [];
    },
  };
  return { s, document };
};

const makeFloatDom = () => {
  const els = new Map();
  const mk = () => { const h = {}; return { style: {}, hidden: false, disabled: false, textContent: "", value: "", innerHTML: "", addEventListener(t, f) { h[t] = f; }, click: () => h.click?.(), focus() {}, appendChild() {} }; };
  const root = { innerHTML: "", querySelector: (sel) => { if (!els.has(sel)) els.set(sel, mk()); return els.get(sel); } };
  return { host: { ...mk(), attachShadow: () => root }, el: (sel) => root.querySelector(sel) };
};

/** Nạp một trang Seller Centre mới ở tab `tabId`: page-bridge (main world) + sync-core + content (isolated) chung bus postMessage. */
const pages = [];
const loadPage = (world, tabId, url, override = null, opts = {}) => {
  const posted = [];
  const u = new URL(url);
  const route = { path: u.pathname, kind: u.pathname.startsWith("/portal/product/unpublished/") ? "draft" : "live" };
  const listeners = [];
  const attach = (w) => {
    const self = vm.runInContext("globalThis", w);
    w.location = Object.assign(w.location ?? {}, { origin: ORIGIN });
    w.addEventListener = (type, f) => { if (type === "message") listeners.push({ w, self, f }); };
    w.removeEventListener = (type, f) => { const i = listeners.findIndex((l) => l.w === w && l.f === f); if (i >= 0) listeners.splice(i, 1); };
    w.postMessage = (data) => { posted.push(JSON.parse(JSON.stringify(data))); for (const l of [...listeners]) Promise.resolve().then(() => l.f({ source: l.self, origin: ORIGIN, data })); };
  };
  const pageCtx = vm.createContext({ URL, JSON, Promise, Error, Object, String, Array, WeakMap, AbortController, setTimeout: realST, clearTimeout });
  pageCtx.window = pageCtx;
  pageCtx.location = { href: url };
  // fetch của TRANG: nút lưu thật của Seller Centre gọi cái này; cập nhật thế giới giả
  pageCtx.fetch = async (reqUrl, init = {}) => {
    const p = new URL(reqUrl).pathname;
    const respond = (body, status = 200) => { const r = { status, ok: status === 200, text: async () => JSON.stringify(body) }; r.clone = () => ({ ...r }); return r; };
    world.saves.push({ route: route.path, path: p, body: init.body, headers: init.headers });
    if (world.saveCode !== 0) return respond({ code: world.saveCode, message: "loi" });
    const m = route.path.match(/(\d+)$/);
    const id = Number(m[1]);
    if (route.kind === "live") { const sp = world.live.get(id); sp.videos += 1; return respond({ code: 0, data: { product_id: id } }); }
    const d = world.drafts.get(id);
    world.drafts.delete(id);
    const newId = ++world.nextId;
    world.live.set(newId, { id: newId, sku: d.sku, videos: 1 });
    return respond({ code: 0, data: { product_id: newId } });
  };
  const edit = makeEditDom(world, route, pageCtx, opts);
  const float = makeFloatDom();
  const state = { listener: null, sent: [], logs: [], url, tabId, edit, world, posted, intervals: [], cleared: new Set() };
  const ctx = vm.createContext({
    URL, Date: class FastDate extends Date { static now() { return Date.now() * 40; } }, Math, JSON, Number, String, Array, Object, Set, Error, Promise, encodeURIComponent, File: FakeFile, DataTransfer: FakeDataTransfer, Event: FakeEvent,
    console: { log: (...a) => state.logs.push(a.join(" ")) },
    AbortController,
    setTimeout: (f, ms) => realST(f, ms === 12_000 && opts.fastUnstick ? 150 : ms === 30_000 && shortFetchTimeout ? 50 : ms === 3000 && fastGaps ? 0 : ms >= 2500 ? ms : 0), clearTimeout: (h) => clearTimeout(h), setInterval: (f, ms) => { state.intervals.push({ f, ms }); return state.intervals.length; }, clearInterval: (id) => { state.cleared.add(id); },
    fetch: (reqUrl, init) => {
      world.fetchLog?.push([new URL(reqUrl).pathname, Boolean(init?.signal)]);          // có AbortController (signal) hay không
      if (world.hangInfo?.(reqUrl)) return new Promise((_, reject) => { init?.signal?.addEventListener("abort", () => reject(Object.assign(new Error("The operation was aborted"), { name: "AbortError" }))); });   // treo tới khi bị huỷ
      const r = world.seller(reqUrl);
      return r.then((json) => ({ ok: true, status: 200, json: async () => json }));
    },
    navigator: { clipboard: { writeText: async (t) => { state.clipboard = t; } } },
    document: { ...(opts.hidden ? { hidden: true } : {}), body: float.host, createElement: () => float.host, querySelector: edit.document.querySelector, querySelectorAll: edit.document.querySelectorAll },
    localStorage: { getItem: () => null }, sessionStorage: { getItem: () => null, setItem() {}, removeItem() {} },
    location: { pathname: u.pathname, href: url, reload() {} },
    chrome: {
      runtime: {
        sendMessage: async (msg) => { state.sent.push(msg.type); let o = override?.(msg); if (typeof o?.then === "function") o = await o; if (o !== undefined) return clone(o); return toBackground(msg, SELLER_SENDER(tabId, url)); },
        onMessage: { addListener: (f) => { state.listener = f; } },
      },
    },
  });
  ctx.globalThis = ctx;
  attach(ctx);
  attach(pageCtx);
  if (!opts.noBridge) vm.runInContext(BRIDGE, pageCtx);          // noBridge: tab chưa F5 sau khi cập nhật extension
  vm.runInContext(planCap ? CORE.replace("maxPlanItems: 100,", `maxPlanItems: ${planCap},`) : CORE, ctx);          // planCap: trần SP mỗi đợt nhỏ lại để test chuỗi nhiều đợt không cần 100+ SP
  vm.runInContext(CONTENT, ctx);
  state.call = (msg) => new Promise((resolve) => state.listener(clone(msg), {}, (r) => resolve(clone(r))));
  state.float = float;
  pages.push(state);
  return state;
};

/** Mỗi lần background chuyển tab = trình duyệt nạp trang mới (content mới chạy HELLO). */
const startBrowser = (world, tabId = 1) => {
  navs.length = 0;
  onNavigate = (tid, url) => { setImmediate(() => { if (tid === tabId) current = loadPage(world, tabId, url, pageOverride?.(url)); }); };
};
let current = null;
let planCap = null;                                                                        // số SP tối đa mỗi đợt lập kế hoạch (null = 100 như thật)
let fastGaps = false;                                                                      // true: nghỉ 3 giây giữa các lần kiểm lại video chạy ngay
let shortFetchTimeout = false;                                                            // true: hạn 30 giây của fetch bước gắn video chạy ở 50 ms (test timeout)
let pageOverride = null;                                                                  // (url) → override sendMessage của trang mới nạp (null = không)

const resetAll = async () => {
  local.m.clear();
  session.m.clear();
  net.planCalls.length = net.fileCalls.length = net.hubCalls.length = 0;
  net.knownByShop.clear();
  net.planFor = null; net.fileStatus = 200; net.appDown = false;
  pages.length = 0;
  navs.length = 0;
  onNavigate = null;
  pageOverride = null;
  shortFetchTimeout = false;
  fastGaps = false;
  planCap = null;
  holdBatchPause = false;
  await local.set({ hubSettings: { url: "https://hub.test", token: "tok-hub" }, appSettings: { port: 18123 } });
  // kết thúc lượt còn sót của test trước
  await toBackground({ type: "SELLER_VIDEO_STOP" }, SELLER_SENDER(1, LIST));
  await sleepReal(20);
};

const finished = () => until(async () => (await status()).active === false, "lượt gắn video kết thúc", 30_000);
const SAVE_LABELS = (world) => world.clicks.filter((c) => c.label !== "Lưu & Ẩn").map((c) => `${c.route}:${c.label}`);

test("THÔNG SUỐT: kế hoạch → xác nhận → 2 SP đang bán qua nhiều lần chuyển trang → hết lượt về danh sách + đồng bộ Hub + báo cáo + nhả khoá; đúng nút Cập nhật, đúng token / cổng, đúng thứ tự tab; bản nháp không đọc", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1");
  world.addLive(1002, "B2");
  world.addLive(1003, "B3", 1);                                                      // đã có video → kế hoạch bỏ qua
  world.addLive(1004, "");                                                           // không SKU
  world.addDraft(2002, "B2-nhap");                                                   // bản nháp không vào kế hoạch
  world.addDraft(2005, "B5", 15);
  startBrowser(world);
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);

  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(prep.ok, true, prep.error);
  assert.equal(world.draftReads, 0);
  assert.equal(world.infoDraftCalls, 0);
  assert.equal(prep.summary.text.split("\n")[0], "Sẽ gắn video cho 2 SP đang bán của shop7 (shop_id 7); bỏ qua 2.");
  assert.deepEqual(net.planCalls.map((c) => [c.port, c.token, c.body.shopId, c.body.items.map((i) => [i.productId, i.sku, i.kind])]), [
    ["18123", "tok-hub", 7, [[1001, "B1", "live"], [1002, "B2", "live"], [1003, "B3", "live"]]],                  // chỉ ứng viên SP đang bán, cổng + token đúng
  ]);
  const lines = await list.call({ type: "SELLER_VIDEO_LABELS", which: "skipped" });
  assert.deepEqual(lines.lines.sort(), ["B3\tđã có video", "SP 1004\tkhông có SKU"].sort());
  assert.equal((await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: "p0-sai" })).ok, false);       // planId không khớp kế hoạch hiện tại → từ chối
  const go = await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep.summary.planId });
  assert.equal(go.ok, true, go.error);
  assert.match(go.text, /Đã bắt đầu gắn video cho 2 SP/);
  assert.equal((await bg({ type: "SELLER_LOCK_ACQUIRE", kind: "sync" }, 2)).ok, false);                 // khoá chung đã do background giữ

  await finished();
  await until(() => net.hubCalls.length >= 1, "đồng bộ Hub cuối lượt");
  await sleepReal(30);

  assert.equal(world.live.get(1001).videos, 1);
  assert.equal(world.live.get(1002).videos, 1);
  assert.equal(world.live.get(1003).videos, 1);
  assert.equal(world.drafts.size, 2);                                                // bản nháp không bị gắn / không bị đăng
  assert.deepEqual(navs.map((n) => n[1]), [`${ORIGIN}/portal/product/1001`, `${ORIGIN}/portal/product/1002`, LIST]);
  assert.deepEqual(SAVE_LABELS(world), ["/portal/product/1001:Cập nhật", "/portal/product/1002:Cập nhật"]);
  assert.equal(world.clicks.some((c) => c.label === "Lưu & Ẩn"), false);
  assert.deepEqual(world.assigned.map((a) => [a.route, a.file, a.type, a.change, a.bubbles, a.len]), [
    ["/portal/product/1001", "B1.mp4", "video/mp4", "change", true, BYTES.length], ["/portal/product/1002", "B2.mp4", "video/mp4", "change", true, BYTES.length]]);
  assert.deepEqual(net.fileCalls.map((c) => [c.port, c.token, c.shopId, c.itemId]), [["18123", "tok-hub", "7", "901001"], ["18123", "tok-hub", "7", "901002"]]);
  const logs = pages.flatMap((p) => p.logs).filter((l) => l.includes("gắn video lưu"));
  assert.equal(logs.length, 2);
  assert.match(logs[0], /^\[seller-sync\] gắn video lưu: POST \/api\/v3\/product\/update_product_info HTTP 200 code 0 product_id 1001$/);
  assert.match(logs[1], /^\[seller-sync\] gắn video lưu: POST \/api\/v3\/product\/update_product_info HTTP 200 code 0 product_id 1002$/);
  // Hub nhận ảnh chụp đồng bộ lúc cuối (qua background, token Hub)
  assert.equal(net.hubCalls.length >= 1, true);
  assert.deepEqual([net.hubCalls[0].path, net.hubCalls[0].token], ["/api/seller-shops/7/sync", "tok-hub"]);
  // báo cáo từ background, còn sau khi chuyển trang; khoá đã nhả
  const st = await status();
  assert.equal(st.active, false);
  assert.match(st.report.text.split("\n")[0], /^✓ Đã gắn 2, lỗi 0, bỏ qua 2$/);
  assert.match(st.report.text, /Đã đồng bộ shop7/);
  const acq = await bg({ type: "SELLER_LOCK_ACQUIRE", kind: "sync" }, 2);
  assert.equal(acq.ok, true);
  await bg({ type: "SELLER_LOCK_RELEASE", token: acq.token }, 2);
});

test("trang KHÔNG phải trang đang chờ không bị động vào: trong lúc lượt chạy, trang sửa của SP khác / danh sách / tab khác nạp lên → HELLO trả none, ô video không bị gán gì, không bấm nút nào", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1");
  world.addLive(1002, "B2");
  navs.length = 0;
  onNavigate = null;                                                                  // KHÔNG tự nạp trang: test tự điều khiển
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal((await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep.summary.planId })).ok, true);
  await until(() => navs.length === 1, "chuyển sang trang SP đầu");
  assert.equal(navs[0][1], `${ORIGIN}/portal/product/1001`);
  const stray = [
    loadPage(world, 1, `${ORIGIN}/portal/product/1002`),                              // SP khác (không phải SP đang chờ)
    loadPage(world, 1, `${ORIGIN}/portal/product/unpublished/1001`),                  // đúng id nhưng trang bản nháp
    loadPage(world, 1, LIST),                                                         // danh sách
    loadPage(world, 2, `${ORIGIN}/portal/product/1001`),                              // đúng URL nhưng TAB khác
  ];
  await sleepReal(150);
  for (const p of stray) {
    assert.equal(world.assigned.length, 0, p.url);
    assert.equal(p.sent.includes("SELLER_VIDEO_FILE_INFO"), false, p.url);
  }
  assert.equal(world.clicks.length, 0);
  assert.equal((await status()).phase, "navigating");
  // trang đúng thì được làm việc
  startBrowser(world);
  const real = loadPage(world, 1, `${ORIGIN}/portal/product/1001`);
  await until(() => world.assigned.length === 1, "SP đúng được gán file");
  assert.equal(world.assigned[0].route, "/portal/product/1001");
  void real;
  await toBackground({ type: "SELLER_VIDEO_STOP" }, SELLER_SENDER(1, LIST));
  await finished();
});

test("lỗi lưu (response code ≠ 0): SP đó báo lỗi kèm lý do, KHÔNG kiểm video / không coi là đã gắn; 3 SP lỗi liên tiếp → tự dừng 'nghi giao diện Shopee đổi'; báo cáo có SKU + lý do; khoá nhả", async () => {
  await resetAll();
  const world = makeWorld({ saveCode: 1000100 });
  for (let i = 1; i <= 5; i++) world.addLive(1000 + i, `B${i}`);
  startBrowser(world);
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(prep.summary.count, 5);
  await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep.summary.planId });
  await finished();
  await sleepReal(30);
  const st = await status();
  assert.match(st.report.text, /^✗ Đã gắn 0, lỗi 3, bỏ qua 0; chưa làm 2 SP\nDừng: 3 SP lỗi liên tiếp — nghi giao diện Shopee đổi\n• B1: lưu không thành công: Shopee trả HTTP 200, code 1000100 \(\/api\/v3\/product\/update_product_info\)/);
  assert.equal([...world.live.values()].every((p) => p.videos === 0), true);          // không có video nào được ghi nhận
  assert.deepEqual(navs.map((n) => n[1]), [`${ORIGIN}/portal/product/1001`, `${ORIGIN}/portal/product/1002`, `${ORIGIN}/portal/product/1003`, LIST]);   // không sang SP 4, 5
  await until(() => net.hubCalls.length >= 1, "đồng bộ Hub");                         // đã bấm lưu (kể cả lỗi) → vẫn đồng bộ lại để Hub thấy trạng thái thật
  assert.equal((await bg({ type: "SELLER_LOCK_ACQUIRE", kind: "sync" }, 2)).ok, true);
});

test("app Shopee Upload không chạy / sai cổng: lập kế hoạch báo 'Chưa mở app Shopee Upload / sai cổng', không có kế hoạch để xác nhận; token / tab ngoài Seller Centre bị từ chối", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1");
  onNavigate = null;
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  net.appDown = true;
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(prep.ok, false);
  assert.match(prep.error, /Chưa mở app Shopee Upload \/ sai cổng \(127\.0\.0\.1:18123\)/);
  const go = await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: "x" });
  assert.equal(go.ok, false);
  assert.match(go.error, /quá hạn \(3 phút\) hoặc chưa có/);
  net.appDown = false;
  await local.set({ appSettings: {} });                                                // không cấu hình cổng → 17890
  const again = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(again.ok, true, again.error);
  assert.equal(net.planCalls.at(-1).port, "17890");
  await local.set({ hubSettings: { url: "https://hub.test", token: "" } });            // chưa có token → không gọi app
  const calls = net.planCalls.length;
  const noToken = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(noToken.ok, false);
  assert.match(noToken.error, /token/i);
  assert.equal(net.planCalls.length, calls);
  // tin từ trang KHÔNG phải Seller Centre (hoặc không có tab) bị từ chối ở background
  const evil = { tab: { id: 9, url: "https://evil.example/x" } };
  const validPlan = { shopId: 7, shopName: "s", items: [{ productId: 1001, sku: "B1", kind: "live", name: "n", itemIdGoc: 901001, bytes: 100 }], skipped: [] };
  assert.notEqual((await toBackground({ type: "SELLER_VIDEO_START", plan: validPlan }, evil))?.ok, true);   // kế hoạch HỢP LỆ nhưng từ trang ngoài Seller Centre: không bắt đầu lượt
  const free = await bg({ type: "SELLER_LOCK_ACQUIRE", kind: "sync" }, 2);
  assert.equal(free.ok, true);                                                                              // và không giữ khoá
  await bg({ type: "SELLER_LOCK_RELEASE", token: free.token }, 2);
  for (const msg of [{ type: "SELLER_VIDEO_PLAN", shopId: 7, items: [] }, { type: "SELLER_VIDEO_START", plan: {} }, { type: "SELLER_VIDEO_FILE_INFO", index: 0 }, { type: "SELLER_VIDEO_STOP" }]) {
    const r = await toBackground(msg, evil);
    assert.notEqual(r?.ok, true, msg.type);
  }
  assert.deepEqual(await toBackground({ type: "SELLER_VIDEO_HELLO" }, evil), { action: "none" });
  assert.deepEqual(await toBackground({ type: "SELLER_VIDEO_HELLO" }, {}), { action: "none" });
  assert.equal(net.planCalls.length, calls);
});

test("content: nút nổi có khối Video đúng chỗ (sau Bản nháp, trước Vùng nguy hiểm), Xác nhận mới chạy; đang có lượt thì nút 'Gắn video' khoá và hiện 'Dừng gắn video'; Dừng từ tab bất kỳ", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1");
  world.addLive(1002, "B2");
  onNavigate = null;
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal((await list.call({ type: "SELLER_VIDEO_STATUS" })).pending.planId, prep.summary.planId);
  await list.call({ type: "SELLER_VIDEO_CANCEL" });
  assert.equal((await list.call({ type: "SELLER_VIDEO_STATUS" })).pending, null);
  assert.equal((await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep.summary.planId })).ok, false);   // đã huỷ → không chạy
  assert.equal(world.clicks.length + world.assigned.length + navs.length, 0);
  const p2 = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: p2.summary.planId });
  const st = await list.call({ type: "SELLER_VIDEO_STATUS" });
  assert.deepEqual([st.running, st.report], [true, null]);
  assert.match(st.progress, /Gắn video: SP 1\/2 — B1/);
  const second = await list.call({ type: "SELLER_VIDEO_PREPARE" });                      // đang có lượt: không lập kế hoạch mới
  assert.equal(second.ok, false);
  assert.match(second.error, /đang có lượt gắn video chạy/);
  const sync = await list.call({ type: "SELLER_SYNC_RUN" });                             // đồng bộ cũng bị khoá chung chặn
  assert.equal(sync.ok, false);
  assert.match(sync.error, /gắn video/);
  const stop = await toBackground({ type: "SELLER_VIDEO_STOP" }, SELLER_SENDER(2, LIST));  // Dừng từ TAB KHÁC
  assert.equal(stop.ok, true);
  await finished();
  assert.equal((await list.call({ type: "SELLER_VIDEO_STATUS" })).running, false);
});

test("lớp chặn thứ hai ở content: dù background (giả) giao việc cho một trang KHÔNG phải trang sửa của SP đó (hoặc tab đang bận / việc sai dạng), content không gán file, không tải video, không bấm gì — và BÁO RESULT failed kèm lý do (không im lặng)", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1");
  const job = { productId: 1001, sku: "B1", kind: "live", name: "n", itemIdGoc: 901001, bytes: BYTES.length, durationSec: 18 };
  const results = [];
  const stub = (work) => (msg) => {
    if (msg.type === "SELLER_VIDEO_HELLO") return work;
    if (msg.type === "SELLER_VIDEO_RESULT") { results.push(msg); return { ok: true, ignored: true }; }
    return undefined;
  };
  for (const wrongUrl of [`${ORIGIN}/portal/product/1002`, `${ORIGIN}/portal/product/unpublished/1001`, LIST]) {
    results.length = 0;
    const page = loadPage(world, 1, wrongUrl, stub({ action: "work", index: 0, shopId: 7, job }));
    await sleepReal(80);
    assert.equal(world.assigned.length, 0, wrongUrl);
    assert.equal(world.clicks.length, 0, wrongUrl);
    for (const t of ["SELLER_VIDEO_FILE_INFO", "SELLER_VIDEO_FILE_CHUNK", "SELLER_VIDEO_PHASE"]) assert.equal(page.sent.includes(t), false, `${wrongUrl} ${t}`);
    // đã được giao việc mà không làm được → KHÔNG im lặng: báo RESULT failed kèm lý do (không thì lượt chỉ biết sau khi hết hạn canh trang)
    assert.equal(results.length, 1, wrongUrl);
    assert.deepEqual([results[0].index, results[0].status, results[0].clicked], [0, "failed", false], wrongUrl);
    assert.match(results[0].reason, /^trang không phải trang sửa của SP này \(đang ở \/portal\/product\//, wrongUrl);
  }
  // job hỏng (thiếu itemIdGoc / shopId lạ) cũng không làm, và cũng báo failed
  results.length = 0;
  const bad = loadPage(world, 1, `${ORIGIN}/portal/product/1001`, stub({ action: "work", index: 0, shopId: 7, job: { ...job, itemIdGoc: undefined } }));
  await sleepReal(80);
  assert.equal(bad.sent.includes("SELLER_VIDEO_FILE_INFO"), false);
  assert.equal(world.assigned.length, 0);
  assert.deepEqual(results.map((r) => [r.index, r.status, r.reason]), [[0, "failed", "background giao việc sai dạng (thiếu SP / shop) — không làm"]]);
  // tab đang BẬN việc khác (đang đồng bộ) khi được giao việc: báo failed 'đang bận' (không im lặng), không gán file
  results.length = 0;
  let releaseHello;
  const helloGate = new Promise((r) => { releaseHello = r; });
  const held = [];
  const busyPage = loadPage(world, 1, `${ORIGIN}/portal/product/1001`, (msg) => {
    if (msg.type === "SELLER_VIDEO_HELLO") return helloGate;                                // giao việc chỉ khi test cho phép
    if (msg.type === "SELLER_SYNC_COOKIES") { const p = new Promise((r) => { held.push(r); }); return p; }   // giữ việc đồng bộ dở dang → cờ busy của tab bật
    if (msg.type === "SELLER_VIDEO_RESULT") { results.push(msg); return { ok: true, ignored: true }; }
    return undefined;
  });
  await sleepReal(40);
  const runP = busyPage.call({ type: "SELLER_SYNC_RUN" });
  await sleepReal(40);
  assert.ok(held.length >= 1, "việc đồng bộ phải đang chạy dở (đang chờ cookie)");
  releaseHello({ action: "work", index: 0, shopId: 7, job });
  await until(() => results.length === 1, "báo failed vì đang bận");
  assert.deepEqual([results[0].index, results[0].status], [0, "failed"]);
  assert.match(results[0].reason, /^tab đang bận việc khác/);
  assert.equal(world.assigned.length, 0);
  assert.equal(busyPage.sent.includes("SELLER_VIDEO_FILE_INFO"), false);
  for (const r of held) r({ cds: null });
  await runP.catch(() => {});
});

test("trang đã bấm lưu rồi bị chuyển đi (background ở giai đoạn 'saving') → trang mới nhận 'verify': kiểm lại bằng get_product_info rồi báo kết quả; không gán file lần nữa", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1", 1);                                                       // lần lưu trước đã thành công: SP đã có video
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  // dựng trạng thái lượt trực tiếp qua background: bắt đầu, nhận việc, báo 'saving', rồi "trang chết"
  const plan = { shopId: 7, shopName: "shop7", items: [{ productId: 1001, sku: "B1", kind: "live", name: "n", itemIdGoc: 901001, bytes: BYTES.length }], skipped: [] };
  assert.equal((await bg({ type: "SELLER_VIDEO_START", plan })).ok, true);
  await until(() => navs.length === 1, "chuyển sang trang SP");
  onNavigate = null;
  const hello = await bg({ type: "SELLER_VIDEO_HELLO" }, 1, `${ORIGIN}/portal/product/1001`);
  assert.equal(hello.action, "work");
  assert.equal((await bg({ type: "SELLER_VIDEO_PHASE", index: 0, phase: "saving", savedProductId: 1001 }, 1, `${ORIGIN}/portal/product/1001`)).ok, true);
  startBrowser(world);
  loadPage(world, 1, LIST);                                                           // trang mới (danh sách): HELLO → verify
  await finished();
  await sleepReal(30);
  const st = await status();
  assert.match(st.report.text.split(String.fromCharCode(10))[0], /^✓ Đã gắn 1, lỗi 0, bỏ qua 0$/);
  assert.equal(world.assigned.length, 0);                                             // không gán lại file
  assert.equal(world.clicks.length, 0);
  void list;
});

test("nút nổi / HELLO chỉ ở khu SP: trang ngoài /portal/product (đơn hàng…) không hỏi background về gắn video", async () => {
  await resetAll();
  const world = makeWorld();
  const other = loadPage(world, 1, `${ORIGIN}/portal/sale/order`);
  const inArea = loadPage(world, 1, LIST);
  await sleepReal(60);
  assert.equal(other.sent.includes("SELLER_VIDEO_HELLO"), false);
  assert.equal(inArea.sent.includes("SELLER_VIDEO_HELLO"), true);
});

test("cầu nối chưa nạp (tab chưa F5): bước báo lỗi 'Cầu nối trong trang chưa nạp', KHÔNG gán file, KHÔNG bấm; ngược lại khi chạy xong thì content TẮT phần nghe của cầu nối (watch off)", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1");
  onNavigate = null;
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep.summary.planId });
  await until(() => navs.length === 1, "chuyển trang");
  const page = loadPage(world, 1, `${ORIGIN}/portal/product/1001`, null, { noBridge: true });
  await until(() => page.sent.includes("SELLER_VIDEO_RESULT"), "báo kết quả", 10_000);
  assert.equal(world.assigned.length, 0);
  assert.equal(world.clicks.length, 0);
  assert.equal(page.sent.includes("SELLER_VIDEO_FILE_INFO"), false);
  await until(async () => (await status()).active === false, "lượt kết thúc");
  const errs = await bg({ type: "SELLER_VIDEO_LABELS", which: "errors" });
  assert.deepEqual(errs.lines, ["B1"+String.fromCharCode(9)+"Cầu nối trong trang chưa nạp — F5 tab Seller Centre rồi chạy lại"]);
  // có cầu nối: sau bước, content gửi watch off (không để cầu nối nghe mãi)
  await resetAll();
  const w2 = makeWorld();
  w2.addLive(1001, "B1");
  onNavigate = null;
  const l2 = loadPage(w2, 1, LIST);
  await sleepReal(20);
  const p2 = await l2.call({ type: "SELLER_VIDEO_PREPARE" });
  await l2.call({ type: "SELLER_VIDEO_CONFIRM", planId: p2.summary.planId });
  await until(() => navs.length === 1, "chuyển trang");
  const ok = loadPage(w2, 1, `${ORIGIN}/portal/product/1001`);
  await until(() => ok.sent.includes("SELLER_VIDEO_RESULT"), "báo kết quả", 10_000);
  const watches = ok.posted.filter((m) => m.kind === "watch").map((m) => m.on);
  assert.deepEqual(watches, [true, false]);
  await toBackground({ type: "SELLER_VIDEO_STOP" }, SELLER_SENDER(1, LIST));
});

test("SKU trùng nhiều SP đang bán: cả hai bị bỏ qua, không gắn cái nào, không gọi app cho chúng, báo cáo ghi lý do; bản nháp cùng SKU không tham gia", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "DUP");
  world.addLive(1002, "DUP");
  world.addDraft(2002, "DUP");
  world.addLive(1003, "B3");
  startBrowser(world);
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(world.draftReads, 0);
  assert.equal(prep.summary.count, 1);
  assert.deepEqual(net.planCalls.at(-1).body.items.map((i) => i.sku), ["B3"]);
  const lines = await list.call({ type: "SELLER_VIDEO_LABELS", which: "skipped" });
  assert.deepEqual(lines.lines.sort(), ["DUP\tSKU trùng nhiều SP trên shop", "DUP\tSKU trùng nhiều SP trên shop"]);
  await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep.summary.planId });
  await finished();
  await sleepReal(30);
  assert.deepEqual([world.live.get(1001).videos, world.live.get(1002).videos, world.drafts.has(2002), world.live.get(1003).videos], [0, 0, true, 1]);
  assert.deepEqual(world.assigned.map((a) => a.file), ["B3.mp4"]);
});

// ══ Sửa sau nghiệm thu / phản biện GĐ11b: content nối dây BEAT / PHASE vào bước ═══════════════════════════════════════════════════════

/** Bắn lần lượt từng nhịp 10 giây của trang (trang còn nhịp khác, vd kiểm yêu cầu xoá) và trả id của nhịp đã gửi một tin BEAT vào `beats`. */
const fireBeatInterval = async (page, beats) => {
  const before = beats.length;
  for (let attempt = 0; attempt < 40; attempt++) {                                                  // nhịp của việc đồng bộ / kiểm lại có thể chưa được bật ngay
    for (let i = 0; i < page.intervals.length; i++) {
      if (page.intervals[i].ms !== 10_000) continue;
      page.intervals[i].f();
      await sleepReal(30);
      if (beats.length > before) return i + 1;
    }
    await sleepReal(50);
  }
  throw new Error("không nhịp 10 giây nào của trang gửi BEAT");
};

const startOneLive = async (world) => {
  startBrowser(world);
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(prep.ok, true, prep.error);
  assert.equal((await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep.summary.planId })).ok, true);
};
const EDIT_1001 = `${ORIGIN}/portal/product/1001`;

test("BEAT bị background từ chối (ok:false) giữa lúc đang làm: content dừng bước — KHÔNG gán file, KHÔNG bấm lưu — và báo RESULT failed 'lượt đã kết thúc / mất khoá'", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1");
  pageOverride = (url) => (url !== EDIT_1001 ? undefined : (msg) => {
    if (msg.type === "SELLER_VIDEO_FILE_INFO") {
      return (async () => {                                                            // đang tải video: nhịp BEAT 10 giây đến hạn và bị từ chối
        const edit = pages.find((p) => p.url === EDIT_1001);
        for (const i of edit.intervals.filter((x) => x.ms === 10_000)) i.f();
        await sleepReal(30);
      })();
    }
    if (msg.type === "SELLER_VIDEO_BEAT") return { ok: false };
    return undefined;
  });
  await startOneLive(world);
  await finished();
  await sleepReal(30);
  assert.equal(world.assigned.length, 0, "không được gán file khi lượt đã mất");
  assert.equal(world.clicks.length, 0, "không được bấm gì");
  const errs = await bg({ type: "SELLER_VIDEO_LABELS", which: "errors" });
  assert.equal(errs.lines.length, 1);
  assert.match(errs.lines[0], /^B1\tlượt đã kết thúc \/ mất khoá chung/);
  const edit = pages.find((p) => p.url === EDIT_1001);
  assert.deepEqual(edit.posted.filter((m) => m.kind === "watch").map((m) => m.on), [true, false]);   // vẫn tắt phần nghe của cầu nối khi xong
});

test("onPhase('saving') bị background từ chối (ok:false): content KHÔNG bấm nút lưu, báo failed 'không bấm lưu'", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1");
  pageOverride = (url) => (url !== EDIT_1001 ? undefined : (msg) => (msg.type === "SELLER_VIDEO_PHASE" ? { ok: false } : undefined));
  await startOneLive(world);
  await finished();
  await sleepReal(30);
  assert.equal(world.assigned.length, 1, "đã gán file (lượt còn sống tới lúc đó)");
  assert.equal(world.clicks.length, 0, "nhưng KHÔNG được bấm Cập nhật");
  assert.equal(world.saves.length, 0);
  const errs = await bg({ type: "SELLER_VIDEO_LABELS", which: "errors" });
  assert.match(errs.lines[0], /^B1\tlượt đã kết thúc \/ mất khoá chung \(background không nhận báo 'saving'\) — không bấm lưu$/);
});

test("integration: bản nháp bấm 'Hiển thị' mà KHÔNG có response nào (path nút chưa biết / không bắt được) và không kiểm lại được video: 'chưa xác minh' — KHÔNG phải lỗi, không tính vào đếm 3 lỗi → 4 bản nháp đều được làm hết; báo cáo có dòng đếm riêng + danh sách chép", async () => {
  await resetAll();
  fastGaps = true;                                                                  // khoảng nghỉ 3 giây giữa các lần kiểm lại chạy ngay
  const world = makeWorld();
  for (let i = 1; i <= 4; i++) world.addDraft(2000 + i, `D${i}`);
  world.noResponse = true;                                                          // nút 'Hiển thị' của trang không phát request nào mà bridge nghe được
  startBrowser(world);
  loadPage(world, 1, LIST);
  await sleepReal(20);
  // Lập kế hoạch không còn đưa bản nháp; bước gắn thật vẫn nhận việc draft nếu kế hoạch được giao sẵn.
  const plan = { shopId: 7, shopName: "shop7", items: [1, 2, 3, 4].map((i) => ({ productId: 2000 + i, sku: `D${i}`, kind: "draft", name: "n", itemIdGoc: 902000 + i, bytes: BYTES.length })), skipped: [] };
  assert.equal((await bg({ type: "SELLER_VIDEO_START", plan })).ok, true);
  await finished();
  await sleepReal(30);
  const st = await status();
  assert.equal(st.report.text.split("\n")[0], "⚠ Đã gắn 0, lỗi 0, bỏ qua 0, chưa xác minh 4");
  assert.doesNotMatch(st.report.text, /3 SP lỗi liên tiếp/);
  assert.doesNotMatch(st.report.text, /chưa làm/);                                    // đi hết hàng đợi
  assert.equal(st.report.unverified, 4);
  assert.equal((await bg({ type: "SELLER_VIDEO_LABELS", which: "errors" })).lines.length, 0, "không SP nào bị ghi là lỗi");
  const unv = await bg({ type: "SELLER_VIDEO_LABELS", which: "unverified" });
  assert.equal(unv.lines.length, 4);
  for (const l of unv.lines) assert.match(l, /^D\d\tđã bấm Hiển thị, chưa xác minh được video — xem console \/ kiểm lại trên Seller Centre$/);
  assert.equal(SAVE_LABELS(world).length, 4);                                        // đã bấm 'Hiển thị' ở cả 4 bản nháp
});

test("fetch của bước gắn video có hạn 30 giây (AbortController): get_product_info treo → SP lỗi kèm lý do 'quá 30 giây không có trả lời', KHÔNG gán file, lượt không treo", async () => {
  await resetAll();
  shortFetchTimeout = true;
  const world = makeWorld();
  world.addLive(1001, "B1");
  startBrowser(world);
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  world.fetchLog = [];
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });                   // kế hoạch dùng fetchJson thường (không hạn): đọc xong rồi mới treo
  assert.equal(prep.ok, true, prep.error);
  assert.ok(world.fetchLog.length > 3);
  assert.equal(world.fetchLog.some(([, signal]) => signal), false, "luồng cũ (lập kế hoạch / đồng bộ…) KHÔNG đổi: fetchJson mặc định không có hạn / signal");
  world.fetchLog = [];
  world.hangInfo = (u) => u.includes("get_product_info");
  await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep.summary.planId });
  await finished();
  await sleepReal(30);
  assert.equal(world.assigned.length, 0);
  assert.equal(world.clicks.length, 0);
  const errs = await bg({ type: "SELLER_VIDEO_LABELS", which: "errors" });
  assert.equal(errs.lines.length, 1);
  assert.ok(world.fetchLog.some(([p]) => p === "/api/v3/product/get_product_info"));
  assert.equal(world.fetchLog.filter(([p]) => p.endsWith("get_product_info")).every(([, signal]) => signal), true, "đọc get_product_info trong bước gắn video có AbortController");
  assert.ok(world.fetchLog.some(([p, signal]) => p.endsWith("shop_info/") && signal), "đọc shop_info trong bước gắn video có AbortController");   // (các lần shop_info không signal là luồng kiểm yêu cầu xoá lúc nạp trang — không đổi)
  assert.match(errs.lines[0], /^B1\tkhông đọc được thông tin SP: quá 30 giây không có trả lời từ Seller Centre \(\/api\/v3\/product\/get_product_info\)/);
});

// ══ BEAT khi đồng bộ cuối lượt và khi kiểm lại sau lưu ═══════════════════════════════════════════════════════════════════════════════

test("content: đồng bộ Hub cuối lượt gửi BEAT { sync:true } mỗi 10 giây (giữ khoá + báo còn sống) và tắt nhịp khi xong", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1");
  const beats = [];
  const replies = [];
  const held = [];
  let cookieCalls = 0;                                                                             // lần đầu là việc kiểm yêu cầu xoá lúc nạp trang (cho qua); từ lần hai là việc đồng bộ / kiểm lại — giữ dở dang
  pageOverride = (url) => (url !== LIST ? undefined : (msg) => {                                   // chỉ trang danh sách do background chuyển tới (trang đầu do test tự nạp không có override)
    if (msg.type === "SELLER_VIDEO_BEAT") return (async () => { beats.push(msg); const r = await toBackground(msg, SELLER_SENDER(1, LIST)); replies.push(r); return r; })();   // chuyển cho background thật, ghi lại trả lời
    if (msg.type === "SELLER_SYNC_COOKIES" && ++cookieCalls >= 2) return new Promise((r) => { held.push(r); });          // giữ việc đồng bộ dở dang
    return undefined;
  });
  await startOneLive(world);
  await until(async () => pages.at(-1)?.url === LIST && (await status()).phase === "syncing", "trang danh sách mới nạp nhận việc đồng bộ");
  const page = pages.at(-1);
  const beatIds = [await fireBeatInterval(page, beats)];                                            // nhịp nào của trang đã gửi BEAT
  assert.deepEqual(beats.map((b) => [b.sync, b.index]), [[true, undefined]]);
  assert.deepEqual(replies, [{ ok: true }], "background nhận BEAT sync");
  assert.equal((await status()).phase, "syncing");
  assert.equal(page.cleared.has(beatIds[0]), false, "đang đồng bộ: nhịp chưa tắt");
  for (const r of held) r({ cds: "cds-abc", shopUserId: "5" });
  await finished();
  assert.equal(page.cleared.has(beatIds[0]), true, "đồng bộ xong: nhịp phải được tắt");
});

test("content: kiểm lại video sau khi lưu (trang bị chuyển, background ở 'saving') gửi BEAT { index } mỗi 10 giây như bước working và tắt nhịp khi xong", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(1001, "B1", 1);
  onNavigate = null;                                                                               // KHÔNG tự nạp trang sửa: test tự điều khiển hello / phase (tránh trang sửa thật chen vào kết quả)
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  const plan = { shopId: 7, shopName: "shop7", items: [{ productId: 1001, sku: "B1", kind: "live", name: "n", itemIdGoc: 901001, bytes: BYTES.length }], skipped: [] };
  assert.equal((await bg({ type: "SELLER_VIDEO_START", plan })).ok, true);
  await until(() => navs.length === 1, "chuyển sang trang SP");
  onNavigate = null;
  assert.equal((await bg({ type: "SELLER_VIDEO_HELLO" }, 1, EDIT_1001)).action, "work");
  assert.equal((await bg({ type: "SELLER_VIDEO_PHASE", index: 0, phase: "saving", savedProductId: 1001 }, 1, EDIT_1001)).ok, true);
  const beats = [];
  const replies = [];
  const held = [];
  let cookieCalls = 0;                                                                             // lần đầu là việc kiểm yêu cầu xoá lúc nạp trang (cho qua); từ lần hai là việc đồng bộ / kiểm lại — giữ dở dang
  startBrowser(world);
  const page = loadPage(world, 1, LIST, (msg) => {
    if (msg.type === "SELLER_VIDEO_BEAT") return (async () => { beats.push(msg); const r = await toBackground(msg, SELLER_SENDER(1, LIST)); replies.push(r); return r; })();   // chuyển cho background thật, ghi lại trả lời
    if (msg.type === "SELLER_SYNC_COOKIES" && ++cookieCalls >= 2) return new Promise((r) => { held.push(r); });
    return undefined;
  });
  await until(() => page.intervals.some((x) => x.ms === 10_000), "trang mới bắt đầu kiểm lại (nhịp 10 giây được bật)");
  const beatIds = [await fireBeatInterval(page, beats)];
  assert.deepEqual(beats.map((b) => [b.index, b.sync]), [[0, undefined]]);
  assert.deepEqual(replies, [{ ok: true }], "background nhận BEAT của bước kiểm lại");
  assert.equal(page.cleared.has(beatIds[0]), false);
  for (const r of held) r({ cds: "cds-abc", shopUserId: "5" });
  await finished();
  assert.equal(page.cleared.has(beatIds[0]), true);
  void list;
});

test("bản nháp đã bấm Hiển thị rồi trang bị chuyển (saving, không biết product_id mới): trang mới kiểm lại theo id nháp — không kết luận được → 'chưa xác minh' (KHÔNG phải lỗi); thấy video_list thì attached", async () => {
  await resetAll();
  fastGaps = true;
  const world = makeWorld();
  world.addLive(2001, "D1", 1);                                                       // kiểm get_product_info(2001, is_draft=false) thấy video → attached
  onNavigate = null;
  const plan = { shopId: 7, shopName: "shop7", items: [{ productId: 2001, sku: "D1", kind: "draft", name: "n", itemIdGoc: 902001, bytes: BYTES.length }, { productId: 2002, sku: "D2", kind: "draft", name: "n", itemIdGoc: 902002, bytes: BYTES.length }], skipped: [] };
  assert.equal((await bg({ type: "SELLER_VIDEO_START", plan })).ok, true);
  await until(() => navs.length === 1, "chuyển sang trang SP");
  const editUrl = (id) => `${ORIGIN}/portal/product/unpublished/${id}`;
  assert.equal((await bg({ type: "SELLER_VIDEO_HELLO" }, 1, editUrl(2001))).action, "work");
  assert.equal((await bg({ type: "SELLER_VIDEO_PHASE", index: 0, phase: "saving" }, 1, editUrl(2001))).ok, true);
  startBrowser(world);
  loadPage(world, 1, LIST);                                                           // SP 1: verify → thấy video → attached
  await until(async () => (await status()).index === 1, "sang SP kế");
  onNavigate = null;
  assert.equal((await bg({ type: "SELLER_VIDEO_HELLO" }, 1, editUrl(2002))).action, "work");
  assert.equal((await bg({ type: "SELLER_VIDEO_PHASE", index: 1, phase: "saving" }, 1, editUrl(2002))).ok, true);
  startBrowser(world);
  loadPage(world, 1, LIST);                                                           // SP 2: id 2002 không còn / không có video → chưa xác minh
  await finished();
  await sleepReal(30);
  const st = await status();
  assert.equal(st.report.text.split("\n")[0], "⚠ Đã gắn 1, lỗi 0, bỏ qua 0, chưa xác minh 1");
  assert.deepEqual((await bg({ type: "SELLER_VIDEO_LABELS", which: "unverified" })).lines.map((l) => l.split("\t")[0]), ["D2"]);
});

test("kiểm lại sau lưu cũng có hạn 30 giây: get_product_info treo ở trang kiểm lại → hết hạn từng lần, rồi 'chưa xác minh' (bản nháp), lượt kết thúc — không treo", async () => {
  await resetAll();
  fastGaps = true;
  shortFetchTimeout = true;
  const world = makeWorld();
  onNavigate = null;
  const plan = { shopId: 7, shopName: "shop7", items: [{ productId: 2001, sku: "D1", kind: "draft", name: "n", itemIdGoc: 902001, bytes: BYTES.length }], skipped: [] };
  assert.equal((await bg({ type: "SELLER_VIDEO_START", plan })).ok, true);
  await until(() => navs.length === 1, "chuyển sang trang SP");
  const editUrl = `${ORIGIN}/portal/product/unpublished/2001`;
  assert.equal((await bg({ type: "SELLER_VIDEO_HELLO" }, 1, editUrl)).action, "work");
  assert.equal((await bg({ type: "SELLER_VIDEO_PHASE", index: 0, phase: "saving" }, 1, editUrl)).ok, true);
  world.hangInfo = (u) => u.includes("get_product_info");
  startBrowser(world);
  loadPage(world, 1, LIST);
  await finished();
  await sleepReal(30);
  const st = await status();
  assert.equal(st.report.text.split("\n")[0], "⚠ Đã gắn 0, lỗi 0, bỏ qua 0, chưa xác minh 1");
});

// ── Tự chạy tiếp các đợt (autoContinue): background THẬT + content THẬT; trần mỗi đợt nhỏ lại (planCap) để 5 SP = 3 đợt. Nghỉ 60–120 giây (random 0.5 → 90 000 ms) chạy ở 5 ms như nghỉ giữa hai SP. ──
/** Content ở trang danh sách hỏi trạng thái mỗi 3 giây (setInterval giả không tự chạy): bắn tay nhịp đó cho trang hiện tại. */
const tickPoll = async () => {
  const p = current;
  for (let i = 0; i < p.intervals.length; i++) if (p.intervals[i].ms === 3000 && !p.cleared.has(i + 1)) await p.intervals[i].f();
};
const chainWorld = (n = 5) => {
  const world = makeWorld();
  for (let i = 1; i <= n; i++) world.addLive(1000 + i, `B${i}`);
  return world;
};

test("TỰ CHẠY: ô 'Tự chạy tiếp các đợt sau đến hết' có sẵn trong panel, MẶC ĐỊNH TICK; Xác nhận một lần → 5 SP chạy hết 3 đợt (2 + 2 + 1) không bấm lại: nghỉ → lập kế hoạch ở trang danh sách (loại SP đã làm) → đợt kế; báo cáo tổng 'Đợt 1–3'; khoá nhả", async () => {
  await resetAll();
  planCap = 2;
  const world = chainWorld(5);
  startBrowser(world);
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(prep.ok, true, prep.error);
  assert.equal(prep.summary.count, 2);
  assert.equal(prep.summary.remaining, 3);
  assert.match(prep.summary.text, /Còn 3 SP chưa kiểm/);
  assert.match(CONTENT, /Tự chạy tiếp các đợt sau đến hết/);
  const chk = list.float.el(".vautochk");
  assert.equal(chk.checked, true);                                                       // mặc định tick
  assert.equal(list.float.el(".vauto").hidden, false);
  await list.float.el(".vgo").click();                                                  // Xác nhận trên dock (ô còn tick)
  const sawPlanning = [];
  await until(async () => {
    const s = await status();
    if (s.active && s.phase === "planning") { sawPlanning.push(s.text); await tickPoll(); }
    return s.active === false;
  }, "chuỗi 3 đợt kết thúc", 60_000);
  await until(() => net.hubCalls.length >= 3, "đồng bộ Hub sau mỗi đợt");
  assert.deepEqual([...world.live.values()].map((p) => p.videos), [1, 1, 1, 1, 1]);        // cả 5 SP có video
  assert.ok(sawPlanning.length >= 1 && sawPlanning.every((t) => /^Đang đọc SP và lập kế hoạch đợt [23]/.test(t)), JSON.stringify(sawPlanning));
  assert.deepEqual(navs.map((n) => n[1]).filter((u) => u !== LIST), [1, 2, 3, 4, 5].map((i) => `${ORIGIN}/portal/product/${1000 + i}`));   // mỗi SP đúng một lần, không lặp
  assert.equal(net.planCalls.length, 3);                                                 // một lần hỏi app cho mỗi đợt (đợt 2, 3 không có panel xác nhận)
  const rep = (await status()).report;
  assert.equal(rep.text.split("\n")[0], "✓ Đợt 1–3: đã gắn 5, lỗi 0, bỏ qua 0");
  assert.match(rep.text, /Đã chạy hết: không còn SP nào chưa kiểm\./);
  assert.equal((await bg({ type: "SELLER_LOCK_ACQUIRE", kind: "sync" }, 2)).ok, true);
});

test("TỰ CHẠY: bỏ tick ô → chỉ MỘT đợt như trước (còn 3 SP chưa kiểm, không nghỉ, không đợt kế); báo cáo 'Đã gắn 2'", async () => {
  await resetAll();
  planCap = 2;
  const world = chainWorld(5);
  startBrowser(world);
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  await list.call({ type: "SELLER_VIDEO_PREPARE" });
  list.float.el(".vautochk").checked = false;
  await list.float.el(".vgo").click();
  let sawChain = false;
  await until(async () => { const s = await status(); if (s.phase === "batchPause" || s.phase === "planning") sawChain = true; return s.active === false; }, "một đợt kết thúc", 30_000);
  await until(() => net.hubCalls.length >= 1, "đồng bộ Hub");
  assert.equal(sawChain, false);
  assert.deepEqual([...world.live.values()].map((p) => p.videos), [1, 1, 0, 0, 0]);
  assert.equal((await status()).report.text.split("\n")[0], "✓ Đã gắn 2, lỗi 0, bỏ qua 0");
  assert.equal(net.planCalls.length, 1);
});

test("TỰ CHẠY: Dừng (từ tab khác) lúc nghỉ giữa hai đợt → dừng ngay: không lập kế hoạch đợt kế, không SP nào khác bị động vào; báo cáo nêu 'đã dừng theo yêu cầu'; khoá nhả", async () => {
  await resetAll();
  planCap = 2;
  holdBatchPause = true;
  const world = chainWorld(5);
  startBrowser(world);
  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  await list.call({ type: "SELLER_VIDEO_PREPARE" });
  await list.float.el(".vgo").click();
  await until(async () => (await status()).phase === "batchPause", "nghỉ giữa hai đợt", 30_000);
  const stop = await toBackground({ type: "SELLER_VIDEO_STOP" }, SELLER_SENDER(2, LIST));
  assert.deepEqual([stop.ok, stop.text], [true, "Đã dừng."]);
  await sleepReal(100);
  await tickPoll();
  await sleepReal(50);
  const st = await status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /Dừng: đã dừng theo yêu cầu/);
  assert.deepEqual([...world.live.values()].map((p) => p.videos), [1, 1, 0, 0, 0]);
  assert.equal(net.planCalls.length, 1);
  assert.equal((await bg({ type: "SELLER_LOCK_ACQUIRE", kind: "sync" }, 2)).ok, true);
});

test("KHO BỀN /api/video/known: xoá sạch chrome.storage.local (mô phỏng đổi profile / thư mục extension) trong khi need_optimized vẫn trễ báo thiếu → lượt sau vẫn bỏ qua ngay, không mở trang sửa", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(3001, "K1", 0);
  world.addLive(3002, "K2", 0);
  const origSeller = world.seller;
  world.seller = async (url) => {
    const u = new URL(url);
    if (u.pathname.endsWith("/search_need_optimized_product_list")) {
      // Mô phỏng Shopee trễ cập nhật: cả 2 SP luôn bị báo finished:false + lack_of_key_information_issue_list:[{id:25}]
      const rows = [...world.live.values()].map((p) => ({
        id: p.id, name: `SP ${p.id}`, parent_sku: p.sku,
        content_quality: { task_list: [{ id: 25, name: "video_include", finished: false }] },
        lack_of_key_information_issue_list: [{ id: 25 }],
      }));
      return { code: 0, message: "succ", data: { products: rows, page_info: { cursor: "", total: rows.length } } };
    }
    return origSeller(url);
  };
  startBrowser(world);
  const list1 = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep1 = await list1.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(prep1.ok, true, prep1.error);
  const go1 = await list1.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep1.summary.planId });
  assert.equal(go1.ok, true, go1.error);
  await finished();
  await until(() => net.hubCalls.length >= 1, "đồng bộ Hub");
  assert.deepEqual([...(net.knownByShop.get(7) ?? [])].sort((a, b) => a - b), [3001, 3002]);

  // Mô phỏng mở Brave mới với thư mục extension / storage.local trống hoàn toàn
  local.m.clear();
  session.m.clear();
  await local.set({ hubSettings: { url: "https://hub.test", token: "tok-hub" }, appSettings: { port: 18123 } });
  navs.length = 0;

  const list2 = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep2 = await list2.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(prep2.ok, true, prep2.error);
  assert.equal(prep2.summary.count, 0);
  assert.equal(prep2.summary.skippedCount, 2);
  assert.equal(navs.length, 0);
});

test("SELLER_VIDEO_ENSURE_VISIBLE & multiTab thông suốt qua background.js: chuyển active tab ngay trong cùng cửa sổ (chrome.tabs.update active:true, KHÔNG gọi chrome.windows.create tách cửa sổ mới); tab đã active không đổi; 2 tab multiTab chạy song song qua background", async () => {
  await resetAll();
  tabActivations.length = 0;
  const winCreated = [];
  globalThis.chrome.windows = {
    create: async (opts) => { winCreated.push(opts); return { id: 88 }; },
  };
  try {
    // Trang ngoài Seller Centre → ok:false
    assert.deepEqual(await toBackground({ type: "SELLER_VIDEO_ENSURE_VISIBLE" }, { tab: { id: 5, active: false, url: "https://example.com/" } }), { ok: false });
    // Tab đã active → promoted:false, không gọi tabs.update hay windows.create
    assert.deepEqual(await toBackground({ type: "SELLER_VIDEO_ENSURE_VISIBLE" }, { tab: { id: 5, active: true, url: LIST } }), { ok: true, promoted: false });
    assert.equal(tabActivations.length, 0);
    assert.equal(winCreated.length, 0);
    // Tab nền (active:false) → gọi chrome.tabs.update(5, { active: true }) ngay trong cùng cửa sổ, TUYỆT ĐỐI không gọi chrome.windows.create;
    // [CS-JS-1] Hai tab nền cùng gửi SELLER_VIDEO_ENSURE_VISIBLE một lúc được xếp hàng giữ nhịp ~1200ms để không đá nhau về nền trước khi waitUntil kịp quét DOM
    const [p5, p6] = await Promise.all([
      toBackground({ type: "SELLER_VIDEO_ENSURE_VISIBLE" }, { tab: { id: 5, active: false, url: LIST } }),
      toBackground({ type: "SELLER_VIDEO_ENSURE_VISIBLE" }, { tab: { id: 6, active: false, url: LIST } }),
    ]);
    assert.deepEqual([p5, p6], [{ ok: true, promoted: true }, { ok: true, promoted: true }]);
    assert.deepEqual(tabActivations.map(([id, props]) => [id, props]), [[5, { active: true }], [6, { active: true }]]);
    assert.ok(tabActivations[1][2] - tabActivations[0][2] >= 1_100, `2 yêu cầu unstick liên tiếp phải cách nhau >= 1100ms (${tabActivations[1][2] - tabActivations[0][2]}ms)`);
    assert.equal(winCreated.length, 0, "không được tách tab phụ sang cửa sổ Brave mới");

    // 2 tab chạy multiTab: true song song qua background.js thật
    const world = makeWorld();
    world.addLive(4001, "M1", 0);
    world.addLive(4002, "M2", 0);
    onNavigate = (tid, url) => { setImmediate(() => { loadPage(world, tid, url); }); };

    const r1 = await toBackground({
      type: "SELLER_VIDEO_START",
      multiTab: true,
      skipSync: true,
      plan: { shopId: 7, shopName: "shop7", items: [{ productId: 4001, sku: "M1", kind: "live", name: "SP 1", itemIdGoc: 904001, bytes: BYTES.length }], skipped: [] },
    }, SELLER_SENDER(21, LIST));
    const r2 = await toBackground({
      type: "SELLER_VIDEO_START",
      multiTab: true,
      skipSync: true,
      plan: { shopId: 7, shopName: "shop7", items: [{ productId: 4002, sku: "M2", kind: "live", name: "SP 2", itemIdGoc: 904002, bytes: BYTES.length }], skipped: [] },
    }, SELLER_SENDER(22, LIST));
    assert.deepEqual([r1.ok, r2.ok], [true, true]);
    // Tab thứ 3 chưa chạy hỏi SELLER_VIDEO_GET → active: false
    assert.equal((await bg({ type: "SELLER_VIDEO_GET" }, 23)).active, false);

    await until(async () => !(await bg({ type: "SELLER_VIDEO_GET" }, 21)).active && !(await bg({ type: "SELLER_VIDEO_GET" }, 22)).active, "cả 2 tab multiTab xong");
    assert.equal(world.live.get(4001).videos, 1);
    assert.equal(world.live.get(4002).videos, 1);
    assert.equal((await bg({ type: "SELLER_VIDEO_GET" }, 21)).report.attached, 1);
    assert.equal((await bg({ type: "SELLER_VIDEO_GET" }, 22)).report.attached, 1);

    // [NT-1b] SELLER_VIDEO_PREPARE_SYNC qua background.js: tab phụ 32 giữ khoá attachVideo nhưng đã bị đóng mà onRemoved chưa tới → tự dọn khoá để Tab 1 lấy khoá sync ngay
    const deadStart = await toBackground({
      type: "SELLER_VIDEO_START",
      multiTab: true,
      skipSync: true,
      plan: { shopId: 7, shopName: "shop7", items: [{ productId: 4001, sku: "M1", kind: "live", name: "SP 1", itemIdGoc: 904001, bytes: BYTES.length }], skipped: [] },
    }, SELLER_SENDER(32, LIST));
    assert.equal(deadStart.ok, true);
    // Khi tab 32 chưa dọn, Tab 21 xin khoá sync sẽ bị từ chối bởi attachVideo
    assert.equal((await bg({ type: "SELLER_LOCK_ACQUIRE", kind: "sync" }, 21)).ok, false);
    const prevGet = globalThis.chrome.tabs.get;
    globalThis.chrome.tabs.get = async (tid) => {
      if (tid === 32) throw new Error("No tab with id: 32");
      return { id: tid, url: LIST };
    };
    try {
      const prepSync = await bg({ type: "SELLER_VIDEO_PREPARE_SYNC" }, 21);
      assert.deepEqual(prepSync, { ok: true });
      const acqSync = await bg({ type: "SELLER_LOCK_ACQUIRE", kind: "sync" }, 21);
      assert.equal(acqSync.ok, true, "sau SELLER_VIDEO_PREPARE_SYNC, khoá attachVideo của tab phụ 32 đã chết phải được giải phóng");
      await bg({ type: "SELLER_LOCK_RELEASE", token: acqSync.token }, 21);
    } finally {
      if (prevGet === undefined) delete globalThis.chrome.tabs.get;
      else globalThis.chrome.tabs.get = prevGet;
    }
  } finally {
    delete globalThis.chrome.windows;
  }
});

test("luồng thông suốt (background + content + page-bridge + sync-core) cho shop có CẢ 2 loại SP trong cùng lượt: SP 1 luồng cũ (bấm Cập nhật lưu ngay) + SP 2 luồng mới (thanh dưới có Cập nhập & Đấu giá, bấm Cập nhật mở modal đấu giá → bấm Chỉ cập nhật giá gốc) → attached = 2, failed = 0, không chạm bất kỳ nút Đấu giá nào", async () => {
  await resetAll();
  const world = makeWorld();
  world.addLive(5001, "OLD-1", 0);
  world.addLive(5002, "BID-2", 0, { bidEligible: true });
  startBrowser(world);

  const list = loadPage(world, 1, LIST);
  await sleepReal(20);
  const prep = await list.call({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(prep.ok, true, prep.error);
  assert.equal(prep.summary.count, 2);

  const go = await list.call({ type: "SELLER_VIDEO_CONFIRM", planId: prep.summary.planId });
  assert.equal(go.ok, true, go.error);
  await finished();

  const st = await status();
  assert.equal(st.active, false);
  assert.equal(st.report.attached, 2);
  assert.equal(st.report.failed, 0);
  assert.equal(world.live.get(5001).videos, 1);
  assert.equal(world.live.get(5002).videos, 1);

  // Kiểm chính xác từng cú bấm trên từng SP: SP 1 chỉ bấm "Cập nhật"; SP 2 bấm "Cập nhật" rồi "Chỉ cập nhật giá gốc"; TUYỆT ĐỐI 0 cú bấm vào bất kỳ nút Đấu giá nào
  assert.deepEqual(world.clicks, [
    { route: "/portal/product/5001", label: "Cập nhật" },
    { route: "/portal/product/5002", label: "Cập nhật" },
    { route: "/portal/product/5002", label: "Chỉ cập nhật giá gốc" },
  ]);
  assert.equal(world.clicks.some((c) => /đấu\s*giá/i.test(c.label)), false);

  // [CS-JS-1] Tab ẩn (document.hidden === true) bị kẹt ở bước 1 ("Đang chờ ô video…") xin SELLER_VIDEO_ENSURE_VISIBLE lần 1, rồi bị tab khác đẩy về nền lại ở bước sau ('Đang chờ nút "Cập nhật"…') vẫn xin SELLER_VIDEO_ENSURE_VISIBLE lần 2 thành công
  await resetAll();
  const wHidden = makeWorld();
  wHidden.addLive(5003, "HID-3", 0);
  let ensureCount = 0;
  let editPage = null;
  onNavigate = (tid, url) => {
    setImmediate(() => {
      editPage = loadPage(
        wHidden,
        tid,
        url,
        (msg) => {
          if (msg.type === "SELLER_VIDEO_ENSURE_VISIBLE") {
            ensureCount++;
            editPage.edit.s.unstickStage = ensureCount;
            return { ok: true, promoted: true };
          }
          return undefined;
        },
        { hidden: true, fastUnstick: true, gatedUnstick: true },
      );
    });
  };
  const rHid = await toBackground({
    type: "SELLER_VIDEO_START",
    multiTab: true,
    skipSync: true,
    plan: { shopId: 7, shopName: "shop7", items: [{ productId: 5003, sku: "HID-3", kind: "live", name: "SP 3", itemIdGoc: 905003, bytes: BYTES.length }], skipped: [] },
  }, SELLER_SENDER(25, LIST));
  assert.equal(rHid.ok, true);
  await until(async () => !(await bg({ type: "SELLER_VIDEO_GET" }, 25)).active, "tab ẩn tự unstick qua 2 bước khác nhau và gắn xong");
  assert.equal(ensureCount, 2, "ensuredStepText phải cho phép xin SELLER_VIDEO_ENSURE_VISIBLE lại ở bước mới sau khi bị ẩn lại");
  assert.equal((await bg({ type: "SELLER_VIDEO_GET" }, 25)).report.attached, 1);
});
