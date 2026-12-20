# Bảng tiến độ theo nhiều tiến trình

- **Ngày:** 2026-12-19
- **Trạng thái:** đang làm
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

User đang chạy **Gắn video**, Số tiến trình = 2, chia đều, tài khoản `hoangdh200392:muinx2`. Lượt mở lúc 12:20. Đến 13:53 cửa sổ chính vẫn đang đếm SP shop-by-shop (Brave báo `Đang kiểm SP đã có video chưa: 378/469…` trên shop telerena). User báo:

> click nút Tiến độ thì giờ không mở được, cứ báo đang mở list shop, bảng tiến độ cũng phải thay đổi theo nhiều process chứ? và báo xong bao nhiêu / bao nhiêu cần gắn video

Phiên chính đã mở cửa sổ Suite lúc 13:53. Nút **Tiến độ** có trên ribbon. Cửa sổ **Tiến độ — Gắn video** mở được, nhưng thân cửa sổ chỉ còn đúng một câu `Đang mở list shop…`, không có lưới shop. Ô Trạng thái ribbon đứng ở `[Cửa sổ xem] extension: đọc bảng shop: 55 shop qua 4 trang.` Log Product Man vẫn chạy các dòng kiểm SP. Nhật ký `xem-lane-2026-12-19.log` dừng ở `12:20:41 Đang đếm SP cần gắn video`.

Nguyên nhân đã thấy trên code (không phải đoán):

- `ChayNhieuTienTrinhAsync` gọi `BatDauBangTienDo(..., BangTienDoVong.CauDangMoListShop)` rồi vào `ChuanBiThatAsync`.
- Với Gắn video, `ChuanBiThatAsync` đọc shop rồi đếm SP **từng shop một** trên cửa sổ chính. Trong cả vòng đếm **không** gọi `GanDanhSachTienDo`. Với Đồng bộ / Xoá bản nháp cũng vậy: nạp lưới chỉ xảy ra **sau** khi `ChuanBiThatAsync` trả về (`XemLaneHost.TienTrinh.cs` khoảng dòng 151–154). Chỉ nhánh Auto Upload nạp lưới ngay trong lúc chuẩn bị.
- `DemSpGanVideoMotShopAsync` không gắn `SellerAppTienDo`, nên nhịp `Đang kiểm SP đã có video chưa: i/n` không lên bảng và không lên ribbon.
- Ribbon nhận `TrangThaiDoi` của làn Xem qua `NhanTrangThaiLanXem`, nên câu cuối lúc đọc shop bị giữ nguyên suốt bước đếm.
- Plan cũ `plans/2026-12-19-so-tien-trinh-auto.md` mục 3.7 đã yêu cầu ribbon `3 tiến trình · gắn 120/500 SP` và nhiều shop `DangLam`. `DanhDauDangLam(..., nhieuShopDangLam: true)` đã có. Nhưng với Gắn video nhiều tiến trình, `GhiKetQuaTienDo` cho từng shop chỉ chạy **sau** `HangDoiTienTrinh.ChayAsync` (khi mọi SP của shop đã xong). Trong lúc worker đang gắn, tóm tắt dòng shop không có `xong/cần gắn`. Cửa sổ Tiến độ (`TienDoTuDongViewModel.TaoDongDau`) chỉ đếm shop, không có số SP.
- `MoCuaSoTienDo` dùng `Show` + `Activate`. Cửa sổ Brave đang mở dễ che cửa sổ tiến độ; bấm lại phải đưa cửa sổ lên trước.

Mục tiêu: bấm **Tiến độ** luôn mở hoặc đưa cửa sổ lên trước. Ngay khi đã đọc xong danh sách shop, bảng hiện lưới shop và thôi câu `Đang mở list shop…`. Lượt nhiều tiến trình hiện đúng số tiến trình đang làm. Gắn video hiện **đã gắn / cần gắn** cả lượt và từng shop.

Luật chia việc giữ nguyên plan cũ: Gắn video chia SP; Đồng bộ / Xoá bản nháp / Auto Upload chia shop; N = 1 đi đường cũ; không commit.

## 2. Phạm vi

