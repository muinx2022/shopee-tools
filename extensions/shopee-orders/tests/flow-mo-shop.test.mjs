// "Mở shop" (Product Man nhờ app check đơn mở shop bằng hồ sơ Brave của app) — PHẦN EXTENSION của plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md:
//   · lệnh MỚI `highlightShopRow` (S3): về picker, tô sáng đúng dòng bằng CSS, trả `pageData shopHighlighted {ok}`, KHÔNG bấm, KHÔNG attach debugger,
//     KHÔNG BAO GIỜ gửi `error`;
//   · `detachDebugger` nhả CẢ tab shop (tab shop mở qua openShopDetail cũng bị gắn debugger) và xoá trí nhớ `_dbgTab`, MÀ chuỗi lệnh "Mở list shop" không đổi.
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { dungMoiTruong, batGoi, nap, GOC } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const shop = await nap("flow-shop.js");
const dbg = await nap("shared/dbg-input.js");
const pf = await nap("page-funcs.js");
const { ctx } = b.core;

// Rút hạn dò dòng để test "không thấy dòng" không phải chờ 10 giây thật.
Object.assign(shop.NHIP_TO_SANG, { choDongMs: 60, nhipMs: 10 });

async function datLai() {
  st.datLai();
  ctx.listTabId = null; ctx.shopTabId = null;
  await dbg.ensureDbg(null);       // xoá trí nhớ _dbgTab còn sót từ test trước
  st.datLai();
  b.lay();
}

// ───────────────────────── highlightShopRow ─────────────────────────

test("doHighlightShopRow: dòng CÓ → shopHighlighted ok:true, CSS nằm trong thẻ <style> riêng, cuộn tới dòng; KHÔNG bấm chuột, KHÔNG attach debugger", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1; st.soDongPicker = 1; st.cacRowKey = ["777"];
  let chuot = 0;
  st.khiNhanChuot = () => { chuot++; };
  await shop.doHighlightShopRow("777");
  const goi = b.lay();
  assert.deepEqual(goi.map((m) => [m.action, m.kind, m.data && m.data.ok]), [["pageData", "shopHighlighted", true]]);
  assert.equal(chuot, 0, "tô sáng chỉ là CSS — không được bấm");
  assert.deepEqual(st.daAttach, [], "không attach debugger");
  assert.ok(st.daCuonToiDong >= 1, "phải cuộn tới dòng");
  const css = st.theStyle["od-mo-shop-highlight"]?.textContent ?? "";
  assert.match(css, /tr\[data-row-key='777'\]/);
  assert.match(css, /outline/);
});

test("doHighlightShopRow: dòng KHÔNG có → ok:false (kèm lý do), không thẻ style, KHÔNG gửi `error`", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1; st.soDongPicker = 1; st.cacRowKey = ["111"];
  await shop.doHighlightShopRow("777");
  const goi = b.lay();
  assert.deepEqual(goi.map((m) => [m.action, m.kind, m.data.ok]), [["pageData", "shopHighlighted", false]]);
  assert.match(goi[0].data.reason, /777/);
  assert.deepEqual(st.theStyle, {});
});

test("doHighlightShopRow: rơi /verify → gói `captcha` (như mọi lệnh cấp shop), KHÔNG shopHighlighted", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/verify/traffic");
  ctx.listTabId = 1; st.soDongPicker = 0;
  await shop.doHighlightShopRow("777");
  assert.deepEqual(b.actions(), ["captcha"]);
});

