# Plan: Nạp extension Product Man vào Brave của check đơn + báo shop 0 đơn lên Hub

- **Ngày:** 2026-11-27
- **Trạng thái:** đợt 4 (chốt) xong — CHỈ nạp Product Man ở "Mở list shop"; sửa 1 VỪA + 5 NHẸ của phản biện đợt 3; code + test xanh, chờ nghiệm thu lại; chưa chạy thật trên Brave (xem "Đợt 4")
- **Người lập:** phiên chính · **Người thực thi:** `opus-dev` → `nghiem-thu` → `phan-bien`

## 1. Bối cảnh & mục tiêu

Hai yêu cầu của user, đi tiếp sau việc `plans/2026-11-27-vao-thang-banhang-check-don.md` (chưa commit, cùng cây làm việc):

**A. Product Man không thấy shop của tài khoản vào thẳng để ghép.**
- Màn "Đồng bộ Shopee" của Product Man lấy danh sách "shop check đơn" từ Hub `GET seller-shops/orders-shops`, tức
  `HubDatabase.ListShops()` (bảng `shops` SQLite của Hub) — `server/Shopee.Hub.Web/Api/SellerShopEndpoints.cs:62`.
- Hub chỉ tạo dòng `shops` khi client đẩy đơn: `POST orders/push` → `GetOrCreateShopByUsername(username, name)`
  (`server/Shopee.Hub.Web/Api/ClientApiEndpoints.cs:~290-300`). Gói có `Orders` rỗng vẫn hợp lệ (chỉ `null` mới 400).
- Shop chưa có đơn (vd shop test `ngxuanmui`, shop_id 214522044, đã vào thẳng thành công, đọc 0 đơn) ⇒ app không
  đẩy gì ⇒ Hub không biết shop ⇒ Product Man không ghép được. Shop subacc 0 đơn cũng bị y như vậy.
- Đường đẩy phía client: `suite/Shopee.Suite/Infrastructure/OrdersModuleHost.HubPush.cs` (`services.PushOrdersToHub`,
  nhóm theo `ShopLogin`, `ShopUsername = ShopName = nhãn shop`).

**B. Nạp extension Product Man (`workspace/extensions/shopee-seller-sync`, tên "Shopee Seller Sync") vào Brave mà
check đơn mở — cho MỌI luồng check đơn, cả subacc lẫn vào thẳng** (user chốt). Mục đích: khi user dừng check đơn,
bấm "Mở list shop" (cửa sổ Brave để nguyên), user bấm "Đồng bộ SP" của extension để đồng bộ shop với Product Man.
- **Không bắt user nhập token**: app tự lấy URL Hub + token đang dùng (giống Harvest: app truyền cấu hình Hub cho
  extension — `workspace/extensions/shopee-harvest/background.js:~984-1030`, khoá `hubAuto`).
- Extension seller-sync hiện đọc cấu hình ở `chrome.storage.local["hubSettings"]` (`background.js:48`, user nhập ở
  popup/options). Kiểm shape `{url, token, ...}` trong `hub-client.js`/`options.js`.
- Brave của check đơn mở không CDP qua `OrdersBridgeLauncher.Launch` (`orders/XuLyDonShopee.Core/Services/
  OrdersBridgeLauncher.cs`): chép `shopee-orders` ra thư mục GUID mới mỗi lần (né cache SW MV3) → `PocCleanLauncher.Open
  (userDataDir, startUrl, extPath)` → `--load-extension`. `BraveArgs.LoadExtension` nhận nhiều path ngăn bởi dấu phẩy
  (`shared/Shopee.Toolkit/Browser/BraveArgs.cs:129`).
- Extension `shopee-orders` được build Suite chép ra `$(OutDir)extensions\shopee-orders` (`suite/Shopee.Suite/
  Shopee.Suite.csproj:57-72`); tìm thấy qua `BraveLaunchArgs.ResolveOrdersBridgeExtension()` (cạnh app hoặc trong repo).
- Orders Core KHÔNG ref `Shopee.Core` (không biết Hub) — cấu hình Hub phải do shell Suite rót vào qua hook của
  `AppServices` (khuôn y như `PushOrdersToHub`). Suite có `CoordinationRuntime` (`suite/Shopee.Core/Coordination/
  CoordinationRuntime.cs`, `HubClientConfig {BaseUrl, ApiToken}`).
- **Việc "gắn video" của seller-sync đã code xong nhưng CHƯA commit, user chưa test** — cây `workspace/extensions/
  shopee-seller-sync` đang có nhiều file `M`/`??` của việc đó. User cho phép làm tiếp trên nền đó.

## 2. Phạm vi

- **Làm:**
  - A: mỗi phiên, mỗi shop đọc được trong vòng check đơn (subacc + vào thẳng) được "báo danh" lên Hub kể cả khi 0 đơn.
  - B: nạp thêm seller-sync vào MỌI Brave do check đơn mở (vòng chạy, mở lại giữa vòng, lát cắt, "Mở list shop",
    "Chạy thử"…, mọi đường đi qua `OrdersBridgeLauncher.Launch`), kèm cấu hình Hub do app cấp.
  - Sửa seller-sync TỐI THIỂU: đọc cấu hình Hub do app cấp khi chạy trong Brave của check đơn.
  - Chống nút nổi của seller-sync cản các cú bấm tự động của check đơn (xem bước 4).
  - Build Suite chép seller-sync ra cạnh app (`extensions\shopee-seller-sync`) để bản phát hành có.
- **Không làm:**
  - Tự bấm "Đồng bộ SP" / tự đồng bộ — user bấm tay.
  - Sửa phần gắn video, xoá SP, hiển thị bản nháp của seller-sync. Không đổi hành vi seller-sync khi cài tay trên
    Brave thường của user (không có cấu hình app cấp ⇒ y như cũ).
  - Sửa Hub server.
  - Commit.

## 3. Các bước thực hiện

1. **A — báo danh shop lên Hub.**
   - Hook đẩy hiện có (`PushOrdersToHub`) hoặc hook mới cùng khuôn (vd `BaoDanhShopLenHub(accountId, shopLogin,
     shopName, ct)`) gửi `OrdersPushRequest { ShopUsername = nhãn shop, ShopName = nhãn, Orders = [] }`. Kiểm
     `HubClient.PushOrdersAsync` không chặn danh sách rỗng.
   - Gọi ở phía App (AccountSession / nơi nhận `onShopListRead` hoặc sau khi một shop chạy xong) cho từng shop của
     vòng, **mỗi nhãn shop một lần mỗi phiên app** (nhớ trong bộ nhớ, không spam log Hub mỗi vòng); lỗi/Hub offline thì
     để lần vòng sau thử lại (không đánh dấu đã báo). Best-effort, chạy nền, không chặn vòng check đơn, có log.
   - Nhãn phải TRÙNG đúng nhãn mà đường đẩy đơn dùng (subacc: `LoginName` của picker, fallback như cũ; vào thẳng: tên
     đăng nhập tài khoản) — Hub so `COLLATE NOCASE`, đừng đẻ 2 shop.
   - Tài khoản/shop bị chặn vì khác shop (`KhacShopDaLuu`) thì KHÔNG báo danh.
2. **B1 — tìm extension seller-sync.** Resolver cùng khuôn `ResolveOrdersBridgeExtension`: cạnh app
   (`<AppDir>\extensions\shopee-seller-sync`) rồi tới repo (`workspace/extensions/shopee-seller-sync`). Không thấy →
   log cảnh báo một lần, mở Brave CHỈ với `shopee-orders` như cũ (KHÔNG được làm hỏng check đơn).
   `Shopee.Suite.csproj` thêm item chép seller-sync ra `$(OutDir)` và `$(PublishDir)` (đường dẫn tương đối từ
   `RepoRoot` sang `..\workspace\extensions\shopee-seller-sync`); loại thư mục `tests/` và file không cần chạy nếu gọn.
3. **B2 — chép + cấu hình + nạp.**
   - Chép seller-sync ra thư mục GUID mới mỗi lần (cùng lý do cache SW như shopee-orders; dọn bản cũ như
     `PrepareFreshExtensionCopy`, thư mục gốc riêng, vd `%TEMP%\shopee-seller-sync-bridge`). Tên thư mục KHÔNG chứa
     `shopee-orders` (để không lẫn nhận diện của `KillBrowsersOnProfile`) — kiểm `BrowserProfileGuard` vẫn kill đúng
     Brave của hồ sơ.
   - Ghi file cấu hình do app cấp vào bản chép (vd `app-config.json`: `{ hubUrl, hubToken, machineId? , source:
     "orders-app" }` — theo shape mà seller-sync cần). Cấu hình lấy qua hook `AppServices` do Suite rót
     (`OrdersModuleHost`): từ `CoordinationRuntime` (client config đang hoạt động; máy chạy server nội bộ thì URL
     localhost như `CoordinationRuntime.cs:~125`). Hub chưa cấu hình → không ghi file (extension vẫn nạp, như cài tay).
   - `--load-extension=<orders>,<seller-sync>`; giữ nguyên các cờ khác. Test khoá chuỗi tham số và thứ tự.
   - Token KHÔNG được ra log (log chỉ ghi "đã cấp cấu hình Hub cho extension Product Man: <url>").
4. **B3 — nút nổi seller-sync không được cản cú bấm tự động.**
   - Khảo sát: nút nổi của seller-sync (host element + shadow root `closed`, `content.js:~1134`) nằm ở đâu, có đè các
     toạ độ mà `shopee-orders` bấm bằng `trustedClick` (Chi tiết ở picker, nút trong trang đơn/địa chỉ/in phiếu/trả hàng)
     không.
   - Cách chặn đề xuất (không sửa seller-sync): khi `shopee-orders` đang LÁI tab (các lệnh cấp shop/đơn), chèn CSS ẩn
     host element của seller-sync (`display:none !important` hoặc `pointer-events:none`) trên tab đó; ở chế độ
     "Mở list shop" (dừng để user thao tác) thì KHÔNG ẩn. Hoặc cách tương đương thợ thấy chắc hơn — ghi rõ lý do.
   - Nếu cú bấm của `shopee-orders` đã kiểm `elementFromPoint` trúng đích thì ghi rõ, vẫn phải chứng minh nút nổi không
     làm hỏng luồng.
