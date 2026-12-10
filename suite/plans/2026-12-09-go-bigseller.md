# Plan: Gỡ hẳn BigSeller khỏi app desktop Shopee Suite

- **Ngày:** 2026-12-09
- **Trạng thái:** hoàn thành trên nhánh (chưa merge, Hub CHƯA deploy) — 2026-12-10
- **Nhánh:** `claude/remove-bigseller-48f0d8` (worktree). Code BigSeller giữ nguyên ở nhánh `archive/bigseller` (`a5d44eb`) — không đụng.

## 1. Bối cảnh & mục tiêu

User (2026-12-09) không còn dùng BigSeller trong Shopee Suite, muốn gỡ hẳn khỏi app; khi cần dùng lại thì lấy từ
`archive/bigseller`, không viết lại. Song song có phiên khác thêm nút "Quản lý SP" vào tab **Shopee** trong
`ShellViewModel.cs` trên `feat/harvest-app` → ở đây KHÔNG sửa khối dựng tab Shopee ngoài mức bắt buộc.

### Hiện trạng (khảo sát)

Ribbon: `Workspace` (5 màn: Workspace · Dữ liệu · Search · Tài khoản & Proxy · Trạng thái) · `Cấu hình BigSeller` ·
`Shopee` · `Cài đặt`. `AppMode`: Full (tất cả) / Workspace (2 tab đầu) / Shopee (chỉ đơn hàng). Footer có đoạn
`WorkspaceStatus` (TK BigSeller · shop · acc Shopee · proxy · máy online · trình duyệt).

Nền nhánh: `a5d44eb` (đầu `feat/harvest-app`, theo yêu cầu phiên chính — để merge vào `feat/harvest-app` không lệch).
Baseline tại `a5d44eb`: Suite sln 0 warning / 0 error; Core.Tests 488 pass / 0 fail; Suite.Tests 142 pass / 1 fail sẵn
(`KmVongBonTests.MoiHamSinhCau_DeuPhaiNamTrongVongRaChuoi`); Hub sln 1 warning sẵn (xUnit2013 `ShopVisitTests.cs:48`),
Hub tests 500 pass / 0 fail; XuLyDonShopee.Tests: xem mục Báo cáo.

**Ràng buộc quan trọng:** Hub (`server/Shopee.Hub.Web.csproj`) **link thẳng file nguồn** từ desktop:
`Core/BigSeller/{BigSellerAccount,BigSellerRunConfig,BigSellerShop,BigSellerColumnMap,BigSellerCaptchaSolver,
BigSellerLoginForm,HotmailOtpReader}.cs`, `Core/Scrape/ScrapeRestWindow.cs`,
`Module.UpdateProduct/Engine/BigSellerText.cs`, `Module.Search/Engine/{ProductResult,ExcelExporter}.cs`, và các file
hợp đồng `Core/Coordination/{HubDtos,ICoordinationHub,HubRoutes,AssignmentConsts,MachineSlots,...}.cs`.
Xoá các file này ở desktop = vỡ build Hub. `orders/XuLyDonShopee.Tests` cũng link
`Coordination/{MachineSlots,AssignmentConsts,OpLanes,BigSellerReloginCoordinator}.cs`, `Proxy/ProxyFailure.cs`,
`Module.MultiBrave/ScrapeFailurePolicy.cs`.

Product Man (`workspace/`) là solution RIÊNG, có bản `Shopee.Core` riêng → không bị ảnh hưởng. Module đơn hàng
(`suite/orders`) chỉ dùng từ desktop: `CoordinationRuntime` (suất orders heartbeat + lệnh update), `HubClient`
(đơn/KM/seller shop), `Proxy`. Không dùng gì của BigSeller/Scrape/UpdateProduct.

## 2. Phân loại

### 2a. THUẦN BigSeller — gỡ (không cần hỏi)

