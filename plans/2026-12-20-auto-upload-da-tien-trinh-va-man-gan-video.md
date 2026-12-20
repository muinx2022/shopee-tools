# Sửa Auto Upload nhiều tiến trình & Tách màn «Gắn video» riêng (bỏ cửa sổ Tiến độ)

- **Ngày:** 2026-12-20
- **Trạng thái:** hoàn thành
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

Người dùng yêu cầu 3 hạng mục:
1. **Xem lại & sửa Auto Upload (`Upload nhiều shop`) khi chạy nhiều process:**
   - Thêm ô `Số tiến trình (1–8)` trực tiếp trên tab `Upload nhiều shop` (vì sẽ bỏ ô này khỏi Ribbon).
   - Sửa lỗi hiển thị icon quay (`DangUpload`) khi nhiều shop cùng upload song song (trước đây `BatDauUploadShop` xoá `DangUpload` của mọi shop khác).
   - Giữ phiên trình duyệt Brave của từng worker mở xuyên suốt các shop trong lượt (mở list shop/picker một lần cho mỗi worker, chạy xong đóng tab shop quay về picker cho shop kế tiếp — không tắt/mở lại Brave hay đọc lại picker ở mỗi shop).
2. **Thêm màn hình/tab riêng «Gắn video» trong Product Man (thay cho nút trên Ribbon + cửa sổ popup Tiến độ):**
   - Tab `Gắn video` đặt cạnh `Upload nhiều shop` trong `ProductManView.xaml`.
   - Cấu hình: chọn tài khoản Product Man, `Số tiến trình (1–8)`, `SP / tiến trình (trống = chia đều)`, nút `Reset vòng`, nút `▶ Bắt đầu gắn video` / `■ Dừng`.
   - Cột trái: danh sách shop tick chọn (tự bỏ tick các shop đã qua vòng `Video` hiện tại, hoặc chạy toàn bộ theo vòng nếu tài khoản chưa lưu sẵn shop trong PM), tìm kiếm, `Chọn hết` / `Chọn chưa chạy` / `Bỏ chọn hết`.
   - Cột phải: khối trên hiển thị trực tiếp trạng thái từng tiến trình (`Tiến trình 1..N`), khối dưới hiển thị bảng tiến độ từng shop.
3. **Dọn Ribbon & bỏ cửa sổ popup Tiến độ (`TienDoTuDongWindow`):**
   - Xoá `TienDoTuDongWindow.xaml`, `TienDoTuDongWindow.xaml.cs`, `TienDoTuDongViewModel.cs` và `RibbonSoTienTrinhItem`.
   - Trên nhóm `Tự động` của Ribbon: bỏ nút `Gắn video`, bỏ nút `Tiến độ`, bỏ 2 ô `Số tiến trình` & `SP / tiến trình` (`Đồng bộ` và `Xoá bản nháp` trên Ribbon chạy 1 tiến trình). Giữ lại `Tài khoản`, `Mở list shop`, `Đồng bộ`, `Xoá bản nháp`, `Dừng`, `Đóng list shop`, `Reset vòng`, `Trạng thái`.

## 2. Phạm vi file đã sửa / thêm / xoá

- **Core (`XuLyDonShopee.Core`):**
  - `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.QuanLySp.cs`
  - `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.TienTrinh.cs`
- **ProductMan (`Shopee.ProductMan`):**
  - `app/ProductMan/Shopee.ProductMan/Services/AutoUploadContracts.cs`
  - `app/ProductMan/Shopee.ProductMan/Services/MoShopContracts.cs`
  - `app/ProductMan/Shopee.ProductMan/AutoUploadDialogViewModel.cs`
  - `app/ProductMan/Shopee.ProductMan/MainViewModel.UploadNhieuShop.cs`
  - `app/ProductMan/Shopee.ProductMan/MainViewModel.GanVideo.cs` (mới)
  - `app/ProductMan/Shopee.ProductMan/MainViewModel.VideoServer.cs`
  - `app/ProductMan/Shopee.ProductMan/MainViewModel.PmAccounts.cs`
  - `app/ProductMan/Shopee.ProductMan/MainViewModel.Shopee.cs`
  - `app/ProductMan/Shopee.ProductMan/MainViewModel.cs`
  - `app/ProductMan/Shopee.ProductMan/ProductManModule.cs`
  - `app/ProductMan/Shopee.ProductMan/ProductManView.xaml`
