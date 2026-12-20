# Plan: App "Shopee Harvest" — cào toàn bộ dữ liệu sản phẩm Shopee, lưu Hub, bỏ BigSeller

- **Ngày:** 2026-11-15
- **Trạng thái:** chờ duyệt
- **Người lập:** phiên chính · **Người thực thi:** `opus-dev` (từng giai đoạn) → `nghiem-thu` → `phan-bien`

## 1. Bối cảnh & mục tiêu

App Scrape hiện tại là `workspace/src/Shopee.Scrape` (exe `ShopeeScrape.exe`, chỉ gọi
`Shopee.Workspace.Program.Run(WorkspaceRole.Scrape, args)`). Luồng: chia link (workbook hoặc Hub `product_rows`) cho
N cửa sổ Brave → mỗi Brave đăng nhập Shopee, đi proxy Kiot, nạp extension `extensions/shopee-scrape` → với từng link,
`content.js` bấm nút **Scrape của BigSeller** (extension "Product Copy") và chờ toast kết quả → BigSeller giữ dữ liệu.

**Mục tiêu:** một exe mới cùng khuôn, nhưng ở mỗi link **tự lấy toàn bộ dữ liệu sản phẩm** (JSON PDP của Shopee) và
**lưu lên Hub trung tâm** để giai đoạn sau up thẳng Shopee. Không bấm BigSeller, không cần đăng nhập BigSeller,
không cần extension Product Copy.

Đã chốt với user (2026-11-15):
- DB: **Hub trung tâm** (Postgres `ProductDb` trên `api.schedra.net`, code ở `suite/server/Shopee.Hub.Web`).
- Ảnh/video: **chỉ lưu URL**, không tải file (bỏ `VideoDownloader` trong app mới).
- **App exe riêng** (theo khuôn `Shopee.Scrape` / `Shopee.Update`).
- Nguồn link: **giống app Scrape** (BigSeller account × shop → workbook hoặc Hub `product_rows`).

Hiện trạng code liên quan (để thợ không phải dò lại):
- Engine dùng lại được gần như nguyên: `src/Shopee.Module.MultiBrave/**` (`ScrapeRunner`, `WorkAllocator`,
  `ScrapeFailurePolicy`, `BraveInstanceSession*`, `KiotProxyRotator`, `ShopeeSessionBootstrapper`, `SessionMonitor`,
  `RunnerExtensionRpc`, `RunnerSwLifecycle`, `PortCdpHub`), `src/Shopee.Core/Scrape/*` (`ScrapeLinkSource`,
  `ScrapeWorkbook`, `ScrapeChunkMath`, `ScrapeRestWindow`).
- Chỗ dính BigSeller phải tắt khi chạy chế độ Harvest:
  - `Engine/LauncherRunnerLoop.cs:174` gọi `ExecuteScrapeStepAsync`; nhánh `NeedLogin` `:258`; `onScrapeSucceeded` `:306`.
  - `Engine/BraveInstanceSession.RunnerLoop.cs:152` (`_bigSeller.WriteBackTokenAsync`) và các lời gọi `BigSellerTokenGuard`.
  - `Engine/BraveProfileManager.cs:122` (proxy-bypass bigseller) và `:145-158` (bắt buộc có Product Copy → throw).
  - Validate `HasCookie` BigSeller và xử lý needLogin ở ViewModel / `ScrapeRunner`.
- Workspace đã có tiền lệ đọc JSON PDP: `Shopee.Core/Scrape/ShopeeApiDataHelper.cs` + `PageCdpHelper.ExtractShopeeApiDataAsync`
  — nhưng JSON đó do **Product Copy của BigSeller** ghi vào `localStorage["shopee-api-data-*"]`. App mới KHÔNG dùng
  nguồn này; nó tự bắt response API PDP. Dùng lại được: `TryExtractShopeeItemId`, `CanonicalProductUrl`, `IsBlockedPageUrl`.
- Tiến độ đang khoá theo `CoordKey(BigsellerId, ShopId, Sheet, CoordOp.Scrape)` (`Shopee.Core/Coordination/ICoordinationHub.cs:8`)
  và `ScrapeProgressStore` (`%AppData%\…\scrape-progress.json`). App mới phải có **khoá riêng** để không đánh dấu nhầm
  dòng Scrape BigSeller là xong (và ngược lại).
- Hub: Postgres qua Npgsql, migration đánh số trong `schema_version` (`server/Shopee.Hub.Web/Data/ProductDb.cs`),
  endpoint sản phẩm ở `Api/ProductApiEndpoints.cs`, auth token client ở `Auth/ApiTokenAuthentication.cs`.
- Vì sao làm được mà không cần API BigSeller: `BigSellerFanOutClient` gửi BigSeller (`clientCrawl.json`) đúng `url` +
  `jsonData` = JSON PDP mà trình duyệt bắt được → BigSeller cũng chỉ dùng dữ liệu trang Shopee tự tải, không có API riêng.

### Kết quả khảo sát JSON thật (2026-11-15, trình duyệt đã đăng nhập Shopee)

Thử 3 SP: 2 áo thun nữ (100017›100099›100352, 16 và 9 model) + 1 lọ bút (100636›100721›101258, 12 model).
- Khi user click vào SP, **trang tự gọi** `GET /api/v4/pdp/get_pc?item_id=…&shop_id=…&display_model_id=…&tz_offset_in_minutes=420&detail_level=0…`
  (thấy 2 lần mỗi SP), trả 200, JSON 62–77 KB. Gọi lại thẳng `fetch('/api/v4/pdp/get_pc?item_id=&shop_id=&tz_offset_in_minutes=420&detail_level=0', {credentials:'include'})`
  từ trong trang cũng trả đủ dữ liệu.
- Hook gắn muộn bị mất khi trang tải lại (Shopee reload sau đăng nhập, `is_from_login=true`) → hook PHẢI là content
  script `document_start`.
- Đường dẫn trường (gốc `data`):

  | Cần cho đăng SP | Đường dẫn | Ghi chú |
  |---|---|---|
  | Tên | `item.title` | |
  | Mô tả | `item.description` (chữ) + `product_description.paragraph_list[]` (`type` 0 = chữ, 10001 = dòng trống, có `img_id` khi là ảnh) | 3 SP thử đều không có ảnh trong mô tả; `item.rich_text_description` = null |
  | Ảnh | `product_images.images[]` (id) → `https://down-vn.img.susercontent.com/file/{id}` | 9 ảnh/SP |
  | Video | `product_images.video.formats[].url`, `.default_format.url`, `.duration` (giây) | **Không** tin `item.item_has_video` (báo false dù có video) |
  | Biến thể | `item.tier_variations[]`: `name`, `options[]`, `images[]` (ảnh từng lựa chọn, chỉ ở tầng 1) | 1 hoặc 2 tầng |
  | Model | `item.models[]`: `model_id`, `name` ("Màu,Size"), `extinfo.tier_index[]`, `price`, `price_before_discount` | giá có thể khác nhau từng model |
  | Giá SP | `item.price_min/max`, `item.price_before_discount`, `product_price.price.single_value` | micro-VND: **chia 100000**; `price` đã gồm khuyến mãi → khi đăng nên lấy `price_before_discount` |
  | Danh mục | `item.categories[]` (`catid`, `display_name`, 3 cấp), `item.cat_id` | `fe_categories` là danh mục hiển thị, không dùng |
  | Thuộc tính | `item.attributes[]`: `id`, `name`, `value`, `val_id` | `val_id = 0` = người bán tự gõ, có thể nhiều giá trị chung một chuỗi |
  | Thương hiệu | `item.brand`, `item.brand_id` | `brand_id = 0` → "No brand" |
  | Bảng size | `item.size_chart` (id ảnh) | có thể null |
  | Khác | `item.condition`, `item.estimated_days`, `item.is_pre_order`, `item.shop_location`, `shop_detailed.{shopid,name}`, `product_review` | |
- **Không có** trong JSON công khai: tồn kho (`stock`/`normal_stock` = null, chỉ có `stock_display = "IN STOCK"`,
  `has_stock`), số đã bán (null), cân nặng, kích thước gói, SKU người bán.
- Chưa gặp: SP có ảnh trong mô tả.
- **Chạy thật bằng extension (2026-11-15, user, Brave đã đăng nhập)** — fixture ở
  `workspace/tests/Shopee.Core.Tests/Fixtures/pdp/` (đã cắt `data.account` + `delivery_address`):
  - `pdp-khong-bien-the.json`: SP **không biến thể** có `tier_variations = [{"name":"","options":[""]}]` (KHÔNG rỗng),
    1 model `name:""`, `tier_index:[0]`, model `price_before_discount = 0` (0 = không giảm → dùng `price`).
    `size_chart = ""` (chuỗi rỗng, không phải null) nhưng có `size_chart_info` dạng bảng (cột Size/Height/Weight).
  - `pdp-1tang-70model-4capdm.json`: danh mục **4 cấp** (không cố định 3), 1 tầng biến thể **70 lựa chọn / 70 model**
    (bước up phải kiểm giới hạn số lựa chọn của Shopee), `rich_text_description` có giá trị.
  - `pdp-danurl-1tang-6model-anhsg.json` (bản extension sau sửa): **mở bằng cách dán URL** → hook vẫn bắt được
    (rủi ro "chỉ bắt khi click" đã loại). Ảnh có tiền tố `sg-11134201-…` lẫn `vn-11134207-…` trong cùng SP — đã thử
    `https://down-vn.img.susercontent.com/file/{id}` với cả id `sg-` lẫn `vn-` đều trả 200 image/jpeg. Danh mục 4 cấp; `item_has_video:false`, không video.
  - `pdp-video-1tang-11model-2capdm.json`: có **video** (`product_images.video`, 35 s, chỉ 1 format `V720P` +
    `default_format.url` dạng `mms.vod.susercontent.com/…default.mp4`); danh mục chỉ **2 cấp**; 17 thuộc tính;
    `brand` null dù tiêu đề ghi thương hiệu.
  - `pdp-2tang-8model.json`: **2 tầng** "Màu sắc" (4, có ảnh) × "Hộp" (2, `images: null`) = 8 model; model `name` =
    "Màu,Hộp", `tier_index` = [i,j]; có video. → ảnh lựa chọn chỉ ở tầng 1; tầng 2 `images` null.
  - `pdp-motaanh-brand-voucher.json` (extension vòng 5, Shopee Mall): **mô tả có ảnh** — đoạn
    `{"type":1,"img_id":"sg-11134202-…","ratio":1}` xen giữa đoạn chữ `type:0` (có cả trong `item.rich_text_description`
    lẫn `data.product_description`); `item.description` (chữ thuần) KHÔNG chứa ảnh → bước up phải dựng mô tả từ
    `paragraph_list`. Có `brand`/`brand_id` thật. Có `data.shop_vouchers[]` kèm `signature`, `customer_reference_id`.
  - **Trường phụ thuộc người xem / thời điểm** (làm `raw_hash` đổi liên tục, không cần cho đăng SP): `data.shop_vouchers`,
    `data.top_banner`, `data.coin_info`, `data.product_review.liked`, `data.product_price.final_price_info`,
    `data.product_price.final_price_vouchers`, `data.price_breakdown`, `data.button_group`, toàn bộ kênh/phí/ngày giao trong
    `data.product_shipping` (trừ `shipping_fee_info.ship_from_location`). GĐ4 bỏ các khối này trước khi tính hash.
  - **Riêng tư:** ngoài `data.account`, JSON còn `data.product_shipping.delivery_address` = địa chỉ + toạ độ của tài
    khoản đang đăng nhập → phải cắt trước khi tính hash / đẩy Hub / lưu fixture.

## 2. Phạm vi

- **Làm:** extension mới bắt JSON PDP; chế độ Harvest trong engine MultiBrave; hàng đợi cục bộ + đẩy Hub; bảng + API
  trên Hub; exe `Shopee.Harvest`; UI tối thiểu (chạy/dừng/tiến độ/đếm đã lưu – chờ đẩy – lỗi); test đơn vị.
- **Không làm:** bước up sản phẩm lên Shopee; tải ảnh/video; trang Hub web xem sản phẩm (để GĐ sau nếu user muốn);
  sửa app Scrape/Update hiện có ngoài phần tham số hoá cần thiết (hành vi của chúng phải giữ nguyên 100%).

## 3. Các bước thực hiện

Giao `opus-dev` theo từng giai đoạn, mỗi giai đoạn qua nghiệm thu + phản biện rồi mới sang giai đoạn kế.

### GĐ1 — Hub: bảng + API (code ở `suite/server/Shopee.Hub.Web`)

1. Migration mới trong `ProductDb.cs`:
   - `harvested_products`: `item_id bigint PK`, `shop_id bigint`, `url text`, `name text`, `cat_id bigint`,
     `category_ids jsonb`, `brand_id bigint`, `price_min bigint`, `price_max bigint`, `price_before_discount bigint`
     (đơn vị VND, đã chia 100000), `tier_count int`, `model_count int`, `image_urls jsonb`, `video_urls jsonb`,
     `size_chart_url text`, `raw jsonb` (nguyên JSON `get_pc`), `raw_hash text`, `machine_id text`,
     `harvest_count int`, `first_seen_at timestamptz`, `updated_at timestamptz`.
     Không có cột tồn kho/đã bán: JSON công khai luôn trả null (xem khảo sát ở mục 1).
   - `harvested_product_sources`: `account_id text`, `sheet text`, `row_no int`, `item_id bigint`, `harvested_at
     timestamptz`, UNIQUE(`account_id`,`sheet`,`row_no`) — nối dòng của shop đích với sản phẩm.
     *(Ghi chú: đã đổi khoá sang (`account_id`,`sheet`,`item_id`) ở migration 5 — xem GĐ5.5.)*
2. Endpoint (cùng auth token client như `ProductApiEndpoints`):
   - `POST /api/harvested-products/batch` — upsert tối đa 50 bản ghi/lần; idempotent (gửi lại cùng `raw_hash` không
     tăng `harvest_count`, không lỗi). Trả về danh sách `item_id` đã nhận để client xoá khỏi hàng đợi.
   - `GET /api/harvested-products/stats?account=&sheet=` — đếm số dòng đã có dữ liệu.
3. Test trong `server/Shopee.Hub.Web.Tests` cho upsert idempotent, batch quá cỡ bị từ chối, JSON hỏng bị từ chối từng bản ghi
   (không làm hỏng cả batch).

### GĐ2 — Extension `workspace/extensions/shopee-harvest`

1. Tách thư mục riêng (copy phần chung của `shopee-scrape`: background mở link/chờ tải/settle URL, dò verify/captcha,
   `shared/net-detect.js`, `shared/tab-wait.js`, overlay, keepalive SW, `runnerState`). **Bỏ** `content.js` BigSeller.
   Tên extension khác ("Shopee Harvest Runner") để C# nhận diện đúng.
2. Content script `pdp-hook.js` khai trong manifest: `world: "MAIN"`, `run_at: "document_start"`, `matches` các host
   Shopee. Bọc `fetch` + `XMLHttpRequest`, bắt response của `/api/v4/pdp/get_pc` (đã xác nhận trang tự gọi), lưu vào
   kho ở content script ISOLATED (xem "Hook ít dấu vết" bên dưới) — chỉ giữ bản có `error` null/vắng/0 và
   `data.item.item_id` khớp; bản có mã lỗi khác thì ghi lại mã lỗi theo itemId.
   Không sửa request, không chặn response (trang phải chạy y như thường).
3. Hàm RPC `__launcherExecuteHarvestStep(link)` trong background: mở link → chờ trang → nếu verify/captcha/lỗi mạng/không
   phải trang SP thì trả đúng cờ như bước scrape → không thì chờ tối đa 30 s tới khi có PDP khớp `itemId` của link →
   trả `{ok, captcha, proxyError, notProduct, itemId, shopId, pageUrl, json, source}`. Thêm cờ probe `hasHarvestStep`
   để SW cũ cache bị nhận ra.
   - **Dự phòng (đổi sau phản biện GĐ2):** quá 30 s chưa bắt được, trang SP vẫn bình thường và Shopee không từ chối →
     `chrome.tabs.reload` **một lần** để trang tự gọi lại get_pc với đủ chữ ký anti-bot, chờ thêm ≤30 s,
     `source = "hook-reload"`. **Không** gọi thẳng get_pc (thiếu header ký, dễ bị gắn cờ). Shopee trả `error` cho
     get_pc → không dự phòng; mã thuộc `blockErrorCodes` (mặc định `[90309999]`, payload đè được) → `trafficError` +
     `blocked`; mã khác → lỗi dòng kèm `pdpError`. `"error":0` coi là thành công (Hub cũng nhận).
   - Hook ít dấu vết: bọc bằng `Proxy`, store giữ ở content script world ISOLATED (không đặt lên `window` của trang).
4. **Chốt chặn GĐ2 (bắt buộc):** chạy thật trên 3 link bằng Brave đã đăng nhập: **1 SP không biến thể** (chưa gặp
   lúc khảo sát), 1 SP 2 tầng biến thể có video, 1 SP có ảnh trong mô tả nếu tìm được. Lưu JSON thu được (đã bỏ
   cookie/token nếu có; khối `account` thay bằng `{}`) làm fixture tại `workspace/tests/Shopee.Core.Tests/Fixtures/pdp/*.json`.
   Nếu Shopee không còn gọi `get_pc` hoặc trả lỗi thì DỪNG và báo phiên chính — không tự nghĩ đường khác.

### GĐ3 — Engine: chế độ Harvest trong `Shopee.Module.MultiBrave`

