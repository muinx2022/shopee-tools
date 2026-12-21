// Gắn video (GĐ11b) — phần THUẦN trong sync-core.js: lập kế hoạch (SP đang bán, hỏi app, kiểm "đã có video"; bản nháp không gắn), MỘT bước một SP trên trang sửa với DOM giả
// (thứ tự gán file → Xác nhận → chờ xử lý → bấm đúng nút theo loại SP → xác nhận bằng tin của cầu nối + get_product_info), timeout từng bước, không gắn đè, SKU lệch, chuyển bytes theo mẩu,
// tin của page-bridge, báo cáo.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import vm from "node:vm";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const SRC = readSrc(fileURLToPath(new URL("../sync-core.js", import.meta.url)));
const loadCore = () => {
  const ctx = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Error, Promise, encodeURIComponent, console });
  vm.runInContext(SRC, ctx);
  return ctx.__shopeeSellerSyncCore;
};
const core = loadCore();
const { VIDEO, VIDEO_UI } = core;
const plain = (v) => JSON.parse(JSON.stringify(v));
const ok = (data) => ({ code: 0, message: "succ", data });
const same = (a, b) => assert.equal(Buffer.compare(Buffer.from(a), Buffer.from(b)), 0);

// ══ Kế hoạch ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════════════

/**
 * Seller Centre giả cho bước lập kế hoạch. live: [{ id, sku }] (sku "" = ô SKU rỗng); drafts: [{ id, sku, flag }]; infoOf(id, isDraft) → { sku, videos } | "novideolist" | "throw" | "429";
 * shopIds: dãy shop_id trả lần lượt (đổi giữa chừng).
 */
const world = ({ live = [], drafts = [], infoOf = (id) => ({ sku: null, videos: 0 }), shopIds = [7] } = {}) => {
  const st = { infoCalls: [], shopCalls: 0, draftReads: 0 };
  const skuOfLive = (id) => live.find((l) => l.id === id)?.sku;
  const skuOfDraft = (id) => drafts.find((d) => d.id === id)?.sku;
  const fetchJson = async (url) => {
    const u = new URL(url);
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: shopIds[Math.min(st.shopCalls++, shopIds.length - 1)], name: "shopA" });
    if (u.pathname.endsWith("/get_draft_product_list")) {
      st.draftReads++;
      const n = Number(u.searchParams.get("page_number"));
      const size = Math.min(Number(u.searchParams.get("page_size")), 48);
      return ok({ products: drafts.slice((n - 1) * size, n * size).map((d) => ({ id: d.id, name: `Nháp ${d.id}`, parent_sku: d.sku, validation_flag: d.flag })), page_info: { total: drafts.length } });
    }
    if (u.pathname.endsWith("/search_product_list")) return ok({ products: live.map((l) => ({ id: l.id, name: `Live ${l.id}`, parent_sku: l.sku })), page_info: { cursor: "", total: live.length } });
    if (u.pathname === "/api/v3/product/get_product_info") {
      const id = Number(u.searchParams.get("product_id"));
      const isDraft = u.searchParams.get("is_draft") === "true";
      st.infoCalls.push({ id, isDraft, url: url });
      const spec = infoOf(id, isDraft);
      if (spec === "429") throw new Error(core.RATE_LIMIT_MSG);
      if (spec === "throw") throw new Error("HTTP 500");
      if (spec === "novideolist") return ok({ product_info: { parent_sku: "x" } });
      return ok({ product_info: { parent_sku: spec.sku ?? (isDraft ? skuOfDraft(id) : skuOfLive(id)), video_list: Array.from({ length: spec.videos }, (_, i) => ({ vid: `v${i}` })) } });
    }
    throw new Error("URL lạ " + url);
  };
  return { st, fetchJson };
};

/** App giả: planOf(item) → { status, reason?, itemIdGoc?, bytes? }. Ghi lại các cụm đã hỏi. */
const fakeApp = (planOf) => {
  const asked = [];
  const videoPlan = async (shopId, items) => {
    asked.push({ shopId, items: plain(items) });
    return { ok: true, items: items.map((it) => ({ productId: it.productId, sku: it.sku, durationSec: 12, ...planOf(it) })) };
  };
  return { asked, videoPlan };
};
const READY = (it) => ({ status: "ready", reason: "", itemIdGoc: 500000 + it.productId, bytes: 1_000_000 });
const mkDeps = (w, videoPlan, extra = {}) => {
  const waits = [];
  return { waits, deps: { fetchJson: w.fetchJson, cds: "cds-abc", sleep: async (ms) => { waits.push(ms); }, random: () => 0, log: () => {}, videoPlan, ...extra } };
};

test("kế hoạch: phân nhóm — đang bán không SKU bỏ qua; bản nháp không đọc / không hỏi app; app skip + đã có video bỏ qua; còn lại là SẼ GẮN", async () => {
  const w = world({
    live: [{ id: 1, sku: "A1" }, { id: 2, sku: "" }, { id: 3, sku: "A3" }, { id: 4, sku: "A4" }],
    drafts: [{ id: 10, sku: "B10", flag: 31 }, { id: 11, sku: "B11", flag: 15 }, { id: 3, sku: "B3-trung-id-live", flag: 31 }, { id: 13, sku: "", flag: 31 }, { id: 14, sku: "B14", flag: 63 }, { id: 15, sku: "B15" }],
    infoOf: (id, isDraft) => ({ sku: undefined, videos: !isDraft && id === 4 ? 1 : 0 }),
  });
  const app = fakeApp((it) => (it.sku === "A3" ? { status: "skip", reason: "chưa có video trên ổ" } : READY(it)));
  const { deps } = mkDeps(w, app.videoPlan);
  const r = await core.prepareAttachVideo(deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(w.st.draftReads, 0);
  // chỉ ứng viên SP đang bán hợp lệ được hỏi app: A1, A3, A4
  assert.deepEqual(app.asked.map((a) => a.shopId), [7]);
  assert.deepEqual(app.asked[0].items, [
    { productId: 1, sku: "A1", kind: "live" }, { productId: 3, sku: "A3", kind: "live" }, { productId: 4, sku: "A4", kind: "live" },
  ]);
  const reasons = Object.fromEntries(r.plan.skipped.map((s) => [s.sku ?? `#${s.productId}`, s.reason]));
  assert.equal(reasons["#2"] ?? reasons[""], "không có SKU");
  assert.equal(reasons.A3, "chưa có video trên ổ");                                      // lý do app nêu, giữ nguyên
  assert.equal(reasons.A4, "đã có video");                                               // get_product_info có video_list (fallback vì mock chưa phục vụ need_optimized)
  assert.deepEqual(plain(r.plan.items.map((i) => [i.productId, i.sku, i.kind])), [[1, "A1", "live"]]);
  assert.deepEqual([r.plan.liveCount, r.plan.draftCount, r.plan.skipped.length, r.empty], [1, 0, 3, false]);
  assert.equal(r.plan.items[0].itemIdGoc, 500001);
  assert.deepEqual(plain(r.plan.skipReasons).map((g) => g.reason).sort(), ["chưa có video trên ổ", "không có SKU", "đã có video"].sort());
  assert.equal(w.st.infoCalls.every((c) => c.isDraft === false), true);
  assert.deepEqual(w.st.infoCalls.map((c) => [c.id, c.isDraft]), [[1, false], [4, false]]);
});

test("kế hoạch: tóm tắt 'Sẽ gắn video cho X SP đang bán của <shop> (shop_id N); bỏ qua Y' + lý do; kế hoạch rỗng không có 'Bấm Xác nhận'", async () => {
  const w = world({ live: [{ id: 1, sku: "A1" }, { id: 2, sku: "" }], drafts: [{ id: 10, sku: "B10", flag: 31 }, { id: 11, sku: "B11", flag: 0 }] });
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan).deps);
  const s = core.summarizeVideoPlan(r.plan);
  assert.equal(s.text.split("\n")[0], "Sẽ gắn video cho 1 SP đang bán của shopA (shop_id 7); bỏ qua 1.");
  assert.match(s.text, /Bỏ qua theo lý do: .*không có SKU ×1/);
  assert.doesNotMatch(s.text, /bản nháp|HIỂN THỊ/);
  assert.match(s.text, /Bấm Xác nhận để gắn video\.$/);
  assert.deepEqual([s.count, s.liveCount, s.draftCount, s.skippedCount, s.planId === r.plan.planId], [1, 1, 0, 1, true]);
  const none = await core.prepareAttachVideo(mkDeps(world({ live: [{ id: 1, sku: "" }] }), fakeApp(READY).videoPlan).deps);
  assert.equal(none.empty, true);
  const t = core.summarizeVideoPlan(none.plan).text;
  assert.match(t, /^Không có SP nào đủ điều kiện để gắn video của shopA \(shop_id 7\); bỏ qua 1\./);
  assert.doesNotMatch(t, /Bấm Xác nhận/);
  assert.deepEqual(core.videoSkipLines([{ productId: 2, sku: null, name: "SP không SKU", reason: "không có SKU" }, { productId: 3, sku: "A3", name: "", reason: "đã có video" }]), ["SP không SKU\tkhông có SKU", "A3\tđã có video"]);
});

test("kế hoạch: app không trả lời / từ chối → ok:false 'Chưa mở app Shopee Upload / sai cổng', KHÔNG gọi get_product_info; app thiếu kết quả / sai dạng / trạng thái lạ → bỏ qua kèm lý do (không bao giờ coi là sẵn sàng)", async () => {
  const w = world({ live: [{ id: 1, sku: "A1" }] });
  const down = await core.prepareAttachVideo(mkDeps(w, async () => ({ ok: false, kind: "unreachable", reason: "Chưa mở app Shopee Upload / sai cổng (127.0.0.1:17890)" })).deps);
  assert.deepEqual([down.ok, /Chưa mở app Shopee Upload \/ sai cổng/.test(down.error)], [false, true]);
  const thrown = await core.prepareAttachVideo(mkDeps(w, async () => { throw new Error("boom"); }).deps);
  assert.match(thrown.error, /không gọi được app Shopee Upload: boom/);
  const noReason = await core.prepareAttachVideo(mkDeps(w, async () => ({ ok: false })).deps);
  assert.match(noReason.error, /Chưa mở app Shopee Upload \/ sai cổng/);
  assert.equal(w.st.infoCalls.length, 0);
  const cases = [
    ["app không trả dòng nào", () => null, /app không trả kết quả cho SP này/],
    ["trạng thái lạ", () => ({ status: "maybe" }), /app trả trạng thái lạ \(maybe\)/],
    ["ready thiếu itemIdGoc", () => ({ status: "ready", bytes: 5 }), /sai dạng/],
    ["ready bytes 0", () => ({ status: "ready", itemIdGoc: 9, bytes: 0 }), /sai dạng/],
    ["ready bytes quá 30 MB", () => ({ status: "ready", itemIdGoc: 9, bytes: VIDEO.maxBytes + 1 }), /sai dạng/],
    ["skip không lý do", () => ({ status: "skip" }), /app bỏ qua \(không nêu lý do\)/],
  ];
  for (const [name, spec, want] of cases) {
    const w2 = world({ live: [{ id: 1, sku: "A1" }] });
    const app = { videoPlan: async (_s, items) => ({ ok: true, items: spec() === null ? [] : items.map((it) => ({ productId: it.productId, sku: it.sku, ...spec() })) }) };
    const r = await core.prepareAttachVideo(mkDeps(w2, app.videoPlan).deps);
    assert.equal(r.ok, true, name);
    assert.deepEqual([r.plan.items.length, r.plan.skipped.length], [0, 1], name);
    assert.match(r.plan.skipped[0].reason, want, name);
    assert.equal(w2.st.infoCalls.length, 0, name);                                          // chưa "ready" thì không đọc thông tin SP
  }
});

