// Xoá SP ĐANG BÁN theo yêu cầu của app (GĐ15 đợt 2) — phần thuần trong sync-core.js, với Seller Centre GIẢ có trạng thái (POST xoá thật sự đưa SP khỏi danh sách live,
// trừ `stubborn`) và Hub GIẢ (deps.getPending). Gồm các BẤT BIẾN: không bao giờ gửi id ngoài Items của Hub (kể cả id đang live); chỉ gửi id ∈ kế hoạch ∩ Items MỚI ∩ live MỚI;
// shop lệch → từ chối; requestId đổi / yêu cầu mất trước lô 1 → huỷ; đọc lại live lỗi / thiếu → không báo id nào đã xoá; Dừng; lô lỗi; cầu nối chỉ nhận đúng path.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const SRC = readSrc(fileURLToPath(new URL("../sync-core.js", import.meta.url)));
const BRIDGE_SRC = readSrc(fileURLToPath(new URL("../page-bridge.js", import.meta.url)));
const loadCore = () => {
  const ctx = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Map, Error, Promise, encodeURIComponent, console });
  vm.runInContext(SRC, ctx);
  return ctx.__shopeeSellerSyncCore;
};
const core = loadCore();
const plain = (v) => JSON.parse(JSON.stringify(v));
const ids = (n, from = 46_522_336_800) => Array.from({ length: n }, (_, i) => from + i);   // id > 2^31 như SP thật (46522336894)
const ok = (data) => ({ code: 0, message: "succ", data });
const tick = () => new Promise((r) => setTimeout(r, 0));
const DEL_LIVE = "/api/v3/product/delete_product/";
const URL_OK = `https://banhang.shopee.vn${DEL_LIVE}?version=3.1.0&SPC_CDS=cds-abc&SPC_CDS_VER=2`;

const hubJson = (hub) => ({
  ...(hub.mode === undefined ? {} : { mode: hub.mode }),                            // thiếu mode = Hub cũ (extension coi là unsold)
  requestId: hub.requestId, shopId: hub.shopId, createdAt: "2026-11-27T01:00:00Z", days: 90,
  items: hub.items.map((id) => ({ itemId: id, sku: `B${String(id).slice(-5)}`, name: `SP ${id}` })),
  excluded: (hub.excluded ?? []).map((id) => ({ itemId: id, reason: "sold-recently" })),
});

/**
 * Seller Centre + Hub giả. live: mảng id đang bán; drafts: mảng id bản nháp. hub: { requestId, shopId, items, excluded, none, error, status, currentError } (đổi được giữa chừng):
 * none / error áp cho `pending`; status (mặc định "pending") áp cho `current` (hỏi trước mỗi lô). shopId: shop của tab (đổi được). stubborn: id báo code 0 nhưng vẫn còn trong live.
 * staleReads: Shopee cập nhật chậm — sau POST, id đã xoá vẫn hiện trong live ở chừng này lần đọc live đầu. behaviour(n, body, state): ghi đè phản hồi POST thứ n.
 * liveFail(state) / draftFail(state): ném khi đọc live / bản nháp (mất mạng). liveTotalExtra / draftTotalExtra: Shopee báo total lớn hơn số SP đọc được. unconfirmed: yêu cầu cho getUnconfirmed.
 */
const world = ({
  live = [], drafts = [], hub = { requestId: 5, shopId: 7, items: [], excluded: [] }, shopId = 7, stubborn = new Set(), behaviour = null, liveFail = null, draftFail = null,
  liveTotalExtra = 0, draftTotalExtra = 0, staleReads = 0, unconfirmed = null, currentOf = null,
} = {}) => {
  const state = {
    live: [...live], drafts: [...drafts], hub: { ...hub }, shopId, gets: [], posts: [], hubCalls: 0, currentCalls: 0, bridgePings: 0, zombies: [], staleLeft: 0, unconfirmed,
  };
  const fetchJson = async (url) => {
    const u = new URL(url);
    state.gets.push(u.pathname);
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: state.shopId, name: `shop${state.shopId}` });
    if (u.pathname.endsWith("/search_product_list")) {
      if (liveFail?.(state)) throw new Error("mất mạng");
      const showZombies = state.staleLeft > 0;
      if (showZombies) state.staleLeft--;
      const ids = showZombies ? [...state.live, ...state.zombies] : state.live;
      return ok({ products: ids.map((id) => ({ id, name: `Live ${id}`, parent_sku: `L${id}` })), page_info: { cursor: "", total: ids.length + liveTotalExtra } });
    }
    if (u.pathname.endsWith("/get_draft_product_list")) {
      if (draftFail?.(state)) throw new Error("mất mạng (bản nháp)");
      const n = Number(u.searchParams.get("page_number"));
      const size = Math.min(Number(u.searchParams.get("page_size")), 48);
      const rows = state.drafts.slice((n - 1) * size, n * size).map((id) => ({ id, name: `Nháp ${id}`, parent_sku: `D${id}`, validation_flag: 31 }));
      return ok({ products: rows, page_info: { total: state.drafts.length + draftTotalExtra, page_number: n } });
    }
    throw new Error("URL lạ " + url);
  };
  const postJson = async (url, body) => {
    state.posts.push({ url, body: plain(body) });
    const custom = behaviour?.(state.posts.length, body, state);
    if (custom) return custom;
    for (const id of body.product_id_list) {
      const i = state.live.indexOf(id);
      if (i >= 0 && !stubborn.has(id)) {
        state.live.splice(i, 1);
        if (staleReads > 0) state.zombies.push(id);
      }
    }
    if (staleReads > 0) state.staleLeft = staleReads;
    return { status: 200, json: { code: 0, message: "success", data: {} } };
  };
  const getPending = async (shopIdAsked) => {
    state.hubCalls++;
    state.lastAsked = shopIdAsked;
    if (state.hub.error) return { ok: false, reason: state.hub.error };
    if (state.hub.none) return { ok: true, none: true };
    return { ok: true, pending: hubJson(state.hub) };
  };
  const getCurrent = async (shopIdAsked) => {
    state.currentCalls++;
    state.currentAsked = shopIdAsked;
    if (currentOf) return currentOf(state, state.currentCalls);
    if (state.hub.currentError) return { ok: false, reason: state.hub.currentError };
    const curMode = state.hub.currentMode === null ? undefined : state.hub.currentMode !== undefined ? state.hub.currentMode : state.hub.mode;   // currentMode: null = current KHÔNG có trường mode
    return { ok: true, current: { requestId: state.hub.requestId, shopId: state.hub.shopId, status: state.hub.status ?? "pending", createdAt: "2026-11-27T01:00:00Z", ...(curMode === undefined ? {} : { mode: curMode }) } };
  };
  const getUnconfirmed = async (shopIdAsked) => {
    state.unconfirmedAsked = shopIdAsked;
    if (state.unconfirmed === "error") return { ok: false, reason: "Hub tạm lỗi (HTTP 503)" };
    if (state.unconfirmed === null) return { ok: true, none: true };
    return { ok: true, unconfirmed: state.unconfirmed };
  };
  return { state, fetchJson, postJson, getPending, getCurrent, getUnconfirmed };
};

const mkDeps = (w, extra = {}) => {
  const waits = [];
  return {
    waits,
    deps: {
      fetchJson: w.fetchJson, postJson: w.postJson, getPending: w.getPending, getCurrent: w.getCurrent, getUnconfirmed: w.getUnconfirmed, bridgePing: async () => { w.state.bridgePings++; return true; },
      cds: "cds-abc", sleep: async (ms) => { waits.push(ms); }, random: () => 0.99, log: () => {}, ...extra,
    },
  };
};
const sentIds = (w) => w.state.posts.flatMap((p) => p.body.product_id_list);

/** Một lượt đầy đủ: prepare → confirm(typed = số SP sẽ xoá). */
const run = async (w, { typed, depsExtra } = {}) => {
  const { deps, waits } = mkDeps(w, depsExtra);
  const prep = await core.prepareDeleteLive(deps);
  assert.equal(prep.ok, true, prep.error);
  const r = await core.deleteLive(deps, prep.plan, typed ?? String(prep.plan.items.length));
  return { prep, r, waits, deps };
};

// ── Hàm thuần ──────────────────────────────────────────────────────────────────────────────────────────────────────────

test("parseDeletePending: autoDelete CHỈ true khi Hub gửi đúng boolean true (Hub cũ / chuỗi / số ⇒ false ⇒ app không tự xoá)", () => {
  const base = { requestId: 5, shopId: 7, items: [{ itemId: 1, sku: "a", name: "b" }] };
  assert.equal(core.parseDeletePending({ ...base, autoDelete: true }).autoDelete, true);
  for (const v of [undefined, false, null, "true", 1, "yes", [], {}]) assert.equal(core.parseDeletePending({ ...base, autoDelete: v }).autoDelete, false, JSON.stringify(v));
});

test("buildFinalizeEmptyReport: chỉ yêu cầu autoDelete; verified:true, 0 đã xoá, notDeleted = attempted = id Hub còn cho phép; qua được normalizeDeleteResult", async () => {
  const { normalizeDeleteResult } = await import("../hub-client.js");
  const rep = core.buildFinalizeEmptyReport({ autoDelete: true, requestId: 9, shopId: 7, hubItemIds: [3, 4, 4, -1, 1.5, "x"] });
  assert.deepEqual(plain(rep), { shopId: 7, requestId: 9, deletedItemIds: [], notDeletedItemIds: [3, 4], attemptedItemIds: [3, 4], verified: true, stopped: false, message: rep.message });
  assert.doesNotThrow(() => normalizeDeleteResult({ type: "SELLER_DEL_REQ_RESULT", ...rep }));
  assert.doesNotThrow(() => normalizeDeleteResult({ ...core.buildFinalizeEmptyReport({ autoDelete: true, requestId: 9, shopId: 7, hubItemIds: [] }) }));
  for (const p of [null, {}, { autoDelete: false, requestId: 9, shopId: 7 }, { autoDelete: "true", requestId: 9, shopId: 7 }, { autoDelete: true, requestId: 0, shopId: 7 }, { autoDelete: true, requestId: 9, shopId: "7" }])
    assert.equal(core.buildFinalizeEmptyReport(p), null, JSON.stringify(p));
});

test("parseDeletePending: nhận yêu cầu đúng hợp đồng (itemId > 2^31 vẫn nhận); sai dạng → ném, không đoán", () => {
  const good = core.parseDeletePending({
    requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", days: 90,
    items: [{ itemId: 46_522_336_894, sku: " B1 ", name: "Áo" }, { itemId: 46_522_336_879, sku: null, name: null }], excluded: [{ itemId: 9, reason: "sold-recently" }, { itemId: 10, reason: "too-new" }],
  });
  assert.deepEqual(plain(good), {
    requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", days: 90, mode: "unsold", confirmedCount: null, autoDelete: false,
    items: [{ id: 46_522_336_894, sku: "B1", name: "Áo" }, { id: 46_522_336_879, sku: null, name: null }], excluded: [{ id: 9, reason: "sold-recently" }, { id: 10, reason: "too-new" }],
  });
  const withItems = (items) => ({ requestId: 5, shopId: 7, items });
  const it = (itemId) => ({ itemId, sku: "B1", name: "a" });
  for (const [name, json] of [
    ["không phải object", "chuỗi"], ["null", null], ["mảng", []], ["thiếu requestId", { shopId: 7, items: [] }], ["requestId = 0", { requestId: 0, shopId: 7, items: [] }],
    ["thiếu shopId", { requestId: 5, items: [] }], ["items không phải mảng", { requestId: 5, shopId: 7, items: {} }], ["thiếu items", { requestId: 5, shopId: 7 }],
    ["itemId là chuỗi (hợp đồng: số)", withItems([it("46522336894")])], ["itemId thập phân", withItems([it(1.5)])], ["itemId = 0", withItems([it(0)])], ["itemId âm", withItems([it(-3)])],
    ["itemId > 2^53", withItems([it(2 ** 53 + 2)])], ["itemId thiếu", withItems([{ sku: "x" }])], ["phần tử không phải object", withItems([5])], ["itemId trùng", withItems([it(1), it(2), it(1)])],
    ["quá trần 1000 SP", withItems(ids(1001).map(it))],
  ]) assert.throws(() => core.parseDeletePending(json), /Hub trả yêu cầu xoá sai dạng/, name);
  assert.equal(core.parseDeletePending(withItems(ids(1000).map(it))).items.length, 1000);        // đúng trần thì nhận
});

