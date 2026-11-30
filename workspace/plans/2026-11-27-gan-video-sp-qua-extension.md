# GĐ11 — Gắn video cho SP trên Shopee, extension lái giao diện (plan 2026-11-27)

Plan gốc: mục GĐ11 trong `2026-11-17-app-dang-sp-shopee-mass-upload.md` (nguồn video, luật khoá video, dữ liệu mạng đã bắt 2026-11-27).
File này là plan chi tiết để code.

## User chốt

- Gắn cho **SP đang bán** và **bản nháp**. SP "Đã ẩn" chưa làm (ghi ngoài phạm vi).
- Bản nháp: gắn video xong bấm **"Hiển thị"** trên trang sửa, tức là đăng luôn SP đó. Lý do: trang nháp không có nút lưu nháp, còn
  "Lưu & Ẩn" biến nháp thành SP "Đã ẩn".
- Extension **lái giao diện** Seller Centre: gán file vào ô video, bấm Xác nhận ở hộp cắt video, chờ xử lý, bấm Lưu. Không tự dựng body
  lưu SP.
- **Đổi MD5 video theo shop.** Shopee tra trùng theo md5 (`preupload` trả `fingerprint_info`).

## Sự thật đã kiểm trên shop thật (2026-11-27)

- Ô video: `.video-manager input[type=file][accept="video/mp4"]`. Lúc trống, khối có chữ "Thêm video".
- Gán file xong Shopee mở `.eds-modal` có chữ "Chỉnh sửa Video". Nút chính là `button.eds-button--primary`, chữ "Xác nhận". Bấm xong
  mới tải lên.
- Trong lúc xử lý, khối video có chữ "Đang xử lý". Xong thì có `.video-manager .video-duration` (vd `00:18`).
- Nút lưu:
  - SP đang bán: "Cập nhật" → `POST /api/v3/product/update_product_info`.
  - Bản nháp: "Hiển thị". **Request chưa bắt**: lần chạy thật đầu tiên phải log path vào console.
  - Bấm bằng `button.click()` trong trang. Không bấm toạ độ, vì cửa sổ hẹp thì nút nằm ngoài khung.
  - Lưu xong trang tự chuyển về `/portal/product/list/...`.
- Header chống bot (`x-sap-sec`, `af-ac-enc-sz-token`, …) do SDK của trang tự gắn. Vì vậy chỉ trang bấm nút mới lưu được.
- `GET /api/v3/product/get_product_info?product_id=<id>&is_draft=<true|false>` trả `data.product_info.parent_sku` và
  `data.product_info.video_list` (mảng `{vid, video_id, thumb_url, duration, version}`). Đây là cách **duy nhất** để biết SP đã có
  video: các API danh sách SP không có trường video.
- Ghi chú đỏ "Quá chiều cao" (`error-message error-unactive`) ở phần vận chuyển không chặn lưu.

## Kiến trúc

```
Extension (tab Seller Centre)                         App Shopee Upload (cùng máy)
 popup / nút nổi "Gắn video"                            máy chủ cục bộ 127.0.0.1:<cổng>, X-Api-Token = token Hub
 background: điều phối lượt, giữ trạng thái  ── fetch ─> POST /api/video/plan  (SKU → itemId gốc → video trên ổ, lý do bỏ qua)
             ở chrome.storage.session        ── fetch ─> GET  /api/video/file  (mp4 đã đổi MD5 theo shop)
 content: làm 1 SP trên trang sửa đang mở
 page-bridge (MAIN): nghe response lưu SP
```

Background tải video, rồi chuyển cho content script theo từng mẩu. Lý do: content script gọi thẳng `127.0.0.1` từ trang https sẽ vướng
CORS và quyền truy cập mạng cục bộ của Chrome. Background có `host_permissions` cho `127.0.0.1`, nên không vướng.

## 11a — App Upload: máy chủ video cục bộ (C#)

Code nằm ở `Shopee.Core` (thư mục mới, vd `MassUpload/Video/`), để test được. `Shopee.Upload` chỉ bật/tắt và hiện trạng thái.