test("kế hoạch: hỏi app theo cụm 1000 dòng; get_product_info nghỉ 1–2 giây giữa các lần (không nghỉ trước lần đầu)", async () => {
  const live = Array.from({ length: 2300 }, (_, i) => ({ id: i + 1, sku: `S${i + 1}` }));
  const w = world({ live });
  const app = fakeApp((it) => (it.productId <= 3 ? READY(it) : { status: "skip", reason: "chưa có video trên ổ" }));
  const { deps, waits } = mkDeps(w, app.videoPlan);
  const r = await core.prepareAttachVideo(deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(app.asked.map((a) => a.items.length), [1000, 1000, 300]);
  assert.equal(r.plan.items.length, 3);
  const pauses = waits.filter((ms) => ms >= VIDEO.infoPauseMinMs && ms <= VIDEO.infoPauseMaxMs);
  assert.equal(pauses.length >= 2, true);
  assert.equal(w.st.infoCalls.length, 3);
  const w2 = world({ live: [{ id: 1, sku: "A" }, { id: 2, sku: "B" }, { id: 3, sku: "C" }] });
  const m = mkDeps(w2, fakeApp(READY).videoPlan, { random: () => 0.5 });
  await core.prepareAttachVideo(m.deps);
  assert.equal(m.waits.filter((ms) => ms === VIDEO.infoPauseMinMs + Math.floor(0.5 * 1001)).length, 2);       // 3 lần đọc → 2 lần nghỉ
});

test("kế hoạch: thiếu video_list / lỗi đọc SP → bỏ qua (không đoán là chưa có video); HTTP 429 → dừng cả kế hoạch; shop đổi giữa chừng → huỷ; không cookie → lỗi", async () => {
  const noList = await core.prepareAttachVideo(mkDeps(world({ live: [{ id: 1, sku: "A1" }], infoOf: () => "novideolist" }), fakeApp(READY).videoPlan).deps);
  assert.equal(noList.plan.items.length, 0);
  assert.match(noList.plan.skipped[0].reason, /không đọc được thông tin SP.*video_list/);
  const thrown = await core.prepareAttachVideo(mkDeps(world({ live: [{ id: 1, sku: "A1" }, { id: 2, sku: "A2" }], infoOf: (id) => (id === 1 ? "throw" : { sku: undefined, videos: 0 }) }), fakeApp(READY).videoPlan).deps);
  assert.deepEqual(plain([thrown.plan.items.map((i) => i.sku), thrown.plan.skipped.map((s) => s.sku)]), [["A2"], ["A1"]]);
  const limited = await core.prepareAttachVideo(mkDeps(world({ live: [{ id: 1, sku: "A1" }], infoOf: () => "429" }), fakeApp(READY).videoPlan).deps);
  assert.equal(limited.ok, false);
  assert.match(limited.error, /429/);
  const changed = await core.prepareAttachVideo(mkDeps(world({ live: [{ id: 1, sku: "A1" }], shopIds: [7, 8] }), fakeApp(READY).videoPlan).deps);
  assert.equal(changed.ok, false);
  assert.match(changed.error, /shop đã đổi giữa lượt/);
  const nocds = await core.prepareAttachVideo({ ...mkDeps(world(), fakeApp(READY).videoPlan).deps, cds: "" });
  assert.equal(nocds.ok, false);
});

test("kế hoạch: bấm Huỷ trong lúc đọc → { ok:false, cancelled:true }, không đọc thêm get_product_info nào", async () => {
  const w = world({ live: [{ id: 1, sku: "A1" }, { id: 2, sku: "A2" }, { id: 3, sku: "A3" }] });
  let cancelled = false;
  const { deps } = mkDeps(w, fakeApp(READY).videoPlan, { cancelled: () => cancelled, progress: (p) => { if (/Đang kiểm SP đã có video chưa: 1\//.test(p.text)) cancelled = true; } });
  const r = await core.prepareAttachVideo(deps);
  assert.deepEqual([r.ok, r.cancelled], [false, true]);
  assert.equal(w.st.infoCalls.length, 1);
});

test("SKU trùng: nhiều SP đang bán có CÙNG SKU → bỏ qua TẤT CẢ các SP đó 'SKU trùng nhiều SP trên shop', không hỏi app, không gắn cái nào; SKU duy nhất vẫn chạy; bản nháp không làm SKU đang bán thành trùng", async () => {
  const w = world({
    live: [{ id: 1, sku: "DUP1" }, { id: 2, sku: "DUP1" }, { id: 3, sku: "DUP2" }, { id: 4, sku: "OK4" }, { id: 5, sku: "DUP4" }, { id: 6, sku: "DUP2" }],
    drafts: [{ id: 10, sku: "DUP4", flag: 31 }, { id: 13, sku: "OK13", flag: 31 }],
  });
  const app = fakeApp(READY);
  const r = await core.prepareAttachVideo(mkDeps(w, app.videoPlan).deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(w.st.draftReads, 0);
  assert.deepEqual(plain(app.asked.flatMap((a) => a.items.map((i) => i.sku))).sort(), ["DUP4", "OK4"]);   // SP trùng SKU không được hỏi app; bản nháp không vào ứng viên
  assert.deepEqual(plain(r.plan.items.map((i) => i.sku)).sort(), ["DUP4", "OK4"]);
  const dups = r.plan.skipped.filter((s) => s.reason === "SKU trùng nhiều SP trên shop");
  assert.deepEqual(plain(dups.map((s) => [s.productId, s.sku, s.kind])).sort((a, b) => a[0] - b[0]), [
    [1, "DUP1", "live"], [2, "DUP1", "live"], [3, "DUP2", "live"], [6, "DUP2", "live"]]);
  assert.equal(core.VIDEO_DUP_SKU_REASON, "SKU trùng nhiều SP trên shop");
  assert.deepEqual(w.st.infoCalls.map((c) => c.id).sort((a, b) => a - b), [4, 5]);                                 // cũng không đọc thông tin SP của các SP trùng SKU
  assert.match(core.summarizeVideoPlan(r.plan).text, /SKU trùng nhiều SP trên shop ×4/);
});

test("isVideoJob + URL trang sửa: live /portal/product/<id>, bản nháp /portal/product/unpublished/<id>; chỉ cùng origin, bỏ query và dấu / cuối; trang khác không khớp", () => {
  const live = { productId: 46522, sku: "B1", kind: "live", itemIdGoc: 9, bytes: 10 };
  const draft = { ...live, productId: 99, kind: "draft" };
  assert.equal(core.videoEditUrl(live), "https://banhang.shopee.vn/portal/product/46522");
  assert.equal(core.videoEditUrl(draft), "https://banhang.shopee.vn/portal/product/unpublished/99");
  assert.equal(core.videoUrlMatches(live, "https://banhang.shopee.vn/portal/product/46522?x=1#y"), true);
  assert.equal(core.videoUrlMatches(live, "https://banhang.shopee.vn/portal/product/46522/"), true);
  for (const bad of ["https://banhang.shopee.vn/portal/product/46523", "https://banhang.shopee.vn/portal/product/unpublished/46522", "https://banhang.shopee.vn/portal/product/list/all",
    "https://evil.example/portal/product/46522", "http://banhang.shopee.vn/portal/product/46522", "không phải url", ""]) assert.equal(core.videoUrlMatches(live, bad), false, bad);
  assert.equal(core.videoUrlMatches(draft, "https://banhang.shopee.vn/portal/product/unpublished/99"), true);
  assert.equal(core.videoUrlMatches(draft, "https://banhang.shopee.vn/portal/product/99"), false);
  assert.equal(core.isVideoListUrl("https://banhang.shopee.vn/portal/product/list/all"), true);
  assert.equal(core.isVideoListUrl("https://banhang.shopee.vn/portal/product/46522"), false);
  assert.equal(core.isVideoJob(live), true);
  for (const bad of [{ ...live, sku: " " }, { ...live, kind: "hidden" }, { ...live, itemIdGoc: "9" }, { ...live, bytes: 0 }, { ...live, bytes: VIDEO.maxBytes + 1 }, { ...live, productId: -1 }, null, "x"]) assert.equal(core.isVideoJob(bad), false, JSON.stringify(bad));
});

// ══ Một bước một SP trên DOM giả ════════════════════════════════════════════════════════════════════════════════════════════════════

const makeClock = () => {
  const c = { t: 1_000_000 };
  c.now = () => c.t;
  c.sleep = async (ms) => { c.t += ms; };
  return c;
};
class FakeFile { constructor(parts, name, opts) { this.parts = parts; this.name = name; this.type = opts?.type; } }
class FakeDataTransfer { constructor() { this.files = []; this.items = { add: (f) => { this.files = [f]; } }; } }
class FakeEvent { constructor(type, init) { this.type = type; this.bubbles = init?.bubbles === true; } }

/**
 * Trang sửa SP giả, trạng thái theo đồng hồ giả. Tuỳ chọn (null = không bao giờ): inputAfter (ms sau khi bắt đầu mới có ô video), modalDelay (sau khi gán file), processMs (sau khi bấm Xác nhận
 * ở hộp), saveReadyMs (sau khi xử lý xong nút lưu mới bật), emit (tin cầu nối khi bấm nút lưu hoặc null = không có response), existing (khối đã có video), pageSku, videoAppearsAfterSave.
 */
const makePage = (clk, kind, o = {}) => {
  const opt = { inputAfter: 0, modalDelay: 1000, processMs: 5000, saveReadyMs: 0, emit: { path: "/api/v3/product/update_product_info", status: 200, code: 0, productId: null }, existing: false, videoAppearsAfterSave: true, uploadError: null, ...o };
  const t0 = clk.t;
  const s = { log: [], infoCalls: [], events: [], seq: 0, saved: false, assigned: null, changeEvent: null, modalAt: null, confirmedAt: null };
  const visible = () => [{}];
  const el = (extra) => Object.defineProperties({ disabled: false, textContent: "", getClientRects: visible, getAttribute: () => null }, Object.getOwnPropertyDescriptors(extra));   // giữ cả getter (disabled theo đồng hồ giả)
  const input = el({ files: null, dispatchEvent: (e) => { s.log.push("change"); s.changeEvent = e; if (opt.modalDelay !== null) s.modalAt = clk.t + opt.modalDelay; } });
  const modalOpen = () => s.modalAt !== null && clk.t >= s.modalAt && s.confirmedAt === null;
  const done = () => opt.existing || (s.confirmedAt !== null && opt.processMs !== null && clk.t >= s.confirmedAt + opt.processMs);
  // confirmReadyMs: nút "Xác nhận" của hộp còn disabled chừng này ms sau khi hộp hiện (null = không bao giờ bật); modalWarn: chữ cảnh báo trong hộp
  const confirmBtn = el({ textContent: " Xác nhận ", className: "eds-button eds-button--primary", get disabled() { return opt.confirmReadyMs === null || clk.t < (s.modalAt ?? 0) + (opt.confirmReadyMs ?? 0); }, click: () => { s.log.push("modal-confirm"); s.confirmedAt = clk.t; } });
  const cancelBtn = el({ textContent: "Huỷ", click: () => s.log.push("WRONG:modal-cancel") });
  const modalLeaves = () => [el({ textContent: "Chỉnh sửa Video" }), el({ textContent: "Kéo để chọn cắt video, thời lượng tối đa 60 giây" }), ...(opt.modalWarn ? [el({ textContent: opt.modalWarn })] : []), cancelBtn, confirmBtn];
  const modal = el({ textContent: "Chỉnh sửa Video  Xác nhận Huỷ", querySelectorAll: (sel) => (sel === VIDEO_UI.modalConfirm ? [confirmBtn] : sel === "*" ? modalLeaves() : [cancelBtn, confirmBtn]) });
  const outsideConfirm = el({ textContent: "Xác nhận", click: () => s.log.push("WRONG:outside-confirm") });       // "Xác nhận" ở chỗ khác của trang
  const saveReady = () => done() && opt.saveReadyMs !== null && clk.t >= (s.confirmedAt ?? t0) + (opt.processMs ?? 0) + opt.saveReadyMs;
  const mkSave = (label, right) => el({
    textContent: label,
    get disabled() { return !(opt.existing ? true : saveReady()); },
    click: () => {
      s.log.push(`${right ? "" : "WRONG:"}click:${label}`);
      s.clickAt ??= clk.t;
      if (right) {
        s.saved = true;
        for (const em of [opt.emit ?? []].flat()) s.events.push({ ...em, seq: ++s.seq });                // emit: một tin, mảng tin, hoặc null (không có response)
      }
    },
  });
  const updateBtn = mkSave("Cập nhật", kind === "live");
  const showBtn = mkSave("Hiển thị", kind === "draft");
  const hiddenBtn = el({ textContent: kind === "live" ? "Hiển thị" : "Cập nhật", getClientRects: () => [], click: () => s.log.push("WRONG:hidden-btn") });
  const saveHide = el({ textContent: "Lưu & Ẩn", click: () => s.log.push("WRONG:luu-an") });
  const durationEl = el({ textContent: " 00:18 " });
  const progressParent = { parentElement: null, tag: "parent" };
  const progressEl = el({ textContent: "", tagName: "DIV", className: "progress-bar  big", parentElement: progressParent });
  const block = {
    // blockExtra(t): chữ thêm vào khối video theo đồng hồ giả (vd "Đang xử lý" còn sót cạnh thời lượng, "45%"); progressAt(t): có phần tử tiến độ / lớp phủ đang hiện không.
    get textContent() { return (done() ? "00:18" : s.confirmedAt !== null ? "Đang xử lý" : "Thêm video") + (opt.blockExtra ? ` ${opt.blockExtra(clk.t, s)}` : ""); },
    querySelector: (sel) => (sel === ".video-duration" && done() ? durationEl : null),
    querySelectorAll: (sel) => (opt.progressAt && VIDEO_UI.busySelectors.includes(sel) && opt.progressAt(clk.t, s) ? [progressEl] : []),
  };
  const errEl = el({ textContent: opt.uploadErrorText ?? "Video không hợp lệ" });                 // uploadErrorText: chữ trong phần tử `.video-manager [class*=error]` (mặc định = lỗi thật)
  const document = {
    querySelector: (sel) => {
      if (sel === VIDEO_UI.input) return opt.inputAfter !== null && clk.t - t0 >= opt.inputAfter ? input : null;
      if (sel === VIDEO_UI.block) return block;
      if (sel === VIDEO_UI.duration) return done() ? durationEl : null;
      return null;
    },
    querySelectorAll: (sel) => {
      if (sel === VIDEO_UI.modal) return modalOpen() ? [modal] : [];
      if (sel === "button") return [outsideConfirm, hiddenBtn, saveHide, kind === "live" ? showBtn : updateBtn, kind === "live" ? updateBtn : showBtn];
      if (VIDEO_UI.errorSelectors.includes(sel)) return opt.uploadError !== null && s.confirmedAt !== null && !done() && sel === VIDEO_UI.errorSelectors[0] ? [errEl] : [];
      return [];
    },
  };
  const events = { mark: () => s.seq, since: (m) => s.events.filter((e) => e.seq > m) };
  const job = { productId: 777, sku: "B77", kind, itemIdGoc: 5, bytes: 1234, shopId: 7 };
  const deps = {
    ui: core.makeVideoUi({ document, DataTransfer: FakeDataTransfer, File: FakeFile, Event: FakeEvent, getComputedStyle: o.style }), events, sleep: clk.sleep, now: clk.now,
    log: (l) => s.log.push(`log:${l}`), progress: () => {},
    readShop: async () => (o.shopNow ?? 7),
    getInfo: async (id, isDraft) => { s.infoCalls.push([id, isDraft]); return { sku: o.pageSku ?? job.sku, videoCount: o.infoVideos ?? (s.saved && opt.videoAppearsAfterSave ? 1 : 0) }; },
    fetchVideo: async () => { s.log.push("fetch-video"); return new Uint8Array(job.bytes); },
    onPhase: async (p) => { s.log.push(`phase:${p}`); return { ok: true }; },
    getUrl: () => (o.urlAt ? o.urlAt(clk.t, s) : core.videoEditUrl(job)),
    onSaved: async (pid) => { s.log.push(`saved:${pid}`); },
    ...(o.deps ?? {}),
  };
  const origAssign = deps.ui.assignFile;
  deps.ui.assignFile = (inp, bytes, name) => { s.log.push("assign"); s.assigned = { name, len: bytes.length }; origAssign(inp, bytes, name); };
  return { s, deps, job, opt, input };
};
const runStep = async (kind, o) => {
  const clk = makeClock();
  const p = makePage(clk, kind, o);
  const t0 = clk.t;
  const r = await core.attachVideoStep(p.deps, p.job);
  return { r, ...p, elapsed: clk.t - t0 };
};

test("bước một SP: ĐÚNG THỨ TỰ tải video → gán file → hộp Chỉnh sửa Video → Xác nhận → chờ xử lý → báo 'saving' → bấm nút lưu → tin cầu nối code 0 → kiểm video; SP đang bán bấm 'Cập nhật' (không động tới 'Hiển thị' ẩn / 'Lưu & Ẩn' / 'Xác nhận' ngoài hộp)", async () => {
  const x = await runStep("live");
  assert.equal(x.r.status, "attached", x.r.reason);
  assert.deepEqual([x.r.status, x.r.productId], ["attached", 777]);                         // SP đang bán, response không có product_id → dùng id của chính SP
  assert.deepEqual(x.s.log.filter((l) => !l.startsWith("log:")), ["fetch-video", "assign", "change", "modal-confirm", "phase:saving", "click:Cập nhật", "saved:777"]);
  assert.equal(x.s.log.some((l) => l.startsWith("WRONG")), false, x.s.log.join(" | "));
  assert.deepEqual(x.s.assigned, { name: "B77.mp4", len: 1234 });                          // tên file theo SKU
  assert.equal(x.s.changeEvent.type, "change");
  assert.equal(x.s.changeEvent.bubbles, true);
  assert.deepEqual(x.s.infoCalls.map((c) => c[1]), [false, false]);                         // kiểm đầu bước (is_draft=false cho SP đang bán) + kiểm sau lưu (luôn false)
  assert.ok(x.s.log.some((l) => l.startsWith("log:gắn video lưu: POST /api/v3/product/update_product_info HTTP 200 code 0")), "log path response lưu");
});

test("bước một SP: BẢN NHÁP bấm 'Hiển thị' (không bấm 'Cập nhật'); response có product_id MỚI thì kiểm video bằng id đó với is_draft=false; thiếu product_id ở bản nháp → lỗi, không đoán", async () => {
  const x = await runStep("draft", { emit: { path: "/api/v3/product/publish_x", status: 200, code: 0, productId: 46522326147 } });
  assert.deepEqual([x.r.status, x.r.productId], ["attached", 46522326147]);
  assert.deepEqual(x.s.log.filter((l) => l.startsWith("click:") || l.startsWith("WRONG")), ["click:Hiển thị"]);
  assert.deepEqual(x.s.infoCalls, [[777, true], [46522326147, false]]);                    // đầu bước: bản nháp (is_draft=true) rồi kiểm sau lưu theo id mới
  // response không có product_id: thử kiểm lại theo id đang làm (job.productId) với is_draft=false — không đoán id khác
  const noId = await runStep("draft");
  assert.deepEqual([noId.r.status, noId.r.productId], ["attached", 777]);
  assert.deepEqual(noId.s.infoCalls, [[777, true], [777, false]]);
  // và kiểm lại không thấy video → KHÔNG kết luận được (id nháp có thể không còn): "chưa xác minh" trung tính, không phải lỗi
  const noIdGap = await runStep("draft", { videoAppearsAfterSave: false });
  assert.deepEqual([noIdGap.r.status, noIdGap.r.reason, noIdGap.r.clicked], ["unverified", core.VIDEO_UNVERIFIED_REASON, true]);
  assert.equal(noIdGap.s.infoCalls.length, 1 + VIDEO.verifyTries);
  // response CÓ product_id mới mà video vẫn không thấy → giữ như cũ: lỗi (có bằng chứng: SP mới đã tạo mà không có video)
  const withIdGap = await runStep("draft", { emit: { path: "/api/v3/product/publish_x", status: 200, code: 0, productId: 4444 }, videoAppearsAfterSave: false });
  assert.deepEqual([withIdGap.r.status, withIdGap.r.reason], ["failed", "đã lưu nhưng chưa thấy video"]);
});

test("đã có video thì KHÔNG gán file: get_product_info có video_list / DOM đã có video → bỏ qua 'đã có video', không tải video, không bấm gì; SKU trên trang lệch kế hoạch → bỏ qua, không gán", async () => {
  for (const [name, o] of [["get_product_info", { infoVideos: 1 }], ["DOM", { existing: true }]]) {
    const x = await runStep("live", o);
    assert.deepEqual([x.r.status, x.r.reason], ["skipped", "đã có video"], name);
    assert.deepEqual(x.s.log.filter((l) => !l.startsWith("log:")), [], name);                // không fetch-video / assign / click
  }
  const skuX = await runStep("live", { pageSku: "B99" });
  assert.equal(skuX.r.status, "skipped");
  assert.match(skuX.r.reason, /SKU trên Shopee \(B99\) khác kế hoạch \(B77\)/);
  assert.deepEqual(skuX.s.log.filter((l) => !l.startsWith("log:")), []);
  const emptySku = await runStep("live", { pageSku: "" });
  assert.match(emptySku.r.reason, /SKU trên Shopee \(trống\)/);
  const shop = await runStep("live", { shopNow: 8 });
  assert.deepEqual([shop.r.status, shop.r.shopChanged], ["failed", true]);
  assert.match(shop.r.reason, /shop đã đổi giữa lượt/);
  assert.deepEqual(shop.s.log.filter((l) => !l.startsWith("log:")), []);
  const nobridge = await runStep("live", { deps: { bridgePing: async () => false } });
  assert.equal(nobridge.r.status, "failed");
  assert.equal(nobridge.r.reason, core.BRIDGE_MISSING_MSG);
  assert.deepEqual(nobridge.s.log.filter((l) => !l.startsWith("log:")), []);
});

test("timeout từng bước ra ĐÚNG lý do: không ô video 45 giây; không hộp Chỉnh sửa Video 20 giây; chưa xử lý xong 180 giây; nút lưu không bật 30 giây; không response lưu 60 giây", async () => {
  const noInput = await runStep("live", { inputAfter: null });
  assert.match(noInput.r.reason, /không thấy ô video sau 45 giây/);
  assert.ok(noInput.elapsed >= 45_000 && noInput.elapsed < 46_000, String(noInput.elapsed));
  assert.deepEqual(noInput.s.log.filter((l) => !l.startsWith("log:")), []);

  const noModal = await runStep("live", { modalDelay: null });
  assert.match(noModal.r.reason, /không thấy hộp "Chỉnh sửa Video" sau 20 giây/);
  assert.ok(noModal.elapsed >= 20_000 && noModal.elapsed < 21_000, String(noModal.elapsed));
  assert.deepEqual(noModal.s.log.filter((l) => !l.startsWith("log:")), ["fetch-video", "assign", "change"]);

  const stuck = await runStep("live", { processMs: null });
  assert.match(stuck.r.reason, /video chưa xử lý xong sau 180 giây/);
  assert.ok(stuck.elapsed >= 180_000 && stuck.elapsed < 190_000, String(stuck.elapsed));
  assert.equal(stuck.s.log.some((l) => l.startsWith("click:")), false);                    // chưa xử lý xong thì không bấm lưu

  const noBtn = await runStep("live", { saveReadyMs: null });
  assert.match(noBtn.r.reason, /không thấy nút "Cập nhật" \(hiện và bật\) sau 30 giây/);
  assert.equal(noBtn.s.log.includes("phase:saving"), false);
  const noBtnDraft = await runStep("draft", { saveReadyMs: null });
  assert.match(noBtnDraft.r.reason, /không thấy nút "Hiển thị"/);

  const noResp = await runStep("live", { emit: null });
  assert.match(noResp.r.reason, /^không thấy response lưu — xem console /);
  assert.match(noResp.r.reason, /đã chờ 60 giây/);
  assert.equal(noResp.r.noSaveResponse, undefined);                                         // SP đang bán: lỗi tính bình thường (path update_product_info đã biết)
  assert.equal(noResp.r.clicked, true);
  assert.ok(noResp.elapsed >= 60_000, String(noResp.elapsed));
  assert.deepEqual(noResp.s.log.filter((l) => l.startsWith("phase:") || l.startsWith("click:")), ["phase:saving", "click:Cập nhật"]);
  assert.equal(noResp.s.infoCalls.length, 1);                                               // không có response → không "kiểm sau lưu"
});

test("nút 'Xác nhận' trong hộp còn disabled 5 giây rồi bật → chờ, bấm ĐÚNG 1 lần, bước chạy tiếp tới lưu; không bấm lúc còn disabled", async () => {
  const x = await runStep("live", { confirmReadyMs: 5000 });
  assert.equal(x.r.status, "attached", x.r.reason);
  assert.equal(x.s.log.filter((l) => l === "modal-confirm").length, 1);
  assert.ok(x.s.confirmedAt - x.s.modalAt >= 5000, "bấm trước khi nút bật");
  assert.equal(x.s.log.some((l) => l.startsWith("WRONG:")), false);
});

test("nút 'Xác nhận' không bao giờ bật → failed sau 30 giây, KHÔNG bấm, lý do kèm danh sách nút (chữ / tắt / class) + chữ cảnh báo trong hộp (bỏ tiêu đề và gợi ý kéo cắt), log đủ chi tiết", async () => {
  const x = await runStep("live", { confirmReadyMs: null, modalWarn: "Video quá dài, tối đa 60 giây" });
  assert.equal(x.r.status, "failed");
  assert.match(x.r.reason, /không bấm được nút "Xác nhận" trong hộp "Chỉnh sửa Video" sau 30 giây/);
  assert.match(x.r.reason, /"Xác nhận"\[tắt]\{eds-button eds-button--primary\}/);
  assert.match(x.r.reason, /"Huỷ"/);
  assert.match(x.r.reason, /Video quá dài, tối đa 60 giây/);
  assert.equal(x.r.reason.includes("Kéo để chọn"), false);
  assert.ok(x.elapsed >= 30_000 + 1000 && x.elapsed < 33_000, String(x.elapsed));
  assert.equal(x.s.log.includes("modal-confirm"), false);
  assert.ok(x.s.log.some((l) => l.startsWith("log:") && l.includes("Xác nhận") && l.includes("Video quá dài")));
});

test("không thấy nút lưu → lý do liệt kê nút đang hiện (chữ + [tắt]; bỏ nút ẩn), log đủ; nhãn vẫn theo loại SP (nháp 'Hiển thị', đang bán 'Cập nhật')", async () => {
  const live = await runStep("live", { saveReadyMs: null });
  assert.match(live.r.reason, /không thấy nút "Cập nhật" \(hiện và bật\) sau 30 giây — nút đang hiện ở toàn trang/);
  assert.match(live.r.reason, /"Cập nhật"\[tắt]/);
  assert.match(live.r.reason, /"Xác nhận"/);
  assert.match(live.r.reason, /ô "Điều khoản": không thấy ô; nút chính: .*"Hiển thị"\[ẩn\].*"Hiển thị"\[tắt\].*; lỗi đỏ: \(không\)/);
  assert.equal(live.r.reason.length < 700, true, String(live.r.reason.length));
  assert.ok(live.s.log.some((l) => l.startsWith("log:") && l.includes("nút đang hiện") && l.includes("Lưu & Ẩn")));
  const draft = await runStep("draft", { saveReadyMs: null });
  assert.match(draft.r.reason, /không thấy nút "Hiển thị" \(hiện và bật\) sau 30 giây — nút đang hiện .*"Hiển thị"\[tắt]/);
});

test("thông báo lỗi khi Shopee xử lý video (đỏ, kéo dài ≥ 3 giây) → SP lỗi kèm chữ lỗi, KHÔNG bấm lưu", async () => {
  const x = await runStep("live", { uploadError: "x", processMs: 60_000 });
  assert.equal(x.r.status, "failed");
  assert.match(x.r.reason, /Shopee báo lỗi khi tải video: Video không hợp lệ/);
  assert.equal(x.s.log.some((l) => l.startsWith("click:")), false);
});

test("DƯƠNG TÍNH GIẢ 'Đang xử lý' & phần trăm tiến độ ('0%', '40%', '100%'): phần tử `.video-manager .xxx-error` (class chứa 'error') mang chữ tiến độ suốt lúc xử lý (> 3 giây ân hạn) KHÔNG phải lỗi → chờ xử lý xong rồi vẫn bấm lưu; chữ lỗi thật ở cùng phần tử vẫn làm SP lỗi kèm đúng chữ đó", async () => {
  for (const progressText of ["Đang xử lý", "0%", "8%", "40%", "100%", "99.5%", "99,5 %"]) {
    const fp = await runStep("live", { uploadError: "x", uploadErrorText: progressText, processMs: 20_000 });
    assert.equal(fp.r.status, "attached", `${progressText}: ${fp.r.reason}`);
    assert.ok(fp.s.log.includes("click:Cập nhật"), fp.s.log.join(" | "));
    assert.ok(fp.elapsed >= 20_000, String(fp.elapsed));                                        // đã chờ hết thời gian xử lý, không bỏ cuộc sau 3 giây
  }
  for (const errText of ["Tải lên thất bại", "Lỗi tải lên (100%)", "Video quá dài"]) {
    const real = await runStep("live", { uploadError: "x", uploadErrorText: errText, processMs: 60_000 });
    assert.equal(real.r.status, "failed", errText);
    assert.ok(real.r.reason.includes(`Shopee báo lỗi khi tải video: ${errText}`), real.r.reason);
    assert.equal(real.s.log.some((l) => l.startsWith("click:")), false, errText);
  }
});

test("xác nhận kết quả bằng tin của cầu nối: code ≠ 0 / HTTP ≠ 200 là LỖI (không kiểm video); không có tin là lỗi; response tốt nhưng video_list vẫn rỗng → 'đã lưu nhưng chưa thấy video'", async () => {
  const bad = await runStep("live", { emit: { path: "/api/v3/product/update_product_info", status: 200, code: 1000100, productId: null } });
  assert.equal(bad.r.status, "failed");
  assert.match(bad.r.reason, /lưu không thành công: Shopee trả HTTP 200, code 1000100 \(\/api\/v3\/product\/update_product_info\)/);
  assert.equal(bad.r.clicked, true);
  assert.equal(bad.s.infoCalls.length, 1);                                                 // không kiểm video sau lưu khi lưu lỗi
  assert.equal(bad.s.log.some((l) => l.startsWith("saved:")), false);
  const http = await runStep("live", { emit: { path: "/api/v3/product/update_product_info", status: 500, code: null, productId: null } });
  assert.match(http.r.reason, /HTTP 500/);
  const gap = await runStep("live", { videoAppearsAfterSave: false });
  assert.equal(gap.r.status, "failed");
  assert.equal(gap.r.reason, "đã lưu nhưng chưa thấy video");
  assert.equal(gap.s.infoCalls.length, 1 + VIDEO.verifyTries);                              // kiểm lại tối đa verifyTries lần
  // response tốt đến cùng lúc với một tin lỗi lặt vặt (POST khác của trang): tin tốt thắng, get_product_info vẫn là chốt cuối
  const clk = makeClock();
  const p = makePage(clk, "live");
  const origClick = p.deps.ui.click;
  p.deps.ui.click = (b) => { p.s.events.push({ path: "/api/v3/product/other", status: 200, code: 5, productId: null, seq: ++p.s.seq }); origClick(b); };
  const mixed = await core.attachVideoStep(p.deps, p.job);
  assert.equal(mixed.status, "attached");
});

test("verifyVideoSaved: không có product_id → lỗi; lỗi đọc → thử lại rồi báo; thấy video ở lần sau → attached", async () => {
  let n = 0;
  const calls = [];
  const sleeps = [];
  const deps = { sleep: async (ms) => { sleeps.push(ms); }, getInfo: async (id, isDraft) => { calls.push([id, isDraft]); n++; if (n === 1) throw new Error("mạng"); return { sku: "x", videoCount: n === 2 ? 0 : 1 }; } };
  assert.deepEqual(plain(await core.verifyVideoSaved(deps, 55)), { status: "attached", productId: 55 });
  assert.deepEqual(calls, [[55, false], [55, false], [55, false]]);
  assert.deepEqual(sleeps, [VIDEO.verifyGapMs, VIDEO.verifyGapMs]);
  assert.match((await core.verifyVideoSaved(deps, null)).reason, /không có product_id/);
  const errOnly = await core.verifyVideoSaved({ sleep: async () => {}, getInfo: async () => { throw new Error("HTTP 500"); } }, 5);
  assert.match(errOnly.reason, /đã lưu nhưng không đọc lại được SP để kiểm video: HTTP 500/);
});

test("makeVideoUi trên DOM giả: nút lưu theo ĐÚNG chữ, phải hiện và không disabled; 'Xác nhận' chỉ bấm TRONG hộp; không có nút thì false / null", () => {
  const clk = makeClock();
  const p = makePage(clk, "live");
  const ui = p.deps.ui;
  assert.equal(ui.findButton("Cập nhật"), null);                                           // chưa xử lý xong → nút disabled
  assert.equal(ui.confirmModal({ querySelectorAll: () => [] }), false);
  p.s.confirmedAt = clk.t - 10_000;                                                         // xử lý xong
  const btn = ui.findButton("Cập nhật");
  assert.equal(btn.textContent, "Cập nhật");
  assert.equal(ui.findButton("Hiển thị").getClientRects().length, 1, "nút 'Hiển thị' ẩn đứng trước trong DOM — phải bị bỏ qua");
  assert.equal(ui.findButton("cập nhật"), null);                                           // đúng chữ, không gần đúng
  assert.equal(ui.hasVideo(), true);
  assert.equal(ui.duration(), "00:18");
  assert.equal(ui.processing(), false);
});

// ══ Cầu nối: tin 'evt' và nghe cửa sổ ═════════════════════════════════════════════════════════════════════════════════════════════

test("parseBridgeEvent: chỉ nhận { path, status, code, product_id } của /api/… (path nút 'Hiển thị' bản nháp chưa biết nên nghe rộng) trừ path chứa /get_ /search_ /check_; bỏ qua tag / kind lạ, path ngoài /api/, trường lạ bị cắt", () => {
  const good = { tag: core.BRIDGE_TAG, kind: "evt", path: "/api/v3/product/update_product_info", status: 200, code: 0, product_id: 46522326147 };
  assert.deepEqual(plain(core.parseBridgeEvent(good)), { path: "/api/v3/product/update_product_info", status: 200, code: 0, productId: 46522326147 });
  assert.equal(core.parseBridgeEvent({ ...good, path: "/api/tool/mass_product/publish_product/" }).path, "/api/tool/mass_product/publish_product/");   // nghe rộng (path nút Hiển thị chưa biết)
  assert.equal(core.parseBridgeEvent({ ...good, path: "/api/v3/other/update" }).path, "/api/v3/other/update");
  assert.deepEqual(plain(core.parseBridgeEvent({ ...good, cookie: "SECRET", body: "x", headers: { a: 1 } })), { path: good.path, status: 200, code: 0, productId: 46522326147 });   // trường lạ không lọt
  assert.deepEqual(plain(core.parseBridgeEvent({ ...good, code: "0", status: "200", product_id: "5" })), { path: good.path, status: null, code: null, productId: null });
  for (const bad of [{ ...good, path: "/api/v3/product/get_product_info" }, { ...good, path: "/api/v3/product/get_x" }, { ...good, path: "/api/v3/other/search_x" }, { ...good, path: "/api/v3/other/check_x" },
    { ...good, path: "/shopee/api/v3/product/update_product_info" }, { ...good, path: "/portal/product/1" }, { ...good, path: "/api/v3/product/" + "x".repeat(300) }, { ...good, kind: "res" }, { ...good, tag: "khac" }, { ...good, path: 5 }, null, "x", []]) assert.equal(core.parseBridgeEvent(bad), null, JSON.stringify(bad)?.slice(0, 60));
});

test("makeBridgeEventLog: bật cầu nối (watch on) khi tạo, tắt khi dispose; chỉ nhận tin từ chính cửa sổ cùng origin; mark / since theo thứ tự", () => {
  const ls = new Set();
  const out = [];
  const win = { location: { origin: "https://banhang.shopee.vn" }, addEventListener: (t, f) => ls.add(f), removeEventListener: (t, f) => ls.delete(f), postMessage: (d, o) => out.push([d, o]) };
  const log = core.makeBridgeEventLog(win);
  assert.deepEqual(out.map((x) => [x[0].kind, x[0].on, x[1]]), [["watch", true, "https://banhang.shopee.vn"]]);
  const deliver = (data, source = win, origin = "https://banhang.shopee.vn") => { for (const f of [...ls]) f({ source, origin, data }); };
  const evt = (code) => ({ tag: core.BRIDGE_TAG, kind: "evt", path: "/api/v3/product/update_product_info", status: 200, code, product_id: 1 });
  deliver(evt(0), {});                                                                         // cửa sổ khác
  deliver(evt(0), win, "https://evil.example");                                               // origin khác
  assert.equal(log.since(0).length, 0);
  const m = log.mark();
  deliver(evt(0));
  deliver({ ...evt(0), path: "/api/v3/product/get_product_info" });
  deliver(evt(7));
  assert.deepEqual(plain(log.since(m)).map((e) => [e.code, e.seq]), [[0, 1], [7, 2]]);
  assert.deepEqual(plain(log.since(1)).map((e) => e.code), [7]);
  log.dispose();
  assert.equal(ls.size, 0);
  assert.deepEqual(out.map((x) => x[0].on), [true, false]);
});

// ══ Chuyển bytes theo mẩu ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

test("base64: mã hoá / giải mã khớp Buffer cho mọi độ dài lẻ; sai dạng thì ném", () => {
  for (const n of [0, 1, 2, 3, 4, 5, 255, 256, 1000]) {
    const a = new Uint8Array(n).map((_, i) => (i * 37 + 11) & 255);
    assert.equal(core.bytesToBase64(a), Buffer.from(a).toString("base64"), String(n));
    same(core.base64ToBytes(core.bytesToBase64(a)), a);
  }
  for (const bad of ["abc", "ab=c", "a b=", "@@@@", 5, null]) assert.throws(() => core.base64ToBytes(bad), /base64/, String(bad));
});

test("chuyển bytes video background → content theo mẩu ≤ 1 MB: ghép lại đúng từng byte; thiếu / sai cỡ / mẩu quá lớn → ném", async () => {
  const total = 2 * VIDEO.chunkBytes + 12345;
  const src = new Uint8Array(total).map((_, i) => (i * 131 + (i >> 8)) & 255);
  const asked = [];
  const bg = (over = {}) => async (msg) => {
    asked.push(msg);
    if (msg.type === "SELLER_VIDEO_FILE_INFO") return { ok: true, bytes: total, chunks: core.chunkCount(total), ...over.info };
    const n = msg.n;
    const part = src.subarray(n * VIDEO.chunkBytes, (n + 1) * VIDEO.chunkBytes);
    return over.chunk ? over.chunk(n, part) : { ok: true, data: core.bytesToBase64(part) };
  };
  const out = await core.downloadVideoBytes(bg(), 3, total);
  same(out, src);
  assert.deepEqual(asked.map((m) => [m.type, m.index, m.n]), [["SELLER_VIDEO_FILE_INFO", 3, undefined], ["SELLER_VIDEO_FILE_CHUNK", 3, 0], ["SELLER_VIDEO_FILE_CHUNK", 3, 1], ["SELLER_VIDEO_FILE_CHUNK", 3, 2]]);
  assert.equal(core.chunkCount(VIDEO.chunkBytes), 1);
  assert.equal(core.chunkCount(VIDEO.chunkBytes + 1), 2);
  await assert.rejects(() => core.downloadVideoBytes(bg({ info: { bytes: total - 1 } }), 0, total), /kế hoạch/);
  await assert.rejects(() => core.downloadVideoBytes(bg({ info: { chunks: 99 } }), 0, total), /kế hoạch/);
  await assert.rejects(() => core.downloadVideoBytes(bg({ info: { ok: false, reason: "app đóng" } }), 0, total), /app đóng/);
  await assert.rejects(() => core.downloadVideoBytes(bg({ chunk: (n, p) => (n === 1 ? { ok: false, reason: "mất mẩu 2" } : { ok: true, data: core.bytesToBase64(p) }) }), 0, total), /mất mẩu 2/);
  await assert.rejects(() => core.downloadVideoBytes(bg({ chunk: (n, p) => ({ ok: true, data: core.bytesToBase64(n === 0 ? p.subarray(0, 10) : p) }) }), 0, total), /ghép mẩu/);   // mẩu ngắn → tổng sai
  await assert.rejects(() => core.downloadVideoBytes(bg({ chunk: () => ({ ok: true, data: core.bytesToBase64(new Uint8Array(VIDEO.chunkBytes + 1)) }) }), 0, total), /lớn hơn/);
  await assert.rejects(() => core.downloadVideoBytes(async () => undefined, 0, total), /không lấy được thông tin file/);
});

// ══ Báo cáo ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════════════════════

test("buildVideoReport: 'Đã gắn X, lỗi Y, bỏ qua Z' (bỏ qua = lúc lập kế hoạch + lúc chạy), danh sách lỗi (SKU + lý do) cắt 10 dòng, dòng chép đủ; lý do dừng + chưa làm", () => {
  const run = {
    jobs: Array.from({ length: 20 }, (_, i) => ({ sku: `B${i}` })),
    results: [
      { index: 0, sku: "B0", kind: "live", status: "attached", reason: null },
      ...Array.from({ length: 12 }, (_, i) => ({ index: i + 1, sku: `B${i + 1}`, kind: "live", status: "failed", reason: `lỗi ${i + 1}` })),
      { index: 13, sku: "B13", kind: "draft", status: "skipped", reason: "đã có video" },
    ],
    skippedPlan: [{ productId: 1, sku: "S1", name: "", kind: "live", reason: "không có SKU" }, { productId: 2, sku: null, name: "SP không SKU", kind: "live", reason: "không có SKU" }],
    stopReason: "3 SP lỗi liên tiếp — nghi giao diện Shopee đổi", syncText: "✓ Đã đồng bộ shopA",
  };
  const r = core.buildVideoReport(run, 123);
  assert.deepEqual(plain([r.attached, r.failed, r.skipped, r.notDone, r.at]), [1, 12, 3, 6, 123]);
  const lines = r.text.split("\n");
  assert.equal(lines[0], "✗ Đã gắn 1, lỗi 12, bỏ qua 3; chưa làm 6 SP");
  assert.equal(lines[1], "Dừng: 3 SP lỗi liên tiếp — nghi giao diện Shopee đổi");
  assert.equal(lines.filter((l) => l.startsWith("• ")).length, 10);
  assert.match(r.text, /… và 2 lỗi khác \(bấm "Chép lỗi" để lấy đủ\)/);
  assert.equal(lines.at(-1), "✓ Đã đồng bộ shopA");
  assert.equal(r.errorLines.length, 12);
  assert.equal(r.errorLines[0], "B1\tlỗi 1");
  assert.deepEqual(plain(r.skippedLines), ["S1\tkhông có SKU", "SP không SKU\tkhông có SKU", "B13\tđã có video"]);
  const clean = core.buildVideoReport({ jobs: [{ sku: "A" }], results: [{ index: 0, sku: "A", kind: "live", productId: "11", status: "attached" }], skippedPlan: [] }, 1);
  assert.equal(clean.text, "✓ Đã gắn 1, lỗi 0, bỏ qua 0");
  assert.deepEqual(plain(clean.attachedItems), [{ kind: "live", productId: "11", reason: null }]);
  assert.equal(r.failedItems.length, 12);
  assert.equal(r.skippedItems.some((s) => s.reason === "đã có video"), true);
  assert.equal(core.buildVideoReport({ jobs: [{ sku: "A" }], results: [], interrupted: "tab đã đóng" }, 1).text.split("\n")[1], "Dừng: tab đã đóng");
});

test("buildVideoReport: unverifiedItems có productId, không lẫn vào attached/failed/skipped", () => {
  const r = core.buildVideoReport({
    jobs: [{ sku: "U1", kind: "draft", productId: "44" }],
    results: [{ index: 0, sku: "U1", kind: "draft", productId: "44", status: "unverified", reason: "đã bấm Hiển thị, chưa xác minh được video" }],
    skippedPlan: [],
  }, 1);
  assert.equal(r.unverified, 1);
  assert.deepEqual(plain(r.unverifiedItems), [{ kind: "draft", productId: "44", reason: "đã bấm Hiển thị, chưa xác minh được video" }]);
  assert.equal(r.attachedItems.length, 0);
  assert.equal(r.failedItems.length, 0);
});

// ══ Sửa sau nghiệm thu / phản biện GĐ11b ═════════════════════════════════════════════════════════════════════════════════════════════

const stepLog = (x) => x.s.log.filter((l) => !l.startsWith("log:"));
const nowhere = "https://banhang.shopee.vn/portal/product/list/all";

test("CHỐT 'Đang xử lý': khối video có CẢ thời lượng LẪN chữ 'Đang xử lý' (Shopee chưa xử lý xong) → KHÔNG bấm nút lưu (hết hạn 'chưa xử lý xong', lý do nêu dấu hiệu còn thấy)", async () => {
  const x = await runStep("live", { blockExtra: () => "Đang xử lý" });          // duration có (done), chữ "Đang xử lý" vẫn còn
  assert.equal(x.r.status, "failed");
  assert.match(x.r.reason, /^video chưa xử lý xong sau 180 giây \(còn thấy chữ "Đang xử lý"\)$/);
  assert.equal(stepLog(x).some((l) => l.startsWith("click:") || l === "phase:saving"), false, "không được bấm lưu / báo saving");
  assert.ok(x.elapsed >= 180_000, String(x.elapsed));
});

test("CHỐT tiến độ: còn phần tử tiến độ / lớp phủ đang hiện hoặc chữ phần trăm trong khối video (dù đã có thời lượng, hết chữ 'Đang xử lý') → KHÔNG bấm lưu", async () => {
  const bar = await runStep("live", { progressAt: () => true });
  assert.match(bar.r.reason, /^video chưa xử lý xong sau 180 giây \(còn thấy phần tử \[class\*="progress"\]\)$/);
  assert.equal(stepLog(bar).some((l) => l.startsWith("click:")), false);
  const pct = await runStep("live", { blockExtra: () => "45%" });
  assert.match(pct.r.reason, /còn thấy chữ phần trăm/);
  assert.equal(stepLog(pct).some((l) => l.startsWith("click:")), false);
  const hidden = await runStep("live", { progressAt: () => false });                              // không có phần tử → bình thường
  assert.equal(hidden.r.status, "attached", hidden.r.reason);
});

test("'xong xử lý' phải GIỮ ỔN ĐỊNH qua VIDEO.stableChecks (3) lần kiểm cách nhau ≥ stableGapMs (1 giây) rồi mới bấm: xong sạch → bấm sau ≥ 2 giây; chữ 'Đang xử lý' nháy lại giữa chừng → đếm lại từ đầu", async () => {
  assert.deepEqual([VIDEO.stableChecks, VIDEO.stableGapMs], [3, 1000]);
  const clean = await runStep("live");
  const doneAt = clean.s.confirmedAt + 5000;
  assert.equal(clean.r.status, "attached", clean.r.reason);
  assert.ok(clean.s.clickAt - doneAt >= 2 * VIDEO.stableGapMs, `bấm sau ${clean.s.clickAt - doneAt} ms kể từ lúc 'xong' (cần ≥ 2000)`);
  assert.ok(clean.s.clickAt - doneAt < 4000, String(clean.s.clickAt - doneAt));
  // nháy: ngay sau lúc xong 0,5 giây, chữ 'Đang xử lý' hiện lại ~0,7 giây rồi mất → trạng thái xong ổn định thật chỉ tính từ SAU lần nháy
  const flick = await runStep("live", { blockExtra: (t, s) => { if (s.confirmedAt === null) return ""; const d = s.confirmedAt + 5000; return t >= d + 500 && t < d + 1200 ? "Đang xử lý" : ""; } });
  assert.equal(flick.r.status, "attached", flick.r.reason);
  const flickDone = flick.s.confirmedAt + 5000;
  assert.ok(flick.s.clickAt - (flickDone + 1200) >= 2 * VIDEO.stableGapMs, `bấm sau ${flick.s.clickAt - (flickDone + 1200)} ms kể từ cuối lần nháy`);
});

test("kiểm lại TRANG ngay trước khi gán file: trang đã đổi sang SP khác trong lúc tải video → failed 'trang đã đổi sang SP khác', KHÔNG gán file, KHÔNG bấm gì; không có getUrl cũng không gán (an toàn trước)", async () => {
  const other = core.videoEditUrl({ kind: "live", productId: 888 });
  const x = await runStep("live", { urlAt: (t, s) => (s.log.includes("fetch-video") ? other : core.videoEditUrl({ kind: "live", productId: 777 })) });
  assert.equal(x.r.status, "failed");
  assert.match(x.r.reason, /^trang đã đổi sang SP khác \(đang ở \/portal\/product\/888, cần \/portal\/product\/777\)/);
  assert.deepEqual(stepLog(x), ["fetch-video"]);                                                   // đã tải video nhưng không assign / change / click
  const draftOnLive = await runStep("draft", { urlAt: () => core.videoEditUrl({ kind: "live", productId: 777 }) });   // đúng id nhưng sai loại trang (đang bán ≠ bản nháp)
  assert.match(draftOnLive.r.reason, /trang đã đổi sang SP khác/);
  assert.deepEqual(stepLog(draftOnLive), []);
  const list = await runStep("live", { urlAt: () => nowhere });
  assert.match(list.r.reason, /trang đã đổi sang SP khác \(đang ở \/portal\/product\/list\/all/);
  const noGetUrl = await runStep("live", { deps: { getUrl: undefined } });
  assert.equal(noGetUrl.r.status, "failed");
  assert.deepEqual(stepLog(noGetUrl), []);
  const withQuery = await runStep("live", { urlAt: () => `${core.videoEditUrl({ kind: "live", productId: 777 })}/?tab=2#x` });   // query / dấu / cuối bỏ qua
  assert.equal(withQuery.r.status, "attached", withQuery.r.reason);
});

test("kiểm lại TRANG ngay trước khi bấm lưu: trang đổi sau khi xử lý xong → failed, KHÔNG báo 'saving', KHÔNG bấm nút lưu (kể cả nút trùng chữ trên trang SP khác)", async () => {
  const x = await runStep("live", { urlAt: (t, s) => (s.log.includes("modal-confirm") ? nowhere : core.videoEditUrl({ kind: "live", productId: 777 })) });
  assert.equal(x.r.status, "failed");
  assert.match(x.r.reason, /trang đã đổi sang SP khác/);
  assert.deepEqual(stepLog(x), ["fetch-video", "assign", "change", "modal-confirm"]);
  assert.equal(x.r.clicked, undefined);
  // đổi đúng lúc báo 'saving' (giữa onPhase và click): vẫn không bấm
  const late = await runStep("live", { urlAt: (t, s) => (s.log.includes("phase:saving") ? nowhere : core.videoEditUrl({ kind: "live", productId: 777 })) });
  assert.match(late.r.reason, /trang đã đổi sang SP khác/);
  assert.equal(stepLog(late).some((l) => l.startsWith("click:")), false);
});

test("onPhase('saving') KHÔNG trả { ok:true } (lượt đã kết thúc / mất khoá / SP đã bị ghi lỗi) hoặc ném → failed, KHÔNG bấm nút lưu; trả ok:true thì bấm", async () => {
  for (const [name, onPhase] of [["ok:false", async () => ({ ok: false })], ["undefined", async () => undefined], ["null", async () => null], ["ok:'true'", async () => ({ ok: "true" })], ["ném", async () => { throw new Error("Extension context invalidated"); }]]) {
    const x = await runStep("live", { deps: { onPhase } });
    assert.equal(x.r.status, "failed", name);
    assert.match(x.r.reason, /không bấm lưu/, name);
    assert.equal(stepLog(x).some((l) => l.startsWith("click:")), false, name);
  }
  const ok = await runStep("live", { deps: { onPhase: async () => ({ ok: true }) } });
  assert.equal(ok.r.status, "attached");
});

test("aborted() (BEAT bị background từ chối): bước dừng NGAY — trước khi tải / gán file, trong lúc chờ xử lý, trong lúc chờ response; không gán file, không bấm lưu, không ôm chờ hết hạn", async () => {
  const holder = {};
  const run = async (when) => {
    const clk = makeClock();
    const p = makePage(clk, "live", { deps: { aborted: () => holder.s.log.some((l) => l === when) } });
    holder.s = p.s;
    const t0 = clk.t;
    return { r: await core.attachVideoStep(p.deps, p.job), s: p.s, elapsed: clk.t - t0 };
  };
  const beforeAssign = await run("fetch-video");                                                   // mất lượt trong lúc tải video
  assert.match(beforeAssign.r.reason, /^lượt đã kết thúc \/ mất khoá chung/);
  assert.equal(beforeAssign.s.log.includes("assign"), false);
  const inProcess = await run("modal-confirm");                                                    // mất lượt khi Shopee đang xử lý
  assert.match(inProcess.r.reason, /^lượt đã kết thúc/);
  assert.equal(inProcess.s.log.some((l) => l.startsWith("click:") || l === "phase:saving"), false);
  assert.ok(inProcess.elapsed < 10_000, `phải dừng ngay, không chờ 180 giây (${inProcess.elapsed} ms)`);
  const afterClick = await run("click:Cập nhật");                                                  // mất lượt sau khi đã bấm: báo clicked, không ôm chờ 60 giây
  assert.match(afterClick.r.reason, /^lượt đã kết thúc/);
  assert.equal(afterClick.r.clicked, true);
  assert.ok(afterClick.elapsed < 10_000, String(afterClick.elapsed));
  const never = await run("không-bao-giờ");
  assert.equal(never.r.status, "attached");
});

test("xác nhận lưu SP ĐANG BÁN: chỉ tin có path KẾT THÚC bằng update_product_info; tin code 0 ở path khác (kể cả có chữ product) không đủ; kiểm lại LUÔN theo job.productId dù response nêu id khác", async () => {
  const other = await runStep("live", { emit: { path: "/api/v3/product/other_save", status: 200, code: 0, productId: 777 } });
  assert.equal(other.r.status, "failed");
  assert.match(other.r.reason, /^không thấy response lưu — xem console/);
  assert.equal(other.r.noSaveResponse, undefined);                                                 // SP đang bán: lỗi tính bình thường
  assert.equal(other.s.infoCalls.length, 1, "không kiểm lại sau lưu khi không có tin đúng");
  const nested = await runStep("live", { emit: { path: "/api/v3/shop/xx/update_product_info", status: 200, code: 0, productId: null } });   // "kết thúc bằng" — thư mục trước không quan trọng
  assert.equal(nested.r.status, "attached", nested.r.reason);
  const idOther = await runStep("live", { emit: { path: "/api/v3/product/update_product_info", status: 200, code: 0, productId: 999 } });
  assert.deepEqual([idOther.r.status, idOther.r.productId], ["attached", 777]);
  assert.deepEqual(idOther.s.infoCalls, [[777, false], [777, false]]);                             // sau lưu: id của chính SP (777), không phải 999 trong response
  assert.ok(idOther.s.log.includes("saved:777"));
  // tin lạ code ≠ 0 ở path KHÁC không làm hỏng lần lưu tốt, và không bị coi là "vấn đề"
  const noise = await runStep("live", { emit: [{ path: "/api/v3/product/track", status: 200, code: 5, productId: null }, { path: "/api/v3/product/update_product_info", status: 200, code: 0, productId: null }] });
  assert.equal(noise.r.status, "attached", noise.r.reason);
  const onlyNoise = await runStep("live", { emit: { path: "/api/v3/product/track", status: 200, code: 5, productId: null } });
  assert.match(onlyNoise.r.reason, /^không thấy response lưu/);                                    // tin lỗi ở path không liên quan không thành "lưu không thành công"
});

test("xác nhận lưu BẢN NHÁP: nghe rộng — path có chữ 'product' và code 0 là lưu tốt (path nút 'Hiển thị' chưa biết); product_id lấy từ response, thiếu thì kiểm lại theo job.productId; tin nào cũng được LOG (tiền tố 'gắn video lưu')", async () => {
  const good = await runStep("draft", { emit: [{ path: "/api/v3/shop/track_event", status: 200, code: 0, productId: null }, { path: "/api/tool/mass_product/publish_product/", status: 200, code: 0, productId: 46522326147 }] });
  assert.deepEqual([good.r.status, good.r.productId], ["attached", 46522326147]);
  assert.deepEqual(good.s.infoCalls, [[777, true], [46522326147, false]]);
  const logs = good.s.log.filter((l) => l.startsWith("log:gắn video lưu: POST "));
  assert.deepEqual(logs, ["log:gắn video lưu: POST /api/v3/shop/track_event HTTP 200 code 0 product_id ?", "log:gắn video lưu: POST /api/tool/mass_product/publish_product/ HTTP 200 code 0 product_id 46522326147"]);
  const noId = await runStep("draft", { emit: { path: "/api/v3/draft/product_publish", status: 200, code: 0, productId: null } });
  assert.deepEqual([noId.r.status, noId.r.productId], ["attached", 777]);
  assert.deepEqual(noId.s.infoCalls, [[777, true], [777, false]]);
  // path không có chữ 'product' (dù code 0) KHÔNG đủ → không thấy response lưu
  const noProduct = await runStep("draft", { emit: { path: "/api/v3/shop/publish", status: 200, code: 0, productId: 5 } });
  assert.deepEqual([noProduct.r.status, noProduct.r.productId], ["attached", 777]);                  // draft: không có tin đúng → thử kiểm lại theo id nháp (is_draft=false)
  const noProductGap = await runStep("draft", { emit: { path: "/api/v3/shop/publish", status: 200, code: 0, productId: 5 }, videoAppearsAfterSave: false });
  assert.deepEqual([noProductGap.r.status, noProductGap.r.reason], ["unverified", core.VIDEO_UNVERIFIED_REASON]);
  // path có 'product' mà code ≠ 0 → lưu không thành công (lỗi thường, KHÔNG phải noSaveResponse)
  const bad = await runStep("draft", { emit: { path: "/api/tool/mass_product/publish_product/", status: 200, code: 1000100, productId: null } });
  assert.match(bad.r.reason, /lưu không thành công: Shopee trả HTTP 200, code 1000100/);
  assert.equal(bad.r.status, "failed");                                                                       // có bằng chứng lỗi (code ≠ 0) → lỗi, không phải "chưa xác minh"
  // tin lỗi ở path không liên quan không làm hỏng lần lưu tốt
  const noise = await runStep("draft", { emit: [{ path: "/api/v3/shop/log", status: 200, code: 5, productId: null }, { path: "/api/tool/mass_product/publish_product/", status: 200, code: 0, productId: 4 }] });
  assert.equal(noise.r.status, "attached", noise.r.reason);
});

test("bản nháp bấm Hiển thị mà KHÔNG có tin nào: thử kiểm get_product_info(id nháp, is_draft=false) — thấy video → attached; không kết luận được → unverified (KHÔNG phải lỗi, chưa có bằng chứng lỗi) kèm lý do + log; SP đang bán thì vẫn là lỗi", async () => {
  const seen = await runStep("draft", { emit: null });
  assert.deepEqual([seen.r.status, seen.r.productId, seen.r.clicked], ["attached", 777, true]);
  assert.deepEqual(seen.s.infoCalls, [[777, true], [777, false]]);
  assert.ok(seen.s.log.some((l) => l.startsWith("log:gắn video lưu: không thấy response nào sau 60 giây (bản nháp)")), "log để lần ra path");
  const unv = await runStep("draft", { emit: null, videoAppearsAfterSave: false });
  assert.deepEqual([unv.r.status, unv.r.reason, unv.r.clicked], ["unverified", "đã bấm Hiển thị, chưa xác minh được video — xem console / kiểm lại trên Seller Centre", true]);
  assert.equal(unv.r.noSaveResponse, undefined);
  assert.deepEqual(stepLog(unv).filter((l) => l.startsWith("phase:") || l.startsWith("click:")), ["phase:saving", "click:Hiển thị"]);
  assert.equal(unv.s.infoCalls.length, 1 + VIDEO.verifyTries);
  const errored = await runStep("draft", { emit: null, deps: { getInfo: async (id, isDraft) => { if (isDraft) return { sku: "B77", videoCount: 0 }; throw new Error("không tìm thấy SP"); } } });   // đọc lại lỗi (id nháp không còn) → vẫn chưa xác minh, không phải lỗi
  assert.equal(errored.r.status, "unverified");
  const live = await runStep("live", { emit: null });
  assert.equal(live.r.status, "failed");
  assert.match(live.r.reason, /^không thấy response lưu — xem console/);
});

test("SKU trùng: đếm trên SP đang bán; so sau trim, không phân biệt hoa thường; không SKU thì không coi là trùng; bản nháp không tham gia", async () => {
  const w = world({
    live: [{ id: 1, sku: "abc-1" }, { id: 2, sku: "Z3" }, { id: 3, sku: " Q4 " }, { id: 4, sku: "K5" }, { id: 5, sku: "" }, { id: 6, sku: "" }, { id: 7, sku: "OK7" }, { id: 8, sku: "ABC-1" }, { id: 9, sku: "q4" }],
    drafts: [{ id: 10, sku: "K5", flag: 31 }],
  });
  const app = fakeApp(READY);
  const r = await core.prepareAttachVideo(mkDeps(w, app.videoPlan).deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(w.st.draftReads, 0);
  assert.deepEqual(plain(app.asked.flatMap((a) => a.items.map((i) => i.sku))).sort(), ["K5", "OK7", "Z3"]);
  const dups = r.plan.skipped.filter((s) => s.reason === core.VIDEO_DUP_SKU_REASON).map((s) => [s.kind, s.productId]).sort();
  assert.deepEqual(plain(dups), [["live", 1], ["live", 3], ["live", 8], ["live", 9]]);
  assert.deepEqual(plain(r.plan.skipped.filter((s) => !s.sku).map((s) => s.reason)), ["không có SKU", "không có SKU"]);
  assert.deepEqual(plain(r.plan.items.map((i) => i.sku)).sort(), ["K5", "OK7", "Z3"]);
  assert.equal(core.videoSkuKey("  aBc-1 "), "ABC-1");
});

test("busySelectors chỉ tính phần tử HIỆN thật: display:none / visibility:hidden / opacity 0 (của chính nó hoặc tổ tiên trong khối video) coi là không hiện → bấm lưu được; hiện thật thì chặn và log tag + class ra console khi hết hạn", async () => {
  const styleOf = (own, parent = {}) => (el) => ({ display: "block", visibility: "visible", opacity: "1", ...(el.tag === "parent" ? parent : own) });
  for (const [name, own, parent] of [["display:none", { display: "none" }, {}], ["visibility:hidden", { visibility: "hidden" }, {}], ["opacity 0", { opacity: "0" }, {}], ["tổ tiên opacity 0 (lớp phủ hiện khi rê chuột)", {}, { opacity: "0" }]]) {
    const x = await runStep("live", { progressAt: () => true, style: styleOf(own, parent) });
    assert.equal(x.r.status, "attached", `${name}: ${x.r.reason}`);
  }
  const shownEl = await runStep("live", { progressAt: () => true, style: styleOf({ opacity: "0.5" }) });             // opacity > 0: vẫn hiện → chặn
  assert.equal(shownEl.r.status, "failed");
  assert.match(shownEl.r.reason, /còn thấy phần tử \[class\*="progress"\]/);
  assert.equal(stepLog(shownEl).some((l) => l.startsWith("click:")), false);
  const logged = shownEl.s.log.filter((l) => l.startsWith("log:gắn video: hết hạn chờ xử lý"));
  assert.equal(logged.length, 1);
  assert.match(logged[0], /còn thấy: div\.progress-bar\.big \(\[class\*="progress"\]\)/);          // tag + class + selector khớp
  const textLeft = await runStep("live", { blockExtra: () => "Đang xử lý 45%" });
  assert.match(textLeft.s.log.find((l) => l.startsWith("log:gắn video: hết hạn chờ xử lý")), /chữ "Đang xử lý"; chữ phần trăm/);
  const noStyleApi = await runStep("live", { progressAt: () => true });                                               // không có getComputedStyle (DOM giả cũ): chỉ xét hộp hiển thị như trước
  assert.equal(noStyleApi.r.status, "failed");
});

// ══ 429 backoff, nhớ SP đã có video, trần mỗi lượt ═════════════════════════════════════════════════════════════════════════════════
/** world() + 429 ở URL danh sách đang bán `n429` lần đầu. */
const world429 = (n429, opts) => {
  const w = world(opts);
  const inner = w.fetchJson;
  const st = { left: n429, list429: 0 };
  return { st: w.st, own: st, fetchJson: async (url) => {
    if (new URL(url).pathname.endsWith("/search_product_list") && st.left > 0) { st.left--; st.list429++; throw new Error(core.RATE_LIMIT_MSG); }
    return inner(url);
  } };
};
const memKnown = (init = []) => {
  const m = new Map(init.map(([k, ids]) => [k, new Set(ids)]));
  return { m, get: async (shopId) => new Set(m.get(shopId) ?? []), add: async (shopId, ids) => { m.set(shopId, new Set([...(m.get(shopId) ?? []), ...ids])); } };
};

test("429 ở trang danh sách: chờ 30 giây (từng giây) rồi thử lại, kế hoạch vẫn lập được; tiến độ có chữ chờ", async () => {
  const w = world429(1, { live: [{ id: 1, sku: "A1" }] });
  const texts = [];
  const { deps, waits } = mkDeps(w, fakeApp(READY).videoPlan, { progress: (p) => texts.push(p.text) });
  const r = await core.prepareAttachVideo(deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(w.own.list429, 1);
  assert.equal(waits.filter((ms) => ms === 1000).length, 30);
  assert.equal(waits.reduce((a, b) => a + b, 0) >= 30_000, true);
  assert.equal(texts.some((t) => /^Shopee đang giới hạn tần suất — chờ 30 giây rồi thử lại \(lần 1\/4\)…$/.test(t)), true);
  assert.equal(r.plan.items.length, 1);
});

test("429 liên tục: chờ 30+60+120+180 giây (4 lần thử lại) rồi báo lỗi 429", async () => {
  const w = world429(99, { live: [{ id: 1, sku: "A1" }] });
  const { deps, waits } = mkDeps(w, fakeApp(READY).videoPlan);
  const r = await core.prepareAttachVideo(deps);
  assert.equal(r.ok, false);
  assert.match(r.error, /429/);
  assert.equal(w.own.list429, 5);
  assert.equal(waits.reduce((a, b) => a + b, 0), 390_000);
});

test("huỷ trong lúc chờ 429 → { ok:false, cancelled:true }, không gọi lại", async () => {
  const w = world429(99, { live: [{ id: 1, sku: "A1" }] });
  let n = 0;
  const { deps } = mkDeps(w, fakeApp(READY).videoPlan, { cancelled: () => n >= 3, sleep: async () => { n++; } });
  const r = await core.prepareAttachVideo(deps);
  assert.deepEqual([r.ok, r.cancelled], [false, true]);
  assert.equal(w.own.list429, 1);
});

test("SP đã biết có video (videoKnown) → bỏ qua 'đã có video' KHÔNG gọi get_product_info; get_product_info thấy video → id được nhớ", async () => {
  const known = memKnown([[7, [1]]]);
  const w = world({ live: [{ id: 1, sku: "A1" }, { id: 2, sku: "A2" }, { id: 3, sku: "A3" }], infoOf: (id) => ({ sku: undefined, videos: id === 2 ? 1 : 0 }) });
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan, { videoKnown: known }).deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(w.st.infoCalls.map((c) => c.id), [2, 3]);
  assert.deepEqual(plain(r.plan.items.map((i) => i.productId)), [3]);
  assert.deepEqual(plain(r.plan.skipped.map((s) => [s.productId, s.reason]).sort()), [[1, "đã có video"], [2, "đã có video"]]);
  assert.deepEqual([...known.m.get(7)].sort(), [1, 2]);
});

test("makeVideoKnown: lưu theo khoá videoKnown:<shopId>, gộp, giới hạn VIDEO.knownMax (giữ id mới nhất)", async () => {
  const kv = new Map();
  const k = core.makeVideoKnown({ get: async (key) => kv.get(key), set: async (key, v) => { kv.set(key, v); } });
  await k.add(7, [1, 2]);
  await k.add(7, [2, 3]);
  assert.deepEqual(plain(kv.get("videoKnown:7")), [1, 2, 3]);
  assert.deepEqual([...(await k.get(7))], [1, 2, 3]);
  assert.equal((await k.get(8)).size, 0);
  await k.add(9, Array.from({ length: VIDEO.knownMax + 5 }, (_, i) => i + 1));
  assert.equal(kv.get("videoKnown:9").length, VIDEO.knownMax);
  assert.equal(kv.get("videoKnown:9").at(-1), VIDEO.knownMax + 5);
});

test("trần mỗi lượt: đủ 100 SP chưa có video thì dừng kiểm; phần còn lại KHÔNG vào skipped mà ghi remaining + dòng 'Còn N SP chưa kiểm'", async () => {
  const live = Array.from({ length: 130 }, (_, i) => ({ id: i + 1, sku: `S${i + 1}` }));
  const w = world({ live });
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan).deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual([r.plan.items.length, r.plan.remaining, r.plan.skipped.length, w.st.infoCalls.length], [100, 30, 0, 100]);
  const s = core.summarizeVideoPlan(r.plan);
  assert.match(s.text, /Còn 30 SP chưa kiểm — chạy lại sau khi xong đợt này để gắn tiếp/);
  assert.equal(core.summarizeVideoPlan({ ...r.plan, remaining: 0 }).text.includes("Còn "), false);
});

test("pacing get_product_info: 1–2 giây giữa các lần (random 0 → 1000, random ~1 → 2000), không nghỉ trước lần đầu", async () => {
  for (const [rnd, want] of [[() => 0, 1000], [() => 0.9999999, 2000]]) {
    const w = world({ live: [{ id: 1, sku: "A" }, { id: 2, sku: "B" }, { id: 3, sku: "C" }] });
    const { deps, waits } = mkDeps(w, fakeApp(READY).videoPlan, { random: rnd });
    await core.prepareAttachVideo(deps);
    assert.deepEqual(waits.filter((ms) => ms >= 1000), [want, want]);
  }
});

test("kế hoạch đợt kế của lượt tự chạy: deps.excludeIds (kind:productId) loại SP đã làm ở đợt trước — không hỏi get_product_info cho chúng, không vào kế hoạch, ghi lý do vào bỏ qua, không tính vào 'còn N SP'; không có excludeIds thì như cũ", async () => {
  const live = Array.from({ length: 6 }, (_, i) => ({ id: 100 + i, sku: `L${i}` }));
  const w = world({ live, drafts: [{ id: 200, sku: "D0", flag: 31 }] });
  const app = fakeApp(READY);
  const r = await core.prepareAttachVideo(mkDeps(w, app.videoPlan, { excludeIds: ["live:100", "live:103", "draft:200", "live:99999"] }).deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(w.st.draftReads, 0);
  assert.deepEqual(plain(r.plan.items.map((i) => `${i.kind}:${i.productId}`)), ["live:101", "live:102", "live:104", "live:105"]);
  assert.deepEqual(w.st.infoCalls.map((c) => [c.id, c.isDraft]), [[101, false], [102, false], [104, false], [105, false]]);   // loại trước khi gọi Shopee
  const ex = r.plan.skipped.filter((s) => s.reason === "đã thử ở đợt trước của lượt tự chạy").map((s) => `${s.kind}:${s.productId}`).sort();
  assert.deepEqual(plain(ex), ["live:100", "live:103"]);
  assert.equal(r.plan.remaining, 0);
  // không excludeIds → cả 6 SP đang bán vào kế hoạch như cũ
  const w2 = world({ live, drafts: [] });
  const r2 = await core.prepareAttachVideo(mkDeps(w2, fakeApp(READY).videoPlan).deps);
  assert.equal(r2.plan.items.length, 6);
});

test("lập kế hoạch gắn video: đọc SP đang bán phát tiến độ theo trang; không đọc bản nháp", async () => {
  const drafts = Array.from({ length: 50 }, (_, i) => ({ id: 100 + i, sku: `D${i}`, flag: 31 }));
  const w = world({ live: [{ id: 1, sku: "A1" }], drafts });
  const texts = [];
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan, { progress: (p) => texts.push(p.text) }).deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(w.st.draftReads, 0);
  assert.equal(texts.some((t) => /SP đang bán trang 1/.test(t)), true, JSON.stringify(texts));
  assert.equal(texts.some((t) => /bản nháp/.test(t)), false, JSON.stringify(texts));
});

test("deps.includeIds: chỉ lập kế hoạch SP được giao; listAll không cắt ở maxPlanItems (remaining 0)", async () => {
  const live = Array.from({ length: 6 }, (_, i) => ({ id: 100 + i, sku: `L${i}` }));
  const w = world({ live, drafts: [] });
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan, { includeIds: ["live:101", "live:104"] }).deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.plan.items.map((i) => `${i.kind}:${i.productId}`)), ["live:101", "live:104"]);

  const rThieu = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan, { includeIds: ["live:101", "draft:999"] }).deps);
  assert.equal(rThieu.ok, true, rThieu.error);
  assert.deepEqual(plain(rThieu.plan.items.map((i) => `${i.kind}:${i.productId}`)), ["live:101"]);
  const bo = rThieu.plan.skipped.find((s) => String(s.productId) === "999");
  assert.ok(bo, "id includeIds bản nháp phải vào skipped");
  assert.equal(bo.kind, "draft");
  assert.match(String(bo.reason), /bản nháp không gắn video/);

  const liveNhieu = Array.from({ length: 105 }, (_, i) => ({ id: 200 + i, sku: `M${i}` }));
  const w2 = world({ live: liveNhieu, drafts: [] });
  const rCat = await core.prepareAttachVideo(mkDeps(w2, fakeApp(READY).videoPlan).deps);
  assert.equal(rCat.plan.items.length, 100);
  assert.ok(rCat.plan.remaining > 0);
  const w3 = world({ live: liveNhieu, drafts: [] });
  const rAll = await core.prepareAttachVideo(mkDeps(w3, fakeApp(READY).videoPlan, { listAll: true }).deps);
  assert.equal(rAll.plan.items.length, 105);
  assert.equal(rAll.plan.remaining, 0);
});

test("báo cáo lượt tự chạy: batchCount > 1 → 'Đợt 1–k: đã gắn …' (tổng các đợt); batchCount 1 / thiếu → như cũ; chainNote là dòng riêng và KHÔNG đánh dấu ✗", () => {
  const res = [{ index: 0, sku: "A", kind: "live", status: "attached" }, { index: 0, sku: "B", kind: "live", status: "failed", reason: "hỏng" }];
  const base = { jobs: { length: 2 }, results: res, skippedPlan: [{ sku: "S", kind: "live", reason: "x", productId: 1 }] };
  assert.equal(core.buildVideoReport({ ...base, batchCount: 3 }).text.split("\n")[0], "✗ Đợt 1–3: đã gắn 1, lỗi 1, bỏ qua 1");
  assert.equal(core.buildVideoReport({ ...base, batchCount: 1 }).text.split("\n")[0], "✗ Đã gắn 1, lỗi 1, bỏ qua 1");
  assert.equal(core.buildVideoReport({ ...base }).text.split("\n")[0], "✗ Đã gắn 1, lỗi 1, bỏ qua 1");
  const ok2 = core.buildVideoReport({ jobs: { length: 1 }, results: [res[0]], skippedPlan: [], batchCount: 2, chainNote: "Đã chạy hết: không còn SP nào chưa kiểm." });
  assert.equal(ok2.text.split("\n")[0], "✓ Đợt 1–2: đã gắn 1, lỗi 0, bỏ qua 0");
  assert.match(ok2.text, /\nĐã chạy hết: không còn SP nào chưa kiểm\.$/);
  assert.equal(core.VIDEO.batchPauseMinMs, 60_000);
  assert.equal(core.VIDEO.batchPauseMaxMs, 120_000);
});

// ══ need_optimized: đếm SP đang bán đã có video chưa ═══════════════════════════════════════════════════════════════════════════════
const NEED_PATH = "/api/v3/opt/mpsku/list/v2/search_need_optimized_product_list";
const task25 = (finished) => ({ content_quality: { task_list: [{ id: 25, name: "video_include", finished }] } });
const needRow = (id, extra = {}) => ({ id, name: `Live ${id}`, parent_sku: `S${id}`, ...extra });

/** world() + phục vụ need_optimized. pages(cursor) → { products, cursor, total } | ném. */
const worldNeed = (opts, pages) => {
  const w = world(opts);
  const inner = w.fetchJson;
  const st = { needUrls: [], n429: 0 };
  return {
    st: w.st, own: st, fetchJson: async (url) => {
      const u = new URL(url);
      if (u.pathname === NEED_PATH) {
        st.needUrls.push(url);
        return pages(u, st);
      }
      return inner(url);
    },
  };
};

test("need_optimized 2 trang cursor: finished=false là ứng viên; finished=true và SP vắng mặt bỏ 'đã có video'; get_product_info KHÔNG gọi cho SP đang bán; log số SP vắng mặt", async () => {
  const live = [{ id: 1, sku: "A1" }, { id: 2, sku: "A2" }, { id: 3, sku: "A3" }, { id: 4, sku: "A4" }];
  const w = worldNeed({ live }, (u) => {
    assert.equal(u.searchParams.get("page_size"), "48");
    assert.equal(u.searchParams.get("SPC_CDS"), "cds-abc");
    const cursor = u.searchParams.get("cursor") || "";
    if (!cursor) return ok({ products: [needRow(1, task25(false)), needRow(2, task25(true))], page_info: { cursor: "c2", total: 3 } });
    assert.equal(cursor, "c2");
    return ok({ products: [needRow(4, task25(false))], page_info: { cursor: "", total: 3 } });
  });
  const logs = [];
  const texts = [];
  const { deps } = mkDeps(w, fakeApp(READY).videoPlan, { log: (l) => logs.push(l), progress: (p) => texts.push(p.text) });
  const r = await core.prepareAttachVideo(deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.plan.items.map((i) => i.productId)), [1, 4]);
  assert.deepEqual(plain(r.plan.skipped.filter((s) => s.reason === "đã có video").map((s) => s.productId).sort((a, b) => a - b)), [2, 3]);
  assert.equal(w.st.infoCalls.length, 0);
  assert.equal(w.own.needUrls.length, 2);
  assert.equal(w.own.needUrls[1].includes("cursor=c2"), true);
  assert.equal(logs.some((l) => /1 SP đang bán đã có video do vắng mặt/.test(l)), true, logs.join(" | "));
  assert.equal(texts.some((t) => /danh sách cần cải thiện trang 1/.test(t)), true);
  assert.equal(texts.some((t) => /danh sách cần cải thiện trang 2/.test(t)), true);
});

test("need_optimized: SP thiếu task 25 → gọi get_product_info riêng SP đó; SP finished=false không gọi", async () => {
  const live = [{ id: 1, sku: "A1" }, { id: 2, sku: "A2" }];
  const w = worldNeed({ live, infoOf: () => ({ sku: undefined, videos: 0 }) }, () => ok({
    products: [needRow(1, { content_quality: { task_list: [{ id: 10, name: "other", finished: false }] } }), needRow(2, task25(false))],
    page_info: { cursor: "", total: 2 },
  }));
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan).deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.plan.items.map((i) => i.productId).sort((a, b) => a - b)), [1, 2]);
  assert.deepEqual(w.st.infoCalls.map((c) => [c.id, c.isDraft]), [[1, false]]);
});