- **XemLane (`Shopee.ProductMan.XemLane`):**
  - `app/ProductMan/Shopee.ProductMan.XemLane/InProcessMoCuaSoXem.cs`
  - `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.HopDong.cs`
  - `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TuDong.cs`
  - `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`
  - `app/ProductMan/Shopee.ProductMan.XemLane/CLAUDE.md`
- **Suite (`Shopee.App`):**
  - `app/Shopee.App/MainWindow.xaml`
  - `app/Shopee.App/ViewModels/RibbonModels.cs`
  - `app/Shopee.App/ViewModels/AutoProductManRibbon.cs`
  - `app/Shopee.App/ViewModels/ShellViewModel.cs`
  - Đã xoá: `app/Shopee.App/TienDoTuDongWindow.xaml`, `app/Shopee.App/TienDoTuDongWindow.xaml.cs`, `app/Shopee.App/ViewModels/TienDoTuDongViewModel.cs`
- **Tests:**
  - `tests/Shopee.ProductMan.Tests/MainViewModelGanVideoTests.cs` (mới)
  - `tests/Shopee.ProductMan.Tests/MainWindowScreensTests.cs`
  - `tests/Shopee.ProductMan.Tests/AutoUploadDialogViewModelTests.cs`
  - `tests/Shopee.ProductMan.Tests/MainViewModelUploadNhieuShopTests.cs`
  - `tests/Shopee.ProductMan.XemLane.Tests/TienTrinhHostTests.cs`
  - `tests/XuLyDonShopee.Tests/GanVideoTrenPhienRigTests.cs`
  - `tests/Shopee.Suite.Tests/RibbonTuDongTests.cs`

## 3. Tiêu chí nghiệm thu

- [ ] **Auto Upload đa tiến trình (`N > 1`):** Tab `Upload nhiều shop` có ô `Số tiến trình (1–8)`, truyền đúng `soTienTrinh` xuống host; nhiều shop đang chạy cùng lúc đều hiện icon quay `DangUpload`; đường Brave thật mở picker 1 lần cho mỗi worker và tái sử dụng phiên mở cho các shop kế tiếp (cùng khoá `appDriveKey`, nonce token mỗi lệnh `sellerApp`, đóng tab shop về picker, không kill/launch lại Brave ở mỗi shop).
- [ ] **Màn `Gắn video` riêng:** Có tab `Gắn video` trên thanh chọn màn của Product Man, nhớ màn qua `UploadUiState`; chọn tài khoản, `Số tiến trình (1–8)`, `SP / tiến trình`, `Reset vòng`; danh sách shop tick chọn đồng bộ đúng với `tu-dong-vong.json` (không xoá mất vòng khi chỉ tick chạy một tập con shop); khối tiến trình (`Tiến trình 1..N`) và bảng tiến độ từng shop cập nhật trực tiếp theo thời gian thực; chặn chạy khi tài khoản Vào thẳng hoặc máy chủ video lỗi; hoãn cập nhật từ xa khi đang chạy; nút `Dừng` cắt lượt và đóng toàn bộ cửa sổ xem/worker.
- [ ] **Dọn Ribbon & bỏ cửa sổ Tiến độ:** Đã xoá sạch `TienDoTuDongWindow*` và `RibbonSoTienTrinhItem`; nhóm `Tự động` trên Ribbon không còn nút `Gắn video`, `Tiến độ`, hay 2 ô số tiến trình; `Đồng bộ` và `Xoá bản nháp` trên Ribbon vẫn hoạt động đúng (1 tiến trình).
- [ ] **Build & Test:** `dotnet build ShopeeTools.sln` 0 warning / 0 error; toàn bộ các bộ test liên quan xanh, 0 lỗi XAML resource hay WPF binding.

---

## 4. Báo cáo Nghiệm thu & Phản biện (2026-12-20)

- **Trạng thái cuối:** **hoàn thành — ĐẠT cả Nghiệm thu độc lập & Phản biện đối kháng** (chưa commit, không đụng `publish\ShopeeSuite` và phiên `ShopeeSuite.exe` đang chạy).

