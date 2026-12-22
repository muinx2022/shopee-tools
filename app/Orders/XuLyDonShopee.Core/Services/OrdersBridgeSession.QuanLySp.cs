using System.Text.Json;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Core.Services;

/// <summary>Việc "Tự động Product Man" chạy lần lượt từng shop (plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md, plans/2026-12-10-auto-product-man-ribbon.md).</summary>
public enum ViecQuanLySp
{
    /// <summary>Đồng bộ SP (đọc SP đang bán của shop rồi đẩy lên Hub) — việc của nút "Đồng bộ SP" của extension Product Man.</summary>
    DongBo,

    /// <summary>Gắn video (gắn video vào SP; chuỗi đợt tự chạy tới hết) — việc của "Gắn video" của extension Product Man. Bản nháp gắn xong được ĐĂNG.</summary>
    Video,

    /// <summary>Xoá TOÀN BỘ bản nháp của shop (không hoàn tác) — lõi <c>prepareDelete</c> + <c>confirmDelete</c> của extension Product Man, tự xác nhận bằng chính số đếm + planId của kế hoạch. App phải hỏi người dùng MỘT lần trước khi chạy.</summary>
    XoaNhap,

    /// <summary>Xoá SP ĐANG BÁN theo YÊU CẦU XOÁ đã xác nhận (số gõ ở Product Man, <c>confirmedCount</c> &gt; 0) — dùng ĐÚNG lõi xoá của panel extension Product Man (đọc yêu cầu Hub + SP đang bán → kế hoạch → claim → xoá theo lô, kiểm lại yêu cầu trước MỖI lô → báo Hub).
    /// Chỉ chạy shop có yêu cầu (tham số <c>mucTieuXoaLive</c> của <see cref="OrdersBridgeSession.ChayQuanLySpMoiShopAsync"/>); không cần hỏi xác nhận lần nữa (người dùng đã gõ số khi tạo yêu cầu).</summary>
    XoaSpDangBan,

    /// <summary>Upload file Excel sản phẩm từ thư mục xuất của Product Man lên trang Đăng Hàng Loạt của từng shop (tối đa 5 file xử lý song song, chờ xong hết mới sang shop kế).</summary>
    UploadSp,
}

/// <summary>Tên hiển thị / tên gọi lệnh của <see cref="ViecQuanLySp"/>.</summary>
public static class ViecQuanLySpExt
{
    /// <summary>Tên hiển thị trên ribbon / bảng kết quả / nhật ký.</summary>
    public static string TenViec(this ViecQuanLySp v) => v switch
    {
        ViecQuanLySp.DongBo => "Đồng bộ SP",
        ViecQuanLySp.Video => "Gắn video",
        ViecQuanLySp.XoaNhap => "Xoá bản nháp",
        ViecQuanLySp.XoaSpDangBan => "Xoá SP đang bán",
        ViecQuanLySp.UploadSp => "Upload sản phẩm",
        _ => v.ToString(),
    };

    /// <summary>Giá trị trường <c>viec</c> của lệnh <c>sellerApp</c> gửi extension Đơn hàng.</summary>
    public static string TenLenh(this ViecQuanLySp v) => v switch
    {
        ViecQuanLySp.DongBo => "sync",
        ViecQuanLySp.Video => "video",
        ViecQuanLySp.XoaNhap => "deleteDrafts",
        ViecQuanLySp.XoaSpDangBan => "deleteLive",
        ViecQuanLySp.UploadSp => "uploadProducts",
        _ => "sync",
    };
}

/// <summary>Một câu tiến độ của lượt Quản lý SP: shop thứ <paramref name="ShopSo"/>/<paramref name="TongShop"/> đang chạy và chữ extension báo.</summary>
public sealed record TienDoQuanLySp(int ShopSo, int TongShop, string ShopName, string Text);

/// <summary>Kết quả xuất / ghép file Excel cho MỘT shop sau khi tải bản mẫu nâng cao về.</summary>
public sealed record AutoUploadExportOutcome(
    bool Ok,
    IReadOnlyList<string> Files,
    string Summary,
    bool NothingToUpload = false);

/// <summary>
/// Đường ống Auto Upload 4 bước cho mỗi shop được chọn từ form Upload sản phẩm:
/// (1) tải bản mẫu nâng cao theo <paramref name="CategoryName"/> →
/// (2) ghép file Excel nguồn + bản mẫu vừa tải (<paramref name="ExportForShopAsync"/>) →
/// (3) upload các file .xlsx tại <c>/portal/product-mass/import/upload</c> →
/// (4) tự động kích hoạt "Hiển thị bản nháp" của extension Product Man.
/// </summary>
public sealed record AutoUploadShopPipeline(
    string CategoryName,
    string TempTemplateRootDir,
    Func<ShopListItem, bool> MatchSelectedShop,
    Func<ShopListItem, string, string?, Action<string>, CancellationToken, Task<AutoUploadExportOutcome>> ExportForShopAsync,
    Action<ShopListItem>? OnShopUploaded = null);

/// <summary>Kết quả Quản lý SP của MỘT shop (<paramref name="Ok"/> = extension báo xong không lỗi). <paramref name="Loai"/> = <c>loai</c> lỗi (vd "rate-limit" = Shopee từ chối riêng shop này bằng 429); null khi OK / không phân loại. <paramref name="CanhBao"/> = extension báo xong (Ok) NHƯNG có SP không xoá được vì Shopee KHOÁ (vd đang khuyến mãi): lượt đã hoàn tất, <paramref name="TomTat"/> là ghi chú cho người dùng — KHÔNG phải lỗi.</summary>
public sealed record KetQuaQuanLySpMotShop(string ShopLogin, string ShopName, bool Ok, string TomTat, string? Loai = null, bool CanhBao = false)
{
    /// <summary>Shop bị Shopee từ chối (403 / 429) và được HOÃN cuối lượt nhưng CHƯA được thử lại (kết quả thử lại có tiền tố "thử lại:"): kết quả này chưa phải kết luận cuối.</summary>
    public bool LaHoanChuaThuLai => !Ok && Loai is "rate-limit" or "forbidden" && !TomTat.StartsWith("thử lại:", StringComparison.Ordinal);
}

/// <summary>
/// Kết quả cả lượt Quản lý SP.
/// </summary>
/// <param name="Shops">Các shop ĐÃ chạy (kể cả shop lỗi), theo thứ tự.</param>
/// <param name="TongShop">Tổng số shop của tài khoản (0 nếu chưa đọc được).</param>
/// <param name="Captcha">Rơi captcha — lượt dừng.</param>
/// <param name="LyDoDung">Lý do DỪNG SỚM cả lượt khi còn shop chưa chạy (captcha, phiên đăng nhập hỏng, Product Man chưa sẵn sàng, Shopee giới hạn tốc độ, không về được trang chọn shop); null = chạy hết danh sách.</param>
/// <param name="Loi">Lỗi trước khi chạy được shop nào (đăng nhập, đọc shop…); null = không có.</param>
/// <param name="ShopGayDung"><see cref="KetQuaQuanLySpMotShop.ShopLogin"/> (= <see cref="OrdersBridgeSession.KhoaShop"/>) của shop mà KẾT QUẢ của nó làm dừng cả lượt (captcha, login, no-app, hub, no-ext, shop kích hoạt luật 429 liên tiếp — cả ở lần thử lại cuối lượt); null = lượt không dừng sớm hoặc dừng không do kết quả một shop (vd "không về được trang chọn shop sau shop X": X vẫn có kết quả). Vòng chạy tiếp dùng nó để KHÔNG tính shop đó là đã tới lượt.</param>
public sealed record KetQuaQuanLySp(
    IReadOnlyList<KetQuaQuanLySpMotShop> Shops, int TongShop, bool Captcha, string? LyDoDung, string? Loi, string? ShopGayDung = null)
{
    /// <summary>PURE — câu tổng kết một dòng, vd "Đồng bộ xong 11/12 shop, lỗi 1: Shop A (429 ...)". Không có shop nào chạy mà có lỗi ⇒ trả chính lỗi.</summary>
    public string CauTongKet(ViecQuanLySp viec)
    {
        var ten = viec.TenViec();
        if (Shops.Count == 0 && Loi is not null) { return $"{ten}: không chạy được — {Loi}"; }
        var ok = Shops.Count(s => s.Ok);
        var hong = Shops.Where(s => !s.Ok).ToList();
        var tong = TongShop > 0 ? TongShop : Shops.Count;
        var cau = $"{ten} xong {ok}/{tong} shop";
        if (hong.Count > 0)
        {
            cau += $", lỗi {hong.Count}: " + string.Join("; ", hong.Take(3).Select(s => $"{s.ShopName} ({s.TomTat})"))
                + (hong.Count > 3 ? $"; … (+{hong.Count - 3})" : string.Empty);
        }
        // ≤ 3 shop lỗi: tên đã nằm trong phần chi tiết; nhiều hơn thì liệt kê ĐỦ tên để người dùng chạy lại.
        if (hong.Count > 3) { cau += ". Cần chạy lại: " + string.Join(", ", hong.Select(h => h.ShopName)); }
        // 429 ở MỘT shop (không phải giới hạn chung): nói rõ là Shopee từ chối riêng shop đó; lượt dừng vì 429 liên tiếp thì lý do dừng đã nói.
        var riengShop = hong.Where(s => s.Loai == "rate-limit").Select(s => s.ShopName).ToList();
        if (riengShop.Count > 0 && LyDoDung?.StartsWith(OrdersBridgeSession.TienToLyDoRateLimitLienTiep, StringComparison.Ordinal) != true)
        {
            cau += $". Shopee từ chối riêng {riengShop.Count} shop (429, không phải giới hạn chung): " + string.Join(", ", riengShop);
        }
        if (LyDoDung is not null) { cau += $". DỪNG SỚM: {LyDoDung}"; }
        else if (Loi is not null) { cau += $". Lỗi: {Loi}"; }
        return cau;
    }
}

// Phần "TỰ ĐỘNG PRODUCT MAN" — app tự chạy Đồng bộ SP / Gắn video / Xoá bản nháp lần lượt từng shop trong CỬA SỔ XEM (làn Xem, extension Product Man được nạp).
// Khung (đóng cửa sổ cũ, mượn hồ sơ xem, để cửa sổ lại) là của `AccountsViewModel.MoTrenHoSoXemAsync`; file này chỉ là THÂN lệnh.
public sealed partial class OrdersBridgeSession
{
    /// <summary>Nghỉ giữa hai shop của Đồng bộ / Gắn video / Xoá bản nháp — cận DƯỚI: 1 phút.</summary>
    internal static readonly TimeSpan NghiQuanLySpToiThieu = TimeSpan.FromSeconds(60);

