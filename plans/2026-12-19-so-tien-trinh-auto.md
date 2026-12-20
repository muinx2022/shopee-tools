# Số tiến trình và số SP mỗi tiến trình cho việc tự động

- **Ngày:** 2026-12-19
- **Trạng thái:** đang làm
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

User khoanh ô trống **ngay dưới ô chọn Tài khoản** trong nhóm ribbon **Tự động** (tab Product Man) và yêu cầu:

> Thêm 1 ô số tiến trình ở đây, khi chạy nhiều tiến trình cùng lúc để thực hiện tác vụ auto. cần phải chia được tiến độ cho các tiến trình, vd có 500 sp cần gắn video, chạy 5 tiến trình, mỗi tiến trình cần phải xong 100 sp, nếu 1 tiến trình lỗi, cần phải có 1 tiến trình khác thay thế để làm tiếp

Rồi bổ sung:

> hoặc có thể thêm ô số sp mỗi tiến trình xử lý, nếu không nhập thì chia đều, còn nếu nhập, sẽ phân chia theo số đó, vd, có 500, 3 tiến trình, mỗi tiến trình 50, thì sẽ chạy 3 tiến trình song song, mỗi tiến trình 50, hết thì tạo tiến trình mới

Chốt phạm vi (2026-12-19, sau khi plan đã giao):

> chỉ mình gắn video cần cái này
> còn các action auto khác, chỉ dùng đúng 1

Rồi đổi:

> vs các action khác, có thể thay vì 1 shop, làm nhiều shop không? vd vs việc hiển thị bản nháp, khi nhập số process (số sp / process không cần nữa) thì sẽ chạy số shop tương ứng

Luật đã chốt:

- **Gắn video:** đọc cả hai ô. Chia theo **SP**. Ô SP trống = chia đều. Ô SP có số = mỗi tiến trình nhận đúng chừng đó SP mỗi lô.
- **Đồng bộ, Xoá bản nháp, Auto Upload** (Auto Upload gồm bước Hiển thị bản nháp): chỉ đọc ô **Số tiến trình**. N tiến trình = N shop chạy cùng lúc. Ô SP/tiến trình bỏ qua. Mỗi tiến trình làm trọn một shop; shop xong thì nhận shop kế. Một tiến trình lỗi thì shop chưa xong được giao lại.
- **Mở list shop** và **tự xoá SP đang bán:** vẫn đúng 1 cửa sổ, không đọc hai ô.
- N = 1: mọi việc giữ đường một cửa sổ như hôm nay.

Hiện trạng (khảo sát 2026-12-19):

- Nhóm ribbon `AutoProductManRibbon` / `TaoNhomTuDong`: item đầu là `RibbonComboItem` "Tài khoản", rồi 6 nút, rồi "Trạng thái", rồi nút "Tiến độ". Chưa có ô số.
- Việc auto (Đồng bộ / Gắn video / Xoá bản nháp) chạy **một** cửa sổ Brave làn Xem, cổng **47822**, hồ sơ `profiles/xem/<id>-<kind>`. Vòng shop tuần tự: vào shop → `sellerApp` → chờ xong → nghỉ 1–2 phút → shop kế. Một lượt một lúc.
- Gắn video: extension lập kế hoạch tối đa `VIDEO.maxPlanItems` = 100 SP mỗi đợt, rồi tự chạy đợt kế (`autoContinue`). Một hồ sơ Brave chỉ giữ **một** lượt gắn video (`video-run.js`, khoá `attachVideo`). Hai cửa sổ **không** mở được cùng một `--user-data-dir`.
- `OrdersBridgeLauncher.PrepareFreshExtensionCopy` gọi `DonThuMucCon` trên `lan.GocTamExt`: mở cửa sổ thứ hai cùng làn sẽ **xoá bản chép extension** của cửa sổ đang chạy. `ChuanBiExtension` chỉ ghi `appDriveKey` / `deleteCheck` khi `lan == LanCauNoi.Xem` (so bằng giá trị record). Làn worker khác cổng sẽ **không** nhận khoá nếu giữ nguyên phép so này.
- Máy chủ video `127.0.0.1:17890` đang giới hạn **2** file trong bộ nhớ cùng lúc (`VideoServer._fileGate`).
- Bảng tiến độ `BangTienDoVong.DanhDauDangLam` chỉ cho **một** shop `DangLam`.
- Luật giữ nguyên: hồ sơ xem không được là chuỗi con của hồ sơ chính và ngược lại (bộ lọc giết so CHỨA CHUỖI); tên tạm làn Xem không chứa `shopee-orders`; check đơn và Marketing không bị đụng; N = 1 và ô SP trống phải giữ đúng hành vi hôm nay.

