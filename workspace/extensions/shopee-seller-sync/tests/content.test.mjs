// content.js chạy NGUYÊN trong vm với DOM / chrome / fetch giả: nút nổi dựng được và bấm được (panel xác nhận, Huỷ, Dừng), luồng xoá bản nháp (prepare →
// gõ sai → gõ đúng, kèm planId → xoá → đọc lại → tự đồng bộ lên Hub), luồng hiển thị bản nháp (prepare → Xác nhận kèm planId → đăng theo lô → đọc lại →
// đồng bộ Hub), cờ `busy` trong tab + khoá chung giữa các tab (lock.js thật), Huỷ ngay sau Xoá, kế hoạch quá hạn, shop đổi giữa lượt.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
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
    setTimeout: (f, ms) => { if (ms >= 2_500) return realSetTimeout(f, ms); f(); return 0; }, clearTimeout: (h) => realClearTimeout(h),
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
    location: reloadable === false ? {} : { reload: () => { state.reloads++; state.events.push("reload"); } },
    chrome: {
      runtime: {
        sendMessage: async (msg) => {
          state.sent.push(msg.type);
          switch (msg.type) {
            case "SELLER_SYNC_COOKIES": return { cds: "cds-abc", shopUserId: "5" };
            case "SELLER_SYNC_PUSH": if (gates.push) await gates.push; return { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_LOCK_ACQUIRE": return lock.acquire({ owner: tabId, kind: msg.kind });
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
  const confirm = (prep, typed) => call({ type: "SELLER_DELETE_CONFIRM", typed, planId: prep.summary.planId });
  const preparePub = () => call({ type: "SELLER_PUBLISH_PREPARE" });
  const confirmPub = (prep) => call({ type: "SELLER_PUBLISH_CONFIRM", planId: prep.summary.planId });
  return { state, call, prepare, confirm, preparePub, confirmPub, el: dom.el, lock };
};

const pushes = (state) => state.sent.filter((t) => t === "SELLER_SYNC_PUSH").length;

test("luồng xoá: prepare → gõ sai không xoá → gõ đúng (kèm planId) xoá theo lô 20 → đọc lại → tự đồng bộ lên Hub; chỉ POST tới API xoá, kèm cookie + header trang", async () => {
  const { state, call, prepare, confirm } = setup({ drafts: range(45, 1000), live: range(10, 900000), reloadable: false });   // không tải lại: test còn thao tác tiếp trên cùng trang

  const prep = await prepare();
  assert.equal(prep.ok, true, prep.error);
  assert.deepEqual([prep.summary.count, prep.summary.shopId, prep.summary.shopName, prep.summary.preview.length], [45, 7, "shop7", 5]);
  assert.match(prep.summary.planId, /^p\d+-/);
  assert.equal(state.posts.length, 0);

  const wrong = await confirm(prep, "44");
  assert.equal(wrong.ok, false);
  assert.equal(wrong.typedMismatch, true);
  assert.match(wrong.text, /của shop shop7 \(shop_id 7\)/);                       // câu báo gõ sai kèm tên shop
  assert.equal(state.posts.length, 0);

  const done = await confirm(prep, "45");
  assert.equal(done.ok, true, done.text);
  assert.match(done.text, /Đã xoá 45\/45 bản nháp.*còn 0 bản nháp/);
  assert.deepEqual(state.posts.map((p) => p.body.unpublished_ids.length), [20, 20, 5]);
  assert.ok(state.posts.every((p) => p.path === "/api/tool/mass_product/delete_product/" && p.credentials === "include"));
  assert.equal(state.posts[0].headers["sc-fe-ver"], "1.2.3");
  assert.equal(state.posts[0].headers["content-type"], "application/json;charset=UTF-8");
  assert.ok(state.posts.flatMap((p) => p.body.unpublished_ids).every((id) => id >= 1000 && id < 1045));
  assert.ok(state.sent.includes("SELLER_SYNC_PUSH"));
  assert.match(done.text, /Đã đồng bộ/);

  const again = await confirm(prep, "45");
  assert.equal(again.ok, false);
  assert.match(again.error, /quá hạn \(3 phút\) hoặc chưa có/);
  assert.equal(state.posts.length, 3);
  void call;
});

test("N = 0: báo không có gì để xoá, không có kế hoạch; xác nhận cũng không xoá", async () => {
  const { state, call, prepare } = setup({ drafts: [], live: [1, 2] });
  const prep = await prepare();
  assert.deepEqual([prep.ok, prep.empty], [true, true]);
  assert.match(prep.text, /không có bản nháp nào/);
  const c = await call({ type: "SELLER_DELETE_CONFIRM", typed: "0", planId: "p1-x" });
  assert.equal(c.ok, false);
  assert.equal(state.posts.length, 0);
});

test("planId: xác nhận phải gắn với ĐÚNG kế hoạch hiện tại — planId của shop A khi pending là shop B, thiếu planId, planId lạ → bị từ chối, không xoá", async () => {
  const { state, call, prepare, confirm } = setup({ drafts: range(45, 1000) });
  const planA = await prepare();                                                  // shop 7
  state.shopId = 8;
  const planB = await prepare();                                                  // shop 8: pending thay bằng kế hoạch B
  assert.notEqual(planA.summary.planId, planB.summary.planId);

  for (const bad of [planA.summary.planId, undefined, "", "p999-x", 12]) {
    const r = await call({ type: "SELLER_DELETE_CONFIRM", typed: "45", planId: bad });
    assert.equal(r.ok, false, String(bad));
    assert.equal(r.stalePlan, true, String(bad));
    assert.match(r.error, /shop shop8, shop_id 8, 45 bản nháp\)/);
  }
  assert.equal(state.posts.length, 0);
  const good = await confirm(planB, "45");
  assert.equal(good.ok, true, good.text);
  assert.equal(state.posts.length, 3);
});

test("Huỷ ngay sau khi bấm Xoá (CONFIRM không await rồi CANCEL) → chuyển thành Dừng: không POST nào, báo đã dừng — KHÔNG báo 'không xoá gì' trong khi vẫn xoá", async () => {
  const { state, call, prepare } = setup({ drafts: range(45, 1000) });
  const prep = await prepare();
  const confirming = call({ type: "SELLER_DELETE_CONFIRM", typed: "45", planId: prep.summary.planId });   // KHÔNG await
  const cancel = await call({ type: "SELLER_DELETE_CANCEL" });
  assert.equal(cancel.ok, true);
  assert.equal(cancel.stopping, true);
  assert.match(cancel.text, /Huỷ đã chuyển thành Dừng xoá/);
  const r = await confirming;
  assert.equal(state.posts.length, 0);
  assert.equal(r.stopped, true);
  assert.match(r.text, /Đã dừng: chưa gửi lô nào — không xoá gì/);
  assert.equal(state.drafts.length, 45);
});

test("Huỷ khi không có lượt xoá: bỏ kế hoạch, báo không xoá gì; prepare đang đọc dở mà bị huỷ thì bỏ kết quả", async () => {
  const { state, call, prepare, confirm } = setup({ drafts: range(45, 1000) });
  const prep = await prepare();
  const cancel = await call({ type: "SELLER_DELETE_CANCEL" });
  assert.deepEqual([cancel.ok, cancel.stopping], [true, false]);
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending, null);
  assert.equal((await confirm(prep, "45")).ok, false);

  const reading = call({ type: "SELLER_DELETE_PREPARE" });                          // đang đọc dở
  await call({ type: "SELLER_DELETE_CANCEL" });
  const r = await reading;
  assert.deepEqual([r.ok, r.cancelled], [false, true]);
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending, null);
  assert.equal(state.posts.length, 0);
});

test("đồng bộ và xoá khoá lẫn nhau (một cờ busy): đang xoá thì Đồng bộ + xoá thứ hai bị từ chối", async () => {
  const { state, call, prepare, confirm } = setup({ drafts: range(45, 1000) });
  const prep = await prepare();
  assert.equal(prep.ok, true);
  const [del, sync, del2] = await Promise.all([confirm(prep, "45"), call({ type: "SELLER_SYNC_RUN" }), confirm(prep, "45")]);
  assert.equal(del.ok, true, del.text);
  assert.equal(sync.ok, false);
  assert.match(sync.error, /đang đồng bộ \/ đang xoá/);
  assert.equal(del2.ok, false);
  assert.equal(state.posts.length, 3);
});

test("confirmDelete khi đang đồng bộ (busy) bị từ chối, không POST gì; kế hoạch giữ nguyên để xoá sau", async () => {
  const { state, call, prepare, confirm } = setup({ drafts: range(45, 1000) });
  const prep = await prepare();
  const syncing = call({ type: "SELLER_SYNC_RUN" });                              // đặt busy ngay (đồng bộ)
  const refused = await confirm(prep, "45");
  assert.equal(refused.ok, false);
  assert.match(refused.error, /đang đồng bộ \/ đang xoá/);
  assert.equal(state.posts.length, 0);
  await syncing;
  const later = await confirm(prep, "45");
  assert.equal(later.ok, true, later.text);
  assert.equal(state.posts.length, 3);
});

test("Dừng xoá qua tin nhắn: không có lượt nào chạy thì không làm gì; STATUS báo đang chạy hay không", async () => {
  const { state, call, prepare } = setup({ drafts: range(45, 1000) });
  const idle = await call({ type: "SELLER_DELETE_STOP" });
  assert.equal(idle.ok, false);
  assert.match(idle.text, /Không có lượt xoá nào đang chạy/);
  const st = await call({ type: "SELLER_DELETE_STATUS" });
  assert.deepEqual([st.running, st.stopping, st.pending], [false, false, null]);
  await prepare();
  const st2 = await call({ type: "SELLER_DELETE_STATUS" });
  assert.deepEqual([st2.running, st2.pending.count, st2.pending.unreadable, st2.pending.excludedLive], [false, 45, 0, 0]);
  assert.equal((await call({ type: "SELLER_DELETE_CANCEL" })).ok, true);
  assert.equal(state.posts.length, 0);
});

test("dừng giữa chừng: vẫn tự đồng bộ lên Hub ở tầng content; id đã gửi xoá mà vẫn còn được IN ra (10 id đầu + 'và N id khác') và log đủ danh sách", async () => {
  let call;
  const t = setup({ drafts: range(130, 1000), stubborn: new Set(range(13, 1000)), onPost: (n) => { if (n === 1) call({ type: "SELLER_DELETE_STOP" }); } });
  call = t.call;
  const { state } = t;
  const prep = await t.prepare();
  assert.equal(prep.ok, true);
  const pushes0 = pushes(state);

  const r = await t.confirm(prep, "130");

  assert.equal(state.posts.length, 1);
  assert.equal(r.stopped, true);
  assert.match(r.text, /Đã dừng: đã xoá 7, còn 123 bản nháp \(gửi 1\/7 lô\)/);
  assert.match(r.text, /id đã gửi xoá mà vẫn còn: 1000, 1001, 1002, 1003, 1004, 1005, 1006, 1007, 1008, 1009 và 3 id khác/);
  assert.ok(state.logs.some((l) => l.includes("id đã gửi xoá mà vẫn còn (đủ danh sách):") && l.includes("1012")));
  assert.equal(pushes(state), pushes0 + 1);                                       // đã đồng bộ Hub sau khi dừng
  assert.match(r.text, /Đã đồng bộ/);
});

test("lô lỗi / chưa xác nhận vẫn đọc lại rồi đồng bộ Hub: POST đã đi (Shopee thực ra đã xoá lô 1) → báo 'thực tế đã mất 20, còn 25'", async () => {
  const { state, prepare, confirm } = setup({ drafts: range(45, 1000), postResponse: (n) => (n === 1 ? {} : null) });
  const prep = await prepare();
  const pushes0 = pushes(state);
  const r = await confirm(prep, "45");
  assert.equal(r.ok, false);
  assert.equal(state.posts.length, 1);
  assert.match(r.text, /Dừng do lỗi lô 1\/3 \(chưa xác nhận.*thực tế đã mất 20, còn 25 bản nháp/);
  assert.equal(pushes(state), pushes0 + 1);
});

test("shop đổi GIỮA LƯỢT: dừng, báo 'shop đã đổi giữa lượt — dừng', KHÔNG đồng bộ shop mới lên Hub", async () => {
  const { state, prepare, confirm } = setup({ drafts: range(45, 1000), onPost: (n, st) => { if (n === 1) st.shopId = 8; } });
  const prep = await prepare();
  const pushes0 = pushes(state);
  const r = await confirm(prep, "45");
  assert.equal(r.ok, false);
  assert.equal(state.posts.length, 1);                                            // lô 2 không gửi
  assert.match(r.text, /shop đã đổi giữa lượt — dừng/);
  assert.equal(pushes(state), pushes0);                                           // không đồng bộ dữ liệu shop khác
});

test("kế hoạch quá hạn 3 phút: STATUS không trả; confirm (kể cả từ nút nổi khi popup đã đóng) từ chối và HIỆN lý do trên nút nổi", async () => {
  const clock = { now: 1_000_000_000_000 };
  const { state, call, prepare, el } = setup({ drafts: range(45, 1000), clock });
  const prep = await prepare();
  assert.equal(prep.ok, true);
  assert.equal(prep.summary.unreadable, 0);
  clock.now += 2.5 * 60 * 1000;
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending.count, 45);
  clock.now += 1 * 60 * 1000;                                                     // tổng 3,5 phút
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending, null);

  // Nút nổi: panel còn hiển thị kế hoạch cũ → bấm Xoá thì bị từ chối rõ ràng.
  const t = setup({ drafts: range(45, 1000), clock });
  await t.el(".del").click();                                                     // panel hiện kế hoạch (popup chưa từng mở)
  assert.equal(t.el(".panel").hidden, false);
  clock.now += 3.5 * 60 * 1000;
  t.el(".typed").value = "45";
  await t.el(".go").click();
  assert.equal(t.state.posts.length, 0);
  assert.match(t.el(".note").textContent, /quá hạn \(3 phút\)/);
  void state; void el;
});

