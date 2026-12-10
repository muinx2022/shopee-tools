// GĐ8: tải ảnh gốc (source-images.js) — extension chỉ gọi CDN và trả bytes base64 cho app; không còn hàng đợi / Hub.
// Chạy: node --test extensions/shopee-harvest/tests/*.test.mjs (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import {
  createImageFetcher, detectImageType, classifyCdn, bytesToBase64, isValidImageId, LIMITS, CDN_BASE,
} from "../source-images.js";

const ID = "vn-11134207-7r98o-lxabcdefghij01";
const JPEG = Uint8Array.from([0xff, 0xd8, 0xff, 0xe0, 1, 2, 3, 4, 5, 6, 0xff, 0xd9]);
const PNG = Uint8Array.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0, 0, 0, 0]);
const WEBP = Uint8Array.from([0x52, 0x49, 0x46, 0x46, 4, 0, 0, 0, 0x57, 0x45, 0x42, 0x50, 0, 0]);

/** fetch giả: ghi lại lời gọi, trả Response do `reply(url, init)` quyết định (hoặc ném). */
const fakeFetch = (reply) => {
  const calls = [];
  const fn = async (url, init) => { calls.push({ url, init }); return reply(url, init); };
  fn.calls = calls;
  return fn;
};
const respond = (body, { status = 200, headers = {} } = {}) => new Response(body, { status, headers });

// ── Luật mã + loại ảnh + phân loại CDN ────────────────────────────────────────────────────────────────────────────────

test("isValidImageId: chỉ chữ-số-gạch, 8..128 ký tự, không có dấu phân cách đường dẫn", () => {
  assert.equal(isValidImageId(ID), true);
  assert.equal(isValidImageId("sg-11134201-7ra2y-mbeyy7otok7la0"), true);
  for (const bad of ["", "short", "a/../b-aaaaaaaa", "https://x/y", "vn-1134207-aaaa bbbb", "-vn-11134207-abc", ".vn-11134207-abc", null, undefined, 42, "a".repeat(129)]) {
    assert.equal(isValidImageId(bad), false, String(bad));
  }
});

test("detectImageType: JPEG / PNG / WebP theo byte đầu; còn lại null", () => {
  assert.equal(detectImageType(JPEG), "image/jpeg");
  assert.equal(detectImageType(PNG), "image/png");
  assert.equal(detectImageType(WEBP), "image/webp");
  assert.equal(detectImageType(new TextEncoder().encode("<html>chặn</html>")), null);
  assert.equal(detectImageType(new Uint8Array(0)), null);
  assert.equal(detectImageType(null), null);
});

test("classifyCdn: chỉ 404 / 410 là lỗi riêng ảnh; chặn / lỗi máy chủ là lỗi tạm", () => {
  assert.equal(classifyCdn(200).kind, "ok");
  for (const s of [404, 410]) assert.equal(classifyCdn(s).kind, "bad", String(s));
  for (const s of [0, 401, 403, 407, 408, 429, 500, 502, 503]) assert.equal(classifyCdn(s).kind, "temp", String(s));
});

test("bytesToBase64: khớp Buffer với mảng lớn (cắt khúc, không tràn stack)", () => {
  const big = new Uint8Array(3 * 1024 * 1024 + 7).map((_, i) => (i * 31) & 0xff);
  assert.equal(bytesToBase64(big), Buffer.from(big).toString("base64"));
  assert.equal(bytesToBase64(new Uint8Array(0)), "");
});

// ── fetchImage ────────────────────────────────────────────────────────────────────────────────────────────────────────

test("fetchImage: tải đúng URL cf.shopee.vn/file/<id>, không gửi cookie, trả bytes base64 + loại thật", async () => {
  const f = fakeFetch(() => respond(JPEG, { headers: { "content-length": String(JPEG.length) } }));
  const r = await createImageFetcher({ fetchImpl: f }).fetchImage(ID);
  assert.equal(r.ok, true);
  assert.equal(r.contentType, "image/jpeg");
  assert.equal(r.size, JPEG.length);
  assert.deepEqual(new Uint8Array(Buffer.from(r.base64, "base64")), JPEG);
  assert.equal(f.calls.length, 1);
  assert.equal(f.calls[0].url, CDN_BASE + ID);
  assert.equal(f.calls[0].init.credentials, "omit");
  assert.equal(f.calls[0].init.method, "GET");
});

test("fetchImage: PNG và WebP đều nhận (GĐ8 lưu ổ, không còn kén JPEG / PNG như kho Hub)", async () => {
  for (const [bytes, type] of [[PNG, "image/png"], [WEBP, "image/webp"]]) {
    const r = await createImageFetcher({ fetchImpl: fakeFetch(() => respond(bytes)) }).fetchImage(ID);
    assert.equal(r.ok, true, type);
    assert.equal(r.contentType, type);
  }
});

test("fetchImage: JPEG có dữ liệu thừa sau EOI (> 64 byte) vẫn là ảnh — khớp bộ nhận diện C# (GĐ8.1)", async () => {
  // Ext nhận ảnh theo byte đầu và KHÔNG kiểm đuôi; C# `LocalImageInfo.Detect` cũng chấp nhận dữ liệu thừa sau EOI. Hai bên phải cùng kết luận.
  const withTail = Uint8Array.from([...JPEG, ...Array.from({ length: 300 }, (_, i) => i % 200)]);
  assert.equal(detectImageType(withTail), "image/jpeg");
  const r = await createImageFetcher({ fetchImpl: fakeFetch(() => respond(withTail)) }).fetchImage(ID);
  assert.equal(r.ok, true);
  assert.equal(r.contentType, "image/jpeg");
  assert.equal(r.size, withTail.length);
});

