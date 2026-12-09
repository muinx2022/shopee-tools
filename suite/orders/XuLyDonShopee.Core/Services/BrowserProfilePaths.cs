namespace XuLyDonShopee.Core.Services;

/// <summary>
/// Tính đường dẫn thư mục hồ sơ (user-data-dir) persistent của trình duyệt cho từng tài khoản.
/// Hàm thuần (không IO) nên test được dễ dàng.
/// </summary>
public static class BrowserProfilePaths
{
    /// <summary>
    /// Thư mục user-data-dir persistent RIÊNG cho một tài khoản trên một trình duyệt cụ thể, nằm trong
    /// &lt;baseDir&gt;/profiles/&lt;id&gt;-&lt;browserKind&gt; (vd <c>profiles/12-chrome</c>, <c>profiles/12-brave</c>).
    /// Tách theo <paramref name="browserKind"/> để mỗi trình duyệt giữ một hồ sơ/fingerprint riêng — đổi
    /// trình duyệt = phiên sạch, đăng nhập lại. <paramref name="browserKind"/> được chuẩn hóa (trim +
    /// lowercase) cho an toàn tên thư mục.
    /// </summary>
    public static string ForAccount(string baseDir, long accountId, string browserKind)
    {
        var kind = (browserKind ?? string.Empty).Trim().ToLowerInvariant();
        return System.IO.Path.Combine(baseDir, "profiles",
            $"{accountId.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{kind}");
    }

    /// <summary>
    /// Hồ sơ RIÊNG cho cửa sổ xem (làn <see cref="LanCauNoi.Xem"/>): <c>&lt;baseDir&gt;/profiles/xem/&lt;id&gt;-&lt;kind&gt;</c>.
    /// <b>Vì sao KHÔNG phải <c>profiles/&lt;id&gt;-brave-xem</c>:</b> bộ lọc giết trình duyệt
    /// (<see cref="BrowserProfileGuard.BuildProcessFilter(string, bool)"/>) so <c>-like '*&lt;hồ sơ&gt;*'</c> — CHỨA CHUỖI — nên
    /// hồ sơ có hậu tố sẽ bị mẫu của hồ sơ chính khớp trúng và bị giết nhầm. Đặt dưới thư mục <c>xem</c> thì đường chính
    /// (<c>profiles\12-brave</c>) không là chuỗi con của đường xem và ngược lại. Vẫn nằm dưới <c>profiles</c> vì
    /// <see cref="ProfileJanitor.XoaModelAiOnDevice"/> cần đoạn đó.
    /// </summary>
    public static string ForAccountXem(string baseDir, long accountId, string browserKind)
    {
        var kind = (browserKind ?? string.Empty).Trim().ToLowerInvariant();
        return System.IO.Path.Combine(baseDir, "profiles", "xem",
            $"{accountId.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{kind}");
    }
}
