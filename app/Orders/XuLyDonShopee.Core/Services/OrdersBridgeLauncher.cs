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
    /// <param name="napProductMan">Nạp THÊM extension Product Man vào Brave này không. Mặc định TẮT — chỉ lối xem ("Mở list shop" / "Mở shop", làn Xem) truyền <c>true</c>.</param>
    /// <param name="hub">Cấu hình Hub app cấp cho extension Product Man (nạp THÊM vào cùng Brave — xem
    /// <see cref="ProductManExtension"/>). null = Hub chưa cấu hình: file cấu hình chỉ có chế độ im lặng (không url/token).</param>
    /// <param name="lan">Làn cầu nối (null = <see cref="LanCauNoi.Chinh"/>): quyết định thư mục tạm, cổng vá vào bản chép và
    /// dấu giết trình duyệt. Làn Xem chạy song song với check đơn nên KHÔNG được dọn/giết thứ của làn Chính.</param>
    public static System.Diagnostics.Process? Launch(string userDataDir, string startUrl,
        Action<string>? log = null, HubExtensionConfig? hub = null, bool napProductMan = false, LanCauNoi? lan = null, string? appDriveKey = null, bool deleteDrafts = false, bool deleteLive = false, string? proxyServer = null)
    {
        lan ??= LanCauNoi.Chinh;
        var srcExt = BraveLaunchArgs.ResolveOrdersBridgeExtension()
            ?? throw new InvalidOperationException(
                "Không tìm thấy thư mục extension 'shopee-orders' (cạnh app hoặc trong repo). " +
                "Cầu nối cần extension này để nối WebSocket + bắn trusted input.");

        // CHÉP extension ra thư mục MỚI (GUID) mỗi lần chạy rồi nạp bản chép. Vì sao: Brave/Chrome CACHE service
        // worker (MV3) theo extension ID (= hash đường dẫn) trong hồ sơ persistent — nạp lại CÙNG đường dẫn vẫn có
        // thể chạy SW CŨ dù file đã đổi (đã kiểm chứng: reload ext tay mới ăn code mới). Đường dẫn MỚI ⇒ ID mới ⇒ SW
        // mới tinh, luôn đúng code. Tên thư mục vẫn chứa 'shopee-orders' để KillBrowsersOnProfile nhận diện.
        // Extension PHỤ Product Man ("Đồng bộ SP") CHỈ đi cùng khi `napProductMan` = true — tức CHỈ lối xem "Mở list shop" / "Mở shop" (làn Xem, hồ sơ riêng; cửa sổ giao lại cho người dùng thao tác).
        // Vòng check đơn / mở lại giữa vòng / lát cắt KM-Combo-Flash / "Chạy thử" đều truyền false: Brave do app lái, không có người dùng tự thao tác.
        // Thiếu/lỗi thì bỏ qua êm, KHÔNG làm hỏng check đơn. Đứng SAU shopee-orders.
        var duongDanExt = ChuanBiExtension(srcExt, napProductMan, hub, log, napProductMan ? BraveLaunchArgs.ResolveProductManExtension() : null,
            lan: lan, appDriveKey: appDriveKey, deleteDrafts: deleteDrafts, deleteLive: deleteLive);

        // Kill MỌI trình duyệt của cầu nối (theo hồ sơ HOẶC đang nạp 'shopee-orders') + POLL tới khi chết hẳn, rồi
        // xóa session-restore + khóa Singleton TRƯỚC khi mở bản sạch: chống "single-instance handoff" vào tiến trình
        // Playwright login còn CDP (→ Chi tiết captcha) + orphan cùng nối cổng cố định 47821 cướp lệnh.
        BrowserProfileGuard.FreeProfile(userDataDir, lan, log);
        // Tắt "Hỏi nơi lưu mỗi lần tải" của hồ sơ này trước khi Brave đọc Preferences. Không đụng cookie.
        BrowserProfileGuard.TatHoiSaveTaiXuong(userDataDir);

        return PocCleanLauncher.Open(userDataDir, startUrl, duongDanExt, proxyServer);
    }

    /// <summary>
    /// Chuẩn bị DANH SÁCH extension nạp vào Brave: bản chép mới của <c>shopee-orders</c> (LUÔN đứng đầu) rồi, nếu chép được, bản
    /// chép Product Man kèm cấu hình Hub. Tách khỏi <see cref="Launch"/> (không phóng Brave, không kill gì) để test khoá được thứ tự
    /// và việc thiếu Product Man không làm hỏng đường mở Brave.
    /// </summary>
    /// <param name="gocTam">Thư mục tạm gốc (mặc định <c>%TEMP%</c>) — chỉ test truyền để khỏi dọn nhầm bản chép đang dùng thật.</param>
    internal static List<string> ChuanBiExtension(string srcOrders, bool napProductMan, HubExtensionConfig? hub, Action<string>? log,
        string? srcProductMan, string? gocTam = null, LanCauNoi? lan = null, string? appDriveKey = null, bool deleteDrafts = false, bool deleteLive = false)
    {
        lan ??= LanCauNoi.Chinh;
        var ds = new List<string> { PrepareFreshExtensionCopy(srcOrders, gocTam, lan) };
        if (!napProductMan)
        {
            // Không chép, không ghi cấu hình, không cảnh báo thiếu — Product Man không có mặt. NHƯNG vẫn dọn bản chép CŨ của nó: chúng chứa app-config.json
            // kèm token Hub, và nếu chỉ dọn ở lối nạp thì sau "Mở list shop" token ở lại %TEMP% suốt tới lần "Mở list shop" kế (có thể không bao giờ).
            ProductManExtension.DonBanChepCuTrongTam(gocTam, lan.GocTamProductMan);
            return ds;
        }

        var productMan = ProductManExtension.ChepBanMoi(srcProductMan, hub, log, gocTam, lan.GocTamProductMan,
            deleteCheck: LanCauNoi.LaCuaSoXem(lan),
            appDriveKey: LanCauNoi.LaCuaSoXem(lan) ? appDriveKey : null,
            deleteLive: LanCauNoi.LaCuaSoXem(lan) && deleteLive,   // cờ XOÁ SP ĐANG BÁN (tự xoá theo yêu cầu) — CŨNG chỉ cửa sổ xem mở RIÊNG cho lượt đó
            deleteDrafts: LanCauNoi.LaCuaSoXem(lan) && deleteDrafts);   // cờ XOÁ bản nháp CHỈ khi cửa sổ xem này mở RIÊNG cho lượt Xoá bản nháp;   // khoá "Quản lý SP" cửa sổ xem + worker; // cờ tự hỏi yêu cầu xoá CHỈ cho cửa sổ xem; làn Chính (nếu có nạp Product Man) vẫn im lặng hoàn toàn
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
    /// <remarks>Theo LÀN: chỉ xoá bản chép dưới gốc tạm CỦA LÀN MÌNH (<see cref="LanCauNoi.GocTamExt"/>) — làn Chính dọn
    /// bản chép của làn Xem là cắt đứt extension của cửa sổ xem đang chạy (và ngược lại). Làn có cổng ≠
    /// <see cref="OrdersBridgeChannel.BridgePort"/> được vá cổng ngay sau khi chép, TRƯỚC khi trả đường dẫn.</remarks>
    private static string PrepareFreshExtensionCopy(string srcDir, string? gocTam = null, LanCauNoi? lan = null)
    {
        lan ??= LanCauNoi.Chinh;
        var baseDir = System.IO.Path.Combine(gocTam ?? System.IO.Path.GetTempPath(), lan.GocTamExt);
        DonThuMucCon(baseDir);

        var dest = System.IO.Path.Combine(baseDir, lan.TienToBanChep + System.Guid.NewGuid().ToString("N"));
        CopyDirectory(srcDir, dest);
        if (lan.Cong != OrdersBridgeChannel.BridgePort)
        {
            try
            {
                VaCongMacDinh(dest, lan.Cong);
            }
            catch
            {
                // Vá hỏng ⇒ bản chép còn cổng 47821 = sẽ cướp cầu nối check đơn: xoá đi rồi ném, KHÔNG để ai nạp nó.
                try { System.IO.Directory.Delete(dest, true); } catch { /* bỏ qua */ }
                throw;
            }
        }
        return dest;
    }

    private static void DonThuMucCon(string baseDir, DateTime? truocLuc = null)
    {
        try
        {
            if (System.IO.Directory.Exists(baseDir))
            {
                foreach (var d in System.IO.Directory.GetDirectories(baseDir))
                {
                    try
                    {
                        // Có mốc: thư mục tạo từ mốc trở đi là của một lượt mở xen vào sau khi lên lịch dọn — để yên.
                        if (truocLuc is DateTime moc && System.IO.Directory.GetCreationTimeUtc(d) >= moc) { continue; }
                        System.IO.Directory.Delete(d, true);
                    }
                    catch { /* bản đang bị 1 Brave khác giữ — bỏ qua */ }
                }
            }
        }
        catch { /* bỏ qua */ }
    }

    /// <summary>Dòng khai báo cổng mặc định trong extension — C# vá đúng chuỗi này; <b>giữ NGUYÊN chữ</b> ở
    /// <c>content.js</c> + <c>core.js</c> của <c>extensions/shopee-orders</c> (có test khoá nguồn thật).</summary>
    internal const string DongCongGoc = "const DEFAULT_PORT = 47821;";

    /// <summary>
    /// Vá cổng mặc định của extension trong BẢN CHÉP <paramref name="thuMucBanChep"/> thành <paramref name="cong"/>
    /// (<c>content.js</c> + <c>core.js</c>, mỗi file đúng MỘT chỗ khớp <see cref="DongCongGoc"/>).
    /// <para><b>Vì sao phải vá chứ không chỉ đổi hash URL:</b> trang Shopee tải lại làm mất hash <c>#_od_ws=</c>;
    /// khi đó <c>content.js</c> gửi <c>wake</c>/<c>keepalive</c> kèm DEFAULT_PORT ⇒ extension đổi cổng sang 47821 và nối
    /// vào cầu nối check đơn (kết nối mới nhất thắng) ⇒ cướp kênh lệnh. Cổng PHẢI nằm sẵn trong bản chép.</para>
    /// Số chỗ khớp ≠ 1 ở bất kỳ file nào ⇒ NÉM (phía gọi KHÔNG mở trình duyệt).
    /// </summary>
    internal static void VaCongMacDinh(string thuMucBanChep, int cong)
    {
        foreach (var ten in new[] { "content.js", "core.js" })
        {
            var duongDan = System.IO.Path.Combine(thuMucBanChep, ten);
            if (!System.IO.File.Exists(duongDan))
            {
                throw new InvalidOperationException(
                    $"Không vá được cổng cửa sổ xem: thiếu {ten} trong bản chép — KHÔNG mở để khỏi cướp cầu nối check đơn.");
            }

            var noiDung = System.IO.File.ReadAllText(duongDan);
            var soCho = DemLanXuatHien(noiDung, DongCongGoc);
            if (soCho != 1)
            {
                throw new InvalidOperationException(
                    $"Không vá được cổng cửa sổ xem: {ten} có {soCho} chỗ khớp \"{DongCongGoc}\" (cần đúng 1) — "
                    + "KHÔNG mở để khỏi cướp cầu nối check đơn.");
            }

            var cong_ = cong.ToString(System.Globalization.CultureInfo.InvariantCulture);
            System.IO.File.WriteAllText(duongDan, noiDung.Replace(DongCongGoc, $"const DEFAULT_PORT = {cong_};"),
                new System.Text.UTF8Encoding(false));
        }
    }

    private static int DemLanXuatHien(string noiDung, string mau)
    {
        var dem = 0;
        for (var i = noiDung.IndexOf(mau, StringComparison.Ordinal); i >= 0;
             i = noiDung.IndexOf(mau, i + mau.Length, StringComparison.Ordinal))
        {
            dem++;
        }
        return dem;
    }

    /// <summary>
    /// Dọn CẢ HAI gốc tạm của làn (bản chép extension cầu nối + Product Man) — best-effort. Dùng khi cửa sổ xem đóng:
    /// bản chép Product Man chứa <c>app-config.json</c> kèm token Hub, không để nằm lại <c>%TEMP%</c>. Bản đang bị Brave giữ khoá thì bỏ qua.
    /// </summary>
    /// <param name="gocTam">Thư mục tạm gốc (mặc định <c>%TEMP%</c>) — chỉ test truyền.</param>
    /// <param name="truocLuc">Chỉ xoá thư mục tạo TRƯỚC mốc này (UTC); null = xoá hết (đường khởi động / đường cũ).</param>
    internal static void DonBanChepCuaLan(LanCauNoi lan, string? gocTam = null, DateTime? truocLuc = null)
    {
        DonThuMucCon(System.IO.Path.Combine(gocTam ?? System.IO.Path.GetTempPath(), lan.GocTamExt), truocLuc);
        ProductManExtension.DonBanChepCuTrongTam(gocTam, lan.GocTamProductMan, truocLuc);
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
