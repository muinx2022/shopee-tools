# Gắn video nhiều tiến trình: đếm và chia theo từng shop

- **Ngày:** 2026-12-19
- **Trạng thái:** đang làm
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

Bản publish 15:12 chạy đúng plan `plans/2026-12-19-gan-video-dem-roi-gan.md`: đếm SP của **mọi** shop còn trong vòng rồi mới chia và gắn. Nhật ký thật `%AppData%\ShopeeBackend\Workspace\logs\xem-lane-2026-12-19.log`:

- 15:13:25 đọc 61 shop, còn 57 shop trong vòng.
- 15:13:26 `Đếm shop 1/57: Janvan store`.
- 15:26:40 `Janvan store: cần gắn 50 SP`, rồi `Đếm shop 2/57`.

Một shop đếm mất 13 phút. 57 shop thì khoảng 12 tiếng mới gắn SP đầu tiên. User báo "vẫn chỉ dừng lại ở phần đếm sp" và chọn cách chạy mới:

> Từng shop: cửa sổ 1 đếm xong một shop thì chia SP của shop đó cho N tiến trình; cửa sổ 1 gắn luôn, các tiến trình sau mở và gắn phần của mình; xong shop đó mới đếm shop kế.

Luật này thay cách "đếm hết rồi mới gắn" của plan `2026-12-19-gan-video-dem-roi-gan.md`. Phần còn đúng của plan đó và được giữ: mốc mở tiến trình sau là sau khi lệnh gắn của tiến trình 1 đã gửi (`khiDaGuiLenhGanVideo`), không chép hồ sơ xem khi tiến trình 1 còn mở, chép hồ sơ qua thư mục tạm, bảng chỉ đánh Đang làm shop đang làm, nhịp i/n lúc đếm.

## 2. Luật

Áp cho Gắn video khi N > 1 hoặc ô SP có số. N = 1 và ô SP trống: đường một cửa sổ cũ, không đổi.

1. Mở **một** cửa sổ làn Xem (tiến trình 1). Đọc list shop, lọc vòng như hôm nay.
2. Với shop kế tiếp trong danh sách: tiến trình 1 đếm SP cần gắn của **chỉ shop đó** (`videoList`).
3. Shop đếm ra 0 SP: ghi shop đó xong / đã tới lượt theo luật vòng hiện có, đếm shop kế. Không mở thêm cửa sổ.
4. Shop có T SP: chia T SP của shop đó cho N tiến trình. Ô SP trống: chia đều (`ChiaDeuSp` trên danh sách SP của shop). Có K: lô tối đa K SP (`CatLoSp`), tối đa N lô cùng lúc.
   - T nhỏ hơn N thì chỉ chừng đó tiến trình có việc, không mở cửa sổ thừa cho shop đó.
5. Tiến trình 1 gắn phần đầu trên chính cửa sổ đã đếm, cùng shop, mang `itemIds`.
6. Khi tiến trình 1 đã gửi lệnh gắn của shop đó, tiến trình 2…N mới được mở (lần đầu) hoặc nhận việc (các shop sau), vào cùng shop và gắn phần được giao.
7. Một shop chỉ xong khi mọi SP cần gắn của shop đó đã xong hoặc bị bỏ vì đã có video. Phần của một tiến trình lỗi thì giao lại cho tiến trình khác trong cùng shop, tối đa `TranGiaoLai` lần như hiện có.
8. Shop xong (hoặc hết lần giao lại): ghi vòng theo luật hiện có, rồi tiến trình 1 đếm shop kế. Các worker 2…N **giữ sống** chờ shop kế, không đóng và mở lại mỗi shop.
9. Captcha / đăng nhập / no-ext / dừng cả lượt ở bất kỳ tiến trình nào: dừng cả lượt như hôm nay. Dừng: đóng tiến trình 1 và mọi worker.

## 3. Chép hồ sơ

Worker dùng `profiles/xem-viec/<slot>/…`, cổng 47831+. Chép hồ sơ xem sang worker cần Brave hồ sơ xem đã thoát.

- Chép **một lần** cho cả lượt. Cách cho phép: sau khi đọc list shop (đăng nhập xong, cookie mới), đóng cửa sổ, chờ Brave thoát thật, chép cho slot 2…N, mở lại đúng một cửa sổ làn Xem làm tiến trình 1 rồi bắt đầu đếm shop đầu. Hoặc làm việc đóng–chép–mở lại ở shop đầu tiên có T > 0, sau khi đếm xong shop đó. Chọn cách ít đóng/mở hơn và ghi lý do vào báo cáo.
- Không đóng/mở lại cửa sổ tiến trình 1 ở mỗi shop.
- Giữ luật lượt sửa 2: không chép hồ sơ xem khi tiến trình 1 còn giữ `profiles/xem`; chép lỗi giữ bản cũ.
- Chép lỗi / Brave không thoát kịp: giảm còn 1 tiến trình, tiến trình 1 vẫn đếm và gắn từng shop. Log rõ.

## 4. Bảng tiến độ

- Lúc đếm shop: dòng shop đó Đang làm, câu `đếm shop i/n · <tên> · <câu extension>`. Đếm xong: `cần gắn T SP`.
- Lúc gắn shop: câu đầu `N tiến trình · <tên shop> · gắn xong a/T SP`. Dòng shop Đang làm, cột Tiến trình liệt kê các slot đang gắn shop đó. Cả lượt thêm tổng đã gắn / tổng đã đếm được tới giờ (không có tổng cả lượt vì chưa đếm hết).
- Shop xong: `Xong`, `gắn a/T SP`, gỡ số tiến trình. Shop lỗi còn SP: `Loi`, tóm tắt đã gắn bao nhiêu.
- Shop chưa tới giữ Chưa tới / Đã chạy từ lượt trước.

## 5. Phạm vi

- **Làm:** đổi vòng Gắn video nhiều tiến trình sang đếm–chia–gắn theo từng shop; giữ worker sống giữa các shop; bảng tiến độ theo mục 4; test host giả.
- **Không làm:** không đổi Đồng bộ / Xoá bản nháp / Auto Upload (vẫn mỗi tiến trình một shop). Không làm bước đếm nhanh hơn (kiểm từng SP có video chưa là việc của extension, ngoài phạm vi). Không commit / push / deploy. Không publish đè khi `ShopeeSuite.exe` còn mở. Không tắt Suite / Brave của user. Không xoá plan cũ.

## 6. Test

Host giả, không Brave, chạy tuần tự:

- N = 2, 3 shop (SP: 4, 0, 3). Thứ tự quan sát được: đếm shop 1 → tiến trình 1 gắn shop 1 → (sau `khiDaGuiLenhGanVideo`) tiến trình 2 vào shop 1 → shop 1 xong → đếm shop 2 → shop 2 = 0 SP, không giao việc → đếm shop 3 → gắn shop 3 với 2 tiến trình. Không có lần đếm shop k+1 trước khi shop k xong.
- Không đếm shop 2 trước khi tiến trình 1 bắt đầu gắn shop 1.
- Worker slot 2 chỉ tạo phiên một lần cho cả lượt (`SoLanTaoPhienWorker` = N−1 nếu không chết), không tạo lại mỗi shop.
- Chia đều trong shop: 50 SP, N = 2 → 25 / 25 cùng shop. Có K = 20: lô 20, 20, 10, tối đa 2 lô cùng lúc.
- T = 1, N = 3: chỉ một tiến trình có việc ở shop đó.
- Một phần lỗi: giao lại trong cùng shop; shop kế chưa được đếm cho tới khi shop hiện tại xong hoặc hết lần giao.
- N = 1, ô SP trống: không vào đường này.
- Bảng: lúc gắn shop 1, chỉ dòng shop 1 Đang làm, cột Tiến trình có 1 và 2; shop 2, 3 Chưa tới.

Lệnh, tuần tự:

1. `dotnet build ShopeeTools.sln`
2. `dotnet test tests/Shopee.ProductMan.XemLane.Tests`
3. `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests`
4. Nếu sửa Core: `dotnet test tests/XuLyDonShopee.Tests`. Nếu sửa extension: `node --test` file tương ứng.

## 7. Tiêu chí nghiệm thu

- [ ] Gắn video N > 1: không còn bước đếm hết mọi shop trước. Đếm xong shop 1 thì bắt đầu gắn shop 1 ngay.
- [ ] Tiến trình 1 gắn trên cửa sổ đã đếm. Tiến trình 2…N vào cùng shop sau khi tiến trình 1 đã gửi lệnh gắn.
- [ ] SP của shop được chia đều cho N tiến trình, hoặc theo lô K.
- [ ] Shop xong rồi mới đếm shop kế. Worker giữ sống giữa các shop.
- [ ] Shop 0 SP: không mở thêm cửa sổ, sang shop kế.
- [ ] Phần lỗi được giao lại trong cùng shop.
- [ ] N = 1, ô SP trống: đường cũ.
- [ ] Bảng tiến độ đúng mục 4.
- [ ] Test mục 6 xanh. Không commit. Không tắt app user.

## 8. Rủi ro

- Hai tiến trình cùng shop gắn song song có thể gặp 429 nhanh hơn. Giữ nghỉ giữa SP như `video-run.js`, không bỏ để chạy nhanh hơn.
- Tiến trình 1 vừa gắn vừa phải đếm shop kế: chỉ đếm khi phần gắn của tiến trình 1 trong shop hiện tại đã xong **và** shop hiện tại đã xong. Không gửi `videoList` lên cùng tab đang gắn.
- Worker rảnh trong lúc tiến trình 1 đếm shop kế (mỗi shop vài phút). Chấp nhận, đúng luật user chọn.
- Không để worker còn tab shop cũ khi nhận shop mới: worker về picker / mở Chi tiết đúng shop mới.

---

## Báo cáo thực thi (dev điền sau khi xong)

### Đã làm

Gắn video N > 1 hoặc ô SP có số: không còn đếm hết mọi shop rồi mới gắn. Mỗi shop: tiến trình 1 đếm SP shop đó → chia SP shop đó → tiến trình 1 gắn trên cửa sổ đã đếm → sau `khiDaGuiLenhGanVideo` tiến trình 2…N vào cùng shop → shop xong (hoặc hết lần giao lại) mới đếm shop kế. Worker giữ phiên giữa các shop.

N = 1 và ô SP trống: đường một cửa sổ cũ, không đổi. Đồng bộ / Xoá bản nháp / Auto Upload: vẫn mỗi tiến trình một shop.

Mốc mở cổng giữ sau `SendAsync` lệnh video. Không chép hồ sơ xem khi tiến trình 1 còn giữ `profiles/xem`. Chép qua thư mục tạm. Bảng chỉ Đang làm shop đang làm. Nhịp i/n lúc đếm giữ.

### Cách chép hồ sơ

Chọn **sau khi đọc list shop: đóng cửa sổ, chờ Brave thoát, chép slot 2…N, mở lại đúng một cửa sổ làn Xem làm tiến trình 1, rồi mới đếm shop đầu**.

Lý do: cùng một lần đóng–mở với cách chép ở shop đầu có T > 0, nhưng tiến trình 1 đếm và gắn trên cùng cửa sổ đã mở lại — đúng luật “gắn luôn trên cửa sổ đã đếm”. Không đóng/mở lại mỗi shop. Cookie lấy sau đăng nhập đọc shop. Chép lỗi / Brave chưa thoát: giảm còn 1 tiến trình, tiến trình 1 vẫn đếm và gắn từng shop.

### Thứ tự chạy từng shop

1. Một cửa sổ đọc list shop, lọc vòng, nạp lưới.
2. Chép hồ sơ một lần (đường thật), mở tiến trình 1.
3. Đếm shop i. 0 SP: ghi xong / đã tới lượt, sang shop kế, không mở thêm cửa sổ.
4. T SP: chia đều hoặc lô K trong shop đó. T < N thì chỉ chừng đó tiến trình có việc.
5. Tiến trình 1 gắn phần đầu, mang `itemIds`. Sau khi gửi lệnh gắn, tiến trình 2…N vào cùng shop.
6. Phần lỗi giao lại trong cùng shop, tối đa `TranGiaoLai`. Shop xong mới đếm shop kế.

### Bảng tiến độ

- Lúc đếm: dòng shop Đang làm, câu `đếm shop i/n · <tên> · <câu extension>`. Đếm xong: `cần gắn T SP` (0 SP: Xong).
- Lúc gắn: câu `N tiến trình · <tên shop> · gắn xong a/T SP · cả lượt đã gắn/đã đếm`. Chỉ shop đó Đang làm; cột Tiến trình liệt kê slot đang gắn.
- Shop xong: Xong, `gắn a/T SP`, gỡ số tiến trình. Shop lỗi còn SP: Loi, tóm tắt đã gắn bao nhiêu.
- Shop chưa tới giữ Chưa tới / Đã chạy từ lượt trước.

### File đã sửa

- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/HangDoiTienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/ChiaViecTienTrinh.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/TienTrinhHostTests.cs`

Không sửa Core / extension / `BangTienDoVong.cs` (hàm bảng cũ đủ dùng; câu và dòng do host phát). Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave. Không publish đè `publish\ShopeeSuite`.

### Lệnh đã chạy (tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 253 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |

Lần XemLane đầu: 252 pass, 1 fail (bài giao lại shop kế — điều kiện slot/lần chạy bị đua). Đã sửa test, chạy lại 253 pass. Một lần giữa chừng `ChoBraveThoat_…` đỏ vì chập chờn thời gian; chạy riêng và chạy lại cả bộ đều xanh. Không sửa Core nên không chạy `XuLyDonShopee.Tests`. Không sửa extension.

### Chưa xong

- Không chạy Brave thật, không bấm UI trên bản publish user đang chạy.
- Chưa nghiệm thu / phản biện (phiên chính).
- Không commit / push / deploy.

---

## Nghiệm thu

Người chấm: phiên nghiệm thu. Không sửa code sản phẩm. Không commit / push / publish. Không tắt `ShopeeSuite.exe` hay Brave.

### Số đo (tự chạy, tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | thành công, 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` lần 1 | **252 pass, 1 fail**, 253 tổng. Fail: `TienTrinhHostTests.ChoBraveThoat_KhongTraNgayKhiCuaSoDaNull_ConKhoaHoacHandle` (`TienTrinhHostTests.cs:1024`, `Assert.False` — `cho.IsCompleted` đã True sau 250 ms) |
| Cùng bài `ChoBraveThoat_…` chạy riêng | 1 pass |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` lần 2 | 253 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| 9 bài mục 6 (lọc tên) | 9 pass, 0 fail |

Bài `ChoBraveThoat_…` chập chờn: lần bộ đầu đỏ, chạy riêng và lần bộ sau xanh. Không sửa Core / extension nên không chạy `XuLyDonShopee.Tests` / `node --test`.

### Bảng tiêu chí mục 7

| Tiêu chí | Kết quả | Căn cứ |
|---|---|---|
| N > 1: hết bước đếm mọi shop trước; đếm xong shop 1 thì gắn shop 1 | ĐẠT | `ChuanBiThatAsync` trả `Sp` rỗng, không gọi `DemSpGanVideoMotShopAsync` (`XemLaneHost.TienTrinh.cs:877-919`). Vòng `ChayGanVideoTungShopAsync` đếm một shop rồi mới chia/gắn (`:543-665`). |
| Tiến trình 1 gắn trên cửa sổ đã đếm; 2…N vào cùng shop sau khi đã gửi lệnh gắn | KHÔNG ĐẠT | Cổng slot 2…N chờ `_tienTrinh1DaBatDauGan` (`HangDoiTienTrinh.cs:161-166`; host `:661-665`, `:1125-1128`). Core gọi mốc sau `SendAsync` (`OrdersBridgeSession.QuanLySp.cs:753-758`). Nhưng gắn đi `ChayQuanLySpMoiShopAsync` (`XemLaneHost.TienTrinh.cs:1163-1171`) → `LoginAndReachPickerAsync` (`QuanLySp.cs:200`) → `SsoVePickerAsync` luôn `StartBridgeAndLaunch` (`OrdersBridgeSession.cs:2651`, `:2306-2311`) → `Launch` giết Brave hồ sơ rồi mở lại (`OrdersBridgeLauncher.cs:39-46`). Cửa sổ vừa đếm bị đóng trước khi gắn. |
| Chia đều SP shop cho N, hoặc lô K | ĐẠT | `ChiaDeuSp(dsSp, n)` / `CatLoSp(dsSp, han)` trên SP của shop đó (`XemLaneHost.TienTrinh.cs:594-602`). `ChiaDeuChiSo` lấy `Math.Min(soPhan, tong)` (`ChiaViecTienTrinh.cs:72`). |
| Shop xong rồi mới đếm shop kế; worker giữ sống giữa các shop | KHÔNG ĐẠT | Host chỉ đếm shop kế sau `HangDoiTienTrinh.ChayAsync` của shop hiện tại (`:661-665`, vòng `:543`). `PhienWorker` tái dùng phiên còn sống (`:1033-1041`). Đường thật mỗi lần gắn lại `Launch` giết Brave (`OrdersBridgeLauncher.cs:41-46`). Đếm shop kế gửi `_khoaTienTrinh1` (`:856-857`) trong khi lần gắn đã phóng Brave với khoá mới (`:1098`, `:739-747`). Extension im lặng khi `d.khoa !== key` (`app-drive.js:520`). |
| Shop 0 SP: không mở thêm cửa sổ, sang shop kế | ĐẠT | `dsSp.Count == 0` ghi xong rồi `continue`, không vào hàng việc (`:584-590`). |
| Phần lỗi giao lại trong cùng shop | ĐẠT | Mỗi shop một `HangDoiTienTrinh`; `BaoLoiGiaoLai` trả việc vào hàng shop đó (`HangDoiTienTrinh.cs:114-125`, `:210-212`). Shop kế chỉ đếm sau `ChayAsync`. |
| N = 1, ô SP trống: đường cũ | ĐẠT | `LaDuongMotCuaSo` / `CanNhieuTienTrinh` (`ChiaViecTienTrinh.cs:42-53`); `ChayTuDongAsync` đi `ChayQuanLySpAsync` (`XemLaneHost.TuDong.cs:234-237`). |
| Bảng tiến độ mục 4 | ĐẠT | Đếm: `CauDemShop` = `đếm shop i/n · tên · câu extension` (`TuDong.cs:980-983`, `BaoDangDemMotShop` `:987-1006`). Đếm xong: `cần gắn T SP` (`:1010-1014`). Gắn: `N tiến trình · tên · gắn xong a/T SP · cả lượt …` (`TienTrinh.cs:1346-1353`). Shop xong `GhiKetQua` gỡ cột Tiến trình (`BangTienDoVong.cs:199`). Shop lỗi: `gắn a/T SP` (`TienTrinh.cs:683-688`). |
| Test mục 6 xanh. Không commit. Không tắt app user | ĐẠT (mục 6) / bộ XemLane lần 1 chưa xanh | 9 bài mục 6 pass. Bộ XemLane lần 1: 252/1 vì `ChoBraveThoat_…`. Không commit. Không giết Suite/Brave. |

### Kiểm thêm theo yêu cầu nghiệm thu

- Shop k+1 không đếm trước khi shop k xong: vòng `for` tuần tự + `await ChayAsync` (`:543`, `:661`). ĐẠT trên host giả.
- Không gửi `videoList` lên tab đang gắn: đếm chỉ gọi `DemSpMotShopTienTrinhAsync` ngoài hàng gắn (`:552`); gắn gửi `viec` video (`QuanLySp.cs:753`). ĐẠT về thứ tự host. Đếm xong `DemSpGanVideoMotShopAsync` đóng tab shop (`OrdersBridgeSession.TienTrinh.cs:110-111`).
- Tiến trình 2…N chỉ vào sau `khiDaGuiLenhGanVideo` của tiến trình 1: ĐẠT (`HangDoiTienTrinh.cs:161-166`, `QuanLySp.cs:757`).
- Worker vào đúng shop mới: `chonShop = shopsViec` (`:1113`, `:1157`) rồi `MoChiTietShopAsync` đúng `shop.ShopId` (`QuanLySp.cs:546`). ĐẠT về shop đích; đường thật vào shop bằng cách phóng lại Brave, không giữ cửa sổ.
- Chép hồ sơ một lần, không chép khi tiến trình 1 còn giữ `profiles/xem`: chép trong `ChepHoSoVaMoTienTrinh1Async` sau đóng cửa sổ (`:732-761`); `CoTheChepHoSoXem` chặn khi `_phienTienTrinh1` còn (`:961-975`, `:987-990`). ĐẠT.
- Chép lỗi / Brave chưa thoát: giảm còn 1 tiến trình (`:742-760`). ĐẠT.
- T < N: `ChiaDeuSp` chỉ tạo `min(N, T)` phần (`ChiaViecTienTrinh.cs:72`). ĐẠT.
- Dừng / captcha / đăng nhập: đếm captcha `break` (`:555-559`); worker `DungCaLuot` (`:1181-1182`, `HangDoiTienTrinh.cs:201-207`); `finally` `DongMoiWorkerTienTrinh` (`:490`). ĐẠT trên host.
- Test đường thật (`ThanChayQuanLySpTienTrinh`) bỏ qua `ChayQuanLySpMoiShopAsync` / `Launch`, nên không bắt đóng–mở Brave và lệch khoá.

### Lỗi

1. **Chặn — gắn không giữ cửa sổ đã đếm.** `XemLaneHost.TienTrinh.cs:1163-1171` gọi `ChayQuanLySpMoiShopAsync`; Core luôn `StartBridgeAndLaunch` (`OrdersBridgeSession.cs:2311`); `Launch` kill hồ sơ rồi mở Brave mới (`OrdersBridgeLauncher.cs:41-46`). Trái mục 2.5 và mục 3 (không đóng/mở lại tiến trình 1 mỗi shop).
2. **Chặn — đếm shop kế sau khi đã gắn shop trước.** Đếm dùng `_khoaTienTrinh1` (`:856-857`). Mỗi lần gắn sinh khoá mới (`:1098`) và ghi vào `app-config` lúc phóng (`OrdersBridgeSession.cs:739-747`). Lệnh `videoList` mang khoá cũ; Product Man bỏ im (`app-drive.js:520`). Shop 2 trở đi trên đường Brave thật có nguy cơ đếm hỏng rồi dừng cả lượt (`:562-565`).
3. **Chặn — worker không giữ Brave sống giữa shop.** Phiên C# được giữ (`:1037-1041`) nhưng mỗi shop lại `ChayQuanLySpMoiShopAsync` → `Launch` giết Brave worker. Trái mục 2.8. Test `GanVideo_N2_WorkerSlot2_TaoPhienMotLanCaLuot` chỉ đếm `SoLanTaoPhienWorker`, không đếm lần phóng Brave.
4. **Test chập chờn.** `ChoBraveThoat_KhongTraNgayKhiCuaSoDaNull_ConKhoaHoacHandle` đỏ lần bộ đầu (`TienTrinhHostTests.cs:1024`).

### Kết luận

**KHÔNG ĐẠT.** Host giả đã chuyển sang đếm–chia–gắn từng shop, test mục 6 xanh, N = 1 đường cũ, bảng tiến độ và chép hồ sơ khớp plan. Đường Brave thật vẫn đóng/mở lại cửa sổ mỗi lần gắn, worker không giữ Brave giữa shop, và khoá điều khiển lúc đếm shop kế lệch khoá lúc gắn — lượt nhiều shop nhiều khả năng dừng sau shop đầu.


## Lượt sửa 1 (sau nghiệm thu + phản biện)

Chặn:
1. Tiến trình 1 gắn trên phiên đang mở: hàm Core 'gắn một shop trên phiên đang mở' (mẫu DemSpGanVideoMotShopAsync), không LoginAndReachPickerAsync / Launch / FreeProfile, không đọc lại list shop. Mở Chi tiết shop, gửi sellerApp video + itemIds, chờ kết quả, về picker. Vẫn gọi khiDaGuiLenhGanVideo sau SendAsync.
2. Một khoá mỗi phiên cả lượt: slot 1 luôn _khoaTienTrinh1; mỗi worker khoá riêng nhớ ở host. Nếu buộc mở lại Brave thì cập nhật khoá đó.
3. Dấu giết / thư mục tạm extension của worker không chứa 'od-ho-so-xem' (vd od-xv-w2). Test: BuildProcessFilter(hồ sơ xem, Xem.DauGiet) không khớp dòng lệnh worker.
4. Worker: lần đầu vào picker bằng ChuanBiVaDocShopQuanLySpAsync với khoá riêng; shop sau dùng hàm gắn trên phiên đang mở. Sống/chết theo kênh WebSocket (hoặc ping), không theo Process.HasExited. Chỉ mở lại khi kênh chết.

Nên sửa:
5. Đếm lỗi một shop: chỉ dừng cả lượt khi captcha / đăng nhập / no-app / no-ext; lỗi khác ghi shop lỗi kèm Loai (429/403 theo luật vòng) rồi đếm shop kế. Ghi Loai cho shop lỗi gắn.
6. Extension trả danh sách id đã gắn / lỗi / bỏ qua kèm lý do; host chỉ trừ SP đã gắn hoặc đã có video, phần còn lại giao lại trong cùng shop.
7. Dừng giữa lượt: return thành break để chạy KetThucLuotVong chung.
8. Cửa sổ tiến trình 1 chết giữa lượt: vào lại picker một lần (cùng khoá) rồi đếm lại; vẫn chết thì dừng.

Nhỏ: không đóng worker đang hiện captcha; câu đầu bảng không bị chữ extension ghi đè; tìm dòng shop theo id shop không theo tên; dọn _moTienTrinh1/_giuPhienTienTrinh1 khi mở lỗi, captcha báo đúng; xoá mã chết ganVideoNhieu; test ChoBraveThoat không phụ thuộc 250 ms cố định.

Test thêm: khoá đếm == khoá gắn qua nhiều shop; số lần Launch slot 1 = 1 cả lượt (sau lần mở lại sau chép); worker Launch 1 lần cả lượt; slot 2 thật sự gắn ở shop 2; shop 1 XONG trước khi đếm shop 2 (ghi mốc xong); shop 3 gắn bằng 2 tiến trình; SP lỗi được giao lại; đếm lỗi 429 sang shop kế.

## Báo cáo lượt sửa 1

Người làm: dev. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave của user.

### File đã sửa

- `app/Orders/XuLyDonShopee.Core/Services/LanCauNoi.cs`
- `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.cs`
- `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.TienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TuDong.cs`
- `extensions/shopee-seller-sync/sync-core.js`
- `extensions/shopee-seller-sync/video-run.js`
- `extensions/shopee-seller-sync/app-drive.js`
- `extensions/shopee-orders/flow-seller-app.js`
- `tests/XuLyDonShopee.Tests/LanCauNoiTests.cs`
- `tests/XuLyDonShopee.Tests/GanVideoTrenPhienRigTests.cs` (mới)
- `tests/Shopee.ProductMan.XemLane.Tests/TienTrinhHostTests.cs`
- `extensions/shopee-orders/tests/flow-seller-app.test.mjs`
- `extensions/shopee-seller-sync/tests/app-drive.test.mjs`
- `extensions/shopee-seller-sync/tests/video-core.test.mjs`
- `plans/2026-12-19-gan-video-tung-shop.md`

### Cách sửa từng mục

1. **Chặn 1.** Core thêm `GanVideoMotShopTrenPhienDangMoAsync`: mở Chi tiết, gửi `sellerApp` video + `itemIds`, chờ kết quả, về picker. Không `LoginAndReachPickerAsync` / `Launch` / `FreeProfile`, không đọc lại list shop. `khiDaGuiLenhGanVideo` gọi ngay sau `SendAsync`. Host gắn video đi hàm này trên phiên đang mở.
2. **Chặn 2.** Slot 1 luôn `_khoaTienTrinh1` cho cả đếm lẫn gắn. Mỗi worker nhớ khoá riêng `_khoaDieuKhienWorker`. Mở lại Brave thì sinh khoá mới cho đúng phiên đó.
3. **Chặn 3.** Gốc tạm / dấu giết worker đổi thành `od-xv-w{s}-…`, không chứa `od-ho-so-xem`.
4. **Chặn 4.** Worker lần đầu vào picker bằng `ChuanBiVaDocShopQuanLySpAsync` với khoá riêng; shop sau gắn trên phiên đang mở. Sống/chết theo `KenhConSong` (`DaNoi` khi kênh đã mở). Chỉ mở lại khi kênh chết.
5. **Nên sửa 5.** Đếm lỗi: chỉ dừng cả lượt khi captcha / đăng nhập / no-app / no-ext / hub. Lỗi khác ghi shop kèm `Loai` rồi đếm shop kế. Shop lỗi gắn cũng ghi `Loai`.
6. **Nên sửa 6.** Extension trả `attachedItems` / `failedItems` / `skippedItems`. `success` chỉ khi không ngắt và `failed === 0`. Host chỉ trừ SP đã gắn hoặc bỏ qua vì đã có video; phần còn lại giao lại trong cùng shop.
7. **Nên sửa 7.** Dừng giữa vòng đếm–gắn: `break` (bắt cả `OperationCanceledException`) để vẫn chạy `KetThucLuotVong`.
8. **Nên sửa 8.** Kênh tiến trình 1 chết: vào lại picker một lần cùng khoá rồi đếm lại; vẫn chết thì dừng cả lượt.

**Nhỏ.** Captcha trên worker trả `DungCaLuot`, không `DongMotWorker`. Câu đầu bảng nhiều tiến trình giữ `hien.Cau`. Dòng shop lúc gắn tìm theo `_khoaShopDangGan` / id shop. Mở tiến trình 1 lỗi thì dọn `_moTienTrinh1` / `_giuPhienTienTrinh1`; captcha báo đúng câu verify. Đã xoá nhánh chết `ganVideoNhieu`. `ChoBraveThoat` đếm số lần hỏi còn sống, test chờ ≥ 2 lần hỏi thay vì `Delay(250)`.

### Test mới

| Tên | Kiểm gì |
|---|---|
| `DocKetQuaGanVideo_DocDanhSachDaGanLoiBoQua` | Core đọc danh sách đã gắn / lỗi / bỏ qua, nhận «đã có video». |
| `ChuanBiMotLan_DemVaGanHaiShop_KhongLaunchLai_CungKhoa` | Cầu nối thật: chuẩn bị một lần, đếm+gắn hai shop, `LanPhongAppDriveKey` vẫn 1, cùng khoá, không login lại. |
| `Worker_ChuanBiMotLan_GanHaiShop_LaunchMotLan` | Worker làn `XemWorker(2)`: Launch 1 lần, gắn hai shop trên phiên đang mở. |
| `BuildProcessFilter_DauGietXem_KhongKhopDongLenhWorker` | Dấu giết Xem không khớp dòng lệnh worker `od-xv-w2`. |
| `GanVideo_N2_KhoaDemBangKhoaGan_NhieuShop` | Khoá đếm = khoá gắn slot 1 qua nhiều shop; worker khoá riêng. |
| `GanVideo_N2_Slot2_GanShop2_VaShop3HaiTienTrinh` | Slot 2 gắn shop 2; shop 3 gắn bằng 2 tiến trình; worker tạo phiên một lần. |
| `GanVideo_N2_Shop1Xong_TruocKhiDemShop2` | Mốc shop 1 Xong trước khi đếm shop 2. |
| `GanVideo_N2_SpLoi_GiaoLai_ChiTruSpDaGan` | SP lỗi được giao lại; SP đã gắn không giao lại. |
| `GanVideo_N2_DemLoi429_SangShopKe` | Đếm 429 ghi shop lỗi rồi đếm shop kế, không dừng cả lượt. |
| `DuongThat_KhongMoCongONhipTienDo` (bổ sung) | Host gắn video gọi hàm trên phiên đang mở; hàm Core không login / phóng lại; mốc gửi lệnh sau `SendAsync`. |
| `ChoBraveThoat_KhongTraNgayKhiCuaSoDaNull_ConKhoaHoacHandle` (sửa) | Chờ ≥ 2 lần hỏi Brave còn sống, không phụ thuộc 250 ms. |

Bài cũ cập nhật: đường tạm worker `od-xv-w1-ext`; `videoStatus` `failed > 0` ⇒ `success: false`; flow video `failed: 3` ⇒ `ok: false` kèm danh sách SP.

### Lệnh đã chạy (tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | thành công, 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 258 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests` | 2735 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 32 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 60 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` | 47 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-run.test.mjs` | 51 pass, 0 fail |

