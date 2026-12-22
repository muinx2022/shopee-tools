// "Tự động Product Man — Upload sản phẩm": vào trang Đăng Hàng Loạt của shop đang mở
// (https://banhang.shopee.vn/portal/product-mass/import/download), chuyển sang tab "Đăng lên",
// lần lượt chọn từng file .xlsx đã cấu hình (đánh số 1, 2, 3... tới hết).
//
// Quy tắc nhịp & đồng thời:
//  - Mỗi lần chọn 1 file, chờ 15–20 giây cho Shopee tải file lên.
//  - Shopee chỉ cho tối đa 5 file đang xử lý cùng lúc: khi đang có ≥ 5 file xử lý, chờ có file
//    chuyển trạng thái xong (Thành công / Thành công một phần / Thất bại) mới chọn file tiếp theo.
//  - Chỉ kết thúc shop khi ĐÃ chọn hết toàn bộ file của shop VÀ Shopee đã xử lý xong tất cả.
//
// Lệnh:
//   {action:"uploadProducts", token, files:[...]}  — chạy trên tab shop HIỆN TẠI (orderTabIdStrict)
//   {action:"uploadProductsStop", token}           — huỷ lượt đang chạy; KHÔNG trả lời gì
//
// Gói gửi về C# (dùng chung khuôn tiến độ / kết quả của Tự động Product Man):
//   {action:"pageData", kind:"sellerAppTienDo", token, data:{text, nhan?}}
//   {action:"pageData", kind:"sellerAppKetQua", token, data:{ok, viec:"uploadProducts", tomTat, loai?, canhBao?}}
// ⚠ KHÔNG BAO GIỜ gửi {action:"error"} — mọi kết cục thành ĐÚNG MỘT gói sellerAppKetQua (trừ khi bị huỷ).

import { send, orderTabIdStrict, LOI_MAT_TAB_SHOP } from "./core.js";
import { phanLoaiUrlTab } from "./flow-product-sync.js";
import { ensureDbg, dbgSend, dbgAttach, dbgDetach, dbgClick, trustedClick } from "./shared/dbg-input.js";

/** Trang Tải về Bản Mẫu (Đăng Hàng Loạt) của Seller Centre. */
export const URL_TAI_BAN_MAU = "https://banhang.shopee.vn/portal/product-mass/import/download";

/** Trang Đăng lên (Đăng Hàng Loạt) của Seller Centre. */
export const URL_DANG_HANG_LOAT = "https://banhang.shopee.vn/portal/product-mass/import/upload";

/** Số file tối đa Shopee cho phép đang xử lý cùng lúc trên 1 shop. */
export const MAX_DANG_XU_LY = 5;

/** Các HẠN (ms) gom một chỗ — test rút ngắn bằng `Object.assign(HAN_UPLOAD_SP, …)`. */
export const HAN_UPLOAD_SP = {
  choTrangTaiMs: 30_000,         // chờ trang Đăng Hàng Loạt + tab "Đăng lên" / ô Bản mẫu hiện ra
  choTabDangLenMs: 15_000,       // chờ input[type="file"] hiện ra sau khi bấm tab "Đăng lên"
  choDanhMucMs: 15_000,          // chờ danh sách danh mục cấp 1 hiện ra sau khi chọn "Bản mẫu nâng cao"
  choTaiBanMauMs: 90_000,        // hạn chờ Shopee sinh & tải xong file bản mẫu .xlsx
  choRetryClickTaiVeMs: 6_000,   // thử bấm lại nút Tải về bằng trustedClick nếu chưa thấy tải bắt đầu
  choSauChonMinMs: 15_000,       // mỗi lần chọn file chờ 15–20s cho Shopee upload
  choSauChonMaxMs: 20_000,
  nhipKiemBangMs: 5_000,         // nhịp đọc bảng trạng thái file
  nhipSongMs: 45_000,            // nhịp sống của gói tiến độ khi chữ không đổi
  choFileChooserMs: 3_000,       // chờ Page.fileChooserOpened sau khi click "Chọn tập tin"
  choXuatHienBangMs: 90_000,     // hạn tối đa chờ file vừa chọn xuất hiện trong bảng
  choXuLyMotFileMs: 20 * 60_000, // trần chờ Shopee xử lý 1 file (20 phút)
  choLamMoiBangMs: 90_000,       // bảng đứng yên quá lâu khi đang chờ xử lý → thử bấm làm mới / mở lại tab
  choNutUploadMoMs: 60_000,      // hạn chờ nút upload hết disabled nếu đang rảnh slot
  nhipHuyMs: 500,                // lát ngủ nhỏ để phản ứng Dừng nhanh
  nhipChoTrangMs: 500,
};

/** Lượt đang chạy theo token: { huy, tabId }. */
const luot = new Map();

const cat = (s, n = 400) => String(s ?? "").slice(0, n);

/** Chuẩn hoá chữ tiếng Việt (thường, bỏ dấu, gom khoảng trắng) để so khớp nhãn / trạng thái ổn định. */
export function chuanHoaChu(s) {
  return String(s ?? "")
    .normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "")
    .replace(/đ/g, "d")
    .replace(/Đ/g, "d")
    .toLowerCase()
    .replace(/\s+/g, " ")
    .trim();
}

/** Lấy tên file cuối cùng từ đường dẫn Windows / POSIX. */
export function tenFileTuDuongDan(filePath) {
  const s = String(filePath ?? "").trim();
  const idx = Math.max(s.lastIndexOf("\\"), s.lastIndexOf("/"));
  return idx >= 0 ? s.slice(idx + 1) : s;
}

/**
 * Phân loại trạng thái 1 dòng trong bảng file đã upload:
 * `"processing"` | `"partial"` | `"failed"` | `"success"` | `"unknown"`.
 * Kiểm tra `processing`, `partial`, `failed` TRƯỚC `success` vì "Thành công một phần" / "Không thành công" đều chứa "Thành công".
 */
export function phanLoaiTrangThaiUpload(statusText, hasSpinner = false) {
  const norm = chuanHoaChu(statusText);
  if (/dang xu ly|dang tai|dang nhap|dang cho|dang kiem tra|processing|uploading|pending|in progress|validating|queued/.test(norm)) {
    return "processing";
  }
  if (/thanh cong mot phan|thanh cong 1 phan|mot phan thanh cong|partially|partial/.test(norm)) {
    return "partial";
  }
  if (/khong thanh cong|that bai|bi loi|\bloi\b|failed|fail|error/.test(norm)) {
    return "failed";
  }
  if (/thanh cong|hoan tat|success|completed/.test(norm)) {
    return "success";
  }
  if (hasSpinner === true) return "processing";
  return "unknown";
}

/** Trạng thái đã kết thúc xử lý (nhả slot để upload file tiếp theo). */
export function laTrangThaiXong(status) {
  return status === "success" || status === "partial" || status === "failed";
}

/** Toast/cảnh báo của Shopee có phải báo đầy 5 file đang xử lý (tạm chờ, KHÔNG đánh lỗi file) không. */
export function laLoiDaySlot(text) {
  const norm = chuanHoaChu(text);
  return /(toi da|qua|vuot).*(5|nam).*(tap tin|file|xu ly)|(5|nam).*(tap tin|file).*(dang xu ly|cung luc)|too many.*(processing|uploading)|max.*5/.test(norm);
}

/** Nhãn tiếng Việt ngắn cho từng trạng thái kết thúc. */
export function nhanTrangThai(status) {
  switch (status) {
    case "success": return "Thành công";
    case "partial": return "Thành công 1 phần";
    case "failed": return "Thất bại";
    case "processing": return "Đang xử lý";
    default: return "Chờ cập nhật";
  }
}

/** Câu tóm tắt cuối shop từ danh sách kết quả từng file. */
export function tomTatUploadSp(tongFile, ketQua) {
  const tc = ketQua.filter((x) => x.status === "success").length;
  const mp = ketQua.filter((x) => x.status === "partial").length;
  const tb = ketQua.filter((x) => x.status === "failed");
  const phan = [];
  if (tc > 0) phan.push(`${tc} thành công`);
  if (mp > 0) phan.push(`${mp} thành công 1 phần`);
  if (tb.length > 0) phan.push(`${tb.length} thất bại`);
  const chiTiet = phan.length > 0 ? ` (${phan.join(", ")})` : "";
  if (tb.length === 0) {
    return cat(`Upload xong ${ketQua.length}/${tongFile} file${chiTiet}.`);
  }
  const loiDau = tb.slice(0, 3).map((x) => `${x.baseName}${x.reason ? ": " + x.reason : ""}`).join("; ");
  const them = tb.length > 3 ? `; … (+${tb.length - 3})` : "";
  return cat(`Upload ${ketQua.length}/${tongFile} file${chiTiet} — lỗi: ${loiDau}${them}.`);
}

/**
 * Tìm dòng MỚI nhất trong bảng ứng với `item` vừa upload (so với số dòng & chữ ký dòng đầu tiên trước khi upload).
 * Trả `{ row, index } | null`.
 */
export function khopDongMoiChoFile(rows, item, usedIndices = new Set()) {
  const target = item.baseName.toLowerCase();
  const matching = [];
  for (let i = 0; i < rows.length; i++) {
    if (usedIndices.has(i)) continue;
    const fn = String(rows[i].fileName || "").trim().toLowerCase();
    if (!fn) continue;
    if (fn === target || fn.includes(target)) {
      matching.push({ row: rows[i], index: i });
    }
  }
  if (matching.length === 0) return null;
  // Nếu số dòng trùng tên tăng lên so với trước khi upload, HOẶC dòng đầu tiên (mới nhất) đã đổi chữ ký (vd bảng phân trang đẩy dòng cũ đi)
  // thì dòng trên cùng chính là file ta vừa đẩy lên.
  if (matching.length > item.prevCount) return matching[0];
  if (item.prevTopSig != null && matching[0].row.sig !== item.prevTopSig) return matching[0];
  // Khi đã từng thấy dòng này trong bảng ở nhịp trước, giữ khớp theo dòng đầu tiên khớp chữ ký đã nhận diện.
  if (item.seenInTable) {
    const bySig = item.matchedSig ? matching.find((m) => m.row.sig === item.matchedSig) : null;
    return bySig || matching[0];
  }
  return null;
}

