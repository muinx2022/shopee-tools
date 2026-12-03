// Xoá SP đang bán (flow-product-delete.js) — chạy dưới Node với chrome.* giả. Khoá: id chuẩn hoá, URL cố định, body chỉ product_id_list, kết cục theo phản hồi,
// KHÔNG BAO GIỜ gửi `error`, mọi kết cục là MỘT gói pageData productDelete kèm token, chưa gửi POST khi tab sai / thiếu cookie / id sai; openProductList đi tới URL cố định.
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { dungMoiTruong, batGoi, nap, GOC } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const pd = await nap("flow-product-delete.js");
const { ctx } = b.core;

const TRANG_SHOP = "https://banhang.shopee.vn/portal/sale/order";
const goiXoa = () => b.goi.filter((m) => m.action === "pageData" && m.kind === "productDelete");
const phanHoi = { status: 200, json: { code: 0, message: "ok" }, nem: null };
const posts = [];

function datLai(url = TRANG_SHOP) {
  st.datLai();
  b.lay();
  posts.length = 0;
  Object.assign(phanHoi, { status: 200, json: { code: 0, message: "ok" }, nem: null });
  st.them(5, url);
  ctx.shopTabId = 5;
  chrome.cookies.get = async ({ name }) => (name === "SPC_CDS" ? { value: st.cds } : null);
  chrome.scripting.executeScript = async ({ target, world, func, args }) => {
    assert.equal(world, "MAIN", "POST xoá phải chạy ở world MAIN (header chống bot của trang)");
    globalThis.localStorage = { getItem: (k) => (k === "sc-fe-ver" ? "v1" : null) };
    globalThis.sessionStorage = { getItem: () => null };
    globalThis.window = globalThis;
    globalThis.fetch = async (url, init) => {
      posts.push({ url, init });
      if (phanHoi.nem) throw new Error(phanHoi.nem);
      return { status: phanHoi.status, json: async () => phanHoi.json };
    };
    return [{ result: await func(...args) }];
  };
}

test("chuanHoaIdXoa: chỉ nhận 1..20 số nguyên dương không trùng", () => {
  assert.deepEqual(pd.chuanHoaIdXoa([1, 2, 3]), [1, 2, 3]);
  assert.equal(pd.chuanHoaIdXoa([]), null);
  assert.equal(pd.chuanHoaIdXoa(null), null);
  assert.equal(pd.chuanHoaIdXoa([1, 1]), null);
  assert.equal(pd.chuanHoaIdXoa([0]), null);
  assert.equal(pd.chuanHoaIdXoa([-5]), null);
  assert.equal(pd.chuanHoaIdXoa(["1"]), null);
  assert.equal(pd.chuanHoaIdXoa([1.5]), null);
  assert.equal(pd.chuanHoaIdXoa(Array.from({ length: 21 }, (_, i) => i + 1)), null);
  assert.equal(pd.chuanHoaIdXoa(Array.from({ length: 20 }, (_, i) => i + 1)).length, 20);
});

test("phanLoaiPhanHoiXoa: ok / tu-choi / khong-ro", () => {
  assert.equal(pd.phanLoaiPhanHoiXoa(200, { code: 0 }).ketCuc, "ok");
  assert.equal(pd.phanLoaiPhanHoiXoa(200, { error: 0 }).ketCuc, "ok");
  assert.equal(pd.phanLoaiPhanHoiXoa(200, { code: 5, message: "x" }).ketCuc, "tu-choi");
  assert.equal(pd.phanLoaiPhanHoiXoa(200, { error: 90309999 }).ketCuc, "tu-choi");
  assert.equal(pd.phanLoaiPhanHoiXoa(429, {}).ketCuc, "tu-choi");
  assert.equal(pd.phanLoaiPhanHoiXoa(403, {}).ketCuc, "tu-choi");
  assert.equal(pd.phanLoaiPhanHoiXoa(500, {}).ketCuc, "khong-ro");
  assert.equal(pd.phanLoaiPhanHoiXoa(200, null).ketCuc, "khong-ro");
  assert.equal(pd.phanLoaiPhanHoiXoa(200, { message: "gì đó" }).ketCuc, "khong-ro");
  // Lỗi theo id: đọc được hết id (và code === 0 tường minh) ⇒ mot-phan kèm id lỗi; còn lại khong-ro (bảo thủ — cả lô có thể đã xoá).
  const mp = pd.phanLoaiPhanHoiXoa(200, { code: 0, data: { failed_ids: [1, { item_id: 7 }] } });
  assert.equal(mp.ketCuc, "mot-phan");
  assert.deepEqual(mp.loiIds, [1, 7]);
  assert.equal(pd.phanLoaiPhanHoiXoa(200, { code: 0, data: { failed_ids: [1, { message: "x" }] } }).ketCuc, "khong-ro");   // một phần tử không đọc được id
  assert.equal(pd.phanLoaiPhanHoiXoa(200, { code: 0, errors: ["lỗi gì đó"] }).ketCuc, "khong-ro");
  assert.equal(pd.phanLoaiPhanHoiXoa(200, { code: 0, failed_ids: [3, 3] }).ketCuc, "khong-ro");                               // trùng
  assert.equal(pd.phanLoaiPhanHoiXoa(200, { message: "x", failed_ids: [3] }).ketCuc, "khong-ro");                              // không có code === 0 tường minh
});

