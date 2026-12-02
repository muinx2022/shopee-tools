using System;
using CommunityToolkit.Mvvm.ComponentModel;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// Một dòng lưới tab "Shops": tên Shop (hiển thị) + số đơn đã Chuẩn bị hàng của ngày đang lọc + ba cột số sản
/// phẩm của chương trình khuyến mãi (KM · Combo · Flash Sale, cũng theo ngày đang lọc). Tick xong nằm
/// <b>trong từng ô action</b> (không còn một dấu V đầu hàng cho cả dòng).
/// <para>
/// Là LỚP quan sát được (không còn <c>record</c> bất biến) vì các cờ tiến độ đổi TẠI CHỖ trong lúc chạy — dựng
/// lại dòng mỗi lần đổi cờ sẽ làm lưới nháy. Kéo theo: hết value-equality, so sánh dòng là so THAM CHIẾU.
/// </para>
/// </summary>
public sealed partial class ShopPrepareRow : ObservableObject
{
    /// <param name="shopName">Tên hiển thị ở cột "Shop" (<c>account_shops.shop_name</c>, thiếu thì chính login).</param>
    /// <param name="shopLogin">KHÓA shop (<c>account_shops.shop_login</c> = khóa <c>prepare_daily</c>) — dùng để khớp
    /// nhãn shop mà phiên báo về; KHÁC <paramref name="shopName"/> khi shop có tên hiển thị riêng.</param>
    /// <param name="preparedCount">Số đơn đã Chuẩn bị hàng trong ngày đang lọc.</param>
    /// <param name="kmSoSanPham">Số sản phẩm nạp vào chương trình "KM của Shop" trong ngày đang lọc —
    /// <c>null</c> = hôm đó KHÔNG chạy loại này (xem <see cref="KmSoSanPham"/>).</param>
    /// <param name="comboSoSanPham">Như trên, cho "Combo Khuyến Mãi".</param>
    /// <param name="flashSoSanPham">Như trên, cho "Flash Sale Của Shop".</param>
    /// <param name="tongSoSp">Số sản phẩm hiện có trong shop (xxx).</param>
    /// <param name="gioiHanSp">Giới hạn sản phẩm của shop (yyy).</param>
    public ShopPrepareRow(string shopName, string shopLogin, int preparedCount,
        int? kmSoSanPham = null, int? comboSoSanPham = null, int? flashSoSanPham = null,
        int? tongSoSp = null, int? gioiHanSp = null)
    {
        ShopName = shopName;
        ShopLogin = shopLogin;
        PreparedCount = preparedCount;
        KmSoSanPham = kmSoSanPham;
        ComboSoSanPham = comboSoSanPham;
        FlashSoSanPham = flashSoSanPham;
        TongSoSp = tongSoSp;
        GioiHanSp = gioiHanSp;
    }

    /// <summary>Tên shop (không đổi trong đời dòng).</summary>
    public string ShopName { get; }

    /// <summary>Số sản phẩm hiện có trong shop (xxx).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShopHienThi))]
    private int? _tongSoSp;

    /// <summary>Giới hạn sản phẩm của shop (yyy).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShopHienThi))]
    private int? _gioiHanSp;

    /// <summary>
    /// Chuỗi hiển thị ở cột "Tên shop": Tên shop (Tổng số sp: xxx / yyy).
    /// </summary>
    public string ShopHienThi
    {
        get
        {
            var sp = TongSoSp.HasValue ? TongSoSp.Value.ToString() : "—";
            var limit = GioiHanSp.HasValue ? GioiHanSp.Value.ToString() : "—";
            return $"{ShopName} (Tổng số sp: {sp} / {limit})";
        }
    }

    /// <summary>Khóa shop dùng khớp với nhãn phiên báo về (không đổi trong đời dòng).</summary>
    public string ShopLogin { get; }

    /// <summary>Số đơn đã Chuẩn bị hàng của ngày đang lọc.</summary>
    [ObservableProperty]
    private int _preparedCount;

    /// <summary>Shop này đã được kiểm tra XONG trong lượt chạy check đơn hiện tại (kể cả lỗi/bỏ qua) —
    /// nguồn tick ô <b>Chuẩn bị hàng</b>. Xóa sạch khi lượt check đơn mới bắt đầu (phiên đọc lại danh sách shop
    /// với <c>luotChayMoi</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTick))]
    private bool _daKiemTra;

