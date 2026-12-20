// Shopee Seller Sync — sync-core.js (script thường, nạp qua vm) với API Seller Centre GIẢ: chuẩn hoá SP, phân trang (cursor / page_number),
// cỡ trang dự phòng, và luật quan trọng nhất: lỗi giữa chừng thì KHÔNG có ảnh chụp, KHÔNG gửi Hub.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const SRC = readSrc(fileURLToPath(new URL("../sync-core.js", import.meta.url)));
const loadCore = () => {
  const ctx = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Error, encodeURIComponent, console });
  vm.runInContext(SRC, ctx);
  return ctx.__shopeeSellerSyncCore;
};
const core = loadCore();
// Mảng / object tạo trong vm khác "realm" → so sánh qua JSON.
const plain = (v) => JSON.parse(JSON.stringify(v));

const draft = (id, sku, extra = {}) => ({
  id, name: `SP ${id}`, cover_image: `vn-cover-${id}`, parent_sku: sku,
  price_detail: { price_min: "150000.00", price_max: 199000 }, stock_detail: { total_seller_stock: 12 },
  std_tier_variation_list: [{ id: 101054, custom_value: "Màu sắc", value_list: [{ id: 6258, custom_value: "Đen", image_id: "img1", x: 1 }] }],
  qc_score: 3, validation_flag: 0, ...extra,
});
const ok = (data) => ({ code: 0, message: "succ", data });

/**
 * Seller Centre giả: shop_info + live_all (cursor) + bản nháp (page_number). live / drafts = mảng SP; pageSize lấy từ URL.
 * fail(url, n) trả object { throw } / { json } để gài lỗi ở lần gọi thứ n.
 */
const fakeShopee = ({ live = [], drafts = [], rejectSize = null, fail = () => null, liveTotal, draftTotal, shopInfo, noTotal = false, draftCap = null } = {}) => {
  const calls = [];
  const fetchJson = async (url) => {
    calls.push(url);
    const u = new URL(url);
    const f = fail(url, calls.length);
    if (f?.throw) throw new Error(f.throw);
    if (f?.json) return f.json;
    let size = Number(u.searchParams.get("page_size"));
    if (rejectSize && size === rejectSize) return { code: 1000, message: "invalid page_size" };
    if (u.pathname === "/api/selleraccount/shop_info/") return shopInfo ?? ok({ shop_id: 214522044, name: "ngxuanmui", shop_region: "VN" });
    if (u.pathname.endsWith("/search_product_list")) {
      const start = Number(u.searchParams.get("cursor") || 0);
      const products = live.slice(start, start + size);
      const next = start + size < live.length ? String(start + size) : "";
      return ok({ products, page_info: noTotal ? { cursor: next } : { cursor: next, total: liveTotal ?? live.length } });
    }
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number"));
      if (draftCap) size = Math.min(size, draftCap);   // Shopee tự giảm page_size
      return ok({ products: drafts.slice((n - 1) * size, n * size), page_info: noTotal ? { page_number: n } : { total: draftTotal ?? drafts.length, page_number: n } });
    }
    throw new Error("URL lạ " + url);
  };
  return { fetchJson, calls };
};

const deps = (shopee, extra = {}) => ({
  fetchJson: shopee.fetchJson, cds: "cds-abc", shopUserId: "214525799", sleep: async () => {}, random: () => 0.5, log: () => {},
  now: () => 1000, ...extra,
});

const range = (n, from = 1) => Array.from({ length: n }, (_, i) => from + i);

test("normalizeProduct: dạng bản nháp → DTO Hub (giá làm tròn, tồn, ảnh bìa, phân loại gọn)", () => {
  const r = core.normalizeProduct(draft(1119166713, " 47908509202 "), "draft");
  assert.deepEqual(plain(r.item), {
    itemId: 1119166713, name: "SP 1119166713", parentSku: "47908509202", status: "draft", priceMin: 150000, priceMax: 199000, stock: 12,
    coverImage: "vn-cover-1119166713",
    variations: [{ id: 101054, name: "Màu sắc", values: [{ id: 6258, name: "Đen", imageId: "img1" }] }],
    createdAt: null, modifiedAt: null,
  });
  assert.equal(r.noSku, false);
});

test("normalizeProduct: mốc tạo / sửa (tên trường đoán) — giây hoặc mili-giây unix → ISO; thiếu / hỏng → null, không làm hỏng SP", () => {
  const r = core.normalizeProduct(draft(1, "B1", { create_time: 1763600000, modify_time: "1763686400000" }), "live").item;
  assert.equal(r.createdAt, new Date(1763600000 * 1000).toISOString());
  assert.equal(r.modifiedAt, new Date(1763686400000).toISOString());
  const alt = core.normalizeProduct(draft(2, "B2", { ctime: 1763600000, mtime: "abc" }), "live").item;
  assert.equal(alt.createdAt, new Date(1763600000 * 1000).toISOString());
  assert.equal(alt.modifiedAt, null);
  assert.equal(core.normalizeProduct(draft(3, "B3", { create_time: 5 }), "live").item.createdAt, null);
});

test("normalizeProduct: đọc phòng thủ — thiếu id → không đọc được; thiếu SKU / SKU quá dài → vẫn gửi, SKU null; id dạng chuỗi", () => {
  assert.equal(core.normalizeProduct({ name: "x", parent_sku: "1" }, "live").problem, "thiếu id");
  assert.equal(core.normalizeProduct({ id: "12a" }, "live").problem, "thiếu id");
  assert.equal(core.normalizeProduct(null, "live").problem, "không phải object");
  const noSku = core.normalizeProduct({ item_id: "555" }, "live");
  assert.equal(noSku.item.itemId, 555);
  assert.equal(noSku.item.parentSku, null);
  assert.equal(noSku.noSku, true);
  assert.equal(noSku.item.variations, null);
  const longSku = core.normalizeProduct({ id: 1, parent_sku: "9".repeat(201) }, "live");
  assert.equal(longSku.item.parentSku, null);
  assert.equal(longSku.skuTooLong, true);
  assert.equal(core.normalizeProduct({ id: 2, name: "a".repeat(600) }, "live").item.name.length, 500);
});

