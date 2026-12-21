namespace XuLyDonShopee.Core.Services;

/// <summary>
/// Dọn đường cho một hồ sơ trình duyệt (<c>--user-data-dir</c>) TRƯỚC khi phóng cửa sổ mới: giết mọi tiến trình
/// trình duyệt đang giữ hồ sơ đó (poll tới khi chết hẳn) rồi xóa session-restore + khóa Singleton.
/// <para>
/// Vì sao BẮT BUỘC: Chromium (Brave/Chrome/Edge) chạy cơ chế <i>process singleton</i> theo hồ sơ — phóng tiến
/// trình thứ hai vào ĐÚNG <c>--user-data-dir</c> đang có chủ thì dòng lệnh được chuyển cho tiến trình cũ (mở
/// thêm cửa sổ ở đó) còn tiến trình mới <b>thoát ngay lập tức</b>. Với đường CDP thì đó là chết vòng: không ai
/// ghi <c>DevToolsActivePort</c> nên không nối vào được ("Trình duyệt thoát ngay khi khởi động").
/// </para>
/// <para>
/// Tách khỏi <see cref="OrdersBridgeLauncher"/> (2026-08-06) vì đường đăng nhập Playwright
/// (<see cref="LoginBrowserBootstrap"/>) cần đúng bước dọn này — trước đó chỉ đường "trình duyệt sạch" có, nên
/// hễ còn sót cửa sổ của hồ sơ là vòng chết ngay ở bước đăng nhập.
/// </para>
/// <para><b>Best-effort NHƯNG có dấu vết:</b> mọi lỗi đều bị nuốt (không chặn bước phóng) — bù lại bước dọn
/// báo qua <c>log</c> khi có giết cửa sổ, khi CÒN SÓT sau khi dọn, hoặc khi chính nó hỏng. Bỏ log là để lần
/// chẩn đoán sau mù đúng như lần sinh ra lớp này.</para>
/// </summary>
internal static class BrowserProfileGuard
{
    /// <summary>Chuỗi nhận diện trình duyệt của cầu nối qua dòng lệnh (thư mục bản chép extension luôn chứa tên này).</summary>
    private const string BridgeExtensionMarker = "shopee-orders";

    /// <summary>Trần chờ tiến trình PowerShell dọn hồ sơ (12 nhịp × 400ms + taskkill cây tiến trình).</summary>
    private const int TranChoDonMs = 15000;

    /// <summary>
    /// Giải phóng hồ sơ <paramref name="userDataDir"/>: kill mọi trình duyệt đang giữ nó (POLL tới khi chết hẳn)
    /// rồi xóa session-restore + khóa Singleton. Best-effort — nuốt mọi lỗi, không chặn bước phóng.
    /// </summary>
    /// <param name="alsoMatchBridgeExtension">true → giết THÊM mọi trình duyệt đang nạp extension
    /// <c>shopee-orders</c> dù khác hồ sơ (đường cầu nối LÀN CHÍNH cần: chúng cùng tranh cổng WS cố định 47821 và có thể
    /// còn <c>--remote-debugging-port</c> → bản sạch bị nhồi vào đó ⇒ Chi tiết dính captcha).
    /// false → CHỈ đụng đúng hồ sơ này (đường đăng nhập Playwright + dọn cuối vòng: không cướp cửa sổ của phiên khác).</param>
    /// <param name="log">Kênh nhật ký của phiên. null → im lặng (chỉ nên dùng ở nơi thật sự không có kênh log).</param>
    internal static void FreeProfile(string userDataDir, bool alsoMatchBridgeExtension, Action<string>? log = null)
    {
        KillBrowsersOnProfile(userDataDir, alsoMatchBridgeExtension ? BridgeExtensionMarker : null, log);
        ClearProfileSessionAndLocks(userDataDir);
        XoaModelAiDaTai(userDataDir, log);
    }

