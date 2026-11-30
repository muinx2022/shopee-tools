// page-bridge.js — phần NGHE của "Gắn video" (GĐ11b): chỉ chuyển { path, status, code, product_id } của POST /api/… (trừ path chứa /get_ /search_ /check_), chỉ cùng origin, chỉ khi content bật (watch) — và CHỈ khi bật mới bọc fetch / XHR (tắt thì trả về đúng hàm gốc),
// không chuyển body / header / cookie, không đổi gì của request / response của trang, và KHÔNG đổi hành vi POST sẵn có của cầu nối (ping / req).
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const BRIDGE = readSrc(fileURLToPath(new URL("../page-bridge.js", import.meta.url)));
const ORIGIN = "https://banhang.shopee.vn";
const TAG = "shopee-seller-sync/bridge/v1";
const tick = () => new Promise((r) => setTimeout(r, 0));
const settle = async () => { for (let i = 0; i < 10; i++) await tick(); };

/** Fake XMLHttpRequest: open / send ghi lại, addEventListener giữ listener, finish(status, text) phát loadend. */
class FakeXhr {
  constructor() { this.ls = {}; this.status = 0; this.responseText = ""; this.responseType = ""; FakeXhr.all.push(this); }
  open(method, url) { this.method = method; this.url = url; FakeXhr.opened.push([method, url]); }
  send(body) { this.body = body; FakeXhr.sent.push(this); return "xhr-send-result"; }
  addEventListener(t, f) { (this.ls[t] ??= []).push(f); }
  finish(status, text) { this.status = status; this.responseText = text; for (const f of this.ls.loadend ?? []) f(); }
}
FakeXhr.all = [];
FakeXhr.opened = [];
FakeXhr.sent = [];
const XHR_OPEN0 = FakeXhr.prototype.open;                   // lớp FakeXhr dùng chung giữa các test: mỗi loadBridge đặt lại về hàm gốc, để wrapper của test trước không chồng lên
const XHR_SEND0 = FakeXhr.prototype.send;

/** Nạp page-bridge.js vào một "trang" giả: window = chính context; fetch giả trả response có clone() / text(); postMessage ghi vào out. */
const loadBridge = ({ withXhr = true, fetchImpl = null } = {}) => {
  const out = [];
  const listeners = [];
  const fetchCalls = [];
  const respond = (status, body) => {
    const res = { status, ok: status === 200, text: async () => body, json: async () => JSON.parse(body) };
    res.clone = () => ({ ...res });
    return res;
  };
  FakeXhr.prototype.open = XHR_OPEN0;
  FakeXhr.prototype.send = XHR_SEND0;
  const ctx = vm.createContext({ URL, JSON, Promise, Error, Object, String, Array, WeakMap, AbortController, setTimeout, clearTimeout, Number, Math });
  ctx.window = ctx;
  ctx.location = { origin: ORIGIN, href: `${ORIGIN}/portal/product/123` };
  ctx.fetch = fetchImpl ?? ((url, init) => { fetchCalls.push([url, init]); return Promise.resolve(respond(200, '{"code":0,"data":{"product_id":46522326147,"secret":"abc"},"token":"XX"}')); });
  ctx.addEventListener = (t, f) => { if (t === "message") listeners.push(f); };
  ctx.postMessage = (data, origin) => { out.push({ data: JSON.parse(JSON.stringify(data)), origin }); };   // sao chép sang realm của test (vm có Object riêng)
  if (withXhr) ctx.XMLHttpRequest = FakeXhr;
  const orig = { fetch: ctx.fetch, open: withXhr ? FakeXhr.prototype.open : undefined, send: withXhr ? FakeXhr.prototype.send : undefined };   // các hàm "gốc của trang" TRƯỚC khi cầu nối nạp
  vm.runInContext(BRIDGE, ctx);
  const self = vm.runInContext("globalThis", ctx);
  const deliver = (data, source = self, origin = ORIGIN) => { for (const f of listeners) f({ source, origin, data }); };
  const events = () => out.filter((o) => o.data.kind === "evt").map((o) => o.data);
  return { ctx, out, deliver, events, fetchCalls, respond, self, orig };
};
const watch = (b, on = true) => b.deliver({ tag: TAG, kind: "watch", on });
const UPDATE = `${ORIGIN}/api/v3/product/update_product_info?SPC_CDS=x`;
const post = (b, url, extra = {}) => b.ctx.window.fetch(url, { method: "POST", body: "{\"a\":1}", headers: { "x-sap-sec": "SECRET-HEADER" }, ...extra });

