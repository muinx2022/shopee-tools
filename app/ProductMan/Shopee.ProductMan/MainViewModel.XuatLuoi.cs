using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Coordination;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>
/// Nút <b>Xuất Excel</b> của lưới "Đồng bộ Shopee" (plans/2026-12-11-xuat-excel-luoi-dong-bo.md): xuất ĐÚNG các dòng lưới đang hiện sau MỌI bộ lọc (tab, lọc con vi phạm, trùng SKU, không bán được, ô tìm,
/// "Xem đã chọn") — TOÀN BỘ các trang (<c>_filteredRows</c>, không phải trang đang hiện) — với đúng bộ cột đang hiện. Chụp dòng + cột trên luồng UI TRƯỚC khi hỏi chỗ lưu / ghi (nhịp nền hay đồng bộ có đổi lưới
/// giữa chừng cũng không ảnh hưởng file); ghi file ở luồng nền. Dựng workbook là hàm thuần ở <see cref="LuoiShopeeXlsx"/>.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Đang xuất (khoá nút, tránh bấm đôi).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(XuatLuoiCommand))]
    private bool _dangXuatLuoi;

    /// <summary>Bật khi lưới có dòng, không đang xuất và dữ liệu đã đọc xong (đang tải lại / lần tải lỗi thì lưới có thể là bản cũ hoặc dở dang — không xuất).</summary>
    private bool CoTheXuatLuoi() => !DangXuatLuoi && !SpDangTai && !SpLoi && _filteredRows.Count > 0;

    /// <summary>Nhãn bộ lọc dùng cho tên file mặc định: tab (+ loại vi phạm) + các lọc phụ đang bật, ngăn bằng "-".</summary>
    internal string NhanBoLocXuat()
    {
        if (_chiXemDaChon) return "Đã chọn";
        var phan = new List<string>
        {
            ShopeeTab switch
            {
                ShopeeProductTab.Live => "Đang hoạt động",
                ShopeeProductTab.Draft => "Bản nháp",
                ShopeeProductTab.Gone => "Không còn",
                ShopeeProductTab.Violation => "Vi phạm",
                ShopeeProductTab.Reviewing => "Chờ duyệt",
                _ => "Tất cả",
            },
        };
        if (ShopeeTab == ShopeeProductTab.Violation && ShopeeViolationSub.Length > 0) phan.Add(SellerShopViolationTypes.Ten(ShopeeViolationSub));
        if (ShopeeDuplicatesOnly) phan.Add("SKU trùng");
        if (UnsoldFilterOn && ShopeeTab is ShopeeProductTab.Live or ShopeeProductTab.All) phan.Add("Không bán được");
        if (!string.IsNullOrWhiteSpace(ShopeeNameFilter)) phan.Add("tên " + ShopeeNameFilter.Trim());
        if (!string.IsNullOrWhiteSpace(ShopeeSkuFilter)) phan.Add("SKU " + ShopeeSkuFilter.Trim());
        return string.Join("-", phan);
    }

    [RelayCommand(CanExecute = nameof(CoTheXuatLuoi))]
    internal async Task XuatLuoiAsync()
    {
        if (!CoTheXuatLuoi()) return;
        DangXuatLuoi = true;
        try
        {
            // CHỤP trên luồng UI: dòng đã lọc (mọi trang), bộ cột đang hiện, tên shop, nhãn lọc.
            var dong = _filteredRows.ToList();
            var cot = LuoiShopeeXlsx.CotCho(_cot, dong.Any(r => r.Product is { PriceMin: { } lo, PriceMax: { } hi } && hi != lo));
            var tenShop = SelectedHubShop?.Name ?? "";
            var macDinh = LuoiShopeeXlsx.TenFileMacDinh(tenShop, NhanBoLocXuat(), _now().LocalDateTime);
            var thuMuc = !string.IsNullOrWhiteSpace(Settings.ExportDirectory) && Directory.Exists(Settings.ExportDirectory)
                ? Settings.ExportDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var duongDan = Prompts.PickSaveFile("Xuất Excel — lưới Đồng bộ Shopee", macDinh, thuMuc);
            if (string.IsNullOrWhiteSpace(duongDan)) return;      // huỷ hộp thoại
            var duoi = LuoiShopeeXlsx.ChuanHoaDuoiXlsx(duongDan);   // gõ tên.xls / không đuôi ⇒ ghi .xlsx (ClosedXML chỉ ghi định dạng xlsx)
            if (!string.Equals(duoi, duongDan, StringComparison.Ordinal) && File.Exists(duoi)
                && !Prompts.Confirm("Xuất Excel", $"File {duoi} đã có. Ghi đè?")) return;
            duongDan = duoi;
            await Task.Run(() => LuoiShopeeXlsx.Ghi(duongDan, dong, cot, tenShop));
            Log($"Đã xuất {dong.Count} dòng → {duongDan}");
        }
        catch (Exception ex)
        {
            // Gợi ý "file đang mở" CHỈ với lỗi ghi file (IO / quyền); lỗi khác nói đúng lỗi của nó.
            var msg = ex is IOException or UnauthorizedAccessException
                ? $"Xuất Excel lỗi: {ex.Message} (file đang mở ở Excel hoặc không có quyền ghi? Đóng file / chọn chỗ khác rồi thử lại.)"
                : $"Xuất Excel lỗi: {ex.Message}";
            Log(msg);
            Prompts.ShowError("Xuất Excel", msg);
        }
        finally { DangXuatLuoi = false; }
    }
}
