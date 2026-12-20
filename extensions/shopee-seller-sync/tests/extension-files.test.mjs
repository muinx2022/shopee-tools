// Lưới an toàn cho thư mục extension Seller Sync: mọi file .js parse được đúng loại, manifest trỏ tới file có thật, quyền host tối thiểu,
// không có token / URL Hub viết cứng, API GHI chỉ có hai: xoá bản nháp (GĐ14) và xoá SP đang bán; hiển thị bản nháp KHÔNG gọi API (lái giao diện). Chỉ POST qua makePostTo.
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { spawnSync } from "node:child_process";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const files = (exts) => fs.readdirSync(ROOT).filter((f) => exts.includes(path.extname(f))).map((f) => path.join(ROOT, f));
const CLASSIC = new Set(["sync-core.js", "app-drive.js", "content.js", "page-bridge.js"]);

test("mọi file .js parse được (content script: vm.Script; còn lại: module qua node --check stdin)", () => {
  const js = files([".js"]);
  assert.ok(js.length >= 6, `chỉ thấy ${js.length} file`);
  const broken = [];
  for (const f of js) {
    const src = readSrc(f);
    if (CLASSIC.has(path.basename(f))) {
      try { new vm.Script(src, { filename: f }); } catch (e) { broken.push(`${f}: ${e.message}`); }
      continue;
    }
    const r = spawnSync(process.execPath, ["--input-type=module", "--check"], { input: src, encoding: "utf8" });
    if (r.status !== 0) broken.push(`${f}: ${(r.stderr || "").trim().split("\n").slice(0, 5).join(" | ")}`);
  }
  assert.deepEqual(broken, []);
});

test("manifest: MV3, file trỏ tới có thật, content script chỉ trên banhang.shopee.vn (sync-core nạp trước content; page-bridge.js ở world MAIN cho cầu nối hiển thị)", () => {
  const m = JSON.parse(readSrc(path.join(ROOT, "manifest.json")));
  assert.equal(m.manifest_version, 3);
  assert.equal(m.minimum_chrome_version, "111");                                   // content_scripts world "MAIN" cần Chrome 111+
  assert.equal(m.background.type, "module");
  for (const f of [m.background.service_worker, m.action.default_popup, m.options_ui.page]) assert.ok(fs.existsSync(path.join(ROOT, f)), f);
  const cs = m.content_scripts;
  assert.equal(cs.length, 2);
  assert.deepEqual(cs[0].js, ["sync-core.js", "app-drive.js", "content.js"]);
  assert.deepEqual(cs[0].matches, ["https://banhang.shopee.vn/*"]);
  assert.equal(cs[0].world, "ISOLATED");
  // Cầu nối main world: khai tĩnh trong manifest (không bị CSP của trang chặn như thẻ <script src>, không cần web_accessible_resources / scripting), chỉ banhang.shopee.vn.
  assert.deepEqual(cs[1].js, ["page-bridge.js"]);
  assert.deepEqual(cs[1].matches, ["https://banhang.shopee.vn/*"]);
  assert.equal(cs[1].world, "MAIN");
  assert.equal(cs[1].run_at, "document_start");
  assert.equal(cs[1].all_frames, false);
  for (const c of cs) for (const f of c.js) assert.ok(fs.existsSync(path.join(ROOT, f)), f);
  assert.equal("web_accessible_resources" in m, false);
  for (const page of ["popup.html", "options.html"]) {
    const html = readSrc(path.join(ROOT, page));
    for (const s of html.matchAll(/<script[^>]*src="([^"]+)"/g)) assert.ok(fs.existsSync(path.join(ROOT, s[1])), s[1]);
  }
});

test("quyền: Seller Centre + Hub (+ localhost), cookies để đọc SPC_CDS / SPC_U; không <all_urls>", () => {
  const m = JSON.parse(readSrc(path.join(ROOT, "manifest.json")));
  assert.deepEqual(m.host_permissions, ["https://banhang.shopee.vn/*", "https://api.schedra.net/*", "http://localhost/*", "http://127.0.0.1/*"]);
  assert.ok(m.permissions.includes("cookies"));
  assert.equal(JSON.stringify(m).includes("<all_urls>"), false);
});