test("runSync: shop_info → live_all theo cursor → bản nháp theo page_number; ảnh chụp đủ, live trước draft, trùng id giữ live", async () => {
  const live = range(100).map((i) => draft(i, `L${i}`));
  const drafts = [...range(50, 1000).map((i) => draft(i, `D${i}`)), draft(5, "trùng-id-live"), { name: "không id" }];
  // Shopee báo total = 51 SP bản nháp đọc được id (dòng không id không được bù vào total).
  const shopee = fakeShopee({ live, drafts, draftTotal: 51 });
  const lines = [];
  const r = await core.runSync(deps(shopee, { log: (l) => lines.push(l) }));

  assert.equal(r.ok, true, r.error);
  const s = plain(r.snapshot);
  assert.equal(s.shopId, 214522044);
  assert.equal(s.shopName, "ngxuanmui");
  assert.equal(s.shopUserId, 214525799);
  assert.deepEqual(s.completeStatuses, ["live", "draft"]);
  assert.equal(s.items.length, 150);
  assert.deepEqual(s.stats, { live: 100, draft: 50, violation: 0, reviewing: 0, unreadable: 1, noSku: 0, noSkuKey: 0, duplicate: 1, overridden: 0, deboostedFlag: 0 });
  assert.equal(s.items.find((i) => i.itemId === 5).status, "live");
  // live: 3 trang 48 (cursor), nháp: 2 trang 48 — có cookie SPC_CDS trong query, cursor đúng chỗ.
  const liveCalls = shopee.calls.filter((u) => u.includes("search_product_list"));
  assert.equal(liveCalls.length, 3);
  assert.ok(liveCalls.every((u) => u.includes("SPC_CDS=cds-abc&SPC_CDS_VER=2") && u.includes("page_size=48") && u.includes("list_type=live_all")));
  assert.ok(!liveCalls[0].includes("cursor=") && liveCalls[1].includes("cursor=48") && liveCalls[2].includes("cursor=96"));
  assert.equal(shopee.calls.filter((u) => u.includes("get_draft_product_list")).length, 2);
  assert.ok(lines.some((l) => l.startsWith("live_all: 100 dòng, total 100; khoá:") && l.includes("parent_sku")));
  assert.equal(shopee.calls.filter((u) => u.includes("shop_info")).length, 2);   // đầu + cuối lượt (shop không đổi)
  assert.ok(lines.some((l) => l.includes("không đọc được (thiếu id)")));
});

test("runSync: cỡ trang 48 bị từ chối → thử cỡ nhỏ hơn (live 12, nháp 20)", async () => {
  const shopee = fakeShopee({ live: range(30).map((i) => draft(i, "s")), drafts: range(25, 500).map((i) => draft(i, "d")), rejectSize: 48 });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.items.length, 55);
  assert.ok(shopee.calls.some((u) => u.includes("search_product_list") && u.includes("page_size=12")));
  assert.ok(shopee.calls.some((u) => u.includes("get_draft_product_list") && u.includes("page_size=20")));
});

test("bản nháp chia hết cỡ trang: trang kế trả code 0 không có data (hoặc data null) mà đã đủ total → đọc thành công", async () => {
  const drafts = range(96, 1000).map((i) => draft(i, `D${i}`));   // 2 × cỡ trang 48
  for (const bad of [{ code: 0 }, { code: 0, data: null }]) {
    const lines = [];
    const shopee = fakeShopee({ live: [draft(1, "a")], drafts, fail: (url) => (url.includes("page_number=3") ? { json: bad } : null) });
    const r = await core.runSync(deps(shopee, { log: (l) => lines.push(l) }));
    assert.equal(r.ok, true, r.error);
    assert.equal(r.snapshot.items.length, 97);
    assert.ok(lines.some((l) => l.includes("bản nháp trang 3: Shopee trả không có data, đã đủ 96/96 SP")));
  }
});

