// video-client.js — gọi máy chủ video cục bộ của app Shopee Upload (GĐ11a): POST /api/video/plan, GET /api/video/file; đúng cổng (Cài đặt, mặc định 17890), đúng X-Api-Token, phân loại lỗi.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import { parsePort, effectivePort, postVideoPlan, fetchVideoFile, getVideoKnown, postVideoKnown, DEFAULT_APP_PORT, MAX_FILE_BYTES, APP_SETTINGS_KEY } from "../video-client.js";

const CFG = { url: "https://hub.example", token: " tok-123 " };
const res = (status, body, extra = {}) => ({
  status,
  json: async () => (typeof body === "string" ? JSON.parse(body) : body),
  text: async () => (typeof body === "string" ? body : JSON.stringify(body)),
  arrayBuffer: async () => body,
  ...extra,
});

test("parsePort / effectivePort: số nguyên 1024–65535 (số hoặc chuỗi) hợp lệ; rỗng → null (mặc định 17890); sai → undefined; cài đặt hỏng thì dùng mặc định", () => {
  assert.equal(DEFAULT_APP_PORT, 17890);
  assert.equal(APP_SETTINGS_KEY, "appSettings");
  assert.deepEqual([parsePort("18000"), parsePort(" 17890 "), parsePort(65535), parsePort(1024)], [18000, 17890, 65535, 1024]);
  assert.deepEqual([parsePort(""), parsePort("  "), parsePort(null), parsePort(undefined)], [null, null, null, null]);
  for (const bad of ["1023", "65536", "abc", "12.5", "-1", "1e4", 80, {}, "0x1F90"]) assert.equal(parsePort(bad), undefined, String(bad));
  assert.equal(effectivePort({ port: 18000 }), 18000);
  assert.equal(effectivePort({}), 17890);
  assert.equal(effectivePort(undefined), 17890);
  assert.equal(effectivePort({ port: 80 }), 17890);
  assert.equal(effectivePort({ port: "bậy" }), 17890);
});

test("postVideoPlan: POST http://127.0.0.1:<cổng>/api/video/plan, header X-Api-Token = token Hub (đã trim), body { shopId, items }; trả items của app", async () => {
  const calls = [];
  const fetchImpl = async (url, init) => { calls.push([url, init]); return res(200, { items: [{ productId: 1, sku: "A", status: "ready" }] }); };
  const r = await postVideoPlan(CFG, { port: 18000 }, 7, [{ productId: 1, sku: "A", kind: "live" }], { fetchImpl });
  assert.deepEqual([r.ok, r.items], [true, [{ productId: 1, sku: "A", status: "ready" }]]);
  assert.equal(calls[0][0], "http://127.0.0.1:18000/api/video/plan");
  assert.equal(calls[0][1].method, "POST");
  assert.equal(calls[0][1].headers["X-Api-Token"], "tok-123");
  assert.deepEqual(JSON.parse(calls[0][1].body), { shopId: 7, items: [{ productId: 1, sku: "A", kind: "live" }] });
  await postVideoPlan(CFG, {}, 7, [], { fetchImpl });
  assert.equal(calls[1][0], "http://127.0.0.1:17890/api/video/plan");                         // không cấu hình cổng → 17890
});