5. **B4 — seller-sync đọc cấu hình app cấp (sửa tối thiểu).**
   - Khi background cần cấu hình Hub: nếu `chrome.storage.local["hubSettings"]` (user nhập) CÓ thì dùng như cũ; nếu
     KHÔNG có thì đọc `chrome.runtime.getURL("app-config.json")` (không có file → `{}` như cũ). Hoặc ngược thứ tự nếu
     thợ thấy hợp lý hơn — chốt và ghi lý do (gợi ý: cấu hình app cấp nên THẮNG khi có, vì bản chép mới mỗi lần nên
     storage luôn rỗng; nhưng không được ghi đè dữ liệu user đã nhập ở Brave thường).
   - Kiểm mọi chỗ đọc cấu hình (background, popup, options, video-client nếu có) đều đi qua cùng một hàm.
   - Quyền host: URL Hub phải nằm trong `host_permissions` (đang có `api.schedra.net`, `localhost`, `127.0.0.1`). URL
     khác → log/hiện rõ, không im lặng.
   - Test node (khuôn `tests/*.test.mjs` sẵn có): có file / không file / storage có sẵn / JSON hỏng.
   - Liệt kê CHÍNH XÁC các dòng đã thêm vào seller-sync trong báo cáo (để user tách khỏi việc gắn video lúc commit).
6. **Test C#**: resolver (có/không seller-sync), tham số `--load-extension` 2 path, file cấu hình ghi đúng / không ghi
   khi Hub chưa cấu hình / không lộ token ra log, báo danh shop 0 đơn (một lần mỗi phiên, lỗi thì thử lại, không báo
   khi khác shop, nhãn khớp đường đẩy đơn), đường "Mở list shop" có nạp seller-sync.

## 4. Tiêu chí nghiệm thu

- [ ] Build `orders/XuLyDonShopee.App` + `ShopeeSuite.sln` 0 lỗi, **0 warning** (dotnet ở `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe`).
- [ ] Test orders xanh (trừ các test treo/đỏ sẵn đã ghi sổ P-20261127-12/13), test mới cho A và B.
- [ ] `node --test "tests/*.test.mjs"` xanh ở cả `suite/extensions/shopee-orders` và `workspace/extensions/shopee-seller-sync`.
- [ ] Build Suite (Release) ra `extensions\shopee-seller-sync` cạnh app.
- [ ] Không có seller-sync / Hub chưa cấu hình → check đơn chạy y như trước.
- [ ] Gói tin cầu nối của luồng subacc KHÔNG đổi (ngoài phần ẩn nút nổi nếu chọn cách đó — khai rõ).
- [ ] Token không xuất hiện trong log / file nào ngoài bản chép tạm.
- [ ] Chỉ sửa: `suite/orders`, `suite/extensions/shopee-orders`, `suite/suite/Shopee.Suite` (csproj + host hook),
      `workspace/extensions/shopee-seller-sync` (phần đọc cấu hình + test), plan này. Không commit.

## 5. Rủi ro & lưu ý

- Luồng subacc đang chạy thật: thêm extension thứ hai vào Brave là thay đổi môi trường (thêm content script MAIN world
  `page-bridge.js` ở document_start — chỉ bọc fetch khi bật "watch"; nút nổi; `tabs` permission). Soi kỹ có gì can
  thiệp trang/anti-bot không.
- `BrowserProfileGuard`/`KillBrowsersOnProfile` nhận diện Brave của cầu nối theo chuỗi `shopee-orders` trong dòng lệnh —
  thêm path thứ hai không được làm trượt nhận diện.
- Hai extension cùng gắn `chrome.debugger`? (seller-sync gắn video có dùng debugger không — kiểm; nếu có, chỉ khi user
  chạy gắn video).
- Token nằm trong file ở `%TEMP%` (bản chép) — chấp nhận như hồ sơ trình duyệt; dọn bản chép cũ mỗi lần mở.
- Việc gắn video chưa commit trong seller-sync: chỉ thêm, không sửa lại logic của việc đó.

---

## Báo cáo thực thi

**Trạng thái:** code xong; build + test xanh (trừ 1 test cũ đỏ sẵn); CHƯA chạy thật trên Brave/tài khoản thật. Không commit, không stash, không đụng `server/`, `workspace/src`, `SO-TAY.md`.

### File đã sửa / tạo

