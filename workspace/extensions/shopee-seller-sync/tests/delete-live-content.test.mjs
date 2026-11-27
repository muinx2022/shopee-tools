// content.js chạy NGUYÊN trong vm (DOM / chrome / fetch / cầu nối giả) cho luồng "Xoá SP theo yêu cầu app" (GĐ15 đợt 2): hỏi Hub → kế hoạch (planId) → gõ số → xoá theo lô QUA CẦU NỐI
// → đọc lại live → BÁO KẾT QUẢ LÊN HUB TRƯỚC → rồi mới đồng bộ lại; kết quả không báo được thì nói rõ; khoá chung giữa các tab; Dừng / Huỷ; yêu cầu bị thay giữa chừng; shop lệch.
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
const PAGE_BRIDGE = read("page-bridge.js");
const realSetTimeout = setTimeout;
const realClearTimeout = clearTimeout;
const SC_ORIGIN = "https://banhang.shopee.vn";

const ok = (data) => ({ code: 0, message: "succ", data });
const ids = (n, from = 46_522_336_800) => Array.from({ length: n }, (_, i) => from + i);
const plain = (v) => JSON.parse(JSON.stringify(v));
const eq = (a, b, m) => assert.deepStrictEqual(plain(a), plain(b), m);
const tick = () => new Promise((r) => realSetTimeout(r, 0));
const settle = async () => { for (let i = 0; i < 6; i++) await tick(); };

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

const hubJson = (hub) => ({
  requestId: hub.requestId, shopId: hub.shopId, createdAt: "2026-11-27T01:00:00Z", days: 90,
  items: hub.items.map((id) => ({ itemId: id, sku: `B${String(id).slice(-5)}`, name: `SP ${id}` })),
  excluded: (hub.excluded ?? []).map((id) => ({ itemId: id, reason: "sold-recently" })),
});

/**
 * content.js với Seller Centre giả (live = mảng id; xoá thật bớt) + Hub giả (hub = yêu cầu pending; nhận SELLER_DEL_REQ_RESULT). POST xoá SP đang bán chỉ thành công khi đi từ world "page"
 * (cầu nối) — từ isolated world bị 403 như Af-Ac-Enc-Sz-Token thật. lock = bộ khoá DÙNG CHUNG (hai tab = hai setup cùng lock).
 */
