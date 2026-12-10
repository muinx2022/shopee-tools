# Cửa sổ list shop (làn Xem) chuyển hẳn về Product Man

Ngày: 2026-12-10 · Nhánh: `feat/harvest-app` · Trạng thái: CHỜ (làm sau `2026-12-10-bo-dong-bo-sp-khoi-check-don.md`)

## 1. Yêu cầu

> [cửa sổ list shop riêng — Mở shop / Mở shop để xoá / nhóm Tự động] phần này giờ cũng chuyển sang bên product man,
> không dùng bên check đơn nữa

## 2. Hiện trạng (khảo sát 2026-12-10)

Toàn bộ làn Xem (cổng 47822, hồ sơ `profiles/xem/<id>-<kind>`) nằm trong ViewModel check đơn:
- `app/Orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.HoSoXem.cs` (354 dòng — khung `MoTrenHoSoXemAsync`,
  `ChoLuotXemThoatAsync`, `DongCuaSoHoSoXem*`, các cờ `_xem*`), `AccountsViewModel.QuanLySp.cs` (270 — tự động),
  `AccountsViewModel.MoShop.cs` (~240 — Mở shop / mở trang trên cửa sổ xem / `BoXuLyMoShop`), phần Xem trong
  `AccountsViewModel.Phien.cs` (MoListShop*, nhánh Xem của `TaoPhienCauNoi`, `KetCucLatCat`/`KieuKetCucLatCat`/
  `KetLuanLatCat`, `DuoiCauTheoCuaSo`, `DoDanhSachShopVaoLuoi`), `QuanLySpViewModel` + `Views/QuanLySpWindow`,
  `DialogService.ShowQuanLySp`.
- Lối vào từ Product Man: `app/Shopee.App/Infrastructure/InProcessMoCuaSoXem.cs` (+ `AutoHooks`), hợp đồng
  `app/ProductMan/Shopee.ProductMan/Services/MoShopContracts.cs` (`IMoCuaSoXem`, `IAutoProductMan`), ribbon
  `AutoProductManRibbon`. Pipe cũ `MoShopPipeServer` (OrdersModuleHost.MoShop.cs) cho exe Product Man cũ.
- Mọi hàm nền đã PUBLIC trong `XuLyDonShopee.Core` (`OrdersBridgeSession` + `MoDenDanhSachShopAsync`/`MoShopAsync`/
  `ChayQuanLySpMoiShopAsync`, `LanCauNoi.Xem`, `BrowserProfilePaths.ForAccountXem`, `MoShop/*`, repo tài khoản/kết quả).
  Đăng nhập làn Xem nằm trong session (`LoginAndReachPickerAsync`, mật khẩu + email xác minh đọc từ DB check đơn).
- Dính check đơn: Stop / Dừng đã chọn / Dừng tất cả / Hub stop-all huỷ lượt tự động + đóng cửa sổ xem (H1); nút
  "Đóng cửa sổ" check đơn đóng Xem trước rồi mới tới lát cắt làn Chính; `CanStop`/`CoTheDongCuaSo` trộn hai làn;
  đổi kiểu đăng nhập / quên shop / đổi tên đăng nhập từ chối khi cửa sổ xem của tài khoản đang giữ hồ sơ; `Dispose`
  đóng Xem; tài khoản mặc định lấy `_editingId`.

## 3. Thiết kế

1. **Project mới** `app/ProductMan/Shopee.ProductMan.XemLane` (net8.0-windows, WPF; ref `XuLyDonShopee.Core` +
   `Shopee.ProductMan` cho hợp đồng; KHÔNG ref `XuLyDonShopee.App`). Thêm vào `ShopeeTools.sln`, Shopee.App ref nó.
   `Shopee.ProductMan` vẫn KHÔNG ref gì của Orders.
