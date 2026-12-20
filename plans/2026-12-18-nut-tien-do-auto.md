# Nút Tiến độ trên ribbon Tự động

- **Ngày:** 2026-12-18
- **Trạng thái:** hoàn thành (chưa commit) — nghiệm thu lượt 2 đạt; phản biện lần cuối không còn lỗ phải sửa. Sổ vẫn để: lưới nhảy về đầu, nút nháy bảng cũ khi lượt bị từ chối, chọn shop ném lỗi thì bảng không nạp, hai shop trùng khoá có thể tráo dòng. Brave đóng giữa lúc thử lại thì bảng hiện Lỗi của lần thử lại (khớp kết quả Core), không trả về trạng thái cũ — chỉ bấm Dừng mới trả về.
- **Người lập:** phiên chính · **Người thực thi:** dev

## 1. Bối cảnh & mục tiêu

User khoanh ô trống ngay **bên phải dòng "Trạng thái"** trong nhóm ribbon **Tự động** (tab Product Man) và yêu cầu:

> thêm 1 nút ở đây, khi chạy auto thì xuất hiện nút Tiến độ, click vào thì ra 1 cửa sổ show tiến độ của các action auto, khi không chạy auto thì không có nút đó

Hiện nhóm "Tự động" (`AutoProductManRibbon`, `TaoNhomTuDong`) có: ô Tài khoản, Mở list shop, Đồng bộ, Gắn video, Xoá bản nháp, Dừng, Đóng list shop, rồi `RibbonTextItem` "Trạng thái" là item **cuối**. Từ 11/12/2026 không còn cửa sổ tiến độ: mỗi shop chỉ một dòng trong ô log Product Man (`NhatKyTuDong`) và một câu trên ribbon. File `tu-dong-vong.json` chỉ ghi khoá shop "đã tới lượt" khi vòng còn dở, và bị xoá khi hết vòng — không có màn nào liệt kê shop đã xong / đang làm / chưa tới.

Một lượt một lúc. Các việc đi shop: Đồng bộ (`DongBo`), Gắn video (`Video`), Xoá bản nháp (`XoaNhap`), Auto Upload (`UploadSp`, nút trên màn Upload nhiều shop, cùng host). "Mở list shop" và tự xoá SP đang bán **không** phải lượt tiến độ này.

Mục tiêu: khi một trong bốn việc trên đang chạy, hiện nút **Tiến độ** đúng ô user khoanh. Bấm mở **một** cửa sổ không chặn (vẫn bấm được Dừng) liệt kê từng shop của lượt. Hết lượt thì nút biến mất. Log và dòng Trạng thái giữ nguyên.

## 2. Phạm vi

- **Làm:**
  - Nút ribbon "Tiến độ", icon `IconChart`, đứng **sau** dòng Trạng thái. `Visibility` = ẩn khi không có lượt tiến độ; hiện khi có. Không để nút disabled nằm chình ình.
  - Cửa sổ không modal, một thể hiện: bấm lần hai thì đưa cửa sổ đang mở ra trước, không mở cửa sổ thứ hai.
  - Bảng shop của **đúng lượt đang chạy** (thứ tự picker / thứ tự shop sẽ chạy), cập nhật lúc chạy.
  - Auto Upload (kể cả lúc đang đọc Excel, chưa có danh sách shop) cũng hiện nút.
- **Không làm:**
  - Không hiện nút cho riêng "Mở list shop", cho tự xoá SP đang bán, hay khi app rảnh.
  - Không đổi luật vòng (`VongTuDong`, `tu-dong-vong.json`), không đổi log, không đổi nút Dừng.
  - Không cửa sổ thứ hai, không `ShowDialog` (không được khoá ribbon).
  - Không commit, không push.

## 3. Các bước thực hiện

### 3.1. Bản tiến độ (hợp đồng + hàm thuần)

Trong `app/ProductMan/Shopee.ProductMan/Services/MoShopContracts.cs`, thêm kiểu public (tên có thể đổi miễn test và UI dùng chung một kiểu):

- Trạng thái một shop: `ChuaToi`, `DangLam`, `Xong`, `Loi`, `TuChoi`, `DaChayTruoc`.
- Một dòng: số thứ tự (1-based), tên shop, khoá shop (`OrdersBridgeSession.KhoaShop`), trạng thái, tóm tắt.
- Cả bảng: `DangChay`, tên việc, tên tài khoản, câu trạng thái một dòng, danh sách dòng.

