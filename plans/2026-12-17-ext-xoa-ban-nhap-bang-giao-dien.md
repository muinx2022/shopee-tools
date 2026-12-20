# Plan: Extension xoá bản nháp bằng giao diện (chọn list → bấm Xóa)

- **Ngày:** 2026-12-17
- **Trạng thái:** xong 2 vòng sửa, chưa commit — còn 2 lỗ phụ thuộc trang thật (sổ)
- **Người lập:** phiên chính · **Người thực thi:** dev (`grok-4.7-xhigh`)

## 1. Bối cảnh & mục tiêu

Nút **Hiển thị bản nháp** của extension `shopee-seller-sync` đã bỏ API `publish_product`. Nó đứng ở trang Bản nháp (`/portal/product/list/unpublished/draft`), tick sản phẩm trên danh sách, bấm đúng nút **Hiển thị** của thanh dưới (`.fix-footer .fix-operation`), xử lý hộp thoại, rồi lặp sau mỗi lần Shopee làm mới. Lõi nằm trong `extensions/shopee-seller-sync/sync-core.js`: `DRAFT_UI`, `makeDraftListUi`, `publishUiStep`, `runPublishUi`. Nút Hiển thị chỉ nhận **đúng chữ "Hiển thị" + class `eds-button--primary`**. Comment và `pickModalButton` cố ý **không bao giờ** bấm Xóa / Ẩn; hộp thoại có chữ "xoá" thì dừng.

Nút **Xoá bản nháp** vẫn đi API: `prepareDelete` đọc hết bản nháp, user (popup / nút nổi) **gõ đúng số**, `confirmDelete` POST `delete_product`. App Product Man (ribbon «Xoá bản nháp») gọi cùng đường qua `app-drive.js` `deleteDraftsStart` → `prepareDelete` + `confirmDelete(số đếm, planId)`. App đã hỏi xác nhận một lần ở C# trước khi mở cửa sổ xem.

Người dùng muốn **phần extension**: xoá bản nháp **làm tương tự hiển thị bản nháp** — cũng chọn sản phẩm từ list, sau đó bấm nút **Xóa** trên thanh dưới. HTML thanh dưới thật (khi đã chọn 20 SP):

- `.fix-footer .fix-operation` có ba nút cạnh nhau: **Xóa** (`eds-button eds-button--normal`, không primary), **Ẩn** (cùng class normal), **Hiển thị** (`eds-button--primary`, nằm trong `.eds-popover`).
- Chữ đếm: `.fix-selected-text .count`. Có dòng «Bao gồm N sản phẩm có rủi ro» — đó là cảnh báo, không phải lý do dừng.

Mục tiêu: đường **Xoá bản nháp** (nút nổi, popup, và `deleteDraftsStart` của app) lái giao diện: chọn SP trên list Bản nháp rồi bấm đúng nút **Xóa**, lặp tới khi hết. Không POST `delete_product` cho việc này nữa. Đường **Hiển thị** vẫn cấm bấm Xóa / Ẩn. Đường **Xoá SP đang bán** không đổi.

## 2. Phạm vi

- **Làm:**
  - Lõi UI xoá trong `sync-core.js` (nguồn). Chép nguyên byte sang `extensions/shopee-orders/shared/seller-sync-core.js` (test `flow-product-sync.test.mjs` so byte).
  - Nối `content.js`, `popup.js`, `app-drive.js`: Xoá bản nháp đi vòng UI, sống qua tải lại trang như Hiển thị.
  - `flow-seller-app.js`: chữ tiến độ của `deleteDrafts` khớp pha mới (chuẩn bị / đang chuyển trang / đang xoá), không còn câu «Đang đọc bản nháp để lập kế hoạch xoá…».
  - Test DOM giả + sửa test app-drive / popup / content nào đang khẳng định Xoá bản nháp gõ số rồi POST.
  - Đoạn README của Xoá bản nháp (không viết lại mục Xoá SP đang bán).
