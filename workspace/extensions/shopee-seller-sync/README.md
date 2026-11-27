# Shopee Seller Sync (extension)

Đọc **danh sách SP của shop đang mở trên Seller Centre** (`banhang.shopee.vn`) và đẩy ảnh chụp lên Hub. App **Shopee Upload** đọc lại
từ Hub để:

- xem SP trên shop (màn "Đồng bộ Shopee": Đang hoạt động / Bản nháp / Không còn, SKU trùng trong shop);
- **chống xuất trùng**: SP nguồn có SKU (`B#####`) trùng SP còn trên shop thì không xuất lại.

Đồng bộ **chỉ đọc** Shopee (3 API danh sách: thông tin shop, Đang hoạt động, Bản nháp). Chỉ có ba việc là thao tác GHI lên Shopee: nút xanh
**"Hiển thị tất cả bản nháp"** (đăng), nút đỏ **"Xoá tất cả bản nháp"** (xoá) và khối đỏ **"Xoá SP theo yêu cầu app"** (xoá SP ĐANG BÁN, chỉ theo yêu cầu app tạo trên Hub) — ba mục bên dưới. Extension không bao giờ gửi cookie hay phiên đăng nhập Shopee lên Hub.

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
   shop nào thì gắn shop đó ở màn **Xuất Excel** (ô "Chọn trong các shop đã đồng bộ"; app tự gắn nếu tên shop trùng tài khoản /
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

Đang đồng bộ thì không xoá / hiển thị được và ngược lại (một cờ bận trong tab, cộng **khoá chung giữa các tab**: background giữ một khoá toàn cục, tab đang
chạy gửi heartbeat mỗi 10 giây; tab thứ hai bấm Đồng bộ / Xoá / Hiển thị sẽ thấy "đang chạy ở tab khác (…)" kèm đúng tên việc (đồng bộ / xoá bản nháp /
hiển thị bản nháp). Khoá tự hết hạn sau 120 giây không có heartbeat, và nhả ngay
khi tab đóng — không kẹt vĩnh viễn. Khoá lưu trong `chrome.storage.session`).

Request xoá (user gửi 2026-11-20): `POST /api/tool/mass_product/delete_product/?SPC_CDS=…&SPC_CDS_VER=2`, body `{"unpublished_ids":[…]}`, gọi từ content
script cùng origin (`credentials: include`; chỉ URL này mới được POST). Header `sc-fe-session` / `sc-fe-ver` chỉ gửi theo nếu lấy được (tên nơi lưu là
đoán). Log `[seller-sync] delete_product lô 1 response …` trong console của trang cho biết dạng response thật.

## Hiển thị tất cả bản nháp

Nút xanh **Hiển thị tất cả bản nháp** (popup: khối "Hiển thị bản nháp" ngay trên "Vùng nguy hiểm"; nút nổi: trên nút xoá). **Đăng thật lên Shopee** các bản
nháp đủ điều kiện của shop đang mở — như bấm link "Hiển thị" từng SP trong tab Bản nháp của Seller Centre. Không mất dữ liệu nên **không bắt gõ số**,
nhưng vẫn phải bấm **Xác nhận** sau khi xem tóm tắt.

1. Bấm **Hiển thị tất cả bản nháp**. Extension gọi `shop_info` rồi đọc **hết mọi trang** bản nháp (cùng hàm đọc và cùng các chốt "đọc đủ" như xoá /
   đồng bộ, tự thử lại cả lượt một lần khi đọc thiếu) **và hết mọi trang SP đang hoạt động**, y như xoá: bản nháp có id **trùng một SP đang bán** bị **loại khỏi
   kế hoạch** và báo riêng. Đọc thiếu / lỗi thì không đăng được gì.
2. Chia bản nháp thành hai nhóm theo `validation_flag` của từng SP:
   - **đăng được**: `validation_flag & 16` khác 0 (bit 16 bật);
   - **chưa đủ điều kiện**: bit 16 tắt (hoặc dòng không có `validation_flag` — không đoán, bỏ qua và đếm riêng).

   Lý do là cùng điều kiện với giao diện Seller Centre: bản nháp bit 16 tắt thì link "Hiển thị" bị **mờ** và Shopee từ chối nếu cố đăng (đã kiểm trên
   11+ SP thật 2026-11-26; thường do thiếu nhóm màu chuẩn `101054` hoặc thiếu thuộc tính bắt buộc của danh mục — cần mở SP đó trên Seller Centre để
   điền nốt). Cờ "có nguy cơ vi phạm" (`quality_violation_result = 1`) **không chặn** — vẫn đăng được.
3. Hiện tóm tắt: **"Sẽ hiển thị X SP của <shop> (shop_id N); bỏ qua Y SP chưa đủ điều kiện (link Hiển thị mờ)"** + 5 SKU đầu của nhóm bị bỏ qua (SP không
   có SKU thì hiện tên) và "và N SP khác"; nếu có thì thêm dòng **"Bỏ qua N bản nháp trùng id SP đang bán"** (nhóm này không nằm trong nhóm "chưa đủ
   điều kiện"; trùng id thì loại trước, bất kể bit 16). Nút **Chép SKU bỏ qua** chép **đủ** danh sách vào clipboard (cũng có trong console, tiền tố `[seller-sync]`,
   dòng "chưa đủ điều kiện (đủ danh sách)"). Mỗi kế hoạch có một `planId`; popup / nút nổi gửi kèm `planId` khi xác nhận, **không khớp kế hoạch hiện tại
   thì bị từ chối** (kế hoạch cũ không dùng lại được). Kế hoạch giữ **3 phút**; quá hạn thì phải đọc lại. Chỉ có **một kế hoạch một lúc** (đọc kế hoạch
   xoá thì kế hoạch hiển thị bị bỏ và ngược lại). Không có SP nào đăng được thì chỉ báo, không có gì để xác nhận.
4. Bấm **Xác nhận**: ngay trước lô đầu, extension **đọc lại** toàn bộ bản nháp và chỉ gửi id **có trong kế hoạch VÀ vẫn là bản nháp VÀ vẫn có bit 16** (báo
   rõ "kế hoạch X, gửi Y: Z không còn trong bản nháp, V trùng SP đang bán, W không còn đủ điều kiện"); shop đã đổi so với lúc đọc thì huỷ.
5. Gửi theo **lô 20 id**, nghỉ ngẫu nhiên 1–2 giây giữa các lô (cùng cỡ lô / nhịp với xoá). Trước MỖI lô gọi lại `shop_info`: shop đã đổi giữa lượt thì
   **dừng**, không gửi lô sau, **không đồng bộ dữ liệu shop mới lên Hub**. Popup / nút nổi hiện tiến độ **"lô x/y"**. **Không đóng hay F5 tab Seller
   Centre trong lúc đăng.**
6. Đếm theo từng SP trong `data.result[]`: `code === 0` là thành công; `code` khác 0 là lỗi của riêng SP đó — **không dừng lượt**, các lô sau vẫn gửi; lỗi
   được **gộp theo `user_message` / `message`** ("12 SP: This product duplicates another in your shop…"). Khi có `data.result` (mảng không rỗng) thì **luôn dùng
   kết quả từng SP, kể cả khi `code` / `error` cấp ngoài khác 0** — Shopee trả `code 1000100006 "all failed"` (hoặc thất bại một phần) kèm result theo SP, đó là
   lỗi theo SP chứ không phải lỗi lô. Chỉ lỗi **cả lô** mới dừng: **HTTP 429** ("Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút rồi chạy lại phần còn
   lại"; cũng áp khi đọc danh sách / kiểm shop bị 429), **HTTP 403** ("Shopee chặn lệnh (403) — thử F5 tab Seller Centre rồi chạy lại"), HTTP khác 200,
   response không phải JSON object, `code` hoặc `error` cấp ngoài khác 0 **mà `data.result` không có kết quả cho id nào của lô** (thiếu / rỗng / phần tử
   không có `unpublished_id` hoặc chỉ có id ngoài lô — giữ nguyên câu của Shopee, vd "system error: please retry later"), **response sai dạng (thiếu
   `data.result`)**, lỗi mạng / trang không trả lời — dừng ngay, không gửi các lô sau. Khớp một phần thì là lỗi theo SP; id thiếu kết quả được báo kèm câu
   code ngoài.
   **Dừng sớm:** 2 lô **liên tiếp** đều không SP nào lên và cùng `code` / `error` ngoài khác 0 (vd "all failed" vì cả đống bản nháp trùng nhau) thì dừng, báo
   "Dừng sớm: N lô liền đều lỗi (…) — kiểm lại các SP rồi chạy lại" — không bắn hết 100 POST cho 2.000 bản nháp trùng. Lô có SP lên, hoặc khác code ngoài,
   hoặc code ngoài = 0 (lỗi theo SP thuần), thì chạy tiếp. Id có trong lô mà response không nhắc tới tính là lỗi "response không có kết quả cho SP này" — **trừ khi lần đọc
   lại cho thấy id đó đã rời bản nháp** (khi đó coi là đã lên, không báo lỗi). Lỗi `code != 0` do Shopee báo thì luôn giữ nguyên trong câu báo, kể cả khi SP
   vẫn rời bản nháp.
7. Đã gửi POST nào (kể cả lô lỗi) thì **luôn** đọc lại **hết các trang** bản nháp để xác nhận: những id đã gửi mà **vẫn còn trong bản nháp = chưa lên**
   (không tính là đã hiển thị, kể cả khi response báo `code 0`). Báo **"✓ Đã hiển thị A/B SP; còn C bản nháp (N lỗi: …)"** (✗ thay ✓ khi A < B hoặc có
   SP lỗi) hoặc "Đã dừng: đã hiển thị A/B SP, còn C bản nháp (gửi x/y lô)". Rồi tự **đồng bộ lên Hub** như bấm "Đồng bộ SP" (trừ khi shop đã đổi) để
   app thấy ngay.

**Nút "Dừng hiển thị"** (hiện cạnh tiến độ, ở cả popup và nút nổi; **Huỷ** ngay sau Xác nhận cũng chuyển thành Dừng): lô đang gửi dở vẫn chạy xong (không
cắt ngang được một request đã đi), từ lô sau không gửi gì; đang nghỉ giữa hai lô thì dừng ngay. Vẫn đọc lại để xác nhận và đồng bộ lên Hub. Trạng thái
(tiến độ, nút Dừng) nằm trong tab Seller Centre — đóng popup rồi mở lại vẫn thấy.

**Nếu tab bị đóng / F5 giữa chừng:** lượt đăng dừng ở lô đang làm. Lần bấm **Hiển thị tất cả bản nháp** sau sẽ đọc lại danh sách thật và chỉ đăng **phần
còn lại** (không có "nhớ" lượt trước). Bấm **Đồng bộ SP** để Hub / app cập nhật.

**Khoá:** đang đồng bộ / đang xoá / đang hiển thị thì không chạy việc khác — một cờ bận trong tab, cộng khoá chung giữa các tab (cùng cơ chế với xoá, `kind`
= `publish`). Tab khác bấm sẽ thấy "đang chạy ở tab khác (hiển thị bản nháp, N giây trước)".

Request đăng (user bắt được 2026-11-26): `POST /api/tool/mass_product/publish_product/?SPC_CDS=…&SPC_CDS_VER=2`, body
`{"unpublished_ids":[1119253003,1119253002],"unlisted":false}`; response `{"code":0,"message":"success","user_message":"success","data":{"result":
[{"unpublished_id":1119253003,"product_id":46522326147,"code":0,"message":"success","user_message":"success","transify_key":""}, …]}}`. Khi cả lô bị từ chối
Shopee trả `{"code":1000100006,"message":"all failed",…,"data":{"result":[{"unpublished_id":…,"code":1000100256,"message":"This product duplicates another in
your shop. Please modify it or remove the duplicate."}]}}` (SP trùng SP khác trong shop — sửa hoặc xoá bản trùng trên Seller Centre). Log `[seller-sync]
publish_product lô 1 response …` trong console của trang cho biết dạng response thật.

**Vì sao đăng phải gửi từ chính trang (cầu nối main world):** Shopee đòi header chống bot **`Af-Ac-Enc-Sz-Token`** cho từng request ghi; SDK trong trang tự gắn nó
vào `window.fetch` của TRANG. Content script chạy ở isolated world có `window.fetch` riêng, không có token → POST từ content script bị **HTTP 403** (và các
request đọc sau đó dễ bị **429**). Vì vậy extension có thêm `page-bridge.js`, khai trong `manifest.json` là content script **`world: "MAIN"`**,
`run_at: document_start`, chỉ trên `https://banhang.shopee.vn/*` (cách này không bị CSP của trang chặn như thẻ `<script src>` tiêm vào, và không cần
`web_accessible_resources` / quyền `scripting` / sửa background nên không thêm quyền hay host nào). Luồng: content script (`makeBridgePostJson` trong
`sync-core.js`) kiểm URL rồi `window.postMessage({tag, kind:"req", id, url, body})`; `page-bridge.js` chỉ nhận tin **từ chính cửa sổ (`event.source ===
window`, cùng origin)** có đúng `tag`, kiểm lại URL lần nữa (**đúng origin + pathname `/api/tool/mass_product/publish_product/`**, URL khác bị từ chối), gọi
`window.fetch` của trang (`credentials: include`, `Content-Type: application/json;charset=UTF-8`, tự huỷ sau 60 giây) rồi trả `{tag, kind:"res", id, status,
text}` (hoặc `error`); content chỉ nhận trả lời **đúng id** của yêu cầu, từ chính cửa sổ, cùng origin, và ném lỗi nếu quá 65 giây không có trả lời ("trang
không trả lời … thử F5 tab Seller Centre"). **Bắt tay trước lô 1:** content gửi `{tag, kind:"ping", id}`, `page-bridge.js` trả `{kind:"pong", id}`; không có
pong trong 3 giây (script chưa nạp — vd tab chưa F5 sau khi cập nhật extension) thì báo **"Cầu nối trong trang chưa nạp — F5 tab Seller Centre rồi chạy
lại"**, không gửi POST nào, không tính là đã gửi (không đồng bộ lại Hub). Vì content script `world: "MAIN"` cần Chrome 111+, `manifest.json` có
`"minimum_chrome_version": "111"`. Cầu nối không chuyển cookie / token ra ngoài, chỉ trả status + body response. **Xoá bản nháp KHÔNG đổi: vẫn gửi
thẳng từ content script** (`makePostJson`, chỉ URL `delete_product`; chưa kiểm xem API xoá có cùng đòi token chống bot hay không); `makePostJson` chặn URL
đăng và cầu nối chặn URL xoá.

**Sau khi cập nhật extension** (chép đè thư mục): vào `chrome://extensions` (Brave: `brave://extensions`) bấm nút tải lại **↻** của Shopee Seller Sync, rồi
**F5 các tab Seller Centre đang mở** — không thì popup có nút mới nhưng tab vẫn chạy content script cũ (báo "Không gọi được trang" hoặc không có phản hồi).

## Xoá SP đang bán theo yêu cầu app (GĐ15 đợt 2)

**Đây là thao tác GHI nguy hiểm nhất: SP đang bán bị xoá khỏi Shopee, KHÔNG hoàn tác được.** Extension không tự quyết xoá gì: danh sách SP do **app tạo trên
Hub** (màn "Đồng bộ Shopee" → lọc "Không bán được trong…" → tick SP → "Yêu cầu xoá X SP khỏi Shopee"; Hub tự loại SP vừa có đơn). Extension chỉ lấy yêu cầu
của ĐÚNG shop đang mở, cho user xem + gõ số xác nhận, xoá, rồi báo kết quả thật lên Hub (Hub gỡ hẳn các SP đã xoá khỏi danh sách shop → SKU đó xuất Excel đăng lại được).

**Cách dùng:** mở Seller Centre của đúng shop (tab `banhang.shopee.vn`). Nếu Hub có yêu cầu `pending` của shop này, nút nổi góc dưới trái và popup (khối
**"Xoá SP theo yêu cầu app"**, trong "Vùng nguy hiểm") hiện **"App yêu cầu xoá N SP của <shop> (shop_id …)" + nút "Xem & xoá"**. Bấm → extension đọc **hết** danh
sách Đang hoạt động (mọi trang) và hiện: "App yêu cầu xoá N SP của <shop> (shop_id); sẽ xoá X SP đang bán; Y không còn đang bán (bỏ qua); Z bị Hub loại (đã có đơn
mới…)", kèm 5 SKU đầu sẽ xoá. **Gõ đúng X** rồi bấm **Xoá SP**. Kế hoạch giữ 3 phút, mỗi lúc chỉ một kế hoạch (dùng chung cơ chế với xoá / hiển thị bản nháp).

**Các chốt an toàn (mỗi chốt có test trong `tests/delete-live*.test.mjs`):**

1. **Id chỉ lấy từ `Items` của yêu cầu Hub** (`GET /api/seller-shops/{shopId}/delete-requests/pending`). Danh sách live chỉ dùng để *loại bớt*, không bao giờ để *thêm*:
   không có đường nào gửi id nằm ngoài `Items` của Hub, kể cả khi SP đó đang live. `assertDeleteLiveBody` kiểm lần cuối ngay trước mỗi POST.
2. **Shop của yêu cầu khác shop của tab → từ chối** (báo cả hai shop_id), không đọc live, không xoá gì. Hub tự trả `409 orders-shop-not-linked` nếu shop chưa ghép shop check đơn → báo nguyên văn.
3. **Ngay trước lô 1** (sau khi user gõ số): đọc lại hết live **và hỏi lại Hub**. `requestId` đổi hoặc yêu cầu không còn → huỷ ("yêu cầu đã bị huỷ / thay trên app"), không gửi gì,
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
body `{"product_id_list":[46522336894,46522336879]}`, **không có `Af-Ac-Enc-Sz-Token` trong request mẫu**. Extension gửi nó **qua cầu nối main world** (`page-bridge.js`, giống `publish_product`:
đi bằng `window.fetch` của chính trang, giống hệt trình duyệt thật). Lệnh xoá còn gửi thêm **đúng 4 header** như request thật: `Content-Type`, `caller-source: local_pc`, `locale: vi` (hai cái này do cầu nối tự đặt, cố định) và
`sc-fe-session` / `sc-fe-ver` nếu content đọc được (cùng `pageHeaders` với xoá bản nháp); header nào khác content gửi sang đều bị bỏ. `makeBridgePostJson({ …, path: API.deleteLive })` chỉ nhận đúng path này; hàm mặc định chỉ nhận API hiển thị; `makePostJson`
(xoá bản nháp) chặn cả hai. `page-bridge.js` có allow-list **đúng hai path** (hiển thị bản nháp, xoá SP đang bán — **không** có xoá bản nháp) và với path xoá còn kiểm body: chỉ khoá `product_id_list`,
mảng 1–100 số nguyên dương. **Chưa có response mẫu**: log `[seller-sync] delete_product (live) lô 1 response …` trong console của trang ghi lại dạng thật (kể cả nếu có kết quả theo từng SP) — chưa dựa vào nó.

**Hai chế độ yêu cầu (đợt 2b, trường `mode` của `pending` / `current`):** `unsold` = "Xoá SP không bán được theo yêu cầu app" (Hub đã lọc theo số bán, như trên); `manual` = **"Xoá THỦ CÔNG theo yêu cầu app (không kiểm số bán)"**:
Hub KHÔNG kiểm số liệu bán nên SP đang bán chạy cũng có thể nằm trong `Items`; hộp xác nhận (popup + nút nổi) ghi rõ chế độ và nhắc điều này. Thiếu `mode` = `unsold` (Hub cũ); **giá trị lạ → từ chối cả yêu cầu, không xoá gì**.
Mọi chốt còn lại giữ nguyên cho cả hai chế độ (gõ số, Items ∩ live, hỏi Hub trước MỖI lô, đọc lại, `verified`). Thêm một chốt: `mode` của kế hoạch phải trùng `mode` Hub trả lúc hỏi lại trước lô 1 **và** ở `current` trước mỗi lô — khác (kể cả `current` không còn trường `mode`)
là yêu cầu đã bị thay → dừng như Hub huỷ.

**Hub chặn (409):** `pending` có thể trả `409 sales-data-warning` (dữ liệu bán hàng đang có cảnh báo — extension hiện **nguyên văn các `text` cảnh báo**, không xoá) hoặc `409 orders-shop-changed` (ghép shop check đơn đã bị đổi từ lúc tạo yêu cầu).

**Nếu tab bị đóng / F5 giữa chừng:** lượt xoá dừng ở lô đang làm, **chưa báo Hub** (tab đã mất). Mở lại Seller Centre: Hub vẫn thấy yêu cầu `pending` với đủ SP → bấm Xem & xoá lại, extension đọc
live thật và chỉ gửi phần còn live (SP đã xoá rồi không còn trong live nên không bị gửi lại); Hub sẽ nhận kết quả của lần đó. Bấm **Đồng bộ SP** để Hub cập nhật trạng thái SP đã mất.

## Bố trí giao diện và tải lại trang (đợt 2c)

**Bố trí** — popup và nút nổi dùng CÙNG thứ tự và cùng tên khối (màu giữ nghĩa: cam = đọc, xanh = đăng, đỏ = xoá thật):
1. **Đồng bộ SP** (cam). Popup có thêm "Cài đặt Hub" dạng link nhỏ ngay dưới nút.
2. **Ô kết quả chung** — MỘT ô cố định ngay dưới "Đồng bộ SP" (popup: `#result`; nút nổi: dòng chữ dưới nút Đồng bộ). Mọi thao tác ghi kết quả / tiến độ vào ô này, không còn chữ kết quả riêng dưới từng nút. Chọn vị trí này vì chỉ có một chỗ để nhìn, không nhảy giữa các khối
   khi panel mở / đóng, và popup (ngắn) vẫn thấy ngay. Popup có thêm dòng "Lần gần nhất" (đồng bộ lần trước) dưới ô này.
3. **Yêu cầu từ app** (viền đỏ) — "App yêu cầu xoá N SP … — thủ công / không bán được" + "Xem & xoá", "Xác nhận lại lần xoá trước", cảnh báo kết quả chưa báo được Hub, panel gõ số, nút Dừng. **Ẩn cả khối khi không có việc** (popup hiện thêm khi Hub báo lỗi cần đọc, vd cảnh báo dữ liệu).
4. **Bản nháp** (xanh) — "Hiển thị tất cả bản nháp" + panel + Dừng.
5. **Vùng nguy hiểm** (dưới cùng, viền đỏ) — "Xoá tất cả bản nháp" + panel + Dừng.

**Tải lại trang sau thao tác THÀNH CÔNG.** Sau thao tác do user bấm (popup hoặc nút nổi) mà kết quả trọn vẹn, extension tải lại tab Seller Centre để trang thấy dữ liệu mới. Quyết định là hàm thuần `shouldReloadAfter(op, r, ctx)` trong `sync-core.js`:

| Thao tác | Tải lại khi |
|---|---|
| Đồng bộ SP | đồng bộ ok |
| Hiển thị tất cả bản nháp | lượt chạy hết (không dừng, không lô lỗi, không đổi shop), đọc lại được, đồng bộ sau đó ok, **và không có SP nào bị Shopee từ chối riêng** (có thì KHÔNG tải lại, để user đọc danh sách lỗi trong ô kết quả + console); còn id ở bản nháp thì cũng không |
| Xoá tất cả bản nháp | xoá hết + đọc lại xác nhận + đồng bộ ok |
| Xoá SP theo yêu cầu app | `verified:true`, không dừng, không id chưa xoá, đã báo Hub ok, đồng bộ ok |
| Xác nhận lại lần xoá trước | `verified:true` **và không còn id chưa xoá** (còn thì không tải lại, như xoá SP), báo Hub ok, đồng bộ ok |

**KHÔNG tải lại** khi dừng giữa chừng, lỗi, `verified:false` (chưa xác nhận), Huỷ, chỉ chuẩn bị kế hoạch, chép SKU, gõ sai số, bị từ chối vì bận; hoặc khi tại thời điểm quyết định đang bận / còn phiên ghi chạy / có kế hoạch khác đang chờ xác nhận (sẽ mất kế hoạch).
Vào trang KHÔNG tự chạy thao tác nào (chỉ hỏi Hub có yêu cầu xoá không), nên không có vòng lặp tải lại.
**Hai thao tác trong 1,5 giây:** chỉ giữ MỘT hẹn giờ (thao tác sau huỷ hẹn giờ của thao tác trước); chữ kết quả được NỐI (tối đa 3 kết quả gần nhất, mỗi cái một đoạn, vẫn hạn 2 phút) chứ không đè. Hẹn giờ kích lúc đang bận / có kế hoạch chờ thì bỏ tải lại và chỉ xoá chữ do chuỗi hẹn giờ đó lưu.
**Sau khi đã gọi lệnh tải lại**, mọi thao tác (chạy / chuẩn bị / xác nhận / xác nhận lại — từ popup lẫn nút nổi) bị từ chối ngay với "Trang đang tải lại — chờ vài giây rồi thao tác lại", không lấy khoá chung (cờ chỉ đặt khi lệnh tải lại gọi được).

Thứ tự: xong việc → **nhả khoá chung giữa các tab** → `sendResponse` cho popup (kèm `reloading:true`) → lưu chữ kết quả vào `sessionStorage` của tab (khoá `shopeeSellerSyncLastResult`, kèm thời điểm và tên thao tác) → chờ ~1,5 giây cho user kịp thấy → `location.reload()`
(kiểm lại lúc đó vẫn không bận / không có kế hoạch chờ, không thì bỏ cả chữ đã lưu). Sau khi tải lại, nếu có chữ đã lưu ≤ 2 phút thì hiện trong ô kết quả của nút nổi kèm "(đã tải lại trang)" rồi xoá; quá hạn hoặc sai dạng thì bỏ (vẫn xoá). Popup đang mở hiện chữ kết quả + "Đang tải lại trang Seller Centre…"
và **không báo lỗi đỏ** khi mất kết nối tạm với content script lúc trang tải lại.

## Cho người phát triển

- Test: `node --test "extensions/shopee-seller-sync/tests/*.test.mjs"` (chạy từ thư mục `workspace/`).
- `page-bridge.js`: cầu nối main world cho "Hiển thị tất cả bản nháp" và "Xoá SP đang bán theo yêu cầu app" (xem mục trên); test nạp nó vào vm cùng content script qua một bus `postMessage` giả.
- `sync-core.js`: phần thuần (gọi API qua `fetchJson` truyền vào, chuẩn hoá, phân trang, luật "lỗi thì không có ảnh chụp"). Xoá và hiển thị bản nháp dùng
  chung bộ máy `runWriteBatches` (chia lô, kiểm shop trước mỗi lô, nghỉ, Dừng, đọc lại xác nhận), `createWriteSession` và `makePostTo`; mỗi việc chỉ khai
  phần riêng (`deleteSpec` / spec trong `publishDrafts`: body, cách đọc response, đọc lại trước lô đầu, câu báo).
- `hub-client.js`: ngoài gửi ảnh chụp, có `getDeletePending` / `postDeleteResult` / `createResultQueue` / `reportDeleteResult` cho "Xoá SP theo yêu cầu app" (thử lại 3 lần + hàng đợi `pendingDeleteResults`). Gửi ảnh chụp lên `POST /api/seller-shops/{shopId}/sync` theo phần (2.000 SP / phần, cùng `syncId`); phần nào lỗi thì
  dừng, không gửi phần cuối → Hub không chốt, không đánh dấu SP nào "không còn".
- Dạng `products` của tab Đang hoạt động (`live_all`) chưa thấy dữ liệu thật: extension đọc phòng thủ và ghi log (console của trang,
  tiền tố `[seller-sync]`) danh sách khoá của SP để chỉnh sau.
