// Giữ chỗ (claim) yêu cầu xoá SP đang bán — phía extension seller-sync: (1) core.deleteLive GIỮ CHỖ trước lô 1 và GIA HẠN trước mỗi lô, bên khác đang giữ ⇒ không xoá gì / dừng;
// (2) hub-client: claimDeleteRequest phân loại 200 / 409 claimed / 409 not-pending, normalizeDeleteResult mang `executor`; (3) nối dây background + content.
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";
import { claimDeleteRequest, normalizeDeleteResult, CLAIM_LEASE_MINUTES } from "../hub-client.js";

const SRC = readSrc(fileURLToPath(new URL("../sync-core.js", import.meta.url)));
const ctx0 = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Map, Error, Promise, encodeURIComponent, console });
vm.runInContext(SRC, ctx0);
const core = ctx0.__shopeeSellerSyncCore;
const ok = (data) => ({ code: 0, message: "succ", data });
const ids = (n, from = 46_522_336_800) => Array.from({ length: n }, (_, i) => from + i);

const mk = (n, { claim } = {}) => {
  const live = ids(n);
  const posts = [];
  const claims = [];
  const fetchJson = async (url) => {
    const u = new URL(url);
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 7, name: "shop7" });
    if (u.pathname.endsWith("/search_product_list")) return ok({ products: live.map((id) => ({ id, name: `L${id}`, parent_sku: `S${id}` })), page_info: { cursor: "", total: live.length } });
    if (u.pathname.endsWith("/get_draft_product_list")) return ok({ products: [], page_info: { total: 0, page_number: 1 } });
    throw new Error("URL lạ " + url);
  };
  const postJson = async (_url, body) => {
    posts.push(body.product_id_list);
    for (const id of body.product_id_list) { const i = live.indexOf(id); if (i >= 0) live.splice(i, 1); }
    return { status: 200, json: { code: 0, message: "success", data: {} } };
  };
  const hubItems = ids(n).map((id) => ({ itemId: id, sku: `S${id}`, name: `L${id}` }));
  const getPending = async () => ({ ok: true, pending: { requestId: 5, shopId: 7, createdAt: "2026-11-27T01:00:00Z", days: 90, items: hubItems, excluded: [], mode: "unsold" } });
  const getCurrent = async () => ({ ok: true, current: { requestId: 5, shopId: 7, status: "pending", createdAt: "2026-11-27T01:00:00Z", mode: "unsold" } });
  const claimFn = claim === null ? undefined : async (shopId, requestId) => { claims.push({ shopId, requestId }); return claim ? claim(claims.length) : { ok: true }; };
  const deps = { fetchJson, postJson, getPending, getCurrent, claim: claimFn, bridgePing: async () => true, cds: "cds", sleep: async () => {}, random: () => 0.5, log: () => {} };
  return { deps, posts, claims, live };
};

test("deleteLive giữ chỗ TRƯỚC lô 1 và gia hạn trước MỖI lô (45 SP = 3 lô ⇒ 1 + 3 lần claim)", async () => {
  const w = mk(45);
  const prep = await core.prepareDeleteLive(w.deps);
  assert.equal(prep.ok, true, prep.error);
  const r = await core.deleteLive(w.deps, prep.plan, "45");
  assert.equal(w.posts.length, 3);
  assert.equal(w.claims.length, 4);
  assert.ok(w.claims.every((c) => c.shopId === 7 && c.requestId === 5));
  assert.equal(r.report.verified, true);
  assert.equal(r.report.deletedItemIds.length, 45);
});

test("bên khác đang giữ chỗ lúc đầu ⇒ KHÔNG gửi POST nào", async () => {
  const w = mk(5, { claim: () => ({ ok: false, claimed: true, reason: "đang được bên khác xử lý (orders:MAY1)" }) });
  const prep = await core.prepareDeleteLive(w.deps);
  const r = await core.deleteLive(w.deps, prep.plan, "5");
  assert.equal(w.posts.length, 0);
  assert.equal(r.ok === true && r.report?.deletedItemIds?.length > 0, false);
});

