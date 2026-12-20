// `readSyncShop` — đọc `shop_info` (MỘT request GET) của shop đang mở: chỉ còn phục vụ "Mở shop" / xác minh shop trước khi xoá bản nháp (C#: OrdersBridgeSession.MoShop / QuanLySp).
//
// LỊCH SỬ: file này từng chạy cả "Đồng bộ SP" ĐỌC DẦN sau check đơn mỗi shop (`readProductPage` / `checkProduct` / `cancelSyncProducts`). Việc đó đã BỎ khỏi vòng check đơn (10/12/2026,
// plans/2026-12-10-bo-dong-bo-sp-khoi-check-don.md): đồng bộ SP chỉ còn ở Product Man (ribbon Tự động → Đồng bộ, extension Product Man `app-drive.js`). Phần ĐỌC dùng lại
// `shared/seller-sync-core.js` (BẢN CHÉP BYTE-TO-BYTE của extensions/shopee-seller-sync/sync-core.js — có test so byte; sửa ở nguồn rồi chép lại, ĐỪNG sửa bản này): `readShopInfo`, `ORIGIN`.
//
// ══════════════════════════════════════════════════════════════════════════════════════════════════════════
// BA RÀNG BUỘC CỨNG — ĐỪNG NỚI:
//
//  (1) KHÔNG BAO GIỜ gửi gói `{action:"error"}` từ bước này. Gói `error` fault ĐÚNG CHẶNG ĐANG CHỜ phía C# (xem
//      OrdersBridgeChannel "error" → StageWaiter.FaultCurrent): một gói muộn của lần trước sẽ giết chặng của việc KẾ. Mọi kết cục — kể cả ngoại lệ — đều thành MỘT gói
//      `pageData` (kind=productShop) kèm `token`; C# lọc gói lạc lượt theo token.
//
//  (2) CHỈ ĐỌC. KHÔNG điều hướng, KHÔNG bấm, KHÔNG gắn debugger, KHÔNG có request nào ngoài GET tới đúng origin Seller Centre. Có test khoá (không POST, không tên hàm ghi).
//
//  (3) Có HẠN (request 30 giây; cả lệnh = hạn nội bộ) và huỷ được: quá hạn ⇒ abort request đang chạy, không gọi thêm.
// ══════════════════════════════════════════════════════════════════════════════════════════════════════════
//
// Gói gửi về C# (kèm `token`, đúng MỘT gói):
//   {action:"pageData", kind:"productShop",  token, data:{ok:true, shopId, shopName} | {ok:false, loai, error}}
//   {action:"progress", message}
// `loai` ∈ LOAI_LOI_DONG_BO. Lệnh bị huỷ / bị thay thế thì IM LẶNG (C# đã bỏ chặng đó).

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
 *  · bienChoTrangMs: biên cộng vào hạn cho SW chờ kết quả `executeScript` (hàm trong trang tự abort đúng hạn; biên này chỉ để cứu ca trang treo cứng).
 */
export const HAN_DONG_BO = {
  motYeuCauMs: 30_000,
  docShopMs: 30_000,
  bienChoTrangMs: 15_000,
  huyTrongTrangMs: 5_000,
};

