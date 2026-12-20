// "Hiển thị bản nháp" bằng GIAO DIỆN Seller Centre (không còn gọi API publish_product — Shopee trả 429):
//  (A) phần thuần trong sync-core.js trên DOM giả (draft-fake.mjs): tick "Chọn tất cả" → bấm Hiển thị; nút mờ → tick riêng từng dòng; không dòng nào hiển thị được → trang sau / kết thúc kèm lý do của Shopee;
//      hộp thoại xác nhận / báo kết quả; không tiến triển 2 vòng → dừng; Dừng; chạy tiếp sau khi trang tải lại (trạng thái sessionStorage); KHÔNG BAO GIỜ bấm Xóa / Ẩn.
//  (B) content.js THẬT trong vm (khoá chung lock.js thật, sessionStorage / location giả): xác nhận kèm planId, chuyển trang, chạy tiếp sau tải lại, Dừng, khoá tab khác, trạng thái hết hạn, đồng bộ Hub cuối lượt.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { createLockManager, memoryStore } from "../lock.js";
import { readSrc } from "./read-src.mjs";
import { makeClock, makeDraftPage, Reloaded } from "./draft-fake.mjs";

const read = (f) => readSrc(fileURLToPath(new URL(`../${f}`, import.meta.url)));
const CORE_SRC = read("sync-core.js");
const CONTENT_SRC = read("content.js");
const ORIGIN = "https://banhang.shopee.vn";
const DRAFT_URL = `${ORIGIN}/portal/product/list/unpublished/draft`;
const range = (n, from = 1) => Array.from({ length: n }, (_, i) => from + i);
const plain = (v) => JSON.parse(JSON.stringify(v));
const realST = globalThis.setTimeout;
const tick = () => new Promise((r) => realST(r, 0));
const until = async (fn, what, ms = 8000) => {
  const t0 = Date.now();
  while (Date.now() - t0 < ms) { if (await fn()) return; await new Promise((r) => realST(r, 5)); }
  throw new Error(`hết giờ chờ: ${what}`);
};

const coreCtx = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Map, Error, Promise, encodeURIComponent, console });
vm.runInContext(CORE_SRC, coreCtx);
const core = coreCtx.__shopeeSellerSyncCore;

// ══ (A) phần thuần ══════════════════════════════════════════════════════════════════════════════════════════════════════════════════

/** Dựng deps cho runPublishUi trên trang giả. `saved` = các bản trạng thái đã lưu (JSON) — như sessionStorage. */
const mkDeps = (page, clock, { aborted = () => false, saved = [] } = {}) => ({
  ui: core.makeDraftListUi({ document: page.document }),
  sleep: async (ms) => { if (page.reloadRequested) throw new Reloaded("trang tải lại"); await clock.sleep(ms); },
  now: clock.now, random: () => 0.5, aborted, save: (run) => { saved.push(JSON.stringify(run)); }, log: () => {}, progress: () => {},
});
const newRun = (clock) => core.newPublishRun(clock.now(), "5");
const setupA = (opts) => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ...opts });
  const saved = [];
  return { clock, page, saved, deps: (extra) => mkDeps(page, clock, { saved, ...extra }), run: newRun(clock) };
};

test("tick 'Chọn tất cả' rồi bấm Hiển thị ở thanh dưới khi nút không mờ; lặp tới hết (45 SP / 20 mỗi trang); nghỉ 5–10 giây giữa vòng; không bao giờ bấm Xóa / Ẩn", async () => {
  const { page, deps, run, saved } = setupA({ ids: range(45, 1000) });
  const end = await core.runPublishUi(deps(), run);
  assert.deepEqual(plain([end.ok, end.stopped, end.reason]), [true, false, "đã hết bản nháp"]);
  assert.deepEqual(page.publishClicks.map((c) => c.length), [20, 20, 5]);
  assert.deepEqual(page.publishClicks[0], range(20, 1000));                      // đúng các dòng của trang đầu
  assert.equal(page.headerClicks >= 3, true);                                      // bấm nhãn "Chọn tất cả" của đầu bảng
  assert.equal(page.rowClicks, 0);                                                 // không cần tick riêng từng dòng
  assert.deepEqual(plain([run.round, run.clicks, run.removed, run.noProgress]), [3, 3, 45, 0]);
  assert.deepEqual(page.dangerClicks, []);                                         // KHÔNG bấm Xóa / Ẩn
  for (let i = 1; i < page.clickTimes.length; i++) {
    const gap = page.clickTimes[i] - page.clickTimes[i - 1];
    assert.ok(gap >= 5000, `nghỉ giữa vòng ${i} chỉ ${gap} ms`);                  // ≥ 5 giây (LIMITS.publishDelayMinMs) — kể cả thời gian chờ làm mới
  }
  const sleeps = page.document ? true : false;
  assert.equal(sleeps, true);
  assert.equal(JSON.parse(saved.at(-1)).active, true);                             // trạng thái luôn được lưu (xoá là việc của content.js)
  const text = core.buildPublishUiSummary(run, end, { total: 0, rows: 0 }, run.startedAt + 90_000);
  assert.match(text, /^✓ Xong: đã hết bản nháp\.\n3 vòng, 3 lần bấm Hiển thị, 45 SP đã rời bản nháp · 90 giây\.\nBản nháp: 45 → 0\.$/);
});

test("bản nháp trống ngay từ đầu → xong, không bấm gì", async () => {
  const { page, deps, run } = setupA({ ids: [] });
  const end = await core.runPublishUi(deps(), run);
  assert.deepEqual(plain([end.ok, end.reason]), [true, "đã hết bản nháp"]);
  assert.equal(page.headerClicks, 0);
  assert.equal(run.clicks, 0);
});

test("thanh dưới mờ (có SP chưa đủ điều kiện) → bỏ tick hết, chỉ tick các dòng có nút Hiển thị riêng không mờ rồi bấm; còn lại không dòng nào hiển thị được và hết trang → dừng kèm lý do Shopee", async () => {
  const { page, deps, run } = setupA({ ids: range(20, 1), publishable: (id) => id % 2 === 0 });
  const end = await core.runPublishUi(deps(), run);
  assert.deepEqual(page.publishClicks, [[2, 4, 6, 8, 10, 12, 14, 16, 18, 20]]);   // chỉ các dòng hiển thị được; hai nút Xóa / Ẩn không bị đụng
  assert.equal(page.rowClicks, 10);
  assert.equal(page.headerClicks >= 3, true);                                      // tick tất cả → bỏ tick hết → (vòng 2) lại tick tất cả → bỏ tick
  assert.equal(end.ok, true);                                                      // đã hiển thị được 10 SP rồi mới hết đường
  assert.match(end.reason, /^Shopee không cho hiển thị: Sản phẩm chưa đủ điều kiện hiển thị$/);
  assert.equal(run.removed, 10);
  assert.deepEqual(page.all, [1, 3, 5, 7, 9, 11, 13, 15, 17, 19]);
  assert.deepEqual(page.dangerClicks, []);
  assert.match(core.buildPublishUiSummary(run, end, { total: 10, rows: 10 }), /^✓ Xong: Shopee không cho hiển thị: Sản phẩm chưa đủ điều kiện hiển thị\./);
});

test("trang này không có SP nào hiển thị được → bấm trang sau (SPA), tick + bấm ở trang đó; lý do 'quá số tối đa' của Shopee được ghi lại khi hết đường", async () => {
  const { page, deps, run } = setupA({ ids: range(10, 1), pageSize: 5, publishable: (id) => id > 5 });
  const end = await core.runPublishUi(deps(), run);
  assert.deepEqual(page.publishClicks[0], [6, 7, 8, 9, 10]);                       // bấm ở TRANG 2
  assert.equal(page.nextClicks >= 1, true);
  assert.equal(run.removed, 5);
  assert.deepEqual(page.all, [1, 2, 3, 4, 5]);
  assert.match(end.reason, /^Shopee không cho hiển thị: /);
  assert.deepEqual(page.dangerClicks, []);

  const b = setupA({ ids: range(8, 1), maxSelect: 0 });                            // chọn quá số tối đa (0): nút mờ dù mọi SP đủ điều kiện → ngay dòng đầu đã mờ → dừng nêu đúng chữ Shopee
  const e2 = await core.runPublishUi(b.deps(), b.run);
  assert.equal(e2.ok, false);
  assert.equal(e2.reason, "Shopee không cho hiển thị: Bạn đã chọn quá số sản phẩm tối đa được hiển thị");
  assert.equal(b.page.publishClicks.length, 0);
});