- **Không làm:**
  - Không đổi Xoá SP đang bán (Hub, gõ số, POST qua page-bridge).
  - Không nới `clickFooterPublish` / `pickModalButton` để lượt Hiển thị có thể bấm Xóa hoặc xác nhận hộp có chữ xoá.
  - Không bấm nút **Ẩn**. Không bấm **Hiển thị** trong lượt xoá.
  - Không đổi app C# (ribbon, host, câu xác nhận). Giữ lệnh `deleteDraftsStart` / `deleteDraftsStatus` / `deleteDraftsStop` và các trường `success`, `nothing`, `text`, `reason`, `loai`, `count` để app đọc được.
  - Không xoá hàm API `prepareDeleteDrafts` / `deleteDrafts` nếu test đơn vị vẫn gọi trực tiếp — chỉ **ngắt** khỏi nút, popup và `deleteDraftsStart`.
  - Không commit, không push.

## 3. Các bước thực hiện

1. **Nút Xóa trên thanh dưới** (`makeDraftListUi` trong `sync-core.js`). Thêm hàm tìm nút trong `.fix-footer .fix-operation button`: chữ đã chuẩn hoá **đúng** `Xóa`, phần tử đang hiện. Không đòi class primary (nút Xóa là `eds-button--normal`). Không nhận «Ẩn», «Hiển thị», «Xoá» viết khác nếu chữ trên trang là «Xóa» — khớp đúng chữ người dùng đưa (`Xóa`). `clickFooterDelete` chỉ `click()` khi tìm được nút đó và nó không disabled. `clickFooterPublish` giữ nguyên (Hiển thị + primary).

2. **Chọn sản phẩm — cùng list với Hiển thị, không lọc theo nút Hiển thị.** Tái dùng tick đầu bảng (`.draft-product-list-table-header`) và tick từng dòng. Không dùng hạn mức đăng bán, không bỏ dòng chỉ vì nút Hiển thị của dòng đang mờ. Dòng «sản phẩm có rủi ro» không làm dừng và không bỏ tick.
   - Tick «Chọn tất cả». Chờ thanh dưới hiện và nút Xóa.
   - Nút Xóa sáng → giữ nguyên lựa chọn.
   - Nút Xóa mờ: bỏ tick hết, chọn dần từ trên xuống tới khi nút Xóa sáng (cùng kiểu nghỉ / chờ / bỏ tick dòng vừa làm nút mờ như Hiển thị). Dòng có nút hành động riêng chữ «Xóa» mà đang mờ thì không tick dòng đó. Hết dòng mà nút vẫn mờ → dừng, ghi lý do Shopee (popover), không bấm gì.
   - Không bấm «trang sau» bằng cách đụng Hiển thị. Nếu trang này không có dòng nào tick được mà còn trang sau, được bấm nút trang sau như Hiển thị rồi làm lại.

3. **Vòng xoá** `deleteUiStep` / `runDeleteUi`, tách khỏi `publishUiStep` (đừng thêm cờ vào vòng Hiển thị). Trạng thái riêng, khoá sessionStorage riêng (không dùng `seller-sync-ui-publish-run`), ví dụ `seller-sync-ui-delete-run`. Cùng ý với Hiển thị:
   - Chờ bảng tải xong; lần đầu ghi số bản nháp.
   - Kiểm id vừa bấm đã rời list chưa; 2 vòng liền không ai rời → dừng.
   - List trống → xong, lý do hết bản nháp.
   - Nghỉ 5–10 giây từ vòng thứ hai (`LIMITS.publishDelayMinMs/MaxMs`). Dừng có tác dụng trong lúc nghỉ.
   - Chọn (bước 2) → lưu `lastIds` **trước** khi bấm → `clickFooterDelete`.
   - Cùng một bộ id bị bấm quá `repeatLimit` (3) mà vẫn còn → dừng.
   - Trần vòng `maxRounds`, `noProgressStop` giữ như `PUBLISH_UI`.
   - Chờ danh sách làm mới (tải lại hẳn hoặc đổi tại chỗ). Hết hạn mà SP còn nguyên → tính là không tiến triển.

4. **Hộp thoại sau khi bấm Xóa — bộ chọn riêng, không gọi `pickModalButton`.** `pickModalButton` coi mọi hộp có chữ xoá là nguy hiểm và từ chối; lượt Hiển thị phải giữ hành vi đó.
   - Chờ `.eds-modal` đang mở (cùng luật diện tích với Hiển thị).
   - Bấm nút đang hiện, không disabled, chữ đúng **«Xóa»**; không có thì chữ đúng **«Xác nhận»**. Không bấm Huỷ / Hủy / Cancel / Ẩn / Hiển thị.
   - Hộp chỉ báo kết quả (nút Đóng / OK / Đã hiểu / Xong) → đóng như Hiển thị.
   - Không có nút Xóa hoặc Xác nhận, cũng không phải hộp kết quả → dừng, ghi nguyên chữ hộp, không bấm nút nào.
   - Tối đa 3 hộp nối nhau, cùng thời gian chờ với `PUBLISH_UI`.