test("lệnh hợp lệ: đúng MỘT POST, URL cố định, body chỉ product_id_list, kết cục ok", async () => {
  datLai();
  await pd.doDeleteLiveItems({ action: "deleteLiveItems", token: "t1", ids: [11, 22] });
  assert.equal(posts.length, 1);
  const u = new URL(posts[0].url);
  assert.equal(u.origin + u.pathname, "https://banhang.shopee.vn/api/v3/product/delete_product/");
  assert.equal(u.searchParams.get("SPC_CDS"), st.cds);
  assert.equal(posts[0].init.method, "POST");
  assert.deepEqual(JSON.parse(posts[0].init.body), { product_id_list: [11, 22] });
  assert.equal(posts[0].init.headers["caller-source"], "local_pc");
  assert.equal(posts[0].init.headers["sc-fe-ver"], "v1");
  const g = goiXoa();
  assert.equal(g.length, 1);
  assert.equal(g[0].token, "t1");
  assert.deepEqual({ ok: g[0].data.ok, ketCuc: g[0].data.ketCuc }, { ok: true, ketCuc: "ok" });
  assert.ok(!b.goi.some((m) => m.action === "error"));
});

test("Shopee từ chối rõ (code != 0) ⇒ tu-choi; mạng rớt giữa chừng ⇒ khong-ro (KHÔNG phải chưa xoá)", async () => {
  datLai();
  phanHoi.json = { code: 7, message: "no" };
  await pd.doDeleteLiveItems({ token: "t2", ids: [1] });
  assert.equal(goiXoa()[0].data.ketCuc, "tu-choi");
  b.lay();
  phanHoi.nem = "mạng rớt";
  await pd.doDeleteLiveItems({ token: "t3", ids: [1] });
  assert.equal(goiXoa()[0].data.ketCuc, "khong-ro");
  assert.ok(!b.goi.some((m) => m.action === "error"));
});

test("chưa gửi POST khi id sai / thiếu token / tab ngoài seller / tab /verify / thiếu cookie", async () => {
  datLai();
  await pd.doDeleteLiveItems({ token: "t4", ids: [1, 1] });
  assert.equal(posts.length, 0);
  assert.equal(goiXoa()[0].data.ok, false);

  datLai("https://accounts.shopee.vn/x");
  await pd.doDeleteLiveItems({ token: "t5", ids: [1] });
  assert.equal(posts.length, 0);
  assert.equal(goiXoa()[0].data.ok, false);

  datLai("https://banhang.shopee.vn/verify/traffic");
  await pd.doDeleteLiveItems({ token: "t6", ids: [1] });
  assert.equal(posts.length, 0);
  assert.equal(goiXoa()[0].data.loai, "captcha");

  datLai();
  st.cds = "";
  await pd.doDeleteLiveItems({ token: "t7", ids: [1] });
  assert.equal(posts.length, 0);
  assert.equal(goiXoa()[0].data.loai, "dang-nhap");

  datLai();
  b.lay();
  await pd.doDeleteLiveItems({ ids: [1] });
  assert.equal(posts.length, 0);
  assert.equal(goiXoa().length, 0);
  assert.ok(!b.goi.some((m) => m.action === "error"));
});

test("nguồn flow-product-delete.js: không gửi action error, không debugger, chỉ MỘT URL POST cố định và MỘT lần điều hướng (openProductList)", () => {
  const code = fs.readFileSync(path.join(GOC, "flow-product-delete.js"), "utf8").split("\n").filter((l) => !l.trim().startsWith("//")).join("\n");
  assert.doesNotMatch(code, /action:\s*["']error["']/);
  assert.doesNotMatch(code, /chrome\.debugger|chrome\.tabs\.(create|reload|remove)/);
  assert.equal((code.match(/chrome\.tabs\.update/g) || []).length, 1, "chỉ MỘT lần điều hướng: openProductList tới URL cố định");
  assert.match(code, /chrome\.tabs\.update\(tabId, \{ url: URL_DANH_SACH_SP_XOA \}\)/);
  assert.equal((code.match(/method:\s*"POST"/g) || []).length, 1);
  assert.ok((code.match(/delete_product\//g) || []).length >= 1);
  assert.doesNotMatch(code, /mass_product|publish_product/);
});

test("background.js: lệnh deleteLiveItems + openProductList được nối vào switch", () => {
  const bg = fs.readFileSync(path.join(GOC, "background.js"), "utf8");
  assert.match(bg, /case "deleteLiveItems":\s*await doDeleteLiveItems\(cmd\)/);
  assert.match(bg, /case "openProductList":\s*await doOpenProductList\(\)/);
});

test("openProductList: chuyển tab shop sang URL CỐ ĐỊNH (có cờ hash), không nhận URL từ lệnh; tab ngoài seller / verify / login thì không chuyển; không bao giờ gửi error", async () => {
  datLai();
  const cap = [];
  chrome.tabs.update = async (id, props) => { cap.push({ id, props }); return st.tabs[id]; };
  await pd.doOpenProductList({ url: "https://evil.example/" });
  assert.deepEqual(cap, [{ id: 5, props: { url: pd.URL_DANH_SACH_SP_XOA } }]);
  assert.match(pd.URL_DANH_SACH_SP_XOA, /^https:\/\/banhang\.shopee\.vn\/portal\/product\/list\/live\/all#shopee-tools=xoa-sp$/);
  for (const url of ["https://accounts.shopee.vn/x", "https://banhang.shopee.vn/verify/traffic", "https://banhang.shopee.vn/login"]) {
    datLai(url);
    cap.length = 0;
    chrome.tabs.update = async (id, props) => { cap.push({ id, props }); return st.tabs[id]; };
    await pd.doOpenProductList();
    assert.deepEqual(cap, [], url);
  }
  assert.ok(!b.goi.some((m) => m.action === "error"));
});
