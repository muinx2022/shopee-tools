# Plan: Đọc dần danh sách SP theo lượt check đơn (chống 429), thay cho đọc trọn một hơi

- **Ngày:** 2026-12-01
- **Trạng thái:** đang làm
- **Người lập:** phiên chính · **Người thực thi:** `opus-dev` → `nghiem-thu` → `phan-bien`

## 1. Bối cảnh & mục tiêu

Plan `2026-11-30-dong-bo-sp-sau-check-don.md` (chưa commit, đã build vào `artifacts`, chưa chạy thật) đọc trọn danh sách SP trong một hơi: shop 5.000 SP ≈ 105 request liên tiếp cách 0,3–0,8 giây. User đã dính 429 (2026-11-30, ở Product Man). Gặp 429 là mất hết, lần sau đọc lại từ trang 1: shop lớn có thể không bao giờ xong.

User chốt (2026-12-01): mỗi lượt check đơn xong một shop, gửi **3 request trang** của CHÍNH shop đó trong quãng nghỉ giữa hai shop (cách nhau ~20 giây, lệch ngẫu nhiên), lưu vị trí, vòng sau đọc tiếp, đến hết. Một ngày 6–7 vòng ⇒ 5.000 SP xong trong 5–6 ngày. Thử trước với MỘT shop (`six6shop.store`) rồi mới bật cho các shop còn lại. User sẽ tự nới quãng nghỉ bên máy kia.

Không làm: đọc SP của shop 1 khi đang đứng ở shop 2 (Shopee nhớ shop đang mở ở phía họ; mở lại một shop liên tục từng làm bật verify).

## 2. Phạm vi

- Chỉ `suite/orders/**`, `suite/extensions/shopee-orders/**`, `suite/suite/Shopee.Core/Coordination/HubClient.cs` (+ DTO nếu thiếu), `suite/suite/Shopee.Suite/**` (hook, Cài đặt) và test. KHÔNG sửa Hub server, `workspace/**`, `shared/seller-sync-core.js` (bản chép nguyên byte từ workspace; chỉ dùng hàm nó đã export: `normalizeProduct`, `readShopInfo`, `ORIGIN`, `API`, `STATUS`, `LIMITS`, `SyncError`, `keysOf`).
- Giữ nguyên mọi chốt của plan 2026-11-30 trừ chỗ plan này nói khác: xác minh shop (`XacMinhShop`), luật tự ghép, hook Hub, huỷ/hoàn, S7 phân loại lỗi, không gửi gói `error`, chỉ GET, lỗi không làm hỏng check đơn, không nạp extension Product Man trong vòng check đơn.
- Không đụng các thay đổi của plan `2026-12-01-product-man-gop-shop-va-nut-mo-shop.md` (Mở shop, Y1/Y2/N1–N4). Lệnh `readSyncShop` được "Mở shop" dùng: giữ nguyên hành vi.

## 3. Các bước

### B1. Extension

- Lệnh mới `readProductPage {token, expectShopId, list:"live"|"draft", cursor|null, page|null, size|null}`: đọc ĐÚNG MỘT trang (một GET; trang đầu được thử lại cỡ nhỏ hơn MỘT lần nếu Shopee từ chối cỡ, tính là 2 request), cùng URL/tham số như `collectLive` / `collectDrafts` của core, `redirect:"manual"`, hạn 30 giây, cùng cách phân loại lỗi `phanLoaiLoiDongBo`. Trả `pageData kind:"productPage"` kèm token: `{ok:true, items (đã normalizeProduct, bỏ dòng không đọc được, có `stats`), next: cursor kế|null, pageInfo (≤ 300 ký tự để ghi log), total, size, soDong, soKhongDocDuoc, soThieuKhoaSku}` hoặc `{ok:false, loai, error}`. Loại lỗi mới `con-tro` khi có `cursor` mà Shopee trả code ≠ 0 (không phải loại chặn/đăng nhập), cursor lặp lại chính nó, hoặc trang rỗng mà còn cursor.
- Lệnh mới `checkProduct {token, expectShopId, itemId, isDraft}`: một GET `get_product_info` (URL như core `readProductInfo`), trả `productCheck {ok:true, ton:true|false|null, code}`: `true` khi code 0 và có `product_info`; `false` khi HTTP 200 và `code` là số ≠ 0 không thuộc loại chặn/đăng nhập; còn lại `null`. Không bao giờ ném/`error`.
- `syncProducts` (đọc trọn) BỎ khỏi đường check đơn và khỏi extension (kèm test của nó); `readSyncShop`, `cancelSyncProducts` giữ. Huỷ phải huỷ được cả hai lệnh mới. Không lệnh nào tự nghỉ giữa request: nhịp do C# giữ.

### B2. Lưu tiến độ (SQLite `app.db`, thêm dần bằng `EnsureColumn` / `CREATE TABLE IF NOT EXISTS`)

- `sp_doc_dan (account_id, shop_login, shop_id, hub_url, bat_dau_utc, pha 'live'|'draft'|'doi-chieu'|'chot', cursor, page, size, so_trang, total_live, total_draft, con_tro_hong, cap_nhat_utc)` PK (account_id, shop_login).
- `sp_doc_dan_da_thay (account_id, shop_login, item_id, status, lan_thay_utc)` và `sp_doc_dan_nghi_van (account_id, shop_login, item_id, is_draft, so_lan_khong_con, ket_luan)`.
- `account_shops.sp_bat INTEGER NOT NULL DEFAULT 0` (bật đồng bộ SP cho shop).
- `sp_phanh (account_id, trang_moi_luot, vong_sach, vong_429_lien_tiep, chan_toi_utc, ly_do)`.
- Một lượt ghi (trang + con trỏ + đã thấy) nằm trong MỘT transaction, chỉ commit SAU khi Hub nhận phần tạm. `UpsertShops` không làm mất `sp_bat`. Quên shop (`XoaShopIdCuaTaiKhoan`), xoá shop, xoá tài khoản dọn các bảng này; shop đổi `shop_id`, Hub đổi URL, hoặc lượt quá 21 ngày → bỏ lượt, bắt đầu lại.