5. **Nối content.js — cùng khuôn Hiển thị, khoá loại `delete`.**
   - `prepareDelete`: không đọc list qua API, không đòi gõ số. Giữ `planId`, chữ kiểu: sẽ tự chọn sản phẩm trên trang Bản nháp rồi bấm nút «Xóa» của Shopee, lặp tới khi hết; không hoàn tác; bấm Xác nhận để bắt đầu.
   - `confirmDelete(planId)`: đúng `planId`, lấy khoá `delete`, nếu chưa ở trang Bản nháp thì `location.assign(DRAFT_LIST_URL)` và chạy tiếp sau tải lại. Đang ở trang thì chạy `runDeleteUi`.
   - `resume` khi content script nạp: có trạng thái xoá còn hạn (≤ 30 phút) và URL đúng trang Bản nháp → lấy lại khoá `delete` (resume cùng tab) và chạy tiếp. Không ở trang Bản nháp → bỏ trạng thái, ghi kết quả thất bại.
   - Dừng / Huỷ khi đang chạy = dừng vòng, không bấm thêm.
   - Bấm Xóa ít nhất một lần → đồng bộ lại Hub như Hiển thị (429 thì chờ 90 giây, tối đa 2 lần). Không hẹn `location.reload` sau lượt.
   - List trống ngay từ đầu → kết quả thành công `nothing`, chữ «Shop không có bản nháp nào để xoá.»
   - Nút nổi: bỏ ô gõ số của **Xoá bản nháp**. Xác nhận bằng nút, như Hiển thị. Ô gõ số của **Xoá SP đang bán** giữ nguyên.
   - Sửa comment đầu file: Xoá bản nháp nay lái giao diện, không còn là POST duy nhất.

6. **popup.js.** `SELLER_DELETE_CONFIRM` không gửi `typed`. Panel Xoá bản nháp giống panel Hiển thị (Xác nhận + planId, không ô gõ số). Panel Xoá SP đang bán giữ ô gõ số.

7. **app-drive.js `deleteDrafts`.** Giữ cổng `canDelete` + `shopId` khớp tab. Bỏ pipeline «đọc API → gõ số đếm → confirmDelete». Làm như `publishPipeline`: `prepareDelete` → `confirmDelete(planId)` → trạng thái sống qua tải lại. `deleteDraftsStatus` **không** coi tải lại giữa chừng là thất bại ngay khi vòng UI còn trong sessionStorage hoặc kết quả cuối chưa ghi. Khi xong: `success` / `nothing` / `reason` / `text` / `count` (count = số SP đã rời list nếu có). `deleteDraftsStop` đặt cờ dừng của vòng UI. Cửa sổ không có cờ `deleteDrafts` vẫn từ chối, không bấm gì.

8. **`extensions/shopee-orders/flow-seller-app.js` `chuTienDo`.** `deleteDrafts`: `preparing` → «Đang chuẩn bị xoá bản nháp…»; `navigating` → chữ status hoặc «Đang chuyển sang trang Bản nháp…»; còn lại → «Đang xoá bản nháp» + `text`. `tomTatXoaNhap` giữ: `nothing` → «Shop không có bản nháp nào để xoá.»; không thì dùng `text`.

9. **Test.**
   - DOM giả đúng HTML người dùng (ba nút Xóa / Ẩn / Hiển thị primary). `clickFooterDelete` chỉ bấm Xóa. `clickFooterPublish` chỉ bấm Hiển thị. Không ai bấm Ẩn. Ghi nhận mọi click nguy hiểm.
   - Vòng xoá: chọn list → bấm Xóa → hộp có nút Xóa và Huỷ → chỉ bấm Xóa → SP rời list → hết thì thành công. Hộp chỉ có Huỷ → dừng, không click.
   - Nút Xóa mờ khi chọn hết, sáng khi chọn ít hơn → chọn dần, không bấm Ẩn/Hiển thị.
   - Lượt **Hiển thị** gặp hộp có chữ «xoá» vẫn dừng và `dangerClicks` rỗng (test cũ giữ).
   - List trống: không click Xóa, kết quả hết / nothing.
   - `app-drive`: `deleteDraftsStart` không gọi POST xoá; gọi prepare + confirm UI; cờ tắt / sai shop vẫn từ chối.
   - Chạy test extension bị đụng: `publish.test.mjs`, test delete UI mới, `app-drive.test.mjs`, test content/popup nếu sửa, và `extensions/shopee-orders/tests/flow-product-sync.test.mjs` (so byte) + `flow-seller-app.test.mjs` nếu có assertion chữ tiến độ.

