# Tách KM, Combo và Flash Sale ra tab Marketing độc lập

- **Ngày:** 2026-12-15
- **Trạng thái:** Đã hoàn thành

## Bối cảnh & Mục tiêu

Trước đây Chương Trình Của Shop (KM), Combo Khuyến Mãi và Flash Sale Của Shop chạy chung trên làn Chính (cổng `47821`) với Check đơn — dùng chung cửa sổ/hồ sơ Brave, phải mượn hồ sơ, nhường khung đêm (`00:00–05:00` / `20:30–23:55`), trì hoãn retry và xin/trả khung xuyên máy. Khi số shop Check đơn lớn, việc dùng chung làm cả Check đơn lẫn Marketing chậm và dễ chồng chéo.

Mục tiêu:
1. Tách hoàn toàn KM, Combo và Flash Sale sang tab **Marketing** riêng (`app/Marketing/Shopee.Marketing`) dùng làn cầu nối thứ 3 (`LanCauNoi.Marketing`, cổng `47823`, hồ sơ `profiles/marketing/<id>-<kind>`).
2. **Độc lập 100% với Check đơn**: Check đơn không còn nhường khung, không còn 3 cột/nút/hộp thoại KM, không mượn hồ sơ hay xin/trả khung KM.
3. **Chống race trên Shopee per-tài-khoản** với làn Xem (Product Man, cổng `47822`): cùng một `accountId` không bao giờ mở đồng thời cả Product Man và Marketing (tối đa 2 phiên Shopee/tài khoản: Check đơn + Product Man HOẶC Marketing); khác tài khoản vẫn chạy song song.
4. **Lịch tự động chạy cả ngày**: KM & Combo chạy cả ngày `[0, 24)` tạo cho ngày `D+1 → D+1+180`; Flash Sale chạy `[0, 23)` tới hạn chót `22:15`; thứ tự ưu tiên **Flash Sale → KM → Combo**; nghỉ thử lại 30 phút; trần lượt/ngày (Flash 10, KM/Combo 5); lưu tiến độ bền `km-tien-do.json`.

## Kiến trúc & Thay đổi chính

### 1. `XuLyDonShopee.Core`
- `LanCauNoi.Marketing`: cổng `47823`, thư mục tạm `od-ho-so-mkt-ext`, tiền tố `mkt-`, sync `od-ho-so-mkt-sync`, dấu giết `od-ho-so-mkt` (tuyệt đối không chứa `shopee-orders`).
- `BrowserProfilePaths.ForAccountMarketing` → `profiles/marketing/<id>-<kind>`.
- `KmLichTuDong`: đổi sang lịch cả ngày (`GioBatDauKm/Combo = 0`, `GioKetThucKm/Combo = 24`, `GioBatDauFlash = 0`, `GioKetThucFlash = 23`), ngày bắt đầu KM/Combo là `D+1`, `HanChotLuotTuDong` = `22:15` cho Flash Sale và `null` cho KM/Combo, nghỉ thử lại 30 phút, trần ngày Flash 10 / KM & Combo 5; bỏ các hàm nhường khung/trì hoãn check đơn.

### 2. Project mới `app/Marketing/Shopee.Marketing`
- Độc lập với `XuLyDonShopee.App`, chỉ phụ thuộc `XuLyDonShopee.Core` + giao tiếp qua `IMarketingServices`.
- `MarketingHost` (`MarketingHost.cs`, `MarketingHost.Chay.cs`, `MarketingHost.Lich.cs`): chạy 1 cửa sổ Brave Marketing/máy trên `LanCauNoi.Marketing`, tự động lập lịch theo chu kỳ, nhường tài khoản đang mở ở Product Man và quay lại sau.
- `KmTienDoStore` (`km-tien-do.json`): lưu tiến độ từng shop theo tài khoản/loại/ngày đích để nối tiếp khi ngắt quãng.
- `KmDialog` / `KmDialogViewModel`, `MarketingView` / `MarketingViewModel`, `MarketingFileLog` (`logs/marketing-yyyy-MM-dd.log`).

### 3. Chống race 2 chiều với `Shopee.ProductMan.XemLane`
- `IXemLaneServices.TaiKhoanDangChayMarketing(long accountId)`: XemLane từ chối mở tay / Tự động khi Marketing đang chạy tài khoản đó; với Tự xoá SP đang bán (`XemLaneHost.XoaLive.cs`) thì xếp lại hàng chờ không tính lỗi.
- `XemLaneHost.KhiMarketingXongTaiKhoan(long accountId)`: được `ShellViewModel` gọi khi `MarketingHost.TaiKhoanXong` phát, tự kích hoạt lại hàng chờ Tự xoá SP.
- Chiều ngược lại: `IMarketingServices.TaiKhoanDangMoXem(long accountId)` giúp Marketing bỏ qua / từ chối tài khoản đang mở ở Product Man.

### 4. Gỡ sạch KM/Combo/Flash khỏi `XuLyDonShopee.App`
- Xoá `KmDialog.xaml`/`.cs`, `KmDialogViewModel.cs`, gỡ toàn bộ trạng thái/cột/lệnh KM, Combo, Flash và nhường khung khỏi `AccountsView`, `AccountsViewModel*`, `AccountSession`, `ShopPrepareRow`, `DialogService`.
- Giữ `AppServices.MarketingGuard` để chặn đổi kiểu đăng nhập / quên shop / đổi tên đăng nhập khi Marketing đang giữ tài khoản, và xoá cả 3 hồ sơ (`profiles/`, `profiles/xem/`, `profiles/marketing/`) khi đổi kiểu đăng nhập.
- Khoá ranh giới bằng test quét nguồn `KhongConMaKmTrongOrdersAppTests`.

### 5. Shell `Shopee.App` & `Shopee.Hub.Web`
- Thêm tab **Marketing** giữa `Product Man` và `Scrape Data` (`Ctrl+5` cho Cài đặt), nối `MarketingHost`, `MarketingServices`, `DongMarketingKhiThoat()`, dọn thư mục tạm `LanCauNoi.Marketing` lúc khởi động, chặn tự cập nhật (`UpdateGate.RemoteBlocker`) khi Marketing đang chạy.
- Giữ nguyên đồng bộ cấu hình `km_config` qua Hub (`/orders/km/profiles`) và các endpoint cũ (`/orders/km/xin-khung`, `/orders/km/tra-khung`) cho client bản cũ; gỡ nút chạy KM/Combo/Flash trên `DispatchOrdersTab.razor` và client từ chối lệnh `RunKm`/`RunCombo`/`RunFlash` từ xa.

## Kiểm chứng

- Thêm mới `tests/Shopee.Marketing.Tests` (18 tests) và `tests/Shopee.ProductMan.XemLane.Tests/XemLaneMarketingGuardTests.cs`.
- Cập nhật `XuLyDonShopee.Tests` (thêm `KhongConMaKmTrongOrdersAppTests`, gỡ các test cũ gắn KM với check đơn) và `Shopee.Suite.Tests`.
- Build toàn solution `ShopeeTools.sln` và chạy tuần tự toàn bộ 7 bộ test .NET + bộ test extension `extensions/shopee-orders/tests/*.test.mjs`.