test("need_optimized đọc thiếu so với total → rơi về fallback get_product_info cả shop", async () => {
  const live = [{ id: 1, sku: "A1" }, { id: 2, sku: "A2" }, { id: 3, sku: "A3" }];
  const w = worldNeed({ live, infoOf: (id) => ({ sku: undefined, videos: id === 2 ? 1 : 0 }) }, () => ok({
    products: [needRow(1, task25(false))],
    page_info: { cursor: "", total: 3 },
  }));
  const logs = [];
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan, { log: (l) => logs.push(l) }).deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.plan.items.map((i) => i.productId).sort((a, b) => a - b)), [1, 3]);
  assert.equal(r.plan.skipped.find((s) => s.productId === 2).reason, "đã có video");
  assert.deepEqual(w.st.infoCalls.map((c) => c.id).sort((a, b) => a - b), [1, 2, 3]);
  assert.equal(logs.some((l) => /đọc danh sách cần cải thiện lỗi/.test(l) && /như cũ/.test(l)), true, logs.join(" | "));
});

test("need_optimized rỗng total 0 là hợp lệ: SP đang bán vắng mặt bỏ 'đã có video', không gọi get_product_info", async () => {
  const w = worldNeed({ live: [{ id: 1, sku: "A1" }, { id: 2, sku: "A2" }] }, () => ok({
    products: [],
    page_info: { cursor: "", total: 0 },
  }));
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan).deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(r.plan.items.length, 0);
  assert.deepEqual(plain(r.plan.skipped.map((s) => [s.productId, s.reason]).sort()), [[1, "đã có video"], [2, "đã có video"]]);
  assert.equal(w.st.infoCalls.length, 0);
});

