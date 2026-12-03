// "Đồng bộ SP" SAU check đơn của MỖI shop — ĐỌC DẦN danh sách SP của shop đang mở, từng TRANG một, theo lượt check đơn (plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md).
//
// Vì sao nằm ở đây mà không nạp extension Product Man (seller-sync) vào Brave của vòng check đơn: phiên chính đã chốt
// (plans/2026-11-30-dong-bo-sp-sau-check-don.md) KHÔNG thêm extension thứ hai vào cửa sổ do app lái. Phần ĐỌC dùng lại
// `shared/seller-sync-core.js` (BẢN CHÉP BYTE-TO-BYTE của workspace/extensions/shopee-seller-sync/sync-core.js — có test so
// byte; sửa ở nguồn rồi chép lại, ĐỪNG sửa bản này): `normalizeProduct`, `readShopInfo`, `ORIGIN`, `API`, `STATUS`, `LIMITS`.
// Phần GỬI HUB do C# lo (HubClient) nên token Hub không bao giờ vào trình duyệt.
//
// BA LỆNH ĐỌC, mỗi lệnh đúng MỘT việc (nhịp nghỉ 15–25 giây giữa các lệnh do C# giữ — extension KHÔNG tự nghỉ giữa request):
//   · `readSyncShop`    — chỉ `shop_info` (một request): C# xác minh shop trước khi cho đọc trang nào.
//   · `readProductPage` — ĐÚNG MỘT trang danh sách SP (live theo con trỏ / draft theo số trang); trang đầu được thử lại cỡ nhỏ hơn MỘT lần (tính 2 request).
//   · `checkProduct`    — MỘT GET `get_product_info` để biết một SP còn tồn tại không.
// Đọc TRỌN một hơi (`syncProducts`) đã BỎ: shop 5.000 SP ≈ 105 request liên tiếp là đúng cái làm Shopee trả 429.
//
// ══════════════════════════════════════════════════════════════════════════════════════════════════════════
// BỐN RÀNG BUỘC CỨNG — ĐỪNG NỚI:
//
//  (1) KHÔNG BAO GIỜ gửi gói `{action:"error"}` từ bước này. Gói `error` fault ĐÚNG CHẶNG ĐANG CHỜ phía C# (xem
//      OrdersBridgeChannel "error" → StageWaiter.FaultCurrent): một gói muộn của shop trước sẽ giết chặng của SHOP KẾ.
//      Mọi kết cục — kể cả ngoại lệ — đều thành MỘT gói `pageData` (kind=productShop | productPage | productCheck) kèm `token`; C# lọc gói lạc lượt theo token.
//
//  (2) CHỈ ĐỌC. KHÔNG điều hướng, KHÔNG bấm, KHÔNG gắn debugger, KHÔNG có request nào ngoài GET tới đúng origin
//      Seller Centre. Core còn nhiều hàm GHI (xoá bản nháp / hiển thị / xoá SP đang bán / gắn video): file này không gọi hàm nào trong số đó
//      — có test khoá (không POST, không tên hàm ghi).
//
//  (3) KHÔNG đoán lại. Một trang lỗi / thiếu ⇒ KHÔNG có dữ liệu của trang đó; C# không bao giờ chốt "SP không còn" dựa trên trang thiếu.
//      Trang live CÓ con trỏ (từ trang 2) mà `page_info.cursor` không phải chuỗi hoặc `products` không phải mảng ⇒ lỗi `con-tro` — KHÔNG coi là "hết danh sách" (vòng sửa 1 phần B, B3).
//
//  (4) Mỗi lệnh có HẠN (request 30 giây; cả lệnh = hạn nội bộ) và huỷ được: quá hạn ⇒ abort request đang chạy, không gọi thêm.
//      Lệnh `cancelSyncProducts` abort đúng lệnh có token đó.
// ══════════════════════════════════════════════════════════════════════════════════════════════════════════
//
// Gói gửi về C# (đều kèm `token`, mỗi lệnh đúng MỘT gói):
//   {action:"pageData", kind:"productShop",  token, data:{ok:true, shopId, shopName} | {ok:false, loai, error}}
//   {action:"pageData", kind:"productPage",  token, data:{ok:true, items, next, pageInfo, total, size, soDong, soKhongDocDuoc, soThieuKhoaSku} | {ok:false, loai, error}}
//   {action:"pageData", kind:"productCheck", token, data:{ok:true, ton:true|false|null, code, trangThai?:{...}} | {ok:false, loai, error}}
//   {action:"progress", message}
// `loai` ∈ LOAI_LOI_DONG_BO. Lệnh huỷ KHÔNG trả lời gì, và lệnh bị huỷ cũng IM LẶNG (C# đã bỏ chặng đó).

import { send, orderTabIdStrict, LOI_MAT_TAB_SHOP } from "./core.js";

/** Đường dẫn (từ gốc extension) của lõi đọc SP — nạp vào world ISOLATED của tab. */
export const FILE_LOI_DONG_BO = "shared/seller-sync-core.js";

/** Cứ chừng này request thì báo một dòng `progress` (mỗi lệnh chỉ vài request nên gần như không bao giờ bắn; giữ cho cùng khuôn). */
export const NHIP_TIEN_DO_YEU_CAU = 10;

