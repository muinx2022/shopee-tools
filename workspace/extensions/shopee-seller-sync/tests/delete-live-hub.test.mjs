// Phía Hub của "Xoá SP theo yêu cầu app" (GĐ15 đợt 2): hub-client.js với fetch GIẢ (GET delete-requests/pending, POST …/{id}/result với thử lại 3 lần + hàng đợi pendingDeleteResults)
// và background.js nạp thật với chrome / fetch giả (chỉ nhận tin từ tab banhang.shopee.vn; gửi nốt hàng đợi ở lần PENDING / đồng bộ sau).
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import {
  getDeletePending, getDeleteCurrent, getDeleteUnconfirmed, postDeleteResult, normalizeDeleteResult, createResultQueue, reportDeleteResult, isRetryableResult, MAX_QUEUED_RESULTS, RESULT_RETRY_DELAYS_MS, PENDING_RESULTS_KEY,
} from "../hub-client.js";

const CFG = { url: "https://hub.example.com/x", token: " tok " };
const plain = (v) => JSON.parse(JSON.stringify(v));

const fakeFetch = (handler) => {
  const calls = [];
  const fn = async (url, init) => {
    const body = init.body === undefined ? undefined : JSON.parse(init.body);
    calls.push({ url, init, body });
    const r = await handler(url, init, calls.length, body);
    return { status: r.status, json: async () => { if (r.json === undefined) throw new Error("no json"); return r.json; } };
  };
  fn.calls = calls;
  return fn;
};
const memStore = (initial) => {
  const box = { value: initial };
  return { box, get: async () => box.value, set: async (v) => { box.value = v; } };
};
const GOOD = {
  shopId: 7, requestId: 5, deletedItemIds: [46_522_336_894, 46_522_336_879], notDeletedItemIds: [3], attemptedItemIds: [46_522_336_894, 46_522_336_879, 3], verified: true, stopped: false, message: "đã xoá 2/3",
};

test("normalizeDeleteResult: đúng hợp đồng body Hub; id phải là số nguyên dương; trùng id giữa hai danh sách / stopped sai kiểu / thiếu id → ném (không gửi gì)", () => {
  const r = normalizeDeleteResult(GOOD);
  assert.deepEqual(plain(r), {
    shopId: 7, requestId: 5,
    body: { deletedItemIds: [46_522_336_894, 46_522_336_879], notDeletedItemIds: [3], attemptedItemIds: [46_522_336_894, 46_522_336_879, 3], verified: true, stopped: false, message: "đã xoá 2/3" },
  });
  assert.deepEqual(plain(normalizeDeleteResult({ ...GOOD, deletedItemIds: [1, 1, 2], attemptedItemIds: [1, 2, 3], message: "   " }).body), { deletedItemIds: [1, 2], notDeletedItemIds: [3], attemptedItemIds: [1, 2, 3], verified: true, stopped: false, message: null });
  assert.equal(normalizeDeleteResult({ ...GOOD, message: "x".repeat(900) }).body.message.length, 500);
  for (const [name, bad] of [
    ["null", null], ["thiếu shopId", { ...GOOD, shopId: undefined }], ["shopId = 0", { ...GOOD, shopId: 0 }], ["requestId chuỗi", { ...GOOD, requestId: "5" }],
    ["id là chuỗi", { ...GOOD, deletedItemIds: ["1"] }], ["id thập phân", { ...GOOD, deletedItemIds: [1.5] }], ["id âm", { ...GOOD, notDeletedItemIds: [-1] }],
    ["id > 2^53", { ...GOOD, deletedItemIds: [2 ** 53 + 2] }], ["không phải mảng", { ...GOOD, deletedItemIds: "1,2" }], ["thiếu mảng", { ...GOOD, notDeletedItemIds: undefined }],
    ["vừa xoá vừa không xoá", { ...GOOD, deletedItemIds: [1, 2], notDeletedItemIds: [2], attemptedItemIds: [1, 2] }], ["stopped chuỗi", { ...GOOD, stopped: "true" }], ["thiếu stopped", { ...GOOD, stopped: undefined }],
    ["thiếu attemptedItemIds", { ...GOOD, attemptedItemIds: undefined }], ["attemptedItemIds id chuỗi", { ...GOOD, attemptedItemIds: ["1"] }], ["verified chuỗi", { ...GOOD, verified: "true" }], ["thiếu verified", { ...GOOD, verified: undefined }],
  ]) assert.throws(() => normalizeDeleteResult(bad), Error, name);
  // BẤT BIẾN ở cửa ra: chưa xác nhận (verified:false) thì KHÔNG được kèm id nào là đã xoá / chưa xoá — kể cả khi content (bị lỗi) có gửi.
  assert.throws(() => normalizeDeleteResult({ ...GOOD, verified: false }), /verified:false mà vẫn báo/);
  assert.throws(() => normalizeDeleteResult({ ...GOOD, verified: false, deletedItemIds: [], notDeletedItemIds: [3] }), /verified:false mà vẫn báo/);
  const unverified = normalizeDeleteResult({ ...GOOD, verified: false, deletedItemIds: [], notDeletedItemIds: [], stopped: false, message: "chưa xác nhận" });
  assert.deepEqual(plain(unverified.body), { deletedItemIds: [], notDeletedItemIds: [], attemptedItemIds: GOOD.attemptedItemIds, verified: false, stopped: false, message: "chưa xác nhận" });
  // id được báo phải nằm trong attemptedItemIds; verified:true thì hai danh sách chia ĐÚNG attemptedItemIds (không bỏ sót, không dư).
  assert.throws(() => normalizeDeleteResult({ ...GOOD, deletedItemIds: [46_522_336_894, 99] }), /không nằm trong attemptedItemIds/);
  assert.throws(() => normalizeDeleteResult({ ...GOOD, attemptedItemIds: [46_522_336_894, 46_522_336_879, 3, 4] }), /không chia đúng attemptedItemIds/);
  assert.throws(() => normalizeDeleteResult({ ...GOOD, deletedItemIds: [46_522_336_894], attemptedItemIds: [46_522_336_894, 46_522_336_879, 3] }), /không chia đúng attemptedItemIds/);
});