### B3. Một lượt ghé (runner + App)

Cuối flow shop, trước khi đóng tab, khi App cho phép (shop `sp_bat`=1; tự động tới hạn N ngày, hoặc có yêu cầu nút, hoặc có lượt dở; phanh không chặn; vòng chưa tắt; Hub trả lời):
1. `readSyncShop` → `XacMinhShop` như cũ. Có lượt dở mà `shop_id` khác → bỏ lượt dở.
2. Tối đa K việc (K = `trang_moi_luot` hiện tại của phanh, trần là cấu hình 1–5, mặc định 3), mỗi việc là một `readProductPage` hoặc một `checkProduct`, cách nhau ngẫu nhiên 15–25 giây (nghỉ TRƯỚC mỗi request kể cả request đầu sau check đơn).
3. Hết việc: `readSyncShop` LẦN NỮA, `shop_id` phải đúng; sai hoặc không đọc được → bỏ toàn bộ dữ liệu của lượt ghé, không đẩy, không lưu vị trí.
4. Đẩy các SP vừa đọc lên Hub bằng MỘT phần tạm: `syncId` mới cho mỗi lượt ghé, `part` 0, `final:false` (chỉ upsert, không chốt). Hub nhận → commit tiến độ. Hub lỗi → không commit, lần sau đọc lại đúng các trang đó.
5. Tự ghép (luật cũ) thử ngay sau lượt ghé đầu tiên đẩy được, không đợi đọc hết.
- Trang đầu `live` ghi `total_live`; hết `live` (`next` null) sang `draft` (page_number, luật trang ngắn như core); hết `draft` sang `doi-chieu`. Log đúng một dòng mỗi trang gồm `pageInfo` ở trang đầu và trang đầu tiên của mỗi lượt ghé (để biết con trỏ sống bao lâu).
- `con-tro` ở request ĐẦU TIÊN của một lượt ghé: thử lại đúng con trỏ đó ở lượt ghé sau; hai lượt ghé liên tiếp đều vậy → dừng lượt, lỗi rõ "Shopee không cho đọc tiếp sau vài giờ, cần đổi cách đọc", KHÔNG tự đọc lại từ trang 1 vô hạn (tự động chờ hết N ngày; nút thì cho bắt đầu lại). `con-tro` ở request sau đó trong cùng lượt ghé: giữ con trỏ tốt gần nhất.
- Chốt chất lượng của core (tỷ lệ dòng không đọc được / thiếu khoá SKU, 0 SP mà total > 0, cursor lặp) áp cộng dồn trên cả lượt: vượt → dừng lượt, không chốt.

### B4. Đối chiếu và chốt

Pha `doi-chieu` (không cần request Shopee để bắt đầu): lấy MỌI SP của shop trên Hub (GET products, kể cả `gone`) → `nghi_van` = SP còn (không gone) thuộc live/draft mà KHÔNG nằm trong `da_thay`.
- `nghi_van` rỗng → chốt. Nhiều hơn max(50, 5% số SP Hub đang giữ) → KHÔNG chốt, lỗi rõ hai con số, lượt kết thúc ở trạng thái lỗi.
- Còn lại: kiểm từng SP bằng `checkProduct`, tính vào K việc mỗi lượt ghé. Mỗi lượt ghé có kiểm thì việc ĐẦU là kiểm chứng một SP vừa thấy ở lượt đọc (SP đối chứng) phải ra `true`; không ra thì bỏ kết quả kiểm của lượt ghé đó. Kết luận "không còn" chỉ khi ra `false` ở HAI lượt ghé khác nhau có đối chứng đạt; `true` → còn; `null` → kiểm lại, quá 4 lần → coi là CÒN (thà giữ).
- Chốt live: số live đã thấy + kết luận còn < 50% số live Hub đang giữ (khi Hub giữ ≥ 10), hoặc = 0 khi Hub giữ ≥ 1 → không chốt (luật S3 cũ).
- **Chốt = "chạm" bằng dữ liệu HIỆN TẠI của Hub, không dùng dữ liệu đã đọc từ mấy ngày trước:** GET lại products của Hub; với mỗi SP KHÔNG gone thuộc (`da_thay` ∪ kết luận còn), gửi lại ĐÚNG bản ghi Hub đang giữ (mọi trường, gồm variations/createdAt/modifiedAt/status) theo phần ≤ 2.000 dưới một `syncId` mới, phần cuối `final:true`, `completeStatuses:["live","draft"]`. SP Hub đang `gone` (vd user vừa xoá qua Product Man) KHÔNG được gửi lại (không làm sống lại). SP Hub có mà mới xuất hiện sau `bat_dau_utc` (first_seen / synced_at mới hơn) và không trong `da_thay` → coi là còn (gửi lại).
- Ngay trước khi gửi phần đầu và ngay trước phần cuối: hỏi lại danh sách seller shop; `lastSyncAt` mới hơn `bat_dau_utc` (Product Man hoặc máy khác đã chốt) → BỎ lượt, ghi nhận mốc đó như "Hub đã đồng bộ", không gửi phần cuối. Phần nào lỗi → không gửi phần cuối, lần sau làm lại pha chốt. `finalized` phải true mới ghi `sp_sync_at`, xoá tiến độ, xoá yêu cầu.
- Lượt đọc dở mà Hub có `lastSyncAt` mới hơn `bat_dau_utc` (kiểm ở đầu mỗi lượt ghé) → bỏ lượt dở, ghi nhận mốc.

### B5. Phanh

