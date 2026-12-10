// Nút nổi dạng DOCK giữa đỉnh trang (content.js, hàm mount / render / applyFold): chỉ đổi BỐ CỤC + CSS, không đổi hành vi. Khoá:
//  - mọi selector cũ mà code / test dùng vẫn tồn tại ĐÚNG MỘT phần tử trong HTML thật (đọc từ root.innerHTML sau khi content.js dựng nút nổi);
//  - hàng nút: Đồng bộ → Hiển thị bản nháp → Gắn video → (vạch) → Xoá, nằm TRÊN CÙNG, mọi panel / ô thông báo xếp phía DƯỚI; mỗi nút có icon SVG inline + chữ + title;
//  - đổi chữ nút Đồng bộ ("Đang bận…") chỉ đổi ô nhãn, KHÔNG xoá icon;
//  - nút × ẩn thông báo hiện tại, chữ mới hiện lại; thu gọn tự mở khi có panel xác nhận / lượt chạy; trạng thái thu gọn nhớ trong sessionStorage.
// content.js chạy NGUYÊN trong vm với DOM / chrome / fetch giả. Chạy: node --test "tests/*.test.mjs" (từ extensions/shopee-seller-sync).
import test from "node:test";
import assert from "node:assert/strict";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const read = (f) => readSrc(path.join(ROOT, f));
const CORE = read("sync-core.js");
const CONTENT = read("content.js");
const realSetTimeout = setTimeout;
const tick = () => new Promise((r) => realSetTimeout(r, 0));
const settle = async () => { for (let i = 0; i < 12; i++) await tick(); };
const ok = (data) => ({ code: 0, message: "succ", data });
const FOLD_KEY = "sellerSync.fold";

const load = ({ drafts = [], sessionData = [], gateLock = null } = {}) => {
  const state = { listener: null, session: new Map(sessionData), setItems: [] };
  const els = new Map();
  const mk = () => { const h = {}; return { style: {}, hidden: false, disabled: false, textContent: "", value: "", innerHTML: "", title: "", addEventListener(t, f) { h[t] = f; }, click: () => h.click?.(), focus() {}, appendChild() {} }; };
  const root = { innerHTML: "", querySelector: (sel) => { if (!els.has(sel)) els.set(sel, mk()); return els.get(sel); } };
  const host = { ...mk(), attachShadow: () => root };
  const respond = (json) => ({ ok: true, status: 200, json: async () => json, text: async () => JSON.stringify(json) });
  const fetchImpl = async (url) => {
    const u = new URL(url);
    if (u.pathname === "/api/selleraccount/shop_info/") return respond(ok({ shop_id: 7, name: "shop7" }));
    if (u.pathname.endsWith("/search_product_list")) return respond(ok({ products: [], page_info: { cursor: "", total: 0 } }));
    if (u.pathname.endsWith("/get_draft_product_list")) {
      const n = Number(u.searchParams.get("page_number"));
      const size = Math.min(Number(u.searchParams.get("page_size")), 48);
      return respond(ok({ products: drafts.slice((n - 1) * size, n * size).map((id) => ({ id, name: `Nháp ${id}`, parent_sku: `D${id}`, validation_flag: 31 })), page_info: { total: drafts.length } }));
    }
    throw new Error("URL lạ " + url);
  };
  const ctx = vm.createContext({
    URL, Date, Math, JSON, Number, String, Array, Object, Set, Error, Promise, encodeURIComponent, AbortController,
    console: { log() {} },
    setTimeout: (f, ms) => { if (ms >= 2_500 && !(ms >= 5_000 && ms <= 10_000)) return realSetTimeout(f, ms); f(); return 0; }, clearTimeout: () => {},
    setInterval: () => 1, clearInterval: () => {},
    fetch: (url) => fetchImpl(url),
    navigator: { clipboard: { writeText: async () => {} } },
    document: { body: host, createElement: () => host },
    localStorage: { getItem: () => null },
    sessionStorage: {
      getItem: (k) => (state.session.has(k) ? state.session.get(k) : null),
      setItem: (k, v) => { state.setItems.push(k); state.session.set(k, String(v)); },
      removeItem: (k) => { state.session.delete(k); },
    },
    location: { origin: "https://banhang.shopee.vn", pathname: "/portal/product/list/live/all", reload() {} },
    chrome: {
      runtime: {
        sendMessage: async (msg) => {
          switch (msg.type) {
            case "SELLER_APP_MODE": return { quiet: true };                         // không tự hỏi Hub lúc nạp trang
            case "SELLER_SYNC_COOKIES": return { cds: "cds-abc", shopUserId: "5" };
            case "SELLER_LOCK_ACQUIRE": if (gateLock) await gateLock; return { ok: true, token: "t1" };
            case "SELLER_LOCK_HEARTBEAT": case "SELLER_LOCK_RELEASE": return { ok: true };
            case "SELLER_SYNC_PUSH": return { kind: "ok", response: { gone: 0, finalized: true } };
            case "SELLER_VIDEO_HELLO": return { action: "none" };
            default: return { ok: true };
          }
        },
        onMessage: { addListener: (f) => { state.listener = f; } },
      },
    },
  });
  ctx.globalThis = ctx;
  ctx.window = ctx;
  ctx.addEventListener = () => {}; ctx.removeEventListener = () => {}; ctx.postMessage = () => {};
  vm.runInContext(CORE, ctx);
  vm.runInContext(CONTENT, ctx);
  const call = (msg) => new Promise((resolve) => { state.listener(msg, {}, resolve); });
  return { state, call, el: (sel) => root.querySelector(sel), html: () => root.innerHTML };
};

