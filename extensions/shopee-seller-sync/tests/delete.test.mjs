// GĐ14: xoá tất cả bản nháp — thao tác GHI duy nhất của extension. Test các chốt an toàn với Seller Centre GIẢ có trạng thái (POST xoá thật sự bớt
// bản nháp khỏi danh sách), gồm: chia lô, đọc hết nhiều trang, gõ đúng số, shop đổi, lô lỗi dừng ngay, không bao giờ gửi id live, đọc lại sau xoá,
// nút Dừng (giữa lô, đang nghỉ, khi không chạy).
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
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

const LIVE_FROM = 900000;
const draftRow = (id) => ({ id, name: `Bản nháp ${id}`, parent_sku: `D${id}`, cover_image: `c${id}` });
const liveRow = (id) => ({ id, name: `SP live ${id}`, parent_sku: `L${id}` });

/**
 * Seller Centre giả CÓ TRẠNG THÁI. drafts: mảng id (xoá thật sự bớt khi POST thành công, trừ `stubborn`). shopIds: id shop trả lần lượt cho từng lần
 * gọi shop_info (hết thì lặp cái cuối). pageCap: Shopee trả tối đa chừng này SP mỗi trang. behaviour(n, body): ghi đè phản hồi POST thứ n.
 */
const world = ({ drafts = [], live = [], shopIds = [7], pageCap = 48, behaviour = null, stubborn = new Set(), draftPage = null } = {}) => {
  const state = { drafts: [...drafts], live: [...live], gets: [], getUrls: [], posts: [], shopInfoCalls: 0 };
  const fetchJson = async (url) => {
    const u = new URL(url);
    state.gets.push(u.pathname);
    state.getUrls.push(url);
    if (u.pathname === "/api/selleraccount/shop_info/") {
      const id = shopIds[Math.min(state.shopInfoCalls++, shopIds.length - 1)];
      return ok({ shop_id: id, name: "ngxuanmui" });
    }
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number"));
      const size = Math.min(Number(u.searchParams.get("page_size")), pageCap);
      let rows = state.drafts.slice((n - 1) * size, n * size).map(draftRow);
      if (draftPage) rows = draftPage(n, rows, state);
      return ok({ products: rows, page_info: { total: state.drafts.length, page_number: n } });
    }
    if (u.pathname.endsWith("/search_product_list")) {
      return ok({ products: state.live.map(liveRow), page_info: { cursor: "", total: state.live.length } });
    }
    throw new Error("URL lạ " + url);
  };
  const postJson = async (url, body) => {
    state.posts.push({ url, body: plain(body) });
    const n = state.posts.length;
    const custom = behaviour?.(n, body, state);
    if (custom) return custom;
    for (const id of body.unpublished_ids) {
      if (stubborn.has(id)) continue;
      const i = state.drafts.indexOf(id);
      if (i >= 0) state.drafts.splice(i, 1);
    }
    return { status: 200, json: { code: 0, message: "succ" } };
  };
  return { state, fetchJson, postJson };
};

const mkDeps = (w, extra = {}) => {
  const waits = [];
  return { waits, deps: { fetchJson: w.fetchJson, postJson: w.postJson, cds: "cds-abc", sleep: async (ms) => { waits.push(ms); }, random: () => 0.99, log: () => {}, ...extra } };
};

const sentIds = (w) => w.state.posts.flatMap((p) => p.body.unpublished_ids);

// ── Hàm thuần ──────────────────────────────────────────────────────────────────────────────────────────────────────────

test("buildDeleteBatches: lô 20, khử trùng, giữ thứ tự; id không phải số nguyên dương thì NÉM (không lặng lẽ bỏ)", () => {
  const b = core.buildDeleteBatches([...range(45), 3, 5]);
  assert.deepEqual(plain(b.map((x) => x.length)), [20, 20, 5]);
  assert.deepEqual(plain(b[0].slice(0, 3)), [1, 2, 3]);
  assert.deepEqual(plain(core.buildDeleteBatches([])), []);
  for (const bad of ["12", 0, -5, 1.5, NaN, null, undefined, {}, Number.MAX_SAFE_INTEGER + 2, true]) {
    assert.throws(() => core.buildDeleteBatches([1, bad]), /id xoá không hợp lệ/, String(bad));
  }
  assert.throws(() => core.buildDeleteBatches("1,2"), /không phải mảng/);
});

test("confirmMatches: chỉ chữ số khớp đúng N (bỏ khoảng trắng hai đầu), N > 0", () => {
  assert.equal(core.confirmMatches("45", 45), true);
  assert.equal(core.confirmMatches(" 45 ", 45), true);
  for (const t of ["44", "46", "", "  ", "45 bản", "4 5", "0x2d", "45.0", "-45", null, undefined, 45]) assert.equal(core.confirmMatches(t, 45), false, String(t));
  assert.equal(core.confirmMatches("0", 0), false);
});