- 429 → giữ tiến độ đã commit, tắt bước đọc SP cho hết vòng của tài khoản, `trang_moi_luot` = 1 từ vòng sau; 3 vòng liền không lỗi chặn thì +1, tới trần cấu hình.
- 429 ở hai vòng liên tiếp, hoặc `403` / `captcha` / `chan-bot` một lần → chặn 24 giờ cả tài khoản (`chan_toi_utc`, bền qua khởi động lại), cột hiện "tạm dừng tới HH:mm dd/MM (lý do)". Nút "Đồng bộ SP ngay" KHÔNG vượt được chặn này. `dang-nhap` tắt vòng.
- Không bao giờ tự thử lại ngay sau 429.

### B6. Không kéo dài vòng check đơn

- Thời gian của lượt ghé được TRỪ vào quãng nghỉ giữa shop (`NghiGiuaShopAsync`), sàn còn lại 30 giây. Trước khi gửi request thứ n: thời gian đã dùng + dự kiến phải ≤ (quãng nghỉ tối thiểu − 30 giây), không đủ thì dừng ở đó (lượt ghé ngắn hơn). Shop cuối vòng / tài khoản một shop: trần **150 giây** (chốt đầu là 120; vòng sửa 2, C5 nâng lên 150 vì pha kiểm cần ≥ 130 giây tính theo nghỉ tối đa; vòng sửa 3, D9 sửa chữ). Quãng nghỉ KM/Combo/Flash không đổi. (Vòng sửa 3, D10 đổi tiếp: ngân sách có shop kế = lớn nhất của (nghỉ tối thiểu − 30) và 150 giây, xem mục 9.)
- Ngân sách 30 phút, trần 2 shop/vòng, hạn 6 phút của plan cũ bỏ (không còn cần); thêm hạn cứng một lượt ghé 4 phút.
- Dừng / Mở shop / KM cắt ngang: không commit phần chưa đẩy, cờ UI hạ, không tính lỗi, đóng tab như cũ.

### B7. Giao diện

- Lưới Shops: cột tick "Đồng bộ SP" cho từng shop (ô tick ở tiêu đề = bật/tắt tất cả), mặc định TẮT mọi shop. Cột trạng thái: `đang đọc 1.200/5.000` · `chờ lượt` · `kiểm lại 12 SP` · `tạm dừng tới …` · `lỗi` · `dd/MM HH:mm` (kèm "chưa ghép"). Tooltip: trang đã đọc, vòng gần nhất, lỗi gần nhất, dự kiến còn bao nhiêu lượt.
- Nút "Đồng bộ SP ngay" chỉ đặt cho shop đang tick; chưa tick shop nào thì báo hướng dẫn tick trước. Bấm khi đang dở: đọc tiếp, không bắt đầu lại.
- Cài đặt: thêm "Số trang mỗi lượt check" (1–5, mặc định 3). Câu mô tả nói rõ chạy dần nhiều ngày.

## 4. Tiêu chí nghiệm thu

- [ ] Build `suite/ShopeeSuite.sln` Debug: 0 error, 0 warning. Test orders/Suite/Core/node không đỏ thêm; loại các bài mở Brave thật (Suite: `GuongLatCatQuaHookTests`; 9 bài Flash của sổ P-20261201-11) nhưng PHẢI chạy 29 bài Flash an toàn và so với HEAD.
- [ ] Vòng thật trên rig: shop 5.000 SP giả đọc hết qua nhiều vòng, tắt/mở app (dựng lại AppServices) giữa chừng, mỗi lượt ghé ≤ K request trang, khoảng cách ≥ 15 giây (đồng hồ giả), tổng request đúng; không request trang nào khi shop chưa tick.
- [ ] 429 ở trang bất kỳ: không mất tiến độ đã commit, không gửi thêm request nào trong vòng, vòng sau 1 trang, hai vòng liền → chặn 24 giờ; nút không vượt.
- [ ] shop_info cuối khác / lỗi → không đẩy, không lưu. Hub lỗi → không lưu vị trí, đọc lại đúng trang.
- [ ] Đối chiếu: SP xoá giữa chừng qua Product Man (Hub gone) không sống lại; SP bị sót do xáo trang không bị đánh gone; SP bị xoá thật được đánh gone sau hai lần kiểm; đối chứng hỏng thì không kết luận; quá ngưỡng thì không chốt; Product Man chốt xen giữa → bỏ lượt, không gửi phần cuối.
- [ ] Chạm bằng bản ghi Hub: so từng trường trước/sau chốt không đổi (name, sku, giá, tồn, ảnh, variations, createdAt, modifiedAt, first_seen). Chạy được với Hub giả dựng theo đúng SQL của `ProductDb.SellerShops.cs` (mô phỏng upsert/gone/first_seen).
- [ ] Quãng nghỉ giữa shop không dài hơn trước (đồng hồ giả) với nghỉ 60–120 giây và 3–5 phút; chuỗi lệnh check đơn khi không shop nào tick y hệt trước plan 2026-11-30.
- [ ] DB bản đang dùng (chưa có cột/bảng mới) mở được, bản cũ mở DB mới được.
- [ ] Thử phá mỗi luật ở B3–B6 đều đỏ. `git status` không file ngoài phạm vi; không đụng `bin/Release`, `suite/artifacts`.

## 5. Rủi ro & lưu ý

- Chưa biết: con trỏ `search_product_list` sống bao lâu; `get_product_info` trả gì với SP đã xoá; ngưỡng 429. Thiết kế phải an toàn khi cả ba đều xấu (dừng + nói rõ, không đánh gone nhầm, không gọi dồn).
- Hỏng nặng nhất: đánh dấu SP còn bán là "không còn" (Xuất Excel đẩy trùng), hoặc làm SP đã xoá sống lại. Không chắc thì không chốt.
- User có thể đang chạy `artifacts\ShopeeCheckDon`, Product Man (`bin\Release`), Harvest: không kill, không ghi, chỉ build Debug.

