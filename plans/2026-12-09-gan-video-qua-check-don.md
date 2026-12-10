# Plan: Check đơn tự gắn video cho SP đang bán — dần qua các lượt ghé (3 SP / lượt, tối đa 5 phút)

- **Ngày:** 2026-12-09
- **Trạng thái:** gác lại (2026-12-09) — thay bằng hồ sơ xem riêng (`2026-12-09-ho-so-xem-rieng-cho-mo-shop.md`): gắn video chạy tay bằng extension seller-sync trong cửa sổ xem, song song check đơn; sau khi thử thật mới tính lượt tự động duyệt từng SP.
- **Người lập:** Opus (phiên chính) · **Người thực thi:** dev subagent (Sonnet)
- **User đã chốt (2026-12-09):** 3 SP / lượt ghé, tối đa 5 phút; app check đơn và app Shopee Upload chạy cùng máy, Upload luôn mở (file video lấy từ máy chủ video của app Upload); áp cho MỌI shop trong vòng check đơn.

## 1. Bối cảnh & mục tiêu

**Vì sao:** gắn video bằng extension seller-sync (GĐ11b) phải lập kế hoạch bằng cách đọc hết SP + `get_product_info` từng SP → Shopee trả 429 với shop vài nghìn SP; và chạy tuần tự qua giao diện thì chiếm tab cả ngày, đụng check đơn / flash sale. User muốn chen việc gắn video vào giữa các lượt ghé của check đơn, làm dần.

**Yêu cầu.** Vòng check đơn ghé lần lượt mọi shop bằng một tab Seller Centre. Thêm một bước phụ: gắn video cho SP đang bán, làm dần — mỗi lượt ghé tối đa 3 SP và tối đa 5 phút, mọi shop trong vòng. Luật cứng: ưu tiên thấp nhất; gặp 429 / 403 / captcha thì dừng ngay và phanh shop đó vài lượt ghé; không bao giờ gắn đè video đã có.

**Hiện trạng code:**
- **Bước phụ của check đơn** ở `ShopFlowRunner.RunShopOrdersAsync` (`suite/orders/XuLyDonShopee.Core/Services/ShopFlowRunner.cs` ~476–508). Thứ tự: trả hàng → đọc số SP → `TimViecXoaSpAsync` (quyết định trước, chưa đụng Shopee) → `DongBoSanPhamAsync` (chỉ khi KHÔNG có việc xoá) → `XoaSpTheoYeuCauAsync`. Mọi bước phụ cùng khuôn an toàn: không ném (trừ huỷ), không đổi `kq`, trả lại `CaptchaSeen`, bỏ qua khi `_thanShopChayTron = false`, có hạn cứng; thời gian bước cộng vào `ThoiGianGheSpCuoi`.
- **Phanh:** bước xoá có `_phanhXoa` theo shop (bộ nhớ runner, `LuotNghiSauPhanhXoa = 2`). Đồng bộ SP có phanh TÀI KHOẢN bền trong DB (`DongBoSanPhamVong`: `Ghi429` / `GhiChan` → `ChanToiUtc` 24 giờ) và cờ `_vongDaTat`.
- **Gắn video đã có ở extension seller-sync** (`workspace/extensions/shopee-seller-sync`, CHƯA commit, CHƯA từng chạy thật): `sync-core.js` (`VIDEO`, `VIDEO_UI`, `makeVideoUi`, `attachVideoStep`, `readProductInfo`, `verifyVideoSaved`, `makeBridgeEventLog`, `downloadVideoBytes`…), `video-run.js`, `content.js runVideoJob`, `page-bridge.js` (MAIN world, cờ chống cài đôi `window.__shopeeSellerSyncBridge`). `busySelectors` / `errorSelectors` là ĐOÁN.
- **Bản chép lõi:** `suite/extensions/shopee-orders/shared/seller-sync-core.js` phải là bản chép NGUYÊN BYTE của `sync-core.js` (test `tests/flow-product-sync.test.mjs` ~810 và `XuLyDonShopee.Tests/DongBoSpGiaoDienTests.cs` ~530). Hiện LỆCH (2144 vs 2641 dòng) — test đỏ sẵn.
- **Extension `shopee-orders`:** không có content script trên trang sửa SP; mọi việc trong tab qua `chrome.scripting.executeScript` từ background. `host_permissions` bị test khoá đúng 3 host Shopee (không có `127.0.0.1`). Token Hub không vào trình duyệt; bước phụ KHÔNG BAO GIỜ gửi gói `error`; mỗi lệnh một `token`. Seller-sync KHÔNG có trong vòng chạy ⇒ không dựa được vào `page-bridge.js` của seller-sync.
- **Nguồn video:** app Shopee Upload, máy chủ `127.0.0.1:17890` (`VideoServer.cs`): `POST /api/video/plan` (≤ 1000 dòng → `ready` / `skip` + `itemIdGoc`, `bytes`), `GET /api/video/file?shopId=&itemId=` (mp4 đã đổi MD5 theo shop, hoặc 409 + `reason`). Header `X-Api-Token` = token Hub (token chung fleet). Cổng trong `%AppData%\ShopeeBackend\Workspace\upload\video-server.json`. Lý do skip là chữ tự do, chưa có cờ "tạm thời".
- **Danh sách SP:** Hub `seller_shop_products` (live + draft, `parent_sku`, `gone_at`) do đọc dần của check đơn / seller-sync đẩy lên. Suite `HubClient` có `GetSellerShopProductsAsync`. Ghép shop check đơn ↔ seller shop: `XoaSpTheoYeuCauHub.TimSellerShopAsync` (private).

