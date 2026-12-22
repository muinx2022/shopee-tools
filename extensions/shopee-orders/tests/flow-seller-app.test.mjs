// sellerApp / sellerAppStop (flow-seller-app.js) — "Quản lý SP": app nhờ extension Product Man trong cửa sổ xem chạy Đồng bộ SP / gắn video qua window.postMessage có khoá.
// Chạy dưới Node với chrome.* giả: `chrome.scripting.executeScript` được thay bằng bản "trang giả" trả lời theo kịch bản (và CHẠY THẬT hàm tiêm `pageGuiLenhSellerApp` ở một test để khoá khuôn tin).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { dungMoiTruong, batGoi, nap, GOC } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const sa = await nap("flow-seller-app.js");
const { ctx } = b.core;

const KHOA = "0123456789abcdef0123456789abcdef";
const TRANG_SHOP = "https://banhang.shopee.vn/portal/product/list/live/all?cnsc_shop_id=777";

// Rút ngắn mọi hạn để test chạy nhanh.
Object.assign(sa.HAN_SELLER_APP, { choPingMs: 400, moiPingMs: 30, nhipPingMs: 10, motTinMs: 50, nhipHoiMs: 10, nhipSongMs: 60, imLangToiDaMs: 120, choDungXoaLiveMs: 250, nhipDungXoaLiveMs: 10 });

function datLai(url = TRANG_SHOP) {
  st.datLai();
  b.lay();
  st.them(5, url);
  ctx.shopTabId = 5;
}

/** Lắp "trang giả": mỗi executeScript gọi `kichBan(cmd, khoa, lan)` → câu trả lời (hoặc null = không trả lời / ném). Trả về nhật ký các lệnh đã bắn. */
function lapTrang(kichBan, { ne = (cmd) => false } = {}) {
  const log = [];
  const lan = {};
  chrome.scripting.executeScript = async ({ target, func, args, world }) => {
    assert.equal(func, sa.pageGuiLenhSellerApp, "chỉ tiêm đúng MỘT hàm cố định");
    assert.equal(world, "ISOLATED");
    const [khoa, cmd, hanMs, shopId, itemIds] = args;
    assert.ok(Number.isFinite(hanMs));
    log.push({ tabId: target.tabId, khoa, cmd, shopId, itemIds });
    lan[cmd] = (lan[cmd] || 0) + 1;
    if (ne(cmd, lan[cmd])) throw new Error("Frame with ID 0 was removed.");
    const r = await kichBan(cmd, khoa, lan[cmd]);
    return [{ result: r ?? { ok: false, khongTraLoi: true } }];
  };
  return { log, lan };
}

const ketQua = () => b.goi.filter((g) => g.kind === "sellerAppKetQua");
const tienDo = () => b.goi.filter((g) => g.kind === "sellerAppTienDo" && !g.data.nhan);   // không tính gói NHẬN LỆNH
const goiNhan = () => b.goi.filter((g) => g.kind === "sellerAppTienDo" && g.data.nhan === true);
const cho = (ms) => new Promise((r) => setTimeout(r, ms));

test("nguồn flow-seller-app.js: không gửi action error, không debugger / reload-update tab / fetch / POST; chỉ create/remove tab phụ nền đúng 1 chỗ và executeScript 1 hàm cố định; manifest không đổi quyền host", () => {
  const code = fs.readFileSync(path.join(GOC, "flow-seller-app.js"), "utf8").split("\n").filter((l) => !l.trim().startsWith("//")).join("\n");
  assert.doesNotMatch(code, /action:\s*["']error["']/);
  assert.doesNotMatch(code, /chrome\.debugger|chrome\.tabs\.(reload|update)|fetch\(|POST/);
  assert.equal((code.match(/chrome\.tabs\.create/g) || []).length, 1);
  assert.equal((code.match(/chrome\.tabs\.remove/g) || []).length, 1);
  assert.equal((code.match(/chrome\.scripting\.executeScript/g) || []).length, 1);
  const m = JSON.parse(fs.readFileSync(path.join(GOC, "manifest.json"), "utf8"));
  assert.deepEqual([...m.host_permissions].sort(), ["https://accounts.shopee.vn/*", "https://banhang.shopee.vn/*", "https://subaccount.shopee.com/*"]);
  assert.equal(m.content_scripts.length, 2);
  assert.equal("externally_connectable" in m, false);
  const bg = fs.readFileSync(path.join(GOC, "background.js"), "utf8");
  assert.match(bg, /case "sellerApp":\s*await doSellerApp\(cmd\)/);
  assert.match(bg, /case "sellerAppStop":\s*await doSellerAppStop\(cmd\)/);
  assert.match(bg, /case "closeWorkerShopTabs":\s*await doCloseWorkerShopTabs\(cmd\)/);
});

test("đồng bộ: ping (thử lại tới khi trả lời) → syncStart → hỏi syncStatus tới khi xong → đúng MỘT gói kết quả ok; tiến độ chỉ khi chữ đổi; chỉ bắn vào đúng tab shop với đúng khoá", async () => {
  datLai();
  const { log } = lapTrang((cmd, khoa, lan) => {
    if (cmd === "ping") return lan < 3 ? null : { ok: true, shopId: "777" };       // 2 lần đầu content chưa nạp
    if (cmd === "syncStart") return { ok: true, started: true };
    if (cmd === "syncStatus") {
      if (lan === 1) return { ok: true, running: true, done: false, text: "Đang đọc trang 1" };
      if (lan === 2) return { ok: true, running: true, done: false, text: "Đang đọc trang 1" };   // chữ không đổi
      if (lan === 3) return { ok: true, running: true, done: false, text: "Đang đọc trang 2" };
      return { ok: true, running: false, done: true, result: { ok: true, text: "Đã đồng bộ 120 SP" }, error: null };
    }
  });
  await sa.doSellerApp({ token: "t1", viec: "sync", khoa: KHOA, shopId: 777 });

  assert.deepEqual(log.map((x) => x.cmd), ["ping", "ping", "ping", "syncStart", "syncStatus", "syncStatus", "syncStatus", "syncStatus"]);
  assert.ok(log.every((x) => x.tabId === 5 && x.khoa === KHOA));
  const kq = ketQua();
  assert.equal(kq.length, 1);
  assert.deepEqual({ ...kq[0], action: undefined }, { action: undefined, kind: "sellerAppKetQua", token: "t1", data: { ok: true, viec: "sync", tomTat: "Đã đồng bộ 120 SP" } });
  assert.deepEqual(tienDo().map((g) => g.data.text), ["Đang đọc trang 1", "Đang đọc trang 2"]);
  assert.ok(tienDo().every((g) => g.token === "t1"));
  assert.ok(!b.goi.some((g) => g.action === "error"));
});

test("đồng bộ lỗi: Product Man báo lỗi → kết quả ok:false kèm loai suy từ câu lỗi (429 → rate-limit)", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "syncStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, result: { ok: false, text: null }, error: "Shopee trả HTTP 429 quá nhiều yêu cầu" };
  });
  await sa.doSellerApp({ token: "t2", viec: "sync", khoa: KHOA });
  assert.equal(ketQua().length, 1);
  assert.deepEqual(ketQua()[0].data, { ok: false, viec: "sync", tomTat: "Shopee trả HTTP 429 quá nhiều yêu cầu", loai: "rate-limit" });
});

test("video: videoStart → hỏi videoStatus (qua các đợt) → kết quả tóm tắt đếm gắn / lỗi / bỏ qua; tiến độ có số đợt", async () => {
  datLai();
  lapTrang((cmd, khoa, lan) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoStart") return { ok: true, started: true };
    if (lan === 1) return { ok: true, running: true, done: false, phase: "preparing", text: null };
    if (lan === 2) return { ok: true, running: true, done: false, phase: "working", batch: 2, text: "SP 5/100" };
    return { ok: true, running: false, done: true, success: true, attached: 190, failed: 3, skipped: 12, unverified: 1, report: "Đã gắn 190 SP\nchi tiết", attachedItems: [{ kind: "live", productId: "9" }], failedItems: [{ kind: "live", productId: "8", reason: "lỗi" }], skippedItems: [] };
  });
  await sa.doSellerApp({ token: "t3", viec: "video", khoa: KHOA, shopId: "777" });
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, true);
  assert.match(ketQua()[0].data.tomTat, /gắn 190, lỗi 3, bỏ qua 12/);
  assert.deepEqual(ketQua()[0].data.attachedItems, [{ kind: "live", productId: "9" }]);
  assert.deepEqual(ketQua()[0].data.failedItems, [{ kind: "live", productId: "8", reason: "lỗi" }]);
  assert.deepEqual(tienDo().map((g) => g.data.text), ["Đang lập kế hoạch gắn video…", "Đang gắn video (đợt 2): SP 5/100"]);
});

test("video: kế hoạch rỗng ⇒ ok:true (nothing); lỗi lập kế hoạch ⇒ ok:false giữ loai no-app của Product Man; không còn gì thì không có gói thứ hai", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: true, nothing: true, report: "Không còn SP nào cần gắn video" };
  });
  await sa.doSellerApp({ token: "t4", viec: "video", khoa: KHOA });
  assert.deepEqual(ketQua().map((g) => g.data), [{ ok: true, viec: "video", tomTat: "Không còn SP nào cần gắn video" }]);

  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: false, reason: "Chưa mở app Shopee Upload / sai cổng (127.0.0.1:17890)", loai: "no-app" };
  });
  await sa.doSellerApp({ token: "t5", viec: "video", khoa: KHOA });
  assert.deepEqual(ketQua().map((g) => g.data.loai), ["no-app"]);
  assert.equal(ketQua().length, 1);
});

