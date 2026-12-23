namespace XuLyDonShopee.Core.Services;

/// <summary>
/// "Làn" cầu nối extension: bộ cổng WebSocket + thư mục tạm + dấu giết trình duyệt đi chung với nhau. Có hai làn để
/// cửa sổ XEM (Mở list shop / Mở shop, hồ sơ Brave thứ hai) chạy SONG SONG với check đơn mà không dẫm nhau:
/// <list type="bullet">
/// <item><see cref="Chinh"/> — check đơn + mọi lát cắt (cổng 47821, thư mục tạm <c>shopee-orders-bridge</c>…): giữ
/// NGUYÊN từng byte so với trước khi có làn.</item>
/// <item><see cref="Xem"/> — cửa sổ xem (cổng 47822 vá thẳng vào bản chép extension, xem
/// <see cref="OrdersBridgeLauncher.VaCongMacDinh"/>).</item>
/// </list>
/// <para><b>LUẬT:</b> tên gốc tạm + dấu giết của làn Xem TUYỆT ĐỐI không chứa <c>shopee-orders</c>. Làn Chính giết theo
/// chuỗi đó trong dòng lệnh trình duyệt (<see cref="BrowserProfileGuard"/>) — dòng lệnh cửa sổ xem mà chứa nó là bị
/// check đơn giết nhầm.</para>
/// </summary>
/// <param name="Ten">Tên làn (log/chẩn đoán).</param>
/// <param name="Cong">Cổng WebSocket của làn.</param>
/// <param name="GocTamExt">Tên thư mục gốc (dưới <c>%TEMP%</c>) chứa các bản chép extension cầu nối.</param>
/// <param name="TienToBanChep">Tiền tố tên mỗi bản chép (ghép GUID).</param>
/// <param name="GocTamProductMan">Tên thư mục gốc chứa các bản chép extension Product Man.</param>
/// <param name="DauGiet">Chuỗi trong dòng lệnh trình duyệt để giết MỌI cửa sổ của làn (dù khác hồ sơ).</param>
public sealed record LanCauNoi(string Ten, int Cong, string GocTamExt, string TienToBanChep,
    string GocTamProductMan, string DauGiet)
{
    /// <summary>Làn check đơn — trùng đúng các hằng cũ (cổng 47821, <c>shopee-orders-bridge</c>, <c>shopee-seller-sync-bridge</c>).</summary>
    public static readonly LanCauNoi Chinh = new("chinh", OrdersBridgeChannel.BridgePort,
        "shopee-orders-bridge", "shopee-orders-", "shopee-seller-sync-bridge", "shopee-orders");

    /// <summary>Làn cửa sổ xem — cổng cố định 47822, tên tạm KHÔNG chứa <c>shopee-orders</c>.</summary>
    public static readonly LanCauNoi Xem = new("xem", 47822,
        "od-ho-so-xem-ext", "ext-", "od-ho-so-xem-sync", "od-ho-so-xem");

    /// <summary>Làn Marketing (KM / Combo / Flash Sale) — cổng cố định 47823, tên tạm KHÔNG chứa <c>shopee-orders</c> hay <c>od-ho-so-xem</c>.</summary>
    public static readonly LanCauNoi Marketing = new("marketing", 47823,
        "od-ho-so-mkt-ext", "mkt-", "od-ho-so-mkt-sync", "od-ho-so-mkt");

    /// <summary>Tiền tố tên làn worker của lượt tự động nhiều tiến trình (<c>xem-viec-1</c>…).</summary>
    public const string TienToTenWorker = "xem-viec-";

    /// <summary>Tiền tố tên làn worker Marketing chạy song song (<c>mkt-viec-1</c>…).</summary>
    public const string TienToTenMarketingWorker = "mkt-viec-";

    /// <summary>
    /// Làn worker slot <paramref name="slot"/> (từ 1): cổng <c>47830 + slot</c> (slot 1 → 47831),
    /// gốc tạm riêng vì <c>PrepareFreshExtensionCopy</c> xoá hết thư mục con của gốc tạm lúc mở.
    /// Dấu giết riêng — không dùng dấu chung <c>od-ho-so-xem</c> (sẽ giết anh em).
    /// </summary>
    public static LanCauNoi XemWorker(int slot)
    {
        if (slot < 1) throw new ArgumentOutOfRangeException(nameof(slot));
        var s = slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // Gốc tạm / dấu giết KHÔNG chứa "od-ho-so-xem": bộ lọc giết làn Xem so CHỨA CHUỖI, thư mục tạm worker
        // mà chứa dấu đó thì mở lại hồ sơ xem sẽ giết Brave worker.
        return new LanCauNoi(TienToTenWorker + s, 47830 + slot,
            "od-xv-w" + s + "-ext", "xw" + s + "-", "od-xv-w" + s + "-sync", "od-xv-w" + s);
    }

    /// <summary>
    /// Làn worker Marketing slot <paramref name="slot"/> (từ 1): cổng <c>47840 + slot</c> (slot 1 → 47841),
    /// gốc tạm và dấu giết riêng để chạy song song nhiều Subaccount Marketing mà không giết nhầm nhau hay đụng
    /// Check đơn (<c>shopee-orders</c>), cửa sổ xem (<c>od-ho-so-xem</c>) hoặc làn Marketing đơn (<c>od-ho-so-mkt</c>).
    /// </summary>
    public static LanCauNoi MarketingWorker(int slot)
    {
        if (slot < 1) throw new ArgumentOutOfRangeException(nameof(slot));
        var s = slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new LanCauNoi(TienToTenMarketingWorker + s, 47840 + slot,
            "od-mkt-w" + s + "-ext", "mw" + s + "-", "od-mkt-w" + s + "-sync", "od-mkt-w" + s);
    }

    /// <summary>Cửa sổ xem chính hoặc làn worker — được ghi <c>appDriveKey</c> / <c>deleteCheck</c> / cờ xoá. Làn Chính và Marketing thì không.</summary>
    public static bool LaCuaSoXem(LanCauNoi? lan)
        => lan is not null && (ReferenceEquals(lan, Xem) || lan.Ten.StartsWith(TienToTenWorker, StringComparison.Ordinal)
            || lan.Equals(Xem));
}
