using System.Globalization;
using XuLyDonShopee.Core.Data;

namespace XuLyDonShopee.Core.Services;

// "ĐỌC DẦN danh sách SP theo lượt check đơn" (plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md) — PHẦN THUẦN: kiểu dữ liệu của một lượt ghé, luật chuyển pha, chốt chất lượng cộng dồn,
// luật đối chiếu (đối chứng + hai lần 'không còn' ở hai lượt ghé khác nhau), luật CHỐT. Không đụng DB / Hub / trình duyệt (test ma trận ở DocDanSpLuatTests).
//
// BẤT BIẾN SỐNG CÒN (hai lỗi nặng nhất của cả tính năng) — vòng sửa 1 phần B đổi cách giữ chúng: chốt KHÔNG còn "chạm" lại bản ghi Hub mà là LỆNH CHỐT RIÊNG của Hub (đánh mất theo DANH SÁCH id đích danh).
// Vòng sửa 2 (C1): hết một danh sách CHƯA được coi là đủ — phải đọc lại TRANG 1 của danh sách đó ở một lượt ghé SAU (pha xác nhận), vì Shopee cắt cụt trang 1 mà total vẫn "khớp" thì không có gì để đối chiếu:
//   (1) KHÔNG BAO GIỜ để Hub đánh dấu "không còn" (gone) một SP đang bán thật — chỉ SP có kết luận 'khong-con' (hai lượt ghé KHÁC NHAU, mỗi lượt kiểm cả is_draft=false và true cùng một mã ≠ 0 không thuộc nhóm chặn,
//       đối chứng đạt TRƯỚC và SAU loạt kiểm; và KHÔNG thấy trong lượt đọc đã qua kiểm đủ) mới nằm trong danh sách gửi Hub; Hub còn tự bỏ qua SP vừa được đồng bộ sau mốc bắt đầu lượt. Không chắc thì không đưa vào.
//   (2) KHÔNG BAO GIỜ làm sống lại SP đã xoá: chốt chỉ ĐÁNH MẤT, không bao giờ gửi lại bản ghi nào; phần tạm mang TUỔI của lúc đọc (`observedAgeMs`) để Hub bỏ qua SP mất / gỡ cứng SAU lúc đọc.

/// <summary>Một việc của lượt ghé: <see cref="ViecTrangSp"/> (đọc đúng một trang) hoặc <see cref="ViecKiemSp"/> (kiểm một SP).</summary>
public abstract record ViecGheSp;

/// <summary>Đọc ĐÚNG MỘT trang: <see cref="List"/> "live" (theo con trỏ <see cref="Cursor"/>; null = trang đầu) hoặc "draft" (theo <see cref="Page"/>); <see cref="Size"/> 0 = chưa biết (trang đầu).</summary>
public sealed record ViecTrangSp(string List, string? Cursor, int Page, int Size) : ViecGheSp;

/// <summary>Kiểm MỘT SP bằng <c>get_product_info</c>. <see cref="LaDoiChung"/> = SP vừa thấy ở lượt đọc, kết quả PHẢI là "còn" thì các kết quả kiểm khác của lượt ghé mới được tin.</summary>
public sealed record ViecKiemSp(long ItemId, bool IsDraft, bool LaDoiChung) : ViecGheSp;

/// <summary>Kết quả đọc MỘT trang (gói <c>productPage</c>). <see cref="Tiep"/>: con trỏ kế (live) / số trang kế (draft, dạng chuỗi) / null = hết danh sách.</summary>
public sealed record KetQuaTrangSp(
    bool Ok, string? Loai, string? Loi, IReadOnlyList<SanPhamAnhChup> Items, string? Tiep, long? Total, int Size, int SoDong, int SoKhongDocDuoc, int SoThieuKhoaSku, string? PageInfo);

/// <summary>Kết quả kiểm MỘT SP (gói <c>productCheck</c>): <see cref="Ton"/> true = còn, false = không còn, null = không biết. <c>Ok = false</c> ⇒ lỗi chặn / đăng nhập kèm <see cref="Loai"/>.</summary>
/// <see cref="TrangThai"/> = (tuỳ chọn) vài trường vô hướng trạng thái của <c>product_info</c> đã định dạng sẵn <c>{status:4, …}</c> — CHỈ để ghi nhật ký (học giá trị "đã xoá" của Shopee), KHÔNG ảnh hưởng <see cref="Ton"/>.</summary>
public sealed record KetQuaKiemSp(bool Ok, string? Loai, string? Loi, bool? Ton, int? Code, string? TrangThai = null);

/// <summary>Kết cục MỘT việc (đúng một trong <see cref="Trang"/> / <see cref="Kiem"/> khác null, theo loại việc).</summary>
public sealed record KetQuaViecSp(ViecGheSp Viec, KetQuaTrangSp? Trang, KetQuaKiemSp? Kiem)
{
    /// <summary>Việc này lỗi (không có dữ liệu dùng được) — <c>Ok = false</c> của gói tương ứng.</summary>
    public bool Loi => Trang is { Ok: false } || Kiem is { Ok: false };

    public string? Loai => Trang?.Loai ?? Kiem?.Loai;

    public string? LoiChu => Trang?.Loi ?? Kiem?.Loi;
}

/// <summary>App nói gì sau mỗi việc: tiếp tục / dừng nhưng vẫn kiểm shop cuối rồi chốt lượt ghé / dừng HẲN (không request Shopee nào nữa — 429, chặn, đăng nhập…).</summary>
public enum HuongSauViec
{
    TiepTuc,
    DungVaChot,
    DungKhongGhiThem,
}

/// <summary>
/// Kế hoạch của một lượt ghé (App trả khi "được ghé"): <see cref="SoViecToiDa"/> = K (trang mỗi lượt của phanh, trần cấu hình); <see cref="CanDocShopee"/> = false ⇒ lượt ghé này CHỈ làm việc
/// phía Hub (vd chốt) — runner không gửi lệnh nào xuống extension.
/// </summary>
public sealed record KeHoachGheSp(int SoViecToiDa, bool CanDocShopee);

/// <summary>
/// Kết cục phía Shopee của lượt ghé cho <c>ketThucGheSp</c>: <see cref="ShopCuoi"/> = shop_info đọc LẦN NỮA sau việc cuối (null = không đọc: không có việc nào / dừng không ghi thêm / hết giờ);
/// <see cref="HetGioLuotGhe"/> = lượt ghé quá hạn cứng / chặng rớt giữa chừng; <see cref="LoiShopDau"/> = shop_info ĐẦU không đọc được (429 / đăng nhập / captcha… — chưa đọc trang nào).
/// </summary>
public sealed record KetQuaCuoiGhe(KetQuaDocShop? ShopCuoi, bool HetGioLuotGhe, KetQuaDocShop? LoiShopDau = null);

/// <summary>Một SP như Hub đang giữ (GET seller-shops/{id}/products?includeGone=true) — dùng dựng danh sách nghi vấn (SP Hub giữ mà lượt đọc không thấy).</summary>
public sealed record SanPhamTrenHub(
    long ItemId, string? Name, string? ParentSku, string Status, long? PriceMin, long? PriceMax, long? Stock, string? CoverImage, string? VariationsJson,
    DateTimeOffset SyncedAt, DateTimeOffset? GoneAt, DateTimeOffset? CreatedAt, DateTimeOffset? ModifiedAt, DateTimeOffset? FirstSeenAt);

/// <summary>Kế hoạch CHỐT: <see cref="IdMat"/> = id Hub được phép đánh mất (đủ luật kiểm "không còn"); <see cref="LyDoKhongChot"/> khác null ⇒ KHÔNG chốt (nói rõ hai con số).</summary>
public sealed record KeHoachChot(IReadOnlyList<long> IdMat, int SoSpHubGiu, long? SoLiveHub, int SoLiveGiu, string? LyDoKhongChot);

public static class DocDanSp
{
    public const string PhaLive = "live";
    public const string PhaDraft = "draft";
    public const string PhaDoiChieu = "doi-chieu";
    public const string PhaChot = "chot";

