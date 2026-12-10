// "Đồng bộ SP sau check đơn" ĐỌC DẦN (flow-product-sync.js) — chạy dưới Node với chrome.* giả + một Seller Centre giả (fetch) CÓ PHÂN TRANG THẬT (con trỏ live,
// page_number draft, get_product_info). Mỗi test khoá một ĐỘT BIẾN có thể xảy ra ở production: gửi `error` (fault chặng của shop kế), POST ra ngoài, đọc nhiều hơn MỘT
// trang mỗi lệnh, không kẹp hạn, không huỷ request đang chạy, gói của lệnh cũ lọt sang lệnh mới, nuốt mất loại lỗi chặn…
// Chạy: node --test "extensions/shopee-orders/tests/*.test.mjs" (từ suite/).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { pathToFileURL } from "node:url";
import { dungMoiTruong, batGoi, nap, nghi, GOC } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const ps = await nap("flow-product-sync.js");
const { ctx } = b.core;

// Rút ngắn hạn để test chạy trong giây (production nằm ở HAN_DONG_BO).
Object.assign(ps.HAN_DONG_BO, { bienChoTrangMs: 1500, huyTrongTrangMs: 500 });

const TRANG_SHOP = "https://banhang.shopee.vn/portal/sale/order";
const GOC_API = "https://banhang.shopee.vn";
const API_LIVE = "/api/v3/opt/mpsku/list/v2/search_product_list";
const API_DRAFT = "/api/v3/mpsku/list/v2/get_draft_product_list";
const API_INFO = "/api/v3/product/get_product_info";

// ── Seller Centre giả ────────────────────────────────────────────────────────────────────────────────────
const sp = (i, them = {}) => ({ id: 1000 + i, name: "SP " + i, parent_sku: "SKU" + i, price_detail: { price_min: 1000, price_max: 2000 }, stock_detail: { total_seller_stock: 5 }, ...them });
const api = {
  shopId: 777001, ten: "shop-a",
  live: [],            // SP thô của tab "Đang hoạt động" (theo thứ tự trả về)
  draft: [],           // SP thô của tab "Bản nháp"
  cheDo: "ok",         // "ok" | "429" | "403" | "418" | "treo" | "redirect-verify" | "html" | "code-login" | "opaqueredirect" | "500"
  tuChoiCo: [],        // các cỡ trang bị Shopee từ chối bằng code != 0 (vd [48])
  codeKhiCoCursor: 0,  // != 0: request live CÓ cursor trả code này (con trỏ hết hạn)
  codeKhiTrangSau: 0,  // != 0: request draft page_number > 1 trả code này
  cursorLap: false,    // live: trang nào cũng trả đúng cursor đã gửi (lặp)
  cursorMaTrangRong: false, // live: trả trang RỖNG mà vẫn còn cursor
  trangSauRaw: null,   // != null: request live CÓ cursor trả đúng `data` này (thô — để thử products / page_info.cursor sai kiểu)
  tuGiamDraft: 0,      // > 0: draft luôn trả tối đa chừng này SP/trang dù xin 48
  conTai: new Set(),   // itemId mà get_product_info trả code 0 + product_info
  infoKhongCoInfo: false, // get_product_info code 0 nhưng KHÔNG có product_info
  infoLoiHttp: 0,      // != 0: get_product_info trả HTTP này
  fetchLog: [],        // { url, method, signal, redirect }
};
function datLaiApi() {
  Object.assign(api, {
    shopId: 777001, ten: "shop-a", live: [], draft: [], cheDo: "ok", tuChoiCo: [], codeKhiCoCursor: 0, codeKhiTrangSau: 0, cursorLap: false,
    cursorMaTrangRong: false, trangSauRaw: null, tuGiamDraft: 0, conTai: new Set(), infoKhongCoInfo: false, infoLoiHttp: 0,
  });
  api.fetchLog.length = 0;
}

function dungFetch() {
  globalThis.fetch = (url, init = {}) => new Promise((resolve, reject) => {
    api.fetchLog.push({ url, method: init.method || "GET", signal: init.signal, redirect: init.redirect });
    const abort = () => { const e = new Error("The operation was aborted"); e.name = "AbortError"; reject(e); };
    if (init.signal?.aborted) return abort();
    init.signal?.addEventListener("abort", abort, { once: true });
    const tra = (status, json, extra = {}) => resolve({ ok: status >= 200 && status < 300, status, url, redirected: false, json: async () => json, ...extra });
    if (api.cheDo === "treo") return;
    if (api.cheDo === "429") return tra(429, {});
    if (api.cheDo === "403") return tra(403, {});
    if (api.cheDo === "500") return tra(500, {});
    if (api.cheDo === "418") return tra(418, {});
    if (api.cheDo === "opaqueredirect") return resolve({ ok: false, status: 0, type: "opaqueredirect", url: "", redirected: false, json: async () => { throw new Error("không có body"); } });
    if (api.cheDo === "code-login") return tra(200, { code: 190000001, message: "user is not logged in" });
    if (api.cheDo === "redirect-verify") return tra(200, null, { redirected: true, url: GOC_API + "/verify/traffic?x=1", json: async () => { throw new SyntaxError("không phải JSON"); } });
    if (api.cheDo === "html") return tra(200, null, { json: async () => { throw new SyntaxError("Unexpected token <"); } });
    if (api.cheDo === "chan-bot-json") return tra(200, { error: 90309999, error_msg: "anti bot" });
    const u = new URL(url);
    const q = u.searchParams;
    if (u.pathname === "/api/selleraccount/shop_info/") return tra(200, { code: 0, data: { shop_id: api.shopId, name: api.ten } });

    if (u.pathname === API_LIVE) {
      const size = Number(q.get("page_size"));
      if (api.tuChoiCo.includes(size)) return tra(200, { code: 1, message: "page_size not supported" });
      const cursor = q.get("cursor");
      if (cursor && api.codeKhiCoCursor) return tra(200, { code: api.codeKhiCoCursor, message: "cursor expired" });
      if (cursor && api.cursorLap) return tra(200, { code: 0, data: { products: [sp(1)], page_info: { total: api.live.length, cursor } } });
      if (cursor && api.trangSauRaw) return tra(200, { code: 0, data: api.trangSauRaw });
      if (cursor && api.cursorMaTrangRong) return tra(200, { code: 0, data: { products: [], page_info: { total: api.live.length, cursor: "con-nua" } } });
      const tu = cursor ? Number(cursor.replace(/^c/, "")) : 0;
      const ds = api.live.slice(tu, tu + size);
      const next = tu + size < api.live.length ? "c" + (tu + size) : "";
      return tra(200, { code: 0, data: { products: ds, page_info: { total: api.live.length, cursor: next } } });
    }
    if (u.pathname === API_DRAFT) {
      const n = Number(q.get("page_number"));
      let size = Number(q.get("page_size"));
      if (api.tuChoiCo.includes(size)) return tra(200, { code: 1, message: "page_size not supported" });
      if (n > 1 && api.codeKhiTrangSau) return tra(200, { code: api.codeKhiTrangSau, message: "bad page" });
      if (api.tuGiamDraft > 0) size = Math.min(size, api.tuGiamDraft);
      const ds = api.draft.slice((n - 1) * size, n * size);
      return tra(200, { code: 0, data: { products: ds, page_info: { total: api.draft.length } } });
    }
    if (u.pathname === API_INFO) {
      if (api.infoLoiHttp) return tra(api.infoLoiHttp, {});
      const id = Number(q.get("product_id"));
      if (api.conTai.has(id)) return tra(200, { code: 0, data: api.infoKhongCoInfo ? {} : { product_info: { id, parent_sku: "X", video_list: [] } } });
      return tra(200, { code: 4, message: "product not found" });
    }
    return tra(404, {});
  });
}