Mục tiêu: hai ô dưới Tài khoản. Gắn video chia **SP** theo hai ô. Đồng bộ, Xoá bản nháp và Auto Upload chỉ dùng số tiến trình để chạy từng ấy shop cùng lúc; ô SP/tiến trình không dùng. Một tiến trình lỗi thì việc chưa xong được giao lại. N = 1: đường cũ, không mở thêm cửa sổ.

## 2. Phạm vi

- **Làm:**
  - Ô **Số tiến trình** và ô **SP / tiến trình** xếp dọc dưới ô Tài khoản, đúng chỗ user khoanh.
  - Gắn video: chia theo SP, dùng cả hai ô.
  - Đồng bộ, Xoá bản nháp, Auto Upload: N tiến trình = N shop song song; bỏ qua ô SP/tiến trình.
  - Hàng đợi + giao lại khi một tiến trình lỗi; giữ đủ số tiến trình đang chạy khi hàng còn việc.
  - Hồ sơ, cổng, thư mục tạm riêng cho từng worker; N = 1 đi đường cũ.
  - Test hàm chia việc, hàng đợi, ribbon, host giả, extension nhận danh sách SP được giao.
- **Không làm:**
  - Không đổi "Mở list shop" và tự xoá SP đang bán.
  - Không thêm nút ribbon riêng cho Hiển thị bản nháp. Việc đó vẫn là bước 4 của Auto Upload; khi Auto Upload chạy N shop song song thì bước Hiển thị bản nháp của từng shop đi cùng shop đó.
  - Không đổi luật 429/403, vòng `tu-dong-vong.json`, nghỉ giữa shop, hay lõi gắn từng SP trên trang sửa — trừ chỗ nhận danh sách SP được giao và trần máy chủ video.
  - Không commit, không push, không deploy.
  - Không chạy Brave thật trong test.

## 3. Các bước thực hiện

### 3.1. Hai ô trên ribbon

Thêm kiểu ribbon mới (vd `RibbonSoTienTrinhItem`) **không** nhét vào `RibbonComboItem` cũ, để test combo cũ không vỡ. DataTemplate trong `app/Shopee.App/MainWindow.xaml`: cột dưới Tài khoản, hai hàng.

- Hàng 1: nhãn `Số tiến trình` + ô số. Mặc định `1`. Chỉ nhận số nguyên `1`…`8`. Ngoài khoảng hoặc không phải số: lúc bấm việc auto thì không chạy, câu trên ribbon nói rõ.
- Hàng 2: nhãn `SP / tiến trình` + ô số. Để trống = chia đều. Có chữ thì phải là số nguyên `≥ 1`; sai thì không chạy, câu nói rõ.
- Tooltip hàng 1: số tiến trình. Gắn video: số cửa sổ chia SP. Đồng bộ / Xoá bản nháp / Auto Upload: số shop chạy cùng lúc. Tooltip hàng 2: chỉ Gắn video; để trống thì chia đều số SP; có số thì mỗi tiến trình nhận đúng chừng đó SP mỗi lô. Việc khác bỏ qua ô này.
- Đang chạy lượt: hai ô tắt. Hết lượt: bật lại.
- Nhớ hai giá trị vào `<ThuMucTrangThai>/tu-dong-tien-trinh.json` (`{"SoTienTrinh":1,"SoSpMoiTienTrinh":null}`). Đọc hỏng thì về mặc định. Ghi lúc bấm chạy, không ghi từng phím.
- `TaoNhomTuDong`: item này đứng **ngay sau** ô Tài khoản. Factory static nhận thêm item, null thì nhóm như cũ (test factory cũ vẫn dựng được). Instance luôn truyền item đã dựng.
- `RunAutoAsync` thêm hai tham số cuối có mặc định: `int soTienTrinh = 1`, `int? soSpMoiTienTrinh = null`. `DisabledMoShopClient`, `InProcessMoCuaSoXem`, mọi bản giả `IAutoProductMan` giữ chữ ký biên dịch được. Ribbon truyền giá trị hai ô.

