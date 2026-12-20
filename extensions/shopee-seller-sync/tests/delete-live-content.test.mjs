// content.js chạy NGUYÊN trong vm (DOM / chrome / fetch / cầu nối giả) cho luồng "Xoá SP theo yêu cầu app" (GĐ15 đợt 2): hỏi Hub → kế hoạch (planId) → gõ số → xoá theo lô QUA CẦU NỐI
// → đọc lại live → BÁO KẾT QUẢ LÊN HUB TRƯỚC → rồi mới đồng bộ lại; kết quả không báo được thì nói rõ; khoá chung giữa các tab; Dừng / Huỷ; yêu cầu bị thay giữa chừng; shop lệch.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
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

// confirmedCount: mặc định = số SP của yêu cầu (Product Man đã gõ đủ → đường MỘT CHẠM); `null` = Hub không có số (yêu cầu cũ) → trường bị bỏ; số khác = đúng số đó.
const confirmedOf = (hub) => (hub.confirmedCount === undefined ? hub.items.length : hub.confirmedCount);
const hubJson = (hub) => ({
  ...(hub.mode === undefined ? {} : { mode: hub.mode }),
  ...(confirmedOf(hub) === null ? {} : { confirmedCount: confirmedOf(hub) }),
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
  resultResponse = null, stubborn = new Set(), failLiveReadAfterPost = false, queuedAtStart = 0, drafts = [], deleteReply = null, sessionData = null, pushResult = null, reloadable = true, holdTimers = false,
} = {}) => {
  const state = { timers: new Map(), timerSeq: 0, session: new Map(sessionData ?? []), events: [], reloads: 0, live: [...live], drafts: [...drafts], failLive: failLiveReadAfterPost, hub: { ...hub }, shopId, posts: [], sent: [], results: [], hubCalls: 0, listener: null, logs: [], queued: queuedAtStart, syncs: 0 };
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
    // holdTimers: giữ hẹn giờ tải lại (đúng 1500 ms) để test tự kích (fireTimers) — kiểm nhánh "lúc hẹn giờ lại bận" và việc chỉ giữ MỘT hẹn giờ; còn lại chạy ngay như cũ.
    setTimeout: (f, ms) => {
      if (holdTimers && ms === 1500) { const id = ++state.timerSeq; state.timers.set(id, f); return id; }
      if (ms >= 2_500 && !(ms >= 5_000 && ms <= 10_000)) return realSetTimeout(f, ms);
      f(); return 0;
    },
    clearTimeout: (h) => { state.timers.delete(h); realClearTimeout(h); },
    setInterval: () => 1, clearInterval: () => {},
    fetch: (url, init) => fetchImpl(url, init, "isolated"),
    navigator: { clipboard: { writeText: async () => {} } },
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
            case "SELLER_APP_MODE": return { quiet: false };                            // Brave thường: background trả đúng khuôn { quiet: boolean } (không đúng khuôn ⇒ content bỏ lượt tự kiểm)
            case "SELLER_SYNC_COOKIES": return { cds: "cds-abc", shopUserId: "5" };
            case "SELLER_SYNC_PUSH": state.syncs++; if (gates.push) await gates.push; return pushResult ?? { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_LOCK_ACQUIRE": state.lockKinds = [...(state.lockKinds ?? []), msg.kind]; return lock.acquire({ owner: tabId, kind: msg.kind });
            case "SELLER_LOCK_HEARTBEAT": return { ok: await lock.heartbeat(msg.token) };
            case "SELLER_LOCK_RELEASE": { const r = { ok: await lock.release(msg.token) }; state.events.push("lock-release"); return r; }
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
              return { ok: true, current: { requestId: state.hub.requestId, shopId: state.hub.shopId, status: state.hub.status ?? (state.hub.none ? "done" : "pending"), ...(state.hub.mode === undefined ? {} : { mode: state.hub.mode }), ...(confirmedOf(state.hub) === null ? {} : { confirmedCount: confirmedOf(state.hub) }) } };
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
    w.location = Object.assign(w.location ?? {}, { origin: SC_ORIGIN });   // giữ location.reload giả của harness (đợt 2c)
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
  const call = (msg) => new Promise((resolve) => { state.listener(msg, {}, (r) => { state.events.push("response"); resolve(r); }); });
  const prepare = () => call({ type: "SELLER_DELLIVE_PREPARE" });
  // Từ 09/12/2026 KHÔNG còn gõ số: xác nhận chỉ mang planId (tham số thứ hai của các lời gọi cũ bị bỏ qua).
  const confirm = (prep) => call({ type: "SELLER_DELLIVE_CONFIRM", planId: prep.summary.planId });
  return { state, call, prepare, confirm, el: dom.el, lock };
};

const standard = (n = 45, extra = {}) => {
  const items = ids(n);
  return setup({ live: [...items, ...ids(20, 900_000_000_000)], hub: { requestId: 5, shopId: 7, items, excluded: ids(3, 100) }, ...extra });
};

test("luồng đầy đủ: Hub có yêu cầu → prepare (kế hoạch) → kế hoạch lạ không xoá → bấm Xác nhận xoá QUA CẦU NỐI → đọc lại → BÁO HUB TRƯỚC → rồi mới đồng bộ lại", async () => {
  const { state, call, prepare, confirm } = standard(45, { reloadable: false });   // không tải lại: test còn thao tác tiếp trên cùng trang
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
  assert.match(prep.summary.text, /KHÔNG hoàn tác được\. Bấm "Xác nhận" để xoá 45 SP/);
  assert.doesNotMatch(prep.summary.text, /[Gg]õ /);                                  // không còn bắt gõ số
  assert.equal(state.posts.length, 0);

  const wrong = await call({ type: "SELLER_DELLIVE_CONFIRM", planId: "p999-x" });   // xác nhận gắn với ĐÚNG kế hoạch đang hiện: planId lạ → từ chối
  assert.equal(wrong.ok, false);
  assert.equal(wrong.stalePlan, true);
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
  assert.deepEqual(plain(state.lockKinds), ["deleteLive"]);                        // khoá chung giữa các tab, nhãn riêng (lần từ chối planId lạ chưa giữ khoá)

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
  assert.equal((await call({ type: "SELLER_DELLIVE_CONFIRM", planId: prep.summary.planId })).ok, false);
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
  const stale = await call({ type: "SELLER_DELLIVE_CONFIRM", planId: "p999-x" });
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

test("nút nổi: khối 'Xoá SP theo yêu cầu app' chỉ hiện khi Hub có yêu cầu; Xoá các SP đã chọn → panel tóm tắt; Xác nhận xoá + panel ẩn (không có ô gõ số)", async () => {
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
  assert.equal(state.posts.length, 0);                                            // mới hiện tóm tắt: chưa xoá gì
  await el(".lgo").click();                                                       // bấm Xác nhận (không gõ gì)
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

test("2b (content): tóm tắt / nút nổi ghi rõ chế độ — manual: 'Xoá THỦ CÔNG theo yêu cầu app (không kiểm số bán)' + cảnh báo SP bán chạy cũng bị xoá; unsold / thiếu mode: 'Xoá SP không bán được theo yêu cầu app'; mode lạ → từ chối", async () => {
  const items = ids(12);
  const mk = (mode) => setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [], ...(mode === undefined ? {} : { mode }) } });
  const manual = mk("manual");
  await settle();
  assert.match(manual.el(".lreqtxt").textContent, /App yêu cầu xoá 12 SP của shop7 \(shop_id 7\) — thủ công/);
  const prep = await manual.prepare();
  assert.equal(prep.summary.mode, "manual");
  assert.match(prep.summary.text, /^Xoá THỦ CÔNG theo yêu cầu app \(không kiểm số bán\)\./);
  assert.match(prep.summary.text, /Hub KHÔNG kiểm số liệu bán — SP đang bán chạy cũng sẽ bị xoá/);
  assert.match(prep.summary.text, /sẽ xoá 12 SP đang bán/);
  assert.match(prep.summary.text, /Bấm "Xác nhận" để xoá 12 SP/);                   // chế độ thủ công cũng chỉ bấm Xác nhận (số đã gõ ở Product Man)
  await manual.el(".lview").click();
  assert.match(manual.el(".lsum").textContent, /Xoá THỦ CÔNG theo yêu cầu app \(không kiểm số bán\)/);
  const prep2 = await manual.prepare();                                             // bấm "Xoá các SP đã chọn" ở nút nổi đã đọc lại kế hoạch mới (planId mới)
  const stale = await manual.confirm(prep);                                         // kế hoạch cũ (planId cũ) bị từ chối
  assert.equal(stale.stalePlan, true);
  const done = await manual.confirm(prep2);
  assert.equal(done.ok, true, done.text);
  assert.deepEqual(plain(manual.state.results[0].deletedItemIds), items);

  for (const mode of ["unsold", undefined]) {
    const s = mk(mode);
    const p = await s.prepare();
    assert.equal(p.summary.mode, "unsold");
    assert.match(p.summary.text, /^Xoá SP không bán được theo yêu cầu app\./);
    assert.doesNotMatch(p.summary.text, /THỦ CÔNG/);
    await settle();
    assert.equal((await s.call({ type: "SELLER_DELLIVE_STATUS" })).request.mode, "unsold");
  }

  const bad = mk("anything-else");
  await settle();
  const r = await bad.prepare();
  assert.equal(r.ok, false);
  assert.match(r.error, /chế độ xoá lạ/);
  assert.equal(bad.state.posts.length, 0);
  const st = await bad.call({ type: "SELLER_DELLIVE_STATUS" });
  assert.equal(st.request.state, "error");
  assert.equal(bad.el(".lreq").hidden, true);                                       // không có nút "Xoá các SP đã chọn" cho yêu cầu không hiểu
});

test("2b (content): Hub đổi chế độ yêu cầu giữa hai lô → dừng, báo lý do, báo Hub phần đã xoá thật", async () => {
  let release;
  const gate = new Promise((r) => { release = r; });
  const items = ids(45);
  const { state, prepare, confirm } = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [], mode: "manual" }, gates: { post: gate } });
  const prep = await prepare();
  const running = confirm(prep, "45");
  await settle();
  state.hub.mode = "unsold";
  release();
  const r = await running;
  assert.equal(state.posts.length, 1);
  assert.match(r.text, /chế độ lúc xác nhận: manual, Hub đang có: unsold/);
  assert.equal(state.results[0].verified, true);
});