**Mục tiêu:**
- Mỗi lượt ghé (khi được phép) gắn video cho tối đa 3 SP đang bán, trong 5 phút. Không đọc danh sách SP từ Shopee.
- Tiến độ từng SP lưu trên Hub (không làm lại việc đã xong). Product Man hiện "Video: đã gắn X, còn ~Y" cho shop đang chọn.
- Không tăng nguy cơ 429: mỗi lượt ghé chỉ một loại tải nặng lên Shopee.

**Quyết định trong plan:**
1. **Ưu tiên trong một lượt ghé: xoá > đồng bộ SP > video.** Video chỉ chạy khi lượt đó KHÔNG có việc xoá VÀ đồng bộ SP KHÔNG gửi request Shopee nào. Lý do: đồng bộ chỉ chạy với shop đã tick, 14 ngày / lần, xong sau vài lượt ⇒ video vẫn có phần lớn số lượt; video chọn ứng viên từ dữ liệu đồng bộ; giữ bất biến "mỗi lượt ghé một loại tải nặng".
2. **Phanh dùng chung:** `_phanhXoa` → `_phanhGhiShopee` cho cả xoá và video; trừ một lượt MỘT lần mỗi lượt ghé, ở đầu khối bước phụ. Video đọc thêm phanh TÀI KHOẢN và `VongDaTat` của đồng bộ. Video gặp 429 thì tắt đồng bộ hết vòng; 403 / captcha / chặn bot thì ghi chặn 24 giờ như đồng bộ.
3. **Trạng thái từng SP trên Hub:** bảng mới `seller_shop_product_videos`, migration 17.
4. **Bytes video đi đường C#:** Suite gọi app Upload bằng HttpClient → gửi xuống extension theo mẩu 1 MB qua WebSocket sẵn có. Không thêm `host_permissions`, token không vào trình duyệt.
5. **Không có content script thường trực trên trang sửa SP:** background chỉ tiêm mã khi C# ra lệnh `attachVideo` kèm token, đúng tab shop, đúng URL `/portal/product/<id>`.
6. **Chỉ SP đang bán** (`kind:"live"`, nút "Cập nhật"). Không đụng bản nháp (nút "Hiển thị" là đăng SP).
7. **Sự thật cuối cùng = `get_product_info.video_list`.**

## 2. Phạm vi

**Làm:** Hub (migration 17 + 3 endpoint + DTO + test Postgres thật); Suite (`GanVideoHub`, nối hook); check đơn (bước phụ `GanVideoAsync`, phanh chung, luật ưu tiên, kênh cầu nối mới); extension `shopee-orders` (chép lại lõi seller-sync, chép `page-bridge.js`, `flow-product-video.js`, lệnh `checkProductVideo`); workspace (`VideoPlanRow.Transient`, dòng "Video: …" ở Product Man, `HubClient` / DTO bản workspace).

