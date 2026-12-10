// popup.js chạy NGUYÊN (module) với DOM / chrome giả: khối "Xoá SP theo yêu cầu app" — chữ hiện khi bấm Huỷ lấy từ TRẢ LỜI của content (không cố định "Đã huỷ — không xoá gì"),
// nút "Xác nhận lại lần xoá trước" chỉ hiện khi content báo có lần xoá chưa xác nhận.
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
  return { el, has: (id) => els.has(id), sent, click: async (id) => { await els.get(id).handlers.click(); await settle(); }, restore };
};

const IDLE = { running: false, stopping: false, progress: null, pending: null, request: { state: "none" }, unconfirmed: null, queuedResults: 0 };

test("R8: bấm Huỷ khi lượt xoá ĐÃ chạy → popup hiện đúng câu content trả ('Huỷ đã chuyển thành Dừng xoá'), KHÔNG hiện 'Đã huỷ — không xoá gì'", async () => {
  const running = "Đang xoá — Huỷ đã chuyển thành Dừng xoá (lô đang gửi dở sẽ chạy xong, từ lô sau không gửi gì).";
  const p = await loadPopup((type) => (type === "SELLER_DELLIVE_CANCEL" ? { ok: true, stopping: true, text: running } : IDLE));
  try {
    await p.click("dlCancel");
    assert.ok(p.sent.includes("SELLER_DELLIVE_CANCEL"));
    assert.equal(p.el("result").textContent, running);
    assert.doesNotMatch(p.el("result").textContent, /Đã huỷ — không xoá gì/);
    assert.equal(p.el("result").className, "ok");
  } finally { p.restore(); }
});

test("R8: bấm Huỷ khi chưa xoá → câu 'Đã huỷ — không xoá gì.' của content; content không trả lời / lỗi → báo rõ KHÔNG biết lượt xoá đã dừng chưa (không giả vờ 'đã huỷ')", async () => {
  const idle = await loadPopup((type) => (type === "SELLER_DELLIVE_CANCEL" ? { ok: true, stopping: false, text: "Đã huỷ — không xoá gì." } : IDLE));
  try {
    await idle.click("dlCancel");
    assert.equal(idle.el("result").textContent, "Đã huỷ — không xoá gì.");
  } finally { idle.restore(); }
  const dead = await loadPopup((type) => { if (type === "SELLER_DELLIVE_CANCEL") throw new Error("Receiving end does not exist"); return IDLE; });
  try {
    await dead.click("dlCancel");
    assert.match(dead.el("result").textContent, /không biết lượt xoá đã dừng chưa/);
    assert.doesNotMatch(dead.el("result").textContent, /^Đã huỷ/);
    assert.equal(dead.el("result").className, "bad");
  } finally { dead.restore(); }
  const silent = await loadPopup((type) => (type === "SELLER_DELLIVE_CANCEL" ? undefined : IDLE));
  try {
    await silent.click("dlCancel");
    assert.match(silent.el("result").textContent, /Không có phản hồi từ trang/);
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
    assert.match(p.el("result").textContent, /đã xoá 20, còn 5 trên Shopee/);
  } finally { p.restore(); }
  const none = await loadPopup(() => IDLE);
  try { assert.equal(none.el("dlUnc").hidden, true); } finally { none.restore(); }
  const busy = await loadPopup(() => ({ ...IDLE, running: true, progress: "Đang xoá lô 1/3", unconfirmed: { requestId: 5, count: 25 } }));
  try { assert.equal(busy.el("dlUnc").hidden, true); } finally { busy.restore(); }
});

test("2b (popup): dòng yêu cầu ghi rõ chế độ — manual: 'Xoá THỦ CÔNG theo yêu cầu app (không kiểm số bán)'; unsold / thiếu: 'Xoá SP không bán được theo yêu cầu app'", async () => {
  const req = (mode) => ({ state: "pending", count: 7, shopName: "shop7", shopId: 7, ...(mode === undefined ? {} : { mode }) });
  const manual = await loadPopup(() => ({ ...IDLE, request: req("manual") }));
  try {
    assert.match(manual.el("dlReq").textContent, /^Xoá THỦ CÔNG theo yêu cầu app \(không kiểm số bán\): 7 SP của shop7 \(shop_id 7\)/);
    assert.equal(manual.el("dlView").hidden, false);
  } finally { manual.restore(); }
  for (const mode of ["unsold", undefined]) {
    const p = await loadPopup(() => ({ ...IDLE, request: req(mode) }));
    try { assert.match(p.el("dlReq").textContent, /^Xoá SP không bán được theo yêu cầu app: 7 SP/); } finally { p.restore(); }
  }
});

// ══ Đợt 2c ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════════════