test("need_optimized: hint has ghi videoKnown; hint absent bỏ qua 'đã có video' nhưng KHÔNG ghi videoKnown", async () => {
  const known = memKnown();
  const live = [{ id: 1, sku: "A1" }, { id: 2, sku: "A2" }, { id: 3, sku: "A3" }];
  const w = worldNeed({ live }, () => ok({
    products: [needRow(1, task25(false)), needRow(2, task25(true))],
    page_info: { cursor: "", total: 2 },
  }));
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan, { videoKnown: known }).deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.plan.items.map((i) => i.productId)), [1]);
  assert.deepEqual(plain(r.plan.skipped.filter((s) => s.reason === "đã có video").map((s) => s.productId).sort((a, b) => a - b)), [2, 3]);
  assert.equal(w.st.infoCalls.length, 0);
  assert.deepEqual([...known.m.get(7)].sort(), [2]);
  assert.equal(known.m.get(7).has(3), false);
});

test("need_optimized lỗi thường → rơi về get_product_info cả shop", async () => {
  const live = [{ id: 1, sku: "A1" }, { id: 2, sku: "A2" }];
  const w = worldNeed({ live, infoOf: (id) => ({ sku: undefined, videos: id === 2 ? 1 : 0 }) }, () => { throw new Error("HTTP 500"); });
  const logs = [];
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan, { log: (l) => logs.push(l) }).deps);
  assert.equal(r.ok, true, r.error);
  assert.deepEqual(plain(r.plan.items.map((i) => i.productId)), [1]);
  assert.equal(r.plan.skipped.find((s) => s.productId === 2).reason, "đã có video");
  assert.deepEqual(w.st.infoCalls.map((c) => c.id).sort((a, b) => a - b), [1, 2]);
  assert.equal(logs.some((l) => /đọc danh sách cần cải thiện lỗi/.test(l) && /như cũ/.test(l)), true, logs.join(" | "));
});

