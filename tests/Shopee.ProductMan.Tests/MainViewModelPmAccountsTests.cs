using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Kiểm thử quản lý tài khoản riêng của Product Man, mỗi acc nhiều shop, phân nhóm/lọc theo acc và tắt tự thêm/xoá shop theo Check Đơn.</summary>
public sealed class MainViewModelPmAccountsTests : IDisposable
{
    private readonly string _dir = Path.Combine(@"D:\Projects\_tmp_pm_tests", "pm-acc-" + Guid.NewGuid().ToString("N"));

    public MainViewModelPmAccountsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class FakePmAccountService : IPmAccountService
    {
        private long _nextId = 1;
        private readonly List<PmAccountRecord> _accounts = [];
        private readonly List<PmAccountShopRecord> _shops = [];
        public List<PmCheckDonAccountSummary> PreviewItems { get; } = [];
        public Func<PmImportCheckDonResult>? OnImport { get; set; }
        public bool CanImportFromCheckDon { get; set; }

        public event Action? AccountsChanged;
        public event Action<long, IReadOnlyList<PmAccountShopRecord>>? AccountShopsUpdated;

        public IReadOnlyList<PmAccountRecord> ListAccounts() => _accounts.ToList();
        public PmAccountRecord? GetAccount(long id) => _accounts.FirstOrDefault(a => a.Id == id);

        public PmAccountSaveResult SaveAccount(PmAccountRecord account)
        {
            if (string.IsNullOrWhiteSpace(account.Email)) return new(false, null, "Thiếu tên đăng nhập.");
            if (account.Id <= 0)
            {
                var created = account with { Id = _nextId++, Email = account.Email.Trim() };
                _accounts.Add(created);
                AccountsChanged?.Invoke();
                return new(true, created, null);
            }
            var idx = _accounts.FindIndex(a => a.Id == account.Id);
            if (idx < 0) return new(false, null, "Không tìm thấy.");
            var updated = account with { Email = account.Email.Trim() };
            _accounts[idx] = updated;
            AccountsChanged?.Invoke();
            return new(true, updated, null);
        }

        public string? DeleteAccount(long id)
        {
            _accounts.RemoveAll(a => a.Id == id);
            _shops.RemoveAll(s => s.AccountId == id);
            AccountsChanged?.Invoke();
            return null;
        }

        public string? ForgetPinnedShop(long accountId) => null;
        public IReadOnlyList<PmAccountShopRecord> ListShops(long accountId) => _shops.Where(s => s.AccountId == accountId).ToList();
        public IReadOnlyList<PmAccountShopRecord> ListAllShops() => _shops.ToList();

        public string? AddManualShop(long accountId, string shopLogin, string? shopName, string? spShopId)
        {
            if (string.IsNullOrWhiteSpace(shopLogin)) return "Thiếu tên shop.";
            var login = shopLogin.Trim();
            _shops.RemoveAll(s => s.AccountId == accountId && string.Equals(s.ShopLogin, login, StringComparison.OrdinalIgnoreCase));
            _shops.Add(new PmAccountShopRecord(accountId, login, string.IsNullOrWhiteSpace(shopName) ? login : shopName.Trim(), _shops.Count, null, spShopId, null, null, null));
            AccountShopsUpdated?.Invoke(accountId, ListShops(accountId));
            return null;
        }

        public void RemoveShop(long accountId, string shopLogin)
        {
            _shops.RemoveAll(s => s.AccountId == accountId && string.Equals(s.ShopLogin, shopLogin, StringComparison.OrdinalIgnoreCase));
            AccountShopsUpdated?.Invoke(accountId, ListShops(accountId));
        }

        public void PushShopsFromBrowser(long accountId, params PmAccountShopRecord[] list)
        {
            foreach (var s in list)
            {
                _shops.RemoveAll(x => x.AccountId == accountId && string.Equals(x.ShopLogin, s.ShopLogin, StringComparison.OrdinalIgnoreCase));
                _shops.Add(s);
            }
            AccountShopsUpdated?.Invoke(accountId, ListShops(accountId));
        }

        public IReadOnlyList<PmCheckDonAccountSummary> PreviewImportFromCheckDon() => PreviewItems;
        public PmImportCheckDonResult ImportFromCheckDon() => OnImport?.Invoke() ?? new(0, 0, 0, [], "Trống");
    }

