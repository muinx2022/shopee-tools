using System.Text.Json;
using Shopee.Core.Scrape;
using Shopee.Core.Cdp;

namespace OpenMultiBraveLauncherV3;

internal static class PageCdpHelper
{
    private const string CollectVideoCandidatesJs = """
        (async () => {
          const seen = new Set();
          const candidates = [];
          const normalizeUrl = (value) => {
            if (typeof value !== "string") return "";
            const trimmed = value.trim();
            return /^https?:\/\//i.test(trimmed) ? trimmed : "";
          };
          const addUrl = (url, duration, label) => {
            const u = normalizeUrl(url);
            if (!u || seen.has(u)) return;
            seen.add(u);
            candidates.push({ url: u, duration: Number.isFinite(duration) ? duration : null, label: label || "" });
          };
          const waitForDuration = async (video) => {
            const currentDuration = Number(video.duration);
            if (Number.isFinite(currentDuration) && currentDuration > 0) return currentDuration;
            return await new Promise((resolve) => {
              let done = false;
              const finish = () => {
                if (done) return;
                done = true;
                const duration = Number(video.duration);
                resolve(Number.isFinite(duration) && duration > 0 ? duration : null);
              };
              const timer = setTimeout(finish, 2000);
              const handler = () => { clearTimeout(timer); finish(); };
              try {
                video.addEventListener("loadedmetadata", handler, { once: true });
                video.addEventListener("durationchange", handler, { once: true });
                if (video.readyState >= 1) finish();
              } catch (_) {
                clearTimeout(timer);
                finish();
              }
            });
          };
          // ── CHỈ tải video SẢN PHẨM; KHÔNG tải video trong phần đánh giá/bình luận của người mua ──
          // Dấu hiệu CÓ video sản phẩm: dải thumbnail gallery (.airUhU) có icon "play video"
          // (img[alt="icon video play"] / img.NYFAyb). Không có icon đó = sản phẩm KHÔNG có video → bỏ qua,
          // không tải nhầm video review (trước đây quét cả trang nên SP không video vẫn tải video bình luận).
          const ICON = 'img[alt="icon video play"], img.NYFAyb';
          const strip = document.querySelector('.airUhU');
          let hasProductVideo = false;
          let scopeRoot = null;
          if (strip) {
            hasProductVideo = !!strip.querySelector(ICON);
            // Thu hẹp về CỤM GALLERY: tổ tiên gần nhất của .airUhU có chứa <video> (loại video ở khu review).
            let r = strip;
            for (let i = 0; i < 8 && r && r.parentElement; i++) {
              if (r.querySelector('video')) break;
              r = r.parentElement;
            }
            scopeRoot = (r && r.querySelector('video')) ? r : (strip.parentElement || strip);
          } else {
            // .airUhU đổi class → dựa vào icon play ở NỬA TRÊN trang (gallery), bỏ icon ở khu review phía dưới.
            const half = (document.documentElement.scrollHeight || 0) * 0.5;
            const icon = Array.from(document.querySelectorAll(ICON)).find((el) => {
              const b = el.getBoundingClientRect();
              return (b.top + (window.scrollY || 0)) < half;
            });
            hasProductVideo = !!icon;
            scopeRoot = icon ? (icon.closest('[class]') || document.body) : null;
          }
          if (!hasProductVideo) return [];   // KHÔNG có video sản phẩm → KHÔNG tải gì

          const root = scopeRoot || document;
          for (const video of Array.from(root.querySelectorAll("video"))) {
            const urls = new Set();
            for (const value of [
              video.currentSrc, video.src, video.getAttribute("src"),
              video.dataset?.src, video.dataset?.videoSrc,
            ]) {
              const url = normalizeUrl(value);
              if (url) urls.add(url);
            }
            for (const source of video.querySelectorAll("source")) {
              const url = normalizeUrl(source.src || source.getAttribute("src"));
              if (url) urls.add(url);
            }
            const duration = await waitForDuration(video);
            for (const url of urls) {
              addUrl(url, duration, video.getAttribute("aria-label") || video.getAttribute("title") || "");
            }
          }

          // Fallback CHỈ chạy khi ĐÃ xác nhận có video sản phẩm nhưng <video> trong gallery chưa lộ URL (lazy).
          // Vẫn ưu tiên URL .mp4/.m3u8 (bỏ điều kiện /video/ quá rộng) để tránh bắt nhầm tài nguyên khác.
          if (candidates.length === 0) {
            try {
              const entries = performance.getEntriesByType("resource") || [];
              for (const e of entries) {
                const name = e && typeof e.name === "string" ? e.name : "";
                if (!name) continue;
                if (/\.mp4(\?|#|$)/i.test(name) || /\.m3u8(\?|#|$)/i.test(name)) {
                  addUrl(name, null, "perf");
                }
              }
            } catch (_) {}
          }
          if (candidates.length === 0) {
            try {
              const scripts = Array.from(document.scripts || []);
              const rx = /(https?:\/\/[^\s"'\\]+?\.(?:mp4|m3u8)(?:\?[^\s"'\\]*)?)/ig;
              for (const s of scripts) {
                const text = (s && (s.textContent || s.innerText)) || "";
                if (!text || text.length < 20) continue;
                let m;
                while ((m = rx.exec(text)) !== null) addUrl(m[1], null, "script");
              }
            } catch (_) {}
          }

          return candidates;
        })()
        """;

