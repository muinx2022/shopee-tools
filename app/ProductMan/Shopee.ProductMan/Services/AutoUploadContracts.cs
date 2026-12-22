namespace Shopee.Upload.Services;

/// <summary>
/// Danh sách 27 danh mục cấp 1 Shopee VN hỗ trợ "Bản mẫu nâng cao" trên trang
/// <c>https://banhang.shopee.vn/portal/product-mass/import/download</c> (đã loại 4 mục "Không hỗ trợ":
/// Ô tô, Mô tô xe máy, Voucher &amp; Dịch vụ, Deal Gần bạn).
/// </summary>
public static class ShopeeUploadCategories
{
    public static IReadOnlyList<string> All { get; } =
    [
        "Thời Trang Nữ",
        "Thời Trang Nam",
        "Sắc Đẹp",
        "Sức Khỏe",
        "Phụ Kiện Thời Trang",
        "Thiết Bị Điện Gia Dụng",
        "Giày Dép Nam",
        "Điện Thoại & Phụ Kiện",
        "Du lịch & Hành lý",
        "Túi Ví Nữ",
        "Giày Dép Nữ",
        "Túi Ví Nam",
        "Đồng Hồ",
        "Thiết Bị Âm Thanh",
        "Thực phẩm và đồ uống",
        "Chăm Sóc Thú Cưng",
        "Mẹ & Bé",
        "Thời trang trẻ em & trẻ sơ sinh",
        "Gaming & Console",
        "Cameras & Flycam",
        "Nhà cửa & Đời sống",
        "Thể Thao & Dã Ngoại",
        "Văn Phòng Phẩm",
        "Sở thích & Sưu tầm",
        "Sách & Tạp Chí",
        "Máy tính & Laptop",
        "Phụ tùng & Phụ kiện xe cơ giới",
    ];
}

/// <summary>
/// Tin tiến độ riêng của tab Upload nhiều shop, đi chung kênh câu tiến độ nhưng không hiện ra ô trạng thái.
/// <c>shop-dang</c> = shop vừa bắt đầu; <c>shop-xong</c> = shop đã có kết quả (1 = thành công).
/// </summary>
public static class AutoUploadTienDoTin
{
    public const string Dang = "\u0001shop-dang\u0001";
    public const string Xong = "\u0001shop-xong\u0001";

    public static string DangShop(string ten, string? login = null, string? accountFormId = null)
    {
        var tenSach = LamSachTruong(ten);
        var loginSach = LamSachTruong(login);
        var idSach = LamSachTruong(accountFormId);
        if (idSach.Length > 0)
            return Dang + loginSach + "\u0001" + tenSach + "\u0001" + idSach;
        return loginSach.Length == 0 ? Dang + tenSach : Dang + loginSach + "\u0001" + tenSach;
    }

    public static string XongShop(bool ok, string ten, string? login = null, string? accountFormId = null, string? tomTat = null)
    {
        var baseMsg = Xong + (ok ? "1" : "0") + "\u0001" + LamSachTruong(login) + "\u0001" + LamSachTruong(ten);
        var idSach = LamSachTruong(accountFormId);
        var tom = LamSachTomTat(tomTat);
        if (tom.Length > 0)
            return baseMsg + "\u0001" + idSach + "\u0001" + tom;
        return idSach.Length == 0 ? baseMsg : baseMsg + "\u0001" + idSach;
    }

    private static string LamSachTruong(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\u0001", " ", StringComparison.Ordinal);
    }

    private static string LamSachTomTat(string? value)
        => string.IsNullOrWhiteSpace(value) ? "" : LamSachTruong(value).Trim();

    /// <summary>true khi <paramref name="text"/> là tin riêng. <paramref name="dang"/> = đang chạy; không thì là kết quả, <paramref name="ok"/> là thành công.</summary>
    public static bool Doc(string? text, out bool dang, out bool ok, out string ten, out string login)
        => Doc(text, out dang, out ok, out ten, out login, out _, out _);

    public static bool Doc(string? text, out bool dang, out bool ok, out string ten, out string login, out string accountFormId)
        => Doc(text, out dang, out ok, out ten, out login, out accountFormId, out _);