test("bản nháp: trang kế thiếu data mà chưa đủ total, hoặc không biết total → vẫn lỗi kèm đoạn phản hồi", async () => {
  const drafts = range(96, 1000).map((i) => draft(i, `D${i}`));
  const missing = (url) => (url.includes("page_number=3") ? { json: { code: 0 } } : null);
  const short = await core.runSync(deps(fakeShopee({ drafts, draftTotal: 100, fail: missing })));
  assert.equal(short.ok, false);
  assert.equal(short.snapshot, undefined);
  assert.match(short.error, /bản nháp trang 3: thiếu data \(phản hồi:/);
  const noTotal = await core.runSync(deps(fakeShopee({ drafts, noTotal: true, fail: missing })));
  assert.equal(noTotal.ok, false);
  assert.match(noTotal.error, /bản nháp trang 3: thiếu data \(phản hồi:/);
});

test("runSync: shop_info lỗi / thiếu shop_id / thiếu cookie → dừng trước khi đọc SP", async () => {
  for (const shopInfo of [{ code: 2, message: "no auth" }, ok({ name: "x" }), ok({ shop_id: "abc" })]) {
    const shopee = fakeShopee({ shopInfo, live: [draft(1, "a")] });
    const r = await core.runSync(deps(shopee));
    assert.equal(r.ok, false);
    assert.equal(r.snapshot, undefined);
    assert.equal(shopee.calls.length, 1);
  }
  const shopee = fakeShopee();
  const r = await core.runSync(deps(shopee, { cds: null }));
  assert.equal(r.ok, false);
  assert.match(r.error, /SPC_CDS/);
  assert.equal(shopee.calls.length, 0);
});

test("lỗi giữa chừng (mạng, code != 0, cursor lặp, đọc thiếu, quá trần trang) → KHÔNG có ảnh chụp, KHÔNG gửi Hub", async () => {
  const live = range(100).map((i) => draft(i, "s"));
  const drafts = range(100, 1000).map((i) => draft(i, "d"));
  const cases = {
    "mạng ở trang live 2": (url) => (url.includes("cursor=48") ? { throw: "Failed to fetch" } : null),
    "code != 0 ở trang nháp 2": (url) => (url.includes("page_number=2") ? { json: { code: 403, message: "forbidden" } } : null),
    "cursor lặp": (url) => (url.includes("cursor=48") ? { json: ok({ products: [draft(1, "x")], page_info: { cursor: "48", total: 100 } }) } : null),
    "trang rỗng mà chưa đủ total": (url) => (url.includes("page_number=2") ? { json: ok({ products: [], page_info: { total: 100 } }) } : null),
    "products không phải mảng": (url) => (url.includes("cursor=96") ? { json: ok({ products: {}, page_info: { cursor: "" } }) } : null),
  };
  for (const [name, fail] of Object.entries(cases)) {
    const shopee = fakeShopee({ live, drafts, fail });
    let pushed = 0;
    const r = await core.syncAndPush(deps(shopee), async () => { pushed++; return { kind: "ok" }; });
    assert.equal(r.ok, false, name);
    assert.equal(r.pushed, false, name);
    assert.equal(r.snapshot, undefined, name);
    assert.equal(pushed, 0, name);
  }
  // live_all khai total lớn hơn số đọc được (cursor hết sớm) → không gửi.
  let pushed = 0;
  const r = await core.syncAndPush(deps(fakeShopee({ live, drafts, liveTotal: 120 })), async () => { pushed++; return { kind: "ok" }; });
  assert.match(r.error, /100\/120/);
  assert.equal(pushed, 0);
  // Trần số trang.
  const r2 = await core.runSync(deps(fakeShopee({ live, drafts }), { maxPages: 2 }));
  assert.equal(r2.ok, false);
  assert.match(r2.error, /quá 2 trang/);
});

test("syncAndPush: đọc đủ → gửi đúng ảnh chụp một lần; Hub từ chối → ok=false kèm lý do", async () => {
  const shopee = fakeShopee({ live: [draft(1, "a")], drafts: [draft(2, "b")] });
  const sent = [];
  const r = await core.syncAndPush(deps(shopee), async (snap) => { sent.push(snap); return { kind: "ok", response: { gone: 0 } }; });
  assert.equal(r.ok, true);
  assert.equal(sent.length, 1);
  assert.deepEqual(plain(sent[0].items.map((i) => [i.itemId, i.status])), [[1, "live"], [2, "draft"]]);
  const bad = await core.syncAndPush(deps(fakeShopee({ live: [draft(1, "a")] })), async () => ({ kind: "auth", reason: "Hub từ chối token" }));
  assert.equal(bad.ok, false);
  assert.equal(bad.pushed, true);
  assert.equal(bad.error, "Hub từ chối token");
});

test("giãn cách giữa các trang: 300–800 ms theo random, không giãn trước trang đầu", async () => {
  const waits = [];
  const shopee = fakeShopee({ live: range(100).map((i) => draft(i, "s")) });
  await core.runSync(deps(shopee, { extraLists: false, sleep: async (ms) => { waits.push(ms); }, random: () => 0 }));
  assert.deepEqual(waits, [300, 300]);
  const waits2 = [];
  await core.runSync(deps(fakeShopee({ live: range(100).map((i) => draft(i, "s")) }), { extraLists: false, sleep: async (ms) => { waits2.push(ms); }, random: () => 0.9999 }));
  assert.deepEqual(waits2, [800, 800]);
});

// ── Vòng 3: đọc thiếu / xáo trang / đổi tên khoá / đổi shop ──────────────────────────────────────────────────────────────

/** Lượt thứ mấy tính tới lần gọi hiện tại = số lần gọi trang 1 của live_all (mỗi lượt đúng một lần). */
const attemptOf = (calls) => calls.filter((u) => u.includes("search_product_list") && !u.includes("cursor=")).length;

test("bản nháp: SP mới chen lên đầu làm trang 2 lặp SP cũ → thiếu SP khác nhau → thử lại cả lượt; vẫn thiếu thì lỗi, không gửi", async () => {
  const drafts = range(60, 1000).map((i) => draft(i, `D${i}`));
  // Lượt 1: trang 2 lệch 1 (SP 1047 lặp lại, SP 1059 không bao giờ thấy). Lượt 2: bình thường.
  let shopee;
  const shifted = (url) => url.includes("page_number=2") && attemptOf(shopee.calls) === 1
    ? { json: ok({ products: drafts.slice(47, 59), page_info: { total: 60 } }) } : null;
  shopee = fakeShopee({ drafts, fail: shifted });
  const lines = [];
  const r = await core.runSync(deps(shopee, { log: (l) => lines.push(l) }));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.items.length, 60);
  assert.ok(lines.some((l) => l.includes("chỉ đọc được 59/60 SP khác nhau") && l.includes("thử lại")));

  // Lệch cả hai lượt → lỗi.
  let shopee2;
  shopee2 = fakeShopee({ drafts, fail: (url) => (url.includes("page_number=2") ? { json: ok({ products: drafts.slice(47, 59), page_info: { total: 60 } }) } : null) });
  let pushed = 0;
  const r2 = await core.syncAndPush(deps(shopee2), async () => { pushed++; return { kind: "ok" }; });
  assert.equal(r2.ok, false);
  assert.match(r2.error, /59\/60/);
  assert.equal(pushed, 0);
  assert.equal(attemptOf(shopee2.calls), 2);   // đúng một lần thử lại
});

test("bản nháp: đọc tới trang ngắn hơn cỡ trang, không dừng sớm theo total", async () => {
  const drafts = range(100, 1000).map((i) => draft(i, `D${i}`));
  const shopee = fakeShopee({ drafts, draftTotal: 40 });   // total báo thấp hơn thật
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.stats.draft, 100);
  assert.equal(shopee.calls.filter((u) => u.includes("get_draft_product_list")).length, 3);   // 48 + 48 + 4
});

test("live xáo thứ tự giữa các trang (lặp id) → thiếu → thử lại; vẫn xáo thì lỗi, không gửi", async () => {
  const live = range(100).map((i) => draft(i, `L${i}`));
  const overlap = (url) => (url.includes("cursor=48") ? { json: ok({ products: live.slice(40, 88), page_info: { cursor: "96", total: 100 } }) } : null);
  let shopee;
  shopee = fakeShopee({ live, fail: (url) => (attemptOf(shopee.calls) === 1 ? overlap(url) : null) });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.stats.live, 100);
  const r2 = await core.runSync(deps(fakeShopee({ live, fail: overlap })));
  assert.equal(r2.ok, false);
  assert.match(r2.error, /live_all: chỉ đọc được 92\/100/);
});

