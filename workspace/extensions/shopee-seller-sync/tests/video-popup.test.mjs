// popup.js — khối "Video" (GĐ11b): hiện tiến độ / kế hoạch / báo cáo do content script trả (lượt nằm ở background nên đóng mở popup vẫn thấy), nút Xác nhận / Huỷ / Dừng / Chép, không đè ô kết quả chung khi rảnh.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { pathToFileURL, fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const POPUP_SRC = readSrc(fileURLToPath(new URL("../popup.js", import.meta.url)));
let copySeq = 0;
const tick = () => new Promise((r) => setTimeout(r, 0));
const settle = async () => { for (let i = 0; i < 8; i++) await tick(); };

const loadPopup = async (reply) => {
  const els = new Map();
  const mk = () => { const handlers = {}; return { hidden: false, disabled: false, textContent: "", className: "", value: "", addEventListener: (t, f) => { handlers[t] = f; }, handlers }; };
  const HIDDEN = new Set(["vidPanel", "vidStopBtn", "vidCopy", "vidErrBtn", "reqZone", "dlPanel", "delPanel", "pubPanel", "pubStopBtn", "pubCopy"]);   // có thuộc tính hidden trong popup.html
  const el = (id) => { if (!els.has(id)) { const e = mk(); e.hidden = HIDDEN.has(id); els.set(id, e); } return els.get(id); };
  const sent = [];
  const intervals = [];
  const clip = [];
  const saved = {};
  const set = (k, v) => { saved[k] = Object.getOwnPropertyDescriptor(globalThis, k); Object.defineProperty(globalThis, k, { value: v, configurable: true, writable: true }); };
  set("document", { getElementById: el });
  set("setInterval", (f) => { intervals.push(f); return intervals.length; });
  set("navigator", { clipboard: { writeText: async (t) => { clip.push(t); } } });
  set("chrome", {
    tabs: { query: async () => [{ id: 1, url: "https://banhang.shopee.vn/portal/product/list/all" }], sendMessage: async (_id, msg) => { sent.push(msg); return reply(msg.type, msg); } },
    storage: { local: { get: async () => ({}) } },
    runtime: { openOptionsPage: () => {} },
  });
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "popup-video-test-"));
  const file = path.join(dir, `popup-${++copySeq}.mjs`);
  fs.writeFileSync(file, POPUP_SRC);
  try { await import(pathToFileURL(file).href); } finally { fs.rmSync(dir, { recursive: true, force: true }); }
  await settle();
  const restore = () => { for (const [k, d] of Object.entries(saved)) { if (d) Object.defineProperty(globalThis, k, d); else delete globalThis[k]; } };
  return {
    el, sent, clip, restore, types: () => sent.map((m) => m.type),
    click: async (id) => { await els.get(id).handlers.click(); await settle(); },
    poll: async () => { for (const f of intervals) await f(); await settle(); },
  };
};
const IDLE = { running: false, stopping: false, progress: null, pending: null, report: null, request: { state: "none" }, unconfirmed: null, queuedResults: 0 };
const PLAN = { planId: "p1-x", count: 2, skippedCount: 3, text: "Sẽ gắn video cho 2 SP (1 đang bán, 1 bản nháp — bản nháp sẽ được HIỂN THỊ (đăng)) của shopA (shop_id 7); bỏ qua 3.\nBấm Xác nhận để gắn video." };

