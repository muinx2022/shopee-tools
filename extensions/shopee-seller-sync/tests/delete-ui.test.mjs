// Xoá bản nháp bằng GIAO DIỆN: chọn list trang Bản nháp rồi bấm nút «Xóa» (đúng chữ, không primary). Không bấm Ẩn, không bấm Hiển thị.
// Lượt Hiển thị vẫn cấm bấm Xóa / Ẩn. Chạy: node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs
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
const RUN_KEY = "seller-sync-ui-delete-run";
const range = (n, from = 1) => Array.from({ length: n }, (_, i) => from + i);
const plain = (v) => JSON.parse(JSON.stringify(v));
const realST = globalThis.setTimeout;
const until = async (fn, what, ms = 8000) => {
  const t0 = Date.now();
  while (Date.now() - t0 < ms) { if (await fn()) return; await new Promise((r) => realST(r, 5)); }
  throw new Error(`hết giờ chờ: ${what}`);
};

const coreCtx = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Map, Error, Promise, encodeURIComponent, console });
vm.runInContext(CORE_SRC, coreCtx);
const core = coreCtx.__shopeeSellerSyncCore;

const mkDeps = (page, clock, { aborted = () => false, saved = [] } = {}) => ({
  ui: core.makeDraftListUi({ document: page.document }),
  sleep: async (ms) => { if (page.reloadRequested) throw new Reloaded("trang tải lại"); await clock.sleep(ms); },
  now: clock.now, random: () => 0.5, aborted, save: (run) => { saved.push(JSON.stringify(run)); }, log: () => {}, progress: () => {},
});
const newRun = (clock) => core.newDeleteRun(clock.now(), "5");
const setupA = (opts) => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ...opts });
  const saved = [];
  return { clock, page, saved, deps: (extra) => mkDeps(page, clock, { saved, ...extra }), run: newRun(clock) };
};
const onlyXoa = (page) => {
  assert.ok(page.dangerClicks.length > 0);
  assert.ok(page.dangerClicks.every((x) => x === "Xóa"), JSON.stringify(page.dangerClicks));
  assert.equal(page.publishClicks.length, 0);
};

test("clickFooterDelete chỉ bấm đúng chữ Xóa; clickFooterPublish chỉ bấm Hiển thị; không ai bấm Ẩn / Xoá", () => {
  const a = setupA({ ids: [1, 2], deleteModal: null });
  const ui = a.deps().ui;
  assert.equal(ui.clickFooterDelete(), false);
  assert.deepEqual(a.page.dangerClicks, []);
  ui.clickHeader();
  assert.equal(ui.footerDelete().button.enabled, true);
  assert.equal(ui.footerDelete().button.el.className.includes("eds-button--primary"), false);
  assert.equal(ui.clickFooterDelete(), true);
  assert.deepEqual(a.page.dangerClicks, ["Xóa"]);
  assert.equal(a.page.publishClicks.length, 0);

  const b = setupA({ ids: [1, 2] });
  const uiB = b.deps().ui;
  uiB.clickHeader();
  assert.equal(uiB.clickFooterPublish(), true);
  assert.deepEqual(b.page.dangerClicks, []);
  assert.equal(b.page.publishClicks.length, 1);

  const dim = setupA({ ids: [1, 2], maxDelete: 0 });
  const uiD = dim.deps().ui;
  uiD.clickHeader();
  assert.equal(uiD.footerDelete().button.enabled, false);
  assert.equal(uiD.clickFooterDelete(), false);
  assert.deepEqual(dim.page.dangerClicks, []);
});