test("nút nổi: bấm Xoá tất cả bản nháp → panel hiện shop / số lượng; gõ sai thì báo kèm tên shop, panel còn; gõ đúng thì xoá; ĐANG XOÁ panel bị ẩn, nút Huỷ khoá, nút Dừng hiện", async () => {
  let observed = null;
  const t = setup({ drafts: range(45, 1000), live: [1003], onPost: (n) => { if (n === 1) observed = { panelHidden: t.el(".panel").hidden, cancelDisabled: t.el(".cancel").disabled, stopHidden: t.el(".stop").hidden }; } });
  await t.el(".del").click();
  assert.equal(t.el(".panel").hidden, false);
  assert.match(t.el(".sum").textContent, /Xoá 44 bản nháp của shop7 \(shop_id 7\)/);
  assert.match(t.el(".sum").textContent, /1 bản nháp trùng id SP đang hoạt động — đã LOẠI khỏi kế hoạch/);

  t.el(".typed").value = "45";                                                     // sai: kế hoạch là 44 (45 trừ 1 trùng live)
  await t.el(".go").click();
  assert.equal(t.state.posts.length, 0);
  assert.match(t.el(".note").textContent, /không khớp số bản nháp \(44\) của shop shop7/);
  assert.equal(t.el(".panel").hidden, false);

  t.el(".typed").value = "44";
  await t.el(".go").click();
  assert.equal(t.state.posts.length, 3);
  assert.deepEqual(observed, { panelHidden: true, cancelDisabled: true, stopHidden: false });   // trong lúc xoá
  assert.equal(t.el(".panel").hidden, true);                                       // xong: ẩn
  assert.equal(t.el(".stop").hidden, true);
  assert.equal(t.state.drafts.includes(1003), true);                               // bản nháp trùng live không bị xoá
});

