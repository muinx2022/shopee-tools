# Sổ dọc đường — shopee-suite

> Lập 2026-08-27.
>
> **Đây là SỔ, không phải kế hoạch.** Không mục nào ở đây đã được duyệt để code.
> Nó là chỗ ĐỖ cho mọi thứ phát hiện dọc đường mà **không thuộc phạm vi việc đang làm** —
> ghi xuống rồi quay lại việc cũ ngay, để không ai phải chọn giữa "quên nó đi" và "bỏ dở
> việc đang làm". Luật đầy đủ: `D:\Projects\CLAUDE.md`, mục *Một việc một lúc*.
>
> **Cách dùng**
> - Chỉ **THÊM vào cuối**. Không sửa/sắp lại mục cũ khi đang làm việc khác — máy này hay
>   có nhiều phiên chạy song song trên cùng repo.
> - **Phiên chính là người ghi duy nhất.** Subagent nêu ở mục `## NGOÀI PHẠM VI` cuối báo
>   cáo, phiên chính chép vào đây ở chặng 5.
> - Mục `MỞ` chỉ được lôi ra làm khi **user duyệt** ở chặng 1 của một việc mới. Không tự nhặt.
> - Sửa xong thì đổi trạng thái **tại chỗ**, đừng xoá — lịch sử lỗi là thứ dạy được nhiều nhất.
>
> Mã: `P-YYYYMMDD-n` (theo ngày, không phải số chạy toàn file — hai phiên song song không giành nhau).
> Trạng thái: `MỞ` · `ĐANG SỬA` · `ĐÓNG (<commit>)` · `KHÔNG SỬA (<lý do>)`.
> Hạng: **CHẶN** (không ra mắt được) · **NẶNG** · **VỪA** · **NHỎ**.

## Khuôn một mục — chép nguyên rồi điền

```markdown
### P-20260827-1 · [MỞ] · VỪA — <một câu: vấn đề là gì>
- **Thấy lúc**: đang làm `plans/2026-08-27-<việc>.md` (hoặc: trả lời câu hỏi X của user)
- **Ở đâu**: `đường/dẫn/file.ts:123`
- **Bằng chứng**: <ca cụ thể vào-gì-ra-gì, hoặc output lệnh — không phải cảm nhận>
- **Vì sao không sửa ngay**: ngoài phạm vi việc đang làm
```

Không dựng nổi bằng chứng cụ thể ⇒ ghi rõ là **nghi ngờ**, đừng ghi như lỗi chắc chắn.
Sổ đầy phỏng đoán thì mục thật bị loãng, và loãng đủ lâu thì cả sổ bị bỏ.

---

## Các mục

### P-20260829-1 · [ĐÓNG (c1b1cf4 + estate 30/08)] · VỪA — Ba file luồng KM/Combo/FlashSale chạy thật hằng đêm mà CHƯA TỪNG được commit
- **Thấy lúc**: đang lập `plans/2026-08-29-refactor-flow-km-combo.md` (khảo sát 4 góc)
- **Ở đâu**: `extensions/shopee-orders/flow-km.js` · `flow-combo.js` · `flow-flashsale.js` (git `??`); kèm `background.js`/`core.js`/`flow-shop.js` đang `M`
- **Bằng chứng**: `git status --short -- extensions/shopee-orders/` → `?? flow-km.js · ?? flow-combo.js · ?? flow-flashsale.js`
- **Vì sao không sửa ngay**: cần user cho commit (luật "không commit trừ khi user bảo"); một `git clean`/hỏng đĩa là mất trắng luồng sản xuất — đề xuất commit mốc SỚM bất kể có refactor hay không

### P-20260829-2 · [ĐÓNG (9666b32, 30/08)] · VỪA — `datOThoiGian` của combo KHÔNG có guard "chọn ngày hỏng ⇒ KHÔNG bấm Xác nhận" như bản km
- **Thấy lúc**: đang lập `plans/2026-08-29-refactor-flow-km-combo.md` (so hai bản song sinh)
- **Ở đâu**: `extensions/shopee-orders/flow-combo.js:989-1003` (tuyến tính, ngày hỏng vẫn bấm tiếp giờ/phút/Xác nhận) vs `flow-km.js:1296-1310` (guard, vá 27/08)
- **Bằng chứng**: km:1296-1310 có nhánh "chọn NGÀY hỏng ⇒ DỪNG NGAY, KHÔNG bấm Xác nhận" (vá từ dump `logs/km-dom-20260827-091851.json` — bấm Xác nhận trên picker chưa chọn được gì là chốt giá trị CŨ); combo không có nhánh tương ứng
- **Vì sao không sửa ngay**: là SỬA HÀNH VI luồng combo đang chạy đêm, không phải refactor — cần user quyết

### P-20260829-3 · [MỞ] · NHỎ — km bước 9 quét thông báo trang bằng page-func inline, combo đã có `pageDocBaoTrenTrang` quét cả hai bộ selector
- **Thấy lúc**: đang lập `plans/2026-08-29-refactor-flow-km-combo.md`
- **Ở đâu**: `extensions/shopee-orders/flow-km.js:1789-1795` (inline, chỉ `.eds-*`) vs `flow-combo.js:735-742` (`.eds-react-*` lẫn `.eds-*`)
- **Bằng chứng**: hai bản quét khác tập selector — bản km sẽ mù với thông báo React nếu Shopee trộn component; đúng mẫu "hai bản trôi lệch" mà chính flow-km cảnh báo
- **Vì sao không sửa ngay**: ngoài phạm vi refactor giữ-hành-vi; đổi tập selector của km là đổi hành vi

### P-20260829-4 · [MỞ] · NHỎ — NGHI NGỜ: nhánh LÙI của `pageBamChuyenThang` (km) chưa bao giờ chạy thật
- **Thấy lúc**: đang lập `plans/2026-08-29-refactor-flow-km-combo.md`
- **Ở đâu**: `extensions/shopee-orders/flow-km.js:837` (nhánh `tien=false`)
- **Bằng chứng**: chính `FlashSaleDoDomTests.cs:898-899` tự ghi nhận "flow-km.js có cùng lỗi tiềm ẩn: nhánh lùi… chưa bao giờ chạy thật" — có lưới test nguồn nhưng chưa có lượt chạy thật phủ. NGHI NGỜ, chưa dựng được ca hỏng cụ thể
- **Vì sao không sửa ngay**: chưa có bằng chứng hỏng; cần một lượt đo thật (shop có mốc lùi tháng) trước khi kết luận

### P-20260829-5 · [MỞ] · NHỎ — `dotnet build ShopeeSuite.sln` không đo được 0-warning khi app desktop đang chạy
- **Thấy lúc**: thực thi plan `plans/2026-08-29-flash-sale-sap-xep-truoc-khi-lat-trang.md` (cả opus-dev lẫn nghiệm thu cùng gặp)
- **Ở đâu**: `suite/Shopee.Suite/Shopee.Suite.csproj` (thư mục output bị `ShopeeSuite.exe` giữ)
- **Bằng chứng**: `dotnet build -v:m` → 70 Warning / 14 Error, TOÀN BỘ là MSB3021/MSB3026/MSB3027 "The file is locked by: ShopeeSuite (31560)"; 11/11 project còn lại build riêng 0/0
- **Vì sao không sửa ngay**: không tắt app đang là phiên làm việc của user; chỉ cần build lại khi app tắt

