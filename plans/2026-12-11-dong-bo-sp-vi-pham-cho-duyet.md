# Đồng bộ SP: thêm danh sách "Vi phạm" + "Chờ duyệt bởi Shopee"

Ngày: 2026-12-11 · Nhánh: `feat/harvest-app` · Trạng thái: XONG (chưa deploy Hub)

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
Ưu tiên khi trùng id: vi phạm > chờ duyệt > đang hoạt động > bản nháp (`stats.overridden` đếm SP live / nháp bị thay).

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
