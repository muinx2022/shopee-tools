# Module Đơn hàng (`app/Orders/`)

Theo dõi + xử đơn Shopee Seller Centre: đăng nhập Nền tảng tài khoản phụ (`subaccount.shopee.com`) → SSO sang
Seller Centre → lặp qua từng shop (đọc đơn, đặt địa chỉ lấy hàng, Chuẩn bị hàng, in phiếu, check đơn trả hàng)
→ lưu SQLite + đẩy Google Sheet/Hub.

## Ba project

| Project | Vai trò |
|---|---|
| `XuLyDonShopee.Core` | Thư viện lõi: model, `Data/` (SQLite qua `Microsoft.Data.Sqlite`), `Services/` (luồng đăng nhập Playwright, cầu nối extension, parser, GSheet). Ref `app/Shopee.Toolkit` — **KHÔNG** ref `app/Shopee.Core`. |
| `XuLyDonShopee.App` | **WPF** (`net8.0-windows` + `UseWPF`) + `CommunityToolkit.Mvvm`. Build ra **DLL**, không phải exe — shell `Shopee.Suite` nạp làm module. `ViewModels/`, `Views/` (`*.xaml` + `Styles/` + `Controls/`), `Services/` (vòng đời phiên, đẩy hub/GSheet). |
| `XuLyDonShopee.Tests` | xUnit, cũng `net8.0-windows` + `UseWPF` (có test dựng control WPF thật). `Using Include="Xunit"` sẵn nên file test không cần `using Xunit;`. |

`Nullable=enable` cả ba. Khung đích: Core `net8.0`, App + Tests `net8.0-windows`. Hai project nguồn đều mở
`InternalsVisibleTo` cho Tests → **test thẳng được hàm `internal`**, không phải nới `public` chỉ để test.

> Module này TỪNG chạy Avalonia; đã port sang WPF xong ở đợt 6 (31/07/2026). Nhánh `avalonia` chỉ còn cho
> hướng Ubuntu — đừng lấy nó làm hiện trạng của `app/Orders/`.

## Build / test

```
dotnet build app/Orders/XuLyDonShopee.App/XuLyDonShopee.App.csproj
dotnet test  tests/XuLyDonShopee.Tests/XuLyDonShopee.Tests.csproj
```

Sửa cả `app/Shopee.Toolkit`, `app/Shopee.Core` hoặc `app/Shopee.App` thì build cả solution: `dotnet build ShopeeTools.sln`. Giữ **0 warning** — đó là
mốc nghiệm thu, không phải mong muốn.

## Quy ước code

- **Tên tiếng Việt KHÔNG DẤU cho luật nghiệp vụ.** Hàm/hằng mang một quyết định nghiệp vụ thì đặt đúng tên
  nghiệp vụ đó: `NenXoaDonKetThuc`, `QuyetDinhLuotTraHang`, `QuyetDinhSauDatDiaChi`, `LuuMaTraHang`,
  `TranDonMoiLuotShop`, `ChuKyThuong`. Hạ tầng thuần kỹ thuật (`TryReadSlipBase64`, `ParseOrdersJson`) giữ
  tiếng Anh. Comment/xmldoc viết tiếng Việt CÓ dấu.
- **Hàm thuần tách khỏi hàm đụng trình duyệt** để test được không cần Playwright — xem `LoginParsers`,
  `UocTinhDon`, `ShopFlowRunner.QuyetDinh*`. Thêm luật mới thì tách hàm thuần rồi test ma trận ca.
- **Best-effort thì nuốt lỗi, nhưng phải để lại dấu vết.** `catch (Exception ex)` catch-all chỉ-ghi-log dùng
  `ex.ToString()` (đủ stack để lần ra); nhánh lỗi ĐÃ phân loại (vd `catch (InvalidOperationException)` =
  extension chưa kết nối) và mọi chuỗi hiện ra UI/`StatusText` giữ `ex.Message` cho gọn.
- **Số trần/hạn giờ phải có tên.** Hạn từng chặng cầu nối nằm ở `OrdersBridgeChannel.ChoChang`; đừng rắc
  `TimeSpan.FromSeconds(n)` trần vào chỗ gọi.

## Cầu nối extension

App không tự lái DOM Seller Centre (Playwright bị anti-bot chặn) mà nói chuyện với extension
`extensions/shopee-orders` qua WebSocket loopback. Có **BA làn** (`LanCauNoi`), mỗi làn một bộ cổng + thư mục tạm + dấu giết:

