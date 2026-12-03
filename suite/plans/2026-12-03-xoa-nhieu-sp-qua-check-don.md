# Plan: Xoá nhiều SP (100–200) chọn trên Product Man, check đơn xoá dần qua các lượt ghé

- **Ngày:** 2026-12-03
- **Trạng thái:** đã duyệt 2026-12-03 — làm sau bản vá "tự xác nhận lại"
- **Người lập:** Opus (phiên chính) · **Người thực thi:** dev subagent (Sonnet)

## 1. Bối cảnh & mục tiêu

Người dùng thỉnh thoảng cần xoá 100–200 SP của một shop. Chỉ khi xem trên Product Man (lưới SP lấy từ Hub, có lọc Tên/SKU, lọc "không bán được", phân trang) mới biết SP nào cần xoá, nên lựa chọn phải làm trên Product Man.

**Hiện trạng (commit e5a84d3 + bản vá tự xác nhận lại đang làm):**
- Product Man tạo yêu cầu xoá trên Hub. Người dùng phải gõ đúng số SP, Hub lưu `confirmed_count`. Mỗi shop chỉ có một yêu cầu `pending`: tạo yêu cầu mới thì yêu cầu cũ bị huỷ. Yêu cầu tối đa 1.000 SP, hết hạn sau 24 giờ.
- Check đơn tự xoá trong bước phụ `XoaSpTheoYeuCauAsync`, cuối lượt shop (`ShopFlowRunner.XoaSp.cs`):
  - xác minh shop_id, kiểm số SP đủ điều kiện ≤ số đã gõ, giữ chỗ (claim);
  - kiểm trước khi xoá (kiểm từng SP, hoặc đọc trọn danh sách live khi nhiều);
  - xoá cả yêu cầu trong một lượt, lô 20, nghỉ 3–6 giây;
  - đọc lại để xác nhận, hạn cứng 25 phút.