    /// <summary>
    /// Như <see cref="FreeProfile(string, bool, Action{string}?)"/> nhưng theo LÀN: làn <see cref="LanCauNoi.Chinh"/> y bản cũ
    /// (<c>alsoMatchBridgeExtension: true</c>); làn <see cref="LanCauNoi.Xem"/> giết theo hồ sơ xem HOẶC dấu
    /// <see cref="LanCauNoi.DauGiet"/> của làn (cả máy một cửa sổ xem) — KHÔNG bao giờ đụng <c>shopee-orders</c> của check đơn.
    /// </summary>
    internal static void FreeProfile(string userDataDir, LanCauNoi lan, Action<string>? log = null)
    {
        KillBrowsersOnProfile(userDataDir, (lan ?? LanCauNoi.Chinh).DauGiet, log);
        ClearProfileSessionAndLocks(userDataDir);
        XoaModelAiDaTai(userDataDir, log);
    }

    /// <summary>
    /// Giải phóng triệt để hồ sơ: kill toàn bộ cây tiến trình trình duyệt + <c>crashpad_handler.exe</c> theo biên đường dẫn chặt
    /// (và biên dấu làn <paramref name="dauGietThem"/> nếu có), xoá session + file khoá (thử lại nếu OS chưa kịp nhả handle) và model AI.
    /// </summary>
    internal static void FreeProfileThorough(string userDataDir, string? dauGietThem, Action<string>? log = null)
    {
        KillBrowsersOnProfile(userDataDir, dauGietThem, log);
        ClearProfileSessionAndLocks(userDataDir);
        XoaModelAiDaTai(userDataDir, log);
    }

    /// <summary>Xoá model AI on-device Chrome đã trót tải về hồ sơ (~4 GB/hồ sơ — xem
    /// <see cref="ProfileJanitor.XoaModelAiOnDevice"/>). Gọi SAU khi mọi trình duyệt của hồ sơ đã chết, nếu không
    /// thư mục còn bị khoá. Chỉ báo nhật ký khi thật sự giải phóng được (im lặng ở các vòng sau).</summary>
    private static void XoaModelAiDaTai(string userDataDir, Action<string>? log)
    {
        var freed = ProfileJanitor.XoaModelAiOnDevice(userDataDir, log);
        if (freed > 0)
        {
            // Format 2 chữ số thập phân: chia nguyên cho MB làm phần dưới 1 MB thành "~0 MB" (khó hiểu khi đọc log).
            var mb = freed / (1024d * 1024d);
            log?.Invoke($"Dọn hồ sơ trình duyệt: đã xoá model AI on-device Chrome tự tải (~{mb:0.##} MB).");
        }
    }

    /// <summary>
    /// Mệnh đề lọc tiến trình cho <c>Where-Object</c> (hàm THUẦN — test được không cần chạy PowerShell):
    /// tên tiến trình thuộc brave/chrome/msedge VÀ (dòng lệnh chứa hồ sơ [HOẶC chứa <c>shopee-orders</c> nếu bật cờ]).
    /// Đường dẫn được escape qua <see cref="EscapeLikePattern"/> (ký tự đại diện của <c>-like</c> + nháy đơn).
    /// </summary>
    internal static string BuildProcessFilter(string userDataDir, bool alsoMatchBridgeExtension)
        => BuildProcessFilter(userDataDir, alsoMatchBridgeExtension ? BridgeExtensionMarker : null);

    /// <summary>
    /// Như bản <c>bool</c> nhưng dấu giết thêm do người gọi chọn (làn Xem truyền <see cref="LanCauNoi.DauGiet"/>);
    /// null/rỗng = chỉ theo hồ sơ. Dấu cũng được escape như đường dẫn.
    /// </summary>
    internal static string BuildProcessFilter(string userDataDir, string? dauGietThem)
    {
        var safe = EscapeLikePattern(userDataDir ?? string.Empty);
        var cmdLine = "$_.CommandLine -like '*" + safe + "*'";
        if (!string.IsNullOrEmpty(dauGietThem))
        {
            cmdLine += " -or $_.CommandLine -like '*" + EscapeLikePattern(dauGietThem) + "*'";
        }
        return "$_.Name -in 'brave.exe','chrome.exe','msedge.exe' -and (" + cmdLine + ")";
    }

