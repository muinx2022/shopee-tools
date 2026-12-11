# Tự xoá SP đang bán theo yêu cầu (không bắt user bấm trên extension) + sửa tab Vi phạm rỗng

Ngày: 2026-12-11 · Nhánh: `feat/harvest-app` · Trạng thái: 3A+3B XONG — Hub deploy 2026-12-11 06:39 (migration 18 đã chạy, backup Shopee.Hub.Web.dll.bak-20261211-063914), Suite publish lại 2026-12-11 (vòng 3: commit 3fd5339) · 3C XONG (12/2026, lý do vi phạm từ `banned_info.reasons[].description`; xem cuối file)

## 1. Yêu cầu (nguyên văn)

> thế này cũng dở, có thể check nếu không có lệnh auto nào chạy, mở list shop, vào shop và thực hiện xóa luôn. nếu có
> lệnh auto, sau khi auto xong, sẽ xóa luôn, bỏ chế độ 24h đi vì nếu gắn vid thì sẽ mất khá nhiều thời gian
>
> vừa mới sync lại shop alina99.store, vi phạm 72, nhưng bấm vào thì list rỗng

## 2. Hiện trạng

- Product Man "Xoá N SP đã chọn khỏi Shopee" (`MainViewModel.ShopeeDelete.cs`) chỉ tạo YÊU CẦU XOÁ trên Hub (user gõ đúng số SP
  → `confirmedCount`), hết hạn sau 24 giờ. Xoá thật chỉ khi user mở list shop (lane Xem), vào đúng shop, bấm "Xoá các SP đã
  chọn" rồi "Xác nhận" trên extension seller-sync (`content.js` ~:646-:1564: đọc yêu cầu, claim, xoá theo lô qua cầu nối).
- Auto ribbon Product Man (Đồng bộ / Gắn video / Xoá bản nháp): `OrdersBridgeSession.ChayQuanLySpMoiShopAsync`
  (`app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.QuanLySp.cs`, enum `ViecQuanLySp`), lệnh `__ssApp` →
  `app-drive.js`; host `app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost*.cs` (IAutoProductMan). Xoá bản nháp có cờ
  launch `deleteDrafts` + xác minh shop trước xoá (`XacMinhShopTruocXoaAsync` / `DoiChieuShopTruocXoa`), nghỉ 1–2 phút giữa
  shop, luật 429/403.
- Hub thật (2026-12-11) — alina99.store = "Alina Store1" (1843718137): violation banned 35 + deleted 36 + live-deboosted 1 = 72,
  reviewing 8 — dữ liệu ĐÚNG. Tab "Vi phạm (72)" hiện đúng số nhưng lưới rỗng ⇒ lỗi ở Product Man: số trên tab đếm trước bộ lọc
  phụ, còn lưới áp thêm "Lọc SP trùng SKU" / "Lọc SP không bán được" (chỉ chứa SP live) / ô tìm / lọc con… → rỗng mà không nói vì sao.
- Hub thật: `violation_reason` của banned/deleted phần lớn là SỐ ("3847" ×36, "4935" ×33) — trình đọc nhặt nhầm mã lý do thay
  vì chữ; `violation_kind` / `deadline` trống; giá / tồn của banned+deleted trống (danh sách Shopee không trả). Chờ mẫu JSON từ user.

## 3. Thiết kế

### A. Tự xoá SP đang bán theo yêu cầu
1. Việc mới trong auto: `ViecQuanLySp.XoaSpDangBan` — chỉ chạy cho các shop CÓ yêu cầu xoá `pending` có `confirmedCount > 0`
   (yêu cầu cũ thiếu số xác nhận: KHÔNG tự xoá, giữ đường bấm tay). Mỗi shop: mở shop → xác minh shop như Xoá bản nháp →
   lệnh app-drive mới (vd `deleteLiveStart` / `deleteLiveStatus` / `deleteLiveStop`) làm ĐÚNG những gì panel extension làm khi
   user bấm "Xoá các SP đã chọn" + "Xác nhận" (đọc yêu cầu từ Hub, đọc SP đang bán, lập kế hoạch, claim, xoá theo lô, kiểm
   trạng thái yêu cầu trước MỖI lô, báo kết quả về Hub) — tái dùng code panel, không viết luồng xoá thứ hai. Chỉ nhận lệnh
   trên lane Xem có `appDriveKey` VÀ cờ launch riêng (vd `deleteLive: true`, như `deleteDrafts`); cửa sổ chạy xoá đóng sau lượt,
   không tái dùng. Lệnh mang shopId; extension từ chối nếu shop của tab khác.
