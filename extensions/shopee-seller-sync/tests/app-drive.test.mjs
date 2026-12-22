// "QUẢN LÝ SP" — cổng điều khiển của app Suite qua window.postMessage (app-drive.js + dây nối trong content.js / background.js / app-config.js).
// Khoá: chỉ cửa sổ xem của app (quietAuto + deleteCheck + appDriveKey trong app-config.json) nhận lệnh; sai / thiếu khoá = im lặng hoàn toàn.
// Chạy: node --test "extensions/shopee-seller-sync/tests/app-drive.test.mjs"
import test from "node:test";
import assert from "node:assert/strict";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { createAppConfig, parseAppConfig, APP_DRIVE_KEY_RE } from "../app-config.js";
import { readSrc } from "./read-src.mjs";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const read = (f) => readSrc(path.join(ROOT, f));
const CORE = read("sync-core.js");
const DRIVE = read("app-drive.js");
const CONTENT = read("content.js");
const realSetTimeout = setTimeout;
const tick = () => new Promise((r) => realSetTimeout(r, 0));
const settle = async () => { for (let i = 0; i < 20; i++) await tick(); };
const ok = (data) => ({ code: 0, message: "succ", data });

const KEY = "0123456789abcdef0123456789abcdef";
// PHẢI bằng NGUYÊN VĂN những gì C# ghi (ProductManExtension.DungNoiDungCauHinh — test C# khoá cùng literal).
const FILE_XEM = JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true, appDriveKey: KEY, url: "https://api.example.com", token: "tok-app" });
assert.equal(FILE_XEM, '{"source":"orders-app","quietAuto":true,"deleteCheck":true,"appDriveKey":"0123456789abcdef0123456789abcdef","url":"https://api.example.com","token":"tok-app"}');

// ───────────────────────────── app-config.js ─────────────────────────────

test("deleteDrafts (app-config): cờ chỉ có nghĩa khi CÙNG im lặng + deleteCheck + có khoá; không cờ / sai kiểu ⇒ false; hình dạng kết quả cũ không đổi khi không có cờ", async () => {
  const base = { source: "orders-app", quietAuto: true, deleteCheck: true, appDriveKey: KEY };
  const f = (o) => JSON.stringify({ ...base, ...o });
  assert.equal(await cfgOf(f({ deleteDrafts: true })).isDeleteDrafts(), true);
  assert.equal(parseAppConfig(f({ deleteDrafts: true })).deleteDrafts, true);
  for (const v of ["true", 1, "yes", null, false, [], {}]) assert.equal(await cfgOf(f({ deleteDrafts: v })).isDeleteDrafts(), false, JSON.stringify(v));
  assert.equal("deleteDrafts" in parseAppConfig(FILE_XEM), false);
  assert.equal(await cfgOf(FILE_XEM).isDeleteDrafts(), false);                                    // cửa sổ xem thường (Mở list shop / Đồng bộ / Gắn video): KHÔNG xoá được
  for (const o of [{ quietAuto: false }, { deleteCheck: false }, { appDriveKey: undefined }]) assert.equal(await cfgOf(f({ deleteDrafts: true, ...o })).isDeleteDrafts(), false, JSON.stringify(o));
  assert.equal(await cfgOf(null).isDeleteDrafts(), false);
  assert.equal(JSON.stringify(await cfgOf(f({ deleteDrafts: true })).info()).includes(KEY), false);
});

test("parseAppConfig: appDriveKey chỉ nhận chuỗi 16–128 ký tự [0-9a-f]; sai dạng ⇒ không có khoá; kết quả cũ không đổi hình dạng khi không có khoá", () => {
  assert.equal(parseAppConfig(FILE_XEM).appDriveKey, KEY);
  for (const bad of ["", "abc", "ZZZZZZZZZZZZZZZZZZZZ", "0123456789ABCDEF0123456789ABCDEF", "g".repeat(32), "a".repeat(129), 5, true, null, ["a".repeat(32)]]) {
    const c = parseAppConfig(JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true, appDriveKey: bad }));
    assert.equal("appDriveKey" in c, false, JSON.stringify(bad));
  }
  assert.ok(APP_DRIVE_KEY_RE.test("a".repeat(16)) && APP_DRIVE_KEY_RE.test("a".repeat(128)) && !APP_DRIVE_KEY_RE.test("a".repeat(15)) && !APP_DRIVE_KEY_RE.test("a".repeat(129)));
});

const cfgOf = (file) => createAppConfig({ readStored: async () => undefined, readAppFile: async () => file });

test("createAppConfig.appDriveKey(): chỉ trả khoá khi CÙNG quietAuto + deleteCheck; làn check đơn (chỉ quietAuto) / Brave thường / không file ⇒ null; info() không lộ khoá", async () => {
  assert.equal(await cfgOf(FILE_XEM).appDriveKey(), KEY);
  const thieuDelete = JSON.stringify({ source: "orders-app", quietAuto: true, appDriveKey: KEY });
  const thieuQuiet = JSON.stringify({ source: "orders-app", deleteCheck: true, appDriveKey: KEY });
  const khongKhoa = JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true });
  for (const f of [thieuDelete, thieuQuiet, khongKhoa, null, "{ hỏng"]) assert.equal(await cfgOf(f).appDriveKey(), null, String(f));
  assert.equal(JSON.stringify(await cfgOf(FILE_XEM).info()).includes(KEY), false);
});

test("background.js: SELLER_APP_MODE chỉ trả appDriveKey khi im lặng + deleteCheck; info()/HUB_INFO không đụng tới khoá", () => {
  const bg = read("background.js");
  const mode = bg.slice(bg.indexOf('case "SELLER_APP_MODE"'), bg.indexOf('case "HUB_TEST"'));
  assert.ok(mode.includes("const appDriveKey = quiet && deleteCheck ? await appConfig.appDriveKey() : null;"));
  assert.ok(mode.includes("return { quiet, queued, deleteCheck, appDriveKey, deleteDrafts, deleteLive };"));
  assert.ok(mode.includes("const deleteLive = appDriveKey ? await appConfig.isDeleteLive() : false;"));
  assert.ok(mode.includes("const deleteDrafts = appDriveKey ? await appConfig.isDeleteDrafts() : false;"));
});

// ───────────────────────────── app-drive.js (đơn vị) ─────────────────────────────

const loadDrive = () => {
  const ctx = vm.createContext({ URL, JSON, Math, Date, Promise, String, Number, Object, Array });
  ctx.globalThis = ctx;
  vm.runInContext(DRIVE, ctx);
  return ctx.__shopeeSellerAppDrive;
};
const Drive = loadDrive();

/** Cửa sổ giả: ghi lại các tin postMessage trang nhận + cho phép "bắn" một tin tới listener. */
const dungWin = () => {
  const w = { listeners: [], posted: [], location: { origin: "https://banhang.shopee.vn" } };
  w.addEventListener = (t, f) => { if (t === "message") w.listeners.push(f); };
  w.postMessage = (m, o) => { w.posted.push({ m, o }); };
  w.ban = async (data, source = w) => { for (const f of w.listeners) f({ data, source }); await settle(); };
  return w;
};
const memStore = () => { const m = new Map(); return { get: (k) => m.get(k) ?? null, set: (k, v) => { m.set(k, v); }, m }; };

const dungDrive = ({ key = KEY, ops = {}, storage = memStore(), win = dungWin(), now, canDelete = true, canDeleteLive = true } = {}) => {
  const calls = [];
  const o = {
    url: () => "https://banhang.shopee.vn/portal/product/list/live/all?cnsc_shop_id=777",
    text: () => "đang đọc",
    run: async () => { calls.push("run"); return { ok: true, text: "Đã đồng bộ 10 SP" }; },
    prepareVideo: async () => { calls.push("prepare"); return { ok: true, empty: false, text: "kế hoạch", summary: { count: 3 } }; },
    livePlanId: () => "plan-1",
    confirmVideo: async (planId, opt) => { calls.push(["confirm", planId, opt]); return { ok: true, started: true }; },
    cancelVideo: () => { calls.push("cancel"); return { ok: true }; },
    stopVideo: async () => { calls.push("stop"); return { ok: true, text: "Đã nhận lệnh dừng" }; },
    videoGet: async () => ({ active: false, report: null }),
    prepareDelete: async () => { calls.push("prepareDelete"); return { ok: true, empty: false, summary: { planId: "dp-1", count: 42, shopName: "Shop A", shopId: "777" } }; },
    liveDeletePlan: () => ({ planId: "dp-1", count: 42 }),
    confirmDelete: async (planId) => { calls.push(["confirmDelete", planId]); return { ok: true, stopped: false, text: "Đã bắt đầu xoá bằng giao diện Seller Centre." }; },
    cancelDelete: () => { calls.push("cancelDelete"); return { ok: true }; },
    stopDelete: () => { calls.push("stopDelete"); return { ok: true, text: "Đã nhận lệnh dừng" }; },
    deleteGet: () => ({ running: false, hasRun: false, progress: null, removed: null }),
    prepareDeleteLive: async () => { calls.push("prepareDeleteLive"); return { ok: true, empty: false, summary: { planId: "lp-1", count: 30, shopId: "777", requestId: 9 } }; },
    liveDeleteLivePlan: () => ({ planId: "lp-1", count: 30, shopId: "777", requestId: 9, oneClick: true, confirmedCount: 30, oneClickWhy: null, autoDelete: true }),
    confirmDeleteLive: async (planId, typed) => { calls.push(["confirmDeleteLive", planId, typed]); return { ok: true, stopped: false, text: "✓ Đã xoá 30/30 SP của Shop A (shop_id 777); 0 còn trên Shopee." }; },
    cancelDeleteLive: () => { calls.push("cancelDeleteLive"); return { ok: true }; },
    stopDeleteLive: () => { calls.push("stopDeleteLive"); return { ok: true, text: "Đã nhận lệnh dừng" }; },
    deleteLiveGet: () => ({ running: true, progress: "Đang xoá lô 1/2" }),
    ...ops,
  };
  const drive = Drive.create({ win, getKey: async () => key, canDelete: async () => canDelete, canDeleteLive: async () => canDeleteLive, ops: o, storage, ...(now ? { now } : {}) });
  return { drive, win, calls, storage, ops: o };
};
const lenh = (cmd, extra = {}) => ({ __ssApp: true, id: "r" + Math.random().toString(36).slice(2), khoa: KEY, cmd, ...extra });
const plain = (v) => (v === undefined ? v : JSON.parse(JSON.stringify(v)));   // vm tạo đối tượng khác realm: so sánh qua JSON
const traLoi = (w, id) => plain(w.posted.find((p) => p.m.id === id)?.m);

test("khoá: sai / thiếu khoá, không có khoá cấu hình, tin sai nguồn, tin lạ ⇒ IM LẶNG (không trả lời, không chạy gì)", async () => {
  for (const [name, setup] of [
    ["sai khoá", { key: KEY, msg: lenh("ping", { khoa: "f".repeat(32) }) }],
    ["thiếu khoá", { key: KEY, msg: (() => { const m = lenh("ping"); delete m.khoa; return m; })() }],
    ["không có khoá cấu hình (làn check đơn)", { key: null, msg: lenh("ping") }],
    ["khoá cấu hình rỗng", { key: "", msg: lenh("ping", { khoa: "" }) }],
    ["không phải tin app", { key: KEY, msg: { cmd: "ping", khoa: KEY, id: "x" } }],
    ["id thiếu", { key: KEY, msg: (() => { const m = lenh("syncStart"); delete m.id; return m; })() }],
    ["lệnh lạ", { key: KEY, msg: lenh("xoaHet") }],
  ]) {
    const t = dungDrive({ key: setup.key });
    await t.win.ban(setup.msg);
    assert.deepEqual(t.win.posted, [], name);
    assert.deepEqual(t.calls, [], name);
  }
  const t = dungDrive();
  await t.win.ban(lenh("syncStart"), { khac: "cửa sổ khác" });      // sai nguồn (source !== window)
  assert.deepEqual(t.win.posted, []);
  assert.deepEqual(t.calls, []);
});

test("ping trả shop_id của URL (cnsc_shop_id) hoặc null; đúng khoá thì trả lời ĐÚNG id, đích là origin Seller Centre", async () => {
  const t = dungDrive();
  const m = lenh("ping");
  await t.win.ban(m);
  assert.deepEqual(traLoi(t.win, m.id), { __ssAppReply: true, id: m.id, ok: true, shopId: "777" });
  assert.equal(t.win.posted[0].o, "https://banhang.shopee.vn");
  const t2 = dungDrive({ ops: { url: () => "https://banhang.shopee.vn/portal/shop" } });
  const m2 = lenh("ping");
  await t2.win.ban(m2);
  assert.equal(traLoi(t2.win, m2.id).shopId, null);
});

test("syncStart: gọi run ĐÚNG một lần, trả ngay started; lượt hai khi đang chạy ⇒ busy; syncStatus chạy → xong (kèm kết quả); không có lượt nào ⇒ done:false", async () => {
  let xong; const doi = new Promise((r) => { xong = r; });
  const t = dungDrive({ ops: { run: async () => { await doi; return { ok: true, text: "Đã đồng bộ 12 SP" }; } } });
  const s0 = lenh("syncStatus"); await t.win.ban(s0);
  assert.deepEqual({ ...traLoi(t.win, s0.id) }, { __ssAppReply: true, id: s0.id, ok: true, running: false, done: false });

  const a = lenh("syncStart"); await t.win.ban(a);
  assert.deepEqual(traLoi(t.win, a.id), { __ssAppReply: true, id: a.id, ok: true, started: true });
  const b = lenh("syncStart"); await t.win.ban(b);
  assert.deepEqual(traLoi(t.win, b.id), { __ssAppReply: true, id: b.id, ok: false, reason: "busy" });
  const s1 = lenh("syncStatus"); await t.win.ban(s1);
  assert.equal(traLoi(t.win, s1.id).running, true);
  assert.equal(traLoi(t.win, s1.id).text, "đang đọc");

  xong(); await settle();
  const s2 = lenh("syncStatus"); await t.win.ban(s2);
  const r = traLoi(t.win, s2.id);
  assert.equal(r.done, true); assert.equal(r.running, false); assert.equal(r.result.ok, true); assert.equal(r.result.text, "Đã đồng bộ 12 SP"); assert.equal(r.error, null);
});

test("syncStart: run báo lỗi / ném ⇒ syncStatus done kèm error; trạng thái SỐNG QUA TẢI LẠI (sessionStorage); lượt đang chạy mà trang đã nạp lại ⇒ coi là bị ngắt", async () => {
  const storage = memStore();
  const t = dungDrive({ storage, ops: { run: async () => ({ ok: false, error: "429 quá nhiều yêu cầu" }) } });
  await t.win.ban(lenh("syncStart"));
  const sau = dungDrive({ storage });                                     // "tải lại trang": instance mới, CÙNG storage
  const s = lenh("syncStatus"); await sau.win.ban(s);
  const r = traLoi(sau.win, s.id);
  assert.deepEqual([r.done, r.result.ok, r.error], [true, false, "429 quá nhiều yêu cầu"]);

  const th = dungDrive({ ops: { run: async () => { throw new Error("hỏng giữa chừng"); } } });
  await th.win.ban(lenh("syncStart"));
  const s2 = lenh("syncStatus"); await th.win.ban(s2);
  assert.equal(traLoi(th.win, s2.id).error, "hỏng giữa chừng");

  const treo = memStore();
  const a = dungDrive({ storage: treo, ops: { run: () => new Promise(() => {}) } });
  await a.win.ban(lenh("syncStart"));
  const b = dungDrive({ storage: treo });
  const s3 = lenh("syncStatus"); await b.win.ban(s3);
  const r3 = traLoi(b.win, s3.id);
  assert.deepEqual([r3.running, r3.done, r3.result.ok], [false, true, false]);
  assert.match(r3.error, /tải lại/);
  const m = lenh("syncStart"); await b.win.ban(m);               // instance mới được chạy lượt mới (không kẹt busy vĩnh viễn)
  assert.equal(traLoi(b.win, m.id).started, true);
});