// executeScript ISOLATED: `files` nạp lõi seller-sync (đặt globalThis.__shopeeSellerSyncCore); `func` chạy tại chỗ.
let daNapLoi = false;
const chayTrang = { soFiles: 0, soFunc: 0, loiKhiFunc: null };
function dungChrome() {
  chrome.cookies.get = async ({ name }) => (name === "SPC_CDS" ? { value: "CDS-XYZ" } : name === "SPC_U" ? { value: "4242" } : null);
  chrome.scripting.executeScript = async ({ target, world, files, func, args }) => {
    assert.equal(world, "ISOLATED", "phải chạy ở world ISOLATED (lõi seller-sync đặt trên globalThis của world đó)");
    if (!st.tabs[target.tabId]) throw new Error("No tab with id: " + target.tabId);
    if (files) {
      chayTrang.soFiles++;
      assert.deepEqual(files, ["shared/seller-sync-core.js"]);
      if (!daNapLoi) { await import(pathToFileURL(path.join(GOC, files[0])).href); daNapLoi = true; }
      return [{ result: undefined }];
    }
    chayTrang.soFunc++;
    if (chayTrang.loiKhiFunc) throw new Error(chayTrang.loiKhiFunc);
    const u = new URL(st.tabs[target.tabId].url);
    globalThis.location = { href: st.tabs[target.tabId].url, hostname: u.hostname, origin: u.origin, pathname: u.pathname };
    return [{ result: await func(...(args || [])) }];
  };
}

function datLai() {
  st.datLai();
  datLaiApi();
  dungChrome();
  dungFetch();
  ctx.listTabId = null; ctx.shopTabId = null;
  chayTrang.soFiles = 0; chayTrang.soFunc = 0; chayTrang.loiKhiFunc = null;
  b.lay();
}
function moTabShop(url = TRANG_SHOP) { st.them(5, url); ctx.shopTabId = 5; }

/** Gói pageData productShop / productPage / productCheck đã gửi (không tính progress). */
const goiSp = (goi) => goi.filter((m) => m.action === "pageData" && /^product(Shop|Page|Check|Sync)/.test(String(m.kind)));
const kqKind = (goi, kind) => goiSp(goi).filter((m) => m.kind === kind);
/** Ràng buộc (1): bước này KHÔNG BAO GIỜ gửi `error` / `captcha` (captcha cũng là tín hiệu fault chặng khác). */
function khongError(goi) {
  assert.deepEqual(goi.filter((m) => m.action === "error" || m.action === "captcha"), [], "bước đồng bộ SP không được gửi error/captcha");
}
async function trang(cmd, token = "tok-t") {
  await ps.doReadProductPage({ action: "readProductPage", token, ...cmd });
  const goi = b.lay();
  khongError(goi);
  return { goi, kq: kqKind(goi, "productPage") };
}
async function kiem(itemId, isDraft = false, token = "tok-k") {
  await ps.doCheckProduct({ action: "checkProduct", token, itemId, isDraft });
  const goi = b.lay();
  khongError(goi);
  return { goi, kq: kqKind(goi, "productCheck") };
}
async function chayShop(token = "tok-s") {
  await ps.doReadSyncShop({ action: "readSyncShop", token });
  return b.lay();
}
const dsSp = (n, dau = 0) => Array.from({ length: n }, (_, i) => sp(dau + i));

// ── 1. readProductPage — live ────────────────────────────────────────────────────────────────────────────

test("B1 live trang đầu: ĐÚNG MỘT request GET, gói productPage ok kèm token + items chuẩn hoá + next=con trỏ + total + size 48 + pageInfo ≤ 300", async () => {
  datLai(); moTabShop();
  api.live = dsSp(100);
  const { goi, kq } = await trang({ list: "live", cursor: null });
  assert.equal(api.fetchLog.length, 1, "ĐÚNG một request cho một trang");
  assert.equal(api.fetchLog[0].method, "GET");
  assert.equal(api.fetchLog[0].redirect, "manual");
  assert.match(api.fetchLog[0].url, /search_product_list\?/);
  assert.match(api.fetchLog[0].url, /page_size=48/);
  assert.match(api.fetchLog[0].url, /list_type=live_all/);
  assert.doesNotMatch(api.fetchLog[0].url, /cursor=/, "trang đầu không có cursor");
  assert.equal(kq.length, 1);
  assert.equal(goiSp(goi).length, 1);
  assert.equal(kq[0].token, "tok-t");
  const d = kq[0].data;
  assert.equal(d.ok, true);
  assert.equal(d.items.length, 48);
  assert.equal(d.items[0].itemId, 1000);
  assert.equal(d.items[0].status, "live");
  assert.equal(d.items[0].parentSku, "SKU0");
  assert.equal(d.next, "c48");
  assert.equal(d.total, 100);
  assert.equal(d.size, 48);
  assert.equal(d.soDong, 48);
  assert.equal(d.soKhongDocDuoc, 0);
  assert.equal(d.soThieuKhoaSku, 0);
  assert.ok(d.pageInfo.length <= 300 && /cursor/.test(d.pageInfo));
});

