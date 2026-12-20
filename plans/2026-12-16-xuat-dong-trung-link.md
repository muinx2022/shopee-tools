# Plan: Xuất đủ dòng trùng link (tự thêm chữ cái SKU + đổi MD5 ảnh riêng từng dòng)

- **Ngày:** 2026-12-16
- **Trạng thái:** hoàn thành
- **Người lập:** Antigravity · **Người thực thi:** Antigravity

## 1. Bối cảnh & mục tiêu

Hiện tại khi xuất file Excel đăng hàng loạt Shopee (Product Man), file nguồn có 494 dòng (chứa nhiều dòng trùng link SP gốc — vd 3 dòng cùng 1 link) nhưng hệ thống khử trùng theo `item_id` ở bước đọc nguồn nên chỉ xuất tối đa 237 SP (bỏ 257 dòng trùng). Bước cào (Harvest → Hub) chỉ cần cào 237 bản JSON duy nhất là đủ; bước xuất Excel cần xuất đủ cả 494 dòng thành 494 SP.

Yêu cầu người dùng đã chốt:
1. **Mặc định bật** chế độ giữ tất cả dòng trùng link (thêm checkbox trên màn Xuất Excel mặc định BẬT để vẫn có thể tắt nếu cần).
2. **Tự gắn thêm chữ cái cho SKU khi trùng:** SKU hiện có dạng 5 số + 1 chữ cái; dòng đầu giữ nguyên SKU, dòng sau trùng SKU tự gắn thêm 1 chữ cái in hoa (`A`, `B`, …, `Z`, `AA`, `AB`…), bỏ qua mọi SKU đã có sẵn trong sheet; thực hiện tất định trên toàn bộ sheet trước khi cắt dải dòng để chống trùng và đồng bộ luôn nhất quán.
3. **Đổi MD5 ảnh khác nhau cho từng dòng/SKU trên cùng 1 shop** (cả đường kho ảnh gốc Hub lẫn đường dự phòng tải CDN), kể cả khi xuất dải dòng thành nhiều lượt. Thêm endpoint gom lô trên Hub (`POST /api/source-images/links-batch`) để xuất hàng trăm dòng trùng link chỉ tốn vài request HTTP; client tự rơi về `/api/source-images/links` nếu Hub cũ trả 404.

## 2. Phạm vi

- **Làm:**
  - `app/Shopee.Core/Coordination/HubRoutes.cs`, `SourceImageDtos.cs`, `HubClient.cs` + `server/Shopee.Hub.Web/Api/SourceImageEndpoints.cs`: thêm `POST /api/source-images/links-batch` (gom nhiều `(shopKey, ids)` trong 1 lần gọi; dùng lại `SourceImageLinkSigner.Sign` + `GET /api/v/{token}.{ext}` hiện có; `ImageScopeKey.ForVariant` đảm bảo độ dài ≤ 100 ký tự).
  - `app/Shopee.Core/MassUpload/Export/ExportSourceReader.cs`: thêm tham số `allowDuplicateLinks = true`, `ExportSourceRow.DuplicateIndex`; khi bật thì giữ mọi dòng trùng link, khử trùng SKU tất định bằng hậu tố chữ cái (`A`..`Z`, `AA`..), ghi chú trong `SkuWarnings`; tính trên toàn sheet trước khi cắt `fromRow..toRow`.
  - `app/Shopee.Core/MassUpload/MassUploadProduct.cs`, `MassUploadMapper.cs`, `MassUploadTemplateWriter.cs`: gắn `ParentSku` lên `MassUploadProduct` / `MassUploadFileEntry`; `Validate` kiểm trùng theo `ParentSku` (mã gom phân loại) thay vì `ItemId`.
  - `app/Shopee.Core/MassUpload/Images/UploadStore.cs`: cho phép `shopKey#...` (biến thể theo SKU) thuộc cùng lượt `export_batch`, thêm overload `GetEarliestExpiryAsync` nhận nhiều `(shopKey, sourceKey)` và mở rộng `RetryFailedAsync` gồm các biến thể `shopKey#*`.
  - `app/Shopee.Core/MassUpload/Export/MassUploadExporter.cs`: hỗ trợ `AllowDuplicateLinks = true` trên `MassUploadExportRequest`, cấp `scopeKey` riêng cho các dòng trùng link / trùng ảnh để có MD5 riêng cả đường Hub lẫn CDN, khử trùng `ItemId` khi gọi Hub `by-items`, bỏ `ToDictionary(ItemId)` khi ghi `exported_sku`, và khi `AllowDuplicateLinks = true` chống trùng sổ `exported_sku` theo SKU (kèm SKU số kiểu cũ `itemId.ToString()`) chứ không chặn nhầm theo `item_id_goc` của SKU khác.
  - `app/ProductMan/Shopee.ProductMan/` (`ExportService.cs`, `MainViewModel.Export.cs`, `MainViewModel.ExportBulk.cs`, `ProductManView.xaml`): nối `AllowDuplicateLinks = true`, truyền qua xuất lẻ & xuất hàng loạt, dùng `GetSourceImageLinksBatchAsync`, thêm checkbox mặc định bật.
  - Cập nhật & bổ sung test cho `Shopee.Hub.Web.Tests`, `Shopee.Core.Workspace.Tests`, `Shopee.ProductMan.Tests`.
