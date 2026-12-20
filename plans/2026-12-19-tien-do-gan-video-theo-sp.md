# Cập nhật bảng tiến độ gắn video nhiều tiến trình theo từng SP (realtime)

- **Ngày:** 2026-12-19
- **Trạng thái:** đang làm
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh

Khi chạy Gắn video nhiều tiến trình (ví dụ 2 tiến trình cùng gắn 426 SP của 1 shop), dòng trên bảng tiến độ hiện:
`tiến trình 1, 2 · gắn 0/426 SP` suốt cả lúc 2 tiến trình đã gắn được ~200 SP, chỉ nhảy số sau khi một tiến trình **xong cả lô**.

Nguyên nhân: `XemLaneHost.TienTrinh.cs` chỉ cộng `_spXongLuot[khoaShop]` trong `BaoXongNhomSp` (sau khi `GanVideoMotShopTrenPhienDangMoAsync` trả về). Trong khi đó, `GanVideoMotShopTrenPhienDangMoAsync` đã nhận sẵn callback `tienDo(string text)` mỗi khi extension báo tiến độ (dạng `"…; đã gắn 92, lỗi 4, bỏ qua 10…"`).

## 2. Thiết kế

Chỉ sửa trong `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs` (+ test trong `tests/Shopee.ProductMan.XemLane.Tests/`):

1. **Hàm thuần `DocSoDaGanTuTienDo(string? text)`** (internal để test):
   - Parse số nguyên không âm `N` sau cụm `"đã gắn "` (không phân biệt hoa thường, ví dụ `đã gắn 92`). Không khớp → trả `null`.
2. **Sổ đang gắn theo slot `_spDangGanTheoSlot`**:
   - `Dictionary<(string KhoaShop, int Slot), int>` bảo vệ dưới `_khoaTienDoLuot`.
   - Xoá sạch cùng `_spXongLuot.Clear()` khi bắt đầu lượt mới.
3. **Cập nhật realtime khi nhận `tienDo` từ slot**:
   - Ở chỗ gọi `GanVideoMotShopTrenPhienDangMoAsync` (và cả `ThanGanVideoTrenPhien` trong test), bọc `baoTienDo` sao cho nếu `DocSoDaGanTuTienDo(td.Cau)` trả `n > 0` và `n` lớn hơn giá trị hiện có của `(khoaShop, slot)` thì lưu `_spDangGanTheoSlot[(khoaShop, slot)] = n`, rồi cập nhật tóm tắt dòng shop trên `_banTienDo` (`BangTienDoVong.CapNhatTomTat`) và gọi `BaoTienDoLuot()`.
   - Không ghi đè trạng thái đã xong (`GhiKetQua`) — chỉ cập nhật tóm tắt khi shop đang chạy.
4. **Tính tổng hiển thị không cộng đúp**:
   - Trong `TomTatGanShop(khoa)`: `a = _spXongLuot[khoa] + tổng _spDangGanTheoSlot của khoa` (nếu `k > 0` và `a > k` thì kẹp về `k`).
   - Trong `BaoTienDoLuot()`: số SP đã xong của shop đang gắn và tổng cả lượt cũng cộng thêm phần đang gắn từ `_spDangGanTheoSlot` (kẹp không vượt tổng tương ứng).
   - **Xoá `(khoaShop, slot)` khỏi `_spDangGanTheoSlot`** trong `finally` ngay khi `GanVideoMotShopTrenPhienDangMoAsync` / `ThanGanVideoTrenPhien` kết thúc (trước khi `BaoXongNhomSp` cộng vào `_spXongLuot`), để số chốt của lô không bao giờ bị cộng đúp và nếu lô lỗi thì số tạm không bị kẹt.

## 3. Phạm vi

- **Làm:** `XemLaneHost.TienTrinh.cs`, unit test trong `tests/Shopee.ProductMan.XemLane.Tests/`.
- **Không làm:** không sửa extension JS, không sửa `OrdersBridgeSession`, không commit / push / publish, không tắt Suite / Brave.