test("live dùng tên khoá khác, không có total → lỗi (không coi là shop 0 SP), không gửi", async () => {
  const renamed = (url) => (url.includes("search_product_list") ? { json: ok({ list: [draft(1, "a")], page_info: { cursor: "" } }) } : null);
  let pushed = 0;
  const r = await core.syncAndPush(deps(fakeShopee({ fail: renamed })), async () => { pushed++; return { kind: "ok" }; });
  assert.equal(r.ok, false);
  assert.match(r.error, /không thấy danh sách SP \(data.products\) — data có các khoá: list, page_info/);
  assert.equal(pushed, 0);
  // Trang 1 rỗng mà total > 0 / còn cursor → lỗi.
  for (const json of [ok({ products: [], page_info: { total: 5, cursor: "" } }), ok({ products: [], page_info: { cursor: "12" } })]) {
    const x = await core.runSync(deps(fakeShopee({ fail: (url) => (url.includes("search_product_list") ? { json } : null) })));
    assert.equal(x.ok, false);
    assert.match(x.error, /không có SP nào/);
  }
  // Trang giữa rỗng mà vẫn còn cursor (không có total để phát hiện thiếu) → lỗi, không coi là hết.
  const live = range(100).map((i) => draft(i, `L${i}`));
  const hole = (url) => (url.includes("search_product_list")
    ? (url.includes("cursor=48") ? { json: ok({ products: [], page_info: { cursor: "96" } }) }
      : url.includes("cursor=") ? null : { json: ok({ products: live.slice(0, 48), page_info: { cursor: "48" } }) })
    : null);
  const h = await core.runSync(deps(fakeShopee({ live, fail: hole })));
  assert.equal(h.ok, false);
  assert.match(h.error, /trang rỗng mà vẫn còn cursor/);
  // Shop thật sự không có SP (products null / [] , total 0): hợp lệ.
  const empty = await core.runSync(deps(fakeShopee({ fail: (url) => (url.includes("search_product_list")
    ? { json: ok({ products: null, page_info: { total: 0, cursor: "" } }) } : null) })));
  assert.equal(empty.ok, true, empty.error);
});

test("SKU nằm ở tên trường khác (> 5% SP không có SKU) → không chốt lượt, báo rõ", async () => {
  const live = range(40).map((i) => ({ id: i, name: `SP ${i}`, item_sku: `B${i}` }));
  let pushed = 0;
  const r = await core.syncAndPush(deps(fakeShopee({ live })), async () => { pushed++; return { kind: "ok" }; });
  assert.equal(r.ok, false);
  assert.match(r.error, /40\/40 SP không có khoá SKU/);
  assert.match(r.error, /item_sku/);
  assert.equal(pushed, 0);
  // 1/40 (2,5%) không SKU: vẫn chốt.
  const ok1 = await core.runSync(deps(fakeShopee({ live: [...range(39).map((i) => draft(i, `B${i}`)), { id: 99, name: "x" }] })));
  assert.equal(ok1.ok, true, ok1.error);
  assert.equal(ok1.snapshot.stats.noSku, 1);
});

test("shop đổi giữa lượt (shop_info cuối khác đầu) → huỷ, không gửi", async () => {
  let n = 0;
  const shopee = fakeShopee({ live: [draft(1, "a")], fail: (url) => (url.includes("shop_info") && ++n === 2
    ? { json: ok({ shop_id: 999, name: "khác" }) } : null) });
  let pushed = 0;
  const r = await core.syncAndPush(deps(shopee), async () => { pushed++; return { kind: "ok" }; });
  assert.equal(r.ok, false);
  assert.match(r.error, /shop đã đổi giữa lượt \(đầu 214522044, cuối 999\)/);
  assert.equal(pushed, 0);
});

// ── Vòng 4: dòng không đọc được id không được chốt ảnh chụp rỗng / bù total ─────────────────────────────────────────────

test("mọi dòng mất id (Shopee đổi id → itemid) → lỗi kèm khoá dòng đầu, KHÔNG chốt ảnh chụp 0 SP", async () => {
  const live = range(15).map((i) => ({ itemid: i, name: `SP ${i}`, parent_sku: `B${i}` }));
  for (const opts of [{ live }, { live, noTotal: true }]) {
    let pushed = 0;
    const r = await core.syncAndPush(deps(fakeShopee(opts)), async () => { pushed++; return { kind: "ok" }; });
    assert.equal(r.ok, false);
    assert.match(r.error, /15\/15 dòng không đọc được id SP/);
    assert.match(r.error, /khoá dòng hỏng đầu tiên: itemid, name, parent_sku/);
    assert.equal(pushed, 0);
  }
});

test("10% dòng mất id → lỗi, không gửi; 1/100 dòng mất id (không có total) → vẫn chốt", async () => {
  const ten = range(100).map((i) => (i % 10 === 0 ? { itemid: i, name: "x", parent_sku: `B${i}` } : draft(i, `B${i}`)));
  let pushed = 0;
  const r = await core.syncAndPush(deps(fakeShopee({ live: ten, noTotal: true })), async () => { pushed++; return { kind: "ok" }; });
  assert.equal(r.ok, false);
  assert.match(r.error, /10\/100 dòng không đọc được id SP/);
  assert.equal(pushed, 0);

  const one = range(100).map((i) => (i === 7 ? { itemid: i, name: "x", parent_sku: "B7" } : draft(i, `B${i}`)));
  const ok1 = await core.runSync(deps(fakeShopee({ live: one, noTotal: true })));
  assert.equal(ok1.ok, true, ok1.error);
  assert.equal(ok1.snapshot.items.length, 99);
  assert.equal(ok1.snapshot.stats.unreadable, 1);
});

test("dòng mất id không bù cho đủ total: 1/100 mất id mà total = 100 → đọc thiếu, không gửi", async () => {
  const one = range(100).map((i) => (i === 7 ? { itemid: i, name: "x", parent_sku: "B7" } : draft(i, `B${i}`)));
  const r = await core.runSync(deps(fakeShopee({ live: one })));
  assert.equal(r.ok, false);
  assert.match(r.error, /99\/100 SP khác nhau/);
});

test("total > 0 mà không SP nào hợp lệ → luôn lỗi", async () => {
  const empty = (url) => (url.includes("get_draft_product_list") ? { json: ok({ products: [], page_info: { total: 3 } }) } : null);
  const r = await core.runSync(deps(fakeShopee({ fail: empty })));
  assert.equal(r.ok, false);
  assert.match(r.error, /không có SP nào dù total=3/);
});

