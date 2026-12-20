// content.js chạy NGUYÊN trong vm với DOM / chrome / fetch giả: nút nổi dựng được và bấm được. Xoá bản nháp nay lái giao diện (prepare không đọc API, confirm kèm planId,
// chưa ở trang Bản nháp thì chuyển trang, không POST delete_product, không hẹn tải lại). Luồng API xoá theo lô còn test ở delete.test.mjs. Khoá chung giữa các tab (lock.js thật).
// Chạy: node --test "extensions/shopee-seller-sync/tests/content.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { createLockManager, memoryStore } from "../lock.js";
import { readSrc } from "./read-src.mjs";

const read = (f) => readSrc(fileURLToPath(new URL(`../${f}`, import.meta.url)));
const CORE = read("sync-core.js");
const CONTENT = read("content.js");
const PAGE_BRIDGE = read("page-bridge.js");
const realSetTimeout = setTimeout;
const realClearTimeout = clearTimeout;
const SC_ORIGIN = "https://banhang.shopee.vn";

const ok = (data) => ({ code: 0, message: "succ", data });
const range = (n, from = 1) => Array.from({ length: n }, (_, i) => from + i);

/** DOM giả: phần tử theo selector ỔN ĐỊNH (cùng selector → cùng phần tử), click() chạy handler và trả promise của nó. */
const makeDom = () => {
  const els = new Map();
  const mk = () => {
    const handlers = {};
    return {
      style: {}, hidden: false, disabled: false, textContent: "", value: "", innerHTML: "",
      addEventListener(t, f) { handlers[t] = f; }, click: () => handlers.click?.(), focus() {}, appendChild() {},
    };
  };
  const root = { innerHTML: "", querySelector: (sel) => { if (!els.has(sel)) els.set(sel, mk()); return els.get(sel); } };
  const host = { ...mk(), attachShadow: () => root };
  return { root, el: (sel) => root.querySelector(sel), host };
};

/**
 * Dựng content.js với Seller Centre giả (bản nháp = mảng id, xoá thật bớt) và chrome.runtime giả. lock = bộ quản lý khoá DÙNG CHUNG (hai tab = hai
 * setup cùng một lock, khác tabId). gates.push / gates.post = promise chặn tới khi test mở (giữ tab đang bận).
 */