    private (MainViewModel Vm, SellerAccountStore Store, FakePmAccountService Pm, FakeHub Hub) Setup(
        IEnumerable<SellerAccount>? existing = null, bool autoThemShopCheckDon = false, bool enableBackgroundSync = true)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "seller-accounts.json"), Path.Combine(_dir, "profiles"));
        if (existing is not null)
            Assert.True(store.Save(new SellerAccountsData { Accounts = [.. existing] }, browserChecks: false).Saved);
        var pm = new FakePmAccountService();
        var hub = new FakeHub();
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub,
            uiState: new UploadUiState(null), delay: (_, _) => Task.CompletedTask,
            autoThemShopCheckDon: autoThemShopCheckDon, enableBackgroundSync: enableBackgroundSync, pmAccounts: pm);
        return (vm, store, pm, hub);
    }

    [Fact]
    public void ThemAccVaNhieuShop_TuDongBoSangSellerAccounts_KhongBanIsDirty_VaNhomLocTheoAcc()
    {
        var legacyShop = new SellerAccount { Id = "seller-1", Label = "Shop Cu", ImageKey = "abc123key", ShopeeShopId = 5001 };
        var (vm, store, pm, _) = Setup([legacyShop]);

        // Tạo 2 tài khoản Product Man
        vm.AddPmAccountCommand.Execute(null);
        vm.PmEditEmail = "acc.alpha";
        vm.PmEditPassword = "SecretAlphaPassword99";
        vm.SavePmAccountCommand.Execute(null);

        vm.AddPmAccountCommand.Execute(null);
        vm.PmEditEmail = "acc.beta";
        vm.PmEditPassword = "SecretBetaPassword88";
        vm.SavePmAccountCommand.Execute(null);

        Assert.Equal(2, vm.PmAccountCount);
        Assert.True(vm.HasPmAccounts);

        // Kiểm tra che mật khẩu của PM account
        Assert.DoesNotContain("SecretAlphaPassword99", vm.Redact("Lỗi với SecretAlphaPassword99"));
        Assert.DoesNotContain("SecretBetaPassword88", vm.RedactAnyThread("Lỗi với SecretBetaPassword88"));

        var accA = pm.ListAccounts().Single(a => a.Email == "acc.alpha");
        var accB = pm.ListAccounts().Single(a => a.Email == "acc.beta");

        // Giả lập đọc list shop từ trình duyệt cho accA (2 shop mới) và accB (1 shop mới)
        pm.PushShopsFromBrowser(accA.Id,
            new PmAccountShopRecord(accA.Id, "alpha.s1", "Alpha Shop 1", 0, null, "1001", 10, 1000, null),
            new PmAccountShopRecord(accA.Id, "alpha.s2", "Alpha Shop 2", 1, null, "1002", 20, 1000, null));
        pm.PushShopsFromBrowser(accB.Id,
            new PmAccountShopRecord(accB.Id, "beta.s1", "Beta Shop 1", 0, null, "2001", 30, 1000, null));

        // 1 shop cũ + 3 shop mới = 4 shop; không đánh dấu IsDirty; shop cũ giữ nguyên ImageKey!
        Assert.Equal(4, vm.Accounts.Count);
        Assert.False(vm.IsDirty);
        Assert.Equal("abc123key", store.Load().Accounts.Single(a => a.Id == "seller-1").ImageKey);

        // Kiểm tra nhóm hiển thị ở Đồng bộ Shopee
        var groups = vm.SyncRows.Select(r => (r.Title, r.GroupName)).ToList();
        Assert.Contains(("alpha.s1", "Tài khoản: acc.alpha"), groups);
        Assert.Contains(("alpha.s2", "Tài khoản: acc.alpha"), groups);
        Assert.Contains(("beta.s1", "Tài khoản: acc.beta"), groups);
        Assert.Contains(("Shop Cu", ShopListRow.GroupUnassignedName), groups);

        // Lọc theo acc.alpha ở tab Đồng bộ Shopee
        vm.SelectedSyncAccountFilter = vm.PmAccountFilterOptions.Single(o => o.AccountId == accA.Id);
        Assert.Equal(["alpha.s1", "alpha.s2"], vm.SyncRows.Select(r => r.Title));

        // Lọc theo acc.alpha ở tab Xuất Excel → SelectAll / Clear chỉ tác động đúng 2 shop của acc.alpha!
        vm.ClearBulkShopsCommand.Execute(null); // lúc đang lọc "Tất cả" → bỏ tick cả 4
        Assert.Equal(0, vm.BulkSelectedCount);
        vm.SelectedExportAccountFilter = vm.PmAccountFilterOptions.Single(o => o.AccountId == accA.Id);
        Assert.Equal(2, vm.FilteredExportAccounts.Count);
        vm.SelectAllBulkShopsCommand.Execute(null);
        Assert.Equal(2, vm.BulkSelectedCount);
        Assert.True(vm.Accounts.Single(a => a.Label == "alpha.s1").IsBulkSelected);
        Assert.True(vm.Accounts.Single(a => a.Label == "alpha.s2").IsBulkSelected);
        Assert.False(vm.Accounts.Single(a => a.Label == "beta.s1").IsBulkSelected);
    }

    [Fact]
    public async Task TatTuDongBoShopCheckDon_KhongTuThemKhongTuXoa_NhungNhipNenVanChayTuGhepHub()
    {
        var existing = new SellerAccount { Id = "seller-1", Label = "Shop Rieng PM", ShopeeShopId = 888 };
        var (vm, _, _, hub) = Setup([existing], autoThemShopCheckDon: false, enableBackgroundSync: true);
        hub.OrdersShops.Add(new SellerShopOrdersShop(55, "Shop Check Don La", "shop.cd.la"));
        hub.OrdersShops.Add(new SellerShopOrdersShop(66, "Shop Rieng PM", "shop.pm"));
        hub.Shops.Add(new SellerShopInfo(888, "shop.pm", null, DateTimeOffset.UtcNow, null, new Dictionary<string, long>(), 0));

        await vm.TickDongBoNenAsync();

        // Không tự thêm shop.cd.la và không tự xoá seller-1!
        Assert.Single(vm.Accounts);
        Assert.Equal("seller-1", vm.Accounts[0].Id);
        // Nhịp nền vẫn chạy tự ghép shop bán ↔ shop check đơn trên Hub cho bộ lọc "không bán được"!
        Assert.Equal(66, vm.HubShops.Single(h => h.ShopId == 888).OrdersShopId);
    }

    [Fact]
    public void GanShopCuVaoTaiKhoanProductMan_DoiNhomVaLuuDuoc()
    {
        var legacy = new SellerAccount { Id = "seller-1", Label = "shop.cu", ShopeeShopId = 3333 };
        var (vm, store, pm, _) = Setup([legacy]);
        var acc = pm.SaveAccount(new PmAccountRecord(0, "acc.main", "pw", "", "", PmLoginType.Subaccount)).Account!;

        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.Account?.Id == "seller-1");
        Assert.Equal(ShopListRow.GroupUnassignedName, vm.SelectedSyncRow.GroupName);

        vm.PickedShopPmAccount = vm.PmAccountAssignChoices.Single(c => c.AccountId == acc.Id);
        Assert.Equal(acc.Id, vm.Accounts[0].PmAccountId);
        Assert.Equal("Tài khoản: acc.main", vm.SyncRows.Single(r => r.Account?.Id == "seller-1").GroupName);

        Assert.True(vm.TrySave());
        var reloaded = store.Load().Accounts.Single(a => a.Id == "seller-1");
        Assert.Equal(acc.Id, reloaded.PmAccountId);
        Assert.Equal("shop.cu", reloaded.PmShopLogin);
    }

    [Fact]
    public async Task ShopThuocTaiKhoanPm_ChuaCoShopId_VanMoShopDuoc_KhongCanCheckDon_VaHienChuaDongBoSp()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "seller-accounts.json"), Path.Combine(_dir, "profiles"));
        var pm = new FakePmAccountService();
        var acc = pm.SaveAccount(new PmAccountRecord(0, "hoangdh:muinx2", "pw", "", "", PmLoginType.Subaccount)).Account!;
        pm.AddManualShop(acc.Id, "beberena.store", "beberena.store", null);

        MoShopRequest? sentQuery = null;
        MoShopRequest? sentOpen = null;
        var fakeMo = new RecordingMoShopClient(
            q => { sentQuery = q; return new MoShopResult(true, MoShopCodes.Ok, "ok", MoShopResult.EntrySubAccount, acc.Email); },
            o => { sentOpen = o; return new MoShopResult(true, MoShopCodes.Ok, "Đã mở shop", MoShopResult.EntrySubAccount, acc.Email, WindowOpen: true); });

        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false,
            shopeeShops: new FakeHub(), uiState: new UploadUiState(null), delay: (_, _) => Task.CompletedTask,
            moShop: fakeMo, autoThemShopCheckDon: false, enableBackgroundSync: true, pmAccounts: pm);

        var row = vm.SyncRows.Single(r => r.Title == "beberena.store");
        Assert.Null(row.ShopId);
        Assert.Equal("chưa đồng bộ SP", row.SyncText);

        vm.SelectedSyncRow = row;
        Assert.True(vm.OpenShopCommand.CanExecute(null));
        await vm.OpenShopAsync();

        Assert.NotNull(sentQuery);
        Assert.Equal(acc.Id, sentQuery!.PmAccountId);
        Assert.Equal(0, sentQuery.SellerShopId);
        Assert.Equal("beberena.store", sentQuery.OrdersUsername);
        Assert.NotNull(sentOpen);
        Assert.Equal(acc.Id, sentOpen!.PmAccountId);
        Assert.False(vm.OpenShopResultIsProblem);
    }

    [Fact]
    public async Task TimKiemShop_KhopTheoTenLoginTenHubVaShopId_O_CaHaiTab()
    {
        var s1 = new SellerAccount { Id = "seller-1", Label = "h17qtbuuhc", ShopeeShopId = 1443095740 };
        var s2 = new SellerAccount { Id = "seller-2", Label = "bacola.store", ShopeeShopId = 1831844603 };
        var (vm, _, _, hub) = Setup([s1, s2]);
        hub.Shops.Add(new SellerShopInfo(1443095740, "Baby.Sneakers", null, DateTimeOffset.UtcNow, null, new Dictionary<string, long> { ["live"] = 10 }, 0));
        hub.Shops.Add(new SellerShopInfo(1831844603, "Bacola Store", null, DateTimeOffset.UtcNow, null, new Dictionary<string, long>(), 0));
        await vm.RefreshShopeeShopsAsync();

        // Tìm theo tên shop trên Hub ("Baby.Sneakers") khớp trúng seller-1 (Label = h17qtbuuhc)!
        vm.SyncShopSearchText = "baby.sneakers";
        var hit = Assert.Single(vm.SyncRows);
        Assert.Equal("h17qtbuuhc", hit.Title);
        Assert.Equal("(Baby.Sneakers)", hit.HubAliasText);

        // Tìm theo shop_id ở tab Xuất Excel
        vm.ExportShopSearchText = "1831844603";
        var expHit = Assert.Single(vm.FilteredExportAccounts);
        Assert.Equal("bacola.store", expHit.Label);

        vm.ClearSyncShopSearchCommand.Execute(null);
        Assert.Equal(2, vm.SyncRows.Count);
    }

    [Fact]
    public async Task DanhSachShop_DongNhatThuTuNhomVaTenHub_GiuaDongBoVaXuatExcel()
    {
        var (vm, _, pm, hub) = Setup([
            new SellerAccount { Id = "seller-1", Label = "z.unassigned" },
        ]);
        // Tạo acc2 trước (tên "z.acc"), acc1 sau (tên "a.acc") để kiểm tra cả 2 tab cùng theo thứ tự tài khoản (KHÔNG ngược nhau).
        var accFirst = pm.SaveAccount(new PmAccountRecord(0, "hoangdh:muinx2", "pw", "", "", PmLoginType.Subaccount)).Account!;
        var accSecond = pm.SaveAccount(new PmAccountRecord(0, "hoangdh:muinx", "pw", "", "", PmLoginType.Subaccount)).Account!;
        pm.AddManualShop(accFirst.Id, "zeta.store", "zeta.store", "1002");
        pm.AddManualShop(accFirst.Id, "alpha.store", "alpha.store", "1001");
        pm.AddManualShop(accSecond.Id, "beta.store", "beta.store", "2001");
        hub.Shops.Add(new SellerShopInfo(1001, "Alpha Official", null, DateTimeOffset.UtcNow, null, new Dictionary<string, long> { ["live"] = 5 }, 0));
        await vm.RefreshShopeeShopsAsync();

        var syncApp = vm.SyncRows.Where(r => r.IsApp).Select(r => (r.Account!.Id, r.GroupName, r.HubAliasText, r.ShopIdText)).ToList();
        var exportApp = vm.FilteredExportAccounts.Select(a => (a.Id, a.AccountGroupName, a.HubAliasText, a.ShopIdDisplayText)).ToList();

        Assert.Equal(syncApp, exportApp);
        // accFirst (muinx2) đứng trước accSecond (muinx), trong từng acc xếp A-Z (alpha trước zeta), chưa gán xuống cuối.
        Assert.Equal(["alpha.store", "zeta.store", "beta.store", "z.unassigned"],
            vm.FilteredExportAccounts.Select(a => a.Label));
        Assert.Equal("(Alpha Official)", vm.FilteredExportAccounts[0].HubAliasText);
        Assert.Equal("1001", vm.FilteredExportAccounts[0].ShopIdDisplayText);
    }

    [Fact]
    public void CapNhatShopKhiMoShop_WpfXaComboBoxLucClear_KhongGoTaiKhoanVaKhongNhanDoiDropdown()
    {
        var (vm, _, pm, _) = Setup();
        var acc1 = pm.SaveAccount(new PmAccountRecord(0, "hoangdh200392:muinx2", "pw", "", "", PmLoginType.Subaccount)).Account!;
        var acc2 = pm.SaveAccount(new PmAccountRecord(0, "hoangdh200392:muinx", "pw", "", "", PmLoginType.Subaccount)).Account!;
        pm.PushShopsFromBrowser(acc1.Id,
            new PmAccountShopRecord(acc1.Id, "bacola.store", "Bacola Store", 0, null, "1831844603", 0, 1000, null));

        var row = vm.SyncRows.Single(r => r.Title == "bacola.store");
        vm.SelectedSyncRow = row;
        vm.SelectedSyncAccountFilter = vm.PmAccountFilterOptions.Single(o => o.AccountId == acc1.Id);
        vm.SelectedExportAccountFilter = vm.PmAccountFilterOptions.Single(o => o.AccountId == acc2.Id);
        Assert.Equal(acc1.Id, vm.PickedShopPmAccount?.AccountId);
        Assert.False(vm.IsDirty);

        // Giả lập đúng hành vi WPF ComboBox TwoWay: khi ItemsSource gọi Clear() (NotifyCollectionChangedAction.Reset),
        // ComboBox tự đẩy SelectedItem = null đồng bộ ngay trong lệnh Clear().
        vm.PmAccountAssignChoices.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
                vm.PickedShopPmAccount = null;
        };
        vm.PmAccountFilterOptions.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                vm.SelectedSyncAccountFilter = null;
                vm.SelectedExportAccountFilter = null;
            }
        };

        // Giả lập lúc "Mở shop" xác minh xong shop → PmAccountStore bắn AccountShopsUpdated → ReloadPmAccounts → RefreshPmAccountFilterOptions.
        pm.PushShopsFromBrowser(acc1.Id,
            new PmAccountShopRecord(acc1.Id, "bacola.store", "Bacola Store", 0, null, "1831844603", 0, 1000, null));

        var shopForm = vm.Accounts.Single(a => a.Label == "bacola.store");
        Assert.Equal(acc1.Id, shopForm.PmAccountId);
        Assert.Equal("hoangdh200392:muinx2", shopForm.PmAccountName);
        Assert.Equal("Tài khoản: hoangdh200392:muinx2", vm.SyncRows.Single(r => r.Account == shopForm).GroupName);
        Assert.False(vm.IsDirty);

        // Dropdown gán tài khoản không bị nhân đôi (chỉ có đúng 1 mục chưa gán + 2 tài khoản) và vẫn chọn đúng acc1.
        Assert.Equal(3, vm.PmAccountAssignChoices.Count);
        Assert.Equal(["(Chưa gán tài khoản)", "hoangdh200392:muinx2", "hoangdh200392:muinx"],
            vm.PmAccountAssignChoices.Select(x => x.Label));
        Assert.Equal(acc1.Id, vm.PickedShopPmAccount?.AccountId);

        // Bộ lọc ở 2 tab cũng giữ nguyên tài khoản đang chọn.
        Assert.Equal(acc1.Id, vm.SelectedSyncAccountFilter?.AccountId);
        Assert.Equal(acc2.Id, vm.SelectedExportAccountFilter?.AccountId);

        // Người dùng CHỦ ĐỘNG chọn mục "(Chưa gán tài khoản)" (object có AccountId == null) vẫn bỏ gán được bình thường.
        vm.PickedShopPmAccount = vm.PmAccountAssignChoices.Single(x => x.AccountId is null);
        Assert.Null(shopForm.PmAccountId);
        Assert.Equal("", shopForm.PmAccountName);
        Assert.Equal(3, vm.PmAccountAssignChoices.Count);
    }

    private sealed class RecordingMoShopClient(Func<MoShopRequest, MoShopResult> onQuery, Func<MoShopRequest, MoShopResult> onOpen) : IMoShopClient
    {
        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default) => Task.FromResult(onQuery(request));
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default) => Task.FromResult(onOpen(request));
    }
}
