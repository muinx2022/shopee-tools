# Nút "Reset vòng" cho nhóm Tự động Product Man

- **Ngày:** 2026-12-20
- **Trạng thái:** đang làm
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh

Vòng tự động (`VongTuDong` / `KhoVongTuDong` lưu trong `tu-dong-vong.json`) nhớ các shop đã chạy xong (`DaXong`) để lần chạy sau chạy tiếp vòng dở. Khi người dùng muốn chạy lại từ đầu (ví dụ vừa bổ sung video mới hoặc muốn kiểm và gắn lại các SP lỗi của shop đã đánh dấu xong), hiện giao diện chưa có nút reset vòng.

## 2. Thiết kế

1. **`XemLaneHost.TuDong.cs`**:
   - Thêm `public int XoaVongTuDong(long accountId, ViecQuanLySp? viec = null)`:
     - Nếu đang chạy lượt tự động (`DangChayTuDong`) → không xoá, trả `-1` (hoặc ném/trả kết quả rõ, không sửa file vòng khi đang chạy).
     - Danh sách việc cần xoá: nếu `viec` có giá trị và `VongTuDong.CoVong(viec.Value)` thì chỉ `[viec.Value]`; nếu `viec is null` thì tất cả các việc có vòng (`DongBo`, `Video`, `XoaNhap`, `UploadSp`).
     - Đếm số việc thực sự đang có vòng (`KhoVong.Doc(accountId, v) is not null`), gọi `KhoVong.Xoa(accountId, v)` cho từng việc đó.
     - Ghi log rõ vào `NhatKyTuDong` (khi xoá > 0) và trả số vòng đã xoá (`0` nếu tài khoản chưa có vòng dở nào).
2. **`MoShopContracts.cs` (`IAutoProductMan`) & `InProcessMoCuaSoXem.cs`**:
   - Thêm `int XoaVongTuDong(long accountId, ViecQuanLySp? viec = null) => 0;` trên `IAutoProductMan` (default implementation để không làm vỡ test/mock cũ).
   - `InProcessMoCuaSoXem` uỷ quyền sang `_host.XoaVongTuDong(accountId, viec)`.
3. **`AutoProductManRibbon.cs`**:
   - Thêm nút **`Reset vòng`** (dùng icon sẵn có trong `Themes/Icons.xaml`, vd `IconRefresh` hoặc `IconSync`) trong nhóm Tự động.
   - Điều kiện bật (`CanExecute`): đã chọn tài khoản hợp lệ VÀ `!DangChay` (không đang chạy lượt tự động).
   - Khi bấm: gọi `_auto.XoaVongTuDong(acc.Id)` → cập nhật `TrangThai` rõ ràng:
     - `> 0`: `"Đã reset vòng của <email> — lần chạy kế sẽ bắt đầu lại từ đầu."`
     - `0`: `"<email> hiện không có vòng đang dở."`
     - `< 0`: `"Đang chạy lượt tự động — dừng lượt trước khi reset vòng."`
   - Không động tới `videoKnown` (vì SP đã có video thật trên Shopee vẫn không gắn đè; chỉ reset danh sách shop đã xong của vòng để quét lại từ đầu và gắn các SP chưa có video / bị lỗi trước đó).

## 3. Phạm vi

- **Làm:** `XemLaneHost.TuDong.cs`, `MoShopContracts.cs`, `InProcessMoCuaSoXem.cs`, `AutoProductManRibbon.cs`, unit test trong `tests/Shopee.ProductMan.XemLane.Tests/` và `tests/Shopee.App.Tests/` (nếu có test `AutoProductManRibbon`).
- **Không làm:** không sửa extension JS, không commit / push / publish, không tắt Suite / Brave.

## 4. Test & kiểm tra (chạy tuần tự)

