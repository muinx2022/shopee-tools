# Plan: Xoá SP chỉ làm ở cửa sổ xem (bỏ xoá tự động trong check đơn)

- **Ngày:** 2026-12-09
- **Trạng thái:** hoàn thành
- **Người lập:** Fable · **Người thực thi:** dev subagent (Sonnet)

## 1. Bối cảnh & mục tiêu

Hiện trạng: Product Man tạo yêu cầu xoá trên Hub (người dùng gõ số SP → `confirmedCount`). Nếu shop "đang trong vòng check đơn" thì check đơn tự xoá ở cuối lượt ghé shop (`ShopFlowRunner.XoaSp.cs`, lệnh extension `deleteLiveItems`); nếu không, người dùng bấm "Mở shop để xoá" → extension seller-sync (Product Man) mở bảng xoá và người dùng gõ lại số SP.

Quyết định của người dùng (2026-12-09): DỪNG xoá từ check đơn. Việc xoá chỉ diễn ra ở cửa sổ xem riêng ("Mở list shop" / "Mở shop"): khi shop đang mở trong tab có yêu cầu xoá `pending` trên Hub, extension hiện nút "Xoá các SP đã chọn"; bấm → đọc danh sách live, hiện tóm tắt (shop, chế độ, số SP sẽ xoá, số bỏ qua / không còn live, vài SKU xem trước) kèm nút đỏ "Xác nhận" (KHÔNG gõ lại số, vì đã gõ ở Product Man); bấm → xoá ngay, giữ mọi kiểm tra an toàn hiện có.

## 2. Phạm vi

- **Làm:**
  - Check đơn: bỏ bước xoá khỏi lượt ghé shop + dọn code chỉ phục vụ nó (runner partial, `IXoaSpTheoYeuCauHub`, cầu nối Suite `XoaSpTheoYeuCauHub`, kênh `productDelete`, lệnh extension `deleteLiveItems`, test).
  - Product Man: sửa mọi câu chữ "check đơn xoá"; `ShowOpenShopForDelete` hiện với mọi yêu cầu pending.
  - Extension seller-sync: ở chế độ yên lặng (cửa sổ xem) tự hỏi Hub một lần khi vào một shop (tối đa 1 lần / shop / phút), đổi tên nút, thay ô gõ số bằng nút "Xác nhận" đỏ + "Huỷ".
  - Tài liệu: `suite/orders/CLAUDE.md`, README extension.
- **Không làm:**
  - Hub: không đổi hành vi (extension đã dùng pending/current/claim/result). Cột `orders_visit_at` và endpoint báo ghé shop giữ nguyên (không còn ai gọi từ check đơn).
  - Không đụng `suite/extensions/shopee-orders/shared/seller-sync-core.js` (bản chép đã lệch).
  - Giữ `MoShop` với ý định `xoa-sp` và lệnh `openProductList` của extension Đơn hàng.

## 3. Các bước thực hiện

1. Check đơn (`suite/orders`, `suite/suite/Shopee.Suite`, `suite/extensions/shopee-orders`): xoá lệnh gọi `TimViecXoaSpAsync` / `XoaSpTheoYeuCauAsync`, partial `ShopFlowRunner.XoaSp.cs`, `XoaSpTheoYeuCau.cs`, tham số `xoaSpHub`, `AppServices.XoaSpTheoYeuCau`, `XoaSpTheoYeuCauHub` + test, kênh `productDelete`; tách `doOpenProductList` sang `flow-product-list.js`.
2. Product Man: `MainViewModel.ShopeeDelete.cs` + test.
3. Extension seller-sync: content.js / popup / README / test; cờ `deleteCheck` trong `app-config.json` do app check đơn ghi cho đúng làn cửa sổ xem.
4. Build + test từng project, ghi kết quả vào báo cáo.

## 4. Tiêu chí nghiệm thu

- [x] Build orders tests, Shopee.Suite, Shopee.Upload + tests: không cảnh báo mới.
- [x] `dotnet test` các project bị đụng: không thêm lỗi so với baseline.
- [x] `node --test tests/*.test.mjs` ở seller-sync: không lỗi; ở shopee-orders: không thêm lỗi so với baseline (121/122).

## 5. Rủi ro & lưu ý

- Cây làm việc có nhiều thay đổi chưa commit của phiên khác (video, publish…): chỉ sửa đúng chỗ cần.
- Không build vào `suite/publish` (Suite có thể đang chạy từ đó).

---

## Báo cáo thực thi

