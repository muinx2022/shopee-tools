# Plan: Upload nhiều shop — sổ chặn tự chọn Có

- **Ngày:** 2026-12-17
- **Trạng thái:** hoàn thành — chưa commit
- **Người lập:** phiên chính · **Người thực thi:** dev (`grok-4.7-xhigh`)

## 1. Bối cảnh & mục tiêu

Khi chạy tab **Upload nhiều shop**, thỉnh thoảng một shop gặp SP chỉ bị sổ SKU đã xuất chặn. `MassUploadExporter` ném `LedgerBlockedException`. Runner trong `MainViewModel.UploadSp.cs` (`ProductManAutoUploadRunner.ExportShopAsync`) bắt ngoại lệ đó và gọi `GiaiSoChoUploadNhieuShopAsync` → `ResolveLedgerBlockedAsync` (`MainViewModel.Export.cs`). Hàm này mở hộp **«Xuất lại SP của lượt cũ?»** qua `ConfirmUnlessShutdown(yesDefault: false, …)` — nút mặc định là **Không**. Lượt upload đứng chờ người bấm. Có = gỡ SKU khỏi sổ, xoá file `.xlsx` cũ của các lượt đó (đúng đường dẫn đã ghi), rồi xuất lại. Không = giữ sổ, lần chạy lại bỏ các SP đó.

Đây là hộp Có/Không duy nhất còn chặn đường upload nhiều shop. Các hộp khác của tab Xuất Excel (mẫu shop khác, shop chưa đồng bộ, Hub lỗi chống trùng, xuất cả SP đã có) không hiện trên đường này: request của runner đã đặt `AllowTemplateShopChange`, `AllowTemplateShopeeShopMismatch`, `AllowUnsyncedShopee` = true. Xuất hàng loạt trên tab Xuất Excel thì đặt `ReplaceLedgerBatches: true` ngay từ đầu nên cũng không hỏi hộp sổ.

Người dùng: không muốn đứng chờ bấm. Trên upload nhiều shop, coi như đã bấm **Có** và chạy tiếp. Không chỉ đổi nút mặc định của `MessageBox` — hộp vẫn chặn cho đến khi có người bấm hoặc Enter.

## 2. Phạm vi

- **Làm:** đường `GiaiSoChoUploadNhieuShopAsync` không mở hộp. Tự đi nhánh Có của `ResolveLedgerBlockedAsync` (gỡ sổ, xoá file `.xlsx` cũ đã ghi danh, xuất lại với `ReplaceLedgerBatches = true`). Ghi log. App đang đóng thì vẫn không gỡ sổ, không xoá file.
- **Không làm:** đổi hộp của tab Xuất Excel (vẫn hỏi, mặc định Không — `XuatLai_Co_…`, `XuatLai_Khong_…`, `XuatLai_HubLoiKhiXemTruoc_…`, `DongApGiuaLucXuat_LoiSoSkuDaXuat_…`); đổi xuất hàng loạt; đổi các hộp Có/Không khác; thêm công tắc cài đặt; đụng pipeline ghép Excel / extension / nghỉ 3–5 phút; commit, push, deploy.

## 3. Các bước thực hiện

