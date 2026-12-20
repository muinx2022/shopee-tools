// Nhánh `direct:true` ("VÀO THẲNG banhang") của flow-shop.js — chạy dưới Node với chrome.* giả (xem moi-truong.mjs).
// Mỗi test khoá một ĐỘT BIẾN đã thử phá ở phản biện: đóng tab thay vì điều hướng, gửi `error`/`captcha` trong lúc chờ,
// so shopId, attach debugger sớm, bám một tab duy nhất…
// Chạy: node --test "extensions/shopee-orders/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import { dungMoiTruong, batGoi, nap, nghi } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const shop = await nap("flow-shop.js");
const { ctx } = b.core;

// Rút ngắn mọi nhịp/hạn để test chạy trong giây, không đổi luật (giá trị production nằm ở NHIP_DIRECT).
Object.assign(shop.NHIP_DIRECT, {
  doDangNhapMs: 15, baoChoMs: 0, toiThieuLatMs: 120,
  docShopListMs: 120, docShopListNhipMs: 20,
  moShopMs: 120, moShopNhipMs: 20, dongShopMs: 120, dongShopNhipMs: 20,
});

const TRANG_CHU = "https://banhang.shopee.vn/";

function datLai() {
  st.datLai();
  ctx.listTabId = null; ctx.shopTabId = null;
  b.lay();
}

test("gotoSellerHome: chờ ở trang đăng nhập (accounts) rồi vào được → atSellerCentre, đặt listTabId, attach debugger SAU khi vào", async () => {
  datLai();
  st.them(7, "https://accounts.shopee.vn/seller/login?next=x");
  setTimeout(() => { st.tabs[7].url = TRANG_CHU; st.cheDoMacDinh = "ok"; }, 150);
  await shop.gotoSellerHome(3000);
  const out = b.lay();
  assert.ok(out.some((m) => m.action === "atSellerCentre"), JSON.stringify(out));
  assert.ok(!out.some((m) => m.action === "error" || m.action === "captcha"));
  assert.equal(ctx.listTabId, 7);
  assert.equal(ctx.shopTabId, null);
  assert.deepEqual(st.daAttach, [7]);
});

test("gotoSellerHome: hết lát mà chưa đăng nhập → IM LẶNG (không error/captcha/atSellerCentre), chỉ loginWait kèm lý do; KHÔNG attach debugger", async () => {
  datLai();
  st.them(3, "https://accounts.shopee.vn/seller/login");
  ctx.listTabId = 3; // thực tế content.js 'wake' đã gán vai listTabId cho tab đầu tiên — đúng ca debugger dễ bị attach sớm
  await shop.gotoSellerHome(100);
  const out = b.lay();
  assert.deepEqual(out.filter((m) => !["progress", "loginWait"].includes(m.action)), []); // đột biến "gửi error khi hết lát" đỏ ở đây
  const lw = out.filter((m) => m.action === "loginWait");
  assert.ok(lw.length >= 1, "phải gửi loginWait để C# có lý do cho câu lỗi cuối");
  assert.match(lw.at(-1).reason, /banhang\.shopee\.vn/); // tab accounts: "chưa phải banhang"
  assert.deepEqual(st.daAttach, []); // đột biến "ensureDbg trước vòng chờ" đỏ ở đây
});

test("gotoSellerHome: không có tab nào → vẫn không error", async () => {
  datLai();
  await shop.gotoSellerHome(100);
  const out = b.lay();
  assert.ok(!out.some((m) => m.action === "error"));
  assert.ok(out.some((m) => m.action === "loginWait" && /chưa thấy tab/.test(m.reason)));
});

test("gotoSellerHome: lý do shop_info (code != 0 — vd tài khoản bị khoá) đi lên C# qua loginWait", async () => {
  datLai();
  st.them(1, TRANG_CHU + "account/signin");
  st.cheDoMacDinh = "chua-dang-nhap";
  await shop.gotoSellerHome(100);
  const lw = b.lay().filter((m) => m.action === "loginWait");
  assert.match(lw.at(-1).reason, /code=190000001/);
});

