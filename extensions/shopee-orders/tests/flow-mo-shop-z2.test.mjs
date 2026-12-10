// Z2 (vòng sửa 2, phản biện vòng 1 — M2) — "Mở shop": hai ca phản biện dựng lại + hạn chờ của highlightShopRow/detachDebugger.
//
//  Ca 1 — người dùng bấm "Chi tiết" SAU khi được giao cửa sổ: bản X4 để `openShopDetail` cũ canh tab mở muộn thêm ~4 giây SAU khi `highlightShopRow` + `detachDebugger` đã xong (C# giao cửa sổ ngay khi nhận kết
//          quả tô sáng) ⇒ tab người dùng vừa tự mở bằng "Chi tiết" bị lệnh cũ ĐÓNG NHẦM. Nay highlight/detach CHỜ lệnh cũ thôi hẳn (gồm nhịp canh) rồi mới trả kết quả / nhả ⇒ sau khi giao cửa sổ không còn ai đóng tab.
//  Ca 2 — lệnh `openShopDetail` B tới khi A còn chờ tab: A thấy thế hệ đổi và vào nhịp "canh tab lỡ mở" — thấy đúng tab B vừa mở rồi ĐÓNG nó + nhả debugger của B + xoá `shopTabId`. Nay A bị lệnh MỞ mới thay thì
//          thôi NGAY và LẶNG: không canh, không đóng, không nhả, không đụng `shopTabId`.
// Cộng: hạn chờ có TRẦN, không chậm thêm khi không có lệnh cũ, ba hạn phải vừa trong hạn chặng tô sáng của C# (60s).
import test from "node:test";
import assert from "node:assert/strict";
import { dungMoiTruong, batGoi, nap, nghi } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const shop = await nap("flow-shop.js");
const dbg = await nap("shared/dbg-input.js");
const { ctx } = b.core;

// Giá trị production (chụp TRƯỚC khi rút ngắn để test trần/hạn).
const MAC_DINH = { tran: shop.NHIP_HUY_MO.choLenhCuToiDaMs, canh: shop.NHIP_HUY_MO.canhTabMuonMs, picker: shop.NHIP_PICKER.tongMs, to: shop.NHIP_TO_SANG.choDongMs };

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

/// Ghi thứ tự: gói gửi C#, tab bị đóng, debugger bị nhả.
function ghiThuTu() {
  const ev = [];
  const sendGoc = b.core.bridge.send;
  b.core.bridge.send = (o) => { ev.push("send:" + (o.kind ?? o.action)); return sendGoc(o); };
  const removeGoc = chrome.tabs.remove;
  chrome.tabs.remove = async (id) => { ev.push("remove:" + id); return removeGoc(id); };
  const detachGoc = chrome.debugger.detach;
  chrome.debugger.detach = (t, cb) => { ev.push("detach:" + t.tabId); return detachGoc(t, cb); };
  return { ev, tra() { b.core.bridge.send = sendGoc; chrome.tabs.remove = removeGoc; chrome.debugger.detach = detachGoc; } };
}

test("Z2 ca 1 — người dùng bấm 'Chi tiết' SAU khi được giao cửa sổ: tab của họ KHÔNG bị lệnh cũ đóng, không attach", async () => {
  await datLai();
  const g = ghiThuTu();
  let giao = null;
  st.khiNhanChuot = (type) => { if (type === "mouseReleased") { giao = shop.doHighlightShopRow("777").then(() => shop.doDetachDebugger()); } };   // C# hết hạn: tô sáng rồi giao cửa sổ
  let aXong = false;
  const pA = shop.openShopDetail("777").then(() => { aXong = true; g.ev.push("A-xong"); });   // click bay đi, tab KHÔNG mở trong lúc canh
  try {
    for (let i = 0; i < 400 && giao === null; i++) { await nghi(10); }
    assert.notEqual(giao, null, "test rỗng: chưa tới cú click");
    await giao;                                                   // C# nhận kết quả tô sáng + gửi detach xong ⇒ cửa sổ thuộc về người dùng
    assert.equal(aXong, true, "highlightShopRow phải CHỜ lệnh cũ thôi hẳn (kể cả nhịp canh) trước khi trả kết quả — đột biến 'highlight không chờ' đỏ ở đây");
    assert.ok(g.ev.indexOf("A-xong") < g.ev.indexOf("send:shopHighlighted"), "kết quả tô sáng tới trước khi lệnh cũ xong: " + g.ev.join(","));
    st.them(9, "https://banhang.shopee.vn/");                    // người dùng bấm "Chi tiết" trên cửa sổ vừa được giao
    await nghi(1600);                                             // > nhịp canh 1200ms: nếu còn ai canh thì đã đóng nó
    await pA;
  } finally { g.tra(); }
  assert.deepEqual(st.daDong, [], "không ai được đóng tab của người dùng");
  assert.ok(st.tabs[9], "tab người dùng mở còn nguyên");
  assert.ok(!st.daAttach.includes(9), "không attach debugger lên tab người dùng");
  assert.equal(ctx.shopTabId, null);
  assert.deepEqual(b.lay().map((m) => m.kind ?? m.action), ["shopHighlighted"], "chỉ có kết quả tô sáng");
});