test("hộp thoại xác nhận sau khi bấm Hiển thị: ghi chữ, bấm ĐÚNG nút primary 'Xác nhận' một lần (không bấm Hủy); hộp chỉ báo kết quả → đóng bằng nút primary 'OK'", async () => {
  const a = setupA({ ids: range(15, 1), modal: "confirm" });
  const ea = await core.runPublishUi(a.deps(), a.run);
  assert.equal(ea.ok, true);
  assert.deepEqual(a.page.modalClicks, ["Xác nhận"]);
  assert.equal(a.page.currentModal, null);
  assert.equal(a.page.all.length, 0);
  assert.ok(a.run.log.some((l) => l.includes("Hộp thoại: Bạn có chắc muốn hiển thị")));
  assert.ok(a.run.log.some((l) => l.includes('Bấm "Xác nhận"')));
  assert.deepEqual(a.page.dangerClicks, []);

  const b = setupA({ ids: range(15, 1), modal: "info" });
  const eb = await core.runPublishUi(b.deps(), b.run);
  assert.equal(eb.ok, true);
  assert.deepEqual(b.page.modalClicks, ["OK"]);
  assert.ok(b.run.log.some((l) => l.includes("Hộp thoại: Đã gửi yêu cầu hiển thị sản phẩm")));
  assert.deepEqual(b.page.dangerClicks, []);
});

test("hộp thoại có chữ 'xóa' → dừng, KHÔNG bấm gì trong hộp; pickModalButton không bao giờ chọn Xóa / Ẩn / Hủy", async () => {
  const a = setupA({ ids: range(5, 1), modal: "danger" });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.equal(e.ok, false);
  assert.match(e.reason, /hộp thoại có chữ "xoá" — dừng/);
  assert.deepEqual(a.page.modalClicks, []);
  assert.deepEqual(a.page.dangerClicks, []);
  const m = (buttons, text = "Bạn muốn tiếp tục?", close = null) => ({ text, buttons: buttons.map(([t, p, d = false]) => ({ el: { t }, text: t, primary: p, disabled: d })), close });
  for (const [name, mm] of [
    ["Xóa primary", m([["Xóa", true], ["Hủy", false]])], ["Ẩn primary", m([["Ẩn", true]])], ["chỉ Hủy", m([["Hủy", false]])], ["Xác nhận bị mờ", m([["Xác nhận", true, true]])], ["Huỷ bỏ", m([["Huỷ bỏ", true]])],
  ]) assert.equal(core.pickModalButton(mm).btn, null, name);
  assert.equal(core.pickModalButton(m([["Hủy", false], ["Xác nhận", true]])).btn.text, "Xác nhận");
  assert.equal(core.pickModalButton(m([["Hiển thị", true]])).btn.text, "Hiển thị");
  assert.equal(core.pickModalButton(m([["Hủy", false]], "x", { tag: "close" })).btn.text, "×");              // chỉ có nút đóng (×)
  assert.equal(core.pickModalButton(m([["Xác nhận", true]], "Xóa 3 sản phẩm?")).danger, true);
});

test("2 vòng liền không SP nào rời danh sách → dừng, kèm chữ hộp thoại / tooltip đã bắt được; vòng đầu không tính là lỗi", async () => {
  const a = setupA({ ids: range(6, 1), stuck: new Set(range(6, 1)), modal: "info", infoText: "Có 6 sản phẩm đang được xử lý" });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.equal(e.ok, false);
  assert.match(e.reason, /^2 vòng liền không SP nào rời danh sách bản nháp — Shopee báo: Có 6 sản phẩm đang được xử lý( OK)?$/);
  assert.equal(a.page.publishClicks.length, 2);                                    // bấm 2 lần rồi dừng ở lần kiểm thứ hai
  assert.equal(a.run.removed, 0);
  assert.match(core.buildPublishUiSummary(a.run, e, { total: 6, rows: 6 }), /^✗ Dừng: 2 vòng liền/);

  const b = setupA({ ids: range(6, 1), mode: "none" });                            // Shopee không làm mới danh sách (hết 60 giây) cũng là không tiến triển
  const eb = await core.runPublishUi(b.deps(), b.run);
  assert.equal(eb.ok, false);
  assert.match(eb.reason, /2 vòng liền không SP nào rời danh sách/);
  assert.ok(b.run.log.some((l) => l.includes("Chưa thấy danh sách làm mới sau 60 giây")));
});

test("Dừng giữa chừng: cờ aborted sau lần bấm đầu → kết thúc 'đã dừng' (stopped), không bấm thêm; stopRequested có sẵn trong trạng thái → không bấm gì", async () => {
  const a = setupA({ ids: range(45, 1000) });
  const e = await core.runPublishUi(a.deps({ aborted: () => a.page.publishClicks.length >= 1 }), a.run);
  assert.deepEqual(plain([e.ok, e.stopped]), [true, true]);
  assert.equal(a.page.publishClicks.length, 1);
  assert.match(core.buildPublishUiSummary(a.run, e, null), /^Đã dừng: đã dừng theo yêu cầu\./);

  const b = setupA({ ids: range(45, 1000) });
  b.run.stopRequested = true;
  const eb = await core.runPublishUi(b.deps(), b.run);
  assert.equal(eb.stopped, true);
  assert.equal(b.page.headerClicks, 0);
});

test("trang TẢI LẠI hẳn sau mỗi lần bấm: mã cũ chết, trạng thái đã lưu (lastIds trước khi bấm) đưa bản chạy tiếp qua đủ các vòng; cộng dồn vòng / lần bấm / SP", async () => {
  const { clock, page, saved, run: run0 } = setupA({ ids: range(45, 1000), mode: "reload" });
  let run = run0;
  let reloads = 0;
  let end = null;
  for (let guard = 0; guard < 10 && end === null; guard++) {
    try {
      end = await core.runPublishUi(mkDeps(page, clock, { saved }), run);
    } catch (e) {
      if (!(e instanceof Reloaded)) throw e;
      reloads++;
      const mid = JSON.parse(saved.at(-1));
      assert.equal(mid.lastIds.length > 0, true);                                  // đã lưu id vừa bấm TRƯỚC khi trang chết
      page.reloadRequested = false;                                                // trang mới tải xong
      run = core.parsePublishRun(saved.at(-1), clock.now());                       // đọc lại từ "sessionStorage"
      assert.ok(run);
    }
  }
  assert.equal(reloads, 3);
  assert.deepEqual(plain([end.ok, end.reason]), [true, "đã hết bản nháp"]);
  assert.deepEqual(plain([run.round, run.clicks, run.removed, run.noProgress]), [3, 3, 45, 0]);
  assert.deepEqual(page.publishClicks.map((c) => c.length), [20, 20, 5]);
  assert.deepEqual(page.dangerClicks, []);
});

test("parsePublishRun: chỉ nhận trạng thái đúng dạng, đang hoạt động, không quá 30 phút không hoạt động; rác / sai dạng / hết hạn → null", () => {
  const now = 1_800_000_000_000;
  const run = core.newPublishRun(now, "5");
  const ok = core.parsePublishRun(JSON.stringify(run), now + 60_000);
  assert.deepEqual(plain([ok.active, ok.startedAt, ok.shopId, ok.lastIds, ok.noProgress]), [true, now, "5", [], 0]);
  assert.equal(core.parsePublishRun(JSON.stringify(run), now + 29 * 60_000) !== null, true);
  assert.equal(core.parsePublishRun(JSON.stringify(run), now + 31 * 60_000), null);                              // quá 30 phút
  assert.equal(core.parsePublishRun(JSON.stringify({ ...run, updatedAt: now + 25 * 60_000 }), now + 50 * 60_000) !== null, true);   // tính từ lần CẬP NHẬT cuối
  for (const bad of [null, undefined, "", "rác", "[]", "{}", JSON.stringify({ ...run, active: false }), JSON.stringify({ ...run, v: 2 }), JSON.stringify({ ...run, lastIds: "x" }), JSON.stringify({ ...run, round: "1" })]) {
    assert.equal(core.parsePublishRun(bad, now), null, String(bad));
  }
  assert.deepEqual(plain(core.parsePublishRun(JSON.stringify({ ...run, lastIds: [5, "x", -1, 7] }), now).lastIds), [5, 7]);
});