    /// <summary>Đang check chính shop này (chữ "đang kiểm tra…" thay cho số + tick ô Chuẩn bị hàng).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTick))]
    private bool _isChecking;

    /// <summary>Shop đang có banner lỗi địa chỉ chưa đóng (X) — hiện dấu X đỏ ở cột hẹp trước tên shop.
    /// Bền tới khi user bấm Đóng trên banner (không theo vòng chạy). Không tranh chỗ với tick ô Chuẩn bị hàng.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoiDiaChi))]
    private bool _coLoiDiaChi;

    /// <summary>Hiện dấu X đỏ lỗi địa chỉ ở cột đầu — độc lập với đang check / tick ô Chuẩn bị hàng
    /// (hai chỗ khác nhau, không còn chồng icon).</summary>
    public bool ShowLoiDiaChi => CoLoiDiaChi;

    /// <summary>Tick ô <b>Chuẩn bị hàng</b>: đã check xong shop này và không còn đang check.
    /// Lỗi địa chỉ hiện X ở cột đầu, không ẩn tick này.</summary>
    public bool ShowTick => DaKiemTra && !IsChecking;

    // ══════════ Ba cột chương trình khuyến mãi: KM | Combo | Flash Sale (27/08/2026) ══════════

    /// <summary>Chuỗi hiện trong ô khi shop KHÔNG chạy loại chương trình đó trong ngày đang lọc. Một hằng cho cả
    /// ba cột — ba chuỗi rời là ba cột trông khác nhau sau một lần sửa quên chỗ.</summary>
    private const string KhongChay = "—";

    /// <summary>
    /// Số sản phẩm nạp vào chương trình <b>"KM của Shop"</b> của ngày đang lọc.
    /// <para><b><c>int?</c> chứ KHÔNG phải <c>int</c>:</b> chương trình chạy vài ngày một lần nên phần lớn ngày
    /// ô này rỗng. <c>null</c> = hôm đó KHÔNG chạy loại này (hiện <c>—</c>); <c>0</c> = ĐÃ chạy shop này nhưng
    /// không tạo được sản phẩm nào (bỏ qua vì modal rỗng / shop hỏng). Hiện <c>0</c> cho một ngày không hề chạy
    /// là phần mềm nói sai.</para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KmHienThi))]
    [NotifyPropertyChangedFor(nameof(ShowTickKm))]
    private int? _kmSoSanPham;

    // ══════════ Cột "Đồng bộ SP" (30/11/2026) ══════════

    /// <summary>Lần đồng bộ SP ĐƯỢC gần nhất của shop này (UTC; <c>null</c> = chưa lần nào) — <c>account_shops.sp_sync_at</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private DateTime? _spSyncAt;

    /// <summary>Lý do lần thử gần nhất thất bại (<c>null</c> = lần gần nhất ổn / chưa thử) — <c>account_shops.sp_sync_loi</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private string? _spLoi;

    /// <summary>Shop đang có yêu cầu của nút "Đồng bộ SP ngay" chưa được thực hiện (chờ check đơn tới lượt).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private bool _spChoLuot;

    /// <summary>Lúc đặt yêu cầu của nút (UTC; null = không biết). Không phải hôm nay thì ô hiện kèm ngày đặt: <c>chờ lượt (từ dd/MM)</c> (vòng sửa 1, H3).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private DateTime? _spYeuCauLuc;

    /// <summary>
    /// Shop ĐÃ đồng bộ SP được nhưng CHƯA ghép với shop check đơn vì tên không khớp nhãn (app không tự ghép — vòng sửa 2, T5): ô hiện thêm "chưa ghép" và tooltip nói rõ cách ghép tay.
    /// Hub báo đã ghép (người dùng ghép tay) thì cờ này tắt.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private bool _spChuaGhep;

    /// <summary><c>shop_info.name</c> Shopee trả về ở lượt đồng bộ được gần nhất (<c>account_shops.sp_shop_ten</c>; null = chưa lưu).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpToolTip))]
    private string? _spShopTen;

    /// <summary>Lượt đọc gần nhất có tên KHỚP không (<c>sp_ten_khop</c>) — quyết định tooltip "chưa ghép" nói lý do nào (U3).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpToolTip))]
    private bool _spTenKhop;

    /// <summary>Tên mà app ĐANG SO với <see cref="SpShopTen"/> (nhãn đăng nhập; kiểu subaccount thêm tên hiển thị) — chỉ để tooltip.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpToolTip))]
    private string? _spTenDangSo;