Gắn video với N = 1 **và** ô SP trống: `ChayQuanLySpAsync` như hôm nay (một cửa sổ, cổng 47822, hồ sơ `ForAccountXem`). Không copy hồ sơ, không mở worker.

Đồng bộ, Xoá bản nháp, Auto Upload: N = 1 thì `ChayQuanLySpAsync` / đường upload cũ. N > 1 thì mở N worker, mỗi worker một shop. Bỏ qua K. `RunAutoUploadAsync` cũng nhận `soTienTrinh` (mặc định 1) để form Upload nhiều shop dùng cùng ô ribbon.

### 3.2. Hàm thuần chia việc

Đặt ở `Shopee.ProductMan.XemLane` (file mới, vd `ChiaViecTienTrinh.cs`). Host chỉ gọi. Có test.

Đầu vào: danh sách đơn vị việc theo thứ tự sẽ chạy, `soTienTrinh` N, `soSpMoiTienTrinh` K (null = chia đều).

Gắn video: đơn vị là SP, đã biết tổng T sau bước đếm (mục 3.4).

Đồng bộ / Xoá bản nháp / Auto Upload: đơn vị là shop. Hàng đợi shop theo thứ tự picker (đã lọc vòng nếu có). Tối đa N shop chạy cùng lúc. Shop xong thì tiến trình nhận shop kế. Không cắt một shop cho nhiều tiến trình. K không dùng.

**Chia đều** (K null): chia T SP liên tiếp thành N phần, phần dư rải từ phần đầu (500 SP, 5 tiến trình → 100 mỗi phần; 500 SP, 3 tiến trình → 167, 167, 166). Mỗi phần là việc của một tiến trình. Phần có thể đi qua nhiều shop; trong một shop giữ thứ tự SP.

**Có hạn mức K**:

- Cắt danh sách SP thành lô liên tiếp, mỗi lô tối đa K SP, **không trộn hai shop trong một lô**. Shop còn 30 SP và K = 50 thì lô đó 30.
- Hàng đợi các lô. Tối đa N lô chạy cùng lúc. Lô xong thì lấy lô kế (cửa sổ worker còn sống thì dùng lại cửa sổ đó; user nói "tạo tiến trình mới" = nhận việc kế, không bắt buộc giết Brave sau mỗi lô).

Ví dụ bắt buộc trong test:

- 500 SP, N = 5, K trống → 5 phần, mỗi phần 100.
- 500 SP, N = 3, K = 50 → 10 lô × 50; tại mọi thời điểm tối đa 3 lô đang giao; lô xong thì lô kế được giao khi còn chỗ.
- 500 SP, N = 3, K trống → 167, 167, 166.
- Lô không chứa SP của hai shop.

### 3.3. Hồ sơ, cổng, làn worker

Vào mục này khi: Gắn video với N > 1 hoặc K có số; hoặc Đồng bộ / Xoá bản nháp / Auto Upload với N > 1. N = 1 không vào.

Khi cần worker:

- Đăng nhập **một lần** trên hồ sơ xem chính `ForAccountXem`, tới trang chọn shop, đọc danh sách shop, rồi **đóng** cửa sổ đó. Chép hồ sơ đã đăng nhập sang hồ sơ worker **sau khi** Brave chính đã thoát (bỏ file khoá `Singleton*`, `lockfile`). Không chép khi Brave còn mở.
- Hồ sơ worker: `BrowserProfilePaths.ForAccountXemWorker(baseDir, accountId, kind, slot)` → `<baseDir>/profiles/xem-viec/<slot>/<id>-<kind>`, slot từ 1. Đường này không được là chuỗi con của hồ sơ chính, hồ sơ xem, hồ sơ marketing, và ngược lại. Test cùng kiểu `LanCauNoiTests.ForAccountXem_KhongLaChuoiCon…`.
- Mỗi worker một `LanCauNoi` riêng:
  - Cổng `47830 + slot` (slot 1 → 47831). Không dùng 47821 / 47822 / 47823.
  - `GocTamExt` = `od-ho-so-xem-w<slot>-ext`, `GocTamProductMan` = `od-ho-so-xem-w<slot>-sync`, tiền tố bản chép `xw<slot>-`. Không chứa `shopee-orders`. Mỗi worker một gốc tạm, vì `PrepareFreshExtensionCopy` xoá hết thư mục con của `GocTamExt` lúc mở.
  - `DauGiet` riêng `od-ho-so-xem-w<slot>`. Mở / dọn **một** worker chỉ giết theo hồ sơ worker đó, **không** truyền dấu giết chung `od-ho-so-xem` (dấu chung sẽ giết anh em). Nút Dừng / Đóng list shop / thoát app: đóng hồ sơ xem chính **và** mọi hồ sơ worker của lượt, từng hồ sơ một.
- Thêm hàm `LanCauNoi.LaCuaSoXem(lan)` đúng khi `lan` là `LanCauNoi.Xem` **hoặc** làn worker (tên bắt đầu bằng quy ước đã chọn, hoặc cờ trên record). `OrdersBridgeLauncher.ChuanBiExtension` dùng hàm này thay `lan == LanCauNoi.Xem` khi ghi `deleteCheck`, `appDriveKey`, `deleteDrafts`, `deleteLive`. Làn Chính và Marketing vẫn không nhận khoá. Test: làn worker + khoá → `app-config.json` có `appDriveKey`; làn Chính vẫn không có.
- Worker kế thừa cookie từ bản chép. Nếu worker vẫn ở trang đăng nhập: worker đó lỗi, phần việc giao lại; không bắt user đăng nhập N lần. Captcha trên bất kỳ worker: dừng **cả** lượt, cùng luật hôm nay.
- `DonBanChepTamCuaLan` lúc thoát / dọn phải dọn cả gốc tạm worker, không chỉ `LanCauNoi.Xem`.

### 3.4. Gắn video: đếm SP, giao lô, nhận danh sách SP

Đường song song chỉ khi N > 1 hoặc K có số. Vẫn kiểm Product Man + máy chủ video trước khi chạy, như ribbon đang làm.

1. Mở hồ sơ xem chính, đăng nhập, đọc shop, áp `chonShop` theo vòng như hôm nay. Shop đã tới lượt thì bỏ, không đếm lại.
2. Với từng shop còn lại: vào shop, lệnh mới `videoList` (không gắn gì). Extension chạy `prepareAttachVideo` nhưng **không** cắt ở `maxPlanItems`: trả về mọi SP còn cần gắn (`kind` + `productId`), và `remaining` = 0. Vẫn bỏ SP đã có video, vẫn hỏi máy chủ video như lúc lập kế hoạch. App gom danh sách theo thứ tự shop rồi thứ tự SP.
3. Chia theo mục 3.2. Tổng T = 0: kết thúc "không có SP nào cần gắn video", không mở worker.
4. Đóng cửa sổ chính, chép hồ sơ, mở tối đa N worker.
5. Worker nhận một phần (chia đều) hoặc một lô (có K): vào đúng shop, lệnh `video` kèm `itemIds` (danh sách `kind:productId` hoặc `{kind, productId}`). `app-drive` `videoStart` chuyển danh sách xuống `prepareVideo` / `confirmVideo`. Kế hoạch chỉ gồm các SP được giao, còn thiếu video. SP đã có video thì bỏ, không tính lỗi. `autoContinue` chỉ lấy tiếp trong **cùng danh sách được giao**, không lấy SP ngoài danh sách. Hết danh sách thì shop/lô xong, không tự sang shop khác — host giao việc kế.
6. Một shop chỉ được đánh dấu đã tới lượt khi **mọi** SP của shop đó trong lượt này đã xong hoặc bị bỏ vì đã có video. Shop còn SP chưa giao xong thì chưa ghi vòng.
7. Máy chủ video: nâng `_fileGate` từ 2 lên **8** (trần số tiến trình). Test máy chủ video đang khoá số 2 phải đổi theo, và thêm ca 3 request file chồng nhau không bị từ chối vì cổng 2.

