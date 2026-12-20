using System.Globalization;
using System.Linq;
using XuLyDonShopee.Core.Data;

namespace XuLyDonShopee.Core.Services;

/// <summary>
/// <b>Ba loại chương trình khuyến mãi của tab Marketing ("KM của Shop")</b> — mỗi loại có một CẶP MỐC CHẠY
/// riêng trong <c>km_config</c>.
/// <para>Giá trị số CỐ ĐỊNH: không đổi thứ tự vì bảng/test phụ thuộc vào nó.</para>
/// </summary>
public enum LoaiChuongTrinh
{
    /// <summary>Chương Trình Của Shop — chạy cả ngày [0, 24), bắt đầu từ ngày mai (D+1) → D+1+180. Xem <c>flow-km.js</c>.</summary>
    ChuongTrinhShop = 0,

    /// <summary>Combo Khuyến Mãi — chạy cả ngày [0, 24), bắt đầu từ ngày mai (D+1) → D+1+180. Xem <c>flow-combo.js</c>.</summary>
    Combo = 1,

    /// <summary>Flash Sale Của Shop — chạy cả ngày [0, 23), hạn bắt đầu shop mới 22:15 (Shopee đóng đăng ký D+1 quanh ~22:50), chu kỳ CỨNG 1 ngày. Xem <c>flow-flashsale.js</c>.</summary>
    FlashSale = 2,
}

/// <summary>
/// <b>Lịch chạy tự động của tab Marketing (KM · Combo · Flash Sale)</b> — TOÀN BỘ là hàm thuần, không đụng đồng
/// hồ hệ thống, không đụng trình duyệt: mọi hàm nhận <c>bayGio</c> từ ngoài.
/// <para><b>Từ 15/12/2026 — TÁCH HẲN KHỎI CHECK ĐƠN (làn Marketing, cổng 47823):</b> không còn khung đêm 01–04h,
/// không còn nhường khung check đơn, không còn cắt gói Flash theo khe nghỉ check đơn. Cả 3 vòng chạy CẢ NGÀY:
/// KM &amp; Combo đặt bắt đầu từ <b>NGÀY MAI (<c>D+1</c>)</b> tới <c>D+1 + 180</c> nên bắt đầu vào bất kỳ giờ nào
/// trong ngày cũng không bao giờ trôi mốc quá khứ dù chạy nhiều giờ; Flash Sale chạy liền mạch cho tới hạn
/// <c>22:15</c> của Shopee.</para>
/// </summary>
public static class KmLichTuDong
{
    /// <summary>Giờ MỞ / ĐÓNG khung "Chương Trình Của Shop" — CẢ NGÀY <c>[0, 24)</c>.</summary>
    public const int GioMoKhung = 0;
    public const int GioDongKhung = 24;

    /// <summary>Giờ MỞ / ĐÓNG khung "Combo Khuyến Mãi" — CẢ NGÀY <c>[0, 24)</c>.</summary>
    public const int GioMoKhungCombo = 0;
    public const int GioDongKhungCombo = 24;

    /// <summary>
    /// Giờ MỞ / ĐÓNG khung "Flash Sale Của Shop" — CẢ NGÀY <c>[0, 23)</c>.
    /// <para>Hạn bắt đầu shop mới là <see cref="PhutHanChotBatDauShopMoiFlash"/> = 22:15 vì Shopee đóng đăng ký
    /// cho ngày <c>D+1</c> quanh ~22:50.</para>
    /// </summary>
    public const int GioMoKhungFlashSale = 0;
    public const int GioDongKhungFlashSale = 23;

    /// <summary>
    /// <b>Phút trong ngày mà lượt Flash Sale THÔI BẮT ĐẦU SHOP MỚI</b> — <c>22:15</c>.
    /// Shopee đóng đăng ký cho ngày <c>D+1</c> quanh ~22:50; đệm 35 phút cho một shop 8 khung (~32–36 phút).
    /// Chỉ chặn shop MỚI, không cắt ngang shop đang chạy dở.
    /// </summary>
    public const int PhutHanChotBatDauShopMoiFlash = 22 * 60 + 15;