1. **Máy chủ**:
   - `HttpListener` chỉ nghe `http://127.0.0.1:<cổng>/`. Cổng mặc định 17890, đổi được trong cấu hình local của app.
   - Chạy suốt khi app mở.
   - Mọi request phải có `X-Api-Token` đúng token Hub app đang dùng, sai thì 401. Chưa cấu hình Hub thì không mở máy chủ, và app báo lý do.
   - CORS: không cần, vì chỉ background của extension gọi.
   - Cổng bị chiếm thì báo trên UI, không crash.
2. **`POST /api/video/plan`**:
   - Body `{ shopId, items:[{ productId, sku, kind:"live"|"draft" }] }`, tối đa 1000 dòng.
   - Trả `{ items:[{ productId, sku, status:"ready"|"skip", reason, itemIdGoc, bytes, durationSec }] }`.
   - Mỗi SKU, xét lần lượt, gặp lý do đầu tiên thì dừng:
     1. SKU → itemId gốc qua `UploadStore.FindExportedAsync(shopKeys: [], shopeeShopId: shopId, skus)`.
        - Không có: "SKU không có trong sổ đã xuất của shop".
        - Nhiều itemId khác nhau: "SKU ứng với nhiều SP gốc".
        - Dòng sổ thiếu `shopee_shop_id`: nếu `FindExportedAsync` hiện không tìm được thì người code báo lại, không tự đổi cách ghép shop.
     2. Có `<itemId>.json` (`VideoMeta.TryRead`) thì dùng. Không có:
        - có `.none.json`: lý do = `reasonCode`, mã lạ thì hiện nguyên văn;
        - không có gì: "chưa có video trên ổ".
     3. `WithinShopeeLimits = false`: lý do = `Reason` trong json.
     4. `.mp4` phải khớp `bytes` và `md5` của json. Lệch thì "video đang ghi dở / lệch".
     5. Khoá video (`LocalMediaIds.SameVideoId`) của `ShopeeVideoId` phải khớp mã video hiện tại của SP gốc trên Hub (raw qua
        `GetHarvestedByItemsAsync`; lấy mã video giống cách Harvest dựng `HarvestMediaPlan`). Các trường hợp bỏ qua:
        - khác khoá: "video trên ổ khác video hiện tại";
        - `null` (không so được): "không xác minh được video";
        - Hub lỗi: bỏ qua cả lô với lý do "không đọc được Hub". Không gắn video chưa xác minh.
     6. MP4 sau khi thêm hộp đệm (mục 4) vượt 30 MB: "quá 30 MB".
   - Kết quả "ready" kèm `bytes` (cỡ file sau đổi MD5) và `durationSec`.
3. **`GET /api/video/file?shopId=&itemId=`**:
   - Chạy lại đúng các kiểm ở mục 2 cho itemId đó. Không đạt thì trả 409 kèm lý do.
   - Đạt thì trả `video/mp4` là bytes đã đổi MD5. Không giữ file tạm: đọc, ghép, trả thẳng.
4. **Đổi MD5 không mã hoá lại hình**:
   - Đọc các hộp cấp đỉnh của MP4 (size 32 bit, `size==1` thì size 64 bit, `size==0` thì tới hết file). Chúng phải phủ **đúng tới hết
     file**. Không đúng thì bỏ qua với lý do "MP4 lạ, không đổi được MD5".
   - Thêm vào cuối file một hộp `free`: size 8+32 byte; payload 32 byte = HMAC-SHA256(khoá cố định trong code, `"{shopId}:{itemId}"`).
   - Cùng shop + cùng SP thì ra cùng md5, chạy lại không đổi. Khác shop thì khác md5.
5. **UI app**: một dòng trạng thái "Phục vụ video cho extension: 127.0.0.1:17890 / lỗi …" ở màn hợp lý (màn đồng bộ Shopee). Không thêm
   nút gì khác.
6. **Test (xUnit)**:
   - plan: mỗi lý do bỏ qua ở mục 2, kể cả `.json` và `.none.json` cùng có thì tin `.json`;
   - đổi MD5: md5 khác theo shop, cùng shop thì ổn định; các hộp gốc giữ nguyên byte; file hộp không phủ hết → bỏ qua;
     `size==1` / `size==0` đọc đúng;
   - máy chủ: sai/thiếu token → 401; `file` không đạt → 409; nghe đúng `127.0.0.1`.

