// Xoá SP đang bán: Shopee KHOÁ từng SP (code 1000105005, vd "MPSKU has promotion") — nhận ra, không dừng các lô sau, báo rõ, lượt "xong kèm ghi chú".
// Chạy: node --test "extensions/shopee-seller-sync/tests/delete-live-lock.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const SRC = readSrc(fileURLToPath(new URL("../sync-core.js", import.meta.url)));
const ctx = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Map, Error, Promise, encodeURIComponent, console });
vm.runInContext(SRC, ctx);
const core = ctx.__shopeeSellerSyncCore;
const plain = (v) => JSON.parse(JSON.stringify(v));
const ids = (n, from = 46_522_336_800) => Array.from({ length: n }, (_, i) => from + i);
const ok = (data) => ({ code: 0, message: "succ", data });
const PROMO = "MPSKU has promotion, cannot delete MPSKU";
const lockMsg = (items) => `cant not delete item : lock: ${items.map(([id, msg]) => `{itemID: ${id}, [lockID: 51, msg: ${msg}]}`).join(", ")}`;
const lockResp = (items) => ({ status: 200, json: { code: 1000105005, message: lockMsg(items) } });

/** Seller Centre + Hub giả: POST xoá thật sự đưa SP khỏi live, trừ `locked` (Set). behaviour(n, body, state) → phản hồi ghi đè (nếu trả null thì chạy mặc định). */
const world = ({ live, hubItems, locked = new Set(), behaviour = null, cancelAfterPosts = null, claimFailAfterPosts = null, lagReads = 0 }) => {
  const state = { live: [...live], posts: [], shopInfo: 0, current: 0, claims: 0, shopId: 7, liveReads: 0, lagged: new Map() };   // lagged: id đã xoá thật nhưng danh sách còn liệt kê thêm `lagReads` lần đọc (Shopee cập nhật chậm)
  const fetchJson = async (url) => {
    const u = new URL(url);
    if (u.pathname === "/api/selleraccount/shop_info/") { state.shopInfo++; return ok({ shop_id: state.shopId, name: `shop${state.shopId}` }); }
    if (u.pathname.endsWith("/search_product_list")) { state.liveReads++; const ghost = [...state.lagged.keys()]; for (const [id, n] of state.lagged) { if (n <= 1) state.lagged.delete(id); else state.lagged.set(id, n - 1); } return ok({ products: [...state.live, ...ghost].map((id) => ({ id, name: `L${id}`, parent_sku: `L${id}` })), page_info: { cursor: "", total: state.live.length + ghost.length } }); }
    if (u.pathname.endsWith("/get_draft_product_list")) return ok({ products: [], page_info: { total: 0, page_number: 1 } });
    throw new Error("URL lạ " + url);
  };
  const del = (body, skip = new Set()) => { for (const id of body.product_id_list) if (!locked.has(id) && !skip.has(id)) { const i = state.live.indexOf(id); if (i >= 0) { state.live.splice(i, 1); if (lagReads > 0) state.lagged.set(id, lagReads); } } };
  const postJson = async (url, body) => {
    state.posts.push(plain(body.product_id_list));
    const custom = behaviour?.(state.posts.length, body, state, del);
    if (custom) return custom;
    const lk = body.product_id_list.filter((id) => locked.has(id));
    del(body);
    return lk.length > 0 ? lockResp(lk.map((id) => [id, PROMO])) : { status: 200, json: { code: 0, message: "success", data: {} } };
  };
  const hub = () => ({ requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", days: 90, confirmedCount: hubItems.length, autoDelete: true, items: hubItems.map((id) => ({ itemId: id, sku: `B${id}`, name: `SP ${id}` })), excluded: [] });
  return {
    state, fetchJson, postJson,
    getPending: async () => ({ ok: true, pending: hub() }),
    getCurrent: async () => { state.current++; return { ok: true, current: { requestId: 5, shopId: 7, status: cancelAfterPosts !== null && state.posts.length >= cancelAfterPosts ? "cancelled" : "pending", createdAt: "2026-11-27T01:00:00Z", confirmedCount: hubItems.length } }; },
    claim: async () => { state.claims++; return claimFailAfterPosts !== null && state.posts.length >= claimFailAfterPosts ? { ok: false, reason: "bên khác giữ chỗ" } : { ok: true }; },
  };
};
const run = async (w, extra = {}) => {
  const deps = { fetchJson: w.fetchJson, postJson: w.postJson, getPending: w.getPending, getCurrent: w.getCurrent, claim: w.claim, bridgePing: async () => true, cds: "cds-abc", sleep: async () => {}, random: () => 0.99, log: () => {}, ...extra };
  const prep = await core.prepareDeleteLive(deps);
  assert.equal(prep.ok, true, prep.error);
  const r = await core.deleteLive(deps, prep.plan, String(prep.plan.items.length));
  return { r, prep };
};

test("parseLockRefusal: câu thật; nhiều itemID; msg lạ; không đọc được / id ngoài lô / không phải 200 ⇒ không phải khoá", () => {
  const A = 56020012051;
  const real = { code: 1000105005, message: `cant not delete item : lock: {itemID: ${A}, [lockID: 51, msg: MPSKU has promotion, cannot delete MPSKU]}` };
  assert.equal(core.SHOPEE_LOCK_CODE, 1000105005);
  assert.deepEqual(plain(core.parseLockRefusal(200, real, [A, 1])), [{ id: A, msg: PROMO }]);
  assert.equal(core.lockReason(PROMO), "SP đang trong chương trình khuyến mãi — gỡ khỏi khuyến mãi trên Shopee rồi tạo yêu cầu xoá mới");
  // nhiều id + nhiều lockID của một id
  const multi = { code: 1000105005, message: "x lock: {itemID: 11, [lockID: 51, msg: MPSKU has promotion, cannot delete MPSKU], [lockID: 9, msg: in order]}, {itemID: 22, [lockID: 7, msg: Some other lock]}" };
  assert.deepEqual(plain(core.parseLockRefusal(200, multi, [11, 22, 33])), [{ id: 11, msg: `${PROMO}; in order` }, { id: 22, msg: "Some other lock" }]);
  assert.equal(core.lockReason("Some other lock"), "Shopee khoá không cho xoá (Some other lock)");
  assert.equal(core.lockReason(""), "Shopee khoá không cho xoá");
  // PHẢI có đúng mã khoá: chỉ có "lock:" thì không
  assert.equal(core.parseLockRefusal(200, { message: "lock: {itemID: 5, [msg: z]}" }, [5]), null);
  assert.deepEqual(plain(core.parseLockRefusal(200, { code: 1000105005, message: "lock: {itemID: 5, [msg: z]}" }, [5])), [{ id: 5, msg: "z" }]);
  // bốn câu bị nhận nhầm trước đây
  assert.equal(core.parseLockRefusal(200, { code: 1000105005, message: "cant not delete item : item is under review {itemID: 5}" }, [5]), null);
  assert.equal(core.parseLockRefusal(200, { code: 1000105005, message: "too many requests, retry later. itemID: 5" }, [5]), null);
  assert.equal(core.parseLockRefusal(200, { code: 99, message: "account block: itemID: 5 [msg: x]" }, [5]), null);
  assert.equal(core.parseLockRefusal(200, { code: 1000105005, message: "please unlock: itemID: 5 [msg: x]" }, [5]), null);
  assert.equal(core.parseLockRefusal(200, { code: 99, message: "lock: {itemID: 5, [msg: x]}" }, [5]), null);                   // sai mã
  assert.equal(core.parseLockRefusal(200, { code: 1000105005, message: "lock: {itemID: 5}, {itemID: 6, [msg: y]}" }, [5, 6]), null);   // một id thiếu msg
  // không phải khoá
  assert.equal(core.parseLockRefusal(200, { code: 1000105005, message: "không có id" }, [A]), null);          // không có itemID
  assert.equal(core.parseLockRefusal(200, { code: 1000105005 }, [A]), null);                                  // không có message
  assert.equal(core.parseLockRefusal(200, { code: 7, message: "busy itemID: 5" }, [5]), null);                // không phải code khoá / không có "lock:"
  assert.equal(core.parseLockRefusal(200, real, [1, 2]), null);                                               // id không thuộc lô
  assert.equal(core.parseLockRefusal(200, multi, [11]), null);                                                // một id lạ ⇒ không tin
  assert.equal(core.parseLockRefusal(500, real, [A]), null);
  assert.equal(core.parseLockRefusal(429, real, [A]), null);
  assert.equal(core.parseLockRefusal(200, "lock: itemID: 5", [5]), null);
  assert.equal(core.parseLockRefusal(200, [], [5]), null);
});

test("lô 2 SP, 1 SP bị khoá khuyến mãi (SP kia VẪN bị xoá như lô thật): xoá 1, khoá 1, ok:true, báo Hub rõ, ghi chú cho app", async () => {
  const [a, b] = ids(2);
  const w = world({ live: [a, b, 999], hubItems: [a, b], locked: new Set([b]) });
  const { r } = await run(w);
  assert.equal(w.state.posts.length, 1);                              // SP kia đã mất ⇒ không gửi lại
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain([r.deleted, r.requested, r.remainingIds, r.failedBatch, r.stopped]), [1, 2, [b], null, false]);
  assert.deepEqual(plain(r.lockedItems), [{ id: b, msg: PROMO }]);
  assert.deepEqual(plain(r.uncertainIds), []);
  assert.equal(r.report.verified, true);
  assert.equal(r.report.stopped, false);
  assert.deepEqual(plain([r.report.deletedItemIds, r.report.notDeletedItemIds]), [[a], [b]]);
  assert.match(r.report.message, /đã xoá 1\/2; 1 SP Shopee khoá không xoá được: SP đang trong chương trình khuyến mãi/);
  assert.ok(r.report.message.includes(`id ${b}`));
  assert.equal(core.buildLockNote(r), `đã xoá 1/2 — 1 SP không xoá được: ${core.lockReason(PROMO)} (id ${b})`);
});

test("3 lô, SP bị khoá ở lô 1: lô 2 và 3 VẪN gửi, trước mỗi lô vẫn kiểm shop + hỏi Hub + giữ chỗ; tổng: xoá 44, khoá 1", async () => {
  const planned = ids(45);
  const w = world({ live: planned, hubItems: planned, locked: new Set([planned[3]]) });
  const { r } = await run(w);
  assert.deepEqual(w.state.posts.map((p) => p.length), [20, 20, 5]);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain([r.deleted, r.requested, r.sentBatches, r.totalBatches]), [44, 45, 3, 3]);
  assert.deepEqual(plain(r.remainingIds), [planned[3]]);
  assert.equal(w.state.current, 3);                                   // Hub hỏi lại trước MỖI lô
  assert.equal(w.state.shopInfo >= 3, true);
  assert.equal(w.state.claims, 1 + 3);                                // fresh + mỗi lô
  assert.equal(r.report.stopped, false);
  assert.equal(r.report.deletedItemIds.length, 44);
});

