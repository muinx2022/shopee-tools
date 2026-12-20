using System.Globalization;
using ClosedXML.Excel;
using Shopee.Core.Coordination;

namespace Shopee.Upload.Services;

/// <summary>Kiểu ô của một cột xuất: chữ (id / SKU luôn là CHỮ — không mất số 0 đầu, không thành 4.6E+10), số, ngày giờ, ngày.</summary>
public enum KieuCotXuat { Chu, So, NgayGio, Ngay }

/// <summary>Một cột của file xuất lưới "Đồng bộ Shopee": tiêu đề, kiểu ô và cách lấy giá trị từ một dòng lưới (<c>null</c> = ô trống; <see cref="DateTimeOffset"/> = ô ngày; <see cref="string"/> = chữ; số = ô số).</summary>
public sealed record CotXuat(string TieuDe, KieuCotXuat Kieu, Func<ShopeeProductRow, object?> Lay);

/// <summary>
/// Xuất ĐÚNG những gì lưới SP của màn "Đồng bộ Shopee" đang hiện ra .xlsx (2026-12-11, plans/2026-12-11-xuat-excel-luoi-dong-bo.md). Phần dựng THUẦN (không UI, không hộp thoại):
/// (dòng đã lọc, cột đang hiện, tên sheet) → workbook ClosedXML — thư viện Shopee.Core đã dùng cho mọi file Excel của app. Cột lấy theo <see cref="ShopeeCot"/> (cùng nguồn với độ rộng cột của lưới)
/// nên mỗi bộ lọc có bộ cột riêng; bỏ ô tick, nút "Mở" (thuần giao diện) và ảnh bìa (lưới không hiện ảnh).
/// </summary>
public static class LuoiShopeeXlsx
{
    private const string FmtNgayGio = "dd/MM/yyyy HH:mm";
    private const string FmtNgay = "dd/MM/yyyy";
    private const double RongToiDa = 60;
    private const double RongToiThieu = 8;
    /// <summary>Excel: một ô chứa tối đa 32.767 ký tự — dài hơn thì ClosedXML ném và hỏng cả file.</summary>
    public const int ToiDaKyTuO = 32_767;

