# Plan: Dừng hiển thị bản nháp khi Shopee báo vượt hạn niêm yết

- **Ngày:** 2026-12-18
- **Trạng thái:** hoàn thành (chưa commit; còn 1 lỗ đếm khi bảng đang tải)
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

Trang Bản nháp của shop đã đầy chỗ niêm yết. Nút **Hiển thị** thanh dưới vẫn bấm được (lượt đang chạy báo «Vòng 2: bấm Hiển thị cho 2 SP», 2 dòng vẫn đang tick). Ngay dưới mỗi dòng vừa bấm, Shopee hiện thanh hồng chữ:

`The shop cannot create product because the product number exceeds shop listing limit`

SP không rời bản nháp. Vòng hiển thị trong `extensions/shopee-seller-sync/sync-core.js` (`publishUiStep`) chỉ đọc hộp thoại `.eds-modal` và thông báo `.eds-message, .eds-toast, .eds-notification`. Thanh hồng này không nằm ở đó, nên lượt không dừng: chờ làm mới tới 60 giây rồi còn bấm vòng sau, mãi tới khi 2 vòng liền không SP nào rời list.

Mục tiêu: hễ trang đang hiện câu đó thì dừng lượt hiển thị, không bấm Hiển thị thêm. Shop còn bấm được vài SP không đổi quyết định này.

## 2. Phạm vi

- **Làm:**
  - `makeDraftListUi`: đọc câu vượt hạn niêm yết trên phần tử đang hiện.
  - `publishUiStep`: dừng ngay khi thấy câu, trước vòng bấm kế và sau cú bấm hiện tại.
  - DOM giả + test trong `extensions/shopee-seller-sync/tests/draft-fake.mjs` và `publish.test.mjs`.
  - Một câu trong README, mục Hiển thị bản nháp.
  - Chép nguyên byte `sync-core.js` đè `extensions/shopee-orders/shared/seller-sync-core.js`.
- **Không làm:**
  - Không đổi `deleteUiStep`, không đổi `waitRefreshed` dùng chung (xoá cũng gọi hàm đó).
  - Không đoán class CSS của thanh hồng (chưa chụp HTML). Khớp chữ.
  - Không thêm câu tiếng Việt chưa thấy trên trang.
  - Không commit, không push.

## 3. Các bước thực hiện

1. **`ui.shopListingLimit()`** trong `makeDraftListUi`. Trả chữ đã chuẩn hoá (cắt 300) hoặc `null`.
   - Quét `querySelectorAll("*")`. Phần tử phải `hasArea` (cùng luật hộp thoại: phần tử cao 0 / ẩn không tính).
   - Chữ khớp `/exceeds shop listing limit/i` (đúng câu trên ảnh: «The shop cannot create product because the product number exceeds shop listing limit»).
   - Nếu nhiều phần tử khớp (cả khối cha), lấy phần tử có chữ ngắn nhất để không nuốt cả trang.
   - Không thấy → `null`.

2. **Dừng trong `publishUiStep` only.** Lý do: `Shopee không cho hiển thị: ` + chữ vừa đọc. `run.lastNote` = chữ đó. `ok` = `run.removed > 0` (cùng kiểu các chỗ «Shopee không cho hiển thị» khác: đã đưa được SP nào lên thì tóm tắt vẫn ✓ và có dòng «Đã hiển thị N SP trước khi Shopee chặn»; chưa đưa được SP nào thì ✗). Không bấm Xóa / Ẩn.
   - Sau khối kiểm tiến triển của lần bấm trước (đã cộng `removed`), trước khi tick / bấm vòng mới: thấy câu thì dừng, không tick, không bấm.
   - Ngay sau `clickFooterPublish` thành công, trước `handleModals`: thấy câu thì dừng.
   - Trong lúc chờ danh sách làm mới của riêng vòng hiển thị: mỗi vòng poll, nếu thấy câu thì dừng ngay, không chờ hết `refreshTimeoutMs`, không trả `{ end: null }` để vòng sau bấm tiếp. Logic «danh sách đã làm mới» giữ như `waitRefreshed` (đang tải rồi xong, dấu vân tay đổi, hoặc bảng trống). Đừng sửa hàm `waitRefreshed` vì vòng xoá dùng chung.

