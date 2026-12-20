// CHẾ ĐỘ IM LẶNG (app-config.json: quietAuto = true — app check đơn luôn bật): content script KHÔNG tự gọi gì lúc nạp trang (không checkDeleteLive / shop_info / Hub), nhưng mọi thao tác người dùng
// tự bấm vẫn chạy (Đồng bộ SP, xoá nháp, hiển thị nháp, xoá SP theo yêu cầu, gắn video) và popup có nút "Kiểm yêu cầu xoá". Không có app-config.json (Brave thường, cài tay) ⇒ hành vi Y NHƯ CŨ.
// content.js + popup.js + options.js chạy NGUYÊN với DOM / chrome / fetch giả; câu trả lời của background (SELLER_APP_MODE / HUB_INFO) lấy từ CHÍNH app-config.js (createAppConfig) — không bịa.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath, pathToFileURL } from "node:url";
import { createAppConfig } from "../app-config.js";
import { readSrc } from "./read-src.mjs";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const read = (f) => readSrc(path.join(ROOT, f));
const CORE = read("sync-core.js");
const CONTENT = read("content.js");
const realSetTimeout = setTimeout;
const tick = () => new Promise((r) => realSetTimeout(r, 0));
const settle = async () => { for (let i = 0; i < 12; i++) await tick(); };
const ok = (data) => ({ code: 0, message: "succ", data });

const FILE_QUIET = JSON.stringify({ source: "orders-app", quietAuto: true, url: "https://api.example.com", token: "tok-app" });
const FILE_QUIET_NOHUB = JSON.stringify({ source: "orders-app", quietAuto: true });
// Hai chuỗi này PHẢI bằng NGUYÊN VĂN những gì C# ghi (ProductManExtension.DungNoiDungCauHinh — có test C# khoá cùng literal): đổi tên khoá bên nào là đỏ ở cả hai phía.
assert.equal(FILE_QUIET, '{"source":"orders-app","quietAuto":true,"url":"https://api.example.com","token":"tok-app"}');
assert.equal(FILE_QUIET_NOHUB, '{"source":"orders-app","quietAuto":true}');
const FILE_LOUD = JSON.stringify({ source: "orders-app", url: "https://api.example.com", token: "tok-app" });   // có file nhưng KHÔNG bật công tắc

/** Bộ đọc cấu hình THẬT (app-config.js) với file giả: file = chuỗi nội dung | null (không có file) | "THROW" (fetch file ném như khi file không tồn tại). */
const realAppConfig = (file, stored) => createAppConfig({
  readStored: async () => stored,
  readAppFile: async () => { if (file === "THROW") throw new TypeError("Failed to fetch"); return file; },
});

// ───────────────────────────── content.js ─────────────────────────────

const loadContent = ({ appMode, hubPending = null, hash = "", pathname = "/portal/product/list/live/all", search = "" }) => {
  const state = { sent: [], fetches: [], hubCalls: 0, pushes: 0, listener: null, reloads: 0, ticks: [] };
  const clock = { t: Date.now() };                       // đồng hồ giả: giới hạn "1 lần / shop / phút" của lượt tự hỏi (cửa sổ xem)
  class FakeDate extends Date { static now() { return clock.t; } }
  const els = new Map();
  const mk = () => { const h = {}; return { style: {}, hidden: false, disabled: false, textContent: "", value: "", innerHTML: "", addEventListener(t, f) { h[t] = f; }, click: () => h.click?.(), focus() {}, appendChild() {} }; };
  const root = { innerHTML: "", querySelector: (sel) => { if (!els.has(sel)) els.set(sel, mk()); return els.get(sel); } };
  const host = { ...mk(), attachShadow: () => root };
  const respond = (json) => ({ ok: true, status: 200, json: async () => json, text: async () => JSON.stringify(json) });
  const fetchImpl = async (url) => {
    state.fetches.push(new URL(url).pathname);
    const p = new URL(url).pathname;
    if (p === "/api/selleraccount/shop_info/") return respond(ok({ shop_id: 7, name: "shop7" }));
    if (p.endsWith("/search_product_list")) return respond(ok({ products: [{ id: 1, name: "SP 1", parent_sku: "B1" }], page_info: { cursor: "", total: 1 } }));
    if (p.endsWith("/get_draft_product_list")) return respond(ok({ products: [], page_info: { total: 0 } }));
    throw new Error("URL lạ " + url);
  };
  const ctx = vm.createContext({
    URL, Date: FakeDate, Math, JSON, Number, String, Array, Object, Set, Error, Promise, encodeURIComponent, AbortController,
    console: { log() {} },
    setTimeout: (f, ms) => { if (ms >= 2_500 && !(ms >= 5_000 && ms <= 10_000)) return realSetTimeout(f, ms); f(); return 0; }, clearTimeout: () => {},
    setInterval: (f) => { state.ticks.push(f); return 1; }, clearInterval: () => {},
    fetch: (url) => fetchImpl(url),
    navigator: { clipboard: { writeText: async () => {} } },
    document: { body: host, createElement: () => host },
    localStorage: { getItem: () => null }, sessionStorage: { getItem: () => null, setItem() {}, removeItem() {} },
    location: { origin: "https://banhang.shopee.vn", pathname, search, hash, get href() { return this.origin + this.pathname + this.search; }, reload: () => { state.reloads++; } },
    chrome: {
      runtime: {
        sendMessage: async (msg) => {
          state.sent.push(msg.type);
          switch (msg.type) {
            case "SELLER_APP_MODE": return appMode(); // câu trả lời của background
            case "SELLER_SYNC_COOKIES": return { cds: "cds-abc", shopUserId: "5" };
            case "SELLER_LOCK_ACQUIRE": return { ok: true, token: "t1" };
            case "SELLER_LOCK_HEARTBEAT": case "SELLER_LOCK_RELEASE": return { ok: true };
            case "SELLER_SYNC_PUSH": state.pushes++; return { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_DEL_REQ_PENDING": state.hubCalls++; return hubPending ? { ok: true, pending: hubPending, queuedResults: 0 } : { ok: true, none: true, queuedResults: 0 };
            case "SELLER_DEL_REQ_UNCONFIRMED": state.hubCalls++; return { ok: true, none: true, queuedResults: 0 };
            case "SELLER_DEL_REQ_CURRENT": state.hubCalls++; return { ok: false, reason: "không dùng" };
            case "SELLER_VIDEO_HELLO": return { action: "none" };
            default: return { ok: true };
          }
        },
        onMessage: { addListener: (f) => { state.listener = f; } },
      },
    },
  });
  ctx.globalThis = ctx;
  ctx.window = ctx;
  ctx.addEventListener = () => {}; ctx.removeEventListener = () => {}; ctx.postMessage = () => {};
  vm.runInContext(CORE, ctx);
  vm.runInContext(CONTENT, ctx);
  const call = (msg) => new Promise((resolve) => { state.listener(msg, {}, resolve); });
  const goto = (p, s = "") => { ctx.location.pathname = p; ctx.location.search = s; for (const f of state.ticks) f(); };   // SPA đổi URL → các nhịp 1 giây của content.js (watchUrl) chạy
  return { state, call, goto, clock, el: (sel) => root.querySelector(sel) };
};

const HUB_NET = (s) => s.sent.filter((t) => /^SELLER_DEL_REQ_/.test(t) || t === "SELLER_SYNC_PUSH");
const hubPending = { requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", days: 90, items: [{ itemId: 1, sku: "B1", name: "SP 1" }], excluded: [] };

test("BẬT im lặng: nạp trang KHÔNG gọi Shopee (0 fetch) và KHÔNG gọi Hub (0 tin SELLER_DEL_REQ_* / SYNC_PUSH) — chỉ hỏi chế độ + việc cục bộ", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: await realAppConfig(FILE_QUIET, undefined).isQuiet() }) });
  await settle();
  assert.deepEqual(c.state.fetches, []);
  assert.deepEqual(HUB_NET(c.state), []);
  assert.equal(c.state.hubCalls, 0);
  // Mọi tin content gửi lúc nạp trang nằm trong DANH SÁCH TRẮNG (đều xử lý cục bộ ở background, không ra mạng): hỏi chế độ, đọc cookie (chrome.cookies), hỏi việc gắn video đang dở.
  const allowed = new Set(["SELLER_APP_MODE", "SELLER_SYNC_COOKIES", "SELLER_VIDEO_HELLO"]);
  assert.deepEqual(c.state.sent.filter((t) => !allowed.has(t)), []);
  assert.ok(c.state.sent.includes("SELLER_APP_MODE"));
});

