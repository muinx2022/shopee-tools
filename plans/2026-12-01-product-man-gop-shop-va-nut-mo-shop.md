# Plan: Product Man gộp quản lý shop vào tab Đồng bộ + nút "Mở shop" nhờ app check đơn

- **Ngày:** 2026-12-01
- **Trạng thái:** code xong (3 vòng sửa), chưa commit, chưa thử trên Shopee thật
- **Người lập:** phiên chính · **Người thực thi:** hai `opus-dev` song song (phần S = suite, phần W = workspace) → `nghiem-thu` → `phan-bien`

## 1. Bối cảnh & mục tiêu

User (2026-12-01): trong Product Man, tab "Đồng bộ Shopee" phải liệt kê các shop của phần Xuất Excel; thêm / sửa / xoá shop chuyển sang tab Đồng bộ; click một shop thì phần chi tiết có nút **"Mở shop"**. Shop vào được theo hai lối: trực tiếp hoặc qua tài khoản phụ (subaccount).

User đã chốt: (1) **nhờ app check đơn mở** bằng hồ sơ Brave của nó; (2) subaccount: **app tự bấm "Chi tiết" đúng dòng, không được thì tô sáng dòng đó**; (3) đi **IP của máy**, không proxy.

Hiện trạng: tab Xuất Excel có `Accounts` (file `seller-accounts.json`, gắn Hub bằng `ShopeeShopId`); tab Đồng bộ có `HubShops` (chỉ shop Hub biết). Hai danh sách rời nhau. App check đơn có "Mở list shop" (`AccountsViewModel.MoListShopAsync` → `ChayLatCatAsync` → `OrdersBridgeSession.MoDenDanhSachShopAsync`): mượn hồ sơ (dừng MỌI phiên check đơn), mở Brave có extension Product Man, tới picker hoặc vào thẳng, nhả debugger, để cửa sổ lại; đóng cửa sổ thì check đơn chạy lại. Hai app là hai solution, không tham chiếu nhau.

Code của plan `2026-11-30-dong-bo-sp-sau-check-don.md` CHƯA commit, đang nằm trong cây. Không được làm hỏng (toàn bộ test của nó phải xanh).

## 2. Phạm vi

- S: `suite/orders/**`, `suite/extensions/shopee-orders/**`, `suite/suite/Shopee.Suite/**` + test. W: `workspace/src/Shopee.Upload/**` (chỗ nào buộc phải thì `workspace/src/Shopee.Core/MassUpload/**`) + test.
- KHÔNG: Hub server, extension `shopee-seller-sync`, đăng nhập hộ / điền mật khẩu mới, proxy, `ShowBrowserFeatures` (phần GĐ5 ẩn giữ nguyên, khi bật cờ thì màn Tài khoản cũ y như trước), dữ liệu JSON cũ (không đổi tên trường, không mất trường).

## 3. Hợp đồng giữa hai app (cả hai phần làm ĐÚNG mục này; có test khoá hai phía bằng cùng bộ JSON mẫu)

Named pipe cục bộ, server = app check đơn (Shopee.Suite). Tên: `ShopeeCheckDon.MoShop.v1.` + 16 ký tự hex HOA đầu của SHA256(UTF-8(SID chuỗi của user Windows)). `PipeOptions.CurrentUserOnly` cả hai phía; không mở cổng mạng. Mỗi kết nối: client gửi MỘT dòng JSON UTF-8 kết thúc `\n` (≤ 8 KB), server trả các dòng JSON (≤ 8 KB/dòng) rồi đóng. Trường lạ bỏ qua; `v` khác 1 → kết quả `bad-request`. Không có token, mật khẩu, cookie trong bất kỳ dòng nào.

Yêu cầu: `{"v":1,"op":"query"|"open","sellerShopId":123,"ordersUsername":"sub.a"|null,"ordersName":"Shop A"|null}`. `sellerShopId` bắt buộc > 0. `ordersUsername/Name` lấy từ shop check đơn đã ghép trên Hub (không ghép thì null).

Trả lời: 0..n dòng `{"v":1,"type":"progress","message":"…"}` (chỉ `open`) rồi ĐÚNG MỘT dòng `{"v":1,"type":"result","ok":true|false,"code":"…","message":"…","entry":"truc-tiep"|"subacc"|null,"account":"nhãn tài khoản"|null,"stopsCheck":true|false,"closesWindow":true|false}`.