Lần XemLane đầu: 256 pass, 2 fail (bài khoá / slot 2 — shop chỉ 1 SP nên chỉ một tiến trình, và gắn giả xong quá nhanh làm slot 2 chưa kịp nhận việc). Đã sửa test, chạy lại 258 pass.

### Chưa làm

- Không chạy Brave thật, không bấm UI trên bản user đang chạy.
- Chưa nghiệm thu / phản biện (phiên chính).
- Không commit / push / deploy / publish.

---

## Nghiệm thu lượt 1

Người chấm: phiên nghiệm thu. Không sửa code sản phẩm. Không commit / push / publish. Không tắt `ShopeeSuite.exe` hay Brave. Tự chạy lệnh, tự đọc code / diff. Working tree bẩn vì nhiều việc khác; chấm đúng file lượt sửa 1.

### Số đo (tự chạy, tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | thành công, 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 258 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests` | 2735 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 32 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 60 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` | 47 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-run.test.mjs` | 51 pass, 0 fail |

Không commit. Không giết Suite / Brave.

### Bảng mục 2–7 (luật / chép hồ sơ / bảng / phạm vi / test / tiêu chí)

| Mục | Kết quả | Căn cứ |
|---|---|---|
| 2.1–2.4 đếm từng shop, 0 SP không mở thêm, chia đều / lô K, T < N | ĐẠT | Vòng `ChayGanVideoTungShopAsync` (`XemLaneHost.TienTrinh.cs:534-621`); 0 SP `continue` (`:602-608`); `ChiaDeuSp` / `CatLoSp` (`:611-620`). |
| 2.5 tiến trình 1 gắn trên cửa sổ đã đếm, mang `itemIds` | ĐẠT | Gắn video đi `GanVideoMotShopTrenPhienDangMoAsync` (`:1304-1308`, `:1457-1461`). Core không `LoginAndReachPickerAsync` / `Launch` / `FreeProfile`, không đọc list shop (`OrdersBridgeSession.TienTrinh.cs:147-236`). |
| 2.6 tiến trình 2…N vào cùng shop sau khi đã gửi lệnh gắn | ĐẠT | Cổng `_tienTrinh1DaBatDauGan`; Core gọi mốc ngay sau `SendAsync` (`TienTrinh.cs:186-188`). |
| 2.7 shop chỉ xong khi mọi SP xong hoặc bỏ vì đã có video; lỗi giao lại trong shop | KHÔNG ĐẠT | Có danh sách thì chỉ trừ đã gắn / «đã có video» (`:1516-1519`). Không danh sách + `Ok` thì trừ hết phần giao (`:1509-1514`). Đường `nothing` của extension trả list rỗng (`app-drive.js:222-223`) nên SP bỏ vì lý do khác / đọc info lỗi bị coi là xong. |
| 2.8 shop xong mới đếm shop kế; worker giữ sống | ĐẠT | `await HangDoiTienTrinh.ChayAsync` rồi mới shop kế (`:679-684`, vòng `:534`). Worker tái dùng phiên khi `KenhConSong` (`:1199-1208`); shop sau gắn trên phiên đang mở (`:1414-1434`). |
| 2.9 captcha / đăng nhập / no-ext / dừng: dừng cả lượt, đóng hết | ĐẠT | `LaDungCaLuotTheoLoai` (`:914-921`); worker captcha trả `DungCaLuot` không `DongMotWorker` (`:1423-1424`, `:1467-1468`); `finally` `DongMoiWorkerTienTrinh`. |
| 3 chép hồ sơ một lần, không chép khi tiến trình 1 giữ `profiles/xem` | ĐẠT | Chép sau đóng cửa sổ đọc shop (`:755-785`); `CoTheChepHoSoXem` (`:1142-1143`). |
| 4 bảng tiến độ | ĐẠT | Đếm `CauDemShop`; gắn giữ `hien.Cau` (`TuDong.cs:846`); dòng shop lúc gắn theo `_khoaShopDangGan` (`TienTrinh.cs:1730-1731`). |
| 5 không đổi Đồng bộ / Xoá nháp / Upload; N = 1 ô SP trống đường cũ | ĐẠT | `CanNhieuTienTrinh` / `LaDuongMotCuaSo`; chia shop vẫn `ChayQuanLySpMoiShopAsync`. |
| 6 test host giả mục 6 | ĐẠT (bộ xanh) | 258 pass gồm các bài mục 6. |
| 7 tiêu chí gốc trên đường Brave thật | KHÔNG ĐẠT | Chặn 1–4 đã sửa trên code; mục 2.7 / lượt sửa 6 còn lỗ `nothing` + fallback trừ hết. |

### Bảng Lượt sửa 1

| Mục | Kết quả | Căn cứ |
|---|---|---|
| Chặn 1. Slot 1 gắn không login / Launch / FreeProfile, không đọc lại list shop | ĐẠT | `GanVideoMotShopTrenPhienDangMoAsync` chỉ `MoChiTietShopAsync` + `sellerApp` video + `DongTabShopAsync`. Core rig: `LanPhongAppDriveKey` giữ 1, sau `sellerApp` không `gotoSellerCentre` / `readShopList` (`GanVideoTrenPhienRigTests.cs:94-98`). |
| Chặn 2. Khoá đếm = khoá gắn cả lượt; mở lại Brave thì cập nhật khoá và app-config | ĐẠT | Slot 1 luôn `_khoaTienTrinh1` (`:1381-1386`, đếm `:907-910`). Worker nhớ `_khoaDieuKhienWorker`. Mở lại worker: xoá khoá cũ (`:1213`), `batBuocMoi` sinh khoá mới (`:1390-1393`), `ChuanBiVaDocShopQuanLySpAsync` ghi `_appDriveKey` rồi Launch ghi `app-config`. Slot 1 mở lại giữ cùng khoá (`:938-967`) và Launch ghi lại đúng khoá đó. |
| Chặn 3. Dấu giết / thư mục tạm worker không khớp bộ lọc giết Xem | ĐẠT | `od-xv-w{s}-…` / `od-xv-w{s}` (`LanCauNoi.cs:51-52`). Test `BuildProcessFilter_DauGietXem_KhongKhopDongLenhWorker`. |
| Chặn 4. Worker Launch 1 lần, giữ sống theo kênh, vào đúng shop mới | ĐẠT | Lần đầu `ChuanBiVaDocShopQuanLySpAsync`; shop sau `GanVideoMotShopTrenPhienDangMoAsync` với `shop.ShopId` (`:1444-1461`). Sống/chết `KenhConSong` = `DaNoi` khi kênh đã mở (`OrdersBridgeSession.cs:524-531`). Core rig worker Launch 1 lần, gắn hai shop. |
| Nên sửa 5. Đếm lỗi không phải captcha/login/no-ext… thì sang shop kế, ghi Loai | ĐẠT | `LaDungCaLuotTheoLoai` rồi ghi shop kèm `dem.Loai` (`:569-583`). Shop lỗi gắn ghi `_loaiLoiShopVideo` (`:1483-1484`, `:701-703`). Test `GanVideo_N2_DemLoi429_SangShopKe` chỉ khẳng định đếm shop kế, không đọc Loai trên vòng. |
| Nên sửa 6. Chỉ trừ SP đã gắn / đã có video; SP lỗi giao lại; không mất SP âm thầm; không vòng vô hạn | KHÔNG ĐẠT | Extension có gửi `attachedItems` / `failedItems` / `skippedItems` khi có báo cáo. `videoStatus` trạng thái `nothing` gọi `reportFields(null)` nên ba list rỗng (`app-drive.js:222-223`). Host: list rỗng + `Ok` ⇒ trừ hết (`TienTrinh.cs:1509-1514`). `nothing` xảy ra khi kế hoạch rỗng: mọi SP giao đã có video (ổn) hoặc bỏ vì đọc info lỗi / lý do khác (mất âm thầm). `unverified` không nằm trong ba list (`sync-core.js:3752-3754`); `success` vẫn true nếu `failed === 0` (`app-drive.js:200`); nếu cả phần giao đều unverified thì list rỗng + Ok ⇒ trừ hết. Giao lại tối đa `TranGiaoLai` = 3, không vòng vô hạn. Test `SpLoi_GiaoLai` dùng hook giả trả list đủ, không đi `nothing`. |
| Nên sửa 7. Dừng giữa lượt vẫn `KetThucLuotVong` | ĐẠT | Huỷ / `break` trong vòng rồi `KetThucLuotVong` (`:685`, `:725-727`, `:745-748`). Bài `DungGiuaDem` không khẳng định log vòng. |
| Nên sửa 8. Tiến trình 1 chết: vào lại picker một lần | ĐẠT | Đếm lỗi + kênh chết → `ThuMoLaiTienTrinh1Async` một lần (`:545-561`, `:932-956`). Gắn khi kênh chết cũng gọi lại (`:1436-1441`). Không có bài host riêng. |
| Nhỏ | ĐẠT | Captcha worker không đóng (`:1423-1424`). Câu đầu giữ `hien.Cau`. Tìm shop theo id. Mở lỗi dọn `_moTienTrinh1` (`:858-867`). Hết `ganVideoNhieu`. `ChoBraveThoat` chờ ≥ 2 lần hỏi (`TienTrinhHostTests.cs:1023`). |
| Test thêm | KHÔNG ĐẠT (một phần) | Core rig đi `GanVideoMotShopTrenPhienDangMoAsync` thật + extension giả: khoá, Launch 1, không login lại. Các bài host `KhoaDem` / `Slot2` / `Shop1Xong` / `SpLoi` / `Dem429` gắn `ThanGanVideoTrenPhien` hoặc `ThanDemSpMotShopTienTrinh` — không gọi Core gắn/đếm. `DuongThat_KhongMoCongONhipTienDo` vẫn gán `ThanChayQuanLySpTienTrinh` (`:777`) nên bỏ nhánh gắn trên phiên đang mở (`TienTrinh.cs:1304`). Không có bài host đếm Launch slot 1 trên đường thật. |