    /// <summary>Pha XÁC NHẬN danh sách live (vòng sửa 2, C1): đọc LẠI trang 1 của danh sách live ở một lượt ghé SAU lượt ghé đã đọc hết nó — lấy lớn nhất của total, hợp id; thiếu thì đọc lại danh sách (B3).</summary>
    public const string PhaXacNhanLive = "xn-live";

    /// <summary>Như <see cref="PhaXacNhanLive"/> cho danh sách bản nháp.</summary>
    public const string PhaXacNhanDraft = "xn-draft";

    /// <summary>Pha ĐỌC (có đọc trang từ Shopee theo danh sách): live, draft hoặc xác nhận một trong hai.</summary>
    public static bool LaPhaDoc(string pha) => pha is PhaLive or PhaDraft or PhaXacNhanLive or PhaXacNhanDraft;

    /// <summary>Pha xác nhận trang 1 (<see cref="PhaXacNhanLive"/> / <see cref="PhaXacNhanDraft"/>).</summary>
    public static bool LaPhaXacNhan(string pha) => pha is PhaXacNhanLive or PhaXacNhanDraft;

    /// <summary>Trần số trang MỖI danh sách (khớp <c>LIMITS.maxPages</c> của seller-sync-core.js): quá thì dừng lượt, không đọc vô hạn.</summary>
    public const int TranTrangMoiDanhSach = 400;

    /// <summary>Số lượt ghé LIÊN TIẾP mà request ĐẦU gặp <c>con-tro</c> thì dừng lượt (lượt đầu: thử lại đúng con trỏ đó ở lượt sau).</summary>
    public const int SoGheConTroHongDeDung = 2;

    /// <summary>Số lượt ghé LIÊN TIẾP thất bại vì lỗi riêng của lượt (khac / qua-gio / Hub từ chối…) thì bỏ lượt (tính lỗi để lịch giãn dần).</summary>
    public const int SoGheLoiDeBoLuot = 3;

    /// <summary>Số lượt ghé liên tiếp mà SP đối chứng KHÔNG ra "còn" thì dừng lượt (không tin được <c>get_product_info</c>).</summary>
    public const int SoGheDoiChungHongDeDung = 3;

    /// <summary>Kết luận 'không còn' cần chừng này lần <c>false</c> ở chừng này LƯỢT GHÉ KHÁC NHAU (mỗi lượt ghé có đối chứng đạt).</summary>
    public const int SoLanKhongConDeKetLuan = 2;

    /// <summary>Kiểm ra <c>null</c> (không biết) quá chừng này lần thì coi là CÒN (thà giữ).</summary>
    public const int SoLanNullToiDa = 4;

    /// <summary>Nghi vấn nhiều hơn max(<see cref="TranNghiVanTuyetDoi"/>, <see cref="TranNghiVanTyLe"/> × số SP Hub đang giữ) thì KHÔNG chốt.</summary>
    public const int TranNghiVanTuyetDoi = 50;

    public const double TranNghiVanTyLe = 0.05;

    /// <summary>Pha kiểm có ÍT NHẤT chừng này việc mỗi lượt ghé kể cả khi phanh hạ K xuống 1: đối chứng TRƯỚC + MỘT SP (hỏi cả <c>is_draft=false</c> và <c>true</c> = 2 request) + đối chứng SAU
    /// (vòng sửa 1 phần B, B4). Ít hơn thì không bao giờ kết luận được gì.</summary>
    public const int SoViecKiemToiThieu = 4;

    /// <summary>TRẦN riêng của pha kiểm (vòng sửa 2, C4): một lượt ghé kiểm tối đa chừng này request, KỂ CẢ khi K cấu hình lớn hơn — kiểm nhiều SP trong CÙNG MỘT cặp đối chứng (trước → SP … → sau).</summary>
    public const int TranViecKiemMotLuotGhe = 8;

    /// <summary>Một SP nghi vấn được hỏi tối đa chừng này câu (<c>is_draft</c> theo nghi vấn, rồi ngược lại) — dùng tính chỗ / thời gian cần chừa khi bắt đầu một SP.</summary>
    public const int SoCauHoiToiDaMotSp = 2;

    /// <summary>Số lần đọc một danh sách (live hoặc nháp) từ đầu tới cuối trước khi kết luận đọc thiếu (vòng sửa 1 phần B, B3): lần 1 thiếu thì đọc lại MỘT lần (giữ id đã thấy); lần 2 vẫn thiếu thì bỏ lượt.</summary>
    public const int SoLanDocToiDaMoiDanhSach = 2;

    /// <summary>Đọc hết một danh sách mà số id khác nhau đã thấy thiếu so với total quá max(<see cref="NguongThieuTuyetDoi"/>, <see cref="NguongThieuTyLe"/> × total) thì coi là đọc thiếu.</summary>
    public const int NguongThieuTuyetDoi = 5;

    public const double NguongThieuTyLe = 0.005;

    /// <summary>
    /// Biên an toàn (vòng sửa 3, D4) khi xét "SP mới đăng": SP có <c>createdAt</c> từ (<c>bat_dau_utc</c> − biên này) trở đi coi là đăng SAU lúc lượt đọc bắt đầu. Biên bù độ lệch giữa đồng hồ Shopee (giờ tạo SP) và đồng hồ máy app
    /// (<c>bat_dau_utc</c>): coi nhầm một SP cũ là "mới" chỉ làm lượt đọc dễ tính hơn đúng chừng ấy SP, còn coi nhầm theo chiều ngược lại thì shop đăng SP đều đặn không bao giờ chốt được.
    /// </summary>
    public static readonly TimeSpan BienAnToanSpMoiDang = TimeSpan.FromMinutes(10);

    /// <summary>
    /// SP này ĐĂNG SAU lúc lượt đọc bắt đầu (<c>createdAt</c> ≥ <paramref name="batDauUtc"/> − <see cref="BienAnToanSpMoiDang"/>)? Vòng sửa 3, D4: shop đăng SP đều đặn thì trang 1 đọc lại ở pha xác nhận luôn có SP mà lượt đọc "chưa từng thấy" —
    /// đó là SP mới chứ không phải bằng chứng đọc cụt, nên KHÔNG tính vào số id lạ. Không biết <c>createdAt</c> ⇒ false (coi là SP cũ: thà nghi đọc thiếu).
    /// </summary>
    public static bool LaSpMoiDang(SanPhamAnhChup sp, DateTime batDauUtc)
        => sp.CreatedAt is { } c && c.UtcDateTime >= batDauUtc - BienAnToanSpMoiDang;

    /// <summary>Số SP trên trang vừa đọc mà lượt đọc CHƯA từng thấy (<paramref name="daThay"/> = id đã thấy) VÀ không phải SP mới đăng sau lúc lượt bắt đầu (<see cref="LaSpMoiDang"/>) — pha xác nhận dùng làm "số id lạ" (D4).</summary>
    public static int DemSpLaKhongPhaiMoiDang(IEnumerable<SanPhamAnhChup> itemsTrang, Func<long, bool> daThay, DateTime batDauUtc)
        => itemsTrang.Where(i => !daThay(i.ItemId) && !LaSpMoiDang(i, batDauUtc)).Select(i => i.ItemId).Distinct().Count();

    /// <summary>Lượt đọc dần KHÔNG đọc thêm được gì chừng này ngày liền (có lượt ghé nhưng không tiến triển) thì BỎ lượt (vòng sửa 1 phần B, B5 — thay hạn cứng 21 ngày).</summary>
    public const int HanKhongTienTrienNgay = 7;

    /// <summary>Tổng thời gian tối đa của pha ĐỌC (live / nháp / xác nhận) của một lượt đọc dần (kể cả có tiến triển) — quá thì BỎ lượt (B5). Pha đối chiếu / chốt tính theo <see cref="HanTongDoiChieuNgay"/> (vòng sửa 2, C4).</summary>
    public const int HanTongLuotDocDanNgay = 60;

