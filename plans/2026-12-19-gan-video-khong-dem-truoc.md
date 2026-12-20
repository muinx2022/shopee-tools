# Gắn video nhiều tiến trình: không đếm hết shop trước

- **Ngày:** 2026-12-19
- **Trạng thái:** dừng — luật sai. User chốt lại ở `plans/2026-12-19-gan-video-dem-roi-gan.md`: vẫn đếm SP trên một cửa sổ, đếm xong cửa sổ đó gắn phần tiến trình 1, rồi mới mở các tiến trình sau.
- **Người lập:** phiên chính · **Người thực thi:** chưa giao

## 1. Bối cảnh

User chạy Gắn video, Số tiến trình = 2, ô SP trống, từ 12:20. Họ thấy một cửa sổ vào shop, kiểm SP đã có video chưa, thoát về list shop, rồi vào shop khác đếm tiếp. Đến 14:09 lượt gặp `HTTP 403` trên `/api/selleraccount/shop_info/`, cầu nối đứt, Brave về trang chọn shop. Hai tiến trình chưa bao giờ mở.

Đó đúng code hiện tại (`ChuanBiThatAsync`): Gắn video N > 1 đếm `videoList` tuần tự trên cửa sổ chính cho mọi shop còn trong vòng, rồi mới chia SP và mở worker. Với 52 shop, bước đếm kéo dài hàng giờ và không gắn video.

Luật mới, thay mục 3.4 của `plans/2026-12-19-so-tien-trinh-auto.md` cho Gắn video N > 1:

- Đọc list shop một lần trên cửa sổ chính, rồi đóng cửa sổ đó.
- Mở ngay N worker. Mỗi worker nhận một shop và **gắn** video các SP còn thiếu của shop đó, không đi một vòng đếm riêng trước.
- Ô SP trống: mỗi tiến trình làm trọn một shop, xong nhận shop kế. Không chia đều toàn bộ SP sau khi đếm hết.
- Ô SP có số K: trong một shop, mỗi lô tối đa K SP; hết lô thì lô kế hoặc shop kế. Vẫn tối đa N shop cùng lúc.
- N = 1 và ô SP trống: đường một cửa sổ cũ, gắn luôn, không đếm trước.

## 2. Phạm vi

- **Làm:** bỏ vòng `DemSpGanVideoMotShopAsync` trước khi mở worker. Hàng đợi Gắn video là shop (và lô K trong shop nếu có K). Worker gọi lệnh gắn video như đường một cửa sổ; có K thì truyền `itemIds` của lô sau khi worker tự lập kế hoạch trong shop, hoặc giới hạn số SP của lượt gắn trong shop — chọn cách ít đụng extension nhất mà vẫn không đếm hết shop trước.
- **Không làm:** không đổi Đồng bộ / Xoá bản nháp / Auto Upload. Không commit. Không publish đè khi Suite đang chạy. Không giết lượt user đang mở.

## 3. Tiêu chí

- [ ] N = 2, ô SP trống: sau khi đọc list shop, có đúng 2 cửa sổ worker đang gắn, không còn một cửa sổ đi hết shop chỉ để đếm.
- [ ] Shop xong thì tiến trình đó nhận shop kế. Một shop lỗi thì shop chưa xong được giao lại.
- [ ] Có K: một lô không quá K SP, không đếm các shop còn lại trước khi lô đầu được gắn.
- [ ] N = 1, ô SP trống: vẫn một cửa sổ, gắn như trước.

Chưa giao thực thi. Phản biện bảng tiến độ (`plans/2026-12-19-tien-do-nhieu-tien-trinh.md`) đang chạy; xong việc đó rồi mới giao dev việc này.