test("isDraftListUrl: đúng origin + đường dẫn trang Bản nháp (bỏ query / hash / dấu /); trang khác → false", () => {
  for (const u of [DRAFT_URL, `${DRAFT_URL}/`, `${DRAFT_URL}?x=1#h`]) assert.equal(core.isDraftListUrl(u), true, u);
  for (const u of [`${ORIGIN}/portal/product/list/all`, `${ORIGIN}/portal/product/list/unpublished/draft/x`, "https://evil.example.com/portal/product/list/unpublished/draft", "http://banhang.shopee.vn/portal/product/list/unpublished/draft", "", undefined, "rác"]) {
    assert.equal(core.isDraftListUrl(u), false, String(u));
  }
});

test("makeDraftListUi: nút Hiển thị của thanh dưới chỉ nhận đúng chữ + primary; đọc id từ name của ô tick; lý do ở popover; đếm 'N Sản Phẩm'", () => {
  const { page } = setupA({ ids: range(3, 70), publishable: (id) => id !== 71 });
  const ui = core.makeDraftListUi({ document: page.document });
  assert.deepEqual(plain(ui.rows().map((r) => [r.id, r.action.enabled, r.action.reason])), [[70, true, null], [71, false, "Sản phẩm chưa đủ điều kiện hiển thị"], [72, true, null]]);
  assert.equal(ui.footer().shown, false);
  assert.equal(ui.footer().button, null);
  assert.equal(ui.clickFooterPublish(), false);                                    // chưa tick: không có thanh dưới → không bấm gì
  assert.equal(ui.clickHeader(), true);
  const f = ui.footer();
  assert.deepEqual(plain([f.shown, f.selected, f.button.enabled, f.button.reason]), [true, 3, false, "Sản phẩm chưa đủ điều kiện hiển thị"]);
  assert.equal(ui.clickFooterPublish(), false);                                    // nút mờ → không bấm
  assert.deepEqual(plain(ui.draftCount()), { total: 3, rows: 3 });
  assert.deepEqual(page.dangerClicks, []);
});

test("ba hộp thoại Shopee gắn sẵn nhưng ẩn (cao 0, mask display:none) KHÔNG phải hộp đang mở: ui.modal() null, lượt chạy không ghi 'Hộp thoại' / 'không có nút an toàn', không bấm Đóng ẩn", async () => {
  const a = setupA({ ids: range(15, 1), hiddenModals: true });
  assert.equal(a.deps().ui.modal(), null);
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.equal(e.ok, true);
  assert.ok(!a.run.log.some((l) => l.includes("Hộp thoại") || l.includes("không có nút an toàn")), a.run.log.join(" | "));
  assert.deepEqual(a.page.hiddenClicks, []);
  assert.deepEqual(a.page.modalClicks, []);
});

test("hộp thoại thật (có hộp + nút 'Xác nhận' có diện tích) đứng cạnh các hộp ẩn → chọn đúng hộp thật, bấm nút của nó; 'Đóng' của hộp ẩn không bao giờ bị bấm", async () => {
  const a = setupA({ ids: range(15, 1), modal: "confirm", hiddenModals: true });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.equal(e.ok, true);
  assert.deepEqual(a.page.modalClicks, ["Xác nhận"]);
  assert.deepEqual(a.page.hiddenClicks, []);
  assert.ok(a.run.log.some((l) => l.includes("Hộp thoại: Bạn có chắc muốn hiển thị")));
  assert.ok(!a.run.log.some((l) => l.includes("Thông tin góp ý") || l.includes("Gửi thành công")));
});

test("còn ít chỗ hiển thị (quota 10 / 20 dòng): chọn dần đúng 10 dòng đầu hiển thị được, bấm; vòng sau hết chỗ → dừng kèm lý do + tóm tắt nêu 10 SP; dòng có nút riêng mờ không bao giờ bị tick; không bấm Xóa/Ẩn", async () => {
  const a = setupA({ ids: range(25, 1), quota: 10, publishable: (id) => id % 3 !== 0 });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.deepEqual(a.page.publishClicks, [[1, 2, 4, 5, 7, 8, 10, 11, 13, 14]]);       // đúng 10 dòng đầu hiển thị được, bỏ qua 3, 6, 9, 12
  assert.equal(a.page.rowClicks >= 11, true);                                            // 10 giữ + 1 thử rồi bỏ tick
  assert.equal(e.ok, true);
  assert.match(e.reason, /^Shopee không cho hiển thị: /);
  assert.equal(a.run.removed, 10);
  assert.ok(a.run.log.some((l) => l.includes("Chọn dần: giữ 10/")));
  assert.deepEqual(a.page.dangerClicks, []);
  assert.match(core.buildPublishUiSummary(a.run, e, { total: 15, rows: 15 }), /Đã hiển thị 10 SP trước khi Shopee chặn/);
});

test("chọn dần không bao giờ tick dòng có nút riêng mờ (kể cả khi xen kẽ)", async () => {
  const a = setupA({ ids: range(12, 1), quota: 5, publishable: (id) => id % 2 === 1 });
  const everChecked = new Set();
  const mkDeps2 = a.deps();
  const sleep0 = mkDeps2.sleep;
  mkDeps2.sleep = async (ms) => { for (const id of a.page.checked) everChecked.add(id); await sleep0(ms); };
  await core.runPublishUi(mkDeps2, a.run);
  assert.deepEqual(a.page.publishClicks, [[1, 3, 5, 7, 9]]);
  assert.equal([...everChecked].some((id) => id % 2 === 0), false);
});

test("quota 0 mà dòng vẫn bấm được: tick thử dòng đầu rồi bỏ, không bấm Hiển thị, dừng kèm lý do; quota 0 và mọi nút dòng mờ → cũng dừng kèm lý do", async () => {
  const a = setupA({ ids: range(6, 1), maxSelect: 0 });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.equal(e.ok, false);
  assert.match(e.reason, /^Shopee không cho hiển thị: Bạn đã chọn quá số sản phẩm tối đa được hiển thị$/);
  assert.equal(a.page.publishClicks.length, 0);
  assert.equal(a.page.checked.size, 0);
  const b = setupA({ ids: range(6, 1), quota: 0 });
  const e2 = await core.runPublishUi(b.deps(), b.run);
  assert.equal(e2.ok, false);
  assert.match(e2.reason, /^Shopee không cho hiển thị: /);
  assert.equal(b.page.publishClicks.length, 0);
  assert.equal(b.page.rowClicks, 0);
  assert.deepEqual(b.page.dangerClicks, []);
});

test("quota >= cỡ trang: vẫn đường 'Chọn tất cả' như cũ (không tick riêng)", async () => {
  const a = setupA({ ids: range(20, 1), quota: 20 });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.equal(e.ok, true);
  assert.deepEqual(a.page.publishClicks.map((c) => c.length), [20]);
  assert.equal(a.page.rowClicks, 0);
});

test("Shopee báo số tối đa trong tooltip (69 / 100 dòng): tick đúng 69 dòng đầu một lượt, bấm; không dò từng dòng", async () => {
  const a = setupA({ ids: range(100, 1), pageSize: 100, quota: 69, tipN: 69 });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.equal(a.page.publishClicks.length, 1);
  assert.deepEqual(a.page.publishClicks[0], range(69, 1));
  assert.equal(a.page.rowClicks, 69);
  assert.ok(a.run.log.some((l) => l.includes("Chọn 69 dòng theo giới hạn Shopee báo (tối đa 69)")));
  assert.equal(e.ok, true);
  assert.match(e.reason, /^Shopee không cho hiển thị: /);
  assert.equal(a.run.removed, 69);
  assert.match(core.buildPublishUiSummary(a.run, e, { total: 31, rows: 31 }), /Đã hiển thị 69 SP trước khi Shopee chặn/);
  const z = setupA({ ids: range(10, 1), tipN: 0, maxSelect: 0 });
  const ez = await core.runPublishUi(z.deps(), z.run);
  assert.equal(ez.ok, false);
  assert.equal(z.page.publishClicks.length, 0);
});

test("số trong tooltip lớn hơn số thật (báo 69, thật 60) → bỏ tick từ dưới lên tới khi nút sáng: còn đúng 60 dòng đầu", async () => {
  const a = setupA({ ids: range(100, 1), pageSize: 100, quota: 60, tipN: 69 });
  await core.runPublishUi(a.deps(), a.run);
  assert.deepEqual(a.page.publishClicks[0], range(60, 1));
  assert.deepEqual(a.page.dangerClicks, []);
});