10. **README** mục Xoá bản nháp: mô tả chọn list + bấm Xóa, lặp, không POST `delete_product` cho nút này. Giữ nguyên mục Xoá SP đang bán.

## 4. Tiêu chí nghiệm thu

- [ ] Trên DOM giả có đủ ba nút, lượt xoá chỉ click nút chữ «Xóa» ở thanh dưới và nút xác nhận «Xóa»/«Xác nhận» trong hộp. Không click Ẩn, không click Hiển thị.
- [ ] Lượt Hiển thị vẫn không click Xóa/Ẩn và vẫn dừng khi hộp thoại có chữ xoá.
- [ ] List trống → không click, `nothing` / chữ «không có bản nháp».
- [ ] `deleteDraftsStart` khi thiếu cờ hoặc sai shop không đụng trang.
- [ ] `shared/seller-sync-core.js` trùng byte `sync-core.js`.
- [ ] Test extension liên quan xanh (lệnh cụ thể do dev ghi trong báo cáo).

## 5. Rủi ro & lưu ý

- Chưa có HTML hộp thoại sau khi bấm Xóa. Chỉ bấm nút chữ đúng «Xóa» hoặc «Xác nhận». Thiếu cả hai thì dừng, không đoán nút primary.
- Xóa không hoàn tác. Cổng cũ vẫn giữ: app hỏi một lần; extension chỉ chạy khi cửa sổ có cờ `deleteDrafts` và `shopId` khớp; popup/nút nổi vẫn phải bấm Xác nhận đúng `planId`.
- Tải lại trang giữa chừng là bình thường (giống Hiển thị). Đừng để `deleteStatus` báo «lượt bị ngắt» khi vòng UI còn sống.
- Sửa `sync-core.js` rồi copy đè file shared. Sửa tay file shared sẽ lệch byte.

---

## Vòng sửa 1 (phản biện 2026-12-17)

Hai lỗ làm app tưởng shop đã xoá xong. Sửa trong `deleteUiStep` / tóm tắt xoá. Không đụng vòng Hiển thị, không đụng Xoá SP đang bán.

1. **Còn bản nháp mà không xoá được thì `ok: false`.** Ba chỗ `finish(run.removed > 0, "Shopee không cho xoá…")` đổi thành `finish(false, …)`. `ok: true` chỉ khi list trống («đã hết bản nháp») hoặc người dùng dừng (đã có `stopped: true`). Tóm tắt vẫn ghi số SP đã rời list, nhưng dòng đầu là «✗ Dừng», không «✓ Xong». App nhận `success: false` nên không chốt shop.
2. **Chọn dần: dòng làm nút Xóa mờ thì bỏ tick dòng đó rồi thử dòng sau**, không `break` cả vòng. Trần số lượng: các dòng sau cũng làm nút mờ và bị bỏ, phần đã giữ vẫn bấm được. Một dòng không xoá được không chặn các dòng bên dưới.
3. **Đếm «đã rời list» không lấy «vắng ở trang đang hiện» làm đã xoá.** Nếu còn ít nhất một id của `lastIds` trên trang này thì id vắng mới tính đã rời. Nếu không id nào còn trên trang: chỉ cộng vào `removed` khi số «N Sản Phẩm» giảm so với lúc ngay trước cú bấm (lưu số đó trên `run` trước khi bấm); cộng không quá mức giảm và không quá số id vừa bấm. Không đọc được tổng, hoặc tổng không giảm → không cộng, tính là vòng không tiến triển. Đổi trang sau khi bấm Xóa mà Shopee không xoá gì thì không được làm `removed > 0` rồi kéo theo `ok: true`.
4. **Bỏ tick dòng có nút Xóa riêng đang mờ phải thấy dòng hết tick.** `pollUntil` thất bại → `finish(false)`, không bấm Xóa khi dòng đó vẫn tick. Ngay trước `clickFooterDelete`, còn dòng tick mà nút Xóa riêng đang mờ → không bấm.

