// Shopee Seller Sync — app-config.js: cấu hình Hub do app check đơn cấp (file app-config.json cạnh manifest) so với cấu hình người dùng tự nhập.
// Phủ: có file / không file / storage có sẵn / JSON hỏng, thứ tự ưu tiên, đọc file một lần, nối dây background.js (mọi chỗ đọc cấu hình đi qua một hàm).
// Chạy: node --test "extensions/shopee-seller-sync/tests/*.test.mjs" (từ workspace/).
import test from "node:test";
import assert from "node:assert/strict";
import path from "node:path";
import { fileURLToPath } from "node:url";
import {
  APP_CONFIG_FILE, APP_CONFIG_SOURCE, parseAppConfig, pickHubSettings, createAppConfig, describeHubSource, missingHostPermissionReason, appConfigPermissionPattern,
} from "../app-config.js";
import { isHubConfigured } from "../hub-client.js";
import { readSrc } from "./read-src.mjs";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const APP = JSON.stringify({ url: "https://api.example.com", token: "tok-app", source: "orders-app" });
const USER = { url: "http://localhost:8088", token: "tok-user" };

test("tên file khớp hằng phía C# (ProductManExtension.TenFileCauHinh) — ghi nguyên văn app-config.json", () => {
  assert.equal(APP_CONFIG_FILE, "app-config.json");
  assert.equal(APP_CONFIG_SOURCE, "orders-app");
});

test("parseAppConfig: hợp lệ → hub chuẩn hoá (url, token cắt khoảng trắng, source cố định); JSON hỏng / không phải object → null; thiếu / sai hub thì hub = null nhưng công tắc vẫn đọc được", () => {
  assert.deepEqual(parseAppConfig(JSON.stringify({ url: "https://api.example.com/x?y=1", token: "  t  " })), { hub: { url: "https://api.example.com", token: "t", source: "orders-app" }, quietAuto: false, deleteCheck: false });
  assert.equal(parseAppConfig("{ không phải json"), null);
  assert.equal(parseAppConfig(""), null);
  assert.equal(parseAppConfig("null"), null);
  assert.equal(parseAppConfig("[]"), null);
  assert.equal(parseAppConfig("42"), null);
  // app chưa nối Hub vẫn ghi file để bật im lặng: hub = null, quietAuto đọc được
  assert.deepEqual(parseAppConfig(JSON.stringify({ source: "orders-app", quietAuto: true })), { hub: null, quietAuto: true, deleteCheck: false });
  assert.deepEqual(parseAppConfig(JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true })), { hub: null, quietAuto: true, deleteCheck: true });
  assert.equal(parseAppConfig(JSON.stringify({ url: "https://api.example.com" })).hub, null);                              // thiếu token
  assert.equal(parseAppConfig(JSON.stringify({ url: "https://api.example.com", token: "   " })).hub, null);                // token rỗng
  assert.equal(parseAppConfig(JSON.stringify({ token: "t" })).hub, null);                                                  // thiếu url
  assert.equal(parseAppConfig(JSON.stringify({ url: "http://192.168.1.5:8088", token: "t" })).hub, null);                  // http ra ngoài máy: không gửi token qua http trơn
  assert.equal(parseAppConfig(JSON.stringify({ url: "http://localhost:8088", token: "t" })).hub.url, "http://localhost:8088");
});

test("quietAuto chỉ bật khi đúng boolean true (chuỗi 'true' / 1 / 'yes' / null không tính)", () => {
  for (const v of [true]) assert.equal(parseAppConfig(JSON.stringify({ quietAuto: v })).quietAuto, true);
  for (const v of ["true", 1, "yes", null, false, [], {}]) assert.equal(parseAppConfig(JSON.stringify({ quietAuto: v })).quietAuto, false, JSON.stringify(v));
  assert.equal(parseAppConfig("{}").quietAuto, false);
});