test("MẶC ĐỊNH TẮT: chưa có tin 'watch' thì POST /api/v3/product/* của trang không sinh tin nào; bật rồi tắt lại thì lại im", async () => {
  const b = loadBridge();
  await post(b, UPDATE);
  await settle();
  assert.deepEqual(b.events(), []);
  watch(b);
  await post(b, UPDATE);
  await settle();
  assert.equal(b.events().length, 1);
  watch(b, false);
  await post(b, UPDATE);
  await settle();
  assert.equal(b.events().length, 1);
  // tin 'watch' từ cửa sổ khác / origin khác không bật được
  const c = loadBridge();
  c.deliver({ tag: TAG, kind: "watch", on: true }, {});
  c.deliver({ tag: TAG, kind: "watch", on: true }, c.self, "https://evil.example");
  c.deliver({ tag: "khac", kind: "watch", on: true });
  c.deliver({ tag: TAG, kind: "watch", on: "true" });                              // chỉ đúng true
  await post(c, UPDATE);
  await settle();
  assert.deepEqual(c.events(), []);
});

test("fetch: POST thành công → ĐÚNG MỘT tin { tag, kind:'evt', path, status, code, product_id } (path không kèm query); response của trang không bị đổi; không lộ body / header / cookie / trường khác", async () => {
  const b = loadBridge();
  watch(b);
  const res = await post(b, UPDATE);
  assert.equal(res.status, 200);
  assert.equal(await res.text(), '{"code":0,"data":{"product_id":46522326147,"secret":"abc"},"token":"XX"}');   // trang vẫn đọc được nguyên body (đã clone để đọc)
  await settle();
  assert.deepEqual(b.events(), [{ tag: TAG, kind: "evt", path: "/api/v3/product/update_product_info", status: 200, code: 0, product_id: 46522326147 }]);
  const json = JSON.stringify(b.out);
  for (const leak of ["SECRET-HEADER", "secret", "abc", "XX", "SPC_CDS", "token"]) assert.equal(json.includes(leak), false, leak);
  assert.equal(b.out[0].origin, ORIGIN);                                                       // chỉ gửi cho cùng origin
  assert.equal(b.fetchCalls.length, 1);
  assert.equal(b.fetchCalls[0][1].method, "POST");
  assert.equal(b.fetchCalls[0][1].headers["x-sap-sec"], "SECRET-HEADER");                      // request của trang đi nguyên vẹn
});

test("product_id lấy từ data.product_id / data.id / data.result[0].product_id / product_id (số nguyên dương đầu tiên); không có thì null; code lạ kiểu → null; response lỗi / không phải JSON vẫn báo status", async () => {
  const cases = [
    ['{"code":0,"data":{"product_id":11}}', 0, 11],
    ['{"code":0,"data":{"id":12}}', 0, 12],
    ['{"code":0,"data":{"result":[{"product_id":13,"code":0}]}}', 0, 13],
    ['{"code":0,"product_id":14}', 0, 14],
    ['{"code":0,"data":{"product_id":-5,"id":15}}', 0, 15],
    ['{"code":0,"data":{}}', 0, null],
    ['{"code":"0","data":{"product_id":"16"}}', null, null],
    ['{"code":1000100,"message":"loi"}', 1000100, null],
    ["không phải json", null, null],
    ["", null, null],
  ];
  for (const [body, code, pid] of cases) {
    const b = loadBridge({ fetchImpl: (u, i) => Promise.resolve({ status: 200, clone() { return { text: async () => body }; } }) });
    watch(b);
    await b.ctx.window.fetch(UPDATE, { method: "POST" });
    await settle();
    assert.deepEqual(b.events().map((e) => [e.status, e.code, e.product_id]), [[200, code, pid]], body);
  }
  const b = loadBridge({ fetchImpl: () => Promise.resolve({ status: 500, clone() { return { text: async () => "<html>" }; } }) });
  watch(b);
  await b.ctx.window.fetch(UPDATE, { method: "POST" });
  await settle();
  assert.deepEqual(b.events().map((e) => [e.status, e.code]), [[500, null]]);
  const failed = loadBridge({ fetchImpl: () => Promise.reject(new Error("mạng")) });
  watch(failed);
  await assert.rejects(() => failed.ctx.window.fetch(UPDATE, { method: "POST" }), /mạng/);       // lỗi của trang vẫn nguyên
  await settle();
  assert.deepEqual(failed.events().map((e) => [e.status, e.code, e.product_id]), [[null, null, null]]);
});