| File | Việc |
|---|---|
| `suite/orders/XuLyDonShopee.Core/Services/ProductManExtension.cs` (mới) | `HubExtensionConfig` (record, `ToString` che token; `ChonTuCauHinhDangDung` — pure, `:23`); `ProductManExtension.ChepBanMoi` (`:95`: chép ra `%TEMP%\shopee-seller-sync-bridge\sync-<guid>`, bỏ `tests/` + README, dọn bản cũ, ghi `app-config.json`, **không ném**); `GhiCauHinhHub` (`:141`); `ChuanHoaUrlHub` (`:188`), `HostPermissionsPhuUrl` (`:227`), `DungNoiDungCauHinh` (`:180`), `CanhBaoThieuMotLan` (`:79`). |
| `.../Core/Services/BraveLaunchArgs.cs` | `ResolveProductManExtension` (`:202`, thử `extensions/` rồi `workspace/extensions/` ở mỗi cấp cha); `ResolveExtensionByName(name, startDir, params goc)` (`:209`, nhận thư mục gốc để test); `BuildCleanPocArgs(…, IReadOnlyList<string> extensionPaths, …)` (`:165`, `--load-extension=a,b`; bản một path gọi sang bản này `:157`). |
| `.../Core/Services/PocCleanLauncher.cs` | Overload `Open(userDataDir, startUrl, IReadOnlyList<string>)` (`:25`). |
| `.../Core/Services/OrdersBridgeLauncher.cs` | `Launch(…, HubExtensionConfig? hub = null)` (`:17`) gọi `ChuanBiExtension` (`:47`, `internal`: orders ĐỨNG ĐẦU, Product Man sau, thiếu/lỗi thì chỉ orders) rồi `PocCleanLauncher.Open(…, duongDanExt)`; `CopyDirectory(…, boQua)` (`:89`). |
| `.../Core/Services/OrdersBridgeSession.cs` | Tham số cuối ctor `layCauHinhHub` (`:621`), field `:527`, `StartBridgeAndLaunch` truyền `LayCauHinhHubAnToan()` (`:697`; `:703` bọc try/catch, chỉ log `ex.Message`); `KhoaShop` `internal` → `public` (`:1686`, để App dùng đúng nhãn, không chép lần thứ ba). |
| `.../App/Services/BaoDanhShopHub.cs` (mới) | Báo danh shop 0 đơn: mỗi nhãn một lần mỗi phiên app (so không phân biệt hoa/thường), lỗi/Hub offline thì KHÔNG đánh dấu + dừng cả danh sách, chặn đồng thời, hạn 30s/lần, chạy nền (`BaoNen`). |
| `.../App/Services/AppServices.cs` | Hook `BaoDanhShopLenHub` (`:181`), `BaoDanhShop` (`:184`, dựng ở `:553`), hook `LayCauHinhHubChoExtension` (`:192`). |
| `.../App/Services/AccountSession.cs` | `BaoNen` trong `onShopListRead` (`:547`); `layCauHinhHub:` truyền vào phiên (`:608`). |
| `.../App/ViewModels/AccountsViewModel.Phien.cs` | `DoDanhSachShopVaoLuoi` gọi `BaoNen` (`:3788`: "Mở list shop" + vòng KM/Combo/Flash); `TaoPhienCauNoi` truyền `layCauHinhHub:` (`:3883`). |
| `suite/suite/Shopee.Suite/Infrastructure/OrdersModuleHost.HubPush.cs` | Rót hook `BaoDanhShopLenHub` (`:76`, `PushOrdersAsync` với `Orders = []`) và `LayCauHinhHubChoExtension` (`:103`, URL từ `CoordinationRuntime.Client.BaseUrl`, token đi cặp). Không sửa `OrdersModuleHost.cs`. |
| `suite/suite/Shopee.Suite/Shopee.Suite.csproj` | `SellerSyncDir`/`SellerSyncExtFiles` (`:62`, `:69`) + `Copy` ở `BundleSuiteAssets` (`:75`) và `…Publish` (`:81`) ra `extensions\shopee-seller-sync`, loại `tests\` + `README.md`. |
| `suite/extensions/shopee-orders/nut-noi.js` (mới), `constants.js` (`:48-49`), `core.js` (`:23`), `background.js` (`:61`, `:70`, `:152`) | Ẩn nút nổi Product Man lúc cầu nối lái tab — xem quyết định 1. |
| `suite/extensions/shopee-orders/tests/moi-truong.mjs` (thêm `storage.session` có trạng thái + `scripting.insertCSS/removeCSS`), `tests/nut-noi.test.mjs` (mới, 12 test) | Test node. |
| `workspace/extensions/shopee-seller-sync/app-config.js` (mới), `background.js` (3 chỗ), `tests/app-config.test.mjs` (mới, 11 test) | Đọc cấu hình app cấp — liệt kê chính xác ở mục "Dòng đã thêm vào seller-sync". |
| `suite/orders/XuLyDonShopee.Tests/NapProductManTests.cs` (mới), `BaoDanhShopTests.cs` (mới) | Test C#. |

### Các bước đã làm (đối chiếu plan §3)

1. **A — báo danh.** Hook riêng `BaoDanhShopLenHub` cùng khuôn `PushOrdersToHub` (không nhét vào hook đẩy đơn: nó nhận lô đơn, báo danh thì không có đơn). Gọi ở HAI chỗ nhận danh sách shop: `AccountSession.cs:547` (vòng nền, vào thẳng + subacc) và `AccountsViewModel.Phien.cs:3788` ("Mở list shop" + vòng KM/Combo/Flash — đúng lúc người dùng sắp bấm "Đồng bộ SP"). "Chạy thử (bridge)" cố ý không gọi (nó không ghi DB). Nhãn = `OrdersBridgeSession.KhoaShop(shop).Trim()` = đúng nhãn `shop_login` đường đẩy đơn dùng (`OrdersBridgeSession.cs:~2819`) ⇒ cùng một dòng shop trên Hub. Shop bị chặn vì khác shop đã lưu KHÔNG báo: `DocDanhSachShopAsync` ném trước `onShopListRead` (có test vòng nền thật, đột biến E4 đỏ). `HubClient.PushOrdersAsync` không chặn danh sách rỗng; Hub chỉ 400 khi `Orders == null` (`ClientApiEndpoints.cs:~291`).
2. **B1 — resolver.** `BraveLaunchArgs.ResolveProductManExtension` (`:202`). Không thấy ⇒ `ChepBanMoi` trả null + log cảnh báo MỘT lần mỗi tiến trình, Brave mở chỉ với `shopee-orders`. csproj chép ra `$(OutDir)`/`$(PublishDir)` (`:75`, `:81`).
3. **B2 — chép + cấu hình + nạp.** `OrdersBridgeLauncher.Launch` → `ChuanBiExtension` → `--load-extension=<orders>,<seller-sync>` (thứ tự khoá bằng test). Tên thư mục `sync-<guid>` dưới `shopee-seller-sync-bridge` — KHÔNG chứa `shopee-orders`; dòng lệnh Brave vẫn chứa đường dẫn `shopee-orders` (extension đứng đầu) nên `BrowserProfileGuard.BuildProcessFilter` vẫn bắt đúng (test). `app-config.json` = `{url, token, source:"orders-app"}` (cùng shape `hubSettings` + `source`), UTF-8 không BOM. Log chỉ có URL (test: token không xuất hiện ở mọi nhánh, kể cả khi record bị ghi nguyên vào log).
4. **B3 — nút nổi:** `nut-noi.js` (xem quyết định 1).
5. **B4 — seller-sync:** `app-config.js` + `background.js`.
6. **Test C#/JS:** xem bên dưới.

### Dòng đã thêm vào seller-sync (để tách khỏi việc gắn video lúc commit)

Chỉ có **2 file MỚI hoàn toàn** + **1 file cũ bị sửa đúng 3 chỗ**. KHÔNG sửa `options.js`, `hub-client.js`, `manifest.json` (đã `cmp` với bản chụp trước khi sửa) và không đụng `popup.*`, `content.js`, `sync-core.js`, `page-bridge.js`, `README.md`.
- `workspace/extensions/shopee-seller-sync/app-config.js` — file mới, 60 dòng, toàn bộ của việc này.
- `workspace/extensions/shopee-seller-sync/tests/app-config.test.mjs` — file mới, 129 dòng, toàn bộ của việc này.
- `workspace/extensions/shopee-seller-sync/background.js` (file này đang lẫn việc gắn video — 3 chỗ của việc này):
  1. **Dòng 8** — thêm: `import { createHubSettingsLoader, APP_CONFIG_FILE, appConfigPermissionPattern, missingHostPermissionReason } from "./app-config.js";`
  2. **Dòng 49–54** — thay đúng một dòng cũ (`const hubSettings = async () => (await chrome.storage.local.get(SETTINGS_KEY))[SETTINGS_KEY] || {};`) bằng: 1 dòng comment + `const hubSettings = createHubSettingsLoader({ readStored: …, readAppFile: …, log: … });` (6 dòng gồm `});`).
  3. **Dòng 171–177** — thay case `HUB_TEST` hai dòng cũ (`case "HUB_TEST":` / `return testHub(await hubSettings());`) bằng khối `case "HUB_TEST": { const cfg = await hubSettings(); …kiểm quyền host của cấu hình app cấp…; return testHub(cfg); }`.
  Gỡ riêng việc này khỏi commit gắn video: `git diff -- workspace/extensions/shopee-seller-sync/background.js` sẽ lẫn cả video; cách sạch nhất là commit video trước, rồi commit `app-config.js` + `tests/app-config.test.mjs` + 3 chỗ trên cùng với phần C#.

### Kết quả build / test (số thật)

- `dotnet build orders/XuLyDonShopee.App/XuLyDonShopee.App.csproj`: **0 lỗi, 0 warning**. `dotnet build ShopeeSuite.sln` (cuối cùng, sau mọi sửa): **0 lỗi, 0 warning**.
- Release: `dotnet build suite/Shopee.Suite/Shopee.Suite.csproj -c Release -p:OutDir=<thư mục riêng>` **0 lỗi, 0 warning**; ra `extensions\shopee-seller-sync\` với 14 file (có `app-config.js`), KHÔNG có `tests\`, KHÔNG có `README.md`. (Dùng OutDir riêng vì `ShopeeSuite.exe` của bạn đang chạy khoá `bin\Release`.)
- `dotnet test orders/XuLyDonShopee.Tests` loại ĐÚNG hai lớp `FlashGoiKheNghiTests` + `FlashLichTuDongTests` (`FullyQualifiedName!~FlashGoiKheNghiTests&FullyQualifiedName!~FlashLichTuDongTests`): **2526 test, 2525 xanh, 1 đỏ = `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`** (UnauthorizedAccess `%TEMP%\profiles\1-brave`, đỏ sẵn ở baseline, đã ghi sổ). Lần chạy này testhost tự thoát (4 phút 28). Test mới: `NapProductManTests` + `BaoDanhShopTests` = **59 test** (2 lớp), xanh.
- `node --test "tests/*.test.mjs"` trong `suite/extensions/shopee-orders`: **40/40** (28 cũ + 12 mới, toàn bộ ở `tests/nut-noi.test.mjs`).
- `node --test "extensions/shopee-seller-sync/tests/*.test.mjs"` (từ `workspace/`): **398/398** (387 + 11 mới của `app-config.test.mjs`).
- Dọn sau chạy: 0 `testhost`, 0 Brave có `Temp\profiles`, đã xoá `%TEMP%\profiles` và mọi thư mục `xlds_*` (lớp test mới đã `ClearAllPools()` nên không để rác).

### Thử phá (đột biến → test đỏ) — 29 C# + 18 JS (8 seller-sync + 10 shopee-orders), tất cả đỏ

**C#** (mỗi lượt sửa một chỗ, build, chạy 2 lớp test mới, khôi phục — đã `cmp` bản khôi phục với bản gốc):
C1 join `,`→`;` → `BuildCleanPocArgs_HaiExtension…` · C2 resolver bỏ `workspace/extensions` → `Resolver_TrongRepoThat…`, `KhopExtensionThat…` · C3 chép cả `tests/` → `ChepBanMoi_ChepDayDu…` · C4 bỏ kiểm host_permissions → `ChepBanMoi_UrlNgoaiHostPermissions…` · C5 log token → `ChepBanMoi_TokenKhongBaoGioRaNhatKy…` · C6 tên thư mục chứa `shopee-orders` → `ChepBanMoi_ChepDayDu…` · C7 không dọn bản cũ → `ChepBanMoi_MoiLanMotThuMucMoi…` · C8 cảnh báo thiếu mỗi lần → `ChepBanMoi_ThieuNguon…` · C9 ghi BOM → `ChepBanMoi_ChepDayDu…` · C10 chấp nhận http ra ngoài máy → 3 test (`ChuanHoaUrlHub`×2, `UrlKhongHopLe`) · C11 Product Man đứng đầu → `ChuanBiExtension_ShopeeOrdersTruoc…` · C12 Launch chỉ mở `duongDanExt[0]` → `NoiDay_…` · C13 chọn token bỏ khớp URL → `ChonTuCauHinhDangDung…` · C14 `ToString` lộ token → `HubExtensionConfig_ToString_CheToken` + `TokenKhongBaoGioRaNhatKy` · C15 token rỗng vẫn ghi → `ChepBanMoi_TokenRong…` · D1 lỗi vẫn đánh dấu đã báo → `HubLoi_KhongDanhDau…` · D2 nhãn phân biệt hoa/thường → `NhanSoKhongPhanBietHoaThuong…` · D3 lỗi vẫn đi tiếp → `HubLoi_KhongDanhDau…` · D4 bỏ chặn báo đồng thời → `HaiLuongCungBaoMotNhan…` · D5 nhãn = ShopName → 5 test (kể cả vòng nền thật + `MoListShop_…`) · D6 báo lại mỗi vòng → 2 test · D7 hook ném thì ném tiếp → `HookNemLoi…` · D8 nuốt hủy chủ động → `HuyChuDong…` · D9 `BaoNen` chạy đồng bộ → `BaoNen_TraNgay…` · E1 AccountSession bỏ `BaoNen` → `VongNen_VaoThang_ShopKhongCoDon…` · E2 VM bỏ `BaoNen` → `MoListShop_DoDanhSachShopVaoLuoi…` · E3 AccountSession không truyền `layCauHinhHub` → `NoiDay_…` · E4 gọi `onShopListRead` TRƯỚC khi chặn khác shop → `VongNen_KhacShopDaLuu_KhongBaoDanh` · E5 `Launch` không truyền cấu hình → `NoiDay_…`.
(D4 ban đầu làm test TREO thay vì đỏ — đã thêm hạn 3s cho test rồi chạy lại: đỏ sạch. D9 cũng đã có hạn.)

**JS** seller-sync (`app-config.test.mjs`): J1 app thắng storage · J2 chấp nhận http ra ngoài máy · J3 đọc file mỗi lần · J4 cache storage · J5 log nội dung file · J6 background đọc storage trực tiếp · J7 HUB_TEST bỏ báo thiếu quyền · J8 sai tên file. **JS** shopee-orders (`nut-noi.test.mjs`): K1 detach vẫn ẩn · K2 trang mới bỏ qua "đã nhả" · K3 không lưu session · K4 không nạp session · K5 ẩn cả tab khác host · K6 ping cũng là "lái" · K7 background gọi nut-noi sau switch · K8 wake nào cũng chèn · K9 CSS lệch z-index · K10 không nuốt lỗi một tab (ban đầu SỐNG — vì vòng gọi ngoài đã có try/catch; đã thêm test "một tab hỏng không cản tab còn lại" rồi chạy lại: đỏ). Mọi file đã khôi phục (chạy lại toàn bộ test sau đó: 40/40, 398/398).

### Quyết định tự chốt

1. **Chặn nút nổi — ẩn bằng `chrome.scripting.insertCSS` khi cầu nối đang lái, hiện khi nhả.** Khảo sát: nút nổi là một `div` gắn vào `<body>`, `position:fixed; left:12px; bottom:12px; z-index:2147483000`, shadow root `closed` (`seller-sync/content.js:1132-1134`), không có id/class. Cú bấm của shopee-orders tính toạ độ từ rect rồi bắn `trustedClick`; chỉ `flow-flashsale.js:3177,3380` và `page-funcs.js:639` kiểm `elementFromPoint` — còn lại KHÔNG có lưới nào bắt được nếu nút đè lên đích. Nên chặn từ gốc. Cách làm: mặc định = ĐANG LÁI = ẩn (CSS `body > div[style*="2147483000"]{display:none!important}` chèn vào mỗi trang banhang vừa nạp qua gói `wake` đầu tiên của content.js); mọi lệnh C# (trừ `ping`/`start`) coi là lái; lệnh `detachDebugger` (C# gửi đúng một lần cuối "Mở list shop", `OrdersBridgeSession.ThuNhaDebuggerAsync`) = NHẢ ⇒ gỡ CSS ở mọi tab banhang. Vì sao `insertCSS` mà không chèn `<style>`: không để lại phần tử nào trong DOM trang (không thêm dấu vết cho anti-bot). Trạng thái "đã nhả" lưu `chrome.storage.session` (SW MV3 dậy lại không giấu nút của người dùng). Không sửa Product Man; chọn theo z-index nên có test đọc `content.js` thật của Product Man để khoá khớp (đổi bên đó mà quên bên này ⇒ đỏ). Không đổi gói tin C#↔extension nào (0 packet mới).
2. **Ưu tiên cấu hình: người dùng tự nhập (đủ url+token) THẮNG, rồi tới app cấp, rồi như cũ** (ngược gợi ý của plan). Trong Brave của check đơn hai thứ tự cho cùng kết quả (bản chép mới mỗi lần ⇒ extension ID mới ⇒ storage luôn rỗng). Khác nhau chỉ khi người dùng CỐ Ý gõ vào trang Cài đặt trong phiên: thứ tự "app thắng" sẽ lặng lẽ bỏ qua cái họ gõ và nút "Kiểm tra kết nối" thử thứ khác với cái họ nhìn thấy. Storage dở dang (thiếu token) không che cấu hình app.
3. **Chỗ gọi báo danh:** hook riêng ở App tại `onShopListRead` của vòng nền và `DoDanhSachShopVaoLuoi` (xem bước 1). Không đặt ở `PushOrdersToHub`/`HubOutbox` vì chúng chỉ chạy khi có đơn. Dừng cả danh sách khi gặp lỗi đầu tiên.
4. **Cấu hình Hub lấy từ client ĐANG HOẠT ĐỘNG:** URL = `CoordinationRuntime.Client.BaseUrl`; token = server nội bộ nếu client trỏ `http://localhost:<cổng server>`, còn lại token client đã lưu NẾU URL đã lưu khớp URL đang dùng; không khớp ⇒ không cấp (thà thiếu còn hơn cấp token của Hub khác). Không đụng `Shopee.Core` (ngoài phạm vi) nên `CoordinationRuntime.ResolveClientConfig` (private) không dùng được — luật chọn ở `HubExtensionConfig.ChonTuCauHinhDangDung` (pure, có test).
5. **URL ngoài quyền host:** C# đọc `host_permissions` từ manifest của bản chép (không chép tay danh sách) và KHÔNG ghi file nếu URL ngoài (hoặc không phải https / http-localhost), log rõ URL + lý do. Phía extension cũng chặn: `HUB_TEST` báo "URL Hub do app cấp (…) không nằm trong quyền…" thay vì lỗi mạng mơ hồ.
6. `KhoaShop` thành `public` thay vì chép biểu thức thêm lần thứ ba (comment của nó đã cảnh báo hai bản chép từng trôi nhau).
7. Không sửa `options.js` (form nhập tay): trong Brave của check đơn ô URL/token hiển thị TRỐNG dù extension đang dùng cấu hình app cấp; "Kiểm tra kết nối" vẫn đúng.