- **Làm:**
  - Nút Tiến độ mở được và đưa cửa sổ lên trước, kể cả khi Brave đang che.
  - Nạp lưới shop ngay sau khi đọc xong danh sách, trước bước đếm SP.
  - Cập nhật bảng và ribbon trong lúc đếm SP từng shop.
  - Bảng nhiều tiến trình: nhiều shop `DangLam`, cột hoặc tóm tắt cho biết tiến trình nào đang làm shop nào.
  - Gắn video: câu đầu cửa sổ và tóm tắt từng shop có `đã gắn / cần gắn`.
  - Việc chia shop: câu đầu có `N tiến trình · xong A/B shop`.
  - Test host giả + test cửa sổ / hàm thuần. Không Brave thật.
- **Không làm:**
  - Không đổi cách chia SP / chia shop, hồ sơ worker, cổng, giao lại khi lỗi.
  - Không cho bước đếm SP chạy song song trên N cửa sổ. Đếm vẫn một cửa sổ chính, tuần tự; chỉ phải hiện tiến độ trong lúc đếm.
  - Không thêm nút Hiển thị bản nháp.
  - Không commit, không push, không deploy, không tự publish đè bản user đang chạy. User đang có lượt Gắn video dở; không giết process `ShopeeSuite` / Brave.
  - Không chạy Brave thật trong test.

## 3. Các bước thực hiện

### 3.1. Nút Tiến độ

File: `app/Shopee.App/ViewModels/ShellViewModel.cs` (`MoCuaSoTienDo`), `TienDoTuDongWindow`.

- Bấm khi cửa sổ chưa mở: `Show`, rồi đưa lên trước (`Activate`, nếu cần `Topmost` một nhịp rồi tắt để không kẹt luôn trên cùng).
- Bấm khi cửa sổ đã mở: bỏ minimize, `CapNhat` bản mới nhất, đưa lên trước. Không mở cửa sổ thứ hai.
- Cửa sổ không `ShowDialog`. Ribbon vẫn bấm được Dừng.
- Nếu `BanTienDo` đã có lưới shop thì cửa sổ phải hiện lưới ngay lúc mở, không giữ câu cũ.

### 3.2. Nạp lưới ngay sau khi đọc shop

File: `XemLaneHost.TienTrinh.cs` (`ChuanBiThatAsync` và `ChayNhieuTienTrinhAsync`).

- Sau khi có `shopHienCo` / danh sách sẽ chạy: gọi `GanDanhSachTienDo` ngay, cho cả Gắn video, Đồng bộ, Xoá bản nháp, Auto Upload. Đổi câu bảng khỏi `Đang mở list shop…`.
- Gắn video: câu lúc bắt đầu đếm kiểu `Đang đếm SP cần gắn video…`. Shop đã chạy từ lượt trước vẫn `DaChayTruoc`.
- Việc chia shop: sau khi nạp lưới, câu kiểu `N tiến trình · đang chạy`.
- Đường N = 1 (`ChayQuanLySpAsync`) giữ hành vi cũ: vẫn được nạp lưới khi `chonShop` chạy như hôm nay. Không làm đường cũ đứng ở `Đang mở list shop…` sau khi đã có danh sách — nếu đường cũ đã nạp trong `chonShop` thì không đụng.

### 3.3. Tiến độ lúc đếm SP

File: `OrdersBridgeSession.TienTrinh.cs` (`DemSpGanVideoMotShopAsync`), `XemLaneHost.TienTrinh.cs`.

- Trong lúc đếm một shop: gắn `SellerAppTienDo` để nhận câu extension (`Đang kiểm SP đã có video chưa: i/n…` và các câu tiến độ videoList khác). Hết shop thì gỡ callback, không để dính sang lệnh sau.
- Mỗi shop bắt đầu đếm: dòng shop đó `DangLam`, tóm tắt câu đang đếm. Các shop khác giữ `ChuaToi` / `DaChayTruoc`. Đếm là một cửa sổ nên chỉ một shop `DangLam` ở pha này.
- Đếm xong một shop: ghi tóm tắt `cần gắn K SP` (K = 0 thì `không còn SP cần gắn`). Dòng về `ChuaToi` nếu còn chờ worker, hoặc `Xong` nếu K = 0 và shop đó không còn việc gắn trong lượt này. Không ghi vòng `tu-dong-vong.json` chỉ vì đếm xong.
- Câu đầu bảng và ribbon trong lúc đếm: `đếm shop i/n · <tên shop> · <câu extension nếu có>`. Không để ribbon đứng ở `đọc bảng shop: 55 shop`.
- Log Product Man: mỗi shop bắt đầu / đếm xong một dòng ngắn. Nhịp `i/n` của extension không cần vào log từng SP.

