using Shopee.Upload;
using Shopee.Upload.Services;

namespace Shopee.ProductMan.Tests;

public sealed class AutoUploadDialogViewModelTests : IDisposable
{
    private readonly string _dir;
    private readonly string _workbook;

    public AutoUploadDialogViewModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "shopee-auto-upload-vm-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        _workbook = Path.Combine(_dir, "source.xlsx");
        File.WriteAllText(_workbook, "placeholder");
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public async Task MacDinhChonHet_VaAutoUncheckShopDaExportXlsx()
    {
        string? savedCat = null;
        var vm = new AutoUploadDialogViewModel(
            accountId: 7,
            accountEmail: "acc@test.vn",
            shops:
            [
                ("s1", "Shop A", "Shop A", "shop_a", null, 1001L, null, null, false),
                ("s2", "Shop B", "Shop B", "shop_b", null, 1002L, null, null, true),
                ("s3", "Shop C", "Shop C", "shop_c", null, 1003L, null, null, false),
            ],
            initialWorkbookPath: _workbook,
            initialSingleSheetMode: false,
            initialSharedSheet: "",
            initialFromRow: "2",
            initialToRow: "100",
            initialDropOutOfStock: true,
            initialCategory: "Phụ Kiện Thời Trang",
            prerequisiteError: null,
            listSheets: (_, _) => Task.FromResult<IReadOnlyList<string>>(["Shop A", "Shop B", "Shop C"]),
            pickWorkbook: _ => null,
            onSaveCategory: c => savedCat = c);

        await vm.LoadSheetsAsync();

        Assert.Equal(3, vm.TotalShopCount);
        Assert.Equal(2, vm.SelectedCount);
        Assert.Equal(1, vm.ExportedCount);
        Assert.True(vm.FilteredShops[0].IsSelected);
        Assert.False(vm.FilteredShops[1].IsSelected);
        Assert.True(vm.FilteredShops[2].IsSelected);
        Assert.Equal("Phụ Kiện Thời Trang", vm.SelectedCategory);
        Assert.True(vm.CanStart);

        var plan = vm.BuildPlan();
        Assert.NotNull(plan);
        Assert.Equal(7, plan!.AccountId);
        Assert.Equal(_workbook, plan.WorkbookPath);
        Assert.Equal("Phụ Kiện Thời Trang", plan.CategoryName);
        Assert.Equal("Phụ Kiện Thời Trang", savedCat);
        Assert.Equal(2, plan.FromRow);
        Assert.Equal(100, plan.ToRow);
        Assert.Equal(["s1", "s3"], plan.Shops.Select(s => s.AccountFormId).ToArray());
        Assert.Equal(["Shop A", "Shop C"], plan.Shops.Select(s => s.Sheet).ToArray());
    }