### Điểm cần nhìn khi chạy thật

- **Rủi ro lớn nhất — Product Man tự gọi API ở MỖI lần nạp trang banhang:** `content.js:1432` `checkDeleteLive()` ⇒ đọc `shop_info` của Shopee (GET kèm `SPC_CDS`) + hỏi Hub (kèm token). Vòng check đơn nạp trang hàng trăm lần/vòng ⇒ thêm lưu lượng tới Shopee/Hub và thêm một client có token chạy trong cùng Brave. Theo dõi số captcha / số lần Brave bị `/verify` so với trước khi nạp thêm extension. `page-bridge.js` (MAIN world, `document_start`) chỉ bọc `fetch` khi bật "watch" (gắn video) — không bật trong luồng này. Product Man KHÔNG dùng `chrome.debugger` (grep 0) nên không tranh debugger với shopee-orders.
- Brave mở ra có đủ HAI extension ("Shopee Orders Bridge" + "Shopee Seller Sync") ở `brave://extensions`, và cầu nối vẫn nối (`ready`) như cũ.
- Nút "Đồng bộ SP" **ẩn** trong lúc app lái (vòng chạy) và **hiện** sau khi "Mở list shop" xong (`detachDebugger`). "Chạy thử (bridge)" và các lối không gửi `detachDebugger` sẽ KHÔNG hiện nút (chưa kiểm lối nào ngoài "Mở list shop" có gửi nó).
- Bấm "Kiểm tra kết nối" trong trang Cài đặt Product Man (ô trống là bình thường) ⇒ phải báo "Kết nối Hub được, token đúng" mà không nhập gì. Rồi "Đồng bộ SP" ⇒ shop xuất hiện ở Product Man (danh sách "shop check đơn" của Hub) kể cả shop 0 đơn (ví dụ `ngxuanmui`, shop_id 214522044).
- Nhật ký phải có: "Đã cấp cấu hình Hub cho extension Product Man: <url>" mỗi lần mở Brave, và "Đã báo danh shop "<nhãn>" lên Hub" **một lần** mỗi nhãn mỗi lần mở app. Nhãn vào thẳng = tên đăng nhập; subacc = login shop của picker. Hub log: `orders/push shop=<nhãn> … +0 mới`.
- Cấu hình có thể chạm: Hub chưa cấu hình ⇒ KHÔNG có file cấu hình, extension như cài tay; log thiếu extension chỉ hiện MỘT lần mỗi tiến trình.
- Token nằm trong `%TEMP%\shopee-seller-sync-bridge\sync-<guid>\app-config.json` và ở lại tới lần mở Brave kế tiếp (mới dọn) — kể cả sau khi tắt app (như hồ sơ trình duyệt).
- Bản phát hành: csproj chép từ `..\workspace\extensions\shopee-seller-sync` (cạnh `suite/` trong monorepo). Publish từ checkout chỉ có `suite/` ⇒ không có extension, build vẫn xanh, app chạy như cũ và log cảnh báo MỘT lần.
- Chưa chứng minh trên Brave thật: (a) `insertCSS` thật sự giấu nút nổi thật (chỉ có môi trường giả + khoá khớp selector với nguồn của nút); (b) fetch `chrome.runtime.getURL("app-config.json")` từ service worker (cách chuẩn, không cần `web_accessible_resources`); (c) hai extension cùng `--load-extension=a,b` (cờ chuẩn; test chỉ khoá chuỗi).

### Lệch / chưa chắc

- Plan nói "Hook đẩy hiện có hoặc hook mới": chọn hook mới (lý do ở quyết định 3).
- `Launch` không kiểm `Process` có sống hay Brave có thật sự nạp được extension thứ hai — nếu Product Man lỗi manifest thì Brave bỏ qua nó và check đơn vẫn chạy; app không biết.
- Không có test cho lambda hook ở Suite (`OrdersModuleHost.HubPush.cs:76,103`): `Shopee.Suite.Tests` ngoài phạm vi được giao; logic chọn cặp URL/token đã tách ra hàm pure có test.
- `LayCauHinhHubAnToan` (try/catch quanh hook) là `private`, không có test trực tiếp.

## NGOÀI PHẠM VI — đề nghị ghi sổ

- VỪA · Product Man gọi `shop_info` của Shopee + Hub ở MỖI lần nạp trang banhang (`checkDeleteLive` ngay lúc khởi động) — khi chạy dưới app check đơn (hàng trăm lần nạp/vòng) là lưu lượng thừa và thêm một đường mang token Hub; nên có công tắc "im lặng khi chạy dưới app" (đọc từ `app-config.json`) · `workspace/extensions/shopee-seller-sync/content.js:1432` (gọi), `:588` (hàm) · bằng chứng: đọc `checkDeleteLive` (`SELLER_SYNC_COOKIES` → `fetchJson` shop_info → `getPending`/`getUnconfirmed` tới Hub).
- NHỎ · Trang Cài đặt Product Man hiển thị ô URL/token TRỐNG trong Brave của check đơn dù đang dùng cấu hình app cấp (dễ hiểu nhầm là chưa cấu hình) · `workspace/extensions/shopee-seller-sync/options.js:19` (`load`).
- NHỎ · README của Product Man chưa nhắc `app-config.json` / cách app check đơn cấp cấu hình (README đang lẫn việc gắn video chưa commit) · `workspace/extensions/shopee-seller-sync/README.md`.
- NHỎ · `orders/CLAUDE.md` chưa nhắc: nạp extension phụ Product Man vào Brave của cầu nối + báo danh shop lên Hub (cộng thêm mục "vào thẳng banhang" đã ghi ở plan trước) · `suite/orders/CLAUDE.md` mục "Cầu nối extension".
- NHỎ · Khi app CHƯA cấu hình Hub, extension trong Brave của check đơn không có cấu hình (đúng thiết kế) và hiện "Chưa cấu hình Hub (URL / token) — mở Cài đặt của extension" mà không nói rằng nguyên nhân là app chưa nối Hub · `workspace/extensions/shopee-seller-sync/hub-client.js:97` (câu `nocfg`).
- NHẸ · `suite/release-suite.cmd` + `Shopee.Suite.csproj` giờ phụ thuộc đường `..\workspace\…` tồn tại lúc build/publish; không có kiểm tra "thiếu thì cảnh báo ở build" (chỉ im lặng) · `suite/suite/Shopee.Suite/Shopee.Suite.csproj:62-69`.

---

## Đợt 2 — chế độ im lặng (`quietAuto`) + nút "Kiểm yêu cầu xoá" + chữ nguồn cấu hình

**Trạng thái:** code xong; build/test xanh (trừ 1 test cũ đỏ sẵn); CHƯA chạy thật trên Brave. Không commit; không đụng `ShopeeSuite.exe` đang chạy của user (Release build vào `OutDir` riêng); không sửa test cũ của việc gắn video trừ 1 dòng ở `extension-files.test.mjs` (xem dưới).

### Việc đã làm (đối chiếu yêu cầu 1–7)

