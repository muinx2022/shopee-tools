# Gắn video nhiều tiến trình: đếm xong thì cửa sổ đó gắn luôn

- **Ngày:** 2026-12-19
- **Trạng thái:** dừng — bản publish 15:12 đếm 1 shop mất 13 phút, đếm hết 57 shop trước khi gắn là không dùng được. User chọn đếm–chia–gắn theo từng shop: `plans/2026-12-19-gan-video-tung-shop.md`.
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

User chạy Gắn video với Số tiến trình = 2. Một cửa sổ vào từng shop, kiểm SP đã có video chưa, thoát về list shop, rồi vào shop khác đếm tiếp. Đến 14:09 lượt gặp HTTP 403, cầu nối đứt. Hai cửa sổ gắn video chưa mở.

Phiên chính hiểu sai và viết `plans/2026-12-19-gan-video-khong-dem-truoc.md` (bỏ bước đếm, chia theo shop). User sửa lại, luật này thay plan đó:

> không phải chỉ process là 2, cách đúng sẽ là mở 1 cửa số, đếm sp xong, cửa sổ đó bắt đầu chạy gắn video, vs process là bao nhiêu thì chia ra cho các process, khi process đầu bắt đầu gắn video thì các process sau bắt đầu được khởi động để thực hiện các sp được giao

Luật đã chốt, áp cho mọi N > 1 hoặc ô SP có số. Không chỉ N = 2.

1. Mở **một** cửa sổ. Đọc list shop. Đếm SP cần gắn trên các shop còn trong vòng, như bước đếm hiện tại (`videoList`, không gắn trong lúc đếm).
2. Đếm xong: chia SP cho N tiến trình. Ô SP trống = chia đều. Ô SP có số K = lô tối đa K SP, không trộn hai shop trong một lô. Giữ `ChiaDeuSp` / `CatLoSp`.
3. **Cửa sổ vừa đếm** bắt đầu gắn phần của tiến trình 1. Không đóng cửa sổ đó rồi mở lại một cửa sổ khác cho tiến trình 1, trừ khi bắt buộc để chép hồ sơ (xem mục 3.2).
4. Khi tiến trình 1 **đã bắt đầu gắn video**, mới khởi động tiến trình 2…N. Mỗi tiến trình sau làm các SP đã giao cho nó.
5. Một tiến trình lỗi: SP chưa xong được giao lại, tiến trình khác làm tiếp. Phần đã xong không làm lại.
6. N = 1 và ô SP trống: đường một cửa sổ cũ, không đếm trước, không mở thêm cửa sổ.

Bảng tiến độ: phản biện `plans/2026-12-19-tien-do-nhieu-tien-trinh.md` còn lỗi chặn và lỗi nên sửa. Sửa cùng lượt này, vì cùng đụng `XemLaneHost.TienTrinh.cs`.

## 2. Phạm vi

- **Làm:**
  - Đổi thứ tự sau khi đếm: cửa sổ đếm thành tiến trình 1 và gắn ngay; tiến trình 2…N chỉ mở khi tiến trình 1 đã bắt đầu gắn.
  - Giữ đếm trước, giữ chia SP.
  - Sửa bảng tiến độ theo mục 3.4.
  - Test host giả + test chia việc nếu đụng. Không Brave thật.
- **Không làm:**
  - Không bỏ bước đếm. Không đổi Gắn video sang chia theo shop.
  - Không đổi Đồng bộ / Xoá bản nháp / Auto Upload, trừ lỗi bảng Auto Upload N > 1 hiện cả shop không chọn.
  - Không commit, không push, không deploy.
  - Không publish đè `publish\ShopeeSuite` khi `ShopeeSuite.exe` còn mở. Không giết Suite / Brave của user.
  - Không xoá plan cũ. Đánh dấu plan `2026-12-19-gan-video-khong-dem-truoc.md` là dừng, luật sai.

## 3. Các bước thực hiện

### 3.1. Sau khi đếm

File chính: `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`.

Hiện tại sau `ChuanBiThatAsync` (đã đếm xong), code gọi `DongCuaSoHoSoXem()`, chờ Brave thoát, `ChepHoSoChoWorker` cho cả N slot, rồi mới chạy hàng đợi. Đổi thành:

- Đếm xong, T = 0: kết thúc như cũ, không mở thêm cửa sổ.
- Chia việc như cũ.
- Tiến trình 1 gắn trên phiên cửa sổ vừa đếm (làn Xem, cổng 47822, hồ sơ `profiles/xem/…`). Lệnh gắn mang `itemIds` của phần / lô được giao, cùng luật worker hiện tại.
- Chỉ khi tiến trình 1 đã gửi lệnh gắn và extension đã nhận (hoặc đã vào shop và bắt đầu gắn — chọn mốc quan sát được, ghi vào báo cáo): mới chép hồ sơ và mở tiến trình 2…N.
- Tiến trình 2…N vẫn hồ sơ `profiles/xem-viec/<slot>/…`, cổng 47831+. Không dùng chung hồ sơ với cửa sổ đang gắn.
- Hết phần của mình thì nhận việc kế trong hàng, cùng luật giao lại hiện tại.
- Dừng: đóng cửa sổ đếm/tiến trình 1 và mọi worker.

Test host giả, không Brave:

- N = 2: thân đếm giả xong thì tiến trình 1 được giao việc **trước** khi có lần tạo phiên worker. `SoLanTaoPhienWorker` lúc đó = 0.
- Tiến trình 1 báo đã bắt đầu gắn thì mới tạo phiên tiến trình 2.
- N = 1, K trống: không vào đường này, không đếm trước.

### 3.2. Chép hồ sơ khi cửa sổ đếm còn mở

Plan cũ cấm chép hồ sơ khi Brave còn mở vì hỏng cookie.

- Ưu tiên: chép hồ sơ cho slot 2…N **trước** khi mở cửa sổ đếm, ngay sau lần đăng nhập còn cookie trên đĩa và Brave xem chưa mở; hoặc chép từ hồ sơ đã đóng. Không chép file đang bị Brave khoá.
- Nếu không chép an toàn khi cửa sổ đếm còn mở: được đóng cửa sổ đó **sau khi đếm xong**, chép hồ sơ, mở lại **đúng một** cửa sổ làn Xem làm tiến trình 1, tiến trình 1 bắt đầu gắn, rồi mới mở tiến trình 2…N. Báo cáo phải ghi đã chọn cách nào và vì sao.
- Không mở N worker trước khi tiến trình 1 bắt đầu gắn.

### 3.3. Chia việc

Giữ luật plan `2026-12-19-so-tien-trinh-auto.md` mục 3.2. Ví dụ 500 SP, 3 tiến trình, ô SP trống → 167, 167, 166. Có K = 50 → lô tối đa 50, tối đa N lô cùng lúc sau khi tiến trình 1 đã bắt đầu.

