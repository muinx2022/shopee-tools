// Lưới an toàn cho thư mục extension Seller Sync: mọi file .js parse được đúng loại, manifest trỏ tới file có thật, quyền host tối thiểu,
// không có token / URL Hub viết cứng, API GHI duy nhất là xoá bản nháp (GĐ14) và chỉ POST qua makePostJson.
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
const CLASSIC = new Set(["sync-core.js", "content.js"]);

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

test("manifest: MV3, file trỏ tới có thật, content script chỉ trên banhang.shopee.vn (sync-core nạp trước content)", () => {
  const m = JSON.parse(fs.readFileSync(path.join(ROOT, "manifest.json"), "utf8"));
  assert.equal(m.manifest_version, 3);
  assert.equal(m.background.type, "module");
  for (const f of [m.background.service_worker, m.action.default_popup, m.options_ui.page]) assert.ok(fs.existsSync(path.join(ROOT, f)), f);
  const cs = m.content_scripts;
  assert.equal(cs.length, 1);
  assert.deepEqual(cs[0].js, ["sync-core.js", "content.js"]);
  assert.deepEqual(cs[0].matches, ["https://banhang.shopee.vn/*"]);
  assert.equal(cs[0].world, "ISOLATED");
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

test("không có token / URL Hub viết cứng trong code; API GHI duy nhất là xoá bản nháp (POST chỉ trong makePostJson của sync-core)", () => {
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
    "/api/tool/mass_product/delete_product/",
  ]);
  // Chỉ MỘT chỗ POST (makePostJson) trong sync-core; không có PUT / DELETE / PATCH ở bất kỳ file nào.
  assert.equal([...core.matchAll(/method:\s*"POST"/g)].length, 1);
  const content = fs.readFileSync(path.join(ROOT, "content.js"), "utf8");
  assert.match(content, /method: "GET"/);
  assert.equal(/method:\s*"(POST|PUT|DELETE|PATCH)"/.test(content), false);          // content chỉ gọi POST qua core.makePostJson
  for (const f of files([".js"])) assert.equal(/method:\s*"(PUT|DELETE|PATCH)"/.test(fs.readFileSync(f, "utf8")), false, f);
});