2. Kích hoạt:
   - Ngay sau khi user tạo yêu cầu (đã gõ số xác nhận ở Product Man): nếu KHÔNG có auto nào chạy → tự chạy XoaSpDangBan (đóng
     Brave "Mở list shop" đang mở như các auto khác). Nếu ĐANG có auto → xếp hàng; auto đó xong thì tự chạy XoaSpDangBan.
   - Nhịp nền 5 phút của Product Man: nếu không có auto nào chạy và Hub còn yêu cầu pending (đã xác nhận) của shop nào thì tự chạy
     (bù trường hợp app tắt giữa chừng / yêu cầu tạo từ máy khác) — chỉ shop gắn được tài khoản/list shop trên máy này.
   - Hiện trạng thái rõ ràng ở ribbon / khối yêu cầu xoá: "Chờ auto … xong rồi xoá", "Đang xoá shop X (n/N)", kết quả.
3. Bỏ hạn 24 giờ: yêu cầu pending không tự hết hạn (Hub + Product Man + extension: chữ, kiểm hạn). Vẫn huỷ được bằng nút "Huỷ yêu cầu".
   Kiểm tra mọi chỗ dùng hạn (Hub expire job / query, extension `expires`, test).
4. Bảo toàn chốt an toàn hiện có: Hub lọc lại SP còn xoá được; extension kiểm SP còn live + đúng shop + claim; số xác nhận.
   429/403 + nghỉ 1–2 phút giữa shop như các auto khác; UpdateGate hoãn cập nhật khi đang chạy.
5. Sửa chữ cũ "Mở list shop trên app check đơn" → nút ribbon Product Man / tự xoá.

### B. Tab Vi phạm (và các tab khác) rỗng vì bộ lọc phụ
- "Lọc SP không bán được" chỉ có nghĩa với SP đang hoạt động: ở tab Vi phạm / Chờ duyệt / Bản nháp / Không còn thì KHÔNG áp
  (hoặc cách khác hợp lý — giữ đúng chốt chọn-xoá của chế độ không-bán-được). Lưới rỗng mà tab có SP ⇒ hiện dòng giải thích
  "N SP bị ẩn do: Lọc SP trùng SKU / ô tìm tên / …". Test VM.

### C. Lý do vi phạm đang là mã số — ĐÃ SỬA sau khi có Response thật (xem "3C" ở mục 5).

## 4. Nghiệm thu
Build 0 lỗi; test từng project không đỏ thêm; node seller-sync + orders xanh (byte-copy); test mới: kích hoạt (rảnh / đang auto /
nhịp nền), chỉ yêu cầu có confirmedCount, xác minh shop, cờ launch, lệnh app-drive xoá (fake), không hết hạn, tab Vi phạm + bộ lọc.

## 5. Báo cáo thực thi (3A + 3B + 3C)

### Vòng sửa phản biện (11/12/2026)
- **Opt-in `autoDelete`** (Hub migration 18, cột `auto_delete NOT NULL DEFAULT false`): Product Man mới gửi `autoDelete:true` khi có số xác nhận; client cũ không gửi ⇒ false ⇒ không bao giờ tự xoá và vẫn hết hạn 24h (hết hạn lười chỉ với `NOT auto_delete`). Route `pending-delete-requests`, nhịp nền, trigger sau tạo và `deleteLiveStart` của extension đều chỉ nhận `autoDelete`. Gộp giữ true chỉ khi client mới gửi.
- **Không lặp vô hạn**: không có SP đủ điều kiện ⇒ extension chốt yêu cầu trên Hub (lỗi tạm không chốt); host đếm lỗi theo requestId, lùi nhịp 30'/1h/2h/4h/6h, dừng tự xoá sau 5 lần, lưu bền; UI hiện cách làm tiếp.
- **Cửa sổ list shop của người dùng**: nhịp nền không đóng; xếp hàng, chạy khi cửa sổ đóng; việc người dùng khởi động hỏi xác nhận (mặc định Không).
- **Dừng**: dấu bền theo yêu cầu, chỉ bị xoá khi tạo/gộp yêu cầu mới hoặc nút "Chạy lại tự xoá"; Dừng việc khác chỉ bỏ lượt hàng hiện tại.
- **Dừng / thoát giữa lượt xoá**: chờ extension báo kết thúc (≤60s ở extension, ≤70s ở session, ≤80s host; thoát app ≤25s) rồi mới đóng Brave.
- **Hai shop cùng nhãn picker / race**: xếp lại hàng, không đánh dấu đã thử.
- Test: XemLane 112, ProductMan 621, Core 388, Hub 459 (+PgFact mới chưa chạy được vì máy không có Postgres), node seller-sync 542, orders 113.