test("N2 (content): lý do 'bị Hub loại' khớp chế độ — manual: 'không còn trên Hub / đã mất / không còn đang bán' (không nhắc đơn mới); unsold: 'đã có đơn mới / không còn đủ điều kiện'", async () => {
  const items = ids(12);
  const mk = (mode) => setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: ids(3, 100), mode } });
  const manual = await mk("manual").prepare();
  assert.match(manual.summary.text, /3 SP bị Hub loại \(không còn trên Hub \/ đã mất \/ không còn đang bán\): sold-recently ×3/);
  assert.doesNotMatch(manual.summary.text, /đã có đơn mới/);
  const unsold = await mk("unsold").prepare();
  assert.match(unsold.summary.text, /3 SP bị Hub loại \(đã có đơn mới \/ không còn đủ điều kiện\)/);
  assert.doesNotMatch(unsold.summary.text, /không còn trên Hub/);
});

// ══ Đợt 2c: tải lại trang sau thao tác THÀNH CÔNG ═══════════════════════════════════════════════════════════════════════════════════
const NOTE_KEY = "shopeeSellerSyncLastResult";
const lastNote = (raw) => { const v = JSON.parse(raw); return v.items[v.items.length - 1]; };   // chữ lưu qua tải lại: { items: [{ text, op, at }] } — mục mới nhất