test("không trả lời tạm thời (tab chuyển trang, executeScript ném) không làm hỏng lượt; im lặng quá imLangToiDaMs liền ⇒ kết thúc lỗi 'không phản hồi'", async () => {
  datLai();
  lapTrang((cmd, khoa, lan) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    if (lan <= 3) return null;                                   // trang đang chuyển
    return { ok: true, running: false, done: true, success: true, attached: 1, failed: 0, skipped: 0, unverified: 0 };
  }, { ne: (cmd, lan) => cmd === "videoStatus" && lan === 2 });
  await sa.doSellerApp({ token: "t6", viec: "video", khoa: KHOA });
  assert.deepEqual(ketQua().map((g) => g.data.ok), [true]);

  datLai();
  lapTrang((cmd) => (cmd === "ping" ? { ok: true } : cmd === "syncStart" ? { ok: true, started: true } : null));
  await sa.doSellerApp({ token: "t7", viec: "sync", khoa: KHOA });
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, false);
  assert.match(ketQua()[0].data.tomTat, /không phản hồi/);
  assert.equal(ketQua()[0].data.loai, "other");
});

test("không bao giờ ping được (content Product Man chưa nạp) ⇒ lỗi sau choPingMs; thiếu / sai khoá, việc lạ, mất tab shop ⇒ kết quả lỗi NGAY (không bắn lệnh nào)", async () => {
  datLai();
  const { log } = lapTrang(() => null);
  await sa.doSellerApp({ token: "t8", viec: "sync", khoa: KHOA });
  assert.ok(log.every((x) => x.cmd === "ping") && log.length >= 3);
  assert.match(ketQua()[0].data.tomTat, /không phản hồi trong/);
  assert.equal(ketQua()[0].data.loai, "no-ext");   // lỗi hệ thống: app dừng cả lượt, không để từng shop chờ 60 giây

  for (const [lenh, mong] of [
    [{ token: "t9", viec: "sync", khoa: "" }, /khoá/],
    [{ token: "t10", viec: "sync", khoa: "XYZ" }, /khoá/],
    [{ token: "t11", viec: "xoa-het", khoa: KHOA }, /việc không hợp lệ/],
  ]) {
    datLai();
    const l = lapTrang(() => ({ ok: true }));
    await sa.doSellerApp(lenh);
    assert.equal(l.log.length, 0);
    assert.equal(ketQua().length, 1);
    assert.equal(ketQua()[0].data.ok, false);
    assert.match(ketQua()[0].data.tomTat, mong);
  }

  datLai();
  ctx.shopTabId = null;
  const l2 = lapTrang(() => ({ ok: true }));
  await sa.doSellerApp({ token: "t12", viec: "sync", khoa: KHOA });
  assert.equal(l2.log.length, 0);
  assert.equal(ketQua()[0].data.ok, false);
  assert.ok(!b.goi.some((g) => g.action === "error"));
});

test("tab ở trang captcha / đăng nhập / ngoài Seller Centre ⇒ kết quả loai captcha / login (không bắn lệnh); shop trong tab KHÁC shop yêu cầu ⇒ lỗi, không start", async () => {
  for (const [url, loai] of [
    ["https://banhang.shopee.vn/verify/traffic", "captcha"],
    ["https://banhang.shopee.vn/login", "login"],
    ["https://accounts.shopee.vn/signin", "login"],
  ]) {
    datLai(url);
    const l = lapTrang(() => ({ ok: true }));
    await sa.doSellerApp({ token: "tc", viec: "video", khoa: KHOA });
    assert.equal(l.log.length, 0, url);
    assert.equal(ketQua()[0].data.loai, loai, url);
  }
  datLai();
  const l = lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "999" } : { ok: true }));
  await sa.doSellerApp({ token: "tk", viec: "sync", khoa: KHOA, shopId: 777 });
  assert.deepEqual(l.log.map((x) => x.cmd), ["ping"]);
  assert.match(ketQua()[0].data.tomTat, /KHÁC shop yêu cầu/);
});

test("Product Man bận (busy) ở lần start đầu ⇒ lỗi; start không trả lời rồi retry thấy busy ⇒ coi như đã bắt đầu (không lỗi oan)", async () => {
  datLai();
  lapTrang((cmd) => (cmd === "ping" ? { ok: true } : { ok: false, reason: "busy" }));
  await sa.doSellerApp({ token: "tb1", viec: "sync", khoa: KHOA });
  assert.equal(ketQua()[0].data.ok, false);
  assert.match(ketQua()[0].data.tomTat, /bận/);

  datLai();
  lapTrang((cmd, khoa, lan) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "syncStart") return lan === 1 ? null : { ok: false, reason: "busy" };
    return { ok: true, running: false, done: true, result: { ok: true, text: "xong" } };
  });
  await sa.doSellerApp({ token: "tb2", viec: "sync", khoa: KHOA });
  assert.deepEqual(ketQua().map((g) => g.data.ok), [true]);
});

test("huỷ: sellerAppStop dừng hỏi, gửi videoStop (video) và KHÔNG có gói kết quả nào; đồng bộ thì chỉ dừng hỏi (không có lệnh dừng)", async () => {
  datLai();
  const { log } = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    if (cmd === "videoStop") return { ok: true, text: "Đã nhận lệnh dừng" };
    return { ok: true, running: true, done: false, phase: "working", text: "SP 1/9" };
  });
  const chay = sa.doSellerApp({ token: "th1", viec: "video", khoa: KHOA });
  await cho(80);
  await sa.doSellerAppStop({ token: "th1" });
  await chay;
  assert.equal(ketQua().length, 0);
  assert.equal(log.filter((x) => x.cmd === "videoStop").length, 1);
  const soHoi = log.filter((x) => x.cmd === "videoStatus").length;
  await cho(60);
  assert.equal(log.filter((x) => x.cmd === "videoStatus").length, soHoi, "đã dừng hỏi");

  datLai();
  const l2 = lapTrang((cmd) => (cmd === "ping" ? { ok: true } : cmd === "syncStart" ? { ok: true, started: true } : { ok: true, running: true, done: false, text: "đang đọc" }));
  const c2 = sa.doSellerApp({ token: "th2", viec: "sync", khoa: KHOA });
  await cho(60);
  await sa.doSellerAppStop({ token: "th2" });
  await c2;
  assert.equal(ketQua().length, 0);
  assert.ok(!l2.log.some((x) => x.cmd === "videoStop"));

  datLai();
  const l3 = lapTrang(() => ({ ok: true }));
  await sa.doSellerAppStop({ token: "khong-co" });          // không có lượt, không có viec ⇒ không làm gì, không ném
  await sa.doSellerAppStop({ token: "khong-co", viec: "video", khoa: KHOA });   // không có lượt nhưng có viec+khoa ⇒ vẫn gửi videoStop vào tab shop hiện tại
  assert.deepEqual(l3.log.map((x) => x.cmd), ["videoStop"]);
});

test("lệnh trùng token khi lượt đang chạy bị bỏ (không chạy hai lượt song song)", async () => {
  datLai();
  const { log } = lapTrang((cmd) => (cmd === "ping" ? { ok: true } : cmd === "syncStart" ? { ok: true, started: true } : { ok: true, running: true, done: false, text: "x" }));
  const a = sa.doSellerApp({ token: "td", viec: "sync", khoa: KHOA });
  await cho(40);
  await sa.doSellerApp({ token: "td", viec: "sync", khoa: KHOA });
  assert.equal(log.filter((x) => x.cmd === "syncStart").length, 1);
  await sa.doSellerAppStop({ token: "td" });
  await a;
});

test("phanLoaiLoi + chuTienDo + tomTatVideo: bảng ca khớp bản của Product Man (app-drive.js classifyError — cùng bộ ca)", async () => {
  const bang = [
    ["Chưa mở app Shopee Upload / sai cổng (127.0.0.1:17890) — mở app rồi thử lại", "no-app"],
    ["App Shopee Upload từ chối kế hoạch video (HTTP 409)", "other"],
    ["App Shopee Upload từ chối kế hoạch video (HTTP 429)", "other"],
    ["App Shopee Upload từ chối token (HTTP 401)", "other"],
    ["Hub từ chối token (HTTP 401)", "hub"],
    ["Hub trả HTTP 429 quá tải", "hub"],
    ["Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút", "rate-limit"],
    ["Shopee trả HTTP 401", "login"],
    ["Shopee trả HTTP 429 quá nhiều yêu cầu", "rate-limit"],
    ["Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút rồi chạy lại phần còn lại [lệnh: /api/v3/mpsku/list/v2/get_product_list]", "rate-limit"],
    ["lỗi gọi Shopee: Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút [lệnh: /api/v3/mpsku/list/v2/get_product_list] (chưa gửi gì lên Hub)", "rate-limit"],
    ["lỗi gọi Shopee: HTTP 403 [lệnh: /api/v3/mpsku/list/v2/get_product_list]", "other"],
    ["rơi trang /verify/traffic", "captcha"],
    ["phiên Shopee chưa đăng nhập", "login"],
    ["lỗi lạ", "other"],
    ["", "other"],
  ];
  for (const [t, l] of bang) assert.equal(sa.phanLoaiLoi(t), l, t);
  // Bản của Product Man: nạp app-drive.js vào vm và so cùng bảng.
  const vm = await import("node:vm");
  const src = fs.readFileSync(path.join(GOC, "..", "shopee-seller-sync", "app-drive.js"), "utf8");
  if (src) {
    const c = vm.createContext({ URL, JSON, Math, Date, Promise });
    vm.runInContext(src, c);
    for (const [t, l] of bang) assert.equal(vm.runInContext("globalThis", c).__shopeeSellerAppDrive.classifyError(t), l, t);
  }
  assert.equal(sa.chuTienDo("deleteDrafts", { phase: "preparing" }), "Đang chuẩn bị xoá bản nháp…");
  assert.equal(sa.chuTienDo("deleteDrafts", { phase: "navigating" }), "Đang chuyển sang trang Bản nháp…");
  assert.equal(sa.chuTienDo("deleteDrafts", { phase: "navigating", text: "đang sang trang" }), "đang sang trang");
  assert.equal(sa.chuTienDo("deleteDrafts", { phase: "deleting", text: "Đang xoá lô 2/5" }), "Đang xoá bản nháp: Đang xoá lô 2/5");
  assert.equal(sa.chuTienDo("sync", { text: "đang đọc" }), "đang đọc");
  assert.equal(sa.chuTienDo("video", { phase: "working", batch: 1, text: "SP 1/2" }), "Đang gắn video: SP 1/2");
  assert.match(sa.tomTatVideo({ nothing: true, report: "không có" }), /không có/);
});

