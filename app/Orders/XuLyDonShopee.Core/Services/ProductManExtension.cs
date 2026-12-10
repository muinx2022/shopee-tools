using System.Text;
using System.Text.Json;

namespace XuLyDonShopee.Core.Services;

/// <summary>
/// Cấu hình Hub mà APP cấp cho extension Product Man ("Shopee Seller Sync") để người dùng khỏi nhập URL + token
/// ở trang Cài đặt của extension. Do shell Suite rót (module Đơn hàng không tham chiếu <c>Shopee.Core</c> nên không
/// tự biết Hub). <see cref="ToString"/> che token để lỡ ai ghi cả record vào nhật ký cũng không lộ.
/// </summary>
public sealed record HubExtensionConfig(string Url, string Token)
{
    public override string ToString() => $"HubExtensionConfig {{ Url = {Url}, Token = *** }}";

    /// <summary>
    /// PURE — chọn (URL, token) cấp cho extension từ cấu hình Hub ĐANG DÙNG của app. Shell Suite chỉ đọc giá trị rồi gọi hàm
    /// này (hàm không đụng <c>CoordinationRuntime</c>) để luật chọn test được.
    /// <para><paramref name="urlDangDung"/> là URL của client Hub đang hoạt động (nguồn sự thật: nó là thứ app THẬT SỰ gọi). Token
    /// phải đi ĐÚNG CẶP với URL đó: máy chạy server nội bộ (<paramref name="serverBat"/>) thì client trỏ
    /// <c>http://localhost:&lt;cổng&gt;</c> và dùng token server; ngược lại dùng cấu hình client đã lưu. Cặp nào không khớp URL
    /// đang dùng (cấu hình vừa sửa mà chưa kết nối lại…) ⇒ <c>null</c>, thà không cấp còn hơn cấp token của Hub khác.</para>
    /// </summary>
    public static HubExtensionConfig? ChonTuCauHinhDangDung(
        string? urlDangDung, bool serverBat, int congServer, string? tokenServer,
        string? urlClientDaLuu, string? tokenClientDaLuu)
    {
        var url = (urlDangDung ?? string.Empty).Trim().TrimEnd('/');
        if (url.Length == 0)
        {
            return null; // Hub chưa kết nối
        }

        if (serverBat && !string.IsNullOrWhiteSpace(tokenServer)
            && string.Equals(url, $"http://localhost:{congServer}", StringComparison.OrdinalIgnoreCase))
        {
            return new HubExtensionConfig(url, tokenServer.Trim());
        }

        if (!string.IsNullOrWhiteSpace(tokenClientDaLuu)
            && string.Equals((urlClientDaLuu ?? string.Empty).Trim().TrimEnd('/'), url, StringComparison.OrdinalIgnoreCase))
        {
            return new HubExtensionConfig(url, tokenClientDaLuu.Trim());
        }

        return null;
    }
}

/// <summary>
/// Chuẩn bị extension <b>Product Man</b> (<c>extensions/shopee-seller-sync</c>) để nạp THÊM vào Brave do
/// cầu nối mở: chép ra thư mục MỚI (GUID) mỗi lần + ghi file cấu hình Hub do app cấp. Mục đích: khi người dùng bấm "Mở list shop"
/// (hồ sơ xem riêng, check đơn vẫn chạy), cửa sổ Brave để nguyên và họ bấm "Đồng bộ SP" của extension ngay trong đó.
/// <para><b>Mọi lỗi ở đây chỉ làm mất extension phụ, KHÔNG BAO GIỜ được làm hỏng check đơn</b>: hàm trả <c>null</c>
/// và cầu nối mở Brave chỉ với <c>shopee-orders</c> như trước.</para>
/// <para><b>Token</b> chỉ nằm trong file <see cref="TenFileCauHinh"/> của bản chép tạm (như hồ sơ trình duyệt) — tuyệt
/// đối không ra nhật ký, chỉ log URL.</para>
/// </summary>
internal static class ProductManExtension
{
    /// <summary>Tên file cấu hình đặt cạnh <c>manifest.json</c> của bản chép — extension đọc bằng
    /// <c>chrome.runtime.getURL</c> (khớp <c>APP_CONFIG_FILE</c> trong <c>app-config.js</c> của extension).</summary>
    internal const string TenFileCauHinh = "app-config.json";