const order = (state, from) => state.events.slice(from).filter((e) => ["lock-release", "response", "storage-set", "reload"].includes(e));

test("2c: Đồng bộ SP ok qua tin nhắn của popup → nhả khoá → trả lời (reloading:true) → lưu kết quả → tải lại (đúng thứ tự); qua nút nổi (không có sendResponse) cũng tải lại", async () => {
  const { state, call, el } = standard(5);
  await settle();
  const from = state.events.length;
  const r = await call({ type: "SELLER_SYNC_RUN" });
  assert.equal(r.ok, true, r.text);
  assert.equal(r.reloading, true);
  assert.deepEqual(order(state, from), ["lock-release", "response", "storage-set", "reload"]);
  const saved = lastNote(state.session.get(NOTE_KEY));
  assert.deepEqual([saved.text, saved.op], [r.text, "sync"]);
  assert.ok(Math.abs(Date.now() - saved.at) < 5000);                                // kèm thời điểm
  assert.equal(state.reloads, 1);
  // nút nổi (setup riêng: sau lần tải lại đầu trang đang tải lại nên thao tác kế tiếp bị từ chối — N2)
  const fl = standard(5);
  await settle();
  const from2 = fl.state.events.length;
  await fl.el(".sync").click();
  assert.deepEqual(order(fl.state, from2), ["lock-release", "storage-set", "reload"]);   // không có popup → không có response
  assert.equal(fl.state.reloads, 1);
  void el;
});

test("2c: Đồng bộ SP lỗi (Hub từ chối) → KHÔNG tải lại, không lưu chữ", async () => {
  const { state, call } = setup({ live: ids(5), hub: { requestId: 5, shopId: 7, items: ids(5), excluded: [], none: true }, pushResult: { kind: "temp", reason: "Hub tạm lỗi (HTTP 503)" } });
  await settle();
  const r = await call({ type: "SELLER_SYNC_RUN" });
  assert.equal(r.ok, false);
  assert.equal(r.reloading, undefined);
  assert.equal(state.reloads, 0);
  assert.equal(state.session.has(NOTE_KEY), false);
});

test("2c: xoá SP theo yêu cầu app THÀNH CÔNG (verified:true, đã báo Hub ok, đồng bộ ok) → tải lại đúng thứ tự (nhả khoá, trả lời, lưu, tải lại)", async () => {
  const items = ids(12);
  const { state, call, prepare, confirm } = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [], mode: "manual" } });
  const prep = await prepare();
  assert.equal(state.reloads, 0);                                                   // chỉ chuẩn bị
  const wrong = await call({ type: "SELLER_DELLIVE_CONFIRM", planId: "p999-x" });
  assert.equal(wrong.reloading, undefined);                                         // kế hoạch lạ: bị từ chối, không tải lại
  assert.equal(state.reloads, 0);
  const from = state.events.length;
  const r = await call({ type: "SELLER_DELLIVE_CONFIRM", planId: prep.summary.planId });
  assert.equal(r.ok, true, r.text);
  assert.equal(r.reloading, true);
  assert.deepEqual(order(state, from), ["lock-release", "response", "storage-set", "reload"]);
  assert.equal(state.results.length, 1);
  assert.equal(state.results[0].verified, true);
  const saved = lastNote(state.session.get(NOTE_KEY));
  assert.deepEqual([saved.text, saved.op], [r.text, "deleteLive"]);
  assert.match(saved.text, /Đã xoá 12\/12 SP/);
  assert.equal(state.reloads, 1);
});

test("2c: xoá SP theo yêu cầu app KHÔNG tải lại khi: chưa xác nhận (verified:false) / Dừng / chưa báo được Hub / đồng bộ hỏng / Huỷ", async () => {
  const items = ids(45);
  const mk = (extra = {}) => setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, ...extra });
  const cases = [
    ["unverified (đọc lại hỏng)", mk({ failLiveReadAfterPost: true })],
    ["chưa báo được Hub", mk({ resultResponse: () => ({ ok: false, queued: true, reason: "Hub tạm lỗi", queuedResults: 1 }) })],
    ["đồng bộ sau đó hỏng", mk({ pushResult: { kind: "temp", reason: "Hub tạm lỗi (HTTP 503)" } })],
  ];
  for (const [name, t] of cases) {
    const prep = await t.prepare();
    const r = await t.confirm(prep, String(prep.summary.count));
    assert.equal(r.reloading, undefined, name);
    assert.equal(t.state.reloads, 0, name);
    assert.equal(t.state.session.has(NOTE_KEY), false, name);
  }
  // Dừng: bấm Dừng trong lúc lô 1 đang gửi
  let release;
  const gate = new Promise((res) => { release = res; });
  const s = mk({ gates: { post: gate } });
  const prep = await s.prepare();
  const running = s.confirm(prep, "45");
  await settle();
  await s.call({ type: "SELLER_DELLIVE_STOP" });
  release();
  const stopped = await running;
  assert.equal(stopped.stopped, true);
  assert.equal(stopped.reloading, undefined);
  assert.equal(s.state.reloads, 0);
  // Huỷ (chưa xoá)
  const c = mk();
  await c.prepare();
  await c.call({ type: "SELLER_DELLIVE_CANCEL" });
  assert.equal(c.state.reloads, 0);
});

