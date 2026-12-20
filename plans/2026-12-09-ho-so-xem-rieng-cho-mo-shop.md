# Plan: Cửa sổ xem ("Mở list shop" / "Mở shop") chạy trên hồ sơ Brave THỨ HAI, song song với check đơn

- **Ngày:** 2026-12-09
- **Trạng thái:** code xong, chờ thử tay (user chốt "Làm việc 1 trước" 2026-12-09; câu hỏi §6 theo mặc định đề xuất)
- **Người lập:** Opus (phiên chính) · **Người thực thi:** dev subagent · **Kiểm:** nghiệm thu + phản biện
- **Cơ sở:** user thử tay 2026-12-09 — cùng một subaccount Shopee đăng nhập ở một hồ sơ Brave thứ hai (mới tinh)
  trong lúc check đơn đang chạy lát Flash Sale: hai bên cùng chạy, không bên nào bị đăng xuất, duyệt shop ở cửa sổ
  thứ hai không làm hỏng lượt flash.

## 1. Bối cảnh & mục tiêu

**Yêu cầu.** "Mở list shop" (nút) và "Mở shop" do Product Man nhờ qua pipe (cả ý định "Mở shop để xoá") phải mở
bằng một hồ sơ Brave THỨ HAI của tài khoản, chạy song song với check đơn và các lát KM/Combo/Flash — KHÔNG dừng /
chạy lại bất cứ thứ gì. Lần đầu trên hồ sơ mới tự đăng nhập bằng luồng sẵn có của `MoDenDanhSachShopAsync` (thử bản
sạch → hỏng thì đăng nhập Playwright + chờ mã OTP qua hộp thư; vào thẳng thì người dùng tự đăng nhập), từ lần sau
giữ cookie.

**Hiện trạng (đã đọc code).** `MoListShopAsync` (`orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.Phien.cs:3269`)
và `MoMoShopAsync` (`AccountsViewModel.MoShop.cs:158`) cùng đi khung `ChayLatCatAsync` (`Phien.cs:3596`): đặt
`_bridgeRunning`/`TenLatCatDangChay`/`TaiKhoanLatCatDangChay` → `LatCatDoi` (gương Hub hiện "Mở list shop") →
`MuonHoSoAsync` (`:1624`, dừng MỌI phiên, chờ `Sessions.Active` rỗng, `XinKhoaXemAsync` `:4039` xin khoá
`orders:<login>`) → `DongCuaSoCuLai` (`:4249`) → `TaoPhienCauNoi` (`:4169`) trên hồ sơ
`BrowserProfilePaths.ForAccount` = `profiles/<id>-brave` → để cửa sổ ở `_pocProcess`/`_pocAccountId`; cửa sổ đóng ⇒
`TraHoSo` (`:1698`) nhả khoá + chạy lại các phiên đã dừng.

**Thứ dùng chung toàn máy (đã kiểm từng điểm):**
1. **Cổng 47821** — `OrdersBridgeChannel.BridgePort` (`OrdersBridgeChannel.cs:146`), `_channel.Start()` không truyền
   cổng (`OrdersBridgeSession.cs:731`). Extension: `content.js:17` `const DEFAULT_PORT = 47821;`, `core.js:8`
   `export const DEFAULT_PORT = 47821;`. **Chỉ đổi hash URL là hỏng chết người:** trang Shopee tải lại mất hash ⇒
   `content.js` gửi `wake`/`keepalive` với 47821 ⇒ `ws-bridge.connect(nextPort)` (`shared/ws-bridge.js:109–117`) đổi
   cổng ⇒ extension cửa sổ xem nối vào cầu nối check đơn (kết nối mới nhất thắng) ⇒ cướp kênh lệnh. Cổng PHẢI nằm
   sẵn trong bản chép extension. (Phiên chính đã kiểm lại 2 điểm này.)
2. **Diệt trình duyệt** — `OrdersBridgeLauncher.Launch` (`:38`) gọi `FreeProfile(userDataDir, alsoMatchBridgeExtension:
   true)`; `BrowserProfileGuard.BuildProcessFilter` (`:64`) giết mọi brave/chrome/edge có dòng lệnh chứa
   `shopee-orders`. Lọc theo hồ sơ dùng `-like '*<hồ sơ>*'` (CHỨA CHUỖI) ⇒ hồ sơ `profiles\12-brave-xem` sẽ bị mẫu
   `*\profiles\12-brave*` khớp, kể cả khi cờ `alsoMatch` false (`DongTrinhDuyetSach` `OrdersBridgeSession.cs:3392`,
   `LoginBrowserBootstrap:48`).
3. **Thư mục tạm** — `PrepareFreshExtensionCopy` (`OrdersBridgeLauncher.cs:75`) xoá mọi bản chép dưới
   `%TEMP%\shopee-orders-bridge`; nhánh không nạp Product Man (`:57`, mọi lần check đơn mở Brave) gọi
   `ProductManExtension.DonBanChepCuTrongTam` xoá `%TEMP%\shopee-seller-sync-bridge\*` — chính bản chép cửa sổ xem
   đang chạy.
4. **Một ngăn trạng thái trong VM** dùng chung cửa sổ xem + KM/Combo/Flash + Chạy thử + Dò DOM: `_bridgeRunning`,
   `_bridgeCts`, `_bridgeSession`, `_pocProcess`, `_pocAccountId`, `CuaSoXemDangMo`, `TryKillPoc`, `DongCuaSoCuLai`,
   `TheoDoiCuaSoXemThoat`.