- **Chính** — cổng cố định `OrdersBridgeChannel.BridgePort` = **47821** (khớp `DEFAULT_PORT` trong `content.js`/`core.js` — đổi một bên là
  gãy), hồ sơ `profiles/<id>-<kind>`: check đơn + lát cắt Chạy thử (mượn hồ sơ + khoá xuyên máy như cũ).
  **Từ 15/12/2026 KHÔNG còn KM / Combo / Flash Sale trong check đơn** (`plans/2026-12-15-tach-tab-marketing-km-combo-flash.md`):
  bỏ hoàn toàn 3 cột KM/Combo/Flash trên lưới tài khoản, bỏ nút/hộp thoại KM khỏi ribbon Đơn hàng, bỏ nhường khung đêm / trì hoãn retry / xin-trả khung KM xuyên máy khi check đơn.
  Orders.App chỉ còn `AppServices.MarketingGuard` (`ICuaSoXemGuard`) để từ chối đổi kiểu đăng nhập / quên shop / đổi tên đăng nhập khi Marketing đang chạy tài khoản đó (và đổi kiểu đăng nhập xoá cả 3 hồ sơ: chính, xem, marketing).
  Đồng bộ cấu hình `km_config` qua Hub (`/orders/km/profiles`) và hai route cũ `/orders/km/xin-khung` · `/orders/km/tra-khung` (tương thích ngược) vẫn giữ; Hub web đã bỏ nút chạy KM/Combo/Flash từ xa (lệnh cũ nếu tới bị từ chối hướng dẫn sang tab Marketing).
  Test quét nguồn `KhongConMaKmTrongOrdersAppTests` khoá ranh giới này.
- **Marketing** — cổng **47823**, hồ sơ `profiles/marketing/<id>-<kind>`, thư mục tạm `od-ho-so-mkt*`, dấu giết `od-ho-so-mkt` (TUYỆT ĐỐI không chứa `shopee-orders`):
  thuộc project riêng `app/Marketing/Shopee.Marketing` (tab **Marketing** trên shell; xem `app/Marketing/Shopee.Marketing/CLAUDE.md`).
  Chạy độc lập 100% với check đơn, 1 cửa sổ Brave Marketing/máy, lịch cả ngày (KM & Combo `[0, 24)` tạo cho ngày `D+1 → D+1+180`, Flash Sale `[0, 23)` tới hạn chót `22:15`), ưu tiên **Flash Sale → KM → Combo**, nghỉ thử lại 30 phút, trần lượt ngày (Flash 10, KM/Combo 5), tiến độ bền `km-tien-do.json` (`KmTienDoStore`).
  Chống race per-tài-khoản với làn **Xem** (Product Man): cùng một `accountId` không bao giờ mở đồng thời cả Product Man và Marketing (tối đa 2 phiên Shopee/tài khoản: Check đơn + Product Man HOẶC Marketing); khác tài khoản vẫn chạy song song.
