# Shopee Seller Sync (extension)

Đọc **danh sách SP của shop đang mở trên Seller Centre** (`banhang.shopee.vn`) và đẩy ảnh chụp lên Hub. App **Shopee Upload** đọc lại
từ Hub để:

- xem SP trên shop (màn "Đồng bộ Shopee": Đang hoạt động / Bản nháp / Không còn, SKU trùng trong shop);
- **chống xuất trùng**: SP nguồn có SKU (`B#####`) trùng SP còn trên shop thì không xuất lại.

Đồng bộ **chỉ đọc** Shopee (3 API danh sách: thông tin shop, Đang hoạt động, Bản nháp). Duy nhất nút đỏ **"Xoá tất cả bản nháp"** (mục bên dưới) là
thao tác GHI lên Shopee. Extension không bao giờ gửi cookie hay phiên đăng nhập Shopee lên Hub.

## Cài (một lần, trên Brave / Chrome bạn đang dùng hằng ngày)

1. Lấy thư mục `shopee-seller-sync` (trong repo: `workspace/extensions/shopee-seller-sync`), để ở một chỗ cố định (đừng để trong
   Downloads rồi xoá).
2. Mở `brave://extensions` (Chrome: `chrome://extensions`).
3. Bật **Chế độ dành cho nhà phát triển** (Developer mode) ở góc trên bên phải.
4. Bấm **Tải tiện ích đã giải nén** (Load unpacked) → chọn thư mục `shopee-seller-sync` (thư mục có `manifest.json`).
5. Ghim extension lên thanh công cụ (biểu tượng mảnh ghép → ghim "Shopee Seller Sync").
6. Bấm biểu tượng → **Cài đặt Hub**: nhập URL Hub (vd `https://api.schedra.net`) + token (`X-Api-Token`, token chung các app) → **Lưu**
   → **Kiểm tra kết nối** thấy "✓" là xong.
7. Các tab Seller Centre đang mở từ trước khi cài: bấm F5 một lần.

Cập nhật bản mới: chép đè thư mục, bấm nút tải lại (↻) của extension trong trang extensions, rồi F5 tab Seller Centre.

## Dùng

1. Đăng nhập Seller Centre của shop cần đồng bộ.
2. Bấm **Đồng bộ SP** — ở popup của extension, hoặc nút nổi nhỏ góc dưới trái trang.
3. Chờ (vài giây tới vài phút tuỳ số SP; giữa các trang có nghỉ 0,3–0,8 giây). Xong thấy: số SP đang hoạt động / bản nháp, số SP không đọc
   được, số SP Hub đánh dấu "không còn", thời gian.
4. Trong app Shopee Upload: mở màn **Đồng bộ Shopee** → chọn shop trong danh sách bên trái → **Làm mới**. Muốn app chống xuất trùng cho
   shop nào thì gắn shop đó ở màn **Cấu hình & xuất Excel** (ô "Chọn trong các shop đã đồng bộ"; app tự gắn nếu tên shop trùng tài khoản /
   nhãn).

Extension **dừng và không gửi gì** (dữ liệu cũ trên Hub giữ nguyên) khi:

- lỗi ở bất kỳ trang nào (mạng, hết phiên, Shopee trả mã lỗi);
- đọc thiếu: số SP khác nhau ít hơn tổng Shopee báo (thường do SP mới chen lên đầu làm trang xáo — extension tự thử lại cả lượt một lần);
- Shopee trả danh sách dưới tên khoá lạ, hoặc trang rỗng mà vẫn còn SP / còn trang sau;
- quá max(5 SP, 5%) SP thiếu hẳn khoá SKU (`parent_sku` / `sku`) — có thể Shopee đổi tên trường SKU. SKU rỗng là SP thật không có SKU:
  vẫn được gửi;
- shop đổi giữa lượt (đăng nhập shop khác ở tab khác).

Đăng nhập lại / thử lại sau.

## Xoá tất cả bản nháp

Nút đỏ ở cuối popup ("Vùng nguy hiểm") và dưới nút Đồng bộ của nút nổi. **Xoá thật trên Shopee, không hoàn tác được.** Chỉ xoá BẢN NHÁP, không bao
giờ gửi id SP đang hoạt động.

1. Bấm **Xoá tất cả bản nháp**. Extension gọi `shop_info` rồi đọc **hết mọi trang** bản nháp VÀ **hết mọi trang SP đang hoạt động** (cùng hàm đọc và
   cùng các chốt "đọc đủ" như đồng bộ, tự thử lại cả lượt một lần khi đọc thiếu). Đọc thiếu / lỗi thì **không xoá được gì**. Id dùng để XOÁ chỉ lấy
   từ khoá `id` của dòng bản nháp (không dùng `product_id` / `item_id`).
2. Hiện tên shop, shop_id, **số bản nháp N** và 5 tên đầu. Bản nháp có id **trùng một SP đang hoạt động** bị **loại khỏi kế hoạch** và được báo
   riêng ("N bản nháp trùng id SP đang hoạt động — đã LOẠI"). Shop không có bản nháp (N = 0) thì báo không có gì để xoá. Những dòng không đọc được id
   được báo "N dòng không đọc được id — sẽ KHÔNG bị xoá". Mỗi kế hoạch có một `planId`; popup / nút nổi gửi kèm `planId` khi xác nhận, **không khớp
   kế hoạch hiện tại (vd panel của shop A trong khi kế hoạch mới là shop B) thì bị từ chối**, và panel luôn đổi theo kế hoạch hiện tại.