### 3.4. Bảng lúc nhiều tiến trình đang chạy

File: `BangTienDoVong.cs`, `MoShopContracts.cs` (`DongTienDoShop` / `TienDoVongTuDong` nếu cần thêm số), `XemLaneHost.TienTrinh.cs`, `TienDoTuDongViewModel.cs`, `TienDoTuDongWindow.xaml`.

Gắn video sau khi đếm xong, tổng cần gắn T đã biết:

- Câu đầu cửa sổ: `N tiến trình · gắn xong A/T SP` (A tăng khi một SP hoặc một nhóm SP được ghi nhận xong trên worker). Có K thì thêm `, K SP / tiến trình`; K trống thì `chia đều`.
- Từng shop: tóm tắt `gắn a/k SP`. Shop đang có worker: `DangLam`, ghi số tiến trình (slot). Một shop có thể được nhiều tiến trình cùng gắn các SP khác nhau: vẫn một dòng shop, tóm tắt nêu các slot đang làm, ví dụ `tiến trình 1, 2 · gắn 12/80 SP`.
- Cập nhật tóm tắt shop **trong lúc** worker chạy, không đợi cả hàng đợi xong mới `GhiKetQuaTienDo`. Shop chỉ `Xong` khi mọi SP cần gắn của shop đó trong lượt này đã xong hoặc bỏ vì đã có video — cùng luật plan cũ. Shop lỗi còn SP chưa xong: `Loi` hoặc giữ `DangLam` nếu đang giao lại; tóm tắt nói đã gắn được bao nhiêu.
- `N = 1` đường cũ: không bắt buộc thêm cột tiến trình. Câu đầu vẫn được thêm `gắn xong A/T SP` nếu đường cũ đã biết các số đó mà không đổi vòng shop. Nếu đường cũ chưa có T lúc bắt đầu thì giữ câu từng shop như hôm nay.

Đồng bộ / Xoá bản nháp / Auto Upload với N > 1:

- Câu đầu: `N tiến trình · xong A/B shop`.
- Nhiều dòng `DangLam` cùng lúc, mỗi dòng ghi tiến trình đang làm shop đó.
- Ô SP / tiến trình không hiện trên bảng của các việc này.

Cửa sổ: giữ các cột `#`, `Tên shop`, `Trạng thái`, `Tóm tắt`. Được thêm cột `Tiến trình` khi lượt có N > 1; N = 1 cột đó trống hoặc ẩn. `TaoDongDau` lấy câu host đã dựng, không tự bịa số SP.

`DanhDauDangLam` mặc định vẫn một shop đang làm, để test cũ xanh. Lượt nhiều tiến trình truyền cờ nhiều shop như hiện nay.

### 3.5. Test

Chạy tuần tự, không song song.

- `tests/Shopee.ProductMan.XemLane.Tests`:
  - Host giả Gắn video N = 2: sau khi chuẩn bị trả danh sách shop, bản `TienDoVongDoi` đã có lưới, câu khác `Đang mở list shop…`, **trước** khi worker giả được gọi.
  - Trong lúc thân chuẩn bị giả đang “đếm” shop 1, dòng shop 1 `DangLam`, tóm tắt có đang đếm; shop 2 vẫn `ChuaToi`.
  - Đếm xong shop 1 với 5 SP: tóm tắt có `5`.
  - Hai worker giả cùng lúc trên hai shop: hai dòng `DangLam`. Câu đầu có `2 tiến trình` và `gắn xong A/T SP` sau khi một phần SP xong.
  - Đồng bộ N = 3: câu đầu có `3 tiến trình` và số shop xong; không quá 3 dòng `DangLam`.
  - N = 1 Gắn video: không vào đường worker; test cũ `TienDoVongTests` còn xanh.
- `tests/Shopee.Suite.Tests --filter RibbonTuDongTests`:
  - `TaoDongDau` khi chưa có dòng vẫn trả câu host.
  - Có lưới + câu `2 tiến trình · gắn xong 3/10 SP` thì dòng đầu chứa đúng các số đó.
  - Test nút Tiến độ cũ còn xanh.
