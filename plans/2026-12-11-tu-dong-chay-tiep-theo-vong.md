# Plan: Tự động Product Man chạy tiếp theo vòng (không lặp lại từ shop đầu)

- **Ngày:** 2026-12-11
- **Trạng thái:** XONG (đã nghiệm thu, commit & publish Suite local 2026-12-11)
- **Nhánh:** `feat/harvest-app`
- **Người lập:** phiên chính · **Người thực thi:** dev subagent

## 1. Bối cảnh & mục tiêu

Lời user:

> việc đồng bộ, cứ mỗi lần chạy là lại chạy lại từ đầu, không lưu được theo vòng, vd vòng này chạy đến shop xxx rồi,
> thì lần sau sẽ tiếp từ xxx + 1 chứ không phải chạy từ đầu nữa
>
> cả các auto action khác, chắc cũng chạy lại từ đầu chứ không chạy theo vòng

Hiện trạng (đã khảo sát): `OrdersBridgeSession.ChayCacShopQuanLySpAsync` (`app/Orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.QuanLySp.cs`)
luôn `for (var i = 0; i < shops.Count; i++)` trên toàn bộ danh sách shop vừa đọc. Host `XemLaneHost.ChayQuanLySpAsync`
(`app/ProductMan/Shopee.ProductMan.XemLane/XemLaneHost.TuDong.cs`) không nhớ gì giữa hai lượt. Lượt nào bị ngắt
(Dừng, 429 ba shop liên tiếp, captcha, thoát / cập nhật app) thì lượt sau lại chạy từ shop 1, các shop cuối danh sách
không bao giờ tới lượt. Mỗi shop tốn 1–2 phút nghỉ + thời gian việc, nên chạy lại shop đã xong là rất phí và dễ bị 429.

Mục tiêu: mỗi (tài khoản, việc) có một **vòng** lưu bền trên đĩa. Lượt sau chỉ chạy các shop **chưa xong trong vòng
đang dở**; hết vòng thì lượt kế bắt đầu vòng mới từ shop đầu.

## 2. Luật vòng (đã chốt)

- Áp cho ba việc có nút trên ribbon: **Đồng bộ** (`DongBo`), **Gắn video** (`Video`), **Xoá bản nháp** (`XoaNhap`).
  **KHÔNG** áp cho `XoaSpDangBan` (chạy theo bảng mục tiêu của yêu cầu xoá, đã có trạng thái bền riêng).
- Khoá vòng = (accountId, việc). Shop nhận diện bằng `OrdersBridgeSession.KhoaShop(shop)` (= `KetQuaQuanLySpMotShop.ShopLogin`),
  KHÔNG bằng số thứ tự (danh sách shop có thể đổi).
