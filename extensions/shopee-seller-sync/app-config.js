// Cấu hình do APP CHECK ĐƠN cấp (Shopee Suite, module Đơn hàng) khi nó nạp extension này vào Brave của mình.
// Bản chép của extension trong Brave đó có thêm file `app-config.json`: { source, quietAuto, deleteCheck?, appDriveKey?, url?, token? } — người dùng khỏi nhập URL + token ở trang Cài đặt,
// và công tắc `quietAuto` bảo content script KHÔNG tự gọi gì lúc nạp trang (xem chế độ im lặng bên dưới). Cài tay trên Brave thường (không có file) thì mọi thứ y như trước.
//
// Thứ tự ưu tiên cấu hình Hub (chốt ở đây, một chỗ): cấu hình NGƯỜI DÙNG TỰ NHẬP (đủ url + token) THẮNG; không có thì dùng cấu hình app cấp; không có cả hai → như cũ (storage hoặc {}).
// Vì sao người dùng thắng: bản chép trong Brave của check đơn ở thư mục mới mỗi lần nên storage luôn rỗng — hai thứ tự cho cùng kết quả ở đó; chỉ khác khi người
// dùng CỐ Ý gõ cấu hình vào trang Cài đặt trong phiên này, và lúc ấy ý họ phải được tôn trọng (nút "Kiểm tra kết nối" thử đúng thứ họ vừa gõ).
//
// CHẾ ĐỘ IM LẶNG (`quietAuto: true`, app luôn bật): content script không tự gọi mạng khi nạp trang (không `checkDeleteLive` / shop_info / Hub). Content script KHÔNG đọc được file trong
// gói extension, nên nó hỏi background (tin SELLER_APP_MODE) và background trả lời bằng `isQuiet()` của file này — chỉ đọc file cục bộ, không gọi mạng. Mọi thao tác người dùng tự bấm vẫn chạy.
// Không có file / file hỏng ⇒ KHÔNG im lặng (hành vi cũ).
//
// Không đụng chrome.* — đọc storage / đọc file truyền vào (test Node). Token không bao giờ ra log và không bao giờ nằm trong kết quả `info()`.
import { isHubConfigured, normalizeHubUrl, hubPermissionPattern } from "./hub-client.js";

/** Tên file cấu hình do app ghi cạnh manifest.json — PHẢI khớp ProductManExtension.TenFileCauHinh phía C# (test C# kiểm khớp). */
export const APP_CONFIG_FILE = "app-config.json";

/** Giá trị trường `source` của cấu hình do app cấp (cũng đặt vào cấu hình Hub trả ra để biết nguồn). */
export const APP_CONFIG_SOURCE = "orders-app";

/** Khoá điều khiển cửa sổ xem (`appDriveKey` trong file cấu hình): 16–128 ký tự [0-9a-f], app sinh MỖI lần mở cửa sổ xem. Khác dạng → null (coi như không có). Dùng cho "Quản lý SP" (app-drive.js). */
export const APP_DRIVE_KEY_RE = /^[0-9a-f]{16,128}$/;

/**
 * Nội dung file → { hub, quietAuto, deleteCheck }: `hub` = { url, token, source } đã chuẩn hoá hoặc null (thiếu / URL không hợp lệ — app chưa nối Hub vẫn ghi file để bật im lặng);
 * `quietAuto` và `deleteCheck` chỉ true khi đúng `true` (chuỗi "true" / 1 không tính). JSON hỏng / không phải object → null (coi như không có file).
 */
export function parseAppConfig(text) {
  let raw;
  try { raw = JSON.parse(text); } catch (_) { return null; }
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) return null;
  const hub = isHubConfigured(raw) ? { url: normalizeHubUrl(raw.url), token: raw.token.trim(), source: APP_CONFIG_SOURCE } : null;
  const appDriveKey = typeof raw.appDriveKey === "string" && APP_DRIVE_KEY_RE.test(raw.appDriveKey) ? raw.appDriveKey : null;
  return { hub, quietAuto: raw.quietAuto === true, deleteCheck: raw.deleteCheck === true, ...(appDriveKey ? { appDriveKey } : {}), ...(raw.deleteDrafts === true ? { deleteDrafts: true } : {}), ...(raw.deleteLive === true ? { deleteLive: true } : {}) };   // khoá CHỈ có mặt khi hợp lệ (kết quả cũ không đổi hình dạng)
}

/** Chọn cấu hình Hub dùng: storage đủ url + token → nó; không thì phần `hub` của app cấp; không có cả hai → như trước (storage dở dang hoặc {}). */
export function pickHubSettings(stored, appHub) {
  if (isHubConfigured(stored)) return stored;
  if (appHub) return appHub;
  return stored || {};
}

