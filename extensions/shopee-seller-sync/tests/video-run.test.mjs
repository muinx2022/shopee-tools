// video-run.js — điều phối lượt "Gắn video" ở background (GĐ11b), với store / khoá / đồng hồ / hẹn giờ / chuyển trang GIẢ:
// khoá chung do background giữ suốt lượt; content chỉ được giao việc khi tab đúng + URL đúng SP đang chờ; Dừng; 3 SP lỗi liên tiếp; shop đổi; chuyển bytes theo mẩu ≤ 1 MB ghép lại đúng;
// service worker bị tắt rồi dậy (cùng store) đọc tiếp được hoặc kết thúc "bị ngắt"; tab đóng; báo cáo còn sau khi chuyển trang.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import { createLockManager, memoryStore, LOCK_TTL_MS, HEARTBEAT_MS } from "../lock.js";
import { createVideoRunner, ALARM_NAME, RUN_KEY, REPORT_KEY, TABS_KEY, NAV_DELAY_MS, STALL_MS, NAV_WATCH_MS, SYNC_WATCH_MS, WORK_WATCH_MS, WORK_CAP_MS, STOP_GRACE_MS } from "../video-run.js";

const core = globalThis.__shopeeSellerSyncCore;
const settle = async () => { for (let i = 0; i < 12; i++) await new Promise((r) => setImmediate(r)); };
const LIST = "https://banhang.shopee.vn/portal/product/list/all";

const mkEnv = ({ fileResult = null, random = () => 0, quota = Infinity, failKey = null, maxLen = {} } = {}) => {
  const clock = { t: 1_000_000 };
  const kv = new Map();
  // giống chrome.storage.session: mọi thứ qua JSON (không giữ tham chiếu đối tượng)
  const store = {
    get: async (k) => (kv.has(k) ? JSON.parse(JSON.stringify(kv.get(k))) : null),
    set: async (k, v) => {
      if (k === failKey && v !== null) throw new Error("QUOTA_BYTES exceeded");
      if (v === null) { kv.delete(k); return; }
      if (maxLen[k] && JSON.stringify(v).length > maxLen[k]) throw new Error("QUOTA_BYTES_PER_ITEM exceeded");   // giới hạn cho riêng một khoá (mô phỏng chỗ còn lại cho khoá đó)
      const copy = JSON.parse(JSON.stringify(v));
      const total = [...kv].reduce((n, [kk, vv]) => n + (kk === k ? 0 : JSON.stringify(vv).length), 0) + JSON.stringify(copy).length;   // giống chrome.storage.session: tổng dung lượng có hạn
      if (total > quota) throw new Error("QUOTA_BYTES quota exceeded");
      kv.set(k, copy);
    },
  };
  const lock = createLockManager(memoryStore(), () => clock.t);
  const navs = [];
  const timers = [];
  const appCalls = [];
  const setTimer = (fn, ms) => { const h = { fn, due: clock.t + ms, done: false }; timers.push(h); return h; };
  const clearTimer = (h) => { if (h) h.done = true; };
  const app = { file: async (shopId, itemId) => { appCalls.push([shopId, itemId]); return fileResult ? fileResult(shopId, itemId) : { ok: true, bytes: new Uint8Array(10).fill(7) }; } };
  const alarmCalls = [];                                                              // báo thức giả: nhớ ["set", tên, giờ] / ["clear", tên]
  const alarms = { set: async (name, when) => { alarmCalls.push(["set", name, when]); }, clear: async (name) => { alarmCalls.push(["clear", name]); } };
  const make = (known = null) => createVideoRunner({ store, lock, app, known, navigate: async (tabId, url) => { navs.push([tabId, url]); }, now: () => clock.t, random, setTimer, clearTimer, alarms });
  /** Chạy thời gian ảo: bắn các hẹn giờ đến hạn theo thứ tự, cho các việc bất đồng bộ chạy xong sau mỗi lần. */
  const advance = async (ms) => {
    const end = clock.t + ms;
    for (;;) {
      const next = timers.filter((h) => !h.done && h.due <= end).sort((a, b) => a.due - b.due)[0];
      if (!next) break;
      clock.t = Math.max(clock.t, next.due);
      next.done = true;
      next.fn();
      await settle();
    }
    clock.t = end;
    await settle();
  };
  return { clock, kv, store, lock, navs, timers, appCalls, make, advance, app, alarmCalls };
};

const job = (i, kind = "live", bytes = 10) => ({ productId: 1000 + i, sku: `B${i}`, kind, name: `n${i}`, itemIdGoc: 5000 + i, bytes, durationSec: 12 });
const planOf = (jobs, skipped = [{ productId: 1, sku: "S1", name: "", kind: "live", reason: "không có SKU" }]) => ({ shopId: 7, shopName: "shop7", items: jobs, skipped });
const urlOf = (j) => core.videoEditUrl(j);

/** Bắt đầu lượt cho `jobs` trên tab 1 và chờ lần chuyển trang đầu. */
const begin = async (env, jobs, tab = 1) => {
  const runner = env.make();
  const r = await runner.start({ tabId: tab, plan: planOf(jobs) });
  assert.equal(r.ok, true, r.error);
  await env.advance(400);
  return runner;
};
/** Làm một SP qua đủ các tin của content: hello → (phase saving) → result. */
const doJob = async (runner, index, jobs, { status = "attached", reason = null, tab = 1, shopChanged = false, clicked = false, confirmedHasVideo = false, save = true, noSaveResponse = false } = {}) => {
  const h = await runner.hello({ tabId: tab, url: urlOf(jobs[index]) });
  assert.equal(h.action, "work", JSON.stringify(h));
  if (save) await runner.phase({ tabId: tab, index, phase: "saving" });
  return runner.result({ tabId: tab, index, status, reason, shopChanged, clicked, confirmedHasVideo, noSaveResponse });
};

test("bắt đầu lượt: background lấy khoá chung (kind attachVideo, chủ = tab) và chuyển TAB ĐÓ sang trang sửa SP đầu (đang bán /portal/product/<id>; bản nháp /portal/product/unpublished/<id>); lượt thứ hai / việc khác bị từ chối", async () => {
  const env = mkEnv();
  const jobs = [job(1, "live"), job(2, "draft")];
  const runner = env.make();
  const r = await runner.start({ tabId: 5, plan: planOf(jobs) });
  assert.deepEqual([r.ok, r.total], [true, 2]);
  assert.deepEqual(env.navs, []);                                                    // chuyển trang sau một nhịp ngắn: tin trả lời cuối kịp về content
  await env.advance(400);
  assert.deepEqual(env.navs, [[5, "https://banhang.shopee.vn/portal/product/1001"]]);
  const st = await env.lock.status();
  assert.deepEqual([st.kind, st.owner], ["attachVideo", 5]);
  const again = await runner.start({ tabId: 6, plan: planOf([job(3)]) });
  assert.equal(again.ok, false);
  assert.match(again.error, /đang có lượt gắn video chạy/);
  const other = await env.lock.acquire({ owner: 6, kind: "sync" });                  // đồng bộ / xoá / hiển thị không chen vào được
  assert.deepEqual([other.ok, other.holder.kind], [false, "attachVideo"]);
  const s = await runner.status();
  assert.deepEqual([s.active, s.phase, s.index, s.total, s.sku, s.tabId], [true, "navigating", 0, 2, "B1", 5]);
  assert.match(s.text, /SP 1\/2 — B1 \(đang mở trang sửa\); đã gắn 0, lỗi 0, bỏ qua 1/);
});

test("content chỉ được giao việc khi background xác nhận: sai tab / URL không phải trang sửa của SP đang chờ (trang danh sách, SP khác, bản nháp ↔ đang bán lẫn) → none; đúng → work kèm job + shopId", async () => {
  const env = mkEnv();
  const jobs = [job(1, "live"), job(2, "draft")];
  const runner = await begin(env, jobs);
  const none = async (tabId, url) => assert.deepEqual(await runner.hello({ tabId, url }), { action: "none", active: true }, `${tabId} ${url}`);
  await none(1, LIST);
  await none(1, urlOf(jobs[1]));                                                       // SP kế, chưa tới lượt
  await none(1, "https://banhang.shopee.vn/portal/product/unpublished/1001");           // đúng id nhưng sai loại trang
  await none(1, "https://banhang.shopee.vn/portal/product/1002");
  await none(1, "https://evil.example/portal/product/1001");
  assert.deepEqual(await runner.hello({ tabId: 2, url: urlOf(jobs[0]) }), { action: "none" });   // tab khác không có lượt
  assert.equal((await runner.status()).phase, "navigating");                          // các lần trên không đổi trạng thái
  const w = await runner.hello({ tabId: 1, url: `${urlOf(jobs[0])}/?tab=1` });
  assert.deepEqual([w.action, w.index, w.shopId, w.job.sku, w.job.itemIdGoc, w.job.kind], ["work", 0, 7, "B1", 5001, "live"]);
  assert.equal((await runner.status()).phase, "working");
  assert.equal((await runner.hello({ tabId: 1, url: urlOf(jobs[0]) })).action, "work");   // tải lại trang giữa việc: được giao lại (bắt đầu lại SP đó)
  const fresh = createVideoRunner({ store: { get: async () => null, set: async () => {} }, lock: env.lock, app: env.app, navigate: async () => {} });
  assert.deepEqual(await fresh.hello({ tabId: 1, url: urlOf(jobs[0]) }), { action: "none" });   // không có lượt nào → không giao việc
});

test("VÒNG ĐỜI ĐỦ: 3 SP (đang bán, bản nháp, đang bán) → mỗi SP nghỉ 10–20 giây rồi mới sang trang kế → hết hàng đợi: về /portal/product/list/all → content đồng bộ Hub → báo cáo 'Đã gắn 3, lỗi 0, bỏ qua 1' → nhả khoá; báo cáo còn sau khi chuyển trang", async () => {
  const env = mkEnv({ random: () => 0.5 });
  const jobs = [job(1, "live"), job(2, "draft"), job(3, "live")];
  const runner = await begin(env, jobs);
  const r0 = await doJob(runner, 0, jobs);
  assert.deepEqual([r0.ok, r0.finished], [true, false]);
  const mid = await runner.status();
  assert.equal(mid.phase, "pausing");
  assert.equal(env.navs.length, 1);                                                   // chưa sang SP kế trong lúc nghỉ
  await env.advance(14_999);
  assert.equal(env.navs.length, 1);
  await env.advance(1 + 400);                                                         // nghỉ = 10000 + floor(0.5 × 10001) = 15000 ms
  assert.deepEqual(env.navs.at(-1), [1, "https://banhang.shopee.vn/portal/product/unpublished/1002"]);
  await doJob(runner, 1, jobs);
  await env.advance(20_400);
  assert.deepEqual(env.navs.at(-1), [1, "https://banhang.shopee.vn/portal/product/1003"]);
  const last = await doJob(runner, 2, jobs);
  assert.equal(last.finished, true);
  assert.equal((await runner.status()).phase, "returning");
  assert.equal((await env.lock.status()).kind, "attachVideo");                        // vẫn giữ khoá cho tới khi đồng bộ xong
  await env.advance(400);
  assert.deepEqual(env.navs.at(-1), [1, LIST]);                                       // hết lượt: tab về danh sách SP
  assert.equal((await runner.hello({ tabId: 1, url: urlOf(jobs[2]) })).action, "none");   // chưa tới trang danh sách thì chưa đồng bộ
  assert.deepEqual(await runner.hello({ tabId: 1, url: LIST }), { action: "sync" });
  assert.equal((await runner.status()).phase, "syncing");
  assert.deepEqual(await runner.hello({ tabId: 1, url: LIST }), { action: "sync" });   // tải lại giữa lúc đồng bộ: giao lại
  const done = await runner.synced({ tabId: 1, ok: true, text: "✓ Đã đồng bộ shop7" });
  assert.equal(done.ok, true);
  assert.equal(done.report.text.split("\n")[0], "✓ Đã gắn 3, lỗi 0, bỏ qua 1");
  assert.match(done.report.text, /✓ Đã đồng bộ shop7$/);
  assert.equal(await env.lock.status(), null);                                         // khoá nhả khi lượt kết thúc
  const after = await runner.status();                                                // báo cáo lấy từ background (còn sau khi chuyển trang)
  assert.deepEqual([after.active, after.report.attached, after.report.failed, after.report.skipped], [false, 3, 0, 1]);
  assert.deepEqual(await runner.hello({ tabId: 1, url: LIST }), { action: "none" });  // báo cáo đã giao cho chính tab đó rồi (synced trả luôn)
  assert.equal((await runner.start({ tabId: 1, plan: planOf([job(9)]) })).ok, true);   // lượt mới bắt đầu được
});

test("Dừng: đang làm SP → SP đó chạy cho xong rồi dừng, KHÔNG sang SP kế; đang mở trang / nghỉ giữa hai SP → dừng ngay; không có lượt → ok:false", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2), job(3)];
  const idle = env.make();
  assert.equal((await idle.stop()).ok, false);
  const runner = await begin(env, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });                              // working
  const s = await runner.stop();
  assert.equal(s.ok, true);
  assert.match(s.text, /SP đang làm sẽ chạy xong/);
  assert.equal((await runner.status()).stopping, true);
  assert.match((await runner.status()).text, /đang dừng/);
  const r = await runner.result({ tabId: 1, index: 0, status: "attached", clicked: true });
  assert.equal(r.finished, true);
  await env.advance(60_000);
  assert.deepEqual(env.navs.map((n) => n[1]), ["https://banhang.shopee.vn/portal/product/1001", LIST]);   // không bao giờ tới SP 2
  assert.equal((await runner.hello({ tabId: 1, url: LIST })).action, "sync");         // đã gắn 1 → vẫn đồng bộ Hub
  const fin = await runner.synced({ tabId: 1, ok: true, text: "✓ sync" });
  assert.match(fin.report.text, /Đã gắn 1, lỗi 0, bỏ qua 1; chưa làm 2 SP\nDừng: đã dừng theo yêu cầu/);

  // Dừng lúc nghỉ giữa hai SP: dừng ngay
  const env2 = mkEnv();
  const r2 = await begin(env2, jobs);
  await doJob(r2, 0, jobs);
  assert.equal((await r2.status()).phase, "pausing");
  assert.equal((await r2.stop()).ok, true);
  assert.equal((await r2.status()).active, true);                                      // đã gắn 1 → còn bước đồng bộ cuối
  await env2.advance(60_000);
  assert.equal(env2.navs.some((n) => n[1].endsWith("/1002")), false);
  assert.deepEqual(env2.navs.at(-1), [1, LIST]);

  // Dừng khi tab còn đang mở trang đầu tiên: dừng ngay, không có gì để đồng bộ → xong luôn, nhả khoá
  const env3 = mkEnv();
  const r3 = await begin(env3, jobs);
  assert.equal((await r3.stop()).ok, true);
  assert.equal(await env3.lock.status(), null);
  const st3 = await r3.status();
  assert.deepEqual([st3.active, st3.report.attached, st3.report.notDone], [false, 0, 3]);
  assert.equal((await r3.hello({ tabId: 1, url: urlOf(jobs[0]) })).action, "none", "trang sửa nạp muộn sau khi đã dừng không được giao việc");
});

