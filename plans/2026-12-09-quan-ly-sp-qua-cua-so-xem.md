# Plan: Form "Quản lý SP" — app tự chạy Đồng bộ SP / Sync video lần lượt mọi shop qua cửa sổ xem

- **Ngày:** 2026-12-09
- **Trạng thái:** ĐÃ GỠ khỏi Suite (2026-12-10). User chốt: Shopee Suite chỉ giữ check đơn, quản lý SP làm bên
  Product Man. Bản đầy đủ cất ở nhánh `archive/quan-ly-sp-suite` (= commit `f11fda2`). Phần Suite (form, ribbon
  "Sản phẩm", `OrdersBridgeSession.QuanLySp`, `flow-seller-app.js`, khoá `appDriveKey` ở `ProductManExtension`) trả về
  bản `a5d44eb`. GIỮ phía extension Product Man: `app-drive.js` + đọc `appDriveKey` (không có khoá thì bridge im lặng)
  — để Product Man dùng lại khi làm quản lý SP bên đó.
- **Người lập:** Opus (phiên chính) · **Người thực thi:** dev subagent (Sonnet) · **Kiểm:** phiên chính + phản biện
- **User đã chốt (2026-12-09):** chạy cho TÀI KHOẢN ĐANG CHỌN ở màn Tài khoản (như "Mở list shop" / "KM của Shop");
  Sync video gắn cả bản nháp như extension đang làm (bản nháp gắn xong = được ĐĂNG); mỗi shop chạy video HẾT (chuỗi
  đợt tự chạy tiếp) rồi mới sang shop kế. Gỡ BigSeller làm ở nhánh/phiên riêng (`remove-bigseller`) — plan này KHÔNG đụng.

## 1. Bối cảnh & mục tiêu

**Yêu cầu user:** thêm mục "Quản lý SP" (chỗ cũ của BigSeller). Bấm → form mới có các nút quản lý SP Shopee, trước mắt
**Đồng bộ** và **Sync video**. Bấm một nút ⇒ app **đóng cửa sổ do "Mở list shop" mở ra**, **mở lại list shop** (cửa sổ
xem, hồ sơ Brave riêng), rồi làm lần lượt như check đơn: vào shop 1 → bấm Đồng bộ (hoặc Gắn video) → chờ xong → về list
shop → shop 2 → … tới hết. "Sync video" chính là việc gắn video vào SP mà extension seller-sync đang làm.

**Hiện trạng (đã đọc code):**
- **Cửa sổ xem** (plan `2026-12-09-ho-so-xem-rieng-cho-mo-shop.md`, đã code xong): `AccountsViewModel.HoSoXem.cs`
  `MoTrenHoSoXemAsync(tenViec, cauBatDau, trangThaiBatDau, than, doVaoLuoiShops, accountIdChiDinh, baoKetCuc)` chạy
  trên hồ sơ `profiles/xem/<id>-<kind>`, làn cầu nối `LanCauNoi.Xem` (cổng 47822), KHÔNG dừng check đơn, KHÔNG khoá
  xuyên máy. `MoListShopAsync` dùng seam `ThanMoListShop = (p, l, ct) => p.MoDenDanhSachShopAsync(l, napProductMan:
  true, ct)`. `DongCuaSoHoSoXem()` huỷ + đóng cửa sổ xem. Đang mở dở (`_xemDangMo`) thì lượt mới trả `DangBan`.
- **Extension seller-sync (Product Man)** được nạp vào cửa sổ xem (`napProductMan: true`, bản chép làn Xem ở
  `%TEMP%\od-ho-so-xem-sync\sync-<guid>`, `ProductManExtension.ChepBanMoi` ghi `app-config.json`
  `{source, quietAuto:true, deleteCheck:true, url, token}` chỉ cho làn Xem). Nguồn: `workspace/extensions/shopee-seller-sync`
  (CÓ thay đổi chưa commit của phiên khác — chỉ sửa đúng chỗ cần).
  - `content.js` ~1727: `chrome.runtime.onMessage` nhận `SELLER_SYNC_RUN` (`run()` — đọc SP đẩy Hub),
    `SELLER_VIDEO_PREPARE` (`prepareVideo()` → kế hoạch + `planId`), `SELLER_VIDEO_CONFIRM {planId, autoContinue}`,
    `SELLER_VIDEO_STATUS`, `SELLER_VIDEO_STOP`. Các tin này chỉ đến từ popup/background CỦA CHÍNH extension đó.
  - Chế độ im lặng (`quietAuto`) chỉ chặn việc TỰ gọi lúc nạp trang; mọi thao tác "bấm tay" vẫn chạy.
  - Gắn video: README mục "Gắn video (GĐ11b)" — chạy trên chính tab, mỗi SP một lần chuyển trang, background giữ trạng
    thái lượt; chuỗi đợt `autoContinue` (100 SP / đợt, tối đa 30 đợt, nghỉ 60–120 s giữa đợt); hết lượt tab về
    `/portal/product/list/all` và tự đồng bộ Hub. Cần app Shopee Upload mở (`127.0.0.1:17890`).