/** Mọi class (token) của HTML nút nổi → số phần tử mang class đó. */
const classCounts = (html) => {
  const counts = new Map();
  for (const m of html.matchAll(/\bclass="([^"]*)"/g)) for (const t of m[1].split(/\s+/).filter(Boolean)) counts.set(t, (counts.get(t) ?? 0) + 1);
  return counts;
};
/** Nội dung bên trong thẻ <button class="..."> đầu tiên có class `cls` (ghép với thẻ đóng gần nhất; nút không lồng nhau). */
const buttonHtml = (html, cls) => {
  const m = html.match(new RegExp(`<button class="([^"]*\\s)?${cls}(\\s[^"]*)?"[^>]*>([\\s\\S]*?)</button>`));
  assert.ok(m, `không thấy nút .${cls}`);
  return m[0];
};

// Mọi class mà content.js / các test cũ truy vấn (querySelector) hoặc phụ thuộc — PHẢI còn, mỗi class đúng một phần tử.
const OLD_SELECTORS = [
  "sync", "note", "del", "panel", "sum", "typed", "go", "cancel", "stop",
  "pub", "ppanel", "psum", "pgo", "pcopy", "pcancel", "pstop",
  "lblock", "lreq", "lreqtxt", "lview", "lwarn", "lunc", "lunctxt", "lreconf", "lpanel", "lsum", "lgo", "lcancel", "lstop",
  "vbtn", "vpanel", "vsum", "vgo", "vcopy", "vcancel", "vstop", "verr", "vunv",
];

test("mọi selector cũ vẫn tồn tại ĐÚNG MỘT phần tử (kể cả .panel — trước đây .lpanel cũng mang class panel nên querySelector('.panel') trả nhầm panel xoá SP theo yêu cầu)", async () => {
  const t = load();
  await settle();
  const counts = classCounts(t.html());
  for (const c of OLD_SELECTORS) assert.equal(counts.get(c) ?? 0, 1, `.${c} phải có đúng 1 phần tử, đang ${counts.get(c) ?? 0}`);
  // phần tử mới (bố cục) cũng chỉ một
  for (const c of ["dock", "stack", "bar", "btns", "vsep", "notebox", "noteclose", "foldbtn", "sync-lbl"]) assert.equal(counts.get(c) ?? 0, 1, `.${c}`);
});

test("xoá SP theo yêu cầu app: nút yêu cầu tên 'Xoá các SP đã chọn'; panel xác nhận có nút đỏ 'Xác nhận' + 'Huỷ'; ô gõ số .ltyped chỉ là phương án dự phòng (ẩn sẵn)", async () => {
  const t = load();
  await settle();
  const html = t.html();
  assert.ok(buttonHtml(html, "lview").includes("Xoá các SP đã chọn"));
  assert.ok(!html.includes("Xem &amp; xoá"));
  assert.match(html, /<input class="ltyped"[^>]*\bhidden\b/, "ô gõ số của xoá SP theo yêu cầu app chỉ hiện khi Product Man chưa xác nhận đủ số lượng — mặc định ẩn");
  const go = buttonHtml(html, "lgo");
  assert.ok(go.includes("danger") && go.includes("Xác nhận"), "nút Xác nhận màu đỏ (danger)");
  assert.ok(buttonHtml(html, "lcancel").includes("Huỷ"));
  assert.ok(html.includes('class="typed"'), "ô gõ số của xoá BẢN NHÁP vẫn còn (xoá SP theo yêu cầu app: chỉ gõ khi thiếu confirmedCount)");
});

