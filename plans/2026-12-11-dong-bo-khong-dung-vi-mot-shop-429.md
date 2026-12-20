# Đồng bộ không dừng cả lượt vì MỘT shop bị 429

Ngày: 2026-12-11 · Nhánh: `feat/harvest-app` · Trạng thái: XONG (chưa publish Suite — theo ghi chú "Suite chỉ publish cục bộ khi được yêu cầu")

## 1. Vấn đề (từ log thật)

Tự động "Đồng bộ SP" 16 shop, ba lượt trong ngày đều kết thúc "xong 3/16 shop … DỪNG SỚM": shop 1–3 ổn, shop 4 (Vtinho Store, 37 SP đang bán, **266 bản nháp**) bị HTTP 429,
app chờ 10 phút, thử lại, lại 429 ⇒ luật cũ dừng CẢ lượt, 12 shop còn lại không được đồng bộ. Hôm qua (403) và hôm nay (429) cùng shop ấy lỗi ⇒ Shopee từ chối RIÊNG shop này, không phải giới hạn tần suất chung.
Nguyên nhân gốc (người dùng xác nhận bằng DevTools): `GET …/get_draft_product_list?…&page_number=4&page_size=48&qc_status=all` bị 429; các trang bản nháp cách nhau chỉ 0,3–0,8 giây và đồng bộ không có
cơ chế thử lại 429 (ba shop đầu có 0 bản nháp nên chưa bao giờ lật trang bản nháp).

## 2. Thay đổi 1 — luật 429 mới (C#, `OrdersBridgeSession.QuanLySp.cs`)

Bộ đếm "số shop 429 liên tiếp": shop nào kết thúc KHÔNG 429 (xong hoặc lỗi khác, kể cả 403) ⇒ về 0.