test("BỎ QUA: GET, path chứa /get_ /search_ /check_, path ngoài /api/, origin khác; NHẬN mọi POST /api/… khác (path nút 'Hiển thị' chưa biết); URL tương đối cùng origin vẫn nhận; input lạ không ném", async () => {
  const b = loadBridge();
  watch(b);
  await b.ctx.window.fetch(UPDATE, { method: "GET" });
  await b.ctx.window.fetch(`${ORIGIN}/api/v3/product/get_product_info?product_id=1`, { method: "POST" });
  await b.ctx.window.fetch(`${ORIGIN}/api/v3/product/get_draft`, { method: "POST" });
  await b.ctx.window.fetch(`${ORIGIN}/api/v3/other/search_something`, { method: "POST" });
  await b.ctx.window.fetch(`${ORIGIN}/api/v3/other/check_something/`, { method: "POST" });
  await b.ctx.window.fetch(`${ORIGIN}/api/v3/other/x/get_y`, { method: "POST" });
  await b.ctx.window.fetch(`${ORIGIN}/portal/api/v3/product/update_product_info`, { method: "POST" });          // không bắt đầu bằng /api/
  await b.ctx.window.fetch(`${ORIGIN}/other/update`, { method: "POST" });
  await b.ctx.window.fetch("https://evil.example/api/v3/product/update_product_info", { method: "POST" });
  await b.ctx.window.fetch("http://banhang.shopee.vn/api/v3/product/update_product_info", { method: "POST" });
  await b.ctx.window.fetch(`${ORIGIN}/api/v3/product/${"x".repeat(300)}`, { method: "POST" });
  await settle();
  assert.deepEqual(b.events(), []);
  await b.ctx.window.fetch(`${ORIGIN}/api/v3/other/update`, { method: "POST" });                  // path lạ dưới /api/ — nghe rộng, nhận
  await b.ctx.window.fetch(`${ORIGIN}/api/tool/mass_product/publish_product/`, { method: "POST" });   // path bản nháp "Hiển thị" (đoán) cũng nhận
  await settle();
  assert.deepEqual(b.events().map((e) => e.path), ["/api/v3/other/update", "/api/tool/mass_product/publish_product/"]);
  await b.ctx.window.fetch("/api/v3/product/update_product_info", { method: "post" });          // tương đối + method chữ thường: nhận
  await settle();
  assert.equal(b.events().length, 3);
  await assert.doesNotReject(async () => { await b.ctx.window.fetch(undefined, undefined).catch(() => {}); await b.ctx.window.fetch({ url: UPDATE, method: "POST" }, undefined); });
});