`sellerApp` / `flow-seller-app.js`: chuyển tiếp `itemIds` nếu lệnh có. Không có `itemIds`: hành vi cũ (N = 1, K trống không đi đường này; bấm tay trên extension cũng không gửi `itemIds`).

Hai file `sync-core.js` và `extensions/shopee-orders/shared/seller-sync-core.js` phải trùng byte nếu sửa `sync-core.js`. Ưu tiên lọc `itemIds` ở `app-drive.js` + `content.js` + `video-run.js`, chỉ sửa `sync-core.js` khi bộ lọc không đặt được chỗ khác.

`pageGuiLenhSellerApp` hiện chỉ gửi `khoa` + `cmd`. Thêm `itemIds` vào tin `postMessage` khi lệnh app có trường đó. `app-drive` đọc `itemIds` từ tin.

### 3.5. Đồng bộ, Xoá bản nháp, Auto Upload

N = 1: đường cũ.

N > 1: đọc danh sách shop (đã lọc vòng / đã lọc shop chọn trên form Upload), xếp hàng. Mở tối đa N worker. Mỗi worker nhận một shop, làm trọn shop đó bằng đúng việc hiện có (Đồng bộ cả shop; Xoá toàn bộ bản nháp của shop; Auto Upload đủ 4 bước kể cả Hiển thị bản nháp), nghỉ 1–2 phút (Upload: 3–5 phút) rồi nhận shop kế. Ô SP/tiến trình bỏ qua.

Xoá bản nháp: hỏi xác nhận **một** lần cho cả lượt, trước khi mở gì. Cờ `deleteDrafts` ghi cho mọi cửa sổ worker của lượt đó.

Mỗi worker một bộ đếm 429 riêng trên chuỗi shop của chính worker. Captcha / login / no-app / no-ext trên một worker: dừng cả lượt.

Shop chỉ đánh dấu đã tới lượt khi shop đó xong theo luật vòng hiện có.

### 3.6. Lỗi tiến trình và tiến trình thay thế

Hàng đợi việc (phần chia đều, hoặc lô K) nằm trong host, có khoá.

- Worker báo xong phần/lô/shop: ghi kết quả, lấy việc kế nếu hàng còn.
- Worker chết, Brave thoát, cầu nối đứt, hoặc việc kết thúc lỗi trước khi xong: SP gắn video chưa xong, hoặc shop Đồng bộ / Xoá nháp / Upload chưa xong, trả lại hàng. Phần đã xong không làm lại. Mở lại worker trên cùng slot (chép lại hồ sơ nếu hồ sơ hỏng) khi số worker đang sống < N và hàng còn việc. Log một dòng: tiến trình k lỗi, giao lại M việc cho tiến trình khác.
- Không giao cùng một SP cho hai worker đang chạy. Khoá giao việc trên host.
- Hàng trống và mọi worker đã kết thúc: tổng kết lượt, đóng worker, vòng kết thúc theo luật cũ (hết danh sách, không dừng sớm).
- User bấm Dừng: huỷ mọi worker, không giao lại, giữ vòng như lượt bị dừng hôm nay.
- Một việc giao lại quá **3** lần vẫn lỗi: ghi lỗi việc đó, không giao lần nữa, các việc khác vẫn chạy. Tránh một SP hỏng giữ lượt mãi.