test("pickDeleteModalButton: Xóa trước Xác nhận; Xóa mờ thì Xác nhận; chỉ Huỷ / Ẩn / Hiển thị thì dừng; hộp kết quả thì đóng", () => {
  const nut = (text, disabled = false) => ({ text, disabled });
  assert.equal(core.pickDeleteModalButton({ buttons: [nut("Huỷ"), nut("Ẩn"), nut("Hiển thị"), nut("Xóa")] }).btn.text, "Xóa");
  assert.equal(core.pickDeleteModalButton({ buttons: [nut("Xóa", true), nut("Xác nhận"), nut("Huỷ")] }).btn.text, "Xác nhận");
  assert.equal(core.pickDeleteModalButton({ buttons: [nut("Huỷ")] }).stop, true);
  assert.equal(core.pickDeleteModalButton({ buttons: [nut("Ẩn"), nut("Hiển thị"), nut("Hủy"), nut("Cancel")] }).stop, true);
  assert.equal(core.pickDeleteModalButton({ buttons: [nut("Đóng")] }).btn.text, "Đóng");
  assert.equal(core.pickDeleteModalButton({ buttons: [nut("OK")] }).btn.text, "OK");
  assert.equal(core.pickModalButton({ text: "Sản phẩm sẽ bị xoá", buttons: [{ text: "Xác nhận", primary: true, disabled: false }] }).danger, true);
});

test("vòng xoá: chọn list → bấm Xóa → hộp có Xóa và Huỷ → chỉ bấm Xóa → SP rời list → hết thì xong", async () => {
  const { page, deps, run } = setupA({ ids: range(25, 1000), deleteModal: "confirm" });
  const end = await core.runDeleteUi(deps(), run);
  assert.deepEqual(plain([end.ok, end.reason, end.stopped]), [true, "đã hết bản nháp", false]);
  assert.deepEqual(page.all, []);
  assert.deepEqual(page.deleteClicks.map((c) => c.length), [20, 5]);
  onlyXoa(page);
  assert.deepEqual(page.modalClicks, ["Xóa", "Xóa"]);
  assert.match(core.buildDeleteUiSummary(run, end, { total: 0, rows: 0 }, run.startedAt), /2 lần bấm Xóa, 25 SP đã rời bản nháp/);
});

test("hộp chỉ có Huỷ: dừng, không bấm nút trong hộp, SP còn nguyên", async () => {
  const { page, deps, run } = setupA({ ids: [1, 2, 3], deleteModal: "cancel-only" });
  const end = await core.runDeleteUi(deps(), run);
  assert.equal(end.ok, false);
  assert.match(end.reason, /không có nút "Xóa" hoặc "Xác nhận"/);
  assert.deepEqual(page.modalClicks, []);
  assert.deepEqual(page.all, [1, 2, 3]);
  assert.deepEqual(page.dangerClicks, ["Xóa"]);
  assert.equal(page.publishClicks.length, 0);
});

test("hộp không có Xóa thì bấm đúng chữ Xác nhận", async () => {
  const { page, deps, run } = setupA({ ids: [7, 8], deleteModal: "xac-nhan" });
  const end = await core.runDeleteUi(deps(), run);
  assert.equal(end.ok, true);
  assert.deepEqual(page.all, []);
  assert.deepEqual(page.modalClicks, ["Xác nhận"]);
  assert.deepEqual(page.dangerClicks, ["Xóa"]);
});

test("Xóa mờ khi chọn hết, sáng khi chọn ít hơn: chọn dần, không bấm Ẩn / Hiển thị", async () => {
  const { page, deps, run } = setupA({ ids: range(5, 1), maxDelete: 2, deleteModal: "direct" });
  const end = await core.runDeleteUi(deps(), run);
  assert.equal(end.ok, true, end.reason);
  assert.deepEqual(page.all, []);
  assert.deepEqual(page.deleteClicks.map((c) => c.length), [2, 2, 1]);
  onlyXoa(page);
});