### Vòng 1 — Phát hiện từ `nghiem-thu` & `phan-bien` và Lượt sửa 1
1. **[Blocker — Phản biện #1] Race ghi đè state lượt khi lời gọi thứ 2 bị từ chối:** `RunAutoAsync` / `RunAutoVideoAsync` / `RunAutoUploadAsync` ghi thẳng vào `_soTienTrinhLuot`, `_soSpMoiTienTrinhLuot`, `_chiChayKhoaShopVideoLuot` trước cửa kiểm `DangChayTuDong` (và `finally` xoá `_chiChayKhoaShopVideoLuot = null`). **Đã sửa:** Truyền qua tham số cục bộ xuống `ChayTuDongAsync` / `ChayTuDongUploadAsync`, chỉ gán sau khi qua cửa giữ chỗ và xoá theo `ReferenceEquals` trong `finally` (`TienTrinhHostTests.LuotThuHaiBiTuChoi_KhongGhiDeSoTienTrinhVaKhongXoaChiChayKhoaShopVideo`).
2. **[Blocker — Nghiệm thu B1 & Phản biện #9] Đóng app (`ConfirmClose`) / Cập nhật tay (`ConfirmUpdate`) không cảnh báo khi đang chạy Auto Upload / Gắn video:** **Đã sửa:** Bổ sung `ConfirmCloseCore(owner, laCapNhat)` kiểm tra `UploadNhieuShopDangChay || GanVideoDangChay || HostDangChayTuDong` (hỏi xác nhận 1 lần, mặc định `No`, kèm seam `AskStopAuto`) và huỷ cả 2 CTS trong `MainViewModel.ShutdownAsync()` (`ProductManModuleTests.ConfirmClose_VaConfirmUpdate_DangChayGanVideoHoacUploadNhieuShop_HoiXacNhanMotLan`).
3. **[Blocker — Nghiệm thu B2] Đơ dòng bảng tiến độ khi tick chạy lại shop đã qua vòng / 429-403 ở chế độ `N > 1` hoặc `K != null`:** **Đã sửa:** Trong `NapLuoiSauDocShop`, khi `viec == ViecQuanLySp.Video && _chiChayKhoaShopVideoLuot is not null` thì truyền `daToi = null, biTuChoi = null` để các shop được tick khởi tạo `ChuaToi` và cập nhật trực tiếp `DangLam` → `Xong`/`Loi`/`TuChoi` (`TienTrinhHostTests.RunAutoVideoAsync_N2_TickChayLaiShopDaQuaVong_BangTienDoCapNhatDangLamVaXong`).
4. **[High — Phản biện #2 & #11] Mất chốt bảo vệ tài khoản (`EmailTaiKhoanDangDung`, `ThuocTaiKhoan`, `CoCuaSoListShop`) khi đóng cửa sổ xem chuyển sang worker `N > 1`, và sót thư mục `profiles\xem-viec` khi xoá tài khoản:** **Đã sửa:** Theo dõi `_workerAccountId` + `ConWorkerSong()` + `BaoCoDoiCuaSo()`, đóng cả worker giữ mở sau Captcha khi bấm `Đóng list shop`, và dọn `profiles\xem-viec\*\*` trong `PmAccountStore.CleanXemProfiles` (`TienTrinhHostTests.AutoUpload_N2_SuotLucWorkerChay_GiuEmailVaGuard_CaptchaBaoRoLyDoVaGiuNutDong`).
5. **[High — Phản biện #3] Fallback `soChep == 0` kiểm tra `!Directory.Exists(hoSoW1)` có nguy cơ phóng worker bằng cookie cũ đã hết hạn:** **Đã sửa:** Khi `soChep == 0` luôn giảm về 1 tiến trình trên hồ sơ xem tươi qua `MoLaiCuaSoTienTrinh1Async` (`TienTrinhHostTests.AutoUpload_N2_KhongChepDuocHoSo_DuDaCoHoSoWorkerCu_VanGiamVe1TienTrinhTrenHoSoXem`).
6. **[High — Phản biện #4 & Nghiệm thu M3] Khớp `DangShop` / `XongShop` trên `AutoUploadDialogViewModel` khi tên PM khác `picker.ShopName` và đoán nhầm `Count(DangUpload) == 1`:** **Đã sửa:** Truyền `accountFormId` (`TimAccountFormIdUpload`) trong `AutoUploadTienDoTin`, ưu tiên khớp `AccountFormId` → `ShopeeShopId` → tên/login, bỏ đoán mù khi chọn nhiều shop, và bù `XongShop(false, ...)` nếu ném ngoại lệ (`AutoUploadDialogViewModelTests.CotTienDo_TenPmKhacPicker_KhopTheoAccountFormIdVaShopeeShopId_KhongDanhDauNhamShopDangQuay`).
7. **[High — Phản biện #5] `Lam` của `ChayNhieuTienTrinhAsync` (`chiaShop == true`) trả `kc` trực tiếp làm mất lý do dừng `captcha`/`login`/`no-ext`:** **Đã sửa:** Trả `BocKetQuaLam(slot, kc, v)` và ghi dòng kết quả cho shop gây dừng ở bước đếm/429.
8. **[Medium — Nghiệm thu M1, M2 & Phản biện #6, #7, #8, #10]:** Gắn `[NotifyCanExecuteChangedFor]` cho `ResetVongGanVideoCommand`; tự tick lại toàn bộ shop khi hoàn tất vòng; khoá `_*NguoiChon = true` khi bắt đầu chạy để hết lượt không tự nhảy tài khoản; thêm `CanExecute` cho `DungUploadNhieuShopCommand` và khoá cấu hình khi đang chạy.

### Vòng 2 — Phát hiện thêm từ `phan-bien` và Lượt sửa 2
1. **[High] `AccountShopsUpdated` bắn trong mọi lượt chạy thật làm `LamMoiDanhSachGanVideo` xoá mất dấu `✓` (`DaXongLuotNay`) và `TomTatTienDo` ngay cuối lượt:** **Đã sửa:** `ApDungTaiKhoanGanVideo(giuTickCu: true)` bảo toàn `DaXongLuotNay` + `TomTatTienDo` và dùng chung `CapNhatCoVongTrenDanhSachShopGanVideo`; cuối lượt tắt `_ganVideoChoLamMoi` trước `GanVideoDangChay = false`, refresh danh sách shop trước rồi cập nhật cờ vòng cuối cùng (`MainViewModelGanVideoTests.ChayGanVideo_GiuaLuotPhatShopsUpdated_HetLuotVanGiuDauHoanTatVaTomTatVaBoTickShopVuaXong`).
2. **[Medium] `IsEnabled` đặt trên `<ContentControl>` cha làm liệt thanh cuộn `ListBox` danh sách shop trên `Upload nhiều shop`:** **Đã sửa:** Chuyển `IsEnabled` xuống từng cụm ô nhập / nút chọn / `CheckBox` bên trong để `ListBox` và `ScrollViewer` vẫn cuộn mượt khi đang chạy 20–50 shop.
3. **[Medium] Hai shop trùng `ShopName` trong cùng tài khoản:** **Đã sửa:** Chỉ mở rộng `ShopName` khi duy nhất trong DB và chặn khớp theo `ShopName` nếu tên đó xuất hiện `> 1` lần trên picker (`TienTrinhHostTests.RunAutoVideoAsync_HaiShopTrungTenHienThi_ChiChayDungShopDuocTick`).
4. **[Low] Bảo vệ cửa sổ worker giữ mở sau Captcha khỏi `XoaLive` tự động:** **Đã sửa** trong `XemLaneHost.XoaLive.cs`.

### Kết quả kiểm chứng cuối cùng (chạy tuần tự)
- **Nghiệm thu độc lập (`nghiem-thu`):** **ĐẠT** (0 Chặn, 0 Nên sửa, 0 Nhỏ).
- **Phản biện đối kháng (`phan-bien`):** **ĐẠT — CHỐT DUYỆT** (0 Blocker/High, 0 Medium).
- `dotnet build ShopeeTools.sln --no-restore`: **0 Warning(s), 0 Error(s)**.
- `dotnet test tests/Shopee.ProductMan.Tests`: **718/718 Passed, 0 Failed**.
- `dotnet test tests/Shopee.ProductMan.XemLane.Tests`: **311/311 Passed, 0 Failed**.
- `dotnet test tests/Shopee.Suite.Tests`: **169/169 Passed, 0 Failed**.
- `dotnet test tests/XuLyDonShopee.Tests --filter "FullyQualifiedName~GanVideoTrenPhienRigTests|FullyQualifiedName~QuanLySpRigTests|FullyQualifiedName~VongTuDong"`: **148/148 Passed, 0 Failed**.