Test phải đổi: còn id không xoá được (dòng 2, hoặc trang 1 không xoá được) thì `end.ok === false` dù các id khác đã bấm Xóa. Thêm test: bấm Xóa ở trang sau, danh sách quay về trang đầu, tổng «N Sản Phẩm» không giảm → `removed` không tăng theo id trang sau. Chép lại byte `shared/seller-sync-core.js`. Chạy lại `delete-ui.test.mjs`, `publish.test.mjs`, `app-drive.test.mjs`, `flow-product-sync.test.mjs`.

## Vòng sửa 2 (phản biện 2026-12-17)

Một lỗ: trang đang hiện trống bị coi là cả shop hết bản nháp. `deleteUiStep` dòng khoảng 2071 và 2082 gọi `finish(true, "đã hết bản nháp")` khi `ready === "empty"` hoặc không còn dòng. Nếu trang 1 không xoá được, lượt sang trang 2, xoá hết trang 2, rồi Shopee đứng lại ở trang 2 đang trống (`.eds-table__empty`), vòng sau báo «✓ Xong» trong khi trang 1 còn bản nháp. App chốt shop.

Sửa chỉ trong vòng xoá. Không đổi `publishUiStep` (Hiển thị vẫn coi bảng trống là hết). Không đổi `backOff`. Không đổi cách đếm theo tổng.

Trang đang hiện không còn dòng thì:

- Đọc `draftCount().total` («N Sản Phẩm»).
- Tổng là số **> 0** → không được `ok: true`. Nếu nút trang trước đang bấm được thì bấm một lần, chờ danh sách đổi, rồi vòng sau xử lý tiếp (trang 1 không xoá được sẽ vào «Shopee không cho xoá», `ok: false`). Không có nút trang trước → `finish(false)` và nói còn N sản phẩm.
- Tổng **= 0** → `finish(true, "đã hết bản nháp")`.
- Không đọc được tổng → `finish(true)` chỉ khi không có nút trang trước đang bấm được (coi là trang đầu / trang duy nhất). Còn nút trang trước → quay lại hoặc `finish(false)` nếu bấm mà danh sách không đổi. Không báo hết bản nháp khi còn trang trước.

Thêm `pagerPrev`: `.eds-pagination.product-list-pagination .eds-pager__button-prev`, cùng luật enabled như `nextPage`. Chỉ vòng xoá dùng khi bảng trống.

Test: trang giả có chế độ **không** về trang 1 sau khi xoá. Trang 1 (id 1, 2) không xoá được, trang 2 (id 3, 4) xoá được, sau khi xoá vẫn đứng trang 2 trống, tổng còn 2 → `end.ok === false`, lý do không phải «đã hết bản nháp». List thật sự trống (không dòng, tổng 0) vẫn `ok: true`, «đã hết bản nháp». Chép byte. Chạy `delete-ui.test.mjs`, `publish.test.mjs`, `app-drive.test.mjs`, `flow-product-sync.test.mjs`.

Không làm trong vòng này: tổng «N Sản Phẩm» cập nhật chậm hơn bảng có thể làm đếm thiếu và dừng sớm — không báo xong nhầm, chưa thấy trên trang thật.

## Báo cáo thực thi

**Trạng thái:** xong vòng sửa 2, chưa commit. Không commit, không push.

### File đã sửa

