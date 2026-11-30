# Plan: Thêm kiểu tài khoản "Vào thẳng banhang" cho app check đơn

- **Ngày:** 2026-11-27
- **Trạng thái:** xong code + nghiệm thu + phản biện (4 đợt), chờ user chạy thử trên tài khoản thật
- **Người lập:** phiên chính · **Người thực thi:** `opus-dev` → nghiệm thu `nghiem-thu` → phản biện `phan-bien`

## 1. Bối cảnh & mục tiêu

App check đơn (`orders/`, module XuLyDonShopee) hiện CHỈ có một lối vào: mở `subaccount.shopee.com/account`
(Nền tảng tài khoản phụ) → extension bấm "Kênh Người bán" → `banhang.shopee.vn/portal/shop` (trang chọn shop,
bảng `tr[data-row-key]`) → lặp từng shop bằng "Chi tiết" (mở tab shop) → đọc/xử đơn → đóng tab về picker.

User muốn thêm lối thứ hai cho các tài khoản là **shop riêng (tài khoản chính)**:

- App mở Brave (hồ sơ riêng của tài khoản, kèm extension) thẳng vào `https://banhang.shopee.vn/` rồi **ĐỨNG
  CHỜ**. **User TỰ đăng nhập** (mật khẩu, mã xác minh, captcha — app KHÔNG điền gì, KHÔNG mở Hotmail, KHÔNG
  dùng Playwright).
- Đăng nhập xong thì trang đó **đã là trang của shop** (tương đương trang mở ra sau khi bấm "Chi tiết" bên
  subacc) — KHÔNG có trang chọn shop.
- App tự phát hiện đã vào được, đọc `shop_id` + tên shop, **đồng bộ làm shop duy nhất** của tài khoản đó trong
  app, rồi **chạy check đơn bình thường** trên shop đó (đọc đơn, địa chỉ lấy hàng, chuẩn bị hàng, in phiếu,
  check đơn trả hàng, lưu DB/GSheet/Hub — y như một shop subacc).
- Các lần sau cookie nằm trong hồ sơ Brave → vào thẳng. Shopee đẩy ra trang đăng nhập thì lại đứng chờ user.

Đã chốt với user: làm CHUNG trong app check đơn (không tách app). Tài khoản cũ mặc định subacc, chạy y như cũ.

### Hiện trạng code (đã khảo sát, số dòng tại thời điểm lập plan)

- Model `orders/XuLyDonShopee.Core/Models/Account.cs`; bảng `accounts` ở `Data/Database.cs:66-82`, migration kiểu
  `EnsureColumn` (`Database.cs:~259-326`, helper `:561`). Repo `Data/AccountRepository.cs` (SELECT `:20,:34`,
  INSERT `:50`, UPDATE `:69-74`, `BindWritableFields :146`, `Map` đọc THEO VỊ TRÍ `:160-176`).
  Chưa có khái niệm kiểu đăng nhập.
- Mọi luồng đi qua `OrdersBridgeSession.LoginAndReachPickerAsync` (`Core/Services/OrdersBridgeSession.cs:2214`):
  thử bản sạch `SsoVePickerAsync` (`:2078`, phóng tại `ShopeeLoginService.SubaccountAccountUrl` `:2083`) →
  `SsoQuaCauNoiAsync` (`:2112`: chờ `ready` → gửi `gotoSellerCentre` → chờ chặng `AtSeller`) → hỏng thì
  Playwright `TryLoginSubaccountAsync` rồi thử bản sạch lần nữa.
- `OrdersLoginParams` khai ở `OrdersBridgeSession.cs:55`; dựng ở `App/Services/AccountSession.cs:498` (vòng chạy
  liên tục `RunBridgeContinuousAsync :464`) và `App/ViewModels/AccountsViewModel.Phien.cs:~3504, ~3818`.
- Danh sách shop: `DocDanhSachShopAsync` (`:2190`, gửi `readShopList`) → `ParseShopListJson`
  (`LoginParsers.cs:67-94`, bỏ dòng thiếu `rowKey`) → `ShopListItem(ShopId, ShopName, LoginName)`
  (`Services/ShopListItem.cs:9`). Callback `onShopListRead` (`AccountSession.cs:518`) lưu `account_shops`
  (khoá `(account_id, shop_login)`, `ResultsRepository.cs:74`).
- Vòng mọi shop `RunAllShopsAsync` (`:2340`): `openShopDetail` (`:2503`) → `readToShip` → `_flow.RunShopOrdersAsync`
  → `_flow.DongTabShopAsync` (`ShopFlowRunner.cs:~1136`, gửi `closeShopTab` `:1158`) phải trả `KetQuaVePicker.VeDuoc`.
- Extension `suite/extensions/shopee-orders/`: `flow-shop.js` — `gotoSellerCentre :79`, `ensureShopPicker :166`,
  `doReadShopList :188`, `openShopDetail :239`, `doCloseShopTab :56`, `donTabShopMoCoi :37`; switch lệnh ở
  `background.js:62-116`; `ctx.shopTabId` lưu bền qua `nhoTabShop` (SW MV3 chết/dựng lại liên tục). `core.js:157`
  đã ghi rằng tab shop có thể TRÙNG tab list. Manifest đã có `banhang.shopee.vn` (không cần sửa).
- Cách đọc shop đáng tin: extension `workspace/extensions/shopee-seller-sync/sync-core.js:13-70,160-166` gọi
  `GET https://banhang.shopee.vn/api/selleraccount/shop_info/?SPC_CDS=<cookie SPC_CDS>&SPC_CDS_VER=2`,
  `checkOk` (code 0) rồi lấy `data.shop_id` + `data.name`. Chép CÁCH gọi này (không tham chiếu chéo project).

## 2. Phạm vi

- **Làm:**
  - Kiểu đăng nhập cho tài khoản: `Subaccount` (mặc định) | `VaoThang` — cột DB, model, repo, form tài khoản.
  - Luồng vào thẳng: phóng Brave tại `https://banhang.shopee.vn/`, chờ user tự đăng nhập (hạn dài, có tên), phát
    hiện vào xong bằng `shop_info`, KHÔNG fallback Playwright.
  - Chế độ "1 shop" cho vòng check đơn (`RunAllShopsAsync` + vòng chạy liên tục): danh sách shop = 1 shop từ
    `shop_info`; "mở shop" = dùng luôn tab đang đứng; "đóng tab shop" = về `https://banhang.shopee.vn/`.
  - Lưu `shop_id` của shop vào app (cột mới `account_shops.shop_id`, chỉ điền cho tài khoản vào thẳng).
  - Đổi kiểu đăng nhập của một tài khoản đã có → dọn hồ sơ Brave của tài khoản đó (tránh cookie subacc kéo vào
    shop sticky sai).
- **Không làm:**
  - Tự điền mật khẩu / mở Hotmail / Playwright cho kiểu vào thẳng.
  - KM / Combo / Flash Sale / các nút "dò DOM" cho tài khoản vào thẳng — chặn ở cửa vào với câu báo rõ
    ("Tài khoản vào thẳng banhang chưa hỗ trợ <tính năng>"), KHÔNG để chạy rồi gãy giữa chừng.
  - Sửa Hub server, kéo danh bạ Hub (tài khoản kéo từ Hub mặc định `Subaccount`, giữ nguyên).
  - Điền `shop_id` cho shop subacc (rowKey picker chưa chắc là shop_id thật — để ngoài phạm vi).
  - Đụng các file đang dở ngoài `suite/orders/` và `suite/extensions/shopee-orders/` (nhánh đang có nhiều thay
    đổi chưa commit của việc khác — KHÔNG sửa, KHÔNG commit).

## 3. Các bước thực hiện

1. **Model + DB.**
   - `enum KieuDangNhap { Subaccount = 0, VaoThang = 1 }` (Models/Enums.cs). `Account.KieuDangNhap` mặc định
     `Subaccount`.
   - `accounts.login_type TEXT NOT NULL DEFAULT 'subaccount'` qua `EnsureColumn`; giá trị lưu `'subaccount'` /
     `'vao_thang'`; đọc giá trị lạ → `Subaccount` (hàm thuần, có test).
   - Sửa đủ 6 chỗ của `AccountRepository` (cẩn thận `Map` đọc theo vị trí — thêm cột CUỐI danh sách SELECT).
   - `account_shops.shop_id TEXT` (nullable) qua `EnsureColumn`; ghi khi lưu danh sách shop của tài khoản vào thẳng.