test("hàm tiêm pageGuiLenhSellerApp: chạy THẬT với window giả — bắn đúng khuôn tin tới đúng origin, nhận đúng câu trả lời cùng id (bỏ qua tin khác id / khác nguồn), hết hạn ⇒ khongTraLoi", async () => {
  const dang = [];
  const posted = [];
  const win = {
    location: { origin: "https://banhang.shopee.vn" },
    addEventListener: (t, f) => { if (t === "message") dang.push(f); },
    removeEventListener: (t, f) => { const i = dang.indexOf(f); if (i >= 0) dang.splice(i, 1); },
    postMessage: (m, o) => { posted.push({ m, o }); },
  };
  const truoc = globalThis.window;
  globalThis.window = win;
  try {
    const p = sa.pageGuiLenhSellerApp(KHOA, "ping", 500);
    assert.equal(posted.length, 1);
    assert.equal(posted[0].o, "https://banhang.shopee.vn");
    assert.deepEqual({ ...posted[0].m, id: "x" }, { __ssApp: true, id: "x", khoa: KHOA, cmd: "ping" });
    const id = posted[0].m.id;
    for (const f of [...dang]) {
      f({ source: win, data: { __ssAppReply: true, id: "id-khac", ok: true } });          // khác id
      f({ source: {}, data: { __ssAppReply: true, id, ok: true, sai: "nguồn" } });         // khác nguồn
      f({ source: win, data: { __ssAppReply: true, id, ok: true, shopId: "777" } });
    }
    assert.deepEqual(await p, { __ssAppReply: true, id, ok: true, shopId: "777" });
    assert.equal(dang.length, 0, "đã gỡ listener");
    assert.deepEqual(await sa.pageGuiLenhSellerApp(KHOA, "ping", 20), { ok: false, khongTraLoi: true });
    assert.equal(dang.length, 0);
  } finally {
    globalThis.window = truoc;
  }
});

test("L2/M1: lượt video lỗi ở MỌI đường thoát sau khi đã gửi videoStart ⇒ gửi videoStop (trước gói kết quả); lỗi trước khi start / lượt đã báo xong ⇒ không có videoStop", async () => {
  // (a) mất tab giữa lúc hỏi trạng thái
  datLai();
  const la = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    if (cmd === "videoStatus") { st.datLai(); b.lay(); return { ok: true, running: true, done: false, phase: "working", text: "x" }; }
    return { ok: true, text: "đã nhận dừng" };
  });
  await sa.doSellerApp({ token: "s1", viec: "video", khoa: KHOA });
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, false);
  assert.ok(la.log.some((x) => x.cmd === "videoStop"), "mất tab giữa chừng phải gửi videoStop");

  // (b) im lặng quá hạn
  datLai();
  const lb = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    return null;
  });
  await sa.doSellerApp({ token: "s2", viec: "video", khoa: KHOA });
  assert.match(ketQua()[0].data.tomTat, /không phản hồi suốt/);
  assert.equal(lb.log.filter((x) => x.cmd === "videoStop").length, 1);

  // (c) start không trả lời (câu trả lời có thể đã mất, lượt có thể đã chạy)
  datLai();
  const lc = lapTrang((cmd) => (cmd === "ping" ? { ok: true } : null));
  await sa.doSellerApp({ token: "s3", viec: "video", khoa: KHOA });
  assert.equal(ketQua()[0].data.ok, false);
  assert.equal(lc.log.filter((x) => x.cmd === "videoStop").length, 1);
  const iStop = lc.log.findIndex((x) => x.cmd === "videoStop");
  assert.ok(iStop > lc.log.findIndex((x) => x.cmd === "videoStart"));

  // (d) không ping được: chưa start ⇒ KHÔNG gửi videoStop
  datLai();
  const ld = lapTrang(() => null);
  await sa.doSellerApp({ token: "s4", viec: "video", khoa: KHOA });
  assert.equal(ld.log.filter((x) => x.cmd === "videoStop").length, 0);

  // (e) Product Man đã báo xong (thất bại) ⇒ không còn lượt nào để dừng
  datLai();
  const le = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: false, reason: "đã dừng theo yêu cầu", loai: "other", attached: 2, failed: 0, skipped: 0 };
  });
  await sa.doSellerApp({ token: "s5", viec: "video", khoa: KHOA });
  assert.equal(le.log.filter((x) => x.cmd === "videoStop").length, 0);
});

test("M1: video xong nhưng bị dừng / ngắt giữa chừng ⇒ ok:false, tóm tắt có lý do dừng; loai suy từ lý do", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: false, reason: "đã dừng theo yêu cầu", loai: "other", attached: 7, failed: 1, skipped: 0, report: "Đã gắn 7" };
  });
  await sa.doSellerApp({ token: "m1", viec: "video", khoa: KHOA });
  const d = ketQua()[0].data;
  assert.equal(d.ok, false);
  assert.equal(d.loai, "other");
  assert.match(d.tomTat, /dừng giữa chừng: gắn 7, lỗi 1/);
  assert.match(d.tomTat, /Lý do: đã dừng theo yêu cầu/);
  assert.match(sa.tomTatVideo({ success: true, attached: 1, failed: 0, skipped: 0 }), /^Gắn video xong: gắn 1/);

  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: false, reason: "Shopee đang giới hạn tần suất (HTTP 429)", loai: "rate-limit", attached: 0, failed: 1, skipped: 0 };
  });
  await sa.doSellerApp({ token: "m1b", viec: "video", khoa: KHOA });
  assert.deepEqual([ketQua()[0].data.ok, ketQua()[0].data.loai], [false, "rate-limit"]);
});

test("M2/M3: lỗi Hub từ Product Man ⇒ loai hub; LOAI_KET_QUA có hub + no-ext; lượt vừa nhận lệnh gửi ĐÚNG MỘT gói NHẬN (nhan:true) có đúng token trước mọi lệnh vào trang", async () => {
  assert.ok(sa.LOAI_KET_QUA.includes("hub") && sa.LOAI_KET_QUA.includes("no-ext"));
  datLai();
  const l = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "syncStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, result: { ok: false, text: null }, error: "Hub từ chối token (HTTP 401)" };
  });
  await sa.doSellerApp({ token: "h1", viec: "sync", khoa: KHOA });
  assert.deepEqual([ketQua()[0].data.ok, ketQua()[0].data.loai], [false, "hub"]);
  assert.equal(goiNhan().length, 1);
  assert.equal(goiNhan()[0].token, "h1");
  assert.ok(b.goi.indexOf(goiNhan()[0]) < b.goi.indexOf(ketQua()[0]));
  void l;
});

// ───────────────────────────── Xoá bản nháp tự động (plan 2026-12-10) ─────────────────────────────

test("deleteDrafts: ping → deleteDraftsStart → hỏi deleteDraftsStatus tới khi xong → ĐÚNG MỘT gói kết quả ok (chữ của Product Man); tiến độ 'Đang xoá bản nháp: …'", async () => {
  datLai();
  const { log } = lapTrang((cmd, khoa, lan) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "deleteDraftsStart") return { ok: true, started: true };
    if (lan === 1) return { ok: true, running: true, done: false, phase: "preparing", text: null };
    if (lan === 2) return { ok: true, running: true, done: false, phase: "deleting", text: "Đang xoá lô 2/5", count: 100 };
    return { ok: true, running: false, done: true, success: true, nothing: false, count: 100, text: "✓ Đã xoá 100/100 bản nháp của Shop A" };
  });
  await sa.doSellerApp({ token: "d1", viec: "deleteDrafts", khoa: KHOA, shopId: "777" });
  assert.deepEqual(log.map((x) => x.cmd), ["ping", "deleteDraftsStart", "deleteDraftsStatus", "deleteDraftsStatus", "deleteDraftsStatus"]);
  assert.deepEqual(ketQua().map((g) => g.data), [{ ok: true, viec: "deleteDrafts", tomTat: "✓ Đã xoá 100/100 bản nháp của Shop A" }]);
  assert.deepEqual(tienDo().map((g) => g.data.text), ["Đang chuẩn bị xoá bản nháp…", "Đang xoá bản nháp: Đang xoá lô 2/5"]);
  assert.ok(!log.some((x) => x.cmd === "deleteDraftsStop"));
});