test("SP không bị nêu mà bị bỏ qua cùng SP khoá ⇒ gửi lại ĐÚNG MỘT lần ở lô bổ sung; xong ⇒ ok", async () => {
  const [a, b, c] = ids(3);
  const w = world({
    live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]),
    behaviour: (n, body, st, del) => (n === 1 ? (del(body, new Set([a, c])), lockResp([[b, PROMO]])) : null),   // lô 1: chỉ ... a, c bị bỏ qua
  });
  const { r } = await run(w);
  assert.deepEqual(w.state.posts, [[a, b, c], [a, c]]);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain([r.deleted, r.requested, r.totalBatches, r.sentBatches, r.remainingIds]), [2, 3, 2, 2, [b]]);
});

test("lô bổ sung lỗi KHÔNG phải khoá (code khác) ⇒ dừng như cũ, báo lỗi", async () => {
  const [a, b, c] = ids(3);
  const w = world({
    live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]),
    behaviour: (n, body, st, del) => (n === 1 ? (del(body, new Set([a, c])), lockResp([[b, PROMO]])) : n === 2 ? { status: 200, json: { code: 7, message: "busy" } } : null),
  });
  const { r } = await run(w);
  assert.equal(w.state.posts.length, 2);
  assert.equal(r.ok, false);
  assert.equal(r.failedBatch, 2);
  assert.match(r.error, /code=7/);
  assert.equal(r.report.stopped, true);
  assert.deepEqual(plain(r.lockedItems), [{ id: b, msg: PROMO }]);
  assert.match(r.report.message, /khoá không xoá được/);
});