    /// <summary>
    /// <b>GIÃN CÁCH tối thiểu giữa hai lần THỬ tự động</b>, tính bằng PHÚT — <c>30</c>.
    /// Chặn nhịp đồng hồ 60 giây mở Brave liên tục mỗi phút khi lượt trước hỏng nhanh (SSO đỏ, captcha, lỗi shop đầu).
    /// </summary>
    public const int PhutGianCachThu = 30;

    /// <summary>Giãn cách tối thiểu giữa hai lần mở lượt Flash Sale tự động (phút) — cùng giá trị <see cref="PhutGianCachThu"/>.</summary>
    public const int PhutGianCachGoiFlash = PhutGianCachThu;

    /// <summary><b>TRẦN số lần mở lượt tự động trong một ngày cho MỘT tài khoản — KM &amp; Combo</b> (<c>5</c>, đếm theo từng loại, reset khi sang ngày mới).</summary>
    public const int TranLuotThuMoiNgayKmCombo = 5;

    /// <summary><b>TRẦN số lần mở lượt Flash Sale trong một ngày cho MỘT tài khoản</b> (<c>10</c>, reset khi sang ngày mới).</summary>
    public const int TranGoiThuMoiNgayFlash = 10;

    /// <summary><b>Chu kỳ CỨNG của vòng Flash Sale</b>: <c>1</c> = mỗi ngày một lượt.</summary>
    public const int SoNgayChuKyFlash = 1;

    /// <summary><b>ĐỘ DÀI khoảng chương trình KM &amp; Combo, tính bằng NGÀY</b> — 180 ngày (trần của Shopee).</summary>
    public const int SoNgayDatTruoc = 180;

    /// <summary>Thời lượng ước tính một shop chiếm của vòng (phút) để tính biên an mốc bắt đầu.</summary>
    public const int ThoiLuongMoiShopUocTinh = 8;

    /// <summary>Sàn biên an mốc bắt đầu (phút).</summary>
    public const int BienAnMocBatDauToiThieu = 15;

    /// <summary>Công tắc an toàn của vòng Combo — tắt gấp bằng 1 dòng khi DOM Shopee đổi.</summary>
    public const bool ComboSanSang = true;

    /// <summary>Công tắc an toàn của vòng Flash Sale — tắt gấp bằng 1 dòng khi DOM Shopee đổi.</summary>
    public const bool FlashSanSang = true;

    /// <summary>Trần số shop mỗi lượt Combo (0 = không giới hạn).</summary>
    public const int TranShopLuotCombo = 0;

    /// <summary>Trần số shop mỗi lượt Flash Sale (0 = không giới hạn).</summary>
    public const int TranShopLuotFlash = 0;

    /// <summary>PURE — bảng khung giờ của từng loại chương trình.</summary>
    public static (int Mo, int Dong) Khung(LoaiChuongTrinh loai) => loai switch
    {
        LoaiChuongTrinh.ChuongTrinhShop => (GioMoKhung, GioDongKhung),
        LoaiChuongTrinh.Combo => (GioMoKhungCombo, GioDongKhungCombo),
        LoaiChuongTrinh.FlashSale => (GioMoKhungFlashSale, GioDongKhungFlashSale),
        _ => throw new ArgumentOutOfRangeException(nameof(loai), loai, "Loại chương trình không biết."),
    };

    /// <summary>PURE — tên loại chương trình đúng như Shopee gọi.</summary>
    public static string TenLoai(LoaiChuongTrinh loai) => loai switch
    {
        LoaiChuongTrinh.ChuongTrinhShop => "Chương Trình Của Shop",
        LoaiChuongTrinh.Combo => "Combo Khuyến Mãi",
        LoaiChuongTrinh.FlashSale => "Flash Sale",
        _ => throw new ArgumentOutOfRangeException(nameof(loai), loai, "Loại chương trình không biết."),
    };

    /// <summary>
    /// <b>PURE — ngày MỞ ĐẦU khoảng chương trình KM / Combo</b>: <b>NGÀY MAI (<c>bayGio.Date + 1</c>)</b>.
    /// <para>Đặt từ ngày mai để vòng KM/Combo chạy ở BẤT KỲ giờ nào trong ngày (00:00–23:59) với giờ mặc định
    /// 09:30 / 11:00 thì mốc bắt đầu luôn cách hiện tại ≥ 9,5 tiếng, không bao giờ quá khứ hoặc trôi qua giữa vòng
    /// khi tài khoản có nhiều shop.</para>
    /// </summary>
    public static DateTime NgayBatDau(DateTime bayGio) => bayGio.Date.AddDays(1);