test("makePostJson: chỉ POST tới ĐÚNG API xoá bản nháp của Seller Centre (cùng origin), kèm header trang; URL khác bị chặn", async () => {
  const calls = [];
  const post = core.makePostJson(async (url, init) => { calls.push({ url, init }); return { status: 200, json: async () => ({ code: 0 }) }; },
    () => ({ "sc-fe-session": "abc" }));
  const good = "https://banhang.shopee.vn/api/tool/mass_product/delete_product/?SPC_CDS=x&SPC_CDS_VER=2";
  const r = await post(good, { unpublished_ids: [1] });
  assert.deepEqual(plain(r), { status: 200, json: { code: 0 } });
  assert.equal(calls[0].init.method, "POST");
  assert.equal(calls[0].init.credentials, "include");
  assert.equal(calls[0].init.headers["content-type"], "application/json;charset=UTF-8");
  assert.equal(calls[0].init.headers["caller-source"], "local_pc");
  assert.equal(calls[0].init.headers["sc-fe-session"], "abc");
  assert.equal(calls[0].init.body, '{"unpublished_ids":[1]}');
  for (const bad of [
    "https://evil.example.com/api/tool/mass_product/delete_product/", "http://banhang.shopee.vn/api/tool/mass_product/delete_product/",
    "https://banhang.shopee.vn/api/v3/mpsku/list/v2/get_draft_product_list", "https://banhang.shopee.vn.evil.com/api/tool/mass_product/delete_product/",
    "https://banhang.shopee.vn/api/tool/mass_product/delete_product/../x", "không phải url",
  ]) {
    await assert.rejects(() => post(bad, { unpublished_ids: [1] }), Error, bad);
  }
  assert.equal(calls.length, 1);                                       // các URL xấu không gọi fetch
  const empty = core.makePostJson(async () => ({ status: 200, json: async () => { throw new Error("rỗng"); } }));
  assert.equal((await empty(good, {})).json, null);                    // body không phải JSON → json null
});

test("deleteOutcome: thành công CHỈ khi HTTP 200 VÀ (code === 0 hoặc error === 0); `{}` / `{message:'success'}` là chưa xác nhận → lỗi; danh sách lỗi theo id được ghi lại", () => {
  const o = (status, json) => plain(core.deleteOutcome(status, json));
  assert.equal(o(200, { code: 0, message: "succ" }).ok, true);
  assert.equal(o(200, { error: 0 }).ok, true);
  assert.equal(o(200, { code: 0, error: null, data: { failed_ids: [] } }).ok, true);
  for (const unconfirmed of [{}, { message: "success" }, { message: "ok" }, { data: {} }, { code: null }, { code: "", error: "" }]) {
    const r = o(200, unconfirmed);
    assert.equal(r.ok, false, JSON.stringify(unconfirmed));
    assert.match(r.reason, /chưa xác nhận: response không có code === 0 hoặc error === 0/);
  }
  assert.equal(o(200, { code: 0, error: 5 }).ok, false);              // một khoá khác 0 là lỗi dù khoá kia = 0
  assert.equal(o(200, { code: 5, error: 0 }).ok, false);
  assert.equal(o(200, { code: 403, message: "forbidden" }).ok, false);
  assert.equal(o(200, { code: "0" }).ok, false);                       // chỉ số 0 mới là thành công
  assert.equal(o(200, { error: 90309999 }).ok, false);
  assert.equal(o(200, { message: "Không có quyền" }).ok, false);
  assert.equal(o(500, { code: 0 }).ok, false);
  assert.equal(o(200, null).ok, false);
  assert.equal(o(200, "ok").ok, false);
  const perId = o(200, { code: 0, data: { failed_ids: [{ id: 11, reason: "x" }, 12] } });
  assert.equal(perId.ok, false);
  assert.deepEqual(perId.failedIds, [11, 12]);
});

// ── Bước 1: đọc hết bản nháp ───────────────────────────────────────────────────────────────────────────────────────────