- **LUẬT ĐÁNH DẤU CUỐI (sửa sau phản biện vòng 1 và 2)** — "đã tới lượt trong vòng" (hàm thuần `VongTuDong.TinhLaDaToiLuot`, ghi xuống đĩa NGAY khi có kết quả):
  - shop `Ok` (kể cả `CanhBao`) ⇒ ĐÃ tới lượt;
  - shop lỗi mà `Loai` là `rate-limit` hoặc `forbidden` (Shopee từ chối RIÊNG shop đó — đã hoãn / thử lại cuối lượt) ⇒ ĐÃ tới lượt, chạy lại ở VÒNG SAU. Tên shop được giữ trong `BiTuChoi` của vòng (gỡ khi shop sau đó `Ok`);
  - lỗi THƯỜNG (`Loai` null / loại khác: extension hết giờ, gửi lệnh lỗi, "sai shop — không xoá", xác minh không chắc, trình duyệt đóng…) ⇒ KHÔNG đánh dấu: lượt chạy tiếp của CÙNG vòng chạy lại shop đó, theo thứ tự picker. Lý do: lỗi hạ tầng (extension hỏng ⇒ mọi shop hết giờ ⇒ người dùng Dừng, sửa, bấm lại) không được lặng lẽ bị bỏ qua tới vòng sau; lỗi thường không nuôi bộ đếm 429 liên tiếp và không dừng lượt, và lượt chạy tới cuối danh sách là hết vòng; còn trường hợp lượt cứ dừng sớm ngay sau shop lỗi thường (vd "không về được picker") thì CHỐT CHỐNG KẸT bên dưới cắt vòng (không còn "không thể ghim");
  - kết quả thử lại thay kết quả cũ: `Ok` hoặc 429/403 ⇒ đánh dấu (Ok còn gỡ tên khỏi `BiTuChoi`); lỗi thường ⇒ KHÔNG đổi gì — shop đã đánh dấu vì 429/403 GIỮ dấu tới hết vòng;
  - NGOẠI LỆ: shop có `ShopGayDung` (kết quả của nó làm dừng cả lượt: captcha, login, no-app, hub, no-ext, shop thứ ba của chuỗi 429 liên tiếp, shop thứ hai của cặp 429 khi hết lần chờ nguội — cả ở lần thử lại cuối lượt) bị BỎ dấu và gỡ khỏi `BiTuChoi` sau lượt: lượt sau bắt đầu lại ở đó. Khi lượt bị HUỶ đúng lúc đóng tab best-effort sau kết quả gây dừng (không có `KetQuaQuanLySp`), host đọc `OrdersBridgeSession.ShopGayDungLuotNay` (Core đặt NGAY khi quyết định dừng, xoá đầu mỗi lượt).
- **Chốt chống kẹt (phản biện A1 vòng 2, mở rộng vòng 3):** lượt nào cũng bắt đầu lại ở shop gây dừng "cứng" (login / hub / captcha riêng shop) hoặc ở shop lỗi thường rồi dừng sớm ("không về được trang chọn shop", `Loi` sau `chonShop`) thì các shop trước đó không bao giờ được đồng bộ lại. Vòng lưu `SoLanDungKhongTien` = số lượt LIỀN dừng sớm (`LyDoDung` / `Loi` / captcha, CÓ HAY KHÔNG `ShopGayDung`) mà không đánh dấu thêm shop nào; lượt đánh dấu thêm ≥ 1 shop ⇒ về 0; người dùng Dừng và lượt hết danh sách giữ nguyên (không tăng, không đặt lại); lượt không tới `chonShop` không đụng vào vòng. Chạm `NguongKetVong` = 3 ⇒ KẾT THÚC vòng (xoá trạng thái) + một dòng log "vòng bị kẹt — N lượt liền dừng sớm mà không chạy thêm được shop nào (lần cuối dừng ở shop X — chỉ khi lượt đó có shop gây dừng) — lần chạy sau bắt đầu vòng mới từ shop đầu". Ngưỡng 3 để hai lần dừng tạm toàn tài khoản (Product Man chưa sẵn sàng, captcha) không làm mất vị trí chạy tiếp. KHÔNG bỏ qua shop kẹt (lỗi toàn tài khoản như no-app không được đốt hết shop).
- Lượt mới: danh sách chạy = các shop vừa đọc được mà CHƯA tới lượt trong vòng, giữ đúng thứ tự picker. Vậy lượt trước
  chạy tới shop xxx thì lượt này bắt đầu ở xxx + 1. Shop bị Shopee từ chối (429/403) chạy lại ở VÒNG SAU; lỗi thường chạy lại ở lượt sau của cùng vòng (xem luật đánh dấu).
- Hai shop trùng khoá (`KhoaShop` giống nhau trong cùng danh sách) không bao giờ bị bỏ qua: luôn chạy cả hai.
- Vòng **kết thúc** khi một lượt chạy hết danh sách của nó mà không dừng sớm: không bị huỷ, `LyDoDung` null, `Loi` null,
  không captcha. Khi đó xoá trạng thái vòng (dù còn shop lỗi — shop lỗi vĩnh viễn không được giữ vòng kẹt mãi). Lượt kế
  = vòng mới, chạy tất cả từ shop đầu.