/**
 * Các HẠN của bước này (ms) gom một chỗ — test rút ngắn bằng `Object.assign(HAN_DONG_BO, …)` (cùng khuôn `NHIP_DIRECT` của flow-shop.js),
 * production không đổi.
 *  · motYeuCauMs: hạn MỖI request, khớp `fetchJson` của content.js seller-sync (30 giây).
 *  · docShopMs: hạn cả `readSyncShop` (một request `shop_info`) — C# chờ 45 giây (OrdersBridgeChannel.ChoChang.ProductShop).
 *  · docTrangMs: hạn cả `readProductPage` (tối đa HAI request: trang đầu thử cỡ nhỏ hơn một lần) — C# chờ 100 giây (ChoChang.ProductPage).
 *  · kiemMs: hạn cả `checkProduct` (một request) — C# chờ 60 giây (ChoChang.ProductCheck).
 *  · bienChoTrangMs: biên cộng vào hạn cho SW chờ kết quả `executeScript` (hàm trong trang tự abort đúng hạn; biên này chỉ để cứu ca trang treo cứng).
 */
export const HAN_DONG_BO = {
  motYeuCauMs: 30_000,
  docShopMs: 30_000,
  docTrangMs: 70_000,
  kiemMs: 35_000,
  bienChoTrangMs: 15_000,
  huyTrongTrangMs: 5_000,
};

/**
 * Mọi `loai` của gói lỗi (khớp OrdersBridgeChannel/DongBoSanPham.CacLoaiLoi bên C# — có test khoá hai phía).
 * Tắt đồng bộ SP cho HẾT VÒNG ngay (phía C# `LaLoiTatVongNgay`): 429, 403, captcha, dang-nhap, chan-bot.
 * `khac` và `qua-gio` (phía C# `LaLoiLapThiTatVong`): lỗi riêng shop, chỉ tắt vòng khi HAI shop liên tiếp gặp.
 * KHÔNG tắt (lỗi của riêng shop/tab): mat-tab, ngoai-seller, doc-thieu, khac-shop. `con-tro`: con trỏ trang không dùng được (xem `readProductPage`).
 */
export const LOAI_LOI_DONG_BO = Object.freeze([
  "429", "403", "captcha", "dang-nhap", "chan-bot", "qua-gio", "mat-tab", "ngoai-seller", "doc-thieu", "khac-shop", "con-tro", "khac",
]);

const BANHANG_GOC = "https://banhang.shopee.vn/";

// ── HÀM THUẦN (có test) ───────────────────────────────────────────────────────────────────────────────────

/**
 * URL của TAB có cho phép đọc không → null (được) hoặc `loai` lỗi: không ở banhang.shopee.vn ⇒ `ngoai-seller`; trang /verify ⇒
 * `captcha`; trang đăng nhập ⇒ `dang-nhap`. Không có URL (tab mất) ⇒ `mat-tab`.
 */
export function phanLoaiUrlTab(url) {
  if (typeof url !== "string" || !url) return "mat-tab";
  if (!url.startsWith(BANHANG_GOC)) return "ngoai-seller";
  let path = "";
  try { path = new URL(url).pathname; } catch (_) { return "ngoai-seller"; }
  if (/\/verify(\/|$)/i.test(path)) return "captcha";
  if (/\/(login|signin)(\/|$)/i.test(path)) return "dang-nhap";
  return null;
}

/**
 * Phân loại một lệnh đọc THẤT BẠI từ những gì hàm trong trang ghi nhận.
 * `r`: { httpStatus, error, chuyenTrang, urlCuoi, quaGio, daHuy, khacShop, chanBot, dangNhap }.
 *   · `chuyenTrang` = "opaqueredirect" (fetch `redirect:"manual"` gặp 3xx — không đọc được đích) hoặc URL đích. Redirect KHÔNG BAO GIỜ là "khac":
 *     API Seller Centre không có lý do chuyển trang trừ khi phiên hết hạn / bị chặn ⇒ `dang-nhap` (hoặc `captcha` nếu đích là /verify).
 *   · `chanBot` = HTTP 418 hoặc JSON có `error` là số khác 0 (vd 90309999, mã chặn bot của Shopee) VÀ `code` không phải số 0.
 *   · `dangNhap` = JSON `code` khác 0 kèm chữ login / not logged in.
 *   · Thứ tự có chủ đích: huỷ > quá giờ > khac-shop > chan-bot > 429 > 403 > chuyển trang > 401 > dang-nhap > mất tab > đọc thiếu > khác.
 */
export function phanLoaiLoiDongBo(r) {
  const x = r && typeof r === "object" ? r : {};
  if (x.daHuy) return "huy";
  if (x.quaGio) return "qua-gio";
  if (x.khacShop) return "khac-shop";
  const msg = String(x.error || "");
  if (x.chanBot || x.httpStatus === 418) return "chan-bot";
  if (x.httpStatus === 429 || /HTTP 429|giới hạn tần suất/i.test(msg)) return "429";
  if (x.httpStatus === 403 || /HTTP 403|\(403\)/.test(msg)) return "403";
  for (const u of [x.chuyenTrang, x.urlCuoi]) {
    if (typeof u !== "string" || !u) continue;
    if (u === "opaqueredirect") return "dang-nhap";
    const l = phanLoaiUrlTab(u);
    if (l === "captcha" || l === "dang-nhap") return l;
    if (l === "ngoai-seller" && u === x.chuyenTrang) return "dang-nhap";   // redirect sang origin KHÁC (accounts.shopee.vn…) = bị đẩy ra trang đăng nhập
  }
  if (x.httpStatus === 401 || /HTTP 401/.test(msg) || x.dangNhap) return "dang-nhap";
  // shop_info code != 0 = chưa đăng nhập / tài khoản bị khoá (cùng cách flow-shop.js hiểu); không có cookie SPC_CDS cũng là chưa đăng nhập.
  if (/^shop_info: code=/.test(msg) || /SPC_CDS/.test(msg)) return "dang-nhap";
  if (/No tab with id|Cannot access contents of the page|tab was closed|The tab was closed/i.test(msg)) return "mat-tab";
  if (/chỉ đọc được \d+\/\d+ SP/.test(msg)) return "doc-thieu";
  return "khac";
}