`IAutoProductMan` thêm sự kiện `event Action<TienDoVongTuDong>? TienDoVongDoi` với **implementation mặc định rỗng** (add/remove trống) để `DisabledMoShopClient`, `AutoGia`, `AutoNoiGia` không vỡ. `InProcessMoCuaSoXem` **phải chuyển tiếp** sự kiện này sang host (cùng kiểu `NhatKyTuDong`).

Hàm thuần (đặt ở `Shopee.ProductMan.XemLane`, có test, host chỉ gọi):

1. `BatDau(tenViec, tenTaiKhoan, cau)` → `DangChay=true`, danh sách rỗng, câu = câu truyền vào (vd "Đang mở list shop…", "Đang đọc file Excel nguồn…").
2. `NapDanhSach(shopsTheoThuTu, daToiLuot, biTuChoi)` → mỗi shop một dòng. Khoá nằm trong `daToiLuot` mà không nằm trong `biTuChoi` → `DaChayTruoc`, tóm tắt "đã chạy từ lượt trước". Khoá nằm trong `biTuChoi` → `TuChoi`, tóm tắt để trống hoặc tên đã có. Còn lại → `ChuaToi`. Giữ đúng thứ tự đầu vào. Shop khoá rỗng hoặc khoá trùng (cùng luật `ChonShopTheoVong`: không bao giờ bỏ qua) **luôn** `ChuaToi`, không gán `DaChayTruoc`.
3. `DanhDauDangLam(khoa, ten, cau)` → đúng một dòng `DangLam` (dòng `DangLam` cũ nếu khác shop và chưa có kết quả thì trả về `ChuaToi`). Câu cả bảng = câu tiến độ.
4. `GhiKetQua(khoa, ten, ok, loai, tomTat)` → `ok` ⇒ `Xong`; `loai` là `rate-limit` hoặc `forbidden` ⇒ `TuChoi`; còn lại ⇒ `Loi`. Tóm tắt = `tomTat`. Không đổi các dòng khác.
5. `KetThuc(cau)` → `DangChay=false`, giữ nguyên các dòng, câu = câu tổng kết.

Mỗi lần đổi, host phát **bản sao** (list mới) trên `TienDoVongDoi`. Phát từ luồng bất kỳ. Lỗi người nghe nuốt, không làm hỏng lượt.

### 3.2. Host phát đúng lúc

`XemLaneHost.TuDong.cs`, chỉ các việc `DongBo`, `Video`, `XoaNhap`, `UploadSp`:

- Đầu `ChayQuanLySpAsync` (sau khi đã có tên tài khoản): `BatDau` với câu "Đang mở list shop…". Auto Upload: phát thêm lúc bắt đầu đọc Excel ("Đang đọc file Excel nguồn…") **trong** `ChayTuDongUploadAsync`, trước khi mở Brave — nút phải hiện cả giai đoạn giữ chỗ này.
- Khi `chonShop` trả về (hoặc danh sách shop của pipeline upload đã chốt): `NapDanhSach` toàn bộ shop của lượt theo thứ tự picker. Với Đồng bộ / Gắn video / Xoá nháp: shop đã tới lượt trong vòng (`DaXong` / `BiTuChoi` lúc chọn shop) đánh `DaChayTruoc` / `TuChoi`. Auto Upload không có vòng — mọi shop được chọn bắt đầu `ChuaToi`.
- `baoTienDo`: `DanhDauDangLam` theo shop của gói tiến độ + `ChuTienDoTuDong`.
- `baoShop`: `GhiKetQua` từ `KetQuaQuanLySpMotShop` (`Ok`, `Loai`, `TomTat`, khoá `ShopLogin`).
- Mọi lối ra của lượt (hết việc, dừng, huỷ, lỗi): `KetThuc` với câu tổng kết đang ghi hôm nay. "Mở list shop" và tự xoá SP **không** gọi `BatDau`.

Không ghi thêm file. Không đổi `GhiKetQuaShop` / `KetThucLuot`.

### 3.3. Nút trên ribbon

`RibbonActionItem` thêm `IsVisible` (mặc định `true`, INPC). DataTemplate nút hành động trong `app/Shopee.App/MainWindow.xaml` bind `Visibility` qua `BoolToVis`. Nút cũ không truyền gì nên vẫn hiện.