1. `ResolveLedgerBlockedAsync` thêm tham số `bool tuChonCo = false`. Lời gọi từ `RunExportAsync` (tab Xuất Excel) không truyền — vẫn `ConfirmUnlessShutdown(yesDefault: false, "Xuất lại SP của lượt cũ?", …)`.
2. `GiaiSoChoUploadNhieuShopAsync` truyền `tuChonCo: true`.
3. Nhánh `tuChonCo` (sau khi đã xem trước Hub như hiện tại, để log còn cảnh báo):
   - `_shuttingDown` → không gọi `IExportPrompts`, không gỡ sổ, không xoá file. Log một dòng rằng đang đóng app nên giữ sổ. Return (runner vẫn chạy lại với `ReplaceLedgerBatches = true`, tức bỏ SP bị sổ — cùng lối an toàn của hộp khi đóng app).
   - Ngược lại → **không** gọi `Confirm` / `ConfirmDefaultYes`. Log một dòng bắt đầu bằng `[Auto Upload]` nói rõ tự chọn Có: số lượt cũ, tổng SP bị chặn, sẽ gỡ sổ và xoá file Excel cũ rồi xuất lại, không hiện hộp. Nếu preview của một lượt có `NotSyncedSinceExport` hoặc `HubError`, log thêm đúng ý cảnh báo đang có trong `BuildLedgerBlockedMessage` (chưa đồng bộ sau khi xuất → có thể đăng trùng; không hỏi được Hub). Rồi đi **nguyên** nhánh Có hiện có (gỡ sổ, xoá `.xlsx`, `warnings`).
4. Sửa comment trên `GiaiSoChoUploadNhieuShopAsync` và summary của `ResolveLedgerBlockedAsync`: upload nhiều shop không hỏi, tự chọn Có; tab Xuất Excel vẫn hỏi, mặc định Không.
5. Test trong `tests/Shopee.ProductMan.Tests/MainViewModelUploadNhieuShopTests.cs`:
   - `SoChan_HopCo_GoSkuCuaLuotCuRoiXuatLaiFile`: không còn kỳ vọng hộp. `prompts.TieuDe` rỗng. Vẫn gỡ `lot-alice`, request thứ hai `ReplaceLedgerBatches`, file xuất lại. `LogText` có câu tự chọn Có. Preview của test này `NotSyncedSinceExport = true` → log có cảnh báo chưa đồng bộ / đăng trùng.
   - `SoChan_HopKhong_GiuSoVaKhongCoFile`: đổi thành chứng minh hộp giả trả Không cũng **không** được hỏi và vẫn gỡ sổ (tự chọn Có). Đổi tên test cho khớp. Không giữ hành vi «bấm Không» trên đường upload.
   - Thêm một test: `ShutdownAsync` trước `ExportShopAsync` (cờ đóng app). `FakeExport.DisposeAsync` chỉ đếm, export sau đó vẫn chạy. Kỳ vọng: không hộp, `LedgerDeleted` rỗng, không xoá file nếu test có ghi file, request sau vẫn `ReplaceLedgerBatches`.
   - Test tab Xuất Excel ở `MainViewModelExportTests` không sửa kỳ vọng (vẫn hỏi).
6. Chạy tuần tự, không song song: `dotnet test tests/Shopee.ProductMan.Tests/Shopee.ProductMan.Tests.csproj`. Ghi số passed/failed vào báo cáo. Không cần project khác nếu chỉ đụng `Shopee.ProductMan` + test đó (build kèm lệnh test).

## 4. Tiêu chí nghiệm thu

- [ ] Upload nhiều shop gặp `LedgerBlockedException` không gọi `IExportPrompts.Confirm` / `ConfirmDefaultYes`. Sổ của các lượt bị chặn bị gỡ, file `.xlsx` đã ghi danh bị xoá theo đúng luật nhánh Có, rồi xuất lại.
- [ ] Log có dòng `[Auto Upload]` tự chọn Có. Lượt preview `NotSyncedSinceExport` hoặc `HubError` có thêm cảnh báo trong log.
- [ ] `_shuttingDown` trên đường upload: không hộp, không gỡ sổ, không xoá file.
- [ ] Tab Xuất Excel vẫn mở hộp «Xuất lại SP của lượt cũ?», mặc định Không. Bấm Không thì không gỡ sổ. Đóng app giữa lúc xuất vẫn không hỏi và không gỡ sổ.
- [ ] `dotnet test tests/Shopee.ProductMan.Tests/Shopee.ProductMan.Tests.csproj` không đỏ thêm so với trước đợt (ghi số).

## 5. Rủi ro & lưu ý