test("tooltip KHÔNG có số → chọn dần từng dòng (như cũ), vẫn đúng quota", async () => {
  const a = setupA({ ids: range(30, 1), quota: 7 });
  await core.runPublishUi(a.deps(), a.run);
  assert.deepEqual(a.page.publishClicks[0], range(7, 1));
  assert.ok(a.run.log.some((l) => l.includes("Chọn dần: giữ 7/")));
});

test("nút thanh dưới cập nhật CHẬM (đọc trạng thái cũ): sau chọn dần vẫn bỏ tick từ dưới lên tới khi hợp lệ, không bấm số dòng quá quota", async () => {
  const a = setupA({ ids: range(30, 1), quota: 5, footerLagMs: 1000 });
  await core.runPublishUi(a.deps(), a.run);
  assert.deepEqual(a.page.publishClicks[0], range(5, 1));
  const b = setupA({ ids: range(100, 1), pageSize: 100, quota: 60, tipN: 69, footerLagMs: 1000 });
  await core.runPublishUi(b.deps(), b.run);
  assert.deepEqual(b.page.publishClicks[0], range(60, 1));
});

test("nút Hiển thị chỉ mờ bằng eds-button--disabled (quota 10 / 20, không tipN): bấm đúng 10 dòng đầu, không bấm khi tick quá 10, không bấm Xóa/Ẩn", async () => {
  const probe = setupA({ ids: range(20, 1), quota: 10, edsDisable: true });
  const ui = probe.deps().ui;
  assert.equal(ui.clickHeader(), true);
  const btn = ui.footer().button;
  assert.equal(btn.el.disabled, false);
  assert.equal(btn.el.getAttribute("disabled"), null);
  assert.equal(btn.el.getAttribute("aria-disabled"), null);
  assert.match(btn.el.className, /\beds-button--disabled\b/);
  assert.doesNotMatch(btn.el.className, /(^|\s)disabled(\s|$)/);
  assert.equal(btn.enabled, false);
  assert.equal(ui.clickFooterPublish(), false);
  assert.deepEqual(probe.page.publishClickSizes, []);
  assert.deepEqual(probe.page.publishClicks, []);

  const a = setupA({ ids: range(20, 1), quota: 10, edsDisable: true });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.deepEqual(a.page.publishClicks, [range(10, 1)]);
  assert.deepEqual(a.page.publishClickSizes, [10]);
  assert.deepEqual(a.page.dangerClicks, []);
  assert.equal(e.ok, true);
});

test("ô tick khóa khi đã đủ chỗ (lockBox, quota 10 / 20): chọn dần dừng ở ô khóa, bấm Hiển thị đúng 10 dòng đầu", async () => {
  const a = setupA({ ids: range(20, 1), quota: 10, lockBox: true });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.deepEqual(a.page.publishClicks, [range(10, 1)]);
  assert.equal(a.page.rowClicks, 10);
  assert.doesNotMatch(e.reason, /không tick được dòng để chọn dần/);
  assert.doesNotMatch(e.reason, /không tick được "Chọn tất cả"/);
  assert.equal(e.ok, true);
  assert.deepEqual(a.page.dangerClicks, []);
});

test("shop còn đủ chỗ (quota ≥ 20, không khóa ô): vẫn một lần Chọn tất cả, không tick từng dòng", async () => {
  const a = setupA({ ids: range(20, 1), quota: 20 });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.equal(e.ok, true);
  assert.deepEqual(a.page.publishClicks, [range(20, 1)]);
  assert.equal(a.page.rowClicks, 0);
  assert.equal(a.page.headerClicks, 1);
});

test("tooltip 69 và backoff 69→60 vẫn đúng số dòng", async () => {
  const tip = setupA({ ids: range(100, 1), pageSize: 100, quota: 69, tipN: 69 });
  await core.runPublishUi(tip.deps(), tip.run);
  assert.deepEqual(tip.page.publishClicks[0], range(69, 1));
  const back = setupA({ ids: range(100, 1), pageSize: 100, quota: 60, tipN: 69 });
  await core.runPublishUi(back.deps(), back.run);
  assert.deepEqual(back.page.publishClicks[0], range(60, 1));
});

test("draftCount: đọc 'N Sản Phẩm' (phần tử lá, bỏ dấu chấm nghìn), không dính nút 'Thêm 1 sản phẩm mới'", () => {
  const leaf = (t, children = []) => ({ textContent: t, children });
  const doc = (els, body) => ({ querySelectorAll: (sel) => (sel === "*" ? els : []), body: { textContent: body } });
  const withLeaf = core.makeDraftListUi({ document: doc([leaf("Thêm 1 sản phẩm mới"), leaf("2.527 Sản Phẩm")], "Thêm 1 sản phẩm mới 2.527 Sản Phẩm") });
  assert.equal(withLeaf.draftCount().total, 2527);
  const bodyOnly = core.makeDraftListUi({ document: doc([], "Thêm 1 sản phẩm mới Bản nháp 647 Sản Phẩm") });
  assert.equal(bodyOnly.draftCount().total, 647);
  const page = makeDraftPage({ core, clock: makeClock(), ids: range(5, 1), extraBodyText: "Thêm 1 sản phẩm mới " });
  assert.equal(core.makeDraftListUi({ document: page.document }).draftCount().total, 5);
});

test("vượt hạn niêm yết: bấm Hiển thị xong mới hiện thanh → đúng 1 lần bấm, không lần 2, SP còn trong list, không bấm Xóa/Ẩn", async () => {
  const ids = range(8, 1);
  const { page, clock, deps, run } = setupA({ ids, listingLimitOnPublish: true });
  const t0 = clock.now();
  const end = await core.runPublishUi(deps(), run);
  assert.equal(page.publishClicks.length, 1);
  assert.match(end.reason, /^Shopee không cho hiển thị: /);
  assert.match(end.reason, /exceeds shop listing limit/i);
  assert.equal(end.reason, `Shopee không cho hiển thị: ${run.lastNote}`);
  assert.equal(end.ok, run.removed > 0);
  assert.equal(run.removed, 0);
  assert.deepEqual(page.dangerClicks, []);
  assert.deepEqual(page.all, ids);
  assert.ok(clock.now() - t0 < 60_000);
});

test("vượt hạn niêm yết: thanh hiện sẵn từ đầu → 0 lần bấm Hiển thị", async () => {
  const ids = range(8, 1);
  const { page, clock, deps, run } = setupA({ ids, listingLimitVisible: true });
  const t0 = clock.now();
  const end = await core.runPublishUi(deps(), run);
  assert.equal(page.publishClicks.length, 0);
  assert.equal(page.headerClicks, 0);
  assert.equal(page.rowClicks, 0);
  assert.match(end.reason, /^Shopee không cho hiển thị: /);
  assert.match(end.reason, /exceeds shop listing limit/i);
  assert.equal(end.reason, `Shopee không cho hiển thị: ${run.lastNote}`);
  assert.equal(end.ok, run.removed > 0);
  assert.equal(run.removed, 0);
  assert.deepEqual(page.dangerClicks, []);
  assert.ok(clock.now() - t0 < 60_000);
});

test("câu vượt hạn chỉ nằm trong con cao 0 / display:none: shopListingLimit null, vẫn bấm và hiển thị hết SP", async () => {
  const ids = range(5, 1);
  const sentence = "The shop cannot create product because the product number exceeds shop listing limit";
  const { page, deps, run } = setupA({ ids });
  const hidden = {
    nodeType: 1, hidden: false, rect: { width: 1200, height: 0 }, style: { display: "none" }, textContent: sentence,
    childNodes: [{ nodeType: 3, textContent: sentence }],
    getBoundingClientRect() { return this.rect; },
  };
  const parent = {
    nodeType: 1, hidden: false, rect: { width: 1200, height: 800 }, style: {}, childNodes: [hidden],
    get textContent() { return sentence; },
    getBoundingClientRect() { return this.rect; },
  };
  const orig = page.document.querySelectorAll;
  page.document.querySelectorAll = (sel) => (sel === "*" ? [parent, hidden, ...orig(sel)] : orig(sel));
  const ui = core.makeDraftListUi({ document: page.document });
  assert.match(parent.textContent, /exceeds shop listing limit/i);
  assert.equal(ui.shopListingLimit(), null);
  const end = await core.runPublishUi(deps(), run);
  assert.equal(ui.shopListingLimit(), null);
  assert.deepEqual(page.publishClicks, [ids]);
  assert.deepEqual(page.all, []);
  assert.equal(end.ok, true);
  assert.equal(end.reason, "đã hết bản nháp");
});

