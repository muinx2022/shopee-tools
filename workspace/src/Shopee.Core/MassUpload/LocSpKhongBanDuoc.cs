using System.Globalization;
using Shopee.Core.Coordination;

namespace Shopee.Core.MassUpload;

/// <summary>Kết quả <see cref="LocSpKhongBanDuoc.Loc"/>. <see cref="DangHoatDong"/> = SP đang hoạt động (chưa mất) — mẫu số; <see cref="KhongBanDuoc"/>
/// = SP thoả đủ điều kiện "không bán được"; <see cref="KhongCoSku"/> = SP đang hoạt động KHÔNG có SKU nên không xét;
/// <see cref="CoDonKhongRoGio"/> = SP đang hoạt động CÓ đơn nhưng Hub không có giờ của đơn nào (không biết bán khi nào) nên không xét;
/// <see cref="TenKhongChuaDungSku"/> = SP đang hoạt động có <c>parent_sku</c> mà tên SP không kết thúc bằng đúng SKU đó
/// (<see cref="SellerShopSaleItem.NameSkuMismatch"/>) nên đơn không khớp được, không xét.</summary>
public sealed record KetQuaLocKhongBan(IReadOnlyList<SellerShopProduct> KhongBanDuoc, int DangHoatDong, int KhongCoSku, int CoDonKhongRoGio = 0,
    int TenKhongChuaDungSku = 0);

/// <summary>
/// GĐ15 — luật lọc "SP không bán được trong N ngày" của màn "Đồng bộ Shopee" (app Shopee Product Man). HÀM THUẦN: nhận SP của shop bán +
/// số liệu bán Hub tính (<see cref="SellerShopSaleItem"/>) + mốc "bây giờ", không đụng Hub / UI. Mốc so sánh là THỜI ĐIỂM
/// (<c>bayGio − N × 24 giờ</c>), không làm tròn về ngày.
/// <para>SP bị lọc ra khi thoả ĐỦ cả:</para>
/// <list type="number">
/// <item>trạng thái "Đang hoạt động" (<see cref="SellerShopStatuses.Live"/>) và chưa mất (<c>GoneAt</c> null);</item>
/// <item>"về app" đủ lâu: <see cref="NgayVeApp"/> (= <c>FirstSeenAt</c>, mốc BẮT ĐẦU đợt đang hoạt động hiện tại của SP trên app — Hub đặt lại khi SP
/// mất rồi hiện lại hoặc từ trạng thái khác lên "Đang hoạt động") ≤ mốc — biên ĐÚNG N ngày thì VÀO. KHÔNG dùng ngày tạo trên Shopee
/// (<c>CreatedAt</c>; user chốt 2026-11-26: tuổi = thời gian SP đang hoạt động liên tục trên app). Không biết (null) thì KHÔNG lọc ra;</item>
/// <item>không có đơn (không huỷ) trong N ngày gần nhất: <c>LastSoldAt</c> null (và không có đơn nào) hoặc &lt; mốc — biên ĐÚNG N ngày thì coi là CÓ bán,
/// KHÔNG lọc ra.</item>
/// </list>
/// Không lọc ra (không biết bán hay chưa): SP <see cref="SellerShopSaleItem.NoSku"/> (đếm riêng), SP có đơn (<c>OrderCount &gt; 0</c>) mà
/// <c>LastSoldAt</c> null — đơn thiếu giờ (đếm riêng), SP <see cref="SellerShopSaleItem.NameSkuMismatch"/> — tên không chứa đúng SKU (đếm riêng),
/// SP không có dòng số liệu bán (Hub chưa trả).
/// </summary>
public static class LocSpKhongBanDuoc
{
    public const int NgayToiThieu = 1;
    /// <summary>Trần của ô "Tự nhập" = trần <c>days</c> mà Hub nhận (<see cref="SellerShopLimits.MaxSalesWindowDays"/>) — một nguồn.</summary>
    public const int NgayToiDa = SellerShopLimits.MaxSalesWindowDays;

    /// <summary>1 tháng = 30 ngày.</summary>
    public const int NgayMoiThang = 30;

    /// <summary>Shop check đơn lần cuối đẩy đơn lên Hub cách đây quá chừng này ngày thì cảnh báo "chưa đẩy đơn từ …".</summary>
    public const int NguongNgayChuaDayDon = 3;