test("deleteCheck (cờ của cửa sổ xem): chỉ bật khi đúng boolean true VÀ đang im lặng; không có / sai kiểu → false", async () => {
  for (const v of ["true", 1, "yes", null, false, [], {}]) assert.equal(parseAppConfig(JSON.stringify({ quietAuto: true, deleteCheck: v })).deleteCheck, false, JSON.stringify(v));
  assert.equal(parseAppConfig("{}").deleteCheck, false);
  const mk = (file) => createAppConfig({ readStored: async () => undefined, readAppFile: async () => file });
  assert.equal(await mk(JSON.stringify({ source: "orders-app", quietAuto: true, deleteCheck: true })).isDeleteCheck(), true);
  assert.equal(await mk(JSON.stringify({ source: "orders-app", quietAuto: true })).isDeleteCheck(), false);               // làn thường của check đơn: không cờ → im lặng hoàn toàn
  assert.equal(await mk(JSON.stringify({ source: "orders-app", deleteCheck: true })).isDeleteCheck(), false);             // cờ mà không im lặng: vô nghĩa
  assert.equal(await mk(null).isDeleteCheck(), false);
  assert.equal(await mk("{ hỏng").isDeleteCheck(), false);
});

test("pickHubSettings: storage đủ url + token THẮNG cấu hình app; không thì app; không cả hai → như trước", () => {
  const app = parseAppConfig(APP).hub;
  assert.equal(pickHubSettings(USER, app), USER);
  assert.deepEqual(pickHubSettings(undefined, app), app);
  assert.deepEqual(pickHubSettings({}, app), app);
  assert.deepEqual(pickHubSettings({ url: "https://x.example.com" }, app), app);                                 // storage dở dang (thiếu token) không che cấu hình app
  assert.deepEqual(pickHubSettings(undefined, null), {});                                                         // như hành vi cũ: chưa cấu hình = {}
  assert.deepEqual(pickHubSettings({ url: "https://x.example.com" }, null), { url: "https://x.example.com" });   // như cũ: trả nguyên storage dở dang
});

const loader = ({ stored, file, fileThrows = false, logs = [] }) => {
  const reads = { stored: 0, file: 0 };
  const cfg = createAppConfig({
    readStored: async () => { reads.stored++; return typeof stored === "function" ? stored() : stored; },
    readAppFile: async () => { reads.file++; if (fileThrows) throw new TypeError("Failed to fetch"); return file; },
    log: (l) => logs.push(l),
  });
  return { load: cfg.hubSettings, isQuiet: cfg.isQuiet, info: cfg.info, reads, logs };
};

test("KHÔNG có file (cài tay): y như cũ — storage nếu có, {} nếu chưa cấu hình", async () => {
  assert.deepEqual(await loader({ stored: undefined, fileThrows: true }).load(), {});
  assert.deepEqual(await loader({ stored: USER, fileThrows: true }).load(), USER);
  assert.deepEqual(await loader({ stored: undefined, file: null }).load(), {});                                  // fetch trả 404 → readAppFile trả null
});

test("CÓ file + storage rỗng (Brave của check đơn: bản chép mới mỗi lần): dùng cấu hình app cấp", async () => {
  const cfg = await loader({ stored: undefined, file: APP }).load();
  assert.deepEqual(cfg, { url: "https://api.example.com", token: "tok-app", source: "orders-app" });
  assert.equal(isHubConfigured(cfg), true);
});

test("CÓ file + storage người dùng tự nhập sẵn: storage thắng (không ghi đè cái người dùng đã nhập)", async () => {
  assert.equal(await loader({ stored: USER, file: APP }).load().then((c) => c.token), "tok-user");
});

test("file JSON hỏng / thiếu token: bỏ qua + log MỘT câu (không lộ nội dung), vẫn như cũ", async () => {
  const logs = [];
  const l = loader({ stored: undefined, file: '{"url":"https://api.example.com","token":"BI-MAT"', logs });   // thiếu ngoặc đóng
  assert.deepEqual(await l.load(), {});
  assert.deepEqual(await l.load(), {});
  assert.equal(logs.length, 1);
  assert.equal(logs.join("\n").includes("BI-MAT"), false);
  const l2 = loader({ stored: USER, file: "rác" });
  assert.deepEqual(await l2.load(), USER);
});