`code`: `ok` · `opened-unverified` (đã mở nhưng không đọc được shop_info để xác minh, ok=true) · `highlighted` (không tự bấm được, đã tô sáng dòng, ok=true) · `at-picker` (không tô sáng được, cửa sổ ở picker, ok=false) · `not-found` · `ambiguous` · `wrong-shop` · `busy` (lát cắt khác đang giữ cầu nối) · `flash` (gói Flash đang chạy) · `captcha` · `need-login` · `cancelled` · `error` · `bad-request`.

`query` không đổi gì trên máy: trả `ok/not-found/ambiguous/wrong-shop/busy/flash` kèm `entry`, `account`, `stopsCheck` (đang có phiên check đơn), `closesWindow` (đang có cửa sổ để lại sẽ bị đóng).

Một `open` một lúc: `open` thứ hai → `busy`. Client đứt kết nối giữa `open`: server VẪN làm tiếp (cửa sổ là của user), chỉ thôi gửi tiến độ. Hạn client: nối 2 giây, `query` 10 giây, `open` 20 phút (vào thẳng phải chờ user đăng nhập tới 15 phút).

## 4. Phần S — app check đơn

- **S1. Tìm tài khoản (hàm thuần).** Duyệt `account_shops` mọi tài khoản. Khớp theo thứ tự, dừng ở bậc đầu tiên có kết quả: (a) `shop_id` = sellerShopId; (b) `sp_shop_id` = sellerShopId; (c) `shop_login` = `ordersUsername` (Ordinal, bỏ hoa thường). Một bậc ra hơn một tài khoản → `ambiguous`. Không bậc nào → `not-found` với câu hướng dẫn (chạy check đơn tài khoản đó một lần, hoặc ghép shop trong Product Man). Bậc (c) mà dòng đã có `shop_id`/`sp_shop_id` KHÁC sellerShopId → không nhận (ghép sai) → `wrong-shop`. `entry` theo `KieuDangNhap`.
- **S2. Lối mở.** Dùng lại `ChayLatCatAsync` (tenViec "Mở shop", `accountIdChiDinh`, `doVaoLuoiShops: true`, `choPhepVaoThang: true`) — KHÔNG viết đường mượn hồ sơ thứ hai, không đổi thứ tự ba bước, không đóng cửa sổ khi xong. `ChayLatCatAsync` nay từ chối im lặng khi bận: phần S phải biết kết quả thật (bị từ chối / huỷ / lỗi / chạy xong) mà không đổi hành vi các lát cắt khác. "Mở list shop" (nút cũ) giữ nguyên từng lệnh: chuỗi `[readShopList, detachDebugger]` không đổi, test cũ xanh.
- **S3. Sau khi tới picker (subacc).** Tìm dòng trong danh sách vừa đọc: `rowKey` = sellerShopId; không có thì `login` = nhãn khớp ở S1, phải duy nhất. Không thấy → `at-picker`. Gửi `openShopDetail` (đường cũ, trusted click). Mở được → `readSyncShop` (đã có) đọc `shop_info` trên tab shop: `shop_id` = sellerShopId → `ok`; khác → `closeShopTab`, trả `wrong-shop` (không để user đứng trong shop sai); không đọc được → `opened-unverified`. Mở không được (gói `error`, hết giờ) → gửi lệnh mới `highlightShopRow {rowKey}`: về picker, cuộn tới dòng, viền + nền nổi bật (chỉ CSS), trả `pageData kind:"shopHighlighted" {ok}`; được → `highlighted`, không → `at-picker`. Captcha → `captcha`, không thử tiếp. MỌI lối ra để cửa sổ lại đều nhả debugger (cả tab picker lẫn tab shop).
- **S4. Vào thẳng.** Đi đúng `MoDenDanhSachShopAsync`; đọc được shop thì so `shop_id` với sellerShopId: khác → `wrong-shop`. Chờ đăng nhập thì gửi progress.
- **S5. Server pipe.** Dựng sau `MainViewModel` ở `OrdersModuleHost`, dừng ở `StopAsync`; lỗi dựng pipe chỉ ghi log, app vẫn chạy. Mọi việc chạm ViewModel marshal về UI thread. Nhiều kết nối nối tiếp được, một client xấu (không gửi gì, gửi quá 8 KB, JSON hỏng) không treo server (hạn đọc 5 giây). Lỗi bất ngờ → `error`, không chết app.
- **S6. Hub / lệnh khác.** Flash đang chạy → `flash`. Lát cắt khác → `busy` kèm tên việc. Không đụng lịch KM/Combo/Flash, không bật cờ nhường.