test("câu vượt hạn trong span của cha opacity 0 hoặc height 0 overflow hidden: shopListingLimit null, vẫn hiển thị hết", async () => {
  const sentence = "The shop cannot create product because the product number exceeds shop listing limit";
  const cases = [
    { name: "opacity 0", rect: { width: 400, height: 40 }, style: { opacity: "0" } },
    { name: "height 0 overflow hidden", rect: { width: 400, height: 0 }, style: { overflow: "hidden" } },
  ];
  for (const c of cases) {
    const ids = range(4, 1);
    const { page, deps, run } = setupA({ ids });
    const span = {
      nodeType: 1, hidden: false, rect: { width: 240, height: 24 }, style: { opacity: "1" }, textContent: sentence,
      getBoundingClientRect() { return this.rect; },
    };
    const parent = {
      nodeType: 1, hidden: false, parentElement: null, rect: c.rect, style: c.style, childNodes: [span],
      get textContent() { return sentence; },
      getBoundingClientRect() { return this.rect; },
    };
    span.parentElement = parent;
    const orig = page.document.querySelectorAll;
    page.document.querySelectorAll = (sel) => (sel === "*" ? [parent, span, ...orig(sel)] : orig(sel));
    const ui = core.makeDraftListUi({ document: page.document });
    assert.equal(ui.shopListingLimit(), null, c.name);
    const end = await core.runPublishUi(deps(), run);
    assert.equal(ui.shopListingLimit(), null, c.name);
    assert.deepEqual(page.publishClicks, [ids], c.name);
    assert.deepEqual(page.all, [], c.name);
    assert.equal(end.ok, true, c.name);
    assert.equal(end.reason, "đã hết bản nháp", c.name);
  }
});

test("vượt hạn sau khi một SP đã rời list: cộng đúng 1, ok, không bấm Hiển thị lần 2", async () => {
  const ids = [1, 2];
  const { page, clock, deps, run } = setupA({ ids, stuck: new Set([2]) });
  const origAt = clock.at.bind(clock);
  clock.at = (ms, fn) => origAt(ms, () => {
    const before = page.all.length;
    fn();
    if (page.all.length < before) page.listingLimitShown = true;
  });
  const end = await core.runPublishUi(deps(), run);
  assert.deepEqual(page.publishClicks, [ids]);
  assert.equal(run.removed, 1);
  assert.equal(end.ok, true);
  assert.match(end.reason, /^Shopee không cho hiển thị: /);
  assert.match(end.reason, /exceeds shop listing limit/i);
  assert.deepEqual(page.all, [2]);
  assert.equal(run.lastIds.length, 0);
});

// ══ (B) content.js THẬT ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

const mkDom = () => {
  const els = new Map();
  const mk = () => {
    const handlers = {};
    return { style: {}, hidden: false, disabled: false, textContent: "", value: "", innerHTML: "", addEventListener(t, f) { handlers[t] = f; }, click: () => handlers.click?.(), focus() {}, appendChild() {} };
  };
  const root = { innerHTML: "", querySelector: (sel) => { if (!els.has(sel)) els.set(sel, mk()); return els.get(sel); } };
  return { el: (sel) => root.querySelector(sel), host: { ...mk(), attachShadow: () => root } };
};

/**
 * Nạp sync-core.js + content.js THẬT vào một "trang" mới (= một lần tải trang). `page` / `clock` / `session` / `lock` DÙNG CHUNG giữa các lần nạp để mô phỏng tải lại.
 * Trang cũ "chết" khi test gọi kill(): mọi hẹn giờ của nó không chạy nữa.
 */
const loadTab = ({ page, clock, session = new Map(), lock = createLockManager(memoryStore()), tabId = 1, href = DRAFT_URL, shopId = 7, limit429 = 0, shopQuota, giuChoDongBo90 = false } = {}) => {
  const st = { dead: false, sent: [], posts: [], gets: [], assigned: [], reloads: 0, intervals: [], logs: [], listener: null, lockEvents: [], pushes: 0, cookiesCalls: 0, cho90: [], daHuyTimer: [] };
  let timerSeq = 0;
  const dom = mkDom();
  const respond = (json, status = 200) => ({ status, ok: status === 200, json: async () => json });
  const fetchImpl = async (url, init = {}) => {
    const u = new URL(url);
    if (init.method === "POST") { st.posts.push(u.pathname); return respond({ code: 0 }); }
    st.gets.push(u.pathname);
    if (u.pathname.endsWith("/get_product_count_limit") && shopQuota) {
      if (shopQuota === "429") return respond({}, 429);
      return respond({ code: 0, data: { current_published: shopQuota.used, publish_limit: shopQuota.limit } });
    }
    if (st.cookiesCalls >= 5 && st.cookiesCalls <= limit429 + 4 &&   // 4 cookiesCalls đầu = khởi động + prepare (hạn mức) + xác nhận (shopId) + đọc hạn mức lúc bắt đầu; các lần sau = các lượt đồng bộ
      /(get_draft_product_list|search_product_list)$/.test(u.pathname)) return respond({}, 429);   // Shopee giới hạn tần suất trong ${limit429} lượt đồng bộ đầu
    if (u.pathname === "/api/selleraccount/shop_info/") return respond({ code: 0, data: { shop_id: shopId, name: `shop${shopId}` } });
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number")); const size = Math.min(Number(u.searchParams.get("page_size")), 48);
      return respond({ code: 0, data: { products: page.all.slice((n - 1) * size, n * size).map((id) => ({ id, name: `N${id}`, parent_sku: `D${id}`, validation_flag: 31 })), page_info: { total: page.all.length } } });
    }
    if (u.pathname.endsWith("/search_product_list")) return respond({ code: 0, data: { products: [], page_info: { cursor: "", total: 0 } } });
    throw new Error("URL lạ " + url);
  };
  const FakeDate = class extends Date { static now() { return clock.now(); } };
  const ctx = vm.createContext({
    URL, Date: FakeDate, Math, JSON, Number, String, Array, Object, Set, Error, Promise, encodeURIComponent, console: { log: (...a) => st.logs.push(a.join(" ")) },
    // mọi hẹn giờ của content (nghỉ 300 ms / 5–10 giây...) chạy ngay nhưng cộng vào đồng hồ giả; trang đã chết thì không chạy gì.
    setTimeout: (f, ms) => {
      const id = ++timerSeq;
      // Vòng chờ 90 giây sau 429: test giữ lại để bấm Dừng cắt được, không để timer 0ms nuốt mất.
      if (giuChoDongBo90 && ms === 90_000) { st.cho90.push({ id, f, ms }); return id; }
      realST(() => { if (st.dead || page.reloadRequested) return; clock.advance(ms); f(); }, 0);
      return id;
    },
    clearTimeout: (id) => {
      const i = st.cho90.findIndex((t) => t.id === id);
      if (i >= 0) { st.cho90.splice(i, 1); st.daHuyTimer.push(id); }
    },
    setInterval: (f) => { st.intervals.push(f); return st.intervals.length; }, clearInterval: () => {},
    fetch: (url, init) => fetchImpl(url, init),
    navigator: { clipboard: { writeText: async () => {} } },
    document: { ...page.document, body: { appendChild() {}, get textContent() { return page.document.body.textContent; } }, createElement: () => dom.host },
    localStorage: { getItem: () => null },
    sessionStorage: { getItem: (k) => (session.has(k) ? session.get(k) : null), setItem: (k, v) => { session.set(k, String(v)); }, removeItem: (k) => { session.delete(k); } },
    location: { href, hash: "", assign: (u) => { st.assigned.push(u); }, reload: () => { st.reloads++; } },
    chrome: {
      runtime: {
        sendMessage: async (msg) => {
          st.sent.push(msg.type);
          switch (msg.type) {
            case "SELLER_SYNC_COOKIES": st.cookiesCalls++; return { cds: "cds-abc", shopUserId: "5" };
            case "SELLER_SYNC_PUSH": st.pushes++; return { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_LOCK_ACQUIRE": return lock.acquire({ owner: tabId, kind: msg.kind, resume: msg.resume === true });
            case "SELLER_LOCK_HEARTBEAT": return { ok: await lock.heartbeat(msg.token) };
            case "SELLER_LOCK_RELEASE": { const r = { ok: await lock.release(msg.token) }; st.lockEvents.push("release"); return r; }
            default: return { ok: true };
          }
        },
        onMessage: { addListener: (f) => { st.listener = f; } },
      },
    },
  });
  ctx.globalThis = ctx;
  vm.runInContext(CORE_SRC, ctx);
  vm.runInContext(CONTENT_SRC, ctx);
  const call = (msg) => new Promise((resolve) => { st.listener(msg, {}, resolve); });
  const note = () => dom.el(".note").textContent;
  return { st, call, note, el: dom.el, session, lock, kill: () => { st.dead = true; } };
};