- Hồi quy: `dotnet test tests/Shopee.ProductMan.XemLane.Tests`, rồi `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests`. Nếu sửa `OrdersBridgeSession.TienTrinh.cs` thì thêm `dotnet test tests/XuLyDonShopee.Tests --filter` các test cầu nối / videoList đang có, hoặc cả project nếu filter không đủ. Build `dotnet build ShopeeTools.sln` trước test.

Ghi số pass/fail vào mục báo cáo cuối plan này.

## 4. Tiêu chí nghiệm thu

- [ ] Đang chạy Gắn video nhiều tiến trình, đã đọc xong shop: bấm **Tiến độ** mở cửa sổ (hoặc đưa cửa sổ đang mở lên trước). Thân cửa sổ không còn đứng ở mỗi câu `Đang mở list shop…`.
- [ ] Lúc đang đếm SP: lưới có shop; shop đang đếm là `Đang làm`; ribbon không đứng ở `đọc bảng shop`.
- [ ] Đếm xong một shop: dòng shop đó hiện số SP cần gắn.
- [ ] Worker đang gắn: câu đầu có `đã gắn / cần gắn` của cả lượt; dòng shop có `gắn a/k SP`; nhiều shop `Đang làm` khi nhiều tiến trình cùng chạy; thấy tiến trình nào đang làm shop nào.
- [ ] Đồng bộ / Xoá bản nháp / Auto Upload N > 1: bảng hiện nhiều shop đang làm và `xong A/B shop`.
- [ ] N = 1: nút Tiến độ và bảng đường cũ không mất lưới shop sau khi đã đọc danh sách.
- [ ] Test mục 3.5 xanh. Không commit. Không tắt app user đang chạy.

## 5. Rủi ro & lưu ý

- User đang chạy lượt thật. Sửa code và test trên bản Debug; không publish đè `publish\ShopeeSuite` khi `ShopeeSuite.exe` còn mở.
- `GanDanhSachTienDo` thoát sớm nếu `_banTienDo` chưa `DangChay`. Phải `BatDauBangTienDo` trước khi nạp lưới.
- Đếm SP một shop có hàng trăm SP, mất vài phút. Bảng phải đổi theo từng shop và theo nhịp extension, không đợi đếm hết 52 shop.
- `SellerAppTienDo` là một callback trên channel. Đếm xong phải gỡ, không để worker hoặc lệnh sau nhận nhầm.
- Một shop Gắn video có thể bị nhiều worker cùng làm các SP khác nhau. Đừng kéo shop về `ChuaToi` khi worker kia vẫn đang gắn shop đó.
- `DongTienDoShop` đang là record positional. Thêm trường thì để mặc định, để chỗ `new DongTienDoShop(...)` cũ còn biên dịch.
- Không nới `public` chỉ để test.

---

## Báo cáo thực thi (dev điền sau khi xong)

### Đã làm

- Nút **Tiến độ**: `Show` rồi đưa lên trước (`Activate` + `Topmost` một nhịp rồi tắt). Bấm lại: bỏ minimize, `CapNhat` bản mới, đưa lên trước. Không `ShowDialog`, không mở cửa sổ thứ hai. Nếu `BanTienDo` đã có lưới thì cửa sổ hiện lưới ngay.
- Sau khi đọc xong shop: nạp lưới ngay (Gắn video / Đồng bộ / Xoá bản nháp / Auto Upload), câu khỏi `Đang mở list shop…`. Gắn video: `Đang đếm SP cần gắn video…`. Việc chia shop: `N tiến trình · đang chạy`. Shop đã chạy lượt trước vẫn `DaChayTruoc`. N = 1 giữ nạp lưới trong `chonShop` như cũ.
- Lúc đếm SP: gắn `SellerAppTienDo`, hết shop thì gỡ. Một shop `DangLam`, shop khác `ChuaToi` / `DaChayTruoc`. Đếm xong: `cần gắn K SP` hoặc `không còn SP cần gắn` (K = 0 thì `Xong`). Không ghi `tu-dong-vong.json` chỉ vì đếm xong. Câu đầu + ribbon: `đếm shop i/n · tên · câu extension`. Log Product Man mỗi shop một dòng bắt đầu / đếm xong. Lượt nhiều tiến trình không để log `[Cửa sổ xem]` đè ribbon.
- Worker đang chạy: câu đầu Gắn video `N tiến trình · gắn xong A/T SP` (+ `chia đều` hoặc `K SP / tiến trình`). Từng shop `gắn a/k SP`, nhiều dòng `DangLam`, cột **Tiến trình** khi N > 1. Việc chia shop: `N tiến trình · xong A/B shop`. Cập nhật tóm tắt trong lúc worker chạy. `DanhDauDangLam` mặc định vẫn một shop đang làm.
- Luật chia việc plan cũ giữ nguyên. Không đổi N = 1, không commit / publish / giết process user.

