# Plan: Hiển thị bản nháp vừa chỗ còn lại của shop

- **Ngày:** 2026-12-18
- **Trạng thái:** hoàn thành (chưa commit)
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

Nút **Hiển thị bản nháp** của extension `shopee-seller-sync` đứng ở trang Bản nháp, tick sản phẩm, bấm nút **Hiển thị** trên `.fix-footer .fix-operation`. Lõi nằm trong `extensions/shopee-seller-sync/sync-core.js` (`DRAFT_UI`, `makeDraftListUi`, `publishUiStep`). Bản chép nguyên byte: `extensions/shopee-orders/shared/seller-sync-core.js`.

Người dùng mô tả trang thật:

- Shop còn đủ chỗ: chọn cả trang (khoảng 20 SP) thì nút **Hiển thị** bấm được. Giữ nguyên đường «Chọn tất cả».
- Shop sắp hết chỗ: chọn 20 SP thì nút **Hiển thị** không bấm được. Chọn khoảng 10 SP thì bấm được. Thêm đúng 1 SP (11) — quá chỗ còn lại — thì lại không bấm được.
- Ô tick của SP vượt chỗ bị disable.
- Việc extension phải làm: bỏ hết tick, tick lại từng dòng từ trên xuống. Đến dòng mà ô tick bị disable thì bỏ dòng cuối (dòng vừa làm vượt giới hạn, nếu nó đã được tick) và bấm **Hiển thị** cho số SP còn lại, vừa đúng chỗ của shop.

Code hiện đã có nhánh «nút thanh dưới mờ thì bỏ tick rồi chọn dần» (`publishUiStep`, khoảng dòng 1854–1907) và test quota 10/20 đang xanh trên DOM giả. Trang thật vẫn kẹt ở lựa chọn 20 vì DOM giả không khớp tín hiệu Shopee đang dùng:

1. `isDisabled` (khoảng dòng 1511) chỉ coi là mờ khi `el.disabled === true`, class **đúng token** `disabled`, attribute `disabled`, hoặc `aria-disabled="true"`. Class `eds-button--disabled` không khớp `.includes("disabled")`. Nút EDS của Seller Centre mờ bằng class đó (cùng cách `flow-upload-products.js` đã nhận). Code tưởng nút còn sáng, gọi `click()`, Shopee không nhận, không vào nhánh chọn dần.
2. `rows()` không đọc ô tick bị khóa (`input.disabled`, `aria-disabled`, class `disabled` / `eds-checkbox--disabled` trên input hoặc label).
3. Chọn dần: tick một dòng mà ô không thành `checked` thì `finish(false, "không tick được dòng để chọn dần")`. Những dòng đã chọn vừa chỗ bị bỏ, không bấm Hiển thị.
4. `setAllChecked(true)` không tick hết mọi dòng thì `publishUiStep` dừng ngay «không tick được Chọn tất cả», không rơi xuống chọn dần. Ô phía dưới đã disable thì «Chọn tất cả» không bao giờ tick đủ 20.

Mục tiêu: khi lựa chọn hàng loạt làm nút Hiển thị không bấm được, hoặc ô tick kế tiếp đã disable, extension bỏ tick và chọn từng dòng đến đúng chỗ còn lại, rồi bấm Hiển thị. Shop còn đủ chỗ thì vẫn một lần «Chọn tất cả».

## 2. Phạm vi

- **Làm:**
  - `isDisabled` trong `makeDraftListUi` nhận thêm class token `eds-button--disabled` và `eds-checkbox--disabled`.
  - `rows()` trả thêm cờ ô tick có bị khóa hay không.
  - `publishUiStep`: chọn từng dòng dừng theo ô tick disable và theo nút Hiển thị không bấm được; không hủy cả lượt khi dòng vượt chỗ không tick được.
  - DOM giả + test mới trong `extensions/shopee-seller-sync/tests/draft-fake.mjs` và `publish.test.mjs`.
  - Một câu trong README mục Hiển thị bản nháp (đoạn chọn dần).
  - Chép nguyên byte `sync-core.js` đè `extensions/shopee-orders/shared/seller-sync-core.js`.