test("V4: shop_info ĐÃ ok mà tab còn ở /verify → CHƯA xong: không atSellerCentre, KHÔNG captcha (user đang giải); đổi sang trang chủ thì vào", async () => {
  datLai();
  st.them(1, "https://banhang.shopee.vn/verify/traffic?x=1");
  st.cheDoMacDinh = "ok";
  await shop.gotoSellerHome(200);
  let out = b.lay();
  assert.ok(!out.some((m) => ["atSellerCentre", "captcha", "error"].includes(m.action)), JSON.stringify(out));
  assert.deepEqual(st.daAttach, []);
  assert.ok(out.some((m) => m.action === "loginWait" && /xác minh|đăng nhập/.test(m.reason)));

  // user giải xong → rời /verify → lát kế vào được
  setTimeout(() => { st.tabs[1].url = TRANG_CHU; }, 60);
  await shop.gotoSellerHome(1500);
  out = b.lay();
  assert.ok(out.some((m) => m.action === "atSellerCentre"));
  assert.ok(!out.some((m) => m.action === "captcha"));
});

test("V4: vào được rồi nhưng trang NHẢY sang /verify ngay lúc attach debugger → vẫn KHÔNG captcha, KHÔNG atSellerCentre (user đang giải)", async () => {
  datLai();
  // id tab MỚI: ensureDbg nhớ tab đã attach ở cấp module nên dùng lại id cũ sẽ không attach nữa.
  st.them(41, TRANG_CHU); st.cheDoMacDinh = "ok";
  st.khiAttach = (id) => { st.tabs[id].url = "https://banhang.shopee.vn/verify/traffic"; };
  await shop.gotoSellerHome(150);
  const out = b.lay();
  assert.ok(!out.some((m) => ["captcha", "atSellerCentre", "error"].includes(m.action)), JSON.stringify(out));
  assert.deepEqual(st.daAttach, [41]);
  assert.ok(st.daNha.includes(41)); // đã lỡ attach thì NHẢ — không để banner gỡ lỗi trên tab đang giải captcha
  st.khiAttach = null;

  // và sau khi nhả, lần vào kế tiếp PHẢI attach lại được (trí nhớ _dbgTab đã xoá — không thì cú click trusted trượt).
  st.tabs[41].url = TRANG_CHU;
  await shop.gotoSellerHome(300);
  assert.ok(b.lay().some((m) => m.action === "atSellerCentre"));
  assert.deepEqual(st.daAttach, [41, 41]);
});

test("V4: trang đã ở /verify TRƯỚC khi vào → KHÔNG attach debugger lần nào (chờ nạp xong + kiểm trước)", async () => {
  datLai();
  st.them(52, "https://banhang.shopee.vn/verify/traffic"); st.cheDoMacDinh = "ok";
  await shop.gotoSellerHome(150);
  assert.deepEqual(st.daAttach, []);
  assert.deepEqual(st.daNha, []);
});

test("V4: trang đăng nhập trên chính banhang (/account/signin) mà shop_info ok cũng chưa tính là xong", async () => {
  datLai();
  st.them(1, "https://banhang.shopee.vn/account/signin");
  st.cheDoMacDinh = "ok";
  await shop.gotoSellerHome(150);
  assert.ok(!b.lay().some((m) => m.action === "atSellerCentre"));
});

test("NH3: đăng nhập ở tab banhang KHÁC tab app mở → vẫn nhận (không bám tab đầu)", async () => {
  datLai();
  st.them(1, "https://banhang.shopee.vn/account/signin");   // tab app mở ban đầu, vẫn ở trang đăng nhập
  st.them(2, TRANG_CHU);                                     // user đăng nhập ở tab mới
  st.cheDoTheoTab = { 1: "chua-dang-nhap", 2: "ok" };
  ctx.listTabId = 1;
  await shop.gotoSellerHome(1000);
  const out = b.lay();
  assert.ok(out.some((m) => m.action === "atSellerCentre"), JSON.stringify(out));
  assert.equal(ctx.listTabId, 2);
  assert.deepEqual(st.daAttach, [2]);
});

test("gotoSellerHome: lệnh mới thay lệnh cũ — chỉ MỘT atSellerCentre", async () => {
  datLai();
  st.them(1, TRANG_CHU);
  const a = shop.gotoSellerHome(5000);
  await nghi(40);
  const c = shop.gotoSellerHome(5000);
  setTimeout(() => { st.cheDoMacDinh = "ok"; }, 100);
  await Promise.all([a, c]);
  assert.equal(b.lay().filter((m) => m.action === "atSellerCentre").length, 1);
});