### Lệnh đã chạy (tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 226 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests --filter FullyQualifiedName~QuanLySp` | 134 pass, 0 fail |

### Chưa xong

- Không chạy Brave thật, không bấm UI trên `publish\ShopeeSuite\ShopeeSuite.exe` user đang chạy (plan cấm publish đè / giết process).
- Chưa nghiệm thu / phản biện (phiên chính).
- Không commit / push / deploy.

---

## Nghiệm thu

Ngày 2026-12-19. Người chấm tự chạy lệnh tuần tự trên Debug. Không publish, không commit, không tắt `ShopeeSuite.exe` (pid 22100, publish 12:19).

### Số đo tự chạy

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 226 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests --filter FullyQualifiedName~QuanLySp` | 134 pass, 0 fail (`OrdersBridgeSession.TienTrinh.cs` có sửa) |

### Tiêu chí mục 4

| # | Kết quả | Bằng chứng ngắn |
|---|---|---|
| 1 | CHUA VERIFY | UI publish chưa bấm. Code Debug: `MoCuaSoTienDo` `Show` + `DuaLenTruoc`; `ChuanBiThatAsync` gọi `NapLuoiSauDocShop` ngay sau đọc shop. Test host giả `GanVideo_N2_SauChuanBi_...` xanh. |
| 2 | CHUA VERIFY | UI/ribbon lúc đếm SP trên publish chưa xem. Code: `BaoDangDemMotShop` + `SellerAppTienDo`; `[Cửa sổ xem]` không đè ribbon khi `_dangNhieuTienTrinh`. Test `GanVideo_N2_DangDemShop1_...` xanh (gọi helper host, không đi `ChuanBiThatAsync`). |
| 3 | CHUA VERIFY | UI publish chưa xem. Code: `BaoXongDemMotShop` ghi `cần gắn K SP`. Test đếm xong shop 1 tóm tắt chứa `5`. |
| 4 | CHUA VERIFY | UI worker trên publish chưa xem. Code: `BaoTienDoLuot` / `TomTatGanShop` / cột Tiến trình. Test hai worker hai `DangLam` + `gắn xong` xanh; test không khoá chuỗi `gắn a/k SP` trên dòng shop. |
| 5 | CHUA VERIFY | UI Đồng bộ / Xoá nháp / Auto Upload N>1 trên publish chưa xem. Test chỉ `DongBo_N3_...` (câu `3 tiến trình` + `/6 shop`); không bắt buộc ≥2 dòng `DangLam`. Xoá nháp / Auto Upload dùng chung đường chia shop, chưa có test bảng riêng. |
| 6 | CHUA VERIFY | UI N=1 trên publish chưa xem. Code N=1 vẫn `GanDanhSachTienDo` trong `chonShop`. Test `N1_GanVideo_...TienDoVanNapLuoi` + `TienDoVongTests` nằm trong 226 pass. |
| 7 | DAT | Bốn lệnh trên tự chạy xanh. HEAD vẫn `1e43b13`. Publish exe giữ 12:19. Suite user còn chạy. |

### Kết luận nghiệm thu

Phần kiểm được bằng build/test/đọc code Debug: không thấy mục KHONG DAT. Tiêu chí 1–6 trên UI publish: CHUA VERIFY. Chưa phản biện.

---

## Phản biện

Ngày 2026-12-19. Có 2 lỗi chặn: chia đều đánh mọi shop trong phần việc là Đang làm; lúc đếm SP app không nhận nhịp i/n. Còn lỗi nên sửa: ribbon nuốt câu đăng nhập, dòng đã xong dính số tiến trình, lô K làm shop kẹt Đang làm, Auto Upload N>1 hiện shop không chọn. Giao lại dev cùng lượt đổi thứ tự gắn video (`plans/2026-12-19-gan-video-dem-roi-gan.md`).