- **Không làm:**
  - Không đổi vòng xoá (`deleteUiStep`): không đổi luật dòng nào được tick, không đổi hộp thoại, không đổi cách đếm SP đã rời list. `isDisabled` chặt hơn là được (nút chỉ mang `eds-button--disabled` phải coi là mờ); không sửa luồng điều khiển của xoá.
  - Không đụng Xoá SP đang bán, không đụng API `publish_product`, không đụng app C#.
  - Không bỏ đường nhanh «tick N dòng theo số trong tooltip / suất còn trống» khi nút Hiển thị sau đó bấm được. Test «tooltip 69 / trang 100, tick một lượt» và «tooltip báo 69 nhưng thật 60, bỏ từ dưới lên còn 60» phải còn xanh.
  - Không commit, không push.

## 3. Các bước thực hiện

1. **`isDisabled`.** Coi là mờ nếu đã thỏa điều kiện cũ, hoặc danh sách class có token `eds-button--disabled` hoặc `eds-checkbox--disabled`. Không dùng `includes` trên cả chuỗi className (tránh khớp nhầm). `clickFooterPublish` nhờ đó từ chối nút chỉ mờ bằng class EDS.

2. **`rows()`.** Thêm `boxDisabled: boolean`. True khi input hoặc label của ô tick bị `isDisabled`. Dòng không có input → `boxDisabled: false` (giữ hành vi cũ, không bịa thêm khóa).

3. **Chọn trong `publishUiStep` (chỉ vòng hiển thị).**
   - Sau «Chọn tất cả» hoặc sau `pickByLimit`: nút Hiển thị bấm được thì đi tiếp như hiện tại.
   - Nút không bấm được, hoặc `setAllChecked(true)` thất bại mà (các dòng chưa tick có `boxDisabled`, hoặc đã có dòng tick nhưng nút Hiển thị không bấm được): bỏ tick hết, rồi chọn dần từ trên xuống. Không `finish` «không tick được Chọn tất cả» trong hai trường hợp đó. `setAllChecked(true)` thất bại mà không dòng nào khóa và cũng không phải nút mờ → giữ lỗi cũ.
   - Chọn dần, mỗi dòng có nút Hiển thị riêng đang sáng:
     - Ô đã `boxDisabled` trước khi tick → dừng. Giữ các dòng đã tick phía trên. Không bỏ dòng hợp lệ cuối. Không coi là lỗi.
     - Tick. Ô không thành `checked`: nếu lúc này `boxDisabled` → dừng, giữ các dòng trước, không `finish` «không tick được dòng». Nếu ô không khóa mà vẫn không checked → giữ lỗi cũ.
     - Ô đã checked, nhưng nút Hiển thị thanh dưới không bấm được, hoặc ô vừa tick chuyển thành `boxDisabled` → bỏ tick đúng dòng đó, dừng.
   - Hết vòng mà còn ≥ 1 dòng tick và nút Hiển thị bấm được → bấm Hiển thị (đường cũ phía dưới).
   - 0 dòng → dừng kèm lý do Shopee như hiện tại (`ok` nếu trước đó đã hiển thị được SP).
   - `backOff` (bỏ từ dưới lên khi nút cập nhật chậm / số tooltip lớn hơn số thật) giữ cho đường tooltip và cho cuối lượt chọn dần. Nếu một dòng không bỏ tick được vì ô khóa và nút vẫn không bấm được → không bấm Hiển thị; `finish` kèm lý do, không nuốt lỗi.

4. **DOM giả** (`draft-fake.mjs`), thêm tùy chọn, mặc định tắt để test cũ không đổi:
   - `edsDisable: true`: nút Hiển thị thanh dưới khi không hợp lệ chỉ có class `eds-button--disabled` (kèm `eds-button eds-button--primary`). Getter `disabled` trả `false`, không attribute `disabled`, không `aria-disabled`, không token class `disabled`. `click()` vẫn không đăng khi quá quota. Mục đích: `isDisabled` cũ phải tưởng nút còn sáng.
   - `lockBox: true`: khi số dòng đang tick ≥ `quota`, mọi dòng chưa tick có `input.disabled` và label mang class `eds-checkbox--disabled`. Bấm label dòng đó không thêm tick. Dòng đã tick vẫn bỏ tick được. «Chọn tất cả» vẫn tick hết id của trang (đúng câu «ext tick 20 rồi nút không bấm»).