test("postVideoPlan: app không chạy / sai cổng / quá giờ → unreachable kèm 'Chưa mở app Shopee Upload / sai cổng (127.0.0.1:cổng)'; 401 / 403 → auth; 5xx / 4xx → bad kèm lý do app; thiếu items → bad; chưa có token → nocfg (không gọi)", async () => {
  const down = await postVideoPlan(CFG, { port: 18001 }, 7, [], { fetchImpl: async () => { throw new TypeError("Failed to fetch"); } });
  assert.deepEqual([down.ok, down.kind], [false, "unreachable"]);
  assert.match(down.reason, /^Chưa mở app Shopee Upload \/ sai cổng \(127\.0\.0\.1:18001\)/);
  const slow = await postVideoPlan(CFG, {}, 7, [], { fetchImpl: (u, init) => new Promise((_, rej) => init.signal.addEventListener("abort", () => rej(Object.assign(new Error("aborted"), { name: "AbortError" })))), timeoutMs: 20 });
  assert.match(slow.reason, /sai cổng \(127\.0\.0\.1:17890, quá giờ\)/);
  for (const status of [401, 403]) {
    const r = await postVideoPlan(CFG, {}, 7, [], { fetchImpl: async () => res(status, {}) });
    assert.deepEqual([r.ok, r.kind, r.status], [false, "auth", status]);
    assert.match(r.reason, /từ chối token/);
  }
  const e500 = await postVideoPlan(CFG, {}, 7, [], { fetchImpl: async () => res(500, { reason: "Hub lỗi" }) });
  assert.deepEqual([e500.ok, e500.kind], [false, "bad"]);
  assert.match(e500.reason, /HTTP 500: Hub lỗi/);
  const e400 = await postVideoPlan(CFG, {}, 7, [], { fetchImpl: async () => res(400, "không phải json") });
  assert.match(e400.reason, /HTTP 400: không phải json/);
  const noItems = await postVideoPlan(CFG, {}, 7, [], { fetchImpl: async () => res(200, { khac: 1 }) });
  assert.deepEqual([noItems.ok, noItems.kind], [false, "bad"]);
  const notJson = await postVideoPlan(CFG, {}, 7, [], { fetchImpl: async () => res(200, "x", { json: async () => { throw new Error("bad json"); } }) });
  assert.equal(notJson.ok, false);
  let called = 0;
  for (const cfg of [{}, { token: "" }, { token: "   " }, undefined]) {
    const r = await postVideoPlan(cfg, {}, 7, [], { fetchImpl: async () => { called++; return res(200, { items: [] }); } });
    assert.deepEqual([r.ok, r.kind], [false, "nocfg"]);
  }
  assert.equal(called, 0);
});

test("fetchVideoFile: GET http://127.0.0.1:<cổng>/api/video/file?shopId=&itemId= kèm X-Api-Token → bytes; 409 → refused kèm lý do của app; 401 → auth; rỗng / quá 31 MB → bad; app đóng → unreachable", async () => {
  const calls = [];
  const bytes = new Uint8Array([1, 2, 3, 4]);
  const r = await fetchVideoFile(CFG, { port: 18000 }, 7, 46522336894, { fetchImpl: async (url, init) => { calls.push([url, init]); return res(200, bytes.buffer); } });
  assert.equal(r.ok, true);
  assert.deepEqual([...r.bytes], [1, 2, 3, 4]);
  assert.equal(calls[0][0], "http://127.0.0.1:18000/api/video/file?shopId=7&itemId=46522336894");
  assert.deepEqual([calls[0][1].method, calls[0][1].headers["X-Api-Token"]], ["GET", "tok-123"]);
  const refused = await fetchVideoFile(CFG, {}, 7, 1, { fetchImpl: async () => res(409, { reason: "video đang ghi dở / lệch" }) });
  assert.deepEqual([refused.ok, refused.kind, refused.status], [false, "refused", 409]);
  assert.match(refused.reason, /App không cho gắn video này: video đang ghi dở \/ lệch/);
  const plain = await fetchVideoFile(CFG, {}, 7, 1, { fetchImpl: async () => res(409, "quá 30 MB") });
  assert.match(plain.reason, /quá 30 MB/);
  const auth = await fetchVideoFile(CFG, {}, 7, 1, { fetchImpl: async () => res(401, {}) });
  assert.equal(auth.kind, "auth");
  const empty = await fetchVideoFile(CFG, {}, 7, 1, { fetchImpl: async () => res(200, new ArrayBuffer(0)) });
  assert.match(empty.reason, /rỗng/);
  const big = await fetchVideoFile(CFG, {}, 7, 1, { fetchImpl: async () => res(200, new ArrayBuffer(MAX_FILE_BYTES + 1)) });
  assert.match(big.reason, /quá lớn/);
  const down = await fetchVideoFile(CFG, { port: 18002 }, 7, 1, { fetchImpl: async () => { throw new TypeError("Failed to fetch"); } });
  assert.deepEqual([down.ok, down.kind], [false, "unreachable"]);
  assert.match(down.reason, /127\.0\.0\.1:18002/);
  const server = await fetchVideoFile(CFG, {}, 7, 1, { fetchImpl: async () => res(503, { error: "bận" }) });
  assert.match(server.reason, /HTTP 503: bận/);
  assert.deepEqual((await fetchVideoFile({}, {}, 7, 1, { fetchImpl: async () => res(200, bytes.buffer) })).kind, "nocfg");

  // Truyền productId → gắn thêm &productId=... đã encode/trim để mỗi SP trên cùng shop có MD5 riêng; rỗng / null → giữ nguyên URL cũ
  const pidCalls = [];
  const captureFetch = async (url, init) => { pidCalls.push(url); void init; return res(200, bytes.buffer); };
  await fetchVideoFile(CFG, { port: 18000 }, 7, 46522336894, { productId: 99887766, fetchImpl: captureFetch });
  await fetchVideoFile(CFG, { port: 18000 }, 7, 46522336894, { productId: " p/1 ", fetchImpl: captureFetch });
  await fetchVideoFile(CFG, { port: 18000 }, 7, 46522336894, { productId: null, fetchImpl: captureFetch });
  await fetchVideoFile(CFG, { port: 18000 }, 7, 46522336894, { productId: "   ", fetchImpl: captureFetch });
  assert.deepEqual(pidCalls, [
    "http://127.0.0.1:18000/api/video/file?shopId=7&itemId=46522336894&productId=99887766",
    "http://127.0.0.1:18000/api/video/file?shopId=7&itemId=46522336894&productId=p%2F1",
    "http://127.0.0.1:18000/api/video/file?shopId=7&itemId=46522336894",
    "http://127.0.0.1:18000/api/video/file?shopId=7&itemId=46522336894",
  ]);
});