test("3 SP LỖI LIÊN TIẾP thì tự dừng 'nghi giao diện Shopee đổi'; attached xoá bộ đếm; skipped không xoá và không tính", async () => {
  const env = mkEnv();
  const jobs = Array.from({ length: 6 }, (_, i) => job(i + 1));
  const runner = await begin(env, jobs);
  for (let i = 0; i < 3; i++) {
    const r = await doJob(runner, i, jobs, { status: "failed", reason: `lỗi ${i}`, save: false });
    assert.equal(r.finished, i === 2);
    if (i < 2) await env.advance(30_400);
  }
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /^✗ Đã gắn 0, lỗi 3, bỏ qua 1; chưa làm 3 SP\nDừng: 3 SP lỗi liên tiếp — nghi giao diện Shopee đổi\n• B1: lỗi 0\n• B2: lỗi 1\n• B3: lỗi 2/);
  assert.equal(await env.lock.status(), null);
  await env.advance(400);
  assert.deepEqual(env.navs.at(-1), [1, LIST]);                                       // không gắn được gì, không bấm lưu → không cần đồng bộ, về danh sách ngay
  assert.equal(env.navs.some((n) => n[1].endsWith("/1004")), false);

  // lỗi, lỗi, attached, lỗi, lỗi, attached → KHÔNG dừng (bộ đếm bị attached xoá)
  const env2 = mkEnv();
  const r2 = await begin(env2, jobs);
  const seq = ["failed", "failed", "attached", "failed", "failed", "attached"];
  for (let i = 0; i < 6; i++) {
    const r = await doJob(r2, i, jobs, { status: seq[i], reason: "x", save: false });
    assert.equal(r.finished, i === 5, `i=${i}`);
    await env2.advance(30_400);
  }
  // lỗi, lỗi, skipped, lỗi → skipped không xoá bộ đếm → dừng ở SP thứ 4
  const env3 = mkEnv();
  const r3 = await begin(env3, jobs);
  const seq3 = ["failed", "failed", "skipped", "failed"];
  for (let i = 0; i < 4; i++) {
    const r = await doJob(r3, i, jobs, { status: seq3[i], reason: "x", save: false });
    assert.equal(r.finished, i === 3, `skipped i=${i}`);
    await env3.advance(30_400);
  }
  assert.match((await r3.status()).report.text, /3 SP lỗi liên tiếp/);
});

test("shop đổi giữa lượt → dừng ngay (không sang SP kế), KHÔNG đồng bộ (dữ liệu shop khác), nhả khoá, báo cáo nêu lý do", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2), job(3)];
  const runner = await begin(env, jobs);
  await doJob(runner, 0, jobs);                                                        // đã gắn 1 (có thể đồng bộ) rồi mới đổi shop
  await env.advance(30_400);
  const r = await doJob(runner, 1, jobs, { status: "failed", reason: "shop đã đổi giữa lượt (kế hoạch 7, bây giờ 8)", shopChanged: true, save: false });
  assert.equal(r.finished, true);
  await env.advance(1000);
  assert.equal(await env.lock.status(), null);
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /Dừng: shop đã đổi giữa lượt/);
  assert.deepEqual(env.navs.at(-1), [1, LIST]);
  assert.equal((await runner.hello({ tabId: 1, url: LIST })).action, "none");         // không có bước sync
  assert.equal(env.navs.some((n) => n[1].endsWith("/1003")), false);
});

test("kết quả lạ bị bỏ qua: sai tab, sai index, trùng (đang nghỉ), status lạ; tin 'phase' / 'beat' sai tab cũng không đổi gì", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const runner = await begin(env, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  assert.deepEqual(await runner.result({ tabId: 2, index: 0, status: "attached" }), { ok: true, ignored: true });
  assert.deepEqual(await runner.result({ tabId: 1, index: 1, status: "attached" }), { ok: true, ignored: true });
  assert.equal((await runner.result({ tabId: 1, index: 0, status: "xong" })).ok, false);
  assert.equal((await runner.phase({ tabId: 2, index: 0, phase: "saving" })).ok, false);
  assert.equal((await runner.beat({ tabId: 2, index: 0 })).ok, false);
  assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, true);
  assert.equal((await runner.status()).phase, "working");
  await runner.result({ tabId: 1, index: 0, status: "attached" });
  assert.deepEqual(await runner.result({ tabId: 1, index: 0, status: "attached" }), { ok: true, ignored: true });   // tin trùng
  assert.equal((await runner.status()).attached, 1);
});

test("chuyển bytes theo mẩu ≤ 1 MB: fileInfo / fileChunk ghép lại đúng từng byte (2,5 MB → 3 mẩu); app chỉ bị gọi MỘT lần cho một SP; chỉ cho đúng tab + đúng SP đang làm", async () => {
  const total = 2 * 1024 * 1024 + 500_000;
  const src = new Uint8Array(total).map((_, i) => (i * 7 + (i >> 9)) & 255);
  const env = mkEnv({ fileResult: async () => ({ ok: true, bytes: src }) });
  const jobs = [job(1, "live", total), job(2, "live", total)];
  const runner = await begin(env, jobs);
  assert.equal((await runner.fileInfo({ tabId: 1, index: 0 })).ok, false);              // chưa tới giai đoạn làm việc (còn navigating)
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  assert.equal((await runner.fileInfo({ tabId: 2, index: 0 })).ok, false);              // sai tab
  assert.equal((await runner.fileInfo({ tabId: 1, index: 1 })).ok, false);              // sai SP
  const info = await runner.fileInfo({ tabId: 1, index: 0 });
  assert.deepEqual([info.ok, info.bytes, info.chunks], [true, total, 3]);
  const parts = [];
  for (let n = 0; n < 3; n++) {
    const c = await runner.fileChunk({ tabId: 1, index: 0, n });
    assert.equal(c.ok, true);
    const b = core.base64ToBytes(c.data);
    assert.ok(b.length <= 1024 * 1024, `mẩu ${n} ${b.length}`);
    parts.push(b);
  }
  assert.deepEqual(parts.map((p) => p.length), [1024 * 1024, 1024 * 1024, 500_000]);
  assert.equal(Buffer.compare(Buffer.from(core.assembleChunks(parts, total)), Buffer.from(src)), 0);
  assert.equal((await runner.fileChunk({ tabId: 1, index: 0, n: 3 })).ok, false);       // ngoài phạm vi
  assert.equal((await runner.fileChunk({ tabId: 1, index: 0, n: -1 })).ok, false);
  assert.equal((await runner.fileChunk({ tabId: 1, index: 0, n: 1.5 })).ok, false);
  assert.deepEqual(env.appCalls, [[7, 5001]]);                                          // một lần tải cho cả info + 3 mẩu + các lần hỏi lại
  // SP kế: tải lại file của SP đó (bộ nhớ đệm không giữ file cũ)
  await runner.result({ tabId: 1, index: 0, status: "attached" });
  await env.advance(30_400);
  await runner.hello({ tabId: 1, url: urlOf(jobs[1]) });
  await runner.fileInfo({ tabId: 1, index: 1 });
  assert.deepEqual(env.appCalls, [[7, 5001], [7, 5002]]);
});

test("file từ app lỗi / sai cỡ / app đóng → fileInfo ok:false kèm lý do (content báo lỗi SP đó); lần sau tải lại được", async () => {
  let mode = "ok";
  const env = mkEnv({ fileResult: async () => (mode === "down" ? { ok: false, reason: "Chưa mở app Shopee Upload / sai cổng" } : mode === "short" ? { ok: true, bytes: new Uint8Array(3) } : { ok: true, bytes: new Uint8Array(10) }) });
  const jobs = [job(1)];
  const runner = await begin(env, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  mode = "down";
  assert.match((await runner.fileInfo({ tabId: 1, index: 0 })).reason, /Chưa mở app Shopee Upload/);
  mode = "short";
  assert.match((await runner.fileInfo({ tabId: 1, index: 0 })).reason, /app trả 3 byte, kế hoạch 10 byte/);
  mode = "ok";
  const ok = await runner.fileInfo({ tabId: 1, index: 0 });
  assert.deepEqual([ok.ok, ok.bytes, ok.chunks], [true, 10, 1]);
});

test("SERVICE WORKER BỊ TẮT rồi dậy (runner mới, CÙNG store + khoá): đọc tiếp được — đang làm SP thì hello giao lại; đã bấm lưu (saving) thì giao 'verify' kèm product_id đã biết; đang nghỉ thì resume() sang SP kế", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2, "draft"), job(3)];
  const a = await begin(env, jobs);
  await a.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await a.phase({ tabId: 1, index: 0, phase: "saving", savedProductId: 4652 });
  env.timers.length = 0;                                                               // service worker chết: hẹn giờ mất, bộ nhớ mất
  const b = env.make();
  await b.resume();
  const v = await b.hello({ tabId: 1, url: LIST });                                    // trang đã chuyển đi sau khi bấm lưu
  assert.deepEqual([v.action, v.index, v.savedProductId, v.job.sku], ["verify", 0, 4652, "B1"]);
  const r = await b.result({ tabId: 1, index: 0, status: "attached", clicked: true });
  assert.equal(r.finished, false);
  env.timers.length = 0;                                                               // lại chết đúng lúc đang nghỉ giữa hai SP
  const c = env.make();
  await c.resume();
  await env.advance(30_400);
  assert.deepEqual(env.navs.at(-1), [1, "https://banhang.shopee.vn/portal/product/unpublished/1002"]);
  assert.equal((await c.status()).phase, "navigating");
  const w = await c.hello({ tabId: 1, url: urlOf(jobs[1]) });
  assert.equal(w.action, "work");
  assert.equal((await c.status()).attached, 1);                                        // kết quả SP đầu còn nguyên qua lần tắt
  // đang chờ trang mà service worker chết: resume() canh lại, trang không tới → SP đó lỗi (không treo im)
  env.timers.length = 0;
  const d = env.make();
  await d.resume();
  await d.result({ tabId: 1, index: 1, status: "attached" });
  await env.advance(30_400);
  env.timers.length = 0;
  const e = env.make();
  await e.resume();
  await env.advance(NAV_WATCH_MS + 1000);
  assert.equal((await e.status()).phase, "returning");                                   // SP cuối lỗi → hết hàng đợi; đã gắn 2 SP nên còn bước đồng bộ cuối
  await env.advance(SYNC_WATCH_MS + 1000);
  assert.equal((await e.status()).active, false);                                         // trang danh sách không báo → kết thúc, không treo im
});

test("lượt im quá STALL_MS (service worker chết, không tin nào từ trang) → status() / resume() / start() kết thúc RÕ RÀNG 'lượt bị ngắt', nhả khoá, không treo im (giai đoạn chờ trang; working / saving có watchdog riêng — xem test WORK_WATCH_MS)", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const a = await begin(env, jobs);
  env.timers.length = 0;
  env.clock.t += STALL_MS + 1000;
  const b = env.make();
  const st = await b.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /^✗ Đã gắn 0, lỗi 0, bỏ qua 1; chưa làm 2 SP\nDừng: lượt bị ngắt/);
  assert.equal(await env.lock.status(), null);
  assert.equal((await b.hello({ tabId: 1, url: urlOf(jobs[0]) })).action, "none");     // content cũ không được giao việc nữa
  // resume() cũng kết thúc; start() lượt mới khi lượt cũ im lâu → ngắt lượt cũ rồi bắt đầu
  const env2 = mkEnv();
  const a2 = await begin(env2, jobs);
  env2.clock.t += STALL_MS + 1;
  await env2.make().resume();
  assert.equal((await a2.status()).active, false);
  const env3 = mkEnv();
  const a3 = await begin(env3, jobs);
  env3.clock.t += STALL_MS + 1;
  env3.clock.t += 0;
  await env3.lock.heartbeat((await env3.store.get(RUN_KEY)).lockToken);
  const fresh = await env3.make().start({ tabId: 3, plan: planOf([job(9)]) });
  assert.equal(fresh.ok, true, fresh.error);
  void a3;
});

test("KHOÁ do background giữ và tự gia hạn: heartbeat đều (10 giây) thì không bao giờ hết hạn dù lượt chạy lâu gấp nhiều lần TTL; không gia hạn thì hết hạn, tab khác chen vào → hello ngắt lượt (mất khoá)", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const runner = await begin(env, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  // background heartbeat mỗi 10 giây; content chỉ gửi BEAT thưa (180 giây một lần, > LOCK_TTL_MS) — giữa hai BEAT chỉ heartbeat của background giữ khoá
  for (let i = 1; i <= 40; i++) { env.clock.t += HEARTBEAT_MS; await runner.heartbeat(); if (i % 18 === 0) assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, true, `beat ${i}`); }
  assert.ok(env.clock.t - 1_000_000 > LOCK_TTL_MS * 3);
  assert.equal((await env.lock.acquire({ owner: 9, kind: "sync" })).ok, false);          // vẫn giữ
  assert.equal((await runner.status()).active, true);

  const env2 = mkEnv();
  const r2 = await begin(env2, jobs);
  env2.clock.t += LOCK_TTL_MS + 1000;                                                    // không ai gia hạn
  const other = await env2.lock.acquire({ owner: 9, kind: "sync" });
  assert.equal(other.ok, true);                                                          // khoá đã hết hạn → tab khác lấy được
  const h = await r2.hello({ tabId: 1, url: urlOf(jobs[0]) });
  assert.deepEqual(h, { action: "none" });                                               // mất khoá → lượt ngắt, KHÔNG giao việc
  const st = await r2.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /mất khoá chung giữa các tab/);
  assert.equal((await env2.lock.status()).owner, 9);                                     // khoá của tab khác không bị runner nhả nhầm
});

test("tab đóng giữa lượt → lượt kết thúc 'tab Seller Centre đã bị đóng', nhả khoá; tab khác đóng không ảnh hưởng", async () => {
  const env = mkEnv();
  const runner = await begin(env, [job(1), job(2)]);
  await runner.tabClosed(99);
  assert.equal((await runner.status()).active, true);
  await runner.tabClosed(1);
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /Dừng: tab Seller Centre đã bị đóng giữa lượt/);
  assert.equal(await env.lock.status(), null);
  await env.advance(120_000);
  assert.equal(env.navs.length, 1);                                                        // không còn chuyển trang nào sau khi tab đóng
});

test("canh trang: tab không tới trang sửa trong 60 giây → SP đó lỗi (kèm lý do) rồi sang SP kế; về danh sách mà content không đồng bộ trong 120 giây → kết thúc kèm lời nhắc bấm Đồng bộ SP", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2), job(3)];
  const runner = await begin(env, jobs);
  await env.advance(NAV_WATCH_MS);
  let st = await runner.status();
  assert.deepEqual([st.failed, st.phase], [1, "pausing"]);
  await env.advance(30_400);
  assert.deepEqual(env.navs.at(-1), [1, "https://banhang.shopee.vn/portal/product/1002"]);
  await runner.hello({ tabId: 1, url: urlOf(jobs[1]) });                                    // lần này trang tới được: watchdog cũ không được phá
  await env.advance(NAV_WATCH_MS + 1000);
  st = await runner.status();
  assert.deepEqual([st.phase, st.index, st.failed], ["working", 1, 1]);
  await runner.result({ tabId: 1, index: 1, status: "attached", clicked: true });
  await env.advance(30_400);
  await runner.hello({ tabId: 1, url: urlOf(jobs[2]) });
  await runner.result({ tabId: 1, index: 2, status: "skipped", reason: "đã có video" });
  assert.equal((await runner.status()).phase, "returning");
  await env.advance(SYNC_WATCH_MS + 1000);
  st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /Chưa đồng bộ lên Hub \(trang danh sách không phản hồi\) — bấm Đồng bộ SP\./);
  assert.match(st.report.text, /Đã gắn 1, lỗi 1, bỏ qua 2/);
  assert.equal(await env.lock.status(), null);
});

