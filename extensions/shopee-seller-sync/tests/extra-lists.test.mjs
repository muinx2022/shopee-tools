// Shopee Seller Sync — danh sách TUỲ CHỌN "Vi phạm" (banned / deboosted / deleted) + "Chờ duyệt" (reviewing) trong sync-core.js, với Seller Centre GIẢ.
// Luật: đọc thêm sau live + bản nháp; lỗi / 4xx / dạng lạ thì BỎ danh sách (live + nháp vẫn đồng bộ; trạng thái đó KHÔNG vào completeStatuses nên Hub không đánh "không còn");
// 429 vẫn hỏng cả lượt như cũ; SP trùng live + vi phạm thì vi phạm thắng; log chỉ có TÊN khoá, không giá trị.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";
import { buildParts } from "../hub-client.js";

const SRC = readSrc(fileURLToPath(new URL("../sync-core.js", import.meta.url)));
const ctx = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Map, Error, encodeURIComponent, console });
vm.runInContext(SRC, ctx);
const core = ctx.__shopeeSellerSyncCore;
const plain = (v) => JSON.parse(JSON.stringify(v));
const ok = (data) => ({ code: 0, message: "succ", data });
const prod = (id, sku, extra = {}) => ({ id, name: `SP ${id}`, parent_sku: sku, cover_image: `c${id}`, ...extra });

/** live (cursor) + nháp + 4 danh sách tuỳ chọn (page_number). lists = { banned, deboosted, deleted, reviewing } mảng SP; hành vi lỗi qua `fail(u)`. */
const fake = ({ live = [], drafts = [], lists = {}, totals = {}, fail = () => null, rejectSize = null, wrap = (rows) => ({ products: rows }) } = {}) => {
  const calls = [];
  const fetchJson = async (url) => {
    calls.push(url);
    const u = new URL(url);
    const f = fail(u);
    if (f?.throw) throw new Error(f.throw);
    if (f?.json) return f.json;
    const size = Number(u.searchParams.get("page_size"));
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 777, name: "shopx" });
    if (u.pathname.endsWith("/search_product_list")) return ok({ products: live, page_info: { cursor: "", total: live.length } });
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number"));
      return ok({ products: drafts.slice((n - 1) * size, n * size), page_info: { total: drafts.length } });
    }
    const lt = u.searchParams.get("list_type");
    const key = u.pathname.endsWith("/get_banned_product_list") ? lt : u.pathname.endsWith("/search_deboosted_product_list") ? "deboosted" : u.pathname.endsWith("/get_reviewing_product_list") ? "reviewing" : null;
    if (key && key in lists) {
      if (rejectSize && size === rejectSize) return { code: 1000, message: "invalid page_size" };
      const n = Number(u.searchParams.get("page_number"));
      const rows = lists[key].slice((n - 1) * size, n * size);
      const tot = key in totals ? totals[key] : lists[key].length;
      return ok({ ...wrap(rows), page_info: tot === null ? { page_number: n } : { total: tot, page_number: n } });
    }
    throw new Error("HTTP 404");
  };
  return { fetchJson, calls };
};
const deps = (shopee, extra = {}) => ({ fetchJson: shopee.fetchJson, cds: "cds-abc", shopUserId: "1", sleep: async () => {}, random: () => 0.5, log: () => {}, now: () => 1, ...extra });

