# Quy trình làm việc chuẩn — `shopee-tools`

Áp dụng bắt buộc cho toàn repo: `app/` (`Shopee.App`, `Orders`, `ProductMan`, `Harvest`, `Marketing`, `Shopee.Core`), `server/` (`Shopee.Hub.Web`), `extensions/`, và `tests/`.

## Bước 0 — Phân loại yêu cầu

- **KHÔNG sửa code** (hỏi đáp, đọc code, khảo sát ảnh hưởng): trả lời thẳng, không mở quy trình 5 chặng.
- **CÓ sửa code** (fix bug, thêm tính năng, refactor): bắt buộc chạy đủ 5 chặng dưới đây.

## Chặng 1 — Phân tích & Lập kế hoạch

- Chạy `git status` trước khi sửa; tuyệt đối không đụng vào file đang ở trạng thái `M` không thuộc phạm vi công việc.
- Rà soát phạm vi ảnh hưởng xuyên repo (`app/`, `server/`, `extensions/`, `tests/`), hợp đồng API/DB giữa client ↔ Hub, và các rủi ro runtime: giá trị `null`/rỗng, race condition, migrate dữ liệu cũ, tương thích ngược với bản Hub cũ.
- Chốt kế hoạch rõ ràng kèm **tiêu chí nghiệm thu đo được** trước khi bắt đầu code.

## Chặng 2 — Dev (Thực thi)

- Giao subagent code thực thi đúng kế hoạch đã chốt.
- Sửa hẹp, đúng phạm vi; không chỉnh lan sang code không liên quan.
- Viết hoặc cập nhật unit test và integration test đi kèm cho thay đổi.

## Chặng 3 — Nghiệm thu & Phản biện ĐỘC LẬP

Bắt buộc tách thành **2 vai trò độc lập chạy song song** ngay sau khi Dev hoàn tất:

### Nghiệm thu (Acceptance Verifier — độc lập)
- Độc quyền chạy `dotnet build` và `dotnet test` trên mọi project bị ảnh hưởng.
- Đối chiếu từng yêu cầu / tiêu chí trong kế hoạch → chốt bảng **ĐẠT / KHÔNG ĐẠT** kèm số đo thật (`pass`/`fail`/`skip`, số lỗi/cảnh báo build).

### Phản biện (Critical Reviewer — độc lập)
- Đọc độc lập toàn bộ `git diff` và các file liên quan.
- **Không** được mớm kết luận ĐẠT; **không** chạy build/test thay cho Nghiệm thu.
- Chủ động săn tìm:
  - Lỗi logic âm thầm mà test không bắt được, edge case, race condition.
  - Nguy cơ mất/hỏng dữ liệu legacy (đặc biệt `orders`, `slips`, tài khoản, cấu hình).
  - Lệch hợp đồng giữa `app/Shopee.Core` ↔ `app/ProductMan` ↔ `app/Orders` ↔ `server/Shopee.Hub.Web`.
  - Lỗi tương thích ngược khi Hub chưa deploy.
  - Lỗi dây chuyền runtime.
- Phân loại rõ từng phát hiện theo mức độ: **Nghiêm trọng (chặn chốt)** / **Cần sửa** / **Lưu ý nhỏ**.

## Chặng 4 — Khắc phục & Tái kiểm

- Nếu Nghiệm thu hoặc Phản biện có phát hiện lỗi thực tế, giao Dev sửa triệt để rồi chạy lại kiểm chứng (Nghiệm thu và/hoặc Phản biện phần liên quan) trước khi chốt.
- Không bỏ qua lỗi theo kiểu "biết mà để đó".

## Chặng 5 — Tổng kết

- Chỉ tổng kết **sau khi** cả Nghiệm thu và Phản biện độc lập đã hoàn tất và mọi lỗi chặn đã được xử lý.
- Nội dung báo cáo bắt buộc gồm:
  1. Bảng **ĐẠT / KHÔNG ĐẠT** kèm số đo build/test thật.
  2. Danh sách file thay đổi.
  3. Các phát hiện của Phản biện và cách xử lý.
  4. Rủi ro còn lại và bước deploy cần làm (nếu có).
- **Không tự `git commit`** trừ khi user yêu cầu rõ.
