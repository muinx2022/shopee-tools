// XOÁ SP ĐANG BÁN theo yêu cầu đã được người dùng gõ xác nhận số lượng ở Product Man (plans: check đơn tự xoá SP khi ghé shop).
//
// KHÁC HẲN flow-product-sync.js (CHỈ ĐỌC, có test khoá "không POST"): file này là đường GHI duy nhất của extension Đơn hàng cho SP, nên được tách riêng và gài chặt:
//  · MỘT lệnh = MỘT POST. Danh sách id (≤ 20, số nguyên dương, không trùng) do C# quyết — C# đã đối chiếu yêu cầu của Hub, số đã gõ và danh sách đang bán trên Shopee. Extension KHÔNG biết Hub, không
//    giữ token Hub (token không bao giờ vào trình duyệt).
//  · URL CỐ ĐỊNH: https://banhang.shopee.vn/api/v3/product/delete_product/?version=3.1.0&SPC_CDS=…&SPC_CDS_VER=2 ; body CHỈ { product_id_list: [ids] } (cùng lớp chặn của page-bridge.js bên seller-sync).
//  · POST phải chạy ở world MAIN của trang (window.fetch của TRANG đã được SDK Shopee gắn header chống bot Af-Ac-Enc-Sz-Token). Hàm chạy trong trang (`pageXoaSpLive`) TỰ CHỨA, chỉ nhận mảng id + cds.
//  · Không điều hướng, không bấm, không debugger. Tab phải là tab shop đang mở của check đơn và đang ở banhang.shopee.vn (không /verify, không /login).
//  · KHÔNG BAO GIỜ gửi gói `{action:"error"}` (fault chặng của shop kế — xem flow-product-sync.js): mọi kết cục là MỘT gói `pageData kind:"productDelete"` kèm `token`.
//
// Lệnh:  {action:"deleteLiveItems", token, ids:[…]}
// Gói:   {action:"pageData", kind:"productDelete", token, data:{ok:false, loai, error}}                      — CHƯA gửi POST (tab sai / thiếu cookie / id sai): chắc chắn chưa xoá
//        {action:"pageData", kind:"productDelete", token, data:{ok:true, ketCuc:"ok"|"tu-choi"|"khong-ro", status, ly_do}}
//          mot-phan = HTTP 200 + code/error === 0 kèm danh sách id LỖI mà MỌI phần tử đều đọc được thành id nguyên dương (thêm `loi_ids`): C# coi id lỗi là chưa xoá, id còn lại trong lô là đã xoá (chỉ khi mọi id lỗi thuộc lô).
//          ok = HTTP 200 + code/error === 0 và không có danh sách lỗi theo id; tu-choi = Shopee TỪ CHỐI RÕ (200 + code/error là số ≠ 0, hoặc 403 / 429): chắc chắn chưa xoá;
//          khong-ro = đã gửi nhưng không kết luận được (mạng rớt giữa chừng, 5xx, không phải JSON…): lô CÓ THỂ đã xoá — C# đọc lại danh sách để biết.

import { send, orderTabIdStrict, LOI_MAT_TAB_SHOP } from "./core.js";
import { phanLoaiUrlTab } from "./flow-product-sync.js";

const BANHANG_GOC = "https://banhang.shopee.vn";
/** Lô tối đa mỗi lệnh (khớp LIMITS.deleteBatch của lõi seller-sync); C# gửi ≤ chừng này. */
export const TRAN_ID_MOI_LENH = 20;
/** Hạn cả lệnh (fetch trong trang tự abort đúng hạn). */
export const HAN_XOA = { fetchMs: 60_000, bienChoSwMs: 5_000 };

let dangChay = null;

function traKetQua(token, data) {
  if (!dangChay || dangChay.token !== token) return;
  send({ action: "pageData", kind: "productDelete", token, data });
}