**Không làm:** bản nháp; đổi đường gắn tay của seller-sync; đọc danh sách SP từ Shopee để tìm ứng viên; công tắc theo shop; UI đặt lại trạng thái video từng SP; gỡ / thay video; đổi hằng `VIDEO` trong lõi.

## 3. Các bước thực hiện

> **Tiền đề:** việc dở chưa commit phải vào trước — seller-sync gắn video; `products/by-skus` + migration 16 (đã deploy 2026-12-09); VideoService tra SKU qua Hub.

### Bước 0 — Đồng bộ lại bản chép lõi (`suite/extensions/shopee-orders/shared`)
1. Chép NGUYÊN BYTE `workspace/extensions/shopee-seller-sync/sync-core.js` → `shared/seller-sync-core.js`. Chạy test node `shopee-orders` + `DongBoSpGiaoDienTests` / `DocDanSp*` / `DongBoSp*`. `flow-product-sync.js` chỉ dùng `normalizeProduct`, `readShopInfo`, `ORIGIN`, `API`, `STATUS`, `LIMITS`, `RATE_LIMIT_MSG`, `keysOf`. Đối chiếu `LIMITS.maxPages` với `DocDanSp.TranTrangMoiDanhSach`.
2. Chép NGUYÊN BYTE `page-bridge.js` → `shared/seller-sync-page-bridge.js`, thêm test so byte (bỏ qua khi không thấy `workspace/`).
3. Ghi chú đầu `flow-product-video.js` + README seller-sync: sửa `sync-core.js` / `page-bridge.js` thì phải chép lại sang orders.

### Bước 1 — Hub (`suite/server/Shopee.Hub.Web`)
1. **Migration 17** (`Data/ProductDb.cs`), idempotent:
   ```sql
   CREATE TABLE IF NOT EXISTS seller_shop_product_videos (
     shop_id bigint NOT NULL, item_id bigint NOT NULL,
     status text NOT NULL,            -- attached | has-video | no-source | failed
     sku text,                        -- upper(btrim(parent_sku)) lúc ghi
     reason text, attempts int NOT NULL DEFAULT 0,
     retry_after timestamptz, executor text,
     attached_at timestamptz, updated_at timestamptz NOT NULL DEFAULT now(),
     PRIMARY KEY (shop_id, item_id));
   CREATE INDEX IF NOT EXISTS ix_sspv_shop_status ON seller_shop_product_videos(shop_id, status);
   ```
2. **Luật thuần** `SellerShopVideoRules` (test không cần PG): `attached`, `has-video` = CUỐI; `no-source` → `retry_after = now + 7 ngày`, không tăng `attempts`; `failed` → `attempts + 1`, `retry_after` +1 / +3 / +30 ngày; không hạ cấp trạng thái cuối; SKU hiện tại khác `sku` đã ghi ⇒ coi như chưa có dòng.
3. **`GET /api/seller-shops/{shopId}/videos/candidates?limit=`** (1..100, mặc định 30) → `{ Items:[{ItemId, Sku, Name}], Synced, LastSyncAt }`. SP `gone_at IS NULL`, `status='live'`, có SKU; SKU duy nhất trong shop (đếm id khác nhau trên mọi dòng chưa mất, live + draft); không có dòng video cuối; `retry_after` null hoặc ≤ now. Thứ tự: chưa từng thử → `updated_at` cũ → `first_seen_at` mới → `item_id` giảm. 404 `shop-unknown`.
4. **`POST /api/seller-shops/{shopId}/videos/results`** `{ Executor, Items:[{ItemId, Sku, Status, Reason}] }` ≤ 50 dòng; 400 các ca sai; SP không thuộc shop → `Ignored`; upsert theo luật → `{ Saved, Ignored }`.
5. **`GET /api/seller-shops/{shopId}/videos/summary`** → `{ Attached, HasVideo, NoSource, Failed, Remaining, LastAttachedAt }` trên SP live chưa mất.
6. **DTO + route** vào CẢ HAI bản `SellerShopDtos.cs` / `HubRoutes.cs` (suite + workspace). Auth "Client".

