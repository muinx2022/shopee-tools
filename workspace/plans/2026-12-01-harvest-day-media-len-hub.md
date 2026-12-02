# Plan: Harvest đẩy ảnh + video lên Hub; Product Man máy khác tự lấy video

- **Ngày:** 2026-12-01
- **Trạng thái:** đang làm
- **Người thực thi:** `opus-dev` → `nghiem-thu` → `phan-bien`

## 1. Bối cảnh

Máy A chỉ cào (Harvest): JSON đã tự lên Hub, ảnh + video nằm ở ổ D (`LocalMediaSettings`). Máy B check đơn, xuất Excel, upload Shopee, gắn video bằng Product Man. Từ commit 27026a0 (GĐ8) Harvest KHÔNG đẩy ảnh lên Hub nên mọi lượt xuất đang lấy ảnh từ CDN, link tạm hạn 7 ngày.

Số đo 2026-12-01: 2.421 SP, 24.896 ảnh (23.161 mã khác nhau, toàn JPEG, không ảnh nào > 2 MB; Hub mới có 362 mã, còn thiếu 22.799 ảnh = 7,8 GB), 1.281 video = 1,55 GB (lớn nhất 24,5 MB). Hub: đĩa trống 66 GB; kho ảnh gốc 2,9 GB / trần 15 GB.

User chốt: nút "Đẩy media lên Hub" trong Harvest; ô "Tự đẩy khi cào xong" **mặc định BẬT**; xuất Excel ở máy B.

**Không deploy / sửa Hub.** Dùng API sẵn có:
- Ảnh: `HubClient.GetMissingSourceImagesAsync`, `PutSourceImageAsync`, `GetSourceImageStatsAsync`. Mã = `shopeeHash` trong `manifest.json`. Product Man đã biết lấy link từ kho này, không sửa phần ảnh.
- Video: kho `/files` (`ManifestAsync`, `UploadAsync`, `DownloadAsync`, `DownloadToFileAsync`). Tên: `videos/hv-{itemId}.mp4` và `videos/hv-{itemId}.meta.mp4` (NỘI DUNG là JSON `VideoMeta`; đuôi `.mp4` vì Hub chỉ cho client xoá và chỉ áp hạn 30 ngày cho tên khớp `^videos/[^/\\:]+\.mp4$`). Meta đẩy SAU mp4: có meta = đủ cặp.

## 2. Phạm vi

- `workspace/src/Shopee.Core/Harvest/**` (file mới cho phần đẩy), `workspace/src/Shopee.Core/MassUpload/Video/**`, `workspace/src/Shopee.Workspace/**` (chỉ phần Harvest), `workspace/src/Shopee.Upload/App.xaml.cs` (chỉ chỗ dựng `VideoService`), test tương ứng.
- KHÔNG sửa `suite/**` (một phiên khác đang code ở đó), extension, `HubClient`/DTO trừ khi thiếu thật (thiếu thì báo), luồng cào, hàng đợi tải media, sổ `exported_sku`, luật xuất Excel.
- `workspace/src/Shopee.Upload/**` đang có thay đổi chưa commit của plan khác: giữ nguyên, chỉ thêm.

## 3. Các bước

### B1. Bộ đẩy `MediaHubPusher` (Shopee.Core/Harvest)