// ── Vòng 5: ngưỡng SKU theo KHOÁ, cỡ trang bản nháp bị Shopee giảm ───────────────────────────────────────────────────────

test("SKU rỗng là SP thật không có SKU: shop 10 SP có 1 SKU rỗng → vẫn chốt, đếm riêng noSku", async () => {
  const live = [...range(9).map((i) => draft(i, `B${i}`)), draft(99, "")];
  const r = await core.runSync(deps(fakeShopee({ live })));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.items.length, 10);
  assert.deepEqual([r.snapshot.stats.noSku, r.snapshot.stats.noSkuKey], [1, 0]);
  assert.equal(r.snapshot.items.find((i) => i.itemId === 99).parentSku, null);
  // Cả shop 10 SP đều SKU rỗng (nhưng CÓ khoá) → vẫn chốt: đó là SP không có SKU, không phải đổi tên trường.
  const allEmpty = await core.runSync(deps(fakeShopee({ live: range(10).map((i) => draft(i, "")) })));
  assert.equal(allEmpty.ok, true, allEmpty.error);
  assert.equal(allEmpty.snapshot.stats.noSku, 10);
});

test("mất KHOÁ SKU: 3.000 SP mất khoá ở 151 SP → không chốt; 150 SP → chốt; shop nhỏ tới 5 SP mất khoá vẫn chốt, 6 thì không", async () => {
  const mk = (n, lost) => range(n).map((i) => (i <= lost ? { id: i, name: "x", item_sku: "z" } : draft(i, `B${i}`)));
  const big = (lost) => core.runSync(deps(fakeShopee({ live: mk(3000, lost), noTotal: true }), { sleep: async () => {} }));
  const bad = await big(151);
  assert.equal(bad.ok, false);
  assert.match(bad.error, /151\/3000 SP không có khoá SKU/);
  assert.equal((await big(150)).ok, true);
  assert.equal((await core.runSync(deps(fakeShopee({ live: mk(30, 5), noTotal: true })))).ok, true);
  const six = await core.runSync(deps(fakeShopee({ live: mk(30, 6), noTotal: true })));
  assert.equal(six.ok, false);
  assert.match(six.error, /6\/30 SP không có khoá SKU/);
});

test("ngưỡng dòng mất id cũng là max(5, 5%): 5/30 vẫn chốt, 6/30 không", async () => {
  const mk = (n, lost) => range(n).map((i) => (i <= lost ? { itemid: i, parent_sku: "x" } : draft(i, `B${i}`)));
  assert.equal((await core.runSync(deps(fakeShopee({ live: mk(30, 5), noTotal: true })))).ok, true);
  const r = await core.runSync(deps(fakeShopee({ live: mk(30, 6), noTotal: true })));
  assert.equal(r.ok, false);
  assert.match(r.error, /6\/30 dòng không đọc được id SP/);
});

test("bản nháp: Shopee tự giảm cỡ trang (xin 48, trả 20/trang, tổng 60) → vẫn đọc đủ 60", async () => {
  const drafts = range(60, 1000).map((i) => draft(i, `D${i}`));
  const shopee = fakeShopee({ drafts, draftCap: 20 });
  const r = await core.runSync(deps(shopee));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.stats.draft, 60);
  const calls = shopee.calls.filter((u) => u.includes("get_draft_product_list"));
  assert.ok(calls.length >= 3 && calls.length <= 4, `số trang ${calls.length}`);
  // Shopee giảm cỡ trang mà KHÔNG khai total: vẫn đọc hết (dừng ở trang rỗng).
  const noTotal = await core.runSync(deps(fakeShopee({ drafts, draftCap: 20, noTotal: true })));
  assert.equal(noTotal.ok, true, noTotal.error);
  assert.equal(noTotal.snapshot.stats.draft, 60);
});

// ── Shop không có SP live: Shopee bỏ khoá products, chỉ trả page_info ─────────────────────────────────────────────────────

test("live trả data chỉ có page_info: total 0 (số / chuỗi) → danh sách rỗng hợp lệ, đi tiếp sang bản nháp; total > 0 hoặc không có total → lỗi kèm page_info", async () => {
  const liveOnly = (json) => (url) => (url.includes("search_product_list") ? { json } : null);
  const drafts = range(7, 500).map((i) => draft(i, `D${i}`));

  for (const total of [0, "0"]) {
    const lines = [];
    const r = await core.runSync(deps(fakeShopee({ drafts, fail: liveOnly(ok({ page_info: { total } })) }), { log: (l) => lines.push(l) }));
    assert.equal(r.ok, true, r.error);
    assert.deepEqual([r.snapshot.stats.live, r.snapshot.stats.draft], [0, 7]);
    assert.ok(lines.some((l) => l.startsWith("live_all trang 1 page_info: ") && l.includes(`"total":${JSON.stringify(total)}`)), "phải log page_info");
  }

  const five = await core.runSync(deps(fakeShopee({ drafts, fail: liveOnly(ok({ page_info: { total: 5 } })) })));
  assert.equal(five.ok, false);
  assert.match(five.error, /không thấy danh sách SP \(data.products\)/);
  assert.match(five.error, /page_info: \{"total":5\}/);

  const lines = [];
  const none = await core.runSync(deps(fakeShopee({ drafts, fail: liveOnly(ok({ page_info: {} })) }), { log: (l) => lines.push(l) }));
  assert.equal(none.ok, false);
  assert.match(none.error, /data có các khoá: page_info; page_info: \{\}/);
  assert.ok(lines.some((l) => l === "live_all trang 1 page_info: {}"));

  // page_info dài được rút gọn ~300 ký tự.
  const longInfo = await core.runSync(deps(fakeShopee({ fail: liveOnly(ok({ page_info: { note: "x".repeat(1000) } })) })));
  assert.ok(longInfo.error.length < 600 && longInfo.error.includes("…"));
  // Bản nháp cũng vậy: thiếu products mà total 0 → rỗng hợp lệ.
  const noDraft = await core.runSync(deps(fakeShopee({ live: [draft(1, "a")], fail: (url) => (url.includes("get_draft_product_list") ? { json: ok({ page_info: { total: 0 } }) } : null) })));
  assert.equal(noDraft.ok, true, noDraft.error);
});