| Khu vực | Gì |
|---|---|
| Ribbon | tab "Cấu hình BigSeller"; màn "Workspace" (BigSeller Workspace); nút "Dừng jobs" (Scrape/Update) |
| `Shopee.Suite/Modules` | `BigSeller/`, `Workspace/`, `Scrape/`, `UpdateProduct/` |
| `Shopee.Suite/Infrastructure` | `AssignmentWorker.cs` (nhận việc Hub giao: scrape/import/update/search), `RunConfigMigration.cs` |
| Shell | phần BigSeller trong `WorkspaceStatusViewModel` + footer; đếm job scrape/update; `GoHome` về Workspace |
| `App.xaml(.cs)` | DataTemplate BigSeller/Workspace/Scrape/Update; init `UpdateProductRuntime` + `MultiBraveRuntime`; `BigSellerStore.Save()` lúc đóng |
| Project | `Shopee.Module.UpdateProduct` (tự động hoá BigSeller), `Shopee.Module.MultiBrave` (engine scrape → workbook BigSeller, auto-login/token BigSeller) |
| `Shopee.Core` | `BigSeller/` (trừ file Hub link — xem 2c), `Scrape/` (trừ `ScrapeRestWindow.cs`), `Coordination/BigSellerReloginCoordinator.cs` + phần relogin trong `CoordinationRuntime`, phần BigSeller trong `HubClient`/`HubConfigSync`, `BackupService`/`StartupJanitor`/`JsonAtomicFile` chỗ nhắc BigSeller |
| Test | `Core.Tests/{BigSellerShopUpdateFormSyncTests,ScrapeChunkMathTests,ScrapeProgressSkipTests,ScrapeReopenSkippedTests,ScrapeRestWindowTests}` + phần BigSeller trong test khác; `orders/XuLyDonShopee.Tests/BigSellerReloginCoordinatorTests.cs`, phần ScrapeFailurePolicy trong `ProxyFleetWideFailureTests` |

### 2b. Màn không thuần BigSeller — user chốt: BỎ HẾT

User (2026-12-10): "bỏ sạch, không giữ gì của BigSeller cả"; "chỉ giữ check đơn, không thêm gì phần quản lý sản phẩm,
phần quản lý sản phẩm sẽ làm bên Product Man". ⇒ gỡ CẢ tab Workspace: Dữ liệu, Search, Tài khoản & Proxy (+ Check
tài khoản), Trạng thái (Fleet). Project `Shopee.Module.Search` (+ `.Tests`), `Shopee.Module.CheckAccount` bỏ khỏi Suite.
`AppMode` (Full/Workspace/Shopee) bỏ: app luôn = tab Shopee + Cài đặt; `app-mode.json` / `--mode` cũ bị bỏ qua.

### 2c. Hub — user chốt: GỠ CẢ HUB (chỉ chuẩn bị, KHÔNG deploy)

User xác nhận các app BigSeller bên `workspace/` (ShopeeWorkspace / ShopeeScrape / ShopeeUpdate) **không dùng nữa**,
chấp nhận chúng hỏng. PHẢI GIỮ mọi thứ Hub phục vụ: module đơn hàng (check đơn) của Suite, **Product Man**
(`workspace/src/Shopee.Upload`: seller-shops, harvested-products, source images, video) và **Harvest**
(`workspace/src/Shopee.Harvest`: harvested-products, media), máy + lệnh cập nhật app.

### GIỮ trong Suite

Tab **Shopee** (module đơn hàng, `OrdersModuleHost*`), tab **Cài đặt** (bỏ phần chế độ ứng dụng + mục Workspace),
footer đoạn Shopee + phiên bản + thu phóng, tự cập nhật Velopack + lệnh update từ Hub, `CoordinationRuntime` phần
client + suất đơn hàng (`OrdersSlotHeartbeat`), `HubClient` phần đơn/KM/seller-shop/sản phẩm harvest mà orders dùng.

## 3. Các bước thực hiện

1. **Commit 1 — Suite desktop.** Gỡ mọi màn/tab/project ở 2a + 2b; `ShellViewModel` chỉ dựng tab Shopee + Cài đặt
   (khối dựng tab Shopee giữ nguyên văn); `App.xaml.cs` bỏ init MultiBrave/UpdateProduct/BraveFleet-workspace/
   BigSellerStore; `CoordinationRuntime` chỉ còn đường client + suất đơn hàng; dọn `Shopee.Core` phần chết.
   File mà Hub (`Shopee.Hub.Web.csproj`) hoặc `XuLyDonShopee.Tests` còn link GIỮ NGUYÊN chỗ ở commit này ⇒ Hub vẫn build.
