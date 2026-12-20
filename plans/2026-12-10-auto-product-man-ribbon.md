# Auto Product Man trên ribbon (Đồng bộ · Gắn video · Xoá bản nháp)

Ngày: 2026-12-10 · Nhánh: `feat/harvest-app` · Trạng thái: ĐANG LÀM

## 1. Yêu cầu (lời user)

> bên tab product man, phần ribbon thêm mấy nút auto: đồng bộ, gắn video, xóa bản nháp. khi click auto 1 action nào
> đó, close brave mở ra bởi nút mở list shop ở check đơn, nút này cũng chuyển sang ribbon của product man. mở list
> shop, duyệt lần lượt từng shop như check đơn và thực hiện action auto

## 2. Hiện trạng (khảo sát 2026-12-10)

- Tính năng gần y hệt ĐÃ CÓ rồi bị gỡ trước khi gộp app: commit `f11fda2` thêm form "Quản lý SP" (không modal) trong
  check đơn: chạy trên hồ sơ Xem (làn Xem, cổng 47822), vòng từng shop, lệnh extension `sellerApp` + khoá
  `appDriveKey`, việc Đồng bộ SP + Sync video. Commit `a3d00eb` gỡ phần check đơn/Suite (22 file, đường dẫn cũ
  `suite/...`), GIỮ `extensions/shopee-seller-sync/app-drive.js` (lệnh `ping/syncStart/syncStatus/videoStart/
  videoStatus/videoStop`). Plan + báo cáo thực thi + các bản sửa phản biện (M1, M3, L1, L2…):
  `plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md`.
- File đã gỡ (xem `git show --stat a3d00eb`), map sang cây mới:
  `suite/orders/*` → `app/Orders/*`; `suite/extensions/shopee-orders/*` → `extensions/shopee-orders/*`;
  `suite/suite/Shopee.Suite/*` → `app/Shopee.App/*`; `suite/suite/Shopee.Suite.Tests/*` → `tests/Shopee.Suite.Tests/*`;
  `suite/orders/XuLyDonShopee.Tests/*` → `tests/XuLyDonShopee.Tests/*` (kiểm lại đường thật).
- "Mở list shop" hiện ở check đơn (`AccountsView.xaml:761-770`, `MoListShopCommand` → `MoTrenHoSoXemAsync`,
  chỉ một tài khoản = tài khoản đang chọn `_editingId`; dừng ở trang chọn shop, không lặp shop).
- Đóng cửa sổ xem: `AccountsViewModel.DongCuaSoHoSoXem()` (`HoSoXem.cs:251`). Bản lưu trữ có
  `_xemThoatTcs` + `ChoLuotXemThoatAsync` để đợi lượt xem cũ thoát hẳn trước khi mở lượt mới — cần đưa lại.
- Xoá bản nháp hiện chỉ làm tay trong extension: `content.js` `prepareDelete()` (đọc hết nháp + live, xoá TOÀN BỘ
  bản nháp của shop trừ id trùng SP đang hoạt động) → `confirmDelete(typed, planId)` (user gõ số, kế hoạch hết hạn
  3 phút). `app-drive.js` CHƯA có lệnh xoá nháp.
- Ribbon tab Product Man: `app/Shopee.App/ViewModels/ShellViewModel.cs:222-226` (chỉ nhóm "Màn hình"); mẫu nhóm
  có test: `TaoNhomKhuyenMai(ICommand)` (`:327`); kiểu nút `RibbonActionItem` (`RibbonModels.cs:113`).
- Cầu nối Product Man ↔ check đơn: `IMoCuaSoXem` (`ProductMan/Services/MoShopContracts.cs:94`) →
  `app/Shopee.App/Infrastructure/InProcessMoCuaSoXem.cs`.

## 3. Thiết kế (quyết định mặc định — user có thể đổi)

1. **Ribbon Product Man** thêm nhóm **"Tự động"**: ô chọn **tài khoản check đơn** (danh sách tài khoản đã lưu
   của check đơn; mặc định = tài khoản đang chọn bên check đơn) + nút **Mở list shop**, **Đồng bộ**, **Gắn video**,
   **Xoá bản nháp**, **Dừng** (đang chạy mới bật), **Đóng list shop**. Ribbon chỉ chứa nút; tiến độ + bảng kết
   quả theo shop hiện ở cửa sổ không modal (khôi phục `QuanLySpWindow` / `QuanLySpViewModel`, đổi tên hiển thị
   "Tự động Product Man"), mở khi bấm một việc auto, đóng cửa sổ KHÔNG dừng lượt (đã có nút Dừng).
