// Lưới an toàn cho cả thư mục extension (ExtensionJsCuPhapTests của tests/Shopee.Core.Tests cũng quét mọi extension):
// - mọi file .js parse được (module: `node --input-type=module --check`, script thường: vm.Script) — một lỗi cú pháp là service worker chết ngay lúc nạp;
// - import tương đối trỏ tới file có thật và tên import có export tương ứng;
// - manifest trỏ tới file có thật, hook khai đúng world/run_at; không còn dấu vết app cũ / tên extension cũ.
// Chạy: node --test extensions/shopee-harvest/tests/*.test.mjs (từ gốc repo).
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { spawnSync } from "node:child_process";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");

// File thuộc extension (bỏ tests/ — manifest không nạp thư mục này).
const extFiles = (exts) => {
  const out = [];
  const walk = (dir) => {
    for (const ent of fs.readdirSync(dir, { withFileTypes: true })) {
      const full = path.join(dir, ent.name);
      if (ent.isDirectory()) { if (ent.name !== "tests") walk(full); }
      else if (exts.includes(path.extname(ent.name))) out.push(full);
    }
  };
  walk(ROOT);
  return out;
};

const JS_FILES = extFiles([".js"]);

test("có đủ file JS (chống xanh giả khi đường dẫn hỏng)", () => {
  assert.ok(JS_FILES.length >= 8, `chỉ thấy ${JS_FILES.length} file`);
});

// Script THƯỜNG (content script / executeScript files) — còn lại đều nạp dạng ES module (SW type=module, popup).
const CLASSIC_SCRIPTS = new Set(["pdp-hook.js", "pdp-store.js", "overlay.js", "panel-core.js", "panel.js"]);

test("mọi file .js parse được đúng loại (module qua node --check stdin, script thường qua vm.Script)", () => {
  // KHÔNG dùng `node --check file.js` cho module: Node 24 tự dò loại file và BỎ QUA lỗi cú pháp ở file .js có
  // `import` (đã thử: file có `import` + dấu `}` thừa vẫn exit 0) → đưa qua stdin với --input-type=module.
  const broken = [];
  for (const f of JS_FILES) {
    const src = fs.readFileSync(f, "utf8");
    if (CLASSIC_SCRIPTS.has(path.basename(f))) {
      try { new vm.Script(src, { filename: f }); } catch (e) { broken.push(`${f}: ${e.message}`); }
      continue;
    }
    const r = spawnSync(process.execPath, ["--input-type=module", "--check"], { input: src, encoding: "utf8" });
    if (r.status !== 0) broken.push(`${f}: ${(r.stderr || "").trim().split("\n").slice(0, 5).join(" | ")}`);
  }
  assert.deepEqual(broken, []);
});

// import { a, b as c } from "./x.js" / import x from "./x.js" / import "./x.js" (đủ cho các dạng repo dùng).
const IMPORT_RE = /^\s*import\s+(?:(\{[^}]*\})|([A-Za-z_$][\w$]*))?\s*(?:from\s+)?["'](\.{1,2}\/[^"']+)["']/gm;
const exportedNames = (src) => {
  const names = new Set();
  for (const m of src.matchAll(/^\s*export\s+(?:async\s+)?(?:const|let|var|function\*?|class)\s+([A-Za-z_$][\w$]*)/gm)) names.add(m[1]);
  for (const m of src.matchAll(/^\s*export\s*\{([^}]*)\}/gm)) {
    for (const part of m[1].split(",")) {
      const name = part.trim().split(/\s+as\s+/).pop();
      if (name) names.add(name);
    }
  }
  if (/^\s*export\s+default\b/m.test(src)) names.add("default");
  return names;
};