2. **Form tài khoản** (`AccountsView.xaml` thẻ "THÔNG TIN ĐĂNG NHẬP" + `AccountsViewModel.Form.cs`).
   - Chọn kiểu đăng nhập (ComboBox hoặc 2 radio) ở đầu thẻ. `LoadIntoForm`/`ClearForm`/`Save` đủ.
   - Kiểu `VaoThang`: **mật khẩu KHÔNG bắt buộc** (user tự đăng nhập); tên đăng nhập vẫn bắt buộc + duy nhất (là
     nhãn shop). Kiểu `Subaccount` giữ nguyên luật cũ.
   - Lưu tài khoản ĐÃ CÓ mà đổi kiểu: nếu phiên của tài khoản đó đang chạy → từ chối lưu, báo "Dừng phiên trước
     khi đổi kiểu đăng nhập". Không chạy → lưu rồi dọn hồ sơ `BrowserProfilePaths.ForAccount(id)` bằng
     `ProfileJanitor.TryResetDirectory` (dọn hỏng thì báo ra UI, không nuốt im).
   - Lưới tài khoản hiện kiểu đăng nhập (cột hoặc nhãn nhỏ) để user phân biệt.
3. **Truyền kiểu đăng nhập.** Thêm `KieuDangNhap` vào `OrdersLoginParams`; điền ở MỌI chỗ dựng (AccountSession,
   AccountsViewModel.Phien, …). Phiên/kênh phải biết đang ở chế độ vào thẳng để các lệnh cấp shop mang cờ.
4. **Extension — lệnh mới & cờ `direct`.** Cờ đi KÈM TỪNG LỆNH (`direct: true`) do C# gửi, KHÔNG giữ trạng thái
   trong `ctx` (SW MV3 chết/dựng lại giữa chừng là mất).
   - Page func `pageReadShopInfo()`: chạy trong tab banhang, đọc cookie `SPC_CDS` từ `document.cookie`, `fetch`
     `/api/selleraccount/shop_info/?SPC_CDS=…&SPC_CDS_VER=2` (`credentials: "include"`), trả
     `{ok, shopId, name}` hoặc `{ok:false, reason}`. Không ném.
   - Lệnh `gotoSellerHome { waitMs }`: tìm tab banhang (`ensureListTab(BANHANG_HOSTS)`), đặt `listTabId`,
     `nhoTabShop(null)`, `ensureDbg`; rồi POLL (mỗi ~3s, tới `waitMs`) `pageReadShopInfo` cho tới khi `ok` có
     `shopId`. Trong lúc chờ: trang đăng nhập / `/verify` / captcha là **bình thường** (user đang tự làm) — KHÔNG
     gửi `error`/`captcha`; gửi `progress` thưa (vd mỗi 30s "đang chờ đăng nhập… URL") để log. Tab bị user đóng
     → dò lại tab banhang. Thành công → `send({action:"atSellerCentre"})`; hết giờ → `error` "chưa đăng nhập xong
     trong N phút".
   - `readShopList` khi `direct`: gọi `pageReadShopInfo` (poll ngắn ~15s) → trả `pageData kind:"shopList"` với
     JSON `[{rowKey: "<shopId>", name, login: ""}]` (rỗng nếu không đọc được) — để `ParseShopListJson` dùng lại.
   - `openShopDetail` khi `direct`: KHÔNG bấm gì; `donTabShopMoCoi` KHÔNG chạy; `nhoTabShop(listTabId)`; đọc lại
     `shop_info` — `shopId` khác lệnh yêu cầu → `error` "shop đang đăng nhập (X) khác shop yêu cầu (Y)"; khớp →
     gửi đúng tín hiệu "detail ok" mà nhánh thường gửi. `/verify` lúc này → `captcha` như nhánh thường.
   - `closeShopTab` khi `direct`: KHÔNG đóng tab; điều hướng `listTabId` về `https://banhang.shopee.vn/`, chờ
     load, xác nhận `shop_info` ok → `shopTabClosed ok:true`; `/verify` → `captcha`; còn lại `ok:false`.
     `nhoTabShop(listTabId)` hoặc null — chọn sao cho lệnh cấp đơn kế tiếp vẫn có tab shop đúng.
   - Nối các lệnh vào switch `background.js`, cập nhật comment giao thức đầu file. Nhánh không `direct` KHÔNG
     đổi một dòng hành vi.
5. **C# — đăng nhập vào thẳng.**
   - Hằng có tên `ShopeeLoginService.SellerHomeUrl = "https://banhang.shopee.vn/"` và hạn
     `OrdersBridgeChannel.ChoChang.DangNhapTay` (đề xuất 15 phút, khớp hạn chờ mã bên subacc).
   - `SsoVePickerAsync`/`SsoQuaCauNoiAsync`: kiểu `VaoThang` → phóng tại `SellerHomeUrl`, gửi `gotoSellerHome`
     (`waitMs` = `DangNhapTay`), chờ `AtSeller` với hạn `DangNhapTay` + biên. Báo trạng thái/log rõ "Đang chờ
     bạn đăng nhập banhang.shopee.vn trong trình duyệt…".
   - `LoginAndReachPickerAsync` kiểu `VaoThang`: chỉ MỘT lượt bản sạch, KHÔNG Playwright; hỏng → trả chuỗi lỗi
     ("Chưa đăng nhập banhang xong trong 15 phút — bấm Chạy lại khi sẵn sàng"). Bảng quyết định
     `QuyetDinhSauThuBanSach` tách nhánh tường minh cho vào thẳng (hàm thuần + test ma trận), không gom vào `_`.
     Lưu ý captcha: với vào thẳng, captcha trong lúc CHỜ ĐĂNG NHẬP không phải lỗi (extension không báo); captcha
     SAU khi đã vào (trong vòng shop) vẫn dừng vòng như cũ.
   - Kiểm chuyện bắt cầu: Shopee chuyển `banhang.shopee.vn/#_od_ws=<port>` sang trang đăng nhập có thể làm rơi
     hash — xác minh extension vẫn nối được cầu (`ready`) trên trang đăng nhập/sau redirect; nếu không thì sửa cho
     nối được (vd bám cổng mặc định / lưu cổng ở lần đầu thấy hash).
6. **C# — vòng 1 shop.**
   - `readShopList`, `openShopDetail`, `closeShopTab` gửi kèm `direct: true` khi phiên là vào thẳng — ở MỌI chỗ
     gửi trên đường check đơn (`DocDanhSachShopAsync`, `RunAllShopsAsync`, `ShopFlowRunner.DongTabShopAsync`,
     `RunSliceCoreAsync`/`RunLoginThenSliceAsync` nếu nằm trên đường check đơn, `MoDenDanhSachShopAsync`).
   - Sau `ParseShopListJson`, với vào thẳng: `LoginName` = tên đăng nhập của tài khoản (`login.User`), `ShopName`
     = tên từ `shop_info` (rỗng thì lấy `login.User`). Đọc 0 shop → lỗi rõ "Không đọc được shop_info sau khi đăng
     nhập" (không dùng câu "/portal/shop" cho kiểu này).
   - Lưu `shop_id` vào `account_shops.shop_id` qua đường callback `onShopListRead` hiện có.
   - Các lối "mở lại trình duyệt giữa vòng", "tiếp tục từ shop đã check cuối", "hàng đợi thử lại" chạy đúng với
     danh sách 1 shop (không lặp vô hạn, không chạy lại shop đã in phiếu).
   - KM / Combo / Flash / dò DOM: chặn ở cửa vào (ViewModel hoặc OrdersBridgeSession) cho kiểu vào thẳng.
7. **Test** (xUnit + test node của extension nếu thư mục extension đã có bộ test — theo khuôn sẵn có).
   - DB/repo: migration thêm cột trên DB cũ; ghi/đọc `login_type` hai chiều; giá trị lạ → Subaccount; `shop_id`.
   - Form: vào thẳng cho lưu không mật khẩu; subacc vẫn bắt buộc; đổi kiểu khi phiên chạy → từ chối; đổi kiểu
     khi rảnh → gọi dọn hồ sơ.
   - Cầu nối (dùng `BridgeTestRig`/khuôn `OrdersBridgeSsoTests`, `MoListShopTests`): vào thẳng gửi
     `gotoSellerHome` (không phải `gotoSellerCentre`), hạn `DangNhapTay`; không gọi Playwright khi hỏng;
     `readShopList`/`openShopDetail`/`closeShopTab` mang `direct:true`; subacc KHÔNG mang cờ (không đổi gói tin cũ).
   - Vòng `RunAllShopsAsync` một shop: xong 1 shop → vòng kết thúc sạch, `shopsDone=1`; `closeShopTab` ok:false →
     xử lý như mất picker nhưng không mở lại vô hạn.
   - Bảng quyết định nhánh vào thẳng (ma trận Ok/Captcha/Loi/Treo).