- `dotnet build ShopeeTools.sln` (hoặc build các project ảnh hưởng: `Shopee.ProductMan`, `Shopee.ProductMan.XemLane`, `Shopee.App`).
- `dotnet test tests/Shopee.ProductMan.XemLane.Tests/Shopee.ProductMan.XemLane.Tests.csproj` (có test mới cho `XoaVongTuDong`: xoá được vòng đang dở, sau khi xoá chạy lại sẽ không bỏ qua shop cũ; tài khoản không có vòng trả 0; đang chạy lượt trả -1 và giữ nguyên vòng).
- Chạy test ribbon liên quan (`AutoProductManRibbon`) nếu có trong `tests/`.

## 5. Tiêu chí nghiệm thu

- [ ] Có nút **«Reset vòng»** trên ribbon nhóm Tự động, tắt khi chưa chọn tài khoản hoặc đang chạy lượt.
- [ ] Bấm **«Reset vòng»** xoá sạch vòng dở của tài khoản đang chọn trong `tu-dong-vong.json`, lần chạy kế bắt đầu lại từ đầu.
- [ ] Build 0 warning, 0 error; các bộ test liên quan xanh toàn bộ.

---

## Báo cáo thực thi (dev điền)

- **Người thực thi:** dev
- **Phạm vi đã sửa:** `XemLaneHost.TuDong.cs`, `XemLaneHost.HopDong.cs`, `MoShopContracts.cs`, `InProcessMoCuaSoXem.cs`, `AutoProductManRibbon.cs`; test `tests/Shopee.ProductMan.XemLane.Tests/VongTuDongTests.cs` và `tests/Shopee.Suite.Tests/RibbonTuDongTests.cs`. Không sửa extension JS, không commit / push / deploy / publish, không tắt Suite / Brave.

### Đã làm

1. Kiểm tra `app/Shopee.App/Themes/Icons.xaml`: dùng **`IconRefresh`** (có sẵn, bảng ánh xạ «Tải lại / Làm mới»). Không dùng tên icon không tồn tại. `IconSync` đã gắn nút Đồng bộ nên không dùng lại.
2. `XemLaneHost.XoaVongTuDong(accountId, viec = null)`: đang `DangChayTuDong` → `-1`, không sửa tệp vòng; `viec` có vòng → chỉ xoá việc đó; `null` → xoá Đồng bộ / Video / Xoá nháp / Upload SP; đếm vòng thực sự có (`KhoVong.Doc`); xoá > 0 thì ghi `NhatKyTuDong`.
3. `IAutoProductMan.XoaVongTuDong(long accountId) => 0` (default, mock cũ không vỡ). **Không** đưa `ViecQuanLySp?` lên hợp đồng: `Shopee.ProductMan` không tham chiếu Orders/Core (`HopDongTuDong_DoiTuongProductManKhongThamChieuOrders`). Host cài tường minh `IAutoProductMan.XoaVongTuDong` → xoá mọi vòng của tài khoản. `InProcessMoCuaSoXem` uỷ quyền `_auto`.
4. Ribbon: nút **Reset vòng** sau «Đóng list shop»; `CanExecute` = đã chọn tài khoản và không đang chạy (kể cả host đang chạy). Bấm → ba câu trạng thái theo plan (`> 0` / `0` / `< 0`). Không đụng `videoKnown`.

### Kiểm tra (dev tự chạy, tuần tự)

1. `dotnet build ShopeeTools.sln` → **0 Warning, 0 Error**.
2. `dotnet test tests/Shopee.ProductMan.XemLane.Tests/Shopee.ProductMan.XemLane.Tests.csproj` → **Passed 304, Failed 0**.
3. `dotnet test tests/Shopee.Suite.Tests/Shopee.Suite.Tests.csproj` → **Passed 185, Failed 0**.

Test mới host: xoá vòng dở rồi lượt sau chạy lại cả 6 shop; không có vòng trả 0; đang chạy trả -1 và giữ vòng; xoá một việc không đụng việc khác; gọi qua `IAutoProductMan` xoá mọi vòng. Test ribbon: nút có mặt + icon; ba câu trạng thái; tắt khi chưa chọn TK / đang chạy.

### Còn lại

- Nghiệm thu / phản biện theo quy trình. Chưa commit.