test("đọc thêm 4 danh sách: trạng thái violation (kèm loại con) + reviewing; completeStatuses có đủ; vi phạm THẮNG live; lý do / loại / hạn / mốc sửa được nhặt", async () => {
  const lists = {
    banned: [prod(10, "B10", { violation_reason: "Hàng cấm", violation_type: "Nội dung", fix_deadline: 1796000000, update_time: 1795000000 }), prod(5, "B5", { reason_text: "trùng live" })],
    deboosted: [prod(11, "B11", { violation_info: { reason: "Ảnh kém chất lượng", deadline: 1796500000 } })],
    deleted: [prod(12, "B12", { reason: "Đã xoá" })],
    reviewing: [prod(13, "B13", { update_time: 1795500000 })],
  };
  const shopee = fake({ live: [prod(5, "B5"), prod(6, "B6")], drafts: [prod(7, "B7")], lists });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  const s = plain(r.snapshot);
  assert.deepEqual(s.completeStatuses, ["live", "draft", "violation", "reviewing"]);
  const by = Object.fromEntries(s.items.map((i) => [i.itemId, i]));
  assert.equal(by[5].status, "violation");                                  // có ở live VÀ banned → vi phạm thắng
  assert.equal(by[5].violationReason, "trùng live");
  assert.equal(by[6].status, "live");
  assert.equal(by[7].status, "draft");
  assert.equal(by[10].violationType, "banned");
  assert.equal(by[10].violationReason, "Hàng cấm");
  assert.equal(by[10].violationKind, "Nội dung");
  assert.equal(by[10].violationDeadline, new Date(1796000000 * 1000).toISOString());
  assert.equal(by[10].modifiedAt, new Date(1795000000 * 1000).toISOString());
  assert.equal(by[11].violationType, "deboosted");
  assert.equal(by[11].violationReason, "Ảnh kém chất lượng");              // khoá con violation_info.reason
  assert.equal(by[11].violationDeadline, new Date(1796500000 * 1000).toISOString());
  assert.equal(by[12].violationType, "deleted");
  assert.equal(by[13].status, "reviewing");
  assert.equal(by[13].violationType, undefined);
  assert.equal(s.stats.violation, 4);
  assert.equal(s.stats.reviewing, 1);
  assert.equal(s.stats.live, 1);
  assert.equal(s.stats.overridden, 1);
  assert.equal(s.items.length, 7);
  // URL đúng: banned list_type=banned, deleted list_type=deleted (cùng get_banned_product_list), deboosted / reviewing endpoint riêng; page_number; có SPC_CDS_VER.
  const q = (needle) => shopee.calls.filter((u) => u.includes(needle));
  assert.ok(q("get_banned_product_list").some((u) => u.includes("list_type=banned") && u.includes("page_number=1")));
  assert.ok(q("get_banned_product_list").some((u) => u.includes("list_type=deleted")));
  assert.ok(q("search_deboosted_product_list").every((u) => u.includes("list_type=deboosted") && u.includes("SPC_CDS_VER=2")));
  assert.ok(q("get_reviewing_product_list").every((u) => u.includes("list_type=reviewing")));
  assert.deepEqual(plain(s.extraLists.map((l) => [l.key, l.ok, l.count])), [["banned", true, 2], ["deboosted", true, 1], ["deleted", true, 1], ["reviewing", true, 1]]);
});

test("log trang đầu: CHỈ tên khoá (data / page_info / dòng SP, kể cả khoá con), không giá trị", async () => {
  const lines = [];
  const shopee = fake({ lists: { banned: [prod(10, "B10", { violation_info: { reason: "BÍ-MẬT-GIÁ-TRỊ", deadline: 1796000000 } })], deboosted: [], deleted: [], reviewing: [] } });
  await core.runSync(deps(shopee, { log: (l) => lines.push(l) }));
  const text = lines.join("\n");
  assert.match(text, /vi phạm \/ đã tạm khoá trang 1: khoá data: .*page_info.*products/);
  assert.match(text, /violation_info\{deadline,reason\}/);
  assert.ok(!text.includes("BÍ-MẬT-GIÁ-TRỊ") && !text.includes("cds-abc"));
});

