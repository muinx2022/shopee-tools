// video-run.js — điều phối lượt "Gắn video" ở background (GĐ11b), với store / khoá / đồng hồ / hẹn giờ / chuyển trang GIẢ:
// khoá chung do background giữ suốt lượt; content chỉ được giao việc khi tab đúng + URL đúng SP đang chờ; Dừng; 3 SP lỗi liên tiếp; shop đổi; chuyển bytes theo mẩu ≤ 1 MB ghép lại đúng;
// service worker bị tắt rồi dậy (cùng store) đọc tiếp được hoặc kết thúc "bị ngắt"; tab đóng; báo cáo còn sau khi chuyển trang.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import { createLockManager, memoryStore, LOCK_TTL_MS, HEARTBEAT_MS } from "../lock.js";
import { createVideoRunner, RUN_KEY, REPORT_KEY, STALL_MS, NAV_WATCH_MS, SYNC_WATCH_MS, WORK_WATCH_MS, WORK_CAP_MS, STOP_GRACE_MS } from "../video-run.js";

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
  const make = () => createVideoRunner({ store, lock, app, navigate: async (tabId, url) => { navs.push([tabId, url]); }, now: () => clock.t, random, setTimer, clearTimer });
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
  return { clock, kv, store, lock, navs, timers, appCalls, make, advance, app };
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
const doJob = async (runner, index, jobs, { status = "attached", reason = null, tab = 1, shopChanged = false, clicked = false, save = true, noSaveResponse = false } = {}) => {
  const h = await runner.hello({ tabId: tab, url: urlOf(jobs[index]) });
  assert.equal(h.action, "work", JSON.stringify(h));
  if (save) await runner.phase({ tabId: tab, index, phase: "saving" });
  return runner.result({ tabId: tab, index, status, reason, shopChanged, clicked, noSaveResponse });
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

test("VÒNG ĐỜI ĐỦ: 3 SP (đang bán, bản nháp, đang bán) → mỗi SP nghỉ 3–6 giây rồi mới sang trang kế → hết hàng đợi: về /portal/product/list/all → content đồng bộ Hub → báo cáo 'Đã gắn 3, lỗi 0, bỏ qua 1' → nhả khoá; báo cáo còn sau khi chuyển trang", async () => {
  const env = mkEnv({ random: () => 0.5 });
  const jobs = [job(1, "live"), job(2, "draft"), job(3, "live")];
  const runner = await begin(env, jobs);
  const r0 = await doJob(runner, 0, jobs);
  assert.deepEqual([r0.ok, r0.finished], [true, false]);
  const mid = await runner.status();
  assert.equal(mid.phase, "pausing");
  assert.equal(env.navs.length, 1);                                                   // chưa sang SP kế trong lúc nghỉ
  await env.advance(2999);
  assert.equal(env.navs.length, 1);
  await env.advance(1500 + 400);                                                      // nghỉ = 3000 + floor(0.5 × 3001) = 4500 ms
  assert.deepEqual(env.navs.at(-1), [1, "https://banhang.shopee.vn/portal/product/unpublished/1002"]);
  await doJob(runner, 1, jobs);
  await env.advance(6400);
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
    if (i < 2) await env.advance(6400);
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
    await env2.advance(6400);
  }
  // lỗi, lỗi, skipped, lỗi → skipped không xoá bộ đếm → dừng ở SP thứ 4
  const env3 = mkEnv();
  const r3 = await begin(env3, jobs);
  const seq3 = ["failed", "failed", "skipped", "failed"];
  for (let i = 0; i < 4; i++) {
    const r = await doJob(r3, i, jobs, { status: seq3[i], reason: "x", save: false });
    assert.equal(r.finished, i === 3, `skipped i=${i}`);
    await env3.advance(6400);
  }
  assert.match((await r3.status()).report.text, /3 SP lỗi liên tiếp/);
});