const setup = ({
  drafts = [], live = [], shopId = 7, stubborn = new Set(), onPost = null, clock = null, postResponse = null, lock = createLockManager(memoryStore()),
  tabId = 1, gates = {}, flagOf = () => 31, failIds = new Map(), publishResponse = null, failReadAfterPost = false, publishStatus = null, listStatus = null, noBridge = false, sessionData = null, reloadable = true,
} = {}) => {
  const state = { session: new Map(sessionData ?? []), events: [], reloads: 0, drafts: [...drafts], live: [...live], shopId, posts: [], sent: [], listener: null, logs: [], intervals: [], heartbeats: 0, blocked: 0 };
  const dom = makeDom();
  // world = "isolated" (content script) hoặc "page" (main world, nơi SDK của Shopee gắn Af-Ac-Enc-Sz-Token): POST publish từ isolated world bị 403 như thật.
  const fetchImpl = async (url, init = {}, world = "isolated") => {
    const u = new URL(url);
    const respond = (json, status = 200) => ({ ok: status >= 200 && status < 300, status, json: async () => json, text: async () => (json === undefined ? "" : JSON.stringify(json)) });
    if (init.method === "POST") {
      const isPublish = u.pathname === "/api/tool/mass_product/publish_product/";
      if (isPublish && world !== "page") { state.blocked++; return respond({ code: 1000100009, message: "no token" }, 403); }
      if (gates.post) await gates.post;
      const body = JSON.parse(init.body);
      state.posts.push({ path: u.pathname, body, headers: init.headers, credentials: init.credentials, world });
      const forced = isPublish ? publishStatus?.(state.posts.length) : null;
      if (forced) return respond({ code: 1, message: "forced" }, forced);
      for (const id of body.unpublished_ids) {
        if (isPublish && failIds.has(id)) continue;                              // Shopee từ chối SP này: còn trong bản nháp
        const i = state.drafts.indexOf(id);
        if (i >= 0 && !stubborn.has(id)) { state.drafts.splice(i, 1); if (isPublish) state.live.push(id); }   // đăng xong: bản nháp → SP live
      }
      await onPost?.(state.posts.length, state);
      if (isPublish) {
        return respond(publishResponse?.(state.posts.length, body) ?? {
          code: 0, message: "success", user_message: "success",
          data: {
            result: body.unpublished_ids.map((id) => (failIds.has(id)
              ? { unpublished_id: id, code: 1, message: "fail", user_message: failIds.get(id), transify_key: "" }
              : { unpublished_id: id, product_id: id + 40_000_000_000, code: 0, message: "success", user_message: "success", transify_key: "" })),
          },
        });
      }
      return respond(postResponse?.(state.posts.length) ?? { code: 0, message: "succ" });
    }
    if (u.pathname === "/api/selleraccount/shop_info/") return respond(ok({ shop_id: state.shopId, name: `shop${state.shopId}` }));
    if (failReadAfterPost && state.posts.length > 0 && u.pathname.endsWith("/get_draft_product_list")) throw new Error("mất mạng");   // đọc lại xác nhận sau POST thất bại
    if (u.pathname.endsWith("/get_draft_product_list") && listStatus?.(state.posts.length)) return respond({}, listStatus(state.posts.length));
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number"));
      const size = Math.min(Number(u.searchParams.get("page_size")), 48);
      return respond(ok({
        products: state.drafts.slice((n - 1) * size, n * size).map((id) => ({ id, name: `Nháp ${id}`, parent_sku: `D${id}`, validation_flag: flagOf(id) })),
        page_info: { total: state.drafts.length },
      }));
    }
    if (u.pathname.endsWith("/search_product_list")) {
      return respond(ok({ products: state.live.map((id) => ({ id, name: `Live ${id}`, parent_sku: `L${id}` })), page_info: { cursor: "", total: state.live.length } }));
    }
    throw new Error("URL lạ " + url);
  };
  const ctx = vm.createContext({
    URL, Date: clock ? class FakeDate extends Date { static now() { return clock.now; } } : Date, Math, JSON, Number, String, Array, Object, Set, Error, Promise,
    encodeURIComponent, console: { log: (...a) => state.logs.push(a.join(" ")) },
    // nghỉ giữa trang / lô (≤ 2 giây): chạy ngay; chỉ hạn chờ của cầu nối (bắt tay 3 giây, POST 65 giây) là hẹn giờ thật (bị clear khi có trả lời).
    setTimeout: (f, ms) => { if (ms >= 2_500 && !(ms >= 5_000 && ms <= 10_000)) return realSetTimeout(f, ms); f(); return 0; }, clearTimeout: (h) => realClearTimeout(h),
    setInterval: (f) => { state.intervals.push(f); return state.intervals.length; }, clearInterval: () => {},
    fetch: (url, init) => fetchImpl(url, init, "isolated"),
    navigator: { clipboard: { writeText: async (t) => { state.clipboard = t; } } },
    document: { body: dom.host, createElement: () => dom.host },
    localStorage: { getItem: (k) => (k === "sc-fe-ver" ? "1.2.3" : null) }, sessionStorage: {
      getItem: (k) => (state.session.has(k) ? state.session.get(k) : null),
      setItem: (k, v) => { state.events.push("storage-set"); state.session.set(k, String(v)); },
      removeItem: (k) => { state.session.delete(k); },
    },
    // Tải lại trang (đợt 2c): ghi vào events để kiểm THỨ TỰ (nhả khoá → trả lời popup → lưu kết quả → tải lại).
    location: reloadable === false ? { href: `${SC_ORIGIN}/portal/product/list/live/all` } : {
      href: `${SC_ORIGIN}/portal/product/list/live/all`,
      reload: () => { state.reloads++; state.events.push("reload"); },
      assign: (url) => { state.assigned = String(url); state.events.push("assign"); },
    },
    chrome: {
      runtime: {
        sendMessage: async (msg) => {
          state.sent.push(msg.type);
          switch (msg.type) {
            case "SELLER_SYNC_COOKIES": return { cds: "cds-abc", shopUserId: "5" };
            case "SELLER_SYNC_PUSH": if (gates.push) await gates.push; return { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_LOCK_ACQUIRE": if (gates.acquire) await gates.acquire; return lock.acquire({ owner: tabId, kind: msg.kind });
            case "SELLER_LOCK_HEARTBEAT": state.heartbeats++; return { ok: await lock.heartbeat(msg.token) };
            case "SELLER_LOCK_RELEASE": { const r = { ok: await lock.release(msg.token) }; state.events.push("lock-release"); return r; }
            default: return { ok: true };
          }
        },
        onMessage: { addListener: (f) => { state.listener = f; } },
      },
    },
  });
  ctx.globalThis = ctx;
  // Cầu nối: hai "world" (content = ctx, trang = pageCtx) dùng chung MỘT bus window.postMessage; mỗi listener thấy event.source = cửa sổ của chính nó.
  const listeners = [];
  const attach = (w) => {
    // Trong vm, `window` / `globalThis` là global của context, KHÔNG phải đối tượng sandbox truyền vào createContext → source phải là global trong context.
    const self = vm.runInContext("globalThis", w);
    w.location = Object.assign(w.location ?? {}, { origin: SC_ORIGIN });   // giữ location.reload giả của harness (đợt 2c)
    w.addEventListener = (type, f) => { if (type === "message") listeners.push({ w, self, f }); };
    w.removeEventListener = (type, f) => { const i = listeners.findIndex((l) => l.w === w && l.f === f); if (i >= 0) listeners.splice(i, 1); };
    w.postMessage = (data) => { for (const l of [...listeners]) Promise.resolve().then(() => l.f({ source: l.self, origin: SC_ORIGIN, data })); };
  };
  const pageCtx = vm.createContext({ URL, JSON, Promise, Error, Object, String, Array, AbortController, setTimeout: realSetTimeout, clearTimeout: realClearTimeout,
    fetch: (url, init) => fetchImpl(url, init, "page") });
  pageCtx.window = pageCtx;
  attach(ctx);
  attach(pageCtx);
  if (!noBridge) vm.runInContext(PAGE_BRIDGE, pageCtx);                            // noBridge: giả lập tab chưa nạp page-bridge.js (chưa F5 sau khi cập nhật)
  vm.runInContext(CORE, ctx);
  vm.runInContext(CONTENT, ctx);
  const call = (msg) => new Promise((resolve) => { state.listener(msg, {}, (r) => { state.events.push("response"); resolve(r); }); });
  const prepare = () => call({ type: "SELLER_DELETE_PREPARE" });
  const confirm = (prep) => call({ type: "SELLER_DELETE_CONFIRM", planId: prep.summary.planId });
  const preparePub = () => call({ type: "SELLER_PUBLISH_PREPARE" });
  const confirmPub = (prep) => call({ type: "SELLER_PUBLISH_CONFIRM", planId: prep.summary.planId });
  return { state, call, prepare, confirm, preparePub, confirmPub, el: dom.el, lock, html: () => dom.root.innerHTML };
};

