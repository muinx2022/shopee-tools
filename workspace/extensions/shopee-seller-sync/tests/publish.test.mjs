// Hiển thị (đăng) tất cả bản nháp — phần thuần trong sync-core.js, với Seller Centre GIẢ có trạng thái (POST đăng thật sự đưa SP khỏi bản nháp, trừ `stubborn` /
// `failIds`). Gồm: lọc validation_flag bit 16, chia lô, body đúng {unpublished_ids, unlisted:false}, chặn URL lạ (cả API xoá), đếm theo data.result[].code và gộp
// lỗi, response sai dạng, nút Dừng, đọc lại xác nhận, shop đổi, kế hoạch bị tráo. Cùng khuôn với delete.test.mjs.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const SRC = readSrc(fileURLToPath(new URL("../sync-core.js", import.meta.url)));
const loadCore = () => {
  const ctx = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Error, Promise, encodeURIComponent, console });
  vm.runInContext(SRC, ctx);
  return ctx.__shopeeSellerSyncCore;
};
const core = loadCore();
const plain = (v) => JSON.parse(JSON.stringify(v));
const range = (n, from = 1) => Array.from({ length: n }, (_, i) => from + i);
const ok = (data) => ({ code: 0, message: "succ", data });
const PUBLISH_PATH = "/api/tool/mass_product/publish_product/";

const draftRow = (id, flagOf) => {
  const row = { id, name: `Bản nháp ${id}`, parent_sku: `D${id}`, cover_image: `c${id}` };
  const f = flagOf(id);
  if (f !== undefined) row.validation_flag = f;
  return row;
};

/**
 * Seller Centre giả CÓ TRẠNG THÁI. drafts: mảng id. flagOf(id) → validation_flag (undefined = không có khoá). failIds: Map id → user_message (Shopee từ chối,
 * code 1, SP còn trong bản nháp). stubborn: Set id báo code 0 nhưng vẫn còn trong bản nháp. behaviour(n, body, state): ghi đè phản hồi POST thứ n.
 */
const world = ({ drafts = [], live = [], shopIds = [7], pageCap = 48, behaviour = null, stubborn = new Set(), failIds = new Map(), flagOf = () => 31, draftPage = null } = {}) => {
  const state = { drafts: [...drafts], live: [...live], gets: [], posts: [], shopInfoCalls: 0, flags: new Map() };
  const flagFor = (id) => (state.flags.has(id) ? state.flags.get(id) : flagOf(id));
  const fetchJson = async (url) => {
    const u = new URL(url);
    state.gets.push(u.pathname);
    if (u.pathname === "/api/selleraccount/shop_info/") {
      const id = shopIds[Math.min(state.shopInfoCalls++, shopIds.length - 1)];
      return ok({ shop_id: id, name: "ngxuanmui" });
    }
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number"));
      const size = Math.min(Number(u.searchParams.get("page_size")), pageCap);
      let rows = state.drafts.slice((n - 1) * size, n * size).map((id) => draftRow(id, flagFor));
      if (draftPage) rows = draftPage(n, rows, state);
      return ok({ products: rows, page_info: { total: state.drafts.length, page_number: n } });
    }
    if (u.pathname.endsWith("/search_product_list")) {
      return ok({ products: state.live.map((id) => ({ id, name: `SP live ${id}`, parent_sku: `L${id}` })), page_info: { cursor: "", total: state.live.length } });
    }
    throw new Error("URL lạ " + url);
  };
  const postJson = async (url, body) => {
    state.posts.push({ url, body: plain(body) });
    const n = state.posts.length;
    const custom = behaviour?.(n, body, state);
    if (custom) return custom;
    const result = [];
    for (const id of body.unpublished_ids) {
      if (failIds.has(id)) { result.push({ unpublished_id: id, code: 1, message: "fail", user_message: failIds.get(id), transify_key: "" }); continue; }
      if (!stubborn.has(id)) { const i = state.drafts.indexOf(id); if (i >= 0) { state.drafts.splice(i, 1); state.live.push(id); } }
      result.push({ unpublished_id: id, product_id: id + 40_000_000_000, code: 0, message: "success", user_message: "success", transify_key: "" });
    }
    return { status: 200, json: { code: 0, message: "success", user_message: "success", data: { result } } };
  };
  return { state, fetchJson, postJson };
};

const mkDeps = (w, extra = {}) => {
  const waits = [];
  return { waits, deps: { fetchJson: w.fetchJson, postJson: w.postJson, cds: "cds-abc", sleep: async (ms) => { waits.push(ms); }, random: () => 0.99, log: () => {}, ...extra } };
};
const sentIds = (w) => w.state.posts.flatMap((p) => p.body.unpublished_ids);
const mixed = (id) => (id % 3 === 0 ? 15 : 31);
const tick = () => new Promise((r) => setTimeout(r, 0));
const BRIDGE_SRC = readSrc(fileURLToPath(new URL("../page-bridge.js", import.meta.url)));

/** Cửa sổ giả cho cầu nối: addEventListener / removeEventListener / postMessage (ghi vào `out`, gọi onPost) / deliver(ev) = phát một sự kiện "message". */
const makeFakeWin = ({ onPost } = {}) => {
  const ls = new Set();
  const win = {
    location: { origin: "https://banhang.shopee.vn" }, out: [],
    addEventListener: (t, f) => { if (t === "message") ls.add(f); },
    removeEventListener: (t, f) => { if (t === "message") ls.delete(f); },
    postMessage: (data, origin) => { win.out.push(data); onPost?.(data, origin); },
    deliver: (ev) => { for (const f of [...ls]) f(ev); },
    listenerCount: () => ls.size,
  };
  return win;
};

// ── Hàm thuần ──────────────────────────────────────────────────────────────────────────────────────────────────────────

test("publishableFlag: chỉ validation_flag có bit 16 bật (15 → bỏ, 31 → đăng, 0 → bỏ); thiếu / không phải số → không đăng", () => {
  for (const f of [16, 17, 31, 48, 63, 80, 4294967296 + 16]) assert.equal(core.publishableFlag(f), true, String(f));
  for (const f of [0, 1, 15, 32, 47, 64, 15 + 32, -16, NaN, Infinity, null, undefined, "16", "31", {}, [16], true]) assert.equal(core.publishableFlag(f), false, String(f));
});

test("makeBridgePostJson (hiển thị): chỉ nhận ĐÚNG URL publish_product (cùng origin); API xoá và URL lạ bị chặn TRƯỚC khi gửi tin; ngược lại makePostJson (xoá) chặn API publish", async () => {
  const sent = [];
  const win = makeFakeWin({ onPost: (m) => sent.push(m) });
  const post = core.makeBridgePostJson({ win, setTimer: setTimeout, clearTimer: clearTimeout, timeoutMs: 1000 });
  const good = `https://banhang.shopee.vn${PUBLISH_PATH}?SPC_CDS=x&SPC_CDS_VER=2`;
  const pending = post(good, { unpublished_ids: [1], unlisted: false });
  await tick();
  assert.equal(sent.length, 1);
  assert.deepEqual(plain([sent[0].tag, sent[0].kind, sent[0].url, sent[0].body]), [core.BRIDGE_TAG, "req", good, { unpublished_ids: [1], unlisted: false }]);
  assert.equal(typeof sent[0].id, "string");
  win.deliver({ source: win, origin: win.location.origin, data: { tag: core.BRIDGE_TAG, kind: "res", id: sent[0].id, status: 200, text: '{"code":0}' } });
  assert.deepEqual(plain(await pending), { status: 200, json: { code: 0 } });
  assert.equal(win.listenerCount(), 0);                                           // xong là gỡ listener
  const calls = [];
  const fetchImpl = async (url, init) => { calls.push({ url, init }); return { status: 200, json: async () => ({ code: 0 }) }; };
  for (const bad of [
    "https://banhang.shopee.vn/api/tool/mass_product/delete_product/?SPC_CDS=x",                    // API XOÁ: tuyệt đối không
    "https://evil.example.com/api/tool/mass_product/publish_product/", "http://banhang.shopee.vn/api/tool/mass_product/publish_product/",
    "https://banhang.shopee.vn/api/v3/mpsku/list/v2/get_draft_product_list", "https://banhang.shopee.vn.evil.com/api/tool/mass_product/publish_product/",
    "https://banhang.shopee.vn/api/tool/mass_product/publish_product/../x", "https://banhang.shopee.vn/api/tool/mass_product/publish_product", "không phải url",
  ]) {
    await assert.rejects(() => post(bad, { unpublished_ids: [1] }), Error, bad);
  }
  assert.equal(sent.length, 1);                                                   // các URL xấu không gửi tin cho trang
  assert.equal(win.listenerCount(), 0);
  const del = core.makePostJson(fetchImpl);
  await assert.rejects(() => del(good, { unpublished_ids: [1] }), /URL ngoài API xoá bản nháp/);
  assert.equal(calls.length, 0);
});