test("nút nổi đồng bộ theo kế hoạch hiện tại: popup đọc lại shop khác → panel đổi theo; xác nhận từ panel dùng đúng planId đang hiện", async () => {
  const t = setup({ drafts: range(45, 1000) });
  await t.el(".del").click();                                                      // kế hoạch shop 7 trên panel
  assert.match(t.el(".sum").textContent, /shop_id 7/);
  t.state.shopId = 8;
  const planB = await t.prepare();                                                 // (popup) đọc lại ở shop 8
  assert.equal(planB.ok, true);
  assert.match(t.el(".sum").textContent, /shop_id 8/);                             // panel đã đổi theo kế hoạch mới
  t.el(".typed").value = "45";
  await t.el(".go").click();
  assert.equal(t.state.posts.length, 3);
});

test("khoá chung giữa các tab: tab 2 bấm Đồng bộ / Xoá khi tab 1 đang chạy → 'đang chạy ở tab khác'; tab 1 xong thì tab 2 chạy được", async () => {
  const lock = createLockManager(memoryStore());
  let release;
  const gate = new Promise((r) => { release = r; });
  const tab1 = setup({ drafts: range(45, 1000), lock, tabId: 1, gates: { push: gate } });
  const tab2 = setup({ drafts: range(45, 1000), lock, tabId: 2 });
  const prep2 = await tab2.prepare();

  const syncing = tab1.call({ type: "SELLER_SYNC_RUN" });                          // tab 1 giữ khoá, kẹt ở bước gửi Hub
  await new Promise((r) => setTimeout(r, 0));
  assert.ok((await lock.status())?.kind === "sync");
  const del = await tab2.confirm(prep2, "45");
  assert.equal(del.ok, false);
  assert.match(del.error, /đang chạy ở tab khác \(đồng bộ/);
  assert.equal(tab2.state.posts.length, 0);
  const sync2 = await tab2.call({ type: "SELLER_SYNC_RUN" });
  assert.equal(sync2.ok, false);
  assert.match(sync2.error, /đang chạy ở tab khác/);

  release();
  assert.equal((await syncing).ok, true);
  assert.equal(await lock.status(), null);                                         // tab 1 nhả khoá
  const later = await tab2.confirm(prep2, "45");
  assert.equal(later.ok, true, later.text);
  assert.equal(tab2.state.posts.length, 3);
  assert.equal(await lock.status(), null);
});

test("mất khoá chung giữa chừng (heartbeat bị từ chối: khoá đã hết hạn / bị thay) → lượt xoá tự DỪNG, không gửi lô sau", async () => {
  const lock = createLockManager(memoryStore());
  const t = setup({
    drafts: range(130, 1000), lock, tabId: 1,
    onPost: async (n) => {
      if (n !== 1) return;
      await lock.releaseOwner(1);                                                  // khoá bị mất (như hết hạn)
      await t.state.intervals[0]();                                                // tới nhịp heartbeat: bị từ chối → dừng
      await new Promise((r) => setTimeout(r, 0));
    },
  });
  const prep = await t.prepare();
  const r = await t.confirm(prep, "130");
  assert.equal(t.state.posts.length, 1);                                           // chỉ lô 1 (đang bay); lô 2..7 không gửi
  assert.equal(r.stopped, true);
  assert.ok(t.state.logs.some((l) => l.includes("mất khoá chung")));
});

test("khoá chung: tab 1 đang XOÁ thì tab 2 Đồng bộ bị từ chối ('xoá bản nháp'); heartbeat gửi token; nhả khoá khi xong", async () => {
  const lock = createLockManager(memoryStore());
  let release;
  const gate = new Promise((r) => { release = r; });
  const tab1 = setup({ drafts: range(45, 1000), lock, tabId: 1, gates: { post: gate } });
  const tab2 = setup({ drafts: [], lock, tabId: 2 });
  const prep1 = await tab1.prepare();
  const deleting = tab1.confirm(prep1, "45");
  await new Promise((r) => setTimeout(r, 0));
  assert.equal((await lock.status())?.kind, "delete");
  const refused = await tab2.call({ type: "SELLER_SYNC_RUN" });
  assert.equal(refused.ok, false);
  assert.match(refused.error, /đang chạy ở tab khác \(xoá bản nháp/);
  assert.ok(tab1.state.intervals.length >= 1);
  await tab1.state.intervals[0]();                                                 // tới nhịp heartbeat
  await new Promise((r) => setTimeout(r, 0));
  assert.equal(tab1.state.heartbeats, 1);
  release();
  assert.equal((await deleting).ok, true);
  assert.equal(await lock.status(), null);
});

// ══ Hiển thị tất cả bản nháp ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

const tick = () => new Promise((r) => setTimeout(r, 0));
const mixed = (id) => (id % 3 === 0 ? 15 : 31);          // 1002, 1005, … 1044 (15 id) bit 16 tắt; còn lại đăng được (30 id)

test("luồng hiển thị: prepare (30 đăng được / 15 bỏ qua) → Xác nhận kèm planId → POST publish_product lô 20/10, body {unpublished_ids, unlisted:false} → đọc lại → tự đồng bộ Hub", async () => {
  const { state, call, preparePub, confirmPub } = setup({ drafts: range(45, 1000), live: range(10, 900000), flagOf: mixed, reloadable: false });
  const prep = await preparePub();
  assert.equal(prep.ok, true, prep.error);
  assert.equal(prep.empty, false);
  const s = prep.summary;
  assert.deepEqual([s.count, s.skippedCount, s.shopId, s.shopName, s.noFlag], [30, 15, 7, "shop7", 0]);
  assert.deepEqual([...s.skippedPreview], ["D1002", "D1005", "D1008", "D1011", "D1014"]);
  assert.match(s.text, /Sẽ hiển thị 30 SP của shop7 \(shop_id 7\); bỏ qua 15 SP chưa đủ điều kiện \(link Hiển thị mờ\)\./);
  assert.match(s.text, /SKU bỏ qua: D1002, D1005, D1008, D1011, D1014 và 10 SP khác/);
  assert.match(s.planId, /^p\d+-/);
  assert.equal(state.posts.length, 0);                                           // chưa đăng gì
  assert.equal((await call({ type: "SELLER_PUBLISH_STATUS" })).pending.count, 30);
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending, null);   // kế hoạch hiển thị không lọt sang trạng thái xoá

  const pushes0 = pushes(state);
  const done = await confirmPub(prep);
  assert.equal(done.ok, true, done.text);
  assert.match(done.text, /^✓ Đã hiển thị 30\/30 SP của shop7 \(shop_id 7\); còn 15 bản nháp\./);
  assert.deepEqual(state.posts.map((p) => p.body.unpublished_ids.length), [20, 10]);
  assert.ok(state.posts.every((p) => p.path === "/api/tool/mass_product/publish_product/" && p.credentials === "include"));
  assert.ok(state.posts.every((p) => JSON.stringify(Object.keys(p.body)) === '["unpublished_ids","unlisted"]' && p.body.unlisted === false));
  assert.ok(state.posts.every((p) => p.world === "page"));                         // POST đi qua cầu nối, từ main world của trang
  assert.equal(state.blocked, 0);                                                  // không có POST nào từ isolated world (sẽ bị 403)
  assert.equal(state.posts[0].headers["Content-Type"], "application/json;charset=UTF-8");
  assert.ok(state.posts.flatMap((p) => p.body.unpublished_ids).every((id) => id % 3 !== 0));      // KHÔNG gửi bản nháp bit 16 tắt
  assert.ok(state.logs.some((l) => l.includes("publish_product lô 1 response (HTTP 200): ")));
  assert.equal(pushes(state), pushes0 + 1);                                       // đồng bộ lên Hub sau khi xong
  assert.match(done.text, /Đã đồng bộ/);
  assert.equal(state.drafts.length, 15);

  const again = await confirmPub(prep);                                           // dùng lại kế hoạch cũ
  assert.equal(again.ok, false);
  assert.match(again.error, /kế hoạch hiển thị đã quá hạn \(3 phút\) hoặc chưa có/);
  assert.equal(state.posts.length, 2);
});

test("hiển thị: không có SP nào đăng được → empty, báo SKU bỏ qua, không có kế hoạch; Xác nhận cũng không đăng", async () => {
  const { state, call, preparePub } = setup({ drafts: range(12, 1000), flagOf: () => 15 });
  const prep = await preparePub();
  assert.deepEqual([prep.ok, prep.empty], [true, true]);
  assert.match(prep.text, /không có bản nháp nào đủ điều kiện để hiển thị; 12 SP bị bỏ qua \(link Hiển thị mờ\)\. SKU bỏ qua: D1000, D1001, D1002, D1003, D1004 và 7 SP khác/);
  assert.equal((await call({ type: "SELLER_PUBLISH_STATUS" })).pending, null);
  const c = await call({ type: "SELLER_PUBLISH_CONFIRM", planId: "p1-x" });
  assert.equal(c.ok, false);
  assert.equal(state.posts.length, 0);
});

test("hiển thị: planId của kế hoạch cũ (shop A) khi pending là shop B / thiếu / lạ → bị từ chối, không đăng; kế hoạch hiện tại thì chạy", async () => {
  const { state, call, preparePub, confirmPub } = setup({ drafts: range(45, 1000) });
  const planA = await preparePub();
  state.shopId = 8;
  const planB = await preparePub();
  assert.notEqual(planA.summary.planId, planB.summary.planId);
  for (const bad of [planA.summary.planId, undefined, "", "p999-x", 12]) {
    const r = await call({ type: "SELLER_PUBLISH_CONFIRM", planId: bad });
    assert.equal(r.ok, false, String(bad));
    assert.equal(r.stalePlan, true, String(bad));
    assert.match(r.error, /shop shop8, shop_id 8, 45 SP sẽ hiển thị\)/);
  }
  assert.equal(state.posts.length, 0);
  const good = await confirmPub(planB);
  assert.equal(good.ok, true, good.text);
  assert.equal(state.posts.length, 3);
});

