// openProductList (flow-product-list.js) — chạy dưới Node với chrome.* giả. Khoá: chuyển tab shop sang URL CỐ ĐỊNH (có cờ hash), không nhận URL từ lệnh, tab ngoài seller / verify / login thì
// không chuyển, KHÔNG BAO GIỜ gửi `error`; và extension Đơn hàng KHÔNG còn đường xoá SP nào (đã bỏ deleteLiveItems — check đơn không tự xoá nữa).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { dungMoiTruong, batGoi, nap, GOC } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const pd = await nap("flow-product-list.js");
const { ctx } = b.core;

const TRANG_SHOP = "https://banhang.shopee.vn/portal/sale/order";

function datLai(url = TRANG_SHOP) {
  st.datLai();
  b.lay();
  st.them(5, url);
  ctx.shopTabId = 5;
}

test("nguồn flow-product-list.js: không gửi action error, không debugger, không POST, chỉ MỘT lần điều hướng (openProductList)", () => {
  const code = fs.readFileSync(path.join(GOC, "flow-product-list.js"), "utf8").split("\n").filter((l) => !l.trim().startsWith("//")).join("\n");
  assert.doesNotMatch(code, /action:\s*["']error["']/);
  assert.doesNotMatch(code, /chrome\.debugger|chrome\.tabs\.(create|reload|remove)/);
  assert.equal((code.match(/chrome\.tabs\.update/g) || []).length, 1, "chỉ MỘT lần điều hướng: openProductList tới URL cố định");
  assert.match(code, /chrome\.tabs\.update\(tabId, \{ url: URL_DANH_SACH_SP_XOA \}\)/);
  assert.doesNotMatch(code, /POST|delete_product|fetch\(/);
});

test("background.js: có openProductList; KHÔNG còn deleteLiveItems và file flow-product-delete.js đã bỏ", () => {
  const bg = fs.readFileSync(path.join(GOC, "background.js"), "utf8");
  assert.match(bg, /case "openProductList":\s*await doOpenProductList\(\)/);
  assert.doesNotMatch(bg, /case "deleteLiveItems"/);
  assert.equal(fs.existsSync(path.join(GOC, "flow-product-delete.js")), false);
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