test("429 khi đọc need_optimized: chờ + thử lại; hết lượt → lỗi 429 như cũ", async () => {
  const live = [{ id: 1, sku: "A1" }];
  const listed = () => ok({ products: [needRow(1, task25(false))], page_info: { cursor: "", total: 1 } });
  const w = worldNeed({ live }, (_u, st) => {
    if (st.n429 < 1) { st.n429++; throw new Error(core.RATE_LIMIT_MSG); }
    return listed();
  });
  const { deps, waits } = mkDeps(w, fakeApp(READY).videoPlan);
  const r = await core.prepareAttachVideo(deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(w.own.n429, 1);
  assert.equal(w.own.needUrls.length, 2);
  assert.equal(waits.filter((ms) => ms === 1000).length, 30);
  assert.equal(r.plan.items.length, 1);
  assert.equal(w.st.infoCalls.length, 0);

  const het = worldNeed({ live }, (_u, st) => { st.n429++; throw new Error(core.RATE_LIMIT_MSG); });
  const m = mkDeps(het, fakeApp(READY).videoPlan);
  const bad = await core.prepareAttachVideo(m.deps);
  assert.equal(bad.ok, false);
  assert.match(bad.error, /429/);
  assert.equal(het.own.n429, 5);
  assert.equal(m.waits.reduce((a, b) => a + b, 0), 390_000);
  assert.equal(het.st.infoCalls.length, 0);
});

test("need_optimized HTTP 403 → báo lỗi, không rơi về get_product_info", async () => {
  const w = worldNeed({ live: [{ id: 1, sku: "A1" }] }, () => { throw new Error("HTTP 403"); });
  const r = await core.prepareAttachVideo(mkDeps(w, fakeApp(READY).videoPlan).deps);
  assert.equal(r.ok, false);
  assert.match(r.error, /403/);
  assert.equal(w.st.infoCalls.length, 0);
});

test("bản nháp bị bỏ qua ở bước lập kế hoạch: không đọc danh sách bản nháp, không đưa vào ứng viên, không gọi get_product_info", async () => {
  const w = worldNeed({
    live: [{ id: 1, sku: "A1" }],
    drafts: [{ id: 10, sku: "B10", flag: 31 }],
  }, () => ok({ products: [needRow(1, task25(false))], page_info: { cursor: "", total: 1 } }));
  const app = fakeApp(READY);
  const r = await core.prepareAttachVideo(mkDeps(w, app.videoPlan).deps);
  assert.equal(r.ok, true, r.error);
  assert.equal(w.st.draftReads, 0);
  assert.deepEqual(plain(app.asked[0].items), [{ productId: 1, sku: "A1", kind: "live" }]);
  assert.deepEqual(plain(r.plan.items.map((i) => [i.productId, i.kind])), [[1, "live"]]);
  assert.equal(r.plan.draftCount, 0);
  assert.equal(w.st.infoCalls.length, 0);
  assert.equal(w.st.infoCalls.some((c) => c.isDraft), false);
});

test("hai bản sync-core khớp byte (sync-core.js và shared/seller-sync-core.js)", () => {
  const nguon = fileURLToPath(new URL("../sync-core.js", import.meta.url));
  const chep = fileURLToPath(new URL("../../shopee-orders/shared/seller-sync-core.js", import.meta.url));
  assert.ok(fs.existsSync(chep), "thiếu bản chép seller-sync-core.js");
  assert.equal(Buffer.compare(fs.readFileSync(nguon), fs.readFileSync(chep)), 0);
  assert.equal(path.basename(chep), "seller-sync-core.js");
});

test("shop_info HTTP 403 tạm thời khi tab vừa mở từ Subaccount → chờ ổn định + đọc lại SPC_CDS mới (getCds) rồi thành công; 403 mãi thì giữ nguyên câu lỗi có [lệnh: /api/selleraccount/shop_info/]", async () => {
  let shopTries = 0;
  const seenCds = [];
  const fetchJson = async (url) => {
    const u = new URL(url);
    seenCds.push([u.pathname, u.searchParams.get("SPC_CDS")]);
    if (u.pathname === "/api/selleraccount/shop_info/") {
      shopTries++;
      if (shopTries <= 2) throw core.tagApiPath(new Error("HTTP 403"), url);
      return ok({ shop_id: 77, name: "Zhaha store" });
    }
    if (u.pathname.endsWith("/search_product_list")) {
      return ok({ products: [{ id: 1, name: "Live 1", parent_sku: "A1" }], page_info: { cursor: "", total: 1 } });
    }
    if (u.pathname.endsWith("/search_need_optimized_product_list")) {
      return ok({ products: [needRow(1, task25(false))], page_info: { cursor: "", total: 1 } });
    }
    throw new Error("URL lạ " + url);
  };
  let cdsRotations = 0;
  const waits = [];
  const r = await core.prepareAttachVideo({
    fetchJson,
    cds: "cds-cu",
    getCds: async () => `cds-moi-${++cdsRotations}`,
    sleep: async (ms) => { waits.push(ms); },
    random: () => 0,
    log: () => {},
    videoPlan: fakeApp(READY).videoPlan,
    listAll: true,
  });
  assert.equal(r.ok, true, r.error);
  assert.equal(shopTries, 4); // 2 lần 403 + 1 lần OK đầu lượt + 1 lần kiểm shop cuối bước lập kế hoạch
  assert.equal(waits.reduce((a, b) => a + b, 0), 4500);
  // Sau khi xoay SPC_CDS ở lần thử thứ 3, các lệnh đọc danh sách và kiểm shop cuối lượt đều dùng luôn SPC_CDS mới.
  assert.equal(seenCds.find(([p]) => p.endsWith("/search_product_list"))[1], "cds-moi-2");
  assert.equal(seenCds.find(([p]) => p.endsWith("/search_need_optimized_product_list"))[1], "cds-moi-2");
  assert.equal(seenCds.at(-1)[1], "cds-moi-2");

  // 403 kéo dài hết các nhịp chờ → báo đúng lỗi HTTP 403 [lệnh: /api/selleraccount/shop_info/]
  let failTries = 0;
  const bad = await core.prepareAttachVideo({
    fetchJson: async (url) => {
      failTries++;
      throw core.tagApiPath(new Error("HTTP 403"), url);
    },
    cds: "cds-cu",
    sleep: async () => {},
    random: () => 0,
    log: () => {},
    videoPlan: fakeApp(READY).videoPlan,
  });
  assert.equal(bad.ok, false);
  assert.equal(failTries, 1 + core.LIMITS.shopInfoSettleWaitsMs.length);
  assert.match(bad.error, /HTTP 403 \[lệnh: \/api\/selleraccount\/shop_info\/\]/);
});

test("live và need_optimized 48 SP: trang 2 bỏ khoá data.products với cursor rỗng → lập kế hoạch thành công, không gọi fallback get_product_info", async () => {
  const live = Array.from({ length: 48 }, (_, i) => ({ id: i + 1, sku: `A${i + 1}` }));
  const infoCalls = [];
  const fetchJson = async (url) => {
    const u = new URL(url);
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 77, name: "Shop 48" });
    if (u.pathname.endsWith("/search_product_list")) {
      const cur = u.searchParams.get("cursor") || "";
      if (!cur) return ok({ products: live.map((l) => ({ id: l.id, name: `Live ${l.id}`, parent_sku: l.sku })), page_info: { cursor: "48", total: 48 } });
      assert.equal(cur, "48");
      return ok({ page_info: { cursor: "", total: 48 } });
    }
    if (u.pathname === NEED_PATH) {
      const cur = u.searchParams.get("cursor") || "";
      if (!cur) return ok({ products: live.map((l) => needRow(l.id, task25(false))), page_info: { cursor: "48", total: 48 } });
      assert.equal(cur, "48");
      return ok({ page_info: { cursor: "", total: 48 } });
    }
    if (u.pathname === "/api/v3/product/get_product_info") {
      infoCalls.push(url);
      throw new Error("không được gọi fallback get_product_info");
    }
    throw new Error("URL lạ " + url);
  };
  const r = await core.prepareAttachVideo({
    fetchJson,
    cds: "cds-abc",
    sleep: async () => {},
    random: () => 0,
    log: () => {},
    videoPlan: fakeApp(READY).videoPlan,
    listAll: true,
  });
  assert.equal(r.ok, true, r.error);
  assert.equal(r.plan.liveCount, 48);
  assert.equal(r.plan.items.length, 48);
  assert.equal(infoCalls.length, 0);
});