    /// <summary>Giá trị trường <c>source</c> trong file cấu hình (để lần dò sau biết cấu hình do app cấp).</summary>
    internal const string NguonCauHinh = "orders-app";

    /// <summary>Thư mục gốc chứa các bản chép. TÊN KHÔNG ĐƯỢC chứa <c>shopee-orders</c>: <c>BrowserProfileGuard</c> nhận
    /// diện Brave của cầu nối bằng chuỗi đó trong dòng lệnh — một thư mục Product Man mang tên ấy là bị giết nhầm
    /// các Brave khác. (Dòng lệnh Brave của cầu nối vẫn chứa đường dẫn <c>shopee-orders</c> ở extension đứng đầu.)</summary>
    private const string ThuMucGocTam = "shopee-seller-sync-bridge";

    private static int _daCanhBaoThieu;

    /// <summary>Đặt lại cờ "đã cảnh báo thiếu extension" — chỉ cho test.</summary>
    internal static void DatLaiCanhBaoThieuChoTest() => Interlocked.Exchange(ref _daCanhBaoThieu, 0);

    /// <summary>Ghi MỘT dòng cảnh báo cho cả vòng đời tiến trình khi không thấy extension Product Man (mỗi vòng check
    /// đơn mở Brave lại — cảnh báo mỗi lần là spam nhật ký).</summary>
    internal static void CanhBaoThieuMotLan(Action<string>? log)
    {
        if (Interlocked.Exchange(ref _daCanhBaoThieu, 1) == 0)
        {
            log?.Invoke("⚠ Không tìm thấy extension Product Man (shopee-seller-sync) cạnh app hoặc trong repo — "
                      + "Brave chỉ nạp extension cầu nối; nút \"Đồng bộ SP\" sẽ không có trong cửa sổ này.");
        }
    }

    /// <summary>
    /// Chép extension ra thư mục mới + ghi <see cref="TenFileCauHinh"/> (chế độ im lặng + cấu hình Hub); trả đường dẫn bản chép để nạp <c>--load-extension</c>, hoặc
    /// <c>null</c> nếu không nạp được (thiếu nguồn / lỗi IO) — KHÔNG ném.
    /// </summary>
    /// <param name="srcDir">Thư mục nguồn (kết quả <see cref="BraveLaunchArgs.ResolveProductManExtension"/>); null = không thấy.</param>
    /// <param name="hub">Cấu hình Hub đang dùng; null = Hub chưa cấu hình → file cấu hình chỉ có chế độ im lặng (không url/token).</param>
    /// <param name="gocTam">Thư mục tạm gốc (mặc định <c>%TEMP%</c>) — chỉ test truyền.</param>
    /// <param name="thuMucGoc">Tên thư mục gốc chứa bản chép theo làn (<see cref="LanCauNoi.GocTamProductMan"/>); null = gốc của làn Chính.</param>
    /// <param name="appDriveKey">Khoá "Quản lý SP" (16–128 ký tự [0-9a-f]) cho phép app điều khiển extension qua <c>window.postMessage</c> — CHỈ cửa sổ xem (cùng <paramref name="deleteCheck"/>); null / sai dạng ⇒ không ghi (làn Chính KHÔNG BAO GIỜ có khoá).</param>
    /// <param name="deleteDrafts">Ghi thêm <c>deleteDrafts: true</c> — CHỈ cửa sổ xem được mở RIÊNG cho một lượt "Xoá bản nháp" (cùng khoá điều khiển hợp lệ): extension chỉ nhận lệnh <c>deleteDraftsStart</c> khi có cờ này. Mọi việc khác (Mở list shop / Mở shop / Đồng bộ / Gắn video) KHÔNG ghi.</param>
    /// <param name="deleteLive">Ghi thêm <c>deleteLive: true</c> — CHỈ cửa sổ xem được mở RIÊNG cho lượt "Xoá SP đang bán theo yêu cầu" (tự xoá): extension chỉ nhận <c>deleteLiveStart</c> khi có cờ này. Khác cờ <paramref name="deleteDrafts"/>; mọi việc khác KHÔNG ghi.</param>
    /// <param name="deleteCheck">Ghi thêm <c>deleteCheck: true</c> — CHỈ cho cửa sổ xem (làn <see cref="LanCauNoi.Xem"/>): extension được tự hỏi Hub "shop này có yêu cầu xoá SP đang chờ không" khi vào shop dù đang im lặng.</param>
    internal static string? ChepBanMoi(string? srcDir, HubExtensionConfig? hub, Action<string>? log, string? gocTam = null,
        string? thuMucGoc = null, bool deleteCheck = false, string? appDriveKey = null, bool deleteDrafts = false, bool deleteLive = false)
    {
        if (string.IsNullOrWhiteSpace(srcDir))
        {
            CanhBaoThieuMotLan(log);
            return null;
        }

        try
        {
            var baseDir = Path.Combine(gocTam ?? Path.GetTempPath(), thuMucGoc ?? ThuMucGocTam);
            DonBanChepCu(baseDir);

            // Thư mục MỚI mỗi lần vì cùng lý do với shopee-orders: Brave cache service worker MV3 theo extension ID (= hash
            // đường dẫn) trong hồ sơ bền — đường dẫn mới ⇒ ID mới ⇒ SW mới tinh + chrome.storage.local rỗng.
            var dest = Path.Combine(baseDir, "sync-" + Guid.NewGuid().ToString("N"));
            OrdersBridgeLauncher.CopyDirectory(srcDir, dest, LaThuMucKhongCanChay);
            if (!GhiCauHinh(dest, hub, log, deleteCheck, appDriveKey, deleteDrafts, deleteLive))
            {
                return null;
            }
            return dest;
        }
        catch (Exception ex)
        {
            log?.Invoke("⚠ Không chuẩn bị được extension Product Man (bỏ qua — check đơn vẫn chạy, chỉ thiếu nút \"Đồng bộ SP\"): " + ex);
            return null;
        }
    }

