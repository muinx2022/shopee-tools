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
const fake = ({ live = [], drafts = [], lists = {}, fail = () => null, rejectSize = null, wrap = (rows) => ({ products: rows }) } = {}) => {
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
      return ok({ ...wrap(rows), page_info: { total: lists[key].length, page_number: n } });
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
  // banned: HTTP 403 → violation không đủ → không có trong completeStatuses; reviewing vẫn đủ.
  const lines = [];
  let shopee = fake({ live: [prod(6, "B6")], lists, fail: (u) => (u.pathname.endsWith("/get_banned_product_list") && u.searchParams.get("list_type") === "banned" ? { throw: "HTTP 403" } : null) });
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
