// GĐ11b — kiểm TĨNH (manifest / hằng số / nối dây / bố trí) cho "Gắn video", cùng khuôn với extension-files.test.mjs.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const src = (f) => readSrc(path.join(ROOT, f));
const stripComments = (code) => code.replace(/(^|[\s;{}])\/\/.*$/gm, "$1").replace(/\/\*[\s\S]*?\*\//g, "");   // bỏ chú thích dòng trước (không cắt "http://"), rồi chú thích khối

test("bố trí: popup và nút nổi cùng thứ tự … Bản nháp → Video → Vùng nguy hiểm; popup có khối Video đủ nút; nút nổi có 'Gắn video cho SP' + 'Dừng gắn video'", () => {
  const html = src("popup.html");
  const body = html.slice(html.indexOf("<body>"));
  const idx = (needle) => { const i = body.indexOf(needle); assert.ok(i >= 0, needle); return i; };
  const pub = idx('class="pub-zone"');
  const vid = idx('class="vid-zone"');
  const danger = idx('class="danger-zone"');
  assert.ok(pub < vid && vid < danger, "popup: Video phải nằm sau Bản nháp, trước Vùng nguy hiểm");
  for (const id of ["vidBtn", "vidPanel", "vidSummary", "vidGo", "vidCopy", "vidCancel", "vidStopBtn", "vidErrBtn"]) assert.ok(idx(`id="${id}"`) > vid && idx(`id="${id}"`) < danger, id);
  assert.match(body, /id="vidBtn"[^>]*>Gắn video cho SP</);
  assert.match(body, /id="vidPanel"[^>]*\bhidden\b/);
  assert.match(body, /id="vidStopBtn"[^>]*\bhidden\b/);
  const content = src("content.js");
  const mountHtml = content.slice(content.indexOf("root.innerHTML = `"), content.indexOf("button = root.querySelector"));
  const at = (needle) => { const i = mountHtml.indexOf(needle); assert.ok(i >= 0, needle); return i; };
  assert.ok(at('class="bar"') < at('class="ok pub"') && at('class="ok pub"') < at('class="vid vbtn"') && at('class="vid vbtn"') < at('class="vsep"') && at('class="vsep"') < at('class="danger del"'), "nút nổi: sai thứ tự hàng nút (Bản nháp → Video → Vùng nguy hiểm)");
  assert.ok(at('class="vpanel"') > at('class="bar"') && at('vstop') > at('class="bar"'), "nút nổi: panel / nút Dừng gắn video phải nằm DƯỚI hàng nút (dock ở đỉnh trang)");
  assert.match(mountHtml, />Gắn video cho SP</);
  assert.match(mountHtml, />Dừng gắn video</);
  assert.match(mountHtml, /vpanel" hidden/);
  const js = src("popup.js");
  assert.equal(js.includes('$("vidStatus")'), false);                                           // kết quả vào ô chung #result, không ô riêng
  assert.match(js, /const setVid = setStatus;/);
});

test("nối dây: tin popup → content / content → background cho video đều có case; khoá 'attachVideo' có nhãn; lượt gắn video KHÔNG đi qua cơ chế tải lại của đợt 2c; content không gọi app cục bộ", () => {
  const content = src("content.js");
  const popupJs = src("popup.js");
  const bgJs = src("background.js");
  const caseTypes = (code) => new Set([...code.matchAll(/case "([A-Z_]+)"/g)].map((m) => m[1]));
  const sentTypes = (code) => new Set([...code.matchAll(/type: "([A-Z_]+)"/g)].map((m) => m[1]));
  for (const t of ["SELLER_VIDEO_PREPARE", "SELLER_VIDEO_CONFIRM", "SELLER_VIDEO_CANCEL", "SELLER_VIDEO_STOP", "SELLER_VIDEO_STATUS", "SELLER_VIDEO_LABELS"]) {
    assert.ok(caseTypes(content).has(t), `content thiếu case ${t}`);
    assert.ok(sentTypes(popupJs).has(t), `popup không gửi ${t}`);
  }
  for (const t of ["SELLER_VIDEO_PLAN", "SELLER_VIDEO_START", "SELLER_VIDEO_HELLO", "SELLER_VIDEO_PHASE", "SELLER_VIDEO_BEAT", "SELLER_VIDEO_RESULT", "SELLER_VIDEO_SYNCED", "SELLER_VIDEO_STOP", "SELLER_VIDEO_GET", "SELLER_VIDEO_LABELS", "SELLER_VIDEO_NEXT_PLAN"]) {
    assert.ok(sentTypes(content).has(t), `content không gửi ${t}`);
    assert.ok(caseTypes(bgJs).has(t), `background thiếu case ${t}`);
  }
  for (const t of ["SELLER_VIDEO_FILE_INFO", "SELLER_VIDEO_FILE_CHUNK"]) {                    // content gọi qua sync-core (downloadVideoBytes)
    assert.ok(sentTypes(src("sync-core.js")).has(t), t);
    assert.ok(caseTypes(bgJs).has(t), `background thiếu case ${t}`);
  }
  assert.match(content, /attachVideo: "gắn video"/);
  const video = content.slice(content.indexOf("// ── Gắn video (GĐ11b)"), content.indexOf("// ── Nút nổi (Shadow DOM"));
  assert.ok(video.length > 3000);
  for (const bad of ["withReload", "scheduleReload", "floatAction", "afterAction", "location.reload"]) assert.equal(video.includes(bad), false, bad);
  assert.equal(/127\.0\.0\.1|localhost/.test(content), false);
  assert.equal(/127\.0\.0\.1|localhost/.test(src("sync-core.js")), false);
});

test("video-client.js: chỉ gọi 127.0.0.1 (cổng từ Cài đặt, mặc định 17890) bằng X-Api-Token = token Hub; manifest đã phủ 127.0.0.1 (Chrome không tính cổng) nên KHÔNG thêm quyền nào; options có ô cổng", () => {
  const code = stripComments(src("video-client.js"));
  const hosts = [...code.matchAll(/https?:\/\/[^\s"'`/$]+/g)].map((m) => m[0]);
  assert.ok(hosts.length >= 1);
  assert.deepEqual(hosts.filter((h) => !h.startsWith("http://127.0.0.1")), []);                // không URL nào khác ngoài 127.0.0.1
  assert.match(code, /DEFAULT_APP_PORT = 17890/);
  assert.match(code, /"X-Api-Token": cfg\.token\.trim\(\)/);
  const m = JSON.parse(src("manifest.json"));
  assert.ok(m.host_permissions.includes("http://127.0.0.1/*"));
  assert.deepEqual(m.permissions, ["storage", "cookies", "tabs", "alarms"]);                      // chỉ thêm alarms (đánh thức service worker khi nghỉ 30–60 giây giữa hai SP); không scripting
  assert.match(m.description, /gắn video/i);
  const opt = src("options.html");
  assert.match(opt, /<label for="appPort">Cổng app Shopee Upload<\/label>/);
  assert.match(opt, /id="appPort"[^>]*placeholder="17890"/);
  const optJs = src("options.js");
  assert.match(optJs, /APP_SETTINGS_KEY/);
  assert.match(optJs, /parsePort\(\$\("appPort"\)\.value\)/);
});

test("hằng số khớp plan: selector / chữ nút / hạn chờ trong sync-core.js (ô video, hộp Chỉnh sửa Video, Xác nhận, Đang xử lý, Cập nhật / Hiển thị, 45 / 20 / 180 / 60 giây, 3 lỗi liên tiếp, mẩu 1 MB, nghỉ 20–30 giây); background nối video-run + video-client + nhịp khoá + resume", () => {
  const core = src("sync-core.js");
  assert.ok(core.includes('input: ".video-manager input[type=file][accept=\\"video/mp4\\"]"'));
  assert.ok(core.includes('duration: ".video-manager .video-duration"'));
  for (const frag of ['modalTitle: "Chỉnh sửa Video"', 'modalConfirm: "button.eds-button--primary"', 'confirmText: "Xác nhận"', 'processingText: "Đang xử lý"', 'emptyText: "Thêm video"',
    'live: "Cập nhật", draft: "Hiển thị"', "inputWaitMs: 45_000", "modalWaitMs: 20_000", "processWaitMs: 180_000", "resultWaitMs: 60_000", "maxConsecutiveFails: 3", "chunkBytes: 1024 * 1024",
    "pauseMinMs: 10000", "pauseMaxMs: 20000", "planBatch: 1000", "maxBytes: 30 * 1024 * 1024"]) assert.ok(core.includes(frag), frag);
  assert.ok(core.includes("/portal/product/list/all"));
  const bg = src("background.js");
  assert.match(bg, /import \{ createVideoRunner, ALARM_NAME as VIDEO_ALARM \} from "\.\/video-run\.js"/);
  assert.match(bg, /createVideoRunner\(\{/);
  assert.match(bg, /chrome\.alarms\?\.onAlarm\.addListener\(\(a\) => \{ if \(a\?\.name === VIDEO_ALARM\) videoRunner\.resume\(\)/);   // báo thức nghỉ giữa hai SP → đọc tiếp lượt
  assert.match(bg, /videoRunner\.resume\(\)/);                                                   // service worker dậy: đọc tiếp lượt đang dở
  assert.match(bg, /chrome\.storage\?\.session/);                                                // trạng thái lượt ở chrome.storage.session
  assert.match(bg, /setInterval\(\(\) => \{ videoRunner\.heartbeat\(\)/);
  assert.match(bg, /chrome\.tabs\.onRemoved\.addListener\(\(tabId\) => \{ videoRunner\.tabClosed\(tabId\)/);
  const run = src("video-run.js");
  assert.match(run, /kind: "attachVideo"/);
  for (const f of ["video-run.js", "video-client.js"]) assert.equal(/banhang\.shopee\.vn\/api|document\.|window\./.test(stripComments(src(f))), false, f);
});

test("page-bridge phần nghe: chỉ MỘT chỗ phát tin 'evt' (path / status / code / product_id), mặc định tắt (watching = false), bỏ qua request của chính cầu nối, vẫn chỉ MỘT chỗ POST", () => {
  const bridge = src("page-bridge.js");
  assert.match(bridge, /let watching = false;/);
  assert.equal([...bridge.matchAll(/kind: "evt"/g)].length, 1);
  assert.match(bridge, /kind: "evt", path, status: Number\.isInteger\(status\) \? status : null, code: f\.code, product_id: f\.productId \}/);
  assert.match(bridge, /if \(!watching \|\| ownCalls > 0\) return p;/);
  assert.match(bridge, /if \(watching\) install\(\); else uninstall\(\);/);          // chỉ cài / gỡ wrapper theo tin watch
  assert.equal([...bridge.matchAll(/method:\s*"POST"/g)].length, 1);
});