    /// <summary>Bỏ khỏi bản chép những thứ extension không cần để chạy: thư mục <c>tests</c> và README.</summary>
    internal static bool LaThuMucKhongCanChay(string duongDanTuongDoi)
        => duongDanTuongDoi == "tests" || duongDanTuongDoi == "README.md";

    /// <summary>Dọn các bản chép Product Man cũ (best-effort, bỏ qua bản đang bị Brave khóa) mà KHÔNG chép bản mới. Mỗi bản chép cũ có thể chứa <c>app-config.json</c>
    /// kèm TOKEN Hub — lối KHÔNG nạp Product Man cũng phải gọi hàm này để token không ở lại <c>%TEMP%</c> mãi.</summary>
    /// <param name="thuMucGoc">Tên thư mục gốc theo làn (<see cref="LanCauNoi.GocTamProductMan"/>); null = gốc của làn Chính.</param>
    /// <param name="truocLuc">Chỉ xoá bản chép TẠO TRƯỚC mốc này (UTC); null = xoá hết. Dọn nền của cửa sổ xem dùng mốc lúc lên lịch để không xoá bản chép của lượt mở xen vào giữa.</param>
    internal static void DonBanChepCuTrongTam(string? gocTam = null, string? thuMucGoc = null, DateTime? truocLuc = null)
        => DonBanChepCu(Path.Combine(gocTam ?? Path.GetTempPath(), thuMucGoc ?? ThuMucGocTam), truocLuc);

    private static void DonBanChepCu(string baseDir, DateTime? truocLuc = null)
    {
        try
        {
            if (!Directory.Exists(baseDir)) { return; }
            foreach (var d in Directory.GetDirectories(baseDir))
            {
                try
                {
                    if (truocLuc is DateTime moc && Directory.GetCreationTimeUtc(d) >= moc) { continue; }
                    Directory.Delete(d, true);
                }
                catch { /* bản đang bị một Brave khác giữ — bỏ qua */ }
            }
        }
        catch { /* bỏ qua */ }
    }