    /// <summary>Nghỉ giữa hai shop của Đồng bộ / Gắn video / Xoá bản nháp — cận TRÊN: 2 phút.</summary>
    internal static readonly TimeSpan NghiQuanLySpToiDa = TimeSpan.FromSeconds(120);

    /// <summary>Nghỉ giữa hai shop của Auto Upload sản phẩm — cận DƯỚI: 3 phút.</summary>
    internal static readonly TimeSpan NghiUploadSpToiThieu = TimeSpan.FromMinutes(3);

    /// <summary>Nghỉ giữa hai shop của Auto Upload sản phẩm — cận TRÊN: 5 phút.</summary>
    internal static readonly TimeSpan NghiUploadSpToiDa = TimeSpan.FromMinutes(5);

    /// <summary>Hạn extension Đơn hàng phải báo NHẬN lệnh <c>sellerApp</c> ở shop ĐẦU TIÊN — bản extension cũ không biết lệnh thì im lặng; quá hạn ⇒ dừng cả lượt (no-ext) thay vì chờ 10–15 phút mỗi shop. Test chỉnh được.</summary>
    internal static TimeSpan HanNhanLenhQuanLySp = TimeSpan.FromSeconds(60);

    /// <summary>Câu dừng cả lượt khi extension Product Man / Đơn hàng không đáp lệnh — nói rõ cách sửa.</summary>
    internal const string LyDoDungNoExt = "extension Product Man không phản hồi — publish lại Suite (publish-suite.cmd) rồi thử lại";

    /// <summary>Hạn gửi lệnh huỷ <c>sellerAppStop</c> (best-effort): cầu nối đã đứt thì thôi, đừng chờ nối lại 90 giây.</summary>
    internal static readonly TimeSpan HanGuiHuyQuanLySp = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <b>Quản lý SP — lần lượt từng shop.</b> Vào picker như <see cref="MoDenDanhSachShopAsync"/> (nạp Product Man + cấp khoá <paramref name="khoa"/>), đọc shop, rồi mỗi shop:
    /// <c>openShopDetail</c> → <c>sellerApp</c> (extension nhờ Product Man chạy <paramref name="viec"/>) → chờ gói kết quả (hạn IM LẶNG + trần, mỗi gói tiến độ làm mới hạn) → về picker → nghỉ ngắn → shop kế.
    /// <para><b>Dừng cả lượt</b> khi captcha, <c>loai</c> = login / no-app (Product Man chưa sẵn sàng — các shop sau cũng hỏng) / hub / no-ext (extension không đáp) / rate-limit KHI 429 lặp ở ba shop liên tiếp (hoặc hai shop liên tiếp mà đã hết lần chờ nguội — xem <see cref="QuyetDinhSauLoaiLoi"/>; 429 lẻ một / hai shop thì chỉ hoãn cuối lượt), hoặc không về được picker. Lỗi khác ⇒ ghi shop lỗi rồi sang shop kế.
    /// Huỷ ⇒ gửi <c>sellerAppStop</c> rồi ném <see cref="OperationCanceledException"/> (cửa sổ do tầng App đóng).</para>
    /// <para>KHÔNG đóng trình duyệt ở bất kỳ lối ra nào (cửa sổ xem ở LẠI trang chọn shop cho người dùng); mọi lối ra không huỷ đều nhả <c>chrome.debugger</c>.</para>
    /// <para>Không ném gì khác ngoài huỷ: mọi hỏng hóc thành <see cref="KetQuaQuanLySp.Loi"/> / <see cref="KetQuaQuanLySp.LyDoDung"/>.</para>
    /// </summary>
    /// <param name="khoa">Khoá điều khiển (16–128 ký tự [0-9a-f]) — ghi vào app-config.json của bản chép Product Man và gửi kèm lệnh xuống extension Đơn hàng.</param>
    /// <param name="tienDo">Nhận chữ tiến độ (gọi từ mọi luồng; lỗi trong callback bị nuốt).</param>
    /// <param name="khiXongShop">Gọi NGAY khi mỗi shop có kết quả (xong / lỗi) — để form hiện bảng kết quả dần, không đợi hết lượt. Lỗi trong callback bị nuốt.</param>
    /// <param name="mucTieuXoaLive">CHỈ cho <see cref="ViecQuanLySp.XoaSpDangBan"/>: nhãn shop trên picker (<see cref="KhoaShop"/>) → shop_id Shopee mà yêu cầu xoá nhắm tới. Vòng CHỈ đi qua các shop có trong bảng này; shop_id đọc được từ <c>shop_info</c> sau khi mở shop PHẢI bằng giá trị trong bảng, không thì shop bị ghi lỗi và KHÔNG xoá gì. Thiếu / rỗng ⇒ việc này không chạy.</param>
    /// <param name="chonShop">Chạy tiếp theo vòng (plans/2026-12-11-tu-dong-chay-tiep-theo-vong.md): nhận danh sách shop vừa đọc (đã lọc theo <paramref name="mucTieuXoaLive"/> nếu có) và trả danh sách SẼ chạy (phần chưa xong trong vòng, giữ thứ tự picker). <c>TongShop</c> và số [i/n] tính theo danh sách đã chọn. Trả rỗng ⇒ kết quả <c>Loi</c>, không mở shop nào; ném lỗi ⇒ chạy cả danh sách. Null ⇒ chạy mọi shop (hành vi cũ).</param>
    /// <param name="khiXacMinhShop">Gọi khi đã XÁC MINH CHẮC shop vừa mở: (dòng picker, shop_id đọc từ <c>shop_info</c>, tên shop_info). Khác null ⇒ MỖI shop (mọi việc) đọc <c>shop_info</c> lặp tới khi chắc (cùng luật xác minh của lượt Xoá bản nháp); không chắc ⇒ KHÔNG gọi (việc vẫn chạy). Null ⇒ không đọc thêm (hành vi cũ). Lỗi trong callback bị nuốt.</param>
    /// <param name="khiDaGuiLenhGanVideo">Gắn video: gọi NGAY SAU <c>SendAsync</c> lệnh <c>sellerApp</c> video (không gọi ở nhịp "Đang mở shop..."). Lỗi trong callback bị nuốt.</param>
    public async Task<KetQuaQuanLySp> ChayQuanLySpMoiShopAsync(
        OrdersLoginParams login, ViecQuanLySp viec, string khoa, Action<TienDoQuanLySp>? tienDo, CancellationToken ct = default,
        Action<KetQuaQuanLySpMotShop>? khiXongShop = null, Action<ShopListItem, string, string?>? khiXacMinhShop = null,
        IReadOnlyDictionary<string, string>? mucTieuXoaLive = null,
        Func<IReadOnlyList<ShopListItem>, IReadOnlyList<ShopListItem>>? chonShop = null,
        Func<ShopListItem, IReadOnlyList<string>>? timFileUpload = null,
        AutoUploadShopPipeline? uploadPipeline = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? itemIdsTheoShop = null,
        Action? khiDaGuiLenhGanVideo = null)
    {
        var ketQua = new List<KetQuaQuanLySpMotShop>();
        ShopGayDungLuotNay = null;
        _itemIdsTheoShop = itemIdsTheoShop;
        // Chặn SỚM, trước mọi việc (không đặt khoá, không phóng trình duyệt, không nhả debugger của một cầu nối chưa dùng).
        if (login.KieuDangNhap == KieuDangNhap.VaoThang)
        {
            return new KetQuaQuanLySp(ketQua, 0, false, null, "Tài khoản \"vào thẳng banhang\" chỉ có MỘT shop — chưa hỗ trợ Quản lý SP theo list shop.");
        }

        _napProductMan = true;
        _appDriveKey = khoa;
        _choPhepXoaNhap = viec == ViecQuanLySp.XoaNhap;   // chỉ cửa sổ mở cho lượt Xoá bản nháp mới có cờ xoá
        _choPhepXoaLive = viec == ViecQuanLySp.XoaSpDangBan;   // cờ RIÊNG của lượt xoá SP đang bán (không dùng chung cờ xoá nháp)
        if (viec == ViecQuanLySp.XoaSpDangBan && (mucTieuXoaLive is null || mucTieuXoaLive.Count == 0))
        {
            return new KetQuaQuanLySp(ketQua, 0, false, null, "Không có shop nào có yêu cầu xoá để chạy.");
        }
        if (viec == ViecQuanLySp.UploadSp && timFileUpload is null && uploadPipeline is null)
        {
            return new KetQuaQuanLySp(ketQua, 0, false, null, "Chưa có cấu hình upload sản phẩm.");
        }
        var tong = 0;
        var huy = false;
        try
        {
            DatKieuDangNhap(login);
            var err = await LoginAndReachPickerAsync(login, ct).ConfigureAwait(false);
            if (_channel.CaptchaSeen)
            {
                return new KetQuaQuanLySp(ketQua, 0, true, null, "Rơi vào trang verify/captcha khi vào Seller Centre.");
            }
            if (err is not null)
            {
                return new KetQuaQuanLySp(ketQua, 0, false, null, err);
            }

            var shops = await DocShopQuanLySpCoThuLaiAsync(login, ct).ConfigureAwait(false);
            if (_channel.CaptchaSeen)
            {
                return new KetQuaQuanLySp(ketQua, 0, true, null, "Rơi vào trang verify/captcha khi đọc danh sách shop.");
            }
            if (viec == ViecQuanLySp.XoaSpDangBan && mucTieuXoaLive is not null)
            {
                // Chỉ các shop CÓ yêu cầu xoá (nhãn picker khớp bảng đích); shop khác không mở, không xác minh, không nghỉ chờ.
                shops = shops.Where(s => mucTieuXoaLive.ContainsKey(KhoaShop(s))).ToList();
                if (shops.Count == 0)
                {
                    return new KetQuaQuanLySp(ketQua, 0, false, null, "Không thấy shop nào có yêu cầu xoá trong list shop của tài khoản này.");
                }
            }
            Dictionary<ShopListItem, IReadOnlyList<string>>? fileUploadTheoShop = null;
            if (viec == ViecQuanLySp.UploadSp && uploadPipeline is not null)
            {
                shops = shops.Where(s => uploadPipeline.MatchSelectedShop(s)).ToList();
                if (shops.Count == 0)
                {
                    return new KetQuaQuanLySp(ketQua, 0, false, null, "Không thấy shop nào đã chọn trong list shop của tài khoản này.");
                }
            }
            else if (viec == ViecQuanLySp.UploadSp && timFileUpload is not null)
            {
                fileUploadTheoShop = new Dictionary<ShopListItem, IReadOnlyList<string>>(ReferenceEqualityComparer.Instance);
                var coFile = new List<ShopListItem>();
                var boQuaKhongFile = new List<string>();
                foreach (var s in shops)
                {
                    var ds = timFileUpload(s) ?? Array.Empty<string>();
                    if (ds.Count > 0)
                    {
                        fileUploadTheoShop[s] = ds;
                        coFile.Add(s);
                    }
                    else
                    {
                        boQuaKhongFile.Add(s.ShopName);
                    }
                }
                if (boQuaKhongFile.Count > 0)
                {
                    L($"[Quản lý SP — {viec.TenViec()}] Bỏ qua {boQuaKhongFile.Count} shop không có file .xlsx trong thư mục xuất: "
                      + string.Join(", ", boQuaKhongFile.Take(5)) + (boQuaKhongFile.Count > 5 ? $", … (+{boQuaKhongFile.Count - 5})" : string.Empty));
                }
                shops = coFile;
                if (shops.Count == 0)
                {
                    return new KetQuaQuanLySp(ketQua, 0, false, null, "Không tìm thấy file .xlsx nào khớp với các shop của tài khoản này trong thư mục xuất.");
                }
            }
            tong = shops.Count;
            if (shops.Count == 0)
            {
                return new KetQuaQuanLySp(ketQua, 0, false, null, "Không đọc được shop nào.");
            }

            var nhan = viec.TenViec();
            var soShopDocDuoc = shops.Count;
            if (chonShop is not null)
            {
                // Chạy tiếp theo vòng: người gọi chọn lại danh sách (giữ thứ tự picker). Lỗi trong callback ⇒ chạy cả danh sách như cũ; rỗng ⇒ không mở shop nào.
                try
                {
                    var chon = chonShop(shops);
                    if (chon is not null) { shops = chon.ToList(); }
                }
                catch (Exception ex)
                {
                    L($"[Quản lý SP — {nhan}] chọn shop theo vòng lỗi, chạy cả danh sách: " + ex.Message);
                }
                if (shops.Count == 0)
                {
                    return new KetQuaQuanLySp(ketQua, 0, false, null, "Danh sách shop cần chạy (sau khi chọn theo vòng) rỗng — không mở shop nào.");
                }
                tong = shops.Count;
            }
            L($"[Quản lý SP — {nhan}] {shops.Count} shop" + (shops.Count != soShopDocDuoc ? $" (đã chọn từ {soShopDocDuoc} shop đọc được)" : string.Empty) + " — bắt đầu.");
            var (lyDoDung, shopGayDung) = await ChayCacShopQuanLySpAsync(shops, viec, khoa, nhan, ketQua, tienDo, khiXongShop, khiXacMinhShop, mucTieuXoaLive, fileUploadTheoShop, uploadPipeline, ct, khiDaGuiLenhGanVideo).ConfigureAwait(false);
            return new KetQuaQuanLySp(ketQua, tong, _channel.CaptchaSeen && lyDoDung is not null && lyDoDung.StartsWith("captcha", StringComparison.OrdinalIgnoreCase), lyDoDung, null, shopGayDung);
        }
        catch (OperationCanceledException) { huy = true; throw; }
        catch (TimeoutException)
        {
            L("Quản lý SP: hết thời gian chờ phản hồi từ extension.");
            return new KetQuaQuanLySp(ketQua, tong, false, null, "Hết thời gian chờ phản hồi từ extension.");
        }
        catch (Exception ex)
        {
            L("Quản lý SP lỗi: " + ex);
            return new KetQuaQuanLySp(ketQua, tong, false, null, ex.Message);
        }
        finally
        {
            // Cửa sổ ở lại cho người dùng ở MỌI lối ra (kể cả lỗi): nhả debugger cho sạch banner. HUỶ thì tầng App đóng cửa sổ — bỏ qua.
            if (!huy)
            {
                await ThuNhaDebuggerAsync(_channel, _log, CancellationToken.None, chiKhiDaNoi: true).ConfigureAwait(false);
            }
            _itemIdsTheoShop = null;
        }
    }