## 5. Phần W — Product Man

- **W1. Danh sách gộp ở tab Đồng bộ.** Cột trái hiện: (nhóm 1) mọi shop trong `Accounts` (kể cả shop tắt, hiện mờ; shop chưa gắn / chưa đồng bộ ghi rõ "chưa gắn shop Shopee" / "chưa đồng bộ"); (nhóm 2) shop Hub có mà không shop nào trong `Accounts` gắn: "Đã đồng bộ, chưa thêm vào danh sách". Một shop Hub bị hai `Accounts` gắn thì cả hai dòng đều hiện và cùng trỏ shop Hub đó. Làm mới Hub giữ nguyên dòng đang chọn (theo Id shop app, hoặc shop_id với nhóm 2) và không tự nhảy shop.
- **W2. Chuyển thêm / sửa / xoá.** Nút Thêm, Bật/Tắt, Xoá, "Nhập shop từ BigSeller" sang cột trái tab Đồng bộ. Cột giữa (chi tiết) đầu trang: Nhãn, Bật, chọn shop Shopee đã đồng bộ, ô `shop_id`, dòng trạng thái gắn (chuyển từ tab Xuất Excel). Dòng nhóm 2: nút "Thêm vào danh sách" tạo shop mới (nhãn = tên shop, gắn sẵn shop_id). Xoá chỉ gỡ khỏi danh sách app, câu hỏi nói rõ SP trên Hub / Shopee không bị xoá; xong dòng rơi về nhóm 2 nếu Hub có. Chưa lưu vẫn báo "● Có thay đổi chưa lưu" như cũ. Tab Xuất Excel: cột trái chỉ còn chọn shop (không thêm / xoá / bật tắt), chi tiết bỏ khối đã chuyển, có dòng "Sửa shop ở tab Đồng bộ Shopee" bấm được. Khi `ShowBrowserFeatures` = true: giữ nguyên màn cũ đầy đủ.
- **W3. Chọn.** Chọn dòng nhóm 1 → `Selected` = shop app đó và `SelectedHubShop` = shop Hub đã gắn (hoặc null: lưới SP trống kèm câu hướng dẫn, mọi nút xoá/ghép khoá). Chọn dòng nhóm 2 → `SelectedHubShop`, `Selected` không đổi. Đổi `Selected` ở tab Xuất Excel → dòng tương ứng ở tab Đồng bộ đổi theo. Không vòng lặp sự kiện, không đọc SP hai lần cho một lần chọn. Sửa `shop_id` của dòng đang chọn → `SelectedHubShop` theo NGAY; **đang có SP được tick để xoá mà shop Hub đổi thì bỏ tick hết** (luật cũ ở `OnSelectedHubShopChanged`), không bao giờ tạo yêu cầu xoá cho shop khác với shop đang hiện. Nút Xoá / Bật-Tắt / ô sửa khi đang chọn dòng nhóm 2 phải khoá, không được tác động lên `Selected` ẩn.
- **W4. Nút "Mở shop"** ở đầu chi tiết, bật khi dòng có shop_id hợp lệ. Bấm: gọi `query`; không nối được → "Mở app Shopee Check Đơn rồi bấm lại" (không tự mở app); `not-found/ambiguous/wrong-shop/busy/flash` → hiện message; `ok` → nếu `stopsCheck` hoặc `closesWindow` thì hỏi xác nhận (nói rõ check đơn dừng tới khi đóng cửa sổ / cửa sổ đang mở sẽ bị đóng); rồi `open` chạy nền, hiện tiến độ và kết quả dưới nút, đang chạy thì nút khoá; đổi shop không huỷ, kết quả ghi rõ tên shop. Dưới nút hiện lối vào (Trực tiếp / Qua tài khoản phụ …) sau lần `query` gần nhất. Đóng app giữa chừng không treo.
- **W5.** Client pipe nằm sau interface để test tiêm bản giả; không log nội dung nhạy cảm.

