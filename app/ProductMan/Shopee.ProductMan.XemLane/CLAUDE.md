# Shopee.ProductMan.XemLane

Làn **Xem** (cửa sổ list shop, cổng cầu nối 47822) thuộc **Product Man**, không còn thuộc check đơn (chốt 2026-12-10, `plans/2026-12-10-cua-so-list-shop-ve-product-man.md`).

## Gồm gì

- `XemLaneHost` (một thể hiện cho cả app, dựng ở `ShellViewModel`): "Mở list shop", "Mở shop" / "Mở shop để xoá", Tự động Đồng bộ / Gắn video / Xoá bản nháp / Upload nhiều shop / Xoá SP đang bán (log vào ô log Product Man vẫn là nhật ký; tiến trình & bảng tiến độ Gắn video hiển thị trực tiếp trên màn «Gắn video» của Product Man, cửa sổ popup Tiến độ cũ đã bỏ). Cài `IMoCuaSoXem` + `IAutoProductMan`
  (hợp đồng ở `Shopee.ProductMan/Services/MoShopContracts.cs`, qua `InProcessMoCuaSoXem`), `IMoShopXuLy` (giao thức "Mở shop") và `ICuaSoXemGuard` (Core).
- `IXemLaneServices`: mọi thứ host cần từ check đơn (DB/thư mục, tài khoản, và ba callback `OnShopListRead` / `OnProductCount` / `OnShopVerified`, `LayCauHinhHub`). Cài ở `Shopee.App/Infrastructure/XemLaneServices.cs` trên `AppServices` của Orders.
  Project này ref `XuLyDonShopee.Core` + `Shopee.ProductMan`, KHÔNG ref `XuLyDonShopee.App`.
- `VongTuDong.cs` (11/12/2026, sửa phản biện vòng 1 + 2): VÒNG chạy tiếp của Đồng bộ / Gắn video / Xoá bản nháp (KHÔNG `XoaSpDangBan`). Kho bền `KhoVongTuDong` ghi `tu-dong-vong.json` trong `IXemLaneServices.ThuMucTrangThai` (tạm + đổi tên, có khoá, hỏng ⇒ coi như chưa có vòng; ghi lỗi thì ghi lại ở thao tác kế; null ⇒ chỉ trong bộ nhớ):
  `{"Vong":[{"AccountId":5,"Viec":"DongBo","BatDau":"<UTC>","DaXong":["<KhoaShop>",…],"BiTuChoi":{"<KhoaShop>":"<tên>"},"SoLanDungKhongTien":0}]}` — `DaXong` = "ĐÃ TỚI LƯỢT". Luật (hàm thuần `TinhLaDaToiLuot`): tới lượt khi `Ok`, hoặc lỗi `rate-limit` / `forbidden` (Shopee từ chối: tên vào `BiTuChoi`, chạy lại ở vòng sau); lỗi THƯỜNG không đánh dấu (chạy lại ở lượt sau của vòng); shop `KetQuaQuanLySp.ShopGayDung` (hoặc `OrdersBridgeSession.ShopGayDungLuotNay` khi lượt bị huỷ) bị bỏ dấu;
  chốt chống kẹt: `SoLanDungKhongTien` (số lượt LIỀN dừng sớm — có hay không `ShopGayDung` — mà không đánh dấu thêm shop nào; người dùng Dừng không tăng/đặt lại) ≥ `NguongKetVong` (3) ⇒ kết thúc vòng. Ba hàm dùng CHUNG host ↔ test Core (file được LINK vào `XuLyDonShopee.Tests.csproj`): `GhiKetQuaShop`, `ChonVaGhiVong`, `KetThucLuot` (host chỉ nối + ghi log) — đừng chép lại luật vào chỗ khác. `ChonShopTheoVong` (khoá rỗng / trùng không bị bỏ qua) / `QuyetDinhSauLuot` / `CapNhatSoLanDungKhongTien` có bảng test; host (`XemLaneHost.TuDong.cs`) truyền `chonShop` xuống Core qua chỗ nối test MỚI `ThanQuanLySpTheoVong`
  (`ThanQuanLySp` cũ GIỮ chữ ký, mặc định null; gán khác null ⇒ thân giả chạy thay, bỏ qua chọn shop theo vòng nhưng kết quả từng shop vẫn được ghi). Luật vòng đầy đủ: "Chạy tiếp theo vòng" ở `app/Orders/CLAUDE.md`. Đừng ghi vòng cho `XoaSpDangBan` (có trạng thái bền riêng). Test `MacDinhTruyenChonShopXuongCore` quét nguồn khoá dây nối mặc định xuống Core.
- `LuotTuDong`: trạng thái không giao diện của lượt tự động (`TienDoVongDoi` đẩy bản chụp kèm `CacTienTrinh` sang màn «Gắn video» của Product Man). Log đi qua `XemLaneHost.NhatKyTuDong` (`XemLaneHost.NhatKyTuDong.cs`) vào ô log Product Man.
- Nhật ký làn Xem đi vào Trace + `NhatKyMoi` + file bền theo ngày `<Workspace>\logs\xem-lane-yyyy-MM-dd.log` (`XemLaneFileLog`, qua `IXemLaneServices.ThuMucNhatKy`), KHÔNG vào ActivityLog của check đơn. Log Product Man (`NhatKyTuDong`) chỉ nhận SỰ KIỆN đã chọn (mở lượt, bắt đầu / kết quả từng shop, nghỉ / chờ 429 / thử lại, lỗi / từ chối, tổng kết, trạng thái tự xoá), mỗi sự kiện một dòng, một tiền tố `[Tự động]`; nhịp tiến độ chỉ ở dòng trạng thái ribbon. `TrangThaiDoi` hiện ở ô "Trạng thái" của nhóm Tự động (ribbon).