## 11b — Extension: lượt "Gắn video"

1. **Nút**: khối "Gắn video" trong popup, và nút trên nút nổi. Dùng chung khoá toàn cục giữa các tab (`lock.js`, tên việc "gắn video").
   Đang đồng bộ / xoá / hiển thị thì không chạy được, và ngược lại.
2. **Đọc kế hoạch** (giống GĐ13/14):
   1. Gọi `shop_info`, đọc hết SP đang hoạt động và bản nháp bằng hàm đọc sẵn có, cùng các chốt "đọc đủ".
   2. Bản nháp: chỉ lấy dòng có `validation_flag & 16` và không trùng id SP đang bán (dùng lại hàm phân nhóm của GĐ13). Dòng còn lại bỏ qua,
      lý do "chưa đủ điều kiện hiển thị" / "trùng id SP đang bán".
   3. SP không có SKU: bỏ qua, lý do "không có SKU".
   4. Hỏi app `POST /api/video/plan` (cổng app lấy từ trang Cài đặt extension, mặc định 17890; token = token Hub sẵn có). App không trả lời
      thì báo "Chưa mở app Shopee Upload / sai cổng", không chạy.
   5. Với các dòng "ready", gọi `get_product_info` (nghỉ 0,3–0,8 giây giữa các lần). `video_list` không rỗng thì bỏ qua, lý do
      "đã có video". **Không bao giờ gắn đè.**
3. **Tóm tắt + xác nhận**:
   - Hiện "Sẽ gắn video cho X SP (A đang bán, B bản nháp — bản nháp sẽ được HIỂN THỊ (đăng)) của <shop> (shop_id N); bỏ qua Y".
   - Kèm số SP bỏ qua theo từng lý do, và nút "Chép danh sách bỏ qua" (SKU + lý do).
   - Có `planId`, giữ 3 phút, một kế hoạch một lúc, như GĐ13/14. Bấm **Xác nhận** mới chạy.
4. **Chạy**:
   - Background điều phối trên **chính tab đó**:
     1. lưu trạng thái lượt vào `chrome.storage.session` (tabId, shopId, hàng đợi, kết quả, cờ dừng);
     2. chuyển tab sang trang sửa của SP kế: `/portal/product/<id>` hoặc `/portal/product/unpublished/<id>`.
   - Content script nạp ở trang sửa thì hỏi background xem tab này có việc không. Có, và URL đúng SP đang chờ, thì làm **một SP**:
     1. Chờ `.video-manager input[type=file]` (≤ 45 giây). Phải gọi lại `shop_info` để chắc shop không đổi. Kiểm SKU trên trang bằng
        `get_product_info`: `parent_sku` phải trùng SKU trong kế hoạch. Lệch thì bỏ SP này.
     2. Khối video đã có `.video-duration` / ảnh / `video`: bỏ qua "đã có video".
     3. Xin background bytes video (background `GET /api/video/file`, chuyển cho content theo mẩu ≤ 1 MB). Dựng
        `File([..], "<sku>.mp4", {type:"video/mp4"})`, gán vào input bằng `DataTransfer`, bắn `change` (bubbles).
     4. Chờ modal "Chỉnh sửa Video" (≤ 20 giây), bấm "Xác nhận" trong đúng modal đó.
     5. Chờ `.video-duration` xuất hiện và chữ "Đang xử lý" mất (≤ 180 giây). Có thông báo lỗi tải lên thì SP lỗi, kèm chữ lỗi.
     6. Bấm nút lưu: "Cập nhật" (đang bán) hoặc "Hiển thị" (bản nháp). Tìm nút theo đúng chữ, nút phải hiện và không `disabled`.
     7. Xác nhận kết quả, ≤ 60 giây:
        - `page-bridge.js` (MAIN world) thêm phần **chỉ nghe**: với XHR/fetch POST tới `banhang.shopee.vn/api/v3/product/*` mà path
          không bắt đầu bằng `get_`, chuyển cho content `{path, status, code, product_id}`. Không chuyển body, cookie hay header.
        - Thành công = có response `code === 0` sau khi bấm.
        - Sau đó gọi `get_product_info(product_id trong response, is_draft=false)`. Phải thấy `video_list` không rỗng; không thấy thì ghi
          "đã lưu nhưng chưa thấy video".
        - Log path response vào console (`[seller-sync] gắn video lưu …`), để biết request của nút "Hiển thị".
        - Không có response, hoặc có modal/thông báo lỗi: SP lỗi, kèm chữ lỗi.
     8. Báo background. Background nghỉ ngẫu nhiên 3–6 giây rồi sang SP kế.
   - **Dừng**:
     - nút "Dừng" (popup + nút nổi): SP đang làm chạy cho xong, không sang SP kế;
     - **3 SP lỗi liên tiếp** thì tự dừng, báo "nghi giao diện Shopee đổi";
     - shop đổi giữa lượt thì dừng;
     - tab bị đóng thì lượt kết thúc. Lần sau đọc lại từ đầu; SP đã có video tự bị bỏ qua nhờ `get_product_info`.
   - Hết lượt thì tự đồng bộ lên Hub như bấm "Đồng bộ SP".