test("kế hoạch xấu bị từ chối TRƯỚC khi lấy khoá: không SP / SP sai dạng (thiếu itemIdGoc, bytes 0, kind lạ, sku rỗng) / trùng / quá nhiều / thiếu shop", async () => {
  const env = mkEnv();
  const runner = env.make();
  const bad = [
    ["rỗng", planOf([])],
    ["thiếu itemIdGoc", planOf([{ ...job(1), itemIdGoc: undefined }])],
    ["bytes 0", planOf([{ ...job(1), bytes: 0 }])],
    ["kind lạ", planOf([{ ...job(1), kind: "hidden" }])],
    ["sku rỗng", planOf([{ ...job(1), sku: "  " }])],
    ["trùng", planOf([job(1), job(1)])],
    ["thiếu shop", { ...planOf([job(1)]), shopId: 0 }],
    ["không phải mảng", { shopId: 7, items: "x" }],
    ["quá nhiều", planOf(Array.from({ length: 5001 }, (_, i) => job(i + 1)))],
  ];
  for (const [name, plan] of bad) {
    const r = await runner.start({ tabId: 1, plan });
    assert.equal(r.ok, false, name);
    assert.equal(await env.lock.status(), null, `${name}: không được giữ khoá`);
    assert.equal(env.kv.has(RUN_KEY), false, name);
  }
  assert.equal((await runner.start({ tabId: "x", plan: planOf([job(1)]) })).ok, false);
  const held = await env.lock.acquire({ owner: 4, kind: "delete" });                       // đang xoá thì không bắt đầu được, kèm ai đang giữ
  assert.equal(held.ok, true);
  const r = await runner.start({ tabId: 1, plan: planOf([job(1)]) });
  assert.deepEqual([r.ok, r.holder.kind], [false, "delete"]);
  assert.equal(env.kv.has(RUN_KEY), false);
});

test("danh sách chép: 'errors' / 'skipped' dựng được cả khi đang chạy lẫn từ báo cáo cuối (SKU<TAB>lý do); báo cáo giao cho tab đã chạy ĐÚNG MỘT lần qua hello", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2), job(3)];
  const runner = await begin(env, jobs);
  await doJob(runner, 0, jobs, { status: "failed", reason: "không thấy nút", save: false });
  const live = await runner.labels({ which: "errors" });
  assert.deepEqual([live.ok, live.lines], [true, ["B1\tkhông thấy nút"]]);
  assert.deepEqual((await runner.labels({ which: "skipped" })).lines, ["S1\tkhông có SKU"]);
  await env.advance(30_400);
  await doJob(runner, 1, jobs, { status: "failed", reason: "b", save: false });
  await env.advance(30_400);
  await doJob(runner, 2, jobs, { status: "failed", reason: "c", save: false });
  assert.equal((await runner.status()).active, false);
  assert.deepEqual((await runner.labels({ which: "errors" })).lines, ["B1\tkhông thấy nút", "B2\tb", "B3\tc"]);
  const first = await runner.hello({ tabId: 1, url: LIST });
  assert.equal(first.action, "none");
  assert.match(first.report.text, /Đã gắn 0, lỗi 3, bỏ qua 1/);
  assert.deepEqual(await runner.hello({ tabId: 1, url: LIST }), { action: "none" });         // lần hai: không giao lại
  assert.equal((await runner.hello({ tabId: 2, url: LIST })).report, undefined);               // tab khác không nhận báo cáo
  assert.equal((await runner.status()).report.errorCount, 3);                                  // nhưng popup luôn lấy được
  assert.equal(env.kv.has("seller-sync-video-skipped"), false);                                // danh sách bỏ qua dài không nằm lại ở trạng thái lượt
  assert.equal(env.kv.has(REPORT_KEY), true);
});

// ══ Việc 1 (nghiệm thu / phản biện GĐ11b): trang chết ở working / saving không được làm treo lượt ═══════════════════════════════════════

test("PHẢN BIỆN: start → hello trả 'work' → content CHẾT, chỉ còn heartbeat của background chạy hàng giờ ảo → lượt tự gỡ (SP lỗi 'trang không phản hồi', rồi 3 lỗi liên tiếp dừng), nhả khoá — heartbeat chỉ gia hạn khoá, không làm mới mốc hoạt động", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2), job(3), job(4)];
  const runner = await begin(env, jobs);
  assert.equal((await runner.hello({ tabId: 1, url: urlOf(jobs[0]) })).action, "work");
  for (let i = 0; i < 25; i++) { await env.advance(HEARTBEAT_MS); await runner.heartbeat(); }       // ~250 giây: chưa quá WORK_WATCH_MS
  let run = await env.store.get(RUN_KEY);
  assert.deepEqual([run.phase, run.index, run.results.length], ["working", 0, 0]);
  assert.equal((await env.lock.status()).kind, "attachVideo");                                         // khoá vẫn được gia hạn đều
  for (let i = 0; i < 700; i++) { await env.advance(HEARTBEAT_MS); await runner.heartbeat(); }       // tổng ~2 giờ ảo
  run = await env.store.get(RUN_KEY);
  assert.equal(run.phase, "done", "lượt phải tự kết thúc, không treo ở working");
  assert.equal(await env.lock.status(), null, "khoá phải được nhả");
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /^✗ Đã gắn 0, lỗi 3, bỏ qua 1; chưa làm 1 SP\nDừng: 3 SP lỗi liên tiếp — nghi giao diện Shopee đổi\n• B1: trang không phản hồi/);
  assert.equal(env.navs.some((n) => n[1].endsWith("/1004")), false);
  assert.deepEqual(env.navs.at(-1), [1, LIST]);
});

test("working: HELLO từ ĐÚNG tab nhưng URL không phải SP đang làm (danh sách / đăng nhập / SP khác / trang lỗi) → SP đó lỗi 'trang bị chuyển đi giữa chừng' rồi đi tiếp; tab khác không ảnh hưởng; tải lại đúng trang đó vẫn được giao lại; saving thì vẫn 'verify'", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2), job(3)];
  const runner = await begin(env, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  assert.deepEqual(await runner.hello({ tabId: 2, url: LIST }), { action: "none" });                       // tab khác: không động tới lượt
  assert.equal((await runner.status()).phase, "working");
  assert.equal((await runner.hello({ tabId: 1, url: `${urlOf(jobs[0])}?x=1` })).action, "work");           // tải lại đúng trang: giao lại
  assert.deepEqual(await runner.hello({ tabId: 1, url: LIST }), { action: "none", active: true });
  const st = await runner.status();
  assert.deepEqual([st.failed, st.phase, st.index], [1, "pausing", 0]);
  assert.match((await runner.labels({ which: "errors" })).lines[0], /^B1\ttrang bị chuyển đi giữa chừng \(đang ở \/portal\/product\/list\/all\)$/);
  assert.deepEqual(await runner.result({ tabId: 1, index: 0, status: "attached" }), { ok: true, ignored: true });   // tin muộn của content cũ bị bỏ qua
  await env.advance(30_400);
  assert.deepEqual(env.navs.at(-1), [1, urlOf(jobs[1])]);                                                  // đi tiếp sang SP kế
  await runner.hello({ tabId: 1, url: urlOf(jobs[1]) });
  assert.deepEqual(await runner.hello({ tabId: 1, url: urlOf(jobs[2]) }), { action: "none", active: true });   // SP khác (không phải SP đang làm)
  assert.equal((await runner.status()).failed, 2);
  // saving: URL nào cũng 'verify' (lưu xong Shopee tự chuyển trang)
  await env.advance(30_400);
  await runner.hello({ tabId: 1, url: urlOf(jobs[2]) });
  await runner.phase({ tabId: 1, index: 2, phase: "saving", savedProductId: 4652 });
  const v = await runner.hello({ tabId: 1, url: LIST });
  assert.deepEqual([v.action, v.index, v.savedProductId], ["verify", 2, 4652]);
  assert.equal((await runner.status()).phase, "saving");
});

test("WORK_WATCH_MS: BEAT / PHASE từ trang làm mới mốc hoạt động (trang còn sống không bị coi là chết dù chạy lâu); im quá 5 phút sau tin cuối thì SP lỗi; heartbeat background không cứu được", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const runner = await begin(env, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  for (let i = 0; i < 3; i++) {                                                                            // 300 giây (= WORK_WATCH_MS, dưới trần 12 phút) nhưng trang vẫn BEAT đều
    await env.advance(100_000);
    assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, true);
  }
  assert.deepEqual([(await runner.status()).phase, (await runner.status()).failed], ["working", 0]);
  await runner.phase({ tabId: 1, index: 0, phase: "saving" });                                             // PHASE cũng tính là hoạt động
  await env.advance(WORK_WATCH_MS - 1000);
  for (let i = 0; i < 29; i++) await runner.heartbeat();                                                   // heartbeat dày đặc cũng không đổi gì
  assert.deepEqual([(await runner.status()).phase, (await runner.status()).failed], ["saving", 0]);
  await env.advance(2000);
  const st = await runner.status();
  assert.deepEqual([st.failed, st.phase], [1, "pausing"]);
  assert.match((await runner.labels({ which: "errors" })).lines[0], /^B1\ttrang không phản hồi \(không có tin từ trang quá 5 phút\)$/);
  assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, false);                                    // SP đó đã bị ghi lỗi: BEAT trả ok:false để content dừng bước
  assert.equal((await runner.phase({ tabId: 1, index: 0, phase: "saving" })).ok, false);
});

test("Dừng ở working + trang chết: SP đang làm lẽ ra chạy xong, nhưng watchdog kích thì LƯỢT KẾT THÚC (không sang SP kế, không treo), nhả khoá", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2), job(3)];
  const runner = await begin(env, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  assert.equal((await runner.stop()).ok, true);
  assert.equal((await runner.status()).stopping, true);
  for (let i = 0; i < 40; i++) { await env.advance(HEARTBEAT_MS); await runner.heartbeat(); }              // 400 giây, chỉ heartbeat
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /Dừng: đã dừng theo yêu cầu/);
  assert.match(st.report.text, /B1: đã bấm Dừng nhưng SP đang làm chưa xong sau 3 phút/);                       // Dừng quá 3 phút chưa xong → kết thúc (sớm hơn canh im 5 phút)
  assert.equal(await env.lock.status(), null);
  assert.equal(env.navs.some((n) => n[1].endsWith("/1002")), false);
});

test("service worker tắt rồi dậy khi trang đang working đã im quá 5 phút: status() / resume() ghi SP lỗi 'trang không phản hồi' rồi đi tiếp (không phải 'bị ngắt'); im 3–5 phút vẫn chờ (BEAT thưa không bị giết nhầm)", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const a = await begin(env, jobs);
  await a.hello({ tabId: 1, url: urlOf(jobs[0]) });
  env.timers.length = 0;                                                                                   // service worker chết: mất hẹn giờ
  env.clock.t += STALL_MS + 5000;                                                                          // > 3 phút nhưng < 5 phút
  const b = env.make();
  let st = await b.status();
  assert.deepEqual([st.active, st.phase, st.failed], [true, "working", 0]);
  env.clock.t += WORK_WATCH_MS;
  st = await env.make().status();
  assert.deepEqual([st.active, st.phase, st.failed], [true, "pausing", 1]);
  assert.match((await b.labels({ which: "errors" })).lines[0], /trang không phản hồi/);
  // resume() cũng vậy
  const env2 = mkEnv();
  const a2 = await begin(env2, jobs);
  await a2.hello({ tabId: 1, url: urlOf(jobs[0]) });
  env2.timers.length = 0;
  env2.clock.t += WORK_WATCH_MS + 1000;
  await env2.make().resume();
  assert.deepEqual([(await a2.status()).phase, (await a2.status()).failed], ["pausing", 1]);
  // resume() khi chưa quá hạn thì canh lại phần còn lại (không mất canh)
  const env3 = mkEnv();
  const a3 = await begin(env3, jobs);
  await a3.hello({ tabId: 1, url: urlOf(jobs[0]) });
  env3.timers.length = 0;
  env3.clock.t += 100_000;
  await env3.make().resume();
  await env3.advance(WORK_WATCH_MS - 100_000 + 1000);                                                      // đúng phần còn lại (200 giây) + 1 giây
  assert.equal((await a3.status()).failed, 1);
});

test("'chưa xác minh' (bản nháp đã bấm Hiển thị, chưa kiểm được video) KHÔNG phải lỗi và trung tính với đếm 3 lỗi liên tiếp (không cộng, không xoá); chỉ dừng khi có 3 lỗi THẬT liên tiếp; báo cáo có dòng đếm riêng + danh sách để chép; SP đang bán gửi 'unverified' thì bị coi là lỗi", async () => {
  const jobsD = Array.from({ length: 8 }, (_, i) => job(i + 1, "draft"));
  const env = mkEnv();
  const runner = await begin(env, jobsD);
  for (let i = 0; i < 5; i++) {                                                                              // 5 bản nháp liên tiếp chưa xác minh: lượt vẫn chạy tiếp
    const r = await doJob(runner, i, jobsD, { status: "unverified", reason: "đã bấm Hiển thị, chưa xác minh được video", clicked: true });
    assert.equal(r.finished, false, `i=${i}`);
    await env.advance(30_400);
  }
  const st = await runner.status();
  assert.deepEqual([st.active, st.failed, st.unverified], [true, 0, 5]);                                      // KHÔNG được ghi là lỗi
  assert.match(st.text, /lỗi 0, bỏ qua 1, chưa xác minh 5/);
  assert.equal((await doJob(runner, 5, jobsD, { status: "failed", reason: "x", save: false })).finished, false);
  await env.advance(30_400);
  assert.equal((await doJob(runner, 6, jobsD, { status: "unverified", reason: "y", clicked: true })).finished, false);   // xen giữa không xoá bộ đếm lỗi
  await env.advance(30_400);
  assert.equal((await doJob(runner, 7, jobsD, { status: "failed", reason: "z", save: false })).finished, true);          // SP cuối: hết hàng đợi (chỉ 2 lỗi thật)
  const fin = await runner.status();
  assert.equal(fin.active, true);                                                                            // đã bấm Hiển thị → còn bước đồng bộ cuối
  assert.equal((await runner.hello({ tabId: 1, url: LIST })).action, "sync");
  const done = await runner.synced({ tabId: 1, ok: true, text: "✓ sync" });
  const lines = done.report.text.split("\n");
  assert.equal(lines[0], "✗ Đã gắn 0, lỗi 2, bỏ qua 1, chưa xác minh 6");
  assert.ok(lines.some((l) => l.startsWith("Chưa xác minh 6 SP")), done.report.text);
  assert.equal(done.report.unverified, 6);
  assert.equal(Array.isArray(done.report.unverifiedItems), true);
  assert.equal(done.report.unverifiedItems.length, 6);
  assert.equal((await runner.labels({ which: "unverified" })).lines.length, 6);
  assert.deepEqual((await runner.labels({ which: "unverified" })).lines.slice(0, 1), ["B1\tđã bấm Hiển thị, chưa xác minh được video"]);
  assert.equal((await runner.labels({ which: "errors" })).lines.length, 2);                                   // danh sách lỗi KHÔNG lẫn SP chưa xác minh
  assert.equal((await runner.status()).report.unverified, 6);

  // lỗi, lỗi, (chưa xác minh), lỗi → dừng ở lỗi thật thứ 3, dù xen chưa xác minh
  const env2 = mkEnv();
  const jobs2 = Array.from({ length: 8 }, (_, i) => job(i + 1, "draft"));
  const r2 = await begin(env2, jobs2);
  const seq = ["failed", "failed", "unverified", "failed"];
  for (let i = 0; i < seq.length; i++) {
    const r = await doJob(r2, i, jobs2, { status: seq[i], reason: "r", save: false });
    assert.equal(r.finished, i === 3, `i=${i}`);
    await env2.advance(30_400);
  }
  assert.match((await r2.status()).report.text, /Dừng: 3 SP lỗi liên tiếp/);

  // SP đang bán gửi 'unverified' (không hợp lệ): KHÔNG miễn — ghi là lỗi và tính vào đếm
  const env3 = mkEnv();
  const jobs3 = Array.from({ length: 5 }, (_, i) => job(i + 1, "live"));
  const r3 = await begin(env3, jobs3);
  for (let i = 0; i < 3; i++) {
    const r = await doJob(r3, i, jobs3, { status: "unverified", reason: "r", save: false });
    assert.equal(r.finished, i === 2, `live i=${i}`);
    await env3.advance(30_400);
  }
  assert.match((await r3.status()).report.text, /lỗi 3/);
});

