# Plan: Dừng được Auto Upload, hết vòng thì báo hết

- **Ngày:** 2026-12-18
- **Trạng thái:** xong code, chưa commit. Nghiệm thu vòng 2 và đọc lại lỗ finally đều không thấy lỗ logic cần vá thêm.
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

Ảnh 15:04, tab Product Man → Upload nhiều shop, shop `alina99.store`, file «Sản phẩm sản giày nữ - 77 shops.xlsx». Log đã có câu tổng kết:

`Upload sản phẩm xong 0/1 shop, lỗi 1: Alina Store1 (Upload xong 1/1 file (1 thành công). | Lỗi hiển thị bản nháp: 2 vòng liền không SP nào rời danh sách bản nháp — Shopee báo: Không thể hiển thị 2 sản phẩm do hệ thống xảy ra lỗi…)`

Người dùng: bấm **Dừng** mãi không ăn. Khi vòng hiển thị đã hết, vẫn phải bấm Dừng thì lượt mới chịu hết. Hết vòng thì phải **báo đã hết** và tắt trạng thái đang chạy, không cần Dừng.

Hai lỗ, không phải một:

1. **Dừng không đóng Brave thật.** Nút Dừng của form (`MainViewModel.UploadNhieuShop.DungUploadNhieuShop`) huỷ `_uploadNhieuShopCts` rồi `CloseListShop` → `XemLaneHost.DongListShop` → `DungCoChoXoaLive` → `HuyQuanLySp` + `DongCuaSoHoSoXem`. `DongCuaSoHoSoXemCu` chỉ `Process.Kill(entireProcessTree)` trên handle app đã giữ. Brave tách cửa sổ thật sang PID khác; handle launcher đã `HasExited` thì Kill bị bỏ qua, cửa sổ mồ côi và vòng trong trang cứ chạy. Check đơn và Marketing đã có đường đúng: `OrdersBridgeSession.DongTrinhDuyetSach` = Kill handle **rồi** `BrowserProfileGuard.FreeProfile` theo `--user-data-dir`. Làn Xem không gọi đường đó. Bấm lại cũng trúng handle đã chết. `BrowserProfileGuard` là `internal`; project XemLane production **không** có `InternalsVisibleTo` (chỉ `Shopee.ProductMan.XemLane.Tests`). Phải đi qua API public của session.

2. **Hết vòng hiển thị mà lượt app chưa kết thúc.** `content.js` `startPublishRun`: `runPublishUi` trả về (đã hết bản nháp / 2 vòng liền không SP rời list / trần / dừng) thì vòng UI **đã xong**, nhưng `writePublishResult` nằm trong `finally` **sau** đồng bộ lại Hub (429 thì chờ 90 giây × tối đa 2 lần, `syncOnce` không hạn). Suốt lúc `publishFinalizing === true`, `app-drive.js` `publishStatus` thấy `publishGet().running` và trả `done: false`. App (`AwaitSellerAppAsync`, im lặng 15 phút, trần 3 giờ) coi mỗi gói `ok: true` là còn sống nên không hết hạn im lặng. `stopPublish` gọi `uiPublish.stop()` — lúc này `uiPublish.running` đã false nên trả «Không có lượt hiển thị nào đang chạy», vòng đồng bộ Hub không nhìn cờ dừng. `flow-seller-app.js` `chot` trả ngay khi `run.huy` và **không** gửi `sellerAppKetQua` cho `publishDrafts` (chỉ `deleteLive` gửi gói dừng). Đứt socket cũng không làm `AwaitSellerAppAsync` ném. Thành ra hết vòng rồi người dùng vẫn thấy đang chạy, và Dừng không cắt được đoạn còn lại.

Mục tiêu: bấm Dừng thì lượt C# huỷ **và** Brave của hồ sơ xem thật sự chết. Vòng hiển thị kết thúc (hết bản nháp, 2 vòng không tiến, vượt hạn, lỗi, hoặc dừng) thì app nhận kết quả **ngay**, hiện câu đã hết / lý do, tắt `UploadNhieuShopDangChay`. Không chờ đồng bộ Hub. Không cần bấm Dừng để «cho xong».

## 2. Phạm vi