test("prepare: shop_info rồi đọc HẾT các trang bản nháp (130 SP, 48/trang = 3 trang) và cả danh sách live; hiện tên shop, shop_id, số lượng, 5 tên đầu", async () => {
  const w = world({ drafts: range(130, 1000), live: range(20, LIVE_FROM) });
  const { deps } = mkDeps(w);
  const r = await core.prepareDeleteDrafts(deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(r.empty, false);
  assert.equal(r.plan.items.length, 130);
  assert.equal(r.plan.shopId, 7);
  assert.equal(r.plan.shopName, "ngxuanmui");
  assert.deepEqual(plain(r.plan.preview), range(5, 1000).map((i) => `Bản nháp ${i}`));
  assert.equal(w.state.gets.filter((p) => p.endsWith("/get_draft_product_list")).length, 3);
  assert.equal(w.state.gets.filter((p) => p.endsWith("/search_product_list")).length, 1);   // đọc live để loại bản nháp trùng id live
  assert.match(r.plan.planId, /^p\d+-/);
  assert.deepEqual(plain(r.plan.excludedLive), []);
  assert.equal(w.state.posts.length, 0);                                                      // chưa xoá gì
});

test("prepare: N = 0 → empty, không có gì để xoá; deleteDrafts với kế hoạch rỗng không gửi gì", async () => {
  const w = world({ drafts: [] });
  const { deps } = mkDeps(w);
  const r = await core.prepareDeleteDrafts(deps);
  assert.equal(r.ok, true);
  assert.equal(r.empty, true);
  const d = await core.deleteDrafts(deps, r.plan, "0");
  assert.equal(d.ok, false);
  assert.match(d.error, /không có bản nháp nào để xoá/);
  assert.equal(w.state.posts.length, 0);
});

test("prepare: đọc thiếu (trang 2 lặp id) → không có kế hoạch, KHÔNG xoá được gì, báo lỗi (đã thử lại cả lượt một lần)", async () => {
  const drafts = range(130, 1000);
  // Trang 2 luôn trả lại 48 SP của trang 1 → thiếu SP khác nhau so với total.
  const w = world({ drafts, draftPage: (n, rows, st) => (n === 2 ? st.drafts.slice(0, 48).map(draftRow) : rows) });
  const { deps } = mkDeps(w);
  const r = await core.prepareDeleteDrafts(deps);
  assert.equal(r.ok, false);
  assert.match(r.error, /chỉ đọc được \d+\/130 SP khác nhau/);
  assert.equal(r.plan, undefined);
  assert.equal(w.state.posts.length, 0);
  assert.equal(w.state.gets.filter((p) => p.endsWith("/get_draft_product_list")).length, 6);   // 3 trang × 2 lượt
  // Không có kế hoạch thì deleteDrafts cũng từ chối.
  const d = await core.deleteDrafts(deps, undefined, "130");
  assert.equal(d.ok, false);
  assert.equal(w.state.posts.length, 0);
});

test("prepare: dòng mất id (Shopee đổi tên trường id) → không có kế hoạch", async () => {
  const w = world({ drafts: range(20, 1000), draftPage: (n, rows) => rows.map((r) => ({ itemid: r.id, name: r.name, parent_sku: r.parent_sku })) });
  const r = await core.prepareDeleteDrafts(mkDeps(w).deps);
  assert.equal(r.ok, false);
  assert.match(r.error, /không đọc được id SP/);
});

// ── Bước 2: xoá ────────────────────────────────────────────────────────────────────────────────────────────────────────

test("xoá 45 bản nháp thành 3 lô 20/20/5, nghỉ 1–2 giây giữa các lô, đọc lại xác nhận: đã xoá 45, còn 0", async () => {
  const w = world({ drafts: range(45, 1000), live: range(10, LIVE_FROM) });
  const { deps, waits } = mkDeps(w);
  const progress = [];
  const lines = [];
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts({ ...deps, progress: (p) => progress.push(p.text), log: (l) => lines.push(l) }, plan, "45");

  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(w.state.posts.map((p) => p.body.unpublished_ids.length)), [20, 20, 5]);
  assert.ok(w.state.posts.every((p) => p.url.startsWith("https://banhang.shopee.vn/api/tool/mass_product/delete_product/?SPC_CDS=cds-abc&SPC_CDS_VER=2")));
  assert.deepEqual(plain([r.sentBatches, r.sentIds, r.totalBatches, r.deleted, r.requested, r.remainingTotal, r.remainingIds]), [3, 45, 3, 45, 45, 0, []]);
  assert.equal(r.sentAny, true);
  assert.equal(r.stopped, false);
  assert.deepEqual(waits.slice(0, 2), [1990, 1990]);                        // giữa lô 1→2 và 2→3, trong [1000, 2000]
  assert.ok(waits.every((ms) => ms >= 1000 && ms <= 2000));
  assert.ok(progress.some((t) => t.includes("lô 1/3")) && progress.some((t) => t.includes("lô 3/3")));
  assert.ok(progress.every((t) => !t.startsWith("Đang xoá") || t.includes("Đừng đóng hay F5")));
  assert.ok(lines.some((l) => l.startsWith("delete_product lô 1 response (HTTP 200): ")));   // log response lô đầu
  assert.equal(lines.filter((l) => l.startsWith("delete_product lô")).length, 1);
});

test("130 bản nháp, Shopee trả 48/trang (3 trang): đọc đủ 130 id, xoá thành 7 lô (6×20 + 10); chỉ đúng 130 id bản nháp được gửi", async () => {
  const drafts = range(130, 1000);
  const w = world({ drafts, live: range(30, LIVE_FROM) });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  assert.equal(plan.items.length, 130);
  const r = await core.deleteDrafts(deps, plan, "130");
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(w.state.posts.map((p) => p.body.unpublished_ids.length)), [20, 20, 20, 20, 20, 20, 10]);
  assert.deepEqual(plain(sentIds(w).sort((a, b) => a - b)), drafts);
  // Trong lúc xoá không lật trang nữa: GET bản nháp chỉ ở bước đọc (3 trang), đọc lại ngay trước khi xoá (3 trang) và đọc lại xác nhận (1 trang) — không giữa các lô.
  assert.equal(w.state.gets.filter((p) => p.endsWith("/get_draft_product_list")).length, 3 + 3 + 1);
});

test("đọc lại sau xoá cũng phải duyệt HẾT các trang: 130 bản nháp, Shopee không xoá 60 id cuối → đọc lại thấy đủ 60 (cả trang 2) và liệt kê", async () => {
  const drafts = range(130, 1000);
  const stubborn = new Set(range(60, 1070));                                 // id 1070..1129 còn lại sau xoá → 2 trang (48 + 12)
  const w = world({ drafts, stubborn });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts(deps, plan, "130");

  assert.equal(r.ok, false);
  assert.equal(r.remainingIds.length, 60);
  assert.deepEqual(plain(r.remainingIds), range(60, 1070));
  assert.equal(r.deleted, 70);
  assert.equal(r.remainingTotal, 60);
  assert.match(r.error, /đọc lại còn 60 id: 1070, 1071/);
  const draftGets = w.state.getUrls.filter((u) => u.includes("get_draft_product_list")).map((u) => Number(new URL(u).searchParams.get("page_number")));
  assert.deepEqual(draftGets.slice(-2), [1, 2]);                             // lần đọc lại xác nhận: trang 1 + trang 2 (còn 60 SP)
});