/** PURE — kiểm danh sách id của lệnh: mảng 1..TRAN_ID_MOI_LENH số nguyên dương an toàn, không trùng. Trả mảng chuẩn hoá hoặc null. */
export function chuanHoaIdXoa(ids) {
  if (!Array.isArray(ids) || ids.length === 0 || ids.length > TRAN_ID_MOI_LENH) return null;
  const out = [];
  const seen = new Set();
  for (const v of ids) {
    if (typeof v !== "number" || !Number.isSafeInteger(v) || v <= 0 || seen.has(v)) return null;
    seen.add(v);
    out.push(v);
  }
  return out;
}

/** PURE — URL xoá (cố định) từ cookie SPC_CDS. */
export function urlXoaSp(cds) {
  return `${BANHANG_GOC}/api/v3/product/delete_product/?version=3.1.0&SPC_CDS=${encodeURIComponent(cds)}&SPC_CDS_VER=2`;
}

/** PURE — danh sách phần tử lỗi → mảng id nguyên dương không trùng, hoặc null nếu CÓ phần tử không đọc được / trùng. */
function idLoiTuDanhSach(arr) {
  const out = [];
  for (const e of arr) {
    const v = typeof e === "number" ? e : e !== null && typeof e === "object" ? (e.item_id ?? e.product_id ?? e.id) : undefined;
    if (typeof v !== "number" || !Number.isSafeInteger(v) || v <= 0 || out.includes(v)) return null;
    out.push(v);
  }
  return out;
}

/**
 * PURE — đổi phản hồi của API xoá thành kết cục (cùng luật `deleteLiveOutcome` của lõi seller-sync): HTTP 200 + `code`/`error` === 0 và không có danh sách lỗi theo id ⇒ ok;
 * 429 / 403 / (200 + code|error là số ≠ 0) ⇒ tu-choi (chắc chắn chưa xoá); còn lại ⇒ khong-ro (có thể đã xoá).
 */
export function phanLoaiPhanHoiXoa(status, json) {
  if (status === 429) return { ketCuc: "tu-choi", lyDo: "Shopee giới hạn tần suất (429)" };
  if (status === 403) return { ketCuc: "tu-choi", lyDo: "Shopee chặn lệnh (403)" };
  if (status !== 200) return { ketCuc: "khong-ro", lyDo: "HTTP " + status };
  if (json === null || typeof json !== "object" || Array.isArray(json)) return { ketCuc: "khong-ro", lyDo: "response không phải JSON object" };
  const has = (v) => v !== undefined && v !== null && v !== "";
  const soKhong0 = (v) => typeof v === "number" && Number.isFinite(v) && v !== 0;
  if (soKhong0(json.code) || soKhong0(json.error)) {
    return { ketCuc: "tu-choi", lyDo: "code=" + String(json.code ?? json.error) + (typeof json.message === "string" ? " (" + json.message.slice(0, 120) + ")" : "") };
  }
  const data = json.data !== null && typeof json.data === "object" ? json.data : {};
  for (const holder of [json, data]) {
    for (const k of ["failed_ids", "fail_ids", "failed_list", "fail_list", "failed", "failures", "errors", "error_list", "error_ids"]) {
      if (Array.isArray(holder[k]) && holder[k].length > 0) {
        // Bảo thủ: chỉ "mot-phan" khi code/error === 0 TƯỜNG MINH và MỌI phần tử đọc được thành id (số nguyên dương, hoặc object có item_id / product_id / id như vậy). Không thì khong-ro (cả lô có thể đã xoá).
        const ids = idLoiTuDanhSach(holder[k]);
        if ((json.code === 0 || json.error === 0) && ids) return { ketCuc: "mot-phan", lyDo: "response có danh sách lỗi theo id", loiIds: ids };
        return { ketCuc: "khong-ro", lyDo: "response có danh sách lỗi theo id" };
      }
    }
  }
  if (json.code === 0 || json.error === 0) return { ketCuc: "ok", lyDo: "" };
  return { ketCuc: "khong-ro", lyDo: "response không có code === 0 hoặc error === 0" };
}