## 6. Vòng sửa 1 — phần A (không phụ thuộc quyết định về Hub)

Nguồn: nghiệm thu 5/9, phản biện 4 NẶNG + 5 TRUNG BÌNH, điều tra rig hết giờ. Mỗi mục phải có test đỏ khi gỡ phần sửa. Phần B (N1, N2, N3, N4, T1, T3, T4: chốt, đối chiếu, kiểm đủ) CHỜ user quyết có sửa Hub; KHÔNG làm ở phần A, không đụng `DongBoSanPhamVong.HoanTat.cs`, `DocDanSp.LapKeHoachChot`, `ChotAsync`, pha đối chiếu.

- **A1 Rig hết giờ (hạ tầng test).** `BridgeTestRig.StartAsync`: nhịp giữ sống mặc định của bài thường là hằng có tên 10 phút (bài nào truyền nhịp riêng giữ nguyên), sửa xmldoc. `TempDatabase.Open()` chép từ một DB mẫu dựng một lần (`Lazy`, an toàn khi chạy song song, dọn file mẫu khi tiến trình thoát); các bài kiểm chính việc dựng / nâng cấp DB vẫn dựng thật, không dùng mẫu. Trọn bộ chạy 8 lượt xen kẽ với mốc: chỉ còn bài đỏ nền.
- **A2** Khối DDL của đọc dần trong `Database.cs` (sp_bat, sp_doc_dan*, sp_phanh) chạy trong MỘT transaction và chỉ khi thật sự thiếu (nâng cấp chết giữa chừng thì lần mở sau làm lại đủ). Không đổi các câu DDL cũ.
- **A3** Dựng lại test cho các luật đã mất: L1 (Hub không trả lời danh sách seller shop → tắt vòng), L2/L2b (hỏi Hub quá 15 giây bị cắt, không treo vòng), L4 (shop có lỗi mà Hub có lượt mới hơn → ghi nhận, xoá lỗi), L5 (Hub vừa đồng bộ → ghi mốc, không đụng Shopee), L6 (`HuyLuotMoMuonAsync`, đủ các ca của 7 bài `U1_*` cũ), L8 (callback App treo / ném / không theo `ct`), và T5: bỏ `CancelAfter(HanCungLuotGhe)` phải đỏ. Bài cũ lấy từ `scratchpad\dd-old` và `moc-moshop`. (L3, B4l, kiểm `HubMoiHon`, `hanLuu` để phần B.)
- **A4 (T2)** Đọc nháp: id đã thấy `live` trong lượt (kể cả ở lượt ghé trước) thì KHÔNG đẩy thành draft, giữ live. Test hai lượt đọc liên tiếp: status không lật, `first_seen_at` không đổi.
- **A5** Đổi kiểu đăng nhập KHÔNG xoá phanh 24 giờ (`ResultsRepository.cs:244`); chỉ xoá tài khoản mới xoá phanh. Sửa bài `B2_XoaShopCuaTaiKhoan_DoiKieuDangNhap_XoaCaPhanh` thành luật đúng.
- **A6** Không đọc được phanh → coi như ĐANG chặn cho vòng đó (không gửi request Shopee nào cho bước đọc SP), ghi lỗi.
- **A7** Ô tick tiêu đề: dùng `SetCurrentValue` (hoặc cách không phá binding); test WPF: bấm, đổi tài khoản, tick lẻ → ô vẫn phản ánh đúng.
- **A8** `ThrowIfCancellationRequested` ở `ShopFlowRunner.cs:687`: hoặc có test khoá, hoặc bỏ nếu thừa.

Kết quả 02/12: nghiệm thu ĐẠT 8/8 (build 0/0, trọn bộ 4 lượt chỉ đỏ nền, DocDan* 230/230 ×3); phản biện không có NẶNG. Bổ sung sau phản biện:

- **A9** Dựng lại bài tầng Vòng cho khe "Dừng ngay sau khi hỏi Hub": `ct` huỷ đúng lúc Hub vừa trả danh sách seller shop ⇒ không mở lượt, không tính lần thử, extension không nhận `readSyncShop`. Gỡ `ct.ThrowIfCancellationRequested()` ở `DongBoSanPhamVong.cs:403` phải đỏ. Nguồn: bài cũ `scratchpad\dd-old\DongBoSanPhamVongTests.cs:1597` và bài thăm dò `PB_Probe_DungDungKheSauKhiHoiHub_…` trong `scratchpad\pb-docdan-A`.
- **A10** `DaThayOLive`: bỏ nhánh kiểm `ghe.DaThayMoi` (mã dư, `TryAdd` đã chặn trùng trong cùng lượt ghé); bài `A4_CungMotLuotGhe…` ghi rõ là bài canh hành vi, không phải bài khoá A4.
- **A11** Bẫy của cổng DDL: thêm bài canh — dựng DB mới, liệt kê mọi bảng / index / cột của nhóm đọc dần (`sp_bat` + bảng `sp_doc_dan*`, `sp_phanh`) và so với danh sách khai báo; lệch thì đỏ kèm thông điệp "DDL đọc dần mới đặt NGOÀI khối có cổng (EnsureColumn tự kiểm) hoặc mở rộng `DaCoDuDocDan`". Ghi cùng luật đó vào comment ngay trên khối.
- **A12** Comment lỗi thời: `MoListShopTests.cs:125` (rig nay mặc định 10 phút), `ResultsRepository.cs:177-178` (comment nói phanh bị xoá trong khi code giữ phanh).

Kết quả A9–A12 (02/12): xong, build 0/0, DocDan* 233/233 ×2, trọn bộ 3442/3443 (chỉ đỏ nền). Thử phá: gỡ dòng `:403` → 2 bài A9 đỏ; bỏ đọc `da_thay` → 2 bài A4 đỏ; thêm cột / index / bảng vào khối có cổng → bài A11 đỏ. Phiên chính đã đọc diff. Nghiệm thu + phản biện lại toàn bộ vòng 1 sau khi xong phần B.