test("2c: có kế hoạch KHÁC đang chờ xác nhận thì thao tác khác xong cũng không tải lại (không làm mất kế hoạch); bận (lượt khác đang chạy) → từ chối, không tải lại", async () => {
  const items = ids(12);
  const { state, call, prepare } = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] } });
  await prepare();                                                                  // kế hoạch xoá SP đang chờ gõ số
  const r = await call({ type: "SELLER_SYNC_RUN" });
  assert.equal(r.ok, true, r.text);                                                 // đồng bộ vẫn ok
  assert.equal(r.reloading, undefined);                                             // nhưng không tải lại: sẽ mất kế hoạch đang chờ
  assert.equal(state.reloads, 0);
  assert.equal(state.session.has(NOTE_KEY), false);
  assert.equal((await call({ type: "SELLER_DELLIVE_STATUS" })).pending.count, 12);   // kế hoạch còn nguyên
  let release;
  const gate = new Promise((res) => { release = res; });
  const busy = setup({ live: ids(45), hub: { requestId: 5, shopId: 7, items: ids(45), excluded: [] }, gates: { post: gate } });
  const prep = await busy.prepare();
  const running = busy.confirm(prep, "45");
  await settle();
  const refused = await busy.call({ type: "SELLER_SYNC_RUN" });
  assert.equal(refused.ok, false);
  assert.equal(refused.reloading, undefined);
  assert.equal(busy.state.reloads, 0);
  await busy.call({ type: "SELLER_DELLIVE_STOP" });
  release();
  await running;
});

test("2c: 'Xác nhận lại lần xoá trước' verified:true + báo Hub ok + đồng bộ ok → tải lại; đọc lại vẫn hỏng → không", async () => {
  const items = ids(25);
  const { state, call, prepare, confirm } = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, failLiveReadAfterPost: true });
  const prep = await prepare();
  const first = await confirm(prep, "25");
  assert.equal(first.reloading, undefined);                                         // lượt xoá ra unverified → không tải lại
  assert.equal(state.reloads, 0);
  await settle();
  const bad = await call({ type: "SELLER_DELLIVE_RECONFIRM" });                     // vẫn mất mạng
  assert.equal(bad.ok, false);
  assert.equal(bad.reloading, undefined);
  assert.equal(state.reloads, 0);
  state.failLive = false;
  const from = state.events.length;
  const done = await call({ type: "SELLER_DELLIVE_RECONFIRM" });
  assert.equal(done.ok, true, done.text);
  assert.equal(done.reloading, true);
  assert.deepEqual(order(state, from), ["lock-release", "response", "storage-set", "reload"]);
  assert.equal(lastNote(state.session.get(NOTE_KEY)).op, "reconfirm");
  assert.equal(state.reloads, 1);
});

test("2c: nút nổi 'Xác nhận lại lần xoá trước' xong cũng tải lại (không có popup); sau tải lại hiện lại kết quả kèm '(đã tải lại trang)' rồi xoá, quá 2 phút thì bỏ; vào trang KHÔNG tự chạy gì", async () => {
  const items = ids(25);
  const t = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, failLiveReadAfterPost: true });
  const prep = await t.prepare();
  await t.confirm(prep, "25");
  await settle();
  t.state.failLive = false;
  await t.el(".lreconf").click();
  assert.equal(t.state.reloads, 1);
  const savedText = lastNote(t.state.session.get(NOTE_KEY)).text;
  // Mô phỏng trang vừa tải lại: content dựng mới, sessionStorage còn chữ vừa lưu
  const after = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [], none: true }, sessionData: [[NOTE_KEY, t.state.session.get(NOTE_KEY)]] });
  assert.equal(after.el(".note").textContent, `${savedText}\n(đã tải lại trang)`);
  assert.equal(after.state.session.has(NOTE_KEY), false);                           // hiện xong thì xoá
  await settle();
  assert.equal(after.state.reloads, 0);                                             // không vòng lặp
  assert.equal(after.state.posts.length, 0);
  assert.equal(after.state.syncs, 0);
  assert.equal(after.state.lockKinds, undefined);                                   // không tự lấy khoá = không tự chạy thao tác nào
  const old = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [], none: true }, sessionData: [[NOTE_KEY, JSON.stringify({ text: "cũ", op: "sync", at: Date.now() - 121_000 })]] });
  assert.equal(old.el(".note").textContent, "");
  assert.equal(old.state.session.has(NOTE_KEY), false);
});

test("2c: bố trí nút nổi (dock giữa đỉnh trang) — hàng nút Đồng bộ → Bản nháp → Video → (vạch) → Xoá ở ĐỈNH, khối 'Yêu cầu từ app' + panel + ô kết quả xếp chồng PHÍA DƯỚI; khối yêu cầu ẩn khi không có việc", async () => {
  const src = readSrc(fileURLToPath(new URL("../content.js", import.meta.url)));
  const htmlAt = src.indexOf('<div class="dock">');
  const htmlEnd = src.indexOf('button = root.querySelector(".sync");');
  assert.ok(htmlAt >= 0 && htmlEnd > htmlAt, "không thấy khối HTML nút nổi trong content.js");
  const html = src.slice(htmlAt, htmlEnd);
  const at = (needle) => { const i = html.indexOf(needle); assert.ok(i >= 0, needle); return i; };
  const bar = at('class="bar"');
  const lblock = at('lblock');
  const reqTitle = at("Yêu cầu từ app");
  const note = at('class="note"');
  const sync = at('class="sync"');
  const pub = at('class="ok pub"');
  const vbtn = at('class="vid vbtn"');
  const vsep = at('class="vsep"');
  const del = at('class="danger del"');
  assert.ok(bar < lblock && lblock < reqTitle && reqTitle < note, "khối yêu cầu + ô kết quả phải nằm DƯỚI hàng nút");
  assert.ok(bar < sync && sync < pub && pub < vbtn && vbtn < vsep && vsep < del, "sai thứ tự hàng nút");
  for (const cls of ["lview", "lreconf", "lwarn", "lpanel", "lstop"]) {
    const i = html.indexOf(cls);
    assert.ok(i > lblock && i > bar, `${cls} phải nằm trong khối Yêu cầu từ app, phía dưới hàng nút`);
  }
  const idle = setup({ live: ids(3), hub: { requestId: 5, shopId: 7, items: ids(3), excluded: [], none: true } });
  await settle();
  assert.equal(idle.el(".lblock").hidden, true);                                    // không có việc → ẩn cả khối
});

