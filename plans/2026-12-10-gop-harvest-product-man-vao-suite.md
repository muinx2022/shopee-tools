# Plan: Một app duy nhất — Check đơn + Harvest + Product Man chạy cùng lúc; dọn repo về app đó

- **Ngày:** 2026-12-10
- **Trạng thái:** phương án đã chốt hướng — chờ GĐ0 (nhánh gỡ BigSeller + việc dở ở cây chính) và 3 câu ở mục 7
- **Người lập:** phiên chính · **Người thực thi:** dev subagent theo từng giai đoạn (+ nghiệm thu, phản biện)

## 1. Quyết định người dùng đã chốt (10/12/2026)

- Gộp **3 app đang dùng** thành **một app**, chạy **cùng lúc** cả ba: **Check đơn** (Suite), **Harvest**, **Product Man**.
- Mọi thứ BigSeller bỏ; các app **ShopeeWorkspace / ShopeeScrape / ShopeeUpdate** (và Search, CheckAccount) **không dùng nữa**.
  Phiên [Gỡ hẳn BigSeller khỏi Shopee Suite] đang gỡ BigSeller ở `suite/` + Hub (nhánh `claude/remove-bigseller-48f0d8`,
  plan `2026-12-09-go-bigseller.md`) — plan này KHÔNG làm lại phần đó.
- **Brave khi chạy cả ba:**
  - Check đơn: **1 Brave** như hiện tại (làn Chính, cổng 47821).
  - Product Man: **1 Brave** = cửa sổ **làn Xem** (cổng 47822) như "Mở list shop" đang làm. Không có trình duyệt riêng.
  - Harvest: số cửa sổ **theo cấu hình Harvest**; dùng acc Shopee **người mua** để cào, không dính acc seller.
- **Dọn repo** về đúng một app gồm 3 phần trên (+ Hub phục vụ chúng).

## 2. Hiện trạng (khảo sát 10/12)