test("B1 live trang kế: gửi cursor + ĐÚNG cỡ đã lưu (không thử lại cỡ), một request; trang cuối → next null", async () => {
  datLai(); moTabShop();
  api.live = dsSp(100);
  let r = await trang({ list: "live", cursor: "c48", size: 48 });
  assert.equal(api.fetchLog.length, 1);
  assert.match(api.fetchLog[0].url, /cursor=c48/);
  assert.equal(r.kq[0].data.items.length, 48);
  assert.equal(r.kq[0].data.next, "c96");

  api.fetchLog.length = 0;
  r = await trang({ list: "live", cursor: "c96", size: 48 });
  assert.equal(r.kq[0].data.items.length, 4);
  assert.equal(r.kq[0].data.next, null, "cursor rỗng = hết danh sách");
});

test("B1 live: trang đầu bị Shopee từ chối cỡ 48 → thử cỡ 12 đúng MỘT lần (2 request) và trả size 12; trang sau (có size) KHÔNG thử lại", async () => {
  datLai(); moTabShop();
  api.live = dsSp(30);
  api.tuChoiCo = [48];
  const { kq } = await trang({ list: "live", cursor: null });
  assert.equal(api.fetchLog.length, 2);
  assert.match(api.fetchLog[0].url, /page_size=48/);
  assert.match(api.fetchLog[1].url, /page_size=12/);
  assert.equal(kq[0].data.ok, true);
  assert.equal(kq[0].data.size, 12);
  assert.equal(kq[0].data.items.length, 12);

  // Trang sau mà bị từ chối (con trỏ hỏng) → KHÔNG thử cỡ khác.
  api.fetchLog.length = 0;
  api.codeKhiCoCursor = 5;
  const r2 = await trang({ list: "live", cursor: "c12", size: 12 });
  assert.equal(api.fetchLog.length, 1, "trang sau chỉ một request");
  assert.equal(r2.kq[0].data.loai, "con-tro");
});

test("B1 live: mọi cỡ đều bị từ chối ở trang ĐẦU → khac (không phải con-tro), hai request", async () => {
  datLai(); moTabShop();
  api.live = dsSp(5);
  api.tuChoiCo = [48, 12];
  const { kq } = await trang({ list: "live", cursor: null });
  assert.equal(api.fetchLog.length, 2);
  assert.equal(kq[0].data.ok, false);
  assert.equal(kq[0].data.loai, "khac");
});

test("B1 live: shop 0 SP (products vắng khoá + total 0) → ok, items rỗng, next null; SP không đọc được id và thiếu khoá SKU được ĐẾM", async () => {
  datLai(); moTabShop();
  globalThis.fetch = async (url) => ({ ok: true, status: 200, url, redirected: false, json: async () => ({ code: 0, data: { page_info: { total: 0, cursor: "" } } }) });
  let r = await trang({ list: "live", cursor: null });
  assert.equal(r.kq[0].data.ok, true);
  assert.deepEqual(r.kq[0].data.items, []);
  assert.equal(r.kq[0].data.next, null);
  assert.equal(r.kq[0].data.total, 0);

  datLai(); moTabShop();
  api.live = [sp(1), { name: "không id", parent_sku: "Z" }, { id: 77, name: "không khoá sku" }, sp(1)];   // 1 hỏng + 1 thiếu khoá SKU + 1 trùng id
  r = await trang({ list: "live", cursor: null });
  const d = r.kq[0].data;
  assert.equal(d.soDong, 4);
  assert.equal(d.items.length, 2, "trùng id trong trang chỉ giữ một; dòng không đọc được bị bỏ");
  assert.equal(d.soKhongDocDuoc, 1);
  assert.equal(d.soThieuKhoaSku, 1);
});

// ── 2. readProductPage — con-tro ─────────────────────────────────────────────────────────────────────────

test("B1 con-tro: có cursor mà Shopee trả code ≠ 0 / trang rỗng mà còn cursor / cursor lặp lại chính nó → loai con-tro (KHÔNG phải 429/khac)", async () => {
  datLai(); moTabShop();
  api.live = dsSp(100);
  api.codeKhiCoCursor = 7;
  let r = await trang({ list: "live", cursor: "c48", size: 48 });
  assert.equal(r.kq[0].data.ok, false);
  assert.equal(r.kq[0].data.loai, "con-tro");

  datLai(); moTabShop();
  api.live = dsSp(100);
  api.cursorMaTrangRong = true;
  r = await trang({ list: "live", cursor: "c48", size: 48 });
  assert.equal(r.kq[0].data.loai, "con-tro");
  assert.match(r.kq[0].data.error, /trang rỗng/);

  datLai(); moTabShop();
  api.live = dsSp(100);
  api.cursorLap = true;
  r = await trang({ list: "live", cursor: "c48", size: 48 });
  assert.equal(r.kq[0].data.loai, "con-tro");
  assert.match(r.kq[0].data.error, /lặp/);
});

test("B3 + C6 con-tro: trang CÓ cursor mà page_info.cursor CÓ MẶT nhưng sai kiểu (số / object / mảng / boolean) hoặc products không phải mảng → con-tro, KHÔNG next null (không coi là hết danh sách)", async () => {
  const ca = [
    ["cursor là số", { products: [sp(1)], page_info: { total: 100, cursor: 123 } }, /cursor có mà không phải chuỗi \(kiểu number\)/],
    ["cursor là object", { products: [sp(1)], page_info: { total: 100, cursor: { a: 1 } } }, /cursor có mà không phải chuỗi \(kiểu object\)/],
    ["cursor là mảng", { products: [sp(1)], page_info: { total: 100, cursor: ["c1"] } }, /cursor có mà không phải chuỗi \(kiểu mảng\)/],
    ["cursor là boolean", { products: [sp(1)], page_info: { total: 100, cursor: true } }, /cursor có mà không phải chuỗi \(kiểu boolean\)/],
    ["products null", { products: null, page_info: { total: 100, cursor: "" } }, /products không phải mảng/],
    ["products thiếu", { page_info: { total: 100, cursor: "" } }, /products không phải mảng/],
    ["products là object", { products: { a: 1 }, page_info: { total: 100, cursor: "" } }, /products không phải mảng/],
  ];
  for (const [ten, raw, mau] of ca) {
    datLai(); moTabShop();
    api.live = dsSp(100);
    api.trangSauRaw = raw;
    const r = await trang({ list: "live", cursor: "c48", size: 48 });
    assert.equal(r.kq[0].data.ok, false, ten);
    assert.equal(r.kq[0].data.loai, "con-tro", ten);
    assert.match(r.kq[0].data.error, mau, ten);
    assert.equal(r.kq[0].data.next, undefined, ten + ": không được có next (null = hết danh sách)");
  }
});