### 3.4. Bảng tiến độ — sửa theo phản biện

Làm hết các mục sau. Mỗi mục có test.

1. **Chặn.** `BaoBatDauViecTienTrinh` không được đánh mọi shop trong phần chia đều là `DangLam`. Chỉ đánh `DangLam` và gắn số tiến trình khi tiến trình đó thật sự vào shop (nhịp mở shop / bắt đầu gắn shop đó). Shop xong hoặc tiến trình rời shop thì gỡ số tiến trình ngay, không đợi hết cả phần.
2. **Chặn.** Lúc đếm, bảng và ribbon phải nhận nhịp `Đang kiểm SP đã có video chưa: i/n…`. Hiện `flow-seller-app.js` với `videoList` chỉ gửi `Đang đếm SP cần gắn video…` rồi chờ một câu trả lời. Phải chuyển nhịp `i/n` từ trang về app (`sellerAppTienDo` hoặc hỏi trạng thái như lúc gắn video). Sửa extension thì chạy lại `node --test` file test đụng tới, tuần tự. Hai file `sync-core.js` chỉ sửa khi bắt buộc và phải trùng byte.
3. Lượt nhiều tiến trình không được nuốt câu đăng nhập / OTP / captcha trên ribbon trong lúc cửa sổ chính còn đang vào list shop. Chỉ chặn câu `[Cửa sổ xem]` đè ribbon sau khi đã nạp lưới và đã có câu tiến độ của lượt.
4. `CapNhatTomTat` không ghi đè dòng đã `Xong` / `Loi` / `TuChoi` / `DaChayTruoc`. Dòng đã xong không giữ số tiến trình cũ.
5. Lô K xong mà shop còn SP ở lô sau: dòng shop không kẹt `DangLam` nếu không còn tiến trình nào đang làm shop đó.
6. Auto Upload N > 1: lưới chỉ gồm shop đã chọn, cùng tập với `xong A/B shop`.
7. Shop đang được giao lại: dòng về `DangLam` và hiện tiến trình đang làm lại, không đứng `Loi`.
8. Dừng giữa lúc đếm: dòng `ChuaToi` không giữ tóm tắt `Đang đếm…`.

Test bổ sung:

- Chia đều, mỗi phần nhiều shop: lúc tiến trình 1 mới vào shop đầu, chỉ shop đó `DangLam`, không phải mọi shop trong phần.
- Đường đếm thật gọi nạp lưới trước vòng đếm: test không chỉ gọi helper. Thân chuẩn bị giả phải đi qua cùng thứ tự, hoặc test khoá thứ tự trong `ChuanBiThatAsync`.
- Đồng bộ N = 3: có lúc ít nhất 2 dòng `DangLam` cùng lúc, và không quá 3.

### 3.5. Test chạy

Tuần tự, không song song:

1. `dotnet build ShopeeTools.sln`
2. `dotnet test tests/Shopee.ProductMan.XemLane.Tests`
3. `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests`
4. Nếu sửa Core hoặc extension: test project / `node --test` tương ứng.

Ghi số pass/fail vào báo cáo cuối plan này.

## 4. Tiêu chí nghiệm thu

- [ ] Gắn video N > 1: một cửa sổ đếm SP hết các shop còn trong vòng. Trong lúc đếm không mở thêm cửa sổ gắn.
- [ ] Đếm xong: cửa sổ đó bắt đầu gắn phần của tiến trình 1. Không đóng nó để mở N worker cùng lúc trước khi gắn.
- [ ] Tiến trình 2…N chỉ khởi động sau khi tiến trình 1 đã bắt đầu gắn. Mỗi tiến trình làm SP đã giao.
- [ ] Ô SP trống: chia đều. Có K: lô tối đa K, không trộn shop.
- [ ] N = 1, ô SP trống: một cửa sổ, gắn như cũ, không đếm trước.
- [ ] Bảng: chỉ shop đang được làm mới `DangLam`; lúc đếm có nhịp i/n; dòng đã xong không dính số tiến trình.
- [ ] Test mục 3.5 xanh. Không commit. Không tắt app user đang chạy.

## 5. Rủi ro & lưu ý

- Chép hồ sơ khi Brave còn mở làm hỏng cookie. Ưu tiên chép trước khi mở cửa sổ đếm, hoặc đóng–chép–mở lại đúng một cửa sổ tiến trình 1.
- Hai cửa sổ không dùng chung `--user-data-dir`. Tiến trình 1 giữ hồ sơ xem; tiến trình sau dùng `profiles/xem-viec/`.
- Mở tiến trình 2 trước khi tiến trình 1 bắt đầu gắn là sai luật user vừa chốt.
- Plan `2026-12-19-gan-video-khong-dem-truoc.md` không còn hiệu lực.
- User đang chạy bản publish cũ. Chỉ sửa Debug.

---

## Lượt sửa 1 (sau nghiệm thu + phản biện)

Tiêu chí 3 KHÔNG ĐẠT. `ChayViecWorkerThatAsync` gọi `BaoTienTrinh1DaBatDauGan()` trên mọi nhịp tiến độ của slot 1. Nhịp đầu của Core là `Đang mở shop...`, phát trước khi mở Chi tiết, xác minh shop và gửi lệnh `sellerApp` video. Tiến trình 2 vì thế có thể mở khi tiến trình 1 chưa bắt đầu gắn.

Sửa bắt buộc:

1. Chỉ mở cổng tiến trình 2…N sau khi lệnh gắn video của tiến trình 1 đã được gửi, hoặc sau khi extension báo đã nhận lệnh. Không mở cổng ở `Đang mở shop...` hay `Thử lại — đang mở shop...`. Không lọc bằng cách so chữ nếu có mốc chắc hơn: callback riêng từ Core ngay sau `SendAsync` lệnh video, hoặc sau gói extension báo nhận.
2. Tiến trình 1 lỗi hoặc dừng cả lượt **trước** khi gửi lệnh gắn: không thả cổng như thể đã bắt đầu gắn. Dừng cả lượt thì huỷ hàng, không để slot 2 kịp dựng phiên. Nếu tiến trình 1 lỗi trước khi gắn và việc được giao lại, tiến trình nhận việc đó phải gửi lệnh gắn rồi mới mở các tiến trình còn lại.
3. Test khoá mốc này trên đường có nhịp `Đang mở shop...` thật hoặc giả đúng thứ tự Core: sau nhịp đó, `SoLanTaoPhienWorker` vẫn 0; sau khi lệnh gắn đã gửi thì mới được tạo phiên sau. Sửa test `GanVideo_N2_DemXong_TienTrinh1GiaoTruoc_ChuaTaoPhienWorker` cho hết chập chờn: slot 1 không được lấy phần của slot 2 trước khi slot 2 vào; assert không chạy lại trong thân giả.
4. Cửa sổ tiến trình 1 mở lại sau khi chép hồ sơ: câu đăng nhập / OTP / captcha vẫn lên ribbon.
5. Chép hồ sơ lỗi: tiến trình 1 vẫn gắn; không làm cả lượt thành lỗi và mất công đếm. Ghi rõ nếu giảm số tiến trình.
6. `ChoBraveThoatAsync` phải thật sự chờ Brave hồ sơ xem thoát trước khi chép, không trả về ngay vì `_xemCuaSo` đã null.