test("deleteDrafts: shop không có bản nháp ⇒ ok:true 'không có bản nháp'; thất bại ⇒ ok:false giữ loai của Product Man VÀ gửi deleteDraftsStop (trước gói kết quả) nhưng KHÔNG gửi khi Product Man đã báo xong", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "deleteDraftsStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: true, nothing: true, count: 0, text: "Shop A không có bản nháp nào để xoá." };
  });
  await sa.doSellerApp({ token: "d2", viec: "deleteDrafts", khoa: KHOA, shopId: "777" });
  assert.deepEqual(ketQua().map((g) => g.data), [{ ok: true, viec: "deleteDrafts", tomTat: "Shop không có bản nháp nào để xoá." }]);

  datLai();
  const l = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "deleteDraftsStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: false, reason: "Shopee hiện trang /verify/traffic", loai: "captcha" };
  });
  await sa.doSellerApp({ token: "d3", viec: "deleteDrafts", khoa: KHOA, shopId: "777" });
  assert.deepEqual(ketQua().map((g) => [g.data.ok, g.data.loai]), [[false, "captcha"]]);
  assert.ok(!l.log.some((x) => x.cmd === "deleteDraftsStop"), "Product Man đã báo xong ⇒ không còn lượt để dừng");

  datLai();   // lỗi trước khi Product Man báo (im lặng quá hạn) ⇒ phải dừng lượt xoá đang có thể chạy trong trang
  const l2 = lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "777" } : cmd === "deleteDraftsStart" ? { ok: true, started: true } : cmd === "deleteDraftsStop" ? { ok: true } : null));
  await sa.doSellerApp({ token: "d4", viec: "deleteDrafts", khoa: KHOA, shopId: "777" });
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, false);
  assert.ok(l2.log.some((x) => x.cmd === "deleteDraftsStop"));
});

test("deleteDrafts: shopId được chuyển vào lệnh deleteDraftsStart (để app-drive.js đối chiếu lần nữa); thiếu shopId / tab không báo shop / tab ở shop khác ⇒ KHÔNG gửi start, một gói lỗi 'sai shop'", async () => {
  datLai();
  const l = lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "777" } : cmd === "deleteDraftsStart" ? { ok: true, started: true } : { ok: true, running: false, done: true, success: true, nothing: true, text: "x" }));
  await sa.doSellerApp({ token: "s1", viec: "deleteDrafts", khoa: KHOA, shopId: "777" });
  assert.deepEqual(l.log.filter((x) => x.cmd === "deleteDraftsStart").map((x) => x.shopId), ["777"]);
  assert.equal(l.log.find((x) => x.cmd === "ping").shopId, undefined);
  for (const [i, [cmd, pong]] of [[{ shopId: undefined }, { ok: true, shopId: "777" }], [{ shopId: "777" }, { ok: true }], [{ shopId: "777" }, { ok: true, shopId: "778" }]].entries()) {
    datLai();
    const k = lapTrang((c) => (c === "ping" ? pong : { ok: true, started: true }));
    await sa.doSellerApp({ token: "m" + i, viec: "deleteDrafts", khoa: KHOA, ...cmd });
    assert.ok(!k.log.some((x) => x.cmd === "deleteDraftsStart"), "m" + i);
    assert.deepEqual(ketQua().map((g) => g.data.ok), [false], "m" + i);
  }
});

test("xoá (deleteDrafts + deleteLive): ping KHÔNG có shopId (URL không còn cnsc_shop_id) ⇒ hỏi lệnh `shopId` (shop_info): khớp ⇒ chạy tiếp; lệch / xung đột / không có / không trả lời ⇒ KHÔNG gửi start", async () => {
  for (const viec of ["deleteDrafts", "deleteLive"]) {
    const start = viec + "Start";
    const kich = (traShop) => (cmd) => (cmd === "ping" ? { ok: true, shopId: null } : cmd === "shopId" ? traShop : cmd === start ? { ok: true, started: true } : { ok: true, running: false, done: true, success: true, nothing: true, text: "x" });
    datLai();
    const l1 = lapTrang(kich({ ok: true, shopId: "777", nguon: "shop_info", mismatch: false }));
    await sa.doSellerApp({ token: "a" + viec, viec, khoa: KHOA, shopId: "777" });
    assert.deepEqual(l1.log.map((x) => x.cmd).slice(0, 3), ["ping", "shopId", start], viec);
    assert.deepEqual(ketQua().map((g) => g.data.ok), [true], viec);
    for (const [ten, tra] of [["shop_info khác", { ok: true, shopId: "778", nguon: "shop_info", mismatch: false }], ["URL xung đột shop_info", { ok: true, shopId: null, nguon: "xung-dot", mismatch: true }], ["không có id", { ok: true, shopId: null, nguon: null, mismatch: false }], ["không trả lời", null]]) {
      datLai();
      const l = lapTrang(kich(tra));
      await sa.doSellerApp({ token: "b" + viec + ten, viec, khoa: KHOA, shopId: "777" });
      assert.ok(!l.log.some((x) => x.cmd === start), viec + " " + ten);
      assert.deepEqual(ketQua().map((g) => g.data.ok), [false], viec + " " + ten);
    }
  }
});

test("xoá: shop_info lỗi ⇒ phân loại bằng bộ phân loại sẵn có (429 ⇒ rate-limit, đăng nhập ⇒ login dừng NGAY; HTTP 403 ⇒ thử lại 3 lần rồi báo nguyên văn); lỗi tạm rồi thành công ⇒ chạy tiếp; mismatch nêu cả hai id", async () => {
  const kich = (traShop) => (cmd) => (cmd === "ping" ? { ok: true, shopId: null } : cmd === "shopId" ? traShop() : cmd === "deleteLiveStart" ? { ok: true, started: true } : { ok: true, running: false, done: true, success: true, nothing: true, text: "x" });
  const loi = (error) => ({ ok: true, shopId: null, nguon: null, mismatch: false, error });
  for (const [ten, error, loai, soLan] of [["429", "Shopee đang giới hạn tần suất (429)", "rate-limit", 1], ["đăng nhập", "không đọc được cookie SPC_CDS — đăng nhập lại Seller Centre rồi thử lại", "login", 1], ["403", "HTTP 403", "other", 3]]) {
    datLai();
    const l = lapTrang(kich(() => loi(error)));
    await sa.doSellerApp({ token: "r" + ten, viec: "deleteLive", khoa: KHOA, shopId: "777" });
    assert.ok(!l.log.some((x) => x.cmd === "deleteLiveStart"), ten);
    assert.equal(l.log.filter((x) => x.cmd === "shopId").length, soLan, ten);
    const kq = ketQua().at(-1).data;
    assert.deepEqual([kq.ok, kq.loai], [false, loai], ten);
    assert.ok(kq.tomTat.includes(error), ten);
  }
  datLai();
  let lan = 0;
  const l2 = lapTrang(kich(() => (++lan < 2 ? loi("HTTP 500") : { ok: true, shopId: "777", nguon: "shop_info", mismatch: false, error: null })));
  await sa.doSellerApp({ token: "tam", viec: "deleteLive", khoa: KHOA, shopId: "777" });
  assert.ok(l2.log.some((x) => x.cmd === "deleteLiveStart"), "lỗi tạm thử lại rồi chạy");
  datLai();
  const l3 = lapTrang(kich(() => ({ ok: true, shopId: null, nguon: "xung-dot", mismatch: true, urlShopId: "777", infoShopId: "778", error: null })));
  await sa.doSellerApp({ token: "lech", viec: "deleteDrafts", khoa: KHOA, shopId: "777" });
  assert.ok(!l3.log.some((x) => x.cmd === "deleteDraftsStart"));
  const t = ketQua().at(-1).data.tomTat;
  assert.ok(t.includes("778") && t.includes("777") && t.includes("shop_info") && t.includes("URL"), t);
});

test("ping CÓ shopId (URL) ⇒ KHÔNG hỏi lệnh `shopId` (không thêm vòng chậm); việc không phải xoá không bao giờ hỏi", async () => {
  datLai();
  const l = lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "777" } : cmd === "deleteLiveStart" ? { ok: true, started: true } : { ok: true, running: false, done: true, success: true, nothing: true, text: "x" }));
  await sa.doSellerApp({ token: "u1", viec: "deleteLive", khoa: KHOA, shopId: "777" });
  assert.ok(!l.log.some((x) => x.cmd === "shopId"));
  datLai();
  const l2 = lapTrang((cmd) => (cmd === "ping" ? { ok: true } : cmd === "syncStart" ? { ok: true, started: true } : { ok: true, running: false, done: true, result: { ok: true, text: "x" } }));
  await sa.doSellerApp({ token: "u2", viec: "sync", khoa: KHOA });
  assert.ok(!l2.log.some((x) => x.cmd === "shopId"));
});

test("deleteDrafts: sellerAppStop gửi deleteDraftsStop + dừng hỏi, KHÔNG có gói kết quả; sync vẫn chỉ dừng hỏi", async () => {
  datLai();
  const l = lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "777" } : cmd === "deleteDraftsStart" ? { ok: true, started: true } : cmd === "deleteDraftsStop" ? { ok: true } : { ok: true, running: true, done: false, phase: "deleting", text: "x" }));
  const chay = sa.doSellerApp({ token: "d5", viec: "deleteDrafts", khoa: KHOA, shopId: "777" });
  await cho(80);
  await sa.doSellerAppStop({ token: "d5" });
  await chay;
  assert.ok(l.log.some((x) => x.cmd === "deleteDraftsStop"));
  assert.equal(ketQua().length, 0);
});

