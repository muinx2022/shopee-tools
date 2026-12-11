# Shopee.ProductMan.XemLane

Làn **Xem** (cửa sổ list shop, cổng cầu nối 47822) thuộc **Product Man**, không còn thuộc check đơn (chốt 2026-12-10, `plans/2026-12-10-cua-so-list-shop-ve-product-man.md`).

## Gồm gì

- `XemLaneHost` (một thể hiện cho cả app, dựng ở `ShellViewModel`): "Mở list shop", "Mở shop" / "Mở shop để xoá", Tự động Đồng bộ / Gắn video / Xoá bản nháp / Xoá SP đang bán (không còn cửa sổ tiến độ: log vào ô log Product Man). Cài `IMoCuaSoXem` + `IAutoProductMan`
  (hợp đồng ở `Shopee.ProductMan/Services/MoShopContracts.cs`, qua `InProcessMoCuaSoXem`), `IMoShopXuLy` (giao thức "Mở shop") và `ICuaSoXemGuard` (Core).
- `IXemLaneServices`: mọi thứ host cần từ check đơn (DB/thư mục, tài khoản, và ba callback `OnShopListRead` / `OnProductCount` / `OnShopVerified`, `LayCauHinhHub`). Cài ở `Shopee.App/Infrastructure/XemLaneServices.cs` trên `AppServices` của Orders.
  Project này ref `XuLyDonShopee.Core` + `Shopee.ProductMan`, KHÔNG ref `XuLyDonShopee.App`.
- `LuotTuDong`: trạng thái không giao diện của lượt tự động (hết cửa sổ tiến độ 11/12/2026). Log đi qua `XemLaneHost.NhatKyTuDong` (`XemLaneHost.NhatKyTuDong.cs`) vào ô log Product Man.
- Nhật ký làn Xem đi vào Trace + `NhatKyMoi` + file bền theo ngày `<Workspace>\logs\xem-lane-yyyy-MM-dd.log` (`XemLaneFileLog`, qua `IXemLaneServices.ThuMucNhatKy`), KHÔNG vào ActivityLog của check đơn. Log Product Man (`NhatKyTuDong`) chỉ nhận SỰ KIỆN đã chọn (mở lượt, bắt đầu / kết quả từng shop, nghỉ / chờ 429 / thử lại, lỗi / từ chối, tổng kết, trạng thái tự xoá), mỗi sự kiện một dòng, một tiền tố `[Tự động]`; nhịp tiến độ chỉ ở dòng trạng thái ribbon. `TrangThaiDoi` hiện ở ô "Trạng thái" của nhóm Tự động (ribbon).

## Luật GIỮ NGUYÊN (đừng đổi — mất là mất cookie / kẹt)

- Hồ sơ Brave: `BrowserProfilePaths.ForAccountXem(dirname(Database.Path), id, BrowserLocator.LoaiHoSo)`; làn `LanCauNoi.Xem`; dấu giết `od-ho-so-xem…`; thư mục tạm KHÔNG chứa `shopee-orders`.
- Cổng 47822 + khoá `appDriveKey` + cờ `deleteCheck` chỉ ở làn Xem (xem `app/Orders/CLAUDE.md`, mục Cầu nối).
- `XemLaneHost.XoaLive.cs` (11/12/2026): tự xoá SP đang bán theo yêu cầu — `RequestAutoDeleteLive` (hàng `_hangXoaLive`; trạng thái bền THEO yêu cầu `tu-xoa-sp-trang-thai.json` qua `IXemLaneServices.ThuMucTrangThai`: lỗi lùi nhịp 30'→6h, dừng sau 5 lần, dấu Dừng của người dùng; nhịp nền KHÔNG đóng cửa sổ list shop của người dùng — xếp hàng, chạy khi `CuaSoDoi`; Dừng giữa lượt xoá chờ extension báo kết thúc ≤80s), `ThanXoaSpDangBan` (chỗ nối test), `_xemChoXoaNhap` cũng bật cho `XoaSpDangBan`; xem mục "Tự xoá SP theo yêu cầu" ở `app/Orders/CLAUDE.md`.
- Cổng `_xemTungChay` (chỉ dọn thư mục tạm khi đã từng mở), `_xemThoatTcs` (đợi lượt xem cũ thoát hẳn), `_xemChoXoaNhap` (đóng cửa sổ sau lượt Xoá bản nháp), xác minh shop trước khi xoá.

## Ranh giới với check đơn

- Check đơn Dừng / Dừng đã chọn / Dừng tất cả / lệnh Hub stop-all / Dispose KHÔNG đóng cửa sổ Xem. Nút "Đóng cửa sổ" của check đơn chỉ đóng cửa sổ lát cắt chính.
- Host đóng Brave Xem khi thoát app (`ShellViewModel.DongCuaSoXemKhiThoat`, gọi ở `App.RunShutdownHooks` và `UpdateService.PrepareShutdownAsync`).
- `ICuaSoXemGuard` (Core): check đơn HỎI `ThuocTaiKhoan(id)` để từ chối đổi kiểu đăng nhập / quên shop / đổi tên đăng nhập khi cửa sổ Xem đang giữ hồ sơ. Đổi kiểu đăng nhập vẫn xoá CẢ HAI hồ sơ.
- Mỗi shop đọc `shop_info` chắc chắn thì host ghi `account_shops.sp_shop_id` (`OnShopVerified` → `ResultsRepository.GhiSpShopId`, không bao giờ ghi rỗng).
- Pipe `MoShopPipeServer` cho exe Product Man cũ đã bỏ khỏi Shopee.App (exe đó không còn trong repo); code pipe + test ở Core giữ nguyên.

Test: `tests/Shopee.ProductMan.XemLane.Tests` (host trên SQLite tạm, phiên cầu nối + cửa sổ giả, KHÔNG Brave). Cầu nối `XemLaneServices` + dây nối shell: `tests/Shopee.Suite.Tests/XemLaneServicesTests`.
