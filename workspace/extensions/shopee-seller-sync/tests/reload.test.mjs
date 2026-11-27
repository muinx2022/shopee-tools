// Đợt 2c — tải lại trang sau thao tác THÀNH CÔNG: hàm thuần quyết định (ma trận thao tác × kết quả × bối cảnh) và lưu / đọc chữ kết quả (sessionStorage, hạn 2 phút).
// Phần nối dây (thứ tự nhả khoá → trả lời → lưu → tải lại, nút nổi, popup) nằm ở delete-live-content.test.mjs / content.test.mjs / popup.test.mjs.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const SRC = readSrc(fileURLToPath(new URL("../sync-core.js", import.meta.url)));
const ctx = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Map, Error, Promise, encodeURIComponent, console });
vm.runInContext(SRC, ctx);
const core = ctx.__shopeeSellerSyncCore;
const should = (op, r, c) => core.shouldReloadAfter(op, r, c);

/** Kết quả trọn vẹn của một lượt ghi theo lô (3 lô, 45 SP, đọc lại sạch, đồng bộ ok). */
const full = (extra = {}) => ({
  ok: true, sentAny: true, stopped: false, shopChanged: false, failedBatch: null, remainingTotal: 0, totalBatches: 3, sentBatches: 3, requested: 45, remainingIds: [], failedItemIds: [], syncOk: true, ...extra,
});
const report = (extra = {}) => ({ deletedItemIds: [1, 2], notDeletedItemIds: [], attemptedItemIds: [1, 2], verified: true, stopped: false, ...extra });

test("shouldReloadAfter(sync): chỉ khi đồng bộ ok", () => {
  assert.equal(should("sync", { ok: true }), true);
  assert.equal(should("sync", { ok: false }), false);
  assert.equal(should("sync", {}), false);
  assert.equal(should("sync", { ok: "true" }), false);
});

test("shouldReloadAfter(publish): lượt chạy HẾT + không SP lỗi riêng + không còn id ở bản nháp + đọc lại được + đồng bộ ok; SP lỗi riêng (V2) / dừng / lô lỗi / đổi shop / không đọc lại được / còn id ở bản nháp / đồng bộ hỏng → không", () => {
  assert.equal(should("publish", full()), true);
  assert.equal(should("publish", full({ ok: false, remainingTotal: 2, remainingIds: [11, 12], failedItemIds: [11, 12] })), false);       // V2: 2 SP Shopee từ chối riêng → KHÔNG tải lại, để user đọc danh sách lỗi
  assert.equal(should("publish", full({ failedItemIds: [11] })), false);                                                                   // có SP lỗi (dù đã không còn ở bản nháp) cũng không
  assert.equal(should("publish", full({ ok: false, remainingTotal: 3, remainingIds: [11, 12, 13], failedItemIds: [11, 12] })), false);   // id 13 báo thành công mà vẫn ở bản nháp: chưa rõ
  assert.equal(should("publish", full({ ok: false, remainingTotal: 1, remainingIds: [13] })), false);                                     // còn id ở bản nháp không rõ lý do
  for (const [name, extra] of [
    ["dừng", { stopped: true }], ["lô lỗi", { failedBatch: 2 }], ["đổi shop", { shopChanged: true }], ["không đọc lại được", { remainingTotal: null }], ["thiếu remainingTotal", { remainingTotal: undefined }],
    ["gửi chưa hết lô", { sentBatches: 2 }], ["chưa gửi POST nào", { sentAny: false }], ["không có lô nào", { totalBatches: 0, sentBatches: 0 }], ["đồng bộ sau đó hỏng", { syncOk: false }], ["không đồng bộ", { syncOk: undefined }],
  ]) assert.equal(should("publish", full(extra)), false, name);
});

test("shouldReloadAfter(delete bản nháp): xoá hết + đọc lại xác nhận + đồng bộ ok; không có gì để xoá / dừng / lỗi / còn sót / đồng bộ hỏng → không", () => {
  assert.equal(should("delete", full()), true);
  for (const [name, extra] of [
    ["ok:false (còn sót / lỗi)", { ok: false }], ["không có gì để xoá", { requested: 0 }], ["dừng", { stopped: true }], ["lô lỗi", { failedBatch: 3 }], ["đổi shop", { shopChanged: true }],
    ["không đọc lại được", { remainingTotal: null }], ["gửi chưa hết lô", { sentBatches: 1 }], ["chưa gửi POST nào", { sentAny: false }], ["đồng bộ sau đó hỏng", { syncOk: false }],
  ]) assert.equal(should("delete", full(extra)), false, name);
});