    /// <summary>Tổng thời gian tối đa của lượt đọc dần khi đã sang pha ĐỐI CHIẾU / CHỐT (vòng sửa 2, C4): kiểm hàng trăm SP nghi vấn, mỗi SP hai lượt ghé khác nhau, mất cả tháng ở cấu hình thật nên không bị hạn 60 ngày của pha đọc
    /// (7 ngày liền không tiến triển vẫn bỏ lượt).</summary>
    public const int HanTongDoiChieuNgay = 120;

    /// <summary>Hạn tổng (ngày) áp cho lượt đang ở pha <paramref name="pha"/>: pha đọc <see cref="HanTongLuotDocDanNgay"/>, pha đối chiếu / chốt <see cref="HanTongDoiChieuNgay"/>.</summary>
    public static int HanTongNgay(string pha) => pha is PhaDoiChieu or PhaChot ? HanTongDoiChieuNgay : HanTongLuotDocDanNgay;

    /// <summary>
    /// Mã <c>code</c> của <c>get_product_info</c> thuộc nhóm CHẶN / GIỚI HẠN ĐÃ BIẾT — KHÔNG phải bằng chứng "SP không tồn tại": các mã giống HTTP (401 chưa đăng nhập, 403 cấm, 418 chặn bot, 429 giới hạn tần suất)
    /// và mã chặn bot <c>90309999</c> của Shopee. Gặp mã này thì lần kiểm đó là "không biết" (null). Mã "không tồn tại" thật chưa quan sát được trên Shopee nên KHÔNG liệt kê — mọi mã khác ≠ 0 được ghi log để biết.
    /// </summary>
    public static readonly IReadOnlySet<int> MaCodeChanGioiHan = new HashSet<int> { 401, 403, 418, 429, 90309999 };

    /// <summary>Số thời gian giữa hai việc của một lượt ghé: ngẫu nhiên trong [<see cref="NghiViecToiThieu"/>, <see cref="NghiViecToiDa"/>] — nghỉ TRƯỚC mỗi việc, kể cả việc đầu.</summary>
    public static readonly TimeSpan NghiViecToiThieu = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan NghiViecToiDa = TimeSpan.FromSeconds(25);

    /// <summary>Dự kiến thời gian của MỘT request (+ phần kiểm shop cuối / lưu) khi tính ngân sách lượt ghé.</summary>
    public static readonly TimeSpan UocLuongMotViec = TimeSpan.FromSeconds(6);

    /// <summary>Chi phí TỆ NHẤT của MỘT việc (vòng sửa 2, C5): nghỉ TỐI ĐA + dự kiến một request. Cổng ngân sách của pha kiểm tính theo con số này (không theo nghỉ tối thiểu) — tính theo nghỉ tối thiểu thì lượt kiểm bị
    /// runner cắt trước đối chứng SAU mỗi khi bốc nghỉ dài, và mọi kết quả của loạt bị bỏ.</summary>
    public static readonly TimeSpan ChiPhiToiDaMotViec = TimeSpan.FromTicks(NghiViecToiDa.Ticks + UocLuongMotViec.Ticks);

    /// <summary>Ngân sách thời gian tối thiểu để mở một lượt ghé ở pha kiểm (vòng sửa 2, C5): <see cref="SoViecKiemToiThieu"/> việc × <see cref="ChiPhiToiDaMotViec"/> + một request cho shop_info ĐẦU (<see cref="UocLuongMotViec"/>).
    /// Ít hơn thì không bao giờ kịp đối chứng SAU nên mọi kết quả bị bỏ — mở ra cũng vô ích.</summary>
    public static readonly TimeSpan NganSachToiThieuPhaKiem = TimeSpan.FromTicks(SoViecKiemToiThieu * ChiPhiToiDaMotViec.Ticks + UocLuongMotViec.Ticks);

    /// <summary>
    /// Cổng thời gian khi BẮT ĐẦU một SP của loạt kiểm (vòng sửa 2, C5): còn đủ chỗ cho <paramref name="soCauHoi"/> câu hỏi của SP đó + đối chứng SAU, mỗi việc tính theo <see cref="ChiPhiToiDaMotViec"/>
    /// (<c>đã dùng + (câu hỏi + 1) × chi phí tệ nhất ≤ ngân sách</c>). Không đủ thì không bắt đầu SP — đối chứng SAU luôn phải kịp gửi.
    /// </summary>
    public static bool DuNganSachChoSpKiem(TimeSpan daDung, int soCauHoi, TimeSpan nganSach)
        => daDung.Ticks + (soCauHoi + 1L) * ChiPhiToiDaMotViec.Ticks <= nganSach.Ticks;

    /// <summary>Tiền tố của câu báo "lượt ghé không mở vì thiếu ngân sách thời gian" ghi vào <c>sp_sync_loi</c> (vòng sửa 2, C5) — cột trạng thái nhận ra tiền tố này để nói lý do, không chỉ để trong log.</summary>
    public const string TienToThieuNganSach = "Chưa đủ thời gian: ";

    /// <summary><paramref name="loi"/> là câu báo thiếu ngân sách thời gian (<see cref="TienToThieuNganSach"/>)?</summary>
    public static bool LaLoiThieuNganSach(string? loi) => loi is not null && loi.StartsWith(TienToThieuNganSach, StringComparison.Ordinal);

    /// <summary>Sàn quãng nghỉ giữa hai shop còn lại sau khi trừ thời gian lượt ghé (người dùng chốt: sàn 30 giây).</summary>
    public static readonly TimeSpan SanQuangNghi = TimeSpan.FromSeconds(30);

    /// <summary>Shop cuối vòng / tài khoản một shop (không có quãng nghỉ phía sau để trừ): trần thời gian một lượt ghé. Plan B6 chốt 120 giây; vòng sửa 2 (C5) nâng lên 150 giây vì cổng ngân sách pha kiểm tính theo nghỉ TỐI ĐA
    /// nên cần <see cref="NganSachToiThieuPhaKiem"/> = 130 giây — để 120 thì shop cuối / tài khoản một shop KHÔNG BAO GIỜ mở được lượt kiểm (đứng ở pha đối chiếu mãi). Chỉ là trần: pha đọc dùng ít hơn nhiều.</summary>
    public static readonly TimeSpan TranGheShopCuoi = TimeSpan.FromSeconds(150);

    /// <summary>HẠN CỨNG của một lượt ghé (từ lúc bắt đầu đến lúc xong, kể cả đẩy Hub): quá thì dừng, bỏ dữ liệu của lượt ghé.</summary>
    public static readonly TimeSpan HanCungLuotGhe = TimeSpan.FromMinutes(4);

    /// <summary>
    /// Ngân sách thời gian của MỘT lượt ghé: <b>LỚN NHẤT</b> của (quãng nghỉ TỐI THIỂU − <see cref="SanQuangNghi"/>) và <see cref="TranGheShopCuoi"/> (150 giây) — có hay không có shop kế đều vậy; luôn ≤ <see cref="HanCungLuotGhe"/>.
    /// Vòng sửa 3, D10 (user chốt: quãng nghỉ giữa shop do app đặt nên được nới khi đồng bộ SP cần): bản trước, shop có shop kế chỉ được (nghỉ tối thiểu − 30) nên nghỉ 60–120 giây ⇒ ngân sách 30–90 giây &lt;
    /// <see cref="NganSachToiThieuPhaKiem"/> (130) ⇒ pha đối chiếu KHÔNG BAO GIỜ mở được lượt kiểm ở mọi shop trừ shop cuối. Thời gian lượt ghé vẫn được TRỪ vào quãng nghỉ đã bốc (<see cref="NghiConLai"/>, sàn 30 giây); lượt ghé
    /// dài hơn quãng đã bốc thì vòng check đơn dài thêm đúng phần vượt (<see cref="PhanVuotQuangNghi"/>) — chấp nhận.
    /// </summary>
    public static TimeSpan NganSachLuotGhe(bool coShopKe, TimeSpan quangNghiToiThieu)
    {
        var ns = coShopKe && quangNghiToiThieu - SanQuangNghi > TranGheShopCuoi ? quangNghiToiThieu - SanQuangNghi : TranGheShopCuoi;
        return ns < HanCungLuotGhe ? ns : HanCungLuotGhe;
    }