/** Các `loai` mà `checkProduct` KHÔNG được nuốt thành `ton:null` — chặn / chưa đăng nhập: C# phải biết để phanh. */
export const LOAI_CHAN_KHI_KIEM = Object.freeze(["429", "403", "captcha", "dang-nhap", "chan-bot", "khac-shop"]);

/**
 * `checkProduct`: kết luận từ MỘT phản hồi JSON (HTTP 200) → true (code 0 + có `product_info`) / false (`code` là số ≠ 0) / null (mọi ca còn lại, vd code 0 mà không có
 * `product_info`). Hàm thuần (hàm trong trang chép đúng luật này — hàm trong trang phải tự chứa — và có test chạy cả hai bản trên cùng bộ ca).
 */
export function ketLuanTonTai(json) {
  const isObj = (v) => v !== null && typeof v === "object" && !Array.isArray(v);
  if (!isObj(json) || typeof json.code !== "number") return null;
  if (json.code === 0) return isObj(json.data) && isObj(json.data.product_info) ? true : null;
  return false;
}

/** Khoá tối đa và độ dài chuỗi tối đa của `trangThai` (chỉ để GHI NHẬT KÝ học giá trị "đã xoá" của Shopee — không bao giờ gửi cả sản phẩm). */
export const TRAN_KHOA_TRANG_THAI = 10;
export const TRAN_DO_DAI_TRANG_THAI = 40;

/**
 * `checkProduct`: trích `trangThai` từ `data.product_info` = các trường VÔ HƯỚNG ở mức trên cùng mà tên khớp /status|delete|draft|unlist|ban/i (số hữu hạn / boolean / chuỗi ngắn), tối đa
 * `TRAN_KHOA_TRANG_THAI` khoá. null khi không có gì. Hàm thuần (hàm trong trang chép đúng luật này — hàm trong trang phải tự chứa — và có test chạy cả hai bản trên cùng bộ ca).
 */
export function trichTrangThai(info) {
  if (info === null || typeof info !== "object" || Array.isArray(info)) return null;
  const out = {};
  let n = 0;
  for (const k of Object.keys(info)) {
    if (n >= TRAN_KHOA_TRANG_THAI) break;
    if (!/status|delete|draft|unlist|ban/i.test(k)) continue;
    const v = info[k];
    if ((typeof v === "number" && Number.isFinite(v)) || typeof v === "boolean" || (typeof v === "string" && v.length <= TRAN_DO_DAI_TRANG_THAI)) { out[k] = v; n++; }
  }
  return n > 0 ? out : null;
}

// ── Trạng thái lệnh đang chạy (một lệnh một lúc; lệnh mới thay lệnh cũ) ───────────────────────────────────

/** { token, tabId, daHuy } của lệnh đang chạy; null = không có. */
let luot = null;

/** Gói TRẢ KẾT QUẢ của một lệnh: chỉ gửi khi lệnh vẫn là lệnh hiện tại và chưa bị huỷ. Không bao giờ là `error`. */
function traKetQua(token, kind, data) {
  if (!luot || luot.token !== token || luot.daHuy) return;
  send({ action: "pageData", kind, token, data });
}

function traLoi(token, kind, loai, error) {
  traKetQua(token, kind, { ok: false, loai, error });
}

// Tiến độ do hàm trong TRANG báo qua runtime.sendMessage (world ISOLATED có chrome.runtime) → đổi thành gói `progress` cho C# ghi nhật ký.
try {
  chrome.runtime.onMessage.addListener((msg) => {
    if (msg && msg.type === "od-dong-bo-sp-tien-do" && luot && msg.token === luot.token) {
      send({ action: "progress", message: "Đồng bộ SP: " + String(msg.text || "").slice(0, 300) });
    }
  });
} catch (_) { /* không có chrome.runtime (môi trường lạ) — mất dòng tiến độ, không mất việc */ }

/** SPC_CDS / SPC_U đọc bằng chrome.cookies (cookie HttpOnly không đọc được qua document.cookie). Không đọc được → "". */
async function docCookie(ten) {
  try {
    if (!chrome.cookies) return "";
    const c = await chrome.cookies.get({ url: BANHANG_GOC, name: ten });
    return (c && c.value) || "";
  } catch (_) { return ""; }
}

