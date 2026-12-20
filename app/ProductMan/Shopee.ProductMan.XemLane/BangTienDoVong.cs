using System;
using System.Collections.Generic;
using System.Linq;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Bảng tiến độ thuần của một lượt tự động. Host chỉ gọi các hàm này rồi phát bản sao trên <see cref="IAutoProductMan.TienDoVongDoi"/>.
/// Shop khoá rỗng hoặc khoá trùng (cùng luật <see cref="VongTuDong.ChonShopTheoVong"/>: không bao giờ bỏ qua) luôn <see cref="TrangThaiShopTienDo.ChuaToi"/>, không gán <see cref="TrangThaiShopTienDo.DaChayTruoc"/>.
/// </summary>
internal static class BangTienDoVong
{
    /// <summary>Tóm tắt của shop đã chạy ở lần trước trong vòng đang dở.</summary>
    internal const string TomTatDaChayTruoc = "đã chạy từ lượt trước";

    /// <summary>Câu ribbon/cửa sổ lúc đang mở list shop, trước khi có danh sách shop.</summary>
    internal const string CauDangMoListShop = "Đang mở list shop…";

    /// <summary>Câu lúc Auto Upload đang đọc Excel, trước khi mở Brave.</summary>
    internal const string CauDangDocExcel = "Đang đọc file Excel nguồn…";

    /// <summary>Đúng chữ <c>GuiTienDo</c> khi <c>laThuLai</c> (<c>Thử lại — đang mở shop...</c>). Chỉ nhịp này được đưa dòng đã có kết quả về <see cref="TrangThaiShopTienDo.DangLam"/>.</summary>
    internal const string CauThuLaiDangMoShop = "Thử lại — đang mở shop";

    /// <summary><see cref="TienDoVongTuDong.DangChay"/> = true, danh sách rỗng, câu = <paramref name="cau"/>.</summary>
    internal static TienDoVongTuDong BatDau(string? tenViec, string? tenTaiKhoan, string? cau, int soTienTrinh = 1)
        => new(true, tenViec ?? "", tenTaiKhoan ?? "", cau ?? "", Array.Empty<DongTienDoShop>(), soTienTrinh < 1 ? 1 : soTienTrinh);

    /// <summary>Đổi câu cả bảng, giữ các dòng.</summary>
    internal static TienDoVongTuDong DatCau(TienDoVongTuDong hien, string? cau)
        => hien with { Cau = cau ?? "" };