- Thực tế 03/12 (yêu cầu #2):
  - Shopee nhận lệnh xoá, SP mất thật trên Seller Centre.
  - Nhưng `get_product_info` vẫn trả `product_info`, nên bước xác nhận không kết luận được (`unconfirmed`).
  - Kết luận: kiểm từng SP bằng `get_product_info` **không dùng để xác nhận đã xoá được** (cho tới khi biết trường trạng thái "đã xoá" — bản vá đang làm sẽ ghi trường này vào log).
- Shopee đang giới hạn API đọc danh sách (`search_product_list`: lỗi "Access limit … live_v2_iteminfo_vn", code 10000). Vì thế đồng bộ đọc dần chỉ đọc 3 trang mỗi lượt ghé.

**Vấn đề với 100–200 SP theo cách hiện tại:**
- 200 id > ~63 trang, nên bước kiểm trước rơi vào nhánh đọc trọn danh sách live (63 trang liên tiếp). Gần như chắc bị Shopee giới hạn: bước xoá dừng trước khi xoá, lượt sau lặp lại, có thể không bao giờ xoá được.
- Bước xác nhận sau xoá lại đọc trọn live + bản nháp, cùng rủi ro.
- **Lỗi lựa chọn trên Product Man:** `_selectedUnsold.IntersectWith(shown…)` bỏ các SP đã tick khi đổi bộ lọc Tên/SKU. Kiểu chọn "lọc SKU A → tick, lọc SKU B → tick" bị mất lựa chọn.
- Tạo thêm yêu cầu trong lúc yêu cầu cũ chưa xoá xong thì yêu cầu cũ bị huỷ, mất phần còn lại.

**Mục tiêu:**
- Người dùng chọn 100–200 SP trên Product Man (qua nhiều lần lọc), gõ số xác nhận một lần.
- Check đơn xoá dần, mỗi lượt ghé một phần nhỏ, không đọc trọn danh sách.
- Kết quả hiện dần trên Product Man ("Đã xoá 60/180").
- Không làm tăng nguy cơ 429 cho đồng bộ.

## 2. Phạm vi

**Làm:**
- **Product Man:** lựa chọn giữ qua các lần lọc / trang; khung "Đã chọn N SP" xem lại và bỏ chọn được; gộp với yêu cầu đang chờ; hiện tiến độ.
- **Hub:** ghi kết quả từng phần mà yêu cầu vẫn `pending`; danh sách chờ chỉ trả SP chưa xử lý; gia hạn khi có tiến độ.
- **Check đơn:** chế độ xoá theo phần (quota mỗi lượt ghé), bỏ đọc trọn danh sách, coi lô Shopee trả OK là đã xoá, phanh khi gặp 429.
- **Extension seller-sync** (đường xoá tay): tôn trọng tiến độ từng phần (không xoá lại SP đã xoá).

**Không làm:**
- Chế độ "xoá cả shop" (kể cả SP Hub chưa đọc tới).
- Đổi luật đủ điều kiện xoá (`unsold` / `manual`).
- Đổi đồng bộ đọc dần.
- Tự động xoá không qua bước gõ số.

## 3. Các bước thực hiện

> Làm SAU khi bản vá "tự xác nhận lại + ghi trạng thái SP" đã xong và được duyệt. Bản đó sửa cùng các file `ShopFlowRunner.XoaSp.cs`, `XoaSpTheoYeuCauHub.cs`, `MainViewModel.ShopeeDelete.cs`.

### Bước 1 — Hub: tiến độ từng phần (`suite/server/Shopee.Hub.Web`)

1. **Endpoint mới `POST {shopId}/delete-requests/{id}/progress`.** Body: `{ executor, deletedItemIds, notDeletedItemIds, attemptedItemIds }`.
   - Chỉ nhận khi yêu cầu `pending` và bên gọi đang giữ chỗ (cùng luật claim/409 như `/result`).
   - Ghi outcome từng item và `removed_at` cho SP `deleted` (để Product Man và đọc dần thấy ngay).
   - KHÔNG đổi status.
   - Khi mọi item đã có outcome cuối (`deleted` / `not-deleted`) thì tự chốt: `done` nếu không còn `attempted`, `unconfirmed` nếu còn.
2. **`GET delete-requests/pending` chỉ trả item chưa có outcome.** Item `attempted` (không rõ) thuộc về đường xác nhận lại, không xoá lần hai.
   - `confirmed_count` vẫn là số đã gõ cho cả yêu cầu.
   - Luật "đủ điều kiện ≤ số đã gõ" áp trên tổng item của yêu cầu.
3. **Hạn:** `pending` có tiến độ thì hạn 24 giờ tính từ lần tiến độ cuối (cột `progress_at`, migration 15). Không có tiến độ thì vẫn 24 giờ từ lúc tạo.
4. **`current` trả thêm** `doneCount` / `remainingCount` để Product Man hiện tiến độ.
5. **Gộp yêu cầu.** `POST delete-requests` có cờ `mergeWithPending=true`: item mới + item còn lại (chưa outcome) của yêu cầu đang chờ thành yêu cầu mới; yêu cầu cũ chuyển `cancelled` với message "đã gộp vào #N".
   - `confirmed_count` = tổng số người dùng gõ cho tập gộp.
   - Trần 1.000 giữ nguyên.

### Bước 2 — Check đơn: xoá theo phần (`suite/orders`, `suite/suite/Shopee.Suite/Infrastructure/XoaSpTheoYeuCauHub.cs`)

1. **Quota mỗi lượt ghé:** `TranSpXoaMoiLuotGhe` = 100 SP (5 lô 20) và `NganSachXoaMoiLuotGhe` = 3 phút, hết cái nào trước thì dừng. Phần còn lại để lượt ghé sau. Ước tính: 200 SP xoá xong trong 2 lượt ghé shop đó.
2. **Bỏ đọc trọn danh sách** (cả trước và sau xoá) ở mọi cỡ yêu cầu.
   - Trước xoá chỉ còn: shop_id khớp (`readSyncShop`), Hub lọc lại đủ điều kiện, giữ chỗ, hỏi lại Hub trước mỗi lô.
   - Sau xoá, coi lô là:
     - **đã xoá** khi Shopee trả HTTP 200 + code 0, không có lỗi theo id;
     - **chưa xoá** khi Shopee từ chối rõ (`tu-choi`);
     - **attempted** khi không rõ (`khong-ro`), để đường xác nhận lại xử lý.
   - Nếu Shopee trả danh sách lỗi theo id: id lỗi là chưa xoá, id còn lại là đã xoá, khi phân biệt được; không phân biệt được thì cả lô là attempted.
3. **Báo tiến độ sau MỖI lô** (`/progress`), không đợi hết lượt, để mất kết nối giữa chừng không làm mất kết quả. Hết quota thì nhả chỗ (release) để lượt sau hoặc extension giữ được.
4. **Phanh 429:**
   - 429 / 403 / chặn / captcha ở lệnh xoá thì dừng ngay, báo tiến độ phần đã xong, ghi mốc phanh cho shop.
   - Bước xoá bỏ qua shop đó trong `LuotNghiSauPhanhXoa` = 2 lượt ghé kế. Nếu đọc dần đã có cơ chế phanh theo shop thì dùng chung mốc, để 429 ở bên nào cũng làm bên kia nhẹ tay.
   - Lượt ghé mà đọc dần vừa bị 429 thì bỏ bước xoá.
5. **Lượt ghé có việc xoá thì KHÔNG đọc đồng bộ.** Shop có yêu cầu `pending` còn phần chưa xoá (và không đang bị phanh): lượt ghé đó bỏ các việc đọc trang/kiểm SP của đọc dần.
   - Chỉ giữ `shop_info` để xác minh shop.
   - Đọc dần không mất tiến độ: con trỏ giữ nguyên, lượt sau đọc tiếp. Ghi log "Đồng bộ SP: nhường lượt cho xoá SP".
   - Mục đích: mỗi lượt ghé chỉ một loại tải nặng lên Shopee. Số request Shopee của lượt có xoá (1 `shop_info` + ≤ 5 POST xoá) tương đương lượt đồng bộ thường (2 `shop_info` + 3 trang).
   - Hết phần cần xoá thì đồng bộ chạy lại như cũ.
   - Cần sửa thứ tự hai bước trong `RunShopOrdersAsync`: bước xoá quyết định trước, rồi báo cho `DongBoSanPhamAsync` biết lượt này nhường.
6. **Giữ kiểm từng SP chỉ cho yêu cầu ≤ 5 SP**, và chỉ dùng để phát hiện "đã mất trước khi xoá" (ton=false thì bỏ qua id đó). Không dùng làm bằng chứng đã xoá cho tới khi biết trường trạng thái (xem §5).
7. **Hạn cứng bước xoá** hạ về 5 phút (đủ cho quota 3 phút + Hub).

### Bước 3 — Product Man (`workspace/src/Shopee.Upload`)

1. **Lựa chọn giữ qua bộ lọc / trang.** Bỏ `IntersectWith(shown)`; chỉ loại SP không còn trong dữ liệu shop hoặc không còn xoá được (`LaSpXoaDuoc`).
   - Dòng tóm tắt: "Đã chọn N SP (M đang ẩn do bộ lọc)".
   - Nút "Xem đã chọn": lọc lưới chỉ hiện SP đã chọn, bỏ tick được.
   - Đổi shop thì xoá lựa chọn (như cũ).
2. **Gộp với yêu cầu đang chờ.**
   - Shop đang có yêu cầu `pending` còn phần chưa xoá: hộp xác nhận hỏi "Thêm N SP vào yêu cầu đang chờ (còn K SP) — tổng N+K", người dùng gõ tổng, gửi `mergeWithPending`.
   - Nút "Tạo mới (huỷ phần còn lại)" là lựa chọn phụ.
3. **Tiến độ:**
   - Khung trạng thái hiện "Check đơn đang xoá dần: đã xoá X/Y, còn Z — lượt ghé kế khoảng HH:mm" (ước từ `lastVisitAt` + chu kỳ vòng nếu có, không có thì bỏ giờ).
   - SP đã xoá biến khỏi lưới khi làm mới.
   - Làm mới trạng thái theo nhịp nền 5 phút sẵn có và khi chọn shop.
4. Shop **ngoài vòng check đơn**: giữ đường "Mở shop để xoá" (extension). Extension tự xoá hết trong một lần như hiện nay, nhưng chỉ phần chưa xoá (Bước 1.2).

### Bước 4 — Extension seller-sync (`workspace/extensions/shopee-seller-sync`)

1. `prepareDeleteLive` dùng `pending` đã lọc item có outcome (không đổi code nếu Hub lọc sẵn; thêm test).
2. Báo kết quả như cũ qua `/result`. Hub coi `/result` là chốt cả yêu cầu, gộp với outcome đã có từ `/progress`.

### Bước 5 — Test

- **Hub (Postgres thật, cách chạy như 03/12: container tạm trên VPS):**
  - progress ghi outcome và giữ `pending`;
  - tự chốt khi hết item;
  - `pending` không trả item đã có outcome;
  - gia hạn theo `progress_at`;
  - merge: cancel cũ, item hợp lệ, trần 1.000, gõ sai thì 400;
  - progress bởi bên không giữ chỗ thì 409.
- **Runner check đơn:**
  - 200 SP xoá qua 2 lượt (quota 100);
  - lượt có xoá: 0 việc đọc trang/kiểm SP của đọc dần, con trỏ đọc dần không đổi; xoá xong thì lượt kế đồng bộ lại bình thường;
  - không có lệnh đọc trọn danh sách nào;
  - mỗi lô một `/progress`;
  - 429 giữa chừng: dừng, báo phần đã xong, phanh 2 lượt;
  - lỗi theo id được chia đúng;
  - hết quota thì release;
  - yêu cầu ≤ 5 SP với ton=false: bỏ id, không gửi.
- **Product Man:**
  - giữ lựa chọn khi đổi bộ lọc;
  - "Xem đã chọn";
  - gộp (gõ tổng);
  - chữ tiến độ.
- **Extension:** node test với pending đã lọc.

## 4. Tiêu chí nghiệm thu

- [ ] Chọn 150 SP qua 3 lần lọc SKU khác nhau: "Đã chọn 150", tạo yêu cầu sau khi gõ 150.
- [ ] Runner giả lập shop 3.000 SP, yêu cầu 150 SP:
  - lượt 1 xoá 100 (5 lô), lượt 2 xoá 50;
  - 0 lệnh đọc danh sách;
  - Hub `done` 150/150.
- [ ] 429 ở lô 3 của lượt 1: Hub có 40 SP đã xoá, yêu cầu vẫn `pending`; 2 lượt ghé kế bỏ bước xoá; lượt thứ 3 xoá tiếp.
- [ ] Đang chờ 60 SP, thêm 30: yêu cầu mới 90, yêu cầu cũ `cancelled` "đã gộp vào #N".
- [ ] `dotnet build ShopeeSuite.sln` và `ShopeeWorkspace.sln` 0 warning.
- [ ] Hub.Web.Tests chạy đủ với Postgres thật, 0 skipped.
- [ ] Các bộ test liên quan xanh (trừ danh sách lỗi có sẵn).

## 5. Rủi ro & lưu ý

- **Coi "Shopee trả OK" là đã xoá:** chấp nhận được vì yêu cầu #2 cho thấy Shopee trả OK thì SP mất thật. Nếu sai, đồng bộ đọc dần sẽ thấy SP còn ở lượt đọc trọn sau đó; Hub không được chặn việc SP "sống lại" từ dữ liệu đọc dần.
  - Khi log (bản vá đang làm) cho biết trường trạng thái "đã xoá" của `get_product_info`, có thể thêm bước kiểm từng SP rẻ để xác nhận chắc hơn. Đó là việc riêng.
- **Phản hồi API xoá chưa có mẫu thật cho trường hợp lỗi một phần.** Phân loại theo id phải bảo thủ: không chắc thì `attempted`.
- **Quota 100 / 3 phút là ước lượng an toàn**, chưa biết ngưỡng 429 của API xoá. Để thành hằng có tên, chỉnh sau khi chạy thật vài lần.
- **Bước xoá kéo dài lượt ghé tối đa ~3 phút.** Thời gian này phải trừ vào quãng nghỉ giữa hai shop như đọc dần đang làm (`ThoiGianGheSpCuoi`), để nhịp vòng check đơn không dài thêm.
- **Hạn 24 giờ gia hạn theo tiến độ:** yêu cầu kẹt (luôn 429) vẫn hết hạn sau 24 giờ không tiến độ. Người dùng thấy "hết hạn" kèm số đã xoá.
- **Migration 15 chạy trên Postgres thật khi deploy:** sao lưu dll như các lần trước; migration chỉ thêm cột (ADD COLUMN IF NOT EXISTS).

## 6. Báo cáo thực thi

Làm trên nhánh `feat/harvest-app`, chồng lên bản vá chưa commit "check đơn tự xác nhận lại + trangThai"; chưa commit / push / deploy gì.

**Bước 1 — Hub.** Migration 15 `progress_at`; `POST …/delete-requests/{id}/progress` (giữ chỗ, outcome chỉ ghi đè NULL / `attempted`, tự chốt `done` / `unconfirmed` khi hết SP chưa có kết quả); `pending` chỉ trả SP chưa có outcome; hạn 24 giờ tính từ `COALESCE(progress_at, created_at)`; `current` trả `doneCount` / `remainingCount` / `progressAt`; `mergeWithPending` (khoá dòng + so tập còn lại, huỷ yêu cầu cũ "đã gộp vào #N", 409 `merge-mode-mismatch` / đang bị giữ, 400 `confirmed-count` kèm `expected`, trần 1.000 tính trên tập gộp).

**Bước 2 — Check đơn.** Quota 100 SP + 3 phút mỗi lượt ghé; không đọc danh sách trọn; `/progress` sau MỖI lô; 429 / 403 / captcha: lô đó không báo (giữ NULL) + phanh 2 lượt; hết quota thì nhả giữ chỗ; đồng bộ SP nhường lượt khi shop có việc xoá; trần cứng 5 phút; kiểm từng SP chỉ với yêu cầu ≤ 5 SP.
- Đường xác nhận lại (`XacNhanLaiXoaSpAsync`) KHÔNG đọc danh sách live + nháp nữa: chỉ `get_product_info` từng SP, tối đa 10 id mỗi lượt (`TranIdXacNhanLaiMoiLuot`), mỗi yêu cầu tối đa một lần thử mỗi 6 giờ (`GianCachXacNhanLai`), ghi `trangThai`, không kết luận được thì giữ `unconfirmed`. Sổ theo dõi nằm trong bộ nhớ của runner (mỗi id chỉ kiểm một lần/tiến trình) để yêu cầu 20 id vẫn xong qua vài lượt; chỉ tính là "lượt có việc xoá" (nhường đồng bộ) khi thật sự gửi request tới Shopee.
- Extension `flow-product-delete.js` hiểu thêm trạng thái `mot-phan` + `loi_ids` (phân loại lô theo id).

**Bước 3 — Product Man.**
- Lựa chọn giữ qua bộ lọc / tab / trang: chỉ rơi SP không còn xoá được. Dòng "Đã chọn N SP (M đang ẩn do bộ lọc)".
- Nút (ToggleButton) "Xem đã chọn": lưới chỉ hiện SP đã chọn, bỏ tick được, hết chọn thì tự thoát.
- Hộp gộp (`MergeDeleteDialog`): "Thêm vào yêu cầu đang chờ (gõ N+K)" / "Tạo mới, huỷ phần còn lại (gõ N)". Chỉ hỏi khi yêu cầu pending cùng chế độ còn K > 0 SP (Hub cũ không báo `remainingCount` thì làm như trước).
- Chữ tiến độ "Check đơn đang xoá dần: đã xoá X/Y, còn Z — chờ lượt ghé shop kế tiếp (cập nhật HH:mm)".
- Làm mới trạng thái theo nhịp nền 5 phút có sẵn (`LamMoiTrangThaiXoaNenAsync`) và khi chọn shop.

**Bước 4 — seller-sync.** Không đổi code; thêm test `delete-pending-filtered.test.mjs` (pending đã lọc ⇒ kế hoạch chỉ gồm SP còn lại).

**Lệch so với plan (có lý do):**
1. Chữ tiến độ KHÔNG có giờ "lượt ghé kế khoảng HH:mm": Hub / Product Man không có chu kỳ vòng check đơn để ước, plan cho phép bỏ giờ.
2. Gộp mà SP mới trùng SP còn lại của yêu cầu cũ: Product Man không biết id còn lại, nên số gõ N+K có thể lệch tổng thật; Hub trả 400 `confirmed-count` + `expected`, app báo "số SP thực tế là X" và KHÔNG tạo gì (an toàn, gõ lại).
3. "Làm mới" (nút) vẫn xoá lựa chọn như cũ (chỉ giữ qua bộ lọc / tab / trang); đổi shop xoá lựa chọn như plan.
4. Xác nhận lại dùng sổ trong bộ nhớ (mất khi đóng app check đơn, khi đó yêu cầu được kiểm lại từ đầu) — chấp nhận vì yêu cầu chỉ sống 24 giờ.

**Nghiệm thu §4 — Hub.Web.Tests với Postgres thật CHƯA chạy được ở máy này** (194 test bị skip vì không có Postgres): cần chạy trên Postgres thật (container tạm trên VPS như 03/12) trước khi deploy, đặc biệt `SellerShopDeleteProgressHttpTests` (13 test PG mới).

**Kết quả kiểm (máy dev, 03/12/2026):** `ShopeeSuite.sln` và `ShopeeWorkspace.sln` build 0 warning / 0 error.
- XuLyDonShopee.Tests: toàn bộ trừ `FlashLichTuDongTests` 3727/3734 xanh; 7 đỏ gồm 3 lỗi có sẵn (`DongBoSpGiaoDienTests` byte-copy, `MoListShopTests`, `VaoThangBanHangTests.CoTheQuenShop`) và 4 lỗi do tải máy (CauNoiRotGiuaChang, OrdersBridgeSso, KmVongRig, ComboVongRig) — chạy riêng cùng 2 lớp flake khác: 65/65 xanh. Lọc `XoaSp|DocDan|DongBoSp`: 590/591 (chỉ lỗi byte-copy có sẵn).
- Shopee.Suite.Tests 172/173 (chỉ `KmVongBonTests.MoiHamSinhCau…` có sẵn). Hub.Web.Tests 500 xanh, 194 skip (cần Postgres), 0 đỏ.
- workspace: Shopee.Upload.Tests 579/579; Shopee.Core.Tests xanh (đã sửa 3 test body JSON cũ + thêm test gộp). Node: shopee-seller-sync 440/440; shopee-orders 120/121 (chỉ test byte-copy có sẵn).