### Kiểm đường Brave thật (đọc code, không chạy Brave)

- Slot 1 gắn: ĐẠT — không login / Launch / FreeProfile / đọc lại list shop.
- Khoá đếm = khoá gắn, slot 1 và worker; mở lại thì Launch ghi app-config: ĐẠT.
- Dấu giết worker không khớp bộ lọc Xem: ĐẠT.
- Worker Launch 1 lần, giữ theo kênh, `MoChiTietShopAsync` đúng `shop.ShopId`: ĐẠT.
- Đếm lỗi 429 sang shop kế, Loai ghi trên kết quả shop: ĐẠT trên code.
- Kết quả extension: KHÔNG ĐẠT — `nothing` + fallback trừ hết; unverified không giao lại khi cả lô không có list.
- Dừng chạy `KetThucLuotVong`; tiến trình 1 chết vào lại picker một lần: ĐẠT trên code.
- Test mới: Core rig thật; host Test thêm vẫn hook giả.

### Lỗi

1. **Nên sửa 6 — mất SP âm thầm khi kế hoạch gắn rỗng.** `app-drive.js:222-223` trả `nothing` với list rỗng. `XemLaneHost.TienTrinh.cs:1509-1514` thấy `Ok` và không có list thì trừ hết phần giao. SP bỏ vì «không đọc được thông tin SP» (`sync-core.js:3256`) hoặc lý do khác «đã có video» bị đánh xong, shop có thể Xong dù chưa gắn.
2. **Nên sửa 6 — unverified không vào ba list.** `sync-core.js:3752-3754` không đưa `unverified` vào attached/failed/skipped. Cả phần giao unverified ⇒ list rỗng + `success` (`app-drive.js:200`) ⇒ host trừ hết, không giao lại.
3. **Test thêm chưa đi Core trên host.** `TienTrinhHostTests.cs:1515`, `:1565`, `:1617`, `:1654` dùng `ThanGanVideoTrenPhien`. `DuongThat_…` (`:777`) vẫn `ThanChayQuanLySpTienTrinh`, không vào `GanVideoTrenPhienDangMoAsync`.

### Kết luận

**KHÔNG ĐẠT.** Bốn mục chặn trên đường Brave thật đã khớp: gắn trên phiên đang mở, một khoá mỗi phiên, dấu giết worker tách làn Xem, worker giữ kênh và vào đúng shop. Bộ test yêu cầu xanh. Mục nên sửa 6 chưa đạt: extension trả `nothing` với danh sách rỗng, host trừ hết phần giao, SP chưa gắn / chưa có video có thể biến mất và shop bị đánh xong.



## Lượt sửa 2 (lượt cuối, sau nghiệm thu lượt 1 + phản biện lượt 1)

Chặn:
1. Kết quả gắn: 'nothing' và mọi nhánh phải kèm danh sách (prepareVideo trả plan.skipped kèm lý do); thêm unverifiedItems. Host bỏ nhánh 'Ok mà không có danh sách thì trừ hết': chỉ trừ id đã gắn hoặc bỏ vì đã có video; còn lại (lỗi, unverified, không đọc được, thiếu danh sách) giao lại trong shop.
2. Đếm (videoList) không cắt trần tổng 15 phút: dựa hạn im lặng (đã có nhịp i/n), hoặc trần cỡ trần video C#.
3. Đếm: videoList trả số SP bỏ vì lỗi đọc (kèm loại 403 nếu có). Lớn hơn 0 thì shop là lỗi (Loai đúng), không phải Xong. Đếm ok mà thiếu items cũng là lỗi.

Nên sửa:
4. Kênh chết: hàm Core chờ nối lại tới 90 s (như SendAsync) trước khi kết luận; đặt lại cờ thử mở lại tiến trình 1 sau mỗi shop thành công.
5. Không dọn bản chép tạm worker (od-xv-w*) khi đang nhiều tiến trình; DonTamLanXem chỉ dọn khi không còn worker sống.
6. Nghỉ giữa shop như đường cũ (NghiGiuaShop) trước khi đếm shop kế; dùng CapNhatBoDem429 / QuyetDinhSauLoaiLoi cho đếm và gắn (3 shop 429 liên tiếp thì dừng như cũ); phần việc 429 chờ nguội rồi mới giao lại.
7. Lý do dừng: Lam trả lý do + loại lỗi; người dùng thấy rõ captcha ở slot nào; không đóng cửa sổ đang hiện captcha.
8. Không về được picker: Core trả cờ; host xoá _workerDaVaoPicker để lần sau vào lại; tiến trình 1 đi đường mở lại.
9. _phienDaNhanLenhSellerApp / _loaiLoiShopVideo: khoá đồng bộ; xoá slot khi DongMotWorker / PhienWorker mở lại / ThuMoLai.

Nhỏ: 10. bảng không nhảy Loi/Chưa tới khi phần việc sắp giao lại. 12. token có nonce, không chỉ shopId.
Ghi sổ, ngoài phạm vi: 13 (đọc lại cả shop N+1 lần), 14 (deleteCheck ở worker).

Test thêm: JS 'nothing' vẫn có danh sách; unverified có trong kết quả; đếm không trần 15 phút; đếm có SP lỗi đọc thì không Ok. Host: nhánh kết quả thật thiếu danh sách -> giao lại, shop không Xong; đếm có lỗi đọc -> shop lỗi; kênh rớt rồi nối lại trong 90 s -> không Launch lại; 3 shop 429 liên tiếp -> dừng; captcha ở slot 2 -> lý do ghi rõ, cửa sổ không bị đóng; về picker lỗi -> lần sau vào lại picker. Assert trạng thái cuối shop và vòng.

## Báo cáo lượt sửa 2

Người làm: dev. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave của user.

### File đã sửa

- `extensions/shopee-seller-sync/sync-core.js` (+ bản chép `extensions/shopee-orders/shared/seller-sync-core.js`)
- `extensions/shopee-seller-sync/content.js`
- `extensions/shopee-seller-sync/video-run.js`
- `extensions/shopee-seller-sync/app-drive.js`
- `extensions/shopee-orders/flow-seller-app.js`
- `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.cs`
- `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.TienTrinh.cs`
- `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.QuanLySp.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/HangDoiTienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/XemRig.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/HangDoiTienTrinhTests.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/TienTrinhHostTests.cs`
- `tests/XuLyDonShopee.Tests/GanVideoTrenPhienRigTests.cs`
- `extensions/shopee-orders/tests/flow-seller-app.test.mjs`
- `extensions/shopee-seller-sync/tests/app-drive.test.mjs`
- `extensions/shopee-seller-sync/tests/video-core.test.mjs`
- `extensions/shopee-seller-sync/tests/video-run.test.mjs`
- `plans/2026-12-19-gan-video-tung-shop.md`

### Cách sửa từng mục