    /// <summary>Bộ cột theo cột đang hiện của lưới, cùng thứ tự với lưới. <paramref name="coGiaKhacNhau"/> = có dòng giá min ≠ max (lưới hiện "min–max"): thêm cột "Giá cao nhất" để không mất số liệu.</summary>
    public static IReadOnlyList<CotXuat> CotCho(ShopeeCot cot, bool coGiaKhacNhau)
    {
        var ds = new List<CotXuat>
        {
            new("itemId mới", KieuCotXuat.Chu, r => r.ItemId.ToString(CultureInfo.InvariantCulture)),
            new("Tên", KieuCotXuat.Chu, r => r.Name),
            new("SKU", KieuCotXuat.Chu, r => r.Sku),
            new("itemId gốc", KieuCotXuat.Chu, r => r.SourceItemId),
            new("SKU trùng", KieuCotXuat.Chu, r => r.DuplicateText),
        };
        if (cot.Status) ds.Add(new("Trạng thái", KieuCotXuat.Chu, r => r.StatusText));
        if (cot.ViolationCompact) ds.Add(new("Vi phạm", KieuCotXuat.Chu, r => r.ViolationCompact));
        if (cot.ViolationDetail)
        {
            ds.Add(new("Loại", KieuCotXuat.Chu, r => r.ViolationTypeText));
            ds.Add(new("Loại vi phạm", KieuCotXuat.Chu, r => r.ViolationKindText));
            ds.Add(new("Lý do vi phạm", KieuCotXuat.Chu, r => r.ViolationReasonText));      // lý do NGẮN (phần trước "\n")
            ds.Add(new("Hướng dẫn", KieuCotXuat.Chu, r => r.ViolationReasonDetail));       // phần hướng dẫn (sau "\n") — không bao giờ để "\n" thô trong ô lý do
            ds.Add(new("Hạn sửa / khiếu nại", KieuCotXuat.Ngay, r => r.Product.ViolationDeadline is { } d && MainViewModel.LaViPham(r.Product) ? d : null));
        }
        if (cot.Price)
        {
            ds.Add(new("Giá", KieuCotXuat.So, r => r.Product.PriceMin));
            if (coGiaKhacNhau) ds.Add(new("Giá cao nhất", KieuCotXuat.So, r => r.Product.PriceMax));
        }
        if (cot.Stock) ds.Add(new("Tồn", KieuCotXuat.So, r => r.Product.Stock));
        if (cot.Sales)
        {
            ds.Add(new("Về app", KieuCotXuat.NgayGio, r => Shopee.Core.MassUpload.LocSpKhongBanDuoc.NgayVeApp(r.Product)));
            ds.Add(new("Bán gần nhất", KieuCotXuat.NgayGio, r => r.Sale is { LastSoldAt: { } at } && !r.Sale.NoSku && !r.Sale.NameSkuMismatch ? at : r.LastSold));   // ngày thật khi có; không thì chữ giải thích như lưới
            ds.Add(new("Số đơn", KieuCotXuat.So, r => r.Sale is null || r.Sale.NoSku ? null : r.Sale.OrderCount));
        }
        if (cot.Created) ds.Add(new("Tạo", KieuCotXuat.NgayGio, r => r.Product.CreatedAt));
        if (cot.Modified) ds.Add(new("Sửa", KieuCotXuat.NgayGio, r => r.Product.ModifiedAt));
        if (cot.Updated) ds.Add(new("Cập nhật", KieuCotXuat.NgayGio, r => r.Product.ModifiedAt));
        ds.Add(new("Đồng bộ", KieuCotXuat.NgayGio, r => r.Product.SyncedAt));
        return ds;
    }

    /// <summary>Dựng workbook MỘT sheet: hàng 1 = tiêu đề (đậm, cố định, có bộ lọc), các hàng sau theo ĐÚNG thứ tự <paramref name="dong"/>. Không ghi file.</summary>
    public static XLWorkbook Dung(IReadOnlyList<ShopeeProductRow> dong, IReadOnlyList<CotXuat> cot, string tenSheet)
    {
        var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(TenSheet(tenSheet));
        var rong = new double[cot.Count];
        for (var c = 0; c < cot.Count; c++)
        {
            var h = ws.Cell(1, c + 1);
            h.Value = cot[c].TieuDe;
            h.Style.Font.Bold = true;
            rong[c] = cot[c].TieuDe.Length;
        }
        for (var r = 0; r < dong.Count; r++)
        {
            for (var c = 0; c < cot.Count; c++)
            {
                var v = cot[c].Lay(dong[r]);
                if (v is null) continue;
                var cell = ws.Cell(r + 2, c + 1);
                var len = Ghi(cell, cot[c].Kieu, v);
                if (len > rong[c]) rong[c] = len;
            }
        }
        for (var c = 0; c < cot.Count; c++) ws.Column(c + 1).Width = Math.Clamp(rong[c] + 2, RongToiThieu, RongToiDa);
        ws.SheetView.FreezeRows(1);
        if (cot.Count > 0) ws.Range(1, 1, Math.Max(1, dong.Count + 1), cot.Count).SetAutoFilter();
        return wb;
    }