- **Vòng lặp shop sẵn có** (`OrdersBridgeSession.ChayVongTaoChuongTrinhAsync`, ~`:1390`, dùng cho KM/Combo/Flash):
  `DocDanhSachShopAsync` → mỗi shop: `ArmDetail` + `openShopDetail{shopId}` (mở shop ở tab mới) → gửi `action` kèm
  `token = shopId` → chờ gói kết quả (`ArmKmChay`…) → `vePicker` = `_flow.DongTabShopAsync` (đóng tab shop, về picker)
  → `NghiGiuaShopAsync`. Đăng nhập + tới picker: `LoginAndReachPickerAsync` (`MoDenDanhSachShopAsync` làm thêm nạp
  Product Man).
- **Mẫu form:** `AccountsViewModel.MoFormKm` (`Phien.cs:98`) + `KmDialog.xaml`; ribbon tab "Shopee" dựng trong
  `suite/suite/Shopee.Suite/ViewModels/ShellViewModel.cs` (nhóm "Khuyến mãi" qua `TaoNhomKhuyenMai(acc.MoFormKmCommand)`,
  bật/tắt theo màn Tài khoản). Tài khoản "vào thẳng banhang" bị chặn KM bằng `VaoThangBanHang.CauChanTinhNang`.

**Thiết kế đã chốt:**
1. **Kênh app → seller-sync**: extension đơn hàng (`suite/extensions/shopee-orders`, có trong cửa sổ xem, nghe C# qua
   47822) tiêm script ISOLATED vào tab shop, script đó nói chuyện với content script seller-sync cùng trang bằng
   `window.postMessage` (DOM/`window` dùng chung giữa các ISOLATED world). Mỗi tin mang `khoa` (chuỗi ngẫu nhiên 32 hex
   C# sinh MỖI lần mở cửa sổ xem, ghi vào `app-config.json` làn Xem là trường mới `appDriveKey`, và gửi kèm lệnh xuống
   extension đơn hàng). Seller-sync chỉ nhận lệnh khi `quietAuto && deleteCheck && appDriveKey` khớp. Không thêm
   `host_permissions`, không `externally_connectable`, không content script mới trong manifest đơn hàng.
2. **Lệnh seller-sync nhận qua cầu `window`** (content.js, hàm mới tách file nếu tiện, vd `app-drive.js` nạp như content
   script cùng chỗ với content.js): `ping` → `{ok, shopId?}`; `syncStart` → chạy `run()` (đúng đường nút "Đồng bộ SP",
   coi như bấm tay), trả `{ok:true, started:true}` ngay; `syncStatus` → `{running, done, result|error}` (giữ kết quả
   lượt gần nhất trong `sessionStorage` của tab để sống qua tải lại); `videoStart` → `prepareVideo()` rồi
   `confirmVideo(planId, {autoContinue:true})` (không hiện panel chờ người bấm; kế hoạch rỗng ⇒ `{ok:true,
   nothing:true, summary}`; lỗi lập kế hoạch ⇒ `{ok:false, reason, loai}` với `loai ∈ "no-app"|"rate-limit"|
   "login"|"captcha"|"other"`); `videoStatus` → rút gọn từ `videoStatus()` của background: `{phase, running, done,
   attached, failed, skipped, unverified, batch, reason, report}`; `videoStop`. Trả lời bằng `window.postMessage`
   `{__ssAppReply: true, id, ...}`; tin lạ / sai khoá ⇒ im lặng bỏ qua.