test("đang có lượt: thấy tiến độ trong ô kết quả chung + nút 'Dừng gắn video'; mọi nút bắt đầu (kể cả Gắn video) bị khoá; panel xác nhận ẩn", async () => {
  const p = await loadPopup((type) => (type === "SELLER_VIDEO_STATUS" ? { ...IDLE, running: true, progress: "Gắn video: SP 2/5 — B2 (đang làm); đã gắn 1, lỗi 0, bỏ qua 3", pending: PLAN } : IDLE));
  try {
    assert.equal(p.el("result").textContent, "Gắn video: SP 2/5 — B2 (đang làm); đã gắn 1, lỗi 0, bỏ qua 3");
    assert.equal(p.el("vidStopBtn").hidden, false);
    assert.equal(p.el("vidStopBtn").textContent, "Dừng gắn video");
    assert.equal(p.el("vidPanel").hidden, true);
    for (const id of ["vidBtn", "pubBtn", "delBtn", "dlView"]) assert.equal(p.el(id).disabled, true, id);
    await p.click("vidStopBtn");
    assert.ok(p.types().includes("SELLER_VIDEO_STOP"));
  } finally { p.restore(); }
  const stopping = await loadPopup((type) => (type === "SELLER_VIDEO_STATUS" ? { ...IDLE, running: true, stopping: true, progress: "x" } : IDLE));
  try {
    assert.equal(stopping.el("vidStopBtn").disabled, true);
    assert.equal(stopping.el("vidStopBtn").textContent, "Đang dừng…");
  } finally { stopping.restore(); }
  const idle = await loadPopup(() => IDLE);
  try {
    assert.equal(idle.el("vidStopBtn").hidden, true);
    assert.equal(idle.el("vidBtn").disabled, false);
    assert.equal(idle.el("pubBtn").disabled, false);
  } finally { idle.restore(); }
});

test("kế hoạch đang chờ (do content giữ): panel hiện tóm tắt, Xác nhận chỉ hiện khi có SP để gắn, 'Chép danh sách bỏ qua' chỉ hiện khi có bỏ qua; kế hoạch hết hạn thì panel ẩn", async () => {
  let pending = PLAN;
  const p = await loadPopup((type) => (type === "SELLER_VIDEO_STATUS" ? { ...IDLE, pending } : IDLE));
  try {
    assert.equal(p.el("vidPanel").hidden, false);
    assert.equal(p.el("vidSummary").textContent, PLAN.text);
    assert.deepEqual([p.el("vidGo").hidden, p.el("vidCopy").hidden], [false, false]);
    pending = { ...PLAN, planId: "p2", count: 0, skippedCount: 0, text: "Không có SP nào đủ điều kiện để gắn video" };
    await p.poll();
    assert.equal(p.el("vidSummary").textContent, "Không có SP nào đủ điều kiện để gắn video");
    assert.deepEqual([p.el("vidGo").hidden, p.el("vidCopy").hidden], [true, true]);
    pending = null;
    await p.poll();
    assert.equal(p.el("vidPanel").hidden, true);
  } finally { p.restore(); }
});

test("bấm 'Gắn video…': gửi SELLER_VIDEO_PREPARE; ok → panel kế hoạch, ô kết quả trống; lỗi (vd app không chạy) → '✗ …' đỏ, KHÔNG có panel; content không trả lời → hướng dẫn F5", async () => {
  const p = await loadPopup((type) => (type === "SELLER_VIDEO_PREPARE" ? { ok: true, empty: false, summary: PLAN } : IDLE));
  try {
    await p.click("vidBtn");
    assert.ok(p.types().includes("SELLER_VIDEO_PREPARE"));
    assert.equal(p.el("vidPanel").hidden, false);
    assert.equal(p.el("vidSummary").textContent, PLAN.text);
    assert.equal(p.el("result").textContent, "");
  } finally { p.restore(); }
  const down = await loadPopup((type) => (type === "SELLER_VIDEO_PREPARE" ? { ok: false, error: "Chưa mở app Shopee Upload / sai cổng (127.0.0.1:17890)" } : IDLE));
  try {
    await down.click("vidBtn");
    assert.equal(down.el("result").textContent, "✗ Chưa mở app Shopee Upload / sai cổng (127.0.0.1:17890)");
    assert.equal(down.el("result").className, "bad");
    assert.equal(down.el("vidPanel").hidden, true);
  } finally { down.restore(); }
  const dead = await loadPopup((type) => { if (type === "SELLER_VIDEO_PREPARE") throw new Error("Receiving end does not exist"); return IDLE; });
  try {
    await dead.click("vidBtn");
    assert.match(dead.el("result").textContent, /Không gọi được trang.*F5/);
    assert.equal(dead.el("result").className, "bad");
  } finally { dead.restore(); }
});