test("getVideoKnown / postVideoKnown: gửi X-Api-Token, lọc ID nguyên dương an toàn, lỗi mạng / 404 trả { ok:false } không ném", async () => {
  const calls = [];
  const fetchOk = async (url, init) => {
    calls.push([url, init]);
    if (init.method === "GET") return res(200, { ids: [101, 0, -3, "bad", 202.5, 303] });
    return res(200, { ok: true, count: 2 });
  };
  const g = await getVideoKnown(CFG, { port: 18005 }, 7, { fetchImpl: fetchOk });
  assert.deepEqual(g, { ok: true, ids: [101, 303] });
  assert.equal(calls[0][0], "http://127.0.0.1:18005/api/video/known?shopId=7");
  assert.equal(calls[0][1].headers["X-Api-Token"], "tok-123");

  const p = await postVideoKnown(CFG, { port: 18005 }, 7, [101, -1, 0, "x", 202], { fetchImpl: fetchOk });
  assert.deepEqual(p, { ok: true, count: 2 });
  assert.equal(calls[1][0], "http://127.0.0.1:18005/api/video/known");
  assert.equal(calls[1][1].method, "POST");
  assert.equal(calls[1][1].headers["X-Api-Token"], "tok-123");
  assert.deepEqual(JSON.parse(calls[1][1].body), { shopId: 7, ids: [101, 202] });

  const empty = await postVideoKnown(CFG, {}, 7, [0, -2, "x"], { fetchImpl: async () => { throw new Error("không được gọi"); } });
  assert.deepEqual(empty, { ok: true, count: 0 });
  assert.deepEqual(await getVideoKnown({}, {}, 7, { fetchImpl: async () => { throw new Error("không được gọi"); } }), { ok: false, ids: [] });
  assert.deepEqual(await postVideoKnown({}, {}, 7, [1], { fetchImpl: async () => { throw new Error("không được gọi"); } }), { ok: false });

  assert.deepEqual(await getVideoKnown(CFG, {}, 7, { fetchImpl: async () => res(404, {}) }), { ok: false, ids: [] });
  assert.deepEqual(await getVideoKnown(CFG, {}, 7, { fetchImpl: async () => { throw new TypeError("Failed to fetch"); } }), { ok: false, ids: [] });
  assert.deepEqual(await postVideoKnown(CFG, {}, 7, [1], { fetchImpl: async () => res(404, {}) }), { ok: false });
  assert.deepEqual(await postVideoKnown(CFG, {}, 7, [1], { fetchImpl: async () => { throw new TypeError("Failed to fetch"); } }), { ok: false });
});