async function docCookie(ten) {
  try {
    if (!chrome.cookies) return "";
    const c = await chrome.cookies.get({ url: BANHANG_GOC, name: ten });
    return (c && c.value) || "";
  } catch (_) { return ""; }
}

/**
 * Chạy TRONG TRANG (world MAIN) — ⚠ TỰ CHỨA (chrome.scripting serialize độc lập). Gửi đúng MỘT POST tới API xoá bằng window.fetch của trang.
 * Trả { sent, status, json, error } — `sent=false` khi chưa gọi fetch (body sai).
 */
async function pageXoaSpLive(url, ids, hanMs) {
  if (typeof url !== "string" || !url.startsWith("https://banhang.shopee.vn/api/v3/product/delete_product/?")) return { sent: false, error: "URL ngoài API xoá SP" };
  if (!Array.isArray(ids) || ids.length === 0 || ids.length > 100 || ids.some((i) => typeof i !== "number" || !Number.isSafeInteger(i) || i <= 0)) {
    return { sent: false, error: "body xoá SP không hợp lệ" };
  }
  const headers = { "Content-Type": "application/json;charset=UTF-8", "caller-source": "local_pc", locale: "vi" };
  for (const k of ["sc-fe-session", "sc-fe-ver"]) {
    try {
      const v = window.localStorage?.getItem(k) ?? window.sessionStorage?.getItem(k);
      if (typeof v === "string" && v && v.length <= 2048 && !/[\r\n]/.test(v)) headers[k] = v;
    } catch (_) { /* không đọc được storage */ }
  }
  const ctl = new AbortController();
  const timer = setTimeout(() => ctl.abort(), hanMs);
  try {
    const res = await window.fetch(url, { method: "POST", credentials: "include", headers, body: JSON.stringify({ product_id_list: ids }), signal: ctl.signal });
    let json = null;
    try { json = await res.json(); } catch (_) { json = null; }
    return { sent: true, status: res.status, json };
  } catch (e) {
    return { sent: true, status: 0, json: null, error: String((e && e.message) || e) };
  } finally {
    clearTimeout(timer);
  }
}