const setup = ({
  live = [], hub = { requestId: 5, shopId: 7, items: [], excluded: [] }, shopId = 7, lock = createLockManager(memoryStore()), tabId = 1, gates = {}, noBridge = false, clock = null,
  resultResponse = null, stubborn = new Set(), failLiveReadAfterPost = false, queuedAtStart = 0, drafts = [], deleteReply = null,
} = {}) => {
  const state = { live: [...live], drafts: [...drafts], failLive: failLiveReadAfterPost, hub: { ...hub }, shopId, posts: [], sent: [], results: [], hubCalls: 0, listener: null, logs: [], queued: queuedAtStart, syncs: 0 };
  const dom = makeDom();
  const fetchImpl = async (url, init = {}, world = "isolated") => {
    const u = new URL(url);
    const respond = (json, status = 200) => ({ ok: status >= 200 && status < 300, status, json: async () => json, text: async () => (json === undefined ? "" : JSON.stringify(json)) });
    if (init.method === "POST") {
      if (u.pathname !== "/api/v3/product/delete_product/") throw new Error("POST tới API không được phép: " + u.pathname);
      if (world !== "page") return respond({ code: 1000100009, message: "no token" }, 403);
      if (gates.post) await gates.post;
      const body = JSON.parse(init.body);
      state.posts.push({ path: u.pathname, search: u.search, body, world, credentials: init.credentials, headers: init.headers });
      const forced = deleteReply?.(state.posts.length, body, state);
      if (forced) return respond(forced.json, forced.status);                    // Shopee trả lời kiểu khác; không xoá gì trừ khi deleteReply tự xoá
      for (const id of body.product_id_list) {
        const i = state.live.indexOf(id);
        if (i >= 0 && !stubborn.has(id)) state.live.splice(i, 1);
      }
      return respond({ code: 0, message: "success", data: {} });
    }
    if (u.pathname === "/api/selleraccount/shop_info/") return respond(ok({ shop_id: state.shopId, name: `shop${state.shopId}` }));
    if (u.pathname.endsWith("/search_product_list")) {
      if (state.failLive && state.posts.length > 0) throw new Error("mất mạng");
      return respond(ok({ products: state.live.map((id) => ({ id, name: `Live ${id}`, parent_sku: `L${id}` })), page_info: { cursor: "", total: state.live.length } }));
    }
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number"));
      const size = Math.min(Number(u.searchParams.get("page_size")), 48);
      return respond(ok({ products: state.drafts.slice((n - 1) * size, n * size).map((id) => ({ id, name: `Nháp ${id}`, parent_sku: `D${id}`, validation_flag: 31 })), page_info: { total: state.drafts.length } }));
    }
    throw new Error("URL lạ " + url);
  };
  const ctx = vm.createContext({
    URL, Date: clock ? class FakeDate extends Date { static now() { return clock.now; } } : Date, Math, JSON, Number, String, Array, Object, Set, Error, Promise,
    encodeURIComponent, console: { log: (...a) => state.logs.push(a.join(" ")) },
    setTimeout: (f, ms) => { if (ms >= 2_500) return realSetTimeout(f, ms); f(); return 0; }, clearTimeout: (h) => realClearTimeout(h),
    setInterval: () => 1, clearInterval: () => {},
    fetch: (url, init) => fetchImpl(url, init, "isolated"),
    navigator: { clipboard: { writeText: async () => {} } },
    document: { body: dom.host, createElement: () => dom.host },
    localStorage: { getItem: (k) => (k === "sc-fe-ver" ? "1.2.3" : null) }, sessionStorage: { getItem: () => null },
    chrome: {
      runtime: {
        sendMessage: async (msg) => {
          state.sent.push(msg.type);
          switch (msg.type) {
            case "SELLER_SYNC_COOKIES": return { cds: "cds-abc", shopUserId: "5" };
            case "SELLER_SYNC_PUSH": state.syncs++; return { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_LOCK_ACQUIRE": state.lockKinds = [...(state.lockKinds ?? []), msg.kind]; return lock.acquire({ owner: tabId, kind: msg.kind });
            case "SELLER_LOCK_HEARTBEAT": return { ok: await lock.heartbeat(msg.token) };
            case "SELLER_LOCK_RELEASE": return { ok: await lock.release(msg.token) };
            case "SELLER_DEL_REQ_PENDING": {
              state.hubCalls++;
              state.askedShop = msg.shopId;
              if (state.hub.error) return { ok: false, reason: state.hub.error, queuedResults: state.queued };
              if (state.hub.none || (state.hub.status ?? "pending") !== "pending") return { ok: true, none: true, queuedResults: state.queued };
              return { ok: true, pending: hubJson(state.hub), queuedResults: state.queued };
            }
            case "SELLER_DEL_REQ_CURRENT": {
              state.currentCalls = (state.currentCalls ?? 0) + 1;
              if (state.hub.currentError) return { ok: false, reason: state.hub.currentError };
              return { ok: true, current: { requestId: state.hub.requestId, shopId: state.hub.shopId, status: state.hub.status ?? (state.hub.none ? "done" : "pending") } };
            }
            case "SELLER_DEL_REQ_UNCONFIRMED": {
              state.unconfirmedCalls = (state.unconfirmedCalls ?? 0) + 1;
              if (state.hub.unconfirmedError) return { ok: false, reason: state.hub.unconfirmedError, queuedResults: state.queued };
              if (!state.hub.unconfirmed) return { ok: true, none: true, queuedResults: state.queued };
              return { ok: true, unconfirmed: state.hub.unconfirmed, queuedResults: state.queued };
            }
            case "SELLER_DEL_REQ_RESULT": {
              state.results.push({ ...msg, at: state.sent.length });
              const r = resultResponse?.(state.results.length, msg) ?? { ok: true, response: { removed: msg.deletedItemIds.length, ignoredNotInRequest: 0 }, attempts: 1, flushed: null };
              if (r.ok) {                                                        // Hub: pending → done (verified) / unconfirmed (chưa xác nhận, giữ id đã gửi)
                state.hub.none = true;
                state.hub.status = msg.verified ? "done" : "unconfirmed";
                state.hub.unconfirmed = msg.verified ? null : { requestId: msg.requestId, shopId: msg.shopId, createdAt: "2026-11-27T01:00:00Z", attemptedItemIds: msg.attemptedItemIds };
                state.lastVerified = msg.verified;
              }
              if (r.queued) state.queued = r.queuedResults ?? state.queued + 1;
              return r;
            }
            default: return { ok: true };
          }
        },
        onMessage: { addListener: (f) => { state.listener = f; } },
      },
    },
  });
  ctx.globalThis = ctx;
  const listeners = [];
  const attach = (w) => {
    const self = vm.runInContext("globalThis", w);
    w.location = { origin: SC_ORIGIN };
    w.addEventListener = (type, f) => { if (type === "message") listeners.push({ w, self, f }); };
    w.removeEventListener = (type, f) => { const i = listeners.findIndex((l) => l.w === w && l.f === f); if (i >= 0) listeners.splice(i, 1); };
    w.postMessage = (data) => { for (const l of [...listeners]) Promise.resolve().then(() => l.f({ source: l.self, origin: SC_ORIGIN, data })); };
  };
  const pageCtx = vm.createContext({ URL, JSON, Promise, Error, Object, String, Array, Number, AbortController, setTimeout: realSetTimeout, clearTimeout: realClearTimeout,
    fetch: (url, init) => fetchImpl(url, init, "page") });
  pageCtx.window = pageCtx;
  attach(ctx);
  attach(pageCtx);
  if (!noBridge) vm.runInContext(PAGE_BRIDGE, pageCtx);
  vm.runInContext(CORE, ctx);
  vm.runInContext(CONTENT, ctx);
  const call = (msg) => new Promise((resolve) => { state.listener(msg, {}, resolve); });
  const prepare = () => call({ type: "SELLER_DELLIVE_PREPARE" });
  const confirm = (prep, typed) => call({ type: "SELLER_DELLIVE_CONFIRM", typed, planId: prep.summary.planId });
  return { state, call, prepare, confirm, el: dom.el, lock };
};