test("nút Hiển thị của dòng đang mờ vẫn được xoá; dòng có nút Xóa riêng đang mờ thì không tick; câu rủi ro không chặn", async () => {
  const mo = setupA({ ids: [1, 2, 3], publishable: () => false, deleteModal: "direct", extraBodyText: "Bao gồm 3 sản phẩm có rủi ro " });
  const end = await core.runDeleteUi(mo.deps(), mo.run);
  assert.equal(end.ok, true, end.reason);
  assert.deepEqual(mo.page.all, []);
  onlyXoa(mo.page);

  const bo = setupA({ ids: [1, 2, 3], deletable: (id) => id !== 2, deleteModal: "direct" });
  const end2 = await core.runDeleteUi(bo.deps(), bo.run);
  assert.equal(end2.ok, false, end2.reason);
  assert.match(end2.reason, /Shopee không cho xoá/);
  assert.equal(end2.stopped, false);
  assert.deepEqual(bo.page.all, [2]);
  assert.equal(bo.run.removed, 2);
  assert.ok(bo.page.deleteClicks.flat().includes(1) && bo.page.deleteClicks.flat().includes(3));
  assert.ok(bo.page.deleteClicks.every((batch) => !batch.includes(2)));
  onlyXoa(bo.page);
  const sum2 = core.buildDeleteUiSummary(bo.run, end2, { total: 1, rows: 1 }, bo.run.startedAt);
  assert.match(sum2, /^✗ Dừng/);
  assert.doesNotMatch(sum2, /✓ Xong/);
  assert.match(sum2, /2 SP đã rời bản nháp/);
});

test("trang này không dòng nào xoá được thì sang trang sau, không bấm Hiển thị", async () => {
  const { page, deps, run } = setupA({ ids: [1, 2, 3, 4], pageSize: 2, deletable: (id) => id > 2, deleteModal: "direct" });
  const end = await core.runDeleteUi(deps(), run);
  assert.equal(end.ok, false, end.reason);
  assert.match(end.reason, /Shopee không cho xoá/);
  assert.equal(end.stopped, false);
  assert.deepEqual(page.all, [1, 2]);
  assert.equal(run.removed, 2);
  assert.ok(page.nextClicks >= 1);
  assert.ok(page.deleteClicks.flat().includes(3) && page.deleteClicks.flat().includes(4));
  assert.ok(!page.deleteClicks.flat().includes(1) && !page.deleteClicks.flat().includes(2));
  onlyXoa(page);
  const sum = core.buildDeleteUiSummary(run, end, { total: 2, rows: 2 }, run.startedAt);
  assert.match(sum, /^✗ Dừng/);
  assert.doesNotMatch(sum, /✓ Xong/);
  assert.match(sum, /2 SP đã rời bản nháp/);
});

test("một dòng làm nút Xóa mờ không chặn dòng bên dưới: bỏ dòng đó, vẫn bấm các dòng xoá được", async () => {
  const { page, deps, run } = setupA({ ids: [1, 2, 3], blocksDelete: (id) => id === 2, deleteModal: "direct" });
  const end = await core.runDeleteUi(deps(), run);
  assert.equal(end.ok, false, end.reason);
  assert.match(end.reason, /Shopee không cho xoá/);
  assert.deepEqual(page.deleteClicks, [[1, 3]]);
  assert.deepEqual(page.all, [2]);
  assert.equal(run.removed, 2);
  onlyXoa(page);
  assert.match(core.buildDeleteUiSummary(run, end, { total: 1, rows: 1 }, run.startedAt), /^✗ Dừng/);
});

test("bấm Xóa ở trang sau rồi danh sách quay về trang đầu, tổng không giảm: không tính id trang sau là đã rời, không ok", async () => {
  const ids = [1, 2, 3, 4];
  const { page, deps, run } = setupA({
    ids, pageSize: 2, deletable: (id) => id > 2, deleteModal: "direct", stuck: new Set(ids),
  });
  const end = await core.runDeleteUi(deps(), run);
  assert.equal(end.ok, false, end.reason);
  assert.equal(end.stopped, false);
  assert.equal(run.removed, 0);
  assert.deepEqual(page.all, ids);
  assert.ok(page.deleteClicks.length > 0);
  assert.ok(page.deleteClicks.every((batch) => batch.every((id) => id > 2)));
  assert.doesNotMatch(core.buildDeleteUiSummary(run, end, { total: ids.length, rows: 2 }, run.startedAt), /✓ Xong/);
});