test("shouldReloadAfter(xoá SP theo yêu cầu app): CHỈ khi verified:true, không dừng, không id chưa xoá, đã báo Hub ok, đồng bộ ok", () => {
  const live = (extra = {}, rep = {}) => full({ report: report(rep), reportedOk: true, ...extra });
  assert.equal(should("deleteLive", live()), true);
  for (const [name, extra, rep] of [
    ["unverified", {}, { verified: false, deletedItemIds: [], notDeletedItemIds: [] }], ["report dừng", {}, { stopped: true }], ["còn id chưa xoá", {}, { notDeletedItemIds: [3] }],
    ["chưa báo Hub được", { reportedOk: false }, {}], ["không có report", { report: null }, {}], ["đồng bộ hỏng", { syncOk: false }, {}], ["dừng", { stopped: true }, {}],
    ["lô lỗi", { failedBatch: 2, ok: false }, {}], ["đổi shop", { shopChanged: true }, {}], ["không đọc lại được", { remainingTotal: null }, {}], ["gửi chưa hết lô", { sentBatches: 2 }, {}],
    ["chưa gửi POST nào", { sentAny: false }, {}], ["ok:false", { ok: false }, {}], ["không có gì để xoá", { requested: 0 }, {}],
  ]) {
    const r = live(extra, rep);
    if ("report" in extra) r.report = extra.report;
    assert.equal(should("deleteLive", r), false, name);
  }
});

test("shouldReloadAfter(xác nhận lại lần xoá trước): verified:true + báo Hub ok + đồng bộ ok; còn lại không", () => {
  const rec = (extra = {}) => ({ ok: true, report: report(), reportedOk: true, syncOk: true, ...extra });
  assert.equal(should("reconfirm", rec()), true);
  assert.equal(should("reconfirm", rec({ report: report({ notDeletedItemIds: [2] }) })), false);  // N4: verified:true nhưng còn id chưa xoá → không tải lại (thống nhất với deleteLive)
  for (const [name, extra] of [
    ["unverified", { report: report({ verified: false }) }], ["không có report", { report: null }], ["chưa báo Hub được", { reportedOk: false }], ["đồng bộ hỏng", { syncOk: false }], ["ok:false", { ok: false }],
  ]) assert.equal(should("reconfirm", rec(extra)), false, name);
});

test("shouldReloadAfter: đang bận / có phiên ghi đang chạy / có kế hoạch khác chờ / việc tự chạy → KHÔNG, dù kết quả trọn vẹn; thao tác lạ / dữ liệu sai dạng → không", () => {
  for (const op of ["sync", "publish", "delete"]) {
    const r = op === "sync" ? { ok: true } : full();
    assert.equal(should(op, r, {}), true, op);
    for (const c of [{ busy: true }, { sessionRunning: true }, { otherPlan: true }, { auto: true }]) assert.equal(should(op, r, c), false, `${op} ${JSON.stringify(c)}`);
  }
  assert.equal(should("deleteLive", full({ report: report(), reportedOk: true }), { otherPlan: true }), false);
  assert.equal(should("reconfirm", { ok: true, report: report(), reportedOk: true, syncOk: true }, { busy: true }), false);
  assert.equal(should("chép SKU", { ok: true }), false);
  assert.equal(should("prepare", { ok: true }), false);
  for (const bad of [null, undefined, "ok", 5, []]) assert.equal(should("sync", bad), false);
  assert.equal(should("sync", { ok: true }, null), false);
});