3. **Gõ đúng số N** vào ô rồi bấm Xoá — gõ sai thì không xoá gì (câu báo kèm tên shop; gõ lại được). Kế hoạch giữ **3 phút**; quá hạn thì báo rõ
   (cả trên nút nổi) và phải đọc lại.
4. Ngay sau khi bạn xác nhận, **trước lô đầu tiên**, extension **đọc lại** toàn bộ bản nháp và SP đang hoạt động, và chỉ gửi những id **có trong kế
   hoạch VÀ vẫn còn là bản nháp VÀ không trùng SP đang hoạt động** (vd bản nháp vừa được "Hiển thị" giữa chừng sẽ không bị gửi). Nhỏ hơn kế hoạch thì báo rõ
   ("kế hoạch X, gửi Y: Z không còn là bản nháp, W đã thành SP hoạt động") nhưng vẫn xoá phần giao; shop đã đổi so với lúc đọc thì huỷ.
5. Xoá theo **lô 20 id**, nghỉ ngẫu nhiên 1–2 giây giữa các lô. Một lô chỉ được coi là thành công khi **HTTP 200 VÀ có `code === 0` hoặc
   `error === 0`**. Response khác (kể cả `{}` hay `{"message":"success"}` — "chưa xác nhận"), `code` / `error` khác 0, message lỗi, response không
   đọc được, lỗi mạng, danh sách lỗi theo id: **dừng ngay**, không gửi các lô sau. Popup / nút nổi hiện tiến độ **"lô x/y"**.
   **Trước MỖI lô** extension gọi lại `shop_info`: shop đã đổi giữa lượt (đổi shop trong cùng tab) thì **dừng**, không gửi lô sau, **không đồng bộ
   dữ liệu shop mới lên Hub** ("shop đã đổi giữa lượt — dừng").
   **Không đóng hay F5 tab Seller Centre trong lúc xoá.**
6. Đã gửi POST nào (kể cả POST lỗi — Shopee có thể đã xoá rồi) thì **luôn** đọc lại **hết các trang** bản nháp để xác nhận: số "đã mất" lấy từ lần
   đọc lại chứ không phải số lô đã gửi (vd "Dừng do lỗi lô 1 (…): thực tế đã mất 20, còn 25"). Id đã gửi xoá mà vẫn còn được in ra (10 id đầu + "và N
   id khác"; danh sách đủ trong console, tiền tố `[seller-sync]`). Rồi tự đồng bộ lên Hub như bấm "Đồng bộ SP" để app thấy ngay.

**Nút "Dừng xoá"** (hiện cạnh tiến độ, ở cả popup và nút nổi): bấm thì lô đang gửi dở vẫn chạy xong (không cắt ngang được một request đã đi), từ lô sau
không gửi gì; đang nghỉ giữa hai lô thì dừng ngay. Vẫn đọc lại để xác nhận, báo "Đã dừng: đã xoá X, còn Y bản nháp" và đồng bộ lên Hub. Trạng thái
(tiến độ, nút Dừng) nằm trong tab Seller Centre — đóng popup rồi mở lại vẫn thấy.

**Nếu tab bị đóng / F5 giữa chừng:** lượt xoá dừng ở lô đang làm. Lần bấm **Xoá tất cả bản nháp** sau sẽ đọc lại danh sách thật và chỉ xoá **phần còn
lại** (không có "nhớ" lượt trước). Bấm **Đồng bộ SP** để Hub / app cập nhật.

**Bấm Huỷ ngay sau khi bấm Xoá** thì Huỷ chuyển thành Dừng (không báo "không xoá gì" khi lượt xoá đang chạy): nếu chưa gửi lô nào thì không POST gì.
Lỗi bất ngờ giữa lượt vẫn đọc lại và đồng bộ nếu đã gửi POST nào.

Đang đồng bộ thì không xoá được và ngược lại (một cờ bận trong tab, cộng **khoá chung giữa các tab**: background giữ một khoá toàn cục, tab đang chạy gửi
heartbeat mỗi 10 giây; tab thứ hai bấm Đồng bộ / Xoá sẽ thấy "đang chạy ở tab khác (…)". Khoá tự hết hạn sau 120 giây không có heartbeat, và nhả ngay
khi tab đóng — không kẹt vĩnh viễn. Khoá lưu trong `chrome.storage.session`).

Request xoá (user gửi 2026-11-20): `POST /api/tool/mass_product/delete_product/?SPC_CDS=…&SPC_CDS_VER=2`, body `{"unpublished_ids":[…]}`, gọi từ content
script cùng origin (`credentials: include`; chỉ URL này mới được POST). Header `sc-fe-session` / `sc-fe-ver` chỉ gửi theo nếu lấy được (tên nơi lưu là
đoán). Log `[seller-sync] delete_product lô 1 response …` trong console của trang cho biết dạng response thật.

## Cho người phát triển

- Test: `node --test "extensions/shopee-seller-sync/tests/*.test.mjs"` (chạy từ thư mục `workspace/`).
- `sync-core.js`: phần thuần (gọi API qua `fetchJson` truyền vào, chuẩn hoá, phân trang, luật "lỗi thì không có ảnh chụp").
- `hub-client.js`: gửi ảnh chụp lên `POST /api/seller-shops/{shopId}/sync` theo phần (2.000 SP / phần, cùng `syncId`); phần nào lỗi thì
  dừng, không gửi phần cuối → Hub không chốt, không đánh dấu SP nào "không còn".
- Dạng `products` của tab Đang hoạt động (`live_all`) chưa thấy dữ liệu thật: extension đọc phòng thủ và ghi log (console của trang,
  tiền tố `[seller-sync]`) danh sách khoá của SP để chỉnh sau.