test("deleteLiveOutcome: HTTP 200 + code 0 / error 0 mới là xong; {} chưa xác nhận; 429 / 403 dùng câu báo của cầu nối; code khác 0 / HTTP khác = lỗi", () => {
  const o = (status, json) => plain(core.deleteLiveOutcome(status, json, [1]));
  assert.equal(o(200, { code: 0, message: "success", data: {} }).ok, true);
  assert.equal(o(200, { error: 0 }).ok, true);
  assert.equal(o(200, {}).ok, false);
  assert.match(o(200, {}).reason, /chưa xác nhận/);
  assert.equal(o(200, { code: 5, message: "busy" }).ok, false);
  assert.equal(o(200, "ok").ok, false);
  assert.equal(o(500, { code: 0 }).ok, false);
  assert.equal(o(429, { code: 0 }).reason, core.RATE_LIMIT_MSG);
  assert.equal(o(403, { code: 0 }).reason, core.FORBIDDEN_MSG);
});

// ── Hỏi Hub / chuẩn bị ─────────────────────────────────────────────────────────────────────────────────────────────────

test("checkDeleteLiveRequest: chỉ hỏi (không đọc live, không POST); none / có yêu cầu / Hub lỗi / yêu cầu của shop khác", async () => {
  const w = world({ live: ids(10), hub: { requestId: 5, shopId: 7, items: ids(3), excluded: ids(2, 100) } });
  const { deps } = mkDeps(w);
  const r = await core.checkDeleteLiveRequest(deps);
  assert.deepEqual(plain([r.ok, r.none, r.shopId, r.request.requestId, r.request.count, r.request.itemCount, r.request.excludedCount]), [true, false, 7, 5, 5, 3, 2]);
  assert.equal(w.state.lastAsked, 7);                                             // hỏi theo shop_id của TAB
  assert.equal(w.state.posts.length, 0);
  assert.ok(!w.state.gets.some((g) => g.endsWith("/search_product_list")));        // không đọc live
  w.state.hub.none = true;
  assert.deepEqual(plain(await core.checkDeleteLiveRequest(deps)), { ok: true, none: true, shopId: 7, shopName: "shop7" });
  w.state.hub.none = false; w.state.hub.error = "Hub tạm lỗi (HTTP 503)";
  const e = await core.checkDeleteLiveRequest(deps);
  assert.equal(e.ok, false);
  assert.match(e.error, /không hỏi được Hub: Hub tạm lỗi \(HTTP 503\)/);
  w.state.hub.error = null; w.state.hub.shopId = 8;
  const m = await core.checkDeleteLiveRequest(deps);
  assert.equal(m.ok, false);
  assert.match(m.error, /shop_id 8.*shop_id 7/);
  assert.equal((await core.checkDeleteLiveRequest({ ...deps, cds: "" })).ok, false);
});

test("prepareDeleteLive: kế hoạch = Items của Hub ∩ live; đếm không còn bán / bị Hub loại; 5 SKU đầu; chưa POST gì", async () => {
  const hubItems = ids(12);
  const live = [...hubItems.slice(0, 9), ...ids(100, 900_000_000_000)];             // 3 SP của Hub không còn live; 100 SP live ngoài yêu cầu
  const w = world({ live, hub: { requestId: 5, shopId: 7, items: hubItems, excluded: ids(4, 100) } });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  assert.equal(prep.ok, true);
  assert.equal(prep.empty, false);
  const p = prep.plan;
  assert.deepEqual(plain([p.requestId, p.shopId, p.shopName, p.requested, p.notLive, p.excludedCount, p.items.length]), [5, 7, "shop7", 16, 3, 4, 9]);
  assert.deepEqual(plain(p.excludedReasons), [{ reason: "sold-recently", count: 4 }]);
  assert.deepEqual(plain(p.items.map((i) => i.id)), hubItems.slice(0, 9));          // đúng 9 id của Hub còn live — KHÔNG có id live nào ngoài yêu cầu
  assert.equal(p.preview.length, 5);
  assert.match(p.planId, /^p\d+-/);
  assert.equal(w.state.posts.length, 0);
  assert.equal(w.state.bridgePings, 0);
});

test("prepareDeleteLive: Hub không có yêu cầu → none (không đọc live); không SP nào còn live → empty; yêu cầu của shop KHÁC → từ chối kèm cả hai shop_id, không đọc live", async () => {
  const w = world({ live: ids(5), hub: { requestId: 5, shopId: 7, items: ids(3, 5_000), excluded: [] } });
  const { deps } = mkDeps(w);
  const empty = await core.prepareDeleteLive(deps);
  assert.deepEqual([empty.ok, empty.empty, empty.plan.items.length, empty.plan.notLive], [true, true, 0, 3]);
  w.state.hub.none = true;
  const getsBefore = w.state.gets.length;
  const none = await core.prepareDeleteLive(deps);
  assert.deepEqual(plain([none.ok, none.none]), [true, true]);
  assert.ok(!w.state.gets.slice(getsBefore).some((g) => g.endsWith("/search_product_list")));
  w.state.hub.none = false; w.state.hub.shopId = 8;
  const gets2 = w.state.gets.length;
  const wrong = await core.prepareDeleteLive(deps);
  assert.equal(wrong.ok, false);
  assert.match(wrong.error, /shop_id 8.*shop_id 7|shop_id 7.*shop_id 8/);
  assert.ok(!w.state.gets.slice(gets2).some((g) => g.endsWith("/search_product_list")));
});

test("prepareDeleteLive: Hub lỗi / trả sai dạng / đọc live thiếu / mất mạng → ok:false, không có kế hoạch", async () => {
  const base = { requestId: 5, shopId: 7, items: ids(3), excluded: [] };
  const w1 = world({ live: ids(3), hub: { ...base, error: "Shop này chưa ghép với shop bên check đơn trên Hub" } });
  assert.match((await core.prepareDeleteLive(mkDeps(w1).deps)).error, /chưa ghép với shop bên check đơn/);
  const w2 = world({ live: ids(3), hub: base });
  const bad = mkDeps(w2, { getPending: async () => ({ ok: true, pending: { requestId: 5, shopId: 7, items: [{ itemId: "1" }] } }) }).deps;
  assert.match((await core.prepareDeleteLive(bad)).error, /sai dạng/);
  const w3 = world({ live: ids(3), hub: base, liveTotalExtra: 50 });               // Shopee báo total lớn hơn số SP đọc được
  const short = await core.prepareDeleteLive(mkDeps(w3).deps);
  assert.equal(short.ok, false);
  assert.match(short.error, /chỉ đọc được 3\/53/);
  const w4 = world({ live: ids(3), hub: base, liveFail: () => true });
  const net = await core.prepareDeleteLive(mkDeps(w4).deps);
  assert.equal(net.ok, false);
  assert.match(net.error, /mất mạng/);
});

// ── Xoá ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

test("xoá 45 SP: lô 20/20/5, URL kèm version=3.1.0 + SPC_CDS, body CHỈ product_id_list, nghỉ 1–2 giây giữa lô, đọc lại live → deleted 45; báo cáo cho Hub đúng", async () => {
  const hubItems = ids(45);
  const w = world({ live: [...hubItems, ...ids(30, 900_000_000_000)], hub: { requestId: 5, shopId: 7, items: hubItems, excluded: [] } });
  const { prep, r, waits } = await run(w);
  assert.equal(prep.plan.items.length, 45);
  assert.deepEqual(w.state.posts.map((p) => p.body.product_id_list.length), [20, 20, 5]);
  assert.ok(w.state.posts.every((p) => p.url === URL_OK && Object.keys(p.body).join() === "product_id_list"));
  assert.deepEqual(plain(sentIds(w)), hubItems);                                  // đúng 45 id của Hub, đúng thứ tự
  assert.equal(w.state.bridgePings, 1);                                           // bắt tay cầu nối trước lô 1
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain([r.sentBatches, r.sentIds, r.totalBatches, r.deleted, r.requested, r.remainingTotal, r.remainingIds]), [3, 45, 3, 45, 45, 30, []]);
  assert.deepEqual(plain(r.report), { deletedItemIds: hubItems, notDeletedItemIds: [], attemptedItemIds: hubItems, verified: true, stopped: false, message: "đã xoá 45/45; còn 0 chưa xoá" });
  assert.equal(w.state.currentCalls, 3);                                          // R3: hỏi Hub trước MỖI lô
  assert.equal(w.state.live.length, 30);                                          // 30 SP live ngoài yêu cầu còn nguyên
  assert.ok(waits.filter((ms) => ms >= 1000 && ms <= 2000).length >= 2);          // nghỉ giữa các lô
  assert.equal(w.state.hubCalls, 2);                                              // prepare + hỏi LẠI ngay trước lô 1
});