const standard = (n = 45, extra = {}) => {
  const items = ids(n);
  return setup({ live: [...items, ...ids(20, 900_000_000_000)], hub: { requestId: 5, shopId: 7, items, excluded: ids(3, 100) }, ...extra });
};

test("luồng đầy đủ: Hub có yêu cầu → prepare (kế hoạch) → gõ sai không xoá → gõ đúng xoá QUA CẦU NỐI → đọc lại → BÁO HUB TRƯỚC → rồi mới đồng bộ lại", async () => {
  const { state, call, prepare, confirm } = standard(45);
  await settle();
  const st0 = await call({ type: "SELLER_DELLIVE_STATUS" });                      // vào trang đã hỏi Hub một lần
  eq([st0.request.state, st0.request.count, st0.request.itemCount, st0.request.excludedCount, st0.running], ["pending", 48, 45, 3, false]);
  assert.equal(state.askedShop, 7);                                               // hỏi theo shop_id của TAB
  assert.equal(state.posts.length, 0);

  const prep = await prepare();
  assert.equal(prep.ok, true, prep.error);
  eq([prep.summary.count, prep.summary.requested, prep.summary.shopId, prep.summary.shopName, prep.summary.preview.length], [45, 48, 7, "shop7", 5]);
  assert.match(prep.summary.text, /App yêu cầu xoá 48 SP của shop7 \(shop_id 7\); sẽ xoá 45 SP đang bán/);
  assert.match(prep.summary.text, /3 SP bị Hub loại.*sold-recently ×3/);
  assert.match(prep.summary.text, /KHÔNG hoàn tác được\. Gõ 45 để xác nhận/);
  assert.equal(state.posts.length, 0);

  const wrong = await confirm(prep, "44");
  assert.equal(wrong.ok, false);
  assert.equal(wrong.typedMismatch, true);
  assert.equal(state.posts.length, 0);
  assert.equal(state.results.length, 0);

  const sentBefore = state.sent.length;
  const done = await confirm(prep, "45");
  assert.equal(done.ok, true, done.text);
  assert.match(done.text, /✓ Đã xoá 45\/45 SP của shop7 \(shop_id 7\); 0 còn trên Shopee/);
  eq(state.posts.map((p) => p.body.product_id_list.length), [20, 20, 5]);
  assert.ok(state.posts.every((p) => p.path === "/api/v3/product/delete_product/" && p.world === "page" && p.credentials === "include"));   // CẦU NỐI (world page), không phải isolated
  assert.ok(state.posts.every((p) => p.search.startsWith("?version=3.1.0&SPC_CDS=cds-abc&SPC_CDS_VER=2")));
  assert.ok(state.posts.every((p) => Object.keys(p.body).join() === "product_id_list"));
  eq(state.posts.flatMap((p) => p.body.product_id_list), ids(45));
  assert.deepEqual(plain(state.lockKinds), ["deleteLive", "deleteLive"]);          // khoá chung giữa các tab, nhãn riêng (lần gõ sai cũng giữ khoá rồi nhả)

  // Kết quả báo Hub: đúng id, đúng shop / yêu cầu.
  assert.equal(state.results.length, 1);
  const res = state.results[0];
  eq([res.shopId, res.requestId, res.stopped, res.notDeletedItemIds.length, res.deletedItemIds.length], [7, 5, false, 0, 45]);
  eq(res.deletedItemIds, ids(45));
  // THỨ TỰ: SELLER_DEL_REQ_RESULT đứng TRƯỚC lần đồng bộ lại (SELLER_SYNC_PUSH) sau khi xoá.
  const after = state.sent.slice(sentBefore);
  const iResult = after.indexOf("SELLER_DEL_REQ_RESULT");
  const iPush = after.indexOf("SELLER_SYNC_PUSH");
  assert.ok(iResult >= 0 && iPush >= 0, JSON.stringify(after));
  assert.ok(iResult < iPush, `báo Hub phải trước đồng bộ: ${JSON.stringify(after)}`);
  assert.match(done.text, /✓ Đã báo Hub kết quả xoá \(Hub gỡ 45 SP khỏi danh sách shop\)/);
  assert.match(done.text, /Đã đồng bộ/);
  assert.equal(state.syncs, 1);

  const again = await confirm(prep, "45");                                        // kế hoạch dùng rồi
  assert.equal(again.ok, false);
  assert.match(again.error, /quá hạn \(3 phút\) hoặc chưa có/);
  assert.equal(state.posts.length, 3);
  await settle();
  const st1 = await call({ type: "SELLER_DELLIVE_STATUS" });                      // Hub đã `done` → khối "App yêu cầu xoá" biến mất
  assert.equal(st1.request.state, "none");
});