    /// <summary>Khoảng trống dài nhất (<see cref="SellerShopSalesResponse.LongestGap"/>: đầu cửa sổ → đơn → … → bây giờ) dài hơn chừng này ngày thì cảnh báo "không có đơn nào từ … đến …".</summary>
    public const int NguongNgayKhoangTrongDon = 7;

    /// <summary>Đơn KHÔNG huỷ mới nhất có giờ ≤ now (<see cref="SellerShopSalesResponse.OrdersTo"/>) cách bây giờ quá chừng này ngày → <see cref="LoaiCanhBaoDuLieu.DonMoiNhatQuaCu"/> (kể cả khi <c>LastPushAt</c> tươi vì đơn cũ được đẩy lại).</summary>
    public const int NguongNgayDonMoiNhatQuaCu = 7;

    /// <summary>Tỉ lệ đơn khớp SP của shop thấp hơn mức này thì cảnh báo "có thể ghép nhầm shop" (50%).</summary>
    public const double NguongTiLeKhopDon = 0.5;

    /// <summary>Số đơn đã xét tối thiểu để dám kết luận về tỉ lệ khớp — ít hơn thì cảnh báo "quá ít đơn để xác nhận đã ghép đúng shop".</summary>
    public const int ToiThieuDonDeXetTiLeKhop = 20;

    /// <summary>Từ chừng này đơn đã xét trở lên mà KHÔNG đơn nào khớp SP của shop thì cảnh báo mạnh "gần như chắc ghép nhầm shop" (mẫu nhỏ vẫn đủ
    /// để kết luận khi số khớp bằng 0).</summary>
    public const int NguongDonKhongKhopChacChanGhepNham = 3;

    /// <summary>Số ngày của N tháng (1 tháng = 30 ngày).</summary>
    public static int NgayTuThang(int thang) => thang * NgayMoiThang;

    /// <summary>Số ngày hợp lệ: trong [<see cref="NgayToiThieu"/>, <see cref="NgayToiDa"/>].</summary>
    public static bool NgayHopLe(int soNgay) => soNgay is >= NgayToiThieu and <= NgayToiDa;