- **Xem** — cổng **47822**, hồ sơ `profiles/xem/<id>-<kind>` (KHÔNG hậu tố `-xem`: bộ lọc giết so CHỨA CHUỖI): "Mở list shop" và
  Product Man "Mở shop". **Từ 10/12/2026 làn này THUỘC PRODUCT MAN**: host `XemLaneHost` ở `app/ProductMan/Shopee.ProductMan.XemLane` (xem CLAUDE.md của project đó), Orders.App KHÔNG còn mã làn Xem
  (test quét nguồn `KhongConMaXemLaneTrongOrdersTests`; ngoại lệ duy nhất: đổi kiểu đăng nhập xoá cả ba hồ sơ). Host chạy SONG SONG với check đơn, không mượn hồ sơ chính, không xin khoá, và gọi
  `OrdersBridgeSession` của Core trực tiếp qua cổng `IXemLaneServices` (cài ở `Shopee.App/Infrastructure/XemLaneServices.cs` trên `AppServices`): đọc danh sách shop → `AppServices.GhiDanhSachShopDocDuoc` (lưới Shops + báo danh Hub),
  số SP → `GhiSoSpShopDocDuoc`, shop_info xác minh chắc → `ResultsRepository.GhiSpShopId` (chỗ ghi duy nhất của `sp_shop_id`, không ghi rỗng).
  **Không còn H1**: Dừng / Dừng đã chọn / Dừng tất cả / lệnh Hub stop-all / Dispose của check đơn KHÔNG đóng cửa sổ Xem; host đóng Brave Xem khi thoát app (Shell). Nút "Đóng cửa sổ" chỉ đóng lát cắt chính.
  `AppServices.CuaSoXemGuard` (`ICuaSoXemGuard`, host cài): check đơn chỉ HỎI để từ chối đổi kiểu đăng nhập / quên shop / đổi tên đăng nhập khi cửa sổ Xem của tài khoản đang giữ hồ sơ.
  Pipe `MoShopPipeServer` cho exe Product Man cũ không còn được khởi động (exe không còn trong repo; Product Man gọi thẳng `IMoCuaSoXem`).
  Cổng 47822 (Xem) và 47823 (Marketing) được **vá vào bản chép extension** (`OrdersBridgeLauncher.VaCongMacDinh` thay đúng 1 chỗ `const DEFAULT_PORT = 47821;` trong
  `content.js` + `core.js` — GIỮ NGUYÊN chữ dòng đó ở extension; không khớp đúng 1 chỗ thì ném và không mở, kẻo cướp cầu nối check đơn).
  Tên thư mục tạm + dấu giết của làn Xem (`od-ho-so-xem…`) và làn Marketing (`od-ho-so-mkt…`) TUYỆT ĐỐI không chứa `shopee-orders`. Mỗi làn một cửa sổ cho cả máy.
  **Xoá SP đang bán** (từ 09/12/2026): check đơn KHÔNG còn tự xoá khi ghé shop (đã bỏ `XoaSpTheoYeuCau*`, lệnh extension `deleteLiveItems`, kênh `productDelete`, bước báo ghé shop). Việc xoá chỉ
  làm ở cửa sổ xem: extension Product Man hiện nút "Xoá các SP đã chọn" khi shop đang mở có yêu cầu xoá `pending` trên Hub, rồi "Xác nhận". Làn Xem ghi thêm `deleteCheck: true` vào `app-config.json`
  của bản chép Product Man (`ProductManExtension.DungNoiDungCauHinh`) để extension được TỰ hỏi Hub khi vào shop dù đang im lặng; làn Chính không bao giờ có cờ đó. "Mở shop để xoá" vẫn dùng intent `xoa-sp`
  + lệnh `openProductList` (`flow-product-list.js`) chỉ để điều hướng.

  **Tự động Product Man** (từ 10/12/2026; ribbon tab **Product Man** → nhóm "Tự động", `AutoProductManRibbon` + hợp đồng `IAutoProductMan` trong `Shopee.ProductMan/Services/MoShopContracts.cs`, cài ở `XemLaneHost` (`XemLaneHost.TuDong.cs`); nút Tiến độ trên ribbon (chỉ lúc lượt Đồng bộ / Gắn video / Xoá bản nháp / Auto Upload đang chạy) mở cửa sổ không chặn; log vẫn là nhật ký — từ 11/12/2026: mọi dòng tiến độ (chặn nhịp 5 giây / shop), kết quả từng shop, tổng kết và lý do từ chối của ribbon đi vào ô LOG Product Man, tiền tố `[Tự động]`, qua `IAutoProductMan.NhatKyTuDong` → `MainViewModel.GhiLogTuDong`; trạng thái lượt = `LuotTuDong` không giao diện): ô chọn tài khoản check đơn (mặc định = tài khoản đang chọn ở màn Tài khoản) + **Mở list shop** (đã gỡ khỏi màn Tài khoản; `XemLaneHost.MoListShopChoTaiKhoanAsync(id)`),
  **Đồng bộ**, **Gắn video**, **Xoá bản nháp**, **Dừng**, **Đóng list shop** (+ việc thứ tư KHÔNG có nút: **Xoá SP đang bán**, xem đoạn "Tự xoá SP theo yêu cầu" ngay dưới). Dưới ô Tài khoản có ô số tiến trình và SP/tiến trình: Gắn video dùng cả hai (chia SP); Đồng bộ / Xoá bản nháp / Auto Upload chỉ dùng số tiến trình (N shop cùng lúc). N = 1 giữ một cửa sổ xem 47822; đường nhiều tiến trình thì worker `profiles/xem-viec/…` cổng 47831+, Dừng đóng hết worker. Bấm việc ⇒ `DongCuaSoHoSoXem()` + ĐỢI lượt xem cũ thoát hẳn (`ChoLuotXemThoatAsync`, `_xemThoatTcs`) → `MoTrenHoSoXemAsync` →
  `OrdersBridgeSession.ChayQuanLySpMoiShopAsync` (partial `QuanLySp`; enum `ViecQuanLySp` = DongBo · Video · XoaNhap · XoaSpDangBan): mỗi shop `openShopDetail` → lệnh extension `sellerApp {token=shopId, viec:"sync"|"video"|"deleteDrafts", khoa}` → chờ gói `sellerAppKetQua`
  (chặng `ArmSellerApp` + `AwaitSellerAppAsync`: hạn IM LẶNG làm mới bởi gói `sellerAppTienDo` — đồng bộ 10', video 15', xoá nháp 10' — cộng trần tổng 45' / 24h / 2h mỗi shop; `ChoChang.SellerApp*`) → về picker → nghỉ **ngẫu nhiên 1–2 phút** (cả ba việc, `NghiQuanLySpToiThieu/ToiDa` = 60–120s, `KhoangNghiGiuaShop`) → shop kế → hết shop thì cửa sổ list shop Ở LẠI.
  **Shopee 429 / 403** (10/12/2026, sửa 11/12/2026 ×2 — `plans/2026-12-11-dong-bo-khong-dung-vi-mot-shop-429.md`; `QuyetDinhSauLoaiLoi`, `CapNhatBoDem429`, `QuyetDinhSauThuLaiCuoiLuot`): 429 ở MỘT shop là Shopee từ chối RIÊNG shop đó (log thật: vài shop 429 cả tuần, có hai shop KỀ NHAU), KHÔNG được dừng cả lượt. Bộ đếm "shop 429 liên tiếp": 429 ⇒ +1; 403 TRUNG TÍNH (không tăng, không đặt lại — 403 không phải 429); shop xong / lỗi thường ⇒ về 0.
  429 khi 0 shop 429 liền trước ⇒ không chờ, ghi lỗi + hoãn vào danh sách CUỐI lượt (cùng cơ chế 403), nghỉ 1–2' rồi shop kế; 429 khi 1 shop 429 liền trước ⇒ trông như giới hạn thật: về picker, chờ nguội `ChoSauRateLimit` = 10' (huỷ được bằng Dừng; "Shopee giới hạn tần suất — chờ đến HH:mm rồi chạy tiếp"), thử lại shop đó MỘT lần — thành công ⇒ chạy tiếp, VẪN 429 ⇒ HOÃN shop đó cuối lượt như shop kia (KHÔNG dừng);
  429 ở shop thứ BA liên tiếp ⇒ dừng cả lượt ("… ở ba shop liên tiếp (A, B, C)", `LyDoDungRateLimitLienTiep`); hết `SoLanChoRateLimitToiDa` = 2 lần chờ mà vẫn gặp hai shop 429 liên tiếp ⇒ dừng ("hai shop liên tiếp … đã chờ 2 lần"). 403 (`loai` "forbidden", suy từ chữ "HTTP 403"/"(403)" ở `PhanLoaiTheoTomTat` — KHÔNG đổi sync-core.js) ⇒ ghi lỗi, hoãn cuối lượt, sang shop kế.
  CUỐI lượt (chỉ khi lượt không dừng sớm): chờ `ChoThuLai403` = 3' rồi thử lại mỗi shop 403/429 đã hoãn một lần (nghỉ 1–2' giữa shop; kết quả thử lại, tiền tố "thử lại:", thay dòng lỗi; log Product Man có cả hai dòng). Thử lại mà 429 chỉ ghi lỗi, KHÔNG chờ nguội thêm;
  hai lần thử lại LIỀN NHAU đều 429 (403 xen giữa trung tính) ⇒ ngừng thử các shop còn lại (ghi "không thử lại cuối lượt …"). Dừng giữa quãng chờ cuối lượt ⇒ huỷ lượt, shop hoãn giữ lỗi lần đầu (`KetQuaQuanLySpMotShop.LaHoanChuaThuLai`); lượt xoá SP đang bán ghi dấu "người dùng Dừng" theo yêu cầu cho các shop đó, KHÔNG ghi lỗi (`XemLaneHost.XoaLive.cs`).
  Lần thử lại chạy lại ĐÚNG routine từng shop (`ChayMotShopQuanLySpAsync`) nên việc XOÁ vẫn qua `XacMinhShopTruocXoaAsync` + `KhopMucTieuXoaLive` + lệnh mang `shopId`.
  Câu tổng kết liệt kê shop còn lỗi ("Cần chạy lại: …" khi > 3 shop) và, nếu lượt không dừng vì 429 liên tiếp, thêm "Shopee từ chối riêng N shop (429, không phải giới hạn chung): …" (`KetQuaQuanLySpMotShop.Loai`). Test seam: `ChoNguoiQuanLySpChoTest`, `GioHienTaiQuanLySp`.
  **Phía extension** (cùng ngày): câu lỗi cuối của shop nêu lệnh bị từ chối, vd "… [lệnh: /api/v3/mpsku/list/v2/get_draft_product_list]" (`e.apiPath` do `fetchJson` gắn, chỉ path không query; ghép bằng `describeErr`, `message` gốc giữ nguyên để các so sánh `=== RATE_LIMIT_MSG` còn đúng);
  đồng bộ nghỉ 2–4 giây giữa các trang BẢN NHÁP (`LIMITS.draftDelayMinMs/MaxMs`) và gặp 429 khi đọc trang thì chờ 30/60/120 giây rồi đọc lại CÙNG URL (`withSyncRateLimitRetry`; CHỈ lượt "Đồng bộ SP" do người dùng / app bấm — các lần đồng bộ lại SAU xoá nháp / hiển thị / xoá SP đang bán / xác nhận lại / gắn video truyền `rateLimitRetry:false` và giữ hành vi cũ: 429 ném ngay), hết lượt mới ném 429 cho luật trên; hết chờ phát "Đang đọc tiếp …".
  **Chạy tiếp theo vòng** (11/12/2026, sửa phản biện vòng 1 cùng ngày; `plans/2026-12-11-tu-dong-chay-tiep-theo-vong.md`; CHỈ Đồng bộ / Gắn video / Xoá bản nháp — KHÔNG áp cho `XoaSpDangBan`): mỗi (tài khoản, việc) có một VÒNG lưu bền `tu-dong-vong.json` (thư mục `IXemLaneServices.ThuMucTrangThai`; `VongTuDong.cs` ở XemLane). Shop nhận diện bằng `OrdersBridgeSession.KhoaShop` (không theo số thứ tự; khoá rỗng hoặc trùng trong danh sách hiện tại KHÔNG BAO GIỜ bị bỏ qua).
  Shop "ĐÃ TỚI LƯỢT" (`VongTuDong.TinhLaDaToiLuot`, ghi NGAY mỗi kết quả; sửa vòng 1 + 2): `Ok` (kể cả `CanhBao`), HOẶC lỗi `Loai` "rate-limit" / "forbidden" (Shopee từ chối riêng shop — chạy lại ở VÒNG SAU, tên giữ trong `BiTuChoi`, gỡ khi shop sau đó Ok). Lỗi THƯỜNG (`Loai` null / loại khác: extension hết giờ, gửi lỗi, "sai shop", trình duyệt đóng…) KHÔNG đánh dấu: lượt sau của CÙNG vòng chạy lại, đúng thứ tự picker (kẻo extension hỏng ⇒ mọi shop hết giờ ⇒ Dừng ⇒ bấm lại mà bị bỏ qua cả vòng). Kết quả thử lại thay kết quả cũ: Ok / 429 / 403 đánh dấu; lỗi thường không đổi gì (đã đánh dấu vì 429/403 thì giữ dấu tới hết vòng).
  NGOẠI LỆ: shop có `KetQuaQuanLySp.ShopGayDung` (kết quả làm DỪNG CẢ LƯỢT: captcha, login, no-app, hub, no-ext, shop thứ ba của chuỗi 429, shop thứ hai của cặp 429 khi hết lần chờ nguội — cả ở lần thử lại cuối lượt) bị bỏ dấu sau lượt; lượt bị huỷ giữa bước đóng tab best-effort thì host đọc `OrdersBridgeSession.ShopGayDungLuotNay` (Core đặt NGAY khi quyết định dừng, xoá đầu mỗi lượt). "Không về được picker sau shop X" thì `ShopGayDung` null, X vẫn tính.
  Lý do đánh dấu cả shop bị Shopee từ chối (429/403) chứ không chỉ Ok: chạy lại shop 429 trong lượt chạy tiếp dồn các shop 429 dai dẳng cạnh nhau ⇒ luật "ba shop 429 liên tiếp" dừng lượt, vòng không bao giờ hết. Lỗi thường thì NGƯỢC LẠI không đánh dấu (xem trên) — và không ghim được vòng vì lượt chạy tới cuối danh sách là hết vòng, còn lượt cứ dừng sớm ở đúng chỗ đó thì chốt chống kẹt cắt.
  CHỐT CHỐNG KẸT: lượt nào cũng bắt đầu lại ở shop gây dừng / shop lỗi thường rồi dừng sớm thì các shop trước đó đứng yên mãi. Vòng lưu `SoLanDungKhongTien` = số lượt LIỀN DỪNG SỚM (`LyDoDung` / `Loi` / captcha, CÓ HAY KHÔNG `ShopGayDung`; ví dụ "không về được picker sau shop X") mà không đánh dấu thêm shop nào; có shop mới được đánh dấu ⇒ về 0; người dùng Dừng không tăng cũng không đặt lại; lượt chưa tới `chonShop` (đăng nhập hỏng…) không đụng vòng. Chạm `NguongKetVong` = 3 ⇒ kết thúc vòng + log "vòng bị kẹt — 3 lượt liền dừng sớm … (lần cuối dừng ở shop X, nếu có)", lượt sau từ shop đầu. Ngưỡng 3 để hai lần dừng tạm toàn tài khoản (no-app, captcha) không làm mất vị trí; KHÔNG bỏ qua shop kẹt (lỗi toàn tài khoản không được đốt hết shop).
  Lượt mới chỉ chạy các shop chưa tới lượt, giữ thứ tự picker (host truyền hàm `chonShop` xuống `ChayQuanLySpMoiShopAsync`; `TongShop` / `[i/n]` theo danh sách đã chọn; rỗng ⇒ `Loi`; ném lỗi ⇒ chạy cả danh sách; null ⇒ như cũ).
  Vòng KẾT THÚC (xoá trạng thái) khi lượt chạy hết danh sách mà không dừng sớm (không huỷ, `LyDoDung` / `Loi` null, không captcha) dù còn shop lỗi; Dừng / huỷ / dừng sớm / `Loi` ⇒ GIỮ vòng — trừ khi hàm chọn shop của lượt sau (`ChonShopTheoVong`, dùng CHUNG để tính số "vòng còn dở N shop" nên luôn khớp dòng đầu lượt sau, kể cả khoá trùng) cho ra vòng mới thì cũng xoá (khớp câu log); không shop hiện có nào chưa tới lượt trong tệp ⇒ vòng mới (đặt lại và GHI TỆP ngay). Ghi tệp lỗi ⇒ nhớ, ghi lại ở thao tác kế. Không hạn thời gian.
  Log Product Man đầu lượt: "chạy tiếp vòng dở — còn N/M shop, K shop đã chạy từ lượt trước (vòng bắt đầu HH:mm dd/MM), bắt đầu từ …" hoặc "vòng mới — M shop" (Xoá bản nháp: thêm "chỉ xoá bản nháp của các shop còn lại"); cuối lượt "hết vòng …" / "vòng còn dở N shop …" (kèm số + tên, tối đa 3, shop Shopee từ chối trong vòng "— sẽ chạy lại ở vòng sau"; hết danh sách còn shop lỗi thường cũng nêu; không bao giờ nói "mọi shop" đã chạy khi còn shop chưa xong); câu tổng kết của lượt chạy tiếp thêm "(chạy tiếp vòng dở: bỏ qua K shop đã chạy từ lượt trước)". Chưa có nút "chạy lại từ đầu".
  **Nút "Đóng list shop"** chỉ bật khi `IAutoProductMan.CoCuaSoListShop` (cửa sổ Xem đang mở hoặc đang mở dở; `XemLaneHost.NganXemDangDung`) và ribbon không đang chạy lượt; ribbon nghe `CuaSoListShopDoi` (host: `CuaSoDoi`, phát cả khi người dùng tự đóng Brave) rồi `NotifyCanExecuteChanged` trên UI thread.
  Một lượt auto một lúc (các nút tắt khi đang chạy, trừ Dừng); check đơn KHÔNG bị dừng và cũng KHÔNG dừng được cửa sổ này (làn Xem, hồ sơ riêng, không xin khoá). **Xoá bản nháp** xoá TOÀN BỘ bản nháp của mọi shop của tài khoản, không hoàn tác ⇒ ribbon hỏi xác nhận MỘT lần trước khi mở gì (Huỷ ⇒ không mở gì);
  extension tự xác nhận bằng chính số đếm + planId của kế hoạch (`app-drive.js` `deleteDraftsStart`, tái dùng `prepareDelete`/`confirmDelete` của content.js). **Gắn video** chỉ chạy khi Product Man đã khởi động + máy chủ video 127.0.0.1:17890 chạy (`ProductManModule.VideoReady`; thiếu ⇒ ribbon báo "Product Man chưa sẵn sàng");
  giữa chừng `loai` no-app ⇒ dừng cả lượt. Dừng cả lượt khi captcha / `loai` login · no-app · hub · no-ext · rate-limit KHI 429 lặp ở ba shop liên tiếp (hoặc hai shop liên tiếp mà đã hết lần chờ nguội; xem đoạn "Shopee 429 / 403" — 429 lẻ chỉ hoãn cuối lượt) hoặc không về được picker; lỗi khác ⇒ ghi shop lỗi, sang shop kế; huỷ ⇒ `sellerAppStop` (kèm `viec`). Extension Đơn hàng (`flow-seller-app.js`) KHÔNG làm việc SP: nó tiêm
  một hàm ISOLATED vào tab shop, hàm bắn `window.postMessage({__ssApp, id, khoa, cmd})` và chờ `{__ssAppReply}` do content script Product Man (`app-drive.js`) trả. **Khoá `appDriveKey`** (32 hex, `OrdersBridgeSession.SinhKhoaDieuKhien`,
  MỖI lượt mở) được ghi vào `app-config.json` của bản chép Product Man CHỈ ở làn Xem (cùng `deleteCheck`; `ProductManExtension.DungNoiDungCauHinh`, `OrdersBridgeLauncher.ChuanBiExtension`) và gửi kèm lệnh `sellerApp`; thiếu / sai
  khoá thì Product Man im lặng — làn Chính không bao giờ có khoá. Extension Đơn hàng KHÔNG BAO GIỜ gửi `error` cho lệnh này (gói `error` fault chặng đang chờ): mọi kết cục là MỘT gói `sellerAppKetQua`.