test("danh sách lỗi (HTTP 4xx / code != 0 / dạng lạ) bị BỎ: live + nháp vẫn thành công, trạng thái của nó KHÔNG vào completeStatuses", async () => {
  const lists = { banned: [prod(10, "B10")], deboosted: [prod(11, "B11")], deleted: [], reviewing: [prod(13, "B13")] };
  // banned: HTTP 404 (Shopee không có API) → violation không đủ → không có trong completeStatuses; reviewing vẫn đủ. (HTTP 403 thì hỏng cả lượt — test riêng bên dưới.)
  const lines = [];
  let shopee = fake({ live: [prod(6, "B6")], lists, fail: (u) => (u.pathname.endsWith("/get_banned_product_list") && u.searchParams.get("list_type") === "banned" ? { throw: "HTTP 404" } : null) });
  let r = await core.runSync(deps(shopee, { log: (l) => lines.push(l) }));
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.snapshot.completeStatuses), ["live", "draft", "reviewing"]);
  assert.deepEqual(plain(r.snapshot.items.map((i) => [i.itemId, i.status])).sort((a, b) => a[0] - b[0]), [[6, "live"], [11, "violation"], [13, "reviewing"]]);
  assert.ok(lines.some((l) => l.includes("CẢNH BÁO: bỏ danh sách vi phạm / đã tạm khoá")));
  assert.equal(r.snapshot.extraLists.find((l) => l.key === "banned").ok, false);
  // reviewing: code != 0 ở mọi cỡ trang → bỏ; violation đủ.
  shopee = fake({ live: [prod(6, "B6")], lists, fail: (u) => (u.pathname.endsWith("/get_reviewing_product_list") ? { json: { code: 5, message: "bad" } } : null) });
  r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.snapshot.completeStatuses), ["live", "draft", "violation"]);
  // dạng lạ: không thấy mảng SP mà total > 0 → bỏ
  shopee = fake({ live: [prod(6, "B6")], lists, fail: (u) => (u.pathname.endsWith("/search_deboosted_product_list") ? { json: ok({ weird: "x", page_info: { total: 3 } }) } : null) });
  r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.snapshot.completeStatuses), ["live", "draft", "reviewing"]);
  // tất cả danh sách 404 (Shopee không có API / đổi tên): đồng bộ như TRƯỚC — chỉ live + nháp.
  shopee = fake({ live: [prod(6, "B6")], lists: {} });
  r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.snapshot.completeStatuses), ["live", "draft"]);
  assert.equal(r.snapshot.items.length, 1);
});

test("đọc thiếu so với total: bỏ danh sách; 429 ở danh sách tuỳ chọn vẫn hỏng cả lượt như luật hiện có", async () => {
  const lists = { banned: [prod(10, "B10")], deboosted: [], deleted: [], reviewing: [] };
  let shopee = fake({ lists, fail: (u) => (u.pathname.endsWith("/get_banned_product_list") && u.searchParams.get("list_type") === "banned" ? { json: ok({ products: [prod(10, "B10")], page_info: { total: 5 } }) } : null) });
  let r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.ok(!r.snapshot.completeStatuses.includes("violation"));
  shopee = fake({ lists, fail: (u) => (u.pathname.endsWith("/get_banned_product_list") ? { throw: core.RATE_LIMIT_MSG } : null) });
  r = await core.runSync(deps(shopee));
  assert.equal(r.ok, false);
  assert.equal(r.error, `lỗi gọi Shopee: ${core.RATE_LIMIT_MSG}`);
});

test("phân trang page_number: cỡ 48 bị từ chối thì 12; lật tới trang ngắn; nhiều trang đủ SP", async () => {
  const many = Array.from({ length: 30 }, (_, i) => prod(100 + i, `S${i}`));
  const shopee = fake({ lists: { banned: many, deboosted: [], deleted: [], reviewing: [] }, rejectSize: 48 });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.items.filter((i) => i.status === "violation").length, 30);
  const calls = shopee.calls.filter((u) => u.includes("get_banned_product_list") && u.includes("list_type=banned"));
  assert.ok(calls[0].includes("page_size=48") && calls[1].includes("page_size=12"));
  assert.ok(calls.some((u) => u.includes("page_number=3")));
});

test("khoá mảng SP lạ (list_data) vẫn dò được; dòng bọc SP trong object con (product) vẫn đọc được id", async () => {
  const lists = { banned: [{ product: prod(10, "B10"), violation_reason: "R1" }], deboosted: [], deleted: [], reviewing: [] };
  const shopee = fake({ lists, wrap: (rows) => ({ list_data: rows }) });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  const it = r.snapshot.items.find((i) => i.itemId === 10);
  assert.equal(it.status, "violation");
  assert.equal(it.parentSku, "B10");
  assert.equal(it.violationReason, "R1");
});