2. **Mở list shop chuyển hẳn sang ribbon Product Man**: bỏ nút ở `AccountsView.xaml` (giữ nút "Đóng cửa sổ" của
   check đơn vì nó còn đóng cả làn Chính). Logic `MoListShopAsync` giữ nguyên, chỉ nhận thêm id tài khoản chỉ định.
3. **Bấm một việc auto** (Đồng bộ / Gắn video / Xoá bản nháp) cho tài khoản đã chọn:
   đóng Brave cửa sổ xem đang mở (của "Mở list shop" / "Mở shop") → ĐỢI lượt xem cũ thoát hẳn → mở lại list shop
   trên làn Xem → duyệt LẦN LƯỢT từng shop như check đơn (vào shop → gửi lệnh việc → chờ kết quả → đóng tab shop
   về picker → nghỉ ngắn → shop kế) → hết shop thì giữ cửa sổ list shop mở như "Mở list shop". Check đơn đang chạy
   KHÔNG bị dừng (làn Xem riêng, không mượn hồ sơ chính, không lấy khoá liên máy) — y như bản `f11fda2`.
   Đang có một lượt auto chạy ⇒ các nút auto tắt; chỉ một lượt một lúc.
4. **Xoá bản nháp tự động** (mới): `app-drive.js` thêm `deleteDraftsStart` / `deleteDraftsStatus` (/ dừng nếu
   cần), tái dùng ĐÚNG lõi `prepareDelete` + `confirmDelete` của content.js (không viết lõi xoá mới): extension tự
   lập kế hoạch rồi tự xác nhận bằng chính số đếm + planId của kế hoạch vừa lập (thay cho người gõ). Chỉ chạy được
   khi có khoá `appDriveKey` (cửa sổ xem của app) như các lệnh khác. Shop không có nháp ⇒ kết quả "không có bản
   nháp". Phía app: trước khi chạy hỏi xác nhận MỘT lần, nêu rõ "xoá TOÀN BỘ bản nháp của mọi shop thuộc tài
   khoản X — không hoàn tác"; bấm Huỷ thì không mở gì.
5. Gắn video vẫn cần VideoServer 127.0.0.1:17890 (Product Man trong cùng process đã bật sẵn) — giữ kiểm "Product
   Man chưa sẵn sàng" của bản cũ nhưng đổi câu chữ (không còn "app Shopee Upload").

## 4. Phạm vi

- Làm: khôi phục + chuyển chỗ phần đã gỡ ở `a3d00eb` (Core vòng shop, kênh/gói `sellerApp`, `flow-seller-app.js`,
  VM/cửa sổ, test); ribbon Product Man; contract `IMoCuaSoXem` thêm hàm chạy việc auto / đóng list shop / danh sách
  tài khoản (cài ở `InProcessMoCuaSoXem` + `DisabledMoShopClient`); lệnh xoá nháp trong `app-drive.js` +
  `flow-seller-app.js`; bỏ nút Mở list shop ở check đơn; tài liệu `app/Orders/CLAUDE.md` + README extension.
- Không làm: đổi lõi đồng bộ / gắn video / xoá nháp trong `sync-core.js`/`content.js`; Hub; Harvest.

## 5. Nghiệm thu

- Build `ShopeeTools.sln` 0 lỗi; test từng project không đỏ thêm so với baseline (Suite 175 + 1 đỏ cũ
  `KmVongBonTests…`; XuLyDonShopee ~3730 + đỏ cũ/chập chờn đã biết; ProductMan 574; node orders 117,
  seller-sync 500 — sẽ tăng do thêm test).
- Test mới: ribbon nhóm "Tự động" (nút, bật/tắt theo đang chạy); vòng shop xoá nháp (rig giả); `app-drive`
  `deleteDraftsStart/Status` (khoá sai ⇒ im lặng, rỗng ⇒ empty, tự xác nhận đúng planId); bấm auto ⇒ đóng cửa sổ xem
  cũ + đợi thoát trước khi mở lượt mới; Mở list shop không còn trong AccountsView.

## 6. Báo cáo thực thi