test("khoá ở lô 1 rồi 429 ở lô 2 ⇒ dừng ngay tại 429, lô 3 không đi; kết quả KHÔNG phải 'xong kèm ghi chú'", async () => {
  const planned = ids(45);
  const w = world({ live: planned, hubItems: planned, locked: new Set([planned[0]]), behaviour: (n) => (n === 2 ? { status: 429, json: {} } : null) });
  const { r } = await run(w);
  assert.deepEqual(w.state.posts.map((p) => p.length), [20, 20]);
  assert.equal(r.ok, false);
  assert.equal(r.failedBatch, 2);
  assert.equal(r.report.stopped, true);
  assert.match(r.error, /429|giới hạn/);
});

test("khoá mà không đọc lại được để xác nhận ⇒ dừng như lỗi lô (không đoán)", async () => {
  const [a, b] = ids(2);
  let n = 0;
  const w = world({ live: [a, b], hubItems: [a, b], locked: new Set([b]) });
  const ff = w.fetchJson;
  w.fetchJson = async (url) => { if (new URL(url).pathname.endsWith("/search_product_list") && w.state.posts.length > 0 && ++n === 1) throw new Error("mất mạng"); return ff(url); };
  const { r } = await run(w);
  assert.equal(r.ok, false);
  assert.match(r.error, /không đọc lại được để xác nhận/);
});