test("extraLists:false tắt hẳn đọc thêm (không gọi API tuỳ chọn nào)", async () => {
  const shopee = fake({ live: [prod(6, "B6")], lists: { banned: [prod(10, "B10")] } });
  const r = await core.runSync(deps(shopee, { extraLists: false }));
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.snapshot.completeStatuses), ["live", "draft"]);
  assert.equal(shopee.calls.filter((u) => /banned|deboosted|reviewing/.test(u)).length, 0);
});

test("hub-client.buildParts mang completeStatuses + trường vi phạm tới phần cuối (extension mới an toàn với Hub cũ: trường lạ bị bỏ qua)", () => {
  const snapshot = { shopId: 1, completeStatuses: ["live", "draft", "violation"], items: [{ itemId: 1, status: "violation", violationType: "banned", violationReason: "x" }] };
  const parts = buildParts(snapshot, "sync1");
  assert.deepEqual(parts.at(-1).completeStatuses, ["live", "draft", "violation"]);
  assert.equal(parts[0].items[0].violationType, "banned");
});

// ── Vòng sửa phản biện (2026-12-11) ──────────────────────────────────────────────────────────────────────────────────────────────────────────────────

const by = (snap) => Object.fromEntries(plain(snap).items.map((i) => [i.itemId, i]));
const full = (id, sku, extra = {}) => prod(id, sku, { price_detail: { price_min: 1000, price_max: 2000 }, stock_detail: { total_seller_stock: 7 }, create_time: 1700000000, ...extra });

test("hình dạng lạ: mảng RỖNG / mảng không phải SP không bị nhận là danh sách rỗng; total > 0 ⇒ danh sách bị bỏ, trạng thái không vào completeStatuses", async () => {
  const lists = { banned: [], deboosted: [], deleted: [], reviewing: [prod(13, "B13")] };
  // banned trả { tabs: [], page_info: { total: 5 } } (mảng rỗng khoá lạ) — KHÔNG được coi là "0 SP, đủ".
  let shopee = fake({ live: [prod(6, "B6")], lists, fail: (u) => (u.pathname.endsWith("/get_banned_product_list") && u.searchParams.get("list_type") === "banned" ? { json: ok({ tabs: [], page_info: { total: 5 } }) } : null) });
  let r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.snapshot.completeStatuses), ["live", "draft", "reviewing"]);
  assert.equal(r.snapshot.extraLists.find((l) => l.key === "banned").ok, false);
  // mảng object không có id (không phải SP) → cũng không nhận
  shopee = fake({ live: [prod(6, "B6")], lists, fail: (u) => (u.pathname.endsWith("/get_banned_product_list") && u.searchParams.get("list_type") === "banned" ? { json: ok({ tabs: [{ a: 1 }, { a: 2 }], page_info: { total: 2 } }) } : null) });
  r = await core.runSync(deps(shopee));
  assert.deepEqual(plain(r.snapshot.completeStatuses), ["live", "draft", "reviewing"]);
  // mảng rỗng + total 0 tường minh: vẫn là danh sách rỗng ĐỦ (shop không có SP vi phạm)
  shopee = fake({ live: [prod(6, "B6")], lists, fail: (u) => (u.pathname.endsWith("/get_banned_product_list") && u.searchParams.get("list_type") === "banned" ? { json: ok({ tabs: [], page_info: { total: 0 } }) } : null) });
  r = await core.runSync(deps(shopee));
  assert.deepEqual(plain(r.snapshot.completeStatuses), ["live", "draft", "violation", "reviewing"]);
});

test("khoá chung chung `count` KHÔNG phải tổng; thiếu tổng số ⇒ vẫn gửi SP nhưng KHÔNG đọc đủ (trạng thái ngoài completeStatuses)", async () => {
  const lists = { banned: [prod(10, "B10"), prod(14, "B14"), prod(15, "B15")], deboosted: [], deleted: [], reviewing: [prod(13, "B13")] };
  // page_info không có total, data có count = 1 (≠ số SP thật): không được dùng làm total.
  const shopee = fake({ live: [prod(6, "B6")], lists, totals: { banned: null }, wrap: (rows) => ({ products: rows, count: 1 }) });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  const b = r.snapshot.extraLists.find((l) => l.key === "banned");
  assert.equal(b.ok, true);
  assert.equal(b.total, null);
  assert.equal(b.complete, false);
  assert.deepEqual(plain(r.snapshot.items.filter((i) => i.status === "violation").map((i) => i.itemId)).sort(), [10, 14, 15]);   // SP vẫn được gửi
  assert.ok(!r.snapshot.completeStatuses.includes("violation"));
  assert.ok(r.snapshot.completeStatuses.includes("reviewing"));
});