1. Cổng `IMediaHubPort` mỏng bọc `HubClient` để test giả. Cấu hình thư mục đọc qua `LocalMediaSettings`.
2. Quét `imagesDir\<itemId>\manifest.json` và `videosDir\<itemId>.json`. Chỉ nhận SP `ImageManifest.TryRead` được + `IsComplete`; video chỉ khi `VideoMeta.TryReadComplete` được VÀ `WithinShopeeLimits`. SP đang tải dở thì bỏ qua lượt này, KHÔNG ghi sổ. Ảnh và video của một SP độc lập nhau.
3. **Sổ đẩy** bền trên máy A: `media-push.json` cạnh `media-queue.json`, ghi nguyên tử, mỗi itemId hai chữ ký riêng: ảnh (từ danh sách mã + md5 trong manifest) và video (md5). Cào lại ra ảnh/video khác thì chữ ký khác → đẩy lại. File hỏng → đổi tên giữ lại, coi như sổ trống (đẩy lại chỉ tốn thời gian, không hại). Ghi theo nhịp (không quá mỗi 2 giây một lần, và lúc kết thúc/huỷ), không ghi lại cả file sau từng ảnh.
4. **Chế độ**: `ChuaDay` (mặc định và tự động): chỉ SP mà chữ ký chưa có trong sổ. Nhờ vậy SP đã đẩy rồi bị máy B dọn khỏi Hub KHÔNG tự bị đẩy lại. `KiemLaiTatCa`: bỏ qua sổ, hỏi Hub thật rồi đẩy phần Hub thiếu (dùng khi Hub vừa bị dọn). Lọc tuỳ chọn theo tập itemId.
5. Ảnh: gom lô ≤ 200 mã hỏi Hub thiếu gì, chỉ đẩy phần thiếu, song song 2. Một mã dùng ở nhiều SP chỉ đẩy một lần mỗi lượt. Trước khi gửi kiểm cỡ + md5 của bytes với manifest; lệch → SP đó lỗi lượt này, không ghi sổ. Ghi sổ ảnh của SP khi MỌI ảnh đã có trên Hub hoặc bị Hub từ chối vĩnh viễn.
6. Phân loại lỗi: 507 (`disk-low`, `source-quota-exceeded`) → dừng đẩy ẢNH, báo rõ câu tiếng Việt kèm số GB, vẫn làm tiếp video nếu còn chỗ. 401/403 → dừng hẳn. 413/415/400 `corrupt-image` → bỏ riêng ảnh đó, đếm và ghi log, không thử lại mãi. Mạng/timeout/5xx/429 → thử lại 3 lần lùi dần (tôn trọng huỷ); vẫn lỗi ở 3 ảnh LIÊN TIẾP → dừng, báo "mất kết nối, bấm lại để đẩy tiếp".
7. Video: `/files` phía Hub KHÔNG tự chặn đầy đĩa, nên trước khi đẩy và cứ mỗi 20 video đọc `GetSourceImageStatsAsync`: `DiskFreeBytes` < 10 GB → dừng video; `-1` (không đo được) hoặc không đọc được → không đẩy video, báo. Đọc manifest Hub một lần đầu lượt; video đã có trên Hub (mp4 + meta, so dấu vết nội dung nếu manifest có sha/size, không thì tải meta so md5) thì bỏ qua. Đẩy lần lượt (song song 1), bytes kiểm md5 trước khi gửi. `UploadAsync` trả `Ok=false` là lỗi, không coi là xong. Cào lại ra video mới: đẩy đè mp4 rồi meta (máy B đọc lệch md5 giữa hai bước phải coi là chưa sẵn sàng).
8. Một lượt đẩy tại một thời điểm (bấm khi đang chạy → báo "đang đẩy"). Huỷ được ngay giữa file. Tiến độ: SP, ảnh đã đẩy/đã có/bị từ chối, video, số byte, dòng lỗi gần nhất. Không token, không URL đầy đủ trong log.
9. Thứ tự: SP mới cào nhất trước (`savedAt` giảm dần).

### B2. Gắn vào Harvest

1. `HarvestRuntime` giữ bộ đẩy; đóng app thì huỷ và chờ ≤ 2 giây (không kéo dài thời gian đóng đang có).
2. `HarvestSettings.AutoPushMedia`, **mặc định true** (file cũ thiếu khoá → true).
3. Lượt cào kết thúc TỰ NHIÊN (không phải bấm Dừng, không phải lỗi hạ tầng toàn cục) và ô bật → tự đẩy chế độ `ChuaDay`, chạy nền, không chặn giao diện, không chặn lượt cào sau. Lượt đẩy không bị huỷ khi bấm Chạy/Dừng cào. Video nền còn đang tải: sau khi đẩy xong mà `PendingVideoItems > 0` thì chờ 60 giây rồi đẩy tiếp, tối đa 30 phút, dừng sớm khi không còn gì. Lỗi của lượt tự đẩy chỉ ghi log + dòng trạng thái, không hộp thoại.
4. Màn Harvest: nút "Đẩy media lên Hub", nút "Dừng đẩy", ô tick "Tự đẩy khi cào xong", dòng tiến độ/kết quả/lỗi, dòng dung lượng "Hub trống X GB · kho ảnh Y/Z GB". Bấm nút → hộp xác nhận ghi: số SP chưa đẩy, dung lượng ước tính (chưa trừ phần Hub đã có), Hub còn trống bao nhiêu, và cảnh báo khi ước tính vượt chỗ trống; lựa chọn "Chỉ SP của các sheet đã tick (trong dải dòng)" và "Kiểm lại cả SP đã đẩy (Hub vừa bị dọn)". Chưa nối Hub → nút báo rõ, không ném. Bấm được cả khi đang cào. Quét ổ chạy ngoài luồng UI (2.400 thư mục).
5. Log theo mẫu log Harvest sẵn có, mỗi lượt vài dòng, không mỗi ảnh một dòng.

### B3. Product Man máy B lấy video từ Hub