Đã làm (khôi phục tính năng "Quản lý SP" bị gỡ ở a3d00eb vào cây mới, rồi chuyển sang ribbon Product Man):
- Khôi phục (gộp từng tệp, giữ sửa phản biện H1/M1–M3/L1–L4): `OrdersBridgeSession.QuanLySp.cs`, chặng `SellerApp*` ở `OrdersBridgeChannel`, khoá `appDriveKey` (Launcher/Session/ProductManExtension, chỉ làn Xem), `_xemThoatTcs`/`ChoLuotXemThoatAsync`, `flow-seller-app.js` + `background.js`, `app-drive.js`, `QuanLySpViewModel`/`QuanLySpWindow`.
- Nhóm ribbon "Tự động" trên tab Product Man (`AutoProductManRibbon`, mục combo mới `RibbonComboItem` + DataTemplate): ô tài khoản (mặc định = tài khoản đang chọn ở Check đơn), Mở list shop, Đồng bộ, Gắn video, Xoá bản nháp, Dừng, Đóng list shop. Một lượt auto một lúc, nút tắt khi chạy (trừ Dừng).
- Hợp đồng `IAutoProductMan` trong Shopee.ProductMan (không tham chiếu Orders), cài ở `InProcessMoCuaSoXem` (`AutoHooks`) và `DisabledMoShopClient`.
- "Mở list shop" gỡ khỏi AccountsView (giữ "Đóng cửa sổ"); `MoListShopChoTaiKhoanAsync(accountId)`.
- Bấm việc ⇒ đóng Brave làn Xem cũ, ĐỢI lượt cũ thoát, rồi mở list shop; xong để cửa sổ ở lại; check đơn không bị dừng.
- Xoá bản nháp: `deleteDraftsStart/Status/Stop` trong `app-drive.js` tái dùng `prepareDelete`+`confirmDelete`; `ViecQuanLySp.XoaNhap`; xác nhận MỘT lần phía ribbon; shop rỗng ⇒ "không có bản nháp".
- Gắn video: giữ kiểm tra Product Man sẵn sàng / VideoServer (`ProductManModule.VideoReady`), lời báo không còn nhắc "app Shopee Upload".
- Tài liệu: `app/Orders/CLAUDE.md`, `extensions/shopee-seller-sync/README.md`.

Lệch so với thiết kế: (1) cửa sổ tiến độ chỉ hiển thị + nút Dừng (không có nút chạy), đóng không dừng lượt; (2) một ngoại lệ có ghi chú ở test bảo vệ "đợt 2c" của extension-files (dòng `confirmDelete: (typed, planId)` của app-drive); (3) một số thành viên `AccountsViewModel` đổi `internal` → `public` để Shopee.App gọi qua `AutoHooks`; (4) `ChayTuDongAsync` thoát sớm nếu token đã huỷ.

Số test (trước → sau): Shopee.Suite.Tests 175+1 đỏ → 188 pass + 1 đỏ cũ (`KmVongBonTests.MoiHamSinhCau…`); Shopee.ProductMan.Tests 574 → 575 pass + 1 đỏ (`UpdateBlockReason_ChuaLuuHoacDangXuat…`, xem dưới); XuLyDonShopee.Tests ~3730 → 3787 đã chạy (3784 pass, 3 đỏ), chưa hết vì `VongNhanKhongChetTheoThreadTests.GiuKetNoi240Giay_KhongCoCuDutNao` treo >20 phút (không thuộc phần sửa); node shopee-orders 117 → 136, shopee-seller-sync 500 → 507, đều xanh.
Đỏ trong XuLyDonShopee: `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC…` (cũ, access denied Temp\profiles); `FlashGoiKheNghiTests.CoNhuong_DuocRESET…` (test quét mã nguồn đòi `
`, tệp Phien.cs là LF cả ở HEAD — không do thay đổi này); `HoiPhucPickerKhiDutCauNoiTests.ChoNoiLai_DangNoi…` (chập chờn, chạy riêng xanh).
`UpdateBlockReason_…` đỏ (ProductMan): `module.Tab.Main.Settings.KiotKey = ...` không còn đặt `HasUserEdits` — chưa xác minh có sẵn từ trước hay không (không sửa file nguồn liên quan).

### Vòng sửa phản biện (2026-12-10, sau commit db96e98)

