# Plan: Bước "Đồng bộ SP" sau check đơn mỗi shop + tự ghép shop với Product Man

- **Ngày:** 2026-11-30
- **Trạng thái:** code xong (3 vòng sửa), chưa commit, chưa thử trên shop thật
- **Người lập:** phiên chính · **Người thực thi:** `opus-dev` → `nghiem-thu` → `phan-bien`

## 1. Bối cảnh & mục tiêu

Hiện muốn Product Man thấy SP của một shop, user phải vào Seller Centre của shop đó bấm "Đồng bộ SP" (extension
`workspace/extensions/shopee-seller-sync`), rồi ghép tay shop đó với "shop check đơn" trong Product Man.

**User chốt 2026-11-30:**
- Vòng check đơn, sau khi check xong một shop, có thêm bước đồng bộ SP của shop đó lên Hub.
- Không cần thường xuyên: **1–2 tuần một lần** là được.
- Có nút **"Đồng bộ SP ngay"**: bấm thì các shop được đồng bộ **theo lượt check đơn** (không mở trình duyệt riêng, không
  ngắt vòng đang chạy, không đánh thức vòng đang nghỉ).
- **Check đơn + đồng bộ được thì TỰ GHÉP luôn** (seller shop ↔ shop check đơn trên Hub). Thay luật cũ "phải bấm Ghép" cho
  riêng đường này: ở đây biết chắc cả hai đầu. Không bao giờ ghi đè ghép đã có.

**Phiên chính chốt:** KHÔNG nạp extension Product Man vào Brave của vòng check đơn (quyết định cũ ở
`plans/2026-11-27-nap-ext-product-man-vao-check-don.md` đợt 3/4: chỉ nạp ở "Mở list shop"). `shopee-orders` tự ĐỌC, gửi
ảnh chụp về C# qua WebSocket, C# đẩy Hub bằng `HubClient`. Token Hub không vào trình duyệt.

**Sự thật đã khảo sát:**
- Chỗ cắm: `ShopFlowRunner.RunShopOrdersAsync` (sau khối `CheckDonTraHangAsync`, trước khi phiên gọi `DongTabShopAsync`).
  Khối trả hàng là khuôn "bước phụ": nuốt lỗi trừ huỷ, trả `CaptchaSeen` về như trước bước.
- Phiên dựng runner qua `_taoFlow` (dựng LẠI khi mở lại trình duyệt) ⇒ trạng thái "của cả vòng" phải nằm ở
  `OrdersBridgeSession` hoặc App, không nằm trong runner.
- Gói `{action:"error"}` của extension fault ĐÚNG CHẶNG ĐANG CHỜ ⇒ bước này **không bao giờ** được gửi `error` (gói muộn sẽ
  giết chặng của shop kế). Mọi kết cục trả `pageData` kèm `token` và lọc lạc lượt, khuôn `ArmKmChay` + `NhanGoiTheoToken`.
  KHÁC KmChay: gói thiếu token cũng BỎ.
- Phần đọc dùng lại được nguyên: `workspace/extensions/shopee-seller-sync/sync-core.js`, hàm `runSync(deps)` (chỉ GET; đủ chốt
  "đọc đủ", thử lại một lần, kiểm `shop_info` đầu và cuối). File là IIFE đặt `globalThis.__shopeeSellerSyncCore`. `fetchJson` mẫu:
  `content.js:37` của seller-sync (có hạn giờ, phân biệt 429).
- Hub đã có đủ route, KHÔNG sửa Hub: `POST /api/seller-shops/{shopId}/sync` (chia phần, cùng `syncId`, phần cuối `final` +
  `completeStatuses`), `GET /api/seller-shops` (có `lastSyncAt`, `ordersShopId`), `GET /api/seller-shops/orders-shops`,
  `PUT /api/seller-shops/{shopId}/orders-shop`. DTO có sẵn ở `suite/Shopee.Core/Coordination/SellerShopDtos.cs`. `HubClient` của
  suite CHƯA có hàm nào cho nhóm này; bản `workspace/src/Shopee.Core/Coordination` có thì lấy làm khuôn. Cách chia phần / phân loại
  lỗi: `workspace/extensions/shopee-seller-sync/hub-client.js` (`buildParts`, `pushSnapshot`, 2.000 SP/phần, 60 giây/phần).
- Orders Core không ref `Shopee.Core` ⇒ đi qua hook `AppServices` do `OrdersModuleHost.HubPush.cs` rót (khuôn
  `BaoDanhShopLenHub`).