## 5b. Vòng sửa 1 (sau nghiệm thu 27/27 và phản biện 5 VỪA, 2026-12-01; chỗ nào khác mục 3–5 thì theo mục này)

Phần S:
- **X1 (V1, phần thuộc việc này).** `stopsCheck` = true khi có phiên đang chạy/xếp hàng HOẶC có lượt hoãn chạy lại check đơn đang sống của bất kỳ tài khoản nào; message của `query` nói rõ lượt hẹn lúc mấy giờ. KHÔNG sửa `ChayLaiCheckDonSauKhiChoAsync` / `DaNhuongXongChoGoiFlashAsync` (lỗi gốc, chờ user quyết).
- **X2 (V2).** KHÔNG sửa `MuonHoSoAsync` (lỗi gốc, chờ user quyết). Câu `busy` khi không mượn được hồ sơ mà đang còn cửa sổ để lại: không nói "chưa mở gì" trơn, nói thêm cửa sổ của tài khoản cũ còn mở và có thể máy khác chạy tài khoản đó.
- **X3 (V3).** Câu `not-found`: nêu trước "ghép shop với check đơn trong Product Man (Dùng gợi ý / Ghép)", nói rõ chạy check đơn một lần chỉ có tác dụng với tài khoản vào thẳng, còn tài khoản phụ thì đồng bộ SP một lần cũng được.
- **X4 (V4).** Extension: số thế hệ cho `openShopDetail`; `highlightShopRow` và `detachDebugger` tăng thế hệ; `openShopDetail` kiểm ngay trước `trustedClick`, ngay trước `nhoTabShop`/`ensureDbg` và trước mỗi lần gửi kết quả; thế hệ cũ thì thôi lặng (không click, không attach, không `error`). Tab shop lỡ mở sau khi đã bỏ thì đóng tab đó. Vòng check đơn không đổi chuỗi lệnh.
- **X6. Xác minh shop chắc hơn.** Sau `openShopDetail`, đọc `shop_info` lặp (cách ~1,5 giây, tối đa ~12 giây, mỗi lần một token): chỉ `ok` khi HAI lần liên tiếp đều = sellerShopId; hai lần liên tiếp đều ra cùng một id khác → `wrong-shop` (chờ ít nhất 5 giây kể từ lần đọc đầu rồi mới kết luận sai, phòng phiên chưa chuyển); còn lại → `opened-unverified`. Captcha giữa chừng → `captcha`. Huỷ được ngay.
- **X7 (nhẹ).** Mọi message/progress gửi ra pipe bỏ phần `?query` và `#hash` của URL. Server dựng pipe hỏng (bản thứ hai đang chạy) thì thử lại mỗi 30 giây. `wrong-shop` của subacc không đóng được tab, `at-picker`, `captcha`, `need-login` nói check đơn còn dừng tới khi đóng cửa sổ (khi `stops`). Không còn Process sống thì không nói "cửa sổ để ở…". `PhanTichDongTraLoi` nhận thiếu trường như client. Sửa thụt lề `OrdersBridgeSession.cs` dòng chèn. Test cho hai thử phá chưa đỏ (trùng rowKey, `pk !== "ok"`).