1. `VideoService` nhận thêm nguồn Hub tuỳ chọn (null → hành vi y như cũ; mọi test cũ xanh nguyên). Kho đệm riêng của Product Man: `%APPDATA%\ShopeeBackend\Workspace\upload\video-cache` (KHÔNG ghi vào `videosDir` của Harvest; máy B có thể không có ổ D).
2. Với mỗi itemId: máy có bản cục bộ (`VideoMeta` đọc được, hoặc có `.none.json`) → đường cũ nguyên vẹn. Chỉ khi kết luận cục bộ là `NotOnDisk` thì hỏi Hub: lập kế hoạch CHỈ tải meta (manifest Hub nhớ tối đa 60 giây, meta tải song song 4, không tải mp4), rồi qua đúng các luật cũ: `WithinShopeeLimits`, đối chiếu mã video với JSON Hub (`CheckHubAsync`), trần cỡ sau khi thêm hộp. Không có trên Hub → vẫn `NotOnDisk`. Lỗi mạng → lý do riêng rõ ràng (vd dùng `HubUnreadable`), không báo nhầm là không có video.
3. Lúc lấy file (`PrepareFileAsync`): tải mp4 vào kho đệm qua file tạm riêng, kiểm cỡ + md5 theo meta VỪA tải từ Hub, kiểm hộp MP4, rồi thêm hộp đổi MD5 như cũ. Lệch → xoá bản đệm, trả `Partial`. Hai yêu cầu cùng itemId không tải chồng. Đã có bản đệm đúng md5 → không tải lại. Trần tải 30 MB, huỷ theo `ct`.
4. Kiểm thời gian chờ phía `VideoServer` và extension gắn video (chỉ đọc): một file 30 MB tải từ Hub có kịp không. Không kịp thì báo ở NGOÀI PHẠM VI kèm số, không sửa extension.
5. Dọn kho đệm lúc mở app: file > 14 ngày hoặc tổng > 3 GB (cũ trước). Chỉ xoá đúng tên dạng của mình trong đúng thư mục đó.
6. Đường đọc không đụng: `itemId` là số nên tên file không thể thoát thư mục; meta từ Hub phải có `ItemId` khớp và `Bytes` trong 1..30 MB trước khi dùng.

## 4. Không làm đợt này

- Dọn media theo từng lượt đã đăng, nâng trần 15 GB kho ảnh gốc (đợt 2, hỏi user).
- Đẩy ảnh bảng size, đổi ngưỡng cảnh báo 24 giờ.

## 5. Nghiệm thu

1. Build Debug 0 lỗi / 0 cảnh báo mới: Core, Workspace, Harvest, Upload.
2. Test mới (cổng giả, thư mục tạm) tối thiểu: chỉ đẩy phần Hub thiếu; mã dùng chung đẩy một lần; chạy lần hai không đẩy gì; cào lại thì đẩy lại; `KiemLaiTatCa` bỏ qua sổ; Hub bị dọn + `ChuaDay` → KHÔNG đẩy lại; md5 lệch không ghi sổ; 507 dừng ảnh vẫn đẩy video; 401 dừng hẳn; 415 bỏ riêng ảnh; mạng rớt thử lại rồi dừng, chạy lại đẩy nốt; đĩa Hub < 10 GB và `-1` không đẩy video; meta sau mp4; mp4 lỗi thì không đẩy meta; huỷ giữa chừng giữ sổ phần đã xong; sổ hỏng; mặc định `AutoPushMedia` = true với file cũ; kết thúc tự nhiên thì tự đẩy, Dừng/jobFatal thì không; hai lượt không chồng nhau; `VideoService`: nguồn null y như cũ, lấy từ Hub đạt, lệch md5, sai itemId, Hub lỗi khác "không có", không ghi vào `videosDir`, hai yêu cầu không tải chồng, dọn đệm không xoá file lạ.
3. Bộ test cũ của `Shopee.Core.Tests`, `Shopee.Workspace.Tests`, `Shopee.Upload.Tests` không đỏ thêm so với trước.
4. Không test nào đọc/ghi `D:\shopee-images`, `D:\shopee-videos`, `%APPDATA%` thật, không gọi Hub thật.
5. Tự thử phá (chỉ trên bản chép `git ls-files -co --exclude-standard`): mỗi luật ở B1.4, B1.6, B1.7, B2.3, B3.2, B3.3 bỏ đi phải có test đỏ.

## 6. Ràng buộc an toàn

Không commit/deploy/phát hành. Chỉ build Debug, không đụng `bin/Release`, `suite/artifacts`. Không kill ShopeeSuite/ShopeeUpload/ShopeeHarvest/Brave của user (Harvest có thể đang cào thật: nếu file exe Debug bị khoá thì báo, đừng kill; build ra thư mục tạm bằng `-o`). Không gọi Hub/Shopee thật. Không đọc token/cookie/mật khẩu trong `%APPDATA%`. SDK: `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe`.

