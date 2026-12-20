// X4 (vòng sửa 1, phản biện V4) — "Mở shop": `openShopDetail` CŨ không được bấm / gắn debugger SAU KHI C# đã hết hạn chờ, gửi `highlightShopRow` + `detachDebugger` và giao cửa sổ cho người dùng.
// Ca thật dựng lại ở đây: C# `ChoChang.Detail` = 45s < tổng hạn phía extension (~75s) nên `openShopDetail` vẫn còn chạy; handler lệnh không được await tuần tự (background.js) nên các lệnh chen nhau.
// Khẳng định: không click, không attach, không `error`/`captcha`/`shopOpened` từ lệnh cũ, tab lỡ mở thì đóng; và lệnh bình thường (vòng check đơn) KHÔNG đổi chuỗi lệnh.
import test from "node:test";
import assert from "node:assert/strict";
import { dungMoiTruong, batGoi, nap, nghi } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const shop = await nap("flow-shop.js");
const dbg = await nap("shared/dbg-input.js");
const { ctx } = b.core;

Object.assign(shop.NHIP_TO_SANG, { choDongMs: 60, nhipMs: 10 });
Object.assign(shop.NHIP_HUY_MO, { canhTabMuonMs: 1200 });

async function datLai() {
  st.datLai();
  ctx.listTabId = null; ctx.shopTabId = null;
  await dbg.ensureDbg(null);
  st.datLai();
  b.lay();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1; st.soDongPicker = 1; st.cacRowKey = ["777"];
}

/// C# hết hạn chờ rồi làm đúng hai việc của S3: tô sáng dòng, rồi nhả debugger (cửa sổ giao cho người dùng).
async function csharpHetHanRoiGiaoCuaSo() {
  await shop.doHighlightShopRow("777");
  await shop.doDetachDebugger();
}

test("X4 — bị bỏ TRƯỚC khi click (đang chờ 350ms sau khi cuộn): KHÔNG click, KHÔNG attach, KHÔNG gửi error/captcha/shopOpened", async () => {
  await datLai();
  let chuot = 0;
  st.khiNhanChuot = () => { chuot++; };
  const p = shop.openShopDetail("777");
  await nghi(100);                       // openShopDetail đang ngủ 350ms trước khi định vị nút
  await csharpHetHanRoiGiaoCuaSo();
  await p;
  const goi = b.lay();
  assert.equal(chuot, 0, "không được bấm hộ người dùng sau khi đã giao cửa sổ — đột biến 'bỏ kiểm trước trustedClick' đỏ ở đây");
  assert.deepEqual(st.daAttach, [], "không attach lại debugger lên tab nào");
  assert.deepEqual(goi.map((m) => [m.action, m.kind]), [["pageData", "shopHighlighted"]], "chỉ có kết quả tô sáng; lệnh cũ im lặng");
});

test("X4 — CHỈ highlightShopRow tới (detach chưa tới — highlight có thể chạy tới 30s ở ensureShopPicker): openShopDetail cũ cũng đã bị bỏ, KHÔNG click", async () => {
  await datLai();
  let chuot = 0;
  st.khiNhanChuot = () => { chuot++; };
  const p = shop.openShopDetail("777");
  await nghi(100);
  await shop.doHighlightShopRow("777");     // KHÔNG gọi detach
  await p;
  assert.equal(chuot, 0, "highlightShopRow phải tăng thế hệ — đột biến 'highlight không tăng thế hệ' đỏ ở đây");
  assert.deepEqual(b.lay().map((m) => m.kind ?? m.action), ["shopHighlighted"]);
});