test("need_optimized trang 2 bỏ products và tăng total từ 48 lên 96 → tự rơi về get_product_info, không bỏ qua nhầm 'đã có video'", async () => {
  const live = Array.from({ length: 49 }, (_, i) => ({ id: i + 1, sku: `A${i + 1}` }));
  const infoCalls = [];
  const fetchJson = async (url) => {
    const u = new URL(url);
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 77, name: "Shop 49" });
    if (u.pathname.endsWith("/search_product_list")) {
      return ok({ products: live.map((l) => ({ id: l.id, name: `Live ${l.id}`, parent_sku: l.sku })), page_info: { cursor: "", total: 49 } });
    }
    if (u.pathname === NEED_PATH) {
      const cur = u.searchParams.get("cursor") || "";
      if (!cur) return ok({ products: live.slice(0, 48).map((l) => needRow(l.id, task25(false))), page_info: { cursor: "48", total: 48 } });
      return ok({ page_info: { cursor: "", total: 96 } });
    }
    if (u.pathname === "/api/v3/product/get_product_info") {
      const id = Number(u.searchParams.get("product_id"));
      infoCalls.push(id);
      return ok({ product_info: { parent_sku: `A${id}`, video_list: [] } });
    }
    throw new Error("URL lạ " + url);
  };
  const r = await core.prepareAttachVideo({
    fetchJson,
    cds: "cds-abc",
    sleep: async () => {},
    random: () => 0,
    log: () => {},
    videoPlan: fakeApp(READY).videoPlan,
    listAll: true,
  });
  assert.equal(r.ok, true, r.error);
  assert.equal(r.plan.liveCount, 49);
  assert.equal(r.plan.items.length, 49);
  assert.equal(infoCalls.length, 49);
});