- Có nghĩa là gỡ sổ và xuất lại. Nếu một phần file của lượt cũ đã đẩy lên Shopee mà shop chưa đồng bộ sau lần xuất, SP có thể đăng trùng. Người dùng cố ý chọn lối này để lượt không đứng. Cảnh báo phải nằm trong log, không được nuốt.
- Đừng đổi `yesDefault` của hộp tab Xuất Excel thành Có. Hai đường dùng chung `ResolveLedgerBlockedAsync`; cờ `tuChonCo` chỉ bật từ `GiaiSoChoUploadNhieuShopAsync`.
- Xem trước Hub vẫn chạy trước khi tự chọn Có (để có cảnh báo). Lỗi xem trước một lượt không được chặn việc gỡ sổ — nhánh Có hiện tại đã vậy.
- Ngoài phạm vi (hộp khác, công tắc, pipeline) thì ghi sổ cuối plan, không làm.

---

## Báo cáo thực thi (dev điền sau khi xong)

### Đã sửa

- `app/ProductMan/Shopee.ProductMan/MainViewModel.Export.cs`: `ResolveLedgerBlockedAsync` thêm `tuChonCo = false`. Tab Xuất Excel không truyền cờ — vẫn `ConfirmUnlessShutdown(yesDefault: false, "Xuất lại SP của lượt cũ?", …)`. `tuChonCo` xem trước Hub như cũ rồi: đang đóng app thì một dòng log và return (không hộp, không gỡ sổ, không xoá file); không đóng thì log `[Auto Upload]` tự chọn Có, log thêm cảnh báo `NotSyncedSinceExport` / `HubError` đúng ý `BuildLedgerBlockedMessage`, rồi đi nguyên nhánh Có.
- `app/ProductMan/Shopee.ProductMan/MainViewModel.UploadSp.cs`: `GiaiSoChoUploadNhieuShopAsync` truyền `tuChonCo: true`. Sửa comment: upload nhiều shop không hỏi, tự chọn Có; tab Xuất Excel vẫn hỏi, mặc định Không.
- `tests/Shopee.ProductMan.Tests/MainViewModelUploadNhieuShopTests.cs`: `SoChan_HopCo_GoSkuCuaLuotCuRoiXuatLaiFile` không còn kỳ vọng hộp (`TieuDe` rỗng), vẫn gỡ `lot-alice`, request sau `ReplaceLedgerBatches`, file xuất lại; log có tự chọn Có và cảnh báo chưa đồng bộ / đăng trùng. Đổi `SoChan_HopKhong_GiuSoVaKhongCoFile` thành `SoChan_HopGiaTraKhong_KhongHoiVanGoSo`. Thêm `SoChan_ShutdownTruocXuat_KhongHopKhongGoSoKhongXoaFile`. Test tab Xuất Excel không sửa.

### Lệch so với plan

Không lệch hành vi. Chủ ý nhỏ:

- Dòng log lúc đóng app cũng mở đầu bằng `[Auto Upload]`. Plan chỉ bắt buộc tiền tố đó ở dòng tự chọn Có. Nội dung vẫn một dòng: đang đóng app nên giữ sổ, không gỡ, không xoá file.
- Test hộp giả trả Không: lần xuất lại của bản giả trả một file (bản cũ trả rỗng để mô phỏng bấm Không). Kỳ vọng mới là không hỏi, vẫn gỡ sổ, vẫn xuất lại — không giữ «không có file».
- Test đóng app còn khóa `Disposed >= 1` (DisposeAsync chỉ đếm), `FilesForgotten` rỗng, và đúng cụm log «Đang đóng app nên giữ sổ».
- Cảnh báo `HubError` có trong code (cùng câu «không hỏi được Hub»), chưa có test riêng — mục 3.5 chỉ yêu cầu test `NotSyncedSinceExport = true`.

### Test