test("X4 — bị bỏ ngay lúc đang tìm tab picker (ensureListTab): lệnh cũ KHÔNG gửi error 'chưa thấy tab' (không fault chặng của lượt khác)", async () => {
  await datLai();
  for (const id of Object.keys(st.tabs)) { delete st.tabs[id]; }      // không còn tab nào ⇒ ensureListTab sẽ báo lỗi
  ctx.listTabId = null;
  const queryGoc = chrome.tabs.query;
  chrome.tabs.query = async (q) => { void shop.doDetachDebugger(); return queryGoc(q); };   // C# giao cửa sổ đúng lúc openShopDetail đang dò tab
  try { await shop.openShopDetail("777"); } finally { chrome.tabs.query = queryGoc; }
  assert.deepEqual(b.lay().filter((m) => m.action === "error"), [], "lệnh đã bị bỏ không được gửi error — đột biến 'guiLoi bỏ kiểm thế hệ' đỏ ở đây");
});

test("X4/Z2 — bị bỏ NGAY KHI cú click vừa bay đi, tab shop mở MUỘN nhưng TRONG nhịp canh: lệnh cũ đóng tab lỡ mở, highlightShopRow trả kết quả SAU đó", async () => {
  // Z2 đổi test này (bản X4: tab mở MUỘN SAU khi highlight + detach đã xong vẫn bị lệnh cũ đóng — chính là hành vi đóng nhầm tab người dùng vừa mở; xem flow-mo-shop-z2.test.mjs).
  // Nay highlightShopRow CHỜ lệnh cũ thôi hẳn: tab lỡ mở phải hiện TRONG nhịp canh thì mới bị đóng, và kết quả tô sáng chỉ tới SAU khi nó đã đóng.
  await datLai();
  const ev = [];
  const sendGoc = b.core.bridge.send;
  b.core.bridge.send = (o) => { ev.push("send:" + (o.kind ?? o.action)); return sendGoc(o); };
  const removeGoc = chrome.tabs.remove;
  chrome.tabs.remove = async (id) => { ev.push("remove:" + id); return removeGoc(id); };
  let saiSauDetach = 0; let daGiao = false; let giao = null;
  st.khiNhanChuot = (type) => {
    if (type === "mouseReleased") {
      giao = csharpHetHanRoiGiaoCuaSo().then(() => { daGiao = true; });
      setTimeout(() => st.them(3, "https://banhang.shopee.vn/"), 300);   // Shopee mở tab shop MUỘN, trong nhịp canh (1200ms)
    } else if (daGiao) { saiSauDetach++; }
  };
  try {
    await shop.openShopDetail("777");
    await giao;
  } finally { b.core.bridge.send = sendGoc; chrome.tabs.remove = removeGoc; }
  const goi = b.lay();
  assert.deepEqual(goi.map((m) => m.kind ?? m.action), ["shopHighlighted"], "lệnh cũ im lặng (không error / captcha / shopOpened)");
  assert.deepEqual(st.daDong, [3], "tab shop lỡ mở phải bị ĐÓNG — đột biến 'không canh tab mở muộn' đỏ ở đây");
  assert.ok(ev.indexOf("remove:3") >= 0 && ev.indexOf("remove:3") < ev.indexOf("send:shopHighlighted"), "kết quả tô sáng phải tới SAU khi lệnh cũ đã đóng tab: " + ev.join(","));
  assert.ok(!st.daAttach.includes(3), "không attach debugger lên tab lỡ mở");
  assert.equal(ctx.shopTabId, null);
  assert.equal(saiSauDetach, 0, "không còn cú chuột nào sau khi đã giao cửa sổ");
  assert.ok(st.tabs[1], "tab picker còn nguyên");
});

test("X4 — bị bỏ ĐÚNG khoảnh khắc giữa chụp tập tab và trustedClick (kiểm 'ngay trước click'): KHÔNG click, KHÔNG attach", async () => {
  await datLai();
  let chuot = 0;
  st.khiNhanChuot = () => { chuot++; };
  const queryGoc = chrome.tabs.query;
  let lan = 0;
  chrome.tabs.query = async (q) => {
    lan++;
    // lần 1 = donTabShopMoCoi, lần 2 = chụp tập tab ngay trước click: C# giao cửa sổ NGAY lúc này (chỉ detach bay tới là đủ để tăng thế hệ)
    if (lan === 2) { void shop.doDetachDebugger(); }
    return queryGoc(q);
  };
  try { await shop.openShopDetail("777"); } finally { chrome.tabs.query = queryGoc; }
  assert.equal(lan >= 2, true, "test rỗng: chưa tới điểm chụp tập tab");
  assert.equal(chuot, 0, "một cú click SAU khi cửa sổ đã giao — đột biến 'bỏ kiểm ngay trước trustedClick' đỏ ở đây");
  assert.deepEqual(st.daAttach, []);
  assert.deepEqual(b.lay(), [], "lệnh cũ im lặng");
});