// ───────────────────────────── Xoá SP đang bán theo yêu cầu (tự xoá, plan 2026-12-11) ─────────────────────────────

test("deleteLive: ping → deleteLiveStart (mang shopId) → deleteLiveStatus tới khi xong → ĐÚNG MỘT gói ok; tiến độ 'Đang xoá SP đang bán: …'", async () => {
  datLai();
  const { log } = lapTrang((cmd, khoa, lan) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "deleteLiveStart") return { ok: true, started: true };
    if (lan === 1) return { ok: true, running: true, done: false, phase: "preparing", text: null };
    if (lan === 2) return { ok: true, running: true, done: false, phase: "deleting", text: "Đang xoá lô 1/3", count: 50 };
    return { ok: true, running: false, done: true, success: true, nothing: false, count: 50, text: "✓ Đã xoá 50/50 SP của Shop A" };
  });
  await sa.doSellerApp({ token: "l1", viec: "deleteLive", khoa: KHOA, shopId: "777" });
  assert.deepEqual(log.map((x) => x.cmd), ["ping", "deleteLiveStart", "deleteLiveStatus", "deleteLiveStatus", "deleteLiveStatus"]);
  assert.deepEqual(log.filter((x) => x.cmd === "deleteLiveStart").map((x) => x.shopId), ["777"]);
  assert.deepEqual(ketQua().map((g) => g.data), [{ ok: true, viec: "deleteLive", tomTat: "✓ Đã xoá 50/50 SP của Shop A" }]);
  assert.deepEqual(tienDo().map((g) => g.data.text), ["Đang đọc yêu cầu xoá + SP đang bán để lập kế hoạch…", "Đang xoá SP đang bán: Đang xoá lô 1/3"]);
  assert.ok(!log.some((x) => x.cmd === "deleteLiveStop"));
});

test("deleteLive: thiếu shopId / tab không báo shop / tab ở shop khác ⇒ KHÔNG gửi start, một gói lỗi", async () => {
  for (const [i, [cmd, pong]] of [[{ shopId: undefined }, { ok: true, shopId: "777" }], [{ shopId: "777" }, { ok: true }], [{ shopId: "777" }, { ok: true, shopId: "778" }]].entries()) {
    datLai();
    const k = lapTrang((c) => (c === "ping" ? pong : { ok: true, started: true }));
    await sa.doSellerApp({ token: "ml" + i, viec: "deleteLive", khoa: KHOA, ...cmd });
    assert.ok(!k.log.some((x) => x.cmd === "deleteLiveStart"), "ml" + i);
    assert.deepEqual(ketQua().map((g) => g.data.ok), [false], "ml" + i);
  }
});

test("deleteLive: không có yêu cầu ⇒ ok 'nothing'; thất bại ⇒ ok:false giữ loai + gửi deleteLiveStop (trừ khi Product Man đã báo xong); sellerAppStop gửi deleteLiveStop rồi chờ trang xong (xem test kế) — gói đã-dừng duy nhất", async () => {
  datLai();
  lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "777" } : cmd === "deleteLiveStart" ? { ok: true, started: true } : { ok: true, running: false, done: true, success: true, nothing: true, text: "Hub không có yêu cầu xoá nào" }));
  await sa.doSellerApp({ token: "l2", viec: "deleteLive", khoa: KHOA, shopId: "777" });
  assert.deepEqual(ketQua().map((g) => g.data), [{ ok: true, viec: "deleteLive", tomTat: "Hub không có yêu cầu xoá nào" }]);

  datLai();
  const l = lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "777" } : cmd === "deleteLiveStart" ? { ok: true, started: true } : { ok: true, running: false, done: true, success: false, reason: "Shopee trả HTTP 429", loai: "rate-limit" }));
  await sa.doSellerApp({ token: "l3", viec: "deleteLive", khoa: KHOA, shopId: "777" });
  assert.deepEqual(ketQua().map((g) => [g.data.ok, g.data.loai]), [[false, "rate-limit"]]);
  assert.ok(!l.log.some((x) => x.cmd === "deleteLiveStop"));

  datLai();
  const k = lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "777" } : cmd === "deleteLiveStart" ? { ok: true, started: true } : cmd === "deleteLiveStop" ? { ok: true } : { ok: true, running: true, done: false, phase: "deleting", text: "x" }));
  const chay = sa.doSellerApp({ token: "l4", viec: "deleteLive", khoa: KHOA, shopId: "777" });
  await cho(80);
  await sa.doSellerAppStop({ token: "l4" });
  await chay;
  assert.ok(k.log.some((x) => x.cmd === "deleteLiveStop"));
  assert.equal(ketQua().length, 1);   // gói "đã dừng" sau khi chờ (hết hạn vì trang giả luôn running)
});

test("deleteLive + Dừng: gửi deleteLiveStop rồi CHỜ trang báo lượt xoá kết thúc (deleteLiveStatus done) mới gửi MỘT gói 'đã dừng' cho app (để app đóng Brave sau); hết hạn mà chưa xong vẫn gói, nói rõ chưa xác nhận", async () => {
  datLai();
  let daDung = false, soHoiSauDung = 0;
  const l = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "deleteLiveStart") return { ok: true, started: true };
    if (cmd === "deleteLiveStop") { daDung = true; return { ok: true }; }
    if (daDung) { soHoiSauDung++; return soHoiSauDung < 3 ? { ok: true, running: true, done: false, phase: "deleting", text: "lô dở" } : { ok: true, running: false, done: true, success: false, reason: "đã dừng theo yêu cầu", loai: "other" }; }
    return { ok: true, running: true, done: false, phase: "deleting", text: "Đang xoá lô 1/3" };
  });
  const chay = sa.doSellerApp({ token: "dl-dung", viec: "deleteLive", khoa: KHOA, shopId: "777" });
  await cho(80);
  await sa.doSellerAppStop({ token: "dl-dung" });
  await chay;
  assert.equal(l.log.filter((x) => x.cmd === "deleteLiveStop").length, 1);
  assert.ok(soHoiSauDung >= 3, "phải hỏi tới khi trang báo xong");
  const kq = ketQua();
  assert.equal(kq.length, 1);
  assert.deepEqual([kq[0].token, kq[0].data.ok, kq[0].data.viec], ["dl-dung", false, "deleteLive"]);
  assert.match(kq[0].data.tomTat, /đã dừng theo yêu cầu/);

  datLai();
  lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "777" } : cmd === "deleteLiveStart" ? { ok: true, started: true } : cmd === "deleteLiveStop" ? { ok: true } : { ok: true, running: true, done: false, text: "kẹt" }));
  const c2 = sa.doSellerApp({ token: "dl-ket", viec: "deleteLive", khoa: KHOA, shopId: "777" });
  await cho(80);
  await sa.doSellerAppStop({ token: "dl-ket" });
  await c2;
  const k2 = ketQua();
  assert.equal(k2.length, 1);
  assert.match(k2[0].data.tomTat, /hết hạn chờ/);

  // xoá NHÁP / video / đồng bộ: KHÔNG chờ, KHÔNG gói kết quả (hành vi cũ)
  datLai();
  lapTrang((cmd) => (cmd === "ping" ? { ok: true, shopId: "777" } : cmd === "deleteDraftsStart" ? { ok: true, started: true } : cmd === "deleteDraftsStop" ? { ok: true } : { ok: true, running: true, done: false, text: "x" }));
  const c3 = sa.doSellerApp({ token: "dn-dung", viec: "deleteDrafts", khoa: KHOA, shopId: "777" });
  await cho(80);
  await sa.doSellerAppStop({ token: "dn-dung" });
  await c3;
  assert.equal(ketQua().length, 0);
});

test("publishDrafts: sellerAppStop cắt vòng hỏi vẫn gửi ĐÚNG MỘT gói «đã dừng theo yêu cầu», không chờ như deleteLive", async () => {
  datLai();
  const { log } = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "publishStart") return { ok: true, started: true };
    if (cmd === "publishStop") return { ok: true, text: "Đã nhận lệnh dừng" };
    return { ok: true, running: true, done: false, phase: "publishing", text: "Đang bấm Hiển thị vòng 2…" };
  });
  const chay = sa.doSellerApp({ token: "pub-dung", viec: "publishDrafts", khoa: KHOA });
  await cho(80);
  const truoc = Date.now();
  await sa.doSellerAppStop({ token: "pub-dung" });
  assert.ok(Date.now() - truoc < 500, "không chờ 60 giây như deleteLive");
  await chay;
  const kq = ketQua();
  assert.equal(kq.length, 1);
  assert.equal(kq[0].token, "pub-dung");
  assert.deepEqual(kq[0].data, { ok: false, viec: "publishDrafts", tomTat: "đã dừng theo yêu cầu", loai: "other" });
  assert.equal(log.filter((x) => x.cmd === "publishStop").length, 1);
  const soHoi = log.filter((x) => x.cmd === "publishStatus").length;
  await cho(60);
  assert.equal(log.filter((x) => x.cmd === "publishStatus").length, soHoi, "đã dừng hỏi");

  // Lượt đã chốt kết quả: Dừng không gửi thêm gói.
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "publishStart") return { ok: true, started: true };
    if (cmd === "publishStop") return { ok: true };
    return { ok: true, running: false, done: true, success: true, text: "✓ Xong: đã hết bản nháp." };
  });
  await sa.doSellerApp({ token: "pub-xong", viec: "publishDrafts", khoa: KHOA });
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, true);
  await sa.doSellerAppStop({ token: "pub-xong" });
  assert.equal(ketQua().length, 1);
});