test("xoá hết trang sau mà vẫn đứng trang đó trống, tổng còn > 0: không coi là hết bản nháp", async () => {
  const { page, deps, run } = setupA({
    ids: [1, 2, 3, 4], pageSize: 2, deletable: (id) => id > 2, deleteModal: "direct", stayPage: true,
  });
  const end = await core.runDeleteUi(deps(), run);
  assert.equal(end.ok, false, end.reason);
  assert.notEqual(end.reason, "đã hết bản nháp");
  assert.doesNotMatch(end.reason, /đã hết bản nháp/);
  assert.deepEqual(page.all, [1, 2]);
  assert.ok(page.deleteClicks.flat().includes(3) && page.deleteClicks.flat().includes(4));
  assert.ok(!page.deleteClicks.flat().includes(1) && !page.deleteClicks.flat().includes(2));
  assert.ok(page.prevClicks >= 1);
  assert.match(core.buildDeleteUiSummary(run, end, { total: 2, rows: 2 }, run.startedAt), /^✗ Dừng/);
});

test("không bỏ được tick dòng có nút Xóa riêng đang mờ thì dừng, không bấm Xóa", async () => {
  const { page, deps, run } = setupA({ ids: [1, 2], deletable: (id) => id !== 2, deleteModal: "direct" });
  const prev = page.checked.delete.bind(page.checked);
  page.checked.delete = (id) => (id === 2 ? false : prev(id));
  const end = await core.runDeleteUi(deps(), run);
  assert.equal(end.ok, false);
  assert.match(end.reason, /không bỏ tick được dòng có nút "Xóa" đang mờ/);
  assert.deepEqual(page.dangerClicks, []);
  assert.deepEqual(page.all, [1, 2]);
  assert.equal(run.clicks, 0);
});

test("list trống: không bấm Xóa, xong vì hết bản nháp", async () => {
  const { page, deps, run } = setupA({ ids: [], deleteModal: "confirm" });
  const end = await core.runDeleteUi(deps(), run);
  assert.deepEqual(plain([end.ok, end.reason]), [true, "đã hết bản nháp"]);
  assert.deepEqual(page.dangerClicks, []);
  assert.equal(run.clicks, 0);
});

test("tải lại giữa vòng: lastIds còn trong trạng thái đã lưu", async () => {
  const { page, deps, run, saved, clock } = setupA({ ids: range(5, 10), deleteModal: "direct", mode: "reload" });
  await assert.rejects(() => core.runDeleteUi(deps(), run), Reloaded);
  const savedRun = core.parseDeleteRun(saved.at(-1), clock.now());
  assert.ok(savedRun.lastIds.length > 0);
  assert.deepEqual(page.dangerClicks, ["Xóa"]);
});

const mkDom = () => {
  const els = new Map();
  const mk = () => {
    const handlers = {};
    return { style: {}, hidden: false, disabled: false, textContent: "", value: "", innerHTML: "", addEventListener(t, f) { handlers[t] = f; }, click: () => handlers.click?.(), focus() {}, appendChild() {} };
  };
  const root = { innerHTML: "", querySelector: (sel) => { if (!els.has(sel)) els.set(sel, mk()); return els.get(sel); } };
  return { el: (sel) => root.querySelector(sel), host: { ...mk(), attachShadow: () => root } };
};