5. **Test** trong `publish.test.mjs` (không nới test cũ):
   - 20 dòng, `quota: 10`, `edsDisable: true`, không `tipN`: lượt hiển thị bấm Hiển thị đúng 10 dòng đầu, không bấm khi đang tick quá 10, không bấm Xóa/Ẩn.
   - 20 dòng, `quota: 10`, `lockBox: true`: chọn dần dừng ở ô khóa, bấm Hiển thị đúng 10 dòng đầu, `end` không phải «không tick được dòng để chọn dần» và không phải «không tick được Chọn tất cả».
   - Shop đủ chỗ (`quota` ≥ 20, không khóa ô): vẫn một lần «Chọn tất cả», `rowClicks === 0`.
   - Tooltip 69 và backoff 69→60 vẫn đúng số dòng như test hiện có.

6. **README.** Trong đoạn chọn dần của Hiển thị bản nháp, thêm một câu: nút mờ cả khi class là `eds-button--disabled`; chọn dần dừng khi ô tick của dòng bị disable, bỏ dòng vừa vượt chỗ, rồi bấm Hiển thị cho số còn lại.

7. **Chép byte.** Sau khi sửa `sync-core.js`, copy đè nguyên file sang `extensions/shopee-orders/shared/seller-sync-core.js`. Không sửa tay file shared.

8. **Chạy** (từng lệnh một, từ gốc repo):
   - `node --test extensions/shopee-seller-sync/tests/publish.test.mjs`
   - `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs`
   - `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs`
   Ghi số test pass/fail vào mục báo cáo cuối plan. Không commit.

## 4. Tiêu chí nghiệm thu

- [ ] Chọn 20 SP khi shop chỉ còn 10 chỗ (nút chỉ mờ bằng `eds-button--disabled`, không attribute `disabled`) → bỏ tick, chọn từng dòng, bấm Hiển thị đúng 10, không bấm lúc đang chọn quá chỗ.
- [ ] Ô tick từ dòng thứ 11 trở đi bị disable khi đã tick đủ chỗ → không hủy lượt; bấm Hiển thị đúng 10 dòng đầu.
- [ ] Shop còn đủ chỗ cho cả trang → vẫn «Chọn tất cả» một lần, không tick từng dòng.
- [ ] Đường tooltip / backoff và vòng xoá không đổi hành vi (test cũ xanh).
- [ ] `shared/seller-sync-core.js` trùng byte `sync-core.js`.
- [ ] Ba lệnh test ở bước 8 xanh. Số đo ghi trong báo cáo.

## 5. Rủi ro & lưu ý

- «Bỏ cái cuối» chỉ áp cho dòng vừa làm nút Hiển thị không bấm được hoặc vừa làm ô tick của chính dòng đó bị khóa. Dòng kế tiếp đã khóa sẵn từ trước khi bấm thì không bỏ dòng hợp lệ ngay phía trên.
- Ô khóa mà không bỏ tick được, nút vẫn không bấm được: dừng, không gọi `click()` cho có.
- Sửa `isDisabled` dùng chung với vòng xoá. Đừng đổi nhánh `deleteUiStep`. Test xoá phải vẫn xanh.
- DOM giả mặc định (không `edsDisable`, không `lockBox`) phải giữ đúng hành vi test publish hiện có.

---

## Vòng sửa 1 (phản biện)

`pickByLimit` tick một lượt N dòng (N = số tooltip hoặc suất tự đếm). N lớn hơn chỗ thật và ô từ dòng vượt chỗ bị khóa (`lockBox`) thì `tickAll` không tick đủ, hàm `finish(false, "không tick được các dòng theo giới hạn")`. Không bấm Hiển thị dù các dòng đã tick vừa chỗ và nút đang sáng. Đã tái hiện: 100 dòng, tooltip 69, chỗ thật 60, `lockBox` → 0 lần bấm; `run.quota.left = 12` mà chỗ thật 10 → cũng 0 lần bấm. Test backoff 69→60 cũ vẫn xanh vì DOM giả mặc định không khóa ô.

Sửa chỉ đường này, trong `publishUiStep`. Không đổi vòng xoá.

1. `tickAll` thất bại mà trong số dòng định tick có dòng chưa tick và `boxDisabled`: không `finish` cả lượt.
   - Phần đã tick làm nút Hiển thị bấm được và còn ≥ 1 dòng → giữ đúng các dòng đang tick đó, bấm Hiển thị. Không bỏ dòng hợp lệ.
   - Nút vẫn không bấm được → bỏ tick hết, rồi chọn dần từng dòng (cùng luật ô khóa / bỏ dòng vừa vượt chỗ đã có). Không dừng ở «không tick được các dòng theo giới hạn».