## 7. Vòng sửa 1 (sau nghiệm thu + phản biện)

Mỗi mục phải có test đỏ khi gỡ phần sửa.

- **N1 (nặng)** `ClassifyPut`: chỉ từ chối vĩnh viễn 413, 415, 400 kèm mã `corrupt-image`/`empty`/mã id sai (đọc đúng chuỗi ở `SourceImageEndpoints.cs`). 404/405 → Unsupported (dừng ảnh, báo, không ghi sổ). Mọi 4xx khác, kể cả 400 không mã, → Transient. Từ chối vĩnh viễn và lỗi không được đưa bộ đếm "liên tiếp" về 0; chỉ ảnh OK mới đưa về 0.
- **N2 (nặng)** Tải video ở Product Man: thêm vào `HubClient` (workspace) một hàm MỚI tải xuống file có trần byte cắt giữa luồng (30 MB), hạn không có byte mới (20 giây) và hạn tổng (100 giây, dưới 120 giây của extension); không đổi hàm cũ. Tải từ Hub KHÔNG chiếm `_fileGate`; SP có file cục bộ phải luôn phục vụ được dù mọi lượt tải Hub treo. Test với server TCP thật trên cổng ngẫu nhiên: header + nửa thân rồi im.
- **T1** Vòng tự đẩy: lấy số video chờ TRƯỚC khi quét; về 0 vẫn chạy thêm một lượt cuối. Đếm 30 phút từ lúc lượt đầu XONG.
- **T2** Lượt cào kết thúc khi đang đẩy (tự động hoặc bấm tay) → ghi nợ một lượt, chạy bù khi bộ đẩy rảnh, không bao giờ vứt. Rớt mạng: tự thử lại sau 5 phút, tối đa 6 lần (401/403/507 thì không).
- **T3** Sổ bị khoá/không đọc được lúc nạp: thử lại vài lần rồi từ chối chạy lượt đẩy (`Failed`, báo rõ), tuyệt đối không ghi đè. Chỉ JSON hỏng thật mới đổi tên giữ lại.
- **T4** Thư mục ảnh/video không đọc được hoặc không tồn tại trong khi từng có dữ liệu (sổ không rỗng), lỗi đọc giữa chừng → `Failed` kèm tên thư mục, cả ở hộp xác nhận. Thư mục mặc định chưa từng tạo và sổ rỗng → "chưa có gì".
- **T5** "Dừng đẩy" dừng cả vòng tự đẩy đang chờ (nút sáng lúc đang chờ), xoá luôn lượt nợ. Bỏ tick ô tự đẩy giữa chừng → không chạy thêm lượt nào, lượt đang chạy để xong.
- **T6** `ThuTu_SPMoiCaoNhatTruoc` viết lại xác định, chạy lặp 50 lần xanh; mọi test mới chạy lặp 20 lần xanh. Thêm test cho các chỗ phá còn lọt: `MediaHubPusher.cs:472` (Error), `:436` (đếm liên tiếp), `:675-676` (upload 408/429, 403). Test nối dây `RunHarvestAsync` không so chuỗi mã nguồn: tách một hàm kết-thúc-lượt gọi được từ test. Test mới không được đọc `%APPDATA%` thật: dùng cơ chế `data-dir.txt` như Core.Tests (đã có sẵn), kiểm việc thêm vào Workspace.Tests không làm bài cũ đỏ.
- **T7** (đã kiểm Hub thật: Cloudflare coi đường `/files/*.mp4` thuộc diện lưu đệm, `cf-cache-status: BYPASS` so với `DYNAMIC` của `.json`; khoá đệm không gồm token). Tên video phải GỒM MÃ NỘI DUNG và bất biến: `videos/hv-{itemId}-{md5 mp4}.mp4` và `videos/hv-{itemId}-{md5 mp4}-{12 hex đầu SHA-256 của meta}.meta.mp4`. Meta đẩy sau mp4. Không bao giờ PUT đè tên đã có với nội dung khác. Máy B dò qua manifest, chọn meta `Mtime` mới nhất có đủ mp4 cùng md5; kiểm tên khớp nội dung sau khi tải. Cào lại ra video mới: sau khi cặp mới lên đủ thì xoá cặp cũ cùng itemId bằng `DeleteFileAsync` (hỏng thì thôi, không coi là lỗi). Chữ ký video trong sổ gồm cả SHA meta (sửa luôn ca `shopeeVideoId` đổi mà bytes giữ nguyên).
- **T8** Nhớ meta theo tên (nay bất biến) trong bộ nhớ, trần hợp lý; lập kế hoạch 1.000 SP quá 90 giây thì trả phần đã có, phần còn lại lý do "đang lấy từ Hub, thử lại", lần sau không tải lại từ đầu.
- **Nhẹ, làm luôn:** dọn file tạm/`.part` của mình trong `video-cache` (> 1 ngày); đọc mp4/ảnh vào bộ nhớ rồi đóng file ngay, sửa chú thích sai ở `:803`; đóng app: chờ bộ đẩy SONG SONG với các phần chờ khác, không cắt vào 12 giây chung; bỏ `MediaPushLedger.DefaultPath()` nếu không dùng; song song PUT ảnh giữ 2 nhưng nhường: PUT dùng `_bulkHttp` (kiểm là không dùng chung giới hạn kết nối với `_http`).
- **T9 (user chốt "Chừa lại")** `HubVideoRetention.AllVideoNames` (nút/bước xoá TOÀN BỘ video trên Hub của app Scrape, mọi nơi gọi) bỏ qua tên `videos/hv-<chữ số>…mp4` của Harvest, dùng chung một hàm nhận diện tên với bộ đẩy. `ExpiredNames` (hạn 30 ngày) giữ nguyên, vẫn áp cho `hv-`. SKU của Scrape vô tình bắt đầu bằng `hv-` nhưng không đúng dạng tên Harvest thì vẫn xoá như cũ. Câu hỏi xác nhận của nút (nếu có số đếm) đếm theo danh sách đã chừa.

