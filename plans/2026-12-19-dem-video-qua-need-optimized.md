# Đếm SP cần gắn video qua danh sách "Cần cải thiện" (need_optimized)

- **Ngày:** 2026-12-19
- **Trạng thái:** đang làm
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh

Bước lập kế hoạch gắn video (`prepareAttachVideo` trong `extensions/shopee-seller-sync/sync-core.js`, bản chép `extensions/shopee-orders/shared/seller-sync-core.js` phải khớp byte) gọi `get_product_info` từng SP (nghỉ 1–2 s) để biết SP đã có video chưa. Log thật: 1 shop 13 phút. `search_product_list` không có trường video (user đã gửi gói thật).

User tìm được API trang `portal/product/list/live/need_optimized`:

`GET /api/v3/opt/mpsku/list/v2/search_need_optimized_product_list?SPC_CDS=...&SPC_CDS_VER=2&page_size=48` — phân trang `data.page_info.cursor` (cùng kiểu `search_product_list`, thêm `&cursor=`), `data.page_info.total`.

Mỗi SP có `content_quality.task_list[]`; mục `id: 25, name: "video_include"`: `finished: false` = chưa có video, `true` = đã có. SP thiếu video còn nằm trong `lack_of_key_information_issue_list` (id 25). Shop mẫu: 479 SP đang bán, 99 SP trong need_optimized.

## 2. Luật

Áp cho phần **SP đang bán** của bước lập kế hoạch gắn video (cả `videoList` đếm và lệnh gắn có/không `itemIds`):

1. Đọc HẾT `search_need_optimized_product_list` (bộ đọc trang cursor như `collectLive`: chốt trang lặp, trang rỗng còn cursor = lỗi, 429 chờ + thử lại như luật đọc hiện có, có tiến độ theo trang).
2. SP đang bán có trong danh sách với task 25 `finished === false` → **chưa có video** (ứng viên, KHÔNG gọi `get_product_info` ở bước lập kế hoạch).
3. SP đang bán có task 25 `finished === true`, hoặc KHÔNG có trong danh sách need_optimized → **đã có video**, bỏ qua lý do "đã có video" (giống nhánh `videoKnown`).
4. SP có trong danh sách nhưng thiếu `content_quality` / không có task 25 / kiểu lạ → không đoán: rơi về `get_product_info` như cũ cho riêng SP đó.
5. Đọc need_optimized lỗi (không phải 429 hết lượt / 403) → rơi về đường cũ `get_product_info` cho cả shop, log rõ. 429 hết lượt / 403 → báo lỗi như đường cũ.
6. **Bản nháp** không gắn video (user chốt: khi upload lên sẽ hiển thị luôn, cái nào chưa hiển thị thì không cần). `prepareAttachVideo` **không đọc bản nháp**, không đưa bản nháp vào danh sách ứng viên, không gọi `get_product_info` cho bản nháp (chỉ xử lý SP đang bán).
7. Bước gắn thật (`attachVideoStep`) giữ nguyên chốt kiểm `get_product_info` + DOM trước khi lưu — không bao giờ gắn đè.
8. Giữ `maxPlanItems` / `listAll` như hiện có; số SP đếm (`videoList`) = số SP đang bán chưa có video sau luật trên.

## 3. Phạm vi

- **Làm:** hằng API mới, hàm đọc need_optimized, gắn vào `prepareAttachVideo`, đồng bộ bản chép `seller-sync-core.js`, test JS.
- **Không làm:** không đổi C#, không đổi Đồng bộ / Xoá nháp / Upload, không commit / push / publish, không tắt Suite / Brave.

## 4. Test (node --test, tuần tự)

- need_optimized 2 trang qua cursor: SP finished=false là ứng viên, finished=true và SP vắng mặt bị bỏ "đã có video", `get_product_info` KHÔNG được gọi cho SP đang bán.
- SP thiếu task 25 → gọi `get_product_info` riêng SP đó.
- Đọc need_optimized lỗi thường → rơi về đường cũ (gọi `get_product_info`).
- 429 khi đọc need_optimized → chờ + thử lại; hết lượt → lỗi 429 như cũ.
- Bản nháp bị bỏ qua ở bước lập kế hoạch gắn video (không đọc danh sách bản nháp, không đưa vào ứng viên, không gọi `get_product_info`).
- Hai bản sync-core khớp byte.
- Chạy lại: video-core, video-run, app-drive, flow-seller-app, video-flow, flow-product-sync và các file test của shopee-seller-sync bị ảnh hưởng.