    // Cuộn trang kiểu người đang đọc: phần lớn cuộn xuống, thỉnh thoảng cuộn lên, độ dài ngẫu nhiên.
    private const string HumanBrowseJs = """
        (() => {
          try {
            const max = Math.max(0, (document.documentElement.scrollHeight || 0) - window.innerHeight);
            const down = Math.random() < 0.78;
            let delta = (down ? 1 : -1) * (120 + Math.floor(Math.random() * 520));
            let target = (window.scrollY || 0) + delta;
            if (target < 0) target = Math.floor(Math.random() * 120);
            if (max > 0 && target > max) target = max - Math.floor(Math.random() * 200);
            window.scrollTo({ top: Math.max(0, target), left: 0, behavior: "smooth" });
            return { ok: true };
          } catch (e) { return { ok: false, error: String(e) }; }
        })()
        """;

    /// <summary>
    /// Giả lập người dùng xem trang (cuộn nhẹ) trên tab Shopee hiện tại — gọi xen kẽ trong lúc nghỉ
    /// giữa các link để cửa sổ trông như đang được xem. Best-effort: lỗi thì bỏ qua, không ném.
    /// </summary>
    public static async Task SimulateHumanBrowsingAsync(
        int cdpPort,
        string pageUrlHint,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var targetId = await FindWorkPageTargetIdAsync(cdpPort, pageUrlHint, cancellationToken);
            if (targetId is null)
                return;

            // Cuộn giả lập qua flat-session trên kết nối DÙNG CHUNG (không mở WS mới mỗi nhịp ~12-35s).
            var hub = PortCdpHub.For(cdpPort);
            string? sess = null;
            try
            {
                sess = await hub.AttachAsync(targetId, cancellationToken);
                if (string.IsNullOrWhiteSpace(sess))
                    return;
                await hub.SendAsync("Runtime.evaluate", new { expression = HumanBrowseJs, returnByValue = true }, sess, cancellationToken);
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(sess))
                    try { await hub.SendAsync("Target.detachFromTarget", new { sessionId = sess }, null, CancellationToken.None); } catch { }
            }
        }
        catch
        {
            // best-effort — giả lập xem trang không được phép làm hỏng vòng chạy.
        }
    }

    /// <summary>Chọn TARGET ID của tab "làm việc" khớp hint nhất (ưu tiên đúng URL, rồi shopee), bỏ chrome/extension.
    /// GĐ7 dùng thêm để bấm nút hộp nổi (<see cref="CdpHarvestClickIo"/>).</summary>
    internal static async Task<string?> FindWorkPageTargetIdAsync(
        int cdpPort, string pageUrlHint, CancellationToken cancellationToken) =>
        (await FindWorkPageTargetAsync(cdpPort, pageUrlHint, cancellationToken))?.Id;

    /// <summary>Như <see cref="FindWorkPageTargetIdAsync"/> kèm URL tab chọn được, tab đó có khớp hint không và tổng số tab trang
    /// (GĐ7.2: ghi log tab nhận cú bấm hộp nổi).</summary>
    internal static async Task<(string Id, string Url, bool UrlMatched, int PageCount)?> FindWorkPageTargetAsync(
        int cdpPort, string pageUrlHint, CancellationToken cancellationToken)
    {
        var hint = (pageUrlHint ?? "").Trim();
        var pages = new List<(string url, string id)>();
        foreach (var target in await CdpClient.TryListTargetsAsync(cdpPort, cancellationToken))
        {
            if (!target.IsPage)
                continue;
            if (string.IsNullOrWhiteSpace(target.Url) ||
                target.Url.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase) ||
                target.Url.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(target.Id))
                pages.Add((target.Url, target.Id));
        }

        if (pages.Count == 0)
            return null;

        bool Matches(string url) => !string.IsNullOrWhiteSpace(hint) && url.Contains(hint, StringComparison.OrdinalIgnoreCase);
        var best = pages
            .OrderByDescending(p => Matches(p.url))
            .ThenByDescending(p => p.url.Contains("shopee", StringComparison.OrdinalIgnoreCase))
            .First();
        return (best.id, best.url, Matches(best.url), pages.Count);
    }

    public static async Task<List<VideoCandidate>> CollectVideoCandidatesAsync(
        int cdpPort,
        string pageUrlHint,
        CancellationToken cancellationToken = default)
    {
        var result = await EvaluateOnPageAsync(cdpPort, pageUrlHint, CollectVideoCandidatesJs, cancellationToken);
        if (result is null || result.Value.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<VideoCandidate>();
        foreach (var item in result.Value.EnumerateArray())
        {
            if (!item.TryGetProperty("url", out var urlEl))
                continue;
            var url = urlEl.GetString();
            if (string.IsNullOrWhiteSpace(url))
                continue;

            double? duration = null;
            if (item.TryGetProperty("duration", out var durEl) && durEl.ValueKind == JsonValueKind.Number)
                duration = durEl.GetDouble();

            var label = item.TryGetProperty("label", out var labelEl) ? labelEl.GetString() : "";
            list.Add(new VideoCandidate(url, duration, label ?? ""));
        }

        return list;
    }

    public static async Task ClearShopeeApiDataAsync(
        int cdpPort,
        string pageUrlHint,
        CancellationToken cancellationToken = default)
    {
        const string clearAllJs = """
            (() => {
                try {
                    for (let i = localStorage.length - 1; i >= 0; i--) {
                        const k = localStorage.key(i);
                        if (k && k.startsWith("shopee-api-data-")) {
                            localStorage.removeItem(k);
                        }
                    }
                } catch (_) {}
                return [];
            })()
        """;
        try
        {
            await EvaluateOnPageAsync(cdpPort, pageUrlHint, clearAllJs, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Non-critical cleanup
        }
    }

    public static async Task<string?> ExtractShopeeApiDataAsync(
        int cdpPort,
        string pageUrlHint,
        CancellationToken cancellationToken = default,
        int maxAttempts = 5)
    {
        const string collectJs = """
            (() => {
                try {
                    const items = [];
                    for (let i = 0; i < localStorage.length; i++) {
                        const k = localStorage.key(i);
                        if (k && k.startsWith("shopee-api-data-")) {
                            const val = localStorage.getItem(k);
                            if (val && val.length > 20) {
                                items.push({ key: k, val: val });
                            }
                        }
                    }
                    return items;
                } catch (_) {}
                return [];
            })()
        """;

        const string clearAllJs = """
            (() => {
                try {
                    for (let i = localStorage.length - 1; i >= 0; i--) {
                        const k = localStorage.key(i);
                        if (k && k.startsWith("shopee-api-data-")) {
                            localStorage.removeItem(k);
                        }
                    }
                } catch (_) {}
                return [];
            })()
        """;

        var targetItemId = ShopeeApiDataHelper.TryExtractShopeeItemId(pageUrlHint);
        string? matchedGzip = null;

        // Poll tối đa maxAttempts lần (mỗi lần cách nhau 1s; mặc định 5) để chờ BigSeller extension ghi dữ liệu API Shopee vào localStorage
        maxAttempts = Math.Max(1, maxAttempts);
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var result = await EvaluateOnPageAsync(cdpPort, pageUrlHint, collectJs, cancellationToken).ConfigureAwait(false);
            if (result is not null && result.Value.ValueKind == JsonValueKind.Array && result.Value.GetArrayLength() > 0)
            {
                foreach (var el in result.Value.EnumerateArray())
                {
                    if (!el.TryGetProperty("val", out var vp)) continue;
                    var val = vp.GetString();
                    if (string.IsNullOrWhiteSpace(val)) continue;

                    var decompressed = ShopeeApiDataHelper.TryDecompress(val);
                    if (string.IsNullOrWhiteSpace(decompressed)) continue;

                    if (!string.IsNullOrWhiteSpace(targetItemId))
                    {
                        if (ShopeeApiDataHelper.MatchesItemId(decompressed, targetItemId))
                        {
                            matchedGzip = val;
                            break;
                        }
                    }
                    else
                    {
                        matchedGzip = val;
                        break;
                    }
                }

                if (matchedGzip is not null)
                    break;
            }

            if (attempt < maxAttempts)
            {
                await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
            }
        }

        // Luôn dọn sạch shopee-api-data-* trong localStorage để các dòng sau không bao giờ dính dữ liệu cũ
        try
        {
            await EvaluateOnPageAsync(cdpPort, pageUrlHint, clearAllJs, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Non-critical cleanup
        }

        return matchedGzip;
    }

    /// <summary>Chọn tab trang để điều khiển: ưu tiên tab Shopee, rồi tab bất kỳ không phải extension/devtools.
    /// Trả (id, url) hoặc null nếu Brave chưa có tab trang nào.</summary>
    private static async Task<(string Id, string Url)?> PickPageTargetAsync(int cdpPort, CancellationToken ct)
    {
        (string Id, string Url)? any = null;
        foreach (var t in await CdpClient.ListTargetsAsync(cdpPort, ct).ConfigureAwait(false))
        {
            if (!t.IsPage || string.IsNullOrWhiteSpace(t.Id)) continue;
            var url = t.Url ?? "";
            if (url.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("devtools://", StringComparison.OrdinalIgnoreCase))
                continue;
            if (url.Contains("shopee", StringComparison.OrdinalIgnoreCase)) return (t.Id, url);
            any ??= (t.Id, url);
        }
        return any;
    }

    /// <summary>Điều hướng tab hiện có sang <paramref name="url"/> (KHÔNG bấm gì trên trang). Trả URL của tab sau khi
    /// điều hướng (có thể đã bị redirect sang login/verify) hoặc null nếu không có tab để điều hướng.</summary>
    public static async Task<string?> NavigateAsync(int cdpPort, string url, CancellationToken ct)
    {
        var target = await PickPageTargetAsync(cdpPort, ct).ConfigureAwait(false);
        if (target is null) return null;
        var hub = PortCdpHub.For(cdpPort);
        string? sess = null;
        try
        {
            sess = await hub.AttachAsync(target.Value.Id, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sess)) return null;
            await hub.SendAsync("Page.navigate", new { url }, sess, ct).ConfigureAwait(false);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(sess))
                try { await hub.SendAsync("Target.detachFromTarget", new { sessionId = sess }, null, CancellationToken.None).ConfigureAwait(false); } catch { }
        }
        return await GetPageUrlAsync(cdpPort, target.Value.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Tải lại tab hiện tại (không bấm gì) — dùng khi trang đã mở mà extension chưa kịp ghi dữ liệu.</summary>
    public static async Task ReloadAsync(int cdpPort, CancellationToken ct)
    {
        var target = await PickPageTargetAsync(cdpPort, ct).ConfigureAwait(false);
        if (target is null) return;
        var hub = PortCdpHub.For(cdpPort);
        string? sess = null;
        try
        {
            sess = await hub.AttachAsync(target.Value.Id, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sess)) return;
            await hub.SendAsync("Page.reload", new { }, sess, ct).ConfigureAwait(false);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(sess))
                try { await hub.SendAsync("Target.detachFromTarget", new { sessionId = sess }, null, CancellationToken.None).ConfigureAwait(false); } catch { }
        }
    }

    /// <summary>URL hiện tại của 1 tab (theo danh sách target CDP), "" nếu không thấy.</summary>
    public static async Task<string> GetPageUrlAsync(int cdpPort, string targetId, CancellationToken ct)
    {
        // Cho navigation kịp commit (URL redirect login/verify chỉ hiện sau vài trăm ms).
        await Task.Delay(1500, ct).ConfigureAwait(false);
        foreach (var t in await CdpClient.ListTargetsAsync(cdpPort, ct).ConfigureAwait(false))
            if (string.Equals(t.Id, targetId, StringComparison.Ordinal)) return t.Url ?? "";
        return "";
    }

    private static async Task<JsonElement?> EvaluateOnPageAsync(
        int cdpPort,
        string pageUrlHint,
        string expression,
        CancellationToken cancellationToken)
    {
        var hint = (pageUrlHint ?? "").Trim();

        var pages = new List<(string url, string id)>();
        foreach (var target in await CdpClient.ListTargetsAsync(cdpPort, cancellationToken))
        {
            if (!target.IsPage)
                continue;

            if (string.IsNullOrWhiteSpace(target.Url))
                continue;
            if (target.Url.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase) ||
                target.Url.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.IsNullOrWhiteSpace(target.Id))
                continue;
            pages.Add((target.Url, target.Id));
        }

        if (pages.Count == 0)
            return null;

        static bool UrlLooksLikeHint(string url, string hint)
        {
            if (string.IsNullOrWhiteSpace(hint)) return true;
            if (url.Contains(hint, StringComparison.OrdinalIgnoreCase)) return true;
            if (hint.Contains(url.Split('?')[0], StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                var u1 = new Uri(url);
                var u2 = new Uri(hint);
                if (!string.Equals(u1.Host, u2.Host, StringComparison.OrdinalIgnoreCase)) return false;
                // cùng host → ưu tiên
                return true;
            }
            catch
            {
                return false;
            }
        }

        // Ưu tiên những page khớp hint trước; nếu vẫn rỗng sẽ thử hết các page còn lại.
        var ordered = pages
            .OrderByDescending(p => UrlLooksLikeHint(p.url, hint))
            .ThenByDescending(p => p.url.Contains("shopee", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var hub = PortCdpHub.For(cdpPort);
        JsonElement? best = null;
        var bestCount = -1;

        foreach (var (_, targetId) in ordered)
        {
            string? sess = null;
            try
            {
                // Eval trên page qua flat-session trên kết nối DÙNG CHUNG (không mở WS mới mỗi lần).
                sess = await hub.AttachAsync(targetId, cancellationToken);
                if (string.IsNullOrWhiteSpace(sess))
                    continue;
                var evalResult = await hub.SendAsync(
                    "Runtime.evaluate",
                    new { expression, awaitPromise = true, returnByValue = true },
                    sess, cancellationToken);

                if (!evalResult.TryGetProperty("result", out var res) ||
                    !res.TryGetProperty("value", out var val))
                    continue;

                var cloned = val.Clone();
                var count = cloned.ValueKind == JsonValueKind.Array ? cloned.GetArrayLength() : 0;
                if (count > bestCount)
                {
                    best = cloned;
                    bestCount = count;
                    if (bestCount > 0)
                        break; // có candidate → khỏi thử tiếp
                }
            }
            catch
            {
                // ignore từng page
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(sess))
                    try { await hub.SendAsync("Target.detachFromTarget", new { sessionId = sess }, null, CancellationToken.None); } catch { }
            }
        }

        return best;
    }
}

internal sealed record VideoCandidate(string Url, double? Duration, string Label);