`AutoProductManRibbon`:

- Giữ `RibbonActionItem` "Tiến độ" (`IconChart`, tooltip "Xem từng shop của lượt tự động đang chạy"). `IsVisible` ban đầu `false`.
- `TaoNhomTuDong` đặt nó **sau** `TrangThaiItem`. Factory static nhận thêm command + item này (tham số cuối, có thể null để test cũ dựng nhóm không nút vẫn chạy — khi gọi từ instance thì luôn truyền).
- `IsVisible=true` khi: ribbon đang `ChayLuotAsync` cho `AutoJob.Sync` / `Video` / `DeleteDrafts`, **hoặc** bản tiến độ mới nhất có `DangChay=true`. `MoListShopAsync` không bật. Hết lượt (`DangChay` ribbon về false và bản cuối `DangChay=false`) thì `IsVisible=false`.
- Lắng nghe `TienDoVongDoi` qua `_veUi`. Giữ bản mới nhất để cửa sổ đọc.
- Command chỉ chạy khi nút đang hiện. Command không tự `new Window`. Gọi `Action` rót từ ngoài (Shell). Test không truyền thì command không ném.

`ShellViewModel` chỗ dựng `AutoProductManRibbon`: rót hành động mở cửa sổ.

### 3.4. Cửa sổ

Cửa sổ WPF trong `app/Shopee.App` (view + viewmodel mỏng, cùng kiểu cửa sổ phụ của Suite: owner = `MainWindow`, `Show()` không `ShowDialog`, `FitOnOpen` nếu các cửa sổ khác đang dùng).

- Tiêu đề: `Tiến độ — {tên việc}`.
- Dòng đầu: tài khoản, câu trạng thái, và đếm **Xong** (gồm `Xong` + `DaChayTruoc`), **từ chối**, **lỗi**, **đang làm**, **chưa tới**.
- Lưới: `#`, Tên shop, Trạng thái (chữ: Chưa tới lượt / Đang làm / Xong / Lỗi / Shopee từ chối / Đã chạy từ lượt trước), Tóm tắt. Cuộn được. Chưa có shop thì chỉ dòng trạng thái ("Đang mở list shop…" / "Đang đọc file Excel nguồn…").
- Mỗi `TienDoVongDoi` cập nhật lưới trên UI thread, không dựng lại cửa sổ.
- Đang mở rồi bấm Tiến độ: `Activate` cửa sổ đó.
- Lượt kết thúc: nút ribbon ẩn; cửa sổ **đã mở thì giữ** đến khi user đóng, vẫn hiện bảng cuối. Đóng cửa sổ giữa lượt không dừng lượt; bấm Tiến độ mở lại với bản hiện tại.

### 3.5. Chỗ ghi chú đã lỗi thời

Sửa một câu, đừng viết lại cả mục:

- `app/ProductMan/Shopee.ProductMan.XemLane/CLAUDE.md`: chỗ "không còn cửa sổ tiến độ" — nói thêm nút Tiến độ (chỉ lúc lượt Đồng bộ / Gắn video / Xoá bản nháp / Auto Upload đang chạy) mở cửa sổ không chặn; log vẫn là nhật ký.
- `app/Orders/CLAUDE.md` đoạn Tự động Product Man, cùng một ý. Không đụng luật 429 / vòng.

### 3.6. Test

- `tests/Shopee.Suite.Tests/RibbonTuDongTests.cs`:
  - Nhóm do instance dựng: item áp chót là Trạng thái, item cuối là nút "Tiến độ", `IsVisible` false lúc đầu.
  - `DongBo` với `Cho` chưa hoàn thành ⇒ nút hiện; hoàn thành ⇒ nút ẩn.
  - `MoListShop` đang chạy ⇒ nút vẫn ẩn.
  - Bấm command khi nút hiện thì action Shell được gọi đúng một lần; khi ẩn thì command không chạy.
  - DataTemplate `RibbonActionItem` có bind `IsVisible`.
