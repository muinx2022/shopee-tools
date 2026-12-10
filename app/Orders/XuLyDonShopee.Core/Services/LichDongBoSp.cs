namespace XuLyDonShopee.Core.Services;

/// <summary>Vì sao một shop được/không được đồng bộ SP ở lượt này — kết quả của <see cref="LichDongBoSp.QuyetDinh"/>.</summary>
public enum LyDoDongBoSp
{
    /// <summary>Có yêu cầu của nút "Đồng bộ SP ngay" — chạy, kể cả khi tự động đang tắt.</summary>
    YeuCau,

    /// <summary>Tới hạn tự động (quá N ngày kể từ lần đồng bộ ĐƯỢC gần nhất, hoặc chưa từng).</summary>
    TuDong,

    /// <summary>Máy chưa nối Hub — không có chỗ để đẩy, đọc Shopee cũng vô ích. KHÔNG tính lần thử.</summary>
    HubChuaNoi,

    /// <summary>Đã gặp 429 / 403 / captcha / đăng nhập trong vòng này — tắt đồng bộ SP cho hết vòng. Yêu cầu GIỮ LẠI, KHÔNG tính lần thử.</summary>
    VongDaTat,

    /// <summary>Tự động đang tắt và shop không có yêu cầu.</summary>
    TuDongTat,

    /// <summary>Lần đồng bộ được gần nhất còn trong N ngày.</summary>
    ChuaToiHan,

    /// <summary>Lần THỬ gần nhất (kể cả thất bại) cách chưa tới 24 giờ — không dồn dập thử lại shop hỏng.</summary>
    DaThuGanDay,

    /// <summary>Shop CHƯA được tick "Đồng bộ SP" ở lưới Shops (mặc định tắt mọi shop) — không request Shopee nào, kể cả có yêu cầu của nút.</summary>
    ChuaBat,

    /// <summary>Tài khoản đang bị CHẶN 24 giờ (429 hai vòng liền / 403 / captcha / chặn bot) — kể cả yêu cầu của nút cũng KHÔNG vượt được.</summary>
    DangBiChan,

    /// <summary>Shop đang có lượt đọc dần dở — tiếp tục đọc (không xét lịch / yêu cầu / trần: "bấm khi đang dở: đọc tiếp, không bắt đầu lại").</summary>
    TiepLuotDo,
}

/// <summary>Quyết định cho MỘT shop. <see cref="BoYeuCau"/> = yêu cầu của nút đã thử đủ <see cref="LichDongBoSp.TranLanThuYeuCau"/> lần mà vẫn hỏng — người gọi XOÁ yêu cầu (giữ <c>sp_sync_loi</c>).</summary>
public readonly record struct QuyetDinhDongBoSp(bool Chay, LyDoDongBoSp LyDo, bool BoYeuCau);

/// <summary>
/// <b>LUẬT LỊCH "Đồng bộ SP" sau check đơn</b> — hàm thuần, không đụng DB/Hub/trình duyệt (test ma trận ở <c>LichDongBoSpTests</c>).
/// <para>Ý của người dùng (30/11/2026): không cần thường xuyên, 1–2 tuần một lần là đủ; có nút "Đồng bộ SP ngay" đi theo lượt
/// check đơn. Vì vậy mặc định 14 ngày/shop, và vòng nào cũng chỉ dành một ít việc cho bước này.</para>
/// </summary>
public static class LichDongBoSp
{
    /// <summary>Số ngày giữa hai lần đồng bộ tự động — mặc định (người dùng chọn 1–2 tuần).</summary>
    public const int SoNgayMacDinh = 14;

    public const int SoNgayToiThieu = 1;

    public const int SoNgayToiDa = 90;

    /// <summary>Yêu cầu của nút thử quá chừng này lần mà vẫn hỏng thì BỎ yêu cầu (giữ <c>sp_sync_loi</c> để người dùng thấy lý do).</summary>
    public const int TranLanThuYeuCau = 3;

    /// <summary>Số trang (việc) mỗi lượt check đơn — mặc định người dùng chốt (2026-12-01): 3 request cách nhau 15–25 giây trong quãng nghỉ giữa hai shop.</summary>
    public const int TrangMoiLuotMacDinh = 3;

    public const int TrangMoiLuotToiThieu = 1;

    public const int TrangMoiLuotToiDa = 5;

    /// <summary>Kẹp số trang mỗi lượt về [<see cref="TrangMoiLuotToiThieu"/>, <see cref="TrangMoiLuotToiDa"/>].</summary>
    public static int ChuanHoaTrangMoiLuot(int n) => Math.Clamp(n, TrangMoiLuotToiThieu, TrangMoiLuotToiDa);

