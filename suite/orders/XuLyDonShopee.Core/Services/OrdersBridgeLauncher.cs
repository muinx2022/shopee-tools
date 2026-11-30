namespace XuLyDonShopee.Core.Services;

/// <summary>
/// <b>Mở TRÌNH DUYỆT SẠCH của phiên cầu nối</b> (không CDP, không remote-debugging-port) kèm bản chép mới của
/// extension <c>shopee-orders</c>. Tách khỏi <see cref="OrdersBridgeSession"/> (đợt dọn 2026-07-30): toàn bộ phần
/// này là thao tác HỆ ĐIỀU HÀNH (chép thư mục, kill tiến trình, xóa khóa hồ sơ) — không dính vòng đời chặng/WS.
/// </summary>
internal static class OrdersBridgeLauncher
{
    /// <summary>
    /// Dọn đường rồi mở trình duyệt sạch tại <paramref name="startUrl"/>. Thứ tự BẮT BUỘC: chép extension ra thư
    /// mục mới → kill mọi trình duyệt của hồ sơ (POLL tới khi chết hẳn) → xóa session-restore + khóa Singleton →
    /// mở. Đảo thứ tự là dính "single-instance handoff" vào tiến trình Playwright còn CDP ⇒ Chi tiết ăn captcha.
    /// </summary>
    /// <param name="napProductMan">Nạp THÊM extension Product Man vào Brave này không. Mặc định TẮT — chỉ lối "Mở list shop" truyền <c>true</c>.</param>
    /// <param name="hub">Cấu hình Hub app cấp cho extension Product Man (nạp THÊM vào cùng Brave — xem
    /// <see cref="ProductManExtension"/>). null = Hub chưa cấu hình: file cấu hình chỉ có chế độ im lặng (không url/token).</param>
    public static System.Diagnostics.Process? Launch(string userDataDir, string startUrl,
        Action<string>? log = null, HubExtensionConfig? hub = null, bool napProductMan = false)
    {
        var srcExt = BraveLaunchArgs.ResolveOrdersBridgeExtension()
            ?? throw new InvalidOperationException(
                "Không tìm thấy thư mục extension 'shopee-orders' (cạnh app hoặc trong repo). " +
                "Cầu nối cần extension này để nối WebSocket + bắn trusted input.");

        // CHÉP extension ra thư mục MỚI (GUID) mỗi lần chạy rồi nạp bản chép. Vì sao: Brave/Chrome CACHE service
        // worker (MV3) theo extension ID (= hash đường dẫn) trong hồ sơ persistent — nạp lại CÙNG đường dẫn vẫn có
        // thể chạy SW CŨ dù file đã đổi (đã kiểm chứng: reload ext tay mới ăn code mới). Đường dẫn MỚI ⇒ ID mới ⇒ SW
        // mới tinh, luôn đúng code. Tên thư mục vẫn chứa 'shopee-orders' để KillBrowsersOnProfile nhận diện.
        // Extension PHỤ Product Man ("Đồng bộ SP") CHỈ đi cùng khi `napProductMan` = true — tức CHỈ lối "Mở list shop" (cửa sổ giao lại cho người dùng thao tác).
        // Vòng check đơn / mở lại giữa vòng / lát cắt KM-Combo-Flash / "Chạy thử" đều truyền false: Brave do app lái, không có người dùng tự thao tác.
        // Thiếu/lỗi thì bỏ qua êm, KHÔNG làm hỏng check đơn. Đứng SAU shopee-orders.
        var duongDanExt = ChuanBiExtension(srcExt, napProductMan, hub, log, napProductMan ? BraveLaunchArgs.ResolveProductManExtension() : null);

        // Kill MỌI trình duyệt của cầu nối (theo hồ sơ HOẶC đang nạp 'shopee-orders') + POLL tới khi chết hẳn, rồi
        // xóa session-restore + khóa Singleton TRƯỚC khi mở bản sạch: chống "single-instance handoff" vào tiến trình
        // Playwright login còn CDP (→ Chi tiết captcha) + orphan cùng nối cổng cố định 47821 cướp lệnh.
        BrowserProfileGuard.FreeProfile(userDataDir, alsoMatchBridgeExtension: true, log);

        return PocCleanLauncher.Open(userDataDir, startUrl, duongDanExt);
    }