**M-a — xoá bản nháp không được "mở" sẵn / không để khoá nằm lại.** (1) Cờ `deleteDrafts: true` trong `app-config.json` của bản chép Product Man, CHỈ ghi khi launcher làn Xem được xin cho lượt Xoá bản nháp
(`OrdersBridgeSession.ChayQuanLySpMoiShopAsync` đặt `_choPhepXoaNhap = viec == XoaNhap` → `Launch(..., deleteDrafts)` → `ChuanBiExtension` → `ChepBanMoi` → `DungNoiDungCauHinh`; làn Chính / không khoá / việc khác ⇒ byte y hệt bản cũ).
`app-config.js` thêm `isDeleteDrafts()` (cần quietAuto + deleteCheck + khoá + cờ), `background.js` trả `deleteDrafts` trong `SELLER_APP_MODE`, `content.js` đưa vào `canDelete` của `app-drive.js`; `deleteDraftsStart` bị từ chối (`delete-not-enabled`) khi thiếu cờ.
(2) `AccountsViewModel.ChayQuanLySpAsync`: lượt XoaNhap đánh dấu `_xemChoXoaNhap` và ĐÓNG cửa sổ xem ở `finally` (thành công / lỗi / dừng; không đóng khi khung từ chối vì lượt xem khác đang bận); đường "Mở list shop → đưa lên trước" từ chối dùng lại cửa sổ có cờ
(`!_xemChoXoaNhap` → đóng + mở mới không cờ); `DongCuaSoHoSoXemCu` luôn xoá cờ. (3) `deleteDraftsStart` mang `shopId` và app-drive.js đối chiếu với `cnsc_shop_id` của tab (thiếu / lệch ⇒ `shop-mismatch`, không đọc, không xoá); `flow-seller-app.js` chuyển `shopId` vào lệnh start và BẮT BUỘC có + khớp ping cho việc xoá (thiếu ping.shopId cũng từ chối).

**M-b — xác minh shop trước khi xoá.** `OrdersBridgeSession.QuanLySp.cs`: với XoaNhap, sau `MoChiTietShopAsync` đọc `shop_info` lặp (`XacMinhShopTruocXoaAsync`, nhịp `TuyChonXacMinh` như "Mở shop") và đối chiếu thuần `DoiChieuShopTruocXoa`:
hai lần đọc liên tiếp cùng shop S; rowKey dòng picker = S ⇒ đúng; rowKey ≠ S (mốc "rowKey ↔ cnsc_shop_id chưa đo thật") nhưng TÊN shop_info = tên dòng picker (sau mốc chờ) ⇒ đúng, lệnh mang S; còn lại ⇒ ghi shop lỗi "sai shop — không xoá…", đóng tab về picker, sang shop kế.
Lệnh `sellerApp` của XoaNhap mang `shopId` đã xác minh; extension + app-drive.js đối chiếu hai lần nữa với `cnsc_shop_id`. Nếu rowKey thật sự khác `cnsc_shop_id` thì lệnh fail an toàn (không xoá), chưa đo ngoài thực tế.

**L-a** hộp xác nhận xoá nháp mặc định "Không": `IDialogService/Dialogs.ConfirmAsync(..., macDinhKhong)` + `MessageDialog` ("Không" là IsDefault + IsCancel + focus; "Có" không còn Enter); hộp khác không đổi. Ribbon dùng `AutoProductManRibbon.HoiXacNhanPhaHuy`.
**L-b** `UpdateGate.RemoteBlocker` = `GopLyDoHoanCapNhat(ProductMan, AutoProductManRibbon.LyDoHoanCapNhat(DangChay), Harvest)` — Hub đẩy cập nhật lúc đang chạy tự động ⇒ hoãn.
**L-c** `AccountsViewModel.MoListShopChoTuDongAsync` + `AnhXaKetCucMoListShop`: hook Mở list shop nhận `baoKetCuc`, DangBan / KhongCoTaiKhoan / huỷ / lỗi ⇒ `Started=false` + câu đúng (không đọc `BusyStatus` của lượt khác).
**L-d** `MoFormTuDong` / `ChayQuanLySpAsync` / `MoTrenHoSoXemAsync(accountIdChiDinh)` từ chối rõ ràng khi `GetById` null (không rơi về `EditEmail`); ô chọn ribbon tự làm mới qua sự kiện mới `AccountsViewModel.DanhSachTaiKhoanDoi` (Shell nghe) ngoài lúc mở tab.
**Nhỏ** `onProgress` của `AutoHooks.Run` nay nhận tiến độ THẬT từng shop (`ChayTuDongAsync(..., tienDo)` → `[i/n] Tên shop: chữ`), câu tổng kết vẫn qua `AutoRunResult`.