## 4. Tiêu chí nghiệm thu

- [ ] `dotnet build orders/XuLyDonShopee.App/XuLyDonShopee.App.csproj` — 0 lỗi, **0 warning**.
- [ ] `dotnet test orders/XuLyDonShopee.Tests/XuLyDonShopee.Tests.csproj` — toàn bộ xanh, gồm test mới ở mục 7.
- [ ] Build cả `ShopeeSuite.sln` xanh (module được shell nạp).
- [ ] Test node của extension (nếu có bộ test) xanh.
- [ ] Tài khoản subacc: gói tin gửi extension và luồng không đổi (test hiện có không phải sửa kỳ vọng; nếu buộc
      phải sửa test cũ thì báo rõ lý do trong báo cáo).
- [ ] Tài khoản vào thẳng: phóng tại `https://banhang.shopee.vn/`, chờ đăng nhập tay tối đa `DangNhapTay`, không
      Playwright, không Hotmail; vào xong đọc `shop_info`, lưu `shop_id`, chạy check đơn trên đúng 1 shop.
- [ ] KM/Combo/Flash/dò DOM với tài khoản vào thẳng bị chặn với câu báo rõ.
- [ ] Đổi kiểu đăng nhập: từ chối khi phiên đang chạy; dọn hồ sơ khi rảnh.
- [ ] Không sửa file ngoài `suite/orders/`, `suite/extensions/shopee-orders/`, plan này. Không commit.

## 5. Rủi ro & lưu ý

- **Chưa kiểm trên tài khoản thật**: URL sau đăng nhập, `shop_info` có trả đúng ở trang chủ không, hash
  `#_od_ws` có sống qua redirect đăng nhập không. User sẽ tự chạy thử tối nay — ghi rõ trong báo cáo những điểm
  cần user nhìn khi chạy thử.
- **Đường lệnh cấp đơn dựa vào `ctx.shopTabId`**: chế độ vào thẳng đặt nó = `listTabId`. Coi chừng các nhánh
  "đóng tab shop" / "dọn tab mồ côi" hiện có ĐÓNG MẤT tab duy nhất.
- **Bảng quyết định đăng nhập** đang chống nhiều ca hồi quy (xem comment trong `LoginAndReachPickerAsync`) — thêm
  nhánh tường minh, không nới nhánh cũ.
- **Nhãn shop**: `account_shops`, `last_checked_shop_login`, prepare_daily, Hub push đều khoá theo nhãn shop =
  `LoginName` → với vào thẳng là tên đăng nhập tài khoản; phải nhất quán ở mọi chỗ.
- Không có đa-lane: cổng cầu nối 47821 cố định, một phiên một lúc — giữ nguyên.

---

## Báo cáo thực thi

**Trạng thái:** code xong, build/test xanh (trừ 1 test cũ đỏ sẵn — xem dưới), CHƯA chạy thật trên tài khoản thật. Không commit.

### File đã sửa / tạo (chỉ trong `suite/orders/`, `suite/extensions/shopee-orders/`, plan này)

| File | Việc |
|---|---|
| `orders/XuLyDonShopee.Core/Models/Enums.cs`, `Models/Account.cs` | `enum KieuDangNhap { Subaccount, VaoThang }`; `Account.KieuDangNhap` (mặc định Subaccount). |
| `Core/Data/KieuDangNhapDb.cs` (mới) | Hàm thuần enum ↔ chuỗi cột (`subaccount` / `vao_thang`); giá trị lạ/null/rỗng → Subaccount. |
| `Core/Data/Database.cs` | Cột `accounts.login_type TEXT NOT NULL DEFAULT 'subaccount'` + `account_shops.shop_id TEXT` (CREATE + `EnsureColumn`). |
| `Core/Data/AccountRepository.cs` | SELECT x2 (cột `login_type` thêm CUỐI, `Map` đọc chỉ số 14), INSERT, UPDATE, `BindWritableFields`. |
| `Core/Data/ResultsRepository.cs` | `UpsertShops(..., ghiShopId)` (COALESCE — lượt không ghi không xoá shop_id), `UpsertShopsTheoKieu`, `GetShopId`. |
| `Core/Services/VaoThangBanHang.cs` (mới, public static) | Dựng gói lệnh (`readShopList`/`openShopDetail`/`closeShopTab` kèm `direct:true` khi vào thẳng, gói subacc GIỮ NGUYÊN object cũ), `gotoSellerHome`, `ChuanHoaShop` (ra đúng 1 shop, nhãn = tên đăng nhập), `CauChanTinhNang`. |
| `Core/Services/OrdersBridgeChannel.cs` | `ChoChang.DangNhapTay` = 15 phút, `LatChoDangNhapTay` = 60s, `BienLatChoDangNhapTay` = 20s. |
| `Core/Services/ShopeeLoginService.cs` | Hằng `SellerHomeUrl = "https://banhang.shopee.vn/"`. |
| `Core/Services/OrdersBridgeSession.cs` | `OrdersLoginParams.KieuDangNhap` (tham số cuối, có mặc định); `QuyetDinhSauThuVaoThang` (bảng riêng, không bao giờ DangNhapLai); `VaoThangQuaCauNoiAsync` (chờ đăng nhập tay theo lát); `VaoThangVeShopAsync`/`DangNhapVaoThangAsync`; `LoginAndReachPickerAsync` rẽ ở đầu hàm; `DocDanhSachShopAsync` (+`vaoThang`,`tenDangNhap`), `MoChiTietShopAsync` (tách static), `DocXongThiDungAsync`, `RunSliceCoreAsync(login)`, `RunAllShopsAsync`, `MoLaiTrinhDuyetVePickerAsync` mang cờ; `DatKieuDangNhap`. |
| `Core/Services/ShopFlowRunner.cs` | Thuộc tính `VaoThang`; `DongTabShopAsync` gửi `closeShopTab` qua `VaoThangBanHang.LenhDongTabShop`. |
| `App/Services/AccountSession.cs` | `OrdersLoginParams` mang kiểu; `UpsertShopsTheoKieu` (ghi shop_id); status "chờ bạn đăng nhập". |
| `App/ViewModels/AccountsViewModel.Form.cs` | `EditKieuDangNhap`, `KieuDangNhapOptions`; Save: mật khẩu không bắt buộc với vào thẳng; đổi kiểu → từ chối nếu phiên/lát cắt giữ hồ sơ (`CauTuChoiDoiKieuDangNhap`), nếu rảnh thì lưu rồi dọn `BrowserProfilePaths.ForAccount` bằng `ProfileJanitor.TryResetDirectory` (seam `DonHoSoTrinhDuyet`; dọn hỏng → `ErrorMessage` + nhật ký). |
| `App/ViewModels/AccountsViewModel.Phien.cs` | `login` ở `ChayLatCatAsync` mang kiểu; cổng chặn `choPhepVaoThang` (mặc định false) ở ĐẦU `ChayLatCatAsync` (KM/Combo/Flash/dò DOM) — chỉ "Chạy thử"/"Mở list shop" xin phép; `MoFormKm` chặn; 3 nhịp lịch tự động bỏ qua tài khoản vào thẳng; `DoDanhSachShopVaoLuoi` ghi shop_id. |
| `App/ViewModels/AccountRowViewModel.cs`, `App/Views/AccountsView.xaml` | Combo "Kiểu đăng nhập" + dòng giải thích; ẩn ô mật khẩu + card EMAIL XÁC MINH khi vào thẳng; nhãn nhỏ "Vào thẳng" trên lưới tài khoản. |
| `extensions/shopee-orders/constants.js` | `SELLER_HOME_URL`, `SELLER_LOGIN_HOSTS`. |
| `extensions/shopee-orders/page-funcs.js` | `pageReadShopInfo(cdsTuSW)` (async, không ném). |
| `extensions/shopee-orders/flow-shop.js` | `gotoSellerHome`, `doReadShopListDirect`, `openShopDetailDirect`, `doCloseShopTabDirect` (cuối file); 3 hàm cũ nhận tham số `direct` và rẽ sang nhánh Direct ở dòng đầu — nhánh không direct không đổi dòng nào. |
| `extensions/shopee-orders/background.js` | Case `gotoSellerHome`; `readShopList`/`openShopDetail`/`closeShopTab` truyền `cmd.direct === true`; cập nhật comment giao thức. |
| `extensions/shopee-orders/manifest.json` | Thêm quyền `cookies` (xem quyết định 4). |
| `orders/XuLyDonShopee.Tests/VaoThangBanHangTests.cs` (mới) | 47 test. |