- Lượt bị ngắt (Dừng / huỷ / dừng sớm / lỗi trước khi chạy shop nào): GIỮ trạng thái vòng.
- Trạng thái vòng mà không còn shop hiện có nào chưa tới lượt (ví dụ bị ngắt đúng lúc cuối) ⇒ coi như vòng đã hết: bắt đầu vòng mới,
  chạy tất cả. Con số "vòng còn dở N shop" ở log cuối lượt lấy từ CHÍNH hàm chọn shop của lượt sau (`ChonShopTheoVong`) nên luôn bằng số "còn N/M" ở dòng đầu lượt sau (kể cả khi có khoá trùng);
  cuối vòng và ở "vòng còn dở", log nêu số + tên (tối đa 3, rồi "… (+N)") shop Shopee từ chối trong vòng "— sẽ chạy lại ở vòng sau", và với lượt chạy hết danh sách còn shop lỗi thường thì nêu cả các shop đó. Log không bao giờ khẳng định "mọi shop" đã chạy khi có shop chưa xong.
- Shop mới xuất hiện giữa vòng: chưa xong ⇒ được chạy. Shop đã biến mất: bỏ qua.
- Không có hạn theo thời gian (vòng dở từ hôm trước vẫn được chạy tiếp).
- Không có `ThuMucTrangThai` (null, như bản giả của test) ⇒ chỉ nhớ trong bộ nhớ của host, không ghi file.

## 3. Các bước thực hiện

1. **Core** (`OrdersBridgeSession.QuanLySp.cs`): `ChayQuanLySpMoiShopAsync` nhận thêm tham số tuỳ chọn cuối cùng
   `Func<IReadOnlyList<ShopListItem>, IReadOnlyList<ShopListItem>>? chonShop = null`. Sau khi đọc shop (và sau bước lọc
   `mucTieuXoaLive`), nếu `chonShop` khác null thì gọi nó để lấy danh sách sẽ chạy. Trả rỗng ⇒ kết quả `Loi` rõ ràng,
   không mở shop nào. Lỗi trong callback ⇒ chạy toàn bộ danh sách như cũ (ghi log). `null` ⇒ hành vi cũ, byte y hệt.
   `KetQuaQuanLySp.TongShop` và số `[i/n]` của tiến độ tính theo danh sách ĐÃ chọn. Hạn `hanNhan` của shop đầu tiên
   (`i == 0 && !laThuLai`) vẫn áp cho shop đầu của danh sách đã chọn.
2. **Hàm thuần** (đặt ở XemLane, có bảng test): `ChonShopTheoVong(danh sách shop, tập khoá đã xong)` → (danh sách chạy,
   có phải vòng mới không, số shop bỏ qua). `QuyetDinhSauLuot(...)` → giữ / xoá trạng thái vòng theo luật mục 2.
3. **Kho trạng thái bền** (XemLane, file mới, ví dụ `VongTuDong.cs`): file `tu-dong-vong.json` trong
   `IXemLaneServices.ThuMucTrangThai`, theo đúng cách `XemLaneHost.XoaLive.cs` đang lưu `tu-xoa-sp-trang-thai.json`
   (ghi file tạm rồi đổi tên; file hỏng / không đọc được ⇒ coi như chưa có vòng, không ném; có khoá để ghi từ nhiều luồng).
   Nội dung mỗi (accountId, việc): thời điểm bắt đầu vòng + danh sách khoá shop đã xong.
4. **Host** (`XemLaneHost.TuDong.cs`): với ba việc ở mục 2, trước khi gọi thân việc nạp trạng thái vòng; truyền `chonShop`
   xuống Core (qua chỗ nối test — xem mục 5); trong `baoShop` kết quả được ghi vào vòng ngay theo `TinhLaDaToiLuot` (Ok hoặc 429/403; lỗi thường không ghi); sau lượt áp `QuyetDinhSauLuot`.
   Ghi log Product Man (`NhatKyTuDong`, mỗi sự kiện một dòng): đầu lượt nói rõ "chạy tiếp vòng dở: còn N/M shop,
   K shop đã xong từ lượt trước (vòng bắt đầu HH:mm dd/MM), bắt đầu từ <tên shop>" hoặc "vòng mới: M shop"; cuối lượt
   "hết vòng — lần chạy sau bắt đầu vòng mới" hoặc "vòng còn dở N shop — lần chạy sau chạy tiếp".