**3A — tự xoá SP đang bán**
- Kích hoạt: sau khi tạo / gộp yêu cầu có `confirmedCount` > 0, `MainViewModel.TuXoaSauKhiTaoYeuCau` gọi `IAutoProductMan.RequestAutoDeleteLive(targets, userInitiated: true)`; nhịp nền 5 phút (`TickDongBoNenAsync` → `TuXoaTheoNhipNenAsync`) hỏi route Hub MỚI `GET /api/seller-shops/pending-delete-requests` rồi gọi với `userInitiated: false`. Hub cũ trả 404 ⇒ `HubClient` trả null ⇒ im lặng.
- Host `XemLaneHost.XoaLive.cs`: tìm tài khoản giữ shop (`TimTaiKhoanMoShop`), hàng `_hangXoaLive`; rảnh ⇒ chạy ngay, đang có việc tự động ⇒ xếp hàng và chạy ngay sau việc đó (`TiepTucHangXoaLiveSauViec` ở cuối `ChayQuanLySpAsync`); việc bị Dừng ⇒ bỏ hàng + tạm dừng nhịp nền 30'; nhịp nền bỏ qua shop vừa thử trong 30'.
- Lệnh / cờ mới: `ViecQuanLySp.XoaSpDangBan` (`deleteLive`), cờ `deleteLive` trong `app-config.json` (riêng với `deleteDrafts`, chỉ ghi cho lượt này), app-drive `deleteLiveStart/Status/Stop` tái dùng `prepareDeleteLive` + `confirmDeleteLive` của content.js (không có đường xoá thứ hai).
- Chuỗi an toàn: chỉ làn Xem + `appDriveKey`; xác minh shop trước khi xoá (`XacMinhShopTruocXoaAsync` + `DoiChieuShopTruocXoa` + `KhopMucTieuXoaLive`); lệnh mang `shopId` (extension đối chiếu `cnsc_shop_id`); chỉ kế hoạch `oneClick` (đã có `confirmedCount`, `count <= confirmedCount`) mới tự xoá, yêu cầu cũ vẫn xoá tay; cửa sổ đóng sau lượt; nghỉ 1–2' giữa shop, quy tắc 429/403 giữ nguyên; Shell hoãn cập nhật tự động khi `DangXoaSpTuDong`.
- Bỏ hạn 24 giờ: Hub (`ExpireSellerShopDeleteRequestsAsync` thành no-op, giữ chỗ gọi), `SellerShopLimits.DeleteRequestTtlHours` xoá, chữ trong Product Man (`DeleteRouteText` / `DuongXoaTrongCuaSoXem`, cũng sửa câu "Mở list shop trên app check đơn"), extension không có kiểm hạn riêng.
- Tương thích: extension / client cũ không bị ảnh hưởng (route mới chỉ thêm; client cũ không gọi). Cần deploy Hub để (a) route `pending-delete-requests` (nhịp nền tự xoá), (b) bỏ hạn 24 giờ phía server. Chưa deploy Hub thì tự xoá khi vừa tạo yêu cầu vẫn chạy, chỉ nhịp nền im lặng và yêu cầu cũ vẫn bị Hub huỷ sau 24 giờ.

**3B — tab Vi phạm (72) nhưng lưới rỗng**
- Nguyên nhân: lọc "không bán được" (chỉ chứa SP live) chồng lên MỌI tab ⇒ tab Vi phạm / Bản nháp / Chờ duyệt rỗng; các bộ lọc phụ khác ẩn âm thầm.
- Sửa `MainViewModel.Shopee.cs`: lọc "không bán được" chỉ ẩn dòng ở tab Đang hoạt động / Tất cả; ở tab khác dòng KHÔNG tick được nếu ngoài kết quả lọc (`ShopeeProductRow.NgoaiKetQuaLoc`) nên luật chọn xoá giữ nguyên; thêm `LuoiTrongText` (dòng "Tab này có N SP nhưng đang bị ẩn hết do: …") hiện khi lưới rỗng mà tab còn SP.