test("C6 trang CÓ cursor mà page_info.cursor là null / thiếu / \"\" / thiếu page_info → HẾT danh sách (next null, ok) — như core cũ; phần cụt do C# (xác nhận trang 1 + đếm id so với total) lo", async () => {
  const ca = [
    ["cursor null", { products: [sp(1)], page_info: { total: 100, cursor: null } }],
    ["thiếu cursor", { products: [sp(1)], page_info: { total: 100 } }],
    ["cursor rỗng", { products: [sp(1)], page_info: { total: 100, cursor: "" } }],
    ["thiếu page_info", { products: [sp(1)] }],
  ];
  for (const [ten, raw] of ca) {
    datLai(); moTabShop();
    api.live = dsSp(100);
    api.trangSauRaw = raw;
    const r = await trang({ list: "live", cursor: "c48", size: 48 });
    assert.equal(r.kq[0].data.ok, true, ten);
    assert.equal(r.kq[0].data.next, null, ten + ": hết danh sách");
    assert.equal(r.kq[0].data.items.length, 1, ten);
  }
});

test("C6 trang ĐẦU cũng bắt cursor sai kiểu (số / object) là con-tro — không im lặng coi là hết danh sách ngay từ trang 1", async () => {
  for (const cur of [123, { a: 1 }]) {
    datLai(); moTabShop();
    globalThis.fetch = async (url) => ({ ok: true, status: 200, url, redirected: false, json: async () => ({ code: 0, data: { products: [sp(1)], page_info: { total: 100, cursor: cur } } }) });
    const r = await trang({ list: "live", cursor: null });
    assert.equal(r.kq[0].data.ok, false, JSON.stringify(cur));
    assert.equal(r.kq[0].data.loai, "con-tro", JSON.stringify(cur));
    assert.equal(r.kq[0].data.next, undefined);
  }
});

test("B3 con-tro: trang ĐẦU (không cursor) giữ hành vi cũ — products null + total 0 = danh sách rỗng hợp lệ, KHÔNG phải con-tro", async () => {
  datLai(); moTabShop();
  globalThis.fetch = async (url) => ({ ok: true, status: 200, url, redirected: false, json: async () => ({ code: 0, data: { products: null, page_info: { total: 0, cursor: "" } } }) });
  const r = await trang({ list: "live", cursor: null });
  assert.equal(r.kq[0].data.ok, true);
  assert.deepEqual(r.kq[0].data.items, []);
  assert.equal(r.kq[0].data.next, null);
});

test("B1 con-tro: chặn thắng con-tro — cursor + 429 → 429; cursor + chuyển trang đăng nhập → dang-nhap", async () => {
  datLai(); moTabShop();
  api.live = dsSp(100);
  api.cheDo = "429";
  let r = await trang({ list: "live", cursor: "c48", size: 48 });
  assert.equal(r.kq[0].data.loai, "429");
  datLai(); moTabShop();
  api.cheDo = "opaqueredirect";
  r = await trang({ list: "live", cursor: "c48", size: 48 });
  assert.equal(r.kq[0].data.loai, "dang-nhap");
});

// ── 3. readProductPage — draft ───────────────────────────────────────────────────────────────────────────

test("B1 draft: trang 1 xin 48, trang đủ thì next = page+1; trang NGẮN → next null (luật trang ngắn như core); trang rỗng → next null", async () => {
  datLai(); moTabShop();
  api.draft = dsSp(100, 5000);
  let r = await trang({ list: "draft", page: 1 });
  assert.equal(api.fetchLog.length, 1);
  assert.match(api.fetchLog[0].url, /get_draft_product_list\?/);
  assert.match(api.fetchLog[0].url, /page_number=1/);
  assert.match(api.fetchLog[0].url, /page_size=48/);
  assert.match(api.fetchLog[0].url, /qc_status=all/);
  assert.equal(r.kq[0].data.items.length, 48);
  assert.equal(r.kq[0].data.items[0].status, "draft");
  assert.equal(r.kq[0].data.next, 2);
  assert.equal(r.kq[0].data.size, 48);

  r = await trang({ list: "draft", page: 3, size: 48 });
  assert.equal(r.kq[0].data.items.length, 4);
  assert.equal(r.kq[0].data.next, null);

  r = await trang({ list: "draft", page: 9, size: 48 });
  assert.deepEqual(r.kq[0].data.items, []);
  assert.equal(r.kq[0].data.next, null);
});

test("B1 draft: Shopee tự giảm cỡ (xin 48 trả 20, total 45) → size trả về = 20, next = 2; trang 2 (size 20) đủ → next 3; trang 3 ngắn → null", async () => {
  datLai(); moTabShop();
  api.draft = dsSp(45, 5000);
  api.tuGiamDraft = 20;
  let r = await trang({ list: "draft", page: 1 });
  assert.equal(r.kq[0].data.size, 20);
  assert.equal(r.kq[0].data.items.length, 20);
  assert.equal(r.kq[0].data.next, 2);
  r = await trang({ list: "draft", page: 2, size: 20 });
  assert.equal(r.kq[0].data.next, 3);
  r = await trang({ list: "draft", page: 3, size: 20 });
  assert.equal(r.kq[0].data.items.length, 5);
  assert.equal(r.kq[0].data.next, null);
});

test("B1 draft: trang 1 cỡ 48 bị từ chối → thử cỡ 20 (2 request); trang > 1 mà code ≠ 0 → con-tro", async () => {
  datLai(); moTabShop();
  api.draft = dsSp(30, 5000);
  api.tuChoiCo = [48];
  let r = await trang({ list: "draft", page: 1 });
  assert.equal(api.fetchLog.length, 2);
  assert.match(api.fetchLog[1].url, /page_size=20/);
  assert.equal(r.kq[0].data.size, 20);

  datLai(); moTabShop();
  api.draft = dsSp(100, 5000);
  api.codeKhiTrangSau = 9;
  r = await trang({ list: "draft", page: 2, size: 48 });
  assert.equal(r.kq[0].data.loai, "con-tro");
});

// ── 4. Lỗi mọi loại — gói ok:false kèm loai + token, KHÔNG error, đúng MỘT gói ──────────────────────────────