// ── Hàm chạy TRONG TRANG (world ISOLATED) ───────────────────────────────────────────────────────────────────
// ⚠ TỰ CHỨA (xem exec.js): chrome.scripting serialize hàm này ĐỘC LẬP, mọi thứ nó dùng phải nằm trong thân hoặc truyền qua `args`.
// Core đã được nạp bằng `files` TRƯỚC (đặt `globalThis.__shopeeSellerSyncCore` trong cùng world).
// Chỉ GET (fetchJson dưới đây không có method nào khác). `cheDo`: "shop" (chỉ shop_info), "trang" (một trang danh sách), "kiem" (một get_product_info).
// `viec` = tham số của lệnh: trang → {list, cursor, page, size}; kiem → {itemId, isDraft}.
async function pageChayDongBoSanPham(token, cds, shopUserId, maxMs, motYeuCauMs, nhipTienDo, cheDo, viec) {
  const urlHienTai = () => { try { return String(globalThis.location && globalThis.location.href || ""); } catch (_) { return ""; } };
  const loi = (them) => Object.assign({ ok: false, urlCuoi: urlHienTai() }, them);
  const core = globalThis.__shopeeSellerSyncCore;
  if (!core) return loi({ error: "chưa nạp được seller-sync-core.js vào trang" });

  const kho = (globalThis.__odDongBoSp = globalThis.__odDongBoSp || { hienTai: null });
  const ctl = new AbortController();
  const dang = { token, ctl, huy: false };
  kho.hienTai = dang;   // cancelSyncProducts tìm lệnh theo ô này
  let quaGio = false;
  const timerTong = setTimeout(() => { quaGio = true; ctl.abort(); }, maxMs);
  const ghi = { httpStatus: null, chuyenTrang: null, soYeuCau: 0, chanBot: false, dangNhap: false };
  const baoTienDo = (text) => {
    try { if (globalThis.chrome && chrome.runtime && chrome.runtime.sendMessage) chrome.runtime.sendMessage({ type: "od-dong-bo-sp-tien-do", token, text }, () => { void (chrome.runtime && chrome.runtime.lastError); }); } catch (_) { /* không có đường báo — thôi */ }
  };
  const REDIRECT_RE = /\/(verify|login|signin)(\/|\?|$)/i;
  const isObj = (v) => v !== null && typeof v === "object" && !Array.isArray(v);
  const cdsQuery = `SPC_CDS=${encodeURIComponent(cds)}&SPC_CDS_VER=2`;

  const fetchJson = async (url) => {
    // Chỉ GET, chỉ đúng origin Seller Centre (cookie của trang tự đi kèm), không bao giờ gửi đi nơi khác.
    if (typeof url !== "string" || !url.startsWith(core.ORIGIN + "/")) throw new Error("URL ngoài Seller Centre");
    if (ctl.signal.aborted) throw new Error("lệnh đã bị dừng (quá giờ / huỷ)");
    ghi.soYeuCau++;
    if (ghi.soYeuCau % nhipTienDo === 0) baoTienDo("đã gọi " + ghi.soYeuCau + " request");
    const mot = new AbortController();
    const timerMot = setTimeout(() => mot.abort(), motYeuCauMs);
    const theoTong = () => mot.abort();
    ctl.signal.addEventListener("abort", theoTong, { once: true });
    try {
      // redirect:"manual": KHÔNG đi theo chuyển hướng (một redirect sang trang đăng nhập/verify mà đi theo thì nhận về HTML, rồi bị gọi là "lỗi lạ").
      const res = await fetch(url, {
        method: "GET",
        credentials: "include",
        redirect: "manual",
        headers: { accept: "application/json, text/plain, */*", "caller-source": "local_pc", locale: "vi" },
        signal: mot.signal,
      });
      if (res.type === "opaqueredirect" || (res.status >= 300 && res.status < 400)) {
        ghi.chuyenTrang = "opaqueredirect";
        throw new Error("bị chuyển hướng (redirect) — coi như chưa đăng nhập / bị chặn");
      }
      if (res.redirected && REDIRECT_RE.test(String(res.url || ""))) {   // phòng khi môi trường vẫn báo redirected
        ghi.chuyenTrang = String(res.url);
        throw new Error("bị chuyển hướng sang " + String(res.url).split("?")[0]);
      }
      if (res.status === 429) { ghi.httpStatus = 429; throw new Error(core.RATE_LIMIT_MSG); }
      if (res.status === 418) { ghi.httpStatus = 418; ghi.chanBot = true; throw new Error("Shopee chặn bot (HTTP 418)"); }
      if (!res.ok) { ghi.httpStatus = res.status; throw new Error("HTTP " + res.status); }
      let json;
      try { json = await res.json(); }
      catch (e) {
        if (REDIRECT_RE.test(String(res.url || ""))) ghi.chuyenTrang = String(res.url);
        throw new Error("phản hồi không phải JSON (" + String(res.url || "").slice(core.ORIGIN.length).split("?")[0] + ")");
      }
      if (isObj(json)) {
        // Mã chặn bot kiểu {"error":90309999,…}: `error` là SỐ khác 0 — NHƯNG chỉ khi `code` không phải số 0: gói bình thường của Seller Centre có thể mang `code: 0` kèm
        // `error` là một mã nội bộ khác 0 (không phải chặn). Vòng sửa 2, T9.
        if (typeof json.error === "number" && json.error !== 0 && !(typeof json.code === "number" && json.code === 0)) {
          ghi.chanBot = true;
          throw new Error("Shopee chặn (error " + json.error + ")");
        }
        const chu = String(json.message || json.msg || json.error_msg || "");
        if (typeof json.code === "number" && json.code !== 0 && /log\s*in|login|not logged|đăng nhập|dang nhap/i.test(chu)) {
          ghi.dangNhap = true;
          throw new Error("chưa đăng nhập (code " + json.code + "): " + chu.slice(0, 120));
        }
      }
      return json;
    } catch (e) {
      if (mot.signal.aborted && !ctl.signal.aborted) {
        throw new Error("quá " + Math.round(motYeuCauMs / 1000) + " giây không có trả lời từ Seller Centre (" + url.slice(core.ORIGIN.length).split("?")[0] + ")");
      }
      throw e;
    } finally {
      clearTimeout(timerMot);
      ctl.signal.removeEventListener("abort", theoTong);
    }
  };
  const dauVet = () => ({ httpStatus: ghi.httpStatus, chuyenTrang: ghi.chuyenTrang, chanBot: ghi.chanBot, dangNhap: ghi.dangNhap, quaGio, daHuy: dang.huy });

  // data của một phản hồi danh sách: code 0 + data là object, ngược lại ném lỗi mang `maCode` (Shopee trả code ≠ 0) để phân loại `con-tro`.
  const lay = (json, what) => {
    if (!isObj(json)) throw new Error(what + ": phản hồi không phải JSON object");
    if (json.code !== 0) throw Object.assign(new Error(what + ": code=" + JSON.stringify(json.code) + (json.message ? " (" + json.message + ")" : "")), { maCode: json.code });
    if (!isObj(json.data)) throw new Error(what + ": thiếu data");
    return json.data;
  };
  const pageInfoText = (data) => {
    let t;
    try { t = JSON.stringify(data.page_info); } catch (_) { t = undefined; }
    t = t === undefined ? "(không có)" : t;
    return t.length > 300 ? t.slice(0, 300) + "…" : t;
  };
  const totalOf = (data) => {
    if (!isObj(data.page_info)) return null;
    const t = data.page_info.total;
    if (typeof t === "string" && /^\d+$/.test(t.trim())) return Number(t);
    return Number.isFinite(t) ? t : null;
  };
  const totalLaKhong = (data) => isObj(data.page_info) && (data.page_info.total === 0 || data.page_info.total === "0");
  const productsOf = (data, what) => {
    if (data.products === null) return [];
    if (data.products === undefined) {
      if (totalLaKhong(data)) return [];
      throw new Error(what + ": không thấy danh sách SP (data.products) — data có các khoá: " + (Object.keys(data).join(", ") || "(rỗng)") + "; page_info: " + pageInfoText(data));
    }
    if (!Array.isArray(data.products)) throw new Error(what + ": products không phải mảng");
    return data.products;
  };

  try {
    if (cheDo === "shop") {
      const s = await core.readShopInfo(fetchJson, cds);
      return { ok: true, shop: { shopId: s.shopId, name: s.name } };
    }

    if (cheDo === "kiem") {
      const url = `${core.ORIGIN}${core.API.getProductInfo}?product_id=${encodeURIComponent(viec.itemId)}&is_draft=${viec.isDraft ? "true" : "false"}&${cdsQuery}`;
      const json = await fetchJson(url);
      // Cùng luật `ketLuanTonTai` (hàm thuần ở ngoài, có test): true = code 0 + product_info; false = code là số ≠ 0; null = còn lại.
      let ton = null;
      if (isObj(json) && typeof json.code === "number") {
        ton = json.code === 0 ? (isObj(json.data) && isObj(json.data.product_info) ? true : null) : false;
      }
      // Cùng luật `trichTrangThai` (hàm thuần ở ngoài, có test): chỉ vài trường vô hướng tên khớp status/delete/draft/unlist/ban của product_info — để C# GHI NHẬT KÝ (học trạng thái "đã xoá").
      let trangThai = null;
      if (isObj(json) && isObj(json.data) && isObj(json.data.product_info)) {
        const info = json.data.product_info;
        const out = {};
        let n = 0;
        for (const k of Object.keys(info)) {
          if (n >= 10) break;
          if (!/status|delete|draft|unlist|ban/i.test(k)) continue;
          const v = info[k];
          if ((typeof v === "number" && Number.isFinite(v)) || typeof v === "boolean" || (typeof v === "string" && v.length <= 40)) { out[k] = v; n++; }
        }
        if (n > 0) trangThai = out;
      }
      return { ok: true, kiem: { ton, code: isObj(json) && typeof json.code === "number" ? json.code : null, trangThai } };
    }

    // ── "trang": ĐÚNG MỘT trang danh sách ──
    const laLive = viec.list === "live";
    const cursor = laLive && typeof viec.cursor === "string" && viec.cursor !== "" ? viec.cursor : null;
    const page = !laLive ? Math.max(1, Math.floor(Number(viec.page)) || 1) : 1;
    const laTrangDau = laLive ? cursor === null : page === 1;
    const sizeCho = Number.isFinite(Number(viec.size)) && Number(viec.size) > 0 ? Math.floor(Number(viec.size)) : null;
    // Trang đầu chưa biết cỡ ⇒ thử lần lượt các cỡ của core (48 → 12 / 20); trang sau dùng đúng cỡ đã chốt (một request).
    const cacCo = sizeCho !== null ? [sizeCho] : (laLive ? core.LIMITS.pageSizes : core.LIMITS.draftPageSizes);
    const makeUrl = (sz) => laLive
      ? `${core.ORIGIN}${core.API.live}?${cdsQuery}&page_size=${sz}&list_type=live_all&request_attribute=&operation_sort_by=recommend_v2&need_ads=true`
        + (cursor !== null ? `&cursor=${encodeURIComponent(cursor)}` : "")
      : `${core.ORIGIN}${core.API.draft}?${cdsQuery}&page_number=${page}&page_size=${sz}&qc_status=all`;
    const what = (laLive ? "live_all" : "bản nháp") + " trang " + (laLive ? (cursor === null ? "1" : "(con trỏ)") : page);

    let data = null;
    let size = null;
    let lastErr = null;
    for (const sz of cacCo) {
      try {
        data = lay(await fetchJson(makeUrl(sz)), what);
        size = sz;
        break;
      } catch (e) {
        // Chỉ lỗi "Shopee trả code ≠ 0" mới thử cỡ nhỏ hơn (lỗi mạng / HTTP / chặn thì dừng luôn — fetchJson đã ghi dấu vết loại lỗi).
        if (!e || e.maCode === undefined) throw e;
        lastErr = e;
      }
    }
    if (data === null) {
      // Có con trỏ / số trang > 1 mà Shopee trả code ≠ 0 (và không phải chặn / đăng nhập — fetchJson đã ném các loại đó) ⇒ con trỏ không dùng được nữa.
      return loi(Object.assign({ error: (lastErr && lastErr.message) || "Shopee từ chối trang", conTro: !laTrangDau }, dauVet()));
    }

    // Vòng sửa 1 phần B, B3 + vòng sửa 2, C6: trang có CON TRỎ (từ trang 2 của danh sách live) mà `products` không phải mảng ⇒ con-tro, KHÔNG coi là hết danh sách (trước đây `products` null bị đọc thành [] — danh sách cụt
    // im lặng rồi C# tưởng đã đọc đủ). `page_info.cursor` là null / thiếu / "" ⇒ HẾT danh sách (cùng luật core cũ: `typeof cursor === "string" && cursor !== ""` mới đi tiếp) — phần cụt do C1 (đọc lại trang 1 ở lượt ghé sau) + B3
    // (đếm id so với total) lo; CHỈ `cursor` CÓ MẶT mà sai kiểu (số, object, mảng, boolean) mới là con-tro: Shopee đổi định dạng con trỏ thì không được im lặng coi là hết.
    if (laLive) {
      if (cursor !== null && !Array.isArray(data.products)) {
        return loi(Object.assign({ error: what + ": trang có con trỏ mà data.products không phải mảng — dừng, không coi là hết danh sách", conTro: true }, dauVet()));
      }
      const curTho = isObj(data.page_info) ? data.page_info.cursor : undefined;
      if (curTho !== undefined && curTho !== null && typeof curTho !== "string") {
        return loi(Object.assign({ error: what + ": page_info.cursor có mà không phải chuỗi (kiểu " + (Array.isArray(curTho) ? "mảng" : typeof curTho) + ") — dừng, không coi là hết danh sách", conTro: true }, dauVet()));
      }
    }

    const products = productsOf(data, what);
    const total = totalOf(data);
    const items = [];
    const ids = new Set();
    let soKhongDocDuoc = 0;
    let soThieuKhoaSku = 0;
    for (const raw of products) {
      const r = core.normalizeProduct(raw, laLive ? core.STATUS.live : core.STATUS.draft);
      if (!r.item) { soKhongDocDuoc++; continue; }
      if (ids.has(r.item.itemId)) continue;   // cùng id lặp trong một trang: giữ bản đầu
      ids.add(r.item.itemId);
      if (r.noSkuKey) soThieuKhoaSku++;
      items.push(r.item);
    }

    let next = null;
    let sizeThat = size;
    if (laLive) {
      const cur = isObj(data.page_info) ? data.page_info.cursor : "";
      const curStr = typeof cur === "string" ? cur : "";
      if (products.length === 0 && curStr !== "") {
        return loi(Object.assign({ error: what + ": trang rỗng mà vẫn còn cursor — dừng", conTro: true }, dauVet()));
      }
      if (curStr !== "" && cursor !== null && curStr === cursor) {
        return loi(Object.assign({ error: what + ": con trỏ trang lặp lại chính nó (" + curStr + ") — dừng", conTro: true }, dauVet()));
      }
      next = products.length === 0 || curStr === "" ? null : curStr;
    } else {
      // Shopee có thể tự giảm page_size (xin 48, trả 20/trang): trang đầu ngắn mà total còn nhiều ⇒ cỡ trang thật = số SP của trang đầu (cùng luật core.collectDrafts).
      if (laTrangDau && products.length > 0 && products.length < size && (total === null || total > products.length)) sizeThat = products.length;
      next = products.length > 0 && products.length >= sizeThat ? page + 1 : null;
    }
    return {
      ok: true,
      trang: { items, next, pageInfo: pageInfoText(data), total, size: sizeThat, soDong: products.length, soKhongDocDuoc, soThieuKhoaSku },
    };
  } catch (e) {
    return loi(Object.assign({ error: String((e && e.message) || e) }, dauVet()));
  } finally {
    clearTimeout(timerTong);
    if (kho.hienTai === dang) kho.hienTai = null;
  }
}

