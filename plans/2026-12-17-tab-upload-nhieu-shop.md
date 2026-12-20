# Plan: Tab Product Man «Upload nhiều shop»

- **Ngày:** 2026-12-17
- **Trạng thái:** xong code, chưa commit — hết 2 lượt sửa, còn 2 lỗ form (sổ cuối)
- **Người lập:** phiên chính · **Người thực thi:** dev (`grok-4.7-xhigh`)

## 1. Bối cảnh & mục tiêu

Product Man (`app/ProductMan/Shopee.ProductMan/ProductManView.xaml`) có thanh tab nội bộ: **Tài khoản | Đồng bộ Shopee | Xuất Excel | Cấu hình**. Màn chọn bằng `AppScreen` + cờ `IsAccountsScreen` / `IsSyncScreen` / `IsConfigScreen` / `IsSettingsScreen` trong `MainViewModel.Shopee.cs`. Màn đang mở được nhớ qua `UploadUiState.SaveScreen` (tên enum).

Nút ribbon **Upload sản phẩm** (nhóm «Tự động», `app/Shopee.App/ViewModels/AutoProductManRibbon.cs`) mở cửa sổ `AutoUploadDialog`: chọn shop của tài khoản Product Man đang chọn (mặc định bỏ tick shop đã export xlsx), file Excel nguồn, chế độ sheet, dải dòng, bỏ SP hết hàng, danh mục cấp 1. Bấm «Auto Upload» chốt `AutoUploadPlan` rồi `IAutoProductMan.RunAutoUploadAsync` → host `XemLaneHost.ChayTuDongUploadAsync` (đọc Excel, tải bản mẫu nâng cao, ghép, upload, hiện bản nháp, nghỉ 3–5 phút mỗi shop). ViewModel form là `AutoUploadDialogViewModel`; `MainViewModel.CreateAutoUploadDialogViewModel` dựng dữ liệu shop. Shell mở form ở `ShellViewModel.MoFormAutoUploadAsync`. Tài khoản «vào thẳng banhang» bị chặn vì chỉ có một shop.

Mục tiêu: thêm tab **Upload nhiều shop** mang đúng nội dung và hành vi của form đó. Nút chạy / dừng nằm trên tab (cùng kiểu thanh «Xuất xlsx» của màn Xuất Excel). Gỡ nút «Upload sản phẩm» khỏi ribbon. Không đụng đường ống upload.

## 2. Phạm vi

- **Làm:**
  - Tab mới trong Product Man, nội dung = form Auto Upload (không còn cửa sổ).
  - Nút chạy và Dừng trên chính tab đó, gọi đúng `RunAutoUploadAsync` / `CloseListShop`.
  - Gỡ nút ribbon «Upload sản phẩm» và đường mở form (`moFormUpload`, `MoFormAutoUploadAsync`, `AutoUploadDialog` window).
  - Một lượt tự động một lúc: tab và các nút ribbon còn lại (Mở list shop, Đồng bộ, Gắn video, Xoá bản nháp) không chạy chồng.
  - Sửa test bị gãy vì danh sách nút ribbon / màn hình.
- **Không làm:** đổi pipeline upload (`ChayTuDongUploadAsync`, ghép Excel, extension, nghỉ 3–5 phút); gỡ các nút ribbon khác; đổi tab Tài khoản / Đồng bộ / Xuất Excel / Cấu hình; commit, push, deploy.

## 3. Các bước thực hiện

1. **Màn mới.** Thêm `AppScreen.MultiUpload`. Cờ `IsMultiUploadScreen` (setter chỉ gán khi `true`, cùng kiểu các cờ kia). `OnScreenChanged` vẫn lưu tên enum. `LoadScreen`: giá trị đã lưu `MultiUpload` → màn này; các giá trị cũ giữ nguyên. `NotifyPropertyChangedFor` của `_screen` thêm cờ mới. `ShowWarningsPanel` giữ nguyên (màn mới vẫn hiện cảnh báo shop). `ShowExportPanel` chỉ màn Xuất Excel — không hiện thanh «Xuất xlsx» trên tab mới.

