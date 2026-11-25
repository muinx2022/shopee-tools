// content.js chạy NGUYÊN trong vm với DOM / chrome / fetch giả: nút nổi dựng được và bấm được (panel xác nhận, Huỷ, Dừng), luồng xoá bản nháp (prepare →
// gõ sai → gõ đúng, kèm planId → xoá → đọc lại → tự đồng bộ lên Hub), cờ `busy` trong tab + khoá chung giữa các tab (lock.js thật), Huỷ ngay sau Xoá,
// kế hoạch quá hạn, shop đổi giữa lượt.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { createLockManager, memoryStore } from "../lock.js";

const read = (f) => fs.readFileSync(fileURLToPath(new URL(`../${f}`, import.meta.url)), "utf8");
const CORE = read("sync-core.js");
const CONTENT = read("content.js");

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
  tabId = 1, gates = {},
} = {}) => {
  const state = { drafts: [...drafts], live: [...live], shopId, posts: [], sent: [], listener: null, logs: [], intervals: [], heartbeats: 0 };
  const dom = makeDom();
  const fetchImpl = async (url, init = {}) => {
    const u = new URL(url);
    const respond = (json) => ({ ok: true, status: 200, json: async () => json });
    if (init.method === "POST") {
      if (gates.post) await gates.post;
      const body = JSON.parse(init.body);
      state.posts.push({ path: u.pathname, body, headers: init.headers, credentials: init.credentials });
      for (const id of body.unpublished_ids) { const i = state.drafts.indexOf(id); if (i >= 0 && !stubborn.has(id)) state.drafts.splice(i, 1); }
      await onPost?.(state.posts.length, state);
      return respond(postResponse?.(state.posts.length) ?? { code: 0, message: "succ" });
    }
    if (u.pathname === "/api/selleraccount/shop_info/") return respond(ok({ shop_id: state.shopId, name: `shop${state.shopId}` }));
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number"));
      const size = Math.min(Number(u.searchParams.get("page_size")), 48);
      return respond(ok({
        products: state.drafts.slice((n - 1) * size, n * size).map((id) => ({ id, name: `Nháp ${id}`, parent_sku: `D${id}` })),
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
    setTimeout: (f) => { f(); return 0; },                                      // nghỉ giữa trang / lô: chạy ngay
    setInterval: (f) => { state.intervals.push(f); return state.intervals.length; }, clearInterval: () => {},
    fetch: fetchImpl,
    document: { body: dom.host, createElement: () => dom.host },
    localStorage: { getItem: (k) => (k === "sc-fe-ver" ? "1.2.3" : null) }, sessionStorage: { getItem: () => null },
    chrome: {
      runtime: {
        sendMessage: async (msg) => {
          state.sent.push(msg.type);
          switch (msg.type) {
            case "SELLER_SYNC_COOKIES": return { cds: "cds-abc", shopUserId: "5" };
            case "SELLER_SYNC_PUSH": if (gates.push) await gates.push; return { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_LOCK_ACQUIRE": return lock.acquire({ owner: tabId, kind: msg.kind });
            case "SELLER_LOCK_HEARTBEAT": state.heartbeats++; return { ok: await lock.heartbeat(msg.token) };
            case "SELLER_LOCK_RELEASE": return { ok: await lock.release(msg.token) };
            default: return { ok: true };
          }
        },
        onMessage: { addListener: (f) => { state.listener = f; } },
      },
    },
  });
  ctx.globalThis = ctx;
  vm.runInContext(CORE, ctx);
  vm.runInContext(CONTENT, ctx);
  const call = (msg) => new Promise((resolve) => { state.listener(msg, {}, resolve); });
  const prepare = () => call({ type: "SELLER_DELETE_PREPARE" });
  const confirm = (prep, typed) => call({ type: "SELLER_DELETE_CONFIRM", typed, planId: prep.summary.planId });
  return { state, call, prepare, confirm, el: dom.el, lock };
};

const pushes = (state) => state.sent.filter((t) => t === "SELLER_SYNC_PUSH").length;

test("luồng xoá: prepare → gõ sai không xoá → gõ đúng (kèm planId) xoá theo lô 20 → đọc lại → tự đồng bộ lên Hub; chỉ POST tới API xoá, kèm cookie + header trang", async () => {
  const { state, call, prepare, confirm } = setup({ drafts: range(45, 1000), live: range(10, 900000) });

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