Chạy lại tuần tự các lệnh mục 3.5. Không commit. Không tắt app user.

## Lượt sửa 2

Phản biện lượt 1: không còn lỗi mốc `Đang mở shop...`. Còn một lỗi đúng, giao lại dev.

`PhienWorker` khi worker chết gọi `ChepHoSoXem.Chep` nếu `!CuaSoHoSoXemDangMo`. `CuaSoHoSoXemDangMo` đọc `_xemCuaSo`, mà `_xemCuaSo` chỉ được gán trong `finally` của `MoTrenHoSoXemAsync`, sau khi thân tiến trình 1 đã xong. Suốt lúc tiến trình 1 đang gắn, `_xemCuaSo` vẫn null dù Brave đang giữ `profiles/xem`. Worker mở lại có thể chép hồ sơ xem khi Brave tiến trình 1 còn chạy, làm hỏng cookie.

Sửa:

1. Không chép hồ sơ xem khi tiến trình 1 còn sống. Điều kiện phải đúng trong lúc thân `MoTrenHoSoXemAsync` đang chạy: `_phienTienTrinh1`, handle Brave của phiên đó, hoặc khoá hồ sơ `lockfile`. Không chỉ dựa vào `CuaSoHoSoXemDangMo`.
2. Nếu không chép được an toàn: không xoá hồ sơ worker đang có rồi chép dở. Giữ bản cũ hoặc báo lỗi worker đó, không nuốt lỗi rồi chạy trên hồ sơ hỏng.
3. Test: tiến trình 1 đang mở (thân chưa xong, `_xemCuaSo` chưa gán), worker chết, lần mở lại không gọi chép từ hồ sơ xem. Có thể dùng chỗ nối test, không Brave thật.

Mốc mở cổng giữ sau `SendAsync` lệnh video, đúng lượt sửa 1. Không bắt buộc đổi sang lúc extension báo nhận.

Chạy lại tuần tự: build solution, XemLane.Tests, RibbonTuDongTests. Không commit. Không tắt app user.

## Báo cáo thực thi (dev điền sau khi xong)

### Đã làm

- Giữ bước đếm `videoList` trên một cửa sổ. Đếm xong, T = 0 thì kết thúc như cũ.
- Chia SP giữ `ChiaDeuSp` / `CatLoSp`. Ô SP trống = chia đều. Có K = lô tối đa K, không trộn shop.
- Đường thật Gắn video nhiều tiến trình: sau khi đếm, đóng cửa sổ đếm (Brave phải thoát mới chép cookie an toàn), chép hồ sơ slot 2…N, mở lại **đúng một** cửa sổ làn Xem (cổng 47822, hồ sơ `profiles/xem/…`) làm tiến trình 1, tiến trình 1 gắn phần được giao (`itemIds`). Tiến trình 2…N chỉ mở khi tiến trình 1 đã có nhịp tiến độ gắn (vào shop / extension báo) — mốc quan sát được. Worker sau dùng `profiles/xem-viec/<slot>/`, cổng 47831+.
- N = 1 và ô SP trống: không vào đường này, không đếm trước.
- Dừng: đóng cửa sổ đếm / tiến trình 1 và mọi worker.
- Bảng tiến độ: sửa các lỗi phản biện mục 3.4.

### Cách chép hồ sơ

Chọn **đóng cửa sổ đếm sau khi đếm xong → chép hồ sơ → mở lại đúng một cửa sổ làn Xem làm tiến trình 1**. Lý do: `ChepHoSoXem` chỉ an toàn khi Brave đã thoát; chép file cookie khi cửa sổ đếm còn mở làm hỏng cookie. Không chép trước lần đăng nhập của lượt này vì cookie trên đĩa có thể cũ. Không mở N worker trước khi tiến trình 1 bắt đầu gắn.

### File đã sửa

- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TuDong.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/BangTienDoVong.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/HangDoiTienTrinh.cs`
- `extensions/shopee-orders/flow-seller-app.js`
- `extensions/shopee-seller-sync/app-drive.js`
- `extensions/shopee-orders/tests/flow-seller-app.test.mjs`
- `extensions/shopee-seller-sync/tests/app-drive.test.mjs`
- `tests/Shopee.ProductMan.XemLane.Tests/TienTrinhHostTests.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/TienDoVongTests.cs`

Không sửa `sync-core.js`. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave của user.

### Lệnh đã chạy (tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 235 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 32 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 60 pass, 0 fail |

### Chưa xong

- Không chạy Brave thật, không bấm UI trên bản publish user đang chạy.
- Chưa nghiệm thu / phản biện (phiên chính).
- Không commit / push / deploy.

---

## Nghiệm thu (2026-12-19)

Người chấm: nghiệm thu. Không sửa code sản phẩm. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave. Không bấm UI bản publish user đang chạy.

### Bảng tiêu chí mục 4

| # | Tiêu chí | Kết quả | Bằng chứng |
|---|---|---|---|
| 1 | Gắn video N > 1: một cửa sổ đếm SP hết các shop còn trong vòng. Trong lúc đếm không mở thêm cửa sổ gắn. | **ĐẠT** (code + test giả). UI Brave thật: **CHƯA VERIFY**. | `ChuanBiThatAsync` mở một `MoTrenHoSoXemAsync`, vòng `DemSpGanVideoMotShopAsync`. Worker chỉ sau khi đếm xong. Test `N1_KTrong_…` không vào đường này. Không chạy Brave. |
| 2 | Đếm xong: cửa sổ đó bắt đầu gắn phần tiến trình 1. Không đóng nó để mở N worker cùng lúc trước khi gắn. | **ĐẠT** theo lối mục 3.2 (đóng–chép–mở lại đúng một cửa sổ Xem). UI: **CHƯA VERIFY**. | Sau đếm, đường thật: `DongCuaSoHoSoXem` → chờ Brave thoát → `ChepHoSoChoWorker(..., slotTu: 2)` → `MoTrenHoSoXemAsync` một cửa sổ làn Xem làm tiến trình 1 (`_phienTienTrinh1`, cổng 47822). Không mở N worker lúc đó. Test host giả bỏ qua đóng/chép/mở lại (`ThanWorkerTienTrinh != null`). |
| 3 | Tiến trình 2…N chỉ khởi động sau khi tiến trình 1 đã bắt đầu gắn. Mỗi tiến trình làm SP đã giao. | **KHÔNG ĐẠT**. | Hàng đợi chờ `_tienTrinh1DaBatDauGan`. Đường thật gọi `BaoTienTrinh1DaBatDauGan` trên **mọi** nhịp `tienDo`. Nhịp đầu của Core là `"Đang mở shop..."` (`OrdersBridgeSession.QuanLySp.cs` ~522), **trước** `MoChiTietShopAsync` và **trước** gửi `sellerApp` video (~749). Tiến trình 2 vì thế được mở khi tiến trình 1 mới bắt đầu mở shop, chưa gửi lệnh gắn. Test `GanVideo_N2_DemXong_TienTrinh1GiaoTruoc_ChuaTaoPhienWorker` chỉ khoá host giả + `ChoBaoGanThuCong`, không khoá mốc đường thật. |
| 4 | Ô SP trống: chia đều. Có K: lô tối đa K, không trộn shop. | **ĐẠT**. | `ChiaDeuSp` / `CatLoSp` còn dùng (`XemLaneHost.TienTrinh.cs` ~214–222). Test `NamTramSp_BaTienTrinh_KTrong_167_167_166`, `NamTramSp_K50_MuoiLo_KhongTronHaiShop`, `ShopCon30_K50_LoDo30`. Lệnh gắn mang `itemIds` phần/lô. |
| 5 | N = 1, ô SP trống: một cửa sổ, gắn như cũ, không đếm trước. | **ĐẠT** (code + test). UI: **CHƯA VERIFY**. | `CanNhieuTienTrinh(Video, 1, null)` = false → `ChayQuanLySpAsync`, không `DemSp`. Test `N1_KTrong_GanVideo_KhongMoWorker_MotPhienLanXem`: `ThanChuanBiTienTrinh` ném nếu vào đường đếm; `SoLanTaoPhienXem = 1`, worker = 0, cổng 47822. |
| 6 | Bảng: chỉ shop đang được làm mới `DangLam`; lúc đếm có nhịp i/n; dòng đã xong không dính số tiến trình. | **ĐẠT** (code + test giả/extension). UI ribbon/bảng lúc chạy thật: **CHƯA VERIFY**. | `BaoBatDauViecTienTrinh` đường thật không đánh mọi shop chia đều. Test chia đều 4 shop: chỉ `shop.1` `DangLam`. Extension `videoList` hỏi `videoListStatus`, gửi `sellerAppTienDo` i/n; Core `DemSp` chuyển `tienDo`; host `BaoDangDemMotShop` đưa lên bảng + ribbon. `CapNhatTomTat` / `GhiKetQua` gỡ `TienTrinh` dòng đã xong. Auto Upload lưới: `NapLuoiSauDocShop` dùng `shops` đã lọc. |
| 7 | Test mục 3.5 xanh. Không commit. Không tắt app user đang chạy. | **ĐẠT** với các lệnh mục 3.5 / lệnh user bắt buộc. | Số đo bên dưới. Không commit. Không tắt Suite/Brave. UI publish: **CHƯA VERIFY**. |

### Số đo tự chạy (tuần tự, Debug)

| Lệnh | Kết quả nghiệm thu |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 235 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 32 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 60 pass, 0 fail |
| Thêm vì Core bị đụng (`OrdersBridgeSession.TienTrinh.cs`, `QuanLySp.cs`): `dotnet test tests/XuLyDonShopee.Tests` | Lần 1: 2729 pass, 1 fail (`RutNganHan_KhongBaoGioNOI_ChangVonNganGiuHanGoc`, 6.1s). Chạy lại đúng bài đó: 1 pass. Coi là chập chờn thời gian, không phải lỗi gắn video. |

### Thứ tự đếm → gắn (đường thật)

1. Một cửa sổ Xem đếm `videoList` hết shop còn trong vòng.
2. Đếm xong: đóng cửa sổ đếm, chờ Brave thoát, chép hồ sơ slot 2…N (đúng lối 3.2, báo cáo dev).
3. Mở lại đúng một cửa sổ làn Xem làm tiến trình 1; slot 1 dùng `_phienTienTrinh1`, hồ sơ `profiles/xem/`.
4. Hàng đợi: slot 2…N chờ `_tienTrinh1DaBatDauGan`.
5. **Lệch:** mốc mở khoá là nhịp tiến độ đầu `"Đang mở shop..."`, chưa phải lúc tiến trình 1 gửi lệnh gắn / extension nhận / đã vào shop và bắt đầu gắn.

Worker sau: `profiles/xem-viec/<slot>/`, cổng 47831+. `ChiaDeuSp` / `CatLoSp` giữ. N = 1 K trống không đếm trước.

### Lỗi / lệch plan

- **Chặn mục 4 tiêu chí 3 / luật user:** tiến trình 2 có thể mở trước khi tiến trình 1 bắt đầu gắn. Mốc `"Đang mở shop..."` sớm hơn cả hai lựa chọn mục 3.1.
- Test mới khoá thứ tự trên host giả (`ChoBaoGanThuCong`), không khoá đường thật và không khoá mốc `"Đang mở shop..."`.
- `ChuanBiThatAsync_NapLuoiTruocVongDem` chỉ quét chữ nguồn nạp lưới trước đếm.
- Test lô K `GanVideo_N2_LoK_XongLo_ShopConSp_KhongKetDangLam` không khẳng định dòng hết `DangLam` giữa hai lô; chỉ khẳng định cuối lượt `Xong` và `TienTrinh` rỗng. Code `BaoRoiMotShopTienTrinh` / `BaoRoiSlotTienTrinh` có trả shop về chờ khi hết slot.
- Mục 3.4.3 (không nuốt đăng nhập / OTP / captcha lúc vào list shop): code `XemLaneHost.cs` ~480 còn hiện `[Cửa sổ xem]` khi chưa nạp lưới. Không thấy test riêng trong `TienTrinhHostTests` / `RibbonTuDongTests`.
- Báo cáo dev không liệt kê file Core, nhưng đếm i/n đi qua `OrdersBridgeSession.TienTrinh.cs`.
- Không có test Core cho `DemSpGanVideoMotShopAsync` + callback i/n.
- UI bản publish user đang chạy: không bấm, **CHƯA VERIFY**.

### Kết luận

Còn **KHÔNG ĐẠT** (tiêu chí 3: tiến trình 2 mở khi tiến trình 1 mới `"Đang mở shop..."`, chưa bắt đầu gắn). Các tiêu chí còn lại đạt trên code/test tự chạy; UI Brave/publish vẫn **CHƯA VERIFY**.

---

## Báo cáo thực thi — Lượt sửa 1 (dev)

### Đã làm

Mốc mở cổng tiến trình 2…N: Core gọi `khiDaGuiLenhGanVideo` **ngay sau** `SendAsync` lệnh `sellerApp` video. Host không còn mở cổng trên nhịp `Đang mở shop...` / mọi nhịp tiến độ.

- Tiến trình 1 lỗi hoặc dừng cả lượt trước khi gửi lệnh gắn: không thả cổng. Dừng thì huỷ hàng; slot 2…N thoát lúc còn chờ, không dựng phiên. Giao lại: tiến trình nhận việc phải gửi lệnh gắn rồi mới mở các tiến trình còn lại. Slot 1 xong hết việc mà chưa gửi lệnh: hàng đợi huỷ slot sau.
- Cửa sổ tiến trình 1 mở lại sau chép hồ sơ: câu đăng nhập / OTP / captcha vẫn lên ribbon.
- Chép hồ sơ lỗi hoặc Brave xem chưa thoát: tiến trình 1 vẫn gắn; giảm số tiến trình và ghi log. Không làm cả lượt thành lỗi.
- `ChoBraveThoatAsync` chờ handle đã lưu và khoá Chromium của hồ sơ xem (`SingletonLock` / `lockfile`); không trả về ngay vì `_xemCuaSo` đã null.

Giữ luật: đếm trước, chia SP, tiến trình 1 gắn, rồi mới mở 2…N. N = 1 và ô SP trống không đổi.

### Mốc mở cổng mới

Callback Core `khiDaGuiLenhGanVideo` sau `SendAsync` lệnh video. Không lọc bằng so chữ nhịp tiến độ.

### File đã sửa

- `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.QuanLySp.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/HangDoiTienTrinh.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/TienTrinhHostTests.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/HangDoiTienTrinhTests.cs`
- `tests/XuLyDonShopee.Tests/QuanLySpRigTests.cs`

Không sửa extension. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave. Không publish đè khi Suite đang chạy.

### Test mới / sửa

- Sửa `GanVideo_N2_DemXong_TienTrinh1GiaoTruoc_ChuaTaoPhienWorker`: slot 1 giữ việc đến khi slot 2 vào; assert ngoài thân giả.
- `GanVideo_N2_DuongThat_DangMoShop_ChuaTaoPhienWorker_SauGuiLenhMoiMo`
- `GanVideo_N2_TienTrinh1LoiTruocGan_KhongMoSlot2_GiaoLaiGuiLenhRoiMoiMo`
- `GanVideo_N2_DungTruocKhiGuiLenh_KhongTaoPhienWorker`
- `GanVideo_N2_MoLaiCuaSoTienTrinh1_OtpVanLenRibbon`
- `GanVideo_N2_ChepHoSoLoi_TienTrinh1VanGan_GiamSoTienTrinh`
- `ChoBraveThoat_KhongTraNgayKhiCuaSoDaNull_ConKhoaHoacHandle`
- `DuongThat_KhongMoCongONhipTienDo`
- `ChoSlotSau_Slot1XongMaChuaMoCong_Slot2KhongLam`
- Core: `Video_KhiDaGuiLenh_SauDangMoShop_VaSauSendAsync`

### Lệnh đã chạy (tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 243 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests` (Core bị đụng) | 2731 pass, 0 fail |