test("trần số lần khoá (dự phòng): chạm trần ⇒ dừng gửi, lượt vẫn 'xong kèm ghi chú' (Hub đã chốt done), phần chưa xoá nêu rõ — không phải lỗi để thử lại", async () => {
  const planned = ids(6);
  const first = (body) => [body.product_id_list[0], PROMO];
  const w = world({ live: planned, hubItems: planned, behaviour: (n, body) => lockResp([first(body)]) });   // luôn khoá SP đầu, không xoá gì
  const { r } = await run(w, { batchSizeOverride: 3, lockRefusalCapOverride: 2 });
  assert.deepEqual(w.state.posts.map((p) => p.length), [3, 2, 1]);   // lô 1, bổ sung [1,2], bổ sung [2] (lần 3 > trần 2 ⇒ dừng); lô 2 KHÔNG gửi
  assert.equal(r.ok, true, r.error);
  assert.equal(r.lockCapHit, true);
  assert.deepEqual(plain(r.lockedItems.map((l) => l.id)), planned.slice(0, 3));
  assert.equal(r.report.verified, true);
  assert.match(r.report.message, /3 SP khác chưa xoá — tạo yêu cầu mới/);
  assert.match(core.buildLockNote(r), /3 SP khác chưa xoá — tạo yêu cầu mới cho phần còn lại/);
});

test("Shopee chỉ nêu SP khoá ĐẦU TIÊN mỗi lần (lô 10, khoá ở vị trí 2 và 5): gửi lại phần còn lại tới hết ⇒ mọi SP xoá được đều xoá, cả hai SP khoá được báo", async () => {
  const planned = ids(10);
  const w = world({
    live: planned, hubItems: planned, locked: new Set([planned[2], planned[5]]),
    behaviour: (n, body, st, del) => {
      const lk = body.product_id_list.filter((id) => id === planned[2] || id === planned[5]);
      if (n <= 2) { del(body, new Set(body.product_id_list)); return lockResp([[lk[0], PROMO]]); }   // chỉ nêu id khoá đầu tiên, bỏ qua hết các SP còn lại
      return null;
    },
  });
  const { r } = await run(w);
  assert.deepEqual(w.state.posts.map((p) => p.length), [10, 9, 8]);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain([r.deleted, r.requested]), [8, 10]);
  assert.deepEqual(plain(r.lockedItems.map((l) => l.id).sort()), [planned[2], planned[5]].sort());
  assert.equal(r.report.stopped, false);
  assert.deepEqual(plain(r.remainingIds.sort()), [planned[2], planned[5]].sort());
});

test("lô bổ sung lại bị khoá (nêu SP khác): quyết toán đủ — SP xoá được xoá, các SP khoá đều được báo", async () => {
  const [a, b, c] = ids(3);
  const w = world({
    live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]),
    behaviour: (n, body, st, del) => (n === 1 ? (del(body, new Set([a, c])), lockResp([[b, PROMO]])) : n === 2 ? (del(body, new Set([a])), lockResp([[a, "Item in flash sale"]])) : null),   // lô bổ sung [a, c]: xoá c rồi khoá a
  });
  const { r } = await run(w);
  assert.deepEqual(w.state.posts, [[a, b, c], [a, c]]);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain([r.deleted, r.requested, r.remainingIds.sort()]), [1, 3, [a, b].sort()]);
  assert.match(r.report.message, /khuyến mãi/);
  assert.match(r.report.message, /Item in flash sale/);
});

