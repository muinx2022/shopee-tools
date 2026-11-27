// Lưới an toàn cho thư mục extension Seller Sync: mọi file .js parse được đúng loại, manifest trỏ tới file có thật, quyền host tối thiểu,
// không có token / URL Hub viết cứng, API GHI chỉ có hai: xoá bản nháp (GĐ14) và hiển thị bản nháp, chỉ POST qua makePostTo (makePostJson / makePublishPostJson).
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { spawnSync } from "node:child_process";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const files = (exts) => fs.readdirSync(ROOT).filter((f) => exts.includes(path.extname(f))).map((f) => path.join(ROOT, f));
const CLASSIC = new Set(["sync-core.js", "content.js", "page-bridge.js"]);

test("mọi file .js parse được (content script: vm.Script; còn lại: module qua node --check stdin)", () => {
  const js = files([".js"]);
  assert.ok(js.length >= 6, `chỉ thấy ${js.length} file`);
  const broken = [];
  for (const f of js) {
    const src = fs.readFileSync(f, "utf8");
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
  const m = JSON.parse(fs.readFileSync(path.join(ROOT, "manifest.json"), "utf8"));
  assert.equal(m.manifest_version, 3);
  assert.equal(m.minimum_chrome_version, "111");                                   // content_scripts world "MAIN" cần Chrome 111+
  assert.equal(m.background.type, "module");
  for (const f of [m.background.service_worker, m.action.default_popup, m.options_ui.page]) assert.ok(fs.existsSync(path.join(ROOT, f)), f);
  const cs = m.content_scripts;
  assert.equal(cs.length, 2);
  assert.deepEqual(cs[0].js, ["sync-core.js", "content.js"]);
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
    const html = fs.readFileSync(path.join(ROOT, page), "utf8");
    for (const s of html.matchAll(/<script[^>]*src="([^"]+)"/g)) assert.ok(fs.existsSync(path.join(ROOT, s[1])), s[1]);
  }
});

test("quyền: Seller Centre + Hub (+ localhost), cookies để đọc SPC_CDS / SPC_U; không <all_urls>", () => {
  const m = JSON.parse(fs.readFileSync(path.join(ROOT, "manifest.json"), "utf8"));
  assert.deepEqual(m.host_permissions, ["https://banhang.shopee.vn/*", "https://api.schedra.net/*", "http://localhost/*", "http://127.0.0.1/*"]);
  assert.ok(m.permissions.includes("cookies"));
  assert.equal(JSON.stringify(m).includes("<all_urls>"), false);
});