/** Hàm trong trang: huỷ lệnh đang chạy NẾU đúng token. Trả true khi có lệnh để huỷ. */
function pageHuyDongBoSanPham(token) {
  const dang = globalThis.__odDongBoSp && globalThis.__odDongBoSp.hienTai;
  if (!dang || dang.token !== token) return false;
  dang.huy = true;
  try { dang.ctl.abort(); } catch (_) { /* đã abort */ }
  return true;
}

// ── Lệnh C# → extension ─────────────────────────────────────────────────────────────────────────────────────

/** Chạy hàm trong trang với trần thời gian phía SW (cứu ca trang treo cứng, `executeScript` không bao giờ trả). */
async function chayTrongTrang(tabId, func, args, hanMs) {
  let timer = null;
  const hetGio = new Promise((_, tu) => { timer = setTimeout(() => tu(new Error("QUA_GIO_SW")), hanMs); });
  try {
    const r = await Promise.race([
      chrome.scripting.executeScript({ target: { tabId }, world: "ISOLATED", func, args }),
      hetGio,
    ]);
    return r && r[0] ? r[0].result : undefined;
  } finally { clearTimeout(timer); }
}

/**
 * Khâu CHUNG của mọi lệnh: tab đúng chỗ → cookie → nạp lõi. Trả { tabId, cds, shopUserId } hoặc null (đã trả gói lỗi `kind`, không ném).
 * Việc nặng nhất nằm ở đây vì mọi loại lỗi "không đọc được" (mất tab, ngoài seller, captcha, chưa đăng nhập) đều ra TRƯỚC khi gọi request nào.
 */