### Bước 2 — Workspace: app Upload
1. `VideoPlanRow` thêm `bool? Transient` (`transient`): `true` cho `HubFetching`, `HubUnreadable`, `CacheDiskFull`; khác `false`. Test.
2. Không đổi `VideoServer`.

### Bước 3 — Suite: hook `GanVideoHub` (`suite/suite/Shopee.Suite/Infrastructure`)
1. Tách `XoaSpTheoYeuCauHub.TimSellerShopAsync` → `GhepSellerShop.TimAsync` dùng chung.
2. `HubClient` (suite): `GetSellerShopVideoCandidatesAsync`, `PostSellerShopVideoResultsAsync`.
3. `GanVideoHub : IGanVideoHub` — không ném lỗi mạng: `TimShopAsync`, `LayUngVienAsync`, `HoiAppAsync` (POST `127.0.0.1:<cổng>/api/video/plan`, `kind:"live"`; null = app không trả lời; 401 riêng), `LayFileAsync` (hạn 120 giây, ≤ 31 MB), `BaoKetQuaAsync` (Executor `orders:<máy>`). Cổng đọc `video-server.json`, mặc định 17890. Token không ra log.
4. Nối hook ở `OrdersModuleHost.HubPush.cs` cạnh `XoaSpTheoYeuCau`.
5. Công tắc toàn cục "Check đơn tự gắn video" (`orders.ganVideo`) trong Cài đặt Suite — xem §6 câu 4.

### Bước 4 — Check đơn: bước phụ `GanVideoAsync`
1. **Hợp đồng** (`Services/GanVideo.cs`): `IGanVideoHub`, record ứng viên / dòng kế hoạch / kết quả, enum `KetCucGanVideo { DaGan, DaCoVideo, KhongNguon, Loi, TamThoi }`. Hằng có tên: `TranSpVideoMoiLuotGhe = 3`, `NganSachVideoMoiLuotGhe = 5 phút`, `UocLuongMotSpVideo = 90 giây`, `TranMotSpVideo = 4 phút`, `ChuaTruocKhiLuu = 60 giây`, `TranUngVienHoiAppMoiLuot = 30`, `TranKiemTruocMoiLuot = 6`, `SoLoiGiaoDienLienTiepDeTat = 3`, `NghiGiuaSpVideo` 3–6 giây.
2. **Hàm thuần:** `QuyetDinhGanVideo(...)`, `PhanLoaiGoiGanVideo(...)`, `ChiaManhVideo(bytes, 1 MB)`.
3. **Sửa `RunShopOrdersAsync`:** đầu khối bước phụ `TruPhanhMotLuot(shopLogin)` (`_phanhXoa` → `_phanhGhiShopee`; `TimViecXoaSpAsync` chỉ ĐỌC phanh). `DongBoSanPhamAsync` đặt `_dongBoSpDaChamShopee = true` trước request Shopee đầu tiên. Sau bước xoá:
   ```
   if (viecXoa is null && !_dongBoSpDaChamShopee) await GanVideoAsync(shopLogin, ct);
   else if (_ganVideoHub is not null) L("Gắn video: nhường lượt cho " + (viecXoa is not null ? "xoá SP" : "đồng bộ SP") + ".");
   ```
