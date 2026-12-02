using Shopee.Core.BigSeller;
using Shopee.Core.Coordination;
using Shopee.Core.Scrape;

namespace OpenMultiBraveLauncherV3;

internal static class LauncherRunnerLoop
{
    // Khoảng nghỉ giữa 2 link KHÔNG còn là hằng ở đây: đọc từ config của lượt chạy (cfg.RestMinMs/RestMaxMs —
    // nguồn = cấu hình Scrape của máy hoặc tham số Hub giao). Mặc định của InstanceConfig đúng bằng 2 hằng cũ
    // (120_000/240_000) nên bản không đặt gì vẫn nghỉ 120–240s như trước. Xem Shopee.Core.Scrape.ScrapeRestWindow.
    private const int VideoMaxDurationS = 60;
    private const int MaxDownloadRetries = 1;
    private static readonly Random RestRandom = new();

    /// <summary>Dòng "Bigseller Account: … | Shopee Account: …" hiển thị trên overlay thông báo.</summary>
    internal static string BuildAccountHeader(InstanceConfig config) =>
        BuildAccountHeader(config, "Bigseller Account", config.BigSellerAccountName);

    /// <summary>Như trên nhưng nhãn / giá trị đầu dòng do caller đặt (Harvest: "Sheet: …").</summary>
    internal static string BuildAccountHeader(InstanceConfig config, string label, string? value)
    {
        var shown = string.IsNullOrWhiteSpace(value) ? "?" : value.Trim();
        return $"{label}: {shown} | Shopee Account: {ShopeeAccountName(config)}";
    }