Phần W:
- **X5 (V5).** Test: đổi dòng và sửa `shop_id` trong lúc `query` treo và lúc hộp xác nhận mở → `open` gửi đúng shop đã hỏi; nếu shop_id của dòng ĐÃ đổi so với lúc query thì KHÔNG gửi `open`, báo "shop_id vừa đổi, bấm lại".
- **X8 (V3 biến thể).** Dòng có `OrdersShopId` mà không tra được username (danh sách chưa tải): không gọi pipe, báo bấm Làm mới.
- **X9 (nhẹ).** Sửa nhãn → tiêu đề chi tiết đổi theo. Xoá shop ở tab Đồng bộ: chọn dòng nhóm 2 vừa rơi nếu có, không thì bỏ chọn, KHÔNG nhảy sang shop kế (tab Xuất Excel vẫn chọn shop kế như cũ, hai thứ không kéo nhau). ListBox: `IsSynchronizedWithCurrentItem="False"` và không để ListBox tự xoá lựa chọn khi dòng nhóm 2 chuyển thành nhóm 1 (test trên cửa sổ thật). Thông báo yêu cầu xoá kèm tên shop + shop_id và bị xoá khi đổi shop. Kết quả Mở shop nhắc check đơn còn dừng khi `StopsCheck` và cửa sổ còn. Câu `wrong-shop` theo `entry`: vào thẳng thì nói cửa sổ ĐANG ở shop khác. Câu `not-running` do quyền: thêm "hoặc hai app chạy khác quyền (một bên quyền admin)".

## 5c. Vòng sửa 2 — hai lỗi gốc trong app check đơn (user duyệt gộp vào plan 2026-12-01: "sửa luôn đi, cả 2 lỗi"; bỏ dòng cấm ở X1, X2)

- **Y1 (gốc của V1): lượt hoãn chạy lại check đơn không được đè cửa sổ để lại.** `ChayLaiCheckDonSauKhiChoAsync`, ở lối mở thật (sau khi nhường xong và kiểm lại huỷ / chủ lượt), chạy MỘT khối nguyên tử trên UI thread:
  - Cầu nối lại bận (`DangChayFlashHoacCauNoi`, vd user vừa bấm Mở shop) → quay lại vòng nhường, không mở, chưa rút khỏi từ điển.
  - `CuaSoXemDangMo` → **chuyển giao**: rút lượt (`RutLuotHoan`), xoá mốc, thêm id vào `_dsTkDaDung`, ghi MỘT dòng log "tới giờ chạy lại nhưng cửa sổ đang mở, đóng cửa sổ là chạy"; KHÔNG gọi `ChayLaiPhienCheckDon`. Đóng cửa sổ (nút, X, lát cắt khác) thì `TraHoSo` chạy lại như mọi phiên đã tạm dừng.
  - Không có cửa sổ → như cũ.
  - Kiểm huỷ / chủ lượt nằm TRONG khối đó: user bấm Dừng ở bất kỳ thời điểm nào (trước, trong, sau chuyển giao; Dừng đã chọn, Dừng tất cả, Dừng, hub `stop-all`) thì tài khoản đó KHÔNG tự chạy lại. Không mất lượt: cửa sổ đóng đúng lúc chuyển giao vẫn phải chạy lại đúng MỘT lần. Không chạy đúp khi TraHoSo và lượt hoãn cùng có id.
  - Nhịp Flash: sau chuyển giao mốc đã xoá, gói mới vẫn bị chặn bởi `CuaSoXemDangMo` như hiện nay. Lượt KM/Combo đêm đóng cửa sổ như hiện nay thì các id đã chuyển giao vẫn được chạy lại ở `TraHoSo` cuối lượt (đúng luật hoãn khung đêm).
  - `stopsCheck` (X1) tính thêm `_dsTkDaDung` khác rỗng.
- **Y2 (gốc của V2): không nhả khoá cửa sổ đang mở trước khi chắc có khoá mới.** `MuonHoSoAsync`: bỏ bước nhả sớm ở đầu; sau khi phiên dừng hẳn và chờ `_luotNhaKhoaCuoi`: xin khoá mới; ĐƯỢC và khác login cũ → nhả khoá cũ (nối vào chuỗi `_luotNhaKhoaCuoi`, có chờ, đúng một lần); ĐƯỢC và cùng login (bỏ hoa thường) → KHÔNG nhả (DELETE theo tài khoản + máy sẽ xoá đúng dòng vừa cấp); KHÔNG ĐƯỢC / hết hạn / huỷ / ném → khoá cũ còn nguyên, `_loginKhoaXem` và `_dangGiuKhoaXem` vẫn chỉ khoá cũ, đóng cửa sổ cũ thì nhả đúng khoá cũ đúng một lần.
  - Huỷ/ném giữa lúc xin khoá mới (không rõ Hub đã cấp chưa): nhả bù khoá MỚI (khác khoá cũ), không đụng khoá cũ, không có DELETE nào còn bay khi lượt sau xin.
  - Cửa sổ cũ bị user đóng (hoặc chết) trong lúc đang xin khoá mới: không rò khoá cũ, không nhả khoá mới vừa xin, `TraHoSo` do đóng cửa sổ không được chạy lại check đơn đè lên lượt mượn đang diễn ra.
  - Không giữ khoá nào / hook null / cùng tài khoản: hành vi như cũ. Thứ tự (1) dừng phiên → (2) xin khoá → (3) đóng cửa sổ cũ KHÔNG đổi.
  - Câu X2 đổi lại: cửa sổ tài khoản trước vẫn mở và VẪN giữ khoá.