test("getDeletePending: GET đúng route + header token / machine; 200 → pending nguyên văn; 404 no-pending-delete-request → none; 404 KHÁC → lỗi (không coi là 'không có yêu cầu'); 409 → chưa ghép shop", async () => {
  const body = { requestId: 5, shopId: 7, items: [{ itemId: 46_522_336_894, sku: "B1", name: "a" }], excluded: [] };
  const f = fakeFetch(() => ({ status: 200, json: body }));
  const r = await getDeletePending(CFG, 7, { fetchImpl: f });
  assert.deepEqual(plain(r), { kind: "ok", pending: body });
  assert.equal(f.calls[0].url, "https://hub.example.com/api/seller-shops/7/delete-requests/pending");
  assert.equal(f.calls[0].init.method, "GET");
  assert.equal(f.calls[0].init.headers["X-Api-Token"], "tok");
  assert.equal(f.calls[0].init.headers["X-Machine-Id"], "ext-seller-sync");
  assert.ok(!Object.keys(f.calls[0].init.headers).some((h) => /cookie/i.test(h)));
  const none = await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 404, json: { error: "no-pending-delete-request" } })) });
  assert.deepEqual(plain(none), { kind: "none" });
  const oldHub = await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 404, json: undefined })) });                     // Hub bản cũ chưa có route
  assert.equal(oldHub.kind, "bad");
  const other404 = await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 404, json: { error: "seller-shop-not-found" } })) });
  assert.equal(other404.kind, "bad");
  const unlinked = await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 409, json: { error: "orders-shop-not-linked" } })) });
  assert.deepEqual([unlinked.kind, unlinked.error], ["bad", "orders-shop-not-linked"]);
  assert.match(unlinked.reason, /chưa ghép với shop bên check đơn/);
  // 409 sales-data-warning: Hub CHẶN, hiện rõ text cảnh báo; 409 orders-shop-changed: ghép shop bị đổi
  const warn = await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 409, json: { error: "sales-data-warning", warnings: [{ kind: "coverage", text: "Đơn mới có từ 20/11" }, { kind: "gap", text: "Không có đơn 9 ngày" }] } })) });
  assert.deepEqual([warn.kind, warn.error], ["bad", "sales-data-warning"]);
  assert.match(warn.reason, /Hub CHẶN xoá.*Đơn mới có từ 20\/11; Không có đơn 9 ngày/);
  assert.deepEqual(plain(warn.warnings), [{ kind: "coverage", text: "Đơn mới có từ 20/11" }, { kind: "gap", text: "Không có đơn 9 ngày" }]);
  const warnEmpty = await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 409, json: { error: "sales-data-warning" } })) });
  assert.match(warnEmpty.reason, /không có chi tiết/);
  const changed = await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 409, json: { error: "orders-shop-changed" } })) });
  assert.deepEqual([changed.kind, changed.error], ["bad", "orders-shop-changed"]);
  assert.match(changed.reason, /Ghép shop check đơn đã bị đổi/);
  // T5: 409 days-too-short {error, min, days}
  const short = await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 409, json: { error: "days-too-short", min: 30, days: 14 } })) });
  assert.deepEqual([short.kind, short.error, short.days, short.min], ["bad", "days-too-short", 14, 30]);
  assert.equal(short.reason, "Yêu cầu này lọc 14 ngày — chỉ xoá được khi lọc từ 30 ngày trở lên; tạo lại yêu cầu trên app");
  const shortBare = await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 409, json: { error: "days-too-short" } })) });
  assert.equal(shortBare.reason, "Yêu cầu này lọc ? ngày — chỉ xoá được khi lọc từ ? ngày trở lên; tạo lại yêu cầu trên app");   // thiếu số thì hiện "?" chứ không ném
  assert.equal((await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 409, json: { error: "days-too-short", days: 14, min: 30 } })) })).error, "days-too-short");
  assert.equal((await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 401, json: {} })) })).kind, "auth");
  assert.equal((await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 503, json: {} })) })).kind, "temp");
  assert.equal((await getDeletePending(CFG, 7, { fetchImpl: async () => { throw new Error("ECONNREFUSED"); } })).kind, "temp");
  assert.equal((await getDeletePending(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 200, json: [1] })) })).kind, "bad");               // 200 mà không phải object
  assert.equal((await getDeletePending({ url: "", token: "" }, 7, { fetchImpl: f })).kind, "nocfg");
  assert.equal((await getDeletePending(CFG, "7", { fetchImpl: f })).kind, "bad");
});