test("đọc lại sau xoá thấy còn vài id → báo đúng id còn, số đã mất thật và số còn lại", async () => {
  const w = world({ drafts: range(25, 1000), stubborn: new Set([1003, 1024]) });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts(deps, plan, "25");
  assert.equal(r.ok, false);
  assert.deepEqual(plain([r.deleted, r.remainingTotal, r.remainingIds]), [23, 2, [1003, 1024]]);
  assert.match(r.error, /đọc lại còn 2 id: 1003, 1024/);
  assert.equal(r.sentAny, true);
});

test("gõ sai số → không xoá gì (không gọi cả shop_info lần hai, không POST); kế hoạch còn nguyên để gõ lại", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const calls0 = w.state.shopInfoCalls;
  for (const typed of ["44", "46", "", "abc", "45 bản nháp", undefined]) {
    const r = await core.deleteDrafts(deps, plan, typed);
    assert.equal(r.ok, false, String(typed));
    assert.equal(r.typedMismatch, true, String(typed));
    assert.equal(r.sentAny, false);
    assert.match(r.error, /không khớp số bản nháp \(45\) của shop ngxuanmui \(shop_id 7\) — không xoá gì/);
  }
  assert.equal(w.state.posts.length, 0);
  assert.equal(w.state.shopInfoCalls, calls0);
  const good = await core.deleteDrafts(deps, plan, "45");
  assert.equal(good.ok, true, good.error);
});

test("shop đổi trước khi xoá (shop_info ngay trước khi xoá khác lúc đọc) → huỷ, không gửi gì", async () => {
  const w = world({ drafts: range(45, 1000), shopIds: [7, 999] });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  assert.equal(plan.shopId, 7);
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.equal(r.ok, false);
  assert.equal(r.sentAny, false);
  assert.match(r.error, /shop đã đổi \(lúc đọc 7, bây giờ 999\) — huỷ, không xoá gì/);
  assert.equal(w.state.posts.length, 0);
  assert.equal(w.state.drafts.length, 45);
});

test("lô 2 lỗi (code !== 0) → dừng ngay, KHÔNG gửi lô 3; báo đã gửi bao nhiêu lô / id", async () => {
  const w = world({
    drafts: range(45, 1000),
    behaviour: (n) => (n === 2 ? { status: 200, json: { code: 5, message: "busy" } } : null),
  });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.equal(r.ok, false);
  assert.equal(w.state.posts.length, 2);                                     // lô 3 không được gửi
  assert.deepEqual(plain([r.sentBatches, r.sentIds, r.sentAny, r.postsIssued]), [1, 20, true, 2]);
  // Báo số đã mất THẬT lấy từ lần đọc lại (lô 2 lỗi nên không xoá gì thêm): 20 đã mất, 25 còn.
  assert.match(r.error, /Dừng do lỗi lô 2\/3 \(code=5 \(busy\)\): thực tế đã mất 20, còn 25 bản nháp/);
  assert.match(r.error, /id đã gửi xoá mà còn: 1020, 1021/);                // id của lô lỗi vẫn còn
  assert.deepEqual(plain([r.deleted, r.remainingTotal]), [20, 25]);
  assert.equal(w.state.drafts.length, 25);
});

test("response lỗi các kiểu đều dừng: HTTP 500, error khác 0, message lỗi, body không phải JSON, lỗi mạng, danh sách lỗi theo id", async () => {
  const cases = {
    "HTTP 500": () => ({ status: 500, json: { code: 0 } }),
    "error != 0": () => ({ status: 200, json: { error: 7 } }),
    "message lỗi": () => ({ status: 200, json: { message: "Không có quyền" } }),
    "không phải JSON": () => ({ status: 200, json: null }),
    "lỗi theo id": () => ({ status: 200, json: { code: 0, data: { failed_ids: [1001] } } }),
  };
  for (const [name, mk] of Object.entries(cases)) {
    const w = world({ drafts: range(45, 1000), behaviour: (n) => (n === 1 ? mk() : null) });
    const { deps } = mkDeps(w);
    const plan = (await core.prepareDeleteDrafts(deps)).plan;
    const r = await core.deleteDrafts(deps, plan, "45");
    assert.equal(r.ok, false, name);
    assert.equal(w.state.posts.length, 1, name);
    assert.equal(r.sentBatches, 0, name);
    // POST đã đi (dù lỗi — Shopee có thể đã xoá rồi) ⇒ sentAny, và LUÔN đọc lại: số mất thật lấy từ lần đọc lại (fake KHÔNG xoá gì khi lỗi → mất 0... trừ
    // khi behaviour tự xoá), không phải số lô đã gửi.
    assert.equal(r.sentAny, true, name);
    assert.equal(r.remainingTotal, 45, name);
    assert.match(r.error, /Dừng do lỗi lô 1\/3 .*thực tế đã mất 0, còn 45 bản nháp/, name);
  }
  const w = world({ drafts: range(45, 1000) });
  const failing = { ...w, postJson: async () => { throw new Error("Failed to fetch"); } };
  const { deps } = mkDeps(failing);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.equal(r.ok, false);
  assert.match(r.error, /lỗi mạng: Failed to fetch/);
  assert.equal(r.sentAny, true);                                              // POST đã đi (lỗi mạng) → vẫn đọc lại
  assert.match(r.error, /thực tế đã mất 0, còn 45 bản nháp/);
  const perId = world({ drafts: range(45, 1000), behaviour: (n) => (n === 1 ? { status: 200, json: { code: 0, data: { failed_ids: [{ id: 1001 }] } } } : null) });
  const d2 = mkDeps(perId).deps;
  const rr = await core.deleteDrafts(d2, (await core.prepareDeleteDrafts(d2)).plan, "45");
  assert.deepEqual(plain(rr.failedIds), [1001]);                              // ghi lại id lỗi
});