test("2c (popup): MỘT ô kết quả chung (#result) cho mọi thao tác; khối 'Yêu cầu từ app' (#reqZone) chỉ hiện khi có việc", async () => {
  const idle = await loadPopup(() => IDLE);
  try {
    assert.equal(idle.el("reqZone").hidden, true);                                    // không có việc → ẩn cả khối
  } finally { idle.restore(); }
  const cases = [
    ["yêu cầu đang chờ", { request: { state: "pending", count: 3, shopName: "s", shopId: 7, mode: "manual" } }],
    ["chưa xác nhận", { unconfirmed: { requestId: 5, count: 4 } }],
    ["kết quả chưa báo được Hub", { queuedResults: 2 }],
    ["đang xoá", { running: true, progress: "Đang xoá lô 1/2" }],
    ["có kế hoạch", { pending: { planId: "p1", text: "Xoá 3 SP?" } }],
    ["Hub báo lỗi cần đọc", { request: { state: "error", error: "Hub CHẶN xoá vì dữ liệu bán hàng đang có cảnh báo: Không có đơn 9 ngày" } }],
  ];
  for (const [name, extra] of cases) {
    const p = await loadPopup((type) => (type === "SELLER_DELLIVE_STATUS" ? { ...IDLE, ...extra } : IDLE));
    try { assert.equal(p.el("reqZone").hidden, false, name); } finally { p.restore(); }
  }
  const err = await loadPopup(() => ({ ...IDLE, request: { state: "error", error: "Hub CHẶN xoá … Không có đơn 9 ngày" } }));
  try { assert.match(err.el("dlReq").textContent, /Không có đơn 9 ngày/); } finally { err.restore(); }
  // mọi thao tác ghi vào cùng một ô
  const p = await loadPopup((type) => (type === "SELLER_DELLIVE_CANCEL" ? { ok: true, text: "Đã huỷ — không xoá gì." } : type === "SELLER_PUBLISH_CANCEL" ? { ok: true, text: "Đã huỷ — không hiển thị gì." } : IDLE));
  try {
    await p.click("dlCancel");
    assert.equal(p.el("result").textContent, "Đã huỷ — không xoá gì.");
    await p.click("pubCancel");
    assert.equal(p.el("result").textContent, "Đã huỷ — không hiển thị gì.");
    for (const gone of ["status", "pubStatus", "delStatus", "dlStatus"]) assert.equal(p.has(gone), false, gone);   // không còn ô kết quả riêng của từng nút
  } finally { p.restore(); }
});

test("2c (popup): response có reloading:true → hiện chữ kết quả + 'Đang tải lại trang Seller Centre…'; mất kết nối khi trang tải lại KHÔNG báo lỗi đỏ; lỗi thật vẫn đỏ", async () => {
  const mk = (confirmReply) => loadPopup((type) => (type === "SELLER_SYNC_RUN" || type === "SELLER_DELLIVE_RECONFIRM" || type === "SELLER_PUBLISH_CONFIRM" || type === "SELLER_DELETE_CONFIRM" || type === "SELLER_DELLIVE_CONFIRM" ? confirmReply(type) : IDLE));
  // sync
  const a = await mk(() => ({ ok: true, text: "✓ Đã đồng bộ shop7", reloading: true }));
  try {
    await a.click("syncBtn");
    assert.equal(a.el("result").textContent, "✓ Đã đồng bộ shop7\nĐang tải lại trang Seller Centre…");
    assert.equal(a.el("result").className, "ok");
  } finally { a.restore(); }
  // không reloading → không có dòng đó
  const b = await mk(() => ({ ok: true, text: "✓ Đã đồng bộ shop7" }));
  try { await b.click("syncBtn"); assert.equal(b.el("result").textContent, "✓ Đã đồng bộ shop7"); } finally { b.restore(); }
  // xác nhận lại
  const c = await loadPopup((type) => (type === "SELLER_DELLIVE_RECONFIRM" ? { ok: true, text: "Xác nhận lại: đã xoá 2/2.", reloading: true } : { ...IDLE, unconfirmed: { requestId: 5, count: 2 } }));
  try {
    await c.click("dlReconf");
    assert.match(c.el("result").textContent, /đã xoá 2\/2\.\nĐang tải lại trang Seller Centre…$/);
  } finally { c.restore(); }
  // mất kết nối KHÔNG liên quan tới lần tải lại nào (chưa từng nhận reloading:true): lỗi thật, báo đỏ kèm hướng dẫn F5 — kể cả mẫu "Receiving end does not exist" / "message channel closed"
  for (const msg of ["The message channel closed before a response was received", "Could not establish connection. Receiving end does not exist.", "Cannot read properties of undefined"]) {
    const d = await mk(() => { throw new Error(msg); });
    try {
      await d.click("syncBtn");
      assert.equal(d.el("result").className, "bad", msg);
      assert.match(d.el("result").textContent, /Không gọi được trang/, msg);
    } finally { d.restore(); }
  }
  // sau một lần nhận reloading:true, mất kết nối TRONG cửa sổ ngắn (≤ 15 giây) là trang đang tải lại → trung tính, không đỏ; HẾT cửa sổ thì cờ không còn dính: lỗi thật báo đỏ lại
  const realNow = Date.now;
  let clock = 1_000_000;
  Date.now = () => clock;
  let n = 0;
  const f = await loadPopup((type) => { if (type === "SELLER_SYNC_RUN") { if (n++ === 0) return { ok: true, text: "ok", reloading: true }; throw new Error("Could not establish connection. Receiving end does not exist."); } return IDLE; });
  try {
    await f.click("syncBtn");                                                       // nhận reloading:true tại clock
    assert.match(f.el("result").textContent, /Đang tải lại trang Seller Centre…$/);
    clock += 5_000;
    await f.click("syncBtn");                                                       // 5 giây sau: còn trong cửa sổ
    assert.match(f.el("result").textContent, /đang tải lại hoặc vừa mất kết nối/);
    assert.notEqual(f.el("result").className, "bad");
    clock += 10_000;                                                                // đúng 15 giây kể từ lúc nhận reloading:true: vẫn trong cửa sổ
    await f.click("syncBtn");
    assert.notEqual(f.el("result").className, "bad");
    clock += 1;                                                                     // quá 15 giây: lỗi thật
    await f.click("syncBtn");
    assert.equal(f.el("result").className, "bad");
    assert.match(f.el("result").textContent, /Không gọi được trang/);
    clock += 100_000;                                                               // và mãi sau đó vẫn là lỗi thật (cờ không dính)
    await f.click("syncBtn");
    assert.equal(f.el("result").className, "bad");
  } finally { Date.now = realNow; f.restore(); }
  // mỗi lần nhận reloading:true lại mở một cửa sổ mới
  let m = 0;
  Date.now = () => clock;
  const g = await loadPopup((type) => { if (type === "SELLER_SYNC_RUN") { if (m++ % 2 === 0) return { ok: true, text: "ok", reloading: true }; throw new Error("Receiving end does not exist"); } return IDLE; });
  try {
    clock += 500_000;
    await g.click("syncBtn");                                                       // reloading:true
    clock += 3_000;
    await g.click("syncBtn");                                                       // lỗi trong cửa sổ mới
    assert.notEqual(g.el("result").className, "bad");
  } finally { Date.now = realNow; g.restore(); }
});