test("XHR: POST /api/v3/product/* (không get_*) → tin khi loadend (status + code + product_id); open / send của trang chạy nguyên; GET / get_* / origin khác bỏ qua; mặc định tắt", async () => {
  FakeXhr.all.length = FakeXhr.opened.length = FakeXhr.sent.length = 0;
  const b = loadBridge();
  const x0 = new b.ctx.XMLHttpRequest();
  x0.open("POST", UPDATE);
  x0.send("{}");
  x0.finish(200, '{"code":0,"data":{"product_id":9}}');
  await settle();
  assert.deepEqual(b.events(), []);                                                              // chưa bật
  watch(b);
  const x = new b.ctx.XMLHttpRequest();
  x.open("POST", UPDATE, true);
  assert.equal(x.send("{\"a\":1}"), "xhr-send-result");                                          // giá trị trả về của send nguyên vẹn
  assert.deepEqual(FakeXhr.opened.at(-1), ["POST", UPDATE]);
  assert.equal(x.body, "{\"a\":1}");
  x.finish(200, '{"code":0,"data":{"product_id":46522326147}}');
  const get = new b.ctx.XMLHttpRequest(); get.open("GET", UPDATE); get.send(); get.finish(200, '{"code":0}');
  const g = new b.ctx.XMLHttpRequest(); g.open("POST", `${ORIGIN}/api/v3/product/get_product_info`); g.send(); g.finish(200, '{"code":0}');
  const o = new b.ctx.XMLHttpRequest(); o.open("POST", "https://evil.example/api/v3/product/update_product_info"); o.send(); o.finish(200, '{"code":0}');
  const e = new b.ctx.XMLHttpRequest(); e.open("POST", UPDATE); e.send(); e.finish(0, "");
  await settle();
  assert.deepEqual(b.events().map((v) => [v.path, v.status, v.code, v.product_id]), [
    ["/api/v3/product/update_product_info", 200, 0, 46522326147],
    ["/api/v3/product/update_product_info", 0, null, null],                                      // lỗi mạng: status 0
  ]);
  const json = JSON.stringify(b.out);
  assert.equal(json.includes("SPC_CDS"), false);
  const noXhr = loadBridge({ withXhr: false });                                                  // trang không có XMLHttpRequest: không ném
  watch(noXhr);
  await post(noXhr, UPDATE);
  await settle();
  assert.equal(noXhr.events().length, 1);
});

test("KHÔNG đổi hành vi POST sẵn có của cầu nối: ping → pong; req xoá SP đang bán vẫn đi qua window.fetch với đúng header và trả { kind:'res' }; request của CHÍNH cầu nối (kể cả khi đang nghe) không thành tin 'evt'", async () => {
  const b = loadBridge();
  watch(b);
  b.deliver({ tag: TAG, kind: "ping", id: "p1" });
  await settle();
  assert.deepEqual(b.out.filter((o) => o.data.kind === "pong").map((o) => o.data), [{ tag: TAG, kind: "pong", id: "p1" }]);
  b.deliver({ tag: TAG, kind: "req", id: "r1", url: `${ORIGIN}/api/v3/product/delete_product/?version=3.1.0&SPC_CDS=x`, body: { product_id_list: [11, 22] }, headers: { "sc-fe-ver": "1.2.3", cookie: "NO" } });
  await settle();
  const res = b.out.map((o) => o.data).filter((d) => d.kind === "res");
  assert.equal(res.length, 1);
  assert.deepEqual([res[0].id, res[0].status], ["r1", 200]);
  assert.equal(b.fetchCalls.length, 1);
  const [url, init] = b.fetchCalls[0];
  assert.equal(url, `${ORIGIN}/api/v3/product/delete_product/?version=3.1.0&SPC_CDS=x`);
  assert.deepEqual([init.method, init.credentials, init.body], ["POST", "include", '{"product_id_list":[11,22]}']);
  assert.deepEqual([...Object.keys(init.headers)].sort(), ["Content-Type", "caller-source", "locale", "sc-fe-ver"].sort());
  assert.deepEqual(b.events(), []);                                                              // POST của chính cầu nối đi qua đúng prefix nhưng KHÔNG bị nghe
  // sau đó request của TRANG vẫn được nghe bình thường
  await post(b, UPDATE);
  await settle();
  assert.equal(b.events().length, 1);
});