test("bật im lặng khi app CHƯA nối Hub (file chỉ có quietAuto, không url/token): vẫn im lặng", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: await realAppConfig(FILE_QUIET_NOHUB, undefined).isQuiet() }) });
  await settle();
  assert.deepEqual(c.state.fetches, []);
  assert.equal(c.state.hubCalls, 0);
});

test("KHÔNG có app-config.json (Brave thường, cài tay) → y như cũ: nạp trang vẫn hỏi shop_info + Hub", async () => {
  for (const file of [null, "THROW"]) {
    const c = loadContent({ appMode: async () => ({ quiet: await realAppConfig(file, { url: "https://api.example.com", token: "t" }).isQuiet() }), hubPending });
    await settle();
    assert.ok(c.state.fetches.includes("/api/selleraccount/shop_info/"), String(file));
    assert.ok(c.state.sent.includes("SELLER_DEL_REQ_PENDING"), String(file));
    assert.ok(c.state.hubCalls >= 1);
    const st = await c.call({ type: "SELLER_DELLIVE_STATUS" });
    assert.equal(st.request.state, "pending");                                      // khối "Xoá SP theo yêu cầu app" tự hiện nhờ lượt tự kiểm
  }
});

test("có file nhưng KHÔNG bật công tắc (quietAuto vắng / false) → vẫn y như cũ", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: await realAppConfig(FILE_LOUD, undefined).isQuiet() }), hubPending });
  await settle();
  assert.ok(c.state.fetches.includes("/api/selleraccount/shop_info/"));
  assert.ok(c.state.hubCalls >= 1);
});

test("N4 — KHÔNG xác định được chế độ (hỏi lỗi / không trả lời / không phải object) → KHÔNG mở cửa: bỏ lượt tự kiểm (0 fetch, 0 tin Hub); thao tác bấm tay vẫn chạy", async () => {
  for (const mode of [async () => { throw new Error("không có background"); }, async () => undefined, async () => null, async () => "lỗi",
    // ĐỢT 4: background lỗi trả { kind: "bad" } (hoặc thiếu / sai kiểu trường quiet) — KHÔNG được hiểu là Brave thường
    async () => ({ kind: "bad", reason: "count() ném" }), async () => ({ ok: true }), async () => ({}), async () => ({ quiet: "true" }), async () => ({ quiet: 1 }), async () => ({ quiet: null })]) {
    const c = loadContent({ appMode: mode, hubPending });
    await settle();
    assert.deepEqual(c.state.fetches, []);
    assert.deepEqual(HUB_NET(c.state), []);
    const chk = await c.call({ type: "SELLER_DELLIVE_CHECK" });                     // bấm tay: vẫn hỏi Hub
    assert.equal(chk.request.state, "pending");
  }
});