- Mọi test Flash/KM/Combo/Mở list shop hiện có phải xanh NGUYÊN (không sửa test cũ trừ khi nó khoá đúng hành vi lỗi; nêu từng cái). Không đổi lịch, trần 90 phút, cờ nhường, câu log cũ.

## 5d. Vòng sửa 2, phần còn lại (từ phản biện vòng 1; làm cùng 5c)

Phần S:
- **Z1 (M1).** Với Y1, câu hẹn giờ phải đúng: "Check đơn đang hẹn chạy lại lúc HH:mm. Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy lúc HH:mm." Câu "đang tạm dừng cho tới khi đóng cửa sổ" chỉ dùng khi lượt này thật sự đã dừng phiên.
- **Z2 (M2).** Extension: `openShopDetail` bị thay bởi `openShopDetail` MỚI thì thôi ngay: không canh tab, không đóng tab, không nhả debugger, không đụng `shopTabId`. Bị `highlightShopRow` bỏ thì `highlightShopRow` CHỜ lệnh cũ thôi hẳn (gồm canh 4 giây và đóng tab lỡ mở) rồi mới tô và trả kết quả; hạn C# của chặng tô sáng đủ cho quãng chờ này. Sau khi user được giao cửa sổ không còn ai đóng tab. `detachDebugger` cũng chờ tương tự (có trần) trước khi nhả, vẫn không gửi phản hồi. Chuỗi lệnh "Mở list shop" không đổi, không chậm thêm khi không có lệnh cũ.
- **Z3 (M4).** Kết quả `open` thêm trường tuỳ chọn `windowOpen: true|false|null` (v vẫn 1, trường lạ bỏ qua). `stopsCheck` của kết quả `open` = check đơn CÒN đang bị dừng vì cửa sổ này (không còn cửa sổ thì false).
- **Z4 (M6).** `LamSachUrl`: cắt trọn tới hết chuỗi không-khoảng-trắng sau `?`/`#` của mọi URL có scheme bất kỳ hoặc host trần có đường dẫn (gồm ký tự `)`, `]`, `}`, `'`, `|`); không cắt dấu `?`/`#` trong câu thường.
- **Z5 (M7).** X6: dòng được chọn theo NHÃN thì kết luận ĐÚNG cũng phải qua mốc 5 giây và hai lần liên tiếp; chọn theo `rowKey` thì như cũ.
- **Z6 (M8).** Test giữ luật "không đóng tab picker" (shop mở cùng tab picker), gỡ ra phải đỏ.

Phần W:
- **Z7 (M1).** Hộp xác nhận hiện message của `query` (đã làm sạch dòng mới, tối đa 400 ký tự) khi có lượt hẹn.
- **Z8 (M3).** Thông báo yêu cầu xoá và việc đọc lại trạng thái so theo `ShopId`, không theo đối tượng; chốt an toàn "shop đã đổi" trước khi GỬI yêu cầu giữ `ReferenceEquals` hoặc chặt hơn. "Làm mới" giữa lúc tạo/huỷ yêu cầu không làm mất thông báo (kể cả lỗi) của cùng shop.
- **Z9 (M4).** Đọc `windowOpen`: false thì không nói "tìm shop trong cửa sổ", "check đơn còn dừng", "nhìn tên shop trên cửa sổ"; thiếu/null thì như cũ. Không nhắc trùng câu server.
- **Z10 (M5).** X8 chỉ chặn khi danh sách shop check đơn tải lỗi hoặc chưa tải; đã tải mà ghép trỏ tới id không còn thì gửi `null` và nếu `not-found` thì nhắc "shop check đơn đã ghép không còn, ghép lại".
- Cập nhật bộ JSON mẫu hai phía cho `windowOpen`.