## 7. Vòng sửa 1 — phần B (user chọn SỬA HUB, 02/12)

Nguồn: phản biện đợt đầu N1–N4, T1, T3, T4 (bản đầy đủ: test tái hiện ở `scratchpad\pb-docdan\cur\suite\orders\XuLyDonShopee.Tests\PbTests.cs`, `PbTests2.cs`). Mốc trước phần B: `scratchpad\moc-docdan-v2`.

**Nguyên tắc:** chốt của đọc dần KHÔNG dùng `final:true` của lệnh `sync` cũ nữa và KHÔNG "chạm" lại toàn bộ bản ghi Hub. Hub có lệnh chốt riêng: đánh mất theo DANH SÁCH id đích danh và ghi `last_sync_at` = lúc lượt đọc BẮT ĐẦU. Lệnh `sync` cũ giữ nguyên hành vi cho Product Man / extension.

### Hub (`server/Shopee.Hub.Web`) + DTO dùng chung (`suite/suite/Shopee.Core/Coordination`)
- **H1 Lệnh chốt mới** `POST /api/seller-shops/{shopId}/doc-dan-chot`, body `{ syncId, asOf, goneIds[], completeStatuses }`. Một transaction:
  - `SELECT … FROM seller_shops WHERE shop_id = $1 FOR UPDATE`; shop chưa có dòng → lỗi riêng (`shop-unknown`), không ghi gì.
  - `last_sync_id = syncId` (gửi lại vì mất phản hồi) → trả thành công như lần đầu, không ghi gì thêm.
  - `last_sync_at > asOf` → trả `hub-newer` + mốc, không ghi gì.
  - Đánh mất: `UPDATE seller_shop_products SET gone_at = now() WHERE shop_id = $1 AND item_id = ANY($goneIds) AND gone_at IS NULL AND status = ANY($completeStatuses) AND synced_at < $asOf` (SP ai đó vừa đồng bộ sau `asOf` thì không đánh).
  - `seller_shops`: `last_sync_at = asOf`, `last_sync_id`, `last_complete_statuses`, `updated_at = now()`.
  - Kiểm body: `asOf` không ở tương lai quá 5 phút, không cũ hơn 90 ngày (sau đó C2 đổi sang kiểm tuổi ≤ 150 ngày); `goneIds` ≤ 5.000, id > 0; `completeStatuses` hợp lệ. Trả `{ finalized, gone, counts }`.
- **H2 `observedAt` cho phần tạm** (T3): `SellerShopSyncRequest.ObservedAt` tuỳ chọn. Có thì upsert BỎ QUA SP có `gone_at >= observedAt`, và SP không còn dòng mà nằm trong yêu cầu xoá `outcome = 'deleted'` của request kết thúc (`finished_at`) sau `observedAt`. Trả số SP bị bỏ. Không có `ObservedAt` → hành vi cũ y nguyên.
- **H3** Không đổi migration đã deploy; cần cột / index mới thì migration số mới, idempotent.
- **H4 Test Hub** (Postgres cục bộ, fixture `PgAdmin` có sẵn): `hub-newer`; chỉ id trong danh sách bị mất; id được đồng bộ sau `asOf` không bị mất; `last_sync_at = asOf`; gửi lại cùng `syncId` không đổi gì; hai lệnh chốt đua nhau; `observedAt` với SP mất sau / trước / gỡ cứng; test cũ của `sync` vẫn xanh.
- **H5 Client**: DTO + `HubRoutes` + `HubClient` ở `suite/suite/Shopee.Core`, hook mới trong `AppServices` + `OrdersModuleHost.HubPush.cs`. KHÔNG sửa bản sao ở `workspace/**`. Hub chưa deploy (404 / route lạ) → app coi là "Hub chưa hỗ trợ chốt đọc dần": KHÔNG chốt, KHÔNG tính lỗi lượt, giữ tiến độ, ghi một dòng log rõ.

### App check đơn (`suite/orders`) + extension (`suite/extensions/shopee-orders/flow-product-sync.js`)
- **B1 Chốt mới** (N2, N4): `ChotAsync` gọi lệnh H1 với `asOf = BatDauUtc` của lượt và `goneIds` = SP nghi vấn đủ điều kiện ở B4. Bỏ GET toàn bộ + chạm. Giữ các luật không chốt (quá nhiều nghi vấn, số live giữ quá thấp…), lấy số đếm từ danh sách seller shop hoặc GET có sẵn — chọn cách rẻ, nói rõ trong báo cáo. `hub-newer` → `HubDaDongBo` như cũ.
- **B2** Phần tạm gửi `ObservedAt` = lúc đọc trang SỚM NHẤT trong lượt ghé (T3).
- **B3 Kiểm đủ** (N1): hết một danh sách (live hoặc nháp) thì so số id khác nhau đã thấy của danh sách đó với total (lớn nhất của total trang đầu và trang cuối). Thiếu quá `max(5, 0,5% total)` → đọc lại danh sách đó từ đầu, giữ id đã thấy (tối đa 2 lần đọc mỗi danh sách). Lần 2 vẫn thiếu → KHÔNG chốt, bỏ lượt, ghi lỗi rõ "đọc được X/Y SP". Extension: `cursor` không phải chuỗi, hoặc `products` không phải mảng ở trang có con trỏ → lỗi `conTro`, không coi là hết danh sách.
- **B4 Kiểm "không còn"** (N3): SP chỉ vào `goneIds` khi đủ CẢ HAI: (a) không thấy trong lượt đọc đã đạt B3; (b) kiểm "không còn" hai lần ở hai lượt ghé khác nhau. Mỗi lần kiểm hỏi cả `is_draft=false` và `true`; chỉ tính "không còn" khi cả hai trả cùng một mã ≠ 0; mã thuộc nhóm chặn / giới hạn đã biết → `null`. Đối chứng: SP đã thấy chắc còn, hỏi đúng `is_draft` của nó, TRƯỚC và SAU loạt kiểm; một trong hai hỏng → cả loạt thành `null`. Ghi log mọi mã gặp (chưa có mã "không tồn tại" quan sát thật trên Shopee). Mô phỏng `ShopeeGia.Kiem` phải xét `IsDraft`.
- **B5 Hạn theo tiến triển** (T1): bỏ hạn cứng 21 ngày. Bỏ lượt khi 7 ngày liền có lượt ghé mà không đọc thêm được trang nào, hoặc tổng quá 60 ngày (hằng có tên). Bỏ vì hạn → ghi `SpSyncLoi` rõ, KHÔNG xoá mốc thử (không chạy lại ngay, chờ chu kỳ thường).
- **B6** (T4) Lỗi đường truyền / Hub chưa hỗ trợ ở pha chốt KHÔNG cộng `LoiLienTiep`.
- **B7 Test**: L3 (`L3_ghepHubHo`, xem `scratchpad\nt-docdan` và `dd-old`), B4l, `hanLuu`, `hub-newer` ở lệnh chốt; mỗi mục B1–B6 có test đỏ khi gỡ phần sửa. Dựng lại các ca A/B/C/D/E/E2/G/I/J/K/L của phản biện thành test xanh.
- **B8 Mô phỏng** `DocDanMoPhongTests`: bật lại sự kiện chen giữa các thao tác Hub (bỏ `heCua = 8`), Shopee giả xét `IsDraft`, thêm xáo thứ tự `recommend_v2`, SP mới đăng giữa lượt, SP xoá qua Product Man giữa lượt. 0 vi phạm trên ≥ 250 seed: không SP còn bán nào bị mất, không chốt khi thiếu quá ngưỡng, không SP vừa xoá nào sống lại.