test("BẤT BIẾN: không bao giờ gửi id ngoài Items của Hub, kể cả khi id đó đang live và nằm trong kế hoạch cũ — chỉ gửi kế hoạch ∩ Items MỚI ∩ live MỚI", async () => {
  const planned = ids(30);
  const w = world({ live: [...planned, ...ids(100, 900_000_000_000)], hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  assert.equal(prep.plan.items.length, 30);
  // Giữa prepare và xác nhận: Hub bỏ 5 SP khỏi yêu cầu (có đơn mới) và THÊM 4 SP lạ (đang live, không có trong kế hoạch); 3 SP của kế hoạch không còn live.
  const dropped = planned.slice(0, 5);
  const added = ids(4, 900_000_000_000);
  const gone = planned.slice(5, 8);
  w.state.hub.items = [...planned.slice(5), ...added];
  w.state.live = w.state.live.filter((id) => !gone.includes(id));
  const r = await core.deleteLive(deps, prep.plan, "30");
  assert.equal(r.ok, true, r.error);
  const sent = sentIds(w);
  assert.deepEqual(plain(sent), planned.slice(8));                                // 22 id: kế hoạch ∩ Items mới ∩ live mới
  for (const id of [...dropped, ...added, ...gone]) assert.ok(!sent.includes(id), `đã gửi nhầm ${id}`);
  assert.ok(sent.every((id) => planned.includes(id)));                            // MỌI id gửi đều thuộc kế hoạch đã hiện cho user
  assert.deepEqual(plain([r.shrunk.planned, r.shrunk.toSend, r.shrunk.notLive, r.shrunk.droppedByHub]), [30, 22, 3, 5]);
  assert.ok(added.every((id) => w.state.live.includes(id)));                      // SP lạ vẫn còn trên "Shopee"
  assert.deepEqual(plain(r.report.deletedItemIds), planned.slice(8));
});

test("ngay trước lô 1: yêu cầu bị THAY (requestId đổi) / MẤT / Hub lỗi / thành yêu cầu của shop khác → huỷ, KHÔNG POST, không có báo cáo", async () => {
  const planned = ids(25);
  for (const [name, mutate, re] of [
    ["requestId đổi", (h) => { h.requestId = 6; }, /bị huỷ \/ thay trên app \(lúc đọc #5, bây giờ #6\)/],
    ["yêu cầu mất", (h) => { h.none = true; }, /đã bị huỷ hoặc không còn trên app/],
    ["Hub lỗi", (h) => { h.error = "Hub tạm lỗi (HTTP 503)"; }, /không hỏi được Hub: Hub tạm lỗi/],
    ["yêu cầu của shop khác", (h) => { h.shopId = 9; }, /shop_id 9/],
  ]) {
    const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
    const { deps } = mkDeps(w);
    const prep = await core.prepareDeleteLive(deps);
    mutate(w.state.hub);
    const r = await core.deleteLive(deps, prep.plan, "25");
    assert.equal(r.ok, false, name);
    assert.match(r.error, re, name);
    assert.equal(w.state.posts.length, 0, name);
    assert.equal(r.report, null, name);
    assert.equal(r.sentAny, false, name);
  }
});

test("shop của tab đổi giữa prepare và xác nhận → huỷ, không POST; đổi giữa hai lô → dừng, không gửi nữa, không đồng bộ, báo cáo KHÔNG nêu id nào", async () => {
  const planned = ids(45);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  w.state.shopId = 8;
  const r1 = await core.deleteLive(deps, prep.plan, "45");
  assert.equal(r1.ok, false);
  assert.match(r1.error, /shop đã đổi \(lúc đọc 7, bây giờ 8\)/);
  assert.equal(w.state.posts.length, 0);

  const w2 = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, behaviour: (n, _b, st) => { if (n === 1) st.shopId = 8; } });
  const { prep: p2, r } = await run(w2);
  assert.equal(p2.plan.items.length, 45);
  assert.equal(w2.state.posts.length, 1);                                         // lô 2 không đi
  assert.deepEqual(plain([r.shopChanged, r.skipSync, r.ok, r.sentAny]), [true, true, false, true]);
  assert.deepEqual(plain(r.report), { deletedItemIds: [], notDeletedItemIds: [], attemptedItemIds: planned.slice(0, 20), verified: false, stopped: true, message: r.report.message });
  assert.match(r.report.message, /chưa xác nhận được/);
});

test("gõ sai số: không làm gì (không đọc live, không hỏi Hub lại, không POST), typedMismatch để gõ lại", async () => {
  const planned = ids(25);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  const getsBefore = w.state.gets.length;
  const hubBefore = w.state.hubCalls;
  for (const typed of ["24", "26", "", "abc", "25abc", undefined, "0"]) {
    const r = await core.deleteLive(deps, prep.plan, typed);
    assert.equal(r.typedMismatch, true, String(typed));
    assert.match(r.error, /không khớp số SP sẽ xoá \(25\)/);
    assert.equal(r.report, null);
  }
  assert.equal(w.state.posts.length, 0);
  assert.equal(w.state.gets.length, getsBefore);
  assert.equal(w.state.hubCalls, hubBefore);
  const good = await core.deleteLive(deps, prep.plan, " 25 ");                     // khoảng trắng hai đầu thì được
  assert.equal(good.ok, true, good.error);
});

test("kế hoạch bị tráo (id không hợp lệ / thiếu requestId / rỗng) → ném trước mọi lần đọc, không POST; không có cầu nối (bridgePing) → không gửi", async () => {
  const planned = ids(3);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  const forged = (items) => ({ ...prep.plan, items });
  for (const items of [[{ id: "46522336800" }], [{ id: 1.5 }], [{ id: -1 }], [{ id: null }]]) {
    const r = await core.deleteLive(deps, forged(items), "1");
    assert.equal(r.ok, false);
    assert.match(r.error, /id xoá không hợp lệ/);
  }
  assert.equal((await core.deleteLive(deps, { ...prep.plan, requestId: undefined }, "3")).ok, false);
  assert.equal((await core.deleteLive(deps, forged([]), "0")).ok, false);
  assert.equal(w.state.posts.length, 0);
  const noBridge = await core.deleteLive({ ...deps, bridgePing: undefined }, prep.plan, "3");
  assert.deepEqual(plain([noBridge.ok, noBridge.sentAny, noBridge.error]), [false, false, core.BRIDGE_MISSING_MSG]);
  const deadBridge = await core.deleteLive({ ...deps, bridgePing: async () => false }, prep.plan, "3");
  assert.equal(deadBridge.error, core.BRIDGE_MISSING_MSG);
  assert.equal(w.state.posts.length, 0);
  assert.equal((await core.deleteLive({ ...deps, getPending: undefined }, prep.plan, "3")).ok, false);
});

test("đọc lại SAU khi xoá lỗi / thiếu / đổi shop (live HOẶC bản nháp) → verified:false, KHÔNG báo id nào đã xoá / chưa xoá, nhưng LUÔN kèm attemptedItemIds; kể cả khi SP thật sự đã mất", async () => {
  const planned = ids(45);
  const cases = [
    ["live: mất mạng", { liveFail: (st) => st.posts.length > 0 }],
    ["live: đọc thiếu (Shopee báo total lớn hơn)", { custom: "liveShort" }],
    ["shop đổi khi đọc lại", { custom: "shop" }],
    ["bản nháp: mất mạng", { draftFail: (st) => st.posts.length > 0 }],
    ["bản nháp: đọc thiếu (total lớn hơn số SP)", { custom: "draftShort" }],
  ];
  for (const [name, opt] of cases) {
    const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, liveFail: opt.liveFail ?? null, draftFail: opt.draftFail ?? null });
    if (opt.custom === "liveShort" || opt.custom === "draftShort") {
      const orig = w.fetchJson;
      const tail = opt.custom === "liveShort" ? "/search_product_list" : "/get_draft_product_list";
      w.fetchJson = async (url) => {
        const j = await orig(url);
        if (w.state.posts.length > 0 && new URL(url).pathname.endsWith(tail)) j.data.page_info.total = 500;
        return j;
      };
    }
    if (opt.custom === "shop") {
      const orig = w.fetchJson;
      w.fetchJson = async (url) => {
        if (w.state.posts.length >= 3 && new URL(url).pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 8, name: "shop8" });
        return orig(url);
      };
    }
    const { r } = await run(w);
    assert.equal(w.state.posts.length, 3, name);                                  // đã gửi hết các lô (SP thật sự đã mất trên "Shopee")
    assert.equal(w.state.live.length, 0, name);
    assert.equal(r.deleted, null, name);                                          // KHÔNG biết đã xoá bao nhiêu
    assert.equal(r.remainingTotal, null, name);
    assert.deepEqual(plain(r.report.deletedItemIds), [], name);
    assert.deepEqual(plain(r.report.notDeletedItemIds), [], name);
    assert.deepEqual(plain(r.report.attemptedItemIds), planned, name);            // Hub biết đã gửi những id nào → xác nhận lại sau được
    assert.equal(r.report.verified, false, name);
    assert.equal(r.report.stopped, false, name);                                  // lượt chạy hết các lô — chỉ phần xác nhận hỏng (không còn gửi "stopped:true" cho việc này)
    assert.match(r.report.message, /chưa xác nhận được/, name);
    assert.equal(r.ok, false, name);
  }
});

test("Dừng: bấm Dừng khi đang nghỉ giữa hai lô → không gửi lô sau; đọc lại rồi báo đúng phần đã xoá (stopped:true); Dừng từ đầu → không POST, không báo cáo", async () => {
  const planned = ids(45);
  const mk = () => world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const w = mk();
  const control = core.makeStopControl();
  const { r } = await run(w, { depsExtra: { control, sleep: async () => { if (w.state.posts.length >= 1) control.stop(); } } });
  assert.equal(w.state.posts.length, 1);
  assert.equal(r.stopped, true);
  assert.equal(r.sentBatches, 1);
  assert.deepEqual(plain(r.report.deletedItemIds), planned.slice(0, 20));
  assert.deepEqual(plain(r.report.notDeletedItemIds), []);
  assert.equal(r.report.stopped, true);
  assert.equal(w.state.live.length, 25);

  const w2 = mk();
  const c2 = core.makeStopControl();
  c2.stop();
  const { r: r2 } = await run(w2, { depsExtra: { control: c2 } });
  assert.equal(w2.state.posts.length, 0);
  assert.deepEqual(plain([r2.ok, r2.stopped, r2.report]), [true, true, null]);
});

test("lô lỗi → dừng ngay, không gửi lô sau. T4: CHỈ Shopee TỪ CHỐI RÕ (HTTP 200 + code / error là số khác 0, hoặc 429 / 403) mới là notDeleted chắc chắn (verified:true); 5xx / non-JSON / 200 thiếu code / code chuỗi / lỗi mạng / bridge timeout mà id còn hiện → CHƯA kết luận (verified:false)", async () => {
  const planned = ids(45);
  const definite = {
    "code khác 0": [() => ({ status: 200, json: { code: 7, message: "busy" } }), /code=7/],
    "error khác 0 (không có code)": [() => ({ status: 200, json: { error: 5, message: "no" } }), /error=5/],
    "code 0 nhưng error khác 0": [() => ({ status: 200, json: { code: 0, error: 3 } }), /error=3/],
    "429": [() => ({ status: 429, json: {} }), new RegExp(core.RATE_LIMIT_MSG.slice(0, 15))],
    "403": [() => ({ status: 403, json: {} }), new RegExp(core.FORBIDDEN_MSG.slice(0, 15))],
  };
  const mk = (behaviour) => world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, behaviour });
  for (const [name, [resp, re]] of Object.entries(definite)) {
    const w = mk((n, b, st) => (n === 2 ? resp(b, st) : null));
    const { r } = await run(w);
    assert.equal(w.state.posts.length, 2, name);                                  // lô 3 không đi
    assert.equal(r.ok, false, name);
    assert.equal(r.failedBatch, 2, name);
    assert.match(r.error, re, name);
    if (name === "429" || name === "403") assert.ok(r.error.includes(`[lệnh: ${core.API.deleteLive}]`), `${name}: ${r.error}`);   // nêu lệnh POST bị từ chối (chỉ path)
    else assert.ok(!r.error.includes("[lệnh:"), name);
    assert.deepEqual(plain(r.report.deletedItemIds), planned.slice(0, 20), name);
    assert.deepEqual(plain(r.report.notDeletedItemIds), planned.slice(20, 40), name);   // Shopee từ chối rõ + còn live → chắc chắn chưa xoá
    assert.deepEqual(plain([r.report.verified, r.report.stopped, r.uncertainIds]), [true, true, []], name);
  }
  const unclear = {
    "HTTP 500": () => ({ status: 500, json: { code: 0 } }),
    "HTTP 504 (gateway timeout)": () => ({ status: 504, json: {} }),
    "200 thiếu code ({})": () => ({ status: 200, json: {} }),
    "200 chỉ có message / data": () => ({ status: 200, json: { message: "success", data: { result: [] } } }),
    "200 body không phải JSON": () => ({ status: 200, json: null }),
    "200 code là chuỗi": () => ({ status: 200, json: { code: "7" } }),
    "200 code 0 kèm danh sách lỗi theo id": () => ({ status: 200, json: { code: 0, failed_ids: [1] } }),
    "400 / 404": () => ({ status: 404, json: { code: 5 } }),
    "lỗi mạng / bridge timeout": () => { throw new Error("trang không trả lời sau 65 giây"); },
  };
  for (const [name, resp] of Object.entries(unclear)) {
    const w = mk((n, b, st) => (n === 2 ? resp(b, st) : null));
    const { r } = await run(w);
    assert.equal(w.state.posts.length, 2, name);                                  // hành vi DỪNG không đổi: lô 3 không đi
    assert.equal(r.ok, false, name);
    assert.equal(r.failedBatch, 2, name);
    assert.deepEqual(plain(r.uncertainIds), planned.slice(20, 40), name);         // id lô lỗi-không-rõ còn hiện → chưa kết luận
    assert.deepEqual(plain([r.report.verified, r.report.deletedItemIds, r.report.notDeletedItemIds, r.report.stopped]), [false, [], [], true], name);
    assert.deepEqual(plain(r.report.attemptedItemIds), planned.slice(0, 40), name);
    assert.match(r.report.message, /chưa kết luận: 20 SP Shopee báo đã xoá nhưng vẫn còn hiện/, name);
  }
  // Lô lỗi-không-rõ nhưng thật ra ĐÃ xoá (mất response / 504 sau khi xoá): đọc lại là sự thật → deleted gồm cả lô đó, verified:true.
  for (const resp of [() => { throw new Error("Failed to fetch"); }, () => ({ status: 504, json: {} }), () => ({ status: 200, json: { message: "success" } })]) {
    const w = mk((n, b, st) => {
      if (n !== 2) return null;
      for (const id of b.product_id_list) st.live.splice(st.live.indexOf(id), 1);
      return resp();
    });
    const { r } = await run(w);
    assert.equal(w.state.posts.length, 2);
    assert.deepEqual(plain(r.report.deletedItemIds), planned.slice(0, 40));
    assert.deepEqual(plain([r.report.notDeletedItemIds, r.report.verified]), [[], true]);
  }
});