test("Z2 ca 2 — lệnh openShopDetail B tới khi A còn chờ tab: A thôi NGAY và LẶNG; không đóng tab của B, không nhả debugger của B, không đụng shopTabId", async () => {
  await datLai();
  const g = ghiThuTu();
  let n = 0;
  st.khiNhanChuot = (type) => { if (type === "mouseReleased") { n++; if (n === 2) { st.them(4, "https://banhang.shopee.vn/"); } } };   // click của A KHÔNG mở tab; click của B mở tab 4
  let aXongLuc = null;
  const pA = shop.openShopDetail("777").then(() => { aXongLuc = Date.now(); });
  let pB;
  let bBatDau = 0;
  try {
    for (let i = 0; i < 400 && n < 1; i++) { await nghi(10); }
    assert.equal(n, 1, "test rỗng: A chưa click");
    bBatDau = Date.now();
    pB = shop.openShopDetail("777");                              // lệnh B tới khi A đang chờ tab
    await pA;
    await pB;
  } finally { g.tra(); }
  assert.ok(aXongLuc - bBatDau < 1500, "A phải thôi ngay khi bị lệnh mới thay, không canh thêm 4s/30s");
  assert.deepEqual(st.daDong, [], "A không được đóng tab 4 (của B) — đột biến 'A canh tab sau khi bị lệnh mở mới thay' đỏ ở đây");
  assert.ok(!st.daNha.includes(4), "A không được nhả debugger của tab 4");
  assert.ok(st.tabs[4], "tab của B còn nguyên");
  assert.equal(ctx.shopTabId, 4, "shopTabId là của B");
  const goi = b.lay().map((m) => m.kind ?? m.action);
  assert.deepEqual(goi, ["shopOpened"], "đúng MỘT shopOpened (của B), A không gửi gì");
});

test("Z2 ca 2b — lệnh B tới nhưng CHƯA mở tab nào: A vẫn thôi NGAY khi bị thay (không canh tới lúc B mở tab hay hết 30s)", async () => {
  await datLai();
  const canhCu = shop.NHIP_HUY_MO.canhTabMuonMs;
  shop.NHIP_HUY_MO.canhTabMuonMs = 8000;                                     // dài hơn mọi cửa chờ của test: nếu A còn canh thì KHÔNG thể xong trong 3s
  let n = 0;
  st.khiNhanChuot = (type) => { if (type === "mouseReleased") { n++; } };      // KHÔNG click nào mở tab: A và B cùng chờ tab
  let aXong = false;
  const pA = shop.openShopDetail("777").then(() => { aXong = true; });
  let pB = null;
  for (let i = 0; i < 400 && n < 1; i++) { await nghi(10); }
  assert.equal(n, 1, "test rỗng: A chưa click");
  const t0 = Date.now();
  pB = shop.openShopDetail("777");
  try {
    for (let i = 0; i < 300 && !aXong; i++) { await nghi(10); }
    assert.equal(aXong, true, "A phải thôi NGAY khi bị lệnh mở mới thay, không canh tiếp — đột biến 'bỏ return đầu vòng canh' đỏ ở đây");
    assert.ok(Date.now() - t0 < 2500, "A thôi quá chậm: " + (Date.now() - t0) + "ms");
  } finally {
    st.them(5, "https://banhang.shopee.vn/");                               // cho B có tab để kết thúc
    await pB;
    await pA;
    shop.NHIP_HUY_MO.canhTabMuonMs = canhCu;
  }
  assert.deepEqual(st.daDong, []);
});

test("Z2 — detachDebugger cũng CHỜ lệnh cũ thôi hẳn trước khi nhả (không gửi phản hồi)", async () => {
  await datLai();
  const g = ghiThuTu();
  await dbg.ensureDbg(1);                                         // picker đang bị gắn debugger
  let giao = null;
  st.khiNhanChuot = (type) => { if (type === "mouseReleased") { giao = shop.doDetachDebugger(); } };   // chỉ detach tới
  const pA = shop.openShopDetail("777").then(() => g.ev.push("A-xong"));
  try {
    await pA;
    await giao;
  } finally { g.tra(); }
  const iNha = g.ev.findIndex((e) => e.startsWith("detach:"));
  assert.ok(iNha > g.ev.indexOf("A-xong"), "debugger bị nhả TRƯỚC khi lệnh cũ xong: " + g.ev.join(",") + " — đột biến 'detach không chờ' đỏ ở đây");
  assert.deepEqual(b.lay(), [], "detachDebugger không gửi phản hồi");
});