test("đọc thiếu so với total: vẫn gửi SP đọc được, không đủ ⇒ ngoài completeStatuses", async () => {
  const lists = { banned: [prod(10, "B10")], deboosted: [], deleted: [], reviewing: [] };
  const shopee = fake({ lists, totals: { banned: 9 } });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.items.filter((i) => i.status === "violation").length, 1);
  assert.ok(!r.snapshot.completeStatuses.includes("violation"));
});

test("lật trang KHÔNG dừng vì đủ total: total khai nhỏ hơn thật (2) mà có 30 SP → đọc hết 30 (tới trang ngắn)", async () => {
  const many = Array.from({ length: 30 }, (_, i) => prod(100 + i, `S${i}`));
  const shopee = fake({ lists: { banned: many, deboosted: [], deleted: [], reviewing: [] }, totals: { banned: 2 }, rejectSize: 48 });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.items.filter((i) => i.status === "violation").length, 30);
  assert.ok(r.snapshot.completeStatuses.includes("violation"));   // 30 id khác nhau ≥ total 2
});

test("Hạn chế hiển thị là CỜ: SP có ở live + deboosted giữ nguyên bản live (tên, giá, tồn, SKU), status live, violationType = deboosted + lý do / hạn; completeStatuses không đổi", async () => {
  const lists = { banned: [], deboosted: [prod(5, "", { violation_info: { reason: "Giá bất thường", deadline: 1796500000 } })], deleted: [], reviewing: [] };
  const only = await core.runSync(deps(fake({ live: [full(5, "B5"), full(6, "B6")], lists: { banned: [], deboosted: [], deleted: [], reviewing: [] } })));
  const shopee = fake({ live: [full(5, "B5"), full(6, "B6")], lists });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  const m = by(r.snapshot);
  assert.equal(m[5].status, "live");
  assert.equal(m[5].violationType, "deboosted");
  assert.equal(m[5].violationReason, "Giá bất thường");
  assert.equal(m[5].violationDeadline, new Date(1796500000 * 1000).toISOString());
  const base = by(only.snapshot)[5];
  for (const k of ["name", "parentSku", "priceMin", "priceMax", "stock", "coverImage", "createdAt", "modifiedAt"]) assert.deepEqual(m[5][k], base[k], k);
  assert.equal(m[5].parentSku, "B5");
  assert.equal(m[6].violationType, undefined);
  assert.equal(r.snapshot.stats.live, 2);
  assert.equal(r.snapshot.stats.violation, 0);
  assert.equal(r.snapshot.stats.deboostedFlag, 1);
  assert.deepEqual(plain(r.snapshot.completeStatuses), ["live", "draft", "violation", "reviewing"]);
  assert.equal(r.snapshot.keepDeboostedFlags, false);
});

