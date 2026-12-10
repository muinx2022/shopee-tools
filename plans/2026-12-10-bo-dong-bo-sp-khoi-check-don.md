# Bỏ "Đồng bộ SP" khỏi check đơn — chỉ còn ở Product Man

Ngày: 2026-12-10 · Nhánh: `feat/harvest-app` · Trạng thái: XONG (chờ nghiệm thu / phản biện)

## 1. Yêu cầu

> chuyển đồng bộ sp sang product man luôn

Bối cảnh: Product Man vừa có nhóm ribbon "Tự động" → **Đồng bộ** (plan `2026-12-10-auto-product-man-ribbon.md`): mở list
shop trên làn Xem, lần lượt từng shop gọi extension Product Man `syncStart` (đọc toàn bộ SP của shop, đẩy Hub). Vậy bước
"Đồng bộ SP đọc dần" trong vòng check đơn là trùng việc ⇒ BỎ khỏi check đơn.

## 2. Hiện trạng

Bước phụ cuối flow mỗi shop: `ShopFlowRunner.DongBoSanPhamAsync` (gọi ở `RunShopOrdersAsync`, sau trả hàng + giới hạn SP),
một "lượt ghé" đọc vài trang SP (`readSyncShop` / `readProductPage` / `checkProduct`) qua `extensions/shopee-orders/flow-product-sync.js`,
App quyết định/ghép/đẩy Hub qua `DongBoSanPhamVong*` (App/Services), lịch `LichDongBoSp`, ngân sách `DocDanSp`, dữ liệu
`ResultsRepository.DocDan.cs` / `ResultsRepository.DongBoSp.cs`, cài đặt trong `SettingsViewModel`/`SettingsRepository`,
nút "Đồng bộ SP ngay" (`AccountsViewModel.DongBoSp.cs`, `AccountsView.xaml`), cột/trạng thái ở `ShopPrepareRow`,
hook đẩy Hub `OrdersModuleHost.HubPush.cs` `WireDongBoSp` (`SellerShopSyncRequest`). Thời gian lượt ghé được trừ vào quãng
nghỉ giữa hai shop (D10).

## 3. Thiết kế

1. Vòng check đơn KHÔNG còn bước đồng bộ SP: bỏ lời gọi + toàn bộ code chỉ phục vụ nó (runner, vòng App, lịch, ngân
   sách, kênh/chặng, flow extension `flow-product-sync.js` + đăng ký trong `background.js`, nút "Đồng bộ SP ngay",
   cột/cài đặt UI liên quan, hook `WireDongBoSp`). Quãng nghỉ giữa shop trở về như không có lượt ghé.
2. GIỮ: `readSyncShop` / `DocShopDangMoAsync` nếu "Mở shop" / xác minh shop trước xoá nháp còn dùng; bước "Đọc số lượng SP +
   giới hạn" (`LaySoLuongVaGioiHanSpAsync`) — KHÔNG thuộc phạm vi; `shared/seller-sync-core.js` (bản chép nguyên byte, có test).
3. DB: KHÔNG xoá bảng/cột cũ (không migration phá huỷ) — chỉ thôi đọc/ghi; ghi chú trong code nếu cần.
4. Hub: không đổi (route `SellerShopSync` vẫn phục vụ extension Product Man nếu extension dùng; kiểm lại trước khi kết luận).
5. Nếu Hub/Product Man có đường "yêu cầu đồng bộ ngay" gửi cho check đơn → ghi vào báo cáo, không tự đổi Hub.

## 4. Nghiệm thu

Build `ShopeeTools.sln` 0 warning/0 lỗi; test từng project: XuLyDonShopee (3800 pass trước; xoá test của phần bỏ là
hợp lệ, KHÔNG được đỏ thêm test khác; đỏ cũ: `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC…`, chập chờn `CauNoiRotGiuaChang…RutNganHan…`),
Suite (194 + 1 đỏ cũ `KmVongBonTests…`), ProductMan 576, node shopee-orders 137, seller-sync 511.
Test mới: vòng shop không gửi lệnh đồng bộ SP nào; không còn nút "Đồng bộ SP ngay".

## 5. Báo cáo thực thi