## 5. Tiêu chí nghiệm thu

- [ ] Shop mẫu: SP đang bán không còn gọi `get_product_info` ở bước lập kế hoạch khi need_optimized đọc được.
- [ ] Luật 2–6 đúng, có test.
- [ ] Chốt gắn thật không đổi.
- [ ] Hai bản sync-core khớp byte; test xanh.

## 6. Rủi ro

- SP Shopee chưa chấm chất lượng mà vắng trong need_optimized sẽ bị coi là đã có video → không gắn. Ghi log số SP đang bán bị suy là "đã có video do vắng mặt" để user đối chiếu.

---

## Báo cáo thực thi (dev điền)

- **File sửa:** `extensions/shopee-seller-sync/sync-core.js`; chép nguyên byte sang `extensions/shopee-orders/shared/seller-sync-core.js` (280892 byte, `cmd /c fc /b` không lệch). UI/chữ luồng gắn video: `content.js`, `popup.js`, `popup.html`, `README.md`. Test: `video-core.test.mjs`, `video-flow.test.mjs`, `video-popup.test.mjs`, `app-drive.test.mjs`, `extension-files.test.mjs`. Không đổi `attachVideoStep`, không đổi Đồng bộ / Xoá nháp / Upload, không đổi C#, không commit.
- **Cách làm:** thêm `API.needOptimized` + `collectNeedOptimized` (page_size=48, cursor như `collectLive`, tiến độ theo trang, Huỷ giữa các trang). Sau khi đọc: `checkReadableIds` + `checkComplete("need_optimized")` — thiếu so với `total` hoặc không đọc được id thì ném và rơi về `get_product_info` cả shop; `products` rỗng + `total === 0` hợp lệ. `prepareAttachVideo` chỉ đọc SP đang bán: task 25 `finished === false` → ứng viên; `finished === true` → bỏ «đã có video» và ghi `videoKnown`; vắng mặt → bỏ «đã có video» nhưng **không** ghi `videoKnown`; thiếu task 25 → `get_product_info` riêng SP đó. Chỉ gọi need_optimized khi còn SP ready chưa nằm trong `known`. Lỗi đọc thường → fallback cả shop + log; 429 / 403 như cũ. Bản nháp không đọc / không vào ứng viên / không gọi `get_product_info`.
- **Test:** need_optimized 2 trang cursor; thiếu task 25; đọc thiếu so với total → fallback; rỗng total 0 hợp lệ; hint has ghi `videoKnown`, hint absent không ghi; lỗi thường fallback; 429 / 403; bản nháp bị bỏ qua ở lập kế hoạch; hai bản lõi khớp byte.
- **Lệnh + kết quả (tuần tự, 0 fail):**
  - `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` → 59 pass
  - `node --test extensions/shopee-seller-sync/tests/video-run.test.mjs` → 51 pass
  - `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` → 63 pass
  - `node --test extensions/shopee-seller-sync/tests/video-flow.test.mjs` → 21 pass
  - `node --test extensions/shopee-seller-sync/tests/extension-files.test.mjs` → 10 pass
  - `node --test extensions/shopee-seller-sync/tests/quiet.test.mjs` → 34 pass
  - `node --test extensions/shopee-seller-sync/tests/content.test.mjs` → 14 pass
  - `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` → 39 pass
  - `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` → 24 pass (có bài so byte)
- **Chưa làm / còn lại:** chưa chạy shop thật; SP vắng need_optimized vẫn bị bỏ qua lượt này (đã log số) nhưng không bị khóa vào `videoKnown`, lần lập kế hoạch sau vẫn kiểm lại. `attachVideoStep` vẫn nhận việc `kind: draft` nếu kế hoạch được giao sẵn.