test("không có token / URL Hub viết cứng trong code; API GHI chỉ là xoá bản nháp + hiển thị bản nháp + xoá SP đang bán (POST chỉ ở MỘT chỗ trong sync-core: makePostTo; hai API sau đi qua cầu nối)", () => {
  const hits = [];
  for (const f of files([".js", ".html"])) {
    const src = fs.readFileSync(f, "utf8");
    if (f.endsWith(".js") && /schedra/i.test(src)) hits.push(`${f}: URL Hub viết cứng`);
    for (const m of src.matchAll(/(?:token|apiToken|X-Api-Token)["']?\s*[:=]\s*["']([^"']+)["']/gi)) hits.push(`${f}: ${m[0]}`);
  }
  assert.deepEqual(hits, []);
  const core = fs.readFileSync(path.join(ROOT, "sync-core.js"), "utf8");
  const apis = [...core.matchAll(/"(\/api\/[^"]+)"/g)].map((m) => m[1]);
  assert.deepEqual(apis, [
    "/api/selleraccount/shop_info/", "/api/v3/opt/mpsku/list/v2/search_product_list", "/api/v3/mpsku/list/v2/get_draft_product_list",
    "/api/tool/mass_product/delete_product/", "/api/tool/mass_product/publish_product/", "/api/v3/product/delete_product/",
  ]);
  // Chỉ MỘT chỗ POST (makePostTo, dùng cho cả hai API ghi) trong sync-core; không có PUT / DELETE / PATCH ở bất kỳ file nào.
  assert.equal([...core.matchAll(/method:\s*"POST"/g)].length, 1);
  const content = fs.readFileSync(path.join(ROOT, "content.js"), "utf8");
  assert.match(content, /method: "GET"/);
  assert.equal(/method:\s*"(POST|PUT|DELETE|PATCH)"/.test(content), false);          // content chỉ gọi POST qua core.makePostJson
  for (const f of files([".js"])) assert.equal(/method:\s*"(PUT|DELETE|PATCH)"/.test(fs.readFileSync(f, "utf8")), false, f);
});

test("page-bridge.js: hằng ORIGIN / PATH / PATH_DELETE_LIVE / TAG khớp sync-core.js; chỉ MỘT chỗ POST, chỉ tới API hiển thị bản nháp + xoá SP đang bán (KHÔNG có API xoá bản nháp); không dùng chrome.* / không có URL lạ", () => {
  const bridge = fs.readFileSync(path.join(ROOT, "page-bridge.js"), "utf8");
  const core = fs.readFileSync(path.join(ROOT, "sync-core.js"), "utf8");
  const pick = (src, name) => src.match(new RegExp(`const ${name} = "([^"]+)"`))?.[1];
  assert.equal(pick(bridge, "ORIGIN"), pick(core, "ORIGIN"));
  assert.equal(pick(bridge, "TAG"), pick(core, "BRIDGE_TAG"));
  assert.equal(pick(bridge, "PATH"), core.match(/publishDraft: "([^"]+)"/)[1]);
  assert.equal([...bridge.matchAll(/method:\s*"POST"/g)].length, 1);
  assert.equal(pick(bridge, "PATH_DELETE_LIVE"), core.match(/deleteLive: "([^"]+)"/)[1]);
  // đường dẫn API trong cầu nối đúng hai hằng: hiển thị bản nháp + xoá SP đang bán; không có đường xoá bản nháp.
  assert.deepEqual([...bridge.matchAll(/"(\/api\/[^"]+)"/g)].map((m) => m[1]), [pick(bridge, "PATH"), pick(bridge, "PATH_DELETE_LIVE")]);
  assert.equal(bridge.includes("/api/tool/mass_product/delete_product/"), false);
  const code = bridge.replace(/\/\*[\s\S]*?\*\//g, "");                                          // bỏ comment (có ghi URL ví dụ)
  assert.equal([...code.matchAll(/https?:\/\/[^\s"'`)]+/g)].filter((m) => m[0] !== "https://banhang.shopee.vn").length, 0);
  assert.equal(/chrome\./.test(bridge.replace(/\/\*[\s\S]*?\*\//g, "")), false);
});

test("nối dây: mọi id popup.js dùng có trong popup.html; mọi loại tin popup → content có case trong content.js; mọi loại tin content → background có case trong background.js", () => {
  const src = (f) => fs.readFileSync(path.join(ROOT, f), "utf8");
  const popupJs = src("popup.js");
  const popupHtml = src("popup.html");
  const htmlIds = new Set([...popupHtml.matchAll(/\bid="([^"]+)"/g)].map((m) => m[1]));
  const usedIds = new Set([...popupJs.matchAll(/\$\("([^"]+)"\)/g)].map((m) => m[1]));
  assert.deepEqual([...usedIds].filter((id) => !htmlIds.has(id)), []);
  const caseTypes = (code) => new Set([...code.matchAll(/case "([A-Z_]+)"/g)].map((m) => m[1]));
  const sentTypes = (code) => new Set([...code.matchAll(/type: "([A-Z_]+)"/g)].map((m) => m[1]));
  const content = src("content.js");
  const toContent = [...sentTypes(popupJs)].filter((t) => t !== "OPEN_OPTIONS");
  assert.deepEqual(toContent.filter((t) => !caseTypes(content).has(t)), []);
  const bgTypes = caseTypes(src("background.js"));
  assert.deepEqual([...sentTypes(content)].filter((t) => !bgTypes.has(t)), []);
  for (const t of ["SELLER_DELLIVE_CHECK", "SELLER_DELLIVE_PREPARE", "SELLER_DELLIVE_CONFIRM", "SELLER_DELLIVE_CANCEL", "SELLER_DELLIVE_STOP", "SELLER_DELLIVE_STATUS", "SELLER_DELLIVE_RECONFIRM"]) {
    assert.ok(caseTypes(content).has(t), t);
    assert.ok(sentTypes(popupJs).has(t), t);
  }
  for (const t of ["SELLER_DEL_REQ_PENDING", "SELLER_DEL_REQ_RESULT", "SELLER_DEL_REQ_CURRENT", "SELLER_DEL_REQ_UNCONFIRMED"]) assert.ok(bgTypes.has(t), t);
});