- `extensions/shopee-seller-sync/sync-core.js` — nguồn. Thêm `footerDelete` / `clickFooterDelete` (khớp đúng chữ «Xóa», không đòi primary), `rows().deleteAction`, vòng `deleteUiStep` / `runDeleteUi`, `pickDeleteModalButton`, `DELETE_RUN_KEY` = `seller-sync-ui-delete-run`, `buildDeleteUiSummary`. `clickFooterPublish`, `pickModalButton`, `prepareDeleteDrafts` / `deleteDrafts` giữ nguyên.
- `extensions/shopee-orders/shared/seller-sync-core.js` — chép nguyên byte từ `sync-core.js` (không sửa tay).
- `extensions/shopee-seller-sync/content.js` — `prepareDelete` không đọc API, không đòi số; `confirmDelete(planId)`; khoá `delete`; `runDeleteUi`; resume ≤ 30 phút chỉ khi đang ở trang Bản nháp; Dừng/Huỷ dừng vòng; đã bấm «Xóa» ít nhất một lần thì đồng bộ Hub (429 chờ 90 giây, tối đa 2 lần); không `location.reload`. Nút nổi bỏ ô gõ số, nút Xác nhận. Xoá SP đang bán không đổi.
- `extensions/shopee-seller-sync/popup.html`, `popup.js` — panel xoá bản nháp như Hiển thị (Xác nhận + `planId`, không ô số). Ô số của xoá SP đang bán (`#dlTyped`) giữ.
- `extensions/shopee-seller-sync/app-drive.js` — `deleteDraftsStart` = `prepareDelete` → `confirmDelete(planId)`. Tải lại khi vòng còn sống (hoặc `hasRun`) vẫn `running`. Kết quả cuối đọc `DELETE_RESULT_KEY`. `deleteDraftsStop` đặt cờ dừng. Cửa sổ không có `deleteDrafts` hoặc lệch shop vẫn từ chối.
- `extensions/shopee-orders/flow-seller-app.js` — `chuTienDo` của `deleteDrafts`: preparing / navigating / «Đang xoá bản nháp». `tomTatXoaNhap` giữ.
- `extensions/shopee-seller-sync/README.md` — mục Xoá bản nháp và đoạn tự động / cho dev. Mục Xoá SP đang bán không viết lại.
- Test: `tests/draft-fake.mjs`, `tests/delete-ui.test.mjs` (mới), `tests/publish.test.mjs`, `tests/content.test.mjs`, `tests/app-drive.test.mjs`, `tests/dock.test.mjs`, `tests/extension-files.test.mjs`, `tests/quiet.test.mjs`, `extensions/shopee-orders/tests/flow-seller-app.test.mjs`.

### Hành vi

Lượt xoá bản nháp đứng ở trang Bản nháp, tick list, bấm đúng nút «Xóa» (`eds-button--normal`) trên `.fix-footer .fix-operation`. Không bấm «Ẩn», không bấm «Hiển thị». Nút mờ thì chọn dần từ trên xuống tới khi sáng; dòng có nút «Xóa» riêng đang mờ thì không tick; câu rủi ro không chặn. Hộp thoại chỉ bấm đúng «Xóa», không có thì «Xác nhận»; chỉ Huỷ / Ẩn / Hiển thị thì dừng, không đoán nút primary. Lượt Hiển thị vẫn dừng khi hộp có chữ xoá. List trống → «Shop không có bản nháp nào để xoá.»

### Lệnh test (từ gốc repo, từng file)

| Lệnh | Kết quả |
|---|---|
| `node --test extensions/shopee-seller-sync/tests/publish.test.mjs` | 36 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs` | 16 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/content.test.mjs` | 14 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 56 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/dock.test.mjs` | 11 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/extension-files.test.mjs` | 10 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/popup.test.mjs` | 7 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/delete.test.mjs` | 38 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/delete-live-content.test.mjs` | 42 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/reload.test.mjs` | 8 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/quiet.test.mjs` | 34 passed, 0 failed |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 passed, 0 failed (có so byte hai file lõi) |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 28 passed, 0 failed |

Chưa chạy trên Seller Centre thật. Chưa có HTML hộp thoại sau khi bấm Xóa trên shop thật — bộ chọn chỉ nhận đúng «Xóa» hoặc «Xác nhận».

### Vòng sửa 1 (phản biện 2026-12-17)

Sửa trong `deleteUiStep` (`sync-core.js`), rồi chép nguyên byte sang `extensions/shopee-orders/shared/seller-sync-core.js`. Không đổi công thức `ok` của vòng Hiển thị, không đụng Xoá SP đang bán.

1. Ba chỗ «Shopee không cho xoá…» trả `finish(false, …)`. `ok: true` chỉ khi list trống («đã hết bản nháp») hoặc dừng theo yêu cầu (`stopped: true`). Tóm tắt vẫn ghi số SP đã rời list; dòng đầu là «✗ Dừng».
2. Chọn dần: dòng làm nút Xóa mờ thì bỏ tick rồi thử dòng sau, không `break` cả vòng. Trần số lượng: dòng sau cũng làm nút mờ thì bỏ dòng đó, phần đã giữ vẫn bấm.
3. Đếm đã rời list: còn ít nhất một id của `lastIds` trên trang đang hiện thì chỉ id vắng mới cộng. Không id nào còn: chỉ cộng khi tổng «N Sản Phẩm» giảm so với `run.countBefore` (lưu ngay trước cú bấm), không quá mức giảm và không quá số id vừa bấm. Không đọc được tổng hoặc tổng không giảm → không cộng, vòng không tiến triển.
4. Bỏ tick dòng có nút Xóa riêng đang mờ phải thấy hết tick (`pollUntil` thất bại → `finish(false)`). Ngay trước khi ghi cú bấm / `clickFooterDelete`, còn dòng tick mà nút Xóa riêng đang mờ thì không bấm.

Test `delete-ui.test.mjs`: case id 2 và trang 1 không xoá được kỳ vọng `end.ok === false` (id xoá được vẫn đã bấm, id không xoá được không nằm trong lần bấm). Thêm test đổi trang sau khi bấm mà tổng không giảm (`removed` không tăng, không `ok: true`), test dòng giữa làm nút mờ không chặn dòng dưới, test bỏ tick thất bại thì không bấm.

| Lệnh | Kết quả |
|---|---|
| `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs` | 19 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/publish.test.mjs` | 36 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 56 passed, 0 failed |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 passed, 0 failed (so byte) |