5. **Các cửa đọc `CuaSoXemDangMo`** coi cửa sổ xem là "hồ sơ đang bị mượn": `NhipLichFlashAsync:1068`,
   `MoLuotHoanNguyenTu:2224`, `XuLyQuaTranNhuongNguyenTu:2142`, `KhoiChayTuDongCheckDonSauKhoiDongAsync`
   (`AccountsViewModel.cs:598`), `Run` (`:3055`)/`RunSelected` (`:3097`) đóng cửa sổ xem, `CanStop`/`CoTheDongCuaSo`.
6. **Khoá xuyên máy + gương Hub** — cửa sổ xem giữ `orders:<login>` tới `TraHoSo`; gương đẩy "Mở list shop" qua
   `LatCatDangChayCua`. Hub (`DispatchViewLogic.LatCatCuaMay`, `DispatchOrdersTab.razor:409–424`) chỉ HIỂN THỊ.
7. **Giao thức pipe Mở shop** — `stopsCheck`/`closesWindow`/`windowOpen`/`pendingRun`/`running`, mã `flash`/`busy`,
   câu `NhacCheckDonConDung`, `CauLuotHenCheckDon` (`MoShop.cs:85–276`) đều mô tả hành vi mượn hồ sơ.

**KHÔNG phải sửa (đã kiểm):** `StartupJanitor` không quét `profiles`; `BraveFleet.AddManagedRoot(profiles,
chiQuetLucKhoiDong: true)` (`OrdersModuleHost.cs:99`) chỉ quét lúc khởi động (dọn mồ côi `profiles\xem\` lúc đó là
đúng); `BraveWindowMinimizer` chỉ khi `startMinimized`; `ProfileJanitor.XoaModelAiOnDevice` cần đoạn `profiles` ⇒ hồ
sơ mới phải dưới `profiles\`; CDP Playwright cổng 0 (`LoginBrowserBootstrap:102`); xoá tay qua "Mở shop để xoá" và tự
xoá của check đơn đã có claim Hub (`ProductDb.SellerShopDeletes.cs:273–357`, 409 `delete-request-claimed`).

**Bảo vệ cũ giữ nguyên ý nghĩa** (18/08, 19/08, 04/09, 01/12/2026: thứ tự dừng→khoá→đóng, N1, Y1, Y2, "một khoá hai
chủ") — gắn với MƯỢN hồ sơ CHÍNH; KM/Combo/Flash/Chạy thử/Dò DOM vẫn mượn như cũ nên KHÔNG đụng. Đợt này chỉ TÁCH
cửa sổ xem RA khỏi khung đó.

**Quyết định.**
1. **Làn cầu nối thứ hai "Xem"** (record `LanCauNoi` trong Core): cổng riêng (Chính 47821 / Xem 47822 cố định), thư
   mục tạm extension + Product Man riêng, dấu giết riêng. Làn Chính giữ y nguyên từng byte.
2. **Hồ sơ xem `profiles/xem/<id>-<kind>`, KHÔNG `profiles/<id>-brave-xem`** — bộ lọc `-like` so chứa chuỗi.
3. **Cổng vá vào bản chép extension**: sau khi chép, thay `const DEFAULT_PORT = 47821;` trong `content.js` + `core.js`
   bằng 47822 — mỗi file phải khớp ĐÚNG 1 chỗ, không thì NÉM và KHÔNG mở. Chỉ vá khi cổng ≠ 47821. (Không dùng file
   cấu hình: `content.js` là content script thường, đọc qua `getURL` phải mở `web_accessible_resources`.)
4. **Dấu giết làn Xem `od-ho-so-xem`** (không chứa `shopee-orders`): gốc tạm `%TEMP%\od-ho-so-xem-ext\ext-<guid>` và
   `%TEMP%\od-ho-so-xem-sync\sync-<guid>` ⇒ `FreeProfile(alsoMatch: true)` của làn Chính không bao giờ khớp cửa sổ
   xem. Làn Xem khi mở giết theo hồ sơ xem HOẶC dấu `od-ho-so-xem` (cả máy một cửa sổ xem, như nay).
5. **Ngăn trạng thái riêng trong VM + khung mới `MoTrenHoSoXemAsync`**: KHÔNG mượn hồ sơ, KHÔNG khoá
   `orders:<login>`, KHÔNG `_bridgeRunning`/`TenLatCatDangChay`/`LatCatDoi`, KHÔNG `TraHoSo`. Tên cũ của ngăn chính
   (`_pocProcess`, `CuaSoXemDangMo`, `TryKillPoc`, `DongCuaSoCuLai`, `ChayLatCatAsync`) giữ nguyên nghĩa cho Chạy
   thử/Dò DOM ⇒ hơn 20 file test ngăn chính giữ được.
6. **Không xin khoá xuyên máy cho cửa sổ xem.** Xin là SAI: phiên check đơn cùng máy đang giữ cùng khoá; Hub cấp lại
   cho cùng `machine_id` rồi `DELETE … WHERE account_id AND machine_id` của bên nhả trước xoá dòng của bên kia (lỗi
   đã cắn 3 lần, xem `finally` của `ChayLatCatAsync`). Không cần: thử thật 2 phiên song song ổn; xoá SP đã có claim
   Hub. ⇒ gương Hub không còn hiện "Mở list shop"; Hub KHÔNG sửa/deploy.
7. **Product Man (workspace) không sửa**: server luôn trả `stopsCheck=false` ⇒ câu "Check đơn sẽ DỪNG…" bên Product
   Man tự tắt (`MainViewModel.MoShop.cs:103,185,232` đều xét `StopsCheck`).

## 2. Phạm vi

- **Làm:** Core (`LanCauNoi`, đường hồ sơ xem, bộ lọc giết, launcher vá cổng + thư mục tạm theo làn, gốc tạm Product
  Man, cổng `OrdersBridgeSession`); VM (ngăn + khung xem, chuyển Mở list shop/Mở shop, đường đóng/dừng, cửa đọc
  `CuaSoXemDangMo`, form đổi kiểu đăng nhập); giao thức Mở shop đổi nghĩa; tooltip XAML, câu log, chú thích,
  `orders/CLAUDE.md` mục "Cầu nối extension"; test.
- **Không làm:** KM/Combo/Flash/Chạy thử/Dò DOM vẫn mượn hồ sơ chính; không sửa Hub, Product Man; không nhiều cửa sổ
  xem cùng lúc; không gắn video (chỉ để chỗ móc: `LanCauNoi.Xem`, `MoTrenHoSoXemAsync(than…)`, cờ `DangMoHoSoXem`);
  không đổi code extension ngoài 1 dòng chú thích mỗi file.

## 3. Các bước thực hiện

### Bước 1 — Core: làn cầu nối, hồ sơ xem, diệt trình duyệt, thư mục tạm (`orders/XuLyDonShopee.Core/Services`)
1. **File mới `LanCauNoi.cs`**: `public sealed record LanCauNoi(string Ten, int Cong, string GocTamExt, string
   TienToBanChep, string GocTamProductMan, string DauGiet)`; `Chinh` = (`"chinh"`, `OrdersBridgeChannel.BridgePort`,
   `"shopee-orders-bridge"`, `"shopee-orders-"`, `"shopee-seller-sync-bridge"`, `"shopee-orders"`) — trùng hằng hiện
   có; `Xem` = (`"xem"`, 47822, `"od-ho-so-xem-ext"`, `"ext-"`, `"od-ho-so-xem-sync"`, `"od-ho-so-xem"`). Chú thích
   luật: tên gốc tạm làn Xem TUYỆT ĐỐI không chứa `shopee-orders`.
2. **`BrowserProfilePaths.ForAccountXem(baseDir, id, kind)`** → `<baseDir>/profiles/xem/<id>-<kind>` (chú thích vì
   sao không hậu tố `-xem`).
3. **`BrowserProfileGuard`**: thêm `BuildProcessFilter(string userDataDir, string? dauGietThem)` (bản `bool` cũ giữ,
   `true` → `"shopee-orders"`, test cũ không đổi); thêm `FreeProfile(string userDataDir, LanCauNoi lan,
   Action<string>? log)` — Chính y bản cũ `alsoMatch: true`; Xem dùng `dauGietThem = lan.DauGiet`.
4. **`OrdersBridgeLauncher`**: `Launch(..., LanCauNoi? lan = null)`, `ChuanBiExtension(..., LanCauNoi? lan = null)`;
   `PrepareFreshExtensionCopy(src, gocTam, lan)` dùng `lan.GocTamExt`/`lan.TienToBanChep`, chỉ xoá bản chép CÙNG
   làn; mới `internal static void VaCongMacDinh(string thuMucBanChep, int cong)` — với `content.js` và `core.js` thay
   đúng 1 lần `"const DEFAULT_PORT = 47821;"` → `$"const DEFAULT_PORT = {cong};"`, số chỗ khớp ≠ 1 ⇒
   `InvalidOperationException("Không vá được cổng cửa sổ xem … — KHÔNG mở để khỏi cướp cầu nối check đơn")`; chỉ gọi
   khi `lan.Cong != BridgePort`. Nhánh `!napProductMan` gọi `DonBanChepCuTrongTam(gocTam, lan.GocTamProductMan)` (làn
   Chính chỉ dọn gốc của nó). `FreeProfile(userDataDir, lan, log)`. Mới `DonBanChepCuaLan(LanCauNoi lan, string?
   gocTam = null)` dọn cả hai gốc tạm của làn (best-effort) — dùng khi cửa sổ xem đóng để token Hub không nằm lại.
5. **`ProductManExtension`**: `ChepBanMoi(..., string? thuMucGoc = null)`, `DonBanChepCuTrongTam(gocTam, thuMucGoc =
   null)`; mặc định `ThuMucGocTam` cũ (`:70`).
6. **`OrdersBridgeSession`**: ctor (`:636`) thêm `LanCauNoi? lan = null` → `_lan = lan ?? LanCauNoi.Chinh`;
   `StartBridgeAndLaunch` (`:722`) `_channel.Start(_lan.Cong)` + truyền `_lan` vào `Launch`; tách hàm thuần
   `internal static string DungStartUrl(string baseUrl, int cong)`.
7. **Extension**: chỉ thêm chú thích cạnh `content.js:17` và `core.js:8`: "C# vá dòng này trong bản chép của cửa sổ
   xem (`OrdersBridgeLauncher.VaCongMacDinh`) — giữ NGUYÊN chữ". Không đổi code.

**Test Bước 1** (`orders/XuLyDonShopee.Tests`):
- `BrowserProfilePathsTests`: `ForAccountXem` ra `profiles\xem\12-brave`; với id 1/12/123 đường chính không là chuỗi
  con của đường xem và ngược lại; có đoạn `profiles`.
- `BrowserProfileGuardTests`: bộ lọc làn Xem chứa `od-ho-so-xem`, không `shopee-orders`; làn Chính y nguyên từng
  byte; dòng lệnh mẫu cửa sổ xem (`BuildCleanPocArgs` với hồ sơ xem + 2 bản chép làn Xem) không chứa `shopee-orders`
  và không chứa đường hồ sơ chính.
- `OrdersBridgeLauncherTests`/`NapProductManTests`: (a) `ChuanBiExtension(lan: Xem)` chép vào gốc `od-ho-so-xem-ext`,
  tên không chứa `shopee-orders`, `content.js`/`core.js` có `DEFAULT_PORT = 47822` và không còn 47821; (b) bản chép
  làn Chính giống nguồn từng byte; (c) làn Chính `ChuanBiExtension` không xoá thư mục giả của làn Xem (ext + sync) và
  ngược lại; (d) nguồn thiếu dòng / có 2 dòng ⇒ ném; (e) test khoá nguồn thật: `extensions/shopee-orders/content.js`
  và `core.js` mỗi file đúng 1 lần chuỗi vá.
- `DungStartUrl(…, 47822)` ra `#_od_ws=47822`.

### Bước 2 — VM: ngăn xem + khung `MoTrenHoSoXemAsync` (file mới `AccountsViewModel.HoSoXem.cs`)
1. **Trạng thái**: `_xemPhien`, `_xemCts`, `_xemDangMo`, `_xemTenViec`, `_xemTaiKhoan`, `_xemCuaSo`. Properties
   `public bool CuaSoHoSoXemDangMo` (`_xemCuaSo` còn sống; nuốt lỗi như `CuaSoXemDangMo`), `internal bool
   DangMoHoSoXem`, `internal long? TaiKhoanCuaSoHoSoXem`.
2. **`TaoPhienCauNoi`** (`Phien.cs:4169`) thêm `LanCauNoi? lan = null`: làn Xem dùng `ForAccountXem`, truyền `lan` vào
   ctor, bọc log `m => Log.Append(email, "[Cửa sổ xem] " + m)`.
3. **`internal async Task MoTrenHoSoXemAsync(tenViec, cauBatDau, trangThaiBatDau, than, bool doVaoLuoiShops = false,
   long? accountIdChiDinh = null, Action<KetCucLatCat>? baoKetCuc = null)`**:
   1. chốt tài khoản (`accountIdChiDinh ?? _editingId`), không có ⇒ `KhongCoTaiKhoan`;
   2. `_xemDangMo` ⇒ log "Đang {tenViec} rồi…" + `DangBan(_xemTenViec)` (chỉ chốt trong ngăn xem; `_bridgeRunning`
      không chặn);
   3. đặt `_xemDangMo`/`_xemTenViec`/`_xemCts`, `BaoCoDoiCuaSoXem()`;
   4. `DongCuaSoHoSoXemCu()` — kill `_xemPhien?.Process` + `_xemCuaSo`, xoá chủ, không huỷ token;
   5. `_xemTaiKhoan = accountId` TRƯỚC khi phóng; dựng phiên làn Xem; `DocXongPicker` →
      `DoDanhSachShopVaoLuoi(accountId, shops, luotChayMoi: false)` khi `doVaoLuoiShops`;
   6. login bằng `VaoThangBanHang.DungLoginChoVong`; chạy `than` trong `try/finally` — finally gán lại CẶP
      `_xemCuaSo = session.Process; _xemTaiKhoan = accountId;` rồi `TheoDoiCuaSoHoSoXemThoat`;
   7. `catch`: `OperationCanceledException` ⇒ `BiHuy`; khác ⇒ `Loi` (câu như khung cũ);
   8. `finally`: Dispose phiên (nhả 47822) + cts, hạ `_xemDangMo`, `BaoCoDoiCuaSoXem()`, `BaoKetCucLatCat` ở CUỐI.
   KHÔNG `MuonHoSoAsync`/`XinKhoaXemAsync`/`TraHoSo`/`LatCatDoi`/`TenLatCatDangChay`. Chú thích đầu hàm ghi lý do
   (§1 quyết định 5–6 + cuộc thử 2026-12-09).
4. **`DongCuaSoHoSoXem()`** (huỷ + đóng): huỷ `_xemCts`, kill `_xemPhien?.Process`/`_xemCuaSo`, xoá chủ,
   `BaoCoDoiCuaSoXem()`, `OrdersBridgeLauncher.DonBanChepCuaLan(LanCauNoi.Xem)` (nền, best-effort).
   **`TheoDoiCuaSoHoSoXemThoat(p)`**: marshal UI, `ReferenceEquals(_xemCuaSo, p)`, xoá chủ, báo đổi, dọn thư mục tạm.
   KHÔNG `TraHoSo`.
5. **Seam test** (khuôn `ThanMoShop`): `internal Func<OrdersBridgeSession, OrdersLoginParams, CancellationToken,
   Task<OrdersBridgeSliceResult>> ThanMoListShop = (p, l, ct) => p.MoDenDanhSachShopAsync(l, napProductMan: true,
   ct);` — BẮT BUỘC (bỏ khoá thì test không còn dùng "hook khoá từ chối" làm bẫy chặn; không seam là test phóng Brave
   thật).
6. **`MoListShopAsync`** (`Phien.cs:3269`) → `MoTrenHoSoXemAsync`, thân dùng `ThanMoListShop`, `doVaoLuoiShops:
   true`. Sửa `cauBatDau`/`trangThaiBatDau`/xmldoc (`:3254–3267`): bỏ "tạm dừng check đơn" và "tự đóng khi bất kỳ tài
   khoản nào bắt đầu vòng chạy"; nói "hồ sơ Brave riêng cho xem; lần đầu phải đăng nhập (có thể chờ nhập mã)".
7. **`BaoCoDoiCuaSoXem`** (`:3174`) bắn thêm `CuaSoHoSoXemDangMo`. `CoTheDongCuaSo` (`:67`) = `CuaSoHoSoXemDangMo ||
   DangMoHoSoXem || CuaSoXemDangMo || _bridgeRunning`. `CanStop` thêm hai vế vào `TinhCanStop` (chữ ký thuần 4 tham
   số, test ma trận cập nhật).
8. **Đường đóng/dừng**:
   - `DongCuaSoXem` (`:2939`): ngăn xem có cửa sổ hoặc đang mở ⇒ CHỈ `DongCuaSoHoSoXem()` + log `CauDaDongCuaSoXem`,
     KHÔNG đụng ngăn chính; ngăn xem trống ⇒ hành vi cũ `DongCuaSoXemVaBao`.
   - `StopAllAsync` (`:2916`) thêm `DongCuaSoHoSoXem()`; `StopSelected` (`:2884`) đóng ngăn xem nếu
     `TaiKhoanCuaSoHoSoXem ∈ ids`; `DungMotTaiKhoanAsync` (`:2631`) bước (4) đóng ngăn xem nếu chủ = `accountId`;
     `Stop` (`:2993`) đóng ngăn xem nếu chủ = `_editingId`.
   - `Run`/`RunSelected`: KHÔNG đụng ngăn xem (code giữ, sửa chú thích). `Dispose` (`AccountsViewModel.cs:123`)
     best-effort `DongCuaSoHoSoXem()`.
9. **Cửa cũ đọc `CuaSoXemDangMo`**: code GIỮ (nay nghĩa là "cửa sổ để lại của lát cắt trên hồ sơ chính — Chạy thử /
   Dò DOM"); chỉ sửa chú thích + câu log (`NhipLichFlashAsync :1063–1074`, `MoLuotHoanNguyenTu :2224–2229`,
   `XuLyQuaTranNhuongNguyenTu :2142–2146`, `AccountsViewModel.cs:598`). KHÔNG thêm `CuaSoHoSoXemDangMo` vào các cửa
   này.
10. **Form** (`AccountsViewModel.Form.cs`): `TaiKhoanDangGiuHoSo` (`:363`) và `TuChoiQuenShopLucNay` (`:356`) thêm vế
    `TaiKhoanCuaSoHoSoXem == accountId && (CuaSoHoSoXemDangMo || DangMoHoSoXem)`; `DonHoSoDeDoiKieuDangNhap` (`:372`)
    dọn CẢ hồ sơ chính lẫn hồ sơ xem — một bên hỏng ⇒ không lưu, câu lỗi nêu thư mục hỏng.
11. **Hub**: không đổi (`LatCatDangChayCua` vẫn đọc ngăn chính).

**Test Bước 2** (file mới `CuaSoHoSoXemTests.cs`; dựng VM như `MoListShopTests.DungVm`, rót `ThanMoListShop`/
`ThanMoShop` giả, cửa sổ giả là tiến trình rẻ `cmd /c ping -n 60` theo khuôn `CuaSoGia`):
- (a) đang check đơn, bấm Mở list shop ⇒ `StopCalls == 0`, `AcquireAccountLease` không gọi, `LatCatDoi` không bắn,
  `TenLatCatDangChay == null`, `DangChayFlashHoacCauNoi() == false`, `LatCatDangChayCua(id) == null`, lưới Shops được
  đổ.
- (b) ngăn chính đang chạy (`DatTenLatCatChoTest(giuCauNoi: true)`) ⇒ Mở list shop vẫn chạy.
- (c) cửa sổ xem đang mở, chạy `ChayLatCatAsync` (`dongCuaSoKhiXong` true/false) ⇒ tiến trình cửa sổ xem còn sống.
- (d) chỉ có cửa sổ xem ⇒ `NhipLichFlashAsync` vẫn mở gói.
- (e) chỉ có cửa sổ xem, lượt hẹn tới mốc ⇒ `ChayLaiPhienCheckDon` gọi đúng 1 lần, không chuyển giao.
- (f) có cửa sổ xem + KM đang chạy, "Đóng cửa sổ" ⇒ chỉ cửa sổ xem chết, token KM không huỷ; ngăn xem trống ⇒ huỷ
  ngăn chính như cũ.
- (g) Dừng tất cả đóng cửa sổ xem; `StopSelected` chỉ đóng khi chủ được tick; Hub `stop-all` của chủ đóng (kể cả khi
  ngăn chính tài khoản khác đang chạy), của tài khoản khác không.
- (h) `Run`/`RunSelected`/`TruyCapTk` của chủ không đóng cửa sổ xem.
- (i) cửa sổ xem tự thoát ⇒ ngăn xem trống, `Sessions.Start` không bị gọi, nút báo đổi.
- (j) Mở list shop lần 2 khi lần 1 còn chạy ⇒ `DangBan`; mở cho B khi cửa sổ A còn ⇒ cửa sổ A bị kill.
- (k) đổi kiểu đăng nhập: `DonHoSoTrinhDuyet` được gọi với CẢ HAI đường; bị từ chối khi cửa sổ xem của tài khoản đó
  đang mở.
- (l) `CoTheDongCuaSo`/`CanStop` báo đổi trong một lượt khung mới.

### Bước 3 — Giao thức "Mở shop" đổi nghĩa (`AccountsViewModel.MoShop.cs`; `MoShopGiaoThuc.cs` chỉ chú thích)
1. `MoMoShopAsync` → `MoTrenHoSoXemAsync(TenViecMoShop, …, doVaoLuoiShops: true, accountIdChiDinh: accountId,
   baoKetCuc: …)`; giữ ép `ShopIdDaLuu` cho vào thẳng và `phien.MoTrangXoaSp`.
2. `CauNoiDangBan()` → `(Busy, $"Đang mở cửa sổ xem '{_xemTenViec}' — đợi xong rồi thử lại.")` chỉ khi
   `DangMoHoSoXem`. KHÔNG còn mã `flash`, KHÔNG chặn vì lát cắt chính. Hằng `MoShopMa.Flash` giữ để tương thích.
3. `HoiMoShop`/`MoMoShopAsync`: `stopsCheck = false` luôn; `closesWindow = CuaSoHoSoXemDangMo || DangMoHoSoXem`;
   `pendingRun`/`running = null`; KHÔNG nối `CauLuotHenCheckDon()` nữa.
4. Kết quả `open`: `ChotCuaSoSauLuot(kq, CuaSoHoSoXemDangMo)`, `StopsCheck = false`.
5. XOÁ hàm hết dùng (grep lại trước): `NhacCheckDonConDung`, `CauLuotHenCheckDon`, `GioHenChayLai`,
   `DangCoPhienCheckDon`, `DangCoPhienThatSuDung`, `DangCoLuotHoanChayLaiCheckDon`. `GhepKetQuaMoShop`: nhánh
   `KhongMuonDuocHoSo` giữ một câu ngắn, bỏ đoạn X2; nhánh `DangBan` nói "đang mở cửa sổ xem".
6. Sửa xmldoc đầu `MoShop.cs` (`:11–22`) và `MoShopTraLoi` (`MoShopGiaoThuc.cs:67–75`): `stopsCheck` "từ 2026-12 luôn
   false — cửa sổ xem chạy ở hồ sơ riêng".

**Test Bước 3** (`MoShopVmTests.cs`): giữ `KetCuc_*` (`:152–290`), `Query_KhongThayTaiKhoan…`, `BoXuLyMoShop_…`,
`LayShopChoMoShop_…`, `Open_ShopIdCuaTaiKhoanVaoThang…`, `Open_MoiCodeCuaThan…`, `Open_ThanHuy…`. Viết lại/xoá:
`Query_StopsCheck_KhiCoPhienCheckDonDangChay` → "StopsCheck luôn false"; `Query_LatCatKhacDangChay_Busy…_Flash` →
"lát cắt chính/flash vẫn Ok; chỉ Busy khi cửa sổ xem đang mở dở"; `Query_KhongDoiGiTrenMay_…` thêm "không dừng
phiên"; `Open_KhongThayTaiKhoan_VaBanFlash_…` → flash không chặn; `Open_KhongMuonDuocHoSo_…` xoá;
`Open_ThanhCong_DungKhungMuonHoSo_…` → "không dừng phiên, không xin khoá, cửa sổ ở lại, `WindowOpen=true`";
`Open_DongCuaSoCuTruoc_…` → cửa sổ xem cũ bị thay; `Open_ThuHai_Busy_…` → Busy theo ngăn xem;
`GhepKetQua_MaTranMoiKieuKetCuc` cập nhật câu; `X1_*`, `Z1_*`, `N5_*`, `X2_*`, `X7_*` xoá, thay bằng một test
"`pendingRun`/`running` null, message không có câu hẹn"; `Z3_*` giữ `ChotCuaSoSauLuot` thuần với `StopsCheck` false.
Thêm: "Mở shop để xoá" (`YDinhXoaSp`) khi check đơn đang chạy ⇒ `MoTrangXoaSp == true`, phiên không bị dừng.

### Bước 4 — UI, câu chữ, tài liệu
1. `AccountsView.xaml`: tooltip `MoListShopButton` (~`:765`) "Mở Brave bằng hồ sơ RIÊNG cho xem của tài khoản này
   (khác hồ sơ check đơn) → SSO → trang chọn shop rồi dừng. Check đơn / KM / Flash vẫn chạy song song, KHÔNG bị dừng.
   Lần đầu phải đăng nhập (có thể chờ bạn nhập mã); lần sau giữ cookie."; tooltip `DongCuaSoXemButton` (~`:693`)
   "Đóng cửa sổ xem (Mở list shop / Mở shop). Không có cửa sổ xem thì huỷ lượt đang chạy trên hồ sơ chính (như cũ).".
   Binding giữ nguyên.
2. Chú thích: `Phien.cs` `:1552–1561`, `:3255–3267`, `:3807–3812`, `:3843–3848`; `ProductManExtension.cs:50–55,
   :67–70`; `OrdersBridgeLauncher.cs:15, :29–32`; `OrdersBridgeSession.cs:508, :528–531, :1853–1859`;
   `BrowserProfileGuard.cs:33–36`. Grep thêm `Mở list shop`, `CuaSoXemDangMo` trước khi chốt.
3. `orders/CLAUDE.md` mục "Cầu nối extension": HAI làn — 47821 (check đơn + mọi lát cắt) và 47822 (cửa sổ xem, cổng
   vá vào bản chép); hồ sơ xem `profiles/xem/<id>-<kind>`; bỏ câu "Một phiên/lần chạy (chưa đa-lane)".
4. (Ghi sổ, không làm) Product Man: câu xác nhận/tooltip "dừng check đơn" thành chữ chết; Hub `LatCatIcon` còn nhánh
   "Mở list shop" cho client cũ — vô hại.

### Bước 5 — Sửa test cũ còn lại
- `MoListShopTests`: `MoListShop_MayKhacDangGiuKhoa_TuChoi_KhongMoGi` (`:220`) → "Mở list shop KHÔNG xin khoá xuyên
  máy; hook khoá từ chối không cản"; `MoListShop_ChuaChonTaiKhoan_KhongLamGi` (`:250`) → bẫy bằng `ThanMoListShop`;
  test gọi `ChayLatCatAsync` trực tiếp giữ, chỉ sửa chú thích.
- `FlashGoiKheNghiTests.ConCuaSoXemDangMo_ThiKhongMoGoi` (`:432`): đổi khẳng định câu log (`:450`); thêm test "cửa sổ
  HỒ SƠ XEM mở ⇒ vẫn mở gói".
- `KmTraHoSoKhiNemTests`, `HoanChayLaiVoiCuaSoTests`, `BanThuCuaSo`, `VongSua3Tests`, `ChuyenKhoaXemTests`,
  `LatCatDongGiuaChungTests`, `LatCatChoGuongTests`, `MoListShopNapProductManTests`: hành vi không đổi; sửa chú thích/
  tên việc nếu nói "Mở list shop/Mở shop". `MoListShopNapProductManTests` thêm ca `napProductMan` làn Xem chép vào
  `od-ho-so-xem-sync`.
- `NapProductManTests.ChuanBiExtension_DongLenhBrave_VanChuaShopeeOrders_…` (`:290`) giữ cho Chính; thêm bản làn Xem
  khẳng định KHÔNG chứa `shopee-orders`.
- Node (`extensions/shopee-orders/tests/extension-files.test.mjs`): khẳng định dòng `const DEFAULT_PORT = 47821;` còn
  nguyên chữ trong `content.js` và `core.js`.

### Bước 6 — Thứ tự làm & kiểm
Bước 1 → test Core; Bước 2+3; Bước 4+5; `dotnet build` solution suite (0 warning mới), `dotnet test` orders tests,
suite tests, node test `shopee-orders`; thử tay theo §4; phát hành Velopack như thường lệ. Hub không deploy.

## 4. Tiêu chí nghiệm thu

- [ ] Build 0 warning mới; test orders, suite, node `shopee-orders` xanh; test mới Bước 1–3 có mặt.
- [ ] **Thử tay, máy thật, subaccount A đang check đơn giữa vòng, đang trong một shop**, bấm "Mở list shop" cho A:
  nhật ký KHÔNG có "Tạm dừng check đơn"; `Get-CimInstance Win32_Process -Filter "Name='brave.exe'" | Select
  ProcessId,CommandLine` thấy hai `--user-data-dir` (`…\profiles\<id>-brave` và `…\profiles\xem\<id>-brave`); lần đầu
  đăng nhập/chờ mã chạy trên cửa sổ thứ hai rồi tới trang chọn shop; nhật ký check đơn của A KHÔNG có "Trình duyệt
  sạch … THOÁT", "Dọn hồ sơ trình duyệt: đã đóng N cửa sổ", hay cặp "extension ĐỨT/NỐI" bất thường.
- [ ] Ở cửa sổ xem bấm qua nhiều trang Seller Centre (hash rụng) ≥ 5 phút: `Get-NetTCPConnection -LocalPort
  47821,47822 -State Established` cho thấy Brave hồ sơ xem chỉ nối 47822; nhật ký check đơn không có "extension NỐI
  vào" lạ.
- [ ] Đóng cửa sổ xem rồi mở lại ⇒ vào thẳng trang chọn shop, KHÔNG phải đăng nhập; `%TEMP%\od-ho-so-xem-*` được dọn
  sau khi đóng; `%TEMP%\shopee-orders-bridge\*` của check đơn còn nguyên suốt lúc cửa sổ xem mở.
- [ ] Product Man "Mở shop" và "Mở shop để xoá" khi check đơn đang chạy: không hỏi "dừng check đơn", check đơn không
  dừng, shop mở đúng.
- [ ] Gói Flash/KM chạy trong lúc cửa sổ xem mở: gói mở được, cửa sổ xem sống; ngược lại mở cửa sổ xem giữa gói: gói
  không bị cắt.
- [ ] "Đóng cửa sổ" khi KM đang chạy chỉ đóng cửa sổ xem; "Dừng tất cả" đóng cả cửa sổ xem.
- [ ] Trang điều phối Hub: dòng A vẫn hiện trạng thái phiên check đơn, không hiện "Mở list shop".
- [ ] Tắt app khi cửa sổ xem đang mở ⇒ Brave chết theo (Job Object); mở lại app ⇒ `profiles\xem\<id>-brave` còn
  nguyên.
- [ ] Tài khoản vào thẳng banhang: mở cửa sổ xem lần đầu (đăng nhập tay) trong lúc check đơn của nó chạy ⇒ không
  bên nào bị đá (§6 câu 5).

## 5. Rủi ro & lưu ý

- **Cướp cầu nối nếu vá cổng hỏng** — nặng nhất. Chặn ba lớp: vá khớp đúng 1 chỗ không thì ném và không mở; test
  khoá nguồn extension; chú thích "giữ nguyên chữ" ở cả hai file JS.
- **Ngữ cảnh shop phía server** ("sticky shop server-side", plan 18/08). Thử 2026-12-09 cho thấy duyệt shop không hỏng
  flash, nhưng chưa thử ca check đơn đang "Chuẩn bị hàng / in phiếu" ở shop Y trong lúc cửa sổ xem mở shop X — thử
  tay phải soi riêng ca này (log "lệch shop"/"không đóng được tab").
- **OTP đụng nhau**: hai làn cùng đăng nhập lại Playwright trong vài phút ⇒ hai thư mã, bộ đọc có thể lấy nhầm ⇒ một
  bên hỏng, bấm lại được. Hiếm (làn xem chỉ đăng nhập lần đầu). Chấp nhận.
- **Hộp thư Microsoft trên hồ sơ mới** có thể hỏi xác minh "đăng nhập lạ" lần đầu — người dùng làm tay một lần nếu
  luồng hiện có không xử.
- **Hai máy**: máy khác chạy check đơn cho A trong lúc máy này mở cửa sổ xem A — trước khoá chặn, nay không. Cuộc thử
  chỉ cùng máy. (§6 câu 2.)
- **Đĩa**: mỗi tài khoản thêm một hồ sơ (vài trăm MB).
- **SQLite**: cửa sổ xem ghi `account_shops`/số SP song song luồng phiên — kết nối mỗi lệnh, có chờ khi bận; chấp nhận.
- **Chỗ móc gắn video sau này**: `LanCauNoi.Xem`, `ForAccountXem`, `MoTrenHoSoXemAsync(than…)`, `DangMoHoSoXem`.

## 6. Câu hỏi để ngỏ (đi theo mặc định đề xuất)

1. Đường hồ sơ xem: `profiles/xem/<id>-brave` (bộ lọc giết so chứa chuỗi).
2. Cửa sổ xem KHÔNG xin khoá `orders:<login>`, KHÔNG báo gương Hub.
3. Lệnh Hub "✖ Dừng" (`stop-all`) của tài khoản có đóng cửa sổ xem của nó.
4. "Đóng cửa sổ" khi không có cửa sổ xem vẫn huỷ lát cắt hồ sơ chính như cũ.
5. Tài khoản vào thẳng banhang cũng đi hồ sơ xem; nếu thử thật bị đá phiên thì thêm cửa `VaoThang` đi lại
   `ChayLatCatAsync`.
6. Không sửa câu chữ Product Man đợt này.
7. Một cửa sổ xem cho cả máy, cổng cố định 47822.
8. Dọn bản chép tạm làn xem (có token Hub) khi cửa sổ xem đóng và đầu mỗi lần mở.

---

## Báo cáo thực thi (điền sau khi xong)

**2026-12-09 — code xong, chờ thử tay §4.** Trạng thái: chờ thử tay.

- Bước 1–5 làm theo plan. Lệch nhỏ: `OrdersBridgeSession.DonBanChepTamCuaLan` (cầu public cho App vì launcher là
  internal); hook test `DonTamLanXem` (nhận mốc `DateTime`); seam `PhienCauNoiDuocDungChoTest`; `VaCongMacDinh` xoá
  bản chép khi vá hỏng rồi mới ném.
- Phản biện độc lập: không thấy đường nào một làn giết / cướp cổng / xoá bản chép của làn kia. Đã sửa 5 điểm nó nêu:
  (1) bấm Đóng giữa lúc Brave đang phóng ⇒ giết, không nhận làm cửa sổ xem; (2) VM chưa từng mở cửa sổ xem không dọn
  gốc tạm (Dispose của test không còn xoá `%TEMP%\od-ho-so-xem-*` thật); (3) Suite khởi động dọn gốc tạm làn Xem
  (bản chép Product Man có token Hub) sau `BraveFleet.StartupSweep`; (4) dọn nền chỉ xoá thư mục tạo TRƯỚC mốc lúc
  hẹn dọn (không xoá bản chép của lượt mở ngay sau); (5) test khoá nối dây: phiên của khung xem dùng
  `profiles\xem\<id>-brave` + `LanCauNoi.Xem`, `Launch` gọi `FreeProfile(userDataDir, lan, log)`, cầu nối mở
  `_channel.Start(_lan.Cong)`.
- Lỗ test có từ trước, đã bịt: `FlashGoiKheNghiTests.GoiToanKhongDo_ThiNhipVanMoGoiSau` (và các fixture flash khác)
  chạy thân flash thật ⇒ Playwright bật Brave thật rồi treo. Fixture nay mặc định từ chối khoá.
- Kiểm: build orders tests + Shopee.Suite 0 warning; bộ test liên quan 642/643 (đỏ: `MoListShopTests.PhienRoiLoi_*`
  do thư mục sót `%TEMP%\profiles\1-brave`), không Brave nào là con testhost; full run (trừ `MoShopPhienTests`)
  3771/3780 — 4 đỏ đã biết + 5 timeout do tải, chạy riêng xanh; node `shopee-orders` 121/122 (đỏ: bản chép
  `seller-sync-core.js` lệch workspace — có từ trước).
- Có từ trước, chưa sửa: `MoShopPhienTests` treo ngay cả ở HEAD (`Subacc_KhongThayDongTrenPicker_AtPicker_KhongBamGi`).