2. **Thanh tab.** Trong `ProductManView.xaml`, sau «Xuất Excel», trước «Cấu hình»:

   `Upload nhiều shop`, `IsChecked="{Binding IsMultiUploadScreen}"`, `AutomationProperties.Name="Màn Upload nhiều shop"`.

   Cập nhật comment «Tài khoản | Đồng bộ Shopee | Xuất Excel | Cấu hình».

3. **Nội dung tab.** Một `Grid` `Grid.Row="2"` `Grid.RowSpan="2"` (che thanh xuất của màn Xuất Excel), `Visibility` theo `IsMultiUploadScreen`. Bố cục lấy từ `AutoUploadDialog.xaml` (không copy thành cửa sổ thứ hai):

   - Trên cùng: ComboBox tài khoản Product Man. Nguồn = **toàn bộ** tài khoản (`IPmAccountService.ListAccounts()`), không dùng `FilteredPmAccounts` (cái đó bị ô tìm của tab Tài khoản lọc). Nhãn hiển thị: email + kiểu (Subaccount / Vào thẳng) + số shop. `AutomationProperties.Name="Tài khoản Upload nhiều shop"`.
   - Mặc định: tài khoản đang chọn ở tab Tài khoản nếu là Subaccount; không thì Subaccount đầu tiên; không có Subaccount thì để trống.
   - Đổi tài khoản (và lần đầu vào dữ liệu) dựng lại `AutoUploadDialogViewModel` bằng `CreateAutoUploadDialogViewModel(id, email)` — cùng luật shop, file Excel nguồn (`Settings.SharedWorkbookPath`), sheet, dải dòng, danh mục đã lưu, điều kiện Hub / thư mục xuất / ảnh bảng size.
   - Tài khoản `PmLoginType.VaoThang`: không dựng danh sách shop để chạy. Hiện đúng câu đang dùng ở Shell: `Tài khoản "vào thẳng banhang" chỉ có MỘT shop — chưa hỗ trợ Auto Upload sản phẩm theo list shop.` Nút chạy tắt.
   - Phần còn lại bind vào VM form: tìm shop, Chọn hết / Bỏ chọn đã export / Bỏ chọn hết, danh sách tick, file Excel, hai radio sheet (GroupName riêng, ví dụ `multiUploadSheetMode`, không đụng `sharedSheetMode` của màn Xuất Excel), từ/đến dòng, bỏ SP hết hàng, danh mục cấp 1, dòng khớp sheet, dòng lỗi (`ValidationMessage`).
   - Thanh hành động **trong** grid tab này (không dùng `ShowExportPanel`): câu «Mỗi shop: Tải bản mẫu nâng cao → Ghép Excel → Upload → Hiển thị bản nháp → Nghỉ 3–5 phút.», dòng trạng thái lượt, nút chạy (chữ `StartButtonText`, bật khi `CanStart` và không có lượt tự động), nút **Dừng** (bật khi lượt upload của tab đang chạy hoặc host đang chạy lượt tự động). `AutomationProperties.Name`: «Auto Upload nhiều shop» và «Dừng Upload nhiều shop».

4. **Chạy / dừng.** Lệnh trên `MainViewModel` (file mới `MainViewModel.UploadNhieuShop.cs` hoặc nối vào `MainViewModel.UploadSp.cs`):

   - Chạy: `BuildPlan()`; null thì dừng. Gọi `(_moShop as IAutoProductMan).RunAutoUploadAsync(plan, tiến độ, ct)`. Tiến độ ghi vào dòng trạng thái của tab (UI thread) — log từng shop vẫn đi `NhatKyTuDong` như hiện tại, không thêm hộp thoại. Host đã tự gọi `TaoBoXuatAutoUpload` trong `ChayTuDongUploadAsync`; tab không dựng runner.
   - `_moShop` không phải `IAutoProductMan` hoặc host trả `Started=false`: hiện `Message` trên dòng trạng thái, không ném.
   - Dừng: huỷ `CancellationTokenSource` của lượt tab **và** `CloseListShop()` (cùng đường nút Dừng ribbon: huỷ token + đóng cửa sổ xem).
   - Đang chạy: không dựng lại VM khi đổi tài khoản (combo tắt). Xong lượt mới cho đổi.
   - Giữ `AutoUploadDialogViewModel` nguyên (test hiện có). Xoá `AutoUploadDialog.xaml` + `.xaml.cs` khi không còn chỗ tạo. Gỡ `MoFormAutoUploadAsync` và tham số `moFormUpload` khỏi chỗ dựng ribbon trong `ShellViewModel`.