test("deboosted chỉ có ở danh sách đó (không ở live) → dự phòng status violation / deboosted; deboosted không đọc đủ / bị bỏ / extraLists:false ⇒ keepDeboostedFlags = true", async () => {
  const lists = { banned: [], deboosted: [prod(11, "B11", { reason: "R" })], deleted: [], reviewing: [] };
  let r = await core.runSync(deps(fake({ live: [full(5, "B5")], lists })));
  assert.equal(by(r.snapshot)[11].status, "violation");
  assert.equal(by(r.snapshot)[11].violationType, "deboosted");
  assert.equal(r.snapshot.keepDeboostedFlags, false);
  // không đọc đủ (thiếu total)
  r = await core.runSync(deps(fake({ live: [full(5, "B5")], lists, totals: { deboosted: null } })));
  assert.equal(r.snapshot.keepDeboostedFlags, true);
  // bị bỏ (404)
  r = await core.runSync(deps(fake({ live: [full(5, "B5")], lists, fail: (u) => (u.pathname.endsWith("/search_deboosted_product_list") ? { throw: "HTTP 404" } : null) })));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.keepDeboostedFlags, true);
  // tắt đọc thêm
  r = await core.runSync(deps(fake({ live: [full(5, "B5")], lists }), { extraLists: false }));
  assert.equal(r.snapshot.keepDeboostedFlags, true);
  // hub-client: chỉ gửi trường khi true
  assert.equal(buildParts({ shopId: 1, completeStatuses: ["live"], items: [], keepDeboostedFlags: true }, "s")[0].keepDeboostedFlags, true);
  assert.ok(!("keepDeboostedFlags" in buildParts({ shopId: 1, completeStatuses: ["live"], items: [], keepDeboostedFlags: false }, "s")[0]));
});

test("trùng id: TRỘN lên bản live / nháp (nền = bản live, ghi đè status + trường vi phạm + giá trị không null), không thay cả bản ghi", async () => {
  const lists = { banned: [prod(5, "", { name: null, violation_reason: "Hàng cấm" })], deboosted: [], deleted: [], reviewing: [prod(7, "")] };
  const baseLive = by((await core.runSync(deps(fake({ live: [full(5, "B5")], drafts: [full(7, "B7")], lists: { banned: [], deboosted: [], deleted: [], reviewing: [] } })))).snapshot);
  const r = await core.runSync(deps(fake({ live: [full(5, "B5")], drafts: [full(7, "B7")], lists })));
  assert.equal(r.ok, true, r.error);
  const m = by(r.snapshot);
  assert.equal(m[5].status, "violation");
  assert.equal(m[5].violationType, "banned");
  assert.equal(m[5].violationReason, "Hàng cấm");
  for (const k of ["name", "parentSku", "priceMin", "priceMax", "stock", "coverImage", "createdAt"]) assert.deepEqual(m[5][k], baseLive[5][k], `5.${k}`);
  assert.equal(m[7].status, "reviewing");
  for (const k of ["name", "parentSku", "priceMin", "stock", "createdAt"]) assert.deepEqual(m[7][k], baseLive[7][k], `7.${k}`);
  assert.equal(m[7].violationType, undefined);
  assert.equal(r.snapshot.items.length, 2);
  assert.equal(r.snapshot.stats.overridden, 2);
});

test("HTTP 403 ở danh sách tuỳ chọn: hỏng cả lượt (như live), dừng đọc các danh sách còn lại; 404 vẫn chỉ bỏ danh sách", async () => {
  const lists = { banned: [prod(10, "B10")], deboosted: [prod(11, "B11")], deleted: [], reviewing: [prod(13, "B13")] };
  const shopee = fake({ live: [prod(6, "B6")], lists, fail: (u) => (u.pathname.endsWith("/search_deboosted_product_list") ? { throw: "HTTP 403" } : null) });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, false);
  assert.match(r.error, /HTTP 403/);   // app (PhanLoaiTheoTomTat) nhận ra "HTTP 403" ⇒ shop forbidden
  assert.ok(!shopee.calls.some((u) => u.includes("get_reviewing_product_list")));
  assert.ok(!shopee.calls.some((u) => u.includes("list_type=deleted")));
});

// ── Lý do vi phạm từ banned_info.reasons[].description (mẫu THẬT của get_banned_product_list, đã rút gọn) ──
const EXPL_GIA = " Sản phẩm bị tạm khóa vì có dấu hiệu là hàng giả/nhái. \n\nVui lòng bổ sung chứng từ chứng minh nguồn gốc. Xem thêm quy định chứng từ yêu cầu {{text: 'tại đây', url: 'https://banhang.shopee.vn/edu/article/3483#x'}} và hướng dẫn đăng tải chứng từ {{text: 'tại đây', url: 'https://banhang.shopee.vn/edu/article/27816'}}.";
const bannedMau = (id, reasons, extra = {}) => ({
  id, name: "SP " + id, status: 3, cover_image: "c" + id, parent_sku: "B" + id, tag: { is_virtual_sku: false, unlist: false },
  banned_info: { banned_time: 1794366811, banned_reason: reasons.map((r) => r.id), reasons },
  modify_time: 1794366811, create_time: 1793743710,
  appeal_info: { ipr_appeal_info: { appeal_opt: 0, can_not_appeal_transify_key: "", reference_id: 0, appeal_status: 0 } }, category_path: [100017, 100104], ...extra,
});
const rs = (id, description, extra = {}) => ({ id, penalty_type: 2, description, explanation: "", hint_message: "", seller_action_type: 1, days_to_fix: 0, brand_name: "", ip_type: 0, grounds_of_complaint: "", appeal_balance: 0, deadline_to_fix: 1794366811, ...extra });