**Đã bỏ khỏi check đơn:** bước xoá trong lượt ghé shop (`TimViecXoaSpAsync` / `XoaSpTheoYeuCauAsync`), partial `ShopFlowRunner.XoaSp.cs`, `XoaSpTheoYeuCau.cs` (interface Hub + luật lô), tham số `xoaSpHub` (ShopFlowRunner / OrdersBridgeSession / AccountSession), `AppServices.XoaSpTheoYeuCau`, cầu nối Suite `XoaSpTheoYeuCauHub` (kèm báo ghé shop `BaoGheShop` — chỉ phục vụ cờ "trong vòng check đơn" của việc xoá), kênh `productDelete` ở `OrdersBridgeChannel`, lệnh extension `deleteLiveItems` (`flow-product-delete.js` → còn `flow-product-list.js` chỉ có `openProductList`), test tương ứng.
**Giữ nguyên:** intent `xoa-sp` của "Mở shop để xoá"; lệnh `openProductList`; Hub (không đổi — endpoint `orders/shop-visit` + cột `orders_visit_at` còn nhưng không ai gọi nữa); `HubClient.PushOrdersShopVisitAsync`; `shared/seller-sync-core.js` (không đụng).
**Product Man:** `ShowOpenShopForDelete` hiện với mọi yêu cầu pending; bỏ `ShopDangTrongVongCheckDon`; mọi câu chữ chuyển sang "mở list shop / Mở shop để xoá → Xoá các SP đã chọn → Xác nhận".
**Extension seller-sync:** nút "Xoá các SP đã chọn"; panel xác nhận không còn ô gõ số (nút đỏ "Xác nhận" + "Huỷ", `planId` gắn kế hoạch, lõi vẫn đối chiếu số SP); cờ `deleteCheck` trong `app-config.json` (C# chỉ ghi cho làn Xem) cho phép tự hỏi Hub (shop_info + một GET `pending`) khi vào shop: lúc nạp trang, và khi SPA đi từ `/portal/shop` vào shop / sang shop khác (`watchUrl`), tối đa 1 lần / shop / phút.
**Kết quả kiểm:** orders tests 3730/3735 (5 lỗi đều không liên quan: 4 lỗi đã biết + `KmKhungXuyenMayTests.MayKiaNhaSauVaiNhip_*` là flake thời gian, chạy riêng đạt); Shopee.Upload.Tests 588/588; seller-sync node 465/465 (trước 455/455); shopee-orders node 116/117 (trước 121/122; lỗi còn lại là "bản chép nguyên byte" đã có từ trước); Shopee.Suite.Tests 142/143 (lỗi `KmVongBonTests.MoiHamSinhCau_*` do hàm sinh câu `VaoThang` của phiên khác, không liên quan). Build 0 cảnh báo ở các project đụng tới.

## Vòng sửa sau phản biện

- **(Trung bình) Mất chốt gõ số:** Hub vẫn nhận yêu cầu xoá không kèm `confirmedCount` (Product Man cũ / client khác), mà extension đã bỏ ô gõ số. Nay `parseDeletePending` / `parseDeleteCurrent` đọc `confirmedCount` (chỉ nhận số nguyên dương, còn lại = null); `prepareDeleteLive` gắn vào kế hoạch `confirmedCount`, `oneClick`, `oneClickWhy` qua `oneClickCheck` (một chạm CHỈ khi `confirmedCount` dương VÀ số SP sẽ xoá ≤ `confirmedCount`, cùng luật `DuocXoaTuDong` của check đơn cũ). Không đủ → panel dock + popup hiện ô gõ số kèm lý do; `confirmDeleteLive(planId, typed)` từ chối ngay (typedMismatch, chưa khoá / chưa POST) nếu gõ sai. Trước lô 1 (`fresh`) hỏi Hub lại: kế hoạch một chạm mà `confirmedCount` giờ nhỏ hơn / mất → không xoá; `judgeDeleteCurrent` kiểm thêm nếu `current` có trả số. Không đụng bản chép `shared/seller-sync-core.js`.
- **(Thấp) Đổi shop SPA:** `watchUrl` gỡ kế hoạch xoá còn chờ của shop trước (`cancelDeleteLive`) khi khoá shop đổi và không có gì đang chạy.
- **(Thấp) Quay lại shop cũ < 60 giây:** thêm `lastAutoResult` (kết quả hỏi Hub gần nhất theo khoá shop) + `autoCheckDue`; `watchUrl` chỉ về "unknown" khi lượt hỏi thật sự sẽ chạy, còn bị giới hạn thì hiện lại kết quả đã cất.
- **(Thấp) Câu chữ cũ:** bỏ dòng `productDelete` ở `suite/extensions/shopee-orders/background.js`; README seller-sync ("Xem & xoá" → "Xoá các SP đã chọn", thêm luật một chạm); `sync-core.js` bình luận "app check đơn tự xoá"; `MainViewModel.ShopeeDelete.cs` (`DeleteRouteText` + câu sau khi tạo yêu cầu) dùng đúng luồng "Xoá các SP đã chọn" ở cửa sổ xem và nhắc gõ lại số khi yêu cầu thiếu số xác nhận.
- **Kiểm:** seller-sync node 480/480 (trước 468/468; thêm 12 test: một chạm vs gõ số, từ chối gõ sai, engine kiểm lại trước lô 1, `current`, đổi shop gỡ kế hoạch, cache quay lại shop, popup); shopee-orders node 116/117 (lỗi còn lại là test "bản chép nguyên byte" có từ trước); Shopee.Upload.Tests 588/588, build 0 cảnh báo.