const newWorld = (opts = {}) => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: range(45, 1000), ...opts });
  return { clock, page, session: new Map(), lock: createLockManager(memoryStore()) };
};
const RUN_KEY = "seller-sync-ui-publish-run";
const prepareAndConfirm = async (tab) => {
  const prep = await tab.call({ type: "SELLER_PUBLISH_PREPARE" });
  assert.equal(prep.ok, true);
  return { prep, conf: await tab.call({ type: "SELLER_PUBLISH_CONFIRM", planId: prep.summary.planId }) };
};

test("content: prepare KHÔNG gọi API nào (không đọc bản nháp) — chỉ hiện chữ xác nhận + planId; confirm cần đúng planId, planId lạ / kế hoạch quá hạn bị từ chối, chưa lấy khoá", async () => {
  const w = newWorld();
  const tab = loadTab(w);
  const prep = await tab.call({ type: "SELLER_PUBLISH_PREPARE" });
  assert.equal(prep.ok, true);
  assert.equal(prep.empty, false);
  assert.match(prep.summary.planId, /^p\d+-/);
  assert.match(prep.summary.text, /^Sẽ tự tick "Chọn tất cả" rồi bấm "Hiển thị" của Shopee trên trang Bản nháp, lặp lại sau mỗi lần trang tải lại cho tới khi hết bản nháp hiển thị được\. Bấm Xác nhận để bắt đầu\.\n\(không đọc được giới hạn shop — sẽ dựa vào nút Hiển thị của Shopee\)$/);
  assert.deepEqual(tab.st.gets, ["/api/v3/opt/mpsku/list/get_product_count_limit"]);   // chỉ ĐỌC hạn mức shop (không đọc bản nháp, không API hiển thị)
  assert.deepEqual(tab.st.posts, []);
  assert.equal((await tab.call({ type: "SELLER_PUBLISH_STATUS" })).pending.planId, prep.summary.planId);
  assert.deepEqual(plain(await tab.call({ type: "SELLER_PUBLISH_LABELS" })), { ok: true, labels: [] });
  for (const bad of ["p1-x", undefined, "", 5]) {
    const r = await tab.call({ type: "SELLER_PUBLISH_CONFIRM", planId: bad });
    assert.equal(r.ok, false);
    assert.equal(r.stalePlan, true);
  }
  assert.equal(tab.st.sent.includes("SELLER_LOCK_ACQUIRE"), false);
  assert.equal(w.page.headerClicks, 0);                                            // chưa đụng trang
  assert.equal(w.session.has(RUN_KEY), false);
  const c = await tab.call({ type: "SELLER_PUBLISH_CANCEL" });
  assert.deepEqual(plain([c.ok, c.stopping]), [true, false]);
  assert.equal((await tab.call({ type: "SELLER_PUBLISH_STATUS" })).pending, null);
  assert.equal((await tab.call({ type: "SELLER_PUBLISH_CONFIRM", planId: prep.summary.planId })).ok, false);   // đã huỷ: không còn kế hoạch
  assert.equal((await tab.call({ type: "SELLER_PUBLISH_STOP" })).ok, false);       // không có lượt nào: Dừng không làm gì
});

test("content: đang ở trang Bản nháp → Xác nhận chạy NGAY: lấy khoá 'publish', vòng lặp tick + bấm Hiển thị tới hết, xoá trạng thái, đồng bộ Hub, nhả khoá; KHÔNG POST API nào, KHÔNG hẹn tải lại", async () => {
  const w = newWorld({ mode: "refresh", modal: "confirm" });
  const tab = loadTab(w);
  const { conf } = await prepareAndConfirm(tab);
  assert.deepEqual(plain([conf.ok, conf.started]), [true, true]);
  assert.equal((await tab.call({ type: "SELLER_PUBLISH_STATUS" })).running, true);
  assert.equal((await w.lock.status())?.kind, "publish");
  assert.equal(w.session.has(RUN_KEY), true);                                      // trạng thái lưu ở sessionStorage của tab
  await until(async () => (await tab.call({ type: "SELLER_PUBLISH_STATUS" })).running === false, "lượt chạy xong");
  await until(() => /Xong/.test(tab.note()) && tab.st.pushes === 1, "tóm tắt + đồng bộ Hub");
  assert.deepEqual(w.page.all, []);
  assert.deepEqual(w.page.publishClicks.map((c) => c.length), [20, 20, 5]);
  assert.deepEqual(w.page.modalClicks, ["Xác nhận", "Xác nhận", "Xác nhận"]);
  assert.deepEqual(w.page.dangerClicks, []);
  assert.match(tab.note(), /^✓ Xong: đã hết bản nháp\.\n3 vòng, 3 lần bấm Hiển thị, 45 SP đã rời bản nháp · \d+ giây\.\nBản nháp: 45 → 0\.\n✓ Đã đồng bộ shop7/);
  assert.equal(w.session.has(RUN_KEY), false);                                     // xong: xoá trạng thái
  assert.equal(await w.lock.status(), null);                                       // và nhả khoá
  assert.equal(tab.st.reloads, 0);                                                 // không hẹn tải lại sau lượt UI
  assert.deepEqual(tab.st.posts, []);                                              // không POST publish_product (hay gì khác)
  assert.equal(tab.st.gets.some((p) => p.includes("publish")), false);
  assert.deepEqual(tab.st.assigned, []);
});

test("content: đang ở trang KHÁC → Xác nhận lưu trạng thái, nhả khoá, chuyển tới trang Bản nháp (location.assign); trang mới (content mới) tự lấy lại khoá và chạy tiếp tới hết", async () => {
  const w = newWorld({ mode: "refresh" });
  const tab1 = loadTab({ ...w, href: `${ORIGIN}/portal/product/list/all` });
  const { conf } = await prepareAndConfirm(tab1);
  assert.deepEqual(plain([conf.ok, conf.navigating]), [true, true]);
  assert.deepEqual(tab1.st.assigned, [DRAFT_URL]);
  assert.equal(await w.lock.status(), null);                                       // nhả khoá trước khi chuyển
  const saved = JSON.parse(w.session.get(RUN_KEY));
  assert.deepEqual(plain([saved.active, saved.navigating, saved.clicks]), [true, true, 0]);
  assert.equal(w.page.headerClicks, 0);                                            // chưa bấm gì ở trang cũ
  tab1.kill();
  const tab2 = loadTab({ ...w });                                                  // trang Bản nháp vừa tải xong
  await until(() => !w.session.has(RUN_KEY) && /Xong/.test(tab2.note()), "chạy tiếp ở trang mới");
  assert.deepEqual(w.page.publishClicks.map((c) => c.length), [20, 20, 5]);
  assert.equal(await w.lock.status(), null);
  assert.equal(tab2.st.pushes, 1);
});

test("content: trang TẢI LẠI giữa lượt (Shopee reload sau khi bấm Hiển thị): bản content mới đọc sessionStorage, lấy lại khoá (resume) và chạy tiếp; cộng dồn; Dừng ở bản mới kết thúc sạch (xoá trạng thái, nhả khoá)", async () => {
  const w = newWorld({ mode: "reload" });
  let tab = loadTab(w);
  await prepareAndConfirm(tab);
  let reloads = 0;
  for (let guard = 0; guard < 6; guard++) {
    await until(() => w.page.reloadRequested || !w.session.has(RUN_KEY), "bấm Hiển thị / xong");
    if (!w.page.reloadRequested) break;
    reloads++;
    tab.kill();                                                                    // trang chết
    assert.equal(JSON.parse(w.session.get(RUN_KEY)).lastIds.length > 0, true);
    assert.equal((await w.lock.status())?.kind, "publish");                       // khoá còn nguyên (token của trang chết)
    w.page.reloadRequested = false;
    if (reloads === 2) break;
    tab = loadTab(w);                                                              // trang mới tải xong
  }
  assert.equal(reloads, 2);
  // lần tải lại thứ hai: bản mới đang nghỉ giữa vòng thì user bấm Dừng
  tab = loadTab(w);
  await until(async () => (await tab.call({ type: "SELLER_PUBLISH_STATUS" })).running === true, "bản mới đang chạy");
  assert.equal((await tab.call({ type: "SELLER_PUBLISH_STATUS" })).stopping, false);
  const stop = await tab.call({ type: "SELLER_PUBLISH_STOP" });
  assert.equal(stop.ok, true);
  await until(() => !w.session.has(RUN_KEY) && /Đã dừng/.test(tab.note()), "kết thúc sau Dừng");
  assert.equal(await w.lock.status(), null);
  assert.equal(w.page.dangerClicks.length, 0);
  assert.equal(w.page.publishClicks.length, 2);                                    // bản mới chưa kịp bấm lần nào (Dừng trong lúc nghỉ)
  assert.match(tab.note(), /^Đã dừng: đã dừng theo yêu cầu\.\n2 vòng, 2 lần bấm Hiển thị, 40 SP đã rời bản nháp/);
});