1. **Công tắc `quietAuto` trong `app-config.json`.** App luôn bật. File **luôn được ghi** (`ProductManExtension.GhiCauHinh` `:147`, `DungNoiDungCauHinh` `:193`), kể cả khi Hub chưa cấu hình / URL không hợp lệ / URL ngoài `host_permissions` (khi đó chỉ thiếu `url`/`token`): `{"source":"orders-app","quietAuto":true[,"url":…,"token":…]}`. **Fail-closed:** không ghi nổi file ⇒ `ChepBanMoi` trả `null` ⇒ KHÔNG nạp Product Man (thiếu công tắc thì nó tự gọi Shopee/Hub mỗi lần nạp trang), log nói rõ. Phía extension chỉ coi là im lặng khi đúng boolean `true`; JSON hỏng / không phải object ⇒ KHÔNG im lặng (như không có file).
2. **Rà mọi lượt tự gọi** (đọc hết `content.js`, `background.js`, `video-run.js`, `page-bridge.js`, `popup.js`):
   - `content.js` khi nạp trang: `mount`/`render`/`showSavedResult` (cục bộ); `videoHello()` (chỉ gửi tin cho background, KHÔNG ra mạng; chỉ làm việc khi có lượt gắn video do user bấm đang dở); **`checkDeleteLive()` = lượt tự gọi duy nhất ra mạng** (đọc cookie cục bộ → `shop_info` của Shopee → Hub ×2). Đã gác.
   - Các `setInterval`/`setTimeout` còn lại của content/background (nhịp giữ khoá, nhịp gắn video, hẹn giờ tải lại, `videoRunner.heartbeat/resume`) chỉ chạy trong lượt do user bấm hoặc chỉ đụng storage/khoá cục bộ — không cái nào tự gọi Shopee/Hub. `background.js` không có `chrome.alarms` / `onUpdated` / `onInstalled` / `onStartup` / `webNavigation` (test khoá). `page-bridge.js` chỉ bọc `fetch` khi gắn video bật "watch". Popup mở ra thì tự gọi `SELLER_DELLIVE_CHECK` — cũng đã gác (mục 2b).
   - Điểm gác duy nhất: `checkDeleteLive({ manual })` — lượt không `manual` dừng trước khi gọi Shopee/Hub nếu im lặng. Mọi lời gọi còn lại mang `manual: true` (nút kiểm ở popup; nối tiếp thao tác của user: sau xoá xong / sau "Xác nhận lại").
   - **Còn một việc cục bộ ở lượt tự động:** tin `SELLER_SYNC_COOKIES` (đọc `chrome.cookies` ở background, không ra mạng) vẫn gửi TRƯỚC điểm gác — giữ nguyên thứ tự vi mô mà 2 test cũ của việc gắn video (`delete-live-content.test.mjs`) đang nhạy (đã thử hỏi chế độ trước cookie: lệch 1 tick làm 2 test cũ đỏ; đặt như hiện tại thì 0 test cũ phải sửa). Test khoá: lúc nạp trang ở chế độ im lặng chỉ được gửi `SELLER_APP_MODE`, `SELLER_SYNC_COOKIES`, `SELLER_VIDEO_HELLO`; 0 `fetch`; 0 tin `SELLER_DEL_REQ_*` / `SELLER_SYNC_PUSH`.
2b. **Thao tác user tự bấm vẫn chạy** (test chạy thật trong chế độ im lặng): "Đồng bộ SP" (`SELLER_SYNC_RUN` → đọc `shop_info`, đẩy Hub), "Xem & xoá" (`SELLER_DELLIVE_PREPARE`), chuẩn bị xoá/hiển thị bản nháp (`SELLER_DELETE_PREPARE` đọc bản nháp thật, `SELLER_PUBLISH_PREPARE`), gắn video (`SELLER_VIDEO_STATUS`; `videoHello` giữ nguyên nên lượt gắn video đi tiếp qua các lần chuyển trang). **Khối "Xoá SP theo yêu cầu app":** nút nổi KHÔNG có lối bấm tay để kiểm (khối chỉ hiện khi đã có kết quả kiểm), popup thì chỉ có lối tự kiểm lúc MỞ popup — nên chọn cách gọn nhất: thêm nút **"Kiểm yêu cầu xoá"** (`#dlCheck`, cùng hàng với "Cài đặt Hub") chỉ hiện ở chế độ im lặng; **mở popup ở chế độ im lặng KHÔNG còn tự kiểm**. Bấm → gửi `SELLER_DELLIVE_CHECK` (mang `manual: true`) → popup báo: có yêu cầu / không có / lỗi Hub / trang đang bận; có yêu cầu thì khối "Yêu cầu từ app" của popup và khối nổi tự hiện (cùng trạng thái của content script). Không thêm nút ở nút nổi.
3. **Không có `app-config.json` ⇒ y như cũ.** Test khoá bằng đường THẬT: câu trả lời `SELLER_APP_MODE` lấy từ `createAppConfig` với file giả (không file / fetch file ném / file không bật công tắc / background không trả lời / trả lời lạ): nạp trang vẫn gọi `shop_info` + Hub và khối "Xoá SP theo yêu cầu app" tự hiện; popup mở ra vẫn tự gọi `SELLER_DELLIVE_CHECK`, nút kiểm ẩn, không chữ nguồn. Chỉ đúng `true` mới im lặng (chuỗi `"true"` / `1` không tính); lỗi hỏi chế độ ⇒ không im lặng.
4. **Đường đọc công tắc đi qua background, dùng `app-config.js`.** Content gửi `SELLER_APP_MODE` → background `appConfig.isQuiet()` (`createAppConfig` — cùng bộ đọc file với `hubSettings`; chỉ đọc file cục bộ qua `fetch(chrome.runtime.getURL(...))`, KHÔNG thêm lượt gọi mạng nào). Content không có chữ `app-config`/`getURL` (test). Popup/trang Cài đặt hỏi `HUB_INFO` (cũng qua background; trả `{source,url,quiet,text}`, không bao giờ có token — test khoá tập khoá trả về).
5. **Chữ nguồn cấu hình.** Popup (`#hubSrc`) và trang Cài đặt (`#appCfg`) hiện "Đang dùng cấu hình Hub do app check đơn cấp: <url>" khi cấu hình đang dùng là của app (người dùng tự nhập cấu hình riêng thì KHÔNG nhận vơ), kèm dòng "Chế độ im lặng (app check đơn bật)…" khi bật. Ô token của trang Cài đặt vẫn trống (token app cấp không đổ vào form — test).
6. **Test node:** `tests/quiet.test.mjs` (16 test, mới) + `tests/app-config.test.mjs` (12, sửa theo API mới): công tắc bật / tắt / không file / file không bật / file hỏng / lỗi hỏi; không có lượt gọi nào khi bật (0 fetch, 0 tin Hub); nút bấm tay vẫn chạy (kiểm yêu cầu xoá, xem & xoá, đồng bộ, xoá/hiển thị nháp, gắn video); popup (hiện/ẩn nút, mở popup không tự kiểm, 4 trạng thái của nút); trang Cài đặt; `HUB_INFO` không lộ token; nguồn content/background không có lượt tự gọi mới. Cộng 2 test C# mới/sửa trong `NapProductManTests` (file luôn ghi / chỉ quiet khi không Hub / fail-closed / literal chép nguyên văn sang node).

### Dòng chính xác đã thêm / sửa vào seller-sync (tổng hợp đợt 1 + đợt 2, số dòng của file hiện tại)

- **File MỚI hoàn toàn (của việc này):** `app-config.js` (85 dòng; đợt 2 viết lại: `createAppConfig`, `describeHubSource`, `parseAppConfig` trả `{hub, quietAuto}`), `tests/app-config.test.mjs` (139 dòng), `tests/quiet.test.mjs` (339 dòng).
- `content.js` (file này đang lẫn video; chỉ **6 chỗ**, tất cả quanh `checkDeleteLive`):
  1. dòng **587–596**: thay 2 dòng cũ (doc + `const checkDeleteLive = async () => {`) bằng: doc chế độ im lặng + `const loadQuiet = async () => {…};` + `let quietNow;` + `const quietReady = loadQuiet().then(…)` + doc có `manual` + `const checkDeleteLive = async ({ manual = false } = {}) => {`.
  2. dòng **600–602**: dòng `const cookies = await send(SELLER_SYNC_COOKIES)` thêm comment cuối dòng + 1 dòng comment + 1 dòng gác `if (!manual) { if (quietNow === undefined) await quietReady; if (quietNow) return {…skipped: true}; }`.
  3. dòng **786** và 4. dòng **832**: `checkDeleteLive()` → `checkDeleteLive({ manual: true })` (sau khi user xoá xong / xác nhận lại).
  5. dòng **1421**: `case "SELLER_DELLIVE_CHECK": checkDeleteLive({ manual: true })…`.
  6. dòng **1442**: dòng khởi động `checkDeleteLive().catch(…)` chỉ đổi comment cuối dòng (lời gọi giữ nguyên — tự động, bị gác bên trong).
- `background.js` (so với trước đợt 1): dòng **8** import; dòng **49–55** thay đúng 1 dòng `const hubSettings = async () => …` bằng `const appConfig = createAppConfig({…});` + `const hubSettings = appConfig.hubSettings;`; dòng **172–184**: 2 case mới `SELLER_APP_MODE` (→ `{quiet}`) và `HUB_INFO` (→ `appConfig.info()`) + case `HUB_TEST` đổi thành khối kiểm quyền host (đợt 1). Riêng đợt 2 chỉ đổi dòng 8, 50, 55 và thêm dòng 172–177.
- `popup.js`: dòng **293–321** thay 2 dòng cũ (comment + `toTab({ type: "SELLER_DELLIVE_CHECK" })…finally(refreshDeleteLive);`) bằng: comment + IIFE async hỏi `HUB_INFO` (hiện `#hubSrc`; im lặng ⇒ hiện `#dlCheck` + `refreshDeleteLive()` rồi `return`; không ⇒ gọi `SELLER_DELLIVE_CHECK` y như cũ) + handler `$("dlCheck").addEventListener("click", …)`.
- `popup.html`: dòng **18–19** (CSS: `#optBtn, #dlCheck {…}` thay `#optBtn {…}`; thêm `#hubSrc {…}`), dòng **60–61** (`<button id="dlCheck" … hidden>` trong `.subrow`; `<div id="hubSrc" hidden></div>`).
- `options.js`: dòng **21–25** (khối `try { sendMessage({ type: "HUB_INFO" }) … $("appCfg") … }` cuối `load()`). `options.html`: dòng **22** (CSS `#appCfg`), dòng **30–31** (`<p id="appCfg" hidden></p>`).
- `tests/extension-files.test.mjs` (đang lẫn video): dòng **120** — 1 dòng: bộ lọc `toContent` loại thêm `"HUB_INFO"` (popup hỏi background, không tới content).
- Không đụng: `manifest.json`, `hub-client.js`, `sync-core.js`, `page-bridge.js`, `video-*.js`, `lock.js`, `README.md`.

### Phía C# đợt 2
`ProductManExtension.cs` (`GhiCauHinh` `:147` luôn ghi + fail-closed; `DungNoiDungCauHinh` `:193`), `OrdersBridgeLauncher.cs:16` (chỉ sửa comment), `NapProductManTests.cs` (sửa 5 test theo hành vi mới + thêm 2: literal khớp node, fail-closed).

### Kết quả (số thật)