test("code của page-bridge.js: phần nghe không đụng chrome.*, không gửi tới URL nào (chỉ window.postMessage cùng origin), tag / kind khớp sync-core", () => {
  const code = BRIDGE.replace(/\/\*[\s\S]*?\*\//g, "").replace(/\/\/.*$/gm, "");
  assert.equal(/chrome\./.test(code), false);
  assert.equal(/fetch\([^)]*evt/.test(code), false);
  assert.equal([...code.matchAll(/kind: "evt"/g)].length, 1);                                    // MỘT chỗ phát tin
  assert.equal([...code.matchAll(/window\.postMessage\(/g)].length >= 2, true);
  for (const m of code.matchAll(/window\.postMessage\([^;]*;/g)) assert.match(m[0], /window\.location\.origin\)/);   // mọi postMessage chỉ tới origin của chính trang
});

test("CHỈ BỌC KHI ĐANG NGHE: lúc không nghe (mới nạp / sau watch off) window.fetch và XMLHttpRequest.prototype.open / send ĐÚNG là object gốc (===); watch on mới bọc, bật lần nữa không bọc chồng; watch off gỡ về đúng hàm gốc", async () => {
  const b = loadBridge();
  const isOrig = () => b.ctx.window.fetch === b.orig.fetch && FakeXhr.prototype.open === b.orig.open && FakeXhr.prototype.send === b.orig.send;
  assert.equal(isOrig(), true, "vừa nạp: chưa bọc gì");
  // cầu nối vẫn làm việc POST cũ khi KHÔNG nghe, và không bọc gì
  b.deliver({ tag: TAG, kind: "ping", id: "p0" });
  b.deliver({ tag: TAG, kind: "req", id: "r0", url: `${ORIGIN}/api/v3/product/delete_product/?x=1`, body: { product_id_list: [5] } });
  await settle();
  assert.equal(b.out.filter((o) => o.data.kind === "res" && o.data.status === 200).length, 1);
  assert.equal(isOrig(), true, "sau ping / req: vẫn chưa bọc");
  watch(b, false);                                                                              // off khi chưa on: không làm gì
  assert.equal(isOrig(), true);
  watch(b);
  assert.notEqual(b.ctx.window.fetch, b.orig.fetch, "đang nghe: fetch được bọc");
  assert.notEqual(FakeXhr.prototype.open, b.orig.open);
  assert.notEqual(FakeXhr.prototype.send, b.orig.send);
  const wrapped = [b.ctx.window.fetch, FakeXhr.prototype.open, FakeXhr.prototype.send];
  watch(b);                                                                                     // bật lần nữa: không bọc chồng
  assert.deepEqual([b.ctx.window.fetch, FakeXhr.prototype.open, FakeXhr.prototype.send], wrapped);
  watch(b, false);
  assert.equal(isOrig(), true, "tắt: trả về đúng object gốc");
  watch(b, false);
  assert.equal(isOrig(), true);
  // bật lại sau một vòng bật / tắt vẫn nghe được; tắt lại thì lại im và lại là hàm gốc
  watch(b);
  await post(b, UPDATE);
  await settle();
  assert.equal(b.events().length, 1);
  watch(b, false);
  await post(b, UPDATE);
  await settle();
  assert.equal(b.events().length, 1);
  assert.equal(isOrig(), true);
});

test("gỡ phần nghe KHÔNG phá wrapper của trang: trang (SDK) bọc chồng lên fetch trong lúc đang nghe thì watch off để yên hàm của trang; wrapper còn sót của extension chỉ chuyển thẳng, không nghe nữa", async () => {
  const b = loadBridge();
  watch(b);
  const mine = b.ctx.window.fetch;
  const pageWrap = function (...a) { return mine.apply(this, a); };
  b.ctx.window.fetch = pageWrap;
  watch(b, false);
  assert.equal(b.ctx.window.fetch, pageWrap, "không được ghi đè wrapper của trang");
  await b.ctx.window.fetch(UPDATE, { method: "POST" });
  await settle();
  assert.deepEqual(b.events(), []);                                                              // đã tắt → không báo gì
  assert.equal(b.fetchCalls.length, 1);                                                          // request vẫn đi bình thường
});