test("Brave thường: background trả ĐÚNG khuôn { quiet: false } (kể cả queued null / số) → vẫn tự kiểm như cũ; chỉ boolean true mới im lặng", async () => {
  for (const mode of [async () => ({ quiet: false }), async () => ({ quiet: false, queued: null }), async () => ({ quiet: false, queued: 0 })]) {
    const c = loadContent({ appMode: mode, hubPending });
    await settle();
    assert.ok(c.state.fetches.includes("/api/selleraccount/shop_info/"));
  }
});

test("V2 — im lặng + hàng đợi kết quả xoá còn mục: nút nổi hiện cảnh báo 'đừng đóng cửa sổ…'; STATUS (popup) mang số đó; Brave thường KHÔNG nhận số từ câu trả lời chế độ", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: true, queued: 2 }) });
  await settle();
  assert.equal(c.state.fetches.length, 0);                                           // vẫn im lặng: số hàng đợi lấy từ storage cục bộ qua background
  assert.equal(c.el(".lwarn").hidden, false);
  assert.ok(c.el(".lwarn").textContent.includes("Còn 2 kết quả xoá chưa gửi được lên Hub — đừng đóng cửa sổ; bấm Đồng bộ SP / Kiểm yêu cầu xoá để gửi lại"));
  const st = await c.call({ type: "SELLER_DELLIVE_STATUS" });
  assert.equal(st.queuedResults, 2);
  const e = loadContent({ appMode: async () => ({ quiet: true, queued: 0 }) });      // hàng đợi rỗng → không cảnh báo
  await settle();
  assert.equal(e.el(".lwarn").hidden, true);
  const n = loadContent({ appMode: async () => ({ quiet: false, queued: 5 }) });     // Brave thường: số "queued" của câu trả lời chế độ không được dùng
  await settle();
  assert.equal((await n.call({ type: "SELLER_DELLIVE_STATUS" })).queuedResults, 0);
});

test("im lặng + người dùng bấm: nút 'Kiểm yêu cầu xoá' (SELLER_DELLIVE_CHECK) hỏi Hub NGAY và trả đúng trạng thái; rồi 'Xoá các SP đã chọn' (PREPARE) chạy bình thường", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: true }), hubPending });
  await settle();
  assert.equal(c.state.hubCalls, 0);
  let st = await c.call({ type: "SELLER_DELLIVE_STATUS" });
  assert.equal(st.request.state, "unknown");                                        // chưa kiểm: không có khối yêu cầu tự hiện

  const chk = await c.call({ type: "SELLER_DELLIVE_CHECK" });                       // popup: nút "Kiểm yêu cầu xoá"
  assert.equal(chk.request.state, "pending");
  assert.equal(chk.request.count, 1);
  assert.ok(c.state.hubCalls >= 1);
  assert.ok(c.state.fetches.includes("/api/selleraccount/shop_info/"));
  st = await c.call({ type: "SELLER_DELLIVE_STATUS" });
  assert.equal(st.request.state, "pending");

  const prep = await c.call({ type: "SELLER_DELLIVE_PREPARE" });                    // "Xoá các SP đã chọn"
  assert.equal(prep.ok, true, prep.error);
  assert.equal(prep.summary.shopId, 7);
});

test("im lặng + Hub không có yêu cầu: nút kiểm trả 'none' (không phải 'unknown')", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: true }), hubPending: null });
  await settle();
  const chk = await c.call({ type: "SELLER_DELLIVE_CHECK" });
  assert.equal(chk.request.state, "none");
});

test("im lặng + người dùng bấm 'Đồng bộ SP' (SELLER_SYNC_RUN): vẫn chạy đủ — đọc shop_info, đẩy lên Hub", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: true }) });
  await settle();
  assert.equal(c.state.pushes, 0);
  const r = await c.call({ type: "SELLER_SYNC_RUN" });
  assert.equal(r.ok, true, r.error ?? r.text);
  assert.equal(c.state.pushes, 1);
  assert.ok(c.state.fetches.includes("/api/selleraccount/shop_info/"));
});

test("im lặng + người dùng bấm xoá / hiển thị bản nháp và gắn video: các tin PREPARE vẫn được xử lý (không bị chặn bởi công tắc)", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: true }) });
  await settle();
  const del = await c.call({ type: "SELLER_DELETE_PREPARE" });
  assert.equal(del.ok, true, del.error);                                           // không bị công tắc chặn: hiện chữ xác nhận + planId
  assert.match(del.summary?.text ?? "", /«Xóa»/);
  assert.equal(c.state.fetches.some((p) => p.endsWith("/get_draft_product_list")), false);   // prepare không đọc list qua API
  const pub = await c.call({ type: "SELLER_PUBLISH_PREPARE" });
  assert.ok(pub && typeof pub === "object");
  const vid = await c.call({ type: "SELLER_VIDEO_STATUS" });
  assert.ok(vid && typeof vid === "object");
});

test("đợt 4 — background đếm hàng đợi lỗi (queued: null) mà quiet vẫn đúng: vẫn im lặng, không cảnh báo hàng đợi, không lỗi", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: true, queued: null }), hubPending });
  await settle();
  assert.deepEqual(c.state.fetches, []);
  assert.equal(c.state.hubCalls, 0);
  assert.equal(c.el(".lwarn").hidden, true);
});

// ───────────────────────────── popup.js ─────────────────────────────