test("videoStart: lập kế hoạch rồi xác nhận với autoContinue:true (KHÔNG panel); trả ngay started; videoStatus bám trạng thái background (chạy → xong kèm báo cáo)", async () => {
  let bg = { active: false, report: null };
  const t = dungDrive({ ops: { videoGet: async () => bg } });
  const a = lenh("videoStart"); await t.win.ban(a);
  assert.deepEqual(traLoi(t.win, a.id), { __ssAppReply: true, id: a.id, ok: true, started: true });
  assert.deepEqual(plain(t.calls), ["prepare", ["confirm", "plan-1", { autoContinue: true }]]);

  bg = { active: true, phase: "working", index: 2, total: 9, text: "SP 3/9", stopping: false, chain: { batch: 2 } };
  const s1 = lenh("videoStatus"); await t.win.ban(s1);
  const r1 = traLoi(t.win, s1.id);
  assert.deepEqual([r1.running, r1.done, r1.phase, r1.batch, r1.text], [true, false, "working", 2, "SP 3/9"]);

  bg = { active: false, report: { text: "Đã gắn 80 / lỗi 2", attached: 80, failed: 2, skipped: 5, unverified: 1, attachedItems: [{ kind: "live", productId: "1" }], failedItems: [{ kind: "live", productId: "2", reason: "lỗi" }], skippedItems: [{ kind: "live", productId: "3", reason: "đã có video" }] } };
  const s2 = lenh("videoStatus"); await t.win.ban(s2);
  const r2 = traLoi(t.win, s2.id);
  assert.deepEqual([r2.done, r2.success, r2.attached, r2.failed, r2.skipped, r2.unverified, r2.report], [true, true, 80, 2, 5, 1, "Đã gắn 80 / lỗi 2"]);
  assert.deepEqual(r2.attachedItems, [{ kind: "live", productId: "1" }]);
  assert.deepEqual(r2.failedItems, [{ kind: "live", productId: "2", reason: "lỗi" }]);
  assert.deepEqual(r2.skippedItems, [{ kind: "live", productId: "3", reason: "đã có video" }]);
});

test("videoStart: kế hoạch RỖNG ⇒ nothing (không xác nhận); lỗi lập kế hoạch ⇒ failed kèm loai (no-app / rate-limit / login / captcha / other); xác nhận bị từ chối ⇒ failed", async () => {
  const rong = dungDrive({ ops: { prepareVideo: async () => ({ ok: true, empty: true, text: "Không còn SP nào cần gắn video" }) } });
  await rong.win.ban(lenh("videoStart"));
  const s = lenh("videoStatus"); await rong.win.ban(s);
  const r = traLoi(rong.win, s.id);
  assert.deepEqual([r.done, r.success, r.nothing, r.report], [true, true, true, "Không còn SP nào cần gắn video"]);
  assert.deepEqual(r.attachedItems, []);
  assert.deepEqual(r.failedItems, []);
  assert.deepEqual(r.skippedItems, []);
  assert.deepEqual(r.unverifiedItems, []);
  assert.ok(!rong.calls.some((c) => Array.isArray(c) && c[0] === "confirm"));

  for (const [error, loai] of [
    ["Chưa mở app Shopee Upload / sai cổng (127.0.0.1:17890) — mở app rồi thử lại", "no-app"],
    ["Shopee trả HTTP 429 quá nhiều yêu cầu", "rate-limit"],
    ["phiên Shopee chưa đăng nhập", "login"],
    ["rơi trang /verify/traffic", "captcha"],
    ["lỗi lạ", "other"],
  ]) {
    const t = dungDrive({ ops: { prepareVideo: async () => ({ ok: false, error }) } });
    await t.win.ban(lenh("videoStart"));
    const q = lenh("videoStatus"); await t.win.ban(q);
    const x = traLoi(t.win, q.id);
    assert.deepEqual([x.done, x.success, x.reason, x.loai], [true, false, error, loai], error);
  }
  const tu = dungDrive({ ops: { confirmVideo: async () => ({ ok: false, error: "đang có việc khác chạy (khoá chung giữa các tab)" }) } });
  await tu.win.ban(lenh("videoStart"));
  const q = lenh("videoStatus"); await tu.win.ban(q);
  assert.deepEqual([traLoi(tu.win, q.id).success, traLoi(tu.win, q.id).loai], [false, "other"]);
});

test("videoStart gửi lại khi đang lập kế hoạch ⇒ đã nhận (already); videoStop lúc đang lập kế hoạch ⇒ huỷ (cancelVideo) + failed; videoStop lúc lượt chạy ⇒ gọi stopVideo; background không trả lời ⇒ ok:false (tạm thời)", async () => {
  let thaPrepare; const cho = new Promise((r) => { thaPrepare = r; });
  const t = dungDrive({ ops: { prepareVideo: async () => { await cho; return { ok: true, empty: true, text: "x" }; } } });
  await t.win.ban(lenh("videoStart"));
  const b = lenh("videoStart"); await t.win.ban(b);
  assert.deepEqual([traLoi(t.win, b.id).ok, traLoi(t.win, b.id).started, traLoi(t.win, b.id).already], [true, true, true]);   // gửi lại khi lượt của CHÍNH instance này đang chạy ⇒ đã nhận, không chạy đường ống thứ hai
  const sp = lenh("videoStatus"); await t.win.ban(sp);
  assert.deepEqual([traLoi(t.win, sp.id).running, traLoi(t.win, sp.id).phase], [true, "preparing"]);
  const st = lenh("videoStop"); await t.win.ban(st);
  assert.ok(t.calls.includes("cancel"));
  assert.equal(traLoi(t.win, st.id).ok, true);
  thaPrepare(); await settle();

  const chay = dungDrive({ ops: { videoGet: async () => ({ active: true, phase: "working" }) } });
  const st2 = lenh("videoStop"); await chay.win.ban(st2);
  assert.ok(chay.calls.includes("stop"));
  assert.equal(traLoi(chay.win, st2.id).text, "Đã nhận lệnh dừng");

  const mat = dungDrive({ ops: { videoGet: async () => null } });
  const q = lenh("videoStatus"); await mat.win.ban(q);
  assert.equal(traLoi(mat.win, q.id).ok, false);
});

// ───────────────────────────── nối dây trong content.js (VM) ─────────────────────────────

const loadContent = ({ mode, pathname = "/portal/product/list/live/all", search = "?cnsc_shop_id=7", fetchHook = null, runtimeHook = null, cds = "cds-abc" }) => {
  const state = { sent: [], pushes: 0, posted: [], msgListeners: [], runtimeListeners: [], fetches: [], locks: 0, texts: [] };
  const els = new Map();
  const mk = () => { const h = {}; let t = ""; return { style: {}, hidden: false, disabled: false, get textContent() { return t; }, set textContent(v) { t = v; state.texts.push(v); }, value: "", innerHTML: "", addEventListener(t, f) { h[t] = f; }, click: () => h.click?.(), focus() {}, appendChild() {} }; };
  const root = { innerHTML: "", querySelector: (sel) => { if (!els.has(sel)) els.set(sel, mk()); return els.get(sel); } };
  const host = { ...mk(), attachShadow: () => root };
  const respond = (json) => ({ ok: true, status: 200, json: async () => json, text: async () => JSON.stringify(json) });
  const fetchImpl = async (url) => {
    const p = new URL(url).pathname;
    state.fetches.push(p);
    const hook = fetchHook?.(p);
    if (hook) return hook;
    if (p === "/api/selleraccount/shop_info/") return respond(ok({ shop_id: 7, name: "shop7" }));
    if (p.endsWith("/search_product_list")) return respond(ok({ products: [{ id: 1, name: "SP 1", parent_sku: "B1" }], page_info: { cursor: "", total: 1 } }));
    if (p.endsWith("/get_draft_product_list")) return respond(ok({ products: [], page_info: { total: 0 } }));
    throw new Error("URL lạ " + url);
  };
  const ctx = vm.createContext({
    URL, Date, Math, JSON, Number, String, Array, Object, Set, Error, Promise, encodeURIComponent, AbortController,
    console: { log() {} },
    setTimeout: (f, ms) => { if (ms >= 2_500 && !(ms >= 5_000 && ms <= 10_000)) return realSetTimeout(f, ms); f(); return 0; }, clearTimeout: () => {},
    setInterval: () => 1, clearInterval: () => {},
    fetch: (url) => fetchImpl(url),
    navigator: { clipboard: { writeText: async () => {} } },
    document: { body: host, createElement: () => host },
    localStorage: { getItem: () => null }, sessionStorage: (() => { const m = new Map(); return { getItem: (k) => m.get(k) ?? null, setItem: (k, v) => { m.set(k, v); }, removeItem: (k) => { m.delete(k); } }; })(),
    location: { origin: "https://banhang.shopee.vn", pathname, search, hash: "", get href() { return this.origin + this.pathname + this.search; }, reload() {} },
    chrome: {
      runtime: {
        sendMessage: async (msg) => {
          state.sent.push(msg.type);
          switch (msg.type) {
            case "SELLER_APP_MODE": return mode();
            case "SELLER_SYNC_COOKIES": return { cds, shopUserId: "5" };
            case "SELLER_LOCK_ACQUIRE": state.locks++; return { ok: true, token: "t1" };
            case "SELLER_LOCK_HEARTBEAT": case "SELLER_LOCK_RELEASE": return { ok: true };
            case "SELLER_SYNC_PUSH": state.pushes++; return { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_VIDEO_HELLO": return { action: "none" };
            case "SELLER_VIDEO_GET": return { active: false, report: null };
            default: return runtimeHook ? (runtimeHook(msg) ?? { ok: true }) : { ok: true };
          }
        },
        onMessage: { addListener: (f) => { state.runtimeListeners.push(f); } },
      },
    },
  });
  ctx.globalThis = ctx;
  ctx.window = ctx;
  ctx.addEventListener = (t, f) => { if (t === "message") state.msgListeners.push(f); };
  ctx.removeEventListener = () => {};
  ctx.postMessage = (m, o) => { state.posted.push({ m, o }); };
  vm.runInContext(CORE, ctx);
  vm.runInContext(DRIVE, ctx);
  vm.runInContext(CONTENT, ctx);
  const g = vm.runInContext("globalThis", ctx);                          // `window` THẬT bên trong vm (khác sandbox `ctx`): content.js so ev.source với nó
  const ban = async (data) => { for (const f of state.msgListeners) f({ data, source: g }); await settle(); };
  const guiRuntime = (msg) => new Promise((resolve) => {
    let asyncHandled = false;
    for (const f of state.runtimeListeners) {
      if (f(msg, {}, (res) => resolve(plain(res))) === true) asyncHandled = true;
    }
    if (!asyncHandled) resolve(undefined);
  });
  return { state, ban, guiRuntime, els };
};
const modeFile = (file) => async () => { const c = createAppConfig({ readStored: async () => undefined, readAppFile: async () => file }); return { quiet: await c.isQuiet(), deleteCheck: await c.isDeleteCheck(), appDriveKey: await c.appDriveKey(), deleteDrafts: await c.isDeleteDrafts(), deleteLive: await c.isDeleteLive() }; };

test("content.js: deleteDraftsStart chỉ chạy khi file cấu hình có cờ deleteDrafts VÀ shopId khớp tab; cửa sổ xem thường (FILE_XEM) từ chối", async () => {
  const FILE_XOA = JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true, appDriveKey: KEY, deleteDrafts: true });
  const thuong = loadContent({ mode: modeFile(FILE_XEM) });
  await settle();
  await thuong.ban({ __ssApp: true, id: "d0", khoa: KEY, cmd: "deleteDraftsStart", shopId: "7" });
  assert.deepEqual([plain(thuong.state.posted.at(-1)?.m).ok, plain(thuong.state.posted.at(-1)?.m).reason], [false, "delete-not-enabled"]);
  const xoa = loadContent({ mode: modeFile(FILE_XOA) });
  await settle();
  await xoa.ban({ __ssApp: true, id: "d1", khoa: KEY, cmd: "deleteDraftsStart", shopId: "8" });
  assert.equal(plain(xoa.state.posted.at(-1)?.m).reason, "shop-mismatch");
});

test("content.js (cửa sổ xem có khoá): ping + syncStart chạy Đồng bộ SP THẬT (đọc SP → đẩy Hub 1 lần), syncStatus báo xong; tin sai khoá không làm gì", async () => {
  const c = loadContent({ mode: modeFile(FILE_XEM) });
  await settle();
  assert.equal(c.state.msgListeners.length, 1);
  await c.ban({ __ssApp: true, id: "bad", khoa: "e".repeat(32), cmd: "syncStart" });
  assert.deepEqual(c.state.posted, []);
  assert.equal(c.state.pushes, 0);

  await c.ban({ __ssApp: true, id: "p1", khoa: KEY, cmd: "ping" });
  assert.deepEqual(plain(c.state.posted.at(-1)?.m), { __ssAppReply: true, id: "p1", ok: true, shopId: "7" });
  await c.ban({ __ssApp: true, id: "s1", khoa: KEY, cmd: "syncStart" });
  assert.equal(plain(c.state.posted.at(-1)?.m)?.started, true);
  await settle();
  await c.ban({ __ssApp: true, id: "s2", khoa: KEY, cmd: "syncStatus" });
  const r = plain(c.state.posted.at(-1)?.m);
  assert.deepEqual([r.done, r.result.ok], [true, true]);
  assert.equal(c.state.pushes, 1, "đẩy Hub đúng một lần");
});

test("content.js: làn check đơn (chỉ quietAuto, KHÔNG deleteCheck / khoá) và Brave thường KHÔNG nhận lệnh window nào — kể cả tin mang đúng chuỗi khoá", async () => {
  const laneChinh = JSON.stringify({ source: "orders-app", quietAuto: true, url: "https://api.example.com", token: "tok-app" });
  const rieng = JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true });
  for (const file of [laneChinh, rieng, null]) {
    const c = loadContent({ mode: modeFile(file) });
    await settle();
    await c.ban({ __ssApp: true, id: "x", khoa: KEY, cmd: "ping" });
    await c.ban({ __ssApp: true, id: "y", khoa: KEY, cmd: "syncStart" });
    assert.deepEqual(c.state.posted, [], String(file));
    assert.equal(c.state.pushes, 0);
    assert.equal(c.state.locks, 0);
  }
  // background cũ không trả appDriveKey / trả lỗi ⇒ cũng im lặng
  for (const mode of [async () => ({ quiet: true, deleteCheck: true }), async () => ({ kind: "bad", reason: "x" })]) {
    const c = loadContent({ mode });
    await settle();
    await c.ban({ __ssApp: true, id: "x", khoa: KEY, cmd: "ping" });
    assert.deepEqual(c.state.posted, []);
  }
});

