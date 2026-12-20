using ClosedXML.Excel;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>
/// Nút "Xuất Excel" của lưới Đồng bộ Shopee (plans/2026-12-11-xuat-excel-luoi-dong-bo.md): xuất đúng các dòng lưới đang hiện sau mọi bộ lọc (mọi trang), đúng bộ cột đang hiện,
/// kiểu ô (id = chữ, giá / tồn = số, ngày = ô ngày), lý do vi phạm tách "Hướng dẫn", chụp dòng trước khi hỏi chỗ lưu, lỗi file khoá được báo mà không đổ app.
/// </summary>
public sealed class XuatLuoiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-xuatluoi-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 3, 0, 0, TimeSpan.Zero);
    private const long Id1 = 46_522_336_894;

    public XuatLuoiTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Prompts : IExportPrompts
    {
        public string? SavePath;
        public Action? KhiHoiChoLuu;
        public string? TenMacDinh, ThuMucGoi;
        public List<string> Loi = [];
        public string? PickWorkbook(string? current) => null;
        public IReadOnlyList<string> PickTemplates() => [];
        public string? PickImage(string? current) => null;
        public string? PickFolder(string? current) => null;
        public bool Confirm(string title, string message) => true;
        public bool ConfirmDefaultYes(string title, string message) => true;
        public bool ConfirmTyped(string title, string message, string requiredText) => true;
        public void OpenFolder(string path) { }
        public string? PickSaveFile(string title, string defaultFileName, string? initialDirectory) { TenMacDinh = defaultFileName; ThuMucGoi = initialDirectory; KhiHoiChoLuu?.Invoke(); return SavePath; }
        public void ShowError(string title, string message) => Loi.Add(message);
    }

    private static SellerShopProduct P(long id, string status, string sku, long price = 100_000, long? max = null, string? vType = null, string? vReason = null) =>
        new(id, "SP " + id, sku, status, price, max ?? price, 5, null, null, Now, null, Now.AddDays(-3), Now.AddDays(-1), Now.AddDays(-2), vType, vType is null ? null : "Hàng cấm", vReason, vType is null ? null : Now.AddDays(5));

    private (MainViewModel Vm, Prompts Pr) Setup(params SellerShopProduct[] products)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        Assert.True(store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 }] }, browserChecks: false).Saved);
        var hub = new FakeHub();
        hub.Shops.Add(new SellerShopInfo(7, "Shop: Bảy/Đẹp?", null, Now, ["live"], new() { ["live"] = 3 }, 0, 0, 1));
        hub.Products[7] = products.ToList();
        var pr = new Prompts { SavePath = Path.Combine(_dir, "ra.xlsx") };
        var vm = new MainViewModel(store, a => a(), _ => true, exportPrompts: pr, showBrowserFeatures: false, shopeeShops: hub, now: () => Now, delay: (_, _) => Task.CompletedTask);
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.Account?.Label == "Shop A");
        return (vm, pr);
    }

    private SellerShopProduct[] Mau() =>
    [
        P(Id1, "live", "00123", 100_000, 150_000),
        P(Id1 + 1, "live", "DUP"),
        P(Id1 + 2, "live", "dup"),
        P(Id1 + 3, "draft", "D4"),
        P(Id1 + 4, "violation", "V5", vType: SellerShopViolationTypes.Banned, vReason: "Hàng cấm bán\nXoá SP rồi khiếu nại trong 7 ngày"),
    ];

    private static (string[] Header, IXLWorksheet Ws) Doc(string path)
    {
        var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        var n = ws.LastColumnUsed()!.ColumnNumber();
        return (Enumerable.Range(1, n).Select(c => ws.Cell(1, c).GetString()).ToArray(), ws);
    }

    [Fact]
    public async Task TatCa_XuatDuMoiTrang_ThuTuLuoi_BoLocThiChiXuatDongDangHien()
    {
        var (vm, pr) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.All;
        vm.ShopeePageSize = 2;                                          // lưới chia nhiều trang: file vẫn đủ
        await vm.XuatLuoiAsync();
        var (_, ws) = Doc(pr.SavePath!);
        Assert.Equal(5, ws.LastRowUsed()!.RowNumber() - 1);
        Assert.Equal([Id1, Id1 + 1, Id1 + 2, Id1 + 3, Id1 + 4], Enumerable.Range(2, 5).Select(r => long.Parse(ws.Cell(r, 1).GetString())).ToArray());
        Assert.Contains("Đã xuất 5 dòng", vm.LogText);
        Assert.Contains(pr.SavePath!, vm.LogText);

        vm.ShopeeTab = ShopeeProductTab.Live;
        vm.ShopeeDuplicatesOnly = true;                                 // lọc SKU trùng (không phân biệt hoa thường)
        File.Delete(pr.SavePath!);
        await vm.XuatLuoiAsync();
        var (_, ws2) = Doc(pr.SavePath!);
        Assert.Equal([Id1 + 1, Id1 + 2], Enumerable.Range(2, ws2.LastRowUsed()!.RowNumber() - 1).Select(r => long.Parse(ws2.Cell(r, 1).GetString())).ToArray());
        Assert.Contains("SKU trùng", pr.TenMacDinh);
        Assert.Contains("Đang hoạt động", pr.TenMacDinh);
    }

    [Fact]
    public async Task BoCot_KhacNhauTheoBoLoc_LiveVsViPham()
    {
        var (vm, pr) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.Live;
        await vm.XuatLuoiAsync();
        var live = Doc(pr.SavePath!).Header;
        Assert.Contains("Trạng thái", live);
        Assert.Contains("Về app", live);
        Assert.Contains("Tạo", live);
        Assert.DoesNotContain("Lý do vi phạm", live);
        Assert.Contains("Giá cao nhất", live);                          // có SP giá min ≠ max

        vm.ShopeeTab = ShopeeProductTab.Violation;
        File.Delete(pr.SavePath!);
        await vm.XuatLuoiAsync();
        var vp = Doc(pr.SavePath!).Header;
        Assert.Contains("Lý do vi phạm", vp);
        Assert.Contains("Hướng dẫn", vp);
        Assert.Contains("Hạn sửa / khiếu nại", vp);
        Assert.Contains("Cập nhật", vp);
        Assert.DoesNotContain("Trạng thái", vp);
        Assert.DoesNotContain("Về app", vp);
        Assert.DoesNotContain(vp, h => h == "" || h == "Mở");
    }

    [Fact]
    public async Task KieuO_IdVaSkuLaChu_GiaTonLaSo_NgayLaONgay_LyDoTachHuongDan()
    {
        var (vm, pr) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.Live;
        await vm.XuatLuoiAsync();
        var (h, ws) = Doc(pr.SavePath!);
        int Col(string t) => Array.IndexOf(h, t) + 1;
        Assert.Equal(XLDataType.Text, ws.Cell(2, Col("itemId mới")).DataType);
        Assert.Equal(Id1.ToString(), ws.Cell(2, 1).GetString());
        Assert.Equal(XLDataType.Text, ws.Cell(2, Col("SKU")).DataType);
        Assert.Equal("00123", ws.Cell(2, Col("SKU")).GetString());      // không mất số 0 đầu
        Assert.Equal(XLDataType.Number, ws.Cell(2, Col("Giá")).DataType);
        Assert.Equal(100_000, ws.Cell(2, Col("Giá")).GetDouble());
        Assert.Equal(150_000, ws.Cell(2, Col("Giá cao nhất")).GetDouble());
        Assert.Equal(XLDataType.Number, ws.Cell(2, Col("Tồn")).DataType);
        Assert.Equal(XLDataType.DateTime, ws.Cell(2, Col("Tạo")).DataType);
        Assert.Equal("dd/MM/yyyy HH:mm", ws.Cell(2, Col("Tạo")).Style.DateFormat.Format);
        Assert.Equal(Now.AddDays(-3).ToLocalTime().DateTime, ws.Cell(2, Col("Tạo")).GetDateTime());
        Assert.True(ws.Row(1).Style.Font.Bold || ws.Cell(1, 1).Style.Font.Bold);
        Assert.True(ws.SheetView.SplitRow == 1 || ws.SheetView.SplitRow >= 1);
        Assert.NotNull(ws.AutoFilter);
        Assert.All(Enumerable.Range(1, h.Length), c => Assert.InRange(ws.Column(c).Width, 8, 60));
        Assert.Equal("Shop BảyĐẹp", ws.Name);                            // ký tự cấm của tên sheet bị bỏ

        vm.ShopeeTab = ShopeeProductTab.Violation;
        File.Delete(pr.SavePath!);
        await vm.XuatLuoiAsync();
        var (h2, ws2) = Doc(pr.SavePath!);
        int C2(string t) => Array.IndexOf(h2, t) + 1;
        Assert.Equal("Hàng cấm bán", ws2.Cell(2, C2("Lý do vi phạm")).GetString());
        Assert.Equal("Xoá SP rồi khiếu nại trong 7 ngày", ws2.Cell(2, C2("Hướng dẫn")).GetString());
        Assert.DoesNotContain('\n', ws2.Cell(2, C2("Lý do vi phạm")).GetString());
        Assert.Equal(XLDataType.DateTime, ws2.Cell(2, C2("Hạn sửa / khiếu nại")).DataType);
    }

    [Fact]
    public void LuoiTrong_NutKhongBam_DuocKhiCoDong()
    {
        var (vm, _) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.Reviewing;                      // không SP nào chờ duyệt
        Assert.False(vm.XuatLuoiCommand.CanExecute(null));
        vm.ShopeeTab = ShopeeProductTab.All;
        Assert.True(vm.XuatLuoiCommand.CanExecute(null));
    }

    [Fact]
    public async Task ChupDongTruocKhiHoiChoLuu_ThayDoiLuoiSauDoKhongDoiFile()
    {
        var (vm, pr) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.All;
        pr.KhiHoiChoLuu = () => vm.ShopeeTab = ShopeeProductTab.Draft;    // như nhịp nền / người dùng đổi lưới trong lúc hộp thoại mở
        await vm.XuatLuoiAsync();
        var (_, ws) = Doc(pr.SavePath!);
        Assert.Equal(5, ws.LastRowUsed()!.RowNumber() - 1);
    }

    [Fact]
    public async Task FileDangMoOExcel_BaoLoiVaoLogVaHopThoai_KhongDoApp_NutMoKhoaLai()
    {
        var (vm, pr) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.All;
        File.WriteAllText(pr.SavePath!, "x");
        using (new FileStream(pr.SavePath!, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await vm.XuatLuoiAsync();
        }
        Assert.Single(pr.Loi);
        Assert.Contains("Xuất Excel lỗi", vm.LogText);
        Assert.False(vm.DangXuatLuoi);
        Assert.True(vm.XuatLuoiCommand.CanExecute(null));
        Assert.DoesNotContain("Đã xuất", vm.LogText);
    }

    [Fact]
    public async Task HuyHopThoai_KhongGhiGiKhongBaoLoi_VaThuMucMacDinhLaThuMucXuatNeuCo()
    {
        var (vm, pr) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.All;
        vm.Settings.ExportDirectory = _dir;
        pr.SavePath = null;
        await vm.XuatLuoiAsync();
        Assert.Empty(pr.Loi);
        Assert.DoesNotContain("Đã xuất", vm.LogText);
        Assert.Equal(_dir, pr.ThuMucGoi);
        vm.Settings.ExportDirectory = Path.Combine(_dir, "khong-co");
        await vm.XuatLuoiAsync();
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), pr.ThuMucGoi);
    }

    [Fact]
    public void TenFileMacDinh_BoKyTuCam_TenSheetToiDa31()
    {
        var ten = LuoiShopeeXlsx.TenFileMacDinh("Shop: A/B*?", "Vi phạm-Tạm khoá", new DateTime(2026, 12, 11, 9, 5, 0));
        Assert.Equal("Shop_ A_B__-Vi phạm-Tạm khoá-20261211-0905.xlsx", ten);
        Assert.Equal(-1, ten.IndexOfAny(Path.GetInvalidFileNameChars()));
        Assert.Equal("shop-tat-ca-20261211-0905.xlsx", LuoiShopeeXlsx.TenFileMacDinh(null, "", new DateTime(2026, 12, 11, 9, 5, 0)));
        Assert.Equal(31, LuoiShopeeXlsx.TenSheet(new string('a', 50)).Length);
        Assert.Equal("SP Shopee", LuoiShopeeXlsx.TenSheet("[]:*?/\\"));
    }

    [Fact]
    public async Task OChuaCongThuc_LaChuThuong_KhongThanhCongThuc()
    {
        var (vm, pr) = Setup(P(Id1, "live", "=1+1") with { Name = "=SUM(A1)" }, P(Id1 + 1, "live", "+5") with { Name = "-3" }, P(Id1 + 2, "live", "@x") with { Name = "@name" });
        vm.ShopeeTab = ShopeeProductTab.All;
        await vm.XuatLuoiAsync();
        var (h, ws) = Doc(pr.SavePath!);
        var cSku = Array.FindIndex(h, x => x.Contains("SKU")) + 1;
        Assert.True(cSku > 0);
        Assert.False(ws.Cell(2, cSku).HasFormula);
        Assert.Equal("=1+1", ws.Cell(2, cSku).GetString());
        Assert.Equal("+5", ws.Cell(3, cSku).GetString());
        Assert.Equal("@x", ws.Cell(4, cSku).GetString());
        Assert.Equal(XLDataType.Text, ws.Cell(2, cSku).DataType);
        Assert.DoesNotContain(Enumerable.Range(1, h.Length), c => ws.Cell(2, c).HasFormula);
    }

    [Fact]
    public async Task XemDaChon_ChiXuatCacDongDaChon()
    {
        var (vm, pr) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.All;
        foreach (var r in vm.ShopeeProducts.Where(r => r.ItemId == Id1 + 1 || r.ItemId == Id1 + 2)) r.IsSelected = true;
        vm.ChiXemDaChon = true;
        Assert.Equal(2, vm.ShopeeProducts.Count);
        await vm.XuatLuoiAsync();
        var (_, ws) = Doc(pr.SavePath!);
        Assert.Equal([Id1 + 1, Id1 + 2], Enumerable.Range(2, ws.LastRowUsed()!.RowNumber() - 1).Select(r => long.Parse(ws.Cell(r, 1).GetString())).ToArray());
    }

    [Fact]
    public void NutKhongBam_KhiDangTaiHoacTaiLoi_BamDuocKhiXongLai()
    {
        var (vm, _) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.All;
        Assert.True(vm.XuatLuoiCommand.CanExecute(null));
        vm.TrangThaiTaiSp = TrangThaiTaiSp.DangTai;
        Assert.False(vm.XuatLuoiCommand.CanExecute(null));
        vm.TrangThaiTaiSp = TrangThaiTaiSp.Loi;
        Assert.False(vm.XuatLuoiCommand.CanExecute(null));
        vm.TrangThaiTaiSp = TrangThaiTaiSp.CoDuLieu;
        Assert.True(vm.XuatLuoiCommand.CanExecute(null));
    }

    [Fact]
    public async Task OQuaDai_CatCon32767KyTu_KhongLamHongCaFile()
    {
        var (vm, pr) = Setup(P(Id1, "live", "A1") with { Name = new string('x', 40_000) }, P(Id1 + 1, "live", "A2") with { Name = new string('x', 32_766) + "😀" });
        vm.ShopeeTab = ShopeeProductTab.All;
        await vm.XuatLuoiAsync();
        Assert.Empty(pr.Loi);
        var (h, ws) = Doc(pr.SavePath!);
        var cTen = Array.FindIndex(h, x => x.Contains("Tên")) + 1;
        Assert.True(cTen > 0);
        Assert.Equal(LuoiShopeeXlsx.ToiDaKyTuO, ws.Cell(2, cTen).GetString().Length);
        Assert.Equal(32_766, ws.Cell(3, cTen).GetString().Length);        // cặp thay thế không bị cắt đôi
    }

    [Fact]
    public async Task TenSheet_KhongCatDoiCapThayThe()
    {
        var s = new string('a', 30) + "😀bb";
        var t = LuoiShopeeXlsx.TenSheet(s);
        Assert.Equal(30, t.Length);
        Assert.DoesNotContain(t, c => char.IsSurrogate(c));
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData("ra.xls", "ra.xlsx")]
    [InlineData("ra", "ra.xlsx")]
    [InlineData("ra.XLSX", "ra.XLSX")]
    [InlineData("ra.csv", "ra.csv.xlsx")]
    public void ChuanHoaDuoi(string vao, string ra) => Assert.Equal(ra, LuoiShopeeXlsx.ChuanHoaDuoiXlsx(vao));

    [Fact]
    public async Task GoDuoiXls_GhiFileXlsx_LogNeuDungDuongDan()
    {
        var (vm, pr) = Setup(Mau());
        vm.ShopeeTab = ShopeeProductTab.All;
        pr.SavePath = Path.Combine(_dir, "gõ.xls");
        await vm.XuatLuoiAsync();
        var dich = Path.Combine(_dir, "gõ.xlsx");
        Assert.True(File.Exists(dich));
        Assert.False(File.Exists(pr.SavePath));
        Assert.Empty(pr.Loi);
        Assert.Contains(dich, vm.LogText);
    }
}