    /// <summary>
    /// <b>PURE — ngày ĐÓNG khoảng chương trình KM / Combo từ một ngày bắt đầu đã biết</b>:
    /// <c>ngayBatDau.Date + <see cref="SoNgayDatTruoc"/></c>.
    /// </summary>
    public static DateTime NgayKetThucTuNgayBatDau(DateTime ngayBatDau) => ngayBatDau.Date.AddDays(SoNgayDatTruoc);

    /// <summary>
    /// <b>PURE — ngày ĐÓNG khoảng chương trình KM / Combo</b>: <c>NgayBatDau(bayGio) + <see cref="SoNgayDatTruoc"/></c>
    /// (<c>D+1</c> → <c>D+1 + 180</c>, đúng trần 180 ngày của Shopee).
    /// </summary>
    public static DateTime NgayKetThuc(DateTime bayGio) => NgayKetThucTuNgayBatDau(NgayBatDau(bayGio));

    /// <summary><b>PURE — NGÀY ĐÍCH của một lượt Flash Sale: ngày BẮT ĐẦU LƯỢT + 1 (<c>D+1</c>).</b></summary>
    public static DateTime NgayDichFlash(DateTime bayGio) => bayGio.Date.AddDays(1);

    /// <summary>PURE — đọc chuỗi giờ <c>"HH:mm"</c> thành <see cref="TimeSpan"/>; <c>null</c> = sai định dạng.</summary>
    public static TimeSpan? DocGio(string? s)
        => TimeSpan.TryParseExact(s ?? string.Empty, @"hh\:mm", CultureInfo.InvariantCulture, out var t)
            ? t
            : null;

    /// <summary>PURE — biên an của mốc bắt đầu theo số shop của lượt.</summary>
    public static TimeSpan BienAnMocBatDau(int soShop)
        => TimeSpan.FromMinutes(Math.Max(BienAnMocBatDauToiThieu, Math.Max(0, soShop) * ThoiLuongMoiShopUocTinh));

    /// <summary>PURE — số shop lượt này thực sự sẽ chạy sau khi áp trần giai đoạn thử (nếu có).</summary>
    public static int SoShopSeChay(int soShop, LoaiChuongTrinh loai)
    {
        var tong = Math.Max(0, soShop);
        var tran = TranShopCua(loai);
        return tran > 0 ? Math.Min(tong, tran) : tong;
    }

    /// <summary>PURE — trần số shop mỗi lượt của đúng loại đó (<c>0</c> = không giới hạn).</summary>
    public static int TranShopCua(LoaiChuongTrinh loai) => loai switch
    {
        LoaiChuongTrinh.Combo => TranShopLuotCombo,
        LoaiChuongTrinh.FlashSale => TranShopLuotFlash,
        _ => 0,
    };

    /// <summary>PURE — trần số lượt mở tự động mỗi ngày cho một tài khoản theo loại.</summary>
    public static int TranLuotThuMoiNgay(LoaiChuongTrinh loai) => loai switch
    {
        LoaiChuongTrinh.FlashSale => TranGoiThuMoiNgayFlash,
        _ => TranLuotThuMoiNgayKmCombo,
    };

    /// <summary>
    /// Kiểm tra xem một lượt KM hoặc Combo có nên ghi mốc chạy cuối (<c>LanChayCuoi</c> / <c>ComboLanChayCuoi</c>) hay không.
    /// <para><b>KHÔNG ghi mốc</b> nếu vòng bị cắt dở vì Captcha, lỗi, mốc bắt đầu trôi qua, chạm trần thử, hoặc còn
    /// shop chưa chạy — tiến độ shop đã xong được giữ lại để lượt kế chạy tiếp phần còn lại.</para>
    /// </summary>
    public static bool NenGhiMoc(KetQuaKm kq)
    {
        if (kq.Captcha
            || kq.Loi is not null
            || kq.NhuongChoCheckDon
            || kq.MocBatDauDaTroiQua is not null
            || kq.TranThuDaCham > 0
            || (!kq.HetKhung && kq.SoShopChuaChay > 0))
        {
            return false;
        }

        if (kq.SoTao > 0) return true;

        return !kq.HetKhung
            && kq.Shops.Count > 0
            && kq.SoShopChuaChay == 0
            && kq.SoHong == 0
            && kq.SoBoQua > 0
            && kq.Shops.All(s => s.DaTao || s.BoQua is not null);
    }