5. **Chỗ nối test**: `ThanQuanLySp` hiện có chữ ký cố định và ~12 chỗ gán trong test. Ưu tiên KHÔNG đổi chữ ký đó: thêm
   chỗ nối mới (như cách `ThanXoaSpDangBan` đã làm) hoặc cách tương đương, sao cho các test cũ không phải sửa hàng loạt.
6. **Câu xác nhận Xoá bản nháp** (`AutoProductManRibbon.CauXacNhanXoaNhap`) đang nói "MỌI shop": nếu vòng xoá nháp đang
   dở thì lượt này chỉ xoá các shop còn lại — dòng log đầu lượt phải nói rõ điều đó. Không đổi hộp xác nhận.
7. **Tài liệu**: cập nhật đoạn "Tự động Product Man" trong `app/Orders/CLAUDE.md` và
   `app/ProductMan/Shopee.ProductMan.XemLane/CLAUDE.md` (file trạng thái mới, luật vòng).

## 4. Phạm vi

- **Làm:** các bước trên + test.
- **Không làm:** nút / giao diện "chạy lại từ đầu"; đổi luật 429 / 403; đổi extension; đổi `XoaSpDangBan`; Hub; publish Suite;
  commit (phiên chính lo sau nghiệm thu).

## 5. Tiêu chí nghiệm thu

- [x] `dotnet build ShopeeTools.sln`: 0 lỗi, không thêm cảnh báo (0 lỗi, 0 cảnh báo).
- [x] Test chạy TỪNG project một, không đỏ thêm so với baseline: `tests/XuLyDonShopee.Tests` (`QuanLySpRigTests` 132/132), `tests/Shopee.ProductMan.XemLane.Tests` (166/166), `tests/Shopee.ProductMan.Tests` (642/642), `tests/Shopee.Suite.Tests` (163 pass + 1 đỏ có sẵn `KmVongBonTests.MoiHamSinhCau_DeuPhaiNamTrongVongRaChuoi`).
- [x] Test mới, tối thiểu:
  - bảng ca hàm thuần `ChonShopTheoVong` (vòng trống; dở giữa chừng; mọi shop đã xong ⇒ vòng mới; shop mới; shop biến mất)
    và `QuyetDinhSauLuot`;
  - Core: `chonShop` lọc đúng, giữ thứ tự, `TongShop` / tiến độ theo danh sách đã chọn; trả rỗng; ném lỗi ⇒ chạy cả danh sách;
    `null` ⇒ như cũ;
  - Host: lượt 1 dừng sau shop 3/6 ⇒ lượt 2 chỉ chạy shop 4–6 ⇒ lượt 3 chạy lại cả 6; shop lỗi THƯỜNG ở lượt bị ngắt được chạy lại
    ở lượt sau của cùng vòng, còn shop bị Shopee từ chối (429/403) chỉ chạy lại ở vòng sau; lượt chạy hết nhưng còn shop lỗi ⇒ vòng vẫn kết thúc; trạng thái sống qua việc dựng lại host (đọc từ file);
    vòng của Đồng bộ không ảnh hưởng vòng của Gắn video, tài khoản A không ảnh hưởng tài khoản B; `XoaSpDangBan` không đọc /
    ghi trạng thái vòng; file trạng thái hỏng ⇒ chạy như vòng mới.

## 6. Rủi ro & lưu ý