test("doHighlightShopRow: picker KẸT (không có dòng nào sau hạn) → ok:false nói rõ 'không về được picker', KHÔNG dò/tô sáng, KHÔNG gửi error", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1; st.soDongPicker = 0;             // bảng shop không bao giờ render
  const tongCu = shop.NHIP_PICKER.tongMs;
  shop.NHIP_PICKER.tongMs = 150;
  try { await shop.doHighlightShopRow("777"); } finally { shop.NHIP_PICKER.tongMs = tongCu; }
  const goi = b.lay();
  assert.deepEqual(goi.map((m) => [m.action, m.kind, m.data.ok]), [["pageData", "shopHighlighted", false]]);
  assert.match(goi[0].data.reason, /không về được picker/, "lý do phải là picker kẹt — đột biến bỏ nhánh 'pk !== ok' đỏ ở đây (lý do sẽ thành 'không thấy dòng shop')");
  assert.deepEqual(st.theStyle, {});
  assert.equal(shop.NHIP_PICKER.tongMs, 30000, "hạn production của ensureShopPicker KHÔNG đổi");
});

test("doHighlightShopRow: rowKey rỗng / không tab banhang → ok:false, không ném, không `error`", async () => {
  await datLai();
  await shop.doHighlightShopRow("");
  let goi = b.lay();
  assert.deepEqual(goi.map((m) => [m.action, m.kind, m.data.ok]), [["pageData", "shopHighlighted", false]]);

  await datLai();                  // không có tab nào
  await shop.doHighlightShopRow("777");
  goi = b.lay();
  assert.deepEqual(goi.map((m) => [m.action, m.kind, m.data.ok]), [["pageData", "shopHighlighted", false]]);
});

test("doHighlightShopRow: dọn tab banhang MỒ CÔI (tab shop mở muộn) nhưng giữ picker", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  st.them(9, "https://banhang.shopee.vn/");    // tab shop mở muộn, không ai cầm id
  ctx.listTabId = 1; st.soDongPicker = 1;
  await shop.doHighlightShopRow("777");
  assert.deepEqual(st.daDong, [9]);
  assert.ok(st.tabs[1]);
  assert.equal(b.lay().pop().data.ok, true);
});

test("pageHighlightShopRow: key bị lọc ký tự lạ (không chèn được vào selector/CSS); gọi lại ghi đè CÙNG một thẻ style", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  st.soDongPicker = 1;
  // chạy page-func qua chrome.scripting giả (đặt document trang giả)
  await chrome.scripting.executeScript({ target: { tabId: 1 }, func: () => 0 });
  const kq = await chrome.scripting.executeScript({ target: { tabId: 1 }, func: pf.pageHighlightShopRow, args: ["777']{}x"] });
  assert.equal(kq[0].result, true);
  const css = st.theStyle["od-mo-shop-highlight"].textContent;
  assert.ok(!css.includes("777']{}"), "ký tự lạ của key không được lọt vào selector");
  assert.match(css, /data-row-key='777x'/);
  await chrome.scripting.executeScript({ target: { tabId: 1 }, func: pf.pageHighlightShopRow, args: ["888"] });
  assert.equal(Object.keys(st.theStyle).length, 1, "một thẻ style duy nhất");
  assert.match(st.theStyle["od-mo-shop-highlight"].textContent, /888/);
  assert.doesNotMatch(st.theStyle["od-mo-shop-highlight"].textContent, /777x/);
});

test("pageHighlightShopRow: key rỗng → false", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop"); st.soDongPicker = 1;
  const kq = await chrome.scripting.executeScript({ target: { tabId: 1 }, func: pf.pageHighlightShopRow, args: ["'';"] });
  assert.equal(kq[0].result, false);
});

// ───────────────────────── detachDebugger ─────────────────────────

test("doDetachDebugger: nhả CẢ tab picker lẫn tab shop (debugger đang gắn ở tab shop sau openShopDetail)", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  st.them(2, "https://banhang.shopee.vn/");
  ctx.listTabId = 1; ctx.shopTabId = 2;
  // mô phỏng đúng chuỗi thật: picker attach (gotoSellerCentre), rồi tab shop attach (openShopDetail) — ensureDbg tự nhả tab cũ.
  await dbg.ensureDbg(1);
  await dbg.ensureDbg(2);
  st.daNha.length = 0;
  await shop.doDetachDebugger();
  assert.ok(st.daNha.includes(2), "phải nhả tab SHOP — đột biến 'chỉ nhả listTabId' đỏ ở đây");
  assert.ok(st.daNha.includes(1), "vẫn nhả tab picker như cũ");
  assert.deepEqual(b.lay(), [], "lệnh nhả KHÔNG trả lời gì");
});