## 8. Vòng sửa 2 (vòng cuối; sau nghiệm thu 28/37 và phản biện vòng 1)

Mỗi mục phải có test đỏ khi gỡ phần sửa. Test tái hiện có sẵn: `scratchpad\pb-media2`. Bộ mutant của nghiệm thu: `scratchpad\nt2-tools\spec.py`, kết quả `nt2-mut-out\summary.txt`.

- **V1 (nặng) Hai máy cùng đẩy.** Hub đã có cặp `hv-` HỢP LỆ khác cùng itemId thì tải meta của nó (trần cỡ, hạn ngắn), so `SavedAt` với bản của máy mình: Hub mới hơn hoặc bằng → KHÔNG đẩy, KHÔNG xoá, đếm "Hub có bản mới hơn", ghi sổ để không lặp; Hub cũ hơn → đẩy rồi xoá bản cũ như hiện nay. Không đọc được meta Hub → không đẩy video SP đó lượt này, không xoá, không ghi sổ, tính lỗi riêng SP (không đụng bộ đếm mất kết nối nếu Hub có trả lời HTTP). Meta hỏng thật (đọc được nhưng sai dạng/sai itemId) → coi là rác: đẩy bản mình, không xoá rác. Máy B: khi một itemId có từ hai cặp hợp lệ thì chọn theo `SavedAt` lớn nhất, không theo `Mtime`. `KiemLaiTatCa` cũng theo luật này. Test hai máy chung một Hub giả, cả hai thứ tự đẩy, lặp qua lại ba lượt: bản mới luôn còn, số PUT/DELETE không tăng mãi. Bản giả phải giữ `Mtime` thật (không đặt lại mỗi lần hỏi).
- **V2 Ảnh lỗi dai dẳng không được chặn video.** Chỉ kết luận `ConnectionLost` khi lỗi là không nối được / hết giờ, hoặc khi `StatsAsync` hỏi lại ngay sau đó cũng hỏng. Nếu Hub còn trả lời HTTP → dừng riêng phần ẢNH của lượt ("Hub liên tục từ chối một số ảnh", kèm mã HTTP), vẫn làm video, kết cục không phải `ConnectionLost`. Ảnh lỗi tạm ở lượt trước xếp SAU ảnh khác ở lượt sau, để vài ảnh hỏng không che ảnh tốt. 401/403/507 giữ nguyên. Hai test đang khoá hành vi cũ được sửa theo luật mới.
- **V3** Không đụng file Harvest đang cần ghi đè: bộ đẩy bỏ qua lượt này SP đang có việc ảnh/video trong hàng đợi media; đọc file theo cách không cản được `File.Move(overwrite)` lâu (đọc một mạch vào bộ nhớ rồi đóng ngay; mở thử thất bại do khoá thì bỏ qua SP lượt này). Sửa chú thích sai. Manifest bị khoá lúc quét thì SP bị bỏ qua phải được đếm và báo ("N SP đang bận, lượt sau đẩy"). Quét không được làm `File.Delete`/`File.Move` của Harvest hỏng (mở với `FileShare.ReadWrite | FileShare.Delete`).
- **V4** Sổ đếm riêng SP có ảnh và SP có video; thư mục video chưa có mà sổ chỉ có ảnh → bình thường. Một thư mục lỗi chỉ dừng phần của nó (ảnh hoặc video), phần kia vẫn đẩy, kết cục vẫn báo lỗi rõ thư mục nào.
- **V5** Máy B: kết luận cục bộ là `DifferentVideo`, hoặc `.none.json`, hoặc bản cục bộ hỏng/dở (`Partial`) thì hỏi thêm Hub; Hub có bản qua ĐỦ các kiểm (itemId, md5, `CheckHubAsync`) thì dùng bản Hub, không thì giữ nguyên kết luận cục bộ. Bản cục bộ hợp lệ vẫn luôn thắng. Không ghi/xoá gì trong `videosDir`. (Đổi B3.2, sửa hai test khoá hành vi cũ.)
- **V6 Giao diện và vòng tự đẩy.** (a) Bấm "Dừng đẩy" rồi lượt cào kết thúc trước khi vòng tắt hẳn: lượt mới không được mất. (b) Vòng tự đẩy đang CHỜ (không có lượt chạy) thì nút "Đẩy media lên Hub" vẫn bấm được, lượt tay chạy ngay, vòng chờ không huỷ nợ. (c) `PushNote` do người dùng vừa bấm / lỗi quét không bị lượt làm mới nền ghi đè (hết luôn bài chập chờn `HarvestMediaPushTests.cs:673`, lặp 200 lần xanh). (d) Bỏ tick trong lúc chờ thử lại mạng → không chạy thêm lượt nào (W14). (e) Câu ô "Kiểm lại cả SP đã đẩy" nói rõ video trên Hub hết hạn sau 30 ngày thì tick ô này để đẩy lại.
- **V7 Hạn 120 giây của extension.** Tổng thời gian lập kế hoạch (manifest + meta + `CheckHubAsync`) và tổng thời gian một lần `/file` (meta + chờ khe + tải mp4) đều phải có ngân sách chung ≤ 110 giây; quá thì trả lý do thử lại, không để extension hết giờ. Tải meta có trần byte (1 MB). Ổ đầy khi ghi kho đệm → lý do riêng, không báo "không đọc được Hub". Trần 3 GB của kho đệm áp cả trong phiên (dọn bản cũ nhất không đang dùng trước khi tải).
- **V8 Test còn thiếu** (mỗi chỗ phá phải đỏ): `_fileGate` tối đa 2 file trong RAM; trần 3 lượt tải Hub; chặn ghi sổ khi `!_loaded`; md5 ở `EnsureCachedAsync` và `ReadFileAsync` (file bị thay giữa hai bước); nợ phát sinh lúc `ConnectionLost`/`Failed`; `netRetries` về 0; B16c; T7b; W20–W24 (nối dây `RunHarvestAsync`: truyền cờ dừng, cờ tự đẩy, `_harvestRunFatal`; tách thêm hàm nếu cần); B33g (trần 30 MB); N2h/N2i (hằng 20/100 giây); T4c/T4e/X2; T6d; W15/W17 (đóng app); N1k; B15g; B32j2. Chỗ nào tương đương hành vi thì nói rõ lý do, không bỏ qua.
- **Không làm:** câu chữ hộp xác nhận của Scrape; `HarvestVideoSaver` xoá json trước khi đổi tên; Hub; `suite/**`; extension. Ghi ở NGOÀI PHẠM VI nếu thấy thêm.