Shop gây dừng cả lượt (captcha, login, no-app, hub, no-ext): giữ luật `ShopGayDung` — shop đó không tính đã tới lượt.

### 3.7. Tiến độ, log, bảng shop

- Dòng trạng thái ribbon: số tiến trình đang chạy, việc đang làm, ví dụ `3 tiến trình · gắn 120/500 SP`.
- Log Product Man: mở lượt ghi N và K (hoặc "chia đều"); mỗi lần giao / xong / lỗi / giao lại một dòng, tiền tố `[Tự động]`.
- Bảng tiến độ: cho phép **nhiều** shop `DangLam` khi N > 1. Sửa `DanhDauDangLam` thêm tham số (mặc định giữ luật một shop đang làm, để test cũ xanh). Nhịp nghỉ của shop A không được kéo shop B từ `DangLam` về `ChuaToi`. `KetThuc` đưa **mọi** dòng còn `DangLam` về kết quả nhớ hoặc `ChuaToi`, cùng luật lượt 2 của plan nút Tiến độ.
- Cửa sổ Tiến độ giữ nguyên cột; shop đang có worker thì `DangLam`.

### 3.8. Chỗ ghi chú

Sửa ngắn, không viết lại cả mục:

- `app/ProductMan/Shopee.ProductMan.XemLane/CLAUDE.md`: thêm hai ô ribbon; N = 1 và ô SP trống giữ một cửa sổ 47822; N > 1 hoặc có hạn mức SP thì worker hồ sơ `profiles/xem-viec/…`, cổng 47831+; Dừng đóng hết worker.
- `app/Orders/CLAUDE.md` đoạn Tự động Product Man: một câu cùng ý. Không đổi luật 429 / vòng của đường một cửa sổ.

### 3.9. Test

Hàm thuần `ChiaViecTienTrinh` (project `tests/Shopee.ProductMan.XemLane.Tests`): các ví dụ mục 3.2; K ≤ 0 bị từ chối ở lớp đọc ô, hàm chia chỉ nhận K null hoặc K ≥ 1.

Hàng đợi + giao lại, host với thân worker giả (không Brave):

- 6 việc, N = 3, K = 2: không bao giờ quá 3 việc đang chạy; đủ 6 việc xong.
- Worker 2 chết khi còn việc: việc chưa xong được giao lại; có worker khác (hoặc slot mở lại) làm tiếp; việc đã xong không làm lại.
- N = 1, K trống, Gắn video: host **không** gọi đường worker (test đếm số lần mở phiên: đúng 1, cổng/làn vẫn `LanCauNoi.Xem`).
- Đồng bộ / Xoá bản nháp / Auto Upload với N = 1: vẫn đúng 1 phiên làn Xem, kể cả khi K = 50.
- Đồng bộ với N = 3, 6 shop giả: không bao giờ quá 3 shop đang chạy; đủ 6 shop; K = 50 không đổi cách chia shop.
- Một shop Đồng bộ lỗi giữa chừng: shop đó được giao lại, shop đã xong không chạy lại.

Ribbon `tests/Shopee.Suite.Tests/RibbonTuDongTests.cs`:

- Nhóm instance: item ngay sau Tài khoản là ô số tiến trình; mặc định 1; ô SP trống.
- Bấm Gắn video truyền đúng N và K xuống `RunAutoAsync`.
- N = 0 hoặc 9, hoặc SP = `abc`: không gọi `RunAutoAsync`.
- Đang chạy: hai ô không sửa được.

Làn / launcher `tests/XuLyDonShopee.Tests`:

- Hồ sơ worker không lồng chuỗi với hồ sơ xem / chính / marketing.
- Làn worker nhận `appDriveKey`; làn Chính không nhận.
- Mở làn worker không xoá thư mục tạm của `LanCauNoi.Xem`.