test("cầu nối (phía content): chỉ nhận trả lời ĐÚNG id, từ chính cửa sổ, cùng origin, đúng tag/kind; tin lạ bị bỏ qua; có timeout; lỗi mạng của trang → ném; body không phải JSON → json null", async () => {
  const url = `https://banhang.shopee.vn${PUBLISH_PATH}?SPC_CDS=x&SPC_CDS_VER=2`;
  const sent = [];
  const win = makeFakeWin({ onPost: (m) => sent.push(m) });
  const mk = (timeoutMs = 1000) => core.makeBridgePostJson({ win, setTimer: setTimeout, clearTimer: clearTimeout, timeoutMs });
  const res = (id, extra = {}) => ({ tag: core.BRIDGE_TAG, kind: "res", id, status: 200, text: '{"ok":1}', ...extra });
  const other = { postMessage() {} };

  // tin lạ không làm xong lời gọi; chỉ tin đúng mới xong
  let settled = false;
  const p = mk()(url, { unpublished_ids: [1], unlisted: false }).then((v) => { settled = true; return v; });
  await tick();
  const id = sent[0].id;
  for (const ev of [
    { source: other, origin: win.location.origin, data: res(id) },                                    // không phải cửa sổ này (iframe / cửa sổ khác)
    { source: win, origin: "https://evil.example.com", data: res(id) },                              // khác origin
    { source: win, origin: win.location.origin, data: res(id + "x") },                                // id khác
    { source: win, origin: win.location.origin, data: res("") },
    { source: win, origin: win.location.origin, data: { ...res(id), tag: "khac" } },                  // tag lạ
    { source: win, origin: win.location.origin, data: { ...res(id), kind: "req" } },                  // kind lạ (chính tin yêu cầu)
    { source: win, origin: win.location.origin, data: "chuỗi" }, { source: win, origin: win.location.origin, data: null },
    { source: win, origin: win.location.origin, data: [res(id)] },
  ]) win.deliver(ev);
  await tick();
  assert.equal(settled, false);
  win.deliver({ source: win, origin: win.location.origin, data: res(id) });
  assert.deepEqual(plain(await p), { status: 200, json: { ok: 1 } });
  win.deliver({ source: win, origin: win.location.origin, data: res(id, { status: 500, text: "không phải json" }) });   // đã xong rồi: bỏ qua

  // hai yêu cầu song song: mỗi lời gọi chỉ nhận đúng trả lời của mình
  const a = mk()(url, { unpublished_ids: [1], unlisted: false });
  const b = mk()(url, { unpublished_ids: [2], unlisted: false });
  await tick();
  const [ia, ib] = [sent[1].id, sent[2].id];
  assert.notEqual(ia, ib);
  win.deliver({ source: win, origin: win.location.origin, data: res(ib, { text: '{"who":"b"}' }) });
  win.deliver({ source: win, origin: win.location.origin, data: res(ia, { text: '{"who":"a"}' }) });
  assert.deepEqual(plain([(await a).json, (await b).json]), [{ who: "a" }, { who: "b" }]);

  // trang báo lỗi / body không phải JSON / hết hạn
  const e = mk()(url, { unpublished_ids: [3], unlisted: false });
  await tick();
  win.deliver({ source: win, origin: win.location.origin, data: { tag: core.BRIDGE_TAG, kind: "res", id: sent[3].id, error: "Failed to fetch" } });
  await assert.rejects(() => e, /Failed to fetch/);
  const t = mk()(url, { unpublished_ids: [4], unlisted: false });
  await tick();
  win.deliver({ source: win, origin: win.location.origin, data: res(sent[4].id, { text: "<html>" }) });
  assert.deepEqual(plain(await t), { status: 200, json: null });
  await assert.rejects(() => mk(20)(url, { unpublished_ids: [5], unlisted: false }), /trang không trả lời sau 0 giây — thử F5 tab Seller Centre/);
  assert.equal(win.listenerCount(), 0);                                           // mọi lời gọi (kể cả hết hạn) đều gỡ listener
});

test("page-bridge.js (main world): chỉ POST ĐÚNG URL publish_product bằng window.fetch của trang (credentials include, Content-Type JSON); từ chối URL lạ / body lạ / tin từ nguồn khác; lỗi fetch → trả error", async () => {
  const fetched = [];
  const win = makeFakeWin({});
  const pageCtx = vm.createContext({ URL, JSON, Promise, Error, Object, String, Array, AbortController, setTimeout, clearTimeout });
  pageCtx.window = pageCtx;
  pageCtx.location = win.location;
  pageCtx.addEventListener = win.addEventListener;
  pageCtx.postMessage = (data) => { win.out.push(data); };
  pageCtx.fetch = async (u, init) => { fetched.push({ u, init }); return { status: 200, text: async () => '{"code":0}' }; };
  vm.runInContext(BRIDGE_SRC, pageCtx);
  const pageWin = vm.runInContext("window", pageCtx);                              // global của context (khác đối tượng sandbox)
  const good = `https://banhang.shopee.vn${PUBLISH_PATH}?SPC_CDS=x&SPC_CDS_VER=2`;
  const req = (extra = {}) => ({ tag: core.BRIDGE_TAG, kind: "req", id: "r1", url: good, body: { unpublished_ids: [1], unlisted: false }, ...extra });
  const send = async (data, src = pageWin, origin = win.location.origin) => { win.deliver({ source: src, origin, data }); await tick(); await tick(); };

  await send(req());
  assert.equal(fetched.length, 1);
  assert.equal(fetched[0].u, good);
  assert.equal(fetched[0].init.method, "POST");
  assert.equal(fetched[0].init.credentials, "include");
  assert.equal(fetched[0].init.headers["Content-Type"], "application/json;charset=UTF-8");
  assert.equal(fetched[0].init.body, '{"unpublished_ids":[1],"unlisted":false}');
  assert.deepEqual(plain(win.out.splice(0)), [{ tag: core.BRIDGE_TAG, kind: "res", id: "r1", status: 200, text: '{"code":0}' }]);

  for (const bad of [
    "https://banhang.shopee.vn/api/tool/mass_product/delete_product/?SPC_CDS=x", "https://evil.example.com" + PUBLISH_PATH, "http://banhang.shopee.vn" + PUBLISH_PATH,
    "https://banhang.shopee.vn.evil.com" + PUBLISH_PATH, "https://banhang.shopee.vn/api/v3/mpsku/list/v2/get_draft_product_list", "không phải url", 12, null,
  ]) {
    await send(req({ id: "r2", url: bad }));
    const out = win.out.splice(0);
    assert.equal(out.length, 1, String(bad));
    assert.equal(out[0].id, "r2");
    assert.match(out[0].error, /URL/, String(bad));
  }
  for (const body of [null, "chuỗi", [1], undefined]) {
    await send(req({ id: "r3", body }));
    assert.match(win.out.splice(0)[0].error, /body không hợp lệ/);
  }
  assert.equal(fetched.length, 1);                                                // URL / body xấu không gọi fetch
  // tin không đúng nguồn / origin / tag / kind / id: im lặng bỏ qua (không fetch, không trả lời)
  await send(req(), { postMessage() {} });
  await send(req(), pageWin, "https://evil.example.com");
  await send({ ...req(), tag: "khac" });
  await send({ ...req(), kind: "res" });
  await send(req({ id: "" }));
  await send(req({ id: 5 }));
  await send("chuỗi"); await send(null);
  assert.equal(fetched.length, 1);
  assert.deepEqual(win.out, []);
  pageCtx.fetch = async () => { throw new Error("Failed to fetch"); };
  await send(req({ id: "r4" }));
  assert.deepEqual(plain(win.out.splice(0)), [{ tag: core.BRIDGE_TAG, kind: "res", id: "r4", error: "Failed to fetch" }]);
});