test("postDeleteResult: POST đúng route + body; lỗi mạng / 5xx thử lại tối đa 3 lần (nghỉ 2 s, 5 s); 4xx / 401 không thử lại", async () => {
  assert.deepEqual([...RESULT_RETRY_DELAYS_MS], [2000, 5000]);
  const { shopId, requestId, body } = normalizeDeleteResult(GOOD);
  // thành công ngay
  const f1 = fakeFetch(() => ({ status: 200, json: { removed: 2, ignoredNotInRequest: 0 } }));
  const waits1 = [];
  const r1 = await postDeleteResult(CFG, shopId, requestId, body, { fetchImpl: f1, sleep: async (ms) => { waits1.push(ms); } });
  assert.deepEqual(plain([r1.kind, r1.response, r1.attempts, waits1]), ["ok", { removed: 2, ignoredNotInRequest: 0 }, 1, []]);
  assert.equal(f1.calls[0].url, "https://hub.example.com/api/seller-shops/7/delete-requests/5/result");
  assert.equal(f1.calls[0].init.method, "POST");
  assert.deepEqual(plain(f1.calls[0].body), plain(body));
  // 503, lỗi mạng, rồi 200 → 3 lần, nghỉ 2 s rồi 5 s
  const f2 = fakeFetch((_u, _i, n) => { if (n === 2) throw new Error("ECONNRESET"); return n === 1 ? { status: 503, json: {} } : { status: 200, json: { removed: 2, ignoredNotInRequest: 0 } }; });
  const waits2 = [];
  const r2 = await postDeleteResult(CFG, shopId, requestId, body, { fetchImpl: f2, sleep: async (ms) => { waits2.push(ms); } });
  assert.deepEqual(plain([r2.kind, r2.attempts, waits2, f2.calls.length]), ["ok", 3, [2000, 5000], 3]);
  // lỗi cả 3 lần → dừng ở 3 lần (không có lần 4)
  const f3 = fakeFetch(() => ({ status: 500, json: {} }));
  const waits3 = [];
  const r3 = await postDeleteResult(CFG, shopId, requestId, body, { fetchImpl: f3, sleep: async (ms) => { waits3.push(ms); } });
  assert.deepEqual(plain([r3.kind, r3.attempts, waits3, f3.calls.length]), ["temp", 3, [2000, 5000], 3]);
  // lỗi không thử lại được
  for (const [status, kind] of [[400, "bad"], [404, "bad"], [401, "auth"], [403, "auth"]]) {
    const f = fakeFetch(() => ({ status, json: { error: "x" } }));
    const w = [];
    const r = await postDeleteResult(CFG, shopId, requestId, body, { fetchImpl: f, sleep: async (ms) => { w.push(ms); } });
    assert.deepEqual(plain([r.kind, r.attempts, w, f.calls.length]), [kind, 1, [], 1], String(status));
  }
  assert.deepEqual([isRetryableResult("temp"), isRetryableResult("auth"), isRetryableResult("nocfg"), isRetryableResult("bad"), isRetryableResult("ok")], [true, true, true, false, false]);
});