for (const [cheDo, loai] of [["429", "429"], ["403", "403"], ["418", "chan-bot"], ["chan-bot-json", "chan-bot"], ["redirect-verify", "captcha"], ["opaqueredirect", "dang-nhap"], ["code-login", "dang-nhap"], ["html", "khac"], ["500", "khac"]]) {
  test(`readProductPage ${cheDo}: ĐÚNG MỘT gói productPage {ok:false, loai:"${loai}"} kèm token, KHÔNG error/captcha, không trả items`, async () => {
    datLai(); moTabShop();
    api.live = dsSp(10);
    api.cheDo = cheDo;
    const { goi, kq } = await trang({ list: "live", cursor: null, size: 48 }, "tok-l");
    assert.equal(goiSp(goi).length, 1);
    assert.equal(kq[0].token, "tok-l");
    assert.equal(kq[0].data.ok, false);
    assert.equal(kq[0].data.loai, loai);
    assert.ok(kq[0].data.error);
    assert.equal(kq[0].data.items, undefined);
    assert.equal(api.fetchLog.length, 1, "lỗi chặn thì KHÔNG thử lại / không gọi thêm");
  });
}

test("tab: mất tab / ngoài seller / captcha / chưa đăng nhập / không cookie SPC_CDS → gói lỗi đúng loai, KHÔNG request nào, mọi lệnh (shop/trang/kiểm)", async () => {
  const cacCa = [
    ["mat-tab", () => {}, null],
    ["ngoai-seller", () => moTabShop("https://accounts.shopee.vn/seller/login"), null],
    ["captcha", () => moTabShop("https://banhang.shopee.vn/verify/traffic?redirect=x"), null],
    ["dang-nhap", () => moTabShop("https://banhang.shopee.vn/account/signin?next=%2F"), null],
    ["dang-nhap", () => { moTabShop(); chrome.cookies.get = async () => null; }, null],
  ];
  for (const [loai, dung] of cacCa) {
    for (const [kind, chay] of [
      ["productShop", () => ps.doReadSyncShop({ action: "readSyncShop", token: "t" })],
      ["productPage", () => ps.doReadProductPage({ action: "readProductPage", token: "t", list: "live", cursor: null })],
      ["productCheck", () => ps.doCheckProduct({ action: "checkProduct", token: "t", itemId: 1, isDraft: false })],
    ]) {
      datLai(); dung();
      await chay();
      const goi = b.lay();
      khongError(goi);
      assert.equal(goiSp(goi).length, 1, `${kind}/${loai}`);
      assert.equal(goiSp(goi)[0].kind, kind);
      assert.equal(goiSp(goi)[0].data.loai, loai, `${kind}/${loai}`);
      assert.equal(api.fetchLog.length, 0, `${kind}/${loai}: không được gọi request nào`);
    }
  }
  datLai(); ctx.shopTabId = 99;   // id không tồn tại
  await ps.doReadProductPage({ action: "readProductPage", token: "t", list: "live", cursor: null });
  assert.equal(kqKind(b.lay(), "productPage")[0].data.loai, "mat-tab");
});

test("mất tab: câu lỗi là LOI_MAT_TAB_SHOP (mất ngữ cảnh tab shop sau khi service worker dựng lại)", async () => {
  datLai();
  const { kq } = await trang({ list: "live", cursor: null });
  assert.match(kq[0].data.error, /mất ngữ cảnh tab shop/);
});

test("executeScript ném (tab bị discard…) → vẫn là gói productPage, KHÔNG error và KHÔNG ném ra ngoài handler", async () => {
  datLai(); moTabShop();
  chayTrang.loiKhiFunc = "Cannot access contents of the page. Extension manifest must request permission";
  let r = await trang({ list: "live", cursor: null });
  assert.equal(r.kq[0].data.loai, "mat-tab");
  datLai(); moTabShop();
  chayTrang.loiKhiFunc = "lỗi lạ";
  r = await trang({ list: "live", cursor: null });
  assert.equal(r.kq[0].data.loai, "khac");
});

test("lệnh thiếu token → không gửi error (chỉ progress), không đụng trang — cả ba lệnh", async () => {
  datLai(); moTabShop();
  await ps.doReadProductPage({ action: "readProductPage", list: "live" });
  await ps.doCheckProduct({ action: "checkProduct", itemId: 5 });
  await ps.doReadSyncShop({ action: "readSyncShop" });
  const goi = b.lay();
  khongError(goi);
  assert.deepEqual(goiSp(goi), []);
  assert.equal(api.fetchLog.length, 0);
});

test("list lạ → gói lỗi khac (không im lặng: C# đang chờ), không request", async () => {
  datLai(); moTabShop();
  const r = await trang({ list: "xyz" });
  assert.equal(r.kq[0].data.loai, "khac");
  assert.equal(api.fetchLog.length, 0);
});

// ── 5. Quá giờ + huỷ ─────────────────────────────────────────────────────────────────────────────────────

test("quá giờ: request treo → abort request đang chạy, KHÔNG gọi thêm request nào, gói loai qua-gio (trang và kiểm: kiểm quá giờ là ton:null)", async () => {
  datLai(); moTabShop();
  api.cheDo = "treo";
  const cu = ps.HAN_DONG_BO.docTrangMs;
  ps.HAN_DONG_BO.docTrangMs = 80;
  try {
    const t0 = Date.now();
    const { kq } = await trang({ list: "live", cursor: null, size: 48 });
    assert.ok(Date.now() - t0 < 1500, "phải dừng theo hạn lệnh, không chờ hạn 30 giây của một request");
    assert.equal(kq[0].data.loai, "qua-gio");
    assert.equal(api.fetchLog.length, 1);
    assert.equal(api.fetchLog[0].signal.aborted, true);
  } finally { ps.HAN_DONG_BO.docTrangMs = cu; }

  datLai(); moTabShop();
  api.cheDo = "treo";
  const cuK = ps.HAN_DONG_BO.kiemMs;
  ps.HAN_DONG_BO.kiemMs = 80;
  try {
    const r = await kiem(1001);
    assert.equal(r.kq[0].data.ok, true);
    assert.equal(r.kq[0].data.ton, null, "hết giờ KHÔNG phải 'không còn'");
    assert.equal(api.fetchLog[0].signal.aborted, true);
  } finally { ps.HAN_DONG_BO.kiemMs = cuK; }
});

test("hạn mỗi request: treo lâu hơn motYeuCauMs → abort + lỗi nói rõ, loai khac (không phải qua-gio tổng)", async () => {
  datLai(); moTabShop();
  const cu = ps.HAN_DONG_BO.motYeuCauMs;
  ps.HAN_DONG_BO.motYeuCauMs = 60;
  try {
    api.cheDo = "treo";
    const { kq } = await trang({ list: "live", cursor: "c1", size: 48 });
    assert.equal(kq[0].data.loai, "khac");
    assert.match(kq[0].data.error, /không có trả lời từ Seller Centre/);
    assert.equal(api.fetchLog[0].signal.aborted, true);
  } finally { ps.HAN_DONG_BO.motYeuCauMs = cu; }
});