test("deleteLiveOutcome.definite: chỉ HTTP 200 + code / error là SỐ khác 0, hoặc 429 / 403; thành công thì không có", () => {
  const o = (status, json) => plain(core.deleteLiveOutcome(status, json, [1]));
  for (const [status, json] of [[200, { code: 7 }], [200, { error: 1 }], [200, { code: -1 }], [200, { code: 0, error: 2 }], [429, {}], [403, null]]) assert.equal(o(status, json).definite, true, JSON.stringify([status, json]));
  for (const [status, json] of [[500, { code: 7 }], [502, {}], [504, null], [404, { code: 7 }], [400, { code: 7 }], [200, {}], [200, null], [200, "ok"], [200, { message: "success", data: {} }], [200, { code: "7" }], [200, { code: null, error: "x" }], [200, { code: 0, failed_ids: [1] }]]) {
    const r = o(status, json);
    assert.equal(r.ok, false, JSON.stringify([status, json]));
    assert.equal(r.definite, false, JSON.stringify([status, json]));
  }
  assert.equal(o(200, { code: 0 }).ok, true);
  assert.equal(o(200, { code: 0 }).definite, false);
});

test("S3: lô Shopee báo xong (code 0) mà đọc lại vẫn còn SP → CHƯA kết luận (không phải notDeleted): cả lượt verified:false, không id nào deleted / notDeleted, message nói rõ N SP; r.ok = false", async () => {
  const planned = ids(25);
  const stubborn = new Set([planned[3], planned[22]]);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, stubborn });
  const { r, waits } = await run(w);
  assert.equal(r.ok, false);
  assert.deepEqual(plain(r.uncertainIds), [planned[3], planned[22]]);
  assert.equal(waits.filter((ms) => ms === 3000).length, 2);                     // đã chờ đủ 2 lần rồi mới nói "chưa kết luận"
  assert.deepEqual(plain([r.report.verified, r.report.deletedItemIds, r.report.notDeletedItemIds]), [false, [], []]);
  assert.deepEqual(plain(r.report.attemptedItemIds), planned);
  assert.match(r.report.message, /chưa kết luận: 2 SP Shopee báo đã xoá nhưng vẫn còn hiện/);
  assert.match(r.report.message, /xác nhận lại sau vài phút/);
  assert.equal(r.report.stopped, false);
});

test("không SP nào giao (cả kế hoạch không còn live) → không POST, không báo cáo, ok", async () => {
  const planned = ids(5);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  w.state.live = [];                                                              // bán xong / xoá tay trước khi bấm xác nhận
  const r = await core.deleteLive(deps, prep.plan, "5");
  assert.deepEqual(plain([r.ok, r.sentAny, r.requested, r.report]), [true, false, 0, null]);
  assert.equal(w.state.posts.length, 0);
});

test("buildDeleteLiveReport: chưa POST → null; đọc lại được → theo goneIds / remainingIds; thiếu đọc lại → rỗng + stopped", () => {
  assert.equal(core.buildDeleteLiveReport({ postsIssued: 0 }), null);
  const verified = core.buildDeleteLiveReport({ postsIssued: 2, remainingTotal: 4, goneIds: [1, 2], remainingIds: [3], attemptedIds: [1, 2, 3], requested: 3, stopped: false, failedBatch: null });
  assert.deepEqual(plain(verified), { deletedItemIds: [1, 2], notDeletedItemIds: [3], attemptedItemIds: [1, 2, 3], verified: true, stopped: false, message: "đã xoá 2/3; còn 1 chưa xoá" });
  const failed = core.buildDeleteLiveReport({ postsIssued: 2, remainingTotal: 4, goneIds: [1], remainingIds: [2], attemptedIds: [1, 2], requested: 2, failedBatch: 2, error: "Dừng do lỗi lô 2/3 (HTTP 500)" });
  assert.equal(failed.stopped, true);
  assert.match(failed.message, /lỗi ở lô 2/);
  for (const r of [
    { postsIssued: 1, remainingTotal: null, goneIds: undefined, attemptedIds: [1, 2], error: "mất mạng" },
    { postsIssued: 1, remainingTotal: 5, shopChanged: true, goneIds: [1], remainingIds: [], attemptedIds: [1, 2] },
    { postsIssued: 1, remainingTotal: 5, goneIds: undefined, remainingIds: [], attemptedIds: [1, 2] },
  ]) {
    const rep = core.buildDeleteLiveReport(r);
    assert.deepEqual(plain([rep.deletedItemIds, rep.notDeletedItemIds, rep.attemptedItemIds, rep.verified]), [[], [], [1, 2], false]);
    assert.match(rep.message, /chưa xác nhận được/);
  }
});

// ── Phiên + cầu nối ─────────────────────────────────────────────────────────────────────────────────────────────────────

test("createDeleteLiveSession: một lượt một lúc; Dừng chỉ có tác dụng khi đang chạy; Huỷ ngay sau begin vẫn dừng được", async () => {
  const planned = ids(45);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  const session = core.createDeleteLiveSession();
  assert.equal(session.stop(), false);
  const h = session.begin();
  assert.equal(session.running, true);
  assert.equal(session.begin(), null);                                            // lượt thứ hai bị từ chối
  assert.equal((await session.run(deps, prep.plan, "45")).ok, false);
  assert.equal(session.stop(), true);                                             // dừng NGAY sau begin, trước khi chạy
  const r = await h.run(deps, prep.plan, "45");
  assert.equal(w.state.posts.length, 0);
  assert.deepEqual(plain([r.ok, r.stopped]), [true, true]);
  assert.equal(session.running, false);
});

test("makeBridgePostJson: path xoá SP đang bán chỉ nhận ĐÚNG URL delete_product (cùng origin); makePostJson (xoá bản nháp) chặn URL này; hàm mặc định cũng chỉ gửi API này (publish_product không còn đường nào); path lạ bị chặn", async () => {
  const sent = [];
  const listeners = new Set();
  const win = {
    location: { origin: "https://banhang.shopee.vn" },
    addEventListener: (t, f) => { if (t === "message") listeners.add(f); }, removeEventListener: (t, f) => { listeners.delete(f); },
    postMessage: (data) => { sent.push(data); },
    deliver: (ev) => { for (const f of [...listeners]) f(ev); },
  };
  const mk = (path) => core.makeBridgePostJson({ win, setTimer: setTimeout, clearTimer: clearTimeout, timeoutMs: 1000, ...(path ? { path } : {}) });
  const del = mk(core.API.deleteLive);
  const pending = del(URL_OK, { product_id_list: [46_522_336_894, 46_522_336_879] });
  await tick();
  assert.equal(sent.length, 1);
  assert.deepEqual(plain([sent[0].tag, sent[0].kind, sent[0].url, sent[0].body]), [core.BRIDGE_TAG, "req", URL_OK, { product_id_list: [46_522_336_894, 46_522_336_879] }]);
  win.deliver({ source: win, origin: win.location.origin, data: { tag: core.BRIDGE_TAG, kind: "res", id: sent[0].id, status: 200, text: '{"code":0}' } });
  assert.deepEqual(plain(await pending), { status: 200, json: { code: 0 } });
  for (const bad of [
    "https://banhang.shopee.vn/api/tool/mass_product/publish_product/?SPC_CDS=x", "https://banhang.shopee.vn/api/tool/mass_product/delete_product/?SPC_CDS=x",
    "https://evil.example.com" + DEL_LIVE, "http://banhang.shopee.vn" + DEL_LIVE, "https://banhang.shopee.vn.evil.com" + DEL_LIVE, "https://banhang.shopee.vn" + DEL_LIVE + "../x",
    "https://banhang.shopee.vn/api/v3/product/delete_product", "không phải url",
  ]) await assert.rejects(() => del(bad, { product_id_list: [1] }), Error, bad);
  assert.equal(sent.length, 1);                                                   // URL xấu không gửi tin cho trang
  // hàm mặc định chỉ còn API xoá SP đang bán: publish_product (đã bỏ — hiển thị lái giao diện) bị chặn trước khi gửi tin
  await assert.rejects(() => mk()("https://banhang.shopee.vn/api/tool/mass_product/publish_product/?SPC_CDS=x", { unpublished_ids: [1], unlisted: false }), /URL ngoài API xoá SP đang bán/);
  assert.equal(sent.length, 1);
  // path ngoài danh sách (API xoá bản nháp, đường đọc, publish_product, linh tinh) không tạo được hàm cầu nối
  for (const path of [core.API.deleteDraft, "/api/tool/mass_product/publish_product/", core.API.live, "/api/v3/product/delete_product", "/", "__proto__"]) {
    await assert.rejects(() => mk(path)(`https://banhang.shopee.vn${path}`, { product_id_list: [1] }), /không được phép đi qua cầu nối/, path);
  }
  assert.equal(sent.length, 1);
  // đường isolated (xoá bản nháp) không gửi được API xoá SP đang bán
  const calls = [];
  const fetchImpl = async (url, init) => { calls.push({ url, init }); return { status: 200, json: async () => ({ code: 0 }) }; };
  await assert.rejects(() => core.makePostJson(fetchImpl)(URL_OK, { unpublished_ids: [1] }), /URL ngoài API xoá bản nháp/);
  assert.equal(calls.length, 0);
});