test("BEAT / PHASE trả ok:false khi lượt đã kết thúc / tab đóng / mất khoá / sai SP / chưa giao việc — để content dừng bước ngay (không gán file, không bấm lưu); ok:true chỉ khi đang working / saving đúng SP", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const runner = await begin(env, jobs);
  assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, false);                                   // còn navigating: chưa giao việc
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, true);
  assert.equal((await runner.beat({ tabId: 1, index: 1 })).ok, false);                                   // sai SP
  assert.equal((await runner.beat({ tabId: 3, index: 0 })).ok, false);                                   // sai tab
  await runner.tabClosed(1);
  assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, false);                                   // lượt đã kết thúc
  assert.equal((await runner.phase({ tabId: 1, index: 0, phase: "saving" })).ok, false);                 // và onPhase('saving') cũng ok:false → content KHÔNG bấm lưu
  // mất khoá: BEAT ngắt lượt, trả ok:false
  const env2 = mkEnv();
  const r2 = await begin(env2, jobs);
  await r2.hello({ tabId: 1, url: urlOf(jobs[0]) });
  env2.clock.t += LOCK_TTL_MS + 1000;
  assert.equal((await env2.lock.acquire({ owner: 9, kind: "sync" })).ok, true);
  assert.equal((await r2.beat({ tabId: 1, index: 0 })).ok, false);
  assert.equal((await r2.phase({ tabId: 1, index: 0, phase: "saving" })).ok, false);
  assert.equal((await r2.status()).active, false);
});

// ══ Canh đồng bộ cuối lượt tính từ lần hoạt động cuối ══════════════════════════════════════════════════════════════════════════════════

test("đồng bộ cuối lượt: BEAT { sync:true } làm mới mốc → canh syncing tính từ LẦN HOẠT ĐỘNG CUỐI (đồng bộ vài phút không bị cắt ở 120 giây); content chết (chỉ còn heartbeat background) thì im SYNC_WATCH_MS là bị gỡ, nhả khoá", async () => {
  const env = mkEnv();
  const jobs = [job(1)];
  const runner = await begin(env, jobs);
  await doJob(runner, 0, jobs, { clicked: true });                                                         // attached → returning (chờ đồng bộ)
  await env.advance(400);
  assert.equal((await runner.beat({ tabId: 1, sync: true })).ok, true);                                    // returning cũng nhận BEAT sync
  assert.deepEqual(await runner.hello({ tabId: 1, url: LIST }), { action: "sync" });
  assert.equal((await runner.status()).phase, "syncing");
  for (let i = 0; i < 9; i++) {                                                                            // 900 giây (gấp 7 lần SYNC_WATCH_MS) nhưng content vẫn BEAT đều
    await env.advance(100_000);
    assert.equal((await runner.beat({ tabId: 1, sync: true })).ok, true, `beat ${i}`);
  }
  assert.deepEqual([(await runner.status()).active, (await runner.status()).phase], [true, "syncing"]);
  assert.equal((await env.lock.status()).kind, "attachVideo");
  assert.equal((await runner.beat({ tabId: 2, sync: true })).ok, false);                                   // sai tab
  // content chết: chỉ heartbeat của background (không làm mới mốc) → sau SYNC_WATCH_MS im là kết thúc
  for (let i = 0; i < 14; i++) { await env.advance(HEARTBEAT_MS); await runner.heartbeat(); }              // 140 giây
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /Chưa đồng bộ lên Hub \(trang danh sách không phản hồi\)/);
  assert.equal(await env.lock.status(), null);
  assert.equal((await runner.beat({ tabId: 1, sync: true })).ok, false);                                   // lượt đã xong
});

test("BEAT { sync:true } chỉ nhận khi lượt đang returning / syncing đúng tab; đang working / pausing / navigating hoặc không có lượt → ok:false", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const idle = env.make();
  assert.equal((await idle.beat({ tabId: 1, sync: true })).ok, false);
  const runner = await begin(env, jobs);
  assert.equal((await runner.beat({ tabId: 1, sync: true })).ok, false);                                   // navigating
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  assert.equal((await runner.beat({ tabId: 1, sync: true })).ok, false);                                   // working
  await runner.result({ tabId: 1, index: 0, status: "attached", clicked: true });
  assert.equal((await runner.beat({ tabId: 1, sync: true })).ok, false);                                   // pausing
});

// ══ Vòng 2: trần cứng mỗi SP, Dừng quá 3 phút, quota storage.session ═══════════════════════════════════════════════════════════════════

test("TRẦN CỨNG mỗi SP (12 phút kể từ lúc vào working): trang vẫn BEAT đều (bước kẹt ở một await) mà quá trần thì SP lỗi 'quá thời gian một SP' (tính vào đếm lỗi), BEAT sau đó trả ok:false để bước tự thoát, lượt đi tiếp", async () => {
  assert.equal(WORK_CAP_MS, 12 * 60_000);
  const env = mkEnv();
  const jobs = [job(1), job(2), job(3), job(4)];
  const runner = await begin(env, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  for (let i = 0; i < 70; i++) {                                                                           // 700 giây < 12 phút: BEAT đều → không bị gỡ (trước đây BEAT đều là sống mãi)
    await env.advance(HEARTBEAT_MS);
    assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, true, `beat ${i}`);
  }
  assert.deepEqual([(await runner.status()).phase, (await runner.status()).failed], ["working", 0]);
  let ok = true;
  for (let i = 0; i < 4 && ok; i++) { await env.advance(HEARTBEAT_MS); ok = (await runner.beat({ tabId: 1, index: 0 })).ok; }   // vượt 12 phút (720 giây)
  assert.equal(ok, false, "BEAT phải trả ok:false khi SP hết trần");
  const st = await runner.status();
  assert.deepEqual([st.failed, st.phase, st.index], [1, "pausing", 0]);
  const errs = (await runner.labels({ which: "errors" })).lines;
  assert.match(errs[0], /^B1\tquá thời gian một SP \(12 phút kể từ lúc bắt đầu làm\)$/);
  assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, false);                                    // tiếp tục ok:false
  assert.deepEqual(await runner.result({ tabId: 1, index: 0, status: "attached" }), { ok: true, ignored: true });   // kết quả muộn của bước cũ bị bỏ qua
  await env.advance(30_400);
  assert.deepEqual(env.navs.at(-1), [1, urlOf(jobs[1])]);                                                  // đi tiếp SP kế
  // trần tính LẠI cho SP kế (từ lúc nó vào working); 3 SP liên tiếp chạm trần → tự dừng
  for (const idx of [1, 2]) {
    await runner.hello({ tabId: 1, url: urlOf(jobs[idx]) });
    for (let i = 0; i < 74; i++) { await env.advance(HEARTBEAT_MS); await runner.beat({ tabId: 1, index: idx }); }
    await env.advance(30_400);
  }
  const fin = await runner.status();
  assert.equal(fin.active, false);
  assert.match(fin.report.text, /Dừng: 3 SP lỗi liên tiếp/);
  assert.equal(await env.lock.status(), null);
});

test("TRẦN CỨNG + đã bấm Dừng: SP chạm trần thì lượt KẾT THÚC (không sang SP kế)", async () => {
  const jobs = [job(1), job(2)];
  // Dừng NGAY trước trần (710 giây): STOP_GRACE (3 phút) chưa hết, trần 720 giây chạm trước
  const env2 = mkEnv();
  const r2 = await begin(env2, jobs);
  await r2.hello({ tabId: 1, url: urlOf(jobs[0]) });
  for (let i = 0; i < 71; i++) { await env2.advance(HEARTBEAT_MS); await r2.beat({ tabId: 1, index: 0 }); }   // 710 giây
  await r2.stop();
  await env2.advance(HEARTBEAT_MS);
  assert.equal((await r2.beat({ tabId: 1, index: 0 })).ok, false);                                         // chạm trần (720 giây)
  const st = await r2.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /Dừng: đã dừng theo yêu cầu/);
  assert.match(st.report.text, /B1: quá thời gian một SP/);
  assert.equal(env2.navs.some((n) => n[1].endsWith("/1002")), false);
  assert.equal(await env2.lock.status(), null);
});

test("đã bấm Dừng mà SP đang làm chưa xong sau 3 phút (trang vẫn BEAT): BEAT trả ok:false và lượt kết thúc, nhả khoá; SP xong trong 3 phút thì chạy xong bình thường", async () => {
  assert.equal(STOP_GRACE_MS, 3 * 60_000);
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const runner = await begin(env, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await runner.stop();
  for (let i = 0; i < 17; i++) { await env.advance(HEARTBEAT_MS); assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, true, `beat ${i}`); }   // 170 giây < 3 phút
  assert.equal((await runner.status()).active, true);
  let ok = true;
  for (let i = 0; i < 3 && ok; i++) { await env.advance(HEARTBEAT_MS); ok = (await runner.beat({ tabId: 1, index: 0 })).ok; }   // qua 180 giây
  assert.equal(ok, false);
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /Dừng: đã dừng theo yêu cầu/);
  assert.match(st.report.text, /B1: đã bấm Dừng nhưng SP đang làm chưa xong sau 3 phút/);
  assert.equal(await env.lock.status(), null);
  assert.equal(env.navs.some((n) => n[1].endsWith("/1002")), false);
  // Dừng rồi SP xong trong 3 phút: xong bình thường, lượt kết thúc không lỗi
  const env2 = mkEnv();
  const r2 = await begin(env2, jobs);
  await r2.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await r2.stop();
  await env2.advance(120_000);
  assert.equal((await r2.beat({ tabId: 1, index: 0 })).ok, true);
  const res = await r2.result({ tabId: 1, index: 0, status: "attached", clicked: true });
  assert.equal(res.finished, true);
  assert.equal((await r2.status()).failed ?? 0, 0);
});

test("storage.session hết dung lượng lúc kết thúc: SKIPPED_KEY được XOÁ TRƯỚC khi ghi báo cáo (báo cáo đầy đủ vẫn vừa); luôn lưu pha done và NHẢ KHOÁ", async () => {
  const skippedPlan = Array.from({ length: 400 }, (_, i) => ({ productId: 90000 + i, sku: `SKIP-${i}`, name: `SP bỏ qua ${i}`, kind: "live", reason: "đã có video" }));
  const jobs = [job(1)];
  const run = async (quota) => {
    const env = mkEnv({ quota });
    const runner = env.make();
    assert.equal((await runner.start({ tabId: 1, plan: { shopId: 7, shopName: "s", items: jobs, skipped: skippedPlan } })).ok, true);
    await env.advance(400);
    return { env, runner };
  };
  // đo: tổng dung lượng khi có SKIPPED_KEY, và khi đã xoá
  const probe = await run(Infinity);
  const sizeOf = (kv) => [...kv].reduce((n, [, v]) => n + JSON.stringify(v).length, 0);
  const withSkipped = sizeOf(probe.env.kv);
  const skippedSize = JSON.stringify(probe.env.kv.get("seller-sync-video-skipped")).length;
  assert.ok(skippedSize > 20_000, String(skippedSize));
  // quota vừa đủ cho "đã xoá SKIPPED + báo cáo đầy đủ" nhưng KHÔNG đủ nếu ghi báo cáo khi SKIPPED còn nguyên
  const { env, runner } = await run(withSkipped + 15_000);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await runner.result({ tabId: 1, index: 0, status: "failed", reason: "x" });
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.equal(st.report.truncated, false, "báo cáo phải đầy đủ (không phải bản rút gọn) vì SKIPPED đã được xoá trước");
  assert.equal(st.report.skipped, 400);
  assert.equal((await runner.labels({ which: "skipped" })).lines.length, 400);
  assert.equal(env.kv.has("seller-sync-video-skipped"), false);
  assert.equal(await env.lock.status(), null);
});

test("storage.session không ghi nổi báo cáo đầy đủ: ghi bản RÚT GỌN ('đã cắt'), vẫn lưu pha done, nhả khoá; không ghi nổi báo cáo nào thì vẫn không giữ khoá / không còn 'active'", async () => {
  const skippedPlan = Array.from({ length: 1500 }, (_, i) => ({ productId: 90000 + i, sku: `SKIP-${i}`, name: `n${i}`, kind: "live", reason: "đã có video" }));
  const jobs = [job(1), job(2)];
  // đo: kích thước trạng thái lượt và báo cáo ĐẦY ĐỦ khi không có hạn mức
  const probe = mkEnv();
  const p = probe.make();
  assert.equal((await p.start({ tabId: 1, plan: { shopId: 7, shopName: "s", items: jobs, skipped: skippedPlan } })).ok, true);
  await probe.advance(400);
  await p.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await p.stop();
  await p.result({ tabId: 1, index: 0, status: "failed", reason: "x" });
  const runSize = JSON.stringify(probe.kv.get(RUN_KEY)).length;
  const fullSize = JSON.stringify(probe.kv.get(REPORT_KEY)).length;
  assert.ok(fullSize > 20_000, String(fullSize));
  // chỗ còn lại cho báo cáo chỉ bằng MỘT NỬA báo cáo đầy đủ → bản đầy đủ không vừa, bản rút gọn phải vừa
  void runSize;
  const env = mkEnv({ maxLen: { [REPORT_KEY]: Math.floor(fullSize / 2) } });
  const runner = env.make();
  assert.equal((await runner.start({ tabId: 1, plan: { shopId: 7, shopName: "s", items: jobs, skipped: skippedPlan } })).ok, true);
  await env.advance(400);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await runner.stop();                                                                                     // dừng giữa lượt → kết thúc với báo cáo
  await runner.result({ tabId: 1, index: 0, status: "failed", reason: "x" });
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.equal(await env.lock.status(), null);
  assert.equal((await env.store.get(RUN_KEY))?.phase ?? "done", "done");
  assert.equal(st.report.truncated, true, "báo cáo phải là bản rút gọn (đã cắt)");
  assert.match(st.report.text, /Đã gắn 0, lỗi 1, bỏ qua 1500/);
  assert.match(st.report.text, /đã (bị )?cắt/);
  assert.ok(JSON.stringify(env.kv.get(REPORT_KEY)).length < fullSize);

  // báo cáo không ghi nổi dù rút gọn: lượt vẫn kết thúc, KHÔNG giữ khoá, không treo 'active'
  const env2 = mkEnv({ failKey: REPORT_KEY });
  const r2 = env2.make();
  assert.equal((await r2.start({ tabId: 1, plan: { shopId: 7, shopName: "s", items: jobs, skipped: skippedPlan } })).ok, true);
  await env2.advance(400);
  await r2.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await r2.tabClosed(1);                                                                                   // interrupt() → complete()
  assert.equal(await env2.lock.status(), null);
  const st2 = await r2.status();
  assert.equal(st2.active, false);
  assert.equal((await env2.store.get(RUN_KEY))?.phase ?? "done", "done");
  assert.equal((await env2.make().start({ tabId: 1, plan: { shopId: 7, shopName: "s", items: jobs, skipped: [] } })).ok, true);   // và lượt mới bắt đầu được
});