    /// <summary>shop_id Shopee đã xác minh ở lượt đồng bộ được gần nhất (<c>sp_shop_id</c>) — chỉ để tooltip.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpToolTip))]
    private string? _spShopId;

    /// <summary>Phiên đang đọc SP / đẩy Hub của chính shop này (chỉ sống trong bộ nhớ, như <see cref="IsChecking"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private bool _spDangDongBo;

    /// <summary>Shop ĐƯỢC TICK đồng bộ SP (<c>account_shops.sp_bat</c>; mặc định TẮT). Người dùng tick ở lưới → <see cref="SpBatDoi"/> ghi DB; nạp từ DB thì <see cref="DangNapSp"/> chặn vòng ghi lại.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private bool _spBat;

    /// <summary>Có lượt ĐỌC DẦN dở không (dòng <c>sp_doc_dan</c>) — hiện <c>đang đọc N/T</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private bool _spCoTienDo;

    /// <summary>Pha của lượt dở: <c>live</c> | <c>draft</c> | <c>doi-chieu</c> | <c>chot</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private string? _spPha;

    /// <summary>Số SP đã thấy trong lượt dở / tổng Shopee báo (live + nháp; 0 = chưa biết).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private long _spDaThay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private long _spTong;

    /// <summary>Số SP nghi vấn chưa có kết luận (pha đối chiếu): hiện <c>kiểm lại N SP</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private int _spNghiVanConLai;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpToolTip))]
    private int _spSoGhe;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpToolTip))]
    private int _spSoTrang;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpToolTip))]
    private int _spTrangMoiLuot;

    /// <summary>Tài khoản đang bị CHẶN đồng bộ SP tới mốc này (UTC; null = không) — mọi shop của tài khoản hiện <c>tạm dừng tới …</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private DateTime? _spChanToi;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpHienThi), nameof(SpToolTip))]
    private string? _spChanLyDo;

    /// <summary>Đang NẠP cờ từ DB (không phải người dùng tick) ⇒ <see cref="SpBatDoi"/> không được ghi lại DB.</summary>
    internal bool DangNapSp { get; set; }

    /// <summary>VM gắn: người dùng đổi ô tick của dòng này (shop, giá trị mới).</summary>
    internal Action<ShopPrepareRow, bool>? SpBatDoi { get; set; }

    partial void OnSpBatChanged(bool value)
    {
        if (!DangNapSp) { SpBatDoi?.Invoke(this, value); }
    }

    /// <summary>Chuỗi ô "Đồng bộ SP": <c>đang đồng bộ…</c> › <c>tạm dừng tới HH:mm dd/MM (lý do)</c> › <c>đang đọc N/T</c> / <c>kiểm lại N SP</c> / <c>chờ chốt</c> › <c>chờ lượt</c> › <c>lỗi</c> ›
    /// <c>dd/MM HH:mm</c> (giờ máy; kèm <c> · chưa ghép</c> khi chưa ghép được) › <c>—</c>.</summary>
    public string SpHienThi => TinhSpHienThi(SpDangDongBo, SpChoLuot, SpLoi, SpSyncAt, SpYeuCauLuc, null, SpChuaGhep,
        spBat: SpBat, coTienDo: SpCoTienDo, pha: SpPha, daThay: SpDaThay, tong: SpTong, nghiVanConLai: SpNghiVanConLai, chanToiUtc: SpChanToi, chanLyDo: SpChanLyDo);

    /// <summary>Tooltip của ô: trang đã đọc, vòng gần nhất, lỗi gần nhất, dự kiến còn bao nhiêu lượt, lý do lỗi (nếu có) và/hoặc mốc lần đồng bộ được gần nhất; <c>null</c> = không có gì để nói.</summary>
    public string? SpToolTip => TinhSpToolTip(SpChoLuot, SpLoi, SpSyncAt, SpChuaGhep, SpShopTen, SpTenDangSo, SpShopId, ShopLogin, SpTenKhop,
        spBat: SpBat, coTienDo: SpCoTienDo, pha: SpPha, daThay: SpDaThay, tong: SpTong, nghiVanConLai: SpNghiVanConLai, soGhe: SpSoGhe, soTrang: SpSoTrang, trangMoiLuot: SpTrangMoiLuot,
        chanToiUtc: SpChanToi, chanLyDo: SpChanLyDo);

    private static string? CoChu(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string So(long n) => n.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"));

    /// <summary>PURE — chuỗi hiện trong ô "Đồng bộ SP". Thứ tự ưu tiên có chủ đích: đang chạy thì nói đang chạy; tài khoản bị chặn thì nói tạm dừng tới đâu (kèm lý do); có lượt đọc dần dở thì nói tiến độ
    /// (<c>đang đọc 1.200/5.000</c> · <c>kiểm lại 12 SP</c> · <c>chờ chốt</c>); có yêu cầu chờ thì nói "chờ lượt" (lỗi cũ vẫn xem được ở tooltip); lỗi thắng mốc cũ (mốc cũ vẫn ở tooltip) để lỗi không bị che.
    /// Shop CHƯA tick (<paramref name="spBat"/> = false) KHÔNG hiện trạng thái tiến độ / tạm dừng (chỉ mốc cũ nếu có).</summary>
    internal static string TinhSpHienThi(bool dangDongBo, bool choLuot, string? loi, DateTime? syncAtUtc, DateTime? yeuCauLucUtc = null, DateTime? nowLocal = null, bool chuaGhep = false,
        bool spBat = true, bool coTienDo = false, string? pha = null, long daThay = 0, long tong = 0, int nghiVanConLai = 0, DateTime? chanToiUtc = null, string? chanLyDo = null)
    {
        if (dangDongBo) { return "đang đồng bộ…"; }
        if (spBat && chanToiUtc is { } chan && chan > DateTime.UtcNow)
        {
            return "tạm dừng tới " + chan.ToLocalTime().ToString("HH:mm dd/MM", System.Globalization.CultureInfo.InvariantCulture) + (CoChu(chanLyDo) is { } ly ? " (" + ly + ")" : string.Empty);
        }

        if (spBat && coTienDo)
        {
            var chu = pha switch
            {
                "doi-chieu" => "kiểm lại " + So(nghiVanConLai) + " SP",
                "chot" => "chờ chốt",
                "xn-live" or "xn-draft" => "xác nhận danh sách",
                _ => "đang đọc " + So(daThay) + "/" + (tong > 0 ? So(tong) : "?"),
            };
            // C5: lượt ghé KHÔNG mở được vì thiếu ngân sách thời gian — nói ngay ở ô (lý do đầy đủ nằm ở tooltip), không để người dùng tưởng app đang chạy.
            return XuLyDonShopee.Core.Services.DocDanSp.LaLoiThieuNganSach(loi) ? chu + " · chờ đủ thời gian" : chu;
        }

        if (choLuot)
        {
            // Đặt hôm nay (hoặc không biết ngày) thì chỉ "chờ lượt"; đặt từ hôm trước thì kèm ngày để người dùng biết yêu cầu đã chờ bao lâu.
            if (yeuCauLucUtc is { } luc && luc.ToLocalTime().Date != (nowLocal ?? DateTime.Now).Date)
            {
                return "chờ lượt (từ " + luc.ToLocalTime().ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture) + ")";
            }

            return "chờ lượt";
        }

        if (CoChu(loi) is not null) { return "lỗi"; }
        return syncAtUtc is { } t
            ? t.ToLocalTime().ToString("dd/MM HH:mm", System.Globalization.CultureInfo.InvariantCulture) + (chuaGhep ? " · chưa ghép" : string.Empty)
            : "—";
    }

    /// <summary>PURE — tooltip của ô "Đồng bộ SP".</summary>
    internal static string? TinhSpToolTip(bool choLuot, string? loi, DateTime? syncAtUtc,
        bool chuaGhep = false, string? tenShopInfo = null, string? tenDangSo = null, string? spShopId = null, string? nhan = null, bool tenKhop = false,
        bool spBat = true, bool coTienDo = false, string? pha = null, long daThay = 0, long tong = 0, int nghiVanConLai = 0, int soGhe = 0, int soTrang = 0, int trangMoiLuot = 0,
        DateTime? chanToiUtc = null, string? chanLyDo = null)
    {
        var dong = new System.Collections.Generic.List<string>();
        if (spBat && chanToiUtc is { } chan && chan > DateTime.UtcNow)
        {
            dong.Add("TẠM DỪNG đồng bộ SP của cả tài khoản tới " + chan.ToLocalTime().ToString("HH:mm dd/MM", System.Globalization.CultureInfo.InvariantCulture)
                     + (CoChu(chanLyDo) is { } ly ? " (" + ly + ")" : string.Empty) + " — nút \"Đồng bộ SP ngay\" cũng KHÔNG vượt được chặn này.");
        }

        if (spBat && coTienDo)
        {
            var k = trangMoiLuot > 0 ? trangMoiLuot : 1;
            dong.Add(pha switch
            {
                "doi-chieu" => $"Đã đọc xong danh sách; đang kiểm lại {So(nghiVanConLai)} SP Hub giữ mà lần đọc không thấy (mỗi lượt check đơn kiểm một vài SP trong một cặp đối chứng, mỗi SP kiểm hai lần ở hai lượt khác nhau).",
                "chot" => "Đã đọc + đối chiếu xong; lượt check đơn tới sẽ chốt (Hub đánh dấu các SP đã xoá thật).",
                "xn-live" or "xn-draft" => $"Đã đọc hết danh sách {(pha == "xn-draft" ? "bản nháp" : "SP đang bán")}; lượt check đơn tới đọc lại TRANG 1 để xác nhận không bị Shopee cắt cụt (đã thấy {So(daThay)}/{(tong > 0 ? So(tong) : "?")} SP).",
                _ => $"Đang đọc dần danh sách {(pha == "draft" ? "bản nháp" : "SP đang bán")}: đã thấy {So(daThay)}/{(tong > 0 ? So(tong) : "?")} SP, trang đã đọc ở pha này: {So(soTrang)}.",
            });
            var conLai = pha is "live" or "draft" && tong > daThay ? (long)Math.Ceiling((tong - daThay) / (double)Math.Max(1, 48 * k)) : 0;
            if (conLai > 0) { dong.Add($"Dự kiến còn khoảng {So(conLai)} lượt check đơn nữa (mỗi lượt ghé tối đa {k} trang × ~48 SP; một ngày 6–7 vòng)."); }
            dong.Add($"Đã ghé {So(soGhe)} lượt check đơn cho lượt đọc này.");
        }

        if (CoChu(loi) is { } l) { dong.Add("Lỗi lần thử gần nhất: " + l); }
        if (syncAtUtc is { } t)
        {
            dong.Add("Đồng bộ được lần gần nhất: " + t.ToLocalTime().ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        }
        if (choLuot) { dong.Add("Có yêu cầu \"Đồng bộ SP ngay\" — sẽ đồng bộ khi check đơn tới lượt shop này."); }
        if (chuaGhep && tenKhop)
        {
            // U3: tên KHỚP nhưng vẫn chưa ghép được — nói các lý do có thể, và app tự thử lại mỗi 24 giờ.
            dong.Add("CHƯA GHÉP với shop check đơn trên Hub dù tên khớp. Có thể: Hub chưa có shop check đơn này (báo danh chạy nền chưa xong), trùng nhiều dòng cùng tên, hoặc một shop bán khác đang giữ nó.");
            dong.Add("App tự thử ghép lại mỗi 24 giờ; hoặc ghép tay: mở Product Man → shop bán" + (CoChu(spShopId) is { } id2 ? " (shop_id " + id2 + ")" : string.Empty)
                     + " → ghép với shop check đơn" + (CoChu(nhan) is { } n2 ? " \"" + n2 + "\"" : string.Empty) + ". Ghép xong dòng này tự hết \"chưa ghép\".");
        }
        else if (chuaGhep)
        {
            // T5: không im lặng — nói tên Shopee trả về, tên đang so, và cách ghép tay.
            dong.Add("CHƯA GHÉP với shop check đơn trên Hub: app KHÔNG tự ghép vì tên Shopee trả về không khớp tên đăng nhập.");
            dong.Add("Tên Shopee trả về (shop_info.name): " + (CoChu(tenShopInfo) is { } ten ? "\"" + ten + "\"" : "(chưa lưu)"));
            dong.Add("Tên app đang so: " + (CoChu(tenDangSo) is { } so ? so : (CoChu(nhan) is { } n ? "\"" + n + "\"" : "(không rõ)")));
            dong.Add("Cách ghép tay: mở Product Man → shop bán" + (CoChu(spShopId) is { } id ? " (shop_id " + id + ")" : string.Empty)
                     + " → ghép với shop check đơn" + (CoChu(nhan) is { } nn ? " \"" + nn + "\"" : string.Empty) + ". Ghép xong dòng này tự hết \"chưa ghép\".");
        }

        return dong.Count == 0 ? null : string.Join("\n", dong);
    }

    /// <summary>Số sản phẩm nạp vào <b>"Combo Khuyến Mãi"</b> của ngày đang lọc — cùng quy ước <c>null</c>/<c>0</c>
    /// với <see cref="KmSoSanPham"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ComboHienThi))]
    [NotifyPropertyChangedFor(nameof(ShowTickCombo))]
    private int? _comboSoSanPham;

    /// <summary>Số sản phẩm nạp vào <b>"Flash Sale Của Shop"</b> của ngày đang lọc — cùng quy ước
    /// <c>null</c>/<c>0</c> với hai cột kia.
    /// <para><b>Từ 28/08/2026 ô này ra SỐ THẬT</b>: luồng đã chạy (<c>flow-flashsale.js/chayFlashSale</c>) và
    /// vòng ghi số qua <c>OrdersBridgeSession.ChayVongTaoChuongTrinhAsync</c> → <c>onShopChuongTrinh</c> →
    /// <c>km_program_daily</c>, y hệt hai vòng kia. Con số là TỔNG sản phẩm đã nạp qua các khung của đêm đó
    /// (mỗi khung ~10 sp), nên nó lớn hơn hẳn hai cột kia — đó là bình thường.</para></summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlashHienThi))]
    [NotifyPropertyChangedFor(nameof(ShowTickFlash))]
    private int? _flashSoSanPham;

    /// <summary>
    /// Loại chương trình mà phiên ĐANG chạy trên chính shop này — <c>null</c> = dòng này không chạy chương trình
    /// nào.
    /// <para><b>MỘT trường chứ không ba cờ bool rời:</b> ba cờ biểu diễn được trạng thái "đang chạy KM và Combo
    /// cùng lúc trên một shop" — thứ không tồn tại; mà một khi biểu diễn được thì sẽ có đường code tạo ra nó.</para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KmDangChay))]
    [NotifyPropertyChangedFor(nameof(ComboDangChay))]
    [NotifyPropertyChangedFor(nameof(FlashDangChay))]
    [NotifyPropertyChangedFor(nameof(ShowTickKm))]
    [NotifyPropertyChangedFor(nameof(ShowTickCombo))]
    [NotifyPropertyChangedFor(nameof(ShowTickFlash))]
    private LoaiChuongTrinh? _loaiDangChay;

    /// <summary>Ô cột KM đang hiện chữ "đang chạy…" thay cho số.</summary>
    public bool KmDangChay => LoaiDangChay == LoaiChuongTrinh.ChuongTrinhShop;

    /// <summary>Ô cột Combo đang hiện chữ "đang chạy…" thay cho số.</summary>
    public bool ComboDangChay => LoaiDangChay == LoaiChuongTrinh.Combo;

    /// <summary>Ô cột Flash Sale đang hiện chữ "đang chạy…" thay cho số.</summary>
    public bool FlashDangChay => LoaiDangChay == LoaiChuongTrinh.FlashSale;

    /// <summary>Chuỗi hiện ở ô cột KM: số, hoặc <c>—</c> khi hôm đó không chạy loại này.</summary>
    public string KmHienThi => KmSoSanPham?.ToString() ?? KhongChay;

    /// <summary>Chuỗi hiện ở ô cột Combo — xem <see cref="KmHienThi"/>.</summary>
    public string ComboHienThi => ComboSoSanPham?.ToString() ?? KhongChay;

    /// <summary>Chuỗi hiện ở ô cột Flash Sale — xem <see cref="KmHienThi"/>.</summary>
    public string FlashHienThi => FlashSoSanPham?.ToString() ?? KhongChay;

    /// <summary>Tick ô KM: ngày lọc đã có dòng DB (kể cả 0 sp) và ô không đang chạy.</summary>
    public bool ShowTickKm => KmSoSanPham.HasValue && !KmDangChay;

    /// <summary>Tick ô Combo — cùng quy ước <see cref="ShowTickKm"/>.</summary>
    public bool ShowTickCombo => ComboSoSanPham.HasValue && !ComboDangChay;

    /// <summary>Tick ô Flash Sale — cùng quy ước <see cref="ShowTickKm"/>.</summary>
    public bool ShowTickFlash => FlashSoSanPham.HasValue && !FlashDangChay;
}