    private static string ShopeeAccountName(InstanceConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.Label))
            return config.Label.Trim();
        // Fallback: lấy phần đầu (email/username) của dòng đăng nhập "email|pass|…".
        var first = (config.ShopeeAccountLogin ?? "").Split('|', '\t', ' ')[0].Trim();
        return string.IsNullOrWhiteSpace(first) ? "?" : first;
    }

    public static async Task RunAsync(
        int cdpPort,
        DirectoryInfo profileRoot,
        InstanceConfig config,
        Action<string> log,
        Action onProgress,
        CancellationToken cancellationToken,
        Func<Task>? onBeforeExtensionReady = null,
        Func<Task>? onAfterExtensionReady = null,
        Action<bool>? onCaptchaState = null,
        Func<Task>? onScrapeSucceeded = null,
        Func<int, string, string, Task>? onProductScraped = null)
    {
        var sheet = config.DataSheet?.Trim()
            ?? throw new InvalidOperationException("Thiếu sheet.");

        var runRow = config.GetEffectiveRunRow() ?? config.StartRow;
        if (runRow is not > 0)
            throw new InvalidOperationException("Thiếu dòng tiếp theo / từ dòng.");

        if (!config.TryValidateRunRow(runRow.Value, out var rangeError))
            throw new InvalidOperationException(rangeError ?? "Dòng chạy ngoài phạm vi.");

        var startRow = runRow.Value;

        // Khoảng nghỉ giữa 2 link của lượt này (cấu hình máy / tham số Hub). Resolve là chốt an toàn: 0 hoặc
        // max<min đều về khoảng hợp lệ, mặc định 120–240s = đúng hành vi trước khi có cấu hình.
        var restWindow = ScrapeRestWindow.Resolve(config.RestMinSeconds, config.RestMaxSeconds);

        // HUB-MODE: nguồn link là kho Hub (Postgres) theo HubAccountId — KHÔNG cần workbook file. Excel-mode giữ
        // nguyên: bắt buộc file tồn tại. Guard file chỉ chạy ở excel-mode (workbookPath hub-mode có thể rỗng).
        var useHubData = config.UseHubData;
        var hubAccountId = config.HubAccountId;
        var workbookPath = config.WorkbookPath;
        if (!useHubData && (string.IsNullOrWhiteSpace(workbookPath) || !File.Exists(workbookPath)))
            throw new InvalidOperationException(
                "Workbook không tồn tại — kiểm tra cấu hình ở mục BigSeller.");

        var endRow = config.EndRow;
        if (endRow is null || endRow < startRow)
            endRow = await ScrapeLinkSource.ResolveEndRowAsync(
                workbookPath, sheet, startRow, cancellationToken, useHubData, hubAccountId);

        config.EndRow = endRow;

        log(useHubData
            ? $"Đang tải dữ liệu (kho Hub): {sheet} dòng {startRow}–{endRow}… (nghỉ giữa link {restWindow})"
            : $"Đang tải dữ liệu: {sheet} dòng {startRow}–{endRow}… (nghỉ giữa link {restWindow})");
        var fetch = await ScrapeLinkSource.FetchSheetLinksAsync(
            workbookPath, sheet, startRow, endRow.Value, cancellationToken, useHubData, hubAccountId);
        var items = fetch.Items;

        // 2 dòng đếm này phải chạy TRƯỚC nhánh "khối rỗng" bên dưới — trước đây nhánh đó ném ngay ở trên nên
        // người dùng không bao giờ thấy LÝ DO khối bị bỏ.
        if (fetch.SkippedMissingProductName > 0)
            log($"Bỏ qua {fetch.SkippedMissingProductName} dòng vì cột F (tên SP) trống.");
        if (fetch.SkippedMissingLink > 0)
            log($"Bỏ qua {fetch.SkippedMissingLink} dòng vì cột A không có link hợp lệ.");

        if (items.Count == 0)
        {
            // 0 item + 2 bộ đếm skip = 0 nghĩa là KHÔNG CÓ BẰNG CHỨNG các dòng này tồn tại-nhưng-thiếu-input:
            // hub-mode lọc phía server nên 2 bộ đếm luôn 0 (kho trả rỗng vì lý do gì đó thì cũng y hệt), còn
            // excel-mode thì startRow > tổng dòng thật (user vừa xoá dòng cuối giữa lượt) cũng ra 0/0. Đóng dấu
            // "đã phủ" lúc này là ghi xong cả khối lên ledger mà không mở một link nào — mất dòng âm thầm đúng
            // lớp S1. Giữ đường lỗi cũ: chunk Errored → allocator vá + stall-skip ghi SỔ BỎ QUA (có dấu vết).
            if (fetch.SkippedMissingProductName + fetch.SkippedMissingLink == 0)
                throw new InvalidOperationException("Không có link hợp lệ trong khoảng dòng đã chọn.");

            // MỌI dòng trong khối đều THIẾU INPUT (cột A không link / cột F trống) — CÓ bằng chứng qua 2 bộ
            // đếm → không có gì để cào. TRƯỚC ĐÂY ném lỗi → chunk Errored → allocator vá lại đúng khối ấy,
            // mỗi dòng đốt 3 lượt mở Brave rồi mới bị bỏ (sheet 30 dòng trống ≈ 90 lượt mở Brave) mà log
            // không nói vì sao. Nay coi khối là ĐÃ PHỦ rồi kết thúc chunk BÌNH THƯỜNG (phase "finished" →
            // ScrapeRunner đọc LastCompletedRow = hết khối → "✓ Xong dòng from–to", chạy tiếp khối kế).
            // KHÔNG ghi vào sổ BỎ QUA: sổ đó chỉ dành cho dòng CÓ input mà cào fail (xem docstring SkippedRows).
            config.LastCompletedRow = endRow.Value;
            config.NextRunRow = endRow.Value + 1;
            config.RunnerRunning = false;
            config.RunnerPhase = "finished";
            config.LastRunnerMessage = $"Khối dòng {startRow}–{endRow.Value}: 0 link hợp lệ " +
                $"(thiếu tên SP: {fetch.SkippedMissingProductName}, thiếu link: {fetch.SkippedMissingLink}) — coi như đã phủ, sang khối kế.";
            log(config.LastRunnerMessage);
            config.ProgressSyncedAt = DateTimeOffset.Now;
            onProgress();
            return;
        }

        if (onBeforeExtensionReady is not null)
            await onBeforeExtensionReady().ConfigureAwait(false);

        await ExtensionRunnerAutomation.EnsureRunnerExtensionReadyAsync(
            cdpPort, profileRoot, log, cancellationToken, onCaptchaState: onCaptchaState).ConfigureAwait(false);

        if (onAfterExtensionReady is not null)
            await onAfterExtensionReady().ConfigureAwait(false);

        await ExtensionRunnerAutomation.TrimAuxiliaryTabsAsync(cdpPort, cancellationToken)
            .ConfigureAwait(false);

        await ExtensionRunnerAutomation.TryApplyFormConfigAsync(
            cdpPort, profileRoot, sheet, config.StartRow, config.EndRow ?? endRow, cancellationToken).ConfigureAwait(false);

        config.RunLog ??= [];
        config.RunnerRunning = true;
        config.RunnerPhase = "starting";
        config.LastRunnerMessage = "Đang chuẩn bị…";

        int? tabId = null;
        var totalLinks = items.Count;

        await PushDisplayStateAsync(
            cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
            0, totalLinks, null, cancellationToken).ConfigureAwait(false);

        // Tiêu đề tài khoản (BigSeller + Shopee) — cố định trong 1 lượt RunAsync; hiện trên overlay.
        var accountHeader = BuildAccountHeader(config);

        try
        {
            var captchaWaitedRow = -1;   // dòng đã CHỜ-giải-captcha 1 lần (chống lặp vô hạn nếu captcha lại hiện)
            for (var index = 0; index < items.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var item = items[index];
                var rowNumber = item.RowNumber;
                var rowData = item.RowData;
                var link = item.Link;
                var sku = ExtractSkuFromRow(rowData, rowNumber);

                config.CurrentRow = rowNumber;
                config.RunnerPhase = "opening";
                config.LastRunnerMessage = $"Đang mở link {index + 1}/{totalLinks} — dòng {rowNumber} (SKU: {sku}).";

                await PushDisplayStateAsync(
                    cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                    index + 1, totalLinks, tabId, cancellationToken).ConfigureAwait(false);
                onProgress();

                var statusText = $"{accountHeader}\nĐang mở link {index + 1}/{totalLinks} — dòng {rowNumber}.";
                await PageCdpHelper.ClearShopeeApiDataAsync(cdpPort, link, cancellationToken).ConfigureAwait(false);

                var step = await ExtensionRunnerAutomation.ExecuteScrapeStepAsync(
                    cdpPort,
                    profileRoot,
                    link,
                    rowNumber,
                    statusText,
                    config.DisplayName,
                    sku,
                    tabId,
                    cancellationToken).ConfigureAwait(false);

                if (step.Aborted)
                    throw new OperationCanceledException();

                if (step.TrafficError)
                {
                    MarkTrafficBlock(config, rowNumber);
                    await PushDisplayStateAsync(
                        cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                        index + 1, totalLinks, step.TabId, cancellationToken).ConfigureAwait(false);
                    onProgress();
                    log(config.LastRunnerMessage ?? "");
                    return;
                }

                if (step.ProxyError)
                {
                    config.RunnerPhase = "paused";
                    config.LastRunnerMessage = step.Message ?? $"Lỗi proxy dòng {rowNumber}.";
                    await PushDisplayStateAsync(
                        cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                        index + 1, totalLinks, step.TabId, cancellationToken).ConfigureAwait(false);
                    onProgress();
                    log(config.LastRunnerMessage);
                    return;
                }

                if (step.Captcha && !step.ScrapeOk)
                {
                    // Captcha giữa lúc scrape → BÁO NGAY ở cột Trạng thái + GIỮ cửa sổ Brave MỞ để giải tay
                    // (trước đây đóng cửa sổ ngay → chưa kịp giải, Shopee đã hủy phiên). Chờ giải tay 1 lần
                    // (extension giữ trang /verify + chờ). Giải xong → cào LẠI đúng dòng này; quá hạn / chưa
                    // giải → dừng (paused) cho user xử lý. captchaWaitedRow chống lặp vô hạn nếu captcha lại hiện.
                    config.RunnerPhase = "paused";
                    config.CaptchaError = true;   // cột "Trạng thái" hiện "🚫 Captcha" NGAY (RowStatus + RefreshRunStatusFromConfig)
                    config.CaptchaUrl = link;   // lưu LINK ĐÍCH đang mở (KHÔNG lưu trang /verify) → "Kiểm tra tk lỗi" mở lại đúng link này
                    config.LastRunnerMessage = $"🚫 Captcha dòng {rowNumber} ({config.DisplayName}) — GIẢI TAY trong cửa sổ Brave (đang giữ mở)…";
                    await PushDisplayStateAsync(
                        cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                        index + 1, totalLinks, step.TabId, cancellationToken).ConfigureAwait(false);
                    onProgress();
                    log(config.LastRunnerMessage);

                    if (step.TabId is int captchaTab && rowNumber != captchaWaitedRow)
                    {
                        captchaWaitedRow = rowNumber;
                        var chk = await ExtensionRunnerAutomation.CheckBeforeNextLinkAsync(
                            cdpPort, profileRoot, captchaTab, rowNumber, config.DisplayName, sku, cancellationToken)
                            .ConfigureAwait(false);
                        if (chk.Aborted)
                            throw new OperationCanceledException();
                        if (chk.Ok)
                        {
                            // Giải captcha xong → cào LẠI đúng dòng này (lùi index để for lặp lại item hiện tại).
                            config.CaptchaError = false;
                            config.RunnerPhase = "opening";
                            tabId = chk.TabId ?? tabId;
                            onProgress();
                            log($"Đã giải captcha dòng {rowNumber} → cào lại dòng này.");
                            index--;
                            continue;
                        }
                    }
                    // Chưa giải / quá hạn → dừng tại chỗ (giữ tiến độ) cho user xử lý (bấm Tiếp tục để chạy lại).
                    config.LastRunnerMessage =
                        $"🚫 Dừng vì captcha - {config.DisplayName}, dòng {rowNumber} (SKU: {sku}). Giải tay rồi bấm Tiếp tục.";
                    await PushDisplayStateAsync(
                        cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                        index + 1, totalLinks, step.TabId, cancellationToken).ConfigureAwait(false);
                    onProgress();
                    log(config.LastRunnerMessage);
                    return;
                }

                if (step.NeedLogin && !step.ScrapeOk)
                {
                    // BigSeller báo "log in first" → token tk BigSeller đã mất phiên. Mọi dòng còn lại sẽ
                    // fail y hệt → DỪNG hẳn job tk này (phase "needlogin" để ScrapeRunner.Classify nhận biết
                    // và KHÔNG vá/retry), báo rõ cần đăng nhập lại BigSeller.
                    // CHẨN ĐOÁN "mất đi đâu": đọc token NGAY lúc bị login-first.
                    //  • còn muc_token + còn hạn → SERVER đá phiên (nhiều phiên/IP), không phải mất token client.
                    //  • không có muc_token → token bị mất/clobber phía client.
                    var tokenAtFail = await BigSellerCookieEngine.GetAuthCookieDebugAsync(cdpPort).ConfigureAwait(false);
                    config.RunnerPhase = "needlogin";
                    config.LastRunnerMessage =
                        step.Message ?? $"⚠ BigSeller mất đăng nhập (log in first) - {config.DisplayName}, dừng tại dòng {rowNumber}. Cần đăng nhập lại tài khoản BigSeller.";
                    await PushDisplayStateAsync(
                        cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                        index + 1, totalLinks, step.TabId, cancellationToken).ConfigureAwait(false);
                    onProgress();
                    log($"{config.LastRunnerMessage} [token lúc bị login-first: {tokenAtFail}]");
                    return;
                }

                // SW của extension chết KHÔNG hồi (vd sau khi relaunch đổi proxy giữa chừng) → mọi link sau
                // báo "No SW", KHÔNG click được nút scrape (chỉ tải video rồi sang dòng kế → "chạy mà không
                // cào"). Ném lỗi extension để runner tự ĐÓNG/MỞ LẠI profile (dựng lại service worker) rồi chạy
                // tiếp ĐÚNG dòng, thay vì im lặng "No SW" mọi dòng. (retryExtensionStart cap 4 lần chống lặp.)
                if (!step.ScrapeOk && ((step.Message?.Contains("No SW", StringComparison.OrdinalIgnoreCase) ?? false) || (step.Message?.Contains("Brave không lắng nghe", StringComparison.OrdinalIgnoreCase) ?? false) || (step.Message?.Contains("actively refused", StringComparison.OrdinalIgnoreCase) ?? false) || !await RunnerExtensionTargets.IsCdpPortReachableAsync(cdpPort, cancellationToken).ConfigureAwait(false)))
                    throw new InvalidOperationException(
                        $"Extension Shopee Data Runner mất kết nối CDP (No SW) tại dòng {rowNumber} — mở lại profile để dựng lại service worker.");

                tabId = step.TabId ?? tabId;

                var scrapeOk = step.ScrapeOk;
                if (scrapeOk)
                {
                    config.CaptchaError = false;   // cào được lại → hết captcha → cột Trạng thái về bình thường
                    // GHI NHẬN dòng đã scrape NGAY (trước bước video). Nếu extension/CDP rớt giữa chừng,
                    // reload có thể làm rớt service worker → launcher relaunch profile và chạy lại RunAsync.
                    // Nếu chưa ghi nhận, RunAsync resume ĐÚNG dòng cũ → mở lại link → scrape → reload → LẶP VÔ HẠN.
                    // Ghi nhận sớm ⇒ relaunch resume ở dòng KẾ. Video tải sau là phụ; mất video 1 dòng ≪ kẹt lặp.
                    config.LastCompletedRow = rowNumber;
                    config.NextRunRow = rowNumber + 1;

                    if (step.Captcha)
                        log($"Đã giải captcha và click scrape - dòng {rowNumber}.");
                    log($"Đã click scrape - dòng {rowNumber}.");
                    // GHI NGƯỢC token BigSeller server-VỪA-XOAY về file: cào xong = token browser CÒN SỐNG +
                    // server vừa cấp token mới → lưu token MỚI NHẤT vào file để process khác (bị rớt token)
                    // nạp lại token HIỆN HÀNH thay vì token tĩnh đã "ôi" → không đập server bằng token chết
                    // (chuỗi auth-thất-bại dồn dập chính là thứ châm ngòi BigSeller đá nguyên account).
                    if (onScrapeSucceeded is not null)
                        await onScrapeSucceeded().ConfigureAwait(false);

                    if (onProductScraped is not null)
                    {
                        var targetUrl = !string.IsNullOrWhiteSpace(step.PageUrl) ? step.PageUrl : link;
                        var jsonData = "{}";
                        // Chỉ bọc bước trích xuất: lỗi (kể cả huỷ) KHÔNG được làm mất onProductScraped — handler
                        // cần được gọi để ghi nhận dòng (vd sổ lỗi fan-out), nếu không resume sẽ không bao giờ thử lại.
                        try
                        {
                            var rawGzip = await PageCdpHelper.ExtractShopeeApiDataAsync(cdpPort, targetUrl, cancellationToken).ConfigureAwait(false);
                            var decompressed = ShopeeApiDataHelper.TryDecompress(rawGzip);
                            jsonData = !string.IsNullOrWhiteSpace(decompressed) ? decompressed : "{}";
                            if (jsonData != "{}")
                            {
                                log($"[Dữ liệu SP] Đã trích xuất JSON Shopee API khớp cho SKU {sku} (dòng {rowNumber})");
                            }
                            else
                            {
                                log($"[Dữ liệu SP] Không tìm thấy JSON Shopee API khớp cho dòng {rowNumber} → dòng này sẽ vào sổ lỗi (JSON rỗng, BigSeller từ chối). Dùng nút \"Cào lại SP lỗi\" để lấy lại JSON rồi đồng bộ.");
                            }
                        }
                        catch (Exception ex)
                        {
                            jsonData = "{}";
                            log($"[Dữ liệu SP] Lỗi trích xuất JSON Shopee API dòng {rowNumber}: {ex.Message} → dòng này sẽ vào sổ lỗi (JSON rỗng). Dùng nút \"Cào lại SP lỗi\" để lấy lại JSON rồi đồng bộ.");
                        }
                        try
                        {
                            await onProductScraped(rowNumber, targetUrl, jsonData).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            log($"Fan-out SP dòng {rowNumber} gặp lỗi: {ex.Message}");
                        }
                    }
                    await TryShowOverlayAsync(
                        cdpPort, profileRoot, tabId,
                        $"Đã click scrape - dòng {rowNumber}.\nĐang quét video SKU {sku}…",
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // KHÔNG cào được nhưng vòng lặp vẫn chạy tiếp sang dòng kế → GHI VÀO SỔ BỎ QUA để
                    // ScrapeRunner diff ra và báo RowSkipped. Trước đây chỉ có dòng log này: dòng hỏng nằm
                    // gọn trong khoảng [from..lastDone] mà runner báo là "đã cào" → mất âm thầm, Resume
                    // không bao giờ chạy lại nó.
                    config.AddFailedRow(rowNumber, step.Message ?? "không scrape được");
                    log($"Dòng {rowNumber}: {step.Message ?? "không scrape được."}");
                }

                config.RunnerPhase = "video";
                config.LastRunnerMessage = $"Đang quét video SKU {sku}…";
                log($"Đang quét video SKU {sku} — dòng {rowNumber}…");
                await PushDisplayStateAsync(
                    cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                    index + 1, totalLinks, tabId, cancellationToken).ConfigureAwait(false);
                onProgress();

                await TryShowOverlayAsync(
                    cdpPort, profileRoot, tabId,
                    $"Đang quét video SKU {sku}…",
                    cancellationToken).ConfigureAwait(false);

                var videoOk = false;
                var videoPath = "";
                var pageUrl = step.PageUrl ?? link;
                var rowOutcomeOverlay = ""; // thông điệp kết quả cuối để giữ lại khi bước chờ ghi đè overlay

                try
                {
                    var candidates = await PageCdpHelper.CollectVideoCandidatesAsync(
                        cdpPort, pageUrl, cancellationToken).ConfigureAwait(false);
                    var downloadable = candidates
                        .Where(c => c.Duration is null or < VideoMaxDurationS)
                        .ToList();

                    if (downloadable.Count > 0)
                    {
                        Exception? downloadError = null;
                        for (var attempt = 0; attempt <= MaxDownloadRetries; attempt++)
                        {
                            try
                            {
                                var downloadMsg = attempt == 0
                                    ? $"Đang tải video tốt nhất cho SKU {sku}…"
                                    : $"Thử lại tải video (lần {attempt}) — SKU {sku}…";
                                config.LastRunnerMessage = downloadMsg;
                                log($"{downloadMsg} ({downloadable.Count} video tìm thấy)");
                                await PushDisplayStateAsync(
                                    cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                                    index + 1, totalLinks, tabId, cancellationToken).ConfigureAwait(false);
                                onProgress();
                                await TryShowOverlayAsync(
                                    cdpPort, profileRoot, tabId, downloadMsg, cancellationToken)
                                    .ConfigureAwait(false);

                                var result = await DownloadBestVideoAsync(sku, downloadable, cancellationToken)
                                    .ConfigureAwait(false);
                                videoOk = true;
                                videoPath = result.SavedPath;
                                var savedMsg = string.IsNullOrWhiteSpace(videoPath)
                                    ? $"Đã tải {sku}.mp4 - dòng {rowNumber}"
                                    : $"Đã tải {sku}.mp4\n{videoPath}";
                                config.LastRunnerMessage = savedMsg;
                                log($"Đã tải {sku}.mp4 - dòng {rowNumber}.");
                                rowOutcomeOverlay = savedMsg;
                                await TryShowOverlayAsync(
                                    cdpPort, profileRoot, tabId, savedMsg, cancellationToken)
                                    .ConfigureAwait(false);
                                downloadError = null;
                                break;
                            }
                            catch (Exception ex)
                            {
                                downloadError = ex;
                            }
                        }

                        if (downloadError is not null)
                        {
                            var errMsg = $"Dòng {rowNumber}: lỗi tải video SKU {sku}";
                            config.LastRunnerMessage = errMsg;
                            log($"Không tải được video SKU {sku}: {downloadError.Message}");
                        rowOutcomeOverlay = errMsg;
                            await TryShowOverlayAsync(
                                cdpPort, profileRoot, tabId, errMsg, cancellationToken)
                                .ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        var noVideoMsg = $"Dòng {rowNumber}: không có video phù hợp (SKU {sku})";
                        config.LastRunnerMessage = noVideoMsg;
                        log($"Không có video phù hợp cho SKU {sku} — dòng {rowNumber}.");
                    rowOutcomeOverlay = noVideoMsg;
                        await TryShowOverlayAsync(
                            cdpPort, profileRoot, tabId, noVideoMsg, cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    var errMsg = $"Lỗi quét video dòng {rowNumber}: {ex.Message}";
                    config.LastRunnerMessage = errMsg;
                    log(errMsg);
                    if (!await RunnerExtensionTargets.IsCdpPortReachableAsync(cdpPort, cancellationToken).ConfigureAwait(false))
                        throw new InvalidOperationException($"Extension Shopee Data Runner mất kết nối CDP tại dòng {rowNumber} ({ex.Message}) — mở lại profile.");
                rowOutcomeOverlay = errMsg;
                    await TryShowOverlayAsync(
                        cdpPort, profileRoot, tabId, errMsg, cancellationToken)
                        .ConfigureAwait(false);
                }

                // File local đã có là đủ cho dòng này. Đẩy hub là phụ: lỗi mạng không hạ videoOk, không làm rớt dòng.
                if (!string.IsNullOrWhiteSpace(videoPath) && File.Exists(videoPath))
                    await PushLocalVideoToHubAsync(videoPath, sku, log, cancellationToken).ConfigureAwait(false);

                config.RunLog.Add(new RunnerLogEntry
                {
                    RowNumber = rowNumber,
                    Sku = sku,
                    ScrapeOk = scrapeOk,
                    VideoOk = videoOk,
                    VideoPath = videoPath,
                });
                if (config.RunLog.Count > 200)
                    config.RunLog.RemoveRange(0, config.RunLog.Count - 200);

                // CHỈ ghi nhận "đã xong" khi ĐÃ SCRAPE ĐƯỢC. Trước đây ghi VÔ ĐIỀU KIỆN ở đây nên dòng lỗi
                // TẠM (không thuộc nhóm Aborted/ProxyError/Captcha/NeedLogin/"No SW" — vd "Tab scrape tạm mất
                // kết nối", "Extension không phản hồi.") vẫn bị đánh dấu xong: ScrapeRunner.LastDoneOf đọc
                // LastCompletedRow → phần vá tính từ lastDone+1 nên KHÔNG bao giờ chạy lại dòng đó, và cơ chế
                // bỏ-dòng-kẹt (MaxStallRetries, chỉ kích hoạt khi lastDone KHÔNG tiến) cũng không thấy →
                // mất dữ liệu IM LẶNG. Ca scrapeOk=true không đổi hành vi: dòng 251-252 đã ghi đúng giá trị này
                // (ghi SỚM, trước bước video) nên bỏ ghi lại ở đây là no-op với dòng thành công.
                if (scrapeOk)
                {
                    config.LastCompletedRow = rowNumber;
                    config.NextRunRow = rowNumber + 1;
                }

                config.LastSku = sku;
                config.LastRunnerMessage = videoOk
                    ? $"Xong dòng {rowNumber} - đã tải video."
                    : $"Xong dòng {rowNumber}.";

                await PushDisplayStateAsync(
                    cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                    index + 1, totalLinks, tabId, cancellationToken).ConfigureAwait(false);
                onProgress();

                if (index < items.Count - 1)
                {
                    var restMs = restWindow.NextRestMs(RestRandom);
                    var nextRow = rowNumber + 1;
                    var nextAt = DateTimeOffset.Now.AddMilliseconds(restMs);
                    var nextMsg = $"Link tiếp theo (dòng {nextRow}) lúc {nextAt.LocalDateTime:HH:mm:ss}";
                    var waitMsg = string.IsNullOrWhiteSpace(rowOutcomeOverlay)
                        ? $"{accountHeader}\n{nextMsg}"
                        : $"{accountHeader}\n{nextMsg}\n{rowOutcomeOverlay}";

                    config.RunnerPhase = "waiting";
                    config.LastRunnerMessage = waitMsg;
                    await PushDisplayStateAsync(
                        cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                        index + 1, totalLinks, tabId, cancellationToken).ConfigureAwait(false);

                    if (tabId is not null)
                    {
                        try
                        {
                            await ExtensionRunnerAutomation.ShowOverlayAsync(
                                cdpPort, profileRoot, tabId.Value, waitMsg, cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                            // Giữ tabId — link tiếp theo vẫn navigate trong cùng tab.
                        }
                    }

                    log(waitMsg);
                    var preCheckDelay = Math.Max(0, restMs - 30_000);
                    // Trong lúc chờ link kế: giả lập người dùng xem trang (cuộn nhẹ từng nhịp) thay vì
                    // để cửa sổ đứng im — trông tự nhiên hơn với Shopee.
                    await SimulateBrowsingDuringRestAsync(
                        cdpPort, pageUrl, preCheckDelay, cancellationToken).ConfigureAwait(false);

                    if (tabId is not null)
                    {
                        config.LastRunnerMessage = $"Kiểm tra captcha trước link tiếp theo — dòng {nextRow}.";
                        await PushDisplayStateAsync(
                            cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                            index + 1, totalLinks, tabId, cancellationToken).ConfigureAwait(false);
                        onProgress();

                        var check = await ExtensionRunnerAutomation.CheckBeforeNextLinkAsync(
                            cdpPort,
                            profileRoot,
                            tabId.Value,
                            rowNumber,
                            config.DisplayName,
                            sku,
                            cancellationToken).ConfigureAwait(false);

                        if (check.Aborted)
                            throw new OperationCanceledException();

                        if (check.TrafficError)
                        {
                            MarkTrafficBlock(config, rowNumber);
                            await PushDisplayStateAsync(
                                cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                                index + 1, totalLinks, check.TabId ?? tabId, cancellationToken).ConfigureAwait(false);
                            onProgress();
                            log(config.LastRunnerMessage ?? "");
                            return;
                        }

                        if (!check.Ok)
                        {
                            config.RunnerPhase = check.Captcha ? "paused" : "error";
                            if (check.Captcha) config.CaptchaError = true;   // cột Trạng thái → "🚫 Captcha" ngay
                            if (check.Captcha) config.CaptchaUrl = pageUrl;   // lưu LINK trang vừa cào (KHÔNG lưu trang /verify)
                            config.LastRunnerMessage =
                                check.Message ?? (check.Captcha
                                    ? $"Dừng vì captcha trước link tiếp theo - {config.DisplayName}, dòng {rowNumber} (SKU: {sku})."
                                    : $"URL hiện tại không hợp lệ trước link tiếp theo - dòng {rowNumber}.");
                            await PushDisplayStateAsync(
                                cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                                index + 1, totalLinks, check.TabId ?? tabId, cancellationToken).ConfigureAwait(false);
                            onProgress();
                            log(config.LastRunnerMessage);
                            return;
                        }

                        if (check.Waited)
                        {
                            log($"Đã giải captcha trước link tiếp theo - dòng {rowNumber}.");
                            await TryShowOverlayAsync(
                                cdpPort, profileRoot, tabId,
                                $"Đã giải captcha - chuẩn bị mở link tiếp theo (dòng {nextRow})",
                                cancellationToken).ConfigureAwait(false);
                        }
                    }

                    var remainingDelay = (int)Math.Max(
                        0,
                        (nextAt - DateTimeOffset.Now).TotalMilliseconds);
                    if (remainingDelay > 0)
                        await Task.Delay(remainingDelay, cancellationToken).ConfigureAwait(false);
                }
            }

            config.RunnerRunning = false;
            config.RunnerPhase = "finished";
            config.LastRunnerMessage = $"Hoàn tất {totalLinks} link của sheet \"{sheet}\".";
            log(config.LastRunnerMessage);

            if (tabId is not null)
                await ExtensionRunnerAutomation.HideOverlayAsync(cdpPort, profileRoot, tabId.Value, cancellationToken)
                    .ConfigureAwait(false);

            await PushDisplayStateAsync(
                cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                totalLinks, totalLinks, tabId, cancellationToken).ConfigureAwait(false);
            onProgress();
        }
        catch (OperationCanceledException)
        {
            config.RunnerRunning = false;
            config.RunnerPhase = "stopped";
            config.LastRunnerMessage = "Đã dừng từ Multi Brave Manager.";
            log(config.LastRunnerMessage);

            if (tabId is not null)
            {
                try
                {
                    await ExtensionRunnerAutomation.HideOverlayAsync(
                        cdpPort, profileRoot, tabId.Value, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // ignore
                }
            }

            await PushDisplayStateAsync(
                cdpPort, profileRoot, config, sheet, startRow, endRow.Value,
                config.RunLog?.Count ?? 0, totalLinks, tabId, CancellationToken.None).ConfigureAwait(false);
            onProgress();
            throw;
        }
        finally
        {
            config.RunnerRunning = false;
            config.ProgressSyncedAt = DateTimeOffset.Now;
        }
    }

    internal static async Task TryShowOverlayAsync(
        int cdpPort,
        DirectoryInfo profileRoot,
        int? tabId,
        string text,
        CancellationToken cancellationToken)
    {
        if (tabId is null || string.IsNullOrWhiteSpace(text))
            return;

        try
        {
            await ExtensionRunnerAutomation.ShowOverlayAsync(
                cdpPort, profileRoot, tabId.Value, text, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // tab có thể đã đóng
        }
    }

    /// <summary>
    /// Chờ <paramref name="totalMs"/>, nhưng chia thành nhịp ngẫu nhiên 12–35s, sau mỗi nhịp cuộn trang
    /// Shopee hiện tại để giả lập người dùng đang xem. Best-effort, tôn trọng cancellation (nút Dừng).
    /// </summary>
    internal static async Task SimulateBrowsingDuringRestAsync(
        int cdpPort,
        string pageUrlHint,
        int totalMs,
        CancellationToken cancellationToken)
    {
        if (totalMs <= 0)
            return;

        var deadline = DateTimeOffset.Now.AddMilliseconds(totalMs);
        while (!cancellationToken.IsCancellationRequested)
        {
            var remaining = (deadline - DateTimeOffset.Now).TotalMilliseconds;
            if (remaining <= 0)
                break;

            var chunk = (int)Math.Min(remaining, Random.Shared.Next(12_000, 35_000));
            await Task.Delay(chunk, cancellationToken).ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested || DateTimeOffset.Now >= deadline)
                break;

            if (!await RunnerExtensionTargets.IsCdpPortReachableAsync(cdpPort, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Extension Shopee Data Runner mất kết nối CDP trong lúc chờ link kế — mở lại profile.");
            await PageCdpHelper.SimulateHumanBrowsingAsync(cdpPort, pageUrlHint, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    internal static async Task PushDisplayStateAsync(
        int cdpPort,
        DirectoryInfo profileRoot,
        InstanceConfig config,
        string sheet,
        int startRow,
        int endRow,
        int currentLinkIndex,
        int totalLinks,
        int? tabId,
        CancellationToken cancellationToken)
    {
        var state = new
        {
            running = config.RunnerRunning == true,
            phase = config.RunnerPhase ?? "",
            sheetName = sheet,
            startRow,
            endRow,
            currentRow = config.CurrentRow,
            currentLinkIndex,
            totalLinks,
            lastCompletedRow = config.LastCompletedRow,
            lastSheetName = sheet,
            lastSku = config.LastSku ?? "",
            lastMessage = config.LastRunnerMessage ?? "",
            tabId,
            runLog = (config.RunLog ?? []).Select(e => new
            {
                rowNumber = e.RowNumber,
                sku = e.Sku,
                scrapeOk = e.ScrapeOk,
                videoOk = e.VideoOk,
                videoPath = e.VideoPath,
            }).ToList(),
        };

        await ExtensionRunnerAutomation.SetDisplayStateAsync(
            cdpPort, profileRoot, state, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Đẩy đúng file vừa tải. Client hub null → bỏ qua, không lỗi. Giữ khóa video hub suốt PUT để lượt quét
    /// 30 ngày không đọc manifest cũ rồi xóa file vừa đẩy. Chờ khóa nằm ngoài timeout 90s — 90s chỉ bọc HTTP
    /// (nối token vòng chạy), không chiếm timeout 5 phút của HttpClient bulk. Hủy của user thì ném tiếp.
    /// </summary>
    private static async Task PushLocalVideoToHubAsync(
        string videoPath, string sku, Action<string> log, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath)) return;
        var client = CoordinationRuntime.Client;
        if (client is null) return;

        var file = Path.GetFileName(videoPath);
        string? reason = null;
        try
        {
            await HubVideoMaintenance.RunExclusiveAsync(async ct =>
            {
                var ok = await SkuVideoSync.TryPushAsync(
                    videoPath,
                    sku,
                    async (name, filePath, token) =>
                    {
                        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeoutCts.CancelAfter(SkuVideoSync.TransferTimeout);
                        try
                        {
                            var resp = await client.UploadFileAsync(name, filePath, timeoutCts.Token).ConfigureAwait(false);
                            if (resp.Ok) return true;
                            reason = ShortHubReason(resp.Conflict);
                            return false;
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            reason = ShortHubReason(ex.Message);
                            return false;
                        }
                    },
                    ct).ConfigureAwait(false);

                log(ok
                    ? $"Đã đẩy {file} lên hub"
                    : reason is null
                        ? $"Không đẩy được {file} lên hub"
                        : $"Không đẩy được {file} lên hub ({reason})");
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            var timeoutS = (int)SkuVideoSync.TransferTimeout.TotalSeconds;
            log($"Không đẩy được {file} lên hub (quá {timeoutS} giây)");
        }
    }

    private static string? ShortHubReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return null;
        var oneLine = reason.Trim().Replace('\r', ' ').Replace('\n', ' ');
        return oneLine.Length <= 120 ? oneLine : oneLine[..120];
    }

    private static async Task<VideoDownloadResult> DownloadBestVideoAsync(
        string sku,
        List<VideoCandidate> candidates,
        CancellationToken cancellationToken)
    {
        // TẢI NATIVE (HttpClient) thay cho API Python.
        // Giữ NGUYÊN Duration null (không đo được) — `?? 0` ở đây từng làm bộ lọc "<60s" phía Core loại sạch
        // mọi ứng viên fallback, tức trang chỉ lộ URL video qua performance/script thì KHÔNG BAO GIỜ tải được.
        var coreCandidates = candidates.Select(c => new Shopee.Core.Scrape.VideoCandidate(c.Url, c.Duration, c.Label));
        var r = await Shopee.Core.Scrape.VideoDownloader.DownloadBestAsync(
            sku, coreCandidates, ScrapeNativeSettings.VideoOutputDir, cancellationToken);
        if (!r.Success)
            throw new InvalidOperationException(r.Error ?? "Tải video thất bại.");
        return new VideoDownloadResult(r.SavedPath ?? "");
    }

    internal static string ExtractSkuFromRow(Dictionary<string, object?> row, int rowNumber)
    {
        foreach (var key in row.Keys)
        {
            if (string.Equals(key, "sku", StringComparison.OrdinalIgnoreCase))
            {
                var sku = row[key]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(sku))
                    return sku;
            }
        }

        foreach (var key in row.Keys)
        {
            if (key.Contains("sku", StringComparison.OrdinalIgnoreCase))
            {
                var sku = row[key]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(sku))
                    return sku;
            }
        }

        return $"row_{rowNumber}";
    }

    /// <summary>Lần đầu: nhờ vòng ngoài kiểm tra proxy và lấy IP mới. Lần sau: đóng tài khoản, đổi tài khoản khác.</summary>
    internal static void MarkTrafficBlock(InstanceConfig config, int rowNumber)
    {
        config.CaptchaError = false;
        if (!config.TrafficRechecked)
        {
            config.TrafficRechecked = true;
            config.RunnerPhase = "traffic-recheck";
            config.LastRunnerMessage =
                $"Trang traffic/error dòng {rowNumber} — kiểm tra lại proxy, lấy IP mới rồi thử lại.";
            return;
        }

        config.RunnerPhase = "traffic-switch";
        config.LastRunnerMessage =
            $"Vẫn gặp traffic/error dòng {rowNumber} sau khi đổi IP — đóng tài khoản này, đổi tài khoản khác.";
    }

internal sealed record VideoDownloadResult(string SavedPath);
}

public sealed class RunnerLogEntry
{
    public int RowNumber { get; set; }
    public string Sku { get; set; } = "";
    public bool ScrapeOk { get; set; }
    public bool VideoOk { get; set; }
    public string VideoPath { get; set; } = "";
}
