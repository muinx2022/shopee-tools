# Shopee Tools

Monorepo các công cụ Shopee (WPF, .NET 8): **Check đơn** (ShopeeSuite) + **Harvest** + **Product Man** + **Hub** (server).
Đang trong lộ trình gộp 3 app desktop thành một — xem `plans/2026-12-10-gop-harvest-product-man-vao-suite.md`.

## Cấu trúc
```
ShopeeTools.sln            MỘT solution: app + test + hub
app/
  Shopee.App/              shell WPF (AssemblyName ShopeeSuite → ShopeeSuite.exe)
  Shopee.Core/             lõi dùng chung (một bản duy nhất)
  Shopee.Toolkit/          tiện ích dùng chung
  Orders/                  module Check đơn (XuLyDonShopee.Core / .App, gsheet-apps-script) — xem app/Orders/CLAUDE.md
  Harvest/                 Shopee.Harvest (exe ShopeeHarvest), Shopee.Workspace (thư viện UI Harvest), Module.MultiBrave, Module.CheckAccount
  ProductMan/              Shopee.ProductMan (thư viện — tab "Product Man" trong ShopeeSuite; trước là exe ShopeeUpload)
extensions/                shared/, shopee-orders/, shopee-harvest/, shopee-seller-sync/, sync-shared.cmd|sh
server/                    Shopee.Hub.Web (Blazor) + deploy/
tests/                     Core, Core.Workspace, Suite, Orders, Workspace, ProductMan, Hub
scripts/                   publish-suite.cmd, release-suite.cmd, publish-harvest.cmd
plans/                     plan hiện hành; plans/cu-workspace/ = plan cũ của app Workspace
assets/  signing/
```

## Gốc dữ liệu (đừng làm mất)
`SuitePaths.IsWorkspaceRoot` đọc knob runtimeconfig `Shopee.DataRoot=Workspace`:
- **ShopeeSuite.exe** (không knob) → `%AppData%\ShopeeSuite`.
- **ShopeeHarvest.exe** (knob khai trong csproj + test của nó) → `%AppData%\ShopeeBackend\Workspace`.
- **Product Man** (tab trong ShopeeSuite, không knob) vẫn dùng `%AppData%\ShopeeBackend\Workspace` qua `SuitePaths.WorkspaceRoot` + `ProductManPaths` (chưa chuyển dữ liệu). Test chốt: `tests/Shopee.ProductMan.Tests/DataRootKnobTests`.
Có test chốt chặn `DataRootKnobTests` ở từng project test.

## Build / test / publish
```bat
dotnet build ShopeeTools.sln
dotnet test tests\Shopee.Core.Tests            :: chạy TỪNG project test một (chạy song song gây chập chờn)
scripts\publish-suite.cmd                       :: publish\ShopeeSuite\ShopeeSuite.exe (self-contained win-x64, kèm extension)
scripts\publish-harvest.cmd                      :: publish\ShopeeHarvest
node --test "extensions/shopee-orders/tests/*.test.mjs"   :: tương tự cho shopee-harvest, shopee-seller-sync
```

## Phát hành (Velopack + GitHub Releases)
Máy dùng thật KHÔNG build và KHÔNG chép thư mục publish. Máy dev: bump `version.txt` + ghi `CHANGELOG.md` →
`scripts\release-suite.cmd` (`vpk download` → `dotnet publish` → `vpk pack` → `vpk upload github`). Máy đích tải
`ShopeeSuite-win-Setup.exe` từ GitHub Releases; cập nhật về sau trong app: Cài đặt → Phiên bản & cập nhật.