test("file chỉ đọc MỘT lần mỗi lần dậy; storage đọc tươi mỗi lần (người dùng vừa lưu ở Cài đặt thì lần sau thấy ngay)", async () => {
  let stored;
  const l = loader({ stored: () => stored, file: APP });
  assert.equal((await l.load()).token, "tok-app");
  stored = USER;
  assert.equal((await l.load()).token, "tok-user");
  stored = undefined;
  assert.equal((await l.load()).token, "tok-app");
  assert.equal(l.reads.file, 1);
  assert.equal(l.reads.stored, 3);
});

test("quyền host: chỉ cấu hình do app cấp mới bị kiểm mẫu quyền; câu báo nêu URL, không nêu token", () => {
  const app = parseAppConfig(APP).hub;
  assert.equal(appConfigPermissionPattern(app), "https://api.example.com/*");
  assert.equal(appConfigPermissionPattern(USER), null);                                                          // người dùng tự nhập đã tự xin quyền ở trang Cài đặt
  assert.equal(appConfigPermissionPattern({}), null);
  const msg = missingHostPermissionReason(app);
  assert.ok(msg.includes("https://api.example.com"));
  assert.equal(msg.includes("tok-app"), false);
});

test("nối dây: background.js đọc cấu hình Hub qua MỘT hàm (createAppConfig → hubSettings); đọc 'hubSettings' trực tiếp từ storage chỉ còn ở readStored của nó và ở trang Cài đặt (options.js)", () => {
  const bg = readSrc(path.join(ROOT, "background.js"));
  assert.match(bg, /import \{[^}]*createAppConfig[^}]*\} from "\.\/app-config\.js"/);
  assert.equal([...bg.matchAll(/const hubSettings = /g)].length, 1);
  assert.match(bg, /const appConfig = createAppConfig\(/);
  assert.match(bg, /const hubSettings = appConfig\.hubSettings;/);
  assert.equal([...bg.matchAll(/storage\.local\.get\(SETTINGS_KEY\)/g)].length, 1);                              // duy nhất: readStored
  assert.match(bg, /readAppFile: async \(\) => \{ const r = await fetch\(chrome\.runtime\.getURL\(APP_CONFIG_FILE\)\)/);
  // mọi nơi dùng cấu hình trong background đều gọi hubSettings() (không có bản đọc storage riêng nào khác)
  for (const f of ["popup.js", "content.js", "sync-core.js", "video-client.js", "video-run.js", "hub-client.js", "page-bridge.js"]) {
    assert.equal(/["']hubSettings["']|\bSETTINGS_KEY\b/.test(readSrc(path.join(ROOT, f)).replace(/\/\/[^\n]*|\/\*[\s\S]*?\*\//g, "")), false, `${f} đọc cấu hình Hub không qua background`);
  }
  // options.js là FORM nhập tay (đọc/ghi đúng thứ người dùng gõ) — được đọc storage trực tiếp
  assert.match(readSrc(path.join(ROOT, "options.js")), /const KEY = "hubSettings"/);
});

test("nối dây: HUB_TEST báo rõ khi URL do app cấp ngoài quyền host (không để fetch rớt thành lỗi mạng mơ hồ)", () => {
  const bg = readSrc(path.join(ROOT, "background.js"));
  const at = bg.indexOf('case "HUB_TEST"');
  assert.ok(at >= 0);
  const block = bg.slice(at, bg.indexOf('case "OPEN_OPTIONS"'));
  assert.match(block, /appConfigPermissionPattern\(cfg\)/);
  assert.match(block, /chrome\.permissions\.contains\(/);
  assert.match(block, /missingHostPermissionReason\(cfg\)/);
  assert.match(block, /return testHub\(cfg\)/);
});