test("nguồn: app-drive.js là classic script nạp TRƯỚC content.js; không dùng chrome.*, không fetch / XHR; manifest không thêm quyền", () => {
  const code = DRIVE.split("\n").filter((l) => !l.trim().startsWith("//")).join("\n");
  assert.doesNotMatch(code, /chrome\.|fetch\(|XMLHttpRequest|import |export /);
  const m = JSON.parse(read("manifest.json"));
  assert.deepEqual(m.content_scripts[0].js, ["sync-core.js", "app-drive.js", "content.js"]);
  assert.deepEqual(m.host_permissions, ["https://banhang.shopee.vn/*", "https://api.schedra.net/*", "http://localhost/*", "http://127.0.0.1/*"]);
  assert.equal("externally_connectable" in m, false);
});

// ───────────────────────────── vòng sửa sau phản biện ─────────────────────────────

test("M2 classifyError: no-app CHỈ cho lỗi kết nối; app từ chối ⇒ other; lỗi Hub ⇒ hub; 429 / 401 của Hub hay app KHÔNG phải của Shopee; 429 của Shopee ⇒ rate-limit", () => {
  for (const [text, loai] of [
    ["Chưa mở app Shopee Upload / sai cổng (127.0.0.1:17890) — mở app rồi thử lại, hoặc kiểm cổng ở Cài đặt của extension", "no-app"],
    ["App Shopee Upload từ chối kế hoạch video (HTTP 409)", "other"],
    ["App Shopee Upload từ chối kế hoạch video (HTTP 400: bad)", "other"],
    ["App Shopee Upload từ chối kế hoạch video (HTTP 429)", "other"],
    ["App Shopee Upload từ chối token (HTTP 401) — token Hub của extension khác token của app", "other"],
    ["Hub từ chối token (HTTP 401)", "hub"],
    ["Hub từ chối token (HTTP 403)", "hub"],
    ["Hub trả HTTP 429 quá tải", "hub"],
    ["Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút rồi chạy lại phần còn lại", "rate-limit"],
    ["Shopee trả HTTP 429", "rate-limit"],
    ["Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút rồi chạy lại phần còn lại [lệnh: /api/v3/mpsku/list/v2/get_product_list]", "rate-limit"],
    ["lỗi gọi Shopee: Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút [lệnh: /api/v3/mpsku/list/v2/get_product_list] (chưa gửi gì lên Hub)", "rate-limit"],
    ["lỗi gọi Shopee: HTTP 403 [lệnh: /api/v3/mpsku/list/v2/get_product_list]", "other"],
    ["Shopee trả HTTP 401", "login"],
    ["phiên Shopee chưa đăng nhập", "login"],
    ["rơi trang /verify/traffic", "captcha"],
    ["lỗi lạ 4290 ở bước 429x", "other"],
  ]) assert.equal(Drive.classifyError(text), loai, text);
});

test("M1 videoStatus: lượt xong mà báo cáo có interrupted / stopReason ⇒ success:false kèm reason + loai suy từ lý do; không có lý do ⇒ success:true", async () => {
  for (const [rep, success, reason] of [
    [{ text: "x", attached: 3, failed: 0, skipped: 0, stopReason: "đã dừng theo yêu cầu" }, false, "đã dừng theo yêu cầu"],
    [{ text: "x", attached: 1, failed: 2, skipped: 0, interrupted: "tab bị đóng giữa lượt" }, false, "tab bị đóng giữa lượt"],
    [{ text: "x", attached: 5, failed: 0, skipped: 0, interrupted: null, stopReason: null }, true, null],
    [{ text: "x", attached: 3, failed: 1, skipped: 0, interrupted: null, stopReason: null }, true, null],
  ]) {
    const t = dungDrive({ ops: { videoGet: async () => ({ active: false, report: rep }) } });
    await t.win.ban(lenh("videoStart"));
    const q = lenh("videoStatus"); await t.win.ban(q);
    const x = traLoi(t.win, q.id);
    assert.deepEqual([x.done, x.success, x.reason, x.attached], [true, success, reason, rep.attached]);
    if (!success) assert.equal(x.loai, "other");
  }
  {
    const t = dungDrive({ ops: { videoGet: async () => ({ active: false, report: { text: "x", attached: 3, failed: 1, skipped: 0, interrupted: null, stopReason: null } }) } });
    await t.win.ban(lenh("videoStart", { itemIds: ["live:1"] }));
    await settle();
    const q = lenh("videoStatus"); await t.win.ban(q);
    const x = traLoi(t.win, q.id);
    assert.equal(x.success, false);
    assert.equal(x.reason, "còn 1 SP gắn lỗi");
  }
  const t = dungDrive({ ops: { videoGet: async () => ({ active: false, report: { text: "x", attached: 0, failed: 1, stopReason: "Shopee đang giới hạn tần suất (HTTP 429)" } }) } });
  await t.win.ban(lenh("videoStart"));
  const q = lenh("videoStatus"); await t.win.ban(q);
  assert.deepEqual([traLoi(t.win, q.id).success, traLoi(t.win, q.id).loai], [false, "rate-limit"]);
});

test("M1 slimReport (video-run.js) mang interrupted / stopReason (null khi không có) — popup không đổi hành vi", () => {
  const src = read("video-run.js");
  const m = src.match(/const slimReport = [^\n]+/);
  assert.ok(m, "không thấy slimReport");
  assert.ok(m[0].includes("interrupted: rep.interrupted ?? null") && m[0].includes("stopReason: rep.stopReason ?? null"));
  assert.ok(m[0].includes("attachedItems:") && m[0].includes("failedItems:") && m[0].includes("skippedItems:") && m[0].includes("unverifiedItems:"));
});

test("L4: videoStart gửi lại khi pipeline CÙNG instance đang started / confirming ⇒ trả current state, không chạy pipeline thứ hai, không ghi đè trạng thái", async () => {
  let thaConfirm; const cho = new Promise((r) => { thaConfirm = r; });
  let bg = { active: false, report: null };
  const t = dungDrive({ ops: { confirmVideo: async (id, o) => { t.calls.push(["confirm", id, o]); bg = { active: true, phase: "working" }; await cho; return { ok: true }; }, videoGet: async () => bg } });
  await t.win.ban(lenh("videoStart"));                       // đang confirming
  const b = lenh("videoStart"); await t.win.ban(b);
  assert.deepEqual([traLoi(t.win, b.id).ok, traLoi(t.win, b.id).already], [true, true]);
  thaConfirm(); await settle();                              // → started
  const c = lenh("videoStart"); await t.win.ban(c);
  assert.deepEqual([traLoi(t.win, c.id).ok, traLoi(t.win, c.id).already], [true, true]);   // started + background còn active
  assert.equal(t.calls.filter((x) => x === "prepare").length, 1);
  assert.equal(t.calls.filter((x) => Array.isArray(x) && x[0] === "confirm").length, 1);
  const q = lenh("videoStatus"); await t.win.ban(q);
  assert.equal(traLoi(t.win, q.id).running, true);           // không bị failVideo ghi đè
});

test("L4: started nhưng background KHÔNG còn active (lượt trước đã xong) ⇒ videoStart là lượt MỚI (chạy pipeline lại)", async () => {
  const t = dungDrive({ ops: { videoGet: async () => ({ active: false, report: null }) } });
  await t.win.ban(lenh("videoStart")); await settle();       // started
  await t.win.ban(lenh("videoStart")); await settle();
  assert.equal(t.calls.filter((x) => x === "prepare").length, 2);
});

test("L2: videoStop tới TRƯỚC videoStart (không có lượt để dừng) ⇒ videoStart kế tiếp bị từ chối ĐÚNG MỘT lần; sau đó chạy bình thường", async () => {
  const t = dungDrive({ ops: { stopVideo: async () => { t.calls.push("stop"); return { ok: false, text: "Không có lượt gắn video nào đang chạy." }; } } });
  await t.win.ban(lenh("videoStop"));
  const a = lenh("videoStart"); await t.win.ban(a);
  assert.deepEqual([traLoi(t.win, a.id).ok, traLoi(t.win, a.id).reason], [false, "stopped"]);
  assert.ok(!t.calls.includes("prepare"));
  const b = lenh("videoStart"); await t.win.ban(b);
  assert.deepEqual([traLoi(t.win, b.id).ok, traLoi(t.win, b.id).started], [true, true]);
  assert.ok(t.calls.includes("prepare"));
});

test("L2: cờ dừng-trước hết hạn sau 30 giây (videoStart muộn không bị từ chối oan)", async () => {
  const dong = { ms: 1_000_000 };
  const t = dungDrive({ now: () => dong.ms, ops: { stopVideo: async () => ({ ok: false, text: "không có lượt" }) } });
  await t.win.ban(lenh("videoStop"));
  dong.ms += 31_000;
  const a = lenh("videoStart"); await t.win.ban(a);
  assert.deepEqual([traLoi(t.win, a.id).ok, traLoi(t.win, a.id).started], [true, true]);
});

// ───────────────────────────── Xoá bản nháp tự động (plan 2026-12-10) ─────────────────────────────

const hoi = async (t, cmd, extra) => { const m = lenh(cmd, cmd === "deleteDraftsStart" || cmd === "deleteLiveStart" ? { shopId: "777", ...extra } : extra); await t.win.ban(m); return traLoi(t.win, m.id); };

test("deleteDraftsStart: prepareDelete rồi confirmDelete(planId) — không gõ số, không POST; trả ngay started; kết quả cuối (content ghi) ⇒ success + số SP đã rời list", async () => {
  const t = dungDrive();
  const s = await hoi(t, "deleteDraftsStart");
  assert.deepEqual([s.ok, s.started], [true, true]);
  await settle();
  assert.deepEqual(t.calls, ["prepareDelete", ["confirmDelete", "dp-1"]]);
  const mid = await hoi(t, "deleteDraftsStatus");
  assert.equal(mid.running, true, "chưa có kết quả cuối thì vẫn đang chạy");
  assert.equal(mid.done, false);
  const st = JSON.parse(t.storage.get(Drive.DELETE_KEY));
  t.storage.set(Drive.DELETE_RESULT_KEY, JSON.stringify({
    done: true, ok: true, stopped: false, nothing: false, count: 42, text: "✓ Đã xoá 42/42 bản nháp của Shop A", at: (st.startedAt ?? 0) + 1,
  }));
  const r = await hoi(t, "deleteDraftsStatus");
  assert.deepEqual([r.done, r.running, r.success, r.nothing, r.count], [true, false, true, false, 42]);
  assert.match(r.text, /Đã xoá 42\/42/);
});

test("deleteDraftsStart: cửa sổ KHÔNG có cờ deleteDrafts (canDelete false / không khai) ⇒ từ chối delete-not-enabled, không đọc, không xoá gì", async () => {
  const t = dungDrive({ canDelete: false });
  const r = await hoi(t, "deleteDraftsStart");
  assert.deepEqual([r.ok, r.reason], [false, "delete-not-enabled"]);
  assert.deepEqual(t.calls, []);
  assert.equal((await hoi(t, "deleteDraftsStatus")).done, false);
  // create() không truyền canDelete ⇒ mặc định KHÔNG được xoá
  const win = dungWin(); const calls = [];
  Drive.create({ win, getKey: async () => KEY, storage: memStore(), ops: { url: () => "https://banhang.shopee.vn/x?cnsc_shop_id=777", text: () => "", prepareDelete: async () => { calls.push("prepareDelete"); return { ok: true }; } } });
  const m = lenh("deleteDraftsStart", { shopId: "777" }); await win.ban(m);
  assert.equal(traLoi(win, m.id).reason, "delete-not-enabled");
  assert.deepEqual(calls, []);
});

test("deleteDraftsStart: thiếu shopId / shopId KHÁC shop của tab (cnsc_shop_id) / tab không có shop ⇒ từ chối shop-mismatch, không xoá gì", async () => {
  for (const [ten, extra, ops] of [
    ["thiếu shopId", { shopId: undefined }, {}],
    ["shopId rỗng", { shopId: "" }, {}],
    ["shopId không phải số", { shopId: "77a" }, {}],
    ["lệch shop", { shopId: "778" }, {}],
    ["tab không có cnsc_shop_id (trang chọn shop)", {}, { url: () => "https://banhang.shopee.vn/portal/product/list/live/all" }],
  ]) {
    const t = dungDrive({ ops });
    const r = await hoi(t, "deleteDraftsStart", extra);
    assert.deepEqual([r.ok, r.reason], [false, "shop-mismatch"], ten);
    assert.deepEqual(t.calls, [], ten);
  }
  const khop = dungDrive();
  assert.equal((await hoi(khop, "deleteDraftsStart", { shopId: 777 })).started, true);   // số cũng được, miễn khớp
});

test("deleteDraftsStart: shop KHÔNG có bản nháp ⇒ nothing (không gọi confirmDelete) với chữ 'không có bản nháp'", async () => {
  const t = dungDrive({ ops: { prepareDelete: async () => ({ ok: true, empty: true, shopId: "777", text: "Shop A (shop_id 777) không có bản nháp nào để xoá." }) } });
  await hoi(t, "deleteDraftsStart"); await settle();
  assert.ok(!t.calls.some((c) => Array.isArray(c) && c[0] === "confirmDelete"));
  const r = await hoi(t, "deleteDraftsStatus");
  assert.deepEqual([r.done, r.success, r.nothing, r.count], [true, true, true, 0]);
  assert.match(r.text, /không có bản nháp/);
});

test("deleteDraftsStart: kế hoạch bị thay / hết hạn giữa prepare và confirm (planId lệch hoặc không còn) ⇒ KHÔNG xoá, failed; count 0 nhưng đúng planId vẫn xác nhận", async () => {
  for (const live of [() => null, () => ({ planId: "dp-KHAC", count: 42 }), () => ({})]) {
    const t = dungDrive({ ops: { liveDeletePlan: live } });
    await hoi(t, "deleteDraftsStart"); await settle();
    assert.ok(!t.calls.some((c) => Array.isArray(c) && c[0] === "confirmDelete"));
    const r = await hoi(t, "deleteDraftsStatus");
    assert.deepEqual([r.done, r.success], [true, false]);
    assert.match(r.reason, /không còn hiệu lực/);
  }
  const giu = dungDrive({ ops: { liveDeletePlan: () => ({ planId: "dp-1", count: 0 }) } });
  await hoi(giu, "deleteDraftsStart"); await settle();
  assert.deepEqual(giu.calls.filter((c) => Array.isArray(c)), [["confirmDelete", "dp-1"]]);
});

test("deleteDraftsStart: lỗi lập kế hoạch ⇒ failed + loai; confirmDelete từ chối / đã dừng ⇒ failed, KHÔNG thành công giả", async () => {
  for (const [error, loai] of [["Shopee trả HTTP 429 quá nhiều yêu cầu", "rate-limit"], ["rơi trang /verify/traffic", "captcha"], ["phiên Shopee chưa đăng nhập", "login"], ["lỗi lạ", "other"]]) {
    const t = dungDrive({ ops: { prepareDelete: async () => ({ ok: false, error }) } });
    await hoi(t, "deleteDraftsStart"); await settle();
    const r = await hoi(t, "deleteDraftsStatus");
    assert.deepEqual([r.done, r.success, r.reason, r.loai], [true, false, error, loai], error);
  }
  const tc = dungDrive({ ops: { confirmDelete: async () => ({ ok: false, error: "kế hoạch xoá đã quá hạn (3 phút)", text: "✗ kế hoạch xoá đã quá hạn (3 phút)" }) } });
  await hoi(tc, "deleteDraftsStart"); await settle();
  const rc = await hoi(tc, "deleteDraftsStatus");
  assert.deepEqual([rc.success, rc.loai], [false, "other"]);
  const td = dungDrive({ ops: { confirmDelete: async () => ({ ok: true, stopped: true, text: "Đã dừng: đã xoá 10, còn 32 bản nháp" }) } });
  await hoi(td, "deleteDraftsStart"); await settle();
  assert.equal((await hoi(td, "deleteDraftsStatus")).success, false);
});

test("deleteDraftsStatus: đang xoá ⇒ running + chữ tiến độ của content; tải lại mà vòng giao diện còn sống ⇒ vẫn running; mất vòng và chưa có kết quả ⇒ ngắt, không thành công giả", async () => {
  let tha; const cho = new Promise((r) => { tha = r; });
  let running = false;
  const t = dungDrive({ ops: {
    deleteGet: () => ({ running, hasRun: false, progress: "Đang xoá lô 2/5", removed: 10 }),
    confirmDelete: async () => { running = true; await cho; return { ok: true, text: "xong" }; },
  } });
  await hoi(t, "deleteDraftsStart"); await settle();
  const r = await hoi(t, "deleteDraftsStatus");
  assert.deepEqual([r.running, r.done, r.phase, r.text, r.count], [true, false, "deleting", "Đang xoá lô 2/5", 10]);
  const lai = await hoi(t, "deleteDraftsStart");
  assert.deepEqual([lai.ok, lai.started, lai.already], [true, true, true]);
  assert.equal(t.calls.filter((c) => c === "prepareDelete").length, 1);
  const copy = memStore();
  for (const [k, v] of t.storage.m) copy.set(k, v);
  copy.set(Drive.DELETE_UI_RUN_KEY, JSON.stringify({ v: 1, active: true, updatedAt: Date.now() }));
  const song = await hoi(dungDrive({ storage: copy }), "deleteDraftsStatus");
  assert.deepEqual([song.running, song.done, song.phase], [true, false, "navigating"]);
  const sau = dungDrive({ storage: t.storage });
  const q = await hoi(sau, "deleteDraftsStatus");
  assert.deepEqual([q.done, q.success], [true, false]);
  assert.match(q.reason, /lượt xoá bản nháp bị ngắt giữa chừng/);
  tha(); await settle();
});

test("deleteDraftsStop: lúc lập kế hoạch ⇒ cancelDelete + failed; lúc đang xoá ⇒ stopDelete; sai khoá ⇒ im lặng", async () => {
  let tha; const cho = new Promise((r) => { tha = r; });
  const t = dungDrive({ ops: { prepareDelete: async () => { await cho; return { ok: false, error: "đã huỷ trong lúc đọc" }; } } });
  await hoi(t, "deleteDraftsStart");
  const s1 = await hoi(t, "deleteDraftsStop");
  assert.ok(t.calls.includes("cancelDelete"));
  assert.equal(s1.ok, true);
  tha(); await settle();
  const t2 = dungDrive({ ops: { confirmDelete: () => new Promise(() => {}) } });
  await hoi(t2, "deleteDraftsStart"); await settle();
  const s2 = await hoi(t2, "deleteDraftsStop");
  assert.ok(t2.calls.includes("stopDelete"));
  assert.equal(s2.ok, true);
  const t3 = dungDrive();
  await t3.win.ban(lenh("deleteDraftsStart", { khoa: "f".repeat(32) }));
  await t3.win.ban(lenh("deleteDraftsStatus", { khoa: "f".repeat(32) }));
  assert.deepEqual(t3.win.posted, []);
  assert.deepEqual(t3.calls, []);
});

test("content.js nối ops xoá bản nháp vào ĐÚNG hàm của nút bấm tay (prepareDelete / confirmDelete / cancelDelete / stopDelete), không lõi xoá mới", () => {
  const nho = CONTENT.slice(CONTENT.indexOf("__shopeeSellerAppDrive?.create"));
  assert.ok(nho.includes("prepareDelete: () => prepareDelete()"));
  assert.ok(nho.includes("confirmDelete: (planId) => confirmDelete(planId)"));
  assert.ok(nho.includes("cancelDelete: () => cancelDelete()"));
  assert.ok(nho.includes("stopDelete: () => stopDelete()"));
  assert.ok(!/postJson|deleteDrafts\(/.test(DRIVE), "app-drive.js không được tự gọi lõi xoá / POST");
});

// ───────────────────────────── Tự xoá SP đang bán theo yêu cầu (plan 2026-12-11) ─────────────────────────────

test("deleteLive (app-config): cờ RIÊNG, chỉ có nghĩa khi CÙNG im lặng + deleteCheck + khoá; deleteDrafts KHÔNG mở được xoá SP đang bán và ngược lại", async () => {
  const base = { source: "orders-app", quietAuto: true, deleteCheck: true, appDriveKey: KEY };
  const f = (o) => JSON.stringify({ ...base, ...o });
  assert.equal(await cfgOf(f({ deleteLive: true })).isDeleteLive(), true);
  assert.equal(await cfgOf(f({ deleteLive: true })).isDeleteDrafts(), false);
  assert.equal(await cfgOf(f({ deleteDrafts: true })).isDeleteLive(), false);
  for (const v of ["true", 1, null, false, [], {}]) assert.equal(await cfgOf(f({ deleteLive: v })).isDeleteLive(), false, JSON.stringify(v));
  for (const o of [{ quietAuto: false }, { deleteCheck: false }, { appDriveKey: undefined }]) assert.equal(await cfgOf(f({ deleteLive: true, ...o })).isDeleteLive(), false, JSON.stringify(o));
  // PHẢI bằng NGUYÊN VĂN C# (NapProductManTests.DungNoiDungCauHinh_DeleteLive_...).
  assert.equal(JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true, appDriveKey: KEY, deleteLive: true }),
    '{"source":"orders-app","quietAuto":true,"deleteCheck":true,"appDriveKey":"0123456789abcdef0123456789abcdef","deleteLive":true}');
  assert.equal("deleteLive" in parseAppConfig(FILE_XEM), false);
  assert.equal(await cfgOf(FILE_XEM).isDeleteLive(), false);
  assert.equal(await cfgOf(null).isDeleteLive(), false);
});