4. **`ShopFlowRunner.GanVideo.cs` — một lượt ghé:**
   1. Quyết định + hỏi `videoDuocChay()`; không ⇒ log, return.
   2. `TimShopAsync`; null ⇒ log một lần mỗi shop mỗi phiên.
   3. `LayUngVienAsync(30)`; rỗng ⇒ return.
   4. `HoiAppAsync`: null ⇒ "app Shopee Upload chưa mở" (log một lần mỗi vòng), không ghi Hub; skip không tạm thời ⇒ báo Hub `no-source` một lô; skip tạm thời ⇒ bỏ qua.
   5. Không còn `ready` ⇒ return.
   6. `DocShopInfoAsync`; lỗi chặn ⇒ phanh + dừng; shop lệch ⇒ dừng.
   7. Với từng `ready`, khi `daThu < 3`, `soLanKiem < 6`, còn ngân sách:
      - a. `checkProductVideo` (một GET): lỗi chặn ⇒ phanh + dừng; SKU khác ⇒ `no-source`; `videoCount > 0` ⇒ `has-video` (không tính vào 3).
      - b. `LayFileAsync`; lỗi / cỡ lệch ⇒ tạm thời.
      - c. Nạp bytes theo mẩu `videoChunk` (chờ 30 giây / mẩu, thử lại mẩu ≤ 2 lần).
      - d. `daThu++`; `attachVideo`, chờ `productVideo`; mất gói ⇒ `attachVideoStatus` ≤ 3 lần; vẫn không có ⇒ coi như đã bấm lưu.
      - e. Phân loại: `attached` ⇒ attached; đã có video ⇒ `has-video`; SKU lệch ⇒ `no-source`; 429 / 403 / captcha / đăng nhập / chặn bot ⇒ dừng + phanh (đã bấm lưu thì không request thêm, không ghi Hub); `failed` + đã bấm lưu ⇒ kiểm `checkProductVideo` ≤ 3 lần; `failed` chưa bấm lưu vì hết hạn / huỷ ⇒ tạm thời; `failed` khác ⇒ `failed` + đếm lỗi giao diện liên tiếp.
      - f. Báo Hub NGAY sau mỗi SP (thử 2 lần).
      - g. Nghỉ 3–6 giây.
   8. **finally:** `leaveVideoPage` (tab về URL trước bước, xoá bytes trong SW); `DongProductSync()`; trả `CaptchaSeen`; `ThoiGianGheSpCuoi += đã dùng`; log tổng kết.
   9. Hạn cứng 5 phút; quá hạn ⇒ `cancelAttachVideo`, không ghi `failed`. Chỉ cho vượt ≤ ~45 giây để kiểm một SP đã bấm lưu.
5. **`OrdersBridgeChannel`:** TCS + `Arm…(token)` cho `videoChunk`, `productVideo`, `productVideoCheck`, `videoLeave`; lọc token / reset như các kind sẵn có; hạn ở `ChoChang`.
6. **Nối App:** `AppServices.GanVideo`; `AccountSession` truyền `ganVideoHub`, `videoDuocChay: dongBoSp.ChoPhepBuocGhiShopee`, `baoLoiChanVideo: dongBoSp.GhiLoiChanTuBuocPhu`. `DongBoSanPhamVong`: `ChoPhepBuocGhiShopee()` = `!DangBiChan && !_phanhDocLoi && !_vongDaTat`; `GhiLoiChanTuBuocPhu(loai)`. Chỉ vòng check đơn liên tục rót hook (KM / Combo / Flash / Chạy thử / Mở list shop thì không).

### Bước 5 — Extension `shopee-orders`
1. **`flow-product-video.js`** (khuôn `flow-product-delete.js`; không bao giờ gửi `error`; một lượt video một lúc; chỉ tab `orderTabIdStrict()`; không dùng debugger):
   - `videoChunk {token, n, tong, bytes, data}`: kiểm cỡ / base64, ghép, trả `{ok, n}`.
   - `attachVideo {token, job, hanMs, chuaTruocLuuMs}`: kiểm job + bytes; ghi `urlTruoc`; cookie `SPC_CDS`; điều hướng `/portal/product/<id>` + chờ complete ≤ 45 giây; `/verify` ⇒ captcha, `/login` ⇒ đăng nhập, lệch ⇒ failed chưa bấm; tiêm `shared/seller-sync-page-bridge.js` (MAIN) → `shared/seller-sync-core.js` → `pageGanVideo`; kết quả qua giá trị trả của `executeScript` VÀ tin `od-video-ketqua`; lưu `storage.session["odVideo:<token>"]` (TTL 15 phút); gửi `productVideo` một lần.
   - `attachVideoStatus {token}`, `cancelAttachVideo {token}`, `leaveVideoPage {token}` (về `urlTruoc`, không có / là `/verify` / `/login` thì về `/portal/product/list/live/all`).
   - `runtime.onMessage` cho mã trong trang (chỉ `sender.tab.id === ctx.shopTabId`, đúng token, chưa huỷ): `od-video-file-info` / `-chunk`, `od-video-beat`, `od-video-phase` (`saving` chỉ ok khi còn ≥ `chuaTruocLuuMs`; ghi `clicked`), `od-video-progress`, `od-video-ketqua`.
   - `pageGanVideo` (ISOLATED, tự chứa): `fetchJson` chỉ-GET đúng origin có dấu vết lỗi; `makeBridgeEventLog`, `makeBridgePing`, `makeVideoUi`; `readShopInfo` / `readProductInfo`; `downloadVideoBytes` qua `od-video-file-*`; chạy `core.attachVideoStep(deps, {...job, kind:"live"})` (lõi KHÔNG sửa); tính `loai` từ dấu vết; trả `{ok, status, reason, clicked, loai}`.