Lần chạy XemLane đầu: 241 pass, 2 fail (quét nguồn cửa sổ 400 ký tự dính callback; bài chép hồ sơ lỗi vì `%TEMP%\profiles\xem` còn sót). Đã sửa test, chạy lại 243 pass, 0 fail.

### Chưa xong

- Không chạy Brave thật, không bấm UI trên bản publish user đang chạy.
- Chưa nghiệm thu / phản biện lượt sửa 1 (phiên chính).
- Không commit / push / deploy.

---

## Nghiệm thu lượt 1 (2026-12-19)

Người chấm: nghiệm thu. Không sửa code sản phẩm. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave. Không bấm UI bản publish user đang chạy.

Chấm lại **mục 4** và **6 điểm mục Lượt sửa 1**. UI publish: **CHƯA VERIFY**.

### Bảng tiêu chí mục 4

| # | Tiêu chí | Kết quả | Bằng chứng |
|---|---|---|---|
| 1 | Gắn video N > 1: một cửa sổ đếm SP hết các shop còn trong vòng. Trong lúc đếm không mở thêm cửa sổ gắn. | **ĐẠT** (code + test giả). UI Brave thật: **CHƯA VERIFY**. | `ChuanBiThatAsync` mở một `MoTrenHoSoXemAsync`, vòng `DemSpGanVideoMotShopAsync`. Worker chỉ sau khi đếm xong. Không chạy Brave. |
| 2 | Đếm xong: cửa sổ đó bắt đầu gắn phần tiến trình 1. Không đóng nó để mở N worker cùng lúc trước khi gắn. | **ĐẠT** theo lối mục 3.2 (đóng–chép–mở lại đúng một cửa sổ Xem). UI: **CHƯA VERIFY**. | Sau đếm: `DongCuaSoHoSoXem` → `ChoBraveThoatAsync` → `ChepHoSoChoWorker(..., slotTu: 2)` → mở lại một cửa sổ làn Xem làm tiến trình 1 (`_phienTienTrinh1`, cổng 47822). Không mở N worker lúc đó. |
| 3 | Tiến trình 2…N chỉ khởi động sau khi tiến trình 1 đã bắt đầu gắn. Mỗi tiến trình làm SP đã giao. | **ĐẠT** (code + test giả/Core). UI: **CHƯA VERIFY**. | Mốc mở cổng: Core `khiDaGuiLenhGanVideo` ngay sau `SendAsync` lệnh `sellerApp` video (`OrdersBridgeSession.QuanLySp.cs` ~753–757). Host `baoTienDo` không còn gọi `BaoTienTrinh1DaBatDauGan`. Test `GanVideo_N2_DuongThat_DangMoShop_ChuaTaoPhienWorker_SauGuiLenhMoiMo`: sau `"Đang mở shop..."` `SoLanTaoPhienWorker = 0`; sau callback gửi lệnh mới mở slot 2. Core `Video_KhiDaGuiLenh_SauDangMoShop_VaSauSendAsync`: callback sau nhịp mở shop, 3 shop / 3 lần gửi. Lệnh gắn mang `itemIds` phần/lô. |
| 4 | Ô SP trống: chia đều. Có K: lô tối đa K, không trộn shop. | **ĐẠT**. | `ChiaDeuSp` / `CatLoSp` còn dùng. Test `NamTramSp_BaTienTrinh_KTrong_167_167_166`, `NamTramSp_K50_MuoiLo_KhongTronHaiShop`, `ShopCon30_K50_LoDo30`. |
| 5 | N = 1, ô SP trống: một cửa sổ, gắn như cũ, không đếm trước. | **ĐẠT** (code + test). UI: **CHƯA VERIFY**. | `CanNhieuTienTrinh(Video, 1, null)` = false. Test `N1_KTrong_GanVideo_KhongMoWorker_MotPhienLanXem`: không vào đường đếm; `SoLanTaoPhienXem = 1`, worker = 0, cổng 47822. |
| 6 | Bảng: chỉ shop đang được làm mới `DangLam`; lúc đếm có nhịp i/n; dòng đã xong không dính số tiến trình. | **ĐẠT** (code + test giả/extension). UI ribbon/bảng lúc chạy thật: **CHƯA VERIFY**. | `BaoBatDauViecTienTrinh` đường thật không đánh mọi shop chia đều. Test chia đều 4 shop: chỉ shop đầu `DangLam`. Extension `videoList` hỏi `videoListStatus`, gửi i/n; host `BaoDangDemMotShop`. `CapNhatTomTat` gỡ `TienTrinh` dòng đã xong. Auto Upload: `AutoUpload_N2_LuoiChiShopDaChon`. |
| 7 | Test mục 3.5 xanh. Không commit. Không tắt app user đang chạy. | **ĐẠT** với các lệnh bắt buộc. | Số đo bên dưới. Không commit. Không tắt Suite/Brave. UI publish: **CHƯA VERIFY**. |