5. **Báo cáo**:
   - Dạng "Đã gắn X, lỗi Y, bỏ qua Z", kèm danh sách lỗi (SKU + lý do) và nút "Chép".
   - Popup đóng mở lại vẫn thấy tiến độ "SP x/y" và kết quả, vì nằm ở background.
6. **Cài đặt**: thêm ô "Cổng app Shopee Upload" (mặc định 17890) vào trang Cài đặt.
7. **Test (node, như các test sẵn có)**:
   - phân nhóm kế hoạch (bit 16, trùng id, không SKU, app trả skip, đã có video);
   - bước một SP trên DOM giả: thứ tự gán file → Xác nhận → chờ xử lý → bấm đúng nút theo loại SP;
   - timeout ở từng bước cho ra đúng lý do;
   - đã có video thì không gán file;
   - SKU lệch thì không gán;
   - xác nhận kết quả bằng tin của bridge: `code ≠ 0` là lỗi, không có tin là lỗi;
   - background: dừng, 3 lỗi liên tiếp, shop đổi, chuyển bytes theo mẩu ghép lại đúng;
   - `page-bridge` phần nghe: chỉ chuyển trường cho phép, bỏ qua path `get_*` và origin khác;
   - `extension-files`: manifest / hằng số khớp.
8. README: thêm mục "Gắn video".

## Chỉnh sau khi GĐ15 đợt 2 / 2b / 2c commit (2026-11-27, HEAD 4723c9b)

Extension đã đổi nhiều. Áp các điểm sau, đè lên phần 11b ở trên nếu vênh:

- **Vị trí nút**: popup và nút nổi giờ cùng thứ tự "Đồng bộ → ô kết quả chung → Yêu cầu từ app → Bản nháp → Vùng nguy hiểm".
  Thêm khối **"Video"** (nút "Gắn video cho SP có video") nằm **sau "Bản nháp", trước "Vùng nguy hiểm"**, ở cả popup và nút nổi,
  giữ đúng một thứ tự ở hai nơi. Kết quả hiện ở ô kết quả chung như các thao tác khác.
- **Khoá**: thêm loại `attachVideo` vào `LOCK_LABELS` (chữ "gắn video"). Lượt gắn video đi qua **nhiều lần chuyển trang**, nên
  heartbeat của content script chết mỗi lần chuyển. Khoá của lượt này phải do **background giữ và tự heartbeat** suốt lượt (hoặc cách
  tương đương), nhả khi lượt kết thúc / dừng / tab đóng. Không được để khoá hết hạn giữa lượt cho thao tác khác chen vào.
- **Service worker MV3 có thể bị tắt** giữa lượt. Trạng thái lượt nằm trong `chrome.storage.session`; worker dậy lại phải đọc tiếp
  được, hoặc kết thúc lượt rõ ràng ("lượt bị ngắt") chứ không treo im.