test("response `{}` (không có code / error) = chưa xác nhận → dừng sau lô đó, nhưng VẪN đọc lại: Shopee thực ra đã xoá lô 1 → báo 'thực tế đã mất 20, còn 5'", async () => {
  const w = world({ drafts: range(25, 1000) });
  const w2 = { ...w, postJson: async (url, body) => { await w.postJson(url, body); return { status: 200, json: {} }; } };   // xoá thật nhưng response không xác nhận
  const { deps } = mkDeps(w2);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts(deps, plan, "25");
  assert.equal(r.ok, false);
  assert.equal(w.state.posts.length, 1);                                       // lô 2 không được gửi
  assert.match(r.error, /Dừng do lỗi lô 1\/2 \(chưa xác nhận: response không có code === 0 hoặc error === 0/);
  assert.match(r.error, /thực tế đã mất 20, còn 5 bản nháp/);                   // số mất thật từ lần đọc lại, không phải số lô "thành công" (0)
  assert.deepEqual(plain([r.sentBatches, r.deleted, r.remainingTotal, r.sentAny]), [0, 20, 5, true]);
});

test("lô lỗi mà đọc lại cũng lỗi → báo rõ đã gửi bao nhiêu POST nhưng không xác nhận được (vẫn sentAny để đồng bộ lại)", async () => {
  const w = world({ drafts: range(45, 1000), behaviour: (n) => (n === 1 ? { status: 200, json: { code: 9 } } : null) });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const broken = { ...deps, fetchJson: async (url) => { if (w.state.posts.length > 0 && url.includes("get_draft_product_list")) throw new Error("mất mạng"); return w.fetchJson(url); } };
  const r = await core.deleteDrafts(broken, plan, "45");
  assert.equal(r.ok, false);
  assert.equal(r.sentAny, true);
  assert.match(r.error, /Dừng do lỗi lô 1\/3 \(code=9\) — đã gửi 1 POST nhưng KHÔNG đọc lại được danh sách để xác nhận/);
});

test("dừng mà đọc lại vẫn còn id đã gửi → trả remainingIds (content in danh sách)", async () => {
  const w = world({ drafts: range(130, 1000), stubborn: new Set([1003, 1004]) });
  const session = core.createDeleteSession();
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const post = async (url, body) => { const r = await w.postJson(url, body); if (w.state.posts.length === 1) session.stop(); return r; };
  const r = await session.run({ ...deps, postJson: post }, plan, "130");
  assert.equal(r.stopped, true);
  assert.deepEqual(plain([r.remainingIds, r.deleted, r.remainingTotal]), [[1003, 1004], 18, 112]);
  assert.equal(r.ok, false);
  assert.match(r.error, /còn 2 id: 1003, 1004/);
});

test("idList: 10 id đầu + 'và N id khác'", () => {
  assert.equal(core.idList([1, 2, 3]), "1, 2, 3");
  assert.equal(core.idList(range(12)), "1, 2, 3, 4, 5, 6, 7, 8, 9, 10 và 2 id khác");
});

test("KHÔNG BAO GIỜ gửi id SP live: shop có 40 SP live + 45 bản nháp → mọi id gửi đều là bản nháp; live chỉ được đọc để loại trừ", async () => {
  const live = range(40, LIVE_FROM);
  const w = world({ drafts: range(45, 1000), live });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.equal(r.ok, true, r.error);
  const liveSet = new Set(live);
  assert.equal(sentIds(w).some((id) => liveSet.has(id)), false);
  assert.ok(sentIds(w).every((id) => id >= 1000 && id < 1045));
  // Đọc live CHỈ để loại id live khỏi kế hoạch (prepare + đọc lại ngay trước khi xoá), không bao giờ để gửi.
  assert.equal(w.state.gets.filter((p) => p.endsWith("/search_product_list")).length, 2);
  // Kế hoạch bị tráo thêm id live (hoặc id sai kiểu) thì buildDeleteBatches ném / chỉ gửi đúng id trong kế hoạch bản nháp.
  const forged = { ...plan, items: [...plan.items, { id: "900001", name: "x" }] };
  const bad = await core.deleteDrafts(deps, forged, "46");
  assert.equal(bad.ok, false);
  assert.match(bad.error, /id xoá không hợp lệ/);
  assert.equal(w.state.posts.length, 3);                                      // không gửi thêm gì
});

// ── Nút "Dừng xoá" ─────────────────────────────────────────────────────────────────────────────────────────────────────

test("dừng ngay SAU khi lô 2 gửi xong (7 lô) → chỉ 2 lô; vẫn đọc lại xác nhận; báo 'đã xoá 40, còn 90'", async () => {
  const w = world({ drafts: range(130, 1000) });
  const session = core.createDeleteSession();
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const w2 = { ...w, postJson: async (url, body) => { const r = await w.postJson(url, body); if (w.state.posts.length === 2) session.stop(); return r; } };
  const gets0 = w.state.gets.length;
  const r = await session.run({ ...deps, postJson: w2.postJson }, plan, "130");

  assert.equal(w.state.posts.length, 2);
  assert.deepEqual(plain([r.ok, r.stopped, r.sentBatches, r.sentIds, r.totalBatches, r.deleted, r.remainingTotal, r.sentAny]), [true, true, 2, 40, 7, 40, 90, true]);
  assert.ok(w.state.gets.slice(gets0).some((p) => p.endsWith("/get_draft_product_list")));   // đã đọc lại để xác nhận
  assert.equal(session.running, false);
  assert.equal(session.progress, null);
});

test("dừng khi lô 3 đang gửi dở → lô 3 vẫn chạy xong (không cắt ngang request), từ lô 4 không gửi gì", async () => {
  const w = world({ drafts: range(130, 1000) });
  const session = core.createDeleteSession();
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const mid = async (url, body) => {
    if (w.state.posts.length === 2) session.stop();                           // bấm Dừng lúc lô 3 đang được gửi
    return w.postJson(url, body);
  };
  const r = await session.run({ ...deps, postJson: mid }, plan, "130");
  assert.equal(w.state.posts.length, 3);
  assert.deepEqual(plain([r.stopped, r.sentBatches, r.deleted, r.remainingTotal]), [true, 3, 60, 70]);
});

test("dừng ĐÚNG LÚC đang nghỉ giữa hai lô → thoát nghỉ ngay (nghỉ không bao giờ kết thúc cũng không treo), không gửi thêm lô nào", async () => {
  const w = world({ drafts: range(130, 1000) });
  const session = core.createDeleteSession();
  let armed = false;                                                            // chỉ tính các lần nghỉ SAU lô đầu (bước đọc / đọc lại cũng nghỉ giữa các trang)
  let blocked = 0;
  const sleep = (ms) => {
    if (armed && blocked++ === 0) {                                                      // lần nghỉ ĐẦU (giữa lô 1 và 2): không bao giờ tự kết thúc
      setTimeout(() => session.stop(), 0);
      return new Promise(() => {});
    }
    return Promise.resolve();                                                   // nghỉ trước bước đọc lại: bình thường
  };
  const { deps } = mkDeps(w, { sleep, postJson: async (url, body) => { armed = true; return w.postJson(url, body); } });
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await Promise.race([
    session.run(deps, plan, "130"),
    new Promise((_, rej) => setTimeout(() => rej(new Error("TREO: Dừng không đánh thức được lần nghỉ")), 2000)),
  ]);
  assert.equal(w.state.posts.length, 1);
  assert.deepEqual(plain([r.stopped, r.sentBatches, r.deleted, r.remainingTotal]), [true, 1, 20, 110]);
});

test("dừng TRƯỚC khi lô đầu kịp gửi (bấm lúc đang kiểm shop_info) → không gửi lô nào, vẫn đọc lại; không xoá gì", async () => {
  const w = world({ drafts: range(45, 1000) });
  const session = core.createDeleteSession();
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  let shopCalls = 0;
  const fetchJson = async (url) => {
    if (new URL(url).pathname === "/api/selleraccount/shop_info/" && ++shopCalls === 1) session.stop();   // lần gọi shop_info ngay trước khi xoá
    return w.fetchJson(url);
  };
  const r = await session.run({ ...deps, fetchJson }, plan, "45");
  assert.equal(w.state.posts.length, 0);
  assert.deepEqual(plain([r.ok, r.stopped, r.sentBatches, r.sentAny, r.deleted, r.remainingTotal]), [true, true, 0, false, 0, 45]);
});

test("bấm Dừng khi không có lượt xoá nào chạy → không làm gì (trả false), lượt xoá sau đó chạy bình thường", async () => {
  const w = world({ drafts: range(45, 1000) });
  const session = core.createDeleteSession();
  assert.equal(session.running, false);
  assert.equal(session.stop(), false);
  assert.equal(session.stop(), false);
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await session.run(deps, plan, "45");
  assert.equal(r.ok, true, r.error);
  assert.equal(r.stopped, false);                                             // Dừng bấm lúc rảnh không "nhớ" sang lượt sau
  assert.equal(w.state.posts.length, 3);
  assert.equal(session.stop(), false);                                        // xong rồi bấm Dừng: vẫn không làm gì
});

test("một phiên chỉ chạy một lượt xoá một lúc; tiến độ 'lô x/y' đọc được từ ngoài (popup mở lại) khi đang chạy", async () => {
  const w = world({ drafts: range(45, 1000) });
  const session = core.createDeleteSession();
  let release;
  const gate = new Promise((r) => { release = r; });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const slowPost = async (url, body) => { await gate; return w.postJson(url, body); };
  const first = session.run({ ...deps, postJson: slowPost }, plan, "45");
  await new Promise((r) => setTimeout(r, 10));
  assert.equal(session.running, true);
  assert.match(session.progress.text, /lô 1\/3/);
  assert.match(session.progress.text, /Đừng đóng hay F5/);
  const second = await session.run(deps, plan, "45");
  assert.equal(second.ok, false);
  assert.match(second.error, /đang có lượt xoá chạy/);
  assert.equal(session.stop(), true);
  assert.equal(session.stopping, true);
  release();
  const r = await first;
  assert.equal(r.stopped, true);
  assert.equal(w.state.posts.length, 1);
});

// ── Vòng sửa sau phản biện: live, planId, id chặt, shop mỗi lô, catch ngoài ─────────────────────────────────────────────────

test("prepare loại bản nháp có id TRÙNG SP đang hoạt động khỏi kế hoạch và báo ra (N giảm, excludedLive)", async () => {
  const w = world({ drafts: range(45, 1000), live: [1003, 1010, 900000] });
  const lines = [];
  const { deps } = mkDeps(w, { log: (l) => lines.push(l) });
  const r = await core.prepareDeleteDrafts(deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(r.plan.items.length, 43);
  assert.deepEqual(plain(r.plan.excludedLive), [1003, 1010]);
  assert.ok(lines.some((l) => l.includes("loại 2 id trùng live") && l.includes("kế hoạch 43")));
  const d = await core.deleteDrafts(deps, r.plan, "43");
  assert.equal(d.ok, true, d.error);
  assert.equal(sentIds(w).includes(1003) || sentIds(w).includes(1010), false);          // id có ở cả live lẫn nháp: không gửi
  assert.equal(w.state.drafts.length, 2);                                                  // hai bản nháp trùng live còn nguyên
});

test("bản nháp được 'Hiển thị' (lên live) giữa lúc prepare và confirm → không gửi; báo kế hoạch 45 → chỉ gửi 44", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  assert.equal(plan.items.length, 45);
  // Giữa chừng user bấm Hiển thị id 1005: rời bản nháp, lên live. Id 1006 cũng vừa lên live NHƯNG vẫn còn lọt trong danh sách bản nháp (trễ đồng bộ phía Shopee).
  w.state.drafts.splice(w.state.drafts.indexOf(1005), 1);
  w.state.live.push(1005, 1006);
  const lines = [];
  const r = await core.deleteDrafts({ ...deps, log: (l) => lines.push(l) }, plan, "45");
  assert.equal(r.ok, true, r.error);
  assert.equal(sentIds(w).includes(1005), false);
  assert.equal(sentIds(w).includes(1006), false);
  assert.equal(sentIds(w).length, 43);
  assert.deepEqual(plain(r.shrunk), { planned: 45, toSend: 43, notInDrafts: 1, nowLive: 2 });
  assert.ok(lines.some((l) => l.includes("kế hoạch 45 → chỉ gửi 43")));
  assert.equal(w.state.drafts.length, 1);                                                  // còn đúng bản nháp 1006 (không bị xoá)
});

test("đọc lại ngay trước khi xoá: bản nháp đã bị xoá tay giữa chừng (không lên live) → không còn trong bản nháp mới thì KHÔNG gửi id đó", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  for (const id of [1002, 1020]) w.state.drafts.splice(w.state.drafts.indexOf(id), 1);   // user xoá tay trên Shopee, id không lên live
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.equal(r.ok, true, r.error);
  assert.equal(sentIds(w).includes(1002) || sentIds(w).includes(1020), false);
  assert.equal(sentIds(w).length, 43);
  assert.deepEqual(plain(r.shrunk), { planned: 45, toSend: 43, notInDrafts: 2, nowLive: 0 });
});

