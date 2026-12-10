# Shopee Seller Sync (extension)

Đọc **danh sách SP của shop đang mở trên Seller Centre** (`banhang.shopee.vn`) và đẩy ảnh chụp lên Hub. App **Shopee Upload** đọc lại
từ Hub để:

- xem SP trên shop (màn "Đồng bộ Shopee": Đang hoạt động / Bản nháp / Không còn, SKU trùng trong shop);
- **chống xuất trùng**: SP nguồn có SKU (`B#####`) trùng SP còn trên shop thì không xuất lại.

Đồng bộ **chỉ đọc** Shopee (3 API danh sách: thông tin shop, Đang hoạt động, Bản nháp). Chỉ có bốn việc là thao tác GHI lên Shopee (ba việc cũ + **Gắn video**, mục "Gắn video" bên dưới): nút xanh
**"Hiển thị bản nháp"** (đăng), nút đỏ **"Xoá bản nháp"** (xoá) và khối đỏ **"Xoá SP theo yêu cầu app"** (xoá SP ĐANG BÁN, chỉ theo yêu cầu app tạo trên Hub) — ba mục bên dưới. Extension không bao giờ gửi cookie hay phiên đăng nhập Shopee lên Hub.

## Cài (một lần, trên Brave / Chrome bạn đang dùng hằng ngày)