test("storage.session không lưu nổi trạng thái lượt (pha done) lúc kết thúc: xoá trạng thái lượt (không còn 'active'), vẫn nhả khoá", async () => {
  const jobs = [job(1)];
  // dựng lượt bằng store bình thường, rồi bật lỗi ghi RUN_KEY chỉ cho lần kết thúc (pha done)
  const okEnv = mkEnv();
  const runner = await begin(okEnv, jobs);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  const realSet = okEnv.store.set;
  okEnv.store.set = async (k, v) => { if (k === RUN_KEY && v?.phase === "done") throw new Error("QUOTA_BYTES exceeded"); return realSet(k, v); };
  await runner.tabClosed(1);
  assert.equal(await okEnv.lock.status(), null);
  assert.equal(okEnv.kv.has(RUN_KEY), false, "trạng thái lượt phải bị xoá khi không lưu nổi pha done");
  assert.equal((await runner.status()).active, false);
});

test("trần 12 phút tính từ lúc SP VÀO working (HELLO nhận việc), không phải từ lúc bắt đầu chuyển trang", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const runner = await begin(env, jobs);
  await env.advance(50_000);                                                                               // trang sửa nạp chậm 50 giây (< NAV_WATCH_MS)
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  for (let i = 0; i < 71; i++) { await env.advance(HEARTBEAT_MS); assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, true, `beat ${i}`); }   // 710 giây kể từ working (760 giây kể từ lúc chuyển trang)
  assert.equal((await runner.status()).phase, "working");
  await env.advance(HEARTBEAT_MS * 2);
  assert.equal((await runner.beat({ tabId: 1, index: 0 })).ok, false);                                     // 730 giây kể từ working: hết trần
});

test("SP báo 'attached' → id được nhớ theo shop (known.add); 'failed' / 'skipped' thì không", async () => {
  const env = mkEnv();
  const added = [];
  const jobs = [job(1), job(2), job(3)];
  const runner = env.make({ add: async (shopId, ids) => { added.push([shopId, ids]); } });
  assert.equal((await runner.start({ tabId: 1, plan: planOf(jobs) })).ok, true);
  await env.advance(400);
  await doJob(runner, 0, jobs, { status: "attached" });
  await env.advance(30_400);
  await doJob(runner, 1, jobs, { status: "failed", reason: "x" });
  await env.advance(30_400);
  await doJob(runner, 2, jobs, { status: "skipped", reason: "y" });
  assert.deepEqual(added, [[7, [1001]]]);
});

// ── nghỉ ngẫu nhiên 10–20 giây giữa hai SP ──
test("nghỉ giữa hai SP ngẫu nhiên trong [10000, 20000] ms sau 'attached' / 'failed' / 'unverified'; SP 'skipped' không nghỉ (0)", async () => {
  const pauseOf = async (random, kind, status, reason = null) => {
    const env = mkEnv({ random });
    const jobs = [job(1, kind), job(2, kind)];
    const runner = await begin(env, jobs);
    const t0 = env.clock.t;
    await doJob(runner, 0, jobs, { status, reason });
    const run = env.kv.get(RUN_KEY);
    return { phase: run.phase, delay: run.nextAt - t0, env };
  };
  for (const [kind, status, reason] of [["live", "attached"], ["live", "failed", "x"], ["draft", "unverified", "y"]]) {
    for (const [rnd, want] of [[() => 0, 10_000], [() => 0.5, 15_000], [() => 0.999999999, 20_000]]) {
      const p = await pauseOf(rnd, kind, status, reason);
      assert.equal(p.phase, "pausing", status);
      assert.equal(p.delay, want, `${status} ${want}`);
      assert.ok(p.delay >= core.VIDEO.pauseMinMs && p.delay <= core.VIDEO.pauseMaxMs);
    }
  }
  assert.deepEqual([core.VIDEO.pauseMinMs, core.VIDEO.pauseMaxMs], [10_000, 20_000]);
  const sk = await pauseOf(() => 0.5, "live", "skipped", "đã có video");
  assert.equal(sk.delay, 0);
});

test("đang nghỉ: dòng tiến độ bắt đầu 'Đang tạm nghỉ giữa các SP (còn N giây) — SP kế: k/tổng', đếm lùi, và biến mất khi SP kế bắt đầu", async () => {
  const env = mkEnv({ random: () => 0 });
  const jobs = [job(1), job(2), job(3)];
  const runner = await begin(env, jobs);
  await doJob(runner, 0, jobs);
  let st = await runner.status();
  assert.equal(st.phase, "pausing");
  assert.ok(st.text.startsWith("Đang tạm nghỉ giữa các SP (còn 10 giây) — SP kế: 2/3"), st.text);
  assert.match(st.text, /đã gắn 1, lỗi 0/);
  await env.advance(4_000);
  st = await runner.status();
  assert.ok(st.text.startsWith("Đang tạm nghỉ giữa các SP (còn 6 giây) — SP kế: 2/3"), st.text);
  await env.advance(6_400);
  st = await runner.status();
  assert.equal(st.phase, "navigating");
  assert.equal(st.text.includes("Đang tạm nghỉ"), false, st.text);
});

test("báo thức dự phòng: vào nghỉ thì đặt chrome.alarms ở max(giờ sang SP kế, +30 giây); tới giờ (hoặc dừng) thì xoá; báo thức lỗi không làm hỏng lượt", async () => {
  const env = mkEnv({ random: () => 0 });
  const jobs = [job(1), job(2)];
  const runner = await begin(env, jobs);
  const t0 = env.clock.t;
  await doJob(runner, 0, jobs);
  const sets = env.alarmCalls.filter((c) => c[0] === "set");
  assert.deepEqual(sets.at(-1), ["set", ALARM_NAME, t0 + 30_000]);                       // nghỉ 10 giây nhưng báo thức không sớm hơn 30 giây
  await env.advance(20_400);                                                              // timer (đường chính) chạy trước → sang SP kế, báo thức bị xoá
  assert.deepEqual(env.navs.at(-1), [1, urlOf(jobs[1])]);
  assert.deepEqual(env.alarmCalls.at(-1), ["clear", ALARM_NAME]);
  // alarms.set ném lỗi → vẫn nghỉ + sang SP kế bình thường
  const env2 = mkEnv({ random: () => 0 });
  const mk = createVideoRunner({ store: env2.store, lock: env2.lock, app: env2.app, navigate: async (tabId, url) => { env2.navs.push([tabId, url]); }, now: () => env2.clock.t, random: () => 0,
    setTimer: (fn, ms) => { const h = { fn, due: env2.clock.t + ms, done: false }; env2.timers.push(h); return h; }, clearTimer: (h) => { if (h) h.done = true; },
    alarms: { set: async () => { throw new Error("boom"); }, clear: () => { throw new Error("boom2"); } } });
  await mk.start({ tabId: 1, plan: planOf(jobs) });
  await env2.advance(400);
  await doJob(mk, 0, jobs);
  await env2.advance(20_400);
  assert.deepEqual(env2.navs.at(-1), [1, urlOf(jobs[1])]);
});

test("service worker bị tắt LÚC ĐANG NGHỈ (mất timer): runner mới resume() hẹn lại đúng phần còn lại rồi sang SP kế; nghỉ dài nhất (20 giây) không bị coi là 'lượt im' (ngưỡng 3 phút)", async () => {
  const env = mkEnv({ random: () => 0.999999999 });                                      // nghỉ 20 000 ms
  const jobs = [job(1), job(2)];
  const runner = await begin(env, jobs);
  await doJob(runner, 0, jobs);
  await env.advance(12_000);
  env.timers.length = 0;                                                                  // service worker chết: mọi hẹn giờ mất
  const woke = env.make();                                                                // dậy lại (do báo thức / tin nhắn) — cùng store + khoá
  const navsBefore = env.navs.length;
  await woke.resume();
  assert.equal((await woke.status()).phase, "pausing");                                   // chưa tới giờ: vẫn nghỉ
  await env.advance(7_999);
  assert.equal(env.navs.length, navsBefore);
  await env.advance(1 + 400);                                                             // còn lại 20000 − 12000 = 8000 ms
  assert.deepEqual(env.navs.at(-1), [1, urlOf(jobs[1])]);
  // dậy trễ HƠN giờ sang SP kế (báo thức tới muộn vài giây): sang SP kế ngay
  const env2 = mkEnv({ random: () => 0.999999999 });
  const r2 = await begin(env2, jobs);
  await doJob(r2, 0, jobs);
  env2.timers.length = 0;
  env2.clock.t += 35_000;
  const late = env2.make();
  assert.equal((await late.status()).active, true);                                       // 35 giây không có tin từ trang: KHÔNG bị ngắt (STALL_MS)
  assert.equal((await late.status()).phase, "pausing");
  await late.resume();
  await env2.advance(400);
  assert.deepEqual(env2.navs.at(-1), [1, urlOf(jobs[1])]);
  assert.ok(STALL_MS >= 3 * core.VIDEO.pauseMaxMs);
});

// ───────────────────────── Tự chạy tiếp các đợt (autoContinue) ─────────────────────────
const SYNC_OK = { ok: true, text: "✓ sync" };
/** Bắt đầu lượt TỰ CHẠY (user tick ô) với `jobs`; remaining = số SP chưa kiểm mà kế hoạch báo. */
const beginChain = async (env, jobs, { remaining = 5, autoContinue = true, tab = 1, random } = {}) => {
  const runner = env.make();
  const r = await runner.start({ tabId: tab, plan: { ...planOf(jobs), remaining }, autoContinue });
  assert.equal(r.ok, true, r.error);
  await env.advance(400);
  return runner;
};
/** Làm hết các SP của đợt hiện tại (trạng thái cho từng SP), về danh sách, đồng bộ Hub. Trả kết quả của synced(). */
const finishBatch = async (env, runner, jobs, statuses = null) => {
  for (let i = 0; i < jobs.length; i++) {
    const st = statuses?.[i] ?? "attached";
    await doJob(runner, i, jobs, { status: st, reason: st === "failed" ? `lỗi ${i}` : null, save: st === "attached" });
    if (i < jobs.length - 1) await env.advance(20_400);
  }
  await env.advance(400);
  const h = await runner.hello({ tabId: 1, url: LIST });
  if (h.action !== "sync") return { skippedSync: true, hello: h };
  return runner.synced({ tabId: 1, ...SYNC_OK });
};
const planNext = (jobs, { remaining = 0, skipped = [], shopId = 7 } = {}) => ({ shopId, shopName: "shop7", items: jobs, skipped, remaining });

test("CHUỖI: đợt xong + remaining > 0 → nghỉ 60–120 giây ('Đang tạm nghỉ trước đợt kế (còn N giây) — đợt 2'), giữ khoá, đặt báo thức; hết nghỉ → planning; content báo kế hoạch → đợt 2 chạy KHÔNG cần xác nhận; hết (remaining 0) → báo cáo TỔNG 'Đợt 1–2'", async () => {
  const env = mkEnv({ random: () => 0.5 });
  const b1 = [job(1), job(2)];
  const runner = await beginChain(env, b1, { remaining: 3 });
  const done1 = await finishBatch(env, runner, b1);
  assert.deepEqual([done1.ok, done1.report, done1.continuing], [true, null, true]);       // chưa có báo cáo cuối: lượt còn tiếp
  const st = await runner.status();
  assert.deepEqual([st.active, st.phase], [true, "batchPause"]);
  assert.match(st.text, /^Đang tạm nghỉ trước đợt kế \(còn 90 giây\) — đợt 2; đã gắn 2, lỗi 0, bỏ qua 1/);   // 60000 + floor(0.5 × 60001) = 90000 ms
  assert.equal((await env.lock.status()).kind, "attachVideo");                           // vẫn giữ khoá giữa hai đợt
  assert.ok(env.alarmCalls.some((c) => c[0] === "set" && c[1] === ALARM_NAME));           // báo thức dự phòng đánh thức service worker
  await env.advance(30_000);
  assert.match((await runner.status()).text, /còn 60 giây\) — đợt 2/);                   // đếm lùi
  await env.advance(59_999);
  assert.equal((await runner.status()).phase, "batchPause");
  await env.advance(1);
  const pl = await runner.status();
  assert.equal(pl.phase, "planning");
  assert.deepEqual([pl.chain.batch, pl.chain.shopId, pl.chain.excludeIds.sort()], [1, 7, ["live:1001", "live:1002"]]);
  assert.match(pl.text, /Đang đọc SP và lập kế hoạch đợt 2/);
  const b2 = [job(3), job(4)];
  const nb = await runner.nextBatch({ tabId: 1, plan: planNext(b2, { remaining: 0 }) });
  assert.deepEqual([nb.ok, nb.total, nb.batch], [true, 2, 2]);
  await env.advance(400);
  assert.deepEqual(env.navs.at(-1), [1, urlOf(b2[0])]);                                  // sang SP đầu của đợt 2 ngay, không có panel xác nhận
  assert.match((await runner.status()).text, /^Gắn video \(đợt 2\): SP 1\/2 — B3/);
  const done2 = await finishBatch(env, runner, b2);
  assert.equal(done2.ok, true);
  const lines = done2.report.text.split("\n");
  assert.equal(lines[0], "✓ Đợt 1–2: đã gắn 4, lỗi 0, bỏ qua 1");                          // tổng cộng dồn
  assert.match(done2.report.text, /Đã chạy hết: không còn SP nào chưa kiểm\./);
  assert.equal(await env.lock.status(), null);
});

test("CHUỖI: ô KHÔNG tick (autoContinue false / thiếu) → chỉ MỘT đợt như trước dù remaining > 0: synced → báo cáo + nhả khoá, không nghỉ, không planning", async () => {
  for (const autoContinue of [false, undefined]) {
    const env = mkEnv();
    const jobs = [job(1)];
    const runner = env.make();
    assert.equal((await runner.start({ tabId: 1, plan: { ...planOf(jobs), remaining: 9 }, ...(autoContinue === undefined ? {} : { autoContinue }) })).ok, true);
    await env.advance(400);
    const done = await finishBatch(env, runner, jobs);
    assert.equal(done.report.text.split("\n")[0], "✓ Đã gắn 1, lỗi 0, bỏ qua 1");
    assert.equal((await runner.status()).active, false);
    assert.equal(await env.lock.status(), null);
    assert.equal((await runner.nextBatch({ tabId: 1, plan: planNext([job(2)]) })).ok, false);   // không có chuỗi → bỏ qua
    assert.equal((await runner.status()).chain, undefined);
  }
});