test("import tương đối trỏ tới file có thật và có export đúng tên", () => {
  const problems = [];
  for (const f of [...JS_FILES, ...extFiles([".mjs"])]) {
    const src = fs.readFileSync(f, "utf8");
    for (const m of src.matchAll(IMPORT_RE)) {
      const target = path.resolve(path.dirname(f), m[3]);
      if (!fs.existsSync(target)) { problems.push(`${f}: import "${m[3]}" → không có file`); continue; }
      const names = m[1]
        ? m[1].slice(1, -1).split(",").map((s) => s.trim().split(/\s+as\s+/)[0]).filter(Boolean)
        : m[2] ? ["default"] : [];
      const have = exportedNames(fs.readFileSync(target, "utf8"));
      for (const n of names) if (!have.has(n)) problems.push(`${f}: { ${n} } không được export bởi ${m[3]}`);
    }
  }
  assert.deepEqual(problems, []);
});

test("manifest: tên/phiên bản, file trỏ tới có thật, hook MAIN + kho ISOLATED, document_start trên host Shopee", () => {
  const manifest = JSON.parse(fs.readFileSync(path.join(ROOT, "manifest.json"), "utf8"));
  assert.equal(manifest.name, "Shopee Harvest Runner");
  assert.equal(manifest.version, "1.3.0");
  assert.equal(manifest.manifest_version, 3);
  assert.equal(manifest.background.type, "module");
  assert.ok(fs.existsSync(path.join(ROOT, manifest.background.service_worker)));
  assert.equal(manifest.action.default_popup, "popup.html"); // C# nhận extension runner qua popup.html
  assert.ok(fs.existsSync(path.join(ROOT, manifest.action.default_popup)));

  const cs = manifest.content_scripts;
  assert.equal(cs.length, 3);
  const byFile = Object.fromEntries(cs.map((c) => [c.js.join(","), c]));
  assert.equal(byFile["pdp-hook.js"]?.world, "MAIN");
  assert.equal(byFile["pdp-store.js"]?.world, "ISOLATED");
  // GĐ7: hộp nổi — panel-core.js nạp TRƯỚC panel.js (panel.js đọc globalThis.__shopeeHarvestPanelCore), world ISOLATED.
  assert.equal(byFile["panel-core.js,panel.js"]?.world, "ISOLATED");
  assert.equal(byFile["panel-core.js,panel.js"]?.run_at, "document_idle");
  for (const c of cs) {
    if (!c.js.includes("panel.js")) assert.equal(c.run_at, "document_start");
    assert.equal(c.all_frames, false);
    assert.deepEqual(c.matches, ["*://shopee.vn/*", "*://www.shopee.vn/*"]);
    for (const f of c.js) assert.ok(fs.existsSync(path.join(ROOT, f)), f);
  }

  for (const page of ["popup.html", "options.html"]) {
    const html = fs.readFileSync(path.join(ROOT, page), "utf8");
    for (const m of html.matchAll(/<script[^>]*src="([^"]+)"/g)) assert.ok(fs.existsSync(path.join(ROOT, m[1])), m[1]);
  }
  assert.equal(manifest.options_ui?.page, "options.html");
});

test("manifest 1.3.0: content script chỉ chạy trên trang SP (shopee.vn, www) — không chạy trên Seller Centre / subdomain khác", () => {
  const manifest = JSON.parse(fs.readFileSync(path.join(ROOT, "manifest.json"), "utf8"));
  // Khớp host theo luật match pattern của Chrome cho dạng "*://<host>/*" (host "*.x" = x và mọi subdomain).
  const hostMatches = (pattern, host) => {
    const h = /^\*:\/\/([^/]+)\/\*$/.exec(pattern)?.[1];
    if (!h) return false;
    return h.startsWith("*.") ? host === h.slice(2) || host.endsWith(h.slice(1)) : host === h;
  };
  const runsOn = (host) => manifest.content_scripts.every((c) =>
    c.matches.some((p) => hostMatches(p, host)) && !(c.exclude_matches ?? []).some((p) => hostMatches(p, host)));
  assert.ok(runsOn("shopee.vn"));
  assert.ok(runsOn("www.shopee.vn"));
  for (const host of ["banhang.shopee.vn", "seller.shopee.vn", "accounts.shopee.vn", "s.shopee.vn", "mall.shopee.vn"]) {
    assert.equal(runsOn(host), false, host);
  }
  // Quyền host (executeScript đọc kho, đọc URL tab) giữ nguyên toàn bộ *.shopee.vn — chỉ content script thu hẹp.
  assert.ok(manifest.host_permissions.includes("*://*.shopee.vn/*"));
});