2. **`XemLaneHost`** (một instance cho cả process — cổng 47822 cố định) gộp: khung HoSoXem, QuanLySp, MoShop, MoListShop,
   `InProcessMoCuaSoXem`/`AutoHooks`/`BoXuLyMoShopQuaVm`; cài `IMoCuaSoXem` + `IAutoProductMan` (+ `IMoShopXuLy` cho pipe
   cũ nếu còn giữ). Cửa sổ tiến độ `QuanLySpWindow`/`QuanLySpViewModel` chuyển theo (tiêu đề "Tự động Product Man").
   Dispatcher riêng của host (không dựa `UiDispatch` của Orders). Log của làn Xem hiện ở phía Product Man (dòng trạng
   thái / log của Product Man hoặc cửa sổ tiến độ), KHÔNG vào ActivityLog check đơn.
3. **Cổng phụ thuộc** `IXemLaneServices` (cài ở Shopee.App trên `AppServices` của check đơn, ~60–80 dòng): BaseDir
   (= dirname(Database.Path) — GIỮ NGUYÊN đường hồ sơ Xem cũ, kẻo mất cookie), InvoiceDir, GetAccount/GetAccounts,
   DefaultAccountId (tài khoản đang chọn bên check đơn — chỉ làm gợi ý mặc định cho ô chọn), Results repo, Log,
   OnShopListRead (giữ `UpsertShopsTheoKieu` + `RaiseShopListChanged` + `BaoDanhShop` Hub), OnProductCount
   (`GhiSoSpShopDocDuoc`), HubConfig cho extension. Mất callback nào là lưới Shops / Hub lệch âm thầm ⇒ có test.
4. **Check đơn sạch Xem**: xoá các file/khối trên khỏi Orders.App; bỏ H1 (Stop / Dừng đã chọn / Dừng tất cả / Hub
   stop-all KHÔNG đụng làn Xem nữa); nút "Đóng cửa sổ" chỉ còn lát cắt làn Chính (`CoTheDongCuaSo`/`CanStop`/tooltip
   bỏ nhánh Xem); `Dispose` không đóng Xem (host tự đóng khi app thoát — móc vào đường shutdown của Shell; Job Object
   là lưới cuối); xoá `MoListShopCommand` chết.
5. **Chốt an toàn hồ sơ giữ lại** qua giao diện nhỏ `ICuaSoXemGuard { bool ThuocTaiKhoan(long id); void DongCuaTaiKhoan(long id); }`
   đặt ở Orders (Core hoặc App), host cài, Shopee.App gắn vào `AppServices`: đổi kiểu đăng nhập / quên shop / đổi tên
   đăng nhập vẫn từ chối (hoặc đóng) khi cửa sổ xem của tài khoản đó đang giữ hồ sơ; đổi kiểu đăng nhập vẫn xoá CẢ HAI hồ sơ.
6. Giữ nguyên: `LanCauNoi.Xem`, dấu giết `od-ho-so-xem`, thư mục tạm (không chứa `shopee-orders`), cổng 47822 vá vào
   bản chép extension, gate `_xemTungChay` trước khi dọn thư mục tạm chung, khoá `appDriveKey`, cờ `deleteDrafts` chỉ
   cho lượt Xoá nháp + đóng cửa sổ sau lượt đó, xác minh shop trước khi xoá.
7. **Ghi lại `account_shops.sp_shop_id`** (trước do bước đồng bộ SP của check đơn ghi — đã bỏ ở commit `f79845b`;
   `TimTaiKhoanMoShop` bậc (b) vẫn đọc nó để map shop Product Man → tài khoản check đơn): trong vòng tự động mỗi shop
   (sau khi vào shop), đọc `shop_info` (`readSyncShop`/`DocShopDangMoAsync` — đã dùng cho xác minh xoá nháp) và ghi
   `sp_shop_id` cho đúng (tài khoản, shop picker) qua callback `IXemLaneServices` (hàm ghi ở `ResultsRepository`, cùng
   luật cũ — xem git `f79845b^` để lấy hàm ghi cũ). Chỉ ghi khi đọc chắc (hai lần đọc khớp / cùng luật xác minh), không ghi đè bằng giá trị rỗng.
8. Pipe `MoShopPipeServer` (exe Product Man cũ): trỏ sang host (hoặc bỏ nếu exe cũ đã nghỉ — ghi lý do trong báo cáo).

