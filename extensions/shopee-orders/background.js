// Service worker — CẦU NỐI extension↔C# cho module Đơn hàng (Seller Centre slice).
//
// PIVOT GĐ2: ĐĂNG NHẬP subaccount + SSO nay do C# làm bằng Playwright/CDP (subaccount + /portal/shop KHÔNG bị
// captcha nên an toàn). Extension chỉ còn lo phần Seller Centre né captcha: đọc danh sách shop → mở "Chi tiết"
// bằng TRUSTED CLICK (chrome.debugger) → đọc "Chờ Lấy Hàng". Trình duyệt sạch mở thẳng /portal/shop (đã đăng
// nhập nhờ hồ sơ). KHÔNG mở --remote-debugging-port.
//
// Kênh lệnh/dữ liệu: WebSocket tới ws://localhost:<port> (C# chạy OrdersWebSocketServer). Cổng: hash #_od_ws=<port>
// nếu còn, không thì DEFAULT_PORT cố định; content.js gửi 'wake' đánh thức SW + nối cầu.
//
// Protocol:
//   C#  -> ext:  {action:"readShopList"} | {action:"openShopDetail", shopId} | {action:"readToShip"}
//                {action:"gotoSellerHome", waitMs}                                 (CHỈ tài khoản "vào thẳng banhang": đứng chờ người dùng
//                                                                                   TỰ đăng nhập tới waitMs, dò API shop_info; vào được → atSellerCentre)
//                readShopList / openShopDetail / closeShopTab kèm `direct:true` = kiểu "vào thẳng": đọc shop từ shop_info,
//                  KHÔNG bấm "Chi tiết", KHÔNG đóng tab (điều hướng về banhang.shopee.vn). Không có cờ = lối subaccount cũ.
//                  closeShopTab direct kèm `shopId` (shop đang chạy): về trang chủ đọc lại shop_info, KHÁC thì gửi `error`.
//   ext -> C#:   {action:"loginWait", reason, url}                                (chờ đăng nhập tay: lý do shop_info chưa ok — chỉ để câu lỗi cuối)
//                {action:"redownloadSlip", orderSn}                               (tải lại phiếu 1 đơn)
//                {action:"readReturnRequests"}                                    (bước CUỐI: trang trả hàng, TRANG ĐẦU)
//                {action:"readReturnRequestsMore", maxPages}                       (lật thêm trang trên trang đang mở)
//                {action:"detachDebugger"}                                         (nhả banner gỡ lỗi — KHÔNG trả lời; nhả cả tab picker lẫn tab shop)
//                {action:"highlightShopRow", rowKey}                               ("Mở shop": về picker, cuộn tới dòng rowKey + tô sáng bằng CSS; trả `pageData` kind=shopHighlighted)
//                {action:"dumpKm"}                                                 (PHA 1 KM: dò DOM form tạo CT, TẠM)
//                {action:"chayKm", thamSo:{…}, token}                              ("KM của Shop": tạo CT thật cho shop đang mở)
//                {action:"readSyncShop", token}                                     ("Mở shop" / xác minh shop trước khi xoá nháp: chỉ đọc `shop_info` của shop đang mở; trả `pageData` kind=productShop)
//                {action:"openProductList"}                                          ("Mở shop để xoá": chuyển tab shop sang danh sách SP đang bán + cờ #shopee-tools=xoa-sp cho extension Product Man — KHÔNG trả lời; việc xoá do extension đó làm ở cửa sổ xem)
//                {action:"sellerApp", token, viec:"sync"|"video"|"deleteDrafts"|"deleteLive", khoa, shopId?}      ("Tự động Product Man": nhờ extension Product Man trong CỬA SỔ XEM chạy Đồng bộ SP / gắn video / xoá bản nháp cho shop đang mở qua window.postMessage có khoá — xem flow-seller-app.js)
//                {action:"sellerAppStop", token, viec?, khoa?}                       (huỷ lượt sellerApp: dừng hỏi + videoStop — KHÔNG trả lời)
//                {action:"dumpFlashSale", shop:{viTri,shopId,ten}}                   ("Flash Sale Của Shop": DÒ DOM, CHỈ ĐỌC — không tạo gì)
//                {action:"chayFlashSale", thamSo:{ngay,thang,nam,soKhungToiDa}, token}  ("Flash Sale Của Shop": TẠO THẬT mọi khung của NGÀY ĐÍCH)
//   ext -> C#:   {action:"ready"}
//                {action:"shopOpened"}                                            (openShopDetail xong)
//                {action:"pageData", kind:"shopList", data:<json-array-string>}
//                {action:"pageData", kind:"shopHighlighted", data:{ok, reason?}}      (highlightShopRow xong — KHÔNG BAO GIỜ gửi `error` cho lệnh này)
//                {action:"pageData", kind:"toShip",   data:<raw-item-title-string>}
//                {action:"pageData", kind:"returns",  data:<json {soYeuCauText,sortApplied,tabTraHang,list}>}
//                {action:"pageData", kind:"kmKetQua", token, data:<json {soSanPham,daTao,boQua,canhBao,buocHong,buoc}>}
//                {action:"pageData", kind:"flashDump", data:<json {anSo,buoc}>}      (lượt dò Flash Sale — CHỈ ĐỌC)
//                {action:"pageData", kind:"productShop", token, data:{ok, shopId?, shopName?, loai?, error?}}   (⚠ KHÔNG BAO GIỜ gửi `error` cho lệnh này)
//                {action:"pageData", kind:"sellerAppTienDo", token, data:{text}}      ("Quản lý SP": tiến độ, chỉ khi chữ đổi / mỗi 60s)
//                {action:"pageData", kind:"sellerAppKetQua", token, data:{ok, viec, tomTat, loai?}}   (ĐÚNG MỘT gói; ⚠ KHÔNG BAO GIỜ gửi `error` cho lệnh này — xem flow-seller-app.js)
//                {action:"pageData", kind:"flashKetQua", token, data:<json {soSanPham,daTao,boQua,canhBao,ngayMaiKhongDo,buocHong,buoc}>}
//                {action:"slipRedownloaded", orderSn, slipBase64}                 (base64 "" = không lấy được)
//                {action:"progress", message}                                     (chỉ để log)
//                {action:"captcha",  message}                                     (rơi vào trang /verify)
//                {action:"error",    message}
//
// Sau đợt tách 2026-08-06 file này CHỈ còn wiring: import module + đăng ký listener + dispatch handleCommand.
//   core.js               state chung (ctx) + cầu WS + ensureListTab/orderTabIdStrict
//   constants.js          URL Seller Centre / trần quét / regex nhãn
//   exec.js               execInTab + pageInstallHelpers (bơm hàm vào tab, world MAIN)
//   page-funcs.js         hàm page* thuần DOM (picker shop, đơn, modal, phiếu, địa chỉ) + _na/_provCore
//   page-funcs-returns.js hàm page* của trang Trả hàng/Hoàn tiền/Hủy
//   flow-shop.js          gotoSellerCentre / readShopList / openShopDetail / readToShip / closeShopTab
//   flow-km.js            "KM của Shop": chayKm (luồng thật, pha 3) + dumpKm (nút dò của pha 1, cùng chuỗi bước)
//   flow-flashsale.js     "Flash Sale Của Shop": chayFlashSale (luồng THẬT) + dumpFlashSale (lượt DÒ, CHỈ ĐỌC)
//   flow-product-sync.js  readSyncShop (CHỈ ĐỌC `shop_info`, cho "Mở shop"; đồng bộ SP đọc dần đã bỏ 10/12/2026; lõi = shared/seller-sync-core.js)
//   flow-seller-app.js    "Quản lý SP": sellerApp / sellerAppStop (ống nối app ↔ Product Man qua window.postMessage có khoá, chỉ cửa sổ xem)
//   flow-product-list.js  "Mở shop để xoá": openProductList (chỉ điều hướng tab shop sang danh sách SP đang bán; check đơn KHÔNG còn tự xoá SP)
//   flow-orders.js        syncOrders / syncOrderFinals / prepareNextOrder / redownloadSlip
//   flow-address.js       setPickupAddress / setPickupAddressToOther
//   flow-returns.js       readReturnRequests

