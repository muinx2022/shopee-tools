// Trang Cài đặt Hub: URL + token, lưu chrome.storage.local "hubSettings" (như extension Harvest). URL Hub ngoài quyền sẵn có của manifest
// thì xin quyền host NGAY trong cú bấm "Lưu" (chrome.permissions.request cần cử chỉ người dùng). KHÔNG có token mặc định trong code.
import { normalizeHubUrl, hubPermissionPattern } from "./hub-client.js";

const KEY = "hubSettings";
const $ = (id) => document.getElementById(id);

const setStatus = (text, ok) => {
  const el = $("status");
  el.textContent = text;
  el.className = ok ? "ok" : "bad";
};

const load = async () => {
  const cfg = (await chrome.storage.local.get(KEY))[KEY] || {};
  $("url").value = cfg.url || "";
  $("token").value = cfg.token || "";
};

$("saveBtn").addEventListener("click", async () => {
  const url = normalizeHubUrl($("url").value);
  const token = $("token").value.trim();
  if (!url) { setStatus("URL Hub không hợp lệ (cần https://…, hoặc http://localhost).", false); return; }
  if (!token) { setStatus("Thiếu token.", false); return; }
  try {
    const granted = await chrome.permissions.request({ origins: [hubPermissionPattern(url)] });
    if (!granted) { setStatus(`Chưa được cấp quyền truy cập ${url} — extension không gửi được tới Hub này.`, false); return; }
  } catch (e) {
    setStatus(`Không xin được quyền truy cập ${url}: ${e?.message || e}`, false);
    return;
  }
  await chrome.storage.local.set({ [KEY]: { url, token } });
  $("url").value = url;
  setStatus("Đã lưu. Bấm \"Kiểm tra kết nối\" để thử token.", true);
});

$("testBtn").addEventListener("click", async () => {
  setStatus("Đang kiểm tra…", true);
  try {
    const r = await chrome.runtime.sendMessage({ type: "HUB_TEST" });
    if (r?.kind === "ok") setStatus("✓ Kết nối Hub được, token đúng.", true);
    else setStatus(`✗ ${r?.reason || "Không rõ lỗi"}`, false);
  } catch (e) {
    setStatus(`✗ ${e?.message || e}`, false);
  }
});

load().catch((e) => setStatus(`Không đọc được cài đặt: ${e?.message || e}`, false));