| Tình huống | Hành động |
|---|---|
| 429, shop liền trước không 429 (hoặc shop đầu) | KHÔNG chờ 10'. Ghi shop lỗi, hoãn vào danh sách **cuối lượt** (cùng cơ chế 403), nghỉ 1–2' như thường, sang shop kế |
| 429, shop liền trước cũng 429 | Trông như giới hạn thật: về picker, chờ `ChoSauRateLimit` 10' (Dừng huỷ được; "Shopee giới hạn tần suất — chờ đến HH:mm rồi chạy tiếp"), thử lại CHÍNH shop này một lần |
| …thử lại thành công | Bộ đếm = 0, chạy tiếp |
| …thử lại vẫn 429 | Dừng cả lượt: "Shopee giới hạn tần suất (429) ở hai shop liên tiếp (A rồi B) …"; KHÔNG thử lại cuối lượt |
| 429 liên tiếp mà đã hết `SoLanChoRateLimitToiDa` (2) lần chờ | Dừng cả lượt (cùng câu, kèm "đã chờ 2 lần") |
| Cuối lượt (sau `ChoThuLai403` 3'): thử lại mỗi shop 403/429 đã hoãn một lần, nghỉ 1–2' giữa shop | Lỗi lại (kể cả 429) chỉ ghi "thử lại: …", KHÔNG chờ nguội thêm |
| …hai lần thử lại LIỀN NHAU đều 429 | Ngừng thử các shop còn lại (giữ lỗi cũ, ghi "không thử lại cuối lượt …") — lượt không bị coi là dừng sớm |
| Lượt đã dừng sớm (captcha, login, hub, no-app, no-ext, 429 liên tiếp, không về được picker) | Không thử lại cuối lượt |

Hàm thuần có bảng test: `QuyetDinhSauLoaiLoi(loai, soShop429LienTiepTruoc, soLanDaCho, daThuLaiSauCho)` và `QuyetDinhSauThuLaiCuoiLuot(loai, soLan429LienTiepCuoiLuot)`; câu dừng `LyDoDungRateLimitLienTiep`.
`KetQuaQuanLySpMotShop` có thêm `Loai` (mặc định null); `CauTongKet` thêm "Shopee từ chối riêng N shop (429, không phải giới hạn chung): tên…" khi lượt KHÔNG dừng vì 429 liên tiếp.

**Việc xoá (Xoá bản nháp / Xoá SP đang bán)**: dùng chung vòng này; lần thử lại cuối lượt gọi lại ĐÚNG `ChayMotShopQuanLySpAsync` (mở Chi tiết → `XacMinhShopTruocXoaAsync` → `KhopMucTieuXoaLive` → lệnh mang `shopId`
đã xác minh) — không có đường tắt, nên vẫn cho hoãn (đúng như 403 vốn đã làm). Có test: lần thử lại xác minh shop lại + lệnh mang shopId; shop mở ra sai ở lần thử lại ⇒ không gửi lệnh xoá.
Host `XemLaneHost.TuDong.cs` / `XoaLive.cs` không phụ thuộc chữ lý do dừng hay `loai` ⇒ không sửa.

## 3. Thay đổi 2 — tên lệnh bị từ chối trong câu lỗi (extension)

`content.js` `fetchJson` gắn `e.apiPath` (CHỈ path, bỏ query vì chứa SPC_CDS / id) lên Error 429 / `HTTP <status>`; `message` KHÔNG đổi (nhiều chỗ so sánh nguyên văn với `RATE_LIMIT_MSG` / `^HTTP 403`).
`sync-core.js`: `apiPathOf`, `tagApiPath`, `describeErr` (message + " [lệnh: /api/…]"); mọi chỗ ghép câu cho người dùng ("lỗi gọi Shopee: …", "lỗi: …", "lỗi mạng: …") dùng `describeErr`; lô POST xoá bị 429 / 403 nối " [lệnh: path]" vào lý do.
Phân loại (`classifyError`, `phanLoaiLoi`, C# `PhanLoaiTheoTomTat`) không đổi và có test chứng minh câu có " [lệnh: …]" vẫn là rate-limit / forbidden. `shopee-orders/shared/seller-sync-core.js` là bản chép byte.

## 4. Thay đổi 3 — đồng bộ sống sót qua 429 khi lật trang (extension)

- Nghỉ giữa hai trang **bản nháp**: 2–4 giây (`LIMITS.draftDelayMinMs/MaxMs`); live / vi phạm / chờ duyệt giữ 0,3–0,8 giây (`collectDrafts` có `pauseDraft` riêng; hàm nghỉ chung `pause` không đổi).
- Thử lại tại chỗ: `withSyncRateLimitRetry` bọc `fetchJson` CHỈ trong `runSync`: 429 ⇒ chờ 30 → 60 → 120 giây (`LIMITS.syncRateLimitWaitsMs`) rồi đọc lại CÙNG URL; trang đã đọc giữ nguyên; hết lượt mới ném lại lỗi 429 (mang apiPath) để luật C# áp.
  Xoá / hiển thị / gắn video KHÔNG dùng (gọi `collectDrafts` thẳng, không qua `runSync`) — có test. Danh sách đọc lỗi cuối cùng không được coi là đọc đủ (không vào `completeStatuses`), 429 vẫn ném cả lượt như trước.
- Chờ theo từng giây, huỷ được qua `deps.cancelled()` (đồng bộ hiện chưa có đường Dừng riêng — Dừng của app đóng cửa sổ; hook có sẵn cho sau này); mỗi lần chờ phát `deps.progress({text})` →
  `content.js` nối vào `render` ⇒ `ops.text()` ⇒ `syncStatus` ⇒ gói `sellerAppTienDo` (đổi chữ ⇒ gửi ngay, không đổi ⇒ nhịp sống 60 giây của `flow-seller-app.js`).
- Thời gian: shop 266 nháp = 6 trang ⇒ 5 lần nghỉ 2–4 giây (≈ +12 giây so với 0,3–0,8). Mỗi 429 tối đa +210 giây (30+60+120) mỗi trang.

## 5. Test

Xem phần "Báo cáo" cuối file.

## Báo cáo thực thi

Số test (11/12/2026): XuLyDonShopee 3162 đạt / 3163 (còn đúng 1 lỗi có sẵn `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`; chạy cả bộ cùng lúc với node --test từng làm `CauNoiRotGiuaChangTests` chập chờn, chạy riêng đạt) ·
ProductMan 622/622 · XemLane 112/112 · Suite 163/164 (lỗi có sẵn `KmVongBonTests.MoiHamSinhCau_DeuPhaiNamTrongVongRaChuoi`) · node shopee-seller-sync 560/560 · node shopee-orders 116/116 ·
`dotnet build ShopeeTools.sln`: 0 lỗi, 1 cảnh báo có sẵn (xUnit2013 ở Shopee.Hub.Web.Tests). Test mới: ma trận `QuyetDinhSauLoaiLoi` (14 ca) + `QuyetDinhSauThuLaiCuoiLuot` (8 ca) + chuỗi bộ đếm; vòng 16 shop (shop 4 luôn 429 ⇒ chạy đủ 16, thử lại đúng 1 lần cuối lượt, không chờ 10'); 429 hai shop liền; hết lần chờ; ngưng thử lại sau hai 429 liền; xoá nháp hoãn + thử lại đúng routine xác minh; 8 test node mới cho tên lệnh / thử lại 429 / nghỉ 2–4 giây.

## Sửa phản biện (vòng 1, 11/12/2026)

1. **Thử lại 429 tại chỗ chỉ cho "Đồng bộ SP" do người dùng / app bấm.** `syncOnce(lines, { rateLimitRetry })` → `runSync`: các lần đồng bộ lại SAU xoá nháp / hiển thị / xoá SP đang bán / xác nhận lại / gắn video truyền `rateLimitRetry:false` ⇒ 429 ném ngay như trước 584d08d
   (không còn kéo khoá publish lâu hơn, không để `deleteLiveStatus` kẹt "deleting"). Test `publish.test.mjs` "đồng bộ Hub cuối lượt gặp 429" nay chạy ~0,56 giây (trước ~10 giây, lệch hạn `until` 8 giây); seller-sync node suite chạy 5 lần liền: 565/565 cả 5 lần.
2. **Hai shop 429 KỀ NHAU không dừng lượt.** Sau lần chờ nguội 10' mà shop thứ hai vẫn 429 ⇒ hoãn shop đó cuối lượt như shop thứ nhất; chỉ dừng khi shop thứ BA liên tiếp cũng 429 (hoặc hai shop liên tiếp mà đã hết `SoLanChoRateLimitToiDa`).
3. **403 trung tính** (`CapNhatBoDem429`): không tăng, không đặt lại bộ đếm 429 (cả bộ đếm cuối lượt). 429,403,429 ⇒ shop 429 thứ hai vẫn chờ nguội; 403,403,403 ⇒ không chờ nguội, không dừng.
4. **Bổ sung test:** `[lệnh: path]` ở lô POST xoá bản nháp / xoá SP đang bán (`delete.test.mjs`, `delete-live.test.mjs`); `fetchJson` của content.js (path không query, tiến độ qua `render`, 403) qua harness `loadContent`; hoãn cuối lượt của `XoaSpDangBan` (xác minh lại + `shopId`; shop mở ra sai ⇒ không gửi lệnh); Dừng giữa quãng chờ cuối lượt ⇒ lượt kết thúc ngay, shop hoãn giữ lỗi đầu, không lệnh thử lại.
5. Hết chờ 429 phát "Đang đọc tiếp danh sách bản nháp trang N…" (không còn kẹt chữ "chờ N giây").
6. Sửa chữ CLAUDE.md + xmldoc (rate-limit không còn là dừng vô điều kiện).
7. Dừng trong quãng chờ cuối lượt của lượt xoá SP đang bán: shop hoãn chưa thử lại (`KetQuaQuanLySpMotShop.LaHoanChuaThuLai`) ghi dấu "người dùng Dừng" theo yêu cầu (không ghi lỗi); huỷ không do người dùng ⇒ không ghi gì (nhịp nền nạp lại). Thay đổi gọn (một nhánh trong `XemLaneHost.XoaLive.cs`) + test `XemLaneXoaLiveTests`.

### Bảng luật cuối cùng

Bộ đếm "shop 429 liền trước" (`n`): 429 ⇒ +1; 403 ⇒ giữ nguyên; kết cục khác ⇒ 0.

| Tình huống (lần chạy đầu của shop) | Hành động |
|---|---|
| 429, n = 0 | Hoãn cuối lượt, không chờ |
| 429, n = 1, còn lần chờ | Chờ 10', thử lại shop; ok ⇒ n = 0; vẫn 429 ⇒ hoãn cuối lượt (n = 2) |
| 429, n = 1, hết lần chờ | Dừng cả lượt |
| 429, n ≥ 2 (shop thứ ba liên tiếp) | Dừng cả lượt ("… ba shop liên tiếp (A, B, C)") |
| 403 | Hoãn cuối lượt; không đổi n |
| Cuối lượt (lượt không dừng sớm) | Chờ 3', thử lại từng shop hoãn một lần; 429 chỉ ghi lỗi; hai 429 LIỀN (403 trung tính) ⇒ ngừng thử các shop còn lại |

### Số test thật

XuLyDonShopee 3177 đạt / 3178 (lỗi có sẵn `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`) · ProductMan 622/622 · XemLane 113/113 · Suite 163/164 (lỗi có sẵn `KmVongBonTests.MoiHamSinhCau_DeuPhaiNamTrongVongRaChuoi`) ·
node shopee-seller-sync 565/565 ×5 lần · node shopee-orders 116/116 · `seller-sync-core.js` là bản chép byte · `dotnet build ShopeeTools.sln`: 0 lỗi, 1 cảnh báo có sẵn (xUnit2013, `Shopee.Hub.Web.Tests`).
