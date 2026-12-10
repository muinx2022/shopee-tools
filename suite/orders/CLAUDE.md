# Module Đơn hàng (`orders/`)

Theo dõi + xử đơn Shopee Seller Centre: đăng nhập Nền tảng tài khoản phụ (`subaccount.shopee.com`) → SSO sang
Seller Centre → lặp qua từng shop (đọc đơn, đặt địa chỉ lấy hàng, Chuẩn bị hàng, in phiếu, check đơn trả hàng)
→ lưu SQLite + đẩy Google Sheet/Hub.

## Ba project

| Project | Vai trò |
|---|---|
| `XuLyDonShopee.Core` | Thư viện lõi: model, `Data/` (SQLite qua `Microsoft.Data.Sqlite`), `Services/` (luồng đăng nhập Playwright, cầu nối extension, parser, GSheet). Ref `shared/Shopee.Toolkit` — **KHÔNG** ref `suite/Shopee.Core`. |
| `XuLyDonShopee.App` | **WPF** (`net8.0-windows` + `UseWPF`) + `CommunityToolkit.Mvvm`. Build ra **DLL**, không phải exe — shell `Shopee.Suite` nạp làm module. `ViewModels/`, `Views/` (`*.xaml` + `Styles/` + `Controls/`), `Services/` (vòng đời phiên, đẩy hub/GSheet). |
| `XuLyDonShopee.Tests` | xUnit, cũng `net8.0-windows` + `UseWPF` (có test dựng control WPF thật). `Using Include="Xunit"` sẵn nên file test không cần `using Xunit;`. |

`Nullable=enable` cả ba. Khung đích: Core `net8.0`, App + Tests `net8.0-windows`. Hai project nguồn đều mở
`InternalsVisibleTo` cho Tests → **test thẳng được hàm `internal`**, không phải nới `public` chỉ để test.

> Module này TỪNG chạy Avalonia; đã port sang WPF xong ở đợt 6 (31/07/2026). Nhánh `avalonia` chỉ còn cho
> hướng Ubuntu — đừng lấy nó làm hiện trạng của `orders/`.

## Build / test

```
dotnet build orders/XuLyDonShopee.App/XuLyDonShopee.App.csproj
dotnet test  orders/XuLyDonShopee.Tests/XuLyDonShopee.Tests.csproj
```

Sửa cả `shared/` hoặc `suite/` thì build cả solution: `dotnet build ShopeeSuite.sln`. Giữ **0 warning** — đó là
mốc nghiệm thu, không phải mong muốn.

## Quy ước code

- **Tên tiếng Việt KHÔNG DẤU cho luật nghiệp vụ.** Hàm/hằng mang một quyết định nghiệp vụ thì đặt đúng tên
  nghiệp vụ đó: `NenXoaDonKetThuc`, `QuyetDinhLuotTraHang`, `QuyetDinhSauDatDiaChi`, `LuuMaTraHang`,
  `TranDonMoiLuotShop`, `ChuKyThuong`. Hạ tầng thuần kỹ thuật (`TryReadSlipBase64`, `ParseOrdersJson`) giữ
  tiếng Anh. Comment/xmldoc viết tiếng Việt CÓ dấu.
- **Hàm thuần tách khỏi hàm đụng trình duyệt** để test được không cần Playwright — xem `LoginParsers`,
  `UocTinhDon`, `ShopFlowRunner.QuyetDinh*`. Thêm luật mới thì tách hàm thuần rồi test ma trận ca.
- **Best-effort thì nuốt lỗi, nhưng phải để lại dấu vết.** `catch (Exception ex)` catch-all chỉ-ghi-log dùng
  `ex.ToString()` (đủ stack để lần ra); nhánh lỗi ĐÃ phân loại (vd `catch (InvalidOperationException)` =
  extension chưa kết nối) và mọi chuỗi hiện ra UI/`StatusText` giữ `ex.Message` cho gọn.
- **Số trần/hạn giờ phải có tên.** Hạn từng chặng cầu nối nằm ở `OrdersBridgeChannel.ChoChang`; đừng rắc
  `TimeSpan.FromSeconds(n)` trần vào chỗ gọi.

## Cầu nối extension

App không tự lái DOM Seller Centre (Playwright bị anti-bot chặn) mà nói chuyện với extension
`extensions/shopee-orders` qua WebSocket loopback. Có **HAI làn** (`LanCauNoi`), mỗi làn một bộ cổng + thư mục tạm + dấu giết:

- **Chính** — cổng cố định `OrdersBridgeChannel.BridgePort` = **47821** (khớp `DEFAULT_PORT` trong `content.js`/`core.js` — đổi một bên là
  gãy), hồ sơ `profiles/<id>-<kind>`: check đơn + mọi lát cắt (KM/Combo/Flash/Chạy thử/Dò DOM), mượn hồ sơ + khoá xuyên máy như cũ.