test("2c nút nổi: 'Xoá SP' theo yêu cầu app (.lgo) thành công → nhả khoá → lưu → tải lại; unverified / Dừng / chưa báo được Hub / Huỷ → không", async () => {
  const items = ids(12);
  const ok = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [], mode: "manual" } });
  await settle();
  await ok.el(".lview").click();                                                    // Xoá các SP đã chọn → panel tóm tắt (chưa xoá gì)
  assert.equal(ok.state.reloads, 0);
  assert.equal(ok.state.posts.length, 0);
  const from = ok.state.events.length;
  await ok.el(".lgo").click();
  assert.deepEqual(order(ok.state, from), ["lock-release", "storage-set", "reload"]);   // không có popup → không có response
  assert.equal(ok.state.reloads, 1);
  assert.equal(lastNote(ok.state.session.get(NOTE_KEY)).op, "deleteLive");

  const mk = (extra = {}) => setup({ live: ids(45), hub: { requestId: 5, shopId: 7, items: ids(45), excluded: [] }, ...extra });
  const bad = [
    ["unverified (đọc lại hỏng)", mk({ failLiveReadAfterPost: true })],
    ["chưa báo được Hub", mk({ resultResponse: () => ({ ok: false, queued: true, reason: "Hub tạm lỗi", queuedResults: 1 }) })],
    ["đồng bộ sau đó hỏng", mk({ pushResult: { kind: "temp", reason: "Hub tạm lỗi (HTTP 503)" } })],
  ];
  for (const [name, t] of bad) {
    await settle();
    await t.el(".lview").click();
    await t.el(".lgo").click();
    assert.equal(t.state.reloads, 0, name);
    assert.equal(t.state.session.has(NOTE_KEY), false, name);
  }
  // Dừng bằng nút .lstop trong lúc lô 1 đang gửi
  let release;
  const gate = new Promise((res) => { release = res; });
  const s = mk({ gates: { post: gate } });
  await settle();
  await s.el(".lview").click();
  const running = s.el(".lgo").click();
  await settle();
  await s.el(".lstop").click();
  release();
  await running;
  assert.equal(s.state.posts.length, 1);
  assert.equal(s.state.reloads, 0);
  // Huỷ
  const c = mk();
  await settle();
  await c.el(".lview").click();
  await c.el(".lcancel").click();
  assert.equal(c.state.reloads, 0);
});

// ══ Vòng sửa 2c (V1, N1, N2, N4) ══════════════════════════════════════════════════════════════════════════════════════════════════
const fireTimers = async (state) => { const fns = [...state.timers.values()]; state.timers.clear(); for (const f of fns) f(); await settle(); };
const noteItems = (state) => (state.session.has(NOTE_KEY) ? JSON.parse(state.session.get(NOTE_KEY)).items : []);
const SYNC = { type: "SELLER_SYNC_RUN" };

test("V1: hẹn giờ 1500 ms được GIỮ rồi tự kích — không vướng gì thì tải lại (chữ giữ nguyên); bận lúc hẹn giờ → bỏ tải lại + xoá chữ lưu; có kế hoạch chờ lúc hẹn giờ → bỏ + xoá chữ (kế hoạch còn nguyên)", async () => {
  // đối chứng: không vướng gì
  const ctl = standard(5, { holdTimers: true });
  await settle();
  const a = await ctl.call(SYNC);
  assert.equal(a.reloading, true);
  assert.equal(ctl.state.timers.size, 1);                                          // hẹn giờ đang chờ, CHƯA tải lại
  assert.equal(ctl.state.reloads, 0);
  assert.equal(noteItems(ctl.state).length, 1);
  await fireTimers(ctl.state);
  assert.equal(ctl.state.reloads, 1);
  assert.equal(noteItems(ctl.state).length, 1);                                    // tải lại thật: chữ ở lại cho trang sau hiện

  // bận lúc hẹn giờ: một lượt Đồng bộ khác đang chạy (treo ở bước gửi Hub)
  const gates = {};
  const busy = standard(5, { holdTimers: true, gates });
  await settle();
  await busy.call(SYNC);
  assert.equal(busy.state.timers.size, 1);
  let release;
  gates.push = new Promise((r) => { release = r; });
  const running = busy.call(SYNC);
  await settle();
  await fireTimers(busy.state);                                                    // hẹn giờ của lượt trước kích khi lượt này đang chạy
  assert.equal(busy.state.reloads, 0);
  assert.equal(busy.state.session.has(NOTE_KEY), false);                           // bỏ cả chữ đã lưu
  release();
  const second = await running;
  assert.equal(second.reloading, true);                                            // lượt sau xong riêng → hẹn giờ mới
  assert.equal(busy.state.timers.size, 1);
  await fireTimers(busy.state);
  assert.equal(busy.state.reloads, 1);

  // có kế hoạch chờ xác nhận lúc hẹn giờ
  const items = ids(12);
  const plan = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, holdTimers: true });
  await settle();
  const s = await plan.call(SYNC);
  assert.equal(s.reloading, true);
  const prep = await plan.prepare();                                               // kế hoạch xoá SP đang chờ gõ số
  assert.equal(prep.ok, true);
  await fireTimers(plan.state);
  assert.equal(plan.state.reloads, 0);
  assert.equal(plan.state.session.has(NOTE_KEY), false);
  assert.equal((await plan.call({ type: "SELLER_DELLIVE_STATUS" })).pending.count, 12);   // kế hoạch còn nguyên
});

