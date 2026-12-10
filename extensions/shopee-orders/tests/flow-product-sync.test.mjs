// `readSyncShop` (flow-product-sync.js) — chạy dưới Node với chrome.* giả + một Seller Centre giả (fetch). Sau 10/12/2026 file này CHỈ còn lệnh đọc `shop_info` cho "Mở shop" / xác minh shop
// (đọc dần danh sách SP `readProductPage` / `checkProduct` / `cancelSyncProducts` đã bỏ khỏi check đơn — plans/2026-12-10-bo-dong-bo-sp-khoi-check-don.md). Mỗi test khoá một ĐỘT BIẾN có thể
// xảy ra ở production: gửi `error` (fault chặng của lần kế), POST ra ngoài, không kẹp hạn, không huỷ request đang chạy, gói của lệnh cũ lọt sang lệnh mới…
// Chạy: node --test "extensions/shopee-orders/tests/*.test.mjs" (từ gốc repo).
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

// ── Seller Centre giả ────────────────────────────────────────────────────────────────────────────────────
const api = {
  shopId: 777001, ten: "shop-a",
  cheDo: "ok",         // "ok" | "429" | "403" | "418" | "treo" | "redirect-verify" | "html" | "code-login" | "opaqueredirect" | "500" | "chan-bot-json"
  fetchLog: [],        // { url, method, signal, redirect }
};
function datLaiApi() {
  Object.assign(api, { shopId: 777001, ten: "shop-a", cheDo: "ok" });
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
    if (u.pathname === "/api/selleraccount/shop_info/") return tra(200, { code: 0, data: { shop_id: api.shopId, name: api.ten } });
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

/** Gói pageData productShop đã gửi (không tính progress). */
const goiSp = (goi) => goi.filter((m) => m.action === "pageData" && /^product/.test(String(m.kind)));
/** Ràng buộc (1): bước này KHÔNG BAO GIỜ gửi `error` / `captcha` (captcha cũng là tín hiệu fault chặng khác). */
function khongError(goi) {
  assert.deepEqual(goi.filter((m) => m.action === "error" || m.action === "captcha"), [], "bước đọc shop không được gửi error/captcha");
}
async function chayShop(token = "tok-s") {
  await ps.doReadSyncShop({ action: "readSyncShop", token });
  return b.lay();
}

// ── 1. readSyncShop ──────────────────────────────────────────────────────────────────────────────────────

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

for (const [cheDo, loai] of [["429", "429"], ["403", "403"], ["418", "chan-bot"], ["chan-bot-json", "chan-bot"], ["redirect-verify", "captcha"], ["opaqueredirect", "dang-nhap"], ["code-login", "dang-nhap"], ["html", "khac"], ["500", "khac"]]) {
  test(`readSyncShop ${cheDo}: ĐÚNG MỘT gói productShop {ok:false, loai:"${loai}"} kèm token, KHÔNG error/captcha`, async () => {
    datLai(); moTabShop();
    api.cheDo = cheDo;
    const goi = await chayShop("tok-l");
    khongError(goi);
    assert.equal(goiSp(goi).length, 1);
    const kq = goiSp(goi)[0];
    assert.equal(kq.kind, "productShop");
    assert.equal(kq.token, "tok-l");
    assert.equal(kq.data.ok, false);
    assert.equal(kq.data.loai, loai);
    assert.ok(kq.data.error);
    assert.equal(api.fetchLog.length, 1, "lỗi chặn thì KHÔNG thử lại / không gọi thêm");
  });
}

test("readSyncShop: HTTP 401 → dang-nhap; treo → qua-gio (abort request đang chạy)", async () => {
  datLai(); moTabShop(); api.cheDo = "treo";
  const cu = ps.HAN_DONG_BO.docShopMs;
  ps.HAN_DONG_BO.docShopMs = 60;
  try {
    const t0 = Date.now();
    const goi = await chayShop();
    khongError(goi);
    assert.ok(Date.now() - t0 < 1500, "phải dừng theo hạn lệnh, không chờ hạn 30 giây của một request");
    assert.equal(goi.find((m) => m.kind === "productShop").data.loai, "qua-gio");
    assert.equal(api.fetchLog.length, 1);
    assert.equal(api.fetchLog[0].signal.aborted, true);
  } finally { ps.HAN_DONG_BO.docShopMs = cu; }

  datLai(); moTabShop();
  globalThis.fetch = async () => ({ ok: false, status: 401, url: GOC_API, redirected: false, json: async () => ({}) });
  const goi = await chayShop();
  assert.equal(goi.find((m) => m.kind === "productShop").data.loai, "dang-nhap");
});

test("tab: mất tab / ngoài seller / captcha / chưa đăng nhập / không cookie SPC_CDS → gói lỗi đúng loai, KHÔNG request nào", async () => {
  const cacCa = [
    ["mat-tab", () => {}],
    ["ngoai-seller", () => moTabShop("https://accounts.shopee.vn/seller/login")],
    ["captcha", () => moTabShop("https://banhang.shopee.vn/verify/traffic?redirect=x")],
    ["dang-nhap", () => moTabShop("https://banhang.shopee.vn/account/signin?next=%2F")],
    ["dang-nhap", () => { moTabShop(); chrome.cookies.get = async () => null; }],
  ];
  for (const [loai, dung] of cacCa) {
    datLai(); dung();
    const goi = await chayShop("t");
    khongError(goi);
    assert.equal(goiSp(goi).length, 1, loai);
    assert.equal(goiSp(goi)[0].kind, "productShop");
    assert.equal(goiSp(goi)[0].data.loai, loai, loai);
    assert.equal(api.fetchLog.length, 0, `${loai}: không được gọi request nào`);
  }
  datLai(); ctx.shopTabId = 99;   // id không tồn tại
  assert.equal(goiSp(await chayShop("t"))[0].data.loai, "mat-tab");
});

test("mất tab: câu lỗi là LOI_MAT_TAB_SHOP (mất ngữ cảnh tab shop sau khi service worker dựng lại)", async () => {
  datLai();
  const goi = await chayShop();
  assert.match(goiSp(goi)[0].data.error, /mất ngữ cảnh tab shop/);
});

test("executeScript ném (tab bị discard…) → vẫn là gói productShop, KHÔNG error và KHÔNG ném ra ngoài handler", async () => {
  datLai(); moTabShop();
  chayTrang.loiKhiFunc = "Cannot access contents of the page. Extension manifest must request permission";
  let goi = await chayShop();
  khongError(goi);
  assert.equal(goiSp(goi)[0].data.loai, "mat-tab");
  datLai(); moTabShop();
  chayTrang.loiKhiFunc = "lỗi lạ";
  goi = await chayShop();
  assert.equal(goiSp(goi)[0].data.loai, "khac");
});

test("lệnh thiếu token → không gửi error (chỉ progress), không đụng trang", async () => {
  datLai(); moTabShop();
  await ps.doReadSyncShop({ action: "readSyncShop" });
  const goi = b.lay();
  khongError(goi);
  assert.deepEqual(goiSp(goi), []);
  assert.equal(api.fetchLog.length, 0);
});

test("lệnh mới (token mới) thay lệnh cũ: lệnh cũ im lặng, gói kết quả mang đúng token mới", async () => {
  datLai(); moTabShop();
  api.cheDo = "treo";
  const cu = ps.doReadSyncShop({ action: "readSyncShop", token: "tok-cu" });
  await nghi(100);
  api.cheDo = "ok";
  await ps.doReadSyncShop({ action: "readSyncShop", token: "tok-moi" });
  await cu;
  const goi = b.lay();
  khongError(goi);
  assert.deepEqual(goiSp(goi).map((m) => m.token), ["tok-moi"], "KHÔNG được có gói nào mang token cũ");
  assert.equal(goiSp(goi)[0].data.ok, true);
});

test("hạn mỗi request: treo lâu hơn motYeuCauMs → abort + lỗi nói rõ, loai khac (không phải qua-gio tổng)", async () => {
  datLai(); moTabShop();
  const cu = ps.HAN_DONG_BO.motYeuCauMs;
  ps.HAN_DONG_BO.motYeuCauMs = 60;
  try {
    api.cheDo = "treo";
    const goi = await chayShop();
    const kq = goiSp(goi)[0];
    assert.equal(kq.data.loai, "khac");
    assert.match(kq.data.error, /không có trả lời từ Seller Centre/);
    assert.equal(api.fetchLog[0].signal.aborted, true);
  } finally { ps.HAN_DONG_BO.motYeuCauMs = cu; }
});

test("T9 JSON có `error` là số khác 0 nhưng `code` là số 0 → KHÔNG phải chan-bot, đọc tiếp bình thường", async () => {
  datLai(); moTabShop();
  globalThis.fetch = async (url) => ({ ok: true, status: 200, url, redirected: false, json: async () => ({ code: 0, error: 12345, data: { shop_id: 55, name: "x" } }) });
  const goi = await chayShop();
  assert.equal(goiSp(goi)[0].data.ok, true);
  assert.equal(goiSp(goi)[0].data.shopId, 55);
});

test("đã bỏ lệnh đọc dần SP: flow-product-sync.js không còn export doReadProductPage / doCheckProduct / doCancelSyncProducts", () => {
  assert.equal(typeof ps.doReadProductPage, "undefined");
  assert.equal(typeof ps.doCheckProduct, "undefined");
  assert.equal(typeof ps.doCancelSyncProducts, "undefined");
  assert.equal(typeof ps.doReadSyncShop, "function");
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

test("lõi seller-sync-core.js là BẢN CHÉP NGUYÊN BYTE của extensions/shopee-seller-sync/sync-core.js", () => {
  const nguon = path.resolve(GOC, "..", "shopee-seller-sync", "sync-core.js");
  assert.ok(fs.existsSync(nguon), "thiếu extensions/shopee-seller-sync/sync-core.js (nguồn của bản chép)");
  const a = fs.readFileSync(nguon);
  const bb = fs.readFileSync(path.join(GOC, "shared", "seller-sync-core.js"));
  assert.ok(a.equals(bb), "shared/seller-sync-core.js lệch bản nguồn — chép lại NGUYÊN BYTE (cp), đừng sửa tay");
});

test("background.js chỉ nối readSyncShop (không còn readProductPage / checkProduct / cancelSyncProducts / syncProducts)", () => {
  const bg = doc("background.js");
  assert.match(bg, /import \{ doReadSyncShop \} from "\.\/flow-product-sync\.js"/);
  assert.match(bg, /case "readSyncShop":\s*await doReadSyncShop\(cmd\)/);
  assert.doesNotMatch(bg, /case "readProductPage"/);
  assert.doesNotMatch(bg, /case "checkProduct"/);
  assert.doesNotMatch(bg, /case "cancelSyncProducts"/);
  assert.doesNotMatch(bg, /case "syncProducts"/);
  assert.doesNotMatch(bg, /doSyncProducts/);
});