## 9. Vòng sửa 3 (user cho "sửa nốt", 02/12)

Kết quả vòng 2: nghiệm thu 5/8 ĐẠT, 3/8 đạt một phần (V3, V5, V7); phản biện 2 TRUNG BÌNH + 1 lỗ test + 3 NHẸ. Mốc trước vòng 3: `scratchpad\moc-media-v3`. Bằng chứng: `scratchpad\pb-media3\ban\workspace\tests\Shopee.Core.Tests\MassUpload\Video\VideoServiceVong2Tests.cs` (bài `PB3_*`), `PB3Probe.cs`; nghiệm thu `scratchpad\nt3-*` (`nt3-mut-out\summary.txt`, `nt3-mut4-out\summary.txt`, `nt3-probe-out.txt`, stack treo `nt3-*hangstack*.txt`).

- **M1 (TRUNG BÌNH) `SavedAt` là giờ TẢI XONG, không phải giờ cào.** Máy B: lọc trước các cặp qua được đối chiếu mã video hiện hành (`CheckHubAsync` / JSON Hub của SP), RỒI mới xếp theo `SavedAt`; không cặp nào khớp thì mới trả kết luận "khác video". Máy A: Hub có bản `SavedAt` mới hơn hoặc bằng nhưng `ShopeeVideoId` KHÁC bản mình ⇒ vẫn đẩy bản mình, KHÔNG xoá bản kia. Bỏ giới hạn "xét tối đa 4 cặp" theo Mtime nếu nó làm sót cặp khớp. Test: ca `PB3_HaiCap_SavedAtMoiHonLaVideoCu_…` và chiều máy A; ≥ 2 cặp của máy khác (bắt mutant `Take(1)`).
- **M2 (TRUNG BÌNH) V5 giữ kết luận cục bộ.** SP cục bộ `.none.json` / `Partial` / `DifferentVideo` hỏi Hub mà bản Hub trượt kiểm ⇒ trả lại kết luận CỤC BỘ. Test ca `PB3_NoneJson_…`, `PB3_Partial_…`; thêm test nhánh khoá file ở `CheckDisk`.
- **M3 Test `HubClient.DownloadBytesLimitedAsync`** qua TCP thật (kiểu `HubLimitedDownloadTests`): khai cỡ quá trần, không khai cỡ mà gửi quá trần, gửi nửa thân rồi im (hạn idle), hạn tổng, 404 ⇒ null.
- **M4 V3:** sửa chú thích hứa "không cản `File.Move(overwrite)`" cho đúng (chỉ cản trong lúc đọc, Harvest tự thử lại); bài test thật sự gọi `File.Move(overwrite)` / `File.Delete` trong lúc bộ đẩy giữ file và khoá được bit `FileShare.Delete`; test dương cho `BusyItems` phần video.
- **M5 0 cảnh báo:** bỏ 16 cảnh báo CA1416 ở `MediaHubPusherVong2Tests.cs:532-546` (guard nền tảng / attribute phù hợp, không tắt cảnh báo toàn project).
- **M6 Nút đẩy tay:** một thư mục lỗi thì hộp xác nhận nêu rõ phần lỗi và vẫn cho đẩy phần còn lại (giống vòng tự đẩy); sửa bài `T4_Nut_…KhongHoiXacNhan` theo luật mới.
- **M7 Mồ côi:** bộ đẩy xoá mp4 / meta mồ côi của SP khi chúng cũ hơn một ngưỡng có tên (≥ 6 giờ, đủ chắc không phải máy khác đang đẩy dở); meta rác không làm máy B tải lại mỗi lần lập kế hoạch (nhớ trong phiên).
- **M8 Test treo / chập chờn:** tìm và chặn chỗ rò vòng nền `ImagePrepWorker` trong `Shopee.Core.Tests` (worker không được dừng sau test) — nguyên bộ phải chạy hết không treo ≥ 3 lần liền. `VideoServiceHubTests.T8_KeHoachQuaNganSach…` (ngân sách 400 ms) không còn phụ thuộc giờ thật.
- **M9 Lặt vặt:** đọc meta video có BOM như `VideoMeta.TryRead`; máy không có nguồn Hub không bao giờ nhận lý do "đang lấy từ Hub"; soi khe `StopPush` (`HarvestRuntime.cs:98-107`) — có thật thì sửa và test, không thì ghi lý do.
- Mỗi mục có test đỏ khi gỡ phần sửa. Không nới / bỏ / tắt test để xanh; buộc phải đổi thì nêu lý do.
- **M10 (thợ vòng 3 tự phát hiện, NẶNG) Máy đẩy SAU xoá cặp video ĐÚNG của máy đẩy trước:** máy A đẩy video mới (`SavedAt` 10:05), máy B đẩy video cũ (`SavedAt` 11:00) thì B xoá cặp của A vì "cũ hơn". Sửa: chỉ xoá cặp cũ hơn khi CÙNG mã video (`!IsOtherVideo`); khác mã video thì giữ cả hai (máy xuất đã chọn cặp khớp video hiện hành theo M1; cặp thừa hết hạn 30 ngày). `MediaHubPusher.cs` khoảng :787. Test hai chiều, hai máy, cả hai thứ tự đẩy.

