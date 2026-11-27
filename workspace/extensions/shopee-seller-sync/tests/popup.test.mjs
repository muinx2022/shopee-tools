// popup.js chạy NGUYÊN (module) với DOM / chrome giả: khối "Xoá SP theo yêu cầu app" — chữ hiện khi bấm Huỷ lấy từ TRẢ LỜI của content (không cố định "Đã huỷ — không xoá gì"),
// nút "Xác nhận lại lần xoá trước" chỉ hiện khi content báo có lần xoá chưa xác nhận.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { pathToFileURL, fileURLToPath } from "node:url";

const POPUP_SRC = fs.readFileSync(fileURLToPath(new URL("../popup.js", import.meta.url)), "utf8");
let copySeq = 0;

const tick = () => new Promise((r) => setTimeout(r, 0));
const settle = async () => { for (let i = 0; i < 8; i++) await tick(); };

/** Nạp popup.js với globals giả; `reply(type, msg)` trả lời tin gửi tới content (ném thì sendMessage ném). Trả { el, click, sent, restore }. */
const loadPopup = async (reply) => {
  const els = new Map();
  const mk = () => {
    const handlers = {};
    return { hidden: false, disabled: false, textContent: "", className: "", value: "", addEventListener: (t, f) => { handlers[t] = f; }, handlers };
  };
  const el = (id) => { if (!els.has(id)) els.set(id, mk()); return els.get(id); };
  const sent = [];
  const saved = {};
  const set = (k, v) => { saved[k] = Object.getOwnPropertyDescriptor(globalThis, k); Object.defineProperty(globalThis, k, { value: v, configurable: true, writable: true }); };
  set("document", { getElementById: el });
  set("setInterval", () => 1);
  set("navigator", { clipboard: { writeText: async () => {} } });
  set("chrome", {
    tabs: {
      query: async () => [{ id: 1, url: "https://banhang.shopee.vn/portal/product/list/live/all" }],
      sendMessage: async (_id, msg) => { sent.push(msg.type); return reply(msg.type, msg); },
    },
    storage: { local: { get: async () => ({}) } },
    runtime: { openOptionsPage: () => {} },
  });
  // Mỗi lần nạp = một bản sao .mjs riêng trong thư mục tạm (import cùng URL + query KHÔNG chạy lại module); popup.js không import gì nên chép thẳng được.
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "popup-test-"));
  const file = path.join(dir, `popup-${++copySeq}.mjs`);
  fs.writeFileSync(file, POPUP_SRC);
  try { await import(pathToFileURL(file).href); } finally { fs.rmSync(dir, { recursive: true, force: true }); }
  await settle();
  const restore = () => { for (const [k, d] of Object.entries(saved)) { if (d) Object.defineProperty(globalThis, k, d); else delete globalThis[k]; } };
  return { el, sent, click: async (id) => { await els.get(id).handlers.click(); await settle(); }, restore };
};

const IDLE = { running: false, stopping: false, progress: null, pending: null, request: { state: "none" }, unconfirmed: null, queuedResults: 0 };

test("R8: bấm Huỷ khi lượt xoá ĐÃ chạy → popup hiện đúng câu content trả ('Huỷ đã chuyển thành Dừng xoá'), KHÔNG hiện 'Đã huỷ — không xoá gì'", async () => {
  const running = "Đang xoá — Huỷ đã chuyển thành Dừng xoá (lô đang gửi dở sẽ chạy xong, từ lô sau không gửi gì).";
  const p = await loadPopup((type) => (type === "SELLER_DELLIVE_CANCEL" ? { ok: true, stopping: true, text: running } : IDLE));
  try {
    await p.click("dlCancel");
    assert.ok(p.sent.includes("SELLER_DELLIVE_CANCEL"));
    assert.equal(p.el("dlStatus").textContent, running);
    assert.doesNotMatch(p.el("dlStatus").textContent, /Đã huỷ — không xoá gì/);
    assert.equal(p.el("dlStatus").className, "ok");
  } finally { p.restore(); }
});

test("R8: bấm Huỷ khi chưa xoá → câu 'Đã huỷ — không xoá gì.' của content; content không trả lời / lỗi → báo rõ KHÔNG biết lượt xoá đã dừng chưa (không giả vờ 'đã huỷ')", async () => {
  const idle = await loadPopup((type) => (type === "SELLER_DELLIVE_CANCEL" ? { ok: true, stopping: false, text: "Đã huỷ — không xoá gì." } : IDLE));
  try {
    await idle.click("dlCancel");
    assert.equal(idle.el("dlStatus").textContent, "Đã huỷ — không xoá gì.");
  } finally { idle.restore(); }
  const dead = await loadPopup((type) => { if (type === "SELLER_DELLIVE_CANCEL") throw new Error("Receiving end does not exist"); return IDLE; });
  try {
    await dead.click("dlCancel");
    assert.match(dead.el("dlStatus").textContent, /không biết lượt xoá đã dừng chưa/);
    assert.doesNotMatch(dead.el("dlStatus").textContent, /^Đã huỷ/);
    assert.equal(dead.el("dlStatus").className, "bad");
  } finally { dead.restore(); }
  const silent = await loadPopup((type) => (type === "SELLER_DELLIVE_CANCEL" ? undefined : IDLE));
  try {
    await silent.click("dlCancel");
    assert.match(silent.el("dlStatus").textContent, /Không có phản hồi từ trang/);
  } finally { silent.restore(); }
});

test("nút 'Xác nhận lại lần xoá trước': chỉ hiện khi content báo có lần xoá chưa xác nhận; bấm → gửi SELLER_DELLIVE_RECONFIRM và hiện kết quả của content; đang xoá thì ẩn", async () => {
  const p = await loadPopup((type) => {
    if (type === "SELLER_DELLIVE_RECONFIRM") return { ok: true, text: "Xác nhận lại yêu cầu #5: trong 25 SP đã gửi xoá, đã xoá 20, còn 5 trên Shopee." };
    return { ...IDLE, unconfirmed: { requestId: 5, count: 25, createdAt: "2026-11-27T01:00:00Z" } };
  });
  try {
    assert.equal(p.el("dlUnc").hidden, false);
    assert.match(p.el("dlUncText").textContent, /Đã gửi xoá 25 SP nhưng CHƯA xác nhận được kết quả/);
    await p.click("dlReconf");
    assert.ok(p.sent.includes("SELLER_DELLIVE_RECONFIRM"));
    assert.match(p.el("dlStatus").textContent, /đã xoá 20, còn 5 trên Shopee/);
  } finally { p.restore(); }
  const none = await loadPopup(() => IDLE);
  try { assert.equal(none.el("dlUnc").hidden, true); } finally { none.restore(); }
  const busy = await loadPopup(() => ({ ...IDLE, running: true, progress: "Đang xoá lô 1/3", unconfirmed: { requestId: 5, count: 25 } }));
  try { assert.equal(busy.el("dlUnc").hidden, true); } finally { busy.restore(); }
});