    /// <summary>PURE — vòng tự động của loại này có đang bật (và sẵn sàng) không.</summary>
    public static bool VongBat(KmConfig cf, LoaiChuongTrinh loai) => loai switch
    {
        LoaiChuongTrinh.ChuongTrinhShop => cf.TuDong,
        LoaiChuongTrinh.Combo => cf.ComboBat && ComboSanSang,
        LoaiChuongTrinh.FlashSale => cf.FlashBat && FlashSanSang,
        _ => false,
    };

    /// <summary>PURE — mốc tạo được gần nhất của đúng vòng đó.</summary>
    public static DateTime? MocChayCuoiCua(KmConfig cf, LoaiChuongTrinh loai) => loai switch
    {
        LoaiChuongTrinh.ChuongTrinhShop => cf.LanChayCuoi,
        LoaiChuongTrinh.Combo => cf.ComboLanChayCuoi,
        LoaiChuongTrinh.FlashSale => cf.FlashLanChayCuoi,
        _ => null,
    };

    /// <summary>PURE — mốc bắt đầu thử tự động gần nhất của đúng vòng đó.</summary>
    public static DateTime? MocThuCua(KmConfig cf, LoaiChuongTrinh loai) => loai switch
    {
        LoaiChuongTrinh.ChuongTrinhShop => cf.LanThuTuDong,
        LoaiChuongTrinh.Combo => cf.ComboLanThuTuDong,
        LoaiChuongTrinh.FlashSale => cf.FlashLanThuTuDong,
        _ => null,
    };

    /// <summary>Đang trong khung chạy của loại chương trình đó (mốc ĐÓNG không thuộc khung).</summary>
    public static bool TrongKhung(DateTime bayGio, LoaiChuongTrinh loai)
    {
        var (mo, dong) = Khung(loai);
        return bayGio.Hour >= mo && bayGio.Hour < dong;
    }

    /// <summary>PURE — chu kỳ (số ngày) giữa hai lượt của đúng vòng đó (Flash cứng 1 ngày; KM/Combo theo <c>cf.SoNgay</c> ≥ 1).</summary>
    public static int SoNgayChuKy(KmConfig cf, LoaiChuongTrinh loai)
        => loai == LoaiChuongTrinh.FlashSale ? SoNgayChuKyFlash : Math.Max(1, cf.SoNgay);

    /// <summary>PURE — mốc sớm nhất được phép chạy lượt kế của <paramref name="loai"/>.</summary>
    public static DateTime MocChayKe(KmConfig cf, DateTime bayGio, LoaiChuongTrinh loai)
    {
        if (MocChayCuoiCua(cf, loai) is not DateTime cuoi)
        {
            return KhungGanNhat(bayGio, loai);
        }
        var moc = cuoi.Date.AddDays(SoNgayChuKy(cf, loai)).AddHours(Khung(loai).Mo);
        return moc < bayGio ? KhungGanNhat(bayGio, loai) : moc;
    }

    private static DateTime KhungGanNhat(DateTime bayGio, LoaiChuongTrinh loai)
    {
        if (TrongKhung(bayGio, loai)) { return bayGio; }
        var homNay = bayGio.Date.AddHours(Khung(loai).Mo);
        return bayGio < homNay ? homNay : bayGio.Date.AddDays(1).AddHours(Khung(loai).Mo);
    }