test("doDetachDebugger: service worker vừa dựng lại (mất trí nhớ _dbgTab) → vẫn nhả tab shop theo ctx.shopTabId (debugger vẫn gắn ở tab đó)", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  st.them(2, "https://banhang.shopee.vn/");
  ctx.listTabId = 1; ctx.shopTabId = 2;     // _dbgTab = null (datLai đã xoá) nhưng debugger Chrome vẫn gắn ở tab shop
  st.daNha.length = 0;
  await shop.doDetachDebugger();
  assert.ok(st.daNha.includes(2), "phải nhả tab SHOP dù _dbgTab đã mất — đột biến 'chỉ nhả listTabId' đỏ ở đây");
  assert.ok(st.daNha.includes(1));
});

test("doDetachDebugger: 'Mở list shop' (không có tab shop) → chỉ nhả tab picker, y như cũ", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1; ctx.shopTabId = null;
  await dbg.ensureDbg(1);
  st.daNha.length = 0;
  await shop.doDetachDebugger();
  assert.deepEqual([...new Set(st.daNha)], [1]);
});

test("doDetachDebugger: shop mở CÙNG tab picker (shopTabId == listTabId) → không nhả hai lần cùng tab bằng lệnh tay", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1; ctx.shopTabId = 1;
  st.daNha.length = 0;
  await shop.doDetachDebugger();
  assert.deepEqual([...new Set(st.daNha)], [1]);
});

test("doDetachDebugger: XOÁ trí nhớ `_dbgTab` — trusted click SAU lệnh nhả vẫn attach lại được (Mở shop còn bấm 'Chi tiết' sau lượt nhả đầu)", async () => {
  await datLai();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1;
  await dbg.ensureDbg(1);
  assert.deepEqual(st.daAttach, [1]);
  await shop.doDetachDebugger();
  await dbg.ensureDbg(1);          // nếu `_dbgTab` còn nhớ 1 thì dòng này bỏ qua attach
  assert.deepEqual(st.daAttach, [1, 1], "ensureDbg sau khi nhả phải attach LẠI — đột biến 'không xoá _dbgTab' đỏ ở đây");
});

// ───────────────────────── nối dây ─────────────────────────

test("background.js: nối lệnh highlightShopRow vào switch (truyền rowKey), lệnh detachDebugger cũ còn nguyên", () => {
  const bg = fs.readFileSync(path.join(GOC, "background.js"), "utf8");
  assert.match(bg, /case "highlightShopRow":\s*await doHighlightShopRow\(String\(cmd\.rowKey \|\| ""\)\)/);
  assert.match(bg, /case "detachDebugger":\s*await doDetachDebugger\(\)/);
  assert.match(bg, /import \{[^}]*doHighlightShopRow[^}]*\} from "\.\/flow-shop\.js"/);
});

test("highlightShopRow CHỈ ĐỌC/CSS: flow + page-func không có trusted click, POST/PUT/DELETE, hay gửi action `error`", () => {
  const js = fs.readFileSync(path.join(GOC, "flow-shop.js"), "utf8");
  const a = js.indexOf("export async function doHighlightShopRow");
  const z = js.indexOf("// GĐ1: đọc số \"Chờ Lấy Hàng\"");
  assert.ok(a >= 0 && z > a);
  const than = js.slice(a, z);
  assert.doesNotMatch(than, /trustedClick|ensureDbg|dbgAttach|action:\s*"error"/);
  const pg = fs.readFileSync(path.join(GOC, "page-funcs.js"), "utf8");
  const pa = pg.indexOf("export function pageHighlightShopRow");
  assert.ok(pa >= 0);
  assert.doesNotMatch(pg.slice(pa), /\b(POST|PUT|DELETE|PATCH)\b|fetch\(|\.click\(/);
});