test("violationReasonOf: banned_info.reasons[].description (KHÔNG phải mã 4935); hướng dẫn nối sau ngăn cách, mẫu {{text, url}} chỉ còn text, khoảng trắng gọn một dòng", () => {
  const raw = bannedMau(53271147857, [rs("4935", " BPPB - Hàng giả/nhái", { explanation: EXPL_GIA })]);
  const v = core.violationReasonOf(raw);
  assert.equal(v.split(core.VIOLATION_DETAIL_SEP)[0], "BPPB - Hàng giả/nhái");
  const detail = v.split(core.VIOLATION_DETAIL_SEP).slice(1).join(core.VIOLATION_DETAIL_SEP);
  assert.ok(detail.startsWith("Sản phẩm bị tạm khóa vì có dấu hiệu là hàng giả/nhái. Vui lòng bổ sung chứng từ"), detail);
  assert.ok(detail.includes("yêu cầu tại đây và hướng dẫn đăng tải chứng từ tại đây."), detail);
  assert.ok(!/[{}]|https?:|\n|\s{2}/.test(detail), detail);
  assert.ok(!v.includes("4935"));
  assert.ok(v.length <= core.LIMITS.maxText);
});

test("violationReasonOf: hằng ngăn cách là xuống dòng (cùng chuỗi với C# SellerShopViolation.DetailSeparator); không có hướng dẫn ⇒ chỉ lý do ngắn, không ngăn cách", () => {
  assert.equal(core.VIOLATION_DETAIL_SEP, "\n");
  assert.equal(core.violationReasonOf(bannedMau(1, [rs("5990", "Sản phẩm chứa hình ảnh và thông tin giao dịch ngoại sàn")])), "Sản phẩm chứa hình ảnh và thông tin giao dịch ngoại sàn");
});

test("violationReasonOf: nhiều lý do ⇒ mô tả nối '; ' (khử trùng), hướng dẫn nối ' | ' (khử trùng)", () => {
  const raw = bannedMau(2, [rs("1", "Lý do A", { explanation: "Giải thích {{text: 'tại đây', url: 'u'}} A" }), rs("2", "Lý do B", { explanation: "Giải thích B" }), rs("3", "Lý do A", { explanation: "Giải thích tại đây A" })]);
  assert.equal(core.violationReasonOf(raw), "Lý do A; Lý do B\nGiải thích tại đây A | Giải thích B");
});

test("violationReasonOf: thiếu / rỗng mô tả ⇒ rơi về cách đoán cũ rồi về mã (4935), không bao giờ ném", () => {
  assert.equal(core.violationReasonOf(bannedMau(3, [rs("4935", "   ")])), "4935");
  assert.equal(core.violationReasonOf(bannedMau(4, [rs("4935", "", { explanation: "dài" })])), "4935");
  const khongBannedReason = { id: 5, banned_info: { reasons: [{ id: 3847, description: "" }] } };
  assert.equal(core.violationReasonOf(khongBannedReason), "3847");
  assert.equal(core.violationReasonOf({ id: 6, banned_info: { reasons: [] } }), null);
});

test("violationReasonOf: cấu trúc reasons[] ở khoá bọc BẤT KỲ (danh sách khác) và ngay trên dòng SP đều được nhận", () => {
  assert.equal(core.violationReasonOf({ id: 1, deleted_info: { reasons: [{ id: "9", description: "Đã xoá vì vi phạm" }] } }), "Đã xoá vì vi phạm");
  assert.equal(core.violationReasonOf({ id: 1, reasons: [{ id: "9", description: "Ngay trên dòng" }] }), "Ngay trên dòng");
});