5. **Gỡ ribbon, giữ một lượt.**

   - `TaoNhomTuDong`: bỏ `RibbonActionItem` «Upload sản phẩm» và tham số `uploadSp`. Thứ tự còn lại: ô tài khoản, Mở list shop, Đồng bộ, Gắn video, Xoá bản nháp, Dừng, Đóng list shop, (dòng trạng thái).
   - Xoá `UploadSpCommand` / `UploadSpAsync` / `_moFormUpload`. `NotifyCanExecute` không còn lệnh đó.
   - `IAutoProductMan` thêm (có mặc định để bản giả cũ không vỡ): `bool DangChayTuDong => false` và `event Action? TuDongDoi` (add/remove rỗng). `XemLaneHost` đã có `DangChayTuDong` — đưa lên hợp đồng, phát `TuDongDoi` khi lượt tự động bắt đầu và khi kết thúc (kể cả từ chối không tính; chỉ lúc cờ thật sự đổi). `InProcessMoCuaSoXem` chuyển tiếp property + event. `DisabledMoShopClient` dùng mặc định.
   - Ribbon `CoTheBam`: thêm `!_auto.DangChayTuDong`. Nghe `TuDongDoi` (qua `_veUi`) để `NotifyCanExecute`. Nút Dừng ribbon vẫn `CloseListShop` nên dừng được cả lượt mở từ tab.
   - Tab đọc cùng cờ: nút chạy tắt khi `DangChayTuDong` hoặc chính tab đang chờ lệnh.

6. **Test.**

   - `tests/Shopee.Suite.Tests/RibbonTuDongTests.cs`: kỳ vọng 6 nút, không còn «Upload sản phẩm». Sửa / bỏ test bấm `UploadSpCommand` (`BamGanVideo_…`, `UploadSp_ChuaCauHinh…`, `UploadSp_CoFormAutoUpload_…`, mọi `CanExecute` của lệnh đã xoá). Đường form → `RunAutoUploadAsync` chuyển sang test tab (bước dưới). Giữ test các nút còn lại.
   - `MainWindowScreensTests.DungCuaSo_ChuyenQuaLaiHaiMan_KhongLoiBinding`: tab mới có trong cây; vào màn đó thì thấy «Danh sách shop» / nút chạy, không thấy «Xuất xlsx» và không thấy «Ảnh bảng size»; rời màn thì nội dung tab ẩn. Không để lỗi binding.
   - Test `MainViewModel` (project `Shopee.ProductMan.Tests`): nhớ màn `MultiUpload` rồi mở lại đúng màn; chọn Subaccount thì VM form có shop và bỏ tick shop đã export (luật sẵn của `AutoUploadDialogViewModel`); chọn Vào thẳng thì câu chặn hiện và không có plan; `BuildPlan` + lệnh chạy gọi `RunAutoUploadAsync` đúng `AccountId` và danh sách shop đã tick; lệnh dừng gọi `CloseListShop`. Dùng `IAutoProductMan` giả (hoặc `InProcess` + giả), không Brave.
   - `AutoUploadDialogViewModelTests` giữ nguyên nếu API VM không đổi.
   - Chạy tuần tự: `dotnet build` project đụng (`Shopee.ProductMan`, `Shopee.ProductMan.XemLane`, `Shopee.App` hoặc cả `ShopeeTools.sln` nếu sửa nhiều), rồi `dotnet test` từng project `Shopee.ProductMan.Tests`, `Shopee.ProductMan.XemLane.Tests` (nếu đụng host), `Shopee.Suite.Tests`. Không chạy song song.

## 4. Tiêu chí nghiệm thu