3. **DOM giả.** Thêm tùy chọn, mặc định tắt.
   - `listingLimitOnPublish: true`: bấm nút Hiển thị thanh dưới thì hiện một phần tử có diện tích, chữ đúng câu tiếng Anh ở trên, và **không** gỡ SP khỏi list.
   - `listingLimitVisible: true`: phần tử đó hiện sẵn từ đầu, trước mọi cú bấm.
   - `querySelectorAll("*")` trả phần tử này khi một trong hai cờ bật; tắt thì vẫn `[]` như cũ (để `draftCount` của test cũ không đổi).

4. **Test** trong `publish.test.mjs`:
   - Bấm Hiển thị xong mới hiện thanh: đúng 1 lần bấm, không lần 2, lý do chứa `exceeds shop listing limit`, không bấm Xóa/Ẩn. SP vẫn còn trong list.
   - Thanh hiện sẵn từ đầu: 0 lần bấm Hiển thị, cùng lý do.
   - Không bật cờ: test cũ «Chọn tất cả rồi bấm đến hết» vẫn bấm đủ, không dừng vì câu này.

5. **README.** Một câu ở mục Hiển thị: thấy thanh «exceeds shop listing limit» thì dừng, không bấm tiếp dù nút Hiển thị vẫn sáng.

6. **Chép byte** `sync-core.js` → `extensions/shopee-orders/shared/seller-sync-core.js`.

7. **Chạy** từng lệnh, từ gốc repo:
   - `node --test extensions/shopee-seller-sync/tests/publish.test.mjs`
   - `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs`
   - `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs`
   Ghi số pass/fail vào báo cáo. Không commit.

## 4. Tiêu chí nghiệm thu

- [ ] Sau cú bấm Hiển thị, trang hiện đúng câu trên ảnh và SP không rời list → dừng, không có cú bấm Hiển thị thứ hai, lý do có `exceeds shop listing limit`.
- [ ] Câu đã hiện sẵn trước khi tick → không bấm Hiển thị.
- [ ] Không có câu đó → vẫn hiển thị đến hết như cũ.
- [ ] Vòng xoá không thêm nhánh này (`waitRefreshed` không đổi).
- [ ] `shared/seller-sync-core.js` trùng byte `sync-core.js`.
- [ ] Ba lệnh trên xanh.

## 5. Rủi ro & lưu ý

- Khớp chữ, không khớp class. Câu tiếng Anh là đúng ảnh shop `alina99.store` (giao diện tiếng Việt nhưng thanh lỗi để nguyên tiếng Anh).
- Phần tử ẩn (hộp thoại cao 0) không được làm dừng.
- Dừng sau khi đã cộng SP thật sự rời list ở vòng trước. Đừng cộng các id vừa bấm mà vẫn còn trên list.

---

## Vòng sửa 1 (nghiệm thu)

`shopListingLimit` bỏ phần tử không `hasArea`, rồi đọc `textContent`. `textContent` của khối cha gồm cả chữ của con đang ẩn. Đã thử: con cao 0 và `display:none` mang đúng câu tiếng Anh, cha 1200×800 có diện tích. Hàm trả chữ của cha, lượt hiển thị dừng ngay, 0 lần bấm, SP còn nguyên. Plan đã chốt: phần tử ẩn không được làm dừng.

Sửa `shopListingLimit` trong `makeDraftListUi`. Không đổi chỗ gọi trong `publishUiStep`. Không đổi vòng xoá.