- **Tải lại trang (shouldReloadAfter)**: lượt gắn video tự chuyển trang, nên **không** đi qua cơ chế tải lại của đợt 2c. Hết lượt thì
  chuyển tab về danh sách SP (`/portal/product/list/all`), rồi hiện báo cáo; báo cáo phải còn sau khi chuyển trang (lấy từ background).
- Logic thuần (phân nhóm kế hoạch, tóm tắt, chọn nút theo loại SP, đọc tin bridge) đặt trong `sync-core.js` như các thao tác khác, để test
  node được. Gọi app cục bộ đặt ở background (có thể tách file mới `video-client.js`), không nhét vào `hub-client.js`.
- `host_permissions` đã có `http://127.0.0.1/*`; kiểm xem có phủ cổng 17890 không (Chrome bỏ qua cổng khi pattern không ghi cổng).
  Không phủ thì thêm pattern, không xin quyền rộng hơn.
- Phía app: màn "Đồng bộ Shopee" đã dựng lại thành tab (`MainWindow.xaml`, `MainViewModel.Shopee*.cs`). Dòng trạng thái máy chủ video
  đặt ở đó, không đổi bố cục khác.

## Nghiệm thu

- `dotnet build` + `dotnet test` workspace xanh. Test node của extension xanh.
- Mỗi tiêu chí ở 11a mục 6 và 11b mục 7 có test, và đổi ngược code thì test đó đỏ.
- Thử thật: user hoặc phiên chính chạy trên shop thử. Gắn 1 SP đang bán và 1 bản nháp đủ điều kiện, xác nhận bằng `get_product_info`.
  Ghi path request của nút "Hiển thị" vào plan gốc.

## Thứ tự và điều kiện bắt đầu

- **Chỉ bắt đầu code sau khi phiên đang làm GĐ15 đợt 2 commit xong.** Phiên đó đang sửa cùng các file: `content.js`, `background.js`,
  `popup.*`, `page-bridge.js`, `manifest.json`, `README.md`, `MainViewModel.Shopee*.cs`.
- 11a và 11b không chung file, có thể giao song song. Nếu cùng một thợ thì làm 11a trước, vì 11b gọi API của 11a.

## Ngoài phạm vi (ghi lại)

- SP "Đã ẩn": chưa gắn.
- B54473 (bản nháp thử, nay "Đã ẩn" và có video thử N0001) và B82627 (đang bán, có video thử N0003): user tự xử lý.

## Trạng thái 2026-11-27

- Code xong 11a + 11b, chưa commit, **chưa thử trên shop thật**. Test: extension 387/387, C# `MassUpload.Video` 79/79, `Shopee.Upload.Tests` 289/289.
- Đã qua nghiệm thu và 2 vòng phản biện. Đã sửa: lượt treo / khoá giữ mãi, kiểm lại trang trước khi gán và lưu, chốt "xong" ổn
  định 3 nhịp, bridge chỉ bọc khi nghe, SKU trùng (đếm theo id, không phân biệt hoa thường), trần 12 phút mỗi SP, hạn 30 giây mỗi
  lần đọc, bản nháp không chắc thì "chưa xác minh", quota `storage.session`.
- Lần thử thật đầu tiên phải ghi lại:
  - path request của nút "Hiển thị" (console `[seller-sync] gắn video lưu`);
  - bản nháp sau khi đăng có `product_id` mới không, nằm ở trường nào;
  - `busySelectors` có khớp nhầm phần tử luôn hiện không (log khi hết hạn chờ xử lý);
  - SDK chống bot có phản ứng với fetch/XHR bị bọc lúc nghe không.
- Sổ đã xuất thật: 6/22 dòng thiếu `shopee_shop_id`. SKU ở các dòng này sẽ bị bỏ qua "SKU không có trong sổ đã xuất của shop".
- Còn để ngỏ (nhỏ): `prepareAttachVideo` đọc không có hạn giờ; tab bị chuyển ra ngoài `/portal/product` giữa chừng chỉ bị
  phát hiện sau tối đa 5 phút; `minimum_chrome_version` 111 có quota `storage.session` 1 MB.