- **Làm:**
  - Đóng cửa sổ xem (Dừng form, Dừng ribbon, Đóng list shop) gọi `DongTrinhDuyetSach` trên phiên đang giữ, và khi phiên đã được thả (cửa sổ để lại sau lượt) vẫn giải phóng đúng hồ sơ xem đã mở.
  - `publishStatus` trả `done: true` ngay khi đã có kết quả cuối, không bị `running` / `hasRun` che.
  - Ghi kết quả hiển thị **trước** đồng bộ Hub. Đồng bộ Hub không giữ lượt app. Dừng trong lúc đồng bộ thì cắt vòng chờ đó.
  - `sellerAppStop` / `run.huy` của `publishDrafts` vẫn gửi một gói `sellerAppKetQua` «đã dừng» để app không ngồi chờ im lặng.
- **Không làm:**
  - Không đóng cửa sổ khi lượt **tự** chạy hết. Luật cũ giữ: hết shop thì cửa sổ list shop ở lại cho người xem. Chỉ Dừng / Đóng list shop mới giết Brave.
  - Không đổi luật 2 vòng không tiến, không đổi `deleteUiStep`, không đổi `waitRefreshed`.
  - Không đụng check đơn, Marketing, cổng 47821/47823.
  - `FreeProfile` làn Xem không được match `shopee-orders` (không giết Brave check đơn). Chỉ hồ sơ của phiên xem này.
  - Không commit, không push.

## 3. Các bước thực hiện

1. **Đóng Brave thật khi Dừng.** Trong `XemLaneHost.DongCuaSoHoSoXem` / `DongCuaSoHoSoXemCu`:
   - Huỷ token **trước** (giữ nguyên `HuyQuanLySp`), rồi giải phóng hồ sơ.
   - Còn `_xemPhien`: gọi `DongTrinhDuyetSach()` (public, đã Kill + quét `--user-data-dir` của chính phiên, `alsoMatchBridgeExtension: false`).
   - Sau lượt, `_xemPhien` bị gán null nhưng cửa sổ còn: lúc `TaoPhienCauNoi` nhớ đường hồ sơ (`BrowserProfilePaths.ForAccountXem`) vào field của host. Thêm một hàm **public** trên `OrdersBridgeSession` (ví dụ `GiaiPhongHoSoXem(string userDataDir, Action<string>? log)`) gọi `BrowserProfileGuard.FreeProfile(userDataDir, alsoMatchBridgeExtension: false, log)` — **không** bản theo `LanCauNoi` có `DauGiet` cả máy, kẻo đụng nhầm cửa sổ khác. `DongCuaSoHoSoXemCu` gọi hàm đó bằng đường đã nhớ khi không còn session. Vẫn Kill handle nếu `HasExited == false`.
   - Xong thì quên chủ cửa sổ như hiện tại (`_xemCuaSo`, `_xemTaiKhoan`, cờ xoá).
   - Đừng chặn việc huỷ token bằng việc dọn hồ sơ: token huỷ xong rồi mới dọn. Dọn có thể vài giây (PowerShell trong `FreeProfile`, trần ~10 giây). Chấp nhận gọi đồng bộ trên luồng nút, giống check đơn.

2. **Hết vòng thì app biết ngay.** `extensions/shopee-seller-sync/app-drive.js` `publishStatus`: đọc `PUBLISH_RESULT_KEY` **trước** nhánh `g.running` / `g.hasRun`. Có `res.done === true` và `res.at >= startedAt` của `PUBLISH_KEY` thì trả `done: true` (success / reason / text / loai) như nhánh hiện có. `running` hay `hasRun` không được nuốt kết quả này.
   - `content.js` `startPublishRun`: ngay sau `runPublishUi` (và nhánh catch), `clearPublishRun`, tắt `uiPublish.running`, **ghi `writePublishResult` ngay** với `ok` / `stopped` / `reason` / `text` = `buildPublishUiSummary`. Rồi mới đồng bộ Hub. Đồng bộ xong thì được cập nhật chữ trên bảng nổi; **không** được xoá hoặc lùi `at` của kết quả đã ghi (app đã có thể đọc gói đầu). Nếu cần ghi lại bản có thêm dòng đồng bộ, `at` mới phải vẫn `>= startedAt` và `done: true`.
   - Vòng `for` chờ 90 giây phải thoát khi đã có lệnh dừng (cờ riêng, vì `uiPublish.running` đã false). `stopPublish`: đang `publishFinalizing` thì bật cờ đó và trả `ok: true`, không trả «không có lượt».