Extension:

- `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs`: `videoStart` có `itemIds` thì kế hoạch chỉ gồm các id đó; không có `itemIds` thì như cũ.
- `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs`: lệnh `sellerApp` việc `video` chuyển `itemIds` xuống tin trang.
- Nếu sửa `sync-core.js`: `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` (hai file lõi trùng byte) và test video core nếu đụng `prepareAttachVideo`.

Máy chủ video: `dotnet test tests/Shopee.Core.Workspace.Tests` lọc test `VideoServer` — trần file đồng thời là 8.

Hồi quy đường cũ: `dotnet test tests/Shopee.ProductMan.XemLane.Tests` và `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests`.

Chạy **tuần tự**, không song song các lệnh test. Build project đụng tới; nhiều project thì `dotnet build ShopeeTools.sln`. Ghi số pass/fail vào mục báo cáo cuối plan.

## 4. Tiêu chí nghiệm thu

- [ ] Dưới ô Tài khoản có ô **Số tiến trình** (mặc định 1) và ô **SP / tiến trình** (mặc định trống).
- [ ] N = 1 và ô SP trống: Gắn video chạy như trước, một cửa sổ xem.
- [ ] Đồng bộ, Xoá bản nháp, Auto Upload: N = 3 thì tối đa 3 shop chạy cùng lúc; ô SP/tiến trình không đổi cách chạy.
- [ ] 500 SP, 5 tiến trình, ô SP trống: chia 100 SP mỗi tiến trình, chạy song song.
- [ ] 500 SP, 3 tiến trình, 50 SP/tiến trình: tối đa 3 tiến trình cùng lúc, mỗi lô 50; lô xong thì nhận lô kế đến hết 500.
- [ ] Một tiến trình lỗi: phần chưa xong được giao lại, tiến trình khác làm tiếp; phần đã xong không làm lại.
- [ ] Xoá bản nháp vẫn hỏi xác nhận một lần. N > 1 thì nhiều cửa sổ, mỗi cửa sổ một shop.
- [ ] Dừng đóng mọi cửa sổ worker. Check đơn không bị dừng. N = 1 không đổi hồ sơ `profiles/xem/…`.
- [ ] Các test mục 3.9 xanh. Không commit.

## 5. Rủi ro & lưu ý

- `DonThuMucCon` xoá bản chép extension của cả gốc tạm làn: worker dùng chung `GocTamExt` với làn Xem là cửa sổ đang chạy mất extension.
- `lan == LanCauNoi.Xem` là so record: làn worker khác cổng sẽ mất `appDriveKey`, extension im lặng, lượt chết `no-ext`.
- Chép hồ sơ khi Brave còn mở làm hỏng cookie. Đóng hẳn rồi mới chép.
- Tên hồ sơ worker mà chứa đường hồ sơ xem (hoặc ngược lại) thì dọn một bên giết bên kia.
- Hai worker cùng shop cùng lúc dễ bị Shopee 429. Giữ nghỉ giữa SP như `video-run.js` đang làm; không bỏ nhịp nghỉ để chạy nhanh hơn.
- Đếm SP trước khi chia đều phải vào từng shop một lần trên cửa sổ chính. Với nhiều shop bước này lâu; log rõ "Đang đếm SP cần gắn video".
- `BangTienDoVong` đang giả định một shop đang làm. Sửa song song mà quên `KetThuc` thì bảng cuối còn shop `DangLam`.
- Trần máy chủ video = 2 sẽ xếp hàng khi 5 worker cùng lấy file. Nâng lên 8.
- Đường N = 1, K trống không được đi qua copy hồ sơ hay cổng worker.
- Không nới `public` chỉ để test: hàm chia việc `internal`, test project XemLane đã thấy internal nếu có `InternalsVisibleTo`; nếu chưa có thì thêm đúng project test đó.

---

## Báo cáo thực thi (dev điền sau khi xong)