test("đọc lại ngay trước khi xoá: toàn bộ kế hoạch đã biến mất khỏi bản nháp → không gửi gì, ok, báo requested 0", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  w.state.live.push(...w.state.drafts);
  w.state.drafts.length = 0;
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.deepEqual(plain([r.ok, r.requested, r.sentAny, r.shrunk.toSend]), [true, 0, false, 0]);
  assert.equal(w.state.posts.length, 0);
});

test("id bản nháp CHỈ lấy từ khoá `id`: dòng có id và product_id / item_id khác nhau → gửi `id`; dòng chỉ có product_id là KHÔNG đọc được, không bị xoá", async () => {
  const mixed = (n, rows) => rows.map((r) => ({ id: r.id, product_id: r.id + 5000, item_id: r.id + 9000, name: r.name }));
  const w = world({ drafts: range(30, 1000), draftPage: mixed });
  const { deps } = mkDeps(w);
  const r = await core.prepareDeleteDrafts(deps);
  assert.deepEqual(plain(r.plan.items.map((i) => i.id)), range(30, 1000));
  const d = await core.deleteDrafts(deps, r.plan, "30");
  assert.equal(d.ok, true, d.error);
  assert.ok(sentIds(w).every((id) => id >= 1000 && id < 1030));                           // không có product_id (6000+) hay item_id (10000+)

  // 3/30 dòng chỉ có product_id (mất khoá id): không đọc được id → không thể chắc đã đọc đủ → KHÔNG có kế hoạch; chắc chắn không gửi id lạ.
  const w2 = world({ drafts: range(30, 1000), draftPage: (n, rows) => rows.map((r) => (r.id < 1003 ? { product_id: r.id, name: r.name } : { id: r.id, name: r.name })) });
  const r2 = await core.prepareDeleteDrafts(mkDeps(w2).deps);
  assert.equal(r2.ok, false);
  assert.match(r2.error, /chỉ đọc được 27\/30 SP khác nhau/);
  assert.equal(w2.state.posts.length, 0);

  // Mọi dòng chỉ có product_id → không có kế hoạch (đọc "rộng tay" sẽ lọt, đọc chặt thì không).
  const w3 = world({ drafts: range(30, 1000), draftPage: (n, rows) => rows.map((r) => ({ product_id: r.id, name: r.name })) });
  const r3 = await core.prepareDeleteDrafts(mkDeps(w3).deps);
  assert.equal(r3.ok, false);
  assert.match(r3.error, /không đọc được id SP/);
});