test("hàng nút: Đồng bộ → Hiển thị bản nháp → Gắn video → vạch → Xoá; hàng nút ở ĐỈNH (trên mọi panel / ô thông báo / nút Dừng / Chép)", async () => {
  const t = load();
  await settle();
  const html = t.html();
  const at = (needle) => { const i = html.indexOf(needle); assert.ok(i >= 0, needle); return i; };
  const bar = at('class="bar"');
  const order = [at('class="sync"'), at('class="ok pub"'), at('class="vid vbtn"'), at('class="vsep"'), at('class="danger del"')];
  assert.deepEqual(order, [...order].sort((a, b) => a - b), "sai thứ tự 4 nút / vạch");
  const stack = at('class="stack"');
  assert.ok(bar < stack, "hàng nút phải đứng TRƯỚC vùng xếp chồng (dock ở đỉnh trang)");
  assert.ok(order[0] > bar && order[4] < stack, "4 nút phải nằm trong hàng nút");
  assert.ok(buttonHtml(html, "pub").includes("Hiển thị bản nháp"));
  assert.ok(buttonHtml(html, "vbtn").includes("Gắn video cho SP"));
  assert.ok(buttonHtml(html, "del").includes("Xoá bản nháp"));
  assert.ok(buttonHtml(html, "del").includes("danger"), "nút xoá giữ màu đỏ");
  // Từ hàng nút tới vùng xếp chồng chỉ có phần tử của hàng nút (4 nút + vạch + nút thu gọn) — mọi panel / thông báo / Dừng / Chép nằm SAU.
  const after = classCounts(html.slice(bar, stack));
  const allowed = new Set(["bar", "btns", "sync", "lbl", "sync-lbl", "ok", "pub", "vid", "vbtn", "vsep", "danger", "del", "foldbtn", "ic", "ic-fold", "ic-open", "foldlbl", "folddot", "i"]);
  assert.deepEqual([...after.keys()].filter((c) => !allowed.has(c)), []);
  const before = classCounts(html.slice(stack));
  for (const c of [...OLD_SELECTORS.filter((c) => !["sync", "del", "pub", "vbtn"].includes(c)), "notebox", "noteclose", "note", "acts"]) assert.ok(before.has(c), `.${c} phải nằm DƯỚI hàng nút`);
});