test("page-bridge.js (main world): nhận path xoá SP đang bán với body { product_id_list: [số nguyên dương…] }; từ chối body lạ / API xoá bản nháp; publish_product bị từ chối (cầu nối không còn đường hiển thị)", async () => {
  const fetched = [];
  const out = [];
  const ls = new Set();
  const loc = { origin: "https://banhang.shopee.vn" };
  const pageCtx = vm.createContext({ URL, JSON, Promise, Error, Object, String, Array, Number, AbortController, setTimeout, clearTimeout });
  pageCtx.window = pageCtx;
  pageCtx.location = loc;
  pageCtx.addEventListener = (t, f) => { if (t === "message") ls.add(f); };
  pageCtx.postMessage = (data) => { out.push(data); };
  pageCtx.fetch = async (u, init) => { fetched.push({ u, init }); return { status: 200, text: async () => '{"code":0}' }; };
  vm.runInContext(BRIDGE_SRC, pageCtx);
  const pageWin = vm.runInContext("window", pageCtx);
  const send = async (data) => { for (const f of [...ls]) f({ source: pageWin, origin: loc.origin, data }); await tick(); await tick(); };
  const req = (body, url = URL_OK, id = "r1") => ({ tag: core.BRIDGE_TAG, kind: "req", id, url, body });

  await send(req({ product_id_list: [46_522_336_894, 46_522_336_879] }));
  assert.equal(fetched.length, 1);
  assert.equal(fetched[0].u, URL_OK);
  assert.deepEqual(plain([fetched[0].init.method, fetched[0].init.credentials, fetched[0].init.headers["Content-Type"]]), ["POST", "include", "application/json;charset=UTF-8"]);
  assert.equal(fetched[0].init.body, '{"product_id_list":[46522336894,46522336879]}');
  assert.deepEqual(plain(out.splice(0)), [{ tag: core.BRIDGE_TAG, kind: "res", id: "r1", status: 200, text: '{"code":0}' }]);

  for (const [name, body] of [
    ["khoá thừa", { product_id_list: [1], unlisted: false }], ["khoá lạ", { unpublished_ids: [1] }], ["rỗng", { product_id_list: [] }], ["không phải mảng", { product_id_list: 5 }],
    ["id là chuỗi", { product_id_list: ["46522336894"] }], ["id thập phân", { product_id_list: [1.5] }], ["id = 0", { product_id_list: [0] }], ["id âm", { product_id_list: [-4] }],
    ["id > 2^53", { product_id_list: [2 ** 53 + 2] }], ["id null", { product_id_list: [null] }], ["quá 100 id", { product_id_list: ids(101) }], ["object rỗng", {}],
  ]) {
    await send(req(body, URL_OK, "r2"));
    const o = out.splice(0);
    assert.equal(o.length, 1, name);
    assert.match(o[0].error, /body xoá SP đang bán không hợp lệ/, name);
  }
  assert.equal(fetched.length, 1);                                                // body xấu không gọi fetch
  await send(req({ product_id_list: ids(100) }, URL_OK, "r5"));                   // đúng trần 100 id thì được
  assert.equal(fetched.length, 2);
  out.splice(0);

  for (const bad of ["https://banhang.shopee.vn/api/tool/mass_product/delete_product/?SPC_CDS=x", "https://evil.example.com" + DEL_LIVE, "http://banhang.shopee.vn" + DEL_LIVE,
    "https://banhang.shopee.vn/api/v3/mpsku/list/v2/get_draft_product_list", "https://banhang.shopee.vn/api/v3/product/delete_product"]) {
    await send(req({ product_id_list: [1] }, bad, "r3"));
    const o = out.splice(0);
    assert.match(o[0].error, /URL/, bad);
  }
  assert.equal(fetched.length, 2);

  // publish_product không còn đi qua cầu nối: bị từ chối, không fetch
  const pub = `https://banhang.shopee.vn/api/tool/mass_product/publish_product/?SPC_CDS=x&SPC_CDS_VER=2`;
  await send(req({ unpublished_ids: [1], unlisted: false }, pub, "r4"));
  assert.match(out.splice(0)[0].error, /URL ngoài API xoá SP đang bán/);
  assert.equal(fetched.length, 2);
});

test("assertDeleteLiveBody (lớp chặn cuối trước POST): chỉ cho body { product_id_list } mà MỌI id ∈ danh sách được phép; id lạ (kể cả đang live) / chưa có danh sách / khoá thừa / rỗng → ném", () => {
  const allowed = new Set([46_522_336_894, 46_522_336_879]);
  assert.doesNotThrow(() => core.assertDeleteLiveBody({ product_id_list: [46_522_336_894] }, allowed));
  assert.doesNotThrow(() => core.assertDeleteLiveBody({ product_id_list: [46_522_336_894, 46_522_336_879] }, allowed));
  for (const [name, body, set] of [
    ["id ngoài danh sách", { product_id_list: [46_522_336_894, 46_522_336_999] }, allowed], ["chưa có danh sách (null)", { product_id_list: [46_522_336_894] }, null],
    ["danh sách không phải Set", { product_id_list: [46_522_336_894] }, [46_522_336_894]], ["khoá thừa", { product_id_list: [46_522_336_894], unlisted: false }, allowed],
    ["khoá lạ", { unpublished_ids: [46_522_336_894] }, allowed], ["rỗng", { product_id_list: [] }, allowed], ["không phải mảng", { product_id_list: 46_522_336_894 }, allowed],
    ["id dạng chuỗi", { product_id_list: ["46522336894"] }, allowed], ["body null", null, allowed], ["body mảng", [46_522_336_894], allowed],
  ]) assert.throws(() => core.assertDeleteLiveBody(body, set), /chặn: lô xoá có id ngoài danh sách được phép/, name);
});

// ══ Vòng sửa 1 (sau phản biện 2026-11-27) ═══════════════════════════════════════════════════════════════════════════════════════════════

test("judgeDeleteCurrent: chỉ cho gửi khi yêu cầu MỚI NHẤT của shop là đúng #requestId và còn pending; mọi trường hợp khác (huỷ / thay / Hub lỗi / sai dạng) → câu lý do để dừng", () => {
  const plan = { requestId: 5, shopId: 7, mode: "unsold" };
  const cur = (o = {}) => ({ ok: true, current: { requestId: 5, shopId: 7, status: "pending", ...o } });
  assert.equal(core.judgeDeleteCurrent(cur(), plan, 0), null);
  assert.match(core.judgeDeleteCurrent(cur({ status: "cancelled" }), plan, 1), /đã bị huỷ \/ thay trên app \(trạng thái trên Hub: cancelled\)/);
  for (const status of ["done", "unconfirmed", "", "PENDING"]) assert.notEqual(core.judgeDeleteCurrent(cur({ status }), plan, 1), null, status);
  assert.match(core.judgeDeleteCurrent(cur({ requestId: 6 }), plan, 1), /lượt này #5, Hub đang có #6/);
  assert.match(core.judgeDeleteCurrent(cur({ shopId: 9 }), plan, 1), /shop_id 9/);
  assert.match(core.judgeDeleteCurrent({ ok: true, none: true }, plan, 1), /không còn yêu cầu nào/);
  assert.match(core.judgeDeleteCurrent({ ok: false, reason: "Hub tạm lỗi (HTTP 503)" }, plan, 1), /không hỏi được Hub trước lô 2 \(Hub tạm lỗi \(HTTP 503\)\) — dừng/);
  for (const bad of [null, undefined, "x", {}, { ok: true }, { ok: true, current: "x" }, { ok: true, current: { requestId: 5, shopId: 7 } }, { ok: true, current: { requestId: "5", shopId: 7, status: "pending" } }]) {
    assert.notEqual(core.judgeDeleteCurrent(bad, plan, 0), null, JSON.stringify(bad));
  }
});

test("R3: hỏi Hub TRƯỚC MỖI lô — Hub huỷ / thay / không còn / lỗi / sai dạng giữa hai lô → dừng như bấm Dừng (không gửi lô sau), đọc lại rồi báo phần đã xoá kèm lý do", async () => {
  const planned = ids(45);
  const mk = (extra) => world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, ...extra });
  const variants = [
    ["huỷ trên app", { behaviour: (n, _b, st) => { if (n === 1) st.hub.status = "cancelled"; return null; } }, /trạng thái trên Hub: cancelled/],
    ["bị thay bằng yêu cầu khác", { behaviour: (n, _b, st) => { if (n === 1) st.hub.requestId = 6; return null; } }, /lượt này #5, Hub đang có #6/],
    ["Hub trả yêu cầu của shop khác", { behaviour: (n, _b, st) => { if (n === 1) st.hub.shopId = 9; return null; } }, /shop_id 9/],
    ["Hub lỗi tạm", { currentOf: (_st, n) => (n >= 2 ? { ok: false, reason: "Hub tạm lỗi (HTTP 503)" } : { ok: true, current: { requestId: 5, shopId: 7, status: "pending" } }) }, /không hỏi được Hub trước lô 2.*503/],
    ["Hub không còn yêu cầu", { currentOf: (_st, n) => (n >= 2 ? { ok: true, none: true } : { ok: true, current: { requestId: 5, shopId: 7, status: "pending" } }) }, /không còn yêu cầu nào/],
    ["Hub trả sai dạng", { currentOf: (_st, n) => (n >= 2 ? { ok: true, current: { nonsense: 1 } } : { ok: true, current: { requestId: 5, shopId: 7, status: "pending" } }) }, /sai dạng/],
    ["đường hỏi Hub ném lỗi", { currentOf: (_st, n) => { if (n >= 2) throw new Error("ECONNRESET"); return { ok: true, current: { requestId: 5, shopId: 7, status: "pending" } }; } }, /không hỏi được Hub trước lô 2.*ECONNRESET/],
  ];
  for (const [name, extra, re] of variants) {
    const w = mk(extra);
    const { r } = await run(w);
    assert.equal(w.state.posts.length, 1, name);                                  // lô 2, 3 KHÔNG đi
    assert.equal(r.stopped, true, name);
    assert.match(r.stopReason, re, name);
    assert.equal(r.sentBatches, 1, name);
    assert.deepEqual(plain(r.report.deletedItemIds), planned.slice(0, 20), name); // vẫn đọc lại và báo phần đã xoá thật
    assert.deepEqual(plain(r.report.notDeletedItemIds), [], name);
    assert.equal(r.report.verified, true, name);
    assert.equal(r.report.stopped, true, name);
    assert.match(r.report.message, re, name);                                     // lý do dừng đi theo báo cáo
  }
});

test("R3: yêu cầu bị huỷ NGAY trước lô 1 (hỏi Hub lần đầu) → không POST, không đọc lại, không báo cáo; số lần hỏi = số lô khi không có gì lạ", async () => {
  const planned = ids(25);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, currentOf: () => ({ ok: true, current: { requestId: 5, shopId: 7, status: "cancelled" } }) });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  const liveReadsBefore = w.state.gets.filter((g) => g.endsWith("/search_product_list")).length;
  const r = await core.deleteLive(deps, prep.plan, "25");
  assert.deepEqual(plain([r.ok, r.sentAny, r.report, r.attemptedIds]), [false, false, null, []]);
  assert.match(r.error, /trạng thái trên Hub: cancelled/);
  assert.equal(w.state.posts.length, 0);
  assert.equal(w.state.gets.filter((g) => g.endsWith("/search_product_list")).length, liveReadsBefore + 1);   // chỉ lần đọc `fresh`, không đọc lại xác nhận
  const w2 = world({ live: ids(45), hub: { requestId: 5, shopId: 7, items: ids(45), excluded: [] } });
  await run(w2);
  assert.equal(w2.state.currentCalls, 3);                                         // 45 SP = 3 lô = 3 lần hỏi
  assert.equal(w2.state.currentAsked, 7);                                         // hỏi theo shop của kế hoạch
});