test("Xác nhận gửi kèm đúng planId của kế hoạch đang hiện; thành công → panel ẩn + chữ của content; bị từ chối (khoá bận / quá hạn) → '✗ …', panel giữ nguyên; Huỷ → SELLER_VIDEO_CANCEL + panel ẩn", async () => {
  let confirmReply = { ok: true, text: "Đã bắt đầu gắn video cho 2 SP của shopA (shop_id 7)" };
  let held = PLAN;                                                                             // kế hoạch còn nằm ở content cho tới khi xác nhận thành công / huỷ
  const p = await loadPopup((type) => (type === "SELLER_VIDEO_PREPARE" ? (held = PLAN, { ok: true, empty: false, summary: PLAN }) : type === "SELLER_VIDEO_CONFIRM" ? (confirmReply.ok ? (held = null, confirmReply) : confirmReply) : type === "SELLER_VIDEO_CANCEL" ? (held = null, { ok: true, text: "Đã huỷ — không gắn video." }) : type === "SELLER_VIDEO_STATUS" ? { ...IDLE, pending: held } : IDLE));
  try {
    await p.click("vidBtn");
    confirmReply = { ok: false, error: "đang chạy ở tab khác (xoá bản nháp, 5 giây trước) — chờ tab đó xong" };
    await p.click("vidGo");
    assert.equal(p.sent.find((m) => m.type === "SELLER_VIDEO_CONFIRM").planId, "p1-x");
    assert.equal(p.el("result").textContent, "✗ đang chạy ở tab khác (xoá bản nháp, 5 giây trước) — chờ tab đó xong");
    assert.equal(p.el("result").className, "bad");
    assert.equal(p.el("vidPanel").hidden, false);
    confirmReply = { ok: true, text: "Đã bắt đầu gắn video cho 2 SP của shopA (shop_id 7)" };
    await p.click("vidGo");
    assert.equal(p.el("result").textContent, "Đã bắt đầu gắn video cho 2 SP của shopA (shop_id 7)");
    assert.equal(p.el("result").className, "ok");
    assert.equal(p.el("vidPanel").hidden, true);
    await p.click("vidBtn");
    await p.click("vidCancel");
    assert.ok(p.types().includes("SELLER_VIDEO_CANCEL"));
    assert.equal(p.el("vidPanel").hidden, true);
    assert.equal(p.el("result").textContent, "Đã huỷ — không gắn video.");
  } finally { p.restore(); }
});

test("báo cáo lượt cuối: tự hiện trong ô kết quả chung MỘT lần nếu còn mới (≤ 30 phút) hoặc vừa chạy xong lúc popup mở; báo cũ không dán lên mỗi lần mở popup; 'Chép lỗi' chỉ hiện khi có lỗi", async () => {
  const now = Date.now();
  const fresh = { at: now - 60_000, text: "✗ Đã gắn 2, lỗi 1, bỏ qua 3\n• B3: không thấy nút", attached: 2, failed: 1, skipped: 3, notDone: 0, errorCount: 1, skippedCount: 3 };
  const p = await loadPopup((type) => (type === "SELLER_VIDEO_STATUS" ? { ...IDLE, report: fresh } : IDLE));
  try {
    assert.equal(p.el("result").textContent, fresh.text);
    assert.equal(p.el("result").className, "bad");
    assert.equal(p.el("vidErrBtn").hidden, false);
    p.el("result").textContent = "kết quả của việc khác";
    await p.poll();
    assert.equal(p.el("result").textContent, "kết quả của việc khác");                      // không đè lên ô kết quả chung khi rảnh
  } finally { p.restore(); }
  const old = await loadPopup((type) => (type === "SELLER_VIDEO_STATUS" ? { ...IDLE, report: { ...fresh, at: now - 3 * 3600_000, failed: 0, errorCount: 0 } } : IDLE));
  try {
    assert.equal(old.el("result").textContent, "");
    assert.equal(old.el("vidErrBtn").hidden, true);
  } finally { old.restore(); }
  // vừa chạy xong lúc popup đang mở: hiện dù báo cáo "cũ" theo đồng hồ
  let st = { ...IDLE, running: true, progress: "Gắn video: SP 3/3" };
  const live = await loadPopup((type) => (type === "SELLER_VIDEO_STATUS" ? st : IDLE));
  try {
    assert.equal(live.el("result").textContent, "Gắn video: SP 3/3");
    st = { ...IDLE, report: { ...fresh, at: 1, failed: 0, notDone: 0, errorCount: 0, text: "✓ Đã gắn 3, lỗi 0, bỏ qua 0" } };
    await live.poll();
    assert.equal(live.el("result").textContent, "✓ Đã gắn 3, lỗi 0, bỏ qua 0");
    assert.equal(live.el("result").className, "ok");
  } finally { live.restore(); }
});