2. **Commit 2 — Hub.** Gỡ BigSeller khỏi Hub (relogin scheduler, login service, cấu hình BigSeller, giao việc /
   lease / ledger / dispatch / fleet BigSeller, kho SP theo sheet BigSeller, rewrite AI, search-task nếu chỉ phục vụ
   Workspace) — giữ endpoint mục 2c; không xoá bảng DB (chỉ ngừng dùng). Sau đó xoá các file nguồn dùng chung
   không còn ai link.
3. Build + test như mục 4; ghi báo cáo + việc còn lại (deploy Hub).

## 4. Tiêu chí nghiệm thu

- [ ] `dotnet build suite/ShopeeSuite.sln` 0 warning, 0 error.
- [ ] `dotnet test` các project test bị đụng: không thêm test đỏ so với baseline.
- [ ] Hub: `dotnet build suite/server/ShopeeHub.sln` + test Hub vẫn xanh như baseline (dù không đụng Hub, vì Hub link file desktop).
- [ ] App mở được ở mọi chế độ còn lại; mặc định mở tab Shopee.
- [ ] Không còn `BigSeller` trong code desktop đang biên dịch (trừ file hợp đồng/model mà Hub link, nếu giữ).
- [ ] Khối dựng tab "Shopee" trong `ShellViewModel.cs` không đổi.

## 5. Rủi ro & lưu ý

- Hub link file desktop → mọi xoá/đổi tên ở `Core/Coordination`, `Core/BigSeller`, `Core/Scrape`, `Module.Search/Engine`, `Module.UpdateProduct/Engine/BigSellerText.cs` phải build lại Hub.
- `app-mode.json` / shortcut `--mode Workspace` của máy cũ: sau khi gỡ phải vẫn mở được (rơi về chế độ hợp lệ), không crash.
- Không chạy test mở Brave thật; không build vào `suite/publish`.

---

## Báo cáo thực thi

**Nhánh** `claude/remove-bigseller-48f0d8`, nền `a5d44eb`. Hai commit: (1) `4270770` gỡ desktop; (2) gỡ Hub + file dùng chung.

**Đã gỡ — Suite:** tab Workspace (Workspace, Dữ liệu, Search, Tài khoản & Proxy + Check TK, Trạng thái), tab Cấu hình
BigSeller, AppMode, footer Workspace, AssignmentWorker; project MultiBrave / UpdateProduct / CheckAccount / Search
(+Search.Tests); Shopee.Core: BigSeller, Scrape, Ai, Products, Accounts, Cdp, AppMode, HttpCoordinationHub (thay bằng
`HubUpdateHook` nhỏ cho lệnh update từ Hub), BigSellerReloginCoordinator, OpLanes, AssignmentConsts, ICoordinationHub;
HubClient bỏ ~55 hàm BigSeller/giao việc/ledger/kho SP/search. Cài đặt còn: Giao diện (thu phóng), Đồng bộ Hub, Đơn hàng,
Phiên bản. Ngắt Hub giờ rời suất đơn hàng (`<id>:orders`).

**Đã gỡ — Hub:** route `/leases/*`, `/accounts/home`, `/accounts/errored*`, `/ledger*`, `/roles`, `/assignments*`,
`/search-products*`, `/bigseller/*`, `/products/*` (trừ mark-sold-by-sku), `harvested-products/rows`,
`/admin/chromium-test`; service BigSellerLogin/ReloginScheduler/Dispatcher/RewriteJob/SearchBoard/SheetMap; trang Fleet
cũ, Search, Dữ liệu, ConfigAccounts, ConfigAi, ErroredAccounts; Dispatch chỉ còn tab đơn hàng; package Playwright +
ClosedXML. Trang chủ `/` mới: đơn chờ hôm nay · máy offline · cảnh báo địa chỉ. `MachineOfflineWatch` đếm khoá tài
khoản đơn hàng (+ nhớ số lượt quét cuối lúc còn nối, vì khoá hết hạn 5' < ngưỡng 10').