### Kết quả build / test (số thật)

- `dotnet build orders/XuLyDonShopee.App/XuLyDonShopee.App.csproj`: 0 lỗi, **0 warning**. `dotnet build ShopeeSuite.sln`: 0 lỗi, **0 warning** (có cả thay đổi dở của phiên khác ở server/workspace — không đụng).
- `dotnet test orders/XuLyDonShopee.Tests`: baseline HEAD (cây sạch, đo bằng `git archive` ra thư mục riêng) = 2401 test, 2400 xanh, **1 đỏ sẵn**: `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError` (UnauthorizedAccess `%TEMP%\profiles\1-brave` — dùng chung thư mục tạm với một test khác phóng Brave thật). Cây hiện tại = 2448 test; **2447 xanh, 1 đỏ** = đúng test đỏ sẵn của baseline (không phải do thay đổi này); +47 test mới đều xanh. Ngoài ra `CauNoiRotGiuaChangTests.RutNganHan_KhongBaoGioNOI_ChangVonNganGiuHanGoc` đỏ lác đác (2/5 lượt chạy cả bộ, kể cả lượt LOẠI test mới; xanh khi chạy riêng và ở baseline). Lưu ý: `testhost` không tự thoát sau khi mọi test xong (xem NGOÀI PHẠM VI) nên phải tắt tay để lấy dòng tổng kết. Test cũ KHÔNG phải sửa kỳ vọng nào.
- Test node của extension: `suite/extensions/shopee-orders` không có bộ test node ⇒ không chạy được. Tự kiểm bằng harness node ngoài repo (chrome.* giả, 14 nhóm kiểm: `gotoSellerHome`, `pageReadShopInfo`, `readShopList/openShopDetail/closeShopTab` direct) — 14/14 xanh; harness cũng bắt được 4 đột biến JS (đóng tab thay vì điều hướng, bỏ kiểm shop_id, attach debugger sớm, gửi `error` khi hết lát). Harness KHÔNG đưa vào repo.

### Test mới (`VaoThangBanHangTests`, 47 test)

DB (migration DB cũ không có cột, hai chiều, giá trị lạ → subacc, shop_id); hàm thuần (gói tin subacc KHÔNG đổi một byte, `ChuanHoaShop`, ma trận `QuyetDinhSauThuVaoThang` Ok/Captcha/Loi/Treo, hằng thời gian, vòng 1 shop không lặp lại shop đã chạy); cầu nối thật (`gotoSellerHome` ≠ `gotoSellerCentre`, chờ theo lát gửi lại, cầu nối đứt giữa lát, hết tổng hạn → lỗi rõ + không đăng nhập lại, captcha, extension báo lỗi, `direct:true` ở cả ba lệnh cấp shop, `closeShopTab ok:false` không quay vô hạn); form/VM (lưu không mật khẩu, subacc vẫn bắt buộc, đổi kiểu bị từ chối khi lát cắt giữ hồ sơ / không chặn lát cắt tài khoản khác / dọn hồ sơ đúng đường dẫn / dọn hỏng báo ra UI / không đổi kiểu thì không dọn, chặn KM·Combo·Flash ở `ChayLatCatAsync` + `MoFormKm` + nhịp tự động); XAML (combo bind hai chiều, ẩn mật khẩu/email xác minh); khoá khớp extension (URL trang chủ, tên lệnh, API shop_info chỉ đọc).

### Thử phá (đột biến → test đỏ), 20/20 đột biến đều làm ít nhất 1 test đỏ

M1 bỏ `direct` khỏi readShopList → 2 đỏ · M2 `Loi → DangNhapLai` → 3 · M3 gửi `gotoSellerCentre` → 6 · M4 không gửi lại lát kế → 3 · M5 giá trị lạ → VaoThang → 10 · M6 bỏ cổng chặn `ChayLatCatAsync` → 1 · M7 Save không ghi kiểu → 3 · M8 đổi kiểu không dọn hồ sơ → 2 · M9 nhịp KM không bỏ qua vào thẳng → 1 · M10 `UpsertShops` luôn ghi shop_id → 3 · M11 `DongTabShopAsync` quên cờ → 2 · M12 không chuẩn hoá 1 shop → 1 · M13 `Map` không đọc `login_type` → 11 · M14 URL trang chủ extension lệch → 1 · M15 XAML không ẩn mật khẩu → 1 · M16 bỏ từ chối đổi kiểu khi phiên giữ hồ sơ → 1 · M17 `MoFormKm` không chặn → 1 · M18 vào thẳng vẫn đòi mật khẩu → 2 · M19 `openShopDetail` mất direct → 2 · M20 subacc bị thêm `direct` → 2. Đã khôi phục sau mỗi lượt.

### Quyết định tự chốt (chỗ plan để ngỏ)

1. **Hash `#_od_ws` rụng khi redirect**: KHÔNG cần sửa gì. `OrdersBridgeChannel.BridgePort` luôn = 47821 = `DEFAULT_PORT` của extension (`ActivePort` mặc định = `BridgePort`); `content.js` chạy trên cả `accounts.shopee.vn` và `banhang.shopee.vn` và dùng `DEFAULT_PORT` khi mất hash; `background.js` còn nối cầu ở top-level service worker. Việc chưa kiểm được là trang đăng nhập có nằm ngoài ba host của content script không (xem mục "cần nhìn").
2. **Tín hiệu "detail ok" = `shopOpened`** (đúng gói nhánh thường gửi). Nhánh direct chỉ gửi nó khi `shop_info` đọc được VÀ `shop_id` khớp shop C# yêu cầu; tab đang không đứng ở trang chủ (`banhang.shopee.vn/`) thì điều hướng về trang chủ trước (dashboard là nơi `readToShip` đọc to-do box).
3. **Chờ đăng nhập theo LÁT 60s chứ không phải một chặng 15 phút**: mỗi lần cầu nối đứt giữa chặng, `StageWaiter.RutNganHanKhiDut` kéo hạn chặng xuống 90s (đứt ~240s/lần là đo thật) ⇒ chặng 15 phút chết oan giữa lúc người dùng gõ mã. C# gửi lại `gotoSellerHome` mỗi lát (idempotent: bên extension lệnh mới thay lệnh cũ bằng bộ đếm thế hệ); tự báo lỗi "Chưa đăng nhập … trong 15 phút" khi cạn tổng hạn. Hệ quả: extension KHÔNG gửi `error` khi hết lát (plan ghi ngược lại — đổi vì `error` sẽ fault chặng và giết cả lượt chờ).
4. **Đọc `SPC_CDS`**: ưu tiên `chrome.cookies.get` ở service worker (chắc nếu cookie HttpOnly) rồi truyền vào page-func; lùi về `document.cookie`; không có cả hai vẫn thử gọi không kèm `SPC_CDS` (chỉ coi là vào được khi code 0). Vì vậy thêm quyền `cookies` vào manifest (plan nói manifest không cần sửa — lệch có chủ đích; extension nạp từ bản chép mới mỗi lần phóng nên không có hộp thoại cấp quyền nào).
5. **Không attach `chrome.debugger` lúc chờ đăng nhập**, chỉ attach SAU khi `shop_info` ok (đeo debugger lên tab người dùng đang đăng nhập/giải captcha là tự khai bot; plan ghi `ensureDbg` ngay khi tìm tab).
6. **`closeShopTab` direct → `shopTabId = null`** (không phải `listTabId`): sau lệnh này chỉ còn `openShopDetail` (ghi lại) nên không lệnh cấp đơn nào chạy trên tab đang bị điều hướng.
7. **Nhãn shop = tên đăng nhập** (`login.User`), tên hiển thị = tên từ `shop_info` (rỗng thì lấy tên đăng nhập) — nhất quán cho `account_shops`, `last_checked_shop_login`, `prepare_daily`, GSheet, Hub.
8. **Chặn tính năng chưa hỗ trợ** ở `ChayLatCatAsync` bằng tham số `choPhepVaoThang` MẶC ĐỊNH false (lát cắt mới thêm sau này phải tự xin quyền). KHÔNG chặn ở `OrdersBridgeSession` (5 đường KM/Combo/Flash/dò DOM trả 5 kiểu kết quả khác nhau) — mọi đường đó đều đi qua `ChayLatCatAsync` hoặc `MoFormKm`/nhịp tự động, cả ba đã chặn.
9. **Ẩn ô mật khẩu + card email xác minh** khi chọn vào thẳng (plan chỉ nói "không bắt buộc"); dữ liệu cũ trong ô vẫn giữ trong VM nếu đổi lại.