import { bridge, ctx, send, setCommandHandler } from "./core.js";
import { gotoSellerCentre, gotoSellerHome, doReadShopList, openShopDetail, doReadToShip, doCloseShopTab, doCloseWorkerShopTabs, doDetachDebugger, doHighlightShopRow } from "./flow-shop.js";
import { doSyncOrders, doSyncOrderFinals, doPrepareNextOrder, doRedownloadSlip } from "./flow-orders.js";
import { doSetPickupAddress, doSetPickupAddressToOther } from "./flow-address.js";
import { doReadReturnRequests, doReadReturnRequestsMore } from "./flow-returns.js";
import { doReadProductCount } from "./flow-product.js";
import { doDumpKm, doChayKm } from "./flow-km.js";
import { doDumpCombo, doChayCombo } from "./flow-combo.js";
import { doDumpFlashSale, doChayFlashSale } from "./flow-flashsale.js";
import { doReadSyncShop } from "./flow-product-sync.js";
import { doOpenProductList } from "./flow-product-list.js";
import { doSellerApp, doSellerAppStop } from "./flow-seller-app.js";
import { doUploadProducts, doUploadProductsStop, doDownloadMassTemplate, doDownloadMassTemplateStop } from "./flow-upload-products.js";

// ---- Xử lý lệnh từ C# -----------------------------------------------------