## 10. Vòng sửa 4 — sau phản biện vòng 3 (user cho "sửa nốt")

Bằng chứng: `scratchpad\pb-media4\ban\workspace\tests\Shopee.Core.Tests\PB4Tests.cs` (3 bài tái hiện), `scratchpad\pb-media4\mut-out*`. Mốc trước vòng này: `scratchpad\moc-media-v4`.

- **M11 (TRUNG BÌNH) Dọn mồ côi đua với máy đang đẩy nốt meta** (`MediaHubPusher.cs:772`, `:916-926`, `:812-830`; bài `PB4_MoCoi_DuaHaiMay_…`). Bên ĐẨY: mp4 là `Same` theo ảnh chụp manifest mà lượt này không PUT mp4 ⇒ trước khi ghi sổ phải xác nhận mp4 còn trên Hub (đọc lại mục manifest; mp4 đã cũ gần hạn 30 ngày thì PUT lại cùng bytes để làm mới `Mtime` — tên theo nội dung nên an toàn). Bên DỌN: đọc manifest MỚI ngay trước khi xoá mồ côi, bỏ qua mp4 nếu lúc đó đã có meta cùng md5; ngưỡng tuổi so theo giờ Hub (không theo đồng hồ máy) nếu có thể.
- **M12 (TRUNG BÌNH) Xoá cặp cũ kéo theo mp4 dùng chung** (`DeleteOldPairAsync` `:888-892`; bài `PB4_XoaCapCuCungVideo_…`). Chỉ xoá mp4 khi không còn meta nào NGOÀI danh sách xoá trỏ tới cùng md5 trong `onHub`.
- **M13 (TRUNG BÌNH) Thiếu mã video một bên** (`IsOtherVideo` `:852`, dùng ở `:788`; bài `PB4_BanMinhThieuMaVideo_…`). Chỉ xoá cặp khác khi CHẮC cùng video (hai bên đều có mã và bằng nhau). Luật bỏ đẩy: không áp khi bản Hub thiếu mã còn bản mình có mã. Sửa `M1_ThieuMaVideoMotBen_…` theo luật mới.
- **M14 (NHẸ)** Không đọc được JSON Hub (`VideoService.cs:325`) thì giữ lý do cục bộ như nhánh lỗi manifest; thêm test.
- Đưa 3 bài `PB4_*` vào repo thành test xanh. Mỗi mục có test đỏ khi gỡ phần sửa. Không nới / bỏ / tắt test để xanh.
- **M15 (nghiệm thu vòng 3, NHỎ)** Máy A chỉ đọc tối đa 4 cặp của máy khác theo `Mtime` (`MediaHubPusher.cs:64,859`); từ M10 cặp khác video không bị xoá nên số cặp tăng dần ⇒ cặp CÙNG video mới hơn ở vị trí ≥ 5 bị bỏ sót, đẩy thừa. Sửa: xét cặp cùng mã video trước (meta đọc theo thứ tự ưu tiên), hoặc nâng trần có tên kèm lý do. Test ca 4 cặp cũ Mtime mới + 1 cặp cùng video mới hơn Mtime cũ.
- **M16 (nghiệm thu vòng 3, nghi ngờ)** Soi khe kép `StopPush` + vòng mới + lượt cào kết thúc làm vòng cũ ăn nợ của vòng mới (`HarvestRuntime.cs:130,202`); có thật thì sửa (nợ gắn với vòng sở hữu) và test bằng móc khe.