test("hiển thị và xoá giữ MỘT kế hoạch: đọc kế hoạch này thì kế hoạch kia bỏ; xác nhận nhầm loại bị từ chối, không POST; Huỷ của việc này không xoá kế hoạch việc kia", async () => {
  const { state, call, prepare, preparePub, confirm, confirmPub } = setup({ drafts: range(45, 1000) });
  const del = await prepare();
  const pub = await preparePub();                                                  // thay kế hoạch xoá
  const refusedDel = await confirm(del, "45");
  assert.equal(refusedDel.ok, false);
  assert.match(refusedDel.error, /kế hoạch xoá đã quá hạn \(3 phút\) hoặc chưa có/);
  assert.equal((await call({ type: "SELLER_DELETE_STATUS" })).pending, null);
  assert.equal((await call({ type: "SELLER_PUBLISH_STATUS" })).pending.count, 45);
  assert.equal(state.posts.length, 0);
  const del2 = await prepare();                                                    // thay kế hoạch hiển thị
  const refusedPub = await confirmPub(pub);
  assert.equal(refusedPub.ok, false);
  assert.match(refusedPub.error, /kế hoạch hiển thị đã quá hạn \(3 phút\) hoặc chưa có/);
  assert.equal(state.posts.length, 0);
  assert.equal(del2.ok, true);
  const pub2 = await preparePub();
  assert.equal(pub2.ok, true);
  assert.equal((await call({ type: "SELLER_DELETE_CANCEL" })).ok, true);           // Huỷ xoá không đụng kế hoạch hiển thị
  assert.equal((await call({ type: "SELLER_PUBLISH_STATUS" })).pending.planId, pub2.summary.planId);
  const del3 = await prepare();
  assert.equal((await confirm(del3, "45")).ok, true);                              // kế hoạch xoá hiện tại vẫn xoá được
});

test("đang xoá thì không hiển thị / đồng bộ; đang hiển thị thì không xoá / đồng bộ / hiển thị lần hai (một cờ busy trong tab)", async () => {
  const BUSY = /đang đồng bộ \/ đang xoá \/ đang hiển thị/;
  let release;
  const gate = new Promise((r) => { release = r; });
  const del = setup({ drafts: range(45, 1000), gates: { post: gate } });
  const prepD = await del.prepare();
  const deleting = del.confirm(prepD, "45");
  await tick();
  const pubRefused = await del.preparePub();
  assert.equal(pubRefused.ok, false);
  assert.match(pubRefused.error, BUSY);
  assert.match((await del.call({ type: "SELLER_PUBLISH_CONFIRM", planId: "p1-x" })).error, BUSY);
  assert.equal((await del.call({ type: "SELLER_SYNC_RUN" })).ok, false);
  release();
  assert.equal((await deleting).ok, true);

  let release2;
  const gate2 = new Promise((r) => { release2 = r; });
  const pub = setup({ drafts: range(45, 1000), gates: { post: gate2 } });
  const prepP = await pub.preparePub();
  const publishing = pub.confirmPub(prepP);
  await tick();
  assert.equal((await pub.call({ type: "SELLER_PUBLISH_STATUS" })).running, true);
  const delRefused = await pub.prepare();
  assert.equal(delRefused.ok, false);
  assert.match(delRefused.error, BUSY);
  assert.match((await pub.call({ type: "SELLER_DELETE_CONFIRM", typed: "45", planId: "p1-x" })).error, BUSY);
  const syncRefused = await pub.call({ type: "SELLER_SYNC_RUN" });
  assert.equal(syncRefused.ok, false);
  assert.match(syncRefused.error, BUSY);
  assert.equal((await pub.preparePub()).ok, false);
  release2();
  assert.equal((await publishing).ok, true);
  assert.equal(pub.state.posts.length, 3);
  assert.equal((await pub.call({ type: "SELLER_PUBLISH_STATUS" })).running, false);
});