- **Xem** — cổng **47822**, hồ sơ `profiles/xem/<id>-<kind>` (KHÔNG hậu tố `-xem`: bộ lọc giết so CHỨA CHUỖI): "Mở list shop" và
  Product Man "Mở shop" (`AccountsViewModel.MoTrenHoSoXemAsync`), chạy SONG SONG với check đơn, không mượn hồ sơ chính, không xin khoá.
  Cổng 47822 được **vá vào bản chép extension** (`OrdersBridgeLauncher.VaCongMacDinh` thay đúng 1 chỗ `const DEFAULT_PORT = 47821;` trong
  `content.js` + `core.js` — GIỮ NGUYÊN chữ dòng đó ở extension; không khớp đúng 1 chỗ thì ném và không mở, kẻo cướp cầu nối check đơn).
  Tên thư mục tạm + dấu giết của làn Xem (`od-ho-so-xem…`) TUYỆT ĐỐI không chứa `shopee-orders`. Một cửa sổ xem cho cả máy.
  **Xoá SP đang bán** (từ 09/12/2026): check đơn KHÔNG còn tự xoá khi ghé shop (đã bỏ `XoaSpTheoYeuCau*`, lệnh extension `deleteLiveItems`, kênh `productDelete`, bước báo ghé shop). Việc xoá chỉ
  làm ở cửa sổ xem: extension Product Man hiện nút "Xoá các SP đã chọn" khi shop đang mở có yêu cầu xoá `pending` trên Hub, rồi "Xác nhận". Làn Xem ghi thêm `deleteCheck: true` vào `app-config.json`
  của bản chép Product Man (`ProductManExtension.DungNoiDungCauHinh`) để extension được TỰ hỏi Hub khi vào shop dù đang im lặng; làn Chính không bao giờ có cờ đó. "Mở shop để xoá" vẫn dùng intent `xoa-sp`
  + lệnh `openProductList` (`flow-product-list.js`) chỉ để điều hướng.

  **Quản lý SP** (từ 10/12/2026, ribbon Shopee → Sản phẩm → `AccountsViewModel.QuanLySp.cs`, form `QuanLySpWindow` KHÔNG modal): bấm "Đồng bộ SP" / "Sync video" ⇒ `DongCuaSoHoSoXem()` + chờ lượt xem cũ thoát (`ChoLuotXemThoatAsync`) →
  `MoTrenHoSoXemAsync` → `OrdersBridgeSession.ChayQuanLySpMoiShopAsync` (partial `QuanLySp`): mỗi shop `openShopDetail` → lệnh extension `sellerApp {token=shopId, viec:"sync"|"video", khoa}` → chờ gói `sellerAppKetQua`
  (chặng `ArmSellerApp` + `AwaitSellerAppAsync`: hạn IM LẶNG làm mới bởi gói `sellerAppTienDo` — đồng bộ 10', video 15' — cộng trần tổng 45' / 24h mỗi shop; `ChoChang.SellerApp*`) → về picker → nghỉ 10–20s. Dừng cả lượt khi captcha /
  `loai` login · no-app (chưa mở app Shopee Upload) · rate-limit hoặc không về được picker; lỗi khác ⇒ ghi shop lỗi, sang shop kế; huỷ ⇒ `sellerAppStop`. Extension Đơn hàng (`flow-seller-app.js`) KHÔNG làm việc SP: nó tiêm
  một hàm ISOLATED vào tab shop, hàm bắn `window.postMessage({__ssApp, id, khoa, cmd})` và chờ `{__ssAppReply}` do content script Product Man (`app-drive.js`) trả. **Khoá `appDriveKey`** (32 hex, `OrdersBridgeSession.SinhKhoaDieuKhien`,
  MỖI lượt mở) được ghi vào `app-config.json` của bản chép Product Man CHỈ ở làn Xem (cùng `deleteCheck`; `ProductManExtension.DungNoiDungCauHinh`, `OrdersBridgeLauncher.ChuanBiExtension`) và gửi kèm lệnh `sellerApp`; thiếu / sai
  khoá thì Product Man im lặng — làn Chính không bao giờ có khoá. Extension Đơn hàng KHÔNG BAO GIỜ gửi `error` cho lệnh này (gói `error` fault chặng đang chờ): mọi kết cục là MỘT gói `sellerAppKetQua`.

Mỗi bước là một "chặng": `Arm…()` tạo TCS mới NGAY TRƯỚC `SendAsync`, rồi `AwaitAsync` chính TCS đó. Mỗi làn một phiên/lần chạy.