- [ ] Thanh tab Product Man có «Upload nhiều shop» giữa Xuất Excel và Cấu hình. Chọn tab hiện form (tài khoản, shop, Excel, danh mục) và nút chạy / Dừng. Các màn kia không hiện khối này; tab này không hiện thanh «Xuất xlsx».
- [ ] Ribbon nhóm «Tự động» không còn nút «Upload sản phẩm». Các nút kia còn đúng thứ tự và lệnh.
- [ ] Bấm chạy trên tab với plan hợp lệ gọi `RunAutoUploadAsync` (không mở `Window` dialog). Tài khoản vào thẳng không chạy, có câu chặn. Dừng huỷ lượt và gọi đóng list shop.
- [ ] Đang có lượt tự động (từ tab hoặc từ ribbon) thì nút chạy tab và các nút ribbon (trừ Dừng) tắt.
- [ ] Build 0 lỗi. Test ba project trên không đỏ thêm so với trước đợt này (ghi số pass/fail từng project vào báo cáo).

## 5. Rủi ro & lưu ý

- `GroupName` radio sheet của tab mới phải khác `sharedSheetMode` và `screen`, nếu không hai màn giành trạng thái radio.
- Đừng ghi workbook tab này đè `Settings` khi người dùng chỉ đổi trên tab — `CreateAutoUploadDialogViewModel` chỉ *đọc* `SharedWorkbookPath` lúc dựng VM, giống form cũ. Danh mục vẫn lưu qua `_uiState.SaveAutoUploadCategory` trong `BuildPlan`.
- Host từ chối lượt thứ hai bằng câu «chỉ chạy một lượt một lúc». Tab phải hiện câu đó, không nuốt.
- `DangChayTuDong` trên host hôm nay là property thường, chưa nằm interface. Thêm member có thân mặc định để fake/test cũ không phải implement.
- Xoá file dialog thì gỡ luôn khỏi csproj nếu SDK không gom `*.xaml` tự động — project này dùng SDK glob, xoá file là đủ, kiểm tra không còn `new AutoUploadDialog`.
- Ngoài phạm vi (sửa pipeline, ribbon khác, Hub) thì ghi sổ cuối plan, không làm.

---

## Báo cáo thực thi (dev điền sau khi xong)

Tab «Upload nhiều shop» nằm giữa Xuất Excel và Cấu hình (`AppScreen.MultiUpload`, `GroupName` radio sheet = `multiUploadSheetMode`). Form Auto Upload nằm trên tab (không còn `Window`). Nút chạy gọi `RunAutoUploadAsync`; Dừng huỷ token của tab và `CloseListShop`. Ribbon nhóm «Tự động» còn 6 nút: Mở list shop, Đồng bộ, Gắn video, Xoá bản nháp, Dừng, Đóng list shop. Đã xoá `AutoUploadDialog.xaml` / `.xaml.cs`. Không còn `new AutoUploadDialog`. Pipeline `ChayTuDongUploadAsync` không đổi.

Lệch nhỏ so với chữ plan, vẫn trong phạm vi:

- Ô form nằm trong `DataTemplate` (chỉ áp khi có form) để màn không có tài khoản không lỗi binding. Khi chưa có form, một dòng «Danh sách shop» vẫn hiện đúng `AutomationProperties.Name`.
- Danh sách tab được dựng sau `InitShopee` (cờ đã export và ui state thật). Vào tab thì dựng lại form nếu lượt tab không đang chạy. Đang chạy thì đổi tài khoản trên combo bị kéo về tài khoản của lượt; làm mới danh sách hoãn tới khi lượt xong.
- Sửa file Excel / sheet / dòng trên tab không ghi đè `Settings`. Danh mục vẫn lưu qua `SaveAutoUploadCategory` trong `BuildPlan`.

Build (0 lỗi, 0 cảnh báo trên các lệnh dưới — project bị ảnh hưởng được build kèm test):

- `dotnet test tests/Shopee.ProductMan.Tests/Shopee.ProductMan.Tests.csproj` → **686 passed, 0 failed, 0 skipped**
- `dotnet test tests/Shopee.ProductMan.XemLane.Tests/Shopee.ProductMan.XemLane.Tests.csproj` → **176 passed, 0 failed, 0 skipped**
- `dotnet test tests/Shopee.Suite.Tests/Shopee.Suite.Tests.csproj` → **163 passed, 0 failed, 0 skipped**

Ba lệnh chạy lần lượt, không song song.

### Sổ (không làm)