test("publishOutcome: code 0 = thành công, khác 0 = lỗi theo SP (gộp theo user_message); HTTP / không phải JSON / thiếu data.result / code ngoài khác 0 KHÔNG kèm result = lỗi cả lô; id thiếu trong response = lỗi", () => {
  const o = (status, json, ids = [1, 2, 3]) => plain(core.publishOutcome(status, json, ids));
  const item = (id, code, user_message = "success") => ({ unpublished_id: id, product_id: id + 1, code, message: "m", user_message, transify_key: "" });
  const good = o(200, { code: 0, data: { result: [item(1, 0), item(2, 0), item(3, 0)] } });
  assert.deepEqual([good.ok, good.okIds, good.failed], [true, [1, 2, 3], []]);
  const mixedR = o(200, { code: 0, data: { result: [item(1, 0), item(2, 5, "Thiếu ảnh"), item(3, 5, "Thiếu ảnh")] } });
  assert.deepEqual([mixedR.ok, mixedR.okIds, mixedR.failedIds], [true, [1], [2, 3]]);
  assert.deepEqual(mixedR.failed[0], { id: 2, code: 5, message: "Thiếu ảnh" });
  const fallback = o(200, { data: { result: [{ unpublished_id: 1, code: 7, message: "lỗi thô", user_message: "" }, { unpublished_id: 2, code: 7 }, item(3, 0)] } });   // không có code ngoài: vẫn nhận
  assert.deepEqual(fallback.failed.map((f) => f.message), ["lỗi thô", "code=7"]);
  const missing = o(200, { code: 0, data: { result: [item(1, 0), item(99, 0)] } });                // id 2, 3 không có; id 99 ngoài lô bị bỏ qua
  assert.deepEqual([missing.okIds, missing.failedIds], [[1], [2, 3]]);
  assert.match(missing.failed[0].message, /response không có kết quả cho SP này/);
  assert.equal(o(200, { code: 0, data: { result: [item(1, "0")] } }, [1]).failedIds[0], 1);          // chỉ số 0 mới là thành công
  for (const [name, status, json] of [
    ["HTTP 500", 500, { code: 0, data: { result: [] } }], ["không phải JSON", 200, null], ["chuỗi", 200, "ok"], ["code ngoài khác 0", 200, { code: 4, message: "busy", data: { result: [] } }],
    ["thiếu data", 200, { code: 0, message: "success" }], ["data rỗng", 200, { code: 0, data: {} }], ["result không phải mảng", 200, { code: 0, data: { result: {} } }],
  ]) {
    const r = o(status, json);
    assert.equal(r.ok, false, name);
    assert.deepEqual([r.okIds, r.failed], [[], []], name);
  }
  assert.match(o(200, { code: 0, data: {} }).reason, /response sai dạng: thiếu data\.result/);
  assert.match(o(200, { code: 4, message: "busy" }).reason, /code=4 \(busy\)/);
});

test("groupErrors: gộp theo thông báo, nhiều nhất trước", () => {
  const g = plain(core.groupErrors([{ message: "a" }, { message: "b" }, { message: "b" }, { message: "b" }, { message: "a" }, { message: "c" }]));
  assert.deepEqual(g, [{ message: "b", count: 3 }, { message: "a", count: 2 }, { message: "c", count: 1 }]);
});

// ── Bước 1: đọc hết bản nháp, lọc bit 16 ───────────────────────────────────────────────────────────────────────────────

test("prepare: đọc HẾT các trang bản nháp (130 SP = 3 trang), chia đăng được (bit 16) / bỏ qua; đọc cả live để loại id trùng, không POST; kế hoạch có planId, shop, nhãn SKU của nhóm bỏ qua", async () => {
  const w = world({ drafts: range(130, 1000), flagOf: mixed, live: range(5, 900000) });
  const { deps } = mkDeps(w);
  const r = await core.preparePublishDrafts(deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(r.empty, false);
  const skippedIds = range(130, 1000).filter((id) => id % 3 === 0);
  assert.deepEqual(plain(r.plan.items.map((i) => i.id)), range(130, 1000).filter((id) => id % 3 !== 0));
  assert.deepEqual(plain(r.plan.skipped.map((i) => i.id)), skippedIds);
  assert.deepEqual(plain(r.plan.skippedLabels.slice(0, 3)), ["D1002", "D1005", "D1008"]);
  assert.equal(r.plan.shopId, 7);
  assert.equal(r.plan.shopName, "ngxuanmui");
  assert.match(r.plan.planId, /^p\d+-/);
  assert.equal(w.state.gets.filter((p) => p.endsWith("/get_draft_product_list")).length, 3);
  assert.equal(w.state.gets.filter((p) => p.endsWith("/search_product_list")).length, 1);         // đọc live để loại bản nháp trùng id SP đang bán (như xoá)
  assert.deepEqual(plain(r.plan.excludedLive), []);
  assert.equal(w.state.posts.length, 0);
});

test("prepare: ví dụ của Shopee — flag 15 bị bỏ, 31 đăng được, 0 bị bỏ; flag có bit khác (47 = 32+15) vẫn bỏ, 48 (32+16) đăng được", async () => {
  const flags = new Map([[1, 15], [2, 31], [3, 0], [4, 47], [5, 48], [6, 16]]);
  const w = world({ drafts: [1, 2, 3, 4, 5, 6], flagOf: (id) => flags.get(id) });
  const r = await core.preparePublishDrafts(mkDeps(w).deps);
  assert.deepEqual(plain(r.plan.items.map((i) => i.id)), [2, 5, 6]);
  assert.deepEqual(plain(r.plan.skipped.map((i) => [i.id, i.flag])), [[1, 15], [3, 0], [4, 47]]);
});

test("prepare: dòng KHÔNG có validation_flag không đăng được (bỏ qua, đếm noFlag, ghi log) — không đoán; SP không có SKU thì nhãn là tên", async () => {
  const lines = [];
  const w = world({
    drafts: [1, 2, 3], flagOf: (id) => (id === 1 ? undefined : 31),
    draftPage: (n, rows) => rows.map((r) => (r.id === 1 ? { ...r, parent_sku: "" } : r)),
  });
  const r = await core.preparePublishDrafts(mkDeps(w, { log: (l) => lines.push(l) }).deps);
  assert.deepEqual(plain(r.plan.items.map((i) => i.id)), [2, 3]);
  assert.deepEqual(plain([r.plan.noFlag, r.plan.skippedLabels]), [1, ["Bản nháp 1"]]);
  assert.ok(lines.some((l) => l.includes("đăng được (bit 16) 2, bỏ qua 1") && l.includes("1 dòng không có validation_flag")));
  assert.ok(lines.some((l) => l.includes("chưa đủ điều kiện (đủ danh sách): Bản nháp 1")));
});

test("prepare: không SP nào đăng được → empty (kế hoạch vẫn có danh sách bỏ qua); không có bản nháp → empty; thiếu cookie / đọc thiếu → lỗi, không có kế hoạch", async () => {
  const none = await core.preparePublishDrafts(mkDeps(world({ drafts: range(20, 1000), flagOf: () => 15 })).deps);
  assert.deepEqual([none.ok, none.empty, none.plan.items.length, none.plan.skipped.length], [true, true, 0, 20]);
  const zero = await core.preparePublishDrafts(mkDeps(world({ drafts: [] })).deps);
  assert.deepEqual([zero.ok, zero.empty], [true, true]);
  const noCds = await core.preparePublishDrafts({ ...mkDeps(world({ drafts: [1] })).deps, cds: "" });
  assert.equal(noCds.ok, false);
  assert.match(noCds.error, /SPC_CDS/);
  const w = world({ drafts: range(130, 1000), draftPage: (n, rows, st) => (n === 2 ? st.drafts.slice(0, 48).map((id) => draftRow(id, () => 31)) : rows) });
  const short = await core.preparePublishDrafts(mkDeps(w).deps);
  assert.equal(short.ok, false);
  assert.match(short.error, /chỉ đọc được \d+\/130 SP khác nhau/);
  assert.equal(short.plan, undefined);
  assert.equal(w.state.posts.length, 0);
});

// ── Bước 2: đăng ───────────────────────────────────────────────────────────────────────────────────────────────────────

test("đăng 45 bản nháp thành 3 lô 20/20/5, nghỉ 1–2 giây giữa các lô, body {unpublished_ids, unlisted:false} tới URL publish_product, đọc lại xác nhận: đã hiển thị 45, còn 0", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps, waits } = mkDeps(w);
  const progress = [];
  const lines = [];
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts({ ...deps, progress: (p) => progress.push(p.text), log: (l) => lines.push(l) }, plan);

  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(w.state.posts.map((p) => p.body.unpublished_ids.length)), [20, 20, 5]);
  assert.ok(w.state.posts.every((p) => p.url.startsWith(`https://banhang.shopee.vn${PUBLISH_PATH}?SPC_CDS=cds-abc&SPC_CDS_VER=2`)));
  assert.ok(w.state.posts.every((p) => JSON.stringify(Object.keys(p.body)) === '["unpublished_ids","unlisted"]' && p.body.unlisted === false));
  assert.deepEqual(plain([r.sentBatches, r.sentIds, r.totalBatches, r.published, r.okCount, r.requested, r.remainingTotal, r.remainingIds]), [3, 45, 3, 45, 45, 45, 0, []]);
  assert.deepEqual(plain([r.sentAny, r.stopped, r.failedItems, r.errorGroups]), [true, false, [], []]);
  assert.deepEqual(waits.slice(0, 2), [1990, 1990]);
  assert.ok(waits.every((ms) => ms >= 1000 && ms <= 2000));
  assert.ok(progress.some((t) => t.startsWith("Đang hiển thị lô 1/3 (20 bản nháp)")) && progress.some((t) => t.includes("lô 3/3")));
  assert.ok(progress.filter((t) => t.startsWith("Đang hiển thị")).every((t) => t.includes("Đừng đóng hay F5")));
  assert.ok(lines.some((l) => l.startsWith("publish_product lô 1 response (HTTP 200): {")));
  assert.equal(lines.filter((l) => l.startsWith("publish_product lô")).length, 1);
});