    /// <summary>
    /// <b>PURE — có tới giờ chạy lượt KM / Combo tự động ngay bây giờ không.</b>
    /// Bốn điều kiện: (1) vòng đang bật; (2) đang trong khung [0, 24); (3) cách lần thử gần nhất ≥
    /// <see cref="PhutGianCachThu"/> phút (tránh spam khi lượt trước hỏng nhanh); (4) chưa chạy lần nào hoặc đã
    /// đủ chu kỳ <c>SoNgay</c> tính theo ngày lịch kể từ <see cref="MocChayCuoiCua"/>.
    /// </summary>
    public static bool DenGioChay(KmConfig cf, DateTime bayGio, LoaiChuongTrinh loai)
    {
        if (loai == LoaiChuongTrinh.FlashSale) { return DenGioGoiFlash(cf, bayGio); }
        if (!VongBat(cf, loai)) { return false; }
        if (!TrongKhung(bayGio, loai)) { return false; }
        if (MocThuCua(cf, loai) is DateTime thu && (bayGio - thu).TotalMinutes < PhutGianCachThu)
        {
            return false;
        }
        if (MocChayCuoiCua(cf, loai) is not DateTime cuoi) { return true; }
        return bayGio.Date >= cuoi.Date.AddDays(SoNgayChuKy(cf, loai));
    }

    /// <summary>
    /// <b>PURE — có được phép mở lượt Flash Sale tự động ngay bây giờ không.</b>
    /// Năm điều kiện: (1) vòng đang bật; (2) trong khung <c>[0, 23)</c> (không còn cấm 01–04h);
    /// (3) trước hạn <c>22:15</c>; (4) cách lần thử gần nhất ≥ <see cref="PhutGianCachGoiFlash"/> phút;
    /// (5) hôm nay chưa xong trọn (<c>FlashLanChayCuoi?.Date != bayGio.Date</c>).
    /// </summary>
    public static bool DenGioGoiFlash(KmConfig cf, DateTime bayGio)
    {
        if (!VongBat(cf, LoaiChuongTrinh.FlashSale)) { return false; }
        if (!TrongKhung(bayGio, LoaiChuongTrinh.FlashSale)) { return false; }
        if (!ConDuocBatDauShopMoi(bayGio, HanChotLuotTuDong(bayGio, LoaiChuongTrinh.FlashSale))) { return false; }
        if (MocThuCua(cf, LoaiChuongTrinh.FlashSale) is DateTime thu
            && (bayGio - thu).TotalMinutes < PhutGianCachGoiFlash)
        {
            return false;
        }
        if (MocChayCuoiCua(cf, LoaiChuongTrinh.FlashSale) is DateTime cuoi && cuoi.Date == bayGio.Date)
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// <b>HẠN CHÓT bắt đầu shop mới của một lượt TỰ ĐỘNG</b>:
    /// <list type="bullet">
    /// <item><b>Flash Sale</b>: <c>22:15</c> cùng ngày (hạn thật của Shopee đóng đăng ký D+1 quanh ~22:50).</item>
    /// <item><b>KM &amp; Combo</b>: <c>null</c> — chạy cả ngày tới hết danh sách shop, không bị cắt giờ.</item>
    /// </list>
    /// </summary>
    public static DateTime? HanChotLuotTuDong(DateTime bayGio, LoaiChuongTrinh loai)
        => loai == LoaiChuongTrinh.FlashSale
            ? bayGio.Date.AddMinutes(PhutHanChotBatDauShopMoiFlash)
            : null;

    /// <summary>PURE — còn được bắt đầu shop mới không (<c>hanChot == null</c> ⇒ luôn được).</summary>
    public static bool ConDuocBatDauShopMoi(DateTime bayGio, DateTime? hanChot)
        => hanChot is not DateTime han || bayGio < han;

    /// <summary>PURE — máy này có phải máy chủ trì của lịch KM tài khoản đó không.</summary>
    public static bool LaMayChuTri(string? ownerMachine, string? mayNay)
    {
        var chuTri = ownerMachine?.Trim() ?? "";
        var toi = mayNay?.Trim() ?? "";
        if (chuTri.Length == 0) { return true; }
        if (toi.Length == 0) { return false; }
        return string.Equals(chuTri, toi, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>PURE — nhãn người đọc được của một id máy: <c>"Máy kho 2 (3f8a91)"</c> hoặc <c>"3f8a91"</c>.</summary>
    public static string NhanMay(string? machineId, string? tenMay)
    {
        var id = machineId?.Trim() ?? "";
        if (id.Length == 0) { return ""; }

        var loi = id.Split(':')[0];
        var ngan = loi.Length <= 6 ? loi : loi[..6];
        var ten = tenMay?.Trim() ?? "";
        return ten.Length == 0 ? ngan : $"{ten} ({ngan})";
    }
}