**Đã xoá** (`git rm` từng file): Core `DocDanSp.cs`, `LichDongBoSp.cs`, `Data/ResultsRepository.DocDan.cs`, `Data/ResultsRepository.DongBoSp.cs`; App `Services/DongBoSanPhamVong{,.Ghe,.Ghep,.HoanTat}.cs`, `ViewModels/AccountsViewModel.DongBoSp.cs`.
**Cắt trong file còn lại**: `ShopFlowRunner` (bước `DongBoSanPhamAsync` + 6 callback + hạn/ngân sách/đồng hồ + tham số ctor); `OrdersBridgeSession` (tham số ctor, `FlowChoTest`/`DungQuangNghiChoTest`/`LanNghiCuoi`, ngân sách lượt ghé, trừ thời gian lượt ghé khỏi quãng nghỉ giữa shop
⇒ `NghiGiuaShopAsync(ct)` chỉ còn bốc 3–5'); `OrdersBridgeChannel` (chặng `productPage`/`productCheck` + `ChoChang.ProductPage/Check*`; GIỮ `productShop`/`ArmProductShop`/`DongProductSync`); `DongBoSanPham.cs` (còn `KetQuaDocShop` + `PhanTichShop` + mã lỗi);
`AppServices` (6 hook Hub + `ShopSpSyncChanged`); `AccountSession`; `AccountsViewModel{,.KetQua}` (cột/trạng thái/thông báo/tick); `SettingsViewModel` + `UnifiedSettingsView.xaml` (3 cài đặt); `SettingsRepository` (3 khoá); `ShopPrepareRow` (cột Sp*); `AccountsView.xaml{,.cs}`
(nút "Đồng bộ SP ngay", ô tick + cột "Trạng thái SP"); `Shopee.App/Infrastructure/OrdersModuleHost.HubPush.cs` (`WireDongBoSp`, `ToSellerShopItem`); extension `flow-product-sync.js` (còn `readSyncShop` + `phanLoaiUrlTab` + `phanLoaiLoiDongBo`) + `background.js`.
**Giữ và vì sao**: `readSyncShop`/`DocShopDangMoAsync`/`KetQuaDocShop` (Mở shop + xác minh shop trước xoá nháp), `LaySoLuongVaGioiHanSpAsync`, `shared/seller-sync-core.js` (+ test byte-copy), toàn bộ `OrdersBridgeSession.QuanLySp` + `app-drive.js`, schema DB (bảng `sp_doc_dan*`/`sp_phanh`, cột `account_shops.sp_*`),
`ResultsRepository.XoaShopIdCuaTaiKhoan`/`CoDauVetCanQuenShop` (vẫn dọn cột `sp_*` cũ), `DoiNhanShop` (chỉ bỏ 3 bảng `sp_doc_dan*` khỏi danh sách), Hub + `HubClient` (không đổi; các hàm HubClient SellerShop* phục vụ Product Man).
**Lưu ý hành vi**: `account_shops.sp_shop_id` không còn ai ghi; `TimTaiKhoanMoShop` bậc (b) vẫn đọc nó (dữ liệu cũ) — tài khoản subaccount MỚI sẽ chỉ khớp được bằng bậc (c) theo tên cho tới khi có chỗ ghi `sp_shop_id` khác (ngoài phạm vi, ghi nhận để chủ quyết định).
**Hub/Product Man "đồng bộ ngay → check đơn"**: tìm trong server/, Shopee.ProductMan, Shopee.Core, extension Product Man/seller-sync — KHÔNG có đường nào yêu cầu check đơn đồng bộ SP (nút cũ chỉ ghi `sp_yeu_cau` vào DB cục bộ, đã xoá).
**Test**: xoá 19 file test chỉ phủ phần bỏ (DocDan*, DongBoSp*, LichDongBoSp, Suite `OrdersModuleHostDongBoSpTests`), thu nhỏ `DongBoSanPhamLuatTests` (còn phần `PhanTichShop`), viết lại `flow-product-sync.test.mjs` (chỉ `readSyncShop`), sửa `MoListShopTests`/`MoShopVmTests`.
Thêm `BoDongBoSpKhoiCheckDonTests` (vòng shop không gửi lệnh `readSyncShop`/`readProductPage`/`checkProduct`/`cancelSyncProducts`; ctor runner/phiên không còn tham số đồng bộ SP; `AccountsView` không còn nút/cột "Đồng bộ SP").
**Số liệu**: XuLyDonShopee.Tests 3800 pass + 1 đỏ cũ → 3164 pass + 2 đỏ (đỏ cũ `MoListShopTests.PhienRoiLoi_…` + chập chờn `KmVongRigTests.CaC_ShopHongGiuaChung…` xanh khi chạy riêng); Suite 194+1 đỏ cũ → 154+1 đỏ cũ; ProductMan 576 → 576;
node shopee-orders 137 → 109; seller-sync 511 → 511. Build solution 0 lỗi, 0 warning (trừ xUnit2013 cũ của Hub tests).