    /// <summary>Có đủ ngân sách để gửi thêm MỘT việc không: <c>đã dùng + nghỉ sắp bốc + dự kiến ≤ ngân sách</c>.</summary>
    public static bool DuNganSachChoViec(TimeSpan daDung, TimeSpan nghiSapBoc, TimeSpan nganSach)
        => daDung + nghiSapBoc + UocLuongMotViec <= nganSach;

    /// <summary>Quãng nghỉ thật giữa hai shop sau khi trừ <paramref name="daDung"/> thời gian lượt ghé = <c>max(<see cref="SanQuangNghi"/>, quãng đã bốc − đã dùng)</c> (không bao giờ dài hơn quãng đã bốc). Quãng đã bốc ngắn hơn
    /// sàn thì giữ nguyên quãng đã bốc. Lượt ghé dùng quá (quãng bốc − 30 giây) thì nghỉ sàn 30 giây và vòng check đơn dài thêm <see cref="PhanVuotQuangNghi"/> (D10: ngân sách lượt ghé có thể lớn hơn quãng nghỉ).</summary>
    public static TimeSpan NghiConLai(TimeSpan quangDaBoc, TimeSpan daDung)
    {
        var con = quangDaBoc - (daDung > TimeSpan.Zero ? daDung : TimeSpan.Zero);
        if (con < SanQuangNghi) { con = SanQuangNghi; }
        return con > quangDaBoc ? quangDaBoc : con;
    }

    /// <summary>
    /// Vòng check đơn bị kéo DÀI THÊM bao nhiêu vì lượt ghé đồng bộ SP (vòng sửa 3, D10): <c>đã dùng + quãng nghỉ thật − quãng đã bốc</c> khi dương, ngược lại 0. Có dương chỉ khi lượt ghé dùng quá (quãng bốc − 30 giây).
    /// </summary>
    public static TimeSpan PhanVuotQuangNghi(TimeSpan quangDaBoc, TimeSpan daDung)
    {
        if (daDung <= TimeSpan.Zero) { return TimeSpan.Zero; }
        var vuot = daDung + NghiConLai(quangDaBoc, daDung) - quangDaBoc;
        return vuot > TimeSpan.Zero ? vuot : TimeSpan.Zero;
    }

    /// <summary>Vì sao một lượt đọc dở bị BỎ vì HẠN (vòng sửa 1 phần B, B5 — thay hạn cứng 21 ngày): <see cref="TongQuaHan"/> / <see cref="KhongTienTrienQuaHan"/>.</summary>
    public enum LyDoQuaHan { TongQuaHan, KhongTienTrienQuaHan }

    /// <summary>
    /// Lượt đọc dở <paramref name="t"/> có quá hạn không (hàm thuần): TỔNG quá <see cref="HanTongNgay"/> ngày kể từ lúc bắt đầu (pha đọc <see cref="HanTongLuotDocDanNgay"/>, pha đối chiếu / chốt
    /// <see cref="HanTongDoiChieuNgay"/> — vòng sửa 2, C4), HOẶC chuỗi lượt ghé liền KHÔNG tiến triển (<see cref="TienDoDocDan.KhongTienTrienTuUtc"/>) kéo dài quá <see cref="HanKhongTienTrienNgay"/> ngày.
    /// Mốc ở TƯƠNG LAI (đồng hồ lùi) không tính là quá hạn.
    /// </summary>
    public static LyDoQuaHan? LuotQuaHan(TienDoDocDan t, DateTime nowUtc)
    {
        if (t.BatDauUtc <= nowUtc && nowUtc - t.BatDauUtc > TimeSpan.FromDays(HanTongNgay(t.Pha)))
        {
            return LyDoQuaHan.TongQuaHan;
        }

        if (t.KhongTienTrienTuUtc is { } tu && tu <= nowUtc && nowUtc - tu > TimeSpan.FromDays(HanKhongTienTrienNgay))
        {
            return LyDoQuaHan.KhongTienTrienQuaHan;
        }

        return null;
    }

    // ── Dựng / chuyển pha ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>Tiến độ của lượt MỚI: pha live, trang đầu.</summary>
    public static TienDoDocDan LuotMoi(string shopLogin, string shopId, string hubUrl, DateTime nowUtc)
        => new(shopLogin, shopId, hubUrl, nowUtc, PhaLive, null, 1, 0, 0, null, null, 0, 0, 0, 0, 0, 0, 0, nowUtc);

    /// <summary>
    /// Việc đọc trang kế của pha live / draft (theo con trỏ / số trang) hoặc pha xác nhận (luôn TRANG 1 của danh sách đó); pha khác ⇒ null.
    /// <para>GIỚI HẠN ĐÃ BIẾT của danh sách nháp (vòng sửa 4, E5): nháp phân trang theo SỐ TRANG nên người dùng xoá / đăng một SP ở trang đã đọc làm SP của trang sau trượt sang trang trước ⇒ ta TRƯỢT mất đúng một SP (không đọc thấy).
    /// Không sửa được từ phía ta (không có con trỏ ổn định); hậu quả được chặn ở các lớp khác: SP trượt mất trở thành nghi vấn ở pha đối chiếu và được kiểm riêng bằng <c>get_product_info</c> (kết luận 'còn' thì giữ), còn trượt mất
    /// nhiều hơn ngưỡng max(5, 0,5%) thì kiểm đủ (B3) bắt và đọc lại. Danh sách live theo con trỏ có cùng hiện tượng và được chặn bằng chính các lớp đó.</para>
    /// </summary>
    public static ViecTrangSp? ViecDocTrangKeTiep(TienDoDocDan t) => t.Pha switch
    {
        PhaLive => new ViecTrangSp("live", string.IsNullOrEmpty(t.Cursor) ? null : t.Cursor, 1, t.Size),
        PhaDraft => new ViecTrangSp("draft", null, Math.Max(1, t.Page), t.Size),
        PhaXacNhanLive => new ViecTrangSp("live", null, 1, t.Size),
        PhaXacNhanDraft => new ViecTrangSp("draft", null, 1, t.Size),
        _ => null,
    };

    /// <summary>
    /// ÁP một trang đọc ĐƯỢC vào tiến độ (hàm thuần, KHÔNG ghi gì): cập nhật con trỏ / số trang / cỡ / tổng; hết danh sách ⇒ sang pha XÁC NHẬN của danh sách đó (vòng sửa 2, C1) rồi mới tới danh sách kế
    /// (live → xn-live → draft → xn-draft → doi-chieu).
    /// <paramref name="laTrangDauCuaDanhSach"/> = trang này là trang ĐẦU của danh sách (ghi <c>total</c>). Trả tiến độ mới và (qua <paramref name="loi"/>) câu lỗi nếu trang vi phạm
    /// chốt chất lượng CỘNG DỒN trên cả lượt (dòng không đọc được / thiếu khoá SKU / 0 SP mà total &gt; 0 / quá <see cref="TranTrangMoiDanhSach"/> trang) — khi đó người gọi DỪNG lượt, không chốt.
    /// </summary>
    public static TienDoDocDan ApDungTrang(TienDoDocDan t, KetQuaTrangSp kq, bool laTrangDauCuaDanhSach, out string? loi)
        => ApDungTrang(t, kq, laTrangDauCuaDanhSach, null, out loi, out _);

    /// <summary>Như bản không có <c>demMoiTrenTrang</c> (số SP trên trang vừa đọc mà lượt đọc CHƯA từng thấy — chỉ pha xác nhận dùng, null ⇒ 0).</summary>
    public static TienDoDocDan ApDungTrang(TienDoDocDan t, KetQuaTrangSp kq, bool laTrangDauCuaDanhSach, Func<int>? demDaThayCuaDanhSach, out string? loi, out bool docLaiDanhSach)
        => ApDungTrang(t, kq, laTrangDauCuaDanhSach, demDaThayCuaDanhSach, null, out loi, out docLaiDanhSach);