Kết quả vòng 3 (02/12): nghiệm thu ĐẠT 10/10 (Core.Tests nguyên bộ 3/3 lượt không treo; 61/65 mutant đỏ, 4 tương đương); phản biện 3 TRUNG BÌNH (M11–M13) + 1 NHẸ (M14).

Kết quả vòng 4 (02/12): nghiệm thu ĐẠT 6/6 (Core.Tests nguyên bộ 3/3, 15/17 mutant đỏ); phản biện: không có lỗi chặn push, còn vài khe đua hiếm.

## 11. Vòng sửa 5 (gọn) — sau vòng 4

Bằng chứng: `scratchpad\pb-media5\ban\workspace\tests\Shopee.Core.Tests\PB5Probe.cs` (P1–P4), `scratchpad\nt-media5\workspace\tests\Shopee.Core.Tests\PB5Probe.cs`, `scratchpad\pb-media5\mut-out\summary.txt`, `scratchpad\nt5-mut-out\`.

- **M17** KHÔNG xoá mp4 mồ côi nữa; chỉ xoá META mồ côi (meta không có mp4). Mp4 thừa chờ hạn 30 ngày của Hub. Đóng khe lệch giờ (P1) và khe đọc-rồi-xoá (P2). Sửa chú thích `MediaHubPusher.cs:973-974` cho đúng.
- **M18** `DeleteOldPairAsync`: trước khi xoá mp4 của cặp cũ, đọc manifest MỚI và áp `StillReferenced` trên manifest đó; đọc không được thì chỉ xoá meta (P3, ba máy).
- **M19** Test cho nhánh `Different` của `EnsureMp4OnHubAsync` (không PUT đè tên có nội dung khác) và nhánh manifest xác nhận trả 401/403 (dừng hẳn); khoá con số trần 32 (P4: cặp cùng video ở vị trí 33 vẫn bị bỏ sót là chấp nhận, nhưng trần phải đúng 32 — đổi 5 thì đỏ).
- **M20** Bỏ khẳng định vô nghĩa `ranY` ở `MediaHubPusherVong4Tests.cs:62,64`.
- 4 bài P1–P4 đưa vào repo với khẳng định ĐÚNG (P4 khẳng định hành vi đã chấp nhận). Mỗi mục có test đỏ khi gỡ.