### Bảng 6 điểm Lượt sửa 1

| # | Điểm sửa | Kết quả | Bằng chứng |
|---|---|---|---|
| 1 | Chỉ mở cổng tiến trình 2…N sau khi lệnh gắn video của tiến trình 1 đã gửi (hoặc extension nhận). Không mở ở `Đang mở shop...` / `Thử lại — đang mở shop...`. Không lọc bằng so chữ nếu có mốc chắc hơn. | **ĐẠT**. | Core gọi callback ngay sau `await _channel.SendAsync(lenh)` khi `viec == Video`. `GuiTienDo("Đang mở shop...")` ở ~526, trước `MoChiTietShopAsync`. Host nối callback vào `BaoTienTrinh1DaBatDauGan`. `baoTienDo` chỉ cập nhật ribbon/bảng. |
| 2 | Tiến trình 1 lỗi hoặc dừng cả lượt trước khi gửi lệnh gắn: không thả cổng. Dừng thì huỷ hàng. Giao lại: tiến trình nhận việc phải gửi lệnh rồi mới mở các tiến trình còn lại. | **ĐẠT**. | Hàng đợi: slot 2…N `WaitAsync` cổng; huỷ token thì thoát, không dựng phiên. Slot 1 xong mà cổng chưa mở: huỷ hàng (`HangDoiTienTrinh.ChayAsync` ~227–234). Test `GanVideo_N2_TienTrinh1LoiTruocGan_KhongMoSlot2_GiaoLaiGuiLenhRoiMoiMo`, `GanVideo_N2_DungTruocKhiGuiLenh_KhongTaoPhienWorker`, `ChoSlotSau_Slot1XongMaChuaMoCong_Slot2KhongLam`. |
| 3 | Test khoá mốc trên đường có nhịp `Đang mở shop...`: sau nhịp đó `SoLanTaoPhienWorker` vẫn 0; sau khi lệnh gắn đã gửi mới tạo phiên sau. Sửa test giao việc slot 1 cho hết chập chờn. | **ĐẠT**. | `GanVideo_N2_DuongThat_DangMoShop_…` đi `ThanChayQuanLySpTienTrinh` (đường `ChayViecWorkerThatAsync`). `GanVideo_N2_DemXong_TienTrinh1GiaoTruoc_ChuaTaoPhienWorker`: slot 1 giữ việc đến khi slot 2 vào; assert ngoài thân giả. Core test thứ tự callback. `DuongThat_KhongMoCongONhipTienDo` quét nguồn. |
| 4 | Cửa sổ tiến trình 1 mở lại sau khi chép hồ sơ: câu đăng nhập / OTP / captcha vẫn lên ribbon. | **ĐẠT** (code + test giả). UI: **CHƯA VERIFY**. | `XemLaneHost.cs` ~494: sau khi nạp lưới vẫn hiện `[Cửa sổ xem]` nếu `LaCauDangNhapOtpCaptcha`. Test `GanVideo_N2_MoLaiCuaSoTienTrinh1_OtpVanLenRibbon` bơm OTP / đăng nhập / captcha vào phiên làn Xem sau khi cửa sổ tiến trình 1 mở lại. |
| 5 | Chép hồ sơ lỗi: tiến trình 1 vẫn gắn; không làm cả lượt thành lỗi và mất công đếm. Ghi rõ nếu giảm số tiến trình. | **ĐẠT**. | Brave chưa thoát hoặc chép lỗi: giảm `n`, log `"Tiến trình 1 vẫn gắn."`, không `return` lỗi cả lượt (`XemLaneHost.TienTrinh.cs` ~250–272). Test `GanVideo_N2_ChepHoSoLoi_TienTrinh1VanGan_GiamSoTienTrinh`: `tienTrinh1Xong >= 1`, worker = 0, không `"Lỗi Gắn video"`. |
| 6 | `ChoBraveThoatAsync` phải thật sự chờ Brave hồ sơ xem thoát trước khi chép, không trả về ngay vì `_xemCuaSo` đã null. | **ĐẠT**. | Đường thật lưu handle + đường hồ sơ **trước** `DongCuaSoHoSoXem` (hàm đó gán `_xemCuaSo = null`). `BraveHoSoXemConSong` hỏi handle đã lưu và `SingletonLock` / `SingletonCookie` / `lockfile`. Test `ChoBraveThoat_KhongTraNgayKhiCuaSoDaNull_ConKhoaHoacHandle`: cửa sổ null + còn khoá hoặc handle sống thì chưa xong; gỡ khoá / tắt handle thì trả true. |

### Số đo tự chạy (tuần tự, Debug)