// ───────── Vòng sửa sau phản biện (09/12/2026): ô gõ số của xoá SP theo yêu cầu app chỉ hiện khi kế hoạch KHÔNG một chạm ─────────
test("popup xoá SP theo yêu cầu: kế hoạch một chạm ẩn ô gõ số và gửi planId; kế hoạch không một chạm hiện ô gõ, gửi kèm số gõ, gõ sai (typedMismatch) giữ panel", async () => {
  const plan = (extra) => ({ ...IDLE, request: { state: "pending", count: 12, shopName: "s", shopId: 7, mode: "unsold" }, pending: { planId: "p1", text: "Xoá 12 SP?", ...extra } });
  // một chạm
  const one = await loadPopup((type, msg) => (type === "SELLER_DELLIVE_STATUS" ? plan({ oneClick: true }) : type === "SELLER_DELLIVE_CONFIRM" ? { ok: true, text: "✓ Đã xoá 12/12", sentTyped: msg.typed } : IDLE));
  try {
    assert.equal(one.el("dlPanel").hidden, false);
    assert.equal(one.el("dlTyped").hidden, true);
  } finally { one.restore(); }
  // không một chạm: gõ sai → content trả typedMismatch → panel còn; gõ đúng → panel ẩn
  let reply = { ok: false, typedMismatch: true, error: "gõ đúng số SP sẽ xoá (12)" };
  const seen = [];
  let consumed = false;   // sau khi xoá xong content không còn kế hoạch nào (như thật)
  const typed = await loadPopup((type, msg) => { if (type === "SELLER_DELLIVE_STATUS") return consumed ? IDLE : plan({ oneClick: false }); if (type === "SELLER_DELLIVE_CONFIRM") { seen.push(msg); if (reply.ok) consumed = true; return reply; } return IDLE; });
  try {
    assert.equal(typed.el("dlTyped").hidden, false);
    typed.el("dlTyped").value = "11";
    await typed.click("dlGo");
    assert.equal(seen[0].typed, "11");
    assert.equal(seen[0].planId, "p1");
    assert.equal(typed.el("dlPanel").hidden, false);                                  // gõ sai: panel còn để gõ lại
    reply = { ok: true, text: "✓ Đã xoá 12/12" };
    typed.el("dlTyped").value = "12";
    await typed.click("dlGo");
    assert.equal(seen[1].typed, "12");
    assert.equal(typed.el("dlPanel").hidden, true);
  } finally { typed.restore(); }
});