    /// <summary>
    /// Escape một đường dẫn để nhét vào mẫu <c>-like</c> nằm trong chuỗi nháy ĐƠN của PowerShell. Hai tầng, đúng
    /// thứ tự này:
    /// <list type="number">
    /// <item>ký tự đại diện của <c>-like</c>: <c>`</c> → <c>``</c> rồi <c>[</c> → <c>`[</c> (tên thư mục Windows
    /// được phép chứa cả hai; lọt vào là <c>[abc]</c> thành character class ⇒ mẫu lọc hỏng ⇒ KHÔNG giết được gì
    /// mà cũng chẳng ai báo lỗi). <c>*</c>/<c>?</c> không hợp lệ trong tên file Windows nên bỏ qua.</item>
    /// <item>nháy đơn của chuỗi PowerShell: <c>'</c> → <c>''</c> (không escape thì đứt chuỗi, lệnh hỏng).</item>
    /// </list>
    /// </summary>
    internal static string EscapeLikePattern(string value)
        => (value ?? string.Empty)
            .Replace("`", "``")
            .Replace("[", "`[")
            .Replace("'", "''");

    private static bool CoKyTuCamTrongThamSo(string? value)
        => !string.IsNullOrEmpty(value) && value.IndexOfAny(['"', '\r', '\n']) >= 0;

    private static bool TryChuanHoaDuongDanHoSo(string? userDataDir, out string dir)
    {
        dir = string.Empty;
        if (string.IsNullOrWhiteSpace(userDataDir)) return false;
        var trimmed = userDataDir.Trim().Trim('"');
        if (CoKyTuCamTrongThamSo(trimmed)) return false;
        var norm = trimmed.TrimEnd('\\', '/');
        if (norm.Length == 0) return false;
        dir = norm;
        return true;
    }

    private static string? LocDauGietHopLe(string? dauGietThem)
        => string.IsNullOrEmpty(dauGietThem) || CoKyTuCamTrongThamSo(dauGietThem) ? null : dauGietThem;

    private static bool LaKyTuChuSoHoacGach(char c)
        => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';