test("R4b + S3: còn id đã gửi vẫn hiện trong live (Shopee cập nhật chậm) → chờ 3 giây rồi đọc lại, tối đa 2 lần; hết 2 lần vẫn còn → CHƯA kết luận (verified:false, không báo notDeleted); không còn thì KHÔNG chờ", async () => {
  const planned = ids(45);
  const mk = (staleReads) => world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, staleReads });
  const count3s = (waits) => waits.filter((ms) => ms === 3000).length;
  const a = await run(mk(0));
  assert.equal(count3s(a.waits), 0);
  assert.equal(a.r.report.verified, true);
  for (const [stale, expectedWaits, concluded] of [[1, 1, true], [2, 2, true], [3, 2, false], [9, 2, false]]) {
    const { r, waits } = await run(mk(stale));
    assert.equal(count3s(waits), expectedWaits, `stale ${stale}`);
    assert.equal(r.report.verified, concluded, `stale ${stale}`);
    assert.equal(r.ok, concluded, `stale ${stale}`);
    assert.deepEqual(plain(r.report.deletedItemIds), concluded ? planned : [], `stale ${stale}`);
    assert.deepEqual(plain(r.report.notDeletedItemIds), [], `stale ${stale}`);     // KHÔNG BAO GIỜ chốt notDeleted chỉ vì Shopee chậm
    assert.equal(r.uncertainIds.length, concluded ? 0 : 45, `stale ${stale}`);
  }
});

test("S3: id chưa kết luận lẫn id lô lỗi → cả lượt verified:false; chỉ TOÀN id lô Shopee trả lỗi còn lại thì verified:true và notDeleted; lô mất response mà còn hiện cũng là chưa kết luận", async () => {
  const planned = ids(45);
  const mk = (extra) => world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, ...extra });
  // (a) lô 2 Shopee trả HTTP 500 (id lô 2 chắc chắn chưa xoá) + một id lô 1 báo thành công mà vẫn hiện → trộn → verified:false
  const mixed = mk({ stubborn: new Set([planned[3]]), behaviour: (n) => (n === 2 ? { status: 200, json: { code: 7, message: "busy" } } : null) });
  const m = await run(mixed);
  assert.deepEqual(plain(m.r.uncertainIds), [planned[3]]);
  assert.deepEqual(plain([m.r.report.verified, m.r.report.deletedItemIds, m.r.report.notDeletedItemIds]), [false, [], []]);
  assert.equal(m.r.failedBatch, 2);
  assert.equal(m.r.report.stopped, true);
  assert.match(m.r.report.message, /chưa kết luận: 1 SP Shopee báo đã xoá nhưng vẫn còn hiện/);
  // (b) chỉ lô 2 lỗi (không còn id nào chưa kết luận) → verified:true, notDeleted = đúng id lô 2
  const onlyFailed = await run(mk({ behaviour: (n) => (n === 2 ? { status: 200, json: { code: 7, message: "busy" } } : null) }));
  assert.deepEqual(plain([onlyFailed.r.report.verified, onlyFailed.r.uncertainIds]), [true, []]);
  assert.deepEqual(plain(onlyFailed.r.report.notDeletedItemIds), planned.slice(20, 40));
  assert.deepEqual(plain(onlyFailed.r.report.deletedItemIds), planned.slice(0, 20));
  // (c) lô 2 mất response (lỗi mạng) và id lô 2 vẫn còn hiện sau khi chờ → KHÔNG chắc chưa xoá → verified:false
  const lost = mk({ behaviour: (n) => { if (n === 2) throw new Error("Failed to fetch"); return null; } });
  const l = await run(lost);
  assert.equal(l.r.report.verified, false);
  assert.deepEqual(plain(l.r.uncertainIds), planned.slice(20, 40));
  assert.deepEqual(plain(l.r.report.notDeletedItemIds), []);
});

test("S3: Dừng / Hub huỷ giữa chừng nhưng đọc lại sạch → verified:true như cũ (id chưa gửi không dính)", async () => {
  const planned = ids(45);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, behaviour: (n, _b, st) => { if (n === 1) st.hub.status = "cancelled"; return null; } });
  const { r } = await run(w);
  assert.deepEqual(plain([r.report.verified, r.report.stopped, r.uncertainIds]), [true, true, []]);
  assert.deepEqual(plain(r.report.deletedItemIds), planned.slice(0, 20));
});

test("R5 + S3: chỉ coi là đã xoá khi id vắng ở CẢ live LẪN bản nháp — id của lô Shopee báo xong mà xuất hiện ở bản nháp → chưa kết luận (verified:false), không phải deleted", async () => {
  const planned = ids(30);
  const w = world({
    live: planned, drafts: ids(3, 800_000_000_000), hub: { requestId: 5, shopId: 7, items: planned, excluded: [] },
    behaviour: (n, _b, st) => { if (n === 1) st.drafts.push(planned[5], planned[11]); return null; },       // sau lệnh xoá, 2 SP xuất hiện ở bản nháp (không mất thật)
  });
  const { r } = await run(w);
  assert.deepEqual(plain(r.uncertainIds), [planned[5], planned[11]]);
  assert.deepEqual(plain([r.report.verified, r.report.deletedItemIds, r.report.notDeletedItemIds]), [false, [], []]);
  assert.ok(!r.report.deletedItemIds.includes(planned[5]));
  assert.equal(r.ok, false);
  assert.ok(w.state.gets.some((g) => g.endsWith("/get_draft_product_list")));    // đã đọc bản nháp để xác nhận
});

test("R5: đọc lại bản nháp dòng không đọc được id → không xác nhận được (verified:false), không báo deleted", async () => {
  const planned = ids(25);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const orig = w.fetchJson;
  w.fetchJson = async (url) => {
    const j = await orig(url);
    if (w.state.posts.length > 0 && new URL(url).pathname.endsWith("/get_draft_product_list")) {
      j.data.products = [{ id: 800_000_000_001, name: "a" }, { id: 800_000_000_002, name: "b" }, { id: 800_000_000_003, name: "c" }, { name: "dòng không có id" }];
      j.data.page_info.total = 3;                                                 // Shopee báo 3 → đọc đủ theo total, dù có 1 dòng thiếu id (dưới ngưỡng max(5, 5%))
    }
    return j;
  };
  const { r } = await run(w);
  assert.equal(r.report.verified, false);
  assert.deepEqual(plain(r.report.deletedItemIds), []);
});

// ── Xác nhận lại lần xoá trước ──────────────────────────────────────────────────────────────────────────────────────────────