test("xoá bản nháp: prepare không đọc API, chỉ hiện chữ xác nhận + planId; confirm cần đúng planId", async () => {
  const { state, call, prepare } = setup({ drafts: range(45, 1000), live: range(10, 900000) });
  const cookies = state.sent.filter((t) => t === "SELLER_SYNC_COOKIES").length;
  const prep = await prepare();
  assert.equal(prep.ok, true, prep.error);
  assert.equal(prep.empty, false);
  assert.match(prep.summary.planId, /^d\d+-/);
  assert.match(prep.summary.text, /«Xóa»/);
  assert.equal(state.posts.length, 0);
  assert.equal(state.sent.filter((t) => t === "SELLER_SYNC_COOKIES").length, cookies);
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending.planId, prep.summary.planId);
  for (const bad of [undefined, "", "p999-x", 12]) {
    const r = await call({ type: "SELLER_DELETE_CONFIRM", planId: bad });
    assert.equal(r.ok, false, String(bad));
    assert.equal(r.stalePlan, true, String(bad));
  }
  assert.equal(state.posts.length, 0);
  assert.equal(state.assigned, undefined);
  const huy = await call({ type: "SELLER_DELETE_CANCEL" });
  assert.deepEqual([huy.ok, huy.stopping], [true, false]);
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending, null);
  assert.equal((await call({ type: "SELLER_DELETE_CONFIRM", planId: prep.summary.planId })).ok, false);
});