test("icon: 4 nút chính + nút thu gọn + nút × có SVG inline (stroke=currentColor), có chữ (trừ ×) và title; không ảnh / font / URL ngoài", async () => {
  const t = load();
  await settle();
  const html = t.html();
  for (const [cls, label] of [["sync", "Đồng bộ SP"], ["pub", "Hiển thị bản nháp"], ["vbtn", "Gắn video cho SP"], ["del", "Xoá bản nháp"]]) {
    const b = buttonHtml(html, cls);
    assert.match(b, /<svg[^>]*stroke="currentColor"[^>]*>/, `${cls}: thiếu icon`);
    assert.ok(b.indexOf("<svg") < b.indexOf(`>${label}</span>`), `${cls}: icon phải nằm TRƯỚC chữ`);
    assert.ok(b.includes(`>${label}</span>`), `${cls}: chữ nhãn`);
    assert.match(b, /title="[^"]{8,}"/, `${cls}: thiếu title`);
  }
  for (const cls of ["foldbtn", "noteclose"]) {
    const b = buttonHtml(html, cls);
    assert.match(b, /<svg[^>]*stroke="currentColor"/, cls);
    assert.match(b, /title="[^"]+"/, cls);
  }
  assert.equal(/<img|<link|@import|url\(|https?:\/\//.test(html), false, "không tải gì ngoài shadow root");
  assert.ok((html.match(/<svg /g) ?? []).length >= 7);
});

test("đổi chữ nút Đồng bộ ('Đang bận…') chỉ đổi ô nhãn .sync-lbl — nút .sync không bị gán textContent nên icon còn; xong thì nhãn trả về 'Đồng bộ SP'", async () => {
  let release;
  const gate = new Promise((r) => { release = r; });
  const t = load({ gateLock: gate });
  await settle();
  assert.equal(t.el(".sync-lbl").textContent, "Đồng bộ SP");
  const done = t.call({ type: "SELLER_SYNC_RUN" });
  await settle();
  assert.equal(t.el(".sync").disabled, true);
  assert.equal(t.el(".sync-lbl").textContent, "Đang bận…");
  assert.equal(t.el(".sync").textContent, "", "textContent của chính nút bị gán ⇒ icon SVG bên trong bị xoá");
  assert.ok(buttonHtml(t.html(), "sync").includes("<svg"));
  release();
  await done;
  await settle();
  assert.equal(t.el(".sync-lbl").textContent, "Đồng bộ SP");
  assert.equal(t.el(".sync").textContent, "");
  // khoá tĩnh: không còn chỗ nào gán thẳng chữ lên nút Đồng bộ
  assert.equal(/\bbutton\.textContent\s*=/.test(CONTENT), false);
});

test("nút ×: ẩn thông báo hiện tại; render mang chữ MỚI thì hiện lại; render lại CÙNG chữ (hoặc render() không đối số) thì vẫn ẩn", async () => {
  const t = load({ drafts: [] });
  await settle();
  assert.equal(t.el(".notebox").hidden, true, "chưa có thông báo → ẩn");
  await t.call({ type: "SELLER_DELETE_PREPARE" });                                  // không có bản nháp → thông báo 'không có bản nháp nào để xoá'
  const first = t.el(".note").textContent;
  assert.match(first, /không có bản nháp nào để xoá/);
  assert.equal(t.el(".notebox").hidden, false);
  t.el(".noteclose").click();
  assert.equal(t.el(".notebox").hidden, true);
  assert.equal(t.el(".note").textContent, first, "× chỉ ẩn, không xoá chữ");
  await t.call({ type: "SELLER_DELETE_CANCEL" });                                   // chữ MỚI ('Đã huỷ — không xoá gì.') → hiện lại
  assert.equal(t.el(".note").textContent, "Đã huỷ — không xoá gì.");
  assert.equal(t.el(".notebox").hidden, false);
  t.el(".noteclose").click();
  assert.equal(t.el(".notebox").hidden, true);
  await t.call({ type: "SELLER_DELETE_CANCEL" });                                   // render lại đúng chữ đó: người dùng đã đóng rồi → vẫn ẩn
  assert.equal(t.el(".note").textContent, "Đã huỷ — không xoá gì.");
  assert.equal(t.el(".notebox").hidden, true);
  await t.call({ type: "SELLER_SYNC_RUN" });                                        // chạy đồng bộ: chữ khác → hiện lại
  assert.notEqual(t.el(".note").textContent, "Đã huỷ — không xoá gì.");
  assert.equal(t.el(".notebox").hidden, false);
});

test("thu gọn: bấm nút thu gọn ẩn vùng xếp chồng + hàng 4 nút, nhớ trong sessionStorage; bấm lại mở", async () => {
  const t = load();
  await settle();
  assert.equal(t.el(".stack").hidden, false);
  assert.equal(t.el(".foldbtn").disabled, false);
  t.el(".foldbtn").click();
  assert.equal(t.el(".stack").hidden, true);
  assert.equal(t.el(".btns").hidden, true);
  assert.equal(t.el(".ic-fold").hidden, true);    // thu gọn → chevron xuống (mở xuống dưới)
  assert.equal(t.el(".ic-open").hidden, false);
  assert.equal(t.el(".foldlbl").hidden, false);
  assert.equal(t.state.session.get(FOLD_KEY), "1");
  t.el(".foldbtn").click();
  assert.equal(t.el(".stack").hidden, false);
  assert.equal(t.el(".btns").hidden, false);
  assert.equal(t.el(".ic-open").hidden, true);    // đang mở → chevron lên (thu gọn lên đỉnh)
  assert.equal(t.el(".ic-fold").hidden, false);
  assert.equal(t.state.session.has(FOLD_KEY), false);
  // sang trang khác (content dựng mới) mà đang thu gọn thì vẫn thu gọn
  const reopened = load({ sessionData: [[FOLD_KEY, "1"]] });
  await settle();
  assert.equal(reopened.el(".stack").hidden, true);
  assert.equal(reopened.el(".btns").hidden, true);
});

test("thu gọn TỰ MỞ khi có panel xác nhận; có panel thì nút thu gọn bị khoá, huỷ panel thì thu gọn lại được", async () => {
  const t = load({ drafts: [101, 102, 103] });
  await settle();
  t.el(".foldbtn").click();
  assert.equal(t.el(".stack").hidden, true);
  await t.call({ type: "SELLER_DELETE_PREPARE" });                                  // có kế hoạch xoá → panel xác nhận hiện
  assert.equal(t.el(".panel").hidden, false);
  assert.equal(t.el(".stack").hidden, false, "panel xác nhận bị che bởi thu gọn");
  assert.equal(t.el(".btns").hidden, false);
  assert.equal(t.state.session.has(FOLD_KEY), false, "tự mở thì quên luôn trạng thái thu gọn (sau tải lại vẫn thấy kết quả)");
  assert.equal(t.el(".foldbtn").disabled, true, "đang có panel: không cho thu gọn");
  const writes = t.state.setItems.length;
  t.el(".foldbtn").click();
  assert.equal(t.el(".stack").hidden, false);
  assert.equal(t.state.session.has(FOLD_KEY), false);
  assert.equal(t.state.setItems.length, writes, "đang có panel: bấm thu gọn không được ghi trạng thái thu gọn");
  t.el(".cancel").click();                                                          // huỷ → hết panel → thu gọn được lại
  assert.equal(t.el(".panel").hidden, true);
  assert.equal(t.el(".foldbtn").disabled, false);
  t.el(".foldbtn").click();
  assert.equal(t.el(".stack").hidden, true);
});

test("thu gọn TỰ MỞ khi có lượt chạy (đồng bộ đang chạy); xong thì thu gọn lại được", async () => {
  let release;
  const gate = new Promise((r) => { release = r; });
  const t = load({ gateLock: gate });
  await settle();
  t.el(".foldbtn").click();
  assert.equal(t.el(".stack").hidden, true);
  const done = t.call({ type: "SELLER_SYNC_RUN" });
  await settle();
  assert.equal(t.el(".stack").hidden, false, "lượt chạy bị che bởi thu gọn");
  assert.equal(t.el(".btns").hidden, false);
  assert.equal(t.el(".foldbtn").disabled, true);
  release();
  await done;
  await settle();
  assert.equal(t.el(".foldbtn").disabled, false);
  assert.equal(t.el(".stack").hidden, false);
});

test("không thêm quyền / không đổi host: host vẫn là div gắn vào body, z-index 2147483000, không nhận chuột ngoài phần tử con; manifest không đổi quyền", async () => {
  assert.match(CONTENT, /z-index:2147483000;/);
  assert.match(CONTENT, /host\.style\.cssText = "position:fixed;left:0;right:0;top:12px;[^"]*pointer-events:none;[^"]*"/);
  assert.match(CONTENT, /host = document\.createElement\("div"\);/);
  assert.match(CONTENT, /document\.body\.appendChild\(host\);/);
  const m = JSON.parse(read("manifest.json"));
  assert.deepEqual(m.permissions, ["storage", "cookies", "tabs", "alarms"]);   // alarms: báo thức dự phòng đánh thức lượt gắn video khi nghỉ giữa hai SP
  // Gắn video lái trang bằng element.click() / dispatchEvent — không toạ độ, không elementFromPoint (dock che phần đỉnh trang không ảnh hưởng)
  for (const f of ["video-run.js", "content.js"]) assert.equal(/elementFromPoint|getBoundingClientRect|clientX|clientY/.test(read(f)), false, f);
  // sync-core.js chỉ ĐỌC getBoundingClientRect để biết hộp thoại có diện tích thật (không dùng toạ độ để bấm)
  assert.equal(/elementFromPoint|clientX|clientY/.test(read("sync-core.js")), false, "sync-core.js");
});

test("dock: panel xác nhận gắn video có ô 'Tự chạy tiếp các đợt sau đến hết' (checkbox, tick sẵn) nằm TRONG .vpanel, trước nút Xác nhận; mỗi class đúng một phần tử", async () => {
  const t = load();
  await settle();
  const html = t.html();
  const counts = classCounts(html);
  for (const c of ["vauto", "vautochk"]) assert.equal(counts.get(c) ?? 0, 1, `.${c}`);
  const panel = html.slice(html.indexOf('class="vpanel"'));
  assert.ok(panel.indexOf("vautochk") > 0 && panel.indexOf("vautochk") < panel.indexOf('class="vid vgo"'));
  assert.match(panel, /<input class="vautochk" type="checkbox" checked> Tự chạy tiếp các đợt sau đến hết/);
});