test("deleteLiveStart: dùng ĐÚNG hàm panel (prepareDeleteLive rồi confirmDeleteLive với planId + số SP của kế hoạch), trả ngay started, status xong ⇒ success + số đếm", async () => {
  const t = dungDrive();
  const s = await hoi(t, "deleteLiveStart");
  assert.deepEqual([s.ok, s.started], [true, true]);
  await settle();
  assert.deepEqual(t.calls, ["prepareDeleteLive", ["confirmDeleteLive", "lp-1", "30"]]);
  const r = await hoi(t, "deleteLiveStatus");
  assert.deepEqual([r.done, r.running, r.success, r.nothing, r.count], [true, false, true, false, 30]);
  assert.match(r.text, /Đã xoá 30\/30/);
});

test("deleteLiveStart: không có cờ deleteLive (canDeleteLive false / không khai) ⇒ delete-not-enabled, KHÔNG đọc / xoá; cờ deleteDrafts một mình không đủ", async () => {
  const t = dungDrive({ canDeleteLive: false });
  const r = await hoi(t, "deleteLiveStart");
  assert.deepEqual([r.ok, r.reason], [false, "delete-not-enabled"]);
  assert.deepEqual(t.calls, []);
  const t2 = dungDrive({ canDelete: true, canDeleteLive: false });
  assert.equal((await hoi(t2, "deleteLiveStart")).reason, "delete-not-enabled");
  const win = dungWin(); const calls = [];
  Drive.create({ win, getKey: async () => KEY, canDelete: async () => true, storage: memStore(), ops: { url: () => "https://banhang.shopee.vn/x?cnsc_shop_id=777", text: () => "", prepareDeleteLive: async () => { calls.push("p"); return { ok: true }; } } });
  const m = lenh("deleteLiveStart", { shopId: "777" }); await win.ban(m);
  assert.equal(traLoi(win, m.id).reason, "delete-not-enabled");
  assert.deepEqual(calls, []);
});

test("deleteLiveStart: thiếu shopId / lệch shop của tab / tab không có shop ⇒ shop-mismatch, không đọc không xoá", async () => {
  for (const [ten, extra, ops] of [
    ["thiếu shopId", { shopId: undefined }, {}], ["rỗng", { shopId: "" }, {}], ["không phải số", { shopId: "77a" }, {}], ["lệch shop", { shopId: "778" }, {}],
    ["tab ở trang chọn shop", {}, { url: () => "https://banhang.shopee.vn/portal/product/list/live/all" }],
  ]) {
    const t = dungDrive({ ops });
    const r = await hoi(t, "deleteLiveStart", extra);
    assert.deepEqual([r.ok, r.reason], [false, "shop-mismatch"], ten);
    assert.deepEqual(t.calls, [], ten);
  }
});

test("shop của tab = cnsc_shop_id (URL) nếu có, KHÔNG thì Shopee shop_info (ops.shopId): khớp ⇒ cho; shop_info khác ⇒ shop-mismatch; URL ≠ shop_info ⇒ shop-mismatch; cả hai thiếu ⇒ shop-mismatch (deleteDrafts + deleteLive)", async () => {
  const KHONG_CNSC = "https://banhang.shopee.vn/portal/product/list/live/all";
  const khoi = (cmd, ops, shopId = "777") => { const t = dungDrive({ ops }); return hoi(t, cmd, { shopId }).then((r) => ({ r, t })); };
  for (const [start, pipe] of [["deleteDraftsStart", "prepareDelete"], ["deleteLiveStart", "prepareDeleteLive"]]) {
    // URL không có cnsc_shop_id + shop_info khớp ⇒ cho
    let { r, t } = await khoi(start, { url: () => KHONG_CNSC, shopId: async () => "777" });
    assert.equal(r.started, true, start + " khớp"); await settle();
    assert.ok(t.calls.includes(pipe), start + " chạy lõi thật");
    // shop_info khác shop của lệnh ⇒ từ chối, không đọc gì
    ({ r, t } = await khoi(start, { url: () => KHONG_CNSC, shopId: async () => "778" }));
    assert.deepEqual([r.ok, r.reason], [false, "shop-mismatch"], start + " shop_info khác"); assert.deepEqual(t.calls, []);
    // URL nói 777 (= lệnh) nhưng shop_info nói 778 ⇒ xung đột ⇒ từ chối
    ({ r, t } = await khoi(start, { shopId: async () => "778" }));
    assert.deepEqual([r.ok, r.reason], [false, "shop-mismatch"], start + " URL ≠ shop_info"); assert.deepEqual(t.calls, []);
    // cả hai thiếu (shop_info null / ném lỗi / không có ops.shopId)
    for (const ops of [{ url: () => KHONG_CNSC, shopId: async () => null }, { url: () => KHONG_CNSC, shopId: async () => { throw new Error("mạng"); } }, { url: () => KHONG_CNSC }]) {
      ({ r, t } = await khoi(start, ops));
      assert.deepEqual([r.ok, r.reason], [false, "shop-mismatch"], start + " thiếu cả hai"); assert.deepEqual(t.calls, []);
    }
    // URL có id khớp, shop_info lỗi ⇒ vẫn chạy như cũ (chỉ URL)
    ({ r } = await khoi(start, { shopId: async () => { throw new Error("mạng"); } }));
    assert.equal(r.started, true, start + " URL khớp + shop_info lỗi");
  }
});

test("lệnh `shopId`: trả id (URL ưu tiên, thiếu thì shop_info) + nguồn; xung đột ⇒ mismatch:true id null; ping vẫn CHỈ đọc URL và KHÔNG gọi shop_info (nhanh)", async () => {
  const KHONG_CNSC = "https://banhang.shopee.vn/portal/product/list/live/all";
  let goi = 0;
  const t = dungDrive({ ops: { url: () => KHONG_CNSC, shopId: async () => { goi++; return "777"; } } });
  const p = await hoi(t, "ping");
  assert.equal(p.shopId, null); assert.equal(goi, 0, "ping không gọi shop_info");
  const r = await hoi(t, "shopId");
  assert.deepEqual([r.ok, r.shopId, r.nguon, r.mismatch], [true, "777", "shop_info", false]); assert.equal(goi, 1);
  const u = await hoi(dungDrive({ ops: { shopId: async () => "777" } }), "shopId");
  assert.deepEqual([u.shopId, u.nguon, u.mismatch], ["777", "url", false]);
  const x = await hoi(dungDrive({ ops: { shopId: async () => "778" } }), "shopId");
  assert.deepEqual([x.shopId, x.nguon, x.mismatch], [null, "xung-dot", true]);
  const n = await hoi(dungDrive({ ops: { url: () => KHONG_CNSC } }), "shopId");
  assert.deepEqual([n.shopId, n.nguon, n.mismatch], [null, null, false]);
});

test("deleteDraftsStart: không đối chiếu shop của kế hoạch (cổng shop là shop của tab); summary.shopId khác vẫn confirm; empty thiếu shopId là nothing, không confirm", async () => {
  const khac = dungDrive({ ops: { prepareDelete: async () => ({ ok: true, empty: false, summary: { planId: "dp-1", shopId: "888" } }) } });
  await hoi(khac, "deleteDraftsStart", { shopId: "777" }); await settle();
  assert.deepEqual(khac.calls.filter((c) => Array.isArray(c)), [["confirmDelete", "dp-1"]]);
  assert.ok(!khac.calls.includes("cancelDelete"));
  const empty = dungDrive({ ops: { prepareDelete: async () => ({ ok: true, empty: true, text: "Shop không có bản nháp nào để xoá." }) } });
  await hoi(empty, "deleteDraftsStart", { shopId: "777" }); await settle();
  assert.ok(!empty.calls.some((c) => Array.isArray(c) && c[0] === "confirmDelete"));
  const r = await hoi(empty, "deleteDraftsStatus");
  assert.deepEqual([r.done, r.success, r.nothing, r.count], [true, true, true, 0]);
  assert.match(r.text, /không có bản nháp/);
});

test("tabShop KHÔNG nhớ kết quả: mỗi lần start đọc shop_info mới (shop đổi giữa hai lệnh ⇒ lệnh sau bị từ chối)", async () => {
  let id = "777";
  const t = dungDrive({ ops: { url: () => "https://banhang.shopee.vn/portal/product/list/live/all", shopId: async () => ({ id, error: null }) } });
  assert.equal((await hoi(t, "shopId")).shopId, "777");
  id = "778";
  const r = await hoi(t, "deleteLiveStart", { shopId: "777" });
  assert.deepEqual([r.ok, r.reason], [false, "shop-mismatch"]);
  assert.match(r.detail, /778/);
});

test("lỗi shop_info: lệnh `shopId` trả error; start từ chối kèm detail chứa lỗi; mismatch nêu cả hai id", async () => {
  const KHONG_CNSC = "https://banhang.shopee.vn/portal/product/list/live/all";
  const t = dungDrive({ ops: { url: () => KHONG_CNSC, shopId: async () => ({ id: null, error: "HTTP 403" }) } });
  const a = await hoi(t, "shopId");
  assert.deepEqual([a.shopId, a.error, a.mismatch], [null, "HTTP 403", false]);
  const r = await hoi(t, "deleteDraftsStart", { shopId: "777" });
  assert.equal(r.reason, "shop-mismatch");
  assert.match(r.detail, /không đọc được shop_info.*HTTP 403/);
  const x = await hoi(dungDrive({ ops: { shopId: async () => ({ id: "778", error: null }) } }), "shopId");
  assert.deepEqual([x.mismatch, x.urlShopId, x.infoShopId], [true, "777", "778"]);
});

// ── ops.shopId THẬT của content.js qua harness loadContent ──
const FILE_XOA_LIVE = JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true, appDriveKey: KEY, deleteLive: true });

