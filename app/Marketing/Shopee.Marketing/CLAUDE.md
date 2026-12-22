# Shopee.Marketing

Tab **Marketing** (KM của Shop · Combo Khuyến Mãi · Flash Sale Của Shop) chạy trên **làn cầu nối thứ 3** (`LanCauNoi.Marketing`, cổng `47823`, hồ sơ Brave `<Workspace>\marketing\profiles\marketing\<id>-<kind>`), **độc lập 100% với Check đơn** (kho SQLite riêng `<Workspace>\marketing\marketing-accounts.db`, tiến độ riêng `<Workspace>\marketing\km-tien-do.json`).

## Kiến trúc
- `MarketingAccountStore`: quản lý CRUD `KieuDangNhap.Subaccount` riêng của Marketing, bảng `marketing_selection (account_id, chon_km, chon_combo, chon_flash, lich_tu_dong)`, migrate 1 lần (`migrated_from_check_don_v1`) từ Check Đơn nếu kho mới tinh, và nhập 1 chiều `ImportFromCheckDon()` (không ghi đè tài khoản đã có).
- `MarketingHost`: một thể hiện cho cả tiến trình, quản lý Brave làn Marketing, chạy tay (`ChayDaChonAsync`, `ChayNhieuTaiKhoanAsync`, `MoFormKmAsync`, `ChayKmAsync`, `ChayComboAsync`, `ChayFlashSaleAsync`, `DoDomKmAsync`, `DoDomFlashAsync`) và lịch tự động 60 giây (`MarketingHost.Lich.cs`).
- **Lịch chạy cả ngày**:
  - Thứ tự ưu tiên: **Flash Sale → KM của Shop → Combo Khuyến Mãi** (áp dụng cho cả lịch tự động lẫn chuỗi `ChayDaChonAsync` / `ChayNhieuTaiKhoanAsync`).
  - **KM & Combo**: chạy cả ngày `[0, 24)`, không có hạn chót `04:00`, ngày bắt đầu mặc định `D+1` → `D+1 + 180` (không bao giờ trôi mốc quá khứ dù chạy nhiều giờ).
  - **Flash Sale**: chạy cả ngày `[0, 23)` tới hạn `22:15` (hạn thật Shopee đóng đăng ký `D+1`).
  - Giãn cách thử lại `30 phút`, trần lượt/ngày (Flash 10, KM/Combo 5), lưu bền tiến độ shop đã xong trong `km-tien-do.json` (`KmTienDoStore`).
- **Chốt chống race theo tài khoản với Product Man (`XemLaneHost`)**:
  - `IMarketingServices.TaiKhoanDangBanBenProductMan(accountId)`: so khớp theo `Email` giữa kho Marketing riêng và kho Product Man riêng, bảo đảm tối đa 2 phiên Shopee/tài khoản (Check đơn + Product Man HOẶC Marketing); tài khoản khác chạy song song bình thường.
  - `MarketingHost` cài `ICuaSoXemGuard` (gắn vào `MarketingAccounts.Guard`) và phát `TaiKhoanXong(accountId)` khi xong để Product Man đánh thức hàng Tự xoá SP.
- **Nhật ký**: ghi bền theo ngày `<Workspace>\logs\marketing-yyyy-MM-dd.log` (`MarketingFileLog`) và hiển thị trực tiếp ở cột phải của `MarketingView`. Không ghi vào `ActivityLog` của Check đơn.
- **Giao diện**: `MarketingView` (CRUD Subaccount + checkbox chọn nhiều Subaccount kèm `Chọn tất cả` + nút `Nhập Check Đơn`, 3 checkbox `KM của Shop` / `Combo Khuyến Mãi` / `Flash Sale` + `Chạy đã chọn` + lịch tự động `Mỗi N ngày / lần` + bảng 4 cột `Tên shop | KM | Combo | Flash Sale` + ô log; trên Ribbon `Tài khoản` có `Chọn tất cả` / `Chạy` chạy lần lượt qua `ChayNhieuTaiKhoanAsync`) + `MarketingAccountDialog` (Thêm/Sửa Subaccount có Hiện/Ẩn mật khẩu) + `KmDialog` (3 tab + nút `Chạy chương trình` / `Chạy Combo` / `Chạy Flash Sale` + 2 nút dev khi `SHOPEE_DEV_TOOLS=1`).
- **Ranh giới**: project chỉ ref `XuLyDonShopee.Core` và `CommunityToolkit.Mvvm` — KHÔNG ref `XuLyDonShopee.App` hay `Shopee.ProductMan`.
- `Shopee.App` cắm `StandaloneMarketingServices` vào `ShellViewModel` vô điều kiện (giữ nguyên `MarketingServices.cs` cũ cho tương thích test vòng 3/4).