test("parseDeleteUnconfirmed / checkUnconfirmedRequest: đúng hợp đồng; sai dạng → ném; chỉ hỏi (không đọc live, không POST); shop lệch → từ chối", async () => {
  const good = { requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", attemptedItemIds: [46_522_336_894, 46_522_336_879, 46_522_336_894] };
  assert.deepEqual(plain(core.parseDeleteUnconfirmed(good)), { requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", attempted: [46_522_336_894, 46_522_336_879] });
  for (const [name, bad] of [
    ["null", null], ["thiếu requestId", { ...good, requestId: undefined }], ["thiếu shopId", { ...good, shopId: 0 }], ["thiếu danh sách", { requestId: 5, shopId: 7 }],
    ["danh sách rỗng", { ...good, attemptedItemIds: [] }], ["id chuỗi", { ...good, attemptedItemIds: ["46522336894"] }], ["id thập phân", { ...good, attemptedItemIds: [1.5] }], ["id âm", { ...good, attemptedItemIds: [-1] }],
  ]) assert.throws(() => core.parseDeleteUnconfirmed(bad), /Hub trả yêu cầu cần xác nhận lại sai dạng/, name);
  const w = world({ live: ids(5), unconfirmed: good });
  const { deps } = mkDeps(w);
  const r = await core.checkUnconfirmedRequest(deps);
  assert.deepEqual(plain([r.ok, r.none, r.request]), [true, false, { requestId: 5, createdAt: "2026-11-27T01:00:00Z", count: 2 }]);
  assert.equal(w.state.unconfirmedAsked, 7);
  assert.ok(!w.state.gets.some((g) => g.endsWith("/search_product_list")));
  w.state.unconfirmed = null;
  assert.deepEqual(plain(await core.checkUnconfirmedRequest(deps)), { ok: true, none: true });
  w.state.unconfirmed = "error";
  assert.match((await core.checkUnconfirmedRequest(deps)).error, /Hub tạm lỗi/);
  w.state.unconfirmed = { ...good, shopId: 8 };
  assert.match((await core.checkUnconfirmedRequest(deps)).error, /shop_id 8.*shop_id 7/);
  assert.equal(w.state.posts.length, 0);
});

test("reconfirmDeleteLive: KHÔNG gửi lệnh xoá nào; đọc hết live + bản nháp; vắng ở cả hai → deleted, còn ở một trong hai → notDeleted; verified:true, hai danh sách chia đúng attemptedItemIds", async () => {
  const attempted = ids(30);
  const stillLive = attempted.slice(0, 5);
  const inDraft = attempted.slice(5, 7);
  const w = world({ live: [...stillLive, ...ids(10, 900_000_000_000)], drafts: [...inDraft, ...ids(3, 800_000_000_000)], unconfirmed: { requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", attemptedItemIds: attempted } });
  const { deps } = mkDeps(w);
  const r = await core.reconfirmDeleteLive(deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain([r.requestId, r.shopId, r.attempted, r.deleted, r.notDeleted]), [5, 7, 30, 23, 7]);
  assert.deepEqual(plain(r.report.notDeletedItemIds), [...stillLive, ...inDraft]);
  assert.deepEqual(plain(r.report.deletedItemIds), attempted.slice(7));
  assert.deepEqual(plain(r.report.attemptedItemIds), attempted);
  assert.deepEqual(plain([r.report.verified, r.report.stopped]), [true, false]);
  assert.match(r.report.message, /xác nhận lại: đã xoá 23\/30, còn 7/);
  assert.equal(w.state.posts.length, 0);                                          // KHÔNG có lệnh xoá nào
  assert.equal(w.state.bridgePings, 0);
  // báo cáo đi qua bộ kiểm của hub-client (partition đúng) — kiểm ở delete-live-hub.test.mjs
});

test("reconfirmDeleteLive: không có yêu cầu → none; shop lệch / Hub lỗi / đọc live hoặc bản nháp lỗi hay thiếu → ok:false, KHÔNG có báo cáo (yêu cầu vẫn unconfirmed để thử lại)", async () => {
  const unconfirmed = { requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", attemptedItemIds: ids(10) };
  const mk = (extra) => world({ live: [], unconfirmed, ...extra });
  assert.deepEqual(plain((await core.reconfirmDeleteLive(mkDeps(mk({ unconfirmed: null })).deps)).none), true);
  assert.match((await core.reconfirmDeleteLive(mkDeps(mk({ unconfirmed: { ...unconfirmed, shopId: 9 } })).deps)).error, /shop_id 9/);
  assert.match((await core.reconfirmDeleteLive(mkDeps(mk({ unconfirmed: "error" })).deps)).error, /Hub tạm lỗi/);
  for (const [name, extra] of [
    ["live mất mạng", { liveFail: () => true }], ["bản nháp mất mạng", { draftFail: () => true }], ["live đọc thiếu", { liveTotalExtra: 40 }], ["bản nháp đọc thiếu", { draftTotalExtra: 40 }],
  ]) {
    const r = await core.reconfirmDeleteLive(mkDeps(mk(extra)).deps);
    assert.equal(r.ok, false, name);
    assert.equal(r.report, undefined, name);
  }
});

// ── R6: test dây nối cho hai lớp chặn ─────────────────────────────────────────────────────────────────────────────────────────

test("R6 dây nối lớp 1 (assertDeleteLiveBody bọc postJson): engine / fresh có lỗi làm lọt id ngoài danh sách được phép → lô bị CHẶN trước khi gửi, không tính là đã gửi; bỏ lớp bọc này thì id lọt ra POST", async () => {
  const planned = ids(25);
  const extra = 900_000_000_123;                                                  // đang live nhưng KHÔNG thuộc yêu cầu của Hub
  const w = world({ live: [...planned, extra], hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  assert.equal(prep.plan.items.length, 25);
  const patchSpec = (spec) => ({ ...spec, fresh: async (d, p) => { const f = await spec.fresh(d, p); return { ...f, toSend: [...f.toSend, extra] }; } });   // giả lập lỗi: id lạ lọt vào kế hoạch gửi
  const r = await core.deleteLive(deps, prep.plan, "25", { patchSpec });
  assert.ok(!sentIds(w).includes(extra), "id ngoài danh sách được phép đã bị gửi đi");
  assert.equal(w.state.posts.length, 1);                                          // lô 1 (20 id hợp lệ) đi; lô 2 (5 id hợp lệ + id lạ) bị chặn nguyên lô
  assert.match(r.error, /chặn: lô xoá có id ngoài danh sách được phép/);
  assert.deepEqual(plain(r.attemptedIds), planned.slice(0, 20));                  // lô bị chặn KHÔNG nằm trong danh sách "đã gửi"
  assert.equal(r.postsIssued, 1);                                                 // và không tính là đã gửi POST
  assert.equal(r.report.verified, true);
  assert.deepEqual(plain(r.report.deletedItemIds), planned.slice(0, 20));
  assert.ok(w.state.live.includes(extra));
});

test("R6 dây nối lớp 2 (shop_info đầu ≠ cuối trong lúc đọc live): chuẩn bị bị huỷ; đọc lại xác nhận sau khi xoá → verified:false", async () => {
  const planned = ids(25);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const orig = w.fetchJson;
  let infoCalls = 0;
  w.fetchJson = async (url) => {
    if (new URL(url).pathname === "/api/selleraccount/shop_info/" && ++infoCalls === 3) return ok({ shop_id: 8, name: "shop8" });   // 1: prepare, 2: đầu liveAttempt, 3: CUỐI liveAttempt
    return orig(url);
  };
  const prep = await core.prepareDeleteLive(mkDeps(w).deps);
  assert.equal(prep.ok, false);
  assert.match(prep.error, /shop đã đổi giữa lúc đọc danh sách SP đang bán \(đầu 7, cuối 8\)/);
  // sau khi xoá: lần đọc lại đầu tiên (sau POST cuối) có shop_info đầu = 7, cuối = 8
  const w2 = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const orig2 = w2.fetchJson;
  let after = 0;
  w2.fetchJson = async (url) => {
    if (w2.state.posts.length >= 2 && new URL(url).pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: ++after === 1 ? 7 : 8, name: "x" });
    return orig2(url);
  };
  const { r } = await run(w2);
  assert.equal(w2.state.posts.length, 2);
  assert.equal(r.report.verified, false);
  assert.match(r.report.message, /shop đã đổi giữa lúc đọc danh sách SP đang bán/);
  assert.deepEqual(plain(r.report.deletedItemIds), []);
});

// ── Header cầu nối ───────────────────────────────────────────────────────────────────────────────────────────────────────────

test("header cầu nối: tin xoá SP đang bán kèm caller-source: local_pc + locale: vi + sc-fe-session / sc-fe-ver (nếu đọc được; header lạ bị bỏ); URL publish_product bị chặn trước khi gửi tin", async () => {
  const sent = [];
  const listeners = new Set();
  const win = {
    location: { origin: "https://banhang.shopee.vn" },
    addEventListener: (t, f) => { if (t === "message") listeners.add(f); }, removeEventListener: (t, f) => { listeners.delete(f); },
    postMessage: (data) => { sent.push(data); },
  };
  const t = { win, setTimer: setTimeout, clearTimer: clearTimeout, timeoutMs: 50 };
  const del = core.makeBridgePostJson({ ...t, path: core.API.deleteLive, extraHeaders: () => ({ "sc-fe-session": "S1", "sc-fe-ver": "1.2.3", cookie: "SECRET", authorization: "x", "caller-source": "evil" }) });
  await assert.rejects(() => del(URL_OK, { product_id_list: [1] }), /trang không trả lời/);
  assert.deepEqual(plain(sent[0].headers), { "caller-source": "local_pc", locale: "vi", "sc-fe-session": "S1", "sc-fe-ver": "1.2.3" });
  const none = core.makeBridgePostJson({ ...t, path: core.API.deleteLive, extraHeaders: () => ({ "sc-fe-ver": 5, "sc-fe-session": "" }) });
  await assert.rejects(() => none(URL_OK, { product_id_list: [1] }), /trang không trả lời/);
  assert.deepEqual(plain(sent[1].headers), { "caller-source": "local_pc", locale: "vi" });
  const throws = core.makeBridgePostJson({ ...t, path: core.API.deleteLive, extraHeaders: () => { throw new Error("storage"); } });
  await assert.rejects(() => throws(URL_OK, { product_id_list: [1] }), /trang không trả lời/);
  assert.deepEqual(plain(sent[2].headers), { "caller-source": "local_pc", locale: "vi" });
  const pub = core.makeBridgePostJson({ ...t, extraHeaders: () => ({ "sc-fe-ver": "1.2.3" }) });
  await assert.rejects(() => pub(`https://banhang.shopee.vn/api/tool/mass_product/publish_product/?SPC_CDS=x`, { unpublished_ids: [1], unlisted: false }), /URL ngoài API xoá SP đang bán/);
  assert.equal(sent.length, 3);
});

test("page-bridge.js: lệnh xoá SP đang bán gửi ĐÚNG 4 header (Content-Type + caller-source + locale cố định + sc-fe-*); header lạ / giá trị xấu bị bỏ; publish_product không còn được gửi", async () => {
  const fetched = [];
  const ls = new Set();
  const loc = { origin: "https://banhang.shopee.vn" };
  const pageCtx = vm.createContext({ URL, JSON, Promise, Error, Object, String, Array, Number, AbortController, setTimeout, clearTimeout });
  pageCtx.window = pageCtx;
  pageCtx.location = loc;
  pageCtx.addEventListener = (t, f) => { if (t === "message") ls.add(f); };
  pageCtx.postMessage = () => {};
  pageCtx.fetch = async (u, init) => { fetched.push({ u, init }); return { status: 200, text: async () => '{"code":0}' }; };
  vm.runInContext(BRIDGE_SRC, pageCtx);
  const pageWin = vm.runInContext("window", pageCtx);
  const send = async (data) => { for (const f of [...ls]) f({ source: pageWin, origin: loc.origin, data }); await tick(); await tick(); };
  const req = (headers, url = URL_OK, body = { product_id_list: [1] }) => ({ tag: core.BRIDGE_TAG, kind: "req", id: "h1", url, body, ...(headers === undefined ? {} : { headers }) });
  const headersOf = (i) => plain(fetched[i].init.headers);

  await send(req({ "caller-source": "local_pc", locale: "vi", "sc-fe-session": "S1", "sc-fe-ver": "1.2.3" }));
  assert.deepEqual(headersOf(0), { "Content-Type": "application/json;charset=UTF-8", "caller-source": "local_pc", locale: "vi", "sc-fe-session": "S1", "sc-fe-ver": "1.2.3" });
  await send(req({ cookie: "SECRET", authorization: "Bearer x", "x-evil": "1", "caller-source": "evil", locale: "en", "sc-fe-ver": "2.0" }));
  assert.deepEqual(headersOf(1), { "Content-Type": "application/json;charset=UTF-8", "caller-source": "local_pc", locale: "vi", "sc-fe-ver": "2.0" });   // header lạ bỏ; caller-source / locale CỐ ĐỊNH
  await send(req({ "sc-fe-session": "a\r\nInjected: 1", "sc-fe-ver": "x".repeat(3000) }));
  assert.deepEqual(headersOf(2), { "Content-Type": "application/json;charset=UTF-8", "caller-source": "local_pc", locale: "vi" });                       // giá trị xấu bỏ
  for (const bad of [undefined, null, "chuỗi", [1], 5]) {
    await send(req(bad));
    assert.deepEqual(headersOf(fetched.length - 1), { "Content-Type": "application/json;charset=UTF-8", "caller-source": "local_pc", locale: "vi" });
  }
  const pub = "https://banhang.shopee.vn/api/tool/mass_product/publish_product/?SPC_CDS=x&SPC_CDS_VER=2";
  const before = fetched.length;
  await send(req({ "sc-fe-ver": "1.2.3", "caller-source": "local_pc" }, pub, { unpublished_ids: [1], unlisted: false }));
  assert.equal(fetched.length, before);                                                                                                                     // publish_product: không fetch
});

// ══ Vòng sửa 2 ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════

test("S2a: đọc lại xác nhận mà live có dòng KHÔNG đọc được id (dưới ngưỡng đọc đủ) → không xác nhận được (verified:false), không báo deleted", async () => {
  const planned = ids(25);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const orig = w.fetchJson;
  w.fetchJson = async (url) => {
    const j = await orig(url);
    if (w.state.posts.length > 0 && new URL(url).pathname.endsWith("/search_product_list")) {
      j.data.products = [{ id: 900_000_000_001, name: "a" }, { id: 900_000_000_002, name: "b" }, { name: "dòng live không có id" }];
      j.data.page_info.total = 2;                                                 // đọc đủ theo total (2), dù có 1 dòng thiếu id (dưới ngưỡng max(5, 5%))
    }
    return j;
  };
  const { r } = await run(w);
  assert.equal(r.report.verified, false);
  assert.deepEqual(plain([r.report.deletedItemIds, r.report.notDeletedItemIds]), [[], []]);
  assert.match(r.report.message, /danh sách đang bán có 1 dòng không đọc được id/);
  assert.equal(r.remainingTotal, null);
});

test("S2b: shop của lần đọc live KHÁC shop của lần đọc bản nháp (trong cùng lần đọc lại) → không xác nhận được", async () => {
  const planned = ids(25);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] } });
  const orig = w.fetchJson;
  let afterCalls = 0;
  w.fetchJson = async (url) => {
    // sau POST cuối: shop_info #1 (đầu live) và #2 (cuối live) = 7; #3 (đầu bản nháp) = 8
    if (w.state.posts.length >= 2 && new URL(url).pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: ++afterCalls >= 3 ? 8 : 7, name: "x" });
    return orig(url);
  };
  const { r } = await run(w);
  assert.equal(w.state.posts.length, 2);
  assert.equal(r.report.verified, false);
  assert.match(r.report.message, /shop đã đổi giữa lúc đọc đang bán \(7\) và bản nháp \(8\)/);
  assert.deepEqual(plain(r.report.deletedItemIds), []);
});

test("S2c: shop đổi NGAY TRONG vòng chờ R4b → dừng chờ (không chờ / đọc thêm lần nào nữa), shopChanged, verified:false, không đồng bộ", async () => {
  const planned = ids(25);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [] }, staleReads: 9 });
  const orig = w.fetchJson;
  let afterCalls = 0;
  w.fetchJson = async (url) => {
    // lần đọc lại ĐẦU (shop_info #1-#3: đầu / cuối live, đầu nháp) vẫn shop 7 và còn id hiện → vào vòng chờ; từ lần đọc thứ hai shop đổi sang 8.
    if (w.state.posts.length >= 2 && new URL(url).pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: ++afterCalls <= 3 ? 7 : 8, name: "x" });
    return orig(url);
  };
  const { r, waits } = await run(w);
  assert.equal(waits.filter((ms) => ms === 3000).length, 1);                     // chỉ MỘT lần chờ: lần đọc sau đã là shop khác → thôi, không chờ lần hai
  assert.deepEqual(plain([r.shopChanged, r.skipSync]), [true, true]);
  assert.equal(r.report.verified, false);
  assert.deepEqual(plain([r.report.deletedItemIds, r.report.notDeletedItemIds]), [[], []]);
});

