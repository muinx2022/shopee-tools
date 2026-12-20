// Lưới an toàn cho thư mục extension Đơn hàng: mọi file .js parse được (module), manifest hợp lệ + trỏ file có thật,
// quyền `cookies` (đọc SPC_CDS cho kiểu "vào thẳng banhang"), host đúng ba nơi, và lệnh `gotoSellerHome` được nối vào switch.
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { GOC } from "./moi-truong.mjs";

const doc = (f) => fs.readFileSync(path.join(GOC, f), "utf8");
const manifest = () => JSON.parse(doc("manifest.json"));

test("mọi file .js (kể cả shared/) parse được dưới dạng ES module", () => {
  const ds = [];
  const duyet = (dir) => {
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
      if (e.name === "tests") continue;
      const p = path.join(dir, e.name);
      if (e.isDirectory()) duyet(p); else if (e.name.endsWith(".js")) ds.push(p);
    }
  };
  duyet(GOC);
  assert.ok(ds.length >= 15, `chỉ thấy ${ds.length} file`);
  const hong = [];
  for (const f of ds) {
    const r = spawnSync(process.execPath, ["--input-type=module", "--check"], { input: fs.readFileSync(f, "utf8"), encoding: "utf8" });
    if (r.status !== 0) hong.push(`${f}: ${(r.stderr || "").trim().split("\n").slice(0, 4).join(" | ")}`);
  }
  assert.deepEqual(hong, []);
});

test("manifest: MV3, service worker module trỏ file có thật, content script đúng ba host", () => {
  const m = manifest();
  assert.equal(m.manifest_version, 3);
  assert.equal(m.background.type, "module");
  assert.ok(fs.existsSync(path.join(GOC, m.background.service_worker)));
  const hosts = ["https://banhang.shopee.vn/*", "https://subaccount.shopee.com/*", "https://accounts.shopee.vn/*"];
  assert.deepEqual([...m.host_permissions].sort(), [...hosts].sort());
  assert.equal(m.content_scripts.length, 2);
  assert.deepEqual([...m.content_scripts[0].matches].sort(), [...hosts].sort());
  for (const f of m.content_scripts[0].js) assert.ok(fs.existsSync(path.join(GOC, f)), f);
  assert.deepEqual(m.content_scripts[1].js, ["bat-tai-xlsx.js"]);
  assert.equal(m.content_scripts[1].world, "MAIN");
  assert.equal(m.content_scripts[1].run_at, "document_start");
  assert.equal(m.content_scripts[1].all_frames, true);
});

test("manifest: có quyền `cookies` (kiểu vào thẳng đọc SPC_CDS bằng chrome.cookies — cookie HttpOnly không đọc được qua document.cookie) và vẫn đủ quyền cũ", () => {
  const q = manifest().permissions;
  assert.ok(q.includes("cookies"), "thiếu quyền cookies — kiểu vào thẳng sẽ lùi về document.cookie, hỏng nếu SPC_CDS là HttpOnly");
  for (const cu of ["debugger", "tabs", "scripting", "storage", "alarms"]) assert.ok(q.includes(cu), cu);
});

test("background.js: nối lệnh gotoSellerHome + truyền cờ direct (=== true) cho ba lệnh cấp shop; lệnh cũ còn nguyên", () => {
  const bg = doc("background.js");
  assert.match(bg, /case "gotoSellerHome":\s*await gotoSellerHome\(/);
  assert.match(bg, /case "readShopList":\s*await doReadShopList\(cmd\.direct === true\)/);
  assert.match(bg, /case "openShopDetail":.*cmd\.direct === true/);
  assert.match(bg, /case "closeShopTab":\s*await doCloseShopTab\(cmd\.direct === true, String\(cmd\.shopId \|\| ""\)\)/);
  assert.match(bg, /case "gotoSellerCentre":/);
});

test("nhánh direct chỉ ĐỌC shop_info (không ghi): pageReadShopInfo không có POST/DELETE/PUT", () => {
  const js = doc("page-funcs.js");
  const a = js.indexOf("export async function pageReadShopInfo");
  const z = js.indexOf("export function pageShopRowCount");
  assert.ok(a >= 0 && z > a);
  assert.doesNotMatch(js.slice(a, z), /\b(POST|PUT|DELETE|PATCH)\b/);
  assert.match(js.slice(a, z), /\/api\/selleraccount\/shop_info\//);
});

test("cổng mặc định: dòng `const DEFAULT_PORT = 47821;` còn NGUYÊN chữ đúng 1 lần trong content.js và core.js (C# vá chuỗi này cho cửa sổ xem — OrdersBridgeLauncher.VaCongMacDinh)", () => {
  for (const f of ["content.js", "core.js"]) {
    const n = doc(f).split("const DEFAULT_PORT = 47821;").length - 1;
    assert.equal(n, 1, `${f} có ${n} chỗ khớp (cần đúng 1)`);
  }
});