test("N1: hai thao tác trong 1,5 giây → chỉ MỘT hẹn giờ (cái cũ bị huỷ), chữ NỐI (tối đa 3 kết quả gần nhất), sau tải lại hiện cả hai; hẹn giờ gặp bận chỉ xoá chữ của mình, không xoá chữ khác", async () => {
  const t = standard(5, { holdTimers: true });
  await settle();
  await t.call(SYNC);
  assert.equal(t.state.timers.size, 1);
  await t.call(SYNC);                                                              // thao tác thứ hai trước khi hẹn giờ thứ nhất kích
  assert.equal(t.state.timers.size, 1);                                            // hẹn giờ cũ đã bị huỷ: chỉ còn một
  assert.equal(noteItems(t.state).length, 2);                                      // chữ nối, không đè
  assert.ok(noteItems(t.state).every((i) => i.op === "sync" && i.text.length > 0));
  await fireTimers(t.state);
  assert.equal(t.state.reloads, 1);                                                // đúng MỘT lần tải lại
  // sau tải lại hiện cả hai kết quả (mỗi cái một đoạn) kèm "(đã tải lại trang)"
  const raw = t.state.session.get(NOTE_KEY);
  const after = setup({ live: ids(5), hub: { requestId: 5, shopId: 7, items: ids(5), excluded: [], none: true }, sessionData: [[NOTE_KEY, raw]] });
  const texts = noteItems(t.state).map((i) => i.text);
  assert.equal(after.el(".note").textContent, texts.join("\n\n") + "\n(đã tải lại trang)");
  assert.equal(after.state.session.has(NOTE_KEY), false);

  // giữ tối đa 3 kết quả gần nhất
  const many = standard(5, { holdTimers: true });
  await settle();
  for (let i = 0; i < 5; i++) await many.call(SYNC);
  assert.equal(many.state.timers.size, 1);
  assert.equal(noteItems(many.state).length, 3);

  // hẹn giờ gặp bận: chỉ xoá chữ CỦA MÌNH (A + B của chuỗi hẹn giờ này); mục khác (không do chuỗi này lưu) giữ nguyên
  const items = ids(12);
  const own = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, holdTimers: true });
  await settle();
  own.state.session.set(NOTE_KEY, JSON.stringify({ items: [{ text: "KẾT QUẢ KHÁC", op: "sync", at: Date.now() - 1000 }] }));
  await own.call(SYNC);                                                            // A
  await own.call(SYNC);                                                            // B (huỷ hẹn giờ của A)
  assert.equal(own.state.timers.size, 1);
  assert.equal(noteItems(own.state).length, 3);                                    // KHÁC + A + B
  await own.prepare();                                                             // kế hoạch chờ → hẹn giờ sẽ bỏ
  await fireTimers(own.state);
  assert.equal(own.state.reloads, 0);
  assert.deepEqual(noteItems(own.state).map((i) => i.text), ["KẾT QUẢ KHÁC"]);     // A và B (của chuỗi này) bị xoá; chữ khác còn nguyên
});

test("N2: sau khi ĐÃ gọi tải lại, mọi thao tác (chạy / chuẩn bị / xác nhận / xác nhận lại — từ popup lẫn nút nổi) bị từ chối NGAY, không lấy khoá, không gửi gì; đọc trạng thái / Dừng / Huỷ vẫn dùng được; chưa tải lại được thì chưa chặn", async () => {
  const items = ids(12);
  const t = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, holdTimers: true });
  await settle();
  const prep = await t.prepare();
  await t.call({ type: "SELLER_DELLIVE_CANCEL" });                                 // bỏ kế hoạch để sync không bị chặn bởi kế hoạch chờ
  assert.equal((await t.call(SYNC)).reloading, true);
  const locksBefore = (t.state.lockKinds ?? []).length;
  const syncsBefore = t.state.syncs;
  const sentBefore = t.state.sent.length;
  assert.equal(t.state.reloads, 0);
  // chưa tải lại (hẹn giờ chưa kích): thao tác khác còn dùng được → đối chứng bằng một lần "chuẩn bị"
  assert.equal((await t.call({ type: "SELLER_DELLIVE_PREPARE" })).ok, true);
  await t.call({ type: "SELLER_DELLIVE_CANCEL" });
  await fireTimers(t.state);                                                       // ĐÃ tải lại
  assert.equal(t.state.reloads, 1);
  const refused = [
    ["SELLER_SYNC_RUN", {}], ["SELLER_DELETE_PREPARE", {}], ["SELLER_PUBLISH_PREPARE", {}], ["SELLER_DELLIVE_PREPARE", {}],
    ["SELLER_DELETE_CONFIRM", { typed: "1", planId: "p1-x" }], ["SELLER_PUBLISH_CONFIRM", { planId: "p1-x" }], ["SELLER_DELLIVE_CONFIRM", { planId: prep.summary.planId }], ["SELLER_DELLIVE_RECONFIRM", {}],
  ];
  const lockMark = (t.state.lockKinds ?? []).length;
  const sentMark = t.state.sent.length;
  for (const [type, extra] of refused) {
    const r = await t.call({ type, ...extra });
    assert.equal(r.ok, false, type);
    assert.match(r.error ?? r.text, /Trang đang tải lại/, type);
    assert.equal(r.reloading, undefined, type);
  }
  await t.el(".sync").click();                                                     // nút nổi cũng bị từ chối
  assert.match(t.el(".note").textContent, /Trang đang tải lại/);
  assert.equal((t.state.lockKinds ?? []).length, lockMark);                        // KHÔNG lấy khoá
  assert.equal(t.state.sent.slice(sentMark).filter((m) => m.startsWith("SELLER_LOCK") || m === "SELLER_SYNC_PUSH" || m === "SELLER_SYNC_COOKIES").length, 0);   // không gửi gì
  assert.equal(t.state.posts.length, 0);
  assert.equal(t.state.reloads, 1);                                                // và không tải lại thêm
  assert.equal((await t.call({ type: "SELLER_DELLIVE_STATUS" })).running, false);  // chỉ đọc trạng thái vẫn được
  assert.equal((await t.call({ type: "SELLER_DELLIVE_STOP" })).ok, false);
  void locksBefore; void syncsBefore; void sentBefore;

  // lệnh tải lại không gọi được (vd location.reload không có) thì KHÔNG đặt cờ: thao tác vẫn chạy
  const bad = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, holdTimers: true, reloadable: false });
  await settle();
  await bad.call(SYNC);
  await fireTimers(bad.state);
  assert.equal(bad.state.reloads, 0);
  assert.equal((await bad.call(SYNC)).ok, true);
});