    /// <summary>
    /// Ghi <see cref="TenFileCauHinh"/> vào bản chép — <b>LUÔN ghi</b> (công tắc <c>quietAuto</c> phải có cả khi Hub chưa nối), kèm <c>url</c> + <c>token</c> CHỈ khi
    /// có cấu hình Hub hợp lệ VÀ URL nằm trong host_permissions của manifest bản chép. Trả <c>false</c> nếu không ghi nổi file: lúc đó phía gọi KHÔNG
    /// nạp Product Man (thiếu công tắc thì nó tự gọi Shopee + Hub ở mỗi lần nạp trang — rủi ro captcha cho luồng check đơn đang chạy thật). Không ném; nhật ký chỉ có URL.
    /// </summary>
    private static bool GhiCauHinh(string dest, HubExtensionConfig? hub, Action<string>? log, bool deleteCheck = false, string? appDriveKey = null, bool deleteDrafts = false, bool deleteLive = false)
    {
        string? url = null;
        string? token = null;
        if (hub is not null)
        {
            var u = ChuanHoaUrlHub(hub.Url);
            var t = (hub.Token ?? string.Empty).Trim();
            if (u is null || t.Length == 0)
            {
                log?.Invoke("⚠ Cấu hình Hub chưa hợp lệ cho extension Product Man (cần URL https, hoặc http tới localhost, và token) "
                          + "— KHÔNG cấp URL/token. URL hiện có: " + (string.IsNullOrWhiteSpace(hub.Url) ? "(trống)" : hub.Url.Trim()));
            }
            else if (!HostPermissionsPhuUrl(u, DocHostPermissions(Path.Combine(dest, "manifest.json"))))
            {
                log?.Invoke($"⚠ URL Hub {u} không nằm trong host_permissions của extension Product Man — KHÔNG cấp URL/token "
                          + "(extension không gọi được Hub này). Thêm host vào manifest của extension, hoặc nhập tay ở trang Cài đặt của nó.");
            }
            else
            {
                url = u;
                token = t;
            }
        }

        try
        {
            File.WriteAllText(Path.Combine(dest, TenFileCauHinh), DungNoiDungCauHinh(url, token, deleteCheck, appDriveKey, deleteDrafts, deleteLive), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            log?.Invoke("⚠ Không ghi được " + TenFileCauHinh + " cho extension Product Man (" + ex.GetType().Name
                      + ") — KHÔNG nạp Product Man (thiếu chế độ im lặng nó sẽ tự gọi Shopee/Hub mỗi lần nạp trang).");
            return false;
        }

        log?.Invoke(url is null
            ? "Đã cấp chế độ im lặng cho extension Product Man (chưa cấp cấu hình Hub — nhập tay nếu cần)."
            : "Đã cấp cấu hình Hub + chế độ im lặng cho extension Product Man: " + url);
        return true;
    }

    /// <summary>
    /// PURE — nội dung <see cref="TenFileCauHinh"/>: <c>source</c>, <c>quietAuto: true</c> (app LUÔN bật — extension không tự gọi gì lúc nạp trang) và, nếu có,
    /// <c>url</c> + <c>token</c> (cùng shape <c>{url, token}</c> với <c>hubSettings</c> mà extension tự lưu khi người dùng nhập tay). Không có Hub ⇒ chỉ <c>source</c> + <c>quietAuto</c>.
    /// <para><paramref name="deleteCheck"/> = true (CHỈ cửa sổ xem): thêm <c>deleteCheck: true</c> ngay sau <c>quietAuto</c> — cho phép extension tự hỏi Hub yêu cầu xoá SP của shop khi vào shop (check đơn không còn tự xoá;
    /// việc xoá chỉ làm ở cửa sổ xem). false ⇒ KHÔNG ghi khoá này (bản byte-y-hệt cũ — extension coi vắng = im lặng hoàn toàn).</para>
    /// </summary>
    internal static string DungNoiDungCauHinh(string? url, string? token, bool deleteCheck = false, string? appDriveKey = null, bool deleteDrafts = false, bool deleteLive = false)
    {
        // Khoá chỉ đi cùng deleteCheck (cửa sổ xem) và phải đúng dạng extension chấp nhận (khớp APP_DRIVE_KEY_RE) — khác ⇒ bản byte-y-hệt cũ.
        if (deleteCheck && KhoaDieuKhienHopLe(appDriveKey))
        {
            if (deleteDrafts || deleteLive)
            {
                // Thứ tự khoá cố định: source, quietAuto, deleteCheck, appDriveKey, deleteDrafts?, deleteLive?, url?, token? (cờ xoá nháp và cờ xoá SP đang bán là HAI cờ riêng; lượt nào chỉ có cờ của lượt đó).
                var d = new System.Collections.Generic.Dictionary<string, object>
                {
                    ["source"] = NguonCauHinh, ["quietAuto"] = true, ["deleteCheck"] = true, ["appDriveKey"] = appDriveKey!,
                };
                if (deleteDrafts) { d["deleteDrafts"] = true; }
                if (deleteLive) { d["deleteLive"] = true; }
                if (url is not null && token is not null) { d["url"] = url; d["token"] = token; }
                return JsonSerializer.Serialize(d);
            }

            return url is null || token is null
                ? JsonSerializer.Serialize(new { source = NguonCauHinh, quietAuto = true, deleteCheck = true, appDriveKey })
                : JsonSerializer.Serialize(new { source = NguonCauHinh, quietAuto = true, deleteCheck = true, appDriveKey, url, token });
        }

        return (url is null || token is null, deleteCheck) switch
        {
            (true, false) => JsonSerializer.Serialize(new { source = NguonCauHinh, quietAuto = true }),
            (true, true) => JsonSerializer.Serialize(new { source = NguonCauHinh, quietAuto = true, deleteCheck = true }),
            (false, false) => JsonSerializer.Serialize(new { source = NguonCauHinh, quietAuto = true, url, token }),
            (false, true) => JsonSerializer.Serialize(new { source = NguonCauHinh, quietAuto = true, deleteCheck = true, url, token }),
        };
    }

    /// <summary>PURE — khoá điều khiển đúng dạng 16–128 ký tự [0-9a-f] (chữ thường) như <c>APP_DRIVE_KEY_RE</c> của extension.</summary>
    internal static bool KhoaDieuKhienHopLe(string? khoa)
        => khoa is { Length: >= 16 and <= 128 } && khoa.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>Sinh khoá điều khiển mới (32 hex ngẫu nhiên an toàn mật mã).</summary>
    internal static string SinhKhoaDieuKhien() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>
    /// PURE — URL Hub về dạng gốc <c>scheme://host[:port]</c> mà extension chấp nhận (khớp <c>normalizeHubUrl</c> trong
    /// <c>hub-client.js</c>): chỉ https, hoặc http tới localhost / 127.0.0.1 (không đẩy token qua http trơn ra ngoài máy).
    /// Không hợp lệ → <c>null</c>.
    /// </summary>
    internal static string? ChuanHoaUrlHub(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u))
        {
            return null;
        }