test("mất giữ chỗ giữa chừng (lô 2 bị từ chối) ⇒ dừng sau lô 1", async () => {
  const w = mk(45, { claim: (n) => (n >= 3 ? { ok: false, claimed: true, reason: "bên khác" } : { ok: true }) });   // #1 trước lô 1, #2 beforeBatch lô 1, #3 beforeBatch lô 2 bị từ chối
  const prep = await core.prepareDeleteLive(w.deps);
  const r = await core.deleteLive(w.deps, prep.plan, "45");
  assert.equal(w.posts.length, 1);
  assert.equal(r.report.stopped, true);
});

test("không có deps.claim (cấu hình cũ) ⇒ vẫn chạy như trước", async () => {
  const w = mk(3, { claim: null });
  const prep = await core.prepareDeleteLive(w.deps);
  await core.deleteLive(w.deps, prep.plan, "3");
  assert.equal(w.posts.length, 1);
});

// ── hub-client ───────────────────────────────────────────────────────────────────────────────────────────────────────

const cfg = { url: "https://hub.example.com", token: "t" };
const fakeFetch = (status, json, spy) => async (url, init) => { spy?.push({ url, init }); return { status, ok: status < 300, json: async () => json, text: async () => JSON.stringify(json) }; };

test("claimDeleteRequest: 200 ok; 409 claimed ⇒ claimed; 409 not-pending ⇒ bad; lỗi mạng ⇒ temp; gửi executor + lease", async () => {
  const spy = [];
  const r = await claimDeleteRequest(cfg, 7, 5, "seller-sync:abc", { fetchImpl: fakeFetch(200, { executor: "seller-sync:abc", claimUntil: "2026-12-03T00:00:00Z" }, spy) });
  assert.equal(r.kind, "ok");
  assert.match(spy[0].url, /\/api\/seller-shops\/7\/delete-requests\/5\/claim$/);
  assert.equal(spy[0].init.method, "POST");
  assert.deepEqual(JSON.parse(spy[0].init.body), { executor: "seller-sync:abc", leaseMinutes: CLAIM_LEASE_MINUTES });
  const c = await claimDeleteRequest(cfg, 7, 5, "x", { fetchImpl: fakeFetch(409, { error: "delete-request-claimed", claimedBy: "orders:M1" }) });
  assert.equal(c.kind, "claimed");
  assert.equal(c.claimedBy, "orders:M1");
  const n = await claimDeleteRequest(cfg, 7, 5, "x", { fetchImpl: fakeFetch(409, { error: "delete-request-not-pending" }) });
  assert.equal(n.kind, "bad");
  const t = await claimDeleteRequest(cfg, 7, 5, "x", { fetchImpl: async () => { throw new Error("mạng"); } });
  assert.equal(t.kind, "temp");
  assert.equal((await claimDeleteRequest(cfg, 0, 5, "x", { fetchImpl: fakeFetch(200, {}) })).kind, "bad");
  assert.equal((await claimDeleteRequest(cfg, 7, 5, " ", { fetchImpl: fakeFetch(200, {}) })).kind, "bad");
});

test("normalizeDeleteResult mang `executor` (cắt 80 ký tự); không có thì không thêm khoá", () => {
  const base = { shopId: 7, requestId: 5, deletedItemIds: [1], notDeletedItemIds: [], attemptedItemIds: [1], verified: true, stopped: false, message: "m" };
  assert.equal(normalizeDeleteResult({ ...base, executor: "seller-sync:abc" }).body.executor, "seller-sync:abc");
  assert.equal("executor" in normalizeDeleteResult(base).body, false);
  assert.equal(normalizeDeleteResult({ ...base, executor: "x".repeat(200) }).body.executor.length, 80);
});

// ── nguồn: background + content nối dây ──────────────────────────────────────────────────────────────────────────────

test("background.js: có SELLER_DEL_REQ_CLAIM (chỉ từ trang Seller Centre) và gắn executor vào kết quả; content.js truyền deps.claim", () => {
  const bg = fs.readFileSync(fileURLToPath(new URL("../background.js", import.meta.url)), "utf8");
  assert.match(bg, /case "SELLER_DEL_REQ_CLAIM"/);
  assert.match(bg, /claimDeleteRequest\(await hubSettings\(\), msg\.shopId, msg\.requestId, await executorName\(\)\)/);
  assert.match(bg, /\{ \.\.\.msg, executor: await executorName\(\) \}/);
  const ct = fs.readFileSync(fileURLToPath(new URL("../content.js", import.meta.url)), "utf8");
  assert.match(ct, /claim: claimRequest/);
});