test("deleteLive: Product Man báo xong KÈM SP bị Shopee khoá ⇒ MỘT gói ok:true + canhBao 'sp-bi-khoa' + tomTat = ghi chú; không khoá ⇒ không có canhBao", async () => {
  datLai();
  const ghiChu = "đã xoá 1/2 — 1 SP không xoá được: SP đang trong chương trình khuyến mãi (id 56020012051)";
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "deleteLiveStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: true, nothing: false, count: 2, text: "dài dòng", khoaIds: [56020012051], ghiChu };
  });
  await sa.doSellerApp({ token: "kh1", viec: "deleteLive", khoa: KHOA, shopId: "777" });
  assert.deepEqual(ketQua().map((g) => g.data), [{ ok: true, viec: "deleteLive", tomTat: ghiChu, canhBao: "sp-bi-khoa" }]);
});

test("sellerApp việc video chuyển itemIds xuống tin trang; không có itemIds thì videoStart như cũ", async () => {
  datLai();
  const { log } = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: true, attached: 1, failed: 0, skipped: 0 };
  });
  await sa.doSellerApp({ token: "vid-ids", viec: "video", khoa: KHOA, shopId: "777", itemIds: ["live:11", "draft:22"] });
  const start = log.find((x) => x.cmd === "videoStart");
  assert.deepEqual(start.itemIds, ["live:11", "draft:22"]);

  datLai();
  const { log: log2 } = lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: true, attached: 1, failed: 0, skipped: 0 };
  });
  await sa.doSellerApp({ token: "vid-cu", viec: "video", khoa: KHOA, shopId: "777" });
  const start2 = log2.find((x) => x.cmd === "videoStart");
  assert.equal(start2.itemIds, undefined);
});

test("sellerApp việc videoList: ping rồi videoList, gói kết quả mang items", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoList") return { ok: true, items: [{ kind: "live", productId: "5" }], remaining: 0 };
    return { ok: false };
  });
  await sa.doSellerApp({ token: "vl1", viec: "videoList", khoa: KHOA });
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, true);
  assert.equal(ketQua()[0].data.viec, "videoList");
  assert.deepEqual(ketQua()[0].data.items, [{ kind: "live", productId: "5" }]);
});

test("sellerApp việc videoList: start rồi hỏi status, chuyển nhịp i/n về app", async () => {
  datLai();
  const { log } = lapTrang((cmd, khoa, lan) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoList") return { ok: true, started: true };
    if (cmd === "videoListStatus") {
      if (lan === 1) return { ok: true, running: true, done: false, text: "Đang kiểm SP đã có video chưa: 1/9…" };
      if (lan === 2) return { ok: true, running: true, done: false, text: "Đang kiểm SP đã có video chưa: 4/9…" };
      return { ok: true, running: false, done: true, success: true, items: [{ kind: "live", productId: "5" }], remaining: 0 };
    }
    return { ok: false };
  });
  await sa.doSellerApp({ token: "vl2", viec: "videoList", khoa: KHOA });
  assert.ok(log.some((x) => x.cmd === "videoListStatus"));
  const nhip = tienDo().map((g) => g.data.text);
  assert.ok(nhip.some((t) => String(t).includes("Đang kiểm SP đã có video chưa: 1/9")));
  assert.ok(nhip.some((t) => String(t).includes("Đang kiểm SP đã có video chưa: 4/9")));
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, true);
  assert.deepEqual(ketQua()[0].data.items, [{ kind: "live", productId: "5" }]);
});

test("videoListMs không cắt đếm ở 15 phút", () => {
  assert.ok(sa.HAN_SELLER_APP.videoListMs > 900_000, String(sa.HAN_SELLER_APP.videoListMs));
});

test("sellerApp videoList: soLoiDoc > 0 ⇒ ok false, không coi là đếm xong", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoList") return { ok: true, started: true };
    if (cmd === "videoListStatus") return { ok: true, running: false, done: true, success: true, items: [{ kind: "live", productId: "5" }], soLoiDoc: 2, remaining: 0 };
    return { ok: false };
  });
  await sa.doSellerApp({ token: "vl-loi-doc", viec: "videoList", khoa: KHOA });
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, false);
  assert.equal(ketQua()[0].data.soLoiDoc, 2);
});

test("sellerApp videoList: success mà thiếu items ⇒ ok false", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoList") return { ok: true, started: true };
    if (cmd === "videoListStatus") return { ok: true, running: false, done: true, success: true, remaining: 0 };
    return { ok: false };
  });
  await sa.doSellerApp({ token: "vl-thieu-items", viec: "videoList", khoa: KHOA });
  assert.equal(ketQua()[0].data.ok, false);
  assert.match(String(ketQua()[0].data.tomTat), /không trả danh sách/);
});

test("sellerApp videoList: Product Man không trả lời ⇒ no-app", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoList") return null;
    return { ok: false };
  });
  await sa.doSellerApp({ token: "vl-no-app", viec: "videoList", khoa: KHOA });
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, false);
  assert.equal(ketQua()[0].data.loai, "no-app");
});

test("sellerApp videoList: nhịp chỉ gửi khi i/n đổi, không heartbeat lúc đứng yên", async () => {
  datLai();
  lapTrang((cmd, khoa, lan) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoList") return { ok: true, started: true };
    if (cmd === "videoListStatus") {
      if (lan <= 8) return { ok: true, running: true, done: false, text: "Đang kiểm SP đã có video chưa: 1/9…" };
      return { ok: true, running: false, done: true, success: true, items: [{ kind: "live", productId: "5" }], remaining: 0 };
    }
    return { ok: false };
  });
  await sa.doSellerApp({ token: "vl-nhip", viec: "videoList", khoa: KHOA });
  const nhip = tienDo().map((g) => g.data.text).filter((t) => String(t).includes("1/9"));
  assert.equal(nhip.length, 1, "cùng i/n không gửi lại: " + JSON.stringify(tienDo().map((g) => g.data.text)));
  assert.equal(ketQua()[0].data.ok, true);
});

test("sellerApp video có itemIds: failed > 0 ⇒ ok false; không itemIds giữ ok true", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: true, attached: 1, failed: 1, skipped: 0 };
  });
  await sa.doSellerApp({ token: "vid-n1", viec: "video", khoa: KHOA, shopId: "777" });
  assert.equal(ketQua()[0].data.ok, true);

  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoStart") return { ok: true, started: true };
    return { ok: true, running: false, done: true, success: true, attached: 1, failed: 1, skipped: 0 };
  });
  await sa.doSellerApp({ token: "vid-ids-fail", viec: "video", khoa: KHOA, shopId: "777", itemIds: ["live:11"] });
  assert.equal(ketQua()[0].data.ok, false);
});

test("sellerApp video nothing: chuyển skippedItems / unverifiedItems về app", async () => {
  datLai();
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true };
    if (cmd === "videoStart") return { ok: true, started: true };
    return {
      ok: true, running: false, done: true, success: true, nothing: true,
      report: "Không còn SP nào cần gắn video",
      attachedItems: [], failedItems: [],
      skippedItems: [{ kind: "live", productId: "3", reason: "đã có video" }],
      unverifiedItems: [{ kind: "draft", productId: "4", reason: "chưa xác minh" }],
    };
  });
  await sa.doSellerApp({ token: "vid-nothing-ds", viec: "video", khoa: KHOA });
  assert.equal(ketQua()[0].data.ok, true);
  assert.deepEqual(ketQua()[0].data.skippedItems, [{ kind: "live", productId: "3", reason: "đã có video" }]);
  assert.deepEqual(ketQua()[0].data.unverifiedItems, [{ kind: "draft", productId: "4", reason: "chưa xác minh" }]);
});

test("sellerApp videoList chuyển tiếp shopId, shopName, totalLiveCount, skippedCount và VideoJob", async () => {
  datLai();
  const fullItems = [{ kind: "live", productId: "11", sku: "SKU-11", name: "SP 11", itemIdGoc: 901, bytes: 1024, durationSec: 9.5 }];
  lapTrang((cmd) => {
    if (cmd === "ping") return { ok: true, shopId: "777" };
    if (cmd === "videoList") return { ok: true, started: true };
    if (cmd === "videoListStatus") {
      return {
        ok: true, running: false, done: true, success: true,
        items: fullItems, skippedItems: [], soLoiDoc: 0, remaining: 0,
        shopId: 777, shopName: "Shop 777", totalLiveCount: 12, skippedCount: 11,
      };
    }
    return { ok: false };
  });
  await sa.doSellerApp({ token: "vl-meta", viec: "videoList", khoa: KHOA });
  const d = ketQua()[0].data;
  assert.equal(d.ok, true);
  assert.equal(d.shopId, 777);
  assert.equal(d.shopName, "Shop 777");
  assert.equal(d.totalLiveCount, 12);
  assert.equal(d.skippedCount, 11);
  assert.deepEqual(d.items, fullItems);
});