test("huỷ: cancelSyncProducts đúng token → abort request đang chạy và lệnh IM LẶNG (không gói, không error) — trang, kiểm và shop", async () => {
  for (const [ten, chay] of [
    ["trang", (t) => ps.doReadProductPage({ action: "readProductPage", token: t, list: "live", cursor: null })],
    ["kiem", (t) => ps.doCheckProduct({ action: "checkProduct", token: t, itemId: 1001, isDraft: false })],
    ["shop", (t) => ps.doReadSyncShop({ action: "readSyncShop", token: t })],
  ]) {
    datLai(); moTabShop();
    api.cheDo = "treo";
    const lenh = chay("tok-huy");
    await nghi(120);
    assert.equal(api.fetchLog.length, 1, ten);
    await ps.doCancelSyncProducts({ action: "cancelSyncProducts", token: "tok-huy" });
    await lenh;
    const goi = b.lay();
    khongError(goi);
    assert.equal(goiSp(goi).length, 0, `${ten}: lệnh đã huỷ không trả gì`);
    assert.equal(api.fetchLog[0].signal.aborted, true, ten);
  }
});

test("huỷ sai token → KHÔNG đụng lệnh đang chạy (vẫn tự kết thúc theo hạn và trả qua-gio)", async () => {
  datLai(); moTabShop();
  api.cheDo = "treo";
  const cu = ps.HAN_DONG_BO.docTrangMs;
  ps.HAN_DONG_BO.docTrangMs = 200;
  try {
    const lenh = ps.doReadProductPage({ action: "readProductPage", token: "tok-that", list: "live", cursor: null, size: 48 });
    await nghi(60);
    await ps.doCancelSyncProducts({ action: "cancelSyncProducts", token: "tok-khac" });
    assert.equal(api.fetchLog[0].signal.aborted, false, "token khác không được abort lệnh này");
    await lenh;
    const kq = kqKind(b.lay(), "productPage")[0];
    assert.equal(kq.token, "tok-that");
    assert.equal(kq.data.loai, "qua-gio");
  } finally { ps.HAN_DONG_BO.docTrangMs = cu; }
});

test("lệnh mới (token mới) thay lệnh cũ: lệnh cũ im lặng, gói kết quả mang đúng token mới", async () => {
  datLai(); moTabShop();
  api.live = dsSp(5);
  api.cheDo = "treo";
  const cu = ps.doReadProductPage({ action: "readProductPage", token: "tok-cu", list: "live", cursor: null, size: 48 });
  await nghi(100);
  api.cheDo = "ok";
  await ps.doReadProductPage({ action: "readProductPage", token: "tok-moi", list: "live", cursor: null, size: 48 });
  await cu;
  const goi = b.lay();
  khongError(goi);
  assert.deepEqual(kqKind(goi, "productPage").map((m) => m.token), ["tok-moi"], "KHÔNG được có gói nào mang token cũ");
  assert.equal(kqKind(goi, "productPage")[0].data.ok, true);
});

// ── 6. checkProduct ──────────────────────────────────────────────────────────────────────────────────────

test("B1 checkProduct: MỘT GET get_product_info đúng url (product_id, is_draft, SPC_CDS) → ton true khi code 0 + product_info", async () => {
  datLai(); moTabShop();
  api.conTai = new Set([1001]);
  const { goi, kq } = await kiem(1001, false);
  assert.equal(api.fetchLog.length, 1);
  assert.equal(api.fetchLog[0].method, "GET");
  assert.match(api.fetchLog[0].url, /get_product_info\?product_id=1001&is_draft=false&SPC_CDS=CDS-XYZ/);
  assert.equal(goiSp(goi).length, 1);
  assert.equal(kq[0].token, "tok-k");
  assert.deepEqual(kq[0].data, { ok: true, ton: true, code: 0 });

  api.fetchLog.length = 0;
  await kiem(1001, true);
  assert.match(api.fetchLog[0].url, /is_draft=true/);
});

test("B1 checkProduct: HTTP 200 + code số ≠ 0 → ton false; code 0 không có product_info → ton null; HTTP 500 / HTML / JSON lạ → ton null (không bao giờ ném)", async () => {
  datLai(); moTabShop();
  let r = await kiem(2002);   // không có trong conTai ⇒ code 4
  assert.deepEqual(r.kq[0].data, { ok: true, ton: false, code: 4 });

  datLai(); moTabShop();
  api.conTai = new Set([2002]); api.infoKhongCoInfo = true;
  r = await kiem(2002);
  assert.equal(r.kq[0].data.ton, null);
  assert.equal(r.kq[0].data.ok, true);

  datLai(); moTabShop();
  api.infoLoiHttp = 500;
  r = await kiem(2002);
  assert.equal(r.kq[0].data.ton, null);

  datLai(); moTabShop();
  api.cheDo = "html";
  r = await kiem(2002);
  assert.equal(r.kq[0].data.ton, null);
  assert.equal(r.kq[0].data.ok, true);

  datLai(); moTabShop();
  api.infoLoiHttp = 404;
  r = await kiem(2002);
  assert.equal(r.kq[0].data.ton, null, "HTTP ≠ 200 KHÔNG BAO GIỜ là 'không còn'");
});

for (const [cheDo, loai] of [["429", "429"], ["403", "403"], ["418", "chan-bot"], ["code-login", "dang-nhap"], ["redirect-verify", "captcha"], ["chan-bot-json", "chan-bot"]]) {
  test(`B1 checkProduct ${cheDo}: loại chặn / chưa đăng nhập KHÔNG bị nuốt thành ton:null — gói {ok:false, loai:"${loai}"} để C# phanh`, async () => {
    datLai(); moTabShop();
    api.cheDo = cheDo;
    const { kq } = await kiem(1001);
    assert.equal(kq.length, 1);
    assert.equal(kq[0].data.ok, false);
    assert.equal(kq[0].data.loai, loai);
  });
}