// ── Tên lệnh bị Shopee từ chối (plans/2026-12-11-dong-bo-khong-dung-vi-mot-shop-429.md): path nằm ở `apiPath`, KHÔNG đổi `message` ──
test("apiPathOf: chỉ path, bỏ query (SPC_CDS / id) và fragment", () => {
  assert.equal(core.apiPathOf(core.ORIGIN + "/api/v3/mpsku/list/v2/get_product_list?SPC_CDS=abc&cnsc_shop_id=1#x"), "/api/v3/mpsku/list/v2/get_product_list");
  assert.equal(core.apiPathOf("/api/x?y=1"), "/api/x");
  assert.equal(core.apiPathOf(null), "");
});

test("tagApiPath + describeErr: message không đổi, chữ hiện ra có [lệnh: path] và KHÔNG có query", () => {
  const e = core.tagApiPath(new Error(core.RATE_LIMIT_MSG), core.ORIGIN + "/api/v3/a/b?SPC_CDS=secret");
  assert.equal(e.message, core.RATE_LIMIT_MSG);
  assert.equal(e.apiPath, "/api/v3/a/b");
  assert.equal(core.describeErr(e), core.RATE_LIMIT_MSG + " [lệnh: /api/v3/a/b]");
  assert.ok(!core.describeErr(e).includes("secret"));
  assert.equal(core.describeErr(new Error("HTTP 500")), "HTTP 500");
  assert.equal(core.describeErr("lỗi chuỗi"), "lỗi chuỗi");
});

for (const [ten, msgOf, hopLe] of [
  ["429", () => core.RATE_LIMIT_MSG, (t) => t.includes(core.RATE_LIMIT_MSG)],
  ["403", () => "HTTP 403", (t) => /\bHTTP 403\b/.test(t)],
  ["500", () => "HTTP 500", (t) => t.includes("HTTP 500")],
]) {
  test(`runSync: ${ten} từ lệnh đọc danh sách ⇒ câu lỗi cuối nêu tên lệnh (không query), không gửi gì`, async () => {
    const shopee = fakeShopee({ live: range(3).map((i) => draft(i, "s")), drafts: [] });
    const thuong = shopee.fetchJson;
    const fetchJson = async (url, ...rest) => {
      if (url.includes("search_product_list") || url.includes("get_product_list")) throw core.tagApiPath(new Error(msgOf()), url);
      return thuong(url, ...rest);
    };
    const r = await core.runSync(deps({ ...shopee, fetchJson }));
    assert.equal(r.ok, false);
    assert.ok(hopLe(r.error), r.error);
    assert.match(r.error, /\[lệnh: \/api\/[^\s?\]]+\]/, r.error);
    assert.ok(!r.error.includes("SPC_CDS") && !r.error.includes("?"), r.error);
  });
}

test("runWriteBatches: 429 / 403 ở POST xoá SP đang bán ⇒ lý do nêu path của lệnh POST", () => {
  // deleteLiveOutcome thuần giữ nguyên chữ (so sánh nguyên văn ở nơi khác); path được nối ở chỗ ghép lý do lô lỗi (đã phủ bằng delete-live*.test).
  assert.equal(core.deleteLiveOutcome(429, null, [1]).reason, core.RATE_LIMIT_MSG);
  assert.equal(core.deleteLiveOutcome(403, null, [1]).reason, core.FORBIDDEN_MSG);
});

// ── Đồng bộ chịu 429 khi đọc trang (plans/2026-12-11-dong-bo-khong-dung-vi-mot-shop-429.md, Thay đổi 3) ──
/** fetchJson của shopee giả, nhưng lần gọi trang bản nháp `page` thứ `lan` (1 = lần đầu) ném 429 có gắn apiPath (như content.js fetchJson). */
const voi429 = (shopee, { page, lanBi429 = [1] }) => {
  const dem = new Map();
  const fetchJson = async (url, ...rest) => {
    const u = new URL(url);
    if (u.pathname.endsWith("/get_draft_product_list") && Number(u.searchParams.get("page_number")) === page) {
      const n = (dem.get(page) ?? 0) + 1;
      dem.set(page, n);
      if (lanBi429 === "mai" || lanBi429.includes(n)) throw core.tagApiPath(new Error(core.RATE_LIMIT_MSG), url);
    }
    return shopee.fetchJson(url, ...rest);
  };
  return { fetchJson, calls: shopee.calls, dem };
};

test("đồng bộ: 266 nháp, trang 4 bị 429 một lần ⇒ chờ 30 giây đúng MỘT lần, đọc lại CHỈ trang 4, đủ 266 SP", async () => {
  const shopee = fakeShopee({ live: [], drafts: range(266, 1000).map((i) => draft(i, "d" + i)) });
  const f = voi429(shopee, { page: 4 });
  const sleeps = [];
  const tienDo = [];
  const r = await core.runSync(deps({ ...shopee, fetchJson: f.fetchJson }, { sleep: async (ms) => { sleeps.push(ms); }, progress: (p) => tienDo.push(p.text), extraLists: false }));
  assert.equal(r.ok, true, r.error);
  assert.equal(r.snapshot.items.length, 266);
  assert.ok(r.snapshot.completeStatuses.includes("draft"));
  assert.equal(f.dem.get(4), 2);   // trang 4: 429 rồi OK
  for (const n of [1, 2, 3, 5, 6]) assert.equal(shopee.calls.filter((u) => u.includes("get_draft_product_list") && u.includes(`page_number=${n}&`)).length, 1, `trang ${n} chỉ đọc một lần`);
  assert.equal(sleeps.filter((ms) => ms === 1000).length, 30);   // 30 giây chờ, theo từng giây (huỷ được)
  assert.equal(tienDo.length, 2);
  assert.match(tienDo[0], /danh sách bản nháp trang 4 — chờ 30 giây rồi đọc tiếp \(lần 1\/3\)/);
  assert.equal(tienDo[1], "Đang đọc tiếp danh sách bản nháp trang 4…");   // hết chờ: chữ "chờ N giây" không ở lại

});