- Lần thử lại cuối lượt gọi `khiXongShop` LẦN HAI cho cùng shop (thay kết quả): shop thử lại `Ok` phải được tính xong.
- Huỷ ném `OperationCanceledException` xuyên qua thân việc: trạng thái đã ghi theo từng shop nên không mất.
- KHÔNG xoá trạng thái vòng khi lượt bị từ chối trước khi chạy (cửa sổ xem đang bận, tài khoản không còn...).
- Luật "GIỮ NGUYÊN" trong `Shopee.ProductMan.XemLane/CLAUDE.md` không được đụng.
- Bản giả của test không được ghi vào thư mục dùng chung (`ThuMucTrangThai` null ⇒ chỉ trong bộ nhớ).

---

## Báo cáo thực thi

**Đã làm (dev, 2026-12-11):**
- Core: `ChayQuanLySpMoiShopAsync` nhận `chonShop` (tham số cuối, mặc định null). Gọi sau lọc `mucTieuXoaLive`; rỗng ⇒ `Loi`; ném lỗi ⇒ chạy cả danh sách (ghi log); null ⇒ như cũ (cùng dòng log). `TongShop`, `[i/n]`, hạn nhận lệnh shop đầu đều theo danh sách đã chọn.
- XemLane: file mới `VongTuDong.cs` (hàm thuần `CoVong`, `ChonShopTheoVong`, `QuyetDinhSauLuot` + kho bền `KhoVongTuDong`, tệp `tu-dong-vong.json`, ghi tạm + đổi tên, có khoá, hỏng ⇒ chưa có vòng).
  Định dạng: `{"Vong":[{"AccountId":5,"Viec":"DongBo","BatDau":"<UTC>","DaXong":["<KhoaShop>",...]}]}`.
- Host (`XemLaneHost.TuDong.cs`): chỗ nối MỚI `ThanQuanLySpTheoVong` (có `chonShop`; mặc định = đường thật). `ThanQuanLySp` giữ chữ ký, đổi mặc định thành null (gán khác null ⇒ thân giả chạy thay, bỏ qua chọn shop). Kết quả shop ghi vào vòng ngay trong `baoShop` (luật: xem mục 2 — bản ĐÃ SỬA ở vòng 1 và 2; chữ "shop Ok" của báo cáo gốc đã lỗi thời); log đầu / cuối lượt theo mục 3.4 và 3.6.
- Docs: `app/Orders/CLAUDE.md`, `Shopee.ProductMan.XemLane/CLAUDE.md`.

**Lệch plan / quyết định thêm:**
- ~~Vòng mới chỉ đặt lại trong bộ nhớ~~ — ĐÃ SỬA ở vòng 1: vòng mới được GHI TỆP ngay (`BatDauVongMoi`), bộ nhớ và tệp không lệch nhau.
- Chỉ kết thúc / ghi log cuối vòng khi hàm `chonShop` đã được gọi (Core đã đọc shop); lượt lỗi trước đó (đăng nhập…) không đụng vòng.
- Không đổi `AutoProductManRibbon.CauXacNhanXoaNhap` (đúng mục 6): chỉ thêm câu vào log đầu lượt.

**Test:** XemLane.Tests 117 → 136 (+19, 0 đỏ); XuLyDonShopee.Tests 3183 pass / 1 đỏ có sẵn (`MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`), 5 phút 2 giây (đã thêm 5 test Core `ChonShop_*`; KHÔNG chạy baseline trước khi sửa cho project này); ProductMan.Tests 642/642; Suite.Tests 163 pass / 1 đỏ có sẵn (`KmVongBonTests.MoiHamSinhCau_DeuPhaiNamTrongVongRaChuoi`). Build solution: 0 lỗi, 1 cảnh báo xUnit2013 có sẵn.

**Chưa kiểm chứng:** chưa chạy với Brave / extension thật; đường mặc định `ThanQuanLySpTheoVong` (truyền `chonShop` xuống Core thật) chỉ được test gián tiếp (Core test riêng + host test với thân giả).

## Sửa phản biện vòng 1 (11/12/2026)