const POPUP_SRC = read("popup.js");
let copySeq = 0;
const loadPopup = async ({ info, infoThrows = false, check = { ok: true, request: { state: "none" } }, queued = 0 }) => {
  const els = new Map();
  const mk = (id) => { const h = {}; return { hidden: id === "dlCheck" || id === "hubSrc", disabled: false, textContent: "", className: "", value: "", addEventListener: (t, f) => { h[t] = f; }, handlers: h }; };   // hidden mặc định như popup.html
  const el = (id) => { if (!els.has(id)) els.set(id, mk(id)); return els.get(id); };
  const sent = [];
  const saved = {};
  const set = (k, v) => { saved[k] = Object.getOwnPropertyDescriptor(globalThis, k); Object.defineProperty(globalThis, k, { value: v, configurable: true, writable: true }); };
  set("document", { getElementById: el });
  set("setInterval", () => 1);
  set("navigator", { clipboard: { writeText: async () => {} } });
  set("chrome", {
    tabs: {
      query: async () => [{ id: 1, url: "https://banhang.shopee.vn/portal/product/list/live/all" }],
      sendMessage: async (_id, msg) => {
        sent.push(msg.type);
        if (msg.type === "SELLER_DELLIVE_CHECK") return typeof check === "function" ? check() : check;
        if (msg.type === "SELLER_DELLIVE_STATUS") return { running: false, stopping: false, progress: null, pending: null, request: { state: "none" }, unconfirmed: null, queuedResults: queued };
        return { ok: true };
      },
    },
    storage: { local: { get: async () => ({}) } },
    runtime: { openOptionsPage: () => {}, sendMessage: async (msg) => { sent.push("BG:" + msg.type); if (infoThrows) throw new Error("no background"); return info; } },
  });
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "quiet-popup-"));
  const file = path.join(dir, `popup-${++copySeq}.mjs`);
  fs.writeFileSync(file, POPUP_SRC);
  try { await import(pathToFileURL(file).href); } finally { fs.rmSync(dir, { recursive: true, force: true }); }
  await settle();
  const restore = () => { for (const [k, d] of Object.entries(saved)) { if (d) Object.defineProperty(globalThis, k, d); else delete globalThis[k]; } };
  return { el, sent, restore, click: async (id) => { await els.get(id).handlers.click(); await settle(); } };
};
const infoOf = async (file, stored) => realAppConfig(file, stored).info();

test("popup, im lặng: mở popup KHÔNG tự kiểm; hiện chữ nguồn cấu hình + nút 'Kiểm yêu cầu xoá'; bấm nút mới hỏi (các trạng thái: có / không / lỗi / bận)", async () => {
  const p = await loadPopup({ info: await infoOf(FILE_QUIET, undefined), check: { ok: true, request: { state: "pending", count: 3 } } });
  try {
    assert.equal(p.sent.includes("SELLER_DELLIVE_CHECK"), false);
    assert.equal(p.el("dlCheck").hidden, false);
    assert.equal(p.el("hubSrc").hidden, false);
    assert.match(p.el("hubSrc").textContent, /Đang dùng cấu hình Hub do app check đơn cấp: https:\/\/api\.example\.com/);
    assert.match(p.el("hubSrc").textContent, /Chế độ im lặng/);
    assert.equal(p.el("hubSrc").textContent.includes("tok-app"), false);            // không bao giờ lộ token ra giao diện
    await p.click("dlCheck");
    assert.equal(p.sent.filter((t) => t === "SELLER_DELLIVE_CHECK").length, 1);
    assert.match(p.el("result").textContent, /Hub CÓ yêu cầu xoá SP/);
  } finally { p.restore(); }
  for (const [check, re] of [
    [{ ok: true, request: { state: "none" } }, /Hub không có yêu cầu xoá SP nào/],
    [{ ok: true, request: { state: "error", error: "Hub offline" } }, /Không hỏi được Hub: Hub offline/],
    [{ ok: true, skipped: true, request: { state: "unknown" } }, /đang bận/],
  ]) {
    const q = await loadPopup({ info: await infoOf(FILE_QUIET, undefined), check });
    try { await q.click("dlCheck"); assert.match(q.el("result").textContent, re); assert.equal(q.el("dlCheck").disabled, false); } finally { q.restore(); }
  }
});

test("popup, KHÔNG có app-config (hoặc background không trả lời): y như cũ — mở popup tự kiểm, không nút kiểm, không chữ nguồn", async () => {
  for (const variant of [{ info: await infoOf(null, { url: "https://api.example.com", token: "t" }) }, { info: await infoOf("THROW", undefined) }, { info: undefined }, { infoThrows: true }]) {
    const p = await loadPopup(variant);
    try {
      assert.equal(p.sent.includes("SELLER_DELLIVE_CHECK"), true);
      assert.equal(p.el("dlCheck").hidden, true);                                    // không im lặng: nút kiểm vẫn ẩn
      assert.equal(p.el("hubSrc").hidden, true);
      assert.equal(p.el("hubSrc").textContent, "");
    } finally { p.restore(); }
  }
});

test("popup: cấu hình do app cấp mà KHÔNG im lặng → vẫn ghi rõ nguồn; người dùng tự nhập cấu hình riêng thì không nhận vơ là của app", async () => {
  const p = await loadPopup({ info: await infoOf(FILE_LOUD, undefined) });
  try {
    assert.match(p.el("hubSrc").textContent, /Đang dùng cấu hình Hub do app check đơn cấp: https:\/\/api\.example\.com/);
    assert.equal(p.el("hubSrc").textContent.includes("im lặng"), false);
    assert.equal(p.sent.includes("SELLER_DELLIVE_CHECK"), true);
  } finally { p.restore(); }
  const q = await loadPopup({ info: await infoOf(FILE_LOUD, { url: "https://tu.nhap.example", token: "x" }) });
  try { assert.equal(q.el("hubSrc").textContent, ""); } finally { q.restore(); }
});