test("không có token / URL Hub viết cứng trong code; API GHI chỉ là xoá bản nháp + xoá SP đang bán (POST chỉ ở MỘT chỗ trong sync-core: makePostTo; API sau đi qua cầu nối); không có publish_product", () => {
  const hits = [];
  for (const f of files([".js", ".html"])) {
    const src = readSrc(f);
    if (f.endsWith(".js") && /schedra/i.test(src)) hits.push(`${f}: URL Hub viết cứng`);
    for (const m of src.matchAll(/\b(?:token|apiToken|X-Api-Token)["']?\s*[:=]\s*["']([^"']+)["']/gi)) hits.push(`${f}: ${m[0]}`);
  }
  assert.deepEqual(hits, []);
  const core = readSrc(path.join(ROOT, "sync-core.js"));
  const apis = [...core.matchAll(/"(\/api\/[^"]+)"/g)].map((m) => m[1]);
  assert.deepEqual(apis, [
    "/api/selleraccount/shop_info/", "/api/v3/opt/mpsku/list/v2/search_product_list", "/api/v3/mpsku/list/v2/get_draft_product_list",
    "/api/v3/mpsku/list/v2/get_banned_product_list", "/api/v3/mpsku/list/v2/search_deboosted_product_list", "/api/v3/mpsku/list/v2/get_reviewing_product_list",   // ĐỌC (GET) vi phạm + chờ duyệt (tuỳ chọn)
    "/api/tool/mass_product/delete_product/", "/api/v3/product/delete_product/",
    "/api/v3/product/get_product_info",                                                  // GĐ11b: ĐỌC (GET) parent_sku + video_list của một SP
    "/api/v3/opt/mpsku/list/v2/search_need_optimized_product_list",                      // lập kế hoạch gắn video: SP đang bán đã có video chưa (task 25)
    "/api/v3/opt/mpsku/list/get_product_count_limit",                                    // ĐỌC (GET) hạn mức đăng bán của shop (suất còn trống cho lượt hiển thị)
  ]);
  // Chỉ MỘT chỗ POST (makePostTo, dùng cho cả hai API ghi) trong sync-core; không có PUT / DELETE / PATCH ở bất kỳ file nào.
  assert.equal([...core.matchAll(/method:\s*"POST"/g)].length, 1);
  const content = readSrc(path.join(ROOT, "content.js"));
  assert.match(content, /method: "GET"/);
  assert.equal(/method:\s*"(POST|PUT|DELETE|PATCH)"/.test(content), false);          // content chỉ gọi POST qua core.makePostJson
  for (const f of files([".js"])) assert.equal(/method:\s*"(PUT|DELETE|PATCH)"/.test(readSrc(f)), false, f);
});

test("page-bridge.js: hằng ORIGIN / PATH / PATH_DELETE_LIVE / TAG khớp sync-core.js; chỉ MỘT chỗ POST, chỉ tới API xoá SP đang bán (KHÔNG có API xoá bản nháp, KHÔNG có hiển thị bản nháp); không dùng chrome.* / không có URL lạ", () => {
  const bridge = readSrc(path.join(ROOT, "page-bridge.js"));
  const core = readSrc(path.join(ROOT, "sync-core.js"));
  const content0 = readSrc(path.join(ROOT, "content.js"));
  const pick = (src, name) => src.match(new RegExp(`const ${name} = "([^"]+)"`))?.[1];
  assert.equal(pick(bridge, "ORIGIN"), pick(core, "ORIGIN"));
  assert.equal(pick(bridge, "TAG"), pick(core, "BRIDGE_TAG"));
  assert.equal(pick(bridge, "PATH"), undefined);                                  // KHÔNG còn API hiển thị bản nháp: hiển thị lái giao diện
  assert.equal(bridge.includes("publish_product"), false);
  assert.equal(content0.includes("publish_product"), false);
  assert.equal([...bridge.matchAll(/method:\s*"POST"/g)].length, 1);
  assert.equal(pick(bridge, "PATH_DELETE_LIVE"), core.match(/deleteLive: "([^"]+)"/)[1]);
  // đường dẫn API trong cầu nối: hai đường GHI (hiển thị bản nháp + xoá SP đang bán; không có đường xoá bản nháp) + tiền tố chỉ NGHE của GĐ11b (WATCH_PREFIX, không gửi gì tới đó).
  assert.deepEqual([...bridge.matchAll(/"(\/api\/[^"]+)"/g)].map((m) => m[1]), [pick(bridge, "PATH_DELETE_LIVE")]);
  assert.equal(pick(bridge, "WATCH_PREFIX"), "/api/");
  assert.equal(pick(bridge, "WATCH_PREFIX"), pick(core, "VIDEO_WATCH_PREFIX"));                                    // cùng tiền tố nghe với sync-core (parseBridgeEvent)
  const skipList = (src, name) => src.match(new RegExp(`const ${name} = (?:Object\\.freeze\\()?\\[([^\\]]*)\\]`))?.[1].match(/"[^"]+"/g).join(",");
  assert.equal(skipList(bridge, "WATCH_SKIP"), '"/get_","/search_","/check_"');
  assert.equal(skipList(bridge, "WATCH_SKIP"), skipList(core, "VIDEO_WATCH_SKIP"));                                // cùng danh sách path đọc bị bỏ qua ở hai phía
  assert.equal(bridge.includes("/api/tool/mass_product/delete_product/"), false);
  const code = bridge.replace(/\/\*[\s\S]*?\*\//g, "");                                          // bỏ comment (có ghi URL ví dụ)
  assert.equal([...code.matchAll(/https?:\/\/[^\s"'`)]+/g)].filter((m) => m[0] !== "https://banhang.shopee.vn").length, 0);
  assert.equal(/chrome\./.test(bridge.replace(/\/\*[\s\S]*?\*\//g, "")), false);
});

test("nối dây: mọi id popup.js dùng có trong popup.html; mọi loại tin popup → content có case trong content.js; mọi loại tin content → background có case trong background.js", () => {
  const src = (f) => readSrc(path.join(ROOT, f));
  const popupJs = src("popup.js");
  const popupHtml = src("popup.html");
  const htmlIds = new Set([...popupHtml.matchAll(/\bid="([^"]+)"/g)].map((m) => m[1]));
  const usedIds = new Set([...popupJs.matchAll(/\$\("([^"]+)"\)/g)].map((m) => m[1]));
  assert.deepEqual([...usedIds].filter((id) => !htmlIds.has(id)), []);
  const caseTypes = (code) => new Set([...code.matchAll(/case "([A-Z_]+)"/g)].map((m) => m[1]));
  const sentTypes = (code) => new Set([...code.matchAll(/type: "([A-Z_]+)"/g)].map((m) => m[1]));
  const content = src("content.js");
  const toContent = [...sentTypes(popupJs)].filter((t) => t !== "OPEN_OPTIONS" && t !== "HUB_INFO");   // HUB_INFO: hỏi background (cấu hình Hub do app cấp), không đi tới content
  assert.deepEqual(toContent.filter((t) => !caseTypes(content).has(t)), []);
  const bgTypes = caseTypes(src("background.js"));
  assert.deepEqual([...sentTypes(content)].filter((t) => !bgTypes.has(t)), []);
  for (const t of ["SELLER_DELLIVE_CHECK", "SELLER_DELLIVE_PREPARE", "SELLER_DELLIVE_CONFIRM", "SELLER_DELLIVE_CANCEL", "SELLER_DELLIVE_STOP", "SELLER_DELLIVE_STATUS", "SELLER_DELLIVE_RECONFIRM"]) {
    assert.ok(caseTypes(content).has(t), t);
    assert.ok(sentTypes(popupJs).has(t), t);
  }
  for (const t of ["SELLER_DEL_REQ_PENDING", "SELLER_DEL_REQ_RESULT", "SELLER_DEL_REQ_CURRENT", "SELLER_DEL_REQ_UNCONFIRMED"]) assert.ok(bgTypes.has(t), t);
});

test("đợt 2c — bố trí popup.html: Đồng bộ → Cài đặt Hub nhỏ → ô kết quả chung (#result) → Yêu cầu từ app (#reqZone, ẩn mặc định) → Bản nháp (xanh) → Vùng nguy hiểm (đỏ, dưới cùng); không còn ô kết quả riêng của từng nút; màu: cam đọc / xanh đăng / đỏ xoá", () => {
  const html = readSrc(path.join(ROOT, "popup.html"));
  const at = (needle) => { const i = html.indexOf(needle); assert.ok(i >= 0, needle); return i; };
  const body = html.slice(html.indexOf("<body>"));
  const idx = (needle) => { const i = body.indexOf(needle); assert.ok(i >= 0, needle); return i; };
  const sync = idx('id="syncBtn"');
  const opt = idx('id="optBtn"');
  const result = idx('id="result"');
  const last = idx('id="last"');
  const req = idx('id="reqZone"');
  const pub = idx('class="pub-zone"');
  const danger = idx('class="danger-zone"');
  assert.ok(sync < opt && opt < result && result < last && last < req && req < pub && pub < danger, "sai thứ tự khối");
  // khối yêu cầu nằm hẳn trong #reqZone (ở giữa Đồng bộ và Bản nháp); Xoá bản nháp nằm trong vùng nguy hiểm, dưới cùng
  for (const id of ["dlView", "dlReconf", "dlPanel", "dlStop", "dlWarn", "dlReq"]) assert.ok(idx(`id="${id}"`) > req && idx(`id="${id}"`) < pub, id);
  for (const id of ["delBtn", "delPanel", "stopBtn"]) assert.ok(idx(`id="${id}"`) > danger, id);
  for (const id of ["pubBtn", "pubPanel", "pubStopBtn"]) assert.ok(idx(`id="${id}"`) > pub && idx(`id="${id}"`) < danger, id);
  assert.match(body, /id="reqZone"[^>]*\bhidden\b/);                                  // không có việc → ẩn
  for (const gone of ["status", "pubStatus", "delStatus", "dlStatus"]) assert.equal(body.includes(`id="${gone}"`), false, gone);
  // màu ý nghĩa: cam (đồng bộ) / xanh (đăng) / đỏ (xoá)
  assert.match(html, /#syncBtn \{ background: #ee4d2d/);
  assert.match(html, /#pubBtn, #pubGo, #pubStopBtn \{ background: #15803d/);
  assert.match(html, /#dlView, #dlGo, #dlStop, #dlReconf, #delBtn, #delGo, #stopBtn \{ background: #b91c1c/);
  // đoạn giới thiệu ngắn (≤ 2 câu)
  const intro = body.match(/<p>([\s\S]*?)<\/p>/)[1];
  assert.ok(intro.split(/[.!?]\s/).length <= 3 && intro.length < 220, intro);
  // popup.js ghi MỌI kết quả vào #result
  const js = readSrc(path.join(ROOT, "popup.js"));
  assert.match(js, /\$\("result"\)\.textContent = text/);
  for (const gone of ["status", "pubStatus", "delStatus", "dlStatus"]) assert.equal(js.includes(`$("${gone}")`), false, gone);
  void at;
});

test("đợt 2c — tải lại trang: chỉ content.js gọi location.reload (một chỗ, qua scheduleReload), có sessionStorage khoá chung với core, không tự chạy thao tác khi vào trang", () => {
  const content = readSrc(path.join(ROOT, "content.js"));
  assert.equal([...content.matchAll(/location\.reload\(/g)].length, 1);
  assert.match(content, /core\.RELOAD_NOTE_KEY/);
  assert.match(content, /core\.shouldReloadAfter\(/);
  for (const f of ["popup.js", "background.js", "sync-core.js", "hub-client.js", "page-bridge.js"]) assert.equal(/location\.reload\(/.test(readSrc(path.join(ROOT, f))), false, f);
  // sau khối khởi động chỉ có mount / render / showSavedResult / checkDeleteLive (hỏi Hub) — không gọi run / confirm* / prepare*
  const startAt = content.lastIndexOf("  mount();\n  render();");
  assert.ok(startAt >= 0, "không thấy khối khởi động cuối content.js (mount / render)");
  const start = content.slice(startAt);
  for (const bad of ["run()", "confirmDelete", "confirmPublish", "confirmDeleteLive", "reconfirmDeleteLive", "prepareDelete", "preparePublish", "syncOnce"]) assert.equal(start.includes(bad), false, bad);
  assert.match(start, /showSavedResult\(\)/);
});

test("đợt 2c — MỌI nút nổi chạy thao tác đều đi qua floatAction (đường chung): không handler nào gọi thẳng run / confirm* / reconfirm* (trừ định nghĩa, tin nhắn popup qua respond, và chính floatAction); đủ 5 nút", () => {
  const content = readSrc(path.join(ROOT, "content.js"));
  const mountAt = content.indexOf("const mount = () => {");
  const mountEnd = content.indexOf("const syncPanel");
  assert.ok(mountAt >= 0 && mountEnd > mountAt, "không thấy khối mount trong content.js");
  const mount = content.slice(mountAt, mountEnd);
  const handlers = [...mount.matchAll(/(\w+)\.addEventListener\("click", (async )?\(\) => \{([\s\S]*?)\n    \}\);|(\w+)\.addEventListener\("click", (async )?\(\) => \{([^\n]*?)\}\);/g)];
  assert.ok(handlers.length >= 10, `chỉ thấy ${handlers.length} handler`);
  const opCalls = /\b(run|confirmPublish|confirmDelete|confirmDeleteLive|reconfirmDeleteLive)\b\s*\(/;
  const viaFloat = new Map();
  for (const h of handlers) {
    const name = h[1] ?? h[4];
    const body = h[3] ?? h[6] ?? "";
    const calls = opCalls.test(body.replace(/floatAction\([^)]*\)/g, "")) || /await (run|confirmPublish|confirmDelete|confirmDeleteLive|reconfirmDeleteLive)\b/.test(body);
    assert.equal(calls && !/floatAction\(/.test(body), false, `${name} gọi thẳng thao tác, không qua floatAction`);
    if (/floatAction\(/.test(body)) viaFloat.set(name, true);
  }
  for (const btn of ["button", "pubConfirm", "delConfirm", "lConfirm", "lReconf"]) assert.equal(viaFloat.has(btn), true, `${btn} phải qua floatAction`);
  // ngoài mount, floatAction / afterAction chỉ có ở các chỗ dự kiến; thao tác confirm* không được gọi thẳng ở đâu khác ngoài listener (respond) và floatAction
  const stray = content.split("\n").filter((l) => /(?<!core\.)\b(confirmPublish|confirmDelete|confirmDeleteLive|reconfirmDeleteLive)\(/.test(l) && !/const (confirmPublish|confirmDelete|confirmDeleteLive|reconfirmDeleteLive) =/.test(l) && !/floatAction\(|respond\(/.test(l) && !/^\s*(\/\/|\*|\/\*\*)/.test(l)
    // NGOẠI LỆ DUY NHẤT (plan 2026-12-10): ống nối "Xoá bản nháp tự động" của app (app-drive.js) — người dùng đã đồng ý MỘT lần ở hộp xác nhận phía app; ops.confirmDelete là dây nối, có test riêng ở app-drive.test.mjs
    && !/^\s*confirmDelete: \(planId\) => confirmDelete\(planId\),\s*$/.test(l)
    // NGOẠI LỆ THỨ HAI (plan 2026-12-11): ống nối "Tự xoá SP đang bán theo yêu cầu" (app-drive.js deleteLiveStart) — yêu cầu ĐÃ có số xác nhận gõ ở Product Man (kế hoạch oneClick bắt buộc, kiểm lại ở app-drive.js), cờ deleteLive riêng; có test ở app-drive.test.mjs
    && !/^\s*confirmDeleteLive: \(planId, typed\) => confirmDeleteLive\(planId, typed\),\s*$/.test(l)
    // NGOẠI LỆ THỨ BA: ống nối "Hiển thị bản nháp" sau Auto Upload (app-drive.js publishStart) — tái dùng đúng preparePublish + confirmPublish, có test ở app-drive.test.mjs
    && !/^\s*confirmPublish: \(planId\) => confirmPublish\(planId\),\s*$/.test(l));
  assert.deepEqual(stray, []);
});

test("popup (09/12/2026): xoá SP theo yêu cầu app — nút 'Xoá các SP đã chọn' → panel tóm tắt có nút 'Xác nhận' + 'Huỷ'; ô gõ số dlTyped ẩn sẵn (chỉ hiện khi thiếu confirmedCount); xác nhận gửi planId + số gõ (nếu có)", () => {
  const html = readSrc(path.join(ROOT, "popup.html"));
  assert.match(html, /<button id="dlView"[^>]*>Xoá các SP đã chọn<\/button>/);
  assert.match(html, /<button id="dlGo" type="button">Xác nhận<\/button>/);
  assert.match(html, /<input id="dlTyped"[^>]*\bhidden\b/);
  assert.doesNotMatch(html, /Xem &amp; xoá/);
  const js = readSrc(path.join(ROOT, "popup.js"));
  assert.match(js, /\{ type: "SELLER_DELLIVE_CONFIRM", planId: dlPlanId, typed: \$\("dlTyped"\)\.value \}/);
  assert.match(js, /\$\("dlTyped"\)\.hidden = s\.oneClick === true/);
  assert.match(html, /id="dlTyped"/);
  assert.doesNotMatch(html, /id="delTyped"/);
  assert.match(js, /\{ type: "SELLER_DELETE_CONFIRM", planId \}/);
});