    /// <summary>Lần THỬ gần nhất (thành công hay không) cách chưa tới chừng này thì không tự thử lại — không nã Shopee vào một shop đang hỏng. Đây là khoảng chờ
    /// CƠ SỞ: lỗi lặp lại thì giãn dần (<see cref="KhoangChoThuLai"/>).</summary>
    public static readonly TimeSpan GianCachThuLai = TimeSpan.FromHours(24);

    /// <summary>Yêu cầu của nút quá chừng này ngày thì tự bỏ (vòng sửa 1, H3): shop đã rời danh sách thì vòng sau không bao giờ tới nó, yêu cầu không được treo mãi.</summary>
    public const int HanYeuCauNgay = 30;

    /// <summary>
    /// KHOẢNG CHỜ giữa hai lần THỬ TỰ ĐỘNG khi shop đã thất bại <paramref name="soLanLoiLienTiep"/> lần liên tiếp (vòng sửa 1, S5): <c>24 giờ × 2^(n−1)</c>, trần
    /// <paramref name="soNgay"/> ngày; n ≤ 1 → 24 giờ. Nhờ vậy một shop hỏng dai (tên không khớp mãi, Seller Centre chặn…) không bị nã mỗi ngày. Nút BỎ QUA khoảng chờ này
    /// (người dùng chủ động bấm) nhưng vẫn bị trần <see cref="TranLanThuYeuCau"/>.
    /// </summary>
    public static TimeSpan KhoangChoThuLai(int soLanLoiLienTiep, int soNgay)
    {
        var tran = TimeSpan.FromDays(ChuanHoaSoNgay(soNgay));
        if (soLanLoiLienTiep <= 1)
        {
            return GianCachThuLai < tran ? GianCachThuLai : tran;
        }

        var he = Math.Pow(2, Math.Min(soLanLoiLienTiep - 1, 20));
        var cho = TimeSpan.FromTicks((long)Math.Min(GianCachThuLai.Ticks * he, tran.Ticks));
        return cho < tran ? cho : tran;
    }

    /// <summary>Thử ghép lại (không đụng Shopee) tối đa một lần mỗi chừng này cho shop đã đồng bộ mà chưa ghép được.</summary>
    public static readonly TimeSpan GianCachThuGhepLai = TimeSpan.FromHours(24);

    /// <summary>Kẹp số ngày về [<see cref="SoNgayToiThieu"/>, <see cref="SoNgayToiDa"/>].</summary>
    public static int ChuanHoaSoNgay(int soNgay) => Math.Clamp(soNgay, SoNgayToiThieu, SoNgayToiDa);

    /// <summary>
    /// Có đồng bộ SP của shop này ở lượt này không. Thứ tự các luật (đổi thứ tự là đổi nghĩa — có test từng ô):
    /// <list type="number">
    /// <item>shop chưa tick <paramref name="spBat"/> ⇒ không (kể cả yêu cầu); tài khoản đang bị chặn 24 giờ ⇒ không (kể cả yêu cầu — nút KHÔNG vượt được chặn);</item>
    /// <item>yêu cầu đã thử ≥ <see cref="TranLanThuYeuCau"/> lần HOẶC quá <see cref="HanYeuCauNgay"/> ngày ⇒ <see cref="QuyetDinhDongBoSp.BoYeuCau"/>, rồi xét tiếp như KHÔNG có yêu cầu;</item>
    /// <item>Hub chưa nối ⇒ không (không tính lần thử);</item>
    /// <item>cờ tắt-hết-vòng ⇒ không, kể cả yêu cầu (yêu cầu giữ lại, không tính lần thử);</item>
    /// <item>có yêu cầu ⇒ CHẠY (kể cả tự động đang tắt);</item>
    /// <item>tự động tắt ⇒ không; còn trong N ngày ⇒ không; lần thử gần nhất còn trong <see cref="KhoangChoThuLai"/> (24 giờ, giãn dần theo số lỗi liên tiếp) ⇒ không;</item>
    /// <item>còn lại ⇒ chạy tự động.</item>
    /// </list>
    /// Mốc ở TƯƠNG LAI (đồng hồ máy bị chỉnh lùi) coi như tới hạn / chưa thử — thà đồng bộ thừa còn hơn kẹt vĩnh viễn.
    /// </summary>
    public static QuyetDinhDongBoSp QuyetDinh(
        bool hubDaNoi, bool vongDaTat, bool coYeuCau, int soLanThuYeuCau, bool tuDongBat,
        DateTime? spSyncAtUtc, DateTime? spSyncThuAtUtc, DateTime nowUtc, int soNgay,
        int soLanLoiLienTiep = 0, DateTime? yeuCauLucUtc = null, bool spBat = true, bool dangBiChan = false)
    {
        if (!spBat)
        {
            return new(false, LyDoDongBoSp.ChuaBat, false);
        }

        if (dangBiChan)
        {
            return new(false, LyDoDongBoSp.DangBiChan, false);
        }

        var boYeuCau = false;
        var yeuCauQuaCu = yeuCauLucUtc is { } luc && luc <= nowUtc && nowUtc - luc > TimeSpan.FromDays(HanYeuCauNgay);
        if (coYeuCau && (soLanThuYeuCau >= TranLanThuYeuCau || yeuCauQuaCu))
        {
            boYeuCau = true;
            coYeuCau = false;
        }

        if (!hubDaNoi)
        {
            return new(false, LyDoDongBoSp.HubChuaNoi, boYeuCau);
        }

        if (vongDaTat)
        {
            return new(false, LyDoDongBoSp.VongDaTat, boYeuCau);
        }

        if (coYeuCau)
        {
            return new(true, LyDoDongBoSp.YeuCau, false);
        }

        if (!tuDongBat)
        {
            return new(false, LyDoDongBoSp.TuDongTat, boYeuCau);
        }

        if (TrongKhoang(spSyncAtUtc, nowUtc, TimeSpan.FromDays(ChuanHoaSoNgay(soNgay))))
        {
            return new(false, LyDoDongBoSp.ChuaToiHan, boYeuCau);
        }

        if (TrongKhoang(spSyncThuAtUtc, nowUtc, KhoangChoThuLai(soLanLoiLienTiep, soNgay)))
        {
            return new(false, LyDoDongBoSp.DaThuGanDay, boYeuCau);
        }

        return new(true, LyDoDongBoSp.TuDong, boYeuCau);
    }