test("V2 popup — im lặng + hàng đợi còn mục: cảnh báo 'đừng đóng cửa sổ…' (khối Yêu cầu từ app hiện) + nút Kiểm yêu cầu xoá; Brave thường giữ câu cũ", async () => {
  const p = await loadPopup({ info: await infoOf(FILE_QUIET, undefined), queued: 3 });
  try {
    assert.equal(p.el("reqZone").hidden, false);
    assert.equal(p.el("dlWarn").hidden, false);
    assert.ok(p.el("dlWarn").textContent.includes("Còn 3 kết quả xoá chưa gửi được lên Hub — đừng đóng cửa sổ; bấm Đồng bộ SP / Kiểm yêu cầu xoá để gửi lại"));
    assert.equal(p.el("dlCheck").hidden, false);                                    // đường gửi lại có sẵn: nút Kiểm yêu cầu xoá (background gửi nốt hàng đợi TRƯỚC khi hỏi Hub)
  } finally { p.restore(); }
  const q = await loadPopup({ info: await infoOf(null, { url: "https://api.example.com", token: "t" }), queued: 3 });
  try { assert.ok(q.el("dlWarn").textContent.includes("CHƯA báo được Hub — app vẫn thấy các SP đó")); } finally { q.restore(); }
});

// ───────────────────────────── options.js ─────────────────────────────

const loadOptions = async ({ info }) => {
  const els = new Map();
  const mk = () => ({ hidden: false, value: "", textContent: "", className: "", addEventListener() {} });
  const el = (id) => { if (!els.has(id)) els.set(id, mk()); return els.get(id); };
  const saved = {};
  const set = (k, v) => { saved[k] = Object.getOwnPropertyDescriptor(globalThis, k); Object.defineProperty(globalThis, k, { value: v, configurable: true, writable: true }); };
  set("document", { getElementById: el });
  set("chrome", { storage: { local: { get: async () => ({}), set: async () => {} } }, runtime: { sendMessage: async () => info }, permissions: { request: async () => true } });
  await import(pathToFileURL(path.join(ROOT, "options.js")).href + "?q=" + ++copySeq);
  await settle();
  const restore = () => { for (const [k, d] of Object.entries(saved)) { if (d) Object.defineProperty(globalThis, k, d); else delete globalThis[k]; } };
  return { el, restore };
};

test("trang Cài đặt: cấu hình do app cấp → ghi rõ 'Đang dùng cấu hình Hub do app check đơn cấp: <url>' (ô trống là bình thường); không có app-config → không hiện gì", async () => {
  const a = await loadOptions({ info: await infoOf(FILE_QUIET, undefined) });
  try {
    assert.equal(a.el("appCfg").hidden, false);
    assert.match(a.el("appCfg").textContent, /Đang dùng cấu hình Hub do app check đơn cấp: https:\/\/api\.example\.com/);
    assert.equal(a.el("appCfg").textContent.includes("tok-app"), false);
    assert.equal(a.el("token").value, "");                                          // ô token vẫn trống: token app cấp KHÔNG bao giờ đổ vào form
  } finally { a.restore(); }
  const b = await loadOptions({ info: await infoOf(null, undefined) });
  try { assert.equal(b.el("appCfg").textContent, ""); } finally { b.restore(); }
});

// ───────────────────────────── background / nguồn ─────────────────────────────