test("Z2 — không có lệnh cũ ⇒ highlightShopRow/detachDebugger KHÔNG chậm thêm (kể cả khi trần chờ đặt rất lớn)", async () => {
  await datLai();
  const tranCu = shop.NHIP_HUY_MO.choLenhCuToiDaMs;
  shop.NHIP_HUY_MO.choLenhCuToiDaMs = 5000;
  try {
    const t0 = Date.now();
    await shop.doHighlightShopRow("777");
    await shop.doDetachDebugger();
    assert.ok(Date.now() - t0 < 1000, "chờ vô cớ khi không có lệnh cũ — đột biến 'chờ vô điều kiện' đỏ ở đây");
  } finally { shop.NHIP_HUY_MO.choLenhCuToiDaMs = tranCu; }
  assert.deepEqual(b.lay().map((m) => m.kind ?? m.action), ["shopHighlighted"]);
});

test("Z2 — ba hạn (trần chờ lệnh cũ + chờ picker + chờ dòng) vừa trong hạn chặng tô sáng của C# (OrdersBridgeChannel.ChoChang.HighlightShop = 60s)", () => {
  const HAN_CHANG_TO_SANG_CSHARP_MS = 60000;   // khớp ChoChang.HighlightShop (có test C# khoá phía kia)
  assert.ok(MAC_DINH.tran + MAC_DINH.picker + MAC_DINH.to < HAN_CHANG_TO_SANG_CSHARP_MS,
    `trần ${MAC_DINH.tran} + picker ${MAC_DINH.picker} + dòng ${MAC_DINH.to} phải < ${HAN_CHANG_TO_SANG_CSHARP_MS}`);
  assert.ok(MAC_DINH.canh <= MAC_DINH.tran, "trần chờ phải đủ cho nhịp canh tab mở muộn của lệnh cũ");
});

test("Z6 — shop mở CÙNG tab picker (click điều hướng chính tab picker): lệnh cũ bị bỏ KHÔNG đóng tab picker, chỉ nhả debugger", async () => {
  // Luật của `dongTabLoMo`: tab lỡ mở mà chính là tab picker thì để nguyên cho người dùng (đóng nó là mất cả cửa sổ). Bỏ dòng `if (tab.id === ctx.listTabId) return` ⇒ test này đỏ.
  await datLai();
  let giao = null;
  st.khiNhanChuot = (type) => {
    if (type === "mouseReleased") {
      st.tabs[1].url = "https://banhang.shopee.vn/";                        // shop mở ngay trong tab picker (không có tab mới)
      giao = shop.doHighlightShopRow("777").then(() => shop.doDetachDebugger());
    }
  };
  await shop.openShopDetail("777");
  await giao;
  assert.deepEqual(st.daDong, [], "tab picker không được bị đóng — đột biến 'gỡ luật không đóng tab picker' đỏ ở đây");
  assert.ok(st.tabs[1], "tab picker còn nguyên");
  assert.equal(ctx.listTabId, 1);
  assert.equal(ctx.shopTabId, null);
  assert.ok(st.daNha.includes(1), "debugger phải được nhả khỏi tab picker");
  assert.deepEqual(b.lay().map((m) => m.kind ?? m.action), ["shopHighlighted"]);
});

// Để CUỐI file: test này cố ý để lại một lệnh cũ KẸT VĨNH VIỄN (trong một await không bao giờ trả), nên mọi test sau nó sẽ phải chờ trần.
test("Z2 — lệnh cũ KẸT trong một await dài: highlightShopRow chỉ chờ tới TRẦN rồi đi tiếp và vẫn trả kết quả", { timeout: 20000 }, async () => {
  await datLai();
  const tranCu = shop.NHIP_HUY_MO.choLenhCuToiDaMs;
  shop.NHIP_HUY_MO.choLenhCuToiDaMs = 300;
  const sendCommandGoc = chrome.debugger.sendCommand;
  chrome.debugger.sendCommand = () => {};                         // trustedClick của lệnh cũ không bao giờ trả
  try {
    void shop.openShopDetail("777");
    await nghi(900);                                              // lệnh cũ đã kẹt trong trustedClick
    const t0 = Date.now();
    await shop.doHighlightShopRow("777");
    const dt = Date.now() - t0;
    assert.ok(dt >= 250 && dt < 5000, `highlight phải chờ ~trần rồi đi tiếp, thực tế ${dt}ms — đột biến 'chờ không trần' làm test này quá hạn`);
  } finally { shop.NHIP_HUY_MO.choLenhCuToiDaMs = tranCu; chrome.debugger.sendCommand = sendCommandGoc; }
  assert.ok(b.lay().some((m) => m.kind === "shopHighlighted"));
});