test("đồng bộ: 429 kéo dài qua mọi lần chờ (30 / 60 / 120 giây) ⇒ RATE_LIMIT_MSG kèm tên lệnh, KHÔNG có ảnh chụp", async () => {
  const shopee = fakeShopee({ drafts: range(266, 1000).map((i) => draft(i, "d" + i)) });
  const f = voi429(shopee, { page: 4, lanBi429: "mai" });
  const sleeps = [];
  const r = await core.runSync(deps({ ...shopee, fetchJson: f.fetchJson }, { sleep: async (ms) => { sleeps.push(ms); }, extraLists: false }));
  assert.equal(r.ok, false);
  assert.ok(r.error.includes(core.RATE_LIMIT_MSG), r.error);
  assert.match(r.error, /\[lệnh: \/api\/v3\/mpsku\/list\/v2\/get_draft_product_list\]/);
  assert.ok(!r.error.includes("?"), r.error);
  assert.equal(f.dem.get(4), 4);   // 1 + 3 lần thử lại
  assert.equal(sleeps.filter((ms) => ms === 1000).length, 30 + 60 + 120);
  assert.equal(r.snapshot, undefined);
});

test("đồng bộ: huỷ (deps.cancelled) trong lúc chờ 429 ⇒ dừng ngay, không đọc lại", async () => {
  const shopee = fakeShopee({ drafts: range(266, 1000).map((i) => draft(i, "d" + i)) });
  const f = voi429(shopee, { page: 4, lanBi429: "mai" });
  let ngu = 0;
  const r = await core.runSync(deps({ ...shopee, fetchJson: f.fetchJson }, { sleep: async () => { ngu++; }, cancelled: () => ngu >= 3, extraLists: false }));
  assert.equal(r.ok, false);
  assert.match(r.error, /đã huỷ trong lúc chờ/);
  assert.equal(f.dem.get(4), 1);
  assert.ok(ngu <= 4);
});

test("đồng bộ: nghỉ giữa các trang BẢN NHÁP dùng LIMITS.draftDelayMinMs–MaxMs (2–4 giây); trang live vẫn 0,3–0,8 giây", async () => {
  assert.equal(core.LIMITS.draftDelayMinMs, 2000);
  assert.equal(core.LIMITS.draftDelayMaxMs, 4000);
  assert.deepEqual(plain(core.LIMITS.syncRateLimitWaitsMs), [30000, 60000, 120000]);
  const shopee = fakeShopee({ live: range(100).map((i) => draft(i, "s")), drafts: range(100, 1000).map((i) => draft(i, "d")) });
  const sleeps = [];
  const r = await core.runSync(deps(shopee, { sleep: async (ms) => { sleeps.push(ms); }, random: () => 0, extraLists: false }));
  assert.equal(r.ok, true, r.error);
  const live = sleeps.filter((ms) => ms === core.LIMITS.delayMinMs).length;
  const nhap = sleeps.filter((ms) => ms === core.LIMITS.draftDelayMinMs).length;
  assert.equal(live, 2);   // 100 live / 48 = 3 trang ⇒ 2 nghỉ
  assert.equal(nhap, 2);   // 100 nháp / 48 = 3 trang ⇒ 2 nghỉ
  const toiDa = [];
  await core.runSync(deps(fakeShopee({ drafts: range(100, 1000).map((i) => draft(i, "d")) }), { sleep: async (ms) => { toiDa.push(ms); }, random: () => 0.999999, extraLists: false }));
  assert.ok(toiDa.includes(core.LIMITS.draftDelayMaxMs));
});

test("đồng bộ: 429 NGOÀI đồng bộ (collectDrafts gọi thẳng, như đường xoá) KHÔNG được thử lại", async () => {
  const shopee = fakeShopee({ drafts: range(100, 1000).map((i) => draft(i, "d")) });
  const f = voi429(shopee, { page: 2 });
  await assert.rejects(core.collectDrafts({ fetchJson: f.fetchJson, cds: "c", sleep: async () => {}, random: () => 0 }), (e) => e.message === core.RATE_LIMIT_MSG);
  assert.equal(f.dem.get(2), 1);
});

test("đồng bộ lại SAU việc khác (rateLimitRetry:false): 429 ném NGAY như trước, không chờ, không tiến độ", async () => {
  const shopee = fakeShopee({ drafts: range(266, 1000).map((i) => draft(i, "d" + i)) });
  const f = voi429(shopee, { page: 4, lanBi429: "mai" });
  const sleeps = [];
  const tienDo = [];
  const r = await core.runSync(deps({ ...shopee, fetchJson: f.fetchJson }, { sleep: async (ms) => { sleeps.push(ms); }, progress: (p) => tienDo.push(p.text), extraLists: false, rateLimitRetry: false }));
  assert.equal(r.ok, false);
  assert.ok(r.error.includes(core.RATE_LIMIT_MSG));
  assert.equal(f.dem.get(4), 1);
  assert.equal(sleeps.filter((ms) => ms === 1000).length, 0);
  assert.deepEqual(tienDo, []);
});

// ── Trang đuôi rỗng khi tổng SP chia hết cho cỡ trang (48, 480...) ─────────────────────────────────────────────────────

