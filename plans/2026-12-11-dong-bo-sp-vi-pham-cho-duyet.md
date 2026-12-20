# Đồng bộ SP: thêm danh sách "Vi phạm" + "Chờ duyệt bởi Shopee"

Ngày: 2026-12-11 · Nhánh: `feat/harvest-app` · Trạng thái: XONG — Hub đã deploy 2026-12-11 01:23 (bản dọn repo, backup Shopee.Hub.Web.dll.bak-20261211-012312), Suite publish 01:21

## 1. Yêu cầu

> khi đồng bộ sp, có thể lấy thêm 2 loại sp này nữa không? [ảnh: tab "Vi phạm (57)" (con: Đã tạm khoá 56 · Hạn chế
> hiển thị 0 · Đã xoá bởi Shopee 1) và "Chờ duyệt bởi Shopee (0)" trên trang Sản phẩm Seller Centre]

## 2. Dữ liệu đã biết

- Tab "Đã tạm khoá" gọi (user bắt bằng DevTools, 2026-12-11):
  `GET /api/v3/mpsku/list/v2/get_banned_product_list?SPC_CDS=…&SPC_CDS_VER=2&page_number=1&page_size=12&list_type=banned`
  (referer `/portal/product/list/violation/banned`). Lật trang kiểu `page_number` như `get_draft_product_list`.
- Bundle JS công khai của trang (product-listV2-index / -violation / -violation-banned) cho thấy các tab:
  `violationBanned` (path `/portal/product/list/violation/banned`), `violationDeboosted` (`…/violation/deboosted`),
  `violationDeleted` (`…/violation/deleted`), `reviewing` (`/portal/product/list/reviewing`). Chuỗi `list_type` thật
  của 3 tab sau CHƯA bắt được ⇒ suy đoán: cùng endpoint `get_banned_product_list` với `list_type=deboosted` /
  `list_type=deleted`; "Chờ duyệt" có thể là `search_product_list?list_type=reviewing` hoặc endpoint riêng.
- **URL ĐÃ XÁC NHẬN (user, DevTools, cùng lúc)** — tất cả GET, query `?SPC_CDS=…&SPC_CDS_VER=2&page_number=N&page_size=S&list_type=X` (KHÔNG ghi giá trị SPC_CDS vào đâu), lật trang `page_number`;
  tiền tố `/api/v3/mpsku/list/v2/`:
  | Tab Seller Centre | Endpoint | list_type |
  |---|---|---|
  | Đã tạm khoá | `get_banned_product_list` | `banned` |
  | Đã xoá bởi Shopee | `get_banned_product_list` | `deleted` |
  | Hạn chế hiển thị | `search_deboosted_product_list` | `deboosted` |
  | Chờ duyệt bởi Shopee | `get_reviewing_product_list` | `reviewing` |
  Trang web dùng `page_size=12`; extension thử 48, bị từ chối (code != 0) thì 12 (như bản nháp). Có thêm `get_list_count?…&list_type=…` (số đếm tab) — extension KHÔNG dùng.
- CHƯA có mẫu JSON trả về của `get_banned_product_list` ⇒ trình đọc phải dò hình dạng (mảng SP + tổng số) một cách
  phòng thủ, và GHI hình dạng trang đầu (tên khoá, không dữ liệu nhạy cảm) vào log/kết quả để chỉnh lần sau.

## 3. Thiết kế

1. Extension `extensions/shopee-seller-sync/sync-core.js` (sau đó chép NGUYÊN BYTE sang
   `extensions/shopee-orders/shared/seller-sync-core.js`): sau live + draft, đọc thêm (tuần tự, cùng nhịp nghỉ/giới
   hạn hiện có) các danh sách: `banned`, `deboosted`, `deleted` (Vi phạm) và `reviewing` (Chờ duyệt). Mỗi danh sách là
   TUỲ CHỌN: lỗi / 4xx / hình dạng lạ ⇒ ghi cảnh báo, BỎ danh sách đó, đồng bộ live + draft vẫn thành công như cũ
   (429 vẫn theo luật hiện có). Danh sách đọc hỏng thì KHÔNG được làm SP của nó bị đánh "không còn" trên Hub.