test("manifest: icon 16/32/48/128 khai ở icons + action.default_icon, file có thật, là PNG đúng kích thước", () => {
  const manifest = JSON.parse(fs.readFileSync(path.join(ROOT, "manifest.json"), "utf8"));
  for (const [where, map] of [["icons", manifest.icons], ["action.default_icon", manifest.action?.default_icon]]) {
    assert.deepEqual(Object.keys(map ?? {}).sort((a, b) => a - b), ["16", "32", "48", "128"], where);
    for (const [size, rel] of Object.entries(map)) {
      const file = path.join(ROOT, rel);
      assert.ok(fs.existsSync(file), `${where}[${size}]: không có file ${rel}`);
      const png = fs.readFileSync(file);
      // PNG: 8 byte chữ ký, rồi chunk IHDR (chiều rộng/cao là 2 số 32-bit big-endian ở byte 16 và 20).
      assert.equal(png.subarray(0, 8).toString("hex"), "89504e470d0a1a0a", `${rel}: không phải PNG`);
      assert.equal(png.readUInt32BE(16), Number(size), `${rel}: sai chiều rộng`);
      assert.equal(png.readUInt32BE(20), Number(size), `${rel}: sai chiều cao`);
    }
  }
});

test("manifest GĐ7: quyền host tối thiểu — Shopee + Hub (+ localhost khi máy là Hub), không <all_urls>; Hub khác xin lúc Lưu", () => {
  const manifest = JSON.parse(fs.readFileSync(path.join(ROOT, "manifest.json"), "utf8"));
  assert.deepEqual(manifest.host_permissions, [
    "*://shopee.vn/*", "*://*.shopee.vn/*", "https://api.schedra.net/*", "http://localhost/*", "http://127.0.0.1/*",
  ]);
  assert.equal(JSON.stringify(manifest).includes("<all_urls>"), false);
  assert.deepEqual(manifest.optional_host_permissions, ["https://*/*"]);
});