3. **Gói dừng cho publishDrafts.** `extensions/shopee-orders/flow-seller-app.js`: khi `run.huy` cắt vòng hỏi trạng thái của `publishDrafts` mà chưa `daGui`, gửi một `sellerAppKetQua` `{ ok: false, viec: "publishDrafts", tomTat: "đã dừng theo yêu cầu", loai: "other" }`. Có thể gửi từ `doSellerAppStop` (cùng kiểu `deleteLive` nhưng **không** chờ 60 giây — hiển thị không phải lô xoá) hoặc ngay trước `return` khi `run.huy`, miễn là đúng một gói, đúng token. `chot` đang `return` khi `run.huy` nên đừng dựa vào `chot` trừ khi nới điều kiện có chủ đích và không gửi đôi.

4. **Câu người dùng thấy.** Không bịa câu mới nếu `CauTongKet` đã chạy tới. Bảo đảm lượt trả về ngay với tóm tắt sẵn có (`Lỗi hiển thị bản nháp: …` hoặc `Hiển thị bản nháp: đã hết bản nháp`). Trạng thái form `UploadNhieuShopTrangThai` và cờ `UploadNhieuShopDangChay` tắt trong `finally` như hiện tại — việc cần sửa là `RunAutoUploadAsync` phải return, không ngồi trong `AwaitSellerAppAsync`. Nếu câu tổng kết chưa chứa chữ đã hết / lý do dừng của vòng, thêm vào **tóm tắt shop** từ `tomTat` extension đã gửi, đừng thêm hộp thoại.

5. **Test.**
   - `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs`: thêm ca `publishStatus` trả `done: true` khi đã có result dù `publishGet` báo `running: true` hoặc `hasRun: true`.
   - Test `flow-seller-app` nếu đã có file (tìm `doSellerAppStop` / `publishDrafts` trong `extensions/shopee-orders`): huy giữa `publishDrafts` vẫn có đúng một gói `sellerAppKetQua` dừng. Chưa có file thì thêm ca nhỏ cạnh test sẵn, đừng dựng harness mới nếu cái cũ đủ.
   - `dotnet test tests/Shopee.ProductMan.XemLane.Tests` (một project, không song song cả solution): Dừng / Đóng list shop khi handle đã exit vẫn gọi giải phóng hồ sơ (seam: session giả hoặc đếm lần gọi `DongTrinhDuyetSach` / hàm public mới). Không được giết hồ sơ check đơn.
   - Nếu sửa `OrdersBridgeSession`, chạy thêm `dotnet test tests/XuLyDonShopee.Tests` chỉ khi project đó compile vì chữ ký public đổi; ưu tiên test mới nằm ở XemLane.Tests nếu gọi được hàm public mà không cần Brave.

## 4. Tiêu chí nghiệm thu

- [ ] Dừng khi `Process.HasExited == true` vẫn quét và giết Brave theo đúng thư mục hồ sơ xem của phiên. Không match `shopee-orders`.
- [ ] `publishStatus` thấy result `done` thì trả `done: true` dù `publishGet().running` hoặc `hasRun`.
- [ ] Kết quả được ghi trước đồng bộ Hub; vòng chờ 90 giây thoát khi Dừng trong lúc finalizing.
- [ ] `publishDrafts` bị `sellerAppStop` thì app nhận một gói kết quả «đã dừng», không phụ thuộc socket còn sống.
- [ ] Lượt tự hết vẫn **không** đóng cửa sổ list shop.
- [ ] Test ở mục 3 xanh. Không commit.

## 5. Rủi ro & lưu ý