    /// <summary>
    /// Chuẩn bị DANH SÁCH extension nạp vào Brave: bản chép mới của <c>shopee-orders</c> (LUÔN đứng đầu) rồi, nếu chép được, bản
    /// chép Product Man kèm cấu hình Hub. Tách khỏi <see cref="Launch"/> (không phóng Brave, không kill gì) để test khoá được thứ tự
    /// và việc thiếu Product Man không làm hỏng đường mở Brave.
    /// </summary>
    /// <param name="gocTam">Thư mục tạm gốc (mặc định <c>%TEMP%</c>) — chỉ test truyền để khỏi dọn nhầm bản chép đang dùng thật.</param>
    internal static List<string> ChuanBiExtension(string srcOrders, bool napProductMan, HubExtensionConfig? hub, Action<string>? log,
        string? srcProductMan, string? gocTam = null)
    {
        var ds = new List<string> { PrepareFreshExtensionCopy(srcOrders, gocTam) };
        if (!napProductMan)
        {
            // Không chép, không ghi cấu hình, không cảnh báo thiếu — Product Man không có mặt. NHƯNG vẫn dọn bản chép CŨ của nó: chúng chứa app-config.json
            // kèm token Hub, và nếu chỉ dọn ở lối nạp thì sau "Mở list shop" token ở lại %TEMP% suốt tới lần "Mở list shop" kế (có thể không bao giờ).
            ProductManExtension.DonBanChepCuTrongTam(gocTam);
            return ds;
        }

        var productMan = ProductManExtension.ChepBanMoi(srcProductMan, hub, log, gocTam);
        if (productMan is not null)
        {
            ds.Add(productMan);
        }
        return ds;
    }

    /// <summary>Chép thư mục extension <paramref name="srcDir"/> ra một thư mục MỚI (GUID) dưới temp và trả về
    /// đường dẫn bản chép. Mục đích: đường dẫn mới ⇒ Brave cấp extension ID mới ⇒ service worker MV3 mới tinh (không
    /// dính SW cache của hồ sơ persistent). Dọn các bản chép cũ trước (best-effort) để không tích tụ.
    /// Chép ĐỆ QUY cả thư mục con: <c>background.js</c> là ES module <c>import</c> từ <c>./shared/*.js</c> — thiếu
    /// <c>shared/</c> thì service worker chết ngay lúc nạp ⇒ extension KHÔNG BAO GIỜ gửi <c>ready</c> ⇒ cầu nối
    /// treo hết 45s. Đừng rút về chỉ-chép-file-top-level.</summary>
    private static string PrepareFreshExtensionCopy(string srcDir, string? gocTam = null)
    {
        var baseDir = System.IO.Path.Combine(gocTam ?? System.IO.Path.GetTempPath(), "shopee-orders-bridge");
        try
        {
            if (System.IO.Directory.Exists(baseDir))
            {
                foreach (var d in System.IO.Directory.GetDirectories(baseDir))
                {
                    try { System.IO.Directory.Delete(d, true); } catch { /* bản đang bị 1 Brave khác giữ — bỏ qua */ }
                }
            }
        }
        catch { /* bỏ qua */ }

        var dest = System.IO.Path.Combine(baseDir, "shopee-orders-" + System.Guid.NewGuid().ToString("N"));
        CopyDirectory(srcDir, dest);
        return dest;
    }

    /// <summary>Chép TOÀN BỘ cây thư mục <paramref name="srcDir"/> sang <paramref name="destDir"/> (tạo thư mục con
    /// theo đúng cấu trúc). Dùng cho bản chép extension — phải giữ nguyên <c>shared/</c> để ES module import được.
    /// <paramref name="boQua"/> (tuỳ chọn): nhận đường dẫn TƯƠNG ĐỐI so với <paramref name="srcDir"/> (ngăn bằng <c>/</c>) của
    /// từng file/thư mục; trả true = bỏ qua (thư mục bị bỏ thì bỏ luôn cả cây con). Không truyền = chép hết như cũ.</summary>
    internal static void CopyDirectory(string srcDir, string destDir, Func<string, bool>? boQua = null)
        => CopyDirectory(srcDir, destDir, boQua, string.Empty);

    private static void CopyDirectory(string srcDir, string destDir, Func<string, bool>? boQua, string tienTo)
    {
        System.IO.Directory.CreateDirectory(destDir);
        foreach (var f in System.IO.Directory.GetFiles(srcDir))
        {
            var ten = System.IO.Path.GetFileName(f);
            if (boQua is not null && boQua(tienTo + ten)) { continue; }
            System.IO.File.Copy(f, System.IO.Path.Combine(destDir, ten), true);
        }
        foreach (var d in System.IO.Directory.GetDirectories(srcDir))
        {
            var ten = System.IO.Path.GetFileName(d);
            if (boQua is not null && boQua(tienTo + ten)) { continue; }
            CopyDirectory(d, System.IO.Path.Combine(destDir, ten), boQua, tienTo + ten + "/");
        }
    }

}