test("violationReasonOf: tổng ≤ LIMITS.maxText; hướng dẫn bị cắt bằng '…', lý do ngắn giữ NGUYÊN; lý do một mình quá trần thì mới bị cắt", () => {
  const dai = "x ".repeat(600);
  const v = core.violationReasonOf(bannedMau(7, [rs("1", "Lý do ngắn", { explanation: dai })]));
  const [ngan, ...phan] = v.split(core.VIOLATION_DETAIL_SEP);
  assert.equal(ngan, "Lý do ngắn");
  assert.ok(v.length <= core.LIMITS.maxText && v.length >= core.LIMITS.maxText - 2, String(v.length));
  assert.ok(phan.join("").endsWith("…"));
  const lyDoQuaDai = core.violationReasonOf(bannedMau(8, [rs("1", "L".repeat(700), { explanation: "gì đó" })]));
  assert.equal(lyDoQuaDai.length, core.LIMITS.maxText);
  assert.ok(!lyDoQuaDai.includes(core.VIOLATION_DETAIL_SEP));
});

test("violationDeadlineOf: days_to_fix 0 ⇒ KHÔNG có hạn (deadline_to_fix = banned_time); days_to_fix > 0 ⇒ deadline_to_fix, lấy sớm nhất; banned_time / modify_time / create_time không bao giờ thành hạn", () => {
  assert.equal(core.violationDeadlineOf(bannedMau(1, [rs("4935", "A")])), null);
  assert.equal(core.violationDeadlineOf(bannedMau(2, [rs("1", "A", { days_to_fix: 0, deadline_to_fix: 1794366811 }), rs("2", "B", { days_to_fix: 7, deadline_to_fix: 1795000000 })])), new Date(1795000000 * 1000).toISOString());
  assert.equal(core.violationDeadlineOf(bannedMau(3, [rs("1", "A", { days_to_fix: 3, deadline_to_fix: 1796000000 }), rs("2", "B", { days_to_fix: 5, deadline_to_fix: 1795000000 })])), new Date(1795000000 * 1000).toISOString());
  // dạng cũ không có reasons[]: cách đoán theo tên khoá vẫn chạy
  assert.equal(core.violationDeadlineOf({ id: 1, fix_deadline: 1796000000 }), new Date(1796000000 * 1000).toISOString());
});

test("violationKindOf: mẫu banned_info không sinh rác (penalty_type số / ipr_appeal_info) ⇒ null", () => {
  assert.equal(core.violationKindOf(bannedMau(1, [rs("4935", "BPPB - Hàng giả/nhái")])), null);
});

test("đọc thật qua runSync: SP vi phạm mẫu ⇒ violationReason là mô tả (không mã), kind null, deadline null, mốc sửa lấy modify_time", async () => {
  const lists = { banned: [bannedMau(53271147857, [rs("4935", "BPPB - Hàng giả/nhái", { explanation: EXPL_GIA })]), bannedMau(53271147858, [rs("5990", "Sản phẩm chứa hình ảnh và thông tin giao dịch ngoại sàn", { explanation: "Link {{text: 'tại đây', url: 'u'}} xem" })])] };
  const r = await core.runSync(deps(fake({ lists })));
  assert.equal(r.ok, true, r.error);
  const a = r.snapshot.items.find((i) => i.itemId === 53271147857);
  assert.equal(a.status, "violation");
  assert.equal(a.violationType, "banned");
  assert.equal(a.violationReason.split("\n")[0], "BPPB - Hàng giả/nhái");
  assert.equal(a.violationKind, null);
  assert.equal(a.violationDeadline, null);
  assert.equal(a.modifiedAt, new Date(1794366811 * 1000).toISOString());
  const b = r.snapshot.items.find((i) => i.itemId === 53271147858);
  assert.equal(b.violationReason, "Sản phẩm chứa hình ảnh và thông tin giao dịch ngoại sàn\nLink tại đây xem");
});