### Điểm người dùng cần nhìn khi chạy thử thật

- **Có ra đúng trang đăng nhập không, và trang đăng nhập có nằm trong 3 host của extension** (`banhang.shopee.vn`, `accounts.shopee.vn`, `subaccount.shopee.com`)? Nhật ký có dòng `extension: đang chờ bạn đăng nhập banhang — shop_info chưa đọc được (<lý do>) · tab: <url>` mỗi ~30s — dòng này nói thẳng tab đang ở đâu và vì sao chưa vào được.
- **`shop_info` có trả code 0 ở trang chủ sau đăng nhập không** (đây là thứ duy nhất quyết định "đã vào"). Nếu lý do cứ là `HTTP 401/403` hoặc `code=…` sau khi đã vào thấy dashboard ⇒ cách gọi API cần chỉnh (header/`SPC_CDS`).
- **Sau đăng nhập `readToShip` có đọc được số "Chờ lấy hàng" ở `https://banhang.shopee.vn/` không** (tôi giả định trang chủ = trang mở ra sau "Chi tiết" như plan nói; chưa kiểm).
- **Đóng tab shop = điều hướng về trang chủ**: sau mỗi vòng xem Brave có về dashboard rồi vòng kế tiếp mở lại sạch không.
- **Banner "đang gỡ lỗi trình duyệt"** chỉ được phép hiện SAU khi đã vào (lúc đăng nhập/captcha không được có).
- Đổi kiểu một tài khoản đã có: hồ sơ Brave bị xoá ⇒ lần chạy đầu phải đăng nhập tay.
- Vòng liên tục: mỗi vòng app đóng Brave rồi mở lại (như subacc); cookie hồ sơ còn thì vào thẳng, hết thì lại đứng chờ bạn tới 15 phút.

### NGOÀI PHẠM VI — đề nghị ghi sổ
- VỪA · Tài khoản vào thẳng KHÔNG có đường nào báo Hub/máy khác về kiểu đăng nhập: máy khác kéo danh bạ Hub sẽ tạo nó thành tài khoản Subaccount rỗng mật khẩu (nghi ngờ — chưa đọc phía đẩy danh bạ) · `App/Services/HubDirectoryPuller.cs:115` · plan §2 đã loại khỏi phạm vi.
- NHẸ · `ChayThuBridge` luôn ghi `cauBatDau` "đăng nhập subaccount bằng trình duyệt điều khiển → chờ nhập mã…" kể cả với tài khoản vào thẳng (chỉ sai lời nhật ký) · `App/ViewModels/AccountsViewModel.Phien.cs` (khối `ChayThuBridge`).
- NHẸ · Đổi kiểu đăng nhập không xoá các dòng `account_shops` của kiểu cũ (shop subacc cũ còn hiện ở lưới Shops của tài khoản vào thẳng) · `Core/Data/ResultsRepository.cs` / `AccountsViewModel.Form.cs:DonHoSoSauDoiKieuDangNhap`.
- VỪA · Bộ test của `orders/` không thoát được: một test cũ phóng Brave THẬT (Playwright, `--remote-debugging-port=0`, hồ sơ `%TEMP%\profiles\1-brave`) sau ~1'45" kể từ lúc bắt đầu, `testhost` treo mãi sau khi mọi test xong (kể cả baseline HEAD, kể cả khi loại test mới) · không rõ test nào — chưa dò · bằng chứng: baseline `git archive HEAD` cũng phóng Brave lúc +1'48".
- NHẸ · `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError` đỏ khi chạy cả bộ (đỏ cả ở baseline), xanh khi chạy riêng — đụng thư mục chung `%TEMP%\profiles\1-brave` · `Tests/MoListShopTests.cs:1132`.
- NHẸ · `CauNoiRotGiuaChangTests.RutNganHan_KhongBaoGioNOI_ChangVonNganGiuHanGoc` đỏ lác đác khi cả bộ chạy song song ("thực tế 6–8s" cho hạn 200ms), xanh khi chạy riêng · `Tests/CauNoiRotGiuaChangTests.cs:69`.
- NHẸ · `orders/CLAUDE.md` chưa nhắc kiểu "vào thẳng banhang" (không sửa vì ngoài danh sách file được phép).

### Đợt 2 (sửa theo nghiệm thu 8/9 + phản biện: 1 NGHIÊM TRỌNG, 4 VỪA)

Kết quả: build `XuLyDonShopee.App` và `ShopeeSuite.sln` **0 lỗi, 0 warning**; `dotnet test orders/XuLyDonShopee.Tests`: **2471 test, 2470 xanh, 1 đỏ = `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError` (đỏ sẵn ở baseline HEAD, đã ghi ở đợt 1)**; `node --test "extensions/shopee-orders/tests/*.test.mjs"` (từ `suite/`): **26/26 xanh**. +70 test C# so với baseline 2401 (47 của đợt 1 + 23 mới). Đã dọn: `testhost` treo + Brave do test phóng (lọc `Temp\profiles`) + thư mục `%TEMP%\profiles` — 0 tiến trình còn sót, thư mục không còn.