1. Lấy thư mục `shopee-seller-sync` (trong repo: `extensions/shopee-seller-sync`), để ở một chỗ cố định (đừng để trong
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
2. Bấm **Đồng bộ SP** — ở popup của extension, hoặc thanh nút nổi giữa đỉnh trang.
3. Chờ (vài giây tới vài phút tuỳ số SP; giữa các trang có nghỉ 0,3–0,8 giây). Xong thấy: số SP đang hoạt động / bản nháp, số SP không đọc
   được, số SP Hub đánh dấu "không còn", thời gian.
4. Trong app Shopee Upload: mở màn **Đồng bộ Shopee** → chọn shop trong danh sách bên trái → **Làm mới**. Muốn app chống xuất trùng cho
   shop nào thì gắn shop đó ở màn **Xuất Excel** (ô "Chọn trong các shop đã đồng bộ"; app tự gắn nếu tên shop trùng tài khoản /
   nhãn).

Ngoại lệ hết trang của Bản nháp: số bản nháp chia hết cỡ trang thì trang kế (quá cuối) Shopee có thể trả `code 0` mà không có `data`; chỉ khi đã
đọc đủ total SP khác nhau thì extension coi đó là hết danh sách (ghi log), còn lại vẫn là lỗi "thiếu data" kèm đoạn phản hồi để chẩn đoán.

**Vi phạm + Chờ duyệt (từ 2026-12-11, TUỲ CHỌN):** sau Đang hoạt động + Bản nháp, đồng bộ còn đọc thêm (chỉ đọc) 4 danh sách: Đã tạm khoá / Đã xoá bởi Shopee (`get_banned_product_list`, `list_type=banned` / `deleted`), Hạn chế hiển thị
(`search_deboosted_product_list`) và Chờ duyệt bởi Shopee (`get_reviewing_product_list`), gửi Hub với trạng thái `violation` (kèm loại con + lý do / hạn nếu dò được) và `reviewing`. Danh sách nào lỗi / dạng lạ thì bị bỏ kèm cảnh báo trong console (`CẢNH BÁO: bỏ danh sách …`)
và đồng bộ Đang hoạt động + Bản nháp vẫn thành công như cũ; SP của danh sách bị bỏ không bị Hub đánh "không còn" (trạng thái đó không nằm trong `completeStatuses`). Log trang đầu mỗi danh sách chỉ ghi TÊN khoá để chỉnh lại sau lần chạy thật. HTTP 429 vẫn dừng cả lượt, và HTTP 403 ở danh sách tuỳ chọn cũng dừng cả lượt (như danh sách chính: app nhận ra "HTTP 403" ⇒ thử lại shop cuối lượt).

Vòng sửa phản biện (2026-12-11): (1) một danh sách chỉ được coi là "đọc đủ" (trạng thái vào `completeStatuses`) khi tìm được tổng SỐ (`page_info.total` / `data.total`; khoá `count` không còn dùng làm tổng) VÀ số id khác nhau ≥ tổng; không có tổng / đọc thiếu thì VẪN gửi SP đọc được nhưng Hub không đánh "không còn" theo danh sách đó; mảng dự phòng (khoá lạ) phải không rỗng + phần lớn phần tử có id;
lật trang tới trang ngắn / không thêm id mới (không dừng chỉ vì "đủ total"). (2) "Hạn chế hiển thị" (`deboosted`) là CỜ trên SP đang bán: SP có ở live giữ nguyên bản live (status `live`, đủ tên / giá / tồn / SKU) và chỉ thêm `violationType = deboosted` + lý do / hạn; SP chỉ có ở danh sách đó (không ở live) mới gửi status `violation`.
Tạm khoá / đã xoá / chờ duyệt trùng id với live / nháp thì TRỘN lên bản live / nháp (nền = live / nháp, ghi đè status + trường vi phạm + giá trị không null) thay vì thay cả bản ghi. Danh sách deboosted không đọc đủ / bị bỏ / tắt đọc thêm ⇒ snapshot mang `keepDeboostedFlags: true` (gửi ở MỌI phần body) ⇒ Hub GIỮ cờ hạn chế cũ của SP đang bán chưa thấy cờ lượt này (đọc đủ mà SP hết cờ thì Hub xoá cờ).

Extension **dừng và không gửi gì** (dữ liệu cũ trên Hub giữ nguyên) khi:

- lỗi ở bất kỳ trang nào (mạng, hết phiên, Shopee trả mã lỗi);
- đọc thiếu: số SP khác nhau ít hơn tổng Shopee báo (thường do SP mới chen lên đầu làm trang xáo — extension tự thử lại cả lượt một lần);
- Shopee trả danh sách dưới tên khoá lạ, hoặc trang rỗng mà vẫn còn SP / còn trang sau;
- quá max(5 SP, 5%) SP thiếu hẳn khoá SKU (`parent_sku` / `sku`) — có thể Shopee đổi tên trường SKU. SKU rỗng là SP thật không có SKU:
  vẫn được gửi;
- shop đổi giữa lượt (đăng nhập shop khác ở tab khác).

Đăng nhập lại / thử lại sau.

## Xoá bản nháp

Nút đỏ ở cuối popup ("Vùng nguy hiểm") và dưới nút Đồng bộ của nút nổi. **Xoá thật trên Shopee, không hoàn tác được.** Chỉ xoá BẢN NHÁP, không bao
giờ gửi id SP đang hoạt động.

1. Bấm **Xoá bản nháp**. Extension gọi `shop_info` rồi đọc **hết mọi trang** bản nháp VÀ **hết mọi trang SP đang hoạt động** (cùng hàm đọc và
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

**Nếu tab bị đóng / F5 giữa chừng:** lượt xoá dừng ở lô đang làm. Lần bấm **Xoá bản nháp** sau sẽ đọc lại danh sách thật và chỉ xoá **phần còn
lại** (không có "nhớ" lượt trước). Bấm **Đồng bộ SP** để Hub / app cập nhật.

**Bấm Huỷ ngay sau khi bấm Xoá** thì Huỷ chuyển thành Dừng (không báo "không xoá gì" khi lượt xoá đang chạy): nếu chưa gửi lô nào thì không POST gì.
Lỗi bất ngờ giữa lượt vẫn đọc lại và đồng bộ nếu đã gửi POST nào.

Đang đồng bộ thì không xoá / hiển thị được và ngược lại (một cờ bận trong tab, cộng **khoá chung giữa các tab**: background giữ một khoá toàn cục, tab đang
chạy gửi heartbeat mỗi 10 giây; tab thứ hai bấm Đồng bộ / Xoá / Hiển thị sẽ thấy "đang chạy ở tab khác (…)" kèm đúng tên việc (đồng bộ / xoá bản nháp /
hiển thị bản nháp). Khoá tự hết hạn sau 120 giây không có heartbeat, và nhả ngay
khi tab đóng — không kẹt vĩnh viễn. Khoá lưu trong `chrome.storage.session`).

Request xoá (user gửi 2026-11-20): `POST /api/tool/mass_product/delete_product/?SPC_CDS=…&SPC_CDS_VER=2`, body `{"unpublished_ids":[…]}`, gọi từ content
script cùng origin (`credentials: include`; chỉ URL này mới được POST). Header `sc-fe-session` / `sc-fe-ver` chỉ gửi theo nếu lấy được (tên nơi lưu là
đoán). Log `[seller-sync] delete_product lô 1 response …` trong console của trang cho biết dạng response thật.

## Hiển thị bản nháp

Nút xanh **Hiển thị bản nháp** (popup: khối "Hiển thị bản nháp" ngay trên "Vùng nguy hiểm"; nút nổi: trên nút xoá). **Đăng thật lên Shopee** các bản
nháp của shop đang mở bằng cách **lái chính giao diện Seller Centre** — như người dùng tick "Chọn tất cả" rồi bấm nút **Hiển thị** ở tab Bản nháp, lặp lại.
Không mất dữ liệu nên **không bắt gõ số**, nhưng vẫn phải bấm **Xác nhận** sau khi xem chữ giải thích.

**Không còn gọi API `publish_product`** (từ 2026-12-08): POST theo lô 100 dù nghỉ 5–10 giây vẫn bị Shopee trả HTTP 429. Bây giờ extension chỉ thao tác trên
DOM của trang Bản nháp (`https://banhang.shopee.vn/portal/product/list/unpublished/draft`); mọi request đăng là của chính Seller Centre. Cầu nối main world
(`page-bridge.js`) không còn đường đăng — chỉ còn dùng cho "Xoá SP đang bán". Extension không đọc bản nháp qua API trước khi đăng (bước **Hiển thị bản nháp** chỉ
hiện hộp xác nhận), và không bỏ qua / liệt kê SKU nào — Shopee tự quyết SP nào đăng được (nút mờ + lý do).

**Luồng:**

1. Bấm **Hiển thị bản nháp** → (chỉ ĐỌC, một lần) `GET /api/v3/opt/mpsku/list/get_product_count_limit` lấy `data.current_published` (đang dùng suất) và `data.publish_limit` (giới hạn shop, chỉ tin khi ≥ 50): hộp xác nhận ghi thêm *"Giới hạn shop: L SP, đang dùng U, còn trống Z → lượt này hiển thị tối đa Z SP."*; **Z = 0 → "Shop đã hết suất (U/L)…", không có Xác nhận**; không đọc được (429 / lỗi / code ≠ 0) → *"(không đọc được giới hạn shop — sẽ dựa vào nút Hiển thị của Shopee)"* và vẫn cho xác nhận. Hộp xác nhận: *"Sẽ tự tick "Chọn tất cả" rồi bấm "Hiển thị" của Shopee trên trang Bản nháp, lặp lại sau mỗi lần trang tải lại
   cho tới khi hết bản nháp hiển thị được. Bấm Xác nhận để bắt đầu."* Chưa đụng trang, chưa gọi API nào. Kế hoạch (`planId`) giữ 3 phút, mỗi lúc chỉ một kế hoạch
   (như xoá); **Xác nhận** phải gửi đúng `planId` của kế hoạch đang hiện (kế hoạch lạ / quá hạn bị từ chối). "Chép SKU bỏ qua" luôn rỗng (ẩn).
2. **Xác nhận** → lấy **khoá chung giữa các tab** (loại `publish`), lưu trạng thái lượt chạy vào **`sessionStorage` của tab** (khoá `seller-sync-ui-publish-run`:
   `active`, `startedAt`, `updatedAt`, `round`, `clicks`, `removed`, `lastIds` (id vừa bấm), `noProgress`, `stopRequested`, `shopId`, `before` (số bản nháp lúc đầu),
   `lastNote` (chữ hộp thoại / tooltip gần nhất), `log` (30 dòng cuối)). Tab chưa ở trang Bản nháp thì **tự chuyển tới đó** (`location.assign`), content script mới ở trang đích
   tự chạy tiếp. Lệnh trả về ngay (`started` / `navigating`); tiến độ xem ở nút nổi / popup (đang chạy thì popup hiện tiến độ, có nút **Dừng hiển thị**).
3. **Mỗi vòng** (trên trang Bản nháp, sau khi bảng tải xong — chờ có dòng hoặc chữ "Không có dữ liệu", không chờ lúc còn vòng quay, tối đa 45 giây):
   - (a) **Kiểm tiến triển của lần bấm trước**: trong các id đã bấm có id nào không còn ở danh sách không? Có → ghi nhận; không → `noProgress++`;
     **2 vòng liền không SP nào rời danh sách → dừng** (kèm chữ hộp thoại / tooltip đã bắt được). Bảng trống → xong **"đã hết bản nháp"**.
   - (b) **Nghỉ ngẫu nhiên 5–10 giây** (`LIMITS.publishDelayMinMs/MaxMs`) trước vòng sau (không nghỉ ở vòng đầu; **Dừng** có tác dụng ngay trong lúc nghỉ).
   - (c0) Lúc bắt đầu đọc LẠI hạn mức, lưu `run.quota` {limit, used, left, at} (+ `quotaBase`) vào sessionStorage. Mỗi vòng, suất còn trống ~ `left − số SP đã rời bản nháp kể từ lúc đọc`; nếu biết và **nhỏ hơn số dòng hiển thị được ở trang** → **không** "Chọn tất cả", tick thẳng chừng đó dòng đầu (cùng đường "tick N dòng" + chờ nút sáng + bỏ tick từ dưới lên như (d); có số trong tooltip thì lấy min). Ta đếm ≤ 0 thì **không dừng mù** — vẫn để giao diện Shopee quyết. Tóm tắt cuối thêm *"Giới hạn shop L; lúc bắt đầu đã dùng U, còn trống Z; đã hiển thị N."*.
   - (c) Bấm nhãn **"Chọn tất cả"** ở đầu bảng; chờ thanh dưới hiện và các dòng đã tick. Nút **Hiển thị** của thanh dưới **không mờ** → bấm.
   - (d) Nút mờ (vd *"Bạn đã chọn quá số sản phẩm tối đa được hiển thị"* khi shop chỉ còn vài chỗ hiển thị, hoặc có SP chưa đủ điều kiện): **bỏ tick hết**, rồi **chọn dần** từ trên xuống,
     **chỉ các dòng mà nút "Hiển thị" riêng của dòng không mờ** (dòng có nút mờ = không hiển thị được, **không bao giờ tick**). Sau mỗi lần tick (nghỉ `settleMs`, chờ tối đa `buttonTimeoutMs`)
     xem nút thanh dưới: còn sáng → giữ dòng; vừa mờ → **bỏ tick dòng đó và dừng chọn** (đã chạm số còn được hiển thị). Log *"Chọn dần: giữ 10/20 dòng…"*; giữ ≥ 1 dòng và nút sáng → bấm.
     Vòng sau hết chỗ thì nút riêng của mọi dòng mờ → dừng. **Không dòng nào có nút riêng bấm được → bấm "trang sau"** (SPA, không tải lại; **không đổi cỡ trang**) rồi làm lại bước này;
     hết trang, hoặc dòng đầu tiên đã làm nút thanh dưới mờ (số còn lại = 0) → **dừng với lý do của Shopee**, vd *"Shopee không cho hiển thị: Bạn đã chọn quá số sản phẩm tối đa được hiển thị"*
     (✓ nếu đã hiển thị được SP nào trước đó — tóm tắt có thêm dòng *"Đã hiển thị N SP trước khi Shopee chặn"* —, ✗ nếu chưa).
     **Số trong tooltip:** nếu lý do có số (vd *"Chỉ có thể hiển thị tối đa 69 sản phẩm đang ẩn…"*) → bỏ tick hết rồi tick luôn N dòng đầu có nút riêng sáng (không kiểm từng dòng), chờ nút thanh dưới sáng
     (đọc lại sau 1,2 giây cho chắc) rồi bấm; còn mờ → **bỏ tick từ dưới lên** từng dòng (nghỉ + chờ sau mỗi lần) tới khi sáng, về 0 thì dừng kèm lý do; N = 0 → dừng. Lý do không có số → chọn dần như trên
     (nghỉ 0,8 giây sau mỗi lần tick vì trang 100 dòng cập nhật chậm) và cuối cùng cũng bỏ tick từ dưới lên nếu nút còn mờ (đề phòng đọc trạng thái cũ).
   - (e) Trước khi bấm, lưu `lastIds` + `round` + `clicks` vào sessionStorage. Sau khi bấm: nếu hiện **hộp thoại `.eds-modal`** trong vài giây thì ghi chữ của nó (vào `lastNote` + log);
     là hộp **xác nhận** (nút **primary** có chữ Xác nhận / Hiển thị / Đồng ý / OK / Tiếp tục…) → bấm nút primary đó **một lần**; chỉ báo kết quả → đóng bằng nút primary / nút đóng; tối đa 3 hộp nối nhau.
     **Không bao giờ bấm nút Xóa / Ẩn / Huỷ**; hộp thoại có chữ "xóa/xoá" → dừng ngay, không bấm gì trong hộp.
   - (f) Chờ **Shopee tải lại hẳn** (content script chết, trạng thái ở sessionStorage đưa bản chạy tiếp) hoặc **làm mới tại chỗ** (danh sách đổi / vòng quay bật rồi tắt), tối đa 60 giây;
     hết hạn thì coi là vòng không tiến triển nếu SP còn nguyên.
4. **Chạy tiếp sau khi trang tải lại:** lúc content script khởi động, nếu `sessionStorage` có trạng thái `active` còn hiệu lực (**≤ 30 phút** kể từ lần cập nhật cuối; cũ hơn / sai dạng thì bỏ)
   và URL là trang Bản nháp → **lấy lại khoá `publish`** (cho phép nhận lại khoá còn hạn của **chính tab này, cùng loại** — trang cũ đã chết không nhả được; tab khác đang giữ khoá thì **dừng**
   với thông báo "đang chạy ở tab khác (…)") rồi chạy tiếp vòng lặp, hiện tiến độ ở nút nổi. Tab không còn ở trang Bản nháp thì trạng thái bị bỏ.
5. **Kết thúc** (hết bản nháp / Shopee không cho đăng nữa / 2 vòng không tiến triển / Dừng / lỗi): xoá trạng thái, hiện **tóm tắt** — số vòng, số lần bấm Hiển thị, số SP đã rời bản nháp,
   **bản nháp trước → sau** (số "N Sản Phẩm" nếu đọc được trên trang, không thì số dòng ở trang đầu) và lý do dừng; nếu đã bấm ít nhất một lần thì **tự đồng bộ lên Hub** (như "Đồng bộ SP")
   rồi nhả khoá. Đồng bộ cuối lượt gặp **HTTP 429** → chờ 90 giây rồi đồng bộ lại, tối đa 2 lần (vẫn giữ khoá); vẫn lỗi thì tóm tắt ghi *"Chưa đồng bộ lên Hub — vài phút nữa bấm 'Đồng bộ SP'."*. Số bản nháp "trước → sau" đọc từ phần tử có chữ đúng *"N Sản Phẩm"* (không lẫn nút "Thêm 1 sản phẩm mới"). **Không hẹn tải lại trang** sau lượt này (chính lượt này đã đi qua nhiều lần tải lại của Shopee).

**Nút "Dừng hiển thị"** (nút nổi và popup; **Huỷ** khi đang chạy cũng thành Dừng): đặt cờ dừng (lưu cả vào sessionStorage để tải lại cũng không chạy tiếp); vòng đang bấm dở chạy xong rồi dừng, không bấm thêm.
Mất khoá chung giữa chừng (heartbeat bị từ chối) cũng tự Dừng.

**Selector dùng** (đã chụp từ trang thật; nằm trong `DRAFT_UI` của `sync-core.js`): nhãn "Chọn tất cả" `.draft-product-list-table-header label.eds-checkbox.product-checkbox`; dòng
`.draft-product-list-table-row` với ô tick `.product-checkbox input.eds-checkbox__input` (`name` = id bản nháp); nút Hiển thị của dòng `.draft-product-list-table-action button` (mờ: class `disabled` +
thuộc tính `disabled`, lý do ở `.eds-popover__content` trong `.eds-popover` bao quanh); thanh dưới `.fix-footer` (`.fix-selected-text .count`) và nút Hiển thị
`.fix-footer .fix-operation button` chọn theo **đúng chữ "Hiển thị" + class `eds-button--primary`** (không bao giờ theo vị trí, nên "Xóa" / "Ẩn" cùng thanh không bị bấm); bảng trống `.eds-table__empty`, đang tải
`.eds-table__loading`; hộp thoại `.eds-modal`; trang sau `.eds-pagination.product-list-pagination .eds-pager__button-next`. **Chưa quan sát thật** sau khi bấm Hiển thị (trên shop thử nút đang mờ): có hộp xác nhận / toast / tải lại hẳn hay làm mới tại chỗ — code xử lý cả các khả năng đó;
console / ô kết quả ghi chữ hộp thoại để chỉnh lại nếu cần.

**Khoá:** đang đồng bộ / đang xoá / đang hiển thị thì không chạy việc khác — một cờ bận trong tab (`busy`), cộng khoá chung giữa các tab (`kind` = `publish`).
Tab khác bấm sẽ thấy "đang chạy ở tab khác (hiển thị bản nháp, N giây trước)".

**Sau khi cập nhật extension** (chép đè thư mục): vào `chrome://extensions` (Brave: `brave://extensions`) bấm nút tải lại **↻** của Shopee Seller Sync, rồi
**F5 các tab Seller Centre đang mở** — không thì popup có nút mới nhưng tab vẫn chạy content script cũ (báo "Không gọi được trang" hoặc không có phản hồi).

## Xoá SP đang bán theo yêu cầu app (GĐ15 đợt 2)

**Đây là thao tác GHI nguy hiểm nhất: SP đang bán bị xoá khỏi Shopee, KHÔNG hoàn tác được.** Extension không tự quyết xoá gì: danh sách SP do **app tạo trên
Hub** (màn "Đồng bộ Shopee" → lọc "Không bán được trong…" → tick SP → "Yêu cầu xoá X SP khỏi Shopee"; Hub tự loại SP vừa có đơn). Extension chỉ lấy yêu cầu
của ĐÚNG shop đang mở, cho user xem tóm tắt + bấm Xác nhận, xoá, rồi báo kết quả thật lên Hub (Hub gỡ hẳn các SP đã xoá khỏi danh sách shop → SKU đó xuất Excel đăng lại được).

**Cách dùng:** mở Seller Centre của đúng shop (tab `banhang.shopee.vn`). Nếu Hub có yêu cầu `pending` của shop này, thanh nút nổi giữa đỉnh trang và popup (khối
**"Xoá SP theo yêu cầu app"**, trong "Vùng nguy hiểm") hiện **"App yêu cầu xoá N SP của <shop> (shop_id …)" + nút "Xoá các SP đã chọn"**. Bấm → extension đọc **hết** danh
sách Đang hoạt động (mọi trang) và hiện: "App yêu cầu xoá N SP của <shop> (shop_id); sẽ xoá X SP đang bán; Y không còn đang bán (bỏ qua); Z bị Hub loại (đã có đơn
mới…)", kèm 5 SKU đầu sẽ xoá. Bấm nút đỏ **Xác nhận** để xoá ngay (**không gõ lại số** — số SP đã gõ một lần ở Product Man và Hub giữ làm `confirmedCount`; nút **Huỷ** bỏ kế hoạch).
**Chỉ khi** `confirmedCount` là số nguyên dương VÀ số SP sẽ xoá ≤ `confirmedCount` (cùng luật `DuocXoaTuDong` của check đơn cũ) mới được xác nhận một chạm. Yêu cầu không có `confirmedCount` (Hub nhận yêu cầu
không kèm số: Product Man cũ / client khác), `confirmedCount` = 0, hoặc nhỏ hơn số SP sẽ xoá → panel nói rõ lý do ("Yêu cầu chưa được gõ xác nhận số lượng ở Product Man" / "số SP sẽ xoá (X) lớn hơn số đã xác nhận ở
Product Man (Y)") và hiện ô **gõ số**: phải gõ đúng số SP sẽ xoá, sai thì từ chối ngay (kế hoạch còn nguyên). Trước lô 1 lõi hỏi Hub LẠI: kế hoạch đã hiện đường một chạm mà `confirmedCount` giờ nhỏ hơn / mất → không xoá
(`current` trước mỗi lô cũng kiểm nếu có trả số).
Đổi shop (SPA) khi kế hoạch còn chờ xác nhận → kế hoạch bị gỡ (đang xoá thì không đụng). Cửa sổ xem giữ kết quả hỏi Hub gần nhất của từng shop: quay lại shop cũ trong 60 giây (không hỏi lại) vẫn thấy nút đã có.
Xác nhận gắn với ĐÚNG kế hoạch đang hiện (`planId`): kế hoạch khác / quá hạn → từ chối; bên trong lõi vẫn đối chiếu số SP của kế hoạch. Kế hoạch giữ 3 phút, mỗi lúc chỉ một kế hoạch (dùng chung cơ chế với xoá / hiển thị bản nháp).

**Từ 09/12/2026 đây là CÁCH DUY NHẤT xoá SP đang bán theo yêu cầu app** — app check đơn không còn tự xoá khi ghé shop. Luồng thường dùng: Product Man tạo yêu cầu → mở shop ở cửa sổ xem
("Mở list shop" trên app check đơn, hoặc nút "Mở shop để xoá" của Product Man) → vào đúng shop → bấm "Xoá các SP đã chọn" → kiểm tra tóm tắt → Xác nhận. Hash `#shopee-tools=xoa-sp` (do
"Mở shop để xoá" gắn) tự mở sẵn bảng tóm tắt + nút Xác nhận (vẫn KHÔNG tự xoá — phải bấm).

**Tự hỏi Hub trong cửa sổ xem (chế độ im lặng + cờ `deleteCheck`):** extension ở cửa sổ xem chạy im lặng (`quietAuto: true`, không tự gọi gì khi nạp trang) NHƯNG app check đơn ghi thêm
`deleteCheck: true` vào `app-config.json` CHỈ cho cửa sổ xem (làn Xem; làn check đơn chính không nạp extension này, và nếu có nạp thì không có cờ ⇒ im lặng hoàn toàn). Khi có cờ, extension
tự hỏi Hub "shop này có yêu cầu xoá đang chờ không" để hiện nút **"Xoá các SP đã chọn"**: (1) một lần khi trang nạp và đang ở TRONG một shop; (2) khi URL SPA đi từ trang chọn shop
(`/portal/shop`) vào một shop, hoặc sang shop KHÁC (khoá shop = `cnsc_shop_id` trong URL; đổi trang trong cùng shop không hỏi lại). Ở trang chọn shop không hỏi gì. Tối đa **một lần / shop / phút**.
Mỗi lần hỏi chỉ là `shop_info` + MỘT GET `delete-requests/pending` — không đọc danh sách SP, không đồng bộ, không xoá, không hỏi `unconfirmed`.

**Các chốt an toàn (mỗi chốt có test trong `tests/delete-live*.test.mjs`):**

1. **Id chỉ lấy từ `Items` của yêu cầu Hub** (`GET /api/seller-shops/{shopId}/delete-requests/pending`). Danh sách live chỉ dùng để *loại bớt*, không bao giờ để *thêm*:
   không có đường nào gửi id nằm ngoài `Items` của Hub, kể cả khi SP đó đang live. `assertDeleteLiveBody` kiểm lần cuối ngay trước mỗi POST.
2. **Shop của yêu cầu khác shop của tab → từ chối** (báo cả hai shop_id), không đọc live, không xoá gì. Hub tự trả `409 orders-shop-not-linked` nếu shop chưa ghép shop check đơn → báo nguyên văn.
3. **Ngay trước lô 1** (sau khi user bấm Xác nhận): đọc lại hết live **và hỏi lại Hub**. `requestId` đổi hoặc yêu cầu không còn → huỷ ("yêu cầu đã bị huỷ / thay trên app"), không gửi gì,
   không báo kết quả. Chỉ gửi id ∈ kế hoạch ∩ `Items` mới của Hub ∩ live mới (SP vừa có đơn bị Hub bỏ khỏi `Items` thì không bị xoá).
4. **Hỏi Hub trước MỖI lô** (vòng sửa 1, R3): `GET delete-requests/current` (qua background, lệnh `SELLER_DEL_REQ_CURRENT`) phải trả yêu cầu mới nhất của shop đúng `requestId` của lượt này và còn `pending`.
   Khác đi (app bấm Huỷ, bị thay bằng yêu cầu khác, Hub không còn yêu cầu) hoặc Hub lỗi / trả sai dạng / không trả lời → **dừng như bấm Dừng** ("yêu cầu đã bị huỷ / thay trên app" hoặc "không hỏi được Hub trước lô N"):
   không gửi lô sau, vẫn đọc lại xác nhận rồi báo Hub phần đã xoá thật kèm lý do. Hỏi ngay trước lô 1 mà đã khác thì huỷ gọn (không POST, không đọc lại, không báo).
   Gõ đúng X; kiểm lại `shop_info` trước **mỗi** lô (đổi shop → dừng ngay, không đồng bộ shop mới); lô 20 id, nghỉ ngẫu nhiên 1–2 giây; lô lỗi / 429 / 403 → dừng; nút **Dừng xoá SP**
   (lô đang gửi chạy xong, từ lô sau không gửi; đang nghỉ thì dừng ngay); Huỷ ngay sau khi bấm Xoá = Dừng. Khoá chung giữa các tab (`kind` = `deleteLive`, nhãn "xoá SP đang bán").
5. **Mọi kết luận "đã xoá" lấy từ lần đọc lại sau khi xoá**, không tin response (chưa có response mẫu của API này; chỉ coi lô là gửi được khi HTTP 200 + `code === 0` hoặc `error === 0`).
   Đọc lại **HẾT danh sách đang bán VÀ HẾT bản nháp** (R5; cả hai phải đọc đầy đủ — dòng thiếu id, đọc thiếu so với total, shop đổi giữa chừng → coi như không đọc được). Id đã gửi mà **vắng ở cả hai**
   → `deletedItemIds`; còn ở một trong hai → `notDeletedItemIds`; id chưa gửi (dừng / lô sau lô lỗi) → không nằm trong danh sách nào. Báo cáo **luôn kèm `attemptedItemIds`** (mọi id đã gửi POST — kể cả lô lỗi) và `verified`.
   **Shopee cập nhật danh sách chậm** (R4b + S3): còn id đã gửi vẫn hiện thì chờ **3 giây** rồi đọc lại, tối đa **2 lần** thêm. Sau đó id thuộc lô **Shopee trả thành công** (hoặc mất response) mà vẫn còn hiện
   **KHÔNG được chốt "chưa xoá"** (có thể Shopee chỉ chậm hơn ~9 giây): cả lượt báo `verified:false` (Hub → `unconfirmed`), user bấm **"Xác nhận lại lần xoá trước"** sau vài phút; chữ báo: "N SP Shopee báo đã xoá nhưng vẫn còn hiện — bấm Xác nhận lại sau vài phút".
   Chỉ id thuộc lô **Shopee TỪ CHỐI RÕ** — HTTP 200 + `code` (hoặc `error`) là **số khác 0**, hoặc HTTP 429 / 403 — mới là `notDeletedItemIds` chắc chắn với `verified:true` (T4). **5xx / 504, body không phải JSON, 200 thiếu `code`
   (chưa có response mẫu), `code` kiểu chuỗi, lỗi mạng / cầu nối hết hạn KHÔNG phải lỗi rõ** (lô có thể đã xoá rồi mà response hỏng): lô đó vẫn dừng lượt như cũ nhưng id còn hiện được coi là *chưa kết luận*; còn lẫn id chưa kết luận thì cả lượt `verified:false`. Luồng "Xác nhận lại" vẫn kết luận dứt khoát (vắng cả đang bán lẫn bản nháp → deleted, còn → notDeleted).
   Nút "Xác nhận lại" được hỏi **độc lập** với yêu cầu `pending` (S4): `pending` trả 409 hay lỗi thì nút vẫn hiện nếu Hub có yêu cầu `unconfirmed`.
   **Lần đọc lại lỗi / thiếu / đổi shop → `verified:false`**, danh sách `deletedItemIds` / `notDeletedItemIds` **rỗng** (`hub-client.js` từ chối cả tin nếu có id mà `verified:false`). Hub giữ yêu cầu ở trạng thái `unconfirmed` (không gỡ dòng nào, SKU chưa bị khoá);
   khối "Xoá SP theo yêu cầu app" hiện nút **"Xác nhận lại lần xoá trước"** (nút nổi và popup): hỏi `GET delete-requests/unconfirmed` (kèm `attemptedItemIds`), đọc hết đang bán + bản nháp, **KHÔNG gửi lệnh xoá nào**, rồi báo `verified:true`
   (vắng cả hai → deleted, còn ở một trong hai → notDeleted); báo Hub trước, đồng bộ sau. Rủi ro còn lại (chờ thử thật): SP bị chuyển sang tab **Vi phạm / Đã ẩn** — đồng bộ không quét các tab đó nên sẽ bị coi là đã xoá.

**Báo kết quả và đồng bộ:** thứ tự là **báo kết quả lên Hub TRƯỚC, đồng bộ lại SAU** (`SELLER_DEL_REQ_RESULT` rồi `syncOnce`). Chưa gửi POST nào thì không báo gì (yêu cầu vẫn `pending`).
`background.js` gửi `POST /api/seller-shops/{shopId}/delete-requests/{id}/result` với `{deletedItemIds, notDeletedItemIds, attemptedItemIds, verified, stopped, message}`; lỗi mạng / 5xx / 408 / 429 thì thử tối đa
**3 lần** (nghỉ 2 giây, 5 giây). Vẫn lỗi (hoặc Hub từ chối token / chưa cấu hình) thì **xếp vào hàng đợi `pendingDeleteResults`** (`chrome.storage.local`, tối đa 100 mục) và **gửi lại ở lần hỏi
yêu cầu xoá hoặc đồng bộ thành công sau**. Khi đó user thấy rõ: **"✗ Chưa báo được Hub (…) — app sẽ vẫn thấy các SP này cho tới khi gửi được"**, kèm số kết quả đang chờ (cũng hiện ở nút nổi / popup
cho tới khi gửi hết). Hub từ chối vĩnh viễn (4xx, vd id không thuộc shop) thì không xếp hàng — báo "Hub từ chối kết quả xoá (…)".

**Request xoá** (user bắt được 2026-11-27, xoá tay 2 SP trên tab live): `POST https://banhang.shopee.vn/api/v3/product/delete_product/?version=3.1.0&SPC_CDS=<cookie>&SPC_CDS_VER=2`,
body `{"product_id_list":[46522336894,46522336879]}`, **không có `Af-Ac-Enc-Sz-Token` trong request mẫu**. Extension gửi nó **qua cầu nối main world** (`page-bridge.js`: Shopee đòi header chống bot `Af-Ac-Enc-Sz-Token` mà SDK trong trang chỉ gắn vào `window.fetch` của TRANG; không có nó thì HTTP 403 — cầu nối là content script `world: "MAIN"`, `run_at: document_start`, chỉ trên `banhang.shopee.vn`, cần Chrome 111+,
kiểm origin + pathname + `event.source === window`, bắt tay ping / pong trước lô 1, hết hạn 60 / 65 giây):
đi bằng `window.fetch` của chính trang, giống hệt trình duyệt thật). Lệnh xoá còn gửi thêm **đúng 4 header** như request thật: `Content-Type`, `caller-source: local_pc`, `locale: vi` (hai cái này do cầu nối tự đặt, cố định) và
`sc-fe-session` / `sc-fe-ver` nếu content đọc được (cùng `pageHeaders` với xoá bản nháp); header nào khác content gửi sang đều bị bỏ. `makeBridgePostJson({ …, path: API.deleteLive })` chỉ nhận đúng path này; hàm mặc định cũng chỉ nhận path này (hiển thị bản nháp không còn đi qua cầu nối); `makePostJson`
(xoá bản nháp) chặn nó. `page-bridge.js` có allow-list **đúng một path** (xoá SP đang bán — **không** có xoá bản nháp, **không** có hiển thị bản nháp) và với path xoá còn kiểm body: chỉ khoá `product_id_list`,
mảng 1–100 số nguyên dương. **Chưa có response mẫu**: log `[seller-sync] delete_product (live) lô 1 response …` trong console của trang ghi lại dạng thật (kể cả nếu có kết quả theo từng SP) — chưa dựa vào nó.

**Hai chế độ yêu cầu (đợt 2b, trường `mode` của `pending` / `current`):** `unsold` = "Xoá SP không bán được theo yêu cầu app" (Hub đã lọc theo số bán, như trên); `manual` = **"Xoá THỦ CÔNG theo yêu cầu app (không kiểm số bán)"**:
Hub KHÔNG kiểm số liệu bán nên SP đang bán chạy cũng có thể nằm trong `Items`; hộp xác nhận (popup + nút nổi) ghi rõ chế độ và nhắc điều này. Thiếu `mode` = `unsold` (Hub cũ); **giá trị lạ → từ chối cả yêu cầu, không xoá gì**.
Mọi chốt còn lại giữ nguyên cho cả hai chế độ (xác nhận đúng kế hoạch, Items ∩ live, hỏi Hub trước MỖI lô, đọc lại, `verified`). Thêm một chốt: `mode` của kế hoạch phải trùng `mode` Hub trả lúc hỏi lại trước lô 1 **và** ở `current` trước mỗi lô — khác (kể cả `current` không còn trường `mode`)
là yêu cầu đã bị thay → dừng như Hub huỷ.

**Hub chặn (409):** `pending` có thể trả `409 sales-data-warning` (dữ liệu bán hàng đang có cảnh báo — extension hiện **nguyên văn các `text` cảnh báo**, không xoá) hoặc `409 orders-shop-changed` (ghép shop check đơn đã bị đổi từ lúc tạo yêu cầu).

**Nếu tab bị đóng / F5 giữa chừng:** lượt xoá dừng ở lô đang làm, **chưa báo Hub** (tab đã mất). Mở lại Seller Centre: Hub vẫn thấy yêu cầu `pending` với đủ SP → bấm "Xoá các SP đã chọn" lại, extension đọc
live thật và chỉ gửi phần còn live (SP đã xoá rồi không còn trong live nên không bị gửi lại); Hub sẽ nhận kết quả của lần đó. Bấm **Đồng bộ SP** để Hub cập nhật trạng thái SP đã mất.

## Bố trí giao diện và tải lại trang (đợt 2c)

**Bố trí** — popup và nút nổi dùng CÙNG thứ tự và cùng tên khối (màu giữ nghĩa: cam = đọc, xanh = đăng, đỏ = xoá thật):
1. **Đồng bộ SP** (cam). Popup có thêm "Cài đặt Hub" dạng link nhỏ ngay dưới nút.
2. **Ô kết quả chung** — MỘT ô cố định ngay dưới "Đồng bộ SP" (popup: `#result`; nút nổi: dòng chữ dưới nút Đồng bộ). Mọi thao tác ghi kết quả / tiến độ vào ô này, không còn chữ kết quả riêng dưới từng nút. Chọn vị trí này vì chỉ có một chỗ để nhìn, không nhảy giữa các khối
   khi panel mở / đóng, và popup (ngắn) vẫn thấy ngay. Popup có thêm dòng "Lần gần nhất" (đồng bộ lần trước) dưới ô này.
3. **Yêu cầu từ app** (viền đỏ) — "App yêu cầu xoá N SP … — thủ công / không bán được" + "Xoá các SP đã chọn", "Xác nhận lại lần xoá trước", cảnh báo kết quả chưa báo được Hub, panel tóm tắt + nút Xác nhận / Huỷ, nút Dừng. **Ẩn cả khối khi không có việc** (popup hiện thêm khi Hub báo lỗi cần đọc, vd cảnh báo dữ liệu).
4. **Bản nháp** (xanh) — "Hiển thị bản nháp" + panel + Dừng.
5. **Vùng nguy hiểm** (dưới cùng, viền đỏ) — "Xoá bản nháp" + panel + Dừng.

**Tải lại trang sau thao tác THÀNH CÔNG.** Sau thao tác do user bấm (popup hoặc nút nổi) mà kết quả trọn vẹn, extension tải lại tab Seller Centre để trang thấy dữ liệu mới. Quyết định là hàm thuần `shouldReloadAfter(op, r, ctx)` trong `sync-core.js`:

| Thao tác | Tải lại khi |
|---|---|
| Đồng bộ SP | đồng bộ ok |
| Hiển thị bản nháp | **không bao giờ** — lượt lái giao diện tự đi qua nhiều lần tải lại của Shopee, xong thì chỉ hiện tóm tắt (không hẹn tải lại) |
| Xoá bản nháp | xoá hết + đọc lại xác nhận + đồng bộ ok |
| Xoá SP theo yêu cầu app | `verified:true`, không dừng, không id chưa xoá, đã báo Hub ok, đồng bộ ok |
| Xác nhận lại lần xoá trước | `verified:true` **và không còn id chưa xoá** (còn thì không tải lại, như xoá SP), báo Hub ok, đồng bộ ok |

**KHÔNG tải lại** khi dừng giữa chừng, lỗi, `verified:false` (chưa xác nhận), Huỷ, chỉ chuẩn bị kế hoạch, chép SKU, gõ sai số, bị từ chối vì bận; hoặc khi tại thời điểm quyết định đang bận / còn phiên ghi chạy / có kế hoạch khác đang chờ xác nhận (sẽ mất kế hoạch).
Vào trang KHÔNG tự chạy thao tác nào (chỉ hỏi Hub có yêu cầu xoá không), nên không có vòng lặp tải lại.
**Hai thao tác trong 1,5 giây:** chỉ giữ MỘT hẹn giờ (thao tác sau huỷ hẹn giờ của thao tác trước); chữ kết quả được NỐI (tối đa 3 kết quả gần nhất, mỗi cái một đoạn, vẫn hạn 2 phút) chứ không đè. Hẹn giờ kích lúc đang bận / có kế hoạch chờ thì bỏ tải lại và chỉ xoá chữ do chuỗi hẹn giờ đó lưu.
**Sau khi đã gọi lệnh tải lại**, mọi thao tác (chạy / chuẩn bị / xác nhận / xác nhận lại — từ popup lẫn nút nổi) bị từ chối ngay với "Trang đang tải lại — chờ vài giây rồi thao tác lại", không lấy khoá chung (cờ chỉ đặt khi lệnh tải lại gọi được).

Thứ tự: xong việc → **nhả khoá chung giữa các tab** → `sendResponse` cho popup (kèm `reloading:true`) → lưu chữ kết quả vào `sessionStorage` của tab (khoá `shopeeSellerSyncLastResult`, kèm thời điểm và tên thao tác) → chờ ~1,5 giây cho user kịp thấy → `location.reload()`
(kiểm lại lúc đó vẫn không bận / không có kế hoạch chờ, không thì bỏ cả chữ đã lưu). Sau khi tải lại, nếu có chữ đã lưu ≤ 2 phút thì hiện trong ô kết quả của nút nổi kèm "(đã tải lại trang)" rồi xoá; quá hạn hoặc sai dạng thì bỏ (vẫn xoá). Popup đang mở hiện chữ kết quả + "Đang tải lại trang Seller Centre…"
và **không báo lỗi đỏ** khi mất kết nối tạm với content script lúc trang tải lại.

## Gắn video (GĐ11b)

Khối **Video** (chàm) ở popup và ở nút nổi, nằm **sau "Bản nháp", trước "Vùng nguy hiểm"** — nút **"Gắn video cho SP"**. Extension **lái giao diện sửa SP** của Seller Centre (gán file vào ô video, bấm Xác nhận ở hộp cắt video, chờ Shopee xử lý, bấm lưu) cho SP đang bán và bản nháp có video trên ổ của app **Shopee Upload**. Không tự dựng body lưu SP. **Bản nháp được gắn video xong thì bấm "Hiển thị" = ĐĂNG luôn SP đó** (trang nháp không có nút lưu nháp); SP đang bán bấm "Cập nhật". SP "Đã ẩn" chưa làm.

**Cần:** app Shopee Upload đang mở (máy chủ video cục bộ `127.0.0.1:<cổng>`, mặc định **17890**); đổi cổng ở trang **Cài đặt** của extension, ô **"Cổng app Shopee Upload"** (để trống = 17890). Extension gọi app bằng **chính token Hub** (header `X-Api-Token`). `host_permissions` đã có `http://127.0.0.1/*` (Chrome không tính cổng trong mẫu) nên không thêm quyền nào. Chỉ **background** gọi app (content script gọi thẳng từ trang https sẽ vướng CORS / quyền mạng cục bộ).

**Dùng:**
1. Mở Seller Centre của shop → **Gắn video cho SP**. Extension đọc **hết** SP đang bán + bản nháp (cùng hàm đọc và chốt "đọc đủ" như đồng bộ / hiển thị bản nháp), chia nhóm rồi hỏi app (`POST /api/video/plan`, tối đa 1000 dòng một lần):
   - SP không SKU → bỏ qua "không có SKU". Bản nháp: `validation_flag` chưa đủ 5 bit (flag & 31 ≠ 31) → "chưa đủ điều kiện hiển thị"; trùng id SP đang bán → "trùng id SP đang bán".
   - **Nhiều SP của shop có cùng SKU → bỏ qua TẤT CẢ các SP đó** ("SKU trùng nhiều SP trên shop"), không gắn cái nào (app ghép video theo SKU nên không biết video của SP nào; app không tự chặn ca này). Đếm trùng trên **mọi SP của shop**: SP đang bán và **mọi** bản nháp, kể cả bản nháp bị loại vì chưa đủ 5 bit validation_flag hay trùng id SP đang bán (bản nháp bị loại giữ lý do riêng, không ghi hai lần). Đếm theo số **id khác nhau**, không theo số dòng (bản nháp trùng id với SP đang bán là CÙNG MỘT SP, không làm SKU của nó thành trùng). So SKU sau `trim`, **không phân biệt hoa thường** (giống app: `ToUpperInvariant`); SP không SKU không bị coi là trùng nhau.
   - App tìm SP gốc của SKU trong **sổ đã xuất** của shop trước; SKU không có trong sổ (xuất trước khi có sổ / từ máy khác) thì tra thêm **bảng Product Man trên Hub** (mọi shop, cùng catalog): ra đúng 1 SP gốc → dùng, ra nhiều SP gốc khác nhau → bỏ qua "SKU ứng với nhiều SP gốc", không có → bỏ qua "SKU không có trong sổ đã xuất lẫn dữ liệu SP trên Hub"; Hub lỗi → "không đọc được Hub". Sổ luôn thắng khi có.
   - App báo `skip` → bỏ qua kèm đúng lý do app nêu. Với dòng app báo `ready`, gọi `get_product_info` (nghỉ ngẫu nhiên **1–2 giây** giữa các lần): `video_list` không rỗng → "đã có video"; thiếu `video_list` / lỗi đọc → bỏ qua (không đoán là chưa có video). **Không bao giờ gắn đè.**
   - **429 khi lập kế hoạch**: mọi lần đọc (danh sách, `shop_info`, `get_product_info`) gặp HTTP 429 thì chờ **30 / 60 / 120 / 180 giây** rồi thử lại cùng URL (4 lần; tiến độ hiện "chờ N giây rồi thử lại (lần k/4)", Huỷ được trong lúc chờ); hết lượt mới báo lỗi 429.
   - **Nhớ SP đã có video** theo shop (`chrome.storage.local`, khoá `videoKnown:<shop_id>`, tối đa 50.000 id): thêm khi `get_product_info` thấy video và khi một SP được gắn xong; lần lập kế hoạch sau bỏ qua các SP này ("đã có video") **không gọi Shopee**.
   - **Trần mỗi đợt**: gom đủ **100 SP chưa có video** thì dừng kiểm; phần chưa kiểm không vào danh sách bỏ qua, tóm tắt có dòng "Còn N SP chưa kiểm — chạy lại sau khi xong đợt này để gắn tiếp" (nếu tick "Tự chạy tiếp các đợt sau đến hết" thì tự chạy tiếp, xem bên dưới).
   - App không trả lời / sai cổng → "Chưa mở app Shopee Upload / sai cổng", không chạy.
2. Hiện tóm tắt **"Sẽ gắn video cho X SP (A đang bán, B bản nháp — bản nháp sẽ được HIỂN THỊ (đăng)) của <shop> (shop_id N); bỏ qua Y"** + số SP bỏ qua theo từng lý do + nút **Chép danh sách bỏ qua** (mỗi dòng `SKU<TAB>lý do`). Có `planId`, giữ 3 phút, một kế hoạch một lúc (như GĐ13/14). Bấm **Xác nhận** mới chạy.
3. **Chạy trên chính tab đó**, mỗi SP một lần chuyển trang: `/portal/product/<id>` (đang bán) hoặc `/portal/product/unpublished/<id>` (bản nháp). Ở trang sửa, content script **chỉ làm việc khi background xác nhận** tab này đang có lượt VÀ URL đúng SP đang chờ (kiểm lại ở content): trang khác không bao giờ bị động vào ô video. Một SP:
   1. chờ ô `.video-manager input[type=file][accept="video/mp4"]` (≤ 45 giây); cầu nối trong trang phải nạp (không thì "Cầu nối trong trang chưa nạp — F5"); gọi lại `shop_info` (shop không đổi); `get_product_info`: `parent_sku` phải trùng SKU trong kế hoạch (lệch → bỏ SP), `video_list` phải rỗng, DOM chưa có video;
   2. xin background bytes video — background tải `GET /api/video/file` (mp4 đã đổi MD5 theo shop) và chuyển theo **mẩu ≤ 1 MB** (base64), content ghép lại, kiểm đúng cỡ; dựng `File("<sku>.mp4")`, gán bằng `DataTransfer`, bắn `change` (bubbles);
   3. chờ hộp "Chỉnh sửa Video" (≤ 20 giây), bấm "Xác nhận" (`button.eds-button--primary`) **trong đúng hộp đó**;
   4. chờ trạng thái **"xong"** (≤ 180 giây): có `.video-duration`, **không** còn chữ "Đang xử lý", **không** còn phần tử tiến độ / quay / lớp phủ đang hiện hay chữ phần trăm trong `.video-manager` (`VIDEO_UI.busySelectors`, đoán; phần tử `display:none` / `visibility:hidden` / `opacity` 0 — của chính nó hoặc tổ tiên trong khối — coi là không hiện; hết hạn thì log tag + class các phần tử còn khớp ra console) — và trạng thái đó phải **giữ nguyên qua 3 lần kiểm cách nhau ≥ 1 giây** rồi mới tiếp (nháy "xong" thoáng qua không đủ); có thông báo lỗi (đỏ ≥ 3 giây) thì SP lỗi kèm chữ lỗi;
   5. báo background "saving" (**phải trả `ok:true`**, không thì lượt đã kết thúc / mất khoá → không bấm), rồi bấm nút lưu bằng `button.click()` theo **đúng chữ** ("Cập nhật" hoặc "Hiển thị"; nút phải hiện và không `disabled`);
   6. chờ tin của `page-bridge.js` (≤ 60 giây), **HTTP 200 + `code === 0`** → thành công; `code ≠ 0` hoặc không có tin → lỗi:
      - **SP đang bán**: chỉ nhận tin có path **kết thúc bằng `update_product_info`**; kiểm lại luôn theo `job.productId`;
      - **bản nháp** (path nút "Hiển thị" chưa biết): nhận tin có path **chứa `product`** (bridge nghe mọi POST `/api/…` trừ path chứa `/get_`, `/search_`, `/check_`); `product_id` lấy từ response, thiếu thì kiểm lại theo `job.productId` với `is_draft=false`;
      - rồi `get_product_info(…, is_draft=false)` (tối đa 3 lần, cách 3 giây): **phải thấy `video_list` không rỗng**, không thì "đã lưu nhưng chưa thấy video".
   **Trước mỗi việc không hoàn tác được** (gán file; báo "saving"; bấm lưu) content kiểm lại: URL trang phải khớp trang sửa của SP đang làm (lệch → failed "trang đã đổi sang SP khác"), và nhịp BEAT 10 giây chưa bị background từ chối (bị từ chối = lượt đã kết thúc / mất khoá → bước dừng ngay).
   Log **mọi** tin bridge (kể cả tin không quyết định gì) trong console của trang: `[seller-sync] gắn video lưu: POST <path> HTTP … code … product_id …` — **dùng để biết request của nút "Hiển thị" (bản nháp), chưa bắt được trước đó**. **Bản nháp đã bấm "Hiển thị"**: response có `product_id` → kiểm theo id đó (không thấy video = lỗi). Không có `product_id`, hoặc không thấy response nào → thử `get_product_info(id nháp, is_draft=false)`: thấy `video_list` → attached; **không kết luận được → trạng thái "chưa xác minh"** (lý do "đã bấm Hiển thị, chưa xác minh được video — xem console / kiểm lại trên Seller Centre"). "Chưa xác minh" **không phải lỗi**, không tính vào ngưỡng 3 lỗi; báo cáo có dòng đếm riêng ("…, chưa xác minh N"), mục liệt kê và nút **Chép chưa xác minh** (popup + nút nổi). SP đang bán không thấy response lưu vẫn là lỗi "không thấy response lưu — xem console".
4. Background nghỉ ngẫu nhiên **10–20 giây** sau mỗi SP đã làm thật — gắn được, lỗi hay chưa xác minh (SP bỏ qua không nghỉ) — rồi sang SP kế; nút nổi / popup hiện "Đang tạm nghỉ giữa các SP (còn N giây) — SP kế: k/tổng" (mất khi SP kế bắt đầu). Lúc nghỉ không có tin nào từ trang nên service worker MV3 có thể bị tắt: background đặt thêm báo thức `chrome.alarms` (quyền `alarms`, dự phòng, đặt ở max(giờ sang SP kế, +30 giây) vì báo thức không sớm hơn 30 giây) để đánh thức và đọc tiếp lượt (timer vẫn là đường chính khi service worker còn sống); nghỉ dài không bị tính là "lượt im" (ngưỡng ngắt 3 phút). **Dừng**: nút "Dừng gắn video" (popup + nút nổi, **từ tab Seller Centre bất kỳ**) — SP đang làm chạy cho xong, không sang SP kế; đang mở trang / nghỉ giữa hai SP thì dừng ngay. **3 SP lỗi liên tiếp** (SP bỏ qua không tính, SP gắn được thì đếm lại) → tự dừng "nghi giao diện Shopee đổi". SP "chưa xác minh" (bản nháp) không cộng, không xoá bộ đếm. **Trần cứng mỗi SP 12 phút** kể từ lúc vào working (BEAT vẫn đều khi bước kẹt ở một `await` thì canh "trang im" không bắt được): chạm trần → SP lỗi "quá thời gian một SP" (tính vào đếm), BEAT sau đó trả `ok:false` để bước tự thoát. **Đã bấm Dừng mà SP đang làm chưa xong sau 3 phút** → BEAT trả `ok:false`, lượt kết thúc. Mọi lần đọc API Seller Centre của bước gắn video (`shop_info`, `get_product_info`, kiểm lại) có hạn **30 giây** (AbortController); `fetchJson` mặc định của các luồng khác không đổi. **Shop đổi giữa lượt** → dừng, không đồng bộ (dữ liệu shop khác). **Tab bị đóng** → lượt kết thúc; lần sau đọc lại từ đầu, SP đã có video tự bị bỏ qua nhờ `get_product_info`.
5. Hết lượt: tab về `/portal/product/list/all`, content **đồng bộ lên Hub** như bấm "Đồng bộ SP" (nếu đã bấm lưu ít nhất một SP và shop không đổi), rồi hiện báo cáo **"Đã gắn X, lỗi Y, bỏ qua Z"** + danh sách lỗi (SKU + lý do, 10 dòng đầu; nút **Chép lỗi** lấy đủ). Báo cáo nằm ở background nên còn sau khi chuyển trang, đóng / mở lại popup vẫn thấy tiến độ "SP x/y". Lượt **không đi qua cơ chế tải lại trang của đợt 2c**.

**Tự chạy tiếp các đợt (ô "Tự chạy tiếp các đợt sau đến hết", tick sẵn):** panel xác nhận (nút nổi + popup) có ô này; một lần **Xác nhận** cho phép chuỗi chạy cho ĐÚNG shop đó, ĐÚNG tab đó (bỏ tick = một đợt như cũ). Trạng thái chuỗi nằm trong trạng thái lượt ở background (`run.chain`: `batch` = đợt đang chạy, `remaining` = số SP chưa kiểm mà kế hoạch đợt đó báo, `prior` = kết quả rút gọn của các đợt đã xong; danh sách bỏ qua gộp qua các kế hoạch ở `SKIPPED_KEY`) nên sống sót khi service worker bị tắt. Khi một đợt xong **bình thường** và đã đồng bộ Hub, nếu `remaining > 0`: pha `batchPause` — nghỉ NGẪU NHIÊN **60–120 giây** (`VIDEO.batchPauseMinMs/MaxMs`; timer là đường chính + `chrome.alarms` dự phòng như nghỉ giữa hai SP; `resume()` hẹn lại phần còn lại sau khi service worker dậy), nút nổi / popup hiện "Đang tạm nghỉ trước đợt kế (còn N giây) — đợt k"; hết nghỉ → pha `planning`: content ở trang danh sách (hỏi trạng thái mỗi 3 giây) lập kế hoạch đợt kế bằng đúng đường đọc của nút "Gắn video cho SP" (đọc đang bán + nháp, hỏi app, `get_product_info`, `videoKnown`) nhưng **không hiện panel xác nhận**, loại các SP đã làm ở đợt trước của chuỗi (`excludeIds` = mọi SP đã có kết quả: gắn được / **lỗi** / bỏ qua / chưa xác minh — SP lỗi vĩnh viễn không bị lập lại; bấm tay lần sau thử lại bình thường), rồi báo `SELLER_VIDEO_NEXT_PLAN` cho background chạy đợt kế. Trong lúc nghỉ / lập kế hoạch content gửi BEAT `{chain:true}` mỗi 10 giây (giữ khoá, báo trang còn sống; im quá 3 phút → "chuỗi tự chạy bị ngắt"). **Chuỗi dừng khi:** bấm **Dừng** (cả lúc đang chạy SP, đang đồng bộ cuối đợt, nghỉ giữa hai đợt hay đang lập kế hoạch — hai pha sau dừng ngay); đợt kết thúc bất thường (3 SP lỗi liên tiếp, shop đổi, mất khoá, tab đóng / chuyển trang, trang danh sách không phản hồi…); kế hoạch kế **không còn SP** (kết thúc bình thường); đợt gắn **0 SP mà có ≥ 1 lỗi** (hỏng toàn bộ — không lặp); shop trong tab khác shop của chuỗi; đủ **30 đợt** (`VIDEO.maxBatches`); lập kế hoạch lỗi (app không trả lời, 429 hết lượt…) — kèm lý do. `remaining = 0` thì chuỗi hết ở đợt đó. **Báo cáo cuối là TỔNG các đợt:** "Đợt 1–k: đã gắn X, lỗi Y, bỏ qua Z" + lý do dừng; "Chép lỗi" lấy lỗi của mọi đợt.

**Khoá chung:** loại `attachVideo` (nhãn "gắn video"). Vì lượt đi qua nhiều lần chuyển trang (content script chết mỗi lần), **background giữ khoá và tự gia hạn** suốt lượt (nhịp 10 giây khi service worker còn sống, cộng mỗi tin từ trang: HELLO / nhịp 10 giây của content khi đang làm một SP / kết quả), nhả khi lượt xong / dừng / tab đóng / bị ngắt. Đang đồng bộ / xoá / hiển thị thì không bắt đầu được và ngược lại (báo "đang chạy ở tab khác (gắn video, N giây trước)").

**Hết dung lượng `chrome.storage.session` lúc kết thúc lượt:** danh sách bỏ qua (`SKIPPED_KEY`) được **xoá trước**, rồi mới ghi báo cáo; ghi báo cáo lỗi thì thử bản rút gọn (ghi "đã cắt"); không lưu nổi pha `done` thì xoá trạng thái lượt; **khoá luôn được nhả**.

**Service worker MV3 bị tắt giữa lượt:** trạng thái lượt (tab, shop, hàng đợi, kết quả, cờ dừng, SP đang làm, giai đoạn) lưu ở `chrome.storage.session`; worker dậy lại thì `resume()` đọc tiếp (đang nghỉ giữa hai SP → sang SP kế; đang chờ trang → canh lại; trang tải lại giữa lúc đã bấm lưu → nhận việc "kiểm lại" thay vì làm lại). Nhịp 10 giây của background **chỉ gia hạn khoá**, không làm mới mốc "có hoạt động" — mốc đó chỉ do tin từ trang (HELLO / BEAT / PHASE / RESULT) làm mới. Lượt im quá **3 phút** (không tin nào từ trang) ở các giai đoạn chờ trang thì kết thúc rõ ràng **"lượt bị ngắt"** (lúc mở popup / HELLO / bắt đầu lượt mới) và nhả khoá — không treo im. Giai đoạn **working / saving** có canh riêng: trang im quá **5 phút** (không BEAT / PHASE) → SP đó lỗi **"trang không phản hồi"** (tính vào đếm 3 lỗi liên tiếp) rồi đi tiếp / kết thúc (kể cả khi đã bấm Dừng); tab của lượt nạp một trang không phải trang sửa của SP đang làm (đăng nhập, danh sách, trang lỗi…) khi chưa bấm lưu → SP đó lỗi **"trang bị chuyển đi giữa chừng"** (đã bấm lưu thì vẫn "kiểm lại video"). Content mà background đã giao việc nhưng không làm được (tab bận, URL lệch, việc sai dạng) báo **RESULT failed kèm lý do**, không im lặng. Mất khoá (hết hạn, việc khác chen vào) cũng kết thúc "bị ngắt". Tab không tới trang sửa trong 60 giây → SP đó lỗi, sang SP kế; về danh sách mà content im quá 120 giây → kết thúc kèm lời nhắc bấm Đồng bộ SP. Canh này tính từ **lần hoạt động cuối**, không cố định từ lúc bắt đầu: lúc đồng bộ Hub cuối lượt content gửi BEAT `{sync:true}` mỗi 10 giây (shop lớn đồng bộ vài phút không bị cắt); bước "kiểm lại video sau khi lưu" cũng gửi BEAT như bước working.

**Phần nghe của `page-bridge.js`:** thêm vào cầu nối MAIN world (không đổi đường POST sẵn có), bọc `window.fetch` và `XMLHttpRequest.prototype.open / send` của trang để **chỉ nghe** POST cùng origin tới `/api/…` (trừ path chứa `/get_`, `/search_`, `/check_`) và chuyển cho content `{ path, status, code, product_id }` — không body, header, cookie. **Mặc định tắt và không bọc gì**: chỉ khi content gửi `{kind:"watch", on:true}` (bắt đầu một SP) cầu nối mới cài wrapper; `on:false` (xong) gỡ về **đúng hàm gốc** đã lưu lúc cài. Ngoài lúc nghe, `window.fetch` và `XMLHttpRequest.prototype.open / send` là đúng object gốc của trang (nếu trang bọc chồng lên trong lúc nghe thì không ghi đè, wrapper còn sót chỉ chuyển thẳng). Request của chính cầu nối không bao giờ thành tin.

**Điểm cần thử thật trên shop** (chưa chạy trên Shopee thật): path request của nút "Hiển thị"; selector thông báo lỗi tải video (`VIDEO_UI.errorSelectors` là đoán — chốt chặn thật là các hạn chờ + `get_product_info`); selector tiến độ / lớp phủ (`VIDEO_UI.busySelectors`, đoán — nếu trang có phần tử `overlay` / `progress` luôn hiện thì SP nào cũng hết hạn "chưa xử lý xong (còn thấy phần tử …)": lý do nêu đúng selector để sửa); SDK chống bot của Shopee có chấp nhận `window.fetch` / XHR đã bị bọc không; `video_list` có luôn có mặt (kể cả rỗng) trong `get_product_info` của SP chưa có video không (thiếu thì extension bỏ qua SP đó); lượt chạy qua nhiều SP với service worker thật bị tắt.

## Do app Shopee Suite điều khiển (Tự động Product Man)

Nhóm **"Tự động"** trên ribbon tab Product Man của app Shopee Suite chạy **Đồng bộ**, **Gắn video** hoặc **Xoá bản nháp** lần lượt từng shop của một tài khoản, ngay trong cửa sổ xem (hồ sơ Brave riêng của "Mở list shop"). App không lái giao diện của extension này; nó nhờ extension Đơn hàng tiêm một script vào tab shop, script đó nói chuyện với content script của extension này bằng `window.postMessage` (file `app-drive.js`, nạp trước `content.js`). Việc thật vẫn đi ĐÚNG hàm của các nút bấm tay (`run`, `prepareVideo` → `confirmVideo`).

- **Khoá:** chỉ cửa sổ xem của app có. `app-config.json` của bản chép (làn Xem) có thêm `appDriveKey` (16–128 ký tự [0-9a-f], app sinh MỖI lần mở cửa sổ xem); background chỉ trả khoá cho content khi `quietAuto` + `deleteCheck` + khoá hợp lệ (tin `SELLER_APP_MODE`). Brave check đơn (làn Chính) và Brave cài tay không có khoá ⇒ không nhận lệnh nào. Tin sai khoá / sai nguồn / lệnh lạ bị bỏ **im lặng** (không trả lời).
- **Tin:** `{__ssApp:true, id, khoa, cmd}` → trả lời `{__ssAppReply:true, id, …}`. `cmd`: `ping` (→ `{ok, shopId}`) · `syncStart` · `syncStatus` · `videoStart` · `videoStatus` · `videoStop` · `deleteDraftsStart` · `deleteDraftsStatus` · `deleteDraftsStop` · `deleteLiveStart` · `deleteLiveStatus` · `deleteLiveStop`. `…Start` trả NGAY `{ok:true, started:true}` (đang chạy mà gọi lại ⇒ `{ok:false, reason:"busy"}`); kết cục đọc bằng `…Status` (`{running, done, …}`). Trạng thái lượt gần nhất nằm trong sessionStorage của tab nên sống qua tải lại / chuyển trang (gắn video chuyển trang liên tục); lượt "đang chạy" mà trang đã nạp lại bị coi là bị ngắt.
- **Sync video** = `prepareVideo()` rồi `confirmVideo(planId, {autoContinue:true})` không qua panel: chuỗi đợt tự chạy tới hết như khi tick "Tự chạy tiếp". Kế hoạch rỗng ⇒ `nothing`; lỗi lập kế hoạch ⇒ `failed` kèm `loai` ∈ `no-app` (máy chủ video của Product Man chưa chạy / sai cổng) · `rate-limit` · `login` · `captcha` · `other`. **Bản nháp gắn video xong được ĐĂNG** (như extension vẫn làm).
- **Xoá bản nháp tự động** (`deleteDraftsStart`): chạy ĐÚNG lõi của nút "Xoá bản nháp" bấm tay — `prepareDelete()` (đọc hết bản nháp + SP đang hoạt động, lập kế hoạch có `planId`, loại id trùng SP đang hoạt động) rồi `confirmDelete(typed, planId)` — không có lõi xoá mới. Khác duy nhất: người gõ số được thay bằng CHÍNH số đếm + `planId` của kế hoạch vừa lập (app đã hỏi người dùng MỘT lần, nêu rõ xoá TOÀN BỘ bản nháp của mọi shop, không hoàn tác); kế hoạch bị thay / quá hạn (3 phút) ⇒ không xoá. Shop không có bản nháp ⇒ `nothing:true` ("không có bản nháp"). `deleteDraftsStatus` → `{running, done, success, nothing, count, text, reason, loai}`; `deleteDraftsStop` huỷ lúc lập kế hoạch hoặc dừng lô (lô đang gửi dở chạy xong). Trang tải lại giữa lúc xoá ⇒ lượt bị coi là ngắt (không báo thành công giả). Cùng cổng khoá `appDriveKey` như các lệnh khác.
- **Tự xoá SP đang bán theo yêu cầu** (`deleteLiveStart`, 2026-12-11): chạy ĐÚNG hai hàm của panel "Xoá các SP đã chọn" — `prepareDeleteLive()` (tìm yêu cầu `pending` của shop theo shop_id của tab, đọc SP đang bán, lập kế hoạch + `planId`) rồi `confirmDeleteLive(planId, số SP)` (khoá, claim, từng lô 20, kiểm lại Hub trước mỗi lô, báo tiến độ / kết quả) — không có đường xoá thứ hai. Cổng RIÊNG: file `app-config.json` phải có cờ `deleteLive: true` (cùng `quietAuto` + `deleteCheck` + `appDriveKey`; app chỉ ghi cho lượt xoá này, cửa sổ đóng ngay sau lượt); `deleteDrafts` không mở được lệnh này và ngược lại (thiếu ⇒ `delete-not-enabled`). Lệnh BẮT BUỘC mang `shopId` khớp `cnsc_shop_id` của tab (lệch ⇒ `shop-mismatch`), kế hoạch phải thuộc đúng shop đó. Chỉ tự xoá khi kế hoạch là `oneClick` (yêu cầu đã có `confirmedCount` do người dùng gõ ở Product Man và `count <= confirmedCount`); yêu cầu cũ chưa có số ⇒ huỷ kế hoạch, báo "chưa được xác nhận số lượng — xoá tay bằng nút Xoá các SP đã chọn". Không có yêu cầu / hết SP ⇒ `nothing:true`. `deleteLiveStatus` / `deleteLiveStop` như bản nháp. Chỉ tự xoá yêu cầu có `autoDelete: true` (Hub cột `auto_delete`, migration 18; Product Man mới gửi): thiếu cờ ⇒ `deleteLiveStart` từ chối ("không bật tự xoá"), yêu cầu cũ vẫn hết hạn sau 24 giờ ở Hub. Yêu cầu `autoDelete` không hết hạn. Không có SP đủ điều kiện (`nothing`) ⇒ extension chốt yêu cầu trên Hub (`verified:true`, danh sách rỗng) — lỗi tạm (mạng / 429 / 403 / claim) KHÔNG chốt. `deleteLiveStop`: đợi lượt báo kết thúc (≤60 s) rồi mới trả gói kết quả.
- Test: `tests/app-drive.test.mjs`.

## Cho người phát triển

- Test: `node --test "extensions/shopee-seller-sync/tests/*.test.mjs"` (chạy từ thư mục `workspace/`).
- Gắn video (GĐ11b): `video-run.js` (điều phối lượt ở background, store / khoá / hẹn giờ truyền vào được), `video-client.js` (gọi app cục bộ), phần thuần trong `sync-core.js` (kế hoạch, một bước một SP qua bộ chuyển DOM `makeVideoUi`, chuyển mẩu, báo cáo); test `video-*.test.mjs` (`video-flow` chạy background + content + page-bridge thật nối bằng tin nhắn).
- `page-bridge.js`: cầu nối main world chỉ cho "Xoá SP đang bán theo yêu cầu app" (xem mục trên); test nạp nó vào vm cùng content script qua một bus `postMessage` giả.
- `sync-core.js`: phần thuần (gọi API qua `fetchJson` truyền vào, chuẩn hoá, phân trang, luật "lỗi thì không có ảnh chụp"). Xoá bản nháp và xoá SP đang bán dùng
  chung bộ máy `runWriteBatches` (chia lô, kiểm shop trước mỗi lô, nghỉ, Dừng, đọc lại xác nhận), `createWriteSession` và `makePostTo`; mỗi việc chỉ khai
  phần riêng (`deleteSpec` / spec của xoá SP đang bán: body, cách đọc response, đọc lại trước lô đầu, câu báo). **Hiển thị bản nháp** không dùng bộ máy này: `DRAFT_UI` (selector),
  `makeDraftListUi` (bộ chuyển DOM, như `makeVideoUi`), `publishUiStep` / `runPublishUi` (một vòng / vòng lặp, nhận adapter + sleep + đồng hồ), `newPublishRun` / `parsePublishRun` (trạng thái sessionStorage);
  `content.js` chỉ nối dây (sessionStorage, khoá, hiển thị, đồng bộ Hub). Test: `publish.test.mjs` + `draft-fake.mjs` (DOM giả của trang Bản nháp + đồng hồ giả).
- `hub-client.js`: ngoài gửi ảnh chụp, có `getDeletePending` / `postDeleteResult` / `createResultQueue` / `reportDeleteResult` cho "Xoá SP theo yêu cầu app" (thử lại 3 lần + hàng đợi `pendingDeleteResults`). Gửi ảnh chụp lên `POST /api/seller-shops/{shopId}/sync` theo phần (2.000 SP / phần, cùng `syncId`); phần nào lỗi thì
  dừng, không gửi phần cuối → Hub không chốt, không đánh dấu SP nào "không còn".
- Dạng `products` của tab Đang hoạt động (`live_all`) chưa thấy dữ liệu thật: extension đọc phòng thủ và ghi log (console của trang,
  tiền tố `[seller-sync]`) danh sách khoá của SP để chỉnh sau.

## Trang chọn shop (list shop) — khoá nút

Ở trang chọn shop của Seller Centre (`banhang.shopee.vn/portal/shop`, có / không có `/`, query, hash) CHƯA mở shop nào, mà Seller Centre giữ "shop hiện tại" ở server (dính) — thao tác ở đây sẽ tác động lên shop mở lần cuối. Vì vậy nút nổi và popup **khoá mọi nút bắt đầu việc** (Đồng bộ, Gắn video, Xoá / Hiển thị bản nháp, Xoá SP theo yêu cầu app, Kiểm yêu cầu xoá) và hiện gợi ý "Chọn một shop trong danh sách để thao tác."; nút **Dừng** của lượt đang chạy vẫn dùng được. URL có `cnsc_shop_id=<số>` hoặc bất kỳ trang khác của `banhang.shopee.vn` thì coi là đã ở trong shop (tài khoản đăng nhập thẳng 1 shop không có trang chọn). Nút nổi kiểm lại URL mỗi giây (Seller Centre là SPA, đổi trang không tải lại); popup kiểm theo URL tab đang mở. Hàm thuần `dangOTrangChonShop(url)` có hai bản sao y hệt trong `content.js` và `popup.js` (test `tests/no-shop.test.mjs` khoá hai bản khớp nhau; KHÔNG đặt trong `sync-core.js`).