    [Fact]
    public async Task NutChonHet_VaBoChonDaExport_HoatDongDung()
    {
        var vm = new AutoUploadDialogViewModel(
            accountId: 1,
            accountEmail: "a@b.vn",
            shops:
            [
                ("s1", "Shop 1", "Shop 1", null, null, null, null, null, true),
                ("s2", "Shop 2", "Shop 2", null, null, null, null, null, false),
            ],
            initialWorkbookPath: _workbook,
            initialSingleSheetMode: true,
            initialSharedSheet: "Sheet1",
            initialFromRow: "",
            initialToRow: "",
            initialDropOutOfStock: true,
            initialCategory: null,
            prerequisiteError: null,
            listSheets: (_, _) => Task.FromResult<IReadOnlyList<string>>(["Sheet1"]),
            pickWorkbook: _ => null);

        await vm.LoadSheetsAsync();
        Assert.Equal(1, vm.SelectedCount);

        vm.SelectAllShopsCommand.Execute(null);
        Assert.Equal(2, vm.SelectedCount);

        vm.UncheckExportedShopsCommand.Execute(null);
        Assert.Equal(1, vm.SelectedCount);
        Assert.False(vm.FilteredShops[0].IsSelected);
        Assert.True(vm.FilteredShops[1].IsSelected);

        vm.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount);
        Assert.False(vm.CanStart);
        Assert.Null(vm.BuildPlan());
    }

    [Fact]
    public async Task Sheet_TimThayThiChon_KhongThayThiDeTrongVaBao()
    {
        var vm = new AutoUploadDialogViewModel(
            accountId: 3,
            accountEmail: "a@b.vn",
            shops:
            [
                ("s1", "Shop A", "Shop A", "shop_a", null, null, null, null, false),
                ("s2", "Shop Lạ", "Shop Lạ", "shop_la", null, null, null, null, false),
            ],
            initialWorkbookPath: _workbook,
            initialSingleSheetMode: false,
            initialSharedSheet: "",
            initialFromRow: "",
            initialToRow: "",
            initialDropOutOfStock: true,
            initialCategory: null,
            prerequisiteError: null,
            listSheets: (_, _) => Task.FromResult<IReadOnlyList<string>>(["Shop A", "Khác"]),
            pickWorkbook: _ => null);

        await vm.LoadSheetsAsync();

        Assert.Equal(["Shop A", "Khác"], vm.SheetNames);
        vm.SelectedShop = vm.FilteredShops.Single(s => s.AccountFormId == "s1");
        Assert.Equal("Shop A", vm.SelectedShopSheet);
        Assert.Equal("", vm.SelectedShopSheetHint);
        Assert.False(vm.IsSelectedShopSheetMissing);

        vm.SelectedShop = vm.FilteredShops.Single(s => s.AccountFormId == "s2");
        Assert.Equal("", vm.SelectedShopSheet);
        Assert.Contains("cần chọn sheet", vm.SelectedShopSheetHint, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.IsSelectedShopSheetMissing);
        Assert.Equal("Cần chọn sheet", vm.SelectedShop.SheetStatusText);

        vm.SelectedShopSheet = "Khác";
        Assert.Equal("Khác", vm.SelectedShop.MatchedSheet);
        Assert.False(vm.IsSelectedShopSheetMissing);
        var plan = vm.BuildPlan();
        Assert.Equal("Khác", plan!.Shops.Single(s => s.AccountFormId == "s2").Sheet);
    }

    [Fact]
    public async Task SheetChung_KhongCoTrongFile_DeTrongVaBaoCanChon()
    {
        var vm = new AutoUploadDialogViewModel(
            accountId: 4,
            accountEmail: "a@b.vn",
            shops: [("s1", "Shop A", "Shop A", null, null, null, null, null, false)],
            initialWorkbookPath: _workbook,
            initialSingleSheetMode: true,
            initialSharedSheet: "Sheet Không Có",
            initialFromRow: "",
            initialToRow: "",
            initialDropOutOfStock: true,
            initialCategory: null,
            prerequisiteError: null,
            listSheets: (_, _) => Task.FromResult<IReadOnlyList<string>>(["Shop A"]),
            pickWorkbook: _ => null);

        await vm.LoadSheetsAsync();

        Assert.Equal("", vm.SharedSheet);
        Assert.Equal("Cần chọn sheet.", vm.MatchSummary);
        Assert.Equal("Cần chọn sheet.", vm.ValidationMessage);
        Assert.False(vm.CanStart);
    }

    [Fact]
    public void DanhMucCap1_Co27MucHoTro_VaKhongCoMucKhongHoTro()
    {
        Assert.Equal(27, ShopeeUploadCategories.All.Count);
        Assert.Contains("Thời Trang Nữ", ShopeeUploadCategories.All);
        Assert.Contains("Phụ tùng & Phụ kiện xe cơ giới", ShopeeUploadCategories.All);
        Assert.DoesNotContain("Ô tô", ShopeeUploadCategories.All);
        Assert.DoesNotContain("Mô tô, xe máy", ShopeeUploadCategories.All);
        Assert.DoesNotContain("Voucher & Dịch vụ", ShopeeUploadCategories.All);
        Assert.DoesNotContain("Deal Gần bạn", ShopeeUploadCategories.All);
    }

    [Fact]
    public void CotTienDo_DangThiQuay_XongThiDauV_LoiThiKhongDau()
    {
        var vm = TaoVm();
        Assert.False(vm.NhanTinTienDo("[1/2] Shop A: Đang mở shop..."));

        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.DangShop("Shop A")));
        Assert.True(vm.FilteredShops[0].DangUpload);
        Assert.False(vm.FilteredShops[0].DaUploadXong);
        Assert.False(vm.FilteredShops[1].DangUpload);

        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.XongShop(true, "Shop A", "shop_a")));
        Assert.False(vm.FilteredShops[0].DangUpload);
        Assert.True(vm.FilteredShops[0].DaUploadXong);

        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.DangShop("shop_b")));
        Assert.True(vm.FilteredShops[1].DangUpload);
        Assert.False(vm.FilteredShops[0].DangUpload);
        Assert.True(vm.FilteredShops[0].DaUploadXong);

        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.XongShop(false, "không khớp", "shop_b")));
        Assert.False(vm.FilteredShops[1].DangUpload);
        Assert.False(vm.FilteredShops[1].DaUploadXong);
        Assert.True(vm.FilteredShops[0].DaUploadXong);

        vm.XoaTienDoUpload();
        Assert.False(vm.FilteredShops[0].DaUploadXong);
    }

    [Fact]
    public void CotTienDo_NhieuTienTrinh_HaiShopCungQuay_XongTungShopKhongXoaShopKia()
    {
        var vm = TaoVm();
        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.DangShop("Shop A", "shop_a")));
        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.DangShop("Shop B", "shop_b")));

        Assert.True(vm.FilteredShops[0].DangUpload);
        Assert.True(vm.FilteredShops[1].DangUpload);

        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.XongShop(true, "Shop A", "shop_a")));
        Assert.False(vm.FilteredShops[0].DangUpload);
        Assert.True(vm.FilteredShops[0].DaUploadXong);
        Assert.True(vm.FilteredShops[1].DangUpload);
        Assert.False(vm.FilteredShops[1].DaUploadXong);

        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.XongShop(false, "Shop B", "shop_b")));
        Assert.False(vm.FilteredShops[1].DangUpload);
        Assert.False(vm.FilteredShops[1].DaUploadXong);
        Assert.True(vm.FilteredShops[0].DaUploadXong);
    }

    [Fact]
    public void CotTienDo_TenPmKhacPicker_KhopTheoAccountFormIdVaShopeeShopId_KhongDanhDauNhamShopDangQuay()
    {
        var vm = TaoVm();
        // Shop A đang chạy
        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.DangShop("Shop A", "shop_a", "s1")));
        Assert.True(vm.FilteredShops[0].DangUpload);

        // Tin hoàn tất của một shop lạ không khớp (khi có 2 shop đang được chọn): KHÔNG được đánh dấu nhầm sang Shop A đang quay!
        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.XongShop(true, "Shop Không Khớp", "la_login")));
        Assert.True(vm.FilteredShops[0].DangUpload);
        Assert.False(vm.FilteredShops[0].DaUploadXong);

        // Shop B khớp qua AccountFormId ("s2") và ShopeeShopId ("1002") dù tên picker hoàn toàn khác tên PM
        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.DangShop("Tên Picker Đã Đổi", "", "s2")));
        Assert.True(vm.FilteredShops[1].DangUpload);
        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.XongShop(true, "Tên Picker Đã Đổi", "1002")));
        Assert.False(vm.FilteredShops[1].DangUpload);
        Assert.True(vm.FilteredShops[1].DaUploadXong);

        // Shop A lúc này mới thật sự xong
        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.XongShop(true, "Tên Lạ Của A", "", "s1")));
        Assert.False(vm.FilteredShops[0].DangUpload);
        Assert.True(vm.FilteredShops[0].DaUploadXong);
    }

    [Fact]
    public async Task TonKhoMoiPhanLoai_MacDinh3369_SaiThiKhongChay()
    {
        var vm = await TaoVmHopLe();
        Assert.Equal("3369", vm.StockPerVariationText);
        Assert.True(vm.CanStart);
        Assert.Equal(3369, vm.BuildPlan()!.StockPerVariation);

        vm.StockPerVariationText = "120";
        Assert.True(vm.CanStart);
        Assert.Equal(120, vm.BuildPlan()!.StockPerVariation);

        vm.StockPerVariationText = "";
        Assert.False(vm.CanStart);
        Assert.Equal("Tồn kho mỗi phân loại: chưa nhập.", vm.ValidationMessage);
        Assert.Null(vm.BuildPlan());

        vm.StockPerVariationText = "abc";
        Assert.False(vm.CanStart);
        Assert.Equal("Tồn kho mỗi phân loại: 'abc' không phải số nguyên.", vm.ValidationMessage);
        Assert.Null(vm.BuildPlan());

        vm.StockPerVariationText = "-1";
        Assert.False(vm.CanStart);
        Assert.Equal("Tồn kho mỗi phân loại phải trong 0–999.999.", vm.ValidationMessage);
        Assert.Null(vm.BuildPlan());

        vm.StockPerVariationText = "1000000";
        Assert.False(vm.CanStart);
        Assert.Contains("Tồn kho", vm.ValidationMessage);
        Assert.Null(vm.BuildPlan());

        vm.StockPerVariationText = "3.369";
        Assert.False(vm.CanStart);
        Assert.Equal("Tồn kho mỗi phân loại: '3.369' không phải số nguyên.", vm.ValidationMessage);
        Assert.Null(vm.BuildPlan());

        vm.StockPerVariationText = "0";
        Assert.True(vm.CanStart);
        Assert.Equal(0, vm.BuildPlan()!.StockPerVariation);
    }

    [Fact]
    public void ChepODaChonTu_GiuTonKho()
    {
        var cu = TaoVm();
        cu.StockPerVariationText = "120";
        var moi = TaoVm();
        Assert.Equal("3369", moi.StockPerVariationText);
        moi.ChepODaChonTu(cu);
        Assert.Equal("120", moi.StockPerVariationText);
    }

    [Fact]
    public async Task DangDocSheetBatDongBo_CanStartFalse_XongMoiTrue()
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new AutoUploadDialogViewModel(
            accountId: 7,
            accountEmail: "acc@test.vn",
            shops: [("s1", "Shop A", "Shop A", "shop_a", null, 1001L, null, null, false)],
            initialWorkbookPath: _workbook,
            initialSingleSheetMode: false,
            initialSharedSheet: "",
            initialFromRow: "",
            initialToRow: "",
            initialDropOutOfStock: false,
            initialCategory: "Thời Trang Nữ",
            prerequisiteError: null,
            listSheets: (_, _) => tcs.Task,
            pickWorkbook: _ => null);

        Assert.True(vm.IsLoadingSheets);
        Assert.False(vm.CanStart);
        Assert.Contains("Đang đọc", vm.ValidationMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(vm.BuildPlan());

        tcs.SetResult(["Shop A"]);
        await Task.Yield();
        for (var i = 0; i < 20 && vm.IsLoadingSheets; i++) await Task.Delay(10);

        Assert.False(vm.IsLoadingSheets);
        Assert.True(vm.CanStart, vm.ValidationMessage);
        Assert.NotNull(vm.BuildPlan());
    }

    [Fact]
    public async Task LoiDocSheet_HoacKhongCoSheet_CanStartFalse_KeCaCheDoMotSheetChung()
    {
        var vmLoi = new AutoUploadDialogViewModel(
            accountId: 7,
            accountEmail: "acc@test.vn",
            shops: [("s1", "Shop A", "Shop A", "shop_a", null, 1001L, null, null, false)],
            initialWorkbookPath: _workbook,
            initialSingleSheetMode: true,
            initialSharedSheet: "Sheet1",
            initialFromRow: "",
            initialToRow: "",
            initialDropOutOfStock: false,
            initialCategory: "Thời Trang Nữ",
            prerequisiteError: null,
            listSheets: (_, _) => Task.FromException<IReadOnlyList<string>>(new IOException("file bị khoá")),
            pickWorkbook: _ => null);
        await vmLoi.LoadSheetsAsync();

        Assert.False(vmLoi.IsLoadingSheets);
        Assert.False(vmLoi.CanStart);
        Assert.Contains("Không đọc được sheet", vmLoi.ValidationMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(vmLoi.BuildPlan());

        var vmRong = new AutoUploadDialogViewModel(
            accountId: 7,
            accountEmail: "acc@test.vn",
            shops: [("s1", "Shop A", "Shop A", "shop_a", null, 1001L, null, null, false)],
            initialWorkbookPath: _workbook,
            initialSingleSheetMode: true,
            initialSharedSheet: "Sheet1",
            initialFromRow: "",
            initialToRow: "",
            initialDropOutOfStock: false,
            initialCategory: "Thời Trang Nữ",
            prerequisiteError: null,
            listSheets: (_, _) => Task.FromResult<IReadOnlyList<string>>([]),
            pickWorkbook: _ => null);
        await vmRong.LoadSheetsAsync();

        Assert.False(vmRong.IsLoadingSheets);
        Assert.False(vmRong.CanStart);
        Assert.Contains("không có sheet", vmRong.ValidationMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(vmRong.BuildPlan());
    }

    [Fact]
    public async Task XoaTrangSheetChonTay_BuildPlanKhongFallbackSavedSheet_VaDatSheetClearedByUser()
    {
        var vm = new AutoUploadDialogViewModel(
            accountId: 7,
            accountEmail: "acc@test.vn",
            shops:
            [
                ("s1", "Shop A", "Shop A", "shop_a", null, 1001L, null, "Shop A", false),
                ("s2", "Shop B", "Shop B", "shop_b", null, 1002L, null, "Shop B", false),
            ],
            initialWorkbookPath: _workbook,
            initialSingleSheetMode: false,
            initialSharedSheet: "",
            initialFromRow: "",
            initialToRow: "",
            initialDropOutOfStock: false,
            initialCategory: "Thời Trang Nữ",
            prerequisiteError: null,
            listSheets: (_, _) => Task.FromResult<IReadOnlyList<string>>(["Shop A", "Shop B"]),
            pickWorkbook: _ => null);
        await vm.LoadSheetsAsync();

        vm.SelectedShop = vm.FilteredShops.Single(s => s.AccountFormId == "s1");
        vm.SelectedShopSheet = "";

        Assert.True(vm.CanStart, vm.ValidationMessage);
        var plan = vm.BuildPlan()!;
        var targetA = plan.Shops.Single(s => s.AccountFormId == "s1");
        var targetB = plan.Shops.Single(s => s.AccountFormId == "s2");
        Assert.Null(targetA.Sheet);
        Assert.True(targetA.SheetClearedByUser);
        Assert.Equal("Shop B", targetB.Sheet);
        Assert.False(targetB.SheetClearedByUser);
    }

    [Fact]
    public void XongShop_CoTomTatLoi_RoundTripKhongLechCot_VaChepTrangThai()
    {
        var tinDangBan = AutoUploadTienDoTin.DangShop("Shop\u0001A", "shop\r\na", "id\u00011");
        Assert.True(AutoUploadTienDoTin.Doc(tinDangBan, out var dangD, out _, out var tenD, out var loginD, out var idD, out _));
        Assert.True(dangD);
        Assert.Equal("Shop A", tenD);
        Assert.Equal("shop a", loginD);
        Assert.Equal("id 1", idD);

        var tinKhongId = AutoUploadTienDoTin.XongShop(false, "Shop B", "shop_b", null, "403\r\nforbidden\u0001x");
        Assert.True(AutoUploadTienDoTin.Doc(tinKhongId, out var dang, out var ok, out var ten, out var login, out var idForm, out var tomTat));
        Assert.False(dang);
        Assert.False(ok);
        Assert.Equal("Shop B", ten);
        Assert.Equal("shop_b", login);
        Assert.Equal("", idForm);
        Assert.Equal("403 forbidden x", tomTat);

        var vm = TaoVm();
        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.DangShop("Shop B", "shop_b", "s2")));
        Assert.True(vm.NhanTinTienDo(tinKhongId));
        Assert.False(vm.FilteredShops[1].DangUpload);
        Assert.False(vm.FilteredShops[1].DaUploadXong);
        Assert.True(vm.FilteredShops[1].UploadBiLoi);
        Assert.Equal("403 forbidden x", vm.FilteredShops[1].TomTatUpload);

        var moi = TaoVm();
        moi.ChepODaChonTu(vm);
        Assert.True(moi.FilteredShops[1].UploadBiLoi);
        Assert.Equal("403 forbidden x", moi.FilteredShops[1].TomTatUpload);

        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.XongShop(true, "Shop B", "shop_b", "s2", "thử lại: ok")));
        Assert.True(vm.FilteredShops[1].DaUploadXong);
        Assert.False(vm.FilteredShops[1].UploadBiLoi);
        Assert.Equal("", vm.FilteredShops[1].TomTatUpload);

        Assert.True(vm.NhanTinTienDo(AutoUploadTienDoTin.XongShop(false, "Shop B", "shop_b", "s2", "")));
        Assert.True(vm.FilteredShops[1].UploadBiLoi);
        Assert.Equal("Upload lỗi", vm.FilteredShops[1].TomTatUpload);

        vm.XoaTienDoUpload();
        Assert.False(vm.FilteredShops[1].UploadBiLoi);
        Assert.Equal("", vm.FilteredShops[1].TomTatUpload);
    }

    private async Task<AutoUploadDialogViewModel> TaoVmHopLe()
    {
        var vm = new AutoUploadDialogViewModel(
            accountId: 7,
            accountEmail: "acc@test.vn",
            shops: [("s1", "Shop A", "Shop A", "shop_a", null, 1001L, null, null, false)],
            initialWorkbookPath: _workbook,
            initialSingleSheetMode: true,
            initialSharedSheet: "Sheet1",
            initialFromRow: "",
            initialToRow: "",
            initialDropOutOfStock: false,
            initialCategory: "Thời Trang Nữ",
            prerequisiteError: null,
            listSheets: (_, _) => Task.FromResult<IReadOnlyList<string>>(["Sheet1"]),
            pickWorkbook: _ => null);
        await vm.LoadSheetsAsync();
        return vm;
    }

    private AutoUploadDialogViewModel TaoVm() => new(
        accountId: 7,
        accountEmail: "acc@test.vn",
        shops:
        [
            ("s1", "Shop A", "Shop A", "shop_a", null, 1001L, null, null, false),
            ("s2", "Shop B", "Shop B", "shop_b", null, 1002L, null, null, false),
        ],
        initialWorkbookPath: "",
        initialSingleSheetMode: false,
        initialSharedSheet: "",
        initialFromRow: "2",
        initialToRow: "",
        initialDropOutOfStock: false,
        initialCategory: "Thời Trang Nữ",
        prerequisiteError: null,
        listSheets: (_, _) => Task.FromResult<IReadOnlyList<string>>([]),
        pickWorkbook: _ => null);
}