**Giữ:** tab Shopee (khối dựng giữ nguyên văn), các hàm HubClient xoá-SP-theo-yêu-cầu / ghé shop (không phải BigSeller),
Hub: account lease, `/fleet` (cùng tên trường; Leases/Ledger/Roles/Assignments/Interrupted luôn `[]`), heartbeat/update/
leave, logs, orders/KM, seller-shops, harvested-products batch/known/by-items/**stats** (Harvest dùng stats để kiểm token —
lần gỡ đầu cắt nhầm, đã khôi phục + thêm `HarvestStatsRouteTests`), source images, media, files/manifest. Không xoá bảng /
migration nào (SQLite + Postgres).

**Kiểm (sau cả 2 commit):** Suite sln 0 warning / 0 error; Hub sln 0 error, 1 warning sẵn (xUnit2013). Core.Tests 384 pass /
0 fail (bỏ test của code đã gỡ); Suite.Tests 142 pass / 1 fail sẵn; XuLyDonShopee.Tests 3719 pass / 3 fail — cả 3 nằm trong
4 test đỏ sẵn ở baseline a5d44eb (DongBoSpGiaoDien…, CauNoiRotGiuaChang…, MoListShop…PhienRoiLoi…); Hub tests 449 pass /
0 fail / 177 skip (test cần Postgres bỏ qua khi máy không có PG — phần ProductDb chưa được test chạy thật).

**Việc còn lại:** (1) deploy Hub (user tự làm; app desktop cũ ngoài hiện trường gọi route đã gỡ sẽ chỉ nhận 404 vào log);
(2) phát hành Suite khi merge; (3) xoá dòng máy suất workspace cũ trên trang Máy client ("Xoá & chặn"); (4) app
`workspace/` ShopeeWorkspace/Scrape/Update sẽ không chạy với Hub mới (user đã chấp nhận); (5) thử Hub thật với Postgres
trước khi deploy.

---

## Phụ lục A — Bản đồ gỡ Hub (khảo sát tại a5d44eb)

Client còn dùng Hub: **check đơn** (Suite), **Product Man** (`workspace/src/Shopee.Upload`, ClientOnly), **Harvest**
(`workspace/src/Shopee.Harvest`, ClientOnly — không heartbeat, không /fleet, không lease/ledger/assignment), extension
`shopee-seller-sync`, `shopee-harvest`.

**GIỮ route:** `/health`, `/manifest`, `/files` GET/PUT/DELETE (Harvest, Product Man, Settings ping); `/accounts/reserve|
release|heartbeat` (account lease của check đơn, khoá `orders:<login>`); `/machines/heartbeat|update-ack|leave`; `/fleet`
(check đơn đọc `AccountLeases` + `Machines` — GIỮ nguyên shape `FleetSnapshot`, các list khác trả rỗng); POST `/logs`
(+ GET/clear rẻ, giữ được); `/orders-config`; `/orders/*` (accounts, directory, km, xin-khung, tra-khung, commands/ack,
shop-visit); `/api/orders/*` (push, shop-product-count, stats, app-alert, pickup-alerts, slip, prepare-stats);
`harvested-products` batch/known/by-items; `/products/mark-sold-by-sku` (404 làm client thử lại mãi); toàn bộ
`MapSellerShopApi`, `MapSourceImageApi`, `MapPublicMediaApi`, `MapOrdersZip`, `/slips/...`; `/login`, `/setup`,
`/logout`, `/dl`.

**BỎ route:** `/leases/*` (khoá việc), `/accounts/home`, `/ledger*`, `/roles`, `/assignments*`, `/search-products*`,
`/accounts/errored*`, `/bigseller/upsert`, `/bigseller/relogin`, mọi `/products/*` khác (kho SP theo sheet BigSeller),
`harvested-products/stats|rows` (không ai gọi, khoá theo acc/sheet BigSeller), `/admin/chromium-test`.

**Service:** BỎ `BigSellerLoginService`, `BigSellerReloginScheduler`, `DispatcherService`, `RewriteJobService`,
`SearchBoardService`, `SheetMapService`, `ImageMd5Changer` (kiểm còn ai dùng). TRỘN: `FileStoreConfigService` (giữ
VersionOf/ReadList/Save/NoBom/OrdersFile/Orders/MergeOrdersConfig; bỏ mọi phần BigSeller, ShopeeAccounts, KiotProxies,
Ai), `FleetStateService` (bỏ OpCell/LeaseFresh/RoleChoices, đơn giản Status), `MaintenanceService` (bỏ sweep
ListAssignments + CleanupImportTemp), `MachineOfflineWatch.SoViecDangGiu` (đang đếm assignments/leases — đổi sang đếm
AccountLeases của máy hoặc bỏ tính năng; chốt: đổi sang AccountLeases + sửa test).

**Trang:** GIỮ Shops, Orders, Machines (bỏ cột vai trò/việc đang giữ/Brave max, nút Resume/Reset việc, SetRole),
ConfigOrders, Settings, Files, Logs. Dispatch → chỉ còn tab đơn hàng (`DispatchOrdersTab`). BỎ Fleet (`/` hiện là
dashboard BigSeller — cần trang chủ mới, giữ thẻ `HomeOverview` "đơn chờ hôm nay"), Search, AllData (`/data`),
ConfigAccounts, ConfigAi, ErroredAccounts. `MainLayout`: bỏ link tương ứng; tiêu đề mặc định không còn "BigSeller".
Shared component BỎ: AccountConfigPanel, DispatchKpiPanel, DispatchShopsGrid, ImportExcelWizard, ProductGrid*,
ProductRowModal, RowMapModal, ShopConfigPanel, (kiểm) WorkspaceShopList, DataStorePanel, AcctDashboard.

**HubDatabase (SQLite):** BỎ partial Assignments, Ledger, AccountHome, Search; Leases chỉ giữ account lease
(Reserve/Release/HeartbeatAccounts, ActiveAccountLeases, ReadAccountLeaseLocked); Machines bỏ SetRole/AllRoles/RoleOfLocked,
ResetMachineWork chỉ xoá account_leases (+account_home); LogsErrors bỏ phần account error; `HubDatabase.cs` bỏ
StaleLease/HomeTakeoverAfter/AccountScopedLease, `Fleet()` trả list rỗng cho Leases/Ledger/Roles/Assignments/Interrupted.
**KHÔNG xoá CREATE TABLE nào** (giữ schema).

**ProductDb (Postgres):** GIỮ core + migrations (không đánh số lại), Harvest, HarvestRows.GetHarvestedByItemsAsync,
SellerShops, SellerShopDeletes, AllData.MarkSoldBySkuAsync. BỎ phần còn lại của AllData, Rows, ImportExport, Sku (kiểm
`Friendly`, `TryEnsureSkuIndexAsync`), ProductDbDataOps, ProductXlsxCodec, RowRanges (kiểm DTO còn cần).

**csproj link:** GIỮ HubDtos, MachineSlots, HubDefaults, HubRoutes, KmHoSoGop, ProductDtos, HarvestedProductDtos,
SourceImageDtos, SellerShopDtos, OrderDtos, HubOrderDtos, OrdersSharedConfig + 6 file orders; AssignmentConsts/
ICoordinationHub giữ nếu HubDtos còn cần. BỎ link BigSeller*, ScrapeRestWindow, ShopeeAccount, Ai*, MsLoginSelectors,
ProductResult, ExcelExporter, BigSellerText, IProductDataOps, ProductStoreNotReadyException, ProductGridEngine (kiểm).
Package: bỏ Microsoft.Playwright (chỉ BigSellerLoginService dùng), ClosedXML (+ global using) nếu không còn ai dùng.

**Test Hub:** BỎ DispatchRunParamsTests, FleetRowsBuilderStateTests, LedgerSkippedTests, ca ConfiguredShops trong
FleetViewProjectionTests, HarvestedRowsHttpTests (nếu bỏ route rows/stats). Viết lại MachineOfflineWatchTests.
GIỮ HarvestedProductsHttpTests (fixture dùng chung) và mọi test orders/KM/seller-shop/media/machines.