## Luật GIỮ NGUYÊN (đừng đổi — mất là mất cookie / kẹt)

- Hồ sơ Brave: `BrowserProfilePaths.ForAccountXem(dirname(Database.Path), id, BrowserLocator.LoaiHoSo)`; làn `LanCauNoi.Xem`; dấu giết `od-ho-so-xem…`; thư mục tạm KHÔNG chứa `shopee-orders`.
- Cổng 47822 + khoá `appDriveKey` + cờ `deleteCheck` chỉ ở làn Xem (xem `app/Orders/CLAUDE.md`, mục Cầu nối). Ô **Số tiến trình** (1–8) đặt trên màn **Upload nhiều shop** và màn **Gắn video** (kèm ô **SP / tiến trình**); Đồng bộ / Xoá bản nháp trên Ribbon chạy 1 tiến trình. N = 1 giữ một cửa sổ 47822, hồ sơ `profiles/xem/`. Đường nhiều tiến trình: mỗi worker mở picker một lần và tái sử dụng phiên mở cho các shop / lô SP tiếp theo, hồ sơ `profiles/xem-viec/<slot>/…`, cổng 47831+; Dừng đóng hết worker. Mở list shop và tự xoá SP đang bán vẫn một cửa sổ.
- `XemLaneHost.XoaLive.cs` (11/12/2026): tự xoá SP đang bán theo yêu cầu — `RequestAutoDeleteLive` (hàng `_hangXoaLive`; trạng thái bền THEO yêu cầu `tu-xoa-sp-trang-thai.json` qua `IXemLaneServices.ThuMucTrangThai`: lỗi lùi nhịp 30'→6h, dừng sau 5 lần, dấu Dừng của người dùng; nhịp nền KHÔNG đóng cửa sổ list shop của người dùng — xếp hàng, chạy khi `CuaSoDoi`; Dừng giữa lượt xoá chờ extension báo kết thúc ≤80s), `ThanXoaSpDangBan` (chỗ nối test), `_xemChoXoaNhap` cũng bật cho `XoaSpDangBan`; xem mục "Tự xoá SP theo yêu cầu" ở `app/Orders/CLAUDE.md`.
- Cổng `_xemTungChay` (chỉ dọn thư mục tạm khi đã từng mở), `_xemThoatTcs` (đợi lượt xem cũ thoát hẳn), `_xemChoXoaNhap` (đóng cửa sổ sau lượt Xoá bản nháp), xác minh shop trước khi xoá.

## Ranh giới với check đơn và tab Marketing

- Check đơn Dừng / Dừng đã chọn / Dừng tất cả / lệnh Hub stop-all / Dispose KHÔNG đóng cửa sổ Xem. Nút "Đóng cửa sổ" của check đơn chỉ đóng cửa sổ lát cắt chính.
- Host đóng Brave Xem khi thoát app (`ShellViewModel.DongCuaSoXemKhiThoat`, gọi ở `App.RunShutdownHooks` và `UpdateService.PrepareShutdownAsync`).
- `ICuaSoXemGuard` (Core): check đơn HỎI `ThuocTaiKhoan(id)` để từ chối đổi kiểu đăng nhập / quên shop / đổi tên đăng nhập khi cửa sổ Xem đang giữ hồ sơ. Đổi kiểu đăng nhập xoá CẢ BA hồ sơ (chính, xem, marketing).
- **Chống race per-tài-khoản với tab Marketing** (từ 15/12/2026, `plans/2026-12-15-tach-tab-marketing-km-combo-flash.md`):
  - `IXemLaneServices.TaiKhoanDangChayMarketing(long accountId)`: trước khi mở cửa sổ Xem (Mở list shop / Mở shop / Mở shop để xoá / Tự động Đồng bộ · Gắn video · Xoá nháp), nếu Marketing đang chạy đúng `accountId` đó thì từ chối nhẹ kèm câu hướng dẫn (không đóng cửa sổ Marketing).
  - Với **Tự xoá SP đang bán** (`XemLaneHost.XoaLive.cs`): nếu tài khoản đích đang bận ở Marketing, xếp lại vào hàng chờ `_hangXoaLive` (không tính lỗi, không lùi nhịp). Khi Marketing kết thúc một tài khoản, `ShellViewModel` nối `MarketingHost.TaiKhoanXong` → `XemLaneHost.KhiMarketingXongTaiKhoan(long accountId)` để tự kích hoạt lại hàng chờ Xoá SP.
  - Khác tài khoản vẫn chạy song song bình thường.
- Mỗi shop đọc `shop_info` chắc chắn thì host ghi `account_shops.sp_shop_id` (`OnShopVerified` → `ResultsRepository.GhiSpShopId`, không bao giờ ghi rỗng).
- Pipe `MoShopPipeServer` cho exe Product Man cũ đã bỏ khỏi Shopee.App (exe đó không còn trong repo); code pipe + test ở Core giữ nguyên.

Test: `tests/Shopee.ProductMan.XemLane.Tests` (host trên SQLite tạm, phiên cầu nối + cửa sổ giả, KHÔNG Brave). Cầu nối `XemLaneServices` + dây nối shell: `tests/Shopee.Suite.Tests/XemLaneServicesTests`.