- Câu giới thiệu tab Tài khoản vẫn có chữ «Upload sản phẩm». Plan không cho sửa tab đó.
- `KiemSanSangUploadSp` và nhánh `AutoJob.UploadProducts` trong `kiemTruoc` của Shell còn. Ribbon không gọi nữa. Không gỡ helper, không đụng pipeline.
- ~~Trước `BatDau` không đẩy cờ host~~ — bỏ. Vòng sửa 1 bắt buộc giữ chỗ từ trước `PrepareAsync`. Không làm theo dòng sổ cũ này.
- Test giao diện: `SuiteTestHost` gọi `VelopackApp.Build().Run()` trước khi dựng `App` (thiếu locator thì `OnStartup` ném và hộp «Lỗi» chặn luồng STA). Các test dựng cửa sổ Product Man đi chung một luồng STA (`RunOnUi`) và một collection `ProductManWpf`. Không đổi hành vi app.

---

## Vòng sửa 1 (2026-12-17)

Nghiệm thu: tiêu chí «một lượt một lúc» không đạt. Phản biện xác nhận và thêm lỗ đi kèm. Sửa đúng 4 mục dưới. Không sửa pipeline ghép Excel / extension. Không commit.

### 1. Giữ chỗ từ trước lúc đọc Excel

`DangChayTuDong` hôm nay chỉ đúng khi `LuotTuDong.DangChay` (bật ở `BatDau`, sau `PrepareAsync`). Trong `ChayTuDongUploadAsync`, suốt `await runner.PrepareAsync` ribbon vẫn bấm được Đồng bộ / Gắn video / Xoá bản nháp / Mở list shop. Lượt chen vào gọi `BatDau` trước thì `ChayQuanLySpAsync` trả null, `ChayTuDongUploadAsync` trả `(true, "")` — tab hiện trạng thái rỗng như đã chạy xong. `finally` gán `_tienDoTuDong = null` nên lượt ribbon đang chạy mất tiến độ. Tự xoá SP cũng thấy cờ false nên chen được.

Làm:

- Giữ chỗ trên host từ **trước** `PrepareAsync` đến khi `ChayTuDongUploadAsync` trả về. `DangChayTuDong` = đang giữ chỗ **hoặc** `LuotTuDong.DangChay`. Phát `TuDongDoi` chỉ khi giá trị gộp đổi (đừng phát hai lần khi `BatDau` trong lúc vẫn giữ chỗ).
- `ChayTuDongAsync`, `ChayTuDongUploadAsync`, `OpenListShopAsync` từ chối ngay nếu đang giữ chỗ hoặc `DangChay`, trả `(false, câu «chỉ chạy một lượt một lúc…»)`. Không trả `(true, "")` khi `ChayQuanLySpAsync` trả null hoặc lượt không còn là của mình.
- `finally` chỉ xóa `_tienDoTuDong` khi nó vẫn là callback của chính lượt này.
- `OpenListShopAsync` giữ chỗ suốt lúc mở (hàm này không gọi `BatDau`). Tab (`CoTheChayUploadNhieuShop` đã đọc `DangChayTuDong` + `TuDongDoi`) và ribbon (`CoTheBam` + `TuDongDoi`) phải tắt nút việc trong lúc mở list shop và trong lúc đọc Excel. Nút Dừng vẫn bấm được.

### 2. Hoãn cập nhật app khi tab đang upload

`UpdateGate.RemoteBlocker` chỉ nhìn `AutoProductManRibbon.DangChay`. Lượt từ tab không đặt cờ đó. Thêm vào lý do hoãn (câu sẵn của `LyDoHoanCapNhat`): `DangChayTuDong` của host **và** `MainViewModel.UploadNhieuShopDangChay` (qua `ProductManModule.UpdateBlockReason`). Cả lúc đọc Excel lẫn lúc Brave đang upload.

### 3. Sau lượt: bỏ tick shop vừa export, không dựng lại form

`IsExcelExported` trên dòng form không đổi sau `MarkShopUploaded`. Bấm chạy lại sẽ upload lại shop vừa xong.