| Lệnh | Kết quả nghiệm thu |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 243 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests` | Lần 1: 2730 pass, 1 fail (`RutNganHan_KhongBaoGioNOI_ChangVonNganGiuHanGoc`, 6.1s). Chạy lại đúng bài đó: 1 pass. Chập chờn thời gian, không phải lỗi gắn video. |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 32 pass, 0 fail (extension không đổi thêm ở lượt sửa 1; mốc file ~14:17, host/Core ~14:40) |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 60 pass, 0 fail |

### Đọc code đường thật (mốc mở cổng)

1. `ChayMotShopQuanLySpAsync` phát `"Đang mở shop..."` rồi mới mở Chi tiết / xác minh.
2. Chỉ sau `SendAsync` lệnh video mới `khiDaGuiLenhGanVideo?.Invoke()`.
3. Host đường thật truyền callback đó; `baoTienDo` không mở cổng.
4. Lỗi / Dừng trước callback: cổng chưa mở; slot 2 không `TaoPhienWorker`.

### Lỗi / lệch còn lại (không chặn mục 4 / 6 điểm lượt sửa 1)

- UI bản publish user đang chạy: không bấm, **CHƯA VERIFY**. Không chạy Brave thật.
- Core test callback khoá thứ tự với `"Đang mở shop..."`, không ghi mốc `SendAsync` trong danh sách thứ tự; thứ tự gửi lệnh dựa vào đọc code + test quét nguồn.
- `ChuanBiThatAsync_NapLuoiTruocVongDem` vẫn chỉ quét chữ nguồn.
- Test lô K `GanVideo_N2_LoK_XongLo_ShopConSp_KhongKetDangLam` vẫn không khẳng định hết `DangLam` giữa hai lô.
- Không có test Core riêng cho `DemSpGanVideoMotShopAsync` + callback i/n (extension + host giả đã có).
- `ChoBraveThoatAsync` tối đa ~6s (40 × 150ms); quá hạn mà Brave còn khoá thì bỏ chép, giảm còn 1 tiến trình, tiến trình 1 vẫn gắn.

### Kết luận

Không còn **KHÔNG ĐẠT** trên mục 4 và 6 điểm Lượt sửa 1 (code + test tự chạy). Tiêu chí 3 đã hết lỗi mốc `"Đang mở shop..."`. UI Brave / bản publish vẫn **CHƯA VERIFY**.

---

## Báo cáo thực thi — Lượt sửa 2 (dev)

### Đã làm

`PhienWorker` không còn chép hồ sơ xem chỉ vì `!CuaSoHoSoXemDangMo`. Điều kiện mới `CoTheChepHoSoXem` / `HoSoXemDangBiGiu` đúng trong lúc thân `MoTrenHoSoXemAsync` của tiến trình 1 đang chạy, dù `_xemCuaSo` chưa gán.

Không chép hồ sơ xem khi còn một trong các dấu sau:

- `CuaSoHoSoXemDangMo` (`_xemCuaSo` còn sống)
- `_xemDangMo` (khung xem đang chạy thân, kể cả tiến trình 1)
- `_phienTienTrinh1` khác null
- handle Brave của `_xemPhien` hoặc `_phienTienTrinh1` còn sống
- khoá Chromium trên hồ sơ xem (`SingletonLock` / `SingletonCookie` / `lockfile`), hoặc `HoSoXemConSongChoTest`

Khi không chép được an toàn: giữ hồ sơ worker đang có, ghi log, không xoá đích rồi chép dở. Nếu chưa có hồ sơ worker thì ném lỗi worker đó, không nuốt rồi chạy trên hồ sơ thiếu. Chép lỗi mà bản cũ còn: giữ bản cũ. `ChepHoSoXem.Chep` chép sang thư mục tạm rồi mới thay đích; lỗi giữa chừng trả lại bản cũ.

Mốc mở cổng tiến trình 2…N giữ sau `SendAsync` lệnh video (`khiDaGuiLenhGanVideo`), đúng lượt sửa 1.

### File đã sửa

- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TienTrinh.cs`
- `app/ProductMan/Shopee.ProductMan.XemLane/ChepHoSoXem.cs`
- `tests/Shopee.ProductMan.XemLane.Tests/TienTrinhHostTests.cs`

Không sửa Core / extension. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave. Không publish đè.

### Test mới

- `GanVideo_N2_TienTrinh1DangMo_WorkerChet_MoLaiKhongChepHoSoXem`: tiến trình 1 đang mở, thân chưa xong, `_xemCuaSo` null, `CuaSoHoSoXemDangMo` false; worker chết; lần mở lại không tăng `SoLanChepHoSoXem`, cookie worker vẫn `worker-cu`.
- `ChepHoSoXem_ChepLoi_GiuBanDichCu`: nguồn bị khoá, chép ném; đích vẫn `worker-cu`.

### Lệnh đã chạy (tuần tự, Debug)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 245 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |

### Chưa xong

- Không chạy Brave thật, không bấm UI trên bản publish user đang chạy.
- Chưa nghiệm thu / phản biện lượt sửa 2 (phiên chính).
- Không commit / push / deploy.

---

## Nghiệm thu lượt 2 (2026-12-19)

Người chấm: nghiệm thu. Không sửa code sản phẩm. Không commit / push / deploy / publish. Không giết `ShopeeSuite.exe` hay Brave. Không bấm UI bản publish user đang chạy.

Chấm lại **mục 4** và **3 điểm mục Lượt sửa 2**. UI publish: **CHƯA VERIFY**.

### Bảng tiêu chí mục 4

| # | Tiêu chí | Kết quả | Bằng chứng |
|---|---|---|---|
| 1 | Gắn video N > 1: một cửa sổ đếm SP hết các shop còn trong vòng. Trong lúc đếm không mở thêm cửa sổ gắn. | **ĐẠT** (code + test giả). UI Brave thật: **CHƯA VERIFY**. | `ChuanBiThatAsync` mở một `MoTrenHoSoXemAsync`, vòng `DemSpGanVideoMotShopAsync`. Worker chỉ sau khi đếm xong. Không chạy Brave. |
| 2 | Đếm xong: cửa sổ đó bắt đầu gắn phần tiến trình 1. Không đóng nó để mở N worker cùng lúc trước khi gắn. | **ĐẠT** theo lối mục 3.2 (đóng–chép–mở lại đúng một cửa sổ Xem). UI: **CHƯA VERIFY**. | Sau đếm: `DongCuaSoHoSoXem` → `ChoBraveThoatAsync` → `ChepHoSoChoWorker(..., slotTu: 2)` → mở lại một cửa sổ làn Xem làm tiến trình 1 (`_phienTienTrinh1`, cổng 47822). Không mở N worker lúc đó. |
| 3 | Tiến trình 2…N chỉ khởi động sau khi tiến trình 1 đã bắt đầu gắn. Mỗi tiến trình làm SP đã giao. | **ĐẠT** (code + test giả). UI: **CHƯA VERIFY**. | Mốc mở cổng giữ sau `SendAsync` lệnh video: Core `khiDaGuiLenhGanVideo` ngay sau `await _channel.SendAsync(lenh)` (`OrdersBridgeSession.QuanLySp.cs` ~753–757). `GuiTienDo("Đang mở shop...")` ở ~526, trước gửi lệnh. Host `baoTienDo` không gọi `BaoTienTrinh1DaBatDauGan`. Test `GanVideo_N2_DuongThat_DangMoShop_ChuaTaoPhienWorker_SauGuiLenhMoiMo` và `DuongThat_KhongMoCongONhipTienDo` xanh trong 245 bài XemLane. Lệnh gắn mang `itemIds` phần/lô. |
| 4 | Ô SP trống: chia đều. Có K: lô tối đa K, không trộn shop. | **ĐẠT**. | `ChiaDeuSp` / `CatLoSp` còn dùng. Test `NamTramSp_BaTienTrinh_KTrong_167_167_166` nằm trong bộ XemLane 245 pass. |
| 5 | N = 1, ô SP trống: một cửa sổ, gắn như cũ, không đếm trước. | **ĐẠT** (code + test). UI: **CHƯA VERIFY**. | `CanNhieuTienTrinh(Video, 1, null)` = false. Test `N1_KTrong_GanVideo_KhongMoWorker_MotPhienLanXem`: không vào đường đếm; `SoLanTaoPhienXem = 1`, worker = 0, cổng 47822. |
| 6 | Bảng: chỉ shop đang được làm mới `DangLam`; lúc đếm có nhịp i/n; dòng đã xong không dính số tiến trình. | **ĐẠT** (code + test giả/extension). UI ribbon/bảng lúc chạy thật: **CHƯA VERIFY**. | `BaoBatDauViecTienTrinh` đường thật không đánh mọi shop chia đều. Test chia đều 4 shop: chỉ shop đầu `DangLam`. Extension `videoList` hỏi `videoListStatus`, gửi i/n; host `BaoDangDemMotShop`. `CapNhatTomTat` gỡ `TienTrinh` dòng đã xong. |
| 7 | Test mục 3.5 xanh. Không commit. Không tắt app user đang chạy. | **ĐẠT** với các lệnh bắt buộc lượt này. | Số đo bên dưới. Không commit. `ShopeeSuite` pid 22100 và Brave vẫn chạy. UI publish: **CHƯA VERIFY**. |