    /// <summary>Kết cục MỘT lần chạy một shop (chưa ghi vào danh sách kết quả — người gọi quyết định ghi / thay).</summary>
    /// <param name="Mot">Kết quả của shop (luôn có).</param>
    /// <param name="Loai"><c>loai</c> lỗi extension báo (hoặc suy từ chữ, vd "forbidden"); null khi OK.</param>
    /// <param name="DungCaLuot">Lý do dừng cả lượt đã rõ ngay tại shop (captcha, extension không nhận lệnh); null = để người gọi xét theo <paramref name="Loai"/>.</param>
    /// <param name="BoQuaDongTab">Đừng đóng tab shop (captcha: người dùng cần thấy trang).</param>
    private sealed record KetCucMotShopQlsp(KetQuaQuanLySpMotShop Mot, string? Loai, string? DungCaLuot, bool BoQuaDongTab);

    /// <summary>
    /// Khoá (<see cref="KhoaShop"/>) của shop mà KẾT QUẢ đã làm dừng cả lượt, đặt NGAY lúc quyết định dừng (trước bước đóng tab best-effort có thể bị huỷ) và xoá ở đầu mỗi
    /// <see cref="ChayQuanLySpMoiShopAsync"/>. Host đọc khi lượt bị huỷ giữa chừng (không có <see cref="KetQuaQuanLySp"/>) để vòng chạy tiếp không tính shop đó là đã tới lượt. Null = chưa có shop gây dừng.
    /// </summary>
    public string? ShopGayDungLuotNay { get; internal set; }

