# Plan: Nút "Xuất Excel" cho lưới Đồng bộ Shopee

- **Ngày:** 2026-12-11
- **Trạng thái:** hoàn thành
- **Người lập:** Fable · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

Người dùng: "thêm 1 nút export xls dữ liệu theo lưới, vd đang toàn bộ thì sẽ export toàn bộ, nếu filter thì sẽ export list filter" (màn "ĐỒNG BỘ SHOPEE" của Product Man). Lưới có phân trang (`_filteredRows` = toàn bộ dòng sau lọc, `ShopeeProducts` = trang hiện tại) và bộ cột đổi theo tab (`ShopeeCot`).

## 2. Phạm vi

- **Làm:** nút "Xuất Excel" ở hàng phân trang dưới lưới (cạnh tổng SP sau lọc); xuất MỌI trang của lưới đã lọc, đúng thứ tự, đúng bộ cột đang hiện.
- **Không làm:** ô tick / nút "Mở" (thuần giao diện), ảnh bìa (lưới không hiện), xuất theo trang; không thêm NuGet (dùng ClosedXML sẵn có của Shopee.Core).

## 3. Các bước thực hiện

1. `Services/LuoiShopeeXlsx.cs`: dựng THUẦN `CotCho(ShopeeCot, coGiaKhacNhau)` + `Dung(dòng, cột, tênSheet)` → `XLWorkbook` (+ `Ghi`, `TenSheet`, `TenFileMacDinh`). Id / SKU là ô chữ (định dạng `@`), Giá / Tồn / Số đơn là số, ngày là ô ngày `dd/MM/yyyy HH:mm` (Hạn sửa: `dd/MM/yyyy`), tiêu đề đậm + cố định + bộ lọc, độ rộng cột 8–60. Lý do vi phạm = phần NGẮN, cột "Hướng dẫn" = phần chi tiết (`SellerShopViolation.Split`). Thêm cột "Giá cao nhất" khi có SP giá min ≠ max (lưới hiện "min–max").
2. `MainViewModel.XuatLuoi.cs`: `XuatLuoiCommand` (bật khi lưới có dòng và không đang xuất; làm mới trong `ShowPage`); chụp dòng + cột trên UI TRƯỚC khi hỏi chỗ lưu; ghi bằng `Task.Run`; thành công ⇒ log "Đã xuất N dòng → đường dẫn" (không hộp thoại); lỗi ⇒ log + `ShowError`. Tên file `<shop>-<bộ lọc>-yyyyMMdd-HHmm.xlsx`; thư mục mặc định = `Settings.ExportDirectory` nếu tồn tại, không thì Documents.
3. `IExportPrompts` thêm `PickSaveFile` + `ShowError` (mặc định trống ⇒ bản giả cũ vẫn biên dịch); `WpfExportPrompts` cài `SaveFileDialog` / MessageBox. `ShopeeProductRow.Sale` (internal) cho ngày / số bán thật. XAML: nút ở WrapPanel phân trang.

## 4. Tiêu chí nghiệm thu

- [x] `tests/Shopee.ProductMan.Tests/XuatLuoiTests.cs` (8 test): tất cả vs lọc (đếm + thứ tự, nhiều trang), bộ cột live vs vi phạm, kiểu ô, tách "Hướng dẫn", lưới rỗng ⇒ nút tắt, chụp dòng trước hộp thoại, file đang khoá ⇒ log + hộp thoại + không đổ, huỷ hộp thoại, tên file / sheet.
- [x] Build 0 lỗi, không cảnh báo mới; test ProductMan xanh.

- [x] Sửa phản biện (2026-12-11): nút tắt khi đang tải / lần tải lỗi (`!SpDangTai && !SpLoi`, làm mới theo `TrangThaiTaiSp`); ô > 32.767 ký tự bị cắt (không cắt đôi cặp thay thế); tên sheet không cắt đôi emoji; đuôi bắt buộc .xlsx (`ChuanHoaDuoiXlsx`: .xls ⇒ .xlsx, log ghi đúng đường dẫn đã ghi, đường dẫn đổi mà file đã có ⇒ hỏi ghi đè); gợi ý "file đang mở" chỉ với IOException / UnauthorizedAccessException. Test XuatLuoiTests 8 ⇒ 18 (công thức, Xem đã chọn, đang tải, ô dài, sheet, .xls).

## 5. Rủi ro & lưu ý

- "Bán gần nhất" là ô ngày khi có đơn, nếu không là chữ giải thích ("chưa có đơn"…) như lưới. Cột "Cập nhật" của lưới đang bind `Modified` nên file xuất cùng giá trị.
- Không xuất khi đang đọc lại SP? Không chặn: file phản ánh lưới tại lúc bấm nút.
