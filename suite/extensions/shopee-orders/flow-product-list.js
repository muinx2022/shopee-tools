// "Mở shop để xoá": chuyển tab shop sang danh sách SP đang bán kèm cờ hash cho extension seller-sync (Product Man).
//
// Từ 09/12/2026 check đơn KHÔNG còn tự xoá SP (đã bỏ lệnh `deleteLiveItems` và đường POST xoá ở file này — plans/2026-12-09-xoa-sp-chuyen-sang-cua-so-xem.md): việc xoá chỉ làm ở cửa sổ xem
// riêng, do extension seller-sync hiện nút "Xoá các SP đã chọn" + nút "Xác nhận". Còn lại ở đây CHỈ một việc điều hướng: `openProductList` (app "Mở shop để xoá" gửi sau khi mở đúng shop).

import { send, orderTabIdStrict, LOI_MAT_TAB_SHOP } from "./core.js";
import { phanLoaiUrlTab } from "./flow-product-sync.js";

/** URL CỐ ĐỊNH (không nhận từ C#): danh sách SP đang bán + cờ hash mà extension seller-sync (Product Man) hiểu là "tự đọc yêu cầu xoá và mở sẵn bảng xác nhận xoá". */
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