- Test hàm thuần bảng tiến độ (project test XemLane hoặc Suite, chỗ nào build được kiểu đó): `NapDanhSach` đánh dấu đã chạy trước / từ chối / chưa tới, khoá trùng không bị đánh đã chạy trước; `GhiKetQua` đúng ba nhánh Ok / 429 / lỗi thường; `DanhDauDangLam` chỉ một shop đang làm; `KetThuc` tắt `DangChay` nhưng giữ dòng.
- Test host (có seam sẵn `ThanQuanLySpTheoVong` / `baoShop`): một lượt giả hai shop, shop 1 ok và shop 2 lỗi, bản phát ra khớp. Không mở Brave.

Chạy tuần tự, không song song:

- `dotnet test tests/Shopee.Suite.Tests/Shopee.Suite.Tests.csproj --filter RibbonTuDongTests`
- test project chứa test bảng tiến độ / host (đúng tên project vừa thêm test)
- `dotnet build app/Shopee.App/Shopee.App.csproj` (0 warning ở project vừa sửa; nếu solution đang có warning cũ không do diff này thì ghi rõ, không sửa lan)

## 4. Tiêu chí nghiệm thu

- [ ] Không chạy auto: nhóm Tự động không có nút Tiến độ (Collapsed, không phải nút mờ).
- [ ] Bấm Đồng bộ / Gắn video / Xoá bản nháp hoặc Auto Upload: nút hiện ngay ô bên phải "Trạng thái", kể cả lúc chưa đọc xong danh sách shop.
- [ ] Bấm Tiến độ: một cửa sổ không chặn, liệt kê shop đúng thứ tự, trạng thái đổi khi shop xong / lỗi / 429. Bấm lần hai không mở thêm cửa sổ.
- [ ] "Mở list shop" một mình: không có nút.
- [ ] Lượt kết thúc: nút mất; cửa sổ nếu đang mở vẫn xem được bảng cuối.
- [ ] Các test mục 3.6 xanh. Không commit.

## 6. Lượt sửa 1 (2026-12-18) — phải sửa

Nghiệm thu và phản biện cùng kết luận: trên đường Core thật, shop đã có kết quả bị kéo về «Chưa tới lượt». Test host xanh vì thân giả không phát nhịp nghỉ.

Đường gây lỗi (không sửa `OrdersBridgeSession` — đó là tiến độ ribbon đúng):

1. Nghỉ giữa shop (`QuanLySp.cs` ~417) gọi `BaoTienDo` với **chỉ số shop vừa xong**. `DanhDauDangLam` bước cuối `Tim(KhopKhoa)` ghi đè `Xong` / `Loi` / `TuChoi`, xoá tóm tắt, rồi shop kế bắt đầu thì dòng đó về `ChuaToi`.
2. `SellerAppTienDo` không gỡ sau khi shop đã có kết quả: gói đến trễ cũng đi vào `DanhDauTienDo` và xoá cùng cách.
3. Chờ nguội 429 (~383) và chờ thử lại cuối lượt (~426) cũng `BaoTienDo` lên shop **đã ghi** Từ chối. Dừng giữa lúc chờ thì bảng cuối mất lỗi 429/403.

Luật mới của `DanhDauDangLam`:

- Dòng `Xong`, `Loi`, `TuChoi`, `DaChayTruoc` **không** bị đè, trừ khi câu tiến độ là lần thử lại thật (`Thử lại — đang mở shop` — đúng chữ `GuiTienDo` khi `laThuLai`). Lúc đó dòng đó được đưa về `DangLam` và xoá tóm tắt, để kết quả thử lại ghi đè sau.
- Nhịp nghỉ, chờ 429, chờ cuối lượt, gói extension đến trễ: **chỉ** đổi câu cả bảng (`Cau`). Không đổi trạng thái, không xoá tóm tắt.
- Vòng «dòng Đang làm cũ về Chưa tới» chỉ áp dòng đang `DangLam`, không đụng dòng đã có kết quả.
- `KetThuc`: dòng còn `DangLam` (shop đang làm dở khi dừng / lỗi) đổi thành `ChuaToi`. Giữ `Xong` / `Loi` / `TuChoi` / `DaChayTruoc` và tóm tắt của chúng.

Test bắt buộc thêm (hàm thuần + một test host có phát nhịp, không Brave):

