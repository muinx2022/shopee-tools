using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Forms;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Tab «Upload nhiều shop»: nhớ màn, tài khoản mặc định, bỏ tick shop đã export, chạy / dừng qua <see cref="IAutoProductMan"/>.</summary>
[Collection("ProductManWpf")]
public sealed class MainViewModelUploadNhieuShopTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pm-upload-nhieu-" + Guid.NewGuid().ToString("N"));

    public MainViewModelUploadNhieuShopTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* thư mục tạm */ }
    }

    [Fact]
    public void NhoMan_MultiUpload_MoLaiDungMan_KhongHienThanhXuat()
    {
        var ui = new UploadUiState(Path.Combine(_dir, "ui.json"));
        var vm = TaoVm(ui);
        Assert.NotEqual(AppScreen.MultiUpload, vm.Screen);
        vm.IsMultiUploadScreen = true;
        Assert.Equal(AppScreen.MultiUpload, vm.Screen);
        Assert.False(vm.ShowExportPanel);
        Assert.False(vm.IsConfigScreen);
        vm.IsMultiUploadScreen = false;
        Assert.Equal(AppScreen.MultiUpload, vm.Screen);

        var lai = TaoVm(ui);
        Assert.Equal(AppScreen.MultiUpload, lai.Screen);
        Assert.True(lai.IsMultiUploadScreen);
        Assert.False(lai.ShowExportPanel);

        lai.IsConfigScreen = true;
        Assert.False(lai.IsMultiUploadScreen);
        Assert.True(lai.ShowExportPanel);
    }

    [Fact]
    public void MacDinh_SubaccountDangChon_KhongThiSubDau_NguoiChonThiKhongBiDe()
    {
        var pm = new FakePm();
        var vao = pm.Them("vao@x.com", PmLoginType.VaoThang);
        var a = pm.Them("a@x.com", PmLoginType.Subaccount);
        var b = pm.Them("b@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(a, "shop.a", "Shop A", null);
        pm.AddManualShop(a, "shop.a2", "Shop A2", null);
        var vm = TaoVm(pm: pm);

        Assert.Equal(vao, vm.SelectedPmAccount!.Id);
        var optA = vm.UploadNhieuShopAccounts.Single(x => x.Id == a);
        Assert.Same(optA, vm.SelectedUploadNhieuShopAccount);
        Assert.Equal("a@x.com · Subaccount · 2 shop", optA.Display);
        Assert.NotNull(vm.UploadNhieuShopForm);
        Assert.Equal("", vm.UploadNhieuShopChan);

        vm.SelectedPmAccount = vm.FilteredPmAccounts.Single(x => x.Id == b);
        Assert.Equal(b, vm.SelectedUploadNhieuShopAccount!.Id);

        vm.SelectedUploadNhieuShopAccount = vm.UploadNhieuShopAccounts.Single(x => x.Id == a);
        vm.SelectedPmAccount = vm.FilteredPmAccounts.Single(x => x.Id == vao);
        Assert.Equal(a, vm.SelectedUploadNhieuShopAccount!.Id);
        Assert.NotNull(vm.UploadNhieuShopForm);
    }

    [Fact]
    public void ChiVaoThang_DeTrong_ChonThiHienCauChan_KhongGoiChay()
    {
        var pm = new FakePm();
        var vao = pm.Them("vao@x.com", PmLoginType.VaoThang);
        var mo = new MoGia();
        var vm = TaoVm(pm: pm, mo: mo);

        Assert.Null(vm.SelectedUploadNhieuShopAccount);
        Assert.Equal("", vm.UploadNhieuShopChan);
        Assert.Null(vm.UploadNhieuShopForm);

        vm.SelectedUploadNhieuShopAccount = vm.UploadNhieuShopAccounts.Single(x => x.Id == vao);
        Assert.Equal(MainViewModel.CauChanUploadVaoThang, vm.UploadNhieuShopChan);
        Assert.Null(vm.UploadNhieuShopForm);
        Assert.False(vm.ChayUploadNhieuShopCommand.CanExecute(null));
        vm.ChayUploadNhieuShopCommand.Execute(null);
        Assert.Empty(mo.Plans);
    }

    [Fact]
    public async Task Subaccount_BoTickDaExport_ChayDungShop_KhongGhiDeSettings_HostTuChoiThiHienCau()
    {
        var (vm, mo, ui, wbGoc, wbKhac) = ChuanBi();
        var form = vm.UploadNhieuShopForm!;
        var daXuat = form.FilteredShops.Single(s => s.PmShopLogin == "shop.b");
        var con = form.FilteredShops.Single(s => s.PmShopLogin == "shop.a");
        Assert.False(daXuat.IsSelected);
        Assert.True(con.IsSelected);
        Assert.True(vm.ChayUploadNhieuShopCommand.CanExecute(null));

        form.WorkbookPath = wbKhac;
        form.SelectedCategory = "Sắc Đẹp";
        await form.LoadSheetsAsync();
        Assert.Equal(wbGoc, vm.Settings.SharedWorkbookPath);

        string? giua = null;
        mo.SauTienDo = () => giua = vm.UploadNhieuShopTrangThai;
        await vm.ChayUploadNhieuShopCommand.ExecuteAsync(null);

        var plan = Assert.Single(mo.Plans);
        Assert.Equal(vm.SelectedUploadNhieuShopAccount!.Id, plan.AccountId);
        Assert.Equal(con.AccountFormId, Assert.Single(plan.Shops).AccountFormId);
        Assert.Equal(wbKhac, plan.WorkbookPath);
        Assert.Equal("Sắc Đẹp", plan.CategoryName);
        Assert.Equal("Sắc Đẹp", ui.LoadAutoUploadCategory());
        Assert.Equal("đang ghép", giua);
        Assert.Equal("xong lượt", vm.UploadNhieuShopTrangThai);
        Assert.Equal(wbGoc, vm.Settings.SharedWorkbookPath);

        mo.KetQua = new AutoRunResult(false, "Hệ thống chỉ chạy một lượt một lúc.");
        await vm.ChayUploadNhieuShopCommand.ExecuteAsync(null);
        Assert.Contains("một lượt một lúc", vm.UploadNhieuShopTrangThai);
        Assert.Equal(2, mo.Plans.Count);
    }

    [Fact]
    public async Task SoTienTrinh_DocTuNho_GhiNhoVaTruyenXuongHost_SaiThiChan()
    {
        var (vm, mo, _, _, _) = ChuanBi();
        Assert.Equal("1", vm.UploadNhieuShopSoTienTrinhText);

        vm.UploadNhieuShopSoTienTrinhText = "0";
        await vm.ChayUploadNhieuShopCommand.ExecuteAsync(null);
        Assert.Empty(mo.Plans);
        Assert.Contains("Số tiến trình", vm.UploadNhieuShopTrangThai);

        vm.UploadNhieuShopSoTienTrinhText = "9";
        await vm.ChayUploadNhieuShopCommand.ExecuteAsync(null);
        Assert.Empty(mo.Plans);

        vm.UploadNhieuShopSoTienTrinhText = "3";
        await vm.ChayUploadNhieuShopCommand.ExecuteAsync(null);
        Assert.Single(mo.Plans);
        Assert.Equal([3], mo.SoTienTrinhDaGoi);
        Assert.Equal(3, mo.NhoSoTienTrinh);
    }

    [Fact]
    public async Task DangChay_KhoaCombo_DungHuyVaDongListShop()
    {
        var (vm, mo, _, _, _) = ChuanBi();
        mo.Cho = new TaskCompletionSource<AutoRunResult>();
        var form = vm.UploadNhieuShopForm;
        var khoa = vm.SelectedUploadNhieuShopAccount;

        var chay = vm.ChayUploadNhieuShopCommand.ExecuteAsync(null);
        Assert.True(vm.UploadNhieuShopDangChay);
        Assert.False(vm.ChayUploadNhieuShopCommand.CanExecute(null));
        Assert.False(vm.CoTheDoiTaiKhoanUploadNhieuShop);

        vm.SelectedUploadNhieuShopAccount = vm.UploadNhieuShopAccounts.First(a => a.Id != khoa!.Id);
        Assert.Same(khoa, vm.SelectedUploadNhieuShopAccount);
        Assert.Same(form, vm.UploadNhieuShopForm);

        Assert.True(vm.DungUploadNhieuShopCommand.CanExecute(null));
        vm.DungUploadNhieuShopCommand.Execute(null);
        Assert.Equal(1, mo.Dong);
        Assert.True(mo.Token.IsCancellationRequested);

        mo.Cho.TrySetCanceled();
        await chay;
        Assert.Equal("Đã dừng.", vm.UploadNhieuShopTrangThai);
        Assert.False(vm.UploadNhieuShopDangChay);
    }

    [Fact]
    public void HostDangChay_TatNutChayVaKhoaForm_DungChiBatKhiDangChay()
    {
        var (vm, mo, _, _, _) = ChuanBi();
        Assert.False(vm.DungUploadNhieuShopCommand.CanExecute(null));
        Assert.True(vm.CoTheDoiTaiKhoanUploadNhieuShop);

        mo.Dang = true;
        mo.Phat();
        Assert.False(vm.ChayUploadNhieuShopCommand.CanExecute(null));
        Assert.False(vm.CoTheDoiTaiKhoanUploadNhieuShop);
        vm.ChayUploadNhieuShopCommand.Execute(null);
        Assert.Empty(mo.Plans);
        Assert.True(vm.DungUploadNhieuShopCommand.CanExecute(null));
        vm.DungUploadNhieuShopCommand.Execute(null);
        Assert.Equal(1, mo.Dong);

        mo.Dang = false;
        mo.Phat();
        Assert.False(vm.DungUploadNhieuShopCommand.CanExecute(null));
        Assert.True(vm.CoTheDoiTaiKhoanUploadNhieuShop);
    }

    [Fact]
    public async Task SauLuot_BoTickShopVuaExport_GiuFile_VaoLaiKhongMat_HetCauThieuAnh()
    {
        var (vm, mo, _, wbGoc, wbKhac) = ChuanBi();
        var form = vm.UploadNhieuShopForm!;
        form.WorkbookPath = wbKhac;
        form.FromRowText = "4";
        form.ToRowText = "12";
        form.DropOutOfStock = false;
        form.SelectedCategory = "Sắc Đẹp";
        var a = form.FilteredShops.Single(s => s.PmShopLogin == "shop.a");
        var b = form.FilteredShops.Single(s => s.PmShopLogin == "shop.b");
        b.IsSelected = true;
        Assert.True(a.IsSelected);
        Assert.False(a.IsExcelExported);

        mo.SauTienDo = () => vm.MarkShopExcelExported(vm.Accounts.Single(x => x.PmShopLogin == "shop.a"), true);
        await vm.ChayUploadNhieuShopCommand.ExecuteAsync(null);

        Assert.Same(form, vm.UploadNhieuShopForm);
        Assert.False(a.IsSelected);
        Assert.True(a.IsExcelExported);
        Assert.Equal("Đã export xlsx", a.ExportedBadgeText);
        Assert.True(b.IsSelected);
        Assert.True(b.IsExcelExported);
        Assert.Equal(wbKhac, form.WorkbookPath);
        Assert.Equal("4", form.FromRowText);
        Assert.Equal("12", form.ToRowText);
        Assert.False(form.DropOutOfStock);
        Assert.Equal("Sắc Đẹp", form.SelectedCategory);
        Assert.Equal(wbGoc, vm.Settings.SharedWorkbookPath);

        vm.IsAccountsScreen = true;
        vm.IsMultiUploadScreen = true;
        Assert.Same(form, vm.UploadNhieuShopForm);
        Assert.Equal(wbKhac, form.WorkbookPath);
        Assert.False(a.IsSelected);
        Assert.True(b.IsSelected);
        Assert.Equal("4", form.FromRowText);
        Assert.Equal("Sắc Đẹp", form.SelectedCategory);

        vm.Settings.SizeChartImagePath = "";
        vm.IsAccountsScreen = true;
        vm.IsMultiUploadScreen = true;
        Assert.Contains("Ảnh bảng size", form.ValidationMessage);

        vm.Settings.SizeChartImagePath = Path.Combine(_dir, "size.jpg");
        vm.IsAccountsScreen = true;
        vm.IsMultiUploadScreen = true;
        Assert.DoesNotContain("Ảnh bảng size", form.ValidationMessage);
    }

    [Fact]
    public void SoShopDoi_ChepOVaTick_DoiTaiKhoanDungFormMoi()
    {
        var wbGoc = Path.Combine(_dir, "doi-goc.xlsx");
        var wbKhac = Path.Combine(_dir, "doi-khac.xlsx");
        File.WriteAllText(wbGoc, "x");
        File.WriteAllText(wbKhac, "x");
        var size = Path.Combine(_dir, "doi-size.jpg");
        File.WriteAllText(size, "x");
        var store = new SellerAccountStore(Path.Combine(_dir, "doi-seller.json"), Path.Combine(_dir, "doi-profiles"));
        Assert.True(store.Save(new SellerAccountsData
        {
            Settings = new SellerUploadSettings
            {
                ExportDirectory = Path.Combine(_dir, "xuat"),
                SizeChartImagePath = size,
                SharedWorkbookPath = wbGoc,
                SharedSheetMode = SharedSheetMode.SingleSheet,
                SharedSheet = "Chung",
            },
        }, browserChecks: false).Saved);
        var pm = new FakePm();
        var a = pm.Them("a@x.com", PmLoginType.Subaccount);
        var b = pm.Them("b@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(a, "shop.a", "Shop A", null);
        pm.AddManualShop(a, "shop.b", "Shop B", null);
        pm.AddManualShop(b, "shop.c", "Shop C", null);
        var export = new MainViewModelExportTests.FakeExport();
        export.Sheets[wbGoc] = ["Chung"];
        export.Sheets[wbKhac] = ["Chung"];
        var vm = TaoVm(export: export, pm: pm, store: store);
        vm.SelectedUploadNhieuShopAccount = vm.UploadNhieuShopAccounts.Single(x => x.Id == a);
        var form = vm.UploadNhieuShopForm!;
        form.WorkbookPath = wbKhac;
        form.FromRowText = "8";
        form.ToRowText = "20";
        form.IsSingleSheetMode = false;
        form.DropOutOfStock = false;
        form.SelectedCategory = "Sắc Đẹp";
        form.StockPerVariationText = "120";
        form.FilteredShops.Single(s => s.PmShopLogin == "shop.a").IsSelected = false;

        pm.AddManualShop(a, "shop.moi", "Shop Moi", null);
        typeof(MainViewModel).GetMethod("LamMoiDanhSachUploadNhieuShop", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(vm, null);

        var moi = vm.UploadNhieuShopForm!;
        Assert.NotSame(form, moi);
        Assert.Equal(3, moi.TotalShopCount);
        Assert.Equal(wbKhac, moi.WorkbookPath);
        Assert.Equal("8", moi.FromRowText);
        Assert.Equal("20", moi.ToRowText);
        Assert.False(moi.IsSingleSheetMode);
        Assert.False(moi.DropOutOfStock);
        Assert.Equal("Sắc Đẹp", moi.SelectedCategory);
        Assert.Equal("120", moi.StockPerVariationText);
        Assert.False(moi.FilteredShops.Single(s => s.PmShopLogin == "shop.a").IsSelected);
        Assert.True(moi.FilteredShops.Single(s => s.PmShopLogin == "shop.b").IsSelected);
        var shopMoi = moi.FilteredShops.Single(s => s.PmShopLogin == "shop.moi");
        Assert.False(shopMoi.IsExcelExported);
        Assert.True(shopMoi.IsSelected);

        vm.DropOutOfStock = true;
        vm.SelectedUploadNhieuShopAccount = vm.UploadNhieuShopAccounts.Single(x => x.Id == b);
        var formB = vm.UploadNhieuShopForm!;
        Assert.NotSame(moi, formB);
        Assert.Equal(b, formB.AccountId);
        Assert.Equal(wbGoc, formB.WorkbookPath);
        Assert.True(formB.IsSingleSheetMode);
        Assert.True(formB.DropOutOfStock);
        Assert.Equal("120", formB.StockPerVariationText);
    }

    [Fact]
    public void BamTabTaiKhoan_DoiSubaccount_GiuTonKhoDaGo_KhongChepFile()
    {
        var pm = new FakePm();
        var a = pm.Them("a@x.com", PmLoginType.Subaccount);
        var b = pm.Them("b@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(a, "shop.a", "Shop A", null);
        pm.AddManualShop(b, "shop.b", "Shop B", null);
        var wbKhac = Path.Combine(_dir, "khac-ton.xlsx");
        File.WriteAllText(wbKhac, "x");
        var vm = TaoVm(pm: pm);

        Assert.Equal(a, vm.SelectedPmAccount!.Id);
        Assert.Equal(a, vm.SelectedUploadNhieuShopAccount!.Id);
        var cu = vm.UploadNhieuShopForm!;
        cu.StockPerVariationText = "120";
        cu.WorkbookPath = wbKhac;

        vm.SelectedPmAccount = vm.FilteredPmAccounts.Single(x => x.Id == b);

        var moi = vm.UploadNhieuShopForm!;
        Assert.NotSame(cu, moi);
        Assert.Equal(b, moi.AccountId);
        Assert.Equal("120", moi.StockPerVariationText);
        Assert.NotEqual(wbKhac, moi.WorkbookPath);
    }

    [Fact]
    public void VaoThangLamFormNull_QuayLaiSubaccount_GiuTonKhoDaNho()
    {
        var pm = new FakePm();
        var vao = pm.Them("vao@x.com", PmLoginType.VaoThang);
        var a = pm.Them("a@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(a, "shop.a", "Shop A", null);
        var vm = TaoVm(pm: pm);
        vm.UploadNhieuShopForm!.StockPerVariationText = "120";

        vm.SelectedUploadNhieuShopAccount = vm.UploadNhieuShopAccounts.Single(x => x.Id == vao);
        Assert.Null(vm.UploadNhieuShopForm);
        Assert.Equal(MainViewModel.CauChanUploadVaoThang, vm.UploadNhieuShopChan);

        vm.SelectedUploadNhieuShopAccount = vm.UploadNhieuShopAccounts.Single(x => x.Id == a);
        Assert.Equal("120", vm.UploadNhieuShopForm!.StockPerVariationText);
    }

    [Fact]
    public async Task VaoLai_DoiSheetLuu_CungSoShop_DungFormMoi_GiuFile()
    {
        var (vm, _, _, _, wbKhac) = ChuanBi();
        var form = vm.UploadNhieuShopForm!;
        form.WorkbookPath = wbKhac;
        form.IsSingleSheetMode = false;
        form.FromRowText = "4";
        form.ToRowText = "9";
        await form.LoadSheetsAsync();
        var a = form.FilteredShops.Single(s => s.PmShopLogin == "shop.a");
        a.IsSelected = false;
        Assert.Equal("Cần chọn sheet", a.SheetStatusText);

        vm.IsAccountsScreen = true;
        vm.IsMultiUploadScreen = true;
        Assert.Same(form, vm.UploadNhieuShopForm);

        vm.Accounts.Single(x => x.PmShopLogin == "shop.a").Sheet = "Chung";
        vm.IsAccountsScreen = true;
        vm.IsMultiUploadScreen = true;

        var moi = vm.UploadNhieuShopForm!;
        Assert.NotSame(form, moi);
        Assert.Equal(form.TotalShopCount, moi.TotalShopCount);
        Assert.Equal(wbKhac, moi.WorkbookPath);
        Assert.False(moi.IsSingleSheetMode);
        Assert.Equal("4", moi.FromRowText);
        Assert.Equal("9", moi.ToRowText);
        await moi.LoadSheetsAsync();
        var a2 = moi.FilteredShops.Single(s => s.PmShopLogin == "shop.a");
        Assert.Equal("sheet: Chung", a2.SheetStatusText);
        Assert.False(a2.IsSelected);

        vm.IsAccountsScreen = true;
        vm.IsMultiUploadScreen = true;
        Assert.Same(moi, vm.UploadNhieuShopForm);
    }

    [Fact]
    public void VaoLai_DoiIdShop_CungSoLuong_ShopMoiCo_ShopCuKhongConPlan()
    {
        var (vm, _, _, _, wbKhac) = ChuanBi();
        var form = vm.UploadNhieuShopForm!;
        form.WorkbookPath = wbKhac;
        form.FromRowText = "6";
        form.FilteredShops.Single(s => s.PmShopLogin == "shop.a").IsSelected = false;
        var cu = vm.Accounts.Single(a => a.PmShopLogin == "shop.b");
        var idCu = cu.Id;
        vm.Accounts.Remove(cu);
        var pmId = vm.SelectedUploadNhieuShopAccount!.Id;
        vm.Accounts.Add(new AccountForm("id-shop-moi")
        {
            Label = "Shop Moi",
            PmShopLogin = "shop.moi",
            PmAccountId = pmId,
        });

        vm.IsAccountsScreen = true;
        vm.IsMultiUploadScreen = true;

        var moi = vm.UploadNhieuShopForm!;
        Assert.NotSame(form, moi);
        Assert.Equal(2, moi.TotalShopCount);
        Assert.Equal(wbKhac, moi.WorkbookPath);
        Assert.Equal("6", moi.FromRowText);
        Assert.Contains(moi.FilteredShops, s => s.AccountFormId == "id-shop-moi");
        Assert.DoesNotContain(moi.FilteredShops, s => string.Equals(s.AccountFormId, idCu, StringComparison.OrdinalIgnoreCase));
        Assert.False(moi.FilteredShops.Single(s => s.PmShopLogin == "shop.a").IsSelected);
        Assert.True(moi.FilteredShops.Single(s => s.AccountFormId == "id-shop-moi").IsSelected);

        Assert.True(moi.CanStart, moi.ValidationMessage);
        var plan = moi.BuildPlan();
        Assert.NotNull(plan);
        Assert.DoesNotContain(plan!.Shops, s => string.Equals(s.AccountFormId, idCu, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Shops, s => s.AccountFormId == "id-shop-moi");
        Assert.DoesNotContain(plan.Shops, s => s.PmShopLogin == "shop.a");
    }

    [Fact]
    public async Task KhongPhaiIAutoProductMan_HienCauKhongNem()
    {
        var (vm, _, _, _, _) = ChuanBi(mo: new ChiMo());
        Assert.True(vm.ChayUploadNhieuShopCommand.CanExecute(null));
        await vm.ChayUploadNhieuShopCommand.ExecuteAsync(null);
        Assert.Equal(AutoRunResult.NoCheckOrders, vm.UploadNhieuShopTrangThai);
        Assert.False(vm.UploadNhieuShopDangChay);
    }

    [Fact]
    public void TabCoForm_KhongLoiBinding_RadioKhongGianhVoiManXuat()
    {
        Exception? err = null;
        var errors = new BindingErrors();
        TestHost.Run(() =>
        {
            try
            {
                TestHost.EnsureApp();
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

                var wb = Path.Combine(_dir, "bind.xlsx");
                File.WriteAllText(wb, "x");
                var pm = new FakePm();
                var sub = pm.Them("a@x.com", PmLoginType.Subaccount);
                pm.AddManualShop(sub, "shop.a", "Shop A", null);
                var export = new MainViewModelExportTests.FakeExport();
                export.Sheets[wb] = ["Shop A"];
                var store = new SellerAccountStore(Path.Combine(_dir, "bind-seller.json"), Path.Combine(_dir, "bind-profiles"));
                Assert.True(store.Save(new SellerAccountsData
                {
                    Settings = new SellerUploadSettings
                    {
                        SharedWorkbookPath = wb,
                        SharedSheetMode = SharedSheetMode.MatchByShopName,
                    },
                }, browserChecks: false).Saved);
                var vm = TaoVm(store: store, export: export, pm: pm);
                Assert.True(vm.Settings.IsSharedMatchByShopName);
                Assert.False(vm.UploadNhieuShopForm!.IsSingleSheetMode);
                var w = TestHost.Make(vm);
                w.Show();
                try
                {
                    vm.IsMultiUploadScreen = true;
                    w.UpdateLayout();
                    Dispatch(w);
                    Assert.True(Visible(w, "Danh sách shop"));
                    Assert.True(Visible(w, "Tài khoản Upload nhiều shop"));
                    Assert.True(Visible(w, "File Excel nguồn Auto Upload"));
                    Assert.True(Visible(w, "Tồn kho mỗi phân loại Upload nhiều shop"));
                    Assert.True(Visible(w, "Auto Upload nhiều shop"));
                    Assert.True(Visible(w, "Dừng Upload nhiều shop"));
                    Assert.False(Visible(w, "Xuất xlsx"));
                    Assert.False(Visible(w, "Ảnh bảng size"));

                    vm.UploadNhieuShopForm!.IsSingleSheetMode = true;
                    w.UpdateLayout();
                    Dispatch(w);
                    Assert.True(vm.UploadNhieuShopForm.IsSingleSheetMode);
                    Assert.True(vm.Settings.IsSharedMatchByShopName);

                    vm.IsConfigScreen = true;
                    w.UpdateLayout();
                    Dispatch(w);
                    Assert.False(Visible(w, "Danh sách shop"));
                    Assert.False(Visible(w, "File Excel nguồn Auto Upload"));
                    Assert.False(Visible(w, "Tồn kho mỗi phân loại Upload nhiều shop"));
                    Assert.False(Visible(w, "Auto Upload nhiều shop"));
                    Assert.True(Visible(w, "Xuất xlsx"));
                    Assert.True(vm.Settings.IsSharedMatchByShopName);

                    vm.IsMultiUploadScreen = true;
                    vm.UploadNhieuShopForm!.NhanTinTienDo(AutoUploadTienDoTin.XongShop(false, "Shop A", "shop.a", null, "Lỗi tải bản mẫu"));
                    w.UpdateLayout();
                    Dispatch(w);
                    Assert.True(Visible(w, "Upload shop lỗi"));
                    Assert.Empty(errors.Lines);
                }
                finally { w.Close(); }
            }
            catch (Exception ex) { err = ex; }
            finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); }
        });
        if (err is not null) throw new AggregateException(err);
        Assert.True(errors.Lines.Count == 0, string.Join("\n", errors.Lines));
    }

    [Fact]
    public async Task SoChan_HopCo_GoSkuCuaLuotCuRoiXuatLaiFile()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var file = Path.Combine(_dir, "alice_1.xlsx");
        var luc = new DateTimeOffset(2026, 12, 16, 16, 23, 9, TimeSpan.Zero);
        export.OnExport = (req, _, _) => req.ReplaceLedgerBatches
            ? Task.FromResult(KetQuaXuat(req.BatchId, [file], 492))
            : throw new LedgerBlockedException([new LedgerBlockedBatch("lot-alice", luc, "alice.sneaker", 492, 492, 1, null)]);
        export.Unblock = new UnblockPreview(492, 0, 0, 492, null, true, null, null, luc);
        export.LedgerByBatch["lot-alice"] = 492;
        var prompts = new PromptNho { Co = true };
        var (vm, _, _, _, _) = ChuanBi(export: export, prompts: prompts);
        vm.UploadNhieuShopForm!.SelectedCategory = "Sắc Đẹp";

        var plan = vm.UploadNhieuShopForm.BuildPlan();
        Assert.NotNull(plan);
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());
        var shop = Assert.Single(plan.Shops);
        var res = await runner.ExportShopAsync(shop, Path.Combine(_dir, "mau.xlsx"), null, null);

        Assert.True(res.Ok);
        Assert.Equal([file], res.Files);
        Assert.False(res.NothingToUpload);
        Assert.Equal(["lot-alice"], export.LedgerDeleted);
        Assert.Empty(prompts.TieuDe);
        Assert.Contains("[Auto Upload] Tự chọn Có", vm.LogText);
        Assert.Contains("1 lượt cũ", vm.LogText);
        Assert.Contains("492 SP bị chặn", vm.LogText);
        Assert.Contains("không hiện hộp", vm.LogText);
        Assert.Contains("gỡ sổ", vm.LogText);
        Assert.Contains("xoá file Excel cũ", vm.LogText);
        Assert.Contains("CHƯA ĐỒNG BỘ", vm.LogText);
        Assert.Contains("đăng trùng", vm.LogText);
        Assert.False(export.Requests[0].ReplaceLedgerBatches);
        Assert.True(export.Requests[1].ReplaceLedgerBatches);
        Assert.Equal(export.Requests[0].BatchId, export.Requests[1].BatchId);
    }

    [Fact]
    public async Task SoChan_HopGiaTraKhong_KhongHoiVanGoSo()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var file = Path.Combine(_dir, "alice_van_xuat.xlsx");
        var luc = new DateTimeOffset(2026, 12, 16, 16, 23, 9, TimeSpan.Zero);
        export.OnExport = (req, _, _) => req.ReplaceLedgerBatches
            ? Task.FromResult(KetQuaXuat(req.BatchId, [file], 492))
            : throw new LedgerBlockedException([new LedgerBlockedBatch("lot-alice", luc, "alice.sneaker", 492, 492, 1, null)]);
        export.LedgerByBatch["lot-alice"] = 492;
        var prompts = new PromptNho { Co = false };
        var (vm, _, _, _, _) = ChuanBi(export: export, prompts: prompts);
        vm.UploadNhieuShopForm!.SelectedCategory = "Sắc Đẹp";
        var plan = vm.UploadNhieuShopForm.BuildPlan()!;
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());

        var res = await runner.ExportShopAsync(Assert.Single(plan.Shops), Path.Combine(_dir, "mau.xlsx"), null, null);

        Assert.True(res.Ok);
        Assert.Equal([file], res.Files);
        Assert.False(res.NothingToUpload);
        Assert.Empty(prompts.TieuDe);
        Assert.Equal(["lot-alice"], export.LedgerDeleted);
        Assert.False(export.Requests[0].ReplaceLedgerBatches);
        Assert.True(export.Requests[1].ReplaceLedgerBatches);
        Assert.Equal(export.Requests[0].BatchId, export.Requests[1].BatchId);
    }

    [Fact]
    public async Task SoChan_ShutdownTruocXuat_KhongHopKhongGoSoKhongXoaFile()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var file = Path.Combine(_dir, "alice_cu.xlsx");
        File.WriteAllText(file, "cu");
        var luc = new DateTimeOffset(2026, 12, 16, 16, 23, 9, TimeSpan.Zero);
        export.OnExport = (req, _, _) => req.ReplaceLedgerBatches
            ? Task.FromResult(KetQuaXuat(req.BatchId, [], 0))
            : throw new LedgerBlockedException([new LedgerBlockedBatch("lot-alice", luc, "alice.sneaker", 492, 492, 1, null)]);
        export.LedgerByBatch["lot-alice"] = 492;
        export.BatchFiles["lot-alice"] = [file];
        var prompts = new PromptNho { Co = true };
        var (vm, _, _, _, _) = ChuanBi(export: export, prompts: prompts);
        vm.UploadNhieuShopForm!.SelectedCategory = "Sắc Đẹp";
        var plan = vm.UploadNhieuShopForm.BuildPlan()!;
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());

        await vm.ShutdownAsync();
        Assert.True(export.Disposed >= 1);

        var res = await runner.ExportShopAsync(Assert.Single(plan.Shops), Path.Combine(_dir, "mau.xlsx"), null, null);

        Assert.True(res.Ok);
        Assert.Empty(prompts.TieuDe);
        Assert.Empty(export.LedgerDeleted);
        Assert.Empty(export.FilesForgotten);
        Assert.True(File.Exists(file));
        Assert.Equal(2, export.Requests.Count);
        Assert.False(export.Requests[0].ReplaceLedgerBatches);
        Assert.True(export.Requests[1].ReplaceLedgerBatches);
        Assert.Contains("[Auto Upload] Đang đóng app nên giữ sổ", vm.LogText);
    }

    [Fact]
    public async Task SoChan_XemTruocDangCho_HuyToken_KhongGoSoKhongXuatLai()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var cu = Path.Combine(_dir, "alice_cu.xlsx");
        File.WriteAllText(cu, "cu");
        var luc = new DateTimeOffset(2026, 12, 16, 16, 23, 9, TimeSpan.Zero);
        export.OnExport = (req, _, _) => req.ReplaceLedgerBatches
            ? Task.FromResult(KetQuaXuat(req.BatchId, [], 0))
            : throw new LedgerBlockedException([new LedgerBlockedBatch("lot-alice", luc, "alice.sneaker", 492, 492, 1, null)]);
        export.LedgerByBatch["lot-alice"] = 492;
        export.BatchFiles["lot-alice"] = [cu];
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        export.PreviewStarted = started;
        export.PreviewGate = gate.Task;
        var prompts = new PromptNho { Co = true };
        var (vm, _, _, _, _) = ChuanBi(export: export, prompts: prompts);
        vm.UploadNhieuShopForm!.SelectedCategory = "Sắc Đẹp";
        var plan = vm.UploadNhieuShopForm.BuildPlan()!;
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());

        using var cts = new CancellationTokenSource();
        var run = runner.ExportShopAsync(Assert.Single(plan.Shops), Path.Combine(_dir, "mau.xlsx"), null, null, cts.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();
            gate.TrySetResult();
            await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        }
        finally { gate.TrySetResult(); }

        Assert.Empty(prompts.TieuDe);
        Assert.Empty(export.LedgerDeleted);
        Assert.True(File.Exists(cu));
        Assert.Single(export.Requests);
        Assert.False(export.Requests[0].ReplaceLedgerBatches);
        Assert.Contains("[Auto Upload] Lượt đã dừng nên giữ sổ phần còn lại", vm.LogText);
    }

    [Fact]
    public async Task SoChan_XemTruocDangCho_DongApp_KhongGoSo_VanXuatLaiBoSp()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var cu = Path.Combine(_dir, "alice_cu.xlsx");
        File.WriteAllText(cu, "cu");
        var luc = new DateTimeOffset(2026, 12, 16, 16, 23, 9, TimeSpan.Zero);
        export.OnExport = (req, _, _) => req.ReplaceLedgerBatches
            ? Task.FromResult(KetQuaXuat(req.BatchId, [], 0))
            : throw new LedgerBlockedException([new LedgerBlockedBatch("lot-alice", luc, "alice.sneaker", 492, 492, 1, null)]);
        export.LedgerByBatch["lot-alice"] = 492;
        export.BatchFiles["lot-alice"] = [cu];
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        export.PreviewStarted = started;
        export.PreviewGate = gate.Task;
        var prompts = new PromptNho { Co = true };
        var (vm, _, _, _, _) = ChuanBi(export: export, prompts: prompts);
        vm.UploadNhieuShopForm!.SelectedCategory = "Sắc Đẹp";
        var plan = vm.UploadNhieuShopForm.BuildPlan()!;
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());

        var run = runner.ExportShopAsync(Assert.Single(plan.Shops), Path.Combine(_dir, "mau.xlsx"), null, null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.ShutdownAsync();
            gate.TrySetResult();
            var res = await run;
            Assert.True(res.Ok);
        }
        finally { gate.TrySetResult(); }

        Assert.Empty(prompts.TieuDe);
        Assert.Empty(export.LedgerDeleted);
        Assert.Empty(export.FilesForgotten);
        Assert.True(File.Exists(cu));
        Assert.Equal(2, export.Requests.Count);
        Assert.False(export.Requests[0].ReplaceLedgerBatches);
        Assert.True(export.Requests[1].ReplaceLedgerBatches);
        Assert.Contains("[Auto Upload] Đang đóng app nên giữ sổ", vm.LogText);
    }

    [Fact]
    public async Task SoChan_GoLuotDauDangCho_HuyToken_KhongGoLuotSauKhongXuatLai()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var file1 = Path.Combine(_dir, "lot1.xlsx");
        var file2 = Path.Combine(_dir, "lot2.xlsx");
        File.WriteAllText(file1, "1");
        File.WriteAllText(file2, "2");
        var luc = new DateTimeOffset(2026, 12, 16, 16, 23, 9, TimeSpan.Zero);
        export.OnExport = (req, _, _) => req.ReplaceLedgerBatches
            ? Task.FromResult(KetQuaXuat(req.BatchId, [], 0))
            : throw new LedgerBlockedException(
            [
                new LedgerBlockedBatch("lot-1", luc, "alice.sneaker", 10, 10, 1, null),
                new LedgerBlockedBatch("lot-2", luc, "alice.sneaker", 8, 8, 1, null),
            ]);
        export.LedgerByBatch["lot-1"] = 10;
        export.LedgerByBatch["lot-2"] = 8;
        export.BatchFiles["lot-1"] = [file1];
        export.BatchFiles["lot-2"] = [file2];
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        export.DeleteStarted = started;
        export.DeleteGate = gate.Task;
        var prompts = new PromptNho { Co = true };
        var (vm, _, _, _, _) = ChuanBi(export: export, prompts: prompts);
        vm.UploadNhieuShopForm!.SelectedCategory = "Sắc Đẹp";
        var plan = vm.UploadNhieuShopForm.BuildPlan()!;
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());

        using var cts = new CancellationTokenSource();
        var run = runner.ExportShopAsync(Assert.Single(plan.Shops), Path.Combine(_dir, "mau.xlsx"), null, null, cts.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();
            gate.TrySetResult();
            await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        }
        finally { gate.TrySetResult(); }

        Assert.Empty(prompts.TieuDe);
        Assert.Equal(["lot-1"], export.LedgerDeleted);
        Assert.False(File.Exists(file1));
        Assert.True(File.Exists(file2));
        Assert.DoesNotContain("lot-2", export.FilesForgotten);
        Assert.Single(export.Requests);
        Assert.False(export.Requests[0].ReplaceLedgerBatches);
        Assert.Contains("[Auto Upload] Lượt đã dừng nên giữ sổ phần còn lại", vm.LogText);
    }

    [Fact]
    public async Task SoChan_TuChonCo_XoaFileXlsxDaGhiDanh()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var cu = Path.Combine(_dir, "alice_cu.xlsx");
        File.WriteAllText(cu, "cu");
        var moi = Path.Combine(_dir, "alice_moi.xlsx");
        var luc = new DateTimeOffset(2026, 12, 16, 16, 23, 9, TimeSpan.Zero);
        export.OnExport = (req, _, _) => req.ReplaceLedgerBatches
            ? Task.FromResult(KetQuaXuat(req.BatchId, [moi], 492))
            : throw new LedgerBlockedException([new LedgerBlockedBatch("lot-alice", luc, "alice.sneaker", 492, 492, 1, null)]);
        export.LedgerByBatch["lot-alice"] = 492;
        export.BatchFiles["lot-alice"] = [cu];
        export.Unblock = new UnblockPreview(492, 0, 0, 492, null, true, null, null, luc);
        var prompts = new PromptNho { Co = false };
        var (vm, _, _, _, _) = ChuanBi(export: export, prompts: prompts);
        vm.UploadNhieuShopForm!.SelectedCategory = "Sắc Đẹp";
        var plan = vm.UploadNhieuShopForm.BuildPlan()!;
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());

        var res = await runner.ExportShopAsync(Assert.Single(plan.Shops), Path.Combine(_dir, "mau.xlsx"), null, null);

        Assert.True(res.Ok);
        Assert.Equal([moi], res.Files);
        Assert.Empty(prompts.TieuDe);
        Assert.Equal(["lot-alice"], export.LedgerDeleted);
        Assert.False(File.Exists(cu));
        Assert.Equal(["lot-alice"], export.FilesForgotten);
        Assert.False(export.Requests[0].ReplaceLedgerBatches);
        Assert.True(export.Requests[1].ReplaceLedgerBatches);
        Assert.Contains("[Auto Upload] Tự chọn Có", vm.LogText);
        Assert.Contains("CHƯA ĐỒNG BỘ", vm.LogText);
    }

    [Fact]
    public async Task GhepExcel_TonKhoTheoOForm_KhongGhiDeOShop()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var (vm, _, _, _, _) = ChuanBi(export: export);
        var shop = vm.Accounts.Single(a => a.PmShopLogin == "shop.a");
        shop.StockPerVariation = "77";
        shop.WeightGrams = "250";
        if (string.IsNullOrWhiteSpace(shop.LengthCm)) shop.LengthCm = "10";
        if (string.IsNullOrWhiteSpace(shop.WidthCm)) shop.WidthCm = "10";
        if (string.IsNullOrWhiteSpace(shop.HeightCm)) shop.HeightCm = "10";
        var form = vm.UploadNhieuShopForm!;
        form.StockPerVariationText = "120";
        form.SelectedCategory = "Sắc Đẹp";
        var seller = Path.Combine(_dir, "seller.json");
        var truoc = File.ReadAllBytes(seller);

        var plan = form.BuildPlan();
        Assert.NotNull(plan);
        Assert.Equal(120, plan!.StockPerVariation);
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());
        var res = await runner.ExportShopAsync(Assert.Single(plan.Shops), Path.Combine(_dir, "mau.xlsx"), null, null);

        Assert.True(res.Ok, res.Summary);
        var req = Assert.Single(export.Requests);
        Assert.Equal(120, req.Defaults.StockPerVariation);
        Assert.Equal(250, req.Defaults.WeightGrams);
        Assert.Equal(10, req.Defaults.LengthCm);
        Assert.Equal(10, req.Defaults.WidthCm);
        Assert.Equal(10, req.Defaults.HeightCm);
        Assert.Equal("77", shop.StockPerVariation);
        Assert.Equal("250", shop.WeightGrams);
        Assert.Equal(truoc, File.ReadAllBytes(seller));
    }

    [Fact]
    public async Task GhepExcel_ShopDeTrongTonKho_VanXuatTheoOForm()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var (vm, _, _, _, _) = ChuanBi(export: export);
        var shop = vm.Accounts.Single(a => a.PmShopLogin == "shop.a");
        shop.StockPerVariation = "";
        shop.WeightGrams = "250";
        if (string.IsNullOrWhiteSpace(shop.LengthCm)) shop.LengthCm = "10";
        if (string.IsNullOrWhiteSpace(shop.WidthCm)) shop.WidthCm = "10";
        if (string.IsNullOrWhiteSpace(shop.HeightCm)) shop.HeightCm = "10";
        var form = vm.UploadNhieuShopForm!;
        form.StockPerVariationText = "120";
        form.SelectedCategory = "Sắc Đẹp";

        var plan = form.BuildPlan()!;
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());
        var res = await runner.ExportShopAsync(Assert.Single(plan.Shops), Path.Combine(_dir, "mau.xlsx"), null, null);

        Assert.True(res.Ok, res.Summary);
        Assert.Equal(120, Assert.Single(export.Requests).Defaults.StockPerVariation);
        Assert.Equal(250, export.Requests[0].Defaults.WeightGrams);
        Assert.Equal("", shop.StockPerVariation);
    }

    [Fact]
    public async Task GhepExcel_SaiCanNang_VanChan_DuDaBoLoiTonKho()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var (vm, _, _, _, _) = ChuanBi(export: export);
        var shop = vm.Accounts.Single(a => a.PmShopLogin == "shop.a");
        shop.StockPerVariation = "";
        shop.WeightGrams = "";
        shop.LengthCm = "10";
        shop.WidthCm = "10";
        shop.HeightCm = "10";
        vm.UploadNhieuShopForm!.StockPerVariationText = "120";

        var plan = vm.UploadNhieuShopForm.BuildPlan()!;
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());
        var res = await runner.ExportShopAsync(Assert.Single(plan.Shops), Path.Combine(_dir, "mau.xlsx"), null, null);

        Assert.False(res.Ok);
        Assert.Contains("cân nặng", res.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tồn kho mỗi phân loại", res.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(export.Requests);
        Assert.Equal("", shop.StockPerVariation);
    }

    [Fact]
    public async Task PrepareAsync_KhongTuKhopLaiSheetBiUserXoaTrang()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var (vm, _, _, wbGoc, _) = ChuanBi(export: export);
        export.Sheets[wbGoc] = ["Shop A", "Shop B"];
        var shopA = vm.Accounts.Single(a => a.PmShopLogin == "shop.a");
        var target = new AutoUploadShopTarget(
            shopA.Id, shopA.Label, shopA.PmShopLogin, shopA.ShopeeLogin, null, null, Sheet: null, SheetClearedByUser: true);
        var plan = new AutoUploadPlan(
            vm.SelectedUploadNhieuShopAccount!.Id,
            "a@x.com",
            wbGoc,
            SingleSheetMode: false,
            SharedSheet: null,
            FromRow: 0,
            ToRow: 0,
            CategoryName: "Sắc Đẹp",
            DropOutOfStock: true,
            StockPerVariation: 100,
            Shops: [target]);

        var runner = vm.CreateAutoUploadRunner(plan);
        var err = await runner.PrepareAsync();

        Assert.NotNull(err);
        Assert.Contains("Không có shop nào", err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExportShopAsync_VerifiedShopeeShopIdDong_TuBoSungShopKeyVaoShopKeysOfShopeeShop()
    {
        var export = new MainViewModelExportTests.FakeExport();
        var (vm, _, _, _, _) = ChuanBi(export: export);
        var shopA = vm.Accounts.Single(a => a.PmShopLogin == "shop.a");
        var shopB = vm.Accounts.Single(a => a.PmShopLogin == "shop.b");
        shopA.WeightGrams = "250";
        shopA.LengthCm = "10";
        shopA.WidthCm = "10";
        shopA.HeightCm = "10";
        shopB.ShopeeShopId = "555";
        shopA.ShopeeShopId = "";

        var plan = vm.UploadNhieuShopForm!.BuildPlan()!;
        var targetA = Assert.Single(plan.Shops);
        var runner = vm.CreateAutoUploadRunner(plan);
        Assert.Null(await runner.PrepareAsync());

        var res1 = await runner.ExportShopAsync(targetA, Path.Combine(_dir, "mau.xlsx"), verifiedShopeeShopId: 555, null);
        Assert.True(res1.Ok, res1.Summary);
        var keyA = string.IsNullOrWhiteSpace(shopA.ImageKey) ? shopA.Id : shopA.ImageKey;
        var keyB = string.IsNullOrWhiteSpace(shopB.ImageKey) ? shopB.Id : shopB.ImageKey;
        var keys1 = export.Requests[0].ShopKeysOfShopeeShop;
        Assert.NotNull(keys1);
        Assert.Contains(keyB, keys1!);
        Assert.Contains(keyA, keys1!);
        Assert.Equal(2, keys1!.Count);

        var res2 = await runner.ExportShopAsync(targetA, Path.Combine(_dir, "mau.xlsx"), verifiedShopeeShopId: 555, null);
        Assert.True(res2.Ok, res2.Summary);
        var keys2 = export.Requests[1].ShopKeysOfShopeeShop;
        Assert.NotNull(keys2);
        Assert.Equal(2, keys2!.Count);
    }

    private static MassUploadExportResult KetQuaXuat(string batchId, IReadOnlyList<string> files, int items) =>
        new(batchId, files, items, items, 0, [], [], [], [], [], [], [], 0, [], true);

    private (MainViewModel Vm, MoGia Mo, UploadUiState Ui, string WbGoc, string WbKhac) ChuanBi(
        IMoShopClient? mo = null, MainViewModelExportTests.FakeExport? export = null, IExportPrompts? prompts = null)
    {
        var wbGoc = Path.Combine(_dir, "nguon.xlsx");
        var wbKhac = Path.Combine(_dir, "nguon-2.xlsx");
        File.WriteAllText(wbGoc, "x");
        File.WriteAllText(wbKhac, "x");
        var size = Path.Combine(_dir, "size.jpg");
        File.WriteAllText(size, "x");
        var store = new SellerAccountStore(Path.Combine(_dir, "seller.json"), Path.Combine(_dir, "profiles"));
        Assert.True(store.Save(new SellerAccountsData
        {
            Settings = new SellerUploadSettings
            {
                ExportDirectory = Path.Combine(_dir, "xuat"),
                SizeChartImagePath = size,
                SharedWorkbookPath = wbGoc,
                SharedSheetMode = SharedSheetMode.SingleSheet,
                SharedSheet = "Chung",
            },
        }, browserChecks: false).Saved);

        var pm = new FakePm();
        var sub = pm.Them("a@x.com", PmLoginType.Subaccount);
        pm.Them("vao@x.com", PmLoginType.VaoThang);
        pm.AddManualShop(sub, "shop.a", "Shop A", null);
        pm.AddManualShop(sub, "shop.b", "Shop B", null);

        export ??= new MainViewModelExportTests.FakeExport();
        export.Sheets[wbGoc] = ["Chung"];
        export.Sheets[wbKhac] = ["Chung"];
        var ui = new UploadUiState(Path.Combine(_dir, "ui-upload.json"));
        var that = mo as MoGia ?? new MoGia();
        var vm = TaoVm(ui, export, pm, mo ?? that, store, prompts);

        var shopB = vm.Accounts.Single(a => a.PmShopLogin == "shop.b");
        vm.MarkShopExcelExported(shopB, true);
        var opt = vm.UploadNhieuShopAccounts.Single(a => a.Id == sub);
        vm.SelectedUploadNhieuShopAccount = null;
        vm.SelectedUploadNhieuShopAccount = opt;
        Assert.NotNull(vm.UploadNhieuShopForm);
        Assert.True(vm.UploadNhieuShopForm!.CanStart);
        return (vm, that, ui, wbGoc, wbKhac);
    }

    private MainViewModel TaoVm(UploadUiState? ui = null, MainViewModelExportTests.FakeExport? export = null,
        FakePm? pm = null, IMoShopClient? mo = null, SellerAccountStore? store = null, IExportPrompts? prompts = null)
    {
        store ??= new SellerAccountStore(Path.Combine(_dir, "seller.json"), Path.Combine(_dir, "profiles"));
        return new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false,
            export: export ?? new MainViewModelExportTests.FakeExport(),
            exportPrompts: prompts,
            uiState: ui ?? new UploadUiState(null), moShop: mo, pmAccounts: pm);
    }

    private static bool Visible(DependencyObject root, string automationName) =>
        All(root).OfType<FrameworkElement>().Any(e => System.Windows.Automation.AutomationProperties.GetName(e) == automationName && e.IsVisible);

    private static IEnumerable<DependencyObject> All(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            yield return c;
            foreach (var d in All(c)) yield return d;
        }
    }

    private static void Dispatch(Window w) =>
        w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Lines { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { if (message is not null) Lines.Add(message); }
    }

    private sealed class FakePm : IPmAccountService
    {
        private long _next = 1;
        private readonly List<PmAccountRecord> _accounts = [];
        private readonly List<PmAccountShopRecord> _shops = [];

        public long Them(string email, PmLoginType loai)
        {
            var id = _next++;
            _accounts.Add(new PmAccountRecord(id, email, "x", "", "", loai));
            return id;
        }

        public event Action? AccountsChanged { add { } remove { } }
        public event Action<long, IReadOnlyList<PmAccountShopRecord>>? AccountShopsUpdated { add { } remove { } }
        public event Action<long, IReadOnlyList<PmAccountShopRecord>, IReadOnlyList<PmRemovedShopInfo>>? AccountShopListSynced { add { } remove { } }
        public IReadOnlyList<PmAccountRecord> ListAccounts() => _accounts.ToList();
        public PmAccountRecord? GetAccount(long id) => _accounts.FirstOrDefault(a => a.Id == id);
        public PmAccountSaveResult SaveAccount(PmAccountRecord account) => new(false, null, "không dùng");
        public string? DeleteAccount(long id) => null;
        public string? ForgetPinnedShop(long accountId) => null;
        public IReadOnlyList<PmAccountShopRecord> ListShops(long accountId) => _shops.Where(s => s.AccountId == accountId).ToList();
        public IReadOnlyList<PmAccountShopRecord> ListAllShops() => _shops.ToList();
        public string? AddManualShop(long accountId, string shopLogin, string? shopName, string? spShopId)
        {
            _shops.Add(new PmAccountShopRecord(accountId, shopLogin, shopName, _shops.Count, null, spShopId, null, null, null));
            return null;
        }
        public void RemoveShop(long accountId, string shopLogin) { }
        public bool CanImportFromCheckDon => false;
        public IReadOnlyList<PmCheckDonAccountSummary> PreviewImportFromCheckDon() => [];
        public PmImportCheckDonResult ImportFromCheckDon() => new(0, 0, 0, [], "");
    }

    private sealed class MoGia : IMoCuaSoXem
    {
        public List<AutoUploadPlan> Plans { get; } = [];
        public List<int> SoTienTrinhDaGoi { get; } = [];
        public int NhoSoTienTrinh { get; set; } = 1;
        public int? NhoSoSp { get; set; }
        public int Dong;
        public CancellationToken Token;
        public AutoRunResult KetQua = new(true, "xong lượt");
        public TaskCompletionSource<AutoRunResult>? Cho;
        public Action? SauTienDo;
        public bool Dang { get; set; }
        public bool DangChayTuDong => Dang;
        public event Action? TuDongDoi;
        public void Phat() => TuDongDoi?.Invoke();

        public (int SoTienTrinh, int? SoSpMoiTienTrinh) DocNhoTienTrinh() => (NhoSoTienTrinh, NhoSoSp);
        public void GhiNhoTienTrinh(int soTienTrinh, int? soSpMoiTienTrinh) { NhoSoTienTrinh = soTienTrinh; NhoSoSp = soSpMoiTienTrinh; }

        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
        public Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default) => Task.FromResult(false);
        public IReadOnlyList<AutoAccount> ListAccounts() => [];
        public long? DefaultAccountId => null;
        public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default)
            => Task.FromResult(new AutoRunResult(false, ""));
        public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null)
            => Task.FromResult(new AutoRunResult(false, ""));
        public Task<AutoRunResult> RunAutoUploadAsync(AutoUploadPlan plan, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1)
        {
            Plans.Add(plan);
            SoTienTrinhDaGoi.Add(soTienTrinh);
            Token = ct;
            onProgress?.Invoke("đang ghép");
            SauTienDo?.Invoke();
            return Cho?.Task ?? Task.FromResult(KetQua);
        }
        public void CloseListShop() => Dong++;
        public bool CoCuaSoListShop => false;
        public event Action? CuaSoListShopDoi { add { } remove { } }
    }

    /// <summary>Chỉ <see cref="IMoShopClient"/> — không phải <see cref="IAutoProductMan"/>.</summary>
    private sealed class ChiMo : IMoShopClient
    {
        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
    }

    private sealed class PromptNho : IExportPrompts
    {
        public bool Co { get; set; }
        public List<string> TieuDe { get; } = [];
        public List<string> NoiDung { get; } = [];
        public string? PickWorkbook(string? current) => null;
        public IReadOnlyList<string> PickTemplates() => [];
        public string? PickImage(string? current) => null;
        public string? PickFolder(string? current) => null;
        public bool Confirm(string title, string message)
        {
            TieuDe.Add(title);
            NoiDung.Add(message);
            return Co;
        }
        public bool ConfirmDefaultYes(string title, string message) => Confirm(title, message);
        public bool ConfirmTyped(string title, string message, string requiredText) => false;
        public void OpenFolder(string path) { }
    }
}