- Thêm cách cập nhật trên `AutoUploadDialogViewModel`: nhận cờ đã export theo `AccountFormId` và câu điều kiện tiên quyết mới. Shop mới chuyển sang đã export thì bỏ tick và hiện badge. Shop chưa export giữ đúng tick người dùng đang chọn. Không đụng file Excel, chế độ sheet, sheet, từ/đến dòng, danh mục, bỏ SP hết hàng.
- Gọi cập nhật đó khi lượt tab kết thúc (xong, dừng, lỗi), trên UI thread.
- `OnScreenChanged` **không** gọi `ApDungTaiKhoanUploadNhieuShop(batBuoc: true)` mỗi lần vào tab. Vào lại tab chỉ làm mới điều kiện tiên quyết (Hub / thư mục xuất / ảnh bảng size) và cờ đã export. Đổi tài khoản trên combo vẫn dựng form mới. Số shop đổi thì dựng form mới nhưng chép lại các ô người dùng đã chọn và tick của shop còn lại (shop mới chưa export thì tick, shop đã export thì bỏ tick).

### 4. Test bắt đúng khoảng hở

Bản giả lật `Dang` ngay không đủ. Thêm test host (`Shopee.ProductMan.XemLane.Tests`): `PrepareAsync` treo — trong lúc đó `DangChayTuDong` true, lượt thứ hai bị từ chối (`DaChay` false, có câu một lượt), callback tiến độ của lượt đang giữ chỗ không bị lượt từ chối xóa. `OpenListShopAsync` chưa trả — `DangChayTuDong` true. Test tab: sau lượt, shop vừa export bị bỏ tick, đường file Excel giữ nguyên; rời tab rồi vào lại không mất file / tick; câu thiếu ảnh bảng size hết khi điều kiện đã đủ. Test hoãn cập nhật: `UploadNhieuShopDangChay` hoặc `DangChayTuDong` ra lý do hoãn.

Chạy tuần tự `Shopee.ProductMan.Tests`, `Shopee.ProductMan.XemLane.Tests`, `Shopee.Suite.Tests`. Ghi số vào mục báo cáo vòng sửa bên dưới.

### Không sửa

Bấm Dừng khi `ExportSourceReader` đang đọc **sheet cuối** (hoặc file một sheet): `PrepareAsync` vẫn trả thành công rồi host mở Brave. Lỗ có từ nút ribbon. Ghi sổ, không đụng `ExportSourceReader`.

## Vòng sửa 2 (2026-12-17)

Phản biện vòng 1: còn 2 lỗ phải sửa. Không commit. Không đụng `ExportSourceReader`. Không sửa nút «Cập nhật & khởi động lại» do người dùng bấm (plan chỉ đòi hoãn cập nhật Hub) và không sửa hàng tự xoá SP — hai cái đó ghi sổ.

### 1. Dừng ribbon phải cắt lúc đang đọc Excel

Nút Dừng ribbon bật khi `DangChayTuDong`, nhưng `Dung()` chỉ huỷ `_cts` của ribbon (null) rồi `CloseListShop` → `HuyQuanLySp`. `_quanLySpCts` chỉ có sau `BatDau`, nên lúc `PrepareAsync` hàm thoát ngay. Token của tab vẫn chạy, Brave vẫn mở sau đó.

Làm: host giữ một `CancellationTokenSource` của pha giữ chỗ, nối với `ct` đưa vào `PrepareAsync`. `HuyQuanLySp` (kể cả khi `_quanLySpCts` còn null) huỷ token này. `ChayTuDongUploadAsync` coi huỷ là dừng (`DaChay` false, câu «Đã dừng»), không mở Brave. Nút Dừng trên tab giữ nguyên (nó đã huỷ token của tab).

Test host: `PrepareAsync` treo trên token; gọi `DungQuanLySp` hoặc `DongListShop`; token bị huỷ và `ChayQuanLySpAsync` không chạy.

### 2. Form cũ khi tập shop hoặc thông tin shop đổi mà số shop không đổi

`ApDungTaiKhoanUploadNhieuShop(false)` và lần vào tab chỉ dựng lại khi số shop đổi. Đổi sheet đã lưu, nhãn, login, shop_id, tên Hub, hoặc đổi một shop lấy shop khác cùng số lượng thì form giữ bản chụp cũ.