    public static bool Doc(string? text, out bool dang, out bool ok, out string ten, out string login, out string accountFormId, out string tomTat)
    {
        dang = false;
        ok = false;
        ten = "";
        login = "";
        accountFormId = "";
        tomTat = "";
        if (string.IsNullOrEmpty(text)) return false;
        if (text.StartsWith(Dang, StringComparison.Ordinal))
        {
            dang = true;
            var restDang = text[Dang.Length..];
            var catDang = restDang.IndexOf('\u0001');
            if (catDang >= 0)
            {
                login = restDang[..catDang];
                var sauLogin = restDang[(catDang + 1)..];
                var catId = sauLogin.IndexOf('\u0001');
                if (catId >= 0)
                {
                    ten = sauLogin[..catId];
                    accountFormId = sauLogin[(catId + 1)..];
                }
                else
                {
                    ten = sauLogin;
                }
            }
            else
            {
                ten = restDang;
            }
            return true;
        }
        if (!text.StartsWith(Xong, StringComparison.Ordinal)) return false;
        var rest = text[Xong.Length..];
        var cat = rest.IndexOf('\u0001');
        if (cat < 1 || rest.IndexOf('\u0001', cat + 1) < 0) return false;
        ok = rest[0] == '1';
        var cat2 = rest.IndexOf('\u0001', cat + 1);
        login = rest[(cat + 1)..cat2];
        var sauTen = rest[(cat2 + 1)..];
        var cat3 = sauTen.IndexOf('\u0001');
        if (cat3 >= 0)
        {
            ten = sauTen[..cat3];
            var sauId = sauTen[(cat3 + 1)..];
            var cat4 = sauId.IndexOf('\u0001');
            if (cat4 >= 0)
            {
                accountFormId = sauId[..cat4];
                tomTat = sauId[(cat4 + 1)..];
            }
            else
            {
                accountFormId = sauId;
            }
        }
        else
        {
            ten = sauTen;
        }
        return true;
    }
}

/// <summary>Một shop được người dùng chọn trong form Auto Upload.</summary>
public sealed record AutoUploadShopTarget(
    string AccountFormId,
    string Label,
    string? PmShopLogin,
    string? ShopeeLogin,
    long? ShopeeShopId,
    string? HubShopName,
    string? Sheet,
    bool SheetClearedByUser = false);

/// <summary>Cấu hình lượt Auto Upload mà người dùng vừa chốt trên form Upload sản phẩm.</summary>
public sealed record AutoUploadPlan(
    long AccountId,
    string AccountEmail,
    string WorkbookPath,
    bool SingleSheetMode,
    string? SharedSheet,
    int FromRow,
    int ToRow,
    string CategoryName,
    bool DropOutOfStock,
    int StockPerVariation,
    IReadOnlyList<AutoUploadShopTarget> Shops);

/// <summary>Kết quả bước ghép &amp; xuất Excel cho một shop trong lượt Auto Upload.</summary>
public sealed record AutoUploadShopExportResult(
    bool Ok,
    IReadOnlyList<string> Files,
    string Summary,
    bool NothingToUpload = false);

/// <summary>
/// Phiên xuất / ghép Excel của Product Man chạy kèm lượt Auto Upload:
/// đọc sẵn các sheet từ file Excel nguồn 1 lần (<see cref="PrepareAsync"/>), ghép với file bản mẫu vừa tải của từng shop
/// (<see cref="ExportShopAsync"/>) và đánh dấu "đã export xlsx" sau khi upload xong (<see cref="MarkShopUploaded"/>).
/// </summary>
public interface IAutoUploadRunner
{
    /// <summary>Thư mục xuất file của Product Man (dùng làm gốc tạo thư mục tạm tải bản mẫu).</summary>
    string ExportDirectory { get; }

    /// <summary>Kiểm cấu hình (Hub, thư mục xuất, ảnh bảng size) và đọc sẵn toàn bộ sheet cần thiết của file Excel nguồn. Trả null = sẵn sàng; khác null = câu lỗi.</summary>
    Task<string?> PrepareAsync(CancellationToken ct = default);

    /// <summary>Ghép file Excel nguồn + bản mẫu <paramref name="templatePath"/> vừa tải cho <paramref name="shop"/> bằng đúng lõi <c>MassUploadExporter</c>.</summary>
    Task<AutoUploadShopExportResult> ExportShopAsync(
        AutoUploadShopTarget shop,
        string templatePath,
        long? verifiedShopeeShopId,
        Action<string>? onProgress,
        CancellationToken ct = default);

    /// <summary>Đánh dấu shop đã hoàn tất xuất &amp; upload (tự bỏ tick ở lần mở form Auto Upload sau).</summary>
    void MarkShopUploaded(string accountFormId);
}