**Đổi gì, vì sao:**
- **A1 (luật):** shop "đã tới lượt" = có KẾT QUẢ (Ok hay lỗi, kể cả 429/403 hoãn), ghi ngay mỗi kết quả; shop mà kết quả làm dừng cả lượt thì KHÔNG tính. Lý do: chạy lại shop lỗi trong lượt chạy tiếp làm các shop 429 dai dẳng dồn cạnh nhau ⇒ luật "ba shop 429 liên tiếp" dừng lượt giả, vòng không bao giờ hết.
  Core: `KetQuaQuanLySp` thêm trường cuối `string? ShopGayDung = null`; `ChayCacShopQuanLySpAsync` trả `(LyDoDung, ShopGayDung)` — điền ở vòng chính (dungCaLuot, captcha `BoQuaDongTab`) và vòng thử lại cuối lượt (dung, captcha); null ở "không về được picker sau shop X" (X vẫn tính). Host bỏ khoá đó khỏi vòng sau lượt.
- Trùng khoá: `ChonShopTheoVong` không bao giờ bỏ qua khoá rỗng hoặc xuất hiện > 1 lần trong danh sách hiện tại.
- A2/A3: `BatDauVongMoi` ghi tệp ngay; lượt bị ngắt mà không còn shop nào chưa chạy ⇒ xoá vòng (khớp câu log); hậu tố "(vòng trước đã chạy mọi shop hiện có)" chỉ khi đúng (`KetQuaChon.DaTungHetShopHienCo`).
- A4: ghi tệp lỗi ⇒ nhớ (`CanLuuLai`), ghi lại ở thao tác kế.
- Câu tổng kết lượt chạy tiếp thêm "(chạy tiếp vòng dở: bỏ qua K shop đã chạy từ lượt trước)" (không đổi `CauTongKet`). Log đổi chữ "đã xong" thành "đã chạy". Tên `GhiXong` đổi `GhiToiLuot`, thêm `BoToiLuot`; tên JSON `DaXong` giữ (nghĩa "đã tới lượt").
- Chỗ nối: xmldoc `ThanQuanLySp` sửa; test quét nguồn khoá `ThanQuanLySpTheoVong` mặc định truyền `chonShop` xuống Core.

**Test mới / sửa:** Core (qua vòng shop thật + bộ chọn giả `VongGia`): (a) 12 shop 429 lẻ, huỷ ở s11 → s11,s12 → vòng 3 đủ 12; (b) ba shop đầu 429 (A hoãn, B chờ nguội thử lại hoãn, C dừng) → lượt sau bắt đầu đúng ở C và không dừng vì C đơn lẻ; (c) login/no-app/no-ext/captcha ×4; (d) không về được picker; (e) huỷ trong quãng chờ 3 phút; sửa test `ChonShop_Null_…` thành có nghĩa. Host: shop gây dừng, lỗi trước/sau chọn, vòng đã tới lượt hết ⇒ vòng mới + ghi tệp + dựng lại host, khoá của shop đã biến mất, JSON null/thiếu trường, huỷ chờ cuối lượt, kho ghi tệp lỗi (giữ tệp độc quyền), `BoToiLuot`, câu tổng kết, dây nối mặc định, ba việc truyền hàm chọn; bảng `ChonShopTheoVong` có ca trùng/rỗng.

**Số test:** XemLane.Tests 117 (gốc) → 136 → 148; XuLyDonShopee.Tests 3190 pass, 2 đỏ: `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError` (có sẵn) và `CauNoiRotGiuaChangTests.RutNganHan_KhongBaoGioNOI_ChangVonNganGiuHanGoc` (test thời gian, 7s; không đụng mã Quản lý SP; chạy riêng lớp đó 3 lần: 8/8 xanh cả ba — nhiễu tải khi chạy cả project); ProductMan.Tests 642/642; Suite.Tests 163 pass + 1 đỏ có sẵn. Build: 0 lỗi, 1 cảnh báo xUnit2013 có sẵn.