/** `{action:"deleteLiveItems", token, ids}` — xem đầu file. KHÔNG ném, KHÔNG gửi `error`. */
export async function doDeleteLiveItems(cmd) {
  const token = cmd && typeof cmd.token === "string" ? cmd.token : "";
  if (!token) {
    send({ action: "progress", message: "Xoá SP: lệnh deleteLiveItems thiếu token — bỏ (C# luôn gửi token)." });
    return;
  }
  const dang = { token };
  dangChay = dang;
  const loi = (loai, error) => traKetQua(token, { ok: false, loai, error });
  try {
    const ids = chuanHoaIdXoa(cmd.ids);
    if (!ids) { loi("khac", "danh sách id xoá không hợp lệ (1.." + TRAN_ID_MOI_LENH + " số nguyên dương, không trùng)"); return; }

    const tabId = orderTabIdStrict();
    if (tabId == null) { loi("mat-tab", LOI_MAT_TAB_SHOP); return; }
    let tab = null;
    try { tab = await chrome.tabs.get(tabId); } catch (_) { /* tab không còn */ }
    const urlTab = tab ? (tab.url || tab.pendingUrl || "") : "";
    const loaiTab = tab ? phanLoaiUrlTab(urlTab) : "mat-tab";
    if (loaiTab) { loi(loaiTab, loaiTab === "mat-tab" ? LOI_MAT_TAB_SHOP : "tab đang ở " + String(urlTab).split("?")[0] + " — không xoá"); return; }
    const cds = await docCookie("SPC_CDS");
    if (!cds) { loi("dang-nhap", "không đọc được cookie SPC_CDS — chưa đăng nhập Seller Centre?"); return; }

    let r;
    let timer = null;
    try {
      const hetGio = new Promise((_, tu) => { timer = setTimeout(() => tu(new Error("QUA_GIO_SW")), HAN_XOA.fetchMs + HAN_XOA.bienChoSwMs); });
      const kq = await Promise.race([
        chrome.scripting.executeScript({ target: { tabId }, world: "MAIN", func: pageXoaSpLive, args: [urlXoaSp(cds), ids, HAN_XOA.fetchMs] }),
        hetGio,
      ]);
      r = kq && kq[0] ? kq[0].result : undefined;
    } catch (e) {
      const msg = String((e && e.message) || e);
      // Đã (có thể) gửi POST mà không biết kết quả ⇒ khong-ro (KHÔNG phải "chưa xoá").
      traKetQua(token, { ok: true, ketCuc: "khong-ro", status: 0, ly_do: msg === "QUA_GIO_SW" ? "trang không trả lời" : msg.slice(0, 300) });
      return;
    } finally {
      if (timer) clearTimeout(timer);
    }
    if (!r || typeof r !== "object") { traKetQua(token, { ok: true, ketCuc: "khong-ro", status: 0, ly_do: "trang không trả kết quả" }); return; }
    if (!r.sent) { loi("khac", String(r.error || "không gửi được")); return; }
    if (r.status === 0) { traKetQua(token, { ok: true, ketCuc: "khong-ro", status: 0, ly_do: String(r.error || "lỗi mạng").slice(0, 300) }); return; }
    const p = phanLoaiPhanHoiXoa(r.status, r.json);
    traKetQua(token, { ok: true, ketCuc: p.ketCuc, status: r.status, ly_do: p.lyDo, ...(p.loiIds ? { loi_ids: p.loiIds } : {}) });
  } catch (e) {
    traKetQua(token, { ok: true, ketCuc: "khong-ro", status: 0, ly_do: String((e && e.message) || e).slice(0, 300) });
  } finally {
    if (dangChay === dang) dangChay = null;
  }
}

// ── "Mở shop để xoá": chuyển tab shop sang danh sách SP đang bán kèm cờ ───────────────────────────────────────────────
/** URL CỐ ĐỊNH (không nhận từ C#): danh sách SP đang bán + cờ hash mà extension seller-sync (Product Man) hiểu là "tự đọc yêu cầu xoá và mở sẵn bảng gõ số lượng". */
export const URL_DANH_SACH_SP_XOA = "https://banhang.shopee.vn/portal/product/list/live/all#shopee-tools=xoa-sp";

/**
 * `{action:"openProductList"}` — điều hướng tab shop hiện tại (CHỈ khi nó đang ở banhang.shopee.vn, không /verify, không /login) tới <see cref="URL_DANH_SACH_SP_XOA"/>. Không trả lời gói nào
 * (C# gửi rồi đợi vài giây); KHÔNG BAO GIỜ gửi `error` — chỉ `progress` mô tả điều đã làm / không làm được.
 */
export async function doOpenProductList() {
  try {
    const tabId = orderTabIdStrict();
    if (tabId == null) { send({ action: "progress", message: "Mở danh sách SP: " + LOI_MAT_TAB_SHOP }); return; }
    let tab = null;
    try { tab = await chrome.tabs.get(tabId); } catch (_) { /* tab không còn */ }
    const urlTab = tab ? (tab.url || tab.pendingUrl || "") : "";
    const loai = tab ? phanLoaiUrlTab(urlTab) : "mat-tab";
    if (loai) { send({ action: "progress", message: "Mở danh sách SP: tab không ở Seller Centre đã đăng nhập (" + loai + ") — không chuyển trang." }); return; }
    await chrome.tabs.update(tabId, { url: URL_DANH_SACH_SP_XOA });
    send({ action: "progress", message: "Mở danh sách SP: đã chuyển tab shop sang danh sách SP đang bán." });
  } catch (e) {
    send({ action: "progress", message: "Mở danh sách SP lỗi: " + String((e && e.message) || e).slice(0, 200) });
  }
}