test("hàng đợi kết quả: lỗi tạm → xếp hàng (lưu qua store), thành công sau đó xả hết theo thứ tự; lỗi tạm giữa chừng giữ phần còn lại; 4xx bị bỏ; không mất mục khi enqueue song song", async () => {
  const store = memStore(undefined);
  const q = createResultQueue(store, () => 123);
  // Hub chết: báo kết quả → xếp hàng, nói rõ
  const dead = fakeFetch(() => ({ status: 503, json: {} }));
  const waits = [];
  const rep = await reportDeleteResult(CFG, q, GOOD, { fetchImpl: dead, sleep: async (ms) => { waits.push(ms); } });
  assert.deepEqual(plain([rep.ok, rep.queued, rep.queuedResults, rep.attempts, waits]), [false, true, 1, 3, [2000, 5000]]);
  assert.match(rep.reason, /Hub tạm lỗi/);
  assert.equal(store.box.value.length, 1);
  assert.deepEqual(plain(store.box.value[0]), { shopId: 7, requestId: 5, body: normalizeDeleteResult(GOOD).body, queuedAt: 123 });
  // thêm hai kết quả nữa (song song)
  await Promise.all([
    reportDeleteResult(CFG, q, { ...GOOD, requestId: 6 }, { fetchImpl: dead, sleep: async () => {} }),
    reportDeleteResult(CFG, q, { ...GOOD, requestId: 7 }, { fetchImpl: dead, sleep: async () => {} }),
  ]);
  assert.equal(await q.count(), 3);
  assert.deepEqual(store.box.value.map((e) => e.requestId).sort(), [5, 6, 7]);
  // flush: mục 1 OK, mục 2 lỗi tạm → dừng, giữ mục 2 và 3
  const order = [];
  const flaky = fakeFetch((url, _i, n) => { order.push(url.match(/delete-requests\/(\d+)\//)[1]); return n === 1 ? { status: 200, json: { removed: 2 } } : { status: 500, json: {} }; });
  const fl = await q.flush(CFG, { fetchImpl: flaky });
  assert.deepEqual(plain([fl.sent, fl.rejected, fl.remaining]), [1, 0, 2]);
  assert.equal(order.length, 2);                                                  // dừng ở mục lỗi, không gửi mục 3
  assert.equal(store.box.value.length, 2);
  // flush: mục đầu bị Hub từ chối vĩnh viễn (404) → bỏ; mục sau OK
  const mixed = fakeFetch((_u, _i, n) => (n === 1 ? { status: 404, json: { error: "delete-request-not-found" } } : { status: 200, json: { removed: 0 } }));
  const fl2 = await q.flush(CFG, { fetchImpl: mixed });
  assert.deepEqual(plain([fl2.sent, fl2.rejected, fl2.remaining]), [1, 1, 0]);
  assert.deepEqual(store.box.value, []);
  // flush hàng đợi rỗng không gọi mạng
  const none = fakeFetch(() => ({ status: 200, json: {} }));
  assert.deepEqual(plain(await q.flush(CFG, { fetchImpl: none })), { sent: 0, rejected: 0, remaining: 0, reason: null });
  assert.equal(none.calls.length, 0);
});

test("reportDeleteResult: thành công thì xả luôn hàng đợi cũ; Hub từ chối (4xx) KHÔNG xếp hàng; chưa cấu hình Hub → xếp hàng; tin sai dạng → ném", async () => {
  const store = memStore([{ shopId: 7, requestId: 4, body: normalizeDeleteResult(GOOD).body, queuedAt: 1 }]);
  const q = createResultQueue(store);
  const f = fakeFetch(() => ({ status: 200, json: { removed: 2, ignoredNotInRequest: 0 } }));
  const ok = await reportDeleteResult(CFG, q, GOOD, { fetchImpl: f, sleep: async () => {} });
  assert.equal(ok.ok, true);
  assert.deepEqual(plain(ok.flushed), { sent: 1, rejected: 0, remaining: 0, reason: null });
  assert.deepEqual(f.calls.map((c) => c.url.match(/delete-requests\/(\d+)\//)[1]), ["5", "4"]);         // kết quả mới gửi trước, rồi xả cũ
  assert.deepEqual(store.box.value, []);
  const bad = await reportDeleteResult(CFG, q, GOOD, { fetchImpl: fakeFetch(() => ({ status: 400, json: { error: "item-in-both" } })), sleep: async () => {} });
  assert.deepEqual(plain([bad.ok, bad.queued]), [false, false]);
  assert.deepEqual(store.box.value, []);
  const nocfg = await reportDeleteResult({ url: "", token: "" }, q, GOOD, { fetchImpl: f, sleep: async () => {} });
  assert.deepEqual(plain([nocfg.ok, nocfg.queued, nocfg.queuedResults]), [false, true, 1]);
  await assert.rejects(() => reportDeleteResult(CFG, q, { ...GOOD, stopped: undefined }, { fetchImpl: f }), /stopped/);
  assert.equal(await q.count(), 1);                                               // tin sai không vào hàng đợi
});

test("hàng đợi có trần: quá MAX_QUEUED_RESULTS thì bỏ mục cũ nhất và báo dropped", async () => {
  const q = createResultQueue(memStore(undefined));
  for (let i = 1; i <= MAX_QUEUED_RESULTS; i++) await q.enqueue({ shopId: 7, requestId: i, body: normalizeDeleteResult(GOOD).body });
  assert.equal(await q.count(), MAX_QUEUED_RESULTS);
  const r = await q.enqueue({ shopId: 7, requestId: 999, body: normalizeDeleteResult(GOOD).body });
  assert.deepEqual(plain(r), { count: MAX_QUEUED_RESULTS, dropped: 1 });
});

// ── background.js nạp thật với chrome / fetch giả ────────────────────────────────────────────────────────────────────────

const loadBackground = async ({ settings, fetchHandler }) => {
  const local = { hubSettings: settings };
  let listener = null;
  const calls = [];
  const realFetch = globalThis.fetch;
  const hadChrome = Object.hasOwn(globalThis, "chrome");
  const realChrome = globalThis.chrome;
  globalThis.chrome = {
    storage: {
      local: {
        get: async (key) => (typeof key === "string" ? { [key]: local[key] } : { ...local }),
        set: async (obj) => { Object.assign(local, plain(obj)); },
      },
    },
    tabs: { onRemoved: { addListener() {} } },
    cookies: { get: async () => null },
    runtime: { onMessage: { addListener: (f) => { listener = f; } }, openOptionsPage: async () => {} },
  };
  globalThis.fetch = async (url, init) => {
    const body = init?.body === undefined ? undefined : JSON.parse(init.body);
    calls.push({ url, method: init?.method, body });
    const r = await fetchHandler(url, init, body, calls.length);
    return { status: r.status, json: async () => { if (r.json === undefined) throw new Error("no json"); return r.json; } };
  };
  await import(`../background.js?case=${Math.random().toString(36).slice(2)}`);
  const send = (msg, sender) => new Promise((resolve) => { listener(msg, sender, resolve); });
  const restore = () => { globalThis.fetch = realFetch; if (hadChrome) globalThis.chrome = realChrome; else delete globalThis.chrome; };
  return { send, local, calls, restore };
};
const FROM_SELLER = { tab: { id: 3, url: "https://banhang.shopee.vn/portal/product/list/live/all" } };

test("background: SELLER_DEL_REQ_PENDING / SELLER_DEL_REQ_RESULT CHỈ nhận từ tab banhang.shopee.vn (tab khác / không tab → từ chối, không gọi Hub)", async () => {
  const bg = await loadBackground({ settings: { url: "https://hub.example.com", token: "tok" }, fetchHandler: () => ({ status: 200, json: {} }) });
  try {
    for (const sender of [undefined, {}, { tab: { id: 1, url: "https://evil.example.com/" } }, { tab: { id: 1, url: "https://banhang.shopee.vn.evil.com/" } }, { tab: { id: 1 } }]) {
      const p = await bg.send({ type: "SELLER_DEL_REQ_PENDING", shopId: 7 }, sender);
      assert.equal(p.ok, false, JSON.stringify(sender));
      const r = await bg.send({ type: "SELLER_DEL_REQ_RESULT", ...GOOD }, sender);
      assert.deepEqual(plain([r.ok, r.queued]), [false, false], JSON.stringify(sender));
    }
    assert.equal(bg.calls.length, 0);
    assert.equal((await bg.send({ type: "SELLER_DEL_REQ_PENDING", shopId: "7" }, FROM_SELLER)).ok, false);       // shopId sai kiểu
    assert.equal(bg.calls.length, 0);
  } finally { bg.restore(); }
});

test("background: PENDING → ok / none / lỗi (kèm queuedResults); RESULT thành công; RESULT khi chưa cấu hình Hub → xếp hàng đợi (chrome.storage.local), lần PENDING sau (đã cấu hình) gửi nốt rồi xoá khỏi hàng đợi", async () => {
  let mode = "pending";
  const pendingBody = { requestId: 5, shopId: 7, items: [{ itemId: 46_522_336_894, sku: "B1", name: "a" }], excluded: [] };
  const handler = (url) => {
    if (url.endsWith("/delete-requests/pending")) {
      if (mode === "none") return { status: 404, json: { error: "no-pending-delete-request" } };
      if (mode === "down") return { status: 503, json: {} };
      return { status: 200, json: pendingBody };
    }
    if (/\/delete-requests\/\d+\/result$/.test(url)) return { status: 200, json: { removed: 2, ignoredNotInRequest: 0 } };
    return { status: 404, json: {} };
  };
  const bg = await loadBackground({ settings: undefined, fetchHandler: handler });
  try {
    // chưa cấu hình Hub: báo kết quả → xếp hàng, nói rõ lý do (không thử lại, không gọi mạng)
    const queued = await bg.send({ type: "SELLER_DEL_REQ_RESULT", ...GOOD }, FROM_SELLER);
    assert.deepEqual(plain([queued.ok, queued.queued, queued.queuedResults]), [false, true, 1]);
    assert.match(queued.reason, /Chưa cấu hình Hub/);
    assert.equal(bg.local[PENDING_RESULTS_KEY].length, 1);
    assert.equal(bg.calls.length, 0);
    // tin sai dạng bị từ chối, không vào hàng đợi
    const badMsg = await bg.send({ type: "SELLER_DEL_REQ_RESULT", ...GOOD, deletedItemIds: ["x"] }, FROM_SELLER);
    assert.deepEqual(plain([badMsg.ok, badMsg.queued]), [false, false]);
    assert.equal(bg.local[PENDING_RESULTS_KEY].length, 1);
    // cấu hình Hub rồi hỏi pending: gửi nốt kết quả trong hàng đợi TRƯỚC khi hỏi
    bg.local.hubSettings = { url: "https://hub.example.com", token: "tok" };
    const p = await bg.send({ type: "SELLER_DEL_REQ_PENDING", shopId: 7 }, FROM_SELLER);
    assert.deepEqual(plain([p.ok, p.pending, p.queuedResults]), [true, pendingBody, 0]);
    assert.deepEqual(bg.calls.map((c) => c.method + " " + c.url.replace("https://hub.example.com/api/seller-shops/", "")), ["POST 7/delete-requests/5/result", "GET 7/delete-requests/pending"]);
    assert.deepEqual(bg.local[PENDING_RESULTS_KEY], []);
    mode = "none";
    assert.deepEqual(plain(await bg.send({ type: "SELLER_DEL_REQ_PENDING", shopId: 7 }, FROM_SELLER)), { ok: true, none: true, queuedResults: 0 });
    mode = "down";
    const down = await bg.send({ type: "SELLER_DEL_REQ_PENDING", shopId: 7 }, FROM_SELLER);
    assert.deepEqual(plain([down.ok, down.kind]), [false, "temp"]);
    assert.match(down.reason, /Hub tạm lỗi/);
    // RESULT khi Hub đang chạy
    const done = await bg.send({ type: "SELLER_DEL_REQ_RESULT", ...GOOD }, FROM_SELLER);
    assert.deepEqual(plain([done.ok, done.response]), [true, { removed: 2, ignoredNotInRequest: 0 }]);
  } finally { bg.restore(); }
});

test("background: đồng bộ (SELLER_SYNC_PUSH) thành công thì gửi nốt kết quả xoá còn trong hàng đợi", async () => {
  const handler = (url, _init, body) => {
    if (url.endsWith("/sync")) return { status: 200, json: { syncId: body.syncId, part: body.part, upserted: body.items.length, finalized: body.final, gone: 0, counts: {} } };
    if (/\/result$/.test(url)) return { status: 200, json: { removed: 2, ignoredNotInRequest: 0 } };
    return { status: 404, json: {} };
  };
  const bg = await loadBackground({ settings: { url: "https://hub.example.com", token: "tok" }, fetchHandler: handler });
  try {
    bg.local[PENDING_RESULTS_KEY] = [{ shopId: 7, requestId: 5, body: normalizeDeleteResult(GOOD).body, queuedAt: 1 }];
    const snapshot = { shopId: 7, shopName: "s", shopUserId: 1, completeStatuses: ["live", "draft"], items: [], stats: {}, startedAt: 1, finishedAt: 2 };
    const r = await bg.send({ type: "SELLER_SYNC_PUSH", snapshot }, FROM_SELLER);
    assert.equal(r.kind, "ok");
    assert.deepEqual(bg.calls.map((c) => c.method + " " + c.url.replace("https://hub.example.com/api/seller-shops/", "")), ["POST 7/sync", "POST 7/delete-requests/5/result"]);
    assert.deepEqual(bg.local[PENDING_RESULTS_KEY], []);
  } finally { bg.restore(); }
});

test("getDeleteCurrent / getDeleteUnconfirmed: GET đúng route; 200 → nguyên văn; 404 đúng mã → none; 404 mã khác / Hub bản cũ → lỗi; 401 / 5xx / mạng / chưa cấu hình phân loại như classifyHttp", async () => {
  const cur = { requestId: 5, shopId: 7, status: "pending", createdAt: "2026-11-27T01:00:00Z", days: 90, requestedCount: 10, excludedCount: 2, finishedAt: null, deletedCount: null, notDeletedCount: null, stopped: null, message: null };
  const f = fakeFetch(() => ({ status: 200, json: cur }));
  assert.deepEqual(plain(await getDeleteCurrent(CFG, 7, { fetchImpl: f })), { kind: "ok", current: cur });
  assert.equal(f.calls[0].url, "https://hub.example.com/api/seller-shops/7/delete-requests/current");
  assert.equal(f.calls[0].init.method, "GET");
  assert.equal(f.calls[0].init.headers["X-Api-Token"], "tok");
  assert.deepEqual(plain(await getDeleteCurrent(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 404, json: { error: "no-delete-request" } })) })), { kind: "none" });
  assert.equal((await getDeleteCurrent(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 404, json: { error: "seller-shop-not-found" } })) })).kind, "bad");
  assert.equal((await getDeleteCurrent(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 404, json: undefined })) })).kind, "bad");
  assert.equal((await getDeleteCurrent(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 503, json: {} })) })).kind, "temp");
  assert.equal((await getDeleteCurrent(CFG, 7, { fetchImpl: async () => { throw new Error("ECONNREFUSED"); } })).kind, "temp");
  assert.equal((await getDeleteCurrent(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 200, json: [1] })) })).kind, "bad");
  assert.equal((await getDeleteCurrent({ url: "", token: "" }, 7, { fetchImpl: f })).kind, "nocfg");
  assert.equal((await getDeleteCurrent(CFG, "7", { fetchImpl: f })).kind, "bad");
  const unc = { requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", attemptedItemIds: [1, 2, 3] };
  const f2 = fakeFetch(() => ({ status: 200, json: unc }));
  assert.deepEqual(plain(await getDeleteUnconfirmed(CFG, 7, { fetchImpl: f2 })), { kind: "ok", unconfirmed: unc });
  assert.equal(f2.calls[0].url, "https://hub.example.com/api/seller-shops/7/delete-requests/unconfirmed");
  assert.deepEqual(plain(await getDeleteUnconfirmed(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 404, json: { error: "no-unconfirmed-delete-request" } })) })), { kind: "none" });
  assert.equal((await getDeleteUnconfirmed(CFG, 7, { fetchImpl: fakeFetch(() => ({ status: 404, json: { error: "no-delete-request" } })) })).kind, "bad");   // mã none của route khác không lẫn sang
});