2. **`flow-product-sync.js`:** chế độ đọc `checkProductVideo {token, itemId}` → `productVideoCheck {ok, sku, videoCount, loai?}` — một GET `get_product_info?is_draft=false`; thiếu `video_list` ⇒ `ok:false`.
3. **`background.js`:** case mới, cập nhật chú thích protocol, listener `runtime.onMessage`, `tabs.onRemoved` xoá lượt video.
4. KHÔNG thêm `host_permissions`, KHÔNG thêm content script vào manifest.

### Bước 6 — Product Man (`workspace/src/Shopee.Upload`)
1. `HubClient.GetSellerShopVideoSummaryAsync` (404 / Hub cũ ⇒ null).
2. `MainViewModel.ShopeeVideo.cs`: `VideoStatusText` "Video (check đơn gắn dần): đã gắn X, còn ~Y", tooltip chi tiết; nạp khi đổi shop và theo nhịp nền 5 phút.
3. `MainWindow.xaml`: một `TextBlock` dưới khối trạng thái xoá.

### Bước 7 — Test
- **Hub** (Postgres thật): `SellerShopVideoHttpTests`, `SellerShopVideoRulesTests` — lọc ứng viên, thứ tự, limit, 404; results upsert / attempts / retry_after / không hạ cấp / 400 / Ignored / trần 50; summary; migration 17 chạy hai lần vô hại.
- **Suite:** `GanVideoHubTests` (Hub giả + máy chủ video giả): cổng, 401 / không trả lời, `transient`, file 409 / cỡ lệch, token không ra log, công tắc; `GhepSellerShop` không làm gãy test xoá.
- **Check đơn:** `GanVideoQuyetDinhTests`; `GanVideoRunnerTests` — nhường xoá / đồng bộ, phanh chung trừ đúng một lần, quota 3, ngân sách 5 phút (đồng hồ giả), hạn cứng, has-video không tính quota, nạp mẩu, WS đứt, 429 sau khi bấm lưu, 3 lỗi giao diện ⇒ tắt hết vòng, báo Hub mỗi SP, app không trả lời ⇒ không ghi, `leaveVideoPage` luôn gửi, không đổi `kq` / `CaptchaSeen`. Sửa `XoaSpTheoYeuCauRunnerTests` theo phanh chung; byte-copy xanh lại.
- **Extension:** `flow-product-video.test.mjs` — ghép mẩu, token cũ, tab / URL sai, thứ tự tiêm, từ chối tab / token khác, `od-video-phase`, một gói kết quả, `attachVideoStatus`, `leaveVideoPage`, KHÔNG BAO GIỜ `error`; `pageGanVideo` với DOM giả; `extension-files` (manifest không đổi host, byte-copy page-bridge); `checkProductVideo` chỉ GET.
- **Workspace:** `VideoPlanRow.Transient`; `MainViewModelVideoTests`; node seller-sync xanh.

### Bước 8 — Thứ tự triển khai
1. Commit việc dở (seller-sync video, migration 16, VideoService tra SKU).
2. Hub: test Postgres thật → deploy migration 17 + endpoint (sao lưu dll) → `/health` + gọi tay `videos/summary`.
3. **Thử tay đường seller-sync trên 1–2 SP thật của MỘT shop** để xác nhận selector `VIDEO_UI`, nút "Cập nhật", path `update_product_info`. Lỗi thì sửa lõi trước rồi chép lại Bước 0.
4. Workspace (app Upload): phát hành.
5. Suite (orders + extension + hook): phát hành Velopack.
6. Theo dõi log 1–2 vòng trên một máy (thời gian mỗi SP, 429, `busySelectors`).