test("pageReadShopInfo: gọi đúng shop_info + SPC_CDS từ chrome.cookies; lùi về document.cookie; không có cả hai vẫn gọi không kèm SPC_CDS", async () => {
  datLai();
  st.them(1, TRANG_CHU); st.cheDoMacDinh = "ok";
  await shop.gotoSellerHome(300);
  const f = st.fetchLog[0];
  assert.match(f.url, /^https:\/\/banhang\.shopee\.vn\/api\/selleraccount\/shop_info\/\?SPC_CDS=CDS-COOKIE&SPC_CDS_VER=2$/);
  assert.equal(f.init.method, "GET");
  assert.equal(f.init.credentials, "include");

  datLai(); st.them(1, TRANG_CHU); st.cheDoMacDinh = "ok"; st.cds = "";
  await shop.gotoSellerHome(300);
  assert.match(st.fetchLog[0].url, /SPC_CDS=FROMDOC&SPC_CDS_VER=2/);

  const page = await nap("page-funcs.js");
  globalThis.document = { cookie: "" };
  globalThis.location = { hostname: "banhang.shopee.vn", origin: "https://banhang.shopee.vn" };
  st.fetchLog.length = 0;
  const r = await page.pageReadShopInfo("");
  assert.equal(r.ok, true);
  assert.doesNotMatch(st.fetchLog[0].url, /SPC_CDS=/);
});

test("pageReadShopInfo: sai host / HTTP 401 / code != 0 / thiếu shop_id / mạng chết → ok:false, không ném", async () => {
  datLai();
  const page = await nap("page-funcs.js");
  const thu = async (url, che, ky) => {
    st.them(1, url); st.cheDoMacDinh = che;
    // dựng trang giả đúng như executeScript rồi gọi hàm
    const [{ result }] = await chrome.scripting.executeScript({ target: { tabId: 1 }, func: page.pageReadShopInfo, args: ["x"] });
    ky(result);
  };
  await thu("https://accounts.shopee.vn/", "ok", (r) => { assert.equal(r.ok, false); assert.match(r.reason, /accounts\.shopee\.vn/); });
  await thu(TRANG_CHU, "http401", (r) => { assert.equal(r.ok, false); assert.match(r.reason, /HTTP 401/); });
  await thu(TRANG_CHU, "chua-dang-nhap", (r) => { assert.equal(r.ok, false); assert.match(r.reason, /code=190000001/); });
  await thu(TRANG_CHU, "mang-chet", (r) => { assert.equal(r.ok, false); assert.match(r.reason, /mạng chết/); });
  st.shopId = "0012"; // bắt đầu bằng 0 → không hợp lệ
  await thu(TRANG_CHU, "ok", (r) => { assert.equal(r.ok, false); assert.match(r.reason, /thiếu shop_id/); });
});

test("readShopList direct: JSON 1 dòng đúng khuôn picker (rowKey = shop_id, tên chuẩn hoá); chưa đăng nhập → []", async () => {
  datLai();
  st.them(1, TRANG_CHU); st.cheDoMacDinh = "ok";
  await shop.doReadShopList(true);
  const pd = b.lay().find((m) => m.action === "pageData");
  assert.equal(pd.kind, "shopList");
  assert.deepEqual(JSON.parse(pd.data), [{ rowKey: "1843718137", name: "Shop Của Tôi", login: "" }]);

  st.cheDoMacDinh = "chua-dang-nhap";
  await shop.doReadShopList(true);
  assert.equal(b.lay().find((m) => m.action === "pageData").data, "[]");
});

test("openShopDetail direct: khớp → shopOpened, shopTabId = listTabId; KHÔNG đóng tab khác", async () => {
  datLai();
  st.them(1, TRANG_CHU); st.them(2, "https://banhang.shopee.vn/portal/sale/order/123");
  ctx.listTabId = 1; st.cheDoTheoTab = { 1: "ok" };
  await shop.openShopDetail("1843718137", true);
  assert.deepEqual(b.actions(), ["shopOpened"]);
  assert.equal(ctx.shopTabId, 1);
  assert.deepEqual(st.daDong, []);
});

test("openShopDetail direct: shop_id khác shop yêu cầu → error, KHÔNG shopOpened (đột biến 'bỏ so shopId' đỏ ở đây)", async () => {
  datLai();
  st.them(1, TRANG_CHU); ctx.listTabId = 1; st.cheDoMacDinh = "ok";
  await shop.openShopDetail("555", true);
  const out = b.lay();
  assert.deepEqual(out.map((m) => m.action), ["error"]);
  assert.match(out[0].message, /shop đang đăng nhập \(1843718137\) khác shop yêu cầu \(555\)/);
  assert.equal(ctx.shopTabId, null);
});