test("shop của yêu cầu khác shop của tab → từ chối, nêu cả hai shop_id, không đọc live, không POST, không báo Hub", async () => {
  const { state, prepare } = setup({ live: ids(5), hub: { requestId: 5, shopId: 8, items: ids(5), excluded: [] }, shopId: 7 });
  const prep = await prepare();
  assert.equal(prep.ok, false);
  assert.match(prep.error, /shop_id 8.*shop_id 7/);
  assert.equal(state.posts.length, 0);
  assert.equal(state.results.length, 0);
});

test("Hub không có yêu cầu / Hub lỗi (vd shop chưa ghép check đơn) → báo rõ, không kế hoạch, không POST", async () => {
  const { state, prepare, call } = setup({ live: ids(5), hub: { requestId: 5, shopId: 7, items: ids(5), excluded: [], none: true } });
  const none = await prepare();
  eq([none.ok, none.none], [true, true]);
  assert.match(none.text, /không có yêu cầu xoá SP nào đang chờ/);
  state.hub.none = false;
  state.hub.error = "Shop này chưa ghép với shop bên check đơn trên Hub — ghép trong app rồi thử lại";
  const err = await prepare();
  assert.equal(err.ok, false);
  assert.match(err.error, /chưa ghép với shop bên check đơn/);
  const chk = await call({ type: "SELLER_DELLIVE_CHECK" });
  assert.equal(chk.request.state, "error");
  assert.match(chk.request.error, /chưa ghép/);
  assert.equal(state.posts.length, 0);
});