test("CHUỖI dừng khi kế hoạch đợt kế KHÔNG còn SP: kết thúc bình thường (không ✗), báo cáo tổng + lý do, nhả khoá; đợt kế vẫn gộp danh sách bỏ qua", async () => {
  const env = mkEnv({ random: () => 0 });
  const b1 = [job(1)];
  const runner = await beginChain(env, b1, { remaining: 2 });
  await finishBatch(env, runner, b1);
  await env.advance(60_000);
  assert.equal((await runner.status()).phase, "planning");
  const end = await runner.nextBatch({ tabId: 1, plan: planNext([], { remaining: 0, skipped: [{ productId: 77, sku: "S77", name: "", kind: "live", reason: "đã có video" }] }) });
  assert.deepEqual([end.ok, end.ended], [true, true]);
  const rep = (await runner.status()).report;
  assert.equal(rep.text.split("\n")[0], "✓ Đã gắn 1, lỗi 0, bỏ qua 2");                   // 1 SP bỏ qua của đợt 1 + 1 của kế hoạch cuối (một đợt thực tế → không có tiền tố 'Đợt')
  assert.match(rep.text, /Đã chạy hết: lần lập kế hoạch cuối không còn SP nào cần gắn video\./);
  assert.doesNotMatch(rep.text, /Dừng:/);
  assert.equal(await env.lock.status(), null);
});

test("CHUỖI dừng khi đợt gắn 0 mà có SP lỗi (toàn bộ lỗi): không chạy tiếp dù còn remaining — cả khi không cần đồng bộ (không gắn được gì) lẫn khi đã có SP clicked", async () => {
  const env = mkEnv();
  const b1 = [job(1), job(2)];
  const runner = await beginChain(env, b1, { remaining: 50 });
  const r = await finishBatch(env, runner, b1, ["failed", "failed"]);
  assert.equal(r.skippedSync, true);                                                     // gắn 0, chưa bấm lưu: không cần đồng bộ → lượt đóng ngay
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /^✗ Đã gắn 0, lỗi 2, bỏ qua 1/);
  assert.match(st.report.text, /Dừng: đợt 1 không gắn được SP nào và có 2 SP lỗi — dừng, không chạy tiếp các đợt sau/);
  assert.equal(await env.lock.status(), null);
  await env.advance(300_000);
  assert.equal(env.navs.filter((n) => n[1] === LIST).length >= 1, true);
  assert.equal((await runner.status()).active, false);                                   // không có đợt 2 nào
  // đợt đầu có attached thì KHÔNG phải 'toàn bộ lỗi' → vẫn chạy tiếp
  const env2 = mkEnv();
  const runner2 = await beginChain(env2, b1, { remaining: 50 });
  const r2 = await finishBatch(env2, runner2, b1, ["attached", "failed"]);
  assert.equal(r2.continuing, true);
  assert.equal((await runner2.status()).phase, "batchPause");
});

test("CHUỖI: SP đã làm ở đợt trước (lỗi / bỏ qua / chưa xác minh / gắn được) nằm trong excludeIds của lần lập kế hoạch kế — SP lỗi vĩnh viễn không bị lập lại; cộng dồn qua nhiều đợt; bấm tay lượt mới không có danh sách này", async () => {
  const env = mkEnv({ random: () => 0 });
  const b1 = [job(1), job(2), job(3, "draft")];
  const runner = await beginChain(env, b1, { remaining: 9 });
  // SP 1 lỗi, SP 2 attached, SP 3 (bản nháp) chưa xác minh
  await doJob(runner, 0, b1, { status: "failed", reason: "hỏng", save: false });
  await env.advance(20_400);
  await doJob(runner, 1, b1);
  await env.advance(20_400);
  await doJob(runner, 2, b1, { status: "unverified", reason: "chưa kiểm được" });
  await env.advance(400);
  await runner.hello({ tabId: 1, url: LIST });
  assert.equal((await runner.synced({ tabId: 1, ...SYNC_OK })).continuing, true);
  await env.advance(60_000);
  const p1 = await runner.status();
  assert.deepEqual(p1.chain.excludeIds.sort(), ["draft:1003", "live:1001", "live:1002"]);
  const b2 = [job(4), job(5)];
  await runner.nextBatch({ tabId: 1, plan: planNext(b2, { remaining: 4 }) });
  await env.advance(400);
  await finishBatch(env, runner, b2, ["failed", "attached"]);
  await env.advance(60_000);
  const p2 = await runner.status();
  assert.deepEqual([p2.phase, p2.chain.batch], ["planning", 2]);
  assert.deepEqual(p2.chain.excludeIds.sort(), ["draft:1003", "live:1001", "live:1002", "live:1004", "live:1005"]);   // cộng dồn đợt 1 + đợt 2
  assert.deepEqual((await runner.labels({ which: "errors" })).lines.sort(), ["B1\thỏng", "B4\tlỗi 0"]);           // 'Chép lỗi' = lỗi của MỌI đợt
  // lượt tay mới (không chuỗi) không mang danh sách loại trừ
  await runner.stop();
  const fresh = await beginChain(env, [job(1)], { remaining: 1, autoContinue: false });
  assert.equal((await fresh.status()).chain, null);
});

test("CHUỖI trần 30 đợt: đủ VIDEO.maxBatches đợt thì dừng dù còn remaining; báo cáo 'Đợt 1–30' + lý do trần; không đợt 31", async () => {
  assert.equal(core.VIDEO.maxBatches, 30);
  const env = mkEnv({ random: () => 0 });
  let jobs = [job(1)];
  const runner = await beginChain(env, jobs, { remaining: 1 });
  let last;
  for (let b = 1; b <= 30; b++) {
    last = await finishBatch(env, runner, jobs);
    if (b === 30) break;
    assert.equal(last.continuing, true, `đợt ${b}`);
    await env.advance(60_000);
    assert.equal((await runner.status()).phase, "planning", `đợt ${b}`);
    jobs = [job(b + 1)];
    assert.equal((await runner.nextBatch({ tabId: 1, plan: planNext(jobs, { remaining: 1 }) })).ok, true);
    await env.advance(400);
  }
  assert.equal(last.report.text.split("\n")[0], "✗ Đợt 1–30: đã gắn 30, lỗi 0, bỏ qua 1");
  assert.match(last.report.text, /Dừng: đã chạy 30 đợt \(trần 30 đợt\)/);
  assert.equal((await runner.status()).active, false);
  assert.equal(await env.lock.status(), null);
});

test("CHUỖI: Dừng lúc NGHỈ giữa hai đợt → dừng ngay (không planning, không đợt kế), báo cáo tổng + 'đã dừng theo yêu cầu', nhả khoá, hẹn giờ / báo thức bị xoá; nextBatch muộn bị bỏ qua", async () => {
  const env = mkEnv({ random: () => 0 });
  const b1 = [job(1)];
  const runner = await beginChain(env, b1, { remaining: 4 });
  await finishBatch(env, runner, b1);
  assert.equal((await runner.status()).phase, "batchPause");
  env.alarmCalls.length = 0;
  const s = await runner.stop();
  assert.deepEqual([s.ok, s.text], [true, "Đã dừng."]);
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /✗ Đã gắn 1, lỗi 0, bỏ qua 1\nDừng: đã dừng theo yêu cầu/);
  assert.equal(await env.lock.status(), null);
  assert.ok(env.alarmCalls.some((c) => c[0] === "clear"));
  const navsBefore = env.navs.length;
  await env.advance(300_000);
  assert.equal(env.navs.length, navsBefore);                                             // hết giờ nghỉ cũng không làm gì
  assert.deepEqual(await runner.nextBatch({ tabId: 1, plan: planNext([job(2)]) }), { ok: false, ignored: true });
  assert.equal((await runner.beat({ tabId: 1, chain: true })).ok, false);
});

test("CHUỖI: Dừng lúc đang LẬP KẾ HOẠCH đợt kế → dừng ngay; BEAT {chain} sau đó trả ok:false (content huỷ việc đọc); kế hoạch báo muộn bị bỏ qua", async () => {
  const env = mkEnv({ random: () => 0 });
  const b1 = [job(1)];
  const runner = await beginChain(env, b1, { remaining: 4 });
  await finishBatch(env, runner, b1);
  await env.advance(60_000);
  assert.equal((await runner.status()).phase, "planning");
  assert.equal((await runner.beat({ tabId: 1, chain: true })).ok, true);                 // đang lập kế hoạch: BEAT ok
  assert.equal((await runner.beat({ tabId: 2, chain: true })).ok, false);                // tab khác
  assert.equal((await runner.stop()).ok, true);
  assert.equal((await runner.beat({ tabId: 1, chain: true })).ok, false);
  assert.deepEqual(await runner.nextBatch({ tabId: 1, plan: planNext([job(2)]) }), { ok: false, ignored: true });
  const rep = (await runner.status()).report;
  assert.match(rep.text, /Dừng: đã dừng theo yêu cầu/);
  assert.equal(await env.lock.status(), null);
});

test("CHUỖI: bấm Dừng lúc đợt vừa xong đang đồng bộ Hub (returning / syncing) → đồng bộ nốt rồi KHÔNG chạy đợt kế; Dừng giữa đợt (đang làm SP) cũng không bao giờ chạy tiếp", async () => {
  const env = mkEnv();
  const b1 = [job(1)];
  const runner = await beginChain(env, b1, { remaining: 4 });
  await doJob(runner, 0, b1);
  assert.equal((await runner.status()).phase, "returning");
  const s = await runner.stop();
  assert.match(s.text, /xong sẽ không chạy đợt kế/);
  await env.advance(400);
  await runner.hello({ tabId: 1, url: LIST });
  const done = await runner.synced({ tabId: 1, ...SYNC_OK });
  assert.equal(done.continuing, undefined);
  assert.match(done.report.text, /Dừng: đã dừng theo yêu cầu/);
  // Dừng khi đang làm SP của đợt 1 (nhiều SP)
  const env2 = mkEnv();
  const jobs = [job(1), job(2)];
  const r2 = await beginChain(env2, jobs, { remaining: 4 });
  await r2.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await r2.stop();
  await r2.result({ tabId: 1, index: 0, status: "attached", clicked: true });
  await env2.advance(400);
  await r2.hello({ tabId: 1, url: LIST });
  const fin = await r2.synced({ tabId: 1, ...SYNC_OK });
  assert.equal(fin.continuing, undefined);
  assert.equal((await r2.status()).active, false);
});

test("CHUỖI dừng khi đợt kết thúc bất thường (3 SP lỗi liên tiếp / shop đổi / mất khoá / tab đóng): không nghỉ, không đợt kế, báo cáo tổng + lý do", async () => {
  // shop đổi giữa đợt
  const env = mkEnv();
  const jobs = [job(1), job(2)];
  const runner = await beginChain(env, jobs, { remaining: 4 });
  await doJob(runner, 0, jobs, { status: "failed", reason: "shop đổi", shopChanged: true });
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /Dừng: shop đã đổi giữa lượt/);
  // 3 lỗi liên tiếp
  const env2 = mkEnv();
  const js = [job(1), job(2), job(3), job(4)];
  const r2 = await beginChain(env2, js, { remaining: 4 });
  for (let i = 0; i < 3; i++) { await doJob(r2, i, js, { status: "failed", reason: "x", save: false }); await env2.advance(20_400); }
  assert.equal((await r2.status()).active, false);
  assert.match((await r2.status()).report.text, /3 SP lỗi liên tiếp/);
  // tab đóng giữa lượt khi đang nghỉ giữa hai đợt
  const env3 = mkEnv({ random: () => 0 });
  const r3 = await beginChain(env3, [job(1)], { remaining: 3 });
  await finishBatch(env3, r3, [job(1)]);
  await r3.tabClosed(1);
  const s3 = await r3.status();
  assert.equal(s3.active, false);
  assert.match(s3.report.text, /tab Seller Centre đã bị đóng/);
  assert.equal(await env3.lock.status(), null);
});

test("CHUỖI: kế hoạch đợt kế lỗi (app không trả lời / 429 hết lượt…) → dừng kèm lý do; shop trong tab khác shop của chuỗi → dừng, không gắn gì; kế hoạch sai dạng → dừng", async () => {
  const mk = async () => {
    const env = mkEnv({ random: () => 0 });
    const runner = await beginChain(env, [job(1)], { remaining: 3 });
    await finishBatch(env, runner, [job(1)]);
    await env.advance(60_000);
    assert.equal((await runner.status()).phase, "planning");
    return { env, runner };
  };
  const a = await mk();
  assert.equal((await a.runner.nextBatch({ tabId: 1, error: "Chưa mở app Shopee Upload / sai cổng" })).ended, true);
  assert.match((await a.runner.status()).report.text, /Dừng: không lập được kế hoạch đợt 2: Chưa mở app Shopee Upload \/ sai cổng/);
  assert.equal(await a.env.lock.status(), null);
  const b = await mk();
  await b.runner.nextBatch({ tabId: 1, plan: planNext([job(2)], { shopId: 8 }) });
  const rb = (await b.runner.status()).report.text;
  assert.match(rb, /Dừng: shop trong tab \(shop_id 8\) khác shop của lượt \(shop_id 7\)/);
  assert.equal(b.env.navs.some((n) => n[1] === urlOf(job(2))), false);                    // không động vào SP của shop khác
  const c = await mk();
  await c.runner.nextBatch({ tabId: 1, plan: { shopId: 7, items: [{ productId: 1 }], skipped: [] } });
  assert.match((await c.runner.status()).report.text, /Dừng: kế hoạch đợt 2: kế hoạch có SP sai dạng/);
  const d = await mk();
  assert.deepEqual(await d.runner.nextBatch({ tabId: 9, plan: planNext([job(2)]) }), { ok: false, ignored: true });   // tab khác: bỏ qua
  assert.equal((await d.runner.status()).phase, "planning");
});

test("CHUỖI sống sót khi SERVICE WORKER TẮT lúc nghỉ giữa hai đợt (mất timer): runner mới resume() hẹn lại đúng phần còn lại → planning; tắt lúc planning thì vẫn nhận kế hoạch; báo cáo cộng dồn còn nguyên", async () => {
  const env = mkEnv({ random: () => 0.999999999 });                                       // nghỉ 120 000 ms
  const b1 = [job(1)];
  const runner = await beginChain(env, b1, { remaining: 3 });
  await finishBatch(env, runner, b1);
  await env.advance(50_000);
  env.timers.length = 0;                                                                   // service worker chết: mọi hẹn giờ mất
  const woke = env.make();
  await woke.resume();
  const mid = await woke.status();
  assert.equal(mid.phase, "batchPause");
  assert.match(mid.text, /Đang tạm nghỉ trước đợt kế \(còn 70 giây\) — đợt 2/);
  await env.advance(69_999);
  assert.equal((await woke.status()).phase, "batchPause");
  await env.advance(1);
  assert.equal((await woke.status()).phase, "planning");
  env.timers.length = 0;                                                                   // chết lần nữa giữa lúc content đang lập kế hoạch
  const woke2 = env.make();
  await woke2.resume();
  assert.equal((await woke2.status()).phase, "planning");
  assert.equal((await woke2.beat({ tabId: 1, chain: true })).ok, true);
  const b2 = [job(2)];
  assert.equal((await woke2.nextBatch({ tabId: 1, plan: planNext(b2, { remaining: 0 }) })).ok, true);
  await env.advance(400);
  const done = await finishBatch(env, woke2, b2);
  assert.equal(done.report.text.split("\n")[0], "✓ Đợt 1–2: đã gắn 2, lỗi 0, bỏ qua 1");
  // dậy trễ hơn giờ hết nghỉ (báo thức tới muộn): sang planning ngay
  const env2 = mkEnv({ random: () => 0 });
  const r2 = await beginChain(env2, b1, { remaining: 3 });
  await finishBatch(env2, r2, b1);
  env2.timers.length = 0;
  env2.clock.t += 100_000;
  const late = env2.make();
  assert.equal((await late.status()).phase, "batchPause");
  await late.resume();
  await env2.advance(10);
  assert.equal((await late.status()).phase, "planning");
});