2. Mỗi SP mang trạng thái mới (`violation` kèm loại con banned/deboosted/deleted + lý do vi phạm nếu có; `reviewing`).
   SP vừa ở live vừa ở vi phạm (nếu Shopee trả trùng) ⇒ ưu tiên vi phạm.
3. Hub (`server/Shopee.Hub.Web`): nhận + lưu trạng thái mới (kiểm luật "không còn" / đếm theo trạng thái / thống kê
   shop: thêm số Vi phạm, Chờ duyệt). Tương thích ngược với extension cũ.
4. Product Man: thêm lựa chọn lọc "Vi phạm (n)" và "Chờ duyệt (n)" cạnh Tất cả / Đang hoạt động / Bản nháp / Không còn;
   cột/tooltip lý do vi phạm nếu có; dòng thống kê shop thêm số vi phạm.
5. Deploy Hub lên VPS: KHÔNG tự làm — hỏi user trước.

## 4. Nghiệm thu

Build 0 lỗi; test từng project không đỏ thêm; node seller-sync + orders xanh (byte-copy test); test mới: đọc thêm 4 danh
sách (fake fetch), danh sách lỗi không phá đồng bộ + không đánh "không còn", Hub lưu/đếm trạng thái mới, Product Man lọc.

## 5. Báo cáo thực thi

Hoàn tất 2026-12-11 (commit "feat(productman,hub,ext): dong bo them SP Vi pham + Cho duyet").

**Extension** (`extensions/shopee-seller-sync/sync-core.js`, chép NGUYÊN BYTE sang `extensions/shopee-orders/shared/seller-sync-core.js`): sau live + nháp đọc tuần tự (nghỉ 0,3–0,8 giây giữa các danh sách và trang) 4 danh sách
`EXTRA_LISTS` theo bảng URL ở mục 2. Trạng thái gửi Hub: `violation` (kèm `violationType` = banned / deboosted / deleted) và `reviewing`. Đọc phòng thủ (`collectExtra`): mảng SP dò theo tên khoá quen thuộc rồi mảng object đầu tiên;
tổng từ `page_info.total` / `total`…; lật `page_number` tới trang ngắn / không thêm id mới / đủ total (hoặc theo `page_info.cursor` chuỗi nếu có); dòng bọc SP trong object con (`product`, `item`…) được trộn lên.
Trường nhặt được (dò theo TÊN KHOÁ, đoán): lý do (khoá chứa `reason`, rồi `violation` / `banned`), loại vi phạm (`violation_type` / `violation_category`…), hạn sửa / khiếu nại (`deadline`, `due_time`, `appeal_*time`, `expire*`), mốc cập nhật (`update_time` / `mtime` → `modifiedAt`); tìm cả trong object con một cấp (vd `violation_info.reason`).
Log trang đầu mỗi danh sách chỉ ghi TÊN khoá (data, page_info, dòng SP kèm `khoá{con}`), không giá trị. Kết quả có `snapshot.extraLists` (từng danh sách ok / count / total / lỗi) + `stats.violation / reviewing / overridden`; nút nổi + popup hiện số vi phạm / chờ duyệt và danh sách bị bỏ qua.
Ưu tiên khi trùng id: vi phạm > chờ duyệt > đang hoạt động > bản nháp (`stats.overridden` đếm SP live / nháp bị thay) — **đã sửa ở "Vòng sửa phản biện" bên dưới (trộn thay vì thay; Hạn chế hiển thị là cờ).**