test("CHỈ gửi id đủ điều kiện: 130 bản nháp, 1/3 bit 16 tắt → mọi id gửi đều có bit 16, đúng 87 id, 5 lô; id bị bỏ qua không bao giờ vào POST; live chỉ được ĐỌC (prepare + đọc lại), không bao giờ gửi", async () => {
  const w = world({ drafts: range(130, 1000), flagOf: mixed, live: range(10, 900000) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(r.ok, true, r.error);                                              // còn 43 bản nháp bị bỏ qua nhưng KHÔNG thuộc id đã gửi → vẫn ok
  const sent = sentIds(w);
  assert.equal(sent.length, 87);
  assert.ok(sent.every((id) => id % 3 !== 0 && id >= 1000 && id < 1130));
  assert.deepEqual(plain(w.state.posts.map((p) => p.body.unpublished_ids.length)), [20, 20, 20, 20, 7]);
  assert.equal(w.state.gets.filter((p) => p.endsWith("/search_product_list")).length, 2);
  assert.equal(sent.some((id) => id >= 900000), false);
  assert.equal(r.remainingTotal, 43);
});

test("lỗi theo từng SP (code != 0) KHÔNG dừng lượt: các lô sau vẫn gửi; gộp theo user_message ('12 SP: …'); số đã hiển thị lấy từ lần đọc lại", async () => {
  const failIds = new Map([...range(12, 1000).map((id) => [id, "Thiếu thuộc tính bắt buộc"]), [1030, "Ảnh không hợp lệ"]]);
  const w = world({ drafts: range(45, 1000), failIds });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(w.state.posts.length, 3);                                           // không dừng
  assert.equal(r.ok, false);
  assert.deepEqual(plain([r.sentBatches, r.okCount, r.published, r.remainingTotal, r.failedItems.length]), [3, 32, 32, 13, 13]);
  assert.deepEqual(plain(r.errorGroups), [{ message: "Thiếu thuộc tính bắt buộc", count: 12 }, { message: "Ảnh không hợp lệ", count: 1 }]);
  assert.deepEqual(plain(r.failedIds.slice(0, 3)), [1000, 1001, 1002]);
  assert.equal(r.failedBatch, null);                                               // không phải lỗi lô
  assert.equal(r.remainingIds.length, 13);
  assert.match(r.error, /đã gửi hiển thị 45 bản nháp nhưng đọc lại còn 13 id: 1000, 1001/);
});

test("response sai dạng (thiếu data.result) ở lô 2 → coi là lỗi lô: dừng, KHÔNG gửi lô 3, vẫn đọc lại; số thật = lần đọc lại", async () => {
  const w = world({ drafts: range(45, 1000), behaviour: (n) => (n === 2 ? { status: 200, json: { code: 0, message: "success", data: {} } } : null) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(w.state.posts.length, 2);
  assert.equal(r.ok, false);
  assert.deepEqual(plain([r.sentBatches, r.sentAny, r.failedBatch, r.published, r.remainingTotal]), [1, true, 2, 20, 25]);   // lô 2 không có result nên không gom
  assert.match(r.error, /Dừng do lỗi lô 2\/3 \(response sai dạng: thiếu data\.result/);
  assert.match(r.error, /thực tế đã hiển thị 20, còn 25 bản nháp/);
  assert.match(r.error, /id đã gửi hiển thị mà còn: 1020, 1021/);
  assert.match(r.error, /không gửi các lô sau/);
});

test("lỗi cả lô các kiểu đều dừng: HTTP 500, code ngoài khác 0, không phải JSON, lỗi mạng; POST đã đi nên vẫn đọc lại", async () => {
  const cases = {
    "HTTP 500": () => ({ status: 500, json: { code: 0, data: { result: [] } } }),
    "code ngoài khác 0": () => ({ status: 200, json: { code: 7, message: "busy" } }),
    "không phải JSON": () => ({ status: 200, json: null }),
  };
  for (const [name, mk] of Object.entries(cases)) {
    const w = world({ drafts: range(45, 1000), behaviour: (n) => (n === 1 ? mk() : null) });
    const { deps } = mkDeps(w);
    const plan = (await core.preparePublishDrafts(deps)).plan;
    const r = await core.publishDrafts(deps, plan);
    assert.equal(r.ok, false, name);
    assert.equal(w.state.posts.length, 1, name);
    assert.equal(r.sentBatches, 0, name);
    assert.equal(r.sentAny, true, name);
    assert.match(r.error, /Dừng do lỗi lô 1\/3 .*thực tế đã hiển thị 0, còn 45 bản nháp/, name);
  }
  const w = world({ drafts: range(45, 1000) });
  const deps = mkDeps({ ...w, postJson: async () => { throw new Error("Failed to fetch"); } }).deps;
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(r.ok, false);
  assert.match(r.error, /lỗi mạng: Failed to fetch — chưa rõ lô này đã hiển thị chưa/);
  assert.equal(r.sentAny, true);
});

test("đọc lại sau khi đăng: response báo code 0 mà SP vẫn còn trong bản nháp → ok false, liệt kê id còn (không tính là đã hiển thị)", async () => {
  const w = world({ drafts: range(25, 1000), stubborn: new Set([1003, 1024]) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(r.ok, false);
  assert.deepEqual(plain([r.okCount, r.published, r.remainingTotal, r.remainingIds, r.failedItems]), [25, 23, 2, [1003, 1024], []]);
  assert.match(r.error, /đọc lại còn 2 id: 1003, 1024/);
});

test("đọc lại sau khi đăng cũng phải duyệt HẾT các trang: 130 bản nháp, 60 id cuối không lên → đọc lại thấy đủ 60 (2 trang)", async () => {
  const w = world({ drafts: range(130, 1000), stubborn: new Set(range(60, 1070)) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.deepEqual(plain([r.ok, r.published, r.remainingTotal, r.remainingIds.length]), [false, 70, 60, 60]);
  assert.deepEqual(plain(r.remainingIds), range(60, 1070));
});

test("kế hoạch dùng lại: giữa prepare và xác nhận một bản nháp mất bit 16 / biến mất khỏi bản nháp → KHÔNG gửi; báo kế hoạch 45 → chỉ gửi 42", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  w.state.flags.set(1005, 15);                                                     // Shopee tắt bit 16 (vd SP bị sửa thành thiếu thuộc tính)
  w.state.drafts.splice(w.state.drafts.indexOf(1010), 1);                          // user đăng tay / xoá tay
  w.state.drafts.splice(w.state.drafts.indexOf(1020), 1);
  const lines = [];
  const r = await core.publishDrafts({ ...deps, log: (l) => lines.push(l) }, plan);
  assert.equal(sentIds(w).length, 42);
  assert.ok(!sentIds(w).some((id) => [1005, 1010, 1020].includes(id)));
  assert.deepEqual(plain(r.shrunk), { planned: 45, toSend: 42, notInDrafts: 2, nowLive: 0, notEligible: 1 });
  assert.ok(lines.some((l) => l.includes("kế hoạch 45 → chỉ gửi 42")));
  assert.equal(r.ok, true, r.error);                                               // 1005 còn trong bản nháp nhưng không thuộc id đã gửi
  assert.equal(r.remainingTotal, 1);
});

test("toàn bộ kế hoạch biến mất khỏi bản nháp → không gửi gì, ok, requested 0", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  w.state.drafts.length = 0;
  const r = await core.publishDrafts(deps, plan);
  assert.deepEqual(plain([r.ok, r.requested, r.sentAny, r.published, r.shrunk.toSend]), [true, 0, false, 0, 0]);
  assert.equal(w.state.posts.length, 0);
});

test("shop đổi trước khi đăng (shop_info ngay trước khi đăng khác lúc đọc) → huỷ, không gửi gì; đổi GIỮA LƯỢT → dừng ngay, không gửi lô nữa, không đồng bộ (skipSync)", async () => {
  const w = world({ drafts: range(45, 1000), shopIds: [7, 999] });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(r.ok, false);
  assert.equal(r.sentAny, false);
  assert.match(r.error, /shop đã đổi \(lúc đọc 7, bây giờ 999\) — huỷ, không hiển thị gì/);
  assert.equal(w.state.posts.length, 0);

  const w2 = world({ drafts: range(45, 1000), shopIds: [7, 7, 7, 7, 999] });          // prepare, đọc lại, kiểm trước lô 1, 2, lô 3 = 999
  const d2 = mkDeps(w2).deps;
  const plan2 = (await core.preparePublishDrafts(d2)).plan;
  const r2 = await core.publishDrafts(d2, plan2);
  assert.equal(w2.state.posts.length, 2);
  assert.deepEqual(plain([r2.ok, r2.shopChanged, r2.skipSync, r2.sentAny, r2.postsIssued]), [false, true, true, true, 2]);
  assert.match(r2.error, /shop đã đổi giữa lượt — dừng \(lúc đọc 7, bây giờ 999\); đã gửi 2 POST cho shop 7/);
});

test("kế hoạch sai / bị tráo → không gửi gì: không có kế hoạch, kế hoạch rỗng, id không phải số nguyên dương (kể cả id kiểu chuỗi), thiếu cookie", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const cases = [
    [undefined, /chưa có kế hoạch hiển thị/], [{ ...plan, items: [] }, /không có bản nháp nào đủ điều kiện để hiển thị/],
    [{ ...plan, items: [...plan.items, { id: "900001", name: "x" }] }, /id hiển thị không hợp lệ/], [{ ...plan, items: [{ id: 1.5 }] }, /id hiển thị không hợp lệ/],
    [{ ...plan, shopId: "7" }, /chưa có kế hoạch hiển thị/],
  ];
  for (const [p, re] of cases) {
    const r = await core.publishDrafts(deps, p);
    assert.equal(r.ok, false);
    assert.match(r.error, re);
    assert.equal(r.sentAny, false);
  }
  const noCds = await core.publishDrafts({ ...deps, cds: "" }, plan);
  assert.match(noCds.error, /SPC_CDS — không hiển thị/);
  assert.equal(w.state.posts.length, 0);
});

test("callback tiến độ ném lỗi (giao diện hỏng) không làm hỏng lượt hiển thị", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w, { progress: () => { throw new Error("UI"); } });
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(r.ok, true, r.error);
  assert.equal(r.published, 45);
});

// ── Nút Dừng ───────────────────────────────────────────────────────────────────────────────────────────────────────────

test("dừng ngay SAU khi lô 2 gửi xong (7 lô) → chỉ 2 lô; vẫn đọc lại xác nhận; 'đã hiển thị 40, còn 90'", async () => {
  const w = world({ drafts: range(130, 1000) });
  const session = core.createPublishSession();
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const post = async (url, body) => { const r = await w.postJson(url, body); if (w.state.posts.length === 2) session.stop(); return r; };
  const gets0 = w.state.gets.length;
  const r = await session.run({ ...deps, postJson: post }, plan);
  assert.equal(w.state.posts.length, 2);
  assert.deepEqual(plain([r.ok, r.stopped, r.sentBatches, r.sentIds, r.totalBatches, r.published, r.remainingTotal, r.sentAny]), [true, true, 2, 40, 7, 40, 90, true]);
  assert.ok(w.state.gets.slice(gets0).some((p) => p.endsWith("/get_draft_product_list")));
  assert.equal(session.running, false);
  assert.equal(session.progress, null);
});

test("dừng khi lô 3 đang gửi dở → lô 3 vẫn chạy xong (không cắt ngang request), từ lô 4 không gửi gì", async () => {
  const w = world({ drafts: range(130, 1000) });
  const session = core.createPublishSession();
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const mid = async (url, body) => { if (w.state.posts.length === 2) session.stop(); return w.postJson(url, body); };
  const r = await session.run({ ...deps, postJson: mid }, plan);
  assert.equal(w.state.posts.length, 3);
  assert.deepEqual(plain([r.stopped, r.sentBatches, r.published, r.remainingTotal]), [true, 3, 60, 70]);
});

test("dừng ĐÚNG LÚC đang nghỉ giữa hai lô → thoát nghỉ ngay (nghỉ không bao giờ kết thúc cũng không treo), không gửi thêm lô nào", async () => {
  const w = world({ drafts: range(130, 1000) });
  const session = core.createPublishSession();
  let armed = false;
  let blocked = 0;
  const sleep = () => {
    if (armed && blocked++ === 0) { setTimeout(() => session.stop(), 0); return new Promise(() => {}); }
    return Promise.resolve();
  };
  const { deps } = mkDeps(w, { sleep, postJson: async (url, body) => { armed = true; return w.postJson(url, body); } });
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await Promise.race([
    session.run(deps, plan),
    new Promise((_, rej) => setTimeout(() => rej(new Error("TREO: Dừng không đánh thức được lần nghỉ")), 2000)),
  ]);
  assert.equal(w.state.posts.length, 1);
  assert.deepEqual(plain([r.stopped, r.sentBatches, r.published, r.remainingTotal]), [true, 1, 20, 110]);
});

test("Dừng bấm ngay sau begin() (trước mọi await): không gửi, không đọc gì thêm; bấm Dừng khi rảnh không làm gì và không 'nhớ' sang lượt sau; phiên chỉ chạy một lượt một lúc", async () => {
  const w = world({ drafts: range(45, 1000) });
  const session = core.createPublishSession();
  assert.equal(session.stop(), false);
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const handle = session.begin();
  assert.equal(session.running, true);
  assert.equal(session.begin(), null);
  assert.equal(session.stop(), true);
  const getsBefore = w.state.gets.length;
  const r = await handle.run(deps, plan);
  assert.deepEqual(plain([r.ok, r.stopped, r.sentAny, r.published]), [true, true, false, 0]);
  assert.equal(w.state.posts.length, 0);
  assert.equal(w.state.gets.length, getsBefore);
  assert.equal(session.running, false);

  const ok2 = await session.run(deps, plan);
  assert.equal(ok2.ok, true, ok2.error);
  assert.equal(ok2.stopped, false);

  let release;
  const gate = new Promise((res) => { release = res; });
  const w2 = world({ drafts: range(45, 1000) });
  const d2 = mkDeps(w2, { postJson: async (url, body) => { await gate; return w2.postJson(url, body); } }).deps;
  const plan2 = (await core.preparePublishDrafts(d2)).plan;
  const first = session.run(d2, plan2);
  await new Promise((res) => setTimeout(res, 10));
  assert.match(session.progress.text, /Đang hiển thị lô 1\/3/);
  const second = await session.run(d2, plan2);
  assert.equal(second.ok, false);
  assert.match(second.error, /đang có lượt hiển thị chạy/);
  assert.equal(session.stop(), true);
  release();
  assert.equal((await first).stopped, true);
});

test("luồng xoá không bị ảnh hưởng: phiên xoá báo 'lượt xoá', xoá vẫn gửi {unpublished_ids} (không có unlisted) tới delete_product", async () => {
  const w = world({ drafts: range(25, 1000) });
  const { deps } = mkDeps(w, { postJson: async (url, body) => { w.state.posts.push({ url, body: plain(body) }); for (const id of body.unpublished_ids) w.state.drafts.splice(w.state.drafts.indexOf(id), 1); return { status: 200, json: { code: 0 } }; } });
  const session = core.createDeleteSession();
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await session.run(deps, plan, "25");
  assert.equal(r.ok, true, r.error);
  assert.ok(w.state.posts.every((p) => p.url.includes("/api/tool/mass_product/delete_product/") && JSON.stringify(Object.keys(p.body)) === '["unpublished_ids"]'));
});

// ── Vòng 2: trùng id live, câu báo mâu thuẫn, khoá `error` ─────────────────────────────────────────────────────────────────

test("bản nháp TRÙNG id SP đang hoạt động bị loại khỏi kế hoạch hiển thị (như xoá): nháp 1..5, live có 3 → chỉ gửi [1,2,4,5]; báo excludedLive; bản nháp 3 còn nguyên", async () => {
  const w = world({ drafts: [1, 2, 3, 4, 5], live: [3, 900000] });
  const lines = [];
  const { deps } = mkDeps(w, { log: (l) => lines.push(l) });
  const prep = await core.preparePublishDrafts(deps);
  assert.deepEqual(plain([prep.ok, prep.empty, prep.plan.items.map((i) => i.id), prep.plan.excludedLive, prep.plan.skipped.length]), [true, false, [1, 2, 4, 5], [3], 0]);
  assert.ok(lines.some((l) => l.includes("loại 1 id trùng live") && l.includes("đăng được (bit 16) 4")));
  assert.ok(lines.some((l) => l.includes("trùng SP đang hoạt động (loại khỏi kế hoạch): 3")));
  const r = await core.publishDrafts(deps, prep.plan);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(sentIds(w)), [1, 2, 4, 5]);
  assert.deepEqual(plain(w.state.drafts), [3]);
  assert.equal(w.state.gets.filter((p) => p.endsWith("/search_product_list")).length, 2);        // prepare + đọc lại trước lô đầu
});

test("trùng id live thắng bit 16: nháp vừa trùng live vừa bit 16 tắt chỉ tính là 'trùng' (không lọt vào nhóm chưa đủ điều kiện); toàn bộ trùng → empty", async () => {
  const w = world({ drafts: [1, 2, 3], live: [1, 2], flagOf: (id) => (id === 1 ? 15 : 31) });
  const r = await core.preparePublishDrafts(mkDeps(w).deps);
  assert.deepEqual(plain([r.plan.items.map((i) => i.id), r.plan.excludedLive, r.plan.skipped.length]), [[3], [1, 2], 0]);
  const all = await core.preparePublishDrafts(mkDeps(world({ drafts: [1, 2], live: [1, 2] })).deps);
  assert.deepEqual(plain([all.ok, all.empty, all.plan.excludedLive]), [true, true, [1, 2]]);
});

test("SP vừa lên live giữa prepare và xác nhận (còn lọt trong danh sách bản nháp do trễ) → đọc lại trước lô đầu loại, KHÔNG gửi; shrunk.nowLive", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  w.state.live.push(1005, 1006);
  const r = await core.publishDrafts(deps, plan);
  assert.equal(sentIds(w).length, 43);
  assert.ok(!sentIds(w).includes(1005) && !sentIds(w).includes(1006));
  assert.deepEqual(plain(r.shrunk), { planned: 45, toSend: 43, notInDrafts: 0, nowLive: 2, notEligible: 0 });
  assert.equal(r.ok, true, r.error);
});

test("response thiếu kết quả cho một id mà đọc lại thấy id đã rời bản nháp → KHÔNG báo lỗi (hết '✓ 3/3 (1 lỗi …)'); còn trong bản nháp thì giữ lỗi; lỗi code != 0 của Shopee giữ nguyên dù SP vẫn rời nháp", async () => {
  const removeAll = (body, st) => { for (const id of body.unpublished_ids) { const i = st.drafts.indexOf(id); if (i >= 0) st.drafts.splice(i, 1); } };
  const result = (ids, patch = {}) => ids.map((id) => (id in patch ? patch[id] : { unpublished_id: id, product_id: id + 1, code: 0, message: "success", user_message: "success" }));
  const run = async (behaviour, ids = [1001, 1002, 1003]) => {
    const w = world({ drafts: ids, behaviour });
    const { deps } = mkDeps(w);
    const plan = (await core.preparePublishDrafts(deps)).plan;
    return core.publishDrafts(deps, plan);
  };
  // 1) thiếu kết quả của 1003 nhưng 1003 đã rời nháp (Shopee thực ra đã đăng)
  const left = await run((n, body, st) => { removeAll(body, st); return { status: 200, json: { code: 0, data: { result: result([1001, 1002]) } } }; });
  assert.deepEqual(plain([left.ok, left.published, left.requested, left.remainingTotal, left.failedItems, left.errorGroups, left.failedIds]), [true, 3, 3, 0, [], [], []]);
  // 2) thiếu kết quả của 1003 và 1003 vẫn trong bản nháp → lỗi thật, giữ
  const stay = await run((n, body, st) => { removeAll({ unpublished_ids: [1001, 1002] }, st); return { status: 200, json: { code: 0, data: { result: result([1001, 1002]) } } }; });
  assert.deepEqual(plain([stay.ok, stay.published, stay.remainingIds, stay.failedItems.map((f) => f.id), stay.errorGroups]), [false, 2, [1003], [1003], [{ message: "response không có kết quả cho SP này", count: 1 }]]);
  // 3) Shopee báo code != 0 cho 1003 nhưng SP vẫn rời bản nháp → giữ nguyên báo lỗi (không đoán)
  const bad = { unpublished_id: 1003, code: 7, message: "x", user_message: "Lỗi lạ" };
  const odd = await run((n, body, st) => { removeAll(body, st); return { status: 200, json: { code: 0, data: { result: result([1001, 1002, 1003], { 1003: bad }) } } }; });
  assert.deepEqual(plain([odd.published, odd.failedItems.map((f) => f.id), odd.errorGroups, odd.failedIds]), [3, [1003], [{ message: "Lỗi lạ", count: 1 }], [1003]]);
});

test("publishOutcome xét khoá `error` cấp ngoài như deleteOutcome: {error:1, data:{result:[]}} là lỗi cả lô; error 0 / null / vắng thì bình thường", () => {
  const o = (json, ids = [1]) => plain(core.publishOutcome(200, json, ids));
  const r = o({ error: 1, data: { result: [] } });
  assert.equal(r.ok, false);
  assert.match(r.reason, /^error=1$/);
  for (const e of [0, null, undefined, ""]) assert.equal(o({ code: 0, error: e, data: { result: [{ unpublished_id: 1, code: 0 }] } }).ok, true, String(e));
  assert.equal(o({ code: 0, error: 3, data: {} }).ok, false);                                  // error ngoài khác 0, không có result → lỗi lô
  assert.match(o({ error: 90309999, message: "Không có quyền" }).reason, /error=90309999 \(Không có quyền\)/);
});

// ── Vòng 3: 'all failed', 429 / 403, cầu nối ───────────────────────────────────────────────────────────────────────────────

const DUP_MSG = "This product duplicates another in your shop. Please modify it or remove the duplicate.";
const allFailed = (body, msg = DUP_MSG) => ({
  status: 200,
  json: {
    code: 1000100006, message: "all failed", user_message: "all failed", transify_key: "ps_basicservice_error_10006",
    data: { result: body.unpublished_ids.map((id) => ({ unpublished_id: id, code: 1000100256, message: msg, user_message: msg })) },
  },
});

test("publishOutcome: code ngoài khác 0 (1000100006 'all failed') MÀ có data.result → vẫn dùng kết quả từng SP (lỗi theo SP, ok:true); thất bại một phần cũng vậy; không có result / result rỗng thì mới là lỗi lô", () => {
  const o = (json, ids) => plain(core.publishOutcome(200, json, ids));
  const raw = { code: 1000100006, message: "all failed", user_message: "all failed", data: { result: [{ unpublished_id: 1119253239, code: 1000100256, message: DUP_MSG, user_message: DUP_MSG }] } };
  const r = o(raw, [1119253239]);
  assert.deepEqual([r.ok, r.okIds, r.failedIds, r.failed[0].message, r.failed[0].code], [true, [], [1119253239], DUP_MSG, 1000100256]);
  const part = o({ code: 1000100007, message: "partial failed", data: { result: [{ unpublished_id: 1, code: 0 }, { unpublished_id: 2, code: 9, user_message: "Lỗi X" }] } }, [1, 2]);
  assert.deepEqual([part.ok, part.okIds, part.failedIds], [true, [1], [2]]);
  assert.equal(o({ error: 5, data: { result: [{ unpublished_id: 1, code: 0 }] } }, [1]).ok, true);       // error ngoài mà vẫn có kết quả theo SP
  for (const [name, json, re] of [
    ["code ngoài, không result", { code: 1000100006, message: "all failed" }, /code=1000100006 \(all failed\)/],
    ["code ngoài, data rỗng", { code: 4, message: "busy", data: {} }, /code=4/],
    ["code ngoài, result rỗng", { code: 4, data: { result: [] } }, /code=4/],
    ["error ngoài, không result", { error: 1 }, /error=1/],
    ["error ngoài, result rỗng", { error: 1, data: { result: [] } }, /error=1/],
    ["không có gì", { code: 0, data: {} }, /response sai dạng: thiếu data\.result/],
  ]) {
    const b = o(json, [1]);
    assert.equal(b.ok, false, name);
    assert.match(b.reason, re, name);
  }
});

test("publishOutcome: HTTP 429 → 'Shopee đang giới hạn tần suất (HTTP 429) …'; 403 → 'Shopee chặn lệnh (403) …'; mã khác vẫn 'HTTP n' — đều là lỗi cả lô", () => {
  for (const json of [null, { code: 0, data: { result: [{ unpublished_id: 1, code: 0 }] } }]) {          // dù body có vẻ thành công
    assert.equal(core.publishOutcome(429, json, [1]).reason, "Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút rồi chạy lại phần còn lại");
    assert.equal(core.publishOutcome(403, json, [1]).reason, "Shopee chặn lệnh (403) — thử F5 tab Seller Centre rồi chạy lại");
    assert.equal(core.publishOutcome(502, json, [1]).reason, "HTTP 502");
  }
  assert.equal(core.publishOutcome(429, null, [1]).ok, false);
});

test("'all failed' (code ngoài + result theo SP) KHÔNG phải lỗi lô: lô đầu không dừng, lỗi gộp 'N SP: …'; nhưng 2 lô LIỀN NHAU đều không SP nào lên và cùng code ngoài → DỪNG SỚM; thất bại một phần: SP tốt vẫn lên", async () => {
  const w = world({ drafts: range(45, 1000), behaviour: (n, body) => allFailed(body) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(w.state.posts.length, 2);                                           // 3 lô nhưng chỉ gửi 2: lô 3 bị chặn bởi dừng sớm
  assert.deepEqual(plain([r.ok, r.failedBatch, r.sentBatches, r.okCount, r.published, r.remainingTotal, r.failedItems.length]), [false, 2, 2, 0, 0, 45, 40]);
  assert.deepEqual(plain(r.errorGroups), [{ message: DUP_MSG, count: 40 }]);
  assert.match(r.error, /^Dừng sớm: 2 lô liền đều lỗi \(code=1000100006 \(all failed\)\) — kiểm lại các SP rồi chạy lại: thực tế đã hiển thị 0, còn 45 bản nháp/);
  assert.match(r.error, /không gửi các lô sau/);

  const w2 = world({
    drafts: range(25, 1000),
    behaviour: (n, body, st) => {
      const result = body.unpublished_ids.map((id) => {
        if (id % 5 === 0) return { unpublished_id: id, code: 1000100256, message: DUP_MSG, user_message: DUP_MSG };
        st.drafts.splice(st.drafts.indexOf(id), 1);
        return { unpublished_id: id, code: 0, message: "success", user_message: "success" };
      });
      return { status: 200, json: { code: 1000100007, message: "partial failed", data: { result } } };
    },
  });
  const d2 = mkDeps(w2).deps;
  const r2 = await core.publishDrafts(d2, (await core.preparePublishDrafts(d2)).plan);
  assert.deepEqual(plain([r2.published, r2.okCount, r2.failedItems.length, r2.remainingTotal, r2.errorGroups]), [20, 20, 5, 5, [{ message: DUP_MSG, count: 5 }]]);
  assert.equal(w2.state.posts.length, 2);
});

test("code ngoài khác 0 KHÔNG có data.result (hoặc error ngoài không result) → lỗi lô: dừng, không gửi lô sau, vẫn đọc lại", async () => {
  for (const [name, json, re] of [
    ["code ngoài", { code: 1000100006, message: "all failed" }, /code=1000100006 \(all failed\)/],
    ["error ngoài", { error: 1, message: "bad" }, /error=1 \(bad\)/],
    ["error ngoài + result rỗng", { error: 1, data: { result: [] } }, /error=1/],
  ]) {
    const w = world({ drafts: range(45, 1000), behaviour: (n) => (n === 2 ? { status: 200, json } : null) });
    const { deps } = mkDeps(w);
    const plan = (await core.preparePublishDrafts(deps)).plan;
    const r = await core.publishDrafts(deps, plan);
    assert.equal(w.state.posts.length, 2, name);
    assert.deepEqual(plain([r.ok, r.failedBatch, r.sentBatches]), [false, 2, 1], name);
    assert.match(r.error, re, name);
    assert.match(r.error, /^Dừng do lỗi lô 2\/3 /, name);
  }
});

test("HTTP 429 / 403 ở POST → dừng ngay, không gửi lô sau, câu báo đúng; 429 khi kiểm shop trước lô / khi đọc lại / khi đọc danh sách ở bước prepare cũng dừng", async () => {
  const RATE = "Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút rồi chạy lại phần còn lại";
  for (const [status, text] of [[429, RATE], [403, "Shopee chặn lệnh (403) — thử F5 tab Seller Centre rồi chạy lại"]]) {
    const w = world({ drafts: range(45, 1000), behaviour: (n) => (n === 2 ? { status, json: null } : null) });
    const { deps } = mkDeps(w);
    const plan = (await core.preparePublishDrafts(deps)).plan;
    const r = await core.publishDrafts(deps, plan);
    assert.equal(w.state.posts.length, 2, String(status));                         // lô 3 không gửi
    assert.equal(r.ok, false);
    assert.equal(r.failedBatch, 2);
    assert.match(r.error, new RegExp(`^Dừng do lỗi lô 2/3 \\(${text.replace(/[()]/g, "\\$&")}\\)`), String(status));
    assert.equal(r.sentAny, true);
  }
  // 429 ở lần kiểm shop_info trước lô 2 (fetchJson ném đúng câu của content.js)
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w, { fetchJson: async (url) => { if (w.state.posts.length >= 1 && url.includes("shop_info")) throw new Error(RATE); return w.fetchJson(url); } });
  const plan = (await core.preparePublishDrafts({ ...deps, fetchJson: w.fetchJson })).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(w.state.posts.length, 1);
  assert.match(r.error, /^Dừng do lỗi lô 2\/3 \(không kiểm được shop trước lô: Shopee đang giới hạn tần suất \(HTTP 429\)/);
  // 429 khi đọc danh sách ở prepare: không có kế hoạch
  const p = await core.preparePublishDrafts({ ...deps, fetchJson: async () => { throw new Error(RATE); } });
  assert.equal(p.ok, false);
  assert.match(p.error, /Shopee đang giới hạn tần suất \(HTTP 429\)/);
});

test("dừng sớm: chỉ khi các lô LIỀN NHAU không có SP nào lên VÀ cùng code ngoài khác 0; có SP lên / khác code / code ngoài = 0 thì chạy tiếp; lô cuối không bị coi là 'dừng sớm'; 2.000 bản nháp trùng không bắn 100 POST", async () => {
  const run = async (n, behaviour) => {
    const w = world({ drafts: range(n, 1000), behaviour });
    const { deps } = mkDeps(w);
    const plan = (await core.preparePublishDrafts(deps)).plan;
    return { w, r: await core.publishDrafts(deps, plan) };
  };
  // lô 2 có SP lên → streak đứt, chạy hết 4 lô
  const a = await run(80, (n, body, st) => {
    if (n !== 2) return allFailed(body);
    for (const id of body.unpublished_ids) st.drafts.splice(st.drafts.indexOf(id), 1);
    return { status: 200, json: { code: 1000100006, message: "partial", data: { result: body.unpublished_ids.map((id) => ({ unpublished_id: id, code: 0 })) } } };
  });
  assert.equal(a.w.state.posts.length, 4);
  // khác code ngoài giữa hai lô → không tính liền nhau
  const b = await run(80, (n, body) => { const r = allFailed(body); r.json.code = n % 2 ? 1000100006 : 1000100007; return r; });
  assert.equal(b.w.state.posts.length, 4);
  // code ngoài = 0 (lỗi theo SP thuần) → chạy hết
  const c = await run(80, (n, body) => ({ status: 200, json: { code: 0, data: { result: body.unpublished_ids.map((id) => ({ unpublished_id: id, code: 5, message: "x", user_message: "x" })) } } }));
  assert.equal(c.w.state.posts.length, 4);
  assert.equal(c.r.failedBatch, null);
  // chỉ 2 lô, cả hai lỗi: lô 2 là lô CUỐI → không còn gì để "dừng sớm", chạy bình thường
  const d = await run(40, (n, body) => allFailed(body));
  assert.deepEqual(plain([d.w.state.posts.length, d.r.failedBatch, d.r.sentBatches]), [2, null, 2]);
  // 2.000 bản nháp trùng
  const e = await run(2000, (n, body) => allFailed(body));
  assert.equal(e.w.state.posts.length, 2);
  assert.match(e.r.error, /^Dừng sớm: 2 lô liền đều lỗi/);
});

test("publishOutcome: code ngoài khác 0 mà result có phần tử nhưng KHÔNG khớp id nào của lô (thiếu unpublished_id / id ngoài lô) → lỗi lô, giữ câu của Shopee; khớp một phần → lỗi theo SP, id thiếu kèm câu code ngoài", () => {
  const o = (json, ids) => plain(core.publishOutcome(200, json, ids));
  for (const result of [[{ code: 5, message: "x" }], [{ unpublished_id: 99, code: 0 }], [{ unpublished_id: 99, code: 0 }, { code: 3 }, null, "x"]]) {
    const r = o({ code: 1000100001, message: "system error: please retry later", data: { result } }, [1, 2]);
    assert.equal(r.ok, false, JSON.stringify(result));
    assert.equal(r.reason, "code=1000100001 (system error: please retry later)");
  }
  const part = o({ code: 1000100007, message: "partial failed", data: { result: [{ unpublished_id: 1, code: 0 }] } }, [1, 2]);
  assert.deepEqual([part.ok, part.okIds, part.failedIds], [true, [1], [2]]);
  assert.equal(part.failed[0].message, "response không có kết quả cho SP này — code=1000100007 (partial failed)");
  assert.equal(part.failed[0].missing, true);
  assert.equal(part.outerKey, "code:1000100007");
  // không có code ngoài: entry không khớp vẫn chỉ là "thiếu kết quả" theo SP (như trước)
  const plainMiss = o({ code: 0, data: { result: [{ unpublished_id: 99, code: 0 }] } }, [1]);
  assert.deepEqual([plainMiss.ok, plainMiss.failed[0].message, plainMiss.outerKey], [true, "response không có kết quả cho SP này", null]);
});

test("failedIds NỐI thêm qua các lô: lô 1–2 lỗi từng SP (40 id), lô 3 HTTP 429 → failedIds vẫn đủ 40 (không bị ghi đè bằng [] của lô lỗi)", async () => {
  const failIds = new Map(range(40, 1000).map((id) => [id, "Thiếu thuộc tính"]));
  const w = world({ drafts: range(45, 1000), failIds, behaviour: (n) => (n === 3 ? { status: 429, json: null } : null) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const r = await core.publishDrafts(deps, plan);
  assert.equal(w.state.posts.length, 3);
  assert.equal(r.failedBatch, 3);
  assert.equal(r.failedIds.length, 40);
  assert.deepEqual(plain(r.failedIds), range(40, 1000));
  assert.equal(r.failedItems.length, 40);
  assert.match(r.error, /^Dừng do lỗi lô 3\/3 \(Shopee đang giới hạn tần suất/);
});

test("bắt tay cầu nối (makeBridgePing): pong đúng id / cửa sổ / origin → true; pong sai id / sai nguồn / sai tag bị bỏ qua; không có → false sau timeout; luôn gỡ listener", async () => {
  const sent = [];
  const win = makeFakeWin({ onPost: (m) => sent.push(m) });
  const ping = core.makeBridgePing({ win, setTimer: setTimeout, clearTimer: clearTimeout, timeoutMs: 1000 });
  const p = ping();
  await tick();
  assert.deepEqual(plain([sent[0].tag, sent[0].kind]), [core.BRIDGE_TAG, "ping"]);
  const id = sent[0].id;
  const o = win.location.origin;
  for (const ev of [
    { source: { postMessage() {} }, origin: o, data: { tag: core.BRIDGE_TAG, kind: "pong", id } }, { source: win, origin: "https://evil.example.com", data: { tag: core.BRIDGE_TAG, kind: "pong", id } },
    { source: win, origin: o, data: { tag: core.BRIDGE_TAG, kind: "pong", id: id + "x" } }, { source: win, origin: o, data: { tag: "khac", kind: "pong", id } },
    { source: win, origin: o, data: { tag: core.BRIDGE_TAG, kind: "res", id } }, { source: win, origin: o, data: null },
  ]) win.deliver(ev);
  await tick();
  assert.equal(win.listenerCount(), 1);                                            // vẫn chờ
  win.deliver({ source: win, origin: o, data: { tag: core.BRIDGE_TAG, kind: "pong", id } });
  assert.equal(await p, true);
  assert.equal(win.listenerCount(), 0);
  const none = core.makeBridgePing({ win, setTimer: setTimeout, clearTimer: clearTimeout, timeoutMs: 20 });
  assert.equal(await none(), false);
  assert.equal(win.listenerCount(), 0);
});

test("publishDrafts: bắt tay thất bại (bridgePing → false) → 'Cầu nối trong trang chưa nạp — F5 …', KHÔNG POST, KHÔNG đọc gì, không tính là đã gửi (sentAny false, postsIssued 0, không đọc lại); bắt tay OK thì chạy bình thường", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w);
  const plan = (await core.preparePublishDrafts(deps)).plan;
  const gets0 = w.state.gets.length;
  const r = await core.publishDrafts({ ...deps, bridgePing: async () => false }, plan);
  assert.deepEqual(plain([r.ok, r.sentAny, r.postsIssued, r.stopped, r.error]), [false, false, 0, null, "Cầu nối trong trang chưa nạp — F5 tab Seller Centre rồi chạy lại"]);
  assert.equal(w.state.posts.length, 0);
  assert.equal(w.state.gets.length, gets0);
  const ok2 = await core.publishDrafts({ ...deps, bridgePing: async () => true }, plan);
  assert.equal(ok2.ok, true, ok2.error);
  assert.equal(w.state.posts.length, 3);
});

test("page-bridge.js: bắt tay ping → pong (cùng id); ping sai nguồn / sai tag không được trả lời", async () => {
  const win = makeFakeWin({});
  const pageCtx = vm.createContext({ URL, JSON, Promise, Error, Object, String, Array, AbortController, setTimeout, clearTimeout });
  pageCtx.window = pageCtx; pageCtx.location = win.location; pageCtx.addEventListener = win.addEventListener; pageCtx.postMessage = (d) => { win.out.push(d); };
  pageCtx.fetch = async () => { throw new Error("không được gọi"); };
  vm.runInContext(BRIDGE_SRC, pageCtx);
  const pageWin = vm.runInContext("window", pageCtx);
  win.deliver({ source: pageWin, origin: win.location.origin, data: { tag: core.BRIDGE_TAG, kind: "ping", id: "p1" } });
  await tick();
  assert.deepEqual(plain(win.out.splice(0)), [{ tag: core.BRIDGE_TAG, kind: "pong", id: "p1" }]);
  win.deliver({ source: { postMessage() {} }, origin: win.location.origin, data: { tag: core.BRIDGE_TAG, kind: "ping", id: "p2" } });
  win.deliver({ source: pageWin, origin: win.location.origin, data: { tag: "khac", kind: "ping", id: "p3" } });
  await tick();
  assert.deepEqual(win.out, []);
});

test("page-bridge.js: fetch tự huỷ sau 60 giây (setTimeout abort) và luôn clearTimeout khi xong; bỏ setTimeout abort thì test đỏ", async () => {
  const win = makeFakeWin({});
  const timers = [];
  const cleared = [];
  let signalSeen = null;
  const pageCtx = vm.createContext({
    URL, JSON, Promise, Error, Object, String, Array, AbortController,
    setTimeout: (f, ms) => { timers.push({ f, ms }); return timers.length; }, clearTimeout: (h) => cleared.push(h),
  });
  pageCtx.window = pageCtx; pageCtx.location = win.location; pageCtx.addEventListener = win.addEventListener; pageCtx.postMessage = (d) => { win.out.push(d); };
  let mode = "hang";
  pageCtx.fetch = (u, init) => {
    signalSeen = init.signal;
    if (mode === "ok") return Promise.resolve({ status: 200, text: async () => "{}" });
    return new Promise((_, reject) => init.signal.addEventListener("abort", () => reject(new Error("The operation was aborted"))));    // fetch treo tới khi bị huỷ
  };
  vm.runInContext(BRIDGE_SRC, pageCtx);
  const pageWin = vm.runInContext("window", pageCtx);
  const good = `https://banhang.shopee.vn${PUBLISH_PATH}?SPC_CDS=x&SPC_CDS_VER=2`;
  const req = (id) => ({ tag: core.BRIDGE_TAG, kind: "req", id, url: good, body: { unpublished_ids: [1], unlisted: false } });

  win.deliver({ source: pageWin, origin: win.location.origin, data: req("t1") });
  await tick();
  assert.equal(timers.length, 1);
  assert.equal(timers[0].ms, 60000);                                               // đúng 60 giây
  assert.equal(signalSeen.aborted, false);
  assert.deepEqual(win.out, []);                                                   // chưa trả lời: fetch còn treo
  timers[0].f();                                                                   // hết 60 giây
  await tick(); await tick();
  assert.equal(signalSeen.aborted, true);
  assert.deepEqual(plain(win.out.splice(0)), [{ tag: core.BRIDGE_TAG, kind: "res", id: "t1", error: "The operation was aborted" }]);
  assert.deepEqual(cleared, [1]);                                                  // timer đã được clear

  mode = "ok";
  win.deliver({ source: pageWin, origin: win.location.origin, data: req("t2") });
  await tick(); await tick();
  assert.equal(win.out.splice(0)[0].status, 200);
  assert.deepEqual(cleared, [1, 2]);                                               // thành công cũng clear
});

test("publishOutcome: điều kiện inBatch.has(id): entry của id NGOÀI lô không được tính là kết quả của lô (code ngoài khác 0 + chỉ id ngoài lô → lỗi lô)", () => {
  const r = plain(core.publishOutcome(200, { code: 7, message: "retry", data: { result: [{ unpublished_id: 555, code: 0 }] } }, [1]));
  assert.equal(r.ok, false);
  assert.equal(r.reason, "code=7 (retry)");
});