Mỗi bước là một "chặng": `Arm…()` tạo TCS mới NGAY TRƯỚC `SendAsync`, rồi `AwaitAsync` chính TCS đó. Mỗi làn một phiên/lần chạy.

  **Tự xoá SP theo yêu cầu** (11/12/2026, `plans/2026-12-11-tu-xoa-sp-theo-yeu-cau.md`; yêu cầu `autoDelete` KHÔNG hết hạn 24 giờ; yêu cầu cũ không cờ vẫn hết hạn 24h và KHÔNG bao giờ tự xoá; vòng sửa phản biện cùng ngày: lùi nhịp theo yêu cầu 30'/1h/2h/4h/6h + dừng sau 5 lần lỗi, lưu bền `tu-xoa-sp-trang-thai.json`, nhịp nền không đóng cửa sổ list shop của người dùng, Dừng = dấu theo yêu cầu + nút "Chạy lại tự xoá"): yêu cầu xoá đã có `confirmedCount` > 0 (người dùng gõ số ở Product Man) được app tự thực hiện, không cần bấm trên extension. Product Man gọi `IAutoProductMan.RequestAutoDeleteLive(targets, userInitiated)`
  (ngay sau khi tạo / gộp yêu cầu = `true`; nhịp nền 5 phút `TickDongBoNenAsync` → `TuXoaTheoNhipNenAsync` qua route Hub `GET /api/seller-shops/pending-delete-requests` = `false`; Hub cũ 404 ⇒ im lặng). Host (`XemLaneHost.XoaLive.cs`) tìm tài khoản giữ shop bằng `TimTaiKhoanMoShop`, nhóm theo tài khoản, rồi: không có việc tự động ⇒ chạy ngay;
  đang có (Đồng bộ / Gắn video / Xoá nháp) ⇒ XẾP HÀNG và chạy ngay sau việc đó (`TiepTucHangXoaLiveSauViec`; việc đó bị Dừng ⇒ bỏ hàng + tạm dừng nhịp nền 30'). Việc `XoaSpDangBan` dùng lại khung `ChayQuanLySpAsync` với bảng mục tiêu (nhãn picker → shop_id yêu cầu, `ThanXoaSpDangBan`), lệnh extension `sellerApp viec:"deleteLive"`
  → `app-drive.js` `deleteLiveStart` → ĐÚNG hai hàm của panel (`prepareDeleteLive` + `confirmDeleteLive`). An toàn như Xoá nháp: chỉ làn Xem + `appDriveKey`; cờ RIÊNG `deleteLive` trong `app-config.json` (`OrdersBridgeLauncher.Launch/ChuanBiExtension deleteLive`, chỉ ghi cho lượt này; `deleteDrafts` không mở được xoá SP đang bán và ngược lại); cửa sổ đóng sau lượt;
  xác minh shop (`XacMinhShopTruocXoaAsync` + `DoiChieuShopTruocXoa` + `KhopMucTieuXoaLive`: shop_id đọc được PHẢI bằng shop_id của yêu cầu) và lệnh mang `shopId` để extension đối chiếu với shop của tab (`cnsc_shop_id` trong URL nếu có, KHÔNG thì Shopee shop_info qua `ops.shopId()`, đọc mới mỗi lệnh); URL ≠ shop_info ⇒ từ chối; app-drive có lệnh `shopId` chậm riêng, `ping` vẫn chỉ đọc URL); extension chỉ tự xoá khi kế hoạch `oneClick` (đã có `confirmedCount`, `count <= confirmedCount`) — yêu cầu cũ không có số vẫn xoá tay.
  Nghỉ 1–2' giữa shop, 429 / 403 như các việc khác; yêu cầu vừa chạy xong được nhịp nền bỏ qua 30' (`XoaLiveNghiThuLai`); lỗi thì lùi nhịp tăng dần, 5 lần thì dừng; người dùng tạo/gộp yêu cầu mới hoặc bấm "Chạy lại tự xoá" thì làm lại từ đầu. Trạng thái: `AutoDeleteLiveStatusChanged` (khối trạng thái yêu cầu xoá của Product Man + dòng trạng thái ribbon); Shell hoãn cập nhật tự động khi `DangXoaSpTuDong`.

  **SP bị Shopee KHOÁ xoá (vòng 4, 11/12/2026, đang khuyến mãi)**: Shopee trả HTTP 200 + `code` 1000105005 + message "…lock: {itemID: N, [lockID: K, msg: MPSKU has promotion…]}" khi một SP trong lô không xoá được. `sync-core.js` `parseLockRefusal` (chỉ nhận khi MỌI itemID nêu thuộc lô vừa gửi, không thì dừng như lỗi lô) → `runWriteBatches` KHÔNG dừng các lô sau: đọc lại live (chờ settle), SP không bị nêu mà còn thì gửi lại ĐÚNG MỘT lần (lô bổ sung), trần số lần khoá = số lô gốc + 1 (vượt ⇒ như lỗi lô); 429 / 403 / lỗi khác / Dừng / Hub huỷ vẫn dừng ngay, mọi chốt trước mỗi lô giữ nguyên. Lượt mà phần còn lại CHỈ là SP bị khoá = `ok:true` kèm `lockedItems`; báo Hub ghi rõ "xoá N, M SP Shopee khoá (lý do + id), K khác" (yêu cầu vẫn `done`); extension báo app `sellerAppKetQua` `{ok:true, canhBao:"sp-bi-khoa", tomTat:<ghi chú>}`. App: `KetQuaQuanLySpMotShop.CanhBao` → host `GhiHoanTatCoGhiChu` (= lượt xong: KHÔNG tính lỗi / lùi nhịp, ghi dòng "đã xoá N/M — … (id …)"); extension cũ không gửi `canhBao` ⇒ như trước, app cũ bỏ qua trường lạ ⇒ coi là xong. Nhịp nền gọi `IAutoProductMan.DonTrangThaiYeuCauDaXong(danh sách pending của Hub)` để bỏ im lặng trạng thái bền của yêu cầu đã done / huỷ (không mở trình duyệt, không log).

**Không còn "Đồng bộ SP" trong check đơn** (từ 10/12/2026, `plans/2026-12-10-bo-dong-bo-sp-khoi-check-don.md`): vòng shop KHÔNG đọc dần danh sách SP, KHÔNG đẩy Hub SP, KHÔNG có nút "Đồng bộ SP ngay" / cột "Đồng bộ SP" / cài đặt
"Tự đồng bộ SP…" nữa. Đồng bộ SP chỉ còn ở Product Man (ribbon **Tự động → Đồng bộ**, `OrdersBridgeSession.QuanLySp` + extension Product Man `app-drive.js`). Đã xoá: `ShopFlowRunner.DongBoSanPhamAsync` + sáu callback, `DongBoSanPhamVong*`, `DocDanSp`,
`LichDongBoSp`, các chặng `productPage`/`productCheck` của `OrdersBridgeChannel`, hook Hub `DaySanPhamLenHub`/`ChotDocDanLenHub`/… + `WireDongBoSp`, lệnh extension `readProductPage`/`checkProduct`/`cancelSyncProducts`, thời gian lượt ghé trừ vào quãng nghỉ giữa shop
(quãng nghỉ 3–5' nay chỉ là quãng bốc). **GIỮ**: lệnh `readSyncShop` (`flow-product-sync.js`, chỉ đọc `shop_info`; chặng `ArmProductShop`/`ChoChang.ProductShop`) cho "Mở shop" + xác minh shop trước khi xoá nháp; bước "đọc số SP + giới hạn" (`LaySoLuongVaGioiHanSpAsync`);
`shared/seller-sync-core.js` (bản chép byte của seller-sync). DB: bảng `sp_doc_dan*`/`sp_phanh` + cột `account_shops.sp_*` còn nguyên schema nhưng KHÔNG ai ghi nữa (riêng `sp_shop_id` vẫn được `TimTaiKhoanMoShop` đọc làm dữ liệu cũ; "Quên shop" vẫn dọn các cột `sp_*`); khoá cài đặt
`sp_sync_ngay`/`sp_sync_tu_dong`/`sp_trang_moi_luot` nằm chết trong bảng `settings`.
