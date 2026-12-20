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
        public event Action<long, IReadOnlyList<PmAccountShopRecord>, IReadOnlyList<PmRemovedShopInfo>>? AccountShopListSynced;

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

        public void SeedShopSilently(PmAccountShopRecord shop)
        {
            _shops.RemoveAll(x => x.AccountId == shop.AccountId && string.Equals(x.ShopLogin, shop.ShopLogin, StringComparison.OrdinalIgnoreCase));
            _shops.Add(shop);
        }

        public void PushFullShopListFromBrowser(long accountId, params PmAccountShopRecord[] list)
        {
            var existing = _shops.Where(x => x.AccountId == accountId).ToList();
            var keptSet = list.Select(x => x.ShopLogin).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var removed = existing
                .Where(x => !keptSet.Contains(x.ShopLogin))
                .Select(x => new PmRemovedShopInfo(
                    accountId,
                    x.ShopLogin,
                    long.TryParse(x.ResolvedShopId, out var sid) && sid > 0 ? sid : null))
                .ToList();
            _shops.RemoveAll(x => x.AccountId == accountId);
            _shops.AddRange(list);
            var current = ListShops(accountId);
            AccountShopsUpdated?.Invoke(accountId, current);
            if (removed.Count > 0)
            {
                AccountShopListSynced?.Invoke(accountId, current, removed);
            }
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

    [Fact]
    public async Task MoListShopMatShop_TuXoaNhom1VaNhom2_GoiDeleteHub_RetryKhiLoi_HuyKhiQuayLai_VaGiuKhiChuyenTaiKhoan()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "prune-pm.json"), Path.Combine(_dir, "p-prune"));
        var uiState = new UploadUiState(Path.Combine(_dir, "ui-state.json"));
        var pm = new FakePmAccountService();
        var acc1 = pm.SaveAccount(new PmAccountRecord(0, "acc1@shop", "pw", "", "", PmLoginType.Subaccount)).Account!;
        var acc2 = pm.SaveAccount(new PmAccountRecord(0, "acc2@shop", "pw", "", "", PmLoginType.Subaccount)).Account!;

        // acc1 ban đầu có 4 shop: keep (1001), gone1 (1002 - Nhóm 1), gone2 (1003 - Nhóm 2 chưa vào seller-accounts.json), moved (1004).
        pm.PushShopsFromBrowser(acc1.Id,
            new PmAccountShopRecord(acc1.Id, "keep.store", "Keep", 0, null, "1001", null, null, null),
            new PmAccountShopRecord(acc1.Id, "gone1.store", "Gone1", 1, null, "1002", null, null, null),
            new PmAccountShopRecord(acc1.Id, "moved.store", "Moved", 2, null, "1004", null, null, null));

        // Seed seller-accounts.json với keep, gone1, moved (gone2 cố tình không có trong seller-accounts.json để test Nhóm 2).
        Assert.True(store.Save(new SellerAccountsData
        {
            Accounts =
            [
                new SellerAccount { Id = "seller-1", Label = "keep.store", PmAccountId = acc1.Id, PmShopLogin = "keep.store", ShopeeShopId = 1001 },
                new SellerAccount { Id = "seller-2", Label = "gone1.store", PmAccountId = acc1.Id, PmShopLogin = "gone1.store", ShopeeShopId = 1002 },
                new SellerAccount { Id = "seller-3", Label = "moved.store", PmAccountId = acc1.Id, PmShopLogin = "moved.store", ShopeeShopId = 1004 },
            ],
        }, browserChecks: false).Saved);

        var hub = new FakeHub();
        hub.Shops.AddRange([
            new SellerShopInfo(1001, "Keep", null, null, null, new(), 0),
            new SellerShopInfo(1002, "Gone1", null, null, null, new(), 0),
            new SellerShopInfo(1003, "Gone2", null, null, null, new(), 0),
            new SellerShopInfo(1004, "Moved", null, null, null, new(), 0),
        ]);
        // Lần đầu Hub lỗi/từ chối xoá 1002 và 1003 → phải giữ trong pendingDeleteSellerShopIds.
        hub.OnDeleteSellerShop = _ => Task.FromResult(false);

        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false,
            shopeeShops: hub, uiState: uiState, delay: (_, _) => Task.CompletedTask, pmAccounts: pm);
        await vm.RefreshShopeeShopsAsync();

        // moved.store xuất hiện ở acc2 trước khi acc1 đọc full list shop.
        pm.PushShopsFromBrowser(acc2.Id,
            new PmAccountShopRecord(acc2.Id, "moved.store", "Moved", 0, null, "1004", null, null, null));
        // Thêm gone2.store âm thầm vào pm-accounts.db (chưa từng vào seller-accounts.json = Nhóm 2)
        // rồi đọc full list shop của acc1 chỉ còn keep.store: gone1 (1002) & gone2 (1003) mất; moved (1004) đã ở acc2.
        pm.SeedShopSilently(new PmAccountShopRecord(acc1.Id, "gone2.store", "Gone2", 3, null, "1003", null, null, null));
        Assert.DoesNotContain(vm.Accounts, a => a.PmShopLogin == "gone2.store");
        pm.PushFullShopListFromBrowser(acc1.Id,
            new PmAccountShopRecord(acc1.Id, "keep.store", "Keep", 0, null, "1001", null, null, null));

        // Đợi FlushPendingHubShopDeletesAsync nền chạy xong.
        await vm.FlushPendingHubShopDeletesAsync();

        // gone1 bị xoá khỏi Accounts & seller-accounts.json; moved chuyển sang acc2, KHÔNG xoá!
        Assert.Equal(["seller-1", "seller-3"], vm.Accounts.Select(a => a.Id).OrderBy(x => x).ToArray());
        Assert.Equal(["seller-1", "seller-3"], store.Load().Accounts.Select(a => a.Id).OrderBy(x => x).ToArray());
        Assert.Equal(acc2.Id, vm.Accounts.Single(a => a.Id == "seller-3").PmAccountId);
        Assert.DoesNotContain(1004L, hub.DeletedSellerShopCalls);
        Assert.DoesNotContain(1004L, uiState.LoadPendingDeleteSellerShopIds());
        Assert.Contains("tự xoá shop \"gone1.store\"", vm.LogText);

        // 1002 và 1003 đã được ghi bền vào pendingDeleteSellerShopIds trong ui-state.json.
        Assert.Equal([1002L, 1003L], uiState.LoadPendingDeleteSellerShopIds().OrderBy(x => x).ToArray());

        // Shop gone2 (1003) quay lại → phải huỷ pending delete của 1003 và tự thêm lại SellerAccount.
        pm.PushShopsFromBrowser(acc1.Id,
            new PmAccountShopRecord(acc1.Id, "gone2.store", "Gone2", 1, null, "1003", null, null, null));
        Assert.Equal([1002L], uiState.LoadPendingDeleteSellerShopIds().OrderBy(x => x).ToArray());
        Assert.Contains(vm.Accounts, a => a.PmShopLogin == "gone2.store");

        // Hub hồi phục → RefreshShopeeShopsAsync tự retry xoá 1002 và gỡ khỏi HubShops + queue.
        hub.OnDeleteSellerShop = sid =>
        {
            hub.Shops.RemoveAll(s => s.ShopId == sid);
            return Task.FromResult(true);
        };
        await vm.RefreshShopeeShopsAsync();

        Assert.Empty(uiState.LoadPendingDeleteSellerShopIds());
        Assert.DoesNotContain(vm.HubShops, h => h.ShopId == 1002);
        Assert.Contains(vm.HubShops, h => h.ShopId == 1001);
        Assert.Contains(vm.HubShops, h => h.ShopId == 1003);
        Assert.Contains(vm.HubShops, h => h.ShopId == 1004);
    }

    [Fact]
    public async Task ShopQuayLaiTrongLucDeleteHubDangBay_KhongGoKhoiHubShops()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "inflight.json"), Path.Combine(_dir, "p-inflight"));
        var uiState = new UploadUiState(null);
        var pm = new FakePmAccountService();
        var acc = pm.SaveAccount(new PmAccountRecord(0, "acc@shop", "pw", "", "", PmLoginType.Subaccount)).Account!;
        pm.PushShopsFromBrowser(acc.Id,
            new PmAccountShopRecord(acc.Id, "keep.store", "Keep", 0, null, "2001", null, null, null));

        var hub = new FakeHub();
        hub.Shops.AddRange([
            new SellerShopInfo(2001, "Keep", null, null, null, new(), 0),
            new SellerShopInfo(2002, "Back", null, null, null, new(), 0),
        ]);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.OnDeleteSellerShop = sid => sid == 2002 ? tcs.Task : Task.FromResult(true);

        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false,
            shopeeShops: hub, uiState: uiState, delay: (_, _) => Task.CompletedTask, pmAccounts: pm);
        await vm.RefreshShopeeShopsAsync();
        Assert.Contains(vm.HubShops, h => h.ShopId == 2002);

        uiState.AddPendingDeleteSellerShopIds([2002]);
        var flushing = vm.FlushPendingHubShopDeletesAsync();

        // Shop 2002 quay lại trong lúc request DELETE còn đang bay.
        pm.PushShopsFromBrowser(acc.Id,
            new PmAccountShopRecord(acc.Id, "back.store", "Back", 1, null, "2002", null, null, null));
        tcs.SetResult(true);
        var deleted = await flushing;

        Assert.DoesNotContain(2002L, deleted);
        Assert.Empty(uiState.LoadPendingDeleteSellerShopIds());
        Assert.Contains(vm.HubShops, h => h.ShopId == 2002);
    }

    [Fact]
    public void UploadUiState_LuuVaDocLaiDu7TruongKhongRoi()
    {
        var path = Path.Combine(_dir, "ui-state-7.json");
        var s1 = new UploadUiState(path);
        s1.SaveScreen(nameof(AppScreen.ShopeeSync));
        s1.SavePageSize(200);
        s1.AddDeletedOrdersShopId(11);
        s1.AddAutoLinkedSellerShopIds([22, 33]);
        s1.AddPendingDeleteSellerShopIds([44, 55]);
        s1.SetExportedExcelShopId("seller-1", true);
        s1.SaveAutoUploadCategory("Thời trang");

        var s2 = new UploadUiState(path);
        Assert.Equal(nameof(AppScreen.ShopeeSync), s2.LoadScreen());
        Assert.Equal(200, s2.LoadPageSize());
        Assert.Equal([11L], s2.LoadDeletedOrdersShopIds());
        Assert.Equal([22L, 33L], s2.LoadAutoLinkedSellerShopIds().OrderBy(x => x).ToArray());
        Assert.Equal([44L, 55L], s2.LoadPendingDeleteSellerShopIds().OrderBy(x => x).ToArray());
        Assert.Equal(["seller-1"], s2.LoadExportedExcelShopIds());
        Assert.Equal("Thời trang", s2.LoadAutoUploadCategory());

        s2.RemovePendingDeleteSellerShopIds([44]);
        var s3 = new UploadUiState(path);
        Assert.Equal([55L], s3.LoadPendingDeleteSellerShopIds());
        Assert.Equal("Thời trang", s3.LoadAutoUploadCategory());
    }

    [Fact]
    public void MoListShopMatShop_FormDangSuaChuaLuu_GiuLaiVaKhongXepDeleteHub()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "dirty-pm.json"), Path.Combine(_dir, "p-dirty"));
        var uiState = new UploadUiState(null);
        var pm = new FakePmAccountService();
        var acc = pm.SaveAccount(new PmAccountRecord(0, "acc@shop", "pw", "", "", PmLoginType.Subaccount)).Account!;
        pm.PushShopsFromBrowser(acc.Id,
            new PmAccountShopRecord(acc.Id, "keep.store", "Keep", 0, null, "3001", null, null, null),
            new PmAccountShopRecord(acc.Id, "dirty.store", "Dirty", 1, null, "3002", null, null, null));
        Assert.True(store.Save(new SellerAccountsData
        {
            Accounts =
            [
                new SellerAccount { Id = "seller-1", Label = "keep.store", PmAccountId = acc.Id, PmShopLogin = "keep.store", ShopeeShopId = 3001 },
                new SellerAccount { Id = "seller-2", Label = "dirty.store", PmAccountId = acc.Id, PmShopLogin = "dirty.store", ShopeeShopId = 3002 },
            ],
        }, browserChecks: false).Saved);

        var hub = new FakeHub();
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false,
            shopeeShops: hub, uiState: uiState, delay: (_, _) => Task.CompletedTask, pmAccounts: pm);

        // User đang sửa dở form của dirty.store.
        var dirtyForm = vm.Accounts.Single(a => a.Id == "seller-2");
        dirtyForm.WeightGrams = "777";
        Assert.True(vm.IsDirty);

        pm.PushFullShopListFromBrowser(acc.Id,
            new PmAccountShopRecord(acc.Id, "keep.store", "Keep", 0, null, "3001", null, null, null));

        Assert.Equal(2, vm.Accounts.Count);
        Assert.Equal(2, store.Load().Accounts.Count);
        Assert.Empty(uiState.LoadPendingDeleteSellerShopIds());
        Assert.Empty(hub.DeletedSellerShopCalls);
        Assert.Contains("tạm giữ shop \"dirty.store\"", vm.LogText);
    }

    [Fact]
    public async Task FlushPendingHubShopDeletes_UiBatDongBoBeginInvoke_DoiKetQuaKhongXoaNhamShopDangDungHoacQuayLai()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "async-ui.json"), Path.Combine(_dir, "p-async-ui"));
        var uiState = new UploadUiState(null);
        var pm = new FakePmAccountService();
        var acc = pm.SaveAccount(new PmAccountRecord(0, "acc@shop", "pw", "", "", PmLoginType.Subaccount)).Account!;
        pm.PushShopsFromBrowser(acc.Id,
            new PmAccountShopRecord(acc.Id, "inuse.store", "InUse", 0, null, "4001", null, null, null));

        var hub = new FakeHub();
        hub.Shops.AddRange([
            new SellerShopInfo(4001, "InUse", null, null, null, new(), 0),
            new SellerShopInfo(4002, "Returning", null, null, null, new(), 0),
            new SellerShopInfo(4003, "Gone", null, null, null, new(), 0),
        ]);
        var tcs4002 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.OnDeleteSellerShop = sid =>
        {
            if (sid == 4002) return tcs4002.Task;
            hub.Shops.RemoveAll(s => s.ShopId == sid);
            return Task.FromResult(true);
        };

        // Mô phỏng Dispatcher.BeginInvoke bất đồng bộ tuần tự thật (FIFO, trả về ngay, lambda chạy trễ ở luồng pump riêng).
        var queue = new System.Collections.Concurrent.BlockingCollection<Action>();
        var pump = Task.Run(() =>
        {
            foreach (var work in queue.GetConsumingEnumerable())
            {
                Thread.Sleep(5);
                work();
            }
        });
        var asyncUi = new Action<Action>(a => { try { queue.Add(a); } catch (InvalidOperationException) { } });
        try
        {
            var vm = new MainViewModel(store, asyncUi, _ => true, showBrowserFeatures: false,
                shopeeShops: hub, uiState: uiState, delay: (_, _) => Task.CompletedTask, pmAccounts: pm);
            // Chờ InitShopee dựng xong HubShops trên asyncUi.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (vm.HubShops.Count < 3 && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.Equal(3, vm.HubShops.Count);

            // 4001 đang dùng (phải KHÔNG gọi DELETE), 4002 sẽ quay lại giữa lúc DELETE đang bay, 4003 phải bị xoá thật.
            uiState.AddPendingDeleteSellerShopIds([4001, 4002, 4003]);
            var flushing = vm.FlushPendingHubShopDeletesAsync();

            // Chờ tới khi DELETE 4002 bắt đầu bay rồi mới đưa 4002 quay lại.
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (!hub.DeletedSellerShopCalls.Contains(4002) && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.DoesNotContain(4001L, hub.DeletedSellerShopCalls);

            pm.PushShopsFromBrowser(acc.Id,
                new PmAccountShopRecord(acc.Id, "returning.store", "Returning", 1, null, "4002", null, null, null));
            tcs4002.SetResult(true);

            var deleted = await flushing;
            Assert.Equal([4003L], deleted.ToArray());
            Assert.Empty(uiState.LoadPendingDeleteSellerShopIds());
            Assert.DoesNotContain(4001L, hub.DeletedSellerShopCalls);
            Assert.Contains(vm.HubShops, h => h.ShopId == 4001);
            Assert.Contains(vm.HubShops, h => h.ShopId == 4002);
            Assert.DoesNotContain(vm.HubShops, h => h.ShopId == 4003);
        }
        finally
        {
            queue.CompleteAdding();
            await pump;
        }
    }

    private sealed class RecordingMoShopClient(Func<MoShopRequest, MoShopResult> onQuery, Func<MoShopRequest, MoShopResult> onOpen) : IMoShopClient
    {
        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default) => Task.FromResult(onQuery(request));
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default) => Task.FromResult(onOpen(request));
    }
}