- **Không làm:**
  - Không thay đổi bước cào Harvest (chỉ cần cào 1 lần mỗi link là đúng).
  - Không đổi định dạng token v2 hay route công khai `/api/v/{token}.{ext}` (tương thích ngược tuyệt đối với mọi file Excel đã xuất trước đó).
  - Không tự deploy lên VPS trong bước code (sẽ ghi hướng dẫn/đề nghị deploy Hub sau khi test xanh).

## 3. Các bước thực hiện

1. Cập nhật `HubRoutes.cs`, `SourceImageDtos.cs`, `SourceImageEndpoints.cs`, `HubClient.cs`: thêm `ImageScopeKey.ForVariant`, `SourceImagesLinksBatch`, endpoint `POST /api/source-images/links-batch` và `HubClient.GetSourceImageLinksBatchAsync` (tự fallback 404 → `GetSourceImageLinksAsync`).
2. Cập nhật `ExportSourceReader.cs`: thêm `DuplicateIndex` trên `ExportSourceRow`, `allowDuplicateLinks = true` trên `ReadAsync` / `ReadManyAsync` / `FromRange`, thuật toán gắn hậu tố chữ cái tất định (`A`..`Z`, `AA`..) bỏ qua mọi SKU đã có trên sheet; tính trên toàn sheet trước khi lọc dải `fromRow..toRow`.
3. Cập nhật `MassUploadProduct.cs`, `MassUploadMapper.cs`, `MassUploadTemplateWriter.cs`: thêm `ParentSku` (mặc định `null`), kiểm trùng lượt ghi theo `ProductKey` (SKU / cột `ps_sku_parent_short`, rơi về `ItemId` nếu không có).
4. Cập nhật `UploadStore.cs` và `MassUploadExporter.cs`:
   - `UploadStore`: nhận biến thể `shopKey#*` trong `RequireOpenBatch`, `RetryFailedAsync`, thêm `GetEarliestExpiryAsync` theo danh sách `(ShopKey, SourceKey)`.
   - `MassUploadExporter`: tính `scopeKey` cho từng dòng (`req.ShopKey` cho dòng đầu chưa trùng ảnh, `ImageScopeKey.ForVariant(req.ShopKey, row.Sku)` cho dòng `DuplicateIndex > 0` hoặc trùng ảnh với dòng trước); gọi Hub batch hoặc per-scope; hỗ trợ CDN fallback theo `(scopeKey, key)`; ghi `exported_sku` trực tiếp từ danh sách SP thực xuất; chống trùng sổ theo SKU + SKU kiểu cũ khi `AllowDuplicateLinks = true`.
5. Cập nhật `ExportService.cs`, `MainViewModel.Export.cs`, `MainViewModel.ExportBulk.cs`, `ProductManView.xaml`: nối `AllowDuplicateLinks` (mặc định `true`), truyền vào xuất lẻ + xuất hàng loạt + `ReadSourcesBatchAsync`, thêm checkbox `"Xuất dòng trùng link"` ở thanh hành động Xuất Excel.
6. Build toàn bộ `ShopeeTools.sln`, chạy test từng project (`Shopee.Hub.Web.Tests`, `Shopee.Core.Workspace.Tests`, `Shopee.ProductMan.Tests`), rà soát lại các đường biên (phản biện).

## 4. Tiêu chí nghiệm thu

- [x] File có 3 dòng cùng 1 link (dù trùng SKU hay khác SKU) xuất ra đủ 3 SP trong file Excel Shopee, với 3 SKU khác nhau (`X`, `XA`, `XB` nếu trùng SKU), áp đúng Tên / Mô tả / Giá đã sửa của từng dòng.
- [x] 3 SP cùng link trên cùng 1 shop có 3 URL ảnh Hub khác nhau và tải về ra 3 MD5 khác nhau (cả đường Hub lẫn đường CDN fallback); xuất lẻ theo dải dòng (`1..200` rồi `201..494`) vẫn ra SKU và MD5 khác nhau, không bị sổ `exported_sku` chặn nhầm.
- [x] Khi bỏ tick "Xuất dòng trùng link" (`AllowDuplicateLinks = false`), hành vi khử trùng cũ vẫn giữ nguyên.
- [x] Endpoint `POST /api/source-images/links-batch` validate đủ lỗi (400/503), trả đúng URL có chữ ký hợp lệ và MD5 khác nhau cho từng `ShopKey`; client tự fallback khi Hub trả 404.
- [x] `dotnet build ShopeeTools.sln` 0 lỗi, 0 cảnh báo; test `Shopee.Hub.Web.Tests` (196 pass / 0 fail), `Shopee.Core.Workspace.Tests` MassUpload+SourceImage (1085 pass / 0 fail), `Shopee.ProductMan.Tests` (676 pass / 0 fail).

## 5. Rủi ro & lưu ý

- SKU trùng trên sheet chỉ gắn thêm chữ cái khi `AllowDuplicateLinks = true`; cần đặt `reserved` gồm toàn bộ SKU thô của sheet trước khi sinh hậu tố để không bao giờ đụng SKU của dòng đứng sau.
- Đường Hub `POST /api/source-images/links-batch`: cần deploy lại `Shopee.Hub.Web` lên VPS để chạy nhanh theo lô, nhưng trong lúc chưa deploy client tự fallback về `/api/source-images/links` nên vẫn đổi được MD5 riêng mà không lỗi.
- `PreviewUnblockBatchAsync` cũng cần kiểm trùng sổ theo SKU + SKU số cũ (không chặn nhầm theo `item_id_goc` của SKU anh em khác).