test("kiểm shop khi đọc lại xác nhận: shop đổi giữa lúc đọc lại → báo không xác nhận được, không đồng bộ (skipSync)", async () => {
  const w = world({ drafts: range(45, 1000), shopIds: [7, 7, 7, 7, 7, 999] });          // prepare, đọc lại, 3 lần kiểm trước lô, đọc lại xác nhận
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.equal(r.ok, false);
  assert.equal(w.state.posts.length, 3);
  assert.match(r.error, /khi đọc lại shop là 999 \(khác 7\)/);
  assert.deepEqual(plain([r.sentAny, r.skipSync, r.shopChanged]), [true, true, true]);
});

test("shop đổi GIỮA LƯỢT (shop_info trước mỗi lô): dừng ngay, không gửi lô nữa, không đồng bộ (skipSync), báo rõ", async () => {
  const w = world({ drafts: range(45, 1000), shopIds: [7, 7, 7, 7, 999] });              // prepare, đọc lại, kiểm trước lô 1, trước lô 2, trước lô 3 = 999
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const getsBefore = w.state.gets.length;
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.equal(w.state.posts.length, 2);                                                  // lô 3 không gửi
  assert.deepEqual(plain([r.ok, r.shopChanged, r.skipSync, r.sentAny, r.postsIssued]), [false, true, true, true, 2]);
  assert.match(r.error, /shop đã đổi giữa lượt — dừng \(lúc đọc 7, bây giờ 999\); đã gửi 2 POST cho shop 7/);
  assert.match(r.error, /không đồng bộ shop mới/);
  // Không đọc lại danh sách của shop mới: sau lần đọc lại ngay trước khi xoá (45 SP = 1 trang) chỉ còn các lần shop_info.
  const extra = w.state.gets.slice(getsBefore).filter((p) => p.endsWith("/get_draft_product_list"));
  assert.equal(extra.length, 1);
});

