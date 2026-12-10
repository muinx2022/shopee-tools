namespace OpenMultiBraveLauncherV3;

/// <summary>
/// Helper tĩnh dùng chung của vòng dòng Harvest (<see cref="HarvestRunnerLoop"/>, <see cref="HarvestRowProcessor"/>): overlay
/// trên Brave, đẩy trạng thái hiển thị cho extension, tách SKU, đánh dấu traffic block. Tách nguyên văn từ vòng scrape cũ
/// (đã gỡ) — logic không đổi.
/// </summary>
internal static class HarvestLoopHelpers
{
    /// <summary>Dòng "&lt;nhãn&gt;: … | Shopee Account: …" hiển thị trên overlay thông báo (Harvest: "Sheet: …").</summary>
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
}


public sealed class RunnerLogEntry
{
    public int RowNumber { get; set; }
    public string Sku { get; set; } = "";
    public bool ScrapeOk { get; set; }
    public bool VideoOk { get; set; }
    public string VideoPath { get; set; } = "";
}