test("yêu cầu bị THAY (requestId đổi) giữa lúc hiện kế hoạch và lúc bấm xoá → huỷ, không POST, không báo kết quả", async () => {
  const { state, prepare, confirm } = standard(25);
  const prep = await prepare();
  state.hub.requestId = 6;
  const r = await confirm(prep, "25");
  assert.equal(r.ok, false);
  assert.match(r.text, /đã bị huỷ \/ thay trên app \(lúc đọc #5, bây giờ #6\)/);
  assert.equal(state.posts.length, 0);
  assert.equal(state.results.length, 0);                                          // chưa gửi POST nào → không có gì để báo
  assert.equal(state.syncs, 0);
  state.hub.requestId = 5; state.hub.none = true;                                 // yêu cầu MẤT
  const prep2 = await prepare();
  assert.equal(prep2.none, true);
});

test("kết quả KHÔNG báo được Hub (đã thử lại + xếp hàng đợi) → nói RÕ 'chưa báo được Hub — app sẽ vẫn thấy các SP này…'; vẫn đồng bộ lại; khối nút nổi cảnh báo", async () => {
  const { state, prepare, confirm, call, el } = standard(25, {
    resultResponse: () => ({ ok: false, queued: true, reason: "Hub tạm lỗi (HTTP 503) — thử lại sau", attempts: 3, queuedResults: 1, dropped: 0 }),
  });
  const prep = await prepare();
  const r = await confirm(prep, "25");
  assert.equal(r.ok, true);                                                       // việc xoá thành công; riêng báo Hub lỗi
  assert.match(r.text, /✓ Đã xoá 25\/25 SP/);
  assert.match(r.text, /✗ Chưa báo được Hub \(Hub tạm lỗi \(HTTP 503\) — thử lại sau\) — app sẽ vẫn thấy các SP này cho tới khi gửi được/);
  assert.match(r.text, /1 kết quả đang chờ/);
  assert.equal(state.results.length, 1);
  assert.equal(state.syncs, 1);                                                   // đồng bộ vẫn chạy
  const st = await call({ type: "SELLER_DELLIVE_STATUS" });
  assert.equal(st.queuedResults, 1);
  assert.equal(el(".lwarn").hidden, false);
  assert.match(el(".lwarn").textContent, /1 kết quả xoá CHƯA báo được Hub/);
  assert.equal(el(".lblock").hidden, false);

  // Hub từ chối vĩnh viễn (4xx) cũng nói rõ, không giả vờ thành công.
  const s2 = standard(5, { resultResponse: () => ({ ok: false, queued: false, reason: "Hub từ chối dữ liệu (HTTP 404 delete-request-not-found)", attempts: 1 }) });
  const p2 = await s2.prepare();
  const r2 = await s2.confirm(p2, "5");
  assert.match(r2.text, /✗ Hub từ chối kết quả xoá \(Hub từ chối dữ liệu \(HTTP 404/);
});

test("đọc lại live sau khi xoá LỖI → báo user 'CHƯA xác nhận được', báo Hub verified:false (KHÔNG id deleted / notDeleted, nhưng kèm attemptedItemIds); hiện nút 'Xác nhận lại lần xoá trước'; bấm nút → đọc lại live + bản nháp, KHÔNG xoá thêm gì, báo verified:true rồi mới đồng bộ", async () => {
  const { state, prepare, confirm, call, el } = standard(25, { failLiveReadAfterPost: true, drafts: ids(2, 800_000_000_000) });
  const prep = await prepare();
  const r = await confirm(prep, "25");
  assert.equal(r.ok, false);
  assert.match(r.text, /CHƯA xác nhận được kết quả/);
  assert.match(r.text, /Xác nhận lại lần xoá trước/);
  assert.doesNotMatch(r.text, /✓ Đã xoá/);
  assert.doesNotMatch(r.text, /Đã xoá \d+\/\d+ SP/);
  assert.equal(state.results.length, 1);
  const first = state.results[0];
  assert.deepEqual(plain([first.deletedItemIds, first.notDeletedItemIds, first.verified, first.stopped]), [[], [], false, false]);
  assert.deepEqual(plain(first.attemptedItemIds), ids(25));
  assert.match(first.message, /chưa xác nhận được/);
  assert.equal(state.posts.length, 2);                                            // 20 + 5
  assert.equal(state.hub.status, "unconfirmed");                                  // Hub giữ yêu cầu để xác nhận lại

  // Hub có yêu cầu unconfirmed → nút hiện ra (nút nổi + status cho popup)
  await settle();
  const st = await call({ type: "SELLER_DELLIVE_STATUS" });
  assert.deepEqual(plain([st.unconfirmed.requestId, st.unconfirmed.count]), [5, 25]);
  assert.equal(el(".lunc").hidden, false);
  assert.match(el(".lunctxt").textContent, /Đã gửi xoá 25 SP nhưng CHƯA xác nhận được/);
  assert.equal(el(".lblock").hidden, false);

  // Xác nhận lại khi vẫn lỗi mạng: không báo gì, nút còn
  const postsBefore = state.posts.length;
  const bad = await call({ type: "SELLER_DELLIVE_RECONFIRM" });
  assert.equal(bad.ok, false);
  assert.match(bad.text, /Chưa xác nhận lại được \(lần xoá trước vẫn ở trạng thái chờ xác nhận\)/);
  assert.equal(state.results.length, 1);
  await settle();
  assert.equal((await call({ type: "SELLER_DELLIVE_STATUS" })).unconfirmed.count, 25);

  // Mạng ổn: 3 SP vẫn live, 2 SP nằm ở bản nháp → còn 5; 20 SP vắng ở cả hai → đã xoá
  state.failLive = false;
  state.live.push(ids(25)[0], ids(25)[1], ids(25)[2]);
  state.drafts.push(ids(25)[10], ids(25)[11]);
  const syncsBefore = state.syncs;
  const sentBefore = state.sent.length;
  const done = await call({ type: "SELLER_DELLIVE_RECONFIRM" });
  assert.equal(done.ok, true, done.text);
  assert.match(done.text, /trong 25 SP đã gửi xoá, đã xoá 20, còn 5 trên Shopee/);
  assert.match(done.text, /✓ Đã báo Hub kết quả xoá/);
  assert.equal(state.posts.length, postsBefore);                                  // KHÔNG gửi lệnh xoá nào
  assert.equal(state.results.length, 2);
  const second = state.results[1];
  assert.deepEqual(plain([second.verified, second.stopped, second.deletedItemIds.length, second.notDeletedItemIds.length]), [true, false, 20, 5]);
  assert.deepEqual(plain(second.notDeletedItemIds), [...ids(25).slice(0, 3), ...ids(25).slice(10, 12)]);
  assert.deepEqual(plain(second.attemptedItemIds), ids(25));
  const after = state.sent.slice(sentBefore);
  assert.ok(after.indexOf("SELLER_DEL_REQ_RESULT") >= 0 && after.indexOf("SELLER_DEL_REQ_RESULT") < after.indexOf("SELLER_SYNC_PUSH"), JSON.stringify(after));   // báo Hub trước, đồng bộ sau
  assert.equal(state.syncs, syncsBefore + 1);
  await settle();
  assert.equal(state.hub.status, "done");
  assert.equal((await call({ type: "SELLER_DELLIVE_STATUS" })).unconfirmed, null);
  assert.equal(el(".lunc").hidden, true);
});

test("R3 (content): Hub huỷ yêu cầu giữa hai lô → dừng, báo user lý do, báo Hub phần đã xoá thật; mỗi lô hỏi Hub một lần (SELLER_DEL_REQ_CURRENT)", async () => {
  let release;
  const gate = new Promise((r) => { release = r; });
  const { state, prepare, confirm } = standard(45, { gates: { post: gate } });
  const prep = await prepare();
  const running = confirm(prep, "45");
  await settle();
  state.hub.status = "cancelled";                                                 // user bấm Huỷ trên app trong lúc lô 1 đang gửi
  release();
  const r = await running;
  assert.equal(state.posts.length, 1);
  assert.equal(r.stopped, true);
  assert.match(r.text, /Đã dừng \(yêu cầu đã bị huỷ \/ thay trên app \(trạng thái trên Hub: cancelled\)\): đã xoá 20\/45 SP/);
  assert.equal(state.results.length, 1);
  assert.deepEqual(plain([state.results[0].verified, state.results[0].stopped, state.results[0].deletedItemIds]), [true, true, ids(45).slice(0, 20)]);
  assert.match(state.results[0].message, /trạng thái trên Hub: cancelled/);
  assert.equal(state.currentCalls, 2);                                            // trước lô 1 và trước lô 2 (rồi dừng)
});

test("lệnh xoá qua cầu nối kèm đúng 4 header (Content-Type, caller-source: local_pc, locale: vi, sc-fe-ver đọc từ trang); không có cookie / header lạ", async () => {
  const { state, prepare, confirm } = standard(5);
  const prep = await prepare();
  await confirm(prep, "5");
  assert.equal(state.posts.length, 1);
  assert.deepEqual(plain(state.posts[0].headers), { "Content-Type": "application/json;charset=UTF-8", "caller-source": "local_pc", locale: "vi", "sc-fe-ver": "1.2.3" });
});

test("Hub CHẶN vì cảnh báo dữ liệu bán hàng (409 sales-data-warning) → hiện rõ text cảnh báo cho user, không kế hoạch, không xoá", async () => {
  const { state, prepare, call } = setup({ live: ids(5), hub: { requestId: 5, shopId: 7, items: ids(5), excluded: [], error: "Hub CHẶN xoá vì dữ liệu bán hàng đang có cảnh báo: Đơn mới có từ 20/11; Không có đơn 9 ngày — kiểm lại trên app" } });
  const r = await prepare();
  assert.equal(r.ok, false);
  assert.match(r.error, /Hub CHẶN xoá vì dữ liệu bán hàng đang có cảnh báo: Đơn mới có từ 20\/11; Không có đơn 9 ngày/);
  const chk = await call({ type: "SELLER_DELLIVE_CHECK" });
  assert.equal(chk.request.state, "error");
  assert.match(chk.request.error, /Không có đơn 9 ngày/);
  assert.equal(state.posts.length, 0);
});

test("Dừng giữa chừng: lô đang gửi chạy xong, không gửi lô sau; kết quả báo Hub theo đọc lại (stopped:true, đúng 20 id); các thao tác khác bị từ chối khi đang xoá", async () => {
  let release;
  const gate = new Promise((r) => { release = r; });
  const { state, prepare, confirm, call } = standard(45, { gates: { post: gate } });
  const prep = await prepare();
  const running = confirm(prep, "45");
  await settle();
  const st = await call({ type: "SELLER_DELLIVE_STATUS" });
  assert.equal(st.running, true);
  // đang xoá: mọi việc khác bị từ chối
  for (const type of ["SELLER_DELLIVE_PREPARE", "SELLER_DELETE_PREPARE", "SELLER_PUBLISH_PREPARE", "SELLER_SYNC_RUN"]) {
    const r = await call({ type });
    assert.equal(r.ok, false, type);
  }
  assert.equal((await call({ type: "SELLER_DELLIVE_CONFIRM", typed: "45", planId: prep.summary.planId })).ok, false);
  const stop = await call({ type: "SELLER_DELLIVE_STOP" });
  assert.equal(stop.ok, true);
  release();
  const r = await running;
  assert.equal(r.stopped, true);
  assert.equal(state.posts.length, 1);
  assert.match(r.text, /Đã dừng: đã xoá 20\/45 SP/);
  assert.equal(state.results.length, 1);
  assert.deepEqual(plain([state.results[0].stopped, state.results[0].deletedItemIds, state.results[0].notDeletedItemIds]), [true, ids(45).slice(0, 20), []]);
  const none = await call({ type: "SELLER_DELLIVE_STOP" });                       // hết chạy → Dừng không còn tác dụng
  assert.equal(none.ok, false);
});

test("Huỷ ngay sau khi bấm Xoá = Dừng (không báo 'không xoá gì' khi đang xoá); Huỷ khi chưa xoá thì bỏ kế hoạch", async () => {
  let release;
  const gate = new Promise((r) => { release = r; });
  const { state, prepare, confirm, call } = standard(45, { gates: { post: gate } });
  const prep = await prepare();
  const running = confirm(prep, "45");
  await settle();
  const c = await call({ type: "SELLER_DELLIVE_CANCEL" });
  eq([c.ok, c.stopping], [true, true]);
  release();
  await running;
  assert.equal(state.posts.length, 1);

  const s2 = standard(10);
  const p2 = await s2.prepare();
  assert.equal((await s2.call({ type: "SELLER_DELLIVE_CANCEL" })).stopping, false);
  const r2 = await s2.confirm(p2, "10");
  assert.equal(r2.ok, false);
  assert.match(r2.error, /quá hạn \(3 phút\) hoặc chưa có/);
  assert.equal(s2.state.posts.length, 0);
});

test("kế hoạch quá hạn 3 phút / planId lạ → từ chối, không POST, không hỏi lại Hub", async () => {
  const clock = { now: 1_000_000 };
  const { state, prepare, confirm, call } = standard(10, { clock });
  const prep = await prepare();
  const hubBefore = state.hubCalls;
  const stale = await call({ type: "SELLER_DELLIVE_CONFIRM", typed: "10", planId: "p999-x" });
  assert.equal(stale.stalePlan, true);
  clock.now += 3 * 60 * 1000 + 1;
  const late = await confirm(prep, "10");
  assert.equal(late.ok, false);
  assert.match(late.error, /quá hạn \(3 phút\) hoặc chưa có/);
  assert.equal(state.posts.length, 0);
  assert.equal(state.hubCalls, hubBefore);
});

test("khoá chung giữa các tab: tab khác đang đồng bộ / xoá → từ chối, không POST", async () => {
  const lock = createLockManager(memoryStore());
  const a = standard(10, { lock, tabId: 1 });
  const prep = await a.prepare();
  const held = await lock.acquire({ owner: 2, kind: "delete" });
  assert.equal(held.ok, true);
  const r = await a.confirm(prep, "10");
  assert.equal(r.ok, false);
  assert.match(r.text, /đang chạy ở tab khác \(xoá bản nháp/);
  assert.equal(a.state.posts.length, 0);
  assert.equal(a.state.results.length, 0);
  await lock.release(held.token);
  const ok2 = await a.confirm(prep, "10");
  assert.equal(ok2.ok, true, ok2.text);
});

test("cầu nối chưa nạp (chưa F5 sau khi cập nhật extension) → không gửi gì, báo rõ; không báo Hub (chưa POST)", async () => {
  const { state, prepare, confirm } = standard(10, { noBridge: true });
  const prep = await prepare();
  const r = await confirm(prep, "10");
  assert.equal(r.ok, false);
  assert.match(r.text, /Cầu nối trong trang chưa nạp/);
  assert.equal(state.posts.length, 0);
  assert.equal(state.results.length, 0);
});

test("nút nổi: khối 'Xoá SP theo yêu cầu app' chỉ hiện khi Hub có yêu cầu; Xem & xoá → panel; gõ sai giữ nguyên; gõ đúng xoá + panel ẩn", async () => {
  const { state, el } = standard(12);
  await settle();
  assert.equal(el(".lblock").hidden, false);
  assert.equal(el(".lreq").hidden, false);
  assert.match(el(".lreqtxt").textContent, /App yêu cầu xoá 15 SP của shop7 \(shop_id 7\)/);
  assert.equal(el(".lpanel").hidden, true);
  await el(".lview").click();
  assert.equal(el(".lpanel").hidden, false);
  assert.match(el(".lsum").textContent, /sẽ xoá 12 SP đang bán/);
  assert.equal(el(".lreq").hidden, true);                                         // đã có kế hoạch → dòng yêu cầu ẩn
  el(".ltyped").value = "11";
  await el(".lgo").click();
  assert.equal(state.posts.length, 0);
  assert.equal(el(".lpanel").hidden, false);
  el(".ltyped").value = "12";
  await el(".lgo").click();
  assert.equal(state.posts.length, 1);
  assert.equal(el(".lpanel").hidden, true);
  await settle();
  assert.equal(el(".lblock").hidden, true);                                       // Hub đã `done`, không còn gì để hiện
  assert.equal(el(".lstop").hidden, true);

  const none = setup({ live: ids(3), hub: { requestId: 5, shopId: 7, items: ids(3), excluded: [], none: true } });
  await settle();
  assert.equal(none.el(".lblock").hidden, true);                                  // Hub không có yêu cầu → không hiện gì
});

test("chỉ MỘT kế hoạch một lúc: đọc kế hoạch xoá bản nháp khác thay kế hoạch xoá SP đang bán — xác nhận kế hoạch cũ bị từ chối, không POST", async () => {
  const { state, prepare, confirm, call } = standard(10);
  const prep = await prepare();
  const other = await call({ type: "SELLER_DELETE_PREPARE" });                   // đọc bản nháp (rỗng) → pending = null / kế hoạch khác
  assert.equal(typeof other.ok, "boolean");
  const r = await confirm(prep, "10");
  assert.equal(r.ok, false);
  assert.match(r.error, /quá hạn \(3 phút\) hoặc chưa có/);
  assert.equal(state.posts.length, 0);
  assert.equal(state.results.length, 0);
});

test("S3 (content): Shopee báo xoá xong mà sau 2 lần chờ vẫn còn hiện → chữ báo user nêu rõ 'N SP Shopee báo đã xoá nhưng vẫn còn hiện — bấm Xác nhận lại sau vài phút'; Hub nhận verified:false + không id deleted / notDeleted; nút Xác nhận lại hiện", async () => {
  const items = ids(25);
  const stubborn = new Set([items[3], items[22]]);
  const { state, prepare, confirm, call, el } = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, stubborn });
  const prep = await prepare();
  const r = await confirm(prep, "25");
  assert.equal(r.ok, false);
  assert.match(r.text, /Chưa kết luận: 2 SP Shopee báo đã xoá nhưng vẫn còn hiện — bấm "Xác nhận lại lần xoá trước" sau vài phút/);
  assert.doesNotMatch(r.text, /✓ Đã xoá/);
  assert.equal(state.results.length, 1);
  assert.deepEqual(plain([state.results[0].verified, state.results[0].deletedItemIds, state.results[0].notDeletedItemIds]), [false, [], []]);
  assert.deepEqual(plain(state.results[0].attemptedItemIds), items);
  assert.match(state.results[0].message, /chưa kết luận: 2 SP Shopee báo đã xoá nhưng vẫn còn hiện/);
  assert.equal(state.hub.status, "unconfirmed");
  await settle();
  assert.equal((await call({ type: "SELLER_DELLIVE_STATUS" })).unconfirmed.count, 25);
  assert.equal(el(".lunc").hidden, false);
});

test("S4: pending trả 409 (cảnh báo dữ liệu / đổi ghép shop) hay lỗi → nút 'Xác nhận lại lần xoá trước' VẪN hiện khi Hub có yêu cầu unconfirmed (hỏi độc lập); hỏi unconfirmed lỗi thì giữ trạng thái cũ", async () => {
  const unconfirmed = { requestId: 4, shopId: 7, createdAt: "2026-11-27T01:00:00Z", attemptedItemIds: ids(6) };
  const { state, call, el } = setup({ live: ids(5), hub: { requestId: 5, shopId: 7, items: ids(5), excluded: [], error: "Hub CHẶN xoá vì dữ liệu bán hàng đang có cảnh báo: Không có đơn 9 ngày", unconfirmed } });
  await settle();
  const st = await call({ type: "SELLER_DELLIVE_STATUS" });
  assert.equal(st.request.state, "error");                                        // pending bị chặn
  assert.match(st.request.error, /Không có đơn 9 ngày/);
  assert.deepEqual(plain([st.unconfirmed.requestId, st.unconfirmed.count]), [4, 6]);   // nhưng unconfirmed vẫn được hỏi và hiện
  assert.equal(el(".lunc").hidden, false);
  assert.equal(el(".lblock").hidden, false);
  assert.ok(state.unconfirmedCalls >= 1);
  // Hỏi unconfirmed lỗi thì KHÔNG tự ẩn nút (không biết): giữ nguyên
  state.hub.unconfirmedError = "Hub tạm lỗi (HTTP 503)";
  const chk = await call({ type: "SELLER_DELLIVE_CHECK" });
  assert.deepEqual(plain([chk.unconfirmed.requestId]), [4]);
  // Hub xác nhận KHÔNG còn unconfirmed → nút ẩn
  state.hub.unconfirmedError = null;
  state.hub.unconfirmed = null;
  const chk2 = await call({ type: "SELLER_DELLIVE_CHECK" });
  assert.equal(chk2.unconfirmed, null);
  assert.equal(el(".lunc").hidden, true);
});

test("T4 (content): lô Shopee trả 504 mà id còn hiện → chữ báo KHÔNG nói 'chắc chắn chưa xoá'; Hub nhận verified:false; còn Shopee từ chối rõ (code ≠ 0) → verified:true + notDeleted", async () => {
  const items = ids(45);
  const mk = (deleteReply) => setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, deleteReply });
  const unclear = mk((n) => (n === 2 ? { status: 504, json: {} } : null));
  const p1 = await unclear.prepare();
  const r1 = await unclear.confirm(p1, "45");
  assert.match(r1.text, /Chưa kết luận: 20 SP Shopee báo đã xoá nhưng vẫn còn hiện — bấm "Xác nhận lại lần xoá trước" sau vài phút/);
  assert.match(r1.text, /chắc chắn chưa xoá \(lô Shopee TỪ CHỐI rõ: code khác 0 \/ 429 \/ 403\): 0/);
  assert.deepEqual(plain([unclear.state.results[0].verified, unclear.state.results[0].deletedItemIds, unclear.state.results[0].notDeletedItemIds]), [false, [], []]);
  assert.equal(unclear.state.posts.length, 2);
  const clear = mk((n) => (n === 2 ? { status: 200, json: { code: 7, message: "busy" } } : null));
  const p2 = await clear.prepare();
  const r2 = await clear.confirm(p2, "45");
  assert.doesNotMatch(r2.text, /Chưa kết luận/);
  assert.deepEqual(plain([clear.state.results[0].verified, clear.state.results[0].notDeletedItemIds.length, clear.state.results[0].deletedItemIds.length]), [true, 20, 20]);
});