    /// <summary>
    /// Như <see cref="ApDungTrang(TienDoDocDan, KetQuaTrangSp, bool, out string?)"/> kèm <b>KIỂM ĐỦ</b> (vòng sửa 1 phần B, B3; pha xác nhận C1 dùng chung luật này): hết một danh sách (<c>kq.Tiep</c> null) thì so số id khác nhau đã thấy của danh sách đó
    /// (<paramref name="demDaThayCuaDanhSach"/> — gọi ĐÚNG LÚC cần, kể cả trang vừa đọc) với total (lớn nhất của total trang đầu và trang cuối, ghi vào <c>TotalLive</c> / <c>TotalDraft</c>):
    /// thiếu quá <see cref="NguongThieu"/> ⇒ lần đọc đầu thì ĐỌC LẠI danh sách từ đầu (<paramref name="docLaiDanhSach"/> = true, <see cref="TienDoDocDan.LanDoc"/> = 2, giữ id đã thấy); lần đọc thứ hai vẫn thiếu
    /// ⇒ <paramref name="loi"/> "đọc được X/Y SP" (người gọi BỎ lượt, không chốt). <paramref name="demDaThayCuaDanhSach"/> null = không kiểm (đường test cũ). total không biết ⇒ lần đọc thường không kiểm; pha xác nhận (vòng sửa 3, D5)
    /// vẫn so số id lạ với <see cref="NguongThieu"/>(số đã thấy), và nếu cả lần đọc lẫn lần xác nhận đều không có total thì KHÔNG chốt (<paramref name="loi"/>). <paramref name="demMoiTrenTrang"/> do người gọi đếm
    /// KHÔNG kể SP mới đăng sau lúc lượt bắt đầu (<see cref="DemSpLaKhongPhaiMoiDang"/>, D4).
    /// <para>Vòng sửa 4: E1 — total dùng để so thiếu là LỚN NHẤT của MỌI trang đã đọc (<see cref="TienDoDocDan.TotalMaxLive"/> / <see cref="TienDoDocDan.TotalMaxDraft"/>), không chỉ trang đầu + trang cuối (mỗi lượt ghé có thể bị cắt cụt
    /// độc lập: trang đầu, trang cuối và trang xác nhận cùng rơi vào lượt ghé cụt thì chỉ total các trang giữa lộ ra); phần cho phép thiếu của D4 vẫn chỉ tính total trang cuối − total trang đầu. Trang không phải trang đầu trả 0 dòng
    /// mà số id đã thấy đã vượt total của trang đó quá ngưỡng thì nghi đọc thiếu (đọc lại một lần). E5 — pha xác nhận nhận trang rỗng với total 0 / không báo trong khi lần đọc trước đã thấy SP ⇒ lỗi tạm (như D7), không coi là đạt.</para>
    /// </summary>
    public static TienDoDocDan ApDungTrang(TienDoDocDan t, KetQuaTrangSp kq, bool laTrangDauCuaDanhSach, Func<int>? demDaThayCuaDanhSach, Func<int>? demMoiTrenTrang, out string? loi, out bool docLaiDanhSach)
        => ApDungTrang(t, kq, laTrangDauCuaDanhSach, demDaThayCuaDanhSach, demMoiTrenTrang, out loi, out docLaiDanhSach, out _);