Lệnh (tuần tự, một mình): `dotnet test tests/Shopee.ProductMan.Tests/Shopee.ProductMan.Tests.csproj` tại `D:\Projects\shopee-tools`. Exit 0.

Passed: 697. Failed: 0. Skipped: 0. Total: 697. Duration: 10 s.

### Sổ việc ngoài phạm vi

Không có.

---

## Vòng sửa 1 (2026-12-17)

Phản biện: bấm Dừng hoặc đóng app trong lúc xem trước Hub (và giữa vòng gỡ từng lượt) thì nhánh tự chọn Có vẫn gỡ sổ và xoá file. Cờ `_shuttingDown` chỉ xét một lần sau khi xem trước xong, không xét token của lượt. Trên app thật, huỷ lượt upload xảy ra trước khi `_shuttingDown` bật. Không sửa tab Xuất Excel. Không đổi quyết định «chưa đồng bộ vẫn tự chọn Có». Không đưa cảnh báo ra dòng trạng thái (plan chỉ yêu cầu log).

### Làm

1. `GiaiSoChoUploadNhieuShopAsync` truyền `ct` vào `ResolveLedgerBlockedAsync`. Tab Xuất Excel không truyền token (mặc định không huỷ) — vòng gỡ của tab đó giữ nguyên, không thêm chỗ dừng.
2. Chỉ khi `tuChonCo`, sau mỗi lần `await` xem trước và **trước** mỗi lượt trong vòng gỡ:
   - Token đã huỷ → không gỡ / không xoá thêm lượt nào. Log một dòng `[Auto Upload]` rằng lượt đã dừng nên giữ sổ phần còn lại. Ném `OperationCanceledException` để runner **không** xuất lại shop đó (`ExportShopAsync` đã rethrow OCE khi token huỷ).
   - Chỉ `_shuttingDown` (token chưa huỷ) → cùng việc không gỡ / không xoá thêm, log dòng giữ sổ như hiện tại, `return` (không ném). Runner chạy lại với `ReplaceLedgerBatches = true` và bỏ SP còn trong sổ — đúng lối an toàn đã chốt khi đóng app trước lúc gỡ.
   - Cả hai cùng lúc → coi như token huỷ (ném, không xuất lại).
3. `catch` quanh xem trước không được nuốt `OperationCanceledException` khi token của lượt đã huỷ. Nuốt rồi rơi xuống nhánh Có là sai.
4. Xem trước một lượt đang `await` thì không cắt được giữa chừng nếu API không nhận token. Truyền `ct` vào `PreviewUnblockBatchAsync` trên đường `tuChonCo` nếu chữ ký đã có `CancellationToken`. Sau khi await trả về vẫn phải xét token / đóng app **trước** khi gỡ.
5. Test (bản giả thêm cửa chờ, mặc định không chờ để test cũ không đổi):
   - Xem trước đang chờ: huỷ token, rồi thả cửa. Không gỡ sổ, file `.xlsx` cũ còn, không có request `ReplaceLedgerBatches`, `ExportShopAsync` ném vì huỷ. Nếu ai chuyển chỗ kiểm lên trước vòng xem trước thì test này đỏ.
   - Xem trước đang chờ: `ShutdownAsync` (chưa huỷ token runner), rồi thả cửa. Không gỡ sổ, file cũ còn, request sau `ReplaceLedgerBatches`.
   - Hai lượt cũ: gỡ lượt thứ nhất đang chờ, huỷ token, thả cửa. Lượt thứ nhất có thể đã gỡ (đã vào cửa). Lượt thứ hai không gỡ, file của lượt thứ hai còn. Không xuất lại.
   - Đường tự chọn Có có file `.xlsx` đã ghi danh: file đó bị xoá, sổ bị gỡ. Khóa luật xoá trên chính đường upload, không chỉ nhờ test tab Xuất Excel.