test("lỗi bất ngờ SAU khi đã gửi POST (catch ngoài): vẫn giữ postsIssued / sentAny và vẫn đọc lại để báo số thật", async () => {
  const w = world({ drafts: range(45, 1000) });
  let calls = 0;
  const { deps } = mkDeps(w, { random: () => { if (++calls === 1) throw new Error("boom"); return 0; } });   // nổ ở lần nghỉ giữa lô 1 và lô 2
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.equal(w.state.posts.length, 1);
  assert.equal(r.ok, false);
  assert.deepEqual(plain([r.sentAny, r.postsIssued, r.deleted, r.remainingTotal]), [true, 1, 20, 25]);
  assert.match(r.error, /Dừng do lỗi lô 2\/3 \(lỗi bất ngờ: boom\): thực tế đã mất 20, còn 25 bản nháp/);
});

test("callback tiến độ ném lỗi (giao diện hỏng) không làm hỏng lượt xoá", async () => {
  const w = world({ drafts: range(45, 1000) });
  const { deps } = mkDeps(w, { progress: () => { throw new Error("UI"); } });
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const r = await core.deleteDrafts(deps, plan, "45");
  assert.equal(r.ok, true, r.error);
  assert.equal(r.deleted, 45);
});

test("Dừng bấm ngay sau begin() (trước mọi await): không gửi, không đọc gì thêm, báo dừng", async () => {
  const w = world({ drafts: range(45, 1000) });
  const session = core.createDeleteSession();
  const { deps } = mkDeps(w);
  const plan = (await core.prepareDeleteDrafts(deps)).plan;
  const handle = session.begin();
  assert.equal(session.running, true);
  assert.equal(session.begin(), null);                                                    // phiên đang giữ: không begin lần hai
  assert.equal(session.stop(), true);
  const getsBefore = w.state.gets.length;
  const r = await handle.run(deps, plan, "45");
  assert.deepEqual(plain([r.ok, r.stopped, r.sentAny, r.deleted]), [true, true, false, 0]);
  assert.equal(w.state.posts.length, 0);
  assert.equal(w.state.gets.length, getsBefore);
  assert.equal(session.running, false);
  const h2 = session.begin();                                                             // nhả phiên → begin lại được; release() nhả khi không chạy
  assert.notEqual(h2, null);
  h2.release();
  assert.equal(session.running, false);
});


test("xoá bản nháp: lô POST bị 429 / 403 ⇒ lý do lô lỗi nêu [lệnh: path của API xoá bản nháp] (chỉ path); lỗi khác thì không", async () => {
  for (const status of [429, 403, 500]) {
    const w = world({ drafts: range(45, 1000) });
    let n = 0;
    const post = async (url, body) => (++n === 2 ? { status, json: {} } : w.postJson(url, body));
    const { deps } = mkDeps({ ...w, postJson: post });
    const plan = (await core.prepareDeleteDrafts(deps)).plan;
    const r = await core.deleteDrafts(deps, plan, "45");
    assert.equal(r.ok, false, String(status));
    if (status === 500) assert.ok(!r.error.includes("[lệnh:"), r.error);
    else {
      assert.ok(r.error.includes(`[lệnh: ${core.API.deleteDraft}]`), `${status}: ${r.error}`);
      assert.ok(!r.error.includes("SPC_CDS"), r.error);
    }
  }
});