Làm: so với `Accounts` hiện tại của đúng tài khoản theo tập `AccountFormId` và các trường nhãn, login Product Man, login Shopee, `ShopeeShopId`, tên shop Hub, sheet đã lưu. Khác thì dựng form mới và `ChepODaChonTu` (kể cả khi số shop bằng nhau) để giữ file Excel, sheet, dòng, danh mục và tick shop còn id. Shop mới chưa export thì tick, shop đã export thì bỏ tick. Không khác thì chỉ làm mới điều kiện tiên quyết và cờ export như hiện tại. Đổi tài khoản vẫn dựng form mới, không chép ô tài khoản cũ.

Test: cùng số shop, đổi sheet đã lưu của một shop rồi vào lại tab thì dòng đó hết «không thấy sheet khớp» (hoặc hiện sheet mới) và đường file Excel vẫn còn. Đổi một id shop lấy id khác cùng số lượng thì shop mới có trên form, shop cũ không còn trong plan.

Chạy tuần tự ba project test như vòng 1. Điền báo cáo bên dưới.

### Sổ (không làm ở vòng này)

- Nút «Cập nhật & khởi động lại» do người dùng bấm không hỏi khi đang upload từ tab. Ribbon cũng vậy từ trước. Cập nhật do Hub đẩy đã bị hoãn.
- Hàng tự xoá SP có thể xếp lại rồi không bị đánh thức nếu `TiepTucHangXoaLiveSauViec` chạy trước `NhaGiuChoTuDong`. Trên UI thread ít gặp. Nhịp nền vẫn nhặt.

## Báo cáo vòng sửa 2

Host giữ `CancellationTokenSource` của pha giữ chỗ, nối với `ct` đưa vào `PrepareAsync`. `HuyQuanLySp` huỷ token này kể cả khi `_quanLySpCts` còn null (nút Dừng ribbon và Đóng list shop đi qua `HuyQuanLySp`). `ChayTuDongUploadAsync` coi huỷ là dừng: `DaChay` false, câu «Đã dừng.», không gọi `ChayQuanLySpAsync`. Nút Dừng trên tab không đổi.

Vào lại tab và `ApDungTaiKhoanUploadNhieuShop(false)` so với `Accounts` của đúng tài khoản theo tập `AccountFormId` và nhãn, login Product Man, login Shopee, `ShopeeShopId`, tên shop Hub, sheet đã lưu. Khác thì dựng form mới và `ChepODaChonTu` (kể cả cùng số shop): giữ file Excel, chế độ sheet, sheet, dòng, danh mục và tick của shop còn id; shop mới chưa export thì tick, đã export thì bỏ tick. Không khác thì chỉ làm mới điều kiện tiên quyết và cờ export. Đổi tài khoản (`batBuoc`) vẫn dựng form mới, không chép ô tài khoản cũ.

Không sửa `ExportSourceReader`. Không sửa nút «Cập nhật & khởi động lại». Không sửa hàng tự xoá SP. Không commit.

Lệch nhỏ:

- Câu dừng là «Đã dừng.» (có dấu chấm), cùng câu tab khi huỷ.
- Số shop PM khác số shop trên form vẫn dựng lại rồi chép ô (đường vòng 1). Shop mới trên PM chưa nằm trong `Accounts` trước lúc dựng form.
- Khác email cùng id tài khoản cũng dựng lại và chép ô. Plan không liệt kê email.
- `HuyQuanLySp(accountId)` chỉ huỷ pha giữ chỗ khi đúng tài khoản của pha đó.
- `PrepareAsync` trả thành công nhưng token đã huỷ thì vẫn «Đã dừng.», không mở Brave.

Test từng project một, không song song:

- `dotnet test tests/Shopee.ProductMan.Tests/Shopee.ProductMan.Tests.csproj` → **691 passed, 0 failed, 0 skipped**
- `dotnet test tests/Shopee.ProductMan.XemLane.Tests/Shopee.ProductMan.XemLane.Tests.csproj` → **181 passed, 0 failed, 0 skipped**
- `dotnet test tests/Shopee.Suite.Tests/Shopee.Suite.Tests.csproj` → **164 passed, 0 failed, 0 skipped**

## Báo cáo vòng sửa 1