test("CHUỖI: trang danh sách chết giữa hai đợt (không BEAT {chain} quá 3 phút) → 'chuỗi tự chạy bị ngắt', nhả khoá; BEAT đều thì sống qua cả nghỉ lẫn lập kế hoạch dài", async () => {
  const env = mkEnv({ random: () => 0.999999999 });
  const runner = await beginChain(env, [job(1)], { remaining: 3 });
  await finishBatch(env, runner, [job(1)]);
  // BEAT 10 giây một lần suốt 120 giây nghỉ + 5 phút lập kế hoạch: không bị ngắt, khoá vẫn của lượt
  for (let t = 0; t < 120 + 300; t += 10) { await env.advance(10_000); assert.equal((await runner.beat({ tabId: 1, chain: true })).ok, true, `t=${t}`); }
  assert.equal((await runner.status()).phase, "planning");
  assert.equal((await env.lock.status()).kind, "attachVideo");
  // ngừng BEAT: quá 3 phút → ngắt
  await env.advance(STALL_MS + 5000);
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.match(st.report.text, /bị ngắt/);
  assert.equal(await env.lock.status(), null);
});

test("CHUỖI: BEAT {chain:true} chỉ nhận khi đang batchPause / planning đúng tab; ngoài ra ok:false", async () => {
  const env = mkEnv({ random: () => 0 });
  const runner = await beginChain(env, [job(1)], { remaining: 3 });
  assert.equal((await runner.beat({ tabId: 1, chain: true })).ok, false);                // đang navigating
  await finishBatch(env, runner, [job(1)]);
  assert.equal((await runner.beat({ tabId: 1, chain: true })).ok, true);                 // batchPause
  assert.equal((await runner.beat({ tabId: 2, chain: true })).ok, false);
  assert.equal((await env.make().beat({ tabId: 1, chain: true })).ok, true);              // runner khác (service worker mới) cùng store: vẫn nhận
});

test("skipSync:true (worker phụ gắn video đa tiến trình) → gắn xong kết thúc ngay, KHÔNG qua pha returning/syncing quét trùng bản nháp + vi phạm", async () => {
  const env = mkEnv();
  const jobs = [job(1)];
  const runner = env.make();
  assert.equal((await runner.start({ tabId: 1, plan: planOf(jobs), autoContinue: true, includeIds: ["live:1001"], skipSync: true })).ok, true);
  await env.advance(400);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await runner.result({ tabId: 1, index: 0, status: "attached", clicked: true });
  const st = await runner.status();
  assert.equal(st.active, false, `worker phụ có skipSync phải kết thúc ngay thay vì vào pha ${st.phase}`);
  assert.equal(st.report.attached, 1);
  assert.equal(await env.lock.status(), null);
});

test("tải video truyền kèm job.productId sang app.file(shopId, itemIdGoc, productId) để hai SP cùng shop dùng chung itemIdGoc có MD5 riêng", async () => {
  const env = mkEnv();
  const fullCalls = [];
  const runner = createVideoRunner({
    store: env.store,
    lock: env.lock,
    app: {
      file: async (shopId, itemId, productId) => {
        fullCalls.push([shopId, itemId, productId]);
        return { ok: true, bytes: new Uint8Array(10).fill(9) };
      },
    },
    navigate: async (tabId, url) => { env.navs.push([tabId, url]); },
    now: () => env.clock.t,
    random: () => 0,
    setTimer: (fn, ms) => { const h = { fn, due: env.clock.t + ms, done: false }; env.timers.push(h); return h; },
    clearTimer: (h) => { if (h) h.done = true; },
  });
  const jobs = [
    { productId: 1001, sku: "N0038-AAAAA", kind: "live", name: "SP 1", itemIdGoc: 5001, bytes: 10, durationSec: 12 },
    { productId: 1002, sku: "N0038-BBBBB", kind: "live", name: "SP 2", itemIdGoc: 5001, bytes: 10, durationSec: 12 },
  ];
  assert.equal((await runner.start({ tabId: 1, plan: planOf(jobs) })).ok, true);
  await env.advance(400);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  assert.equal((await runner.fileInfo({ tabId: 1, index: 0 })).ok, true);
  await runner.result({ tabId: 1, index: 0, status: "attached" });
  await env.advance(20_400);
  await runner.hello({ tabId: 1, url: urlOf(jobs[1]) });
  assert.equal((await runner.fileInfo({ tabId: 1, index: 1 })).ok, true);
  assert.deepEqual(fullCalls, [
    [7, 5001, 1001],
    [7, 5001, 1002],
  ]);
});

test("shrinkReport mức 2 vẫn giữ stopReason và interrupted khi chrome.storage.session chật", async () => {
  const skippedPlan = Array.from({ length: 100 }, (_, i) => ({ productId: 90000 + i, sku: `SKIP-${i}`, name: `n${i}`, kind: "live", reason: "đã có video" }));
  const jobs = [job(1), job(2)];
  const env = mkEnv({ maxLen: { [REPORT_KEY]: 700 } });
  const runner = env.make();
  assert.equal((await runner.start({ tabId: 1, plan: { shopId: 7, shopName: "s", items: jobs, skipped: skippedPlan } })).ok, true);
  await env.advance(400);
  await runner.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await runner.stop();
  await runner.result({ tabId: 1, index: 0, status: "failed", reason: "x" });
  const st = await runner.status();
  assert.equal(st.active, false);
  assert.equal(st.report.truncated, true);
  assert.equal(st.report.stopReason, "đã dừng theo yêu cầu");
  assert.equal(st.report.interrupted, null);

  const env2 = mkEnv({ maxLen: { [REPORT_KEY]: 700 } });
  const r2 = env2.make();
  assert.equal((await r2.start({ tabId: 1, plan: { shopId: 7, shopName: "s", items: jobs, skipped: skippedPlan } })).ok, true);
  await env2.advance(400);
  await r2.hello({ tabId: 1, url: urlOf(jobs[0]) });
  await r2.tabClosed(1);
  const st2 = await r2.status();
  assert.equal(st2.active, false);
  assert.equal(st2.report.truncated, true);
  assert.match(st2.report.interrupted ?? "", /tab Seller Centre đã bị đóng/);
});

test("video-run: skipped 'đã có video' cho SP live chỉ ghi vào known khi confirmedHasVideo=true; thiếu cờ, lý do khác và bản nháp không ghi", async () => {
  const added = [];
  const known = { get: async () => new Set(), add: async (shopId, ids) => { added.push([shopId, ids]); } };
  const env = mkEnv();
  const runner = env.make(known);
  const jobs = [job(1, "live"), job(2, "live"), job(3, "live"), job(4, "draft")];
  assert.equal((await runner.start({ tabId: 1, plan: planOf(jobs) })).ok, true);
  await env.advance(400);

  await doJob(runner, 0, jobs, { status: "skipped", reason: "đã có video", confirmedHasVideo: true, save: false });
  await env.advance(400);
  await doJob(runner, 1, jobs, { status: "skipped", reason: "đã có video", confirmedHasVideo: false, save: false });
  await env.advance(400);
  await doJob(runner, 2, jobs, { status: "skipped", reason: "SKU trên Shopee (KHAC) khác kế hoạch (B3) — bỏ SP này", confirmedHasVideo: true, save: false });
  await env.advance(400);
  await doJob(runner, 3, jobs, { status: "skipped", reason: "đã có video", confirmedHasVideo: true, save: false });

  assert.deepEqual(added, [[7, [1001]]]);
});

// ───────────────────────── Đa tab song song (multiTab: true) ─────────────────────────

test("multiTab: 3 tab chạy song song cô lập status({ tabId }) / hello / labels / report; chặn xen kẽ với lượt đơn; tab rảnh nhận active:false", async () => {
  const env = mkEnv({ random: () => 0 });
  const runner = env.make();
  const j1 = [job(11), job(12)];
  const j2 = [job(21)];
  const j3 = [job(31)];

  assert.equal((await runner.start({ tabId: 101, plan: planOf(j1), multiTab: true, skipSync: true })).ok, true);
  assert.equal((await runner.start({ tabId: 102, plan: planOf(j2), multiTab: true, skipSync: true })).ok, true);
  assert.equal((await runner.start({ tabId: 103, plan: planOf(j3), multiTab: true, skipSync: true })).ok, true);

  // Cùng tab đang active không được start đè; lượt đơn (multiTab: false) cũng bị từ chối khi có tab multiTab đang chạy
  assert.equal((await runner.start({ tabId: 102, plan: planOf([job(99)]), multiTab: true })).ok, false);
  assert.equal((await runner.start({ tabId: 104, plan: planOf([job(99)]), multiTab: false })).ok, false);
  // Khoá chia sẻ vẫn chặn đồng bộ / xoá
  assert.equal((await env.lock.acquire({ owner: 104, kind: "sync" })).ok, false);

  await env.advance(400);
  assert.deepEqual((await env.store.get(TABS_KEY)).sort((a, b) => a - b), [101, 102, 103]);

  // Tab 104 chưa chạy hỏi status({ tabId: 104 }) → active: false, report: null
  assert.deepEqual(await runner.status({ tabId: 104 }), { active: false, report: null });
  assert.equal((await runner.status({ tabId: 101 })).sku, "B11");
  assert.equal((await runner.status({ tabId: 102 })).sku, "B21");
  assert.equal((await runner.status({ tabId: 103 })).sku, "B31");

  // Tab 102 hoàn thành trước (1 SP gắn xong), Tab 103 lỗi 1 SP → báo cáo từng tab không ghi đè nhau
  await doJob(runner, 0, j2, { tab: 102, status: "attached" });
  await doJob(runner, 0, j3, { tab: 103, status: "failed", reason: "lỗi tab 103", save: false });

  const s102 = await runner.status({ tabId: 102 });
  const s103 = await runner.status({ tabId: 103 });
  const s101 = await runner.status({ tabId: 101 });
  assert.deepEqual([s102.active, s102.report.attached, s102.report.failed], [false, 1, 0]);
  assert.deepEqual([s103.active, s103.report.attached, s103.report.failed], [false, 0, 1]);
  assert.equal(s101.active, true);
  assert.deepEqual((await runner.labels({ which: "errors", tabId: 103 })).lines, ["B31\tlỗi tab 103"]);
  assert.deepEqual((await runner.labels({ which: "errors", tabId: 102 })).lines, []);

  // Tab 101 chạy nốt 2 SP
  await doJob(runner, 0, j1, { tab: 101, status: "attached" });
  await env.advance(10_400);
  await doJob(runner, 1, j1, { tab: 101, status: "attached" });

  assert.equal((await runner.status({ tabId: 101 })).report.attached, 2);
  assert.equal((await runner.status({ tabId: 102 })).report.attached, 1);
  assert.equal((await runner.status({ tabId: 103 })).report.failed, 1);
  assert.equal(await env.lock.status(), null);
  assert.equal(await env.store.get(TABS_KEY), null);
});

test("multiTab: fileInfo / fileChunk giữa hai tab song song KHÔNG xoá chéo bộ nhớ đệm fileLoads của nhau", async () => {
  const size = 1_500_000;
  const bytesFor = (fill) => new Uint8Array(size).fill(fill);
  const env = mkEnv({
    fileResult: async (_shopId, itemId) => ({ ok: true, bytes: bytesFor(itemId === 5011 ? 0x11 : 0x22) }),
  });
  const runner = env.make();
  const j1 = [job(11, "live", size)];
  const j2 = [job(22, "live", size)];

  await runner.start({ tabId: 11, plan: planOf(j1), multiTab: true, skipSync: true });
  await runner.start({ tabId: 22, plan: planOf(j2), multiTab: true, skipSync: true });
  await env.advance(400);

  await runner.hello({ tabId: 11, url: urlOf(j1[0]) });
  await runner.hello({ tabId: 22, url: urlOf(j2[0]) });

  // Tab 11 tải thông tin + mẩu 0
  const info11 = await runner.fileInfo({ tabId: 11, index: 0 });
  assert.deepEqual([info11.ok, info11.chunks], [true, 2]);
  const c11_0 = await runner.fileChunk({ tabId: 11, index: 0, n: 0 });
  assert.equal(c11_0.ok, true);

  // Giữa lúc đó Tab 22 tải video của nó VÀ kết thúc luôn lượt trên Tab 22 (recordResult + complete)
  assert.equal((await runner.fileInfo({ tabId: 22, index: 0 })).ok, true);
  await runner.result({ tabId: 22, index: 0, status: "attached", clicked: true });
  assert.equal((await runner.status({ tabId: 22 })).active, false);

  // Tab 11 tải tiếp mẩu 1: KHÔNG phải gọi lại app.file cho 5011 vì fileLoads của Tab 11 còn nguyên
  const c11_1 = await runner.fileChunk({ tabId: 11, index: 0, n: 1 });
  assert.equal(c11_1.ok, true);
  const assembled = core.assembleChunks([core.base64ToBytes(c11_0.data), core.base64ToBytes(c11_1.data)], size);
  assert.equal(assembled.every((b) => b === 0x11), true);
  assert.deepEqual(env.appCalls, [[7, 5011], [7, 5022]]);
});

test("multiTab: stop({ tabId, tabOnly: true }) chỉ dừng đúng 1 tab; stop() không cờ dừng toàn bộ các tab", async () => {
  const env = mkEnv({ random: () => 0 });
  const runner = env.make();
  const j1 = [job(1), job(2)];
  const j2 = [job(3), job(4)];
  const j3 = [job(5), job(6)];

  await runner.start({ tabId: 1, plan: planOf(j1), multiTab: true, skipSync: true });
  await runner.start({ tabId: 2, plan: planOf(j2), multiTab: true, skipSync: true });
  await runner.start({ tabId: 3, plan: planOf(j3), multiTab: true, skipSync: true });
  await env.advance(400);

  // Dừng riêng Tab 2 khi đang navigating → chỉ Tab 2 dừng, Tab 1 & Tab 3 vẫn chạy
  const stop2 = await runner.stop({ tabId: 2, tabOnly: true });
  assert.equal(stop2.ok, true);
  assert.equal((await runner.status({ tabId: 2 })).active, false);
  assert.equal((await runner.status({ tabId: 1 })).active, true);
  assert.equal((await runner.status({ tabId: 3 })).active, true);

  // Gọi lại stop tabOnly trên Tab 2 đã dừng → ok: false, không đụng Tab 1 & Tab 3
  assert.equal((await runner.stop({ tabId: 2, tabOnly: true })).ok, false);
  assert.equal((await runner.status({ tabId: 1 })).active, true);

  // stop() toàn cục (popup / nút nổi) → dừng cả Tab 1 lẫn Tab 3, nhả hết khoá
  const stopAll = await runner.stop();
  assert.equal(stopAll.ok, true);
  assert.equal((await runner.status({ tabId: 1 })).active, false);
  assert.equal((await runner.status({ tabId: 3 })).active, false);
  assert.equal(await env.lock.status(), null);
});