| | Check đơn | Harvest | Product Man |
|---|---|---|---|
| Project | `suite/suite/Shopee.Suite` (shell) + `suite/orders/XuLyDonShopee.*` | `workspace/src/Shopee.Harvest` (12 dòng) → chạy `Shopee.Workspace` vai `Harvest` + engine `Shopee.Module.MultiBrave` | `workspace/src/Shopee.Upload` (WinExe; **không nằm trong sln nào**) |
| Lõi | `suite/suite/Shopee.Core` | `workspace/src/Shopee.Core` | `workspace/src/Shopee.Core` |
| Gốc dữ liệu | `%AppData%\ShopeeSuite` + `%AppData%\XuLyDonShopee` | `%AppData%\ShopeeBackend\Workspace` (`harvest\`, `shared\`, `persistent-data\harvest-profiles`) + acc từ `%AppData%\ShopeeBackend\Data\shopee_data.db` | `%AppData%\ShopeeBackend\Workspace\upload\` + đọc `harvest\hub-client.json` |
| Brave | lane Chính + lane Xem (`OrdersBridgeLauncher`) | `BraveFleet` (quỹ = `performance.json`, `SetManagedSubRoot("harvest-profiles")`, `StartupSweep`, bảo trì 4') | Đường tự mở Brave (`SellerBrowserService`) **đã tắt** bằng `UploadFeatures.ShowBrowserFeatures=false`; "Mở shop" đi qua **named pipe** sang check đơn → làn Xem |
| Cổng loopback | 47821, 47822 | CDP 9330+ (khối 600 cổng) | `VideoServer` 17890 (extension `shopee-seller-sync` gọi) |
| Extension | `shopee-orders` | `shopee-harvest` (chỉ cái này) | `shopee-seller-sync` (một nguồn; check đơn chép nó cho làn Xem) |

Vật cản đã đo:
1. **Hai `Shopee.Core` cùng tên assembly**, lệch 63 file. Một tiến trình không nạp được cả hai ⇒ hợp nhất là bắt buộc.
   `Shopee.Toolkit` cũng có 2 bản nhưng **giống hệt** ⇒ gộp không rủi ro.
2. **Harvest dính BigSeller lúc biên dịch** (không phải lúc chạy — mọi bước BigSeller đã có chốt `!harvest`):
   `ScrapeViewModel.cs:80-104, 627-640`; `BraveInstanceSession.cs:29,85` luôn dựng `BigSellerTokenGuard`;
   `HarvestRunnerLoop.cs:167-548` mượn helper tĩnh của `LauncherRunnerLoop` (vòng scrape BigSeller);
   `WorkspaceStatusViewModel.cs:75,85` vẫn đọc `bigseller.json`. ⇒ phải **tách lớp**, không chỉ chép thư mục.
   Khối lượng Harvest: ~75 file Workspace (~10.6k dòng) + MultiBrave ~10k + Core liên quan ~17k + extension ~4.7k JS + 23 file test.
3. **Trạng thái tĩnh "một app một tiến trình"**: `CoordinationRuntime.ClientOnly/ClientStore` (Product Man tự set sang
   `harvest\hub-client.json` — **đụng thẳng** `InitForCurrentMode` của Suite), `WorkspaceAppConfig.Role`, `MultiBraveRuntime.Mode`
   (`ScrapeRunner.cs:97` ném nếu khác mode), `BraveFleet.ManagedRoot`, tên exe `"ShopeeHarvest"` cứng trong `BraveFleet.cs:309-334`
   (kiểm tra peer khi dọn Brave mồ côi), mutex `HarvestSingleInstance` / `UploadSingleInstance`, `DispatcherUnhandledException → Shutdown(1)`
   của Product Man.
   *Tin tốt:* bỏ Scrape/Update thì `MultiBraveRuntime.Mode` chỉ còn **Harvest** ⇒ phần lớn static trở thành một-mục-đích, để nguyên được.
4. **Product Man → UserControl** dễ: code-behind 69 dòng; đổi 30 binding `AncestorType=Window`; theme trùng khoá với Suite
   (31 brush/font + 9 style + 5 style ngầm định, giá trị giống nhau) ⇒ bỏ bản trùng, giữ 6 style riêng (`btnGlyph`, `eyeToggle`,
   `screenTab`, `spinner`, `warnText`, `RadioButton` ngầm định) trong `UserControl.Resources`. `OnClosing` (hỏi chưa lưu) cần móc "rời / thoát app".
5. **Dữ liệu nhạy cảm đang được track** trong repo (`data/Danh_sach_tai_khoan_login.txt`, xlsx tài khoản, `backend/ShopeeBackend/Data/shopee_data.db`);
   `.gitignore` của suite ghi repo là public (chưa xác minh được — máy không có `gh`).

## 3. Thiết kế app hợp nhất

**Một tiến trình, một cửa sổ** (shell Suite sau khi đã gỡ BigSeller = tab Shopee + Cài đặt), thêm tab **Harvest** và **Product Man**.

- VM mỗi module dựng **một lần**, sống suốt đời app ⇒ chuyển tab không dừng việc nền. Nhãn bận trên tab.
- **Hub:** một `CoordinationRuntime` / một `HubClient` / một file cấu hình Hub cho cả app (của Suite). Harvest và Product Man
  bỏ `ClientOnly`/`ClientStore` riêng. Lần đầu chạy: nếu `harvest\hub-client.json` cũ khác Hub của Suite thì báo, không tự ghi đè.
- **Brave:**
  - Check đơn: giữ nguyên lane Chính.
  - Product Man: **gọi thẳng** `MoTrenHoSoXemAsync` qua interface (bỏ named pipe `MoShopClient` ↔ `MoShopPipeServer`).
    Xoá hẳn đường `SellerBrowserService`/`SellerBrowserLauncher`/`SellerLogin*`/`upload\profiles` (đã tắt sẵn).
    `OpenShopeeProductCommand` (đang mở trình duyệt mặc định của hệ thống, `ShopeeShopsService.cs:96-99`) chuyển sang mở trong cửa sổ Xem.
  - Harvest: `BraveFleet` **chỉ quản Brave của Harvest** (gốc `harvest-profiles`); quỹ = `HarvestSettings.Processes` trần bởi
    `performance.json`. 2 Brave của check đơn **không tính vào quỹ** và nằm ngoài gốc quản ⇒ sweep/bảo trì không đụng tới.
    Đổi tên exe cứng `"ShopeeHarvest"` trong `BraveFleet` sang exe mới.
- **VideoServer 17890** chạy trong app (khởi động cùng module Product Man) ⇒ sync video (extension `shopee-seller-sync` trong cửa sổ Xem)
  hết phụ thuộc việc exe Product Man có đang mở hay không. (Form Quản lý SP trong check đơn đã gỡ ở `a3d00eb`.)
- **Lỗi một module không giết app**: bỏ `Shutdown(1)` của Product Man; lệnh từng module tự bọc lỗi; `UiErrorPolicy` của shell quyết.
- **Thoát app**: hỏi nếu có module bận / Product Man chưa lưu; móc tắt chạy song song có hạn giờ — Harvest **flush outbox** (8s),
  check đơn dọn Brave, Product Man dừng VideoServer.
- **Chặn chạy 2 bản**: một mutex cho cả app (thay 2 mutex module). Bỏ chế độ `--mode` (phiên BigSeller đã bỏ `AppMode`).
- **Tên exe / gốc dữ liệu**: giữ `ShopeeSuite.exe` và `%AppData%\ShopeeSuite` (shortcut, cập nhật, dữ liệu check đơn giữ nguyên);
  `%AppData%\XuLyDonShopee` giữ nguyên chỗ. Đổi tên app chỉ khi người dùng muốn.

## 4. Cấu trúc repo đích

```
shopee-tools/
  ShopeeTools.sln                  ← MỘT solution: app + hub + test
  CLAUDE.md  README.md  CHANGELOG.md  version.txt
  app/
    Shopee.App/                    shell WPF (từ suite/suite/Shopee.Suite; AssemblyName vẫn ShopeeSuite)
    Shopee.Core/                   lõi hợp nhất (đã bỏ BigSeller/Scrape-workbook/Update/Search)
    Shopee.Toolkit/                một bản
    Orders/   XuLyDonShopee.Core, XuLyDonShopee.App, gsheet-apps-script/
    Harvest/  Shopee.Harvest.Engine (từ Module.MultiBrave, chỉ còn Harvest), Shopee.Harvest (UI module)
    ProductMan/ Shopee.ProductMan  (từ Shopee.Upload, thư viện)
  extensions/  shared/, shopee-orders/, shopee-harvest/, shopee-seller-sync/, sync-shared.*
  server/      Shopee.Hub.Web/, deploy/
  tests/       Core, App, Orders, Harvest, ProductMan, Hub
  scripts/     publish.cmd, release.cmd
  plans/       plan mới; plans/cu-suite/, plans/cu-workspace/ (lưu lịch sử)
```
Giữ nguyên **namespace** cũ (`XuLyDonShopee.*`, `Shopee.Core.*`…) — chỉ dời thư mục, tránh diff khổng lồ vô ích.
Mã cũ không mất: tag `archive/truoc-gop-1-app` ở commit ngay trước khi dọn (cạnh `archive/bigseller` đã có).

**Xoá:** `ext/`, `scratch_html.txt`, `_tmp_dev/`, `workspace/src/{Shopee.Scrape, Shopee.Update, Shopee.Workspace (sau khi rút phần Harvest),
Shopee.Module.CheckAccount, Shopee.Module.UpdateProduct}`, `workspace/extensions/shopee-scrape`, `suite/extensions/{shopee-scrape, shopee-search}`,
`suite/suite/Shopee.Module.{Search, CheckAccount, UpdateProduct, MultiBrave}` (phần nào phiên BigSeller chưa xoá), bản `Shopee.Toolkit` thừa,
icon scrape/update, code BigSeller còn trong `workspace/` (Core `BigSeller/`, `Upload/Import/BigSellerShopImport.cs` + nút/lệnh `ImportShopsCommand`,
`SellerSource.BigSellerAccount`), `backend/` (ShopeeBackend — app độc lập, không thuộc app gộp), `AccountStore`/`ShopeeBackendDbRepo` + `SuitePaths.ShopeeBackendDbPath`.
**Đưa ra khỏi git:** `data/*` (chép ra ngoài repo trước — đây là dữ liệu thật của người dùng), `shopee_data.db`; thêm `.gitignore`.
Hub đang **link file nguồn** từ `suite/suite/Shopee.Core`, `orders`, `Module.Search` (`ProductResult`, `ExcelExporter`), `Shopee.Toolkit`
⇒ mọi lần dời/xoá phải sửa `Shopee.Hub.Web.csproj` và build lại Hub.

## 5. Các giai đoạn

Mỗi giai đoạn: một nhánh/commit riêng, build 0 warning + test xanh, rồi mới sang giai đoạn sau. Không "big bang".

### GĐ0 — Điều kiện trước (không code)
**Trạng thái 10/12:** (1) xong — `a3d00eb` gỡ Quản lý SP khỏi check đơn (bản đầy đủ ở `archive/quan-ly-sp-suite`), `8e4e823` merge
nhánh gỡ BigSeller; build Suite 0 warn, Hub chỉ xUnit2013 cũ; test Core 384, Suite 142/1 lỗi cũ, Orders 3719/4 (2 lỗi cũ + 2 chập chờn,
chạy riêng đều qua), Hub 449/183 skip (+6 test by-skus cần Postgres). (2) xong. (3) còn lại.
1. Phiên gỡ BigSeller xong và **merge vào `feat/harvest-app`**.
2. Cây chính đang có **~275 file sửa dở chưa commit** (orders, Hub, extension `shopee-seller-sync`… của các phiên Quản lý SP / Gắn video) —
   phải được commit (hoặc bỏ) trước. Dời thư mục khi còn việc dở = mất việc / xung đột không gỡ nổi.
3. Đặt tag `archive/truoc-gop-1-app`.

### GĐ1 — Dọn phía `workspace/` (vẫn 3 exe riêng, chưa dời thư mục)
- Gỡ BigSeller khỏi `workspace/src/Shopee.Core`, `Shopee.Module.MultiBrave`, `Shopee.Workspace`, `Shopee.Upload` (tách lớp như mục 2.2);
  bỏ `WorkspaceAppConfig.Role` (chỉ còn Harvest).
- Xoá Scrape/Update/CheckAccount/UpdateProduct + extension `shopee-scrape`; thêm `Shopee.Upload(+Tests)` vào sln.
- Dọn rác gốc repo + đưa dữ liệu nhạy cảm ra khỏi git.
- **Nghiệm thu:** exe Harvest và Product Man cũ vẫn chạy đúng như trước (cào 1 lượt nhỏ; mở shop qua check đơn; sync video).
- **Trạng thái 10/12:** code xong — `ee403b3` (bỏ `backend/`, `ext/`, `data/` khỏi git; bản sao ở `D:\Projects\shopee-tools-data-backup\2026-12-10`),
  `77d9741` (gỡ BigSeller, bỏ Scrape/Update/UpdateProduct + extension `shopee-scrape`; CheckAccount GIỮ vì tab "Tài khoản & Proxy" của Harvest dùng),
  `eabdaec` (sửa `.gitignore` `/data/`). Build workspace/Suite 0 warn, Hub chỉ xUnit2013; test Core 2192+2 skip, Workspace 307, Upload 569,
  extension harvest 275 — 0 lỗi. Phản biện: không thấy hỏng lúc chạy; đổi `BigsellerId`→`AccountId` không ra dây vì Harvest/Product Man chạy
  `ClientOnly` (không dựng `HttpCoordinationHub`); mọi route hai app gọi Hub vẫn phục vụ, DTO khớp. **Còn chờ:** người dùng chạy thử exe cũ.
- **Dồn sang GĐ2 (dọn mã chết):** `ShopeeWorkspace.exe` giờ khởi động thẳng vai Harvest — bỏ hẳn exe này; `HubClient.GetHarvestedRowsAsync`
  (`/api/harvested-products/rows` Hub đã bỏ), `VideoPreDownloader`, `HubVideoBulkPush`, `HubVideoMaintenance`, `HubApiProductDataOps`/`ProductGridEngine`
  (gọi `/products/*` Hub đã bỏ), lease/ledger trong `HttpCoordinationHub`; chú thích mồ côi `HarvestLoopHelpers.cs:122-124`, `HarvestRunnerLoop.cs:94`;
  ~83 chú thích "app cũ" vô nghĩa; icon scrape/update + `IconGenerator.cs`.

### GĐ2 — Hợp nhất lõi + dời sang cấu trúc mới
- Một `Shopee.Core`: gốc = bản workspace (đã sạch BigSeller), kéo phần riêng của bản suite (suất `:orders`, `MachineSlots`, `HubRoutes`,
  `ProductDtos`, `OrderDtos`…) — **đối chiếu từng file**, không "lấy bên này".
- Một `Shopee.Toolkit`. Dời mọi project vào layout mục 4; một `ShopeeTools.sln`; sửa link file của Hub.
- `SuitePaths.Root` tạm thời cấu hình theo exe chủ để GĐ2 **không đổi chỗ dữ liệu** của ai.
- **Nghiệm thu:** cả 3 exe cũ build từ lõi chung, chạy như trước; toàn bộ test (Core, Suite, Orders, Workspace/Harvest, Upload, Hub) xanh.
- **Trạng thái 10/12 (GĐ2b xong code):** repo đã dọn về `app/ extensions/ server/ tests/ scripts/ plans/ assets/` + `ShopeeTools.sln` (MỘT sln); `suite/` và `workspace/`
  không còn file nào được track. Bản `Shopee.Core` thừa (suite) và `Shopee.Toolkit` thừa đã `git rm`; `Shopee.Upload` đổi thành `Shopee.ProductMan`
  (exe `ShopeeProductMan.exe`, namespace `Shopee.Upload.*` / mutex / thư mục `upload\` / pipe giữ nguyên). Knob `Shopee.DataRoot=Workspace` chuyển khỏi
  `Directory.Build.props` vào csproj từng exe Workspace-root (Shopee.Harvest, Shopee.ProductMan) + test của chúng; có test chốt chặn `DataRootKnobTests`
  ở Suite/Core/Workspace/ProductMan. Mã chết đã bỏ: `Core/Products/*`, `VideoPreDownloader`, `HubVideoBulkPush`, `HubVideoMaintenance`, `GetHarvestedRowsAsync` + DTO/route,
  các hàm `HubClient.Legacy` không ai gọi. CÒN GIỮ (xem báo cáo GĐ2b): `HttpCoordinationHub`/`ICoordinationHub`/`AppModeStore` (test còn dùng hàm tĩnh),
  `ScrapeLinkSource`/`PendingRewriteJournal` + `GetProductSheets/Links/PostProductRewritten` (Harvest còn gọi route Hub đã gỡ — xử ở GĐ4).
  Script: `scripts/publish-suite.cmd`, `scripts/release-suite.cmd`, `scripts/publish-harvest-productman.cmd` (mới).
  **Phản biện GĐ2b:** không lỗi chặn; không file nào mất khi dời; Harvest và Product Man bản publish mở được với thư mục dữ liệu tạm (cửa sổ lên,
  tắt sạch). Bản chép `extensions/shopee-orders/shared/seller-sync-core.js` lệch nguồn từ `f11fda2` (test trước đây tự bỏ qua) — đã chép lại nguyên byte,
  check đơn không đổi hành vi (flow-product-sync chỉ dùng phần giống nhau). **Lưu ý vận hành:** publish giờ ra `publish\ShopeeSuite`,
  `publish\ShopeeHarvest`, `publish\ShopeeProductMan` ở gốc repo — bản đang chạy cũ ở `suite\publish`, `workspace\publish` không còn được cập nhật.
  Còn nhỏ: `sync-shared` chỉ phủ shopee-orders (shared của Harvest không được canh lệch); vài chú thích còn ghi `workspace/…`.

### GĐ3 — Product Man thành module
- `Shopee.ProductMan` thư viện; MainWindow → UserControl (mục 2.4); composition của `App.xaml.cs` → `ProductManModule.Init/Shutdown`.
- Bỏ pipe; interface `IMoCuaSoXem` do module Orders cài. Bỏ đường trình duyệt riêng. `OpenShopeeProduct` → cửa sổ Xem.
- Hub chung; VideoServer trong app.
- **Nghiệm thu:** trong ShopeeSuite: check đơn đang chạy vòng shop, cùng lúc Product Man đồng bộ/sửa SP, "Mở shop" mở đúng cửa sổ Xem, Sync video chạy.
- **Trạng thái 10/12 (GĐ3 xong code, chưa smoke trong Suite thật):** `Shopee.ProductMan` là thư viện; `ProductManView` (UserControl) + `ProductManTabView` + `ProductManModule` (Init/Shutdown/ConfirmClose) gắn vào tab "Product Man" của Suite.
  **Quyết định dữ liệu = KHÔNG chuyển**: Product Man vẫn ở `%AppData%\ShopeeBackend\Workspace` qua `SuitePaths.WorkspaceRoot`/`ProductManPaths`; mutex cũ `Global\ShopeeUpload-…` giữ để chặn mở song song với exe cũ.
  "Mở shop"/mở link SP đi qua `IMoCuaSoXem` (adapter `InProcessMoCuaSoXem` → `AccountsViewModel`), pipe server vẫn chạy cho exe cũ. VideoServer khởi trong `Init`. Bỏ ClientOnly/ClientStore riêng, exe riêng, script `publish-harvest.cmd` chỉ còn Harvest.
  **Sửa sau phản biện GĐ3 (10/12):** tab Product Man là Ctrl+2, Cài đặt là Ctrl+3 (Shopee Ctrl+1; không có module đơn hàng thì Product Man là Ctrl+1). Cập nhật do Hub đẩy bị HOÃN khi Product Man còn chưa lưu / đang xuất (`UpdateGate`; nút tay hỏi lưu như lúc đóng);
  thoát khi đang xuất không còn kẹt 8 giây (`UiThreadWait` bơm UI, UploadStore đóng sạch); link SP chỉ mở lên cửa sổ Xem khi nó rảnh và đang ở đúng shop (`IMoCuaSoXem.MoTrangAsync(url, sellerShopId)`), không thì trình duyệt mặc định;
  máy chủ video tự dựng lại khi Hub đổi (`CoordinationRuntime.Reconnected`) + dòng cảnh báo trên thanh trạng thái Suite; lỗi Product Man hiện ở hộp thoại / crash log của Suite vẫn qua bộ che key/mật khẩu (`ErrorRedaction`).
  Còn lại: đường trình duyệt riêng chỉ gỡ phần UI/launcher; mã VM cũ + lớp login trong Core còn (test cũ dùng) — dọn ở GĐ sau.
  **Sửa vòng phản biện 2 (10/12):** cổng cập nhật chỉ nhìn "người dùng sửa" (`HasUserEdits`; tự gắn shop theo tên không còn hoãn cập nhật vĩnh viễn); Hub thấy ack `deferred: <lý do>` (không terminal) kể cả lúc hoãn muộn sau "restarting"; đóng app khoá cửa sổ + chặn đóng lần hai, xuất Excel đang chạy không hỏi/mở thư mục lúc đóng; bộ che lỗi dùng bản chụp bí mật (an toàn mọi luồng) và gỡ SAU khi dọn; `ApplyAfterPrepareAsync` bắt buộc khai `userInitiated`; cờ Mở shop theo mã lượt; dòng báo Hub/cập nhật tự tính lại khi Hub đổi / hết việc dở; Hub-host dùng `CoordinationRuntime.ResolveClientConfig()`.

### GĐ4 — Harvest thành module
- `Shopee.Harvest.Engine` (MultiBrave chỉ còn Harvest) + `Shopee.Harvest` (UI: phần Harvest của ScrapeViewModel, Modules\Harvest, Accounts, CheckAccount nhẹ, Settings Harvest).
- `BraveFleet` chỉ quản `harvest-profiles`; sửa tên exe cứng; outbox flush khi thoát.
- **Nghiệm thu:** chạy cả ba cùng lúc — check đơn 18 shop + Product Man + Harvest N cửa sổ; chuyển tab 10 lần; không Brave nào bị dọn nhầm; tắt app không còn Brave mồ côi, outbox đã đẩy.
- **Trạng thái GĐ4 (đã code, chưa nghiệm thu tay):** Harvest là tab thứ 3 của ShopeeSuite (`HarvestModule`, Ctrl+3; Cài đặt thành Ctrl+4); exe `Shopee.Harvest` + `publish-harvest.cmd` đã bỏ, extension `shopee-harvest` bundle cạnh `ShopeeSuite.exe`.
  Dữ liệu **vẫn ở `%AppData%\ShopeeBackend\Workspace`** (`SuitePaths.WorkspaceRoot`, mutex cũ → app Harvest cũ đang mở thì tab báo + "Thử lại"). Kho tài khoản + proxy riêng `harvestccounts.json`
  (nhập MỘT LẦN, chỉ đọc, từ `shopee_data.db` + `sharedccounts-overlay.json` nếu có; sửa trong tab "Tài khoản & Proxy"). Hub dùng `CoordinationRuntime` của Suite (Hub riêng của Harvest bỏ; file `harvest\hub-client.json` cũ chỉ dùng để báo lệch).
  `BraveFleet` có phạm vi Harvest riêng (chỉ `persistent-data\harvest-profiles`); chưa chạy thử 3 module cùng lúc trên máy thật.
  **Sửa vòng phản biện 2 (10/12):** nhập một lần từ `shopee_data.db` hỏng KHÔNG còn khoá chỉ-đọc (đọc tài khoản/proxy/overlay độc lập, rỗng thì vẫn ghi được, báo ở tab + nút "Nhập lại từ ShopeeBackend" chỉ khi kho chưa lưu gì); khởi động dở rồi "Thử lại" hoàn tác đủ (worker outbox, phiên MultiBrave/block cổng); Suite mặc định vẽ phần mềm (`SHOPEESUITE_HARDWARE_RENDER=1` để vẽ GPU); thoát: đơn hàng dừng SONG SONG với Harvest/Product Man (hạn riêng), lệnh Chạy bị chặn khi đang đóng; quét Brave/dọn phiên/nhập SQLite chạy nền, tab hiện "Đang khởi động…" tới khi xong; cổng/báo lệch Hub dùng cấu hình client thật (máy chủ Hub = localhost). Chưa làm: `key` cố định cho extension `shopee-harvest` (đổi ID thêm lần nữa → mất state extension trong profile; cần người dùng đồng ý).

### GĐ5 — Chuyển dữ liệu, phát hành, xoá exe cũ
- Lần chạy đầu (khi exe Harvest/Product Man cũ **không chạy**): chép `harvest\*`, `upload\*`, `shared\{harvest-progress, harvest-targets,
  local-media, accounts-overlay, performance}.json`, `shared\profiles\`; **dời** (rename, không chép) `persistent-data\harvest-profiles`
  sang gốc ShopeeSuite. Outbox Harvest phải đẩy hết bằng exe cũ trước. Đánh dấu đã chuyển, không chuyển lại.
- `scripts/publish.cmd` thay `publish-suite.cmd` (bundle 3 extension); build local, không Velopack trừ khi được yêu cầu.
- Giữ exe cũ 1–2 tuần làm đường lui rồi xoá project `Shopee.Harvest`/`Shopee.Upload` exe + `workspace/`.
- Cập nhật `CLAUDE.md`, `README.md`, `orders/CLAUDE.md` theo cấu trúc mới.

## 6. Tiêu chí nghiệm thu tổng

- [ ] Repo còn đúng: `app/`, `extensions/`, `server/`, `tests/`, `scripts/`, `plans/` + file gốc; một sln; 0 warning; mọi test xanh.
- [ ] Không còn `BigSeller` trong code desktop biên dịch; không còn dữ liệu tài khoản trong git.
- [ ] Một `ShopeeSuite.exe` chạy cùng lúc cả ba, đúng quy tắc Brave mục 1.
- [ ] Máy đang dùng 3 app cũ: mở bản mới thấy đủ acc Harvest, tiến độ cào, shop Product Man, cấu hình Hub.

## 7. Trả lời của người dùng & việc còn mở

Đã trả lời (10/12):
- **ShopeeBackend** (`backend/`) **không dùng** ở phiên bản này — là app độc lập, không liên quan app đang gộp ⇒ app gộp **không đọc**
  `shopee_data.db` nữa; mã `backend/` ra khỏi repo này (nằm ở tag lưu trữ).
- **Luồng dữ liệu (người dùng làm rõ 10/12, thay câu "Harvest lấy dữ liệu từ check đơn"):**
  - **Harvest** không lấy dữ liệu từ đâu: người dùng **nhập acc Shopee (người mua) + proxy ngay trong Harvest**, Harvest cào SP rồi
    **đẩy lên Hub** (không đưa cho Product Man). Hiện acc đọc từ `shopee_data.db` (`AccountStore` → `ShopeeBackendDbRepo`) ⇒ GĐ4 làm
    **kho acc + proxy riêng của Harvest** trong app gộp (có màn nhập/sửa), bỏ phụ thuộc ShopeeBackend. Lần đầu có thể nhập 1 lần từ
    `shopee_data.db` cũ nếu máy còn file (hỏi người dùng lúc làm GĐ5).
  - **Product Man** chỉ **xuất Excel + đồng bộ dữ liệu SP với Shopee**; **danh sách shop lấy từ check đơn**. Hiện Product Man đọc
    `/seller-shops` trên Hub (do check đơn đẩy lên — `OrdersModuleHost.HubPush`, `DongBoSanPham`) + nguồn BigSeller
    (`BigSellerShopSource.ReadShared`, `MainViewModel.cs:93,378`). GĐ1 bỏ nguồn BigSeller; GĐ3 cho Product Man đọc thẳng danh sách
    tài khoản seller của check đơn trong cùng tiến trình (giữ `/seller-shops` cho máy khác nếu còn cần).
  - Harvest và Product Man **không truyền dữ liệu trực tiếp** cho nhau.
- **Tra SP theo SKU (sync video)**: `POST /products/by-skus` giữ lại khi gộp nhánh BigSeller (`ProductDb.SkuLookup.cs`), nhưng từ
  `47b472f` không còn gì ghi vào `product_rows` ⇒ chỉ trả dữ liệu cũ đóng băng. SP mới cần tra qua `harvested_products` / `seller-shops`
  — xử lý ở GĐ3 cùng VideoServer.
- **Việc dở ở cây chính**: phiên này đã commit `f11fda2` (93 file thật; ~180 file chỉ khác xuống dòng git tự bỏ); build 4 sln xanh, chưa chạy test.
  Phối hợp với phiên "Thay thế BigSeller bằng Quản lý SP": nhánh gỡ BigSeller merge vào `feat/harvest-app` trước, phiên này mới dời/xoá `suite/` + `server/`.

Còn mở: dữ liệu nhạy cảm đã nằm trong lịch sử git — mặc định chỉ gỡ khỏi repo từ nay (`git rm --cached` + `.gitignore`); xoá khỏi lịch sử
(viết lại + force-push) chỉ làm khi người dùng bảo.

## 8. Rủi ro & lưu ý

- GĐ2 dễ làm mất âm thầm một bản vá chỉ có ở một bên lõi.
- Một tiến trình: module này treo UI thread là cả ba đơ — rà việc nặng trên UI thread (lưới SP Product Man bật virtualization).
- Harvest xoá `shared\profiles\{id}` khi gặp captcha — sau gộp chỉ còn Harvest dùng thư mục này, giữ nguyên hành vi.
- Cổng 47821/47822/17890/9330+ không đụng nhau — giữ nguyên.
- Mọi brief subagent: cấm `rm -rf`/xoá theo glob; xoá file chỉ bằng `git rm` đường dẫn cụ thể (sự cố 12/11).