test("nối dây background: SELLER_APP_MODE / HUB_INFO chỉ đọc cấu hình cục bộ (qua app-config.js); không alarm / onUpdated / lượt tự gọi nào; HUB_INFO không trả token", () => {
  const bg = read("background.js");
  const mode = bg.slice(bg.indexOf('case "SELLER_APP_MODE"'), bg.indexOf('case "HUB_TEST"'));
  assert.match(mode, /appConfig\.isQuiet\(\)/);
  assert.ok(mode.includes("queued = await resultQueue.count()"));                  // V2: số kết quả xoá còn kẹt (storage cục bộ, không ra mạng)
  assert.match(mode, /try \{ queued = await resultQueue\.count\(\); \} catch/);       // đợt 4: đếm lỗi không làm hỏng câu trả lời chế độ (queued = null)
  assert.ok(mode.includes("return { quiet, queued, deleteCheck, appDriveKey, deleteDrafts, deleteLive };"));
  assert.ok(mode.includes("const appDriveKey = quiet && deleteCheck ? await appConfig.appDriveKey() : null;"));   // khoá "Quản lý SP": CHỈ khi im lặng + deleteCheck (cửa sổ xem của app)
  assert.match(mode, /appConfig\.isDeleteCheck\(\)/);
  const flushAt = bg.indexOf('case "SELLER_DEL_REQ_PENDING"');
  assert.ok(flushAt > 0 && bg.slice(flushAt, flushAt + 900).includes("resultQueue.flush(cfg)"));   // nút Kiểm yêu cầu xoá → PENDING → gửi nốt hàng đợi TRƯỚC khi hỏi Hub
  assert.match(mode, /appConfig\.info\(\)/);
  assert.equal(/fetch\(|testHub|pushSnapshot|getDelete/.test(mode), false);
  assert.equal(/onUpdated|onInstalled|onStartup|webNavigation/.test(bg), false);          // không có sự kiện nào tự gọi
  assert.deepEqual([...bg.matchAll(/chrome\.alarms\??\.(\w+)/g)].map((m) => m[1]).sort(), ["clear", "create", "onAlarm"]);   // báo thức duy nhất: đánh thức lượt gắn video khi nghỉ giữa hai SP (không tự mở lượt nào)
  const info = createAppConfig({ readStored: async () => undefined, readAppFile: async () => FILE_QUIET }).info;
  return info().then((i) => { assert.equal(JSON.stringify(i).includes("tok-app"), false); assert.deepEqual(Object.keys(i).sort(), ["quiet", "source", "text", "url"]); });
});

test("nguồn content.js: lượt hỏi tự động duy nhất là khối khởi động; mọi chỗ còn lại gọi checkDeleteLive đều mang manual:true; công tắc đọc qua SELLER_APP_MODE (không đọc file)", () => {
  const src = read("content.js");
  const calls = [...src.matchAll(/checkDeleteLive\(([^)]*)\)/g)].map((m) => m[1].trim());
  // định nghĩa không tính (có dạng `checkDeleteLive = async ({ manual...`) — chỉ còn các lời gọi
  assert.deepEqual(calls.sort(), ["", "", "", "{ manual: true }", "{ manual: true }", "{ manual: true }"]);   // + hai lời gọi trong watchUrl (cửa sổ xem: vào shop / thử lại một lần) — vẫn qua cổng autoDeleteCheckAllowed
  const start = src.slice(src.lastIndexOf("  mount();\n  render();"));
  assert.match(start, /checkDeleteLive\(\)\.catch/);
  assert.equal([...start.matchAll(/\b(\w+)\(\)/g)].map((m) => m[1]).filter((n) => !["mount", "render", "showSavedResult", "videoHello", "checkDeleteLive", "catch", "autoOpenDeleteLive", "resumeUiPublish", "resumeUiDelete", "watchUrl"].includes(n)).length, 0, "khối khởi động có lượt gọi lạ");
  assert.match(src, /send\(\{ type: "SELLER_APP_MODE" \}\)/);
  assert.equal(/app-config|getURL/.test(src.replace(/\/\/[^\n]*|\/\*[\s\S]*?\*\//g, "")), false);          // content script không đọc file trong gói extension
  // chỉ MỘT điểm gác trong checkDeleteLive, trước khi gọi Shopee / Hub
  const body = src.slice(src.indexOf("const checkDeleteLive = async"), src.indexOf("const prepareDeleteLive = async"));
  assert.ok(body.indexOf("quietNow") > 0 && body.indexOf("quietNow") < body.indexOf("core.checkDeleteLiveRequest"));
});

test("nguồn popup / trang Cài đặt: chữ nguồn lấy từ HUB_INFO (background); nút 'Kiểm yêu cầu xoá' gửi SELLER_DELLIVE_CHECK; popup.html có id mới", () => {
  const js = read("popup.js");
  assert.match(js, /sendMessage\(\{ type: "HUB_INFO" \}\)/);
  assert.match(js, /\$\("dlCheck"\)\.addEventListener\("click"/);
  const html = read("popup.html");
  for (const id of ["dlCheck", "hubSrc"]) assert.match(html, new RegExp(`id="${id}"[^>]*\\bhidden\\b`));
  assert.match(read("options.html"), /id="appCfg"[^>]*\bhidden\b/);
  assert.match(read("options.js"), /sendMessage\(\{ type: "HUB_INFO" \}\)/);
});

// ── Cờ URL hash "Mở shop để xoá" (#shopee-tools=xoa-sp) ──────────────────────────────────────────────────────────────
test("im lặng + CÓ cờ #shopee-tools=xoa-sp: tự kiểm + đọc SP đang bán (chỉ đọc), mở sẵn kế hoạch chờ gõ số — KHÔNG xoá (không POST nào)", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: true }), hubPending, hash: "#shopee-tools=xoa-sp" });
  await settle();
  assert.ok(c.state.sent.includes("SELLER_DEL_REQ_PENDING"), "phải hỏi Hub yêu cầu xoá");
  assert.ok(c.state.fetches.some((p) => p.endsWith("/search_product_list")), "phải đọc SP đang hoạt động");
  const st = await c.call({ type: "SELLER_DELLIVE_STATUS" });
  assert.equal(st.running, false);
  assert.ok(!c.state.sent.includes("SELLER_DEL_REQ_CLAIM"), "chưa gõ số thì chưa giữ chỗ / chưa xoá");
  assert.ok(!c.state.sent.includes("SELLER_DEL_REQ_RESULT"));
});

test("im lặng + cờ ghép với khoá khác (#a=1&shopee-tools=xoa-sp) vẫn nhận", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: true }), hubPending, hash: "#a=1&shopee-tools=xoa-sp" });
  await settle();
  assert.ok(c.state.sent.includes("SELLER_DEL_REQ_PENDING"));
});

test("im lặng + hash KHÁC / gần giống: KHÔNG làm gì (0 fetch, 0 tin Hub) — chỉ cờ đúng mới đánh thức", async () => {
  for (const hash of ["", "#", "#shopee-tools=xoa", "#shopee-tools=xoa-sp-x", "#x-shopee-tools=xoa-sp", "#SHOPEE-TOOLS=XOA-SP"]) {
    const c = loadContent({ appMode: async () => ({ quiet: true }), hubPending, hash });
    await settle();
    assert.deepEqual(c.state.fetches, [], `hash ${JSON.stringify(hash)}`);
    assert.deepEqual(HUB_NET(c.state), [], `hash ${JSON.stringify(hash)}`);
  }
});

test("có cờ nhưng Hub không có yêu cầu: không bảng xoá, không lỗi", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: true }), hubPending: null, hash: "#shopee-tools=xoa-sp" });
  await settle();
  assert.ok(c.state.sent.includes("SELLER_DEL_REQ_PENDING"));
  assert.ok(!c.state.fetches.some((p) => p.endsWith("/search_product_list")), "không có yêu cầu thì không đọc SP");
});

// ───────── Cửa sổ xem (09/12/2026): im lặng + cờ `deleteCheck` → tự hỏi Hub "shop này có yêu cầu xoá đang chờ không" khi VÀO shop ─────────
// Chỉ shop_info + hỏi Hub (pending / unconfirmed); KHÔNG đọc danh sách SP, KHÔNG xoá. Làn khác của check đơn (không cờ) vẫn im lặng hoàn toàn.