test("confirm đúng planId khi chưa ở trang Bản nháp: chuyển trang, lưu trạng thái, không POST, không tải lại", async () => {
  const { state, prepare, confirm } = setup({ drafts: range(45, 1000) });
  const prep = await prepare();
  const done = await confirm(prep);
  assert.equal(done.ok, true, done.text);
  assert.equal(done.navigating, true);
  assert.match(state.assigned, /\/portal\/product\/list\/unpublished\/draft/);
  assert.equal(state.posts.length, 0);
  assert.equal(state.reloads, 0);
  assert.equal(state.session.has("seller-sync-ui-delete-run"), true);
  const lai = await prepare();
  assert.equal(lai.ok, false);
  assert.match(lai.error, /Trang đang tải lại/);
});

test("Huỷ ngay sau Xác nhận (đang chờ khoá) chuyển thành Dừng: chưa bấm gì, không chuyển trang, không POST", async () => {
  let mo; const gates = { acquire: new Promise((r) => { mo = r; }) };
  const { state, call, prepare } = setup({ drafts: range(45, 1000), gates });
  const prep = await prepare();
  const confirming = call({ type: "SELLER_DELETE_CONFIRM", planId: prep.summary.planId });
  const cancel = await call({ type: "SELLER_DELETE_CANCEL" });
  assert.equal(cancel.stopping, true);
  assert.match(cancel.text, /Huỷ đã chuyển thành Dừng/);
  mo();
  const r = await confirming;
  assert.equal(r.stopped, true);
  assert.match(r.text, /chưa bấm gì/);
  assert.equal(state.posts.length, 0);
  assert.equal(state.assigned, undefined);
  assert.equal(state.reloads, 0);
});

test("Huỷ khi không có lượt xoá: bỏ kế hoạch, báo không xoá gì", async () => {
  const { state, call, prepare, confirm } = setup({ drafts: range(45, 1000) });
  const prep = await prepare();
  const cancel = await call({ type: "SELLER_DELETE_CANCEL" });
  assert.deepEqual([cancel.ok, cancel.stopping], [true, false]);
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending, null);
  assert.equal((await confirm(prep)).ok, false);
  assert.equal(state.posts.length, 0);
});

test("đang xoá thì Đồng bộ và lượt xoá thứ hai bị từ chối; confirm khi đang đồng bộ bị từ chối, kế hoạch còn để xác nhận sau", async () => {
  const { state, call, prepare, confirm } = setup({ drafts: range(45, 1000) });
  const prep = await prepare();
  const [del, sync, del2] = await Promise.all([confirm(prep), call({ type: "SELLER_SYNC_RUN" }), confirm(prep)]);
  assert.equal(del.ok, true, del.text);
  assert.equal(sync.ok, false);
  assert.match(sync.error, /đang đồng bộ \/ đang xoá/);
  assert.equal(del2.ok, false);
  assert.equal(state.posts.length, 0);

  const t = setup({ drafts: range(45, 1000) });
  const p2 = await t.prepare();
  const syncing = t.call({ type: "SELLER_SYNC_RUN" });
  const refused = await t.confirm(p2);
  assert.equal(refused.ok, false);
  assert.match(refused.error, /đang đồng bộ \/ đang xoá/);
  await syncing;
  const later = await t.confirm(p2);
  assert.equal(later.navigating, true, later.text);
  assert.equal(t.state.posts.length, 0);
});