const loadTab = ({ page, clock, session = new Map(), lock = createLockManager(memoryStore()), tabId = 1, href = DRAFT_URL } = {}) => {
  const st = { dead: false, sent: [], posts: [], gets: [], assigned: [], reloads: 0, intervals: [], logs: [], listener: null, pushes: 0 };
  const dom = mkDom();
  const respond = (json, status = 200) => ({ status, ok: status === 200, json: async () => json });
  const fetchImpl = async (url, init = {}) => {
    const u = new URL(url);
    if (init.method === "POST") { st.posts.push(u.pathname); return respond({ code: 0 }); }
    st.gets.push(u.pathname);
    if (u.pathname === "/api/selleraccount/shop_info/") return respond({ code: 0, data: { shop_id: 7, name: "shop7" } });
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number")); const size = Math.min(Number(u.searchParams.get("page_size")), 48);
      return respond({ code: 0, data: { products: page.all.slice((n - 1) * size, n * size).map((id) => ({ id, name: `N${id}`, parent_sku: `D${id}` })), page_info: { total: page.all.length } } });
    }
    if (u.pathname.endsWith("/search_product_list")) return respond({ code: 0, data: { products: [], page_info: { cursor: "", total: 0 } } });
    throw new Error("URL lạ " + url);
  };
  const FakeDate = class extends Date { static now() { return clock.now(); } };
  const ctx = vm.createContext({
    URL, Date: FakeDate, Math, JSON, Number, String, Array, Object, Set, Error, Promise, encodeURIComponent, console: { log: (...a) => st.logs.push(a.join(" ")) },
    setTimeout: (f, ms) => { realST(() => { if (st.dead || page.reloadRequested) return; clock.advance(ms); f(); }, 0); return 0; }, clearTimeout: () => {},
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
            case "SELLER_SYNC_COOKIES": return { cds: "cds-abc", shopUserId: "5" };
            case "SELLER_SYNC_PUSH": st.pushes++; return { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_LOCK_ACQUIRE": return lock.acquire({ owner: tabId, kind: msg.kind, resume: msg.resume === true });
            case "SELLER_LOCK_HEARTBEAT": return { ok: await lock.heartbeat(msg.token) };
            case "SELLER_LOCK_RELEASE": return { ok: await lock.release(msg.token) };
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
  return { st, call, note: () => dom.el(".note").textContent, session, lock, kill: () => { st.dead = true; } };
};

const confirmDelete = async (tab) => {
  const prep = await tab.call({ type: "SELLER_DELETE_PREPARE" });
  assert.equal(prep.ok, true, prep.error);
  assert.match(prep.summary.planId, /^d\d+-/);
  return tab.call({ type: "SELLER_DELETE_CONFIRM", planId: prep.summary.planId });
};

test("content trên trang Bản nháp: chọn → Xóa → hộp → hết list; không POST delete_product; có đồng bộ Hub; không location.reload", async () => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: range(25, 1000), deleteModal: "confirm" });
  const tab = loadTab({ page, clock });
  const conf = await confirmDelete(tab);
  assert.equal(conf.started, true);
  await until(async () => (await tab.call({ type: "SELLER_DELETE_STATUS" })).running === false, "lượt xong");
  await until(() => /Xong/.test(tab.note()) && tab.st.pushes === 1, "tóm tắt + Hub");
  assert.deepEqual(page.all, []);
  onlyXoa(page);
  assert.deepEqual(page.modalClicks, ["Xóa", "Xóa"]);
  assert.equal(tab.st.reloads, 0);
  assert.equal(tab.st.posts.some((p) => p.includes("delete_product")), false);
  assert.equal(tab.session.has(RUN_KEY), false);
  const res = JSON.parse(tab.session.get("seller-sync-appdrive-delete-result"));
  assert.equal(res.ok, true);
  assert.equal(res.count, 25);
});