test("VIDEO.verifyTries bằng 6; readLiveForVideo tự nghỉ 2.5s rồi retry 1 lần khi gặp code=10000; buildVideoReport giữ stopReason và interrupted", async () => {
  assert.equal(VIDEO.verifyTries, 6);

  let liveCalls = 0;
  const sleeps = [];
  const res = await core.readLiveForVideo({
    cds: "cds-abc",
    sleep: async (ms) => { sleeps.push(ms); },
    random: () => 0,
    log: () => {},
    fetchJson: async (url) => {
      const u = new URL(url);
      if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 77, name: "Shop 10000" });
      if (u.pathname.endsWith("/search_product_list")) {
        liveCalls++;
        if (liveCalls <= 2) throw new core.SyncError("live_all trang 1: code=10000 (Access limit)");
        return ok({ products: [{ id: 1, name: "Live 1", parent_sku: "A1" }], page_info: { cursor: "", total: 1 } });
      }
      throw new Error("URL lạ " + url);
    },
  });
  assert.equal(liveCalls, 3);
  assert.deepEqual(sleeps, [2500]);
  assert.equal(res.liveItems.length, 1);

  // Huỷ rồi thì không retry code=10000
  let cancelCalls = 0;
  await assert.rejects(() => core.readLiveForVideo({
    cds: "cds-abc",
    cancelled: () => true,
    sleep: async () => { throw new Error("không được ngủ khi đã huỷ"); },
    random: () => 0,
    log: () => {},
    fetchJson: async (url) => {
      const u = new URL(url);
      if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 77, name: "Shop 10000" });
      cancelCalls++;
      throw new core.SyncError("live_all trang 1: code=10000 (Access limit)");
    },
  }), /code=10000/);
  assert.equal(cancelCalls, 2);

  const rep = core.buildVideoReport({
    jobs: [{ sku: "A" }],
    results: [],
    stopReason: "3 SP lỗi liên tiếp — nghi giao diện Shopee đổi",
    interrupted: "tab đã đóng",
  }, 1);
  assert.equal(rep.stopReason, "3 SP lỗi liên tiếp — nghi giao diện Shopee đổi");
  assert.equal(rep.interrupted, "tab đã đóng");

  const repClean = core.buildVideoReport({ jobs: [{ sku: "A" }], results: [] }, 1);
  assert.equal(repClean.stopReason, null);
  assert.equal(repClean.interrupted, null);
});

test("prepareAttachVideo trả totalLiveCount bằng tổng SP đang bán (gồm cả SP bỏ qua)", async () => {
  const w = world({
    live: [
      { id: 1, sku: "A1" },
      { id: 2, sku: "" },
      { id: 3, sku: "A3" },
      { id: 4, sku: "A4" },
    ],
    infoOf: (id) => ({ sku: undefined, videos: id === 4 ? 1 : 0 }),
  });
  const app = fakeApp((it) => (it.sku === "A3" ? { status: "skip", reason: "không có video" } : READY(it)));
  const { deps } = mkDeps(w, app.videoPlan);
  const r = await core.prepareAttachVideo(deps);
  assert.equal(r.ok, true);
  assert.equal(r.plan.liveCount, 1);
  assert.equal(r.plan.totalLiveCount, 4);
  assert.equal(r.plan.items.length, 1);
  assert.equal(r.plan.skipped.length, 3);
});

test("needOptimizedVideoHint: ưu tiên lack_of_key_information_issue_list khi task 90 ngày còn finished:false; siết shape, bỏ quét sibling lạ và không nhớ vĩnh viễn suy đoán lackList vào videoKnown", async () => {
  assert.equal(core.needOptimizedVideoHint({
    content_quality: { task_list: [{ id: 25, name: "video_include", finished: false }] },
    lack_of_key_information_issue_list: [],
  }), "has");
  assert.equal(core.needOptimizedVideoHint({
    content_quality: { task_list: [{ id: 25, name: "video_include", finished: false }] },
    lack_of_key_information_issue_list: [{ id: 12, name: "brand" }],
  }), "has");
  assert.equal(core.needOptimizedVideoHint({
    lack_of_key_information_issue_list: [{ id: 25 }],
  }), "missing");
  assert.equal(core.needOptimizedVideoHint({
    lack_of_key_information_issue_list: [25],
  }), "missing");
  assert.equal(core.needOptimizedVideoHint({
    content_quality: { task_list: [], lack_of_key_information_issue_list: [{ issue_id: 25 }] },
  }), "missing");
  assert.equal(core.needOptimizedVideoHint({
    lack_of_key_information_issue_list: [{ weird: true }],
  }), "unknown");
  assert.equal(core.needOptimizedVideoHint({
    lack_of_key_information_issue_list: ["video_short"],
  }), "unknown");
  assert.equal(core.needOptimizedVideoHint({
    lack_of_key_information_issue_list: [{ id: 99, desc: "thiếu video ngắn" }],
  }), "unknown");
  assert.equal(core.needOptimizedVideoHint({
    lack_of_key_information_issue_list: [{ name: "brand" }],
  }), "unknown");
  assert.equal(core.needOptimizedVideoHint({
    content_quality: { task_list: [{ id: 25, finished: false }] },
    other: { lack_of_key_information_issue_list: [] },
  }), "missing");
  assert.equal(core.needOptimizedVideoHint({
    content_quality: { task_list: [{ id: 25, finished: false }] },
  }), "missing");
  assert.equal(core.needOptimizedVideoHint({
    video_list: [{ vid: "v1" }],
    content_quality: { task_list: [{ id: 25, finished: false }] },
  }), "has");

  // End-to-end prepareAttachVideo: SP có task 25 finished:false nhưng lack_of_key_information_issue_list rỗng / lỗi khác → bỏ qua "đã có video" NHƯNG KHÔNG ghi videoKnown;
  // chỉ task 25 finished:true hoặc video_list không rỗng mới ghi videoKnown.
  const live = [
    { id: 1, sku: "A1" },
    { id: 2, sku: "A2" },
    { id: 3, sku: "A3" },
    { id: 4, sku: "A4" },
    { id: 5, sku: "A5" },
  ];
  const needRows = [
    { id: 1, content_quality: { task_list: [{ id: 25, finished: false }] }, lack_of_key_information_issue_list: [] },
    { id: 2, content_quality: { task_list: [{ id: 25, finished: false }] }, lack_of_key_information_issue_list: [{ id: 25 }] },
    { id: 3, content_quality: { task_list: [{ id: 25, finished: false }] }, lack_of_key_information_issue_list: [{ id: 99, name: "size_chart" }] },
    { id: 4, content_quality: { task_list: [{ id: 25, finished: true }] }, lack_of_key_information_issue_list: [] },
    { id: 5, video_list: [{ vid: "v5" }], content_quality: { task_list: [{ id: 25, finished: false }] } },
  ];
  const infoCalls = [];
  const addedKnown = [];
  const fetchJson = async (url) => {
    const u = new URL(url);
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 7, name: "Baby.Sneakers" });
    if (u.pathname.endsWith("/search_product_list")) return ok({ products: live.map((l) => ({ id: l.id, name: l.sku, parent_sku: l.sku })), page_info: { cursor: "", total: live.length } });
    if (u.pathname.endsWith("/search_need_optimized_product_list")) return ok({ products: needRows, page_info: { cursor: "", total: needRows.length } });
    if (u.pathname === "/api/v3/product/get_product_info") { infoCalls.push(u.searchParams.get("product_id")); return ok({ product_info: { parent_sku: "X", video_list: [] } }); }
    throw new Error("URL lạ " + url);
  };
  const logs = [];
  const app = fakeApp((it) => READY(it));
  const videoKnown = { get: async () => new Set(), add: async (shopId, ids) => { addedKnown.push([shopId, ids]); } };
  const r = await core.prepareAttachVideo({ fetchJson, cds: "cds", sleep: async () => {}, random: () => 0, log: (m) => logs.push(m), videoPlan: app.videoPlan, videoKnown });
  assert.equal(r.ok, true);
  assert.deepEqual(plain(r.plan.items.map((i) => i.productId)), [2]);
  assert.equal(infoCalls.length, 0);
  assert.deepEqual(plain(addedKnown), [[7, [4, 5]]]);
  assert.ok(logs.some((m) => m.includes("missing=1, has=4, unknown=0")), logs.join(" | "));
  assert.ok(logs.some((m) => m.includes("2 SP đang bán bỏ qua nhờ lack_of_key_information_issue_list (không nhớ vào videoKnown)")), logs.join(" | "));
});

test("needOptimizedVideoHint: luật omitempty thực tế Shopee (có *_issue_list khác không rỗng, không chứa 25, bỏ khoá lack_of_key_information_issue_list) → has không ghi cứng videoKnown", async () => {
  for (const key of ["image_issue_list", "other_issue_list", "wrong_information_issue_list"]) {
    assert.equal(core.needOptimizedVideoHint({
      content_quality: { task_list: [{ id: 25, finished: false }] },
      [key]: [{ id: 9 }],
    }), "has", key);
    assert.equal(core.needOptimizedVideoHint({
      content_quality: { task_list: [{ id: 25, finished: false }], [key]: [{ id: 9 }] },
    }), "has", `content_quality.${key}`);
    // Mảng anh em rỗng: không được suy diễn là omitempty → rơi về task_list ("missing")
    assert.equal(core.needOptimizedVideoHint({
      content_quality: { task_list: [{ id: 25, finished: false }] },
      [key]: [],
    }), "missing", `empty ${key}`);
    // Mảng anh em có chứa lỗi video 25: tuyệt đối không suy thành "has"
    assert.equal(core.needOptimizedVideoHint({
      content_quality: { task_list: [{ id: 25, finished: false }] },
      [key]: [{ id: 25 }],
    }), "missing", `video-in-${key}`);
  }
  assert.equal(core.needOptimizedVideoHint({ id: 777 }), "unknown");

  const live = [{ id: 10, sku: "S10" }, { id: 11, sku: "S11" }];
  const needRows = [
    { id: 10, content_quality: { task_list: [{ id: 25, finished: false }] }, image_issue_list: [{ id: 5 }] },
    { id: 11, content_quality: { task_list: [{ id: 25, finished: false }] }, lack_of_key_information_issue_list: [{ id: 25 }] },
  ];
  const addedKnown = [];
  const fetchJson = async (url) => {
    const u = new URL(url);
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 7, name: "ShopOmitempty" });
    if (u.pathname.endsWith("/search_product_list")) return ok({ products: live.map((l) => ({ id: l.id, name: l.sku, parent_sku: l.sku })), page_info: { cursor: "", total: live.length } });
    if (u.pathname.endsWith("/search_need_optimized_product_list")) return ok({ products: needRows, page_info: { cursor: "", total: needRows.length } });
    throw new Error("URL lạ " + url);
  };
  const app = fakeApp((it) => READY(it));
  const videoKnown = { get: async () => new Set(), add: async (shopId, ids) => { addedKnown.push([shopId, ids]); } };
  const r = await core.prepareAttachVideo({ fetchJson, cds: "cds", sleep: async () => {}, random: () => 0, log: () => {}, videoPlan: app.videoPlan, videoKnown });
  assert.equal(r.ok, true);
  assert.deepEqual(plain(r.plan.items.map((i) => i.productId)), [11]);
  assert.deepEqual(plain(r.plan.skipped.filter((s) => s.productId === 10).map((s) => s.reason)), ["đã có video"]);
  assert.deepEqual(plain(addedKnown), []);
});

test("attachVideoStep: kiểm readShop + getInfo ngay 0ms trước 'Đang chờ ô video…' và tự thử lại khi lỗi mạng lúc mở trang", async () => {
  // SP đã có video: thoát ở 0ms và không bao giờ hiện "Đang chờ ô video…"
  const msgs = [];
  const instant = await runStep("live", { inputAfter: null, infoVideos: 1, deps: { progress: (t) => msgs.push(t) } });
  assert.deepEqual([instant.r.status, instant.r.reason, instant.r.confirmedHasVideo], ["skipped", "đã có video", true]);
  assert.equal(instant.elapsed, 0);
  assert.equal(msgs.includes("Đang chờ ô video…"), false, msgs.join(" | "));
  assert.ok(msgs.includes("Đang kiểm thông tin SP…"), msgs.join(" | "));

  // getInfo lỗi ở t=0ms trên trang không có fileInput → tự thử lại và thoát sớm <= 5500ms khi API trả videoCount=1
  let calls = 0;
  const retry = await runStep("live", {
    inputAfter: null,
    existing: false,
    deps: {
      getInfo: async () => {
        calls++;
        if (calls === 1) throw new Error("mạng chập chờn lúc mở trang");
        return { sku: "B77", videoCount: 1 };
      },
    },
  });
  assert.deepEqual([retry.r.status, retry.r.reason, retry.r.confirmedHasVideo], ["skipped", "đã có video", true]);
  assert.ok(retry.elapsed <= 5500, `elapsed=${retry.elapsed}`);
  assert.equal(calls, 2);

  // readShop / getInfo gặp HTTP 429 hoặc HTTP 403 trên trang không có fileInput → thoát ngay tại 0ms, giữ nguyên thông báo lỗi, không bắn lặp 45s
  for (const [label, patch] of [
    ["getInfo 429", { getInfo: async () => { throw new Error(core.RATE_LIMIT_MSG); } }],
    ["getInfo 403", { getInfo: async () => { throw new Error("HTTP 403"); } }],
    ["readShop 429", { readShop: async () => { throw new Error(core.RATE_LIMIT_MSG); } }],
    ["readShop 403", { readShop: async () => { throw new Error("HTTP 403"); } }],
  ]) {
    let infoCount = 0;
    const wrapped = { ...patch };
    if (wrapped.getInfo) {
      const orig = wrapped.getInfo;
      wrapped.getInfo = async (...a) => { infoCount++; return orig(...a); };
    } else {
      wrapped.getInfo = async () => { infoCount++; return { sku: "B77", videoCount: 0 }; };
    }
    const hard = await runStep("live", { inputAfter: null, deps: wrapped });
    assert.equal(hard.r.status, "failed", label);
    assert.equal(hard.elapsed, 0, label);
    assert.match(hard.r.reason, label.includes("429") ? /429/ : /HTTP 403/, label);
    assert.equal(infoCount, label.startsWith("readShop") ? 0 : 1, label);
  }
});

test("attachVideoStep: trang sửa không có file input chỉ thoát sớm khi API getInfo xác nhận videoCount > 0; Tỷ lệ 9:16 không dương tính giả", async () => {
  // DOM nháy có video nhưng API nói 0 video ⇒ KHÔNG bỏ qua nhầm, chờ đủ 45s rồi báo failed
  const domFalsePositive = await runStep("live", { inputAfter: null, existing: true, infoVideos: 0 });
  assert.equal(domFalsePositive.r.status, "failed");
  assert.match(domFalsePositive.r.reason, /không thấy ô video sau 45 giây/);
  assert.ok(domFalsePositive.elapsed >= 45_000, `elapsed=${domFalsePositive.elapsed}`);
  assert.ok(domFalsePositive.s.infoCalls.length <= 2, `infoCalls=${domFalsePositive.s.infoCalls.length}`);

  // DOM có video + API xác nhận 1 video ⇒ skipped + confirmedHasVideo:true ngay (<= 3000ms)
  const byDomAndInfo = await runStep("live", { inputAfter: null, existing: true, infoVideos: 1 });
  assert.deepEqual([byDomAndInfo.r.status, byDomAndInfo.r.reason, byDomAndInfo.r.confirmedHasVideo], ["skipped", "đã có video", true]);
  assert.ok(byDomAndInfo.elapsed <= 3000, `elapsed=${byDomAndInfo.elapsed}`);

  // DOM không khớp nhưng API xác nhận 1 video sau 2.5s ⇒ skipped + confirmedHasVideo:true (<= 3000ms)
  const byInfo = await runStep("live", { inputAfter: null, existing: false, infoVideos: 1 });
  assert.deepEqual([byInfo.r.status, byInfo.r.reason, byInfo.r.confirmedHasVideo], ["skipped", "đã có video", true]);
  assert.ok(byInfo.elapsed <= 3000, `elapsed=${byInfo.elapsed}`);

  // Khi không truyền deps.getInfo, DOM có video vẫn skip (không gắn confirmedHasVideo)
  const byDomOnly = await runStep("live", { inputAfter: null, existing: true, deps: { getInfo: undefined } });
  assert.deepEqual([byDomOnly.r.status, byDomOnly.r.reason], ["skipped", "đã có video"]);
  assert.notEqual(byDomOnly.r.confirmedHasVideo, true);

  // makeVideoUi.hasVideo KHÔNG khớp nhầm "Tỷ lệ: 9:16" hay chữ mm:ss thuần khi không có .video-duration / video / img
  const makeEl = (text, children = {}) => ({
    textContent: text,
    querySelector: (sel) => children[sel] ?? null,
    querySelectorAll: () => [],
  });
  const blockRatio = makeEl("Video sản phẩm Tỷ lệ: 9:16");
  const blockTextTime = makeEl("Video sản phẩm 00:10");
  const blockWithDurEl = makeEl("Video sản phẩm 00:10", { ".video-duration": {} });
  const uiRatio = core.makeVideoUi({
    document: { querySelector: (sel) => (sel === VIDEO_UI.block ? blockRatio : null), querySelectorAll: () => [] },
  });
  const uiTextTime = core.makeVideoUi({
    document: { querySelector: (sel) => (sel === VIDEO_UI.block ? blockTextTime : null), querySelectorAll: () => [] },
  });
  const uiDurEl = core.makeVideoUi({
    document: { querySelector: (sel) => (sel === VIDEO_UI.block ? blockWithDurEl : null), querySelectorAll: () => [] },
  });
  assert.equal(uiRatio.hasVideo(), false);
  assert.equal(uiTextTime.hasVideo(), false);
  assert.equal(uiDurEl.hasVideo(), true);
});