test("background: SELLER_DEL_REQ_CURRENT / SELLER_DEL_REQ_UNCONFIRMED chỉ nhận từ tab Seller Centre; CURRENT trả current / none / lỗi; UNCONFIRMED gửi nốt hàng đợi trước; PENDING chuyển warnings của Hub cho content", async () => {
  let mode = "ok";
  const handler = (url) => {
    if (url.endsWith("/delete-requests/current")) {
      if (mode === "none") return { status: 404, json: { error: "no-delete-request" } };
      if (mode === "down") return { status: 503, json: {} };
      return { status: 200, json: { requestId: 5, shopId: 7, status: "pending" } };
    }
    if (url.endsWith("/delete-requests/unconfirmed")) return mode === "none" ? { status: 404, json: { error: "no-unconfirmed-delete-request" } } : { status: 200, json: { requestId: 5, shopId: 7, attemptedItemIds: [1, 2] } };
    if (url.endsWith("/delete-requests/pending")) return { status: 409, json: { error: "sales-data-warning", warnings: [{ kind: "gap", text: "Không có đơn 9 ngày" }] } };
    if (/\/result$/.test(url)) return { status: 200, json: { removed: 0, ignoredNotInRequest: 0 } };
    return { status: 404, json: {} };
  };
  const bg = await loadBackground({ settings: { url: "https://hub.example.com", token: "tok" }, fetchHandler: handler });
  try {
    for (const type of ["SELLER_DEL_REQ_CURRENT", "SELLER_DEL_REQ_UNCONFIRMED"]) {
      for (const sender of [undefined, {}, { tab: { id: 1, url: "https://evil.example.com/" } }]) assert.equal((await bg.send({ type, shopId: 7 }, sender)).ok, false, type);
      assert.equal((await bg.send({ type, shopId: "7" }, FROM_SELLER)).ok, false, type);
    }
    assert.equal(bg.calls.length, 0);
    assert.deepEqual(plain(await bg.send({ type: "SELLER_DEL_REQ_CURRENT", shopId: 7 }, FROM_SELLER)), { ok: true, current: { requestId: 5, shopId: 7, status: "pending" } });
    mode = "none";
    assert.deepEqual(plain(await bg.send({ type: "SELLER_DEL_REQ_CURRENT", shopId: 7 }, FROM_SELLER)), { ok: true, none: true });
    mode = "down";
    const down = await bg.send({ type: "SELLER_DEL_REQ_CURRENT", shopId: 7 }, FROM_SELLER);
    assert.deepEqual(plain([down.ok, down.kind]), [false, "temp"]);
    // UNCONFIRMED gửi nốt hàng đợi TRƯỚC khi hỏi
    mode = "ok";
    bg.local[PENDING_RESULTS_KEY] = [{ shopId: 7, requestId: 4, body: { deletedItemIds: [], notDeletedItemIds: [], attemptedItemIds: [1], verified: false, stopped: false, message: null }, queuedAt: 1 }];
    bg.calls.length = 0;
    const u = await bg.send({ type: "SELLER_DEL_REQ_UNCONFIRMED", shopId: 7 }, FROM_SELLER);
    assert.deepEqual(plain([u.ok, u.unconfirmed, u.queuedResults]), [true, { requestId: 5, shopId: 7, attemptedItemIds: [1, 2] }, 0]);
    assert.deepEqual(bg.calls.map((c) => c.method + " " + c.url.split("/seller-shops/")[1]), ["POST 7/delete-requests/4/result", "GET 7/delete-requests/unconfirmed"]);
    mode = "none";
    assert.deepEqual(plain(await bg.send({ type: "SELLER_DEL_REQ_UNCONFIRMED", shopId: 7 }, FROM_SELLER)), { ok: true, none: true, queuedResults: 0 });
    // PENDING: Hub chặn vì cảnh báo dữ liệu → warnings + lý do có chữ cảnh báo
    const p = await bg.send({ type: "SELLER_DEL_REQ_PENDING", shopId: 7 }, FROM_SELLER);
    assert.deepEqual([p.ok, p.error], [false, "sales-data-warning"]);
    assert.deepEqual(plain(p.warnings), [{ kind: "gap", text: "Không có đơn 9 ngày" }]);
    assert.match(p.reason, /Không có đơn 9 ngày/);
  } finally { bg.restore(); }
});