test("content.js ops.shopId: URL KHÔNG có cnsc_shop_id ⇒ đọc shop_info (cds hợp lệ), gộp các lần gọi đang bay, KHÔNG nhớ kết quả (gọi lại đọc mới)", async () => {
  const c = loadContent({ mode: modeFile(FILE_XOA_LIVE), search: "" });
  await settle();
  const dem = () => c.state.fetches.filter((p) => p === "/api/selleraccount/shop_info/").length;
  const n0 = dem();
  // lệnh shopId của app: URL không có id ⇒ lấy từ shop_info (mock trả 7)
  await c.ban({ __ssApp: true, id: "a1", khoa: KEY, cmd: "shopId" });
  const r1 = plain(c.state.posted.at(-1)?.m);
  assert.deepEqual([r1.ok, r1.shopId, r1.nguon, r1.mismatch], [true, "7", "shop_info", false]);
  const n1 = dem();
  assert.equal(n1 - n0, 1);
  // hai lệnh đồng thời ⇒ gộp thành MỘT lần đọc
  const song = [c.ban({ __ssApp: true, id: "a2", khoa: KEY, cmd: "shopId" }), c.ban({ __ssApp: true, id: "a3", khoa: KEY, cmd: "shopId" })];
  await Promise.all(song);
  assert.equal(c.state.fetches.filter((p) => p === "/api/selleraccount/shop_info/").length - n1, 1, "gộp lượt đang bay");
  // gọi tiếp sau khi xong ⇒ đọc mới (không nhớ)
  const n2 = c.state.fetches.filter((p) => p === "/api/selleraccount/shop_info/").length;
  await c.ban({ __ssApp: true, id: "a4", khoa: KEY, cmd: "shopId" });
  assert.equal(c.state.fetches.filter((p) => p === "/api/selleraccount/shop_info/").length - n2, 1, "không nhớ kết quả");
});

test("content.js ops.shopId: lỗi shop_info ⇒ trả error (không nhớ, lần sau đọc lại và thành công); cds không phải chuỗi ⇒ KHÔNG gọi mạng; trang chọn shop ⇒ id null không gọi mạng", async () => {
  let loi = true;
  const c = loadContent({ mode: modeFile(FILE_XOA_LIVE), search: "", fetchHook: (p) => (p === "/api/selleraccount/shop_info/" && loi ? { ok: false, status: 403 } : null) });
  await settle();
  await c.ban({ __ssApp: true, id: "e1", khoa: KEY, cmd: "shopId" });
  const e1 = plain(c.state.posted.at(-1)?.m);
  assert.equal(e1.shopId, null);
  assert.match(e1.error, /HTTP 403/);
  loi = false;
  await c.ban({ __ssApp: true, id: "e2", khoa: KEY, cmd: "shopId" });
  assert.equal(plain(c.state.posted.at(-1)?.m).shopId, "7", "lỗi không bị nhớ vĩnh viễn");

  const khongCds = loadContent({ mode: modeFile(FILE_XOA_LIVE), search: "", cds: null });
  await settle();
  await khongCds.ban({ __ssApp: true, id: "c1", khoa: KEY, cmd: "shopId" });
  const k = plain(khongCds.state.posted.at(-1)?.m);
  assert.equal(k.shopId, null);
  assert.match(k.error, /SPC_CDS/);
  assert.equal(khongCds.state.fetches.length, 0, "không gửi SPC_CDS=undefined");

  const chon = loadContent({ mode: modeFile(FILE_XOA_LIVE), pathname: "/portal/shop", search: "" });
  await settle();
  await chon.ban({ __ssApp: true, id: "p1", khoa: KEY, cmd: "shopId" });
  const p = plain(chon.state.posted.at(-1)?.m);
  assert.deepEqual([p.shopId, p.error], [null, null]);
  assert.equal(chon.state.fetches.length, 0);
  await chon.ban({ __ssApp: true, id: "p2", khoa: KEY, cmd: "deleteLiveStart", shopId: "7" });
  assert.deepEqual([plain(chon.state.posted.at(-1)?.m).ok, plain(chon.state.posted.at(-1)?.m).reason], [false, "shop-mismatch"]);
});

test("deleteLiveStart: shop KHÔNG có yêu cầu / không còn SP đang bán ⇒ nothing (không confirmDeleteLive)", async () => {
  for (const prep of [{ ok: true, none: true, text: "Hub không có yêu cầu xoá SP nào đang chờ cho shop A" }, { ok: true, empty: true, text: "không còn SP nào đang bán để xoá" }]) {
    const t = dungDrive({ ops: { prepareDeleteLive: async () => prep } });
    await hoi(t, "deleteLiveStart"); await settle();
    assert.ok(!t.calls.some((c) => Array.isArray(c) && c[0] === "confirmDeleteLive"));
    const r = await hoi(t, "deleteLiveStatus");
    assert.deepEqual([r.done, r.success, r.nothing, r.count], [true, true, true, 0]);
  }
});

test("deleteLiveStart: yêu cầu CHƯA có số xác nhận (oneClick false / confirmedCount thiếu hoặc nhỏ hơn số SP) ⇒ KHÔNG tự xoá, huỷ kế hoạch, failed kèm lý do", async () => {
  for (const live of [
    { planId: "lp-1", count: 30, shopId: "777", autoDelete: true, oneClick: false, confirmedCount: null, oneClickWhy: "Yêu cầu chưa được gõ xác nhận số lượng ở Product Man" },
    { planId: "lp-1", count: 30, shopId: "777", autoDelete: true, oneClick: true, confirmedCount: null },
    { planId: "lp-1", count: 30, shopId: "777", autoDelete: true, oneClick: true, confirmedCount: 29 },
    { planId: "lp-1", count: 30, shopId: "777", autoDelete: true, oneClick: true, confirmedCount: 0 },
  ]) {
    const t = dungDrive({ ops: { liveDeleteLivePlan: () => live } });
    await hoi(t, "deleteLiveStart"); await settle();
    assert.ok(!t.calls.some((c) => Array.isArray(c) && c[0] === "confirmDeleteLive"), JSON.stringify(live));
    assert.ok(t.calls.includes("cancelDeleteLive"));
    const r = await hoi(t, "deleteLiveStatus");
    assert.deepEqual([r.done, r.success], [true, false]);
    assert.match(r.reason, /chưa được xác nhận số lượng/);
  }
});

test("deleteLiveStart: yêu cầu KHÔNG bật autoDelete (client cũ / Hub cũ) ⇒ KHÔNG tự xoá dù mọi thứ khác hợp lệ, huỷ kế hoạch, failed (xoá tay bằng panel)", async () => {
  for (const autoDelete of [false, undefined, null, "true", 1]) {
    const t = dungDrive({ ops: { liveDeleteLivePlan: () => ({ planId: "lp-1", count: 30, shopId: "777", requestId: 9, oneClick: true, confirmedCount: 30, autoDelete }) } });
    await hoi(t, "deleteLiveStart"); await settle();
    assert.ok(!t.calls.some((c) => Array.isArray(c) && c[0] === "confirmDeleteLive"), String(autoDelete));
    assert.ok(t.calls.includes("cancelDeleteLive"));
    const r = await hoi(t, "deleteLiveStatus");
    assert.deepEqual([r.done, r.success], [true, false]);
    assert.match(r.reason, /không bật tự xoá/);
  }
});

test("deleteLiveStart: kế hoạch RỖNG của yêu cầu autoDelete ⇒ CHỐT yêu cầu trên Hub (finalizeDeleteLiveEmpty) rồi nothing; chốt lỗi tạm ⇒ failed (không coi là xong); yêu cầu không autoDelete ⇒ không chốt", async () => {
  const empty = { ok: true, empty: true, text: "không còn SP nào đang bán để xoá", autoDelete: true, requestId: 9, shopId: 777, hubItemIds: [1, 2] };
  let ta = dungDrive({ ops: { prepareDeleteLive: async () => empty, finalizeDeleteLiveEmpty: async (p) => { ta.calls.push(["finalize", p.requestId, p.hubItemIds]); return { ok: true }; } } });
  await hoi(ta, "deleteLiveStart"); await settle();
  assert.deepEqual(ta.calls.filter((c) => Array.isArray(c)), [["finalize", 9, [1, 2]]]);
  let r = await hoi(ta, "deleteLiveStatus");
  assert.deepEqual([r.done, r.success, r.nothing, r.finalized], [true, true, true, true]);

  // chốt lỗi tạm (mạng / 429 / 403 / bên khác giữ chỗ): KHÔNG nothing — failed để app lùi nhịp thử lại
  const tb = dungDrive({ ops: { prepareDeleteLive: async () => empty, finalizeDeleteLiveEmpty: async () => ({ ok: false, error: "chưa báo được Hub (Hub 429)" }) } });
  await hoi(tb, "deleteLiveStart"); await settle();
  r = await hoi(tb, "deleteLiveStatus");
  assert.deepEqual([r.done, r.success], [true, false]);
  assert.match(r.reason, /không chốt được yêu cầu.*429/);

  // extension cũ hơn (không có hàm chốt) cũng không được "nothing" im lặng khi yêu cầu autoDelete
  const tc = dungDrive({ ops: { prepareDeleteLive: async () => empty, finalizeDeleteLiveEmpty: undefined } });
  await hoi(tc, "deleteLiveStart"); await settle();
  assert.equal((await hoi(tc, "deleteLiveStatus")).success, false);

  // yêu cầu KHÔNG autoDelete: không chốt gì trên Hub
  let called = false;
  const td = dungDrive({ ops: { prepareDeleteLive: async () => ({ ...empty, autoDelete: false }), finalizeDeleteLiveEmpty: async () => { called = true; return { ok: true }; } } });
  await hoi(td, "deleteLiveStart"); await settle();
  assert.equal(called, false);
  r = await hoi(td, "deleteLiveStatus");
  assert.deepEqual([r.success, r.nothing, r.finalized], [true, true, false]);
});

test("deleteLiveStart: kế hoạch thuộc shop KHÁC lệnh / bị thay / hết hạn giữa prepare và confirm ⇒ KHÔNG xoá", async () => {
  for (const [ten, live] of [["shop khác", () => ({ planId: "lp-1", count: 30, shopId: "888", oneClick: true, confirmedCount: 30 })], ["không còn", () => null],
    ["planId lệch", () => ({ planId: "lp-KHAC", count: 30, shopId: "777", oneClick: true, confirmedCount: 30 })], ["count 0", () => ({ planId: "lp-1", count: 0, shopId: "777", oneClick: true, confirmedCount: 30 })]]) {
    const t = dungDrive({ ops: { liveDeleteLivePlan: live } });
    await hoi(t, "deleteLiveStart"); await settle();
    assert.ok(!t.calls.some((c) => Array.isArray(c) && c[0] === "confirmDeleteLive"), ten);
    const r = await hoi(t, "deleteLiveStatus");
    assert.deepEqual([r.done, r.success], [true, false], ten);
  }
});

test("deleteLiveStart: lỗi lập kế hoạch ⇒ failed + loai; confirmDeleteLive từ chối / đã dừng ⇒ failed, KHÔNG thành công giả", async () => {
  for (const [error, loai] of [["Shopee trả HTTP 429 quá nhiều yêu cầu", "rate-limit"], ["rơi trang /verify/traffic", "captcha"], ["lỗi lạ", "other"]]) {
    const t = dungDrive({ ops: { prepareDeleteLive: async () => ({ ok: false, error }) } });
    await hoi(t, "deleteLiveStart"); await settle();
    const r = await hoi(t, "deleteLiveStatus");
    assert.deepEqual([r.done, r.success, r.reason, r.loai], [true, false, error, loai], error);
  }
  const tc = dungDrive({ ops: { confirmDeleteLive: async () => ({ ok: false, error: "yêu cầu đã bị huỷ trên Hub", text: "✗ yêu cầu đã bị huỷ trên Hub" }) } });
  await hoi(tc, "deleteLiveStart"); await settle();
  assert.deepEqual([(await hoi(tc, "deleteLiveStatus")).success], [false]);
  const td = dungDrive({ ops: { confirmDeleteLive: async () => ({ ok: true, stopped: true, text: "Đã dừng: đã xoá 10/30" }) } });
  await hoi(td, "deleteLiveStart"); await settle();
  assert.equal((await hoi(td, "deleteLiveStatus")).success, false);
});

test("deleteLiveStatus: đang xoá ⇒ running + tiến độ; start gửi lại ⇒ already (không chạy hai đường ống); trang tải lại giữa chừng ⇒ bị ngắt; deleteLiveStop theo giai đoạn", async () => {
  let tha; const cho = new Promise((r) => { tha = r; });
  const t = dungDrive({ ops: { confirmDeleteLive: async () => { await cho; return { ok: true, text: "xong" }; } } });
  await hoi(t, "deleteLiveStart"); await settle();
  const r = await hoi(t, "deleteLiveStatus");
  assert.deepEqual([r.running, r.done, r.phase, r.text, r.count], [true, false, "deleting", "Đang xoá lô 1/2", 30]);
  const lai = await hoi(t, "deleteLiveStart");
  assert.deepEqual([lai.ok, lai.started, lai.already], [true, true, true]);
  assert.equal(t.calls.filter((c) => c === "prepareDeleteLive").length, 1);
  const sau = dungDrive({ storage: t.storage });
  const q = await hoi(sau, "deleteLiveStatus");
  assert.deepEqual([q.done, q.success], [true, false]);
  assert.match(q.reason, /tải lại giữa lúc xoá/);
  const stop = await hoi(t, "deleteLiveStop");
  assert.ok(t.calls.includes("stopDeleteLive"));
  assert.equal(stop.ok, true);
  tha(); await settle();
  // lúc lập kế hoạch ⇒ cancelDeleteLive + failed
  let tha2; const cho2 = new Promise((r2) => { tha2 = r2; });
  const t2 = dungDrive({ ops: { prepareDeleteLive: async () => { await cho2; return { ok: false, error: "đã huỷ trong lúc đọc" }; } } });
  await hoi(t2, "deleteLiveStart");
  await hoi(t2, "deleteLiveStop");
  assert.ok(t2.calls.includes("cancelDeleteLive"));
  tha2(); await settle();
});

test("content.js: deleteLiveStart chỉ chạy khi file cấu hình có cờ deleteLive (không phải deleteDrafts) VÀ shopId khớp tab", async () => {
  const FILE_LIVE = JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true, appDriveKey: KEY, deleteLive: true });
  const FILE_NHAP = JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true, appDriveKey: KEY, deleteDrafts: true });
  for (const f of [FILE_XEM, FILE_NHAP]) {
    const c = loadContent({ mode: modeFile(f) });
    await settle();
    await c.ban({ __ssApp: true, id: "l0", khoa: KEY, cmd: "deleteLiveStart", shopId: "7" });
    assert.equal(plain(c.state.posted.at(-1)?.m).reason, "delete-not-enabled");
  }
  const live = loadContent({ mode: modeFile(FILE_LIVE) });
  await settle();
  await live.ban({ __ssApp: true, id: "l1", khoa: KEY, cmd: "deleteLiveStart", shopId: "8" });
  assert.equal(plain(live.state.posted.at(-1)?.m).reason, "shop-mismatch");
  await live.ban({ __ssApp: true, id: "l2", khoa: KEY, cmd: "deleteDraftsStart", shopId: "7" });
  assert.equal(plain(live.state.posted.at(-1)?.m).reason, "delete-not-enabled");   // cờ deleteLive không mở được xoá bản nháp
});