3. **Extension đơn hàng — lệnh mới `sellerApp`** (file mới `flow-seller-app.js`, khuôn `flow-product-list.js`):
   `{action:"sellerApp", token, viec:"sync"|"video", khoa}` → chỉ tab shop hiện tại (`orderTabIdStrict()` / tab shop của
   vòng) → tiêm hàm gửi `ping` (thử lại tới 60 s chờ content seller-sync nạp) → `syncStart`/`videoStart` → hỏi
   `…Status` mỗi 5 s (mỗi lần một `executeScript` mới — tab có thể đã chuyển trang; không trả lời ⇒ coi tạm thời; im
   quá 5 phút liền ⇒ kết thúc lỗi "seller-sync không phản hồi"). Mỗi lần hỏi gửi về C# gói `kind:"sellerAppTienDo",
   token, text` (chỉ khi chữ đổi, hoặc 60 s một lần làm nhịp sống); xong gửi đúng MỘT gói `kind:"sellerAppKetQua",
   token, ok, viec, tomTat, loai?`. Huỷ: `{action:"sellerAppStop", token}` → gửi `videoStop` và dừng hỏi. Không bao giờ
   gửi gói `error`.
4. **C# Core — `OrdersBridgeSession.ChayQuanLySpMoiShopAsync(OrdersLoginParams login, ViecQuanLySp viec, string khoa,
   Action<TienDoQuanLySp>? tienDo, CancellationToken ct)`** (partial mới `OrdersBridgeSession.QuanLySp.cs`): vào picker
   giống `MoDenDanhSachShopAsync(l, napProductMan: true)`; đọc shop (`DocDanhSachShopAsync`, vẫn đổ lưới Shops); mỗi
   shop: `openShopDetail` → `sellerApp` → chờ `sellerAppKetQua` bằng **hạn IM LẶNG** (mỗi `sellerAppTienDo` làm mới;
   đồng bộ: im 10 phút ⇒ hỏng; video: im 15 phút ⇒ hỏng) cộng **trần tổng** (đồng bộ 45 phút/shop, video 24 giờ/shop) →
   `DongTabShopAsync` → nghỉ ngắn 10–20 s (hằng có tên) → shop kế. Kết quả từng shop vào `KetQuaQuanLySpMotShop
   (ShopLogin, ShopName, Ok, TomTat)`. **Dừng cả lượt** khi: captcha (`CaptchaSeen`/`loai` captcha), `loai` login,
   `no-app` (app Shopee Upload chưa mở — báo rõ, các shop sau cũng sẽ hỏng), `rate-limit` (429 hết lượt chờ). Lỗi khác ⇒
   ghi shop lỗi, sang shop kế. Huỷ ⇒ gửi `sellerAppStop`, ném `OperationCanceledException`. Kênh mới trong
   `OrdersBridgeChannel`: `ArmSellerApp(token)` + sự kiện tiến độ, lọc token / reset như các kind sẵn có; hằng chờ ở
   `ChoChang`.
5. **App / VM** (`AccountsViewModel.QuanLySp.cs` mới + `QuanLySpViewModel` + `QuanLySpWindow.xaml`):
   - Lệnh `MoFormQuanLySpCommand` (cần `_editingId`; tài khoản vào thẳng ⇒ chặn bằng `CauChanTinhNang(…, "Quản lý SP")`
     như KM). Form KHÔNG modal (người dùng đóng/mở lại vẫn thấy tiến độ; trạng thái lượt nằm ở VM sống suốt app). Mở
     lại khi đang có form thì đưa form cũ lên trước.
   - Form: tên tài khoản + số shop; hai nút **Đồng bộ SP**, **Sync video** (mờ khi đang chạy); nút **Dừng**; dòng trạng
     thái ("Shop 3/12 · Tên shop · <tiến độ extension>"); bảng kết quả theo shop (Shop · Việc · Kết quả); ghi chú nhỏ
     dưới nút video: "Cần mở app Shopee Upload. Bản nháp gắn video xong sẽ được ĐĂNG." Không thêm logic nghiệp vụ trong
     code-behind.
   - Bấm nút: `DongCuaSoHoSoXem()` và CHỜ lượt xem đang dở (nếu có) thoát hẳn (thêm cơ chế chờ `finally` của
     `MoTrenHoSoXemAsync` — vd giữ `Task` của lượt đang chạy), rồi `MoTrenHoSoXemAsync(tenViec: "Quản lý SP — Đồng bộ"
     / "… — Sync video", than: (p, l, ct) => p.ChayQuanLySpMoiShopAsync(l, viec, khoa, tienDo, ct), doVaoLuoiShops:
     true)`. Khoá `appDriveKey` sinh mỗi lần mở, truyền vào `ChepBanMoi` (chỉ làn Xem) và vào thân. Hết lượt: cửa sổ xem
     Ở LẠI ở trang chọn shop (như Mở list shop). Dừng (nút form, "Đóng cửa sổ", "Dừng tất cả", Hub stop của tài khoản)
     ⇒ huỷ lượt qua đường đóng cửa sổ xem sẵn có.
   - Log mọi bước vào nhật ký tài khoản (`Log.Append(email, "[Quản lý SP] …")`), tóm tắt cuối "Đồng bộ xong 11/12
     shop, lỗi 1: …".
6. **Ribbon:** tab "Shopee" thêm nhóm "Sản phẩm" với nút **"Quản lý SP"** (icon sẵn có hợp lý), bật/tắt theo màn
   Tài khoản giống nhóm "Khuyến mãi" (factory `internal static` để test như `TaoNhomKhuyenMai`). KHÔNG đụng khối
   Workspace/BigSeller của `ShellViewModel` (phiên khác đang gỡ).

## 2. Phạm vi

- **Làm:** seller-sync (cầu `window` + khoá trong `app-config`, README, test node); extension đơn hàng (`flow-seller-app.js`,
  `background.js` case + chú thích protocol, test node); Core (`ProductManExtension` ghi `appDriveKey`, kênh, partial
  phiên, record kết quả); App (VM, form, lệnh, chờ lượt xem cũ thoát); Suite ribbon; tài liệu `suite/orders/CLAUDE.md`
  mục cầu nối; test C#.
- **Không làm:** gỡ BigSeller; đổi lõi gắn video (`sync-core.js` `attachVideoStep`, `VIDEO`); bản chép
  `suite/extensions/shopee-orders/shared/seller-sync-core.js`; Hub; Product Man (workspace app); lượt tự động theo lịch;
  chọn shop con (luôn chạy cả list); nhiều tài khoản một lượt.

## 3. Các bước thực hiện

1. **Seller-sync**: `app-config.js` đọc thêm `appDriveKey` (chuỗi 16–128 ký tự [0-9a-f], khác ⇒ null) — `parseAppConfig`,
   `createAppConfig.appDriveKey()`; background trả nó trong câu trả lời `SELLER_APP_MODE` CHỈ khi quiet+deleteCheck. Cầu
   `window` trong content (mục 1.2). Test: parse khoá; sai/thiếu khoá ⇒ không chạy gì; `syncStart` gọi đúng `run`
   một lần, lượt thứ hai khi đang chạy ⇒ `{ok:false, reason:"busy"}`; `videoStart` không hiện panel, gọi confirm với
   `autoContinue:true`; kế hoạch rỗng ⇒ `nothing`; `syncStatus` sống qua tải lại (sessionStorage); README mục mới
   "Do app Shopee Suite điều khiển (Quản lý SP)".
2. **Extension đơn hàng**: `flow-seller-app.js` + case `sellerApp` / `sellerAppStop` trong `background.js`; test node
   với `chrome` giả: chỉ đúng tab shop, thử `ping` tới khi trả lời, gói tiến độ chỉ khi đổi/60 s, đúng một gói kết quả,
   không bao giờ `error`, stop gửi `videoStop`. Manifest không đổi `host_permissions`.
3. **Core**: `ProductManExtension.ChepBanMoi(..., appDriveKey)` ghi trường mới (làn Chính KHÔNG ghi); `OrdersBridgeLauncher`
   / `OrdersBridgeSession` nhận khoá (thuộc tính phiên, chỉ dùng với `LanCauNoi.Xem`); kênh `ArmSellerApp`; partial
   `QuanLySp`. Test: vòng 3 shop giả (mẫu `KmVongRigTests` / `BridgeTestRig`) — thứ tự lệnh mỗi shop
   (`openShopDetail` → `sellerApp` → về picker), hạn im lặng làm mới bởi tiến độ, `no-app` dừng cả lượt, lỗi thường
   sang shop kế, captcha dừng, huỷ gửi `sellerAppStop`; `app-config.json` làn Xem có `appDriveKey`, làn Chính không.
4. **App/VM + form + ribbon** (mục 1.5–1.6). Test VM (khuôn `CuaSoHoSoXemTests` / `MoListShopTests`, rót thân giả —
   KHÔNG phóng Brave thật): bấm Đồng bộ khi cửa sổ xem đang mở ⇒ cửa sổ cũ bị đóng trước khi mở mới, không dừng phiên
   check đơn, không xin khoá; bấm khi lượt xem đang mở dở ⇒ chờ lượt cũ thoát rồi chạy (không trả `DangBan`); tài khoản
   vào thẳng bị chặn; Dừng huỷ lượt; nút mờ khi đang chạy; ribbon factory bật/tắt theo màn.
5. **Tài liệu:** `suite/orders/CLAUDE.md` (cầu nối: lệnh `sellerApp`, khoá `appDriveKey`); điền "Báo cáo thực thi".

## 4. Tiêu chí nghiệm thu

- [ ] Build `suite/ShopeeSuite.sln` 0 warning mới. Test orders, Shopee.Suite.Tests, node `shopee-orders`, node
  `shopee-seller-sync`: không thêm lỗi so với baseline (đo baseline trước khi sửa; đã biết: node `shopee-orders` đỏ 1
  test "bản chép nguyên byte", vài test C# đỏ sẵn).
- [ ] Test mới các bước 1–4 có mặt và xanh.
- [ ] Thử tay (user, sau `suite/publish-suite.cmd`): chọn tài khoản subaccount có ≥ 2 shop → Quản lý SP → Đồng bộ SP:
  cửa sổ xem cũ (nếu có) đóng, cửa sổ mới vào list shop, lần lượt vào từng shop, extension seller-sync chạy đồng bộ,
  về list, shop kế; bảng kết quả đủ từng shop; check đơn đang chạy không bị dừng.
- [ ] Sync video với app Shopee Upload mở: shop 1 chạy chuỗi đợt tới hết rồi sang shop 2. Tắt app Upload ⇒ lượt dừng
  ngay ở shop đầu với câu "chưa mở app Shopee Upload".
- [ ] Khoá: seller-sync trong Brave check đơn (làn Chính) không nhận lệnh `window` nào.

## 5. Rủi ro & lưu ý

- **Trang Shopee thấy được tin `window.postMessage`** (kể cả khoá). Chấp nhận: lệnh chỉ làm việc người dùng tự bấm được;
  khoá đổi mỗi lần mở cửa sổ xem; chỉ làn Xem có khoá.
- **Video chạy rất lâu** (nhiều giờ/shop) và chuyển trang liên tục ⇒ extension đơn hàng hỏi trạng thái bằng
  `executeScript` mới mỗi lần, chịu được lúc trang đang tải; hạn im lặng 15 phút.
- **Service worker MV3 của extension đơn hàng bị tắt khi chờ lâu:** WebSocket cầu nối giữ SW sống như các luồng dài sẵn
  có (KM/flash 30–45 phút); nếu SW chết giữa chừng, C# hết hạn im lặng ⇒ shop đó lỗi, sang shop kế — chấp nhận ở bản đầu,
  ghi lại nếu gặp khi thử.
- **Bản nháp được ĐĂNG** khi gắn video (user chốt giữ như extension) — form ghi rõ.
- **Cây làm việc có nhiều thay đổi chưa commit của phiên khác** (seller-sync, workspace): chỉ sửa đúng chỗ, không revert
  gì không phải của mình. Không build vào `suite/publish`.
- Extension đổi ⇒ cần `suite/publish-suite.cmd` thì Brave của Suite mới nạp bản mới (memory).

---

## Báo cáo thực thi

**Đã làm đủ 5 bước của mục 3** (dev subagent Sonnet 5.5, 10/12/2026; chưa commit, chưa publish).

**File mới:** `workspace/extensions/shopee-seller-sync/app-drive.js` (+ `tests/app-drive.test.mjs`) · `suite/extensions/shopee-orders/flow-seller-app.js` (+ `tests/flow-seller-app.test.mjs`) ·
`orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.QuanLySp.cs` · `orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.QuanLySp.cs` · `QuanLySpViewModel.cs` · `Views/QuanLySpWindow.xaml(.cs)` ·
`orders/XuLyDonShopee.Tests/QuanLySpRigTests.cs` · `QuanLySpViewModelTests.cs` · `suite/Shopee.Suite.Tests/RibbonSanPhamTests.cs`.
**File sửa:** seller-sync `app-config.js` · `background.js` (`SELLER_APP_MODE` trả thêm `appDriveKey`) · `content.js` (nối cầu) · `manifest.json` (nạp `app-drive.js` trước `content.js`) · `README.md` · 3 test cũ (`app-config`, `extension-files`, `quiet`);
`shopee-orders/background.js` (case `sellerApp`/`sellerAppStop` + chú thích protocol); Core `ProductManExtension.cs` · `OrdersBridgeLauncher.cs` · `OrdersBridgeSession.cs` · `OrdersBridgeChannel.cs`; App `AccountsViewModel.HoSoXem.cs` (`_xemThoatTcs`, `ChoLuotXemThoatAsync`) ·
`DialogService.cs`; Suite `ShellViewModel.cs` (CHỈ thêm `TaoNhomSanPham` + nhóm vào tab Shopee + bật/tắt; khối Workspace/BigSeller không đụng); `NapProductManTests.cs` (2 chuỗi khoá nguồn); `orders/CLAUDE.md`.

**Lệch plan (đều chọn phương án gần plan nhất):**
1. `syncStart` / `videoStart` trả NGAY `{ok:true, started:true}`, kết cục lấy bằng `syncStatus` / `videoStatus` (plan viết "`videoStart` … kế hoạch rỗng ⇒ `{ok:true, nothing:true}`, lỗi lập kế hoạch ⇒ `{ok:false, reason, loai}`" như câu trả lời của chính lệnh start). Lý do: gắn video chuyển trang liên tục nên trang
   đã nạp lại trước khi lệnh start kịp trả lời; `nothing` / `reason` / `loai` nằm trong `videoStatus` (trạng thái giữ ở sessionStorage, ghi `confirming` TRƯỚC khi xác nhận kế hoạch).
2. Cầu `window` nằm ở file riêng `app-drive.js` (plan cho phép "tách file nếu tiện") — kéo theo sửa `manifest.json` + 2 dòng test cũ (`CLASSIC`, `cs[0].js`) của seller-sync.
3. Gói `sellerAppTienDo` / `sellerAppKetQua` mang dữ liệu trong `data` (`{text}` / `{ok, viec, tomTat, loai?}`) đúng khuôn các gói `pageData` khác (plan viết `text`, `ok`… ngang hàng `token`).
4. C# KHÔNG gửi `shopId` kèm lệnh `sellerApp` (extension hỗ trợ tham số này để đối chiếu `cnsc_shop_id`, nhưng `rowKey` của picker chưa được đo khớp `cnsc_shop_id` — để lệch là mọi shop báo "khác shop"); token vẫn là shopId.
5. `ChayQuanLySpMoiShopAsync` nhận thêm tham số tuỳ chọn cuối `khiXongShop` (bảng kết quả hiện dần theo từng shop, không đợi hết lượt) và có hàm tĩnh `SinhKhoaDieuKhien()` (App không thấy `ProductManExtension` vì internal).
6. Tài khoản "vào thẳng banhang": chặn ở 2 chỗ — form (`CauChanTinhNang`) và đầu `ChayQuanLySpMoiShopAsync` (trả `Loi`, không phóng trình duyệt).
7. Dừng cả lượt vì `login` / `no-app` / `rate-limit` vẫn cố đưa cửa sổ về trang chọn shop (best-effort) trước khi dừng; captcha thì không (đứng nguyên chỗ).
8. Sửa 2 chuỗi khoá nguồn trong `NapProductManTests` (lời gọi `Launch(... , khoaDieuKhien)` và `ChuanBiExtension(..., appDriveKey: appDriveKey)`) — thay đổi chủ ý của đợt này, không phải sửa cho test xanh.

**Kết quả build / test (baseline đo TRƯỚC khi sửa → sau):**
- `dotnet build suite/ShopeeSuite.sln`: 0 warning, 0 error.
- node `shopee-seller-sync`: 480 test, 0 đỏ → 493 test, 0 đỏ (+13 trong `app-drive.test.mjs`).
- node `shopee-orders`: 117 test, 1 đỏ → 130 test, 1 đỏ (+13 trong `flow-seller-app.test.mjs`); đỏ vẫn là "bản chép nguyên byte" đã biết.
- `XuLyDonShopee.Tests`: 3750 test, 5 đỏ (`CauNoiRotGiuaChang…RutNganHan`, `DongBoSpGiaoDien…BanChepNguyenByte`, `MoListShop…NhaKhoaTRUOC`, `MoShopPipeServer…RoiServerDong`, `VaoThang…KhongBamComboChuaLuu`) → 3781 test, 6 đỏ ở lượt chạy đầy đủ:
  4 trong 5 đỏ cũ còn nguyên; `CauNoiRotGiuaChang…` (đỏ ngẫu nhiên theo thời gian) lần này xanh; đỏ mới 1: `NapProductManTests.NoiDay_ChiMoListShopNapProductMan…` (chuỗi khoá nguồn, đã sửa chủ ý — mục 8) và 1 đỏ ngẫu nhiên
  `MoListShopNapProductManTests.LoiRa_Captcha_NhaDebugger` (đỏ khi chạy cả bộ lúc máy tải nặng, xanh khi chạy riêng và khi chạy cả lớp). Sau sửa: nhóm Nap/MoListShop/LanCauNoi/QuanLySp 122/122 xanh. Test mới: 19 ở `QuanLySpRigTests` + 12 ở `QuanLySpViewModelTests`.
- `Shopee.Suite.Tests`: 143 test, 1 đỏ (`KmVongBonTests.MoiHamSinhCau…`) → 146 test, 1 đỏ (cùng `KmVongBonTests…`, đã đỏ sẵn) (+3 `RibbonSanPhamTests`).

**Việc người dùng cần thử tay** (sau `suite/publish-suite.cmd` — bản chép extension trong Suite chỉ cập nhật khi publish): tài khoản subaccount có ≥ 2 shop → ribbon Shopee → "Quản lý SP" → Đồng bộ SP (xem cửa sổ xem cũ đóng, list shop mở lại, từng shop chạy rồi về list,
bảng kết quả đủ shop, check đơn không dừng) → Sync video với app Shopee Upload mở (và tắt app Upload ⇒ dừng ngay ở shop đầu với câu "chưa mở app Shopee Upload"). Điểm chưa đo thật: `rowKey` picker ↔ `cnsc_shop_id`; hạn im lặng 15' của video; SW MV3 chết giữa chừng (shop đó lỗi, sang shop kế).


## Vòng sửa sau phản biện

Sửa đủ 8 mục (H1, M1–M3, L1–L4), mỗi mục có test. Không đổi nhánh, không commit, không publish.

- **H1** (`AccountsViewModel.QuanLySp.cs`, `.HoSoXem.cs`, `.Phien.cs`): lượt Quản lý SP có CTS riêng (`_quanLySpCts` + `_quanLySpAccountId`), tạo ngay đầu `ChayQuanLySpAsync`. Hàm `HuyQuanLySp(accountId?)` huỷ CTS đó (và token khung xem để khung giết Brave thay vì giữ làm cửa sổ để lại); gọi từ `DungQuanLySp`, `Stop`, `StopSelected`, `StopAllAsync`, `DungMotTaiKhoanAsync` (đường lệnh Dừng của Hub; Dừng tài khoản khác thì không huỷ). `ChoLuotXemThoatAsync(ct)` thôi chờ ngay khi bị huỷ; sau lúc chờ kiểm token — huỷ ⇒ "Đã dừng …", không mở gì; thân lệnh nhận token liên kết (khung + CTS riêng) và `ThrowIfCancellationRequested` đầu thân (Dừng đúng lúc khung đang dựng ⇒ không phóng Brave). Test: `H1_DungLucDangChoLuotXemCuThoat…` (5 cách dừng: form / Dừng / Dừng đã chọn / Dừng tất cả / Hub) khẳng định thân không được gọi và lượt kết thúc ngay dù lượt cũ kẹt; `H1_DungCuaTaiKhoanKhac…`.
- **M1**: `video-run.js` `slimReport` thêm `interrupted` / `stopReason` (popup không đổi). `app-drive.js` `videoStatus` (nhánh `started` / `confirming` khác instance) qua `finishedVideo`: báo cáo có `interrupted`/`stopReason` ⇒ `success:false`, `reason` = lý do, `loai` suy từ lý do; không báo cáo ⇒ lỗi. `flow-seller-app.js` `tomTatVideo` ghi "dừng giữa chừng … Lý do: …"; thất bại video dùng tóm tắt đầy đủ. Test cả 2 phía + guard nguồn `slimReport`.
- **M2**: bộ phân loại (hai bản `classifyError` / `phanLoaiLoi`, cùng bảng ca): `no-app` CHỈ cho "Chưa mở app Shopee Upload / sai cổng"; app từ chối (HTTP 4xx) ⇒ `other`; lỗi Hub (token / HTTP) ⇒ loai mới `hub`; `429` / `401` chỉ tính của Shopee khi câu không nhắc Hub / Shopee Upload ("Shopee đang giới hạn tần suất" luôn là rate-limit). C#: `LyDoDungTheoLoai` thêm `hub` ("Hub không nhận (token hoặc kết nối Hub)… kiểm tra token Hub…") và `no-ext`; `LOAI_KET_QUA` thêm `hub`, `no-ext`. Test từng câu ở cả hai phía + C# `LyDoDungTheoLoai_NamLoai…` + `LoaiLoiNang_DungCaLuot` (hub, no-ext).
- **M3**: hết hạn ping ⇒ loai `no-ext` ⇒ C# dừng cả lượt với câu "extension Product Man không phản hồi — publish lại Suite (publish-suite.cmd) rồi thử lại" (`OrdersBridgeSession.LyDoDungNoExt`). Thêm gói NHẬN LỆNH: extension Đơn hàng gửi `sellerAppTienDo` có `data.nhan:true` ngay khi nhận `sellerApp`; kênh có `SellerAppDaNhanLenh`; `AwaitSellerAppAsync(..., hanNhan)` ném `ExtensionKhongNhanLenhException` nếu quá hạn mà chưa có gói NHẬN / kết quả; ở shop ĐẦU TIÊN hạn là `HanNhanLenhQuanLySp` = 60 giây (test chỉnh được) ⇒ dừng cả lượt bằng câu trên (bản extension cũ không biết lệnh `sellerApp`). Test: `ExtensionKhongNhanLenh_OShopDau…`, `ExtensionCoBaoNhan…`, flow `no-ext` + gói nhận.
- **L1**: `OrdersBridgeChannel.OnMessage` nhánh `sellerAppKetQua` chỉ làm mới mốc hoạt động khi token KHỚP lượt đang chờ. Test `GoiKetQuaLacLuot_KhongLamMoiMocHoatDong…` (gói kết quả lạ dồn dập vẫn hết hạn im lặng sớm).
- **L2**: `flow-seller-app.js`: mọi đường lỗi của lượt video đã gửi `videoStart` gửi `videoStop` (TRƯỚC gói kết quả); không gửi khi lỗi trước lúc start hoặc Product Man đã báo xong. `app-drive.js`: `videoStop` tới trước `videoStart` (không có lượt để dừng) nhớ cờ trong instance — `videoStart` kế tiếp (≤ 30 giây) bị từ chối ĐÚNG MỘT lần (`reason:"stopped"`), sau đó chạy bình thường; cờ hết hạn sau 30 giây. Test cả hai.
- **L3**: `DialogService.ShowQuanLySp`: đã có cửa sổ mà VM khác ⇒ gắn VM mới vào chính cửa sổ đó. `ChayQuanLySpAsync` bấm từ VM cũ không khớp `_quanLySpVm` ⇒ báo rõ ("thuộc tài khoản khác…") ở `BusyStatus` + nhật ký, không im lặng. Test `L3_FormCu…` (VM) và `L3_DialogService_…` (WPF thật, StaFact, cửa sổ chủ ẩn ngoài màn hình).
- **L4**: `videoStart` gửi lại khi trạng thái CÙNG instance là `preparing` / `confirming` ⇒ `{ok:true, started:true, already:true}`; `started` + background còn `active` ⇒ cũng `already`; `started` mà background không còn active ⇒ lượt MỚI. Không chạy đường ống thứ hai, không ghi đè trạng thái. (Thay cho `busy` ở `preparing` / `confirming`: flow vẫn xử lý `busy` cũ.) Test 2 ca.

**Lệch / lưu ý:** (a) `videoStart` trên `preparing` / `confirming` không còn trả `busy` mà trả "đã nhận" — đúng theo yêu cầu L4; test cũ đã sửa. (b) Mọi `stopReason` của video-run (kể cả "đã chạy N đợt (trần …)") coi là chưa thành công theo đúng yêu cầu M1 ("có lý do dừng/ngắt ⇒ lỗi"). (c) Hub `HTTP 4xx` khác 401/403 cũng ra `hub` (dừng cả lượt) vì khớp "Hub … HTTP nnn".

**Kết quả sau vòng sửa:** `dotnet build ShopeeSuite.sln` 0 warning / 0 error; node `shopee-seller-sync` 500/500; node `shopee-orders` 133 test, 1 đỏ cũ (bản chép nguyên byte); `XuLyDonShopee.Tests` 3795 test, 5 đỏ: 4 đỏ cũ (`DongBoSpGiaoDien…BanChepNguyenByte`, `CauNoiRotGiuaChang…RutNganHan`, `MoListShop…NhaKhoaTRUOC`, `VaoThang…KhongBamComboChuaLuu`) + `KmKhungXuyenMayTests.MayKiaNhaSauVaiNhip…` (đỏ ngẫu nhiên khi chạy cả bộ, xanh khi chạy riêng); nhóm QuanLySp / NapProductMan / MoListShop / LanCauNoi / CuaSoHoSoXem / KmKhungXuyenMay chạy riêng 203 test, chỉ còn `MoListShop…NhaKhoaTRUOC` (đỏ cũ); `Shopee.Suite.Tests` 146 test, 1 đỏ cũ (`KmVongBonTests…`).