- `FreeProfile` còn xoá session-restore + khoá Singleton + model AI on-device. Chỉ gọi khi người dùng Dừng / Đóng list shop, không gọi khi lượt tự xong (cửa sổ còn để dùng).
- Ghi result hai lần (trước và sau đồng bộ) không được làm app thấy `done` rồi lại thấy «chưa xong». Gói sau vẫn `done: true`.
- `chot` khi `run.huy` đang im để khỏi đua với gói dừng của `deleteLive`. Đừng phá đường `deleteLive` (vẫn chờ extension báo kết thúc). Chỉ thêm gói cho `publishDrafts`.
- Hai file `sync-core.js` và `shared/seller-sync-core.js` phải trùng byte **nếu** đụng `sync-core.js`. Plan này không cần sửa `sync-core.js`.
- Extension trong cửa sổ đang mở là bản đã copy lúc phóng. Sửa file nguồn chưa ăn vào Brave đang chạy; test node/C# là đủ trong đợt này. Không cần người dùng cài lại tay trong lúc dev.

---

## Phản biện — việc còn lại (1 lỗ)

Bấm Dừng đúng lúc `MoTrenHoSoXemAsync` đang chạy thân (`than`): `DongCuaSoHoSoXemCu` đã quét hồ sơ rồi gán `_duongHoSoXem = null`. Brave có thể phóng xong SAU lần quét đó. Nhánh huỷ trong `finally` của `than` (khoảng dòng 286) chỉ `Process.Kill` handle launcher. Handle đã exit vì Brave fork thì cửa sổ mồ côi sống, đường hồ sơ đã quên nên lần Dừng sau cũng không quét. Sửa: nhánh huỷ đó gọi `session.DongTrinhDuyetSach()` (qua seam `DongTrinhDuyetCuaPhien` nếu có), không chỉ Kill. Không đổi hai điểm còn lại của phản biện (gói «đã dừng» trễ vì C# đã huỷ token; quét hồ sơ thêm ở đầu lượt mới là để đóng cửa sổ để lại).

## Báo cáo thực thi

Không commit, không push. Không sửa `sync-core.js` (và không chép `seller-sync-core.js`).

### File đã sửa

- `app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.cs` — `DongTrinhDuyetSach` vẫn Kill handle khi còn sống, rồi gọi hàm public mới `GiaiPhongHoSoXem(userDataDir, log)` = `BrowserProfileGuard.FreeProfile(userDataDir, alsoMatchBridgeExtension: false)`. Không `LanCauNoi`, không `DauGiet`, không match `shopee-orders`.
- `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.cs` — nhớ đường hồ sơ xem lúc mở phiên. `DongCuaSoHoSoXem` huỷ `_xemCts` trước, rồi `DongCuaSoHoSoXemCu`: Kill handle còn sống; còn phiên thì `DongTrinhDuyetSach`; phiên đã thả thì `GiaiPhongHoSoXem` đúng đường đã nhớ. Lượt tự chạy hết không gọi đường đóng này, cửa sổ để lại.
- `extensions/shopee-seller-sync/app-drive.js` — `publishStatus` đọc `PUBLISH_RESULT_KEY` trước nhánh `running` / `hasRun`. Kết quả `done` và `at` không cũ hơn `startedAt` thì trả `done: true`, `running: false`.
- `extensions/shopee-seller-sync/content.js` — `startPublishRun` ghi `writePublishResult` ngay khi vòng UI xong, rồi mới đồng bộ Hub (ghi lại vẫn `done: true`). `stopPublish` khi `publishFinalizing` cắt vòng chờ 90 giây, không thử lại.
- `extensions/shopee-orders/flow-seller-app.js` — `chot` đánh dấu `run.daGui` trước mọi `await`. `sellerAppStop` khi `publishDrafts` chưa gửi kết quả thì gửi đúng một `sellerAppKetQua` «đã dừng theo yêu cầu», không chờ. `deleteLive` vẫn chờ báo kết thúc.
- Test: `XemRig.cs`, `XemLaneHostTests.cs` (3 ca đóng hồ sơ), `app-drive.test.mjs` (done dù running/hasRun), `publish.test.mjs` (ghi kết quả trước Hub + cắt chờ 90 giây), `flow-seller-app.test.mjs` (một gói dừng, không chờ như deleteLive).

### Hành vi

- Dừng / Đóng list shop giết Brave fork theo `--user-data-dir` của hồ sơ xem, kể cả khi handle launcher đã exit. Không đụng cửa sổ check đơn (`shopee-orders`) và không giết cả máy theo dấu làn.
- Hết bản nháp / 2 vòng không tiến / dừng / lỗi: app nhận `done` ngay, không ngồi chờ đồng bộ Hub. Dừng lúc đang chờ 90 giây thì cắt vòng đó. Lượt tự xong không đóng cửa sổ.

### Lệnh test

| Lệnh | Kết quả |
|---|---|
| `node --test extensions/shopee-seller-sync/tests/app-drive.test.mjs` | 57 passed, 0 failed |
| `node --test extensions/shopee-orders/tests/flow-seller-app.test.mjs` | 29 passed, 0 failed |
| `node --test extensions/shopee-seller-sync/tests/publish.test.mjs` | 48 passed, 0 failed |
| `dotnet test tests/Shopee.ProductMan.XemLane.Tests` (một project) | 184 passed, 0 failed, 0 skipped |

### Vá lỗ finally huỷ giữa than

- `XemLaneHost.MoTrenHoSoXemAsync`: nhánh `cts.IsCancellationRequested` trong finally của than gọi `DongTrinhDuyetCuaPhien` (không có seam thì `session.DongTrinhDuyetSach()` — Kill handle còn sống rồi quét đúng hồ sơ phiên, không match `shopee-orders`). Không chỉ Kill khi `HasExited == false`. Lượt tự xong vẫn không đóng cửa sổ. Không sửa gói «đã dừng» trễ và không bỏ lần quét đầu lượt mới.
- Test `Dung_GiuaThan_HandleDaExit_FinallyHuyVanGoiDongTrinhDuyetCuaPhien` (sửa ca Dừng giữa than, handle đã exit): sau `DongCuaSoHoSoXemCu` seam = 1; sau finally huỷ seam = 2, cùng hồ sơ xem, không đi `GiaiPhongHoSoXem`.
- `dotnet test tests/Shopee.ProductMan.XemLane.Tests --nologo`: 184 passed, 0 failed, 0 skipped. Không commit.

### Nghiệm thu vòng 2 (chạy lại, không sửa code)

Bốn lệnh lần lượt, exit 0: XemLane 184/0, app-drive 57/0, publish 48/0, flow-seller-app 29/0. Đọc finally than (~287–313) và test `Dung_GiuaThan_HandleDaExit_FinallyHuyVanGoiDongTrinhDuyetCuaPhien`: huỷ giữa than gọi seam lần 2 dù handle đã exit; lượt tự xong không đóng cửa sổ; token huỷ trước khi dọn; không `shopee-orders`, không `DauGiet`. Hai bản `sync-core.js` trùng SHA-256. Hai điểm cố ý (gói dừng trễ, quét thêm lúc mở lượt mới) không tính lỗi.

### Đọc lại lỗ finally (không sửa code)

Không có lỗ logic cần vá thêm. Nhánh huỷ gọi `DongTrinhDuyetSach` (Kill nếu còn sống, rồi quét đúng hồ sơ phiên) kể cả khi handle đã thoát. Lượt tự xong không đóng cửa sổ. Lọc không đụng check đơn, Marketing, hay dấu giết cả máy. Mọi chỗ phóng Brave nằm trong `than` và xong trước finally. `_xemDangMo` vẫn chặn lượt mới nên lần quét thứ hai không xoá hồ sơ của cửa sổ hợp lệ. Test chỉ đếm seam; nhánh sản phẩm vẫn nối `DongTrinhDuyetSach` → `FreeProfile` (mỏng về test quét nguồn của riêng finally, không phải lỗ sản phẩm).

Hệ quả nhỏ, không vá: bấm Dừng đúng lúc đang mở thì PowerShell dọn hồ sơ chạy hai lần trên luồng giao diện (mỗi lần tới vài giây). Cùng loại với lần quét đầu lượt mới.

### Sổ — không làm tiếp trong đợt này

- Gói «đã dừng» có thể tới trễ ~20 giây; app đã huỷ bằng token.
- Mỗi lần mở list shop mới quét thêm để đóng cửa sổ để lại.
- Ca Dừng giữa than: quét hồ sơ hai lần trên luồng giao diện.
- Chưa commit. App đang chạy và Brave đang mở không nhận bản này cho đến khi build lại và mở cửa sổ xem mới. Cửa sổ kẹt hiện tại phải đóng tay.
