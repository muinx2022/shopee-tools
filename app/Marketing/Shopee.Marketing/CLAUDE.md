# Shopee.Marketing

Tab **Marketing** (KM của Shop · Combo Khuyến Mãi · Flash Sale Của Shop) chạy trên **làn cầu nối thứ 3** (`LanCauNoi.Marketing`, cổng `47823`, hồ sơ Brave `profiles/marketing/<id>-<kind>`), tách hẳn khỏi Check đơn (15/12/2026).

## Kiến trúc
- `MarketingHost`: một thể hiện cho cả tiến trình, quản lý Brave làn Marketing, chạy tay (`MoFormKmAsync`, `ChayKmAsync`, `ChayComboAsync`, `ChayFlashSaleAsync`, `DoDomKmAsync`, `DoDomFlashAsync`) và lịch tự động 60 giây (`MarketingHost.Lich.cs`).
- **Lịch chạy cả ngày**:
  - Thứ tự ưu tiên: **Flash Sale → KM của Shop → Combo Khuyến Mãi**.
  - **KM & Combo**: chạy cả ngày `[0, 24)`, không có hạn chót `04:00`, ngày bắt đầu mặc định `D+1` → `D+1 + 180` (không bao giờ trôi mốc quá khứ dù chạy nhiều giờ).
  - **Flash Sale**: chạy cả ngày `[0, 23)` tới hạn `22:15` (hạn thật Shopee đóng đăng ký `D+1`).
  - Giãn cách thử lại `30 phút`, trần lượt/ngày (Flash 10, KM/Combo 5), lưu bền tiến độ shop đã xong trong `km-tien-do.json` (`KmTienDoStore`).
- **Chốt chống race theo tài khoản với Product Man (`XemLaneHost`)**:
  - `IMarketingServices.TaiKhoanDangBanBenProductMan(accountId)`: bảo đảm tối đa 2 phiên Shopee/tài khoản (Check đơn + Product Man HOẶC Marketing); tài khoản khác chạy song song bình thường.
  - `MarketingHost` cài `ICuaSoXemGuard` và phát `TaiKhoanXong(accountId)` khi xong để Check đơn bảo vệ hồ sơ và Product Man đánh thức hàng Tự xoá SP.
- **Nhật ký**: ghi bền theo ngày `<Workspace>\logs\marketing-yyyy-MM-dd.log` (`MarketingFileLog`) và hiển thị trực tiếp ở cột phải của `MarketingView`. Không ghi vào `ActivityLog` của Check đơn.
- **Giao diện**: `MarketingView` (danh sách tài khoản + cấu hình tóm tắt + bảng 4 cột `Tên shop | KM | Combo | Flash Sale` + ô log) + `KmDialog` (3 tab + nút `Chạy chương trình` / `Chạy Combo` / `Chạy Flash Sale` + 2 nút dev khi `SHOPEE_DEV_TOOLS=1`).
- **Ranh giới**: project chỉ ref `XuLyDonShopee.Core` và `CommunityToolkit.Mvvm` — KHÔNG ref `XuLyDonShopee.App` hay `Shopee.ProductMan`.