test("sellerApp video có preplanned: chuyển tiếp trọn vẹn qua executeScript và coi failed > 0 là thất bại", async () => {
  datLai();
  const preplanned = {
    shopId: 777,
    shopName: "Shop 777",
    items: [{ kind: "live", productId: "11", sku: "SKU-11", name: "SP 11", itemIdGoc: 901, bytes: 1024, durationSec: 9.5 }],
  };
  let startArgs = null;
  chrome.scripting.executeScript = async ({ func, args, world }) => {
    assert.equal(func, sa.pageGuiLenhSellerApp);
    assert.equal(world, "ISOLATED");
    const cmd = args[1];
    if (cmd === "ping") return [{ result: { ok: true, shopId: "777" } }];
    if (cmd === "videoStart") {
      startArgs = args;
      return [{ result: { ok: true, started: true } }];
    }
    return [{ result: { ok: true, running: false, done: true, success: true, attached: 0, failed: 1, skipped: 0 } }];
  };
  await sa.doSellerApp({ token: "vid-preplanned", viec: "video", khoa: KHOA, skipSync: true, preplanned });
  assert.deepEqual(startArgs[6], preplanned);
  assert.equal(startArgs[5], true);
  assert.equal(startArgs.length, 7, "không có multiTab thì args giữ đúng 7 phần tử như cũ");
  assert.equal(ketQua()[0].data.ok, false, "preplanned tương đương có itemIds nên failed > 0 phải ok:false");
});

// ───────────────────────────── Đa tab trong cùng profile (tabSlot >= 2, multiTab) ─────────────────────────────

test("tabSlot = 2, 3: tự mở tab phụ active:false cùng windowId, lưu workerShopTabs, tái dùng ở lô kế, truyền multiTab:true xuống pageGuiLenhSellerApp", async () => {
  datLai();
  ctx.workerShopTabs = {};
  st.tabs[5].windowId = 42;
  const preplanned = {
    shopId: 777,
    shopName: "Shop 777",
    items: [{ kind: "live", productId: "11", sku: "SKU-11", name: "SP 11", itemIdGoc: 901, bytes: 1024, durationSec: 9.5 }],
  };
  const callsByTab = [];
  chrome.scripting.executeScript = async ({ target, func, args, world }) => {
    assert.equal(func, sa.pageGuiLenhSellerApp);
    assert.equal(world, "ISOLATED");
    const cmd = args[1];
    callsByTab.push({ tabId: target.tabId, cmd, args });
    if (cmd === "ping") return [{ result: { ok: true, shopId: "777" } }];
    if (cmd === "videoStart") return [{ result: { ok: true, started: true } }];
    return [{ result: { ok: true, running: false, done: true, success: true, attached: 1, failed: 0, skipped: 0 } }];
  };

  // Lô song song trên slot 1 (tab chính 5, multiTab:true), slot 2 và slot 3 (tự mở tab phụ)
  await Promise.all([
    sa.doSellerApp({ token: "mt-s1", viec: "video", khoa: KHOA, tabSlot: 1, multiTab: true, skipSync: true, preplanned }),
    sa.doSellerApp({ token: "mt-s2", viec: "video", khoa: KHOA, tabSlot: 2, skipSync: true, preplanned }),
    sa.doSellerApp({ token: "mt-s3", viec: "video", khoa: KHOA, tabSlot: 3, skipSync: true, preplanned }),
  ]);

  assert.equal(st.daTao.length, 2, "chỉ mở đúng 2 tab phụ cho slot 2 và slot 3");
  for (const created of st.daTao) {
    assert.equal(created.active, false);
    assert.equal(created.windowId, 42);
    assert.equal(created.url, "https://banhang.shopee.vn/portal/product/list/all");
  }
  const tab2 = ctx.workerShopTabs["2"];
  const tab3 = ctx.workerShopTabs["3"];
  assert.ok(Number.isInteger(tab2) && Number.isInteger(tab3) && tab2 !== tab3 && tab2 !== 5 && tab3 !== 5);
  assert.equal(b.core.isManagedShopTab(5), true);
  assert.equal(b.core.isManagedShopTab(tab2), true);
  assert.equal(b.core.isManagedShopTab(tab3), true);
  assert.equal(b.core.isManagedShopTab(999), false);

  // Kiểm từng videoStart đều mang tham số thứ 8 multiTab = true và bắn vào đúng tab của slot
  const starts = callsByTab.filter((c) => c.cmd === "videoStart");
  assert.equal(starts.length, 3);
  assert.deepEqual(new Set(starts.map((s) => s.tabId)), new Set([5, tab2, tab3]));
  for (const s of starts) assert.equal(s.args[7], true);

  // Lô kế tiếp trên slot 2: TÁI DÙNG tab2 sẵn có, không gọi chrome.tabs.create thêm lần nào
  await sa.doSellerApp({ token: "mt-s2-lot2", viec: "video", khoa: KHOA, tabSlot: 2, skipSync: true, preplanned });
  assert.equal(st.daTao.length, 2, "phải tái dùng tab phụ của slot 2");

  // Nếu tab phụ slot 2 bị rơi sang trang đăng nhập (/login) → đóng tab hỏng cũ trước khi mở tab phụ mới thay thế (không rò tab)
  st.daDong.length = 0;
  st.tabs[tab2].url = "https://banhang.shopee.vn/login";
  await sa.doSellerApp({ token: "mt-s2-reopen", viec: "video", khoa: KHOA, tabSlot: 2, skipSync: true, preplanned });
  assert.equal(st.daTao.length, 3);
  assert.ok(st.daDong.includes(tab2), "tab phụ bị rơi ra /login phải được đóng trước khi tạo tab mới");
  assert.notEqual(ctx.workerShopTabs["2"], tab2);

  // Riêng tab phụ rơi vào /verify (captcha) KHÔNG bị tự đóng ở ensureWorkerShopTab mà báo ngay loai: "captcha"
  const tab2After = ctx.workerShopTabs["2"];
  st.daDong.length = 0;
  st.tabs[tab2After].url = "https://banhang.shopee.vn/verify/captcha";
  b.lay();
  await sa.doSellerApp({ token: "mt-s2-captcha", viec: "video", khoa: KHOA, tabSlot: 2, skipSync: true, preplanned });
  assert.equal(st.daDong.includes(tab2After), false);
  assert.equal(ketQua()[0].data.ok, false);
  assert.equal(ketQua()[0].data.loai, "captcha");

  // Kiểm pageGuiLenhSellerApp thật đính multiTab:true vào tin postMessage khi multiTab=true
  const posted = [];
  const win = {
    location: { origin: "https://banhang.shopee.vn" },
    addEventListener: (_t, f) => { setImmediate(() => f({ source: win, data: { __ssAppReply: true, id: posted[0].id, ok: true } })); },
    removeEventListener: () => {},
    postMessage: (m) => { posted.push(m); },
  };
  const truoc = globalThis.window;
  globalThis.window = win;
  try {
    await sa.pageGuiLenhSellerApp(KHOA, "videoStart", 200, null, null, true, preplanned, true);
    assert.equal(posted[0].multiTab, true);
    assert.equal(posted[0].skipSync, true);
  } finally {
    globalThis.window = truoc;
  }
});

test("quản lý vòng đời tab phụ: donTabShopMoCoi không đóng tab phụ đang quản lý; doSellerAppStop định tuyến theo tabSlot; doCloseWorkerShopTabs & doCloseShopTab đóng sạch tab phụ", async () => {
  const shopFlow = await nap("flow-shop.js");
  datLai();
  ctx.listTabId = 1;
  ctx.shopTabId = 5;
  ctx.workerShopTabs = {};
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  st.them(5, TRANG_SHOP);
  st.them(99, "https://banhang.shopee.vn/portal/product/9999"); // tab mồ côi thật
  st.soDongPicker = 1;

  // Mở tab phụ slot 2 và slot 3 qua doSellerApp rồi giữ đang chạy để thử sellerAppStop
  const stopTargets = [];
  chrome.scripting.executeScript = async ({ target, args }) => {
    const cmd = args[1];
    if (cmd === "videoStop") stopTargets.push(target.tabId);
    if (cmd === "ping") return [{ result: { ok: true, shopId: "777" } }];
    if (cmd === "videoStart") return [{ result: { ok: true, started: true } }];
    return [{ result: { ok: true, running: false, done: true, success: true, attached: 1, failed: 0, skipped: 0 } }];
  };
  await sa.doSellerApp({ token: "w-s2", viec: "video", khoa: KHOA, tabSlot: 2 });
  await sa.doSellerApp({ token: "w-s3", viec: "video", khoa: KHOA, tabSlot: 3 });
  const tab2 = ctx.workerShopTabs["2"];
  const tab3 = ctx.workerShopTabs["3"];
  assert.ok(st.tabs[tab2] && st.tabs[tab3]);

  // 1) donTabShopMoCoi chỉ đóng tab mồ côi 99, giữ nguyên picker (1), shop chính (5), và hai tab phụ (tab2, tab3)
  await shopFlow.donTabShopMoCoi();
  assert.deepEqual(st.daDong, [99]);
  assert.ok(st.tabs[1] && st.tabs[5] && st.tabs[tab2] && st.tabs[tab3]);

  // 2) doSellerAppStop khi lượt đã kết thúc khỏi map `luot` nhưng có truyền tabSlot: 2 → gửi videoStop tới đúng tab2
  await sa.doSellerAppStop({ token: "khong-con-trong-luot", viec: "video", khoa: KHOA, tabSlot: 2 });
  assert.deepEqual(stopTargets, [tab2]);

  // 3) doCloseWorkerShopTabs đóng sạch tab2 & tab3, giữ nguyên tab chính 5 và picker 1, trả pageData kind=workerTabsClosed
  b.lay();
  st.daDong.length = 0;
  await shopFlow.doCloseWorkerShopTabs({ action: "closeWorkerShopTabs", token: "tok-close-w" });
  assert.deepEqual(st.daDong.sort((a, b) => a - b), [tab2, tab3].sort((a, b) => a - b));
  assert.deepEqual(ctx.workerShopTabs, {});
  assert.ok(st.tabs[1] && st.tabs[5]);
  const closedMsg = b.goi.find((g) => g.kind === "workerTabsClosed");
  assert.deepEqual(closedMsg, { action: "pageData", kind: "workerTabsClosed", token: "tok-close-w", data: { ok: true, closed: 2 } });

  // 4) Mở lại tab phụ rồi gọi doCloseShopTab() → đóng sạch cả tab phụ lẫn tab shop chính, chỉ giữ picker (1)
  await sa.doSellerApp({ token: "w-s2-again", viec: "video", khoa: KHOA, tabSlot: 2 });
  const tab2Moi = ctx.workerShopTabs["2"];
  assert.ok(st.tabs[tab2Moi]);
  st.daDong.length = 0;
  await shopFlow.doCloseShopTab(false, "");
  assert.ok(st.daDong.includes(tab2Moi), "doCloseShopTab phải đóng luôn tab phụ");
  assert.ok(st.daDong.includes(5), "doCloseShopTab đóng tab shop chính");
  assert.ok(st.tabs[1], "picker còn nguyên");
  assert.deepEqual(ctx.workerShopTabs, {});
});