test("openShopDetail direct: tab ở trang khác → điều hướng về trang chủ; /verify → captcha; chưa đăng nhập → error rõ", async () => {
  datLai();
  st.them(1, "https://banhang.shopee.vn/portal/sale/order"); ctx.listTabId = 1; st.cheDoMacDinh = "ok";
  await shop.openShopDetail("1843718137", true);
  assert.equal(st.tabs[1].url, TRANG_CHU);
  assert.deepEqual(b.actions(), ["shopOpened"]);

  datLai();
  st.them(1, "https://banhang.shopee.vn/verify"); ctx.listTabId = 1; st.cheDoMacDinh = "ok";
  const goc = chrome.tabs.update;
  chrome.tabs.update = async (id) => { st.tabs[id].url = "https://banhang.shopee.vn/verify"; return st.tabs[id]; };
  await shop.openShopDetail("1843718137", true);
  chrome.tabs.update = goc;
  assert.deepEqual(b.actions(), ["captcha"]);

  datLai();
  st.them(1, TRANG_CHU); ctx.listTabId = 1; st.cheDoMacDinh = "chua-dang-nhap";
  await shop.openShopDetail("1", true);
  const out = b.lay();
  assert.deepEqual(out.map((m) => m.action), ["error"]);
  assert.match(out[0].message, /không đọc được shop_info/);
});

test("closeShopTab direct: KHÔNG đóng tab, điều hướng về trang chủ, shopTabId = null, ok:true (đột biến 'đóng tab' đỏ ở đây)", async () => {
  datLai();
  st.them(1, "https://banhang.shopee.vn/portal/sale/order");
  ctx.listTabId = 1; ctx.shopTabId = 1; st.cheDoMacDinh = "ok";
  await shop.doCloseShopTab(true);
  assert.deepEqual(b.lay().map((m) => [m.action, m.ok]), [["shopTabClosed", true]]);
  assert.deepEqual(st.daDong, []);
  assert.ok(st.tabs[1]);
  assert.equal(st.tabs[1].url, TRANG_CHU);
  assert.equal(ctx.shopTabId, null);
});

test("closeShopTab direct + shopId: về trang chủ thấy shop KHÁC → error (không shopTabClosed); khớp hoặc không kèm shopId → như cũ", async () => {
  datLai();
  st.them(1, TRANG_CHU); ctx.listTabId = 1; st.cheDoMacDinh = "ok";            // shop_info = 1843718137
  await shop.doCloseShopTab(true, "555");
  const out = b.lay();
  assert.deepEqual(out.map((m) => m.action), ["error"]);                        // đột biến 'bỏ kiểm shop khi đóng tab' đỏ ở đây
  assert.match(out[0].message, /1843718137.*khác shop đang chạy.*555/); // mốc C# nhận diện (OrdersBridgeChannel.MocLoiKhacShopKhiDongTab)

  await shop.doCloseShopTab(true, "1843718137");
  assert.deepEqual(b.lay().map((m) => [m.action, m.ok]), [["shopTabClosed", true]]);
  await shop.doCloseShopTab(true, "");
  assert.deepEqual(b.lay().map((m) => [m.action, m.ok]), [["shopTabClosed", true]]);
});

test("closeShopTab direct: shop_info hỏng / không có tab → ok:false; /verify → captcha", async () => {
  datLai();
  st.them(1, TRANG_CHU); ctx.listTabId = 1; st.cheDoMacDinh = "chua-dang-nhap";
  await shop.doCloseShopTab(true);
  assert.deepEqual(b.lay().map((m) => [m.action, m.ok]), [["shopTabClosed", false]]);

  datLai();
  await shop.doCloseShopTab(true);
  assert.deepEqual(b.lay().map((m) => [m.action, m.ok]), [["shopTabClosed", false]]);

  datLai();
  st.them(1, TRANG_CHU); ctx.listTabId = 1; st.cheDoMacDinh = "ok";
  const goc = chrome.tabs.update;
  chrome.tabs.update = async (id) => { st.tabs[id].url = "https://banhang.shopee.vn/verify"; return st.tabs[id]; };
  await shop.doCloseShopTab(true);
  chrome.tabs.update = goc;
  assert.deepEqual(b.actions(), ["captcha"]);
});