test("N4: 'Xác nhận lại' kết luận dứt khoát (verified:true) nhưng còn id chưa xoá → báo Hub, đồng bộ, KHÔNG tải lại, chữ kết quả ở lại", async () => {
  const items = ids(25);
  const t = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, failLiveReadAfterPost: true });
  const prep = await t.prepare();
  await t.confirm(prep, "25");
  await settle();
  t.state.failLive = false;
  t.state.live.push(items[0], items[1], items[2]);                                 // 3 SP vẫn còn trên Shopee
  const r = await t.call({ type: "SELLER_DELLIVE_RECONFIRM" });
  assert.equal(r.ok, true, r.text);
  assert.match(r.text, /đã xoá 22, còn 3 trên Shopee/);
  assert.equal(t.state.results.at(-1).verified, true);
  assert.equal(t.state.results.at(-1).notDeletedItemIds.length, 3);
  assert.equal(r.reloading, undefined);
  assert.equal(t.state.reloads, 0);
  assert.equal(t.state.session.has(NOTE_KEY), false);
  assert.match(t.el(".note").textContent, /đã xoá 22, còn 3 trên Shopee/);
});

// ───────── Vòng sửa sau phản biện (09/12/2026): xác nhận MỘT CHẠM chỉ khi Product Man đã gõ số (confirmedCount ≥ số SP sẽ xoá); không thì gõ lại số ─────────

test("một chạm CHỈ khi confirmedCount là số nguyên dương VÀ ≥ số SP sẽ xoá; thiếu / 0 / nhỏ hơn → kế hoạch đòi gõ số, nêu lý do", async () => {
  const items = ids(12);
  const mk = (confirmedCount, extra = {}) => setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [], confirmedCount }, ...extra });
  // đủ: bằng / lớn hơn
  for (const c of [12, 20]) {
    const t = mk(c);
    const prep = await t.prepare();
    eq([prep.ok, prep.summary.oneClick, prep.summary.confirmedCount], [true, true, c]);
    assert.doesNotMatch(prep.summary.text, /[Gg]õ /);
  }
  // live ít hơn Hub: số SP SẼ xoá (10) ≤ confirmedCount (11) → vẫn một chạm
  const fewer = setup({ live: items.slice(0, 10), hub: { requestId: 5, shopId: 7, items, excluded: [], confirmedCount: 11 } });
  const pf = await fewer.prepare();
  eq([pf.summary.count, pf.summary.oneClick], [10, true]);
  // thiếu (Hub cũ / client khác) và 0
  for (const c of [null, 0]) {
    const t = mk(c);
    const prep = await t.prepare();
    eq([prep.ok, prep.summary.oneClick], [true, false]);
    assert.match(prep.summary.text, /Yêu cầu chưa được gõ xác nhận số lượng ở Product Man/);
    assert.match(prep.summary.text, /Gõ 12 rồi bấm "Xác nhận"/);
  }
  // nhỏ hơn
  const small = mk(8);
  const ps = await small.prepare();
  eq([ps.summary.oneClick, ps.summary.confirmedCount], [false, 8]);
  assert.match(ps.summary.text, /số SP sẽ xoá \(12\) lớn hơn số đã xác nhận ở Product Man \(8\)/);
});

test("kế hoạch KHÔNG một chạm: bấm Xác nhận không kèm số / gõ sai → từ chối ngay (typedMismatch), không khoá, không POST, kế hoạch còn nguyên; gõ đúng thì xoá", async () => {
  const items = ids(12);
  const t = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [], confirmedCount: null }, reloadable: false });
  const prep = await t.prepare();
  assert.equal(prep.summary.oneClick, false);
  for (const typed of [undefined, "", "11", "13", "12abc", " 1 2 "]) {
    const r = await t.call({ type: "SELLER_DELLIVE_CONFIRM", planId: prep.summary.planId, typed });
    assert.equal(r.ok, false, String(typed));
    assert.equal(r.typedMismatch, true, String(typed));
    assert.match(r.error, /gõ đúng số SP sẽ xoá \(12\)/);
  }
  assert.equal(t.state.posts.length, 0);
  assert.equal(t.state.lockKinds, undefined);                                      // chưa giữ khoá — từ chối trước mọi thao tác
  assert.equal((await t.call({ type: "SELLER_DELLIVE_STATUS" })).pending.planId, prep.summary.planId);   // kế hoạch còn nguyên để gõ lại
  const ok = await t.call({ type: "SELLER_DELLIVE_CONFIRM", planId: prep.summary.planId, typed: "12" });
  assert.equal(ok.ok, true, ok.text);
  assert.equal(t.state.posts.length, 1);
});