test("[NT-3] core.send & goiTon: TRAN_GOI_TON = 32; khi WS đang đứt, 40 gói sellerAppTienDo đếm nhịp (không có nhan:true) KHÔNG được xếp vào goiTon làm đẩy mất sellerAppKetQua / workerTabsClosed / gói nhận lệnh", () => {
  assert.equal(b.core.TRAN_GOI_TON, 32);
  const sendGoc = b.core.bridge.send;
  const wsGoc = globalThis.WebSocket;
  const setIntervalGoc = globalThis.setInterval;
  let lastSock = null;
  const flushed = [];
  globalThis.setInterval = (...args) => {
    const h = setIntervalGoc(...args);
    h?.unref?.();
    return h;
  };
  globalThis.WebSocket = class FakeWs {
    static OPEN = 1;
    static CONNECTING = 0;
    constructor(url) {
      this.url = url;
      this.readyState = 1;
      lastSock = this;
    }
    send() {}
    close() { this.readyState = 3; }
  };
  try {
    // 1) Giả lập cầu nối WS đang đứt (bridge.send trả false)
    b.core.bridge.send = () => false;
    b.core.send({ action: "pageData", kind: "sellerAppTienDo", token: "tok-1", data: { text: "Đang gắn video…", nhan: true } });
    b.core.send({ action: "pageData", kind: "sellerAppKetQua", token: "tok-1", data: { ok: true, viec: "video", tomTat: "Gắn video xong: gắn 5, lỗi 0, bỏ qua 0." } });
    b.core.send({ action: "pageData", kind: "workerTabsClosed", token: "tok-w", data: { ok: true, closed: 2 } });

    // Bắn dồn dập 40 gói tiến độ đếm nhịp (> TRAN_GOI_TON = 32) + gói progress thường
    for (let i = 0; i < 40; i++) {
      b.core.send({ action: "pageData", kind: "sellerAppTienDo", token: "tok-1", data: { text: `Đang gắn video: còn ${40 - i}s…` } });
      b.core.send({ action: "progress", message: `nhịp ${i}` });
    }

    // 2) Cầu nối WS nối lại → onOpen xả goiTon
    b.core.bridge.send = (o) => { flushed.push(o); return true; };
    b.core.bridge.connect(49876);
    assert.ok(lastSock && typeof lastSock.onopen === "function");
    lastSock.onopen();

    // Chỉ có ready + 3 gói quan trọng (nhan:true, sellerAppKetQua, workerTabsClosed) + 1 dòng progress báo xả 3 gói; KHÔNG có gói sellerAppTienDo đếm nhịp nào!
    const pagePackets = flushed.filter((m) => m.action === "pageData");
    assert.equal(pagePackets.length, 3);
    assert.deepEqual(
      pagePackets.map((m) => [m.kind, m.token, Boolean(m.data?.nhan)]),
      [
        ["sellerAppTienDo", "tok-1", true],
        ["sellerAppKetQua", "tok-1", false],
        ["workerTabsClosed", "tok-w", false],
      ],
    );
    assert.equal(flushed[0].action, "ready");
    assert.match(flushed.at(-1).message, /gửi lại 3 câu trả lời tồn/);
  } finally {
    b.core.bridge.send = sendGoc;
    globalThis.WebSocket = wsGoc;
    globalThis.setInterval = setIntervalGoc;
  }
});

test("[CS-1] background.js noiLaiTuStorage + handleCommand: MV3 SW vừa thức dậy nhận lệnh trước khi storage.session khôi phục xong phải chờ khoiPhucXongPromise, và đóng sạch cả tab phụ đã bị redirect ra /signin", async () => {
  const wsGoc = globalThis.WebSocket;
  const setIntervalGoc = globalThis.setInterval;
  const getStorageGoc = chrome.storage.session.get;
  globalThis.setInterval = (...args) => {
    const h = setIntervalGoc(...args);
    h?.unref?.();
    return h;
  };
  globalThis.WebSocket = class FakeWs {
    static OPEN = 1;
    static CONNECTING = 0;
    constructor() { this.readyState = 1; }
    send() {}
    close() { this.readyState = 3; }
  };
  try {
    const bg = await nap("background.js");
    st.datLai();
    b.lay();
    // Mô phỏng bộ nhớ SW vừa dựng lại trắng tinh
    ctx.listTabId = null;
    ctx.shopTabId = null;
    ctx.workerShopTabs = {};
    ctx.shopPageMap = {};

    // Trên trình duyệt thực tế đang có picker (1), shop chính (5), tab phụ 102 ở Seller Centre, và tab phụ 103 bị redirect ra trang đăng nhập (tab 104 đã chết hẳn)
    st.them(1, "https://banhang.shopee.vn/portal/shop");
    st.them(5, TRANG_SHOP);
    st.them(102, "https://banhang.shopee.vn/portal/product/list/all");
    st.them(103, "https://accounts.shopee.vn/signin");

    // chrome.storage.session.get trả trễ 40ms
    chrome.storage.session.get = (_keys, cb) => {
      setTimeout(() => {
        cb({
          listTabId: 1,
          shopTabId: 5,
          workerShopTabs: { "2": 102, "3": 103, "4": 104 },
        });
      }, 40);
    };

    const wakePromise = bg.noiLaiTuStorage();
    // Ngay lập tức (khi storage chưa kịp trả, ctx.workerShopTabs vẫn rỗng), C# gửi closeWorkerShopTabs qua WS!
    assert.deepEqual(ctx.workerShopTabs, {});
    const cmdPromise = bg.handleCommand({ action: "closeWorkerShopTabs", token: "tok-wake-close" });

    await Promise.all([cmdPromise, wakePromise]);

    // handleCommand đã đợi khôi phục xong mới chạy closeWorkerShopTabs → đóng sạch CẢ tab 102 lẫn tab 103 (bị redirect /signin), giữ nguyên tab chính 5 và picker 1!
    assert.deepEqual([...st.daDong].sort((x, y) => x - y), [102, 103]);
    assert.equal(ctx.shopTabId, 5);
    assert.deepEqual(ctx.workerShopTabs, {});
    assert.ok(st.tabs[1] && st.tabs[5]);
    const closedMsg = b.goi.find((g) => g.kind === "workerTabsClosed" && g.token === "tok-wake-close");
    assert.deepEqual(closedMsg, {
      action: "pageData",
      kind: "workerTabsClosed",
      token: "tok-wake-close",
      data: { ok: true, closed: 2 },
    });
  } finally {
    chrome.storage.session.get = getStorageGoc;
    globalThis.WebSocket = wsGoc;
    globalThis.setInterval = setIntervalGoc;
  }
});

test("videoStart bị từ chối ngay ở lần gửi đầu (soLanGuiStart === 1) ⇒ chốt ok:false và KHÔNG gửi videoStop", async () => {
  for (const [ten, reply] of [
    ["error busy", { ok: false, error: "đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video" }],
    ["reason busy", { ok: false, reason: "busy" }],
  ]) {
    datLai();
    const { log } = lapTrang((cmd) => {
      if (cmd === "ping") return { ok: true, shopId: "777" };
      if (cmd === "videoStart") return reply;
      if (cmd === "videoStop") throw new Error("không được gửi videoStop khi start bị từ chối ngay lần 1");
      return { ok: false };
    });
    await sa.doSellerApp({ token: "vid-refuse-" + ten, viec: "video", khoa: KHOA, shopId: "777", multiTab: true });
    assert.equal(log.filter((x) => x.cmd === "videoStart").length, 1, ten);
    assert.equal(log.filter((x) => x.cmd === "videoStop").length, 0, ten);
    assert.equal(ketQua().length, 1, ten);
    assert.equal(ketQua()[0].data.ok, false, ten);
  }
});