1. Một phần tử chỉ khớp khi `hasArea` và chữ **đang hiện** của nó khớp `/exceeds shop listing limit/i`. Chữ đang hiện = chữ các text node của chính nó, cộng chữ đang hiện của con cũng `hasArea`. Con không `hasArea` (cao 0, `display:none`, `visibility:hidden`, opacity 0) thì bỏ, không lấy `textContent` của con đó.
2. Phần tử không có `childNodes` (DOM giả thanh lỗi một nút): dùng `textContent` của chính nó, vì nó đã qua `hasArea`.
3. Nhiều phần tử khớp thì vẫn lấy chữ ngắn nhất, cắt 300.
4. Test mới: câu chỉ nằm trong con cao 0 / `display:none`, cha có diện tích và `textContent` chứa câu đó. `shopListingLimit()` là `null`. Lượt hiển thị vẫn bấm và hiển thị hết SP, không dừng vì câu này. Hai test thanh hiện thật (sau cú bấm, và hiện sẵn) vẫn đúng như cũ.
5. Chép lại byte. Chạy lại ba lệnh mục 3 bước 7. Không commit.

## Báo cáo thực thi

Đã sửa `extensions/shopee-seller-sync/sync-core.js` (chỉ `makeDraftListUi.shopListingLimit` và `publishUiStep`), chép nguyên byte sang `extensions/shopee-orders/shared/seller-sync-core.js`. DOM giả thêm `listingLimitOnPublish` và `listingLimitVisible` (mặc định tắt) trong `tests/draft-fake.mjs`. Hai test mới trong `tests/publish.test.mjs`. Một câu trong README, mục Hiển thị bản nháp. Không đổi `waitRefreshed`, không đổi `deleteUiStep`. Không commit.

Hành vi: `shopListingLimit()` quét `querySelectorAll("*")`, chỉ phần tử `hasArea`, khớp `/exceeds shop listing limit/i`, lấy chữ ngắn nhất đã chuẩn hoá (cắt 300), không thấy thì `null`. `publishUiStep` dừng với lý do `Shopee không cho hiển thị: ` + chữ đó, `run.lastNote` = chữ đó, `ok` = `run.removed > 0`. Dừng sau khi đã cộng SP rời list ở vòng trước (trước khi nghỉ / tick vòng mới, và lại ngay trước khi tick nếu câu xuất hiện trong lúc nghỉ), ngay sau `clickFooterPublish` thành công (trước `handleModals`), và mỗi vòng poll của chờ làm mới riêng vòng hiển thị (không chờ hết 60 giây, không trả `{ end: null }`). Không cộng id vừa bấm mà còn trên list. Không bấm Xóa / Ẩn. Hai vòng liền không tiến triển giữ nguyên.

Lệnh (từ gốc repo), từng lệnh một:

- `node --test extensions/shopee-seller-sync/tests/publish.test.mjs` — pass 44, fail 0
- `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs` — pass 20, fail 0
- `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` — pass 24, fail 0 (so byte hai file lõi)

Không còn lỗi.

### Vòng sửa 1

`shopListingLimit` không còn đọc `textContent` của phần tử có diện tích (chữ đó gồm cả con ẩn). Khớp chỉ khi `hasArea` và chữ đang hiện khớp `/exceeds shop listing limit/i`. Chữ đang hiện = text node của chính phần tử + chữ đang hiện của con cũng `hasArea`. Con cao 0 / `display:none` / `visibility:hidden` / opacity 0 thì bỏ. Không có `childNodes` (thanh giả một nút) thì vẫn dùng `textContent` của chính nó. Nhiều phần tử khớp thì lấy chữ ngắn nhất, cắt 300. Không đổi chỗ gọi trong `publishUiStep`, không đổi `waitRefreshed`, không đổi `deleteUiStep`. Đã chép nguyên byte sang `shared/seller-sync-core.js`. Không commit.

Test mới: câu chỉ nằm trong con cao 0 và `display:none`, cha 1200×800 có `textContent` chứa câu đó → `shopListingLimit()` là `null`, lượt vẫn bấm và hiển thị hết SP. Hai test thanh hiện thật giữ nguyên.

Lệnh (từ gốc repo):