test("lưu / đọc chữ kết quả qua tải lại: còn hạn ≤ 2 phút thì trả; quá hạn, tương lai xa, sai dạng, rỗng → null", () => {
  const now = 1_700_000_000_000;
  const raw = core.packReloadNote({ text: "✓ Đã đồng bộ shop7", op: "sync" }, now);
  assert.deepEqual(JSON.parse(JSON.stringify(core.unpackReloadNote(raw, now))), { text: "✓ Đã đồng bộ shop7", op: "sync" });
  assert.equal(core.RELOAD_NOTE_MAX_AGE_MS, 120_000);
  assert.notEqual(core.unpackReloadNote(raw, now + 120_000), null);                 // đúng 2 phút còn hiện
  assert.equal(core.unpackReloadNote(raw, now + 120_001), null);                    // quá 2 phút bỏ
  assert.notEqual(core.unpackReloadNote(raw, now - 4_000), null);                   // lệch đồng hồ nhỏ thì chịu
  assert.equal(core.unpackReloadNote(raw, now - 6_000), null);                      // "ở tương lai" quá 5 giây: bỏ
  for (const bad of [null, undefined, "", "không phải json", "{}", "[]", "5", JSON.stringify({ text: "", op: "x", at: now }), JSON.stringify({ text: "a", op: "x" }), JSON.stringify({ text: "a", op: "x", at: "now" }),
    JSON.stringify({ text: 5, op: "x", at: now }), JSON.stringify({ op: "x", at: now })]) assert.equal(core.unpackReloadNote(bad, now), null, String(bad));
  assert.equal(core.unpackReloadNote(JSON.stringify({ text: "a", at: now }), now).op, "");   // thiếu op vẫn hiện được
  assert.equal(core.RELOAD_DELAY_MS, 1500);
  assert.match(core.RELOAD_NOTE_KEY, /^shopeeSellerSync/);
});

test("N1: packReloadNote NỐI chữ với lần lưu trước (tối đa RELOAD_NOTE_MAX_ITEMS gần nhất, bỏ mục quá 2 phút); unpack nối các mục còn hạn cách nhau một dòng trống; removeReloadNotes chỉ bỏ các mục theo `at`", () => {
  const now = 1_700_000_000_000;
  assert.equal(core.RELOAD_NOTE_MAX_ITEMS, 3);
  let raw = core.packReloadNote({ text: "A", op: "sync" }, now);
  raw = core.packReloadNote({ text: "B", op: "publish" }, now + 1, raw);
  assert.deepEqual(JSON.parse(raw).items.map((i) => i.text), ["A", "B"]);
  const merged = core.unpackReloadNote(raw, now + 2);
  assert.deepEqual(JSON.parse(JSON.stringify(merged)), { text: "A\n\nB", op: "publish" });          // op = của kết quả mới nhất
  raw = core.packReloadNote({ text: "C", op: "delete" }, now + 2, raw);
  raw = core.packReloadNote({ text: "D", op: "sync" }, now + 3, raw);
  assert.deepEqual(JSON.parse(raw).items.map((i) => i.text), ["B", "C", "D"]);                         // chỉ 3 gần nhất
  // mục quá hạn bị bỏ khi nối thêm và khi đọc
  const old = core.packReloadNote({ text: "CŨ", op: "sync" }, now - 130_000);
  const fresh = core.packReloadNote({ text: "MỚI", op: "sync" }, now, old);
  assert.deepEqual(JSON.parse(fresh).items.map((i) => i.text), ["MỚI"]);
  const mixed = JSON.stringify({ items: [{ text: "CŨ", op: "x", at: now - 121_000 }, { text: "CÒN", op: "y", at: now - 1000 }] });
  assert.deepEqual(JSON.parse(JSON.stringify(core.unpackReloadNote(mixed, now))), { text: "CÒN", op: "y" });
  assert.equal(core.unpackReloadNote(JSON.stringify({ items: [{ text: "CŨ", op: "x", at: now - 121_000 }] }), now), null);
  // dạng cũ (một mục) vẫn đọc được và nối được
  const legacy = JSON.stringify({ text: "LEGACY", op: "sync", at: now });
  assert.equal(core.unpackReloadNote(legacy, now).text, "LEGACY");
  assert.deepEqual(JSON.parse(core.packReloadNote({ text: "N", op: "sync" }, now + 1, legacy)).items.map((i) => i.text), ["LEGACY", "N"]);
  // prevRaw rác không làm hỏng
  assert.deepEqual(JSON.parse(core.packReloadNote({ text: "N", op: "sync" }, now, "rác")).items.map((i) => i.text), ["N"]);
  // removeReloadNotes
  const three = JSON.stringify({ items: [{ text: "X", op: "a", at: now - 10 }, { text: "A", op: "b", at: now - 5 }, { text: "B", op: "c", at: now - 2 }] });
  assert.deepEqual(JSON.parse(core.removeReloadNotes(three, [now - 5, now - 2], now)).items.map((i) => i.text), ["X"]);
  assert.equal(core.removeReloadNotes(three, [now - 10, now - 5, now - 2], now), null);
  assert.equal(core.removeReloadNotes("rác", [1], now), null);
});