let khoiPhucXongPromise = null;

export async function handleCommand(cmd) {
  if (!cmd || !cmd.action) return;
  if (cmd.action !== "ping" && cmd.action !== "start" && khoiPhucXongPromise) {
    try { await khoiPhucXongPromise; } catch (e) {}
  }

  switch (cmd.action) {
    case "gotoSellerCentre": await gotoSellerCentre(); return;
    // `direct:true` = tài khoản "vào thẳng banhang" (không subaccount/picker) — cờ đi KÈM TỪNG LỆNH, C# gửi.
    case "gotoSellerHome":   await gotoSellerHome(Number(cmd.waitMs) || 0); return;
    case "readShopList":     await doReadShopList(cmd.direct === true); return;
    case "openShopDetail":   await openShopDetail(String(cmd.shopId || "").replace(/'/g, ""), cmd.direct === true); return;
    case "readToShip":       await doReadToShip(); return;
    case "syncOrders":       await doSyncOrders(); return;
    case "syncOrderFinals":  await doSyncOrderFinals(cmd.orders || []); return;
    case "setPickupAddress": await doSetPickupAddress(String(cmd.province || "")); return;
    case "setPickupAddressToOther": await doSetPickupAddressToOther(); return;
    case "prepareNextOrder": await doPrepareNextOrder(); return;
    case "redownloadSlip":   await doRedownloadSlip(String(cmd.orderSn || "")); return;
    case "readReturnRequests": await doReadReturnRequests(); return;
    case "readReturnRequestsMore": await doReadReturnRequestsMore(Number(cmd.maxPages) || 0); return;
    case "readProductCount": await doReadProductCount(); return;
    case "closeShopTab":     await doCloseShopTab(cmd.direct === true, String(cmd.shopId || "")); return;
    case "closeWorkerShopTabs": await doCloseWorkerShopTabs(cmd); return;
    case "detachDebugger":   await doDetachDebugger(); return;
    // "Mở shop" (Product Man nhờ app check đơn): tô sáng dòng shop trên picker khi app không bấm được "Chi tiết". Trả pageData shopHighlighted {ok}.
    case "highlightShopRow": await doHighlightShopRow(String(cmd.rowKey || "")); return;
    case "dumpKm":           await doDumpKm(); return;
    // ⚠ `cmd`, KHÔNG phải `msg`: tham số của hàm này tên là `cmd`. Bản 19/08/2026 đọc tham số qua biến `msg`
    // (không tồn tại trong scope) ⇒ ReferenceError ở MỌI lệnh chayKm, tức nút "Chạy chương trình" chưa từng
    // chạy nổi một lần.
    // `token` đi kèm để C# loại gói kết quả LẠC LƯỢT (xem OrdersBridgeChannel.ArmKmChay).
    case "chayKm":           await doChayKm(cmd.thamSo, cmd.token); return;
    case "dumpCombo":        await doDumpCombo(); return;
    // "Combo Khuyến Mãi" — chương trình thứ HAI. ⚠ ĐỌC LẠI CẢNH BÁO `cmd` vs `msg` ngay phía trên trước khi
    // sửa dòng này: cùng cái bẫy, và ở đây nó còn đắt hơn (lượt combo chạy 6h SÁNG, mỗi shop treo 900s).
    case "chayCombo":        await doChayCombo(cmd.thamSo, cmd.token); return;
    // "Flash Sale Của Shop" — lượt DÒ DOM, CHỈ ĐỌC. Khác `dumpKm`/`dumpCombo` ở chỗ nó KHÔNG tạo chương trình
    // nào (xem khối ràng buộc đầu `flow-flashsale.js`) — nó đi hàm RIÊNG với luồng thật ngay dưới.
    case "dumpFlashSale":    await doDumpFlashSale(cmd.shop); return;
    // "Flash Sale Của Shop" — LUỒNG THẬT (28/08/2026). ⚠ ĐỌC LẠI CẢNH BÁO `cmd` vs `msg` ở nhánh `chayKm`
    // phía trên TRƯỚC khi sửa dòng này: cùng cái bẫy, và ở đây nó đắt nhất trong ba luồng — từ 01/09/2026 lượt
    // Flash chạy thành nhiều GÓI NHỎ rải CẢ NGÀY (mỗi gói chiếm một khe nghỉ của check đơn, shop mới thôi bắt
    // đầu sau 22:15), mỗi shop tới 8 lần bấm Tạo, và thiếu nhánh này thì mỗi shop treo trọn `ChoChang.FlashChay`.
    case "chayFlashSale":    await doChayFlashSale(cmd.thamSo, cmd.token); return;
    // "Mở shop" — CHỈ ĐỌC `shop_info`. Hàm KHÔNG BAO GIỜ ném (mọi lỗi thành gói pageData kèm loai) vì ném ở đây là
    // `error` bay lên C# và fault chặng của việc KẾ.
    case "readSyncShop":       await doReadSyncShop(cmd); return;
    case "openProductList":    await doOpenProductList(); return;
    // "Quản lý SP" (app nhờ extension Product Man trong cửa sổ xem chạy Đồng bộ SP / gắn video cho shop đang mở). Hai hàm KHÔNG BAO GIỜ ném và KHÔNG gửi `error` (kết cục là MỘT gói pageData sellerAppKetQua);
    // lệnh chạy rất lâu (gắn video nhiều giờ) nên handler KHÔNG được chặn `sellerAppStop` — nhiều lệnh chạy chen nhau.
    case "sellerApp":          await doSellerApp(cmd); return;
    case "sellerAppStop":      await doSellerAppStop(cmd); return;
    // "Upload sản phẩm" (Tự động Product Man): mở Đăng Hàng Loạt → tab Đăng lên → chọn từng file .xlsx (tối đa 5 file xử lý song song, chờ tất cả xong).
    // Không chặn uploadProductsStop (cùng nguyên tắc sellerApp).
    case "uploadProducts":           await doUploadProducts(cmd); return;
    case "uploadProductsStop":       await doUploadProductsStop(cmd); return;
    // "Tải bản mẫu nâng cao" (bước 1 của Auto Upload): vào /portal/product-mass/import/download → Bản mẫu nâng cao → chọn ngành cấp 1 → Tải về.
    case "downloadMassTemplate":     await doDownloadMassTemplate(cmd); return;
    case "downloadMassTemplateStop": await doDownloadMassTemplateStop(cmd); return;

    // ⚠ LƯỚI CHO MỌI LỆNH TƯƠNG LAI — ĐỪNG XOÁ, kể cả khi mọi lệnh hiện có đều đã đăng ký.
    //
    // Trước 25/08/2026 `switch` này KHÔNG có `default`: action không khớp case nào thì hàm return IM LẶNG, C#
    // chờ hết hạn chặng (`ChoChang.KmChay` = 900s) rồi mới kết luận HỎNG. Đó chính là cơ chế biến "quên đăng ký
    // một lệnh" thành ca NẶNG-1 của `plans/2026-08-25-combo-khuyen-mai.md` §5c: hub DỪNG check đơn ở MỌI máy
    // khác → Brave + SSO → ~6–7 shop bị mở thật, mỗi shop treo 15 phút → tới 08:00 hết khung: ~2 tiếng check
    // đơn chết, 0 chương trình được tạo — và LẶP LẠI MỖI SÁNG vì lượt 0 shop không ghi mốc chạy.
    //
    // Trả lời NGAY một gói lỗi đổi lượt treo 15 phút thành một bước ĐỎ tức thì. Gói `error` là đường C# đã có
    // sẵn (`OrdersBridgeChannel` fault đúng chặng đang chờ), nên không cần thêm hợp đồng mới.
    // ⚠ HAI LỆNH DƯỚI ĐÂY LÀ NO-OP CÓ CHỦ ĐÍCH — ĐỪNG XOÁ, và đừng để chúng rơi xuống `default`.
    //
    // Ca thật 13:28:01 ngày 26/08/2026, do CHÍNH nhánh `default` mới thêm gây ra: C# bắn `ping` mỗi 20 giây
    // (`OrdersBridgeChannel.NhipGiuSong`) để giữ service worker MV3 sống. Trước khi có `default`, `ping` rơi
    // khỏi switch và bị bỏ qua IM LẶNG — đúng ý. Sau khi thêm `default`, mỗi nhịp ping thành một gói `error`,
    // mà `error` thì FAULT ĐÚNG CHẶNG ĐANG CHỜ ⇒ shop đầu tiên của lượt combo chết ngay với
    // "Extension báo lỗi: lệnh không nhận diện được: ping", và cứ 20 giây lại giết thêm một bước nữa.
    //
    // Bài học: thêm lưới bắt-lệnh-lạ thì phải LIỆT KÊ TRƯỚC mọi lệnh C# gửi mà extension cố ý không xử lý.
    // Danh sách lấy từ `grep` phía C#: 20 action được gửi, switch này xử lý 18, còn đúng `ping` + `start`.
    case "ping":  return;   // giữ-sống service worker; không cần trả lời, C# không chờ gì
    case "start": return;   // gói mở phiên; mọi việc dựng cầu đã do `core.js` lo

    default:
      send({ action: "error", message: "lệnh không nhận diện được: " + cmd.action });
      return;
  }
}

// Nối handler TRƯỚC khi mở cầu WS (core gọi ngược qua đây thay vì import module flow).
setCommandHandler(handleCommand);

// content.js gửi 'wake' (mọi trang khớp) → đánh thức SW + nối cầu. Không còn phụ thuộc hash sống sót:
// mất hash thì content.js gửi DEFAULT_PORT. listTabId gán tab đầu tiên khớp; ensureListTab(BANHANG_HOSTS) tự
// phân giải lại tab /portal/shop khi chạy lát cắt (login đã do C#/Playwright lo, extension chỉ ở Seller Centre).
// ⚠ content.js gửi 'wake' theo NHỊP 20s (keepalive giữ SW sống qua kỳ nghỉ 3–5' giữa hai shop), nên handler này
// chạy liên tục chứ không chỉ lúc load trang. Vì vậy CHỈ gói `dauTien` (lượt đầu của mỗi lần load trang) mới
// được nhận vai listTabId — để nhịp lặp cũng giành thì tab shop có thể cướp vai tab picker giữa chừng, và mọi
// lệnh cần picker sau đó bắn nhầm tab. Gói không có `dauTien` (bản content.js cũ) vẫn được nhận như trước.
chrome.runtime.onMessage.addListener((msg, sender) => {
  if (msg && msg.type === "wake") {
    const nhanTab = msg.dauTien === undefined || msg.dauTien === true;
    if (nhanTab && ctx.listTabId == null && sender.tab && sender.tab.id != null) ctx.listTabId = sender.tab.id;
    bridge.connect(msg.wsPort);
    try { chrome.storage.session.set({ wsPort: bridge.port, listTabId: ctx.listTabId }); } catch (e) {}
  }
});

// CỔNG BỀN từ content.js ("od-keepalive"): trình duyệt giữ service worker sống chừng nào còn cổng mở, và mỗi
// gói trên cổng lại gia hạn đồng hồ idle. Đây là lưới CHÍNH chống "SW ngủ trong kỳ nghỉ 3–5' giữa hai shop";
// nhịp sendMessage 20s và chrome.alarms là hai lưới sau. Mỗi gói cũng nối lại cầu WS luôn (connect bỏ qua khi
// socket còn sống) — SW vừa được dựng dậy thì đây là đường nối lại nhanh nhất.
try {
  chrome.runtime.onConnect.addListener((port) => {
    if (!port || port.name !== "od-keepalive") { return; }
    port.onMessage.addListener((m) => { bridge.connect(m && m.wsPort ? m.wsPort : undefined); });
    port.onDisconnect.addListener(() => { /* tab đóng/điều hướng — content script bên kia tự mở lại */ });
    bridge.connect();
  });
} catch (e) { /* không dựng được cổng bền → vẫn còn nhịp sendMessage + alarms */ }

// Khôi phục ctx.shopTabId sau khi service worker bị giết — nhưng CHỈ khi tab đó còn sống VÀ còn đứng ở Seller
// Centre. Không validate thì một id cũ (tab đã đóng, hoặc trình duyệt cấp lại id đó cho tab khác) sẽ dẫn các
// lệnh cấp đơn — gồm cả thao tác THẬT như chuẩn bị hàng / đổi địa chỉ lấy hàng — vào một tab lạ. Không hợp lệ
// thì để null: `orderTabIdStrict` sẽ bỏ lượt có báo lỗi, C# cho shop chạy lại từ `openShopDetail`.
//
// Hàm này chạy ASYNC từ storage (lúc SW dựng dậy + mỗi nhịp alarm 30s) nên có thể hoàn tất SAU một ghi chủ
// động vừa chen vào quanh `await chrome.tabs.get`: `doCloseShopTab` vừa ghi null (hoàn tất muộn là HỒI SINH
// id đã đóng) hoặc `openShopDetail` vừa ghi id mới (validate id CŨ chết xong lại ĐÈ null lên id mới). Chốt
// bằng THẾ HỆ: `nhoTabShop` tăng `ctx.theHeTabShop` mỗi lần ghi chủ động — sau `await` mà thế hệ đã đổi thì
// bỏ kết quả, bên ghi chủ động thắng.
async function khoiPhucTabShop(id) {
  if (ctx.shopTabId != null) return; // SW đang sống + đã có ngữ cảnh — ctx là nguồn chân lý, không đè từ storage
  const theHe = ctx.theHeTabShop;
  let hopLe = false;
  try {
    const t = await chrome.tabs.get(id);
    hopLe = !!(t && (t.url || t.pendingUrl || "").indexOf("banhang.shopee.vn") >= 0);
  } catch (e) {}
  if (theHe !== ctx.theHeTabShop) return;
  if (hopLe) { ctx.shopTabId = id; return; }
  ctx.shopTabId = null;
  try { chrome.storage.session.set({ shopTabId: null }); } catch (e) {}
}

// Service worker khởi động lại (MV3 có thể ngủ) → nạp cổng đã lưu (hoặc mặc định) rồi nối lại.
// ⚠ Hàm này còn chạy MỖI NHỊP alarm 30s (xem dưới) chứ không riêng lúc SW dựng dậy, nên với cả hai tab id đều
// theo một kỷ luật: ctx đang có giá trị ⇒ ctx là nguồn chân lý, KHÔNG đè từ storage. Với listTabId: storage chỉ
// được đồng bộ theo gói wake 20s, còn `ensureListTab`/`gotoSellerCentre` đổi ctx.listTabId mà không ghi storage
// — thiếu chốt `== null` thì nhịp alarm kéo listTabId LÙI về tab cũ đã chết, và `doCloseShopTab` dùng thẳng id
// đó: đốt 20s chờ tab ma rồi báo "picker không sẵn sàng" oan (đúng chốt của gói wake `dauTien`, background.js
// phần trên; phản biện 11/08/2026).
async function khoiPhucWorkerShopTabs(savedMap) {
  if (!savedMap || typeof savedMap !== "object") return;
  if (ctx.workerShopTabs && Object.keys(ctx.workerShopTabs).length > 0) return;
  const entries = Object.entries(savedMap).filter(([k, id]) => Number.isInteger(Number(k)) && Number(k) >= 2 && Number.isInteger(id));
  if (entries.length === 0) return;
  const theHe = ctx.theHeWorkerTabs || 0;
  const alive = {};
  for (const [k, id] of entries) {
    try {
      const t = await chrome.tabs.get(id);
      if (t) {
        alive[String(k)] = id;
      }
    } catch (e) {}
  }
  if (theHe !== (ctx.theHeWorkerTabs || 0)) return;
  if (ctx.workerShopTabs && Object.keys(ctx.workerShopTabs).length > 0) return;
  ctx.workerShopTabs = alive;
  if (Object.keys(alive).length !== entries.length) {
    try { chrome.storage.session.set({ workerShopTabs: { ...alive } }); } catch (e) {}
  }
}

export function noiLaiTuStorage() {
  const p = new Promise((resolve) => {
    try {
      if (!chrome.storage || !chrome.storage.session || typeof chrome.storage.session.get !== "function") {
        bridge.connect();
        resolve();
        return;
      }
      chrome.storage.session.get(["wsPort", "listTabId", "shopTabId", "shopPageMap", "workerShopTabs"], (v) => {
        const jobs = [];
        try {
          if (v && v.listTabId != null && ctx.listTabId == null) ctx.listTabId = v.listTabId;
          if (v && v.shopTabId != null) { jobs.push(khoiPhucTabShop(v.shopTabId).catch(() => {})); }
          if (v && v.shopPageMap && typeof v.shopPageMap === "object" && Object.keys(ctx.shopPageMap).length === 0) {
            ctx.shopPageMap = v.shopPageMap;
          }
          if (v && v.workerShopTabs && typeof v.workerShopTabs === "object" && Object.keys(ctx.workerShopTabs || {}).length === 0) {
            jobs.push(khoiPhucWorkerShopTabs(v.workerShopTabs).catch(() => {}));
          }
          bridge.connect(v && v.wsPort ? v.wsPort : undefined);
        } catch (e) {
          try { bridge.connect(); } catch (_) {}
        }
        Promise.all(jobs).then(() => resolve(), () => resolve());
      });
    } catch (e) {
      try { bridge.connect(); } catch (_) {}
      resolve();
    }
  });
  khoiPhucXongPromise = p;
  return p;
}
noiLaiTuStorage();

// HỒI SINH service worker bằng chrome.alarms — KHÔNG phải "giữ" cho nó sống, mà DỰNG NÓ DẬY sau khi bị giết.
// Vì sao cần (ca thật 10/08/2026): giữa hai shop vòng chạy NGHỈ 3–4 phút. Trình duyệt giết service worker MV3
// sau ~30s không hoạt động; chết rồi thì `scheduleReconnect` của ws-bridge chết theo, và KHÔNG có sự kiện nào
// đánh thức (content.js chỉ gửi 'wake' lúc trang load, mà lúc nghỉ không trang nào load). Kết quả: lệnh đầu
// tiên của shop kế ném "Cầu nối extension chưa kết nối".
// Gói ping 20s mà C# bắn xuống KHÔNG cứu được ca này — đã thử ở vòng 06:50 và vẫn chết, nên đừng tin vào nó.
// chrome.alarms sống ĐỘC LẬP với service worker: tới hẹn thì trình duyệt dựng service worker dậy để chạy
// handler, và chính lúc dựng dậy thì đoạn top-level trên đã nối lại cầu rồi. Handler chỉ cần gọi thêm một lần
// nữa cho chắc — `bridge.connect` tự bỏ qua khi socket còn sống nên gọi thừa vô hại.
// 0.5 phút: extension nạp bằng --load-extension (unpacked) nên được phép dưới 1 phút; bị trình duyệt kẹp lên
// 1 phút cũng vẫn đủ, vì phía C# chờ nối lại tới CauNoiLai trước khi báo lỗi.
const ALARM_HOI_SINH = "hoi-sinh-cau-noi";
try {
  chrome.alarms.create(ALARM_HOI_SINH, { periodInMinutes: 0.5 });
  chrome.alarms.onAlarm.addListener((a) => {
    if (a && a.name === ALARM_HOI_SINH) { noiLaiTuStorage(); }
  });
} catch (e) { /* không có quyền alarms → mất đường hồi sinh, cầu nối vẫn chạy như cũ */ }