test("X4 — bị bỏ lúc đang chờ tab mở và tab KHÔNG BAO GIỜ mở: lệnh cũ dừng sau nhịp canh ngắn, không đợi hết 30s và không gửi error", async () => {
  await datLai();
  let giao = null;
  st.khiNhanChuot = (type) => { if (type === "mouseReleased") { giao = csharpHetHanRoiGiaoCuaSo(); } };
  const t0 = Date.now();
  await shop.openShopDetail("777");
  await giao;                            // Z2: highlightShopRow chờ lệnh cũ thôi hẳn rồi mới trả kết quả
  assert.ok(Date.now() - t0 < 6000, "phải thôi trong vài giây, không chờ 30s của hạn cũ");
  assert.deepEqual(b.lay().map((m) => m.kind ?? m.action), ["shopHighlighted"]);
  assert.deepEqual(st.daDong, []);
});

test("X4 — detachDebugger chen vào GIỮA lúc attach tab shop đang bay: nhả lại + đóng tab, không shopOpened", async () => {
  await datLai();
  st.khiNhanChuot = (type) => { if (type === "mouseReleased") { st.them(3, "https://banhang.shopee.vn/"); } };
  st.khiAttach = (tabId) => { if (tabId === 3) { void shop.doDetachDebugger(); } };
  await shop.openShopDetail("777");
  assert.ok(!b.actions().includes("shopOpened"), "lệnh đã bị bỏ không được báo mở xong");
  assert.ok(st.daNha.includes(3), "debugger phải được nhả khỏi tab shop");
  assert.deepEqual(st.daDong, [3]);
  assert.equal(ctx.shopTabId, null);
});

test("X4 — lệnh openShopDetail MỚI thay lệnh cũ: lệnh cũ im lặng, lệnh mới chạy bình thường (vòng check đơn không đổi chuỗi lệnh)", async () => {
  await datLai();
  let daBam = 0;
  st.khiNhanChuot = (type) => { if (type === "mouseReleased") { daBam++; st.them(3 + daBam, "https://banhang.shopee.vn/"); } };
  const cu = shop.openShopDetail("777");
  await nghi(100);
  await shop.openShopDetail("777");        // lệnh mới (vd. SW dựng lại + C# gửi lại)
  await cu;
  assert.deepEqual(b.actions().filter((a) => a === "shopOpened").length, 1, "đúng MỘT shopOpened (của lệnh mới)");
  assert.equal(b.actions().includes("error"), false);
});

test("X4 — vòng check đơn: openShopDetail → closeShopTab → openShopDetail tuần tự KHÔNG bị thế hệ làm câm (mỗi lệnh sau thay lệnh trước đã xong)", async () => {
  await datLai();
  let n = 0;
  st.khiNhanChuot = (type) => { if (type === "mouseReleased") { n++; st.them(10 + n, "https://banhang.shopee.vn/"); } };
  await shop.openShopDetail("777");
  const tab1 = ctx.shopTabId;
  await shop.doCloseShopTab(false);
  await shop.openShopDetail("777");
  const goi = b.lay();
  assert.deepEqual(goi.map((m) => m.action), ["shopOpened", "shopTabClosed", "shopOpened"]);
  assert.notEqual(tab1, null);
  assert.ok(st.daAttach.length >= 1);
});

test("X4 — 'Mở list shop' cũ: detachDebugger không gửi lại gì, chuỗi lệnh không đổi", async () => {
  await datLai();
  await dbg.ensureDbg(1);
  await shop.doDetachDebugger();
  assert.deepEqual(b.lay(), []);
});