- `shop_login` (= `OrdersBridgeSession.KhoaShop`: LoginName, rỗng thì ShopName) là `username` của dòng `shops` trên Hub.
- `account_shops.shop_id` chỉ có với kiểu "vào thẳng" và đang dùng để chặn đăng nhập nhầm shop ⇒ KHÔNG ghi đè cột này.
- **Chưa biết:** `shop_info.data.name` của shop subacc là tên đăng nhập hay tên hiển thị. Chấp nhận cả hai, xem bước 4.

## 2. Phạm vi

- **Làm:** các bước ở mục 3, trong `suite/` (orders Core/App/Tests, `suite/Shopee.Core` HubClient, `suite/Shopee.Suite` hook + màn
  Cài đặt, `extensions/shopee-orders`).
- **Không làm:** sửa Hub server; sửa `workspace/` (kể cả seller-sync và app Product Man); gắn video / hiển thị / xoá SP; nạp Product
  Man vào vòng check đơn; lệnh từ Hub; merge nhánh `feat/orders-product-count`; commit, phát hành, deploy, build ra
  `suite/artifacts` (user đang chạy app ở đó).

## 3. Các bước thực hiện

### B1. Extension `shopee-orders`
1. Chép **nguyên byte** `sync-core.js` thành `extensions/shopee-orders/shared/seller-sync-core.js` (chú thích nguồn để ở file khác,
   không chèn vào bản chép). Test node + test xUnit so byte với bản `workspace/`; không thấy `workspace/` thì bỏ qua có ghi lý do.