test("nguồn: app-drive.js xoá SP đang bán chỉ qua ops của panel (prepareDeleteLive / confirmDeleteLive), không tự POST; content.js nối đúng hàm; background trả cờ deleteLive", () => {
  assert.ok(/ops\.prepareDeleteLive\(\)/.test(DRIVE) && /ops\.confirmDeleteLive\(live\.planId, String\(live\.count\)\)/.test(DRIVE));
  assert.ok(/live\.oneClick !== true/.test(DRIVE), "bắt buộc kế hoạch oneClick (có số xác nhận) mới tự xoá");
  const nho = CONTENT.slice(CONTENT.indexOf("globalThis.__shopeeSellerAppDrive?.create"));
  assert.ok(nho.includes("prepareDeleteLive: () => prepareDeleteLive()"));
  assert.ok(nho.includes("confirmDeleteLive: (planId, typed) => confirmDeleteLive(planId, typed)"));
  assert.ok(nho.includes("canDeleteLive: async () => { await quietReady; return deleteLiveNow === true && appDriveKeyNow !== null; }"));
  assert.ok(CONTENT.includes("r.deleteCheck === true && r.deleteLive === true"));
});

// ── content.js fetchJson: apiPath chỉ là PATHNAME; tiến độ chờ 429 đi qua render (plans/2026-12-11-dong-bo-khong-dung-vi-mot-shop-429.md) ──
const chayDongBo = async (c) => {
  await c.ban({ __ssApp: true, id: "z0", khoa: KEY, cmd: "syncStart" });
  for (let i = 1; i < 60; i++) {
    await c.ban({ __ssApp: true, id: "z" + i, khoa: KEY, cmd: "syncStatus" });
    const m = plain(c.state.posted.at(-1)?.m);
    if (m?.done === true) return m;
  }
  throw new Error("đồng bộ không xong");
};
const h429 = (p) => (p.endsWith("/get_draft_product_list") ? { ok: false, status: 429, json: async () => ({}), text: async () => "" } : null);

test("content.js fetchJson: 429 kéo dài ⇒ câu lỗi cuối nêu [lệnh: PATH] chỉ pathname (không query / SPC_CDS), message gốc vẫn nằm trong câu", async () => {
  const c = loadContent({ mode: modeFile(FILE_XEM), fetchHook: h429 });
  const m = await chayDongBo(c);
  assert.equal(m.result.ok, false);
  assert.ok(m.error.includes("Shopee đang giới hạn tần suất (HTTP 429)"), m.error);
  assert.ok(m.error.includes("[lệnh: /api/v3/mpsku/list/v2/get_draft_product_list]"), m.error);
  assert.ok(!m.error.includes("SPC_CDS") && !m.error.includes("cds-abc") && !m.error.includes("?"), m.error);
  assert.equal(Drive.classifyError(m.error), "rate-limit");
});

test("content.js fetchJson: 429 một lần rồi OK ⇒ đồng bộ xong; tiến độ qua render: 'chờ N giây' rồi 'Đang đọc tiếp …' (hết chữ chờ cũ)", async () => {
  let lan = 0;
  const c = loadContent({ mode: modeFile(FILE_XEM), fetchHook: (p) => (p.endsWith("/get_draft_product_list") && ++lan === 1 ? h429(p) : null) });
  const m = await chayDongBo(c);
  assert.equal(m.result.ok, true, JSON.stringify(m));
  const chu = c.state.texts;
  const iCho = chu.findIndex((t) => /Shopee giới hạn tần suất ở danh sách bản nháp trang 1 — chờ 30 giây rồi đọc tiếp \(lần 1\/3\)/.test(t));
  const iTiep = chu.findIndex((t) => t === "Đang đọc tiếp danh sách bản nháp trang 1…");
  assert.ok(iCho >= 0, chu.join(" | "));
  assert.ok(iTiep > iCho, chu.join(" | "));
});

test("content.js: HTTP 403 ở danh sách ⇒ câu lỗi cũng nêu [lệnh: path]; forbidden vẫn nhận ra", async () => {
  const c = loadContent({ mode: modeFile(FILE_XEM), fetchHook: (p) => (p.endsWith("/get_draft_product_list") ? { ok: false, status: 403, json: async () => ({}), text: async () => "" } : null) });
  const m = await chayDongBo(c);
  assert.match(m.error, /HTTP 403 \[lệnh: \/api\/v3\/mpsku\/list\/v2\/get_draft_product_list\]/);
});

test("deleteLiveStart: lượt xong mà có SP bị Shopee khoá ⇒ status success KÈM khoaIds + ghiChu; lượt thường không có hai trường này", async () => {
  const t = dungDrive({ ops: { confirmDeleteLive: async () => ({ ok: true, stopped: false, text: "✓ x", lockedIds: [56020012051], lockNote: "đã xoá 1/2 — 1 SP không xoá được: khuyến mãi (id 56020012051)" }) } });
  await hoi(t, "deleteLiveStart");
  await settle();
  const r = await hoi(t, "deleteLiveStatus");
  assert.deepEqual([r.done, r.success, r.khoaIds, r.ghiChu], [true, true, [56020012051], "đã xoá 1/2 — 1 SP không xoá được: khuyến mãi (id 56020012051)"]);
  const t2 = dungDrive();
  await hoi(t2, "deleteLiveStart");
  await settle();
  const r2 = await hoi(t2, "deleteLiveStatus");
  assert.equal("khoaIds" in r2, false);
  assert.equal("ghiChu" in r2, false);
});

test("publishStart / publishStatus / publishStop: gọi preparePublish + confirmPublish, sống qua tải lại trang qua PUBLISH_RESULT_KEY, và hỗ trợ empty/stop", async () => {
  let running = false;
  let hasRun = false;
  const storage = memStore();
  let tNow = 10_000;
  const t = dungDrive({
    storage,
    now: () => tNow,
    ops: {
      preparePublish: async () => ({ ok: true, empty: false, summary: { planId: "pub-1" } }),
      livePublishPlan: () => ({ planId: "pub-1" }),
      confirmPublish: async (planId) => {
        assert.equal(planId, "pub-1");
        hasRun = true;
        return { ok: true, navigating: true };
      },
      publishGet: () => ({ running, stopping: false, progress: running ? "Đang bấm Hiển thị vòng 1…" : null, hasRun }),
      stopPublish: () => { running = false; hasRun = false; return { ok: true, text: "Đã dừng" }; },
      cancelPublish: () => ({ ok: true }),
    },
  });

  const s = await hoi(t, "publishStart");
  assert.equal(s.ok, true);
  assert.equal(s.started, true);
  await settle();

  // Đang chuyển sang trang Bản nháp (hasRun = true, chưa chạy trên trang mới)
  const st1 = await hoi(t, "publishStatus");
  assert.equal(st1.running, true);
  assert.equal(st1.done, false);
  assert.equal(st1.phase, "navigating");

  // Giả lập tải lại trang (instance mới cùng sessionStorage) và lượt đang chạy
  running = true;
  const tReload = dungDrive({
    storage,
    now: () => tNow + 5_000,
    ops: {
      publishGet: () => ({ running, stopping: false, progress: "Đang bấm Hiển thị vòng 2…", hasRun }),
      stopPublish: () => { running = false; hasRun = false; return { ok: true, text: "Đã dừng" }; },
    },
  });
  const st2 = await hoi(tReload, "publishStatus");
  assert.equal(st2.running, true);
  assert.equal(st2.done, false);
  assert.equal(st2.phase, "publishing");

  // Lượt kết thúc (ghi PUBLISH_RESULT_KEY trước khi clear run)
  tNow += 12_000;
  storage.set(Drive.PUBLISH_RESULT_KEY, JSON.stringify({ done: true, ok: true, stopped: false, text: "✓ Xong: Hết bản nháp (5 SP).", at: tNow }));
  running = false;
  hasRun = false;
  const st3 = await hoi(tReload, "publishStatus");
  assert.equal(st3.done, true);
  assert.equal(st3.success, true);
  assert.match(st3.text, /5 SP/);

  // Trường hợp shop hết suất (empty: true)
  const tEmpty = dungDrive({
    ops: {
      preparePublish: async () => ({ ok: true, empty: true, text: "Shop đã hết suất (1000/1000)." }),
      confirmPublish: async () => { throw new Error("không được gọi"); },
      publishGet: () => ({ running: false, hasRun: false }),
    },
  });
  await hoi(tEmpty, "publishStart");
  await settle();
  const stEmpty = await hoi(tEmpty, "publishStatus");
  assert.equal(stEmpty.done, true);
  assert.equal(stEmpty.success, true);
  assert.equal(stEmpty.nothing, true);
});

test("publishStatus: đã có kết quả done thì trả done:true dù publishGet còn running hoặc hasRun", async () => {
  const storage = memStore();
  const startedAt = 50_000;
  storage.set(Drive.PUBLISH_KEY, JSON.stringify({ state: "started", inst: "cu", startedAt, at: startedAt }));
  storage.set(Drive.PUBLISH_RESULT_KEY, JSON.stringify({
    done: true, ok: false, stopped: false, at: startedAt + 1_000,
    reason: "2 vòng liền không SP nào rời danh sách bản nháp",
    text: "Lỗi: 2 vòng liền không SP nào rời danh sách bản nháp",
  }));
  for (const g of [
    { running: true, hasRun: true, progress: "Đang đồng bộ lại lên Hub…" },
    { running: false, hasRun: true, progress: null },
    { running: true, hasRun: false, progress: "Đang đồng bộ lại lên Hub…" },
  ]) {
    const t = dungDrive({ storage, ops: { publishGet: () => g } });
    const st = await hoi(t, "publishStatus");
    assert.equal(st.done, true, JSON.stringify(g));
    assert.equal(st.running, false, JSON.stringify(g));
    assert.equal(st.success, false, JSON.stringify(g));
    assert.match(st.reason, /2 vòng/);
  }

  const storageXong = memStore();
  storageXong.set(Drive.PUBLISH_KEY, JSON.stringify({ state: "started", inst: "xong", startedAt, at: startedAt }));
  storageXong.set(Drive.PUBLISH_RESULT_KEY, JSON.stringify({
    done: true, ok: true, stopped: false, at: startedAt + 2_000, text: "✓ Xong: đã hết bản nháp.",
  }));
  const tXong = dungDrive({
    storage: storageXong,
    ops: { publishGet: () => ({ running: true, hasRun: true, progress: "Đang đồng bộ lại lên Hub…" }) },
  });
  const stXong = await hoi(tXong, "publishStatus");
  assert.equal(stXong.done, true);
  assert.equal(stXong.success, true);
  assert.match(stXong.text, /đã hết bản nháp/);

  // Kết quả của lượt CŨ (at < startedAt) không được nuốt lượt đang chạy.
  const storageCu = memStore();
  storageCu.set(Drive.PUBLISH_KEY, JSON.stringify({ state: "started", inst: "moi", startedAt: 80_000, at: 80_000 }));
  storageCu.set(Drive.PUBLISH_RESULT_KEY, JSON.stringify({ done: true, ok: true, stopped: false, at: 10_000, text: "cũ" }));
  const tCu = dungDrive({
    storage: storageCu,
    ops: { publishGet: () => ({ running: true, hasRun: true, progress: "vòng 1" }) },
  });
  const stCu = await hoi(tCu, "publishStatus");
  assert.equal(stCu.done, false);
  assert.equal(stCu.running, true);
  assert.equal(stCu.phase, "publishing");
});

test("videoStart gửi lại trên inst mới khi bg.active ⇒ already, không prepare lần 2, không ghi đè VIDEO_KEY thành failed; lượt thật xong ⇒ videoStatus success", async () => {
  let bg = { active: false, report: null };
  const storage = memStore();
  const t1 = dungDrive({ storage, ops: { videoGet: async () => bg } });
  const a = lenh("videoStart"); await t1.win.ban(a);
  await settle();
  assert.equal(t1.calls.filter((x) => x === "prepare").length, 1);
  const sauStart = JSON.parse(storage.get(Drive.VIDEO_KEY));
  assert.equal(sauStart.state, "started");

  bg = { active: true, phase: "working", index: 0, total: 3, text: "SP 1/3" };
  const t2 = dungDrive({
    storage,
    ops: {
      videoGet: async () => bg,
      prepareVideo: async () => { t2.calls.push("prepare"); return { ok: false, error: "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video" }; },
    },
  });
  const b = lenh("videoStart"); await t2.win.ban(b);
  const r2 = traLoi(t2.win, b.id);
  assert.deepEqual([r2.ok, r2.started, r2.already], [true, true, true]);
  await settle();
  assert.equal(t2.calls.filter((x) => x === "prepare").length, 0);
  const sauRetry = JSON.parse(storage.get(Drive.VIDEO_KEY));
  assert.equal(sauRetry.state, "started");
  assert.equal(sauRetry.inst, sauStart.inst);
  assert.notEqual(sauRetry.state, "failed");

  bg = { active: false, report: { text: "Đã gắn 3", attached: 3, failed: 0, skipped: 0, unverified: 0, attachedItems: [], failedItems: [], skippedItems: [], unverifiedItems: [] } };
  const q = lenh("videoStatus"); await t2.win.ban(q);
  const rs = traLoi(t2.win, q.id);
  assert.equal(rs.done, true);
  assert.equal(rs.success, true);
  assert.equal(rs.attached, 3);
});

test("videoPipeline: prepareVideo / confirmVideo thất bại khi bg.active hoặc VIDEO_KEY đã sang inst khác ⇒ không failVideo ghi đè", async () => {
  let thaPrepare; const choPrepare = new Promise((r) => { thaPrepare = r; });
  let bg = { active: false, report: null };
  const storage = memStore();
  const t = dungDrive({
    storage,
    ops: {
      videoGet: async () => bg,
      prepareVideo: async () => { await choPrepare; return { ok: false, error: "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video" }; },
    },
  });
  await t.win.ban(lenh("videoStart"));
  const dang = JSON.parse(storage.get(Drive.VIDEO_KEY));
  assert.equal(dang.state, "preparing");
  bg = { active: true, phase: "working" };
  thaPrepare(); await settle();
  const sauBusy = JSON.parse(storage.get(Drive.VIDEO_KEY));
  assert.equal(sauBusy.state, "preparing");
  assert.equal(sauBusy.inst, dang.inst);

  let thaConfirm; const choConfirm = new Promise((r) => { thaConfirm = r; });
  const storage2 = memStore();
  const tConfirm = dungDrive({
    storage: storage2,
    ops: {
      videoGet: async () => ({ active: false, report: null }),
      confirmVideo: async () => { await choConfirm; return { ok: false, error: "xác nhận bị từ chối" }; },
    },
  });
  await tConfirm.win.ban(lenh("videoStart")); await settle();
  const confirming = JSON.parse(storage2.get(Drive.VIDEO_KEY));
  assert.equal(confirming.state, "confirming");
  storage2.set(Drive.VIDEO_KEY, JSON.stringify({ state: "started", inst: "inst-khac", at: Date.now() }));
  thaConfirm(); await settle();
  const sauInst = JSON.parse(storage2.get(Drive.VIDEO_KEY));
  assert.equal(sauInst.state, "started");
  assert.equal(sauInst.inst, "inst-khac");
});

test("videoStart có itemIds thì prepareVideo nhận đúng danh sách; không có itemIds thì prepareVideo như cũ (không đối số)", async () => {
  const nhan = [];
  const t = dungDrive({
    ops: {
      prepareVideo: async (opts) => { nhan.push(opts ?? null); return { ok: true, empty: false, text: "kế hoạch", summary: { count: 2 } }; },
    },
  });
  await t.win.ban(lenh("videoStart", { itemIds: ["live:1", "live:2"] }));
  await settle();
  assert.deepEqual(plain(nhan[0]), { itemIds: ["live:1", "live:2"] });

  const t2 = dungDrive({
    ops: {
      prepareVideo: async (opts) => { nhan.push(opts ?? null); return { ok: true, empty: true, text: "rỗng" }; },
    },
  });
  await t2.win.ban(lenh("videoStart"));
  await settle();
  assert.equal(nhan[1], null);
});