### Vòng sửa 2 (phản biện 2026-12-17)

Trang đang hiện trống không còn bị coi là hết shop. Chỉ vòng xoá (`onEmptyPage` trong `deleteUiStep`). Không đổi `publishUiStep`, không đổi `backOff`, không đổi `leftCount`. Thêm `DRAFT_UI.pagerPrev` và `prevPage()` (cùng luật enabled với `nextPage`). Đã chép nguyên byte sang `extensions/shopee-orders/shared/seller-sync-core.js`.

- Tổng «N Sản Phẩm» > 0 → không `ok: true`. Nút trang trước bấm được thì bấm một lần, chờ danh sách đổi, vòng sau xử lý tiếp. Không có nút đó → `finish(false)` và nói còn N sản phẩm.
- Tổng = 0 → `finish(true, "đã hết bản nháp")`.
- Không đọc được tổng → `finish(true)` chỉ khi không bấm được trang trước. Còn nút đó thì quay lại, hoặc `finish(false)` nếu bấm mà danh sách không đổi.

Test mới: `stayPage` không về trang 1 sau khi xoá. Trang 1 (id 1, 2) không xoá được, trang 2 (id 3, 4) xoá được, sau xoá vẫn đứng trang 2 trống, tổng còn 2 → `end.ok === false`, lý do không phải «đã hết bản nháp». List trống thật (tổng 0) vẫn `ok: true`.

| Lệnh | Kết quả |
|---|---|
| `node --test extensions/shopee-seller-sync/tests/delete-ui.test.mjs` | 20 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/publish.test.mjs` | 36 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 56 passed, 0 failed |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 passed, 0 failed (so byte) |

## Chốt (phiên chính, 2026-12-17)

Hết 2 lượt sửa. Không mở lượt thứ ba.

Nghiệm thu vòng sửa 2 (tự chạy): delete-ui 20, publish 36, app-drive 56, flow-product-sync 24 — 136 pass, 0 fail. Năm điểm vòng sửa 2 ĐẠT.

Phản biện vòng sửa 2 còn hai đường có thể báo «đã hết bản nháp» khi trang 1 còn SP. Cả hai phụ thuộc Seller Centre thật, trang giả không phủ:

1. `onEmptyPage`: tổng đọc được là 0 thì `ok: true` ngay, không xét nút trang trước. `draftCount` lấy lá «N Sản Phẩm» đầu tiên trên cả trang (không lọc đang hiện, không giới hạn vùng bảng). Bộ đếm «0 Sản Phẩm» của tab khác / khung ẩn, hoặc Shopee ghi 0 khi bảng trang hiện trống, sẽ chốt shop.
2. Không đọc được tổng và không thấy nút trang trước (thanh phân trang bị ẩn khi bảng trống) thì coi là trang duy nhất và `ok: true`, dù đang đứng trang sau.

Lùi trang trước một lần mà trang liền trước cũng trống thì `ok: false` — không phải báo xong giả. Tổng cập nhật chậm hơn bảng thì đếm thiếu và có thể dừng sớm, không báo xong nhầm. Chưa chạy trên Seller Centre thật. Chưa có HTML hộp thoại sau nút Xóa. Chưa commit.
