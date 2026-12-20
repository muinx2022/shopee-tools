// NHÁNH KHÔNG `direct` (tài khoản subaccount) của flow-shop.js phải GIỮ NGUYÊN hành vi — đợt "vào thẳng banhang" chỉ thêm
// một dòng rẽ nhánh ở đầu ba hàm; test này khoá rằng khi không có cờ thì: không đụng shop_info, vẫn lối picker + trusted click,
// vẫn đóng ĐÚNG tab shop (không phải tab picker).
import test from "node:test";
import assert from "node:assert/strict";
import { dungMoiTruong, batGoi, nap } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const shop = await nap("flow-shop.js");
const { ctx } = b.core;

function datLai() {
  st.datLai();
  ctx.listTabId = null; ctx.shopTabId = null;
  b.lay();
}

test("doCloseShopTab() không direct: ĐÓNG tab shop (khác tab picker), picker còn nguyên, shopTabClosed ok:true, không gọi shop_info", async () => {
  datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");   // picker
  st.them(2, "https://banhang.shopee.vn/");               // tab shop
  ctx.listTabId = 1; ctx.shopTabId = 2;
  st.soDongPicker = 1;
  await shop.doCloseShopTab();
  assert.deepEqual(b.lay().map((m) => [m.action, m.ok]), [["shopTabClosed", true]]);
  assert.deepEqual(st.daDong, [2]);
  assert.ok(st.tabs[1]);
  assert.equal(ctx.shopTabId, null);
  assert.deepEqual(st.fetchLog, []);
});

test("doReadShopList() không direct: quét bảng picker (tr[data-row-key]), KHÔNG gọi shop_info", async () => {
  datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1; st.soDongPicker = 1;
  await shop.doReadShopList();
  const pd = b.lay().find((m) => m.action === "pageData");
  assert.equal(pd.kind, "shopList");
  assert.equal(JSON.parse(pd.data)[0].rowKey, "777");
  assert.deepEqual(st.fetchLog, []);
});

test("openShopDetail() không direct: về picker, bấm 'Chi tiết' bằng trusted click rồi theo TAB MỚI; KHÔNG gọi shop_info", async () => {
  datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1; st.soDongPicker = 1;
  let daBam = false;
  st.khiNhanChuot = (type) => { if (type === "mouseReleased" && !daBam) { daBam = true; st.them(3, "https://banhang.shopee.vn/"); } };
  await shop.openShopDetail("777");
  assert.ok(daBam, "phải bấm chuột trusted");
  assert.deepEqual(b.actions(), ["shopOpened"]);
  assert.equal(ctx.shopTabId, 3);        // tab shop MỚI, khác picker
  assert.equal(ctx.listTabId, 1);
  assert.deepEqual(st.fetchLog, []);
});

test("cờ direct phải là `true` THẬT: undefined / chuỗi 'true' / 1 đều đi lối cũ (background.js truyền `cmd.direct === true`)", async () => {
  datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1; st.soDongPicker = 1;
  await shop.doReadShopList(undefined);
  await shop.doReadShopList("true");
  await shop.doReadShopList(1);
  assert.equal(b.lay().filter((m) => m.action === "pageData").length, 3);
  assert.deepEqual(st.fetchLog, []);
});
