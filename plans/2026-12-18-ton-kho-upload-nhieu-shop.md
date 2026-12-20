# Plan: Ô tồn kho trên form Upload nhiều shop

- **Ngày:** 2026-12-18
- **Trạng thái:** xong code, chưa commit — nghiệm thu ĐẠT, phản biện lần 2 không yêu cầu sửa
- **Người lập:** phiên chính · **Người thực thi:** dev (`grok-4.7-xhigh`)

## 1. Bối cảnh & mục tiêu

Product Man, tab **Upload nhiều shop**, khi ghép Excel gọi `MassUploadExportRequest` với `account.Defaults` của từng shop (`MainViewModel.UploadSp.cs`, `ProductManAutoUploadRunner.ExportShopAsync`). `SellerDefaults.StockPerVariation` mặc định **3369** (`app/Shopee.Core/MassUpload/Seller/SellerAccount.cs`). Shop đã lưu thì form Xuất Excel hiện đúng số đó (`SellerFormMapper` ghi `Num(d.StockPerVariation)`). Shop đã sửa ô «Tồn kho mỗi phân loại» thì lượt upload xuất theo số của shop, không phải lúc nào cũng 3369.

Cột `ps_stock` lấy `defaults.StockPerVariation` (`MassUploadMapper`). Phân loại hết hàng vẫn ghi 0 khi bật «Bỏ SP / phân loại hết hàng» — không đổi luật đó.

Người dùng muốn **một ô trên form Upload nhiều shop**. Số trong ô là tồn kho mỗi phân loại của cả lượt. Mặc định ô hiện `3369`. Cân nặng và kích thước vẫn theo từng shop.

## 2. Phạm vi

- **Làm:**
  - Ô nhập trên form tab Upload nhiều shop.
  - `AutoUploadPlan` mang số đó.
  - Lượt ghép Excel của Auto Upload ghi `ps_stock` theo số trên form, cho mọi shop trong lượt.
  - Shop để trống hoặc sai ô tồn kho riêng vẫn xuất được nếu cân nặng / kích thước hợp lệ.
  - Test.
- **Không làm:** đổi mặc định 3369 của `SellerDefaults`; sửa ô tồn kho trên màn Xuất Excel; ghi số này vào `seller.json` hay đè `AccountForm.StockPerVariation` của shop; đổi cân nặng, kích thước, luật tồn 0 khi hết hàng; đổi pipeline upload / extension; commit, push, deploy.

## 3. Các bước thực hiện

1. **Ô trên form.** `AutoUploadDialogViewModel`:
   - Thêm tham số cuối constructor `string initialStockPerVariationText = "3369"` (giữ các lời gọi cũ biên dịch được).
   - Property `StockPerVariationText`, khởi tạo từ tham số (trim). `partial void OnStockPerVariationTextChanged` gọi `RefreshSummary` như `FromRowText`.
   - `ComputeValidationError`: sau kiểm dải dòng, parse ô này.
     - Rỗng (sau trim) → `Tồn kho mỗi phân loại: chưa nhập.`
     - Không phải số nguyên (cùng kiểu `int.TryParse` + `NumberStyles.AllowLeadingSign` + `CultureInfo.InvariantCulture`, không nhận dấu phẩy nghìn) → `Tồn kho mỗi phân loại: '{text}' không phải số nguyên.`
     - Ngoài `0`–`SellerDefaults.MaxStock` (999_999) → `Tồn kho mỗi phân loại phải trong 0–999.999.`
   - `BuildPlan`: ghi `StockPerVariation` (int đã parse) vào plan. `CanStart` đã chặn khi còn lỗi nên không parse lại kiểu nuốt lỗi.
   - `ChepODaChonTu` chép `StockPerVariationText`.
   - `CapNhatCoExportVaDieuKien` không đụng ô này. Cập nhật comment phương thức cho đúng.

2. **Plan.** `AutoUploadPlan` thêm `int StockPerVariation` ngay sau `DropOutOfStock`, trước `Shops`. Chỉ một chỗ `new AutoUploadPlan(` (`BuildPlan`).

3. **Giao diện.** `ProductManView.xaml`, khối File Excel nguồn của tab Upload nhiều shop, ngay trên checkbox «Bỏ SP / phân loại hết hàng»:
   - Nhãn `Tồn kho mỗi phân loại`.
   - `TextBox` bind `StockPerVariationText`, `UpdateSourceTrigger=PropertyChanged`, căn phải, rộng khoảng 120.
   - `AutomationProperties.Name="Tồn kho mỗi phân loại Upload nhiều shop"`.
   - Không dùng `GroupName` radio của màn khác. Không đụng ô tồn kho của màn Xuất Excel.