    /// <summary>Vòng shop của <see cref="ChayQuanLySpMoiShopAsync"/>. Trả (lý do dừng sớm — null = chạy hết, <see cref="KetQuaQuanLySp.ShopGayDung"/>).</summary>
    private async Task<(string? LyDoDung, string? ShopGayDung)> ChayCacShopQuanLySpAsync(
        IReadOnlyList<ShopListItem> shops, ViecQuanLySp viec, string khoa, string nhan,
        List<KetQuaQuanLySpMotShop> ketQua, Action<TienDoQuanLySp>? tienDo, Action<KetQuaQuanLySpMotShop>? khiXongShop,
        Action<ShopListItem, string, string?>? khiXacMinhShop, IReadOnlyDictionary<string, string>? mucTieuXoaLive,
        IReadOnlyDictionary<ShopListItem, IReadOnlyList<string>>? fileUploadTheoShop, AutoUploadShopPipeline? uploadPipeline, CancellationToken ct,
        Action? khiDaGuiLenhGanVideo = null)
    {
        void BaoKetQua(KetQuaQuanLySpMotShop mot)
        {
            try { khiXongShop?.Invoke(mot); } catch { /* bảng kết quả là phụ */ }
        }
        void ThemKetQua(KetQuaQuanLySpMotShop mot) { ketQua.Add(mot); BaoKetQua(mot); }
        void ThayKetQua(int viTri, KetQuaQuanLySpMotShop mot) { ketQua[viTri] = mot; BaoKetQua(mot); }
        void BaoTienDo(int i, string tenShop, string text)
        {
            try { tienDo?.Invoke(new TienDoQuanLySp(i + 1, shops.Count, tenShop, text)); } catch { /* tiến độ là phụ */ }
        }

        var soLanCho429 = LaLanWorker ? _soLanCho429Worker : 0;
        // Số shop LIỀN TRƯỚC (kể cả shop vừa xong) kết thúc bằng 429: 429 lẻ một shop là Shopee từ chối RIÊNG shop đó (hoãn cuối lượt), 429 ở shop kế tiếp mới là giới hạn thật (chờ nguội).
        var so429LienTiep = LaLanWorker ? _so429LienTiepWorker : 0;
        var ten429LienTiep = LaLanWorker ? new List<string>(_ten429LienTiepWorker) : new List<string>();   // tên các shop trong chuỗi 429 liên tiếp hiện tại (để ghi vào lý do dừng)
        var cuoiLuot = new List<(int ViTriShop, int ViTriKetQua, string Loai)>();
        void GhiBoDem429Worker()
        {
            if (!LaLanWorker) return;
            _soLanCho429Worker = soLanCho429;
            _so429LienTiepWorker = so429LienTiep;
            _ten429LienTiepWorker.Clear();
            _ten429LienTiepWorker.AddRange(ten429LienTiep);
        }

        for (var i = 0; i < shops.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var shop = shops[i];
            if (TruocMoiShopQuanLySpAsync is { } truocShop)
            {
                var loiTruocShop = await truocShop(shop, ct).ConfigureAwait(false);
                if (loiTruocShop is not null)
                {
                    ShopGayDungLuotNay = KhoaShop(shop);
                    return (loiTruocShop, KhoaShop(shop));
                }
            }
            var kc = await ChayMotShopQuanLySpAsync(shops, i, laThuLai: false, viec, khoa, nhan, tienDo, khiXacMinhShop, mucTieuXoaLive, fileUploadTheoShop, uploadPipeline, ct, khiDaGuiLenhGanVideo).ConfigureAwait(false);
            ThemKetQua(kc.Mot);
            var viTriKq = ketQua.Count - 1;
            var daThuLaiSauCho = false;
            var so429Truoc = so429LienTiep;
            string? dungCaLuot = null;

            while (true)
            {
                if (kc.DungCaLuot is not null) { dungCaLuot = kc.DungCaLuot; break; }
                var hanhDong = QuyetDinhSauLoaiLoi(kc.Loai, so429Truoc, soLanCho429, daThuLaiSauCho);
                if (hanhDong == HanhDongSauLoi.DungCaLuot)
                {
                    dungCaLuot = kc.Loai == "rate-limit"
                        ? LyDoDungRateLimitLienTiep(ten429LienTiep.Append(shop.ShopName).ToList(), soLanCho429)
                        : LyDoDungTheoLoai(kc.Loai, shop.ShopName, kc.Mot.TomTat);
                    break;
                }
                if (hanhDong == HanhDongSauLoi.ThuLaiCuoiLuot)
                {
                    cuoiLuot.Add((i, viTriKq, kc.Loai ?? "forbidden"));
                    if (kc.Loai == "rate-limit") { L($"[Quản lý SP — {nhan} {i + 1}/{shops.Count}] {shop.ShopName}: Shopee từ chối riêng shop này (429) — hoãn thử lại cuối lượt, không chờ nguội."); }
                    break;
                }
                if (hanhDong == HanhDongSauLoi.DiTiep) { break; }

                // ChoRoiThuLai (429 ở shop thứ HAI liên tiếp = giới hạn thật): về picker, chờ nguội, rồi thử lại ĐÚNG shop này một lần.
                var veTruoc = await _flow.DongTabShopAsync(ct).ConfigureAwait(false);
                if (veTruoc != KetQuaVePicker.VeDuoc) { return ($"không về được trang chọn shop sau shop {shop.ShopName}", null); }
                soLanCho429++;
                GhiBoDem429Worker();
                var den = GioHienTaiQuanLySp().Add(ChoSauRateLimit);
                var cauCho = CauChoRateLimit(den);
                L($"[Quản lý SP — {nhan} {i + 1}/{shops.Count}] {shop.ShopName}: {cauCho} (lần chờ {soLanCho429}/{SoLanChoRateLimitToiDa}).");
                BaoTienDo(i, shop.ShopName, cauCho);
                await ChoQuanLySpAsync(ChoSauRateLimit, ct).ConfigureAwait(false);

                kc = await ChayMotShopQuanLySpAsync(shops, i, laThuLai: true, viec, khoa, nhan, tienDo, khiXacMinhShop, mucTieuXoaLive, fileUploadTheoShop, uploadPipeline, ct, khiDaGuiLenhGanVideo).ConfigureAwait(false);
                daThuLaiSauCho = true;
                ThayKetQua(viTriKq, kc.Mot);
            }

            if (dungCaLuot is not null)
            {
                ShopGayDungLuotNay = KhoaShop(shop);   // báo NGAY khi quyết định dừng: huỷ giữa lúc đóng tab thì host vẫn biết shop nào gây dừng
                // Dừng cả lượt: cố đưa cửa sổ về picker cho gọn (best-effort, không đổi lý do dừng) — trừ captcha (người dùng cần thấy trang).
                if (!kc.BoQuaDongTab)
                {
                    try { await _flow.DongTabShopAsync(ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch { /* bỏ qua */ }
                }
                return (dungCaLuot, KhoaShop(shop));
            }
            if (kc.BoQuaDongTab) { ShopGayDungLuotNay = KhoaShop(shop); return ($"captcha khi chạy shop {shop.ShopName}", KhoaShop(shop)); }

            // Bộ đếm 429 liên tiếp: shop kết thúc bằng 429 (đã hoãn) ⇒ +1; mọi kết cục khác (xong, lỗi khác, 403, thử lại sau chờ nguội thành công) ⇒ về 0.
            // 429 ⇒ +1; 403 TRUNG TÍNH (không tăng, không đặt lại: 429, 403, 429 vẫn là hai shop 429 liên tiếp); mọi kết cục khác ⇒ về 0.
            so429LienTiep = CapNhatBoDem429(kc.Loai, so429Truoc);
            if (kc.Loai == "rate-limit") { ten429LienTiep.Add(shop.ShopName); }
            else if (kc.Loai != "forbidden") { ten429LienTiep.Clear(); }
            GhiBoDem429Worker();

            var ve = await _flow.DongTabShopAsync(ct).ConfigureAwait(false);
            if (ve != KetQuaVePicker.VeDuoc)
            {
                return ($"không về được trang chọn shop sau shop {shop.ShopName}", null);
            }

            if (i < shops.Count - 1) { await NghiGiuaShopQuanLySpAsync(viec, ct, text => BaoTienDo(i, shop.ShopName, text)).ConfigureAwait(false); }
        }

        // Cuối lượt: các shop bị Shopee chặn 403 hoặc từ chối riêng bằng 429 được thử lại MỘT lần sau một quãng nguội (cùng routine từng shop như lần đầu — gồm xác minh shop + shopId của lệnh xoá).
        if (cuoiLuot.Count > 0)
        {
            var loaiChu = cuoiLuot.Any(x => x.Loai == "rate-limit") && cuoiLuot.Any(x => x.Loai != "rate-limit") ? "403 và 429" : cuoiLuot.Any(x => x.Loai == "rate-limit") ? "429" : "403";
            var cau = $"{cuoiLuot.Count} shop bị Shopee từ chối ({loaiChu}) — chờ {ChoThuLai403.TotalMinutes:0} phút rồi thử lại";
            L($"[Quản lý SP — {nhan}] {cau}: {string.Join(", ", cuoiLuot.Select(x => shops[x.ViTriShop].ShopName))}.");
            BaoTienDo(cuoiLuot[0].ViTriShop, shops[cuoiLuot[0].ViTriShop].ShopName, cau);
            await ChoQuanLySpAsync(ChoThuLai403, ct).ConfigureAwait(false);

            var so429CuoiLuot = 0;
            var dungThuLai = false;
            var daThuMot = false;
            for (var k = 0; k < cuoiLuot.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                var (viTriShop, viTriKq, _) = cuoiLuot[k];
                var shop = shops[viTriShop];
                if (dungThuLai)
                {
                    // Hai lần thử lại liền đều 429: Shopee đang siết — KHÔNG gõ thêm; giữ lỗi cũ, ghi rõ là không thử lại.
                    var cu = ketQua[viTriKq];
                    ThayKetQua(viTriKq, cu with { TomTat = cu.TomTat + " — không thử lại cuối lượt (hai shop thử lại liền trước đó vẫn bị 429)" });
                    continue;
                }
                if (daThuMot) { await NghiGiuaShopQuanLySpAsync(viec, ct, text => BaoTienDo(viTriShop, shop.ShopName, text)).ConfigureAwait(false); }
                daThuMot = true;
                if (TruocMoiShopQuanLySpAsync is { } truocShopLai)
                {
                    var loiTruocShopLai = await truocShopLai(shop, ct).ConfigureAwait(false);
                    if (loiTruocShopLai is not null)
                    {
                        ShopGayDungLuotNay = KhoaShop(shop);
                        return (loiTruocShopLai, KhoaShop(shop));
                    }
                }
                var kc = await ChayMotShopQuanLySpAsync(shops, viTriShop, laThuLai: true, viec, khoa, nhan, tienDo, khiXacMinhShop, mucTieuXoaLive, fileUploadTheoShop, uploadPipeline, ct, khiDaGuiLenhGanVideo).ConfigureAwait(false);
                ThayKetQua(viTriKq, kc.Mot);

                so429CuoiLuot = CapNhatBoDem429(kc.Loai, so429CuoiLuot);
                var hanhDong = QuyetDinhSauThuLaiCuoiLuot(kc.Loai, so429CuoiLuot);
                string? dung = kc.DungCaLuot;
                if (dung is null && hanhDong == HanhDongThuLaiCuoiLuot.DungCaLuot) { dung = LyDoDungTheoLoai(kc.Loai, shop.ShopName, kc.Mot.TomTat); }
                if (dung is not null)
                {
                    ShopGayDungLuotNay = KhoaShop(shop);
                    if (!kc.BoQuaDongTab)
                    {
                        try { await _flow.DongTabShopAsync(ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { throw; }
                        catch { /* bỏ qua */ }
                    }
                    return (dung, KhoaShop(shop));
                }
                if (kc.BoQuaDongTab) { ShopGayDungLuotNay = KhoaShop(shop); return ($"captcha khi chạy shop {shop.ShopName}", KhoaShop(shop)); }
                if (hanhDong == HanhDongThuLaiCuoiLuot.DungThuLaiCacShopConLai)
                {
                    dungThuLai = true;
                    L($"[Quản lý SP — {nhan}] Hai shop thử lại liền vẫn bị 429 — dừng thử lại các shop còn lại để khỏi dồn dập Shopee.");
                }

                var ve = await _flow.DongTabShopAsync(ct).ConfigureAwait(false);
                if (ve != KetQuaVePicker.VeDuoc) { return ($"không về được trang chọn shop sau shop {shop.ShopName}", null); }
            }
        }

        GhiBoDem429Worker();
        return (null, null);
    }

    /// <summary>
    /// Chạy MỘT shop: mở Chi tiết → (xác minh) → <c>sellerApp</c> / đường ống Auto Upload 4 bước → chờ kết quả. Không ghi vào danh sách kết quả, không đóng tab, không nghỉ — người gọi lo. Không ném (trừ huỷ).
    /// </summary>
    private async Task<KetCucMotShopQlsp> ChayMotShopQuanLySpAsync(
        IReadOnlyList<ShopListItem> shops, int i, bool laThuLai, ViecQuanLySp viec, string khoa, string nhan,
        Action<TienDoQuanLySp>? tienDo, Action<ShopListItem, string, string?>? khiXacMinhShop, IReadOnlyDictionary<string, string>? mucTieuXoaLive,
        IReadOnlyDictionary<ShopListItem, IReadOnlyList<string>>? fileUploadTheoShop, AutoUploadShopPipeline? uploadPipeline, CancellationToken ct,
        Action? khiDaGuiLenhGanVideo = null, bool dungNonceToken = false, bool? canHanNhanLenhOverride = null)
    {
        var (hanIm, hanTran) = viec switch
        {
            ViecQuanLySp.DongBo => (OrdersBridgeChannel.ChoChang.SellerAppImDongBo, OrdersBridgeChannel.ChoChang.SellerAppTranDongBo),
            ViecQuanLySp.XoaNhap => (OrdersBridgeChannel.ChoChang.SellerAppImXoaNhap, OrdersBridgeChannel.ChoChang.SellerAppTranXoaNhap),
            ViecQuanLySp.XoaSpDangBan => (OrdersBridgeChannel.ChoChang.SellerAppImXoaLive, OrdersBridgeChannel.ChoChang.SellerAppTranXoaLive),
            ViecQuanLySp.UploadSp => (OrdersBridgeChannel.ChoChang.SellerAppImUploadSp, OrdersBridgeChannel.ChoChang.SellerAppTranUploadSp),
            _ => (OrdersBridgeChannel.ChoChang.SellerAppImVideo, OrdersBridgeChannel.ChoChang.SellerAppTranVideo),
        };
        var viecGoi = viec.TenLenh();
        var viecHuy = viecGoi;

        var shop = shops[i];
        var shopLogin = KhoaShop(shop);
        var token = dungNonceToken ? TokenSellerAppCoNonce(shop.ShopId) : shop.ShopId;
        var canHanNhan = canHanNhanLenhOverride ?? (i == 0 && !laThuLai);
        var dem = $"[Quản lý SP — {nhan} {i + 1}/{shops.Count}] {shop.ShopName}" + (laThuLai ? " (thử lại)" : string.Empty);
        L($"{dem}: mở Chi tiết...");
        void GuiTienDo(string text)
        {
            try { tienDo?.Invoke(new TienDoQuanLySp(i + 1, shops.Count, shop.ShopName, text)); } catch { /* tiến độ là phụ */ }
        }
        _channel.SellerAppTienDo = GuiTienDo;
        GuiTienDo(laThuLai ? "Thử lại — đang mở shop..." : "Đang mở shop...");

        KetQuaQuanLySpMotShop? mot = null;
        string? loai = null;
        string? dungCaLuot = null;
        var boQuaDongTab = false;
        var daGuiLenh = false;
        TaskCompletionSource<string?>? tcsLuot = null;   // tcs của lệnh sellerApp đang chờ (để Dừng lượt xoá SP đang bán chờ gói "đã dừng" của extension)
        KetCucMotShopQlsp Xong() => new(mot! with { Loai = loai }, loai, dungCaLuot, boQuaDongTab);
        KetCucMotShopQlsp Captcha(string tomTat, string lyDo)
        {
            mot ??= new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, tomTat);
            dungCaLuot = lyDo;
            boQuaDongTab = true;
            return Xong();
        }

        string? shopTplDir = null;
        try
        {
            var d = await MoChiTietShopAsync(_channel, shop.ShopId, false, ct).ConfigureAwait(false);
            if (_channel.CaptchaSeen || d == "captcha")
            {
                return Captcha("rơi captcha khi mở Chi tiết shop", $"captcha khi mở Chi tiết shop {shop.ShopName}");
            }

            // XOÁ (bản nháp / SP đang bán) không hoàn tác: TRƯỚC khi gửi lệnh phải chắc tab vừa mở ĐÚNG shop của dòng picker (shop_info đọc lặp khớp dòng đó); sai / không chắc ⇒ ghi shop lỗi, KHÔNG xoá, sang shop kế.
            string? shopIdDaXacMinh = null;
            var boQuaShop = false;
            if (viec is ViecQuanLySp.XoaNhap or ViecQuanLySp.XoaSpDangBan)
            {
                L($"{dem}: xác minh shop trước khi xoá" + (viec == ViecQuanLySp.XoaNhap ? " bản nháp" : " SP đang bán") + "...");
                var xm = await XacMinhShopTruocXoaAsync(shop, ct).ConfigureAwait(false);
                if (xm.Captcha || _channel.CaptchaSeen)
                {
                    return Captcha("rơi captcha khi xác minh shop", $"captcha khi xác minh shop {shop.ShopName}");
                }
                if (xm.ShopId is null)
                {
                    mot = new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, xm.LyDo ?? "sai shop — không xoá");
                    L($"{dem}: HỎNG — {xm.LyDo}. Không xoá gì, đi tiếp.");
                    boQuaShop = true;
                }
                else if (viec == ViecQuanLySp.XoaSpDangBan && !KhopMucTieuXoaLive(mucTieuXoaLive, shopLogin, xm.ShopId))
                {
                    // Shop mở ra ĐÚNG dòng picker nhưng KHÔNG phải shop mà yêu cầu xoá nhắm tới (ghép account_shops lệch): tuyệt đối không xoá.
                    xm.GhiNhanShop(khiXacMinhShop, shop);
                    mot = new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, $"shop mở ra là {xm.ShopId}, KHÁC shop của yêu cầu xoá — không xoá");
                    L($"{dem}: HỎNG — {mot.TomTat}. Không xoá gì, đi tiếp.");
                    boQuaShop = true;
                }
                else { shopIdDaXacMinh = xm.ShopId; xm.GhiNhanShop(khiXacMinhShop, shop); }
            }
            else if (khiXacMinhShop is not null)
            {
                // Đồng bộ / Gắn video / Upload: đọc shop_info chắc chắn để ghi sp_shop_id (map shop Product Man → tài khoản check đơn). KHÔNG chắc ⇒ bỏ qua ghi, việc vẫn chạy.
                var xm = await XacMinhShopTruocXoaAsync(shop, ct).ConfigureAwait(false);
                if (xm.Captcha || _channel.CaptchaSeen)
                {
                    return Captcha("rơi captcha khi xác minh shop", $"captcha khi xác minh shop {shop.ShopName}");
                }
                if (xm.ShopId is not null) { shopIdDaXacMinh = xm.ShopId; xm.GhiNhanShop(khiXacMinhShop, shop); }
                else { L($"{dem}: không xác minh chắc được shop ({xm.LyDo}) — KHÔNG ghi sp_shop_id, việc vẫn chạy."); }
            }

            if (!boQuaShop && viec == ViecQuanLySp.UploadSp && uploadPipeline is not null)
            {
                // ── BƯỚC 1: Tải bản mẫu nâng cao từ /portal/product-mass/import/download ──
                shopTplDir = Path.Combine(uploadPipeline.TempTemplateRootDir, $"s{i + 1}-{Guid.NewGuid().ToString("N")[..8]}");
                Directory.CreateDirectory(shopTplDir);
                var dlToken = token + "-tpl";
                var tcsDl = _channel.ArmSellerApp(dlToken);
                tcsLuot = tcsDl;
                viecHuy = "downloadMassTemplate";
                L($"{dem}: bước 1/4 — tải bản mẫu nâng cao ({uploadPipeline.CategoryName})...");
                await _channel.SendAsync(new { action = "downloadMassTemplate", token = dlToken, categoryName = uploadPipeline.CategoryName, downloadDir = shopTplDir }).ConfigureAwait(false);
                daGuiLenh = true;
                var dlJson = await _channel.AwaitSellerAppAsync(
                    tcsDl,
                    OrdersBridgeChannel.ChoChang.SellerAppImTaiBanMau,
                    OrdersBridgeChannel.ChoChang.SellerAppTranTaiBanMau,
                    ct,
                    hanNhan: canHanNhan ? HanNhanLenhQuanLySp : null).ConfigureAwait(false);
                daGuiLenh = false;

                var dlMot = DocKetQuaQuanLySpMotShop(dlJson, shopLogin, shop.ShopName, out var dlLoai);
                if (_channel.CaptchaSeen || dlLoai == "captcha")
                {
                    mot = dlMot;
                    loai = "captcha";
                    dungCaLuot = $"captcha khi tải bản mẫu shop {shop.ShopName}";
                    boQuaDongTab = true;
                    return Xong();
                }
                if (!dlMot.Ok)
                {
                    mot = dlMot;
                    loai = dlLoai;
                    L($"{dem}: HỎNG tải bản mẫu — {mot.TomTat}");
                    return Xong();
                }

                var templatePath = await TimFileBanMauVuaTaiAsync(dlJson, shopTplDir, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(templatePath))
                {
                    mot = new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, "Đã bấm Tải về bản mẫu nhưng không tìm thấy file .xlsx tải về.");
                    L($"{dem}: HỎNG — {mot.TomTat}");
                    return Xong();
                }

                // ── BƯỚC 2: Ghép file nguồn + bản mẫu vừa tải (như màn Export Excel) ──
                L($"{dem}: bước 2/4 — ghép file Excel nguồn với bản mẫu {Path.GetFileName(templatePath)}...");
                GuiTienDo($"Đang ghép file Excel từ bản mẫu ({uploadPipeline.CategoryName})…");
                var exportOutcome = await uploadPipeline.ExportForShopAsync(shop, templatePath, shopIdDaXacMinh, GuiTienDo, ct).ConfigureAwait(false);
                if (!exportOutcome.Ok)
                {
                    mot = new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, exportOutcome.Summary);
                    L($"{dem}: HỎNG ghép Excel — {mot.TomTat}");
                    return Xong();
                }
                if (exportOutcome.NothingToUpload || exportOutcome.Files.Count == 0)
                {
                    mot = new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, true, exportOutcome.Summary);
                    L($"{dem}: XONG (không có file mới) — {mot.TomTat}");
                    return Xong();
                }

                // ── BƯỚC 3: Upload các file .xlsx vừa ghép tại /portal/product-mass/import/upload ──
                var upToken = token + "-up";
                var tcsUp = _channel.ArmSellerApp(upToken);
                tcsLuot = tcsUp;
                viecHuy = "uploadProducts";
                L($"{dem}: bước 3/4 — upload {exportOutcome.Files.Count} file .xlsx...");
                await _channel.SendAsync(new { action = "uploadProducts", token = upToken, files = exportOutcome.Files }).ConfigureAwait(false);
                daGuiLenh = true;
                var upJson = await _channel.AwaitSellerAppAsync(
                    tcsUp,
                    OrdersBridgeChannel.ChoChang.SellerAppImUploadSp,
                    OrdersBridgeChannel.ChoChang.SellerAppTranUploadSp,
                    ct).ConfigureAwait(false);
                daGuiLenh = false;

                var upMot = DocKetQuaQuanLySpMotShop(upJson, shopLogin, shop.ShopName, out var upLoai);
                if (_channel.CaptchaSeen || upLoai == "captcha")
                {
                    mot = upMot;
                    loai = "captcha";
                    dungCaLuot = $"captcha khi upload shop {shop.ShopName}";
                    boQuaDongTab = true;
                    return Xong();
                }
                if (!upMot.Ok)
                {
                    mot = upMot;
                    loai = upLoai;
                    L($"{dem}: HỎNG upload — {mot.TomTat}");
                    return Xong();
                }

                try { uploadPipeline.OnShopUploaded?.Invoke(shop); } catch { /* đánh dấu đã xuất là phụ */ }

                // ── BƯỚC 4: Tự động kích hoạt "Hiển thị bản nháp" của extension Product Man ──
                var pubToken = token + "-pub";
                var tcsPub = _channel.ArmSellerApp(pubToken);
                tcsLuot = tcsPub;
                viecHuy = "publishDrafts";
                L($"{dem}: bước 4/4 — tự động Hiển thị bản nháp...");
                await _channel.SendAsync(new { action = "sellerApp", token = pubToken, viec = "publishDrafts", khoa }).ConfigureAwait(false);
                daGuiLenh = true;
                var pubJson = await _channel.AwaitSellerAppAsync(
                    tcsPub,
                    OrdersBridgeChannel.ChoChang.SellerAppImHienThiNhap,
                    OrdersBridgeChannel.ChoChang.SellerAppTranHienThiNhap,
                    ct).ConfigureAwait(false);
                daGuiLenh = false;

                var pubMot = DocKetQuaQuanLySpMotShop(pubJson, shopLogin, shop.ShopName, out var pubLoai);
                if (_channel.CaptchaSeen || pubLoai == "captcha")
                {
                    mot = new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, $"{upMot.TomTat} | Captcha khi hiển thị bản nháp");
                    loai = "captcha";
                    dungCaLuot = $"captcha khi hiển thị bản nháp shop {shop.ShopName}";
                    boQuaDongTab = true;
                    return Xong();
                }
                if (pubMot.Ok)
                {
                    mot = new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, true, $"{upMot.TomTat} | Hiển thị bản nháp: {pubMot.TomTat}", null, upMot.CanhBao || pubMot.CanhBao);
                }
                else
                {
                    mot = new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, $"{upMot.TomTat} | Lỗi hiển thị bản nháp: {pubMot.TomTat}", pubLoai);
                    loai = pubLoai;
                }
                L($"{dem}: " + (mot.Ok ? "XONG — " : "HỎNG — ") + mot.TomTat);
            }
            else if (!boQuaShop)
            {
                var tcs = _channel.ArmSellerApp(token);
                tcsLuot = tcs;
                object lenh;
                if (viec == ViecQuanLySp.UploadSp)
                {
                    var files = fileUploadTheoShop is not null && fileUploadTheoShop.TryGetValue(shop, out var ds)
                        ? ds
                        : Array.Empty<string>();
                    L($"{dem}: gửi lệnh upload {files.Count} file .xlsx...");
                    lenh = new { action = "uploadProducts", token, files };
                }
                else
                {
                    // Lệnh xoá mang shopId ĐÃ XÁC MINH: extension đối chiếu với shop của tab (ping / lệnh shopId: cnsc_shop_id trong URL, thiếu thì Shopee shop_info) và app-drive.js đối chiếu lần nữa (cả shop của kế hoạch) trước khi xoá (một lần / shop).
                    IReadOnlyList<string>? itemIds = null;
                    if (viec == ViecQuanLySp.Video && _itemIdsTheoShop is not null
                        && _itemIdsTheoShop.TryGetValue(shopLogin, out var idsShop) && idsShop.Count > 0)
                    {
                        itemIds = idsShop;
                    }
                    if (shopIdDaXacMinh is not null && itemIds is not null)
                        lenh = new { action = "sellerApp", token, viec = viecGoi, khoa, shopId = shopIdDaXacMinh, itemIds };
                    else if (shopIdDaXacMinh is not null)
                        lenh = new { action = "sellerApp", token, viec = viecGoi, khoa, shopId = shopIdDaXacMinh };
                    else if (itemIds is not null)
                        lenh = new { action = "sellerApp", token, viec = viecGoi, khoa, itemIds };
                    else
                        lenh = new { action = "sellerApp", token, viec = viecGoi, khoa };
                }
                await _channel.SendAsync(lenh).ConfigureAwait(false);
                daGuiLenh = true;
                if (viec == ViecQuanLySp.Video)
                {
                    try { khiDaGuiLenhGanVideo?.Invoke(); } catch { /* mốc mở tiến trình sau là phụ với shop đang gắn */ }
                }
                var json = await _channel.AwaitSellerAppAsync(tcs, hanIm, hanTran, ct, hanNhan: canHanNhan ? HanNhanLenhQuanLySp : null).ConfigureAwait(false);
                daGuiLenh = false;
                mot = DocKetQuaQuanLySpMotShop(json, shopLogin, shop.ShopName, out loai);
                L($"{dem}: " + (mot.Ok ? "XONG — " : "HỎNG — ") + mot.TomTat);

                if (_channel.CaptchaSeen || loai == "captcha")
                {
                    dungCaLuot = $"captcha khi chạy shop {shop.ShopName}";
                    boQuaDongTab = true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (daGuiLenh)
            {
                await GuiHuySellerAppAsync(viecHuy).ConfigureAwait(false);
                // XOÁ SP ĐANG BÁN (không hoàn tác; lô dở + báo Hub chạy trong trang): chờ extension báo lượt xoá KẾT THÚC (gói "đã dừng") tối đa HanChoDungXoaLive TRƯỚC khi để tầng App giết Brave —
                // giết ngay thì lô đang gửi dở không kịp báo Hub (SP đã xoá mà Hub không biết).
                if (viec == ViecQuanLySp.XoaSpDangBan && tcsLuot is not null) { await ChoLuotXoaDungXongAsync(tcsLuot, dem).ConfigureAwait(false); }
            }
            throw;
        }
        catch (ExtensionKhongNhanLenhException ex)
        {
            // Shop ĐẦU TIÊN mà extension không nhận lệnh: mọi shop sau cũng vậy — ghi shop này lỗi rồi dừng cả lượt.
            if (daGuiLenh) { await GuiHuySellerAppAsync(viecHuy).ConfigureAwait(false); }
            mot ??= new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, ex.Message);
            L($"{dem}: HỎNG — {ex.Message}");
            dungCaLuot = LyDoDungNoExt;
        }
        catch (Exception ex)
        {
            // Shop này hỏng (hết hạn im lặng / trần, gửi lệnh không được, ...) — GHI rồi đi tiếp: một shop không được giết cả lượt.
            if (daGuiLenh) { await GuiHuySellerAppAsync(viecHuy).ConfigureAwait(false); }
            mot ??= new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, ex.Message);
            L($"{dem}: HỎNG — {ex.Message}. Bỏ qua shop này, đi tiếp.");
        }
        finally
        {
            if (shopTplDir is not null)
            {
                try { if (Directory.Exists(shopTplDir)) Directory.Delete(shopTplDir, recursive: true); } catch { /* dọn tạm best-effort */ }
            }
        }

        if (laThuLai && mot is not null) { mot = mot with { TomTat = "thử lại: " + mot.TomTat }; }
        return Xong();
    }

    /// <summary>Đọc <c>filePath</c> từ gói kết quả <c>downloadMassTemplate</c>, dự phòng quét file <c>.xlsx</c> vừa tải xong trong <paramref name="shopTplDir"/>.</summary>
    internal static async Task<string?> TimFileBanMauVuaTaiAsync(string? json, string shopTplDir, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("fileBase64", out var b64el) && b64el.ValueKind == JsonValueKind.String)
                {
                    var ghi = GhiBanMauTuBase64(shopTplDir, doc.RootElement, b64el.GetString());
                    if (ghi is not null) return ghi;
                }
                if (doc.RootElement.TryGetProperty("filePath", out var fp) && fp.ValueKind == JsonValueKind.String)
                {
                    var p = (fp.GetString() ?? string.Empty).Trim();
                    if (p.Length > 0 && File.Exists(p)) return p;
                }
            }
            catch (JsonException) { /* bỏ qua, quét thư mục */ }
        }

        if (!Directory.Exists(shopTplDir)) return null;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var hit = Directory.EnumerateFiles(shopTplDir, "*.xlsx", SearchOption.TopDirectoryOnly)
                .Where(f => !Path.GetFileName(f).StartsWith("~$", StringComparison.Ordinal))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (hit is not null && new FileInfo(hit).Length > 0) return hit;
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>Ghi bản mẫu extension đã đọc được (không qua hộp Save) vào thư mục shop. Tên file chỉ lấy phần tên, không nhận đường dẫn.</summary>
    internal static string? GhiBanMauTuBase64(string shopTplDir, JsonElement root, string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64) || string.IsNullOrWhiteSpace(shopTplDir)) return null;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(base64.Trim()); }
        catch (FormatException) { return null; }
        if (bytes.Length == 0) return null;
        var ten = "template.xlsx";
        if (root.TryGetProperty("fileName", out var nel) && nel.ValueKind == JsonValueKind.String)
        {
            var raw = Path.GetFileName((nel.GetString() ?? "").Trim());
            if (!string.IsNullOrWhiteSpace(raw)) ten = raw;
        }
        foreach (var c in Path.GetInvalidFileNameChars()) ten = ten.Replace(c, '_');
        if (!ten.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) ten += ".xlsx";
        Directory.CreateDirectory(shopTplDir);
        var dest = Path.Combine(shopTplDir, ten);
        File.WriteAllBytes(dest, bytes);
        return dest;
    }

    /// <summary>PURE — shop_id đã xác minh (<paramref name="shopIdDaXacMinh"/>) có đúng là shop mà yêu cầu xoá nhắm tới cho dòng picker <paramref name="shopLogin"/> không. Bảng thiếu / không có dòng / lệch ⇒ false (không xoá).</summary>
    internal static bool KhopMucTieuXoaLive(IReadOnlyDictionary<string, string>? mucTieu, string shopLogin, string? shopIdDaXacMinh)
        => mucTieu is not null && !string.IsNullOrWhiteSpace(shopIdDaXacMinh)
           && mucTieu.TryGetValue(shopLogin, out var dich)
           && string.Equals(dich?.Trim(), shopIdDaXacMinh.Trim(), StringComparison.Ordinal);

    // ═════════ Nghỉ / chờ nguội / thử lại (Shopee 429, 403) ═════════

    /// <summary>Chờ nguội sau khi một shop bị Shopee giới hạn tần suất (429) rồi mới thử lại shop đó.</summary>
    public static readonly TimeSpan ChoSauRateLimit = TimeSpan.FromMinutes(10);

    /// <summary>Số lần chờ nguội 429 tối đa MỖI LƯỢT; hết lần mà vẫn 429 ⇒ dừng cả lượt. Một shop chỉ được thử lại MỘT lần sau mỗi lần chờ.</summary>
    internal const int SoLanChoRateLimitToiDa = 2;

    /// <summary>Chờ nguội trước khi thử lại (cuối lượt) các shop bị Shopee chặn 403.</summary>
    internal static readonly TimeSpan ChoThuLai403 = TimeSpan.FromMinutes(3);

    /// <summary>Hành động sau khi một shop báo lỗi (<see cref="QuyetDinhSauLoaiLoi"/>).</summary>
    public enum HanhDongSauLoi
    {
        /// <summary>Ghi shop lỗi, sang shop kế.</summary>
        DiTiep,
        /// <summary>Dừng cả lượt.</summary>
        DungCaLuot,
        /// <summary>429 ở shop thứ HAI liên tiếp (giới hạn thật): về picker, chờ nguội rồi thử lại đúng shop này.</summary>
        ChoRoiThuLai,
        /// <summary>403, hoặc 429 lẻ một shop (Shopee từ chối RIÊNG shop đó): ghi lại, sang shop kế; cuối lượt thử lại một lần.</summary>
        ThuLaiCuoiLuot,
    }

    /// <summary>Câu mở đầu lý do dừng vì 429 liên tiếp (<see cref="LyDoDungRateLimitLienTiep"/>) — để câu tổng kết nhận ra.</summary>
    internal const string TienToLyDoRateLimitLienTiep = "Shopee giới hạn tần suất (429) ở ";

    /// <summary>PURE — cập nhật bộ đếm "shop 429 liên tiếp": 429 ⇒ +1; 403 (<c>forbidden</c>) TRUNG TÍNH, giữ nguyên (không tăng, không đặt lại — 403 không phải 429); mọi kết cục khác (xong, lỗi thường) ⇒ 0.</summary>
    public static int CapNhatBoDem429(string? loai, int dem) => loai switch
    {
        "rate-limit" => dem + 1,
        "forbidden" => dem,
        _ => 0,
    };

    /// <summary>
    /// PURE — quyết định sau lỗi theo <c>loai</c>, với <paramref name="soShop429LienTiepTruoc"/> = số shop LIỀN TRƯỚC shop này đã kết thúc bằng 429 (403 trung tính, xem <see cref="CapNhatBoDem429"/>).
    /// 429 (<c>rate-limit</c>):
    /// — sau lần thử lại-sau-chờ-nguội mà vẫn 429 ⇒ <see cref="HanhDongSauLoi.ThuLaiCuoiLuot"/> (Shopee từ chối RIÊNG shop này: hoãn, KHÔNG dừng lượt);
    /// — 0 shop 429 liền trước ⇒ <see cref="HanhDongSauLoi.ThuLaiCuoiLuot"/> (hoãn, không chờ nguội);
    /// — 1 shop 429 liền trước ⇒ trông như giới hạn thật: còn lần chờ (&lt; <see cref="SoLanChoRateLimitToiDa"/>) ⇒ <see cref="HanhDongSauLoi.ChoRoiThuLai"/>, hết lần chờ ⇒ <see cref="HanhDongSauLoi.DungCaLuot"/>;
    /// — ≥ 2 shop 429 liền trước (đây là shop thứ BA liên tiếp) ⇒ <see cref="HanhDongSauLoi.DungCaLuot"/>.
    /// 403 (<c>forbidden</c>) ⇒ <see cref="HanhDongSauLoi.ThuLaiCuoiLuot"/>. Loại nặng khác (<see cref="LyDoDungTheoLoai"/> khác null) ⇒ dừng; còn lại đi tiếp. null ⇒ đi tiếp.
    /// </summary>
    public static HanhDongSauLoi QuyetDinhSauLoaiLoi(string? loai, int soShop429LienTiepTruoc, int soLanDaChoRateLimit, bool daThuLaiSauCho)
    {
        if (loai == "rate-limit")
        {
            if (daThuLaiSauCho) { return HanhDongSauLoi.ThuLaiCuoiLuot; }
            if (soShop429LienTiepTruoc <= 0) { return HanhDongSauLoi.ThuLaiCuoiLuot; }
            if (soShop429LienTiepTruoc >= 2) { return HanhDongSauLoi.DungCaLuot; }
            return soLanDaChoRateLimit < SoLanChoRateLimitToiDa ? HanhDongSauLoi.ChoRoiThuLai : HanhDongSauLoi.DungCaLuot;
        }
        if (loai == "forbidden") { return HanhDongSauLoi.ThuLaiCuoiLuot; }
        return LyDoDungTheoLoai(loai, string.Empty, string.Empty) is not null ? HanhDongSauLoi.DungCaLuot : HanhDongSauLoi.DiTiep;
    }

    /// <summary>Hành động sau MỘT lần thử lại cuối lượt (<see cref="QuyetDinhSauThuLaiCuoiLuot"/>).</summary>
    internal enum HanhDongThuLaiCuoiLuot
    {
        /// <summary>Ghi kết quả (thử lại: …), thử shop kế trong danh sách.</summary>
        DiTiep,
        /// <summary>Hai lần thử lại liền đều 429: không thử các shop còn lại (giữ lỗi cũ).</summary>
        DungThuLaiCacShopConLai,
        /// <summary>Loại nặng (login, no-app, hub, no-ext…): dừng cả lượt.</summary>
        DungCaLuot,
    }

    /// <summary>
    /// PURE — sau một lần thử lại CUỐI LƯỢT: 429 KHÔNG chờ nguội thêm, chỉ ghi lỗi; nhưng <paramref name="soLan429LienTiepCuoiLuot"/> (kể cả lần vừa xong) ≥ 2 ⇒ ngừng thử các shop còn lại.
    /// Loại nặng khác ⇒ dừng cả lượt; 403 và lỗi thường ⇒ đi tiếp.
    /// </summary>
    internal static HanhDongThuLaiCuoiLuot QuyetDinhSauThuLaiCuoiLuot(string? loai, int soLan429LienTiepCuoiLuot)
    {
        if (loai == "rate-limit") { return soLan429LienTiepCuoiLuot >= 2 ? HanhDongThuLaiCuoiLuot.DungThuLaiCacShopConLai : HanhDongThuLaiCuoiLuot.DiTiep; }
        if (loai == "forbidden") { return HanhDongThuLaiCuoiLuot.DiTiep; }
        return LyDoDungTheoLoai(loai, string.Empty, string.Empty) is not null ? HanhDongThuLaiCuoiLuot.DungCaLuot : HanhDongThuLaiCuoiLuot.DiTiep;
    }

    /// <summary>PURE — lý do dừng cả lượt khi 429 lặp ở các shop liên tiếp (<paramref name="tenShops"/> = shop cuối cùng là shop vừa bị; <paramref name="soLanDaCho"/> = số lần đã chờ nguội trong lượt này).</summary>
    public static string LyDoDungRateLimitLienTiep(IReadOnlyList<string> tenShops, int soLanDaCho)
    {
        var so = tenShops.Count switch { 2 => "hai", 3 => "ba", var n => n.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        return $"{TienToLyDoRateLimitLienTiep}{so} shop liên tiếp ({string.Join(", ", tenShops)}) — Shopee đang giới hạn tần suất thật, không phải từ chối riêng một shop; chờ một lúc rồi chạy lại phần còn lại"
               + (soLanDaCho > 0 ? $" (đã chờ {soLanDaCho} lần x {ChoSauRateLimit.TotalMinutes:0} phút mà Shopee vẫn giới hạn)" : string.Empty);
    }

    /// <summary>PURE — khoảng nghỉ giữa hai shop: Upload sản phẩm nghỉ 3–5 phút (<see cref="NghiUploadSpToiThieu"/>–<see cref="NghiUploadSpToiDa"/>); các việc khác 1–2 phút.</summary>
    internal static (TimeSpan ToiThieu, TimeSpan ToiDa) KhoangNghiGiuaShop(ViecQuanLySp viec)
        => viec == ViecQuanLySp.UploadSp
            ? (NghiUploadSpToiThieu, NghiUploadSpToiDa)
            : (NghiQuanLySpToiThieu, NghiQuanLySpToiDa);

    /// <summary>PURE — câu trạng thái trong lúc chờ nguội 429.</summary>
    internal static string CauChoRateLimit(DateTime den) => $"Shopee giới hạn tần suất — chờ đến {den:HH:mm} rồi chạy tiếp";

    /// <summary>PURE — phân loại câu lỗi của shop khi extension chỉ báo "other": HTTP 403 (không phải của Hub / app Shopee Upload) ⇒ "forbidden". Không đổi sync-core.js: câu lỗi của nó chứa "HTTP 403" / "(403)".</summary>
    public static string? PhanLoaiTheoTomTat(string? loai, string tomTat)
    {
        if (loai is not null && loai != "other") { return loai; }
        // Câu lỗi của sync-core có đuôi "(chưa gửi gì lên Hub)" — bỏ đuôi đó trước khi xét "Hub" (lỗi của Hub / app Shopee Upload thì KHÔNG phải 403 của Shopee).
        var chu = tomTat.Replace("chưa gửi gì lên Hub", string.Empty, StringComparison.OrdinalIgnoreCase);
        var cuaBenKhac = System.Text.RegularExpressions.Regex.IsMatch(chu, @"\bHub\b|Shopee Upload", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return !cuaBenKhac && System.Text.RegularExpressions.Regex.IsMatch(tomTat, @"\b403\b") ? "forbidden" : loai;
    }

    /// <summary>CHỖ NỐI TEST: thay <c>Task.Delay</c> của các quãng CHỜ NGUỘI (429 / 403) — nhận độ dài chờ. Production để null.</summary>
    internal Func<TimeSpan, CancellationToken, Task>? ChoNguoiQuanLySpChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: đồng hồ dùng cho câu "chờ đến HH:mm". Mặc định giờ máy.</summary>
    internal Func<DateTime> GioHienTaiQuanLySp { get; set; } = () => DateTime.Now;

    /// <summary>Các quãng nghỉ giữa shop đã chọn (để test khoá hằng). Chỉ ghi, không dùng trong luồng thật.</summary>
    internal List<TimeSpan> LanNghiGiuaShopQuanLySp { get; } = new();

    private async Task ChoQuanLySpAsync(TimeSpan thoiGian, CancellationToken ct)
    {
        if (ChoNguoiQuanLySpChoTest is not null) { await ChoNguoiQuanLySpChoTest(thoiGian, ct).ConfigureAwait(false); return; }
        await Task.Delay(thoiGian, ct).ConfigureAwait(false);
    }

    /// <summary>Kết quả <see cref="XacMinhShopTruocXoaAsync"/>: <c>ShopId</c> khác null = ĐÃ xác minh (shop_id dùng cho lệnh xoá); null = không xoá, <c>LyDo</c> là câu ghi cho shop.</summary>
    internal sealed record KetQuaXacMinhTruocXoa(string? ShopId, string? LyDo, bool Captcha, string? TenShop = null)
    {
        /// <summary>Báo callback xác minh (nuốt lỗi) — chỉ khi đã xác minh CHẮC (<see cref="ShopId"/> khác rỗng).</summary>
        internal void GhiNhanShop(Action<ShopListItem, string, string?>? khiXacMinhShop, ShopListItem dong)
        {
            if (khiXacMinhShop is null || string.IsNullOrWhiteSpace(ShopId)) { return; }
            try { khiXacMinhShop(dong, ShopId!, TenShop); } catch { /* ghi sp_shop_id là phụ */ }
        }
    }

    /// <summary>Kết luận của <see cref="DoiChieuShopTruocXoa"/>.</summary>
    internal enum KetLuanTruocXoa { DocTiep, Dung, Sai }

    /// <summary>
    /// PURE — đối chiếu các lần đọc <c>shop_info</c> của tab vừa mở với DÒNG PICKER (<paramref name="dong"/>) trước khi xoá bản nháp. Chỉ nhìn HAI lần đọc cuối (cả hai Ok, cùng một shop_id S), rồi:
    /// rowKey của dòng (shop_id) = S → ĐÚNG; rowKey khác S nhưng TÊN shop_info = tên dòng picker (không phân biệt hoa thường, cả hai không rỗng) và đã qua mốc chờ → ĐÚNG (rowKey chưa được đo khớp shop_id — plan 2026-12-09 mục 4;
    /// lệnh xoá vẫn mang S để extension đối chiếu cnsc_shop_id của tab); còn lại khác nhau → SAI sau mốc chờ (tránh kết luận oan trên shop_info còn cũ của phiên trước), chưa tới mốc → đọc tiếp.
    /// </summary>
    internal static (KetLuanTruocXoa KetLuan, string? ShopId) DoiChieuShopTruocXoa(
        IReadOnlyList<(TimeSpan Luc, KetQuaDocShop Ket)> cacLan, ShopListItem dong, TuyChonXacMinhShop tuyChon)
    {
        if (cacLan.Count < 2) { return (KetLuanTruocXoa.DocTiep, null); }
        var cuoi = cacLan[^1];
        var truoc = cacLan[^2];
        if (!cuoi.Ket.Ok || !truoc.Ket.Ok || cuoi.Ket.ShopId != truoc.Ket.ShopId || cuoi.Ket.ShopId <= 0) { return (KetLuanTruocXoa.DocTiep, null); }
        var s = cuoi.Ket.ShopId;
        var sStr = s.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var daCho = cuoi.Luc - cacLan[0].Luc >= tuyChon.ChoKetLuanSai;
        if (string.Equals(dong.ShopId?.Trim(), sStr, StringComparison.Ordinal)) { return (KetLuanTruocXoa.Dung, sStr); }
        var tenTab = cuoi.Ket.ShopName?.Trim();
        var tenDong = dong.ShopName?.Trim();
        var khopTen = !string.IsNullOrEmpty(tenTab) && !string.IsNullOrEmpty(tenDong) && string.Equals(tenTab, tenDong, StringComparison.OrdinalIgnoreCase);
        if (!daCho) { return (KetLuanTruocXoa.DocTiep, null); }
        return khopTen ? (KetLuanTruocXoa.Dung, sStr) : (KetLuanTruocXoa.Sai, sStr);
    }

    /// <summary>
    /// <b>M-b — xác minh shop trước khi XOÁ bản nháp</b>: đọc <c>shop_info</c> của tab shop vừa mở lặp (cùng nhịp với "Mở shop", <see cref="TuyChonXacMinh"/>) tới khi <see cref="DoiChieuShopTruocXoa"/> chắc.
    /// Không chắc / sai ⇒ <c>ShopId = null</c> + câu "sai shop — không xoá…". Không ném (trừ huỷ).
    /// </summary>
    internal async Task<KetQuaXacMinhTruocXoa> XacMinhShopTruocXoaAsync(ShopListItem dong, CancellationToken ct)
    {
        var xm = TuyChonXacMinh;
        var dongHo = System.Diagnostics.Stopwatch.StartNew();
        var cacLan = new List<(TimeSpan Luc, KetQuaDocShop Ket)>();
        var ketLuan = (KetLuan: KetLuanTruocXoa.DocTiep, ShopId: (string?)null);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var doc = await DocShopDangMoAsync(_channel, _log, null, ct).ConfigureAwait(false);
            if (doc.Loai == DongBoSanPham.LoiCaptcha || _channel.CaptchaSeen) { return new KetQuaXacMinhTruocXoa(null, null, true); }
            cacLan.Add((dongHo.Elapsed, doc));
            ketLuan = DoiChieuShopTruocXoa(cacLan, dong, xm);
            if (ketLuan.KetLuan != KetLuanTruocXoa.DocTiep || dongHo.Elapsed + xm.Nhip > xm.Tran) { break; }
            await Task.Delay(xm.Nhip, ct).ConfigureAwait(false);
        }

        var cuoi = cacLan[^1].Ket;
        if (ketLuan.KetLuan == KetLuanTruocXoa.Dung) { return new KetQuaXacMinhTruocXoa(ketLuan.ShopId, null, false, cuoi.ShopName); }
        if (ketLuan.KetLuan == KetLuanTruocXoa.Sai)
        {
            return new KetQuaXacMinhTruocXoa(null, $"sai shop — không xoá (dòng \"{NhanShop(dong)}\" id {dong.ShopId} mở ra shop {cuoi.ShopId} \"{cuoi.ShopName}\")", false);
        }
        var ly = cuoi.Ok ? $"shop_info chưa ổn định (lần cuối ra shop {cuoi.ShopId})" : cuoi.Loi ?? "không rõ lý do";
        return new KetQuaXacMinhTruocXoa(null, $"không xác minh chắc được shop — không xoá ({ly})", false);
    }

    /// <summary>Sinh khoá điều khiển mới cho một lượt Quản lý SP (32 hex ngẫu nhiên an toàn mật mã) — tầng App gọi, Core không lộ <c>ProductManExtension</c>.</summary>
    public static string SinhKhoaDieuKhien() => ProductManExtension.SinhKhoaDieuKhien();

    /// <summary>PURE — lý do dừng CẢ lượt theo <c>loai</c> lỗi của extension (null = không dừng, sang shop kế). captcha xử lý riêng ở caller.</summary>
    internal static string? LyDoDungTheoLoai(string? loai, string tenShop, string tomTat) => loai switch
    {
        "login" => $"phiên đăng nhập Shopee hỏng ở shop {tenShop} ({tomTat})",
        "no-app" => "Product Man chưa sẵn sàng (máy chủ video 127.0.0.1:17890 chưa chạy hoặc sai cổng) — mở tab Product Man, đợi nó khởi động xong rồi chạy lại; các shop sau cũng sẽ hỏng",
        "hub" => $"Hub không nhận (token hoặc kết nối Hub) ở shop {tenShop} ({tomTat}) — kiểm tra token Hub trong Cài đặt của Product Man rồi chạy lại",
        "no-ext" => LyDoDungNoExt,
        "rate-limit" => $"Shopee giới hạn tốc độ (429) ở shop {tenShop} — chờ một lúc rồi chạy lại",
        // "forbidden" (403) KHÔNG dừng cả lượt: shop được thử lại cuối lượt.
        _ => null,
    };

    /// <summary>
    /// PURE — đọc gói <c>sellerAppKetQua</c> (<c>{ok, viec, tomTat, loai?}</c>) thành kết quả một shop. null / rỗng / hỏng JSON ⇒ shop lỗi "extension không trả kết quả".
    /// </summary>
    internal static KetQuaQuanLySpMotShop DocKetQuaQuanLySpMotShop(string? json, string shopLogin, string shopName, out string? loai)
    {
        loai = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return new KetQuaQuanLySpMotShop(shopLogin, shopName, false, "extension không trả kết quả");
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var ok = r.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
            var tomTat = r.TryGetProperty("tomTat", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty;
            if (!ok && r.TryGetProperty("loai", out var l) && l.ValueKind == JsonValueKind.String) { loai = l.GetString(); }
            if (tomTat.Length == 0) { tomTat = ok ? "xong" : "không rõ lý do"; }
            if (!ok) { loai = PhanLoaiTheoTomTat(loai, tomTat); }
            // canhBao (extension mới, chỉ đi kèm ok:true): lượt xong kèm ghi chú. Extension cũ không gửi ⇒ false ⇒ hành vi như trước.
            var canhBao = ok && r.TryGetProperty("canhBao", out var cb) && cb.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(cb.GetString());
            return new KetQuaQuanLySpMotShop(shopLogin, shopName, ok, tomTat, null, canhBao);
        }
        catch (JsonException)
        {
            return new KetQuaQuanLySpMotShop(shopLogin, shopName, false, "extension trả kết quả không đọc được");
        }
    }

    /// <summary>Hạn chờ extension báo lượt <b>xoá SP đang bán</b> kết thúc sau khi Dừng (lô dở xong + đã báo Hub) trước khi tầng App đóng Brave. Extension chờ tối đa 60 giây (<c>choDungXoaLiveMs</c>) rồi báo gói; hạn này dài hơn một chút.</summary>
    internal static TimeSpan HanChoDungXoaLive { get; set; } = TimeSpan.FromSeconds(70);

    /// <summary>Chờ gói kết quả sau Dừng (best-effort, không ném); quá hạn thì thôi — Brave sẽ bị đóng.</summary>
    private async Task ChoLuotXoaDungXongAsync(TaskCompletionSource<string?> tcs, string dem)
    {
        try
        {
            L($"{dem}: đã dừng — chờ extension báo lượt xoá kết thúc (tối đa {HanChoDungXoaLive.TotalSeconds:0}s) rồi mới đóng cửa sổ...");
            var xong = await Task.WhenAny(tcs.Task, Task.Delay(HanChoDungXoaLive)).ConfigureAwait(false);
            L(ReferenceEquals(xong, tcs.Task) ? $"{dem}: extension báo lượt xoá đã kết thúc." : $"{dem}: hết hạn chờ — đóng cửa sổ (yêu cầu giữ trên Hub để xác nhận / làm tiếp).");
        }
        catch { /* best-effort */ }
    }

    /// <summary>Gửi <c>sellerAppStop</c> / <c>uploadProductsStop</c> / <c>downloadMassTemplateStop</c>. Best-effort, không ném, không chờ nối lại lâu.</summary>
    private async Task GuiHuySellerAppAsync(string viecGoi)
    {
        try
        {
            object lenh = viecGoi switch
            {
                "uploadProducts" => new { action = "uploadProductsStop", token = _channel.TokenSellerAppDangCho },
                "downloadMassTemplate" => new { action = "downloadMassTemplateStop", token = _channel.TokenSellerAppDangCho },
                _ => new { action = "sellerAppStop", token = _channel.TokenSellerAppDangCho, viec = viecGoi, khoa = _appDriveKey },
            };
            await _channel.SendAsync(lenh, HanGuiHuyQuanLySp).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            L("Tự động Product Man: không gửi được lệnh huỷ cho extension (" + ex.GetType().Name + ").");
        }
    }

    /// <summary>Nghỉ giữa hai shop theo <see cref="KhoangNghiGiuaShop"/>; dùng chung chỗ nối test <c>_nghiChoTest</c> với nghỉ của vòng check đơn.</summary>
    private async Task NghiGiuaShopQuanLySpAsync(ViecQuanLySp viec, CancellationToken ct, Action<string>? baoTienDo = null)
    {
        var (min, max) = KhoangNghiGiuaShop(viec);
        var ms = _rng.Next((int)min.TotalMilliseconds, (int)max.TotalMilliseconds + 1);
        LanNghiGiuaShopQuanLySp.Add(TimeSpan.FromMilliseconds(ms));
        var giay = ms / 1000;
        var cau = giay >= 60 ? $"Nghỉ {giay / 60}p{giay % 60:00}s trước shop kế..." : $"Nghỉ ~{giay}s trước shop kế...";
        L(cau);
        try { baoTienDo?.Invoke(cau); } catch { /* tiến độ là phụ */ }
        if (_nghiChoTest is not null)
        {
            await _nghiChoTest(ct).ConfigureAwait(false);
            return;
        }
        await Task.Delay(ms, ct).ConfigureAwait(false);
    }
}