2. `tickAll` thất bại mà không dòng nào `boxDisabled` → giữ lỗi cũ «không tick được các dòng theo giới hạn».
3. Cả hai chỗ gọi `pickByLimit` (suất tự đếm lúc đầu, và số trong tooltip sau khi nút mờ) đều đi qua luật này.
4. Test mới, `lockBox: true`:
   - 100 dòng, `quota: 60`, `tipN: 69` → bấm Hiển thị đúng 60 dòng đầu, không ra câu «không tick được các dòng theo giới hạn».
   - 20 dòng, `quota: 10`, `run.quota.left = 12` (dùng `quotaRun` sẵn có trong `publish.test.mjs`) → bấm Hiển thị đúng 10 dòng đầu.
5. Test cũ tooltip 69 không khóa ô, và backoff 69→60 không khóa ô, vẫn đúng 69 và 60.
6. Chép lại byte `shared/seller-sync-core.js`. Chạy lại ba lệnh test của mục 3 bước 8. Không commit.

Hai nhánh chưa có test (không sửa trong vòng này, ghi sổ): «Chọn tất cả» không tick hết vì ô khóa (`walkBecauseSelectFailed`) — DOM giả hiện vẫn tick hết khi bấm đầu bảng; ô đã tick mà không bỏ được (`blocked`).

## Báo cáo thực thi

Đã sửa `extensions/shopee-seller-sync/sync-core.js` (chỉ vòng hiển thị), chép nguyên byte sang `extensions/shopee-orders/shared/seller-sync-core.js`. DOM giả thêm `edsDisable` và `lockBox` (mặc định tắt) trong `tests/draft-fake.mjs`. Test mới trong `tests/publish.test.mjs`. Một câu trong README, đoạn chọn dần của Hiển thị bản nháp. Không đổi `deleteUiStep`. Không commit.

Hành vi: nút chỉ mang class `eds-button--disabled` bị coi là mờ (khớp token, không `includes` cả chuỗi class). `rows()` có `boxDisabled` khi input hoặc label ô tick bị khóa; dòng không có input thì `false`. Sau Chọn tất cả, nút Hiển thị không bấm được — hoặc Chọn tất cả không tick hết mà dòng chưa tick bị khóa / đã có dòng tick nhưng nút mờ — thì bỏ tick rồi chọn dần từ trên xuống. Ô đã khóa trước khi tick thì dừng, giữ các dòng trên. Dòng vừa tick làm nút mờ hoặc chính ô đó khóa thì bỏ tick đúng dòng đó. Hết chỗ mà không bỏ được ô khóa và nút vẫn mờ thì dừng, không bấm Hiển thị. Shop còn đủ chỗ vẫn một lần Chọn tất cả. Đường tooltip / backoff giữ nguyên.

Lệnh (từ gốc repo), lần chạy cuối:

- `node --test extensions/shopee-seller-sync/tests/publish.test.mjs` — pass 40, fail 0
- `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs` — pass 20, fail 0
- `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` — pass 24, fail 0

Không còn lỗi.

### Vòng sửa 1

`pickByLimit` trong `publishUiStep`: `tickAll` không tick đủ mà trong số dòng định tick có dòng chưa tick và `boxDisabled` thì không `finish` «không tick được các dòng theo giới hạn». Nút Hiển thị đang bấm được và còn ít nhất một dòng thì giữ đúng các dòng đang tick rồi bấm. Nút vẫn mờ thì bỏ tick hết và chọn dần (cùng luật ô khóa / bỏ dòng vừa vượt chỗ). Không dòng nào `boxDisabled` thì giữ lỗi cũ. Cả hai chỗ gọi `pickByLimit` đi qua luật này. Không đổi `deleteUiStep`, không sửa nhánh `walkBecauseSelectFailed` và `blocked`. Chép lại nguyên byte `shared/seller-sync-core.js`. Không commit.

Lệnh (từ gốc repo):

- `node --test extensions/shopee-seller-sync/tests/publish.test.mjs` — pass 42, fail 0
- `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs` — pass 20, fail 0
- `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` — pass 24, fail 0

Phản biện vòng 2 không thấy lỗ logic. Sổ: hai test tooltip 69 / suất 12 khi `lockBox` chỉ kiểm số dòng được bấm Hiển thị, chưa kiểm số cú tick. Một bản đi đường bỏ tick hết rồi chọn dần vẫn ra cùng 60 hoặc 10 dòng; số SP hiển thị vẫn đúng. Chưa có test riêng cho «ô khóa mà nút vẫn mờ» và «tick thiếu mà không ô nào khóa thì báo lỗi».