## 4. Tiêu chí nghiệm thu
- [ ] Shop 10 SP live (app có video cho 8, 2 không): lượt 1 báo 2 `no-source`, gắn 3; lượt 2 thêm 3; lượt 3 thêm 2; lượt 4 không lệnh Shopee nào ngoài bước phụ cũ; Product Man "đã gắn 8, còn ~0".
- [ ] SP đã có video: Hub `has-video`, không `attachVideo`, không gửi bytes.
- [ ] Lượt có việc xoá / đồng bộ đọc trang ⇒ 0 lệnh video, log "nhường lượt".
- [ ] 429 khi kiểm SP thứ 2: dừng ngay, Hub có kết quả SP 1, 2 lượt kế không gắn video và không xoá; vòng đó đồng bộ tắt.
- [ ] Ngân sách: mỗi SP 2 phút (đồng hồ giả) ⇒ thử 2 SP, không bắt đầu SP 3; tổng ≤ 5 phút (+ ≤ 45 giây).
- [ ] Mất gói `productVideo` ⇒ lấy lại kết quả; không SP nào bị gắn hai lần.
- [ ] `host_permissions` không đổi; token Hub không có trong extension / log.
- [ ] Build `ShopeeSuite.sln`, `ShopeeWorkspace.sln`: 0 warning. Hub.Web.Tests Postgres thật: 0 skipped ở lớp mới. Node `shopee-orders` + `shopee-seller-sync` xanh hết.

## 5. Rủi ro & lưu ý
- **Giao diện chưa kiểm ở production:** `attachVideoStep` chưa từng chạy thật. Ba lớp: Bước 8.3 thử tay trước; tắt video cả vòng sau 3 lỗi giao diện liên tiếp; `failed` có `retry_after` giãn dần.
- **Anti-bot:** gán file bằng `DataTransfer`, bấm bằng `el.click()` (không trusted). Nếu "Cập nhật" không lưu, đổi sang `trustedClick` (`shared/dbg-input.js`) — plan nhỏ riêng.
- **Captcha giữa bước:** trả lại `CaptchaSeen` như mọi bước phụ; captcha thật lộ ở shop kế. Video ghi chặn 24 giờ cho đồng bộ khi 403 / captcha.
- **Trang sửa "bẩn" khi rời trang:** không có user activation nên không hiện hộp "Rời trang?"; `closeShopTab` vẫn xử lý như cũ.
- **Shopee tự chuyển trang sau "Cập nhật":** `onPhase("saving")` ghi `clicked` trước khi bấm; C# tự kiểm `video_list`.
- **Bộ nhớ SW:** tối đa một video (≤ 31 MB); SW chết ⇒ lỗi tạm thời, lượt sau làm lại.
- **Vòng check đơn dài thêm:** mỗi shop có video có thể thêm ~2–3 phút; 20 shop ⇒ tới ~40–60 phút / vòng.
- **Hai bản chép** (`seller-sync-core.js`, `seller-sync-page-bridge.js`): test byte-copy node + C#.
- **Đua với gắn tay cùng SP:** cả hai kiểm `video_list` + DOM ngay trước khi gán file; chấp nhận.
- **Migration 17:** chỉ `CREATE … IF NOT EXISTS`.

## 6. Câu hỏi để ngỏ
1. Ngân sách 5 phút là cứng (chỉ vượt ≤ ~45 giây để kiểm SP đã bấm lưu). Có kẹp thêm theo quãng nghỉ giữa shop không? — *đề xuất: không.*
2. Shop chưa có dữ liệu SP trên Hub thì không gắn được. — *đề xuất: chấp nhận; shop nào cần thì bấm Đồng bộ SP một lần.*
3. Cổng máy chủ video khi app Upload dùng `data-dir.txt` (gốc khác). — *đề xuất: đọc gốc mặc định, mặc định 17890.*
4. Công tắc toàn cục "Check đơn tự gắn video": mặc định TẮT ở bản đầu (bật trên một máy sau khi thử thật) hay BẬT luôn? — *đề xuất: TẮT, bật sau khi thử.*
5. Video gặp 403 / captcha có ghi chặn 24 giờ cho CẢ đồng bộ SP của tài khoản không? — *đề xuất: có, như đồng bộ tự làm.*
6. Luật thử lại: `no-source` 7 ngày; `failed` 1 / 3 / 30 ngày. — *đề xuất: giữ.*