test("B1 checkProduct: itemId rác → ton null, không request; ketLuanTonTai thuần khớp hàm trong trang trên cùng bộ ca", async () => {
  datLai(); moTabShop();
  const r = await kiem("abc");
  assert.equal(r.kq[0].data.ton, null);
  assert.equal(api.fetchLog.length, 0);

  const ca = [
    [{ code: 0, data: { product_info: { id: 1 } } }, true],
    [{ code: 0, data: {} }, null],
    [{ code: 0 }, null],
    [{ code: 0, data: { product_info: null } }, null],
    [{ code: 0, data: { product_info: [] } }, null],
    [{ code: 4 }, false],
    [{ code: -1, data: null }, false],
    [{ code: "0" }, null],
    [{}, null], [null, null], [[], null], ["x", null],
  ];
  for (const [json, mong] of ca) {
    assert.equal(ps.ketLuanTonTai(json), mong, JSON.stringify(json));
    // Hàm trong trang: cùng ca đi qua fetch giả → cùng kết luận.
    datLai(); moTabShop();
    globalThis.fetch = async (url) => ({ ok: true, status: 200, url, redirected: false, json: async () => json });
    const k = await kiem(1001);
    assert.equal(k.kq[0].data.ton, mong, "hàm trong trang lệch hàm thuần với " + JSON.stringify(json));
  }
});

test("B1b checkProduct: trangThai = vài trường vô hướng khớp status/delete/draft/unlist/ban; hàm thuần khớp hàm trong trang", async () => {
  const to = "x".repeat(60);
  const nhieu = {};
  for (let i = 0; i < 15; i++) nhieu["status_" + i] = i;
  const ca = [
    [{ id: 1, name: "SP", status: 4, is_deleted: false, unlisted: true, ban_info: "ok", price: 10 }, { status: 4, is_deleted: false, unlisted: true, ban_info: "ok" }],
    [{ status: { a: 1 }, delete_time: [1], draft: null, deleted_at: 17000 }, { deleted_at: 17000 }],   // đối tượng / mảng / null bị bỏ
    [{ status: to, deleted: "x" }, { deleted: "x" }],                                                    // chuỗi dài > 40 bị bỏ
    [{ status: NaN, unlist: Infinity }, null],                                                           // số không hữu hạn bị bỏ
    [{ id: 1, name: "SP" }, null],
    [nhieu, Object.fromEntries(Array.from({ length: 10 }, (_, i) => ["status_" + i, i]))],              // trần 10 khoá
    [null, null], [[], null], ["x", null],
  ];
  for (const [info, mong] of ca) {
    assert.deepEqual(ps.trichTrangThai(info), mong, "thuần: " + JSON.stringify(info));
    datLai(); moTabShop();
    const json = { code: 0, data: { product_info: info } };
    globalThis.fetch = async (url) => ({ ok: true, status: 200, url, redirected: false, json: async () => json });
    const k = await kiem(1001);
    if (info !== null && typeof info === "object" && !Array.isArray(info)) {
      assert.equal(k.kq[0].data.ton, true);
      assert.deepEqual(k.kq[0].data.trangThai ?? null, mong, "trong trang lệch hàm thuần với " + JSON.stringify(info));
    }
  }
  // Không bao giờ mang cả sản phẩm.
  datLai(); moTabShop();
  globalThis.fetch = async (url) => ({ ok: true, status: 200, url, redirected: false, json: async () => ({ code: 0, data: { product_info: { id: 1, name: "bí mật", status: 1 } } }) });
  const g = await kiem(1001);
  assert.equal(JSON.stringify(g.kq[0].data).includes("bí mật"), false);
  // code ≠ 0 / không có product_info → không có khoá trangThai
  datLai(); moTabShop();
  globalThis.fetch = async (url) => ({ ok: true, status: 200, url, redirected: false, json: async () => ({ code: 4 }) });
  assert.equal("trangThai" in (await kiem(1001)).kq[0].data, false);
});

// ── 7. readSyncShop (giữ nguyên hành vi) ─────────────────────────────────────────────────────────────────

test("readSyncShop: đúng MỘT request (shop_info), gói productShop kèm token + shopId + tên, KHÔNG error, KHÔNG nạp danh sách SP", async () => {
  datLai(); moTabShop();
  const goi = await chayShop();
  khongError(goi);
  const sh = goi.filter((m) => m.kind === "productShop");
  assert.equal(sh.length, 1);
  assert.equal(sh[0].token, "tok-s");
  assert.deepEqual(sh[0].data, { ok: true, shopId: 777001, shopName: "shop-a" });
  assert.equal(api.fetchLog.length, 1);
  assert.match(api.fetchLog[0].url, /shop_info/);
});

test("readSyncShop: 429 / treo / HTTP 401 → gói productShop {ok:false, loai}, không bao giờ error", async () => {
  datLai(); moTabShop(); api.cheDo = "429";
  let goi = await chayShop();
  khongError(goi);
  assert.equal(goi.find((m) => m.kind === "productShop").data.loai, "429");

  datLai(); moTabShop(); api.cheDo = "treo";
  const cu = ps.HAN_DONG_BO.docShopMs;
  ps.HAN_DONG_BO.docShopMs = 60;
  try {
    goi = await chayShop();
    khongError(goi);
    assert.equal(goi.find((m) => m.kind === "productShop").data.loai, "qua-gio");
    assert.equal(api.fetchLog[0].signal.aborted, true);
  } finally { ps.HAN_DONG_BO.docShopMs = cu; }

  datLai(); moTabShop();
  globalThis.fetch = async () => ({ ok: false, status: 401, url: GOC_API, redirected: false, json: async () => ({}) });
  goi = await chayShop();
  assert.equal(goi.find((m) => m.kind === "productShop").data.loai, "dang-nhap");
});

test("T9 JSON có `error` là số khác 0 nhưng `code` là số 0 → KHÔNG phải chan-bot, đọc tiếp bình thường", async () => {
  datLai(); moTabShop();
  globalThis.fetch = async (url) => ({ ok: true, status: 200, url, redirected: false, json: async () => ({ code: 0, error: 12345, data: { products: [sp(1)], page_info: { total: 1, cursor: "" } } }) });
  const { kq } = await trang({ list: "live", cursor: null });
  assert.equal(kq[0].data.ok, true);
  assert.equal(kq[0].data.items.length, 1);
});

// ── 8. Hàm thuần ─────────────────────────────────────────────────────────────────────────────────────────

test("phanLoaiUrlTab", () => {
  assert.equal(ps.phanLoaiUrlTab("https://banhang.shopee.vn/portal/sale/order"), null);
  assert.equal(ps.phanLoaiUrlTab("https://banhang.shopee.vn/"), null);
  assert.equal(ps.phanLoaiUrlTab("https://banhang.shopee.vn/verify/traffic?x=1"), "captcha");
  assert.equal(ps.phanLoaiUrlTab("https://banhang.shopee.vn/account/signin"), "dang-nhap");
  assert.equal(ps.phanLoaiUrlTab("https://banhang.shopee.vn/login"), "dang-nhap");
  assert.equal(ps.phanLoaiUrlTab("https://accounts.shopee.vn/seller/login"), "ngoai-seller");
  assert.equal(ps.phanLoaiUrlTab("https://banhang.shopee.vn.evil.example/"), "ngoai-seller");
  assert.equal(ps.phanLoaiUrlTab(""), "mat-tab");
  assert.equal(ps.phanLoaiUrlTab(undefined), "mat-tab");
});