test("content: list trống ngay từ đầu → nothing, không bấm Xóa, không đồng bộ Hub", async () => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: [], deleteModal: "confirm" });
  const tab = loadTab({ page, clock });
  await confirmDelete(tab);
  await until(async () => (await tab.call({ type: "SELLER_DELETE_STATUS" })).running === false, "xong");
  assert.equal(tab.note(), "Shop không có bản nháp nào để xoá.");
  assert.deepEqual(page.dangerClicks, []);
  assert.equal(tab.st.pushes, 0);
  assert.equal(tab.st.reloads, 0);
  const res = JSON.parse(tab.session.get("seller-sync-appdrive-delete-result"));
  assert.equal(res.nothing, true);
  assert.equal(res.count, 0);
});

test("content: chưa ở trang Bản nháp thì chuyển trang, không bấm gì, không POST", async () => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: [1, 2], deleteModal: "confirm" });
  const tab = loadTab({ page, clock, href: `${ORIGIN}/portal/product/list/live/all` });
  const conf = await confirmDelete(tab);
  assert.equal(conf.navigating, true);
  assert.ok(tab.st.assigned.some((u) => u.includes("/portal/product/list/unpublished/draft")));
  assert.deepEqual(page.dangerClicks, []);
  assert.equal(page.headerClicks, 0);
  assert.equal(tab.st.posts.length, 0);
  assert.equal(tab.st.reloads, 0);
  assert.equal(tab.session.has(RUN_KEY), true);
});

test("content: Dừng trong lúc nghỉ sau lần bấm đầu — không bấm lần hai", async () => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: range(25, 1000), deleteModal: "direct", refreshMs: 200 });
  const tab = loadTab({ page, clock });
  await confirmDelete(tab);
  await until(() => page.deleteClicks.length >= 1, "bấm lần đầu");
  await tab.call({ type: "SELLER_DELETE_STOP" });
  await until(async () => (await tab.call({ type: "SELLER_DELETE_STATUS" })).running === false, "đã dừng");
  assert.equal(page.deleteClicks.length, 1);
  onlyXoa(page);
  assert.match(tab.note(), /đã dừng theo yêu cầu/);
});

test("content: mất khoá giữa chừng thì vòng xoá tự dừng", async () => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: range(25, 1000), deleteModal: "direct", refreshMs: 30_000 });
  const tab = loadTab({ page, clock });
  await confirmDelete(tab);
  await until(() => page.deleteClicks.length >= 1, "bấm lần đầu");
  await tab.lock.releaseOwner(1);
  for (const f of tab.st.intervals) await f();
  await until(async () => (await tab.call({ type: "SELLER_DELETE_STATUS" })).running === false, "tự dừng");
  assert.ok(tab.st.logs.some((l) => l.includes("mất khoá chung")));
  assert.equal(page.deleteClicks.length, 1);
  onlyXoa(page);
});

test("content: tải lại giữa vòng rồi trang mới chạy tiếp tới hết; không POST delete_product", async () => {
  const clock = makeClock();
  const page = makeDraftPage({ core, clock, ids: range(25, 1000), deleteModal: "confirm", mode: "reload" });
  const session = new Map();
  const lock = createLockManager(memoryStore());
  let tab = loadTab({ page, clock, session, lock });
  await confirmDelete(tab);
  let guard = 0;
  while (page.all.length > 0 && guard++ < 6) {
    await until(() => page.reloadRequested, "trang tải lại sau Xóa");
    tab.kill();
    assert.ok(JSON.parse(session.get(RUN_KEY)).lastIds.length > 0);
    page.reloadRequested = false;
    tab = loadTab({ page, clock, session, lock });
  }
  await until(async () => (await tab.call({ type: "SELLER_DELETE_STATUS" })).running === false, "chạy tiếp xong");
  assert.deepEqual(page.all, []);
  onlyXoa(page);
  assert.ok(page.modalClicks.every((x) => x === "Xóa"));
  assert.equal(tab.st.reloads, 0);
  assert.equal(tab.st.posts.some((p) => p.includes("delete_product")), false);
});