async function chuanBiTrang(token, kind, dang) {
  const tabId = orderTabIdStrict();
  if (tabId == null) { traLoi(token, kind, "mat-tab", LOI_MAT_TAB_SHOP); return null; }
  dang.tabId = tabId;

  let tab = null;
  try { tab = await chrome.tabs.get(tabId); } catch (_) { /* tab không còn */ }
  const urlTab = tab ? (tab.url || tab.pendingUrl || "") : "";
  const loaiTab = tab ? phanLoaiUrlTab(urlTab) : "mat-tab";
  if (loaiTab) {
    traLoi(token, kind, loaiTab, loaiTab === "mat-tab" ? LOI_MAT_TAB_SHOP : "tab đang ở " + String(urlTab).split("?")[0] + " — không đọc SP");
    return null;
  }

  const cds = await docCookie("SPC_CDS");
  if (!cds) { traLoi(token, kind, "dang-nhap", "không đọc được cookie SPC_CDS — chưa đăng nhập Seller Centre?"); return null; }
  const spcU = Number(await docCookie("SPC_U"));
  const shopUserId = Number.isSafeInteger(spcU) && spcU > 0 ? spcU : null;

  await chrome.scripting.executeScript({ target: { tabId }, world: "ISOLATED", files: [FILE_LOI_DONG_BO] });
  return { tabId, cds, shopUserId };
}