**Chưa kiểm chứng:** chưa chạy Brave/extension thật; dây nối mặc định chỉ khoá bằng quét nguồn. Cửa sổ nhỏ: kết quả của shop gây dừng được ghi vào tệp trước rồi mới bỏ sau lượt — app bị tắt giữa hai thời điểm đó thì shop ấy bị tính là đã tới lượt.

## Sửa phản biện vòng 2 (11/12/2026)

**Luật cuối đã cài:** shop đã tới lượt khi `Ok`, hoặc lỗi `rate-limit` / `forbidden`; lỗi thường KHÔNG đánh dấu (chạy lại ở lượt sau, theo thứ tự picker); shop có `ShopGayDung` bị bỏ dấu sau lượt; kết quả thử lại: Ok / 429 / 403 đánh dấu, lỗi thường không đổi gì (đã đánh dấu vì 429/403 thì giữ tới hết vòng). Chốt chống kẹt `SoLanDungKhongTien`, ngưỡng `NguongKetVong` — vòng 2 là 2 (chỉ lượt có shop gây dừng), BỊ THAY ở vòng 3 (xem dưới). Chi tiết ở mục 2.

**Mã:**
- `VongTuDong.cs`: `TinhLaDaToiLuot`, `CapNhatSoLanDungKhongTien`, `CauShopBiTuChoi`, `CauShopLoiThuong`, và ba hàm dùng CHUNG host ↔ test: `GhiKetQuaShop`, `ChonVaGhiVong`, `KetThucLuot` (trả dòng log) — phần "nối" của host chỉ còn gọi chúng. Kho: `GhiToiLuot(..., tenShop, ok)` trả true khi đánh dấu MỚI, `BoToiLuot` gỡ cả tên bị từ chối, `CapNhatSoLanDungKhongTien`; `VongDo` thêm `BiTuChoi` + `SoLanDungKhongTien`.
- Core: `OrdersBridgeSession.ShopGayDungLuotNay` (public get, internal set), đặt NGAY khi quyết định dừng ở cả bốn lối ra (vòng chính: dừng + captcha; vòng thử lại: dừng + captcha), xoá đầu mỗi `ChayQuanLySpMoiShopAsync`. Cách báo huỷ cho người dùng không đổi.
- Host: baoShop dùng `GhiKetQuaShop`; nhánh huỷ đọc `phien.ShopGayDungLuotNay`; "còn N" dùng `ChonShopTheoVong`; chữ "đã chạy mọi shop" bỏ hết (thành "không còn shop nào chưa tới lượt trong vòng" / "mọi shop hiện có đều đã tới lượt").

**Định dạng tệp `tu-dong-vong.json`:** `{"Vong":[{"AccountId":5,"Viec":"DongBo","BatDau":"<UTC>","DaXong":["<KhoaShop>",…],"BiTuChoi":{"<KhoaShop>":"<tên hiển thị>",…},"SoLanDungKhongTien":0}]}`. Tệp cũ thiếu hai trường mới vẫn đọc được (rỗng / 0).

**Test (đường thật Core ↔ luật host):** `VongTuDong.cs` được LINK vào `XuLyDonShopee.Tests.csproj` (khuôn link file có sẵn ở đó) nên `VongGia` của các test Core `Vong_*` chạy trên CHÍNH `ChonVaGhiVong` / `GhiKetQuaShop` / `KetThucLuot` / `KhoVongTuDong` của host (không còn bộ chọn viết lại); host đổi luật ⇒ test Core đỏ. Việc nối vào `XemLaneHost` được khoá bằng test host ở XemLane.Tests (thân giả). Mới: Core `Vong_f` (lỗi thường ở s2, huỷ ở s5 ⇒ lượt sau s2,s5,s6 ⇒ hết vòng), `Vong_g` (`ShopGayDung` từ vòng THỬ LẠI cuối lượt), `Vong_h` (dừng 429 hết lần chờ nguội, shop 429 trước đó vẫn tính + log nêu 3 shop bị từ chối), `Vong_i` (huỷ lúc đóng tab sau kết quả gây dừng ⇒ shop gây dừng không được tính), `ShopGayDungLuotNay_DatLaiOMoiLuot`, `Vong_c` thêm `hub`, `Vong_e` đổi kỳ vọng (cả 5 shop đã tới lượt ⇒ vòng hết, lượt sau mở cả 6). Host: bảng `TinhLaDaToiLuot`, `CapNhatSoLanDungKhongTien`, câu `CauShop*`; shop gây dừng cố định ×3 loại ⇒ lượt thứ ba kết thúc vòng, lượt tư mở từ shop đầu; lượt có tiến đặt lại bộ đếm + bộ đếm sống qua dựng lại host; huỷ khi đóng tab sau kết quả gây dừng; khoá trùng [A, S1(K), S2(K)] không xoá vòng nhầm và "còn N" khớp dòng đầu lượt sau; câu nêu shop bị từ chối (cắt 3 tên); lỗi thường + huỷ ở s5 ⇒ s2,s5,s6.