2. `flow-product-sync.js`: lệnh `{action:"syncProducts", token, maxMs}`:
   - Tab = `orderTabIdStrict()`; null → trả kết quả lỗi `mat-tab`. URL tab phải ở `https://banhang.shopee.vn/` và không phải
     trang verify/login → không thì trả lỗi tương ứng (`captcha` / `ngoai-seller`). KHÔNG điều hướng, KHÔNG bấm, KHÔNG gắn debugger.
   - `chrome.cookies` đọc `SPC_CDS`, `SPC_U`.
   - `chrome.scripting.executeScript` world **ISOLATED**: nạp file `shared/seller-sync-core.js`, rồi chạy một func tự chứa gọi
     `core.runSync` với `fetchJson` chỉ cho GET đúng origin, mỗi request hạn 30 giây, cả lượt hạn `maxMs` (quá thì abort request
     đang chạy và không gọi thêm). Không hàm ghi nào của core được gọi.
   - Trả về `{action:"pageData", kind:"productSync", token, data:<json>}`, `data = {ok, snapshot?, error?, loai?}` với `loai` ∈
     `429 | 403 | captcha | dang-nhap | qua-gio | mat-tab | ngoai-seller | doc-thieu | khac`. HTTP 401 hoặc bị chuyển sang trang
     login → `dang-nhap`. Phân loại đặt trong hàm thuần có test. Mọi ngoại lệ đều thành gói này, KHÔNG gửi `error`.
   - Snapshot lớn (shop vài nghìn SP): chia nhiều gói `kind:"productSyncPart"` (token, seq, total, tối đa 500 SP/gói) rồi gói chốt
     `productSync` không kèm items. C# ráp đủ seq mới nhận; thiếu → lỗi `doc-thieu`.
   - Gói `progress` mỗi ~10 trang để nhật ký không im lặng.
   - Lệnh `{action:"cancelSyncProducts", token}`: huỷ lượt đúng token (C# gửi khi hết giờ / huỷ). Không trả lời gì.
   - Đăng ký hai lệnh trong `background.js` `handleCommand`. Lệnh chạy lâu không được chặn nhận `cancelSyncProducts`, `ping`.

### B2. Core: kênh + runner
1. `OrdersBridgeChannel`: `ArmProductSync(token)`, ráp phần, `ChoChang.ProductSync` = **6 phút**; `maxMs` gửi xuống = **5 phút**
   (hằng có tên, test khoá `maxMs < hạn chặng`).
2. `ShopFlowRunner.DongBoSanPhamAsync(shopLogin, shopName, ct)`, gọi ở cuối `RunShopOrdersAsync` (sau khối trả hàng):
   - Bỏ bước khi: callback null (đường "Chạy thử"), nhãn rỗng, `CaptchaSeen`, thân shop chưa chạy trọn, hoặc callback "tới hạn?" trả không.
   - Hỏi App `duocDongBo(shopLogin)` → quyết định (xem B3). Được thì gửi lệnh, chờ, rồi gọi App `luuAnhChup(…)`.
   - Hết giờ / lỗi cầu nối: gửi `cancelSyncProducts` best-effort, log, KHÔNG ném (trừ `OperationCanceledException` của `ct`).
   - `finally` trả `CaptchaSeen` về như trước bước, cùng khuôn khối trả hàng.
   - Lỗi ở bước này không được làm shop thành "hỏng", không vào hàng đợi thử lại, không đổi `OrdersBridgeRunResult`.
   - Thêm chốt: chỉ chạy khi `RunShopOrdersAsync` đã qua hết phần chính. Đừng đặt trong `ThanShopAsync` (3 nhánh return sớm).
3. `OrdersBridgeSession`: hai callback mới nối thẳng xuống runner (tham số tuỳ chọn cuối, mặc định null ⇒ hành vi cũ y nguyên).

### B3. App: luật tới hạn, lưu, đẩy Hub
1. DB `account_shops` thêm cột (EnsureColumn): `sp_sync_at` (lần đồng bộ ĐƯỢC gần nhất, UTC), `sp_sync_thu_at` (lần thử gần nhất),
   `sp_sync_loi`, `sp_shop_id` (shop_id Shopee đã xác minh qua đường này), `sp_yeu_cau` (mã yêu cầu của nút, null = không có),
   `sp_yeu_cau_lan` (số lần đã thử cho yêu cầu đó), `sp_da_tu_ghep` (đã tự ghép một lần). Các hàm ghi cột khác của bảng không
   được làm mất các cột này (kiểm `UpsertShops` và mọi chỗ DELETE/REPLACE trên bảng).
2. Cài đặt (bền qua `SettingsRepository`): `sp_sync_ngay` = số ngày, mặc định **14**, kẹp 1–90, và `sp_sync_tu_dong` bật/tắt, mặc định **bật**.
3. Hàm thuần `LichDongBoSp.QuyetDinh(...)` + test ma trận:
   - Có `sp_yeu_cau` → chạy, KỂ CẢ khi tự động đang tắt, không tính trần mỗi vòng. Thử quá **3 lần** thì bỏ yêu cầu, giữ `sp_sync_loi`.
   - Không có yêu cầu: tự động tắt → không. `sp_sync_at` còn trong N ngày → không. Lần thử gần nhất < **24 giờ** → không.
     Đã đủ **2 shop tự động trong vòng này** (`TranTuDongMoiVong`) → không (để vòng sau; lần đầu nâng cấp không dồn 16 shop một vòng).
   - Đồng hồ lùi (mốc ở tương lai) → coi như tới hạn.
   - Cờ "tắt cho hết vòng" (bật khi gặp 429 / 403 / captcha / đăng nhập) → không, kể cả yêu cầu; yêu cầu giữ lại, không tính lần thử cho
     các shop bị bỏ qua vì cờ.
   - Hub chưa nối → không chạy, không tính lần thử.
4. Trước khi chạy TỰ ĐỘNG với shop đã biết `sp_shop_id`: hỏi Hub danh sách seller shop (nhớ theo vòng, một lần gọi); `lastSyncAt` còn
   trong N ngày (máy khác hoặc bấm tay đã đồng bộ) → ghi `sp_sync_at` = mốc đó, bỏ qua, không đụng Shopee. Vẫn chạy bước tự ghép.
5. Hàm thuần `XacMinhShop(...)` trước khi đẩy. Từ chối (không đẩy gì, ghi lỗi nói rõ cả hai bên) khi:
   - `snapshot.shopId` khác `account_shops.shop_id` đã lưu (vào thẳng), hoặc khác `sp_shop_id` đã lưu;
   - `snapshot.shopId` đã là `sp_shop_id` của dòng shop KHÁC cùng tài khoản;
   - chưa có `sp_shop_id` và `shop_info.name` không khớp: khớp = bằng `shop_login`, hoặc bằng `shop_name` khi `shop_name` đó là DUY NHẤT trong
     tài khoản (so bỏ hoa thường, khoảng trắng đầu/cuối và lặp). Kiểu vào thẳng đã có `shop_id` trùng thì không cần tên.
6. Hook `AppServices.DaySanPhamLenHub` / `LaySellerShopsTuHub` / `TuGhepShopCheckDon` (shell Suite rót). Core/App dùng record riêng, không
   ref `Shopee.Core`. Đẩy phần lần lượt, phần lỗi thì dừng, KHÔNG gửi phần cuối; chỉ coi là được khi phản hồi phần cuối `finalized == true`.
   Đẩy Hub chạy trong bước (đồng bộ, hạn tổng 3 phút), không giữ tab lâu hơn. Đẩy lỗi: ghi `sp_sync_loi`, không ghi `sp_sync_at`.
7. Đẩy được: ghi `sp_sync_at`, `sp_shop_id`, xoá `sp_sync_loi`; xoá `sp_yeu_cau` **chỉ khi vẫn bằng mã đã đọc lúc bắt đầu** (user bấm lại
   giữa lượt thì yêu cầu mới còn nguyên).
8. **Tự ghép** (hàm thuần `QuyetDinhTuGhep` + test ma trận), chạy sau khi đẩy được hoặc sau nhánh bỏ qua ở mục 4:
   - Đọc TƯƠI danh sách seller shop và orders-shops. Seller shop này đã có `ordersShopId` → thôi. `sp_da_tu_ghep` đã bật → thôi (user đã bỏ
     ghép thì không ghép lại).
   - Ứng viên = dòng orders-shops có `username` bằng `shop_login` (bỏ hoa thường, trim). Khác đúng 1 → thôi, log.
   - Ứng viên đang được seller shop khác ghép → thôi, log.
   - Còn lại: PUT ghép, bật `sp_da_tu_ghep`, log `Đã tự ghép "<shop>" với shop check đơn trên Hub`. Ghép lỗi chỉ log, không làm lượt đồng bộ
     thành lỗi; lần sau thử lại.
   - Shop chưa có dòng trên Hub (báo danh chạy nền chưa xong) → chưa ghép, lần sau thử lại. Vì nhánh mục 4 chỉ chạy khi tới hạn, thêm: shop đã
     đồng bộ mà chưa ghép và chưa `sp_da_tu_ghep` thì được thử ghép lại ở vòng sau, **tối đa một lần mỗi 24 giờ**, không đụng Shopee.

### B4. Giao diện
1. Tab **Shops** của màn tài khoản: nút **"Đồng bộ SP ngay"** cạnh "Mở list shop". Bấm: đặt `sp_yeu_cau` = mã mới, `sp_yeu_cau_lan` = 0 cho MỌI shop của
   tài khoản đang xem, rồi báo `Đã đặt N shop — sẽ đồng bộ SP khi check đơn tới lượt từng shop` (shop đã check xong trong vòng này thì ở vòng sau;
   phiên chưa chạy thì khi bấm Chạy). Bấm lần hai không nhân đôi. Chưa có shop / Hub chưa nối → báo rõ, không đặt. Tooltip nói đúng các ý này. Nút
   không được khởi động hay ngắt phiên.
2. Lưới Shops thêm cột **"Đồng bộ SP"**: `đang đồng bộ…` / `chờ lượt` / `dd/MM HH:mm` / `lỗi` (tooltip là lý do) / `—`. Tự cập nhật khi bước chạy.
3. Cài đặt, nhóm đơn hàng (`UnifiedSettingsView.xaml`, cạnh "Chu kỳ theo dõi đơn"): ô tick "Tự đồng bộ SP sau khi check đơn" + ô số ngày, lưu cùng nút
   Lưu sẵn có.

### Vòng sửa 1 (sau phản biện 2026-12-01, phiên chính chốt; chỗ nào khác mục 3 thì theo mục này)

- **S1 (N1).** "Quên shop đã lưu" (`XoaShopIdCuaTaiKhoan`) xoá luôn MỌI cột `sp_*` của tài khoản, kể cả dòng có `shop_id` null mà `sp_*` khác null, và câu báo
  sau khi quên nhắc: shop cũ đã ghép trong Product Man thì vào đó "Bỏ ghép". Không tự gỡ ghép trên Hub. **Tự ghép chỉ khi `shop_info.name` của lượt đọc bằng
  `shop_login` (hoặc bằng `shop_name` duy nhất trong tài khoản), áp cho CẢ kiểu vào thẳng.** Lưu kết quả vào cột mới `sp_ten_khop` để nhánh "thử ghép lại" và nhánh
  "Hub đã đồng bộ" dùng; chưa khớp tên → không ghép, log "ghép tay trong Product Man". Kiểu vào thẳng không khớp tên vẫn được ĐẨY (shop_id trùng là đủ).
- **S2 (V1).** Đọc tươi thấy đã có ghép → bật `sp_da_tu_ghep` luôn (kể cả do user ghép tay), để user bỏ ghép thì máy này không ghép lại. PUT lỗi/hết giờ (không rõ Hub
  đã lưu chưa) → đọc lại danh sách một lần; thấy đã ghép thì bật cờ. Ca nhiều máy cần Hub nhớ: KHÔNG làm, ghi lại.
- **S3 (V2).** Chốt chống ảnh chụp hỏng xét riêng **SP đang bán (live)**, theo `Counts["live"]` trên Hub (`SellerShopTrenHub` mang số theo trạng thái): Hub đang giữ
  live ≥ 1 mà ảnh live = 0 → từ chối; Hub giữ live ≥ 10 mà ảnh live < 50% → từ chối. Không biết số trên Hub → không đẩy. Bản nháp KHÔNG xét (tụt về 0 là bình thường sau khi
  đăng/xoá nháp). Câu lỗi nói hai con số và hướng dẫn "đúng là đã xoá bớt thì bấm Đồng bộ SP của extension Product Man". Áp cho cả tự động lẫn nút. Thay luật "0 SP".
- **S4 (V3).** Hỏi Hub TRƯỚC khi đụng Shopee ở MỌI lượt chạy (cả nút, cả shop chưa có `sp_shop_id`), nhớ theo vòng, hạn 15 giây. Lỗi → bật cờ tắt-hết-vòng, không
  tính lần thử, không báo lỗi shop. Đẩy Hub lỗi do mạng/5xx/401/403/408/429/hết giờ → bật cờ tắt-hết-vòng và **hoàn** lần thử (cả `sp_yeu_cau_lan` lẫn `sp_sync_thu_at`);
  lỗi 4xx khác (Hub từ chối riêng dữ liệu shop) → tính là lỗi của shop. `KetQuaDayPhanSp` phân biệt hai loại. Thêm **ngân sách mỗi vòng `NganSachMoiVong` = 30 phút** cho toàn bước
  (cả nút): đã dùng hết thì các shop sau để vòng sau, yêu cầu giữ nguyên, không tính lần thử. `HanHoi` (callback "được không") 45 giây, `HanGoiApp` lưu giữ 4 phút.
- **S5 (V4).** Đọc hai pha: lệnh nhẹ `readSyncShop {token}` (chỉ `shop_info`, hạn 30 giây, trả `pageData kind:"productShop"` có token, không bao giờ `error`) → App xác minh (`XacMinhShop`)
  → được mới gửi `syncProducts {token, expectShopId}`; extension so `shop_info` đầu lượt với `expectShopId`, khác thì dừng loại `khac-shop`. Sau khi đọc trọn vẫn xác minh lại lần nữa. Lỗi
  lặp lại giãn dần: cột mới `sp_sync_lan_loi`; khoảng chờ tự động = 24 giờ × 2^(số lỗi liên tiếp − 1), trần N ngày; được thì về 0. Nút bỏ qua khoảng chờ này (vẫn trần 3 lần).
- **S6 (V5).** Người dùng Dừng giữa bước: gọi callback báo huỷ (không phụ thuộc `ct` đã huỷ): hạ cờ "đang đồng bộ…", hoàn lần thử (`sp_yeu_cau_lan`, `sp_sync_thu_at` về giá trị trước lượt,
  trần vòng trừ lại), không ghi lỗi. Cũng áp khi runner bỏ callback lưu do quá hạn: cờ UI phải hạ.
- **S7 (V6).** `fetchJson`: `redirect:"manual"`; `opaqueredirect` hoặc 3xx → `dang-nhap`. HTTP 418 hoặc JSON có `error` khác 0 (số) → loại mới `chan-bot`. `code` khác 0 kèm chữ login / not logged in
  → `dang-nhap`. Các loại tắt vòng: `429, 403, captcha, dang-nhap, chan-bot, khac, qua-gio`. Không tắt vòng: `mat-tab, ngoai-seller, doc-thieu, khac-shop`. Không sửa core (bản chép nguyên byte):
  phân biệt nằm ở `fetchJson` và hàm phân loại. Gặp `chan-bot`/`dang-nhap` thì abort ngay, không để core thử cỡ trang khác.
- **S8 (V7).** Test mới: (a) `AccountSession` vòng nền thật qua `DungPhienChoTest`, hai vòng: bước có chạy, cờ tắt và trần là CỦA TỪNG VÒNG; bỏ nối dây (`duocDongBoSp: null`) thì đỏ; (b) hạ cờ UI sau thành công / lỗi / huỷ;
  (c) bốn hook ở `OrdersModuleHost` + `ToSellerShopItem` qua Hub giả loopback, đối chiếu JSON với dạng `hub-client.js` gửi.
- **S9 (NHẸ).** H1: `GhiSpSyncAtTuHub` xoá `sp_sync_loi`, đưa `sp_sync_lan_loi` về 0. H2: đổi tài khoản thì xoá thông báo nút. H3: nút chỉ đặt cho shop của lần đọc danh sách gần nhất; không xác định được thì đặt cho mọi dòng nhưng
  cột hiện "chờ lượt" kèm ngày đặt, yêu cầu quá 30 ngày tự bỏ. H4: `PhanTich` không ném với chuỗi hỏng. H5: gửi JSON bằng encoder nới ở `SyncSellerShopAsync`. H6: `catch (OperationCanceledException)` ở hai chỗ phải kèm
  `when (ct.IsCancellationRequested)`.
- **Không sửa, ghi sổ:** H7 (service worker chết giữa lượt thì lệnh huỷ vô tác dụng; trang tự dừng sau 5 phút), H8 (đổi Hub), hạn rút còn 90 giây khi cầu nối đứt rồi nối lại ngay.

### Vòng sửa 2 (sau phản biện lại 2026-12-01, vòng CUỐI; chỗ nào khác vòng 1 thì theo mục này)

- **T1 (A, NẶNG).** Nguyên tắc: **đã đọc trọn SP từ Shopee thì KHÔNG BAO GIỜ hoàn vì lỗi đẩy.** Mọi lỗi sau khi đọc trọn (đẩy Hub: mạng, 5xx, 401/403/404/408/429, hết giờ, ngoại lệ bất kỳ, Hub không chốt)
  đóng bằng lỗi shop: giữ `sp_sync_thu_at`, `sp_sync_lan_loi`+1 (giãn dần), `sp_yeu_cau_lan` đã trừ thì giữ (trần 3). Lỗi đường truyền VẪN tắt vòng. Hoàn chỉ còn cho: hỏng TRƯỚC khi đụng Shopee, và người dùng huỷ (T3).
  Ngoại lệ dữ liệu (`JsonException`, `NotSupportedException`, `InvalidOperationException`, `ArgumentException`) ở hook và ở `DayHubAsync` là lỗi riêng shop, không tắt vòng. `PhanTich` gặp `variations` không serialize được (surrogate lẻ) thì bỏ
  `variations` của riêng SP đó; tên/SKU có surrogate lẻ thì thay bằng U+FFFD, không làm hỏng cả shop. Test mô phỏng nhiều vòng: 6 shop, `s1` đẩy luôn lỗi 500: tự động 30 ngày thì `s2`..`s6` đều được đồng bộ và số lần đọc trọn `s1` bị chặn
  bởi khoảng giãn dần; bấm nút thì `s1` đọc tối đa 3 lần rồi các shop sau được chạy.
- **T2 (C).** Nhánh thử ghép lại không chạy khi vòng đã tắt hoặc hết ngân sách; thời gian của nó tính vào ngân sách. Hỏi Hub hỏng trong bất kỳ nhánh ghép nào thì tắt vòng. Test 16 shop Hub treo: tối đa 1 lượt hỏi (kèm 1 lần đọc lại).
- **T3 (D).** Hoàn khi huỷ CHỈ khi người dùng/khung khác thật sự huỷ (`ct` đã huỷ). Runner bỏ callback vì quá hạn hoặc lỗi lạ thì App đóng bằng lỗi shop. Callback huỷ mang cờ phân biệt. Kết quả lưu về muộn sau khi đóng vẫn không ghi đè. Test cả hai.
- **T4 (V7).** Test đỏ khi `huyDongBoSp: null` ở `AccountSession` (vòng nền thật, Dừng giữa lượt: cờ UI hạ, lần thử hoàn).
- **T5 (B).** Giữ luật an toàn: vào thẳng chỉ tự ghép khi `shop_info.name` bằng nhãn đăng nhập. Nhưng KHÔNG được im lặng: shop đã đồng bộ, chưa ghép, tên không khớp thì cột Đồng bộ SP hiện thêm "chưa ghép" và tooltip nói tên Shopee trả về,
  tên đang so, cách ghép tay trong Product Man. Lưu tên đọc được vào cột mới `sp_shop_ten`; xoá cùng các cột `sp_*`. Hub báo đã ghép thì hết hiện.
- **T6 (E).** Shop đang có `sp_sync_loi` và không có yêu cầu nút: đối chiếu Hub TRƯỚC khoảng chờ (dùng danh sách của vòng; chưa có thì hỏi một lần/vòng). Hub đã có lượt mới hơn `sp_sync_thu_at` và trong N ngày thì ghi nhận, xoá lỗi.
- **T7 (F).** `LayShopLanDocGanNhat` chỉ xét dòng có `sort_order` khác null, không để dòng do `SetReturnCount`/`BatDauThu` chèn làm lệch.
- **T8 (G).** Loại `khac` và `qua-gio` là lỗi của riêng shop; chỉ tắt vòng khi HAI shop liên tiếp trong vòng gặp. Các loại `429, 403, captcha, dang-nhap, chan-bot` vẫn tắt vòng ngay.
- **T9 (NHẸ).** `error` là số khác 0 chỉ là `chan-bot` khi `code` không phải số 0. Sửa chú thích sai hạn pha 1 và cref hỏng `NenTuChoiAnhChupRong`. "Quên shop" dọn `sp_*` kể cả khi tài khoản không có `shop_id` (bỏ thoát sớm ở `AccountsViewModel.Form.cs`),
  câu nhắc "Bỏ ghép" hiện trên UI. Bốn test pha 1 của runner rút `HanChoDongBoSp` để đỏ nhanh. Chỉ sửa trong phạm vi đồng bộ SP.
- **Không sửa, ghi sổ:** H6 không có test khoá; kiểm live sau trang 1; ca nhiều máy; biên 60 phút của KM khi vòng dài thêm.

### Vòng sửa 3 (user yêu cầu 2026-12-01: sửa 5 lỗi nhẹ P-20261201-3; chỗ nào khác vòng 2 thì theo mục này)

- **U1.** Lượt mở muộn phải luôn có người đóng. App: ngay trước `BatDauThuDongBoSp` kiểm `ct` đã huỷ thì ném, không mở. Runner: giữ task của `duoc`; nếu bước hỏi kết thúc mà runner KHÔNG nhận được kết quả (huỷ, quá hạn, ném) thì khi task đó xong
  (đã xong hoặc xong sau) với `true` phải gọi `huyDongBoSp(shop, cờ)`, cờ = `ct` đã huỷ tại lúc runner bỏ. Task đã xong sẵn thì gọi và chờ trong `finally`; chưa xong thì gắn continuation, không chờ, không để exception rơi. Không được gọi huỷ khi task trả `false`/ném,
  không được gọi hai lần với đường `luotMo`. Test: huỷ đúng khe (duoc trả true rồi mới thấy ct huỷ), duoc xong muộn sau khi runner bỏ vì quá hạn, và stress nhiều lần trên App thật: 0 lượt mồ côi, cờ UI hạ, lần thử hoàn khi người dùng huỷ.
- **U2.** Đồng bộ thành công mà tên không khớp: danh sách seller shop của vòng báo `OrdersShopId` khác null thì `DatDaTuGhep` ngay (không hỏi Hub thêm), cột không hiện "chưa ghép".
- **U3.** "Chưa ghép" = đã đồng bộ (`SpSyncAt`, `SpShopId` khác null) và `SpDaTuGhep = false`, BẤT KỂ `SpTenKhop`. Tooltip theo lý do: tên không khớp thì như cũ; tên khớp thì nói chưa ghép được (Hub chưa có shop check đơn này, trùng nhiều dòng, hoặc shop khác đang giữ),
  app tự thử lại mỗi 24 giờ hoặc ghép tay trong Product Man. Nhánh đối chiếu Hub (`canXemGhep`) bỏ điều kiện `!SpTenKhop` để ghép tay xong thì hết hiện. Vẫn tối đa một lần hỏi danh sách mỗi vòng. Thứ tự hiện (đang chạy › chờ lượt › lỗi › ngày) giữ nguyên.
- **U4.** Bộ đếm lỗi lặp: `mat-tab`, `ngoai-seller`, `doc-thieu` GIỮ NGUYÊN bộ đếm (không tăng, không về 0). Về 0 khi Shopee trả lời bình thường: thành công, `khac-shop`, xác minh từ chối, chốt live từ chối, lỗi đẩy Hub. `HuyAsync(false)` (runner bỏ) thì +1, đủ hai thì tắt vòng;
  `HuyAsync(true)` không đụng bộ đếm. Test ma trận xen kẽ.
- **U5.** Sửa chú thích sai: nhánh `!xm.Xong` ở runner, hạn ghép ở `SauThanhCongAsync` (tab vẫn bị giữ trong lúc ghép, nằm trong hạn callback 4 phút).
- **U6 (nợ T9).** `S6_XacMinhQuaHan_GoiHuy_KhongDocTron` rút `HanChoDongBoSp` để khi pha 1 hỏng thì đỏ nhanh.
- Không mở rộng thêm: các mục P-20261201-4/5/6 và `GuongLatCatQuaHookTests` KHÔNG làm.

## 4. Tiêu chí nghiệm thu

`dotnet` dùng bản ở `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe` (bản trong PATH không có SDK).

- [ ] Build `suite/ShopeeSuite.sln` Debug: 0 error, 0 warning.
- [ ] `node --test "extensions/shopee-orders/tests/*.test.mjs"` xanh, có test mới cho `flow-product-sync` (đủ, chia phần, 429, 403, captcha, quá giờ, huỷ, mất tab,
      không bao giờ gửi `error`, không gọi POST).
- [ ] `dotnet test` `XuLyDonShopee.Tests` loại `FlashGoiKheNghiTests` + `FlashLichTuDongTests`: không đỏ thêm so với baseline (baseline đỏ sẵn
      `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`). Dùng `--blame-hang-timeout`; không để testhost sót.
- [ ] `Shopee.Suite.Tests` và `Shopee.Core.Tests` (suite) không đỏ thêm.
- [ ] Test rig vòng thật (`BridgeTestRig`): bước đồng bộ chạy SAU trả hàng và TRƯỚC `closeShopTab`; mọi kết cục lỗi / hết giờ → shop vẫn "xong", shop kế chạy;
      gói muộn của shop trước không lọt sang shop sau; 429 ở shop 1 → shop 2 không gửi `syncProducts`.
- [ ] Không callback ⇒ chuỗi lệnh gửi xuống extension y như trước.
- [ ] Test ma trận: `LichDongBoSp`, `XacMinhShop`, `QuyetDinhTuGhep`; đẩy Hub: phần giữa lỗi → không gửi phần cuối, `sp_sync_at` không đổi.
- [ ] Test: bấm nút giữa lúc đang đồng bộ → yêu cầu mới không bị xoá; `UpsertShops` không làm mất cột mới.
- [ ] Thử phá (đổi code → test đỏ → khôi phục) ít nhất: bỏ lọc token, bỏ kiểm `finalized`, bỏ so `sp_yeu_cau`, bỏ kiểm "đã ghép".
- [ ] `git status`: không file nào ngoài `suite/` đổi; không đụng `suite/artifacts`.

## 5. Rủi ro & lưu ý

- Ghép nhầm shop / đẩy SP vào nhầm shop là hỏng nặng nhất (Hub sẽ đánh dấu SP thật là "không còn", và bộ lọc SP ế xoá nhầm hàng). Không chắc thì không đẩy, không ghép.
- Đường đơn hàng là chính: bước này không được kéo dài vòng khi Hub treo, không được làm mất tín hiệu captcha / địa chỉ.
- User đang chạy `suite/artifacts/ShopeeCheckDon` và cổng 47821: test không được dùng cổng thật, không phóng Brave, không kill process `ShopeeSuite` / Brave.
- Chưa thử được trên shop thật: tài khoản phụ có đọc được danh sách SP không, `shop_info.name` là gì. Log phải in cả `shop_id` và tên đọc được để lần chạy đầu biết.

---

## Báo cáo thực thi

- 2026-12-01: code xong, qua 2 vòng sửa (S1–S9, T1–T9).
- Nghiệm thu cuối: mục 4 đạt 10/10; T1–T8 đạt, T9 đạt một phần (một test pha 1 chưa rút hạn).
- Số test: build 0/0; orders 2925/2926 + 1 bài `Loai=Dai`; Suite 108/109 (loại `GuongLatCatQuaHookTests`); Core 465 + 4 skip; node 64/64. Hai test đỏ đều đỏ ở HEAD 92a6885.
- Phản biện cuối: không còn lỗi NẶNG/VỪA; 5 lỗi nhẹ ghi sổ P-20261201-3, giới hạn ghi P-20261201-4.
- Chưa kiểm: Shopee, Hub, Brave thật; tài khoản phụ có đọc được danh sách SP không; `shop_info.name` thật của tài khoản phụ.
- Vòng sửa 3 (U1–U6, 5 lỗi nhẹ): nghiệm thu mục 4 đạt 10/10, U2–U6 đạt, U1 đạt phần code, phần test đạt một phần (test stress không bắt được lỗi cũ, các test xác định thì bắt được).
  Build 0/0; orders 2958/2959 + 1 bài `Loai=Dai`; Suite 108/109 (loại `GuongLatCatQuaHookTests`); Core 465 + 4 skip; node 64/64; hai test đỏ là baseline.
  Phản biện: 5 lỗi nhẹ hết, khe Dừng lúc mở lượt 121/400 → 0/400; 4 lỗi nhẹ mới ghi P-20261201-7.