test("Chép: 'Chép danh sách bỏ qua' lấy SELLER_VIDEO_LABELS {which:'skipped'}, 'Chép lỗi' {which:'errors'}; ghi clipboard mỗi dòng 'SKU<TAB>lý do'", async () => {
  const p = await loadPopup((type, msg) => (type === "SELLER_VIDEO_LABELS" ? { ok: true, lines: msg.which === "errors" ? ["B1\tlỗi 1", "B2\tlỗi 2"] : ["S1\tkhông có SKU"] } : { ...IDLE, report: { at: Date.now(), text: "x", failed: 2, errorCount: 2, skippedCount: 1 } }));
  try {
    await p.click("vidCopy");
    assert.deepEqual(p.sent.filter((m) => m.type === "SELLER_VIDEO_LABELS").map((m) => m.which), ["skipped"]);
    assert.equal(p.clip.at(-1), "S1\tkhông có SKU");
    await p.click("vidErrBtn");
    assert.equal(p.clip.at(-1), "B1\tlỗi 1\nB2\tlỗi 2");
    assert.match(p.el("result").textContent, /Đã chép 2 dòng \(SP lỗi\)/);
  } finally { p.restore(); }
  const none = await loadPopup((type) => (type === "SELLER_VIDEO_LABELS" ? { ok: false, lines: [], error: "chưa có báo cáo gắn video nào" } : IDLE));
  try {
    await none.click("vidErrBtn");
    assert.equal(none.el("result").textContent, "✗ chưa có báo cáo gắn video nào");
    assert.equal(none.clip.length, 0);
  } finally { none.restore(); }
});

test("ô 'Tự chạy tiếp các đợt sau đến hết': mặc định TICK ở panel xác nhận; Xác nhận gửi autoContinue theo ô (tick → true, bỏ tick → false); kế hoạch mới tick lại; kế hoạch 0 SP ẩn ô", async () => {
  const p = await loadPopup((type) => (type === "SELLER_VIDEO_PREPARE" ? { ok: true, empty: false, summary: PLAN } : type === "SELLER_VIDEO_CONFIRM" ? { ok: true, text: "Đã bắt đầu" } : IDLE));
  try {
    await p.click("vidBtn");
    assert.equal(p.el("vidAuto").checked, true);
    assert.equal(p.el("vidAutoRow").hidden, false);
    await p.click("vidGo");
    assert.equal(p.sent.filter((m) => m.type === "SELLER_VIDEO_CONFIRM").at(-1).autoContinue, true);
    await p.click("vidBtn");
    p.el("vidAuto").checked = false;
    await p.click("vidGo");
    assert.equal(p.sent.filter((m) => m.type === "SELLER_VIDEO_CONFIRM").at(-1).autoContinue, false);
  } finally { p.restore(); }
  const empty = await loadPopup((type) => (type === "SELLER_VIDEO_PREPARE" ? { ok: true, empty: true, summary: { ...PLAN, planId: "p2", count: 0 } } : IDLE));
  try {
    await empty.click("vidBtn");
    assert.equal(empty.el("vidAutoRow").hidden, true);
  } finally { empty.restore(); }
});