test("GĐ7: không có token / URL Hub viết cứng trong code extension (cấu hình nằm ở chrome.storage.local)", () => {
  const hits = [];
  for (const f of extFiles([".js", ".html"])) {
    const src = fs.readFileSync(f, "utf8");
    // URL Hub chỉ được nằm ở manifest (quyền host) và chữ gợi ý (placeholder) của options.html — không nằm trong code.
    if (f.endsWith(".js") && /schedra/i.test(src)) hits.push(`${f}: URL Hub viết cứng`);
    for (const m of src.matchAll(/\b(?:token|apiToken|X-Api-Token)["']?\s*[:=]\s*["']([^"']+)["']/gi)) hits.push(`${f}: ${m[0]}`);
  }
  assert.deepEqual(hits, []);
});

test("không còn dấu vết app cũ / tên extension cũ / content.js", () => {
  assert.equal(fs.existsSync(path.join(ROOT, "content.js")), false);
  const hits = [];
  for (const f of extFiles([".js", ".json", ".html"])) {
    const src = fs.readFileSync(f, "utf8");
    if (/Shopee Data Runner/.test(src)) hits.push(`${f}: "Shopee Data Runner"`);
    if (new RegExp("Big" + "seller Account|log in Big" + "seller|crawl_btn|big_crawl|needLogin|alreadyScraped|__launcherExecuteScrapeStep|hasScrapeStep\\s*:", "i").test(src)) hits.push(`${f}: dấu vết app cũ/scrape`);
  }
  assert.deepEqual(hits, []);
});

test("background: có __launcherExecuteHarvestStep và probe trả cờ hasHarvestStep", () => {
  const src = fs.readFileSync(path.join(ROOT, "background.js"), "utf8");
  assert.match(src, /globalThis\.__launcherExecuteHarvestStep\s*=/);
  // GĐ7: 3 lệnh của chế độ tự động có hàm + có trong bảng handler (C# gọi tên lệnh qua SW / popup).
  // GĐ8: + lệnh tải MỘT ảnh gốc về cho app ghi ra ổ (thay 2 lệnh lượt ảnh đẩy Hub của GĐ9).
  for (const [fn, method] of [["__launcherPrepareHarvestClick", "prepareHarvestClick"], ["__launcherGetHarvestClickResult", "getHarvestClickResult"], ["__launcherPanelButtonRect", "panelButtonRect"],
    ["__launcherFetchSourceImage", "fetchSourceImage"],
    ["__launcherHarvestCaptureInPlace", "harvestCaptureInPlace"]]) {   // GĐ7.2: bấm không tới → lấy tại chỗ
    assert.match(src, new RegExp(`globalThis\\.${fn}\\s*=`));
    assert.match(src, new RegExp(`${method}: globalThis\\.${fn},`));
  }
  assert.match(src, /hasHarvestStep:\s*\n?\s*typeof globalThis\.__launcherExecuteHarvestStep === "function"/);
  assert.match(src, /hasSourceImageFetch:\s*typeof globalThis\.__launcherFetchSourceImage === "function"/);
  // GĐ8: không còn đường đẩy ảnh lên Hub / hàng đợi ảnh trong extension; lệnh Dừng huỷ ảnh đang tải.
  assert.equal(/__launcherStartSourceImages|__launcherSourceImagesStatus|createSourceImageQueue|source-images\/|SOURCE_IMAGES/.test(src), false);
  assert.match(src.slice(src.indexOf("globalThis.__launcherAbortStep =")), /imageFetcher\.abort\(\)/);
});

test("popup / hộp nổi: không còn dòng 'Ảnh gốc' của GĐ9 (ảnh nằm trên ổ máy chạy app, extension không giữ trạng thái)", () => {
  for (const name of ["popup.js", "popup.html"]) {
    const src = fs.readFileSync(path.join(ROOT, name), "utf8");
    assert.equal(/sourceImages|SOURCE_IMAGES|renderSourceImages/.test(src), false, name);
  }
});

test("background/popup KHÔNG gọi thẳng get_pc (không fetch, không URL get_pc) — chống thêm lại đường gọi thẳng", () => {
  for (const name of ["background.js", "popup.js", "options.js", "click-flow.js", "hub-queue.js", "panel.js", "panel-core.js"]) {
    const src = fs.readFileSync(path.join(ROOT, name), "utf8");
    // Bỏ comment để không dính chữ "fetch"/"get_pc" trong giải thích.
    const code = src.replace(/\/\/[^\n]*/g, "").replace(/\/\*[\s\S]*?\*\//g, "");
    // get_pc chỉ được nhắc trong CHUỖI thông báo/log, không được dựng URL endpoint hay gọi fetch.
    assert.equal(/\bfetch\s*\(/.test(code), false, `${name}: không được gọi fetch(`);
    assert.equal(/\/api\/v4\/pdp\/get_pc/.test(code), false, `${name}: không được dựng URL endpoint get_pc`);
    assert.equal(/credentials\s*:/.test(code), false, `${name}: không được dựng request get_pc`);
  }
});

test("popup: tên dùng từ pdp-core.js nạp động có export thật", () => {
  const popup = fs.readFileSync(path.join(ROOT, "popup.js"), "utf8");
  assert.match(popup, /import\("\.\/pdp-core\.js"\)/);
  const have = exportedNames(fs.readFileSync(path.join(ROOT, "pdp-core.js"), "utf8"));
  // `core.xxx(` — biến giữ module nạp động (bỏ qua chữ "pdp-core.js" trong chuỗi/comment).
  const used = [...popup.matchAll(/(?<![\w$.-])core\.([A-Za-z_$][\w$]*)\s*\(/g)].map((m) => m[1]);
  assert.ok(used.length >= 2);
  for (const n of used) assert.ok(have.has(n), `pdp-core.js không export ${n}`);
});