**Chống "không còn" nhầm**: Hub đánh `gone_at` chỉ cho SP có trạng thái ∈ `completeStatuses` của lượt (mà lượt không thấy). Extension chỉ thêm `violation` vào `completeStatuses` khi CẢ BA danh sách vi phạm đọc đủ (đủ total, không lỗi), và `reviewing` khi danh sách chờ duyệt đọc đủ;
danh sách lỗi / 4xx / dạng lạ ⇒ cảnh báo + bỏ ⇒ trạng thái đó không vào `completeStatuses` ⇒ SP `violation` / `reviewing` cũ trên Hub không bị đánh "không còn". HTTP 429 ở danh sách tuỳ chọn vẫn làm hỏng cả lượt như luật hiện có. Hạn chế còn lại: SP vừa CHUYỂN live → vi phạm trong lúc danh sách vi phạm bị bỏ
sẽ không còn ở live nên bị đánh "không còn" tới lượt đồng bộ đọc được vi phạm (khi đó upsert xoá `gone_at`) — giống hành vi trước khi có tính năng.

**Hub**: migration 17 thêm 4 cột tuỳ chọn `violation_type / violation_kind / violation_reason / violation_deadline` vào `seller_shop_products`. Trạng thái là chữ tự do (`IsValidStatus`) nên `violation` / `reviewing` được nhận không cần đổi luật; đếm theo trạng thái (`Counts` ở phản hồi chốt + danh sách shop) đã tổng quát nên tự có số Vi phạm / Chờ duyệt;
`NormalizeViolation` chỉ giữ trường vi phạm cho SP trạng thái `violation` (loại con sai dạng → null, KHÔNG từ chối cả phần). Upsert ghi đè 4 cột mỗi lượt (SP hết vi phạm → NULL). API `products` / `by-sku` trả thêm 4 trường. DTO: `SellerShopProductItem` / `SellerShopProduct` thêm 4 tham số tuỳ chọn cuối;
`SellerShopStatuses.Violation / Reviewing`, `SellerShopViolationTypes`.

**Product Man**: tab "Vi phạm (n)" + "Chờ duyệt (n)" cạnh Tất cả / Đang hoạt động / Bản nháp / Không còn; lọc con của Vi phạm (Tất cả loại · Tạm khoá · Hạn chế hiển thị · Đã xoá bởi Shopee, kèm số); dòng tóm tắt shop thêm " · Vi phạm n" / " · Chờ duyệt n" (chỉ khi > 0).
Cột lưới đổi theo bộ lọc (`ShopeeCot.Cho`, độ rộng bind qua BindingProxy, 0 = ẩn): Vi phạm = Loại / Loại vi phạm / Lý do / Hạn sửa-khiếu nại / Cập nhật (+ itemId, Tên, SKU, itemId gốc, SKU trùng, Đồng bộ; ẩn Trạng thái, Về app, Bán gần nhất, Số đơn, Tạo, Sửa; Giá / Tồn chỉ hiện nếu có dòng có số liệu);
Chờ duyệt = như trên không có cột vi phạm; Tất cả = cột cũ + cột "Vi phạm" gọn (loại — lý do, tooltip đầy đủ); các tab khác như trước. Lọc "SKU trùng" tính cả SP vi phạm / chờ duyệt (vẫn chiếm SKU); lọc "không bán được" chỉ áp cho SP đang hoạt động (vi phạm / chờ duyệt không nằm trong kết quả); ô tick xoá chỉ cho SP live (như cũ).
Chống xuất trùng (Excel export / by-sku) đã quét mọi trạng thái nên SKU của SP vi phạm vẫn chặn xuất lại. Luật "suất đăng": app chỉ hiển thị số Shopee báo (đang đăng / hạn mức) — không có chỗ nào tự tính suất còn lại nên không đổi; số trong popup "Hiển thị bản nháp" do Shopee báo (`get_product_count_limit`).