test("multiTab: Service Worker tắt rồi dậy (runner mới trên cùng store + lock) → resume() và heartbeat() phục hồi CẢ 2 tab + giữ báo thức tới khi tab cuối hết nghỉ", async () => {
  let rnd = 0;
  const env = mkEnv({ random: () => rnd });
  const runner = env.make();
  const j1 = [job(11), job(12)];
  const j2 = [job(21), job(22)];

  await runner.start({ tabId: 11, plan: planOf(j1), multiTab: true, skipSync: true });
  await runner.start({ tabId: 22, plan: planOf(j2), multiTab: true, skipSync: true });
  await env.advance(400);

  // Tab 11 xong SP đầu → nghỉ 10s; Tab 22 xong SP đầu → nghỉ 20s
  rnd = 0;
  await doJob(runner, 0, j1, { tab: 11, status: "attached" });
  rnd = 0.999999;
  await doJob(runner, 0, j2, { tab: 22, status: "attached" });

  await env.advance(4_000);
  env.timers.length = 0; // Service Worker bị tắt: mất toàn bộ timer trong bộ nhớ

  const woke = env.make();
  await woke.resume();
  await woke.heartbeat();

  // Cả hai tab vẫn đang pausing
  assert.equal((await woke.status({ tabId: 11 })).phase, "pausing");
  assert.equal((await woke.status({ tabId: 22 })).phase, "pausing");

  // Sau 6s nữa (tổng 10s): Tab 11 sang SP 2, nhưng Tab 22 vẫn còn nghỉ 10s nên báo thức KHÔNG bị xoá trắng mà đặt lại cho Tab 22
  env.alarmCalls.length = 0;
  await env.advance(6_400);
  assert.equal((await woke.status({ tabId: 11 })).phase, "navigating");
  assert.equal((await woke.status({ tabId: 22 })).phase, "pausing");
  assert.equal(env.alarmCalls.at(-1)?.[0], "set");

  // Thêm 10s nữa: Tab 22 hết nghỉ → sang SP 2, không còn tab nào nghỉ nên báo thức được clear
  await env.advance(10_400);
  assert.equal((await woke.status({ tabId: 22 })).phase, "navigating");
  assert.deepEqual(env.alarmCalls.at(-1), ["clear", ALARM_NAME]);
});

test("multiTab [NT-1a]: multiTab:true + skipSync:true xong lô KHÔNG bắn navigate trễ 300ms về VIDEO_LIST_URL (cả khi không chạy lô 2 lẫn khi chạy lô 2 ngay); lượt đơn multiTab:false giữ nguyên hành vi về LIST", async () => {
  const env = mkEnv();
  const runner = env.make();
  const batch1 = [job(1)];
  const batch2 = [job(2)];

  // 1) multiTab: true, skipSync: true kết thúc lô 1 và KHÔNG có lô 2 → chờ hẳn 2000ms cũng KHÔNG có lệnh điều hướng về LIST
  assert.equal((await runner.start({ tabId: 7, plan: planOf(batch1), multiTab: true, skipSync: true })).ok, true);
  await env.advance(NAV_DELAY_MS + 50);
  assert.deepEqual(env.navs, [[7, urlOf(batch1[0])]]);

  await doJob(runner, 0, batch1, { tab: 7, status: "attached" });
  assert.equal((await runner.status({ tabId: 7 })).active, false);
  assert.equal((await env.store.get(REPORT_KEY))?.tabId, 7, "xong lô 1 trên tab 7 thì REPORT_KEY có bản sao của tab 7");
  await env.advance(2_000);
  assert.deepEqual(env.navs, [[7, urlOf(batch1[0])]], "multiTab + skipSync xong lô không được tự bắn go(..., VIDEO_LIST_URL)");

  // 2) [LN-MỚI-1] Giao tiếp lô 2 trên cùng tab 7 → xoá cả tabReportKey(7) lẫn REPORT_KEY cũ mang tabId=7; nếu REPORT_KEY thuộc tab khác thì giữ nguyên
  assert.equal((await runner.start({ tabId: 7, plan: planOf(batch2), multiTab: true, skipSync: true })).ok, true);
  assert.equal(await env.store.get(`${REPORT_KEY}:7`), null);
  assert.equal(await env.store.get(REPORT_KEY), null, "start multiTab mới trên cùng tab 7 phải xoá REPORT_KEY cũ có tabId=7");
  await env.advance(1_000);
  assert.deepEqual(env.navs, [
    [7, urlOf(batch1[0])],
    [7, urlOf(batch2[0])],
  ]);
  await doJob(runner, 0, batch2, { tab: 7, status: "attached" });
  assert.equal((await env.store.get(REPORT_KEY))?.tabId, 7);
  // Tab khác (tab 8) gọi start multiTab KHÔNG xoá REPORT_KEY đang thuộc về tab 7
  assert.equal((await runner.start({ tabId: 8, plan: planOf([job(8)]), multiTab: true, skipSync: true })).ok, true);
  assert.equal((await env.store.get(REPORT_KEY))?.tabId, 7, "start trên tab 8 không được xoá REPORT_KEY của tab 7");
  await runner.stop({ tabId: 8, tabOnly: true });

  // 3) Lượt đơn (multiTab: false, skipSync: true) vẫn giữ 100% hành vi cũ: xong lô điều hướng về LIST sau NAV_DELAY_MS
  env.navs.length = 0;
  const singleBatch = [job(3)];
  assert.equal((await runner.start({ tabId: 9, plan: planOf(singleBatch), multiTab: false, skipSync: true })).ok, true);
  await env.advance(NAV_DELAY_MS + 50);
  await doJob(runner, 0, singleBatch, { tab: 9, status: "attached" });
  await env.advance(NAV_DELAY_MS + 50);
  assert.deepEqual(env.navs, [
    [9, urlOf(singleBatch[0])],
    [9, LIST],
  ]);
});

test("multiTab [CS-2]: tabClosed(tabId) xoá sạch seller-sync-video-report:<tabId> và seller-sync-video-skipped:<tabId> khỏi store (giữ nguyên REPORT_KEY đơn toàn cục và tab khác)", async () => {
  const env = mkEnv();
  const runner = env.make();
  const skippedSample = [{ productId: 901, sku: "SK-SKIP", reason: "đã có video" }];

  // Lượt đơn chạy trước để có REPORT_KEY toàn cục
  const singleJobs = [job(1)];
  await runner.start({ tabId: 1, plan: { ...planOf(singleJobs), skipped: skippedSample }, skipSync: true });
  await env.advance(NAV_DELAY_MS + 50);
  await doJob(runner, 0, singleJobs, { tab: 1, status: "attached" });
  assert.ok(await env.store.get(REPORT_KEY), "REPORT_KEY toàn cục phải tồn tại");

  // 2 tab phụ chạy multiTab: Tab 22 chạy xong lô, Tab 33 đang chạy dở thì bị đóng
  const j22 = [job(22)];
  const j33 = [job(33)];
  await runner.start({ tabId: 22, plan: { ...planOf(j22), skipped: skippedSample }, multiTab: true, skipSync: true });
  await runner.start({ tabId: 33, plan: { ...planOf(j33), skipped: skippedSample }, multiTab: true, skipSync: true });
  await env.advance(NAV_DELAY_MS + 50);
  await doJob(runner, 0, j22, { tab: 22, status: "attached" });

  assert.ok(await env.store.get(`${REPORT_KEY}:22`), "trước khi đóng tab 22 phải có report riêng của tab 22");
  assert.ok(await env.store.get("seller-sync-video-skipped:33"), "tab 33 đang chạy có danh sách skipped riêng");

  // Đóng tab 22 (đã xong lô) và tab 33 (đang chạy dở)
  await runner.tabClosed(22);
  await runner.tabClosed(33);

  assert.equal(await env.store.get(`${REPORT_KEY}:22`), null, "tabClosed(22) phải xoá report của tab 22");
  assert.equal(await env.store.get("seller-sync-video-skipped:22"), null, "tabClosed(22) phải xoá skipped của tab 22");
  assert.equal(await env.store.get(`${REPORT_KEY}:33`), null, "tabClosed(33) phải xoá luôn report của tab 33");
  assert.equal(await env.store.get("seller-sync-video-skipped:33"), null, "tabClosed(33) phải xoá skipped của tab 33");
  assert.equal(await env.store.get(TABS_KEY), null);
  assert.ok(await env.store.get(REPORT_KEY), "REPORT_KEY đơn toàn cục phải giữ nguyên không bị xoá");
});

test("multiTab [NT-1b]: prepareForSync({ tabId }) huỷ timer nav trễ còn treo của tabId và ngắt ngay mọi lượt đang stop:true để nhả khoá attachVideo cho sync cuối shop", async () => {
  const env = mkEnv();
  const runner = env.make();

  // 1) Tab 11 chạy multiTab với skipSync:false nhưng SP duy nhất bị failed → needSync=false → finish() đặt timer go(11, LIST) 300ms
  const j11 = [job(11)];
  await runner.start({ tabId: 11, plan: planOf(j11), multiTab: true, skipSync: false });
  // 2) Tab 22 đang ở phase 'working' và đã nhận lệnh stop({ tabId: 22, tabOnly: true }) (run.stop = true nhưng chưa nhả lock vì tab kẹt/đang đóng)
  const j22 = [job(22)];
  await runner.start({ tabId: 22, plan: planOf(j22), multiTab: true, skipSync: true });
  await env.advance(NAV_DELAY_MS + 50);

  const h22 = await runner.hello({ tabId: 22, url: urlOf(j22[0]) });
  assert.equal(h22.action, "work");
  assert.equal((await runner.stop({ tabId: 22, tabOnly: true })).ok, true);
  assert.equal((await runner.status({ tabId: 22 })).stopping, true, "Tab 22 đang ở trạng thái stopping và vẫn giữ khoá attachVideo");
  assert.equal((await env.lock.acquire({ owner: 11, kind: "sync" })).ok, false, "chưa prepareForSync thì khoá sync bị chặn bởi attachVideo của Tab 22");

  // Kết thúc Tab 11 với lỗi (chưa bấm lưu: save=false → needSync=false) để tạo timer nav 300ms còn treo trên Tab 11
  await doJob(runner, 0, j11, { tab: 11, status: "failed", reason: "lỗi thử", save: false });
  const navCountBefore = env.navs.length;

  // Trước khi hết 300ms, Tab 11 chuẩn bị chạy đồng bộ cuối shop → gọi prepareForSync({ tabId: 11 })
  await env.advance(50);
  const prep = await runner.prepareForSync({ tabId: 11 });
  assert.deepEqual(prep, { ok: true });

  // Timer nav 300ms của Tab 11 đã bị huỷ (chờ thêm 1000ms không bắn thêm nav nào)
  await env.advance(1_000);
  assert.equal(env.navs.length, navCountBefore, "timer điều hướng trễ trên Tab 11 phải bị huỷ sạch");

  // Lượt đang stop:true trên Tab 22 đã bị interrupt và nhả khoá attachVideo → Tab 11 lấy khoá sync thành công ngay!
  assert.equal((await runner.status({ tabId: 22 })).active, false);
  const syncLock = await env.lock.acquire({ owner: 11, kind: "sync" });
  assert.equal(syncLock.ok, true, "sau prepareForSync phải lấy được khoá sync ngay");
  await env.lock.release(syncLock.token);
});

test("status({ tabId }) và labels({ tabId }) không rò rỉ lượt đơn (multiTab: false) sang tab khác; activeStatusOf trả cờ multiTab", async () => {
  const env = mkEnv({ random: () => 0 });
  const runner = env.make();

  // Ghi trước báo cáo riêng cho Tab 2 (từ lượt multiTab cũ)
  const j2 = [job(21)];
  await runner.start({ tabId: 2, plan: planOf(j2), multiTab: true, skipSync: true });
  await env.advance(NAV_DELAY_MS + 50);
  assert.equal((await runner.status({ tabId: 2 })).multiTab, true);
  await doJob(runner, 0, j2, { tab: 2, status: "failed", reason: "lỗi riêng tab 2", save: false });
  assert.equal((await runner.status({ tabId: 2 })).active, false);

  // Tab 1 chạy lượt đơn (multiTab: false) và có lỗi riêng trên Tab 1
  const j1 = [job(11), job(12)];
  const started1 = await runner.start({ tabId: 1, plan: planOf(j1), multiTab: false, skipSync: true });
  assert.equal(typeof started1.runId, "string");
  assert.ok(started1.runId.length > 0);
  await env.advance(NAV_DELAY_MS + 50);
  await doJob(runner, 0, j1, { tab: 1, status: "failed", reason: "lỗi riêng tab 1", save: false });

  // Tab 1 thấy active: true, multiTab: false, runId khớp; status() toàn cục vẫn thấy Tab 1
  const s1 = await runner.status({ tabId: 1 });
  assert.equal(s1.active, true);
  assert.equal(s1.multiTab, false);
  assert.equal(s1.tabId, 1);
  assert.equal(s1.runId, started1.runId);

  const sGlobal = await runner.status();
  assert.equal(sGlobal.active, true);
  assert.equal(sGlobal.multiTab, false);
  assert.equal(sGlobal.tabId, 1);
  assert.equal(sGlobal.runId, started1.runId);

  // Tab 2 vẫn chỉ thấy báo cáo cũ của Tab 2 (không bị rò lượt đơn đang chạy trên Tab 1) kèm otherSingle cho UI thủ công
  const s2 = await runner.status({ tabId: 2 });
  assert.equal(s2.active, false);
  assert.equal(s2.report?.failed, 1);
  assert.equal(s2.otherSingle?.active, true);
  assert.equal(s2.otherSingle?.tabId, 1);
  assert.equal(s2.otherSingle?.runId, started1.runId);
  assert.deepEqual((await runner.labels({ which: "errors", tabId: 2 })).lines, ["B21\tlỗi riêng tab 2"]);
  assert.deepEqual((await runner.labels({ which: "errors", tabId: 1 })).lines, ["B11\tlỗi riêng tab 1"]);

  // Tab 3 rảnh: labels() KHÔNG rò rỉ lỗi của Tab 1; status({ tabId: 3 }) trả active:false + otherSingle khi single đang chạy
  assert.deepEqual(await runner.labels({ which: "errors", tabId: 3 }), { ok: false, lines: [], error: "chưa có báo cáo gắn video nào" });
  const s3Active = await runner.status({ tabId: 3 });
  assert.equal(s3Active.active, false);
  assert.equal(s3Active.report, null);
  assert.equal(s3Active.otherSingle?.active, true);
  assert.equal(s3Active.otherSingle?.tabId, 1);
  assert.equal(s3Active.otherSingle?.runId, started1.runId);

  // Sau khi Tab 1 kết thúc: Tab 3 không còn trường otherSingle
  await env.advance(10_400);
  await doJob(runner, 1, j1, { tab: 1, status: "attached" });
  const s3Done = await runner.status({ tabId: 3 });
  assert.deepEqual(s3Done, { active: false, report: null });
  assert.equal("otherSingle" in s3Done, false);
});