// ══ Đợt 2b: xoá thủ công (mode) ═══════════════════════════════════════════════════════════════════════════════════════════════════

test("2b: mode — thiếu / null = unsold (Hub cũ); unsold / manual nhận; giá trị lạ (chữ hoa, rỗng, số, object, có khoảng trắng) → từ chối cả yêu cầu, không xoá", () => {
  const base = { requestId: 5, shopId: 7, items: [{ itemId: 1, sku: "B1", name: "a" }] };
  assert.equal(core.parseDeletePending(base).mode, "unsold");
  assert.equal(core.parseDeletePending({ ...base, mode: null }).mode, "unsold");
  assert.equal(core.parseDeletePending({ ...base, mode: "unsold" }).mode, "unsold");
  assert.equal(core.parseDeletePending({ ...base, mode: "manual" }).mode, "manual");
  for (const bad of ["Manual", "MANUAL", "", " manual", "manual ", "auto", 1, true, {}, ["manual"]]) {
    assert.throws(() => core.parseDeletePending({ ...base, mode: bad }), /chế độ xoá lạ/, JSON.stringify(bad));
  }
  assert.deepEqual([...core.DELETE_MODES], ["unsold", "manual"]);
});

test("2b: prepare mang mode vào kế hoạch / yêu cầu; manual không đổi mọi chốt còn lại (Items ∩ live, gõ số, hỏi Hub mỗi lô, đọc lại, verified); mode lạ → prepare / check từ chối, không đọc live, không POST", async () => {
  const planned = ids(45);
  const mkw = (mode) => world({ live: [...planned, ...ids(10, 900_000_000_000)], hub: { requestId: 5, shopId: 7, items: planned, excluded: [], ...(mode === undefined ? {} : { mode }) } });
  for (const [mode, expected] of [["manual", "manual"], ["unsold", "unsold"], [undefined, "unsold"]]) {
    const w = mkw(mode);
    const { deps } = mkDeps(w);
    const chk = await core.checkDeleteLiveRequest(deps);
    assert.equal(chk.request.mode, expected);
    const { prep, r } = await run(w);
    assert.equal(prep.plan.mode, expected);
    assert.deepEqual(plain(sentIds(w)), planned);                                   // chỉ id của Items, không đụng 10 SP live ngoài yêu cầu
    assert.equal(w.state.currentCalls, 3);                                          // vẫn hỏi Hub trước MỖI lô
    assert.deepEqual(plain([r.report.verified, r.report.deletedItemIds.length]), [true, 45]);
  }
  const bad = mkw("delete-everything");
  const { deps } = mkDeps(bad);
  const prep = await core.prepareDeleteLive(deps);
  assert.equal(prep.ok, false);
  assert.match(prep.error, /Hub trả chế độ xoá lạ \(delete-everything\)/);
  assert.match((await core.checkDeleteLiveRequest(deps)).error, /chế độ xoá lạ/);
  assert.ok(!bad.state.gets.some((g) => g.endsWith("/search_product_list")));
  assert.equal(bad.state.posts.length, 0);
});

test("2b: kế hoạch thiếu / sai mode → deleteLive từ chối trước mọi lần đọc; mode của yêu cầu đổi giữa lúc xác nhận và lô 1 (manual → unsold hoặc ngược lại, kể cả lạ) → huỷ, không POST", async () => {
  const planned = ids(25);
  const w = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [], mode: "manual" } });
  const { deps } = mkDeps(w);
  const prep = await core.prepareDeleteLive(deps);
  for (const mode of [undefined, "", "Manual", "auto", 3]) {
    const r = await core.deleteLive(deps, { ...prep.plan, mode }, "25");
    assert.equal(r.ok, false, String(mode));
    assert.match(r.error, /thiếu chế độ xoá/, String(mode));
  }
  assert.equal(w.state.posts.length, 0);
  for (const [name, now] of [["manual → unsold", "unsold"], ["manual → thiếu (Hub cũ)", undefined], ["manual → lạ", "weird"]]) {
    const w2 = world({ live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [], mode: "manual" } });
    const { deps: d2 } = mkDeps(w2);
    const p2 = await core.prepareDeleteLive(d2);
    w2.state.hub.mode = now;
    const r = await core.deleteLive(d2, p2.plan, "25");
    assert.equal(r.ok, false, name);
    assert.equal(w2.state.posts.length, 0, name);
    assert.deepEqual(plain(r.report), null, name);
    assert.match(r.error, /chế độ xoá lạ|chế độ lúc xác nhận: manual, bây giờ: unsold/, name);
  }
});

test("2b: chế độ của `current` đổi giữa hai lô (cùng #requestId, vẫn pending) → dừng như bị thay; thiếu mode ở current = unsold nên khác plan manual → dừng; mode lạ → dừng; khớp thì chạy hết", async () => {
  const planned = ids(45);
  for (const [name, planMode, curMode, stops] of [
    ["manual → unsold", "manual", "unsold", true], ["manual → current thiếu mode", "manual", null, true], ["manual → lạ", "manual", "weird", true],
    ["unsold → manual", "unsold", "manual", true], ["manual → manual", "manual", "manual", false], ["unsold → current thiếu mode", "unsold", null, false],
  ]) {
    const w = world({
      live: planned, hub: { requestId: 5, shopId: 7, items: planned, excluded: [], mode: planMode },
      behaviour: (n, _b, st) => { if (n === 1) st.hub.currentMode = curMode; return null; },
    });
    const { r } = await run(w);
    if (stops) {
      assert.equal(w.state.posts.length, 1, name);
      assert.equal(r.stopped, true, name);
      assert.match(r.stopReason, /chế độ lúc xác nhận|chế độ xoá lạ/, name);
      assert.deepEqual(plain([r.report.verified, r.report.deletedItemIds]), [true, planned.slice(0, 20)], name);
    } else {
      assert.equal(w.state.posts.length, 3, name);
      assert.equal(r.report.deletedItemIds.length, 45, name);
    }
  }
});

test("2b: judgeDeleteCurrent so mode: cùng mode → null; khác → câu 'bị thay'; plan unsold + current thiếu mode → null", () => {
  const cur = (mode) => ({ ok: true, current: { requestId: 5, shopId: 7, status: "pending", ...(mode === undefined ? {} : { mode }) } });
  assert.equal(core.judgeDeleteCurrent(cur("manual"), { requestId: 5, shopId: 7, mode: "manual" }, 0), null);
  assert.equal(core.judgeDeleteCurrent(cur(), { requestId: 5, shopId: 7, mode: "unsold" }, 0), null);
  assert.match(core.judgeDeleteCurrent(cur("unsold"), { requestId: 5, shopId: 7, mode: "manual" }, 1), /chế độ lúc xác nhận: manual, Hub đang có: unsold/);
  assert.match(core.judgeDeleteCurrent(cur("weird"), { requestId: 5, shopId: 7, mode: "unsold" }, 1), /chế độ xoá lạ/);
});

// ───────── Vòng sửa sau phản biện (09/12/2026): confirmedCount → xác nhận một chạm ─────────

test("parseConfirmedCount / parseDeletePending: chỉ nhận số nguyên dương an toàn (kiểu number); thiếu / 0 / âm / chuỗi / số lẻ → null", () => {
  for (const [v, want] of [[12, 12], [1, 1], [2 ** 40, 2 ** 40], [0, null], [-3, null], ["12", null], [1.5, null], [null, null], [undefined, null], [2 ** 53, null], [NaN, null], [true, null]]) {
    assert.equal(core.parseConfirmedCount(v), want, String(v));
    const p = core.parseDeletePending({ requestId: 5, shopId: 7, items: [], confirmedCount: v });
    assert.equal(p.confirmedCount, want, `pending ${String(v)}`);
  }
  assert.equal(core.parseDeletePending({ requestId: 5, shopId: 7, items: [] }).confirmedCount, null);
});

test("oneClickCheck: một chạm CHỈ khi confirmedCount dương VÀ số SP sẽ xoá ≤ confirmedCount (mirror DuocXoaTuDong); không thì ok:false + lý do", () => {
  assert.deepEqual(plain(core.oneClickCheck(12, 12)), { ok: true, why: null });
  assert.deepEqual(plain(core.oneClickCheck(20, 12)), { ok: true, why: null });
  for (const c of [null, undefined, 0, -1, "12", 1.5]) assert.match(core.oneClickCheck(c, 12).why, /Yêu cầu chưa được gõ xác nhận số lượng ở Product Man/, String(c));
  const small = core.oneClickCheck(8, 12);
  assert.equal(small.ok, false);
  assert.match(small.why, /số SP sẽ xoá \(12\) lớn hơn số đã xác nhận ở Product Man \(8\)/);
  assert.equal(core.oneClickCheck(8, 0).ok, false);                                  // kế hoạch rỗng không có gì để một chạm
});

test("judgeDeleteCurrent: kế hoạch oneClick mà current (nếu có trả số) ghi confirmedCount < số SP → dừng; current không trả số / kế hoạch gõ tay → không ảnh hưởng", () => {
  const plan = { requestId: 5, shopId: 7, mode: "unsold", items: ids(12).map((id) => ({ id })), oneClick: true };
  const cur = (extra = {}) => ({ ok: true, current: { requestId: 5, shopId: 7, status: "pending", ...extra } });
  assert.equal(core.judgeDeleteCurrent(cur({ confirmedCount: 12 }), plan, 1), null);
  assert.equal(core.judgeDeleteCurrent(cur(), plan, 1), null);                       // current không mang số: fresh (từ pending) đã kiểm chặt
  assert.match(core.judgeDeleteCurrent(cur({ confirmedCount: 5 }), plan, 1), /số đã xác nhận ở Product Man \(5\) nhỏ hơn số SP của kế hoạch \(12\)/);
  assert.equal(core.judgeDeleteCurrent(cur({ confirmedCount: 5 }), { ...plan, oneClick: false }, 1), null);   // đã gõ số tay thì không cần confirmedCount
});