Phạm vi lần cuối (2026-12-19): Gắn video chia theo SP, dùng cả hai ô. Đồng bộ / Xoá bản nháp / Auto Upload (kể cả bước Hiển thị bản nháp) chỉ dùng ô Số tiến trình: N tiến trình = N shop cùng lúc, bỏ qua ô SP/tiến trình, mỗi tiến trình làm trọn một shop rồi nhận shop kế, shop chưa xong được giao lại. Mở list shop và tự xoá SP đang bán vẫn một cửa sổ. N = 1 đi đường cũ. Không thêm nút ribbon Hiển thị bản nháp. Không commit.

### Đã làm

- Ribbon: hai ô dưới Tài khoản; tooltip đúng luật mới; nhớ `tu-dong-tien-trinh.json`.
- `CanNhieuTienTrinh`: Gắn video khi N > 1 hoặc K có số; việc chia shop chỉ khi N > 1; Mở list shop / xoá SP đang bán không vào.
- Gắn video N > 1 hoặc có K: đếm SP (`videoList`), chia đều hoặc lô K, worker nhận `itemIds`. Đếm SP một shop lỗi thì dừng bước chuẩn bị, không bỏ shop đó im lặng.
- Đồng bộ / Xoá bản nháp / Auto Upload N > 1: hàng đợi một shop một việc, tối đa N shop cùng lúc, worker làm trọn shop (Upload đủ 4 bước), nghỉ giữa shop. Shop lỗi thường giữ trong hàng để giao lại (tối đa 3 lần); 429/403 tính đã tới lượt, không làm lại. Form Upload nhiều shop truyền N từ ô đã nhớ. Ghép Excel Auto Upload khoá một lượt một lúc vì bộ xuất không an toàn khi nhiều worker gọi cùng lúc.
- Hồ sơ worker `profiles/xem-viec/<slot>/…`, cổng 47831+, gốc tạm và dấu giết riêng. Worker không hỏi đăng nhập Playwright. Dừng đóng hết worker.
- Xoá bản nháp vẫn hỏi xác nhận một lần trên ribbon trước khi mở gì.
- Bảng tiến độ: N > 1 giữ nhiều shop `DangLam`; `KetThuc` đưa mọi dòng còn `DangLam` về `ChuaToi` hoặc kết quả nhớ.

### Lệnh đã chạy (tuần tự)

| Lệnh | Kết quả |
|---|---|
| `dotnet build ShopeeTools.sln` | 0 warning, 0 error |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` | 221 pass, 0 fail |
| `dotnet test tests/Shopee.Suite.Tests --filter RibbonTuDongTests` | 44 pass, 0 fail |
| `dotnet test tests/XuLyDonShopee.Tests` | 2730 pass, 0 fail |
| `dotnet test tests/Shopee.Core.Workspace.Tests --filter VideoServer` | 42 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 59 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 31 pass, 0 fail |
| `node --test extensions/shopee-orders/tests/flow-product-sync.test.mjs` | 24 pass, 0 fail |
| `node --test extensions/shopee-seller-sync/tests/video-core.test.mjs` | 47 pass, 0 fail |
| `dotnet test tests/Shopee.ProductMan.Tests --filter MainViewModelUploadNhieuShopTests` | 24 pass, 0 fail |

Test host giả: Đồng bộ N = 3, 6 shop, không quá 3 shop cùng lúc; K = 50 không đổi cách chia shop; shop lỗi được giao lại, shop đã xong không chạy lại. Auto Upload N = 3 cùng luật. N = 1 K = 50 với Đồng bộ / Xoá bản nháp / Upload vẫn một phiên làn Xem. Xoá bản nháp N = 3 vẫn hỏi xác nhận một lần. Hai file `sync-core.js` trùng byte.

### Chưa xong

- Không chạy Brave thật (plan cấm trong test). Đường worker thật (mở Brave, chép hồ sơ, gắn video / đồng bộ trên shop) chưa được chạy tay.
- Chưa nghiệm thu / phản biện (phiên chính).
- Không commit / push / deploy.