test("phanLoaiLoiDongBo: thứ tự ưu tiên + mọi loại (kể cả con-tro nằm trong danh sách loại hợp lệ)", () => {
  const p = ps.phanLoaiLoiDongBo;
  assert.equal(p({ daHuy: true, quaGio: true, httpStatus: 429 }), "huy");
  assert.equal(p({ quaGio: true, httpStatus: 429 }), "qua-gio");
  assert.equal(p({ httpStatus: 429 }), "429");
  assert.equal(p({ error: "Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút" }), "429");
  assert.equal(p({ httpStatus: 403 }), "403");
  assert.equal(p({ chuyenTrang: "https://banhang.shopee.vn/verify/traffic" }), "captcha");
  assert.equal(p({ chuyenTrang: "https://banhang.shopee.vn/account/signin" }), "dang-nhap");
  assert.equal(p({ urlCuoi: "https://banhang.shopee.vn/verify/x" }), "captcha");
  assert.equal(p({ httpStatus: 401 }), "dang-nhap");
  assert.equal(p({ error: "shop_info: code=190000001 (not login)" }), "dang-nhap");
  assert.equal(p({ error: "live_all trang 1: chỉ đọc được 3/10 SP khác nhau — dừng, không gửi" }), "doc-thieu");
  assert.equal(p({ error: "Cannot access contents of the page" }), "mat-tab");
  assert.equal(p({ error: "gì đó khác" }), "khac");
  assert.equal(p(null), "khac");
  for (const l of ["429", "403", "captcha", "dang-nhap", "chan-bot", "qua-gio", "mat-tab", "ngoai-seller", "doc-thieu", "khac-shop", "con-tro", "khac"]) assert.ok(ps.LOAI_LOI_DONG_BO.includes(l), l);
  assert.equal(p({ chuyenTrang: "opaqueredirect" }), "dang-nhap");
  assert.equal(p({ chuyenTrang: "https://accounts.shopee.vn/seller/login" }), "dang-nhap");
  assert.equal(p({ httpStatus: 418 }), "chan-bot");
  assert.equal(p({ chanBot: true }), "chan-bot");
  assert.equal(p({ dangNhap: true }), "dang-nhap");
  assert.equal(p({ khacShop: { thay: "1", mong: "2" }, chanBot: true }), "khac-shop");
  assert.equal(p({ quaGio: true, khacShop: { thay: "1", mong: "2" } }), "qua-gio");
});

test("LOAI_CHAN_KHI_KIEM: đúng các loại chặn / đăng nhập (đột biến: bớt một loại là C# không phanh được khi kiểm)", () => {
  assert.deepEqual([...ps.LOAI_CHAN_KHI_KIEM].sort(), ["403", "429", "captcha", "chan-bot", "dang-nhap", "khac-shop"].sort());
});

// ── 9. Lưới tĩnh ─────────────────────────────────────────────────────────────────────────────────────────

const doc = (f) => fs.readFileSync(path.join(GOC, f), "utf8");

test("nguồn flow-product-sync.js: CHỈ GET — không POST/PUT/DELETE, không gọi hàm GHI nào của lõi, không gửi action error, không điều hướng/debugger, KHÔNG còn đọc trọn (runSync / syncProducts)", () => {
  const code = doc("flow-product-sync.js")
    .split("\n").filter((l) => !/^\s*(\/\/|\/\*|\*)/.test(l)).join("\n");   // bỏ dòng chú thích
  assert.doesNotMatch(code, /["']POST["']|["']PUT["']|["']DELETE["']|["']PATCH["']/);
  assert.doesNotMatch(code, /\b(deleteDrafts|publishDrafts|deleteLive|createDeleteSession|createPublishSession|createDeleteLiveSession|attachVideoStep|makePostJson|makeBridgePostJson|syncAndPush|reconfirmDeleteLive|prepareAttachVideo)\b/);
  assert.doesNotMatch(code, /action:\s*["']error["']/);
  assert.doesNotMatch(code, /action:\s*["']captcha["']/);
  assert.doesNotMatch(code, /chrome\.debugger|chrome\.tabs\.(update|create|reload|remove)|trustedClick|ensureDbg/);
  assert.doesNotMatch(code, /runSync|collectLive|collectDrafts|doSyncProducts|syncProducts\b/, "đọc trọn một hơi đã BỎ khỏi extension");
  assert.equal(typeof ps.doSyncProducts, "undefined");
});

test("lõi seller-sync-core.js là BẢN CHÉP NGUYÊN BYTE của workspace/extensions/shopee-seller-sync/sync-core.js (bỏ qua nếu không thấy workspace/)", (t) => {
  const nguon = path.resolve(GOC, "..", "..", "..", "workspace", "extensions", "shopee-seller-sync", "sync-core.js");
  if (!fs.existsSync(nguon)) { t.skip("không thấy workspace/ cạnh suite/ — không so byte được"); return; }
  const a = fs.readFileSync(nguon);
  const bb = fs.readFileSync(path.join(GOC, "shared", "seller-sync-core.js"));
  assert.ok(a.equals(bb), "shared/seller-sync-core.js lệch bản nguồn — chép lại NGUYÊN BYTE (cp), đừng sửa tay");
});

test("background.js nối readSyncShop + readProductPage + checkProduct + cancelSyncProducts và KHÔNG còn syncProducts", () => {
  const bg = doc("background.js");
  assert.match(bg, /import \{ doReadSyncShop, doReadProductPage, doCheckProduct, doCancelSyncProducts \} from "\.\/flow-product-sync\.js"/);
  assert.match(bg, /case "readSyncShop":\s*await doReadSyncShop\(cmd\)/);
  assert.match(bg, /case "readProductPage":\s*await doReadProductPage\(cmd\)/);
  assert.match(bg, /case "checkProduct":\s*await doCheckProduct\(cmd\)/);
  assert.match(bg, /case "cancelSyncProducts":\s*await doCancelSyncProducts\(cmd\)/);
  assert.doesNotMatch(bg, /case "syncProducts"/);
  assert.doesNotMatch(bg, /doSyncProducts/);
});