**Lệch / lưu ý:** (1) [ĐÃ THAY ở vòng 3: ngưỡng 3 và đếm mọi lượt dừng sớm không tiến — xem "Sửa phản biện vòng 3".] (2) Ngoài ba hàm dùng chung, đường nối host → Core thật vẫn chỉ khoá bằng quét nguồn + test thân giả; chưa chạy Brave/extension thật.

## Sửa phản biện vòng 3 (11/12/2026)

- **Chốt chống kẹt đếm MỌI lượt dừng sớm không tiến** (`LyDoDung` / `Loi` / captcha, kể cả `ShopGayDung` null như "không về được picker sau shop X" hay `Loi` sau `chonShop`); người dùng Dừng không tăng cũng không đặt lại; shop mới được đánh dấu ⇒ về 0; lượt không tới `chonShop` không đụng vòng. Ngưỡng `NguongKetVong` 2 → **3**. `CapNhatSoLanDungKhongTien(cu, daDanhDauThem, dungSom)`; `KetThucLuot` có thêm tham số `nguoiDungHuy` (host truyền `ct.IsCancellationRequested`; nhánh bắt huỷ truyền `kq` null).
- **Câu "vòng bị kẹt"** nay đúng từng chữ: "vòng bị kẹt — N lượt liền dừng sớm mà không chạy thêm được shop nào" (N = bộ đếm thật), thêm "(lần cuối dừng ở shop X)" CHỈ khi lượt này có shop gây dừng.
- **Câu khi vòng bị xoá chỉ vì khoá trùng:** dùng `DaTungHetShopHienCo`: đúng thì "không còn shop nào chưa tới lượt trong vòng", sai (vd [S1(K), S2(K), C, D]) thì "không có shop nào của vòng bỏ qua được ở lượt sau … lần chạy sau bắt đầu vòng mới từ shop đầu".
- **Chữ cũ:** sửa xmldoc/comment ở `XemLaneHost.TuDong.cs`, câu "Lý do chọn có kết quả" ở `app/Orders/CLAUDE.md`, mục 2 của plan (không còn nói lỗi thường "không thể ghim"). Lệch có chủ ý: vòng chưa có shop nào được đánh dấu mà lượt dừng sớm thì lượt sau vẫn đặt lại vòng (`BatDauVongMoi`) và bộ đếm về 0 — không có shop nào bị đóng băng nên không mất gì.
- **Test mới (XemLane.Tests):** bảng `CapNhatSoLanDungKhongTien` mới; lỗi thường + "không về picker" lặp ⇒ cắt sau lượt không tiến thứ 3, lượt kế mở từ shop 1; `Loi` sau `chonShop` lặp ⇒ y hệt (lỗi trước `chonShop` không đếm); huỷ xen giữa không tăng không đặt lại; hai lượt không tiến rồi một lượt có tiến ⇒ 0; chỉ còn khoá trùng ⇒ câu log đúng; test shop gây dừng cố định đổi thành 4 lượt.