- Build: `ShopeeSuite.sln` 0 lỗi / 0 warning; Suite Release vào `OutDir` riêng 0/0 (extension ra 14 file, có `app-config.js`, không `tests\`/README).
- `dotnet test orders/XuLyDonShopee.Tests`, loại đúng `FlashGoiKheNghiTests` + `FlashLichTuDongTests`: **2528 test, 2527 xanh, 1 đỏ = `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`** (đỏ sẵn). Hai lớp test của việc này: 61 test (từ 59).
- `node --test` seller-sync: **415/415** (398 + 1 + 16). shopee-orders: **40/40** (không đổi).
- Đã dọn: 0 `testhost`, 0 Brave `Temp\profiles`, `%TEMP%\profiles` + `xlds_*` đã xoá. `ShopeeSuite.exe` của user vẫn chạy nguyên.

### Thử phá đợt 2 — 15 JS + 5 C#, tất cả đỏ (đã khôi phục từng file; chạy lại toàn bộ sau đó)

JS: Q1 bỏ cổng gác → 3 test (nạp trang gọi Shopee/Hub) · Q2 khối khởi động gọi với `manual:true` → 4 test · Q3 nút kiểm không mang `manual` → 3 test · Q4 `quietAuto` nhận giá trị truthy → test "chỉ đúng true" · Q5 thiếu file coi như im lặng → 3 test (Brave cài tay bị im lặng oan) · Q6 popup im lặng vẫn tự kiểm → test popup · Q7 nút popup không gửi `SELLER_DELLIVE_CHECK` → test popup · Q8 trang Cài đặt không hiện chữ nguồn · Q9 `HUB_INFO` lộ token → test tập khoá · Q10 background luôn trả `quiet:false` → test nối dây · Q11 lỗi hỏi chế độ thành "im lặng" (fail-open ngược) → test · Q12 popup bỏ chữ nguồn → 2 test · Q13 chữ nguồn sai câu → 3 test · Q14 thêm `chrome.tabs.onUpdated` vào background → test nguồn · Q15 khối khởi động thêm một lượt gọi → 2 test.
C#: R1 ghi file lỗi mà vẫn nạp → `…KhongGhiDuocFileCauHinh_KhongNapProductMan…` · R2 không-Hub thì `quietAuto=false` → 8 test · R3 có-Hub thì mất `quietAuto` → 3 test · R4 tên khoá lệch (`quiet`) → 3 test (kể cả literal chép sang node) · R5 Hub null thì không ghi file → `ChepBanMoi_HubChuaCauHinh_VanGhiFile…`.

### Quyết định tự chốt (đợt 2)

1. **File cấu hình luôn ghi, fail-closed khi không ghi được** (thay quyết định đợt 1 "Hub chưa cấu hình ⇒ không ghi file"): công tắc im lặng không được phụ thuộc Hub, vì rủi ro cần chặn là các lượt gọi tới SHOPEE.
2. **Mở popup ở chế độ im lặng không tự kiểm** — nếu vẫn tự kiểm thì chế độ im lặng có lối vòng; nút "Kiểm yêu cầu xoá" cho lối bấm tay rõ ràng.
3. **Lượt kiểm sau thao tác của user (xoá xong / xác nhận lại) vẫn chạy** (`manual:true`): nó là hệ quả của việc user vừa bấm (trang tự tải lại ngay sau thành công; lần nạp sau ở chế độ im lặng không tự kiểm nữa).
4. **Hỏi chế độ bằng tin riêng `SELLER_APP_MODE`** (content) và `HUB_INFO` (popup/trang Cài đặt): content chỉ nhận cờ boolean; popup/trang Cài đặt nhận thêm URL + chữ hiển thị; không ai nhận token.
5. **Popup/trang Cài đặt không tự đọc file**: `popup.js` bị 2 bộ test cũ chép ra file tạm "không import gì" nên không `import` được `app-config.js` ⇒ hỏi qua background như content.

### Điểm cần nhìn khi chạy thật (đợt 2)

- Trong Brave của check đơn: **không có** request `shop_info`/Hub tự phát từ Product Man khi nạp trang (mở DevTools service worker của "Shopee Seller Sync" / tab Network: chỉ thấy request của chính Shopee). Nút nổi "Đồng bộ SP" vẫn bấm được sau "Mở list shop".
- Popup Product Man: dòng "Đang dùng cấu hình Hub do app check đơn cấp: <url>" + dòng im lặng + nút "Kiểm yêu cầu xoá"; bấm → báo có/không yêu cầu xoá; có thì khối đỏ "Yêu cầu từ app" hiện. Trang Cài đặt: dòng xanh nguồn cấu hình; ô URL/token trống là bình thường.
- Brave thường cài tay (không file): popup không có nút kiểm, không chữ nguồn, mở popup/nạp trang vẫn tự hỏi như cũ.
- Chưa chứng minh trên Brave thật: `fetch(chrome.runtime.getURL("app-config.json"))` từ service worker; và rằng `SELLER_SYNC_COOKIES` ở lượt tự động không ra mạng (đọc mã: `chrome.cookies.get` thuần).

### NGOÀI PHẠM VI — bổ sung đợt 2
- VỪA · Mục đợt 1 "Product Man gọi shop_info + Hub ở mỗi lần nạp trang" ĐÃ XỬ ở đợt này (mục 1–2), cùng mục "trang Cài đặt hiển thị ô trống" (mục 5); đề nghị đóng cả hai trong sổ.
- NHỎ · `delete-live-content.test.mjs` (việc gắn video, đã commit) nhạy với thứ tự vi mô (microtask) của lượt kiểm khi nạp trang: lệch 1 tick là 2 test đỏ (`2b (content)…` ~dòng 620 và `Hub CHẶN vì cảnh báo…` ~dòng 397) dù hành vi thật không đổi · `workspace/extensions/shopee-seller-sync/tests/delete-live-content.test.mjs:25` (`settle` = 6 tick cố định) · nên chờ điều kiện thay vì đếm tick.
- NHỎ · Khi app chưa nối Hub, popup chỉ hiện dòng "Chế độ im lặng", không nói "app chưa nối Hub nên chưa có cấu hình" (nút Đồng bộ báo "Chưa cấu hình Hub…" từ `hub-client.js:97`) · `workspace/extensions/shopee-seller-sync/app-config.js` (`describeHubSource`).

---

## Đợt 3 — CHỈ nạp Product Man ở "Mở list shop"; gỡ cơ chế ẩn nút nổi; sửa lỗi phản biện

**Trạng thái:** code xong; build/test xanh (trừ 1 test cũ đỏ sẵn); CHƯA chạy thật trên Brave. Không commit; không đụng `ShopeeSuite.exe` (Release build vào `OutDir` riêng).

### Việc đã làm (đối chiếu yêu cầu 1–9)

1. **Chỉ nạp ở "Mở list shop" — tham số tường minh.** `MoDenDanhSachShopAsync(login, bool napProductMan, ct)` (`OrdersBridgeSession.cs:1824`, tham số KHÔNG có mặc định) đặt `_napProductMan` (`:1827`; field `:531`, mặc định `false`). MỌI lần phóng Brave của phiên đều qua `StartBridgeAndLaunch` (`:701`): `var nap = _napProductMan;` → ghi vào `LanPhongNapProductMan` (`:533`, để test khoá được cả hai chiều) → `OrdersBridgeLauncher.Launch(…, nap ? LayCauHinhHubAnToan() : null, nap)` (`:704`). Nghĩa là trong lối "Mở list shop" (thử bản sạch, mở lại sau đăng nhập Playwright, vào thẳng…) lần nào cũng nạp; phiên nào không gọi hàm này (vòng nền, mở lại giữa vòng, lát cắt KM/Combo/Flash, "Chạy thử") lần nào cũng không. `Launch(…, bool napProductMan = false)` (`OrdersBridgeLauncher.cs:19`) → `ChuanBiExtension(srcOrders, napProductMan, …)` (`:48`): `false` ⇒ chỉ `shopee-orders` — không chép Product Man, không ghi cấu hình, KHÔNG cảnh báo "thiếu extension". App: `AccountsViewModel.Phien.cs:3096` `MoDenDanhSachShopAsync(login, napProductMan: true, ct)` — chỗ DUY NHẤT; `AccountSession` (vòng nền) bỏ `layCauHinhHub:` (`:607`, giờ là comment); `TaoPhienCauNoi` giữ hook cấu hình Hub (chỉ "Mở list shop" gọi tới).
2. **Gỡ cơ chế ẩn nút nổi** (shopee-orders về đúng như trước việc này): xoá `nut-noi.js` + `tests/nut-noi.test.mjs`; gỡ import + `await anHienNutNoiTheoLenh(cmd.action)` + dòng `anNutNoiChoTrangMoi(…)` khỏi `background.js`; gỡ `ctx.nhuongTab` khỏi `core.js`; gỡ 2 hằng cuối `constants.js`; trả `tests/moi-truong.mjs` về như cũ (bỏ `storage.session` có trạng thái + `scripting.insertCSS/removeCSS`). Kiểm: `git diff -- core.js` rỗng; `grep nut-noi|nhuong|2147483000|insertCSS` trong `suite/extensions/shopee-orders` = 0; `node --test` = **28/28** (đúng con số trước đợt 1 của việc này). Lỗi V1 (nút kẹt ẩn) và N5 hết theo.
   **Nhả debugger ở mọi lối ra của "Mở list shop"** (`OrdersBridgeSession.cs:1824-1870`): `finally { if (!daNha && !huy) await ThuNhaDebuggerAsync(_channel, _log, CancellationToken.None); }`. `daNha` đặt `true` sau khi `DocXongThiDungAsync` trả về (hàm đó tự nhả ở cả hai lối ra của nó ⇒ không nhả đúp, khuôn `[readShopList, detachDebugger]` giữ nguyên); `huy` đặt trong `catch (OperationCanceledException)` ⇒ người dùng bấm Dừng thì KHÔNG nhả (tầng App đóng cửa sổ). Phủ: captcha · lỗi đăng nhập/extension báo lỗi · lỗi đọc danh sách shop (trước đây không nhả) · khác shop (đúng 1 lần) · thành công (đúng 1 lần) · huỷ (0 lần).
3. **Giữ `quietAuto`** và chữ "Đang dùng cấu hình Hub do app check đơn cấp" — không đổi.
4. **V2 · hàng đợi kết quả xoá SP.** Background trả thêm `queued: await resultQueue.count()` ở `SELLER_APP_MODE` (đếm storage cục bộ, không ra mạng). Content: `loadQuiet` nhận số đó khi `quiet === true` và `> 0` ⇒ nút nổi hiện "Còn N kết quả xoá chưa gửi được lên Hub — đừng đóng cửa sổ; bấm Đồng bộ SP / Kiểm yêu cầu xoá để gửi lại." (Brave thường giữ câu cũ). Popup: cùng câu ở `#dlWarn` (khối "Yêu cầu từ app" tự hiện khi có số) khi im lặng. Đường gửi lại ĐÃ CÓ SẴN và được dùng lại: "Đồng bộ SP" (`SELLER_SYNC_PUSH` gửi nốt hàng đợi khi Hub nhận) và nút "Kiểm yêu cầu xoá" (`SELLER_DEL_REQ_PENDING` gửi nốt hàng đợi TRƯỚC khi hỏi Hub) — test khoá cả hai. Không đổi cơ chế ID/key.
5. **N1.** Hook trả enum `KetQuaBaoDanhShop { ChuaCauHinh, Ok, LoiShop, LoiDuongTruyen }` (`BaoDanhShopHub.cs:12`). `ChuaCauHinh` ⇒ im hoàn toàn: không log, không đánh dấu, không gọi tiếp. Suite hook (`OrdersModuleHost.HubPush.cs:77`) trả `ChuaCauHinh` khi `CoordinationRuntime.Client` null.
6. **N2.** `LoiShop` (Hub từ chối riêng nhãn: HTTP 4xx trừ 401/403/404/408/429) ⇒ log + ĐI TIẾP shop sau; chỉ `LoiDuongTruyen` (mất mạng, hết giờ, 401/403/404/408/429, 5xx, hook ném) dừng cả danh sách. Phân loại ở hàm thuần `BaoDanhShopHub.PhanLoaiLoiHttp` (`:78`, có theory 11 ca); Suite bắt `HttpRequestException.StatusCode`.
7. **N3.** Tập "đã báo" khoá theo URL Hub đang dùng (`Dictionary<hub, HashSet<nhãn>>`, `:53`; URL chuẩn hoá: trim + bỏ `/` cuối + không phân biệt hoa/thường). Hook mới `AppServices.UrlHubHienTai` (`AppServices.cs:188`) do Suite rót `CoordinationRuntime.Client?.BaseUrl` (`HubPush.cs:107`). Đổi Hub ⇒ báo lại cho Hub mới; quay về Hub cũ ⇒ không báo lại. Khoá được CHỤP một lần cho cả lượt: Reconnect giữa chừng không đánh dấu nhầm sang Hub mới.
8. **N4.** `content.js`: hỏi `SELLER_APP_MODE` lỗi / không trả lời / không phải object ⇒ chế độ **không xác định** (`null`) ⇒ BỎ lượt tự kiểm (`if (quietNow !== false) return skipped`); chỉ khi trả lời là object (Brave thường: `quiet` khác `true`) mới chạy lượt tự kiểm như cũ. Thao tác bấm tay (`manual`) vẫn chạy.
9. **Test chập chờn của "vào thẳng".** `VaoThangPhienNenTests.LanDau_GhimShop_RoiVongSauSoVoiShopDaGhim` (`:106-110`): bỏ chờ `StatusText` (bị "Vòng xong…" ghi đè), chờ dòng nhật ký bền `Lần đầu vào thẳng banhang … shop_id 1843718137` qua `Services.Log.Snapshot("tk.moi")`. Không đổi code production. Chạy lặp 5 lần riêng lớp: 5/5 xanh; chạy cả bộ: xanh.

### Dòng chính xác đã thêm / bớt — shopee-orders (về đúng như trước việc này)
- XOÁ: `nut-noi.js` (mới ở đợt 1), `tests/nut-noi.test.mjs` (mới ở đợt 1).
- `background.js`: gỡ 3 chỗ — dòng import `nut-noi.js`, khối comment + `await anHienNutNoiTheoLenh(cmd.action);` đầu `handleCommand`, và comment + dòng `anNutNoiChoTrangMoi(…)` trong listener `wake`. Hiện `background.js` chỉ còn khác HEAD ở phần của việc "vào thẳng" (không phải của việc này).
- `core.js`: gỡ comment + `nhuongTab: false` ⇒ không còn khác HEAD.
- `constants.js`: gỡ khối cuối (comment + `CSS_AN_NUT_NOI_PRODUCT_MAN`, `BANHANG_URL_PREFIX`); còn khác HEAD chỉ ở phần "vào thẳng".
- `tests/moi-truong.mjs`: gỡ `session`/`css`/`cssLoi`/`cssLoiTab` (state), reset trong `datLai`, `storage.session` có trạng thái (về `{ set() {}, get(k, cb) { cb({}); } }`), `scripting.insertCSS/removeCSS`.

### Dòng chính xác đã thêm / sửa — seller-sync (đợt 3; số dòng hiện tại)
- `content.js`: dòng **589–597** (`loadQuiet` trả `true|false|null`, nhận `queued`; `quietReady` render lại sau khi biết); dòng **607** (`if (quietNow !== false)` thay `if (quietNow)`); dòng **1335–1337** (câu cảnh báo hàng đợi: nhánh `quietNow === true` mới + nhánh cũ giữ nguyên).
- `background.js`: dòng **174** (`SELLER_APP_MODE` trả thêm `queued: await resultQueue.count()`).
- `popup.js`: dòng **258–259** (`let quietUi = false;` + comment), dòng **264–266** (câu cảnh báo hàng đợi theo `quietUi`), dòng **303** (`quietUi = true;` trong nhánh im lặng).
- `tests/quiet.test.mjs` (file của việc này): thay 1 test (chế độ lạ) bằng 2 test N4 + 1 test V2 (content) + 1 test V2 (popup) + 2 dòng khoá nguồn background.
- Không đụng: `app-config.js`, `manifest.json`, `options.*`, `popup.html`, `hub-client.js`, `sync-core.js`, `video-*.js`.

### Kết quả (số thật)
- Build: `XuLyDonShopee.App` 0/0; `ShopeeSuite.sln` 0 lỗi / 0 warning; Suite Release vào `OutDir` riêng 0/0 (`extensions\shopee-seller-sync` 14 file; `extensions\shopee-orders` KHÔNG còn `nut-noi.js`).
- `dotnet test orders/XuLyDonShopee.Tests`, loại đúng `FlashGoiKheNghiTests` + `FlashLichTuDongTests`: **2554 test, 2553 xanh, 1 đỏ = `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`** (đỏ sẵn). Lớp của việc này: `NapProductManTests` + `BaoDanhShopTests` + `MoListShopNapProductManTests` = 87 test (từ 61).
- `node --test`: shopee-orders **28/28** (40 → 28 vì gỡ 12 test của `nut-noi`); seller-sync **418/418** (415 + 3).
- Đã dọn: 0 `testhost`, 0 Brave `Temp\profiles`, `%TEMP%\profiles` + `xlds_*` đã xoá; `ShopeeSuite.exe` vẫn chạy.

### Thử phá đợt 3 — 15 C# + 8 JS, tất cả đỏ (đã `cmp` bản khôi phục; chạy lại toàn bộ sau đó)
- **Mục 1:** M1a `StartBridgeAndLaunch` luôn `nap=true` → `VongNen_RunAllShops_KhongNap…` + `MoListShopTat_…` · M1b `MoDen…` không đặt cờ → `MoListShop_MoiLanPhongBrave_DeuNap…` · M1c `ChuanBiExtension` bỏ nhánh tắt → `ChuanBiExtension_TatNap_…` · M1d `Launch` luôn truyền `true` → `NoiDay_ChiMoListShopNap…` · M1e App gọi `napProductMan:false` → `NoiDay_…` · M1f vòng nền truyền lại `layCauHinhHub:` → `NoiDay_…` (bản đột biến không biên dịch được nhưng test đọc nguồn nên vẫn đỏ đúng lý do).
- **Mục 2:** M2a bỏ nhả ở `finally` → 3 test (`LoiRa_Captcha`, `LoiRa_ExtensionBaoLoi`, `LoiRa_LoiDocDanhSachShop`) · M2b bỏ `daNha = true` (nhả đúp) → `LoiRa_ThanhCong…` + `LoiRa_KhacShop…` · M2c bỏ `huy = true` (huỷ vẫn nhả) → `LoiRa_Huy_KhongNha`.
- **Mục 5–7:** M5a `ChuaCauHinh` vẫn log → `N1_HubChuaCauHinh_ImHoanToan…` · M5b `LoiShop` dừng cả danh sách → `N2_LoiRieng…` · M5c `LoiDuongTruyen` đi tiếp → 2 test · M5d bỏ khoá Hub → 2 test N3 · M5e khoá Hub phân biệt hoa/thường → `N3_DoiHub…` · M5f 401 thành lỗi shop → `N2_PhanLoaiLoiHttp(Unauthorized)`.
- **Mục 8 + V2 (JS):** N4a lỗi hỏi chế độ thành `false` → test N4 · N4b cổng chỉ chặn khi `=== true` → test N4 · N4c không-object thành `false` → test N4 · V2a bỏ nhận `queued` → test V2 · V2b/V2c đổi chữ cảnh báo nút nổi/popup → test V2 (2) · V2d popup không biết im lặng → test V2 popup · V2e background không trả `queued` → test nối dây.

### Quyết định tự chốt (đợt 3)
1. Cờ nạp là **tham số bắt buộc của `MoDenDanhSachShopAsync`** nhưng lưu vào field của phiên (một phiên "Mở list shop" là phiên riêng, dùng một lần) — để MỌI lần phóng trong lối đó (kể cả lần mở lại sau đăng nhập Playwright) cùng mang cờ mà không phải xuyên tham số qua `LoginAndReachPickerAsync`/`StartBridgeAndLaunch`/…; test khoá bằng `LanPhongNapProductMan`.
2. `finally` nhả debugger dùng `CancellationToken.None` (không dùng `ct`): chỉ HUỶ THẬT mới bỏ qua nhả (theo cờ `huy`), không phụ thuộc trạng thái `ct` ở lối khác.
3. `LoiShop` gồm cả "Hub trả body rỗng" (`res is null`) — lỗi của riêng lần gọi, không phải đường truyền.
4. 404 xếp vào `LoiDuongTruyen` (Hub cũ chưa có route ⇒ mọi shop đều hỏng, dừng sớm).
5. Cảnh báo hàng đợi chỉ hiện ở chế độ im lặng (= cấu hình app cấp, vì app luôn bật): Brave thường giữ câu cũ.
6. Số "queued" lấy lúc nạp trang và làm mới sau mỗi lần kiểm Hub; "Đồng bộ SP" thành công thì trang tự tải lại ⇒ lần nạp sau đọc lại số. Nếu đồng bộ lỗi (không tải lại) số cũ còn hiện tới lần kiểm/nạp sau.

### Điểm cần nhìn khi chạy thật (đợt 3)
- Bấm "Mở list shop" ⇒ Brave có đủ hai extension; bấm "Chạy"/chờ vòng nền/chạy KM-Combo-Flash/"Chạy thử" ⇒ Brave CHỈ có "Shopee Orders Bridge" (`brave://extensions`). Nhật ký: dòng "Đã cấp cấu hình Hub + chế độ im lặng cho extension Product Man" chỉ xuất hiện ở "Mở list shop".
- Sau "Mở list shop" lỗi (captcha / hết hạn đăng nhập / khác shop): cửa sổ ở lại và KHÔNG còn banner "đang gỡ lỗi trình duyệt".
- Nhật ký báo danh trên máy chưa nối Hub: không có dòng "Hub offline?" nào.
- Chưa chứng minh trên Brave thật như các đợt trước.

### NGOÀI PHẠM VI — bổ sung đợt 3
- NHỎ · Hàng đợi kết quả xoá vẫn mất khi đóng cửa sổ (bản chép mới ⇒ ID mới ⇒ storage mới) — đợt này chỉ CẢNH BÁO, chưa giữ bền; muốn giữ bền phải đổi cách cấp ID/key (đã loại khỏi phạm vi) · `workspace/extensions/shopee-seller-sync/hub-client.js` (`createResultQueue`) + `suite/orders/.../ProductManExtension.cs` (`ChepBanMoi` thư mục GUID mới mỗi lần).
- NHỎ · Brave "Mở list shop" của lần trước còn mở khi bấm "Mở list shop" lần nữa: bản chép cũ (có `app-config.json` chứa token) bị `DonBanChepCu` bỏ qua vì đang bị khoá; token ở lại `%TEMP%` tới lần dọn sau · `ProductManExtension.cs` (`DonBanChepCu`).

---

## Đợt 4 — chốt (phản biện đợt 3: 1 VỪA + 5 NHẸ)

**Trạng thái:** code xong; build/test xanh (trừ 1 test cũ đỏ sẵn); chưa chạy thật trên Brave. Không commit; không đụng `ShopeeSuite.exe` (Release build vào `OutDir` riêng).

### Từng mục
1. **VỪA · `finally` nhả debugger treo 90s khi cầu nối đã chết.** `ThuNhaDebuggerAsync` (`OrdersBridgeSession.cs:1921`) nhận thêm `chiKhiDaNoi` (+ seam test `daNoiChoTest`). `finally` của "Mở list shop" (`:1866`) gọi với `chiKhiDaNoi: true`: (a) cầu nối không `DaNoi` ⇒ ghi MỘT dòng "Bỏ qua nhả chrome.debugger: cầu nối đã đứt…" và trả về ngay (`:1926`); (b) đã nối nhưng đứt đúng lúc gửi ⇒ `SendAsync(…, TimeSpan.Zero)` (`:1932`, hạn chờ nối lại = 0, không đi vào vòng chờ 90s) và `catch … when (chiKhiDaNoi)` (`:1936`) chỉ ghi `ex.Message` một dòng, KHÔNG stack. Đường thành công của `DocXongThiDungAsync` (Brave còn sống, cầu nối chỉ đứt thoáng) giữ nguyên hành vi cũ. Test (`MoListShopNapProductManTests`): cầu nối đứt ⇒ trả về < 1s, đúng 1 dòng, không `   at `, không "chờ extension nối lại"; cầu nối chưa khởi động ⇒ không ném; cầu nối đang nối ⇒ vẫn gửi `detachDebugger`; đứt đúng lúc gửi ⇒ < 2s, 1 dòng không stack; khoá nguồn: `finally` truyền `chiKhiDaNoi: true`.
2. **NHẸ · khoá Hub chụp đầu lượt nhưng hook gửi bằng Client hiện tại.** `BaoDanhShopHub.cs:156`: sau khi hook trả `Ok` đọc lại khoá; khác khoá đã chụp ⇒ KHÔNG đánh dấu (`:162`), log "Hub đổi giữa lúc báo — chưa đánh dấu, lần sau báo lại" (`:171`) và dừng lượt (`:172`). Test: `N3_DoiHubGiuaLuot_HookTraOk_KhongDanhDauVaoHubCu_NiBaoLaiLanSau` (đổi test cũ `N3_KhoaHub…`: nay A cũng KHÔNG bị đánh dấu), `N3_HubKhongDoiTrongLuot_…` (khoá đọc lại sau mỗi Ok, vẫn đánh dấu bình thường).
3. **NHẸ · token ở lại `%TEMP%` ở nhánh tắt.** `OrdersBridgeLauncher.cs:57` nhánh `napProductMan=false` gọi `ProductManExtension.DonBanChepCuTrongTam` (`ProductManExtension.cs:131`; best-effort, bỏ qua bản đang bị khoá). Test: `ChuanBiExtension_TatNap_VanDonBanChepCuCuaProductMan_BoQuaBanDangKhoa_KhongNem` (bản cũ chứa token bị xoá; bản bị khoá giữ lại, không ném).
4. **NHẸ · comment sai.** `OrdersBridgeLauncher.cs:30-32` ("CHỈ đi cùng khi `napProductMan`… CHỈ lối Mở list shop") và xmldoc `AppServices.LayCauHinhHubChoExtension` (`AppServices.cs:193-199`: chỉ hỏi khi "Mở list shop"; không có Hub ⇒ file chỉ có chế độ im lặng).
5. **NHẸ · `SELLER_APP_MODE` lỗi bị coi là Brave thường.** Content (`content.js:592`): chỉ câu trả lời đúng khuôn `{ quiet: boolean }` mới xác định được; `{kind:"bad"}` / `{ok:true}` / `{}` / `quiet` sai kiểu ⇒ `null` ⇒ BỎ lượt tự kiểm. Background (`background.js:173-179`): `queued` đếm trong `try/catch` ⇒ đếm lỗi vẫn trả `{ quiet, queued: null }`. Brave thường trả `{ quiet: false }` ⇒ tự kiểm như cũ. Content bỏ qua `queued` không phải số (không cảnh báo, không lỗi).
6. **Test `VaoThangPhienNenTests`**: đổi tên `LanDau_GhimShop_RoiVongSauSoVoiShopDaGhim` → `LanDau_GhimShopDuyNhat_GhiNhatKyTenVaId_VongDauKhongBiChan` (`:96`) cho đúng việc nó khoá (không có "vòng sau" thật trong test).

### Dòng đã đổi ở seller-sync (đợt 4)
- `content.js`: dòng **592** (điều kiện `typeof r.quiet !== "boolean"` thêm vào), dòng **589–590** (doc `loadQuiet` sửa câu).
- `background.js`: dòng **173–179** (case `SELLER_APP_MODE` thành khối có `try/catch` quanh `resultQueue.count()`).
- `tests/delete-live-content.test.mjs` (việc gắn video, đã commit): **+1 dòng** `case "SELLER_APP_MODE": return { quiet: false };` ở harness (dòng 113) — 4 test cũ dùng mặc định `{ok:true}` của harness nay (đúng thiết kế) bị coi là "không xác định ⇒ bỏ lượt tự kiểm"; harness phải trả đúng khuôn như background thật.
- `tests/quiet.test.mjs` (của việc này): test N4 mở rộng thêm 6 khuôn lạ; test "Brave thường" đổi sang khuôn `{quiet:false…}`; thêm 1 test `queued: null`; sửa khoá nguồn background.

### Kết quả (số thật)
- Build: `XuLyDonShopee.App` + `ShopeeSuite.sln` 0 lỗi / 0 warning; Suite Release vào `OutDir` riêng 0/0 (`extensions\shopee-seller-sync` 14 file).
- `dotnet test orders/XuLyDonShopee.Tests`, loại đúng `FlashGoiKheNghiTests` + `FlashLichTuDongTests`: **2561 test, 2560 xanh, 1 đỏ = `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`** (đỏ sẵn). Ba lớp của việc này: 93 → 99 test (`NapProductManTests` + `BaoDanhShopTests` + `MoListShopNapProductManTests`).
- `node --test`: shopee-orders **28/28**; seller-sync **419/419** (418 + 1).
- Đã dọn: 0 `testhost`, 0 Brave `Temp\profiles`, `%TEMP%\profiles` + `xlds_*` đã xoá; `ShopeeSuite.exe` vẫn chạy.

### Thử phá đợt 4 (đã khôi phục + `cmp`; chạy lại toàn bộ sau đó)
- C#: P1a bỏ guard `DaNoi` → `NhaDebugger_CauNoiDaDut…` · P1b bỏ hạn chờ nối lại 0 → `NhaDebugger_DutDungLucGui…` (ban đầu SỐNG vì nhánh đua không có test — đã thêm seam `daNoiChoTest` + test rồi chạy lại: đỏ) · P1c `finally` bỏ `chiKhiDaNoi: true` → khoá nguồn · P1d log kèm stack → `NhaDebugger_DutDungLucGui…` (cũng ban đầu sống, nay đỏ) · P2 không đọc lại khoá → 2 test N3 · P3 nhánh tắt bỏ dọn → `ChuanBiExtension_TatNap_VanDonBanChepCu…`.
- JS: J5a bỏ kiểm khuôn `quiet` boolean → test N4 · J5b `count()` không bọc try/catch → test nối dây · J5c lỗi đếm trả `{kind:"bad"}` → test nối dây.

### Điểm cần nhìn khi chạy thật
- "Mở list shop" lỗi sau khi user tự đóng cửa sổ Brave: phiên trả về ngay, nút Dừng/Đóng không kẹt; nhật ký chỉ có một dòng "Bỏ qua nhả chrome.debugger: cầu nối đã đứt".
- Sau vòng check đơn hoặc chạy thử (không nạp Product Man): `%TEMP%\shopee-seller-sync-bridge` không còn thư mục `sync-*` (trừ bản đang bị Brave khoá).

### NGOÀI PHẠM VI — bổ sung đợt 4
- NHỎ · Đường thành công của `DocXongThiDungAsync` vẫn dùng `SendAsync` mặc định (chờ nối lại tới 90s nếu cầu nối đứt thoáng đúng giữa lúc nhả) — giữ nguyên có chủ ý (Brave còn sống, chờ nối lại là hợp lý) nhưng cùng một nguy cơ treo nếu Brave chết đúng lúc đó · `OrdersBridgeSession.cs` (`DocXongThiDungAsync`).