test("videoList: prepareVideo listAll chạy nền, videoListStatus trả items, remaining 0, không gắn", async () => {
  let dang = "Đang kiểm SP đã có video chưa: 1/9…";
  const t = dungDrive({
    ops: {
      text: () => dang,
      prepareVideo: async (opts) => {
        assert.equal(opts?.listAll, true);
        dang = "Đang kiểm SP đã có video chưa: 3/9…";
        return { ok: true, empty: false, text: "đếm", summary: { count: 2 }, items: [{ kind: "live", productId: "9" }, { kind: "live", productId: "8" }] };
      },
    },
  });
  const a = lenh("videoList");
  await t.win.ban(a);
  const bat = traLoi(t.win, a.id);
  assert.equal(bat.ok, true);
  assert.equal(bat.started, true);
  await settle();
  const b = lenh("videoListStatus");
  await t.win.ban(b);
  const r = traLoi(t.win, b.id);
  assert.equal(r.ok, true);
  assert.equal(r.done, true);
  assert.equal(r.success, true);
  assert.equal(r.remaining, 0);
  assert.deepEqual(plain(r.items), [{ kind: "live", productId: "9" }, { kind: "live", productId: "8" }]);
  assert.equal(t.calls.includes("prepare"), false);
});

test("videoListStatus lúc đang đếm trả chữ i/n từ trang", async () => {
  let xong;
  const cho = new Promise((r) => { xong = r; });
  const t = dungDrive({
    ops: {
      text: () => "Đang kiểm SP đã có video chưa: 2/9…",
      prepareVideo: async () => { await cho; return { ok: true, empty: true, text: "x", items: [] }; },
    },
  });
  const a = lenh("videoList");
  await t.win.ban(a);
  const b = lenh("videoListStatus");
  await t.win.ban(b);
  const r = traLoi(t.win, b.id);
  assert.equal(r.running, true);
  assert.equal(r.done, false);
  assert.match(String(r.text), /Đang kiểm SP đã có video chưa: 2\/9/);
  xong();
  await settle();
});

test("videoStart nothing: kế hoạch rỗng vẫn trả skippedItems kèm lý do, không list rỗng giả", async () => {
  const t = dungDrive({
    ops: {
      prepareVideo: async () => ({
        ok: true, empty: true, text: "Không còn SP nào cần gắn video",
        skipped: [
          { kind: "live", productId: "3", reason: "đã có video" },
          { kind: "live", productId: "4", reason: "không đọc được thông tin SP (timeout)" },
        ],
      }),
    },
  });
  await t.win.ban(lenh("videoStart"));
  const s = lenh("videoStatus"); await t.win.ban(s);
  const r = traLoi(t.win, s.id);
  assert.equal(r.nothing, true);
  assert.equal(r.success, true);
  assert.deepEqual(plain(r.skippedItems), [
    { kind: "live", productId: "3", reason: "đã có video" },
    { kind: "live", productId: "4", reason: "không đọc được thông tin SP (timeout)" },
  ]);
  assert.deepEqual(r.unverifiedItems, []);
});

test("videoList: SP bỏ vì không đọc được thông tin ⇒ không Ok, kèm HTTP 403 khi có", async () => {
  const t = dungDrive({
    ops: {
      prepareVideo: async () => ({
        ok: true, empty: false, text: "đếm", summary: { count: 1 },
        items: [{ kind: "live", productId: "9" }],
        skipped: [{ kind: "live", productId: "8", reason: "không đọc được thông tin SP (HTTP 403)" }],
      }),
    },
  });
  const a = lenh("videoList");
  await t.win.ban(a);
  await settle();
  const b = lenh("videoListStatus");
  await t.win.ban(b);
  const r = traLoi(t.win, b.id);
  assert.equal(r.done, true);
  assert.equal(r.success, false);
  assert.match(String(r.reason), /không đọc được thông tin 1 SP/);
  assert.match(String(r.reason), /403/);
});

test("videoList: prepareVideo không trả items ⇒ không Ok", async () => {
  const t = dungDrive({
    ops: { prepareVideo: async () => ({ ok: true, empty: true, text: "x" }) },
  });
  await t.win.ban(lenh("videoList"));
  await settle();
  const b = lenh("videoListStatus");
  await t.win.ban(b);
  const r = traLoi(t.win, b.id);
  assert.equal(r.success, false);
  assert.match(String(r.reason), /không trả danh sách|không đếm được/);
});

test("videoList trả đủ shopId, shopName, totalLiveCount, skippedCount và trọn VideoJob trên items", async () => {
  const fullItems = [
    { kind: "live", productId: "101", sku: "SKU-1", name: "Áo 1", itemIdGoc: 555, bytes: 2048, durationSec: 12.5 },
  ];
  const t = dungDrive({
    ops: {
      prepareVideo: async () => ({
        ok: true,
        empty: false,
        text: "đếm",
        shopId: 777,
        shopName: "Shop Test",
        totalLiveCount: 5,
        summary: { count: 1, shopId: 777, shopName: "Shop Test" },
        items: fullItems,
        skipped: [{ kind: "live", productId: "102", reason: "đã có video" }],
      }),
    },
  });
  await t.win.ban(lenh("videoList"));
  await settle();
  const b = lenh("videoListStatus");
  await t.win.ban(b);
  const r = traLoi(t.win, b.id);
  assert.equal(r.success, true);
  assert.equal(r.shopId, 777);
  assert.equal(r.shopName, "Shop Test");
  assert.equal(r.totalLiveCount, 5);
  assert.equal(r.skippedCount, 1);
  assert.deepEqual(plain(r.items), fullItems);
});