**Kiểm thử**: xem commit; node seller-sync 538, orders 112; PM 617; XemLane 106; Core / Hub / Suite / Orders ghi ở báo cáo cuối.

### Vòng 3 (2026-12-11): nhận shop bằng shop_info + bỏ cửa sổ tiến độ
- **Lỗi thật** (yêu cầu #7, shop 1843715002): C# xác minh qua shop_info ĐẠT, nhưng `ping` của app-drive chỉ đọc `cnsc_shop_id` từ URL; sau "Chi tiết" URL không còn id ⇒ "sai shop — không xoá". `deleteDraftsStart` / `deleteLiveStart` cùng lỗi tiềm ẩn.
- **Thiết kế**: `ping` GIỮ NHANH (chỉ URL, không mạng; app ping mỗi 3 s, `moiPingMs` 3 s). Thêm `ops.shopId()` (content.js: `core.readShopInfo(fetchJsonTimed, cds)`, gộp lượt đang bay, nhớ 30 s theo URL, lỗi ⇒ null) và lệnh app-drive `shopId` (chậm, ≤30 s) trả `{shopId, nguon, mismatch}`. `flow-seller-app.js`: việc xoá mà ping không có id ⇒ gửi `shopId` với hạn `motTinMs` (20 s), thử lại tối đa 3 lần. `deleteDraftsStart` / `deleteLiveStart` tự xác định shop tab qua helper `tabShop` (URL ưu tiên; có cả shop_info mà khác ⇒ `shop-mismatch`; shop_info lỗi + URL có id ⇒ như cũ; không có nguồn nào ⇒ từ chối). Pipeline vẫn kiểm `plan.shopId === shopId lệnh`. `sync-core.js` không đụng (byte copy nguyên).
- **Bỏ cửa sổ tiến độ**: xoá `QuanLySpWindow` / `QuanLySpDialog` / `QuanLySpViewModel` (+ 2 test cửa sổ); `LuotTuDong` (không UI) giữ trạng thái; `IAutoProductMan.NhatKyTuDong` (mặc định no-op) phát mọi dòng log làn Xem (`[Tự động]` / `[Cửa sổ xem]`) + tiến độ chặn nhịp 5 s/shop; `MainViewModel.GhiLogTuDong` xếp hàng + gom lô vào `LogText`; ribbon `thongBao` (từ chối / lỗi) thành dòng log thay `Dialogs.Notify`. Giữ hộp xác nhận (Xoá bản nháp, mặc định Không). Tệp log xem-lane không đổi.
- **Kèm**: cột chi tiết shop màn Đồng bộ Shopee 350 → 430 (cột lưới SP MinWidth 420 → 340 để tổng tối thiểu 270+12+430+12+340 không đổi).
- **Test**: node seller-sync 545 (+3), orders 115 (+2); ProductMan 622 (+1); XemLane 112 (−2 cửa sổ, +2 log); XuLyDonShopee / Suite xem báo cáo cuối.

**Sửa phản biện vòng 3** (cùng ngày, commit riêng):
- Xoá bản nháp đối chiếu shop của KẾ HOẠCH với shop của lệnh (`prepareDelete` trả `shopId` cả ở nhánh rỗng; lệch / thiếu ⇒ `cancelDelete` + báo "sai shop"). `tabShop` KHÔNG còn cache dương 30 s: `ops.shopId()` chỉ gộp lượt đang bay, đọc mới mỗi lệnh; trả `{id, error}`; trang chọn shop ⇒ id null; giữ chốt `typeof cds === "string"`; lỗi / ném đồng bộ đều gỡ khỏi "đang bay" (hết TDZ).
- Lỗi shop_info đi hết đường: lệnh `shopId` trả `error`; `flow-seller-app` phân loại bằng `phanLoaiLoi` (429 ⇒ rate-limit, đăng nhập ⇒ login, dừng ngay; lỗi khác thử lại trong 3 lần rồi báo nguyên văn — "HTTP 403" để C# suy `forbidden`); mismatch nêu cả hai id (shop_info, URL, yêu cầu).
- Nút Dừng ribbon bật cả khi host tự chạy tự xoá (`DangChay || DangXoaSpTuDong`, làm mới theo `AutoDeleteLiveStatusChanged`); đường Dừng = `CloseListShop` → `DungCoChoXoaLive` (dấu "người dùng Dừng" bền theo yêu cầu, "Chạy lại tự xoá" bỏ dấu) — có test.
- Log Product Man gọn: chỉ sự kiện chọn lọc (mở lượt, bắt đầu shop, kết quả shop, nghỉ / chờ 429 / thử lại, lỗi cả lượt, tổng kết, trạng thái tự xoá), mỗi sự kiện một dòng, một tiền tố `[Tự động]`; bỏ nhịp tiến độ (chỉ ribbon) và chatter phiên; chống trùng liên tiếp. Ribbon không báo lại từ chối của host; `thongBao` rơi về `Dialogs.Notify` khi Product Man chưa chạy (`ShellViewModel.BaoCauTuDong`).
- Test: node seller-sync 549, orders 116; ProductMan 622; XemLane 112; Suite 164 (1 lỗi cũ KmVongBon); XuLyDonShopee 3135/3136 (1 lỗi cũ MoListShop).

### 3C (11/12/2026): lý do vi phạm lấy chữ từ `banned_info.reasons[].description`
- **Lỗi**: `violationReasonOf` đoán theo tên khoá; `banned_info.banned_reason` (mảng MÃ, vd ["4935"]) đứng trước `reasons` ⇒ Product Man hiện mã số.
- **Extension** (`sync-core.js`, bản chép byte ở `shopee-orders/shared/seller-sync-core.js`): `structuredReasons` nhận mọi object con (hoặc chính dòng SP) có mảng `reasons` mà phần tử có `description` chữ ⇒ một cài đặt cho banned / deleted / deboosted / reviewing.
  `violationReason` = mô tả (Trim, khử trùng, nối "; ") + `VIOLATION_DETAIL_SEP` (= "\n") + hướng dẫn (`explanation` bỏ mẫu `{{text: 'X', url: 'U'}}` → X, gom khoảng trắng một dòng, khử trùng, nối " | ", cắt "…" cho tổng ≤ `LIMITS.maxText` 500; mô tả KHÔNG bị cắt trừ khi một mình quá 500).
  Không có mô tả dùng được ⇒ cách đoán cũ ⇒ cuối cùng mã `reasons[].id`. `violationDeadline`: có `days_to_fix` ⇒ CHỈ `days_to_fix > 0` mới lấy `deadline_to_fix` (sớm nhất); `days_to_fix = 0` (deadline = banned_time) ⇒ null; banned_time / modify_time / create_time không bao giờ thành hạn.
  `violationKind` giữ nguyên (mẫu này cho null, không sinh rác); `modifiedAt` vẫn từ `modify_time`; không đụng luật Rut/GiuCo của Hub.
- **Ngăn cách "\n"**: đọc `ProductDb.SellerShops.cs` (chỉ đọc): `NormalizeViolation` → `Cut` chỉ bỏ chuỗi toàn khoảng trắng và cắt ở 500 (không Trim / gộp xuống dòng); cột ghi đè bằng `GiuCo(...)` ⇒ lượt đồng bộ kế tiếp GHI ĐÈ `violation_reason` của SP vi phạm bằng chữ mới (mã cũ tự hết; riêng cờ deboosted của SP live có thể giữ giá trị cũ khi danh sách Hạn chế hiển thị không đọc đủ). KHÔNG đổi Hub, không migration.
- **Product Man**: `SellerShopViolation.DetailSeparator` / `Split` (`app/Shopee.Core/Coordination/SellerShopDtos.cs`; test Core ghim cùng chuỗi "\n" với test node). `ShopeeProductRow.ViolationReasonText` = phần ngắn (ô lưới + cột gọn "Vi phạm"), `ViolationReasonDetail` = hướng dẫn;
  ô "Lý do vi phạm" có tooltip riêng (`ProductManView.xaml`: lý do đậm, hướng dẫn xuống dòng MaxWidth 420, `ShowDuration` 60 giây, thêm loại / loại vi phạm / hạn); các cột khác giữ tooltip chuỗi cũ (chỉ lý do ngắn). Dòng cũ còn là mã "4935" hiển thị như trước tới lần đồng bộ sau. Không có chỗ nào khác đọc `ViolationReason` (không có xuất Excel / lọc / trang Hub in giá trị này).
- **Test**: node extra-lists +9 (mẫu thật rút gọn, hai lý do, mô tả rỗng ⇒ mã, khoá bọc lạ, cắt 500, hạn, kind, đọc qua `runSync`); Core +1 (`Split` + hằng số); ProductMan +1 (dòng VM). Số liệu: node seller-sync 574, orders 116; Core 389 (+4 bỏ qua có sẵn); ProductMan 623.

### Vòng 4 (2026-12-11): SP bị Shopee khoá xoá (đang khuyến mãi)
- **Lỗi thật** (yêu cầu #7, Shop9x Store, 2 SP): Shopee xoá được 1, từ chối SP kia bằng HTTP 200 + code 1000105005 "lock: {itemID: 56020012051, [lockID: 51, msg: MPSKU has promotion, cannot delete MPSKU]}" (khoá VĨNH VIỄN tới khi người bán gỡ khỏi khuyến mãi). App ghi "lỗi lần 4/5, thử lại sau 240 phút" dù Hub đã chốt yêu cầu `done`; thông báo là chữ Shopee thô; nhiều lô thì một SP khoá làm DỪNG hết lô sau.
- **Extension** (`sync-core.js`, bản chép byte ở `shopee-orders/shared/seller-sync-core.js`): `SHOPEE_LOCK_CODE`, `parseLockRefusal(status, json, batchIds)` (HTTP 200 + code khoá HOẶC message có "lock:" + ≥1 `itemID: <số>`; MỌI id nêu phải thuộc lô vừa gửi, không thì null ⇒ dừng như cũ), `lockReason` ("has promotion" ⇒ "SP đang trong chương trình khuyến mãi — gỡ khỏi khuyến mãi trên Shopee rồi tạo yêu cầu xoá mới"; msg khác ⇒ "Shopee khoá không cho xoá (<msg>)"). `runWriteBatches` nhận `spec.lockRefusal` (chỉ xoá SP đang bán đặt; xoá bản nháp KHÔNG đổi): sau khoá ở lô k → coi id nêu là chưa xoá chắc chắn, đọc lại live+nháp (chờ settle) xem SP khác của lô có mất không, SP còn lại không bị nêu ⇒ lô bổ sung ngay sau (đúng MỘT lần mỗi id), rồi đi tiếp lô k+1 với đủ chốt (Hub hỏi lại + giữ chỗ + shop_info trước MỖI lô). Trần = số lô gốc + 1 lần khoá; vượt ⇒ lỗi lô, dừng. Đọc lại lỗi / đổi shop sau khoá ⇒ dừng. Lô bổ sung lỗi KHÔNG phải khoá, 429 / 403, Dừng ⇒ dừng như cũ.
- **Kết quả**: phần còn lại chỉ gồm SP khoá (không có gì chưa kết luận, không dừng, không lỗi lô) ⇒ `ok:true` + `lockedItems`; báo Hub "đã xoá N/R; M SP Shopee khoá không xoá được: <lý do> (id …); K SP khác chưa xoá" (không đổi Hub; yêu cầu vẫn `done`); `content.js` trả `lockedIds` + `lockNote`; `app-drive.js` `deleteLiveStatus` thêm `khoaIds` + `ghiChu`; `flow-seller-app.js` gửi `sellerAppKetQua` `{ok:true, canhBao:"sp-bi-khoa", tomTat:<ghi chú>}`.
- **App**: `KetQuaQuanLySpMotShop.CanhBao` (từ `canhBao` chuỗi không rỗng, chỉ khi ok) ⇒ `XemLaneHost.GhiHoanTatCoGhiChu` = `GhiThanhCong` (SoLanLoi 0, nghỉ cố định 30', không lùi nhịp) + dòng log "[Tự xoá SP đang bán] <shop> (yêu cầu #N): đã xoá a/b — … (id …); gỡ khỏi khuyến mãi / mở khoá trên Shopee rồi tạo yêu cầu xoá mới…". Tương thích: extension cũ + app mới ⇒ không có `canhBao` ⇒ ok:false như trước; extension mới + app cũ ⇒ app đọc ok:true (trường lạ bị bỏ) ⇒ lượt xong.
- **Dọn entry cũ (mục 5)**: không có "timer" riêng — chỉ nhịp nền 5'. Hub hết pending thì `RequestAutoDeleteLive` KHÔNG BAO GIỜ được gọi cho yêu cầu đó (không mở trình duyệt, không đếm lỗi thêm), nhưng entry bền (vd #7 "lỗi lần 4/5") nằm lại tới 30 ngày. Thêm `IAutoProductMan.DonTrangThaiYeuCauDaXong(pending)` (mặc định no-op) gọi ở `TuXoaTheoNhipNenAsync` khi Hub trả được danh sách (kể cả rỗng; Hub lỗi / 404 ⇒ không gọi): host xoá entry không còn pending, bỏ qua entry cập nhật < 2 phút / đang chạy / còn trong hàng; im lặng.
- **Không làm**: không xoá entry NGAY khi lượt khoá xong (giữ nghỉ 30' phòng khi Hub chưa nhận kết quả — dọn ở nhịp nền kế); không tự gỡ SP khỏi khuyến mãi (ngoài phạm vi, cần API khác).
- **Test**: node seller-sync +10 (`delete-live-lock.test.mjs`) +1 (app-drive), orders +1; XemLane +4, ProductMan +1, XuLyDonShopee +1.
- **Sửa phản biện (2026-12-11, commit sau 61318bc)**: (1) Shopee chỉ nêu SP khoá ĐẦU TIÊN ⇒ lô bổ sung giờ lặp lại với phần còn lại MIỄN LÀ mỗi lần khoá nêu ≥1 id mới của lô vừa gửi (lô co lại ngặt ⇒ tổng lần khoá ≤ số SP; trần dự phòng min(số SP+1, 200)); mọi lần gửi lại đi qua đầu vòng lặp (Dừng, hỏi Hub, giữ chỗ, shop_info) và chỉ id thuộc kế hoạch. Chạm trần ⇒ "xong kèm ghi chú" (… K SP khác chưa xoá — tạo yêu cầu mới cho phần còn lại), KHÔNG phải lỗi để thử lại vì Hub đã chốt done. (2) Parser chặt: đúng code 1000105005 VÀ `\block\s*:` VÀ mọi id nêu có msg đọc được (+ HTTP 200, id ∈ lô). (3) Phần còn lại không bị nêu = Shopee từ chối cả lô ⇒ explicitFailed ngay lúc khoá (Dừng / Hub huỷ giữa chừng ra kết luận verified đúng); bỏ dấu khi lô bổ sung báo xong. (4) `content.js` chỉ phát `lockedIds`/`lockNote` khi Hub ĐÃ NHẬN báo cáo; chưa nhận ⇒ ok:false + chữ vẫn nêu SP khoá (app đếm lỗi, lùi nhịp, trần 5) — tránh mở lại Brave mỗi 30 phút mãi. (5) Bỏ đọc lại thừa: không đọc ở handleLock khi không có gì để theo dõi hoặc đã Dừng; id explicitFailed không kéo dài vòng chờ settle. (6) `HubClient.GetSellerShopPendingDeleteRequestsAsync`: thân null / không có mảng requests ⇒ null (không dọn entry nào). Test: delete-live-lock +6 (16), delete-live-content +2, HubClientPendingDeleteTests +5, XemLane +1.
- **Sửa phản biện lần 2**: không kết luận "chưa xoá" khi chưa đọc lại đủ. Luật: `explicitFailed` (chắc chắn chưa xoá, loại khỏi "chưa kết luận") chỉ gồm id Shopee NÊU TÊN khoá, id lô bị từ chối rõ (code số ≠ 0, 429 / 403), và id còn hiện SAU vòng chờ đủ ở lần đọc lại sau khoá (để gửi lại; dấu bỏ NGAY khi lô bổ sung được GỬI — lỗi mạng / 5xx của lô đó ⇒ chưa kết luận như lô thường). Dừng ngay sau khoá / trong vòng chờ ⇒ không đánh dấu id không bị nêu, để kiểm cuối (có vòng chờ) quyết; Dừng lúc lô cuối bị khoá ⇒ `stopped:true`. Vòng chờ cuối chỉ bỏ qua id SP khoá (`noSettle`); lỗi lô lạ (HTTP 200 + code ≠ 0 không phải khoá) giữ vòng chờ như trước 61318bc. Test: delete-live-lock +4 (N7+B, N8, N9, C; world có `lagReads`).