test("kế hoạch một chạm: số gõ gửi kèm (đúng hay sai) bị bỏ qua — xoá theo số SP của kế hoạch; popup / dock không cần ô gõ", async () => {
  const items = ids(12);
  const t = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, reloadable: false });
  const prep = await t.prepare();
  assert.equal(prep.summary.oneClick, true);
  const ok = await t.call({ type: "SELLER_DELLIVE_CONFIRM", planId: prep.summary.planId, typed: "999" });
  assert.equal(ok.ok, true, ok.text);
  eq(t.state.posts.flatMap((p) => p.body.product_id_list), items);
});

test("dock: kế hoạch không một chạm hiện ô gõ số (.ltyped), gõ sai giữ panel + không xoá; gõ đúng xoá; kế hoạch một chạm ẩn ô gõ", async () => {
  const items = ids(12);
  const typedPlan = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [], confirmedCount: 5 }, reloadable: false });
  await settle();
  await typedPlan.el(".lview").click();
  assert.equal(typedPlan.el(".ltyped").hidden, false);
  assert.match(typedPlan.el(".lsum").textContent, /lớn hơn số đã xác nhận ở Product Man \(5\)/);
  typedPlan.el(".ltyped").value = "11";
  await typedPlan.el(".lgo").click();
  assert.equal(typedPlan.state.posts.length, 0);
  assert.equal(typedPlan.el(".lpanel").hidden, false);                               // gõ sai: panel còn
  assert.equal(typedPlan.el(".ltyped").value, "11");                                 // và ô gõ giữ nguyên để sửa
  typedPlan.el(".ltyped").value = "12";
  await typedPlan.el(".lgo").click();
  assert.equal(typedPlan.state.posts.length, 1);
  assert.equal(typedPlan.el(".lpanel").hidden, true);

  const one = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, reloadable: false });
  await settle();
  await one.el(".lview").click();
  assert.equal(one.el(".ltyped").hidden, true);
});

test("engine kiểm lại trước lô 1: kế hoạch một chạm mà Hub (hỏi lại) giờ ghi confirmedCount nhỏ hơn số SP / mất → không xoá, không POST, không báo Hub", async () => {
  const items = ids(25);
  for (const drop of [10, null, 0]) {
    const t = setup({ live: items, hub: { requestId: 5, shopId: 7, items, excluded: [] }, reloadable: false });
    const prep = await t.prepare();
    assert.equal(prep.summary.oneClick, true);
    t.state.hub.confirmedCount = drop;                                               // panel đang hiện đường một chạm thì yêu cầu bị đổi số ở Hub
    const r = await t.confirm(prep);
    assert.equal(r.ok, false, String(drop));
    assert.match(r.text, /không còn đủ điều kiện xác nhận một chạm/);
    assert.equal(t.state.posts.length, 0);
    assert.equal(t.state.results.length, 0);
  }
});

// ── SP bị Shopee KHOÁ (code 1000105005): cờ lockedIds / lockNote chỉ khi Hub NHẬN báo cáo ──
const lockReply = (lockedId) => (n, body, st) => {
  for (const id of body.product_id_list) { if (id !== lockedId) { const i = st.live.indexOf(id); if (i >= 0) st.live.splice(i, 1); } }   // SP còn lại VẪN bị xoá như lô thật
  return { status: 200, json: { code: 1000105005, message: `cant not delete item : lock: {itemID: ${lockedId}, [lockID: 51, msg: MPSKU has promotion, cannot delete MPSKU]}` } };
};

test("khoá (đang khuyến mãi): Hub NHẬN báo cáo ⇒ ok:true + lockedIds + lockNote, chữ báo nêu SP khoá; báo Hub nêu số xoá / số khoá", async () => {
  const [a, b] = ids(2);
  const { state, prepare, confirm } = setup({ live: [a, b, 999], hub: { requestId: 5, shopId: 7, items: [a, b] }, deleteReply: lockReply(b) });
  const prep = await prepare();
  const r = await confirm(prep, "2");
  assert.equal(r.ok, true, r.text);
  eq(r.lockedIds, [b]);
  assert.match(r.lockNote, /đã xoá 1\/2 — 1 SP không xoá được: SP đang trong chương trình khuyến mãi/);
  assert.match(r.text, /✓/);
  assert.match(r.text, new RegExp(`id ${b}`));
  eq(state.results[0].deletedItemIds, [a]);
  eq(state.results[0].notDeletedItemIds, [b]);
  assert.match(state.results[0].message, /khoá không xoá được/);
});

test("khoá nhưng Hub CHƯA nhận báo cáo (xếp hàng đợi / từ chối) ⇒ ok:false, KHÔNG lockedIds / lockNote (app tính lỗi + lùi nhịp), chữ vẫn nêu SP khoá", async () => {
  for (const reply of [{ ok: false, queued: true, reason: "Hub tạm lỗi (HTTP 503)", attempts: 3, queuedResults: 1, dropped: 0 }, { ok: false, queued: false, reason: "Hub từ chối (HTTP 404)", attempts: 1 }]) {
    const [a, b] = ids(2);
    const { prepare, confirm } = setup({ live: [a, b, 999], hub: { requestId: 5, shopId: 7, items: [a, b] }, deleteReply: lockReply(b), resultResponse: () => reply });
    const prep = await prepare();
    const r = await confirm(prep, "2");
    assert.equal(r.ok, false);
    assert.equal(r.lockedIds, undefined);
    assert.equal(r.lockNote, undefined);
    assert.match(r.error, /Hub chưa nhận kết quả xoá/);
    assert.match(r.error, /1 SP không xoá được/);
    assert.match(r.text, /✗ (Chưa báo được|Hub từ chối)/);
  }
});