    /// <summary>
    /// Mỗi shop một dòng, đúng thứ tự đầu vào.
    /// Khoá nằm trong <paramref name="biTuChoi"/> → <see cref="TrangThaiShopTienDo.TuChoi"/> (tóm tắt trống).
    /// Khoá nằm trong <paramref name="daToiLuot"/> mà không nằm trong <paramref name="biTuChoi"/> → <see cref="TrangThaiShopTienDo.DaChayTruoc"/>.
    /// Còn lại, và mọi khoá rỗng / trùng → <see cref="TrangThaiShopTienDo.ChuaToi"/>.
    /// </summary>
    internal static TienDoVongTuDong NapDanhSach(
        TienDoVongTuDong hien,
        IReadOnlyList<ShopListItem>? shopsTheoThuTu,
        IEnumerable<string>? daToiLuot,
        IEnumerable<string>? biTuChoi)
    {
        var shops = shopsTheoThuTu ?? Array.Empty<ShopListItem>();
        var da = new HashSet<string>(daToiLuot?.Where(s => !string.IsNullOrEmpty(s)) ?? Array.Empty<string>(), StringComparer.Ordinal);
        var tuChoi = new HashSet<string>(biTuChoi?.Where(s => !string.IsNullOrEmpty(s)) ?? Array.Empty<string>(), StringComparer.Ordinal);
        var soLan = shops.GroupBy(OrdersBridgeSession.KhoaShop, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var dong = new List<DongTienDoShop>(shops.Count);
        for (var i = 0; i < shops.Count; i++)
        {
            var s = shops[i];
            var k = OrdersBridgeSession.KhoaShop(s) ?? "";
            var khongGan = string.IsNullOrEmpty(k) || !soLan.TryGetValue(k, out var n) || n != 1;
            TrangThaiShopTienDo tt;
            string tom;
            if (khongGan)
            {
                tt = TrangThaiShopTienDo.ChuaToi;
                tom = "";
            }
            else if (tuChoi.Contains(k))
            {
                tt = TrangThaiShopTienDo.TuChoi;
                tom = "";
            }
            else if (da.Contains(k))
            {
                tt = TrangThaiShopTienDo.DaChayTruoc;
                tom = TomTatDaChayTruoc;
            }
            else
            {
                tt = TrangThaiShopTienDo.ChuaToi;
                tom = "";
            }
            dong.Add(new DongTienDoShop(i + 1, s.ShopName ?? "", k, tt, tom));
        }
        return hien with { Dong = dong };
    }

    /// <summary>
    /// Đánh dấu shop đang làm. Câu cả bảng luôn = <paramref name="cau"/>.
    /// Dòng <see cref="TrangThaiShopTienDo.Xong"/> / <see cref="TrangThaiShopTienDo.Loi"/> / <see cref="TrangThaiShopTienDo.TuChoi"/> / <see cref="TrangThaiShopTienDo.DaChayTruoc"/> không bị đè
    /// (nhịp nghỉ, chờ 429, chờ cuối lượt, gói đến trễ chỉ đổi câu). Ngoại lệ: câu chứa <see cref="CauThuLaiDangMoShop"/> thì đưa đúng dòng đó về <see cref="TrangThaiShopTienDo.DangLam"/>, xoá tóm tắt đang hiện và nhớ trạng thái cùng tóm tắt cũ. Nhịp sau trên cùng dòng không xoá phần nhớ.
    /// Dòng <see cref="TrangThaiShopTienDo.DangLam"/> cũ của shop khác: còn phần nhớ thì trả về kết quả cũ, không thì về <see cref="TrangThaiShopTienDo.ChuaToi"/>.
    /// </summary>
    /// <param name="nhieuShopDangLam">true = lượt nhiều tiến trình: không kéo shop khác từ <see cref="TrangThaiShopTienDo.DangLam"/> về. Mặc định false giữ luật một shop đang làm.</param>
    /// <param name="tomTat">Tóm tắt dòng đang làm. Null = xoá tóm tắt như luật cũ (test cũ còn xanh).</param>
    /// <param name="tienTrinh">Số tiến trình đang làm shop. Null = giữ số đang có nếu dòng đã <see cref="TrangThaiShopTienDo.DangLam"/>, không thì rỗng.</param>
    /// <param name="moLaiLoi">true = giao lại: dòng <see cref="TrangThaiShopTienDo.Loi"/> được đưa về <see cref="TrangThaiShopTienDo.DangLam"/>.</param>
    internal static TienDoVongTuDong DanhDauDangLam(TienDoVongTuDong hien, string? khoa, string? ten, string? cau, bool nhieuShopDangLam = false, string? tomTat = null, string? tienTrinh = null, bool moLaiLoi = false)
    {
        var dong = (hien.Dong ?? Array.Empty<DongTienDoShop>()).ToList();
        var cauMoi = cau ?? "";
        var i = TimDeDanhDau(dong, khoa ?? "", ten ?? "", LaNhipThuLaiThat(cauMoi), moLaiLoi);
        if (i >= 0)
        {
            if (!nhieuShopDangLam)
            {
                for (var j = 0; j < dong.Count; j++)
                {
                    if (j != i && dong[j].TrangThai == TrangThaiShopTienDo.DangLam)
                        dong[j] = HetDangLam(dong[j]);
                }
            }
            var tenMoi = string.IsNullOrWhiteSpace(ten) ? dong[i].TenShop : ten!;
            var dang = dong[i];
            var nhoTt = dang.TrangThaiCu;
            var nhoTom = dang.TomTatCu;
            if (nhoTt is null && DaCoKetQua(dang.TrangThai))
            {
                nhoTt = dang.TrangThai;
                nhoTom = dang.TomTat;
            }
            var tienMoi = tienTrinh ?? (dang.TrangThai == TrangThaiShopTienDo.DangLam ? dang.TienTrinh : "");
            dong[i] = dang with
            {
                TenShop = tenMoi,
                TrangThai = TrangThaiShopTienDo.DangLam,
                TomTat = tomTat ?? "",
                TrangThaiCu = nhoTt,
                TomTatCu = nhoTom,
                TienTrinh = tienMoi ?? "",
            };
        }
        return hien with { Cau = cauMoi, Dong = dong };
    }

    /// <summary>
    /// Đưa shop về <see cref="TrangThaiShopTienDo.ChuaToi"/> và ghi tóm tắt. Không đụng dòng đã có kết quả
    /// (<see cref="TrangThaiShopTienDo.Xong"/> / <see cref="TrangThaiShopTienDo.Loi"/> / <see cref="TrangThaiShopTienDo.TuChoi"/> / <see cref="TrangThaiShopTienDo.DaChayTruoc"/>).
    /// Câu cả bảng chỉ đổi khi <paramref name="cau"/> khác null.
    /// </summary>
    internal static TienDoVongTuDong TraVeChuaToi(TienDoVongTuDong hien, string? khoa, string? ten, string? tomTat, string? cau = null)
    {
        var dong = (hien.Dong ?? Array.Empty<DongTienDoShop>()).ToList();
        var i = TimDeGhi(dong, khoa ?? "", ten ?? "");
        if (i >= 0 && !DaCoKetQua(dong[i].TrangThai))
        {
            var tenMoi = string.IsNullOrWhiteSpace(ten) ? dong[i].TenShop : ten!;
            dong[i] = dong[i] with
            {
                TenShop = tenMoi,
                TrangThai = TrangThaiShopTienDo.ChuaToi,
                TomTat = tomTat ?? "",
                TrangThaiCu = null,
                TomTatCu = null,
                TienTrinh = "",
            };
        }
        return hien with { Cau = cau ?? hien.Cau, Dong = dong };
    }

    /// <summary>Cập nhật tóm tắt / số tiến trình của một dòng, không đổi trạng thái. Câu cả bảng chỉ đổi khi <paramref name="cau"/> khác null. Dòng đã <see cref="TrangThaiShopTienDo.Xong"/> / <see cref="TrangThaiShopTienDo.Loi"/> / <see cref="TrangThaiShopTienDo.TuChoi"/> / <see cref="TrangThaiShopTienDo.DaChayTruoc"/> không bị đè; số tiến trình cũ bị gỡ.</summary>
    internal static TienDoVongTuDong CapNhatTomTat(TienDoVongTuDong hien, string? khoa, string? ten, string? tomTat, string? tienTrinh = null, string? cau = null)
    {
        var dong = (hien.Dong ?? Array.Empty<DongTienDoShop>()).ToList();
        var i = TimDeGhi(dong, khoa ?? "", ten ?? "");
        if (i >= 0)
        {
            if (DaCoKetQua(dong[i].TrangThai))
            {
                dong[i] = dong[i] with { TienTrinh = "" };
            }
            else
            {
                var tenMoi = string.IsNullOrWhiteSpace(ten) ? dong[i].TenShop : ten!;
                dong[i] = dong[i] with
                {
                    TenShop = tenMoi,
                    TomTat = tomTat ?? dong[i].TomTat,
                    TienTrinh = tienTrinh ?? dong[i].TienTrinh,
                };
            }
        }
        return hien with { Cau = cau ?? hien.Cau, Dong = dong };
    }

    /// <summary>
    /// <paramref name="ok"/> ⇒ <see cref="TrangThaiShopTienDo.Xong"/>;
    /// <paramref name="loai"/> là <c>rate-limit</c> hoặc <c>forbidden</c> ⇒ <see cref="TrangThaiShopTienDo.TuChoi"/>;
    /// còn lại ⇒ <see cref="TrangThaiShopTienDo.Loi"/>. Không đổi các dòng khác, không đổi câu cả bảng.
    /// </summary>
    internal static TienDoVongTuDong GhiKetQua(TienDoVongTuDong hien, string? khoa, string? ten, bool ok, string? loai, string? tomTat)
    {
        var dong = (hien.Dong ?? Array.Empty<DongTienDoShop>()).ToList();
        var i = TimDeGhi(dong, khoa ?? "", ten ?? "");
        if (i < 0) return hien;
        var tt = ok
            ? TrangThaiShopTienDo.Xong
            : loai is "rate-limit" or "forbidden"
                ? TrangThaiShopTienDo.TuChoi
                : TrangThaiShopTienDo.Loi;
        var tenMoi = string.IsNullOrWhiteSpace(ten) ? dong[i].TenShop : ten!;
        dong[i] = dong[i] with { TenShop = tenMoi, TrangThai = tt, TomTat = tomTat ?? "", TrangThaiCu = null, TomTatCu = null, TienTrinh = "" };
        return hien with { Dong = dong };
    }

    /// <summary>
    /// <see cref="TienDoVongTuDong.DangChay"/> = false.
    /// Dòng <see cref="TrangThaiShopTienDo.DangLam"/> còn phần nhớ (đang thử lại dở) trả về trạng thái và tóm tắt cũ.
    /// Dòng <see cref="TrangThaiShopTienDo.DangLam"/> lần đầu, chưa có kết quả, thành <see cref="TrangThaiShopTienDo.ChuaToi"/>.
    /// Câu rỗng thì giữ câu đang có.
    /// </summary>
    internal static TienDoVongTuDong KetThuc(TienDoVongTuDong hien, string? cau)
    {
        var dong = (hien.Dong ?? Array.Empty<DongTienDoShop>()).ToList();
        for (var i = 0; i < dong.Count; i++)
        {
            if (dong[i].TrangThai == TrangThaiShopTienDo.DangLam)
                dong[i] = HetDangLam(dong[i]);
        }
        return hien with { DangChay = false, Cau = string.IsNullOrWhiteSpace(cau) ? hien.Cau : cau!, Dong = dong };
    }

    /// <summary>Hết trạng thái đang làm: có nhớ kết quả cũ thì trả về, không thì <see cref="TrangThaiShopTienDo.ChuaToi"/>.</summary>
    private static DongTienDoShop HetDangLam(DongTienDoShop d)
    {
        if (d.TrangThaiCu is { } cu)
            return d with { TrangThai = cu, TomTat = d.TomTatCu ?? "", TrangThaiCu = null, TomTatCu = null, TienTrinh = "" };
        return d with { TrangThai = TrangThaiShopTienDo.ChuaToi, TomTat = "", TienTrinh = "" };
    }

    /// <summary>Dòng chưa có kết quả, hoặc — chỉ khi <paramref name="thuLaiThat"/> — dòng đã có kết quả để mở lại lần thử. <paramref name="moLaiLoi"/> chỉ mở dòng <see cref="TrangThaiShopTienDo.Loi"/>.</summary>
    private static int TimDeDanhDau(List<DongTienDoShop> dong, string khoa, string ten, bool thuLaiThat, bool moLaiLoi = false)
    {
        var i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.DangLam && (string.IsNullOrEmpty(ten) || KhopTen(d, ten)));
        if (i >= 0) return i;
        i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.ChuaToi && (string.IsNullOrEmpty(ten) || KhopTen(d, ten)));
        if (i >= 0) return i;
        i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.ChuaToi);
        if (i >= 0) return i;
        i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.DangLam);
        if (i >= 0) return i;
        if (moLaiLoi)
        {
            i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.Loi && (string.IsNullOrEmpty(ten) || KhopTen(d, ten)));
            if (i >= 0) return i;
            i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.Loi);
            if (i >= 0) return i;
        }
        if (!thuLaiThat) return -1;
        i = Tim(dong, d => KhopKhoa(d, khoa, ten) && DaCoKetQua(d.TrangThai) && (string.IsNullOrEmpty(ten) || KhopTen(d, ten)));
        if (i >= 0) return i;
        return Tim(dong, d => KhopKhoa(d, khoa, ten) && DaCoKetQua(d.TrangThai));
    }

    private static bool LaNhipThuLaiThat(string cau)
        => cau.Contains(CauThuLaiDangMoShop, StringComparison.Ordinal);

    private static bool DaCoKetQua(TrangThaiShopTienDo t)
        => t is TrangThaiShopTienDo.Xong or TrangThaiShopTienDo.Loi or TrangThaiShopTienDo.TuChoi or TrangThaiShopTienDo.DaChayTruoc;

    private static int TimDeGhi(List<DongTienDoShop> dong, string khoa, string ten)
    {
        var i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.DangLam && (string.IsNullOrEmpty(ten) || KhopTen(d, ten)));
        if (i >= 0) return i;
        i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.DangLam);
        if (i >= 0) return i;
        i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.ChuaToi && (string.IsNullOrEmpty(ten) || KhopTen(d, ten)));
        if (i >= 0) return i;
        i = Tim(dong, d => KhopKhoa(d, khoa, ten) && d.TrangThai == TrangThaiShopTienDo.ChuaToi);
        if (i >= 0) return i;
        i = Tim(dong, d => KhopKhoa(d, khoa, ten) && (string.IsNullOrEmpty(ten) || KhopTen(d, ten)));
        if (i >= 0) return i;
        return Tim(dong, d => KhopKhoa(d, khoa, ten));
    }

    private static int Tim(List<DongTienDoShop> dong, Func<DongTienDoShop, bool> loc)
    {
        for (var i = 0; i < dong.Count; i++)
            if (loc(dong[i])) return i;
        return -1;
    }

    private static bool KhopKhoa(DongTienDoShop d, string khoa, string ten)
    {
        if (!string.IsNullOrEmpty(khoa))
            return string.Equals(d.KhoaShop, khoa, StringComparison.Ordinal);
        return KhopTen(d, ten);
    }

    private static bool KhopTen(DongTienDoShop d, string ten)
        => !string.IsNullOrEmpty(ten) && string.Equals(d.TenShop, ten, StringComparison.Ordinal);
}