/** Bắt đầu một lệnh mới: huỷ lệnh cũ còn treo (nếu token khác) rồi đặt `luot`. */
async function batDauLuot(token) {
  if (luot && luot.token !== token) await huyLuotHienTai().catch(() => {});
  const dang = { token, tabId: null, daHuy: false };
  luot = dang;
  return dang;
}

/**
 * Khung CHUNG của ba lệnh đọc: kiểm token → chuẩn bị tab → chạy hàm trong trang với hạn → đổi kết quả thành MỘT gói `pageData` kind. KHÔNG ném, KHÔNG gửi `error`.
 * `dungKq(r)` đổi `r` (kết quả hàm trong trang, đã `ok`) thành `{data}` của gói thành công, hoặc `{loi:[loai, msg]}`.
 */
async function chayMotViec(cmd, kind, cheDo, viec, hanMs, dungKq, tenLenh) {
  const token = cmd && typeof cmd.token === "string" ? cmd.token : "";
  if (!token) {
    send({ action: "progress", message: "Đồng bộ SP: lệnh " + tenLenh + " thiếu token — bỏ (C# luôn gửi token)." });
    return;
  }
  const dang = await batDauLuot(token);
  try {
    const t = await chuanBiTrang(token, kind, dang);
    if (!t) return;
    let r;
    try {
      r = await chayTrongTrang(t.tabId, pageChayDongBoSanPham,
        [token, t.cds, t.shopUserId, hanMs, HAN_DONG_BO.motYeuCauMs, NHIP_TIEN_DO_YEU_CAU, cheDo, viec],
        hanMs + HAN_DONG_BO.bienChoTrangMs);
    } catch (e) {
      const msg = String((e && e.message) || e);
      if (msg === "QUA_GIO_SW") {
        await chayTrongTrang(t.tabId, pageHuyDongBoSanPham, [token], HAN_DONG_BO.huyTrongTrangMs).catch(() => {});
        traLoi(token, kind, "qua-gio", "trang không trả lời khi " + tenLenh);
      } else {
        traLoi(token, kind, phanLoaiLoiDongBo({ error: msg }), msg);
      }
      return;
    }
    if (!r || typeof r !== "object") { traLoi(token, kind, "khac", "trang không trả kết quả"); return; }
    if (!r.ok) {
      let loai = phanLoaiLoiDongBo(r);
      if (loai === "huy") return;   // C# đã huỷ — im lặng
      // `con-tro` = "Shopee trả code ≠ 0 / trang rỗng / con trỏ lặp" ở trang CÓ con trỏ: chỉ khi phân loại thường rơi vào `khac` (mọi loại chặn / đăng nhập / quá giờ thắng).
      if (r.conTro && loai === "khac") loai = "con-tro";
      if (kind === "productCheck" && !LOAI_CHAN_KHI_KIEM.includes(loai)) {
        // Một lần kiểm không đọc được vì lý do KHÔNG phải chặn (hết giờ, HTTP 5xx, JSON lạ…) ⇒ "không biết" (null), C# kiểm lại sau.
        traKetQua(token, kind, { ok: true, ton: null, code: null });
        return;
      }
      traLoi(token, kind, loai, String(r.error || "lỗi không rõ").slice(0, 600));
      return;
    }
    const kq = dungKq(r);
    if (kq.loi) { traLoi(token, kind, kq.loi[0], kq.loi[1]); return; }
    traKetQua(token, kind, kq.data);
  } catch (e) {
    const msg = String((e && e.message) || e);
    traLoi(token, kind, phanLoaiLoiDongBo({ error: msg }), msg);
  } finally {
    if (luot === dang) luot = null;
  }
}