test("content: Dừng qua tin nhắn khi đang chạy → kết thúc 'Đã dừng' sau vòng đang bấm dở, xoá trạng thái, nhả khoá, đồng bộ Hub; nút Dừng hiện / ẩn đúng; Huỷ khi đang chạy = Dừng", async () => {
  const w = newWorld({ mode: "refresh", refreshMs: 20_000 });
  const tab = loadTab(w);
  const { conf } = await prepareAndConfirm(tab);
  assert.equal(conf.started, true);
  assert.equal(tab.el(".pstop").hidden, false);                                    // nút "Dừng hiển thị" của nút nổi
  await until(() => w.page.publishClicks.length >= 1, "bấm lần đầu");
  assert.equal((await tab.call({ type: "SELLER_DELETE_PREPARE" })).ok, false);     // đang hiển thị: xoá bị từ chối (một cờ busy)
  assert.equal((await tab.call({ type: "SELLER_SYNC_RUN" })).ok, false);
  const c = await tab.call({ type: "SELLER_PUBLISH_CANCEL" });
  assert.deepEqual(plain([c.ok, c.stopping]), [true, true]);
  assert.match(c.text, /Huỷ đã chuyển thành Dừng hiển thị/);
  assert.equal(JSON.parse(w.session.get(RUN_KEY)).stopRequested, true);            // lưu cờ: tải lại cũng không chạy tiếp
  await until(async () => (await tab.call({ type: "SELLER_PUBLISH_STATUS" })).running === false && tab.st.pushes === 1, "dừng xong + đồng bộ");
  assert.match(tab.note(), /^Đã dừng: đã dừng theo yêu cầu\./);
  assert.equal(w.page.publishClicks.length, 1);
  assert.equal(w.session.has(RUN_KEY), false);
  assert.equal(await w.lock.status(), null);
  assert.equal(tab.el(".pstop").hidden, true);
});

test("content: tab khác đang giữ khoá → Xác nhận bị từ chối ('hiển thị bản nháp' / tên việc kia), không đụng trang; bản chạy tiếp sau tải lại gặp khoá của tab khác → dừng, xoá trạng thái", async () => {
  const w = newWorld();
  const other = await w.lock.acquire({ owner: 2, kind: "delete" });
  assert.equal(other.ok, true);
  const tab = loadTab(w);
  const { conf } = await prepareAndConfirm(tab);
  assert.equal(conf.ok, false);
  assert.match(conf.error, /đang chạy ở tab khác \(xoá bản nháp, \d+ giây trước\)/);
  assert.equal(w.page.headerClicks, 0);
  assert.equal(w.session.has(RUN_KEY), false);
  assert.equal((await tab.call({ type: "SELLER_PUBLISH_STATUS" })).running, false);

  // sau tải lại: trạng thái còn, nhưng khoá do TAB KHÁC giữ (owner 2) → không nhận lại (resume chỉ cho chính tab)
  const run = core.newPublishRun(w.clock.now(), "5");
  run.clicks = 1; run.round = 1; run.lastIds = [1000];
  w.session.set(RUN_KEY, JSON.stringify(run));
  const tab2 = loadTab({ ...w, tabId: 1 });
  await until(() => !w.session.has(RUN_KEY) && /Dừng hiển thị/.test(tab2.note()), "dừng vì khoá tab khác");
  assert.match(tab2.note(), /✗ Dừng hiển thị: đang chạy ở tab khác \(xoá bản nháp/);
  assert.equal(w.page.headerClicks, 0);
  assert.equal((await w.lock.status())?.owner, 2);                                 // khoá của tab kia còn nguyên
});

test("content: trạng thái cũ hơn 30 phút / sai dạng / tab không ở trang Bản nháp → bỏ, KHÔNG lấy khoá, KHÔNG đụng trang; trạng thái đã yêu cầu dừng → không chạy tiếp", async () => {
  const w = newWorld();
  const base = core.newPublishRun(w.clock.now(), "5");
  const cases = [
    ["quá 30 phút", { raw: JSON.stringify({ ...base, updatedAt: w.clock.now() - 31 * 60_000 }), href: DRAFT_URL }],
    ["sai dạng", { raw: "rác", href: DRAFT_URL }],
    ["không ở trang Bản nháp", { raw: JSON.stringify(base), href: `${ORIGIN}/portal/product/list/all` }],
    ["đã yêu cầu dừng", { raw: JSON.stringify({ ...base, stopRequested: true }), href: DRAFT_URL }],
  ];
  for (const [name, c] of cases) {
    const s = new Map([[RUN_KEY, c.raw]]);
    const tab = loadTab({ ...w, session: s, href: c.href });
    await tick(); await tick();
    assert.equal(s.has(RUN_KEY), false, name);
    assert.equal(tab.st.sent.includes("SELLER_LOCK_ACQUIRE"), false, name);
    assert.equal(w.page.headerClicks, 0, name);
    assert.equal((await tab.call({ type: "SELLER_PUBLISH_STATUS" })).running, false, name);
  }
});

test("content: mất khoá chung giữa chừng (heartbeat bị từ chối) → lượt hiển thị tự DỪNG", async () => {
  const w = newWorld({ mode: "refresh", refreshMs: 30_000 });
  const tab = loadTab(w);
  await prepareAndConfirm(tab);
  await until(() => w.page.publishClicks.length >= 1, "bấm lần đầu");
  await w.lock.releaseOwner(1);                                                    // khoá bị thay / hết hạn
  for (const f of tab.st.intervals) await f();                                                     // tới nhịp heartbeat: bị từ chối → Dừng
  await until(async () => (await tab.call({ type: "SELLER_PUBLISH_STATUS" })).running === false, "tự dừng");
  assert.ok(tab.st.logs.some((l) => l.includes("mất khoá chung")));
  assert.equal(w.page.publishClicks.length, 1);
  assert.equal(w.session.has(RUN_KEY), false);
});

test("content: nguồn không còn đường API hiển thị — không publish_product, không makeBridgePostJson mặc định cho hiển thị; không hẹn tải lại cho op 'publish'", () => {
  assert.equal(CONTENT_SRC.includes("publish_product"), false);
  assert.equal(CORE_SRC.includes('publishDraft'), false);
  assert.equal(/publishPostJson|createPublishSession|preparePublishDrafts|publishOutcome/.test(CONTENT_SRC + CORE_SRC), false);
  assert.equal(/withReload\([^)]*"publish"/.test(CONTENT_SRC), false);
  assert.equal(/Xóa|Xoá|"Ẩn"/.test(CORE_SRC.slice(CORE_SRC.indexOf("const DRAFT_UI"), CORE_SRC.indexOf("const PUBLISH_UI")).replace(/\/\/[^\n]*|\/\*[\s\S]*?\*\//g, "")), false);   // selector của DRAFT_UI không chứa chữ nút Xóa / Ẩn (nút Xóa nằm ở vòng xoá riêng)
});

const quotaRun = (clock, left, limit = 1100) => { const r = newRun(clock); r.quota = { limit, used: limit - left, left, at: clock.now() }; r.quotaBase = 0; return r; };

test("tooltip 69 lớn hơn chỗ thật 60, ô vượt chỗ bị khóa: bấm Hiển thị đúng 60 dòng đầu, không lỗi tick theo giới hạn", async () => {
  const a = setupA({ ids: range(100, 1), pageSize: 100, quota: 60, tipN: 69, lockBox: true });
  const e = await core.runPublishUi(a.deps(), a.run);
  assert.deepEqual(a.page.publishClicks[0], range(60, 1));
  assert.equal(a.page.publishClicks.length, 1);
  assert.doesNotMatch(e.reason, /không tick được các dòng theo giới hạn/);
});

test("suất tự đếm 12 lớn hơn chỗ thật 10, ô vượt chỗ bị khóa: bấm Hiển thị đúng 10 dòng đầu", async () => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: range(20, 1), quota: 10, lockBox: true });
  const run = quotaRun(clock, 12);
  const e = await core.runPublishUi(mkDeps(page, clock), run);
  assert.deepEqual(page.publishClicks[0], range(10, 1));
  assert.equal(page.publishClicks.length, 1);
  assert.doesNotMatch(e.reason, /không tick được các dòng theo giới hạn/);
});

test("hạn mức biết trước: còn trống 69 / trang 100 dòng → tick ĐÚNG 69 dòng đầu ngay, KHÔNG 'Chọn tất cả' ở vòng đầu; vòng sau (ta đếm hết suất) vẫn để giao diện Shopee quyết; tóm tắt có dòng giới hạn", async () => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: range(100, 1), pageSize: 100, quota: 69 });
  const run = quotaRun(clock, 69);
  const saved = [];
  const e = await core.runPublishUi(mkDeps(page, clock, { saved }), run);
  assert.deepEqual(page.publishClicks[0], range(69, 1));
  assert.equal(page.publishClicks.length, 1);
  assert.equal(page.rowClicks, 69);
  assert.ok(run.log.some((l) => l.includes("Còn trống ~69 suất (giới hạn 1100) → chọn 69 dòng")));
  assert.ok(page.headerClicks >= 1);                                               // vòng sau: ta đếm 0 nhưng vẫn thử select-all để Shopee quyết (hết suất)
  assert.equal(e.ok, true);
  assert.match(e.reason, /^Shopee không cho hiển thị/);
  const text = core.buildPublishUiSummary(run, e, { total: 31, rows: 31 });
  assert.match(text, /Giới hạn shop 1100; lúc bắt đầu đã dùng 1031, còn trống 69; đã hiển thị 69\./);
  assert.match(text, /Đã hiển thị 69 SP trước khi Shopee chặn/);
  assert.equal(JSON.parse(saved.at(-1)).quota.left, 69);                           // sống qua tải lại trang (sessionStorage)
  assert.equal(core.parsePublishRun(JSON.stringify(run), run.updatedAt).quota.limit, 1100);
});