test("Hub huỷ / mất giữ chỗ GIỮA lô khoá và lô bổ sung: dừng, báo ĐÚNG (verified, không 'báo đã xoá nhưng vẫn còn hiện'), SP chưa xoá là notDeleted", async () => {
  for (const [ten, opt] of [["Hub huỷ", { cancelAfterPosts: 1 }], ["mất giữ chỗ", { claimFailAfterPosts: 1 }]]) {
    const [a, b, c] = ids(3);
    const w = world({ live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]), ...opt, behaviour: (n, body, st, del) => (n === 1 ? (del(body, new Set([a, c])), lockResp([[b, PROMO]])) : null) });
    const { r } = await run(w);
    assert.equal(w.state.posts.length, 1, ten);
    assert.equal(r.stopped, true, ten);
    assert.deepEqual(plain(r.uncertainIds), [], ten);
    assert.equal(r.report.verified, true, ten);
    assert.deepEqual(plain([r.report.deletedItemIds, r.report.notDeletedItemIds.sort()]), [[], [a, b, c].sort()], ten);
    assert.ok(!/vẫn còn hiện/.test(r.report.message), ten);
    assert.match(r.report.message, /khoá không xoá được/, ten);
  }
});

test("lô bổ sung báo XONG (code 0): dấu 'Shopee từ chối' của lần khoá bị bỏ — SP vẫn còn hiện sau đó là 'chưa kết luận' (verified:false), không phải 'chưa xoá'", async () => {
  const [a, b, c] = ids(3);
  const w = world({ live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]), behaviour: (n, body, st, del) => (n === 1 ? (del(body, new Set([a, c])), lockResp([[b, PROMO]])) : n === 2 ? { status: 200, json: { code: 0, message: "success" } } : null) });   // lô 2 báo xong mà không xoá gì
  const { r } = await run(w);
  assert.deepEqual(plain(r.uncertainIds.sort()), [a, c].sort());
  assert.equal(r.report.verified, false);
});

test("đổi shop NGAY TRONG lần đọc lại sau khoá ⇒ dừng, shopChanged + skipSync, không gửi gì nữa", async () => {
  const [a, b, c] = ids(3);
  const w = world({ live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]), behaviour: (n, body, st, del) => { if (n === 1) { del(body, new Set([a, c])); st.shopId = 8; return lockResp([[b, PROMO]]); } return null; } });
  const { r } = await run(w);
  assert.equal(w.state.posts.length, 1);
  assert.equal(r.shopChanged, true);
  assert.equal(r.skipSync, true);
  assert.equal(r.ok, false);
});

test("không đọc lại thêm khi không có gì để theo dõi (lô một SP bị khoá): không thêm lần đọc nào ngoài prepare / fresh / đọc lại cuối, và id bị Shopee từ chối KHÔNG kéo dài vòng chờ", async () => {
  const [b] = ids(1);
  const waits = [];
  const w = world({ live: [b], hubItems: [b], locked: new Set([b]) });
  const { r } = await run(w, { sleep: async (ms) => { waits.push(ms); } });
  assert.equal(r.ok, true, r.error);
  assert.equal(w.state.liveReads, 3);                                   // prepare + fresh + đọc lại cuối (không thêm lần đọc ở handleLock, không chờ settle)
  assert.ok(!waits.includes(3000));
});

test("Dừng sau lô bị khoá ⇒ không gửi lô sau, stopped:true, SP khoá vẫn được ghi", async () => {
  const planned = ids(45);
  const w = world({ live: planned, hubItems: planned, locked: new Set([planned[1]]) });
  const control = core.makeStopControl();
  const { r } = await run(w, { control, sleep: async () => { if (w.state.posts.length >= 1) control.stop(); } });
  assert.equal(w.state.posts.length, 1);
  assert.equal(r.stopped, true);
  assert.equal(r.report.stopped, true);
  assert.deepEqual(plain(r.lockedItems), [{ id: planned[1], msg: PROMO }]);
  assert.equal(r.report.deletedItemIds.length, 19);
});

test("khoá lạ (msg khác) ⇒ lý do 'Shopee khoá không cho xoá (<msg>)'; lô lỗi không phải khoá (body không parse được) vẫn dừng như cũ", async () => {
  const [a, b] = ids(2);
  const w = world({ live: [a, b], hubItems: [a, b], locked: new Set([a]), behaviour: (n, body, st, del) => { del(body); return lockResp([[a, "Item in flash sale"]]); } });
  const { r } = await run(w);
  assert.equal(r.ok, true, r.error);
  assert.match(r.report.message, /Shopee khoá không cho xoá \(Item in flash sale\)/);
  const w2 = world({ live: [a, b], hubItems: [a, b], behaviour: () => ({ status: 200, json: { code: 1000105005, message: "lock: {itemID: 123456, [msg: x]}" } }) });   // id ngoài lô
  const { r: r2 } = await run(w2);
  assert.equal(r2.ok, false);
  assert.equal(r2.failedBatch, 1);
  assert.equal(r2.lockedItems, undefined);
});