/** `{action:"readSyncShop", token}` — CHỈ `shop_info` của shop đang mở (một request). C# xác minh shop từ đó trước khi cho đọc trang nào. */
export async function doReadSyncShop(cmd) {
  await chayMotViec(cmd, "productShop", "shop", null, HAN_DONG_BO.docShopMs, (r) => {
    const s = r.shop;
    if (!s || !Number.isSafeInteger(s.shopId) || s.shopId <= 0) return { loi: ["khac", "shop_info thiếu shop_id"] };
    return { data: { ok: true, shopId: s.shopId, shopName: s.name == null ? null : String(s.name) } };
  }, "đọc shop_info");
}

/**
 * `{action:"readProductPage", token, list:"live"|"draft", cursor|null, page|null, size|null}` — ĐÚNG MỘT trang danh sách SP (một GET; trang đầu chưa biết cỡ thì thử cỡ nhỏ hơn
 * MỘT lần nếu Shopee từ chối cỡ — tính là 2 request). Trả `pageData kind:"productPage"`.
 */
export async function doReadProductPage(cmd) {
  const list = cmd && cmd.list === "draft" ? "draft" : cmd && cmd.list === "live" ? "live" : null;
  const token = cmd && typeof cmd.token === "string" ? cmd.token : "";
  if (token && list === null) {
    // list lạ: C# không bao giờ gửi — nhưng không được im lặng (C# đang chờ gói): trả lỗi rõ.
    const dang = await batDauLuot(token);
    try { traLoi(token, "productPage", "khac", "lệnh readProductPage có list lạ: " + String(cmd && cmd.list)); } finally { if (luot === dang) luot = null; }
    return;
  }
  const viec = {
    list,
    cursor: cmd && cmd.cursor != null ? String(cmd.cursor) : null,
    page: cmd && cmd.page != null ? Number(cmd.page) : null,
    size: cmd && cmd.size != null ? Number(cmd.size) : null,
  };
  await chayMotViec(cmd, "productPage", "trang", viec, HAN_DONG_BO.docTrangMs, (r) => ({ data: Object.assign({ ok: true }, r.trang) }), "đọc trang SP");
}

/**
 * `{action:"checkProduct", token, itemId, isDraft}` — MỘT GET `get_product_info`. Trả `pageData kind:"productCheck"` `{ok:true, ton:true|false|null, code}`.
 * `true` = code 0 và có `product_info`; `false` = HTTP 200 và `code` là số ≠ 0 (không thuộc loại chặn/đăng nhập); còn lại `null`. Chặn / đăng nhập thì gói lỗi `{ok:false, loai}`
 * (C# phải biết để phanh) — KHÔNG BAO GIỜ ném / gửi `error`.
 */
export async function doCheckProduct(cmd) {
  const itemId = cmd ? Number(cmd.itemId) : NaN;
  const token = cmd && typeof cmd.token === "string" ? cmd.token : "";
  if (token && !(Number.isSafeInteger(itemId) && itemId > 0)) {
    const dang = await batDauLuot(token);
    try { traKetQua(token, "productCheck", { ok: true, ton: null, code: null }); } finally { if (luot === dang) luot = null; }
    return;
  }
  await chayMotViec(cmd, "productCheck", "kiem", { itemId, isDraft: cmd && cmd.isDraft === true },
    HAN_DONG_BO.kiemMs, (r) => ({ data: { ok: true, ton: r.kiem.ton, code: r.kiem.code, ...(r.kiem.trangThai ? { trangThai: r.kiem.trangThai } : {}) } }), "kiểm SP");
}

/** Huỷ lệnh đang chạy (bất kể token) — dùng khi lệnh mới thay chỗ. */
async function huyLuotHienTai() {
  const l = luot;
  if (!l) return;
  l.daHuy = true;
  if (l.tabId != null) await chayTrongTrang(l.tabId, pageHuyDongBoSanPham, [l.token], HAN_DONG_BO.huyTrongTrangMs).catch(() => {});
}

/** Lệnh `{action:"cancelSyncProducts", token}`: huỷ lệnh (loại nào cũng được) đúng token. KHÔNG trả lời gì, không ném. */
export async function doCancelSyncProducts(cmd) {
  try {
    const token = cmd && typeof cmd.token === "string" ? cmd.token : "";
    const l = luot;
    if (!token || !l || l.token !== token) return;
    l.daHuy = true;
    if (l.tabId != null) await chayTrongTrang(l.tabId, pageHuyDongBoSanPham, [token], HAN_DONG_BO.huyTrongTrangMs).catch(() => {});
  } catch (_) { /* huỷ best-effort */ }
}