/**
 * Mọi `loai` của gói lỗi (khớp OrdersBridgeChannel/DongBoSanPham.CacLoaiLoi bên C# — có test khoá hai phía: DongBoSanPhamLuatTests.CacLoaiLoi_KhopBanExtension).
 * Từ 10/12/2026 bước này chỉ còn phục vụ "Mở shop" + xác minh shop trước khi xoá bản nháp (đồng bộ SP đã bỏ khỏi check đơn): phía C# `DongBoSanPham.PhanTichShop` chuẩn hoá `loai` về danh sách này
 * (loại lạ ⇒ "khac"); các hàm phân nhóm cũ (`LaLoiTatVongNgay` / `LaLoiLapThiTatVong`) đã bị xoá cùng vòng đồng bộ SP. (`con-tro` giữ trong danh sách cho khớp C#; không còn lệnh nào sinh ra nó.)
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
      send({ action: "progress", message: "Đọc shop: " + String(msg.text || "").slice(0, 300) });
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
// Chỉ GET (fetchJson dưới đây không có method nào khác). Đọc đúng `shop_info`.
async function pageChayDongBoSanPham(token, cds, shopUserId, maxMs, motYeuCauMs, nhipTienDo) {
  const urlHienTai = () => { try { return String(globalThis.location && globalThis.location.href || ""); } catch (_) { return ""; } };
  const loi = (them) => Object.assign({ ok: false, urlCuoi: urlHienTai() }, them);
  const core = globalThis.__shopeeSellerSyncCore;
  if (!core) return loi({ error: "chưa nạp được seller-sync-core.js vào trang" });

  const kho = (globalThis.__odDongBoSp = globalThis.__odDongBoSp || { hienTai: null });
  const ctl = new AbortController();
  const dang = { token, ctl, huy: false };
  kho.hienTai = dang;   // lệnh mới thay lệnh cũ (huyLuotHienTai) tìm lệnh cũ theo ô này
  let quaGio = false;
  const timerTong = setTimeout(() => { quaGio = true; ctl.abort(); }, maxMs);
  const ghi = { httpStatus: null, chuyenTrang: null, soYeuCau: 0, chanBot: false, dangNhap: false };
  const baoTienDo = (text) => {
    try { if (globalThis.chrome && chrome.runtime && chrome.runtime.sendMessage) chrome.runtime.sendMessage({ type: "od-dong-bo-sp-tien-do", token, text }, () => { void (chrome.runtime && chrome.runtime.lastError); }); } catch (_) { /* không có đường báo — thôi */ }
  };
  const REDIRECT_RE = /\/(verify|login|signin)(\/|\?|$)/i;
  const isObj = (v) => v !== null && typeof v === "object" && !Array.isArray(v);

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

  try {
    const s = await core.readShopInfo(fetchJson, cds);
    return { ok: true, shop: { shopId: s.shopId, name: s.name } };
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
 * Khung của lệnh đọc: kiểm token → chuẩn bị tab → chạy hàm trong trang với hạn → đổi kết quả thành MỘT gói `pageData` kind. KHÔNG ném, KHÔNG gửi `error`.
 * `dungKq(r)` đổi `r` (kết quả hàm trong trang, đã `ok`) thành `{data}` của gói thành công, hoặc `{loi:[loai, msg]}`.
 */
async function chayMotViec(cmd, kind, hanMs, dungKq, tenLenh) {
  const token = cmd && typeof cmd.token === "string" ? cmd.token : "";
  if (!token) {
    send({ action: "progress", message: "Đọc shop: lệnh " + tenLenh + " thiếu token — bỏ (C# luôn gửi token)." });
    return;
  }
  const dang = await batDauLuot(token);
  try {
    const t = await chuanBiTrang(token, kind, dang);
    if (!t) return;
    let r;
    try {
      r = await chayTrongTrang(t.tabId, pageChayDongBoSanPham,
        [token, t.cds, t.shopUserId, hanMs, HAN_DONG_BO.motYeuCauMs, NHIP_TIEN_DO_YEU_CAU],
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
      const loai = phanLoaiLoiDongBo(r);
      if (loai === "huy") return;   // C# đã huỷ — im lặng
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
  await chayMotViec(cmd, "productShop", HAN_DONG_BO.docShopMs, (r) => {
    const s = r.shop;
    if (!s || !Number.isSafeInteger(s.shopId) || s.shopId <= 0) return { loi: ["khac", "shop_info thiếu shop_id"] };
    return { data: { ok: true, shopId: s.shopId, shopName: s.name == null ? null : String(s.name) } };
  }, "đọc shop_info");
}

/** Huỷ lệnh đang chạy (bất kể token) — dùng khi lệnh mới thay chỗ. */
async function huyLuotHienTai() {
  const l = luot;
  if (!l) return;
  l.daHuy = true;
  if (l.tabId != null) await chayTrongTrang(l.tabId, pageHuyDongBoSanPham, [l.token], HAN_DONG_BO.huyTrongTrangMs).catch(() => {});
}