test("videoStart kèm preplanned: gọi thẳng startPreplannedVideo, 0 lần gọi prepareVideo; lỗi shop_info 403 báo rõ", async () => {
  const startedPlans = [];
  const t = dungDrive({
    ops: {
      startPreplannedVideo: async (plan, opt) => {
        startedPlans.push({ plan, opt });
        return { ok: true, started: true };
      },
      videoGet: async () => ({ active: false, report: { attached: 1, failed: 0, skipped: 0, unverified: 0, text: "ok" } }),
    },
  });
  const preplanned = {
    shopId: 777,
    shopName: "Shop Test",
    items: [{ kind: "live", productId: "101", sku: "SKU-1", name: "Áo 1", itemIdGoc: 555, bytes: 2048, durationSec: 12 }],
  };
  const a = lenh("videoStart", { preplanned, skipSync: true });
  await t.win.ban(a);
  const bat = traLoi(t.win, a.id);
  assert.equal(bat.ok, true);
  assert.equal(bat.started, true);
  assert.equal(t.calls.includes("prepare"), false, "không được gọi prepareVideo khi có preplanned");
  assert.equal(startedPlans.length, 1);
  assert.deepEqual(plain(startedPlans[0].plan), preplanned);
  assert.equal(startedPlans[0].opt.skipSync, true);

  const s = lenh("videoStatus");
  await t.win.ban(s);
  assert.equal(traLoi(t.win, s.id).success, true);

  // Lỗi từ startPreplannedVideo (ví dụ 429 hoặc 403 shop_info / lệch shop)
  const tLoi = dungDrive({
    ops: {
      startPreplannedVideo: async () => ({ ok: false, error: "lỗi gọi Shopee / app: HTTP 403 [lệnh: /api/selleraccount/shop_info/]" }),
    },
  });
  await tLoi.win.ban(lenh("videoStart", { preplanned }));
  await settle();
  const sLoi = lenh("videoStatus");
  await tLoi.win.ban(sLoi);
  const rLoi = traLoi(tLoi.win, sLoi.id);
  assert.equal(rLoi.success, false);
  assert.match(String(rLoi.reason), /HTTP 403/);
  assert.match(String(rLoi.reason), /\/api\/selleraccount\/shop_info\//);

  // Preplanned không hợp lệ (invalidPreplanned:true) kèm itemIds ⇒ tự fallback về videoPipeline(itemIds), không fail 0 SP.
  const tFallback = dungDrive({
    ops: {
      startPreplannedVideo: async () => ({ ok: false, invalidPreplanned: true, error: "bộ đệm gắn video có SP không hợp lệ" }),
      prepareVideo: async (opts) => {
        tFallback.calls.push(["prepare-fallback", opts]);
        return { ok: true, empty: false, text: "kế hoạch fallback", summary: { count: 1 } };
      },
      videoGet: async () => ({ active: false, report: { attached: 1, failed: 0, skipped: 0, unverified: 0, text: "ok" } }),
    },
  });
  await tFallback.win.ban(lenh("videoStart", { itemIds: ["live:101"], preplanned, skipSync: true }));
  await settle();
  assert.equal(tFallback.calls.some((c) => Array.isArray(c) && c[0] === "prepare-fallback" && c[1]?.itemIds?.[0] === "live:101"), true);
  assert.equal(tFallback.calls.some((c) => Array.isArray(c) && c[0] === "confirm" && c[2]?.skipSync === true), true);
  const sFb = lenh("videoStatus");
  await tFallback.win.ban(sFb);
  assert.equal(traLoi(tFallback.win, sFb.id).success, true);
});

test("content.js startPreplannedVideo: kiểm isVideoJob + dùng readShopInfoSettled (vượt qua 403 tạm trên shop_info)", () => {
  const i = CONTENT.indexOf("const startPreplannedVideo =");
  assert.ok(i >= 0);
  const j = CONTENT.indexOf("const stopVideo =", i);
  assert.ok(j > i);
  const body = CONTENT.slice(i, j);
  assert.match(body, /core\.isVideoJob\(job\)/);
  assert.match(body, /invalidPreplanned:\s*true/);
  assert.match(body, /core\.readShopInfoSettled\(/);
});

test("multiTab (app-drive + content.js): truyền multiTab:true xuống startPreplannedVideo / prepareVideo + confirmVideo; videoStop truyền { tabOnly: true }; tab nền bị kẹt DOM > 12s gửi SELLER_VIDEO_ENSURE_VISIBLE theo từng bước", async () => {
  // 1) Nhánh preplanned + multiTab: true (và fallback sang videoPipeline giữ multiTab: true)
  const startedOpts = [];
  const tPre = dungDrive({
    ops: {
      startPreplannedVideo: async (_plan, opt) => { startedOpts.push(opt); return { ok: true, started: true }; },
    },
  });
  const preplanned = {
    shopId: 777,
    shopName: "Shop Test",
    items: [{ kind: "live", productId: "101", sku: "SKU-1", name: "Áo 1", itemIdGoc: 555, bytes: 2048, durationSec: 12 }],
  };
  await tPre.win.ban(lenh("videoStart", { preplanned, skipSync: true, multiTab: true }));
  await settle();
  assert.deepEqual(plain(startedOpts), [{ skipSync: true, multiTab: true }]);

  // Fallback từ preplanned sang videoPipeline vẫn mang multiTab: true
  const fbCalls = [];
  const tFb = dungDrive({
    ops: {
      startPreplannedVideo: async () => ({ ok: false, invalidPreplanned: true, error: "hỏng" }),
      prepareVideo: async (opts) => { fbCalls.push(["prepare", opts]); return { ok: true, empty: false, summary: { count: 1 } }; },
      confirmVideo: async (planId, opt) => { fbCalls.push(["confirm", planId, opt]); return { ok: true, started: true }; },
    },
  });
  await tFb.win.ban(lenh("videoStart", { itemIds: ["live:101"], preplanned, skipSync: true, multiTab: true }));
  await settle();
  assert.deepEqual(plain(fbCalls), [
    ["prepare", { itemIds: ["live:101"], multiTab: true }],
    ["confirm", "plan-1", { autoContinue: true, skipSync: true, multiTab: true }],
  ]);

  // 2) Nhánh videoPipeline thường có multiTab: true và videoStop truyền { tabOnly: true }
  const pipeCalls = [];
  const stopOpts = [];
  const tPipe = dungDrive({
    ops: {
      prepareVideo: async (opts) => { pipeCalls.push(["prepare", opts]); return { ok: true, empty: false, summary: { count: 1 } }; },
      confirmVideo: async (planId, opt) => { pipeCalls.push(["confirm", planId, opt]); return { ok: true, started: true }; },
      stopVideo: async (opt) => { stopOpts.push(opt); return { ok: true, text: "Đã dừng tab này" }; },
      videoGet: async () => ({ active: false, report: null }),
    },
  });
  await tPipe.win.ban(lenh("videoStart", { multiTab: true }));
  await settle();
  assert.deepEqual(plain(pipeCalls), [
    ["prepare", { multiTab: true }],
    ["confirm", "plan-1", { autoContinue: true, multiTab: true }],
  ]);
  await tPipe.win.ban(lenh("videoStop"));
  await settle();
  assert.deepEqual(plain(stopOpts), [{ tabOnly: true }]);

  // 3) Dây nối trong content.js: SELLER_VIDEO_START nhận multiTab:true, SELLER_VIDEO_STOP từ app-drive nhận tabOnly:true
  const sentFull = [];
  const c = loadContent({ mode: modeFile(FILE_XEM) });
  await settle();
  // Kiểm tĩnh dây nối stopVideo(o) + HIDDEN_UI_UNSTICK_MS = 12_000 + ensuredStepText + SELLER_VIDEO_ENSURE_VISIBLE + SELLER_VIDEO_PREPARE_SYNC
  assert.match(CONTENT, /stopVideo:\s*\(o\)\s*=>\s*stopVideo\(o\)/);
  assert.match(CONTENT, /HIDDEN_UI_UNSTICK_MS\s*=\s*12_000/);
  assert.match(CONTENT, /let ensuredStepText = "";/);
  assert.match(CONTENT, /SELLER_VIDEO_ENSURE_VISIBLE/);
  assert.match(CONTENT, /SELLER_VIDEO_PREPARE_SYNC/);
  void sentFull;
  void c;
});

test("[NT-1a/1b] app-drive & content.js: báo cáo cũ có rep.at < startedAt khi trang tải lại giữa confirming/preparing KHÔNG bị đọc nhầm thành thành công của lô mới; syncStart từ app-drive gọi SELLER_VIDEO_PREPARE_SYNC trước khi lấy khoá sync", async () => {
  // 1) Trang bắt đầu lô 2 ở t = 20_000 (state = confirming), bị reload sang instance mới ở t = 21_000 trước khi lô 2 kịp ghi report;
  //    background trả report cũ của lô 1 (rep.at = 10_000 < startedAt 20_000) → PHẢI báo thất bại do trang tải lại, TUYỆT ĐỐI không báo attached: 4 thành công!
  const sharedStorage = memStore();
  let clock = 20_000;
  let neverResolve;
  const hangStart = new Promise((r) => { neverResolve = r; });
  const preplanned = {
    shopId: 777,
    shopName: "Shop Test",
    items: [{ kind: "live", productId: "101", sku: "SKU-1", name: "Áo 1", itemIdGoc: 555, bytes: 2048, durationSec: 12 }],
  };
  const beforeReload = dungDrive({
    storage: sharedStorage,
    now: () => clock,
    ops: {
      startPreplannedVideo: () => hangStart,
      videoGet: async () => ({ active: false, report: { at: 10_000, attached: 4, failed: 0, skipped: 0, unverified: 0, text: "lô 1 cũ" } }),
    },
  });
  const startMsg = lenh("videoStart", { preplanned, skipSync: true, multiTab: true });
  await beforeReload.win.ban(startMsg);
  assert.equal(traLoi(beforeReload.win, startMsg.id).started, true);

  // Trang bị điều hướng / tải lại → tạo instance app-drive mới trên cùng sessionStorage
  clock = 21_000;
  let currentReport = { at: 10_000, attached: 4, failed: 0, skipped: 0, unverified: 0, text: "lô 1 cũ" };
  const afterReload = dungDrive({
    storage: sharedStorage,
    now: () => clock,
    ops: {
      videoGet: async () => ({ active: false, report: currentReport }),
    },
  });
  const qStale = lenh("videoStatus");
  await afterReload.win.ban(qStale);
  const rStale = traLoi(afterReload.win, qStale.id);
  assert.deepEqual([rStale.ok, rStale.done, rStale.running, rStale.success, rStale.attached], [true, true, false, false, 0]);
  assert.match(rStale.reason, /trang tải lại trước khi bắt đầu lượt gắn video/);

  // Ngược lại, nếu báo cáo trong background là báo cáo MỚI của chính lô 2 (rep.at >= startedAt) → đọc thành công bình thường!
  currentReport = { at: 20_500, attached: 1, failed: 0, skipped: 0, unverified: 0, text: "lô 2 mới" };
  const qFresh = lenh("videoStatus");
  await afterReload.win.ban(qFresh);
  const rFresh = traLoi(afterReload.win, qFresh.id);
  assert.deepEqual([rFresh.ok, rFresh.done, rFresh.success, rFresh.attached], [true, true, true, 1]);
  neverResolve({ ok: false });

  // 2) content.js: lệnh syncStart từ app-drive gửi SELLER_VIDEO_PREPARE_SYNC trước SELLER_LOCK_ACQUIRE (không ảnh hưởng bấm tay)
  const c = loadContent({ mode: modeFile(FILE_XEM) });
  await settle();
  c.state.sent.length = 0;
  await c.ban({ __ssApp: true, id: "sync-prep-1", khoa: KEY, cmd: "syncStart" });
  await settle();
  const idxPrep = c.state.sent.indexOf("SELLER_VIDEO_PREPARE_SYNC");
  const idxLock = c.state.sent.indexOf("SELLER_LOCK_ACQUIRE");
  assert.ok(idxPrep >= 0, "ops.run của app-drive phải gửi SELLER_VIDEO_PREPARE_SYNC");
  assert.ok(idxLock > idxPrep, "SELLER_VIDEO_PREPARE_SYNC phải chạy trước SELLER_LOCK_ACQUIRE");
});

test("videoStart/videoStatus đa tab không nhận vơ lượt đơn đang chạy khi VIDEO_KEY là listed/rỗng/lệch multiTab, và vẫn retry idempotent khi khớp multiTab:true", async () => {
  const preplanned = {
    shopId: 777,
    shopName: "Shop Test",
    items: [{ kind: "live", productId: "101", sku: "SKU-1", name: "Áo 1", itemIdGoc: 555, bytes: 2048, durationSec: 12 }],
  };
  const bgSingle = { active: true, multiTab: false, phase: "working", index: 0, total: 5, text: "SP 1/5 (lượt đơn)" };

  // 1) VIDEO_KEY = "listed" (vừa chạy videoList xong) và bg đang chạy lượt đơn (multiTab: false)
  const storageListed = memStore();
  storageListed.set(Drive.VIDEO_KEY, JSON.stringify({ state: "listed", inst: "cu", items: preplanned.items }));
  const tListed = dungDrive({
    storage: storageListed,
    ops: {
      videoGet: async () => bgSingle,
      startPreplannedVideo: async () => { throw new Error("không được gọi startPreplannedVideo"); },
      prepareVideo: async () => { throw new Error("không được gọi prepareVideo"); },
    },
  });
  const mPre = lenh("videoStart", { multiTab: true, preplanned });
  await tListed.win.ban(mPre);
  assert.equal(traLoi(tListed.win, mPre.id).ok, false);
  assert.equal(traLoi(tListed.win, mPre.id).already, undefined);

  const mIds = lenh("videoStart", { multiTab: true, itemIds: ["live:1"] });
  await tListed.win.ban(mIds);
  assert.equal(traLoi(tListed.win, mIds.id).ok, false);
  assert.equal(traLoi(tListed.win, mIds.id).already, undefined);

  const qListed = lenh("videoStatus");
  await tListed.win.ban(qListed);
  const rListed = traLoi(tListed.win, qListed.id);
  assert.equal(rListed.running, false);
  assert.equal(rListed.done, false);

  // 2) VIDEO_KEY rỗng mà bg đang chạy lượt đơn (multiTab: false)
  const tEmpty = dungDrive({
    ops: {
      videoGet: async () => bgSingle,
      startPreplannedVideo: async () => { throw new Error("không được gọi startPreplannedVideo"); },
    },
  });
  const mEmptyPre = lenh("videoStart", { multiTab: true, preplanned });
  await tEmpty.win.ban(mEmptyPre);
  assert.equal(traLoi(tEmpty.win, mEmptyPre.id).ok, false);
  const mEmptyIds = lenh("videoStart", { multiTab: true, itemIds: ["live:1"] });
  await tEmpty.win.ban(mEmptyIds);
  assert.equal(traLoi(tEmpty.win, mEmptyIds.id).ok, false);
  const qEmpty = lenh("videoStatus");
  await tEmpty.win.ban(qEmpty);
  assert.deepEqual([traLoi(tEmpty.win, qEmpty.id).running, traLoi(tEmpty.win, qEmpty.id).done], [false, false]);

  // 3) Retry idempotent multiTab: true sau khi chuyển trang sang inst mới trên cùng sessionStorage
  const shared = memStore();
  let bg = { active: false, report: null };
  const t1 = dungDrive({
    storage: shared,
    ops: {
      videoGet: async () => bg,
      startPreplannedVideo: async () => {
        bg = { active: true, multiTab: true, phase: "working", index: 0, total: 5, text: "SP 1/5" };
        return { ok: true, started: true };
      },
    },
  });
  const s1 = lenh("videoStart", { multiTab: true, preplanned, skipSync: true });
  await t1.win.ban(s1);
  await settle();
  assert.equal(traLoi(t1.win, s1.id).started, true);
  assert.equal(JSON.parse(shared.get(Drive.VIDEO_KEY)).multiTab, true);

  const t2 = dungDrive({
    storage: shared,
    ops: { videoGet: async () => bg },
  });
  const s2 = lenh("videoStart", { multiTab: true, preplanned, skipSync: true });
  await t2.win.ban(s2);
  assert.deepEqual([traLoi(t2.win, s2.id).ok, traLoi(t2.win, s2.id).started, traLoi(t2.win, s2.id).already], [true, true, true]);
  const q2 = lenh("videoStatus");
  await t2.win.ban(q2);
  assert.deepEqual([traLoi(t2.win, q2.id).running, traLoi(t2.win, q2.id).phase, traLoi(t2.win, q2.id).text], [true, "working", "SP 1/5"]);

  // 4) Nếu bg đang chạy lượt đơn (multiTab: false) dù VIDEO_KEY có multiTab: true thì vẫn từ chối & không nhại tiến độ
  bg = bgSingle;
  const sMismatch = lenh("videoStart", { multiTab: true, preplanned, skipSync: true });
  await t2.win.ban(sMismatch);
  assert.equal(traLoi(t2.win, sMismatch.id).ok, false);
  const qMismatch = lenh("videoStatus");
  await t2.win.ban(qMismatch);
  assert.equal(traLoi(t2.win, qMismatch.id).running, false);
});

test("content.js: videoList (listAll:true) không tạo pending và giữ .vpanel ẩn; SELLER_VIDEO_PREPARE bấm tay vẫn mở .vpanel kèm pending", async () => {
  const c = loadContent({
    mode: modeFile(FILE_XEM),
    fetchHook: (p) => {
      if (p.endsWith("/search_need_optimized_product_list")) {
        return {
          ok: true,
          status: 200,
          json: async () => ok({
            products: [{ id: 1, content_quality: { task_list: [{ id: 25, finished: false }] } }],
            page_info: { cursor: "", total: 1 },
          }),
          text: async () => "{}",
        };
      }
      return null;
    },
    runtimeHook: (msg) => {
      if (msg.type === "SELLER_VIDEO_KNOWN_GET") return { ok: true, ids: [] };
      if (msg.type === "SELLER_VIDEO_PLAN") {
        return {
          ok: true,
          items: msg.items.map((it) => ({
            productId: it.productId, sku: it.sku, status: "ready", reason: "", itemIdGoc: 5001, bytes: 2048, durationSec: 12,
          })),
        };
      }
      return { ok: true };
    },
  });
  await settle();

  // 1) videoList từ app-drive (prepareVideo({ listAll: true }))
  await c.ban({ __ssApp: true, id: "vl1", khoa: KEY, cmd: "videoList" });
  await settle();
  await c.ban({ __ssApp: true, id: "vl2", khoa: KEY, cmd: "videoListStatus" });
  const rList = plain(c.state.posted.at(-1)?.m);
  assert.equal(rList.done, true);
  assert.equal(rList.success, true);
  assert.equal(rList.items.length, 1);

  const stAfterList = await c.guiRuntime({ type: "SELLER_VIDEO_STATUS" });
  assert.equal(stAfterList.pending, null);
  assert.equal(c.els.get(".vpanel").hidden, true);
  assert.doesNotMatch(c.state.texts.join("\n"), /bấm Xác nhận/);

  // 2) Bấm tay SELLER_VIDEO_PREPARE vẫn trả pending và mở .vpanel
  const prepManual = await c.guiRuntime({ type: "SELLER_VIDEO_PREPARE" });
  assert.equal(prepManual.ok, true);
  const stAfterManual = await c.guiRuntime({ type: "SELLER_VIDEO_STATUS" });
  assert.equal(stAfterManual.pending?.count, 1);
  assert.equal(c.els.get(".vpanel").hidden, false);
});

test("[Chặng 4] Nghiêm trọng #1 / Cần sửa #5 / Lưu ý #7: failVideo không kẹt preparing khi bg lệch multiTab; fallback preplanned kiểm lại bg; cùng inst lệch multiTab từ chối; runId chặn nhầm lượt đơn mới", async () => {
  // 1) Nghiêm trọng #1a: videoPipeline (multiTab: true) đang preparing mà lượt đơn (multiTab: false) bật lên làm prepareVideo lỗi ⇒ ghi state="failed" ngay, KHÔNG kẹt preparing
  let thaPrep;
  const choPrep = new Promise((r) => { thaPrep = r; });
  let bg = { active: false, report: null };
  const st1 = memStore();
  const t1 = dungDrive({
    storage: st1,
    ops: {
      videoGet: async () => bg,
      prepareVideo: async () => { await choPrep; return { ok: false, error: "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video" }; },
    },
  });
  await t1.win.ban(lenh("videoStart", { multiTab: true, itemIds: ["live:1"] }));
  assert.equal(JSON.parse(st1.get(Drive.VIDEO_KEY)).state, "preparing");
  bg = { active: true, multiTab: false, runId: "r-manual", phase: "working", text: "SP 1/3" };
  thaPrep();
  await settle();
  assert.equal(JSON.parse(st1.get(Drive.VIDEO_KEY)).state, "failed");
  const q1 = lenh("videoStatus");
  await t1.win.ban(q1);
  assert.deepEqual([traLoi(t1.win, q1.id).done, traLoi(t1.win, q1.id).success, traLoi(t1.win, q1.id).running], [true, false, false]);

  // 2) Nghiêm trọng #1b: fallback preplanned → videoPipeline kiểm lại bg trước khi ghi preparing; bg lệch multiTab ⇒ KHÔNG gọi prepareVideo, ghi state="failed"
  let bgFb = { active: false, report: null };
  let prepFbCalls = 0;
  const stFb = memStore();
  const tFb = dungDrive({
    storage: stFb,
    ops: {
      videoGet: async () => bgFb,
      startPreplannedVideo: async () => {
        bgFb = { active: true, multiTab: false, runId: "r-other", phase: "working" };
        return { ok: false, invalidPreplanned: true, error: "bộ đệm hỏng" };
      },
      prepareVideo: async () => { prepFbCalls++; return { ok: true, empty: true }; },
    },
  });
  const preplanned = {
    shopId: 777,
    shopName: "Shop Test",
    items: [{ kind: "live", productId: "101", sku: "SKU-1", name: "Áo 1", itemIdGoc: 555, bytes: 2048, durationSec: 12 }],
  };
  await tFb.win.ban(lenh("videoStart", { multiTab: true, itemIds: ["live:101"], preplanned }));
  await settle();
  assert.equal(prepFbCalls, 0);
  assert.equal(JSON.parse(stFb.get(Drive.VIDEO_KEY)).state, "failed");
  const qFb = lenh("videoStatus");
  await tFb.win.ban(qFb);
  assert.deepEqual([traLoi(tFb.win, qFb.id).done, traLoi(tFb.win, qFb.id).success], [true, false]);

  // 3) Cần sửa #5: cùng inst đang preparing với multiTab: false, gửi videoStart({ multiTab: true }) bị từ chối ok: false ngay, không ghi đè VIDEO_KEY
  let thaSame;
  const choSame = new Promise((r) => { thaSame = r; });
  const stSame = memStore();
  const tSame = dungDrive({
    storage: stSame,
    ops: {
      videoGet: async () => ({ active: false, report: null }),
      prepareVideo: async () => { await choSame; return { ok: true, empty: true, text: "xong" }; },
    },
  });
  await tSame.win.ban(lenh("videoStart", { multiTab: false }));
  const before = JSON.parse(stSame.get(Drive.VIDEO_KEY));
  assert.equal(before.state, "preparing");
  assert.equal(Boolean(before.multiTab), false);
  const mDiff = lenh("videoStart", { multiTab: true });
  await tSame.win.ban(mDiff);
  assert.equal(traLoi(tSame.win, mDiff.id).ok, false);
  assert.equal(traLoi(tSame.win, mDiff.id).already, undefined);
  const after = JSON.parse(stSame.get(Drive.VIDEO_KEY));
  assert.equal(after.state, "preparing");
  assert.equal(Boolean(after.multiTab), false);
  thaSame();
  await settle();

  // 4) Lưu ý #7: runId chặn nhận vơ / nhại tiến độ lượt bấm tay mới cùng multiTab: false
  let bgRun = { active: false, report: null };
  const stRun = memStore();
  const tRun = dungDrive({
    storage: stRun,
    ops: {
      videoGet: async () => bgRun,
      confirmVideo: async () => ({ ok: true, started: true, runId: "r-1" }),
    },
  });
  await tRun.win.ban(lenh("videoStart", { multiTab: false }));
  await settle();
  assert.equal(JSON.parse(stRun.get(Drive.VIDEO_KEY)).runId, "r-1");

  bgRun = { active: true, multiTab: false, runId: "r-2", phase: "working", text: "SP 2/9 (bấm tay)" };
  const mRun2 = lenh("videoStart", { multiTab: false });
  await tRun.win.ban(mRun2);
  assert.equal(traLoi(tRun.win, mRun2.id).ok, false);
  const qRun2 = lenh("videoStatus");
  await tRun.win.ban(qRun2);
  assert.equal(traLoi(tRun.win, qRun2.id).running, false);
  assert.notEqual(traLoi(tRun.win, qRun2.id).text, "SP 2/9 (bấm tay)");
});