4. **Giữ số khi đổi tài khoản.** `ApDungTaiKhoanUploadNhieuShop`: khi `batBuoc` dựng form mới (đổi tài khoản, không gọi `ChepODaChonTu`), nếu form cũ còn thì gán `moi.StockPerVariationText = cu.StockPerVariationText` sau khi tạo. Cùng tài khoản đã được `ChepODaChonTu` chép. Lần mở đầu không có form cũ → `3369`. Không lưu `ui-state` / settings.

5. **Ghép Excel dùng số trên form.** Trong `CreateAutoUploadRunner`, sau `SellerFormMapper.ToAccount`:
   - Gán `acc.Defaults.StockPerVariation = plan.StockPerVariation` trên **bản snapshot của lượt** ( `ToAccount` không truyền `original` nên đây là bản mới, không phải object đang lưu).
   - Xoá khỏi `errs` mọi lỗi có cụm `tồn kho mỗi phân loại` (ô shop trống / không phải số).
   - `Defaults.Validate()`: bỏ qua lỗi tồn kho (số đã bị ghi đè bằng số form, đã validate). Vẫn thêm lỗi cân nặng và kích thước, kèm `form.DisplayName` như hiện tại.
   - Không sửa `AccountForm` đang mở, không gọi Save.
   - `ExportShopAsync` tiếp tục truyền `account.Defaults`. Nhờ bước trên, `ps_stock` = số form; `WeightGrams` / dài / rộng / cao giữ của shop. Không đụng nhánh Xuất Excel (`MainViewModel.Export.cs`, `MainViewModel.ExportBulk.cs`).

6. **Test** (xUnit, project `tests/Shopee.ProductMan.Tests`):
   - `AutoUploadDialogViewModelTests`: form mới có `StockPerVariationText == "3369"` và `BuildPlan()!.StockPerVariation == 3369`. `"120"` → plan 120. `""`, `"abc"`, `"-1"`, `"1000000"` → `CanStart == false`, `ValidationMessage` có «Tồn kho», `BuildPlan()` null. `"3.369"` cũng lỗi (không phải số nguyên invariant). `ChepODaChonTu` giữ `"120"`.
   - `MainViewModelUploadNhieuShopTests`: trong `ChuanBi`, shop đang xuất được — đặt `StockPerVariation` của shop đó thành `"77"`, `WeightGrams` `"250"` (và dài/rộng/cao hợp lệ nếu đang trống khiến validate cân nặng fail). Form `StockPerVariationText = "120"`. `CreateAutoUploadRunner` + `PrepareAsync` + `ExportShopAsync`. `export.Requests[0].Defaults.StockPerVariation == 120` và `WeightGrams == 250`. Sau lượt, ô shop vẫn `"77"` (không ghi đè form shop).
   - Thêm một case shop để `StockPerVariation = ""` nhưng cân nặng/kích thước hợp lệ: `ExportShopAsync` vẫn `Ok` và request tồn kho = số form (không còn chặn vì «chưa nhập» tồn kho).
   - Test cửa sổ đã có (`Visible`): thêm assert thấy automation name «Tồn kho mỗi phân loại Upload nhiều shop» khi đang ở tab Upload nhiều shop, và không thấy khi sang màn Xuất Excel.
   - Chạy tuần tự, không song song: `dotnet build` project đụng (`Shopee.ProductMan` hoặc solution nếu cần), rồi `dotnet test tests/Shopee.ProductMan.Tests`. Ghi số pass/fail vào mục báo cáo cuối plan.

## 4. Tiêu chí nghiệm thu

- [ ] Tab Upload nhiều shop có ô «Tồn kho mỗi phân loại», mặc định chữ `3369`. Số hợp lệ vào `AutoUploadPlan.StockPerVariation`. Rỗng / chữ / âm / trên 999.999 thì không chạy được và có câu lỗi.
- [ ] Request ghép Excel của lượt đó có `Defaults.StockPerVariation` bằng số ô, kể cả khi shop lưu số khác hoặc để trống ô tồn kho. Cân nặng shop không đổi. Ô tồn kho trên màn Xuất Excel của shop không bị ghi đè. File cấu hình seller không bị ghi số mới.
- [ ] Đổi tài khoản trên combo vẫn giữ số vừa gõ. Dựng lại form cùng tài khoản (`ChepODaChonTu`) cũng giữ số.
- [ ] Build 0 lỗi. `dotnet test tests/Shopee.ProductMan.Tests` không đỏ thêm so với trước đợt (ghi số passed/failed).

## 5. Rủi ro & lưu ý

