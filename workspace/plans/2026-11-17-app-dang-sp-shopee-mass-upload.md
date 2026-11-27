# Plan: App "Shopee Upload": đăng SP từ Hub lên Shopee bằng Đăng Hàng Loạt, bỏ BigSeller

- **Ngày:** 2026-11-17
- **Trạng thái:** chờ duyệt
- **Người lập:** phiên chính · **Người thực thi:** `opus-dev` (từng giai đoạn) → `nghiem-thu` → `phan-bien`

## 1. Bối cảnh & mục tiêu

Dữ liệu SP giờ do app Harvest cào và lưu lên Hub (`harvested_products.raw` = JSON `get_pc`, nối dòng nguồn qua
`harvested_product_sources(account_id, sheet, row_no)`). App Update cũ (`Shopee.Update` +
`Shopee.Module.UpdateProduct`) đi hoàn toàn qua UI BigSeller, nên không dùng được nữa.

**Mục tiêu:** một exe mới. Với mỗi **tài khoản seller Shopee**, app mở Brave có extension, đi **proxy cố định của tài
khoản đó**, vào `https://banhang.shopee.vn/`, rồi đăng SP lấy từ Hub bằng công cụ **Đăng Hàng Loạt** của Shopee.
Các bước:

1. Lấy SP từ Hub theo nguồn đã chọn.
2. Tải file mẫu của chính shop đó.
3. Điền SP vào file mẫu.
4. Tải file lên Shopee.
5. Đọc kết quả, đánh dấu SP nào đã đăng, SP nào lỗi kèm lý do.

Đã chốt với user (2026-11-17):
- **Đăng nhập:** chỉ làm **cách 1**, vào thẳng `banhang.shopee.vn`. Cách subdomain (`subaccount.shopee.com`, như app
  check đơn) để sau. App **không tự đăng nhập**: mở profile lên mà chưa đăng nhập thì dừng tài khoản đó, báo user.
  **Cập nhật 2026-11-18:** hai chế độ, cách chạy chung với app check đơn xem "Chốt thiết kế" mục 8. Cách 1 (link trực
  tiếp) là đường chính; cách subaccount (mượn hồ sơ của app check đơn) làm ở GĐ7.
  **Đổi 2026-11-18 (user yêu cầu): app TỰ ĐĂNG NHẬP Shopee seller** bằng user/pass của shop. Nếu Shopee đòi mã xác
  minh thì app tự đăng nhập Hotmail cho user tự lấy mã. Xem GĐ5b. Thay quyết định "không tự đăng nhập" ở trên.
- **Luồng UI:** menu trái "Tất Cả Sản Phẩm" (`a[href="/portal/product/list/live/all"]`) → di chuột vào nút
  "Công cụ xử lý hàng loạt" (`button.batch-action-btn`) → menu `.eds-dropdown-menu` → mục "Đăng Hàng Loạt"
  (`li.mass-update-item` có text đó).
- **Proxy:** **không bao giờ đi IP máy**. Dùng **1 key KiotProxy gói "Đổi IP VIP - VN" cho cả lượt; sang shop mới thì
  đổi IP mới** (chi tiết ở GĐ4 bước 3). Thiết kế vẫn cho từng tài khoản ghi đè bằng key riêng hoặc proxy tĩnh
  `host:port[:user:pass]`.
- **Tồn kho / cân nặng / kích thước:** JSON không có các trường này. Dùng **giá trị mặc định theo từng tài khoản
  seller**.
- **SP vượt giới hạn của file mẫu:** **cắt bớt cho vừa và ghi log**, SP vẫn được đăng.
- **Nguồn SP:** chọn **TK BigSeller × sheet + dải dòng** (giống Harvest/Scrape). Đăng các SP mà Harvest đã lấy ở các
  dòng đó.
- **Chạy tuần tự:** mỗi lúc một shop, khoảng 16 shop. Không chạy song song.
- **Ảnh phải đổi MD5 trước khi đăng**, như bước "Đồng bộ ảnh (MD5)" của BigSeller (user xác nhận 2026-11-17: BigSeller
  đổi MD5 ảnh xong rồi mới lưu SP). Không dùng thẳng URL ảnh gốc của shop khác. Cách làm ở GĐ1b + GĐ2 bước 5.
- **Video:** file mẫu basic không có cột video, nên bổ sung sau khi đăng (GĐ6).
- **Không cần nhanh, chạy rải vài ngày cũng được.** Ưu tiên an toàn tài khoản hơn tốc độ (xem GĐ5 bước 5, "Nhịp chạy").

## 2. Kết quả khảo sát

### File mẫu `Shopee_mass_upload_<ngày>_basic_template.xlsx` (bản user tải 2026-11-17)

- 7 sheet: `Hướng dẫn`, **`Bản đăng tải`** (sheet cần điền), `Đăng tải bản mẫu` (ví dụ), `Phạm vi ngày chuẩn bị hàng`
  (1.819 ngành hàng kèm khoảng ngày DTS), `Danh sách Bảng quy đổi kích cỡ` (rỗng), và 2 sheet ẩn `HiddenShopBrand`,
  `HiddenTax`.
- **`Bản đăng tải`:**
  - Dòng 1 là mã cột máy đọc (`ps_category|0|0`, …). Dòng 2 là `basic | <hash 32 hex> | 0 | 214522044`. **D2 trông như
    shop_id**, B2 có thể là checksum. Dòng 3 là tên cột, dòng 4 là Bắt buộc/Tùy chọn, dòng 5–6 là ghi chú.
    **Dữ liệu bắt đầu từ dòng 7**; validation áp tới dòng 1007.
  - Sheet có `sheetProtection`.
- **File mẫu gắn với từng shop:** các cột vận chuyển `channel_id.5000 / 5001 / 5004 / 5012 / 50039 / 50052 / 50053`
  là các kênh shop đó đang bật. Shop khác sẽ có bộ cột khác, và dòng 2 có shop_id. ⇒ **Mỗi lượt phải tải file mẫu của
  đúng shop đang đăng, rồi điền vào chính file đó.** Không tự dựng file từ đầu.
- **File do thư viện Go sinh ra, XML không chuẩn** (`activePane="bottom_left"`), nên openpyxl không mở được. ClosedXML
  rất có thể cũng lỗi, hoặc mở được nhưng khi lưu lại làm rơi validation/protection. ⇒ **Ghi bằng cách sửa thẳng
  part XML** `xl/worksheets/sheet2.xml` trong zip: chỉ thay các `<row>` từ dòng 7 trở đi, dùng inline string, các part
  khác giữ nguyên từng byte. Tìm sheet theo tên `Bản đăng tải` qua `workbook.xml` + rels, không cứng `sheet2`.
- Bảng cột (38 cột, A..AL):

  | Cột | Mã | Bắt buộc | Lấy từ |
  |---|---|---|---|
  | A | `ps_category` | Tùy chọn | **Ngành lá = phần tử cuối của `item.categories[].catid`**. Không dùng `item.cat_id`: soi 7 fixture thì đó là ngành **cấp 1** (vd 100637). Mã ngành trong JSON khớp mã ở sheet `Phạm vi ngày…` (vd 100483). |
  | B | `ps_product_name` | Bắt buộc | `item.title`, 10–120 ký tự |
  | C | `ps_product_description` | Bắt buộc | Chữ trong `product_description.paragraph_list` (`type` 0), bỏ ảnh; 100–3000 ký tự |
  | D | `ps_sku_parent_short` | Tùy chọn | **`item_id` gốc**: để tìm lại SP mới trên shop (lọc theo SKU) cho GĐ6 và đối soát |
  | E | `et_title_variation_integration_no` | ĐK (có biến thể) | Mã gom các dòng thành 1 SP; duy nhất trong file. Dùng `item_id` gốc. |
  | F, G | tên nhóm 1 / lựa chọn | ĐK | `tier_variations[0].name / options[i]`; tên nhóm ≤14, lựa chọn ≤20 ký tự |
  | H | `et_title_image_per_variation` | ĐK | `tier_variations[0].images[i]` → URL; chỉ nhóm 1, phải đủ cho mọi lựa chọn hoặc bỏ hết |
  | I, J | tên nhóm 2 / lựa chọn | ĐK | `tier_variations[1]` |
  | K | `ps_price` | Bắt buộc | giá model: `price_before_discount` nếu > 0, không thì `price`; chia 100000; 1.000–120.000.000; **đắt nhất / rẻ nhất ≤ 5** |
  | L | `ps_stock` | ĐK | mặc định của tài khoản seller (0–999.999) |
  | M | `ps_sku_short` | Tùy chọn | trống |
  | N / O | size chart template / ảnh | ĐK | O = URL từ `item.size_chart` nếu khác rỗng |
  | P | GTIN | Tùy chọn | trống |
  | Q | ảnh bìa | Tùy chọn* | `product_images.images[0]` (*cần có trước khi SP được hiển thị) |
  | R..Y | ảnh 1–8 | Tùy chọn | `images[1..8]` (tối đa 9 ảnh tính cả bìa) |
  | Z | `ps_weight` | Bắt buộc | mặc định của tài khoản seller (**đơn vị chưa chắc**, GĐ0 phải xác nhận) |
  | AA–AC | dài / rộng / cao | ĐK | mặc định của tài khoản seller |
  | AD..AJ | `channel_id.*` | ĐK | "Bật"/"Tắt" theo cấu hình kênh của tài khoản seller. Cột có ghi chú "The system automatically sets…" thì để trống. Đọc danh sách kênh từ dòng 1 của file mẫu vừa tải. |
  | AK | DTS đặt trước | Tùy chọn | trống (hàng có sẵn) |
  | AL | `et_title_reason` | (Shopee ghi) | lý do thất bại trong file kết quả |

- **Mỗi dòng là một model.** SP có biến thể trải ra nhiều dòng cùng E. SP không biến thể có dạng
  `tier_variations = [{"name":"","options":[""]}]` + 1 model: ghi 1 dòng, để trống E..J.
- Hướng dẫn trong file ghi giới hạn: **1 nhóm ≤ 20 lựa chọn, 2 nhóm ≤ 50 tổ hợp**. Fixture thật có SP 70 lựa chọn.

### Hiện trạng code

- Hub **chưa có API đọc** SP đã harvest. Chỉ có `POST /api/harvested-products/batch` và
  `GET /api/harvested-products/stats` (`suite/server/Shopee.Hub.Web/Api/ProductApiEndpoints.cs:236,250`;
  `ProductDb.Harvest.cs`).
- `ShopeePdpParser` (`workspace/src/Shopee.Core/Harvest/ShopeePdpParser.cs`) chỉ rút tóm tắt và model. Nó **không**
  đọc tên/lựa chọn nhóm phân loại, ảnh lựa chọn hay mô tả. ⇒ Cần thêm bộ đọc riêng cho bước đăng (đọc từ `raw`),
  **không sửa** parser của Harvest.
- Các phần dùng lại được:
  - Khung mở Brave, CDP, dọn dẹp: `BigSellerBraveRunner`, `BraveArgs`, `BraveJobObject`, `BraveFleet`.
  - Proxy: `KiotProxyClient` / `ProxyPool`.
  - Mẫu cầu nối extension ↔ C# **không dùng CDP** của app check đơn: `suite/orders/.../OrdersBridgeLauncher.cs`,
    `BraveLaunchArgs.cs`, kênh WebSocket, extension `suite/extensions/shopee-orders` (`trustedClick` qua
    `chrome.debugger`).
  - Dò trạng thái đăng nhập: `ShopeeSessionState` / `ShopeeLoginCookies` (`SPC_EC` / `SPC_ST` / `SPC_U`).
- Hiện **không có mô hình "tài khoản seller Shopee"** trong workspace. `BigSellerShop` không có thông tin đăng nhập
  Shopee. ⇒ Phải tạo kho tài khoản seller mới.

## 3. Phạm vi

- **Làm:**
  - kho tài khoản seller (profile Brave, proxy cố định, giá trị mặc định, nguồn SP);
  - API đọc Hub;
  - bộ ánh xạ JSON → dòng file mẫu, kèm luật cắt cho vừa giới hạn;
  - bộ ghi xlsx giữ nguyên file mẫu;
  - extension `shopee-seller-upload`;
  - exe `Shopee.Upload` + UI tối thiểu;
  - sổ đăng (SP nào đã lên shop nào, lỗi gì);
  - test.
- **Không làm:**
  - đăng nhập tự động / cách subdomain;
  - ~~thuộc tính~~: **đã đưa vào phạm vi** sau GĐ0 (bản mẫu nâng cao, xem "Chốt thiết kế sau GĐ0"); thương hiệu
    để trống (Shopee tự điền No brand);
  - video;
  - ảnh trong mô tả;
  - sửa SP đã đăng;
  - xoá hay sửa app Update cũ.

## 4. Các bước thực hiện

### Chốt thiết kế sau GĐ0 (2026-11-17). Chỗ nào mô tả bên dưới khác thì theo mục này

Kết quả GĐ0 xem ở mục "Kết quả GĐ0".