test("makeVideoUi (giao diện Đấu Giá Rẻ Vô Địch): findButton('Cập nhật') chọn đúng nút Cập nhật ở .product-detail-button-container, bỏ qua eds-button--disabled / nút trong .eds-modal__box / nút Đấu giá; saveOnlyModalButton() chọn đúng 'Chỉ cập nhật giá gốc'", () => {
  const mkBtn = (text, { cls = "eds-button eds-button--normal", disabled = false, attrs = {}, inModalBox = null, rect = { width: 120, height: 40 } } = {}) => ({
    tagName: "BUTTON",
    textContent: text,
    className: cls,
    disabled,
    getClientRects: () => (rect.width > 0 && rect.height > 0 ? [rect] : []),
    getBoundingClientRect: () => rect,
    getAttribute: (k) => (k in attrs ? attrs[k] : null),
    closest: (sel) => (inModalBox && sel.includes(".eds-modal__box") ? inModalBox : null),
    click() {},
  });

  const modalBox = {
    tagName: "DIV",
    className: "eds-modal__box",
    textContent: "Bạn đã sẵn sàng tham gia\nĐấu Giá Rẻ Vô Địch? Chỉ cập nhật giá gốc Cập nhật & Đấu giá",
    getClientRects: () => [{ width: 420, height: 280 }],
    getBoundingClientRect: () => ({ width: 420, height: 280 }),
    contains: (node) => modalBtns.includes(node),
    querySelector: (sel) => (sel === ".bid-confirm-content" ? { tagName: "DIV", textContent: "Nội dung đấu giá" } : null),
    querySelectorAll: (sel) => (sel === "button" ? modalBtns : []),
  };
  const modalDecoyUpdate = mkBtn("Cập nhật", { cls: "eds-button eds-button--primary", inModalBox: modalBox });
  const modalSaveOnly = mkBtn("Chỉ cập nhật giá gốc", { cls: "eds-button eds-button--normal", inModalBox: modalBox });
  const modalSaveAndBid = mkBtn("Cập nhật & Đấu giá", { cls: "eds-button eds-button--primary eds-button--normal", inModalBox: modalBox });
  const modalBtns = [modalDecoyUpdate, modalSaveOnly, modalSaveAndBid];

  const btnCancel = mkBtn("Hủy", { cls: "eds-button eds-button--normal eds-button--xl-large" });
  const btnHide = mkBtn("Ẩn", { cls: "eds-button eds-button--normal eds-button--xl-large" });
  const btnUpdateBar = mkBtn("Cập nhật", { cls: "eds-button eds-button--primary eds-button--normal eds-button--outline eds-button--xl-large" });
  const btnUpdateAndBidBar = mkBtn("Cập nhập & Đấu giá", { cls: "eds-button eds-button--primary eds-button--normal eds-button--xl-large" });
  const btnStrayFormUpdate = mkBtn("Cập nhật", { cls: "eds-button eds-button--normal" }); // nút phụ "Cập nhật" ngoài thanh chân trang (trên thân form)
  const barBtns = [btnCancel, btnHide, btnUpdateBar, btnUpdateAndBidBar];

  const buttonBar = {
    tagName: "DIV",
    className: "product-detail-button-container",
    getClientRects: () => [{ width: 900, height: 64 }],
    getBoundingClientRect: () => ({ width: 900, height: 64 }),
    querySelectorAll: (sel) => (sel === "button" ? barBtns : []),
  };

  let modalVisible = true;
  const doc = {
    querySelector: (sel) => (sel === VIDEO_UI.buttonBar ? buttonBar : null),
    querySelectorAll: (sel) => {
      if (sel === VIDEO_UI.bidModalBox) return modalVisible ? [modalBox] : [];
      if (sel === VIDEO_UI.modal) return [];
      if (sel === VIDEO_UI.footerButtons) return barBtns;
      if (sel === "button") return [...(modalVisible ? modalBtns : []), btnStrayFormUpdate, ...barBtns]; // cố tình đặt cả nút modal lẫn nút phụ ngoài form đứng trước và đang bật
      return [];
    },
  };
  const ui = core.makeVideoUi({ document: doc });

  // 1) Chọn đúng nút "Cập nhật" của .product-detail-button-container dù trong .eds-modal__box và trên thân form có nút "Cập nhật" đứng trước
  assert.equal(ui.findButton("Cập nhật"), btnUpdateBar);
  assert.equal(ui.findButton("Cập nhập & Đấu giá"), null);
  assert.equal(ui.findButton("Cập nhật & Đấu giá"), null);

  // 2) [CS-JS-2] Khi nút "Cập nhật" ở thanh dưới đã hiện nhưng đang disabled → trả null ngay, TUYỆT ĐỐI không rơi xuống nút phụ btnStrayFormUpdate trên thân form hay nút trong modal
  btnUpdateBar.className = "eds-button eds-button--primary eds-button--outline eds-button--disabled";
  assert.equal(ui.findButton("Cập nhật"), null);
  assert.match(ui.footerDiag().short, /"Cập nhật"\[tắt]/);
  assert.match(ui.footerDiag().full, /"Cập nhập & Đấu giá"/);

  btnUpdateBar.className = "eds-button eds-button--primary eds-button--outline";
  const btnAttrDisabled = mkBtn("Cập nhật", { attrs: { disabled: "" } });
  barBtns[2] = btnAttrDisabled;
  assert.equal(ui.findButton("Cập nhật"), null);
  barBtns[2] = btnUpdateBar;
  assert.equal(ui.findButton("Cập nhật"), btnUpdateBar);

  // 3) saveOnlyModalButton(): trả đúng nút "Chỉ cập nhật giá gốc", không bao giờ trả "Cập nhật & Đấu giá"
  assert.equal(ui.saveOnlyModalButton(), modalSaveOnly);
  // Dự phòng Shopee rút gọn chữ thành "Chỉ cập nhật"
  modalSaveOnly.textContent = "Chỉ cập nhật";
  assert.equal(ui.saveOnlyModalButton(), modalSaveOnly);
  // Nếu nút đó bị eds-button--disabled → trả null (không rơi sang "Cập nhật & Đấu giá")
  modalSaveOnly.className = "eds-button eds-button--disabled";
  assert.equal(ui.saveOnlyModalButton(), null);
  modalSaveOnly.className = "eds-button eds-button--normal";
  modalSaveOnly.textContent = "Chỉ cập nhật giá gốc";
  modalVisible = false;
  assert.equal(ui.saveOnlyModalButton(), null);
});

test("attachVideoStep (giao diện Đấu Giá Rẻ Vô Địch): bấm 'Cập nhật' hiện modal đấu giá → tự bấm 'Chỉ cập nhật giá gốc' (chống spam click 5s / tối đa 2 lần; hết 2 lần + 5s có lỗi đỏ thì thoát sớm) → nhận update_product_info → attached", async () => {
  const runBidCase = async ({ firstClickIgnored = false, neverEmits = false, errorAfterRetries = null, delayedButtonMs = 0 } = {}) => {
    const clk = makeClock();
    const p = makePage(clk, "live", { emit: null });
    let bidModalOpen = false;
    let onlyClicks = 0;
    const onlyClickTimes = [];
    const progressMsgs = [];
    p.deps.progress = (t) => progressMsgs.push(t);

    const saveOnlyBtn = {
      tagName: "BUTTON",
      textContent: "Chỉ cập nhật giá gốc",
      className: "eds-button eds-button--normal",
      disabled: false,
      getClientRects: () => [{ width: 150, height: 36 }],
      getBoundingClientRect: () => ({ width: 150, height: 36 }),
      getAttribute: () => null,
      click: () => {
        onlyClicks++;
        onlyClickTimes.push(clk.t);
        p.s.log.push("click:Chỉ cập nhật giá gốc");
        if (neverEmits) return;
        if (firstClickIgnored && onlyClicks === 1) return; // lần bấm 1 chưa ăn → modal vẫn mở để thử retry sau 5s
        bidModalOpen = false;
        p.s.saved = true;
        p.s.events.push({ path: "/api/v3/product/update_product_info", status: 200, code: 0, productId: 777, seq: ++p.s.seq });
      },
    };
    const saveAndBidModalBtn = {
      tagName: "BUTTON",
      textContent: "Cập nhật & Đấu giá",
      className: "eds-button eds-button--primary eds-button--normal",
      disabled: false,
      getClientRects: () => [{ width: 150, height: 36 }],
      getBoundingClientRect: () => ({ width: 150, height: 36 }),
      getAttribute: () => null,
      click: () => p.s.log.push("WRONG:modal-bid"),
    };
    const bidModalBox = {
      tagName: "DIV",
      className: "eds-modal__box",
      textContent: "Bạn đã sẵn sàng tham gia\nĐấu Giá Rẻ Vô Địch? Chỉ cập nhật giá gốc Cập nhật & Đấu giá",
      getClientRects: () => [{ width: 420, height: 260 }],
      getBoundingClientRect: () => ({ width: 420, height: 260 }),
      contains: (b) => b === saveOnlyBtn || b === saveAndBidModalBtn,
      querySelector: (sel) => (sel === ".bid-confirm-content" ? { tagName: "DIV" } : null),
      querySelectorAll: (sel) => (sel === "button" ? [saveOnlyBtn, saveAndBidModalBtn] : []),
    };

    const barUpdateBtn = {
      tagName: "BUTTON",
      textContent: "Cập nhật",
      className: "eds-button eds-button--primary eds-button--normal eds-button--outline eds-button--xl-large",
      get disabled() { return !(p.s.confirmedAt !== null && clk.t >= p.s.confirmedAt + 5000 + delayedButtonMs); },
      getClientRects: () => [{ width: 120, height: 40 }],
      getBoundingClientRect: () => ({ width: 120, height: 40 }),
      getAttribute: () => null,
      click: () => {
        p.s.log.push("click:Cập nhật");
        p.s.clickAt ??= clk.t;
        bidModalOpen = true;
      },
    };
    const barBidBtn = {
      tagName: "BUTTON",
      textContent: "Cập nhập & Đấu giá",
      className: "eds-button eds-button--primary eds-button--normal eds-button--xl-large",
      disabled: false,
      getClientRects: () => [{ width: 180, height: 40 }],
      getBoundingClientRect: () => ({ width: 180, height: 40 }),
      getAttribute: () => null,
      click: () => p.s.log.push("WRONG:bar-bid"),
    };
    const buttonBar = {
      tagName: "DIV",
      className: "product-detail-button-container",
      getClientRects: () => [{ width: 900, height: 64 }],
      getBoundingClientRect: () => ({ width: 900, height: 64 }),
      querySelectorAll: (sel) => (sel === "button" ? [barUpdateBtn, barBidBtn] : []),
    };

    // Nối thêm .product-detail-button-container và .eds-modal__box vào DOM giả của makePage
    const origQS = p.deps.ui;
    void origQS;
    const baseDoc = {
      querySelector: (sel) => {
        if (sel === VIDEO_UI.buttonBar) return buttonBar;
        if (sel === VIDEO_UI.input) return p.input;
        if (sel === VIDEO_UI.block) return { get textContent() { return p.s.confirmedAt !== null && clk.t >= p.s.confirmedAt + 5000 ? "00:18" : p.s.confirmedAt !== null ? "Đang xử lý" : "Thêm video"; }, querySelector: (s2) => (s2 === ".video-duration" && p.s.confirmedAt !== null && clk.t >= p.s.confirmedAt + 5000 ? { textContent: "00:18" } : null), querySelectorAll: () => [] };
        if (sel === VIDEO_UI.duration) return p.s.confirmedAt !== null && clk.t >= p.s.confirmedAt + 5000 ? { textContent: "00:18" } : null;
        return null;
      },
      querySelectorAll: (sel) => {
        if (sel === VIDEO_UI.modal) {
          if (p.s.modalAt !== null && clk.t >= p.s.modalAt && p.s.confirmedAt === null) {
            const cBtn = { textContent: "Xác nhận", className: "eds-button eds-button--primary", disabled: false, getClientRects: () => [{}], getAttribute: () => null, click: () => { p.s.log.push("modal-confirm"); p.s.confirmedAt = clk.t; } };
            return [{ textContent: "Chỉnh sửa Video Xác nhận", getClientRects: () => [{}], querySelectorAll: () => [cBtn] }];
          }
          return [];
        }
        if (sel === VIDEO_UI.bidModalBox) return bidModalOpen ? [bidModalBox] : [];
        if (sel === "button") return [barUpdateBtn, barBidBtn, ...(bidModalOpen ? [saveOnlyBtn, saveAndBidModalBtn] : [])];
        if (errorAfterRetries && onlyClicks >= 2 && sel === VIDEO_UI.errorSelectors[0]) {
          return [{ textContent: errorAfterRetries, getClientRects: () => [{}] }];
        }
        return [];
      },
    };
    p.deps.ui = core.makeVideoUi({ document: baseDoc, DataTransfer: FakeDataTransfer, File: FakeFile, Event: FakeEvent });
    const origAssign = p.deps.ui.assignFile;
    p.deps.ui.assignFile = (inp, bytes, name) => { p.s.log.push("assign"); origAssign(inp, bytes, name); };

    const tStart = clk.t;
    const r = await core.attachVideoStep(p.deps, p.job);
    return { r, log: p.s.log, onlyClicks, onlyClickTimes, progressMsgs, elapsed: clk.t - tStart };
  };

  // 1) Ca chuẩn (+ nút Cập nhật bật trễ sau khi video đã ổn định → phát tiến độ 'Đang chờ nút "Cập nhật"…'): bấm Cập nhật → hiện modal → bấm Chỉ cập nhật giá gốc đúng 1 lần → attached
  const okCase = await runBidCase({ delayedButtonMs: 3500 });
  assert.deepEqual([okCase.r.status, okCase.r.productId], ["attached", 777]);
  assert.equal(okCase.onlyClicks, 1);
  assert.equal(okCase.log.some((l) => l.startsWith("WRONG:")), false, okCase.log.join(" | "));
  assert.deepEqual(
    okCase.log.filter((l) => l.startsWith("click:")),
    ["click:Cập nhật", "click:Chỉ cập nhật giá gốc"],
  );
  assert.ok(okCase.progressMsgs.includes('Đang chờ nút "Cập nhật"…'));
  assert.ok(okCase.progressMsgs.includes('Đang bấm "Chỉ cập nhật giá gốc"…'));
  assert.ok(okCase.log.some((l) => l.includes('gặp hộp thoại đấu giá — bấm "Chỉ cập nhật giá gốc"')));

  // 2) [LN-JS-1] Lần bấm đầu bị trượt (modal vẫn mở): chờ đúng >= 5000ms mới bấm lần 2 và thành công
  const retryCase = await runBidCase({ firstClickIgnored: true });
  assert.equal(retryCase.r.status, "attached");
  assert.equal(retryCase.onlyClicks, 2);
  assert.ok(retryCase.onlyClickTimes[1] - retryCase.onlyClickTimes[0] >= 5_000, `khoảng cách 2 lần bấm phải >= 5000ms (${retryCase.onlyClickTimes[1] - retryCase.onlyClickTimes[0]})`);

  // 3) [LN-JS-1] Đã bấm đủ 2 lần + qua 5s mà modal vẫn mở kèm lỗi đỏ ui.errorText() → không bị che lỗi, thoát sớm (~20-25s thay vì treo đủ 60s chờ lưu)
  const errCase = await runBidCase({ neverEmits: true, errorAfterRetries: "Giá SP không hợp lệ để cập nhật" });
  assert.equal(errCase.r.status, "failed");
  assert.equal(errCase.onlyClicks, 2);
  assert.match(errCase.r.reason, /Giá SP không hợp lệ để cập nhật/);
  assert.ok(errCase.elapsed < 30_000, `phải báo lỗi sớm thay vì chờ hết 60s (elapsed=${errCase.elapsed})`);

  // 4) Modal treo cứng không lỗi đỏ và không bao giờ bắn request: chống spam click khoá cứng ở tối đa 2 lần bấm trong suốt 60s chờ
  const capCase = await runBidCase({ neverEmits: true });
  assert.equal(capCase.r.status, "failed");
  assert.equal(capCase.onlyClicks, 2, "tuyệt đối không spam click quá 2 lần");
});