/** Đếm số dòng trùng tên file + chữ ký dòng trên cùng (trước khi upload file đó). */
export function chupMocFileTrongBang(rows, baseName) {
  const target = String(baseName || "").toLowerCase();
  const matching = rows.filter((r) => {
    const fn = String(r.fileName || "").trim().toLowerCase();
    return fn && (fn === target || fn.includes(target));
  });
  return {
    prevCount: matching.length,
    prevTopSig: matching.length > 0 ? matching[0].sig : null,
  };
}

// ═════════════ HÀM CHẠY TRONG TRANG (tự chứa — serialize qua executeScript) ═════════════

/** Chọn radio "Bản mẫu nâng cao" (`value="comprehension"`) trong `#left-box`; trả trạng thái + toạ độ để fallback trustedClick. */
export function pageChonBanMauNangCao() {
  const norm = (s) => String(s || "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/đ/g, "d").replace(/Đ/g, "d").toLowerCase().replace(/\s+/g, " ").trim();
  const root = document.querySelector("#left-box") || document;
  let input = root.querySelector("input.eds-radio__input[value='comprehension']")
    || document.querySelector("input[type='radio'][value='comprehension']");
  let label = input ? input.closest("label.eds-radio, label") : null;
  if (!label) {
    const labels = Array.from(root.querySelectorAll("label.eds-radio, label"));
    label = labels.find((el) => /ban mau nang cao|advanced template/.test(norm(el.textContent))) || null;
    if (label && !input) input = label.querySelector("input[type='radio']");
  }
  const target = label || input;
  if (!target) return { found: false, checked: false, clicked: false, rect: null };
  const isChecked = () => Boolean((input && input.checked) || (label && label.classList && label.classList.contains("checked")));
  let clicked = false;
  if (!isChecked()) {
    try { target.scrollIntoView({ block: "center", inline: "center" }); } catch (_) {}
    try { target.click(); clicked = true; } catch (_) {}
    if (!isChecked() && input && input !== target) {
      try { input.click(); clicked = true; } catch (_) {}
    }
  }
  const r = target.getBoundingClientRect ? target.getBoundingClientRect() : null;
  return {
    found: true,
    checked: isChecked(),
    clicked,
    rect: r && r.width > 0 && r.height > 0 ? { left: r.left, top: r.top, width: r.width, height: r.height } : null,
  };
}

/** Chọn danh mục cấp 1 khớp `categoryName` trong `.category-scroll ul li.category-item`. */
export function pageChonDanhMucCap1(categoryName) {
  const norm = (s) => String(s || "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/đ/g, "d").replace(/Đ/g, "d").toLowerCase().replace(/\s+/g, " ").trim();
  const targetNorm = norm(categoryName);
  const items = Array.from(document.querySelectorAll(".category-scroll ul li.category-item, .category-scroll li.category-item, .category-scroll li"));
  if (items.length === 0) return { listReady: false, found: false, selected: false, prohibited: false, count: 0, rect: null };

  const samples = [];
  let matchEl = null;
  let matchName = "";
  let prohibited = false;

  for (const li of items) {
    const p = li.querySelector("p.text-overflow") || li.querySelector("p");
    const rawName = (p ? p.textContent : li.textContent || "").replace(/\s+/g, " ").trim();
    if (samples.length < 8 && rawName) samples.push(rawName);
    const n = norm(rawName);
    if (!n) continue;
    if (n === targetNorm) {
      matchEl = li;
      matchName = rawName;
      prohibited = Boolean(li.querySelector(".prohibited-tag, .invalid")) || /khong ho tro/.test(norm(li.textContent));
      break;
    }
  }

  if (!matchEl) {
    return { listReady: true, found: false, selected: false, prohibited: false, count: items.length, samples, rect: null };
  }
  if (prohibited) {
    return { listReady: true, found: true, selected: false, prohibited: true, matchedText: matchName, count: items.length, rect: null };
  }

  const isSelected = () => Boolean(matchEl.classList && matchEl.classList.contains("selected"));
  let clicked = false;
  if (!isSelected()) {
    try { matchEl.scrollIntoView({ block: "center", inline: "center" }); } catch (_) {}
    try { matchEl.click(); clicked = true; } catch (_) {}
    const p = matchEl.querySelector("p");
    if (!isSelected() && p) {
      try { p.click(); clicked = true; } catch (_) {}
    }
  }
  const r = matchEl.getBoundingClientRect ? matchEl.getBoundingClientRect() : null;
  return {
    listReady: true,
    found: true,
    selected: isSelected(),
    prohibited: false,
    clicked,
    matchedText: matchName,
    count: items.length,
    rect: r && r.width > 0 && r.height > 0 ? { left: r.left, top: r.top, width: r.width, height: r.height } : null,
  };
}

/** Gắn mốc nhận diện vào `window` trước khi reload để chắc chắn không đọc nhầm DOM cũ trước lúc trang unload. */
export function pageDatMocTruocReload(marker) {
  window.__pmReloadMarker = marker;
  return true;
}

/**
 * Gắn vào trang (world MAIN) TRƯỚC khi bấm Tải về.
 * Shopee tạo `<a download href="blob:...">` rồi click — Brave hiện hộp Save As vì extension không gắn được
 * target browser để gọi `Browser.setDownloadBehavior`. Bắt chính cú click đó, đọc blob, không gọi click gốc.
 */
export function pageGanBatTaiXlsx() {
  window.__pmXlsx = null;
  window.__pmXlsxDang = false;
  if (window.__pmBatXlsx) return { installed: true };
  window.__pmGiuBlob = new Set();
  const gocPicker = typeof window.showSaveFilePicker === "function" ? window.showSaveFilePicker.bind(window) : null;
  const laMau = (opts) => {
    const name = String((opts && opts.suggestedName) || "");
    if (/\.xlsx$/i.test(name)) return true;
    const types = (opts && opts.types) || [];
    return types.some((t) => {
      const accept = (t && t.accept) || {};
      return Object.keys(accept).some((k) => /sheet|excel|spreadsheet/i.test(k)
        || (Array.isArray(accept[k]) && accept[k].some((e) => String(e).toLowerCase() === ".xlsx")));
    });
  };
  const thayPicker = function (opts) {
    if (!laMau(opts)) return gocPicker ? gocPicker(opts) : Promise.reject(new DOMException("aborted", "AbortError"));
    const name = String((opts && opts.suggestedName) || "template.xlsx");
    const pieces = [];
    let pos = 0;
    const nhan = async (data) => {
      let chunk = data;
      let at = pos;
      if (data && typeof data === "object" && typeof data.type === "string" && data.type === "write") {
        chunk = data.data;
        at = data.position != null ? data.position : pos;
      }
      const buf = chunk instanceof ArrayBuffer ? chunk
        : (ArrayBuffer.isView(chunk) ? chunk.buffer.slice(chunk.byteOffset, chunk.byteOffset + chunk.byteLength)
          : (typeof Blob !== "undefined" && chunk instanceof Blob ? await chunk.arrayBuffer() : new ArrayBuffer(0)));
      pieces.push({ at, buf });
      pos = at + buf.byteLength;
    };
    const writable = {
      write: (data) => nhan(data),
      seek: (p) => { pos = p || 0; return Promise.resolve(); },
      truncate: () => Promise.resolve(),
      close: async () => {
        let n = 0;
        for (const p of pieces) n = Math.max(n, p.at + p.buf.byteLength);
        const out = new Uint8Array(n);
        for (const p of pieces) out.set(new Uint8Array(p.buf), p.at);
        const u8 = out;
        let s = "";
        for (let i = 0; i < u8.length; i += 0x6000) {
          const slice = u8.subarray(i, i + 0x6000);
          const arr = new Array(slice.length);
          for (let j = 0; j < slice.length; j++) arr[j] = slice[j];
          s += String.fromCharCode.apply(null, arr);
        }
        window.__pmXlsx = { name, b64: btoa(s) };
      },
      abort: () => Promise.resolve(),
    };
    return Promise.resolve({
      kind: "file",
      name,
      createWritable: () => Promise.resolve(writable),
    });
  };
  try { window.showSaveFilePicker = thayPicker; } catch (_) {}
  try { Window.prototype.showSaveFilePicker = thayPicker; } catch (_) {}
  const gocRevoke = URL.revokeObjectURL.bind(URL);
  URL.revokeObjectURL = function (u) {
    if (window.__pmGiuBlob && window.__pmGiuBlob.has(String(u || ""))) return;
    return gocRevoke(u);
  };
  const raB64 = (buf) => {
    const u8 = new Uint8Array(buf);
    let s = "";
    const buoc = 0x8000;
    for (let i = 0; i < u8.length; i += buoc) {
      s += String.fromCharCode.apply(null, u8.subarray(i, i + buoc));
    }
    return btoa(s);
  };
  const laXlsx = (a) => {
    if (!a || String(a.tagName || "").toUpperCase() !== "A") return false;
    const name = String(a.getAttribute("download") || "");
    const href = String(a.href || "");
    return /\.xlsx(\?|$)/i.test(name) || /\.xlsx(\?|$)/i.test(href);
  };
  const bat = (a) => {
    const href = String(a.href || "");
    const name = String(a.getAttribute("download") || "template.xlsx").trim() || "template.xlsx";
    if (!href || window.__pmXlsxDang) return;
    window.__pmXlsxDang = true;
    if (href.startsWith("blob:")) window.__pmGiuBlob.add(href);
    fetch(href).then((r) => r.arrayBuffer()).then((buf) => {
      window.__pmXlsx = { name, b64: raB64(buf) };
    }).catch((e) => {
      window.__pmXlsx = { error: String((e && e.message) || e) };
    }).finally(() => {
      window.__pmXlsxDang = false;
      if (href.startsWith("blob:")) {
        window.__pmGiuBlob.delete(href);
        try { gocRevoke(href); } catch (_) {}
      }
    });
  };
  const gocClick = HTMLAnchorElement.prototype.click;
  HTMLAnchorElement.prototype.click = function () {
    if (laXlsx(this)) { bat(this); return; }
    return gocClick.apply(this, arguments);
  };
  const gocDispatch = EventTarget.prototype.dispatchEvent;
  EventTarget.prototype.dispatchEvent = function (ev) {
    if (laXlsx(this) && ev && ev.type === "click") {
      try { ev.preventDefault(); } catch (_) {}
      bat(this);
      return true;
    }
    return gocDispatch.apply(this, arguments);
  };
  window.__pmBatXlsx = true;
  return { installed: true };
}

/** Đọc file .xlsx đã bắt trong trang. `null` = chưa có. */
export function pageLayXlsxDaBat() {
  const x = window.__pmXlsx;
  if (!x) return null;
  if (x.b64 || x.error) window.__pmXlsx = null;
  return { name: x.name || "", b64: x.b64 || "", error: x.error || "" };
}

/** Đọc / bấm nút "Tải về" trong `#left-box button.download-btn`. `doClick = false` chỉ đọc trạng thái. */
export function pageBamTaiVeBanMau(doClick = true) {
  const norm = (s) => String(s || "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/đ/g, "d").replace(/Đ/g, "d").toLowerCase().replace(/\s+/g, " ").trim();
  const root = document.querySelector("#left-box") || document;
  let btn = root.querySelector("button.download-btn") || document.querySelector("button.download-btn");
  if (!btn) {
    const btns = Array.from(root.querySelectorAll("button"));
    btn = btns.find((b) => /^tai ve$|download/.test(norm(b.textContent))) || null;
  }
  const toastNodes = Array.from(document.querySelectorAll(".eds-message--error, .eds-alert--error, .eds-toast--error, [class*='message--error'], [class*='alert-error']"));
  const errorToast = toastNodes.map((el) => (el.textContent || "").replace(/\s+/g, " ").trim()).filter(Boolean).join(" | ") || null;

  if (!btn) return { found: false, disabled: false, loading: false, clicked: false, rect: null, errorToast };
  const loading = Boolean(btn.classList && (btn.classList.contains("eds-button--loading") || btn.querySelector(".eds-loading, [class*='loading'], [class*='spinner']")));
  const disabled = Boolean(btn.disabled || (btn.classList && btn.classList.contains("eds-button--disabled")) || btn.getAttribute("aria-disabled") === "true" || loading);
  let clicked = false;
  if (doClick && !disabled) {
    try { btn.scrollIntoView({ block: "center", inline: "center" }); } catch (_) {}
    try { btn.click(); clicked = true; } catch (_) {}
  }
  const r = btn.getBoundingClientRect ? btn.getBoundingClientRect() : null;
  return {
    found: true,
    disabled,
    loading,
    clicked,
    rect: r && r.width > 0 && r.height > 0 ? { left: r.left, top: r.top, width: r.width, height: r.height } : null,
    errorToast,
  };
}

/** Bấm tab "Đăng lên" trong `.eds-tabs` nếu chưa active; trả trạng thái + toạ độ nút (để fallback trustedClick). */
export function pageBamTabDangLen() {
  const norm = (s) => String(s || "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/đ/g, "d").replace(/Đ/g, "d").toLowerCase().replace(/\s+/g, " ").trim();
  const tabs = Array.from(document.querySelectorAll(".eds-tabs__nav-tab, [role='tab']"));
  const target = tabs.find((el) => {
    const t = norm(el.textContent);
    return t === "dang len" || t === "upload" || t === "tai len";
  });
  if (!target) return { found: false, active: false, clicked: false, rect: null };
  const active = target.classList.contains("active") || target.getAttribute("aria-selected") === "true";
  let clicked = false;
  if (!active) {
    try { target.scrollIntoView({ block: "center", inline: "center" }); } catch (_) {}
    try { target.click(); clicked = true; } catch (_) {}
  }
  const r = target.getBoundingClientRect ? target.getBoundingClientRect() : null;
  return {
    found: true,
    active: active || target.classList.contains("active"),
    clicked,
    rect: r ? { left: r.left, top: r.top, width: r.width, height: r.height } : null,
  };
}

/** Chuẩn bị trước khi chọn file: xoá value cũ trên input, đọc trạng thái disabled + toạ độ nút "Chọn tập tin". */
export function pageChuanBiChonFile() {
  const norm = (s) => String(s || "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/đ/g, "d").replace(/Đ/g, "d").toLowerCase().replace(/\s+/g, " ").trim();
  const input = document.querySelector("input.eds-upload__input[type='file']")
    || document.querySelector(".eds-file-uploader input[type='file']")
    || document.querySelector("input[type='file']");
  if (!input) return { hasInput: false, disabled: false, btnRect: null };
  try { if (input.value) input.value = ""; } catch (_) {}

  const root = input.closest(".eds-upload, .eds-file-uploader") || document;
  const buttons = Array.from(root.querySelectorAll("button"));
  const btn = buttons.find((b) => /chon tap tin|select file|chon file/.test(norm(b.textContent))) || buttons[0] || null;
  const disabled = Boolean(
    input.disabled
    || (btn && (btn.disabled || btn.classList.contains("eds-button--disabled") || btn.getAttribute("aria-disabled") === "true"))
    || root.classList?.contains("eds-upload--disabled"),
  );
  let btnRect = null;
  if (btn && !disabled) {
    try { btn.scrollIntoView({ block: "center", inline: "center" }); } catch (_) {}
    const r = btn.getBoundingClientRect ? btn.getBoundingClientRect() : null;
    if (r && r.width > 0 && r.height > 0) btnRect = { left: r.left, top: r.top, width: r.width, height: r.height };
  }
  return { hasInput: true, disabled, btnRect };
}

/** Đọc trạng thái trang "Đăng lên": có input không, nút upload có bị khoá không, lỗi toast, và danh sách dòng bảng file đã tải. */
export function pageDocBangUpload() {
  const norm = (s) => String(s || "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/đ/g, "d").replace(/Đ/g, "d").toLowerCase().replace(/\s+/g, " ").trim();
  const tabs = Array.from(document.querySelectorAll(".eds-tabs__nav-tab, [role='tab']"));
  const uploadTab = tabs.find((el) => {
    const t = norm(el.textContent);
    return t === "dang len" || t === "upload" || t === "tai len";
  });
  const uploadTabActive = Boolean(uploadTab && (uploadTab.classList.contains("active") || uploadTab.getAttribute("aria-selected") === "true"));

  const input = document.querySelector("input.eds-upload__input[type='file']")
    || document.querySelector(".eds-file-uploader input[type='file']")
    || document.querySelector("input[type='file']");
  const uploadRoot = input ? (input.closest(".eds-upload, .eds-file-uploader") || input.parentElement) : null;
  const uploadBtn = uploadRoot ? uploadRoot.querySelector("button") : null;
  const uploadDisabled = Boolean(
    (input && input.disabled)
    || (uploadBtn && (uploadBtn.disabled || uploadBtn.classList.contains("eds-button--disabled") || uploadBtn.getAttribute("aria-disabled") === "true"))
    || (uploadRoot && uploadRoot.classList && uploadRoot.classList.contains("eds-upload--disabled")),
  );
  const uploadingInDragger = Boolean(
    uploadRoot && uploadRoot.querySelector(".eds-progress, [role='progressbar'], [class*='uploading'], [class*='loading']"),
  );

  // Đọc thông báo lỗi nổi (toast / alert) nếu có
  const toastNodes = Array.from(document.querySelectorAll(".eds-message--error, .eds-alert--error, .eds-toast--error, [class*='message--error'], [class*='alert-error']"));
  const errorToast = toastNodes
    .map((el) => (el.textContent || "").replace(/\s+/g, " ").trim())
    .filter(Boolean)
    .join(" | ") || null;

  // Thu thập các dòng bảng chứa file .xlsx (từ trên xuống dưới = mới nhất trước).
  // Giữ phần tử TRONG CÙNG của tập khớp để wrapper bọc nhiều dòng (vd .table-row-wrapper) không nuốt các dòng thật bên trong.
  const rawRows = Array.from(document.querySelectorAll(
    ".eds-table__body tr, .eds-table tbody tr, table tbody tr, .eds-table__row, [class*='table-row'], [class*='table__row'], [role='row']",
  ));
  const seenEl = new Set();
  const withXlsx = [];
  for (const el of rawRows) {
    if (seenEl.has(el)) continue;
    const txt = (el.textContent || "").trim();
    if (!/\.xlsx\b/i.test(txt)) continue;
    seenEl.add(el);
    withXlsx.push(el);
  }
  const rowEls = withXlsx.filter((el) => !withXlsx.some((other) => other !== el && el.contains(other)));

  // Dự phòng khi Shopee không dùng class table chuẩn: tìm phần tử chứa ".xlsx" rồi leo lên thẻ dòng
  if (rowEls.length === 0) {
    const all = Array.from(document.querySelectorAll("div, li, tr"));
    for (const el of all) {
      if (el.children && el.children.length > 0) continue;
      const t = (el.textContent || "").trim();
      if (!/\.xlsx\b/i.test(t)) continue;
      let cur = el.parentElement;
      for (let d = 0; d < 5 && cur; d++) {
        const ct = (cur.textContent || "").trim();
        if (ct.length > t.length + 4 && ct.length < 600) {
          if (!seenEl.has(cur)) { seenEl.add(cur); rowEls.push(cur); }
          break;
        }
        cur = cur.parentElement;
      }
    }
  }

  const rows = [];
  for (let i = 0; i < rowEls.length; i++) {
    const row = rowEls[i];
    const cells = Array.from(row.querySelectorAll(":scope > td, :scope > [role='cell'], :scope > [class*='cell'], :scope > [class*='col'], :scope > div"))
      .map((c) => (c.textContent || "").replace(/\s+/g, " ").trim())
      .filter(Boolean);
    let fileName = "";
    const otherCells = [];
    for (const c of cells) {
      if (!fileName && /\.xlsx\b/i.test(c)) {
        const m = c.match(/([^\r\n/\\]+\.xlsx)\b/i);
        fileName = m ? m[1].trim() : c;
      } else {
        otherCells.push(c);
      }
    }
    if (!fileName) {
      const full = (row.textContent || "").replace(/\s+/g, " ").trim();
      const m = full.match(/([^\s/\\]+\.xlsx)\b/i);
      fileName = m ? m[1].trim() : "";
      if (fileName) otherCells.push(full.replace(fileName, " ").trim());
    }
    if (!fileName) continue;
    const dateText = cells.length > 0 && cells[0] !== fileName ? cells[0] : "";
    // Bỏ hẳn tên file khỏi statusText để tên shop (vd "shop-thanh-cong") không bao giờ đánh lừa trạng thái.
    const statusText = otherCells.join(" | ").split(fileName).join(" ").replace(/\s+/g, " ").trim();
    const hasSpinner = Boolean(row.querySelector(".eds-loading, .eds-progress, [role='progressbar'], [class*='loading'], [class*='spinner']"));
    rows.push({
      index: i,
      dateText,
      fileName,
      statusText,
      hasSpinner,
      sig: `${dateText}|${fileName}`,
    });
  }

  return {
    hasInput: Boolean(input),
    uploadTabActive,
    uploadDisabled,
    uploadingInDragger,
    errorToast,
    reloadMarker: (typeof window !== "undefined" && window.__pmReloadMarker) ? String(window.__pmReloadMarker) : null,
    rows,
  };
}

// ═════════════ ĐIỀU PHỐI TRONG SERVICE WORKER ═════════════

async function nguCoHuy(ms, run) {
  const han = Date.now() + Math.max(0, ms);
  while (!run.huy && Date.now() < han) {
    const con = han - Date.now();
    await new Promise((r) => setTimeout(r, Math.min(HAN_UPLOAD_SP.nhipHuyMs, Math.max(1, con))));
  }
}

async function kiemTab(tabId) {
  let tab = null;
  try { tab = await chrome.tabs.get(tabId); } catch (_) { /* tab không còn */ }
  if (!tab) return { loai: "other", tomTat: LOI_MAT_TAB_SHOP };
  const url = tab.url || tab.pendingUrl || "";
  if (!url) return null;
  const l = phanLoaiUrlTab(url);
  if (l === null) return null;
  if (l === "captcha") return { loai: "captcha", tomTat: "Shopee hiện trang xác minh/captcha trong tab shop." };
  if (l === "dang-nhap" || l === "ngoai-seller") {
    return { loai: "login", tomTat: "Tab shop bị đưa ra trang đăng nhập / ngoài Seller Centre (" + cat(String(url).split("?")[0], 120) + ")." };
  }
  return { loai: "other", tomTat: LOI_MAT_TAB_SHOP };
}

async function execTrang(tabId, func, args = []) {
  try {
    const res = await chrome.scripting.executeScript({ target: { tabId }, world: "ISOLATED", func, args });
    return res && res[0] ? res[0].result : null;
  } catch (_) {
    return null;
  }
}

/** Hàm chạy trong world MAIN (cùng realm với JS của Shopee) — hook bắt tải file phải ở đây. */
async function execMain(tabId, func, args = []) {
  try {
    const res = await chrome.scripting.executeScript({ target: { tabId }, world: "MAIN", func, args });
    return res && res[0] ? res[0].result : null;
  } catch (_) {
    return null;
  }
}

/**
 * Chọn file thật từ ổ đĩa vào `<input type="file">` của tab shop bằng `chrome.debugger`:
 *  1) Ưu tiên bật `Page.setInterceptFileChooserDialog` → bấm nút "Chọn tập tin" (trusted click) → nhận `Page.fileChooserOpened` → `DOM.setFileInputFiles`.
 *  2) Dự phòng trực tiếp `Runtime.evaluate` / `DOM.querySelector` → `DOM.setFileInputFiles` (không bao giờ mở hộp thoại Windows).
 */
async function chonFileQuaDebugger(tabId, filePath, prep, run) {
  const target = { tabId };
  await ensureDbg(tabId);
  try { await dbgSend(target, "DOM.enable"); } catch (_) {}
  try { await dbgSend(target, "Page.enable"); } catch (_) {}

  // Đường 1: chặn file chooser + click "Chọn tập tin" (chỉ click khi setInterceptFileChooserDialog thành công)
  if (prep && prep.btnRect && chrome.debugger && chrome.debugger.onEvent && typeof chrome.debugger.onEvent.addListener === "function") {
    let interceptOk = false;
    try {
      await dbgSend(target, "Page.setInterceptFileChooserDialog", { enabled: true });
      interceptOk = true;
    } catch (_) {
      interceptOk = false;
    }
    if (interceptOk) {
      let onEvent = null;
      let timer = null;
      let daNhanEv = null;
      let giaiQuyet = null;
      try {
        onEvent = (source, method, params) => {
          if (source && source.tabId === tabId && method === "Page.fileChooserOpened") {
            daNhanEv = params || {};
            if (giaiQuyet) giaiQuyet(daNhanEv);
          }
        };
        chrome.debugger.onEvent.addListener(onEvent);
        const cx = prep.btnRect.left + prep.btnRect.width / 2;
        const cy = prep.btnRect.top + prep.btnRect.height / 2;
        await dbgClick(target, cx, cy);
        const ev = daNhanEv || await new Promise((resolve) => {
          giaiQuyet = resolve;
          timer = setTimeout(() => resolve(null), HAN_UPLOAD_SP.choFileChooserMs);
        });
        if (run.huy) return { ok: false, cancelled: true };
        if (ev && typeof ev.backendNodeId === "number") {
          await dbgSend(target, "DOM.setFileInputFiles", { backendNodeId: ev.backendNodeId, files: [filePath] });
          return { ok: true, method: "fileChooser" };
        }
      } finally {
        giaiQuyet = null;
        if (timer) clearTimeout(timer);
        if (onEvent) { try { chrome.debugger.onEvent.removeListener(onEvent); } catch (_) {} }
        try { await dbgSend(target, "Page.setInterceptFileChooserDialog", { enabled: false }); } catch (_) {}
      }
    }
  }

  if (run.huy) return { ok: false, cancelled: true };

  // Đường 2: gán thẳng file vào <input type="file"> qua CDP DOM.setFileInputFiles
  const evalRes = await dbgSend(target, "Runtime.evaluate", {
    expression: `(function(){ return document.querySelector("input.eds-upload__input[type='file']") || document.querySelector(".eds-file-uploader input[type='file']") || document.querySelector("input[type='file']"); })()`,
    returnByValue: false,
  });
  const objectId = evalRes && evalRes.result && evalRes.result.objectId;
  if (objectId) {
    try {
      await dbgSend(target, "DOM.setFileInputFiles", { objectId, files: [filePath] });
      return { ok: true, method: "objectId" };
    } finally {
      try { await dbgSend(target, "Runtime.releaseObject", { objectId }); } catch (_) {}
    }
  }

  const doc = await dbgSend(target, "DOM.getDocument", { depth: -1, pierce: true });
  const rootId = doc && doc.root && doc.root.nodeId;
  if (rootId) {
    const q = await dbgSend(target, "DOM.querySelector", {
      nodeId: rootId,
      selector: "input.eds-upload__input[type='file'], .eds-file-uploader input[type='file'], input[type='file']",
    });
    if (q && q.nodeId) {
      await dbgSend(target, "DOM.setFileInputFiles", { nodeId: q.nodeId, files: [filePath] });
      return { ok: true, method: "nodeId" };
    }
  }
  throw new Error("không tìm thấy ô input[type='file'] trên tab Đăng lên");
}

/** Mở URL Đăng lên (/portal/product-mass/import/upload) và đảm bảo tab "Đăng lên" + input[type="file"] đã sẵn sàng. Trả null (ok) hoặc { loai, tomTat }. */
async function vaoTabDangLen(tabId, run, baoTienDo, { laLamMoi = false, mocTruocReload = null } = {}) {
  const loiTruoc = await kiemTab(tabId);
  if (loiTruoc) return loiTruoc;
  let moc = mocTruocReload;
  let canChacChanTaiLai = false;
  let daThayLoading = false;
  let batDauLamMoi = 0;
  const choToiThieuKhiKhongMocMs = Math.min(1_500, Math.max(80, Math.floor(HAN_UPLOAD_SP.choTrangTaiMs / 4)));
  if (laLamMoi) {
    if (!moc) moc = "rl-" + Date.now() + "-" + Math.random().toString(36).slice(2, 7);
    const daDatMoc = (await execTrang(tabId, pageDatMocTruocReload, [moc])) === true;
    if (!daDatMoc) {
      moc = null;
      canChacChanTaiLai = true;
    }
    if (run.huy) return null;
    baoTienDo("Đang làm mới trang Đăng lên (Đăng Hàng Loạt)…");
    const tabTruoc = await chrome.tabs.get(tabId).catch(() => null);
    const urlTruoc = (tabTruoc && (tabTruoc.url || tabTruoc.pendingUrl)) || "";
    if (urlTruoc.startsWith(URL_DANG_HANG_LOAT)) {
      try {
        await chrome.tabs.reload(tabId);
      } catch (_) {
        await chrome.tabs.update(tabId, { url: URL_DANG_HANG_LOAT });
      }
    } else {
      await chrome.tabs.update(tabId, { url: URL_DANG_HANG_LOAT });
    }
    if (canChacChanTaiLai) batDauLamMoi = Date.now();
  } else {
    baoTienDo("Đang mở trang Đăng lên (Đăng Hàng Loạt)…");
    await chrome.tabs.update(tabId, { url: URL_DANG_HANG_LOAT });
  }

  // 1. Chờ input[type="file"] (nếu đã vào thẳng /import/upload) HOẶC tab "Đăng lên" xuất hiện
  const hanTrang = Date.now() + HAN_UPLOAD_SP.choTrangTaiMs;
  let bam = null;
  while (!run.huy) {
    const loi = await kiemTab(tabId);
    if (loi) return loi;
    const tabHienTai = await chrome.tabs.get(tabId).catch(() => null);
    if (tabHienTai && tabHienTai.status === "loading") {
      daThayLoading = true;
      if (Date.now() >= hanTrang) {
        return { loai: "other", tomTat: "Không thấy tab \"Đăng lên\" trên trang Đăng Hàng Loạt sau " + Math.round(HAN_UPLOAD_SP.choTrangTaiMs / 1000) + " giây." };
      }
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
      continue;
    }
    const snap = await execTrang(tabId, pageDocBangUpload);
    if (!snap) {
      daThayLoading = true;
      if (canChacChanTaiLai) {
        if (Date.now() >= hanTrang) {
          return { loai: "other", tomTat: "Trang Đăng Hàng Loạt không hoàn tất làm mới sau " + Math.round(HAN_UPLOAD_SP.choTrangTaiMs / 1000) + " giây." };
        }
        await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
        continue;
      }
    }
    if (moc && snap && snap.reloadMarker === moc) {
      if (Date.now() >= hanTrang) {
        return { loai: "other", tomTat: "Trang Đăng Hàng Loạt không hoàn tất làm mới sau " + Math.round(HAN_UPLOAD_SP.choTrangTaiMs / 1000) + " giây." };
      }
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
      continue;
    }
    if (canChacChanTaiLai && !daThayLoading && (Date.now() - batDauLamMoi) < choToiThieuKhiKhongMocMs) {
      if (Date.now() >= hanTrang) {
        return { loai: "other", tomTat: "Trang Đăng Hàng Loạt không hoàn tất làm mới sau " + Math.round(HAN_UPLOAD_SP.choTrangTaiMs / 1000) + " giây." };
      }
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
      continue;
    }
    if (snap && snap.hasInput && snap.uploadTabActive) return null;
    bam = await execTrang(tabId, pageBamTabDangLen);
    if (bam && bam.found) break;
    if (Date.now() >= hanTrang) {
      return { loai: "other", tomTat: "Không thấy tab \"Đăng lên\" trên trang Đăng Hàng Loạt sau " + Math.round(HAN_UPLOAD_SP.choTrangTaiMs / 1000) + " giây." };
    }
    await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
  }
  if (run.huy) return null;

  // 2. Chờ input[type="file"] hiện ra; nếu DOM click chưa chuyển tab thì fallback trustedClick
  baoTienDo("Đang chuyển sang tab Đăng lên…");
  const hanTab = Date.now() + HAN_UPLOAD_SP.choTabDangLenMs;
  const lucBatDauTab = Date.now();
  let daThuTrusted = false;
  while (!run.huy) {
    const loi = await kiemTab(tabId);
    if (loi) return loi;
    const tabHienTai = await chrome.tabs.get(tabId).catch(() => null);
    if (tabHienTai && tabHienTai.status === "loading") {
      daThayLoading = true;
      if (Date.now() >= hanTab) {
        return { loai: "other", tomTat: "Đã bấm \"Đăng lên\" nhưng không thấy nút \"Chọn tập tin\" (input file)." };
      }
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
      continue;
    }
    const snap = await execTrang(tabId, pageDocBangUpload);
    if (!snap) {
      daThayLoading = true;
      if (canChacChanTaiLai) {
        if (Date.now() >= hanTab) {
          return { loai: "other", tomTat: "Trang Đăng Hàng Loạt không hoàn tất làm mới sau " + Math.round(HAN_UPLOAD_SP.choTabDangLenMs / 1000) + " giây." };
        }
        await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
        continue;
      }
    }
    if (moc && snap && snap.reloadMarker === moc) {
      if (Date.now() >= hanTab) {
        return { loai: "other", tomTat: "Trang Đăng Hàng Loạt không hoàn tất làm mới sau " + Math.round(HAN_UPLOAD_SP.choTabDangLenMs / 1000) + " giây." };
      }
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
      continue;
    }
    if (canChacChanTaiLai && !daThayLoading && (Date.now() - batDauLamMoi) < choToiThieuKhiKhongMocMs) {
      if (Date.now() >= hanTab) {
        return { loai: "other", tomTat: "Trang Đăng Hàng Loạt không hoàn tất làm mới sau " + Math.round(HAN_UPLOAD_SP.choTabDangLenMs / 1000) + " giây." };
      }
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
      continue;
    }
    if (snap && snap.hasInput && snap.uploadTabActive) return null;
    if (!daThuTrusted && Date.now() - lucBatDauTab >= 2_000) {
      daThuTrusted = true;
      const lai = await execTrang(tabId, pageBamTabDangLen);
      if (lai && lai.found && !lai.active && lai.rect && lai.rect.width > 0 && lai.rect.height > 0) {
        try {
          await trustedClick(tabId, lai.rect.left + lai.rect.width / 2, lai.rect.top + lai.rect.height / 2);
        } catch (_) { /* thử lại ở vòng kế */ }
      }
    }
    if (Date.now() >= hanTab) {
      return { loai: "other", tomTat: "Đã bấm \"Đăng lên\" nhưng không thấy nút \"Chọn tập tin\" (input file)." };
    }
    await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
  }
  return null;
}

/** Ghép đường dẫn thư mục Windows/POSIX + tên file. */
function ghepDuongDan(dir, name) {
  const d = String(dir || "").trim().replace(/[\\/]+$/, "");
  const n = String(name || "").trim().replace(/^[\\/]+/, "");
  if (!d) return n;
  if (!n) return d;
  const sep = d.includes("\\") ? "\\" : "/";
  return `${d}${sep}${n}`;
}

/** `chrome.debugger.getTargets` vừa callback vừa Promise — chỉ lấy một lần. */
function layDebuggerTargets() {
  return new Promise((resolve, reject) => {
    if (!chrome.debugger || typeof chrome.debugger.getTargets !== "function") {
      resolve([]);
      return;
    }
    let xong = false;
    const ket = (err, list) => {
      if (xong) return;
      xong = true;
      if (err) reject(err); else resolve(Array.isArray(list) ? list : []);
    };
    try {
      const ret = chrome.debugger.getTargets((list) => {
        const e = chrome.runtime.lastError;
        ket(e ? new Error(e.message) : null, list);
      });
      if (ret && typeof ret.then === "function") ret.then((list) => ket(null, list), (err) => ket(err));
    } catch (e) { ket(e); }
  });
}

/**
 * Đặt thư mục tải xuống để file bản mẫu rơi thẳng vào `downloadDir`, không hiện hộp Save As.
 * `Browser.setDownloadBehavior` chỉ có trên target kiểu browser. Gửi vào tab (Brave hiện tại) bị bỏ qua
 * nên hộp Save vẫn mở ở thư mục Downloads và không ai bấm Save. Trả target đã đặt để nhả sau khi tải xong.
 */
async function datThuMucTaiXuongQuaDebugger(tabId, downloadDir) {
  const dir = String(downloadDir || "").trim().replace(/[\\/]+$/, "");
  if (!dir) return null;
  const params = { behavior: "allow", downloadPath: dir, eventsEnabled: true };
  try { await ensureDbg(tabId); } catch (_) { /* click trusted vẫn cần debugger tab; tải file không phụ thuộc */ }

  try {
    const targets = await layDebuggerTargets();
    const browser = targets.find((t) => t && t.type === "browser" && t.id);
    if (browser) {
      const target = { targetId: browser.id };
      let vuaGan = false;
      if (!browser.attached) {
        await dbgAttach(target);
        vuaGan = true;
      }
      await dbgSend(target, "Browser.setDownloadBehavior", params);
      target._vuaGan = vuaGan;
      return target;
    }
  } catch (_) { /* fallback gửi vào tab */ }

  const tabTarget = { tabId };
  try { await dbgSend(tabTarget, "Page.enable"); } catch (_) {}
  try {
    await dbgSend(tabTarget, "Browser.setDownloadBehavior", params);
    return tabTarget;
  } catch (_) { /* Page.setDownloadBehavior đã bỏ trên Brave mới */ }
  try {
    await dbgSend(tabTarget, "Page.setDownloadBehavior", { behavior: "allow", downloadPath: dir });
    return tabTarget;
  } catch (_) { return null; }
}

function headerFetch(params, ten) {
  const hs = (params && params.responseHeaders) || [];
  const h = hs.find((x) => x && String(x.name || "").toLowerCase() === ten);
  return h ? String(h.value || "") : "";
}

/** Phản hồi là file .xlsx (không nuốt XHR JSON thường). */
function laPhanHoiXlsx(params) {
  const url = String((params && params.request && params.request.url) || "");
  const cd = headerFetch(params, "content-disposition");
  const ct = headerFetch(params, "content-type");
  return /spreadsheetml|\.sheet/i.test(ct) || /\.xlsx/i.test(cd) || /\.xlsx(\?|$)/i.test(url);
}

function tenFileFetch(params) {
  const cd = headerFetch(params, "content-disposition");
  const m = /filename\*=UTF-8''([^;]+)|filename="([^"]+)"|filename=([^;]+)/i.exec(cd);
  let raw = m ? String(m[1] || m[2] || m[3] || "").trim() : "";
  if (!raw) {
    const url = String((params && params.request && params.request.url) || "");
    const cut = url.split("?")[0].split("/").pop() || "";
    raw = /\.xlsx$/i.test(cut) ? cut : "template.xlsx";
  }
  try { raw = decodeURIComponent(raw); } catch (_) {}
  return raw.replace(/[\\/:*?"<>|]+/g, "_") || "template.xlsx";
}

async function tiepFetch(target, requestId) {
  try { await dbgSend(target, "Fetch.continueResponse", { requestId }); }
  catch (_) {
    try { await dbgSend(target, "Fetch.continueRequest", { requestId }); } catch (_) {}
  }
}

/** Trả hành vi tải về mặc định và nhả debugger browser nếu chính lượt này vừa gắn. */
async function nhaThuMucTaiXuong(target) {
  if (!target) return;
  try { await dbgSend(target, "Browser.setDownloadBehavior", { behavior: "default" }); } catch (_) {}
  if (target._vuaGan) {
    try { await dbgDetach(target); } catch (_) {}
  }
}

/**
 * `{action:"downloadMassTemplate", token, categoryName, downloadDir?}` — vào trang Tải về Bản Mẫu,
 * chọn "Bản mẫu nâng cao", chọn danh mục cấp 1 `categoryName`, bấm "Tải về" và chờ tải xong file `.xlsx`.
 * KHÔNG BAO GIỜ ném, KHÔNG gửi gói lỗi kênh: luôn trả ĐÚNG MỘT gói `sellerAppKetQua` (trừ khi bị huỷ).
 */
export async function doDownloadMassTemplate(cmd) {
  const token = String((cmd && cmd.token) || "");
  if (!token) { send({ action: "progress", message: "Tải bản mẫu: lệnh không có token — bỏ." }); return; }
  if (luot.has(token)) { send({ action: "progress", message: "Tải bản mẫu: lượt token này đang chạy — bỏ lệnh trùng." }); return; }

  const categoryName = String((cmd && cmd.categoryName) || "").trim();
  const downloadDir = String((cmd && cmd.downloadDir) || "").trim();
  let daGui = false;
  const run = { huy: false, tabId: null };
  let chuCuoi = null;
  let lanBaoCuoi = 0;

  const baoTienDo = (text, epGui = false) => {
    if (run.huy || daGui) return;
    const bay = Date.now();
    const chu = cat(text, 220);
    if (!epGui && chu === chuCuoi && bay - lanBaoCuoi < HAN_UPLOAD_SP.nhipSongMs) return;
    chuCuoi = chu;
    lanBaoCuoi = bay;
    send({ action: "pageData", kind: "sellerAppTienDo", token, data: { text: chu } });
  };

  const chot = (ok, tomTat, loai, extra = null) => {
    if (daGui || run.huy) return;
    daGui = true;
    const data = { ok, viec: "downloadMassTemplate", tomTat: cat(tomTat), ...(extra || {}) };
    if (!ok) data.loai = loai || "other";
    send({ action: "pageData", kind: "sellerAppKetQua", token, data });
  };

  // Bộ nghe tải xuống (dọn sạch trong finally)
  let onDlCreated = null;
  let onDlChanged = null;
  let onDbgEvent = null;
  let dlBehaviorTarget = null;
  let xlsxBat = null;

  try {
    if (!categoryName) {
      chot(false, "Thiếu tên danh mục cấp 1 cần tải bản mẫu.", "other");
      return;
    }
    const tabId = orderTabIdStrict();
    if (tabId == null) { chot(false, LOI_MAT_TAB_SHOP, "other"); return; }
    run.tabId = tabId;
    luot.set(token, run);

    send({ action: "pageData", kind: "sellerAppTienDo", token, data: { text: `Extension đã nhận lệnh tải bản mẫu (${categoryName})`, nhan: true } });

    const loiTruoc = await kiemTab(tabId);
    if (loiTruoc) { chot(false, loiTruoc.tomTat, loiTruoc.loai); return; }

    dlBehaviorTarget = await datThuMucTaiXuongQuaDebugger(tabId, downloadDir);
    if (run.huy) return;

    baoTienDo("Đang mở trang Tải về Bản Mẫu…", true);
    await chrome.tabs.update(tabId, { url: URL_TAI_BAN_MAU });

    // 1. Chọn "Bản mẫu nâng cao"
    const hanRadio = Date.now() + HAN_UPLOAD_SP.choTrangTaiMs;
    let thayRadioLuc = null;
    let daTrustedRadio = false;
    while (!run.huy) {
      const loi = await kiemTab(tabId);
      if (loi) { chot(false, loi.tomTat, loi.loai); return; }
      const r = await execTrang(tabId, pageChonBanMauNangCao);
      if (r && r.found) {
        if (r.checked) break;
        if (thayRadioLuc === null) thayRadioLuc = Date.now();
        if (!daTrustedRadio && Date.now() - thayRadioLuc >= 1_500 && r.rect) {
          daTrustedRadio = true;
          try { await trustedClick(tabId, r.rect.left + r.rect.width / 2, r.rect.top + r.rect.height / 2); } catch (_) {}
        }
      }
      if (Date.now() >= hanRadio) {
        chot(false, "Không tìm thấy hoặc không chọn được \"Bản mẫu nâng cao\" trên trang Tải về Bản Mẫu.", "other");
        return;
      }
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
    }
    if (run.huy) return;

    // 2. Chọn danh mục cấp 1 đã chọn ở form
    baoTienDo(`Đang chọn danh mục "${categoryName}"…`, true);
    const hanDm = Date.now() + HAN_UPLOAD_SP.choDanhMucMs;
    let thayListLuc = null;
    let daTrustedDm = false;
    let lastDm = null;
    while (!run.huy) {
      const loi = await kiemTab(tabId);
      if (loi) { chot(false, loi.tomTat, loi.loai); return; }
      const r = await execTrang(tabId, pageChonDanhMucCap1, [categoryName]);
      lastDm = r;
      if (r && r.listReady) {
        if (thayListLuc === null) thayListLuc = Date.now();
        if (r.prohibited) {
          chot(false, `Danh mục "${r.matchedText || categoryName}" được Shopee đánh dấu Không hỗ trợ bản mẫu nâng cao.`, "other");
          return;
        }
        if (r.found && r.selected) break;
        if (r.found && !daTrustedDm && r.rect) {
          daTrustedDm = true;
          try { await trustedClick(tabId, r.rect.left + r.rect.width / 2, r.rect.top + r.rect.height / 2); } catch (_) {}
        }
        if (!r.found && Date.now() - thayListLuc >= 3_000) {
          chot(false, `Không tìm thấy danh mục "${categoryName}" trong danh sách ngành hàng Shopee (${r.count} mục).`, "other");
          return;
        }
      }
      if (Date.now() >= hanDm) {
        chot(false, lastDm && lastDm.listReady
          ? `Không chọn được danh mục "${categoryName}" trên trang Tải về Bản Mẫu.`
          : "Không thấy danh sách danh mục cấp 1 sau khi chọn Bản mẫu nâng cao.", "other");
        return;
      }
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
    }
    if (run.huy) return;

    await nguCoHuy(500, run);
    if (run.huy) return;

    // 3. Gắn bộ nghe tải xuống TRƯỚC khi bấm "Tải về"
    let dlStarted = false;
    let dlDonePath = null;
    let dlError = null;
    const trackedIds = new Set();
    const cdpGuidToName = new Map();
    const clickAt = Date.now();

    if (chrome.downloads && chrome.downloads.onCreated && chrome.downloads.onChanged) {
      onDlCreated = (item) => {
        if (!item || typeof item.id !== "number") return;
        const fname = String(item.filename || "");
        const url = String(item.url || "");
        if (!fname || /\.xlsx$/i.test(fname) || /xlsx|mass|template|shopee/i.test(url)) {
          trackedIds.add(item.id);
          dlStarted = true;
        }
      };
      onDlChanged = (delta) => {
        if (!delta || typeof delta.id !== "number") return;
        if (delta.filename && /\.xlsx$/i.test(String(delta.filename.current || ""))) {
          trackedIds.add(delta.id);
          dlStarted = true;
        }
        if (!trackedIds.has(delta.id)) return;
        if (delta.state && delta.state.current === "complete") {
          try {
            chrome.downloads.search({ id: delta.id }, (items) => {
              const it = Array.isArray(items) ? items[0] : null;
              if (it && it.filename && /\.xlsx$/i.test(it.filename)) {
                dlDonePath = it.filename;
              }
            });
          } catch (_) {}
        } else if (delta.state && delta.state.current === "interrupted") {
          dlError = `Tải bản mẫu bị gián đoạn (${(delta.error && delta.error.current) || "interrupted"}).`;
        }
      };
      try { chrome.downloads.onCreated.addListener(onDlCreated); } catch (_) { onDlCreated = null; }
      try { chrome.downloads.onChanged.addListener(onDlChanged); } catch (_) { onDlChanged = null; }
    }

    if (chrome.debugger && chrome.debugger.onEvent && typeof chrome.debugger.onEvent.addListener === "function") {
      onDbgEvent = (source, method, params) => {
        if (!source || !params) return;
        if (method === "Fetch.requestPaused") {
          const requestId = params.requestId;
          const target = source.tabId != null ? { tabId: source.tabId } : { tabId };
          if (source.tabId != null && source.tabId !== tabId) {
            tiepFetch(target, requestId);
            return;
          }
          if (!laPhanHoiXlsx(params)) {
            tiepFetch(target, requestId);
            return;
          }
          (async () => {
            try {
              const body = await dbgSend(target, "Fetch.getResponseBody", { requestId });
              const raw = body && body.body ? String(body.body) : "";
              const b64 = body && body.base64Encoded ? raw : (raw ? btoa(raw) : "");
              if (b64) xlsxBat = { name: tenFileFetch(params), b64 };
            } catch (_) {}
            try { await dbgSend(target, "Fetch.failRequest", { requestId, errorReason: "Aborted" }); }
            catch (_) { await tiepFetch(target, requestId); }
          })();
          return;
        }
        // Sự kiện từ target browser không có tabId. Sự kiện của tab khác thì bỏ.
        if (source.tabId != null && source.tabId !== tabId) return;
        if (method === "Browser.downloadWillBegin" || method === "Page.downloadWillBegin") {
          const name = String(params.suggestedFilename || "");
          if (params.guid) cdpGuidToName.set(params.guid, name);
          dlStarted = true;
        } else if (method === "Browser.downloadProgress" || method === "Page.downloadProgress") {
          if (params.state === "completed") {
            const name = cdpGuidToName.get(params.guid) || "";
            if (name && /\.xlsx$/i.test(name)) {
              dlDonePath = downloadDir ? ghepDuongDan(downloadDir, name) : name;
            } else if (!dlDonePath && downloadDir) {
              dlDonePath = ""; // để C# quét thư mục downloadDir
            }
            dlStarted = true;
          } else if (params.state === "canceled") {
            dlError = "Tải bản mẫu bị huỷ.";
          }
        }
      };
      try { chrome.debugger.onEvent.addListener(onDbgEvent); } catch (_) { onDbgEvent = null; }
    }

    // 4. Bắt file ngay trong trang (blob / <a download>) và chặn phản hồi .xlsx để không hiện hộp Save As.
    await execMain(tabId, pageGanBatTaiXlsx);
    try {
      await dbgSend({ tabId }, "Fetch.enable", {
        patterns: ["Document", "XHR", "Fetch", "Other"].map((resourceType) => ({ urlPattern: "*", resourceType, requestStage: "Response" })),
      });
    } catch (_) {}

    baoTienDo(`Đang bấm Tải về bản mẫu (${categoryName})…`, true);
    const hanNut = Date.now() + 10_000;
    let nutClicked = false;
    let nutRect = null;
    while (!run.huy && !nutClicked) {
      const loi = await kiemTab(tabId);
      if (loi) { chot(false, loi.tomTat, loi.loai); return; }
      const b = await execTrang(tabId, pageBamTaiVeBanMau, [true]);
      if (b && b.found && b.clicked) {
        nutClicked = true;
        nutRect = b.rect;
        break;
      }
      if (b && b.rect) nutRect = b.rect;
      if (Date.now() >= hanNut) {
        chot(false, "Không bấm được nút \"Tải về\" trên trang Tải về Bản Mẫu.", "other");
        return;
      }
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
    }
    if (run.huy) return;

    // 5. Chờ tải xong file bản mẫu .xlsx
    const hanTai = Date.now() + HAN_UPLOAD_SP.choTaiBanMauMs;
    const bamLuc = Date.now();
    let daThuTrustedNut = false;
    while (!run.huy) {
      if (!xlsxBat) {
        const doc = await execMain(tabId, pageLayXlsxDaBat);
        if (doc && doc.error) {
          chot(false, "Không đọc được file bản mẫu tải về: " + cat(doc.error, 160), "other");
          return;
        }
        if (doc && doc.b64) xlsxBat = { name: doc.name || "template.xlsx", b64: doc.b64 };
      }
      if (xlsxBat && xlsxBat.b64) {
        const ten = String(xlsxBat.name || "template.xlsx").replace(/[\\/:*?"<>|]+/g, "_");
        chot(true, `Đã tải bản mẫu nâng cao (${categoryName}).`, undefined, {
          fileName: /\.xlsx$/i.test(ten) ? ten : `${ten}.xlsx`,
          fileBase64: xlsxBat.b64,
        });
        return;
      }
      if (dlDonePath !== null) {
        chot(true, `Đã tải bản mẫu nâng cao (${categoryName}).`, undefined, { filePath: dlDonePath });
        return;
      }
      if (dlError) {
        chot(false, dlError, "other");
        return;
      }
      const loi = await kiemTab(tabId);
      if (loi) { chot(false, loi.tomTat, loi.loai); return; }

      // Dự phòng: hỏi chrome.downloads.search trực tiếp cho các tải mới từ lúc clickAt
      if (chrome.downloads && typeof chrome.downloads.search === "function") {
        try {
          const found = await new Promise((resolve) => {
            chrome.downloads.search({ startedAfter: new Date(clickAt - 2_000).toISOString() }, (items) => resolve(Array.isArray(items) ? items : []));
          });
          const hit = found.find((it) => it && it.state === "complete" && /\.xlsx$/i.test(String(it.filename || "")));
          if (hit) {
            chot(true, `Đã tải bản mẫu nâng cao (${categoryName}).`, undefined, { filePath: hit.filename });
            return;
          }
          if (found.some((it) => it && it.state === "in_progress")) dlStarted = true;
        } catch (_) {}
      }

      // Nếu sau vài giây chưa thấy tải bắt đầu VÀ nút không loading/disabled → thử trustedClick 1 lần
      if (!dlStarted && !daThuTrustedNut && Date.now() - bamLuc >= HAN_UPLOAD_SP.choRetryClickTaiVeMs) {
        daThuTrustedNut = true;
        const stNut = await execTrang(tabId, pageBamTaiVeBanMau, [false]);
        if (stNut && stNut.errorToast) {
          chot(false, `Shopee báo lỗi khi tải bản mẫu: ${cat(stNut.errorToast, 180)}`, "other");
          return;
        }
        const rect = (stNut && stNut.rect) || nutRect;
        if (stNut && !stNut.disabled && !stNut.loading && rect) {
          try { await trustedClick(tabId, rect.left + rect.width / 2, rect.top + rect.height / 2); } catch (_) {}
        }
      }

      if (Date.now() >= hanTai) {
        chot(false, `Hết thời gian chờ tải bản mẫu nâng cao (${categoryName}) sau ${Math.round(HAN_UPLOAD_SP.choTaiBanMauMs / 1000)} giây.`, "other");
        return;
      }
      baoTienDo(`Đang chờ Shopee tải bản mẫu (${categoryName})…`);
      await nguCoHuy(HAN_UPLOAD_SP.nhipChoTrangMs, run);
    }
  } catch (e) {
    chot(false, "lỗi tải bản mẫu: " + cat((e && e.message) || e, 200), "other");
  } finally {
    if (onDlCreated && chrome.downloads?.onCreated) { try { chrome.downloads.onCreated.removeListener(onDlCreated); } catch (_) {} }
    if (onDlChanged && chrome.downloads?.onChanged) { try { chrome.downloads.onChanged.removeListener(onDlChanged); } catch (_) {} }
    if (onDbgEvent && chrome.debugger?.onEvent) { try { chrome.debugger.onEvent.removeListener(onDbgEvent); } catch (_) {} }
    try { await dbgSend({ tabId: run.tabId }, "Fetch.disable"); } catch (_) {}
    await nhaThuMucTaiXuong(dlBehaviorTarget);
    luot.delete(token);
  }
}

/** `{action:"downloadMassTemplateStop", token}` — huỷ lượt tải bản mẫu đang chạy. */
export async function doDownloadMassTemplateStop(cmd) {
  await doUploadProductsStop(cmd);
}

/**
 * `{action:"uploadProducts", token, files:[...]}` — KHÔNG BAO GIỜ ném, KHÔNG gửi gói lỗi kênh.
 * Mọi kết cục đều trả ĐÚNG MỘT gói `sellerAppKetQua` (trừ khi bị huỷ bởi `uploadProductsStop`).
 */
export async function doUploadProducts(cmd) {
  const token = String((cmd && cmd.token) || "");
  if (!token) { send({ action: "progress", message: "Upload sản phẩm: lệnh không có token — bỏ." }); return; }
  if (luot.has(token)) { send({ action: "progress", message: "Upload sản phẩm: lượt token này đang chạy — bỏ lệnh trùng." }); return; }

  const files = Array.isArray(cmd && cmd.files) ? cmd.files.map((f) => String(f || "").trim()).filter(Boolean) : [];
  let daGui = false;
  const run = { huy: false, tabId: null };
  let chuCuoi = null;
  let lanBaoCuoi = 0;

  const baoTienDo = (text, epGui = false) => {
    if (run.huy || daGui) return;
    const bay = Date.now();
    const chu = cat(text, 220);
    if (!epGui && chu === chuCuoi && bay - lanBaoCuoi < HAN_UPLOAD_SP.nhipSongMs) return;
    chuCuoi = chu;
    lanBaoCuoi = bay;
    send({ action: "pageData", kind: "sellerAppTienDo", token, data: { text: chu } });
  };

  const chot = (ok, tomTat, loai, canhBao) => {
    if (daGui || run.huy) return;
    daGui = true;
    const data = { ok, viec: "uploadProducts", tomTat: cat(tomTat) };
    if (!ok) data.loai = loai || "other";
    if (ok && canhBao) data.canhBao = canhBao;
    send({ action: "pageData", kind: "sellerAppKetQua", token, data });
  };

  try {
    if (files.length === 0) {
      chot(true, "Shop không có file .xlsx nào để upload.");
      return;
    }
    const tabId = orderTabIdStrict();
    if (tabId == null) { chot(false, LOI_MAT_TAB_SHOP, "other"); return; }
    run.tabId = tabId;
    luot.set(token, run);

    // Gói NHẬN LỆNH ngay khi nhận — C# biết extension hiểu lệnh uploadProducts.
    send({ action: "pageData", kind: "sellerAppTienDo", token, data: { text: `Extension đã nhận lệnh Upload SP (${files.length} file)`, nhan: true } });

    const loiMo = await vaoTabDangLen(tabId, run, baoTienDo);
    if (run.huy) return;
    if (loiMo) { chot(false, loiMo.tomTat, loiMo.loai); return; }

    const inFlight = [];       // [{ filePath, baseName, uploadedAt, prevCount, prevTopSig, seenInTable, matchedSig }]
    const finished = [];       // [{ baseName, status, reason? }]
    let nextIdx = 0;
    let lanDoiTrangThaiCuoi = Date.now();
    let nutKhoaTuLuc = null;

    while (!run.huy && (nextIdx < files.length || inFlight.length > 0)) {
      const loiTab = await kiemTab(tabId);
      if (loiTab) { chot(false, loiTab.tomTat, loiTab.loai); return; }

      const snap = await execTrang(tabId, pageDocBangUpload);
      if (run.huy) return;
      if (!snap) {
        await nguCoHuy(HAN_UPLOAD_SP.nhipKiemBangMs, run);
        continue;
      }

      const bay = Date.now();
      const rows = Array.isArray(snap.rows) ? snap.rows : [];

      // 1. Cập nhật trạng thái các file đang chờ xử lý (inFlight)
      const usedIdx = new Set();
      let coThayDoi = false;
      for (let k = inFlight.length - 1; k >= 0; k--) {
        const item = inFlight[k];
        const hit = khopDongMoiChoFile(rows, item, usedIdx);
        if (hit) {
          usedIdx.add(hit.index);
          item.seenInTable = true;
          item.matchedSig = hit.row.sig;
          const st = phanLoaiTrangThaiUpload(hit.row.statusText, hit.row.hasSpinner);
          if (laTrangThaiXong(st)) {
            inFlight.splice(k, 1);
            finished.push({
              baseName: item.baseName,
              status: st,
              reason: st === "failed" ? (cat(hit.row.statusText, 120) || "Thất bại") : null,
            });
            coThayDoi = true;
            baoTienDo(`Xong ${finished.length}/${files.length} file (${item.baseName}: ${nhanTrangThai(st)})`, true);
          } else if (bay - item.uploadedAt > HAN_UPLOAD_SP.choXuLyMotFileMs) {
            inFlight.splice(k, 1);
            finished.push({ baseName: item.baseName, status: "failed", reason: "quá thời gian chờ Shopee xử lý" });
            coThayDoi = true;
            baoTienDo(`Quá hạn xử lý file ${item.baseName}`, true);
          }
        } else if (!item.seenInTable && !snap.uploadingInDragger && (bay - item.uploadedAt) > HAN_UPLOAD_SP.choXuatHienBangMs) {
          inFlight.splice(k, 1);
          const lyDo = snap.errorToast ? `Shopee báo lỗi: ${cat(snap.errorToast, 120)}` : "không thấy file xuất hiện trong bảng";
          finished.push({ baseName: item.baseName, status: "failed", reason: lyDo });
          coThayDoi = true;
          baoTienDo(`File ${item.baseName} lỗi: ${lyDo}`, true);
        }
      }

      if (coThayDoi) lanDoiTrangThaiCuoi = bay;
      if (nextIdx >= files.length && inFlight.length === 0) break;

      // 2. Đếm số file đang xử lý (lấy max giữa bảng Shopee và danh sách inFlight để không bao giờ vượt 5)
      const tableProcessing = rows.filter((r) => phanLoaiTrangThaiUpload(r.statusText, r.hasSpinner) === "processing").length;
      const busyCount = Math.max(inFlight.length, tableProcessing);

      // 3. Nếu còn file cần upload VÀ còn slot (< 5) VÀ uploader sẵn sàng → chọn file tiếp theo
      if (nextIdx < files.length && busyCount < MAX_DANG_XU_LY && !snap.uploadingInDragger) {
        const filePath = files[nextIdx];
        const baseName = tenFileTuDuongDan(filePath);
        const prep = await execTrang(tabId, pageChuanBiChonFile);
        if (run.huy) return;

        if (!prep || !prep.hasInput) {
          const loiLai = await vaoTabDangLen(tabId, run, baoTienDo);
          if (run.huy) return;
          if (loiLai) { chot(false, loiLai.tomTat, loiLai.loai); return; }
          continue;
        }

        if (prep.disabled || snap.uploadDisabled) {
          if (nutKhoaTuLuc === null) nutKhoaTuLuc = bay;
          if (busyCount === 0 && bay - nutKhoaTuLuc > HAN_UPLOAD_SP.choNutUploadMoMs) {
            finished.push({ baseName, status: "failed", reason: "nút Chọn tập tin bị khoá quá lâu" });
            nextIdx++;
            nutKhoaTuLuc = null;
            continue;
          }
          baoTienDo(`Chờ nút Chọn tập tin mở khoá (${busyCount}/${MAX_DANG_XU_LY} đang xử lý · xong ${finished.length}/${files.length} file)…`);
          await nguCoHuy(HAN_UPLOAD_SP.nhipKiemBangMs, run);
          continue;
        }
        nutKhoaTuLuc = null;

        const moc = chupMocFileTrongBang(rows, baseName);
        baoTienDo(`Upload file ${nextIdx + 1}/${files.length}: ${baseName} (đang xử lý: ${busyCount}/${MAX_DANG_XU_LY})…`, true);

        let chonOk = false;
        let loiChon = null;
        for (let lan = 0; lan < 2 && !run.huy; lan++) {
          try {
            const kqChon = await chonFileQuaDebugger(tabId, filePath, prep, run);
            if (kqChon && kqChon.cancelled) return;
            if (kqChon && kqChon.ok) { chonOk = true; break; }
          } catch (e) {
            loiChon = (e && e.message) || String(e);
            if (lan === 0) {
              try { await ensureDbg(null); } catch (_) {}
              await nguCoHuy(1_000, run);
            }
          }
        }
        if (run.huy) return;

        if (!chonOk) {
          finished.push({ baseName, status: "failed", reason: `chọn file lỗi (${cat(loiChon || "không rõ", 100)})` });
          nextIdx++;
          lanDoiTrangThaiCuoi = Date.now();
          continue;
        }

        // Chờ 15–20s cho Shopee upload file lên
        const choMin = Math.max(0, Number(HAN_UPLOAD_SP.choSauChonMinMs) || 0);
        const choMax = Math.max(choMin, Number(HAN_UPLOAD_SP.choSauChonMaxMs) || choMin);
        const waitMs = Math.round(choMin + Math.random() * (choMax - choMin));
        baoTienDo(`Đã chọn ${baseName} (${nextIdx + 1}/${files.length}) — chờ ${Math.round(waitMs / 1000)}s cho Shopee tải lên…`);
        await nguCoHuy(waitMs, run);
        if (run.huy) return;

        // Kiểm tra nhanh xem Shopee có báo đầy 5 slot ngay sau khi chọn không
        const sauChon = await execTrang(tabId, pageDocBangUpload);
        if (run.huy) return;
        if (sauChon && sauChon.errorToast && laLoiDaySlot(sauChon.errorToast)) {
          const mocSau = chupMocFileTrongBang(sauChon.rows || [], baseName);
          if (mocSau.prevCount <= moc.prevCount && mocSau.prevTopSig === moc.prevTopSig) {
            baoTienDo(`Shopee báo đã đủ ${MAX_DANG_XU_LY} file đang xử lý — chờ trống slot rồi thử lại ${baseName}…`, true);
            await nguCoHuy(HAN_UPLOAD_SP.nhipKiemBangMs, run);
            continue;
          }
        }

        inFlight.push({
          filePath,
          baseName,
          uploadedAt: Date.now(),
          prevCount: moc.prevCount,
          prevTopSig: moc.prevTopSig,
          seenInTable: false,
          matchedSig: null,
        });
        nextIdx++;
        lanDoiTrangThaiCuoi = Date.now();
        continue;
      }

      // 4. Đang đủ 5 file xử lý hoặc đã chọn hết file và chờ Shopee xử lý xong
      if (nextIdx < files.length) {
        baoTienDo(`Đang có ${busyCount}/${MAX_DANG_XU_LY} file xử lý — chờ xong để upload tiếp (${finished.length}/${files.length} xong)…`);
      } else {
        baoTienDo(`Đã chọn hết ${files.length}/${files.length} file — chờ Shopee xử lý xong (${inFlight.length} file còn lại)…`);
      }

      // Nếu mọi file inFlight đều đã lên bảng và bảng đứng yên quá lâu → làm mới nhẹ trang để chắc trạng thái mới nhất
      if (inFlight.length > 0 && inFlight.every((x) => x.seenInTable) && (bay - lanDoiTrangThaiCuoi) >= HAN_UPLOAD_SP.choLamMoiBangMs) {
        const loiLamMoi = await vaoTabDangLen(tabId, run, baoTienDo, { laLamMoi: true });
        lanDoiTrangThaiCuoi = Date.now();
        if (run.huy) return;
        if (loiLamMoi) { chot(false, loiLamMoi.tomTat, loiLamMoi.loai); return; }
        continue;
      }

      await nguCoHuy(HAN_UPLOAD_SP.nhipKiemBangMs, run);
    }

    if (run.huy) return;
    const soThatBai = finished.filter((x) => x.status === "failed").length;
    const soMotPhan = finished.filter((x) => x.status === "partial").length;
    const tomTat = tomTatUploadSp(files.length, finished);
    if (soThatBai === 0) {
      chot(true, tomTat, undefined, soMotPhan > 0 ? "mot-phan" : undefined);
    } else {
      chot(false, tomTat, "other");
    }
  } catch (e) {
    chot(false, "lỗi upload sản phẩm: " + cat((e && e.message) || e, 200), "other");
  } finally {
    luot.delete(token);
  }
}

/** `{action:"uploadProductsStop", token}` — huỷ lượt Upload sản phẩm đang chạy. KHÔNG trả lời gì, không ném. */
export async function doUploadProductsStop(cmd) {
  try {
    const token = String((cmd && cmd.token) || "");
    const run = luot.get(token);
    if (run) run.huy = true;
    else {
      for (const r of luot.values()) r.huy = true;
    }
  } catch (_) { /* huỷ là best-effort */ }
}