## 5e. Vòng sửa 3 (user duyệt "Sửa vòng 3" 2026-12-01; từ phản biện và nghiệm thu lượt cuối)

Phần S:
- **N1 (NẶNG).** Đang có lát cắt (`_bridgeRunning`) thì MỌI đường đóng cửa sổ (`DongCuaSoXemVaBao`, `Stop`, Dừng đã chọn / tất cả, hub `stop-all`) chỉ huỷ token + đóng cửa sổ, KHÔNG gọi `TraHoSo`: `finally` của `ChayLatCatAsync` gọi sau khi mọi lượt nhả bù đã xong. Không có lát cắt thì như cũ. Bất biến phải giữ và có test ghi chuỗi acquire/release/Start theo thứ tự: **không DELETE nào của một login được gửi SAU khi phiên của login đó đã xin khoá**, trong mọi thời điểm bấm đóng (chờ phiên dừng, đang xin khoá, khoá vừa được, đang phóng Brave, thân đang chạy, trong finally), cho cùng tài khoản và khác tài khoản, Hub nhanh / chậm / ném. Phiên đã dừng vẫn được chạy lại đúng một lần; tài khoản bị Dừng thì không.
- **N2.** ▶ Chạy / Chạy đã chọn / Truy cập TK / hub `run` (nhánh mở thẳng) bỏ lượt hẹn của đúng tài khoản đó trước `Sessions.Start` (ghi MỘT dòng log riêng, không dùng câu "sẽ KHÔNG tự mở lại"). `MuonHoSoAsync` dừng một phiên ĐANG CHẠY THẬT mà tài khoản còn lượt hẹn sống thì lượt hẹn đó cũng bị bỏ (phiên thật thắng): đóng cửa sổ là chạy lại ngay. Lượt hẹn của tài khoản KHÔNG có phiên đang chạy thì giữ nguyên. Luật "mốc sớm nhất thắng" và lượt hub mốc-bây-giờ không đổi.
- **N3.** Quá trần nhường 90 phút: khối nguyên tử trên UI; còn là chủ lượt, chưa huỷ, và (`_bridgeRunning` hoặc `CuaSoXemDangMo`) → chuyển giao vào `_dsTkDaDung` (rút lượt, xoá mốc, một dòng log), `TraHoSo` cuối lát cắt / đóng cửa sổ lo chạy lại; không thì bỏ như cũ. Vẫn KHÔNG mở đè.
- **N4.** `MuonHoSoAsync` không `Clear()` cả tập `_dsTkNguoiDungDungTay`: chỉ gỡ những id mà lượt này vừa dừng phiên đang chạy; id đã được user bấm Dừng sau chuyển giao vẫn còn hiệu lực. Không để id ở lại tập vĩnh viễn (mọi lối ▶ Chạy gỡ id; `TraHoSo` dọn).
- **N5.** `stopsCheck` của KẾT QUẢ `open` chỉ tính phiên thật sự bị dừng (`DangCoPhienThatSuDung`); `query` giữ như cũ và thêm trường tuỳ chọn `pendingRun: "HH:mm"|null` (v vẫn 1) cho lượt hẹn.
- **N6.** `LamSachUrl`: host không TLD, IP, có cổng, có hoặc không đường dẫn (`localhost:47821/?t=S`, `127.0.0.1:80/a?token=S`, `banhang.shopee.vn?token=S`). Không cắt câu thường ("được không? thử lại", "shop A#1").
- **N7.** Log của handler `Exited` ghi đúng tài khoản (lấy email trước khi xoá `_pocAccountId`). **N8.** Vòng `while(true)` kiểm `ct` khi UI không trả lời.