6. Chạy lại tuần tự `dotnet test tests/Shopee.ProductMan.Tests/Shopee.ProductMan.Tests.csproj`. Ghi số vào báo cáo vòng sửa. Không commit.

### Không làm

- Không bỏ tự chọn Có khi preview báo chưa đồng bộ.
- Không đổi chỗ hiện cảnh báo (vẫn log).
- Không đổi hộp tab Xuất Excel.

---

## Báo cáo vòng sửa 1

### Đã sửa

- `MainViewModel.UploadSp.cs`: `GiaiSoChoUploadNhieuShopAsync` truyền `ct` vào `ResolveLedgerBlockedAsync`.
- `MainViewModel.Export.cs`: chỉ khi `tuChonCo`, sau mỗi lần xem trước và trước mỗi lượt gỡ — token huỷ thì log `[Auto Upload] Lượt đã dừng nên giữ sổ phần còn lại…` và ném `OperationCanceledException` (không xuất lại); chỉ `_shuttingDown` thì log dòng giữ sổ như trước và return (runner vẫn `ReplaceLedgerBatches`). Cả hai thì ném. `catch` xem trước không nuốt `OperationCanceledException` khi token đã huỷ. Đường `tuChonCo` truyền `ct` vào `PreviewUnblockBatchAsync`. Tab Xuất Excel không truyền token, vòng gỡ không thêm chỗ dừng.
- `MainViewModelExportTests.FakeExport`: `PreviewGate` / `DeleteGate`, mặc định không chờ.
- `MainViewModelUploadNhieuShopTests.cs`: bốn test — huỷ giữa xem trước, đóng app giữa xem trước, huỷ giữa gỡ lượt đầu, và đường tự chọn Có xoá file `.xlsx` đã ghi danh.

### Hành vi

- Huỷ token giữa xem trước (cửa chờ thả sau khi huỷ): không gỡ sổ, file cũ còn, không có request `ReplaceLedgerBatches`, `ExportShopAsync` ném.
- Đóng app giữa xem trước, token runner chưa huỷ: không gỡ sổ, file cũ còn, request sau `ReplaceLedgerBatches`.
- Huỷ giữa lúc gỡ lượt thứ nhất (đã vào cửa): lượt đó gỡ xong (sổ + file của lượt đó). Lượt sau không gỡ, file lượt sau còn. Không xuất lại.
- Chưa đồng bộ vẫn tự chọn Có và vẫn xoá file `.xlsx` đã ghi danh.

### Lệch

Không lệch yêu cầu. Chủ ý nhỏ: khi dừng sau một lượt đã gỡ, các dòng log của lượt đó được ghi trước dòng «giữ sổ phần còn lại» (nếu không ghi thì mất dấu lượt đã vào cửa).

### Test

`dotnet test tests/Shopee.ProductMan.Tests/Shopee.ProductMan.Tests.csproj` tại `D:\Projects\shopee-tools`. Exit 0.

Passed: 701. Failed: 0. Skipped: 0. Total: 701. Duration: 12 s.

Không commit.

---

## Chốt (phiên chính)

Nghiệm thu vòng sửa 1 tự chạy lọc `MainViewModelUploadNhieuShopTests` + `MainViewModelExportTests`: Passed 80, Failed 0, Skipped 0, exit 0. Bảy mục vòng sửa đều đạt.

Phản biện vòng 2 không thấy lỗ cao hay trung bình. Hai điểm thấp để sổ, không sửa thêm:

- Huỷ đúng lúc đang gỡ lượt cuối: hàm trả về bình thường, runner còn gọi xuất lại một lần với token đã huỷ. Exporter ném hủy trước khi ghi file. Người dùng không mất file mới.
- Test huỷ giữa xem trước vẫn xanh nếu bỏ riêng chỗ kiểm ngay sau xem trước, vì chỗ kiểm trước vòng gỡ chặn thay. Nhánh catch không nuốt hủy chưa có test gọi vào.

Không commit.