test("shop đổi giữa lượt → dừng ngay (không sang SP kế), KHÔNG đồng bộ (dữ liệu shop khác), nhả khoá, báo cáo nêu lý do", async () => {
  const env = mkEnv();
  const jobs = [job(1), job(2), job(3)];
  const runner = await begin(env, jobs);
  await doJob(runner, 0, jobs);                                                        // đã gắn 1 (có thể đồng bộ) rồi mới đổi shop
  await env.advance(6400);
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
  await env.advance(6400);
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
  await env.advance(6400);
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
  await env.advance(6400);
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
  await env.advance(6400);
  assert.deepEqual(env.navs.at(-1), [1, "https://banhang.shopee.vn/portal/product/1002"]);
  await runner.hello({ tabId: 1, url: urlOf(jobs[1]) });                                    // lần này trang tới được: watchdog cũ không được phá
  await env.advance(NAV_WATCH_MS + 1000);
  st = await runner.status();
  assert.deepEqual([st.phase, st.index, st.failed], ["working", 1, 1]);
  await runner.result({ tabId: 1, index: 1, status: "attached", clicked: true });
  await env.advance(6400);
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
  await env.advance(6400);
  await doJob(runner, 1, jobs, { status: "failed", reason: "b", save: false });
  await env.advance(6400);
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
  await env.advance(6400);
  assert.deepEqual(env.navs.at(-1), [1, urlOf(jobs[1])]);                                                  // đi tiếp sang SP kế
  await runner.hello({ tabId: 1, url: urlOf(jobs[1]) });
  assert.deepEqual(await runner.hello({ tabId: 1, url: urlOf(jobs[2]) }), { action: "none", active: true });   // SP khác (không phải SP đang làm)
  assert.equal((await runner.status()).failed, 2);
  // saving: URL nào cũng 'verify' (lưu xong Shopee tự chuyển trang)
  await env.advance(6400);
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
    await env.advance(6400);
  }
  const st = await runner.status();
  assert.deepEqual([st.active, st.failed, st.unverified], [true, 0, 5]);                                      // KHÔNG được ghi là lỗi
  assert.match(st.text, /lỗi 0, bỏ qua 1, chưa xác minh 5/);
  assert.equal((await doJob(runner, 5, jobsD, { status: "failed", reason: "x", save: false })).finished, false);
  await env.advance(6400);
  assert.equal((await doJob(runner, 6, jobsD, { status: "unverified", reason: "y", clicked: true })).finished, false);   // xen giữa không xoá bộ đếm lỗi
  await env.advance(6400);
  assert.equal((await doJob(runner, 7, jobsD, { status: "failed", reason: "z", save: false })).finished, true);          // SP cuối: hết hàng đợi (chỉ 2 lỗi thật)
  const fin = await runner.status();
  assert.equal(fin.active, true);                                                                            // đã bấm Hiển thị → còn bước đồng bộ cuối
  assert.equal((await runner.hello({ tabId: 1, url: LIST })).action, "sync");
  const done = await runner.synced({ tabId: 1, ok: true, text: "✓ sync" });
  const lines = done.report.text.split("\n");
  assert.equal(lines[0], "✗ Đã gắn 0, lỗi 2, bỏ qua 1, chưa xác minh 6");
  assert.ok(lines.some((l) => l.startsWith("Chưa xác minh 6 SP")), done.report.text);
  assert.equal(done.report.unverified, 6);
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
    await env2.advance(6400);
  }
  assert.match((await r2.status()).report.text, /Dừng: 3 SP lỗi liên tiếp/);

  // SP đang bán gửi 'unverified' (không hợp lệ): KHÔNG miễn — ghi là lỗi và tính vào đếm
  const env3 = mkEnv();
  const jobs3 = Array.from({ length: 5 }, (_, i) => job(i + 1, "live"));
  const r3 = await begin(env3, jobs3);
  for (let i = 0; i < 3; i++) {
    const r = await doJob(r3, i, jobs3, { status: "unverified", reason: "r", save: false });
    assert.equal(r.finished, i === 2, `live i=${i}`);
    await env3.advance(6400);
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
  await env.advance(6400);
  assert.deepEqual(env.navs.at(-1), [1, urlOf(jobs[1])]);                                                  // đi tiếp SP kế
  // trần tính LẠI cho SP kế (từ lúc nó vào working); 3 SP liên tiếp chạm trần → tự dừng
  for (const idx of [1, 2]) {
    await runner.hello({ tabId: 1, url: urlOf(jobs[idx]) });
    for (let i = 0; i < 74; i++) { await env.advance(HEARTBEAT_MS); await runner.beat({ tabId: 1, index: idx }); }
    await env.advance(6400);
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