Phần W:
- **N9.** Hết hai warning xUnit1031 (`MainViewModelProductManTests.cs:1355`, `MainViewModelShopListTests.cs:494`) mà không yếu test. **N10.** Test khoá ca "danh sách shop check đơn CHƯA tải lần nào" tách khỏi "tải lỗi". **N11.** Hộp xác nhận: chỉ ghi "Check đơn đang chạy sẽ DỪNG…" khi không phải chỉ-có-lượt-hẹn (đọc `pendingRun`: có mà không có phiên chạy thì thay bằng câu giờ hẹn); server cũ không có trường thì như cũ. Để W biết, `query` có thêm trường tuỳ chọn `running: true|false|null` (có phiên thật sự đang chạy / xếp hàng / đã bị tạm dừng). Cập nhật mẫu JSON hai phía.

## 6. Tiêu chí nghiệm thu

- [ ] Build `suite/ShopeeSuite.sln` và `workspace/ShopeeWorkspace.sln` + `Shopee.Upload` + `Shopee.Upload.Tests` Debug: 0 error, không thêm warning so với mốc.
- [ ] Test suite (orders, Core, Suite có lọc) và workspace (Upload, Core) không đỏ thêm; node `shopee-orders` xanh, có test `highlightShopRow`.
- [ ] Test S1 ma trận; S3 mọi nhánh trên `BridgeTestRig` (ok, wrong-shop đóng tab, unverified, highlighted, at-picker, captcha; debugger nhả ở mọi lối); "Mở list shop" cũ giữ nguyên chuỗi lệnh.
- [ ] Test pipe thật (tên riêng cho test): một dòng hỏng, quá 8 KB, client im, client đứt giữa `open`, `open` thứ hai → `busy`; bộ JSON mẫu dùng chung hai phía khớp từng trường.
- [ ] Test W1–W4 trên ViewModel với Hub giả + pipe giả, gồm: làm mới không nhảy shop, xoá rồi rơi nhóm 2, đổi shop_id khi đang tick xoá, đọc SP đúng một lần, `ShowBrowserFeatures` = true giữ màn cũ. XAML nạp được (test dựng cửa sổ nếu dự án có khuôn), không lỗi binding mới.
- [ ] JSON `seller-accounts.json` cũ nạp–lưu không mất trường.
- [ ] Thử phá mỗi nhóm luật an toàn (wrong-shop, ambiguous, bỏ tick khi đổi shop, một `open` một lúc) đều đỏ.
- [ ] `git status`: không file ngoài phạm vi; không đụng `bin/Release`, `suite/artifacts`.

## 7. Rủi ro & lưu ý

- Mở nhầm shop là hỏng nặng nhất: user có thể xoá SP ở shop sai. Không chắc thì không vào, vào rồi thấy sai thì đóng tab.
- Chưa kiểm được: `data-row-key` của picker có phải `shop_id` không (S3 có đường lui theo login); `openShopDetail` dùng chrome.debugger nên Brave hiện thanh "đang gỡ lỗi" thoáng qua như "Mở list shop" hiện nay.
- User đang chạy `ShopeeUpload.exe` (bin\Release) và `ShopeeHarvest.exe`: chỉ build Debug, không kill.

---

## Báo cáo thực thi

- 2026-12-01: code xong phần S và W, 3 vòng sửa (X, Y/Z, N).
- Nghiệm thu vòng 3: 28/29; mục chưa đạt là 1/3 lượt trọn bộ orders treo ở 12 bài WPF, bản vòng 2 cũng treo 1/7 lượt ở đúng các bài đó (sổ P-20261201-12).
- Phản biện vòng 3: (a) dùng được, không còn lỗi NẶNG/VỪA do việc này. Mô phỏng ngẫu nhiên: đè cửa sổ 0 (bản trước 25), rò khoá 0 (2), mất khoá 0, chết im 0.
- Phiên chính tự chạy trên mã cuối: suite build 0/0; orders 3379/3380; Suite 117/118 (loại `GuongLatCatQuaHookTests`); Core 465 + 4 skip; Product Man 481/481. Hai bài đỏ là `MoListShopTests.PhienRoiLoi_…`, `KmVongBonTests…` (có từ mốc).
- Hồi quy của plan 2026-11-30 phát hiện ở vòng này và đã sửa: dòng nghỉ giữa vòng trong `AccountSession.cs` làm đỏ `FlashGoiKheNghiTests.ThoiDiemVongKe_…` (lớp bị loại khỏi mọi lượt chạy trước).
- Chưa kiểm: Shopee, Brave, Hub thật; hai máy; hai app khác quyền.
