// Shopee Seller Sync — hub-client.js với fetch GIẢ: chia phần, gửi lần lượt, phần lỗi thì dừng (không gửi phần cuối → Hub không chốt),
// không gửi cookie lên Hub, phân loại phản hồi.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import { normalizeHubUrl, hubPermissionPattern, isHubConfigured, classifyHttp, buildParts, pushSnapshot, testHub, SELLER_SHOPS } from "../hub-client.js";

const CFG = { url: "https://hub.example.com/x", token: " tok " };

const fakeFetch = (handler) => {
  const calls = [];
  const fn = async (url, init) => {
    calls.push({ url, init, body: init.body === undefined ? undefined : JSON.parse(init.body) });
    const r = await handler(url, init, calls.length);
    return { status: r.status, json: async () => { if (r.json === undefined) throw new Error("no json"); return r.json; } };
  };
  fn.calls = calls;
  return fn;
};

const snap = (n) => ({
  shopId: 214522044, shopName: "ngxuanmui", shopUserId: 214525799, completeStatuses: ["live", "draft"],
  items: Array.from({ length: n }, (_, i) => ({ itemId: i + 1, name: "a", parentSku: `B${i}`, status: "live" })),
});

const finalOk = (body) => ({ syncId: body.syncId, part: body.part, upserted: body.items.length, finalized: body.final, gone: 0, counts: {} });

test("normalizeHubUrl / quyền host / cấu hình", () => {
  assert.equal(normalizeHubUrl("https://hub.example.com/abc"), "https://hub.example.com");
  assert.equal(normalizeHubUrl("http://localhost:8088"), "http://localhost:8088");
  assert.equal(normalizeHubUrl("http://hub.example.com"), null);
  assert.equal(hubPermissionPattern("https://hub.example.com:8443/x"), "https://hub.example.com/*");
  assert.equal(isHubConfigured(CFG), true);
  assert.equal(isHubConfigured({ url: CFG.url, token: "  " }), false);
});

test("buildParts: chia theo cỡ phần, cùng syncId, chỉ phần cuối có final + completeStatuses; 0 SP vẫn có 1 phần cuối", () => {
  const parts = buildParts(snap(5), "s1", 2);
  assert.deepEqual(parts.map((p) => [p.part, p.final, p.items.length, p.completeStatuses]), [
    [0, false, 2, null], [1, false, 2, null], [2, true, 1, ["live", "draft"]],
  ]);
  assert.ok(parts.every((p) => p.syncId === "s1" && p.shopName === "ngxuanmui" && p.shopUserId === 214525799));
  const empty = buildParts(snap(0), "s2", 2);
  assert.equal(empty.length, 1);
  assert.equal(empty[0].final, true);
  assert.deepEqual(empty[0].items, []);
});

test("pushSnapshot: gửi lần lượt từng phần tới /api/seller-shops/{shopId}/sync với token; không có cookie trong request", async () => {
  const f = fakeFetch((_, init) => ({ status: 200, json: finalOk(JSON.parse(init.body)) }));
  const r = await pushSnapshot(CFG, snap(5), { fetchImpl: f, partSize: 2, syncId: "abc" });
  assert.equal(r.kind, "ok");
  assert.equal(r.parts, 3);
  assert.deepEqual(f.calls.map((c) => c.url), Array(3).fill(`https://hub.example.com${SELLER_SHOPS}/214522044/sync`));
  assert.deepEqual(f.calls.map((c) => c.body.part), [0, 1, 2]);
  for (const c of f.calls) {
    assert.equal(c.init.method, "POST");
    assert.equal(c.init.headers["X-Api-Token"], "tok");
    assert.equal(c.init.credentials, undefined);
    assert.ok(!Object.keys(c.init.headers).some((h) => /cookie/i.test(h)));
    assert.ok(!/SPC_/.test(c.init.body));
  }
});

test("pushSnapshot: phần giữa lỗi (5xx / 400 / mất mạng) → DỪNG, không gửi phần cuối", async () => {
  for (const [name, respond] of [
    ["503", () => ({ status: 503, json: { error: "pg-unavailable" } })],
    ["400", () => ({ status: 400, json: { error: "bad-item", index: 3, reason: "status" } })],
    ["mạng", () => { throw new Error("Failed to fetch"); }],
  ]) {
    const f = fakeFetch((_, init, n) => (n === 2 ? respond() : { status: 200, json: finalOk(JSON.parse(init.body)) }));
    const r = await pushSnapshot(CFG, snap(5), { fetchImpl: f, partSize: 2, syncId: "x" });
    assert.notEqual(r.kind, "ok", name);
    assert.equal(r.sentParts, 1, name);
    assert.equal(f.calls.length, 2, name);
    assert.ok(!f.calls.some((c) => c.body.final), name);
  }
  const f = fakeFetch(() => ({ status: 400, json: { error: "bad-item", index: 3, reason: "status" } }));
  assert.match((await pushSnapshot(CFG, snap(1), { fetchImpl: f })).reason, /bad-item mục 3: status/);
});

test("pushSnapshot: 409 sync-incomplete ở phần cuối / Hub không chốt → không báo thành công", async () => {
  const f = fakeFetch((_, init) => {
    const b = JSON.parse(init.body);
    return b.final ? { status: 409, json: { error: "sync-incomplete" } } : { status: 200, json: finalOk(b) };
  });
  assert.equal((await pushSnapshot(CFG, snap(3), { fetchImpl: f, partSize: 2 })).kind, "bad");
  const g = fakeFetch((_, init) => ({ status: 200, json: { ...finalOk(JSON.parse(init.body)), finalized: false } }));
  assert.equal((await pushSnapshot(CFG, snap(1), { fetchImpl: g })).kind, "bad");
});

test("pushSnapshot: chưa cấu hình / thiếu shop_id → không gọi Hub", async () => {
  const f = fakeFetch(() => ({ status: 200, json: {} }));
  assert.equal((await pushSnapshot({ url: "", token: "t" }, snap(1), { fetchImpl: f })).kind, "nocfg");
  assert.equal((await pushSnapshot(CFG, { ...snap(1), shopId: null }, { fetchImpl: f })).kind, "bad");
  assert.equal(f.calls.length, 0);
});

test("classifyHttp + testHub", async () => {
  assert.equal(classifyHttp(200, {}).kind, "ok");
  assert.equal(classifyHttp(401, null).kind, "auth");
  assert.equal(classifyHttp(503, null).kind, "temp");
  assert.equal(classifyHttp(409, { error: "sync-incomplete" }).kind, "bad");
  const f = fakeFetch(() => ({ status: 401 }));
  assert.equal((await testHub(CFG, { fetchImpl: f })).kind, "auth");
  assert.equal(f.calls[0].url, `https://hub.example.com${SELLER_SHOPS}`);
  assert.equal(f.calls[0].init.method, "GET");
});