Host giữ chỗ từ trước `PrepareAsync` đến khi `ChayTuDongUploadAsync` trả về, và suốt `OpenListShopAsync`. `DangChayTuDong` = giữ chỗ hoặc `LuotTuDong.DangChay`. `TuDongDoi` chỉ khi giá trị gộp đổi (test upload trọn lượt đếm 2 lần: giữ chỗ và nhả; `BatDau` / `KetThuc` không phát thêm). Lượt thứ hai lúc đọc Excel hoặc lúc mở list shop trả `(false, câu có «một lượt một lúc»)`, không `(true, "")`. `finally` chỉ xóa `_tienDoTuDong` khi vẫn là callback của lượt đó. Vòng tự xoá đang xếp hàng cũng nhìn `DangChayTuDong`, không chỉ `DangChay`.

Hoãn cập nhật: `ProductManModule.UpdateBlockReason` trả `MainViewModel.CauHoanCapNhatTuDong` khi `UploadNhieuShopDangChay` hoặc host `DangChayTuDong`. Shell đưa thêm `HostDangGiuCho` vào `LyDoHoanCapNhat` (cùng câu sẵn).

Hết lượt tab (xong / dừng / lỗi), trên UI thread: shop mới chuyển sang đã export thì bỏ tick và hiện badge; shop chưa export giữ tick; file Excel, sheet, dòng, danh mục, bỏ SP hết hàng giữ nguyên. Vào lại tab chỉ làm mới điều kiện tiên quyết và cờ export. Đổi tài khoản dựng form mới. Số shop đổi thì dựng mới và chép ô đã chọn cùng tick của shop còn lại (shop mới chưa export thì tick).

Không sửa `ExportSourceReader`. Không commit.

Lệch nhỏ:

- `ChayTuDongAsync` không tự giữ chỗ (plan chỉ bắt giữ chỗ trước `PrepareAsync` và suốt mở list shop). Nó từ chối nếu đang giữ chỗ hoặc `DangChay`, và không còn đổi `null` từ `ChayQuanLySpAsync` thành `(true, "")`.
- Câu từ chối lúc chưa `BatDau` là «một việc tự động» (chưa có tên việc). Lúc đã `BatDau` vẫn nêu tên việc như cũ.
- Câu hoãn nằm ở hằng `MainViewModel.CauHoanCapNhatTuDong`; `LyDoHoanCapNhat` trả về đúng câu đó.

Test từng project một, không song song:

- `dotnet test tests/Shopee.ProductMan.Tests/Shopee.ProductMan.Tests.csproj` → **689 passed, 0 failed, 0 skipped**
- `dotnet test tests/Shopee.ProductMan.XemLane.Tests/Shopee.ProductMan.XemLane.Tests.csproj` → **179 passed, 0 failed, 0 skipped**
- `dotnet test tests/Shopee.Suite.Tests/Shopee.Suite.Tests.csproj` → **164 passed, 0 failed, 0 skipped**

## Chốt (2026-12-17)

Nghiệm thu vòng 2 (số tự chạy): Product Man 691, XemLane 181, Suite 164 — đều 0 failed, 0 skipped. Hai việc vòng 2 đều đạt. Hết 2 lượt sửa, không mở lượt thứ ba.

Phản biện vòng 2: Dừng ribbon lúc đọc Excel không còn lỗ (khe sau `PrepareAsync` chạy liền trên UI thread). Còn 2 lỗ form, ghi sổ, chưa sửa:

- `ChepODaChonTu` giữ tick shop vừa export ở màn Xuất Excel. Sửa sheet rồi export shop đó, quay lại tab thì shop vẫn tick, bấm chạy sẽ upload lại.
- Sửa sheet / nhãn / shop_id khi lượt tab đang chạy: vào lại tab bị bỏ qua vì đang chạy; hết lượt chỉ làm mới cờ export, không so form. Form giữ dữ liệu cũ cho tới khi rời tab rồi vào lại lúc không chạy.

Sổ cũ vẫn đúng: Dừng lúc đọc sheet cuối; nút «Cập nhật & khởi động lại» do người dùng bấm không hỏi; hàng tự xoá SP có thể chờ nhịp nền. Chưa commit.