    /// <summary>
    /// Shop ĐANG có lượt đọc dần dở: có đi tiếp ở lượt ghé này không. Thứ tự: chưa tick ⇒ không; tài khoản bị chặn ⇒ không; Hub chưa nối ⇒ không; vòng đã tắt ⇒ không; còn lại ⇒ TIẾP.
    /// Không xét lịch / yêu cầu / khoảng chờ (đó là luật bắt đầu một lượt MỚI).
    /// </summary>
    public static QuyetDinhDongBoSp QuyetDinhTiepLuotDo(bool spBat, bool dangBiChan, bool hubDaNoi, bool vongDaTat)
        => !spBat ? new(false, LyDoDongBoSp.ChuaBat, false)
            : dangBiChan ? new(false, LyDoDongBoSp.DangBiChan, false)
            : !hubDaNoi ? new(false, LyDoDongBoSp.HubChuaNoi, false)
            : vongDaTat ? new(false, LyDoDongBoSp.VongDaTat, false)
            : new(true, LyDoDongBoSp.TiepLuotDo, false);

    /// <summary>Mốc có nằm trong <paramref name="khoang"/> kể từ bây giờ không. Null → không; mốc ở TƯƠNG LAI → không (đồng hồ lùi).</summary>
    private static bool TrongKhoang(DateTime? moc, DateTime nowUtc, TimeSpan khoang)
        => moc is { } m && m <= nowUtc && nowUtc - m < khoang;

    /// <summary>Hub đã có lượt đồng bộ của shop này trong N ngày (máy khác hoặc bấm tay đã làm) ⇒ máy này khỏi đụng Shopee.
    /// Mốc null hoặc ở tương lai ⇒ false.</summary>
    public static bool HubDaDongBoGanDay(DateTimeOffset? lastSyncAt, DateTime nowUtc, int soNgay)
        => lastSyncAt is { } m && TrongKhoang(m.UtcDateTime, nowUtc, TimeSpan.FromDays(ChuanHoaSoNgay(soNgay)));

    /// <summary>
    /// Shop ĐÃ đồng bộ được mà chưa ghép với shop check đơn và chưa từng tự ghép ⇒ thử ghép lại (KHÔNG đụng Shopee), tối đa một lần
    /// mỗi <see cref="GianCachThuGhepLai"/>. <paramref name="daDongBo"/> = có <c>sp_sync_at</c> và <c>sp_shop_id</c>. <paramref name="tenKhop"/> = lượt đọc gần nhất có
    /// <c>shop_info.name</c> KHỚP shop (<c>sp_ten_khop</c>) — không khớp tên thì KHÔNG BAO GIỜ tự ghép (vòng sửa 1, S1: shop_id trùng chỉ đủ để ĐẨY, chưa đủ để GHÉP).
    /// </summary>
    public static bool NenThuGhepLai(bool daDongBo, bool daTuGhep, bool tenKhop, DateTime? ghepThuAtUtc, DateTime nowUtc)
        => daDongBo && tenKhop && !daTuGhep && !TrongKhoang(ghepThuAtUtc, nowUtc, GianCachThuGhepLai);
}