test("trang đuôi chia hết cỡ trang (48 / 480 SP): bỏ khoá products hoặc bỏ data khi đã đủ total → đồng bộ thành công", async () => {
  // live 48 SP: trang 1 trả 48 SP kèm cursor "48", trang 2 bỏ khoá products với cursor "" và total 48.
  const live48 = range(48).map((i) => draft(i, `L${i}`));
  const logs48 = [];
  const r48 = await core.runSync(deps(fakeShopee({
    live: live48,
    fail: (url) => {
      const u = new URL(url);
      if (u.pathname.endsWith("/search_product_list") && !u.searchParams.get("cursor")) {
        return { json: ok({ products: live48, page_info: { cursor: "48", total: 48 } }) };
      }
      if (u.pathname.endsWith("/search_product_list") && u.searchParams.get("cursor") === "48") {
        return { json: ok({ page_info: { cursor: "", total: 48 } }) };
      }
      return null;
    },
  }), { log: (l) => logs48.push(l) }));
  assert.equal(r48.ok, true, r48.error);
  assert.equal(r48.snapshot.stats.live, 48);
  assert.ok(logs48.some((l) => l.includes("live_all trang 2: Shopee bỏ khoá products ở trang đuôi (đã đọc 48/48 SP)")));

  // live 480 SP: trang 10 trả cursor "480", trang 11 bỏ khoá products với cursor "" và total 480.
  const live480 = range(480).map((i) => draft(i, `L${i}`));
  const r480 = await core.runSync(deps(fakeShopee({
    live: live480,
    fail: (url) => {
      const u = new URL(url);
      if (!u.pathname.endsWith("/search_product_list")) return null;
      const cur = u.searchParams.get("cursor") || "";
      if (cur === "432") {
        return { json: ok({ products: live480.slice(432, 480), page_info: { cursor: "480", total: 480 } }) };
      }
      if (cur === "480") {
        return { json: ok({ page_info: { cursor: "", total: 480 } }) };
      }
      return null;
    },
  })));
  assert.equal(r480.ok, true, r480.error);
  assert.equal(r480.snapshot.stats.live, 480);

  // live 48 SP: trang 2 trả { code: 0 } không có data khi đã đọc đủ 48/48 SP → thành công.
  const r48NoData = await core.runSync(deps(fakeShopee({
    live: live48,
    fail: (url) => {
      const u = new URL(url);
      if (u.pathname.endsWith("/search_product_list") && !u.searchParams.get("cursor")) {
        return { json: ok({ products: live48, page_info: { cursor: "48", total: 48 } }) };
      }
      if (u.pathname.endsWith("/search_product_list") && u.searchParams.get("cursor") === "48") {
        return { json: { code: 0, message: "succ" } };
      }
      return null;
    },
  })));
  assert.equal(r48NoData.ok, true, r48NoData.error);
  assert.equal(r48NoData.snapshot.stats.live, 48);

  // Bản nháp 48 SP: trang 2 bỏ khoá products với page_info: { total: 48 } → thành công.
  const drafts48 = range(48, 1000).map((i) => draft(i, `D${i}`));
  const rDraft48 = await core.runSync(deps(fakeShopee({
    drafts: drafts48,
    fail: (url) => {
      const u = new URL(url);
      if (u.pathname.endsWith("/get_draft_product_list") && u.searchParams.get("page_number") === "2") {
        return { json: ok({ page_info: { total: 48 } }) };
      }
      return null;
    },
  })));
  assert.equal(rDraft48.ok, true, rDraft48.error);
  assert.equal(rDraft48.snapshot.stats.draft, 48);
});

test("chốt an toàn trang >= 2 bỏ khoá products: thiếu total / đọc thiếu / còn cursor / có mảng khoá lạ → chặn, không push ảnh chụp", async () => {
  const live48 = range(48).map((i) => draft(i, `L${i}`));
  const patchLive = (page1Json, page2Json) => fakeShopee({
    live: live48,
    fail: (url) => {
      const u = new URL(url);
      if (!u.pathname.endsWith("/search_product_list")) return null;
      const cur = u.searchParams.get("cursor") || "";
      if (!cur) return { json: page1Json };
      if (cur === "48") return { json: page2Json };
      return null;
    },
  });

  // 1) Trang 2 bỏ products, cursor "", total 96 khi mới đọc 48 SP → ShortReadError, tuyệt đối không có snapshot.
  const shortRes = await core.runSync(deps(patchLive(
    ok({ products: live48, page_info: { cursor: "48", total: 96 } }),
    ok({ page_info: { cursor: "", total: 96 } }),
  )));
  assert.equal(shortRes.ok, false);
  assert.equal(shortRes.snapshot, undefined);
  assert.match(shortRes.error, /chỉ đọc được 48\/96 SP khác nhau/);

  // 2) Trang 2 bỏ products nhưng vẫn còn cursor "96" → thất bại.
  const cursorRes = await core.runSync(deps(patchLive(
    ok({ products: live48, page_info: { cursor: "48", total: 48 } }),
    ok({ page_info: { cursor: "96", total: 48 } }),
  )));
  assert.equal(cursorRes.ok, false);
  assert.equal(cursorRes.snapshot, undefined);
  assert.match(cursorRes.error, /không thấy danh sách SP \(data\.products\)/);

  // 3) Trang 2 bỏ products nhưng có mảng tên khoá khác `list: [...]` → thất bại.
  const listRes = await core.runSync(deps(patchLive(
    ok({ products: live48, page_info: { cursor: "48", total: 48 } }),
    ok({ list: [], page_info: { cursor: "", total: 48 } }),
  )));
  assert.equal(listRes.ok, false);
  assert.equal(listRes.snapshot, undefined);
  assert.match(listRes.error, /không thấy danh sách SP \(data\.products\)/);

  // 4) Trang 2 bỏ products và cả trang 1 lẫn trang 2 đều không có total → thất bại.
  const noTotalRes = await core.runSync(deps(patchLive(
    ok({ products: live48, page_info: { cursor: "48" } }),
    ok({ page_info: { cursor: "" } }),
  )));
  assert.equal(noTotalRes.ok, false);
  assert.equal(noTotalRes.snapshot, undefined);
  assert.match(noTotalRes.error, /không thấy danh sách SP \(data\.products\)/);

  // 5) Trang 2 thiếu page_info (vd { msg: "busy" }) → bị chặn.
  const noPageInfoRes = await core.runSync(deps(patchLive(
    ok({ products: live48, page_info: { cursor: "48", total: 48 } }),
    ok({ msg: "busy" }),
  )));
  assert.equal(noPageInfoRes.ok, false);
  assert.equal(noPageInfoRes.snapshot, undefined);
  assert.match(noPageInfoRes.error, /không thấy danh sách SP \(data\.products\)/);

  // 6) Trang 2 có cursor kiểu số khác rỗng (96) → bị chặn.
  const numCursorRes = await core.runSync(deps(patchLive(
    ok({ products: live48, page_info: { cursor: "48", total: 48 } }),
    ok({ page_info: { cursor: 96, total: 48 } }),
  )));
  assert.equal(numCursorRes.ok, false);
  assert.equal(numCursorRes.snapshot, undefined);
  assert.match(numCursorRes.error, /không thấy danh sách SP \(data\.products\)/);

  // 7) Trang 1 báo total 48 (48 SP), trang 2 bỏ products, cursor "" nhưng tăng total lên 96 → ShortReadError, không có snapshot.
  const raisedTotalRes = await core.runSync(deps(patchLive(
    ok({ products: live48, page_info: { cursor: "48", total: 48 } }),
    ok({ page_info: { cursor: "", total: 96 } }),
  )));
  assert.equal(raisedTotalRes.ok, false);
  assert.equal(raisedTotalRes.snapshot, undefined);
  assert.match(raisedTotalRes.error, /chỉ đọc được 48\/96 SP khác nhau/);
});
