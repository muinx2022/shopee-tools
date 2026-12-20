# Vá lỗi gửi đúp `videoStart` làm ghi đè trạng thái lượt đang chạy (`app-drive.js`)

- **Ngày:** 2026-12-20
- **Trạng thái:** đang làm
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh

Khi máy nặng (vd chạy 3+ cửa sổ Brave), `flow-seller-app.js` gửi `videoStart` mà câu trả lời không về kịp trong 20s nên tự gửi lại `videoStart` (tối đa 3 lần).
Nếu lần 1 đã nhận và chuyển tab sang trang sửa SP (trang tải lại → `inst` mới), chốt chặn trong `app-drive.js` (`if (st && st.inst === inst)`) bị lọt:
- `videoStart` lần 2 ghi đè `VIDEO_KEY` thành `preparing` rồi chạy `videoPipeline` thứ 2;
- `prepareVideo` bị từ chối với lỗi `"đang có lượt gắn video chạy — chờ xong hoặc bấm Dừng gắn video"` rồi `failVideo(...)` ghi đè `VIDEO_KEY` thành `state: "failed"`;
- Khi lượt gắn thật chạy xong, `videoStatus` đọc phải `state: "failed"` nên báo lỗi oan về app.

## 2. Thiết kế

Chỉ sửa trong `extensions/shopee-seller-sync/app-drive.js` (+ test trong `extensions/shopee-seller-sync/tests/app-drive.test.mjs`):

1. **Trong `videoStart`:**
   - Kiểm tra `const bg = await ops.videoGet();` (không phụ thuộc `st.inst === inst`):
     - Nếu `bg?.active === true`: trả ngay `{ ok: true, started: true, already: true }` và **không** ghi đè `VIDEO_KEY`, **không** chạy `videoPipeline` thứ 2.
   - Giữ nguyên nhánh `st && st.inst === inst && (st.state === "preparing" || st.state === "confirming")` trả `{ ok: true, started: true, already: true }`.
2. **Bảo vệ ghi trạng thái trong `videoPipeline`:**
   - Trong `videoPipeline`, nếu `ops.prepareVideo` / `ops.confirmVideo` thất bại vì có lượt đang chạy (`bg?.active === true`), hoặc `read(VIDEO_KEY)` đã không còn là `inst` hiện tại (`cur?.inst !== inst`), thì **không** gọi `failVideo(...)` ghi đè lên trạng thái của lượt đang chạy.

## 3. Phạm vi

- **Làm:** `extensions/shopee-seller-sync/app-drive.js`, `extensions/shopee-seller-sync/tests/app-drive.test.mjs`.
- **Không làm:** không sửa C#, không sửa `sync-core.js`, không commit / push / publish, không tắt Suite / Brave.

## 4. Test & kiểm tra (chạy tuần tự)

- `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` (thêm test: `videoStart` lần 2 trên `inst` mới khi `bg.active === true` → trả `{ ok: true, started: true, already: true }`, không gọi `prepareVideo` lần 2, không ghi đè `VIDEO_KEY` thành `failed`; khi lượt thật xong, `videoStatus` trả đúng báo cáo `success: true`).
- `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs`
- `node --test extensions/shopee-seller-sync/tests/video-flow.test.mjs`

## 5. Tiêu chí nghiệm thu

- [ ] `videoStart` gửi lại khi `bg.active === true` (kể cả trang đã tải lại / `inst` khác) trả `already: true`, không gọi `prepareVideo` lần 2, không ghi đè trạng thái lượt đang chạy.
- [ ] Các bộ test JS liên quan xanh toàn bộ.

---

## Báo cáo thực thi (dev điền)

- **Người thực thi:** dev
- **Phạm vi đã sửa:** `extensions/shopee-seller-sync/app-drive.js`, `extensions/shopee-seller-sync/tests/app-drive.test.mjs`. Không sửa C#, không sửa `sync-core.js`, không commit / push / deploy / publish, không tắt Suite / Brave.

### Đã làm

1. **`videoStart`:** sau chốt Dừng-trước, gọi `ops.videoGet()` không phụ thuộc `st.inst === inst`. Nếu `bg?.active === true` thì trả `{ ok: true, started: true, already: true }`, không ghi đè `VIDEO_KEY`, không chạy `videoPipeline` thứ hai. Giữ nhánh cùng instance `preparing` / `confirming` trả `already: true`.
2. **`videoPipeline`:** `prepareVideo` / `confirmVideo` thất bại thì chỉ `failVideo` khi `VIDEO_KEY` vẫn thuộc `inst` hiện tại **và** background không còn `active`. Pipeline ném lỗi cũng đi cùng cổng. Trước khi ghi `nothing` / `started`, nếu sổ đã sang `inst` khác thì bỏ qua, không đè lượt đang chạy.
3. **Test:** thêm ca `videoStart` lần 2 trên `inst` mới khi `bg.active === true` → `already: true`, không gọi `prepareVideo` lần 2, `VIDEO_KEY` giữ `started` của lượt đầu; khi lượt thật xong, `videoStatus` trả `success: true`. Thêm ca pipeline không `failVideo` khi `bg.active` hoặc sổ đã sang `inst` khác. Chỉnh mock L4: `videoGet` bắt đầu `active: false`, chỉ `active: true` sau khi `confirmVideo` chạy — nếu không, chốt `bg.active` sẽ chặn luôn lần `videoStart` đầu của test cũ.

### Kiểm tra (dev tự chạy, tuần tự)

| Lệnh | Kết quả |
|---|---|
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | **65 pass, 0 fail** |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | **39 pass, 0 fail** |
| `node --test extensions/shopee-seller-sync/tests/video-flow.test.mjs` | **21 pass, 0 fail** |

### Còn lại

- Nghiệm thu / phản biện theo quy trình. Chưa commit.
- Không chạy Brave thật / không gửi `videoStart` trùng trên máy đang gắn video.