const FILE_VIEW = JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true, url: "https://api.example.com", token: "tok-app" });
// PHẢI bằng NGUYÊN VĂN những gì C# ghi cho cửa sổ xem (ProductManExtension.DungNoiDungCauHinh(url, token, deleteCheck: true) — test C# khoá cùng literal).
assert.equal(FILE_VIEW, '{"source":"orders-app","quietAuto":true,"deleteCheck":true,"url":"https://api.example.com","token":"tok-app"}');
const viewMode = (file = FILE_VIEW) => async () => {
  const cfg = realAppConfig(file, undefined);
  return { quiet: await cfg.isQuiet(), deleteCheck: await cfg.isDeleteCheck() };       // đúng khuôn background (SELLER_APP_MODE)
};
const SHOP7 = "?cnsc_shop_id=7";

test("cửa sổ xem (im lặng + deleteCheck) mở thẳng trong một shop: tự hỏi Hub 1 lần (shop_info + pending), hiện nút 'Xoá các SP đã chọn', KHÔNG đọc danh sách SP", async () => {
  const c = loadContent({ appMode: viewMode(), hubPending, search: SHOP7 });
  await settle();
  assert.deepEqual(c.state.fetches, ["/api/selleraccount/shop_info/"]);                 // chỉ shop_info — không search_product_list / get_draft_product_list
  assert.ok(c.state.sent.includes("SELLER_DEL_REQ_PENDING"));
  assert.equal(c.state.sent.includes("SELLER_DEL_REQ_UNCONFIRMED"), false);          // lượt tự hỏi chỉ một GET `pending`
  assert.equal(c.state.pushes, 0);                                                      // không đồng bộ / không đẩy gì lên Hub
  assert.equal(c.el(".lreq").hidden, false);
  assert.equal(c.el(".lblock").hidden, false);
  assert.match(c.el(".lreqtxt").textContent, /App yêu cầu xoá 1 SP/);
  const st = await c.call({ type: "SELLER_DELLIVE_STATUS" });
  assert.equal(st.request.state, "pending");
  assert.equal(st.running, false);                                                      // chưa xoá gì
});

test("cửa sổ xem + Hub không có yêu cầu cho shop: hỏi xong, không hiện nút", async () => {
  const c = loadContent({ appMode: viewMode(), hubPending: null, search: SHOP7 });
  await settle();
  assert.ok(c.state.hubCalls >= 1);
  assert.equal(c.el(".lreq").hidden, true);
  assert.equal((await c.call({ type: "SELLER_DELLIVE_STATUS" })).request.state, "none");
});

test("cửa sổ xem ở trang CHỌN SHOP (/portal/shop): KHÔNG hỏi gì; SPA đi từ picker vào shop → hỏi đúng lúc đó; đổi trang trong cùng shop không hỏi lại", async () => {
  const c = loadContent({ appMode: viewMode(), hubPending, pathname: "/portal/shop" });
  await settle();
  assert.deepEqual(c.state.fetches, []);
  assert.deepEqual(HUB_NET(c.state), []);
  c.goto("/portal/shop", "?x=1");                                                       // vẫn picker (đổi query): không hỏi
  await settle();
  assert.deepEqual(HUB_NET(c.state), []);

  c.goto("/portal/product/list/live/all", SHOP7);                                       // picker → shop 7
  await settle();
  assert.deepEqual(c.state.fetches, ["/api/selleraccount/shop_info/"]);
  const hubAfterEnter = c.state.hubCalls;
  assert.ok(hubAfterEnter >= 1);
  assert.equal(c.el(".lreq").hidden, false);

  c.goto("/portal/sale/order", SHOP7);                                                  // cùng shop 7, trang khác: không hỏi lại
  await settle();
  assert.equal(c.state.hubCalls, hubAfterEnter);
  assert.equal(c.state.fetches.length, 1);
});

test("cửa sổ xem: sang shop KHÁC thì hỏi ngay; quay lại shop cũ trong vòng 1 phút không hỏi (1 lần / shop / phút), qua 1 phút thì hỏi lại; yêu cầu của shop cũ không dính sang shop mới", async () => {
  const c = loadContent({ appMode: viewMode(), hubPending, search: SHOP7 });
  await settle();
  const base = c.state.hubCalls;
  assert.ok(base >= 1);

  c.clock.t += 5_000;
  c.goto("/portal/shop", "");                                                           // về picker: không hỏi
  await settle();
  assert.equal(c.state.hubCalls, base);
  c.goto("/portal/product/list/live/all", "?cnsc_shop_id=8");                           // shop 8: hỏi ngay
  await settle();
  const afterShop8 = c.state.hubCalls;
  assert.ok(afterShop8 > base);

  c.clock.t += 5_000;
  c.goto("/portal/shop", "");
  c.goto("/portal/product/list/live/all", SHOP7);                                       // lại shop 7 sau 10 giây: vừa hỏi < 60 giây → không hỏi
  await settle();
  assert.equal(c.state.hubCalls, afterShop8);

  c.clock.t += 61_000;
  c.goto("/portal/shop", "");
  c.goto("/portal/product/list/live/all", SHOP7);                                       // quá 1 phút → hỏi lại
  await settle();
  assert.ok(c.state.hubCalls > afterShop8);
  assert.equal(c.state.pushes, 0);
  assert.ok(c.state.fetches.every((p) => p === "/api/selleraccount/shop_info/"), JSON.stringify(c.state.fetches));
});

test("làn check đơn KHÔNG có cờ deleteCheck (chỉ quietAuto): im lặng hoàn toàn dù đang trong shop và dù SPA đổi shop", async () => {
  const c = loadContent({ appMode: viewMode(FILE_QUIET), hubPending, search: SHOP7 });
  await settle();
  c.goto("/portal/shop", "");
  c.goto("/portal/product/list/live/all", "?cnsc_shop_id=8");
  await settle();
  assert.deepEqual(c.state.fetches, []);
  assert.deepEqual(HUB_NET(c.state), []);
  assert.equal(c.state.hubCalls, 0);
});