## 4. Test & kiểm tra (chạy tuần tự)

- `dotnet build app/ProductMan/Shopee.ProductMan.XemLane/Shopee.ProductMan.XemLane.csproj` (0 warning, 0 error).
- `dotnet test tests/Shopee.ProductMan.XemLane.Tests/Shopee.ProductMan.XemLane.Tests.csproj` (xanh toàn bộ, có test mới cho: parse `DocSoDaGanTuTienDo`; 2 slot cùng báo `đã gắn 40` và `đã gắn 55` → bảng tiến độ hiện `gắn 95/426 SP` ngay khi đang chạy; khi slot xong lô và gọi `BaoXongNhomSp` thì không bị cộng đúp; khi slot lỗi thì xoá số tạm không bị kẹt).

## 5. Tiêu chí nghiệm thu

- [ ] Trong lúc 2 tiến trình đang gắn video, bảng tiến độ cập nhật `gắn X/Y SP` theo từng SP ngay khi extension báo `đã gắn N`.
- [ ] Khi lô xong hoặc lỗi, không cộng đúp và không kẹt số tạm.
- [ ] Build 0 warning, 0 error; toàn bộ `Shopee.ProductMan.XemLane.Tests` xanh.

---

## Báo cáo thực thi (dev điền)

- **Người thực thi:** dev
- **Phạm vi đã sửa:** `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`; thêm `tests/Shopee.ProductMan.XemLane.Tests/TienDoGanVideoTheoSpTests.cs`. Không sửa extension JS, không sửa `OrdersBridgeSession`. Không commit / push / deploy / publish. Không tắt Suite / Brave.

### Đã làm

1. Hàm thuần `DocSoDaGanTuTienDo(string? text)` (internal): đọc số nguyên không âm sau cụm `đã gắn ` (không phân biệt hoa thường). Không khớp → `null`.
2. Sổ `_spDangGanTheoSlot` (`Dictionary<(string KhoaShop, int Slot), int>`), khoá `_khoaTienDoLuot`. Xoá cùng `_spXongLuot` khi `KhoiTaoTienDoLuot`.
3. Bọc `baoTienDo` tại chỗ gọi `ThanGanVideoTrenPhien` và `GanVideoMotShopTrenPhienDangMoAsync`: nếu parse được `n > 0` và `n` lớn hơn giá trị hiện có của `(khoaShop, slot)` thì ghi sổ, `CapNhatTomTat` dòng shop, `BaoTienDoLuot()`. Callback thật mang chữ ở `TienDoQuanLySp.Text` (không có thuộc tính `Cau`).
4. `TomTatGanShop` và `BaoTienDoLuot` cộng phần đang gắn, kẹp không vượt tổng `k` / tổng lượt.
5. `finally` xoá `(khoaShop, slot)` ngay khi lô gắn kết thúc (xong / lỗi / huỷ), trước `BaoXongNhomSp`. Cập nhật tóm tắt chỉ qua `CapNhatTomTat` — dòng đã xong không bị đè.

### Kiểm tra (dev tự chạy, tuần tự)

1. `dotnet build app/ProductMan/Shopee.ProductMan.XemLane/Shopee.ProductMan.XemLane.csproj` → **0 Warning, 0 Error**.
2. `dotnet test tests/Shopee.ProductMan.XemLane.Tests/Shopee.ProductMan.XemLane.Tests.csproj` → **Passed 299, Failed 0**.

Test mới gồm: parse `DocSoDaGanTuTienDo`; 2 slot báo `đã gắn 40` và `đã gắn 55` → bảng `gắn 95/426 SP` khi đang chạy; slot xong lô + `BaoXongNhomSp` không cộng đúp (không hiện 135); slot lỗi xoá số tạm; thêm huỷ lô, kẹp không vượt `k`, tiến độ muộn không đè dòng đã xong.

### Còn lại

- Nghiệm thu / phản biện theo quy trình. Chưa commit.