test("fetchImage: CDN 404 / 410 → gone (lỗi riêng ảnh)", async () => {
  for (const status of [404, 410]) {
    const r = await createImageFetcher({ fetchImpl: fakeFetch(() => respond("", { status })) }).fetchImage(ID);
    assert.equal(r.ok, false);
    assert.equal(r.kind, "gone", String(status));
    assert.match(r.reason, new RegExp(String(status)));
  }
});

test("fetchImage: CDN 401 / 403 / 407 / 429 / 5xx → temp (CDN chặn, giữ ảnh cho lượt sau)", async () => {
  for (const status of [401, 403, 407, 408, 429, 500, 503]) {
    const r = await createImageFetcher({ fetchImpl: fakeFetch(() => respond("", { status })) }).fetchImage(ID);
    assert.equal(r.kind, "temp", String(status));
  }
});

test("fetchImage: mất mạng (fetch ném) → temp, không ném", async () => {
  const r = await createImageFetcher({ fetchImpl: fakeFetch(() => { throw new TypeError("Failed to fetch"); }) }).fetchImage(ID);
  assert.equal(r.ok, false);
  assert.equal(r.kind, "temp");
  assert.match(r.reason, /Failed to fetch/);
});

test("fetchImage: 200 mà là trang HTML (CDN chặn) → temp, KHÔNG phải lỗi riêng ảnh", async () => {
  const r = await createImageFetcher({ fetchImpl: fakeFetch(() => respond("<html>captcha</html>", { headers: { "content-type": "text/html" } })) }).fetchImage(ID);
  assert.equal(r.kind, "temp");
  assert.match(r.reason, /không phải ảnh/);
});

test("fetchImage: ảnh quá trần (theo content-length hoặc đếm byte khi không có) → tooLarge", async () => {
  const limits = { ...LIMITS, maxBytes: 8 };
  const byHeader = await createImageFetcher({ fetchImpl: fakeFetch(() => respond(JPEG, { headers: { "content-length": "999" } })), limits }).fetchImage(ID);
  assert.equal(byHeader.kind, "tooLarge");
  // Không content-length (stream): vẫn chặn khi đếm quá trần.
  const stream = new ReadableStream({ start(c) { c.enqueue(JPEG.subarray(0, 6)); c.enqueue(JPEG.subarray(6)); c.close(); } });
  const byCount = await createImageFetcher({ fetchImpl: fakeFetch(() => new Response(stream)), limits }).fetchImage(ID);
  assert.equal(byCount.kind, "tooLarge");
});

test("fetchImage: content-length khác số byte nhận được (tải dở) → temp", async () => {
  const r = await createImageFetcher({ fetchImpl: fakeFetch(() => respond(JPEG.subarray(0, 6), { headers: { "content-length": String(JPEG.length) } })) }).fetchImage(ID);
  assert.equal(r.kind, "temp");
  assert.match(r.reason, /dở/);
});

test("fetchImage: mã sai luật → gone NGAY, không gọi CDN", async () => {
  const f = fakeFetch(() => respond(JPEG));
  const r = await createImageFetcher({ fetchImpl: f }).fetchImage("../../etc/passwd");
  assert.equal(r.kind, "gone");
  assert.equal(f.calls.length, 0);
});

test("fetchImage: quá giờ → huỷ request, temp (không treo)", async () => {
  const f = fakeFetch((_, init) => new Promise((_res, rej) => init.signal.addEventListener("abort", () => rej(Object.assign(new Error("aborted"), { name: "AbortError" })))));
  const t0 = Date.now();
  const r = await createImageFetcher({ fetchImpl: f, limits: { ...LIMITS, timeoutMs: 40 } }).fetchImage(ID);
  assert.equal(r.kind, "temp");
  assert.match(r.reason, /quá/);
  assert.ok(Date.now() - t0 < 2000);
});

test("abort(): lệnh Dừng của app huỷ ảnh đang tải → temp 'Đã dừng'", async () => {
  const f = fakeFetch((_, init) => new Promise((_res, rej) => init.signal.addEventListener("abort", () => rej(Object.assign(new Error("aborted"), { name: "AbortError" })))));
  const fetcher = createImageFetcher({ fetchImpl: f, limits: { ...LIMITS, timeoutMs: 60_000 } });
  const pending = fetcher.fetchImage(ID);
  await new Promise((r) => setTimeout(r, 10));
  fetcher.abort();
  const r = await pending;
  assert.equal(r.kind, "temp");
  assert.match(r.reason, /dừng/i);
});

test("extension không còn đụng Hub khi tải ảnh: mọi request chỉ tới cf.shopee.vn", async () => {
  const f = fakeFetch(() => respond(JPEG));
  await createImageFetcher({ fetchImpl: f }).fetchImage(ID);
  for (const c of f.calls) {
    assert.match(c.url, /^https:\/\/cf\.shopee\.vn\/file\//);
    assert.equal(/source-images|api\.schedra|X-Api-Token/i.test(JSON.stringify(c)), false);
  }
});