test("Dừng khi không có lượt thì không làm gì; STATUS báo kế hoạch đang chờ (planId + chữ, không có số lượng)", async () => {
  const { state, call, prepare } = setup({ drafts: range(45, 1000) });
  const idle = await call({ type: "SELLER_DELETE_STOP" });
  assert.equal(idle.ok, false);
  assert.match(idle.text, /Không có lượt xoá nào đang chạy/);
  const st = await call({ type: "SELLER_DELETE_STATUS" });
  assert.deepEqual([st.running, st.stopping, st.pending], [false, false, null]);
  const prep = await prepare();
  const st2 = await call({ type: "SELLER_DELETE_STATUS" });
  assert.equal(st2.running, false);
  assert.equal(st2.pending.planId, prep.summary.planId);
  assert.match(st2.pending.text, /«Xóa»/);
  assert.equal(st2.pending.count, undefined);
  assert.equal((await call({ type: "SELLER_DELETE_CANCEL" })).ok, true);
  assert.equal(state.posts.length, 0);
});

test("kế hoạch quá hạn 3 phút: STATUS không trả pending", async () => {
  const clock = { now: 1_000_000_000_000 };
  const { call, prepare } = setup({ drafts: range(45, 1000), clock });
  const prep = await prepare();
  clock.now += 2.5 * 60 * 1000;
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending.planId, prep.summary.planId);
  clock.now += 60 * 1000;
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending, null);
});

test("kế hoạch quá hạn trên nút nổi: bấm Xác nhận bị từ chối, không POST, không chuyển trang", async () => {
  const clock = { now: 1_000_000_000_000 };
  const t = setup({ drafts: range(45, 1000), clock });
  await t.el(".del").click();
  assert.equal(t.el(".panel").hidden, false);
  assert.match(t.el(".sum").textContent, /«Xóa»/);
  clock.now += 3.5 * 60 * 1000;
  await t.el(".go").click();
  assert.equal(t.state.posts.length, 0);
  assert.equal(t.state.assigned, undefined);
  assert.match(t.el(".note").textContent, /quá hạn \(3 phút\)/);
});

test("nút nổi: bấm Xoá bản nháp hiện chữ xác nhận, nút Xác nhận, không có ô gõ số; bấm Xác nhận thì chuyển trang; Huỷ thì không", async () => {
  const t = setup({ drafts: range(45, 1000), live: [1003] });
  assert.equal(t.html().includes('class="typed"'), false);
  assert.match(t.html(), /<button class="danger go" type="button">Xác nhận<\/button>/);
  await t.el(".del").click();
  assert.equal(t.el(".panel").hidden, false);
  assert.match(t.el(".sum").textContent, /«Xóa»/);
  await t.el(".go").click();
  assert.match(t.state.assigned, /unpublished\/draft/);
  assert.equal(t.state.posts.length, 0);
  assert.equal(t.state.reloads, 0);
  assert.equal(t.el(".panel").hidden, true);

  const cancelled = setup({ drafts: range(45, 1000) });
  await cancelled.el(".del").click();
  await cancelled.el(".cancel").click();
  assert.equal(cancelled.state.assigned, undefined);
  assert.equal(cancelled.state.reloads, 0);
  assert.equal(cancelled.el(".panel").hidden, true);
});

test("tab khác đang giữ khoá: xác nhận bị từ chối, không chuyển trang, không POST", async () => {
  const lock = createLockManager(memoryStore());
  assert.equal((await lock.acquire({ owner: 2, kind: "sync" })).ok, true);
  const t = setup({ lock, tabId: 1, drafts: range(45, 1000) });
  const prep = await t.prepare();
  const r = await t.confirm(prep);
  assert.equal(r.ok, false);
  assert.match(r.error, /tab khác/);
  assert.equal(t.state.posts.length, 0);
  assert.equal(t.state.assigned, undefined);
});