    /// <summary>Đọc ô "Tự nhập": số nguyên thuần chữ số (bỏ trắng đầu/cuối) trong khoảng hợp lệ; sai → null.</summary>
    public static int? DocSoNgay(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && NgayHopLe(n) ? n : null;

    /// <summary>Ngày SP "về app": <c>FirstSeenAt</c> (Hub thấy lần đầu qua đồng bộ); null = không biết.</summary>
    public static DateTimeOffset? NgayVeApp(SellerShopProduct p) => p.FirstSeenAt;

    /// <summary>Mốc cắt: <c>bayGio − soNgay ngày</c>.</summary>
    public static DateTimeOffset Moc(DateTimeOffset bayGio, int soNgay) => bayGio.AddDays(-soNgay);

    /// <summary>SP có "đang hoạt động" để tính vào mẫu số không: trạng thái live và chưa mất.</summary>
    public static bool DangHoatDong(SellerShopProduct p) => p.GoneAt is null && p.Status == SellerShopStatuses.Live;

    /// <summary>SP có đơn nhưng không có giờ của đơn nào — không biết bán khi nào.</summary>
    public static bool CoDonKhongRoGio(SellerShopSaleItem? ban) => ban is { NoSku: false, LastSoldAt: null, OrderCount: > 0 };

    /// <summary>SP thoả đủ điều kiện "không bán được trong <paramref name="soNgay"/> ngày"? <paramref name="ban"/> = số liệu bán Hub trả cho SP
    /// (null = Hub không trả → không lọc ra).</summary>
    public static bool KhongBanDuoc(SellerShopProduct p, SellerShopSaleItem? ban, int soNgay, DateTimeOffset bayGio)
    {
        if (!DangHoatDong(p) || ban is null || ban.NoSku || ban.NameSkuMismatch || CoDonKhongRoGio(ban)) return false;
        var moc = Moc(bayGio, soNgay);
        if (NgayVeApp(p) is not { } veApp || veApp > moc) return false;
        return ban.LastSoldAt is not { } luc || luc < moc;
    }

    /// <summary>Lọc cả danh sách SP. <paramref name="banTheoItem"/> = số liệu bán theo itemId (rỗng nếu shop chưa ghép / chưa đọc được).</summary>
    public static KetQuaLocKhongBan Loc(IEnumerable<SellerShopProduct> sanPham, IReadOnlyDictionary<long, SellerShopSaleItem> banTheoItem,
        int soNgay, DateTimeOffset bayGio)
    {
        var ra = new List<SellerShopProduct>();
        int dang = 0, khongSku = 0, khongRoGio = 0, tenLech = 0;
        foreach (var p in sanPham)
        {
            if (!DangHoatDong(p)) continue;
            dang++;
            banTheoItem.TryGetValue(p.ItemId, out var ban);
            if (ban is { NoSku: true }) khongSku++;
            if (CoDonKhongRoGio(ban)) khongRoGio++;
            if (ban is { NameSkuMismatch: true }) tenLech++;
            if (KhongBanDuoc(p, ban, soNgay, bayGio)) ra.Add(p);
        }
        return new KetQuaLocKhongBan(ra, dang, khongSku, khongRoGio, tenLech);
    }

    /// <summary>Cảnh báo độ phủ dữ liệu đơn; null = đủ phủ. <paramref name="donTu"/> = giờ đơn sớm nhất Hub có của shop check đơn
    /// (<see cref="SellerShopSalesResponse.OrdersFrom"/>): null → chưa có đơn nào; sau mốc <c>bayGio − N</c> → SP lọc ra có thể đã bán trước đó.</summary>
    public static string? CanhBaoPhuDuLieu(DateTimeOffset? donTu, int soNgay, DateTimeOffset bayGio)
    {
        if (donTu is not { } tu) return "Shop check đơn chưa có đơn nào trên Hub — mọi SP đều hiện là không bán được.";
        return tu > Moc(bayGio, soNgay)
            ? $"Đơn của shop này mới có từ {tu.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} — SP lọc ra có thể đã bán trước ngày đó."
            : null;
    }

    /// <summary>
    /// MỌI cảnh báo về độ tin cậy của dữ liệu đơn dùng để lọc (rỗng = tin được). Danh sách này là nguồn của cờ <c>CoCanhBaoDuLieu</c> mà đợt 2
    /// (xoá SP) dùng để chặn xoá. Theo thứ tự:
    /// <list type="number">
    /// <item>độ phủ — <see cref="CanhBaoPhuDuLieu"/>;</item>
    /// <item>shop check đơn lâu không đẩy đơn: <see cref="SellerShopSalesResponse.LastPushAt"/> cũ hơn <see cref="NguongNgayChuaDayDon"/> ngày;</item>
    /// <item><see cref="SellerShopSalesResponse.WindowDays"/> không phải N đang xét → "chưa kiểm được khoảng trống / tỉ lệ khớp" (không được im lặng bỏ);</item>
    /// <item>Hub có đơn từ trước mà KHÔNG có đơn không huỷ nào trong cả cửa sổ N ngày (bịt ca N nhỏ, khi khoảng trống không bao giờ vượt
    /// <see cref="NguongNgayKhoangTrongDon"/>); nếu không thì khoảng trống đơn dài hơn <see cref="NguongNgayKhoangTrongDon"/> ngày;</item>
    /// <item>tỉ lệ khớp đơn ↔ SP: không đơn nào khớp (từ <see cref="NguongDonKhongKhopChacChanGhepNham"/> đơn) → cảnh báo mạnh; dưới
    /// <see cref="NguongTiLeKhopDon"/> với ít nhất <see cref="ToiThieuDonDeXetTiLeKhop"/> đơn → cảnh báo tỉ lệ; ít hơn
    /// <see cref="ToiThieuDonDeXetTiLeKhop"/> đơn → "quá ít để xác nhận";</item>
    /// <item>shop check đơn đang ghép với từ 2 shop bán trở lên.</item>
    /// </list>
    /// <paramref name="tenShopBan"/> = tên shop bán đang xem (để liệt kê trong cảnh báo ghép chung).
    /// </summary>
    public static IReadOnlyList<string> CanhBaoDuLieu(SellerShopSalesResponse r, int soNgay, DateTimeOffset bayGio, string? tenShopBan = null) =>
        CanhBaoDuLieuCoLoai(r, soNgay, bayGio, tenShopBan).Select(c => c.Chu).ToList();

    /// <summary>Đúng các cảnh báo của <see cref="CanhBaoDuLieu"/> (cùng thứ tự, cùng chữ) nhưng kèm LOẠI của từng cảnh báo — để đợt 2 (xoá SP)
    /// phân biệt "khoảng trống đơn" (<see cref="LoaiCanhBaoDuLieu.KhoangTrongDon"/>) với các cảnh báo khác mà không phải so chuỗi.</summary>
    public static IReadOnlyList<CanhBaoDuLieuMuc> CanhBaoDuLieuCoLoai(SellerShopSalesResponse r, int soNgay, DateTimeOffset bayGio, string? tenShopBan = null)
    {
        var ds = new List<CanhBaoDuLieuMuc>();
        void Them(LoaiCanhBaoDuLieu loai, string chu) => ds.Add(new CanhBaoDuLieuMuc(loai, chu));
        if (CanhBaoPhuDuLieu(r.OrdersFrom, soNgay, bayGio) is { } phu) Them(LoaiCanhBaoDuLieu.PhuDuLieu, phu);
        if (r.LastPushAt is { } day && bayGio - day > TimeSpan.FromDays(NguongNgayChuaDayDon))
            Them(LoaiCanhBaoDuLieu.ChuaDayDon, $"Shop check đơn chưa đẩy đơn lên Hub từ {day.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} — SP lọc ra có thể đã bán sau ngày đó.");
        if (r.WindowDays != soNgay)
        {
            Them(LoaiCanhBaoDuLieu.ChuaKiemDuoc, $"Chưa kiểm được khoảng trống đơn / tỉ lệ khớp cho {soNgay} ngày (số liệu Hub tính cho {(r.WindowDays is { } w ? w + " ngày" : "khoảng không rõ")}).");
        }
        else
        {
            if (r.OrdersFrom is not null && r.Match is { OrdersConsidered: 0 })
                Them(LoaiCanhBaoDuLieu.KhongCoDonTrongCuaSo, $"Không có đơn nào trong {soNgay} ngày gần nhất — kiểm tra app check đơn còn chạy không.");
            else
            {
                // Đoạn cuối "đơn mới nhất → bây giờ": LastPushAt có thể tươi giả (đơn cũ đẩy lại) nên xét thẳng đơn KHÔNG huỷ mới nhất có giờ ≤ now (OrdersTo của Hub, vòng sửa 3 / T3).
                if (r.OrdersFrom is not null && r.OrdersTo is null)
                    Them(LoaiCanhBaoDuLieu.DonMoiNhatQuaCu, "Hub không có đơn nào hợp lệ (không huỷ, giờ không ở tương lai) — không biết app check đơn có còn chạy không.");
                else if (r.OrdersTo is { } to && bayGio - to > TimeSpan.FromDays(NguongNgayDonMoiNhatQuaCu))
                    Them(LoaiCanhBaoDuLieu.DonMoiNhatQuaCu, $"Đơn (không huỷ) mới nhất trên Hub là ngày {to.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}, cách đây {(int)Math.Floor((bayGio - to).TotalDays)} ngày (> {NguongNgayDonMoiNhatQuaCu} ngày) — có thể app check đơn đã ngừng chạy, SP lọc ra có thể đã bán sau ngày đó.");
                // Khoảng trống dài nhất LongestGap (đầu cửa sổ, giữa các đơn, và đoạn cuối tới bây giờ) > 7 ngày — y như trước GĐ15 đợt 2 (Hub cũ cũng có trường này).
                if (r.LongestGap is { } g && g.To - g.From > TimeSpan.FromDays(NguongNgayKhoangTrongDon))
                    Them(LoaiCanhBaoDuLieu.KhoangTrongDon, $"Từ {g.From.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} đến {g.To.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} không có đơn nào trên Hub — có thể app check đơn đã ngừng chạy.");
            }
            if (r.Match is { OrdersConsidered: > 0 } m)
            {
                if (m.OrdersMatched == 0 && m.OrdersConsidered >= NguongDonKhongKhopChacChanGhepNham)
                    Them(LoaiCanhBaoDuLieu.KhopThap, $"Không đơn nào khớp SP của shop này (0/{m.OrdersConsidered} đơn) — gần như chắc ghép nhầm shop.");
                else if (m.OrdersConsidered >= ToiThieuDonDeXetTiLeKhop && m.OrdersMatched < NguongTiLeKhopDon * m.OrdersConsidered)
                    Them(LoaiCanhBaoDuLieu.KhopThap, $"Chỉ {(int)Math.Floor(100.0 * m.OrdersMatched / m.OrdersConsidered)}% đơn của shop check đơn khớp SP của shop này " +
                           $"({m.OrdersMatched}/{m.OrdersConsidered} đơn) — có thể ghép nhầm shop.");
                if (m.OrdersConsidered < ToiThieuDonDeXetTiLeKhop)
                    Them(LoaiCanhBaoDuLieu.KhopThap, $"Chỉ có {m.OrdersConsidered} đơn trong {soNgay} ngày — quá ít để xác nhận đã ghép đúng shop.");
            }
        }
        if (r.OtherLinkedShops is { Count: > 0 } khac)
        {
            var ten = new List<string> { string.IsNullOrWhiteSpace(tenShopBan) ? "shop đang xem" : tenShopBan.Trim() };
            ten.AddRange(khac.Select(k => string.IsNullOrWhiteSpace(k.Name) ? "shop " + k.ShopId : k.Name!.Trim()));
            Them(LoaiCanhBaoDuLieu.GhepChung, $"Shop check đơn {(string.IsNullOrWhiteSpace(r.OrdersShopUsername) ? "id " + r.OrdersShopId : r.OrdersShopUsername)} đang ghép với " +
                   $"{ten.Count} shop bán ({string.Join(", ", ten)}) — có thể ghép nhầm.");
        }
        return ds;
    }
}

/// <summary>Loại cảnh báo của <see cref="LocSpKhongBanDuoc.CanhBaoDuLieuCoLoai"/> — MỌI loại đều chặn xoá SP (vòng sửa 3 bỏ ngoại lệ "shop bán chậm"). <see cref="KhoangTrongDon"/> = khoảng trống
/// dài nhất (<c>LongestGap</c>, gồm đoạn cuối tới bây giờ) &gt; 7 ngày; <see cref="DonMoiNhatQuaCu"/> = đơn không huỷ mới nhất (giờ ≤ now) cách bây giờ &gt; 7 ngày; <see cref="KhongCoDonTrongCuaSo"/> = Hub có đơn từ
/// trước mà KHÔNG có đơn không huỷ nào trong cả cửa sổ N ngày; <see cref="KhopThap"/> = mọi cảnh báo về tỉ lệ khớp đơn ↔ SP (không khớp, tỉ lệ thấp, quá ít đơn để xác nhận).</summary>
public enum LoaiCanhBaoDuLieu { PhuDuLieu, ChuaDayDon, ChuaKiemDuoc, KhoangTrongDon, KhopThap, GhepChung, KhongCoDonTrongCuaSo, DonMoiNhatQuaCu }

/// <summary>Một cảnh báo dữ liệu: <see cref="Loai"/> + <see cref="Chu"/> (chữ hiển thị cho user, y hệt <see cref="LocSpKhongBanDuoc.CanhBaoDuLieu"/>).</summary>
public sealed record CanhBaoDuLieuMuc(LoaiCanhBaoDuLieu Loai, string Chu);

/// <summary>GĐ15 — gợi ý shop check đơn cho shop bán chưa ghép: tên trùng (không phân biệt hoa thường, bỏ khoảng trắng thừa). HÀM THUẦN.
/// Chỉ GỢI Ý, không tự lưu.</summary>
public static class GoiYShopCheckDon
{
    /// <summary>Chuẩn hoá để so tên: gộp mọi cụm khoảng trắng thành một dấu cách, trim, hạ chữ thường.</summary>
    public static string ChuanHoaTen(string? s) =>
        string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>Các shop check đơn có tên (hoặc username — Hub đặt tên = username khi tự đăng ký) trùng <paramref name="tenShopBan"/>.</summary>
    public static List<SellerShopOrdersShop> GoiY(string? tenShopBan, IEnumerable<SellerShopOrdersShop> shopCheckDon)
    {
        var khoa = ChuanHoaTen(tenShopBan);
        if (khoa.Length == 0) return [];
        return shopCheckDon.Where(s => ChuanHoaTen(s.Name) == khoa || ChuanHoaTen(s.Username) == khoa).ToList();
    }
}