## 4. Test

Chuyển test theo code: `CuaSoHoSoXemTests`, `QuanLySpViewModelTests`, `MoShopVmTests`, `MoTrangCuaSoXemTests`, phần Xem của
`MoListShopTests` → project test của XemLane (mới, `tests/Shopee.ProductMan.XemLane.Tests`) hoặc Shopee.Suite.Tests;
test Core (`QuanLySpRigTests`, `LanCauNoiTests`, `MoShop*` Core) để nguyên. Bỏ/viết lại test G_*/H1_* theo luật mới
(check đơn KHÔNG đóng Xem). Test mới: Orders.App không còn ký hiệu làn Xem (quét nguồn); callback lưới Shops/Hub/
số SP được gọi; guard hồ sơ; host shutdown đóng Brave Xem.

Nghiệm thu: build `ShopeeTools.sln` 0 warning (trừ xUnit2013 có sẵn ở Hub tests); test từng project không đỏ thêm
(đỏ cũ đã biết); tổng số test được bảo toàn trừ test xoá có lý do.

## 5. Báo cáo thực thi

**Đã làm (theo mục 3):**
- Project mới `app/ProductMan/Shopee.ProductMan.XemLane` (ref Core + Shopee.ProductMan, KHÔNG ref Orders.App; có CLAUDE.md): `XemLaneHost` (IMoCuaSoXem + IAutoProductMan + IMoShopXuLy + ICuaSoXemGuard), `IXemLaneServices`, `InProcessMoCuaSoXem` (chuyển từ Shopee.App), `QuanLySpViewModel`/`QuanLySpWindow`/`QuanLySpDialog`. Cửa sổ tiến độ tự đủ (có danh sách nhật ký riêng).
- Shopee.App: `XemLaneServices` (IXemLaneServices trên AppServices), `ShellViewModel` dựng host + gán `AppServices.CuaSoXemGuard`; thoát app đóng Brave Xem (`App.RunShutdownHooks`, `UpdateService.PrepareShutdownAsync`).
- Orders.App: xoá `AccountsViewModel.HoSoXem/QuanLySp/MoShop`, phần Xem của `.Phien`, `QuanLySpViewModel`, `QuanLySpWindow`, `DialogService.ShowQuanLySp`; gỡ H1 (Dừng/Dừng đã chọn/Dừng tất cả/Hub stop-all/Dispose không đụng Xem); `TinhCanStop` còn 3 tham số. Đổi kiểu đăng nhập / quên shop / đổi tên đăng nhập HỎI `ICuaSoXemGuard`; đổi kiểu vẫn xoá cả hai hồ sơ.
- Core: `ICuaSoXemGuard`, `ResultsRepository.GhiSpShopId` (không ghi rỗng, chỉ cập nhật dòng có sẵn), tham số tuỳ chọn `khiXacMinhShop` ở `ChayQuanLySpMoiShopAsync` (null = hành vi cũ; khác null thì mỗi shop đọc shop_info chắc rồi gọi callback, không chắc thì không ghi nhưng việc vẫn chạy). `AppServices.GhiDanhSachShopDocDuoc` gom đường lưới Shops + báo danh Hub.
- Giữ nguyên: đường dẫn hồ sơ Xem, `LanCauNoi.Xem`, dấu giết `od-ho-so-xem`, thư mục tạm, cổng `_xemTungChay`, `appDriveKey`, cờ `deleteDrafts` + đóng sau xoá, xác minh shop trước xoá.

**Lệch so với spec:**
- Pipe `MoShopPipeServer` KHÔNG khởi động nữa (bỏ `OrdersModuleHost.MoShop.cs`): exe Product Man cũ không còn trong repo, Product Man gọi thẳng `IMoCuaSoXem`. Code pipe + test ở Core giữ. `XemLaneHost` vẫn cài `IMoShopXuLy` cho `InProcessMoCuaSoXem`.
- `sp_shop_id` ghi qua callback `khiXacMinhShop` (thêm tham số tuỳ chọn ở Core) thay vì sửa vòng cũ, để các rig test hiện có không đổi.
- `ICuaSoXemGuard` đặt ở Core (không phải Orders.App) để XemLane cài được mà không ref Orders.App.