**Cần xác nhận khi chạy thật** (mở Seller Centre → bấm "Đồng bộ SP", xem console tab, dòng `… trang 1: khoá data: …`): (1) 4 URL trả `code 0` (tiền tố `/api/v3/mpsku/list/v2/` đã user xác nhận; chấp nhận `page_size=48` hay phải rơi về 12); (2) tên khoá mảng SP + tổng (`page_info.total`?) ở từng danh sách — nếu danh sách báo "không thấy mảng SP" thì sửa `PRODUCT_ARRAY_KEYS` / `locateTotal`;
(3) tên khoá lý do / loại vi phạm / hạn / mốc cập nhật (có thể ở object con) — nếu cột Lý do / Hạn trống trên Product Man thì sửa regex ở `violationReasonOf / KindOf / DeadlineOf / updatedAtOf`; (4) `list_type=deleted` đúng cho "Đã xoá bởi Shopee" (suy đoán còn lại); (5) danh sách có trả giá / tồn / SKU không (Product Man ẩn cột Giá / Tồn khi không có);
(6) `parent_sku` có mặt ở dòng vi phạm (không thì SKU lấy từ bản cũ Hub — upsert giữ SKU đã biết); (7) SP trùng giữa live và vi phạm có thật xảy ra không (`stats.overridden`).

**Triển khai**: Hub CẦN deploy (migration 17 + lưu / trả 4 trường vi phạm + app Product Man đọc được trường mới); extension mới AN TOÀN với Hub CŨ (Hub cũ nhận `violation` / `reviewing` như trạng thái chữ tự do, bỏ qua 4 trường lạ, tôn trọng `completeStatuses`; chỉ là Product Man cũ không có tab / cột mới và lý do vi phạm không được lưu) — nhưng nên deploy Hub trước. Chưa deploy / chưa phát hành gì.

### Vòng sửa phản biện (2026-12-11, sau commit e632abd)

Sửa các lỗi phản biện đã xác nhận. Ghi đè / bổ sung mô tả ở trên khi mâu thuẫn.

1. **Trình đọc phòng thủ báo "đủ" khi dạng lạ** (`sync-core.js`): mảng dự phòng (khoá lạ) phải KHÔNG rỗng và phần lớn phần tử đọc được id (mảng rỗng / mảng không phải SP không còn bị nhận là "danh sách rỗng"); bỏ khoá `count` khỏi `TOTAL_KEYS`; lật trang không dừng vì "đủ total" (tới trang ngắn / không thêm id mới, trần trang như cũ);
   danh sách chỉ "đủ" (`complete`, trạng thái vào `completeStatuses`) khi có tổng SỐ và số id khác nhau ≥ tổng và không lỗi trang — thiếu tổng / đọc thiếu thì VẪN gửi SP nhưng trạng thái ngoài `completeStatuses` (cảnh báo ở console). `violation` vẫn cần cả ba danh sách con đủ.
2. **SP vừa ở live vừa ở danh sách vi phạm**: (a) Hạn chế hiển thị (`deboosted`) = CỜ — SP ở live giữ status `live` + toàn bộ trường live, chỉ gắn `violationType=deboosted` (+ lý do / loại / hạn); SP chỉ ở danh sách deboosted → dự phòng status `violation`/`deboosted`. Product Man: tab Vi phạm (và lọc con Hạn chế hiển thị) gồm cả SP live bị cờ; các SP đó vẫn nằm ở tab Đang hoạt động, vẫn tick xoá / lọc không bán được.
   (b) trùng id khác (tạm khoá / đã xoá / chờ duyệt vs live / nháp) → TRỘN (`mergeOver`): nền = bản live / nháp, ghi đè status + trường vi phạm + giá trị không null. (c) Hub upsert: danh sách RÚT GỌN (status `violation` / `reviewing` tới) giữ giá trị cũ cho tên / ảnh / phân loại / giá / tồn / mốc tạo / mốc sửa khi tới null (live / nháp là danh sách đầy đủ nên vẫn ghi đè như cũ — giữ nguyên ngữ nghĩa xoá hợp lệ); `first_seen_at` chỉ đặt lại khi SP quay lại từ `gone_at`
   hoặc RỜI bản nháp (nháp → live / chờ duyệt / vi phạm = lúc được đăng); live ↔ vi phạm ↔ chờ duyệt không đặt lại (luật cũ "mọi trạng thái khác live → live" làm kẹt / nhảy mốc).
   **An toàn khi danh sách deboosted không đọc đủ**: snapshot mang `keepDeboostedFlags` (true khi danh sách deboosted bị bỏ / thiếu tổng / đọc thiếu / tắt đọc thêm); extension gửi trường này ở MỌI phần body (`hub-client.buildParts`, chỉ khi true); Hub (`SellerShopSyncRequest.KeepDeboostedFlags`, tham số `$20` của câu upsert) khi true GIỮ 4 cột `violation_*` của dòng cũ nếu dòng cũ là live + `deboosted` và lượt này gửi live KHÔNG kèm cờ; mọi ca khác ghi đè (SP hết bị hạn chế thì cờ bị xoá khi danh sách đọc đủ).
   Không cần migration (chỉ thêm tham số vào câu SQL + trường tuỳ chọn trong body; Hub cũ bỏ qua trường lạ, extension cũ không gửi ⇒ như trước).