test("vào trang không phải Bản nháp mà còn trạng thái lượt xoá: bỏ trạng thái, ghi thất bại, không bấm gì", async () => {
  const run = {
    v: 1, active: true, startedAt: Date.now(), updatedAt: Date.now(), round: 1, clicks: 1, removed: 3, lastIds: [], noProgress: 0,
    stopRequested: false, navigating: true, shopId: "5", before: null, lastNote: null, clicked: {}, log: [],
  };
  const t = setup({ sessionData: [["seller-sync-ui-delete-run", JSON.stringify(run)]] });
  assert.equal(t.state.session.has("seller-sync-ui-delete-run"), false);
  const res = JSON.parse(t.state.session.get("seller-sync-appdrive-delete-result"));
  assert.equal(res.ok, false);
  assert.match(res.text, /không còn ở trang Bản nháp/);
  assert.equal(t.state.posts.length, 0);
  assert.equal(t.state.reloads, 0);
});

test("prepare xoá không đọc danh sách nên không dính HTTP 429; prepare hiển thị vẫn chỉ hiện hộp xác nhận", async () => {
  const t = setup({ drafts: range(45, 1000), listStatus: () => 429 });
  const r = await t.preparePub();
  assert.equal(r.ok, true);
  assert.equal((await t.call({ type: "SELLER_PUBLISH_STATUS" })).pending.planId, r.summary.planId);
  const d = await t.prepare();
  assert.equal(d.ok, true, d.error);
  assert.match(d.summary.text, /«Xóa»/);
  assert.equal(t.state.posts.length, 0);
});

test("lượt xoá giao diện không hẹn location.reload (chỉ chuẩn bị / Huỷ / xác nhận đều không tải lại)", async () => {
  const { state, prepare, confirm, call } = setup({ drafts: range(45, 1000) });
  const prep = await prepare();
  assert.equal(state.reloads, 0);
  await call({ type: "SELLER_DELETE_CANCEL" });
  assert.equal(state.reloads, 0);
  const p2 = await prepare();
  const done = await confirm(p2);
  assert.equal(done.navigating, true);
  assert.equal(state.reloads, 0);
  assert.equal(state.session.has("shopeeSellerSyncLastResult"), false);
});


test("2c: sau tải lại hiện lại kết quả đã lưu (≤ 2 phút) kèm '(đã tải lại trang)' rồi xoá; quá hạn / sai dạng thì bỏ; KHÔNG tự chạy thao tác nào", async () => {
  const KEY = "shopeeSellerSyncLastResult";
  const pack = (text, ageMs) => JSON.stringify({ text, op: "sync", at: Date.now() - ageMs });
  // setup() chạy content.js ngay lúc dựng (= vừa tải lại trang) nên sessionStorage phải có sẵn qua sessionData:
  const shown = setup({ drafts: range(5, 1000), sessionData: [[KEY, pack("✓ Đã đồng bộ shop7", 3000)]] });
  assert.equal(shown.el(".note").textContent, "✓ Đã đồng bộ shop7\n(đã tải lại trang)");
  assert.equal(shown.state.session.has(KEY), false);                                // hiện xong thì xoá
  assert.equal(shown.state.reloads, 0);
  assert.equal(shown.state.posts.length, 0);                                        // vào trang KHÔNG tự chạy gì: không POST, không đồng bộ, không khoá
  assert.equal(shown.state.sent.includes("SELLER_SYNC_PUSH"), false);
  assert.equal(shown.state.sent.includes("SELLER_LOCK_ACQUIRE"), false);
  for (const [name, raw] of [["quá 2 phút", pack("cũ", 121_000)], ["không phải JSON", "rác"], ["thiếu text", JSON.stringify({ at: Date.now() })]]) {
    const s = setup({ drafts: range(5, 1000), sessionData: [[KEY, raw]] });
    assert.equal(s.el(".note").textContent, "", name);
    assert.equal(s.state.session.has(KEY), false, name);                            // bỏ nhưng vẫn xoá
  }
});