    /// <summary>
    /// Như bản trên, thêm <paramref name="loiTam"/> (vòng sửa 3, D7): <paramref name="loi"/> khác null mà <paramref name="loiTam"/> = true là lỗi TẠM — pha xác nhận gặp "0 dòng mà total &gt; 0" (Shopee trả trang rỗng thoáng qua):
    /// người gọi thử lại ở lượt ghé sau (tối đa <see cref="SoGheLoiDeBoLuot"/> lượt ghé liên tiếp lỗi thì bỏ lượt) thay vì BỎ ngay cả lượt đọc nhiều ngày.
    /// </summary>
    public static TienDoDocDan ApDungTrang(TienDoDocDan t, KetQuaTrangSp kq, bool laTrangDauCuaDanhSach, Func<int>? demDaThayCuaDanhSach, Func<int>? demMoiTrenTrang, out string? loi, out bool docLaiDanhSach, out bool loiTam)
    {
        docLaiDanhSach = false;
        loiTam = false;
        loi = null;
        var laXacNhan = LaPhaXacNhan(t.Pha);
        var laLive = t.Pha is PhaLive or PhaXacNhanLive;
        var tenDanhSach = laLive ? "SP đang bán" : "bản nháp";
        var tongDong = t.TongDong + kq.SoDong;
        var tongKhongDoc = t.TongKhongDoc + kq.SoKhongDocDuoc;
        var tongThieuSku = t.TongThieuSku + kq.SoThieuKhoaSku;
        loi = KiemChatLuongCongDon(tongDong, tongKhongDoc, tongThieuSku);
        if (loi is null && laTrangDauCuaDanhSach && kq.SoDong == 0 && (kq.Total ?? 0) > 0)
        {
            // D7: ở pha xác nhận đây là lỗi TẠM (trang rỗng thoáng qua) — thử lại ở lượt ghé sau; ở lần đọc thường vẫn là "nghi đọc hỏng" ⇒ bỏ lượt.
            loiTam = laXacNhan;
            loi = laXacNhan
                ? $"Xác nhận danh sách {tenDanhSach}: trang 1 đọc lại không có SP nào dù Shopee báo total={kq.Total} — trang rỗng tạm thời? thử lại ở lượt ghé sau, không chốt."
                : $"Danh sách {tenDanhSach} trang đầu không có SP nào dù Shopee báo total={kq.Total} — nghi đọc hỏng, dừng lượt, không chốt.";
        }

        // E5: xác nhận nhận trang 1 RỖNG kèm total 0 / không báo (nhánh trên chỉ bắt "rỗng mà total > 0") trong khi lần đọc trước ĐÃ thấy SP của danh sách này: không có gì khẳng định danh sách đã thật sự hết SP — lại có thể là
        // trang rỗng tạm thời (hoặc Shopee cắt cụt về 0) ⇒ KHÔNG coi là đạt, lỗi tạm như D7 (thử lại ở lượt ghé sau; đủ SoGheLoiDeBoLuot lượt ghé liền lỗi thì bỏ lượt). Danh sách vốn rỗng (chưa từng thấy SP nào) thì đạt như cũ.
        if (loi is null && laXacNhan && kq.SoDong == 0 && (kq.Total ?? 0) <= 0 && demDaThayCuaDanhSach is not null && demDaThayCuaDanhSach() > 0)
        {
            loiTam = true;
            loi = $"Xác nhận danh sách {tenDanhSach}: trang 1 đọc lại KHÔNG có SP nào (total {(kq.Total is { } tt ? tt.ToString(CultureInfo.InvariantCulture) : "không báo")}) trong khi lần đọc trước đã thấy {demDaThayCuaDanhSach()} SP — trang rỗng tạm thời? thử lại ở lượt ghé sau, không chốt.";
        }

        var soTrang = t.SoTrang + 1;
        if (loi is null && !laXacNhan && soTrang > TranTrangMoiDanhSach && kq.Tiep is not null)
        {
            loi = $"Danh sách {tenDanhSach} dài quá {TranTrangMoiDanhSach} trang — dừng lượt, không chốt.";
        }

        // E1: total LỚN NHẤT của MỌI trang đã đọc của danh sách này (kể cả các trang GIỮA, trang cuối và trang xác nhận) — mỗi lượt ghé có thể bị cắt cụt độc lập nên total của riêng trang đầu / trang cuối
        // (hai trang hay rơi vào lượt ghé cụt) không đủ: ca PbD_P1 (seed 162 / 401), total 40 → 150 → 30 mà chỉ 40 và 30 được so. Giữ RIÊNG với total trang đầu (TotalLive / TotalDraft) vì phần cho phép thiếu
        // của D4 chỉ tính theo total trang đầu → trang cuối; gộp chung thì phần SP mới đăng bị trừ nhầm hoặc mất (bản sửa thô "lấy total lớn nhất mọi trang" làm đỏ D4_PbCA_*).
        var totalMaxMoi = MaxCoNull(laLive ? t.TotalMaxLive : t.TotalMaxDraft, kq.Total);
        var m = t with
        {
            TongDong = tongDong, TongKhongDoc = tongKhongDoc, TongThieuSku = tongThieuSku,
            TotalMaxLive = laLive ? totalMaxMoi : t.TotalMaxLive, TotalMaxDraft = laLive ? t.TotalMaxDraft : totalMaxMoi,
        };
        // Pha xác nhận chỉ đọc MỘT trang (trang 1) nên luôn là "lần chốt kiểm đủ" của danh sách, dù trang đó còn con trỏ kế.
        var hetDanhSach = kq.Tiep is null || laXacNhan;
        // total của danh sách = LỚN NHẤT của total trang đầu, trang cuối và trang 1 đọc lại ở pha xác nhận (đọc lại lần 2 thì cũng giữ lớn nhất: danh sách chỉ được phép "dài ra" trong tính toán, không "ngắn đi").
        var totalCu = laLive ? t.TotalLive : t.TotalDraft;
        var totalMoi = totalCu;
        if (laTrangDauCuaDanhSach)
        {
            totalMoi = t.LanDoc <= 1 && !laXacNhan ? kq.Total : MaxCoNull(totalCu, kq.Total);   // lần đọc đầu: total trang đầu thay hẳn; đọc lại / xác nhận: giữ lớn nhất
        }

        if (hetDanhSach)
        {
            totalMoi = MaxCoNull(MaxCoNull(totalMoi, kq.Total), totalMaxMoi);   // E1: so thiếu theo total lớn nhất của MỌI trang, không chỉ trang đầu + trang cuối
        }

        // D5: total không biết ⇒ lần đọc thường không có gì để so (chờ pha xác nhận); pha xác nhận vẫn so số id lạ với ngưỡng theo số đã thấy.
        if (hetDanhSach && loi is null && demDaThayCuaDanhSach is not null && (totalMoi is not null || laXacNhan))
        {
            var thay = demDaThayCuaDanhSach();
            var nguong = NguongThieu(totalMoi ?? thay);
            // Pha xác nhận (C1): trang 1 đọc lại có quá ngưỡng id CHƯA từng thấy (D4: không kể SP mới đăng sau lúc lượt bắt đầu — người gọi đã loại) ⇒ lần đọc trước đã sót (đọc cụt) ⇒ coi như thiếu, kể cả khi total vẫn khớp số đã thấy.
            var moiTrenTrang = laXacNhan ? demMoiTrenTrang?.Invoke() ?? 0 : 0;
            // D4: lượt đọc kéo dài nhiều ngày thì shop đăng SP ở ĐẦU danh sách SAU khi ta đã đọc qua đó: SP mới nằm trong total của trang cuối mà ta KHÔNG BAO GIỜ thấy trong lần đọc này (trang xê dịch chỉ làm lặp, không làm sót).
            // total của trang CUỐI lớn hơn total của trang ĐẦU bao nhiêu thì cho phép thiếu bấy nhiêu (chỉ ở lần đọc thường): đó là phần danh sách "dài ra" trong lúc đọc. Không dùng cho pha xác nhận — ở đó total nhảy
            // từ số cụt lên số thật chính là dấu hiệu cần bắt (C1), còn SP mới đăng thật thì nằm trên trang 1 và đã được tính vào số đã thấy.
            var tangTrongLuc = !laXacNhan && kq.Total is { } totalCuoi && totalCu is { } totalDau ? Math.Max(0L, totalCuoi - totalDau) : 0L;
            var thieuTotal = totalMoi is { } tong && tong - thay - tangTrongLuc > nguong;
            var tongChu = totalMoi?.ToString(CultureInfo.InvariantCulture) ?? "?";
            // E1: trang KHÔNG phải trang đầu trả 0 dòng (hết danh sách ở đây) mà số id đã thấy đã vượt total của chính trang đó quá ngưỡng ⇒ total này thấp hơn thực tế ⇒ danh sách bị cắt cụt giữa chừng ⇒ nghi đọc thiếu:
            // đọc lại MỘT lần. Chỉ là nghi ngờ (người dùng xoá SP trong lúc đọc cũng làm id đã thấy vượt total) nên KHÔNG đủ để bỏ lượt ở lần đọc thứ hai.
            var viTriVuotTotal = !laXacNhan && !laTrangDauCuaDanhSach && kq.SoDong == 0 && kq.Total is { } totalTrang && thay - totalTrang > NguongThieu(totalTrang);
            var thieuThat = thieuTotal || moiTrenTrang > nguong;
            if (thieuThat || (viTriVuotTotal && t.LanDoc < SoLanDocToiDaMoiDanhSach))
            {
                if (t.LanDoc < SoLanDocToiDaMoiDanhSach)
                {
                    docLaiDanhSach = true;   // lần đọc 1 thiếu ⇒ đọc lại từ đầu, giữ id đã thấy
                }
                else if (laXacNhan)
                {
                    // D4: KHÔNG đổ cho "Shopee cắt cụt" — chỉ biết lần đọc lại vẫn thấy thiếu; nguyên nhân có thể là Shopee cắt cụt / xáo danh sách, hoặc shop thêm / xoá SP liên tục.
                    loi = $"Đã đọc hết danh sách {tenDanhSach} {t.LanDoc} lần mà trang 1 đọc lại ở lượt ghé sau vẫn cho thấy THIẾU: chỉ thấy {thay}/{tongChu} SP, {moiTrenTrang} SP trên trang 1 chưa từng thấy (ngưỡng {nguong:0.#}) — chưa rõ nguyên nhân (Shopee cắt cụt / xáo danh sách, hoặc shop thêm / xoá SP liên tục); BỎ lượt, KHÔNG chốt.";
                }
                else
                {
                    loi = $"Đọc hết danh sách {tenDanhSach} {t.LanDoc} lần mà chỉ thấy {thay}/{tongChu} SP (thiếu {(totalMoi is { } tg ? tg - thay - tangTrongLuc : 0)}, quá ngưỡng {nguong:0.#}{(tangTrongLuc > 0 ? $"; đã trừ {tangTrongLuc} SP do danh sách dài thêm trong lúc đọc" : string.Empty)}) — Shopee xáo trang giữa lúc đọc, đọc hỏng, hoặc shop thêm / xoá SP liên tục; BỎ lượt, KHÔNG chốt.";
                }
            }
            else if (totalMoi is null)
            {
                // D5: cả lần đọc lẫn lần xác nhận đều không có total ⇒ không có gì đối chiếu số SP đã đọc với danh sách thật (chỉ so được số id lạ ở trên, không đủ để biết danh sách đã đủ) ⇒ KHÔNG chốt.
                loi = $"Shopee không báo total của danh sách {tenDanhSach} ở cả lần đọc lẫn lần xác nhận — không đối chiếu được số SP đã đọc ({thay} SP) với danh sách thật; dừng lượt, KHÔNG chốt.";
            }
        }

        if (loi is not null)
        {
            // Vi phạm chốt chất lượng / thiếu lần hai / không có total: người gọi BỎ lượt (lỗi tạm D7 thì thử lại ở lượt ghé sau) — không chuyển pha, không tăng lần đọc (tiến độ trả về chỉ để ghi log).
            return m with { TotalLive = laLive ? totalMoi : m.TotalLive, TotalDraft = laLive ? m.TotalDraft : totalMoi };
        }

        var phaDoc = laLive ? PhaLive : PhaDraft;
        var phaXacNhan = laLive ? PhaXacNhanLive : PhaXacNhanDraft;
        // Sau danh sách này: live ⇒ draft; draft ⇒ đối chiếu.
        var phaKe = laLive ? PhaDraft : PhaDoiChieu;
        m = laLive
            ? m with { TotalLive = totalMoi, Size = kq.Size > 0 ? kq.Size : t.Size, SoTrang = laXacNhan ? 0 : soTrang }
            : m with { TotalDraft = totalMoi, Size = kq.Size > 0 ? kq.Size : t.Size, SoTrang = laXacNhan ? 0 : soTrang };
        if (docLaiDanhSach)
        {
            return m with { Pha = phaDoc, Cursor = null, Page = 1, SoTrang = 0, LanDoc = t.LanDoc + 1 };   // đọc lại từ đầu, giữ id đã thấy
        }

        if (laXacNhan)
        {
            return m with { Pha = phaKe, Cursor = null, Page = 1, Size = 0, SoTrang = 0, LanDoc = 1 };   // xác nhận đạt ⇒ danh sách kế
        }

        if (hetDanhSach)
        {
            // Đọc hết danh sách (B3 đạt) NHƯNG CHƯA đủ: phải đọc lại trang 1 ở một lượt ghé SAU (pha xác nhận); LanDoc giữ nguyên để biết còn được đọc lại danh sách hay không.
            return m with { Pha = phaXacNhan, Cursor = null, Page = 1, Size = 0, SoTrang = 0 };
        }

        return laLive
            ? m with { Cursor = kq.Tiep }
            : m with { Page = int.TryParse(kq.Tiep, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p > t.Page ? p : t.Page + 1 };
    }

    private static long? MaxCoNull(long? a, long? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

    /// <summary>Ngưỡng "thiếu" khi kiểm đủ: max(<see cref="NguongThieuTuyetDoi"/>, <see cref="NguongThieuTyLe"/> × <paramref name="total"/>). Thiếu NHIỀU HƠN ngưỡng thì coi là đọc thiếu.</summary>
    public static double NguongThieu(long total) => Math.Max(NguongThieuTuyetDoi, total * NguongThieuTyLe);

    /// <summary>
    /// CHỐT CHẤT LƯỢNG CỘNG DỒN trên cả lượt (cùng luật <c>checkReadableIds</c> + ngưỡng SKU của seller-sync-core.js: <c>max(5, 5%)</c>): quá nhiều dòng không đọc được id / thiếu KHOÁ SKU thì Shopee có thể đã đổi
    /// tên trường — không chốt (một ảnh chụp thủng là Hub đánh nhầm SP thật). null = ổn.
    /// </summary>
    public static string? KiemChatLuongCongDon(long tongDong, long tongKhongDoc, long tongThieuSku)
    {
        static double Nguong(long n) => Math.Max(5, n * 0.05);
        if (tongKhongDoc > 0)
        {
            var hopLe = tongDong - tongKhongDoc;
            if (hopLe <= 0 || tongKhongDoc > Nguong(tongDong))
            {
                return $"{tongKhongDoc}/{tongDong} dòng không đọc được id SP — có thể Shopee đã đổi tên trường id; dừng lượt, không chốt.";
            }
        }

        var soSp = tongDong - tongKhongDoc;
        if (soSp > 0 && tongThieuSku > Nguong(soSp))
        {
            return $"{tongThieuSku}/{soSp} SP không có khoá SKU (parent_sku / sku) — có thể Shopee đã đổi tên trường SKU; dừng lượt, không chốt.";
        }

        return null;
    }

    // ── Đối chiếu ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Danh sách NGHI VẤN lúc vào pha đối chiếu: SP Hub đang giữ (CHƯA gone, trạng thái live / draft) mà lượt đọc KHÔNG thấy (<paramref name="daThay"/>). Khoá <c>is_draft</c> theo trạng thái trên Hub.
    /// </summary>
    public static List<NghiVanSp> DungNghiVan(IEnumerable<SanPhamTrenHub> hub, IReadOnlyDictionary<long, string> daThay)
        => hub.Where(p => p.GoneAt is null && LaLiveHoacDraft(p.Status) && !daThay.ContainsKey(p.ItemId))
            .OrderBy(p => p.ItemId)
            .Select(p => new NghiVanSp(p.ItemId, string.Equals(p.Status, "draft", StringComparison.Ordinal), 0, 0, null, null))
            .ToList();

    private static bool LaLiveHoacDraft(string status)
        => string.Equals(status, "live", StringComparison.Ordinal) || string.Equals(status, "draft", StringComparison.Ordinal);

    /// <summary>Số SP Hub đang giữ mà chốt đếm: CHƯA gone, live / draft.</summary>
    public static int DemSpHubDangGiu(IEnumerable<SanPhamTrenHub> hub) => hub.Count(p => p.GoneAt is null && LaLiveHoacDraft(p.Status));

    /// <summary>Nghi vấn quá nhiều (nhiều hơn max(50, 5% số SP Hub đang giữ)) ⇒ câu lỗi nói HAI con số; ngược lại null.</summary>
    public static string? LyDoQuaNhieuNghiVan(int soNghiVan, int soSpHubGiu)
    {
        var tran = Math.Max(TranNghiVanTuyetDoi, (int)Math.Ceiling(soSpHubGiu * TranNghiVanTyLe));
        return soNghiVan > tran
            ? $"Hub đang giữ {soSpHubGiu} SP mà lượt đọc không thấy {soNghiVan} SP (quá ngưỡng {tran} = max({TranNghiVanTuyetDoi}, {TranNghiVanTyLe:P0} số SP Hub giữ)) — nghi đọc thiếu hoặc xáo trang, KHÔNG chốt. Lượt đọc kết thúc ở trạng thái lỗi."
            : null;
    }

    /// <summary>
    /// ÁP kết quả MỘT lần kiểm vào dòng nghi vấn (hàm thuần): <c>true</c> ⇒ 'con'; <c>false</c> ⇒ tính MỘT lần 'không còn' CHỈ khi lượt ghé khác lượt ghé của lần 'không còn' trước
    /// (<paramref name="gheId"/>); đủ <see cref="SoLanKhongConDeKetLuan"/> lần ⇒ 'khong-con'; <c>null</c> ⇒ +1 lần không biết, quá <see cref="SoLanNullToiDa"/> ⇒ 'con' (thà giữ).
    /// Dòng đã có kết luận thì GIỮ NGUYÊN.
    /// </summary>
    public static NghiVanSp ApDungKiem(NghiVanSp n, bool? ton, string gheId)
    {
        if (n.KetLuan is not null)
        {
            return n;
        }

        if (ton is true)
        {
            return n with { KetLuan = "con" };
        }

        if (ton is false)
        {
            if (string.Equals(n.GheCuoi, gheId, StringComparison.Ordinal))
            {
                return n;   // cùng lượt ghé: chưa phải lần xác nhận thứ hai
            }

            var lan = n.SoLanKhongCon + 1;
            return n with { SoLanKhongCon = lan, GheCuoi = gheId, KetLuan = lan >= SoLanKhongConDeKetLuan ? "khong-con" : null };
        }

        var nl = n.SoLanNull + 1;
        return n with { SoLanNull = nl, KetLuan = nl > SoLanNullToiDa ? "con" : null };
    }

    /// <summary>MỌI nghi vấn đã có kết luận (hoặc không có nghi vấn nào) ⇒ đủ điều kiện CHỐT.</summary>
    public static bool DaKiemXong(IReadOnlyCollection<NghiVanSp> nghiVan) => nghiVan.All(n => n.KetLuan is not null);

    /// <summary>
    /// Chọn các nghi vấn cần kiểm ở lượt ghé này: chưa có kết luận, chưa được kiểm trong CHÍNH lượt ghé này (<paramref name="daKiemTrongGhe"/>), tối đa <paramref name="soToiDa"/>, theo item_id tăng.
    /// </summary>
    public static List<NghiVanSp> ChonNghiVanCanKiem(IReadOnlyCollection<NghiVanSp> nghiVan, ISet<long> daKiemTrongGhe, int soToiDa)
        => nghiVan.Where(n => n.KetLuan is null && !daKiemTrongGhe.Contains(n.ItemId)).OrderBy(n => n.ItemId).Take(Math.Max(0, soToiDa)).ToList();

    /// <summary>Số việc (request) tối đa của MỘT lượt ghé kiểm bắt đầu từ đầu lượt ghé (vòng sửa 2, C4): hai request mỗi "đơn vị" K (một SP thường hỏi một hai câu), không dưới <see cref="SoViecKiemToiThieu"/> kể cả khi phanh
    /// hạ K xuống 1 (đối chứng trước + một SP hai câu + đối chứng sau) và không quá <see cref="TranViecKiemMotLuotGhe"/>. Phanh (K = 1 sau 429) nên vẫn kéo số request kiểm về mức tối thiểu.</summary>
    public static int SoViecKiemToiDa(int k) => Math.Min(TranViecKiemMotLuotGhe, Math.Max(SoViecKiemToiThieu, 2 * Math.Max(1, k)));

    // ── Chốt ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// KẾ HOẠCH CHỐT (vòng sửa 1 phần B, B1) — KHÔNG "chạm" lại bản ghi Hub nữa: chốt = lệnh riêng của Hub, đánh mất theo DANH SÁCH id đích danh (<see cref="KeHoachChot.IdMat"/> = SP có kết luận
    /// <c>khong-con</c> — đã kiểm "không còn" HAI lần ở HAI lượt ghé khác nhau, mỗi lượt có đối chứng đạt). Mọi SP khác (đã thấy, 'còn', không biết, mới xuất hiện) KHÔNG nằm trong danh sách ⇒ Hub không đụng tới.
    /// Số đếm lấy từ danh sách seller shop của Hub (một request rẻ): <paramref name="soSpHubGiu"/> = SP live + draft Hub đang giữ (chưa mất), <paramref name="soLiveHub"/> = số live (null = Hub không cho biết),
    /// <paramref name="soLiveDaThay"/> = số SP live lượt đọc đã thấy. Không chốt (<see cref="KeHoachChot.LyDoKhongChot"/>) khi: nghi vấn nhiều hơn max(50, 5% số SP Hub đang giữ); hoặc số live giữ lại
    /// (đã thấy + kết luận 'còn') &lt; 50% số live Hub đang giữ (khi Hub giữ ≥ 10), hoặc = 0 khi Hub giữ ≥ 1 (luật S3 cũ).
    /// </summary>
    public static KeHoachChot LapKeHoachChot(IReadOnlyCollection<NghiVanSp> nghiVan, int soLiveDaThay, int soSpHubGiu, long? soLiveHub)
    {
        var idMat = nghiVan.Where(n => n.KetLuan == "khong-con").Select(n => n.ItemId).OrderBy(i => i).ToList();
        var soLiveGiu = soLiveDaThay + nghiVan.Count(n => n.KetLuan == "con" && !n.IsDraft);
        var ly = LyDoQuaNhieuNghiVan(nghiVan.Count, soSpHubGiu) ?? DongBoSanPham.LyDoTuChoiTheoSoLive(soLiveGiu, soLiveHub);
        return new KeHoachChot(idMat, soSpHubGiu, soLiveHub, soLiveGiu, ly);
    }

    /// <summary>
    /// KẾT LUẬN MỘT LẦN KIỂM của một SP (vòng sửa 1 phần B, B4): mỗi lần kiểm hỏi CẢ <c>is_draft=false</c> VÀ <c>true</c> (<paramref name="a"/>, <paramref name="b"/> = hai câu trả lời; <paramref name="b"/> null = chưa hỏi vì <paramref name="a"/>
    /// đã ra "còn"). <c>true</c> (còn) khi MỘT trong hai ra <c>Ton = true</c>; <c>false</c> (không còn) CHỈ khi cả hai ra <c>Ton = false</c> với CÙNG MỘT mã <c>code</c> ≠ 0 và mã đó KHÔNG thuộc nhóm chặn / giới hạn
    /// đã biết (<see cref="MaCodeChanGioiHan"/>); còn lại <c>null</c> (không biết).
    /// </summary>
    public static bool? KetLuanMotLanKiem(KetQuaKiemSp a, KetQuaKiemSp? b)
    {
        if (a.Ton == true || b?.Ton == true)
        {
            return true;
        }

        if (b is not null && a.Ton == false && b.Ton == false && a.Code is { } ca && b.Code == ca && ca != 0 && !MaCodeChanGioiHan.Contains(ca))
        {
            return false;
        }

        return null;
    }

    /// <summary>Ghi danh sách id mất của kế hoạch chốt thành chuỗi (cột <c>chot_id_mat</c>): id cách nhau bằng dấu phẩy, tăng dần; rỗng = không mất SP nào.</summary>
    public static string GhiIdMat(IEnumerable<long> idMat) => string.Join(',', idMat.Distinct().OrderBy(i => i).Select(i => i.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Đọc lại chuỗi <see cref="GhiIdMat"/>; bỏ qua mẩu không phải số.</summary>
    public static List<long> DocIdMat(string? chuoi)
        => string.IsNullOrWhiteSpace(chuoi)
            ? []
            : chuoi.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => long.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(id => id > 0).ToList();

    // ── Phanh ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Thời gian chặn cả tài khoản khi gặp 429 hai vòng liên tiếp / 403 / captcha / chặn bot.</summary>
    public static readonly TimeSpan ThoiGianChan = TimeSpan.FromHours(24);

    /// <summary>Số vòng liền không gặp lỗi chặn thì K + 1 (tới trần cấu hình).</summary>
    public const int SoVongSachDeTangTrang = 3;

    /// <summary>Số vòng liên tiếp có 429 thì chặn 24 giờ.</summary>
    public const int SoVong429DeChan = 2;

    /// <summary>K hiện hành: số trang của phanh nhưng KHÔNG BAO GIỜ vượt trần cấu hình; chưa có phanh ⇒ trần.</summary>
    public static int TrangHieuLuc(PhanhSp? p, int tran)
    {
        var t = LichDongBoSp.ChuanHoaTrangMoiLuot(tran);
        return p is null ? t : Math.Clamp(p.TrangMoiLuot, 1, t);
    }

    public static bool DangBiChan(PhanhSp? p, DateTime nowUtc) => p?.ChanToiUtc is { } c && c > nowUtc;

    /// <summary>429 trong vòng này (tính MỘT lần mỗi vòng): K về 1, vòng sạch về 0, số vòng 429 liên tiếp +1; đủ <see cref="SoVong429DeChan"/> ⇒ chặn 24 giờ.</summary>
    public static PhanhSp Sau429(PhanhSp? p, DateTime nowUtc)
    {
        var v = (p?.Vong429LienTiep ?? 0) + 1;
        var chan = v >= SoVong429DeChan ? nowUtc + ThoiGianChan : p?.ChanToiUtc;
        return new PhanhSp(1, 0, v, chan, v >= SoVong429DeChan ? $"429 ở {v} vòng liên tiếp" : p?.LyDo);
    }

    /// <summary>403 / captcha / chặn bot MỘT lần ⇒ chặn 24 giờ ngay; K về 1.</summary>
    public static PhanhSp SauChan(PhanhSp? p, DateTime nowUtc, string lyDo)
        => new(1, 0, p?.Vong429LienTiep ?? 0, nowUtc + ThoiGianChan, lyDo);

    /// <summary>
    /// Một VÒNG có đọc SP mà KHÔNG gặp lỗi chặn: số vòng 429 liên tiếp về 0, vòng sạch +1; đủ <see cref="SoVongSachDeTangTrang"/> ⇒ K + 1 (tới <paramref name="tran"/>), vòng sạch về 0.
    /// Mốc chặn (nếu có và đã qua) được xoá.
    /// </summary>
    public static PhanhSp SauVongSach(PhanhSp? p, int tran, DateTime nowUtc)
    {
        var t = LichDongBoSp.ChuanHoaTrangMoiLuot(tran);
        var k = TrangHieuLuc(p, t);
        var sach = (p?.VongSach ?? 0) + 1;
        if (sach >= SoVongSachDeTangTrang)
        {
            sach = 0;
            k = Math.Min(t, k + 1);
        }

        var chan = p?.ChanToiUtc is { } c && c > nowUtc ? c : (DateTime?)null;
        return new PhanhSp(k, sach, 0, chan, chan is null ? null : p?.LyDo);
    }
}