1. **Chặn 1.** `prepareVideo` trả `plan.skipped` kèm lý do. `nothing` gửi `skippedItems` / `attachedItems` / `failedItems` / `unverifiedItems`. `buildVideoReport` và `slimReport` có `unverifiedItems`. `flow-seller-app` chuyển các list đó về app. Host `TruSpDaXongKhoiViec` chỉ trừ SP đã gắn hoặc bỏ vì «đã có video»; thiếu danh sách / lỗi / unverified / không đọc được thì giao lại trong shop. Không còn nhánh Ok mà list rỗng thì trừ hết.
2. **Chặn 2.** `videoListMs` = 24 giờ (cùng cỡ trần video C#). Hạn thật vẫn là im lặng + nhịp i/n.
3. **Chặn 3.** `videoList` thấy SP bỏ vì «không đọc được thông tin SP» thì không Ok, câu lỗi kèm HTTP 403 nếu có. `soLoiDoc > 0` hoặc đếm ok mà thiếu `items` ⇒ Core/host coi shop lỗi, không Xong.
4. **Nên sửa 4.** `KenhConSong` đọc `DaNoi` khi kênh đã mở. `ChoKenhSongLaiAsync` chờ `ChoNoiLaiAsync` tới 90 s. Host chờ nối lại trước khi kết luận chết / mở lại. Shop gắn xong thì đặt lại `_tienTrinh1DaThuMoLai`.
5. **Nên sửa 5.** Đang nhiều tiến trình thì `DonTamLanXemNenSau` không chạy. `DonTamLanXem` không dọn `od-xv-w*` khi còn worker sống hoặc lượt nhiều tiến trình còn mở.
6. **Nên sửa 6.** Trước khi đếm shop kế: `NghiGiuaShop`. Đếm và gắn dùng `CapNhatBoDem429` / `QuyetDinhSauLoaiLoi` (3 shop 429 liên tiếp thì dừng). Phần việc 429 còn SP thì `ChoSauRateLimit` rồi mới giao lại. Test host gắn hook nghỉ/chờ để không ngồi 60–120 s / 10 phút.
7. **Nên sửa 7.** `Lam` trả `KetQuaLamViec` kèm lý do. Captcha: câu `captcha ở tiến trình {slot}`. `finally` không đóng cửa sổ khi `_giuCuaSoCaptcha`.
8. **Nên sửa 8.** Core trả `VePickerOk` (`DongTabShopAsync == VeDuoc`). Worker: xoá `_workerDaVaoPicker` để lần sau vào lại picker. Tiến trình 1: `ThuMoLaiTienTrinh1Async`.
9. **Nên sửa 9.** `_phienDaNhanLenhSellerApp` khoá `_khoaWorker`; `_loaiLoiShopVideo` khoá `_khoaLoaiLoiShopVideo`. Xoá slot khi `DongMotWorker` / `PhienWorker` mở lại / `ThuMoLaiTienTrinh1Async`; xoá hết lúc đóng mọi worker / đầu lượt.
10. **Nhỏ 10.** Còn SP của shop thì bảng giữ Đang làm, không nhảy Loi / Chưa tới lúc sắp giao lại.
12. **Nhỏ 12.** Token sellerApp = `shopId:guidN`, không chỉ shopId.

Ngoài phạm vi, không làm: 13 (đọc lại cả shop N+1 lần), 14 (`deleteCheck` ở worker). Phiên chính ghi sổ.

### Test mới / sửa

| Tên | Kiểm gì |
|---|---|
| `videoStart nothing: kế hoạch rỗng vẫn trả skippedItems kèm lý do` | `nothing` vẫn có danh sách bỏ qua, không list rỗng giả. |
| `videoList: SP bỏ vì không đọc được thông tin ⇒ không Ok` | Đếm có SP lỗi đọc thì không Ok, câu có 403 khi có. |
| `videoList: prepareVideo không trả items ⇒ không Ok` | Đếm thiếu `items` không Ok. |
| `videoListMs không cắt đếm ở 15 phút` | Trần đếm > 900 000 ms. |
| `sellerApp videoList: soLoiDoc > 0 ⇒ ok false` | Ống Orders không coi đếm lỗi đọc là xong. |
| `sellerApp videoList: success mà thiếu items ⇒ ok false` | Thiếu `items` là lỗi. |
| `sellerApp video nothing: chuyển skippedItems / unverifiedItems` | Gói kết quả mang đủ list. |
| `buildVideoReport: unverifiedItems…` / `video-run` báo cáo | Unverified có trong kết quả, không lẫn attached/failed/skipped. |
| `DocKetQuaGanVideo_ThieuDanhSach_CoDanhSachFalse` | Core đọc gói thiếu list ⇒ `CoDanhSach` false. |
| `DocKetQuaGanVideo_DocUnverifiedItems` | Core đọc `unverifiedItems`. |
| `DocDanhSachSpVideoList_ThieuItemsKhiOk_LaLoi` / `DemSp_ThieuItems_KhongOk` / `DemSp_SoLoiDoc_KhongOk` | Đếm thiếu items hoặc `soLoiDoc` thì không Ok; đi cầu nối + extension giả. |
| `TokenSellerAppCoNonce_KhongChiShopId` + rig đếm/gắn | Token dạng `shopId:…`, hai lần khác nhau. |
| `KenhRot_NoiLaiTrong90s_KhongLaunchLai` | Cắt WS thật, nối lại, `ChoKenhSongLaiAsync`, rồi `videoList` vẫn Ok, không Launch thêm. |
| `VePickerLoi_CoVePickerOkFalse` | `closeShopTab` lỗi ⇒ `VePickerOk` false. |
| `DungCaLuot_GiuLyDoCaptchaSlot` | Hàng đợi giữ lý do `captcha ở tiến trình 2`. |
| `GanVideo_N2_KetQuaThieuDanhSach_GiaoLai_ShopKhongXong` | Host đọc gói `DocKetQuaGanVideoMotShop` thiếu list ⇒ giao lại; bảng không Xong; nhật ký shop lỗi không xong. |
| `GanVideo_N2_Unverified_GiaoLai_ShopKhongXong` | Gói unverified ⇒ giao lại, shop không Xong. |
| `GanVideo_N2_DemLoiDoc_ShopLoi_KhongXong` | Đếm lỗi đọc/403: shop 1 Từ chối, shop 2 Xong. |
| `GanVideo_N2_BaShop429LienTiep_DungCaLuot` | Không đếm shop 4; vòng còn, shop 4 chưa tới lượt. |
| `GanVideo_N2_CaptchaSlot2_LyDoRo_KhongDongCuaSo` | Câu captcha slot 2; số lần đóng cửa sổ không tăng. |
| `GanVideo_N2_VePickerLoi_LanSauVaoLaiPicker` | Slot 2 mất cờ picker rồi vào lại; shop Xong 1/1. |
| `GanVideo_N2_DemLoi429_SangShopKe` | 429 shop 1 rồi đếm shop 2; xong 1/2, lỗi 1; nhật ký Shopee từ chối. |

### Lệnh đã chạy (tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 265 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests` | lần 1: 2742 pass, 1 fail (`CauNoiRotGiuaChangTests.SocketDutGiuaChang_…`, 6.3 s); lần 2: 2742 pass, 1 fail (`RutNganHan_KhongBaoGioNOI_…`, 9.1 s); chạy riêng lớp đó 8 pass; lần 3 cả bộ: **2743 pass, 0 fail** |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 36 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 63 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` | 48 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-run.test.mjs` | 51 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 pass, 0 fail (có bài so byte `seller-sync-core.js`) |
| `node --test extensions/shopee-seller-sync/tests/video-flow.test.mjs` | 21 pass, 0 fail |

Hai lần Core đỏ là bài hạn giờ cầu nối có sẵn, không đụng gắn video; chạy lại cả bộ thì xanh.

### Chưa làm

- Không chạy Brave thật, không bấm UI trên bản user đang chạy.
- Mục 13 và 14 ngoài phạm vi, chưa làm; phiên chính ghi sổ.
- Host nhiều bài vẫn dùng hook đếm/gắn; nhánh đọc gói extension thật nằm ở `DocKetQuaGanVideoMotShop` / Core rig cầu nối.
- Chưa nghiệm thu / phản biện lượt 2 (phiên chính).
- Không commit / push / deploy / publish.

---

## Nghiệm thu lượt 2

Người chấm: phiên nghiệm thu. Không sửa code sản phẩm. Không commit / push / publish. Không tắt `ShopeeSuite.exe` hay Brave. Tự chạy lệnh, tự đọc code / diff. Working tree bẩn vì nhiều việc khác; chấm file gắn video từng shop và lượt sửa 2. Mục 13–14 ngoài phạm vi.

### Số đo (tự chạy, tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | thành công, 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 265 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests` | 2743 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 36 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 63 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` | 48 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-run.test.mjs` | 51 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-flow.test.mjs` | 21 pass, 0 fail |
| So byte `sync-core.js` với `shared/seller-sync-core.js` | khớp (SHA256 `50DCB460…E12CCD`; `fc /b` không lệch) |

Không commit. Không giết Suite / Brave.

### Bảng mục 2–7

| Mục | Kết quả | Căn cứ |
|---|---|---|
| 2.1–2.4 đếm từng shop, 0 SP không mở thêm, chia đều / lô K, T < N | ĐẠT | Vòng `ChayGanVideoTungShopAsync` (`XemLaneHost.TienTrinh.cs:558-684`); 0 SP `continue` (`:663-671`); `ChiaDeuSp` / `CatLoSp` (`:674-684`). |
| 2.5 tiến trình 1 gắn trên cửa sổ đã đếm, mang `itemIds` | ĐẠT | Video đi `GanVideoMotShopTrenPhienDangMoAsync` (`:1486-1490`, `:1659-1663`). Core không login / Launch / đọc lại list shop (`OrdersBridgeSession.TienTrinh.cs:177-276`). |
| 2.6 tiến trình 2…N vào cùng shop sau khi đã gửi lệnh gắn | ĐẠT | Cổng `_tienTrinh1DaBatDauGan`; Core gọi mốc ngay sau `SendAsync` (`TienTrinh.cs:218-220`). |
| 2.7 shop chỉ xong khi mọi SP xong hoặc bỏ vì đã có video; lỗi giao lại; không mất SP âm thầm; không vòng vô hạn | ĐẠT | `TruSpDaXongKhoiViec` chỉ trừ đã gắn / «đã có video» (`:1725-1732`). Thiếu list / lỗi / unverified / không đọc được: không trừ, `LoiGiaoLai`. `TranGiaoLai` = 3 (`ChiaViecTienTrinh.cs:39`). Shop xong khi `xongSp >= dsSp.Count` (`:805-811`). |
| 2.8 shop xong mới đếm shop kế; worker giữ sống | ĐẠT | `await HangDoiTienTrinh.ChayAsync` rồi mới shop kế (`:751-756`, vòng `:558`). Worker tái dùng khi kênh sống (`:1372-1381`, `:1442-1451`); shop sau gắn trên phiên đang mở. |
| 2.9 captcha / đăng nhập / no-ext / dừng: dừng cả lượt | ĐẠT | `LaDungCaLuotTheoLoai` (`:1041-1048`); captcha giữ cửa sổ (`:601-606`, `:1681-1684`, `finally` `:476-479`, `:857-859`). |
| 3 chép hồ sơ một lần, không chép khi tiến trình 1 giữ `profiles/xem` | ĐẠT | `ChepHoSoVaMoTienTrinh1Async` (`:882-912`). |
| 4 bảng tiến độ | ĐẠT | Đếm / gắn / shop xong như lượt trước; còn SP thì giữ Đang làm (`:2115-2119`). |
| 5 không đổi Đồng bộ / Xoá nháp / Upload; N = 1 ô SP trống đường cũ | ĐẠT | `CanNhieuTienTrinh` / `LaDuongMotCuaSo` (`ChiaViecTienTrinh.cs:42-53`); `TuDong.cs:234-237`. |
| 6 test mục 6 | ĐẠT | Bộ XemLane 265 pass gồm các bài mục 6. |
| 7 tiêu chí gốc trên đường Brave thật (đọc code) | ĐẠT | Chặn lượt 1 còn đúng; lỗ `nothing` / unverified / trừ hết của lượt 1 đã vá. Không chạy Brave thật. |

### Bảng Lượt sửa 1 (bốn chặn còn đúng)

| Mục | Kết quả | Căn cứ |
|---|---|---|
| Không Launch lại slot 1 khi gắn / đếm shop sau | ĐẠT | Gắn/đếm trên phiên đang mở. Core rig `ChuanBiMotLan_DemVaGanHaiShop_KhongLaunchLai_CungKhoa`: `LanPhongAppDriveKey` giữ 1. |
| Khoá đếm = khoá gắn | ĐẠT | Slot 1 luôn `_khoaTienTrinh1` (`:1034-1037`, `:1566-1570`). Test host `GanVideo_N2_KhoaDemBangKhoaGan_NhieuShop`. |
| Dấu giết worker tách làn Xem | ĐẠT | `od-xv-w{s}-…` (`LanCauNoi.cs:51-52`). Test `BuildProcessFilter_DauGietXem_KhongKhopDongLenhWorker`. |
| Worker Launch 1 lần cả lượt | ĐẠT | Lần đầu `ChuanBiVaDocShopQuanLySpAsync`; shop sau gắn trên phiên đang mở (`:1606-1628`, `:1659`). Core rig `Worker_ChuanBiMotLan_GanHaiShop_LaunchMotLan`. |

### Bảng Lượt sửa 2

| Mục | Kết quả | Căn cứ |
|---|---|---|
| Chặn 1. `nothing` / mọi nhánh kèm danh sách; `unverifiedItems`; host chỉ trừ đã gắn / đã có video | ĐẠT | `prepareVideo` trả `skipped` (`content.js:1215-1222`). `nothing` gửi bốn list (`app-drive.js:132-138`, `:246-247`). `buildVideoReport` / `slimReport` có `unverifiedItems` (`sync-core.js:3754-3756`, `video-run.js:123`). Ống chuyển list (`flow-seller-app.js:213-217`, `:418-423`). Host bỏ nhánh Ok + list rỗng thì trừ hết. |
| Chặn 2. Đếm không cắt trần tổng 15 phút | ĐẠT | `videoListMs` = 86 400 000 (`flow-seller-app.js:31`). C# `SellerAppTranVideo` = 24h, hạn im lặng 15' làm mới bởi nhịp (`OrdersBridgeChannel.cs:391-397`). Test `videoListMs không cắt đếm ở 15 phút`. |
| Chặn 3. Đếm SP lỗi đọc / thiếu `items` ⇒ shop lỗi, không Xong | ĐẠT | `videoList` `failVideo` khi lỗi đọc (`app-drive.js:177-184`); thiếu `items` (`:177`). Ống `soLoiDoc > 0` / thiếu items ⇒ ok false (`flow-seller-app.js:317-327`). Core thiếu `items` / `soLoiDoc` ⇒ không Ok (`TienTrinh.cs:134-140`, `:315-320`). Host `!dem.Ok \|\| dem.SoLoiDoc > 0` (`:608`). 403 suy `forbidden` (`QuanLySp.cs:969-975`). |
| Nên sửa 4. Chờ nối lại 90 s; đặt lại cờ mở lại tiến trình 1 sau shop thành công | ĐẠT | `ChoKenhSongLaiAsync` → `ChoNoiLaiAsync` 90 s (`OrdersBridgeSession.cs:538-544`, `OrdersBridgeChannel.cs:799`). Host chờ trước khi kết luận chết (`TienTrinh.cs:1051-1058`, `:1442-1450`, `:1602-1604`). Reset `_tienTrinh1DaThuMoLai` (`:670`, `:810`). Core rig `KenhRot_NoiLaiTrong90s_KhongLaunchLai`. |
| Nên sửa 5. Không dọn `od-xv-w*` khi nhiều tiến trình / còn worker | ĐẠT | `DonTamLanXemNenSau` bỏ qua khi `_dangNhieuTienTrinh` (`XemLaneHost.cs:448-451`). `DonTamLanXem` không dọn worker khi đang nhiều tiến trình hoặc `ConWorkerSong` (`:33-38`, `TienTrinh.cs:1092-1101`). |
| Nên sửa 6. Nghỉ giữa shop; luật 429 như đường cũ; phần 429 chờ nguội rồi giao lại | ĐẠT | `NghiGiuaShopVideoAsync` trước đếm shop kế (`:564`, `:1064-1072`). Đếm/gắn dùng `CapNhatBoDem429` / `QuyetDinhSauLoaiLoi` (`:622-636`, `:817-822`). 429 còn SP: `ChoSauRateLimit` (`:1710-1711`, `:773-777`). Test `BaShop429LienTiep_DungCaLuot`. |
| Nên sửa 7. Lý do captcha rõ slot; không đóng cửa sổ captcha | ĐẠT | `Lam` trả `captcha ở tiến trình {slot}` (`:735-740`). `_giuCuaSoCaptcha` chặn `finally`. Test host `CaptchaSlot2_LyDoRo_KhongDongCuaSo` + hàng đợi `DungCaLuot_GiuLyDoCaptchaSlot`. |
| Nên sửa 8. Về picker lỗi: worker vào lại picker; tiến trình 1 mở lại | ĐẠT | Core `VePickerOk` (`TienTrinh.cs:158-169`, `:264-275`). Worker xoá `_workerDaVaoPicker` (`:1676-1678`). Tiến trình 1 `ThuMoLaiTienTrinh1Async` (`:591-599`, `:1671-1674`). |
| Nên sửa 9. Khoá hai bảng trạng thái; xoá slot khi đóng / mở lại | ĐẠT | `_phienDaNhanLenhSellerApp` khoá `_khoaWorker`; `_loaiLoiShopVideo` khoá `_khoaLoaiLoiShopVideo`. Xoá khi `DongMotWorker` (`:1811-1812`) / `PhienWorker` mở lại (`:1387-1388`) / `ThuMoLaiTienTrinh1Async` (`:1122`). |
| Nhỏ 10. Bảng không nhảy Loi/Chưa tới khi sắp giao lại | ĐẠT | Còn SP: `CapNhatDongShopDangLam`, không `TraShopVeCho` (`:2115-2119`). |
| Nhỏ 12. Token có nonce | ĐẠT | `TokenSellerAppCoNonce` = `shopId:guidN` (`TienTrinh.cs:103`, `:189`, `:279-280`). Test `TokenSellerAppCoNonce_KhongChiShopId`. Đường một cửa sổ cũ vẫn `token = shop.ShopId` (`QuanLySp.cs:518`) — ngoài đường nhiều tiến trình. |
| Test thêm | ĐẠT | JS nothing / unverified / đếm 15 phút / lỗi đọc / thiếu items. Host thiếu list, unverified, đếm lỗi đọc, 3 shop 429, captcha slot 2, về picker lỗi: assert trạng thái cuối shop và vòng. Kênh rớt 90 s nằm ở Core rig, không có bài host riêng. |
| 13–14 | ngoài phạm vi | Không chấm. |

### Kiểm đường Brave thật (đọc code, không chạy Brave)

- Nhánh gắn `success` / `nothing` / `failed` / `unverified` / thiếu danh sách: host chỉ trừ đã gắn hoặc «đã có video»; phần còn lại giao lại; quá 3 lần thì shop lỗi, không Xong.
- Đếm: trần JS 24h + hạn im lặng C#; lỗi đọc / thiếu `items` ⇒ shop lỗi.
- Kênh: chờ 90 s rồi mới kết luận chết / mở lại.
- Không dọn `od-xv-w*` khi nhiều tiến trình hoặc còn worker.
- Nghỉ giữa shop; 429 theo `QuyetDinhSauLoaiLoi`; phần 429 chờ `ChoSauRateLimit`.
- Captcha: câu rõ slot; `finally` không đóng khi `_giuCuaSoCaptcha`.
- Về picker lỗi: worker xoá cờ picker; tiến trình 1 mở lại.
- Hai bản `sync-core.js` khớp byte.
- Bốn chặn lượt 1 còn đúng trên code.

### Lỗi

Không có lỗi chặn trên code lượt sửa 2.

Ghi chú (không hạ ĐẠT):

1. Không chạy Brave thật / UI bản user đang chạy.
2. Host nhiều bài vẫn hook đếm/gắn; đọc gói extension thật nằm ở Core `DocKetQuaGanVideoMotShop` và rig cầu nối. `GanVideo_N2_DuongThat_…` vẫn gán `ThanChayQuanLySpTienTrinh` (`TienTrinhHostTests.cs:777`).
3. Không có bài host riêng «kênh rớt rồi nối lại 90 s → không Launch lại»; bài đó ở Core rig.
4. Gắn có `itemIds` không bật `listAll` nên vẫn cắt `VIDEO.maxPlanItems` (100). SP còn lại không bị trừ, được giao lại; quá 3 lần thì shop lỗi chứ không Xong giả. Shop rất nhiều SP trên một tiến trình có thể cần nhiều lượt.
5. `shrinkReport` mức 2 bỏ các list SP (`video-run.js:132-134`); host thấy list rỗng thì giao lại, không trừ hết.

### Kết luận

**ĐẠT.** Lượt sửa 2 vá lỗ mất SP âm thầm của lượt 1: `nothing` / unverified / thiếu danh sách không còn bị đánh xong. Đếm không cắt 15 phút; lỗi đọc / thiếu `items` thành shop lỗi. Kênh chờ 90 s, không dọn tạm worker khi đang chạy, 429 / captcha / về picker / khoá / nonce khớp plan. Bộ lệnh yêu cầu xanh. Bốn chặn lượt 1 còn đúng. Không chạy Brave thật.



## Phản biện lượt 2 (tóm tắt, phiên chính ghi)

Không lỗi chặn cứng. Nên sửa trước khi chạy thật:
1. Tiến trình hỏng (cookie / không vào picker) tự lấy lại phần việc của chính nó, hết 3 lần giao -> mọi shop LỖI oan (HangDoiTienTrinh.cs:120-129, XemLaneHost.TienTrinh.cs:1714-1718).
2. no-app / login / hub / no-ext bị báo là captcha, giữ N cửa sổ (TienTrinh.cs:1681-1685, :735-740).
3. 429 chờ ngay trong tiến trình, không đếm vào _soLanCho429Video, một shop bị gõ 4-6 lần (:1710-1711, :768-803).
4. Đếm không bắt ExtensionKhongNhanLenhException -> 'other', lượt không dừng khi extension tắt (OrdersBridgeSession.TienTrinh.cs:97-170).
5. Id draft bị bộ lọc includeIds bỏ im lặng -> shop LỖI sau 3 lần (sync-core.js:3218-3225). Cần kiểm Brave thật.
6. Đường N=1 đổi hành vi: 1 SP lỗi là cả shop LỖI (app-drive.js:220-227, flow-seller-app.js).
Nhỏ: nhịp videoList gửi cả khi đứng yên -> đếm có thể treo 24h; không dọn thư mục tạm sau lượt (XemLaneHost.cs:448); hai shop trùng khoá; Loai rate-limit cũ không xoá; nhánh :591 không mở lại tiến trình 1; test host yếu.

Đã dùng hết 2 lượt sửa. Chờ user quyết.



## Lượt sửa 3 (user cho thêm, 2026-12-19 17:2x)

Sửa lỗi 1, 2, 3, 4, 6 của Phản biện lượt 2 và lỗi nhỏ 'nhịp videoList gửi cả khi đứng yên'. Lỗi 5 chỉ thêm: id trong includeIds mà không còn trong danh sách thì trả về skipped kèm lý do rõ (không im lặng); không đổi luật khác. Cùng làm: dọn thư mục tạm sau lượt (XemLaneHost.cs:448, hạ cờ nhiều tiến trình trước khi dọn); Loai rate-limit cũ xoá khi lần giao sau thành công.

1. Không giao lại phần việc cho đúng tiến trình vừa lỗi khi còn tiến trình khác sống; 2 lỗi chuẩn bị (vào picker / mở) liên tiếp thì tạm ngắt tiến trình đó cho cả lượt, việc dồn sang tiến trình còn lại. Hết tiến trình phụ thì tiến trình 1 làm.
2. Chỉ giữ cửa sổ và báo captcha khi loại lỗi thật là captcha; no-app / login / hub / no-ext báo đúng loại, đóng cửa sổ như thường.
3. Tiến trình gặp 429 chỉ ghi loại lỗi và trả về; host quyết theo QuyetDinhSauLoaiLoi / bộ đếm 429 như đường cũ (429 lẻ sang shop kế; 3 shop liên tiếp dừng).
4. Đếm bắt ExtensionKhongNhanLenhException thành no-ext; Product Man không trả lời videoList thành no-app; cả hai dừng lượt.
6. N=1 (không itemIds): app-drive / flow-seller-app giữ hành vi cũ; điều kiện 'không có SP lỗi' chỉ áp khi lệnh có itemIds.
Nhỏ: nhịp videoList chỉ gửi khi i/n đổi, để hạn im lặng 15 phút phía C# còn tác dụng.

Test: mỗi lỗi trên một bài đỏ trước / xanh sau, assert trạng thái cuối shop, vòng, lý do dừng; không chỉ hook trả sẵn khi có thể đi Core rig.

## Báo cáo lượt sửa 3

Người làm: dev. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave của user.

### File đã sửa

- `app/ProductMan/Shopee.ProductMan.XemLane/HangDoiTienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`
- `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.TienTrinh.cs`
- `extensions/shopee-seller-sync/sync-core.js` (+ bản chép `extensions/shopee-orders/shared/seller-sync-core.js`, khớp byte)
- `extensions/shopee-seller-sync/app-drive.js`
- `extensions/shopee-orders/flow-seller-app.js`
- `tests/Shopee.ProductMan.XemLane.Tests/HangDoiTienTrinhTests.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/TienTrinhHostTests.cs`
- `tests/XuLyDonShopee.Tests/GanVideoTrenPhienRigTests.cs`
- `extensions/shopee-orders/tests/flow-seller-app.test.mjs`
- `extensions/shopee-seller-sync/tests/app-drive.test.mjs`
- `extensions/shopee-seller-sync/tests/video-core.test.mjs`
- `plans/2026-12-19-gan-video-tung-shop.md`

### Cách sửa từng mục

1. **Không giao lại cho slot vừa lỗi.** `HangDoiTienTrinh` nhớ slot lỗi gần nhất theo việc; `ThuLay` bỏ qua việc đó khi còn slot khác đang trong vòng và chưa tạm ngắt. Slot 2…N chỉ vào vòng **sau** khi chờ cổng gửi lệnh gắn, để slot 1 lỗi trước khi gửi vẫn lấy lại được việc. Hai lỗi chuẩn bị (mở / vào picker) liên tiếp thì tạm ngắt worker đó cả lượt (`TamNgatSlot` ngay trên hàng đang chạy); tiến trình 1 không ngắt. 429 không giao lại ngay trong hàng.
2. **Captcha vs no-app / login / hub / no-ext.** Chỉ `_giuCuaSoCaptcha` khi loại thật là captcha. Dừng lượt báo đúng loại (`no-app ở tiến trình 2: …`). Đếm no-ext / no-app dừng lượt, không gắn nhãn captcha. `finally` đóng cửa sổ như thường khi không phải captcha.
3. **429.** Tiến trình gắn gặp 429 chỉ ghi loại và trả về; hàng không giao lại ngay. Host dùng `QuyetDinhSauLoaiLoi` / `_soLanCho429Video`: 429 lẻ sang shop kế; 429 thứ hai liên tiếp mới chờ `ChoSauRateLimit` rồi thử lại; shop bị gõ không còn 4–6 lần trong tiến trình.
4. **Đếm no-ext / no-app.** `DemSpGanVideoMotShopAsync` bắt `ExtensionKhongNhanLenhException` → loại `no-ext`. `videoList` mà Product Man không trả lời → `no-app`. Host dừng cả lượt, không đếm shop kế.
5. **includeIds thiếu id.** Sau lọc includeIds, id không còn trong danh sách shop vào `skipped` với lý do `SP không còn trong danh sách shop`. Luật trừ SP của host không đổi (chỉ đã gắn / đã có video).
6. **N=1.** Không có `itemIds`: `success` khi không bị ngắt, kể cả `failed > 0`. Có `itemIds`: `failed === 0` mới thành công.
- **Nhịp videoList** chỉ gửi khi chữ i/n đổi.
- **Dọn tạm:** `finally` đóng cửa sổ, hạ `_dangNhieuTienTrinh`, rồi mới `DonTamLanXemNenSau`.
- **Loai rate-limit cũ** xoá khi lần giao sau gắn hết SP còn lại của shop, hoặc shop xong.

### Test mới / sửa

| Tên | Kiểm gì |
|---|---|
| `Slot2LuonLoi_KhongTuLayLai_Slot1Lam_DuXong` | Slot 2 lỗi liên tục; slot 1 làm hết; không hết 3 lần giao oan. |
| `TamNgatSlot2_Slot1LamHetViec` | Tạm ngắt slot 2 thì slot 1 làm hết việc. |
| `RateLimit_KhongGiaoLaiNgayTrongHang` | 429 trả host, không giao lại ngay. |
| `GanVideo_N2_Slot2LoiLienTuc_Slot1Lam_ShopXong` | Shop Xong 1/1; vòng kết thúc; slot 2 không tự lấy lại đến hết trần. |
| `GanVideo_N2_NoAppSlot2_BaoDungLoai_DongCuaSo` | Lý do dừng chứa `no-app`, không `captcha`; cửa sổ đóng; shop không vào DaXong. |
| `GanVideo_N2_Gan429Le_SangShopKe_KhongLapBonLan` | Đếm shop 1 rồi shop 2; gắn shop 1 ≤ 2 lần; không chờ 429; shop 1 không Xong, shop 2 Xong; vòng kết thúc. |
| `GanVideo_N2_DemNoExt_DungLuot_KhongDemShopKe` | Chỉ đếm shop 1; lý do `no-ext`; không captcha; hai shop không DaXong. |
| `DemSp_ExtensionKhongNhanLenh_LoaiNoExt` | Core rig: extension không nhận lệnh → `no-ext`, không captcha. |
| `deps.includeIds: …` | Id `draft:999` vào skipped, lý do không còn trong danh sách. |
| `sellerApp video có itemIds…` / `M1 videoStatus` / bài videoStart N=1 | Không itemIds + failed vẫn ok/success; có itemIds + failed thì không. |
| `sellerApp videoList: Product Man không trả lời ⇒ no-app` | Đếm im lặng → no-app. |
| `sellerApp videoList: nhịp chỉ gửi khi i/n đổi…` | Cùng `1/9` chỉ một nhịp. |
| `GanVideo_N2_XongLuot_DonThuMucTam` | Sau lượt nhiều tiến trình có dọn tạm; vòng kết thúc. |
| `GanVideo_N2_429RoiLanSauXong_XoaLoaiRateLimit` | 429 shop 1 rồi shop 2 chờ/thử lại và Xong; shop 1 Từ chối; vòng kết thúc. |

Bài cũ chỉnh theo luật mới: worker chết / về picker lỗi — phần còn lại giao tiến trình khác; lần mở lại worker / vào lại picker kiểm ở shop sau.

### Lệnh đã chạy (tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 274 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests` | lệnh mặc định (xunit chạy collection song song): 4 lần đều 2743 pass, 1 fail — bài hạn giờ `CauNoiRotGiuaChangTests` (`RutNganHan_…` 6.1–6.6 s hoặc `SocketDutGiuaChang_…` 6.3–7.3 s). Chạy riêng lớp đó 8 pass. Cùng bộ với `xUnit.ParallelizeTestCollections=false`: **2744 pass, 0 fail**. |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 39 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 63 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` | 48 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-run.test.mjs` | 51 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 pass, 0 fail (có bài so byte `seller-sync-core.js`) |
| `node --test extensions/shopee-seller-sync/tests/video-flow.test.mjs` | 21 pass, 0 fail |

### Chưa làm

- Không chạy Brave thật / UI bản user đang chạy. Phản biện lượt 2 ghi lỗi 5 cần kiểm Brave thật; lượt này chỉ trả skipped kèm lý do.
- Hai shop trùng khoá; nhánh mở lại tiến trình 1 khi đếm chết kênh — phản biện lượt 2 ghi nhỏ, ngoài phạm vi lượt 3.
- Host nhiều bài vẫn hook đếm/gắn; đếm no-ext đi Core rig.
- Lệnh `dotnet test tests/XuLyDonShopee.Tests` mặc định vẫn đỏ bài hạn giờ cầu nối có sẵn khi collection chạy song song; không sửa bài đó (ngoài phạm vi).
- Không commit / push / deploy / publish.

---

## Nghiệm thu lượt 3

Người chấm: phiên nghiệm thu. Không sửa code sản phẩm. Không commit / push / publish. Không tắt `ShopeeSuite.exe` hay Brave. Tự chạy lệnh, tự đọc code / diff. Working tree bẩn vì nhiều việc khác; chấm file gắn video từng shop và lượt sửa 3. Không chạy Brave thật.

### Số đo (tự chạy, tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | thành công, 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 274 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests` | **2743 pass, 1 fail**, 2744 tổng. Fail: `CauNoiRotGiuaChangTests.SocketDutGiuaChang_NemLoiRotGiuaChang_KhongChoHetHanGoc` (8.1 s, `CauNoiRotGiuaChangTests.cs:126`) |
| Cùng lớp `CauNoiRotGiuaChangTests` chạy riêng | 8 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 39 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 63 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` | 48 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-run.test.mjs` | 51 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-flow.test.mjs` | 21 pass, 0 fail |
| So byte `sync-core.js` với `shared/seller-sync-core.js` | khớp, 272470 byte; SHA256 `A5F84A253CC8F9D853621739FC3271E81998BDFBDC687ECD76C4F08CEF591788`; `fc /b` không lệch |

Bài `CauNoiRotGiuaChangTests`: file test không đổi (`git log` dừng ở `9b02dd6`); bài không gọi `TienTrinh` / `GanVideo` / `videoList` / `HangDoi` / `XemLane`. Diff `OrdersBridgeChannel.cs` trên working tree là hạn Upload / cờ `shopList complete` của việc khác, không đụng `StageWaiter` / hạn nối lại. Lượt 2 nghiệm thu lệnh mặc định từng xanh 2743; lượt 2 và 3 dev đã thấy bài hạn giờ này đỏ khi collection song song. Kết luận: chập chờn có sẵn, không do file lượt sửa 3. Không commit. Không giết Suite / Brave.

### Bảng Lượt sửa 3

| Mục | Kết quả | Căn cứ |
|---|---|---|
| 1. Slot lỗi không lấy lại việc khi còn slot khác; 2 lỗi chuẩn bị thì tạm ngắt; mọi worker phụ ngắt thì tiến trình 1 làm hết; không deadlock | ĐẠT | `ThuLay` bỏ việc nếu `_slotLoiGanNhat` đúng slot này và `ConSlotKhacSong` (`HangDoiTienTrinh.cs:126-132`, `:147-153`). Slot 2…N vào vòng sau cổng gửi lệnh (`:224-229`). `GhiNhanLoiChuanBi` từ lần 2 tạm ngắt worker, không ngắt slot 1 (`XemLaneHost.TienTrinh.cs:1112-1132`). Slot tạm ngắt không tính là slot sống (`HangDoiTienTrinh.cs:151`). Test `Slot2LuonLoi_…`, `TamNgatSlot2_…`, `GanVideo_N2_Slot2LoiLienTuc_…`. Không có bài host «2 lỗi vào picker liên tiếp». |
| 2. Chỉ captcha mới giữ cửa sổ; no-app / login / hub / no-ext báo đúng loại | ĐẠT | `_giuCuaSoCaptcha` chỉ khi `loai == "captcha"` (`TienTrinh.cs:1099`, `:624-628`, `:1806-1809`). `DatDungTienTrinh` / `BocKetQuaLam` câu `no-app ở tiến trình {slot}` (`:1137-1145`). `finally` đóng cửa sổ khi không giữ captcha (`:495-498`). Test `NoAppSlot2_BaoDungLoai_DongCuaSo`; captcha slot 2 vẫn giữ cửa sổ (`CaptchaSlot2_…`). |
| 3. 429 trong tiến trình chỉ ghi loại; host quyết theo luật cũ; không gõ 1 shop nhiều lần | KHÔNG ĐẠT | Hàng không giao lại ngay (`HangDoiTienTrinh.cs:277-281`). Host `QuyetDinhSauLoaiLoi` (`TienTrinh.cs:797-803`, `:847-854`). Nhưng sau 429 worker `continue` lấy lô kế cùng shop (`HangDoiTienTrinh.cs:281`). Slot khác gắn hết **phần của nó** thì xoá `rate-limit` của cả shop (`TienTrinh.cs:1836-1842`) trong khi slot 429 còn SP. Host đọc Loai đã mất (`:847`) → `DiTiep`, shop ghi lỗi thường, bộ đếm 429 về 0. |
| 4. Đếm no-ext / no-app dừng lượt | ĐẠT | `DemSpGanVideoMotShopAsync` bắt `ExtensionKhongNhanLenhException` → `no-ext` (`OrdersBridgeSession.TienTrinh.cs:149-152`). `videoList` Product Man không trả lời → `no-app` (`flow-seller-app.js:283`). Host `LaDungCaLuotTheoLoai` (`TienTrinh.cs:636-644`, `:1073-1075`). Core rig `DemSp_ExtensionKhongNhanLenh_LoaiNoExt`. Host `DemNoExt_…` dùng hook trả sẵn `no-ext`. JS `videoList: Product Man không trả lời ⇒ no-app`. |
| 5. includeIds mất → skipped kèm lý do | ĐẠT (extension) | `sync-core.js:3229-3235` đẩy skipped `SP không còn trong danh sách shop`. Test `deps.includeIds`. Host không đổi luật trừ: xem mục kiểm host bên dưới. |
| 6. N=1 không itemIds giữ hành vi cũ | ĐẠT | `LaDuongMotCuaSo` (`ChiaViecTienTrinh.cs:42-43`); `TuDong.cs:234-237` đi `ChayQuanLySpAsync`. Core một cửa sổ token `shop.ShopId`, chỉ gửi `itemIds` khi có (`QuanLySp.cs:518`, `:738-749`). `success` khi không ngắt nếu không `itemIds` (`app-drive.js:227`; `flow-seller-app.js:420`). Test N=1 không vào worker; JS failed + không itemIds vẫn ok. |
| Nhịp videoList chỉ khi i/n đổi; hạn im lặng C# | ĐẠT | `flow-seller-app.js:339-343` chỉ gửi khi chữ đổi. C# `SellerAppImVideo` 15 phút, `sellerAppTienDo` làm mới mốc (`OrdersBridgeChannel.cs:391`, `:1185`). Test nhịp cùng `1/9` một lần. |
| Dọn thư mục tạm sau lượt | ĐẠT | `finally` đóng cửa sổ, hạ `_dangNhieuTienTrinh`, rồi `DonTamLanXemNenSau` (`TienTrinh.cs:495-504`). `DonTamLanXem` dọn `od-xv-w*` khi hết cờ và hết worker (`XemLaneHost.cs:33-38`). Test `XongLuot_DonThuMucTam` chỉ đếm hook `DonTamLanXem`, không kiểm thư mục worker thật. |
| Xoá Loai rate-limit khi lần giao sau thành công | KHÔNG ĐẠT | Plan: xoá khi gắn hết SP còn lại **của shop**. Code xoá khi `v.SpConLai` của **việc đó** hết (`TienTrinh.cs:1836-1842`). Test `429RoiLanSauXong_…` không đọc Loai; shop 2 xong đi nhánh `:836-841` nên vẫn xanh. |
| Test mới assert đúng | KHÔNG ĐẠT (một phần) | Các bài lỗi 1, 2, 4, 6, nhịp, skipped có assert trạng thái cuối. `Gan429Le_…` chỉ `lanGanShop1 <= 2` với K=1 và 2 SP (đúng 2 lô), không bắt lấy lô kế sau 429, không bắt bảng Từ chối. `429RoiLanSauXong` không assert Loai đã xoá. `DonThuMucTam` không kiểm `od-xv-w*`. Không bài 2 lỗi chuẩn bị. |

### Bảng mục đã ĐẠT lượt 1–2 (không bị hỏng lại)

| Mục | Kết quả | Căn cứ |
|---|---|---|
| Đếm từng shop, 0 SP không mở thêm, chia đều / lô K | ĐẠT | Vòng `ChayGanVideoTungShopAsync` (`TienTrinh.cs:581-708`). |
| Tiến trình 1 gắn trên phiên đang mở, mang `itemIds`; 2…N sau khi đã gửi lệnh | ĐẠT | `GanVideoMotShopTrenPhienDangMoAsync` không login / Launch (`OrdersBridgeSession.TienTrinh.cs:177-225`). Cổng `_tienTrinh1DaBatDauGan`. |
| Chỉ trừ đã gắn / đã có video; thiếu list / unverified giao lại | ĐẠT | `TruSpDaXongKhoiViec` (`TienTrinh.cs:1862-1870`). Test thiếu list / unverified còn trong bộ 274. |
| Worker giữ sống; khoá đếm = khoá gắn; dấu giết worker tách làn Xem | ĐẠT | Tái dùng phiên khi kênh sống (`:1473-1482`). Slot 1 `_khoaTienTrinh1`. `od-xv-w{s}` (`LanCauNoi.cs:52`). Test `KhoaDemBangKhoaGan`. |
| Đếm không cắt 15 phút; lỗi đọc / thiếu items ⇒ shop lỗi | ĐẠT | `videoListMs` 86400000. Host `!dem.Ok \|\| dem.SoLoiDoc > 0`. |
| Kênh chờ 90 s; về picker lỗi vào lại; captcha giữ cửa sổ | ĐẠT | `ChoKenhSongLaiAsync`; `VePickerOk`; test `VePickerLoi` / `CaptchaSlot2` còn trong bộ. |
| 3 shop 429 đếm liên tiếp dừng; nghỉ giữa shop | ĐẠT | Đếm 429 không đi `_loaiLoiShopVideo`. Test `BaShop429LienTiep`. `NghiGiuaShopVideoAsync` (`:587`). |
| N=1 ô SP trống đường cũ; Đồng bộ / Xoá nháp / Upload không đổi chia SP | ĐẠT | Test `N1_KTrong_…`. |
| nothing / unverified / hai bản sync-core | ĐẠT | JS nothing có list; byte khớp. |

Lượt 2 «429 theo luật cũ» trên đường **gắn nhiều tiến trình** bị hỏng lại bởi hai lỗ mục 3 ở trên. Đếm 429 vẫn theo luật cũ.

### Kiểm theo yêu cầu nghiệm thu

- Slot lỗi không lấy lại khi còn slot khác: ĐẠT trên `ThuLay`. Slot 1 lỗi trước khi gửi lệnh: slot 2 chưa vào vòng nên slot 1 lấy lại được — đúng báo cáo dev.
- Tạm ngắt sau 2 lỗi chuẩn bị: ĐẠT trên code; tiến trình 1 không ngắt.
- Mọi worker phụ ngắt: slot tạm ngắt không vào / rời vòng, `ConSlotKhacSong` bỏ slot ngắt, slot 1 làm hết. Không thấy kẹt hàng: việc bị slot này bỏ vẫn nằm hàng cho slot khác; hết slot khác thì chính slot đó lấy lại.
- Captcha vs loại khác: ĐẠT.
- 429: tiến trình ghi loại và trả hàng; host chờ / dừng theo `QuyetDinhSauLoaiLoi`. **Không** đạt «không gõ 1 shop nhiều lần» khi có nhiều lô hơn N, và **không** đạt giữ Loai khi một slot gắn xong phần của nó.
- Đếm no-ext / no-app: ĐẠT.
- includeIds mất: extension trả skipped kèm lý do. Host `TruSpDaXongKhoiViec` chỉ trừ «đã có video», nên SP đó **không** bị trừ, việc `LoiGiaoLai`, giao lại tối đa `TranGiaoLai` = 3 lần (`ChiaViecTienTrinh.cs:39`). Hết lần thì shop **LỖI**, không Xong. Giao lại 3 lần vô ích nếu SP thật sự không còn trên shop; không mất SP âm thầm. Đúng «không đổi luật khác» của lượt 3.
- N=1 không itemIds: ĐẠT.
- Nhịp videoList / hạn im lặng C#: ĐẠT.
- Test mới: một phần assert yếu như bảng trên.

### Lỗi

1. **Chặn — 429 gắn: Loai shop bị xoá khi slot khác xong phần việc.** `XemLaneHost.TienTrinh.cs:1836-1842` xoá `_loaiLoiShopVideo` khi `v.SpConLai` của slot vừa gắn hết, không hỏi SP còn lại của shop. Slot kia 429 đã ghi `rate-limit` (`:1830-1832`). Sau hàng, host đọc Loai (`:847`); mất Loai thì `QuyetDinhSauLoaiLoi(null)` đi tiếp, shop ghi lỗi thường (`:860`), bảng `Loi` chứ không `TuChoi` (`BangTienDoVong.cs:195-196`), vòng không đánh «đã tới lượt» (`VongTuDong.cs:57`), `CapNhatBoDem429Video(null)` xoá chuỗi 429 (`:1188-1190`). Trái luật cũ 429 lẻ / 3 shop liên tiếp trên đường gắn N>1.
2. **Chặn — 429 xong một lô rồi tiến trình lấy lô kế cùng shop.** `HangDoiTienTrinh.cs:277-281` `BaoLoiHetLuot` rồi `continue`. `CatLoSp` tạo nhiều lô hơn N (`ChiaViecTienTrinh.cs:123-141`). Worker vừa 429 vẫn `ThuLay` lô còn lại trước khi host kịp `QuyetDinhSauLoaiLoi`. Shop bị gõ thêm trong cùng hàng. Bài `Gan429Le` dùng K=1 và 2 SP nên chỉ 2 lô / 2 tiến trình, không bắt lỗ này.
3. **Test 429 / dọn tạm / xoá Loai chưa khoá đúng hành vi.** `TienTrinhHostTests.cs:2116` không đọc Loai / Từ chối. `:2192-2240` không đọc `_loaiLoiShopVideo`. `:2160-2188` đếm hook, rig thay cả `DonTamLanXem` (`XemRig.cs:134`).

### Kết luận

**KHÔNG ĐẠT.** Lượt 3 sửa được slot không tự lấy lại việc, tạm ngắt worker phụ, captcha tách khỏi no-app / no-ext, đếm no-ext / no-app dừng lượt, N=1 không itemIds, nhịp videoList, dọn tạm sau lượt, includeIds mất có skipped. Bộ XemLane 274, Ribbon 45, JS yêu cầu đều xanh; hai bản `sync-core` khớp byte. Core mặc định đỏ một bài hạn giờ cầu nối có sẵn; chạy riêng lớp đó xanh. Đường gắn 429 nhiều tiến trình chưa khớp luật cũ: Loai shop bị xoá khi slot khác xong phần việc, và worker 429 còn lấy lô kế cùng shop. Không chạy Brave thật.



## Phản biện lượt 3 (tóm tắt, phiên chính ghi)

Còn 2 lỗi chặn (trùng nghiệm thu lượt 3, đều ở luật 429, đã tái hiện được):
1. Slot khác xong phần việc thì xoá _loaiLoiShopVideo[khoaShop] (XemLaneHost.TienTrinh.cs:1836-1843) -> shop 429 thành Loi thường, không TuChoi, chuỗi 429 về 0.
2. Gặp 429 ở một lô thì HangDoiTienTrinh.cs:277-282 vẫn rút tiếp các lô còn lại cùng shop trước khi host quyết.

Nên sửa: 3. 403 (forbidden) vẫn giao lại 3 lần cùng shop (HangDoiTienTrinh.cs:277-285). 4. readDrafts phát 1 câu cố định nên shop rất nhiều trang + 429 có thể chạm hạn im lặng 15 phút (flow-seller-app.js:339-343, sync-core.js:3190).
Các phần khác của lượt 3 đều ổn. Chờ user quyết.



## Lượt sửa 4 (user cho thêm, khoanh gọn 429 / 403 / nhịp trang)

1. Không xoá _loaiLoiShopVideo[khoaShop] khi chỉ một phần việc xong (bỏ Remove ở XemLaneHost.TienTrinh.cs:1836-1843). Chỉ xoá khi cả shop đã xong (ở :841) hoặc trước lần thử lại sau chờ nguội (ở :804).
2. Khi kqLam.Loai là 'rate-limit' hoặc 'forbidden' (HangDoiTienTrinh.cs:277-285): dừng rút thêm lô mới của hàng hiện tại (không giao lô còn lại cùng shop), trả về host quyết theo QuyetDinhSauLoaiLoi.
3. Bước readDrafts(deps, true) (sync-core.js + seller-sync-core.js khớp byte): phát tiến độ kèm số trang để chữ đổi thật khi còn đang đọc, không chạm hạn im lặng 15 phút.
4. Test khoá chặt: slot 1 xong phần mình trong khi slot 2 dính 429 -> shop vẫn TuChoi, Loai rate-limit giữ nguyên, chuỗi 429 tăng; 6 lô / 2 tiến trình gặp 429 ở lô 2 -> không rút thêm lô 3..6 cùng shop; 403 không giao lại 3 lần; bài test 2 lỗi chuẩn bị liên tiếp tạm ngắt worker phụ.

## Báo cáo lượt sửa 4

Người làm: dev. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave của user.

### File đã sửa

- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/HangDoiTienTrinh.cs`
- `extensions/shopee-seller-sync/sync-core.js` (+ bản chép `extensions/shopee-orders/shared/seller-sync-core.js`, khớp byte)
- `tests/Shopee.ProductMan.XemLane.Tests/HangDoiTienTrinhTests.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/TienTrinhHostTests.cs`
- `extensions/shopee-seller-sync/tests/video-core.test.mjs`
- `plans/2026-12-19-gan-video-tung-shop.md`

### Cách sửa từng mục

1. **Giữ Loai shop.** Bỏ `Remove(_loaiLoiShopVideo[khoaShop])` khi một phần việc xong. Chỉ xoá khi cả shop xong, hoặc trước lần thử lại sau chờ nguội. Slot 1 gắn hết phần mình không còn xoá `rate-limit` của slot 2.
2. **429 / 403 dừng rút lô.** `HangDoiTienTrinh` gặp `rate-limit` hoặc `forbidden` thì `NgungRutLoMoi`, không giao lô còn lại cùng shop, trả host quyết theo `QuyetDinhSauLoaiLoi`. Host `Lam` cũng ngừng rút ngay khi trả 429/403. Khi `ChoRoiThuLai`, `hangViec.SelectMany(SpConLai)` vẫn gồm lô chưa rút và phần chưa xong.
3. **Nhịp trang `readDrafts`.** Mỗi lần đọc trang live / bản nháp phát tiến độ kèm số trang (`Đang đọc SP đang bán trang N` / `Đang đọc bản nháp trang N`) để chữ đổi thật, không đứng một câu khi shop nhiều trang.

### Test mới

| Tên | Kiểm gì |
|---|---|
| `GanVideo_N2_Slot1Xong_Slot2_429_TuChoi_GiuLoai_Chuoi429Tang` | Slot 1 xong phần mình, slot 2 429: shop Từ chối, Loai `rate-limit`, chuỗi 429 = 1. |
| `SauLo_N2_Lo2RateLimit_KhongRutLoConLai` | Hàng 6 lô / 2 tiến trình, lô 2 gặp 429: không rút lô 3..6. |
| `GanVideo_N2_SauLo_Lo2_429_KhongRutLoConLai_ChoRoiThuLai_GomDuSp` | Host: 6 lô, lô 2 429, không rút lô còn lại; 429 liên tiếp thì chờ rồi thử lại, gom đủ SP còn lại, shop 2 Xong. |
| `Forbidden_KhongGiaoLaiBaLan_KhongRutLoMoi` | 403 không giao lại 3 lần, không rút lô mới. |
| `GanVideo_N2_Forbidden_KhongGiaoLaiBaLan_TuChoi` | Host: 403 một lần, shop Từ chối, Loai `forbidden`. |
| `GanVideo_N2_HaiLoiChuanBiLienTiep_TamNgatWorkerPhu` | Slot 2 lỗi chuẩn bị 2 lần liên tiếp thì tạm ngắt; slot 1 làm hết; shop Xong. |
| `readDrafts: đọc nhiều trang phát tiến độ kèm số trang để chữ đổi thật` | 50 bản nháp: có chữ trang 1 và trang 2. |

### Lệnh đã chạy (tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | lần 1: 279 pass, 1 fail (`GanVideo_N2_ChiaDeuTrongShop_50Sp_25_25`, slot 2 chưa kịp nhận việc vì thân giả xong ngay). Chạy riêng bài đó pass. Lần 2 cả bộ: **280 pass, 0 fail** |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 39 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 63 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` | 49 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-run.test.mjs` | 51 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 pass, 0 fail (có bài so byte `seller-sync-core.js`) |
| `node --test extensions/shopee-seller-sync/tests/video-flow.test.mjs` | 21 pass, 0 fail |
| So byte `sync-core.js` với `shared/seller-sync-core.js` | khớp, 273387 byte; `fc /b` không lệch |

Không sửa Core C# nên không chạy `XuLyDonShopee.Tests`.

### Chưa làm

- Không chạy Brave thật / UI bản user đang chạy.
- Chưa nghiệm thu / phản biện lượt 4 (phiên chính).
- Không commit / push / deploy / publish.

---

## Nghiệm thu lượt 4

Người chấm: phiên nghiệm thu. Không sửa code sản phẩm. Không commit / push / publish. Không tắt `ShopeeSuite.exe` hay Brave. Tự chạy lệnh, tự đọc code / diff. Working tree bẩn vì nhiều việc khác; chấm 4 mục Lượt sửa 4 và các mục đã ĐẠT lượt 1–3. Không chạy Brave thật. Không sửa Core C# nên không chạy `XuLyDonShopee.Tests`.

### Số đo (tự chạy, tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | thành công, 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 280 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 39 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 63 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` | 49 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-run.test.mjs` | 51 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 pass, 0 fail (có bài so byte `seller-sync-core.js`) |
| `node --test extensions/shopee-seller-sync/tests/video-flow.test.mjs` | 21 pass, 0 fail |
| So byte `sync-core.js` với `shared/seller-sync-core.js` | khớp, 273387 byte; SHA256 `770D47BF416F48113EA8F86D291322B4C619BD0E8C7BF9A72383B6BE6F1455A3`; `fc /b` không lệch |

Không commit. Không giết Suite / Brave.

### Bảng Lượt sửa 4

| Mục | Kết quả | Căn cứ |
|---|---|---|
| 1. Không xoá `_loaiLoiShopVideo` khi chỉ một phần việc xong; chỉ xoá khi cả shop xong hoặc trước thử lại sau chờ nguội | ĐẠT | Gắn xong một việc không còn `Remove` (`XemLaneHost.TienTrinh.cs:1853-1864`). `Remove` chỉ ở `:819` (trước `ChoRoiThuLai`) và `:857` (cả shop xong). `Clear` đầu lượt `:216`. Test `Slot1Xong_Slot2_429_TuChoi_GiuLoai_Chuoi429Tang` đọc Loai `rate-limit`, bảng Từ chối, chuỗi 429 = 1. |
| 2. 429 / 403 dừng rút lô mới; host quyết `QuyetDinhSauLoaiLoi`; `ChoRoiThuLai` gom đủ `SpConLai` kể cả lô chưa rút | ĐẠT | `HangDoiTienTrinh.cs:276-307`: `NgungRutLoMoi`, `BaoLoiHetLuot`, worker thoát. `ThuLay` trả null khi đang ngừng rút (`:120`). Host `TraKetQuaLam` ngừng rút ngay khi Lam trả (`TienTrinh.cs:1169-1174`). Gom `hangViec.SelectMany(SpConLai)` (`:820`) — lô chưa rút và phần 429 vẫn giữ `SpConLai` trên cùng đối tượng. Test hàng `SauLo_N2_Lo2RateLimit_…`, `Forbidden_…`; host `SauLo_Lo2_429_…_GomDuSp` (shop 2 Xong sau chờ), `Forbidden_KhongGiaoLaiBaLan_TuChoi` (`lan403 == 1`). |
| 3. `readDrafts` phát tiến độ kèm số trang; hai bản sync-core khớp byte | ĐẠT | `sync-core.js:1043-1070` bọc `fetchJson`, phát `Đang đọc bản nháp trang N` / `Đang đọc SP đang bán trang N`. `prepareAttachVideo` gọi `readDrafts(deps, true)` (`:3212`); `content.js:1204` `progress` → `render`; `videoListStatus` trả `ops.text()` (`app-drive.js:202`); `flow-seller-app.js:338-343` gửi nhịp khi chữ đổi. Test `readDrafts: đọc nhiều trang…` (50 nháp: trang 1 và 2). Byte khớp 273387. |
| 4. Test khoá chặt 4 nhóm | ĐẠT | TuChoi + Loai + chuỗi 429: `TienTrinhHostTests.cs:2244-2286`. Không rút lô 3..6: hàng `:146-171`, host `:2290-2363`. 403 không giao lại: hàng `:175-202`, host `:2367-2418`. 2 lỗi chuẩn bị tạm ngắt: `:2422-2462` (`lanSlot2 == 2`, `SlotTamNgatChoTest(2)`, shop Xong). |

### Bảng mục đã ĐẠT lượt 1–3 (không bị hỏng lại)

| Mục | Kết quả | Căn cứ |
|---|---|---|
| Đếm từng shop, 0 SP không mở thêm, chia đều / lô K | ĐẠT | Vòng `ChayGanVideoTungShopAsync` (`TienTrinh.cs:596-722`); 0 SP `continue` (`:703-711`). |
| Tiến trình 1 gắn trên phiên đang mở, mang `itemIds`; 2…N sau khi đã gửi lệnh | ĐẠT | `GanVideoMotShopTrenPhienDangMoAsync` không login / Launch (`OrdersBridgeSession.TienTrinh.cs:182-225`); mốc sau `SendAsync` (`:223-225`). |
| Chỉ trừ đã gắn / đã có video; thiếu list / unverified giao lại | ĐẠT | `TruSpDaXongKhoiViec` (`TienTrinh.cs:1882-1889`). `nothing` vẫn gửi list (`app-drive.js:133-138`). `unverifiedItems` (`sync-core.js:3788-3789`). |
| Worker giữ sống; khoá đếm = khoá gắn; dấu giết worker tách làn Xem | ĐẠT | Tái dùng khi `KenhConSong` (`TienTrinh.cs:1568-1580`). Slot 1 `_khoaTienTrinh1`. `od-xv-w{s}` (`LanCauNoi.cs:52`). Test `KhoaDemBangKhoaGan` còn trong bộ 280. |
| Đếm không cắt 15 phút; lỗi đọc / thiếu items ⇒ shop lỗi; no-ext / no-app dừng lượt | ĐẠT | `videoListMs` 86400000. Host `!dem.Ok \|\| dem.SoLoiDoc > 0`. `ExtensionKhongNhanLenhException` → `no-ext` (`TienTrinh.cs:149-152`). |
| Slot lỗi không lấy lại khi còn slot khác; tạm ngắt sau 2 lỗi chuẩn bị; captcha tách no-app | ĐẠT | `ThuLay` (`HangDoiTienTrinh.cs:128-134`). `GhiNhanLoiChuanBi` (`TienTrinh.cs:1129-1148`). `_giuCuaSoCaptcha` chỉ captcha. Test `HaiLoiChuanBiLienTiep`, `NoAppSlot2`, `CaptchaSlot2`. |
| N=1 ô SP trống đường cũ; includeIds mất → skipped | ĐẠT | `LaDuongMotCuaSo`; `TuDong.cs:234-237`. `sync-core.js:3250-3256`. |
| 429 gắn: Loai giữ khi slot khác xong phần việc; không rút lô kế sau 429 | ĐẠT | Hai lỗ chặn nghiệm thu lượt 3 đã vá (mục 1–2 lượt 4). Test mới khoá Từ chối / không rút lô 3..6. |
| Dọn tạm sau lượt; nghỉ giữa shop; hai bản sync-core | ĐẠT | `finally` hạ cờ rồi `DonTamLanXemNenSau` (`:510-519`). `NghiGiuaShopVideoAsync` (`:602`). Byte khớp. |

### Kiểm theo yêu cầu nghiệm thu

- `_loaiLoiShopVideo` không bị xoá khi chỉ 1 phần việc xong: ĐẠT. Slot 1 xong phần mình đi nhánh `:1861-1864`, không `Remove`.
- Chỉ xoá khi cả shop xong hoặc trước thử lại sau chờ nguội: ĐẠT (`:857`, `:819`).
- Hàng gặp `rate-limit` / `forbidden` dừng rút lô mới cùng shop: ĐẠT.
- `ChoRoiThuLai` gom đủ `SpConLai` kể cả lô chưa rút: ĐẠT trên code; bài host shop 2 Xong sau chờ (mất SP thì không Xong).
- `readDrafts` phát tiến độ kèm số trang; hai bản khớp byte: ĐẠT.
- 4 nhóm test mới assert đúng: ĐẠT.

### Lỗi

Không có lỗi chặn trên 4 mục lượt sửa 4.

Ghi chú (không hạ ĐẠT):

1. Không chạy Brave thật / UI bản user đang chạy.
2. Host bài mới vẫn hook `ThanGanVideoTrenPhien`; không đi Core gắn thật.
3. `Gan429Le_SangShopKe_KhongLapBonLan` (`TienTrinhHostTests.cs:2121`) vẫn `NotEqual(Xong)` chứ không `Equal(TuChoi)`; bài mới `Slot1Xong_Slot2_429_…` đã assert Từ chối.
4. `429RoiLanSauXong_XoaLoaiRateLimit` vẫn không đọc Loai sau khi shop 2 Xong; code xoá ở `:857`.
5. Đường gắn nhiều tiến trình gọi `QuyetDinhSauLoaiLoi(..., daThuLaiSauCho: false)` (`:814`, `:865`); sau một lần chờ+thử lại vẫn 429 thì ghi shop lỗi rồi sang shop kế, không dừng. Có từ trước lượt 4.

### Kết luận

**ĐẠT.** Lượt 4 vá hai lỗ 429 của nghiệm thu / phản biện lượt 3: Loai shop không còn bị xoá khi slot khác xong phần việc; 429 / 403 không rút thêm lô cùng shop; `ChoRoiThuLai` gom đủ SP còn lại. `readDrafts` phát tiến độ theo trang; hai bản `sync-core` khớp 273387 byte. Bộ lệnh yêu cầu xanh (XemLane 280, Ribbon 45, JS đủ 6 file). Các mục đã ĐẠT lượt 1–3 còn đúng trên code. Không chạy Brave thật.



## Phản biện lượt 4 (tóm tắt, phiên chính ghi)

Còn 1 lỗi chặn (đã tái hiện): XemLaneHost.TienTrinh.cs:1853-1858 cho phép gan.Loai = 'other' của slot kia ghi đè 'rate-limit' / 'forbidden' đã lưu -> shop thành Loi thường, chuỗi 429 về 0.
Nên sửa (hiếm): lô gắn hết SP nhưng mang rate-limit vẫn gọi NgungRutLoMoi nhưng không lưu Loại.
Mọi phần khác (không deadlock, gom đủ SpConLai, readDrafts 29 file test JS xanh, không sót Loại) đều ổn. Chờ user quyết.