- Hai shop: shop 1 `GhiKetQua` xong, rồi `DanhDauDangLam` với câu «Nghỉ … trước shop kế» của chính shop 1 → shop 1 vẫn Xong, còn tóm tắt; câu cả bảng đổi.
- Sau đó đánh dấu shop 2 «Đang mở shop» → shop 1 vẫn Xong, shop 2 Đang làm.
- Shop Từ chối, nhịp «chờ đến … rồi chạy tiếp» → vẫn Từ chối. Nhịp «Thử lại — đang mở shop» → Đang làm, rồi `GhiKetQua` ok → Xong với tóm tắt mới.
- `KetThuc` khi còn một dòng Đang làm → dòng đó thành Chưa tới; dòng Xong không đổi.

Chạy lại tuần tự: `RibbonTuDongTests`, `TienDoVongTests`, `dotnet build app/Shopee.App/Shopee.App.csproj`. Không commit.

### Sổ (không làm ở lượt này)

- Lưới cửa sổ `Clear()` mỗi nhịp nên cuộn nhảy về đầu.
- Nút hiện một nhịp với bảng lượt cũ nếu host từ chối lượt mới.
- Hàm chọn shop theo vòng ném lỗi thì Core chạy cả danh sách nhưng bảng không được nạp.
- Hai shop trùng khoá (cùng tên đăng nhập, khác tên): nhịp thử lại có thể tráo hai dòng. Hiếm, chỉ sai bảng, không đụng vòng. Không sửa ở lượt 2.

## 7. Lượt sửa 2 — Dừng giữa lúc thử lại

Phản biện sau lượt 1: nhịp nghỉ / chờ không còn xoá kết quả. Còn một lỗ.

Shop đã `TuChoi` (hoặc Xong / Lỗi). Câu `Thử lại — đang mở shop` đưa dòng về `DangLam` và xoá tóm tắt (`BangTienDoVong.DanhDauDangLam`). Bấm Dừng hoặc Brave đóng trước khi lần thử lại có `GhiKetQua`. `KetThuc` đổi dòng đó thành `ChuaToi`. Vòng và Core vẫn giữ «đã tới lượt» / lỗi lần đầu. Bảng cuối nói «Chưa tới lượt», lượt sau lại hiện «Đã chạy từ lượt trước».

Luật:

- Khi đưa một dòng **đã có kết quả** về `DangLam` vì nhịp thử lại, nhớ trạng thái và tóm tắt cũ trên chính dòng (thêm trường optional trên `DongTienDoShop`, mặc định null — UI không hiện hai trường này). Nhịp `DangLam` sau đó trên cùng dòng không được xoá phần nhớ.
- `GhiKetQua` ghi kết quả mới và bỏ phần nhớ (dòng mới không còn trạng thái cũ).
- `KetThuc`: dòng `DangLam` mà còn phần nhớ thì trả về đúng trạng thái và tóm tắt cũ. Dòng `DangLam` không có phần nhớ (shop đang làm lần đầu, chưa có kết quả) vẫn thành `ChuaToi`.
- Vòng «`DangLam` cũ của shop khác về `ChuaToi`» cũng trả về phần nhớ nếu có, không biến shop đang thử lại dở thành `ChuaToi`.

Test hàm thuần:

- Từ chối, tóm tắt «429 …», rồi nhịp thử lại, rồi `KetThuc` mà chưa `GhiKetQua` → vẫn Từ chối, còn tóm tắt «429 …».
- Cùng đường nhưng `GhiKetQua` ok trước `KetThuc` → Xong, tóm tắt mới, không còn tóm tắt 429.
- Shop lần đầu đang `DangLam` (không có kết quả cũ), `KetThuc` → Chưa tới lượt.

Chạy lại tuần tự `TienDoVongTests`, `RibbonTuDongTests`, `dotnet build app/Shopee.App/Shopee.App.csproj`. Không commit. Không đụng sổ.

## 5. Rủi ro & lưu ý

- `DangChayTuDong` còn true khi chỉ "Mở list shop" (giữ chỗ). Đừng lấy cờ đó làm điều kiện hiện nút.
- `baoTienDo` / `baoShop` không trên UI thread. Cửa sổ và `IsVisible` chỉ đổi trong `_veUi`.
- Shop khoá rỗng hoặc trùng tên đăng nhập không được ghi "đã chạy từ lượt trước".
- `TuChoi` là đã tới lượt trong vòng (không chạy lại ở lần bấm tiếp của cùng vòng) nhưng **không** đếm vào "Xong".
- Cửa sổ không được `ShowDialog`.