test("cờ deleteCheck mà KHÔNG im lặng: vô nghĩa (Brave thường vẫn như cũ: hỏi lúc nạp, không tự hỏi thêm khi SPA đổi shop)", async () => {
  const c = loadContent({ appMode: async () => ({ quiet: false, deleteCheck: true }), hubPending, search: SHOP7 });
  await settle();
  const base = c.state.hubCalls;
  assert.ok(base >= 1);                                                                 // lượt hỏi lúc nạp như cũ
  c.goto("/portal/shop", "");
  c.goto("/portal/product/list/live/all", "?cnsc_shop_id=8");
  await settle();
  assert.equal(c.state.hubCalls, base);
});

test("nguồn content.js: lượt tự hỏi của cửa sổ xem đi qua cổng autoDeleteCheckAllowed (im lặng + deleteCheck + không phải picker + 60 giây / shop) và watchUrl chỉ hỏi khi đổi khoá shop", () => {
  const src = read("content.js");
  const gate = src.slice(src.indexOf("const autoDeleteCheckAllowed"), src.indexOf("const checkDeleteLive = async"));
  assert.match(gate, /quietNow !== true \|\| deleteCheckNow !== true/);
  assert.match(gate, /dangOTrangChonShop\(url\)/);
  assert.match(gate, /AUTO_CHECK_GAP_MS/);
  assert.match(src, /const AUTO_CHECK_GAP_MS = 60_000/);
  assert.match(src, /if \(key === lastKey\) return;/);                                // đổi trang trong cùng shop không hỏi
});

// ───────── Vòng sửa sau phản biện (09/12/2026): đổi shop SPA gỡ kế hoạch chờ; quay lại shop cũ trong 60 giây vẫn thấy nút đã cất ─────────
test("SPA đổi shop: kế hoạch xoá SP CÒN CHỜ xác nhận của shop trước bị gỡ (panel ẩn, STATUS.pending = null) — cả cửa sổ xem lẫn Brave thường; cùng shop đổi trang thì giữ", async () => {
  for (const [name, mode] of [["cửa sổ xem", viewMode()], ["Brave thường", async () => ({ quiet: false })]]) {
    const c = loadContent({ appMode: mode, hubPending, search: SHOP7 });
    await settle();
    const prep = await c.call({ type: "SELLER_DELLIVE_PREPARE" });
    assert.equal(prep.ok, true, `${name}: ${prep.error}`);
    assert.ok((await c.call({ type: "SELLER_DELLIVE_STATUS" })).pending, name);
    c.goto("/portal/sale/order", SHOP7);                                                // cùng shop 7: kế hoạch còn
    await settle();
    assert.ok((await c.call({ type: "SELLER_DELLIVE_STATUS" })).pending, `${name}: cùng shop không được gỡ`);
    c.goto("/portal/product/list/live/all", "?cnsc_shop_id=8");                         // sang shop 8: gỡ
    await settle();
    assert.equal((await c.call({ type: "SELLER_DELLIVE_STATUS" })).pending, null, name);
    assert.equal(c.el(".lpanel").hidden, true, name);
    const stale = await c.call({ type: "SELLER_DELLIVE_CONFIRM", planId: prep.summary.planId });   // và xác nhận kế hoạch cũ bị từ chối
    assert.equal(stale.ok, false, name);
  }
});

test("cửa sổ xem: quay lại shop cũ trong 60 giây (lượt hỏi bị giới hạn) vẫn hiện nút 'Xoá các SP đã chọn' từ kết quả đã cất; chỉ xoá về 'unknown' khi lượt hỏi thật sự chạy lại", async () => {
  const c = loadContent({ appMode: viewMode(), hubPending, search: SHOP7 });
  await settle();
  assert.equal(c.el(".lreq").hidden, false);
  c.clock.t += 5_000;
  c.goto("/portal/shop", "");
  c.goto("/portal/product/list/live/all", "?cnsc_shop_id=8");
  await settle();
  const base = c.state.hubCalls;
  c.clock.t += 5_000;
  c.goto("/portal/shop", "");
  c.goto("/portal/product/list/live/all", SHOP7);                                       // shop 7 sau 10 giây: KHÔNG hỏi lại…
  await settle();
  assert.equal(c.state.hubCalls, base);
  assert.equal(c.el(".lreq").hidden, false, "…nhưng nút phải còn (hiện kết quả đã cất của shop 7)");
  assert.equal((await c.call({ type: "SELLER_DELLIVE_STATUS" })).request.state, "pending");
  // shop chưa từng hỏi (không có gì cất) thì vẫn bắt đầu từ 'unknown' rồi hỏi
  c.goto("/portal/product/list/live/all", "?cnsc_shop_id=9");
  await settle();
  assert.ok(c.state.hubCalls > base);
});

test("cửa sổ xem: kết quả 'none' / 'error' của shop cũng được cất — quay lại trong 60 giây thì hiện đúng trạng thái đó (không bật nút oan)", async () => {
  const c = loadContent({ appMode: viewMode(), hubPending: null, search: SHOP7 });
  await settle();
  assert.equal(c.el(".lreq").hidden, true);
  c.clock.t += 5_000;
  c.goto("/portal/shop", "");
  c.goto("/portal/product/list/live/all", "?cnsc_shop_id=8");
  await settle();
  c.clock.t += 5_000;
  c.goto("/portal/shop", "");
  c.goto("/portal/product/list/live/all", SHOP7);
  await settle();
  assert.equal((await c.call({ type: "SELLER_DELLIVE_STATUS" })).request.state, "none");
  assert.equal(c.el(".lreq").hidden, true);
});