test("khoá chung giữa các tab: tab 1 đang HIỂN THỊ → tab 2 Đồng bộ / Xoá / Hiển thị bị từ chối với đúng tên việc 'hiển thị bản nháp'; tab 1 xong thì tab 2 chạy được", async () => {
  const lock = createLockManager(memoryStore());
  let release;
  const gate = new Promise((r) => { release = r; });
  const tab1 = setup({ drafts: range(45, 1000), lock, tabId: 1, gates: { post: gate } });
  const tab2 = setup({ drafts: range(45, 1000), lock, tabId: 2 });
  const prep1 = await tab1.preparePub();
  const prepD2 = await tab2.prepare();
  const publishing = tab1.confirmPub(prep1);
  await tick();
  assert.equal((await lock.status())?.kind, "publish");
  const sync2 = await tab2.call({ type: "SELLER_SYNC_RUN" });
  assert.equal(sync2.ok, false);
  assert.match(sync2.error, /đang chạy ở tab khác \(hiển thị bản nháp, \d+ giây trước\)/);
  const del2 = await tab2.confirm(prepD2, "45");
  assert.equal(del2.ok, false);
  assert.match(del2.error, /đang chạy ở tab khác \(hiển thị bản nháp/);
  const pub2 = await tab2.preparePub();                                            // đọc kế hoạch ở tab 2 (chỉ đọc, không cần khoá)
  const pubRefused = await tab2.confirmPub(pub2);
  assert.equal(pubRefused.ok, false);
  assert.match(pubRefused.error, /đang chạy ở tab khác \(hiển thị bản nháp/);
  assert.equal(tab2.state.posts.length, 0);

  release();
  assert.equal((await publishing).ok, true);
  assert.equal(await lock.status(), null);                                         // tab 1 nhả khoá
  const later = await tab2.confirmPub(pub2);
  assert.equal(later.ok, true, later.text);
  assert.equal(await lock.status(), null);
});

test("khoá chung: tab 1 đang XOÁ → tab 2 Hiển thị bị từ chối ('xoá bản nháp'); đang ĐỒNG BỘ → ('đồng bộ'); heartbeat của lượt hiển thị gửi token", async () => {
  const lock = createLockManager(memoryStore());
  let release;
  const gate = new Promise((r) => { release = r; });
  const tab1 = setup({ drafts: range(45, 1000), lock, tabId: 1, gates: { post: gate } });
  const tab2 = setup({ drafts: range(45, 1000), lock, tabId: 2 });
  const prepD = await tab1.prepare();
  const pub2 = await tab2.preparePub();
  const deleting = tab1.confirm(prepD, "45");
  await tick();
  const r1 = await tab2.confirmPub(pub2);
  assert.equal(r1.ok, false);
  assert.match(r1.error, /đang chạy ở tab khác \(xoá bản nháp/);
  release();
  await deleting;

  let release2;
  const gate2 = new Promise((r) => { release2 = r; });
  const tab3 = setup({ drafts: range(45, 1000), lock, tabId: 3, gates: { push: gate2 } });
  const syncing = tab3.call({ type: "SELLER_SYNC_RUN" });
  await tick();
  const r2 = await tab2.confirmPub(pub2);
  assert.match(r2.error, /đang chạy ở tab khác \(đồng bộ/);
  release2();
  await syncing;

  let release3;
  const gate3 = new Promise((r) => { release3 = r; });
  const tab4 = setup({ drafts: range(45, 1000), lock, tabId: 4, gates: { post: gate3 } });
  const prep4 = await tab4.preparePub();
  const publishing = tab4.confirmPub(prep4);
  await tick();
  await tab4.state.intervals[0]();                                                 // tới nhịp heartbeat
  await tick();
  assert.equal(tab4.state.heartbeats, 1);
  release3();
  assert.equal((await publishing).ok, true);
  assert.equal(await lock.status(), null);
});

test("mất khoá chung giữa chừng (heartbeat bị từ chối) → lượt hiển thị tự DỪNG, không gửi lô sau", async () => {
  const lock = createLockManager(memoryStore());
  const t = setup({
    drafts: range(130, 1000), lock, tabId: 1,
    onPost: async (n) => {
      if (n !== 1) return;
      await lock.releaseOwner(1);
      await t.state.intervals[0]();
      await tick();
    },
  });
  const prep = await t.preparePub();
  const r = await t.confirmPub(prep);
  assert.equal(t.state.posts.length, 1);
  assert.equal(r.stopped, true);
  assert.ok(t.state.logs.some((l) => l.includes("mất khoá chung")));
});

test("Dừng hiển thị qua tin nhắn: không có lượt nào thì không làm gì; dừng giữa chừng → 'Đã dừng: đã hiển thị 20/45 …', vẫn đọc lại và đồng bộ Hub", async () => {
  let call;
  const t = setup({ drafts: range(45, 1000), onPost: (n) => { if (n === 1) call({ type: "SELLER_PUBLISH_STOP" }); } });
  call = t.call;
  const idle = await call({ type: "SELLER_PUBLISH_STOP" });
  assert.equal(idle.ok, false);
  assert.match(idle.text, /Không có lượt hiển thị nào đang chạy/);
  const prep = await t.preparePub();
  const pushes0 = pushes(t.state);
  const r = await t.confirmPub(prep);
  assert.equal(t.state.posts.length, 1);
  assert.equal(r.stopped, true);
  assert.match(r.text, /^Đã dừng: đã hiển thị 20\/45 SP, còn 25 bản nháp \(gửi 1\/3 lô\)\./);
  assert.equal(pushes(t.state), pushes0 + 1);
  assert.match(r.text, /Đã đồng bộ/);
});

test("Huỷ ngay sau khi bấm Xác nhận hiển thị (không await) → chuyển thành Dừng: không POST nào, báo đã dừng", async () => {
  const { state, call, preparePub } = setup({ drafts: range(45, 1000) });
  const prep = await preparePub();
  const confirming = call({ type: "SELLER_PUBLISH_CONFIRM", planId: prep.summary.planId });   // KHÔNG await
  const cancel = await call({ type: "SELLER_PUBLISH_CANCEL" });
  assert.equal(cancel.ok, true);
  assert.equal(cancel.stopping, true);
  assert.match(cancel.text, /Huỷ đã chuyển thành Dừng hiển thị/);
  const r = await confirming;
  assert.equal(state.posts.length, 0);
  assert.equal(r.stopped, true);
  assert.match(r.text, /Đã dừng: chưa gửi lô nào — không hiển thị gì/);
});

test("Huỷ hiển thị khi không chạy: bỏ kế hoạch; prepare đang đọc dở mà bị huỷ thì bỏ kết quả", async () => {
  const { state, call, preparePub, confirmPub } = setup({ drafts: range(45, 1000) });
  const prep = await preparePub();
  const cancel = await call({ type: "SELLER_PUBLISH_CANCEL" });
  assert.deepEqual([cancel.ok, cancel.stopping], [true, false]);
  assert.equal((await call({ type: "SELLER_PUBLISH_STATUS" })).pending, null);
  assert.equal((await confirmPub(prep)).ok, false);
  const reading = call({ type: "SELLER_PUBLISH_PREPARE" });
  await call({ type: "SELLER_PUBLISH_CANCEL" });
  const r = await reading;
  assert.deepEqual([r.ok, r.cancelled], [false, true]);
  assert.equal((await call({ type: "SELLER_PUBLISH_STATUS" })).pending, null);
  assert.equal(state.posts.length, 0);
});

test("lỗi theo từng SP (data.result[].code != 0) KHÔNG dừng lượt: 12 SP cùng lý do được gộp 'N SP: …', các lô sau vẫn gửi; báo còn bao nhiêu bản nháp", async () => {
  const failIds = new Map(range(12, 1000).map((id) => [id, "Thiếu thuộc tính bắt buộc"]));
  const { state, preparePub, confirmPub } = setup({ drafts: range(45, 1000), failIds });
  const prep = await preparePub();
  const pushes0 = pushes(state);
  const r = await confirmPub(prep);
  assert.equal(state.posts.length, 3);                                              // đủ 3 lô
  assert.equal(r.ok, false);
  assert.match(r.text, /^✗ Đã hiển thị 33\/45 SP của shop7 \(shop_id 7\); còn 12 bản nháp \(12 lỗi: 12 SP: Thiếu thuộc tính bắt buộc\)\./);
  assert.ok(state.logs.some((l) => l.includes("SP hiển thị lỗi (đủ danh sách):") && l.includes("1011: Thiếu thuộc tính bắt buộc")));
  assert.equal(pushes(state), pushes0 + 1);                                         // đã gửi POST → vẫn đồng bộ Hub
});

test("response sai dạng (thiếu data.result) ở lô 2 → dừng như lỗi lô: không gửi lô 3, vẫn đọc lại + đồng bộ Hub", async () => {
  const { state, preparePub, confirmPub } = setup({
    drafts: range(45, 1000), publishResponse: (n) => (n === 2 ? { code: 0, message: "success", data: {} } : null),
  });
  const prep = await preparePub();
  const pushes0 = pushes(state);
  const r = await confirmPub(prep);
  assert.equal(state.posts.length, 2);
  assert.equal(r.ok, false);
  assert.match(r.text, /^✗ Dừng do lỗi lô 2\/3 \(response sai dạng: thiếu data\.result/);
  assert.match(r.text, /thực tế đã hiển thị 40, còn 5 bản nháp/);                    // lô 2 thực ra đã đăng (fake) — số thật từ lần đọc lại
  assert.equal(pushes(state), pushes0 + 1);
});

test("shop đổi GIỮA LƯỢT hiển thị: dừng, báo 'shop đã đổi giữa lượt — dừng', KHÔNG đồng bộ shop mới lên Hub", async () => {
  const { state, preparePub, confirmPub } = setup({ drafts: range(45, 1000), onPost: (n, st) => { if (n === 1) st.shopId = 8; } });
  const prep = await preparePub();
  const pushes0 = pushes(state);
  const r = await confirmPub(prep);
  assert.equal(r.ok, false);
  assert.equal(state.posts.length, 1);
  assert.match(r.text, /shop đã đổi giữa lượt — dừng/);
  assert.equal(pushes(state), pushes0);
});

test("kế hoạch hiển thị quá hạn 3 phút: STATUS không trả; Xác nhận từ nút nổi bị từ chối và HIỆN lý do", async () => {
  const clock = { now: 1_000_000_000_000 };
  const t = setup({ drafts: range(45, 1000), clock });
  const prep = await t.preparePub();
  clock.now += 2.5 * 60 * 1000;
  assert.equal((await t.call({ type: "SELLER_PUBLISH_STATUS" })).pending.count, 45);
  clock.now += 1 * 60 * 1000;
  assert.equal((await t.call({ type: "SELLER_PUBLISH_STATUS" })).pending, null);
  const r = await t.confirmPub(prep);
  assert.equal(r.ok, false);
  assert.equal(t.state.posts.length, 0);

  const u = setup({ drafts: range(45, 1000), clock });
  await u.el(".pub").click();
  assert.equal(u.el(".ppanel").hidden, false);
  clock.now += 3.5 * 60 * 1000;
  await u.el(".pgo").click();
  assert.equal(u.state.posts.length, 0);
  assert.match(u.el(".note").textContent, /kế hoạch hiển thị đã quá hạn \(3 phút\)/);
});

test("nút nổi: bấm Hiển thị tất cả bản nháp → panel hiện tóm tắt; Chép SKU bỏ qua; Xác nhận đăng; ĐANG ĐĂNG panel ẩn, Huỷ khoá, Dừng hiện", async () => {
  let observed = null;
  const t = setup({
    drafts: range(45, 1000), flagOf: mixed,
    onPost: (n) => { if (n === 1) observed = { panelHidden: t.el(".ppanel").hidden, cancelDisabled: t.el(".pcancel").disabled, stopHidden: t.el(".pstop").hidden }; },
  });
  await t.el(".pub").click();
  assert.equal(t.el(".ppanel").hidden, false);
  assert.match(t.el(".psum").textContent, /Sẽ hiển thị 30 SP của shop7 \(shop_id 7\); bỏ qua 15 SP chưa đủ điều kiện/);
  assert.equal(t.el(".panel").hidden, true);                                       // panel xoá không bị đụng: không có kế hoạch xoá nào hiện
  assert.equal(t.el(".sum").textContent, "");
  assert.equal(t.el(".pcopy").hidden, false);
  await t.el(".pcopy").click();
  assert.equal(t.state.clipboard, range(15, 0).map((i) => `D${1002 + 3 * i}`).join("\n"));
  assert.match(t.el(".note").textContent, /Đã chép 15 SKU/);

  await t.el(".pgo").click();
  assert.equal(t.state.posts.length, 2);
  assert.deepEqual(observed, { panelHidden: true, cancelDisabled: true, stopHidden: false });
  assert.equal(t.el(".ppanel").hidden, true);                                      // xong: ẩn
  assert.equal(t.el(".pstop").hidden, true);
});

test("hiển thị loại bản nháp trùng id SP đang bán: tóm tắt báo 'Bỏ qua N bản nháp trùng id SP đang bán', không gửi id đó; câu kết quả không còn '1 lỗi' khi response thiếu kết quả của SP đã lên", async () => {
  const t = setup({
    drafts: range(45, 1000), live: [1003, 1010],
    publishResponse: (n, body) => (n === 1 ? { code: 0, message: "success", data: { result: body.unpublished_ids.slice(1).map((id) => ({ unpublished_id: id, code: 0, message: "success", user_message: "success" })) } } : null),
  });
  const prep = await t.preparePub();
  assert.deepEqual([prep.ok, prep.summary.count, prep.summary.excludedLive], [true, 43, 2]);
  assert.match(prep.summary.text, /Sẽ hiển thị 43 SP của shop7/);
  assert.match(prep.summary.text, /Bỏ qua 2 bản nháp trùng id SP đang bán/);
  const done = await t.confirmPub(prep);
  assert.equal(done.ok, true, done.text);
  assert.match(done.text, /^✓ Đã hiển thị 43\/43 SP của shop7 \(shop_id 7\); còn 2 bản nháp\./);
  assert.doesNotMatch(done.text, /lỗi/);                                          // lô 1 thiếu kết quả của 1 id nhưng đọc lại thấy id đó đã lên
  assert.ok(!t.state.posts.flatMap((p) => p.body.unpublished_ids).some((id) => id === 1003 || id === 1010));
  assert.equal(t.state.drafts.length, 2);

  const e = setup({ drafts: range(5, 1000), live: range(5, 1000) });
  const none = await e.preparePub();
  assert.deepEqual([none.ok, none.empty], [true, true]);
  assert.match(none.text, /Bỏ qua 5 bản nháp trùng id SP đang bán\./);
});

test("xoá: Dừng sau lô 1 rồi lần đọc lại xác nhận lỗi mạng → KHÔNG báo 'chưa gửi lô nào — không xoá gì' (thực tế đã xoá 20): báo đã gửi lô / id, không xác nhận được, bấm Đồng bộ SP; vẫn đồng bộ lại", async () => {
  let call;
  const t = setup({ drafts: range(45, 1000), failReadAfterPost: true, onPost: (n) => { if (n === 1) call({ type: "SELLER_DELETE_STOP" }); } });
  call = t.call;
  const prep = await t.prepare();
  assert.equal(prep.ok, true, prep.error);
  const r = await t.confirm(prep, "45");
  assert.equal(t.state.posts.length, 1);
  assert.equal(t.state.drafts.length, 25);                                         // thực tế đã xoá 20
  assert.equal(r.stopped, true);
  assert.doesNotMatch(r.text, /chưa gửi lô nào/);
  assert.match(r.text, /^Đã dừng: đã gửi 1\/3 lô \(20 id\) nhưng không xác nhận được còn bao nhiêu bản nháp/);
  assert.match(r.text, /KHÔNG đọc lại được danh sách để xác nhận: mất mạng/);
  assert.match(r.text, /bấm Đồng bộ SP để kiểm tra/);

  // Ca đúng của câu cũ vẫn giữ: Dừng trước khi gửi lô nào → 'chưa gửi lô nào'.
  const u = setup({ drafts: range(45, 1000), failReadAfterPost: true });
  const p2 = await u.prepare();
  const confirming = u.call({ type: "SELLER_DELETE_CONFIRM", typed: "45", planId: p2.summary.planId });
  await u.call({ type: "SELLER_DELETE_CANCEL" });
  assert.match((await confirming).text, /Đã dừng: chưa gửi lô nào — không xoá gì/);
});

test("hiển thị đi qua cầu nối sang main world: POST từ isolated world sẽ bị 403 như thật, nên mọi POST publish phải mang world 'page'; xoá vẫn POST thẳng từ content script (isolated)", async () => {
  const t = setup({ drafts: range(45, 1000) });
  const prep = await t.preparePub();
  const done = await t.confirmPub(prep);
  assert.equal(done.ok, true, done.text);
  assert.equal(t.state.blocked, 0);
  assert.deepEqual(t.state.posts.map((p) => p.world), ["page", "page", "page"]);

  const d = setup({ drafts: range(45, 1000), live: [] });
  const pd = await d.prepare();
  const del = await d.confirm(pd, "45");
  assert.equal(del.ok, true, del.text);
  assert.ok(d.state.posts.every((p) => p.path === "/api/tool/mass_product/delete_product/" && p.world === "isolated"));
});

test("hiển thị: HTTP 403 ở POST → dừng lô 1 với câu 'Shopee chặn lệnh (403)'; HTTP 429 ở lô 2 → dừng, 'Shopee đang giới hạn tần suất (HTTP 429)'; vẫn đồng bộ Hub", async () => {
  const a = setup({ drafts: range(45, 1000), publishStatus: (n) => (n === 1 ? 403 : null) });
  const pa = await a.preparePub();
  const ra = await a.confirmPub(pa);
  assert.equal(a.state.posts.length, 1);
  assert.equal(ra.ok, false);
  assert.match(ra.text, /^✗ Dừng do lỗi lô 1\/3 \(Shopee chặn lệnh \(403\) — thử F5 tab Seller Centre rồi chạy lại\)/);
  assert.match(ra.text, /Đã đồng bộ/);

  const b = setup({ drafts: range(45, 1000), publishStatus: (n) => (n === 2 ? 429 : null) });
  const pb = await b.preparePub();
  const rb = await b.confirmPub(pb);
  assert.equal(b.state.posts.length, 2);
  assert.match(rb.text, /^✗ Dừng do lỗi lô 2\/3 \(Shopee đang giới hạn tần suất \(HTTP 429\) — chờ vài phút rồi chạy lại phần còn lại\)/);
});

test("HTTP 429 khi đọc danh sách (prepare hiển thị / xoá) → báo ngay câu giới hạn tần suất, không có kế hoạch", async () => {
  const t = setup({ drafts: range(45, 1000), listStatus: () => 429 });
  const r = await t.preparePub();
  assert.equal(r.ok, false);
  assert.match(r.error, /Shopee đang giới hạn tần suất \(HTTP 429\) — chờ vài phút rồi chạy lại phần còn lại/);
  assert.equal((await t.call({ type: "SELLER_PUBLISH_STATUS" })).pending, null);
  const d = await t.prepare();
  assert.equal(d.ok, false);
  assert.match(d.error, /HTTP 429/);
});

test("'all failed' (code ngoài 1000100006 + data.result) ở mọi lô: DỪNG SỚM sau 2 lô liền đều lỗi (không bắn hết 3 lô), câu báo gộp '40 SP: This product duplicates …', không có SP lên", async () => {
  const msg = "This product duplicates another in your shop. Please modify it or remove the duplicate.";
  const t = setup({
    drafts: range(45, 1000), failIds: new Map(range(45, 1000).map((id) => [id, msg])),
    publishResponse: (n, body) => ({ code: 1000100006, message: "all failed", user_message: "all failed", data: { result: body.unpublished_ids.map((id) => ({ unpublished_id: id, code: 1000100256, message: msg, user_message: msg })) } }),
  });
  const prep = await t.preparePub();
  const r = await t.confirmPub(prep);
  assert.equal(t.state.posts.length, 2);
  assert.equal(r.ok, false);
  assert.match(r.text, /^✗ Dừng sớm: 2 lô liền đều lỗi \(code=1000100006 \(all failed\)\) — kiểm lại các SP rồi chạy lại: thực tế đã hiển thị 0, còn 45 bản nháp/);
  assert.match(r.text, /\(40 lỗi: 40 SP: This product duplicates another in your shop\./);
});

test("bắt tay cầu nối: tab chưa nạp page-bridge.js (không có pong trong 3 giây) → báo 'Cầu nối trong trang chưa nạp — F5 …', KHÔNG gửi POST nào, KHÔNG đồng bộ Hub, khoá nhả", async () => {
  const lock = createLockManager(memoryStore());
  const t = setup({ drafts: range(45, 1000), noBridge: true, lock });
  const prep = await t.preparePub();
  const pushes0 = pushes(t.state);
  const r = await t.confirmPub(prep);
  assert.equal(r.ok, false);
  assert.equal(r.text, "✗ Cầu nối trong trang chưa nạp — F5 tab Seller Centre rồi chạy lại");
  assert.equal(t.state.posts.length, 0);
  assert.equal(t.state.blocked, 0);
  assert.equal(pushes(t.state), pushes0);                                          // chưa gửi POST nào → không đồng bộ
  assert.equal(await lock.status(), null);
  assert.equal((await t.call({ type: "SELLER_PUBLISH_STATUS" })).running, false);
});

// ══ Đợt 2c: tải lại trang sau thao tác THÀNH CÔNG (xoá / hiển thị bản nháp) ═════════════════════════════════════════════════════════
const lastNote = (raw) => { const v = JSON.parse(raw); return v.items[v.items.length - 1]; };   // chữ lưu qua tải lại: { items: [{ text, op, at }] } — mục mới nhất
const tail = (state, from) => state.events.slice(from).filter((e) => ["lock-release", "response", "storage-set", "reload"].includes(e));

test("2c: xoá bản nháp THÀNH CÔNG trọn vẹn (xoá hết + đọc lại + đồng bộ ok) → nhả khoá → trả lời popup (reloading:true) → lưu kết quả vào sessionStorage → tải lại; gõ sai / chỉ chuẩn bị / Huỷ không tải lại", async () => {
  const { state, call, prepare, confirm } = setup({ drafts: range(45, 1000), live: range(10, 900000) });
  const prep = await prepare();
  assert.equal(state.reloads, 0);                                                  // chỉ chuẩn bị: không tải lại
  const wrong = await confirm(prep, "44");
  assert.equal(wrong.reloading, undefined);
  assert.equal(state.reloads, 0);                                                  // gõ sai: không tải lại
  const from = state.events.length;
  const done = await confirm(prep, "45");
  assert.equal(done.ok, true, done.text);
  assert.equal(done.reloading, true);
  assert.deepEqual(tail(state, from), ["lock-release", "response", "storage-set", "reload"]);   // nhả khoá TRƯỚC, rồi trả lời, rồi lưu, rồi tải lại
  assert.equal(state.reloads, 1);
  const saved = lastNote(state.session.get("shopeeSellerSyncLastResult"));
  assert.deepEqual([saved.text, saved.op], [done.text, "delete"]);
  assert.match(saved.text, /Đã xoá 45\/45 bản nháp/);
  assert.equal(typeof saved.at, "number");
  await prepare();
  await call({ type: "SELLER_DELETE_CANCEL" });
  assert.equal(state.reloads, 1);                                                  // Huỷ: không tải lại thêm
});

test("2c: xoá bản nháp bị Dừng / còn sót (không xác nhận hết) → KHÔNG tải lại, không lưu kết quả", async () => {
  const stopped = setup({ drafts: range(45, 1000), onPost: (n) => { if (n === 1) stopped.call({ type: "SELLER_DELETE_STOP" }); } });
  const p1 = await stopped.prepare();
  const r1 = await stopped.confirm(p1, "45");
  assert.equal(r1.stopped, true);
  assert.equal(r1.reloading, undefined);
  assert.equal(stopped.state.reloads, 0);
  assert.equal(stopped.state.session.has("shopeeSellerSyncLastResult"), false);
  const leftover = setup({ drafts: range(45, 1000), stubborn: new Set([1003]) });
  const p2 = await leftover.prepare();
  const r2 = await leftover.confirm(p2, "45");
  assert.equal(r2.ok, false);
  assert.equal(leftover.state.reloads, 0);
});

test("2c: hiển thị bản nháp chạy HẾT → tải lại (đúng thứ tự); có SP lỗi riêng → KHÔNG tải lại (V2); Dừng / lô lỗi → không", async () => {
  const ok = setup({ drafts: range(45, 1000) });
  const p = await ok.preparePub();
  const from = ok.state.events.length;
  const r = await ok.confirmPub(p);
  assert.equal(r.ok, true, r.text);
  assert.equal(r.reloading, true);
  assert.deepEqual(tail(ok.state, from), ["lock-release", "response", "storage-set", "reload"]);
  assert.equal(ok.state.reloads, 1);
  assert.equal(lastNote(ok.state.session.get("shopeeSellerSyncLastResult")).op, "publish");

  const partial = setup({ drafts: range(45, 1000), failIds: new Map([[1003, "Thiếu ảnh"], [1024, "Thiếu ảnh"]]) });
  const p2 = await partial.preparePub();
  const r2 = await partial.confirmPub(p2);
  assert.match(r2.text, /2 lỗi/);                                                   // có SP bị Shopee từ chối riêng
  assert.equal(r2.reloading, undefined);                                           // V2: KHÔNG tải lại — giữ danh sách lỗi trên console + trong ô kết quả cho user đọc
  assert.equal(partial.state.reloads, 0);
  assert.equal(partial.state.session.has("shopeeSellerSyncLastResult"), false);
  assert.match(partial.el(".note").textContent, /2 lỗi/);                          // ô kết quả giữ nguyên chữ lỗi

  const stopped = setup({ drafts: range(45, 1000), onPost: (n) => { if (n === 1) stopped.call({ type: "SELLER_PUBLISH_STOP" }); } });
  const p3 = await stopped.preparePub();
  const r3 = await stopped.confirmPub(p3);
  assert.equal(r3.stopped, true);
  assert.equal(r3.reloading, undefined);
  assert.equal(stopped.state.reloads, 0);

  const failedBatch = setup({ drafts: range(45, 1000), publishStatus: (n) => (n === 2 ? 500 : null) });
  const p4 = await failedBatch.preparePub();
  const r4 = await failedBatch.confirmPub(p4);
  assert.equal(r4.ok, false);
  assert.equal(failedBatch.state.reloads, 0);
  assert.equal(failedBatch.state.session.has("shopeeSellerSyncLastResult"), false);

  const idle = setup({ drafts: range(45, 1000) });
  await idle.preparePub();
  await idle.call({ type: "SELLER_PUBLISH_CANCEL" });
  assert.equal(idle.state.reloads, 0);                                             // chuẩn bị rồi Huỷ: không tải lại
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

// ── Nút nổi (không có popup / sendResponse): MỌI nút xác nhận phải tải lại khi thành công trọn vẹn, và không khi dừng / lỗi / gõ sai ──
test("2c nút nổi: 'Xác nhận' hiển thị bản nháp (.pgo) thành công → nhả khoá → lưu → tải lại; Dừng / lô lỗi / Huỷ → không", async () => {
  const ok = setup({ drafts: range(45, 1000) });
  await ok.el(".pub").click();                                                      // đọc kế hoạch → panel xác nhận
  assert.equal(ok.state.reloads, 0);
  const from = ok.state.events.length;
  await ok.el(".pgo").click();
  assert.deepEqual(tail(ok.state, from), ["lock-release", "storage-set", "reload"]);   // không có popup → không có response
  assert.equal(ok.state.reloads, 1);
  assert.equal(lastNote(ok.state.session.get("shopeeSellerSyncLastResult")).op, "publish");

  const stopped = setup({ drafts: range(45, 1000), onPost: (n) => { if (n === 1) stopped.call({ type: "SELLER_PUBLISH_STOP" }); } });
  await stopped.el(".pub").click();
  await stopped.el(".pgo").click();
  assert.equal(stopped.state.reloads, 0);
  assert.equal(stopped.state.session.has("shopeeSellerSyncLastResult"), false);

  const failed = setup({ drafts: range(45, 1000), publishStatus: (n) => (n === 2 ? 500 : null) });
  await failed.el(".pub").click();
  await failed.el(".pgo").click();
  assert.equal(failed.state.reloads, 0);

  const cancelled = setup({ drafts: range(45, 1000) });
  await cancelled.el(".pub").click();
  await cancelled.el(".pcancel").click();
  assert.equal(cancelled.state.reloads, 0);
});

test("2c nút nổi: 'Xoá' bản nháp (.go) thành công → tải lại; gõ sai số / Dừng / còn sót / Huỷ → không", async () => {
  const ok = setup({ drafts: range(45, 1000), live: range(10, 900000) });
  await ok.el(".del").click();
  ok.el(".typed").value = "44";                                                     // gõ sai trước
  await ok.el(".go").click();
  assert.equal(ok.state.reloads, 0);
  assert.equal(ok.state.posts.length, 0);
  ok.el(".typed").value = "45";
  const from = ok.state.events.length;
  await ok.el(".go").click();
  assert.deepEqual(tail(ok.state, from), ["lock-release", "storage-set", "reload"]);
  assert.equal(ok.state.reloads, 1);
  assert.equal(lastNote(ok.state.session.get("shopeeSellerSyncLastResult")).op, "delete");

  const stopped = setup({ drafts: range(45, 1000), onPost: (n) => { if (n === 1) stopped.call({ type: "SELLER_DELETE_STOP" }); } });
  await stopped.el(".del").click();
  stopped.el(".typed").value = "45";
  await stopped.el(".go").click();
  assert.equal(stopped.state.reloads, 0);

  const leftover = setup({ drafts: range(45, 1000), stubborn: new Set([1003]) });
  await leftover.el(".del").click();
  leftover.el(".typed").value = "45";
  await leftover.el(".go").click();
  assert.equal(leftover.state.reloads, 0);

  const cancelled = setup({ drafts: range(45, 1000) });
  await cancelled.el(".del").click();
  await cancelled.el(".cancel").click();
  assert.equal(cancelled.state.reloads, 0);
});