// ── Sửa phản biện vòng 2: KHÔNG kết luận "chưa xoá" khi chưa đọc lại đủ (danh sách Shopee trễ 1–2 lần đọc) ──
test("N7+B: khoá ở lô CUỐI rồi Dừng (đúng lúc POST đang bay) ⇒ stopped:true; SP không bị nêu được kiểm cuối CÓ vòng chờ: xoá thật thì tính đã xoá, chỉ SP khoá là chưa xoá", async () => {
  const [a, b, c] = ids(3);
  const control = core.makeStopControl();
  const w = world({ live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]), lagReads: 2, behaviour: (n, body, st, del) => { if (n === 1) { del(body); control.stop(); return lockResp([[b, PROMO]]); } return null; } });
  const { r } = await run(w, { control });
  assert.equal(w.state.posts.length, 1);
  assert.equal(r.stopped, true);
  assert.equal(r.report.stopped, true);
  assert.deepEqual(plain(r.uncertainIds), []);
  assert.equal(r.report.verified, true);
  assert.deepEqual(plain([r.report.deletedItemIds.sort(), r.report.notDeletedItemIds]), [[a, c].sort(), [b]]);
});

test("N8: lô bổ sung gặp lỗi mạng ⇒ SP của nó 'chưa kết luận' (verified:false), không bị dấu từ chối của lần khoá trước biến thành 'chưa xoá'; nếu thật ra đã xoá thì tính đã xoá", async () => {
  for (const thatDaXoa of [false, true]) {
    const [a, b, c] = ids(3);
    const w = world({ live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]), lagReads: 1, behaviour: (n, body, st, del) => {
      if (n === 1) return lockResp([[b, PROMO]]);                                   // Shopee không xoá gì (a, c còn hiện sau vòng chờ) ⇒ gửi lại
      if (n === 2) { if (thatDaXoa) del(body); throw new Error("mất mạng"); }
      return null;
    } });
    const { r } = await run(w);
    assert.deepEqual(w.state.posts, [[a, b, c], [a, c]]);
    if (thatDaXoa) {
      assert.deepEqual(plain(r.uncertainIds), []);
      assert.deepEqual(plain(r.report.deletedItemIds.sort()), [a, c].sort());
    } else {
      assert.deepEqual(plain(r.uncertainIds.sort()), [a, c].sort());
      assert.equal(r.report.verified, false);
      assert.deepEqual(plain(r.report.notDeletedItemIds), []);
    }
  }
});

test("N9: refusal giống khoá nhưng parser chặt từ chối (code là chuỗi) ⇒ lỗi lô thường: vẫn có vòng chờ settle nên SP đã xoá (danh sách trễ) tính là đã mất (goneIds); SP còn lại chưa kết luận", async () => {
  const [a, b, c] = ids(3);
  const w = world({ live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]), lagReads: 2, behaviour: (n, body, st, del) => { del(body); return { status: 200, json: { code: "1000105005", message: lockMsg([[b, PROMO]]) } }; } });
  const { r } = await run(w);
  assert.equal(w.state.posts.length, 1);
  assert.equal(r.lockedItems, undefined);                                           // không phải khoá
  assert.deepEqual(plain(r.goneIds.sort()), [a, c].sort());                          // vòng chờ chạy: đọc lại thấy a, c đã mất
  assert.deepEqual(plain(r.uncertainIds), [b]);                                     // code lạ không phải từ chối rõ ⇒ b chưa kết luận (không "chưa xoá")
  assert.equal(r.report.verified, false);
});

test("C: Dừng NGAY TRONG vòng chờ sau khoá ⇒ không gửi lô bổ sung, SP không bị nêu không bị coi là 'chưa xoá' (chưa kết luận ⇒ verified:false), stopped:true", async () => {
  const [a, b, c] = ids(3);
  const control = core.makeStopControl();
  const w = world({ live: [a, b, c], hubItems: [a, b, c], locked: new Set([b]), behaviour: (n, body) => (n === 1 ? lockResp([[b, PROMO]]) : null) });   // Shopee không xoá a, c
  const { r } = await run(w, { control, sleep: async (ms) => { if (ms === 3000 && w.state.posts.length >= 1) control.stop(); } });
  assert.equal(w.state.posts.length, 1);
  assert.equal(r.stopped, true);
  assert.deepEqual(plain(r.uncertainIds.sort()), [a, c].sort());
  assert.equal(r.report.verified, false);
});