### Bảng 3 điểm Lượt sửa 2

| # | Điểm sửa | Kết quả | Bằng chứng |
|---|---|---|---|
| 1 | Không chép hồ sơ xem khi tiến trình 1 còn sống. Điều kiện đúng trong lúc thân `MoTrenHoSoXemAsync` đang chạy: `_phienTienTrinh1`, handle Brave, hoặc khoá `lockfile`. Không chỉ dựa vào `CuaSoHoSoXemDangMo`. | **ĐẠT**. | `_xemCuaSo` vẫn chỉ gán trong `finally` của thân (`XemLaneHost.cs` ~326), nên suốt lúc tiến trình 1 gắn `CuaSoHoSoXemDangMo` còn false. `PhienWorker` nay hỏi `CoTheChepHoSoXem` → `HoSoXemDangBiGiu`: `_xemCuaSo`, `_xemDangMo`, `_phienTienTrinh1`, handle `_xemPhien` / `_phienTienTrinh1`, khoá `SingletonLock` / `SingletonCookie` / `lockfile`. Test `GanVideo_N2_TienTrinh1DangMo_WorkerChet_MoLaiKhongChepHoSoXem`: lúc worker chết `_xemCuaSo` null, `CuaSoHoSoXemDangMo` false; mở lại `SoLanChepHoSoXem = 1`, cookie worker vẫn `worker-cu`. |
| 2 | Không chép được an toàn: không xoá hồ sơ worker rồi chép dở. Giữ bản cũ hoặc báo lỗi worker đó. | **ĐẠT**. | Không chép được: giữ thư mục worker, log, ném nếu chưa có hồ sơ. Chép lỗi mà đích còn: giữ bản cũ. `ChepHoSoXem.Chep` chép sang thư mục tạm rồi mới thay đích; lỗi giữa chừng không đụng đích nếu chưa cắt bản cũ; cắt rồi mà thay lỗi thì trả lại bản cũ (best-effort). Test `ChepHoSoXem_ChepLoi_GiuBanDichCu`: nguồn bị khoá, chép ném, đích vẫn `worker-cu`. |
| 3 | Test: tiến trình 1 đang mở (thân chưa xong, `_xemCuaSo` chưa gán), worker chết, lần mở lại không gọi chép từ hồ sơ xem. | **ĐẠT**. | Test trên đi đường `ThanChayQuanLySpTienTrinh` + `MoTrenHoSoXemAsync` thật của host (không Brave). Khẳng định `_xemCuaSo` null lúc worker chết, lần mở lại không tăng số lần chép, cookie cũ còn, log có `không chép`. |

Mốc mở cổng tiến trình 2…N vẫn sau `SendAsync` lệnh video, đúng lượt sửa 1.

### Số đo tự chạy (tuần tự, Debug)

| Lệnh | Kết quả nghiệm thu |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 245 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 45 pass, 0 fail |

Lượt này không chạy lại `XuLyDonShopee.Tests` / `node --test` (user bắt đúng 3 lệnh trên; lượt sửa 2 không đụng Core / extension). Mốc `SendAsync` đối chiếu bằng đọc nguồn + test quét `DuongThat_KhongMoCongONhipTienDo`.

### Đọc code đường worker chết

1. Tiến trình 1 gắn trong thân `MoTrenHoSoXemAsync`: `_xemDangMo` true, `_phienTienTrinh1` đã gán, `_xemCuaSo` còn null.
2. Worker chết → `PhienWorker` thấy process thoát → `CoTheChepHoSoXem` false → không gọi `ChepHoSoXem.Chep`, giữ hồ sơ worker.
3. `ChepHoSoXem.Chep` khi được gọi: chép tạm, rồi mới thay đích.

### Lỗi / lệch còn lại (không chặn mục 4 / 3 điểm lượt sửa 2)

- UI bản publish user đang chạy: không bấm, **CHƯA VERIFY**. Không chạy Brave thật.
- Test worker chết không dựng `lockfile` trên hồ sơ xem; lúc đó `_xemDangMo` và `_phienTienTrinh1` đã đủ chặn chép. Nhánh chỉ còn khoá đĩa chưa có bài riêng.
- `ChepHoSoXem_ChepLoi_GiuBanDichCu` khoá file nguồn (lỗi lúc chép tạm). Chưa có bài lỗi lúc `Directory.Move` thay đích.
- Trả lại bản cũ trong `ThayHoSoDich` là best-effort; nếu trả lại cũng lỗi thì đích có thể mất, `PhienWorker` ném vì không còn thư mục.
- Core test callback khoá thứ tự với `"Đang mở shop..."`, không ghi mốc `SendAsync` trong danh sách thứ tự; thứ tự gửi lệnh dựa vào đọc code + test quét nguồn.
- `ChuanBiThatAsync_NapLuoiTruocVongDem` vẫn chỉ quét chữ nguồn.
- Test lô K `GanVideo_N2_LoK_XongLo_ShopConSp_KhongKetDangLam` vẫn không khẳng định hết `DangLam` giữa hai lô.
- Không có test Core riêng cho `DemSpGanVideoMotShopAsync` + callback i/n (extension + host giả đã có).
- `ChoBraveThoatAsync` tối đa ~6s; quá hạn mà Brave còn khoá thì bỏ chép, giảm còn 1 tiến trình, tiến trình 1 vẫn gắn.

### Kết luận

Không còn **KHÔNG ĐẠT** trên mục 4 và 3 điểm Lượt sửa 2 (code + test tự chạy). Lỗi chép hồ sơ xem khi tiến trình 1 đang gắn (`_xemCuaSo` chưa gán) đã được chặn. UI Brave / bản publish vẫn **CHƯA VERIFY**.