test("ta đếm thiếu suất (nói còn 0) nhưng Shopee UI vẫn cho 5 → vẫn hiển thị 5 qua đường giao diện (không dừng mù)", async () => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: range(20, 1), quota: 5 });
  const run = quotaRun(clock, 0, 100);
  await core.runPublishUi(mkDeps(page, clock), run);
  assert.deepEqual(page.publishClicks[0], range(5, 1));
  assert.ok(page.headerClicks >= 1);
});

test("content: prepare đọc hạn mức shop — còn trống → chữ 'Giới hạn shop…'; hết suất → empty, không có kế hoạch; 429 / không đọc được → vẫn cho xác nhận, chạy bằng giao diện", async () => {
  const w = newWorld({ ids: range(100, 1), pageSize: 100, quota: 69 });
  const tab = loadTab({ ...w, shopQuota: { limit: 1100, used: 1031 } });
  const prep = await tab.call({ type: "SELLER_PUBLISH_PREPARE" });
  assert.equal(prep.empty, false);
  assert.match(prep.summary.text, /\nGiới hạn shop: 1100 SP, đang dùng 1031, còn trống 69 → lượt này hiển thị tối đa 69 SP\.$/);
  const conf = await tab.call({ type: "SELLER_PUBLISH_CONFIRM", planId: prep.summary.planId });
  assert.equal(conf.ok, true);
  await until(async () => (await tab.call({ type: "SELLER_PUBLISH_STATUS" })).running === false && /Xong|Dừng/.test(tab.note()), "lượt xong");
  assert.deepEqual(w.page.publishClicks[0], range(69, 1));
  assert.match(tab.note(), /Giới hạn shop 1100; lúc bắt đầu đã dùng 1031, còn trống 69; đã hiển thị 69\./);

  const z = loadTab({ ...newWorld({ ids: range(10, 1) }), shopQuota: { limit: 1100, used: 1100 } });
  const pz = await z.call({ type: "SELLER_PUBLISH_PREPARE" });
  assert.deepEqual(plain([pz.ok, pz.empty]), [true, true]);
  assert.match(pz.text, /^Shop đã hết suất \(1100\/1100\) — không hiển thị được thêm SP nào/);
  assert.equal((await z.call({ type: "SELLER_PUBLISH_STATUS" })).pending, null);

  for (const shopQuota of ["429", undefined]) {                                    // 429 / lỗi đọc: không biết, không chết
    const w2 = newWorld({ ids: range(12, 1), quota: 7 });
    const t2 = loadTab({ ...w2, shopQuota });
    const p2 = await t2.call({ type: "SELLER_PUBLISH_PREPARE" });
    assert.equal(p2.empty, false);
    assert.match(p2.summary.text, /không đọc được giới hạn shop/);
    await t2.call({ type: "SELLER_PUBLISH_CONFIRM", planId: p2.summary.planId });
    await until(async () => (await t2.call({ type: "SELLER_PUBLISH_STATUS" })).running === false && /Xong|Dừng/.test(t2.note()), "lượt xong (UI)");
    assert.deepEqual(w2.page.publishClicks[0], range(7, 1));                       // đường giao diện chọn dần
  }
});

test("content: ghi kết quả hiển thị trước đồng bộ Hub; Dừng lúc chờ 90 giây cắt vòng và không thử lại", async () => {
  const RESULT = "seller-sync-appdrive-publish-result";
  const w = newWorld({ mode: "refresh", ids: range(5, 1) });
  const tab = loadTab({ ...w, limit429: 99, giuChoDongBo90: true });
  await prepareAndConfirm(tab);
  await until(() => tab.st.cho90.some((t) => t.ms === 90_000), "đang chờ 90 giây để đồng bộ lại");
  assert.equal(w.session.has(RESULT), true, "đã ghi kết quả trước vòng chờ");
  const truoc = JSON.parse(w.session.get(RESULT));
  assert.equal(truoc.done, true);
  assert.equal(truoc.ok, true);
  assert.ok(truoc.at > 0);
  assert.equal(/Đã đồng bộ|Chưa đồng bộ/.test(truoc.text), false);
  assert.equal(tab.st.cookiesCalls - 4, 1, "mới một lượt đồng bộ (bị 429)");
  const stop = await tab.call({ type: "SELLER_PUBLISH_STOP" });
  assert.equal(stop.ok, true);
  assert.doesNotMatch(stop.text, /Không có lượt/);
  assert.equal(tab.st.cho90.length, 0, "timer 90 giây bị cắt");
  assert.equal(tab.st.daHuyTimer.length, 1);
  await tick(); await tick();
  assert.equal(tab.st.cookiesCalls - 4, 1, "không đồng bộ lại sau Dừng");
  const sau = JSON.parse(w.session.get(RESULT));
  assert.equal(sau.done, true);
  assert.ok(sau.at >= truoc.at);
  await until(() => !/chờ 90 giây/.test(tab.note()), "bảng nổi không kẹt ở vòng chờ");
});

test("content: đồng bộ Hub cuối lượt gặp 429 → chờ 90 giây rồi đồng bộ lại (tối đa 2 lần); 429 một lần rồi OK → đồng bộ được; 429 mãi → báo chưa đồng bộ", async () => {
  const w = newWorld({ mode: "refresh", ids: range(5, 1) });
  const tab = loadTab({ ...w, limit429: 1 });
  await prepareAndConfirm(tab);
  await until(() => /Đã đồng bộ shop7/.test(tab.note()) && tab.st.pushes === 1, "đồng bộ lại sau 429");
  assert.equal(tab.st.cookiesCalls - 4, 2);                                        // 1 lượt bị 429 + 1 lượt thử lại
  assert.equal(/Chưa đồng bộ lên Hub/.test(tab.note()), false);
  const w2 = newWorld({ mode: "refresh", ids: range(5, 1) });
  const tab2 = loadTab({ ...w2, limit429: 99 });
  await prepareAndConfirm(tab2);
  await until(() => /Chưa đồng bộ lên Hub/.test(tab2.note()), "bỏ cuộc sau 2 lần thử lại");
  assert.equal(tab2.st.cookiesCalls - 4, 3);                                      // lượt đầu + 2 lần thử lại
  assert.match(tab2.note(), /vài phút nữa bấm 'Đồng bộ SP'/);
  assert.equal(await w2.lock.status(), null);
});