### Rủi ro / lưu ý
- `last_sync_at = asOf` làm mốc trên Hub cũ đi đúng bằng thời gian một lượt đọc (vài ngày với shop lớn). Product Man chặn xuất khi mốc quá 24 giờ (`MassUploadExporter.cs:826`) ⇒ shop đọc dần sẽ bị chặn xuất. Đây là quyết định riêng của user (đổi ngưỡng 24 giờ), KHÔNG làm trong plan này.
- Deploy Hub cần sudo: chỉ làm khi user cho. App mới chạy với Hub cũ phải an toàn (H5).

Kết quả phần B (02/12): nghiệm thu ĐẠT 13/13 (mô phỏng 300 seed 0 vi phạm, 44/49 đột biến đỏ); phản biện 1 NẶNG + 4 TRUNG BÌNH ⇒ vòng sửa 2 (vòng cuối).

## 8. Vòng sửa 2 (vòng cuối) — sau phản biện phần B

Mốc trước vòng này: `scratchpad\moc-docdan-v3`. Bằng chứng của phản biện: `scratchpad\pb-docdan-B\` (`cur\suite\server\Shopee.Hub.Web.Tests\PbDocDanBProbe.cs`, `sim243.txt`).

- **C1 (NẶNG) Trang 1 cụt mà total khớp.** Danh sách hết ngay ở trang 1 (hoặc bất kỳ danh sách nào ở lần đọc đầu) thì B3 không có gì đối chiếu: mô phỏng seed 243 chốt với 168/193 SP chưa từng lên Hub. Sửa: hết một danh sách thì CHƯA coi là đủ; phải đọc lại trang 1 của danh sách đó ở một lượt ghé SAU (thời điểm khác), lấy lớn nhất của total và hợp id. Trang 1 lần sau có id chưa thấy hoặc total lớn hơn số đã thấy quá ngưỡng ⇒ coi như thiếu ⇒ đọc lại theo B3. Mô phỏng: cắt trang đầu là sự kiện MẶC ĐỊNH (bỏ cờ `XULY_MOPHONG_CAT_TRANG_DAU`), seed 243 và ≥ 300 seed phải 0 "chốt khi thiếu". Ghi rõ giới hạn: Shopee cắt trang 1 y hệt ở mọi lần đọc thì không phát hiện được.
- **C2 Lệch đồng hồ app ↔ Hub.** Bỏ `ObservedAt` tuyệt đối (chưa deploy). Phần tạm gửi `ObservedAgeMs` = số mili giây từ lúc đọc tới lúc gửi (đo bằng đồng hồ app); Hub tự tính `observedAt = now() − tuổi`. Lệnh chốt tương tự: gửi `AsOfAgeMs` (tuổi của mốc bắt đầu lượt), Hub tính `asOf = now() − tuổi`; idempotent vẫn theo `syncId`. Kiểm: tuổi ≥ 0 và ≤ **150 ngày** (chốt đầu là 90; vòng sửa 2 nâng lên 150 để vừa hạn tổng của lượt đọc dần; vòng sửa 3, D9 sửa chữ). Test: đồng hồ app lệch ±10 phút so với Hub vẫn đúng (cả ca của `PB2_DongHoAppNhanh2Phut…`).
- **C3 Mốc gỡ cứng theo từng SP.** Migration MỚI (số kế tiếp, idempotent): `seller_shop_delete_request_items.removed_at timestamptz`, ghi `now()` lúc Hub nhận kết quả xoá thành công của SP đó. H2 so `COALESCE(removed_at, finished_at) >= observedAt`. Test ca `PB1_YeuCauHuyRoiVanBaoVerified…` (huỷ yêu cầu rồi extension vẫn báo đã xoá).
- **C4 Thông lượng pha kiểm.** Một lượt ghé pha kiểm được kiểm NHIỀU SP trong cùng một cặp đối chứng (đối chứng trước → SP → … → đối chứng sau), trần riêng của pha kiểm (hằng có tên, ≤ 8 request/lượt ghé), luôn chừa đủ thời gian cho đối chứng sau. Hạn tổng 60 ngày chỉ áp cho pha ĐỌC; pha đối chiếu chỉ bỏ khi 7 ngày liền không tiến triển hoặc tổng lượt quá 120 ngày. Test G với `(3,5000,100)`, `(3,5000,200)`, `(1,5000,40)`, `(5,5000,240)` đều chốt được.
- **C5 Cổng ngân sách pha kiểm.** Tính theo `NghiViecToiDa` (không theo nghỉ tối thiểu); runner chỉ bắt đầu một SP khi còn đủ thời gian cho các câu hỏi của nó + đối chứng sau. Lượt ghé không mở vì thiếu ngân sách thì cột trạng thái của shop báo lý do (không chỉ log).
- **C6 Con trỏ trang cuối.** `cursor` là `null` / thiếu / `""` ⇒ hết danh sách (như core cũ; C1 + B3 lo phần cụt). Chỉ `cursor` có mà sai kiểu (số, object) hoặc `products` không phải mảng mới là lỗi `con-tro`. Log `pageInfo` của trang cuối mỗi danh sách (để xem Shopee thật).
- **C7 Hub cũ.** Phản hồi phần tạm không có `skipped` ⇒ log một lần mỗi vòng "Hub chưa hỗ trợ chống sống lại SP vừa xoá".
- **C8** Lệnh chốt đọc dần dọn `seller_shop_sync_runs` cũ của shop (cùng luật dọn của `sync`). Thêm test cho ba biên còn sống: `moc >= asOf`, `gone_at > observedAt`, thoát sớm `hub-newer` phía App. Sửa comment `DocDanTestKit.cs:257`.
- Mỗi mục C1–C8 có test đỏ khi gỡ phần sửa. Báo cáo PHẢI nêu mọi chỗ tắt / nới / bỏ ca trong mô phỏng hay test, kèm lý do; không được tắt sự kiện mô phỏng để test xanh.

---

## Báo cáo thực thi

(chưa có)

Kết quả vòng 2 (02/12): nghiệm thu ĐẠT 8/8 (C5 thiếu bài khoá cổng mở loạt; mô phỏng 300 seed + seed 243: 0 vi phạm; 43/47 đột biến đỏ). Đã chấp nhận lệch: `TranGheShopCuoi` = 150 giây (thay 120 ở B6), trần tuổi Hub 150 ngày (thay 90 ở C2), pha xác nhận ngay sau từng danh sách, ngưỡng id lạ `max(5, 0,5%)`. Phản biện: 1 NẶNG + 4 VỪA ⇒ vòng 3 (user cho "sửa nốt").

## 9. Vòng sửa 3 — sau phản biện vòng 2

Mốc trước vòng này: `scratchpad\moc-docdan-v4`. Bằng chứng: `scratchpad\pb-docdan-C\` (`probe\PbCProbe.cs` ca A, B, C; `pbc-cur.txt`, `pbc-moc.txt`, `mut-out.txt`), nghiệm thu `scratchpad\nt-docdan-C\`.

- **D1 (NẶNG) Xác nhận cùng thời điểm.** `DongBoSanPhamVong.Ghe.cs:45` chỉ so `TienDoGoc.Pha`: lượt ghé bắt đầu ở `xn-*`, xác nhận thấy thiếu → đọc lại → danh sách hết ngay → xác nhận LẦN NỮA trong cùng lượt ghé ⇒ chốt với 40/200 (ca `PbC_B`). Sửa: chỉ xác nhận khi lượt ghé bắt đầu đúng ở pha đó VÀ trong lượt ghé này chưa đọc lại / chưa đọc hết danh sách đó (vd so cả `LanDoc`, hoặc cờ trong `Ghe`). Mô phỏng thêm kiểu cắt cụt "giống nhau trong cả một lượt ghé" (cả live lẫn nháp), không chỉ cắt độc lập từng request.
- **D2 Mất phản hồi sau khi chốt thành công.** Hub tính `asOf = now() − tuổi` nên `last_sync_at` luôn lớn hơn `bat_dau_utc` của app một chút ⇒ lượt ghé sau thấy "Hub mới hơn" và bỏ lượt, không xoá yêu cầu của nút, không tự ghép (ca `PbC_C`). Sửa: lượt dở đã ở pha `chot` thì KHÔNG thoát sớm phía app theo so mốc; gửi lại lệnh chốt cùng `syncId`, để Hub tự xử idempotent / `hub-newer`. Các chỗ so mốc khác phía app (`DongBoSanPhamVong.cs:396`, `HoanTat.cs:319`) xét lại cùng luật. Hub giả trong test / mô phỏng phải có độ trễ (mốc tính lúc Hub nhận, không bằng giờ app).
- **D3 Khoá luật `last_sync_at = asOf`.** Test Hub gửi tuổi lớn (vd 2 ngày) rồi kiểm `last_sync_at ≈ now − 2 ngày`; đột biến `GREATEST($2, now())` phải đỏ.
- **D4 Shop đăng SP đều đặn không chốt được.** SP có `CreatedAt ≥ BatDauUtc` (trừ một biên an toàn có tên) KHÔNG tính là thiếu: loại khỏi đếm id lạ ở pha xác nhận và trừ số đó khỏi total khi so. Câu lỗi khi thiếu không đổ cho "Shopee cắt cụt" nếu không chắc. Mô phỏng thêm bất biến TIẾN TRIỂN: shop 300 SP, K=3, 3 lượt ghé/ngày, 2 SP mới mỗi lượt ghé (ở đầu và ở cuối danh sách) phải chốt được trong hạn.
- **D5 Total không biết.** Khi total null vẫn so số id lạ ở pha xác nhận với `NguongThieu(số đã thấy)`; cả lần đọc lẫn lần xác nhận đều không có total thì KHÔNG chốt, ghi lỗi rõ. Sửa bài `DocDanSpLuatTests.cs:576` theo luật mới.
- **D6 Tuổi âm.** Đồng hồ máy bị chỉnh lùi làm tuổi âm ⇒ coi là lỗi (không đẩy / không chốt lượt ghé đó, ghi rõ "đồng hồ máy bị chỉnh lùi"), không kẹp về 0. Hub vẫn từ chối tuổi âm.
- **D7** Pha xác nhận gặp "0 dòng mà total > 0" thì coi là lỗi tạm (thử lại ở lượt ghé sau, tối đa có tên), không đặt `LoiNang` bỏ cả lượt.
- **D8 Mô phỏng / test hiền:** thời gian mỗi request biến thiên (không cố định 6 giây); bài khoá cổng mở loạt kiểm (`Ghe.cs:104`) và sàn 6 giây của `DaDungHienTai`; bài G giữ hạn < 60 ngày cho các ca cũ, chỉ ca nặng mới dùng 120.
- **D9** Sửa comment `ProductDb.SellerShops.cs:301`; sửa chữ plan B6 (150 giây) và C2 (150 ngày).
- Mỗi mục có test đỏ khi gỡ phần sửa. KHÔNG tắt / nới / bỏ sự kiện mô phỏng hay ca test để xanh; buộc phải đổi thì nêu lý do.
- **D10 (user chốt 02/12: "thời gian nghỉ do app đặt, nới được khi cần") Ngân sách lượt ghé không còn bị quãng nghỉ tối thiểu bóp.** `DocDanSp.NganSachLuotGhe`: có shop kế thì ngân sách = LỚN NHẤT của (quãng nghỉ tối thiểu − sàn 30 giây) và `TranGheShopCuoi` (150 giây), không còn chỉ là quãng nghỉ tối thiểu − 30. Thời gian lượt ghé vẫn được TRỪ vào quãng nghỉ đã bốc (`NghiConLai`, sàn 30 giây); lượt ghé dài hơn quãng đã bốc thì vòng check đơn dài thêm đúng phần vượt — chấp nhận. Log của quãng nghỉ nói rõ khi bị nới. Hạn cứng 4 phút / lượt ghé giữ nguyên. Test: nghỉ 60–120 giây vẫn mở được lượt kiểm ở shop KHÔNG phải cuối vòng; quãng nghỉ thật = max(30 giây, quãng bốc − đã dùng); bỏ phần sửa thì đỏ.

## 10. Vòng sửa 4 — sau phản biện vòng 3

Bằng chứng: `scratchpad\pb-docdan-D\` (`probe\PbDProbe.cs` hai ca P1, P2; `probe-run1.txt`; `sim-nolimit-300.txt`; `simM1-150.txt`; `mutM1.txt`; `fixtry.txt`).

- **E1 (NẶNG) Total trang giữa bị bỏ qua** (`DocDanSp.cs:338-348`). Ca P1: shop 150 SP, lượt ghé 1 và 3 bị cụt (total 40 / 30), lượt ghé 2 đầy đủ (total 150) ⇒ chốt khi Hub có 72/150. Sửa: lưu riêng total TRANG ĐẦU (cho phần cho phép thiếu của D4) và total LỚN NHẤT của MỌI trang trong lần đọc (để so thiếu); trang không phải trang đầu trả 0 dòng mà vị trí đang đọc đã vượt total ⇒ nghi đọc thiếu. Cột mới đặt NGOÀI khối DDL có cổng (luật A11). GỠ giới hạn `daCatTrongLuotDoc` trong `DocDanMoPhongTests.cs:136-141`: mô phỏng 300 seed (kể cả seed 162) phải 0 "chốt khi thiếu" với cắt cụt cả lượt ghé không giới hạn số đợt. Các bài `D4_PbCA_*` vẫn xanh.
- **E2 (VỪA) Gửi lại lệnh chốt tính lại luật** (`DongBoSanPhamVong.HoanTat.cs:339-353`). Ca P2: chốt thành công mất phản hồi, lượt ghé sau tính lại ngưỡng "quá nhiều nghi vấn" theo số SP Hub giữ SAU lần chốt ⇒ bỏ lượt, đọc lại cả shop. Sửa: lưu vào tiến độ cờ "đã gửi lệnh chốt" + kế hoạch chốt (`goneIds`, `syncId`); đã gửi thì gửi lại ĐÚNG kế hoạch đó, không tính lại luật cục bộ, để Hub tự xử (trùng `syncId` = thành công; `hub-newer` = ghi nhận mốc). `daTungGuiChot` không suy từ `Pha == chot` nữa.
- **E3 (VỪA)** Bài luật nhanh khoá điều kiện `!laXacNhan` của `tangTrongLuc` (`DocDanSp.cs:360`): pha xác nhận, total lúc đọc 40, total trang xác nhận 200, đã thấy 40, không id lạ ⇒ phải đọc lại. Bỏ điều kiện thì bài đỏ (không chỉ mô phỏng dài).
- **E4 (NHẸ)** Log tỷ lệ SP có `CreatedAt` null mỗi danh sách (để biết D4 có tác dụng ngoài thật), và log total từng trang ở mức gọn.
- **E5 (nghi ngờ của phản biện)** Pha xác nhận nhận trang 0 dòng với total 0 / null thì KHÔNG coi là đạt khi lần đọc trước đã thấy > 0 SP (`DocDanSp.cs:319`); coi như lỗi tạm theo D7. Danh sách nháp phân trang theo số trang: soi ca xoá SP ở trang đã đọc làm trượt SP sang trang trước; có thật thì ghi rõ giới hạn hoặc sửa (không bắt buộc trong vòng này).
- Mỗi mục có test đỏ khi gỡ phần sửa. KHÔNG tắt / nới / giới hạn sự kiện mô phỏng hay ca test để xanh; mô phỏng tìm ra vi phạm thì sửa CODE.