        var local = u.Host is "localhost" or "127.0.0.1";
        if (u.Scheme != Uri.UriSchemeHttps && !(u.Scheme == Uri.UriSchemeHttp && local))
        {
            return null;
        }

        return u.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>Đọc mảng <c>host_permissions</c> của manifest; không đọc được → danh sách rỗng (⇒ không cấp cấu hình).</summary>
    internal static IReadOnlyList<string> DocHostPermissions(string manifestPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (doc.RootElement.TryGetProperty("host_permissions", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                return arr.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString()!)
                    .ToList();
            }
        }
        catch { /* manifest hỏng/không có → coi như không có quyền nào */ }
        return Array.Empty<string>();
    }

    /// <summary>
    /// PURE — các mẫu <c>host_permissions</c> (<c>scheme://host/path</c>, host có thể <c>*</c> hoặc <c>*.x.y</c>, scheme có thể
    /// <c>*</c>, hoặc <c>&lt;all_urls&gt;</c>) có phủ <paramref name="url"/> không. <b>Bỏ qua CỔNG</b> như Chrome khi so mẫu
    /// (<c>http://localhost/*</c> phủ <c>http://localhost:8088</c>) và bỏ qua phần đường dẫn của mẫu (extension gọi nhiều route).
    /// </summary>
    internal static bool HostPermissionsPhuUrl(string url, IEnumerable<string> mau)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
        {
            return false;
        }

        foreach (var m in mau)
        {
            if (string.Equals(m, "<all_urls>", StringComparison.Ordinal)) { return true; }

            var i = m.IndexOf("://", StringComparison.Ordinal);
            if (i <= 0) { continue; }

            var scheme = m[..i];
            var phanConLai = m[(i + 3)..];
            var slash = phanConLai.IndexOf('/');
            var host = slash >= 0 ? phanConLai[..slash] : phanConLai;

            var okScheme = scheme == "*"
                ? (u.Scheme == "http" || u.Scheme == "https")
                : string.Equals(scheme, u.Scheme, StringComparison.OrdinalIgnoreCase);
            if (!okScheme) { continue; }

            if (host == "*"
                || string.Equals(host, u.Host, StringComparison.OrdinalIgnoreCase)
                || (host.StartsWith("*.", StringComparison.Ordinal)
                    && (string.Equals(host[2..], u.Host, StringComparison.OrdinalIgnoreCase)
                        || u.Host.EndsWith(host[1..], StringComparison.OrdinalIgnoreCase))))
            {
                return true;
            }
        }
        return false;
    }
}