| # | Việc | Làm thế nào (file:dòng) |
|---|---|---|
| 1 N1 | Kiểm shop đang đăng nhập có đúng shop của tài khoản | Hàm thuần `VaoThangBanHang.QuyetDinhShopVaoThang` (`Core/Services/VaoThangBanHang.cs:82`; enum `LanDau/DungShopDaLuu/KhacShopDaLuu`, câu báo `CauShopKhacDaLuu`). `OrdersLoginParams.ShopIdDaLuu` (tham số cuối). Phiên giữ `_shopIdVaoThang` (nạp ở `DatKieuDangNhap` từ login, chốt lại sau lượt đọc đầu) — `DocShopCuaPhienAsync` (`OrdersBridgeSession.cs:2447`) dùng chung cho vòng chạy lẫn lượt MỞ LẠI giữa vòng. Khác ⇒ `DocDanhSachShopAsync` ném `ShopVaoThangKhacException` (`:2435`, class ở `VaoThangBanHang.cs:113`) **TRƯỚC `onShopListRead`** (không ghi DB) và trước mọi `openShopDetail`; `RunAllShopsAsync` bắt ở `:3105` → `Error` = "Đang đăng nhập shop X (id …), nhưng tài khoản này là shop id Y — đăng xuất rồi đăng nhập đúng tài khoản". Lần đầu: log "Lần đầu vào thẳng banhang: shop … (shop_id …)" + trạng thái phiên có tên + id (`AccountSession.cs` callback `onShopListRead`). `AccountSession.cs:534` và `AccountsViewModel.Phien.cs:3558` nạp `shop_id` đã lưu MỖI VÒNG/MỖI LÁT CẮT (`GetShopId`). Bỏ COALESCE ghi đè: `ResultsRepository.cs` nay `shop_id = COALESCE(shop_id, $shopId)` (chỉ ghi khi NULL). Lát cắt "Chạy thử" cũng kiểm (`RunSliceCoreAsync`). |
| 2 | Đổi kiểu mà dọn hồ sơ hỏng | `AccountsViewModel.Form.cs:212` `DonHoSoDeDoiKieuDangNhap` chạy **TRƯỚC khi lưu**: hỏng ⇒ KHÔNG lưu gì (giữ kiểu cũ + mọi ô sửa dở), `ErrorMessage` "KHÔNG dọn được hồ sơ … CHƯA đổi kiểu …". Thành công ⇒ lưu rồi `DonShopSauDoiKieuDangNhap` (`:319`): `ResultsRepository.XoaShopCuaTaiKhoan` xoá mọi dòng `account_shops` của tài khoản + xoá mốc `last_checked_shop_login`. |
| 3 V1 | Vào thẳng, shop duy nhất hỏng → Error | `OrdersBridgeSession.cs:2662` `loiShopHongCuoi` (ghi ở catch thân shop `:2913`); `:3086` vào thẳng ∧ `shopsDone == 0` ∧ không lỗi địa chỉ ∧ có shop hỏng ⇒ `Error` "Shop của tài khoản vào thẳng chưa chạy được — <nhãn>: <lý do>". Nhánh subaccount không đổi (có test đối chứng). |
| 4 V2 | Vào thẳng không nhường khung | `AccountSession.NenNhuongKhungChoTaiKhoan` (`AccountSession.cs:462`, pure) = `kieu != VaoThang && KmLichTuDong.NenNhuongKhung(…)`; thay cả hai chỗ gọi (`:691`, `:730`). |
| 5 V4 | /verify trong lúc chờ không đóng Brave | `flow-shop.js`: `laTrangDangXacMinhHoacDangNhap` (`:394`, /verify · /login · /signin); trong `timTabDaDangNhap` (`:404`) shop_info ok mà URL còn ở đó ⇒ coi CHƯA xong, chờ tiếp (`:421`). Sau khi vào, URL nhảy sang /verify (`:473`) ⇒ im lặng trả về (C# gửi lát kế), **bỏ hẳn** việc gửi `captcha` từ `gotoSellerHome`. |
| 6 NH2 | Lệnh Hub KM/Combo/Flash cho vào thẳng | `AccountsViewModel.Phien.cs:2557` (đầu `LenhHubChayVong`): `CauChanTinhNang` ⇒ `Failed` + lý do + log "TỪ CHỐI", trước khi tới `LyDoTuChoiLenhVongTuHub`/log "Check đơn tạm dừng". |
| 7 NH4 | Câu lỗi cuối kèm lý do shop_info | Extension gửi gói mới `loginWait {reason,url}` (mỗi ~30s + cuối mỗi lát: `flow-shop.js:432`); `OrdersBridgeChannel.LyDoChoDangNhap` (`:427`, xoá ở `ResetStages`) ; `VaoThangQuaCauNoiAsync` (`OrdersBridgeSession.cs:2375-2378`) nối "(shop_info lần dò cuối: <reason> · tab: <url>)" vào câu "Chưa đăng nhập … trong 15 phút". |
| 8 V3 | Test node vào repo | `extensions/shopee-orders/tests/`: `moi-truong.mjs` (chrome.* + trang giả), `flow-shop-direct.test.mjs` (17 test), `flow-shop-thuong.test.mjs` (4), `extension-files.test.mjs` (5; gồm quyền `cookies`). Để rút nhịp, `flow-shop.js` xuất `NHIP_DIRECT` (`:333`) — giá trị production giữ nguyên. Đột biến JS đã thử (10/10 đỏ): đóng tab ở closeShopTab direct · gửi `error` khi hết lát · bỏ so shopId · ensureDbg trước vòng chờ · bỏ kiểm /verify trong vòng chờ · gửi `captcha` sau vào · chỉ thử tab đầu (NH3) · nhánh thường rẽ direct · bỏ `loginWait` · manifest mất `cookies`. |
| 9 | Test `RunAllShopsAsync` 1 shop chạy thật | `Tests/VaoThangVongMotShopTests.cs` (16 test) trên `BridgeTestRig` + `GiaExtension` (kịch bản trả lời, ghi mọi gói) + DB thật. Chỗ nối mới (internal, production null): `OrdersBridgeSession.DungChoTest` (`:640`) thay kênh + hàm phóng trình duyệt + nhịp nghỉ (`_nghiChoTest`); mọi luật còn lại chạy code thật. Phủ đủ 13 ca: (1) `LuongChuan_ThuTuGoi…` · (2) `NhanShop_LaTenDangNhapDaTrim…` · (3) `MocDaCheckCuoi_BangNhan_HoacMocLa…` · (4) `DongTabOkFalse_SauShopDuyNhat…` · (5) `DongTabCaptcha…` · (6) `LoiCauNoi_TruocPrepareNextOrder_ThuLaiDungMotLan…` · (7) `LoiSauPrepareNextOrder_KhongThuLai…` · (8) `MoLaiGiuaVong_LanPhong2DungSellerHome…` · (9) `MoLaiGiuaVong_ShopInfoRaShopKhac…` (+ `LanDauVaoDungShopKhacShopIdDaLuu…`) · (10) `ReadShopListRong_LoiRieng…` · (11) `OpenShopDetailBaoLoi_ShopsDoneBangKhong_KemError` · (12) `GotoSellerHomeCaptcha…` · (13) `HuyGiuaLucChoDangNhap…`; thêm 2 đối chứng subaccount (đi `gotoSellerCentre`, không `direct`; shop hỏng vẫn `Error = null`). |
| NH3 (nên sửa) | Đăng nhập ở tab khác | Làm. `timTabDaDangNhap` (`flow-shop.js:404`) quét MỌI tab thuộc 3 host mỗi nhịp, lấy tab đầu tiên `shop_info` ok (tab đang là `listTabId` đứng đầu); thay `ensureListTab` trong vòng chờ. Test `NH3: đăng nhập ở tab banhang KHÁC…`. |
| NH1 | Comment sai trong `ChuanHoaShop` | Sửa lời (`VaoThangBanHang.cs:48` quanh đó): nói thẳng đánh đổi "sửa tên đăng nhập thì nhãn shop đổi theo". Không đổi hành vi. |

**Đột biến C# đã thử (đợt 2), 20/20 đỏ** (đợt 1 còn 20 đột biến cũ — các test của chúng không bị đổi nghĩa trừ 3 test sửa kỳ vọng): quyết định luôn Dung · phiên không chốt shop_id · COALESCE ghi đè · không nạp `ShopIdDaLuu` · callback vẫn bắn khi khác shop · đổi kiểu không chặn khi dọn hỏng · đổi kiểu không xoá shop · bỏ lỗi V1 · V1 áp cả subaccount · vào thẳng vẫn nhường khung · Hub không chặn · câu lỗi không kèm lý do · channel bỏ `loginWait` · đóng tab hỏng vẫn mở lại · mở lại dùng URL subaccount.

**Test cũ phải sửa kỳ vọng (3, đều do yêu cầu đợt 2):** `UpsertShops_ShopId_…` (shop_id không còn ghi đè), `Save_DoiKieu_DonHoSoHong_…` (kiểu giữ cũ, không còn "lưu rồi cảnh báo"), `Save_DoiKieu_KhiRanh_…` (thêm khẳng định xoá shop).

**Lệch / chưa chắc cần phiên chính soi:**
- `AccountSession.cs:534` (nạp `ShopIdDaLuu` mỗi vòng) và callback `SetStatus` là lambda bên trong vòng nền — KHÔNG có test trực tiếp; được phủ gián tiếp bằng test `RunAllShopsAsync` (truyền `Login(shopIdDaLuu)`) nhưng dòng nối ở AccountSession thì chưa đo. Nếu lỡ xoá dòng đó, mọi vòng sau lần đầu sẽ chấp nhận mọi shop.
- Gói mới `loginWait` là giao thức MỚI C#↔extension (chỉ thêm, không đổi gói cũ); extension cũ không gửi thì câu lỗi cuối chỉ thiếu phần lý do.
- `DungChoTest` làm `_channel`/`_flow` hết `readonly` (production không bao giờ gán lại).
- Hồ sơ test: một test cũ phóng Brave thật khiến `testhost` không thoát (đã ghi ở NGOÀI PHẠM VI đợt 1) — vẫn phải tắt tay `testhost` để lấy dòng tổng kết; đã dọn sạch sau chạy.

### Đợt 3 (cuối — nghiệm thu đợt 2 đạt 7/9, phản biện: 4 VỪA + 3 NHẸ)

Kết quả: build `XuLyDonShopee.App` và `ShopeeSuite.sln` **0 lỗi, 0 warning**; `dotnet test orders/XuLyDonShopee.Tests`: **2488 test, 2487 xanh, 1 đỏ = `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError` (đỏ sẵn ở baseline HEAD)**; `node --test "tests/*.test.mjs"` (chạy trong `extensions/shopee-orders/`): **28/28 xanh**. +87 test C# so với baseline 2401. Đã dọn `testhost` treo + Brave do test phóng (lọc `Temp\profiles`) + `%TEMP%\profiles` + thư mục `xlds_*`: 0 tiến trình còn sót.

| # | Việc | Làm thế nào (file:dòng) |
|---|---|---|
| 1 | Sửa tên đăng nhập lách N1 | shop_id tra theo TÀI KHOẢN: `ResultsRepository.GetShopIdCuaTaiKhoan` (`Core/Data/ResultsRepository.cs:137`; không có = null · một id · nhiều id KHÁC nhau ⇒ chuỗi ghép `"a, b"` không bao giờ khớp shop đọc được ⇒ phiên CHẶN) + `LayShopDaLuu` (`:144`). Mọi nơi nạp `ShopIdDaLuu` đều đi qua `VaoThangBanHang.DungLoginChoVong` (xem mục 4). Save đổi tên đăng nhập của tài khoản vào thẳng ⇒ `ChuyenNhanShopSangTenMoi` (`AccountsViewModel.Form.cs:361`, gọi ở `:274`): `ResultsRepository.DoiNhanShop` (`:180`; account_shops + pickup_address_alerts + prepare_daily + km_program_daily, `UPDATE OR IGNORE` trong một giao dịch, đổi hoa/thường cũng tính) + chuyển `last_checked_shop_login` nếu đang trỏ nhãn cũ. Không áp cho subaccount (nhãn của nó là login SHOP). |
| 2 | Khác shop → dừng hẳn + gỡ được | `OrdersBridgeRunResult.KhacShopDaLuu` (`OrdersBridgeSession.cs:88`) đặt ở catch `:3124`; `AccountSession.cs:618`: nhả khoá rồi `SetError(result.Error)` + `return` ⇒ State = Error, KHÔNG lặp (test đếm 1 lần phóng, 1 lần đọc shop, 0 `openShopDetail`). Câu lỗi (`VaoThangBanHang.CauShopKhacDaLuu`, `:101`): "Đang đăng nhập shop X (id …), tài khoản này đã lưu shop id Y. Bấm 'Mở list shop' … nếu shop đã lưu là sai thì bấm 'Quên shop đã lưu'." Nút "Quên shop đã lưu": `QuenShopDaLuu` (`AccountsViewModel.Form.cs:383`) — chỉ hiện cho tài khoản vào thẳng đã lưu (`CoTheQuenShop`, `:76`), có hỏi xác nhận (seam `XacNhanQuenShop`), từ chối khi phiên/lát cắt đang giữ hồ sơ, `XoaShopIdCuaTaiKhoan` đặt shop_id = NULL (giữ dòng shop + mốc trả hàng) ⇒ lần chạy kế là lần đầu. Form hiện "Shop đã lưu: tên (id …)" / "(chưa có)" / "BẤT THƯỜNG — …" (`ShopDaLuuText`, `DungShopDaLuuText`; XAML `AccountsView.xaml:488` quanh đó). |
| 3 | Hai chỗ `NenNhuongKhung` trần | Hàm chung `KmLichTuDong.NenNhuongKhungTheoKieu` (`Core/Services/KmLichTuDong.cs:799`; Core nên App lẫn AccountSession đều gọi được; bỏ `AccountSession.NenNhuongKhungChoTaiKhoan`). Dùng ở `AccountSession.cs:705,744`, `AccountsViewModel.cs:592` (tự chạy khi mở app; thêm tham số đồng hồ `bayGioChoTest` để test) và `AccountsViewModel.Phien.cs:1796` (sau khi đóng "Mở list shop"). Test cả hai nơi bằng phiên giả: subaccount nhường (không `Start` / log "HOÃN chạy lại"), vào thẳng chạy ngay. |
| 4 | Hai dòng nạp `ShopIdDaLuu` | Hàm thuần `VaoThangBanHang.DungLoginChoVong(Account, ResultsRepository)` (`VaoThangBanHang.cs:116`). `AccountSession.DungLoginChoVong` (`AccountSession.cs:461`, gọi ở vòng nền `:530`) và `AccountsViewModel.Phien.cs:3552` (lát cắt) đều gọi nó. Test hàm (`DungLoginChoVong_NapKieuVaShopIdTheoTaiKhoan`) + test nối dây: lát cắt (`ChayLatCat_LoginMangShopIdDaLuuTheoTaiKhoan…`) và **vòng nền AccountSession chạy thật** trên rig qua seam mới `AccountSession.DungPhienChoTest` (`:458`) — `VaoThangPhienNenTests.KhacShopDaLuu_PhienDungHan…` (shop ghim dưới nhãn cũ, tên đăng nhập đã đổi). Đột biến E1–E4 (login nạp theo nhãn / bỏ nạp / AccountSession không nạp / lát cắt không dùng hàm) đều đỏ. |
| 5 | Debugger trong gotoSellerHome | `flow-shop.js:476-481`: chờ nạp xong + kiểm /verify TRƯỚC, `ensureDbg` chỉ khi chắc đã vào; vẫn thấy /verify sau khi attach thì `nhaDebugger()` (`:387` = `ensureDbg(null)`: detach + xoá trí nhớ `_dbgTab` của `shared/dbg-input.js` mà không sửa bản chép `shared/`). Test node: nhảy /verify lúc attach ⇒ không captcha, có `detach`, lần vào sau attach lại được; đã ở /verify từ đầu ⇒ 0 lần attach. |
| 6 | "Mở list shop" khác shop | `DocXongThiDungAsync` (`OrdersBridgeSession.cs:1839`) bắt `ShopVaoThangKhacException` (`:1849`): log một câu "⛔ Đang đăng nhập shop…" (không stack), `ThuNhaDebuggerAsync`, trả `OrdersBridgeSliceResult` kèm câu lỗi — nên không còn rơi vào "Cầu nối lỗi: <stack>". Test: chuỗi gói đúng `[readShopList, detachDebugger]`, không ghi DB, không log "Cầu nối lỗi". |
| 7 | Trạng thái sau lỗi V1 | `AccountSession.cs:666`: vào thẳng + `result.Error` ⇒ `SetStatus(Running, CauTrangThaiVongVaoThangLoi(...))` = "Vòng vào thẳng banhang chưa trọn: <lỗi> — thử lại sau N'." (`:464`). Subaccount không đụng. Test vòng nền: trạng thái đổi, không còn "đang check đơn", State vẫn Running (khác lỗi khác-shop). |
| 8 | closeShopTab kiểm shop | C# gửi `closeShopTab {direct, shopId}` (`VaoThangBanHang.LenhDongTabShop`, `:32`; `ShopFlowRunner.ShopIdVaoThang` `:231` đặt mỗi shop ở `OrdersBridgeSession.cs:2827`); gói subaccount KHÔNG đổi (test byte-by-byte kể cả khi lỡ có shopId). Extension: `doCloseShopTabDirect(shopId)` (`flow-shop.js:544`) so với shop_info sau khi về trang chủ, khác ⇒ `error` (`:556`); `background.js` truyền `cmd.shopId`. Test node + test C# gói tin. |

**Đột biến đợt 3: C# 19/19 đỏ** (E1–E19: login theo nhãn · bỏ nạp ShopIdDaLuu · AccountSession không nạp · lát cắt không dùng hàm · Save không chuyển nhãn · không chuyển mốc check cuối · phiên không dừng hẳn · RunAll không bật cờ khác-shop · quên shop không từ chối khi chạy · quên shop không xoá · hai chỗ nhường khung không xét kiểu · mở list shop không nhả debugger · trạng thái lỗi không đổi · closeShopTab không kèm shopId · RunAll không đặt shop đang chạy · nhiều shop_id chỉ lấy một · đổi nhãn bỏ prepare_daily · form không nạp shop đã lưu). **JS 6/6 đỏ** (K1–K6: attach trước khi kiểm · không nhả khi gặp /verify · nhả không xoá `_dbgTab` · bỏ kiểm shop ở closeShopTab · background không truyền shopId · gửi ok:false thay vì error). Đã khôi phục sau từng lượt.

**Test cũ phải sửa kỳ vọng (theo yêu cầu đợt 3):** `CauShopKhacDaLuu_…` (câu mới), `NenNhuongKhung…` (hàm đổi sang `KmLichTuDong`), `Extension_NoiLenh…` (regex closeShopTab có shopId), 2 test rig (`Assert.Contains` câu lỗi + cờ).

**Lệch / chưa chắc:**
- `AccountSession.cs:705,744` (hai chỗ nhường khung ở vòng nền) chưa có test chạy qua vòng nền (chỉ test hàm `NenNhuongKhungTheoKieu` + hai chỗ VM); đột biến ở đó không làm test nào đỏ.
- `DoiNhanShop` KHÔNG đổi nhãn bảng `orders.shop_login` và bảng mã trả hàng (lịch sử gắn nhãn lúc ghi) — chỉ các bảng khoá theo nhãn mà vòng chạy đọc lại.
- `nhaDebugger` dựa vào hành vi `ensureDbg(null)` (attach vào null thất bại bị nuốt) thay vì sửa `shared/dbg-input.js` (nguồn chuẩn ở `extensions/shared/`).

**NGOÀI PHẠM VI — bổ sung:**
- VỪA · Test `AccountsViewModelTests.KhoiDongApp_TuDongChayCheckDon_KhiChuaCoPhienNao` (`orders/XuLyDonShopee.Tests/AccountsViewModelTests.cs:771`) dùng `AppServices` KHÔNG factory ⇒ khởi chạy phiên THẬT ⇒ phóng Brave Playwright thật (đúng hồ sơ `%TEMP%\profiles\1-brave`) và làm `testhost` không thoát — nhiều khả năng là thủ phạm của hai mục NGOÀI PHẠM VI đợt 1 (Brave thật + `PhienRoiLoi_…` đỏ). Chưa chứng minh bằng loại trừ.

### Đợt 4 (chốt — nghiệm thu đợt 3 đạt 7/8, mục 7 đạt một phần; phản biện: 1 VỪA + 5 NHẸ)

Kết quả: build `XuLyDonShopee.App` và `ShopeeSuite.sln` **0 lỗi, 0 warning**. Nhóm `VaoThang*`: **101/101 xanh** (87 → 101, +14 test). Toàn bộ `orders/` chạy với filter `FullyQualifiedName!~Flash` (**ĐÃ LOẠI mọi test có "Flash" trong tên — 145 test, gồm 22 test Flash treo sẵn từ baseline**): **2357 test, 2356 xanh, 1 đỏ = `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError` (đỏ sẵn ở baseline)**. `node --test "tests/*.test.mjs"` (trong `extensions/shopee-orders/`): **28/28 xanh**. Đã dọn `testhost` + Brave do test phóng (lọc `Temp\profiles`) + `%TEMP%\profiles` + `xlds_*`: 0 tiến trình, thư mục không còn.

| # | Việc | Làm thế nào (file:dòng) |
|---|---|---|
| 1 VỪA | Đổi tên đăng nhập khi phiên/lát cắt giữ hồ sơ | `AccountsViewModel.Form.cs:264`: trước khi ghi gì, tài khoản vào thẳng đổi tên mà `Sessions.IsRunning` hoặc `TaiKhoanDangGiuHoSo` ⇒ `ErrorMessage` + `return` (chưa ghi DB). Hàm thuần `CauTuChoiDoiTenDangNhap` (`:342`) cùng điều kiện với đổi kiểu. Câu: "Dừng phiên của tài khoản này trước khi đổi tên đăng nhập." — **chỉnh từ câu đổi kiểu** (câu đổi kiểu nói "đổi kiểu đăng nhập", sai ngữ cảnh). Subaccount không bị chặn (nhãn của nó là login SHOP). Test: phiên giả đang chạy ⇒ từ chối, Email + nhãn shop + mốc check cuối không đổi; dừng phiên rồi lưu lại ⇒ đổi được; lát cắt giữ hồ sơ ⇒ từ chối; subaccount ⇒ không chặn. |
| 2 NHẸ | Trạng thái sau Captcha / PickupAddressFailed / ngoại lệ + câu Error mâu thuẫn | `AccountSession.cs:663` (captcha), `:674` (lỗi địa chỉ), `:684` (Error), `:758` (ngoại lệ) — cả bốn nhánh `if (vaoThang)` đặt `SetStatus` qua `CauTrangThaiVongVaoThang` (`:466`) = "Vào thẳng banhang — shop <tên> (shop_id …): <nội dung>"; tên lấy từ shop THẬT đã đọc (`_shopVaoThangDangChay`, `NhanShopTrangThai` `:470`), chưa đọc được thì tên đăng nhập. **Bỏ hậu tố "— thử lại sau N'."** (câu lỗi đã tự mang lời khuyên "bấm Chạy lại khi sẵn sàng") ⇒ chỉ còn một ý; đổi tên helper `CauTrangThaiVongVaoThangLoi` → `CauTrangThaiVongVaoThang`. Subaccount không đổi. Test vòng nền thật: captcha, lỗi địa chỉ (toShip 1 + `pickupDone ok:false`), ngoại lệ (seam ném), lỗi V1 — đều khẳng định mở đầu "Vào thẳng banhang — shop", có shop_id, không còn "đang check đơn", không "thử lại sau". |
| 3 NHẸ | closeShopTab báo khác shop bị nuốt | Mốc C# `OrdersBridgeChannel.MocLoiKhacShopKhiDongTab = "khác shop đang chạy"` (`:171`) nằm trong câu lỗi của extension (`flow-shop.js:557` quanh đó; có test khoá khớp). `ShopFlowRunner.DongTabShopAsync` có nhánh `catch … when (message chứa mốc)` ⇒ `KetQuaVePicker.KhacShop` (enum mới `:74`) + `LoiKhacShopKhiDongTab` (`:1188`), KHÔNG gửi lại. `OrdersBridgeSession.cs:2910` (sau shop chạy trọn) và `:2971` (sau shop hỏng) ⇒ `KetQuaDungVong(CauKhacShopKhiDongTab(...), khacShopDaLuu: true)` ⇒ `AccountSession` dừng hẳn ngay (như đường đọc shop). `VaoThangBanHang.CauKhacShopKhiDongTab` (`:113`). Test C# rig: `closeShopTab` gửi đúng 1 lần, `KhacShopDaLuu`, không mở lại trình duyệt, không còn log "không gửi đi được"; đối chứng: lỗi `error` khác của closeShopTab vẫn đi đường cũ (3 lần, không cờ); test khoá mốc trong JS; test node cập nhật regex. |
| 4 NHẸ | Form + nút Quên | (a) `ShopDaLuuText` làm mới: `AccountsViewModel.KetQua.cs:679` (mỗi `ShopListChanged` của tài khoản đang mở — đúng lúc phiên ghim shop lần đầu) + `AccountsViewModel.Phien.cs:4022` (`UpdateSelectedSessionStatus` — mỗi thay đổi trạng thái phiên, tức sau mỗi vòng) + khi chọn tài khoản (có sẵn). (b) `CoTheQuenShop` (`Form.cs:80`) bám `_kieuDaLuuDangMo` = kiểu ĐÃ LƯU (nạp ở `LoadIntoForm`), không bám combo. (c) `CauTuChoiQuenShop` (`:349`) phân biệt: phiên chạy ⇒ "Dừng phiên…"; cửa sổ Mở list shop còn mở ⇒ "Đóng cửa sổ 'Mở list shop' của tài khoản này trước khi quên shop đã lưu."; lát cắt đang chạy ⇒ câu riêng. (d) `VaoThangBanHang.HuongDanGoKhacShop` (`:107`) viết rõ thứ tự: "…đăng nhập đúng shop; nếu shop đã lưu là sai thì **đóng cửa sổ Mở list shop trước rồi bấm 'Quên shop đã lưu'**" — dùng cho cả đường đọc shop lẫn đường đóng tab. |
| 5 NHẸ | Quên: kiểm lại sau hộp xác nhận | `Form.cs:453`: sau `await XacNhanQuenShop` gọi lại `TuChoiQuenShopLucNay(id)` (đọc trạng thái THẬT mỗi lần), từ chối thì không xoá. Test: hộp xác nhận (giả) bật một lát cắt giữ hồ sơ giữa chừng rồi trả "Đồng ý" ⇒ shop_id còn nguyên + `ErrorMessage`. |

**Đột biến đợt 4:** C# 12/12 đỏ — F1 đổi tên không chặn · F2 captcha không đổi trạng thái · F3 lỗi địa chỉ không đổi · F4 ngoại lệ không đổi · F5 trạng thái ghép lại "thử lại sau" · F6 DongTab không nhận ra khác shop · F7 RunAll bỏ nhánh khác shop khi đóng tab · F8 nút Quên bám combo · F9 Quên không kiểm lại sau hộp xác nhận · F10 sai câu cửa sổ Mở list shop · F11 shop đã lưu không tự làm mới · F12 hướng dẫn sai thứ tự. (F12 ban đầu chỉ bị test rig bắt vì test hàm thuần dùng `IndexOf` so thứ tự mà không khẳng định chuỗi CÓ mặt — `-1 < x` luôn đúng; đã thêm `Assert.Contains`.) JS: bỏ mốc "khác shop đang chạy" khỏi câu lỗi ⇒ test node đỏ. Đã khôi phục sau mỗi lượt.

**Test cũ sửa kỳ vọng:** `QuenShopDaLuu_HienDungVaXoaShopId…` (câu từ chối lát cắt), `VongVaoThangLoi_TrangThaiDoiThanhLoi…` + `CauTrangThaiVongVaoThangLoi…` (helper đổi tên/nội dung), `CauShopKhacDaLuu_…` (thứ tự hướng dẫn). `GiaExtension` trả thêm `readReturnRequests` rỗng mặc định (vòng nền bật bước trả hàng; không có thì mỗi shop treo 90s).

**Lệch / chưa chắc:**
- Câu từ chối đổi tên đăng nhập là câu đã chỉnh chứ không phải nguyên văn câu đổi kiểu (xem mục 1).
- Số 145 test loại bởi filter "Flash" lớn hơn con số 22 test treo mà điều phối viên nêu: filter khớp theo SUBSTRING trong tên đầy đủ nên gạt cả lớp `Flash*Tests` và test có "Flash" trong tên hàm; chưa tách riêng 22 test treo.