/**
 * Đọc cấu hình ở MỘT chỗ (background dùng cho mọi nơi cần): `hubSettings()` = cấu hình Hub (như hàm cũ), `isQuiet()` = chế độ im lặng, `info()` = tóm tắt cho popup / trang Cài đặt (KHÔNG có token).
 * `readStored` → giá trị "hubSettings" trong storage; `readAppFile` → nội dung `app-config.json` (ném / trả null = không có file, bình thường khi cài tay). File chỉ đọc MỘT lần mỗi lần
 * service worker dậy (không đổi suốt đời bản chép); storage đọc tươi mỗi lần (người dùng có thể vừa lưu ở trang Cài đặt).
 */
export function createAppConfig({ readStored, readAppFile, log = () => {} }) {
  let appPromise = null;
  const loadApp = () => (appPromise ??= (async () => {
    let text;
    try { text = await readAppFile(); } catch (_) { return null; }
    if (text == null) return null;
    const cfg = parseAppConfig(text);
    if (!cfg) log(`${APP_CONFIG_FILE} hỏng — bỏ qua (không im lặng, dùng cấu hình tự nhập).`);
    return cfg;
  })());
  const hubSettings = async () => pickHubSettings(await readStored(), (await loadApp())?.hub ?? null);
  const isQuiet = async () => (await loadApp())?.quietAuto === true;
  /** Cờ riêng của cửa sổ xem (app chỉ ghi ở đó): được TỰ hỏi Hub "shop này có yêu cầu xoá đang chờ không" dù đang im lặng. Chỉ có nghĩa khi cùng im lặng. */
  const isDeleteCheck = async () => { const a = await loadApp(); return a?.quietAuto === true && a?.deleteCheck === true; };
  /** Khoá để app Suite điều khiển extension qua `window.postMessage` ("Quản lý SP"): CHỈ có khi cùng im lặng + deleteCheck (tức cửa sổ xem của app); mọi nơi khác → null. Không bao giờ ra `info()`. */
  const appDriveKey = async () => { const a = await loadApp(); return a?.quietAuto === true && a?.deleteCheck === true ? (a.appDriveKey ?? null) : null; };
  /** Cờ `deleteDrafts: true`: app CHỈ ghi cho cửa sổ xem mở RIÊNG cho một lượt "Xoá bản nháp" (app đã hỏi xác nhận). Chỉ có nghĩa khi cùng im lặng + deleteCheck + có khoá; thiếu một trong đó ⇒ false. Không có cờ ⇒ app-drive.js từ chối deleteDraftsStart. */
  const isDeleteDrafts = async () => { const a = await loadApp(); return a?.quietAuto === true && a?.deleteCheck === true && !!a?.appDriveKey && a?.deleteDrafts === true; };
  /** Cờ `deleteLive: true`: app CHỈ ghi cho cửa sổ xem mở RIÊNG cho lượt "Xoá SP đang bán theo yêu cầu" (tự xoá, yêu cầu đã có số xác nhận ở Product Man). CỜ RIÊNG, không dùng chung `deleteDrafts`. Cùng điều kiện: im lặng + deleteCheck + có khoá. Không có cờ ⇒ app-drive.js từ chối deleteLiveStart. */
  const isDeleteLive = async () => { const a = await loadApp(); return a?.quietAuto === true && a?.deleteCheck === true && !!a?.appDriveKey && a?.deleteLive === true; };
  const info = async () => {
    const cfg = await hubSettings();
    const quiet = await isQuiet();
    const source = cfg?.source === APP_CONFIG_SOURCE ? "app" : isHubConfigured(cfg) ? "user" : "none";
    const out = { source, url: source === "none" ? null : normalizeHubUrl(cfg.url), quiet };
    return { ...out, text: describeHubSource(out) };
  };
  return { hubSettings, isQuiet, isDeleteCheck, appDriveKey, isDeleteDrafts, isDeleteLive, info };
}

/** Chữ hiện ở popup / trang Cài đặt: cấu hình Hub do app cấp (để người dùng khỏi tưởng chưa cấu hình) + chế độ im lặng. Không có gì đáng nói → "" (ẩn). */
export function describeHubSource({ source, url, quiet }) {
  const lines = [];
  if (source === "app") lines.push(`Đang dùng cấu hình Hub do app check đơn cấp: ${url}`);
  if (quiet) lines.push("Chế độ im lặng (app check đơn bật): extension không tự gọi Shopee / Hub khi nạp trang — chỉ chạy khi bạn bấm.");
  return lines.join("\n");
}

/** Câu báo khi URL Hub do app cấp không nằm trong quyền host của manifest (extension sẽ không gọi được Hub đó). */
export function missingHostPermissionReason(cfg) {
  return `URL Hub do app cấp (${cfg?.url}) không nằm trong quyền truy cập của extension (manifest host_permissions) — không gọi được. ` +
    "Nhập tay URL + token ở Cài đặt của extension, hoặc thêm host vào manifest.";
}

/** Mẫu quyền host cần có cho cấu hình do app cấp, hoặc null nếu cấu hình không phải do app cấp (người dùng tự nhập đã tự xin quyền ở trang Cài đặt). */
export function appConfigPermissionPattern(cfg) {
  return cfg?.source === APP_CONFIG_SOURCE ? hubPermissionPattern(cfg.url) : null;
}