- Đừng sửa `SellerDefaults.StockPerVariation = 3369`. Đó là mặc định shop mới. Ô form chỉ đè lúc ghép của tab này.
- Snapshot trong `CreateAutoUploadRunner` là bản `ToAccount` không `original`. Gán stock trên snapshot an toàn. Đừng gán lên `AccountForm.StockPerVariation`.
- Lọc lỗi theo cụm `tồn kho mỗi phân loại` (đúng chữ `SellerFormMapper.Int` ghép). Đừng nuốt lỗi cân nặng / kích thước.
- `0` là hợp lệ (trần `SellerDefaults.MaxStock`). Phân loại hết hàng vẫn có thể thành 0 ở mapper — không sửa mapper.
- Thêm field record `AutoUploadPlan` làm lệch constructor positional. Chỉ `BuildPlan` tạo plan. Chỗ đọc plan (`MoGia` trong test, host) không cần sửa nếu không destructure đủ tham số.
- `CreateAutoUploadDialogViewModel` không cần tham số mới nếu constructor VM có mặc định `"3369"`. Đường đổi tài khoản copy sau khi `new`.

---

## Báo cáo thực thi

Tab Upload nhiều shop có ô «Tồn kho mỗi phân loại» (mặc định chữ `3369`) ngay trên checkbox bỏ SP hết hàng. Số hợp lệ vào `AutoUploadPlan.StockPerVariation`. Rỗng / không phải số nguyên invariant (`abc`, `3.369`) / ngoài 0–999.999 thì không chạy và hiện đúng câu lỗi. Đổi tài khoản trên combo và dựng lại form cùng tài khoản (`ChepODaChonTu`) đều giữ số vừa gõ. Không lưu ui-state / settings.

Lượt ghép Excel gán số đó lên `Defaults.StockPerVariation` của bản `ToAccount` không `original` (snapshot của lượt). `ps_stock` theo số form; cân nặng và kích thước giữ của shop. Ô tồn kho trên form shop và `seller.json` không bị ghi. Shop để trống ô tồn kho riêng vẫn xuất nếu cân nặng / kích thước hợp lệ. Lỗi cân nặng vẫn chặn. Không đụng mapper, nhánh Xuất Excel, `SellerDefaults` mặc định 3369, pipeline upload.

Lệch nhỏ: `XemLaneGiuChoTests.Plan` cũng `new AutoUploadPlan` theo vị trí — thêm `3369` cho khớp field mới, không đổi hành vi test đó.

File đã sửa:

- `app/ProductMan/Shopee.ProductMan/AutoUploadDialogViewModel.cs`
- `app/ProductMan/Shopee.ProductMan/MainViewModel.UploadNhieuShop.cs`
- `app/ProductMan/Shopee.ProductMan/MainViewModel.UploadSp.cs`
- `app/ProductMan/Shopee.ProductMan/ProductManView.xaml`
- `app/ProductMan/Shopee.ProductMan/Services/AutoUploadContracts.cs`
- `tests/Shopee.ProductMan.Tests/AutoUploadDialogViewModelTests.cs`
- `tests/Shopee.ProductMan.Tests/MainViewModelUploadNhieuShopTests.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/XemLaneGiuChoTests.cs`

Build / test (lần lượt, không song song):

- `dotnet build app/ProductMan/Shopee.ProductMan/Shopee.ProductMan.csproj` → 0 lỗi, 0 cảnh báo
- `dotnet build tests/Shopee.ProductMan.XemLane.Tests` → 0 lỗi, 0 cảnh báo (chỉ biên dịch, không chạy test)
- `dotnet test tests/Shopee.ProductMan.Tests` → **706 passed, 0 failed, 0 skipped**

Việc chưa xong: không. Không commit, không push. Chưa chạy `Shopee.ProductMan.XemLane.Tests` (plan không yêu cầu).

### Vòng sửa phản biện

Số đã gõ bị trả về `3369` khi form đổi tài khoản mà không qua combo (`DongBoMacDinhUploadNhieuShop` gọi `ApDung` với `batBuoc: false`, AccountId khác nên không `Chep`). Cùng lỗ khi form bị gán null rồi dựng lại.

Sửa: mọi lần dựng form mới mà form cũ còn và không `Chep` thì gán `StockPerVariationText` từ form cũ (`else if (cu is not null)`). Thêm số nhớ trên `MainViewModel` (`_tonKhoUploadNhieuShop`, chỉ trong phiên): cập nhật khi ô đổi, `CreateAutoUploadDialogViewModel` truyền vào `initialStockPerVariationText`. Lần đầu chưa gõ vẫn `3369`. Không chép workbook/sheet/dòng/danh mục. Không ghi ui-state, không ghi seller.json.

`dotnet test tests/Shopee.ProductMan.Tests` → **708 passed, 0 failed, 0 skipped**.

File vòng này: `MainViewModel.UploadNhieuShop.cs`, `MainViewModel.UploadSp.cs`, `MainViewModelUploadNhieuShopTests.cs`, plan này.
