// Trang chọn shop (Seller Centre "list shop", /portal/shop) = CHƯA mở shop: nút nổi (content.js) và popup (popup.js) khoá mọi nút BẮT ĐẦU việc, hiện gợi ý; nút Dừng giữ nguyên.
// Khoá: (1) bảng URL của hàm thuần (hai bản sao trong content.js / popup.js phải KHỚP nhau); (2) dock: /portal/shop → nút khoá + gợi ý, đổi URL (SPA) → bật lại; (3) popup ở trang chọn shop → nút khoá.
// Chạy: node --test "tests/*.test.mjs" (từ extensions/shopee-seller-sync).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import vm from "node:vm";
import { pathToFileURL, fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const read = (f) => readSrc(path.join(ROOT, f));
const CORE = read("sync-core.js");
const CONTENT = read("content.js");
const POPUP = read("popup.js");
const HINT = "Chọn một shop trong danh sách để thao tác.";
const realSetTimeout = setTimeout;
const tick = () => new Promise((r) => realSetTimeout(r, 0));
const settle = async () => { for (let i = 0; i < 12; i++) await tick(); };

// [url, đang ở trang chọn shop?]
const TABLE = [
  ["https://banhang.shopee.vn/portal/shop", true],
  ["https://banhang.shopee.vn/portal/shop/", true],
  ["https://banhang.shopee.vn/portal/shop?foo=1", true],
  ["https://banhang.shopee.vn/portal/shop/?foo=1#abc", true],
  ["https://banhang.shopee.vn/portal/shop#x", true],
  ["https://banhang.shopee.vn/portal/shop?cnsc_shop_id=123456", false],
  ["https://banhang.shopee.vn/portal/shop/?a=b&cnsc_shop_id=99", false],
  ["https://banhang.shopee.vn/portal/shop?cnsc_shop_id=abc", true],
  ["https://banhang.shopee.vn/portal/shop?cnsc_shop_id=", true],
  ["https://banhang.shopee.vn/portal/product/list/all", false],
  ["https://banhang.shopee.vn/portal/product/list/draft?cnsc_shop_id=5", false],
  ["https://banhang.shopee.vn/portal/sale/order", false],
  ["https://banhang.shopee.vn/portal/shopping", false],
  ["https://banhang.shopee.vn/portal/shop/settings", false],
  ["https://banhang.shopee.vn/", false],
  ["https://shopee.vn/portal/shop", false],
  ["https://example.com/portal/shop", false],
  ["https://banhang.shopee.vn.evil.com/portal/shop", false],
  ["", false],
  [undefined, false],
  ["không phải url", false],
];

/** Lấy hàm thuần từ mã nguồn (cả hai file) để chạy trực tiếp. */
const extractRule = (src) => {
  const m = src.match(/const dangOTrangChonShop = \(url\) => \{[\s\S]*?\n\s*\};/);
  assert.ok(m, "không thấy dangOTrangChonShop");
  return new Function("URL", `return (${m[0].replace(/^const dangOTrangChonShop = /, "").replace(/;$/, "")});`)(URL);
};

test("hàm thuần dangOTrangChonShop: bảng URL (cả bản trong content.js lẫn popup.js)", () => {
  for (const src of [CONTENT, POPUP]) {
    const rule = extractRule(src);
    for (const [url, want] of TABLE) assert.equal(rule(url), want, String(url));
  }
});

test("hai bản sao (content.js / popup.js) giống nhau từng chữ", () => {
  const body = (src) => src.match(/const dangOTrangChonShop = \(url\) => \{[\s\S]*?\n\s*\};/)[0].split("\n").map((l) => l.trim()).join("\n");
  assert.equal(body(CONTENT), body(POPUP));
  assert.equal(CONTENT.match(/const NO_SHOP_HINT = "([^"]*)"/)[1], HINT);
  assert.equal(POPUP.match(/const NO_SHOP_HINT = "([^"]*)"/)[1], HINT);
  assert.equal(/dangOTrangChonShop/.test(CORE), false, "sync-core.js không được thêm hàm này");
});

const loadDock = (href) => {
  const els = new Map();
  const intervals = [];
  const mk = () => { const h = {}; return { style: {}, hidden: false, disabled: false, textContent: "", value: "", innerHTML: "", title: "", addEventListener(t, f) { h[t] = f; }, handlers: h, classList: { add() {}, remove() {}, toggle() {} }, setAttribute() {}, appendChild() {}, click() {}, focus() {}, select() {}, scrollTop: 0 }; };
  const root = { innerHTML: "", querySelector: (sel) => { if (!els.has(sel)) els.set(sel, mk()); return els.get(sel); } };
  const host = { ...mk(), attachShadow: () => root };
  const loc = { href, origin: "https://banhang.shopee.vn", pathname: new URL(href).pathname, hash: "", reload() {} };
  const ok = (data) => ({ ok: true, status: 200, json: async () => ({ code: 0, message: "succ", data }), text: async () => "{}" });
  const ctx = vm.createContext({
    URL, Date, Math, JSON, Number, String, Array, Object, Set, Error, Promise, encodeURIComponent, AbortController,
    console: { log() {} },
    setTimeout: (f, ms) => { if (ms >= 2_500 && !(ms >= 5_000 && ms <= 10_000)) return realSetTimeout(f, ms); f(); return 0; }, clearTimeout: () => {},
    setInterval: (f) => { intervals.push(f); return intervals.length; }, clearInterval: () => {},
    fetch: async () => ok({ products: [], page_info: { cursor: "", total: 0 } }),
    navigator: { clipboard: { writeText: async () => {} } },
    document: { body: host, createElement: () => host },
    localStorage: { getItem: () => null },
    sessionStorage: { getItem: () => null, setItem() {}, removeItem() {} },
    location: loc,
    chrome: {
      runtime: {
        sendMessage: async (msg) => (msg.type === "SELLER_APP_MODE" ? { quiet: true } : msg.type === "SELLER_VIDEO_HELLO" ? { action: "none" } : { ok: true }),
        onMessage: { addListener() {} },
      },
    },
  });
  ctx.globalThis = ctx; ctx.window = ctx;
  ctx.addEventListener = () => {}; ctx.removeEventListener = () => {}; ctx.postMessage = () => {};
  vm.runInContext(CORE, ctx);
  vm.runInContext(CONTENT, ctx);
  const go = async (to) => { loc.href = to; loc.pathname = new URL(to).pathname; for (const f of intervals) await f(); await settle(); };
  return { el: (sel) => root.querySelector(sel), go };
};

const START = [".sync", ".del", ".go", ".pub", ".pgo", ".lview", ".lreconf", ".lgo", ".vbtn", ".vgo"];
const STOP = [".stop", ".pstop", ".lstop", ".vstop"];

test("dock ở /portal/shop: mọi nút bắt đầu bị khoá + gợi ý hiện; đổi URL (SPA, không tải lại) sang trang SP → bật lại, gợi ý mất; về /portal/shop → khoá lại", async () => {
  const t = loadDock("https://banhang.shopee.vn/portal/shop");
  await settle();
  for (const s of START) assert.equal(t.el(s).disabled, true, `${s} phải bị khoá ở trang chọn shop`);
  for (const s of STOP) assert.equal(t.el(s).disabled, false, `${s} (nút Dừng) không bị luật này khoá`);
  assert.equal(t.el(".notebox").hidden, false);
  assert.match(t.el(".note").textContent, new RegExp(HINT));
  await t.go("https://banhang.shopee.vn/portal/product/list/all");
  for (const s of START) assert.equal(t.el(s).disabled, false, `${s} phải bật khi đã vào shop`);
  assert.equal(t.el(".note").textContent.includes(HINT), false);
  assert.equal(t.el(".notebox").hidden, true);
  await t.go("https://banhang.shopee.vn/portal/shop/?x=1");
  for (const s of START) assert.equal(t.el(s).disabled, true, `${s} khoá lại`);
  assert.match(t.el(".note").textContent, new RegExp(HINT));
});

test("dock ở trang trong shop (hoặc có cnsc_shop_id) thì không bị khoá", async () => {
  for (const url of ["https://banhang.shopee.vn/portal/product/list/live/all", "https://banhang.shopee.vn/portal/shop?cnsc_shop_id=77"]) {
    const t = loadDock(url);
    await settle();
    for (const s of START) assert.equal(t.el(s).disabled, false, `${s} @ ${url}`);
  }
});

test("nguồn content.js: các nút Dừng không phụ thuộc noShop", () => {
  for (const name of ["vStopBtn", "lStop", "pubStopBtn", "stopBtn"]) {
    const m = CONTENT.match(new RegExp(`\\n\\s*${name}\\.disabled = ([^\\n]*)`));
    assert.ok(m, name);
    assert.equal(/noShop|busy/.test(m[1]), false, `${name}.disabled = ${m[1]}`);
  }
});

let copySeq = 0;
const loadPopup = async (url) => {
  const els = new Map();
  const mk = () => { const handlers = {}; return { hidden: false, disabled: false, textContent: "", className: "", value: "", addEventListener: (t, f) => { handlers[t] = f; }, handlers }; };
  const el = (id) => { if (!els.has(id)) els.set(id, mk()); return els.get(id); };
  const saved = {};
  const set = (k, v) => { saved[k] = Object.getOwnPropertyDescriptor(globalThis, k); Object.defineProperty(globalThis, k, { value: v, configurable: true, writable: true }); };
  const idle = { running: false, stopping: false, progress: null, pending: null, request: { state: "none" }, unconfirmed: null, queuedResults: 0 };
  set("document", { getElementById: el });
  set("setInterval", () => 1);
  set("navigator", { clipboard: { writeText: async () => {} } });
  set("chrome", {
    tabs: { query: async () => [{ id: 1, url }], sendMessage: async () => idle },
    storage: { local: { get: async () => ({}) } },
    runtime: { openOptionsPage: () => {}, sendMessage: async () => ({}) },
  });
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "popup-noshop-"));
  const file = path.join(dir, `popup-${++copySeq}.mjs`);
  fs.writeFileSync(file, POPUP);
  try { await import(pathToFileURL(file).href); } finally { fs.rmSync(dir, { recursive: true, force: true }); }
  await settle();
  const restore = () => { for (const [k, d] of Object.entries(saved)) { if (d) Object.defineProperty(globalThis, k, d); else delete globalThis[k]; } };
  return { el, restore };
};
const POPUP_START = ["syncBtn", "vidBtn", "delBtn", "pubBtn", "dlView", "dlReconf", "dlCheck"];

test("popup mở ở /portal/shop: mọi nút bắt đầu bị khoá (kể cả sau khi các vòng làm mới chạy) + gợi ý ở ô kết quả; nút Dừng không bị khoá", async () => {
  const p = await loadPopup("https://banhang.shopee.vn/portal/shop");
  try {
    for (const id of POPUP_START) assert.equal(p.el(id).disabled, true, id);
    assert.equal(p.el("result").textContent, HINT);
    for (const id of ["stopBtn", "pubStopBtn", "dlStop", "vidStopBtn"]) assert.equal(p.el(id).disabled, false, id);
  } finally { p.restore(); }
});

test("popup mở ở trang trong shop: nút không bị khoá, không có gợi ý", async () => {
  const p = await loadPopup("https://banhang.shopee.vn/portal/product/list/all");
  try {
    for (const id of POPUP_START) assert.equal(p.el(id).disabled, false, id);
    assert.notEqual(p.el("result").textContent, HINT);
  } finally { p.restore(); }
});