3. **403 ở danh sách tuỳ chọn** không còn bị nuốt: ném lại như live (cả lượt hỏng với "lỗi gọi Shopee: HTTP 403"; app `PhanLoaiTheoTomTat` ⇒ shop "forbidden", thử lại cuối lượt), dừng đọc các danh sách còn lại. 429 như cũ.
4. **Độ rộng cột theo bộ lọc** (`ProductManView.xaml`, `MainViewModel.ShopeeViPham.cs`): các `Cot*Width` đổi sang `Mode=TwoWay` + setter (nhớ độ rộng user kéo cho cột, cột ẩn luôn 0): OneWay bị WPF thay mất khi user kéo đầu cột.
5. **"Xem đã chọn"** ở tab Vi phạm / Chờ duyệt dùng bộ cột của Đang hoạt động (`CapNhatCotHienThi(shown, _chiXemDaChon)`).
6. **SKU trùng không tính SP `deleted`** (Đã xoá bởi Shopee — đã khỏi shop): Product Man `ChiemSku` trong `ApplyShopeeFilter`, Hub `GetSellerShopsAsync` (`violation_type IS DISTINCT FROM 'deleted'`). Tạm khoá + hạn chế hiển thị vẫn tính. (Chống xuất trùng by-sku không đổi.)
7. Nit: bỏ `</summary>` thừa ở `SellerShopDtos.cs`.

Test mới: node `extra-lists.test.mjs` (mảng rỗng / không phải SP, `count` không là tổng, thiếu tổng ⇒ không đủ nhưng vẫn gửi, đọc thiếu, lật trang không dừng sớm, cờ deboosted giữ bản live, `keepDeboostedFlags`, trộn, 403); Hub `SellerShopViolationTests` (NormalizeViolation live + deboosted, mảnh SQL, JSON `keepDeboostedFlags`) + PgFact trong `SellerShopsHttpTests`
(cờ giữ / xoá / ghi đè, `banned` cũ không bị giữ, danh sách rút gọn giữ tên / giá / tồn, live ghi đè như cũ, first_seen_at, SKU trùng bỏ `deleted`) — PgFact không chạy được ở máy dev không có Postgres (bị skip); Product Man `MainViewModelProductManTests` (cờ deboosted, lọc không bán được, "Xem đã chọn", SKU trùng, độ rộng cột + guard nguồn XAML).
**Triển khai**: Hub cần deploy lại (đổi câu SQL upsert + đếm SKU trùng + trường `keepDeboostedFlags`); KHÔNG đổi migration (vẫn 17). Extension mới an toàn với Hub cũ (trường lạ bị bỏ qua) nhưng khi đó cờ deboosted không được Hub lưu (Hub cũ chỉ lưu trường vi phạm cho status `violation`). Chưa deploy gì.