1. Thêm `RunnerMode { Scrape, Harvest }` vào cấu hình runner (mặc định `Scrape` — app cũ không đổi gì).
2. Khi `Harvest`:
   - gọi `ExecuteHarvestStepAsync` thay `ExecuteScrapeStepAsync`; nạp extension `shopee-harvest` (tham số hoá
     `RunnerExtensionPaths` / tên hiển thị);
   - bỏ: `BigSellerTokenGuard` (auto-login, import cookie, write-back token), nhánh NeedLogin, kiểm tra Product Copy,
     proxy-bypass bigseller, `VideoDownloader`/`CollectVideoCandidatesAsync`, yêu cầu `HasCookie`;
   - thành công = có JSON khớp itemId → gọi callback mới `onProductHarvested(row, url, json)` **trước** khi ghi
     `lastCompletedRow`; callback ném lỗi thì dòng KHÔNG được tính xong;
   - không có JSON sau 30 s (trang SP bình thường) → `AddFailedRow` như lỗi scrape; captcha/proxy/watchdog/xoay tài
     khoản/nghỉ giữa link giữ nguyên logic hiện có.
   - Lưu ý từ GĐ2: probe đang cứng `hasScrapeStep` (`RunnerExtensionRpc.cs:392,524`, `RunnerSwLifecycle.cs:503`) và tên
     "Shopee Data Runner" (`BraveProfileManager.cs:207`) → tham số hoá. Payload bước harvest **không** để extension tự ghi
     `lastCompletedRow` (C# ghi sau khi outbox lưu xong). Bước harvest chạy > 6 s nên **không được** rơi xuống đường
     popup 6 s của RPC (`RunnerExtensionRpc.cs:381`) rồi bị gọi lại chồng. Bỏ `PageCdpHelper.ClearShopeeApiDataAsync`
     trước mỗi bước. Kết quả bước có `trafficError`/`blocked` khi Shopee chặn get_pc → dừng tài khoản như ca traffic error;
     **cầu dao**: N dòng liên tiếp (vd 3) cùng có `pdpError` (mã chưa biết) → xử như traffic (xoay IP/tài khoản), để
     mã chặn mới không đốt cả sheet thành dòng lỗi; `superseded` → bỏ qua kết quả, không ghi lỗi dòng;
     regex itemId của C# (`ShopeeApiDataHelper.TryExtractShopeeItemId`) chưa neo `-i.` → dùng bản đã neo;
     extension neo itemId cả đầu lẫn đuôi `(?:^|[/\-])i\.(\d+)\.(\d+)(?=$|[?#&/])` → link trong sổ dính đuôi lạ
     (vd `…i.1.2%7DD`) sẽ ra `notProduct`: C# **phải làm sạch link** (`ShopeeApiDataHelper.CanonicalProductUrl`)
     trước khi gửi bước; `superseded`/`aborted` không bao giờ tính là dòng đã xong;
     log/cảnh báo khi tỉ lệ `source = "hook-reload"` cao.
   - Harvest dùng chung khoá `runnerState`/`lastCompletedRow` với Scrape và `ExtensionProgressReader` chọn thư mục
     extension ghi gần nhất trong profile → **bắt buộc** profile Brave riêng cho Harvest (GĐ5) hoặc đổi khoá.
3. Tiến độ riêng: `CoordOp.Harvest` (Hub ledger + lease phải nhận op này — sửa phía Hub nếu đang whitelist op) và file
   `harvest-progress.json` / `harvest-targets.json` riêng.

### GĐ4 — Lưu trữ phía client (`Shopee.Core/Harvest/`)

1. `ShopeePdpParser` — từ JSON `get_pc` rút các trường theo bảng đường dẫn ở mục 1 (itemId, shopId, tên, cat_id +
   category ids, brand_id, giá min/max/trước giảm đã chia 100000, số tầng biến thể, số model, URL ảnh, URL video lấy từ
   `product_images.video`, URL bảng size). Chịu được: `tier_variations` rỗng/null **hoặc dạng SP không biến thể
   `[{"name":"","options":[""]}]` (→ `tier_count = 0`)**, `brand` null, `size_chart` null **hoặc ""**, `video` null,
   model `price_before_discount = 0` (→ lấy `price`), danh mục 3–4+ cấp, **`item.attributes = null`**
   (`pdp-1tang-4model-1anh.json`), `rich_text_description` null hoặc có giá trị. Test bằng các fixture GĐ2.
   **Lưu ý từ GĐ3:** cài `IHarvestSink` (`workspace/src/Shopee.Core/Harvest/IHarvestSink.cs`); `SaveAsync` trả về bình
   thường = đã ghi bền, ném = chưa ghi (engine dừng job, không bỏ dòng); **phải có giới hạn thời gian** (pha `saving`
   không được watchdog canh); **idempotent theo (account, sheet, row)** — engine có thể gửi lại cùng dòng sau khi
   Brave/process chết giữa lúc lưu và ghi tiến độ. `HarvestedItem.SourceLink` (link gốc) → `harvested_product_sources.url`.
2. `HarvestOutbox` — SQLite (`Microsoft.Data.Sqlite`, theo khuôn `SearchTaskStore`) tại thư mục dữ liệu app:
   `pending(item_id, account_id, sheet, row_no, url, json, raw_hash, created_at, attempts, last_error)`.
   `onProductHarvested` ghi vào đây (đồng bộ, xong mới tính dòng hoàn thành) → **không mất dữ liệu khi Hub sập**.
   Hợp đồng Hub (chốt sau phản biện GĐ1): request mỗi mục có `harvestedAt` (giờ cào, bắt buộc), bộ ba
   `accountId/sheet/rowNo` đủ cả hoặc bỏ cả; response `results[{index, itemId, ok, reason?}]` theo chỉ số mục.
   Request còn có `clientNow` (giờ máy lúc gửi, bắt buộc — **đặt ngay trước lời gọi HTTP**, không phải lúc dựng lô,
   kể cả khi gửi lại) để Hub tự chỉnh lệch đồng hồ; mỗi kết quả có thêm `applied`
   (false = trùng hash hoặc bản cũ hơn, không ghi gì).
   Quy tắc client (chốt sau phản biện GĐ1 vòng 3):
   - `ok=true` → xoá mục (đếm `applied` để thống kê).
   - `ok=false` → đánh dấu lỗi, giữ lại; UI có nút **"Đẩy lại mục lỗi"** đưa các mục này về hàng chờ.
   - MỌI phản hồi khác 200 (5xx kể cả 500, 503 `pg-not-ready`/`pg-unavailable`, 401, timeout, mất mạng) → giữ nguyên
     lô, **lùi dần CHUNG** cho cả worker (tối đa 5'), **không đặt trần** số lần; 200 thì reset.
   - (Chốt sau phản biện GĐ4 vòng 2 — bỏ cơ chế chia đôi/ghim vì gây kẹt vĩnh viễn.) Lô nhiều mục bị 500 → mọi mục
     thành **nghi vấn**; chọn lô **xen kẽ**: sau một lô thường gửi MỘT mục nghi vấn một mình (xoay vòng), lô thường
     không bao giờ bị nghi vấn chặn. Mục nghi vấn gửi lẻ bị 500 chỉ được đếm khi có một 200 xảy ra **sau** lần 500 gần
     nhất của chính nó (không thì có thể Hub đang sập); đủ 5 lần có bằng chứng → `failed`. Mục độc nằm một mình
     trong hàng thì không bao giờ bị `failed`, chỉ lùi dần (chấp nhận).
   - 400 `batch-too-large` hoặc 413 → chia nhỏ lô. 400 khác (`client-now`, body hỏng) là lỗi code client → đánh dấu
     lỗi cả lô, ghi log rõ, không lặp gửi lại.
   - Trước khi tính `raw_hash`: bỏ ký tự `\u0000` và surrogate UTF-16 lẻ (vd emoji bị cắt đôi) khỏi JSON và các trường
     text (Postgres không nhận), **xoá khối `data.account`** và **`data.product_shipping.delivery_address`** (thông tin
     + địa chỉ tài khoản Shopee đang đăng nhập, không được đưa lên Hub; extension đã cắt sẵn, C# cắt thêm một lớp);
     đồng thời bỏ các khối phụ thuộc người xem/thời điểm (danh sách ở mục 1 "Trường phụ thuộc người xem") để cùng một
     SP cào lại không đổi `raw_hash` vô cớ.
   - Hub từ chối `error` khác null và khác số 0 (`"error":0` = thành công); 6 fixture thật đều có `"error":null`.
3. `HarvestOutboxWorker` — mỗi 10 s lấy ≤50 bản ghi đẩy `POST /api/harvested-products/batch`, xoá đúng các item Hub báo
   đã nhận; lỗi mạng thì lùi dần (tối đa 5'), không chặn vòng cào. Đẩy nốt khi đóng app (có giới hạn thời gian).

### GĐ5 — Exe `workspace/src/Shopee.Harvest`

1. Project mới theo khuôn `Shopee.Scrape.csproj` (AssemblyName `ShopeeHarvest`, icon `assets/harvest-icon.ico`, copy
   `extensions/shopee-harvest` vào output), thêm vào `ShopeeWorkspace.sln`.
   - **Icon** (user chốt 2026-11-15): thêm `RenderHarvestIcon` vào `workspace/assets/IconGenerator.cs`, cùng phong cách
     ô bo tròn của `scrape-icon` (cam, kính lúp) và `update-icon` (xanh dương, mũi tên xoay): nền **xanh ngọc lục**
     (gradient kiểu `#34D399 → #10B981 → #047857`), giữa là **trụ cơ sở dữ liệu** màu trắng (3 tầng đĩa) có **mũi tên
     đổ xuống** vào miệng trụ, có bóng đổ như 2 icon kia. Xuất `harvest-icon.png` + `harvest-icon.ico` (đủ cỡ 16–256).
     Phiên chính xem PNG trước khi chốt. Thêm `WorkspaceRole.Harvest => …/harvest-icon.ico` vào `WindowIcon` và nhúng
     icon làm Resource như `Shopee.Scrape.csproj`.
2. `WorkspaceRole.Harvest` (chỉ vào được qua `ShopeeHarvest.exe`; đối số `--harvest` / `--role harvest` trên
   `ShopeeWorkspace.exe` đã bỏ sau phản biện vì bản cài không gói extension harvest); tiêu đề "Shopee Harvest";
   tách profile Brave riêng (như `IsScrapeOnly` → `SetManagedSubRoot`, dùng sub-root khác `profiles`).
3. UI: dùng lại màn Workspace chế độ scrape-only, đổi nhãn (Cào → Lấy dữ liệu), ẩn mọi thứ BigSeller-login/video;
   thêm 3 số: đã lưu Hub / chờ đẩy / lỗi đẩy; cửa sổ thống kê dùng tiến độ Harvest.
4. **Lưu ý từ GĐ3** (cách dựng runner, xem "Báo cáo thực thi GĐ3"): gọi `MultiBraveRuntime.SetMode(RunnerMode.Harvest)`
   lúc khởi động process (exe riêng — một process không chạy được cả hai chế độ); `new ScrapeRunner(..., mode:
   RunnerMode.Harvest) { Harvest = new HarvestRunOptions(sink, shopId) }`; dùng `ScrapeProgressStore.Harvest`,
   `ScrapeTargetConfigStore.Harvest`, `CoordKey(..., CoordOp.Harvest)`; bỏ kiểm `HasCookie`, `BigSellerNeedLogin`,
   `ProductScraped`, video trong VM; `HttpCoordinationHub` hiện chỉ fold ledger `scrape` → cần fold riêng cho harvest
   nếu muốn tiếp quản xuyên máy; **nối báo "fatal" của job harvest lên Hub** (`TakeJobFatal`/`AssignmentWorker` hiện
   chỉ xử op `scrape`; Hub `OpFamily` chưa có `harvest`) — nếu không, job dừng vì sink lỗi không hiện "failed" trên Hub.
   **Chặn chạy 2 bản `ShopeeHarvest.exe` cùng máy** (dùng chung `harvest-outbox.db` → 2 worker đẩy trùng). Khởi tạo
   outbox/worker theo "Báo cáo thực thi GĐ4"; `Nudge()` sau mỗi lần lưu; khi đóng app `StopAsync` + `FlushAsync`.
5. **Tiến độ Harvest theo itemId đã lấy xong** (user chốt 2026-11-17, thay cơ chế dấu/vân tay workbook — bỏ hẳn
   `SharedProgressGuard`, mọi stamp; `ScrapeProgressStore.cs` về đúng HEAD):
   - **Tập đã xong**: bảng `done (target, item_key, saved_at)` trong `harvest-outbox.db`, ghi CÙNG giao dịch SQLite với lần
     lưu SP vào outbox (lưu vào outbox = thành công, không chờ Hub). `target` = `HarvestDoneTarget.Of(tk, khoá tiến độ)`
     (khoá tiến độ không phân biệt hoa thường). Khoá SP (`HarvestItemKey`): `id:{shop}.{item}` tách từ link gốc của dòng
     (`-i.{shop}.{item}` lấy cặp cuối, `/product/{shop}/{item}`; mọi query/fragment/www/http(s)/hoa thường); không tách
     được → `url:{host thường}{path bỏ / cuối}`; không phải URL → `txt:…`. JSON trả id khác link → ghi thêm `id:` từ JSON.
     Engine truyền target qua `HarvestRunOptions.DoneTarget` → `HarvestedItem.DoneTarget`.
   - **Dựng lại mỗi lần Chạy / Tiếp tục** (hai nút như nhau ở Harvest, Chạy KHÔNG xoá tập): đọc workbook hiện tại MỘT lần
     (`HarvestWorkbookReader.ReadRangeAsync`, trong dải Từ/Đến dòng của `HarvestRunConfigStore`) → hàm thuần
     `HarvestDoneRebuild.Build(dải, dòng hợp lệ, tập)`: dòng có khoá thuộc tập → xong; dòng thiếu tên / thiếu link → xong
     (engine cũng không có gì để lấy); còn lại → các đoạn phải chạy. Ghi đè `harvest-progress.json` (BeginFresh +
     MarkCompleted) rồi chạy đúng các đoạn còn lại. Workbook chèn / xoá / đổi thứ tự / gộp lại / đổi nguồn, đổi giữa lượt,
     tiến độ fold từ ledger Hub: không cần phát hiện — lượt sau dựng lại từ tập.
   - **Reset tiến độ**: mọi nút reset (Reset tất cả shop, menu "xoá tiến độ" của shop, Thống kê → Xoá tiến độ, Auto Run)
     đi chung `ScrapeProgressReset.ClearKey` → ở Harvest xoá CẢ tập của đúng target (`HarvestOutbox.ClearDone`); app Scrape
     y như `Clear` cũ. Việc Hub huỷ / nút "Hủy việc dở" chỉ xoá tiến độ dở, KHÔNG xoá tập (SP đã lấy vẫn là đã lấy).
   - **"Đánh dấu đã xong"** tắt ở Harvest (lượt sau dựng lại sẽ ghi đè; ghi khoá vào tập mà không có dữ liệu SP là sai nghĩa).
   - **Resolve của Harvest** (`HarvestWorkbookResolve`, đăng ký job): như `SharedWorkbookCatalog.ResolveForUpdate` khi đọc
     được, nhưng file nguồn đã chọn mà vắng / khoá độc quyền / app Update đang ghi / đọc lỗi → DỪNG job với lý do rõ, KHÔNG
     rơi sang file gộp (dòng mọi shop dưới khoá một shop). Chỉ dùng file gộp khi đọc được mà không có sheet khớp shop.
   - **Workbook đang bị app Update ghi** (`<file>.lock`): đọc chờ bằng `Task.Delay(…, ct)` (huỷ được) tới
     `HarvestWorkbookReader.LockWait` (2 phút); quá hạn → `HarvestWorkbookLockedException` (tiền tố "Workbook đang bận: ").
     Đầu lượt: báo rõ "app Update đang ghi file workbook — thử lại sau", không mở Brave. Trong khối: `ScrapeFailurePolicy`
     ra `StopJob` (nhả tk nguyên vẹn, không cooldown, không tính kẹt, không bỏ dòng).
   - Harvest vẫn chỉ đọc workbook chung (`SharedWorkbookPolicy`); `SharedWorkbookStore.ReloadIfExternalChange` giữ để
     Harvest thấy nguồn / bản gộp app Scrape vừa đổi (trước khi resolve job, mỗi nhịp 4 s, khi mở tab Cấu hình BigSeller).
   - **Khoá theo SP, không theo vị trí dòng** (phản biện vòng 12): workbook dời dòng mà Hub đang sập thì SP B lưu vào đúng số
     dòng của SP A đè mất A (A đã vào `done` → không bao giờ lên Hub).
     - Outbox schema v2 (`PRAGMA user_version = 2`): `pending` UNIQUE (`account_id`,`sheet`,`item_id`), `row_no` = dòng thấy
       gần nhất (thông tin). Migration v1 → v2 dựng lại bảng trong MỘT giao dịch, giữ `id` / `version` / trạng thái / đếm thử,
       trùng SP thì giữ bản `harvested_at` mới nhất. `done` chỉ ghi khi giao dịch thấy pending đang giữ một bản của chính SP.
     - Hub migration 5 (KHÔNG sửa migration 4): gộp trùng (`account_id`,`sheet`,`item_id`) giữ bản `harvested_at` mới nhất,
       bỏ UNIQUE theo `row_no`, thêm `ux_hps_acct_sheet_item` + index (`account_id`,`sheet`,`row_no`). Upsert liên kết nguồn
       theo SP (cập nhật `row_no`/`url` khi không cũ hơn); `stats` đếm liên kết theo SP.
   - **Khoá `url:`** (khi link không tách được id): GIỮ query (tham số sắp theo tên, bỏ tham số theo dõi `sp_atk`, `xptdk`,
     `utm_*`, `af_*`, `gclid`, `fbclid`, …). Trước đó tách id cả trong query: cặp `shopid`/`itemid`, link lồng đã URL-decode
     (tới 5 lớp — `s.shopee.vn/an_redir?origin_link=…`, `universal-link?redir=…`).
   - **Lỗi vĩnh viễn vs lỗi tạm** (`HarvestStepPolicy.IsPermanentRowFailure` + chỗ lưu):
     - VĨNH VIỄN → bảng `failed (target, item_key, reason, at)` trong DB outbox (`IHarvestFailureSink`, truyền qua
       `HarvestRunOptions.FailureSink`): `notProduct`; mã `pdpError` đã được cầu dao xác nhận SP chết (tái diễn ngay sau khi
       đổi IP); JSON bị từ chối vì nội dung (`HarvestItemRejectedException`).
     - TẠM → không ghi gì: hết giờ, thiếu JSON, lỗi RPC/CDP, `pdpError` chưa xác nhận, captcha, traffic, proxy, lỗi chỗ lưu
       (đĩa/SQLite), khoá workbook. Không chắc thì coi là tạm.
     - Dựng lại: khoá trong `failed` (chưa có trong `done`) không lên lịch, vào sổ bỏ qua của kho tiến độ (Thống kê hiện "bỏ N
       dòng"). Lưu thành công thì gỡ khỏi `failed`. "Cào lại dòng đã bỏ" (Thống kê) xoá `failed` của target; Reset xoá cả
       `done` lẫn `failed`. Hub từ chối mục lúc đẩy: mục nằm ở trạng thái lỗi đẩy của outbox ("Đẩy lại mục lỗi"), khoá vẫn ở `done`.
   - **Chống biến lỗi tạm thành bỏ sót vĩnh viễn** (phản biện vòng 13):
     - Tài khoản bị đăng xuất: extension nhận trang `/buyer/login|signup|register`, `/user/login`, `accounts.shopee.*` →
       cờ `loginRequired` (KHÔNG `notProduct`). Engine: `HarvestStepAction.LoginRequired` → dừng khối, dòng không tính lỗi,
       phase "error" → `ScrapeFailurePolicy` cho tài khoản nghỉ (Cooldown) như lỗi tạm của tk; job vẫn chạy bằng tk khác.
     - Cầu dao notProduct: `NotProductBreakerThreshold` = 3 dòng `notProduct` LIÊN TIẾP trong khối → lỗi phiên/tài khoản: dừng
       khối (Cooldown), cả chuỗi KHÔNG vào sổ lỗi / `failed`. Chuỗi bị cắt (dòng khác có kết quả / hết khối) mới ghi.
     - Kiểm chứng phiên khi cầu dao nhảy (link chết thật đứng liền nhau — shop nguồn bị khoá — không được làm khối dừng ở
       đúng chỗ mãi): mở LINK MẪU trên cùng tài khoản / Brave (`IHarvestRowHost.ProbeSampleAsync` = cùng bước harvest của
       extension, overlay "Đang kiểm tra phiên…", không qua bộ xử lý dòng → không tính tiến độ / số đếm / không lưu). Mẫu theo
       thứ tự: link đã lưu được gần nhất trong khối → `HarvestRunOptions.SampleLink` (outbox `LastSavedLink()`: bảng `meta`,
       khoá `sample_link` = link đã làm sạch của SP lưu được gần nhất, ghi cùng giao dịch lưu). Mẫu lấy được JSON
       (`HarvestStepPolicy.SampleProvesSession`) → chuỗi là lỗi thật: xả (sổ lỗi + `failed` theo luật 2 lượt), chạy tiếp, đếm
       lại từ 0. Mẫu `notProduct` / `loginRequired` / captcha / lỗi, hoặc không có mẫu → dừng khối (Cooldown), không ghi gì.
     - Không lặp tại chỗ (phản biện vòng 15 — cụm ≥ 12 link chết làm khối dừng đúng một chỗ ở mọi lần vá):
       - kiểm chứng THÀNH CÔNG → xả chuỗi + ĐÓNG chuỗi (`LastCompletedRow` / `NextRunRow` tiến tới dòng đó — `ScrapeRunner` vá
         từ `LastCompletedRow + 1`). Phần còn lại của CHÍNH chuỗi đó được GIỮ CHỜ (không ghi, không tiến `LastCompletedRow`), cứ
         đủ `HarvestStepPolicy.ProvenChainRecheckEvery` = 10 dòng thì kiểm chứng lại (phản biện vòng 16: phiên hỏng giữa chuỗi mà
         Shopee không đẩy về trang đăng nhập): mẫu sống → xả nhóm vào `failed` + đóng chuỗi; mẫu hỏng / captcha → nhánh dừng
         hiện có (nhóm vào sổ bỏ qua, KHÔNG vào `failed`). Nhóm còn giữ chờ được xả khi chuỗi bị cắt bởi kết quả dòng khác hoặc
         hết khối; khối dừng vì lý do khác thì nhóm đó làm lại (chưa tiến `LastCompletedRow`). Chọn phương án "giữ chờ" (không
         phải "ghi ngay rồi xoá theo RunId"): dòng chưa có lần kiểm nào phía sau bảo lãnh không bao giờ vào `failed`.
         Chuỗi mới (sau kết quả dòng khác) kiểm từ đầu. Cụm 20 SP chết = 2 lần mở mẫu, 30 = 3.
       - KHÔNG CÓ link mẫu (máy mới, khối chưa lưu được dòng nào): không chứng minh được phiên hỏng → KHÔNG dừng khối, không đụng
         tài khoản. Chuỗi tính là đã duyệt (tiến `LastCompletedRow`, KHÔNG ghi `failed` → lượt sau thử lại), log MỘT lần mỗi chuỗi
         "chưa có link mẫu để kiểm phiên — N dòng không phải trang SP sẽ thử lại lượt sau"; phần còn lại của chuỗi bỏ qua lặng
         lẽ. Khối lưu được một dòng thì link đó thành mẫu cho các chuỗi sau. Mất đăng nhập rõ ràng vẫn bắt qua `loginRequired`.
         Cụm 20 dòng chết trên máy mới: 1 lượt, 0 tài khoản bị loại, 0 lần mở mẫu.
       - kiểm chứng KHÔNG thành công (CÓ mẫu mà mẫu hỏng) / mẫu captcha → dừng khối (tài khoản nghỉ / cách ly như cũ) nhưng chuỗi
         TÍNH LÀ ĐÃ DUYỆT (tiến `LastCompletedRow`, KHÔNG ghi `failed`, KHÔNG có trong `done` → lượt sau thử lại): lần vá bằng
         tài khoản khác đi tiếp từ sau chuỗi, mỗi chuỗi tối đa MỘT tài khoản nghỉ. Đánh đổi: nếu phiên hỏng thật thì ≤ N dòng
         của chuỗi bị bỏ ở lượt này (lấy lại lượt sau) — đổi lấy việc không đốt tài khoản / phiên Brave vô hạn.
       - Dòng "đã duyệt" mà CHƯA kết luận (chuỗi dừng khối, chuỗi không có mẫu — kể cả phần còn lại của chuỗi đó) và các dòng
         pdpError đang chờ bị `AdvanceTo` vượt qua → vào SỔ BỎ QUA của lượt (`Book.RowFailed`, lý do "chưa kết luận (không kiểm
         chứng được phiên) — thử lại lượt sau"; pdpError xả bằng `FlushPendingPdpRows` thay cho `Discard`). KHÔNG vào `failed`,
         KHÔNG vào `done`. Tổng kết cuối job hiện "⚠ BỎ QUA n dòng (chưa lấy được)…", không báo hoàn thành trọn vẹn sai.
       - bỏ chặn trên số lần kiểm (`MaxSessionChecksPerBlock`): lần không thành công dừng khối ngay; lần thành công chỉ có sau
         một kết quả dòng khác chen vào → ≤ số dòng / (N + 1).
       - lần mở LẠI mẫu sau khi giải captcha cũng bắt lỗi + `SafeForClassify` như lần đầu.
     - Xác nhận 2 lượt: outbox v3 — `failed` thêm `hits` + `last_run_id` (v2→v3 `ALTER TABLE ADD COLUMN` nếu bảng đã có;
       khoá cũ hits = 1). Mỗi lượt chạy (`HarvestRunOptions.RunId`, một Guid / job) chỉ tăng 1; dựng lại chỉ bỏ qua khoá có
       `hits ≥ 2` (`HarvestOutbox.FailedConfirmRuns`). Áp dụng mọi loại lỗi vĩnh viễn.
     - Cầu dao pdpError: mã đã xác nhận "SP chết" GIỮ tới hết phiên như GĐ3 (vòng 13 từng xoá khi có dòng lưu được — đảo lại
       ở vòng 14: quên đi thì mỗi cụm SP chết lại bật cầu dao → đổi IP rồi đổi tài khoản vô ích; ghi nhầm vĩnh viễn đã có luật
       2 lượt chặn).
     - Vòng dòng (`HarvestRunnerLoop.RunRowsAsync`, tách khỏi `RunAsync` qua `IHarvestLoopIo` để test cả khối bằng IO giả):
       bước "kiểm trước link kế" CHỈ chạy sau dòng lưu được — dòng không lấy được để tab ở trang không phải SP, extension chờ
       30 s rồi báo "URL hiện tại không phải SP" → khối dừng oan, tài khoản bị loại, dòng chết không vào `failed`. Link kế tự
       điều hướng; bước harvest kế tự dò traffic / captcha. Mọi lối dừng sớm bỏ chuỗi notProduct đang chờ; hết khối thì xả.
     - Duyệt hết khối → `LastCompletedRow = endRow` (kể cả dòng cuối lỗi): `ScrapeRunner` không coi khối là dở rồi vá đúng
       dòng lỗi tới khi kẹt 3 lần. Không mất dòng: tiến độ Harvest dựng lại từ `done` mỗi lượt, dòng lỗi tạm không có trong đó.
     - Thông điệp dừng đi qua `Classify` KHÔNG chèn tên tài khoản (ghi ở log riêng); `ex.Message` ghép vào thì qua
       `HarvestStepPolicy.SafeForClassify` (bỏ chữ captcha / verify / proxy). Link mẫu gặp captcha: y như dòng thường — chờ giải
       tay một lần, giải được thì mở lại mẫu, không thì dừng như captcha (cách ly tài khoản).
     - Khoá theo SP thật: `ForSaved` chỉ ghi khoá `id:` suy từ link khi khớp item (và shop nếu JSON có) trong JSON; lệch → khoá
       `url:` của link + khoá `id:` từ JSON. Tách id trong query CHỈ trên cặp `shopid`/`itemid` ngay ở query hoặc giá trị tham
       số trông như URL (`http(s)://`, `//`) sau decode — `search?keyword=ao-i.5.6`, `shop?shopid=7&redir=x%26itemid%3D5` ra
       `url:`.
     - Migration v1→v2 gộp trùng: bản `pending` thắng bản `failed`, rồi mới tới `harvested_at`, rồi id.
     - Log dòng bỏ qua ở Harvest chỉ "lượt sau tự thử lại / Cào lại dòng đã bỏ", không khuyên "Chạy (reset)".
   - **API mới của kho tiến độ** (chỉ THÊM, app Scrape không gọi): `ScrapeProgressStore.ReplaceProgress(acc, sheet, name,
     totalRows, completed, skippedRows)` — ghi đè vùng phủ + sổ bỏ qua bằng một lượt sắp-gộp, MỘT lần ghi đĩa, MỘT lần
     `Changed` (20 000 dòng xen kẽ: ~10 ms thay cho ~23 s).
   - Huỷ trong lúc chờ khoá `.lock` đầu lượt (trước khi dựng lại) không đụng trạng thái tiến độ; `StartJob` bị resolve chặt
     từ chối thì log đúng lý do (không còn "đang chạy rồi").

### GĐ6 — Harvest theo file Excel, bỏ BigSeller, bỏ qua SP đã có trên Hub

User chốt (2026-11-17): Harvest chỉ cần **danh sách link**, không có khái niệm shop hay BigSeller (chọn shop để đăng là việc
của app đăng SP). File Excel do Harvest **tự chọn** (một sheet dùng chung, hoặc mỗi shop một sheet); Hub nhận "shop" = **tên
sheet**. SP đã có dữ liệu trên Hub (lấy từ file/sheet/máy khác) thì **bỏ qua, không mở trang**; bản trên Hub cũ hơn **N ngày**
(mặc định 30, đặt được) thì lấy lại. Thay cho mục "Để ngỏ" ở mục 5 (luôn cào lại).

1. **Giao diện** (chỉ app Harvest; Scrape / Update không đổi):
   - Shell Harvest 3 tab: **Lấy dữ liệu** | Tài khoản & Proxy | Cài đặt. Không dựng màn Workspace / Cấu hình BigSeller / Update /
     Auto Run / Scrape Multi; thanh trạng thái ẩn cụm "N tài khoản BigSeller · M shop". Không còn chữ "BigSeller" ở chỗ user
     Harvest nhìn thấy (tab, nhãn, tooltip, hộp thoại, log, overlay — overlay ghi "Sheet: …" thay "Bigseller Account: …").
   - Màn **Lấy dữ liệu** (view/VM riêng `Modules/Harvest/HarvestView*` + `HarvestViewModel`, không nhồi vào `WorkspaceView`): nút
     "Chọn file Excel" + đường dẫn (nhớ qua lần mở sau, `harvest\harvest-settings.json`); "Đọc lại"; bảng sheet (ô tick — mặc
     định tick hết, sheet bỏ tick được nhớ —, Tổng link, Đã có, Còn phải lấy, Bỏ qua/lỗi, Lượt này); Chạy / Tiếp tục, Dừng, Reset…
     (có hỏi), Cào lại dòng đã bỏ; 3 số Hub + "Đẩy lại mục lỗi"; "Lấy lại nếu dữ liệu cũ hơn N ngày"; số cửa sổ, dòng mỗi lần,
     khung tk, nghỉ giữa link. Dưới là lưới tiến trình + log (bấm dòng tiến trình → đưa Brave lên trước). Overlay từng dòng /
     tổng kết khối giữ như GĐ5.
   - "Đã có" = SP lấy trên máy này còn hạn + SP Hub báo đã có còn hạn. Hub không trả lời → ghi chú "chỉ tính SP trên máy này".
   - Định dạng file (luật riêng của `HarvestWorkbookReader`; app Scrape vẫn dùng `ScrapeWorkbook` — link A, tiêu đề dòng 1, bắt
     buộc tên SP cột F): **chỉ cần một cột link SP Shopee**. Cột link = cột có NHIỀU ô là link SP tách được id
     (`HarvestItemKey` ra `id:`) nhất trong 200 dòng đầu, hoà → cột trái (một ô "Ghi chú" lẻ hay cột "Link shop" đứng trước không cướp
     được); không cột nào có id SP → cột nhiều link Shopee nhất; không có → cột A. Host Shopee gom một chỗ
     (`HarvestLinks.IsShopeeHost`: `shopee.{vùng}`, `*.shopee.{vùng}`, `shp.ee`, `shope.ee`). Ô chỉ là link khi không có khoảng trắng
     và (có `http(s)://` / `www.` hoặc có path) — tên miền trơn "Shopee.vn" / "Shopee.Link" (hay gặp ở tiêu đề) không tính. Dòng 1 là
     tiêu đề, TRỪ KHI ô cột link ở dòng 1 đã là link. Ô cột link là link → phải lấy (tên SP không bắt buộc — overlay lấy tên từ
     JSON); ô trống hoặc chữ không phải link ("hết hàng", "x", tiêu đề gộp) → dòng không có link, bỏ. Cột chọn có < ½ số dòng là link
     SP, hoặc có dòng chữ không phải link → cảnh báo (`HarvestSheetInfo.Warning`, vd "sheet X: chỉ 3/200 dòng có link SP ở cột C"):
     cột "Ghi chú" trên màn + log đầu lượt sheet. File GĐ5 (tiêu đề + link cột A) đánh số dòng y như cũ.
   - Ô số (N ngày, số cửa sổ, dòng mỗi lần, khung, nghỉ giữa link) nhập ngoài khoảng → ô hiện ngay giá trị đã kẹp (0 ngày → 30,
     > 3650 → 3650, < 1 → 1, cặp nghỉ theo `ScrapeRestWindow.Resolve`) và lưu đúng giá trị đó.
2. **Định danh:** đơn vị chạy là (file, sheet); các sheet tick chạy **lần lượt** trong một phiên (sheet sau thấy SP sheet trước
   vừa lưu). Khoá tiến độ `HarvestSource.SheetKey` = đường dẫn đầy đủ chuẩn hoá (chữ thường, `\`) + `|` + tên sheet, "tài khoản"
   của kho `harvest-progress.json` = `HarvestSource.AccountId` (`"harvest"`).
   - **Tập `done` / `failed` TOÀN CỤC theo khoá SP** (`HarvestItemKey`): SP đã lưu ở sheet/file nào cũng tính là đã có. Luật lỗi
     vĩnh viễn 2 lượt giữ nguyên (mỗi lần bấm Chạy = một `RunId`, dùng chung cho mọi sheet của lượt).
   - Outbox **schema v4** (`MigrateV3ToV4`, một giao dịch): `done(item_key PK, saved_at)` gộp các target, giữ `saved_at` mới nhất;
     `failed(item_key PK, …)` gộp, `hits` = lớn nhất (không cộng — cùng lượt ở 2 sheet không thành 2 lượt), lý do/mốc/lượt của bản
     mới nhất, khoá đã có trong `done` bị bỏ. `pending` / `counters` / `meta` không đổi. Bản app GĐ5 không mở được DB v4.
   - Tập `done` cục bộ cũng theo hạn N ngày (`DoneKeys(savedSince)`): SP lấy trên máy quá N ngày thì lấy lại như bản trên Hub.
   - SP Hub TỪ CHỐI (mục outbox của SP đang `failed`, không còn mục `pending` nào của SP đó) KHÔNG tính là đã có → lượt sau lấy lại;
     "Đẩy lại mục lỗi" đưa về `pending` → lại là đã có. Mục chờ đẩy bình thường vẫn là đã có (không lấy trùng). `done` có thêm cột
     `item_id` (v4; migration suy từ khoá `id:` cũ, khoá `url:` cũ để NULL = giữ như cũ).
   - API: `HarvestedItem.RecordDone` / `HarvestRunOptions.RecordDone` (bool) thay `DoneTarget`; `IHarvestFailureSink` bỏ tham số
     target; `HarvestOutbox.DoneKeys(since)`, `ClearDone(keys)`, `FailedKeys(minRuns)`, `ClearFailed(keys)`.
3. **Gửi Hub:** `account_id` = `"harvest"` (hằng), `sheet` = tên sheet, `row_no` như cũ (chỉ số dòng nén). Hub không ràng buộc gì
   thêm với `account_id` (chỉ độ dài ≤ 256; `stats` lọc theo account/sheet).
   - **Ảnh hưởng app đăng SP:** nguồn trên Hub nay là ("harvest", tên sheet) — không còn "TK BigSeller × sheet". Hai sheet cùng
     tên ở hai file khác nhau chung một nguồn trên Hub. App đăng nên tự đọc Excel ra itemId rồi gọi API theo itemId
     (`by-items`), hoặc chọn nguồn theo sheet với `account_id` cố định `"harvest"`.
4. **Bỏ qua SP đã có trên Hub (còn hạn):**
   - Hub: `POST /api/harvested-products/known` (`HubRoutes.HarvestedProductsKnown`), body `{itemIds (≤ 500, đếm cả trùng, Hub khử
     trùng), maxAgeDays (1..3650)}` → `{items:[{itemId, harvestedAt}]}` các id có dữ liệu với mốc lấy gần nhất còn trong hạn. KHÔNG
     trả raw. Lỗi: thiếu itemIds → 400 `item-ids-required`; quá trần → 400 `too-many-ids`; maxAgeDays sai → 400 `max-age-days`.
   - Mốc "lần lấy gần nhất" = `harvested_products.harvested_at`: ghi bản mới → đặt bằng mốc mới; hash TRÙNG → `sqlBumpAt` nhích lên
     GREATEST → lấy lại SP (kể cả JSON y hệt) luôn làm mới mốc. `updated_at` KHÔNG dùng (hash trùng không đụng tới). Không cần
     migration 6.
   - Client: `HubClient.GetHarvestedKnownAsync` (khử trùng, bỏ id ≤ 0, chia lô 500, một lô hỏng là ném cả lời gọi);
     `HarvestPlanning.AskHubAsync` (không ném — Hub không trả lời / chưa nối Hub → `Known = null` + lý do, chỉ dựa vào `done` cục
     bộ, log rõ; huỷ của caller thì ném); `HarvestDoneRebuild.Build(…, hubKnown)` — dòng có khoá `id:` trùng itemId Hub báo → đã
     có. Khoá `url:` / `txt:` không hỏi Hub được. SP đã có trong `done` cục bộ không hỏi Hub.
5. **Engine:** không đổi luồng; job Harvest dựng `ScrapeRunner` thẳng với `bigSellerAccountId = "harvest"`, sheet = tên sheet,
   workbook = file đã chọn (`ScrapeViewModel.RunHarvestAsync` / `HarvestSheetBodyAsync`, dùng chung `RunSession`, khung tk,
   `SessionAccountPool`, watchdog, link mẫu, khoá `.lock` / xử lý chờ như GĐ5). `JobHandle.Target/Shop` nullable cho job Harvest.
   Lỗi hạ tầng toàn cục (key proxy chết / chỗ lưu hỏng) hoặc file đang bị khoá → dừng cả lượt; sheet đọc lỗi → bỏ sheet đó.
   Vòng sheet tách thành `ScrapeViewModel.RunSheetsAsync` (delegate chạy một sheet) + `EndAfterReadError` / `EndAfterRun` để test
   thứ tự, `RunId` chung cả lượt, dừng khi `StopRun`, huỷ thì dừng ngay.
6. **Gỡ phần chỉ phục vụ mô hình cũ:** `HarvestRunConfigStore` + `RunConfigSource`, `HarvestWorkbookResolve`, `SharedWorkbookPolicy`,
   `RoleText`, `HarvestDoneTarget`, `HarvestRuntime.PendingSaveWait`; mọi nhánh `IsHarvest` trong `ScrapeViewModel` (đường Scrape),
   `ScrapeTargetViewModel`, `ScrapeProgressReset`, `ScrapeStatsViewModel`, `WorkspaceViewModel` / `WorkspaceView` /
   `WorkspaceShopViewModel` / `WorkspaceAccountViewModel`, `BigSellerViewModel` / `BigSellerView`, `UpdateRunTargetViewModel`,
   `ShellViewModel` — các file này về đúng bản trước GĐ3 (đường Scrape không đổi hành vi).

**Tiêu chí nghiệm thu GĐ6:**
- [ ] `ShopeeHarvest.exe` mở ra màn "Lấy dữ liệu" với nút chọn file Excel; shell 3 tab, không có chữ "BigSeller" ở tab / ribbon /
      màn chính / thanh trạng thái (có test dựng shell + view). App Scrape vẫn đủ 4 tab, danh sách tài khoản như cũ (có test).
- [ ] Chọn file nhiều sheet và file một sheet đều liệt kê đúng sheet + số link; sheet tick chạy lần lượt; đường dẫn + sheet bỏ
      tick nhớ qua lần mở sau.
- [ ] File chỉ một cột link (có và không có tiêu đề), link ở cột khác A, dòng thiếu tên SP: đều lấy đúng các dòng có link. Cột
      "Ghi chú" / "Link shop" không cướp cột link SP; chữ không phải link bị bỏ và có cảnh báo; `shope.ee` được nhận.
- [ ] SP Hub từ chối không bị coi là đã có; mục chờ đẩy bình thường vẫn là đã có.
- [ ] Vòng nhiều sheet: đúng thứ tự, `RunId` chung, sheet đọc lỗi bị bỏ riêng, lỗi hạ tầng / file khoá / huỷ dừng cả lượt (test).
- [ ] Cùng một SP ở 2 sheet / 2 file chỉ mở trang một lần (tập `done` toàn cục); SP Hub đã có còn hạn không mở trang; quá N ngày
      thì lấy lại; Hub sập → vẫn chạy, chỉ bỏ qua theo `done` cục bộ, log nói rõ.
- [ ] DB outbox v3 thật lên v4 không mất mục chờ đẩy, đếm, link mẫu; `done` gộp đúng (test migration).
- [ ] `POST /api/harvested-products/known`: lấy lại với `raw_hash` trùng làm mới mốc; trần 500; `maxAgeDays` cắt đúng; không trả raw
      (Postgres thật).
- [ ] Hub nhận `account_id = "harvest"`, `sheet` = tên sheet.
- [ ] Build Release 0 warning hai solution; test Core / Workspace / Hub / JS xanh.

### GĐ7 — Ext bấm nút kiểu BigSeller, ext tự đẩy Hub

User chốt (2026-11-18): extension `shopee-harvest` có **hộp nổi** góc dưới phải trên trang SP, bấm **"Lấy dữ liệu"** thì mới lấy
JSON và **đẩy thẳng lên Hub bằng token chung** (`X-Api-Token` + `X-Machine-Id`). Hai cách dùng cùng một nút: (a) cài tay trên máy
không có app, người dùng tự bấm — SP lưu **không gắn nhóm** (không account / sheet / dòng); (b) app Harvest mở trang rồi **tự bấm
đúng nút đó bằng chuột thật qua CDP**, ext tự đẩy Hub kèm nguồn, app chỉ chờ kết quả.

1. **Hộp nổi** (`panel-core.js` thuần + `panel.js`, content script ISOLATED `document_idle`, Shadow DOM đóng): hiện SP đã có trên
   Hub chưa + lấy lúc nào (`known`, chỉ khi bấm tay), số chờ gửi / lỗi của hàng đợi ext, kết quả lần bấm gần nhất; chưa cấu hình
   Hub → nút "Mở cài đặt". Chỉ nhận cú bấm `isTrusted`. Bị đẩy khỏi trang SP (đăng nhập / xác minh / không phải SP) → hộp vẫn hiện
   đúng loại lỗi trong 2 phút. SPA đổi SP → hỏi lại trạng thái.
2. **Lấy JSON**: đi đúng `__launcherExecuteHarvestStep` với `inPlace` (không điều hướng lại — giữ JSON đã bắt; chưa bắt thì chờ / tải
   lại một lần / captcha / notProduct / loginRequired / traffic như cũ).
3. **Làm sạch phía ext** (`pdp-clean.js`): bản JS của `HarvestPayloadCleaner` + phần tóm tắt của `ShopeePdpParser`; ra GIỐNG HỆT
   C# (cùng chuỗi, cùng `raw_hash`, cùng cột). Bảng ký tự bị escape của System.Text.Json (.NET 8, UnsafeRelaxed) sinh từ chính .NET.
   Bảo đảm bằng file kỳ vọng chung `tests/Shopee.Core.Tests/Fixtures/pdp-clean/{cases,expected}.json` (7 fixture thật + ca tổng
   hợp): test C# giữ bản C# đúng file, test JS giữ bản JS đúng file.
4. **Gửi Hub** (`hub-client.js`, `click-flow.js`): request y như client C# (`{machineId, clientNow, items:[HarvestedProductItem]}`,
   số nguyên ghi đúng từng chữ số). Kết quả gắn vào kết quả bước: `hub.status` = `saved` | `queued` | `rejected` | `invalid` |
   `failed`. Quyền host tối thiểu: Shopee + Hub mặc định + localhost; Hub khác xin quyền lúc bấm Lưu ở trang Cài đặt.
5. **Hàng đợi ext** (`hub-queue.js`, `chrome.storage.local`, mỗi mục một khoá): mất mạng / 5xx / 503 / 408 / 429 / 401 (bấm tay)
   → giữ, lùi dần 30 s → 15 phút (`chrome.alarms`), không trần số lần; 200 + mục ok=false / 4xx dữ liệu → "lỗi", hiện ở popup,
   nút "Gửi lại"; 413 nhiều mục → gửi lẻ. Trần 100 mục / 6 MB / 2 MB một mục — đầy thì báo lỗi, không âm thầm bỏ mục cũ.
   - (Sau phản biện GĐ7) Lùi dần **theo từng profile** (`manual` = cấu hình trang Cài đặt, `auto` = cấu hình app truyền): profile
     gặp lỗi tạm / token / chưa cấu hình chỉ hoãn chính nó, profile kia gửi tiếp (trước đây mục `manual` đầu hàng chặn cả `auto`).
     Sau 413, profile đó gửi lẻ cho tới khi hết mục chờ (không xen lô / lẻ).
   - Bấm tay mà Hub từ chối ngay lần gửi đầu (ok=false / 4xx) → SP vẫn vào hàng đợi ở trạng thái **lỗi** kèm lý do (popup hiện,
     "Gửi lại" được); chế độ tự động thì không (app tự lấy lại lượt sau).
   - Hub của app là `http://<máy khác>` (vd IP LAN) → báo đúng lý do: ext không gửi token qua http ngoài localhost, cần https hoặc
     localhost. `chrome.storage.local.setAccessLevel(TRUSTED_CONTEXTS)` lúc nạp SW (content script của ext không đọc storage).
6. **Chế độ tự động** (`HarvestClickStep`, `RunnerExtensionRpc.HarvestClick`): RPC `prepareHarvestClick` (mở link, gắn ngữ cảnh
   `account_id="harvest"`, sheet, dòng, link sạch + link gốc, RunId, Hub URL / token / mã máy của app; chờ hộp ≤ 15 s; trả toạ độ
   nút đã cuộn vào tầm nhìn; không có hộp → ext tự chạy bước tại chỗ, trả đúng loại kết quả) → app bấm chuột thật
   (`Input.dispatchMouseEvent`, trong 40% giữa nút) → `getHarvestClickResult(token)` tới khi xong (cú bấm không tới sau 8 s → hỏi
   lại toạ độ, bấm lại, tối đa 2 lần; trần 600 s). Luật GĐ5–GĐ6 giữ nguyên (`HarvestRowProcessor`): `saved` → sink
   `ExtensionPushedHarvestSink` chỉ ghi `done` + link mẫu (outbox không nhận mục mới, worker vẫn đẩy nốt mục cũ); `queued` /
   `rejected` → lỗi tạm, KHÔNG `done`; `invalid` → lỗi vĩnh viễn (luật 2 lượt); `failed` / ext không báo kết quả Hub / app chưa
   nối Hub → dừng job như lỗi chỗ lưu.
   - (Sau phản biện GĐ7) **Dừng** tới giữa lúc prepare (tải trang / chờ URL / chờ hộp) → trả kết quả `aborted`, KHÔNG chạy bước lấy,
     KHÔNG đẩy Hub; bước lấy của luồng hộp nổi không tự xoá cờ huỷ (`keepAbort`); keepalive trả về theo trạng thái launcher.
   - (Sau phản biện GĐ7) **Chống bấm trượt có hệ thống**: khi PING, hộp kiểm `elementFromPoint(tâm nút)` đúng là hộp (bị che → không
     sẵn sàng, `covered: …`), báo `visualViewport.scale` + `devicePixelRatio`; background báo zoom tab (`chrome.tabs.getZoom`). Zoom tab
     / thu phóng trang khác 100% → app KHÔNG bấm (không quy đổi chắc được toạ độ CSS px ↔ toạ độ chuột CDP), báo rõ "đặt zoom 100%".
     Cầu dao app: `HarvestPanelClickFailure.BreakerThreshold` = 3 dòng LIÊN TIẾP bấm trượt (không nhận / bị che / ngoài khung nhìn /
     zoom / CDP bấm lỗi) → dừng CẢ job (StopJob, tiền tố "Bấm nút hộp nổi lỗi: ", không chữ captcha / verify / proxy), không bỏ dòng;
     dòng khác chen vào thì đếm lại.
   - (Sau nghiệm thu GĐ7) Ba số Hub trên màn Harvest + dòng "Hub: …" của bảng tổng kết khối: "đã nhận" = outbox app đẩy + SP ext tự đẩy
     (bộ đếm bền `counters.ext_saved`, tăng cùng giao dịch ghi `done`); "app chờ đẩy" / "lỗi" = hàng đợi PHÍA APP.
   - **Hub sập ở chế độ tự động — chọn "ext giữ trong hàng đợi riêng + app coi là lỗi tạm"**: SP đã lấy không mất (nằm bền ở ext,
     tự gửi khi Hub lên); app không ghi `done` vì chưa chắc Hub nhận (hàng đợi ext có thể bị xoá / đầy / bị từ chối) — lượt sau
     hỏi Hub (`known`): đã có thì bỏ qua, chưa có thì lấy lại. Đổi lại: Hub sập lâu thì lượt sau có thể lấy lại vài SP còn kẹt.
7. **Hub**: batch nhận mục không nguồn (đã có từ GĐ1: không trường nguồn nào → chỉ upsert `harvested_products`). Thêm
   `HarvestRawGuard`: cắt `data.account` → `{}`, `product_shipping` chỉ còn nơi gửi, bỏ `shop_vouchers` dù client nào gửi; raw sạch
   thì giữ nguyên raw + `raw_hash` của client; phải cắt thì tính lại hash từ chuỗi đã cắt; cần cắt mà có khoá trùng → từ chối mục
   (`raw-private`). KHÔNG chuyển sang "Hub luôn tự tính `raw_hash`": hợp đồng hiện có (và test) coi hash là định danh nội dung do
   client gửi; hai client đã chứng minh ra cùng chuỗi + cùng hash nên không lệch.
8. **Cài máy khác**: Load unpacked từ `extensions\shopee-harvest` cạnh `ShopeeHarvest.exe` hoặc thư mục giải nén từ zip; nhập Hub
   URL / token / mã máy ở trang Cài đặt (README trong thư mục ext). `manifest.json` 1.1.0.
9. **JSON giả từ script trang** (phản biện GĐ7, ngoài phạm vi ban đầu): script bất kỳ trên shopee.vn bắn được event `get_pc` giả vào
   `pdp-store`. Kênh bí mật hook ↔ store **KHÔNG làm**: mọi đường trao bí mật giữa world MAIN và ISOLATED đi qua DOM / `window`
   (event, `postMessage`, `MessagePort` chuyển qua `postMessage`) mà script trang nghe được — tin `postMessage` gửi lúc
   `document_start` tới SAU khi script inline đầu tiên của trang có thể đã gắn listener; bí mật gửi kèm từng tin thì trang đọc được
   ngay ở tin đầu. Chặn rẻ thay thế: trước khi đẩy Hub, `item_id` VÀ `shop_id` của JSON phải khớp URL trang đang xem (shop lệch →
   `rejected`, lỗi tạm, không vào hàng đợi — có thể là link cũ của SP đổi shop); Hub vẫn kiểm `item_id`/`shop_id` khớp mục.

**Tiêu chí nghiệm thu GĐ7:**
- [ ] Trang SP Shopee có hộp nổi góc dưới phải (Shadow DOM đóng); trang không phải SP thì không có; bấm bằng script trang
      (`isTrusted=false`) không làm gì (test JS).
- [ ] Bấm tay: SP lên Hub **không** có dòng `harvested_product_sources`; hộp báo "✓ Đã lưu Hub"; chưa cấu hình → hộp nhắc mở cài
      đặt; mất mạng / Hub 503 → "đã vào hàng đợi", alarm gửi lại, popup có số chờ / lỗi + "Gửi lại".
- [ ] `pdp-clean.js` ra cùng chuỗi + cùng `raw_hash` + cùng cột với C# trên 7 fixture thật + mọi ca tổng hợp (cả ca bị từ chối).
- [ ] JSON gửi Hub không còn `data.account` (khác `{}`), `delivery_address`, `shop_vouchers`; Hub tự cắt nếu client gửi lên (test
      Postgres thật); raw sạch thì Hub giữ nguyên hash client.
- [ ] Chế độ tự động: app chờ hộp, bấm đúng toạ độ nút bằng `Input.dispatchMouseEvent`, bấm lại khi trượt, ánh xạ kết quả ext sang
      các loại kết quả của app; `done` chỉ ghi khi Hub đã nhận; Hub sập không ghi `done`, không mất SP (test IO giả).
- [ ] Không có token / URL Hub viết cứng trong code ext; quyền host chỉ Shopee + Hub (+ localhost).
- [ ] Dừng giữa lúc chờ hộp → không lấy, không đẩy Hub; mục `manual` hỏng không chặn mục `auto` (và ngược lại); hộp bị che / trang
      zoom ≠ 100% → không bấm, báo rõ; 3 dòng liên tiếp bấm trượt → dừng job; ba số Hub tính cả SP ext tự đẩy (test).
- [ ] Build Release 0 warning (workspace, Hub); test Core / Workspace / Hub / JS xanh; chạy thật trên Brave (bấm tay + app) do user
      xác nhận.

### GĐ7.1 — sửa giao diện + nối Hub cho Harvest

User chạy bản GĐ6+GĐ7 (2026-11-18) báo: dải ô số trên màn Lấy dữ liệu bị xén chữ và đè lên hàng nút; thiếu chọn tất cả sheet; màn
báo "Không hỏi được Hub (chưa nối Hub)" — Workspace đọc `SuitePaths.RootFile("hub-client.json")` (`%AppData%\ShopeeBackend\Workspace`)
mà máy user chỉ có cấu hình ở `%AppData%\ShopeeSuite\hub-client.json`, và Workspace không có màn nhập Hub → `CoordinationRuntime.Client`
null → `known` không chạy, extension không nhận được cấu hình Hub ở chế độ tự động, outbox không đẩy được.

1. **Giao diện** (`Modules/Harvest/HarvestView.xaml`): ô số bỏ chiều cao cố định (theme TextBox MinHeight 30 + Padding 9,4 — đặt
   Height 28 là xén chữ), rộng 72 (đủ 4 chữ số), bỏ margin âm; dải cấu hình / hàng nút / dòng trạng thái là 3 khối xếp dọc trong một
   StackPanel, mỗi khối là WrapPanel theo NHÓM (nhãn + ô + đơn vị) → cửa sổ hẹp thì xuống dòng nguyên nhóm, không chồng nhau. Test dựng
   màn ở 1100 / 1900 px × 100 / 125 %: chữ mọi ô số không xén (ExtentHeight ≤ ViewportHeight), không ô nào chồng lên nút; biến môi
   trường `HARVEST_RENDER_DIR` lưu ảnh PNG.
2. **Chọn tất cả sheet:** ô ở tiêu đề cột "Chạy" (`HarvestViewModel.AllSheetsChecked`: true = tất cả, false = không, null = một phần);
   bấm → tick hết / bỏ hết (đang một phần → tick hết), nhớ như tick tay (lưu một lần).
3. **Nối Hub cho Harvest:**
   - Cài đặt → **Kết nối Hub** (`HarvestHubView` / `HarvestHubViewModel`, CHỈ app Harvest): URL, token (ô mật khẩu, token đã lưu không
     hiện lại — để trống = giữ nguyên), mã máy chỉ đọc; **Lưu** ghi `hub-client.json` của Workspace rồi `CoordinationRuntime.Reconnect()`
     ngay; **Kiểm tra kết nối** gọi `/health` rồi `stats` có token (phân biệt "không tới được Hub" / "token sai"); **Lấy cấu hình từ
     Shopee Suite** đọc `%AppData%\ShopeeSuite\hub-client.json` CHỈ khi người dùng bấm, điền URL, giữ token ẩn chờ Lưu.
   - Không tự đọc file của Suite lúc khởi động: đọc ngầm token của app khác (có thể là Hub / token khác người dùng muốn) là thao tác
     người dùng không thấy; thay vào đó màn Lấy dữ liệu GỢI Ý ("có cấu hình Hub của Shopee Suite… bấm Lấy cấu hình") khi chưa nối mà
     file Suite có mặt.
   - Màn Lấy dữ liệu: dòng trạng thái Hub (đã nối: URL / chưa nối: hậu quả + cách sửa) + nút "Cài đặt Hub"; lưu Hub xong cập nhật ngay.
   - **Init chỉ-client:** `CoordinationRuntime.ClientOnly = true` cho Harvest (đặt trước init) → `InitForCurrentMode` / `Reconnect` chỉ
     dựng `Client` (`InitClientOnlyFromConfig`): không `HttpCoordinationHub` (không heartbeat máy, không poll `/fleet`, không fold
     ledger, không kéo cấu hình / cookie BigSeller, không tranh việc với app Scrape cùng máy, không cùng mã máy heartbeat 2 process).
     Harvest từ GĐ6 không dùng gì của `HttpCoordinationHub` (không lease theo dòng, không ledger; tiến độ dựng lại từ `done`); bỏ dòng đặt
     `HttpCoordinationHub.ProgressFoldOp = Harvest`. Các app khác: `ClientOnly` mặc định false, không đổi.
   - Token không ra log / câu báo (kể cả câu báo "token sai").
4. **Vòng sửa sau phản biện (user chốt V2):**
   - **V2 — file cấu hình Hub RIÊNG của Harvest:** `<SuitePaths.Root>\harvest\hub-client.json` (`HarvestHubPort.Store` =
     `new HubClientConfigStore(path)` — kho nhận đường dẫn). App Harvest gán `CoordinationRuntime.ClientStore` = kho này trước init →
     init / Reconnect / `HarvestHubAccess` đọc file riêng; app Scrape / Update vẫn `HubClientConfigStore.Shared`
     (`<Root>\hub-client.json`), không đổi. Lưu ở Harvest không tạo / sửa file chung (test). Sửa chú thích sai đường dẫn
     (`%AppData%\ShopeeSuite\…` → `<SuitePaths.Root>` = `%AppData%\ShopeeBackend\Workspace\…`) ở `HubClientConfig.cs`,
     `HubServerConfig.cs`, `MachineIdentity.cs`.
   - **V1 — luật URL chung với extension** (`HarvestHubUrl`, bản C# của `normalizeHubUrl`): chỉ https, hoặc http tới localhost /
     127.0.0.1; chuẩn hoá về gốc `scheme://host[:port]`. http ra ngoài máy → cảnh báo đỏ, không Lưu, Kiểm tra chỉ gọi `/health`
     (KHÔNG gửi token). Đổi URL khác URL đã lưu (hoặc khác URL lấy từ Suite) → không tự gửi token cũ, bắt nhập lại. URL khác Hub mặc
     định (không phải localhost) → nhắc cấp quyền ở trang Cài đặt của extension. (Chưa làm: app tự hỏi extension có quyền trước khi
     chạy — extension hiện báo "Chưa cấp quyền truy cập …" vào hàng đợi của nó.)
   - **V3 — test hành vi `ClientOnly`** (Core, cấu hình giả hợp lệ ở kho tạm): sau `InitForCurrentMode()` và `Reconnect()`: `Hub` null,
     `Coordination.Hub` là NoOp, `Client` có, `OrdersSlot` / `Relogin` null; reset static sau test.
   - **V4:** `HubClientConfigStore.Save` trả `bool`; Lưu hỏng → báo lỗi (đường dẫn file), không nối lại, không "Đã nối".
   - N1 Lưu xong tự Kiểm tra kết nối (token sai → báo rõ, không xanh; màn chính "Hub chưa dùng được"); N2 Lưu xong, app rảnh + có file
     → quét lại; N3 lấy từ Suite: 3 câu báo thiếu file / file hỏng / thiếu URL-token; N4 Lưu xong → worker outbox bỏ mốc lùi dần + mốc
     hẹn của mục chờ (`ResetBackoffAsync` / `HarvestOutbox.ClearDeferrals`) rồi đẩy ngay; N5 `ObjectDisposedException` lúc Reconnect →
     lỗi tạm "kết nối Hub vừa đổi" (không phải "lỗi outbox"); N6 bỏ `xUnit1031` (test dựng màn: VM quét file async trước, view dựng
     trên STA).
5. **Gom cấu hình Harvest về MỘT màn "Cài đặt"** (`HarvestSettingsView` / `HarvestSettingsViewModel`, chỉ app Harvest): Kết nối Hub (đầu màn,
   nút "Cài đặt Hub" mở thẳng màn này) · Hiệu năng (giữ: CPU/RAM → `BraveFleet.MaxConcurrentWindows` chặn số Brave của Harvest) · Thu phóng ·
   Kho tài khoản Shopee & Proxy · Extension (`extensions\shopee-harvest` cạnh exe, "Mở thư mục", hướng dẫn Load unpacked); bỏ AI ở Harvest,
   app Scrape / Update giữ màn `LocalSettingsView` cũ có AI.
6. **Dải "Từ dòng / Đến dòng" từng sheet** (số dòng Excel thật; mặc định dòng dữ liệu đầu → 0 = tới hết; nhớ theo (file, sheet) ở
   `harvest-settings.json` → `SheetRanges`): `HarvestRowRange.Restrict` đổi dải Excel sang dòng nén qua `HarvestWorkbookRange.ExcelRows`
   — màn đếm và job (`HarvestSheetJob.FromRow/ToRow`) cùng gọi. Nhập: Từ < dòng dữ liệu đầu → kẹp; Đến < Từ (≠ 0) → báo lỗi, giữ
   dải cũ (không tự thành "tới hết"). Reset / "Cào lại dòng đã bỏ" chỉ đụng SP trong dải. Nút "Áp dải cho sheet đã tick" (lấy dải sheet
   đang chọn). Mọi chỗ HIỂN THỊ số dòng của job Harvest (log, overlay "✓ Đã xong dòng N" / "Xong dòng a–b", cột Dòng + Trạng thái bảng
   Tiến trình, tổng kết bỏ qua) là số dòng Excel: `HarvestRunOptions.DisplayRow` = `HarvestRowRange.ExcelRowMap` chụp một lần đầu job;
   engine, tiến độ, sổ bỏ qua, `row_no` gửi Hub vẫn theo dòng nén.

**Tiêu chí nghiệm thu GĐ7.1:**
- [ ] Ô số không xén chữ, không đè hàng nút ở 1100 / 1900 px × 100 / 125 % (test dựng màn + ảnh).
- [ ] Ô tiêu đề "Chạy" 3 trạng thái, bấm tick / bỏ hết, nhớ qua lần mở sau (test VM).
- [ ] Lưu cấu hình Hub → nạp lại đúng, nối lại ngay; lấy từ file Suite (file giả); chưa cấu hình → báo "Chưa nối Hub" kèm cách sửa;
      app Scrape không có mục Kết nối Hub (test).
- [ ] Harvest init chỉ-client (không suất workspace); user nhập Hub trên máy thật → màn báo "Đã nối Hub", `known` chạy, outbox đẩy được.
- [ ] Cấu hình Hub của Harvest nằm ở `harvest\hub-client.json`; Lưu ở Harvest không tạo / sửa `hub-client.json` chung (test).
- [ ] URL http ra ngoài máy: cảnh báo, không lưu, không gửi token; đổi URL không tự gửi token cũ (test); lưu hỏng / token sai báo rõ.

### GĐ7.2 — sửa bấm nút khi chạy thật

**Triệu chứng (2026-11-20, `workspace-harvest-Linh QA.log` dòng 551–635, `scrape.log` ~6700–6793):** 2 cửa sổ (P1 vpyd5qs67g,
P2 vngccng885, mỗi cửa sổ một proxy KiotProxy) mở lúc 09:02:3x, lưu được dòng 54–56 và 110–112; từ 09:08:32 / 09:08:37 CẢ HAI cửa
sổ cùng báo "Bấm nút "Lấy dữ liệu" 2 lần mà extension không nhận"; 3 dòng liên tiếp → cầu dao dừng job. Mọi Brave của Harvest đều
log "Nạp 1 extension từ Brave mặc định: BigSeller- Product Scraper & Promotion Management."

**Điều tra (không mở Brave / app):**
- (a) Ext BigSeller che hộp — **bác bỏ cho trang SP**: manifest bản cài `kkfocohhekldeddhkllgofalggnlhhae/3.50.6_0` chỉ có content
  script Shopee cho trang người bán (`banhang.shopee.vn`, `seller.shopee.*`), không có quyền `scripting`/`tabs` → không vẽ gì lên
  `shopee.vn/...-i.x.y`; các `tabs.create/update` của nó chỉ chạy khi content script của nó (lazada/taobao/tiktok…) nhắn. Vẫn sai:
  Harvest không được nạp ext lạ. Lỗi ở `BraveProfileManager.CollectUserExtensions` — Harvest chỉ lọc "Product Copy" + runner, ext
  BigSeller tên khác lọt qua.
- (c) "(hook)" = `source` của JSON (bắt ngay ở lần chờ đầu, khác `hook-reload`), KHÔNG phân biệt đường bấm hay đường "không có hộp".
  Đường bấm ĐÃ chạy được: mỗi dòng thành công mất 10–13 s từ "Link tiếp theo … lúc" tới "Đã lấy" (vd dòng 55: 09:04:52 → 09:05:03),
  còn nhánh không có hộp chỉ chạy khi `waitPanelReady` hết 15 s (`PANEL_READY_WAIT_MS`) → ≥ 15 s + tải trang. Lượt 08:01–09:02 cũng
  vậy (dòng 5: 08:01:28 → 08:01:38).
- (d) Popup / modal Shopee đè góc — **bác bỏ cho ca này**: bị che thì PING trả `covered` → không sẵn sàng → nhánh lấy tại chỗ
  (thành công, không phải "không nhận"). Lời "không nhận" chỉ ra khi hộp báo sẵn sàng, CDP trả lời `mousePressed/Released` không lỗi
  mà hộp không nhận `click` (state vẫn `pending`) — cả hai lần, cả lần hỏi lại toạ độ.
- (b') **Máy tắt màn hình — bằng chứng mạnh nhất** (kiểm sau vòng nghiệm thu 1): `powercfg` (chỉ đọc) báo "tắt màn hình sau" khi cắm
  điện = `0x12c` = **300 s = 5 phút**; ngủ máy khi cắm điện = không bao giờ. Log: người dùng bấm Chạy lúc 09:02:31 (dòng "Dải: từ
  dòng 2 tới hết"), dòng 56 còn lưu được lúc 09:06:51, dòng 57 tải lúc 09:07:59 rồi cú bấm đầu tiên trượt (kết luận 09:08:32) — tức
  hỏng đúng vào khoảng ~5 phút sau thao tác cuối của người dùng, ở CẢ HAI cửa sổ cùng lúc. Lượt 08:01–09:02 chạy liền cả giờ vì lúc
  đó người dùng đang thao tác (mở lại Brave thủ công 08:31…). Chưa chứng minh tuyệt đối (không bật được màn hình tắt để dựng lại),
  nhưng khớp cả hai điểm: "hai cửa sổ cùng phút" và "trang vẫn báo sẵn sàng". App Scrape / Update KHÔNG có `SetThreadExecutionState`
  (grep toàn `src` + `suite`) — chạy được vì bấm trong DOM và/hoặc người dùng không rời máy.
- (b) Cửa sổ thu nhỏ / ẩn — **giả thuyết còn lại, CHƯA dựng lại được** (không được mở Brave): 2 cửa sổ độc lập hỏng CÙNG phút
  (đồng hồ tường, không theo thời gian chạy — lượt trước chạy cả giờ với cùng ext BigSeller) → nguyên nhân ngoài, kiểu người dùng
  thu nhỏ / Win+D / khoá màn. Cờ chống bóp nền đã đủ (`--disable-backgrounding-occluded-windows`, `--disable-renderer-backgrounding`,
  `--disable-background-timer-throttling`, `CalculateNativeWinOcclusion` tắt — `BraveProfileManager.BuildBraveArguments`), nhưng cửa
  sổ THU NHỎ thì Chromium vẫn ẩn view; elementFromPoint trong trang vẫn chạy (hộp báo sẵn sàng) còn chuột CDP có thể bị bỏ ở phía
  trình duyệt mà vẫn trả lời thành công. App Scrape không gặp vì bấm nút BigSeller bằng `button.click()` trong DOM
  (`extensions/shopee-scrape/content.js`), không đi chuột CDP. `Page.bringToFront` KHÔNG dùng: kích hoạt cửa sổ = bung cửa sổ thu
  nhỏ + cướp focus của người dùng.

**Sửa:**
1. Harvest KHÔNG nạp extension nào của Brave mặc định (`CollectUserExtensions` trả rỗng cho Harvest); Scrape giữ nguyên.
2. Log chẩn đoán mỗi cú bấm (log runner, không token): toạ độ bấm, rect nút, khung nhìn, zoom / thu phóng / dpr, `visibilityState`,
   `hasFocus`, phần tử ở ĐÚNG điểm bấm ngay trước khi bấm (`panelButtonRect` + `probe`), tab CDP nhận chuột (URL, có khớp URL hộp
   báo không, số tab trang). Sau mỗi lần chưa nhận: các sự kiện chuột trang nhận được (`pointerdown/mousedown/mouseup/click`, pha
   capture ở window, `isTrusted`, có trúng hộp không) — hộp ghi từ lần PING trước rồi xoá (`panel.js` `diag`).
3. (Vòng nghiệm thu 1) **Giữ máy thức + màn hình bật** suốt job Harvest: `DisplayKeepAwake` (`Shopee.Core/Platform`, đếm số bên giữ,
   thread riêng gọi `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED)`, nhả khi hết; ngoài Windows
   no-op; process chết thì Windows tự nhả) — gọi ở đầu `HarvestRunnerLoop.RunAsync` (`using`), nên chỉ app Harvest, mỗi cửa sổ một
   lượt giữ. An toàn vì: không đổi cài đặt hệ thống (chỉ yêu cầu tạm của tiến trình), chỉ giữ lúc có job, không chặn người dùng
   khoá máy tay (Win+L vẫn khoá → cú bấm vẫn trượt, lấy tại chỗ lo). Đổi lại màn hình không tự tắt khi job chạy — đúng ý.
   Cầu dao bấm trượt (`HarvestPanelClickFailure.Message`) nay khuyên thêm: đừng để máy tắt màn hình / khoá máy / bật bảo vệ màn
   hình. Lấy tại chỗ thay bấm thật liền 5 dòng (`InPlaceWarnEvery`) → một dòng cảnh báo gộp ở log runner (bộ xử lý dòng, `HarvestStepResult.CapturedInPlace`).
4. (Vòng nghiệm thu 1) **Lệnh `harvestCaptureInPlace` có biểu thức chạy trên SW** (`RunnerExtensionRpc.BuildServiceWorkerMethodExpression`)
   — bản đầu thiếu case nên rơi xuống đường popup (SW tự `sendMessage` cho chính nó → "Extension không phản hồi") và lấy tại chỗ
   hỏng ở môi trường thật. Có nhánh extension cũ (chưa có hàm → `state: "unsupported"`). Test chung: MỌI lệnh trong bảng `handlers`
   của `background.js` (cả shopee-harvest lẫn shopee-scrape) phải có case SW riêng (`PopupOnlyCommands` = rỗng; thêm lệnh đi đường
   popup phải liệt kê kèm lý do).
5. (Vòng nghiệm thu 1) Log chẩn đoán cú bấm chỉ ghi khi cú bấm CHƯA được nhận (dòng của các cú bấm trước được giữ đệm rồi xả cùng
   dòng "chưa nhận"); cú bấm trúng không ghi gì. Lấy tại chỗ kiểm tab vẫn đang ở đúng SP (`expectItemId`): sang SP khác → lượt báo
   lỗi tạm "Trang đã chuyển sang SP khác … trước khi lấy tại chỗ" (trang không phải SP như đăng nhập vẫn để bước lấy phân loại).
   `onPanelClick` (bấm "tay" tới muộn) chỉ xoá cờ Dừng khi launcher KHÔNG chạy (`runnerState.running`) và lệnh Dừng cũ hơn 60 s
   (`ABORT_FRESH_MS`); cú bấm của lượt app tới muộn sau Dừng không còn xoá cờ → không lấy + đẩy Hub sau khi người dùng đã Dừng.
6. Dự phòng: bấm đủ 2 lần mà không tới → `harvestCaptureInPlace(token)`: extension lấy TẠI CHỖ không cần cú bấm (cùng bước
   `__launcherExecuteHarvestStep` inPlace, cùng đẩy Hub kèm nguồn) — y như nhánh "không có hộp để bấm" đã có từ GĐ7. Chỉ chạy khi
   lượt còn `pending` và ngữ cảnh trên tab đúng token; cú bấm tới muộn bị từ chối (hộp đang bận), cú bấm tới trước thì không chạy lần
   hai. Không bắt đầu được (ext bản cũ, mất ngữ cảnh) → bấm trượt như cũ (cầu dao 3 dòng giữ nguyên). Lý do an toàn: không gọi mạng
   thêm (JSON lấy từ get_pc trang tự tải), cùng luật captcha / đăng nhập / traffic; chỉ mất "cú bấm người thật" ở dòng đó và log ghi rõ.

**Tiêu chí nghiệm thu GĐ7.2:**
- [x] Harvest + Brave mặc định có ext BigSeller / AdBlock → `--load-extension` chỉ có `shopee-harvest`, không log "Nạp … Brave mặc
      định"; Scrape vẫn nạp (test).
- [x] Bấm 2 lần không tới → nhờ lấy tại chỗ → dòng lưu được, không tính bấm trượt; lấy tại chỗ không bắt đầu được → bấm trượt như cũ
      (test C# IO giả + JS chạy background.js thật).
- [x] Mỗi cú bấm có một dòng log chẩn đoán đủ trường; không lộ token (test).
- [x] `harvestCaptureInPlace` có biểu thức SW, mọi lệnh trong bảng handler có case SW (test C# đối chiếu `background.js`); log chỉ ghi khi
      cú bấm trượt; lấy tại chỗ kiểm SP; cú bấm tay tới muộn không xoá cờ Dừng; 5 dòng lấy tại chỗ liền → cảnh báo gộp; keep-awake
      đếm đúng bên giữ (test C# + JS).
- [ ] Chạy thật: để máy tới khi màn hình tắt (5 phút không đụng chuột) → job Harvest vẫn lưu bằng cú bấm thật, màn hình không tắt.
- [ ] Chạy thật: thu nhỏ cửa sổ Brave giữa chừng → đọc log xác nhận giả thuyết (b) (`trang hidden` + "không có sự kiện chuột nào");
      dòng vẫn lưu được nhờ lấy tại chỗ.

### GĐ7.3 — cột has_video + sửa bỏ sót link video

**Vấn đề (2026-11-24, đọc DB thật qua `ssh vps-muinx`, chỉ SELECT):** 1271 SP; 730 SP có `raw.data.product_images.video` là object nhưng
chỉ 726 SP có `video_urls` không rỗng. 4 SP lệch: 3 SP `default_format = formats = null` nhưng `video_id` là đường dẫn
(`api/v4/11110105/mms/vn-….mp4`) → bộ tách (C# `ShopeePdpParser.VideoUrls`, JS `pdp-clean.js`) bỏ sót link; 1 SP (`17645623770`) `vid = ""`,
`video_id` hex 32 ký tự (dạng cũ), `duration = 24`, không format → không dựng được link. Ngoài ra app đăng / cập nhật SP đồng bộ từ Hub
muốn lọc thẳng SP có video, không đọc lại raw từng SP.

**Kiểm tiền tố link trên dữ liệu thật** (chỉ đọc):
- 726/726 `default_format.url` có host `https://mms.vod.susercontent.com` và đường dẫn `api/v4/<cc>/mms/<vid>.default.mp4`. KHÔNG phải
  `video_id`: ghép `https://mms.vod.susercontent.com/` + `video_id` ra link đúng 0/686 lần so với `default_format.url` (686 SP có
  `video_id` dạng `api/…` và `default_format`). `video_id` = đường dẫn của một rendition (`<vid>.1600008….mp4`; `formats[].path` trùng `video_id` ở 475/760 mục format,
  còn lại là rendition khác); `formats[].url` dùng host luân phiên `down-{ws,zl,bs,aka,tx}-vn.vod.susercontent.com`.
- Thử GET `Range: 0-0` (1 byte) trên CDN: `mms.vod…/` + `video_id` của 3 SP lệch → HTTP 206 `video/mp4`; cùng video với đuôi
  `.default.mp4` → 206; cặp đối chứng (SP có đủ cả hai) cũng 206 cả hai. Kết luận: link dựng từ `video_id` dùng được (là rendition, không
  phải bản `.default`), nên giữ đúng luật đã chốt: `VIDEO_BASE + video_id`.

**Làm:**
- Tách link: `default_format.url` → `formats[].url` như cũ; nếu CHƯA có link nào thì thử `video_id`: đã là `http(s)://` → giữ nguyên;
  chứa `/` hoặc kết thúc `.mp4` (không phân biệt hoa thường) → `https://mms.vod.susercontent.com/` + id (bỏ `/` đầu, cắt khoảng trắng kiểu .NET);
  còn lại (hex cũ, rỗng, không phải chuỗi) → không có link. C# (`VideoPathUrl`) và JS (`videoPathUrl`) cùng luật, khoá bằng 11 ca mới
  `video-*` trong `Fixtures/pdp-clean/cases.json` + `expected.json` (sinh lại bằng `HARVEST_PDP_GOLDEN_WRITE=1`).
- Hub migration 8: cột `harvested_products.has_video boolean NOT NULL DEFAULT false`; hàm `harvest_has_video(jsonb)` (một chỗ cho cả backfill
  lẫn upsert): `true` khi `data.product_images.video` là object và có ≥ 1 dấu hiệu `vid ≠ ""`, `video_id ≠ ""`, `default_format ≠ null`,
  `formats` không rỗng (mảng/object), `duration > 0` (số). Backfill `has_video` toàn bảng; backfill `video_urls` cho dòng đang rỗng
  (hoặc null) mà `video_id` là đường dẫn và raw không có `default_format.url` / `formats[].url` — không đụng `updated_at` / `harvest_count`.
  Không đặt chỉ mục (≈ 57% dòng true, truy vấn đọc đi qua khoá chính `item_id`).
- Upsert: Hub TỰ TÍNH `has_video = harvest_has_video($raw)` trên raw đã qua `HarvestRawGuard`; không có trường nào của client nói về cờ này
  (app cũ / ext / app mới ra cùng kết quả). Bản ghi đè theo hash khác thì cờ đi theo raw mới.
- API đọc (chỉ THÊM): `HarvestedSourceRow.HasVideo`, `HarvestedItemData.HasVideo` (tham số cuối, mặc định `false` → mã dựng tay cũ vẫn biên dịch);
  JSON `hasVideo`. `GET /api/harvested-products/rows` thêm tham số tuỳ chọn `hasVideo=true|false` (lọc TRONG truy vấn nên con trỏ + `limit`
  vẫn đúng). `by-items` không thêm bộ lọc: client đã chọn id cụ thể và có `hasVideo` trong từng mục để tự lọc; lọc phía Hub sẽ làm "id vắng
  mặt" mơ hồ (chưa cào hay không có video).
- Chưa làm (cố ý): `HubClient` chưa truyền `hasVideo` vào trang rows, app đăng SP chưa dùng cờ — thuộc phiên app đăng SP.

**Tiêu chí nghiệm thu GĐ7.3:**
- [x] Parser C# và JS ra cùng kết quả trên 11 ca video mới (chung `expected.json`); hex cũ → `videoUrls = []`.
- [x] Migration 8 (Postgres thật): backfill đúng 4 dạng (có format, chỉ `video_id` đường dẫn, hex cũ, không video) + biên (khối rỗng, link tay
      không bị đè, URL đầy đủ, `.mp4` không có `/`, `video_urls` null); idempotent; không đổi `updated_at`.
- [x] Upsert tự tính `has_video`, kể cả raw bị `HarvestRawGuard` cắt và raw đổi giữa các lần cào; rows / by-items trả `HasVideo`; lọc `hasVideo`
      có phân trang.
- [ ] Deploy Hub (migration 8 chạy trên DB thật) + đối chiếu: số `has_video = true` = 730, 3 SP lệch có `video_urls` 1 link, SP hex cũ
      `has_video = true` và `video_urls = []`. CHƯA deploy.

### GĐ8 — lưu ảnh & video về ổ máy cào (thay GĐ9 đẩy Hub) — 2026-11-25

**Vì sao:** user chốt 2026-11-24, qua phiên Harvest: *"Chuyển hết về máy cào dữ liệu"*. Ổ VPS chỉ còn khoảng 29 GB trong khi kho ảnh gốc GĐ9
trên Hub đã 2,9 GB cho ~1.271 SP (25 nghìn SP ≈ 57 GB). Từ GĐ8: **ảnh gốc và video nằm trên ổ máy cào; Hub chỉ giữ JSON**. Máy cào cũng là
máy chạy app Upload (cập nhật SP) nên đọc thẳng các thư mục này.

**Thay đổi so với GĐ9 (code đã bỏ):** extension không còn hàng đợi / đẩy `/api/source-images`; app không còn driver "start + poll status", không
còn mốc "Hub hết chỗ". Endpoint `/api/source-images` trên Hub và dữ liệu Hub **không đụng** (việc dọn thuộc phiên app đăng SP). Hợp đồng bên
dưới đã thống nhất với phiên đó.

#### Hợp đồng file (chung với app Upload)

1. **Cấu hình chung** `%AppData%\ShopeeBackend\Workspace\shared\local-media.json` (= `SuitePaths.ModuleDir("shared")`):
   `{ "imagesDir": "D:\\shopee-images", "videosDir": "D:\\shopee-videos" }`. Thiếu file / thiếu khoá / không phải đường dẫn tuyệt đối → mặc định
   như trên (theo từng khoá). Ghi nguyên tử (tmp → rename), UTF-8 **không BOM**, giữ nguyên khoá lạ của phiên khác. Đọc LẠI mỗi lượt (đổi
   thư mục không cần khởi động lại).
2. **Ảnh** `<imagesDir>\<itemId>\` (`itemId` = id SP gốc trên Shopee):
   - ảnh SP `p01..p12.<ext>` đúng thứ tự trên Shopee (`index` = vị trí trong `product_images.images` sau khi bỏ phần tử rỗng; tối đa 12);
   - ảnh lựa chọn phân loại nhóm 1 `v1-01..<ext>` — `index` = **vị trí lựa chọn** trong `tier_variations[0].options` (lựa chọn không có ảnh thì
     không có file, không có dòng `skipped`); SP không biến thể thì không có `v1-*`;
   - đuôi theo **byte thật** của ảnh: `.jpg` / `.png` / `.webp` (không theo link, không theo `Content-Type`);
   - mã ảnh trùng giữa ảnh SP và ảnh phân loại: tải MỘT lần, ghi hai file (cùng `shopeeHash`);
   - `manifest.json` ghi **CUỐI CÙNG**, nguyên tử (ghi `manifest.json.<guid>.tmp` rồi rename). **Không có manifest = chưa tải xong, app Upload không tin
     file nào trong thư mục.**
   ```json
   { "version": 1, "itemId": 24395796182, "savedAt": "2026-11-25T03:00:00.0000000Z",
     "images":  [ { "kind": "product"|"variation", "index": 1, "file": "p01.jpg", "shopeeHash": "vn-11134207-…",
                    "md5": "<hex thường>", "bytes": 123456, "contentType": "image/jpeg", "width": 800, "height": 800 } ],
     "skipped": [ { "kind": "product", "index": 3, "shopeeHash": "vn-11134207-…", "reason": "CDN trả HTTP 404" } ] }
   ```
   `itemId` là **số** JSON. `images` xếp ảnh SP trước (theo `index`) rồi ảnh phân loại; `skipped` cùng thứ tự. Ảnh không đọc được kích thước thì
   `width`/`height` = 0.
3. **Video** `<videosDir>\<itemId>.mp4` + `<videosDir>\<itemId>.json` (json ghi **CUỐI CÙNG**, nguyên tử):
   ```json
   { "version": 1, "itemId": 24395796182, "savedAt": "…Z", "sourceUrl": "https://mms.vod.susercontent.com/…default.mp4",
     "shopeeVideoId": "vn-11110105-6v8h4-…", "durationSec": 35, "bytes": 2285382, "md5": "<hex>", "contentType": "video/mp4",
     "withinShopeeLimits": true, "reason": "…chỉ có khi false" }
   ```
   - Tải **mọi** SP có video, kể cả ngoài giới hạn: chỉ ghi cờ `withinShopeeLimits` (= MP4 thật · 10–60 giây · ≤ 30 MB, 1 MB = 1024²) kèm `reason`
     (gộp mọi điều kiện hỏng), **không cắt**. `durationSec` lấy từ JSON `product_images.video.duration` (không có → bỏ trường, cờ `false`,
     "không rõ thời lượng").
   - Có `<itemId>.json` hợp lệ **và** `.mp4` đúng `bytes` = đủ cặp. Video lỗi vĩnh viễn (mọi link 404 / quá 300 MB / host lạ) thì **không** ghi gì: app
     Upload coi như SP chưa có video.
   - `sourceUrl` = link đầu tiên của `video_urls` tải được (thứ tự: `default_format.url` → `formats[].url` → dựng từ `video_id`). `shopeeVideoId` =
     `vid`, không có thì `video_id`.

#### Quyết định thiết kế (kèm lý do)

- **Ai làm gì:** extension chỉ "gọi CDN trong trình duyệt"; ghi ổ là việc của app C# (`HarvestMediaService`, `Shopee.Core/Harvest/`). Việc cần danh sách
  ảnh / link video lấy từ **JSON sạch của chính SP vừa lưu** (`HarvestStepResult.Json`, có ở cả luồng bấm nút lẫn luồng cũ) — không cần hỏi Hub.
- **Ảnh đi qua extension, từng ảnh một, base64 trong kết quả RPC `fetchSourceImage`.** Lý do: (1) GĐ9 đã chốt "cùng proxy / IP lúc cào", ảnh Shopee
  tải từ chính trình duyệt đang cào trông như người xem trang; (2) ảnh gốc ≲ 1 MB (đo 3 ảnh thật: 128 KB), trần 5 MB ⇒ một tin nhắn CDP ≲ 7 MB. `CdpClient.SendAsync` ghép
  mọi frame của một tin nhắn (bộ đệm 512 KB, lặp tới `EndOfMessage`) nên không bị giới hạn kích thước; trần tin nhắn phía Chromium (theo trí nhớ về mã nguồn: ~256 MB chiều
  browser → client) **chưa kiểm trên máy này**; test đọc lại đúng từng byte một ảnh 5 MB trong kết quả RPC; (3) **không gom nhiều ảnh** vào một tin nhắn và
  **không** đưa video qua đường này. CDN ảnh (`cf.shopee.vn`, `down-vn.img.susercontent.com`) công khai, không cần cookie.
- **Video do app tải THẲNG bằng `HttpClient`, không qua extension / CDP.** Lý do: video vài – vài chục MB, base64 qua CDP gấp 1,33 lần + giữ cả file trong RAM
  của SW + dễ vỡ ở hạn chờ 15–35 s của RPC; `HttpClient` ghi thẳng ra `.part` (80 KB mỗi lượt đọc) rồi đổi tên.
  - **Cookie / Referer: không cần.** Thử `Range: bytes=0-1023` (request nhỏ, không cookie, không Referer, User-Agent curl) trên link thật
    `mms.vod.susercontent.com/…default.mp4` và `down-zl-vn.vod.susercontent.com/….mp4` → cả hai **HTTP 206 `video/mp4`**, có `Content-Length` /
    `Content-Range` / `Accept-Ranges: bytes`; ảnh `cf.shopee.vn/file/<id>` và `down-vn.img.susercontent.com/file/<id>` cũng 206 `image/jpeg`
    (cùng ETag). App vẫn gửi `User-Agent` kiểu Chrome + `Referer: https://shopee.vn/` cho giống trình duyệt.
  - **Không qua proxy tài khoản.** (a) CDN công khai, không gắn phiên tài khoản nên IP khác IP proxy không làm lộ / hỏng tài khoản nào;
    (b) KiotProxy tính theo băng thông — 700+ video × vài – vài chục MB sẽ đốt băng thông trả tiền; (c) địa chỉ proxy hiện hành nằm trong
    `BraveInstanceSession` (lúc mở profile), không có ở vòng Harvest — kéo ra là đụng thêm phần xoay proxy / watchdog. `UseProxy = false`: cũng không
    theo proxy hệ thống. Mỗi lúc chỉ MỘT video, nên tốc độ gọi CDN thấp. **Chưa thử tải hàng loạt thật** — nếu CDN chặn / giới hạn IP máy cào, mã 401 / 403
    / 429 / 5xx được coi là lỗi TẠM (nghỉ lùi, thử lại ≤ 5 lượt) chứ không bỏ video; muốn đi qua proxy thì thêm sau.
  - **Giới hạn thử:** mỗi link tối đa 3 lần liền (nghỉ 2 s, 8 s); 404 / 410 thì sang link kế của SP; hết link lỗi tạm → hoãn 2·k phút (k = số lần hỏng, tối đa 30
    phút). Một lần hỏng chỉ **tính vào giới hạn bỏ video (5 lần, rồi tính vào "lỗi")** khi CDN video vừa tải được / trả 404 cho video khác trong 30 phút gần nhất; CDN chặn
    hay mất mạng cả loạt thì không video nào mất lần thử (giữ nguyên hàng đợi, thử lại chậm). Việc chưa hỏng lần nào đi trước (video lỗi dai không chặn đầu hàng).
    Trần 300 MB mỗi video và 10 phút mỗi lần tải. Xoá file tạm khi lỗi / Dừng. `Dừng` không tính là lỗi.
- **Hàng đợi bền** `harvest\media-queue.json` (cạnh `harvest-outbox.db`): mỗi SP lưu xong là một việc (ảnh + video độc lập, cờ xong riêng); khởi động lại app
  làm tiếp. SP đã có manifest / cặp video **hợp lệ và khớp** JSON hiện tại thì không vào hàng (kiểm: manifest đúng `version` / `itemId`, mọi file còn
  đúng `bytes`, khớp từng `kind`/`index`/`shopeeHash`). JSON đổi ảnh (cào lại sau `MaxAgeDays`) → xoá `manifest.json` TRƯỚC, dọn `pNN` / `v1-NN` của
  lần cũ (không đụng file lạ người dùng bỏ vào) rồi tải lại.
- **Ảnh tải trong khoảng nghỉ giữa 2 SP** (như GĐ9, `HarvestImageBudget`: chừa 15 s, trần 100 s, < 10 s thì bỏ): chạy song song với phần nghỉ, hạn chót **cứng**
  (`budget + 5 s`, kể cả khi RPC bỏ qua token). Mọi lỗi media chỉ vào log / bộ đếm, không bao giờ làm hỏng dòng đang cào.
- **Lỗi từng ảnh → `skipped`:** CDN 404 / 410, ảnh > 5 MB, mã sai luật → bỏ ngay. Lỗi TẠM (401 / 403 / 407 / 408 / 429 / 5xx, mất mạng, quá 20 s, 200 mà
  không phải ảnh, file cắt dở, extension không trả lời) → giữ, thử ở lượt sau. Lần hỏng chỉ **tính vào ô** khi cùng lượt CDN đã trả lời bình thường cho ảnh khác (ảnh về
  hoặc 404 / quá lớn): CDN chặn / mất mạng / extension chết cả lượt thì không ô nào mất lần thử, dù qua nhiều lượt. Đủ **4 lần tính** → bỏ ô kèm lý do "(đã thử 4 lần)"
  (manifest ghi ở lần nhặt việc kế). Cầu dao: 5 lỗi tạm liên tiếp thì dừng lượt (không đốt cả hàng đợi khi CDN đang chặn). Hết ô pending mới ghi manifest.
- **Ổ gần đầy:** ổ chứa `imagesDir` / `videosDir` còn dưới **5 GB** (`LocalMediaDisk.MinFreeBytes`) → ngừng tải ảnh + video (không tính là lần thử hỏng), cảnh báo ở log
  **một lần** mỗi lần đổi trạng thái + dòng đỏ ở màn Lấy dữ liệu / Cài đặt; **vẫn cào JSON và vẫn xếp việc**. Có chỗ lại (dọn ổ / đổi thư mục) thì tự tải tiếp. Đường mạng
  UNC không đo được → không chặn.
- **Dừng:** nút Dừng huỷ worker video; việc dở nằm nguyên trong hàng, bấm Chạy lại thì tải tiếp. Bấm tay (extension không có app): không lưu ảnh / video.

#### Giao diện

- Cài đặt Harvest → nhóm **"Lưu ảnh & video trên máy"** (sau "Kết nối Hub"): hai ô thư mục + `Chọn…` (lưu ngay) + `Mở` + `Lưu`, dung lượng ổ còn trống từng thư mục,
  dòng đỏ khi dưới ngưỡng, đường dẫn file cấu hình.
- Màn Lấy dữ liệu: `Ảnh trên máy: đã lưu N SP (M ảnh) · chờ P SP · bỏ K ảnh · video: đã lưu V (X ngoài giới hạn Shopee) · chờ Q · lỗi E` + dòng đỏ ổ đầy + lỗi gần nhất
  (thay dòng "Ảnh gốc: đã đẩy…" của GĐ9). Bảng tổng kết cuối khối (overlay trên trang) có thêm đúng dòng đó dưới dòng Hub; dòng "đã lưu link video" của từng SP đổi thành "🎬 Có video".

#### Điểm đã báo / cần phiên app đăng SP xác nhận

- `itemId` trong `manifest.json` / `<itemId>.json` là **số** (không phải chuỗi).
- `skipped[].reason`, `reason` của video là chữ tiếng Việt cho người đọc, không phải mã máy đọc.
- Thư mục ảnh vẫn có thể chứa file lạ của người dùng; manifest chỉ liệt kê file do Harvest ghi.
- SP cào TRƯỚC GĐ8 (1.271 SP đã có trên Hub, đã có ảnh trên Hub) **chưa có ảnh / video trên ổ** và sẽ không tự có: lượt Harvest bỏ qua SP đã có dữ liệu còn hạn trên Hub nên không
  xếp việc cho chúng. Cần một việc "bù" riêng (xem mục báo cáo thực thi GĐ8).

**Tiêu chí nghiệm thu GĐ8:**
- [x] Đúng tên file / thứ tự / đuôi; manifest ghi cuối + nguyên tử; bỏ qua khi đã có; `skipped`; video `.json` + `withinShopeeLimits`; đọc / ghi `local-media.json`; ổ đầy thì
      ngừng tải mà vẫn cào (test C# + test JS, kèm thử phá — xem Báo cáo thực thi).
- [x] Extension không còn gọi Hub khi tải ảnh; lệnh `fetchSourceImage` có trong bảng handler và `BuildServiceWorkerMethodExpression`.
- [ ] Chạy thật trên Brave: tải ảnh qua `fetchSourceImage` (một tin nhắn CDP ~ vài MB), video tải thẳng, thư mục / manifest / json đúng hợp đồng, app Upload đọc được. **CHƯA chạy thật**
      (phiên làm việc không mở app / Brave).
- [ ] Thử tải hàng loạt video từ IP máy cào (CDN có giới hạn không?).

## 4. Tiêu chí nghiệm thu

- [ ] `dotnet build workspace/ShopeeWorkspace.sln -c Release` và `dotnet build suite/server/ShopeeHub.sln` xanh; toàn bộ
      test cũ + mới xanh.
- [ ] App Scrape (`ShopeeScrape.exe`) và Update không đổi hành vi: diff ở các file dùng chung chỉ thêm nhánh `Harvest`,
      mặc định đi nhánh cũ (phản biện soi riêng điểm này).
- [ ] Chạy `ShopeeHarvest.exe` với 1 shop × 5 link thật: 5 bản ghi có trên Hub (`raw` đầy đủ, `image_urls` ≥1,
      biến thể đủ `model_count`), `harvested_product_sources` có 5 dòng đúng `row_no`.
- [ ] Tắt mạng tới Hub giữa chừng: dòng vẫn được cào, dồn trong outbox; bật lại thì đẩy hết, không trùng, không mất.
- [ ] Không cần Product Copy, không cần cookie BigSeller vẫn chạy được.
- [ ] Gặp captcha/verify/lỗi proxy: xử lý y như app Scrape (giữ cửa sổ chờ, cách ly tài khoản, dừng job khi key chết).
- [ ] Chạy Harvest không làm thay đổi `scrape-progress.json` hay ledger `scrape` trên Hub.

## 5. Rủi ro & lưu ý

- **Rủi ro lớn nhất:** Shopee đổi cách tải PDP (endpoint/mã hoá) → GĐ2 có chốt chặn chạy thật trước khi làm tiếp.
- Thiếu cho bước đăng SP (ghi nhận cho giai đoạn up, **không** xử lý ở đây): **tồn kho, cân nặng, kích thước gói**
  (Shopee bắt buộc) → cần giá trị mặc định hoặc cấu hình theo danh mục; **SKU** phải tự sinh; **thuộc tính tự gõ**
  (`val_id = 0`) phải đối chiếu lại với danh sách thuộc tính chuẩn của danh mục hoặc bỏ; `brand_id = 0` → "No brand".
- `harvested_product_sources` khoá theo (account, sheet, row_no) nhưng KHÔNG đi theo khi `product_rows` bị import
  `replace` hoặc xoá dòng (phản biện GĐ1, nghi ngờ có cơ chế chắc) → bước up phải đối chiếu `url` của dòng nguồn với
  link hiện tại của dòng trước khi dùng; `stats.rows` có thể đếm cả dòng cũ.
- Giá trong JSON là giá đang khuyến mãi; giữ cả `price` và `price_before_discount` từng model trong `raw` để bước up chọn.
- URL ảnh/video CDN có thể hết hạn (video hay hơn ảnh) — đã chấp nhận theo lựa chọn "chỉ lưu URL".
- `raw jsonb` mỗi SP ~60–80 KB (đo thực tế 3 SP) → 100.000 SP ≈ 7 GB trước nén TOAST; có `raw_hash` để không ghi lại khi không đổi.
- Sửa Hub phải deploy lên VPS (bước sudo cần mật khẩu — hỏi user lúc deploy). Trước khi deploy: kiểm
  `SELECT * FROM schema_version` trên Postgres VPS chưa có bản 4 (bản nháp cũ chưa có cột `harvested_at` → mọi lô 500),
  và giới hạn body của proxy trước Hub đủ cho lô ~4–9 MB.
- Để ngỏ: có bỏ qua link mà Hub đã có dữ liệu mới (vd < 7 ngày) không? Mặc định plan: **luôn cào lại và upsert**.

---

## Báo cáo thực thi

### GĐ1 — Hub (2026-11-15): XONG, chưa commit, chưa deploy

- Migration 4 (`ProductDb.cs`): `harvested_products` (thêm `harvested_at`), `harvested_product_sources` (+ `url`,
  `harvested_at`, UNIQUE account/sheet/row, index item_id).
- `ProductDb.Harvest.cs`: validate + upsert từng mục 1 tx + stats. Endpoint trong `ProductApiEndpoints.cs`; route + DTO
  ở `suite/suite/Shopee.Core/Coordination/{HubRoutes,HarvestedProductDtos}.cs` (GĐ4 phải chép sang
  `workspace/src/Shopee.Core`).
- Hợp đồng cuối: request `{machineId, clientNow, items[…harvestedAt…]}`; response `results[{index,itemId,ok,applied,reason}]`;
  lỗi mục chỉ lớp SQLSTATE 22/23/54, còn lại 500; mốc cào quy về giờ Hub và kẹp ≤ giờ Hub; bản cũ / trùng hash không ghi.
- 4 vòng phản biện (lỗi chính đã sửa: xoá nhầm theo itemId, lô độc kẹt vĩnh viễn, JSON lỗi Shopee ghi đè bản tốt, bản
  cũ ghi đè bản mới, lệch đồng hồ máy). Test Hub 307/307 (35 test Harvest chạy Postgres thật).
- Bổ sung sau GĐ2: Hub nhận `"error":0` là hợp lệ (308/308).

### GĐ2 — Extension `workspace/extensions/shopee-harvest` (2026-11-15): XONG

- File: `manifest.json` (2 content script: `pdp-hook.js` MAIN + `pdp-store.js` ISOLATED, document_start), `pdp-core.js`
  (thuần: itemId neo `(?:^|[/\-])i\.(\d+)\.(\d+)(?=$|[?#&/])`, `checkPdpBody`, `redactPrivate` đóng an toàn),
  `background.js` (`__launcherExecuteHarvestStep`, probe `hasHarvestStep`), `popup.*` (chẩn đoán + Xuất JSON luôn cắt
  riêng tư), `shared/*` (giống hệt scrape), `tests/*.test.mjs` (106 test Node: `node --test
  "extensions/shopee-harvest/tests/*.test.mjs"` từ `workspace/`).
- Kết quả bước trả C#: `ok, scrapeOk, harvestOk, captcha, proxyError, trafficError, blocked, notProduct, aborted,
  superseded, message, tabId, pageUrl, itemId, shopId, json (đã cắt account + delivery_address), source
  ("hook"|"hook-reload"), pdpError, capturedUrl, capturedAt`. Payload tuỳ chọn `blockErrorCodes`. Bước KHÔNG tự ghi
  `lastCompletedRow`; trần tổng 540 s; dự phòng = reload 1 lần; mã chặn mặc định `[90309999]`.
- Chạy thật trên Brave (user): click và **dán URL mở thẳng** đều bắt được; trang Shopee chạy bình thường. 7 fixture thật
  ở `workspace/tests/Shopee.Core.Tests/Fixtures/pdp/` (đã cắt riêng tư).
- 5 vòng nghiệm thu + 4 vòng phản biện. Rủi ro chấp nhận (ghi đầu `pdp-hook.js`): dò `toString` từ realm khác,
  phép thử vòng `__proto__`, khung stack `chrome-extension://`.

### GĐ3 — Engine chế độ Harvest (2026-11-16): XONG (chưa chạy thật — cần exe GĐ5)

- `RunnerMode { Scrape, Harvest }` (`Shopee.Module.MultiBrave/RunnerMode.cs`), mode toàn process
  `MultiBraveRuntime.SetMode`; `RunnerModeProfile` (thư mục/tên extension, cờ probe) — bản Scrape giữ nguyên từng chữ.
- Vòng Harvest: `Engine/HarvestRunnerLoop.cs` (gọi bước, nghỉ giữa link) + `Engine/HarvestRowProcessor.cs` (bảng kết
  quả → hành động, `IHarvestRowHost`, `HarvestRowBook`); RPC `Engine/RunnerExtensionRpc.Harvest.cs` (timeout 600 s,
  chỉ gửi lại khi chắc chưa tới extension, không đường popup 6 s).
- `Shopee.Core/Harvest/`: `IHarvestSink` (`EnsureReadyAsync`, `SaveAsync`) + `HarvestedItem` (có `Url` đã làm sạch và
  `SourceLink` gốc, `HarvestedAt` từ `capturedAt`), `HarvestStepResult`, `HarvestStepPolicy` + `HarvestPdpBreaker`
  (chỉ đếm cùng mã; nhớ mã "SP chết" chỉ khi tái diễn ngay sau đổi IP), `HarvestLinks.CleanProductUrl` (neo `-i.`).
- Sink lỗi → tiền tố "Lưu dữ liệu lỗi: " → `StopJob` (nhả tài khoản, không kẹt, không bỏ dòng); sink chưa sẵn sàng →
  dừng trước khi mở Brave. Tiến độ riêng `harvest-progress.json` / `harvest-targets.json`, `CoordOp.Harvest`; lease
  harvest gửi `BigsellerId=""`. Harvest bỏ Product Copy (không kiểm, không nạp), bypass bigseller, token BigSeller,
  NeedLogin, video, `HasCookie`.
- Test workspace 290 + 821, build Release 0 warning. 2 vòng nghiệm thu + 2 vòng phản biện + lượt dọn.

### GĐ4 — Outbox client + đẩy Hub (2026-11-16): XONG (chưa chạy thật — cần exe GĐ5 + Hub deploy)

- `workspace/src/Shopee.Core/Harvest/`: `HarvestPayloadCleaner` (bỏ `\0`/surrogate lẻ, cắt riêng tư lớp 2, bỏ khối
  phụ thuộc người xem; số giữ nguyên văn; MaxDepth 64; `raw_hash` = SHA-256 chuỗi sạch), `ShopeePdpParser` (đúng trên
  7 fixture), `HarvestItemRejectedException` (JSON không xử lý được → engine coi là lỗi dòng), `HarvestOutbox :
  IHarvestSink` (SQLite WAL, UNIQUE account/sheet/row, upsert theo `harvested_at`, cột `version` chống xoá oan, BUSY
  thử lại ≤10 s, `EnsureReadyAsync` ghi thử + đĩa ≥500 MB, `user_version=1`, đường dẫn
  `<SuitePaths.Root>\harvest\harvest-outbox.db`), `HarvestOutboxWorker` (lùi dần chung ±20% nhiễu, mục nghi vấn gửi
  xen kẽ, 5 lần 500 có bằng chứng → failed, mồ côi lùi theo Attempts, 413 chia/nới, Requeue, Flush, thống kê bền
  `counters`).
- `HubClient.PostHarvestedBatchAsync`; DTO + route chép sang workspace (`HarvestedProductDtos.cs`, sửa thì sửa cả 2).
- Hub: `SourceUrl` → `harvested_product_sources.url`; `WithPgHarvest` → 503 `pg-unavailable` cho lỗi phía
  Hub/Postgres (mất kết nối, lớp 53/57/08/40).
- GĐ5 khởi tạo: `var box = new HarvestOutbox(HarvestOutbox.DefaultDbPath(), log)`; `var w = new
  HarvestOutboxWorker(box, () => CoordinationRuntime.Client, log: …)`; `w.Start()`; `w.Nudge()` sau mỗi lần lưu;
  `w.GetStatsAsync()` → `(Pending, Failed, PushedTotal, AppliedTotal)`, event `w.Changed`; `w.RequeueFailedAsync()`;
  đóng app `await w.StopAsync(); await w.FlushAsync(timeout)`.
- Test: workspace 292 + 905, Hub 310 (Postgres thật). 3 vòng nghiệm thu + 3 vòng phản biện (vòng 2 bắt lỗi NẶNG kẹt
  hàng đợi vĩnh viễn → thay thiết kế ghim/chia đôi bằng nghi vấn xen kẽ).

### GĐ5 — Exe `ShopeeHarvest.exe` + tiến độ theo itemId (2026-11-17): XONG (chưa chạy thật, chưa deploy Hub)

- Exe riêng `workspace/src/Shopee.Harvest` (icon xanh ngọc + trụ DB), mutex một bản, hồ sơ Brave `harvest-profiles`,
  UI ẩn các lệnh không dùng (Scrape Multi, Đẩy video, workbook local), Harvest chỉ đọc workbook chung; 3 số Hub
  (đã nhận / chờ đẩy / lỗi) + "Đẩy lại mục lỗi"; overlay từng dòng ("✓ Đã xong dòng N: … · 🎬 Có video (đã lưu
  link)") và bảng tổng kết khối giữ 5 s. Video chỉ lưu link.
- Tiến độ: vòng 1–10 thử đoán workbook đổi theo vị trí dòng → lộ lỗi bỏ sót / xoá oan mỗi vòng → bỏ hẳn, đổi sang
  **tập khoá SP đã lưu** (`done`, cùng giao dịch với outbox) + dựng lại mỗi lượt Chạy/Tiếp tục (xem GĐ5.5).
  `ScrapeProgressStore.cs` chỉ thêm `ReplaceProgress`.
- Outbox lên v3: `pending` khoá (account, sheet, item_id); bảng `done`, `failed(hits, last_run_id)`, `meta`.
  Hub migration 5: `harvested_product_sources` UNIQUE (account, sheet, item_id). Bản app cũ không mở được DB v3.
- Lỗi vĩnh viễn (notProduct, pdpError đã xác nhận, JSON bị từ chối) chỉ bỏ qua khi thấy ở ≥ 2 lượt; trang đăng nhập →
  `loginRequired` (dừng khối, tài khoản nghỉ, không ghi lỗi); chuỗi 3 notProduct → kiểm phiên bằng link mẫu (kiểm
  lại mỗi 10 dòng; không có mẫu thì không dừng khối); khối duyệt hết thì báo xong cả khối; khoá `.lock` của Update →
  chờ huỷ được, không phạt tài khoản; resolve chặt không rơi sang file gộp khi file nguồn bị khoá.
- Ý "báo fatal lên Hub" trong plan không áp dụng: workspace không có AssignmentWorker.
- Test: Workspace 386, Core 970, Hub 312 (Postgres thật), JS 110; build Release 0 warning cả hai solution.
  16 vòng nghiệm thu / phản biện. Chưa chạy end-to-end trên Brave thật; Hub chưa deploy migration 4–5.

### GĐ6 — Harvest theo file Excel, bỏ BigSeller, bỏ qua SP đã có trên Hub (2026-11-18): XONG (chưa chạy thật, chưa deploy Hub)

- Harvest tự chọn file Excel, chạy các sheet được tick lần lượt, chung một `RunId`. Không còn tài khoản BigSeller /
  shop / tab "Cấu hình BigSeller"; shell Harvest còn 3 tab (Lấy dữ liệu, Tài khoản & Proxy, Cài đặt). Màn riêng
  `Modules/Harvest/*`; các file Workspace dùng chung trả về đúng bản trước GĐ3 (`5b1f96f`).
- File tối thiểu: một cột link SP Shopee bất kỳ (tự chọn cột có nhiều link SP nhất), dòng 1 có thể là tiêu đề, không
  cần tên SP; ô chữ không phải link bị bỏ và đếm riêng, cảnh báo ở cột "Ghi chú" khi cột link có ít link.
- Hub: `account_id = "harvest"`, `sheet` = tên sheet. Endpoint mới `POST /api/harvested-products/known` (≤ 500 id,
  `maxAgeDays` 1..3650, lọc theo `harvested_at`, không trả raw). SP Hub đã có trong N ngày (mặc định 30) thì không mở
  trang; Hub lỗi thì chỉ dựa vào `done` cục bộ.
- Outbox v4: `done` (có `item_id`) / `failed` toàn cục theo khoá SP, migration v3→v4 (hits lấy max). SP bị Hub từ chối
  (pending failed) không tính là đã có.
- Test: Core 1235 (gồm test của phiên đăng SP), Workspace 369, Hub 362 (Postgres thật), JS 110. 1 vòng nghiệm thu ĐẠT,
  1 vòng phản biện (không chặn; đã sửa nhận cột link, `shope.ee`, chữ không phải link, SP Hub từ chối, kẹp ô số, test
  vòng sheet).

### GĐ7 — Ext bấm nút kiểu BigSeller, ext tự đẩy Hub (2026-11-18): XONG (chưa chạy thật trên Brave, chưa deploy Hub)

- Extension `shopee-harvest` 1.1.0: hộp nổi góc dưới trang SP (Shadow DOM đóng), nút "Lấy dữ liệu" → làm sạch JSON
  bằng `pdp-clean.js` (giống hệt bản C#, file kỳ vọng chung `Fixtures/pdp-clean/expected.json`) → gửi thẳng Hub bằng
  token chung nhập ở trang Cài đặt. Bấm tay không gắn nguồn. Hàng đợi riêng trong ext (lùi dần theo từng profile,
  413 gửi lẻ, 4xx vào danh sách lỗi có "Gửi lại"). Quyền host chỉ Shopee / Hub / localhost. README tiếng Việt.
- Chế độ tự động: app truyền ngữ cảnh + cấu hình Hub qua RPC, bấm nút bằng chuột CDP; hộp kiểm nút bị che, app từ
  chối bấm khi zoom ≠ 100%; 3 dòng liên tiếp bấm trượt thì dừng job. `saved` → ghi `done` (cùng giao dịch, đếm
  `ext_saved`); `queued` (Hub sập) → lỗi tạm. Dừng giữa lúc chờ hộp không còn đẩy Hub.
- Hub: `HarvestRawGuard` tự cắt khối riêng tư client gửi sót và tính lại hash; batch nhận mục không nguồn.
- Test: JS 235, Core 1434 (+1 skip của phiên đăng SP), Workspace 399, Hub 382 (Postgres thật). 1 vòng nghiệm thu ĐẠT,
  1 vòng phản biện (không chặn; đã sửa Dừng lúc chờ hộp, chặn đầu hàng đợi, bấm trượt/zoom, số Hub, 4xx bấm tay).

### GĐ8 — lưu ảnh & video về ổ máy cào (2026-11-25): XONG phần code + test (chưa chạy thật trên Brave, chưa nghiệm thu bởi nghiem-thu / phan-bien)

- Thay GĐ9 đẩy `/api/source-images`: extension `shopee-harvest` 1.3.0 chỉ còn lệnh `fetchSourceImage` (tải MỘT ảnh `cf.shopee.vn` trong trình duyệt, trả base64); app C# ghi ổ
  (`HarvestMediaService` + `HarvestImageSaver` + `HarvestVideoSaver` + `LocalMediaSettings*` trong `Shopee.Core/Harvest/`). Xoá `HarvestSourceImages.cs`, hàng đợi / Hub trong
  `source-images.js`, hai lệnh `startSourceImages` / `sourceImagesStatus`, dòng "Ảnh gốc" ở popup. Hub / `HubClient` / `/api/source-images` không đụng.
- UI: nhóm "Lưu ảnh & video trên máy" (Cài đặt Harvest), dòng ảnh / video ở màn Lấy dữ liệu + bảng tổng kết cuối khối; vòng dòng gọi `EnqueueMedia` sau mỗi SP lưu xong.
- Test: Core 1886 (+2 skip) · Workspace 466 · JS 274, đều xanh; build 0 lỗi 0 cảnh báo (Core, MultiBrave, Workspace, Scrape, Update, hai project test: Release; Harvest: Debug vì exe đang chạy).
  Mới / viết lại: Core 105 test trong nhóm `LocalMedia*` + `HarvestImageSaver` + `HarvestVideoSaver` + `HarvestMediaService`; Workspace: 11 hàm trong `HarvestLocalMediaTests`, 10 hàm `AnhGoc_*` / `fetchSourceImage`
  trong `HarvestModeEngineTests` (thay các hàm GĐ9 cũ), `ApplyMedia`; JS: 16 test trong `source-images.test.mjs` (viết lại).
- **Thử phá (đột biến → test đỏ):** (1) bỏ chặn "còn ô pending thì chưa ghi manifest" → 6 test Core đỏ; (2) `IsAlreadyComplete` luôn false → 3 đỏ; (3) bỏ kiểm ổ đầy trong saver → 1 đỏ;
  (4) giới hạn video `> 60` thành `>= 60` → 1 đỏ (biên 60 giây); (5) việc ảnh chưa xong bị nhặt lại ngay trong cùng lượt (bỏ `tried`) → 1 đỏ; (6) `local-media.json` nhận đường dẫn tương đối → 1 đỏ;
  (7) HTTP 403 của video coi là "hết video" thay vì lỗi tạm → 1 đỏ; (8) `classifyCdn` coi 403 là lỗi riêng ảnh (JS) → 2 đỏ; (9) bỏ `catch` của lượt ảnh trong vòng dòng → `AnhGoc_Nem_KhongHongDong` đỏ.
- Còn thiếu: chạy thật; "bù" ảnh / video cho SP đã cào trước GĐ8 (xem mục điểm cần xác nhận).

#### GĐ8.1 — sửa sau phản biện (2026-11-25)

Phản biện GĐ8 + migration 8 tìm ra 8 lỗi; đã sửa cả 8 (mỗi lỗi có test đỏ khi bỏ phần sửa). Không đụng ca hẹp "cửa sổ B nhặt lại việc A vừa nhả" (`HarvestMediaService`) và lỗi
"client cũ ghi đè `video_urls`" (`ProductDb.Harvest.cs`) — chuyển vào sổ.

1. **Manifest liệt kê ảnh không có trong thư mục** (`HarvestImageSaver.RunAsync`): `MediaJob.ImagesDir` lưu thư mục ảnh lúc bắt đầu; khác thư mục hiện tại (người dùng đổi `imagesDir`),
   hoặc hàng đợi cũ đã "started" mà thiếu trường này (không biết ô "saved" nằm đâu) → làm lại từ đầu (ô về pending, dọn thư mục mới như lần đầu; ô mã sai luật vẫn bỏ). Trước vòng tải và
   NGAY trước `WriteManifest`, mọi ô "saved" phải còn file đúng số byte, không thì về pending và lượt đó không ghi manifest (`RevertMissingSaved`).
2. **SP cào lại có video mới vẫn giữ video cũ** (`VideoMeta.TryReadComplete(settings, itemId, expectedVideoId)`, dùng ở `HarvestMediaService.Enqueue` + `HarvestVideoSaver.RunAsync`): so
   `ShopeeVideoId` với `plan.VideoId` (không so `sourceUrl`; host `down-*-vn` luân phiên); lệch → tải lại. Ghi đè an toàn: xoá `<itemId>.json` cũ TRƯỚC khi mp4 mới thay vào (không xoá được →
   lỗi tạm, cặp cũ còn nguyên); json mới vẫn ghi cuối. Plan không có `VideoId` → giữ hành vi cũ.
3. **Hàng đợi lỗi đọc là mất cả hàng** (`HarvestMediaService.Load`): lỗi IO tạm thử lại 3 lần × 150 ms; file hỏng / không phải hàng đợi / vẫn không đọc được → đổi tên
   `media-queue.json.bad-<yyyyMMddHHmmss>` (không đè bản .bad cũ) rồi chạy tiếp với hàng trống, ghi log. Mọi đường rơi việc âm thầm nay có `_log`: hàng đầy `MaxJobs`, `Enqueue` bị từ chối vì
   việc cũ đang chạy mà ảnh / video đã đổi, hàng đợi nạp quá `MaxJobs`.
4. **`PurgeOwnFiles`**: xoá `manifest.json` RIÊNG và ĐẦU TIÊN; không xoá được manifest hoặc bất kỳ file `pNN` cũ nào → ném `MediaDirBusyException` (việc chưa "started", nằm lại hàng, lượt sau
   thử lại; không bao giờ ghi manifest mới lên ảnh cũ lẫn lộn). Dịch vụ ghi lỗi riêng SP đó rồi CHẠY TIẾP việc khác trong lượt (không dừng cả lượt vì một thư mục bị khoá).
5. **Đường dẫn không tuyệt đối** (`LocalMediaSettings`): `Path.IsPathFullyQualified` thay `IsPathRooted` — `\shopee-images`, `D:shopee-images`, `/x` dùng mặc định.
6. **Làm tròn thời lượng** (`HarvestMediaPlan`, `VideoMeta`, `ShopeeVideoLimits.Evaluate`): thời lượng giữ `double?`, so giới hạn 10–60 theo số thực (9,5 s và 60,5 s không còn lọt).
   **Ảnh hưởng hợp đồng:** `durationSec` trong `<itemId>.json` có thể là số thập phân (`9.5`); video thời lượng nguyên vẫn ghi `35` như cũ. App đăng SP phải đọc số (không ép int).
7. **SQL trim lệch .NET** (migration 8, `ProductDb.cs`): `btrim` → `regexp_replace` với đúng tập khoảng trắng của `string.Trim()` / `dotNetTrim` (U+0009–000D, U+0020, U+0085, U+00A0, U+1680,
   U+2000–200A, U+2028, U+2029, U+202F, U+205F, U+3000). Sửa thẳng trong khối migration 8 (chưa deploy).
8. **JPEG có dữ liệu đuôi** (`LocalImageInfo.Detect`): hợp lệ nếu đọc được SOF và có EOI (FFD9) sau SOS — dữ liệu thừa SAU EOI không còn bị loại (extension vốn chỉ kiểm byte đầu); JPEG cắt dở vẫn bị loại.

Test mới: Core `HarvestImageSaverTests` (7), `HarvestMediaServiceTests` (+9, 1 sửa), `HarvestVideoSaverTests` (+3, theory +2 ca), `LocalMediaFormatsTests` (+4 hàm gồm 1 theory 4 ca; theory giới hạn +4 ca), `LocalMediaSettingsTests`
(+2 theory); Hub `HarvestedVideoMigrationTests` (+1 ca trong test backfill); JS `source-images.test.mjs` (+1).

#### GĐ8.2 — sửa sau phản biện lần hai (2026-11-25)

Phản biện lần hai + nghiệm thu tìm thêm 4 điểm và 1 test thiếu; đã sửa cả 5 (mỗi điểm có test đỏ khi bỏ phần sửa).

1. **Video mới lỗi vĩnh viễn thì cặp video CŨ còn nguyên** (`HarvestMediaService`, `HarvestVideoSaver`, `VideoPair` trong `LocalMediaFiles.cs`). Cặp cũ "lỗi thời" = có `<itemId>.json` mà (a) JSON hiện tại
   không còn video nào (không link, không mã video) hoặc (b) plan có `VideoId` khác `ShopeeVideoId` của json (json hỏng / thiếu mã cũng tính là khác). Plan không có mã video thì không so được → KHÔNG động tới;
   cùng mã video → KHÔNG động tới (mp4 thiếu là việc tải lại, không phải gỡ). Bỏ video mới (mọi link 404 / quá 300 MB / host lạ → `Gone`, hoặc hết `MaxVideoAttempts` lần thử) thì `GiveUpVideo`
   gỡ cặp cũ: json TRƯỚC, mp4 sau. json không gỡ được (bị khoá) → lỗi tạm: `MediaJob.VideoGaveUp` + nghỉ lùi, việc nằm lại, lần sau chỉ gỡ tiếp, KHÔNG tải lại link hỏng. `Enqueue` xếp việc dọn khi có cặp cũ lỗi
   thời dù plan không có link (ca "chỉ có `video_id` hex cũ", ca "SP gỡ video"); `RunnableVideo` bỏ điều kiện "có link".
   **Quyết định: SP không còn video nào cũng gỡ cặp cũ** — dữ liệu Hub / JSON mới nhất nói SP không có video, để json cũ lại thì app đăng SP đăng video đã gỡ khỏi SP. Kết quả mới `VideoResult.NoVideo`
   (không phải lỗi: không tính video hỏng, không gọi mạng). Đổi hành vi test cũ: plan không video nào trước đây `Gone`, nay `NoVideo`; plan chỉ có mã video không link vẫn `Gone`.
2. **Hàng đợi bị khoá lâu lúc mở app thì bị ghi đè bằng hàng trống** (`HarvestMediaService.Load` / `Save`): không đọc được VÀ không đổi tên được → `_loadPending`; `Enqueue` / `Save` / `EnsureVideoWorker`
   thử nạp lại (một lần đọc, không ngủ chờ), gộp với hàng trong RAM (cùng itemId: bản RAM thắng), chưa đọc được thì `Save` KHÔNG ghi file. Log một lần khi vào trạng thái, một lần khi đọc lại được.
3. **`local-media.json` đọc lỗi thì lặng lẽ dùng mặc định** (`LocalMediaSettingsStore.Load(Action<string>? log)`): không có file → mặc định (kể cả file bị xoá giữa chừng); có file mà đọc / parse lỗi → thử lại
   2 lần × 60 ms, rồi dùng cấu hình đọc được gần nhất trong tiến trình (chưa từng đọc được → mặc định); log một lần mỗi lần chuyển trạng thái (dịch vụ truyền `_log`).
4. **Thư mục ảnh khoá vĩnh viễn kẹt mãi, log lặp** (`HarvestMediaService.RunImagesAsync`): `MediaJob.ImageBusyCount` (bền) + `ImageNotBefore` (RAM) nghỉ lùi 2 phút × số lần khoá, tối đa 30 phút; chỉ log / NoteError
   ở lần đầu và khi đạt `ImageBusyWarnAt` = 5; không bỏ việc; về 0 khi dọn được thư mục.
5. **Test thiếu**: nhánh log "hàng đợi nạp quá `MaxJobs`" (`HangDayMaxJobs_NapLaiQuaTran_...`).

Hợp đồng với app đăng SP không đổi khuôn. Khác biệt hành vi: `<itemId>.json` (+ mp4) có thể BIẾN MẤT khi SP cào lại đổi / gỡ video mà video mới không về được — app đăng SP đang chờ "json xuất hiện"
nên coi đó là "SP không có video" (không phải "chưa xong"); cặp chỉ bị gỡ khi dữ liệu mới xác nhận video cũ đã sai, không gỡ giữa lúc còn đang thử tải.
Test: Core 488 trong nhóm `Harvest|LocalMedia|Pdp` (không `HarvestOutboxWorker`), Workspace 466, JS 275; 16 hàm test mới, 3 hàm viết lại. Build 0 lỗi 0 cảnh báo.

#### GĐ8.3 — sửa sau phản biện GĐ8.2 + file đánh dấu `<itemId>.none.json` (2026-11-25)

Phản biện GĐ8.2 tìm ra 8 lỗi; thêm file đánh dấu "SP không có video" theo yêu cầu phiên app đăng SP. Mỗi mục có test đỏ khi bỏ phần sửa (trừ mục 5, xem dưới).

1. **`Gone` không gọi mạng bị coi là "CDN khoẻ"** (`HarvestMediaService.ApplyVideo`, `HarvestVideoSaver`). `VideoOutcome.CdnAnswered`: true chỉ khi có phản hồi HTTP thật (404 / 410, hoặc kích thước quá trần
   đọc từ header / dòng dữ liệu). `Gone` của "SP không có link video" và "host lạ" (không gọi mạng) không còn cập nhật `_lastVideoOkAt` — CDN chặn cả loạt mà có một SP hex-không-link thì các video khác
   không bị tính lần thử / bị bỏ oan.
2. **Gộp hàng đợi nạp muộn làm sống lại việc cũ** (`HarvestMediaService.LoadLocked`). Trong lúc `_loadPending`, `Enqueue` ghi `itemId` vào `_enqueuedWhilePending` (cùng khoá `_gate` với cờ, nên không SP nào
   lọt khe); lúc gộp bỏ việc trên ổ thuộc tập đó — kể cả khi việc RAM đã xong và bị `Prune`. Tập được xoá khi hết chờ nạp (gộp xong / file không còn / file hỏng đã đổi tên giữ lại).
3. **JSON thiếu khối ảnh / video làm xoá video tốt** (`HarvestMediaPlan.VideoStateKnown` / `NoVideoConfirmed`, `VideoPair.IsStale`, `HarvestMediaService.VideoSettled`). "SP không còn video" chỉ kết luận khi
   `product_images` có ≥ 1 ảnh SP **và** khoá `video` có mặt (object hoặc `null` — fixture thật luôn ghi `"video": null` khi không có video). Chọn tiêu chí chặt hơn `Images.Count > 0` vì `Images` còn gồm
   ảnh phân loại (SP rút gọn chỉ còn `tier_variations` vẫn có ảnh) và vì "Shopee đổi khuôn" thường làm mất đúng khoá `video`. Không đủ chắc → `HasVideo = false` nhưng **không động tới ổ**: không gỡ cặp, không ghi
   `.none.json`. `VideoStateKnown` lưu bền trong hàng đợi (hàng đợi ghi trước đó đọc lại thành `false` = không chắc).
4. **Mã video so sánh lẫn loại** (`LocalMediaIds.SameVideoId`, dùng trong `VideoPair.IsStale` và `VideoNone.Matches`). **[Luật "theo loại" dưới đây đã THAY bằng luật KHOÁ VIDEO ở GĐ8.4.]** `<itemId>.json` chỉ lưu chuỗi mã, không nói nó từ `vid` hay `video_id`, nên đoán loại theo hình
   dạng: đường dẫn / URL (có `/`, đuôi `.mp4`, http) · hex 32 ký tự · còn lại (`vn-…`) = "vid". Chỉ coi là KHÁC khi cả hai CÙNG loại mà chữ khác; khác loại → "không so được": giữ cặp, không gỡ. Có link thì vẫn
   có thể tải lại (`TryReadComplete` so chuỗi chặt), nhưng tải hỏng / bỏ video thì cặp cũ ở lại (và không ghi `.none.json` vì `<itemId>.json` còn). Hệ quả chấp nhận: SP đổi sang video có mã hex không link
   mà cặp cũ mã `vn-…` thì cặp cũ ở lại (trước đây gỡ) — ca cực hiếm so với ca "một lần cào thiếu `vid`". Giữ nguyên: json cũ thiếu / hỏng mã vẫn tính là "khác" khi plan có mã.
5. **`_loadPending = false` hạ trước khi gộp** (`LoadLocked`): nay hạ SAU khối gộp, trong cùng khoá `_gate`. Một `Save` chạy giữa lúc đang gộp thấy "chưa nạp xong" và không ghi file (trước đây có khe chụp hàng RAM
   chưa có việc trên ổ rồi ghi đè file — mất việc nếu app chết ngay trong khe đó). Không dựng được test xác định (cần chèn bước giữa hai câu lệnh trong khoá); chỉ lập luận.
6. **`Save()` ghi file ngoài khoá** (`HarvestMediaService.Save`): `_saveLock` — chụp + ghi cùng trong khoá này (thứ tự `_saveLock` → `_gate`, `_gate` chỉ giữ lúc chụp), nên bản chụp cũ không bao giờ ghi sau
   bản mới; hai lần ghi không còn tranh `File.Move` đè nhau.
7. **Đóng app khi `_loadPending` còn bật** (`FlushPendingQueue`, gọi cuối `StopVideoWorkerAsync` — đường đóng app của `HarvestRuntime.ShutdownAsync` — và `Dispose`): thử nạp lần cuối; được thì gộp + ghi xuống ổ; vẫn
   không được thì log + `Progress.NoteError` "N việc sắp mất". Hàng đợi bình thường thì không làm gì.
8. **`LocalMediaSettingsStore.Save`** đọc file lỗi tạm rồi ghi bản sạch: nay thử lại đọc (2 × 60 ms như `Load`); file CÓ mà vẫn không đọc / parse được (kể cả 0 byte, `[]`) thì KHÔNG ghi, trả `false` + câu báo qua `log`
   (UI hiện, nêu đường dẫn file để sửa / xoá); không có file thì ghi mới.

**Hợp đồng `<videosDir>\<itemId>.none.json` (mục 9, đã thống nhất với phiên app đăng SP).** Nghĩa: "SP này KHÔNG có video để đăng" — để app phân biệt với "video chưa tải xong".
- Khuôn (UTF-8 không BOM, ghi nguyên tử như file khác; trường null bị bỏ):
  `{ "version": 1, "itemId": <số>, "reason": "<chữ tiếng Việt>", "shopeeVideoId": "<mã video, bỏ khi không có>", "at": "<ISO 8601 UTC>",
  "reasonCode": "<mã lý do, GĐ8.4>", "triedLinks": ["<url>", …] }`
  `reason`: "SP không có video" (SP không có / không còn video) hoặc "Không tải được video: <lý do>" (video lỗi vĩnh viễn). `shopeeVideoId` = mã video của bản JSON hiện tại (video lỗi vĩnh viễn); bỏ khi SP không có video.
  **GĐ8.4 — hai trường THÊM ở cuối khuôn (app đăng SP bỏ qua trường lạ; trường cũ giữ nguyên tên + thứ tự):** `reasonCode` ∈ `noVideo` (SP không có / không còn video) · `noLink` (có mã video mà không có link nào) ·
  `hostDenied` (mọi link ngoài danh sách host cho phép, không gọi mạng) · `cdnGone` (CDN 404 / 410) · `tooLarge` (mọi link quá 300 MB) · `attempts` (hết `MaxVideoAttempts` lần thử lỗi tạm); `triedLinks` = các link video của plan lúc bỏ
  (mảng, rỗng khi không có link; để Harvest biết lần cào sau có link MỚI hay không). File ghi trước GĐ8.4 không có hai trường này → Harvest coi là "không chắc" và xếp việc lại khi cào lại.
- **GHI** khi: (a) SP CHẮC CHẮN không có video (`NoVideoConfirmed`, mục 3) — kết quả `NoVideo`, có hoặc không có cặp cũ; ghi SAU khi đã gỡ cặp cũ (không gỡ được thì chưa ghi, thử lại); (b) video mới lỗi vĩnh viễn
  (`GiveUpVideo`: 404 / 410 / quá 300 MB / không link / host lạ, hoặc hết `MaxVideoAttempts` lần thử), cũng SAU khi đã gỡ cặp cũ lỗi thời. Nếu `<itemId>.json` còn trên ổ (cặp cũ được giữ vì không so được mã / cùng mã) thì
  KHÔNG ghi. Vì SP không video nào cũng cần file này, `Enqueue` nay xếp việc video cho SP "chắc chắn không video" chưa có `.none.json` (việc không gọi mạng, chỉ ghi file); SP có video mà không có link cũng thành việc
  (bỏ video + ghi none) thay vì "không link = xong im lặng".
- **GỠ** khi: tải được video mới — gỡ `.none.json` TRƯỚC khi mp4 mới thay vào và TRƯỚC khi ghi `<itemId>.json` (gỡ không được → không ghi json, lỗi tạm); hoặc SP cào lại có video và đã có cặp hợp lệ khớp mã
  (`AlreadyHave` thấy `.none.json` lạc thì gỡ; không gỡ được → thử lại).
- KHÔNG ghi khi SP có video đang chờ tải / lỗi tạm / dữ liệu không đủ chắc (mục 3).
- `.none.json` và `<itemId>.json` không bao giờ cùng tồn tại (mọi đường ghi / gỡ đều theo thứ tự trên). `Enqueue` không xếp lại việc video khi `.none.json` khớp: SP vẫn không video, hoặc (GĐ8.4) plan có CÙNG KHOÁ video đã
  bỏ **và** `reasonCode` là loại chắc chắn (`noVideo` / `noLink` / `cdnGone` / `tooLarge`) **và** plan không có link nào ngoài `triedLinks` (so theo đường dẫn, bỏ host / query — host `down-*-vn` luân phiên); khoá khác / thiếu
  mã / `hostDenied` / `attempts` / file cũ không có `reasonCode` / có link mới → xếp như thường (cào lại là thử lại).

Ảnh hưởng với app đăng SP: SP không video / video bỏ hẳn nay có `<itemId>.none.json` (trước đây không có gì); `<itemId>.json` không còn bị gỡ khi JSON thiếu khối hoặc mã khác loại. Khuôn `manifest.json` /
`<itemId>.json` không đổi.

Test: Core 523 (nhóm `Harvest|LocalMedia|Pdp` không `HarvestOutboxWorker`; trước 488 — thêm 35 ca, sửa 6 hàm cũ), Workspace 466, JS 275. Build 0 lỗi 0 cảnh báo.

#### GĐ8.4 — luật KHOÁ VIDEO + `.none.json` không còn vĩnh viễn + dọn lỗi sau phản biện GĐ8.3 (2026-11-25)

Phản biện / nghiệm thu GĐ8.3 + phiên app đăng SP chốt: bỏ luật so mã "theo loại", thay bằng KHOÁ VIDEO (cả hai bên dùng đúng một luật). Mỗi mục có test đỏ khi phá phần sửa (bảng thử phá bên dưới).

**Luật KHOÁ VIDEO (đã chốt với app đăng SP)** — `LocalMediaIds.VideoKey`, một chỗ duy nhất, mọi chỗ so mã video đều đi qua `SameVideoId` (= so hai khoá): bỏ query / fragment (`?…`, `#…`) → lấy đoạn sau dấu `/` cuối cùng → cắt từ dấu `.` đầu tiên →
chữ thường. `vn-11110105-6v8h1-mhh2y0micrgn8c` (vid), `api/v4/11110105/mms/vn-11110105-6v8h1-mhh2y0micrgn8c.16000081764039404.mp4` (video_id) và `https://down-zl-vn.vod.susercontent.com/api/v4/11110105/mms/vn-11110105-6v8h1-mhh2y0micrgn8c.16003091764039417.mp4`
(URL) cùng một khoá. Khoá bằng nhau → CÙNG video; khác → KHÁC video (xử lý như "đổi video": giữ cặp cũ trong lúc còn thử tải, tải được thì thay, lỗi vĩnh viễn thì gỡ cặp + ghi none); một bên không có mã / không rút được khoá → "không so được"
(bảo thủ: không gỡ). Dùng ở `VideoPair.IsStale`, `VideoNone.Matches`, `VideoMeta.TryReadComplete`. Chuỗi rút không ra khoá (`""`, `api/x/.mp4`) = không có mã. Test bảng: `KhoaVideo_BangLuat` (15 ca), `SoMaVideo_TheoKhoa` (14 ca),
fixture THẬT `pdp-2tang-8model.json` + `pdp-video-1tang-11model-2capdm.json` (vid, video_id, mọi link cùng khoá). Hệ quả: SP đổi sang video mã hex không link mà cặp cũ mã `vn-…` nay bị gỡ (khoá khác) — GĐ8.3 mục 4 giữ lại.

1. **Khoá video** (`LocalMediaFiles.cs`): thay `VideoIdKind` / `SameVideoId` "theo loại". `TryReadComplete(expectedVideoId)`: mã mong đợi CÓ khoá thì json phải chứng minh được cùng khoá (khác khoá hoặc json thiếu mã → không "đủ"); mã mong đợi không có khoá → chỉ kiểm cặp file.
2. **`.none.json` không còn "cùng mã là xong vĩnh viễn"** (`VideoNone`, `VideoNoneReason`, `HarvestVideoSaver.RunAsync`, `HarvestMediaService.GiveUpVideo`, `MediaJob.VideoGiveUpCode`): none ghi thêm `reasonCode` + `triedLinks` (xem mục hợp đồng ở trên). `Matches` cùng khoá chỉ
   true khi lý do chắc chắn (`noVideo`/`noLink`/`cdnGone`/`tooLarge`) và plan không có link nào ngoài `triedLinks` (so đường dẫn, bỏ host + query). `hostDenied`, `attempts`, file cũ không có mã → cào lại là xếp việc lại. `VideoOutcome.ReasonCode` mang mã từ saver
   (404/410 → `cdnGone`; MỌI link quá lớn → `tooLarge`, lẫn 404 → `cdnGone`; không link → `noLink`; chỉ host lạ → `hostDenied`, nay kiểm TRƯỚC kiểm ổ đầy vì không gọi mạng). Mã lý do lưu bền trong hàng đợi cho lần thử ghi lại (`VideoGiveUpCode`).
   Sửa test `VideoNone_GhiDocKhopVaGo` (đang khẳng định `Matches` true chỉ vì cùng mã).
3. **Khối `video` là object rỗng mã / link không phải "không video"** (`HarvestMediaPlan.FromJson`): `VideoStateKnown` chỉ khi `product_images.video` là JSON `null` (+ ≥ 1 ảnh SP). Object không đọc được mã / link → không biết: không gỡ cặp, không ghi none.
4. **`<itemId>.json` mồ côi khi bỏ video** (`HarvestMediaService.WriteNone`): json còn mà cặp KHÔNG đủ (`TryReadComplete(cfg, id)` null: mp4 mất / sai dung lượng / json hỏng) → gỡ json (rồi mp4) TRƯỚC, ghi none SAU; không gỡ được → lỗi tạm, thử lại. Cặp đủ → giữ json, không ghi none.
5. **json cũ thiếu `shopeeVideoId`** (`VideoPair.IsStale`): "không so được", không lỗi thời; chỉ json hỏng (không đọc được) mới lỗi thời khi plan có mã. Hệ quả: `TryReadComplete` với mã mong đợi trả null → có link thì tải lại (json mới có mã); plan có mã mà không có link (và không none)
   thì `VideoSettled` coi là xong im lặng (không `GiveUpVideo`, không tính "lỗi" mỗi lần cào lại) — lệch nhỏ so với spec, xem báo cáo.
6. **Việc chỉ-ghi-file chạy trước, không bị ổ thấp chặn** (`HarvestVideoSaver.NeedsNetwork`, `HarvestMediaService.VideoLoopAsync`): việc không gọi mạng (SP không video, đã quyết bỏ, không link / chỉ host lạ, cặp đủ chỉ cần gỡ none lạc) đi TRƯỚC việc cần tải và chạy kể cả khi ổ dưới ngưỡng;
   ổ thấp chỉ chặn việc cần tải, cảnh báo ổ đầy chỉ hiện khi CÒN việc tải bị chặn. `PendingVideoItems` / `VideoPending` không đếm việc của SP không có video (`!HasVideo`).
7. **Tải lại vô ích** (`HarvestVideoSaver.RunAsync`, `VideoResult.IoBusy`): `.none.json` cũ gỡ NGAY TRƯỚC khi tải; gỡ không được → `IoBusy` (không tải, không tính lần thử CDN, nghỉ lùi). SP cào lại có cặp khoá khác mà không link: lần đầu gỡ cặp + ghi none `noLink`, các lần cào sau none khớp →
   không xếp việc, không `GiveUpVideo`, không tăng `VideosFailed`.
8. **Test mất assertion** (`HarvestMediaServiceTests`, `OĐầy_NgungTai…`): `Assert.Null(LowDiskMessage)` dính vào comment → khôi phục (kèm kiểm none đã ghi dù ổ đầy). Grep toàn bộ test GĐ8 (Core + Workspace) tìm lệnh dính vào comment: chỉ có đúng dòng đó.
9. **Test mục 2 GĐ8.3** (`HangDoiKhoaLauLucMoApp_ViecRamDaXongVaBiPrune…`): `await svc.VideoWorkerTask` trước `Enqueue(41)`.
10. **Hint UI** (`HarvestLocalMediaViewModel.Hint`): nhắc `<itemId>.none.json`.

**Thử phá (sửa ngược → test đỏ → khôi phục; lớp media 246 test, chạy bằng `--filter "HarvestMediaService|HarvestVideoSaver|LocalMedia|HarvestImageSaver"`):**

| Việc | Phá | Đỏ |
|---|---|---|
| 1 | `VideoKey` không cắt từ dấu `.` đầu | 22 (bảng `KhoaVideo_BangLuat`, `SoMaVideo_TheoKhoa`, 2 fixture thật, `CapCuLoiThoi…`, `CapCuMaVid…`, 4 ca `VideoNone_Matches…`, 2 test dịch vụ) |
| 1 | `TryReadComplete` so chuỗi chặt thay vì khoá | 2 (`CapCuMaVid…`, `SpCaoLaiThieuVid_DuongDanCungKhoa…`) |
| 1 | `IsStale` so chuỗi chặt | 6 |
| 1 | `VideoNone.Matches` so chuỗi chặt | 6 (`NoneCdnGone…`, các ca chắc chắn của `VideoNone_Matches…`) |
| 2 | `Matches` bỏ kiểm "không có link mới" | 7 |
| 2 | `IsDefinitive` luôn true (hostDenied / attempts / không mã cũng khớp) | 7 |
| 2 | `VideoLinkSignature` không bỏ host | 2 (`…DoiHostCdnKhongPhaiLinkMoi`, `NoneCdnGone…`) |
| 3 | `VideoStateKnown` nhận cả `video` là object (`Object or Null`) | 2 (`JsonThieuKhoiAnhVideo…`, `SpCaoLaiVideoObjectRong…`) |
| 4 | `WriteNone` không gỡ json mồ côi trước khi ghi none | 2 (`BoVideo_JsonConMaMp4Mat…`, `CungMaVideoHoacKhongCoMa…`) |
| 4 | `WriteNone` luôn giữ json khi còn | 2 |
| 5 | `IsStale`: json thiếu mã → lỗi thời (như cũ) | 4 |
| 6 | ổ thấp chặn cả việc chỉ-ghi-file | 2 (`OĐầy_NgungTai…`, `OĐầy_ViecChiGhiNoneVanChay…`) |
| 6 | bỏ thứ tự "việc chỉ-ghi-file trước" | 1 (`ViecChiGhiNone_ChayTruocViecTai…`) |
| 6 | `PendingVideoItems` đếm cả SP không video | 1 (cùng test) |
| 7 | bỏ gỡ none trước khi tải | 2 (`NoneCuBiKhoa…`, `TaiDuocVideoMoi_GoNoneTruoc…`) |
| 8 | cảnh báo ổ đầy video đặt cả khi không còn việc tải bị chặn (khác bản sửa) | 1 (`OĐầy_NgungTai…`, đúng dòng `Assert.Null(LowDiskMessage)` vừa khôi phục) |
| 9 | bỏ `await svc.VideoWorkerTask` trước `Enqueue(41)` | KHÔNG đỏ (12 lần chạy không `await`, và 8 lần có `await`, đều xanh) — đây là cuộc đua về thứ tự, không dựng được test đỏ tất định; `await` chỉ làm test tất định |

Test: Core 573 (nhóm `Harvest|LocalMedia|Pdp` không `HarvestOutboxWorker`; trước 523: +50 ca), Workspace 466, JS 275. Lớp media (246) chạy 3 lần liên tiếp đều xanh. Build 0 lỗi 0 cảnh báo (Core, MultiBrave, UpdateProduct, CheckAccount, Workspace, Scrape, Update, hai project test: Release; Harvest: Debug).
Hàm test mới / viết lại: `KhoaVideo_BangLuat`, `SoMaVideo_TheoKhoa`, `KhoaVideo_FixtureThat_…`, `CapCuMaVid_…CungKhoa…`, `JsonCuThieuMaVideo_…`, `VideoNone_Khuon…`, `VideoNone_Matches_…`, `Gone_CoMaLyDoMayDoc_…`, `NeedsNetwork_…` (`HarvestVideoSaverTests`); `NoneCdnGone_…`, `NoneHostDenied_VaAttempts_…`, `VideoHetLuotThu_…`, `VideoQuaLon_…`, `CapKhoaKhac_PlanKhongLink_…`, `SpCaoLaiVideoObjectRong_…`, `BoVideo_JsonConMaMp4Mat_…`, `JsonCuThieuMa_…`, `OĐầy_ViecChiGhiNoneVanChay_…`, `ViecChiGhiNone_ChayTruocViecTai_…`, `NoneCuBiKhoa_…`, `GhiNoneKhongDuoc_BoVideoKhongLink_…` (`HarvestMediaServiceTests`).