    private static bool KhopMauCoBien(string commandLine, string target, Func<char, bool> laBienPhai)
    {
        if (string.IsNullOrEmpty(commandLine) || string.IsNullOrEmpty(target)) return false;
        var pos = 0;
        while (pos <= commandLine.Length - target.Length)
        {
            var idx = commandLine.IndexOf(target, pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            var leftOk = idx == 0 || !LaKyTuChuSoHoacGach(commandLine[idx - 1]);
            var end = idx + target.Length;
            var rightOk = end == commandLine.Length || laBienPhai(commandLine[end]);
            if (leftOk && rightOk) return true;
            pos = idx + 1;
        }
        return false;
    }

    /// <summary>
    /// Hàm THUẦN kiểm tra tiến trình có thuộc đúng hồ sơ <paramref name="userDataDir"/> (hoặc dấu làn <paramref name="dauGietThem"/>)
    /// theo biên đường dẫn chặt, tránh giết nhầm <c>...\10</c> khi dọn <c>...\1</c> hoặc <c>od-xv-w10</c> khi dọn <c>od-xv-w1</c>.
    /// </summary>
    internal static bool KhopTienTrinhCanDon(string? processName, string? commandLine, string userDataDir, string? dauGietThem)
    {
        if (string.IsNullOrWhiteSpace(processName) || string.IsNullOrEmpty(commandLine)) return false;
        if (!TryChuanHoaDuongDanHoSo(userDataDir, out var dir)) return false;
        var laTrinhDuyet = processName.Equals("brave.exe", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("chrome.exe", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("msedge.exe", StringComparison.OrdinalIgnoreCase);
        var laCrashpad = processName.Equals("crashpad_handler.exe", StringComparison.OrdinalIgnoreCase);
        if (!laTrinhDuyet && !laCrashpad) return false;

        var cmdNorm = commandLine.Replace('/', '\\');
        var dirNorm = dir.Replace('/', '\\');
        var khopDir = KhopMauCoBien(cmdNorm, dirNorm, c => c is '"' or '\'' or '\\' || char.IsWhiteSpace(c));
        if (khopDir) return true;
        var dau = LocDauGietHopLe(dauGietThem);
        if (laTrinhDuyet && dau is not null)
        {
            return KhopMauCoBien(commandLine, dau, c => !LaKyTuChuSoHoacGach(c));
        }
        return false;
    }

    /// <summary>
    /// Mệnh đề lọc nâng cấp cho <c>Where-Object</c> dùng regex biên chặt + bắt cả <c>crashpad_handler.exe</c>.
    /// CHỈ dùng nháy ĐƠN (dùng <c>\x22</c> cho <c>"</c> và <c>\x27</c> cho <c>'</c>) để an toàn tuyệt đối trong <c>-Command "..."</c>.
    /// </summary>
    internal static string BuildThoroughProcessFilter(string userDataDir, string? dauGietThem)
    {
        if (!TryChuanHoaDuongDanHoSo(userDataDir, out var dir)) return "$false";
        var dirEscaped = System.Text.RegularExpressions.Regex.Escape(dir).Replace("'", "''").Replace(@"\\", @"[\\/]");
        var dirRegex = @"(?<![0-9A-Za-z_])" + dirEscaped + @"(?=$|[\x22\x27\s\\/])";
        var dieuKienDir = "$_.CommandLine -match '" + dirRegex + "'";
        var dau = LocDauGietHopLe(dauGietThem);
        if (dau is null)
        {
            return "$_.Name -in 'brave.exe','chrome.exe','msedge.exe','crashpad_handler.exe' -and (" + dieuKienDir + ")";
        }
        var dauRegex = @"(?<![0-9A-Za-z_])" + System.Text.RegularExpressions.Regex.Escape(dau).Replace("'", "''") + @"(?=$|[^0-9A-Za-z_])";
        var dieuKienDau = "$_.CommandLine -match '" + dauRegex + "'";
        return "(($_.Name -in 'brave.exe','chrome.exe','msedge.exe' -and (" + dieuKienDir + " -or " + dieuKienDau + "))"
            + " -or ($_.Name -eq 'crashpad_handler.exe' -and " + dieuKienDir + "))";
    }

    /// <summary>Kill mọi tiến trình trình duyệt khớp <see cref="BuildThoroughProcessFilter"/> (cả cây tiến trình con qua taskkill /T)
    /// VÀ POLL tới khi hết (tối đa ~4,8s), rồi đếm lại xem còn sót không. Vì sao POLL: kill là bất đồng bộ — phóng cửa sổ mới trong lúc tiến
    /// trình cũ chưa chết hẳn thì vẫn dính handoff (tiến trình mới thoát ngay). Windows-only (CIM), best-effort:
    /// nuốt lỗi nhưng BÁO qua <paramref name="log"/>.</summary>
    private static void KillBrowsersOnProfile(string userDataDir, string? dauGietThem, Action<string>? log)
    {
        if (!OperatingSystem.IsWindows() || !TryChuanHoaDuongDanHoSo(userDataDir, out _))
        {
            return;
        }
        try
        {
            var filter = BuildThoroughProcessFilter(userDataDir, dauGietThem);
            if (filter == "$false") return;
            // Vòng: liệt kê → nếu hết thì thoát; còn thì taskkill cây tiến trình gốc + Stop-Process + chờ 400ms. Chạy tới 12 lần (~4.8s).
            // Đếm PID KHÁC NHAU đã giết (một PID sống dai qua nhiều vòng vẫn chỉ tính 1) rồi đếm lại số còn sót —
            // "conlai>0" chính là tín hiệu bước dọn thất bại, phải hiện ra nhật ký.
            var cmd =
                "$ids = @{}; " +
                "for ($i=0; $i -lt 12; $i++) { " +
                "$ps = Get-CimInstance Win32_Process | Where-Object { " + filter + " }; " +
                "if (-not $ps) { break }; " +
                "$pset = @{}; $ps | ForEach-Object { $pset[[int]$_.ProcessId] = 1; $ids[[int]$_.ProcessId] = 1 }; " +
                "$ps | Where-Object { -not $pset.ContainsKey([int]$_.ParentProcessId) } | ForEach-Object { taskkill.exe /F /T /PID $_.ProcessId *> $null }; " +
                "$ps | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }; " +
                "Start-Sleep -Milliseconds 400 }; " +
                "$con = @(Get-CimInstance Win32_Process | Where-Object { " + filter + " }).Count; " +
                // Chỉ dùng nháy ĐƠN trong script: cả lệnh đi vào -Command "..." nên nháy kép ở đây là mời lỗi tách tham số.
                "Write-Output ('killed=' + $ids.Count + ';conlai=' + $con)";
            var psi = new System.Diagnostics.ProcessStartInfo("powershell",
                "-NoProfile -NonInteractive -Command \"" + cmd + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null)
            {
                log?.Invoke("⚠ Dọn hồ sơ trình duyệt: không khởi chạy được PowerShell — bỏ bước dọn.");
                return;
            }

            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(TranChoDonMs))
            {
                // Hết giờ mà PowerShell còn sống → giết luôn, đừng để rò tiến trình mỗi vòng.
                try { p.Kill(entireProcessTree: true); } catch { /* bỏ qua */ }
                log?.Invoke($"⚠ Dọn hồ sơ trình duyệt: quá {TranChoDonMs / 1000}s chưa xong — đã hủy bước dọn, "
                          + "lần mở tới có thể lỗi \"thoát ngay khi khởi động\".");
                return;
            }

            var stdout = outTask.GetAwaiter().GetResult();
            var stderr = errTask.GetAwaiter().GetResult();
            var (daGiet, conLai) = DocKetQuaDon(stdout);
            BaoCaoKetQuaDon(daGiet is null || conLai is null ? (!string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : stdout) : stdout, log);
        }
        catch (Exception ex)
        {
            // best-effort — không chặn launch nếu dọn lỗi, nhưng PHẢI để lại dấu vết (ex.ToString(): đủ stack).
            log?.Invoke("⚠ Dọn hồ sơ trình duyệt lỗi (bỏ qua, vẫn mở tiếp): " + ex.ToString());
        }
    }

    /// <summary>
    /// Đọc dòng <c>killed=&lt;n&gt;;conlai=&lt;m&gt;</c> do script dọn in ra rồi báo nhật ký. Im lặng khi hồ sơ vốn
    /// đã rảnh (n=0, m=0) để không rác log mỗi vòng; nói khi có giết, và KÊU khi còn sót / không đọc được kết quả.
    /// Hàm thuần — test được không cần chạy PowerShell.
    /// </summary>
    internal static void BaoCaoKetQuaDon(string? stdout, Action<string>? log)
    {
        var (daGiet, conLai) = DocKetQuaDon(stdout);
        if (daGiet is null || conLai is null)
        {
            log?.Invoke("⚠ Dọn hồ sơ trình duyệt: không đọc được kết quả bước dọn (" + (stdout ?? string.Empty).Trim() + ").");
            return;
        }

        if (conLai > 0)
        {
            log?.Invoke($"⚠ Dọn hồ sơ trình duyệt: còn {conLai} tiến trình đang giữ hồ sơ sau khi dọn "
                      + $"(đã đóng {daGiet}) — lần mở tới có thể lỗi \"thoát ngay khi khởi động\".");
            return;
        }

        if (daGiet > 0)
        {
            log?.Invoke($"Dọn hồ sơ trình duyệt: đã đóng {daGiet} cửa sổ còn giữ hồ sơ trước khi mở phiên mới.");
        }
    }

    /// <summary>Tách cặp số từ chuỗi <c>killed=&lt;n&gt;;conlai=&lt;m&gt;</c>; sai định dạng → <c>(null, null)</c>.</summary>
    internal static (int? DaGiet, int? ConLai) DocKetQuaDon(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return (null, null);
        }

        foreach (var dong in stdout.Split('\n'))
        {
            var s = dong.Trim();
            if (!s.StartsWith("killed=", StringComparison.Ordinal))
            {
                continue;
            }
            var phan = s.Split(';');
            if (phan.Length == 2
                && int.TryParse(phan[0]["killed=".Length..], out var giet)
                && phan[1].StartsWith("conlai=", StringComparison.Ordinal)
                && int.TryParse(phan[1]["conlai=".Length..], out var con))
            {
                return (giet, con);
            }
        }
        return (null, null);
    }

    /// <summary>Xóa session-restore của hồ sơ (Current/Last Session|Tabs + thư mục Sessions) và các khóa Singleton —
    /// GỌI SAU khi mọi trình duyệt của hồ sơ đã chết. Tác dụng: (1) cửa sổ mới mở CHỈ start URL, KHÔNG khôi phục tab
    /// cũ (tránh tab shop cũ / tab CDP còn sót); (2) dọn trạng thái Singleton cũ.
    /// <para>⚠ ĐỪNG tưởng bước xóa <c>Singleton*</c> là thứ chống handoff trên Windows: process singleton của
    /// Chromium ở Windows dựa vào <b>cửa sổ ẩn + mutex khóa theo đường dẫn hồ sơ</b>, ba file kia là cơ chế POSIX.
    /// Thứ THẬT SỰ chống handoff ở Windows là bước KILL phía trên — bỏ kill mà chỉ xóa file là vô dụng.</para>
    /// KHÔNG xóa <c>Cookies</c> nên GIỮ đăng nhập. Best-effort.</summary>
    /// <summary>
    /// Tắt hộp "Save As" của hồ sơ (Preferences <c>download.prompt_for_download</c> = false) trước khi Brave khởi động.
    /// Gọi khi không còn tiến trình nào giữ hồ sơ. Lỗi đọc/ghi thì bỏ qua — không chặn mở cửa sổ.
    /// </summary>
    internal static void TatHoiSaveTaiXuong(string userDataDir)
    {
        if (string.IsNullOrWhiteSpace(userDataDir)) return;
        try
        {
            var dir = System.IO.Path.Combine(userDataDir, "Default");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "Preferences");
            System.Text.Json.Nodes.JsonNode root;
            if (System.IO.File.Exists(path))
            {
                var text = System.IO.File.ReadAllText(path);
                root = System.Text.Json.Nodes.JsonNode.Parse(text) ?? new System.Text.Json.Nodes.JsonObject();
            }
            else
            {
                root = new System.Text.Json.Nodes.JsonObject();
            }
            if (root is not System.Text.Json.Nodes.JsonObject obj) return;
            var dl = obj["download"] as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
            obj["download"] = dl;
            dl["prompt_for_download"] = false;
            System.IO.File.WriteAllText(path, obj.ToJsonString());
        }
        catch { /* hồ sơ hỏng / đang khóa: lần mở sau vẫn chạy */ }
    }

    internal static void ClearProfileSessionAndLocks(string userDataDir)
    {
        if (string.IsNullOrWhiteSpace(userDataDir))
        {
            return;
        }
        try
        {
            var def = System.IO.Path.Combine(userDataDir, "Default");
            foreach (var f in new[] { "Current Session", "Current Tabs", "Last Session", "Last Tabs" })
            {
                try { System.IO.File.Delete(System.IO.Path.Combine(def, f)); } catch { /* bỏ qua */ }
            }
            try { System.IO.Directory.Delete(System.IO.Path.Combine(def, "Sessions"), true); } catch { /* bỏ qua */ }
            foreach (var s in new[] { "SingletonLock", "SingletonCookie", "SingletonSocket", "lockfile" })
            {
                var path = System.IO.Path.Combine(userDataDir, s);
                for (var lan = 0; lan < 3; lan++)
                {
                    try
                    {
                        if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                        break;
                    }
                    catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                    {
                        if (lan < 2) System.Threading.Thread.Sleep(100);
                    }
                    catch { break; }
                }
            }
        }
        catch { /* bỏ qua */ }
    }
}