### P-20260829-6 · [MỞ] · NHỎ — Hai file test TRÙNG TÊN khác nội dung hoàn toàn `FlashSaleLuongThatTests.cs` ở hai project
- **Thấy lúc**: nghiệm thu plan flash sale 29/08
- **Ở đâu**: `orders/XuLyDonShopee.Tests/FlashSaleLuongThatTests.cs` (test cầu nối C#) vs `suite/Shopee.Core.Tests/FlashSaleLuongThatTests.cs` (test Jint/AST)
- **Bằng chứng**: `diff -u` hai file khác 100% từ dòng 1; dễ mở nhầm/sửa nhầm khi nghiệm thu
- **Vì sao không sửa ngay**: đổi tên file test là việc riêng, cần quyết tên mới cho khỏi lệch quy ước

### P-20260829-7 · [MỞ] · NHỎ — NGHI NGỜ: định dạng nhãn trang active của modal Flash Sale chưa từng được đo
- **Thấy lúc**: phản biện + lượt delta plan flash sale 29/08
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js` (`pageDemTickFlash` → `trangHienTai`; luật `cuaDungTrangDich`)
- **Bằng chứng**: grep toàn repo không có số đo nào về nhãn pager Vue của modal này; luật hiện chỉ kết tội nhãn SỐ THUẦN lệch, nhãn lạ chỉ cảnh báo kèm nguyên văn — lượt chạy thật đầu trên khung ≥2 sẽ tự đẻ ra số đo trong `canhBao`
- **Vì sao không sửa ngay**: đúng-sai chỉ biết sau lượt chạy thật; đọc nhật ký rồi mới siết

### P-20260829-8 · [ĐÓNG (32fc87b, 30/08 — commit toàn bộ estate)] · VỪA — HEAD chưa TỰ CHỨA: hai file test nền vẫn untracked trong khi test đã commit gọi helper của chúng
- **Thấy lúc**: nghiệm thu plan `2026-08-29-refactor-flow-km-combo.md`
- **Ở đâu**: `suite/Shopee.Core.Tests/EdsONgayHopLeTests.cs` + `FlashSaleDoDomTests.cs` (git `??`); `Shopee.Core.Tests.csproj` đang `M`
- **Bằng chứng**: `FlashSaleLuongThatTests.cs` và `FlowChungTests.cs` (ĐÃ commit) gọi `FlashSaleDoDomTests.NguonHam/NguonFile/DuongFile` — máy checkout mới sẽ không compile được project test
- **Vì sao không sửa ngay**: hai file `??` + csproj `M` có thể thuộc đợt làm dở của phiên khác — cần user xác nhận rồi cho commit bổ sung

### P-20260829-9 · [MỞ] · NHỎ — Nhánh captcha-TRƯỚC-bước của `buoc` hardcode tiền tố `[KM]` bất kể `nhan`
- **Thấy lúc**: phản biện plan refactor 29/08
- **Ở đâu**: `extensions/shopee-orders/flow-chung.js` (nhánh verify đầu hàm `buoc`; có từ `b28370a:flow-km.js:1174`)
- **Bằng chứng**: lượt Combo/Flash rơi `/verify` trước bước sẽ in `[KM] <tên bước>: DỪNG…` — sai luồng trên nhật ký; nhánh progress thường thì đã dùng `[${nhan}]`
- **Vì sao không sửa ngay**: thân `buoc` bị khoá "THÂN HÀM KHÔNG ĐƯỢC SỬA" (luồng KM chạy thật hằng đêm) — sửa cần lượt riêng có user gật

### P-20260829-10 · [ĐÓNG (8f06ce0, 30/08)] · NHỎ — `.gitattributes` không khai `eol` cho `*.js` (máy đang `core.autocrlf=true`)
- **Thấy lúc**: thực thi + phản biện plan refactor 29/08
- **Ở đâu**: `.gitattributes` (chỉ khai `*.sh`/`*.cmd`/`*.bat`)
- **Bằng chứng**: mọi lệnh git trên file JS đều cảnh báo "LF will be replaced by CRLF"; clone mới sẽ ra CRLF — `NguonHang` của FlowChungTests đã vá phòng thủ, nhưng các test đọc-nguồn khác có thể còn chỗ nhạy CRLF
- **Vì sao không sửa ngay**: sửa `.gitattributes` ảnh hưởng cả repo (ngoài phạm vi 3 flow); cần user quyết chuẩn eol

### P-20260830-1 · [ĐÓNG (deploy hub 30/08 ~10:50)] · NẶNG — Hub VPS bản cũ VỨT cờ `FlashBat` khi đồng bộ hồ sơ KM: mọi cú bật flash trên client bị đè ngược về TẮT trong ≤60 giây
- **Thấy lúc**: thực hiện lệnh "sửa để 21h chạy được" 30/08 — bật cờ qua form, lưu thành công (10:41:57) rồi 2 giây sau nhịp kéo hub đè về 0
- **Ở đâu**: hub VPS `/opt/shopee-hub` (bản deploy trước 28/08, thiếu 3 cột flash + trường DTO); code server MỚI có sẵn ở `server/Shopee.Hub.Web/Data/HubDatabase.KmProfiles.cs` (untracked) với `AddColumnIfMissing("km_profiles","flash_bat",…)`
- **Bằng chứng**: log 10:37/10:39/10:41 "Hồ sơ KM đồng bộ từ hub: cấu hình vừa ĐỔI — … flash sale TẮT"; `cfg_updated_at` sau revert MẤT hậu tố `+07:00` (bản ghi từ hub). Sau deploy (test hub 204/204 xanh, health ok): bật lại 10:50:14, qua ≥2 nhịp vẫn `flash_bat=1`, không còn dòng revert
- **Vì sao đóng được ngay**: memory "Deploy Hub làm thẳng"; đây chính là phần server còn thiếu của feature flash 28/08 chưa từng được deploy

### P-20260830-2 · [MỞ] · NHỎ — UIA `TogglePattern.Toggle()` đổi trạng thái CheckBox trên UI nhưng KHÔNG đẩy được vào ViewModel (binding không nhận) ở app WPF này
- **Thấy lúc**: 30/08, hai lần bật `FlashBatCheck` qua TogglePattern — UI báo On, `vm.FlashBat` vẫn false ⇒ `BanLuuSauForm` thấy "không sửa gì" và bỏ lưu im lặng
- **Ở đâu**: form `KmDialog` (`FlashBatCheck`); nghi áp cho mọi CheckBox styled của app
- **Bằng chứng**: 2 lần TogglePattern ⇒ DB không đổi; lần 3 click chuột VẬT LÝ (SetCursorPos + mouse_event) vào cùng checkbox ⇒ lưu ăn ngay (`flash_bat=1`, 10:41:57)
- **Vì sao không sửa ngay**: là bài học tự động hoá/nghi vấn automation peer, không phải lỗi app với người dùng thật; ghi để các lượt UIA sau dùng click vật lý

### P-20260830-3 · [ĐÓNG (a777d23..5ab2e9c, 30/08 — 10 commit estate)] · VỪA — Cụm đồng bộ hồ sơ KM/khung (client + server + luật gộp `KmHoSoGop`) đang chạy PRODUCTION mà chưa commit dòng nào
- **Thấy lúc**: chẩn đoán bug P-20260830-1
- **Ở đâu**: `server/Shopee.Hub.Web/Data/HubDatabase.KmProfiles.cs` + `HubDatabase.KmKhung.cs` + 3 file test hub (`??`); `suite/Shopee.Core/Coordination/HubDtos.cs`/`HubClient.cs`/`HubRoutes.cs`/`KmHoSoGop.cs` + wiring server (`M`); `OrdersModuleHost.KmSync.cs`
- **Bằng chứng**: `git status` — code đã deploy lên VPS hôm nay được publish từ working tree, HEAD không dựng lại được bản hub đang chạy
- **Vì sao không sửa ngay**: commit cần user xác nhận không phải việc dở phiên khác (cùng họ P-20260829-1/-8 — đề xuất commit sớm cả cụm)

### P-20260830-4 · [ĐÓNG (839760f/5ab2e9c)] · VỪA — FlashHoanChayLaiTests là BOM HẸN GIỜ: ghim mốc lịch sử 29/08 mà so với đồng hồ thật
- **Thấy lúc**: 30/08, chạy lại bộ orders trước loạt commit — 5 test đỏ dù không ai đổi code liên quan
- **Ở đâu**: `orders/XuLyDonShopee.Tests/FlashHoanChayLaiTests.cs` + `AccountsViewModel.Phien.cs/TraHoSo`
- **Bằng chứng**: test ghim `29/08 21:04` → mốc hoãn 22:00 CỦA 29/08; `TraHoSo` so với `DateTime.Now` trần ⇒ sau 22:00 đêm 29/08 nhánh hoãn không bao giờ vào, `DaCho` rỗng, cả lớp đỏ vĩnh viễn. Chính xmldoc test 3 đã tự thú "tính theo ĐỒNG HỒ THẬT"
- **Đã sửa**: tiêm hook `DongHoHoanChayLai` (production = DateTime.Now), test đông lạnh 21:10; phép đo khoảng chờ thành số chính xác 50 phút; 2264/2264 xanh lại. Bài học: test dùng mốc tuyệt đối phải tiêm đồng hồ, không được dựa "hôm nay"

### P-20260830-5 · [ĐANG SỬA] · CHẶN — Flash K1.7 câm: modal sản phẩm Xác nhận ĐÓNG-mà-KHÔNG-LƯU, form đếm 0/10
- **Thấy lúc**: đêm 30/08, truy vết vì sao lượt auto 21h tạo 0 chương trình (K1.1–K1.6 "ok", K1.7 câm 60s)
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js` — bước F (modal sản phẩm) → bước G (TẠO THẬT)
- **Bằng chứng** (đo thật 22:40–22:53, shop Alina Store1): khung giờ chốt thật (`time-slot-btn has-value`); footer modal sau tick tự vẽ "Đã chọn 10/10 sản phẩm"; cú Xác nhận trúng ĐÚNG nút (`button.eds-button--primary`, text "xác nhận" sạch); modal đóng; form vẫn "Bạn đã chọn 0/10 sản phẩm" ⇒ nút TẠO THẬT khoá mềm "Vui lòng thêm sản phẩm trước". HAI giả thuyết ĐÃ BÁC: (1) tick không ăn state — bác (footer 10/10; riêng `dem.soDaTick` đọc DOM `checked` ra 0 = phép đọc nói dối); (2) isTrusted — bác (trusted click qua chrome.debugger x=1037,y=680 cũng ra 0/10). 28/08 CÙNG luồng từng tạo thành công ⇒ Shopee đổi hành vi modal trong khoảng 29–30/08.
- **Đã làm** (commit 439c393): cửa fail-closed ở bước F (form 0/x ⇒ ĐỎ CÓ TÊN thay vì K1.7 câm) + dump hiện trường (toast, modal còn hiện, form đầy đủ) ngay trong nhánh đỏ — lượt auto 21h 31/08 sẽ TỰ chụp bằng chứng; Xác nhận modal chuyển sang trustedClick (giữ vì gần cú bấm thật hơn với anti-bot).
- **Vì sao dừng**: ~22:50 Shopee đóng cửa đăng ký ngày 31/08 (xem P-20260830-6) — hết đường thử trên DOM thật đêm nay. Nghi phạm còn lại: modal cần thao tác phụ sau Xác nhận, hoặc lựa chọn phải gắn khung giờ theo cách mới. Hiện trường lượt 21h mai sẽ phân xử.

### P-20260830-6 · [MỞ] · NẶNG — Shopee đóng cửa đăng ký flash ngày D+1 lúc ~22:50: hạn chót nội bộ 23:45 là ảo
- **Thấy lúc**: đêm 30/08 — lượt 22:50 còn thấy 31/08 là ngày đỏ, lượt 22:52 + 22:53 đọc "KHÔNG phải ngày đỏ" (2 lượt liên tiếp, không phải flake render)
- **Ở đâu**: `orders/XuLyDonShopee.Core/Services/KmLichTuDong.cs` — hạn chót lượt flash tự động 23:45
- **Bằng chứng**: log hoatdong-20260830.log 22:52:24 và 22:53:18 "ngày đích 31/8/2026 KHÔNG phải ngày đỏ" ngay sau chuỗi 4 lượt 22:42–22:50 vẫn vào được tới K1.6 với cùng ngày
- **Vì sao không sửa ngay**: ngoài phạm vi việc đang làm (truy vết K1.7); đề xuất: dồn lượt flash tự động chạy sớm trong khung 21h–22:30 và hạ hạn chót xuống ~22:30, cần user quyết

### P-20260831-1 · [MỞ] · CHẶN — Form flash MỚI: cú "Bật" hàng loạt CHÍNH LÀ cú TẠO chương trình — flow đã tạo thật 1 chương trình trong lúc chẩn đoán
- **Thấy lúc**: 12:45 31/08, lượt chẩn đoán bước F2 (áp 5% + Bật) trên shop Alina Store1
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js` bước F2 (chưa commit) + hành vi Shopee đổi 29–30/08
- **Bằng chứng**: hiện trường ~8s sau cú Bật: dialog "Select image (re-select default product image) Hủy/Xác nhận" + dialog "**Tạo thành công** — Chương trình Flash Sale của Shop sẽ diễn ra từ 22:00 01-09-2026 và kết thúc lúc 00:00 02-09-2026". Trước đó cùng lượt: 5% áp 104/104 ô %GIẢM, "đã chọn 103 phân loại hàng", cú Bật bấm trúng nút duy nhất. Flow chưa hề tới K1.7 (thanh đáy) — tức "Bật" đã tạo.
- **Hệ quả cần kiểm**: (1) shop Alina Store1 có thể đang mang ≥1 chương trình flash 01/09 tạo bởi các lượt chẩn đoán; (2) khung 22:00 (không phải khung 12:00–13:00 các lượt trước điền) — nghi các lượt điền-rồi-bỏ có "chiếm"/để lại vết; (3) toàn bộ phép đọc-lại của F2/K1.7 phải viết lại theo hành vi mới ("Bật"=TẠO, có dialog Select image + dialog Tạo thành công).
- **Đã làm ngay**: DỪNG mọi lượt thử (mỗi lượt mới từ giờ là một cú tạo thật tiềm năng). Code F2 để nguyên CHƯA commit chờ chốt hành vi.
- **Cần user**: mở Seller Centre shop Alina Store1 → Flash Sale Của Shop → kiểm danh sách chương trình ngày 01/09 (bao nhiêu cái, khung nào, sp/giá bên trong) + xoá những cái không muốn giữ.

### P-20260831-2 · [ĐANG SỬA] · CHẶN — Form flash mới: đã thích nghi gần trọn (commit b7b6abb), còn MỘT bí ẩn cuối: chương trình dựng sau ~16:30 không xuất hiện trên danh sách
- **Thấy lúc**: cả ngày 31/08, ~26 lượt chẩn đoán trên Alina Store1 (tiếp P-20260830-5, P-20260831-1)
- **Đã chứng minh & vào code (b7b6abb)**: mọi nút HÀNH ĐỘNG của trang flash mới nuốt click DOM thường ⇒ chuyển hết sang toạ độ + trustedClick (chrome.debugger); "hiện" = rect có kích thước (trang có shell pre-render ẩn đánh lừa getClientRects); bước F2 áp 5% + tick + Bật + xử dialog Select image/Tạo thành công; cửa "sp đã vào form" đo bằng ô %GIẢM; form create sau tạo là XÁC SỐNG (state khung rỗng vĩnh viễn — tooltip toggle "Vui lòng lựa chọn khung giờ" bất chấp chuột thật); danh sách hiện hàng mới trễ 5–8 phút (server-side); mô hình TÁI CHẾ K0/K*.7 (Chỉnh sửa hàng 0-bật đã nở → áp giá → Bật → Lưu trên trang edit); vòng DỌN tắt (hàng 0-bật là nguyên liệu).
- **Bí ẩn còn lại**: các "chương trình" flow dựng 16:39–17:05 (10 khung, đủ K1.1–K1.6b xanh) KHÔNG xuất hiện trên danh sách sau 10–35 phút (đo soHangNgayDich=0 lúc 17:14) — trong khi chương trình các lượt sáng TỪNG hiện (user chụp ảnh 5+ hàng lúc ~13h, các lượt dọn từng thấy/xoá hàng nở sau 4–8 phút, muộn nhất là hàng của lượt 16:09 nở lúc 16:17). Nghi: draft bị Shopee thu hồi, hoặc điều kiện tạo-thật thay đổi trong ngày. Khung vẫn bị GIỮ CHỖ (ngày đỏ tắt khi full) → cái gì đó tồn tại phía server mà list không cho xem.
- **Cần user**: chụp lại danh sách Flash Sale 01/09 của Alina Store1 (Seller Centre) — phân xử: (a) danh sách RỖNG → mọi thứ dựng chiều nay là ảo; (b) có hàng "Bật Flash Sale 10" → đã xong từ lâu, phép đọc phía extension lệch; (c) có hàng "Bật Flash Sale 0" → tái chế chạy được ngay.
- **Ràng buộc giờ**: cửa đăng ký 01/09 đóng ~22:50 (P-20260830-6). Check đơn đã bật lại 17:16.

### P-20260831-3 · [MỞ] · VỪA — Cờ ngayMaiKhongDo dừng CẢ 12 shop, nhưng "ngày đỏ" tắt cả khi CHỈ shop hiện tại hết khung trống
- **Thấy lúc**: 16:31–16:33 31/08 — K1.2 đỏ, K1 dựng nốt khung cuối, K2.2 hết đỏ (2 phút sau, cùng shop)
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js` (nhánh ngayMaiKhongDo) + C# đọc cờ để dừng cả lượt
- **Bằng chứng**: log 16:31:44 K1.2 ok (đỏ) → 16:33:22 K2.2 "KHÔNG phải ngày đỏ"; comment cũ "lịch là của Shopee, không phải thuộc tính riêng của shop" sai với thực tế mới
- **Vì sao không sửa ngay**: trần thử đang 1 shop nên chưa cắn; khi mở 12 shop, shop 1 full khung sẽ làm 11 shop còn lại bị bỏ oan — cần tách "shop này hết khung" (đi shop kế) khỏi "Shopee chưa mở ngày" (dừng cả lượt)

### P-20260831-2 · CẬP NHẬT 19:1x · [ĐANG SỬA → GẦN ĐÓNG] — THÔNG LUỒNG: 19:03 lần đầu K1.1→K1.7 xanh trọn ("đã TẠO + KÍCH HOẠT 1/8 khung"), commit f08dd86
- **Quy trình chuẩn (user cung cấp DOM + mô tả tay)**: chọn sp → 5% + SL 10 → Cập nhật hàng loạt → Xác nhận thanh đáy → modal "Chú ý" → "Kích hoạt hàng loạt". Cụm toggle/Bật/dialog-ảnh cả chiều là đi nhầm cửa — đã xoá.
- **3 thủ phạm cuối của chuỗi "câm"**: (1) page-func gọi helper ngoài hàm → ReferenceError khi serialize; (2) nút thanh đáy y=6285 / viewport 1241 — chuột thật bấm NGOÀI màn hình, CDP nuốt lặng lẽ (fix scrollIntoView + chặn toạ độ ngoài viewport); (3) widget chat CSKH Shopee đè đúng tâm nút (fix ẩn chat + hit-test elementFromPoint).
- **Còn xác minh**: hàng đã kích hoạt lên danh sách với "Bật Flash Sale 10"? (list trễ 5–8 phút + chỉ tươi khi vào lại shop — lượt sau/K0 đọc, hoặc user xem tay). Vòng chờ dialog 2' mỗi khung ở K1.7 hơi phí — cân giảm khi chốt.

### P-20260831-2 · CHỐT 19:36 · [ĐÓNG (f08dd86, f9e118d)] — Flow flash form mới THÔNG TOÀN TUYẾN; ngày 01/09 của Alina Store1 đã kín khung
- **Kết quả cuối ngày**: 5 chương trình ngày 01/09 đã TẠO + KÍCH HOẠT qua đường chuẩn (lượt 19:03 ×1, lượt 19:10–19:23 ×4, mỗi khung 3,5'); các khung còn lại bị draft cũ chiếm → 19:36 Shopee báo hết khung ("không phải ngày đỏ") — flow dừng đúng. Trần FlashChay 900→1800s (commit f9e118d) sau khi lượt 8-khung chết oan ở khung 5 đúng như xmldoc hằng này cảnh báo.
- **Xác minh còn treo**: hàng "Bật Flash Sale 10" trên danh sách (list trễ 5–8'+, chỉ tươi khi vào lại shop) — mắt user hoặc lượt sau xác nhận.
- **Lỗ đã biết, chấp nhận**: K0 tái chế chỉ nhìn NGÀY ĐÍCH của lượt — lượt auto 21h (ngày 02/09) sẽ KHÔNG tái chế hàng 0-bật còn sót của 01/09 (vô hại: chương trình rỗng không giảm giá, chỉ chiếm khung đã qua đăng ký).
- **Tối nay 21h**: lượt auto chạy cho 02/09, trần thử vẫn 1 shop (TranShopLuotFlash=1) — đêm xanh thì mai nâng trần + cân bật Combo.

### P-20260831-4 · [MỞ] · NẶNG — App chết stack-overflow (0xc00000fd) khi WpfDialogService.Notify mở dialog đúng lúc phiên hiển thị đổi (remote làm đổi độ phân giải)
- **Thấy lúc**: 20:50:25 31/08 — user thấy "app trắng tinh"; APPCRASH coreclr c00000fd; app mở từ 19:33 chạy bình thường tới đó
- **Ở đâu**: `suite/Shopee.Suite/Services/WpfDialogService.cs:17,26` (Notify → ShowDialog) + `UiThread.cs:62`
- **Bằng chứng**: crash.log 20:50:24 lặp nhiều khối `Win32Exception (0x80004005): The operation completed successfully` tại `HwndWrapper..ctor ← Window.ShowDialog ← WpfDialogService.Show ← Notify`; Windows Event 20:50:25 APPCRASH c00000fd (stack overflow). Ngữ cảnh: độ phân giải màn đổi 3840×2160 → 2560×1440 (phiên remote của user) — Windows từ chối cấp HWND cho dialog mới, và đường lỗi có vẻ gọi lại chính Notify ⇒ tràn stack.
- **Vì sao không sửa ngay**: 20:53 phải dựng app lên gấp cho lượt flash auto 21h (đã dựng xong, check đơn chạy lại). Đề xuất sửa sớm: (1) try-catch trong `WpfDialogService.Show` — HWND fail thì ghi log rồi thôi, tuyệt đối không Notify tiếp từ nhánh lỗi; (2) tìm chỗ nào Notify được gọi lúc 20:50 (không có vết trong log hoạt động — Notify nền, nghi nhắc lịch/캡tcha/hub).

### P-20260831-5 · [MỞ] · VỪA — Phép đếm hàng trên trang danh sách flash (neo text "Xóa"/"Chỉnh sửa") trả 0 dù mắt người thấy hàng
- **Thấy lúc**: lượt auto 23:20 31/08 — K0 báo "Chưa có hàng nào của ngày đích nở" (soHangNgayDich=0) trong khi 5 chương trình 01/09 đã kích hoạt từ 19:03–19:23 (4 tiếng trước) và user từng thấy/thao tác hàng trên list bằng tay
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js` — `pageDemChuongTrinhRong` + `pageToaDoNutChinhSuaHangRong` (neo từ link text exact "xóa"/"chỉnh sửa", leo tổ tiên ≤600 chars)
- **Bằng chứng**: chuỗi đo cả chiều (v19→v24, K0 các lượt) đều 0 hàng — kể cả sau reload cứng + browser mới; mâu thuẫn với quan sát tay của user. Nghi: hàng render với markup khác neo (nút trong dropdown? text khác? bảng ảo?), hoặc list mặc định lọc/tab khác trong browser sạch.
- **Vì sao không sửa ngay**: 23:21 cửa 01/09 đã đóng, mốc thử đêm nay đã dùng. Mai BAN NGÀY chạy 1 lượt tay (giờ vô hại — lượt tay ngoài khung không đốt lượt auto, commit 6582e64) + dump markup vài hàng đầu của list để chốt neo đúng.

### P-20260901-1 · [MỞ] · NẶNG — Quy mô 12 shop × 8 khung KHÔNG vừa cửa sổ 21–24h (cần ~7–8 tiếng), và trần FlashChay 1800s sẽ không đủ cho shop chạy đủ 8 khung
- **Thấy lúc**: trả lời câu hỏi user "8 khung/ngày × 12 shop thì 2h có đủ không" (01/09)
- **Ở đâu**: `orders/XuLyDonShopee.Core/Services/KmLichTuDong.cs` (GioMoKhungFlashSale=21, PhutHanChotBatDauShopMoiFlash=23:45, ThoiLuongMoiShopUocTinh=8' — ước tính của form CŨ ~50s/khung) + `OrdersBridgeChannel.ChoChang.FlashChay=1800s`
- **Bằng chứng**: đo thật 31/08 với form MỚI: 5 khung mất ~20–23' (19:03→19:23) ≈ 4–4,5'/khung ⇒ 8 khung ≈ 32–36' — VƯỢT trần FlashChay 30'/shop (sẽ chết như v34 chết ở khung 5 với trần 900s); cộng mở shop + nghỉ 3–5' ⇒ ~40'/shop ⇒ 12 shop ≈ 8 tiếng. Cửa thật còn hẹp hơn 21→23:45: đêm 31/08 Shopee đóng đăng ký D+1 từ ~22:50 (lượt 23:20 đã "không phải ngày đỏ") ⇒ cửa hữu dụng chỉ ~1h50 ≈ 3 shop.
- **Vì sao không sửa ngay**: câu hỏi khảo sát, chưa có lệnh sửa; phương án (dời giờ chạy sớm hơn — bằng chứng lượt tay 19:03 vẫn tạo được cho D+1; giảm số khung/shop; nới FlashChay theo số khung) cần user quyết trước khi nâng TranShopLuotFlash.

### P-20260901-1 · CHỐT 15:0x · [ĐÓNG (đợt flash-cả-ngày 01/09)] — xử bằng thiết kế mới: bỏ cửa 21–24h, flash chạy CẢ NGÀY thành gói nhỏ trong khe nghỉ check đơn
- Plan `plans/2026-09-01-flash-ca-ngay-xen-khe-nghi.md`: khung [0,23) · hạn shop mới 22:15 · gói đàn hồi theo khe (hạn gói = min(cuối khe − 45', 22:15)) · nghỉ check đơn mặc định 120' · FlashChay 1800→2700s · tiến độ ngày in-memory (KHÔNG DB) · mốc `FlashLanChayCuoi` chỉ ghi khi ngày trọn mọi shop.

### P-20260831-3 · [ĐÓNG (đợt flash-cả-ngày 01/09)] — cờ "ngày không đỏ" hết dừng oan cả lượt
- Early-return giữa danh sách đã gỡ: shop không-đỏ xử như BoQua thường, đi shop kế; cờ `KetQuaKm.NgayMaiKhongDo` chỉ còn để báo cáo (đã thử thêm cơ chế "đóng cửa ngày" rồi GỠ theo phản biện — 1 shop kín + 1 lỗi vePicker là đóng oan cả ngày). Shop không-đỏ-chưa-tạo KHÔNG bị tính là xong — gói sau thử lại.

### P-20260830-6 · [ĐÓNG (đợt flash-cả-ngày 01/09)] — hạ hạn chót: bị nuốt vào thiết kế mới, hạn bắt đầu shop mới nay 22:15

### P-20260901-2 · [MỞ] · NẶNG — Bộ test orders có thể TREO VÔ HẠN thay vì đỏ ở các bài đụng nhịp flash / cầu nối
- **Thấy lúc**: thi công + thử phá đợt flash-cả-ngày (opus-dev lượt 1 và 2, nghiệm thu đều dính)
- **Ở đâu**: `orders/XuLyDonShopee.Tests/FlashGoiKheNghiTests.cs` (bài nhịp mở gói thật, phóng Brave cho tài khoản không hồ sơ → không bao giờ quay ra); `orders/XuLyDonShopee.Tests/BridgeTestRig.cs` (`NhanTenLenhAsync` chờ vô hạn khi vòng gửi lệnh ngoài kịch bản); `FlashSaleLuongThatTests.cs` `BoQuaShop_GatSachDanhSach_ThiVeEm` (hồi quy lọc → chờ trọn `ChoChang.FlashChay` 2700s)
- **Bằng chứng**: một lượt `dotnet test` đứng ở 2292/2303, Brave sống 20+ phút; thử phá M19/M20 treo >100s, một lần để SÓT đột biến trên đĩa phải khôi phục tay
- **Vì sao không sửa ngay**: ngoài phạm vi đợt; đề nghị sửa sớm — rig cần hạn chờ + fail rõ, các bài nhịp cần chặn ở `AcquireAccountLease`

### P-20260901-3 · [MỞ] · VỪA — Bài test nhịp flash phóng Brave THẬT (phụ thuộc môi trường, chậm)
- **Ở đâu**: `orders/XuLyDonShopee.Tests/FlashGoiKheNghiTests.cs` (~5 bài đi tới `MuonHoSoAsync`/khoá xuyên máy, ~17s/bài, cả lớp 1m47s)
- **Đề nghị**: chặn tất cả ở cửa khoá như bài `TranGoiDemRieng...` đã làm

### P-20260901-4 · [MỞ] · VỪA — Fleet nhiều máy chưa khớp thiết kế flash mới
- (a) Mỗi gói vẫn `xinKhungXuyenMay` → máy KHÁC bị hub cắt vòng check đơn tới ~6–10 lần/ngày (thay vì 1 lần/đêm) — đúng mẫu mở-lại-shop-sớm từng gây verify; (b) máy chạy BUILD CŨ đọc `FlashLanChayCuoi` nghĩa mới (ghi giữa ngày) sẽ qua nhánh `!TrongKhung(cuoi)` của 6582e64 → 21h tự nổ lượt 12-shop kiểu cũ
- **Đề nghị**: deploy bản mới cho MỌI máy trước khi bật rộng; kiểm `OwnerMachine` không rỗng; về dài hạn cân nhắc hub-level khe

### P-20260901-5 · [MỞ] · VỪA — ≥2 tài khoản: check đơn lẫn flash đều chưa chạy đúng
- Check đơn: `AccountSessionManager.AnyOccupyingSlot` giữ tài khoản 2 ở `Queued` vĩnh viễn (vòng không tự dừng) — tick nhiều tài khoản thì chỉ tài khoản đầu được check (`orders/XuLyDonShopee.App/Services/AccountSessionManager.cs:60-98`); flash: cửa "mọi phiên đang nghỉ" đo phần GIAO các kỳ nghỉ — ≥3 tài khoản tuần tự thì giao có thể không bao giờ ≥75' → flash im cả ngày, chỉ còn dòng log tiết chế 60' báo ra (`AccountsViewModel.Phien.cs:787-792`)
- **Vì sao để đó**: cấu hình thật hiện 1 tài khoản/máy

### P-20260901-6 · [MỞ] · NHỎ — Gom vụn đợt 01/09
- `CauTongKetKm` là chuỗi else-if theo lý-do-dừng — cờ mới chèn trước `Loi` sẽ nuốt lỗi thật (đợt này dính 1 lần, đã đảo xuống dưới) · `AccountsViewModel.Phien.cs:~1100`
- `_flashTienDo` ghi từ thread-pool, đọc từ UI, không khoá — an toàn nhờ bất biến ngầm `_dangChayFlashTuDong` tuần tự hoá, chưa ai viết ra thành luật
- `luotChayMoi: true` mỗi gói reset dấu tick check đơn (nay 6–10×/ngày thay vì 1×/đêm)
- `CauNoiRotGiuaChangTests.RutNganHan_KhongBaoGioNOI` đo 200ms — flaky khi máy tải (đỏ 1/4 lượt full 01/09)

### P-20260902-1 · [MỞ] · VỪA — 3/10 gói ngày 02/09 chết ở "Không về được trang chọn shop" SAU shop cuối, shop cuối bị ghi HỎNG oan
- **Thấy lúc**: đọc log trả lời user trưa 02/09
- **Ở đâu**: `orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.cs` (vePicker sau shop cuối của lượt) — gói 3 (03:25, sau Rudi), gói 6 (06:34, sau Sully), gói 9 (09:38, sau Bizly)
- **Bằng chứng**: log 02/09 03:25:42 / 06:34:40 / 09:38:02 "Dừng giữa chừng: Không về được trang chọn shop sau shop X — dừng lượt. Shop hỏng: X" — cả 3 lần đều là shop CUỐI của lượt (mọi việc đã xong), nhưng shop bị ghi Loi ⇒ không vào tập xong ⇒ gói sau mở lại vô ích
- **Vì sao không sửa ngay**: đang lượt trả lời; vô hại về kết quả (chỉ tốn mở lại), nhưng 30% gói dính ⇒ nên sửa sớm: shop cuối đã chốt kết quả thì vePicker hỏng không nên ghi Loi cho shop

### P-20260902-2 · [MỞ] · VỪA — NGHI NGỜ: shop "xong" bị lọc tới hết ngày, trong khi Shopee có thể MỞ THÊM khung trong ngày
- **Bằng chứng gián tiếp**: 02/09 gói 1 (01:2x) mỗi shop tốt chỉ nhặt được 1/8 khung rồi ngày tắt đỏ → bị đánh dấu xong, 9 gói sau bỏ qua. Nhưng hôm 31/08 cùng shop lúc 19:03 nhặt 1 khung, 19:10 lại nhặt thêm được 4 — tức số khung trống có thể TĂNG trong ngày (Shopee mở dần / nháp rác được xoá). Thiết kế hiện tại không bao giờ quay lại shop đã xong trong ngày.
- **Vì sao không sửa ngay**: cần user xác nhận bằng mắt trước (list các shop cho 03/09); nếu đúng thì cân nhắc: shop DaTao nhưng <8 khung chỉ "xong tạm" — gói sau N tiếng quay lại một lần

### P-20260903-1 · [MỞ] · NẶNG — Vòng check đơn CHẠY LẠI giữa lúc gói flash đang chạy → giành cổng 47821 + đóng Brave của flash ⇒ 3/10 gói chết mỗi ngày
- **Thấy lúc**: đọc log trả lời câu hỏi user "flow flash sale đã chạy chưa" (03/09) — đây là NGUYÊN NHÂN THẬT của hiện tượng đã ghi ở P-20260902-1 (giả thuyết cũ "vePicker sau shop cuối" KHÔNG đủ: hôm nay 2/3 ca chết ở shop 1/9 và 5/9, không phải shop cuối)
- **Ở đâu**: `orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.Phien.cs:1612` (`ChayLaiCheckDonSauKhiChoAsync` → `ChayLaiPhienCheckDon`: hai cửa kiểm là token + `_dsTkDangHoanChayLai`, KHÔNG có cửa nào hỏi "gói flash có đang chạy không") + cổng cố định 47821 ở `OrdersBridgeChannel.cs:490` / `shared/Shopee.Toolkit/Ws/WebSocketServer.cs:224`
- **Bằng chứng** (log `hoatdong-20260903.log`, 3 lần, cùng một chuỗi):
  - 03:05:47 "Hết biên an sau lượt Flash Sale — chạy lại check đơn" (gói 3 đang ở shop 5/9) → 03:05:49 `HttpListenerException (183) ... conflicts with an existing registration` → 03:05:49 cầu nối flash ĐỨT (`I/O operation has been aborted`) → 03:05:50 "Dọn hồ sơ trình duyệt: đã đóng 10 cửa sổ" (đóng luôn Brave của flash) → 03:08:09 Onicom store HỎNG → 03:10:24 "Không về được trang chọn shop — dừng lượt"
  - 06:10:41 (gói 7, shop 1/9 Piko) → cùng chuỗi → 06:14:28 dừng lượt
  - 09:17:23 (gói 10, giữa shop 8→9) → cùng chuỗi → 09:21:27 dừng lượt, Sully Store HỎNG
  - Đếm cả ngày: 12 dòng `conflicts with an existing registration` (02/09 cũng đúng 12) · 3/10 gói chết (02/09 cũng 3/10) — tỉ lệ 30% ổn định hai ngày liền
- **Vì sao không sửa ngay**: user chỉ hỏi tình trạng, chưa giao sửa. Hướng đề nghị: (a) cửa kiểm `_dangChayFlashTuDong` ngay trước `ChayLaiPhienCheckDon` — đang có gói flash thì HOÃN tiếp thay vì mở phiên; (b) đường "dọn hồ sơ" không được đóng cửa sổ của phiên khác đang sống; (c) dài hạn: cổng cầu nối cấp phát động thay vì hằng 47821

### P-20260903-2 · [MỞ] · VỪA — NGHI NGỜ: mọi chương trình flash tạo được đều báo "0 sản phẩm", chưa ai xác minh bên trong có 10 sp hay rỗng
- **Thấy lúc**: cùng lượt đọc log 03/09
- **Ở đâu**: câu tổng kết của `flow-flashsale.js` ("đã TẠO + KÍCH HOẠT 1/8 khung (trang 1, **0 sản phẩm**)") + `[Flash n/12] <shop>: đã tạo chương trình cho **0 sản phẩm**`
- **Bằng chứng**: 31/08 (4 dòng), 01/09 (3), 02/09 (3), 03/09 (3) — KHÔNG có lần nào ra số khác 0, kể cả các lượt tay 19:03–19:23 ngày 31/08 mà user đã xác nhận bằng mắt là tạo thật. Cùng lượt đó K1.6b "Áp 5%GIẢM + SL 10 hàng loạt: ok" ⇒ số 0 nhiều khả năng là PHÉP ĐỌC hỏng (cùng họ với "phép đọc DOM checked nói dối" ở P-20260830-5), nhưng chưa loại được khả năng chương trình rỗng thật
- **Vì sao không sửa ngay**: cần user liếc Seller Centre một shop (Alina/Shop9x/Vtinho, ngày 04/09) xem chương trình có 10 sp không — phân xử "đọc hỏng" vs "tạo rỗng" trước khi đụng code

### P-20260903-3 · [MỞ] · NẶNG — HỒI QUY f9e118d: cắt vòng chờ sau cú TẠO THẬT 240→20 nhịp ⇒ mỗi shop chỉ còn 1/8 khung mỗi ngày
- **Thấy lúc**: user hỏi "sao chỉ tạo 1/8 khung?" (03/09)
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js:4155` (bước G / `K*.7`, `for (let i = 0; i < 20; i++)`) — commit f9e118d (31/08 19:35)
- **Bằng chứng** (log thật, cùng một bản extension trừ đúng con số này — a2e89ac chỉ sửa comment + thêm `soTaiChe`):
  - TRƯỚC f9e118d, lượt 31/08 19:10–19:25 (Alina Store1): mỗi `K*.7` tốn đúng 2'08"–2'09" (chờ trọn 240 nhịp) và khung 2/3/4 đều TẠO ĐƯỢC — `K2.6 Trang 2`, `K3.6 Trang 3`, `K4.6 Trang 4` đều ok. Lượt chỉ chết ở khung 5 vì trần `ChoChang.FlashChay` hồi đó là 900s
  - SAU f9e118d: `K*.7` chỉ tốn ~16s, và **9/9 lượt shop** của 01/09 (15:19–15:33), 02/09 (01:2x) và 03/09 (01:07–01:21) đều dừng ở khung 2 với `K2.2 ... không thấy ô ngày 'N' đang ĐỎ (tổng 35 ô, 0 ô đỏ)`
  - 100% trước = chạy được, 100% sau = hỏng, không có yếu tố nào khác đổi giữa hai mốc
- **Đọc ra**: 2 phút đó KHÔNG phải chờ dialog (dialog chưa bao giờ nở — đúng như comment của f9e118d), nó là thời gian Shopee commit chương trình xong. Chờ 10s rồi mở lịch khung kế ⇒ lịch trả về không ô đỏ nào ⇒ flow tưởng "Shopee đóng ngày" ⇒ thoát shop + C# đánh dấu shop XONG hôm nay ⇒ 9 gói sau bỏ qua (nối thẳng vào P-20260902-2, và giải thích luôn P-20260902-2 mà không cần giả thuyết "Shopee mở thêm khung")
- **Vì sao không sửa ngay**: user mới hỏi chẩn đoán, chưa giao sửa. Lý do f9e118d cắt (8 khung × 3,5' vượt trần 900s) nay KHÔNG còn: trần `FlashChay` đã là 2700s ⇒ 8 × 3,5' ≈ 28' vẫn dư. Đề nghị: trả vòng chờ về ~240 nhịp (hoặc chờ-theo-điều-kiện: chờ tới khi lịch khung kế có ô đỏ, trần 2'), và sửa câu cảnh báo "KHÔNG nở sau 2 phút" ở dòng 4195 cho khớp số nhịp thật
- **Cách xác nhận rẻ**: 1 lượt tay với vòng chờ 240 nhịp — khung 2 lên được là chốt

### P-20260903-4 · [MỞ] · VỪA — `trangChoKhung` không VÒNG LẠI theo số trang thật: shop ít hơn 8 trang sẽ chết ở khung thứ (số trang + 1)
- **Thấy lúc**: user chốt luật 03/09 — "chỉ có 2–3 trang mà 8 khung thì khung 4 quay lại trang 1, khung 5 quay lại trang 2"
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js:2736` (`trangChoKhung` trả thẳng `soKhungDaTao + 1`, không biết tổng số trang) + bước F `flow-flashsale.js:3966`
- **Bằng chứng**: shop 3 trang (≤30 sp) mà tới khung 4 ⇒ vòng lật ở bước F gọi `pageSangTrangSauFlash` quá số trang ⇒ `ok:false` ⇒ bF ĐỎ với câu "không lật được tới trang 4 (dừng ở trang 3)" ⇒ `ketThuc` ⇒ **mất luôn các khung còn lại của shop**, không chỉ khung đó. Chưa cắn vì P-20260903-3 đang chặn ở khung 2, nhưng sẽ cắn ngay khi P-20260903-3 được sửa
- **Vật liệu có sẵn**: `pageDemTickFlash` đã trả `nhanCacTrang` (nhãn mọi trang trong modal) ⇒ đọc tổng số trang rồi `trang = ((soKhungDaTao) mod soTrang) + 1`
- **Vì sao không sửa ngay**: chưa được giao; nên gộp làm một đợt với P-20260903-3 vì cùng một vòng khung

### P-20260903-3 · CẬP NHẬT (đọc lại code K*.2 + đo khoảng cách thời gian) — cái bị cắt KHÔNG phải "thời gian sau kích hoạt", mà là khoảng cách K*.3 → K*.7
- Khoảng cách **kích hoạt → mở lịch khung kế** bằng nhau ở cả hai bên (~60s: 31/08 19:13:27→19:14:31; 03/09 01:08:13→01:09:10) ⇒ KHÔNG phải "Shopee cần thời gian sau kích hoạt".
- Khoảng cách **xác nhận khung giờ (K*.3, Shopee bắt đầu tạo nháp ngầm) → Xác nhận + Kích hoạt hàng loạt (K*.7)**: 31/08 ≈ 2'15" (chờ trọn 240 nhịp) · 03/09 ≈ 30s (20 nhịp). Comment ngay tại bước G tự ghi: "Dialog Tạo-thành-công nở muộn 1–2 phút sau xác nhận khung" — tức kích hoạt sau 30s là kích hoạt lên một nháp Shopee chưa dựng xong; hệ quả quan sát được là lịch của shop mất sạch `div.timeslots` (0 ô đỏ trên cả 35 ô) ở khung kế.
- Yếu tố phụ (`flow-flashsale.js:3737`): khung 2..8 đặt `phaiDocLich=false` ⇒ KHÔNG gọi `choLichLang` (chờ lịch lắng) mà bấm `pageClickNgayFlash` ngay khi ô ngày vừa render — cửa hở để bấm lên lưới chưa có dữ liệu khung. Chưa phải thủ phạm chính (31/08 4 khung liền vẫn qua), nhưng nên chờ-lắng cho mọi khung khi sửa.
- Đường thoát thật ở K2.2 là nhánh `!bB.ok` (click ô ngày đỏ hỏng), KHÔNG phải cờ `ngayMaiKhongDo`; shop vẫn ra `daTao=true` ⇒ C# tính là XONG hôm nay.

### P-20260903-5 · [MỞ] · NẶNG — Khởi động lại app GIỮA NGÀY: trần 10 gói flash/ngày reset về 0 VÀ gói tự mở ngay dù chưa có phiên check đơn nào ⇒ check đơn không bao giờ tự chạy lại
- **Thấy lúc**: dựng lại app sau khi user reboot máy trưa 03/09 (user nhờ chạy lại flow check đơn)
- **Ở đâu**: `orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.Phien.cs:647` (`_soGoiDaMoTrongNgay` in-memory) + `:866` (nhánh `dangChay.Count == 0` → khe GIẢ = bây giờ + interval) + `:1455` `TraHoSo` (chỉ chạy lại check đơn cho tài khoản trong `_dsTkDaDung`)
- **Bằng chứng** (log `hoatdong-20260903.log`):
  - 01:06:47 → 08:37:52 đã mở đủ **GÓI 1/10 … GÓI 10/10** của ngày (trần `TranGoiThuMoiNgayFlash` đã dùng hết)
  - 13:22:10 dừng phiên (reboot) · 13:39:17 mở lại app · **13:40:18 "MỞ GÓI 1/10 của ngày (ngày đích đã xong 0 shop)"** — cả bộ đếm gói lẫn tiến độ ngày đều về 0 ⇒ ngày 03/09 được cấp thêm 10 gói nữa (tổng 20)
  - Gói mở khi CHƯA có phiên check đơn nào: không có khe thật nên lấy khe giả "tới 15:40" (bây giờ + 120'), rồi chiếm cầu nối — 13:41:55 cú bấm "Chạy đã chọn" bị từ chối bằng `CauTuChoiViLatCatDangChay`
  - `_dsTkDaDung` rỗng (không phiên nào bị tạm dừng cho gói) ⇒ `TraHoSo` KHÔNG đặt lượt chạy lại ⇒ gói xong là nhịp sau (giãn cách 30') mở gói kế → **chuỗi gói flash chạy hết ngày, check đơn im lặng**
- **Đã xử tay lượt này**: 13:44:29 bấm "Đóng cửa sổ" huỷ gói (đúng lúc nghỉ giữa shop 1→2), 13:44:45 bấm "Chạy đã chọn" — check đơn chạy lại bình thường
- **Vì sao không sửa ngay**: user chỉ nhờ dựng lại app. Hướng đề nghị: (a) nhịp flash KHÔNG mở gói khi `dangChay.Count == 0` (không có phiên check đơn thì không có khe để mượn — khe giả là khe của một vòng chưa ai chạy); hoặc (b) gói mở trong ca đó phải tự đặt lượt chạy lại check đơn thay vì dựa vào `_dsTkDaDung`; (c) cân nhắc cho bộ đếm gói/tiến độ ngày sống qua lần khởi động lại (mâu thuẫn với luật "KHÔNG xuống DB" ở `ChotLuotFlash` — cần user quyết)

### P-20260903-3 · CHỐT 14:5x · [ĐANG SỬA → CODE XONG, chờ commit + chạy thật] — đã trả vòng chờ K*.7 về 240 nhịp + bỏ trần khung
- Plan `plans/2026-09-03-flash-du-khung-bo-tran-8.md`. Sửa: `CHO_DIALOG_TAO_NHIP=240` (đảo hồi quy f9e118d) + cửa chờ ô ngày đỏ `CHO_O_NGAY_DO_NHIP` ở K*.2 (không thêm `choLichLang`). Kiểm chứng độc lập: build 0 warning, suite 440/440, orders 2303/2303, phản biện không thấy lỗi CHẶN/NẶNG. CHƯA commit, CHƯA chạy thật (N8).

### P-20260903-4 · CHỐT 14:5x · [ĐANG SỬA → CODE XONG, chờ commit + chạy thật] — `trangChoKhung` quay vòng theo số trang thật
- `trangChoKhung(soKhungDaTao, soTrang)` = `(n % soTrang) + 1`; hàm thuần `soTrangTuNhan(nhanCacTrang)` đọc pager modal; bỏ trần 8 khung (JS `TRAN_VONG_KHUNG_KY_THUAT=24` chống vòng vô tận, C# `ThamSoFlashSale` bỏ `SoKhungToiDa`). Test ma trận 3 trang × 8 khung ⇒ 1,2,3,1,2,3,1,2. Cùng đợt P-20260903-3.

### P-20260903-5 · [MỞ] · NHỎ — Cảnh báo "pager không đọc được" bắn nhầm cho shop đúng 10 sp/1 trang
- **Thấy lúc**: phản biện đợt flash-đủ-khung (03/09)
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js` bước F (`demTruocLat.soDong >= SO_SP_MOI_TRANG` mà `nhanCacTrang` rỗng)
- **Bằng chứng**: shop có đúng 10 sp ⇒ EDS không render pager ⇒ `nhanCacTrang=[]`, `soDong=10` ⇒ đẩy cảnh báo dù `soTrang=1` hoàn toàn đúng. Chỉ nhiễu log, không sai số. Sửa `>` thì lại mất tín hiệu ca "nhiều trang mà pager hỏng" (trang 1 luôn hiện đúng 10 dòng dù shop nhiều trang) ⇒ `soDong` vốn không phân biệt được hai ca
- **Vì sao không sửa ngay**: đổi hành vi cảnh báo, không có cách sửa hiển nhiên; để user quyết có bỏ hẳn cảnh báo dựa-soDong hay không

### P-20260903-6 · [MỞ] · NHỎ (NGHI NGỜ) — `soTrangTuNhan` lấy MAX số nguyên có thể vỡ nếu Shopee đổi markup pager
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js` `soTrangTuNhan`
- **Bằng chứng**: `soTrangTuNhan(["10","20","30"]) → 30`. Nếu `li.eds-pager__page` từng chứa nhãn số KHÔNG phải số trang (vd bộ chọn kích thước trang), `soTrang` sai ⇒ quay vòng lệch, tạo chương trình trên trang không mong muốn (âm thầm). CHƯA dựng được ca thật — EDS hiện chỉ nhét số-trang + "..." vào selector đó, page-size là component riêng
- **Vì sao không sửa ngay**: là NGHI NGỜ, chưa phải lỗi; điểm gãy im lặng nếu Shopee đổi markup — theo dõi

### P-20260903-3 · [ĐÓNG (a77b3d0, chạy thật 16:57 03/09)] — K2.2 xanh trên Shopee thật sau khi trả vòng chờ 240 nhịp
- Gói auto 16:53:09 (khe nghỉ sau vòng check đơn 1, bản a77b3d0 build vào bin thật): Alina K1.7 tốn 2'10" → K2.2 `ok` lúc 16:57:27 (3 ngày trước: "0 ô đỏ" 9/9 lượt). Bằng chứng đủ để đóng; số khung cuối/quay vòng trang ghi ở plan khi gói xong.

### P-20260903-4 · [ĐÓNG (a77b3d0)] — `trangChoKhung` quay vòng theo số trang thật, `soTrangTuNhan` đọc pager
- Chạy thật 16:56:29: "trang 1/4" — pager đọc được 4 trang thật của Alina. Quay vòng (khung 5 → trang 1/4) sẽ hiện trong gói 16:53 nếu Shopee còn ≥5 khung; không thì test Jint 8 khung × 3 trang ⇒ 1,2,3,1,2,3,1,2 là lưới.

### P-20260903-4 · BỔ SUNG 17:11 — quay vòng trang chạy thật: khung 5 của Alina lấy trang 1/4 (sau 1/4→2/4→3/4→4/4). ĐÓNG chắc.

### P-20260902-2 · [ĐÓNG (giải thích bởi P-20260903-3)] — không có chuyện "Shopee mở thêm khung trong ngày"
- 03/09: Alina qua 3 lượt ghé (01:08, 13:41, 14:39) mỗi lượt đúng 1 khung rồi K2.2 "0 ô đỏ"; lượt 16:53 bản a77b3d0 lấy tiếp 5 khung liền cho tới kín 8/8 (K6.2: lịch 12 ô đỏ, ngày 4 không đỏ = kín thật). Khung vốn còn nguyên, chỉ là lỗi K2 (hồi quy f9e118d) chặn mỗi lượt ở khung 1 nên trông như "mở dần". Lọc shop-đã-xong trong ngày vì thế đúng: shop xong = đã lấy hết khung trong một lượt.

### P-20260903-7 · [MỞ] · NHỎ — Câu tổng kết gói nói sai lý do dừng: "DỪNG vì hết khung tự động (23:00)" trong khi thật ra là tới hạn bắt đầu shop mới của GÓI (cuối khe − 45')
- **Thấy lúc**: 18:09:18 03/09, gói 16:53 dừng sau Piko với "còn 8 shop chưa chạy"
- **Ở đâu**: câu tổng kết flash (`CauTongKetKm`/nhánh hết-hạn) — in `GioDongKhungFlashSale` (23:00) thay vì hạn thật của gói (18:07 = khe 18:52 − 45')
- **Bằng chứng**: log 18:09:18 "DỪNG vì hết khung tự động (23:00) — còn 8 shop chưa chạy" lúc mới 18:09; dòng MỞ GÓI 16:53:09 đã ghi rõ "không bắt đầu shop mới sau 18:07"
- **Vì sao không sửa ngay**: chỉ là lời log, hành vi đúng; ngoài phạm vi đợt vừa đóng

### P-20260903-1 · CẬP NHẬT 22:4x · vẫn cắn trên bản mới a77b3d0 — 2 gói/6 gói tối nay chết, và tìm ra vì sao gói mở đúng vào lúc sắp bị đè
- **Hai lần tối nay** (log 03/09): 18:50:09 MỞ GÓI 3 → 18:52:59 "Hết biên an — chạy lại check đơn" → 18:53:01 `HttpListenerException 47821` → Brave của flash bị "Dọn hồ sơ… đóng 10 cửa sổ" → 18:57:34 Delica HỎNG → 18:59:49 dừng lượt. Lặp y hệt: 21:25:09 MỞ GÓI 6 → 22:01:44 chạy lại check đơn → conflict → 22:07:21 Sully HỎNG → 22:09:36 dừng lượt. Cả vòng check đơn 22:01 cũng hỏng theo ("Vòng cầu nối chưa trọn", phải chờ tới 22:17).
- **Cơ chế đầy đủ (mảnh còn thiếu so với ghi nhận 14:xx)**: sau khi một gói xong, app "HOÃN chạy lại check đơn tới <cuối khe>" ⇒ lúc đó KHÔNG có phiên nào ⇒ nhịp kế coi `dangChay.Count == 0` là khe giả định trọn 120' (`AccountsViewModel.Phien.cs:~866`) và MỞ GÓI MỚI, **bỏ qua mốc hoãn `MocChayLaiCheckDonSauFlash` chỉ còn 2'–36' nữa** (18:50:09 vs hoãn 18:52 · 21:25:09 vs hoãn 22:01). Gói mới tất yếu chạy đè qua mốc hoãn ⇒ `ChayLaiCheckDonSauKhiChoAsync` (`:1612`) nổ giữa gói ⇒ giành cổng + đóng Brave.
- **Đề nghị sửa (2 chỗ, cả hai đều cần)**: (1) khe giả định khi không có phiên = `min(bayGio + interval, MocChayLaiCheckDonSauFlash)` — còn < 75' tới mốc hoãn thì từ chối mở gói; (2) `ChayLaiCheckDonSauKhiChoAsync` kiểm `_dangChayFlashTuDong` ngay trước `ChayLaiPhienCheckDon` — đang có gói thì hoãn tiếp tới khi gói xong thay vì mở phiên. Hạng giữ NẶNG: nay mỗi shop chạy dài hơn (8 khung ≈ 27') nên xác suất bị đè tăng.

### P-20260903-3 · XÁC NHẬN BẰNG MẮT 22:5x 03/09 — user xem Seller Centre: Alina đủ 8 khung ngày 04/09, khung cuối 21:00 04/09 → 00:00 05/09. Khớp log (3 lượt cũ + 5 lượt 16:53) và khớp K6.2 "ngày 4 không còn đỏ" = kín thật.

### P-20260903-2 · XÁC MINH 22:5x 03/09 · [MỞ → hạ hạng NHỎ] — chương trình THẬT có đủ 10 sp, 5% cho mọi sp (user mở xem Alina). "0 sản phẩm" trong log là PHÉP ĐỌC nói dối, không phải tạo rỗng
- Còn lại chỉ là lỗi hiển thị: `soTickKhungNay = dem.soDaTick` đọc DOM `checked` ra 0 (cùng họ P-20260830-5) ⇒ câu "đã TẠO + KÍCH HOẠT n khung (trang k/N, 0 sản phẩm)" và "đã tạo chương trình cho 0 sản phẩm" sai số. Sửa khi tiện: đếm bằng `bangPhanLoai.soO`/số dòng đã tick theo footer Shopee vẽ, hoặc bỏ con số khỏi câu. Không ảnh hưởng nghiệp vụ.

### P-20260903-8 · [MỞ] · VỪA — Lệnh "✖ Dừng" từ Hub chỉ dừng PHIÊN CHECK ĐƠN, không dừng lượt KM/Combo/Flash đang chạy và không tắt nhịp tự động
- **Thấy lúc**: trả lời câu hỏi user "nút Dừng từ hub có dừng KM/combo/flash không" (23:0x 03/09)
- **Ở đâu**: `suite/Shopee.Suite/Infrastructure/OrdersModuleHost.Mirror.cs:237` (`OrdersCommandActions.Stop` → chỉ `services.Sessions.Stop(acc.Id)`); so với ribbon `StopAllAsync` (`AccountsViewModel.Phien.cs:~1750`: `_nguoiDungDungTay = true` + huỷ lượt hoãn + `TryKillPoc()` cancel `_bridgeCts`)
- **Bằng chứng**: đường Hub không gọi `TryKillPoc`/`_bridgeCts.Cancel`, không đặt `_nguoiDungDungTay`, không huỷ lượt hoãn ⇒ (1) gói flash đang chạy vẫn chạy tiếp; (2) hết phiên ⇒ nhịp coi là khe giả định ⇒ có thể MỞ GÓI flash mới trong ≤1' nếu `DenGioGoiFlash` cho (đúng mẫu 14:38:18 "Đang dừng phiên" → cùng giây "MỞ GÓI 2/10"); (3) khi gói xong, `TraHoSo` với `_nguoiDungDungTay=false` sẽ tự chạy lại check đơn — ngược ý "Dừng" của người bấm trên Hub. Cả ribbon "Dừng đã chọn/tất cả" cũng KHÔNG tắt nhịp tự động — chỉ ô "Flash Sale — chạy tự động" (`flash_bat`) mới tắt.
- **Vì sao không sửa ngay**: câu hỏi khảo sát; cần user quyết ngữ nghĩa "Dừng từ Hub" (chỉ check đơn như hiện tại, hay = "Dừng tất cả" như ribbon)

### P-20260903-8 · BỔ SUNG 23:2x · [MỞ → đã có plan `plans/2026-09-03-hub-dieu-khien-km-combo-flash-uu-tien-flash.md`, thi công sau đợt check-đơn-không-đè-flash]
- Thêm phát hiện: lệnh Hub `run` gọi thẳng `services.Sessions.Start(acc.Id)` (`OrdersModuleHost.Mirror.cs:~226`) ⇒ **đi vòng qua** cửa từ chối `CauTuChoiViLatCatDangChay` của app ⇒ từ Hub có thể mở check đơn ĐÈ lên gói flash đang chạy (đúng cổng 47821, cùng họ P-20260903-1). Lệnh `stop` còn được chính Hub tự phát để cắt check đơn máy khác khi xin khung xuyên máy (`HubDatabase.KmKhung.cs:76`) ⇒ KHÔNG đổi nghĩa `stop`, thêm `stop-all` + `run-km/run-combo/run-flash`, mọi lệnh đi qua MỘT hook VM có luật ưu tiên flash (user chốt 03/09: flash đang chạy thì không flow nào khác được chạy).

### P-20260904-1 · [MỞ] · NHỎ — Hai bài test orders flaky theo tải máy (đỏ ngẫu nhiên khi chạy trọn bộ, xanh khi chạy riêng)
- **Thấy lúc**: opus-dev thi công đợt check-đơn-không-đè-flash (đêm 03/09), 3 lượt chạy trọn 2331–2332 bài ⇒ 2 lần đỏ ở hai bài KHÁC nhau, cả hai xanh 8/8 khi chạy riêng
- **Ở đâu**: `orders/XuLyDonShopee.Tests/BridgeTestRig.cs:183` (`CongTrong` bind cổng 0 rồi NHẢ rồi mới dùng lại — TOCTOU giữa các rig song song) · `orders/XuLyDonShopee.Tests/CauNoiRotGiuaChangTests.cs:69` (`Assert.True(elapsed < 5s)` cho hạn 200ms — cùng họ mục cuối P-20260901-6)
- **Bằng chứng**: `ComboVongRigTests.CaB_ShopHong_GhiHONG_DiTiepShopKe_VaVanLaLenhChayCombo`, `CauNoiRotGiuaChangTests.RutNganHan_KhongBaoGioNOI_ChangVonNganGiuHanGoc`
- **Vì sao không sửa ngay**: ngoài phạm vi đợt; đề nghị: rig giữ socket đã bind và trao thẳng cho server thay vì nhả rồi bind lại

### P-20260904-2 · [MỞ] · NHỎ — Câu log nhánh nhường "DỪNG sau shop vừa xong" sai chữ khi cờ bật từ trước shop đầu (i = 0)
- **Ở đâu**: `orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.cs:~1240`
- **Bằng chứng**: chỉ là lời log; thực tế không dựng nổi vì cờ được reset ngay trước mỗi gói. Sửa khi tiện cùng câu chữ khác.

### P-20260904-3 · [MỞ] · NHỎ — Cặp mặc định flash 5%/10 SP nay nằm ở 3 nơi độc lập (record `KmConfig`, `DEFAULT` SQL client+server, `const` trong DTO); chỉ 2 nơi có test đối chiếu
- **Thấy lúc**: nghiệm thu đợt tham-số-flash (đêm 03/09)
- **Ở đâu**: `suite/Shopee.Core/Coordination/HubDtos.cs:507` (const) · `orders/XuLyDonShopee.Core/Data/Database.cs:308-309` (DEFAULT trong chuỗi SQL — không test nào so với hằng) · `server/…/HubDatabase.KmProfiles.cs:72-73`
- **Bằng chứng**: grep ra 5 chỗ ghi số 5/10 rời nhau; test `Flash_HangMacDinh_KhopSoDangChayThat` chỉ khoá const DTO ↔ record
- **Vì sao không sửa ngay**: ngoài phạm vi; đề nghị: SQL DEFAULT sinh từ hằng (nội suy chuỗi) hoặc thêm test đọc `PRAGMA table_info` so với hằng

### P-20260904-4 · [MỞ] · NHỎ — 4 worktree cũ `.claude/worktrees/*` treo ở commit `91f00ec`, rác phiên trước
- **Bằng chứng**: `git worktree list` — `cool-liskov-1fc6ed`, `objective-keller-2530ca`, `sleepy-tu-3dda83`, `youthful-ishizaka-089dca`
- **Vì sao không dọn ngay**: có thể là của phiên khác đang mở; user quyết rồi `git worktree remove` + `prune`

### P-20260904-5 · [MỞ] · NHỎ — `dienVaLuuKichHoat` / `thanBuocTaiChe` đọc tham số `tp` (phanTramGiam, soLuongThamGia) qua CLOSURE, không có ràng buộc tĩnh
- **Thấy lúc**: nghiệm thu đợt tham-số-flash (đêm 03/09)
- **Ở đâu**: `extensions/shopee-orders/flow-flashsale.js:~3583` (helper khai trong thân `chayFlashSaleChoTabDangMo`, đọc `tp` của scope ngoài)
- **Bằng chứng**: ai move hai hàm này ra ngoài scope là `tp` thành `undefined` lúc chạy; test neo nguồn hiện chỉ đếm chỗ dùng `tp.*`, không bắt được ca move. Biện pháp duy nhất đang giữ là comment "ĐỌC `tp` QUA CLOSURE"
- **Vì sao không sửa ngay**: ngoài phạm vi; đề nghị khi tiện: truyền `tp` làm tham số tường minh cho hai hàm

### P-20260904-6 · [MỞ] · VỪA — `_dsTkDangHoanChayLai` (HashSet) bị Add/Remove/ToList/Clear từ thread lượt hoãn lẫn UI mà không khoá — cùng lớp đua với ca vừa vá cho mốc hoãn
- **Thấy lúc**: opus-dev lượt sửa 2 đợt check-đơn-không-đè-flash (đêm 03–04/09)
- **Ở đâu**: `orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.Phien.cs` (`TraHoSo` `.Add(id)` rồi phóng task fire-and-forget; task `.Remove(accountId)` trên continuation thread-pool; `HuyLuotHoanChayLaiCheckDon` `.ToList()` + `.Clear()`)
- **Bằng chứng**: duyệt `ToList()` trong lúc thread khác `Remove` ⇒ `InvalidOperationException` (HashSet không thread-safe); đợt này đã phải thêm `lock` cho `_mocHoanChayLaiDangCho` vì cùng kiểu truy cập
- **Vì sao không sửa ngay**: ngoài phạm vi; đề nghị: cùng một `lock` cho cả hai cấu trúc (hoặc gom về một dictionary duy nhất)

### P-20260904-7 · [MỞ] · NHỎ — Vòng nhường QUÁ TRẦN (90') xoá mốc nhưng cố ý không hạ `_nhuongChoCheckDon` ⇒ gói đang chạy vẫn dừng thêm một shop cho một lượt check đơn đã bị bỏ
- **Ở đâu**: `AccountsViewModel.Phien.cs` nhánh `return false` của `DaNhuongXongChoGoiFlashAsync`
- **Bằng chứng**: cờ chỉ tắt khi lượt/gói KẾ reset; hậu quả: mất một shop của gói đang chạy, câu log nói lý do không còn đúng. Hiếm (chỉ khi một lượt giữ cầu nối > 90')
- **Vì sao không sửa ngay**: chủ ý của opus-dev để không mở khe cho gói vừa nhường lấy shop mới; cần user quyết ngữ nghĩa

### P-20260904-8 · [MỞ] · VỪA — `KmVongSauTests.CauHinhHubSauKhoiDong_ThiNhipVanBackfillChuTri_VaChiMotLan` đỏ 1/10 lần khi chạy cả bộ lúc máy tải, xanh khi chạy riêng
- **Thấy lúc**: nghiệm thu lượt 2 đợt check-đơn-không-đè-flash (01:3x 04/09), chạy song song với bộ orders
- **Ở đâu**: `suite/Shopee.Suite.Tests/KmVongSauTests.cs:121` — bài dùng static `OrdersModuleHost.WireKmSync` + latch bền trong bảng `settings` (trạng thái dùng chung giữa các class chạy song song)
- **Bằng chứng**: lần chạy nguội đầu `Failed: 1, Passed: 69/70`; 9 lần sau `70/70`; HEAD gốc `68/68`; file KHÔNG nằm trong diff đợt. Chưa loại trừ dứt điểm việc 2 bài mới cùng assembly làm lệch thứ tự đủ để kích flake
- **Vì sao không sửa ngay**: ngoài phạm vi; đề nghị: cô lập latch/static theo test (hoặc `[Collection]` tuần tự cho các bài đụng `WireKmSync`)

### P-20260903-1 · CẬP NHẬT 02:0x 04/09 · [ĐANG SỬA → CODE XONG, đã deploy hub, app đang mở lại để đo thật] — 3 lượt sửa, bất biến cuối: mỗi lượt hoãn có danh tính, id + mốc sống tới lối ra thật, chỉ chủ lượt được dọn
- Plan `plans/2026-09-03-check-don-khong-de-flash-va-tham-so-flash-tu-app.md` mục "Diễn tiến". Kiểm chứng: build 0 warning, orders 2341/2341, suite 457, Suite.Tests 71, server 207; 5 bài test hành vi cho vòng đời lượt hoãn, đều đã thử phá.

### P-20260904-9 · [MỞ] · NHỎ — Reset cờ nhường đặt TRƯỚC cửa `_bridgeRunning` của `ChayLatCatAsync` ⇒ một cú bấm KM/Combo/Flash bị TỪ CHỐI (vì lát cắt khác đang chạy) vẫn hạ cờ của gói đang nhường
- **Thấy lúc**: phản biện lượt 2 (04/09), phiên chính chưa sửa ở lượt 3 (2 test neo nguồn 4 chỗ reset cần viết lại)
- **Ở đâu**: `AccountsViewModel.Phien.cs` — `ChayKmAsync`/`ChayComboAsync`/`ChayFlashSaleTayAsync`/nhịp flash đặt `_nhuongChoCheckDon = false` rồi mới vào `ChayLatCatAsync` (cửa `_bridgeRunning` bail)
- **Bằng chứng**: lượt hoãn đang nhường cho gói G; user bấm "KM của Shop" → cờ hạ → từ chối "Đang … rồi" → G không thấy cờ tới nhịp nhường kế (≤10s, F1 vòng 2 đặt lại). Thiệt hại tối đa: G lấy thêm MỘT shop mỗi cú bấm rơi đúng ranh giới
- **Vì sao không sửa ngay**: NHỎ, có lưới F1; sửa đúng là dời reset vào trong `ChayLatCatAsync` NGAY SAU cửa `_bridgeRunning` và viết lại 2 test neo nguồn

### P-20260904-10 · [MỞ] · NHỎ — `StopAllAsync` đặt `_nguoiDungDungTay = true` rồi bị chính `TraHoSo` (gọi từ `DongCuaSoXemVaBao` bên trong nó) hạ về false trước cả `await Sessions.StopAllAsync()`
- **Thấy lúc**: opus-dev đợt Hub-điều-khiển (đêm 04/09)
- **Ở đâu**: `AccountsViewModel.Phien.cs` `StopAllAsync` (~:2172) và `TraHoSo` (~:1676, dòng `_nguoiDungDungTay = false;`)
- **Bằng chứng**: cờ chỉ sống đúng một tick; hiện vô hại vì lượt `TraHoSo` thứ hai (từ `finally` của lát cắt bị cancel) thấy `_dsTkDaDung` đã rỗng — may chứ không phải thiết kế. Phản biện đợt này đang soi ca "check đơn tự chạy lại sau stop-all"
- **Vì sao không sửa ngay**: chờ kết luận phản biện; nếu có ca thật thì sửa trong đợt

### P-20260904-11 · [MỞ] · NHỎ — `NhipLichComboAsync` không có cửa `_dangChayFlashTuDong` (chỉ Combo/KM/`_bridgeRunning`); luật ưu tiên flash đang dựa vào THỨ TỰ gọi nhịp chứ không vào một cửa tường minh
- **Ở đâu**: `AccountsViewModel.Phien.cs:~1194`
- **Vì sao không sửa ngay**: với thứ tự Flash → KM → Combo và `_bridgeRunning` thì không giẫm nhau; ghi để khi ai đảo thứ tự nhịp không mất luật

### P-20260904-12 · [ĐÓNG (454f1bd)] · VỪA→NẶNG-B — Hub không biết máy đang chạy KM/Combo/Flash (gương chỉ có `SessionState` check đơn) ⇒ 3 nút ▶ KM/Combo/Flash luôn sáng, người vận hành chỉ biết bị từ chối sau ack (~12s)
- **Ở đâu**: `suite/Shopee.Suite/Infrastructure/OrdersModuleHost.Mirror.cs:~151` (`MirrorSessionState`), `OrdersMirrorAccount` không có trường lát cắt đang chạy
- **Vì sao không sửa ngay**: plan đợt này cố ý để "mở rộng mirror là việc khác"; đề nghị đợt sau: gương thêm `LatCatDangChay` (tên việc) để hub khoá nút + hiện trạng thái

### P-20260904-13 · [MỞ] · NHỎ — Không có hạ tầng test render Razor (bUnit) ⇒ nút/tooltip ở `DispatchOrdersTab.razor` và `Dispatch.razor.cs OnOrdersStop` chỉ kiểm được bằng compile + đọc
- **Ở đâu**: `server/Shopee.Hub.Web.Tests/Shopee.Hub.Web.Tests.csproj` (không có PackageReference bUnit)
- **Vì sao không sửa ngay**: thêm bUnit là quyết định hạ tầng, cần user

### P-20260904-14 · [MỞ] · NHỎ — Bài test `stop-all` (`LenhTuHubUuTienFlashTests.cs:174`) không khoá trực tiếp `_nguoiDungDungTay`/`TryKillPoc` như plan §3 bước 6 liệt kê, chỉ suy gián tiếp qua câu log
- **Vì sao không sửa ngay**: nghiệm thu đợt Hub-điều-khiển; N4 vẫn ĐẠT qua đường gián tiếp; đề nghị thêm assert cờ dừng tay + cầu nối bị giết khi tiện

### P-20260904-15 · [MỞ] · NHỎ — Bảng nhãn hành động hub có HAI bản chép tay: `AccountsViewModel.Phien.cs NhanLenhTuHub` và `server/…/DispatchViewLogic.cs:96`
- **Bằng chứng**: có test `NhanLenhTuHub_KhopNhanHienTrenHub` khớp nên chưa trôi, nhưng thêm hành động thứ 7 phải nhớ sửa hai chỗ
- **Vì sao không sửa ngay**: khác assembly (orders App không ref server); gom về một nguồn là việc riêng

### P-20260904-16 · [MỞ] · NẶNG — Brave cầu nối bị THU NHỎ (minimized) ⇒ Chromium bóp nghẹt mở tab ⇒ MỌI shop "chờ 30s chưa thấy tab shop mở", cả gói hỏng câm; un-minimize là hết
- **Thấy lúc**: đêm 04/09 — tôi foreground app lúc 02:04 (đo N10), Brave cầu nối rơi xuống minimized; shop 2→10 (Shop9x…Cicily) HỎNG "chờ 30s chưa thấy tab shop mở" suốt 40'; `ShowWindow(brave, SW_RESTORE)` lúc 02:43 ⇒ Bizly (shop 11) mở LẠI ĐƯỢC ngay (K0.1/K1.1 ok). Nguyên nhân xác định: cửa sổ Brave minimized, không phải lỗi extension/selector
- **Ở đâu**: hạ tầng cầu nối — Brave mở bởi `OrdersBridgeLauncher`/`BraveLaunchArgs`; SW mở tab chi tiết shop khi cửa sổ nền/minimized bị Chromium throttle
- **Bằng chứng**: 02:00 Alina (Brave còn hiện) xong trọn; 02:04:57→02:43:35 chín shop liên tiếp cùng lỗi "chờ 30s" với SW chỉ thấy `/portal/shop`; 02:46:46 Bizly xong ngay sau un-minimize
- **Vì sao NẶNG**: bất kỳ cái gì đẩy Brave xuống minimized giữa lượt auto (user đưa cửa sổ khác lên, app foreground, OS) là CẢ GÓI hỏng câm — và log chỉ nói "chờ 30s", không nói "vì minimized". Đề nghị: (a) mở tab bằng `chrome.tabs.create({active:true})` / focus tab qua CDP thay vì phụ thuộc window hiện; (b) launcher giữ Brave ở trạng thái không-minimized (hoặc off-screen nhưng KHÔNG iconic); (c) khi "chờ 30s chưa thấy tab" thì thử un-minimize + báo đúng nghi phạm
- **Bài học thao tác (đã vào memory)**: TUYỆT ĐỐI không ShowWindow/foreground/click app khi lát cắt cầu nối đang chạy; đọc UI bằng UIA pattern qua HWND không đổi focus

### P-20260904-17 · [MỞ] · VỪA — Cửa từ chối mở phiên của app (`DaTuChoiViLatCatDangChay`) và cửa mới `DangChayFlashHoacCauNoi` KHÔNG kiểm `CuaSoXemDangMo` ⇒ nút ▶ Chạy (app lẫn hub) mở phiên đè lên một cửa sổ "Mở list shop" còn để lại (hồ sơ Brave đang mượn)
- **Thấy lúc**: phản biện đợt Hub-điều-khiển (04/09) — lỗi có TỪ TRƯỚC đợt này
- **Ở đâu**: `AccountsViewModel.Phien.cs:~2092` và `:~766`; chỉ `NhipLichFlashAsync:~996` có cửa `CuaSoXemDangMo` riêng (vì `_bridgeRunning` "KHÔNG bắt được ca này"), hai đường mở phiên kia thì chưa
- **Vì sao không sửa ngay**: ngoài phạm vi đợt; đề nghị thêm cửa `CuaSoXemDangMo` cho cả hai đường mở phiên

### P-20260904-18 · [ĐÓNG (8c2c71f)] · CHẶN — Đợt Hub-điều-khiển-KM/Combo/Flash: phản biện chặn 3 NẶNG, chưa commit → user chốt per-tài-khoản, sửa 3 lượt, commit 8c2c71f
- Chi tiết + hướng sửa: `plans/2026-09-03-hub-dieu-khien-km-combo-flash-uu-tien-flash.md` mục "Báo cáo thực thi + PHẢN BIỆN". Cần user chốt: (1) dừng-từ-hub per-tài-khoản hay per-máy; (2) trả-khung-xuyên-máy có được cắt gói flash không. Bốn phát hiện còn lại (hạn KM/Combo, TraHoSo nuốt lượt hub, đồng hồ nhịp, timeout poll) có hướng sửa rõ.

### P-20260904-19 · [MỞ] · NHỎ (NGHI NGỜ) — GSheet trả HTTP 404 một lần lúc 04:21:25 04/09 giữa vòng check đơn trả hàng
- **Thấy lúc**: rà log watcher N10 sau khi đóng đợt (04:30 04/09) — ngoài phạm vi mọi việc đêm nay
- **Bằng chứng**: `GSheet: lỗi — System.InvalidOperationException: trả HTTP 404: <!DOCTYPE html>…`; các vòng sau 04:23 không thấy lỗi GSheet lặp lại ⇒ có thể one-off (rate-limit/redirect tạm), nhưng 404 trả HTML là dấu hiệu URL/endpoint sai hoặc sheet bị đổi quyền
- **Vì sao không sửa ngay**: dịch vụ ngoài, một lần, không phải code đợt này; theo dõi — tái diễn thì kiểm cấu hình GSheet (sheet id/quyền) của tài khoản

### P-20260904-20 · [MỞ] · NHỎ — Bàn thử `Ban.DangChayFlash()/DangChayLatCatKhac()` không truyền chủ lát cắt ⇒ `TaiKhoanLatCatDangChay` luôn null trong mọi bài cũ của lớp
- **Thấy lúc**: nghiệm thu lượt 2 đợt Hub-điều-khiển (04/09)
- **Ở đâu**: `orders/XuLyDonShopee.Tests/LenhTuHubUuTienFlashTests.cs` (helper `DangChayFlash`, `DangChayLatCatKhac`)
- **Bằng chứng**: helper gọi `DatTenLatCatChoTest(ten)` bỏ tham số `taiKhoan`; các bài mới lượt 3 truyền tay `ban.Id` + `giuCauNoi: true` nên không dựa vào helper
- **Vì sao không sửa ngay**: đổi helper kéo theo soát lại ~10 bài đang xanh; làm khi tiện

### P-20260904-21 · [MỞ] · NHỎ — `NhipLichKmAsync`/`NhipLichComboAsync` không có cửa `CuaSoXemDangMo` như `NhipLichFlashAsync` ⇒ vòng KM 2h sáng vẫn `DongCuaSoCuLai()` giết cửa sổ "Mở list shop" người dùng để lại
- **Thấy lúc**: phản biện lượt 2 đợt Hub-điều-khiển (04/09) — ngoài phạm vi
- **Ở đâu**: `orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.Phien.cs` đầu `NhipLichKmAsync` và `NhipLichComboAsync` (so với cửa riêng trong `NhipLichFlashAsync`)
- **Bằng chứng**: ba nhịp cùng dùng một hồ sơ Brave nhưng chỉ nhịp flash kiểm cửa sổ xem; cùng họ với P-20260904-17
- **Vì sao không sửa ngay**: ngoài phạm vi; gộp với P-20260904-17 khi per-acc hoá ở đợt đa làn (đợt 2)

### P-20260904-22 · [ĐÓNG (8c2c71f)] · VỪA — `StopSelected` bật cờ dừng-tay TOÀN MÁY khi tập tick giao `_dsTkDaDung` ⇒ "Dừng đã chọn" B cũng chặn lượt chạy lại của A cùng lượt mượn
- **Thấy lúc**: phản biện lượt 2 đợt Hub-điều-khiển (04/09) — ngoài phạm vi, nhưng cùng biến với NẶNG-A
- **Ở đâu**: `AccountsViewModel.Phien.cs` `StopSelected` + `TraHoSo`
- **Bằng chứng / cách đóng**: `_nguoiDungDungTay` (bool) → `HashSet<long> _dsTkNguoiDungDungTay`; `StopSelected` `UnionWith(ids)`; `TraHoSo` lọc theo từng id. Hai bài cũ `StopSelected_TickTaiKhoanKhac_*` / `_TickDungTaiKhoanDangMuon_*` vẫn xanh

### P-20260904-17 · BỔ SUNG 18:0x 04/09 · [MỞ] — đợt gương lát cắt làm lỗ này thành lời hứa hụt trên Hub
- **Thấy lúc**: phản biện `plans/2026-09-04-guong-mang-lat-cat-dang-chay.md` (VỪA-1)
- **Bổ sung**: `ChayLatCatAsync` `finally` hạ `_bridgeRunning` + xoá `LatCat` rồi kích gương, trong khi "Mở list shop" cố ý để cửa sổ + hồ sơ Brave (`dongCuaSoKhiXong: false`). Hub vừa học được `LatCat` thì ngay lập tức thấy null ⇒ ba nút ▶ KM/Combo/Flash sáng lại dù máy còn bận thật. `LyDoTuChoiLenhVongTuHub` (`Phien.cs:2249`) chỉ hỏi `_bridgeRunning`. **Cần user chốt** có nhét `CuaSoXemDangMo` vào hook gương / cửa từ chối hub không. Không sửa trong đợt gương (plan không làm cửa sổ xem).

### P-20260904-23 · [MỞ] · VỪA — lượt đẩy gương HỎNG xoá cờ bẩn + đóng mốc ⇒ tín hiệu lát cắt trễ đúng 60s (nhịp nền)
- **Thấy lúc**: phản biện đợt gương lát cắt 04/09
- **Ở đâu**: `suite/Shopee.Suite/Infrastructure/OrdersModuleHost.Mirror.cs:110-121` (`_mirrorDirty = false` trước `await`; `catch` không bật lại; `finally` luôn ghi `_mirrorLastPush`)
- **Bằng chứng**: flash mở lúc máy không có phiên ⇒ không có `Sessions.Changed` cứu. Tunnel timeout một lần ⇒ hub thấy rảnh tới nhịp nền 60s. Xmldoc sẵn có "trễ tối đa 60s" / "hub offline không gọi mạng mỗi 3s" — đây là backoff CỐ Ý của worker, không phải mất dữ liệu (lượt idle 60s vẫn đẩy đủ LatCat).
- **Vì sao không sửa ngay**: bật lại `_mirrorDirty` trong `catch` sẽ đẩy mỗi 3s khi hub chết, ngược thiết kế. Đổi backoff là việc riêng; không chặn đợt này (hội tụ trong 60s).

### P-20260904-24 · [MỞ] · NHỎ — không bài nào đo roundtrip HTTP/JSON field `latCat`
- **Thấy lúc**: phản biện đợt gương lát cắt 04/09
- **Ở đâu**: `HubOrdersLatCatTests` gọi thẳng `db.UpsertOrdersAccounts`; `GuongLatCatQuaHookTests` dựng DTO in-process
- **Bằng chứng**: DTO là file LINK dùng chung + `JsonSerializerDefaults.Web` nên bind camelCase hiện đúng; nếu sau này tách DTO / thêm `JsonPropertyName` lệch thì không test nào đỏ
- **Vì sao không sửa ngay**: không phải lỗi hiện tại; thêm bài serialize/deserialize khi tiện

### P-20260904-25 · [MỞ] · VỪA — bấm ▶ Chạy ở dòng tài khoản KHÁC vẫn ép lát cắt đang chạy nhường chỗ; Hub chỉ cảnh báo bằng tooltip
- **Thấy lúc**: nghiệm thu đợt gương lát cắt 04/09 (`CanhBaoChayDeNhuong` làm dôi so với plan)
- **Ở đâu**: `server/Shopee.Hub.Web/Components/DispatchViewLogic.cs:167`, gắn tooltip `DispatchOrdersTab.razor:389`
- **Bằng chứng**: xmldoc tự nêu "Không chặn nút (đổi thành chặn là quyết định khác, cần user chốt)". `LenhHubChayCheckDon` vẫn bật cờ nhường.
- **Vì sao không sửa ngay**: plan cố ý không chặn; **cần user chốt** có đổi ▶ Chạy của B thành blocked khi A đang giữ lát cắt trên cùng máy không.

### P-20260904-26 · [MỞ] · NHỎ — `HubOrdersLatCatTests.Dispose` không `SqliteConnection.ClearPool` trước khi xoá thư mục temp
- **Thấy lúc**: nghiệm thu đợt gương lát cắt 04/09
- **Ở đâu**: `server/Shopee.Hub.Web.Tests/HubOrdersLatCatTests.cs:167`
- **Bằng chứng**: so với `GuongLatCatQuaHookTests.Dispose` có `ClearPool`; trên Windows `hub.db` có thể còn bị giữ, thư mục `hub-latcat-test-*` tích `%TEMP%`; `catch` nuốt nên test không đỏ
- **Vì sao không sửa ngay**: không làm fail test; dọn khuôn khi tiện

### P-20260905-1 · [MỞ] · NHẸ — Tick ô Chuẩn bị hàng dính theo phiên, không theo ngày lọc
- **Thấy lúc**: phản biện `plans/2026-09-05-tick-theo-cot-action.md`
- **Ở đâu**: `orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.KetQua.cs` (`ApplyShopCheckFlags` / `_shopDaCheck`)
- **Bằng chứng**: `_shopDaCheck` không theo ngày; đổi ô ngày hoặc sang ngày mới thì ✓ vẫn đứng cạnh số của ngày khác. Trước đây ✓ ở cột tiến độ trung tính; nay nằm trong ô "Chuẩn bị hàng".
- **Vì sao không sửa ngay**: hành vi session có từ trước; plan không persist tick check đơn. Cần user chốt nếu muốn khóa tick theo ngày lọc.

### P-20260905-2 · [MỞ] · NHẸ — Gỡ `RaiseShopCheckChanged` khỏi vòng chương trình cũng gỡ luôn `RefreshHubCountsAsync` mỗi shop xong
- **Thấy lúc**: phản biện tick theo cột
- **Ở đâu**: `AccountsViewModel.KetQua.cs:757-762` (nhánh `!checking` của `OnShopCheckChanged`); caller cũ `GhiTienDoChuongTrinh`
- **Bằng chứng**: vòng KM/Combo/Flash không còn hỏi hub sau mỗi shop. Đầu vòng `OnShopListChanged` vẫn hỏi một lần. Tác động nhỏ khi `xinKhungXuyenMay` chặn check đơn máy khác.
- **Vì sao không sửa ngay**: không thuộc tiêu chí plan; hỏi hub giữa vòng chương trình gần như không đổi số.

### P-20260905-3 · [MỞ] · NHẸ — Tick KM/Combo = "đã có dòng DB hôm nay", không phải "xong trong lượt đang chạy"
- **Thấy lúc**: phản biện tick theo cột
- **Ở đâu**: `ShopPrepareRow.ShowTickKm` / `ShowTickCombo`
- **Bằng chứng**: chạy lại KM trong cùng ngày thì shop đã ghi DB tick sẵn; không biết lượt 2 đã tới shop nào trong nhóm đó. Shop chưa chạy vẫn `—`.
- **Vì sao không sửa ngay**: đúng công thức plan (`*SoSanPham != null`); đổi nghĩa là quyết định UX riêng.

### P-20260905-4 · [MỞ] · VỪA — `GhiTienDoChuongTrinh` ghi `km_program_daily.day` theo `DateTime.Now`, khác `NgayDichFlash`
- **Thấy lúc**: phản biện tick theo cột (ngoài phạm vi)
- **Ở đâu**: `AccountsViewModel.Phien.cs` (`CongSoSanPhamChuongTrinh` + `DateTime.Now`) vs mẫu số ngày trọn dùng `NgayDichFlash`
- **Bằng chứng**: gói Flash vắt nửa đêm có thể tách số sang hai khóa ngày; tick bám theo số bị tách. Có từ ~28/08, không do bản vá tick.
- **Vì sao không sửa ngay**: ngoài phạm vi việc tick UI.

### P-20260905-5 · [MỞ] · NHỎ — `_shopChuongTrinh` không bao giờ `Remove` khỏi dictionary
- **Thấy lúc**: phản biện tick theo cột
- **Ở đâu**: `AccountsViewModel.KetQua.cs` (`OnShopProgramChanged`)
- **Bằng chứng**: xong shop chỉ hạ cờ `DangChay`, giữ mục theo `accountId` suốt đời tiến trình.
- **Vì sao không sửa ngay**: số tài khoản hữu hạn, không đổi logic hiển thị.

### P-20260905-6 · [MỞ] · NHỎ — xmldoc `ShopCheckChanged` vẫn nói phục vụ cả check đơn lẫn vòng chương trình
- **Thấy lúc**: nghiệm thu tick theo cột
- **Ở đâu**: `orders/XuLyDonShopee.App/Services/AppServices.cs` (~451–470)
- **Bằng chứng**: production chỉ còn `AccountSession` bắn sự kiện này; `GhiTienDoChuongTrinh` đã ngừng gọi.
- **Vì sao không sửa ngay**: comment lệch, file ngoài danh sách plan.

### P-20260915-1 · [ĐÓNG (Code.gs 15/09/2026)] · NẶNG — Đổi tài khoản Google deploy Web App làm mất quyền DriveApp khiến trắng cột B (Mã vận đơn) và C (Ảnh phiếu)
- **Thấy lúc**: người dùng đổi tài khoản Google deploy bản mới, các đơn từ 11/09 đến 15/09 (từ dòng 51 đến 65) bị để trống cột B và C
- **Ở đâu**: `orders/gsheet-apps-script/Code.gs:187`
- **Bằng chứng**: log `hoatdong-20260915.log` ghi nhận hàng loạt: `Exception: Bạn không có quyền thực hiện lệnh gọi DriveApp.getFoldersByName. Các quyền cần có: (https://www.googleapis.com/auth/drive.readonly || https://www.googleapis.com/auth/drive)`. Do khối upload Drive nằm chung try-block trước lệnh ghi cột B nên khi DriveApp throw, toàn bộ lệnh ghi mã vận đơn bị bỏ qua.
- **Cách xử lý**:
  1. Cô lập upload Drive vào try/catch riêng trong `Code.gs` để lỗi Drive không bao giờ chặn việc ghi mã vận đơn (cột B).
  2. Thêm hàm `capQuyenDrive()` để người dùng bấm Chạy duyệt quyền OAuth (Review Permissions) khi đổi tài khoản deploy.
  3. Chi tiết xem tại `orders/gsheet-apps-script/README.md`.

### P-20260921-1 · [ĐÓNG (chmod +x 21/09)] · NẶNG — File nhị phân Playwright node trên VPS (/opt/shopee-hub/.playwright/node/linux-x64/node) thiếu quyền thực thi (+x) khiến BigSellerReloginScheduler chết âm thầm từ 12/07
- **Thấy lúc**: người dùng nhờ check log bất thường mấy ngày qua (21/09/2026)
- **Ở đâu**: VPS `vps-muinx`, file `/opt/shopee-hub/.playwright/node/linux-x64/node`
- **Bằng chứng**: `journalctl -u shopee-hub` ghi nhận từ 12/07 đến 21/09: `relogin: <email> ✘ thất bại — hoãn thử lại 24h. (✘ Lỗi: An error occurred trying to start process '/opt/shopee-hub/.playwright/node/linux-x64/node' with working directory '/opt/shopee-hub'. Permission denied)`; lệnh `stat` trên VPS xác nhận file tạo lúc `2026-07-12 15:48:09` với quyền gốc `0664` (`-rw-rw-r--`).
- **Nguyên nhân gốc**: Triển khai từ môi trường Windows dev sang Linux VPS qua zip/scp không lưu cờ thực thi POSIX; lúc deploy chỉ `chmod +x` cho file chính `Shopee.Hub.Web` mà bỏ sót file Node trong thư mục ẩn `.playwright`.
- **Đã sửa**: `sudo chmod +x /opt/shopee-hub/.playwright/node/linux-x64/node` (quyền nay là `0775`), restart service `shopee-hub`, xác nhận `node --version` trả về `v24.15.0`; đã note vào `CLAUDE.md` mục Deploy.


### P-20261103-1 · [ĐÓNG (code 03/11 — chờ Auto Run xác nhận)] · VỪA — Import Crawl List: khớp item id nhưng tick checkbox = 0 → KHÔNG bấm Import
- **Thấy lúc**: đọc log Auto Run rồi nghiệm thu plans/2026-11-03-import-tab-tat-ca-bo-multi-shop.md
- **Ở đâu**: workspace/src/Shopee.Module.UpdateProduct/Engine/BigSellerImportToStoreRunner.cs (CheckMatchingRowsOnPageAsync / ReadTickedRowsAsync / EnsureTickedMatchBatchAsync)
- **Bằng chứng cũ**: log 03/11 22:08/22:48 «50 SP khớp» rồi «0 dong … KHONG bam Import».
- **Đã sửa**: plan `2026-11-03-fix-tick-checkbox-crawl-list.md` — JS dùng chung click `.vxe-checkbox--icon`, `isChecked` đa tín hiệu, delay 300ms + retick 1 lần; không dùng col_8 làm item id. Build Release OK; runtime chờ user chạy Auto Run.

### P-20261103-2 · [MỞ] · NHỎ — Còn logic multi-shop chết trong matcher/classifier sau khi gỡ UI
- **Thấy lúc**: review plan import-tab-tat-ca-bo-multi-shop
- **Ở đâu**: workspace/.../ImportShopMatcher.PickMany, ImportPostClickClassifier nhánh shopCount > 1; param importFromClaimedTab vẫn truyền từ AutoRun/VM dù runner chỉ quét tab Tất cả
- **Bằng chứng**: runner luôn 1 shop; rg không còn ImportAllShops/RunImportAll; PickMany + shopCount>1 vẫn trong src
- **Vì sao không sửa ngay**: ngoài phạm vi; không còn đường UI gọi multi-shop

### P-20261104-1 · [MỞ] · NHỎ — App suite vẫn sanitize video riêng, không đẩy hub
- **Thấy lúc**: review plan hub trung gian video scrape
- **Ở đâu**: `suite/suite/Shopee.Core/Scrape/VideoDownloader.cs` (hàm sanitize riêng). Workspace đã chuyển sang `SkuVideoSync`.
- **Vì sao không sửa ngay**: plan cấm sửa suite. Máy đang cào/update đi đường workspace.

### P-20261104-2 · [MỞ] · NHỎ — Scrape vẫn xóa `{sku}.mp4` rồi ghi đè, không vào khóa kéo của update
- **Thấy lúc**: phản biện khóa lane update
- **Ở đâu**: `workspace/src/Shopee.Core/Scrape/VideoDownloader.cs` (`dest.part`, `File.Delete(dest)` rồi `Move`)
- **Bằng chứng**: update kéo đã dùng `{dest}.{guid}.part` + khóa theo SKU. Scrape trên cùng máy, cùng SKU, vẫn có thể xóa file đúng lúc lane update đang đăng video lên BigSeller.
- **Vì sao không sửa ngay**: ca chính là hai máy khác nhau. Sửa downloader nằm ngoài plan.

### P-20261104-3 · [MỞ] · NHỎ — Hủy giữa lúc tải video scrape bị nuốt
- **Thấy lúc**: đọc call site đẩy hub
- **Ở đâu**: `LauncherRunnerLoop.cs` catch `Exception` quanh retry tải video và quanh cả bước quét video
- **Bằng chứng**: `OperationCanceledException` là `Exception`, nên hủy của user trong lúc tải/quét video không thoát vòng. Đẩy hub nằm sau khối đó nên hủy lúc đẩy vẫn dừng.
- **Vì sao không sửa ngay**: có từ trước, không chặn việc hub.

### P-20261104-4 · [MỞ] · NHỎ — Video trên hub không có hạn giữ
- **Thấy lúc**: chốt plan hub video
- **Ở đâu**: blob `videos/{sku}.mp4` trong kho file hub (`/files/`)
- **Bằng chứng**: mỗi SKU cào lại thì PUT đè. SKU không cào lại thì file nằm mãi. Không nút xóa riêng, trang Files thấy chung với config.
- **Vì sao không sửa ngay**: user chỉ xin video scrape từ nay đi qua hub. Chưa có chủ trương dọn đĩa VPS.

### P-20261104-5 · [ĐÓNG (deploy hub 04/11 10:19)] · VỪA — Hạn 30 ngày và xóa sạch video cần DELETE trên hub
- **Thấy lúc**: nghiệm thu plan `2026-11-04-xoa-video-hub-30-ngay`, rồi user bảo deploy
- **Ở đâu**: `DELETE /files/{*name}` trong `suite/server/Shopee.Hub.Web/Api/ClientApiEndpoints.cs`
- **Đã deploy**: backup `/opt/shopee-hub/Shopee.Hub.Web.dll.bak-20261104-101953`, health `{"ok":true,"pg":true}`, `DELETE /files/videos/no-such-probe.mp4` không token trả 401 (route có, chưa mở). App client vẫn phải phát hành thì máy mới gọi được.

### P-20261106-1 · [ĐÓNG (ee08de4)] · VỪA — Nút Đẩy video: quét thư mục chạy đồng bộ trên UI thread
- **Thấy lúc**: phản biện plan `workspace/plans/2026-11-06-nut-day-video-len-hub.md`
- **Ở đâu**: `workspace/src/Shopee.Core/Scrape/HubVideoBulkPush.cs` (`ScanAsync` gọi `ListLocal` trước `await` đầu tiên) và `ShellViewModel.cs` (`Directory.Exists` trực tiếp)
- **Bằng chứng**: lệnh chạy từ UI, `ScanAsync` đồng bộ tới `await ManifestAsync`, nên liệt kê thư mục và 2 lần stat mỗi file nằm trên UI thread. Thư mục trên ổ mạng hoặc nghìn file thì cửa sổ treo trước khi quét bắt đầu.
- **Đã sửa**: `Task.Run(..., ct)` cho `ListLocal` và `Directory.Exists`; kiểm ngày trước kích thước trên một `FileInfo`.

### P-20261106-2 · [ĐÓNG (ee08de4)] · VỪA — Nút Đẩy video đọc file với `FileShare.Read`, chặn `VideoDownloader` xóa file cũ
- **Thấy lúc**: phản biện plan `workspace/plans/2026-11-06-nut-day-video-len-hub.md`
- **Ở đâu**: `HubVideoBulkPush.cs` (`Sha256Hex` dùng `File.OpenRead`, `PushOneAsync` dùng `File.ReadAllBytesAsync`) đối chiếu `workspace/src/Shopee.Core/Scrape/VideoDownloader.cs:64` (`File.Delete(dest)` rồi `File.Move`)
- **Bằng chứng**: scrape tải lại đúng SKU lúc nút đang hash hoặc đọc file đó thì `File.Delete` ném IOException, lần cào báo "không tải được video" và để lại `.part`. Sau sửa, test `Sha256Hex_DocDuocFileDangMoDeGhi` và `PushAllAsync_DocDuocFileDangMoDeGhi` đỏ khi đổi ngược về `File.OpenRead` / `ReadAllBytesAsync`.
- **Đã sửa**: mở bằng `FileStream` với `FileShare.ReadWrite | FileShare.Delete`.

### P-20261106-3 · [ĐÓNG (ee08de4)] · NHỎ — Hộp thoại PushVideosDialog: nhánh `WindowHost` không modal làm ViewModel đọc `Choice` sớm
- **Thấy lúc**: phản biện plan `workspace/plans/2026-11-06-nut-day-video-len-hub.md`
- **Ở đâu**: `workspace/src/Shopee.Workspace/Services/WindowHost.cs:20-21` (không có cửa sổ chính hiển thị thì `Show()` rồi trả `null` ngay) và `ShellViewModel.cs` (đọc `dialog.Choice`)
- **Bằng chứng**: đọc code, chưa chạy UI. Nhánh này hiếm (cửa sổ chính chưa hiện hoặc đang tắt). Khi xảy ra, ViewModel đọc `Choice` còn là `Cancel`, hộp thoại vẫn trên màn hình và bấm nút không đẩy gì. `ShowInTaskbar=False` còn làm hộp khó tìm khi cửa sổ chính thu nhỏ.
- **Đã sửa**: `PushVideosDialog.WaitClosedAsync()` (ViewModel chờ đóng rồi mới đọc `Choice`), `ShowInTaskbar="True"`.

### P-20261106-4 · [MỞ] · NHỎ — Đẩy bù theo ngày sửa file local có thể kéo dài vòng đời video quá 30 ngày kể từ lúc cào gốc
- **Thấy lúc**: phản biện plan `workspace/plans/2026-11-06-nut-day-video-len-hub.md`
- **Ở đâu**: `workspace/src/Shopee.Core/Scrape/HubVideoBulkPush.cs` (`ListLocal`, điều kiện `MaxAge`) và `workspace/src/Shopee.Core/Scrape/SkuVideoSync.cs` (`TryEnsureLocalAsync` ghi `.part` rồi `Move`)
- **Bằng chứng**: trên máy update, ngày sửa file là lúc kéo từ hub. Kéo ở ngày 28 của video, hub xóa ở ngày 30; bấm nút ở ngày 31 thì bản local "3 ngày tuổi" bị đẩy ngược lên hub và sống thêm 30 ngày. Đúng chữ plan ("sửa trong 30 ngày"), nên đây là hệ quả cần user biết, không phải lỗi code.
- **Vì sao không sửa ngay**: do plan chốt luật theo ngày sửa file; đổi luật là quyết định của user.

### P-20261106-5 · [MỞ] · NHỎ — Scrape có thể bắt đầu giữa lúc lô Đẩy video đang chạy
- **Thấy lúc**: phản biện plan `workspace/plans/2026-11-06-nut-day-video-len-hub.md`
- **Ở đâu**: `workspace/src/Shopee.Workspace/ViewModels/ShellViewModel.cs:304` (guard `_scrape.IsBusy || ScrapeMulti.IsRunning || AutoRun.IsRunning` chỉ chạy lúc bấm nút); chỗ bắt đầu scrape nằm ở `ScrapeMultiViewModel.cs` và `WorkspaceViewModel.cs`, không đọc `_isPushingVideos`
- **Bằng chứng**: đọc code. Sau P-20261106-2 hai việc không còn làm hỏng file nhau, nhưng chạy song song: lệnh "xóa toàn bộ video trên hub" lúc bắt đầu scrape có thể chen giữa lô, kết thúc báo "đã đẩy a/N" trong khi hub chỉ còn các file đẩy sau lệnh xóa.
- **Vì sao không sửa ngay**: chặn hẳn phải sửa phía Scrape, ngoài phạm vi plan.

### P-20261106-6 · [MỞ] · NHỎ — Nút Đẩy video loại âm thầm file rỗng, quá 80MB hoặc tên không qua `IsVideoName`
- **Thấy lúc**: phản biện plan `workspace/plans/2026-11-06-nut-day-video-len-hub.md`
- **Ở đâu**: `workspace/src/Shopee.Core/Scrape/HubVideoBulkPush.cs` (`ListLocal`: `IsVideoName`, `IsPushableSize`)
- **Bằng chứng**: các file này không vào X, không vào N, không có dòng log, nên "Hub đã đủ" có thể sai với người xem. Scrape cũng không đẩy các file đó (cùng luật 80MB), nên nhất quán với vòng scrape; chỉ thiếu thông báo.
- **Vì sao không sửa ngay**: chưa chắc cần; thêm báo số file bị bỏ là đổi thông điệp của plan.

### P-20261106-7 · [MỞ] · NHỎ — NGHI NGỜ: file chỉ khác hoa-thường với tên có trên hub luôn nằm trong danh sách "thiếu" và luôn lỗi
- **Thấy lúc**: phản biện plan `workspace/plans/2026-11-06-nut-day-video-len-hub.md`
- **Ở đâu**: `HubVideoBulkPush.cs` (`SelectMissing` so tên bằng `StringComparer.Ordinal`) và `suite/server/Shopee.Hub.Web/Data/HubDatabase.Files.cs` (`PutFile`, guard `FindCaseVariantLocked`)
- **Bằng chứng**: dựng từ đọc code, chưa chạy. Local `ABC.mp4`, hub đã có `videos/abc.mp4`: `SelectMissing` không thấy key nên đưa vào "thiếu", PUT bị hub từ chối vì trùng tên khác hoa-thường. Chế độ "thiếu/khác" không bao giờ về 0.
- **Vì sao không sửa ngay**: cần xác nhận hành vi thật của hub trước.

### P-20261106-8 · [MỞ] · VỪA — NGHI NGỜ: `HubVideoMaintenance.Gate` không có thời hạn chờ, quét xóa lúc mạng chập chờn làm mọi lần đẩy video xếp hàng
- **Thấy lúc**: phản biện plan `workspace/plans/2026-11-06-nut-day-video-len-hub.md` (ngoài phạm vi bản vá)
- **Ở đâu**: `workspace/src/Shopee.Core/Scrape/HubVideoMaintenance.cs:58-86` (`RunExpiredSweepAsync` và `RunDeleteAllAsync` giữ khóa suốt vòng xóa)
- **Bằng chứng**: `DeleteFileAsync` dùng `_http` timeout 8s mỗi file. Hub chập chờn, N file cần xóa thì khóa giữ tới N×8s và mọi PUT video (của scrape lẫn nút Đẩy video) chờ khóa không có timeout. Chưa dựng bằng chạy thật.
- **Vì sao không sửa ngay**: có từ trước bản vá, ngoài phạm vi.

### P-20261106-9 · [MỞ] · NHỎ — Mã trùng và dòng thừa quanh nút Đẩy video
- **Thấy lúc**: nghiệm thu và phản biện plan `workspace/plans/2026-11-06-nut-day-video-len-hub.md`
- **Ở đâu**: `LauncherRunnerLoop.cs:803` (`ShortHubReason`) trùng `ShortReason` trong `HubVideoBulkPush.cs`; `HubConfigSync.cs:209` (`LocalSha256`) trùng `HubVideoBulkPush.Sha256Hex`; `HubVideoBulkPush.cs:38` (kiểm đuôi `.mp4`) thừa vì `HubVideoRetention.IsVideoName` đã loại `.MP4`
- **Bằng chứng**: xóa dòng kiểm đuôi ở `HubVideoBulkPush.cs:38` thì 13/13 test lúc đó vẫn xanh (phản biện thử phá), nên test ca `G.MP4` không đo riêng dòng này. Hai hàm trùng cùng 4 dòng, sửa một bên dễ lệch bên kia.
- **Vì sao không sửa ngay**: plan cấm đổi `HubConfigSync` và vòng scrape; dọn là việc riêng.

### P-20261115-1 · [MỞ] · NHỎ — Hub trả nguyên stack trace khi lỗi 500
- **Thấy lúc**: phản biện GĐ1 plan `workspace/plans/2026-11-15-app-harvest-luu-du-lieu-shopee-len-hub.md`
- **Ở đâu**: `server/Shopee.Hub.Web/Program.cs` (không có `UseExceptionHandler`)
- **Bằng chứng**: chạy môi trường Development, body 500 của `POST /api/harvested-products/batch` chứa `at Npgsql.Internal.NpgsqlConnector…`. **Nghi ngờ** production cũng vậy, chưa xác minh.
- **Vì sao không sửa ngay**: ảnh hưởng mọi endpoint, ngoài phạm vi GĐ1.

### P-20261115-2 · [MỞ] · NHỎ — `dotnet` đầu tiên trên PATH máy dev không có SDK
- **Thấy lúc**: GĐ1 plan harvest
- **Ở đâu**: `C:\Program Files\dotnet\dotnet.exe`
- **Bằng chứng**: `dotnet build` báo "No .NET SDKs were found" (exit 145); `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe --list-sdks` có 8.0.423/8.0.424.
- **Vì sao không sửa ngay**: cấu hình máy, không phải code.

### P-20261115-3 · [MỞ] · VỪA — Bảng `LAUNCHER_INVOKE` của shopee-scrape thiếu `checkBeforeNextLink`
- **Thấy lúc**: GĐ2 plan `workspace/plans/2026-11-15-app-harvest-luu-du-lieu-shopee-len-hub.md`
- **Ở đâu**: `workspace/extensions/shopee-scrape/background.js:916` đối chiếu `workspace/src/Shopee.Module.MultiBrave/Engine/RunnerExtensionRpc.cs:404-405,452`
- **Bằng chứng**: **nghi ngờ** — khi gọi SW trực tiếp thất bại và rơi về đường popup, `CheckBeforeNextLinkAsync` nhận "Extension chưa hỗ trợ" và trả `Ok=false`; chưa đo mức ảnh hưởng thật.
- **Vì sao không sửa ngay**: plan cấm sửa extension shopee-scrape đang chạy.

### P-20261115-4 · [MỞ] · NHỎ — `shared/*.js` của workspace ghi nguồn chuẩn là script sync không tồn tại, và lệch bản suite
- **Thấy lúc**: GĐ2 plan harvest
- **Ở đâu**: `workspace/extensions/shopee-scrape/shared/net-detect.js:3`
- **Bằng chứng**: header bảo chạy `extensions/sync-shared.cmd` nhưng workspace không có script này (chỉ `suite/extensions/`); bản suite thiếu `isTrafficErrorUrl` so với bản workspace (đã diff). Extension `shopee-harvest` mới chép thêm một bản nữa.
- **Vì sao không sửa ngay**: dọn nguồn chung là việc riêng.

### P-20261115-5 · [MỞ] · VỪA — Đường popup của RPC chặn 6 s, lệnh dài báo lỗi trong khi SW vẫn chạy và bị gọi lại chồng
- **Thấy lúc**: phản biện GĐ2 plan harvest
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/RunnerExtensionRpc.cs:381`, `:469-497`
- **Bằng chứng**: `BuildPopupInvokeExpression` race 6000 ms; khi gọi SW trực tiếp thất bại, bước scrape (chạy hàng phút) rơi xuống đường popup → C# nhận lỗi sau 6 s, vòng `attempt` gọi lại lệnh trong khi bước cũ vẫn chạy trong SW (đọc code, chưa đo thật).
- **Vì sao không sửa ngay**: chạm engine scrape đang chạy; GĐ3 harvest sẽ tránh đường này cho bước harvest.

### P-20261115-6 · [MỞ] · VỪA — `detectCaptcha` có thể báo captcha giả theo chữ trong mô tả SP
- **Thấy lúc**: phản biện GĐ2 plan harvest
- **Ở đâu**: `workspace/extensions/shopee-scrape/background.js` (hàm `detectCaptcha`)
- **Bằng chứng**: **nghi ngờ** — so chữ trên clone `body` đã tách khỏi trang (`innerText` như `textContent`, gồm chữ ẩn); mô tả đồ điện tử hay có "nhấn giữ…", "trượt để…" → chờ 3 phút rồi instance dừng ở dòng đó.
- **Vì sao không sửa ngay**: extension scrape cũ ngoài phạm vi; harvest đã đọc dữ liệu trước khi xét captcha.

### P-20261115-7 · [MỞ] · NHẸ — `normalizeLink` không thêm scheme cho link dạng `shopee.vn/...`
- **Thấy lúc**: phản biện GĐ2 plan harvest
- **Ở đâu**: `workspace/extensions/shopee-scrape/background.js` (`normalizeLink`)
- **Bằng chứng**: chỉ thêm `https://` cho link bắt đầu bằng `www.`; link thiếu scheme bị `tabs.update` hiểu là đường dẫn tương đối trong extension (đọc code).
- **Vì sao không sửa ngay**: ngoài phạm vi.

### P-20261115-8 · [MỞ] · VỪA — RPC bước scrape hết 600 s là gọi lại (`maxAttempts:2`) → bước chạy chồng trong SW
- **Thấy lúc**: phản biện GĐ2 vòng 2 plan harvest
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/RunnerExtensionRpc.cs:68,81`; watchdog `SessionMonitor.cs:55` (8 phút)
- **Bằng chứng**: đọc code — receive-timeout 600 s + 2 lần thử; bước cũ vẫn chạy trong SW khi lần gọi mới điều hướng tab. GĐ3 harvest sẽ dùng đường này (extension harvest đã có trần 540 s + chống bước chồng).
- **Vì sao không sửa ngay**: engine scrape đang chạy; GĐ3 xử lý riêng cho harvest.

### P-20261115-9 · [MỞ] · NHẸ — `writeState`/`__launcherStopRun` đọc-sửa-ghi `runnerState` không nguyên tử
- **Thấy lúc**: phản biện GĐ2 vòng 2 plan harvest
- **Ở đâu**: `workspace/extensions/shopee-harvest/background.js:60-66,890-896` (chép từ `shopee-scrape`)
- **Bằng chứng**: đọc code — `setDisplayState` chen giữa có thể bị ghi đè bằng `lastCompletedRow` cũ → resume lùi dòng, cào lại (không mất dữ liệu).
- **Vì sao không sửa ngay**: hành vi chung của 2 extension, không ảnh hưởng dữ liệu.

### P-20261115-10 · [MỞ] · VỪA — Dấu hiệu lỗi mạng dò trên innerText trang SP có thể báo nhầm `proxyError`
- **Thấy lúc**: phản biện GĐ2 vòng 3 plan harvest
- **Ở đâu**: `workspace/extensions/shopee-scrape/shared/net-detect.js:52-62` (harvest chép nguyên)
- **Bằng chứng**: **nghi ngờ** — "site can" khớp cả "web**site can**…", "no internet" có thể nằm trong mô tả router; so với `document.body.innerText` của trang SP → dừng instance như lỗi proxy.
- **Vì sao không sửa ngay**: nguồn chung `shared/`, cần sửa đồng bộ cả scrape.

### P-20261115-11 · [MỞ] · NHẸ — Regex itemId C# không neo `-i.`, tên SP kiểu "…Wi.2.4G…" ra sai itemId
- **Thấy lúc**: phản biện GĐ2 vòng 3 plan harvest
- **Ở đâu**: `workspace/src/Shopee.Core/Scrape/ShopeeApiDataHelper.cs:70`
- **Bằng chứng**: `i\.(\d+)\.(\d+)` khớp lần đầu trong cả URL; `isShopeeProductUrl` thì neo `-i\.` (đọc code). GĐ3 harvest dùng bản đã neo.
- **Vì sao không sửa ngay**: helper đang dùng cho scrape-multi; sửa ở việc riêng.

### P-20261115-12 · [MỞ] · NHẸ — `__launcherAbortStep` tới trước khi bước bắt đầu thì bị mất
- **Thấy lúc**: phản biện GĐ2 vòng 4 plan harvest
- **Ở đâu**: `workspace/extensions/shopee-harvest/background.js:569` (kế thừa `shopee-scrape`)
- **Bằng chứng**: đọc code — bước mới đặt lại `abortRequested = false`, nên lệnh huỷ gửi trước đó không có tác dụng.
- **Vì sao không sửa ngay**: hành vi chung với scrape; GĐ3 C# nên huỷ bằng cách không gọi bước kế thay vì dựa vào abort sớm.

### P-20261116-1 · [MỞ] · VỪA — `checkBeforeNextLink` chờ captcha tới 3 phút nhưng C# chỉ chờ 20 s, thử lại 4 lần → gọi chồng
- **Thấy lúc**: phản biện GĐ3 plan harvest
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/RunnerExtensionRpc.cs:184-185`; `workspace/extensions/shopee-harvest/background.js:405-465` (cùng khuôn `shopee-scrape`)
- **Bằng chứng**: đọc code — receive-timeout mặc định 20 s, `maxAttempts:4`, cửa popup đua 6 s, trong khi extension có thể đang chờ người giải captcha.
- **Vì sao không sửa ngay**: chung cho Scrape; cần việc riêng có chạy thật.

### P-20261116-2 · [MỞ] · NHẸ — Lease harvest có `bigseller_id` rỗng nên không hiện trên dashboard Hub
- **Thấy lúc**: phản biện GĐ3 plan harvest
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Components/Shared/AcctDashboard.razor:105`, `DispatchRowsBuilder`
- **Bằng chứng**: đọc code — lease lọc theo bigseller; harvest cố ý gửi rỗng để không ghim tài khoản BigSeller.
- **Vì sao không sửa ngay**: hiển thị Hub cho harvest là việc riêng (sau GĐ5).

### P-20261116-3 · [MỞ] · VỪA — Dòng lỗi ở đuôi khối gây vá lại tới 3 lần (mở Brave + Cooldown tài khoản) rồi mới bỏ qua
- **Thấy lúc**: phản biện GĐ3 vòng 2 plan harvest
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/ScrapeRunner.cs:289-319`
- **Bằng chứng**: đọc code — vùng phủ chưa qua dòng lỗi cuối khối → patch work → mỗi lần một Brave mới + Cooldown; 3 lần kẹt mới `RowSkipped`. Có sẵn từ Scrape, Harvest thừa hưởng.
- **Vì sao không sửa ngay**: hành vi chung của engine, cần việc riêng có số liệu chạy thật.

### P-20261116-4 · [MỞ] · NHẸ — Lô lớn timeout (5' hoặc 524 qua proxy) không làm nhỏ lô
- **Thấy lúc**: phản biện GĐ4 vòng 3 plan harvest
- **Ở đâu**: `workspace/src/Shopee.Core/Harvest/HarvestOutboxWorker.cs` (nhánh lỗi thoáng qua)
- **Bằng chứng**: **nghi ngờ** — uplink rất chậm (~0,4 Mbps) với lô ~15 MB có thể timeout mãi mà worker vẫn gửi lại lô 50 mục; chưa dựng ca.
- **Vì sao không sửa ngay**: cần số liệu đường truyền thật của các máy.

### P-20261117-1 · [MỞ] · VỪA — Harvest chưa tự đăng nhập lại tài khoản Shopee bị đăng xuất
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/HarvestRowProcessor.cs` (case LoginRequired); `BraveInstanceSession.RunnerLoop.cs:265`
- **Bằng chứng**: đọc code — các nhánh tự đăng nhập lại đều kèm `!harvest`; tài khoản chỉ được cho nghỉ, job sau lại chọn đúng tài khoản đó.
- **Vì sao không sửa ngay**: việc riêng, cần chạy thật với tài khoản bị đăng xuất.

### P-20261117-2 · [MỞ] · VỪA — `checkCurrentLinkBeforeNext` gộp dò captcha/traffic với dò "không phải trang SP" (chờ 30 s)
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/extensions/shopee-harvest/background.js` (checkCurrentLinkBeforeNext); `workspace/src/Shopee.Module.MultiBrave/Engine/RunnerExtensionRpc.cs`
- **Bằng chứng**: đọc code + probe phản biện vòng 14 — Harvest phải bỏ hẳn bước kiểm sau dòng không lưu được; captcha sau dòng lỗi chỉ được dò ở dòng kế.
- **Vì sao không sửa ngay**: hàm C# dùng chung với Scrape.

### P-20261117-3 · [MỞ] · VỪA — `WorkbookSheets.ListSheetNames` nuốt lỗi đọc → `ResolveForUpdate` rơi sang file gộp khi file nguồn bị Excel khoá (app Scrape/Update)
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Core/BigSeller/WorkbookSheets.cs`; `SharedWorkbookCatalog.ResolveForUpdate`
- **Bằng chứng**: test `HarvestResolve_NguonMoDocQuyen…`: bản chuẩn trả `gop.xlsx` khi nguồn mở FileShare.None. Harvest đã có resolve chặt riêng.
- **Vì sao không sửa ngay**: đổi hành vi app Scrape/Update, ngoài phạm vi GĐ5.

### P-20261117-4 · [MỞ] · VỪA — `ScrapeWorkbook.Open` không đóng FileStream, handle giữ tới khi GC chạy
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Core/Scrape/ScrapeWorkbook.cs` (Open)
- **Bằng chứng**: probe phản biện vòng 10 — ghi độc quyền ngay sau `FetchLinks` báo "being used by another process". Harvest đọc qua `HarvestWorkbookReader` nên không dính.
- **Vì sao không sửa ngay**: code dùng chung Scrape/Update.

### P-20261117-5 · [MỞ] · NHẸ — `ScrapeRunner.Classify` phân loại lỗi theo chữ trong thông điệp (captcha/verify/proxy)
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/ScrapeRunner.cs` (Classify)
- **Bằng chứng**: gặp thật ở vòng 13–14 GĐ5: thông điệp có tên tài khoản / ex.Message suýt thành Quarantine. Harvest đã làm sạch qua `SafeForClassify`.
- **Vì sao không sửa ngay**: đổi cơ chế phân loại chung là việc riêng.

### P-20261117-6 · [MỞ] · NHẸ — Outbox Harvest schema v3: bản app cũ mở DB này từ chối chạy
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Core/Harvest/HarvestOutbox.cs` (SchemaVersion)
- **Bằng chứng**: đọc code — đúng thiết kế; khi phát hành phải cập nhật mọi máy cùng lúc.
- **Vì sao không sửa ngay**: lưu ý phát hành.

### P-20261117-7 · [MỞ] · NHẸ — App Scrape/Update lúc đóng lưu nguyên `bigseller.json` từ RAM, có thể đè thay đổi của app khác
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Workspace/App.xaml.cs` (nhánh else của RunShutdownHooks)
- **Bằng chứng**: **nghi ngờ** — đọc code, chưa dựng ca.
- **Vì sao không sửa ngay**: hành vi Scrape/Update.

### P-20261117-8 · [MỞ] · NHẸ — Harvest máy mới (chưa có link mẫu) + phiên hỏng mà không bị đẩy về trang đăng nhập → duyệt cả khối không lấy được gì
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/HarvestRowProcessor.cs:288-299`
- **Bằng chứng**: phản biện vòng 16 — khối 50 dòng tốn 2–3 giờ, mọi dòng vào sổ bỏ qua; không ghi lỗi, không phạt tài khoản.
- **Vì sao không sửa ngay**: đánh đổi có chủ ý để không đốt tài khoản.

### P-20261117-9 · [MỞ] · NHẸ — Link mẫu toàn máy (`meta.sample_link`) là SP đã bị gỡ → khối mở đầu bằng cụm chết bị dừng oan, cho tới khi lưu được SP mới
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/HarvestRowProcessor.cs` (ResolveSample)
- **Bằng chứng**: phản biện vòng 16, đọc code; xác suất thấp vì mẫu làm mới ở mỗi lần lưu.
- **Vì sao không sửa ngay**: nâng cấp sau: thử vài mẫu gần nhất.

### P-20261117-10 · [MỞ] · NHẸ — Dòng notProduct đang giữ chờ (≤ 9) được ghi `failed` khi hết khối mà không có lần kiểm chứng nào phía sau
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/HarvestRunnerLoop.cs` (FlushPendingNotProductAsync trước CompleteBlock)
- **Bằng chứng**: suy từ luật — nếu phiên hỏng đúng ở cuối khối thì các dòng đó có 1 lượt thấy; luật 2 lượt vẫn chặn bỏ qua vĩnh viễn.
- **Vì sao không sửa ngay**: có thể thêm một lần kiểm mẫu trước khi xả.

### P-20261117-11 · [MỞ] · NHẸ — Khối mà dòng nén vượt số dòng hiện tại (workbook bị xoá dòng giữa lúc chia và lúc đọc) ném "Không có link hợp lệ…" → Cooldown oan
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/HarvestRunnerLoop.cs:126-127` (khuôn LauncherRunnerLoop)
- **Bằng chứng**: **nghi ngờ** — suy từ code (phản biện vòng 12), Scrape cũng dính.
- **Vì sao không sửa ngay**: hành vi chung engine.

### P-20261117-12 · [MỞ] · NHẸ — Lối Stop đọc tiến độ từ file profile rồi gán thẳng `LastCompletedRow`, có thể lùi nếu extension chưa ghi xuống đĩa
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/InstanceConfig.cs:172-173`; `BraveInstanceSession.Progress.cs:33-48`
- **Bằng chứng**: **nghi ngờ** — suy từ code (phản biện vòng 16); hậu quả chỉ làm lại vài dòng.
- **Vì sao không sửa ngay**: hành vi chung engine.

### P-20261117-13 · [MỞ] · NHẸ — Stats Harvest trên Hub nay đếm liên kết theo SP chứ không theo dòng
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Data/ProductDb.Harvest.cs` (GetHarvestedStatsAsync)
- **Bằng chứng**: đọc code — trang/báo cáo nào hiểu là "số dòng" cần đổi cách gọi; **nghi ngờ** về nơi hiển thị.
- **Vì sao không sửa ngay**: chưa có UI Hub cho harvest.

### P-20261117-14 · [MỞ] · NHẸ — Scrape và Harvest có thể dùng chung một tài khoản Shopee cùng lúc; `harvest-profiles` không được janitor dọn
- **Thấy lúc**: GĐ5 plan harvest (nghiệm thu / phản biện vòng 10–16)
- **Ở đâu**: `workspace/src/Shopee.Core/Browser/BraveFleet.cs`; `workspace/src/Shopee.Workspace/App.xaml.cs`
- **Bằng chứng**: **nghi ngờ** — đọc code GĐ5, chưa dựng ca chạy song song.
- **Vì sao không sửa ngay**: cần quyết định chính sách dùng chung tài khoản.

### P-20261117-15 · [MỞ] · VỪA — `harvested_product_sources.row_no` là chỉ số dòng nén và bị cũ sau khi chèn/xoá dòng workbook
- **Thấy lúc**: phản biện GĐ1 plan app đăng SP (`workspace/plans/2026-11-17-app-dang-sp-shopee-mass-upload.md`)
- **Ở đâu**: `workspace/src/Shopee.Core/Scrape/ScrapeWorkbook.cs:106-131` (`ScrapeLinkItem(p, …)` với `p` = vị trí trong danh sách nén); `suite/server/Shopee.Hub.Web/Data/ProductDb.cs` (migration 5)
- **Bằng chứng**: đọc code — Harvest không gửi lại SP đã xong (`HarvestDoneRebuild`), nên `row_no` của liên kết chỉ đổi khi SP được cào lại; xoá 1 dòng phía trên → mọi liên kết phía dưới lệch 1. Chưa dựng ca chạy thật.
- **Vì sao không sửa ngay**: thuộc thiết kế Harvest; app đăng SP né bằng cách đọc workbook hiện tại rồi tra Hub theo item_id (không tin `row_no`).

### P-20261117-16 · [MỞ] · VỪA — Ổ VPS production đã dùng 84% (còn 19G/117G), dùng chung mọi dự án, không có cảnh báo dung lượng
- **Thấy lúc**: phản biện GĐ1 vòng 2 plan app đăng SP
- **Ở đâu**: `vps-muinx:/dev/sda2` (Postgres Hub + container các dự án khác)
- **Bằng chứng**: `df -h` (chỉ đọc) ngày 2026-11-17: 117G, dùng 93G, trống 19G. Raw Harvest ~80 KB/SP và kho ảnh `/api/media` sẽ ăn thêm.
- **Vì sao không sửa ngay**: hạ tầng ngoài phạm vi; kho ảnh đã có trần + `MinFreeMb`, deploy đặt `MaxTotalMb` ~5000.

### P-20261117-17 · [MỞ] · NHẸ — Hub chạy trên Windows: GET/HEAD `/api/media` đua với DELETE/sweep có thể ra 500 thay vì 404
- **Thấy lúc**: phản biện GĐ1 vòng 2
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Api/PublicMediaEndpoints.cs:68`
- **Bằng chứng**: **nghi ngờ** — suy từ hành vi `Results.File` khi file vừa bị xoá; chưa dựng được. Production chạy Linux (xoá file đang mở không ảnh hưởng).
- **Vì sao không sửa ngay**: chỉ ảnh hưởng Hub dev trên Windows.

### P-20261118-1 · [MỞ] · VỪA — Harvest: sheet có dòng đã có / chưa có xen kẽ bị chia thành hàng trăm khối 1 dòng (mỗi khối mở Brave + giữ tổng kết 5 s)
- **Thấy lúc**: GĐ6 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/ScrapeRunner.cs:749-762`
- **Bằng chứng**: **nghi ngờ** về hiệu năng — phản biện GĐ6: khối không vượt ranh giới đoạn; `done` toàn cục + Hub báo đã có làm đoạn vụn hơn GĐ5.
- **Vì sao không sửa ngay**: cần đổi cách chia khối của engine, việc riêng.

### P-20261118-2 · [MỞ] · NHẸ — Test Workspace dựng shell đọc kho thật trong %AppData% (`harvest-settings.json`, bigseller) vì project test không có `data-dir.txt`
- **Thấy lúc**: GĐ6 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/tests/Shopee.Workspace.Tests/HarvestAppTests.cs:511`
- **Bằng chứng**: đọc code — Core.Tests có `data-dir.txt`, Workspace.Tests thì không; chỉ đọc, không ghi.
- **Vì sao không sửa ngay**: dọn hạ tầng test là việc riêng.

### P-20261118-3 · [MỞ] · NHẸ — Kho tài khoản Shopee có vẻ không theo `data-dir.txt`
- **Thấy lúc**: GĐ6 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `AccountStore` (workspace)
- **Bằng chứng**: **nghi ngờ** — mở app với data-dir tạm vẫn hiện "40 acc Shopee · 2 proxy"; chưa dò đường đọc.
- **Vì sao không sửa ngay**: chưa dựng ca.

### P-20261118-4 · [MỞ] · NHẸ — Build Release cả solution lỗi MSB3021/3027 khi `ShopeeHarvest.exe` đang chạy từ `bin\Release`; DLL không khoá của app đang chạy bị chép đè
- **Thấy lúc**: GĐ6 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/src/Shopee.Harvest/bin/Release/net8.0-windows`
- **Bằng chứng**: gặp thật GĐ6 — "locked by ShopeeHarvest (5348)".
- **Vì sao không sửa ngay**: nên chạy app từ thư mục publish riêng thay vì bin.

### P-20261118-5 · [MỞ] · NHẸ — `HarvestLinks.IsShopeeHost` nhận cả host dạng `shopee.vn.<tên miền khác>`
- **Thấy lúc**: GĐ6 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/src/Shopee.Core/Harvest/HarvestLinks.cs`
- **Bằng chứng**: đọc code — `h.StartsWith("shopee.")`; chỉ ảnh hưởng chọn cột / nhận link, extension vẫn kiểm trang SP.
- **Vì sao không sửa ngay**: thấp.

### P-20261118-6 · [MỞ] · NHẸ — `harvested_products` khoá chỉ theo `item_id`, không theo vùng — SP khác vùng trùng id bị báo "đã có" nhầm
- **Thấy lúc**: GĐ6 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Data/ProductDb.cs:92`
- **Bằng chứng**: **nghi ngờ** — chỉ đúng nếu trộn link nhiều vùng.
- **Vì sao không sửa ngay**: hiện chỉ dùng shopee.vn.

### P-20261118-7 · [MỞ] · NHẸ — Điểm nối `account_id = "harvest"` và hạn N ngày của `done` cục bộ chỉ được giữ bằng test đọc chữ mã nguồn
- **Thấy lúc**: GĐ6 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/tests/Shopee.Workspace.Tests/HarvestAppTests.cs:374-390`
- **Bằng chứng**: nghiệm thu GĐ6 — đột biến bỏ hạn N ngày chỉ bị bắt nhờ `Assert.Contains` chuỗi mã nguồn.
- **Vì sao không sửa ngay**: cần test hành vi cho job Harvest.

### P-20261118-8 · [MỞ] · NHẸ — `KiotProxyClient.FetchNewAsync` cứng `region=random`, bỏ qua cấu hình vùng
- **Thấy lúc**: GĐ4 plan app đăng SP (`workspace/plans/2026-11-17-app-dang-sp-shopee-mass-upload.md`)
- **Ở đâu**: `workspace/src/Shopee.Core/Proxy/KiotProxyClient.cs:30`
- **Bằng chứng**: URL ghi thẳng `&region=random`, trong khi `GetNewProxyAsync` (dòng ~120) có nhận tham số region; `ProxyPool` gọi `FetchNewAsync`.
- **Vì sao không sửa ngay**: app đăng SP dùng client riêng (`SellerKiotApi`); sửa đổi hành vi Scrape/Harvest.

### P-20261118-9 · [MỞ] · NHẸ — `ProxyPool` dùng tạm IP cũ khi `/new` lỗi
- **Thấy lúc**: GĐ4 plan app đăng SP
- **Ở đâu**: `workspace/src/Shopee.Core/Proxy/ProxyPool.cs:129-131`
- **Bằng chứng**: `return soonest.CurrentProxy;` kèm log "dùng tạm IP cũ".
- **Vì sao không sửa ngay**: hành vi có chủ ý của Scrape; chỉ ghi để không ai dùng `ProxyPool` cho luồng seller.

### P-20261118-10 · [MỞ] · VỪA — `WindowsProcessLifetimeScope` có thể mở tiến trình lần hai NGOÀI Job Object khi tiến trình đầu thoát quá nhanh
- **Thấy lúc**: phản biện GĐ4 plan app đăng SP
- **Ở đâu**: `workspace/src/Shopee.Core/Platform/Windows/WindowsProcessLifetimeScope.cs:42-49`, `:123-128`
- **Bằng chứng**: **nghi ngờ** — đọc code: `GetProcessById` ném khi tiến trình đã thoát (vd Brave chuyển lệnh sang bản đang chạy) → rơi xuống nhánh mở lại không gắn Job Object. Chưa dựng được.
- **Vì sao không sửa ngay**: code dùng chung Scrape/Harvest/Update; app đăng SP đã kiểm lại dòng lệnh tiến trình Brave sau khi mở.

### P-20261118-8 · [MỞ] · VỪA — Kênh `pdp-hook` → `pdp-store` dùng tên event cố định trên `document`: script bất kỳ trên shopee.vn giả được "get_pc của SP X", và từ GĐ7 ext đẩy thẳng dữ liệu đó lên Hub khi bấm tay
- **Thấy lúc**: GĐ7 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/extensions/shopee-harvest/pdp-store.js:19-20,56`
- **Bằng chứng**: phản biện GĐ7 — listener nhận mọi `CustomEvent` đúng tên, không kiểm nguồn. Đã giảm nhẹ bằng kiểm `item_id` + `shop_id` khớp URL; không có kênh bí mật an toàn giữa world MAIN và ISOLATED.
- **Vì sao không sửa ngay**: giới hạn của kiến trúc extension; rủi ro thấp (cần script độc trên chính shopee.vn).

### P-20261118-9 · [MỞ] · NHẸ — Hộp nổi "Lấy dữ liệu" luôn nằm trên trang SP (div light DOM, z-index cực đại) — script Shopee dễ phát hiện ext, phần ẩn mình của `pdp-hook` (GĐ2) mất giá trị ở profile tự động
- **Thấy lúc**: GĐ7 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/extensions/shopee-harvest/panel.js`
- **Bằng chứng**: phản biện GĐ7 — hệ quả của lựa chọn "kiểu BigSeller" của user.
- **Vì sao không sửa ngay**: user đã chọn; theo dõi khi chạy thật.

### P-20261118-10 · [MỞ] · NHẸ — Test WPF chập chờn: hai test cùng tạo `System.Windows.Application` trong một AppDomain, đỏ khoảng 1/3 lần chạy
- **Thấy lúc**: GĐ7 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/tests/Shopee.Workspace.Tests/ScrapeMultiViewTests.cs:22`; `HarvestAppTests.cs:531`
- **Bằng chứng**: gặp thật ở nghiệm thu GĐ7 và lần chạy của dev — "Cannot create more than one System.Windows.Application instance".
- **Vì sao không sửa ngay**: dọn hạ tầng test là việc riêng.

### P-20261118-11 · [MỞ] · NHẸ — Lỗi chỗ lưu / lỗi bấm nút (dừng job) vẫn xả chuỗi notProduct đang chờ vào tập lỗi trước khi dừng
- **Thấy lúc**: GĐ7 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/src/Shopee.Module.MultiBrave/Engine/HarvestRowProcessor.cs` (`FlushPendingNotProductAsync`)
- **Bằng chứng**: **nghi ngờ** — đọc code; luật 2 lượt vẫn chặn bỏ qua vĩnh viễn.
- **Vì sao không sửa ngay**: chưa dựng ca thật.

### P-20261118-12 · [MỞ] · NHẸ — Test `SinhLaiFileKyVong_ChiKhiDatBienMoiTruong` là công cụ ghi đè `expected.json` nhưng nằm trong bộ test và được đếm là test đạt
- **Thấy lúc**: GĐ7 plan harvest (nghiệm thu / phản biện)
- **Ở đâu**: `workspace/tests/Shopee.Core.Tests/PdpCleanGoldenTests.cs:113-125`
- **Bằng chứng**: nghiệm thu GĐ7 — chỉ chạy khi đặt `HARVEST_PDP_GOLDEN_WRITE=1`.
- **Vì sao không sửa ngay**: thấp.

### P-20261118-13 · [MỞ] · VỪA — App Harvest chưa kiểm extension đã có quyền tới Hub chưa trước khi chạy — Hub URL khác mặc định mà chưa cấp quyền thì ext dồn mục vào hàng đợi "Chưa cấp quyền truy cập", job vẫn chạy
- **Thấy lúc**: GĐ7.1 plan harvest (kiểm nối Hub)
- **Ở đâu**: `workspace/extensions/shopee-harvest/background.js:1012`
- **Bằng chứng**: GĐ7.1 — `hasHubPermission` chỉ dùng ở đường gửi của hàng đợi; màn Kết nối Hub mới chỉ nhắc cấp quyền.
- **Vì sao không sửa ngay**: cần thêm RPC hỏi quyền trước khi chạy.

### P-20261118-14 · [MỞ] · NHẸ — Máy chỉ chạy Harvest (init chỉ-client) không hiện trong fleet trên Hub và không nhận lệnh cập nhật app qua heartbeat
- **Thấy lúc**: GĐ7.1 plan harvest (kiểm nối Hub)
- **Ở đâu**: `workspace/src/Shopee.Core/Coordination/CoordinationRuntime.cs` (`ClientOnly`)
- **Bằng chứng**: GĐ7.1 — đánh đổi có chủ ý để Harvest không tranh việc BigSeller với app Scrape cùng máy.
- **Vì sao không sửa ngay**: chưa cần.

### P-20261118-15 · [MỞ] · NHẸ — `HttpCoordinationHub.ProgressFoldOp` không còn ai đặt giá trị khác mặc định (code gần như chết)
- **Thấy lúc**: GĐ7.1 plan harvest (kiểm nối Hub)
- **Ở đâu**: `workspace/src/Shopee.Core/Coordination/HttpCoordinationHub.cs:368`
- **Bằng chứng**: đọc mã — trước GĐ7.1 chỉ Harvest đặt.
- **Vì sao không sửa ngay**: dọn sau.

### P-20261118-16 · [MỞ] · NHẸ — Chú thích check đơn nói Brave nối CDP có `navigator.webdriver=false`, đo trên Brave 157 ra `true`
- **Thấy lúc**: phản biện GĐ5b app đăng SP (2026-11-18)
- **Ở đâu**: `suite/orders/XuLyDonShopee.Core/Services/LoginBrowserBootstrap.cs:31`, `ShopeeLoginService.cs:90`
- **Bằng chứng**: Brave 157 mở `--remote-debugging-port` + `ConnectOverCDPAsync`, `page.EvaluateAsync("String(navigator.webdriver)")` → `true`.
- **Vì sao không sửa ngay**: ngoài phạm vi app đăng SP; Shopee hiện chưa chặn theo cờ này. Cần sửa chú thích hoặc tìm cách khác nếu Shopee siết.

### P-20261118-17 · [MỞ] · NHẸ — **Nghi ngờ**: Brave của app đăng SP mở mDNS `0.0.0.0:5353` (multicast LAN)
- **Thấy lúc**: phản biện GĐ5b app đăng SP (2026-11-18)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/Seller/SellerBrowserArgs.cs` (không có cờ tắt mDNS)
- **Bằng chứng**: `netstat -ano` thấy `UDP 0.0.0.0:5353` thuộc PID Brave chính ở chế độ Login; chưa đo chế độ thường. Chỉ trong LAN, không ra internet.
- **Vì sao không sửa ngay**: chưa chứng minh là rò IP ra ngoài; cần đo thêm.

### P-20261118-18 · [MỞ] · VỪA — **Nghi ngờ**: app check đơn nhận cookie giữ chỗ `-` là đã đăng nhập
- **Thấy lúc**: phản biện vòng 2 GĐ5b app đăng SP (2026-11-18)
- **Ở đâu**: `suite/orders/XuLyDonShopee.Core/Services/ShopeeLoginCookies.cs:17-19`
- **Bằng chứng**: predicate chỉ là `!string.IsNullOrEmpty(c.Value)`; `workspace/src/Shopee.Core/Accounts/ShopeeAuth.cs:116-121` và plan 2026-07-30 loại `-` và giá trị ngắn. Shopee đặt `SPC_U=-`/`SPC_EC=-` khi chưa đăng nhập (đã tái hiện trên Brave thật ở app đăng SP).
- **Vì sao không sửa ngay**: ngoài phạm vi app đăng SP; chưa dựng ca trên luồng check đơn thật.

### P-20261118-19 · [MỞ] · NHẸ — **Nghi ngờ**: `BigSellerStore.Load` nuốt lỗi đọc mà vẫn cập nhật `_lastWriteUtc` → một lần đọc trượt làm store rỗng tới khi file đổi lần sau
- **Thấy lúc**: phản biện GĐ5c app đăng SP (2026-11-18)
- **Ở đâu**: `workspace/src/Shopee.Core/BigSeller/BigSellerStore.cs:76-97`
- **Bằng chứng**: đọc mã; chưa dựng ca đua thật. Ảnh hưởng mọi app dùng store (Scrape/Update/Harvest/Upload).
- **Vì sao không sửa ngay**: Core dùng chung, ngoài phạm vi GĐ5c; app Upload tự đọc lại một lần để né.

### P-20261119-1 · [MỞ] · NHẸ — `LoginRateLimit.IpOf` tin `CF-Connecting-IP` từ mọi nguồn
- **Thấy lúc**: GĐ9 Hub app đăng SP (2026-11-19)
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Auth/LoginRateLimit.cs:52-58`
- **Bằng chứng**: hàm không kiểm `RemoteIpAddress` là loopback trước khi tin header. Đã kiểm VPS: `ASPNETCORE_URLS=http://127.0.0.1:8088`, cổng chỉ nghe loopback ⇒ chỉ cloudflared gọi được, rủi ro thực tế thấp.
- **Vì sao không sửa ngay**: ngoài phạm vi; route `/api/v/…` mới đã dùng luật chặt (chỉ tin từ loopback).

### P-20261120-1 · [MỞ] · VỪA — Extension đồng bộ SP Seller Centre không có trong thư mục cài app
- **Thấy lúc**: GĐ10 app đăng SP (2026-11-20)
- **Ở đâu**: `workspace/src/Shopee.Upload/Shopee.Upload.csproj` (không có `Content`/`None` cho `extensions\shopee-seller-sync`)
- **Bằng chứng**: Harvest có copy extension vào thư mục publish, `shopee-seller-sync` thì không ⇒ user phải nạp extension từ thư mục repo.
- **Vì sao không sửa ngay**: ngoài phạm vi GĐ10 (đóng gói cài đặt).

### P-20261120-2 · [MỞ] · NHẸ — Smoke test XAML của Upload phải set `Application.ResourceAssembly` bằng reflection
- **Thấy lúc**: GĐ10 app đăng SP (2026-11-20)
- **Ở đâu**: `workspace/src/Shopee.Upload/MainWindow.xaml:11` (icon pack URI)
- **Bằng chứng**: dưới xUnit `ResourceAssembly` là testhost ⇒ `Cannot locate resource 'assets/app-icon.ico'` khi dựng `MainWindow` trong test.
- **Vì sao không sửa ngay**: chỉ ảnh hưởng việc viết test giao diện.

### P-20261120-3 · [MỞ] · VỪA — `Shopee.Upload.Tests` không có trong `ShopeeWorkspace.sln`
- **Thấy lúc**: GĐ10 app đăng SP (2026-11-20)
- **Ở đâu**: `workspace/ShopeeWorkspace.sln`
- **Bằng chứng**: `grep -c Shopee.Upload.Tests` ra 0; build sln xong chạy `dotnet test --no-build` cho Upload báo 2 lỗi giả do DLL cũ, build lại riêng project thì 168/168.
- **Vì sao không sửa ngay**: ngoài phạm vi GĐ10 (cấu trúc solution).

### P-20261120-4 · [MỞ] · VỪA — Sổ SKU đã xuất (`exported_sku`) chỉ nằm trên từng máy
- **Thấy lúc**: phản biện GĐ10 app đăng SP (2026-11-20)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/Images/UploadStore.cs` (bảng trong `upload.db` cục bộ)
- **Bằng chứng**: hai máy cùng xuất cho một shop thì không thấy lượt của nhau ⇒ chống trùng chỉ dựa vào Hub cho phần đã đồng bộ. Giới hạn thiết kế, không phải lỗi code.
- **Vì sao không sửa ngay**: hiện chỉ một máy xuất; muốn chung thì phải đẩy sổ lên Hub.

### P-20261120-5 · [MỞ] · NHẸ — **Nghi ngờ**: service worker MV3 của extension đồng bộ có thể bị dừng giữa lúc gửi các phần lâu
- **Thấy lúc**: phản biện GĐ10 app đăng SP (2026-11-20)
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/background.js:28`
- **Bằng chứng**: mỗi phần chờ tối đa 60 giây; chưa dựng được. Nếu xảy ra Hub chỉ không chốt lượt (409), không hỏng dữ liệu.
- **Vì sao không sửa ngay**: chưa dựng được ca.

### P-20261120-6 · [MỞ] · NHẸ — Bản ShopeeUpload đang cài không mở được `upload.db` sau khi bản mới nâng lên v6
- **Thấy lúc**: phản biện vòng 2 GĐ10 app đăng SP (2026-11-20)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/Images/UploadStore.cs` (luật nâng schema một chiều, báo "chỉ hiểu tới v5")
- **Bằng chứng**: bản cài ở `%LOCALAPPDATA%\Programs\ShopeeUpload` dùng chung `upload.db`; chạy bản mới một lần là DB lên v6, bản cũ từ chối mở. Có từ trước GĐ10.
- **Vì sao không sửa ngay**: chỉ cần cài đè bản mới; ngoài phạm vi.

### P-20261120-7 · [MỞ] · NHẸ — Hộp "Lượt này không đẩy lên Shopee" khi Hub lỗi vẫn ghi "Số SKU THỰC SỰ được mở chặn"
- **Thấy lúc**: nghiệm thu vòng 5 GĐ10 (2026-11-20)
- **Ở đâu**: `workspace/src/Shopee.Upload/MainViewModel.Export.cs` (`MarkBatchNotPushedAsync`), `MassUploadExporter.cs` (`PreviewUnblockBatchAsync`)
- **Bằng chứng**: khi `HubError != null` số này là cận trên (coi Hub chưa thấy SKU nào); câu "Không hỏi được Hub" nằm riêng phía trên. Nên ghi "tối đa".
- **Vì sao không sửa ngay**: chỉ là câu chữ, hướng sai là chặn thừa.

### P-20261120-8 · [MỞ] · NHẸ — **Nghi ngờ**: lượt lỗi mà không xoá được file thì sổ vẫn bị xoá dòng
- **Thấy lúc**: nghiệm thu vòng 5 GĐ10 (2026-11-20)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/Export/MassUploadExporter.cs` (nhánh catch: `TryDeleteFile` rồi `DeleteExportedSkusOfBatchAsync`)
- **Bằng chứng**: suy từ thứ tự trong catch; thông điệp có dặn xoá tay. Nếu user bỏ sót file rồi đẩy lên thì sổ không chặn. Chưa dựng ca.
- **Vì sao không sửa ngay**: chưa dựng được; cần quyết giữ dòng sổ khi xoá file lỗi.

### P-20261120-9 · [MỞ] · NHẸ — README extension đồng bộ còn tả giao diện cũ
- **Thấy lúc**: tổng hợp GĐ10 (2026-11-20)
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/README.md` (mục "Dùng" bước 4, luật "quá 5%")
- **Bằng chứng**: còn ghi tab "SP trên Shopee" (đã chuyển sang màn "Đồng bộ Shopee") và "quá 5% SP không đọc được SKU" (nay là max(5, 5%) và chỉ tính SP thiếu khoá SKU).
- **Vì sao không sửa ngay**: tài liệu; sửa cùng lượt commit GĐ10.

### P-20261120-10 · [MỞ] · NHẸ — Đọc bản nháp thiếu `page_info.total` thì không có chốt "đọc đủ"
- **Thấy lúc**: phản biện GĐ14 (2026-11-20)
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/sync-core.js:266-274` (`collectDrafts` / `checkComplete`)
- **Bằng chứng**: `total === null` thì cả hai nhánh kiểm bị bỏ qua; chỉ còn luật "đọc tới trang ngắn". Có từ GĐ10, dùng chung cho đồng bộ và xoá.
- **Vì sao không sửa ngay**: Shopee hiện có trả `total`; cần dữ liệu thật để quyết luật thay thế.

### P-20261120-11 · [MỞ] · VỪA — Chốt "đọc đủ" danh sách live trong luồng xoá bản nháp chưa có test
- **Thấy lúc**: nghiệm thu lại GĐ14 (2026-11-20)
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/sync-core.js:506-507` (`checkComplete("live_all")`, `checkReadableIds(live)`)
- **Bằng chứng**: bỏ hai dòng này thì 95 test vẫn xanh (đột biến N6/M18/N7). Code hiện đúng; nếu sau này bị sửa hỏng thì live đọc thiếu có thể để lọt bản nháp trùng id live vào kế hoạch xoá.
- **Vì sao không sửa ngay**: chỉ thiếu test, hành vi đã đúng; gộp vào lượt sửa extension kế tiếp.

### P-20261120-12 · [MỞ] · NHẸ — F5 giữa lúc xoá bản nháp thì khoá chung giữ tới 120 giây
- **Thấy lúc**: nghiệm thu lại GĐ14 (2026-11-20)
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/background.js:17`, `lock.js:27`
- **Bằng chứng**: chỉ `tabs.onRemoved` nhả khoá ngay; F5 thì phải chờ hết TTL, trong lúc đó bấm Xoá/Đồng bộ báo "đang chạy ở tab khác". README chưa nhắc. Cùng đợt: `prepareDelete` bỏ kiểm `busy` không test nào bắt; `popup.js` chưa có test; `clearInterval` heartbeat chưa có test.
- **Vì sao không sửa ngay**: không gây xoá sai; ghi lại để sửa cùng lượt sau.

### P-20261125-1 · [MỞ] · NẶNG — Khoảng 1.271 SP cào trước GĐ8 chưa có ảnh/video trên máy cào; app đăng SP vẫn phải lấy ảnh từ kho `source-images` trên Hub (2,9 GB), kho này chưa dọn được
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: kho `source-images` + endpoint GĐ9 trên Hub; `workspace/src/Shopee.Core/Harvest/HarvestMediaService.cs`
- **Bằng chứng**: truy vấn chỉ đọc DB Hub — các SP có `harvested_at` trước GĐ8 không có thư mục `<imagesDir>\<itemId>`.
- **Vì sao không sửa ngay**: chờ user quyết có tải bù không; nếu không bù phải báo phiên app đăng SP.

### P-20261125-2 · [MỞ] · VỪA — **Nghi ngờ**: mỗi job media ghi lại toàn bộ `media-queue.json` → số byte ghi đĩa tăng bậc hai khi hàng đợi lớn (tới 5000 job)
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: `workspace/src/Shopee.Core/Harvest/HarvestMediaService.cs` (đường lưu hàng đợi dưới `_saveLock`)
- **Bằng chứng**: phản biện GĐ8.4 — ước lượng theo code, chưa đo.
- **Vì sao không sửa ngay**: cần đo khi chạy thật trước khi đổi sang ghi nối / nhật ký.

### P-20261125-3 · [MỞ] · VỪA — **Nghi ngờ**: CDN chặn kéo dài thì job video không bao giờ bị bỏ (breaker chỉ hoãn) → hàng đợi chạm `MaxJobs` 5000 và chặn SP mới
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: `workspace/src/Shopee.Core/Harvest/HarvestMediaService.cs` (`_lastVideoOkAt`, `MaxJobs`)
- **Bằng chứng**: phản biện GĐ8.4 — đọc code.
- **Vì sao không sửa ngay**: chưa dựng ca thật.

### P-20261125-4 · [MỞ] · NHẸ — SP chỉ có link video mà không có mã (`vid`/`video_id`): file `.json` không có mã nên app đăng SP không xác minh được (bỏ qua, tốn băng thông) và đổi video không phát hiện được
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: `workspace/src/Shopee.Core/Harvest/LocalMediaFiles.cs` (`VideoKey`, `SameVideoId`)
- **Bằng chứng**: quét Hub chỉ đọc — 1/730 SP có video không có mã dùng được.
- **Vì sao không sửa ngay**: theo luật chung với phiên app đăng SP: thiếu mã = không so được (bảo thủ).

### P-20261125-5 · [MỞ] · NHẸ — Lỗi IO lúc đọc `<itemId>.json` (file bị khoá) bị coi như file hỏng; `IsStale` xét `VideoId is null` thay vì `VideoKey`; `.none.json` lạc có thể nằm cạnh cặp đầy đủ thiếu mã
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: `workspace/src/Shopee.Core/Harvest/LocalMediaFiles.cs` (`VideoMeta.TryReadComplete`, `VideoPair.IsStale`)
- **Bằng chứng**: nghiệm thu / phản biện GĐ8.4 — đọc code.
- **Vì sao không sửa ngay**: ca biên, app vẫn tin `.json` khi có cả hai.

### P-20261125-6 · [MỞ] · NHẸ — Cào lại làm lặp việc với video đã bỏ vì 404 / `hostDenied` / `attempts`; một lần 404 trên mỗi link gần như bỏ vĩnh viễn; ca biên none bị xoá rồi job bị gỡ thì SP về "đang chờ" mà không ai làm
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: `workspace/src/Shopee.Core/Harvest/HarvestVideoSaver.cs` (~110), `workspace/src/Shopee.Core/Harvest/HarvestMediaService.cs` (`GiveUpVideo`)
- **Bằng chứng**: phản biện GĐ8.4 — **nghi ngờ** phần ca biên, chưa dựng.
- **Vì sao không sửa ngay**: theo dõi số "video lỗi" khi chạy thật.

### P-20261125-7 · [MỞ] · NHẸ — `NeedsNetwork` đọc đĩa cho từng job mỗi vòng (O(n²) khi hàng đợi lớn); `SameMediaAs` so `VideoUrls` dạng chuỗi thô nên host CDN xoay sẽ bị coi là đổi media
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: `workspace/src/Shopee.Core/Harvest/HarvestVideoSaver.cs` (~81), `workspace/src/Shopee.Core/Harvest/HarvestMediaPlan.cs:140`
- **Bằng chứng**: nghiệm thu / phản biện GĐ8.4 — đọc code.
- **Vì sao không sửa ngay**: chỉ tốn công, không sai dữ liệu.

### P-20261125-8 · [MỞ] · NHẸ — Dọn dẹp GĐ8: `HarvestRuntime.Media` không được Dispose; `Load` bỏ qua job không hợp lệ mà không báo; đổi `imagesDir` không dọn thư mục cũ; còn tên/docstring GĐ9 (`source-images`) cũ
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: `workspace/src/Shopee.Workspace/Infrastructure/HarvestRuntime.cs`; `workspace/src/Shopee.Core/Harvest/HarvestMediaService.cs`; `workspace/src/Shopee.Module.MultiBrave/Engine/RunnerExtensionRpc.SourceImages.cs`
- **Bằng chứng**: nghiệm thu / phản biện GĐ8–8.4.
- **Vì sao không sửa ngay**: dọn sau.

### P-20261125-9 · [MỞ] · NHẸ — Test Workspace đọc `local-media.json` thật và `D:\shopee-images` của máy chạy test
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: `workspace/tests/Shopee.Workspace.Tests/HarvestLocalMediaTests.cs`
- **Bằng chứng**: phản biện GĐ8.4 — đọc code.
- **Vì sao không sửa ngay**: dọn hạ tầng test là việc riêng.

### P-20261125-10 · [MỞ] · NHẸ — Chạy cả bộ Core.Tests đôi khi treo; `HarvestOutboxWorkerTests` chạy ~5 phút
- **Thấy lúc**: GĐ7.3 + GĐ8–8.4 plan harvest (lưu ảnh/video về máy cào)
- **Ở đâu**: `workspace/tests/Shopee.Core.Tests/HarvestOutboxWorkerTests.cs`
- **Bằng chứng**: gặp ở các vòng GĐ8 — phải chạy lọc `Harvest|LocalMedia|Pdp` và tách riêng OutboxWorker (47 đạt).
- **Vì sao không sửa ngay**: dọn hạ tầng test là việc riêng.

### P-20261125-11 · [MỞ] · NHẸ — **Nghi ngờ**: test `HarvestMediaServiceTests.LuotAnh_LamHetViec_GhiSoLieuCongDon_ViecXongRoiHang_FileHangDoiRong` chập chờn khi máy bận
- **Thấy lúc**: phiên app đăng SP chạy đủ `Shopee.Core.Tests` (2026-11-25)
- **Ở đâu**: `workspace/tests/Shopee.Core.Tests/HarvestMediaServiceTests.cs`
- **Bằng chứng**: đỏ 1 lần trong một lượt chạy kéo dài 19 phút (thường ~2,5 phút); chạy riêng lại 69/69 xanh, chưa dựng lại được.
- **Vì sao không sửa ngay**: chưa tái hiện; nghi phụ thuộc thời gian/độ trễ máy.

### P-20261125-12 · [MỞ] · VỪA — Backup đêm của Hub chép nguyên `files/` (11 GB, gần hết là `files/videos`) mỗi ngày: 2 bản giữ lại chiếm 22 GB trên VPS, mỗi lần chạy ghi lại 11 GB
- **Thấy lúc**: kiểm VPS đầy (2026-11-25)
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Services/MaintenanceService.cs:81-108` (`Backup`, `CopyDir`)
- **Bằng chứng**: `du` trên VPS — `/var/lib/shopee-hub/backups/20261124` 11G, `/20261125` 11G; `files/videos` 11G (5.337 file `.mp4`, 0 file mới trong 7 ngày) — chép lại y nguyên mỗi đêm.
- **Vì sao không sửa ngay**: cần user quyết (bỏ video khỏi backup / chép bằng hard link / giữ ít bản hơn).

### P-20261125-13 · [MỞ] · NHẸ — Luật "giữ 7 bản backup mới nhất" đếm cả thư mục không phải ngày (`pg`, `pre-*`, `predelete-*`) nên thực tế chỉ giữ 2 bản ngày
- **Thấy lúc**: kiểm VPS đầy (2026-11-25)
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Services/MaintenanceService.cs:93`
- **Bằng chứng**: `backups/` có 5 thư mục không phải ngày + 2 thư mục ngày = đúng 7; sắp xếp giảm dần theo tên thì chữ đứng trước số nên bản ngày cũ nhất bị xoá trước.
- **Vì sao không sửa ngay**: ngoài phạm vi; hiện vô tình lại giúp đỡ tốn đĩa.

### P-20261125-14 · [MỞ] · NHẸ — Test ghi vào thư mục video THẬT của máy: `D:\shopee-videos\424242.none.json` (itemId giả của test)
- **Thấy lúc**: kiểm ảnh/video trên máy (2026-11-25)
- **Ở đâu**: test Harvest đọc `local-media.json` / thư mục mặc định thật (cùng gốc với P-20261125-9)
- **Bằng chứng**: file 118 byte tạo 2026-11-25 03:44, itemId 424242 không phải SP thật.
- **Vì sao không sửa ngay**: vô hại (không SP nào trùng id); dọn hạ tầng test là việc riêng.

### P-20261125-15 · [MỞ] · VỪA — Bước xoay vòng backup đêm chạy SAU snapshot + chép file: đĩa đầy thì `Backup` ném lỗi trước khi xóa bản cũ, đĩa đầy không tự thoát, thư mục ngày chép dở vẫn chiếm một suất
- **Thấy lúc**: sửa backup đêm Hub (2026-11-25)
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Services/MaintenanceService.cs:87-96`
- **Bằng chứng**: phản biện sửa backup 2026-11-25 — `VacuumInto`/`CopyDir` ném ra `catch` ngoài, khối xoay vòng không chạy.
- **Vì sao không sửa ngay**: ngoài phạm vi bản vá; nay đĩa còn trống nhiều.

### P-20261125-16 · [MỞ] · NHẸ — `catch { }` quanh vòng xóa bản backup cũ không ghi log — xóa lỗi (khóa, quyền root) lặp lại mỗi đêm không dấu vết
- **Thấy lúc**: sửa backup đêm Hub (2026-11-25)
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Services/MaintenanceService.cs:91-96`
- **Bằng chứng**: nghiệm thu + phản biện sửa backup 2026-11-25.
- **Vì sao không sửa ngay**: giữ nguyên hành vi cũ theo phạm vi.

### P-20261125-17 · [MỞ] · NHẸ — **Nghi ngờ**: restart service trong khung 03:xx UTC → backup chạy lại vào cùng thư mục ngày, `VacuumInto` đòi đích chưa tồn tại nên chỉ log "backup failed"
- **Thấy lúc**: sửa backup đêm Hub (2026-11-25)
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Services/MaintenanceService.cs:18,54-58`; `suite/server/Shopee.Hub.Web/Data/HubDatabase.cs:185`
- **Bằng chứng**: phản biện — đọc code, chưa dựng.
- **Vì sao không sửa ngay**: vô hại (bản đầu trong ngày đã có).

### P-20261125-18 · [MỞ] · NHẸ — Backup đêm nay không có `files/videos` nhưng `hub.db` trong backup vẫn có dòng manifest `videos/%` → khôi phục bằng cách thay cả `files/` sẽ ra manifest lệch blob (video 404, nút "Đẩy video" tưởng đã có)
- **Thấy lúc**: sửa backup đêm Hub (2026-11-25)
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Services/MaintenanceService.cs:87-88`; `workspace/src/Shopee.Core/Scrape/HubVideoBulkPush.cs:79-105`
- **Bằng chứng**: phản biện sửa backup 2026-11-25; không có code tự khôi phục.
- **Vì sao không sửa ngay**: rủi ro chấp nhận; khi khôi phục tay: giữ `files/videos` hiện có hoặc `DELETE FROM files WHERE name LIKE 'videos/%'`.

### P-20261125-19 · [MỞ] · NHẸ — Mapper tách cụm giá: hai cụm đông bằng nhau thì giữ cụm RẺ
- **Thấy lúc**: phản biện GĐ8d app đăng SP (2026-11-25)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/MassUploadMapper.cs:357-361`
- **Bằng chứng**: `n > bestCount` giữ `lo` nhỏ nhất khi hoà; model [5.000, 100.000] chỉ còn phân loại 5.000. Có từ trước GĐ8d.
- **Vì sao không sửa ngay**: ngoài phạm vi GĐ8d; cần chốt luật chọn cụm.

### P-20261125-20 · [MỞ] · NHẸ — Hàm bỏ dấu `Fold` có 4 bản riêng trong Core
- **Thấy lúc**: GĐ8d app đăng SP (2026-11-25)
- **Ở đâu**: `ImportShopMatcher`, `ImportPostClickClassifier`, `ProductLimitToastClassifier` (`workspace/src/Shopee.Core/BigSeller/`), `workspace/src/Shopee.Core/MassUpload/Export/ExportSourceEdits.cs`
- **Bằng chứng**: cùng việc bỏ dấu + `đ→d`, viết lại 4 lần; sửa luật một chỗ dễ lệch chỗ khác.
- **Vì sao không sửa ngay**: dọn mã, không đổi hành vi.

### P-20261126-1 · [MỞ] · VỪA — Cách tính mới của ô "Bỏ SP / phân loại hết hàng" (cụm giá chấm theo dòng còn hàng, ma trận duyệt tập con) mới CHỈ áp cho SP có ít nhất 1 phân loại hết — user muốn test kỹ hơn rồi chọn lại có áp cho mọi SP không
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/MassUploadMapper.cs` (`SolveOutOfStock`, `CompleteMatrix`, cụm tỉ lệ giá)
- **Bằng chứng**: phản biện vòng 3 — SP không có phân loại hết, bật cách mới khác cách cũ ở 5.256–10.941/20.000 ca ngẫu nhiên; không ca nào ra ít dòng hơn; 2.351/20.000 ca cách cũ bỏ cả SP ("không dựng được ma trận") mà cách mới xuất được; có ca cùng số dòng nhưng giữ nhóm giá khác (10k thay vì 100k).
- **Vì sao không sửa ngay**: user chốt 2026-11-26: tạm chỉ áp cho SP có hết hàng, note lại để test kỹ và chọn lại.

### P-20261126-2 · [MỞ] · VỪA — Model trùng tổ hợp (`tier_index` trùng): model còn hàng thay model hết mà không xét cụm tỉ lệ giá → bị cụm loại, ô thủng, ma trận bỏ cả lựa chọn còn hàng
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/MassUploadMapper.cs` (~485, chống trùng trong `RunPlan`)
- **Bằng chứng**: phản biện vòng 3 — ca 2×2 giá 100k, ô Q0/R0 model hết 100k + model còn 900k: tắt 4 dòng (3 còn), bật 2 dòng; quét ngẫu nhiên 7/60.000 ca vi phạm "bật ≥ tắt", đều có trùng. Hub: 1/1.271 SP đã cào có tổ hợp trùng.
- **Vì sao không sửa ngay**: dữ liệu thật rất hiếm; hướng sửa: giữ mọi ứng viên của ô sang bước cụm giá.

### P-20261126-3 · [MỞ] · VỪA — SP bị bỏ vì hết hàng vẫn đi hết đường ảnh (hỏi Hub, tải/chờ ảnh CDN) trước khi mapper bỏ
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/Export/MassUploadExporter.cs` (bước ảnh ~448–500, trước "6. Map")
- **Bằng chứng**: dev / nghiệm thu / phản biện vòng 1 — đọc luồng gọi; số đếm không sai, chỉ tốn thời gian và hạn mức CDN.
- **Vì sao không sửa ngay**: tối ưu riêng: lọc sớm SP mọi model `has_stock=false` trước bước ảnh.

### P-20261126-4 · [MỞ] · NHẸ — **Nghi ngờ**: chưa kiểm Shopee Seller Centre có nhận file mass upload có dòng `ps_stock = 0` lẫn dòng khác không
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/MassUploadMapper.cs` (ghi tồn 0 cho tổ hợp hết lẻ của SP 2 nhóm)
- **Bằng chứng**: mẫu `basic.xlsx` ghi `ps_stock|0|1` (số, không bắt buộc), plan cột L 0–999.999, validate nội bộ nhận 0 — chưa có lần upload thật.
- **Vì sao không sửa ngay**: cần một lần upload thật để xác nhận.

### P-20261126-5 · [MỞ] · NHẸ — Kiểm giá sửa từ Excel nguồn (`tooLow`) đếm cả model sắp bị bỏ vì hết hàng → cả SP quay về giá cào
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/Export/ExportSourceEdits.cs:220-223`
- **Bằng chứng**: phản biện vòng 1 — đọc code: model hết 50k + model 200k, chênh −50k → model hết ra 0 < MinPrice; có cảnh báo trong báo cáo. Chưa chạy ca.
- **Vì sao không sửa ngay**: nằm ở phần GĐ8d, ngoài phạm vi.

### P-20261126-6 · [MỞ] · NHẸ — Cắt trần số lựa chọn chạy trước lọc giá: lựa chọn chỉ có model giá ngoài khoảng (vd giá 0) vẫn chiếm chỗ trong trần 20/50, lựa chọn hợp lệ phía sau mất oan (có từ trước, cả bật lẫn tắt)
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/MassUploadMapper.cs` (~447–463)
- **Bằng chứng**: phản biện vòng 3 — suy từ code: 1 nhóm 25 lựa chọn, 3 đầu giá 0 → 17 dòng thay vì 20.
- **Vì sao không sửa ngay**: hành vi cũ của mapper, ngoài phạm vi tính năng hết hàng.

### P-20261126-7 · [MỞ] · NHẸ — `GreedyMatrix` (đường cũ) ưu tiên bỏ cả cột nhóm 2 và có khi bỏ SP "không dựng được ma trận" dù vẫn có ma trận đủ tổ hợp
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/MassUploadMapper.cs` (~686–713)
- **Bằng chứng**: phản biện vòng 2–3 — 2.351/20.000 ca ngẫu nhiên đường cũ bỏ SP mà cách mới xuất được.
- **Vì sao không sửa ngay**: gắn với P-20261126-1 — chờ user chọn lại sau khi test kỹ.

### P-20261126-8 · [MỞ] · NHẸ — Tồn kho mặc định của tài khoản cho phép = 0 → mọi SP xuất ra toàn tồn 0
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/MassUploadMapper.cs:217`, `workspace/src/Shopee.Core/MassUpload/Seller/SellerAccount.cs:126`
- **Bằng chứng**: phản biện vòng 1 — điều kiện chỉ chặn `< 0 or > 999_999`.
- **Vì sao không sửa ngay**: ngoài phạm vi; cần user quyết có chặn 0 không.

### P-20261126-9 · [MỞ] · NHẸ — `workspace/ShopeeWorkspace.sln` không chứa `Shopee.Upload` và `Shopee.Upload.Tests` → build solution không bắt lỗi app đăng SP
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/ShopeeWorkspace.sln`
- **Bằng chứng**: `grep -c "Shopee.Upload" ShopeeWorkspace.sln` = 0; mọi vòng phải build/test Upload riêng.
- **Vì sao không sửa ngay**: dọn hạ tầng build là việc riêng.

### P-20261126-10 · [MỞ] · NHẸ — Fake `FakeExport` / `FakePrompts` / `NoImportPrompts` bị chép ở hai file test Upload — thêm member vào interface phải sửa hai chỗ
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/tests/Shopee.Upload.Tests/MainViewModelExportTests.cs`, `workspace/tests/Shopee.Upload.Tests/MainViewModelDropOutOfStockTests.cs`
- **Bằng chứng**: dev vòng 2 — file test mới không được sửa file cũ (phiên khác đang sửa) nên phải chép fake.
- **Vì sao không sửa ngay**: dọn khi không còn phiên khác sửa file test Export.

### P-20261126-11 · [MỞ] · NHẸ — Cổng "chỉ áp cách tính mới cho SP có hết hàng" đếm cả model hỏng (chỉ số tier ngoài tầm) có `has_stock=false`
- **Thấy lúc**: tính năng "Bỏ SP / phân loại hết hàng" khi xuất mass upload (2026-11-26)
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/MassUploadMapper.cs:103`
- **Bằng chứng**: dev — lưới 3×2 mọi `has_stock` null + model `[99,0]` giá 100k `false`: bật ra Màu 0/Size 0-1, tắt ra Màu 1-2/Size 0.
- **Vì sao không sửa ngay**: model hỏng vốn không ra dòng, dữ liệu thật gần như không có; nếu cần thì lọc cổng qua cùng điều kiện `ValidModels`.

### P-20261126-12 · [MỞ] · VỪA — Bộ đủ `Shopee.Core.Tests` treo/lỗi ở test Harvest/IO khác nhau mỗi lần khi máy có tiến trình chạy song song
- **Thấy lúc**: nghiệm thu GĐ15 đợt 1 (`workspace/plans/2026-11-17-app-dang-sp-shopee-mass-upload.md`), 2026-11-26
- **Ở đâu**: `workspace/tests/Shopee.Core.Tests/JsonAtomicFileTests.cs` (`Save_HaiLuongCungGhiMotFile_CaHaiThanhCong_KhongMatFile`), `HarvestMediaServiceTests.cs:143`, `LocalMediaSettingsTests.cs:222`, `HarvestOutboxTests.Busy_TuThuLaiTrongNganSach_QuaThiNem`, `CdpTargetsTests.TryListTargetsAsync_KhongCoBrave_TraRong_KhongNem`
- **Bằng chứng**: 5 lần chạy đủ bộ (lúc đó `ShopeeHarvest` và một testhost khác đang chạy): lần thì Failed 3, lần thì "Test host process crashed", lần thì kẹt 8 phút rồi bị blame giết. Test lỗi khác nhau mỗi lần, chạy riêng thì xanh. Có một lần chạy đủ xanh (2223 pass). **Nghi ngờ**: test nhạy với khoá file / thời gian khi CPU bị chiếm. Hang dump: scratchpad phiên GĐ15 (`blame\…hangdump.dmp`). Bản HEAD sạch `f6482f0` (chưa có GĐ15, chạy bằng `git archive`) chạy hết bộ, không sập, nhưng mất 1 giờ 1 phút và ra `Failed 2, Passed 2148`: một test đỏ là `LocalMediaSettingsTests.FileBiKhoaTam_ThuLaiNganRoiDocDuoc_KhongBaoLoi` (mong `G:\moi`, nhận `D:\shopee-images`; có thể do máy không có ổ G), test còn lại không đọc được tên. Vậy test đỏ đã có từ trước GĐ15. Việc host sập trên cây làm việc thì chưa tách được: do chạy song song hay do thay đổi trong cây. Khi máy yên (tắt `ShopeeHarvest`, không phiên nào chạy test) thì chạy lại đủ bộ một lần.
- **Vì sao không sửa ngay**: ngoài phạm vi GĐ15

### P-20261126-13 · [MỞ] · VỪA — Quét đơn chỉ lật tối đa 10 trang → app check đơn ngừng lâu thì đơn vượt trần không bao giờ lên Hub
- **Thấy lúc**: phản biện GĐ15 đợt 1 (nguồn "bán được" = đơn trên Hub), 2026-11-26
- **Ở đâu**: `suite/extensions/shopee-orders/constants.js:11` (`MAX_ORDER_PAGES = 10`), `suite/extensions/shopee-orders/flow-orders.js:65`
- **Bằng chứng**: vòng `while (pageNo < MAX_ORDER_PAGES)`. Có hơn 10 trang đơn tồn khi app chạy lại thì phần dư bị bỏ, không có cảnh báo. Đơn đọc được đều có `first_seen_at` ≈ lúc chạy lại, nên cảnh báo khoảng trống của GĐ15 cũng không bắt được. Chưa đếm trên Hub thật xem đã có lượt nào chạm trần chưa (đã ghi vào danh sách chặn của GĐ15 đợt 2).
- **Vì sao không sửa ngay**: thuộc app check đơn, GĐ15 không đụng `suite/orders`

### P-20261126-14 · [MỞ] · VỪA — Một shop thật có thể có từ 2 dòng `shops` trên Hub (username là email subaccount và là `shop_login`), phép gộp không gộp được
- **Thấy lúc**: phản biện GĐ15 đợt 1, 2026-11-26
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Data/HubDatabase.Shops.cs:43-70` (`MergeDuplicateShopsOnce`), `suite/suite/Shopee.Suite/Infrastructure/OrdersModuleHost.HubPush.cs:43-44` (`ResolveShopUsername` khi `ShopLogin` rỗng)
- **Bằng chứng**: comment của hàm gộp mô tả đúng nguyên nhân (fallback lấy tạm email), nhưng SQL chỉ `GROUP BY LOWER(TRIM(username))`. **Nghi ngờ**, chưa đếm trên DB thật. Ảnh hưởng GĐ15: ghép một dòng sẽ thiếu đơn của dòng kia.
- **Vì sao không sửa ngay**: ngoài phạm vi GĐ15

### P-20261126-15 · [MỞ] · NHỎ — Hub đặt `shops.name` bằng username, nên tên "shop check đơn" hiện ra là tên đăng nhập
- **Thấy lúc**: phản biện GĐ15 đợt 1 (gợi ý ghép theo tên hay trượt), 2026-11-26
- **Ở đâu**: `suite/suite/Shopee.Suite/Infrastructure/OrdersModuleHost.HubPush.cs:49-50`
- **Bằng chứng**: `ShopName = shopUsername`
- **Vì sao không sửa ngay**: ngoài phạm vi GĐ15

### P-20261126-16 · [MỞ] · NHỎ — Chữ "Shopee Upload" vẫn hiện ngoài cửa sổ app sau khi đổi tên thành "Shopee Product Man"
- **Thấy lúc**: GĐ15 đợt 1 (đổi tên app), 2026-11-26
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/Seller/ProxyAuthExtension.cs:43,58` (tên extension proxy, thấy trong trang extension của Brave), `workspace/extensions/shopee-seller-sync/manifest.json:5`, `workspace/extensions/shopee-seller-sync/README.md` (dòng 3, 32)
- **Bằng chứng**: `grep -rn "Shopee Upload"`
- **Vì sao không sửa ngay**: user chỉ yêu cầu thanh tiêu đề; đợt 1 không đụng extension

### P-20261126-17 · [MỞ] · NHỎ — `dotnet` trong PATH của máy dev không có SDK
- **Thấy lúc**: build GĐ15 đợt 1, 2026-11-26
- **Ở đâu**: máy dev — `C:\Program Files\dotnet\dotnet.exe` (đứng trước trong PATH) không có SDK; SDK 8.0.423/424 nằm ở `%LOCALAPPDATA%\Microsoft\dotnet` (`DOTNET_ROOT`)
- **Bằng chứng**: `dotnet build` báo "No .NET SDKs were found"; gọi bằng đường dẫn đầy đủ thì chạy
- **Vì sao không sửa ngay**: cấu hình máy, không phải code

### P-20261126-18 · [MỞ] · NHỎ — Route legacy `GET /api/shops` không còn consumer
- **Thấy lúc**: GĐ15 đợt 1 (thêm route mới `GET /api/seller-shops/orders-shops`), 2026-11-26
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Api/ClientApiEndpoints.cs:282`
- **Bằng chứng**: mỗi lần gọi ghi `LogWarning` "legacy endpoint hit"; comment ghi "HẾT consumer, đang soak trước khi gỡ"
- **Vì sao không sửa ngay**: ngoài phạm vi GĐ15

### P-20261126-19 · [MỞ] · NHỎ — Tính "bán gần nhất" bỏ qua khoá `sku` thật của từng SP trong `items_json`
- **Thấy lúc**: phản biện vòng 3 của GĐ15 đợt 1, 2026-11-26
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Services/SellerShopSalesCalc.cs` (`SkuCuaDon`, comment dòng ~91); `SanPhamDonParser.cs:10,38-39`
- **Bằng chứng**: SKU của đơn chỉ lấy từ `ExtractSku(tên)`. SP có tên không chứa SKU đã bị gắn `NameSkuMismatch` và không bị lọc ra, nên bộ lọc vẫn an toàn nhưng bỏ sót. Phải kiểm `sku` đó là SKU cha hay SKU phân loại rồi mới dùng.
- **Vì sao không sửa ngay**: cải thiện độ phủ, không phải lỗi an toàn; để cân nhắc ở đợt 2

### P-20261126-20 · [MỞ] · VỪA — Test debounce "Tự nhập" chập chờn
- **Thấy lúc**: đổi radio chọn màn thành tab (GĐ15), 2026-11-26
- **Ở đâu**: `workspace/tests/Shopee.Upload.Tests/MainViewModelProductManTests.cs:948` (`TuNhap_XoaConChuSoRoiGoLaiTrongDebounce_LuotDebounceBiHuy_KhongGoiHubVoiSoLech`)
- **Bằng chứng**: trong ngày đỏ 4 lần, chủ yếu ở lần chạy ngay sau build, với "Not found: 'trong 45 ngày'" (nhận "Chưa có số liệu bán — không lọc được…"); chạy lại phần lớn xanh. **Nghi ngờ** race giữa debounce và lượt đọc sales, chưa dựng được ca tái hiện chắc chắn
- **Vì sao không sửa ngay**: ngoài phạm vi việc đổi tab

### P-20261126-21 · [MỞ] · NHỎ — Cảnh báo "file cấu hình cũ hỏng" bị ẩn khi app mở thẳng vào màn Đồng bộ
- **Thấy lúc**: phản biện việc đổi tab, 2026-11-26
- **Ở đâu**: `workspace/src/Shopee.Upload/MainViewModel.cs:183-185` + `MainViewModel.Shopee.cs` (`ShowWarningsPanel`)
- **Bằng chứng**: màn đã lưu là ShopeeSync thì khung cảnh báo ẩn, trong khi dòng trạng thái đầu cửa sổ vẫn ghi "(xem cảnh báo)". Có từ trước (cảnh báo cũ nằm trong màn Config)
- **Vì sao không sửa ngay**: hành vi cũ, ngoài phạm vi

### P-20261126-22 · [MỞ] · NHỎ — Hai dạng trả lỗi lệch nhau giữa content và background của Seller Sync
- **Thấy lúc**: sửa thông báo lỗi khoá chung giữa các tab, 2026-11-26
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/background.js:58,63` + `content.js` (`acquireLock`)
- **Bằng chứng**: background báo lỗi bằng `{ kind:"bad", reason }`, còn các nhánh lock và catch trong content dùng `{ ok:false, error }`. Content phải đọc cả hai trường, và chỗ nào chỉ đọc `error` sẽ nuốt mất lý do (đúng lỗi vừa sửa ở acquireLock)
- **Vì sao không sửa ngay**: ngoài phạm vi, chỉ sửa chỗ hiện thông báo

### P-20261126-23 · [MỞ] · VỪA — Chạy trọn Shopee.Core.Tests bị treo hoặc crash
- **Thấy lúc**: nghiệm thu từ điển thuộc tính get_attribute_tree, 2026-11-26
- **Ở đâu**: `workspace/tests/Shopee.Core.Tests/HarvestMediaServiceTests.cs:143` (`LuotAnh_LamHetViec_...`) + `JsonAtomicFileTests.Save_HaiLuongCungGhiMotFile_CaHaiThanhCong_KhongMatFile`
- **Bằng chứng**: qua 3 lượt chạy trọn, lượt 1 fail test Harvest rồi testhost quay CPU hơn 10 phút, lượt 3 crash ở JsonAtomicFile (2176/2179). Chạy riêng từng nhóm thì đều xanh. Chưa so với HEAD sạch, nên mới là **nghi ngờ** lỗi có từ trước
- **Vì sao không sửa ngay**: ngoài phạm vi, đợt này không đụng tới hai file test đó

### P-20261126-24 · [MỞ] · NHỎ — Cây thuộc tính Shopee còn tên VN dùng chung hoặc dịch lệch nghĩa
- **Thấy lúc**: phản biện từ điển thuộc tính, 2026-11-26
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/AttributeTree.vi.json`
- **Bằng chứng**: có 27 nhóm tên VN dùng chung ở 16 thuộc tính, nhiều nhất là 100249 Flavour với 7 nhóm. Một số cặp lệch nghĩa: 100249 "Lemon" ra "Chanh dây", 100880 "Truck" ra "hiệu suất cực cao", 100702 "Art" ra "làm gốm". Đã lọc rác "nan" và 100037/175; các cặp ngoài ngành thời trang thì chưa xử lý
- **Vì sao không sửa ngay**: ngoài ngành đang bán, chỉ ghi nhận

### P-20261126-25 · [MỞ] · NHỎ — TryTranslate chỉ trả kết quả đầu tiên, mapper loại thì không thử nguồn sau
- **Thấy lúc**: phản biện vòng 2 từ điển thuộc tính, 2026-11-26
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/AttributeDictionary.cs` (`TryTranslate`) + `MassUploadMapper.cs` (`ResolveEn`)
- **Bằng chứng**: **nghi ngờ**, mới dựng trên giấy. Giả sử cột danh sách có "Cổ điển" mà không có "Retro", gặp Style "Vintage" với val_id 0. Bản gõ tay ra "Retro" và bị loại, còn bản "Cổ điển" của file sinh không bao giờ được thử. Hai mẫu đang dùng không dính ca này
- **Vì sao không sửa ngay**: chưa có ca thật

### P-20261126-26 · [MỞ] · NHỎ — Xếp "Others" xuống cuối có thể trượt khi giá trị mẫu chứa ";"
- **Thấy lúc**: nghiệm thu vòng 2 từ điển thuộc tính, 2026-11-26
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/MassUploadMapper.cs` (tập `others` so với `Replace(';', ',')` trước bước `Take`)
- **Bằng chứng**: **nghi ngờ**, mới suy ra từ code. `others` chứa giá trị trước khi thay ";", nên `Contains` có thể không khớp
- **Vì sao không sửa ngay**: chưa có ca thật

### P-20261126-27 · [MỞ] · NHỎ — Test debounce của Shopee.Upload thỉnh thoảng fail
- **Thấy lúc**: hoàn tác việc ghi Thương hiệu, 2026-11-26
- **Ở đâu**: `workspace/tests/Shopee.Upload.Tests` (`MainViewModelProductManTests.TuNhap_XoaConChuSoRoiGoLaiTrongDebounce_...`)
- **Bằng chứng**: **nghi ngờ** test phụ thuộc thời gian. Fail 1 lần ở lượt chạy đầu, chạy lại 3 lần đều pass, lượt sau không gặp lại
- **Vì sao không sửa ngay**: ngoài phạm vi, nằm ở code Upload mà đợt này không đụng

### P-20261126-28 · [ĐÓNG (sửa cùng đợt nút Hiển thị tất cả bản nháp, chưa commit, 26/11)] · VỪA — Luồng xoá bản nháp báo "chưa gửi lô nào — không xoá gì" dù đã xoá thật
- **Thấy lúc**: phản biện nút Hiển thị tất cả bản nháp, 2026-11-26
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/content.js` (nhánh `else if (r.stopped && r.remainingTotal === null)` trong `confirmDelete`)
- **Bằng chứng**: probe P1 chạy trên cả code HEAD. Có 45 bản nháp, bấm Dừng sau lô 1, lần đọc lại sau POST bị lỗi mạng, thì app báo "Đã dừng: chưa gửi lô nào — không xoá gì." Thực tế còn 25 bản nháp, tức đã xoá 20. Luồng hiển thị có điều kiện `!r.sentAny` ở nhánh tương ứng, luồng xoá thì thiếu
- **Vì sao không sửa ngay**: ngoài phạm vi, lỗi có từ trước trong luồng xoá

### P-20261126-29 · [MỞ] · NHẸ — Phiên xoá/hiển thị có thể kẹt "đang chạy" nếu render ném lỗi
- **Thấy lúc**: phản biện nút Hiển thị tất cả bản nháp, 2026-11-26
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/content.js` (`busy = true` và `begin()` đặt trước `try`, xen giữa có `render(...)`; ở cả `confirmDelete` lẫn `confirmPublish`)
- **Bằng chứng**: **nghi ngờ**, mới suy ra từ cấu trúc code, chưa dựng được ca `render` ném lỗi
- **Vì sao không sửa ngay**: ngoài phạm vi, có từ trước

### P-20261126-30 · [MỞ] · VỪA — Lệnh xoá bản nháp gửi từ isolated world, không có token chống bot
- **Thấy lúc**: phản biện cầu nối page-bridge (nút Hiển thị tất cả bản nháp), 2026-11-26
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/content.js` (`postJson = core.makePostJson(...)`) + `sync-core.js` (`makePostJson`)
- **Bằng chứng**: **nghi ngờ**. `publish_product` gửi từ content script bị HTTP 403 vì thiếu `Af-Ac-Enc-Sz-Token`, gửi từ trong trang thì HTTP 200. `delete_product` vẫn gửi từ content script, và chưa kiểm xem API này có đòi token không. Nếu có, xoá sẽ chỉ báo "HTTP 403" trơn
- **Vì sao không sửa ngay**: ngoài phạm vi; muốn sửa thì cho xoá đi qua cầu nối sau khi kiểm thật

### P-20261127-1 · [MỞ] · VỪA — Luật "khoảng trống > 7 ngày" không chặn máy check đơn chỉ bật 1 ngày/tuần
- **Thấy lúc**: phản biện vòng 4 GĐ15 đợt 2 (xoá SP đang bán), 2026-11-27
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Services/SellerShopDataWarnings.cs` (`order-gap`) + `workspace/src/Shopee.Core/MassUpload/LocSpKhongBanDuoc.cs`
- **Bằng chứng**: probe qua `SellerShopSalesCalc.Tinh` thật. N=30 với các đợt đơn ở ngày −23/−16/−9/−2 (4/30 ngày có dữ liệu) ra `warnings[]` rỗng. N=90 cứ 7 ngày có 2 đơn cũng rỗng. Hậu quả có thật hay không vẫn là **nghi ngờ**: đơn chỉ mất nếu rời "Chờ lấy hàng" trong lúc máy tắt (xem P-20261127-2)
- **Vì sao không sửa ngay**: là chuyện thiết kế ngưỡng (độ dày dữ liệu / mốc "máy còn sống"), cần user chốt. Đợt 2 tạm chấp nhận rủi ro này

### P-20261127-2 · [MỞ] · NHẸ — Đơn chỉ được lưu khi đang "Chờ lấy hàng", giả định này chưa ghi ở đâu
- **Thấy lúc**: phản biện vòng 4 GĐ15 đợt 2, 2026-11-27
- **Ở đâu**: `suite/orders/XuLyDonShopee.App/Services/OrderPersistPipeline.cs:92`
- **Bằng chứng**: `.Where(o => existing.Contains(o.OrderSn) || ShopeeShippingNav.LaChuanBiHang(o.Status))`. Đơn giao bằng kênh khác trong lúc máy tắt thì không bao giờ lên Hub, trong khi luật "không bán được" (GĐ15) dựa vào đơn trên Hub
- **Vì sao không sửa ngay**: ngoài phạm vi, không đụng app check đơn

### P-20261127-3 · [MỞ] · VỪA — Xoá SP đang bán: SP bị chuyển sang tab Vi phạm / Đã ẩn đúng lúc xoá có thể bị tính là đã xoá
- **Thấy lúc**: phản biện vòng 1 GĐ15 đợt 2, 2026-11-27
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/sync-core.js` (`rereadLiveAndDrafts`), `suite/server/Shopee.Hub.Web/Data/ProductDb.SellerShopDeletes.cs` (gỡ cứng khi `verified:true`)
- **Bằng chứng**: **nghi ngờ**. "Đã xoá" = vắng khỏi cả live lẫn bản nháp, nhưng đồng bộ không quét tab Vi phạm / Đã ẩn. Chưa có response mẫu của `delete_product` v3 nên chưa biết Shopee có ẩn thay vì xoá không. Nếu xảy ra thì SKU được xuất lại → đăng trùng
- **Vì sao không sửa ngay**: cần thử thật trên Seller Centre (xem SP đã xoá còn ở tab nào)

### P-20261127-4 · [MỞ] · NHẸ — Khoá chung giữa các tab chỉ có trong một hồ sơ trình duyệt
- **Thấy lúc**: phản biện vòng 1 + 2 GĐ15 đợt 2, 2026-11-27
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/lock.js`, upsert đồng bộ `suite/server/Shopee.Hub.Web/Data/ProductDb.SellerShops.cs`
- **Bằng chứng**: **nghi ngờ**, chỉ suy luận. Máy hoặc hồ sơ khác đọc danh sách trước khi xoá rồi đẩy lên sau khi Hub đã gỡ cứng, thì dòng SP bị tạo lại (sau đó thành `gone`) và SKU lại bị chặn xuất
- **Vì sao không sửa ngay**: ngoài phạm vi đợt 2

### P-20261127-5 · [MỞ] · NHỎ — Yêu cầu xoá `unconfirmed` không hết hạn, app không bỏ được
- **Thấy lúc**: vòng sửa 1 + nghiệm thu GĐ15 đợt 2, 2026-11-27
- **Ở đâu**: `suite/server/Shopee.Hub.Web/Data/ProductDb.SellerShopDeletes.cs` (`GetSellerShopDeleteUnconfirmedAsync`)
- **Bằng chứng**: không có TTL hay nút bỏ. Nếu extension không còn xác nhận lại được (ví dụ shop bị khoá) thì nút "Xác nhận lại" hiện mãi. Không chặn việc tạo yêu cầu mới
- **Vì sao không sửa ngay**: ngoài phạm vi, chưa có ca thật

### P-20261127-6 · [MỞ] · NHỎ — Lặt vặt extension Seller Sync thấy trong GĐ15 đợt 2
- **Thấy lúc**: nghiệm thu / code GĐ15 đợt 2, 2026-11-27
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/`
- **Bằng chứng**:
  - `deleteOutcome` bỏ qua `error` khi `code === 0` (`sync-core.js`);
  - hàng đợi `pendingDeleteResults` quá 100 mục thì bỏ mục cũ nhưng không báo user (`hub-client.js` cờ `dropped`);
  - nút Huỷ của xoá / hiển thị bản nháp trong popup vẫn hiện chữ cố định (`popup.js` `delCancel`, `pubCancel`);
  - đoạn README về cầu nối trong mục "Hiển thị tất cả bản nháp" vẫn nói bridge chỉ có 1 path.
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261127-7 · [MỞ] · NHỎ — `Shopee.Upload` không nằm trong `ShopeeWorkspace.sln`; `dotnet` trong Git Bash không thấy SDK
- **Thấy lúc**: nghiệm thu GĐ15 đợt 2, 2026-11-27
- **Ở đâu**: `workspace/ShopeeWorkspace.sln`; PATH / `DOTNET_ROOT` của máy dev
- **Bằng chứng**:
  - grep `Shopee.Upload` trong `.sln` ra 0, nên build solution không bắt lỗi biên dịch của app.
  - `dotnet` trần trong bash trỏ `C:\Program Files\dotnet` không có `sdk`; SDK thật ở `%LOCALAPPDATA%\Microsoft\dotnet`.
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261127-8 · [MỞ] · NHỎ — Test `HarvestMediaServiceTests` đỏ ngắt quãng khi chạy trọn Shopee.Core.Tests
- **Thấy lúc**: nghiệm thu đợt 2b GĐ15, 2026-11-27
- **Ở đâu**: `workspace/tests/Shopee.Core.Tests/HarvestMediaServiceTests.cs:143` (`LuotAnh_LamHetViec_…`) và `ThuMucAnhCuaMotSpBiKhoa_GhiLoiRiengSp_…`
- **Bằng chứng**: mỗi test đỏ 1 lần trong hai lần chạy trọn khác nhau. Chạy riêng cả lớp thì 69/69 xanh (3 lần). Không có thay đổi nào chưa commit trong code Harvest. **Nghi ngờ** phụ thuộc thời gian / máy bận (cùng họ với P-20261126-23)
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261127-9 · [MỞ] · VỪA — F5 / tải lại tab giữa lúc đang có lượt chạy làm kẹt khoá chung giữa các tab tới 120 giây
- **Thấy lúc**: phản biện đợt 2c GĐ15 (tải lại trang sau thao tác), 2026-11-27
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/background.js:17`, `lock.js:8`
- **Bằng chứng**: khoá chỉ được nhả khi `tabs.onRemoved`; tải lại không phát sự kiện này. Kết quả: chính tab đó bị báo "đang chạy ở tab khác" cho tới khi hết `LOCK_TTL_MS`. Đợt 2c đã chặn trường hợp do extension tự tải lại (cờ `reloading`), còn F5 tay thì vẫn có
- **Vì sao không sửa ngay**: ngoài phạm vi. Hướng sửa: background nhả khoá khi `tabs.onUpdated` báo `status: "loading"` cho đúng tab giữ khoá

### P-20261127-10 · [MỞ] · NHẸ — Lặt vặt giao diện extension sau đợt 2c
- **Thấy lúc**: phản biện đợt 2c GĐ15, 2026-11-27
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/content.js` (~984 `lBlock.hidden`), `popup.js` (~21, ~116-307)
- **Bằng chứng**:
  - Nút nổi không hiện lỗi Hub của yêu cầu xoá (ví dụ Hub chặn vì cảnh báo dữ liệu); popup thì có hiện.
  - Popup có thể kẹt dòng "Đang tải lại trang…" khi hẹn giờ tải lại bị huỷ.
  - Các nút chuẩn bị bấm trong lúc trang đang tải lại vẫn báo đỏ "F5".
  - **Nghi ngờ**: nếu Seller Centre chặn rời trang (`beforeunload`) và user bấm Huỷ, chữ kết quả đã lưu sẽ hiện nhầm ở lần vào trang sau (trong 2 phút).
- **Vì sao không sửa ngay**: nhỏ, ngoài phạm vi vòng sửa

### P-20261127-11 · [MỞ] · VỪA — Kiểu "vào thẳng banhang" chưa đi qua Hub: gương/danh bạ có thể làm lệch máy khác
- **Thấy lúc**: phản biện việc "Vào thẳng banhang cho app check đơn" (plan `plans/2026-11-27-vao-thang-banhang-check-don.md`), 2026-11-27
- **Ở đâu**: `Shopee.Suite/Infrastructure/OrdersModuleHost.Mirror.cs:145`, `server/Shopee.Hub.Web/Data/HubDatabase.OrdersAccounts.cs:163`, `orders/XuLyDonShopee.App/Services/HubDirectoryPuller.cs:115`
- **Bằng chứng** (**nghi ngờ**, chưa dựng được ca):
  - Đổi kiểu đăng nhập thì app xoá `account_shops` của tài khoản, rồi gương có thể đẩy danh sách shop rỗng hoặc shop nhãn = tên tài khoản lên Hub, làm máy khác mất danh sách shop subacc.
  - Hub không biết `login_type`, nên máy khác kéo danh bạ sẽ tạo tài khoản đó thành Subaccount rỗng mật khẩu.
- **Vì sao không sửa ngay**: plan §2 loại Hub khỏi phạm vi

### P-20261127-12 · [MỞ] · VỪA — Bộ test `orders/` không có trạng thái "xanh toàn bộ" đo được: testhost treo, 22 test Flash* không chạy xong
- **Thấy lúc**: nghiệm thu đợt 1–3 việc vào thẳng banhang, 2026-11-27
- **Ở đâu**: `orders/XuLyDonShopee.Tests/FlashLichTuDongTests.cs:215` (`GoiDauHong_…`), `FlashGoiKheNghiTests` (`SangNgayMoi_ThiDemLaiSoGoi`), **nghi ngờ** thêm `AccountsViewModelTests.cs:771` (`KhoiDongApp_TuDongChayCheckDon_KhiChuaCoPhienNao`)
- **Bằng chứng**:
  - Các test dùng `new AppServices(temp.Path)` không factory, nên phóng Brave thật (hồ sơ `%TEMP%\profiles\1-brave`).
  - `--blame-hang-timeout` báo kẹt ở hai test Flash trên. Baseline HEAD cũng kẹt sau 35 test xanh.
  - Testhost không tự thoát, phải tắt tay mới có dòng tổng kết.
- **Vì sao không sửa ngay**: có từ trước, ngoài phạm vi

### P-20261127-13 · [MỞ] · NHẸ — Test đỏ/lác đác vì dùng chung thư mục hồ sơ và đo thời gian thật
- **Thấy lúc**: nghiệm thu việc vào thẳng banhang, 2026-11-27
- **Ở đâu**: `orders/XuLyDonShopee.Tests/MoListShopTests.cs:1132` (`PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError`), `CauNoiRotGiuaChangTests.cs:69` (`RutNganHan_KhongBaoGioNOI_ChangVonNganGiuHanGoc`)
- **Bằng chứng**:
  - Test đầu đỏ `UnauthorizedAccessException ...\profiles\1-brave` khi còn Brave/rác test sót; dọn `%TEMP%\profiles` thì xanh. Đỏ cả ở baseline.
  - Test sau đỏ lác đác khi chạy song song ("thực tế 6–8 giây" cho hạn 200ms), chạy riêng thì xanh.
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261127-14 · [MỞ] · NHẸ — Lặt vặt luồng cầu nối phát hiện khi làm kiểu vào thẳng
- **Thấy lúc**: phản biện đợt 1–3 việc vào thẳng banhang, 2026-11-27
- **Ở đâu / bằng chứng** (số dòng lúc phát hiện, có thể đã xê dịch):
  - Hết giờ `readToShip` thì `toShip ?? 0`: đọc hỏng ô "Chờ lấy hàng" là bỏ qua chuẩn bị hàng mà vẫn báo xong · `OrdersBridgeSession.cs` (~2754, ~2761), `ShopFlowRunner.QuyetDinhBuocDiaChi` (~263). Ở kiểu vào thẳng trang đọc là trang chủ `/` nên rủi ro cao hơn.
  - `DongTabShopAsync` gửi lại `closeShopTab` tới 3 lần sau khi đã có `captcha`, mỗi lần điều hướng tab khỏi trang verify (cả đường subacc) · `ShopFlowRunner.cs` (~1151-1192).
  - Kiểu vào thẳng không còn `donTabShopMoCoi`, nên tab chi tiết đơn mồ côi (SW chết trước khi đóng) không được dọn, `ensureListTab` có thể bám vào nó · `flow-orders.js:135`, `core.js:140-142` (**nghi ngờ**).
  - `doDetachDebugger` không xoá biến nhớ tab debugger · `extensions/shopee-orders/flow-shop.js` (~222).
  - Hai chỗ nhường khung ở vòng nền chưa có test chạy qua vòng nền · `App/Services/AccountSession.cs` (~705, ~744).
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261127-15 · [MỞ] · NHẸ — Đổi tên / đổi kiểu tài khoản để lại dữ liệu mang nhãn cũ
- **Thấy lúc**: phản biện đợt 2–3 việc vào thẳng banhang, 2026-11-27
- **Ở đâu**: `App/ViewModels/AccountsViewModel.KetQua.cs:961-1004`, `AccountsViewModel.Form.cs` (đổi kiểu ~319), `orders.shop_login`
- **Bằng chứng**:
  - Banner lỗi địa chỉ trên Hub khoá theo `accountLogin` (= tên tài khoản), nên đổi tên tài khoản làm banner Hub mồ côi (**nghi ngờ**, chưa đọc phía Hub). Có từ trước.
  - Đổi kiểu thì banner lỗi địa chỉ của các shop subacc cũ không bao giờ tự gỡ, chỉ còn bấm ✕.
  - Đổi tên tài khoản vào thẳng chuyển nhãn ở `account_shops`, `pickup_address_alerts`, `prepare_daily`, `km_program_daily`, nhưng đơn cũ ở `orders.shop_login` giữ nhãn cũ, nên `LayDonThieuPhieu` (so nhãn chính xác) bỏ sót chúng.
- **Vì sao không sửa ngay**: đánh đổi đã chấp nhận trong plan, ngoài phạm vi

### P-20261128-1 · [MỞ] · VỪA — Phát hành Suite sẽ mang theo extension Product Man lấy thẳng từ cây làm việc `workspace/`
- **Thấy lúc**: phản biện việc "Nạp extension Product Man vào Brave của check đơn" (plan `plans/2026-11-27-nap-ext-product-man-vao-check-don.md`), 2026-11-28
- **Ở đâu**: `suite/Shopee.Suite/Shopee.Suite.csproj` (khoảng dòng 62-69: chép `..\workspace\extensions\shopee-seller-sync` ra `extensions\` cạnh app), `release-suite.cmd`
- **Bằng chứng**:
  - Bản phát hành Velopack lấy file extension đúng như đang nằm trên đĩa lúc build. Phần "gắn video" chưa commit, chưa test sẽ lên Brave "Mở list shop" của mọi máy nếu phát hành trước khi tách và test việc đó.
  - Checkout chỉ có `suite/` (không có `workspace/`) thì build vẫn xanh nhưng không có Product Man. App chỉ ghi cảnh báo lúc chạy.
- **Vì sao không sửa ngay**: ngoài phạm vi. Trước khi phát hành, commit và test xong việc gắn video

### P-20261128-2 · [MỞ] · NHẸ — Product Man trong cửa sổ "Mở list shop" mất hàng đợi kết quả xoá SP khi đóng cửa sổ
- **Thấy lúc**: phản biện việc nạp Product Man, 2026-11-28
- **Ở đâu**: `workspace/extensions/shopee-seller-sync/hub-client.js` (`createResultQueue`), `orders/XuLyDonShopee.Core/Services/ProductManExtension.cs` (`ChepBanMoi`), `orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.Phien.cs` (khoảng 3083-3087, các lối đóng cửa sổ)
- **Bằng chứng**:
  - Mỗi lần mở là một bản chép GUID mới, tức extension ID mới và storage mới. Kết quả xoá chưa gửi được lên Hub bị bỏ lại khi đóng cửa sổ.
  - Hiện chỉ có cảnh báo trên popup và nút nổi. Các nút của app ("Đóng cửa sổ", "Dừng tất cả", chạy tài khoản) vẫn kill cửa sổ mà không hỏi.
  - `lastSync` và cổng app Upload nhập ở trang Cài đặt cũng mất mỗi lần mở.
- **Vì sao không sửa ngay**: giữ bền phải đổi cách cấp ID/key của extension (đánh đổi với cache service worker). Ngoài phạm vi

### P-20261128-3 · [MỞ] · NHẸ — Các lối nhả `chrome.debugger` còn kẽ hở
- **Thấy lúc**: phản biện việc nạp Product Man và việc vào thẳng banhang, 2026-11-28
- **Ở đâu / bằng chứng**:
  - Đường thành công của `DocXongThiDungAsync` vẫn gửi `detachDebugger` bằng `SendAsync` mặc định. Brave chết đúng lúc đó thì chờ nối lại tới 90s · `orders/XuLyDonShopee.Core/Services/OrdersBridgeSession.cs` (`DocXongThiDungAsync`).
  - Vào thẳng: C# bỏ cuộc lúc hết 15 phút trong khi lát `gotoSellerHome` cuối vẫn chạy thêm tới 60s phía extension. User đăng nhập trong lát đó thì extension gắn debugger lại và không ai nhả, banner "đang gỡ lỗi" ở lại · `extensions/shopee-orders/flow-shop.js` (`gotoSellerHome`), `OrdersBridgeSession.cs` (`VaoThangVeShopAsync`) · **nghi ngờ**, chưa dựng được.
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261128-4 · [MỞ] · NHỎ — Tài liệu và test lặt vặt sau hai việc vào thẳng + Product Man
- **Thấy lúc**: nghiệm thu và phản biện, 2026-11-28
- **Ở đâu / bằng chứng**:
  - `orders/CLAUDE.md` (mục "Cầu nối extension") chưa nhắc kiểu "vào thẳng banhang", extension phụ Product Man (chỉ "Mở list shop") và việc báo danh shop lên Hub.
  - Test node seller-sync nhạy tải: một lượt cô lập ra 412/3 rồi không tái hiện qua 23 lượt khác · `workspace/extensions/shopee-seller-sync/tests/delete-live-content.test.mjs:25` (`settle` đếm tick cố định) · **nghi ngờ**.
  - Hồ sơ Brave dùng lâu dài tích thêm thư mục storage cho mỗi extension ID dùng một lần · `ProductManExtension.cs`, `OrdersBridgeLauncher.cs` · **nghi ngờ**, chưa đo.
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261201-1 · [MỞ] · NẶNG — Test `GuongLatCatQuaHookTests` mở Brave thật và đóng Brave đang dùng của user
- **Thấy lúc**: làm `plans/2026-11-30-dong-bo-sp-sau-check-don.md`, 2026-12-01
- **Ở đâu**: `suite/Shopee.Suite.Tests/GuongLatCatQuaHookTests.cs:78` (`_services.Sessions.Start(_idB)`), `orders/XuLyDonShopee.Core/Services/OrdersBridgeLauncher.cs:38` (`FreeProfile(alsoMatchBridgeExtension: true)`)
- **Bằng chứng**: chạy `Shopee.Suite.Tests` lúc 23:09:57 ngày 30/11, cửa sổ "Mở list shop" của app thật thoát lúc 23:09:58 với mã -1. Lượt 01:22 ngày 01/12 để lại Brave mồ côi ở `%TEMP%\profiles\2-brave`, mở `subaccount.shopee.com` và nạp extension trỏ cổng 47821. Tạm thời luôn chạy với `--filter "FullyQualifiedName!~GuongLatCatQuaHookTests"`.
- **Vì sao không sửa ngay**: test có sẵn, ngoài phạm vi. Hướng: cho phiên của test đi qua `DungPhienChoTest`

### P-20261201-2 · [MỞ] · VỪA — Chặn xuất lại sau khi xoá SP trên Shopee
- **Thấy lúc**: khảo sát luồng quản lý SP, 2026-11-30
- **Ở đâu**: `workspace/src/Shopee.Core/MassUpload/Excel/MassUploadExporter.cs` (khoảng dòng 784), `server/.../ProductDb.SellerShops.cs` (by-sku), `VideoService.cs` (khoảng 99-109)
- **Bằng chứng** (đọc code, chưa dựng): sổ `exported_sku` không gỡ khi SP đã xoá nên không xuất lại được; dòng "gone" cùng SKU vẫn chặn vì by-sku không lọc gone; "Lượt này không đẩy" làm mất đường gắn video.
- **Vì sao không sửa ngay**: user chưa chọn làm (Đợt 2)

### P-20261201-3 · [ĐÓNG] · NHỎ — Năm lỗi nhẹ còn lại của bước "Đồng bộ SP"
- **Thấy lúc**: phản biện và nghiệm thu vòng cuối, 2026-12-01 (đã hết 2 vòng sửa)
- **Ở đâu / bằng chứng**:
  - Dừng đúng vài mili-giây lúc `DuocDongBoAsync` hoàn tất thì lượt mở mà không ai đóng: cột kẹt "đang đồng bộ…" tới sự kiện đồng bộ kế hoặc mở lại app, mất 1 lần thử · `ShopFlowRunner.cs:489-493` · đã dựng (nhắm vào khe: 121/400).
  - Shop đã ghép tay từ trước hiện "chưa ghép" sau lượt đầu, vòng sau tự hết · `DongBoSanPhamVong.cs` (`SauThanhCongAsync`) · đã dựng.
  - Tên khớp mà không ghép được (trùng dòng, shop khác giữ) thì cột không hiện "chưa ghép" · `ShopPrepareRow.cs` (`TinhSpHienThi`) · đã dựng.
  - `khac` xen kẽ `mat-tab`/`doc-thieu`/`khac-shop` thì không tắt vòng sớm, chỉ bị ngân sách 30 phút chặn · `DongBoSanPhamVong.cs` (`CapNhatDemLoiLap`) · đã dựng.
  - Chú thích sai: nhánh `!xm.Xong` của `ShopFlowRunner` ghi "hoàn lần thử", `SauThanhCongAsync` ghi "không giữ tab nữa".
- **Vì sao không sửa ngay**: hết số vòng sửa của quy trình, không lỗi nào mất đơn, đẩy nhầm hay ghép nhầm shop
- **Cập nhật 2026-12-01**: đã sửa cả năm ở vòng sửa 3 (U1–U5), nghiệm thu và phản biện xác nhận hết. Chờ commit thì đổi thành ĐÓNG.

### P-20261201-4 · [ĐÓNG] · NHỎ — Giới hạn và chỗ chưa khoá của bước "Đồng bộ SP"
- **Thấy lúc**: như P-20261201-3
- **Ở đâu / bằng chứng**:
  - Nhiều máy: user bỏ ghép, máy khác chưa từng thấy ghép vẫn có thể tự ghép lại vì Hub không nhớ · `DongBoSanPhamVong.cs` (`ThuGhepAsync`) · suy từ code.
  - Hub trả body rỗng ném `InvalidOperationException`, hook xếp thành lỗi dữ liệu của shop nên không tắt vòng · `HubClient.cs` (`SyncSellerShopAsync`), `OrdersModuleHost.HubPush.cs:266` · **nghi ngờ**.
  - Service worker extension chết giữa lượt thì `cancelSyncProducts` vô tác dụng, trang tự dừng sau 5 phút (H7); đổi Hub thì mốc đồng bộ cũ còn nguyên (H8) · **nghi ngờ**.
  - Cầu nối đứt rồi nối lại ngay thì hạn rút còn 90 giây; `OrdersBridgeChannel.SendAsync` chờ nối lại 90 giây không nhận `ct`.
  - Vòng dài thêm (tối đa khoảng 42 phút khi bấm nút) có thể lấn biên 60 phút của KM · suy từ hằng số.
  - Không có test khoá: `when (ct.IsCancellationRequested)` ở runner; nhánh `ds is null` trong `DanhGiaAsync` là đường chết.
  - `XoaShopCuaTaiKhoan` xoá luôn các cột `sp_*`; tài khoản đổi sang vào thẳng có thể ghép nhầm hàng `shops` cũ mang username = email · `OrdersModuleHost.HubPush.cs:47`, liên quan P-20261126-14 · **nghi ngờ**.
- **Vì sao không sửa ngay**: user chưa duyệt, một số cần sửa Hub
- **Cập nhật 2026-12-10**: ĐÓNG vì bước "Đồng bộ SP" / đọc dần SP đã BỎ khỏi vòng check đơn (code xoá: `DongBoSanPhamVong*`, `DocDanSp`, `LichDongBoSp`, `flow-product-sync.js` chỉ còn `readSyncShop`) — đồng bộ SP chỉ còn ở Product Man. Xem `plans/2026-12-10-bo-dong-bo-sp-khoi-check-don.md`.

### P-20261201-5 · [MỞ] · NHỎ — Test và thư mục cũ gây nhiễu
- **Thấy lúc**: như P-20261201-3
- **Ở đâu / bằng chứng**:
  - `KmVongBonTests.MoiHamSinhCau_DeuPhaiNamTrongVongRaChuoi` đỏ sẵn ở HEAD 92a6885 (nêu bốn hàm `Cau…`).
  - `VongNhanKhongChetTheoThreadTests.GiuKetNoi240Giay_KhongCoCuDutNao` cần khoảng 260 giây: hang-timeout 3 phút giết cả lượt, dễ đọc nhầm là xanh. Loại `Loai=Dai` rồi chạy riêng.
  - `PickupAlertSyncViewModelTests.BamXLucHubChet_GiuCoVaTuDayLaiSau` và `CauNoiRotGiuaChangTests.SocketDutGiuaChang_…` chập chờn khi máy tải.
  - `orders/XuLyDonShopee.Tests/TestResults` còn khoảng 75 thư mục dump cũ.
  - `suite/Shopee.Suite/persistent-data` (hồ sơ BigSeller có cookie, đã git-ignore) nằm trong cây nguồn: chép cả thư mục `suite/` là kéo theo cookie. Đã xảy ra với bản chép thử, đã xoá.
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261201-6 · [MỞ] · NHỎ — Hub và client chưa phân biệt được vài lỗi
- **Thấy lúc**: như P-20261201-3
- **Ở đâu / bằng chứng**:
  - Lỗi Postgres do dữ liệu (ví dụ 22P05) ra HTTP 500 thay vì 4xx nên client tưởng Hub sập · `server/Shopee.Hub.Web/Api/ProductApiEndpoints.cs:49` · đọc code.
  - `PhanLoaiLoiHttp` coi 404 là lỗi đường truyền · `orders/XuLyDonShopee.App/Services/BaoDanhShopHub.cs:82`.
  - `CoordinationRuntime.Active` là true khi Hub chưa thật nối · **nghi ngờ**.
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261201-7 · [ĐÓNG] · NHỎ — Bốn lỗi nhẹ còn lại sau vòng sửa 3 của bước "Đồng bộ SP"
- **Thấy lúc**: nghiệm thu và phản biện vòng sửa 3 của `plans/2026-11-30-dong-bo-sp-sau-check-don.md`, 2026-12-01
- **Ở đâu / bằng chứng** (đều ở `orders/XuLyDonShopee.App/Services/DongBoSanPhamVong.cs`):
  - Ghép lại thành công ở vòng sau mà cột vẫn "chưa ghép" tới khi lưới nạp lại, vì không báo UI sau `DatDaTuGhep` · dòng 846, 859, 872, 244 · đã dựng.
  - Một lần GET Hub hỏng ở shop chỉ cần xem ghép thì tắt vòng, dời cả yêu cầu nút của shop khác sang vòng sau (không mất lần thử) · `DoiChieuHubTruocLichAsync` · đã dựng.
  - Lượt mở muộn đè ô `_luot` của shop kế: shop kế mất 1 lần thử của nút, không ghi nhầm shop. Cần DB khoá trên 50 giây · dòng 260 · đã dựng bằng cách rút hạn, production gần như không tới.
  - User bỏ ghép giữa vòng thì danh sách đầu vòng cũ vẫn bật cờ đã-ghép, cột không báo "chưa ghép" nữa · suy luận.
  - Test: `U1_Stress_…` và `U1_DuocTraTrue_RoiCtMoiThayHuy_QuaRunnerThat` không bắt được lỗi U1 cũ (bỏ cả hai chốt, stress xanh 6/6); các test U1 xác định thì bắt được.
- **Vì sao không sửa ngay**: hoặc tự hết, hoặc rất hiếm; chờ kết quả thử trên shop thật
- **Cập nhật 2026-12-10**: ĐÓNG vì bước "Đồng bộ SP" / đọc dần SP đã BỎ khỏi vòng check đơn (code xoá: `DongBoSanPhamVong*`, `DocDanSp`, `LichDongBoSp`, `flow-product-sync.js` chỉ còn `readSyncShop`) — đồng bộ SP chỉ còn ở Product Man. Xem `plans/2026-12-10-bo-dong-bo-sp-khoi-check-don.md`.

### P-20261201-8 · [MỞ] · VỪA — Các đường khác còn đóng cửa sổ Brave để lại mà không hỏi
- **Thấy lúc**: làm `plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md`, 2026-12-01
- **Ở đâu / bằng chứng** (`orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.Phien.cs`, đọc code, chưa dựng):
  - Lệnh hub `run`, `run-km`, `run-combo`, `run-flash`; ▶ Chạy / Chạy đã chọn / Truy cập TK; KM/Combo tự động đêm. Phiên mở là `FreeProfile(alsoMatchBridgeExtension: true)` đóng mọi Brave cầu nối.
  - Nút Dừng đơn (`Stop`) đóng cả cửa sổ của tài khoản khác (hiện không nút nào trong màn Đơn hàng gắn lệnh này).
- **Vì sao không sửa ngay**: user chỉ duyệt hai lỗi gốc (lượt hẹn đè cửa sổ; nhả khoá cửa sổ đang mở)

### P-20261201-9 · [MỞ] · VỪA — Trả khoá rồi chạy lại phiên ngay, không chờ Hub trả lời
- **Thấy lúc**: như P-20261201-8
- **Ở đâu**: `AccountsViewModel.Phien.cs` (`TraHoSo`, `_luotNhaKhoaCuoi = NoiTiepNhaKhoa(...)` rồi `Sessions.Start`)
- **Bằng chứng**: Hub giả xử lý ngược thứ tự gửi: phiên cùng tài khoản vừa chạy lại mất khoá 11/30 (bản trước việc này 17/30); đúng thứ tự thì 0. Có từ trước, gặp ở mọi lần đóng cửa sổ. Chưa dựng với Hub thật.
- **Vì sao không sửa ngay**: có sẵn, ngoài phạm vi. Hướng: lượt chạy lại chờ `_luotNhaKhoaCuoi`

### P-20261201-10 · [MỞ] · NHỎ — Lỗi có sẵn của Dừng và lượt hẹn chạy lại
- **Thấy lúc**: như P-20261201-8 (probe ngẫu nhiên, có ở cả bản trước)
- **Ở đâu / bằng chứng** (`AccountsViewModel.Phien.cs`):
  - Bấm Dừng rồi mở shop ngay khi phiên còn `Stopping`: đóng cửa sổ thì tài khoản vừa Dừng tự chạy lại (`MuonHoSoAsync`).
  - "Dừng đã chọn" một tài khoản huỷ lượt hẹn của MỌI tài khoản, tài khoản kia không ai chạy lại (`StopSelected`).
  - Gói Flash xong mà không có phiên để chạy lại thì chốt an toàn xếp lượt hẹn cho mọi tài khoản, kể cả tài khoản đã Dừng (`TraHoSo`).
  - Lát cắt không chịu dừng thì check đơn phải chờ nó (đánh đổi của N1), câu từ chối Chạy lúc đó chưa nói "đang dừng".
- **Vì sao không sửa ngay**: có sẵn (trừ dòng cuối là đánh đổi đã chốt), tần suất thấp

### P-20261201-11 · [MỞ] · NẶNG — 9 bài test Flash gọi thật `OrdersBridgeLauncher.Launch`
- **Thấy lúc**: như P-20261201-8 (nghiệm thu cài bẫy trên bản chép)
- **Ở đâu**: `orders/XuLyDonShopee.Tests/FlashGoiKheNghiTests.cs`, `FlashLichTuDongTests.cs`: `MoiPhienDangNghi…`, `PhienDangXepHang…`, `KhongPhienNaoChay_ThiLayChuKyCheckDonLamKhe`, `TranGoiMoiNgay…`, `SangNgayMoi…`, `GoiToanKhongDo…`, `KhongCoLuotHoan…`, `NhipLichFlash_BatThiBanLuot…`, `GoiDauHong…`
- **Bằng chứng**: mỗi bài chạm bẫy 3 lần, giống hệt ở HEAD 92a6885. Chạy trên máy thật thì đóng mọi Brave đang nạp `shopee-orders` của user. 29 bài còn lại không chạm, chạy lẻ an toàn và phải được chạy ở mọi lượt kiểm (loại cả lớp đã làm lọt một hồi quy của plan 2026-11-30).
- **Vì sao không sửa ngay**: test có sẵn, ngoài phạm vi. Cùng loại với P-20261201-1

### P-20261201-12 · [MỞ] · VỪA — Test WPF treo chập chờn và test nhạy môi trường
- **Thấy lúc**: như P-20261201-8
- **Ở đâu / bằng chứng**:
  - 12 bài dựng XAML (`DatePickerStyleTests`, `KmFormTests`, `MoListShopTests.NutMoListShop_ConTrenXaml…`…) treo cả lượt 1/7 lần, cùng danh sách ở bản trước. Nghi do handler `Exited` chạy trên thread-pool khi không có UI (`AccountsViewModel.Phien.cs` khoảng 4270): **nghi ngờ**.
  - `FlashGoiKheNghiTests.CoNhuong_DuocRESET_…` cứng chuỗi `
` (`:686`): đỏ khi file nguồn LF, kể cả ở HEAD.
  - `MoListShopTests.PhienRoiLoi_NhaKhoaTRUOC_KhiDatStateError` ghi vào `%TEMP%\profiles` thật (`:1121`), đỏ nền.
  - Product Man: `MainViewModelProductManTests.TuNhap_XoaConChuSoRoiGoLaiTrongDebounce_…` (`:952`) đỏ 2/25 lượt ở HEAD vì chờ giờ thật; `HarvestMediaServiceTests` / `LocalMediaSettingsTests` đỏ khi máy tải.
  - Bảng đóng cửa sổ 154 ô không có chiều "thân lệnh bỏ qua ct", và phiên giả không giữ khoá.
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261201-13 · [MỞ] · NHỎ — Giới hạn của nút "Mở shop"
- **Thấy lúc**: như P-20261201-8
- **Ở đâu / bằng chứng**:
  - Chưa kiểm trên Shopee thật: `shop_info` trả theo tab hay theo phiên, `data-row-key` của trang chọn shop có phải `shop_id` không. Cần mở lần lượt hai shop cùng tài khoản phụ.
  - Hai app chạy khác quyền (một bên admin) thì nút luôn báo chưa mở app: suy luận, chưa dựng được.
  - `LamSachUrl` có thể cắt dấu `?` sau chữ dạng `3.5.kg?` hoặc `shop:123?` trong câu; chỉ mất dấu câu.
  - `openShopDetail` phía extension có hạn cộng dồn dài hơn hạn 45 giây của C# (vòng check đơn cũng chịu): **nghi ngờ**.
  - Làm mới danh sách lúc hộp xác nhận xoá SP đang mở thì không gửi yêu cầu dù cùng shop (chủ ý, có báo lý do).
- **Vì sao không sửa ngay**: chờ thử trên shop thật

### P-20261202-1 · [MỞ] · NHỎ — Chuyện lặt vặt quanh vòng sửa 1 phần A của "đọc dần SP"
- **Thấy lúc**: nghiệm thu, phản biện và thợ sửa vòng 1 phần A (plan `plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md`), 02/12
- **Ở đâu / bằng chứng**:
  - `orders/XuLyDonShopee.App/ViewModels/AccountsViewModel.KetQua.cs:364`: `GetPhanh` ném lỗi thì cả hàm `return` im lặng, các cột `sp_*` của lưới Shops không cập nhật. Chưa dựng ca UI: **nghi ngờ**.
  - `orders/XuLyDonShopee.Core/Services/ShopFlowRunner.cs` (`GuiMotViecAsync`): giữa lúc nghỉ giữa hai việc xong và lúc `SendAsync` còn khe người dùng Dừng mà request vẫn bay. Đọc code, chưa tái hiện: **nghi ngờ**.
  - `orders/XuLyDonShopee.Tests/HoanChayLaiVoiCuaSoTests.cs:213` `Dung_TRONG_LucNhuong_KhongBaoGioChayLai(DungDaChon)`: flake, 1/12 lượt bản mới và có cả ở bản mốc.
  - `%TEMP%` có hơn 63.000 file `xlds_test_*.db` (hơn 3.800 file 0 byte, cũ nhất 27/11): `orders/XuLyDonShopee.Tests/TempDatabase.cs` dọn không hết; có từ trước. Thêm: khoảng 1/8 lượt `ProcessExit` không xoá được file mẫu `xlds_test_mau_*.db` (lượt sau dọn theo PID).
- **Vì sao không sửa ngay**: ngoài phạm vi

### P-20261202-2 · [MỞ] · VỪA — Rò rỉ và hạn chế ở hạ tầng / app khác gom trong các đợt 30/11–02/12
- **Thấy lúc**: phản biện các plan đồng bộ SP, đọc dần và đẩy media (Harvest), 01–02/12
- **Ở đâu / bằng chứng**:
  - `WebSocketServer.SendAsync` giữ `_sendLock` với `CancellationToken.None`: một lần gửi treo chặn mọi lần gửi sau. Đọc code: **nghi ngờ**.
  - `orders/XuLyDonShopee.Core/Data/Database.cs`: khoảng 70 câu DDL tự commit, mỗi câu một lần fsync (dựng DB tạm trong test ~2 giây khi chạy song song). Gộp transaction sẽ nhanh.
  - Scrape: hộp thoại xoá vẫn ghi "Xóa toàn bộ video" trong khi nay chừa video Harvest.
  - `HarvestVideoSaver` xoá file json trước `MoveOver`: chết giữa chừng thì mất meta.
  - Worker video thoát khi mọi việc đang chờ lùi giờ.
  - `video-run.js` dừng cả lượt sau 3 lỗi 409.
  - Hub `DeleteFile` xoá blob ngoài `_gate`.
  - `HubClient.DownloadAsync` không có trần kích thước.
- **Vì sao không sửa ngay**: ngoài phạm vi các plan đang làm

### P-20261202-3 · [ĐÓNG] · VỪA — Đọc dần SP: các giới hạn còn lại sau vòng sửa 4
- **Thấy lúc**: nghiệm thu + phản biện vòng sửa 4 (plan `plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md`), 02/12. Không chặn chạy thử một shop đã được Product Man đồng bộ đủ.
- **Ở đâu / bằng chứng**:
  - Mô phỏng 1.000 seed: seed 700 và 991 chốt khi thiếu (36/136, 81/171 SP chưa lên Hub) khi lần đọc cụt cả lượt ghé VÀ trang 1 xác nhận cụt riêng; chỉ thiếu, không mất SP · `orders/XuLyDonShopee.Core/Services/DocDanSp.cs:371-391` · `scratchpad\nt-docdan-E\sim1000.txt`, `seed-991.txt`. Hướng: total xác nhận tụt mạnh so với total lớn nhất ⇒ xác nhận lại.
  - Danh sách nháp vừa bị xoá hết (total 0) bị coi là lỗi tạm ⇒ 3 lượt ghé thì bỏ cả lượt · `DocDanSp.cs:219-223` · probe `scratchpad\pb-docdan-E\...\PbEProbe.cs` (`PbE_A`).
  - Shop đăng nhiều SP mới mỗi ngày không chốt được (cỡ trang 48 + 20 SP mới / lượt ghé; cỡ 12 + 5) · `DocDanSp.cs:265` · probe `PbE_C`.
  - Live đọc theo `recommend_v2` có thể xáo trang qua nhiều ngày ⇒ thiếu cả hai lần đọc ⇒ bỏ lượt: **nghi ngờ**, chưa đo trên Shopee thật · `extensions/shopee-orders/flow-product-sync.js:317`.
  - Chưa biết Shopee có trả `createdAt` cho SP không (luật D4 dựa vào nó) và mã lỗi thật của SP không còn: xem log lần chạy thử đầu.
  - Comment sai: `DocDanSp.cs:152-154` (SP nháp trượt trang Hub chưa có thì mất im lặng), `DongBoSanPhamVong.cs:546` ("cửa duy nhất" nhưng `LuuKeHoachChotDocDan` ghi ngoài `DongVaGhi`).
- **Vì sao không sửa ngay**: user muốn chạy thử trước; các ca trên chỉ làm thiếu / bỏ lượt, không làm mất SP.
- **Cập nhật 2026-12-10**: ĐÓNG vì bước "Đồng bộ SP" / đọc dần SP đã BỎ khỏi vòng check đơn (code xoá: `DongBoSanPhamVong*`, `DocDanSp`, `LichDongBoSp`, `flow-product-sync.js` chỉ còn `readSyncShop`) — đồng bộ SP chỉ còn ở Product Man. Xem `plans/2026-12-10-bo-dong-bo-sp-khoi-check-don.md`.

### P-20261202-4 · [MỞ] · NHỎ — Đẩy media lên Hub: các khe hiếm còn lại sau vòng sửa 5
- **Thấy lúc**: nghiệm thu + phản biện vòng 4–5 (plan `workspace/plans/2026-12-01-harvest-day-media-len-hub.md`), 02/12.
- **Ở đâu / bằng chứng**:
  - Meta `Same` + mp4 `Absent`: X PUT mp4 rồi bỏ qua meta, Y đã coi meta là mồ côi đủ 6 giờ thì xoá ⇒ sổ X ghi đã đẩy mà Hub chỉ còn mp4: **nghi ngờ** · `workspace/src/Shopee.Core/Harvest/MediaHubPusher.cs:~805`, `DeleteOrphansAsync`.
  - Tuổi mồ côi so Mtime Hub với đồng hồ máy (Hub `/health` có `ts` chưa dùng) · `MediaHubPusher.cs` `DeleteOrphansAsync`.
  - Trần so 32 cặp không xếp ưu tiên, không log khi bị cắt · `MediaHubPusher.cs:70`.
  - Hạn 30 ngày video Hub do client xoá theo đồng hồ client: máy lệch giờ nhanh thì xoá sớm: **nghi ngờ** · `workspace/src/Shopee.Core/Scrape/HubVideoMaintenance.cs:26,79`.
  - `MainViewModelProductManTests.TuNhap_XoaConChuSoRoiGoLaiTrongDebounce_…` chập chờn khi máy tải (debounce giờ thật) · `workspace/tests/Shopee.Upload.Tests/MainViewModelProductManTests.cs:985`.
- **Vì sao không sửa ngay**: đều cần hai máy đẩy trùng một SP đúng cùng lúc hoặc lệch giờ nhiều giờ; chạy thử trước.

### P-20261202-5 · [MỞ] · NHỎ — Test đỏ nền mới trong cây làm việc
- **Ở đâu / bằng chứng**:
  - `FlashGoiKheNghiTests.CoNhuong_DuocRESET_TruocMoiLuot_OCaHaiDuongChay`: `CatVung` không còn mốc sau `ChayFlashSaleTayAsync` · `orders/XuLyDonShopee.Tests/FlashGoiKheNghiTests.cs:686,1080` · HEAD xanh, cây làm việc đỏ.
  - `KmVongBonTests.MoiHamSinhCau_DeuPhaiNamTrongVongRaChuoi`: thiếu 4 hàm câu của plan "Mở shop" trong `CacCauNguoiDungDoc()` · `suite/Shopee.Suite.Tests/KmVongBonTests.cs:585`.
  - Một lần treo testhost `XuLyDonShopee.Tests` sau 3417/3566 bài, không tái hiện trong 8 lượt sau: **nghi ngờ** tải song song.
- **Vì sao không sửa ngay**: ngoài phạm vi các plan đang làm.