**Test (trước → sau):**
- XuLyDonShopee.Tests: 3164 pass (+ vài đỏ đã biết) → 3090 tổng, 3089 pass; chỉ còn đỏ đã biết `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`; `OrdersBridgeSsoTests.SsoQuaCauNoi_ChoReady...` đỏ 1 lần do hết giờ khi chạy cả bộ, chạy lại xanh (chập chờn).
- Shopee.Suite.Tests: 154 pass + 1 đỏ đã biết (`KmVongBonTests.MoiHamSinhCau...`) → 151 pass + cùng 1 đỏ.
- Shopee.ProductMan.Tests: 576 → 576. Shopee.ProductMan.XemLane.Tests (mới): 87 pass. Extension: shopee-orders 109, shopee-seller-sync 511 (không đổi).
- Xoá có chủ ý: `OrdersModuleHostMoShopTests` (9 test pipe host đã bỏ; thay bằng khoá nguồn trong `XemLaneServicesTests`); `MoShopVmTests` các ca Query/Open phụ thuộc lát cắt chính / Flash / phiên check đơn / khoá xuyên máy (7 ca) và `QuanLySpViewModelTests.DanhSachTaiKhoanDoi_*` (hết sự kiện), `MoListShopTests.MoListShop_KhongXinKhoa...` + `MoListShop_ChuaChonTaiKhoan...` (lệnh chuyển sang host; ca tương đương ở XemLaneHostTests), `CuaSoHoSoXemTests` A/B/E/F-Xem/I/J chuyển sang XemLaneHostTests, G_*/H1_* viết lại ở `CheckDonKhongDungCuaSoXemTests`.
- Test mới: `KhongConMaXemLaneTrongOrdersTests` (quét nguồn), `SpShopIdGhiTests`, 4 ca `SpShopId_*` ở `QuanLySpRigTests` (+ Theory 3 việc), `XemLaneServicesTests` (callback lưới/Hub/số SP/sp_shop_id + khoá nguồn Shell), guard/Dispose/thoát app ở `XemLaneHostTests`.

### Vòng sửa phản biện (10/12/2026, sau 71cabff / 9517573)

- **A (Medium-High)** Nhật ký làn Xem không còn đi mất: file bền theo ngày `<Workspace>\logs\xem-lane-yyyy-MM-dd.log` (`XemLaneFileLog`, mỗi dòng `HH:mm:ss [email] …`, trần 4MB xoay sang `.1`, dọn file >30 ngày; thư mục qua `IXemLaneServices.ThuMucNhatKy`, mặc định null cho test); ghi cả dòng phiên `[Cửa sổ xem]`, Mở list shop, tiến độ Mở shop, kết quả từng shop Tự động (kể cả số bản nháp đã xoá), lý do từ chối ghi `sp_shop_id`. KHÔNG ghi vào ActivityLog check đơn.
  Trạng thái hiện ở ribbon Product Man → nhóm "Tự động": `RibbonTextItem` + DataTemplate (`MainWindow.xaml`), Shell nối `XemLaneHost.TrangThaiDoi` → `AutoProductManRibbon.NhanTrangThaiLanXem`; dòng phiên (đăng nhập/OTP/captcha) cập nhật trạng thái khi lượt đang chạy.
- **B (Medium)** Câu từ chối đổi kiểu đăng nhập / đổi tên đăng nhập / quên shop khi người giữ hồ sơ chỉ là cửa sổ list shop: "bấm 'Đóng list shop' ở ribbon Product Man"; sửa tooltip nút "Đóng cửa sổ" (chỉ đóng lát cắt chính).
- **E (Low)** Đường cập nhật: `DongCuaSoXemKhiThoat()` gọi TRƯỚC `await OrdersModuleHost.StopAsync()`. **C** xem mục trên (`OnShopVerified` truyền cờ `khopTheoTenThoi`).