- `node --test extensions/shopee-seller-sync/tests/publish.test.mjs` — pass 45, fail 0
- `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs` — pass 20, fail 0
- `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` — pass 24, fail 0 (so byte)

## Vòng sửa 2 (phản biện)

Hai lỗ.

1. `shopListingLimit` xét từng phần tử một. Thẻ con (`span`) nằm trong khối `opacity: 0`, hoặc khối `height: 0; overflow: hidden`, vẫn có hình chữ nhật riêng và opacity riêng là 1. Hàm trả câu đó và lượt dừng oan. `display:none` / `visibility:hidden` của tổ tiên thì con không có hình, nên không dính. Sửa: một phần tử chỉ được xét khi **chính nó và mọi tổ tiên** đều `hasArea`. Giữ luật chữ đang hiện (không lấy con không `hasArea`). Thanh đang hiện, tổ tiên cũng đang hiện, vẫn khớp. Test: cha `opacity: 0` (con span có rect riêng, opacity 1, đúng câu) và cha `height: 0; overflow: hidden` (con span rect riêng) → `shopListingLimit()` là `null`, lượt vẫn hiển thị hết. Test con cao 0 / `display:none` và hai test thanh hiện thật giữ nguyên.

2. `finishListingLimit` không cộng SP đã rời list trong chính vòng vừa bấm. Bấm 2 SP, 1 SP rời list, SP kia hiện thanh hồng, dừng giữa lúc chờ làm mới → `removed` vẫn 0, vòng đầu thành ✗. Khi dừng vì câu này mà `lastIds` còn (bước 1 của vòng sau chưa cộng): cộng id không còn trên list, không cộng id vẫn còn, rồi xóa `lastIds`. Bước 1 đã xóa `lastIds` rồi thì không cộng lại. Test: bấm 2, một id rời list rồi mới hiện câu → `removed` là 1, `ok` true, không bấm lần 2.

Không đổi `waitRefreshed`, không đổi `deleteUiStep`. Chép lại byte. Chạy lại ba lệnh. Không commit.

### Vòng sửa 2

`shopListingLimit` chỉ xét phần tử khi chính nó và mọi tổ tiên đều `hasArea`. Không có `parentElement` thì chỉ xét chính nó. Luật chữ đang hiện giữ nguyên (không lấy con không `hasArea`). `finishListingLimit`: `lastIds` còn thì cộng id không còn trên list, không cộng id vẫn còn, rồi xóa `lastIds`; `lastIds` rỗng thì không cộng lại. `ok` = `removed > 0`. Không đổi chỗ gọi, không đổi `waitRefreshed`, không đổi `deleteUiStep`. Đã chép nguyên byte. Không commit.

Test: cha `opacity: 0` và cha `height: 0; overflow: hidden`, span con có rect riêng → `shopListingLimit()` null, vẫn hiển thị hết. Bấm 2 SP, một id rời list rồi mới hiện câu → `removed` là 1, `ok` true, không bấm lần 2. Test con cao 0 / `display:none` và hai test thanh hiện thật giữ nguyên.

Lệnh (từ gốc repo):

- `node --test extensions/shopee-seller-sync/tests/publish.test.mjs` — pass 47, fail 0
- `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs` — pass 20, fail 0
- `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` — pass 24, fail 0 (so byte)

Phản biện vòng cuối: `finishListingLimit` cộng id không còn trong `ui.rows()` mà không kiểm bảng đang tải. Nếu câu hiện đúng lúc dòng tạm biến mất vì đang tải, mọi id vừa bấm bị tính đã rời list, `removed` thừa, `ok` có thể true sai. `stopped()` có chặn `loading` và bảng trống; hàm này thì không. Hết 2 lượt sửa, chưa vá. Sổ thêm: test con ẩn gộp cao 0 với display:none; lọc mọi tổ tiên `hasArea` có thể bỏ sót thanh nằm trong khung cao 0 nhưng tràn ra (chưa thấy DOM thật của thanh hồng).