1. **Dùng bản mẫu nâng cao**, không dùng basic.
   - Gom SP theo **ngành cấp 1** (`categories[0].catid`). Mỗi nhóm × mỗi shop tải một bản mẫu nâng cao (tab "Tải về
     Bản Mẫu" → "Bản mẫu nâng cao" → chọn ngành cấp 1 → "Tải về"), rồi điền vào đúng file đó.
   - Writer ghi theo mã cột ở dòng 1, sửa thẳng XML (đã chứng minh Shopee nhận).
   - Writer phải đọc sheet 5 MB bằng cách đọc luồng (stream), không dùng regex trên cả chuỗi.
2. **Cột ghi**:
   - A = ngành lá; B, C; **D = item_id gốc**; E..J phân loại; K giá; L tồn kho **mỗi phân loại**; **O = URL ảnh bảng
     size dùng chung** (đã đổi MD5).
   - Q..Y ảnh (đã đổi MD5); Z cân nặng **gram**; AA..AC cm; kênh vận chuyển để trống (theo cài đặt shop).
   - **AL thương hiệu để trống** (Shopee tự điền No brand).
   - **Cột thuộc tính `ps_product_global_attribute.<id>`**: điền mọi thuộc tính `MANDATORY` của ngành lá (đọc
     `HiddenCatProps`) và các `OPTIONAL` có ánh xạ. Giá trị dịch qua **từ điển (attr_id, tên EN) → tên VN**; kiểu danh
     sách thì kiểm với `HiddenAttr`.
3. **Kết quả đã chứng minh:** SP đăng bằng bản mẫu nâng cao, có thuộc tính bắt buộc, vào Bản nháp với **link
   "Hiển thị" bấm được ngay ở danh sách**. Ví dụ: vòng tay DW SKU `26393229156`; 2 bản Ahellogirl SKU `41355991937`,
   có cả nhãn "Có nguy cơ vi phạm" mà vẫn bấm được. SP đăng bằng basic (không thuộc tính) thì link mờ.
   ⇒ **GĐ3b = ở tab Chưa được đăng → Bản nháp, lọc theo SKU, bấm link "Hiển thị" ở từng dòng.**
   - Link mờ → `needs_fix` + đọc tooltip lý do (vd *"Hãy điền đầy đủ các thuộc tính bắt buộc…"*).
   - Không mở trang sửa, trừ GĐ6 (video).
   - Còn phải khảo sát khi làm GĐ3: tick nhiều dòng có ra nút "Hiển thị" hàng loạt không.
4. **Bảng size** bắt buộc ở một số ngành (áo nữ 100242: *"Không thể để trống Bảng quy đổi kích cỡ"*). Cách sửa tay đã
   chứng minh: chọn "Hình ảnh" rồi tải 1 ảnh lên. App ghi URL ảnh dùng chung vào cột O cho mọi SP.
   - **Chưa chứng minh** cột O làm sáng "Hiển thị" ở ngành bắt buộc bảng size. Kiểm ở lần chạy thật đầu tiên với 1 SP
     ngành áo.
5. **Chống trùng:** tải cùng file 2 lần tạo trùng SP (đã xảy ra). Sổ đăng ghi file trước khi tải; mất kết nối thì đối
   chiếu bảng "Đã lưu" theo tên file.
   - **Shopee không tự chặn SP trùng SKU**: file GĐ2a tạo thêm một bản Ahellogirl thứ 3, cùng SKU `41355991937` với
     các bản thử trước.
   - ⇒ Chống trùng gồm 3 lớp. **Không** tra từng SKU trên giao diện (shop ~5.000 SP thì quá chậm).
     1. **Sổ đăng là nguồn chính.** SP đã `uploading`/`uploaded`/`published` thì không đưa vào file nữa. Trường hợp
        bình thường không cần hỏi Shopee.
     2. **Đối chiếu cả shop mỗi ngày một lần.** Lấy danh sách SKU của shop bằng **một lần tải file** từ "Cập Nhật Hàng
       Loạt" (file xuất SP của shop), hoặc bắt JSON API danh sách SP khi lật trang. Gộp vào sổ những SP sổ chưa biết
       (sổ mất, máy khác, người đăng tay). Cần khảo sát: file "Cập Nhật Hàng Loạt" có cột SKU sản phẩm không, có gồm
       Bản nháp / Đã ẩn không.
     3. **Tra từng SKU chỉ cho ca nghi ngờ:** SP đang `uploading` mà mất kết nối / app tắt. Số lượng nhỏ.
   - **Khảo sát file "Cập Nhật Hàng Loạt" (2026-11-18)**: `mass_update_basic_info_<shop_id>_<giờ>.xlsx`, 1 sheet.
     - Dòng 1 là mã cột: `et_title_product_id | et_title_parent_sku | et_title_product_name |
       et_title_product_description | et_title_reason`. Dòng 2 là `basic_info | <hash> | 0 | <shop_id> |
       {"search_condition":{}}`. Dữ liệu từ dòng 7.
     - **Có Mã SP + SKU sản phẩm** → dùng được cho lớp 2: một file là đủ cả shop.
     - **Chỉ gồm SP đã đăng (Đang hoạt động / Đã ẩn), KHÔNG gồm Bản nháp**: shop thử có 8 bản nháp + 2 SP đã ẩn, file
       chỉ có 2 SP kia.
     - ⇒ Bản nháp do sổ đăng lo (app đăng xong là bấm Hiển thị ngay, nên Bản nháp thường ít). Cần thì quét tab Bản
       nháp bằng lọc SKU.
     - File basic_info **không có cột video**.
   - **File "Cập Nhật Hàng Loạt" loại `media_info`** (`mass_update_media_info_<shop_id>_<giờ>.xlsx`):
     - Cột: Mã SP, SKU, Tên, Ngành, ảnh bìa + ảnh 1–8, Size Chart Template / Image, tên nhóm phân loại 1 + tên phân
       loại (không sửa được), ảnh phân loại, lý do lỗi.
     - **Không có cột video** ⇒ **GĐ6 phải sửa từng SP** trên trang sửa SP (ô "Video sản phẩm"), không làm theo lô
       được.
     - Dùng được làm **đường dự phòng sửa ảnh / bảng size theo lô** cho SP đã đăng: nếu cột O lúc đăng không ăn ở
       ngành bắt buộc bảng size, thì sửa sau qua file này.
     - SP đã đăng có ảnh nằm trên `cf.shopee.vn/file/<id mới>`. Ví dụ: ảnh của Test 11K đổi id từ `vn-11134207-…`
       sang `sg-11134275-…` ⇒ Shopee tự lưu lại ảnh vào kho của họ với id mới.
   - Kết quả GĐ2a (2026-11-18): file do code thật tạo được nhận **2/2**; bản Ahellogirl mới bấm được "Hiển thị".
6. **Kiểm IP hai lớp** (chốt sau nghiệm thu GĐ4, 2026-11-18):
   - **GĐ4**: kiểm phía .NET trước khi mở Brave. IP ra phải ≠ IP máy và ≠ IP shop trước.
   - **GĐ3**: Brave mở `about:blank`. Extension gọi trang trả IP **từ trong trình duyệt**, báo IP về C#. C# so với IP
     .NET vừa kiểm: khớp thì extension mới điều hướng sang `banhang.shopee.vn`; lệch thì đóng Brave, bỏ shop.
   - Region Kiot: mặc định `random` + cảnh báo trong UI để user chọn vùng cố định (chưa biết mã vùng của Kiot).
   - **Yêu cầu cho GĐ3 rút từ phản biện GĐ4** (đo trên Brave 157):
     - Extension tự kiểm WebRTC: tạo `RTCPeerConnection` với một STUN; ra bất kỳ ứng viên ICE nào thì dừng shop.
     - Extension nghiệp vụ **không** xin quyền `proxy` / `privacy`.
     - Proxy tĩnh có mật khẩu: service worker xác thực proxy cần vài giây mới sẵn sàng → bước kiểm IP trong trình
       duyệt phải chờ / thử lại, không fail ngay.
     - Trước khi đóng Brave: đóng bớt về 1 tab. Có từ 2 tab thì Brave không đóng êm, phải kill, có thể mất cookie.
     - Kênh WebSocket localhost: cổng ngẫu nhiên mỗi lượt + token bắt buộc lúc bắt tay (kiểu `#_od_ws=` của app check
       đơn), để JS của trang khó dò ra.
   - **Bài học từ phản biện GĐ5d (2026-11-18):** Brave nhận `--proxy-server` có host không hợp lệ (ký tự vô hình, chữ
     số toàn khổ) thì **lặng lẽ bỏ proxy và đi thẳng bằng IP máy**. Trong khi đó .NET "làm sạch" host qua `IdnHost` nên
     bước kiểm IP phía .NET vẫn báo đạt. Kiểm chuỗi dòng lệnh không bắt được lỗi này. Vì vậy **lớp kiểm IP trong trình
     duyệt (GĐ3) là bắt buộc**, không phải phòng hờ. Trước khi có GĐ3, host / port phải được kiểm chặt ở parser và ở
     `SellerBrowserArgs.Build`.
7. **Còn cần HTML trước GĐ3:**
   - tab "Tải về Bản Mẫu": radio nâng cao, ô tìm ngành, danh sách ngành, nút "Tải về";
   - tab "Đăng lên": input file, bảng "Đã lưu";
   - tab Bản nháp: ô tìm, dòng SP, link "Hiển thị", tooltip.

   GĐ1, GĐ1b, GĐ2 không cần các HTML này.
8. **Chạy chung với app check đơn** (user chốt 2026-11-18). App check đơn (`suite/orders`) đăng nhập qua
   **subaccount** và đi **IP máy** (`BraveLaunchArgs.cs`: "đã bỏ hẳn proxy runtime"). Có hai chế độ đăng SP, chọn theo
   từng tài khoản seller (`Mode`):
   - **`Direct` (đường chính, GĐ4 đã làm):**
     - vào thẳng `banhang.shopee.vn` bằng tài khoản chính, hồ sơ Brave riêng của app đăng SP, **bắt buộc proxy**;
     - không đụng cookie của check đơn (check đơn đi subaccount) ⇒ **check đơn vẫn chạy song song**, không phải dừng;
     - hồ sơ riêng: không nạp extension `shopee-orders`, và đường dẫn hồ sơ không trùng hồ sơ check đơn. Lý do:
       `OrdersBridgeLauncher.Launch` gọi `FreeProfile(alsoMatchBridgeExtension: true)`, giết mọi Brave nạp extension
       đó.
   - **`Subaccount` (làm sau, GĐ7):** mượn hồ sơ Brave của check đơn cho login đó, giống nút "Mở list shop".
     - Không cần lo IP hay cookie: dùng đúng cookie và đúng IP máy như check đơn. Đây là **ngoại lệ có chủ ý** của luật
       "không đi IP máy", chỉ áp cho chế độ này.
     - **Bắt buộc dừng check đơn** của login đó (tức mọi shop dưới subaccount ấy) trong lúc đăng. Lý do: check đơn bắt
       đầu vòng mới sẽ `FreeProfile`, giết Brave đang giữ hồ sơ.
     - Chỉ chạy được trên **đúng máy có hồ sơ** đó.

### GĐ0: Chốt chặn chạy thật trước khi viết app (bắt buộc)

1. Viết script tạm, đặt ngoài repo, nhận đầu vào là file mẫu thật của user + 3 fixture
   (`pdp-khong-bien-the`, `pdp-2tang-8model`, `pdp-1tang-70model-4capdm` sau khi cắt còn 20). Script sửa XML để điền
   các SP vào từ dòng 7, giá trị mặc định đặt tạm.
2. User tải file đó lên Shopee bằng tay, trên đúng shop đã tải mẫu. Cần xác nhận:
   - file được nhận, không bị báo sai mẫu hay checksum dòng 2;
   - ảnh URL `down-vn.img.susercontent.com` được Shopee kéo về;
   - ngành lá đúng;
   - **đơn vị cân nặng**;
   - SP 2 nhóm phân loại gom đúng;
   - tên lựa chọn bị cắt không gây lỗi.
3. User gửi HTML (như đã gửi menu) của:
   - trang Đăng Hàng Loạt: nút tải mẫu basic, ô chọn file, nút tải lên;
   - danh sách bản ghi tải lên và trạng thái;
   - cách tải file kết quả lỗi.

   Thiếu bước này thì GĐ3 không làm được.

Nếu Shopee từ chối file sửa XML thì DỪNG, báo lại để chọn cách khác (ví dụ điền qua Excel COM).

4. **GĐ0b (sau GĐ1b):** tạo thêm 1 file thử, ảnh đã đổi MD5 và lấy URL từ Hub. Mục đích: xác nhận Shopee nhận ảnh từ
   **domain ngoài Shopee** (`api.schedra.net`). Nếu Shopee chỉ nhận ảnh từ domain của Shopee thì DỪNG, chuyển sang
   cách dự phòng: extension tải ảnh đã đổi MD5 lên kho media của chính shop trong Seller Centre qua UI, lấy URL
   `susercontent` mới. Cách này phải khảo sát UI trước.
5. Tải luôn file mẫu "Cập Nhật Hàng Loạt" để xem có cột video không (quyết định cách làm GĐ6).

### GĐ1: Hub: API đọc SP đã harvest (`suite/server/Shopee.Hub.Web`)

1. `GET /api/harvested-products/rows?account=&sheet=&from=&to=` (auth Client) trả về mỗi dòng nguồn:
   - `{rowNo, url (link của dòng nguồn), itemId, shopId, harvestedAt, raw}`;
   - phân trang, tối đa 50 dòng/lần (raw ~60–80 KB/SP);
   - dòng chưa có dữ liệu thì không trả.
2. Route và DTO thêm vào cả `suite/Shopee.Core/Coordination/HubRoutes.cs` lẫn bản chép ở
   `workspace/src/Shopee.Core/Coordination/` (sửa thì sửa cả 2, như GĐ4 Harvest).
3. Test chạy Postgres thật: phân trang, lọc dải dòng, account/sheet không phân biệt hoa thường (nếu ledger đang như
   vậy), không lộ dữ liệu account khác.

**Sửa sau phản biện GĐ1 (2026-11-17):** `row_no` trên Hub là chỉ số dòng nén và bị cũ sau khi chèn/xoá dòng
(sổ `P-20261117-15`). ⇒ **Bước đăng không tin `row_no`.**
- Đọc nguồn hiện tại (workbook hoặc Hub `product_rows`, giống Harvest) cho dải dòng.
- Tách item_id từ link bằng `HarvestItemKey`.
- Tra Hub theo **danh sách item_id**: route mới `POST /api/harvested-products/by-items`, ≤ 50 id/lần, trả
  `{itemId, shopId, harvestedAt, raw}`. Item chưa có dữ liệu thì Hub không trả, client ghi "chưa harvest".
- Route rows giữ lại, ghi rõ đơn vị là "dòng nén", và **không** dùng cho bước đăng.

### GĐ1b: Hub: kho ảnh công khai có hạn

Shopee tải ảnh từ URL **không kèm token**, nên route `/files` hiện có (cần auth) không dùng được.

1. `PUT /api/upload-media` (auth Client): nhận 1 ảnh JPG/PNG ≤ 2 MB, trả URL công khai
   `https://api.schedra.net/m/<token ngẫu nhiên 128 bit>.jpg`.
2. `GET /m/{token}.jpg`: **không auth**, trả đúng `Content-Type`, không liệt kê được thư mục. Token không đoán được.
3. Tự xoá sau N ngày (mặc định 7, đủ dài cho bước đệm MD5 chạy trước nhiều ngày) qua job dọn, giống cơ chế xoá
   video 30 ngày đã có. Response upload trả thêm thời điểm hết hạn để client biết.
4. Có giới hạn dung lượng tổng; vượt thì Hub từ chối upload (507), không xoá bừa. Phía client (GĐ2b) coi 507 là
   **lỗi hệ thống**: cầu dao lùi cả worker, ảnh không bao giờ thành `failed` vì 507.
5. Test: ảnh hết hạn trả 404; token sai trả 404; ảnh quá cỡ hoặc sai định dạng bị từ chối.

**Hợp đồng GĐ1b đã làm (2026-11-17, sau 2 vòng phản biện).** Đường dẫn khác bản nháp ở trên:
- `PUT /api/media` (auth Client) → `{path, url, expiresAt}`.
  - 413 / 415: quá cỡ / sai định dạng.
  - 507 `media-quota-exceeded` / `disk-low`: vượt trần / đĩa thấp.
  - 503 `public-base-url-missing`: Hub chưa cấu hình base URL, hoặc cấu hình sai dạng.
- `GET|HEAD /api/media/{hạn}-{32hex}.jpg|png`: công khai. Hết hạn / sai tên → 404.
- `DELETE /api/media/{name}` (auth Client).
- Cấu hình:
  - `Hub:Media:RetentionDays` (7);
  - `Hub:Media:MaxTotalMb` (mặc định 20480, **lúc deploy đặt ~5000** vì VPS chỉ còn 19 GB trống, đĩa dùng chung với dự án khác);
  - `Hub:Media:MinFreeMb` (5120);
  - **`HUB_PUBLIC_BASE_URL=https://api.schedra.net` bắt buộc** lúc deploy.
- Client `UploadPublicMediaAsync` tự gán **502** khi response hỏng / thiếu URL / URL không công khai.
  - Phân biệt với 502 thật của Cloudflare bằng **`ErrorCode != null`**.
  - 502 có mã = cấu hình hỏng: dừng lượt, không thử lại.
  - 502 không mã = lỗi tạm: lùi rồi thử lại.

### GĐ2: Core: ánh xạ + ghi file mẫu (`workspace/src/Shopee.Core/MassUpload/`)

1. `ShopeeListingReader`: từ `raw` rút đủ cho bước đăng:
   - tên, mô tả chữ, ngành lá;
   - nhóm phân loại (tên, lựa chọn, ảnh), model (`tier_index`, giá);
   - ảnh, size chart.
2. `MassUploadMapper` (hàm thuần) nhận `(listing, SellerDefaults)` và trả `MassUploadProduct { rows[], warnings[] }`
   hoặc `Skip(reason)`. Luật "cắt cho vừa, ghi log" (mỗi lần cắt đều sinh 1 warning):
   - **Tên** > 120 ký tự: cắt ở ranh giới từ. Tên < 10 ký tự: Skip.
   - **Mô tả**:
     - ghép đoạn chữ, giữ xuống dòng;
     - nếu < 100 ký tự: thêm tên SP + các dòng "Thuộc tính: giá trị" từ `item.attributes` cho tới khi đủ;
     - vẫn thiếu thì Skip;
     - nếu > 3000 ký tự: cắt ở ranh giới đoạn.
   - **Nhóm phân loại**:
     - Tên nhóm cắt còn ≤ 14 ký tự, lựa chọn cắt còn ≤ 20 ký tự. Sau khi cắt mà trùng tên thì thêm hậu tố `" 2"`, `" 3"`
       (vẫn giữ ≤ 20).
     - 1 nhóm: giữ 20 lựa chọn đầu.
     - 2 nhóm: bớt lựa chọn ở cuối nhóm 2, rồi đến nhóm 1, cho tới khi tích ≤ 50.
     - Model trỏ tới lựa chọn đã bỏ thì bỏ theo. Tổ hợp thiếu model thì không ghi dòng.
   - **Giá**:
     - bỏ model giá 0 hoặc < 1.000;
     - nếu đắt nhất / rẻ nhất > 5: giữ cụm model quanh giá trung vị sao cho tỉ lệ ≤ 5, bỏ phần còn lại;
     - sau khi bỏ mà một lựa chọn không còn model nào thì bỏ lựa chọn đó;
     - giá làm tròn tới đồng.
   - **Ảnh**: bìa + tối đa 8 ảnh. Ảnh lựa chọn chỉ ghi khi mọi lựa chọn còn lại đều có ảnh.
   - Giới hạn số (20 / 50 / 5 / 14 / 20 / 120 / 3000 / 100) để trong một lớp `MassUploadLimits`, dễ sửa khi Shopee đổi.
3. `MassUploadTemplateWriter`:
   - mở zip file mẫu, tìm sheet theo tên;
   - đọc dòng 1 để biết mã từng cột: **ghi theo mã cột, không theo chữ cái**, vì shop khác có cột kênh khác;
   - xoá các `<row>` ≥ 7, ghi dòng mới bằng inline string;
   - giữ nguyên dòng 1–6, protection, validation, các sheet và part khác;
   - cập nhật `<dimension>`;
   - cột bắt buộc theo dòng 1 mà mapper không biết thì báo lỗi rõ, không ghi bừa.
   - Mỗi file tối đa `N` SP (mặc định 100) và ≤ 1000 dòng.
4. **Bước đệm MD5 ảnh** (user yêu cầu 2026-11-17). Đây là công đoạn riêng, chạy **trước và độc lập** với lượt đăng,
   thay bước MD5 của BigSeller.
   - **Hàng đợi `image_prep`** trong `upload.db`, khoá theo (shop, id ảnh gốc). Trạng thái:
     `pending → hosted → verified`, hoặc `failed` kèm lý do. Có thêm trạng thái nội bộ `deleting`.
     - Bỏ trạng thái `processed`, vì MD5 tính lại được, cùng (shop, ảnh) luôn ra cùng kết quả.
     - `hosted` = đã up lên Hub, đã ghi `hub_path`, nhưng chưa kiểm. App tắt giữa chừng thì lần sau kiểm tiếp ảnh đó,
       hoặc xoá nó trước khi up lại, nên không để lại ảnh mồ côi.
     - Đẩy vào hàng: khi chọn nguồn (TK BigSeller × sheet × dải dòng) cho một shop, mọi ảnh của các SP đó (ảnh SP,
       ảnh phân loại, ảnh bảng size) được đưa vào hàng chờ.
     - Ảnh dùng lại trong cùng SP (ảnh bìa trùng ảnh phân loại) chỉ xử lý một lần.
   - **Worker `ImagePrepWorker`** chạy nền, có thể chạy trước cả ngày (vd ban đêm, ngoài khung giờ đăng). Với mỗi ảnh:
     1. Tải ảnh gốc từ CDN Shopee **bằng IP máy** (user chốt 2026-11-17). Bước này không đăng nhập tài khoản seller nào,
        nên không thuộc luật "tài khoản seller không đi IP máy". Áp luật đó cho mọi request tới `banhang.shopee.vn`.
     2. **Đổi MD5 ở mức byte, không mã hoá lại ảnh** (chốt khi giao GĐ2b, 2026-11-17).
        - JPEG: chèn một đoạn COM (`FF FE`) **sau dãy segment APPn đầu file** (JFIF / Exif; không có APPn thì ngay
          sau SOI), chứa chuỗi ngẫu nhiên sinh theo (shop, ảnh).
        - PNG: chèn chunk `tEXt` (có CRC) ngay sau IHDR.
        - Định dạng khác, hoặc ảnh gốc > 2 MB → `failed` kèm lý do.
        - Ảnh giữ nguyên chất lượng, không cần thư viện ảnh. Cùng một ảnh ở 2 shop vẫn ra 2 MD5 khác nhau.
        - Đây đúng là việc "đổi MD5" như bước của BigSeller. Đổi điểm ảnh (nhiễu) cũng không qua mặt được so khớp kiểu
          perceptual hash, nên không làm.
     3. Ghi MD5 mới vào sổ.
     4. Đẩy lên Hub (GĐ1b), lấy URL công khai.
     5. **Kiểm**: `GET` URL công khai **không kèm token**, phải ra 200, đúng `Content-Type`, và MD5 tải về khớp MD5 đã
        ghi. Đạt thì `verified`.
   - Ảnh gốc hỏng hoặc 404 → `failed`. Khi map, ảnh `failed` bị bỏ và ghi warning; SP không còn ảnh nào thì Skip.
   - **Lượt đăng chỉ lấy những SP mà mọi ảnh đã `verified`.** SP chưa sẵn sàng thì để lượt sau, không chờ.
   - **Hạn của ảnh**: TTL trên Hub (GĐ1b, mặc định 7 ngày) phải dài hơn khoảng thời gian từ lúc chuẩn bị tới lúc Shopee
     tải. Lúc dựng file, ảnh nào còn dưới 1 ngày là hết hạn thì đưa về `pending` để làm lại. Lúc đó SP đó lùi sang lượt
     sau.
   - UI có số liệu: ảnh chờ / đã sẵn sàng / lỗi theo từng shop.
   - **Xoá ảnh trên Hub** (sau phản biện GĐ1 vòng 2): một URL có thể được nhiều SP của shop dùng chung (ảnh bảng size
     dùng chung, ảnh trùng giữa các SP). ⇒ **Đếm tham chiếu.**
     - Chỉ gọi `DELETE` khi mọi SP dùng URL đó đã ở trạng thái Shopee đã kéo ảnh (file "Thành công" + SP có trong Bản
       nháp).
     - **Ảnh bảng size dùng chung không bao giờ xoá**, để TTL tự dọn.
     - Khi xoá thì đưa dòng `image_prep` về `pending` cùng lúc.
   - Ảnh giữ kích cỡ gốc từ CDN (thường 100–300 KB), nên vừa ngân sách đĩa VPS.
   - **Hợp đồng GĐ5 với bước đệm** (sau phản biện GĐ2b):
     - **Chuẩn bị vừa đủ, không ôm trước:** mỗi shop chỉ đưa vào hàng các SP sẽ đăng trong khoảng 1 ngày tới (theo
       trần SP/ngày). Lý do: trần kho ảnh Hub khoảng 5000 MB, mà chuẩn bị 16 shop trong 1 ngày đã ~3 GB.
     - Thứ tự gọi: Enqueue → resolve (đưa danh sách ảnh cần) → map → ghi file → tải lên.
     - Enqueue cho mỗi SP: ảnh lựa chọn nhóm 1 + **tối đa 12 ảnh SP đầu** (9 ảnh dùng + 3 ảnh dự phòng thay ảnh lỗi),
       không đưa hết, để đỡ tốn kho Hub.
     - SP bị Skip/bỏ → `ForgetItemAsync`. SP đã vào Bản nháp → `ReleaseItemAsync`.
     - Worker bị dừng vì cấu hình hỏng → phiên phải gọi `Start()` lại sau khi sửa.
     - Ảnh `failed` → UI có nút "thử lại ảnh lỗi" (`RetryFailedAsync`).

   Mapper nhận một hàm `resolveImageUrl(shop, idẢnhGốc)` (đọc từ `image_prep`) thay vì tự dựng URL, để đổi nguồn ảnh
   (Hub hay kho media Shopee) không phải sửa mapper.
5. Test:
   - mapper chạy trên 7 fixture PDP, mỗi luật cắt có ca riêng;
   - writer chạy trên **file mẫu thật** (chép vào `tests/.../Fixtures/mass-upload/`), sau đó mở lại để kiểm từng ô và
     kiểm các part khác giữ nguyên (so hash);
   - một ca file mẫu có bộ cột kênh khác.

### GĐ3: Extension `workspace/extensions/shopee-seller-upload`

Khung lấy theo extension `shopee-orders`: MV3, `chrome.debugger` để bấm/hover bằng input thật, kênh WebSocket về C#,
**không dùng CDP từ C#**.

1. `checkLogin`:
   - mở `https://banhang.shopee.vn/`;
   - chưa đăng nhập (URL `/account/signin`, form đăng nhập, hoặc thiếu cookie `SPC_EC`/`SPC_ST`) → trả `needLogin`,
     không làm gì thêm;
   - gặp captcha/verify → trả `verify`, giữ cửa sổ chờ user.
2. `openMassUpload`: bấm "Tất Cả Sản Phẩm" ở menu trái → hover `button.batch-action-btn` → bấm "Đăng Hàng Loạt".
   Mỗi bước chờ phần tử có timeout và trả lỗi có tên bước. Selector theo text + class đã gửi; HTML GĐ0 bổ sung phần sau.
3. `downloadTemplate`: bấm tải mẫu **basic**, bắt file qua `chrome.downloads`, trả đường dẫn file cho C#.
4. `uploadFile(path)`:
   - gán file vào input bằng `chrome.debugger` `DOM.setFileInputFiles`;
   - bấm tải lên;
   - chờ Shopee xử lý xong (theo bản ghi mới nhất trong danh sách);
   - trả `{total, success, failed}` + tải file kết quả lỗi (nếu có) → đường dẫn.
5. Probe phiên bản (`hasUploadStep`) để C# nhận ra Service Worker cũ.
6. Test Node cho các hàm thuần (dò login, parse trạng thái).

### GĐ4: Tài khoản seller + mở Brave với proxy cố định

1. `SellerAccountStore`: lưu JSON ở thư mục dữ liệu app, ghi nguyên tử. Mỗi tài khoản có:
   - `Id`, `Label`, thư mục profile Brave riêng;
   - `Proxy`: `{Kind: Kiot|Static, KiotKey, Region (cố định 1 tỉnh, không random), Static "host:port[:user:pass]",
     Type http|socks5}`;
   - `Defaults`: tồn kho, cân nặng, dài/rộng/cao, cấu hình kênh vận chuyển (Bật/Tắt theo mã kênh), số SP mỗi file;
   - `Source`: TK BigSeller, sheet, từ dòng, đến dòng.
   - (thêm ở GĐ5) `Mode`: `Direct` (mặc định) | `Subaccount`, kèm login subaccount khi là `Subaccount`. Xem "Chốt
     thiết kế" mục 8. GĐ4 chỉ làm `Direct`.
2. Mở Brave:
   - **bắt buộc có proxy**. Không lấy được proxy, proxy sống không qua, hoặc không xác minh được IP ra thì **dừng tài
     khoản đó, không mở Brave**. Không có nhánh rơi về IP máy;
   - `--proxy-server` + extension trả lời xác thực proxy (`webRequestAuthProvider`) cho proxy tĩnh có user/pass;
   - chặn rò IP qua WebRTC: cờ `--webrtc-ip-handling-policy=disable_non_proxied_udp` + ghi `webrtc.ip_handling_policy`
     vào Preferences. **Không dùng `--force-webrtc-ip-handling-policy`**: cờ này không tồn tại, đo trên Brave 157 vẫn lộ
     IP thật;
   - trước khi mở Shopee, extension gọi một trang trả IP để xác minh IP ra là IP proxy (≠ IP máy), lệch thì dừng.
3. Kiot, gói "Đổi IP VIP - VN" (user chốt 2026-11-17). Đặc điểm gói: IP không hết hạn, địa chỉ proxy cố định, đổi IP
   không giới hạn nhưng mỗi IP phải dùng tối thiểu 5 phút, IP riêng.
   - **Một key Kiot dùng chung cho cả lượt, sang shop mới thì đổi IP mới.** Cấu hình proxy chung cho cả app; từng tài
     khoản có thể ghi đè bằng key riêng hoặc proxy tĩnh.
   - Đổi IP **trước khi mở Brave của mỗi shop**:
     1. Gọi `/new` (vùng VN cố định).
     2. Nếu chưa qua mốc `nextRequestAt` (chưa đủ 5 phút) thì chờ tới mốc rồi mới gọi, có hiện đếm ngược.
     3. Xác minh IP ra **khác IP của shop trước** và **khác IP máy**.
   - Ghi IP đã dùng vào log và vào sổ của shop (để tra khi shop bị đòi xác minh).
   - Không bao giờ đổi IP giữa lúc đang làm một shop. IP không hết hạn nên không cần xử lý ca hết hạn giữa chừng. Proxy
     chết giữa chừng thì dừng shop đó, không đổi IP để làm tiếp.
   - `/new` lỗi, hoặc xác minh IP không qua: thử lại có giới hạn, rồi bỏ qua shop đó (báo lỗi) và sang shop kế. Không
     bao giờ chạy bằng IP máy.
   - Vẫn đóng Brave giữa 2 shop (profile khác nhau), nên dù địa chỉ proxy cố định thì mỗi shop vẫn mở Brave mới.
4. **Chạy lần lượt, mỗi lúc một shop** (user chốt 2026-11-17, khoảng 16 shop). Không có làn song song, nên không cần
   luật chia chỗ proxy giữa các làn. Shop này xong (hoặc dừng vì lỗi) thì đóng Brave rồi mới sang shop kế.
   Khi lưu cấu hình, chỉ cảnh báo nếu 2 tài khoản nhập trùng một key/proxy.

### GĐ5: Exe `workspace/src/Shopee.Upload` + luồng chạy + sổ đăng

1. Project mới theo khuôn `Shopee.Harvest` (AssemblyName `ShopeeUpload`, icon mới cùng phong cách, copy extension vào
   output, thêm vào `.sln`, chặn chạy 2 bản cùng máy).
2. Luồng mỗi tài khoản seller:
   1. kiểm proxy;
   2. mở Brave;
   3. `checkLogin` (chưa đăng nhập thì dừng tài khoản, báo "Chưa đăng nhập Shopee");
   4. đọc SP từ Hub theo `Source`, bỏ SP đã có trong sổ là "đã đăng" ở shop này;
   5. map;
   6. `openMassUpload` → `downloadTemplate`;
   7. ghi file (lưu bản đã điền vào `…\upload\<tk>\<ngày giờ>.xlsx` để tra lại);
   8. `uploadFile`;
   9. đọc kết quả, cập nhật sổ;
   10. sang file tiếp theo.

   Thêm trường `Mode` vào `SellerAccount` (đọc file cũ thiếu trường thì coi là `Direct`). GĐ5 chỉ chạy `Direct`.
   Tài khoản `Subaccount` thì báo "chưa hỗ trợ, chờ GĐ7" rồi bỏ qua. Luồng chạy tách bước "mở trình duyệt" và
   "điều hướng tới Đăng Hàng Loạt" thành 2 chỗ cắm theo `Mode`, để GĐ7 thêm vào mà không sửa luồng chính.
3. **Sổ đăng** (SQLite `upload.db`): `(seller_account, source_item_id, row_no, status: pending|uploaded|failed|skipped,
   reason, warnings, file, uploaded_at)`.
   - Tải lên thành công ⇒ `uploaded`. Dòng lỗi trong file kết quả ⇒ `failed` + lý do.
     - Đọc lý do theo **mã cột `et_title_reason`**: ở bản mẫu nâng cao là cột BQ, còn AL là `ps_brand`.
     - Khớp dòng theo **cột D `ps_sku_parent_short`** (= `item_id` gốc). Không khớp theo E, vì SP không biến thể để
       trống E.
   - SP `uploaded` không đăng lại. SP `failed` có nút "Đăng lại mục lỗi".
5. **Nhịp chạy** (user chốt 2026-11-17: không cần nhanh). Tất cả đều cấu hình được; số trong ngoặc là mặc định:
   - **SP mỗi file**: nhỏ (30). Mỗi file tải lên xong thì nghỉ ngẫu nhiên (3–8 phút) mới tải file kế.
   - **Trần SP mỗi shop mỗi ngày** (100). Shop chạm trần thì sang shop kế; SP còn lại để ngày sau làm tiếp từ sổ đăng.
   - **Nghỉ giữa 2 shop** ngẫu nhiên (10–20 phút), luôn ≥ 5 phút để đủ điều kiện đổi IP của gói Kiot.
   - **Khung giờ chạy** (8h–22h). Ngoài khung thì tạm dừng, vào khung thì chạy tiếp.
   - Shopee báo **đạt giới hạn số SP của shop** → dừng shop đó, ghi trạng thái, không thử lại trong ngày.
   - Thao tác trong trang có độ trễ giống người (chờ có biên độ ngẫu nhiên giữa các lần bấm).
   - Chạy bền nhiều ngày: tắt app hoặc máy giữa chừng thì lần sau đọc sổ đăng để làm tiếp. Không đăng lại SP đã
     `uploaded`. File đã tải lên mà chưa đọc được kết quả thì đọc lại kết quả từ danh sách bản ghi của Shopee trước khi
     đăng tiếp.
6. UI tối thiểu:
   - danh sách tài khoản seller: thêm/sửa proxy, giá trị mặc định, nguồn;
   - Chạy/Dừng;
   - từng tài khoản hiện IP proxy, trạng thái đăng nhập, đã đăng / lỗi / bỏ qua / cảnh báo cắt;
   - xem log cảnh báo cắt theo SP.

### GĐ5a: Exe `ShopeeUpload` bản đầu: cấu hình proxy + tài khoản, mở Brave thử (user yêu cầu 2026-11-18)

Mục đích: có app chạy được ngay để user nhập proxy, thêm tài khoản, bấm mở Brave qua proxy, rồi tự đăng nhập Shopee
trong profile đó. Chưa đăng SP, vì GĐ3 (extension) chưa có.

1. **Project** `workspace/src/Shopee.Upload/Shopee.Upload.csproj`:
   - WinExe, WPF, `net8.0-windows`, AssemblyName `ShopeeUpload`;
   - **chỉ tham chiếu `Shopee.Core`**, không tham chiếu và không sửa `Shopee.Workspace`, vì phiên Harvest đang sửa
     project đó;
   - **không thêm vào `ShopeeWorkspace.sln`** ở bước này (sẽ thêm lúc commit);
   - chặn chạy 2 bản cùng máy (Mutex có tên);
   - dùng `app.manifest` chung như Harvest.
2. **Icon mới** `workspace/assets/upload-icon.{png,ico}`:
   - thêm `RenderUploadIcon` vào `workspace/assets/IconGenerator.cs`, cùng phong cách 3 icon có sẵn;
   - phải khác hẳn `update-icon` (app Update cũ) và `harvest-icon`. Gợi ý: nền cam Shopee, hình hộp/túi kèm mũi tên
     đi lên;
   - chạy generator bằng một project tạm trong scratchpad, không thêm project vào repo. Đặt icon làm `ApplicationIcon`
     và icon cửa sổ.
3. **Màn hình chính:**
   - **Proxy chung**:
     - key Kiot (ô mật khẩu, chỉ hiện 4 ký tự cuối);
     - vùng (`random | bac | trung | nam`, mặc định `random`, kèm cảnh báo "nên chọn vùng cố định");
     - kiểu http/socks5.
   - **Danh sách tài khoản seller**:
     - Thêm / Sửa / Xoá / Bật-Tắt; nhãn; Id tự sinh hợp lệ theo `SellerAccountStore.IsValidId`; thư mục profile
       (hiện đường dẫn thật qua `ResolveProfileDir`);
     - proxy: "Dùng proxy chung" / "Key Kiot riêng" (kèm vùng, kiểu, ô "giữ IP") / "Proxy tĩnh" (`host:port[:user:pass]`,
       kiểu);
     - giá trị mặc định (tồn kho, cân nặng, kích thước, SP mỗi file);
     - nguồn (TK BigSeller, sheet, từ dòng, đến dòng);
     - trần SP mỗi ngày.
   - **Nhịp chạy** (`SellerPacing`): các ô số.
   - Lưu bằng `SellerAccountStore.Save`. Hiện lỗi và cảnh báo của `Validate` ngay trên màn, có lỗi thì không lưu.
4. **Nút "Mở Brave qua proxy"** cho tài khoản đang chọn:
   - chạy `SellerRunGate.OpenAsync` với launcher thật (`SellerBrowserLauncher` + `BraveSellerHost`), không nạp
     extension nghiệp vụ;
   - log hiện từng bước: lấy proxy, đếm ngược chờ Kiot, IP máy, IP ra, mở Brave. Lỗi thì hiện lý do;
   - mở được thì hiện IP ra, bật nút **"Đóng Brave"** (`SellerBrowserSession.CloseAsync`);
   - Brave mở `about:blank`. User tự gõ `browserleaks.com/webrtc` để kiểm, rồi tự vào `banhang.shopee.vn` đăng nhập.
     App không điều hướng Shopee ở GĐ5a;
   - chỉ một Brave mỗi lúc. Đang mở thì khoá nút mở của tài khoản khác. Tắt app thì đóng Brave;
   - `SellerRunGate` giữ suốt phiên app, để luật "IP khác mọi IP đã dùng" có tác dụng giữa các lần bấm.
5. **Bí mật:**
   - không ghi key Kiot hay mật khẩu proxy ra log hay thanh trạng thái, chỉ 4 ký tự cuối;
   - JSON vẫn lưu key như Store đang làm. Ghi rõ trong báo cáo là lưu thường, không mã hoá.
6. **Test:** logic chuyển đổi form ↔ `SellerAccount` / `SellerUploadSettings` đặt trong lớp thường, không phụ thuộc
   WPF. Test ở project mới `workspace/tests/Shopee.Upload.Tests`. Không test bằng Brave thật.

Tiêu chí: build xanh; test mới + `Shopee.Core.Tests` xanh; mở exe hiện đúng icon; lưu rồi mở lại app thấy đủ dữ liệu;
thiếu key hoặc proxy sai thì nút mở Brave báo lỗi, không mở Brave.

### GĐ5b: Tự đăng nhập Shopee seller + mở Hotmail khi bị đòi mã (user yêu cầu 2026-11-18)

User chốt:
- dùng CDP + Playwright **chỉ trong lúc đăng nhập**, như app check đơn;
- mật khẩu lưu **chữ thường** trong `seller-accounts.json`, như key Kiot;
- gặp captcha thì **chờ user làm tay**.

Làm tương tự `SubaccountLoginFlow` của app check đơn: app không đọc mail, user tự lấy mã và tự nhập, app chỉ theo dõi
xem đăng nhập được chưa.

1. **Dữ liệu tài khoản** (`SellerAccount`, chỉ thêm trường):
   - `ShopeeLogin`, `ShopeePassword`, `VerifyEmail`, `VerifyEmailPassword`.
   - `Validate`: có mật khẩu mà thiếu user thì lỗi; có email mà thiếu mật khẩu email thì lỗi (và ngược lại). Mật khẩu
     Shopee dài quá 16 ký tự thì cảnh báo (ô mật khẩu của form có `maxlength=16`).
   - Form: user và email là TextBox; hai mật khẩu là PasswordBox, chỉ hiện 4 ký tự cuối.
   - `Secrets()` và `Redact` che cả hai mật khẩu (và user/email nếu đã có trong danh sách che).
2. **Mở Brave chế độ đăng nhập.** `SellerRunGate.OpenAsync` thêm tuỳ chọn `Login`:
   - Giữ nguyên mọi luật GĐ4: proxy bắt buộc, kiểm IP, WebRTC, DoH, policy, kiểm dòng lệnh sau khi mở.
   - Thêm `--remote-debugging-port=0`, chỉ nghe loopback. Đọc cổng từ `DevToolsActivePort` trong profile.
   - `CheckMain` chỉ chấp nhận cờ CDP khi ở chế độ `Login`. Chế độ thường vẫn cấm CDP như cũ.
   - Nối Playwright bằng `ConnectOverCDPAsync`, không dùng `--enable-automation`, không tiêm script vá fingerprint.
     Cách làm theo `suite/orders/XuLyDonShopee.Core/Services/LoginBrowserBootstrap.cs`.
3. **Luồng đăng nhập** (lớp mới trong `Shopee.Core/MassUpload/Seller/Login/`):
   - Không tham chiếu project `suite`. Phần cần thì **chép** từ app check đơn, ghi rõ nguồn trong chú thích:
     `LoginHumanInput` (gõ và bấm kiểu người), `MicrosoftMailLogin` + `MsLoginSelectors` (đăng nhập Hotmail), các
     hàm dò trang trong `LoginPageProbe`.
   1. Vào `https://banhang.shopee.vn/`. Phân loại trang: **đã đăng nhập** / **form đăng nhập** / **trang xác minh** /
      **captcha** / không rõ.
   2. Đã đăng nhập thì xong ngay.
   3. Form đăng nhập:
      - thiếu user/pass thì dừng, báo "chưa nhập tài khoản Shopee";
      - gõ kiểu người vào `input[name=loginKey]`, rồi `input[name=password]`;
      - bấm nút "Log In" / "Đăng nhập" (nút trong `form`, chờ hết `disabled`).
   4. Sau khi bấm, theo dõi:
      - **Lỗi đăng nhập**: `div[role=alert]`, ví dụ "Your account and/or password is incorrect, please try again".
        **Dừng, không thử lại** (tránh khoá tài khoản). Báo đúng câu Shopee, câu này không chứa mật khẩu.
      - **Trang xác minh / đòi mã**: có email thì mở **tab mới**, đăng nhập Hotmail (chỉ đăng nhập, không đọc mail,
        không bấm gì trong mail), rồi đưa tab Shopee lên trước. Báo "Đang chờ mã — đã mở Hotmail". Không có email
        thì báo "Đang chờ mã — tự lấy mã".
      - **Captcha**: báo "Có captcha — làm tay trong cửa sổ Brave".
      - Hai ca trên theo dõi **tối đa 15 phút**, tới khi trang chuyển sang "đã đăng nhập". Quá hạn thì báo hết giờ, để
        nguyên cửa sổ.
   5. **Nhận biết đã đăng nhập:**
      - Host `banhang.shopee.vn`, đường dẫn không phải trang đăng nhập / xác minh / captcha, và không còn ô
        `input[name=loginKey]`.
      - Đủ điều kiện liên tục vài giây mới tính, để tránh nhầm lúc trang đang chuyển.
      - Mọi nhánh không nhận ra trang thì log `title` + `url`, không log nội dung form.
   6. Xong (thành công hay dừng): **ngắt Playwright, không tắt Brave**. Cửa sổ để nguyên cho user xem.
4. **UI GĐ5a:**
   - Ô cấu hình: thêm 4 ô tài khoản Shopee / email xác minh.
   - Nút mới **"Mở + đăng nhập Shopee"** cạnh nút "Mở Brave qua proxy". Mở Brave chế độ `Login` rồi chạy luồng đăng nhập.
   - Trạng thái hiện từng bước. Có nút Huỷ.
   - Vẫn chỉ một Brave mỗi lúc. "Đóng Brave" đóng được cả Brave chế độ `Login`.
5. **Không làm ở GĐ5b:**
   - Đăng nhập kiểu subaccount (GĐ7).
   - Tự đọc mã từ mail.
   - Luồng chạy GĐ5. Khi đó: đăng nhập xong thì đóng Brave và mở lại sạch, không CDP, **dùng lại đúng IP vừa dùng**.
     Chi tiết làm ở GĐ5.
6. **Test:**
   - Hàm phân loại trang (URL + dấu hiệu DOM) viết dạng hàm thuần, có test.
   - Cờ CDP chỉ có ở chế độ `Login`; `CheckMain` chặn CDP ở chế độ thường.
   - Không có mật khẩu nào lọt vào log, trạng thái hay câu lỗi.
   - Form ↔ data round-trip.
   - Có smoke test Brave thật, mặc định Skip.

Tiêu chí:
- Build và test xanh.
- Chế độ thường không có CDP (test cũ GĐ4 vẫn xanh).
- Sai mật khẩu thì dừng, hiện câu lỗi của Shopee.
- Không log mật khẩu.
- User tự chạy thật: một shop đăng nhập được; một shop bị đòi mã thì Hotmail mở ra và app tự nhận khi user nhập xong.

### GĐ5c: Nhập shop từ BigSeller + nhập mật khẩu từ Excel (user yêu cầu 2026-11-18)

Khảo sát:
- App Update cũ **không lấy shop từ BigSeller**. User tự thêm shop vào cấu hình từng tài khoản BigSeller, lưu ở
  `%AppData%\ShopeeBackend\Workspace\shared\bigseller.json` (đọc qua `BigSellerStore.Shared`, đồng bộ Hub qua
  `config/bigseller.json`).
- Hiện có 6 tài khoản × 3 shop = 18 shop. Mỗi shop có `Name` và `ShopeeDataSheet`; không có shop id hay tài khoản
  đăng nhập Shopee.
- File mật khẩu user gửi (`shop sơn.xlsx`, sheet "Trang tính1") có các cột `ACC` (tài khoản Shopee), `Pass`, `SĐT`,
  `pass Mail`, `mail`, cùng các cột thông tin cá nhân / ngân hàng **không được đọc**.
- Chỉ 2/18 shop khớp tên với `ACC`. User đang hỏi lại thông tin. Vì vậy làm thành **chức năng trong app**, nhập lại
  được nhiều lần, không làm một lần bằng script.

1. **Nút "Nhập shop từ BigSeller":**
   - Đọc `BigSellerStore`. Với mỗi tài khoản BigSeller × shop, tạo `SellerAccount` mới nếu chưa có tài khoản nào cùng
     `Source.BigSellerAccount` + `Source.Sheet`:
     - `Label` = tên shop;
     - `Source.BigSellerAccount` = Id tài khoản BigSeller;
     - `Source.Sheet` = `ShopeeDataSheet` (rỗng thì lấy tên shop);
     - Id tự sinh như nút Thêm;
     - proxy chung.
   - Hiện bảng xem trước: sẽ thêm gì, đã có gì. User bấm đồng ý mới thêm vào form. **Chưa lưu**, user bấm Lưu như
     thường.
   - Không ghi gì vào `bigseller.json`.
2. **Nút "Nhập mật khẩu từ Excel":**
   - Chọn file `.xlsx`. Tìm hàng tiêu đề và các cột theo tên, không phân biệt hoa thường và dấu: `ACC` / tài khoản,
     `Pass`, `mail`, `pass Mail`. Thiếu cột nào thì báo rõ.
   - **Chỉ đọc 4 cột đó.** Bỏ qua các cột khác (SĐT, định danh, ngân hàng).
   - Khớp mỗi dòng với tài khoản trên form theo thứ tự: `ShopeeLogin`, rồi `Label` (so sau khi chuẩn hoá: hạ chữ, bỏ
     dấu, bỏ khoảng trắng hai đầu). Khớp đúng, không khớp mờ.
   - Khớp được thì điền `ShopeeLogin` = ACC, `ShopeePassword`, `VerifyEmail`, `VerifyEmailPassword`.
     - Ô đang có giá trị khác thì **hỏi trước khi ghi đè**: ghi đè tất cả / chỉ điền ô trống.
     - Chưa lưu, user bấm Lưu.
   - Báo kết quả theo **tên**: bao nhiêu tài khoản được điền, tài khoản nào trên app không tìm thấy trong file, bao
     nhiêu dòng trong file không khớp tài khoản nào (chỉ ghi số, không liệt kê 236 tên).
   - Không bao giờ log hay hiện mật khẩu. Dòng nào trong file có ACC trùng nhau thì báo, không chọn bừa.
3. Đặt logic đọc và khớp trong lớp thường, có test (dùng ClosedXML sẵn có trong Core, fixture xlsx giả). Không dùng
   file thật của user trong test.

Tiêu chí:
- Nhập shop 2 lần không tạo trùng.
- Nhập mật khẩu không đụng tài khoản không khớp.
- File thiếu cột thì báo lỗi, không ghi gì.
- Không có mật khẩu trong log hay trạng thái.
- Lưu rồi mở lại thấy đủ.

### GĐ5d: Proxy tĩnh dùng chung ở mục "Proxy chung" (user yêu cầu 2026-11-18)

User muốn mục Proxy chung có thêm **ô proxy tĩnh**, nhập kiểu `193.233.210.148	8080` (IP, dấu tab, cổng; chép từ danh
sách proxy). **Có key Kiot thì dùng Kiot**, không có thì dùng proxy tĩnh này.

1. `KiotProxySettings` (proxy chung) thêm trường `Static` (string, chỉ thêm, giữ `[JsonExtensionData]`).
   `SellerProxySource.Resolve` cho tài khoản đi proxy chung:
   - có key Kiot → Kiot như cũ;
   - không có key, có `Static` hợp lệ → proxy tĩnh;
   - không có cả hai → lỗi "chưa cấu hình proxy chung".
2. `StaticProxyParser` nhận thêm dạng **cách nhau bằng khoảng trắng / tab**: `host<ws>port`, `host<ws>port<ws>user<ws>pass`.
   - Áp dụng cho cả proxy tĩnh riêng của tài khoản.
   - Các dạng cũ (`host:port[:user:pass]`, URL) giữ nguyên.
   - Câu lỗi vẫn không chứa input.
   - Dán vào ô thì trim hai đầu (cả xuống dòng khi chép từ Excel).
3. UI cột trái, mục Proxy chung:
   - thêm ô "Proxy tĩnh (dùng khi không có key Kiot)", có dòng xem trước `ProxyLease.ToString()` như ô proxy tĩnh riêng;
   - hiện rõ **"Đang dùng: Kiot"** / **"Đang dùng: proxy tĩnh"** / **"Chưa có proxy chung"**;
   - có cả hai thì ghi chú "proxy tĩnh đang bị bỏ qua vì đã có key Kiot".
4. **Cảnh báo, không chặn:** nếu từ 2 tài khoản đang bật trở lên cùng đi một proxy tĩnh (proxy chung tĩnh, hoặc trùng proxy
   tĩnh riêng), `Validate` cảnh báo: "N shop dùng chung 1 IP tĩnh — Shopee thấy các shop này cùng một IP". Đây là đánh đổi
   user tự chọn so với luật "mỗi shop một IP". Luật IP ra ≠ IP máy vẫn giữ nguyên.
5. Proxy tĩnh không user/pass thì nhà cung cấp phải cho phép IP máy (whitelist). Lỗi kết nối thì báo như proxy chết hiện
   có, không thêm gì.

Tiêu chí:
- Build và test xanh.
- Thứ tự ưu tiên Kiot > tĩnh có test.
- Parser nhận `193.233.210.148\t8080`, `193.233.210.148 8080`, có cả dạng có user/pass.
- Cảnh báo trùng IP tĩnh có test.
- Không có nhánh nào đi IP máy.

### GĐ8: ĐỔI HƯỚNG (user chốt 2026-11-18 tối): app chỉ XUẤT FILE, user tự sửa rồi tự đẩy lên Shopee

User thấy cách đơn giản hơn:
- App Harvest đọc file Excel rồi cào dữ liệu lên Hub.
- App Update vào Hub, lấy file Excel đã cào làm nguồn, lọc ra mọi SP đã có dữ liệu, rồi **xuất file xlsx theo mẫu
  Shopee**.
- User tự sửa file (viết lại tên, mô tả) và **tự đẩy lên shop**.
- App **không truy cập Shopee**: không proxy, không Brave, không đăng nhập.

Các quyết định user đã chốt:
- **Nguồn:** chọn file Excel + sheet + dải dòng. Lấy itemId từ link, rồi kéo dữ liệu từ Hub bằng `by-items`. Không sửa
  Hub.
- **File mẫu:** user tự tải bản mẫu **nâng cao** của shop / ngành cấp 1 từ Shopee rồi chọn trong app. App điền vào đúng
  mẫu đó.
- **Ảnh:** mỗi lượt xuất tạo một "thư mục tạm" trên Hub, đổi MD5 mọi ảnh cần, tải lên đó. Hết lượt thì xoá.
- **Phần GĐ3 / GĐ4 / GĐ5b / GĐ5d** (proxy, Brave, tự đăng nhập): **ẩn khỏi giao diện, giữ code**. GĐ3, GĐ5, GĐ7 dừng.

1. **Shop** (dùng lại `SellerAccount`, chỉ thêm trường):
   - `Source.WorkbookPath` (đường dẫn file Excel), `Sheet`, `FromRow`, `ToRow`;
   - giá trị mặc định (tồn kho, cân nặng, kích thước, SP mỗi file);
   - đường dẫn file mẫu đã dùng lần trước (`TemplatePaths`, có thể nhiều file, mỗi file một ngành cấp 1).

   Ảnh bảng size dùng chung (`SizeChartImagePath`). Các ô proxy / đăng nhập ẩn đi nhưng dữ liệu vẫn giữ nguyên trong
   JSON.
2. **Đọc nguồn:**
   - dùng `Shopee.Core/Harvest/HarvestWorkbookReader` (+ `HarvestLinks` / `HarvestItemKey`) để lấy itemId từ sheet trong
     dải dòng, khử trùng;
   - `HubClient.GetHarvestedByItemsAsync` để lấy dữ liệu;
   - SP chưa có dữ liệu trên Hub thì liệt kê "chưa cào" (số dòng + link), không xuất.
3. **Mẫu:**
   - user chọn 1 hoặc nhiều file mẫu nâng cao;
   - mỗi mẫu đọc ngành cấp 1 ở dòng 2 (`TemplateSchema`);
   - SP thuộc ngành nào thì vào mẫu ngành đó; ngành không có mẫu thì báo "thiếu mẫu ngành X (N SP)", không xuất SP đó;
   - mẫu basic vẫn nhận, khi đó mọi SP vào cùng một mẫu, kèm cảnh báo "basic không có thuộc tính → SP vào Bản nháp".
4. **Ảnh, theo lượt:**
   - mỗi lần bấm Xuất có `batchId`;
   - dùng `ImagePrepWorker` / `UploadStore` (GĐ2b): tải ảnh gốc bằng IP máy, đổi MD5, đưa lên kho ảnh Hub;
   - **ghi ảnh của lượt vào `upload.db` theo `batchId`**;
   - file xlsx trỏ link Hub.

   Nút **"Xoá ảnh tạm của lượt"**:
   - user bấm sau khi đã đẩy file lên Shopee, vì Shopee tự lưu lại ảnh về `cf.shopee.vn`;
   - app gọi `DELETE` từng ảnh của lượt, ảnh nào đang được lượt khác dùng thì không xoá (đếm tham chiếu);
   - danh sách các lượt hiện: ngày, shop, số ảnh, đã xoá chưa;
   - hạn 7 ngày của Hub là lưới an toàn nếu user quên;
   - có cảnh báo: **phải đẩy file lên Shopee trước khi xoá ảnh và trong vòng 7 ngày**.
5. **Xuất:**
   - nút **"Xuất xlsx"**: chọn thư mục ra, ghi bằng `MassUploadTemplateWriter` (chia theo SP / file, 1000 dòng, 3 MB,
     không ghi đè);
   - tên file: `<shop>_<ngành>_<ngày giờ>_<n>.xlsx`;
   - báo cáo xuất:
     - số SP đã xuất, chưa cào, thiếu mẫu, lỗi ảnh;
     - cảnh báo cắt (tên, mô tả, giá, phân loại…);
     - mở thư mục khi xong.
   - **File phải mở và lưu được bằng Excel mà Shopee vẫn nhận:** user sẽ sửa tên / mô tả bằng Excel. Kiểm writer ghi
     được file Excel mở bình thường. Nếu có điểm nào Excel lưu lại làm hỏng thì báo.
6. **Tiến trình:** thanh tiến trình theo bước (đọc nguồn → lấy Hub → ảnh → ghi file). Có nút Huỷ: huỷ thì không để lại
   file dở, ảnh đã tải lên vẫn ghi theo `batchId` để xoá được.
7. **Không làm:** sổ đăng, chống trùng, đăng nhập, mở Brave, extension.

Tiêu chí:
- build và test xanh;
- có test cho: chia ngành theo mẫu, SP chưa cào, `batchId` + xoá ảnh lượt không xoá ảnh đang dùng ở lượt khác, huỷ
  giữa chừng;
- chạy bản cách ly với Hub giả hoặc fixture: xuất ra file mở được, đúng cột;
- user chạy thật một shop: file mở được bằng Excel, sửa rồi đẩy lên Shopee được, ảnh hiện đúng (cũng là GĐ0b).

### GĐ6: Bổ sung video sau khi đăng

Làm sau khi GĐ1–5 chạy ổn. Cách làm chốt theo kết quả GĐ0 bước 5:
- Nếu file "Cập Nhật Hàng Loạt" có cột video: làm theo lô.
- Nếu không: sửa từng SP.

1. Lấy các SP `uploaded` mà `raw` có `product_images.video`, chưa có video trên shop. Tìm mã SP mới bằng cách lọc
   danh sách SP theo SKU = `item_id` gốc.
2. Tải video từ URL trong `raw` (`default_format.url`) qua proxy của lượt:
   - URL hết hạn hoặc 403 → bỏ, ghi lý do;
   - bỏ video ≥ 60 s hoặc > 30 MB (như app cũ, dùng lại `Mp4Duration`);
   - đổi MD5 bằng cách ghi lại container (remux), không mã hoá lại hình.
3. Extension mở trang sửa SP, gán file vào ô tải video bằng `DOM.setFileInputFiles`, chờ Shopee xử lý xong, bấm Lưu,
   đọc thông báo kết quả.
4. Theo nhịp chạy chậm của GĐ5, xen giữa các lượt đăng. Sổ đăng thêm cột `video_status`.

### GĐ7: Chế độ `Subaccount`: mượn hồ sơ của app check đơn (làm sau GĐ5)

Dùng lại cơ chế "xin khung / trả khung" mà luồng KM đã có trên Hub (`suite/server/Shopee.Hub.Web/Data/
HubDatabase.KmKhung.cs`, client ở `suite/suite/Shopee.Suite/Infrastructure/OrdersModuleHost.AccountLease.cs`). Hub
giữ sổ `km_paused`, quá hạn thì tự gửi lệnh Chạy lại cho check đơn, kể cả khi máy đăng SP đã tắt.

1. App đăng SP dùng suất riêng `<id máy>:upload`, không dùng suất `:orders`. Nhờ vậy Hub coi check đơn là "máy
   khác" và gửi lệnh Dừng, kể cả khi hai app chạy trên cùng một PC.
2. **Xin khung** cho login subaccount, kèm hạn đủ cho cả lượt đăng các shop của login đó. Chờ, gọi lại tới khi
   `Trong = true`. Có trần thời gian chờ: quá trần thì bỏ login đó, báo user, sang tài khoản kế.
3. **Giữ khoá `orders:<login>`** bằng suất `:upload` và heartbeat (nhịp 60 s), để check đơn không chiếm lại hồ sơ
   giữa chừng. Mất Hub thì **không chạy** chế độ này. Khác check đơn ("mất hub vẫn cho chạy"): không có khoá thì không
   ngăn được check đơn giết Brave.
4. Kiểm hồ sơ không còn Brave nào đang giữ (check đơn đã dừng hẳn), rồi mở Brave bằng hồ sơ của check đơn, **không
   proxy**, nạp extension đăng SP, **không nạp** `shopee-orders`.
5. Điều hướng: SSO "Kênh Người bán" → trang chọn shop → chọn đúng shop → "Tất Cả Sản Phẩm" → "Đăng Hàng Loạt".
   **Không cần HTML mới** (user xác nhận 2026-11-18): check đơn lần nào cũng phải đi qua SSO → chọn shop, code đã có
   sẵn. Phía C#: `OrdersBridgeSession.LoginAndReachPickerAsync` (nút "Mở list shop" là `MoDenDanhSachShopAsync`).
   Phía extension: `suite/extensions/shopee-orders/flow-shop.js`, `core.js`. Cookie hết hạn thì dừng, báo user.
   Không tự đăng nhập.

   **Chốt khi làm GĐ7, hai cách:**
   - **(A) Thêm "vòng đăng SP" vào chính app check đơn**, giống các vòng KM / Combo / Flash Sale (`flow-km.js`,
     `flow-combo.js`, `flow-flashsale.js`). Dùng lại nguyên đăng nhập, chọn shop, kênh WS, khoá và cách nhường khung
     của KM. Không có hai app tranh một hồ sơ. Đổi lại, phải đưa phần dựng file (`MassUpload/` đang ở
     `workspace/src/Shopee.Core`) sang được bên `suite` (hai repo có hai bản `Shopee.Core` riêng).
   - **(B) App đăng SP mượn hồ sơ** như các bước 1–4, 6–7. Phải chép hoặc gọi lại luồng SSO → chọn shop của check đơn.

   Nghiêng về **(A)** vì luồng SSO → chọn shop đã chạy ổn trên production. (B) phải viết lại phần đó và tự giữ khoá.
   Nếu chọn (A) thì các bước 1–4, 7 thay bằng cơ chế sẵn có của vòng KM.
6. Đăng lần lượt các shop dưới login đó trong cùng một lần mượn, theo nhịp chạy của GĐ5. Hết trần ngày hoặc hết
   khung giờ thì trả khung sớm, không giữ check đơn bị dừng qua đêm.
7. Xong hoặc lỗi: đóng Brave (về 1 tab trước) → nhả khoá → **trả khung** (đặt trong `finally`). Hub gửi lệnh Chạy,
   check đơn chạy lại.
8. Cần chốt khi làm: đường dẫn hồ sơ của check đơn lấy từ đâu (DB của module Đơn hàng hay cấu hình), và check đơn có
   chạy trên máy khác không. Nếu khoá đang nằm ở máy khác thì hồ sơ không có trên máy này, phải bỏ qua.

## Kết quả GĐ0

- **2026-11-17 16:16 và 16:17:** user tải file `Shopee_mass_upload_GD0_TEST_3sp.xlsx` (sửa XML, 3 SP / 29 dòng) lên
  2 lần, cả 2 lần đều **3/3 Thành công**.
  - ⇒ Shopee **nhận file sửa thẳng XML**, kể cả checksum dòng 2. Không cần Excel COM.
- **Trang "Đăng Hàng Loạt"** có 2 tab: "Tải về Bản Mẫu" và "Đăng lên".
  - Tab "Đăng lên": vùng kéo-thả + nút "Chọn tập tin". File **≤ 3.0 MB, chỉ nhận xlsx**.
  - Bảng "Đã lưu" có cột Ngày / Tên File / Sản Phẩm (`3/3`) / Trạng thái (`Thành công`) / Hoạt động. Shopee giữ bản
    ghi 30 ngày.
- **Phát hiện quan trọng 1: SP đăng hàng loạt chỉ vào mục "Sản phẩm Chưa được đăng".** Trang ghi rõ phải kiểm tra rồi
  chọn **"Lưu và Hiển Thị"**. ⇒ Thêm bước **GĐ3b: hiển thị SP**. Sau khi file "Thành công", extension vào "Sản phẩm
  Chưa được đăng", chọn đúng các SP vừa đăng (lọc theo SKU = `item_id` gốc) rồi bấm "Lưu và Hiển Thị". SP bị Shopee
  đòi bổ sung (thuộc tính bắt buộc…) thì ghi `needs_fix` kèm lý do. Sổ đăng thêm trạng thái `draft` → `published`.
  - Ảnh chụp 2026-11-17: danh sách Sản phẩm có tab "Chưa được đăng (7)", trong đó có 2 tab con "Đã ẩn (1)" (một SP
    test cũ, không phải của GĐ0) và **"Bản nháp (6)"**, tức 3 SP × 2 lần tải. ⇒ SP đăng hàng loạt nằm ở **Chưa được đăng
    → Bản nháp**. Ô tìm kiếm nhận "Tên sản phẩm, SKU sản phẩm…", nên lọc theo SKU gốc làm được. Shop thử có "Đang hoạt
    động (0)".
  - Ảnh chụp tab "Bản nháp (6)":
    - **Ảnh bìa hiện đủ** ⇒ Shopee kéo được ảnh từ URL `susercontent`.
    - **Giá đúng**: 2.500.000; 360.000–410.000; 139.000–169.000.
    - **Tồn kho cộng theo model**: 100 / 800 (8×100) / 2k (20×100). ⇒ Tồn kho mặc định nên hiểu là **mỗi phân loại**
      (cấu hình ghi rõ như vậy).
    - "SKU sản phẩm: -", vì script GĐ0 chưa ghi cột D. App thật sẽ ghi.
    - Mỗi dòng có thao tác **Cập nhật / Hiển thị / Xem thêm**. **"Hiển thị" bị mờ (không bấm được)** ở SP Test 11K và
      Vòng tay; **bấm được** ở SP Bóng đá.
      - Vòng tay có nhãn vàng **"Có nguy cơ vi phạm"**: tên có thương hiệu Daniel Wellington nhưng không khai thương
        hiệu (file basic không có cột này).
      - Test 11K: chưa rõ lý do, chờ user mở "Cập nhật" xem.
    - ⇒ **GĐ3b chi tiết hoá:**
      - Với mỗi bản nháp vừa đăng (lọc theo SKU): "Hiển thị" bấm được thì bấm, chờ SP chuyển sang tab khác, ghi
        `published`.
      - "Hiển thị" mờ thì ghi `needs_fix` kèm nhãn trên dòng (vd "Có nguy cơ vi phạm"), không cố sửa.
      - UI có danh sách `needs_fix` để user sửa tay. Hướng tự sửa (thương hiệu / thuộc tính qua "Cập Nhật Thuộc Tính")
        để GĐ sau, khi đã biết các lý do hay gặp.
    - **Rủi ro nội dung:** SP có tên thương hiệu thật (DW, …) sẽ bị gắn "nguy cơ vi phạm". Có thể cân nhắc lọc hoặc
      xoá tên thương hiệu khỏi tiêu đề ở bước map. Chờ user quyết, chưa đưa vào phạm vi.
  - Ảnh chụp trang sửa bản nháp Vòng tay ("Chi tiết sản phẩm", bấm "Cập nhật"):
    - **Ảnh SP 5/9 + ảnh bìa đúng.** **Ngành đúng**: "Phụ Kiện Thời Trang > Vòng tay & Lắc tay" (ngành lá, 2 cấp).
    - **Shopee tự điền sẵn thuộc tính** (8/12): Thương hiệu = No brand, Giới tính, Xuất xứ, Chất liệu, Dịp, Phong cách…,
      kèm dòng "Thông tin được cung cấp hoặc điền sẵn bởi nền tảng chỉ mang tính tham khảo". ⇒ Thiếu cột thuộc tính trong
      file basic **không chặn** việc đăng.
    - Trang có ô **"Video sản phẩm"**: tối đa 30 MB, 10–60 s, MP4.
    - Cuối trang có ô tick "Tôi đồng ý với Điều khoản và Điều kiện" (đã tick) và 3 nút **Hủy / Lưu & Ẩn / Hiển thị**,
      trong đó nút "Hiển thị" **bấm được**, dù ở danh sách link "Hiển thị" của SP này bị mờ.
    - ⇒ **Đổi GĐ3b và gộp với GĐ6:** hiển thị SP **qua trang sửa từng bản nháp**, không qua link ở danh sách. Với mỗi
      bản nháp (lọc theo SKU), app làm lần lượt:
      1. Bấm "Cập nhật".
      2. (GĐ6) Gán video nếu có.
      3. Đọc các ô báo đỏ, nếu có.
      4. Đảm bảo ô "Tôi đồng ý" đã tick.
      5. Bấm **"Hiển thị"**.
      6. Đọc thông báo kết quả: thành công → `published`; Shopee chặn → `needs_fix` + lý do.
      - Mỗi SP một lần mở trang, nên chậm. Hợp với nhịp chạy chậm đã chốt.
    - **Lý do "Hiển thị" bị mờ** (di chuột vào link, 2026-11-17): *"Hãy điền đầy đủ các thuộc tính bắt buộc bằng cách
      chỉnh sửa sản phẩm này hoặc vào cập nhật thuộc tính hàng loạt để chỉnh sửa trước khi sản phẩm được hiển thị."*
      ⇒ Bị chặn vì **thiếu thuộc tính bắt buộc**. Phần Shopee tự điền chưa đủ, hoặc chưa được tính khi chưa lưu.
      **Phải có thuộc tính thì SP mới hiển thị được.** Nguồn có sẵn: `item.attributes[]` trong `raw`
      (`id, name, value, val_id`). 3 hướng, chọn sau khi xem tab "Tải về Bản Mẫu":
      1. **Bản mẫu theo ngành** có cột thương hiệu + thuộc tính (sheet "Đăng tải bản mẫu" có `ps_brand` và các cột thuộc
         tính dạng "Chất liệu (Nhiều lựa chọn)"). Điền luôn lúc đăng, mỗi file một nhóm ngành. Đây là hướng ưu tiên.
      2. Công cụ **"Cập Nhật Thuộc Tính"** hàng loạt sau khi đăng.
      3. Điền trên trang sửa từng SP lúc bấm "Hiển thị".
    - **Đơn vị cân nặng = gram** (tab "Vận chuyển" hiện `200 gr`). Kích thước tính bằng cm (`10 × 10 × 10 cm`). Cột
      `ps_weight` ghi gram; cấu hình mặc định ghi rõ đơn vị g / cm.
    - **Đã thử "Hiển thị" trên trang sửa Test 11K** (URL `banhang.shopee.vn/portal/product/unpublished/<id>`): bị chặn,
      thanh đỏ báo *"Không thể lưu vì sản phẩm đang có 1 lỗi cần được chỉnh sửa. Chỉnh sửa ngay"*. ⇒ Shopee tự điền
      thuộc tính **không đủ** để hiển thị. **Phải điền thuộc tính bắt buộc từ file** (bản mẫu nâng cao).
      - Trang sửa có tab "Thông tin khác": Tình trạng = Mới, ô "SKU sản phẩm".
      - Kênh vận chuyển trên trang theo cài đặt của shop: Nhanh bật, Tủ SPX bật, Viettel Smartbox tắt ("Quá chiều cao").
      - **Lỗi đó là "Bảng quy đổi kích cỡ"** (bấm "Chỉnh sửa ngay"): ô bắt buộc (*), báo *"Không thể để trống Bảng
        quy đổi kích cỡ"*, cho chọn Template hoặc Hình ảnh. Ngành áo nữ (100242) bắt buộc bảng size. JSON gốc có
        `size_chart = ""` (chỉ có `size_chart_info` dạng bảng).
      - **App Update cũ đã xử lý đúng ô này**: mọi SP đều được tải lên **một "Ảnh Update" dùng chung** vào ô size chart
        (radio "Tải lên hình ảnh"). Ảnh nằm ở `D:\images\1.jpeg`, đồng bộ qua Hub `images/default-update.jpg`; xem
        `BigSellerProductUpdateRunner.Process.cs:34-70` và `UpdateProductViewModel.cs:32`.
        ⇒ App mới làm tương tự qua cột **`et_title_size_chart` (O)**:
        - **User chốt 2026-11-17:** bảng size = **1 ảnh dùng chung**, như app cũ (`D:\images\1.jpeg` / Hub
          `images/default-update.jpg`). **Mọi SP** dùng ảnh này (không dùng ảnh bảng size gốc), cho qua bước đệm MD5
          như ảnh khác (mỗi shop một MD5), host trên Hub rồi ghi URL vào cột O.
        - Cột N (Template) để trống. UI cho chọn ảnh khác, giống ô "Ảnh Update" của app cũ.
        - Thiếu ảnh này thì không chạy lượt, báo rõ "Chưa có ảnh bảng size".
        - Nếu Shopee báo lỗi ô O ở ngành không có bảng size thì chỉ điền cho ngành cần. Theo dõi khi chạy thật.
      - Bản cũ còn chờ (không bắt buộc): thử "Hiển thị" trên trang sửa với SP không có thương hiệu (Test 11K) để biết bấm có được không, và
      Shopee báo gì; xem **đơn vị cân nặng** ở tab "Vận chuyển".
- **Bản mẫu nâng cao** (tab "Tải về Bản Mẫu" → "Bản mẫu nâng cao" → chọn **ngành cấp 1**, chỉ 1 ngành mỗi lần; file
  `Shopee_mass_upload_<ngày>_<mã ngành cấp 1>.xlsx`, mẫu 100009 = Phụ Kiện Thời Trang, nén 148 KB):
  - Dòng 2: `advanced | <hash> | 100009 | <shop_id>`. Cột A..AK giống bản basic.
  - Thêm cột `ps_brand` (mã thương hiệu, tra ở sheet ẩn `HiddenShopBrand`; **để trống = No brand**).
  - Thêm các cột **`ps_product_global_attribute.<attr_id>`**. **Mã thuộc tính trùng `item.attributes[].id` trong JSON
    get_pc** (đã đối chiếu: 100022 Giới tính, 100037 Xuất xứ, 100134 Chất liệu, 100155 Dịp, 100169 Phong cách,
    100194 Kiểu vòng tay…).
  - Sheet ẩn **`HiddenCatProps`**: với mỗi **ngành lá**, mỗi cột thuộc tính được đánh `MANDATORY` / `OPTIONAL` /
    `IRRELEVANT`. Ví dụ Vòng tay & Lắc tay (100026): chỉ **Giới tính** là MANDATORY. Cột A chọn ngành lá theo danh sách
    `"<id>-<đường dẫn>"`.
  - Sheet ẩn **`HiddenAttr`**: các giá trị hợp lệ của thuộc tính kiểu "chọn theo danh sách" (vd Giới tính: Nữ / Nam /
    Unisex; Sản phẩm đặt theo yêu cầu: Đúng / Không).
  - Sheet **"Ánh xạ giá trị thuộc tính"**: giá trị đề xuất theo ngành lá × thuộc tính. Kiểu "đề xuất hoặc tùy chỉnh"
    nhận giá trị tự do, tối đa 5 giá trị ngăn bằng `;` không cách.
  - **Vướng:** JSON trả **giá trị tiếng Anh** (`Female`, `Elegant`, `Chain & Link`) kèm `val_id`; bản mẫu cần **tên
    tiếng Việt** (`Nữ`, `Thanh lịch`, `Dạng chuỗi`) và không có `val_id`. ⇒ Cần **từ điển (attr_id, val_id / tên EN) →
    tên VN**.
    - Gieo sẵn bằng tay cho các thuộc tính hay gặp.
    - Thuộc tính MANDATORY kiểu danh sách chưa có trong từ điển → để trống, SP vào `needs_fix`, ghi cặp giá trị thiếu
      để bổ sung từ điển.
    - Kiểu tùy chỉnh chưa ánh xạ → bỏ qua nếu là OPTIONAL.
    - (Khảo sát sau: trang sửa SP của Seller Centre có thể tải danh sách thuộc tính kèm `val_id` + tên VN; nếu có thì tự
      dựng được từ điển.)
  - ⇒ **Đổi thiết kế:**
    - Dùng **bản mẫu nâng cao**: gom SP theo **ngành cấp 1** (`categories[0]`), mỗi nhóm tải một bản mẫu nâng cao của
      shop.
    - Writer đọc `HiddenCatProps` để biết thuộc tính bắt buộc của ngành lá, và đọc `HiddenAttr` để kiểm giá trị kiểu
      danh sách trước khi ghi.
    - Bản basic chỉ làm dự phòng.
  - **GĐ0c (2026-11-17):** file `Shopee_mass_upload_GD0c_nangcao_vongtay.xlsx` (bản mẫu nâng cao 100009, 2 SP vòng
    tay, có Giới tính = Nữ và vài thuộc tính tùy chọn, SKU = item_id). Chờ user tải lên, rồi xem link "Hiển thị" ở
    danh sách bản nháp có bấm được không.
  - **Kết quả GĐ0c:** đã lên thêm 2 bản nháp (danh sách thành 8 SP), nhưng link **"Hiển thị" vẫn mờ** dù đã điền Giới
    tính (thuộc tính MANDATORY duy nhất của ngành 100026).
    - Nghi ngờ chính: **thương hiệu**. Ghi chú cột AL ghi *"Bắt buộc phải điền thương hiệu hợp lệ hoặc không có thương
      hiệu trên shopee"*, mà GĐ0c để trống AL. Sheet `HiddenShopBrand` của shop rỗng.
    - **GĐ0d** (`Shopee_mass_upload_GD0d_thuonghieu.xlsx`): cùng 2 SP, nhưng SP `26393229156` có AL = `0`, còn SP
      `41355991937` có AL = `No brand`. Xem SP nào được Shopee nhận và bấm được "Hiển thị". Song song đó, mở trang sửa
      bản nháp GĐ0c → "Hiển thị" → "Chỉnh sửa ngay" để thấy đúng ô lỗi.
  - **Kết quả mở trang sửa bản nháp GĐ0c (user, 2026-11-17):** ô lỗi là **Bảng quy đổi kích cỡ**. Chọn "Hình ảnh",
    tải 1 ảnh lên là bấm "Hiển thị" được. ⇒ Thương hiệu để trống **không** chặn (Shopee tự điền No brand). Thuộc tính
    bắt buộc (Giới tính) đã điền qua file thì nhận đúng. **Thứ chặn duy nhất còn lại là bảng size.** GĐ0d (thử thương
    hiệu) không cần nữa.
  - **GĐ0e** (`Shopee_mass_upload_GD0e_bangsize.xlsx`): 1 SP (Ahellogirl, SKU `41355991937`), bản mẫu nâng cao, Giới
    tính = Nữ, thương hiệu trống, **cột O = URL ảnh** (tạm lấy 1 ảnh `susercontent` của chính SP, vì kho ảnh Hub chưa
    có). Nếu link "Hiển thị" ở danh sách sáng lên thì **cả luồng chỉ cần file + bấm Hiển thị theo lô**, không phải mở
    từng SP. Khi đó GĐ3b chuyển về cách bấm ở danh sách (từng dòng, hoặc tick nhiều rồi thao tác hàng loạt nếu có).
- **Phát hiện quan trọng 2: tải cùng file 2 lần là tạo trùng SP.** ⇒ Sổ đăng phải chặn gửi lại một file đã tải lên.
  - Trước khi tải, ghi trạng thái `uploading` + tên file duy nhất (có mã lượt).
  - Mất kết nối giữa chừng: đối chiếu bảng "Đã lưu" theo tên file trước khi gửi lại.
  - Dọn trùng: lọc theo SKU.
- **Kích cỡ file ≤ 3 MB:** mô tả lặp lại ở mọi dòng model. Writer phải đo kích cỡ file sau khi nén; vượt thì bớt SP
  trong file.
- **Còn chờ user:**
  - kiểm tra 3 SP trong "Sản phẩm Chưa được đăng": ảnh / ảnh phân loại, ngành, cân nặng gam hay kg, mô tả, thuộc tính
    bắt buộc;
  - **xoá các bản trùng** do tải 2 lần;
  - HTML tab "Tải về Bản Mẫu", ô input file của tab "Đăng lên", bảng "Đã lưu", và danh sách "Sản phẩm Chưa được đăng"
    (ô chọn, nút "Lưu và Hiển Thị");
  - file mẫu "Cập Nhật Hàng Loạt".

## Báo cáo thực thi

### GĐ1 + GĐ1b: Hub đọc SP + kho ảnh công khai (2026-11-17). XONG, chưa commit, chưa deploy

- **Hub** (`suite/server/Shopee.Hub.Web`):
  - `Data/ProductDb.HarvestRows.cs`: rows + by-items.
  - `Api/ProductApiEndpoints.cs`: route `GET /api/harvested-products/rows` (dòng nén, có `linkedAt`, không dùng để
    đăng) và `POST /api/harvested-products/by-items` (≤ 50 id, giữ thứ tự gửi).
  - `Services/PublicMediaStore.cs`, `Api/PublicMediaEndpoints.cs`: `PUT /api/media`, `GET|HEAD|DELETE
    /api/media/{name}`.
  - `HubOptions.cs`, `Program.cs`, `MaintenanceService.cs` (dọn ảnh hết hạn mỗi 60 s).
- **Dùng chung**: `HubRoutes.cs`, `HarvestedProductDtos.cs`, 2 bản giống hệt.
- **Client** `HubClient`: `GetHarvestedByItemsAsync`, `GetHarvestedRowsAsync`, `UploadPublicMediaAsync` (kiểm URL
  https + host công khai), `DeletePublicMediaAsync`.
- **Test**: Hub 312 → 356; Core.Tests 970 → 1031; Workspace.Tests 386. Build 0 warning.
- **Quy trình**: 3 vòng thợ, 3 vòng nghiệm thu (vòng 3 bắt chữ ở tiêu chí 5, phiên chính xác nhận đạt vì cảnh báo đếm
  tham chiếu chỉ đòi ở DELETE), 2 vòng phản biện.
  - Lỗi chính đã sửa: `row_no` cũ → thêm by-items; trần đĩa / xoá ảnh / HEAD; base URL bắt buộc https.
  - Ghi sổ: `P-20261117-15/16/17`.
- **Phụ thuộc commit**: test rows dựa vào migration 5 của Harvest (đang sửa dở) → commit cùng hoặc sau Harvest.
- **Checklist deploy Hub**:
  - đặt `HUB_PUBLIC_BASE_URL=https://api.schedra.net`;
  - đặt `Hub:Media:MaxTotalMb` khoảng 5000 trong `/etc/shopee-hub.env`;
  - kiểm `df -h` (còn 19 GB);
  - sau deploy làm GĐ0b: tải 1 ảnh qua `/api/media`, đặt URL vào cột O / ảnh SP, tải file lên Shopee, xem Shopee có
    kéo ảnh từ domain ngoài không.

### GĐ2a + GĐ2b: dựng file + bước đệm MD5 ảnh (2026-11-17). XONG, chưa commit

- **GĐ2a** (`workspace/src/Shopee.Core/MassUpload/`):
  - `ShopeeListingReader`.
  - `AttributeDictionary` (+ JSON nhúng).
  - `MassUploadMapper`:
    - luật cắt;
    - ma trận 2 nhóm luôn đủ;
    - thuộc tính theo `HiddenCatProps` / `HiddenAttr`;
    - resolver 3 trạng thái.
  - `TemplateSchema`.
  - `MassUploadTemplateWriter`:
    - sửa XML trực tiếp;
    - chia file theo N SP / 1000 dòng / 3 MB;
    - không ghi đè;
    - chặn ItemId trùng.
  - `MassUploadText.Clean` (một luật làm sạch, NFC).
  - Fixture: `Fixtures/mass-upload/{basic,advanced-100009,gd0-basic-3sp}.xlsx`.
  - Quy trình: 4 vòng thợ, 3 vòng nghiệm thu, 1 vòng phản biện (không có lỗi NẶNG).
- **GĐ2b** (`MassUpload/Images/`):
  - `ImageMd5Changer`: đổi byte. JPEG chèn COM sau dãy APPn; PNG chèn `tEXt`.
  - `UploadStore`: `upload.db`; trạng thái `pending → hosted → verified`, `failed`, `deleting`; đếm tham chiếu;
    Forget / Release / RetryFailed; resolver theo danh sách ảnh cần.
  - `ImagePrepWorker`:
    - cầu dao chung cho lỗi hệ thống;
    - lỗi CDN 4xx tính cho riêng ảnh;
    - 3 lần 404 ngay sau upload → dừng (URL công khai sai);
    - dọn các dòng `deleting`.
  - `SizeChartImage`: khoá theo SHA-256 nội dung file.
  - Quy trình: 4 vòng thợ, 2 vòng nghiệm thu, 1 vòng phản biện. Lỗi NẶNG đã sửa: hàng đợi bị đốt khi Hub sập, dòng
    `deleting` kẹt.
- **Test**: Core.Tests 1251/1251; MassUpload 203/203 (phiên chính tự chạy lại: 203 pass). Build 0 warning.
- **Chưa thử thật:** file do code GĐ2a tạo (`Downloads\Shopee_mass_upload_GD2a_kiemtra.xlsx`) chưa tải lên Shopee.
  Bước đệm ảnh chưa chạy với Hub thật (cần deploy GĐ1b + GĐ0b).

### GĐ4: tài khoản seller + proxy + mở Brave (2026-11-18). XONG, nghiệm thu vòng cuối ĐẠT 12/12, chưa commit

- **Code**: `workspace/src/Shopee.Core/MassUpload/Seller/*`.
  - Store.
  - `SellerKiotApi`: tính giờ theo đồng hồ server Kiot.
  - `SellerProxyProvider`.
  - `ExitIpVerifier`: IP ra ≠ IP máy (lấy lại mỗi shop) và ≠ mọi IP đã dùng trong lượt.
  - `SellerBrowserArgs`: mở `about:blank`; cờ `--webrtc-ip-handling-policy=disable_non_proxied_udp`.
  - `SellerProfilePrefs`: ghi WebRTC vào Preferences, tắt DoH trong Local State.
  - `SellerBraveProcesses`: so profile đã chuẩn hoá đường dẫn; kiểm dòng lệnh tiến trình sau khi mở; chặn khi máy có
    chính sách proxy.
  - `SellerBrowserLauncher`, `SellerRunGate`, `ProxyAuthExtension`.
- **Test**: Core.Tests 1434 pass / 1 skip (smoke). Riêng `MassUpload.Seller`: 110 pass / 1 skip.
- **Quy trình**: 3 vòng thợ, 2 nghiệm thu, 1 phản biện. Phản biện đo trên Brave 157 thật, bắt lỗi NẶNG cờ WebRTC sai
  tên làm lộ IP thật (lỗi do phiên chính chỉ đạo ở vòng 2), đã sửa.
- **Nghiệm thu vòng cuối (2026-11-18): ĐẠT 12/12.** Thử phá 13 chỗ, ở các tiêu chí 2–8 (cờ WebRTC, trang đầu,
  Preferences, DoH, kiểm sau khi mở, chuẩn hoá profile, policy, lệch đồng hồ Kiot, UsedIps, IP máy, thử lại): chỗ nào
  test cũng đỏ. Đã hoàn nguyên, phiên chính kiểm lại file khớp bản sao lưu.
- **Còn lại**: user chạy smoke test Brave thật. Đặt biến `SELLER_SMOKE_PROXY`, kiểm WebRTC bằng tay trên
  `browserleaks.com/webrtc`.

### GĐ5a: exe ShopeeUpload bản đầu (2026-11-18). XONG, chưa commit

- **Code:**
  - `workspace/src/Shopee.Upload/**` (WPF, chỉ tham chiếu Core, chưa thêm vào `.sln`);
  - `workspace/tests/Shopee.Upload.Tests/**`;
  - icon `workspace/assets/upload-icon.{png,ico}` (thêm `RenderUploadIcon` vào `IconGenerator.cs`).
- **Core sửa thêm** (chỉ trong `MassUpload/Seller/`):
  - `StaticProxyParser`: câu lỗi không chứa input; từ chối dạng gõ ngược thứ tự; `@` trong user/pass.
  - `[JsonExtensionData]` ở mọi lớp cấu hình. `RetiredIds`.
  - `Validate`: profile phải là đường dẫn tuyệt đối; profile lồng nhau coi như trùng; chặn thư mục User Data của trình
    duyệt cá nhân.
  - `SellerBrowserSession.CloseAsync` cho đóng lại khi lần trước thất bại.
- **Test:** Upload.Tests 55 pass; Core.Tests 1470 pass / 1 skip.
- **Quy trình:** 4 vòng thợ, 2 nghiệm thu, 2 phản biện. Các lỗi VỪA đã sửa:
  - lộ mật khẩu proxy khi nhập sai dạng;
  - nút Mở Brave bỏ qua Validate (trùng profile, phạm "mỗi shop một IP");
  - file có Id trùng làm app chết lúc mở (lỗi do vòng 3 sinh ra).
- **Lưu ý:** `seller-accounts.json` lưu key Kiot và mật khẩu proxy dạng chữ thường, không mã hoá.
- **Còn biết, chấp nhận:**
  - `myuser:12345:proxy.vn:8080` vẫn đọc thành host=`myuser`, cổng=`12345`: số đó có thể hiện ra log. Proxy vẫn sai nên
    không kết nối được, không đi IP máy.
  - Mật khẩu dạng URL có `%xx` bị giải mã (có từ GĐ4).
  - Khởi động lỗi thì tự thoát; bấm X hai lần không hỏi lại. Hai đường này chưa có test tự động.

### GĐ5b: tự đăng nhập Shopee seller (2026-11-18). XONG, chưa commit, chưa chạy thật với shop thật

- **Code:**
  - `MassUpload/Seller/Login/*`: chép và chỉnh từ app check đơn;
  - `SellerCdp.cs`;
  - chế độ `Login` trong launcher / gate / `CheckMain`;
  - 4 trường đăng nhập trong `SellerAccount`;
  - nút "Mở + đăng nhập Shopee";
  - nút con mắt `RevealPasswordBox`.
- **Test:** Upload.Tests 69; Core.Tests 1578 pass / 2 skip (smoke Brave thật).
- **Quy trình:** 3 vòng thợ, 1 nghiệm thu, 2 phản biện. Cả hai phản biện đều đo trên Brave thật, dùng profile tạm và
  proxy giả. Lỗi đã sửa:
  - mật khẩu gõ nhầm sang ô tài khoản khi trang vẽ lại ô;
  - alert có sẵn từ trước bị coi là sai mật khẩu;
  - trang 502 / bảo trì bị coi là đã đăng nhập;
  - cookie giữ chỗ `-` bị tính là phiên, dẫn tới tải lại trang xác minh làm mất mã user đang gõ;
  - huỷ bị treo 30 s;
  - URL có query lọt vào log.
- **Nhận biết đã đăng nhập** cần đủ ba điều kiện:
  - cookie `SPC_ST` / `SPC_EC` hợp lệ (theo `ShopeeAuth.IsSessionCookie`);
  - menu Seller Centre `a[href^='/portal/']` đang hiện;
  - các điều kiện cũ.
- **Chưa chắc, cần HTML thật:** trang xác minh, trang captcha của banhang, trang chọn shop / onboarding sau khi đăng
  nhập (nếu có).
- **Đã biết, chấp nhận:**
  - Cổng CDP còn mở trên loopback tới khi đóng Brave; UI có nhắc.
  - Ở chế độ Login, `navigator.webdriver = true` (sổ P-20261118-16).

### GĐ5c: nhập shop từ BigSeller + nhập mật khẩu từ Excel (2026-11-18). XONG, chưa commit

- **Code:** `workspace/src/Shopee.Upload/Import/*`, hai lệnh `ImportShops` / `ImportPasswords` trong `MainViewModel`.
  Không sửa Core.
- **Test:** Upload.Tests 126.
- **Quy trình:** 3 vòng thợ, 1 nghiệm thu, 1 phản biện.
- **Luật khớp:**
  - **Nhập shop:**
    - khoá trùng là (TK BigSeller, Sheet) theo `ImportText.Key`;
    - trùng tên với `Label` / `ShopeeLogin` của tài khoản đã có thì xếp vào "Có thể đã có", không thêm;
    - nhãn TK BigSeller rỗng thì hiện `TK BigSeller N (6 ký tự Id)`.
  - **Nhập mật khẩu:**
    - chỉ đọc 4 cột: ACC / Pass / mail / pass Mail;
    - khớp theo `ShopeeLogin` trước, rồi tới `Label`;
    - khớp qua Label mà tài khoản Shopee trên form khác file thì bỏ qua;
    - ACC trùng, ô lỗi Excel, ô chỉ có khoảng trắng: bỏ dòng;
    - ô trống trong file không xoá dữ liệu trên form;
    - ưu tiên sheet đang hiện.
- Chỉ điền vào form; user bấm Lưu mới ghi file. Không ghi `bigseller.json`.
- **Sửa kèm:** `SecretText.Mask` với bí mật ≤ 4 ký tự chỉ hiện "(đã nhập)".
- **Chưa làm:** tick chọn từng shop trong bảng xem trước.

### Deploy Hub GĐ1 + GĐ1b (2026-11-18 18:31)

- Chỉ thay `Shopee.Hub.Web.dll`. Các DLL khác và `app.css` trên VPS đã khớp HEAD; `app.css` chỉ khác kiểu xuống dòng.
- Bản cũ sao lưu ở `/opt/shopee-hub-backups/Shopee.Hub.Web.dll.20261118-183139` và
  `/opt/shopee-hub-backups/shopee-hub.env.20261118-183139`.
- `/etc/shopee-hub.env` thêm `HUB_PUBLIC_BASE_URL=https://api.schedra.net` và `Hub__Media__MaxTotalMb=5000`. Ổ VPS còn
  trống 36G.
- Kiểm thật:
  - health ok;
  - `PUT /api/media` → URL `https://api.schedra.net/api/media/…`; tải công khai được 200 `image/jpeg`; `DELETE` 200;
  - `by-items` 200.
- Lưu ý: token client thật nằm trong `hub.db` (`settings.api.token`). Biến `HUB_API_TOKEN` trong env chỉ dùng để khởi
  tạo lần đầu và đã cũ.
- **Còn GĐ0b:** cần một lần upload thật lên Shopee bằng file có ảnh trỏ về `api.schedra.net`.

### GĐ5d: proxy tĩnh dùng chung (2026-11-18). XONG, chưa commit

- **Đã làm:**
  - `KiotProxySettings.Static`. Ưu tiên Kiot rồi mới tới tĩnh.
  - Parser nhận dạng tab / khoảng trắng.
  - Cảnh báo khi nhiều shop đi chung một IP tĩnh.
  - UI hiện dòng "Đang dùng".
- **Phản biện bắt lỗi NẶNG (có từ GĐ4):** host chứa ký tự vô hình hoặc chữ số toàn khổ làm Brave lặng lẽ đi IP máy. Đã
  sửa 4 lớp:
  - parser chỉ nhận host ASCII theo `ProxyHostRules`;
  - `SellerBrowserArgs.Build` chặn chốt cuối;
  - `ExitIpVerifier` so `IdnHost` với host đưa cho Brave (`BadProxyHost`);
  - kiểm host do Kiot trả về.

  Đã chạy lại trên Brave headless với proxy giả: chuỗi lỗi bị chặn trước khi mở Brave.
- **Test:** Upload 133; Core 1640 pass / 2 skip.

### GĐ8: xuất file xlsx từ Hub (2026-11-18). XONG, chưa commit, chưa chạy thật với shop thật

- **Code:**
  - Core `MassUpload/Export/*`;
  - `UploadStore` lên schema v3: bảng `export_batch` / `batch_image`, cột `expires_at` và `template_shop_id`;
  - app: `MainViewModel.Export.cs`, `Services/ExportService.cs`, `UploadFeatures.ShowBrowserFeatures = false`.
- **Test:** Upload 147; Core 1681 pass / 2 skip.
- **Quy trình:** 3 vòng thợ, 1 nghiệm thu, 1 phản biện.
  - Phản biện bắt lỗi NẶNG: ảnh dùng lại giữa các lượt sắp hết hạn trên Hub, nhưng app vẫn báo "7 ngày".
  - Đã sửa: mỗi lượt làm mới các ảnh (kể cả bảng size) còn hạn dưới 6 ngày, và hiện **hạn thật của lượt**.
- **Luật ảnh theo lượt:**
  - chỉ lượt `running` / `done` chưa xoá mới giữ ảnh;
  - chờ ảnh tối đa 3 phút kể từ lần cuối có ảnh xong;
  - Hub hết chỗ thì dừng lượt;
  - có nút "Làm lại ảnh lỗi".
- **Kiểm bằng Excel COM:** mở, sửa, lưu, đọc lại đều được. Excel bỏ 2 dấu xuống dòng cuối ở 30 ô ghi chú dòng 6. **Chưa
  biết Shopee có nhận file đã lưu qua Excel không** → user thử thật (cũng là GĐ0b).

### Thử thật 2026-11-19: mã phân loại + ảnh từ Hub (GĐ0b)

- File `Downloads\Shopee_mass_upload_TEST_ma_phan_loai.xlsx`:
  - 1 SP chân váy, mẫu nâng cao 100017;
  - phân loại ghi bằng **mã**: `101054` / `6258`…, `101056` / `9845`…; riêng `Nâu tây` để chữ;
  - bảng size là ảnh trên `api.schedra.net`.
- Kết quả user chụp:
  - Shopee nhận file;
  - nhóm `101054` hiện là "Màu sắc", mã màu hiện đúng tên chuẩn (Đen, Trắng, Trắng kem, Hồng dâu, Đỏ đô, Xám khói, Nâu nhạt);
  - `Nâu tây` giữ nguyên chữ;
  - **ảnh bảng size từ Hub hiện đúng**, tức Shopee kéo được ảnh từ `api.schedra.net` ⇒ **GĐ0b đạt**.
- Kết luận: cột phân loại nhận **cả mã chuẩn lẫn chữ**; có thể trộn mã và chữ trong cùng một nhóm.

### GĐ8b: phân loại khớp danh sách chuẩn thì ghi bằng mã (user chốt 2026-11-19)

1. **Dữ liệu chuẩn:** nhúng `MassUpload/VariationStandard.json`, lấy từ trang "Danh sách liên kết Ngành hàng – Phân loại
   hàng" user gửi (ngành Thời Trang Nữ):
   - Màu sắc `101054`;
   - Size `101056`, gồm các nhóm phụ US / Inch / EU / Tuổi / Quốc Tế / cm / mm;
   - Giới tính `101270`.

   **Chỉ áp cho SP thuộc ngành cấp 1 100017.** Ngành khác giữ chữ như cũ, cho tới khi có danh sách của ngành đó.
2. **Luật đổi:**
   - Tên nhóm phân loại khớp đúng tên nhóm chuẩn ("Màu sắc", "Size", "Giới tính"; không phân biệt hoa thường, NFC, trim,
     gộp khoảng trắng) thì ghi **mã nhóm**.
   - Từng giá trị trong nhóm đó khớp đúng tên chuẩn thì ghi **mã giá trị**. Không khớp thì giữ nguyên chữ. Shopee nhận trộn
     mã và chữ (đã thử thật).
   - Tên **trùng ở nhiều nhóm phụ** (ví dụ "16", "18", "20" có ở cả US lẫn EU) thì **giữ chữ**, không đoán.
   - Không khớp gần đúng ("Dài váy 90cm" không thành "90 cm").
   - Tên nhóm không khớp nhóm chuẩn thì giữ chữ cả nhóm.
   - Tên nhóm khớp nhưng **không giá trị nào** trong nhóm ra mã thì **giữ chữ cả tên nhóm** (vd "Màu sắc" + "TRẮNG (3lớp)
     SẴN"… → F = "Màu sắc", không ghi `101054`). Chỉ ghi mã nhóm khi có **ít nhất 1** giá trị ra mã, giống ca đã thử thật
     (tổ hợp "mã nhóm + toàn chữ" chưa thử trên Shopee). Chốt 2026-11-19.
   - Sau khi đổi, các giá trị trong nhóm phải vẫn khác nhau. Hai chữ khác nhau mà cùng ra một mã thì giữ chữ cả hai.
3. **Báo cáo:** mỗi SP ghi "phân loại chuẩn: x/y giá trị đổi sang mã".

### GĐ9: ảnh gốc nằm trên Hub, Harvest đẩy lên lúc cào (user chốt 2026-11-19)

**Vì sao:** 3–5 nghìn SP mà shop nào cũng tải lại ảnh từ CDN Shopee thì gọi Shopee quá nhiều. User chốt:
- **app Harvest tải ảnh gốc ngay lúc cào**, tận dụng 1–2 phút nghỉ giữa các SP, rồi đẩy lên Hub;
- app xuất file **không gọi Shopee nữa**.

**Luồng:**
1. **Harvest** (sau khi đã đẩy JSON SP lên Hub):
   - lấy danh sách ảnh cần: ảnh SP theo thứ tự (tối đa 12) + ảnh từng lựa chọn phân loại nhóm 1;
   - hỏi Hub những ảnh nào **chưa có**;
   - tải phần còn thiếu từ CDN **trong trình duyệt**, cùng đường mạng đang cào;
   - đẩy lên Hub.

   Làm trong lúc nghỉ, không kéo dài thời gian mỗi SP. Lỗi tải hay đẩy thì ghi lại, lượt sau làm tiếp. Không chặn việc cào.
2. **Hub — kho ảnh gốc** (khác kho ảnh tạm công khai):
   - khoá theo **mã ảnh Shopee** (`vn-11134207-…`), lưu nguyên bytes;
   - kiểm magic JPEG / PNG / WebP, trần cỡ mỗi ảnh;
   - route:
     - `POST /api/source-images/missing` {ids} → các id chưa có;
     - `PUT /api/source-images/{id}` (idempotent; id đã có thì 200 và không ghi lại);
     - `HEAD` / `GET /api/source-images/{id}`.
   - **Không công khai:** cần X-Api-Token. Trần tổng dung lượng và đĩa trống tối thiểu như kho ảnh tạm. Quá trần thì từ
     chối ghi (507), không tự xoá.
3. **ĐỔI 2026-11-19 (user chốt): ảnh đổi MD5 được tạo ĐỘNG, chỉ khi Shopee đến lấy ảnh.**
   - Link dạng `GET /api/v/<token>.<ext>`, **công khai**, không cần token API. `<token>` mang id ảnh + shopKey, có **chữ
     ký HMAC bằng khoá bí mật của Hub**, để không ai tự tạo link cho id hay shop tuỳ ý.
   - Khi Shopee gọi: Hub kiểm chữ ký → đọc ảnh gốc → đổi MD5 theo (shop, id), tất định → trả bytes. Có
     `Cache-Control: public, max-age=…, immutable`, ETag, hỗ trợ `HEAD`.
     - Ảnh gốc không có → 404.
     - Chữ ký sai → 404, không lộ lý do.
   - **Không lưu file bản đổi MD5, không hạn 7 ngày, không chỉ mục (shop, id).** Link sống chừng nào ảnh gốc còn.
   - `POST /api/source-images/links` (X-Api-Token) {shopKey, ids} → mỗi id trả {url} hoặc `missing`. Chỉ tính link và
     kiểm ảnh gốc có hay không.
   - Thuật toán đổi MD5: giống `ImageMd5Changer` (chép sang Hub). Không bắt buộc khớp byte với client nữa, nhưng giữ khớp
     để có một cách duy nhất.
   - Khoá ký: Hub tự sinh một lần, lưu bền (settings `hub.db` hoặc file trong `HUB_DATA_DIR`). Mất khoá thì mọi link cũ
     hỏng ⇒ không bao giờ tự xoay khoá.
   - Hệ quả cho app: bỏ ảnh tạm theo lượt **cho ảnh SP**. Ảnh bảng size vẫn dùng kho tạm như cũ, hoặc đưa vào kho gốc với
     một id riêng — chốt khi làm phần app.
   - Hộp xác nhận "Xoá ảnh gốc Harvest" phải cảnh báo: **file đã xuất mà chưa đẩy lên Shopee sẽ hỏng ảnh.**

   (Bản cũ, đã bỏ: tạo sẵn lúc xuất, `POST /api/source-images/variants`)
   {shopKey, ids} → mỗi id trả {url, path, expiresAt} trong **kho ảnh tạm công khai** hiện có (hạn 7 ngày).
   - Thuật toán đổi MD5 **giống hệt** `ImageMd5Changer` (HMAC theo shop + ảnh, muối v1). Chép code sang Hub; test so bytes
     với bản phía client.
   - Ảnh chưa có trong kho gốc thì trả `missing`.
   - Cùng (shop, id) gọi lại khi bản cũ còn hạn > N ngày thì trả lại bản cũ (theo tham số `minRemainingDays`), không thì
     tạo bản mới.
4. **App Upload (GĐ8):** bước ảnh của lượt xuất gọi `variants` thay vì `ImagePrepWorker` tải CDN.
   - URL / path ghi vào `upload.db` theo `batchId` như cũ, để nút "Xoá ảnh tạm của lượt" vẫn chạy (xoá bản tạm công
     khai, **không** xoá ảnh gốc).
   - Ảnh `missing` trên Hub: dùng đường cũ (tải CDN bằng IP máy) làm dự phòng, ghi rõ số ảnh phải tải CDN trong báo cáo.
     Hoặc bỏ SP, nếu user tắt dự phòng; mặc định bật.
   - Ảnh bảng size vẫn đi đường cũ (file trên máy → kho tạm).
   - **shopKey = `SellerAccount.ImageKey`** (chuỗi ngẫu nhiên 128-bit, sinh một lần, lưu trong `seller-accounts.json`, không đổi),
     dùng cho cả đổi MD5 đường CDN lẫn `links` của Hub. Trước đó shopKey là `seller-N`, chỉ duy nhất trên một máy: hai máy hoặc
     tạo lại tài khoản thì hai shop khác nhau ra cùng MD5 / cùng URL. **Đổi shopKey nghĩa là MD5 của các lượt sau khác các lượt
     trước** — không sao, vì file cũ đã đẩy lên Shopee rồi. Tài khoản cũ chưa có khoá: app sinh lúc mở và lưu ngay vào file
     (chỉ thêm trường đó). Chốt 2026-11-19.
5. **Thứ tự làm:** Hub (2, 3) + DTO / route dùng chung → deploy → app Upload (4) → Harvest (1).
   - Phần Harvest do phiên Harvest phụ trách code, giao theo hợp đồng API ở trên.
   - Kho ảnh gốc là **dữ liệu lâu dài**. Quy định xoá (ví dụ theo SP không còn trên Hub) chốt sau.

6. **Quản lý dung lượng trong app Upload** (user yêu cầu 2026-11-19):
   - **Hub:** `GET /api/source-images/stats` trả về:
     - ổ đĩa Hub: tổng, còn trống;
     - kho ảnh gốc: số ảnh, tổng dung lượng, trần;
     - kho ảnh tạm: số file, tổng dung lượng, trần.
   - **Hub:** `DELETE /api/source-images` xoá **toàn bộ** ảnh gốc do Harvest đẩy lên.
     - Bắt buộc body `{confirm:"XOA-HET-ANH-GOC"}`, để không xoá nhầm.
     - Xoá cả chỉ mục bản đổi MD5 trỏ tới ảnh gốc. Các bản tạm công khai đang dùng không xoá, để file đã xuất còn đẩy
       lên được; chúng tự hết hạn.
     - Trả về số ảnh đã xoá, số ảnh còn lại (phải bằng 0) và dung lượng đã giải phóng.
   - **App:** một mục "Dung lượng Hub":
     - hiện các số trên, có nút Làm mới;
     - nút **"Xoá ảnh gốc Harvest trên Hub"**: hộp xác nhận nêu rõ số ảnh và dung lượng sẽ xoá, và rằng SP sau đó phải cào
       lại ảnh, nếu không lúc xuất sẽ tải từ CDN;
     - xoá xong app gọi lại stats và **báo xác nhận "Hub còn 0 ảnh gốc"**. Nếu chưa về 0 thì báo rõ còn bao nhiêu.

7. **Chốt sau phản biện GĐ9 Hub (2026-11-19):**
   - PUT từ chối WebP và ảnh hỏng cấu trúc. Bản đang giữ không dùng được thì bản mới được thay vào. Có DELETE theo id.
   - Token **mã hoá tất định (SIV)**, chứa thêm dấu vân tay nội dung ảnh ⇒ ảnh đổi thì URL đổi, không lộ mã ảnh gốc hay
     shopKey.
   - Rate limit dạng token bucket, cho burst lớn, có log khi chặn.
   - Nghi ngờ (để sau): đoạn COM / tEXt 64 ký tự hex mà bước đổi MD5 chèn vào có thể là dấu vân tay chung giữa các shop,
     nếu Shopee không xoá metadata.

8. **Deploy Hub GĐ9: 2026-11-19 14:09.**
   - Backup: `/opt/shopee-hub-backups/Shopee.Hub.Web.dll.20261119-140943`.
   - Khoá ký sinh lần đầu.
   - Thử thật:
     - PUT 1 ảnh CDN thật, `missing` đúng;
     - `links` cho 2 shop ra 2 URL mã hoá khác nhau;
     - GET qua Cloudflare: 200 `image/jpeg`, `immutable`; MD5 shop A ≠ shop B ≠ ảnh gốc; cùng shop gọi lại ra cùng MD5;
     - sửa token → 404, thêm query → 404;
     - đã xoá ảnh thử.
   - Test: Hub 437, Core 1699.

**Dung lượng:** khoảng 1–1,5 MB/SP ⇒ 5.000 SP ≈ 5–7 GB. VPS còn trống 36 GB. Trần mặc định cho kho gốc 15 GB, chỉnh qua
`Hub:SourceImages:MaxTotalMb`.

### GĐ10: Extension đồng bộ SP từ Seller Centre về app, qua Hub (user yêu cầu 2026-11-20). CHỜ dữ liệu mạng

**Mục đích:**
- Biết SP nào trong shop ứng với SP nguồn nào: SKU sản phẩm = SKU `B#####` của file Excel nguồn (đổi 2026-11-20, xem "Khoá nối SP"
  bên dưới); itemId mới là mã Shopee cấp trong shop, ví dụ
  `…/portal/product/unpublished/1119166713`.
- Biết trạng thái từng SP.
- Dùng để **chống xuất trùng**, và để xem trong app như các tab của Shopee. Chỉ xem, không sửa.

**User chốt:**
- extension cài ở **Brave/Chrome user đang dùng**;
- dữ liệu **đẩy lên Hub**, app đọc từ Hub.

**Luồng:**
1. User đang ở `banhang.shopee.vn` của một shop, bấm nút **"Đồng bộ"** (popup extension hoặc nút chèn vào trang).
2. Extension mở "Tất Cả Sản Phẩm" (`/portal/product/list/live/all`) và đi qua các tab trạng thái: Đang hoạt động / Vi phạm /
   Chưa đăng (Bản nháp) / Đã ẩn…
   - Ưu tiên đọc dữ liệu từ **API mà chính trang gọi** (bắt response như `pdp-hook` của Harvest, hoặc gọi lại cùng API
     bằng cookie của trang, có phân trang). Không cào DOM nếu tránh được.
   - Lấy **shop_id + tên shop** của shop đang mở.
3. Mỗi SP gửi lên Hub: `shop_id`, tên shop, itemId mới, tên SP, **SKU sản phẩm (parent_sku)**, trạng thái, số phân loại,
   giá thấp–cao, ảnh bìa, thời gian tạo/sửa. Đồng bộ kiểu **ảnh chụp đầy đủ theo shop**: lần sau thay toàn bộ, SP không
   còn thì đánh dấu đã mất.
4. **Hub:** bảng `seller_shop_products` (shop_id, item_id, …) + route đẩy (có token) / đọc theo shop / danh sách shop
   đã đồng bộ, kèm thời điểm.
5. **App Upload:**
   - Mỗi shop gắn `shop_id`, tự khớp lần đầu theo tên shop.
   - Màn **"SP trên Shopee"** có các tab trạng thái như Shopee, cột itemId gốc (SKU) ↔ itemId mới ↔ trạng thái ↔ link mở
     trang sửa.
   - **Chống trùng:** lúc xuất, SP có itemId gốc trùng SKU của SP đã có trên shop (mọi trạng thái, kể cả Bản nháp) thì bỏ
     qua, báo "đã có trên Shopee (id …, trạng thái …)". Có ô "xuất cả SP đã có".
   - Kết hợp với sổ "đã đẩy" của app cho phần chưa đồng bộ kịp.
   - **Chốt vòng sửa 2026-11-20** (sau nghiệm thu vòng 1):
     - **Sổ `exported_sku`** trong `upload.db` v6, gồm (shop_key = `ImageKey`, sku, itemId gốc, lượt, giờ xuất). Chỉ ghi khi lượt
       xuất xong hẳn.
     - **Luật chống trùng dựa vào sổ:**
       - SKU không có trên Hub nhưng đã xuất **sau** lần đồng bộ cuối thì coi là đã có.
       - Đã xuất **trước** lần đồng bộ cuối thì cho xuất lại.
       - Không biết lần đồng bộ cuối thì mọi SKU trong sổ đều coi là đã có.
       - Tick "xuất cả SP đã có" thì bỏ qua luật này.
     - **SP gone** (không còn ở tab đã quét, có thể đang Vi phạm / Đã ẩn) vẫn coi là đã có. Lúc đó báo user tick "xuất cả" nếu
       chắc SP đã bị xoá.
     - **SKU** so sánh bỏ qua hoa thường và khoảng trắng đầu/cuối ở mọi chỗ, vì shop thật có SKU dạng `N00xx`, không chỉ
       `B#####`.
     - **Thời gian tạo/sửa** đọc theo tên trường đoán, không có thì null.
     - Tự gắn `shop_id` tối đa 1 lần cho mỗi shop trong mỗi phiên chạy app.
   - **Chốt vòng sửa 3 (2026-11-20, sau phản biện). Mục này thay luật sổ ở trên:**
     - **Sổ luôn chặn.** Không còn so với lần đồng bộ cuối; `last_sync_at` không dùng cho luật chặn nào nữa. Muốn gỡ chặn
       một lượt thì bấm nút "Lượt này không đẩy lên Shopee": app hỏi xác nhận kèm số SKU, rồi xoá dòng sổ của lượt đó. Sổ chỉ
       ghi sau khi lượt đã được chốt xong.
     - **Tra sổ và tra Hub đều dùng cả SKU lẫn itemId gốc**, để bắt SP do bản app cũ xuất (bản cũ ghi `parent_sku` =
       itemId gốc). Sổ có thêm cột `shopee_shop_id`. Khi tra, lấy theo shop_id hoặc theo khoá của mọi tài khoản đang gắn cùng
       shop đó.
     - **Shop chưa gắn shop_id** thì dùng shop_id ở ô D2 của file mẫu. D2 khác shop_id đang gắn thì dừng lại và hỏi xác
       nhận, mặc định là dừng.
     - **Lượt đồng bộ chưa chốt** (`Synced:false`): SP Hub đã có vẫn tính là đã có.
     - **Ô "Xuất cả SP đã có":** tự bỏ tick sau mỗi lần bấm Xuất và khi đổi shop. Trước khi xuất, app đếm số SP sẽ bị trùng
       và hỏi xác nhận kèm con số, mặc định là Không.
     - **File Excel nguồn:** có dòng tiêu đề mà không có cột "SKU" thì dừng lượt. Chỉ lấy cột D khi sheet không có dòng tiêu
       đề.
     - **Extension chỉ chốt lượt khi đọc đủ:**
       - so `total` với số SP khác nhau;
       - bản nháp đọc tới khi gặp trang ngắn;
       - live trả trang rỗng mà vẫn còn cursor / total thì báo lỗi;
       - hơn 5% SP không có SKU thì không chốt;
       - đọc thiếu thì tự thử lại 1 lần;
       - gọi lại `shop_info` ở cuối lượt, shop_id khác lúc đầu thì huỷ lượt.
   - **Chốt vòng sửa 4–5 (2026-11-20, sau nghiệm thu vòng 3 và phản biện vòng 2):**
     - **Chưa chống trùng được thì hỏi trước khi xuất:**
       - shop chưa gắn shop_id và file mẫu không có D2, hoặc Hub báo shop chưa chốt lượt đồng bộ nào: hỏi, mặc định Không;
       - lần đồng bộ cuối đã quá 24 giờ: hỏi, mặc định Có, có ghi tuổi của lần đồng bộ;
       - tick "xuất cả" thì bỏ qua câu hỏi này.
     - **Gỡ chặn một lượt:** xem trước số SKU đã thấy trên Shopee, số SKU còn nằm ở lượt khác và số SKU THỰC SỰ được mở chặn.
       Shop chưa đồng bộ lại kể từ khi xuất lượt đó thì cảnh báo đậm.
     - **Sổ ghi trước khi move file.** Lỗi ở bất kỳ bước nào thì xoá cả file lẫn dòng sổ của lượt.
     - **Nâng lên v6 dựng sổ từ các lượt `done` cũ:** sku = itemId gốc, shop_id để trống. Máy user dựng được 6 dòng từ
       2 lượt.
     - **Extension:**
       - ngưỡng tính theo max(5 SP, 5%);
       - chỉ SP thiếu hẳn khoá SKU mới tính là dấu hiệu Shopee đổi tên trường; SKU rỗng vẫn gửi lên;
       - mọi dòng mất id thì không chốt lượt;
       - bản nháp tự lấy cỡ trang theo số SP thật của trang đầu.
     - **Hub:**
       - upsert giữ SKU đã biết (`COALESCE`);
       - thêm migration 7 (bổ sung cột, dựng lại index) để chịu được DB dev cũ.
   - **Deploy Hub GĐ10: 2026-11-20 11:25.**
     - Chỉ thay `Shopee.Hub.Web.dll`, mọi DLL khác khớp với VPS. Backup ở `/opt/shopee-hub-backups/`:
       - DLL cũ: `Shopee.Hub.Web.dll.20261120-112459`;
       - Postgres: `shopee-pg.20261120-112459.dump` (`pg_dump -Fc`).
     - Kiểm sau khi deploy:
       - schema lên 7, có đủ 3 bảng `seller_shop*`, index `upper(btrim(parent_sku))`;
       - `GET /api/seller-shops` trả 200 khi có token, 401 khi không có token;
       - `by-sku` trả 200 `synced:false`;
       - `/health` gọi qua Cloudflare trả 200.
   - **Cài app 2026-11-20 11:26.**
     - Backup thư mục cài cũ: `%LOCALAPPDATA%\Programs\ShopeeUpload.bak-20261120-112652`.
     - Backup `upload.db` v5: `%APPDATA%\ShopeeBackend\Workspace\upload\upload.db.v5-20261120-112652`.
     - App mở được, `upload.db` lên v6, sổ có 6 dòng.
     - **Chưa thử extension trên Seller Centre thật.**
6. Extension không sửa gì trên Shopee, chỉ đọc. Không lưu cookie hay token Shopee lên Hub.

**Dữ liệu user gửi 2026-11-20:**
- **Đang hoạt động:**
  - `GET /api/v3/opt/mpsku/list/v2/search_product_list?SPC_CDS=<cookie SPC_CDS>&SPC_CDS_VER=2&page_size=12&list_type=live_all&request_attribute=&operation_sort_by=recommend_v2&need_ads=true`
  - phân trang bằng `data.page_info.cursor` (rỗng = hết) và `total`;
  - shop thử chưa có SP nào nên **chưa biết dạng `products`**. Giả định giống bản nháp, phải đọc phòng thủ và log khi
    thiếu trường.
- **Bản nháp:**
  - `GET /api/v3/mpsku/list/v2/get_draft_product_list?SPC_CDS=…&SPC_CDS_VER=2&page_number=1&page_size=20&qc_status=all`
  - phân trang theo `page_number` + `data.page_info.total`;
  - `data.products[]` có:
    - `id` (itemId mới), `name`, `cover_image`, `parent_sku` (= itemId gốc);
    - `price_detail.price_min/max`, `stock_detail.total_seller_stock`;
    - `std_tier_variation_list[]`: nhóm `id` (101054 / 101056 / 0 = tự đặt), `custom_value`, `value_list[]{id, custom_value, image_id}`;
    - `qc_score`, `validation_flag`.
- Header của request: `caller-source: local_pc`, `locale: vi`, `sc-fe-ver`, `sc-fe-session` (trang tự sinh). Extension gọi
  **cùng origin** từ content script / page world để có cookie của trang, kèm các header trang đang gửi nếu lấy được.
- **Định danh shop (đổi 2026-11-20, user gửi API `shop_info`):**
  - `GET /api/selleraccount/shop_info/?SPC_CDS=…&SPC_CDS_VER=2` → `{"code":0,"data":{"shop_id":214522044,"name":"ngxuanmui",…}}`;
  - ⇒ **khoá shop = `shop_id`** (bigint; cũng là ô D2 của file mẫu). Extension gọi `shop_info` ĐẦU TIÊN; lỗi / thiếu `shop_id` thì
    dừng, không đồng bộ. Gửi lên Hub cả `shop_id` lẫn `name`; cookie `SPC_U` (user id, khác shop_id) gửi kèm nếu có, chỉ để tham khảo;
  - App: mỗi shop lưu `ShopeeShopId` (có thể null). Chưa có thì gợi ý theo `name` trên Hub khớp `ShopeeLogin` / nhãn (không phân biệt
    hoa thường): khớp đúng 1 shop thì tự điền + báo; nhiều / không khớp thì user chọn trong danh sách shop đã đồng bộ. Mẫu có D2 khác
    `ShopeeShopId` → cảnh báo, không chặn.
- **Khoá nối SP (đổi 2026-11-20):** SKU `B#####` của **file Excel nguồn** (cột tiêu đề "SKU", không có thì cột D), không còn là itemId
  gốc. Cùng một SP thì SKU giống nhau ở mọi shop ⇒ chống trùng luôn so **trong một shop**: khoá nghiệp vụ `(shop_id, parent_sku)`.
  - File xuất: cột SKU sản phẩm (`ps_sku_parent_short`) và mã gom phân loại (`et_title_variation_integration_no`) = SKU Excel.
  - Nguồn: dòng có link mà thiếu SKU → không xuất, báo dòng; hai dòng cùng SKU khác itemId → không xuất cả hai; cùng itemId khác SKU →
    giữ dòng đầu + cảnh báo.
  - Hub giữ khoá bảng `(shop_id, item_id)`: shop có ≥ 2 SP cùng `parent_sku` (đẩy trùng từ trước) vẫn lưu đủ; `products` / `by-sku`
    trả đủ; app tô đỏ + lọc "Chỉ SKU trùng"; chống trùng coi SKU đó là "đã có".
- **Phát hiện:** Shopee tự gắn chữ phân loại khớp danh sách chuẩn vào mã (`std_tier_variation_list`). Chữ ngoài danh sách
  thì `id = 0`.
- **Chưa có:** `list_type` của các tab Vi phạm / Chờ duyệt / Đã ẩn. Bản đầu đồng bộ `live_all` + bản nháp, các tab kia làm
  sau khi có URL.
- **Bảo mật:** user lỡ dán cookie phiên vào chat ⇒ đã khuyên đăng xuất / đăng nhập lại. Extension **không bao giờ** gửi
  cookie hay header phiên lên Hub.

### GĐ8d: Xuất kèm "dữ liệu đã sửa" từ Excel, ra luôn file cuối (user chốt 2026-11-20)

File Excel nguồn (kiểu "Sản phẩm shopee resell", trước dùng cho BigSeller) có sẵn các cột:
`link sp | giá gốc | giá bán (giá gốc +150k) | SKU | ID sản phẩm gốc | Tên sp | Tên sp đã sửa | Mô tả sản phẩm`.

Khi xuất, app dùng các cột này để ghi đè dữ liệu cào, nên file ra là bản cuối, không phải sửa tay thêm.

1. **Nguồn dữ liệu đã sửa:** mặc định là **chính file Excel nguồn**, cùng sheet và cùng dòng. Có ô "File dữ liệu đã sửa" để chọn
   file khác nếu cần; khi đó khớp theo **SKU**, không có SKU thì theo ID SP gốc.
2. **Tìm cột theo tên tiêu đề**, không phân biệt hoa thường, dấu, khoảng trắng:
   - "Tên sp đã sửa": ghi đè **tên**;
   - "Mô tả sản phẩm": ghi đè **mô tả**;
   - "giá bán…" và "giá gốc": dùng cho **giá**.

   Thiếu cột nào thì phần đó dùng dữ liệu cào, kèm cảnh báo một lần cho cả lượt.
3. **Giá:**
   - Có cả giá bán và giá gốc: **chênh = giá bán − giá gốc**, cộng vào giá gốc của **từng phân loại** (lấy từ dữ liệu cào),
     để giữ đúng chênh lệch giữa các phân loại của shop gốc (user chốt).
   - Chỉ có giá bán: mọi phân loại lấy giá bán.
   - Ô giá rỗng hoặc sai: dùng giá cào, kèm cảnh báo.
   - Kẹp vào giới hạn của mẫu (1.000–120.000.000), có cảnh báo.
4. **Tên / mô tả:**
   - Ô rỗng thì dùng dữ liệu cào.
   - Áp luật làm sạch và cắt giới hạn như hiện tại (tên 10–120, mô tả 100–3000; mô tả ngắn thì ghép thêm như cũ). Có cảnh báo
     cắt.
5. **Báo cáo:** mỗi lượt ghi số SP đã dùng tên / mô tả / giá từ Excel, và số SP rơi về dữ liệu cào.
6. **Làm sau GĐ10**, vì cùng đụng `ExportSourceReader` / exporter.
7. **Chốt 2026-11-25** (GĐ10/10b/14 đã commit `6d0c04f`; user duyệt làm GĐ8d):
   - User sửa thẳng trong **file Excel nguồn**, trên sheet theo tên shop (ô Sheet của tài khoản), ở đúng dòng của SP.
     Lượt này chỉ đọc nguồn đó; **chưa làm** ô "File dữ liệu đã sửa" chọn file khác (đợi khi user cần).
   - Đọc cùng một bản byte và cùng lần đọc sheet với `ExportSourceReader` (link, SKU), để dòng sửa luôn là dòng của SP đó.
   - Ô giá có thể là số, hoặc chữ kiểu `200.000`, `200,000`, `200.000đ`, `200k`; đọc theo kiểu VN. Đọc không chắc chắn thì coi là sai:
     dùng giá cào và cảnh báo, không đoán.
   - Cùng một SP xuất hiện ở nhiều dòng (đã khử trùng theo itemId, giữ dòng đầu): dùng dữ liệu sửa của dòng đầu.
8. **Kết quả 2026-11-25: XONG (nghiệm thu 13/13; phản biện 2 vòng), chưa commit.**
   - Luật chốt thêm sau phản biện:
     - giá Excel không chắc chắn thì cả SP dùng giá cào và có cảnh báo theo SP. Không chắc chắn là khi: giá bán hoặc giá gốc
       < 1.000; chênh âm; sheet có cột giá gốc mà ô giá gốc rỗng; hoặc có model ra < 1.000;
     - trần 120.000.000 thì kẹp và cảnh báo;
     - model có giá cào ≤ 0 thì không áp giá Excel;
     - ô giá bán rỗng thì chỉ đếm, cả lượt có một dòng gom;
     - hai cột cùng khớp một loại thì dừng lượt xuất (màn đồng bộ Shopee đọc với `readEdits: false` nên không bị chặn);
     - tên sửa < 10 ký tự, hoặc mô tả quá ngắn, thì bỏ SP, câu lỗi nêu cột và dòng.
   - Chạy thật `ReadAsync` trên file "Linh QA – 18 shops" (19 sheet × 3.703 SP): 100% có giá Excel hợp lệ, 0 sheet trùng cột.
     Chênh 170k / 265k / 264k.
   - Test: Core MassUpload 681 pass, Upload 180 pass.
   - Giá gốc gõ thiếu số nhưng vẫn ≥ 1.000 (vd 12.900 thay 129.000) thì chênh phình mà không có cảnh báo. **User chốt 2026-11-25:
     không cần trần chênh.**
   - Commit `038e72e`.

### GĐ10b: Tách app Upload thành 2 màn (user yêu cầu 2026-11-20)

Đầu cửa sổ có thanh chọn màn, hai mục: **"Đồng bộ Shopee"** | **"Cấu hình & xuất Excel"**. App nhớ màn đang mở (lưu cục bộ),
lần đầu mở màn 2.

1. **Màn "Đồng bộ Shopee"** (chỉ xem, dữ liệu từ Hub):
   - Cột trái: các shop đã đồng bộ trên Hub (`GET /api/seller-shops`), mỗi dòng gồm:
     - tên shop, shop_id;
     - lần đồng bộ cuối, kèm cảnh báo khi đã quá 24 giờ;
     - số SP theo trạng thái, số SKU trùng;
     - tài khoản trong app đang gắn shop đó, hoặc "chưa gắn".
   - Phần phải là SP của shop đang chọn:
     - tab trạng thái (Đang hoạt động / Bản nháp / Không còn);
     - ô tìm theo tên / SKU / itemId, lọc "Chỉ SKU trùng";
     - lưới như tab "SP trên Shopee" hiện có (thêm thời gian tạo/sửa), nút mở trang sửa trên Seller Centre;
     - nút "Làm mới".
   - Khung hướng dẫn ngắn cách đồng bộ: mở Seller Centre của shop trong Brave có extension → bấm nút "Đồng bộ" → quay lại
     bấm "Làm mới".
   - Gắn shop Hub ↔ tài khoản app làm ở màn 2 (ô shop_id trong cấu hình shop). Màn 1 chỉ hiện trạng thái gắn.
2. **Màn "Cấu hình & xuất Excel":** giữ bố cục hiện tại, gồm:
   - cấu hình chung (proxy, nhịp chạy, cấu hình xuất, ảnh tạm theo lượt, dung lượng Hub);
   - danh sách shop của app;
   - cấu hình từng shop;
   - thanh xuất xlsx.

   Bỏ tab "SP trên Shopee" khỏi phần phải (đã chuyển sang màn 1). Thay bằng một dòng tóm tắt dưới ô shop_id: "Đã đồng bộ
   lúc …, N SP" kèm nút "Xem" để chuyển sang màn 1 và chọn đúng shop đó.
3. Không đổi hành vi xuất, chống trùng, lưu cấu hình. Chỉ dời giao diện. Các nút "Mở Brave qua proxy" vẫn ẩn theo
   `ShowBrowserFeatures=false`.
4. **Nghiệm thu:**
   - dựng cửa sổ trong test STA, chuyển qua lại 2 màn không lỗi binding (bắt lỗi binding bằng `PresentationTraceSources`);
   - test VM: chọn shop ở màn 1 thì tải đúng SP; nút "Xem" ở màn 2 chuyển màn và chọn đúng shop.

### GĐ11: Gắn video cho SP đã lên Shopee, chạy qua extension (đề xuất 2026-11-20, user hỏi lại 2026-11-24). CHỜ dữ liệu

- **Vì sao phải làm từng SP:** cả 4 file "Cập nhật hàng loạt" (basic / sales / media / dts) đều **không có cột video**, nên
  không làm theo lô được. Phải gắn video ở trang sửa của từng SP. Mục này thay cách làm của GĐ6 cũ (app tự lái Brave qua CDP).
- **Nguồn video (phiên Harvest trả lời 2026-11-24):**
  - Cột đánh dấu là **`harvested_products.has_video`** (boolean) trên Hub, **không nằm trong Excel**. Hub tự tính khi upsert,
    true khi `data.product_images.video` có `vid` / `video_id` / `default_format` / `formats` hoặc `duration > 0`. Khoảng
    730/1271 SP là true.
  - DTO đọc SP harvest (rows, by-items) có thêm `HasVideo`; endpoint rows có tham số lọc tuỳ chọn `hasVideo`.
  - Link video Shopee gốc nằm ở `harvested_products.video_urls` (jsonb), dạng `https://mms.vod.susercontent.com/api/v4/…`. Có SP
    `has_video = true` mà `video_urls` rỗng (mã video kiểu cũ).
  - Thời lượng lấy từ `raw->data->product_images->video->duration` (giây). **Chưa lọc giới hạn Shopee, chưa đổi MD5.**
    Harvest không tải file video.
  - `videos/<SKU>.mp4` là kho của luồng Scrape/BigSeller, một hệ khác. Không dùng cho GĐ11.
  - Phần `has_video` đang làm ở GĐ7.3 của plan harvest, **chưa commit, chưa deploy** (migration 8, nằm sau migration 6, 7
    của GĐ10).
  - ⇒ **GĐ11 tự tải video:**
    1. Lọc SP nguồn có `has_video = true` và có `video_urls`.
    2. Tải video từ link (qua Hub, hoặc ngay trong extension).
    3. Kiểm 10–60 giây và ≤ 30 MB.
    4. Gắn vào SP đã có trên shop (GĐ10: shop_id + SKU ↔ itemId gốc).
  - Còn phải chốt: tải ở đâu (Hub tải về kho rồi phát link, hoặc extension tải thẳng), và có đổi MD5 theo shop không.
  - **Cập nhật 2026-11-24 (phiên Harvest báo, user muốn):** file nặng **không lên Hub** mà lưu ở ổ máy cào.
    - Video: Harvest tải về `D:\shopee-videos\<itemId gốc>.mp4` kèm file `.json` (thời lượng, dung lượng, link, có đạt giới hạn
      Shopee không).
    - Ảnh: đề xuất (chờ user chốt) chuyển GĐ9 sang `D:\shopee-images\<itemId>\` (`p01..p12`, `v1-NN`, `manifest.json` ghi cuối).
      Lý do: `source-images` trên VPS đã chiếm 2,9 GB cho 1.271 SP; 25 nghìn SP sẽ cần khoảng 57 GB, trong khi ổ còn trống 29 GB.
    - **Ràng buộc:** Shopee kéo ảnh qua URL công khai.
      - ⇒ Lúc xuất, app đọc ảnh trên ổ, đổi MD5 theo shop rồi `PUT /api/media` vào kho tạm theo lượt, như `ImagePrepWorker` đang
        làm với ảnh CDN; xoá sau khi Shopee đã kéo xong.
      - Bỏ link động `/api/v/<token>`.
      - App Upload phải chạy trên máy cào, hoặc đọc được thư mục đó.
    - GĐ11: extension không đọc được file trên ổ ⇒ app Upload mở cổng localhost phát video theo itemId cho extension.
    - **User yêu cầu 2026-11-24: "Cần phải có cơ chế tự xóa ảnh tạm".** Không được phụ thuộc vào việc user nhớ bấm nút. Đề xuất:
      1. **Xoá khi chắc Shopee đã kéo xong:** sau mỗi lần đồng bộ (GĐ10), lượt nào có mọi SKU đã xuất xuất hiện trên shop (mọi
         trạng thái) thì app tự xoá ảnh tạm của lượt đó. SP đã lên shop nghĩa là Shopee đã chép ảnh về `cf.shopee.vn`.
      2. **Hạn dự phòng ngắn:** ảnh tạm có hạn riêng theo lượt, mặc định 72 giờ, chỉnh được.
         - Hub tự xoá khi hết hạn, kể cả khi app tắt: lưu `expires_at` theo từng file media, `MaintenanceService` quét.
         - App cảnh báo những lượt sắp hết hạn mà chưa thấy trên shop. Lượt đã hết hạn mà vẫn chưa đẩy thì phải xuất lại.
      3. Xem lại `MediaMaxTotalBytes` cho hợp ổ VPS (còn khoảng 29 GB), và kiểm thật việc quét hết hạn sau khi deploy.
    - **CHỐT 2026-11-24.** User nói, qua phiên Harvest: "Chuyển hết về máy cào dữ liệu". Cả ảnh lẫn video đều lưu ở ổ máy cào.
      - Hợp đồng thống nhất với phiên Harvest:
        - **Ảnh:** `D:\shopee-images\<itemId>\`, gồm `p01..p12.<ext>`, `v1-01..<ext>` và `manifest.json` ghi cuối cùng (atomic).
          Manifest có `kind` / `index` / `file` / `shopeeHash` / `md5` / `bytes` / `contentType` / `width` / `height` và `skipped`.
        - **Video:** `D:\shopee-videos\<itemId>.mp4` cùng `<itemId>.json` ghi cuối cùng, có `md5` và `shopeeVideoId`.
        - **Thư mục gốc:** `%AppData%\ShopeeBackend\Workspace\shared\local-media.json`, dạng
          `{ "imagesDir": "...", "videosDir": "..." }`. Thiếu file thì dùng mặc định như trên.
      - Harvest làm phía cào và bỏ đẩy `/api/source-images`. Bên Harvest không xoá kho và không đụng endpoint GĐ9 trên Hub.
      - **Chốt thêm 2026-11-25 (Harvest GĐ8 code xong):**
        - `itemId` trong `manifest.json` và `<itemId>.json` là số JSON. App đọc được cả số lẫn chuỗi, nhưng tên thư mục/tên file mới là khoá chính.
        - `withinShopeeLimits`: 30 MB = 30·1024² byte, thời lượng 10–60 giây (60 vẫn hợp lệ). App dùng cờ này, không tự tính lại.
        - `skipped[].reason` là chữ tiếng Việt cho người đọc. Không so chuỗi; chỉ hiển thị.
        - Video lỗi vĩnh viễn thì không có file nào. Chỉ coi video là xong khi có `<itemId>.json`; `.mp4` không có `.json` thì bỏ qua (đang ghi dở).
        - Khoảng 1.271 SP cào trước GĐ8 chưa có ảnh/video trên ổ. Việc "bù" do Harvest hỏi user riêng.
        - `durationSec` trong `<itemId>.json` có thể là số thập phân (vd `9.5`). App đọc bằng double, không ép int.
        - Cào lại ra video mới: `.json` cũ bị gỡ trước, sau đó `.mp4` mới thay vào, `.json` mới ghi cuối cùng.
          Đổi bộ ảnh: `manifest.json` bị xoá trước, sau đó mới xoá/ghi `pNN`.
          → App phải coi "không có manifest/.json" là đang ghi dở. Khi đọc, nếu file ảnh/video lệch `md5` hoặc `bytes` so với
          manifest/.json thì bỏ qua SP đó lượt này, không xuất ảnh/video lẫn giữa bộ cũ và bộ mới.
        - Harvest GĐ8.2: khi cào lại, Harvest có thể gỡ cặp `.json` + `.mp4` đã có (gỡ `.json` trước). Việc này xảy ra khi SP không còn video,
          hoặc khi video mới (khác `shopeeVideoId`) không tải được. Vì vậy "không có `.json`" có thể có nghĩa là chưa tải xong hoặc không có video,
          kể cả khi Hub còn `has_video = true`.
          → Video không bao giờ chặn việc xuất SP: xuất file Excel không cần video. Khi gắn video (GĐ11), SP không có `.json` thì bỏ qua lượt
          này, ghi lý do "chưa có video trên ổ", lượt sau thử lại. Đã nhờ Harvest ghi file đánh dấu `<itemId>.none.json` cho trường hợp bỏ hẳn,
          để báo cáo phân biệt được. Harvest đã nhận làm ở lượt sửa sau GĐ8.2; có cả `.none.json` và `.json` thì app tin `.json`.
        - `.none.json` (Harvest code xong 2026-11-25, chưa commit): mọi SP chắc chắn không có video đều có file này, kể cả SP chưa từng có video.
          Nếu dữ liệu cào thiếu khối thì không ghi, và ổ còn dưới 5 GB thì hoãn ghi. Hai trường hợp đó app thấy là "đang chờ".
        - Rủi ro đã nêu với Harvest: mã video cũ và mới khác loại (`vid`, đường dẫn `video_id`, hex cũ) thì Harvest đang KHÔNG gỡ cặp cũ.
          Cặp cũ tự khớp md5/bytes của chính nó nên kiểm md5 không bắt được, và app có thể gắn video cũ.
          Đã đề nghị Harvest coi khác loại là khác video. Phía app (GĐ11) thêm một lớp nữa: trước khi gắn, so `shopeeVideoId` trong `.json`
          với dữ liệu video hiện tại của SP trên Hub (`video_urls`); không khớp thì bỏ qua và ghi lý do.
        - **Luật khoá video** (chốt với Harvest 2026-11-25; Harvest sẽ so theo khoá này và coi khoá khác là video khác).
          Áp cho `shopeeVideoId` và cho từng link trong `video_urls`:
          1. bỏ query và fragment;
          2. lấy đoạn sau dấu `/` cuối cùng;
          3. cắt từ dấu `.` đầu tiên;
          4. so không phân biệt hoa thường.

          Ví dụ: `vid`, `video_id` dạng `api/v4/…/mms/vn-…-mhh2y0micrgn8c.1600….mp4`, và link `…/vn-…-mhh2y0micrgn8c.1600….mp4`
          đều ra cùng khoá `vn-…-mhh2y0micrgn8c`.
          Với dữ liệu kiểu mới, khoá của `shopeeVideoId` luôn khớp ít nhất một link. Mã hex 32 ký tự kiểu cũ có `video_urls = []`:
          app coi là "không xác minh được" và mặc định bỏ qua, không gắn.
          Harvest đã quét Hub thật (2026-11-25, chỉ đọc) trên 730 SP có khối video:
          - 726 SP khớp khoá;
          - 0 SP có link mà lệch khoá;
          - 3 SP chưa có link, migration 8 sẽ điền khi deploy;
          - 1 SP không có `vid`/`video_id` dùng được, nên "không xác minh được".
          Sau deploy dự kiến 729/730 SP khớp. Khi làm GĐ11 vẫn quét lại một lần trước khi chạy thật.
        - Harvest GĐ8.4 (đang code): `.none.json` thêm 2 trường, giữ nguyên các trường cũ.
          - `reasonCode`: một trong `noLink`, `hostDenied`, `cdnGone`, `tooLarge`, `attempts`, `noVideo`.
          - Danh sách các link đã thử.

          `.none.json` KHÔNG vĩnh viễn: ở lần cào sau có thể bị gỡ và thay bằng cặp `.json` + `.mp4`.
          → App đọc lại file mỗi lượt và không lưu trạng thái "bỏ hẳn" riêng. Báo cáo hiện `reasonCode` (gặp mã lạ thì hiện nguyên văn),
          bỏ qua mọi trường lạ. Harvest giờ so video bằng luật khoá đã chốt, đã bỏ luật "khác loại".
      - **Phía app Upload (GĐ15, việc của mình):**
        - nguồn ảnh của `ImagePrepWorker` đọc từ manifest trên ổ. SP chưa có manifest thì tạm lấy `source-images` trên Hub như hiện nay, có ghi chú nguồn;
          không có cả hai thì báo, không xuất;
        - bỏ link động `/api/v/<token>`;
        - tự xoá ảnh tạm theo 2 cơ chế ở trên;
        - chỉ dọn 2,9 GB `source-images` trên Hub sau khi đã "bù" xong SP cũ xuống ổ (vì đó là nguồn dự phòng).
      - Làm sau khi commit GĐ10/10b/14 và sau khi Harvest commit phần lưu ổ.
- **Cách làm dự kiến:**
  1. Extension hỏi Hub danh sách SP cần gắn video của shop đang mở, kèm itemId và link video.
  2. Với mỗi SP:
     - mở trang sửa (`/portal/product/{id}` hoặc `/portal/product/unpublished/{id}`);
     - tải video từ Hub thành `File`, gán vào ô "Video sản phẩm" (dùng DataTransfer rồi bắn sự kiện change);
     - chờ Shopee xử lý xong, bấm Lưu, đọc thông báo kết quả.

     Nếu bắt được API thì gọi API thay cho thao tác trên giao diện.
  3. Kết quả từng SP ghi lên Hub: đã gắn / lỗi / bỏ qua kèm lý do. Lần chạy sau bỏ qua SP đã gắn. SP đã có video trên shop
     thì không gắn đè.
  4. Có nhịp nghỉ giữa các SP, có nút Dừng, khoá chung giữa các tab (dùng lại phần của GĐ14).
- **Giới hạn của Shopee:** MP4, 10–60 giây, tối đa 30 MB. Video không đạt thì bỏ qua và ghi lý do.
- **Đổi MD5 video theo shop:** cần user chốt (xem mục 6 phía trên: remux, không mã hoá lại hình).
- **Cần user gửi:**
  1. Cột video bên Scrape: tên cột và giá trị (vd `có` / `x` / `1`). Nằm ở file Excel nguồn hay ở chỗ khác.
  2. Trên trang sửa SP của Seller Centre, gắn tay 1 video rồi Lưu, F12 → Network, lấy:
     - các request lúc tải video lên (thường có bước xin token, tải lên, hỏi trạng thái xử lý);
     - request lúc bấm Lưu (Copy as cURL, **bỏ cookie**, kèm response);
     - HTML của khung "Video sản phẩm" và nút Lưu, để dự phòng cách làm trên giao diện.
  3. Trong danh sách SP (`search_product_list` / `get_draft_product_list`) có trường nào cho biết SP đã có video không.
- **User chốt 2026-11-27:** gắn cho **cả bản nháp lẫn SP đang bán**; extension **lái giao diện** (không tự dựng body Lưu);
  **đổi MD5 video theo shop**.
- **Đã bắt thật 2026-11-27** (Claude in Chrome, shop_id 214522044, bản nháp 1119256024 = B54473, file `D:\videos\N0001.mp4`
  1,7 MB / 22 s; bấm "Lưu & Ẩn", SP vẫn ở Bản nháp):
  - Ô video: `.video-manager input.eds-upload__input[type=file][accept="video/mp4"]` (khối "Video sản phẩm", chữ "Thêm video").
    Gán file xong Shopee mở hộp **"Chỉnh sửa Video"** (cắt đoạn 10–60 s), phải bấm **"Xác nhận"** thì mới tải lên.
  - Tải lên (SDK `mms-3.5.15`, tự chạy sau Xác nhận):
    1. `POST https://api.mms.shopee.vn/uploadapi/api/v1/vod/preupload` body `{"biz":105,"ver":2,"mediatype":1,"reportdata":{…}}` →
       `data.services[0]` (token, uploaddomain `https://up-ws-vn.vod.susercontent.com`, …), `data.vid` (vd `vn-11110105-6vbjv-…`),
       `data.fingerprint_info {md5, fsize, hit, hit_status}` ⇒ **Shopee có tra trùng theo md5** (lý do đổi MD5 theo shop).
    2. `POST https://up-ws-vn.vod.susercontent.com/file/upload` multipart: `file` (tên `<vid>.ori.mp4`), `token`, `key`, `mimeType=video/mp4`.
    3. `POST https://api.mms.shopee.vn/uploadapi/api/v1/vod/reportupload` body có `vid`, `fsize`, `md5`, `videourl`,
       `process.seekstart/seekend` (ms, đoạn cắt) và `extendparams` có `shop_id` → `{"code":0,…,"data":{"vid":…,"format":200001}}`.
    4. Hỏi trạng thái: `POST https://api.mms.shopee.vn/videoapi/api/v1/video/outerbatchgetdispatcherinfo` body `{"vid":[…],"sign":…}`
       (`sign` do SDK ký) → `data[].duration` (ms), `cover`, `formats[]` (`path` `api/v4/11110105/mms/<vid>.16000101….mp4`).
  - Lưu bản nháp: `POST https://banhang.shopee.vn/api/v3/product/create_product_info_for_draft?SPC_CDS=…&SPC_CDS_VER=2`, body là
    **toàn bộ** SP (`product_id`, `product_info{…}`), video nằm ở
    `product_info.video_list[{video_id:"api/v4/…mp4", thumb_url:"<vid>_cover", duration:22, version:2, vid}]`. Header chống bot
    `x-sap-ri`, `x-sap-sec`, `af-ac-enc-sz-token`, `sz-dfp` do SDK trang gắn ⇒ lý do chọn lái giao diện.
    Response `{"code":0,"msg":"success","data":{"product_id":…,"model_basic_list":[…]}}`.
  - Máy này **không có ffmpeg**. Đổi MD5 không cần mã hoá lại: thêm một hộp MP4 `free` (byte ngẫu nhiên theo shop) vào cuối file.
  - **Hệ quả phát hiện sau:** ở trang bản nháp chỉ có "Hủy" / "Lưu & Ẩn" / "Hiển thị", **không có nút lưu nháp**. "Lưu & Ẩn"
    **biến bản nháp thành SP thật trạng thái "Đã ẩn"** (response trả `product_id` mới 49722316282; B54473 hiện ở "Đã ẩn" trong Tất cả).
    ⇒ Gắn video cho bản nháp nghĩa là phải ẩn hoặc đăng nó.
  - **SP đang bán** (44522339896 = B82627, file `D:\videos\N0003.mp4` 18 s): cùng các bước tải lên; trong lúc xử lý khối video hiện
    "Đang xử lý", xong thì có `.video-duration` (vd `00:18`). Nút Lưu là **"Cập nhật"** →
    `POST /api/v3/product/update_product_info?SPC_CDS=…&SPC_CDS_VER=2`, body `{"product_id":…,"product_info":{…,"video_list":[{video_id,
    thumb_url, duration, version:2, vid}], …}}` (chỉ ~1,5 KB, trang chỉ gửi phần đổi + vài trường), header chống bot như trên;
    response `{"code":0,"msg":"success","data":{"product_id":44522339896}}`. Sau Cập nhật trang chuyển về danh sách SP.
    Nút Cập nhật nằm lệch ra ngoài khung khi cửa sổ hẹp: bấm bằng `button.click()` trong trang chứ không bấm toạ độ.
  - Ghi chú đỏ "Quá chiều cao" ở phần vận chuyển là `error-message error-unactive` (kênh không dùng được), **không** chặn lưu.
  - **Danh sách SP không có trường video** (`search_product_list`, `get_product_list`, `get_product_extensive_info` đều không chứa
    khoá nào có chữ `video`) ⇒ biết "đã có video" bằng cách xem khối `.video-manager` trên trang sửa trước khi gắn.

### GĐ14: Nút "Xoá tất cả bản nháp" trong extension (user yêu cầu 2026-11-20). XONG (nghiệm thu + phản biện), chờ thử thật

- **User chốt:**
  - xoá **tất cả** bản nháp của shop đang mở;
  - nút nằm **trong extension** (popup và nút nổi), không đặt trong app.
- **Đây là thao tác GHI đầu tiên của extension**, không hoàn tác được. Vì vậy:
  - Trước khi xoá, đọc lại danh sách bản nháp (cùng API của GĐ10), rồi hiện **số lượng + tên shop + shop_id**.
  - User phải **gõ số lượng** để xác nhận. Một cú click thôi chưa đủ.
  - Gọi lại `shop_info` ngay trước khi xoá. Nếu shop đã đổi thì huỷ.
  - Xoá theo lô, có nghỉ ngẫu nhiên giữa các lô. Lô nào lỗi thì dừng và báo đã xoá được bao nhiêu.
  - Chỉ gửi id lấy từ danh sách bản nháp vừa đọc. Không bao giờ gửi id SP đang hoạt động.
  - Xong thì tự đồng bộ lại lên Hub để app thấy ngay.
- **Request xoá (user gửi 2026-11-20):**
  - `POST /api/tool/mass_product/delete_product/?SPC_CDS=<cookie SPC_CDS>&SPC_CDS_VER=2`.
  - Header gồm `content-type: application/json;charset=UTF-8`, `caller-source: local_pc`, `locale: vi`, cùng
    `sc-fe-session` / `sc-fe-ver`.
  - Body `{"unpublished_ids":[1119166713]}` là mảng, nên xoá được theo lô.
  - Chưa có response. Vì vậy chỉ coi là thành công khi `code === 0` (hoặc `error === 0`). Xoá xong phải **đọc lại danh
    sách bản nháp để xác nhận**: báo số đã mất thật và số còn lại. Đọc lại thấy còn id đã gửi xoá thì báo lỗi, không im lặng.
  - Lô 20 id, nghỉ ngẫu nhiên 1–2 giây giữa các lô.
  - Đọc hết mọi trang bản nháp rồi mới xoá theo danh sách id; trong lúc xoá không lật trang. Có hiện tiến độ "lô x/y".
  - **Nút "Dừng xoá"** (user yêu cầu 2026-11-20):
    - lô đang gửi thì chạy cho xong, từ lô sau không gửi nữa;
    - đang nghỉ giữa hai lô mà bấm Dừng thì dừng ngay;
    - dừng xong vẫn đọc lại danh sách, báo đã xoá / còn lại, rồi tự đồng bộ lên Hub.
- (cũ) **Cần user gửi:** request khi xoá tay 1 bản nháp trên Seller Centre.
  - Cách lấy: F12 → Network → xoá → chuột phải request → Copy as cURL.
  - Bỏ cookie trước khi gửi.
  - Gửi kèm response.
  - Nếu Seller Centre có xoá nhiều cùng lúc (tick nhiều → Xoá) thì lấy request đó, vì nó cho biết API có nhận nhiều id không.

### GĐ15: "Shopee Product Man" — lọc SP không bán được, xoá SP qua extension (user yêu cầu 2026-11-26)

**User chốt 2026-11-26:**
- Nguồn "bán được" = **đơn của app check đơn trên Hub** (bảng `orders` SQLite của Hub), khớp SP theo SKU `B#####`. Không dùng số
  "đã bán" của Shopee.
- Xoá SP khỏi Shopee xong thì **gỡ hẳn SP đó khỏi danh sách shop trên Hub/app** → SKU đó xuất Excel đăng lại được.
- Đổi tên app Upload (thanh tiêu đề) thành **"Shopee Product Man"**.
- Chia 2 đợt. **Đợt 1** (đổi tên + ghép shop + lọc) làm ngay. **Đợt 2** (xoá) CHỜ request xoá SP đang hoạt động.
- (sau phản biện vòng 1) Tuổi SP **chỉ tính từ ngày đồng bộ về app lần đầu** (`first_seen_at`), không dùng ngày tạo của Shopee
  (user: "Cần gì ngày tạo. Chỉ cần tính từ ngày sync về app"). Cột "Ngày đăng" đổi thành "Về app". Bước 4 bên dưới đổi theo.
- (phản biện vòng 1, phiên chính chốt) Thêm cảnh báo: shop check đơn lâu không đẩy đơn (> 3 ngày), khoảng trống không có đơn
  trong cửa sổ (> 7 ngày), tỉ lệ đơn khớp SP < 50% (nghi ghép nhầm shop). Gom thành cờ `CoCanhBaoDuLieu` — đợt 2 dùng cờ này
  để chặn xoá. Ghép shop phải bấm "Ghép" + xác nhận, không lưu theo ô chọn. Lọc bật mà chưa có số liệu → lưới rỗng kèm lý do.

**Hiện trạng (khảo sát 2026-11-26):**
- Hub build từ `suite/suite/Shopee.Core`, app Upload build từ `workspace/src/Shopee.Core`: **hai bản `Shopee.Core` riêng**. Route
  (`HubRoutes.cs`) và DTO (`SellerShopDtos.cs`) thêm mới phải thêm **giống hệt ở cả hai bản**.
- Đơn trên Hub: `orders(shop_id, order_sn, items_json, sku, status, status_description, cancel_reason, first_seen_at, synced_at…)`
  trong SQLite (`HubDatabase.Orders.cs`). `shop_id` là id **nội bộ của Hub** (bảng `shops`, khoá `username` = tên đăng nhập shop
  bên check đơn), KHÔNG phải shop_id Shopee. `items_json` = mảng `{name, variation, amount, image}`, không có item_id. Cột `sku` chỉ
  lấy từ SP đầu (`ShopeeShippingNav.ExtractSku(tên)`). Đơn huỷ: `ShopeeShippingNav.LaDonHuy(status, statusDesc, cancelReason)`.
- SP trên shop: `seller_shops` / `seller_shop_products` trong **Postgres** (`ProductDb.cs`, `ProductDb.SellerShops.cs`), khoá
  `(shop_id Shopee, item_id)`, có `parent_sku`, `name`, `status`, `shopee_created_at` (tên trường Shopee là đoán, có thể null),
  `synced_at`, `gone_at`. Migration mới nhất hiện là 8.
- Hai CSDL khác nhau → ghép đơn ↔ SP làm bằng C# trên Hub, không JOIN SQL.

#### Đợt 1

1. **Đổi tên** app `workspace/src/Shopee.Upload` thành "Shopee Product Man": `Title` của `MainWindow.xaml`, dòng `h1` trên đầu
   cửa sổ, tiêu đề các `MessageBox` (`App.xaml.cs`, `MainWindow.xaml.cs`, `Program.cs`, `Import/WpfImportPrompts.cs`…) và câu
   "Shopee Upload đang chạy trên máy này". **Giữ nguyên** tên project, namespace, tên exe, thư mục dữ liệu, mutex single-instance.
2. **Ghép shop bán (seller shop) ↔ shop bên check đơn** (lưu trên Hub, dùng chung mọi máy):
   - Postgres migration 9: `seller_shops.orders_shop_id bigint NULL` (id bảng `shops` SQLite của Hub).
   - Route `PUT /api/seller-shops/{shopId}/orders-shop` body `{ ordersShopId: long? }` (null = bỏ ghép). `ordersShopId` phải tồn tại
     trong `shops` → không thì 400. `GET /api/seller-shops` trả thêm `ordersShopId`.
   - App, màn "Đồng bộ Shopee": ô chọn "Shop bên check đơn" cho shop đang xem (danh sách lấy từ `GET /api/shops` sẵn có — dev
     kiểm route này trả gì và quyền gì). Chưa ghép thì **gợi ý** shop có tên trùng (so không phân biệt hoa thường, bỏ khoảng trắng
     thừa) nhưng **không tự lưu**; user bấm chọn mới lưu.
3. **Hub tính "bán gần nhất"**: route `GET /api/seller-shops/{shopId}/sales` →
   `{ ordersShopId, ordersFrom (first_seen_at nhỏ nhất của shop check đơn, null nếu chưa có đơn), items: [{ itemId, lastSoldAt?, orderCount }] }`.
   - Chưa ghép → 409 `orders-shop-not-linked`.
   - Luật (hàm thuần, tên tiếng Việt không dấu, test ma trận ca):
     - SKU của một đơn = `ExtractSku(name)` của **từng** item trong `items_json` ∪ cột `sku`; so không phân biệt hoa thường, bỏ trắng.
     - Đơn huỷ (`LaDonHuy`) **không tính**.
     - Giờ đơn = `first_seen_at`, thiếu thì `synced_at`.
     - Khoá SP = `parent_sku` (upper/trim); rỗng thì `ExtractSku(name)` của SP; vẫn rỗng → SP không khớp được (trả `lastSoldAt`
       null, `orderCount` 0, kèm cờ `noSku: true`).
     - Nhiều SP cùng SKU trong shop: SP nào cũng nhận cùng `lastSoldAt` / `orderCount` (không biết đơn rơi vào SP nào).
   - Chỉ tính SP chưa mất (`gone_at IS NULL`).
4. **Ngày đăng SP**: Postgres migration 9 thêm `seller_shop_products.first_seen_at timestamptz` — giữ mốc Hub thấy SP lần đầu
   (upsert dùng COALESCE, không đè; **vòng sửa 3:** đặt lại `now()` khi SP mất rồi hiện lại hoặc chuyển từ trạng thái khác sang live). Backfill bằng `synced_at` hiện có (làm SP cũ trông "mới" hơn thật → lọc ra ít hơn, phía an
   toàn). ~~"Ngày đăng" = `shopee_created_at`, null thì `first_seen_at`.~~ **Đổi (user 2026-11-26):** tuổi SP = chỉ
   `first_seen_at` ("Về app"); null → không lọc ra. DTO SP trả thêm `firstSeenAt`.
   - **Bổ sung sau phản biện vòng 1 (đã làm ở vòng sửa 2):** `GET sales?days=N` trả thêm `ordersTo`, `lastPushAt`
     (`max(synced_at)`), `longestGap` (trong cửa sổ N, tính cả đoạn cuối tới "bây giờ"), `match` (đơn đã xét / có SKU / khớp ≥1 SP
     kể cả SP đã mất), `windowDays`. App: cảnh báo chưa đẩy đơn > 3 ngày, khoảng trống > 7 ngày, khớp < 50% (≥ 20 đơn) → cờ
     `CoCanhBaoDuLieu`. SP có đơn mà không rõ giờ → không xét. Ở bước 5 bên dưới: đọc "ngày đăng" là "Về app", cột "Ngày đăng"
     là cột "Về app"; lọc bật mà không áp được → lưới rỗng kèm lý do (thay "ô lọc mờ"); ghép qua nút "Ghép" + xác nhận.
5. **App lọc**, màn "Đồng bộ Shopee":
   - Ô "Không bán được trong": 1 / 2 / 3 / 6 tháng, hoặc "Tự nhập" số ngày (1–3650). 1 tháng = 30 ngày. Nút/ô bật lọc; tắt lọc
     thì màn như cũ.
   - Lọc ra SP thoả **đủ cả**: trạng thái Đang hoạt động; chưa mất; ngày đăng ≤ hôm nay − N ngày; **không** có đơn (không huỷ)
     trong N ngày gần nhất (`lastSoldAt` null hoặc < hôm nay − N). SP `noSku` **không** lọc ra (không biết có bán hay không), đếm
     riêng: "N SP không có SKU — không xét".
   - Cột thêm: "Bán gần nhất" (dd/MM/yyyy hoặc "chưa có đơn"), "Số đơn", "Ngày đăng".
   - Dòng tổng: "X / Y SP đang hoạt động không bán được trong N ngày".
   - **Cảnh báo phủ dữ liệu**: `ordersFrom` null → "Shop check đơn chưa có đơn nào trên Hub"; `ordersFrom` > hôm nay − N →
     "Đơn của shop này mới có từ dd/MM/yyyy — SP lọc ra có thể đã bán trước ngày đó".
   - Luật lọc là hàm thuần trong `workspace/src/Shopee.Core` (hoặc ViewModel nếu màn đang để luật ở đó), test ma trận ca: biên đúng
     N ngày, `lastSoldAt` null, ngày đăng null, `noSku`, SP đã mất, trạng thái khác Đang hoạt động.
   - Chưa ghép shop check đơn → ô lọc mờ + dòng nhắc ghép.
6. **Không** đổi extension ở đợt 1. **Không** đụng app check đơn (`suite/orders`).

**Tiêu chí nghiệm thu đợt 1:** build 0 warning (`workspace/ShopeeWorkspace.sln`, `suite/server/ShopeeHub.sln`); test cũ + mới
xanh (`workspace/tests`, `suite/server/Shopee.Hub.Web.Tests`); hai bản `HubRoutes.cs` / `SellerShopDtos.cs` khớp nhau ở phần
thêm mới; migration 9 idempotent; không còn chữ "Shopee Upload" hiện ra cho user trong app.

#### Đợt 2 (CHỜ request xoá SP đang hoạt động)

- App tick SP trong danh sách đã lọc → "Xoá SP đã chọn" → tạo **yêu cầu xoá** trên Hub (shop, item ids, mốc tạo).
- Extension trên Seller Centre của đúng shop: thấy "App yêu cầu xoá N SP" → gõ N xác nhận → đọc lại, chỉ xoá SP còn Đang hoạt
  động, có trong yêu cầu và chưa có đơn mới từ lúc tạo yêu cầu (Hub lọc lại lúc extension lấy yêu cầu) → lô + nút Dừng như GĐ14 →
  đọc lại xác nhận → báo Hub id đã xoá thật → Hub gỡ hẳn các dòng đó → đồng bộ lại.
- **Cần user gửi:** cURL (bỏ cookie) + response khi xoá tay 1 SP đang hoạt động, ưu tiên xoá nhiều SP cùng lúc.
- **Chặn xoá ở đợt 2 (từ phản biện vòng 2, 2026-11-26):**
  - `CoCanhBaoDuLieu` = true thì không cho tạo yêu cầu xoá. Riêng cảnh báo "khoảng trống > 7 ngày" sẽ luôn bật với shop bán chậm,
    nên **hỏi user** có cho bỏ qua không.
  - Số liệu bán phải mới: đọc lại ngay trước khi tạo yêu cầu. Lúc extension lấy yêu cầu, Hub lọc lại SP có đơn kể từ **mốc đọc số
    liệu**, không phải mốc tạo yêu cầu.
  - `lastPushAt` có thể "tươi" giả vì đơn cũ được đẩy lại. Thêm cảnh báo theo `OrdersTo` (đơn MỚI gần nhất) so với nhịp đơn thường
    ngày của shop.
  - Bằng chứng ghép đúng shop: so mã file ảnh `cf.shopee.vn/file/<id>` trong `items_json` với `cover_image` / `variations` của SP
    shop bán. Ảnh được tải lên riêng cho từng shop nên mã khác nhau giữa các shop dùng chung nguồn SKU.
  - Trước khi bật xoá, đếm trên Hub thật: số lượt quét đơn chạm trần 10 trang (`MAX_ORDER_PAGES`), và số đơn có `item_count` lớn hơn
    số phần tử `items_json`. Có thì đưa thành cảnh báo.
- (vòng sửa 3) Tuổi SP: user giải thích "Chỉ khi hoạt động thì mới sync được" → `first_seen_at` = mốc bắt đầu **đợt đang hoạt
  động hiện tại**; đặt lại khi SP mất rồi hiện lại, hoặc chuyển từ trạng thái khác sang live.

#### Đợt 2: plan chi tiết (2026-11-27, đã có request)

**Request xoá SP đang hoạt động (user gửi 2026-11-27, xoá tay 2 SP cùng lúc trên tab live):**
- `POST https://banhang.shopee.vn/api/v3/product/delete_product/?version=3.1.0&SPC_CDS=<cookie SPC_CDS>&SPC_CDS_VER=2`
- Header: `content-type: application/json;charset=UTF-8`, `caller-source: local_pc`, `locale: vi`, `sc-fe-session`, `sc-fe-ver`.
  **Không** có `Af-Ac-Enc-Sz-Token`.
- Body `{"product_id_list":[46522336894,46522336879]}`: mảng số, nhận nhiều id.
- **Chưa có response.** Vì vậy chỉ tin HTTP 200 + `code === 0` (hoặc `error === 0`). Kết quả thật phải lấy từ lần **đọc lại danh
  sách live**. Nếu response có kết quả theo từng SP (`data.result[]` hay tương tự) thì ghi lại để biết, không dựa vào đó.
- Gửi qua **page-bridge** (fetch của chính trang), giống `publish_product`. Không có token thì đường content script có lẽ cũng chạy,
  nhưng đi qua bridge thì giống hệt trình duyệt thật, không phải đoán (xem SO-TAY P-20261126-30).

**Dữ liệu thật trên Hub (đọc 2026-11-27, chỉ đọc):** mới có 1 seller shop đồng bộ (6 SP live, chưa ghép shop check đơn). 666 đơn
thuộc 13 shop check đơn. Ảnh trong `items_json` là URL `…/file/<id>`, `cover_image` của SP là id trần. Chưa có cặp shop nào ghép nên
chưa kiểm được "so mã ảnh" → **để sau** (xem "Ngoài đợt này").

**Chốt (phiên chính 2026-11-27; user chưa trả lời câu "khoảng trống > 7 ngày", lấy mặc định an toàn):**
- `CoCanhBaoDuLieu` = true → **không** tạo yêu cầu xoá được. Ngoại lệ duy nhất: khi cảnh báo duy nhất còn lại là "khoảng trống > 7
  ngày / không có đơn trong cửa sổ", hiện ô tick **"Shop bán chậm — vẫn cho xoá dù có khoảng trống không có đơn"**. Tick rồi mới bấm
  được, và lựa chọn này **không lưu** (đổi shop / làm mới thì tự bỏ tick).
- Một yêu cầu tối đa **1000 SP** (`SellerShopLimits.MaxDeleteItems`).
- Mỗi shop chỉ có **một** yêu cầu `pending`. Tạo yêu cầu mới thì yêu cầu `pending` cũ chuyển thành `cancelled`, làm trong cùng
  transaction.

**Hợp đồng chung** (thêm **giống hệt** vào cả hai bản `SellerShopDtos.cs` / `HubRoutes.cs`):

```csharp
public sealed record SellerShopDeleteCreateRequest(IReadOnlyList<long> ItemIds, int Days);
public sealed record SellerShopDeleteRequestInfo(long RequestId, long ShopId, string Status, DateTimeOffset CreatedAt, int Days,
    int RequestedCount, int ExcludedCount, DateTimeOffset? FinishedAt, int? DeletedCount, int? NotDeletedCount, bool? Stopped, string? Message);
public sealed record SellerShopDeleteItem(long ItemId, string? Sku, string? Name);
public sealed record SellerShopDeleteExcluded(long ItemId, string Reason);   // Reason: xem dưới
public sealed record SellerShopDeletePending(long RequestId, long ShopId, DateTimeOffset CreatedAt, int Days,
    IReadOnlyList<SellerShopDeleteItem> Items, IReadOnlyList<SellerShopDeleteExcluded> Excluded);
public sealed record SellerShopDeleteResultRequest(IReadOnlyList<long> DeletedItemIds, IReadOnlyList<long> NotDeletedItemIds,
    bool Stopped, string? Message);
public sealed record SellerShopDeleteResultResponse(int Removed, int IgnoredNotInRequest);
public static class SellerShopDeleteStatuses { Pending="pending", Done="done", Cancelled="cancelled" }
```
JSON camelCase như các DTO sẵn có. Route, đều nằm dưới `/api/seller-shops/{shopId}`, policy `"Client"`:

| Route | Việc | Lỗi |
|---|---|---|
| `POST delete-requests` body `SellerShopDeleteCreateRequest` | Lọc lại bằng luật Hub (dưới), lưu SP **đủ điều kiện**, huỷ `pending` cũ → 200 `SellerShopDeleteRequestInfo` (`ExcludedCount` = số bị loại) | 400: rỗng, > 1000, `Days` ngoài 1..3650, id trùng, id không thuộc shop · 409 `orders-shop-not-linked` · 409 `no-eligible-items` |
| `GET delete-requests/current` | Yêu cầu mới nhất của shop (mọi trạng thái) | 404 `no-delete-request` |
| `GET delete-requests/pending` | Yêu cầu `pending`, **lọc lại ngay lúc gọi** → `SellerShopDeletePending` (`Items` = còn đủ điều kiện, `Excluded` = bị loại kèm lý do) | 404 `no-pending-delete-request` · 409 `orders-shop-not-linked` |
| `POST delete-requests/{id}/result` body `SellerShopDeleteResultRequest` | Xoá cứng (`DELETE`) các dòng `seller_shop_products` có `item_id` ∈ `DeletedItemIds` ∩ SP của yêu cầu. Ghi kết quả từng SP. `pending` → `done` (yêu cầu đã `cancelled` thì giữ nguyên trạng thái, nhưng vẫn ghi kết quả và vẫn xoá dòng, vì SP đã mất thật trên Shopee). Gửi lại lần hai không xoá thêm gì, không lỗi | 404 id không thuộc shop · 400 id vừa nằm trong Deleted vừa nằm trong NotDeleted |
| `DELETE delete-requests/{id}` | Huỷ yêu cầu `pending` | 404 · 409 `delete-request-not-pending` |

**Luật Hub "còn đủ điều kiện xoá"** (hàm thuần, ví dụ `SellerShopDeleteRules`, test ma trận ca). Tính lại `SellerShopSalesCalc` với
`Days` của yêu cầu ở thời điểm gọi. SP bị loại kèm `Reason`:
- `not-found`: không còn dòng trong `seller_shop_products`;
- `gone`: `gone_at` khác null;
- `not-live`: `status` khác `live`;
- `no-sku` / `sku-mismatch`: cờ `NoSku` / `NameSkuMismatch` của sales;
- `sold-unknown-time`: `OrderCount > 0` nhưng `LastSoldAt` null;
- `sold-recently`: `LastSoldAt ≥ now − Days`;
- `too-new`: `first_seen_at` null hoặc `> now − Days`.
Có đơn mới sau lúc app đọc số liệu thì `LastSoldAt` nằm trong cửa sổ, nên luật này bắt được mà không cần lưu "mốc đọc số liệu".

**Postgres migration 10** (idempotent, `IF NOT EXISTS`):
- `seller_shop_delete_requests(id bigserial PK, shop_id bigint NOT NULL, status text NOT NULL, days int NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), finished_at timestamptz, deleted_count int, not_deleted_count int, stopped bool, message text)`;
- index `(shop_id, created_at DESC)`;
- unique index một phần `(shop_id) WHERE status='pending'`;
- `seller_shop_delete_request_items(request_id bigint REFERENCES seller_shop_delete_requests(id) ON DELETE CASCADE, item_id bigint NOT NULL, sku text, name text, outcome text NULL, PRIMARY KEY(request_id, item_id))`, với `outcome` là `deleted` / `not-deleted`.

**Phần A: Hub + 2 bản Core + `HubClient` + app.**

1. Hub: migration 10, `ProductDb.SellerShopDeletes.cs` (partial), endpoint ở `SellerShopEndpoints.cs`, luật thuần + test ma trận,
   HTTP test (theo khuôn `SellerShopSalesHttpTests`, cần `HUB_TEST_PG_CONN`).
2. `workspace/.../HubClient.cs` thêm `CreateSellerShopDeleteRequestAsync`, `GetSellerShopDeleteCurrentAsync` (404 → null) và
   `CancelSellerShopDeleteRequestAsync`. Thêm vào `IShopeeShopsService` / `ShopeeShopsService`. Test theo khuôn `HubClientSellerShopTests`.
3. App, màn "Đồng bộ Shopee":
   - **Chọn SP.** Cột ô tick đầu lưới **chỉ hiện khi bộ lọc "Không bán được trong" đang áp được**. Lựa chọn giữ trong
     `HashSet<long>` của VM theo `ItemId`, nên `ApplyShopeeFilter` dựng lại lưới không làm mất. SP không còn trong kết quả lọc thì tự
     bỏ khỏi tập chọn. Đổi shop, tắt lọc hay đổi số ngày thì xoá tập chọn. Có nút "Chọn tất cả (N)" và "Bỏ chọn", kèm dòng "Đã chọn X SP".
   - **Nút "Yêu cầu xoá X SP khỏi Shopee"**: mờ khi X = 0, khi `CoCanhBaoDuLieu` (trừ ngoại lệ ô tick "shop bán chậm" ở trên), hoặc
     khi đang tải. Có dòng lý do khi nút bị mờ.
   - **Bấm nút:**
     - Đọc lại sales của shop (`GetSalesAsync`) và áp lại luật `LocSpKhongBanDuoc` + cảnh báo. Cảnh báo bật lên thì dừng và báo.
       SP không còn đạt thì bỏ khỏi tập chọn, kèm thông báo "X SP vừa có đơn / không còn đạt — đã bỏ chọn". Không còn SP nào thì dừng.
     - Hộp xác nhận: tên shop, shop_id, số SP, 5 SKU đầu, câu "Xoá trên Shopee **không hoàn tác được**", và hướng dẫn "Mở Seller Centre
       của đúng shop này → extension → Xoá SP theo yêu cầu app".
     - Đồng ý thì `POST delete-requests` với `Days` đang lọc. Báo `RequestedCount` / `ExcludedCount`.
   - **Khối trạng thái yêu cầu** (đọc `current` mỗi khi chọn shop, "Làm mới" và sau khi tạo):
     - `pending`: "Đang chờ extension xoá N SP (tạo dd/MM HH:mm)" + nút "Huỷ yêu cầu" (có xác nhận);
     - `done`: "Lần xoá gần nhất dd/MM HH:mm: đã xoá X, không xoá Y[, đã dừng giữa chừng]";
     - `cancelled`: "Yêu cầu dd/MM đã huỷ";
     - 404: ẩn khối.
   - Test VM (theo khuôn `MainViewModelProductManTests`, service giả): tập chọn sống qua lọc lại, nút mờ khi có cảnh báo, ngoại lệ
     khoảng trống, đọc lại số liệu loại SP vừa có đơn, huỷ khi chưa xác nhận, khối trạng thái.

**Phần B: extension `shopee-seller-sync`.**

1. `background.js` + `hub-client.js` thêm 2 lệnh. Chỉ nhận từ tab `banhang.shopee.vn`, giống `SELLER_SYNC_PUSH`.
   - `SELLER_DEL_REQ_PENDING {shopId}` → `GET …/delete-requests/pending`. 404 → `{ok:true, none:true}`.
   - `SELLER_DEL_REQ_RESULT {shopId, requestId, deletedItemIds, notDeletedItemIds, stopped, message}` → `POST …/result`. Lỗi mạng hay
     5xx thì thử lại tối đa 3 lần (nghỉ 2 s, 5 s). Vẫn lỗi thì lưu vào `chrome.storage.local` (`pendingDeleteResults`) và gửi lại ở lần
     `PENDING` / đồng bộ sau. Lỗi này phải báo rõ cho user ("chưa báo được Hub — app sẽ vẫn thấy các SP này cho tới khi gửi được").
2. `sync-core.js`:
   - `API.deleteLive = "/api/v3/product/delete_product/"` (URL kèm `version=3.1.0&SPC_CDS=…&SPC_CDS_VER=2`).
   - `deleteLiveSpec` chạy trên engine `runWriteBatches` sẵn có, body `{product_id_list:[…]}`, lô 20, nghỉ 1–2 s, Dừng / 429 / 403 /
     đổi shop như GĐ14.
   - Đánh giá lô: HTTP 200 + `code === 0` / `error === 0`. Mọi kết luận "đã xoá" lấy từ `finalize`: đọc lại **toàn bộ** live
     (`collectLive` + `checkComplete`). Id đã gửi mà không còn trong live → `deleted`. Còn trong live → `notDeleted`. Id chưa gửi (dừng /
     lô lỗi) → không báo trong cả hai danh sách. **Lần đọc lại lỗi hay thiếu → không báo `deleted` id nào**: báo Hub `Stopped=true`,
     kèm message "không xác nhận được", không gửi id nào.
   - Prepare: lấy `pending` từ Hub (qua background) và đọc `shop_info`. `ShopId` của yêu cầu khác shop của tab → từ chối, báo rõ hai
     shop_id. Đọc hết live. Kế hoạch = `Items` của Hub ∩ id đang live. Tóm tắt: "App yêu cầu xoá N SP của <shop> (shop_id); sẽ xoá X
     SP đang bán; Y không còn đang bán (bỏ qua); Z bị Hub loại (đã có đơn mới…)", kèm 5 SKU đầu sẽ xoá.
   - User **gõ đúng X** để xác nhận. Kế hoạch có `planId`, giữ 3 phút, mỗi lúc chỉ một kế hoạch: dùng chung cơ chế với xoá / hiển
     thị bản nháp và khoá chung giữa các tab (`LOCK_LABELS.deleteLive = "xoá SP đang bán"`).
   - Ngay trước lô 1 (`fresh`): gọi **lại** `pending`. `RequestId` phải trùng và yêu cầu vẫn còn, không thì huỷ: "yêu cầu đã bị huỷ /
     thay trên app". Đọc lại live. Chỉ gửi id ∈ kế hoạch ∩ `Items` mới ∩ live mới.
   - **Không bao giờ** gửi id nằm ngoài `Items` của Hub, kể cả khi id đó đang live.
3. `page-bridge.js`: allow-list thêm đúng path `/api/v3/product/delete_product/` (khớp chính xác như `publish_product`). Content gửi lô
   xoá qua `makeBridgePostJson`. `extension-files.test.mjs` khoá path này.
4. UI (popup + nút nổi): khối **"Xoá SP theo yêu cầu app"** (màu đỏ, trong "Vùng nguy hiểm"). Khi mở popup hay vào trang, nếu Hub có
   `pending` của đúng shop thì hiện "App yêu cầu xoá N SP" + nút "Xem & xoá". Có ô gõ số, nút Xoá, nút Dừng, tiến độ "lô x/y". Xong thì
   báo "✓ Đã xoá X/Y SP; Z còn trên Shopee", gửi kết quả lên Hub, rồi tự đồng bộ lại (`syncOnce`). Thứ tự: **báo result trước, đồng bộ
   sau**.
5. Test node: spec / outcome, đọc lại lỗi thì không báo deleted, Dừng, yêu cầu bị thay giữa chừng, shop lệch, id ngoài `Items` không
   bao giờ gửi, retry / hàng đợi result, bridge allow-list.
6. README extension: thêm mục "Xoá SP đang bán theo yêu cầu app".

**Ngoài đợt này (ghi lại, không làm):**
- So mã ảnh đơn ↔ SP để chứng minh ghép đúng shop: chờ có cặp shop ghép thật để kiểm tỉ lệ khớp trước khi đặt ngưỡng.
- Đếm lượt quét đơn chạm `MAX_ORDER_PAGES`: chưa đủ dữ liệu (666 đơn).
- Cảnh báo theo `OrdersTo`: `LongestGap` đã tính cả đoạn cuối tới "bây giờ", nên đã phủ phần lớn trường hợp.

**Vòng sửa 1 (sau phản biện 2026-11-27, phiên chính chốt):**

*Hub + app (phần A):*
- **R1. Hub tự chặn khi dữ liệu xấu.** Ở `POST delete-requests` và `GET pending`, Hub tự tính lại các cảnh báo dữ liệu bằng cùng
  ngưỡng với `LocSpKhongBanDuoc.CanhBaoDuLieuCoLoai`, đặt trong hàm thuần phía Hub, test song song từng ca với bản app:
  - phủ dữ liệu: `OrdersFrom` null hoặc `> now − Days`;
  - chưa đẩy đơn: `LastPushAt` cũ hơn 3 ngày;
  - khoảng trống / không có đơn;
  - tỉ lệ khớp thấp hoặc quá ít đơn;
  - shop bán khác cũng ghép vào cùng shop check đơn.
  Có cảnh báo thì trả 409 `sales-data-warning` kèm `warnings:[{kind, text}]`, và `pending` không trả `Items`.
- **Ngoại lệ "shop bán chậm" đi theo yêu cầu.** `SellerShopDeleteCreateRequest` thêm `bool AllowOrderGap` (mặc định false), lưu vào cột
  `allow_order_gap` của yêu cầu. Cờ này chỉ miễn loại `KhoangTrongDon`.
- **R1b. Ghép shop bị đổi thì chặn.** Yêu cầu lưu `orders_shop_id` lúc tạo. Lúc `pending`, ghép hiện tại khác giá trị đã lưu thì trả 409
  `orders-shop-changed`.
- **R1c. Hạn dùng 24 giờ.** Yêu cầu `pending` tạo quá 24 giờ thì tự chuyển `cancelled` với message "hết hạn sau 24 giờ". Lúc đó `pending`
  trả 404 `no-pending-delete-request`, còn `current` cho thấy lý do. Hộp xác nhận trên app ghi rõ "yêu cầu hết hạn sau 24 giờ".
- **R2. Không có đơn nào trong cửa sổ thì không miễn được.** Ca `OrdersConsidered == 0` chuyển sang loại không miễn được (`KhopThap`
  hoặc loại mới), áp ở cả app lẫn Hub. Shop có 1–19 đơn trong cửa sổ vẫn bị chặn như cũ (chưa có ý user, giữ phía an toàn).
- **R3 (app).**
  - Câu xác nhận huỷ đổi thành: "Nếu extension đang xoá, lượt xoá dừng từ lô kế tiếp; SP đã xoá trước đó không lấy lại được."
  - Trạng thái `cancelled` có `DeletedCount` thì hiện thêm "(đã xoá X SP trước khi dừng)".
  - Đổi câu "Hub sẽ lọc lại" trong hộp xác nhận cho đúng với R1/R1c.
- **R4 (Hub).** Thêm trạng thái `unconfirmed` vào `SellerShopDeleteStatuses`. `SellerShopDeleteResultRequest` thêm
  `IReadOnlyList<long> AttemptedItemIds` và `bool Verified`.
  - `Verified=false`: lưu outcome `attempted` cho các id đã gửi, chuyển yêu cầu sang `unconfirmed`, không gỡ dòng nào.
  - `Verified=true`: chạy như cũ, đi tới `done`.
  - Route `result` nhận được khi yêu cầu đang `pending`, `unconfirmed` hoặc `cancelled`.
  - Yêu cầu `unconfirmed` không bị tính là `pending`, nên tạo yêu cầu mới vẫn được.
  - `current` trả cả `unconfirmed`; nếu yêu cầu mới nhất không phải `unconfirmed` thì thêm route `GET delete-requests/unconfirmed`
    trả yêu cầu `unconfirmed` gần nhất kèm danh sách id `attempted` (404 nếu không có).
  - App hiện trạng thái `unconfirmed`: "Đã gửi xoá X SP nhưng chưa xác nhận được — mở extension để xác nhận lại".
- **R7.** SP đã gỡ cứng (outcome `deleted`) vẫn được tính vào tỉ lệ khớp: `GetSellerShopSaleCandidatesAsync` (hoặc chỗ tính `TiLeKhop`)
  thêm SKU / tên của `seller_shop_delete_request_items` có outcome `deleted` của shop đó, coi như SP đã mất.
- `Verified` / `AttemptedItemIds` / `AllowOrderGap` / trạng thái mới thêm **giống hệt** vào cả hai bản DTO.

*Extension (phần B):*
- **R3. Kiểm Hub trước mỗi lô.** Trước **mỗi** lô, extension hỏi Hub yêu cầu còn `pending` và đúng `requestId` không. Dùng `GET current`
  (rẻ, không lọc lại), qua lệnh background mới. Khác đi thì dừng như bấm Dừng, kèm message "yêu cầu đã bị huỷ / thay trên app". Hub
  lỗi tạm thời thì cũng dừng, phía an toàn.
- **R4. Chưa xác nhận được thì báo đúng như vậy.**
  - Báo cáo luôn kèm `attemptedItemIds`.
  - Đọc lại lỗi, thiếu hoặc đổi shop: gửi `verified:false` (không gửi `stopped:true` với 0 id như trước).
  - Thêm luồng **"Xác nhận lại lần xoá trước"**: lấy yêu cầu `unconfirmed` của đúng shop, đọc hết live **và** bản nháp. Id đã gửi mà
    không có ở cả hai danh sách → `deleted`; còn ở một trong hai → `notDeleted`. Gửi `verified:true`. Không gửi lệnh xoá nào.
  - Popup / nút nổi có nút này khi Hub có yêu cầu `unconfirmed`.
- **R4b. Chờ Shopee cập nhật.** Ở `finalize` của xoá SP đang bán, nếu còn id đã gửi vẫn hiện trong live thì chờ 3 giây, đọc lại, tối đa
  2 lần.
- **R5 (giảm nhẹ). Kiểm cả bản nháp.** Chỉ coi là `deleted` khi id vắng ở cả live **và** bản nháp. Cả hai lần đọc phải đầy đủ, không thì
  `verified:false`. Rủi ro còn lại: SP bị chuyển sang tab Vi phạm / Đã ẩn (đồng bộ không quét các tab đó). Ghi vào README và chờ thử
  thật.
- **R6. Test dây nối cho hai lớp chặn.** Bỏ lớp `assertDeleteLiveBody` bọc `postJson`, hoặc bỏ chốt shop đầu ≠ shop cuối trong
  `liveAttempt`, thì phải có test đỏ.
- **R8. Popup báo đúng khi bấm Huỷ.** Chữ hiện ra lấy từ trả lời của content ("đang dừng…" nếu lượt xoá đã chạy), không cố định "Đã huỷ —
  không xoá gì".
- **Header cầu nối.** Lệnh xoá SP đang bán qua bridge gửi thêm `caller-source: local_pc` và `locale: vi`, cộng `sc-fe-session` /
  `sc-fe-ver` nếu content đọc được (lấy giống `pageHeaders` hiện có). Bridge chỉ cho qua đúng 4 header này.

**Vòng sửa 2 (sau phản biện vòng 2 2026-11-27, phiên chính chốt):**

- **S1 (A, chặn phát hành): thu hẹp ngoại lệ "shop bán chậm".**
  - Probe phản biện vòng 2 cho thấy `order-gap` hiện miễn được mọi khoảng trống, kể cả khi máy check đơn tắt 25/30 ngày. Nó cũng miễn
    được đoạn cuối "đơn mới nhất → bây giờ" dài 9 ngày trong khi `lastPushAt` vẫn tươi vì đơn cũ được đẩy lại.
  - Luật mới, áp ở cả app (`LocSpKhongBanDuoc`) lẫn Hub (`SellerShopDataWarnings`), tính từ `SellerShopSalesCalc`:
    - Đoạn cuối `now − OrdersTo > 7 ngày` → loại riêng **`stale-orders`** / `DonMoiNhatQuaCu`. Không miễn được.
    - Khoảng trống **giữa hai đơn** > 7 ngày → `order-gap`. Chỉ miễn được (với `AllowOrderGap`) khi khoảng trống giữa hai đơn **dài nhất
      ≤ 14 ngày**. Dài hơn thì thành loại **`long-order-gap`**, không miễn được.
  - `SellerShopSalesResponse` thêm `LongestInnerGap` (khoảng trống giữa hai đơn dài nhất trong cửa sổ, null nếu có dưới 2 đơn), đặt ở cuối
    và có mặc định. Thêm giống hệt vào hai bản DTO. Chữ cảnh báo phải nói rõ ngày.
  - Nhãn ô trên app đổi thành "Shop bán chậm — cho xoá dù có khoảng trống ≤ 14 ngày giữa các đơn".
  - Test song song hai phía, có hai ca probe của phản biện.
- **S2 (B).** Thêm test cho các chốt sau, mỗi chốt bị gỡ thì phải có test đỏ:
  - `rereadLiveAndDrafts`: live có dòng thiếu id → `verified:false`;
  - shop của lần đọc live khác shop của lần đọc nháp;
  - vòng chờ R4b gặp shop đổi.
- **S3 (B). Còn hiện trên live sau khi chờ chưa chắc là xoá hỏng.** Id thuộc lô đã gửi và Shopee trả thành công (`code === 0`) mà vẫn còn
  trên live sau 2 lần chờ → chưa kết luận, báo `verified:false`. Hub chuyển yêu cầu sang `unconfirmed`, user dùng "Xác nhận lại" sau.
  Chỉ những id thuộc lô Shopee trả lỗi mới được kết luận `notDeleted` ngay với `verified:true`. Nếu trong cùng lượt vừa có id chưa kết
  luận vừa có id đã rõ thì cả lượt báo `verified:false`. Luồng xác nhận lại vẫn kết luận dứt khoát: vắng cả live lẫn nháp → `deleted`,
  còn → `notDeleted`.
- **S4 (B).** `checkDeleteLive` hỏi `unconfirmed` độc lập với kết quả `pending`: `pending` có trả 409 thì nút "Xác nhận lại" vẫn hiện.
- **S5 (A).** Thêm test khoá hạn 24 giờ ở `GET current`: yêu cầu quá hạn, chỉ gọi `current`, không gọi `pending` → phải ra `cancelled`.

**Vòng sửa 3 (sau phản biện vòng 3 2026-11-27, phiên chính chốt): BỎ HẲN ngoại lệ "shop bán chậm"**

- Lý do: hai vòng vá liền vẫn còn lỗ. Phản biện vòng 3 dùng probe cho thấy vẫn miễn được khi máy check đơn tắt 28/30 ngày, vì khoảng
  trống chia nhiều đoạn ≤ 14 ngày. Ở N = 180 vẫn qua với 13/180 ngày có dữ liệu. Với N ≤ 14 thì không bao giờ bật được `long-order-gap`.
  Ngoại lệ này do phiên chính tự thêm, user chưa yêu cầu. User muốn có thì làm lại sau, có thiết kế riêng.
- **T1 (A).** Bỏ ngoại lệ ở mọi nơi:
  - Bỏ ô tick trên app, `ChiCoCanhBaoKhoangTrong` và `AllowOrderGap` (DTO hai bản, HubClient, service, VM).
  - Bỏ cột `allow_order_gap` khỏi migration 11 (chưa deploy nên sửa thẳng migration 11 được).
  - `Chan` không còn tham số miễn: mọi cảnh báo đều chặn xoá.
- **T2 (A).** Khoảng trống quay về đo bằng `LongestGap` cũ (gồm đoạn đầu cửa sổ, giữa các đơn, và đoạn cuối tới `now`):
  `> 7 ngày` → `order-gap`.
  - Bỏ `LongestInnerGap` / `KhoangTrongGiuaDonDaiNhat` / `long-order-gap` / `KhoangTrongDonDai`.
  - Cách này cũng sửa luôn việc app mới chạy với Hub cũ mất cảnh báo khoảng trống, vì Hub cũ có trả `LongestGap`.
- **T3 (A).** `stale-orders` / `DonMoiNhatQuaCu`: tính từ đơn **không huỷ** mới nhất có giờ ≤ `now` (bỏ qua đơn giờ tương lai), không
  dùng `OrdersTo`. Giữ ngưỡng `> 7 ngày`. Test ca chỉ còn đơn huỷ đổ về, và ca có một đơn mang giờ tương lai.
- **T4 (B).** S3 thu hẹp "lô Shopee lỗi rõ":
  - Chỉ tính là lỗi rõ khi HTTP 200 kèm `code` / `error` là số khác 0, hoặc HTTP 429 / 403.
  - Còn lại (5xx, body không phải JSON, 200 mà thiếu `code`, lỗi mạng) → chưa kết luận → `verified:false`.
  - Sửa chữ báo user ở `content.js` cho khớp.
- Test song song hai phía với các ca probe vòng 3:
  - hai đợt đơn dồn (N = 30, 28/30 ngày trống);
  - N = 180 cứ 14 ngày có 2 đơn;
  - N = 10 với 20 đơn dồn trong 1 ngày;
  - chỉ còn đơn huỷ;
  - có đơn giờ tương lai.
  Cả năm ca đều phải bị chặn.
- **T5 (A, thêm sau báo cáo thợ).** Luật khoảng trống cố định `> 7 ngày` không co theo N. Với N ≤ 14 mà đơn dồn vào giữa cửa sổ (N = 10,
  20 đơn ở ngày −5) thì không có cảnh báo nào. Vì vậy yêu cầu xoá cần **`Days ≥ 30`** (`SellerShopLimits.MinDeleteDays = 30`, có ở
  hai bản DTO):
  - Hub: `POST` trả 400 `days-too-short`; `pending` cũng kiểm lại.
  - App: nút mờ kèm lý do "Chỉ xoá được khi lọc từ 30 ngày trở lên". Màn lọc vẫn dùng mọi số ngày như cũ.

**Kết quả đợt 2 (2026-11-27). XONG code + 4 vòng phản biện, chưa commit, chưa deploy, chưa thử thật:**
- **Nghiệm thu vòng sửa 3:** ĐẠT. Build 0 warning ở `ShopeeWorkspace.sln`, `ShopeeHub.sln`, `Shopee.Upload` và `Shopee.Upload.Tests`. Test: Hub
  616 (Postgres thật), Upload 269, Core 2301 (bỏ `MucDocMotMinh`), node 239.
- **Phản biện vòng 4:** không còn lỗi chặn.
  - Đã sửa thêm: `TiLeKhop` bỏ đơn giờ tương lai, và thẻ `</summary>` trong DTO.
  - Chấp nhận rủi ro: máy check đơn chỉ bật 1 ngày/tuần thì không có cảnh báo nào (SO-TAY P-20261127-1).
- **Trước khi dùng thật:**
  - Deploy Hub (migration 10 + 11) và reload extension. Phát hành app.
  - Xoá thử 1–2 SP trên một shop thật, đọc log `[seller-sync] delete_product (live)` để có response mẫu, và xem SP đã xoá còn ở tab nào
    (SO-TAY P-20261127-3).

#### Đợt 2b: xoá thủ công, không cần lọc (user yêu cầu 2026-11-27, sau khi đợt 2 đã commit `fe42794` + deploy Hub)

**User chốt:**
- Product Man là app độc lập, phải dùng được cho mọi shop.
- Bộ lọc "Không bán được" vẫn cần ghép shop check đơn như cũ.
- Ngoài đường lọc, phải xoá được SP **mà không qua bước lọc**: tick bất kỳ SP nào rồi xoá.
- (Đề xuất để sau, chờ request của user: lấy số bán từ Seller Centre, qua báo cáo "Hiệu quả sản phẩm" hoặc danh sách đơn, để bỏ hẳn bước
  ghép.)

**Thiết kế:**
- **Hai chế độ yêu cầu xoá**, lưu ở cột `mode`:
  - `unsold`: đường lọc của đợt 2, giữ nguyên mọi chốt.
  - `manual`: xoá thủ công.
- **Hub:**
  - Migration **12** (migration 11 đã deploy): `seller_shop_delete_requests.mode text NOT NULL DEFAULT 'unsold'`, idempotent.
  - `SellerShopDeleteCreateRequest` thêm `string? Mode = null` (null / thiếu = `unsold`, tương thích app cũ).
  - `SellerShopDeleteRequestInfo` và `SellerShopDeletePending` thêm `string Mode` ở cuối, có mặc định. Hằng `SellerShopDeleteModes { Unsold,
    Manual }`. Thêm **giống hệt** vào hai bản DTO.
  - Mode lạ → 400 `mode`.
- **Chế độ `manual` ở Hub** (cả `POST` lẫn `pending`):
  - **Không** đòi ghép shop check đơn, **không** đọc sales, **không** áp `SellerShopDataWarnings`, **không** kiểm `Days ≥ 30`, **không**
    kiểm `orders-shop-changed`. `Days` gửi 0 và Hub lưu 0.
  - Vẫn giữ: id phải thuộc shop; lọc lại `not-found` / `gone` / `not-live` (luật thuần riêng hoặc tách phần không cần sales khỏi
    `SellerShopDeleteRules`); tối đa 1000 SP, không trùng id; hết hạn 24 giờ; mỗi shop 1 `pending` (yêu cầu `manual` mới huỷ `pending`
    cũ, kể cả `unsold`, và ngược lại); `result` / `verified` / `unconfirmed` / gỡ cứng như cũ.
  - R7 (gộp SP đã xoá vào tỉ lệ khớp) áp cho mọi mode.
- **App, màn "Đồng bộ Shopee":**
  - **Lọc tắt** → chế độ thủ công:
    - Cột ô tick hiện cho **mọi dòng SP đang hoạt động và chưa mất**. Dòng khác (bản nháp, đã mất, trạng thái khác) không tick được: ô mờ
      hoặc ẩn.
    - Có "Chọn tất cả (N)" (chỉ dòng tick được đang hiện trên lưới), "Bỏ chọn", "Đã chọn X SP", và nút **"Xoá X SP đã chọn khỏi
      Shopee"**.
    - Không cần ghép shop. Không bị chặn bởi cảnh báo dữ liệu bán.
  - **Lọc bật và áp được** → chế độ `unsold` như đợt 2 (nút "Yêu cầu xoá…", mọi chốt cũ).
  - Lọc bật mà không áp được → như cũ (lưới rỗng kèm lý do, không có ô tick).
  - Đổi chế độ, đổi shop hoặc "Làm mới" thì xoá tập chọn. Tập chọn vẫn chỉ gồm SP đang hiện trên lưới (ô tìm kiếm / tab như cũ).
  - **Hộp xác nhận ở chế độ thủ công:** tên shop, shop_id, số SP, 5 SKU đầu, câu **"Xoá thủ công — KHÔNG kiểm số liệu bán, SP đang bán
    chạy cũng bị xoá"**, "không hoàn tác được", "hết hạn sau 24 giờ", và hướng dẫn mở extension. Không đọc lại sales.
  - Khối trạng thái yêu cầu ghi rõ chế độ, ví dụ "(thủ công)".
- **Extension:**
  - Đọc `mode` từ `pending` / `current` (thiếu = `unsold`).
  - Tóm tắt ghi rõ "Xoá THỦ CÔNG theo yêu cầu app (không kiểm số bán)" hoặc "Xoá SP không bán được". Còn lại giữ nguyên (gõ số, Items ∩
    live, kiểm Hub mỗi lô, đọc lại, `verified`).
  - Mode lạ → từ chối, không xoá.
- **Test:**
  - Hub: `manual` không cần ghép, không bị cảnh báo chặn, `Days` 0 hợp lệ, vẫn lọc gone / not-live / not-found, vẫn 1 `pending`, mode
    lạ 400, thiếu mode = `unsold` (giữ mọi chốt cũ), migration 12 idempotent.
  - App: lọc tắt có ô tick cho dòng live, dòng không live không tick được, nút xoá thủ công, xác nhận, không gọi sales, đổi chế độ xoá
    tập chọn; lọc bật vẫn như đợt 2.
  - Extension: hiện đúng chế độ, mode lạ bị từ chối.
  - Hai bản DTO khớp từng byte.

#### Đợt 2c: bố trí lại extension + tải lại trang sau thao tác thành công (user yêu cầu 2026-11-27)

**Bối cảnh:** lần xoá thật đầu tiên (yêu cầu #1, shop ngxuanmui, 2 SP, chế độ thủ công) chạy trọn:
- Lượt xoá ra "chưa xác nhận" vì Shopee chậm cập nhật danh sách.
- "Xác nhận lại" sau đó báo đã xoá 2/2, và Hub gỡ 2 dòng.

User muốn hai việc:
- bố trí lại các thao tác trên trình duyệt cho hợp lý;
- sau mỗi thao tác thành công thì tải lại trang Seller Centre.

**Bố trí mới.** Popup và nút nổi dùng cùng thứ tự và cùng tên khối:
1. **Đồng bộ:** nút "Đồng bộ SP" (chính, cam). Popup có thêm "Cài đặt Hub" dạng nút phụ nhỏ / link, không chiếm cả dòng.
2. **Yêu cầu từ app** (đưa lên ngay dưới Đồng bộ, chỉ hiện khi có việc):
   - "App yêu cầu xoá N SP — thủ công / không bán được" + nút "Xem & xoá";
   - "Xác nhận lại lần xoá trước";
   - cảnh báo kết quả chưa báo được Hub;
   - panel gõ số và nút Dừng.
   Không có việc gì thì ẩn cả khối.
3. **Bản nháp:** "Hiển thị tất cả bản nháp" (xanh), kèm panel và nút Dừng như cũ.
4. **Vùng nguy hiểm** (dưới cùng, viền đỏ): "Xoá tất cả bản nháp", kèm panel và nút Dừng.
5. **Kết quả:** một ô kết quả chung đặt **dưới khối của thao tác vừa chạy**, hoặc một ô cố định ngay dưới "Đồng bộ". Chọn một cách và dùng nhất quán. Không để chữ kết quả lẫn giữa các nút như hiện nay.

Rút gọn đoạn giới thiệu đầu popup (1–2 câu). Giữ nguyên màu ý nghĩa: cam là đọc, xanh là đăng, đỏ là xoá.

**Tải lại trang sau thao tác THÀNH CÔNG.** Chỉ tải lại khi:
- thao tác do user bấm (popup hoặc nút nổi), không phải việc tự chạy;
- kết quả trọn vẹn: không dừng giữa chừng, không lỗi, không `verified:false`, đồng bộ sau đó cũng ok.

Áp dụng cho:
- "Đồng bộ SP" (ok);
- "Hiển thị tất cả bản nháp": lượt chạy hết, không lô lỗi; có SP lỗi riêng thì vẫn coi là xong lượt;
- "Xoá tất cả bản nháp": xoá hết, đọc lại xác nhận;
- "Xoá SP theo yêu cầu app": `verified:true`, đã báo Hub được;
- "Xác nhận lại lần xoá trước": `verified:true`, báo Hub ok.

Không tải lại khi:
- dừng, lỗi, chưa xác nhận, Huỷ, chỉ chuẩn bị kế hoạch, chép SKU;
- có kế hoạch khác đang chờ xác nhận, hoặc có lượt khác đang chạy.

**Cách tải lại:**
- Thứ tự: xong việc → nhả khoá chung giữa các tab → `sendResponse` cho popup (nếu thao tác từ popup) → lưu chữ kết quả vào
  `sessionStorage` của tab, kèm thời điểm và tên thao tác → chờ khoảng 1,5 giây cho user kịp thấy → `location.reload()`.
- Sau khi tải lại: nếu `sessionStorage` có kết quả không quá 2 phút thì hiện lại trong ô kết quả của nút nổi, thêm dòng "(đã tải lại
  trang)", rồi xoá khỏi `sessionStorage`.
- Popup vẫn mở: hiện chữ kết quả từ response, thêm "Đang tải lại trang Seller Centre…". Mất kết nối tạm với content trong lúc trang
  tải lại thì không báo lỗi đỏ.
- Không bao giờ tải lại khi `busy` / có session đang chạy, và không có vòng lặp (vào trang không tự chạy thao tác nào).

**Test:**
- Quyết định "có tải lại hay không" là **hàm thuần**, test ma trận ca: từng thao tác × ok / dừng / lỗi / `unverified` / huỷ.
- Tải lại được gọi qua một hàm chèn vào được (để test), đúng thứ tự (nhả khoá trước).
- `sessionStorage` lưu và hiện lại đúng, kết quả quá 2 phút thì bỏ.
- Popup không báo lỗi đỏ khi trang đang tải lại.
- `extension-files` khớp các id / class mới. Mọi test cũ xanh.

**Kết quả 2b + 2c (2026-11-27). Chưa commit:**
- **2b:**
  - Nghiệm thu ĐẠT 14/14; phản biện không còn lỗi chặn. Sau phản biện đã sửa: V1 tắt lọc lúc đang đọc lại thì huỷ, ô lọc và ô tick
    bị khoá; N1 trần 1000; N3 báo "Hub chưa cập nhật"; N2 nhãn lý do loại.
  - Hub đã deploy (migration 12), app desktop đã cập nhật.
  - Yêu cầu thật #1 (thủ công, 2 SP): xoá 2/2 qua "Xác nhận lại", Hub gỡ 2 dòng.
- **2c:**
  - Nghiệm thu vòng 1 KHÔNG ĐẠT: 3 nút nổi không tải lại trang. Đã sửa, gom cả 5 nút qua `floatAction`.
  - Phản biện không chặn. Sau phản biện đã sửa:
    - V1: test giữ hẹn giờ 1,5 giây.
    - V2: hiển thị có SP lỗi thì không tải lại.
    - N1: nối chữ kết quả, chỉ giữ một hẹn giờ.
    - N2: cờ `reloadingNow` chặn thao tác mới.
    - N4: "Xác nhận lại" còn `notDeleted` thì không tải lại.
  - node 280/280 xanh.
  - Chỉ cần reload extension, không đụng Hub / app.

**Tiêu chí nghiệm thu đợt 2:**
- Build 0 warning: `workspace/ShopeeWorkspace.sln`, `suite/server/ShopeeHub.sln`.
- Test cũ + mới xanh: `workspace/tests`, `suite/server/Shopee.Hub.Web.Tests` (ghi rõ HTTP test có chạy thật hay bị skip vì thiếu
  Postgres), và `node --test "extensions/shopee-seller-sync/tests/*.test.mjs"` từ `workspace/`.
- Hai bản DTO / route khớp từng byte ở phần thêm.
- Migration 10 idempotent.
- Không đường nào gửi id ngoài `Items` của Hub, và không đường nào báo `deleted` khi chưa đọc lại live thành công.

### GĐ13: Tự động "Hiển thị" bản nháp, có chống trùng (đề xuất 2026-11-20). CHỜ request của nút Hiển thị

- Chạy trong extension đồng bộ, sau khi đồng bộ xong (cần cả danh sách live lẫn draft của GĐ10).
- Với mỗi bản nháp:
  - SKU đã có SP **đang hiển thị** trong shop → không hiển thị, đánh dấu "trùng, nên xoá";
  - nhiều bản nháp cùng SKU → chỉ hiển thị 1;
  - chưa đủ điều kiện (theo `validation_flag` / `qc_score`, hoặc nút mờ) → bỏ qua, ghi lý do;
  - còn lại → hiển thị, có nghỉ ngẫu nhiên giữa các SP.
- Xong thì đồng bộ lại để xác nhận.
- Kết quả từng SP ghi lên Hub.
- **Cần:** request / response khi bấm "Hiển thị" một bản nháp; nghĩa của `validation_flag` (ví dụ 15 hay 31), dựng bằng cách so
  bản nháp bấm được với bản nháp bị mờ.

### GĐ12: Cập nhật lại SP đã đăng qua "Cập nhật hàng loạt" (đề xuất 2026-11-20). CHỜ file mẫu có dữ liệu

- **Ý tưởng:** sau khi đồng bộ (GĐ10), app biết itemId mới ↔ SKU.
  1. User tải các file "Cập nhật hàng loạt" (thông tin cơ bản / thông tin bán hàng / hình ảnh) từ Shopee.
  2. App điền giá trị mới, khớp theo `product_id` / SKU:
     - tên, mô tả lấy từ Excel đã sửa;
     - giá theo luật GĐ8d;
     - ảnh lấy link Hub.
  3. User đẩy file lại lên Shopee.
- **Giới hạn đã biết:**
  - file chỉ gồm SP **đang hiển thị**, không gồm Bản nháp;
  - không có cột video.
- **Shop thử (chỉ có bản nháp) tải về ra file rỗng.** Cần một file có dữ liệu (bấm Hiển thị 1–2 SP, hoặc lấy từ shop thật) để xem
  cột của cả 3 loại, nhất là "thông tin bán hàng".
- **2026-11-20: đã có file "thông tin cơ bản" của shop thật** (`mass_update_basic_info_1831528746_20261120095553.xlsx`):
  - 1 sheet `Sheet1`, 3.006 dòng; dòng 1 mã cột, dòng 3 tiêu đề, dữ liệu từ **dòng 7** (khoảng 3.000 SP đang hiển thị).
  - Cột: A `et_title_product_id` (itemId, vd 58171173046) · B `et_title_parent_sku` (vd `B78981`) ·
    C `et_title_product_name` · D `et_title_product_description` · E `et_title_reason` (Shopee ghi lý do thất bại).
  - Dòng 2: `basic_info | <hash> | 0 | <shop_id 1831528746> | {"search_condition":{}}` → giữ nguyên khi ghi lại.
  - SKU shop thật đúng dạng `B#####` ⇒ khớp thẳng với SKU Excel nguồn; itemId có sẵn ở cột A, không cần đồng bộ trước
    mới làm được phần tên / mô tả.
  - ⇒ Phần **tên / mô tả** của GĐ12 làm được: app đọc file này, tra SKU trong Excel đã sửa, ghi C/D, giữ A/B và dòng 1–6.
    SKU không có trong Excel thì để nguyên dòng. Nên chỉ giữ lại dòng có thay đổi (file nhỏ, Shopee xử lý nhanh) —
    **cần thử** Shopee có nhận file bớt dòng không.
  - ~~Còn chờ file "thông tin bán hàng" và "hình ảnh"~~ → đã có, xem dưới.
- **2026-11-20: đủ 4 loại file của shop 1831528746.** Cả 4 có chung khuôn: dòng 1 mã cột, dòng 2
  `<loại> | <hash riêng từng loại> | 0 | <shop_id> | {"search_condition":{}}`, dòng 3 tiêu đề, dòng 4–6 ghi chú, dữ liệu từ dòng 7.
  - **`sales_info` (thông tin bán hàng):** tải về là **file zip 5 phần** (1.xlsx…5.xlsx, 650/700/650/750/250 SP). Cùng mã cột, cùng
    hash. Một SP không bao giờ bị cắt sang 2 phần.
    - Mỗi **phân loại một dòng** (23.561 dòng / 3.000 SP; 34 SP không phân loại; SP nhiều nhất 100 phân loại).
    - Cột: `et_title_product_id`, `et_title_product_name`, `et_title_variation_id` (mã phân loại Shopee),
      `et_title_variation_name` ("Đen Chấm Bi,S dưới 49kg" — 2 nhóm nối bằng dấu phẩy), `et_title_parent_sku` (chỉ ở dòng đầu
      của SP), `et_title_variation_sku`, `et_title_variation_price` (bắt buộc, 1.000–120.000.000), `ps_gtin_code`,
      `et_title_variation_stock` (bắt buộc), `et_title_reason`.
    - Giá hiện tại: 2.999/3.000 SP cùng một giá cho mọi phân loại. So với Excel nguồn: 2.880 SP = "giá bán", 15 SP = "giá gốc",
      20 SP khác, 63 SKU không có trong Excel.
    - ⇒ Cập nhật giá theo luật GĐ8d làm được: đọc từng dòng, cộng chênh (giá bán − giá gốc) theo SKU. Ghi lại vẫn tách 5 file.
  - **`media_info` (hình ảnh):** 1 sheet, 99 cột.
    - `ps_item_cover_image` (bắt buộc), `ps_item_image.1..8`, `ps_new_size_chart` (mã mẫu bảng size, shop này để trống hết),
      `et_title_size_chart` (ảnh bảng size, 3.000/3.000 SP có, 1.437 ảnh khác nhau).
    - `et_title_variation_1` + `et_title_option_N_for_variation_1` (**Không thể chỉnh sửa**) +
      `et_title_option_image_N_for_variation_1` (tuỳ chọn), N tới 41. **Không có nhóm 2.**
    - Link hiện tại là `https://cf.shopee.vn/file/sg-11134201-…`.
    - ⇒ Đổi ảnh sang link Hub `/api/v/<token>` (ảnh động đổi MD5 theo shop) làm được. Phân loại chỉ thay được ảnh, không đổi
      tên.
  - **`dts_info` (thời gian chuẩn bị hàng):** cột `et_title_product_dts` cùng 2 cột chỉ đọc; shop này 3.000/3.000 SP = 2 ngày.
    Không cần làm.
  - **SKU của shop:** 3.000 SP, 2.978 SKU khác nhau. **19 SKU trùng trong shop** (vd `B24527` ×4, `N0027` ×3), và có SKU
    dạng `N00xx` không theo `B#####`. 2.915/2.978 SKU có trong Excel nguồn.
    - ⇒ GĐ10 không được giả định SKU luôn là `B\d{5}`.
    - ⇒ Khi cập nhật, khớp theo **`product_id`** (cột A, duy nhất), dùng SKU để tra Excel. SKU trùng thì mỗi SP cùng nhận
      dữ liệu của SKU đó, có cảnh báo.

### GĐ0b: ĐẠT (2026-11-19)

Shopee kéo được ảnh bảng size từ `api.schedra.net`.

## 5. Tiêu chí nghiệm thu

- [ ] GĐ0 xác nhận Shopee nhận file sửa XML (có ghi lại kết quả thật trong plan này).
- [ ] `dotnet build workspace/ShopeeWorkspace.sln -c Release` và Hub build xanh. Test cũ + mới xanh.
- [ ] App Update cũ, Scrape, Harvest không đổi hành vi (diff ở file dùng chung chỉ thêm, không sửa nhánh cũ).
- [ ] Chạy thật 1 tài khoản seller × 5 SP (gồm SP không biến thể, 2 nhóm, SP 70 lựa chọn): SP lên Shopee đúng ngành,
      đúng tên/giá/biến thể/ảnh; sổ đăng đúng trạng thái; chạy lại không đăng trùng.
- [ ] Rút proxy, hoặc key Kiot hết hạn: tài khoản dừng, **không có request nào ra bằng IP máy** (kiểm bằng log IP).
- [ ] Profile chưa đăng nhập: dừng tài khoản đó, không bấm gì trên Shopee.

## 6. Rủi ro & lưu ý

- **Proxy Kiot với tài khoản seller (câu user hỏi):** theo code hiện có, IP của key Kiot chỉ giữ khoảng 30 phút
  (`KiotProxyClient.cs`, `/current` "sticky ~30'"), hết hạn phải lấy IP mới.
  - Hệ quả: mỗi lần chạy, tài khoản seller sẽ đăng nhập từ một IP khác.
  - IP Kiot là IP dân cư dùng chung pool, nên có thể đã từng được tài khoản Shopee khác dùng. Shopee hay phản ứng với
    đổi IP bằng cách bắt xác minh lại (OTP/email), đăng xuất phiên, hoặc gắn cờ nhiều tài khoản cùng đi qua một IP.
  - Rủi ro này nhỏ với tài khoản dùng thử, nhưng **lớn với shop thật**.
  - Khuyên: **mua proxy tĩnh riêng cho từng tài khoản** (IP tĩnh dân cư/ISP Việt Nam, 1 IP – 1 tài khoản).
  - Nếu tạm dùng Kiot: chọn **region cố định** (không `random`) và chỉ đổi IP khi hết hạn. App sẽ dừng tài khoản khi bị
    văng đăng nhập, không tự đăng nhập lại.
  - Thiết kế GĐ4 nhận cả hai kiểu, nên đổi dần từng tài khoản không cần sửa code.
  - **Cập nhật 2026-11-17:** user chọn gói "Đổi IP VIP - VN" (IP không hết hạn), 1 key cho mọi shop, đổi IP mỗi khi
    sang shop. Cách này tách các shop khỏi nhau (không có 2 shop nào chạy trên cùng IP liền nhau). Đổi lại, mỗi lần chạy
    mỗi shop lại thấy một IP mới. Nếu shop hay bị đòi xác minh thì chuyển các shop đó sang key riêng, giữ IP lâu
    (gói cho phép), không phải sửa code.
- **Chạy cùng app check đơn (2026-11-18):** ở chế độ `Direct`, Shopee thấy cùng một shop từ 2 IP (IP máy qua subaccount
  của check đơn, IP Kiot qua tài khoản chính). User chấp nhận vì hai đường đăng nhập bằng hai tài khoản khác nhau.
  Shop nào hay bị đòi xác minh thì chuyển sang `Subaccount` (GĐ7) hoặc key Kiot riêng giữ IP lâu.
- Shopee có thể đổi file mẫu (thêm hoặc bớt cột). Writer đọc mã cột ở dòng 1 nên chịu được việc đổi thứ tự. Cột bắt buộc
  mới thì báo lỗi rõ.
- File mẫu basic **không có thương hiệu / thuộc tính**. Ngành hàng có thuộc tính bắt buộc có thể làm SP rơi vào trạng
  thái "cần bổ sung". Theo dõi ở GĐ0. Nếu nhiều, mở GĐ sau dùng "Cập Nhật Thuộc Tính".
- Ảnh lấy URL từ CDN Shopee của shop khác. Shopee có thể từ chối ảnh trùng ("không được sao chép với các danh sách
  khác"). GĐ0 sẽ lộ ra.
- Giá lấy `price_before_discount`. Nếu muốn đăng theo giá đang bán, hoặc nhân hệ số, thì thêm vào `Defaults` sau.
- Cột `cat_id` trên Hub (do `ShopeePdpParser` ghi) là **ngành cấp 1**, không phải ngành lá. Bước đăng phải lấy ngành từ
  `raw`, không dùng cột đó.

## Từ điển thuộc tính từ get_attribute_tree (2026-11-26)

### Phát hiện

- SP đăng lên bị Shopee làm mờ nút "Hiển thị" vì thiếu thuộc tính. Từ điển tay `AttributeDictionary.json` gần như
  rỗng cho ngành thời trang, nên mapper bỏ gần hết thuộc tính.
- Danh sách bản nháp `get_draft_product_list` trả `validation_flag`. Bit 16 bật = bấm "Hiển thị" được. Chỉ SP điền đủ
  thuộc tính (như B60457) mới có bit này.
- Các ngành 100353 / 100356 / 100378 không có thuộc tính mandatory / `is_key_attr`.
- Shopee có API `get_attribute_tree` trả `value_id` + tên EN + tên VN. Đã tải cho 2105 ngành lá: 1660 thuộc tính, 0 xung
  đột. Một thuộc tính dùng chung một bộ giá trị ở mọi ngành.
- `value_id` (`val_id`) trong dữ liệu Hub trùng `value_id` của cây thuộc tính.
- Hub ghi "China" còn cây ghi "Mainland China" (cùng value_id 35, VN "Trung Quốc"). Khớp theo chữ EN không ra, phải tra
  theo `val_id`.

### Cách làm trong code

- `Shopee.Core/MassUpload/AttributeTree.vi.json` (nhúng, `WithCulture="false"` vì ".vi" trong tên file bị MSBuild hiểu
  là culture): dạng `{"meta":{...},"attributes":{"<attrId>":{"en","vi","values":{EN:VN},"ids":{valueId:VN}}}}`.
- `AttributeDictionary.Default` = `Merge(AttributeDictionary.json, AttributeTree.vi.json)`: file gõ tay THẮNG khi trùng
  (mã thuộc tính, EN không phân biệt hoa thường) và khi trùng value_id; luật mẫu lấy của file gõ tay; thêm
  `TryTranslateById(attrId, valId, out vn)`.
- `MassUploadMapper.MapAttributes`: sau Direct + dịch EN thất bại, tra theo `val_id` khi giá trị không tách nhiều phần,
  hoặc khi không phần nào giải được. Với giá trị nhiều phần mà có phần tự dịch được ("Lace, Linen", val_id chỉ ứng với
  phần đầu) thì đi đường dịch EN từng phần, không dùng val_id. Cột kiểu danh sách vẫn phải khớp danh sách của mẫu.

### Vòng 2: lọc dữ liệu xấu của file sinh và thứ tự ưu tiên (2026-11-26)

- `AttributeDictionary.LoadGenerated` lọc khi nạp: bỏ VN rỗng / "nan" / "null" / "undefined" (cả `values` lẫn `ids`; có
  Sheepskin → nan ở 100134 và 3 vị Flavour ở 100249), gộp khoảng trắng thừa trong VN; ở 100037 loại ĐÍCH DANH value_id 175
  và khoá EN "Europe & America" (Shopee đặt tên VN sai "Nhật Bản", trùng value_id 1 "Japan"). Các cặp trùng tên VN khác
  (142 England / 167 UK → "Anh") cùng nghĩa nên giữ; hai khoá EN chỉ khác hoa thường mà VN khác nhau thì bỏ cả hai khỏi
  bảng EN (vẫn giữ ở `ids`).
- Thứ tự tra theo chữ EN: cặp gõ tay → luật mẫu gõ tay → cặp file sinh (nên "18 Months" ra "18 tháng", không phải "18 Months").
  Giá trị MỘT phần có `val_id` thì `val_id` (file sinh, vì file gõ tay không có `ids`) thắng cặp gõ tay. Kết quả có cờ `fromTree`.
- Mapper, cột tùy chỉnh (không phải danh sách): tên VN lấy từ file sinh THEO CHỮ EN chỉ được nhận khi nằm trong danh sách ánh xạ
  của mẫu cho ngành đó (so bằng `AttributeKey`, ghi đúng chuỗi của mẫu); không có hoặc danh sách rỗng thì coi như chưa giải
  được. Tên VN lấy THEO `val_id` thì nhận luôn: có trong danh sách ánh xạ thì ghi đúng chuỗi của mẫu, không có thì ghi chính tên
  VN đã làm sạch (vd Polyester val 1168, Hong Kong val 156 → "Hồng Kông" ở ngành 100353). Cột danh sách luôn phải thuộc danh sách
  của mẫu. Cặp / luật mẫu gõ tay không bị chặn.
- Giá trị MỘT phần có `val_id`: khớp thẳng mẫu → `val_id` → dịch chữ EN. Nhiều phần: chữ EN từng phần như cũ, `val_id` chỉ
  làm dự phòng khi không phần nào giải được.
- Cột tùy chỉnh nhiều phần có `val_id` khác 0 và ít nhất 1 phần giải được: giữ các phần giải được, bỏ phần còn lại kèm
  cảnh báo + missing (như cột danh sách). `val_id` 0 (chữ tự gõ) giữ luật cũ: ghi nguyên chuỗi.
- Khi phải cắt theo số giá trị tối đa, "Others"/"Khác" xếp xuống cuối trước khi cắt.

### Sinh lại file `AttributeTree.vi.json`

Mở tab banhang.shopee.vn (đã đăng nhập), dán script dưới đây vào Console (chỉ đọc), nó tải về `attr-dict.json`. Xoá
`meta.sample` rồi chép đè lên `workspace/src/Shopee.Core/MassUpload/AttributeTree.vi.json` (giữ 1 dòng JSON), build lại.
Xung đột (`meta.conflicts`) bây giờ tính theo khoá EN viết thường và theo value_id. Phiên bản lần tải 2026-11-26 chưa được
tính theo cách này nên có sẵn 2 cặp trùng hoa thường (100133 "Paraben-Free"/"Paraben-free", 100249 "Mango"/"mango").
Đừng sửa tay file sinh: code lọc lúc nạp (xem mục dưới).

```js
// Chạy trong Console tab banhang.shopee.vn (đã đăng nhập). Chỉ đọc. Tải về attr-dict.json.
(async () => {
  const cds = (document.cookie.match(/(?:^|;\s*)SPC_CDS=([^;]+)/) || [])[1] || "";
  const q = `SPC_CDS=${cds}&SPC_CDS_VER=2`;
  const get = async u => (await fetch(u, { credentials: "include" })).json();
  const tree = await get(`/api/v3/category/get_category_tree/?${q}&version=1.0.1`);
  const leaves = new Set(), sample = [];
  const walk = n => {
    if (Array.isArray(n)) return n.forEach(walk);
    if (!n || typeof n !== "object") return;
    const kids = n.children || n.sub_categories || [];
    const id = n.id ?? n.category_id;
    if (id && (n.display_name || n.name) && !kids.length && n.has_children !== true) { leaves.add(id); if (sample.length < 3) sample.push(n); }
    Object.values(n).forEach(v => v && typeof v === "object" && walk(v));
  };
  walk(tree.data);
  console.log("ngành lá:", leaves.size);
  const dict = {}, conflicts = [], failed = [], seen = {}; // seen: khoá EN viết thường → VN, để bắt xung đột hoa thường ("Mango"/"mango")
  const add = a => {
    const e = dict[a.attribute_id] ??= { en: a.name, vi: a.display_name, values: {}, ids: {} };
    for (const v of a.children || []) {
      if (v.attribute_id) { add(v); continue; }
      const en = (v.name || "").trim(), vi = (v.display_name || "").trim();
      if (!v.value_id || !vi) continue;
      if (en) {
        const k = a.attribute_id + "|" + en.toLowerCase(), old = seen[k];
        if (old !== undefined && old !== vi) conflicts.push([a.attribute_id, en, old, vi]);
        seen[k] = old ?? vi; e.values[en] = vi;
      }
      const oldId = e.ids[v.value_id];
      if (oldId !== undefined && oldId !== vi) conflicts.push([a.attribute_id, "id:" + v.value_id, oldId, vi]);
      e.ids[v.value_id] = vi;
      for (const s of v.children || []) if (s.attribute_id) add(s);
    }
  };
  const ids = [...leaves];
  for (let i = 0; i < ids.length; i += 20) {
    const b = ids.slice(i, i + 20);
    try {
      const j = await get(`/api/v3/category/get_attribute_tree?${q}&category_ids=${b.join(",")}`);
      if (j.code !== 0) failed.push([b.join(","), j.code, j.message]);
      else for (const c of j.data?.list || []) for (const a of c.attribute_tree || []) add(a);
    } catch (e) { failed.push([b.join(","), String(e)]); }
    if (i % 200 === 0) console.log(i, "/", ids.length);
    await new Promise(r => setTimeout(r, 300));
  }
  const out = { meta: { at: new Date().toISOString(), leaves: ids.length, attrs: Object.keys(dict).length, failed, conflicts, sample }, attributes: dict };
  const a = document.createElement("a");
  a.href = URL.createObjectURL(new Blob([JSON.stringify(out)], { type: "application/json" }));
  a.download = "attr-dict.json"; a.click();
  console.log("xong:", out.meta.attrs, "thuộc tính,", failed.length, "lô lỗi,", conflicts.length, "xung đột");
})();
```

### Việc còn mở

- Kiểm thật trên Shopee: đăng thử vài SP, đọc `validation_flag` của bản nháp (bit 16) xem có bấm "Hiển thị" được không.
- Nếu SP ít thuộc tính vẫn bị mờ: đợt sau điền mặc định an toàn (Petite / Rất lớn / Đặt theo yêu cầu = "Không";
  101067 / 101068 = "Đang cập nhật").

### Nguyên nhân thật của bản nháp mờ "Hiển thị": nhóm màu chuẩn 101054 (2026-11-26)

- Đã loại trừ: không phải thuộc tính (đủ thuộc tính vẫn mờ) và không phải Thương hiệu (cột để trống vẫn được Shopee lưu
  brand_id 0 "No brand"; ghi "0" vào cột cũng vẫn mờ).
- Đối chiếu 11 SP thật bằng `validation_flag` (bit 16 bật = bấm được):

  | Nhóm phân loại 1 trong file | Kết quả |
  |---|---|
  | `101054` + lựa chọn là mã (6252 Trắng, 9172 Be…) | mờ, mọi SP |
  | `101054` + lựa chọn lẫn mã và chữ (ca B20331) | mờ |
  | "Màu sắc" + tên tự đặt (kể cả nhóm 2 là `101056` / `6272`) | bấm được, mọi SP |
  | Cùng file, chỉ đổi F = "Màu sắc", G = Trắng / Be / Xanh dương nhạt / Xanh coban (giữ Size `101056`) | cả 2 SP hết mờ |

- Cách sửa: `VariationStandard.json` đánh dấu nhóm "Màu sắc" `"convert": false` (kèm ghi chú lý do); `VariationStandard.Apply` bỏ qua
  nhóm có cờ này, nên tên nhóm và lựa chọn giữ chữ gốc (đã cắt / chống trùng như thường). Dữ liệu mã 101054 giữ nguyên trong
  JSON để tra hoặc bật lại. Các nhóm khác chuẩn hoá như cũ: Size `101056` (S → 10302, M → 10301) chạy tốt.
- Ghi chú "phân loại chuẩn: x/y giá trị đổi sang mã" vẫn đúng: tổng vẫn đếm cả lựa chọn màu, số đã đổi không còn gồm màu.