    /// <summary>Ghi một ô theo kiểu cột; trả độ dài chữ hiển thị (để tính độ rộng cột). Chữ có "\n" vẫn là chữ (không bị hiểu thành công thức / số).</summary>
    private static int Ghi(IXLCell cell, KieuCotXuat kieu, object v)
    {
        switch (v)
        {
            case DateTimeOffset at:
                cell.Value = at.ToLocalTime().DateTime;
                cell.Style.DateFormat.Format = kieu == KieuCotXuat.Ngay ? FmtNgay : FmtNgayGio;
                return kieu == KieuCotXuat.Ngay ? FmtNgay.Length : FmtNgayGio.Length;
            case long n:
                cell.Value = n;
                cell.Style.NumberFormat.Format = "#,##0";
                return n.ToString("N0", CultureInfo.InvariantCulture).Length;
            case int n:
                cell.Value = n;
                cell.Style.NumberFormat.Format = "#,##0";
                return n.ToString("N0", CultureInfo.InvariantCulture).Length;
            default:
                var s = Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
                if (s.Length == 0) return 0;
                if (s.Length > ToiDaKyTuO) s = s[..(char.IsHighSurrogate(s[ToiDaKyTuO - 1]) ? ToiDaKyTuO - 1 : ToiDaKyTuO)];   // cắt, không cắt đôi cặp thay thế
                cell.Style.NumberFormat.Format = "@";            // định dạng Text TRƯỚC khi ghi: itemId / SKU toàn số không thành số, không mất số 0 đầu
                cell.Value = s;
                return s.Contains('\n') ? s[..s.IndexOf('\n')].Length : s.Length;
        }
    }

    /// <summary>Ghi workbook ra <paramref name="duongDan"/> (ném nếu file đang mở ở Excel / không có quyền). Chạy được ở luồng nền.</summary>
    public static void Ghi(string duongDan, IReadOnlyList<ShopeeProductRow> dong, IReadOnlyList<CotXuat> cot, string tenSheet)
    {
        using var wb = Dung(dong, cot, tenSheet);
        wb.SaveAs(duongDan);
    }

    /// <summary>Đuôi .xlsx bắt buộc: đã .xlsx ⇒ giữ; .xls ⇒ đổi thành .xlsx; không đuôi / đuôi khác ⇒ nối thêm .xlsx.</summary>
    public static string ChuanHoaDuoiXlsx(string duongDan)
    {
        var ext = Path.GetExtension(duongDan);
        if (string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)) return duongDan;
        if (string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase)) return duongDan[..^ext.Length] + ".xlsx";
        return duongDan + ".xlsx";
    }

    /// <summary>Tên sheet hợp lệ của Excel: bỏ <c>\ / ? * [ ] :</c>, tối đa 31 ký tự, không trống, không bắt đầu / kết thúc bằng dấu nháy đơn.</summary>
    public static string TenSheet(string? ten)
    {
        var s = new string((ten ?? "").Where(ch => !"\\/?*[]:".Contains(ch) && !char.IsControl(ch)).ToArray()).Trim().Trim('\'').Trim();
        if (s.Length > 31) s = s[..(char.IsHighSurrogate(s[30]) ? 30 : 31)].Trim().Trim('\'').Trim();   // không cắt đôi cặp thay thế (emoji…)
        return s.Length == 0 ? "SP Shopee" : s;
    }

    /// <summary>Tên file mặc định <c>&lt;tên shop&gt;-&lt;bộ lọc&gt;-yyyyMMdd-HHmm.xlsx</c>, đã bỏ ký tự cấm của hệ thống file (thay bằng "_"), gọn khoảng trắng, tên tối đa ~120 ký tự.</summary>
    public static string TenFileMacDinh(string? tenShop, string? boLoc, DateTime luc)
    {
        var goc = $"{Sach(tenShop, "shop")}-{Sach(boLoc, "tat-ca")}";
        if (goc.Length > 120) goc = goc[..120].TrimEnd(' ', '.', '-', '_');
        return $"{goc}-{luc:yyyyMMdd-HHmm}.xlsx";

        static string Sach(string? s, string macDinh)
        {
            var cam = Path.GetInvalidFileNameChars();
            var t = new string((s ?? "").Select(ch => cam.Contains(ch) || char.IsControl(ch) ? '_' : ch).ToArray());
            t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim().TrimEnd('.');
            return t.Length == 0 ? macDinh : t;
        }
    }
}
