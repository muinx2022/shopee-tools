using System.Net.Http;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>
/// GĐ15 "Shopee Product Man" trên màn "Đồng bộ Shopee", với Hub giả: ghép shop bán ↔ shop check đơn (chọn ô chỉ là chọn tạm, phải bấm "Ghép" +
/// xác nhận mới lưu, mỗi lúc một PUT), số liệu bán + bộ lọc "Không bán được trong" nối đúng vào luật thuần (<see cref="LocSpKhongBanDuoc"/>),
/// bật lọc mà không áp được thì lưới RỖNG kèm lý do, race kết quả sales (một bộ đếm chung + kiểm shop / shop check đơn), cảnh báo dữ liệu +
/// cờ <c>CoCanhBaoDuLieu</c>, cột "Về app" / "Bán gần nhất" / "Số đơn".
/// </summary>
public sealed class MainViewModelProductManTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-productman-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 3, 0, 0, TimeSpan.Zero);

    public MainViewModelProductManTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class FakeShopee : IShopeeShopsService
    {
        public string? HubProblem => null;
        public List<SellerShopInfo> Shops { get; } = [];
        public Dictionary<long, List<SellerShopProduct>> Products { get; } = [];
        public List<SellerShopOrdersShop> OrdersShops { get; } = [];
        public Dictionary<long, SellerShopSalesResponse> Sales { get; } = [];
        public List<(long Shop, long? OrdersShop)> SetCalls { get; } = [];
        public List<(long Shop, int? Days)> SalesCalls { get; } = [];
        public List<CancellationToken> SalesTokens { get; } = [];
        public Exception? SetFails { get; set; }
        public Exception? SalesFails { get; set; }
        public Exception? OrdersShopsFail { get; set; }

        /// <summary>Thay đường đọc sales (vd chặn bằng TaskCompletionSource để dựng race). null = trả <see cref="Sales"/> kèm cửa sổ như Hub thật.</summary>
        public Func<long, int?, Task<SellerShopSalesResponse?>>? SalesHook { get; set; }

        /// <summary>Chặn PUT ghép (để dựng "đang lưu").</summary>
        public Func<Task>? SetHook { get; set; }

        public Task<IReadOnlyList<SellerShopInfo>> ListShopsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SellerShopInfo>>(Shops.ToList());

        /// <summary>Chặn việc đọc SP của một shop (để dựng khoảnh khắc "đã đổi shop mà lượt đọc sales mới chưa bắt đầu").</summary>
        public Func<long, Task>? ProductsGate { get; set; }

        public async Task<IReadOnlyList<SellerShopProduct>> ListProductsAsync(long shopId, CancellationToken ct = default)
        {
            if (ProductsGate is not null) await ProductsGate(shopId);
            return Products.TryGetValue(shopId, out var l) ? l : [];
        }

        public Task<IReadOnlyDictionary<string, long>> ReadSourceSkusAsync(string workbookPath, string sheet, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>());

        public Task<IReadOnlyList<SellerShopOrdersShop>> ListOrdersShopsAsync(CancellationToken ct = default) =>
            OrdersShopsFail is not null ? throw OrdersShopsFail : Task.FromResult<IReadOnlyList<SellerShopOrdersShop>>(OrdersShops.ToList());

        public async Task SetOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default)
        {
            if (SetHook is not null) await SetHook();
            if (SetFails is not null) throw SetFails;
            SetCalls.Add((shopId, ordersShopId));
            // Hub thật lưu → lần đọc sau trả đúng giá trị.
            var i = Shops.FindIndex(s => s.ShopId == shopId);
            if (i >= 0) Shops[i] = Shops[i] with { OrdersShopId = ordersShopId };
        }

        public Task<SellerShopSalesResponse?> GetSalesAsync(long shopId, int? days, CancellationToken ct = default)
        {
            SalesCalls.Add((shopId, days));
            SalesTokens.Add(ct);
            if (SalesHook is not null) return SalesHook(shopId, days);
            if (SalesFails is not null) throw SalesFails;
            return Task.FromResult(Sales.TryGetValue(shopId, out var r) ? r with { WindowDays = days } : null);
        }

        // ── GĐ15 đợt 2: yêu cầu xoá ──
        /// <summary>Yêu cầu xoá mới nhất Hub "đang giữ" (null = chưa có → 404).</summary>
        public SellerShopDeleteRequestInfo? Current { get; set; }
        public int CurrentCalls { get; private set; }
        public Exception? CurrentFails { get; set; }
        public List<(long Shop, List<long> Ids, int Days, string? Mode)> CreateCalls { get; } = [];
        public List<int?> ConfirmedCounts { get; } = [];
        public Exception? CreateFails { get; set; }
        /// <summary>Id mà Hub "loại" lúc tạo (vừa có đơn…): không vào RequestedCount.</summary>
        public HashSet<long> HubExcludes { get; } = [];
        public List<(long Shop, long RequestId)> CancelCalls { get; } = [];
        public Exception? CancelFails { get; set; }

        public Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, int? confirmedCount = null, bool mergeWithPending = false, CancellationToken ct = default)
        {
            CreateCalls.Add((shopId, itemIds.ToList(), days, mode)); ConfirmedCounts.Add(confirmedCount);
            if (CreateFails is not null) throw CreateFails;
            var loai = itemIds.Count(HubExcludes.Contains);
            return Task.FromResult(Current = new SellerShopDeleteRequestInfo(500 + CreateCalls.Count, shopId, "pending", Now, days, itemIds.Count - loai, loai,
                null, null, null, null, null, Mode: mode ?? SellerShopDeleteModes.Unsold, ConfirmedCount: confirmedCount));
        }

        public Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default)
        {
            CurrentCalls++;
            return CurrentFails is not null ? throw CurrentFails : Task.FromResult(Current);
        }

        public Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default)
        {
            CancelCalls.Add((shopId, requestId));
            if (CancelFails is not null) throw CancelFails;
            return Task.FromResult((Current = Current! with { Status = "cancelled", FinishedAt = Now })!);
        }

        public Task<bool> DeleteSellerShopAsync(long shopId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void OpenUrl(string url) { }
    }

    private List<string> _confirms = [];

    /// <summary>Việc chạy NGAY khi hộp xác nhận mở (dựng "Làm mới / đổi shop lúc hộp xác nhận đang mở").</summary>
    private Action? _onConfirm;

    /// <summary>Độ trễ giả mặc định: xong ngay (debounce không làm chậm test). Test debounce tiêm <see cref="ManualDelay"/>.</summary>
    private MainViewModel NewVm(FakeShopee shopee, bool confirm = true, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _confirms = [];
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        return new MainViewModel(store, a => a(), q => { _confirms.Add(q); _onConfirm?.Invoke(); return confirm; }, showBrowserFeatures: false, shopeeShops: shopee, now: () => Now,
            delay: delay ?? ((_, _) => Task.CompletedTask));
    }

    /// <summary>Độ trễ điều khiển được: mỗi lần gọi là một việc đang chờ (huỷ theo token), test chủ động cho xong.</summary>
    private sealed class ManualDelay
    {
        public List<(TimeSpan Wait, TaskCompletionSource Done, CancellationToken Ct)> Pending { get; } = [];

        public Task Delay(TimeSpan wait, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => tcs.TrySetCanceled(ct));
            Pending.Add((wait, tcs, ct));
            return tcs.Task;
        }
    }

    private static SellerShopInfo Shop(long id, string name, long? ordersShop = null) =>
        new(id, name, null, Now, ["live", "draft"], new() { ["live"] = 5 }, 0, 0, ordersShop);

    /// <param name="veApp"><c>FirstSeenAt</c> — ngày về app, mốc tuổi của luật lọc.</param>
    /// <param name="shopeeCreated"><c>CreatedAt</c> của Shopee — luật lọc KHÔNG dùng.</param>
    private static SellerShopProduct P(long id, string status = "live", DateTimeOffset? veApp = null, bool gone = false, DateTimeOffset? shopeeCreated = null) =>
        new(id, "SP " + id, "B" + id, status, 100000, 100000, 5, null, null, Now, gone ? Now : null, shopeeCreated, null, veApp);

    private static readonly DateTimeOffset Cu = Now.AddDays(-100);

    /// <summary>Số liệu bán mặc định: dữ liệu đơn tin được (phủ đủ, vừa đẩy, không khoảng trống lớn, khớp tốt).</summary>
    private static SellerShopSalesResponse TinCay(IEnumerable<SellerShopSaleItem> items, DateTimeOffset? ordersFrom = null) =>
        new(1, ordersFrom ?? Cu.AddDays(-30), items.ToList(), Now, Now.AddHours(-1), new SellerShopOrderGap(Now.AddDays(-3), Now), new SellerShopOrderMatch(100, 90, 80));

    /// <summary>Shop 7 đã ghép shop check đơn 1, có SP: 1 ra (chưa có đơn), 2 không ra (bán 2 ngày trước), 3 ra (bán 45 ngày trước),
    /// 4 không SKU, 5 nháp, 6 đã mất.</summary>
    private static FakeShopee ShopDaGhep(DateTimeOffset? ordersFrom = null)
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy", ordersShop: 1));
        f.OrdersShops.Add(new SellerShopOrdersShop(1, "check-don-7", "cd7"));
        f.Products[7] = [P(1, veApp: Cu), P(2, veApp: Cu), P(3, veApp: Cu), P(4, veApp: Cu), P(5, "draft", Cu), P(6, veApp: Cu, gone: true)];
        f.Sales[7] = TinCay([new(1, null, 0), new(2, Now.AddDays(-2), 4), new(3, Now.AddDays(-45), 1), new(4, null, 0, NoSku: true), new(5, null, 0)], ordersFrom);
        return f;
    }

    private static async Task<MainViewModel> MoShop(MainViewModel vm, long shopId)
    {
        await vm.RefreshShopeeShopsAsync();
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == shopId);
        await vm.RefreshShopeeProductsAsync();
        vm.IsShopeeTabAll = true;                                   // các test dưới viết cho tab "Tất cả" (mặc định mới là "Đang hoạt động" — có test riêng)
        return vm;
    }

    // ─────────────── dòng tóm tắt "Đang hoạt động: x/y" (số Shopee báo qua Hub) + tab mặc định ───────────────

    [Fact]
    public async Task TomTat_CoSoShopeeBao_HienXSlashY_VaTooltipGio()
    {
        var f = ShopDaGhep();
        var luc = new DateTimeOffset(2026, 12, 3, 8, 5, 0, TimeSpan.Zero);
        f.OrdersShops[0] = new SellerShopOrdersShop(1, "check-don-7", "cd7", 2996, 3000, luc);
        var vm = await MoShop(NewVm(f), 7);

        var h = vm.SelectedHubShop!;
        Assert.StartsWith("Đang hoạt động: 2.996/3.000 · Bản nháp 0 · Không còn 0", h.CountsText);
        Assert.Equal($"Số Shopee báo lúc {luc.ToLocalTime():dd/MM HH:mm} (app check đơn)", h.CountsTooltip);
    }

    [Fact]
    public async Task TomTat_ChuaCoSo_HoacChuaGhep_QuayVeSoHubDem()
    {
        var f = ShopDaGhep();                                                  // shop check đơn có, nhưng chưa báo số
        var vm = await MoShop(NewVm(f), 7);
        Assert.StartsWith("Đang hoạt động 5 · Bản nháp 0", vm.SelectedHubShop!.CountsText);
        Assert.Equal("", vm.SelectedHubShop.CountsTooltip);

        var g = ShopDaGhep();
        g.Shops[0] = Shop(7, "Shop Bảy");                                      // chưa ghép: số của shop check đơn không được dùng
        g.OrdersShops[0] = new SellerShopOrdersShop(1, "check-don-7", "cd7", 10, 20, Now);
        var vm2 = await MoShop(NewVm(g), 7);
        Assert.StartsWith("Đang hoạt động 5 ·", vm2.SelectedHubShop!.CountsText);
    }

    [Fact]
    public async Task TomTat_ChiCoSoSp_KhongHanMuc_VaGhepDoiThiCapNhat()
    {
        var f = ShopDaGhep();
        f.OrdersShops[0] = new SellerShopOrdersShop(1, "check-don-7", "cd7", 1234, null, Now);
        var vm = await MoShop(NewVm(f), 7);
        Assert.StartsWith("Đang hoạt động: 1.234 ·", vm.SelectedHubShop!.CountsText);

        await vm.SaveOrdersShopAsync(vm.SelectedHubShop!, null);                // bỏ ghép → quay về số Hub đếm
        Assert.StartsWith("Đang hoạt động 5 ·", vm.SelectedHubShop!.CountsText);
    }

    [Fact]
    public void DinhDangHoatDong_Thuan()
    {
        Assert.Equal("Đang hoạt động: 2.996/3.000", HubShopRow.DinhDangHoatDong(2996, 3000, 5));
        Assert.Equal("Đang hoạt động: 0/3.000", HubShopRow.DinhDangHoatDong(0, 3000, 5));
        Assert.Equal("Đang hoạt động: 12", HubShopRow.DinhDangHoatDong(12, null, 5));
        Assert.Equal("Đang hoạt động 5", HubShopRow.DinhDangHoatDong(null, 3000, 5));
    }

    [Fact]
    public async Task TabMacDinh_DangHoatDong_QuayLaiKhiDoiShop_GiuKhiLamMoiCungShop()
    {
        var f = ShopDaGhep();
        f.Shops.Add(Shop(8, "Shop Tám"));
        f.Products[8] = [P(21), P(22, "draft")];
        var vm = NewVm(f);
        Assert.True(vm.IsShopeeTabLive);                                        // vừa mở app
        await vm.RefreshShopeeShopsAsync();
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 7);
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal([1L, 2, 3, 4], vm.ShopeeProducts.Select(r => r.ItemId));   // 5 là nháp, 6 đã mất

        vm.IsShopeeTabAll = true;
        await vm.RefreshShopeeProductsAsync();                                  // làm mới cùng shop: giữ tab
        Assert.True(vm.IsShopeeTabAll);

        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);            // đổi shop: về "Đang hoạt động"
        await vm.RefreshShopeeProductsAsync();
        Assert.True(vm.IsShopeeTabLive);
        Assert.Equal([21L], vm.ShopeeProducts.Select(r => r.ItemId));
    }

    // ─────────────── ghép shop: chọn tạm, nút Ghép, xác nhận ───────────────

    [Fact]
    public async Task ChuaGhep_GoiYTenTrung_KhongTuLuu_DungGoiYPhaiXacNhanMoiLuu()
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy"));
        f.OrdersShops.Add(new SellerShopOrdersShop(1, "shop   BẢY", null));
        f.OrdersShops.Add(new SellerShopOrdersShop(2, "khác", null));
        f.Products[7] = [P(1, veApp: Cu)];
        var vm = await MoShop(NewVm(f, confirm: false), 7);

        Assert.Equal(1, vm.SuggestedOrdersShop!.Id);
        Assert.Null(vm.PickedOrdersShop);
        Assert.Contains("Gợi ý", vm.OrdersLinkText);
        Assert.Empty(f.SetCalls);                                   // chỉ gợi ý, không lưu
        Assert.Empty(f.SalesCalls);                                 // chưa ghép: không hỏi số liệu bán
        Assert.False(vm.CanUseUnsoldFilter);

        await vm.UseSuggestedOrdersShopCommand.ExecuteAsync(null);  // user bấm "Dùng gợi ý" nhưng KHÔNG xác nhận
        Assert.Empty(f.SetCalls);
        var hoi = Assert.Single(_confirms);
        Assert.Contains("Shop Bảy", hoi);
        Assert.Contains("shop   BẢY", hoi);
        Assert.Contains("mọi máy", hoi);

        var vm2 = await MoShop(NewVm(f, confirm: true), 7);          // phiên khác, lần này xác nhận
        await vm2.UseSuggestedOrdersShopCommand.ExecuteAsync(null);

        Assert.Equal([(7L, (long?)1)], f.SetCalls);
        Assert.Equal(1, vm2.SelectedHubShop!.OrdersShopId);
        Assert.Equal(1, vm2.PickedOrdersShop!.Id);
        Assert.Null(vm2.SuggestedOrdersShop);
        Assert.Equal([7L], f.SalesCalls.Select(c => c.Shop));       // ghép xong thì đọc số liệu bán
    }

    [Fact]
    public async Task ChonONhieuShop_KhongGoiY_ChiLaChonTam_BamGhepRoiXacNhanMoiLuu()
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy"));
        f.OrdersShops.Add(new SellerShopOrdersShop(1, "shop bảy", null));
        f.OrdersShops.Add(new SellerShopOrdersShop(2, "x", "SHOP BẢY"));
        var vm = await MoShop(NewVm(f), 7);
        Assert.Null(vm.SuggestedOrdersShop);
        Assert.Contains("Chưa ghép", vm.OrdersLinkText);
        Assert.False(vm.UseSuggestedOrdersShopCommand.CanExecute(null));
        Assert.False(vm.LinkOrdersShopCommand.CanExecute(null));    // chưa chọn gì

        vm.PickedOrdersShop = vm.OrdersShops.Single(o => o.Id == 2);   // đổi ô: chỉ chọn tạm
        await Task.Delay(50);
        Assert.Empty(f.SetCalls);
        Assert.Null(vm.SelectedHubShop!.OrdersShopId);
        Assert.True(vm.LinkOrdersShopCommand.CanExecute(null));

        await vm.LinkOrdersShopCommand.ExecuteAsync(null);

        Assert.Equal([(7L, (long?)2)], f.SetCalls);
        Assert.Contains("Ghép \"Shop Bảy\" với", Assert.Single(_confirms));
        Assert.Equal(2, vm.SelectedHubShop.OrdersShopId);
        Assert.False(vm.LinkOrdersShopCommand.CanExecute(null));   // đã trùng giá trị đã lưu
    }

    [Fact]
    public async Task KhongXacNhan_KhongLuu_OChonTamGiuNguyen()
    {
        var f = ShopDaGhep();
        f.OrdersShops.Add(new SellerShopOrdersShop(2, "khác", null));
        var vm = await MoShop(NewVm(f, confirm: false), 7);
        vm.PickedOrdersShop = vm.OrdersShops.Single(o => o.Id == 2);

        await vm.LinkOrdersShopCommand.ExecuteAsync(null);

        Assert.Empty(f.SetCalls);
        Assert.Equal(1, vm.SelectedHubShop!.OrdersShopId);
        Assert.Equal(2, vm.PickedOrdersShop!.Id);
        Assert.Single(_confirms);
    }

    [Fact]
    public async Task HubTuChoiGhep_BaoLoi_OChonQuayVeGiaTriDaLuu_NutDungDuoc()
    {
        var f = ShopDaGhep();
        f.OrdersShops.Add(new SellerShopOrdersShop(2, "khác", null));
        var vm = await MoShop(NewVm(f), 7);
        Assert.Equal(1, vm.PickedOrdersShop!.Id);
        f.SetFails = new HttpRequestException("Hub từ chối ghép shop (400 orders-shop-not-found).");

        await vm.SaveOrdersShopAsync(vm.SelectedHubShop!, vm.OrdersShops.Single(o => o.Id == 2));

        Assert.Contains("Không lưu được ghép shop", vm.OrdersShopError);
        Assert.Equal(1, vm.SelectedHubShop!.OrdersShopId);
        Assert.Equal(1, vm.PickedOrdersShop!.Id);
        Assert.False(vm.IsSavingOrdersShop);
    }

    [Fact]
    public async Task DangLuu_MoiLucMotPut_CacNutMo_LuuXongDungLai()
    {
        var f = ShopDaGhep();
        f.OrdersShops.Add(new SellerShopOrdersShop(2, "khác", null));
        var cho = new TaskCompletionSource();
        var vm = await MoShop(NewVm(f), 7);
        f.SetHook = () => cho.Task;
        vm.PickedOrdersShop = vm.OrdersShops.Single(o => o.Id == 2);

        var dang = vm.LinkOrdersShopCommand.ExecuteAsync(null);      // PUT đầu tiên, đang chờ Hub

        Assert.True(vm.IsSavingOrdersShop);
        Assert.False(vm.LinkOrdersShopCommand.CanExecute(null));
        Assert.False(vm.UseSuggestedOrdersShopCommand.CanExecute(null));
        Assert.False(vm.ClearOrdersShopCommand.CanExecute(null));
        var hai = vm.SaveOrdersShopAsync(vm.SelectedHubShop!, null);   // PUT thứ hai bị chặn ngay: trả về xong liền, không chờ / không gọi Hub
        Assert.True(hai.IsCompletedSuccessfully);
        Assert.Empty(f.SetCalls);

        cho.SetResult();
        await dang;

        Assert.Equal([(7L, (long?)2)], f.SetCalls);
        Assert.False(vm.IsSavingOrdersShop);
        Assert.True(vm.ClearOrdersShopCommand.CanExecute(null));
    }

    [Fact]
    public async Task BoGhep_PhaiXacNhan_ThiOLocMo_KhongConLoc()
    {
        var vm = await MoShop(NewVm(ShopDaGhep()), 7);
        vm.UnsoldFilterOn = true;
        Assert.True(vm.CanUseUnsoldFilter);

        await vm.ClearOrdersShopCommand.ExecuteAsync(null);

        Assert.Contains("Bỏ ghép", Assert.Single(_confirms));
        Assert.Null(vm.SelectedHubShop!.OrdersShopId);
        Assert.False(vm.CanUseUnsoldFilter);
        Assert.True(vm.UnsoldControlsEnabled);                      // lọc đang bật: còn tắt được
        Assert.Empty(vm.ShopeeProducts);                            // bật lọc mà không áp được → rỗng, không hiện toàn bộ
        Assert.Contains("chưa ghép shop bên check đơn", vm.UnsoldSummary);
    }

    // ─────────────── lọc bật mà không áp được: lưới RỖNG + lý do ───────────────

    [Fact]
    public async Task ChuaGhep_BatLoc_LuoiRong_KemLyDo_TatLocThiNhuCu()
    {
        var f = ShopDaGhep();
        f.Shops[0] = Shop(7, "Shop Bảy");                          // Hub chưa ghép
        var vm = await MoShop(NewVm(f), 7);
        Assert.Equal(5, vm.ShopeeProducts.Count);
        Assert.False(vm.UnsoldControlsEnabled);                     // chưa ghép, lọc tắt: ô mờ
        Assert.Contains("Chưa ghép shop bên check đơn", vm.UnsoldDisabledHint);

        vm.UnsoldFilterOn = true;

        Assert.Empty(vm.ShopeeProducts);
        Assert.Equal("Chưa có số liệu bán — không lọc được: chưa ghép shop bên check đơn.", vm.UnsoldSummary);
        Assert.True(vm.CoCanhBaoDuLieu);
        Assert.True(vm.UnsoldControlsEnabled);

        vm.UnsoldFilterOn = false;
        Assert.Equal(5, vm.ShopeeProducts.Count);
        Assert.Equal("", vm.UnsoldSummary);
        Assert.False(vm.CoCanhBaoDuLieu);
    }

    [Fact]
    public async Task DaGhepNhungHubBao409_BatLoc_LuoiRongKemLyDo()
    {
        var f = ShopDaGhep();
        f.Sales.Clear();                                           // GetSalesAsync → null (Hub 409)
        var vm = await MoShop(NewVm(f), 7);

        vm.UnsoldFilterOn = true;

        Assert.False(vm.CanUseUnsoldFilter);
        Assert.Empty(vm.ShopeeProducts);
        Assert.Contains("Hub báo shop chưa ghép", vm.UnsoldSummary);
    }

    [Fact]
    public async Task KhongDocDuocSoLieuBan_TatLocThiManVanDung_BatLocThiRongKemLyDo()
    {
        var f = ShopDaGhep();
        f.SalesFails = new HttpRequestException("503");
        var vm = await MoShop(NewVm(f), 7);

        Assert.Equal(5, vm.ShopeeProducts.Count);
        Assert.False(vm.CanUseUnsoldFilter);
        Assert.Contains("Chưa lọc được: không đọc được số liệu bán từ Hub", vm.UnsoldDisabledHint);

        vm.UnsoldFilterOn = true;

        Assert.Empty(vm.ShopeeProducts);
        Assert.Contains("không lọc được: không đọc được số liệu bán từ Hub: 503", vm.UnsoldSummary);
    }

    [Fact]
    public async Task DangDocSoLieuBan_BatLoc_RongKemLyDo_DocXongThiHienKetQua()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        var cho = new TaskCompletionSource<SellerShopSalesResponse?>();
        f.SalesHook = (_, _) => cho.Task;
        var dang = vm.RefreshShopeeProductsAsync();                // đọc lại: SP xong ngay, sales đang chờ Hub
        vm.UnsoldFilterOn = true;

        Assert.Empty(vm.ShopeeProducts);
        Assert.Contains("đang đọc số liệu bán từ Hub", vm.UnsoldSummary);
        Assert.False(vm.CanUseUnsoldFilter);

        cho.SetResult(f.Sales[7] with { WindowDays = 30 });
        await dang;

        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.True(vm.CanUseUnsoldFilter);
    }

    [Fact]
    public async Task HubCuKhongTraCuaSo_BatLoc_RongKemLyDoHubCu()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        f.SalesHook = (_, _) => Task.FromResult<SellerShopSalesResponse?>(f.Sales[7]);   // không có WindowDays như Hub chưa cập nhật
        await vm.RefreshShopeeProductsAsync();

        vm.UnsoldFilterOn = true;

        Assert.Empty(vm.ShopeeProducts);
        Assert.Contains("Hub cũ", vm.UnsoldSummary);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("3651")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task Loc_TuNhapSai_RongKemLyDo(string text)
    {
        var vm = await MoShop(NewVm(ShopDaGhep()), 7);
        vm.UnsoldFilterOn = true;
        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days is null);

        vm.UnsoldCustomDays = text;

        Assert.Contains("số ngày không hợp lệ", vm.UnsoldSummary);
        Assert.Empty(vm.ShopeeProducts);
    }

    // ─────────────── lọc ───────────────

    [Fact]
    public async Task Loc_1Thang_RaDungSp_DongTong_DemKhongSku_CotMoi()
    {
        var vm = await MoShop(NewVm(ShopDaGhep()), 7);
        Assert.Equal([1L, 2, 3, 4, 5], vm.ShopeeProducts.Select(r => r.ItemId));      // tắt lọc: như cũ

        vm.UnsoldFilterOn = true;                                                    // mặc định 1 tháng = 30 ngày

        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal("2 / 4 SP đang hoạt động không bán được trong 30 ngày · 1 SP không có SKU — không xét", vm.UnsoldSummary);
        Assert.Equal("", vm.UnsoldWarning);
        Assert.False(vm.CoCanhBaoDuLieu);
        var r3 = vm.ShopeeProducts.Single(r => r.ItemId == 3);
        Assert.Equal((MainViewModel.DayText(Now.AddDays(-45)), "1", MainViewModel.DayText(Cu)), (r3.LastSold, r3.OrderCount, r3.VeApp));
        Assert.Equal("chưa có đơn", vm.ShopeeProducts.Single(r => r.ItemId == 1).LastSold);

        vm.UnsoldFilterOn = false;
        Assert.Equal([1L, 2, 3, 4, 5], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal("", vm.UnsoldSummary);
        Assert.Equal("không có SKU", vm.ShopeeProducts.Single(r => r.ItemId == 4).LastSold);
        Assert.Equal("", vm.ShopeeProducts.Single(r => r.ItemId == 4).OrderCount);
    }

    [Fact]
    public async Task Loc_DoiMocThang_VaTuNhap_DocLaiSoLieuTheoCuaSoMoi_VaDoiKetQua()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;
        Assert.Equal([(7L, (int?)30)], f.SalesCalls.Distinct());                     // lúc mở shop đọc theo mốc 30 ngày

        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days == 90);                // 3 tháng: SP 3 bán 45 ngày trước → có bán
        Assert.Equal(90, f.SalesCalls.Last().Days);                                  // Hub tính khoảng trống / tỉ lệ khớp theo cửa sổ mới
        Assert.Equal([1L], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Contains("trong 90 ngày", vm.UnsoldSummary);

        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days is null);              // Tự nhập (mặc định "90": cùng cửa sổ, không đọc lại)
        var truoc = f.SalesCalls.Count;
        Assert.True(vm.IsUnsoldCustom);
        vm.UnsoldCustomDays = "40";
        Assert.Equal(40, f.SalesCalls.Last().Days);
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Contains("trong 40 ngày", vm.UnsoldSummary);
        vm.UnsoldCustomDays = "44";                                                  // bán 45 ngày trước: vẫn cũ hơn 44
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.UnsoldCustomDays = "45";                                                  // biên: bán đúng 45 ngày trước → còn tính là có bán
        Assert.Equal([1L], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.True(f.SalesCalls.Count > truoc);
    }

    [Fact]
    public async Task Loc_TatLoc_DoiMoc_KhongDocLaiSoLieu_BatLaiMoiDoc()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        var n = f.SalesCalls.Count;

        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days == 180);                // lọc đang tắt
        Assert.Equal(n, f.SalesCalls.Count);

        vm.UnsoldFilterOn = true;                                                    // bật: cửa sổ khác dữ liệu đang có → đọc lại
        Assert.Equal(180, f.SalesCalls.Last().Days);
        Assert.True(vm.CanUseUnsoldFilter);
    }

    [Fact]
    public async Task Loc_ChongLenTabVaOTim()
    {
        var vm = await MoShop(NewVm(ShopDaGhep()), 7);
        vm.UnsoldFilterOn = true;

        vm.ShopeeNameFilter = "SP 3";
        Assert.Equal([3L], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.ShopeeNameFilter = "";
        vm.IsShopeeTabDraft = true;                                                  // 2026-12-11: lọc "không bán được" CHỈ áp ở tab Đang hoạt động / Tất cả — tab Bản nháp vẫn hiện nháp
        Assert.NotEmpty(vm.ShopeeProducts);
        Assert.All(vm.ShopeeProducts, r => Assert.False(r.CanSelect));              // và nháp không bao giờ tick xoá được
        vm.IsShopeeTabLive = true;
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
    }

    [Fact]
    public async Task Tuoi_ChiTinhTheoNgayVeApp_CreatedAtCuNhungMoiVeAppThiKhongLocRa()
    {
        var f = ShopDaGhep();
        f.Products[7] = [P(1, veApp: Now.AddDays(-2), shopeeCreated: Cu),               // tạo trên Shopee từ lâu, mới về app 2 ngày → chưa đủ tuổi
                         P(2, veApp: Cu, shopeeCreated: Now.AddDays(-1)),               // tạo hôm qua theo Shopee, về app đã 100 ngày → đủ tuổi
                         P(3, veApp: null, shopeeCreated: Cu)];                         // không biết ngày về app → không lọc ra
        f.Sales[7] = TinCay([new(1, null, 0), new(2, null, 0), new(3, null, 0)]);
        var vm = await MoShop(NewVm(f), 7);

        vm.UnsoldFilterOn = true;

        Assert.Equal([2L], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.UnsoldFilterOn = false;
        Assert.Equal([MainViewModel.DayText(Now.AddDays(-2)), MainViewModel.DayText(Cu), ""], vm.ShopeeProducts.Select(r => r.VeApp));   // cột "Về app"
    }

    [Fact]
    public async Task CoDonNhungKhongRoGio_KhongLocRa_DemRieng_CotGhiKhongRoGio()
    {
        var f = ShopDaGhep();
        f.Sales[7] = TinCay([new(1, null, 0), new(2, Now.AddDays(-2), 4), new(3, null, 2), new(4, null, 0, NoSku: true), new(5, null, 0)]);
        var vm = await MoShop(NewVm(f), 7);

        vm.UnsoldFilterOn = true;

        Assert.Equal([1L], vm.ShopeeProducts.Select(r => r.ItemId));                 // SP 3 có 2 đơn không rõ giờ → không lọc ra
        Assert.Equal("1 / 4 SP đang hoạt động không bán được trong 30 ngày · 1 SP không có SKU — không xét · 1 SP có đơn nhưng không rõ giờ — không xét",
            vm.UnsoldSummary);
        vm.UnsoldFilterOn = false;
        var r3 = vm.ShopeeProducts.Single(r => r.ItemId == 3);
        Assert.Equal(("không rõ giờ", "2"), (r3.LastSold, r3.OrderCount));
    }

    // ─────────────── cảnh báo dữ liệu + cờ ───────────────

    [Fact]
    public async Task CanhBao_ChuaDayDon_KhoangTrong_TiLeKhopThap_GomVaoMotCo_TatLocThiCoTat()
    {
        var f = ShopDaGhep();
        var items = f.Sales[7].Items;
        f.Sales[7] = new SellerShopSalesResponse(1, Cu.AddDays(-30), items, Now, Now.AddDays(-9),          // đúng như màn lọc đợt 1: LongestGap có đoạn cuối tới bây giờ, KHÔNG trường nào của vòng sửa 2
            new SellerShopOrderGap(Now.AddDays(-9), Now), new SellerShopOrderMatch(40, 40, 10));
        var vm = await MoShop(NewVm(f), 7);
        Assert.False(vm.CoCanhBaoDuLieu);                          // lọc tắt: chưa có cờ

        vm.UnsoldFilterOn = true;

        var dong = vm.UnsoldWarning.Split('\n');
        Assert.Equal(3, dong.Length);
        Assert.StartsWith($"Shop check đơn chưa đẩy đơn lên Hub từ {MainViewModel.DayText(Now.AddDays(-9))}", dong[0]);
        Assert.StartsWith($"Từ {Now.AddDays(-9).ToLocalTime():dd/MM/yyyy} đến {Now.ToLocalTime():dd/MM/yyyy} không có đơn nào trên Hub — có thể app check đơn đã ngừng chạy.", dong[1]);   // y như trước GĐ15 đợt 2
        Assert.Equal("Chỉ 25% đơn của shop check đơn khớp SP của shop này (10/40 đơn) — có thể ghép nhầm shop.", dong[2]);
        Assert.True(vm.CoCanhBaoDuLieu);
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));   // đợt 1 chỉ hiện cảnh báo, không chặn

        vm.UnsoldFilterOn = false;
        Assert.False(vm.CoCanhBaoDuLieu);
        Assert.Equal("", vm.UnsoldWarning);
    }

    [Fact]
    public async Task CanhBao_DuLieuTot_KhongCo_VaDonMoiCoTuSauMocVaChuaCoDon()
    {
        var vm = await MoShop(NewVm(ShopDaGhep(ordersFrom: Now.AddDays(-10))), 7);
        vm.UnsoldFilterOn = true;
        Assert.Equal($"Đơn của shop này mới có từ {MainViewModel.DayText(Now.AddDays(-10))} — SP lọc ra có thể đã bán trước ngày đó.", vm.UnsoldWarning);
        Assert.True(vm.CoCanhBaoDuLieu);

        var f = ShopDaGhep();
        f.Sales[7] = f.Sales[7] with { OrdersFrom = null };
        var vm2 = await MoShop(NewVm(f), 7);
        vm2.UnsoldFilterOn = true;
        Assert.StartsWith("Shop check đơn chưa có đơn nào trên Hub", vm2.UnsoldWarning);
    }

    // ─────────────── race kết quả sales ───────────────

    [Fact]
    public async Task Race_LuotCuVeSau_BiBo_KhongDeLenSoLieuMoi()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;
        var cu = new TaskCompletionSource<SellerShopSalesResponse?>();
        f.SalesHook = (shop, days) => days == 90 ? cu.Task : Task.FromResult<SellerShopSalesResponse?>(f.Sales[7] with { WindowDays = days });

        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days == 90);                // lượt A: mốc 90, đang chờ
        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days is null);              // chuyển "Tự nhập" (mặc định 90 — cùng cửa sổ, không đọc lại)
        vm.UnsoldCustomDays = "40";                                                  // lượt B: mốc 40, xong ngay
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));

        cu.SetResult(f.Sales[7] with { WindowDays = 90, Items = [new(1, Now, 9), new(2, Now, 9), new(3, Now, 9), new(4, Now, 9), new(5, Now, 9)] });
        await Task.Delay(30);

        Assert.True(vm.CanUseUnsoldFilter);
        Assert.Contains("trong 40 ngày", vm.UnsoldSummary);                          // số liệu 90 ngày về trễ KHÔNG ghi đè
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal("chưa có đơn", vm.ShopeeProducts.Single(r => r.ItemId == 1).LastSold);
    }

    [Fact]
    public async Task Race_PhanHoiCuaShopCheckDonKhac_BiBo_BaoLoi()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;
        f.SalesHook = (_, days) => Task.FromResult<SellerShopSalesResponse?>(f.Sales[7] with { OrdersShopId = 99, WindowDays = days });

        await vm.RefreshShopeeProductsAsync();

        Assert.False(vm.CanUseUnsoldFilter);
        Assert.Empty(vm.ShopeeProducts);
        Assert.Contains("Hub trả số liệu của shop check đơn 99 nhưng app đang ghép 1", vm.UnsoldSummary);
    }

    [Fact]
    public async Task Race_DoiShopKhiDangDoc_PhanHoiCuaShopTruocBiBo()
    {
        var f = ShopDaGhep();
        f.Shops.Add(Shop(8, "Shop Tám"));
        f.Products[8] = [P(21, veApp: Cu)];
        var vm = await MoShop(NewVm(f), 7);
        var cho = new TaskCompletionSource<SellerShopSalesResponse?>();
        f.SalesHook = (_, _) => cho.Task;
        var dang = vm.RefreshShopeeProductsAsync();                                  // shop 7 đang đọc sales

        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);                 // đổi sang shop 8 (chưa ghép)
        await vm.RefreshShopeeProductsAsync();
        cho.SetResult(new SellerShopSalesResponse(1, Cu, [new(21, Now, 5)], WindowDays: 30));   // số liệu shop 7 về trễ, vô tình có itemId 21
        await dang;

        Assert.Equal([21L], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal("", vm.ShopeeProducts[0].LastSold);                              // không nhận số liệu của shop khác
        Assert.False(vm.CanUseUnsoldFilter);
    }

    [Fact]
    public async Task Race_GhepXongKhiLuotDocCuConChay_SoLieuCuBiBo()
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy", ordersShop: 1));
        f.OrdersShops.Add(new SellerShopOrdersShop(1, "a", null));
        f.OrdersShops.Add(new SellerShopOrdersShop(2, "b", null));
        f.Products[7] = [P(1, veApp: Cu)];
        var vm = await MoShop(NewVm(f), 7);
        var cu = new TaskCompletionSource<SellerShopSalesResponse?>();
        f.SalesHook = (_, _) => cu.Task;
        var dang = vm.RefreshShopeeProductsAsync();                                  // đọc sales theo shop check đơn 1, đang chờ
        f.SalesHook = (_, days) => Task.FromResult<SellerShopSalesResponse?>(
            new SellerShopSalesResponse(2, Cu.AddDays(-10), [new(1, Now.AddDays(-1), 3)], WindowDays: days));

        await vm.SaveOrdersShopAsync(vm.SelectedHubShop!, vm.OrdersShops.Single(o => o.Id == 2));   // ghép sang shop 2 → đọc lại
        cu.SetResult(new SellerShopSalesResponse(1, Cu, [new(1, null, 0)], WindowDays: 30));        // số liệu của lần ghép cũ về trễ
        await dang;

        Assert.Equal("3", vm.ShopeeProducts.Single().OrderCount);                      // giữ số liệu của shop check đơn 2
        Assert.True(vm.CanUseUnsoldFilter);
    }

    // ─────────────── danh sách shop check đơn không tải được ───────────────

    [Fact]
    public async Task DanhSachShopCheckDonLoi_DaGhep_BaoKhongTaiDuoc_KhongBaoKhongConTrongDanhSach()
    {
        var f = ShopDaGhep();
        f.OrdersShopsFail = new HttpRequestException("404");
        var vm = await MoShop(NewVm(f), 7);

        Assert.Contains("chưa tải được danh sách shop check đơn", vm.OrdersLinkText);
        Assert.DoesNotContain("không còn trong danh sách", vm.OrdersLinkText);
        Assert.Contains("Không đọc được danh sách shop bên check đơn", vm.OrdersShopError);
        Assert.Null(vm.PickedOrdersShop);
    }

    [Fact]
    public async Task DanhSachShopCheckDonLoi_ChuaGhep_KhongGoiY_BaoKhongTaiDuoc_TaiLaiDuocThiGoiY()
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy"));
        f.OrdersShops.Add(new SellerShopOrdersShop(1, "shop bảy", null));
        f.OrdersShopsFail = new HttpRequestException("503");
        var vm = await MoShop(NewVm(f), 7);
        Assert.Null(vm.SuggestedOrdersShop);
        Assert.Contains("chưa tải được danh sách shop check đơn", vm.OrdersLinkText);

        f.OrdersShopsFail = null;
        await vm.RefreshShopeeShopsAsync();                                           // tải lại thành công

        Assert.Equal(1, vm.SuggestedOrdersShop!.Id);
        Assert.Equal("", vm.OrdersShopError);
    }

    [Fact]
    public async Task DanhSachShopCheckDonOk_ShopDaGhepKhongConTrongDanhSach_VanBaoKhongCon()
    {
        var f = ShopDaGhep();
        f.OrdersShops.Clear();
        var vm = await MoShop(NewVm(f), 7);

        Assert.Contains("không còn trong danh sách của Hub", vm.OrdersLinkText);
    }

    [Fact]
    public async Task DoiShop_XoaSoLieuBanCu_KhongLoSangShopKhac()
    {
        var f = ShopDaGhep();
        f.Shops.Add(Shop(8, "Shop Tám"));
        f.Products[8] = [P(21, veApp: Cu)];
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;
        Assert.Equal(2, vm.ShopeeProducts.Count);

        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);
        await vm.RefreshShopeeProductsAsync();

        Assert.False(vm.CanUseUnsoldFilter);
        Assert.Empty(vm.ShopeeProducts);                                              // lọc còn bật mà shop 8 chưa ghép: rỗng kèm lý do
        Assert.Contains("chưa ghép shop bên check đơn", vm.UnsoldSummary);
        vm.UnsoldFilterOn = false;
        Assert.Equal([21L], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal("", vm.ShopeeProducts[0].LastSold);
    }

    // ─────────────── debounce + huỷ lượt đọc sales (G) ───────────────

    [Fact]
    public async Task TuNhap_GoLienNhieuLan_ChiDocMotLanSauDebounce_LuotGoDoBiHuyKhongGoiHub()
    {
        var f = ShopDaGhep();
        var cho = new ManualDelay();
        var vm = await MoShop(NewVm(f, delay: cho.Delay), 7);
        vm.UnsoldFilterOn = true;
        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days is null);              // "Tự nhập" mặc định 90: chuyển mốc → đọc ngay, không debounce
        Assert.Empty(cho.Pending);
        var truoc = f.SalesCalls.Count;

        vm.UnsoldCustomDays = "4";
        vm.UnsoldCustomDays = "40";                                                  // gõ tiếp trước khi hết debounce

        Assert.Equal(2, cho.Pending.Count);
        Assert.All(cho.Pending, d => Assert.Equal(TimeSpan.FromMilliseconds(MainViewModel.DebounceDocSoLieuBanMs), d.Wait));
        Assert.Equal(400, MainViewModel.DebounceDocSoLieuBanMs);
        Assert.True(cho.Pending[0].Ct.IsCancellationRequested);                      // lượt gõ "4" bị huỷ khi bắt đầu lượt "40"
        Assert.Equal(truoc, f.SalesCalls.Count);                                     // chưa gọi Hub lần nào trong lúc đợi
        Assert.Empty(vm.ShopeeProducts);                                             // đang đợi: lưới rỗng kèm lý do
        Assert.Contains("đang đọc số liệu bán", vm.UnsoldSummary);

        cho.Pending[1].Done.SetResult();
        await WaitAsync(() => f.SalesCalls.Count == truoc + 1);

        Assert.Equal(40, f.SalesCalls.Last().Days);                                  // chỉ một lượt đọc, theo số cuối cùng
        Assert.DoesNotContain(f.SalesCalls.Skip(truoc), c => c.Days == 4);
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Contains("trong 40 ngày", vm.UnsoldSummary);
    }

    [Fact]
    public async Task LuotDocMoi_HuyTokenCuaLuotCu_LuotBiHuyKhongBaoLoi()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;
        f.SalesHook = (_, days) => days == 90
            ? Task.Delay(Timeout.Infinite, f.SalesTokens[^1]).ContinueWith<SellerShopSalesResponse?>(_ => null, TaskContinuationOptions.OnlyOnRanToCompletion)
            : Task.FromResult<SellerShopSalesResponse?>(f.Sales[7] with { WindowDays = days });
        var truoc = f.SalesCalls.Count;

        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days == 90);               // lượt A (90 ngày): treo tới khi bị huỷ
        var tokenA = f.SalesTokens[truoc];
        Assert.False(tokenA.IsCancellationRequested);
        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days == 180);              // lượt B (180 ngày): huỷ lượt A

        Assert.True(tokenA.IsCancellationRequested);
        Assert.False(f.SalesTokens[^1].IsCancellationRequested);
        await Task.Delay(30);
        Assert.True(vm.CanUseUnsoldFilter);                                          // lượt A bị huỷ không để lại lỗi / trạng thái "đang đọc"
        Assert.DoesNotContain("không đọc được", vm.UnsoldSummary);
        Assert.Contains("trong 180 ngày", vm.UnsoldSummary);
    }

    [Fact]
    public async Task DoiShop_HuyNgayTokenLuotDocSalesCuaShopTruoc_TruocKhiLuotMoiBatDau()
    {
        var f = ShopDaGhep();
        f.Shops.Add(Shop(8, "Shop Tám"));
        f.Products[8] = [P(21, veApp: Cu)];
        var vm = await MoShop(NewVm(f), 7);
        var cho = new TaskCompletionSource<SellerShopSalesResponse?>();
        f.SalesHook = (_, _) => cho.Task;
        var dang = vm.RefreshShopeeProductsAsync();                                  // shop 7 đang đọc sales
        var token = f.SalesTokens[^1];
        var goi = f.SalesCalls.Count;
        var gate = new TaskCompletionSource();
        f.ProductsGate = id => id == 8 ? gate.Task : Task.CompletedTask;             // đọc SP shop 8 treo → lượt sales của shop 8 chưa thể bắt đầu

        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);

        Assert.True(token.IsCancellationRequested);                                  // huỷ ngay lúc đổi shop (không phải nhờ lượt mới)
        Assert.Equal(goi, f.SalesCalls.Count);                                       // và lượt mới còn chưa gọi Hub

        gate.SetResult();
        cho.SetResult(null);
        await dang;
    }

    // ─────────────── B: ghép chung ───────────────

    [Fact]
    public async Task Ghep_ShopCheckDonDaGhepVoiShopBanKhac_HopXacNhanBaoTruoc_VanChoGhepNeuXacNhan()
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy"));
        f.Shops.Add(Shop(8, "Shop Tám", ordersShop: 1));
        f.Shops.Add(Shop(9, "Shop Chín", ordersShop: 2));
        f.OrdersShops.Add(new SellerShopOrdersShop(1, "dung-chung", null));
        f.OrdersShops.Add(new SellerShopOrdersShop(2, "rieng", null));
        var vm = await MoShop(NewVm(f), 7);

        vm.PickedOrdersShop = vm.OrdersShops.Single(o => o.Id == 1);
        await vm.LinkOrdersShopCommand.ExecuteAsync(null);                           // shop check đơn 1 đã ghép với shop 8

        var hoi = Assert.Single(_confirms);
        Assert.Contains("Ghép \"Shop Bảy\" với \"dung-chung\"", hoi);
        Assert.Contains("đang ghép với 1 shop bán khác: Shop Tám", hoi);
        Assert.DoesNotContain("Shop Chín", hoi);
        Assert.Equal([(7L, (long?)1)], f.SetCalls);                                  // chỉ báo trước, không chặn

        vm.PickedOrdersShop = vm.OrdersShops.Single(o => o.Id == 2);                 // shop check đơn 2 chỉ ghép với shop 9
        _confirms.Clear();
        await vm.LinkOrdersShopCommand.ExecuteAsync(null);
        Assert.Contains("Shop Chín", _confirms.Single());
        _confirms.Clear();
        f.Shops[0] = Shop(7, "Shop Bảy");                                             // sạch: một shop check đơn không ai ghép
        f.OrdersShops.Add(new SellerShopOrdersShop(3, "trong", null));
        await vm.RefreshShopeeShopsAsync();
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 7);
        vm.PickedOrdersShop = vm.OrdersShops.Single(o => o.Id == 3);
        await vm.LinkOrdersShopCommand.ExecuteAsync(null);
        Assert.DoesNotContain("Lưu ý", _confirms.Single());
    }

    [Fact]
    public async Task CanhBao_ShopCheckDonGhepChungNhieuShopBan_VaoCo_KemTen()
    {
        var f = ShopDaGhep();
        f.Sales[7] = f.Sales[7] with { OrdersShopUsername = "cd7", OtherLinkedShops = [new(8, "Shop Tám")] };
        var vm = await MoShop(NewVm(f), 7);

        vm.UnsoldFilterOn = true;

        Assert.Equal("Shop check đơn cd7 đang ghép với 2 shop bán (Shop Bảy, Shop Tám) — có thể ghép nhầm.", vm.UnsoldWarning);
        Assert.True(vm.CoCanhBaoDuLieu);
    }

    // ─────────────── C / D / F / E trên màn ───────────────

    [Fact]
    public async Task CanhBao_KhongCoDonTrongCuaSo_QuaItDon_KhongKhop_CuaSoLech_VaoCo()
    {
        var f = ShopDaGhep();
        var items = f.Sales[7].Items;
        f.Sales[7] = TinCay(items) with { Match = new SellerShopOrderMatch(0, 0, 0) };
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;
        Assert.Equal("Không có đơn nào trong 30 ngày gần nhất — kiểm tra app check đơn còn chạy không.", vm.UnsoldWarning);
        Assert.True(vm.CoCanhBaoDuLieu);

        f.Sales[7] = TinCay(items) with { Match = new SellerShopOrderMatch(5, 5, 0) };
        await vm.RefreshShopeeProductsAsync();
        var dong = vm.UnsoldWarning.Split('\n');
        Assert.Equal(["Không đơn nào khớp SP của shop này (0/5 đơn) — gần như chắc ghép nhầm shop.", "Chỉ có 5 đơn trong 30 ngày — quá ít để xác nhận đã ghép đúng shop."], dong);

        f.Sales[7] = TinCay(items);
        f.SalesHook = (_, _) => Task.FromResult<SellerShopSalesResponse?>(f.Sales[7] with { WindowDays = 30 });
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal("", vm.UnsoldWarning);
        Assert.False(vm.CoCanhBaoDuLieu);
    }

    [Fact]
    public async Task SpTenKhongChuaDungSku_KhongLocRa_DemRieng_CotGhiRo()
    {
        var f = ShopDaGhep();
        f.Sales[7] = TinCay([new(1, null, 0), new(2, Now.AddDays(-2), 4), new(3, null, 0, NameSkuMismatch: true), new(4, null, 0, NoSku: true), new(5, null, 0)]);
        var vm = await MoShop(NewVm(f), 7);

        vm.UnsoldFilterOn = true;

        Assert.Equal([1L], vm.ShopeeProducts.Select(r => r.ItemId));                 // SP 3 chưa có đơn nhưng tên không chứa SKU → không lọc ra
        Assert.Equal("1 / 4 SP đang hoạt động không bán được trong 30 ngày · 1 SP không có SKU — không xét · 1 SP tên không chứa đúng SKU — không xét", vm.UnsoldSummary);
        vm.UnsoldFilterOn = false;
        Assert.Equal("tên không chứa SKU", vm.ShopeeProducts.Single(r => r.ItemId == 3).LastSold);
    }

    // ─────────────── vòng 4: lưới không kẹt khi quay lại mốc cũ ───────────────

    [Fact]
    public async Task DoiMocRoiQuayLai_LuotCuaMocKiaVeSau_KhongDeLenSoLieuDangCo_MocCuoiLuonDuocDoc()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;                                                    // đã có số liệu 30 ngày
        Assert.True(vm.CanUseUnsoldFilter);
        var cho60 = new TaskCompletionSource<SellerShopSalesResponse?>();
        f.SalesHook = (_, days) => days == 60 ? cho60.Task : Task.FromResult<SellerShopSalesResponse?>(f.Sales[7] with { WindowDays = days });
        var truoc = f.SalesCalls.Count;

        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days == 60);                // lượt 60 ngày treo
        Assert.False(vm.CanUseUnsoldFilter);
        var token60 = f.SalesTokens[truoc];
        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days == 30);                // quay lại 1 tháng, số liệu 30 ngày còn nguyên

        Assert.True(token60.IsCancellationRequested);                                // lượt 60 bị huỷ chứ không chỉ "để đó"
        Assert.True(vm.CanUseUnsoldFilter);                                          // dùng lại số liệu có sẵn ngay, không đọc lại
        Assert.Equal(truoc + 1, f.SalesCalls.Count);
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Contains("trong 30 ngày", vm.UnsoldSummary);

        cho60.SetResult(f.Sales[7] with { WindowDays = 60 });                        // số liệu 60 ngày về trễ
        await Task.Delay(30);

        Assert.True(vm.CanUseUnsoldFilter);                                          // không đè, không kẹt "đang đọc số liệu bán cho khoảng ngày mới…"
        Assert.Contains("trong 30 ngày", vm.UnsoldSummary);
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));

        // Mốc cuối cùng user chọn luôn được đọc: chọn 60 (treo) rồi 90 (xong ngay), lượt 60 về trễ cũng không đè.
        var cho60b = new TaskCompletionSource<SellerShopSalesResponse?>();
        f.SalesHook = (_, days) => days == 60 ? cho60b.Task : Task.FromResult<SellerShopSalesResponse?>(f.Sales[7] with { WindowDays = days });
        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days == 60);
        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days == 90);
        Assert.Equal(90, f.SalesCalls.Last().Days);
        Assert.Contains("trong 90 ngày", vm.UnsoldSummary);
        cho60b.SetResult(f.Sales[7] with { WindowDays = 60 });
        await Task.Delay(30);
        Assert.True(vm.CanUseUnsoldFilter);
        Assert.Contains("trong 90 ngày", vm.UnsoldSummary);
        Assert.Equal([1L], vm.ShopeeProducts.Select(r => r.ItemId));
    }

    [Fact]
    public async Task TuNhap_XoaConChuSoRoiGoLaiTrongDebounce_LuotDebounceBiHuy_KhongGoiHubVoiSoLech()
    {
        var f = ShopDaGhep();
        var cho = new ManualDelay();
        var vm = await MoShop(NewVm(f, delay: cho.Delay), 7);
        vm.UnsoldFilterOn = true;
        vm.UnsoldPeriod = vm.UnsoldPeriods.Single(p => p.Days is null);              // "Tự nhập" mặc định 90 → đọc ngay, có số liệu 90 ngày
        Assert.True(vm.CanUseUnsoldFilter);
        Assert.Contains("trong 90 ngày", vm.UnsoldSummary);
        var truoc = f.SalesCalls.Count;

        vm.UnsoldCustomDays = "9";                                                   // xoá còn "9": đợi debounce
        Assert.Single(cho.Pending);
        vm.UnsoldCustomDays = "90";                                                  // gõ lại "0" trong 400 ms

        Assert.True(cho.Pending[0].Ct.IsCancellationRequested);                      // lượt debounce "9" bị huỷ
        Assert.True(vm.CanUseUnsoldFilter);                                          // số liệu 90 ngày còn nguyên, dùng lại ngay
        Assert.Contains("trong 90 ngày", vm.UnsoldSummary);
        await Task.Delay(30);
        Assert.Equal(truoc, f.SalesCalls.Count);                                     // Hub không bị gọi với days=9 và cũng không đọc lại 90
        Assert.DoesNotContain(f.SalesCalls, c => c.Days == 9);
        Assert.True(vm.CanUseUnsoldFilter);

        // Mốc cuối cùng gõ luôn được đọc.
        vm.UnsoldCustomDays = "45";
        Assert.Equal(2, cho.Pending.Count);
        cho.Pending[1].Done.SetResult();
        await WaitAsync(() => f.SalesCalls.Count == truoc + 1);
        Assert.Equal(45, f.SalesCalls.Last().Days);
        Assert.True(vm.CanUseUnsoldFilter);
        Assert.Contains("trong 45 ngày", vm.UnsoldSummary);
    }

    [Fact]
    public async Task ToolTipTuNhap_LayTuHangCuaLuatLoc()
    {
        var vm = await MoShop(NewVm(ShopDaGhep()), 7);
        Assert.Equal($"Số ngày, từ {LocSpKhongBanDuoc.NgayToiThieu} đến {LocSpKhongBanDuoc.NgayToiDa}", vm.UnsoldCustomDaysHint);
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
        Assert.True(done(), "điều kiện chờ không đạt trong 2 giây");
    }

    // ═══════════════ GĐ15 đợt 2: chọn SP + yêu cầu xoá ═══════════════

    /// <summary>Shop 7 đã ghép, lọc 30 ngày đang bật: kết quả lọc = SP 1 (chưa có đơn) và SP 3 (bán 45 ngày trước).</summary>
    private async Task<(MainViewModel Vm, FakeShopee F)> LocSan(FakeShopee? f = null, bool confirm = true)
    {
        f ??= ShopDaGhep();
        var vm = await MoShop(NewVm(f, confirm), 7);
        vm.UnsoldFilterOn = true;
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        return (vm, f);
    }

    private static void Tick(MainViewModel vm, params long[] ids)
    {
        foreach (var id in ids) vm.ShopeeProducts.Single(r => r.ItemId == id).IsSelected = true;
    }

    private static SellerShopSalesResponse CoKhoangTrongThoi(SellerShopSalesResponse goc) =>
        goc with { LongestGap = new SellerShopOrderGap(Now.AddDays(-10), Now) };   // khoảng trống dài nhất 10 ngày (> 7): chỉ còn cảnh báo khoảng trống, đơn mới nhất tươi

    // ─────────────── chọn SP ───────────────

    [Fact]
    public async Task CotTick_ThuCongKhiLocTat_KhiLocBatChiHienNeuApDuoc_ThoiThiAn()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        Assert.True(vm.ShowSelectColumn);                           // lọc tắt + có shop → chế độ THỦ CÔNG (đợt 2b)
        Assert.True(vm.IsManualDeleteMode);
        Assert.Equal(40, vm.SelectColumnWidth);

        vm.UnsoldFilterOn = true;
        Assert.True(vm.ShowSelectColumn);
        Assert.Equal(40, vm.SelectColumnWidth);

        vm.UnsoldCustomDays = "abc";                                // chọn "Tự nhập" + ngày sai → lọc không áp được
        vm.UnsoldPeriod = vm.UnsoldPeriods.Last();
        Assert.False(vm.ShowSelectColumn);
        Assert.Equal(0, vm.SelectColumnWidth);
        vm.UnsoldFilterOn = false;
        Assert.True(vm.ShowSelectColumn);                           // tắt lọc: quay về chế độ thủ công

        vm.SelectedHubShop = null;                                  // không có shop thì không có gì để chọn
        Assert.False(vm.ShowSelectColumn);
        Assert.Equal(0, vm.SelectColumnWidth);
    }


    [Fact]
    public async Task ChonSp_TickDanhDau_DemDung_TapChonSongQuaDungLaiLuoi()
    {
        var (vm, _) = await LocSan();
        Assert.Equal("Đã chọn 0 SP", vm.SelectedCountText);

        Tick(vm, 3);
        Assert.Equal(1, vm.SelectedCount);
        Assert.Equal("Đã chọn 1 SP", vm.SelectedCountText);

        vm.IsShopeeTabLive = true;                                  // lưới dựng lại hoàn toàn (hai lần)
        vm.IsShopeeTabAll = true;

        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal([false, true], vm.ShopeeProducts.Select(r => r.IsSelected));   // SP 3 vẫn được tick trên dòng MỚI
        Assert.Equal(1, vm.SelectedCount);
        vm.ShopeeProducts.Single(r => r.ItemId == 3).IsSelected = false;
        Assert.Equal(0, vm.SelectedCount);
    }

    [Fact]
    public async Task ChonSp_SpBiOTimKiemAn_VanConTrongTapChon_KhiNaoConDatLoc()
    {
        var (vm, _) = await LocSan();
        Tick(vm, 1, 3);

        vm.ShopeeNameFilter = "SP 1";                                   // ô tìm che SP 3 khỏi lưới — nhưng KHÔNG bỏ chọn (xoá nhiều SP qua nhiều lần lọc)

        Assert.Equal([1L], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal(2, vm.SelectedCount);
        Assert.Equal("Đã chọn 2 SP (1 đang ẩn do bộ lọc)", vm.SelectedCountText);
        vm.ShopeeNameFilter = "";
        Assert.Equal([true, true], vm.ShopeeProducts.Select(r => r.IsSelected));    // SP 3 vẫn còn tick
        Assert.Equal(2, vm.SelectedCount);
    }

    [Fact]
    public async Task ChonSp_DoiSoNgay_TatLoc_DoiShop_XoaTapChon()
    {
        var f = ShopDaGhep();
        f.Shops.Add(Shop(8, "Shop Tám", ordersShop: 1));
        f.Products[8] = [P(81, veApp: Cu)];
        f.Sales[8] = TinCay([new(81, null, 0)]);
        var (vm, _) = await LocSan(f);

        Tick(vm, 1, 3);
        vm.UnsoldPeriod = vm.UnsoldPeriods[1];                      // 2 tháng
        Assert.Equal(0, vm.SelectedCount);
        Assert.All(vm.ShopeeProducts, r => Assert.False(r.IsSelected));

        Tick(vm, 1);
        vm.UnsoldFilterOn = false;                                  // tắt lọc
        Assert.Equal(0, vm.SelectedCount);
        vm.UnsoldFilterOn = true;                                   // bật lại: không sống lại
        Assert.Equal(0, vm.SelectedCount);

        Tick(vm, 1);
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);
        Assert.Equal(0, vm.SelectedCount);
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 7);
        Assert.Equal(0, vm.SelectedCount);                          // quay lại shop cũ cũng không còn
    }

    [Fact]
    public async Task ChonTatCa_BoChon_DongTongVaNutTheoSoLuong()
    {
        var (vm, _) = await LocSan();
        Assert.Equal("Chọn tất cả (2)", vm.SelectAllText);
        Assert.True(vm.SelectAllUnsoldCommand.CanExecute(null));
        Assert.False(vm.ClearUnsoldSelectionCommand.CanExecute(null));

        vm.SelectAllUnsoldCommand.Execute(null);

        Assert.Equal(2, vm.SelectedCount);
        Assert.All(vm.ShopeeProducts, r => Assert.True(r.IsSelected));
        Assert.Equal("Yêu cầu xoá 2 SP khỏi Shopee", vm.DeleteButtonText);
        Assert.True(vm.ClearUnsoldSelectionCommand.CanExecute(null));

        vm.ClearUnsoldSelectionCommand.Execute(null);

        Assert.Equal(0, vm.SelectedCount);
        Assert.All(vm.ShopeeProducts, r => Assert.False(r.IsSelected));
        Assert.Equal("Yêu cầu xoá 0 SP khỏi Shopee", vm.DeleteButtonText);
    }

    // ─────────────── nút mờ / ngoại lệ shop bán chậm ───────────────

    [Fact]
    public async Task NutXoa_MoKhiChuaChon_BamDuocKhiCoChon_KemLyDo()
    {
        var (vm, _) = await LocSan();
        Assert.False(vm.CanRequestDelete);
        Assert.False(vm.RequestDeleteCommand.CanExecute(null));
        Assert.Contains("Chưa chọn SP nào", vm.DeleteDisabledReason);

        Tick(vm, 1);

        Assert.True(vm.CanRequestDelete);
        Assert.True(vm.RequestDeleteCommand.CanExecute(null));
        Assert.Equal("", vm.DeleteDisabledReason);
    }

    [Fact]
    public async Task NutXoa_CoCanhBaoDuLieuKhac_MoDu_KhongCoONgoaiLe()
    {
        var f = ShopDaGhep();
        f.Sales[7] = f.Sales[7] with { LastPushAt = Now.AddDays(-9) };                // lâu không đẩy đơn: KHÔNG phải khoảng trống
        var (vm, _) = await LocSan(f);
        Tick(vm, 1);

        Assert.True(vm.CoCanhBaoDuLieu);
        Assert.False(vm.CanRequestDelete);
        Assert.False(vm.RequestDeleteCommand.CanExecute(null));
        Assert.Contains("không cho tạo yêu cầu xoá", vm.DeleteDisabledReason);

    }

    // ─────────────── bấm nút: đọc lại, xác nhận, tạo ───────────────

    [Fact]
    public async Task YeuCauXoa_DocLaiSoLieu_HoiXacNhanDayDu_TaoYeuCau_BoChon_HienKhoiPending()
    {
        var (vm, f) = await LocSan();
        var truoc = f.SalesCalls.Count;
        Tick(vm, 1, 3);

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Equal(truoc + 1, f.SalesCalls.Count);                // đọc lại ngay trước khi tạo
        Assert.Equal((7L, (int?)30), f.SalesCalls.Last());
        var hoi = Assert.Single(_confirms);
        Assert.Contains("Shop Bảy", hoi);
        Assert.Contains("shop_id 7", hoi);
        Assert.Contains("2 SP", hoi);
        Assert.Contains("B1, B3", hoi);
        Assert.Contains("không hoàn tác được", hoi);
        Assert.Contains("Xoá các SP đã chọn", hoi);
        var tao = Assert.Single(f.CreateCalls);
        Assert.Equal((7L, 30), (tao.Shop, tao.Days));
        Assert.Equal([1L, 3], tao.Ids);
        Assert.Contains("Đã tạo yêu cầu xoá 2 SP", vm.DeleteMessage);
        Assert.Equal(0, vm.SelectedCount);                          // tạo xong bỏ chọn
        Assert.Equal($"Đang chờ xoá 2 SP (tạo {Now.ToLocalTime():dd/MM HH:mm})", vm.DeleteStatusText);
        Assert.True(vm.HasDeleteStatus);
        Assert.True(vm.CancelDeleteRequestCommand.CanExecute(null));
        Assert.False(vm.IsDeleteBusy);
    }

    [Fact]
    public async Task YeuCauXoa_HoiXacNhan_LietKeNamSkuDau_ConLaGhiSoDu()
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy", ordersShop: 1));
        f.OrdersShops.Add(new SellerShopOrdersShop(1, "check-don-7", "cd7"));
        f.Products[7] = Enumerable.Range(1, 8).Select(i => P(i, veApp: Cu)).ToList();
        f.Sales[7] = TinCay(Enumerable.Range(1, 8).Select(i => new SellerShopSaleItem(i, null, 0)));
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;
        vm.SelectAllUnsoldCommand.Execute(null);

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        var hoi = Assert.Single(_confirms);
        Assert.Contains("5 SKU đầu: B1, B2, B3, B4, B5 … (+3 SP nữa)", hoi);
        Assert.Equal(8, f.CreateCalls.Single().Ids.Count);
    }

    [Fact]
    public async Task YeuCauXoa_HubLoaiBotSp_BaoRequestedVaExcluded()
    {
        var (vm, f) = await LocSan();
        f.HubExcludes.Add(3);
        vm.SelectAllUnsoldCommand.Execute(null);

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("Đã tạo yêu cầu xoá 1 SP; Hub loại 1 SP", vm.DeleteMessage);
        Assert.Equal("pending", f.Current!.Status);
        Assert.StartsWith("Đang chờ xoá 1 SP", vm.DeleteStatusText);
    }

    [Fact]
    public async Task YeuCauXoa_DocLaiLoaiSpVuaCoDon_BoChonKemThongBao_ChiGuiSpConDat()
    {
        var (vm, f) = await LocSan();
        Tick(vm, 1, 3);
        f.Sales[7] = f.Sales[7] with { Items = [new(1, null, 0), new(2, Now.AddDays(-2), 4), new(3, Now.AddDays(-1), 2), new(4, null, 0, NoSku: true), new(5, null, 0)] };   // SP 3 vừa có đơn

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("1 SP vừa có đơn / không còn đạt — đã bỏ chọn", vm.DeleteMessage);
        Assert.Equal([1L], f.CreateCalls.Single().Ids);
        Assert.Contains("1 SP", Assert.Single(_confirms));          // hộp xác nhận chỉ nói SP còn lại
        Assert.DoesNotContain("B3", _confirms[0]);
    }

    [Fact]
    public async Task YeuCauXoa_DocLaiKhongConSpNaoDat_DungKhongHoiKhongTao()
    {
        var (vm, f) = await LocSan();
        Tick(vm, 1, 3);
        f.Sales[7] = f.Sales[7] with { Items = [new(1, Now.AddDays(-1), 1), new(2, Now.AddDays(-2), 4), new(3, Now.AddDays(-1), 2), new(4, null, 0, NoSku: true), new(5, null, 0)] };

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("2 SP vừa có đơn / không còn đạt — đã bỏ chọn", vm.DeleteMessage);
        Assert.Contains("Không còn SP nào đạt", vm.DeleteMessage);
        Assert.Empty(_confirms);
        Assert.Empty(f.CreateCalls);
        Assert.Equal(0, vm.SelectedCount);
    }

    [Fact]
    public async Task YeuCauXoa_DocLaiThayCanhBao_DungKhongHoiKhongTao_SpVanDuocChon()
    {
        var (vm, f) = await LocSan();
        Tick(vm, 1, 3);
        f.Sales[7] = f.Sales[7] with { LastPushAt = Now.AddDays(-9) };                  // sau lúc chọn, shop check đơn ngừng đẩy đơn

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("Dữ liệu đơn có cảnh báo", vm.DeleteMessage);
        Assert.Contains("chưa đẩy đơn lên Hub", vm.DeleteMessage);
        Assert.Empty(_confirms);
        Assert.Empty(f.CreateCalls);
        Assert.True(vm.CoCanhBaoDuLieu);
    }

    [Fact]
    public async Task YeuCauXoa_KhongXacNhan_KhongTao_VanGiuLuaChon()
    {
        var (vm, f) = await LocSan(confirm: false);
        Tick(vm, 1, 3);

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Single(_confirms);
        Assert.Empty(f.CreateCalls);
        Assert.Contains("Đã huỷ", vm.DeleteMessage);
        Assert.Equal(2, vm.SelectedCount);
        Assert.False(vm.HasDeleteStatus);
    }

    [Fact]
    public async Task YeuCauXoa_DocLaiLoi_KhongTao_KhongHoi()
    {
        var (vm, f) = await LocSan();
        Tick(vm, 1);
        f.SalesFails = new HttpRequestException("503");

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("Không đọc lại được số liệu bán", vm.DeleteMessage);
        Assert.Empty(_confirms);
        Assert.Empty(f.CreateCalls);
        Assert.Equal(1, vm.SelectedCount);
        Assert.False(vm.IsDeleteBusy);
    }

    [Fact]
    public async Task YeuCauXoa_HubTuChoiLucTao_BaoLoi_DocLaiTrangThai()
    {
        var (vm, f) = await LocSan();
        Tick(vm, 1);
        f.CreateFails = new HttpRequestException("Hub từ chối tạo yêu cầu xoá (409 no-eligible-items).");
        var docTruoc = f.CurrentCalls;

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("Hub lọc lại và loại hết SP", vm.DeleteMessage);
        Assert.Single(f.CreateCalls);
        Assert.Equal(docTruoc + 1, f.CurrentCalls);
        Assert.False(vm.IsDeleteBusy);
        Assert.False(vm.HasDeleteStatus);
    }

    [Fact]
    public async Task YeuCauXoa_DoiShopTrongLucDocLai_HuyKhongTao()
    {
        var f = ShopDaGhep();
        f.Shops.Add(Shop(8, "Shop Tám", ordersShop: 1));
        f.Products[8] = [P(81, veApp: Cu)];
        f.Sales[8] = TinCay([new(81, null, 0)]);
        var (vm, _) = await LocSan(f);
        Tick(vm, 1);
        var docLai = false;
        f.SalesHook = (shop, days) =>
        {
            if (docLai && shop == 7) vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);
            return Task.FromResult<SellerShopSalesResponse?>(f.Sales[shop] with { WindowDays = days });
        };
        docLai = true;

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Equal("", vm.DeleteMessage);                                          // user đã sang shop 8: câu của shop 7 KHÔNG nằm dưới lưới shop 8 (chỉ ghi log, kèm tên + shop_id)
        Assert.Contains("Shop Bảy (shop_id 7): Shop hoặc bộ lọc đã đổi trong lúc đọc số liệu", vm.LogText);
        Assert.Empty(_confirms);
        Assert.Empty(f.CreateCalls);
    }

    [Fact]
    public async Task YeuCauXoa_LocKhongBanDuoc_LamMoiLucHopXacNhanMo_KhongGui_ThongBaoCuaCungShopVanHien()
    {
        var (vm, f) = await LocSan();
        Tick(vm, 1, 3);
        var cu = vm.SelectedHubShop;
        _onConfirm = () => SyncTask.Run(vm.RefreshShopeeShopsAsync());

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Single(_confirms);
        Assert.NotSame(cu, vm.SelectedHubShop);
        Assert.Empty(f.CreateCalls);                                                 // chốt trước khi GỬI: đối tượng shop Hub đã đổi → không gửi
        Assert.StartsWith("Shop Bảy (shop_id 7): ", vm.DeleteMessage);
        Assert.Contains("Danh sách vừa đổi", vm.DeleteMessage);
        Assert.False(vm.IsDeleteBusy);
    }

    // ─────────────── khối trạng thái ───────────────

    private static SellerShopDeleteRequestInfo YC(string status, int req = 3, DateTimeOffset? finished = null, int? del = null, int? notDel = null,
        bool? stopped = null, string? msg = null, string mode = "unsold") =>
        new(41, 7, status, Now.AddHours(-2), mode == "manual" ? 0 : 30, req, 0, finished, del, notDel, stopped, msg, Mode: mode);

    [Fact]
    public async Task KhoiTrangThai_BaKieuVaAn_DocKhiChonShopVaLamMoi()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        Assert.False(vm.HasDeleteStatus);                           // 404 → ẩn khối
        Assert.Equal("", vm.DeleteStatusText);
        Assert.False(vm.CancelDeleteRequestCommand.CanExecute(null));
        var docBanDau = f.CurrentCalls;
        Assert.True(docBanDau >= 1);

        f.Current = YC("pending");
        await vm.RefreshSyncScreenCommand.ExecuteAsync(null);       // "Làm mới" đọc lại
        Assert.True(f.CurrentCalls > docBanDau);
        Assert.Equal($"Đang chờ xoá 3 SP (tạo {Now.AddHours(-2).ToLocalTime():dd/MM HH:mm})", vm.DeleteStatusText);
        Assert.True(vm.CancelDeleteRequestCommand.CanExecute(null));

        f.Current = YC("done", finished: Now.AddHours(-1), del: 2, notDel: 1);
        await vm.RefreshSyncScreenCommand.ExecuteAsync(null);
        Assert.Equal($"Lần xoá gần nhất {Now.AddHours(-1).ToLocalTime():dd/MM HH:mm}: đã xoá 2, không xoá 1", vm.DeleteStatusText);
        Assert.False(vm.CancelDeleteRequestCommand.CanExecute(null));

        f.Current = YC("done", finished: Now.AddHours(-1), del: 1, notDel: 0, stopped: true);
        await vm.RefreshSyncScreenCommand.ExecuteAsync(null);
        Assert.Equal($"Lần xoá gần nhất {Now.AddHours(-1).ToLocalTime():dd/MM HH:mm}: đã xoá 1, không xoá 0, đã dừng giữa chừng", vm.DeleteStatusText);

        f.Current = YC("cancelled");
        await vm.RefreshSyncScreenCommand.ExecuteAsync(null);
        Assert.Equal($"Yêu cầu {Now.AddHours(-2).ToLocalTime():dd/MM} đã huỷ", vm.DeleteStatusText);
        Assert.False(vm.CancelDeleteRequestCommand.CanExecute(null));

        f.Current = null;                                           // lại 404 → ẩn
        await vm.RefreshSyncScreenCommand.ExecuteAsync(null);
        Assert.False(vm.HasDeleteStatus);
    }

    [Fact]
    public async Task KhoiTrangThai_DoiShop_ThayBangCuaShopMoi_LoiDocThiBaoLoi()
    {
        var f = ShopDaGhep();
        f.Shops.Add(Shop(8, "Shop Tám", ordersShop: 1));
        f.Products[8] = [P(81, veApp: Cu)];
        f.Current = YC("pending");
        var vm = await MoShop(NewVm(f), 7);
        Assert.True(vm.HasDeleteStatus);

        f.Current = null;
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);
        await vm.RefreshShopeeProductsAsync();
        Assert.False(vm.HasDeleteStatus);                           // không để lại khối của shop trước

        f.CurrentFails = new HttpRequestException("Hub chết");
        await vm.RefreshShopeeProductsAsync();
        Assert.Contains("Không đọc được yêu cầu xoá từ Hub", vm.DeleteStatusError);
        Assert.Contains("Hub chết", vm.DeleteStatusError);
    }

    [Fact]
    public async Task DoiShop_BoThongBaoVaKhoiTrangThaiCuaShopTruoc_KhongChoDocXongMoiBo()
    {
        var f = ShopDaGhep();
        f.Shops.Add(Shop(8, "Shop Tám", ordersShop: 1));
        f.Products[8] = [P(81, veApp: Cu)];
        f.Sales[8] = TinCay([new(81, null, 0)]);
        f.Current = YC("pending");
        var (vm, _) = await LocSan(f);
        Tick(vm, 1);
        await vm.RequestDeleteCommand.ExecuteAsync(null);               // có DeleteMessage + khối trạng thái của shop 7
        Assert.NotEqual("", vm.DeleteMessage);
        Assert.True(vm.HasDeleteStatus);

        f.CurrentFails = new HttpRequestException("Hub chậm");           // đọc trạng thái shop 8 thất bại: khối của shop 7 cũng không được ở lại
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);

        Assert.Equal("", vm.DeleteMessage);
        Assert.False(vm.HasDeleteStatus);
        Assert.False(vm.CancelDeleteRequestCommand.CanExecute(null));
    }

    // ─────────────── huỷ yêu cầu ───────────────

    [Fact]
    public async Task HuyYeuCau_KhongXacNhan_KhongGoiHub()
    {
        var f = ShopDaGhep();
        f.Current = YC("pending");
        var vm = await MoShop(NewVm(f, confirm: false), 7);

        await vm.CancelDeleteRequestCommand.ExecuteAsync(null);

        Assert.Empty(f.CancelCalls);
        Assert.Contains("Huỷ yêu cầu xoá 3 SP", Assert.Single(_confirms));
        Assert.StartsWith("Đang chờ xoá", vm.DeleteStatusText);
    }

    [Fact]
    public async Task HuyYeuCau_XacNhan_GoiHubDungId_KhoiThanhDaHuy()
    {
        var f = ShopDaGhep();
        f.Current = YC("pending");
        var vm = await MoShop(NewVm(f), 7);

        await vm.CancelDeleteRequestCommand.ExecuteAsync(null);

        Assert.Equal([(7L, 41L)], f.CancelCalls);
        Assert.Equal($"Yêu cầu {Now.AddHours(-2).ToLocalTime():dd/MM} đã huỷ", vm.DeleteStatusText);
        Assert.False(vm.CancelDeleteRequestCommand.CanExecute(null));
        Assert.Equal("Shop Bảy (shop_id 7): Đã huỷ yêu cầu xoá.", vm.DeleteMessage);   // kèm tên shop + shop_id
    }

    [Fact]
    public async Task HuyYeuCau_HubTuChoi409_BaoLoi_DocLaiTrangThaiThat()
    {
        var f = ShopDaGhep();
        f.Current = YC("pending");
        var vm = await MoShop(NewVm(f), 7);
        f.CancelFails = new HttpRequestException("Hub từ chối huỷ yêu cầu xoá (409 delete-request-not-pending).");
        f.Current = YC("done", finished: Now, del: 3, notDel: 0);     // trong lúc đó extension đã xoá xong

        await vm.CancelDeleteRequestCommand.ExecuteAsync(null);

        Assert.Contains("Không huỷ được", vm.DeleteMessage);
        Assert.Contains("delete-request-not-pending", vm.DeleteMessage);
        Assert.StartsWith("Lần xoá gần nhất", vm.DeleteStatusText);   // khối cập nhật đúng thực tế
        Assert.False(vm.IsDeleteBusy);
    }

    // ═══════════════ Vòng sửa 1 (phản biện 2026-11-27): R2, R3, allowOrderGap đi theo yêu cầu, trạng thái unconfirmed ═══════════════

    [Fact]
    public async Task R2_KhongCoDonNaoTrongCuaSo_KhongHienOTickKhongMoNut_DuTickTay()
    {
        var f = ShopDaGhep();
        f.Sales[7] = f.Sales[7] with { Match = new SellerShopOrderMatch(0, 0, 0), LongestGap = new SellerShopOrderGap(Now.AddDays(-30), Now) };   // Hub có đơn từ trước nhưng 0 đơn trong cửa sổ, vừa đẩy đơn
        var (vm, _) = await LocSan(f);
        Tick(vm, 1);

        Assert.True(vm.CoCanhBaoDuLieu);
        Assert.Contains("Không có đơn nào trong 30 ngày", vm.UnsoldWarning);
        Assert.False(vm.CanRequestDelete);
        Assert.Contains("không cho tạo yêu cầu xoá", vm.DeleteDisabledReason);
    }

    [Fact]
    public async Task R3_HopXacNhanTao_NoiHetHan24Gio_VaHubTuKiemLai_KhongConCauHubSeLocLai()
    {
        var (vm, _) = await LocSan();
        Tick(vm, 1);

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        var hoi = Assert.Single(_confirms);
        Assert.Contains("không tự hết hạn", hoi);
        Assert.DoesNotContain("Hub sẽ lọc lại lần nữa", hoi);
        Assert.Contains("không hoàn tác được", hoi);
    }

    [Fact]
    public async Task R3_HopXacNhanHuy_NoiLoKeTiepVaKhongLayLaiDuoc()
    {
        var f = ShopDaGhep();
        f.Current = YC("pending");
        var vm = await MoShop(NewVm(f, confirm: false), 7);

        await vm.CancelDeleteRequestCommand.ExecuteAsync(null);

        var hoi = Assert.Single(_confirms);
        Assert.Contains("Nếu extension đang xoá, lượt xoá dừng từ lô kế tiếp; SP đã xoá trước đó không lấy lại được.", hoi);
        Assert.DoesNotContain("SP vẫn còn trên Shopee", hoi);
    }

    [Fact]
    public async Task R3_TrangThaiCancelled_CoDeletedCount_HienDaXoaTruocKhiDung_HetHanNoiLyDo()
    {
        var f = ShopDaGhep();
        f.Current = YC("cancelled", del: 4);
        var vm = await MoShop(NewVm(f), 7);
        Assert.Equal($"Yêu cầu {Now.AddHours(-2).ToLocalTime():dd/MM} đã huỷ (đã xoá 4 SP trước khi dừng)", vm.DeleteStatusText);

        f.Current = YC("cancelled");                                 // huỷ khi chưa xoá gì: không thêm ngoặc
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal($"Yêu cầu {Now.AddHours(-2).ToLocalTime():dd/MM} đã huỷ", vm.DeleteStatusText);

        f.Current = YC("cancelled", msg: "hết hạn sau 24 giờ");      // R1c: Hub tự huỷ vì quá hạn
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal($"Yêu cầu {Now.AddHours(-2).ToLocalTime():dd/MM} đã huỷ — hết hạn sau 24 giờ", vm.DeleteStatusText);
        Assert.False(vm.CancelDeleteRequestCommand.CanExecute(null));
    }

    [Fact]
    public async Task R4_TrangThaiUnconfirmed_HienDaGuiXoaXSpChuaXacNhan_KhongCoNutHuy()
    {
        var f = ShopDaGhep();
        f.Current = YC("unconfirmed", req: 5) with { AttemptedCount = 3, Stopped = true };
        var vm = await MoShop(NewVm(f), 7);

        Assert.Equal("Đã gửi xoá 3 SP nhưng chưa xác nhận được — mở shop ở cửa sổ xem và dùng extension để xác nhận lại", vm.DeleteStatusText);
        Assert.True(vm.HasDeleteStatus);
        Assert.False(vm.CancelDeleteRequestCommand.CanExecute(null));     // chỉ pending mới huỷ được

        f.Current = YC("unconfirmed", req: 5);                             // Hub không trả AttemptedCount → lùi về số SP của yêu cầu
        await vm.RefreshShopeeProductsAsync();
        Assert.StartsWith("Đã gửi xoá 5 SP nhưng chưa xác nhận được", vm.DeleteStatusText);
    }

    [Fact]
    public async Task R1_HubTuChanSalesDataWarning_AppBaoLyDoKemChuCanhBao_KhongTaoYeuCau()
    {
        var (vm, f) = await LocSan();
        Tick(vm, 1);
        f.CreateFails = new HttpRequestException("Hub từ chối tạo yêu cầu xoá (409 sales-data-warning). Shop check đơn chưa đẩy đơn lên Hub từ 10/11/2026.");

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("Hub tự kiểm lại dữ liệu đơn và thấy cảnh báo", vm.DeleteMessage);
        Assert.Contains("chưa đẩy đơn lên Hub từ 10/11/2026", vm.DeleteMessage);
        Assert.False(vm.HasDeleteStatus);
    }

    // ═══════════════ Vòng sửa 2: S1 thu hẹp ngoại lệ "shop bán chậm" ═══════════════

    // ═══════════════ Vòng sửa 3 (T1–T3): bỏ hẳn ngoại lệ "shop bán chậm" ═══════════════

    /// <summary>Bật lọc với số liệu bán <paramref name="sales"/> cho cửa sổ <paramref name="days"/> (null = 1 tháng mặc định); trả VM đã chọn SP 1.</summary>
    private async Task<(MainViewModel Vm, FakeShopee F)> LocVoiSoLieu(SellerShopSalesResponse sales, int? days = null)
    {
        var f = ShopDaGhep();
        f.Sales[7] = f.Sales[7] with
        {
            OrdersFrom = sales.OrdersFrom, OrdersTo = sales.OrdersTo, LastPushAt = sales.LastPushAt, LongestGap = sales.LongestGap, Match = sales.Match,
        };
        var vm = await MoShop(NewVm(f), 7);
        if (days is { } d)
        {
            vm.UnsoldPeriod = vm.UnsoldPeriods.Last();                  // "Tự nhập"
            vm.UnsoldCustomDays = d.ToString();
        }
        vm.UnsoldFilterOn = true;
        await Task.Delay(30);
        Assert.True(vm.CanUseUnsoldFilter, vm.UnsoldDisabledHint + vm.UnsoldSummary);
        if (vm.ShopeeProducts.Count > 0) vm.SelectAllUnsoldCommand.Execute(null);        // N = 180: SP mới về app 100 ngày trước chưa đủ tuổi → lưới rỗng, chỉ kiểm cảnh báo
        return (vm, f);
    }

    private static SellerShopSalesResponse So(DateTimeOffset from, DateTimeOffset? to, SellerShopOrderGap? gap, SellerShopOrderMatch match) =>
        new(1, from, [], to, Now.AddHours(-1), gap, match);

    private async Task KiemChanHoanToan(MainViewModel vm, FakeShopee f, string kyVongTrongCanhBao)
    {
        Assert.True(vm.CoCanhBaoDuLieu);
        Assert.Contains(kyVongTrongCanhBao, vm.UnsoldWarning);
        Assert.False(vm.CanRequestDelete);
        Assert.False(vm.RequestDeleteCommand.CanExecute(null));
        Assert.Contains("không cho tạo yêu cầu xoá", vm.DeleteDisabledReason);
        await vm.RequestDeleteCommand.ExecuteAsync(null);               // ép gọi: vẫn không được tạo
        Assert.Empty(f.CreateCalls);
        Assert.Empty(_confirms);
    }

    [Fact]
    public async Task T_Probe1_HaiDotDonDon_N30_ChanKhongConONgoaiLe()
    {
        var (vm, f) = await LocVoiSoLieu(So(Now.AddDays(-60), Now.AddDays(-2), new SellerShopOrderGap(Now.AddDays(-30), Now.AddDays(-16)), new SellerShopOrderMatch(20, 20, 20)));
        Assert.Contains("không có đơn nào trên Hub", vm.UnsoldWarning);
        Assert.False(vm.CanRequestDelete);
        Assert.Empty(f.CreateCalls);
    }

    [Fact]
    public async Task T_Probe2_N180_MoiHaiMuoiBonNgayHaiDon_Chan()
    {
        var (vm, f) = await LocVoiSoLieu(So(Now.AddDays(-200), Now.AddDays(-2), new SellerShopOrderGap(Now.AddDays(-30), Now.AddDays(-16)), new SellerShopOrderMatch(100, 90, 80)), days: 180);
        Assert.True(vm.CoCanhBaoDuLieu);
        Assert.Contains("không có đơn nào trên Hub", vm.UnsoldWarning);
        Assert.False(vm.CanRequestDelete);
        Assert.Empty(f.CreateCalls);
    }

    [Fact]
    public async Task T_Probe3_N10_HaiMuoiDonDonTrong1Ngay_Chan()
    {
        var (vm, f) = await LocVoiSoLieu(So(Now.AddDays(-20), Now.AddDays(-9), new SellerShopOrderGap(Now.AddDays(-9), Now), new SellerShopOrderMatch(20, 20, 20)), days: 10);
        Assert.Contains("không có đơn nào trên Hub", vm.UnsoldWarning);
        Assert.False(vm.CanRequestDelete);
        Assert.Empty(f.CreateCalls);
    }

    [Fact]
    public async Task T_Probe4_ChiConDonHuyDoVe_OrdersToLaDonKhongHuy_Chan()
    {
        var (vm, f) = await LocVoiSoLieu(So(Now.AddDays(-90), Now.AddDays(-21), new SellerShopOrderGap(Now.AddDays(-21), Now), new SellerShopOrderMatch(100, 90, 80)), days: 60);
        await KiemChanHoanToan(vm, f, "Đơn (không huỷ) mới nhất trên Hub là ngày");
    }

    [Fact]
    public async Task T_Probe5_CoDonGioTuongLai_OrdersToBoQuaDonDo_Chan()
    {
        var (vm, f) = await LocVoiSoLieu(So(Now.AddDays(-90), Now.AddDays(-20), new SellerShopOrderGap(Now.AddDays(-20), Now), new SellerShopOrderMatch(100, 90, 80)));
        await KiemChanHoanToan(vm, f, "Đơn (không huỷ) mới nhất trên Hub là ngày");
    }

    [Fact]
    public async Task T1_KhongConONgoaiLe_ChiCoKhoangTrong10Ngay_NutVanMo_KhongCoOTick()
    {
        // Ca trước đây "miễn được bằng ô tick": chỉ còn khoảng trống 10 ngày, đơn mới nhất tươi. Giờ chặn như mọi cảnh báo khác.
        var f = ShopDaGhep();
        f.Sales[7] = CoKhoangTrongThoi(f.Sales[7]);
        var (vm, _) = await LocSan(f);
        Tick(vm, 1);

        Assert.True(vm.CoCanhBaoDuLieu);
        Assert.False(vm.CanRequestDelete);
        Assert.Contains("không cho tạo yêu cầu xoá", vm.DeleteDisabledReason);
        Assert.DoesNotContain(typeof(MainViewModel).GetProperties(), p => p.Name.Contains("SlowShop"));
        Assert.DoesNotContain(typeof(IShopeeShopsService).GetMethod(nameof(IShopeeShopsService.CreateDeleteRequestAsync))!.GetParameters(), p => p.Name!.Contains("allow", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ManLocDot1_VanHienCanhBaoKhoangTrong_KhongChanLoc()
    {
        // Màn lọc (đợt 1) không phụ thuộc đợt 2: khoảng trống > 7 ngày vẫn hiện cảnh báo và vẫn lọc ra SP như trước.
        var f = ShopDaGhep();
        f.Sales[7] = CoKhoangTrongThoi(f.Sales[7]);
        var (vm, _) = await LocSan(f);

        Assert.Equal(2, vm.ShopeeProducts.Count);
        Assert.StartsWith($"Từ {Now.AddDays(-10).ToLocalTime():dd/MM/yyyy} đến {Now.ToLocalTime():dd/MM/yyyy} không có đơn nào trên Hub", vm.UnsoldWarning);
        Assert.True(vm.CoCanhBaoDuLieu);
    }

    // ── T5: yêu cầu xoá cần số ngày đang lọc >= SellerShopLimits.MinDeleteDays (30); màn lọc vẫn nhận mọi số ngày ──

    [Fact]
    public async Task T5_LocDuoi30Ngay_NutXoaMoKemLyDo_NhungManLocVanLocBinhThuong()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldPeriod = vm.UnsoldPeriods.Last();                    // "Tự nhập"
        vm.UnsoldCustomDays = "29";
        vm.UnsoldFilterOn = true;
        await Task.Delay(30);

        Assert.True(vm.CanUseUnsoldFilter);                           // màn lọc nhận 29 ngày như cũ
        Assert.Equal([1L, 3], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.True(vm.ShowSelectColumn);                             // vẫn chọn được SP
        vm.SelectAllUnsoldCommand.Execute(null);
        Assert.Equal(2, vm.SelectedCount);

        Assert.False(vm.CanRequestDelete);
        Assert.False(vm.RequestDeleteCommand.CanExecute(null));
        Assert.Contains("Chỉ xoá được khi lọc từ 30 ngày trở lên", vm.DeleteDisabledReason);
        await vm.RequestDeleteCommand.ExecuteAsync(null);             // ép gọi: không đọc Hub, không hỏi, không tạo
        Assert.Empty(f.CreateCalls);
        Assert.Empty(_confirms);
    }

    [Fact]
    public async Task T5_Loc1Ngay_VaBien29Va30_ChiTu30MoiBamDuoc()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldPeriod = vm.UnsoldPeriods.Last();
        vm.UnsoldFilterOn = true;

        foreach (var (ngay, duoc) in new[] { ("1", false), ("29", false), ("30", true), ("31", true) })
        {
            vm.UnsoldCustomDays = ngay;
            await Task.Delay(30);
            Assert.True(vm.CanUseUnsoldFilter, ngay);
            Assert.NotEmpty(vm.ShopeeProducts);
            vm.ClearUnsoldSelectionCommand.Execute(null);
            vm.SelectAllUnsoldCommand.Execute(null);
            Assert.Equal(duoc, vm.CanRequestDelete);
            Assert.Equal(duoc, vm.DeleteDisabledReason.Length == 0);
        }
    }

    [Fact]
    public async Task T5_MocMotThang_BamDuocBinhThuong()
    {
        var (vm, f) = await LocSan();                                  // "1 tháng" = 30 ngày
        Tick(vm, 1);

        Assert.True(vm.CanRequestDelete);
        await vm.RequestDeleteCommand.ExecuteAsync(null);
        Assert.Equal(30, Assert.Single(f.CreateCalls).Days);
    }

    // ═══════════════ Đợt 2b: xoá THỦ CÔNG (lọc tắt → tick mọi SP đang hoạt động, không cần ghép / số liệu bán) ═══════════════

    /// <summary>Shop 7 KHÔNG ghép shop check đơn (Hub báo 409 nếu hỏi sales): SP 1–4 đang hoạt động, 5 là bản nháp, 6 đã mất.</summary>
    private async Task<(MainViewModel Vm, FakeShopee F)> ThuCong(bool confirm = true, bool ghep = false)
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy", ordersShop: ghep ? 1L : null));
        f.OrdersShops.Add(new SellerShopOrdersShop(1, "check-don-7", "cd7"));
        f.Products[7] = [P(1, veApp: Now), P(2, veApp: Now), P(3, veApp: Now), P(4, veApp: Now), P(5, "draft", Now), P(6, veApp: Now, gone: true)];
        f.SalesFails = new HttpRequestException("khong duoc doc sales o che do thu cong");        // đọc sales là lỗi: chế độ thủ công KHÔNG được đụng tới
        var vm = await MoShop(NewVm(f, confirm), 7);
        return (vm, f);
    }

    [Fact]
    public async Task ThuCong_LocTat_TickDuocMoiDongDangHoatDong_DongNhapKhongTickDuoc_KhongCanGhepShop()
    {
        var (vm, f) = await ThuCong();

        Assert.True(vm.IsManualDeleteMode);
        Assert.True(vm.ShowSelectColumn);
        Assert.Contains("KHÔNG kiểm số liệu bán", vm.DeleteModeText);
        Assert.Equal([1L, 2, 3, 4, 5], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal([true, true, true, true, false], vm.ShopeeProducts.Select(r => r.CanSelect));

        vm.ShopeeProducts.Single(r => r.ItemId == 5).IsSelected = true;           // bản nháp: từ chối
        Assert.Equal(0, vm.SelectedCount);
        Assert.False(vm.ShopeeProducts.Single(r => r.ItemId == 5).IsSelected);
        vm.ShopeeProducts.Single(r => r.ItemId == 2).IsSelected = true;
        Assert.Equal(1, vm.SelectedCount);
        Assert.Empty(f.SalesCalls);                                                // chưa từng đọc sales
    }

    [Fact]
    public async Task ThuCong_DongDaMat_KhongTickDuoc()
    {
        var (vm, _) = await ThuCong();
        vm.IsShopeeTabGone = true;
        var daMat = vm.ShopeeProducts.Single();
        Assert.Equal(6, daMat.ItemId);
        Assert.False(daMat.CanSelect);

        daMat.IsSelected = true;

        Assert.Equal(0, vm.SelectedCount);
        Assert.False(daMat.IsSelected);
    }

    [Fact]
    public async Task ThuCong_ChonTatCa_ChiDongTickDuoc_DemDung_NutChuKhac()
    {
        var (vm, _) = await ThuCong();
        Assert.Equal("Chọn tất cả (4)", vm.SelectAllText);                          // 5 dòng hiện, chỉ 4 tick được
        Assert.Equal("Xoá 0 SP đã chọn khỏi Shopee", vm.DeleteButtonText);

        vm.SelectAllUnsoldCommand.Execute(null);

        Assert.Equal(4, vm.SelectedCount);
        Assert.Equal([true, true, true, true, false], vm.ShopeeProducts.Select(r => r.IsSelected));
        Assert.Equal("Xoá 4 SP đã chọn khỏi Shopee", vm.DeleteButtonText);
        vm.ClearUnsoldSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount);
    }

    [Fact]
    public async Task ThuCong_NutMoKhiChuaChon_KhongBiChanBoiSoNgayHayCanhBao_BamDuocKhiCoChon()
    {
        var (vm, _) = await ThuCong();
        vm.UnsoldPeriod = vm.UnsoldPeriods.Last();
        vm.UnsoldCustomDays = "abc";                                               // số ngày lọc sai: chỉ ảnh hưởng chế độ lọc
        Assert.False(vm.CanRequestDelete);
        Assert.Contains("Chưa chọn SP nào", vm.DeleteDisabledReason);

        vm.UnsoldCustomDays = "5";                                                  // < 30 ngày: chỉ chặn chế độ unsold
        vm.ShopeeProducts[0].IsSelected = true;

        Assert.True(vm.CanRequestDelete);
        Assert.Equal("", vm.DeleteDisabledReason);
        Assert.False(vm.CoCanhBaoDuLieu);
    }

    [Fact]
    public async Task ThuCong_BamNut_KhongDocSales_HoiXacNhanDay_GuiModeManualDays0_BoChon_KhoiTrangThaiThuCong()
    {
        var (vm, f) = await ThuCong();
        vm.ShopeeProducts.Single(r => r.ItemId == 2).IsSelected = true;
        vm.ShopeeProducts.Single(r => r.ItemId == 4).IsSelected = true;

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Empty(f.SalesCalls);                                                // KHÔNG đọc lại sales
        var hoi = Assert.Single(_confirms);
        Assert.Contains("THỦ CÔNG", hoi);
        Assert.Contains("Shop Bảy", hoi);
        Assert.Contains("shop_id 7", hoi);
        Assert.Contains("2 SP", hoi);
        Assert.Contains("B2, B4", hoi);
        Assert.Contains("Xoá thủ công — KHÔNG kiểm số liệu bán, SP đang bán chạy cũng bị xoá", hoi);
        Assert.Contains("không hoàn tác được", hoi);
        Assert.Contains("không tự hết hạn", hoi);
        Assert.Contains("Xoá các SP đã chọn", hoi);
        var tao = Assert.Single(f.CreateCalls);
        Assert.Equal((7L, 0, "manual"), (tao.Shop, tao.Days, tao.Mode));
        Assert.Equal([2L, 4], tao.Ids);
        Assert.Contains("Đã tạo yêu cầu xoá 2 SP", vm.DeleteMessage);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Equal($"Đang chờ xoá 2 SP (thủ công) (tạo {Now.ToLocalTime():dd/MM HH:mm})", vm.DeleteStatusText);
        Assert.True(vm.CancelDeleteRequestCommand.CanExecute(null));
    }

    [Fact]
    public async Task ThuCong_KhongXacNhan_KhongTao_GiuLuaChon()
    {
        var (vm, f) = await ThuCong(confirm: false);
        vm.SelectAllUnsoldCommand.Execute(null);

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Single(_confirms);
        Assert.Empty(f.CreateCalls);
        Assert.Contains("Đã huỷ", vm.DeleteMessage);
        Assert.Equal(4, vm.SelectedCount);
    }

    [Fact]
    public async Task ThuCong_HubTuChoi409_BaoLoi_GiuNguyenChuaBoChonNeuCan()
    {
        var (vm, f) = await ThuCong();
        vm.SelectAllUnsoldCommand.Execute(null);
        f.CreateFails = new HttpRequestException("Hub từ chối tạo yêu cầu xoá (409 no-eligible-items).");

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("Hub lọc lại và loại hết SP", vm.DeleteMessage);
        Assert.Single(f.CreateCalls);
        Assert.False(vm.IsDeleteBusy);
    }

    [Fact]
    public async Task ThuCong_DoiCheDo_DoiShop_LamMoi_XoaTapChon()
    {
        var (vm, f) = await ThuCong();
        f.Shops.Add(Shop(8, "Shop Tám"));
        f.Products[8] = [P(81, veApp: Now)];
        await vm.RefreshShopeeShopsAsync();
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 7);
        await vm.RefreshShopeeProductsAsync();

        vm.SelectAllUnsoldCommand.Execute(null);
        Assert.Equal(4, vm.SelectedCount);
        vm.UnsoldFilterOn = true;                                                   // đổi chế độ (thủ công → lọc)
        Assert.Equal(0, vm.SelectedCount);
        vm.UnsoldFilterOn = false;
        Assert.Equal(0, vm.SelectedCount);                                          // quay lại cũng không sống lại

        vm.SelectAllUnsoldCommand.Execute(null);
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);                // đổi shop
        Assert.Equal(0, vm.SelectedCount);
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 7);
        await vm.RefreshShopeeProductsAsync();

        vm.SelectAllUnsoldCommand.Execute(null);
        Assert.Equal(4, vm.SelectedCount);
        await vm.RefreshShopeeProductsAsync();                                      // "Làm mới"
        Assert.Equal(0, vm.SelectedCount);
    }

    [Fact]
    public async Task ThuCong_OTimKiem_TapChonGiuQuaBoLoc_ChiRotSpKhongXoaDuoc()
    {
        var (vm, _) = await ThuCong();
        vm.SelectAllUnsoldCommand.Execute(null);

        vm.ShopeeNameFilter = "SP 2";

        Assert.Equal([2L], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal(4, vm.SelectedCount);                                          // vẫn giữ 4 SP tick được (3 đang bị ô tìm ẩn)
        Assert.Equal("Đã chọn 4 SP (3 đang ẩn do bộ lọc)", vm.SelectedCountText);
        vm.ShopeeNameFilter = "";
        Assert.Equal(4, vm.SelectedCount);
        Assert.Equal([true, true, true, true, false], vm.ShopeeProducts.Select(r => r.IsSelected));
    }

    [Fact]
    public async Task ThuCong_LocBatNhungKhongApDuoc_KhongCoOTick_LyDoNoiTatLocDeXoaThuCong()
    {
        var (vm, _) = await ThuCong();                                              // shop chưa ghép: lọc bật sẽ không áp được
        vm.UnsoldFilterOn = true;

        Assert.False(vm.ShowSelectColumn);
        Assert.False(vm.IsManualDeleteMode);
        Assert.False(vm.IsUnsoldDeleteMode);
        Assert.Empty(vm.ShopeeProducts);                                            // như đợt 2: lưới rỗng kèm lý do
        Assert.Contains("tắt lọc để xoá thủ công", vm.DeleteBlockReason);
        Assert.False(vm.CanRequestDelete);
    }

    [Fact]
    public async Task LocBatApDuoc_VanLaCheDoUnsold_NhuDot2_GuiModeNull()
    {
        var (vm, f) = await LocSan();                                               // shop đã ghép, lọc 1 tháng áp được
        Assert.True(vm.IsUnsoldDeleteMode);
        Assert.False(vm.IsManualDeleteMode);
        Assert.Contains("Xoá SP không bán được", vm.DeleteModeText);
        Assert.Equal("Yêu cầu xoá 0 SP khỏi Shopee", vm.DeleteButtonText);
        Tick(vm, 1);

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        var tao = Assert.Single(f.CreateCalls);
        Assert.Equal((7L, 30, (string?)null), (tao.Shop, tao.Days, tao.Mode));      // unsold: Days thật, mode null = unsold
        Assert.Contains(f.SalesCalls, c => c.Days == 30);                           // vẫn đọc lại sales như đợt 2
        Assert.DoesNotContain("THỦ CÔNG", Assert.Single(_confirms));
    }

    [Fact]
    public async Task KhoiTrangThai_ThuCong_GhiRoCheDoOMoiTrangThai()
    {
        var f = ShopDaGhep();
        var vm = await MoShop(NewVm(f), 7);

        f.Current = YC("pending", mode: "manual");
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal($"Đang chờ xoá 3 SP (thủ công) (tạo {Now.AddHours(-2).ToLocalTime():dd/MM HH:mm})", vm.DeleteStatusText);

        f.Current = YC("done", finished: Now.AddHours(-1), del: 2, notDel: 1, mode: "manual");
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal($"Lần xoá gần nhất (thủ công) {Now.AddHours(-1).ToLocalTime():dd/MM HH:mm}: đã xoá 2, không xoá 1", vm.DeleteStatusText);

        f.Current = YC("cancelled", mode: "manual");
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal($"Yêu cầu (thủ công) {Now.AddHours(-2).ToLocalTime():dd/MM} đã huỷ", vm.DeleteStatusText);

        f.Current = YC("unconfirmed", req: 5, mode: "manual") with { AttemptedCount = 3 };
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal("Đã gửi xoá 3 SP (thủ công) nhưng chưa xác nhận được — mở shop ở cửa sổ xem và dùng extension để xác nhận lại", vm.DeleteStatusText);

        f.Current = YC("pending");                                                   // unsold: không ghi "(thủ công)"
        await vm.RefreshShopeeProductsAsync();
        Assert.DoesNotContain("thủ công", vm.DeleteStatusText);
    }

    // ═══════════════ Sửa nhỏ sau phản biện 2b: V1 (chốt đổi chế độ giữa chừng), N1 (tối đa 1000), N3 (Hub cũ) ═══════════════

    [Fact]
    public async Task V1_TatLocTrongLucDocLaiSales_HuyKhongTao_KhongBaoSaiBoChon_KhongGuiMode_KhoaOLocVaOTick()
    {
        var f = ShopDaGhep();
        var (vm, _) = await LocSan(f);                                     // lọc 30 ngày áp được; kết quả lọc = SP 1, 3
        Tick(vm, 1);
        bool? oLocMoTrongLuc = null;
        bool? canTickTrongLuc = null;
        int? chonSauTickTrongLuc = null;
        var docLai = false;
        f.SalesHook = (shop, days) =>
        {
            if (docLai)
            {
                oLocMoTrongLuc = vm.UnsoldControlsEnabled;                       // đang bận: ô lọc phải khoá
                canTickTrongLuc = vm.ShopeeProducts.First().CanTick;             // và ô tick khoá
                vm.UnsoldFilterOn = false;                                       // (kịch bản probe: tắt lọc bằng đường khác ô giao diện)
                vm.ShopeeProducts.Single(r => r.ItemId == 2).IsSelected = true;  // rồi tick SP 2 (vừa bán) — bị từ chối vì đang bận
                chonSauTickTrongLuc = vm.SelectedCount;
            }
            return Task.FromResult<SellerShopSalesResponse?>(f.Sales[shop] with { WindowDays = days });
        };
        docLai = true;

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Equal(false, oLocMoTrongLuc);
        Assert.Equal(false, canTickTrongLuc);
        Assert.Equal(0, chonSauTickTrongLuc);                                   // tick lúc bận không vào tập chọn
        Assert.Contains("Shop hoặc bộ lọc đã đổi", vm.DeleteMessage);
        Assert.DoesNotContain("đã bỏ chọn", vm.DeleteMessage);                  // không báo sai "SP vừa có đơn"
        Assert.Empty(_confirms);                                                // không hộp xác nhận
        Assert.Empty(f.CreateCalls);                                            // không gửi gì (trước đây gửi [2] mode null)
        Assert.False(vm.IsDeleteBusy);
        Assert.True(vm.UnsoldControlsEnabled);                                  // xong lượt: mở lại
        Assert.All(vm.ShopeeProducts, r => Assert.Equal(r.CanSelect, r.CanTick));
    }

    [Fact]
    public async Task V1_DoiCheDoLucDocLai_ManualKhongBiNhamVoiUnsold_DoiKyCungHuy()
    {
        var f = ShopDaGhep();
        var (vm, _) = await LocSan(f);
        Tick(vm, 1);
        f.SalesHook = (shop, days) =>
        {
            vm.UnsoldPeriod = vm.UnsoldPeriods[1];                              // đổi kỳ giữa chừng: UnsoldDays != days
            return Task.FromResult<SellerShopSalesResponse?>(f.Sales[shop] with { WindowDays = days });
        };

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("Shop hoặc bộ lọc đã đổi", vm.DeleteMessage);
        Assert.Empty(f.CreateCalls);
    }

    [Fact]
    public async Task N1_Chon1001Sp_ThuCong_NutMoKemLyDo_KhongMoHopXacNhan_1000VanDuoc()
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy"));
        f.Products[7] = Enumerable.Range(1, SellerShopLimits.MaxDeleteItems + 1).Select(i => P(i, veApp: Now)).ToList();
        var vm = await MoShop(NewVm(f), 7);
        vm.SelectAllUnsoldCommand.Execute(null);
        Assert.Equal(1001, vm.SelectedCount);

        Assert.False(vm.CanRequestDelete);
        Assert.Contains("Tối đa 1000 SP mỗi lần — bỏ bớt chọn", vm.DeleteDisabledReason);
        await vm.RequestDeleteCommand.ExecuteAsync(null);
        Assert.Empty(_confirms);
        Assert.Empty(f.CreateCalls);

        vm.ShopeeProducts[0].IsSelected = false;                                // còn đúng 1000
        Assert.True(vm.CanRequestDelete);
        await vm.RequestDeleteCommand.ExecuteAsync(null);
        Assert.Equal(1000, Assert.Single(f.CreateCalls).Ids.Count);
    }

    [Fact]
    public async Task N1_Chon1001Sp_CheDoUnsold_CungChan_KhongDocSalesKhongHoi()
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy", ordersShop: 1));
        f.OrdersShops.Add(new SellerShopOrdersShop(1, "check-don-7", "cd7"));
        var ids = Enumerable.Range(1, SellerShopLimits.MaxDeleteItems + 1).ToList();
        f.Products[7] = ids.Select(i => P(i, veApp: Cu)).ToList();
        f.Sales[7] = TinCay(ids.Select(i => new SellerShopSaleItem(i, null, 0)));
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;
        vm.SelectAllUnsoldCommand.Execute(null);
        var goiSalesTruoc = f.SalesCalls.Count;

        Assert.True(vm.IsUnsoldDeleteMode);
        Assert.Equal(1001, vm.SelectedCount);
        Assert.False(vm.CanRequestDelete);
        Assert.Contains("Tối đa 1000 SP mỗi lần — bỏ bớt chọn", vm.DeleteDisabledReason);
        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Equal(goiSalesTruoc, f.SalesCalls.Count);                         // nút mờ: không đọc lại sales
        Assert.Empty(_confirms);
        Assert.Empty(f.CreateCalls);
    }

    [Fact]
    public async Task N3_ThuCong_HubCuTra400Days_BaoCanDeployHub_UnsoldKhongBiDoiLoi()
    {
        var (vm, f) = await ThuCong();
        vm.SelectAllUnsoldCommand.Execute(null);
        f.CreateFails = new HttpRequestException("Hub từ chối tạo yêu cầu xoá (400 days).");

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.Contains("Hub chưa cập nhật bản hỗ trợ xoá thủ công — cần deploy Hub", vm.DeleteMessage);
        Assert.DoesNotContain("400 days", vm.DeleteMessage);

        // Cùng lỗi ở chế độ unsold: không phải chuyện "Hub chưa hỗ trợ thủ công" → giữ nguyên thông điệp Hub.
        var (vm2, f2) = await LocSan();
        Tick(vm2, 1);
        f2.CreateFails = new HttpRequestException("Hub từ chối tạo yêu cầu xoá (400 days).");
        await vm2.RequestDeleteCommand.ExecuteAsync(null);
        Assert.DoesNotContain("deploy Hub", vm2.DeleteMessage);
        Assert.Contains("400 days", vm2.DeleteMessage);
    }

    [Fact]
    public async Task N3_ThuCong_LoiKhac_VanHienNguyenThongDiepHub()
    {
        var (vm, f) = await ThuCong();
        vm.SelectAllUnsoldCommand.Execute(null);
        f.CreateFails = new HttpRequestException("Hub từ chối tạo yêu cầu xoá (409 no-eligible-items).");

        await vm.RequestDeleteCommand.ExecuteAsync(null);

        Assert.DoesNotContain("deploy Hub", vm.DeleteMessage);
        Assert.Contains("Hub lọc lại và loại hết SP", vm.DeleteMessage);
    }

    // ─────────────── trạng thái đọc SP (lớp phủ trên lưới) ───────────────

    private static FakeShopee HaiShop()
    {
        var f = new FakeShopee();
        f.Shops.Add(Shop(7, "Shop Bảy"));
        f.Shops.Add(Shop(8, "Shop Tám"));
        f.Products[7] = [P(1), P(2)];
        f.Products[8] = [P(3)];
        return f;
    }

    [Fact]
    public async Task TaiSp_DangTai_DemHienDauBaCham_RoiCoDuLieu()
    {
        var f = HaiShop();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.ProductsGate = _ => gate.Task;
        var vm = NewVm(f);
        await vm.RefreshShopeeShopsAsync();
        Assert.Equal(TrangThaiTaiSp.ChuaChon, vm.TrangThaiTaiSp);

        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 7);        // lượt đọc bắt đầu, treo ở cổng
        Assert.Equal(TrangThaiTaiSp.DangTai, vm.TrangThaiTaiSp);
        Assert.True(vm.SpDangTai);
        Assert.True(vm.SpHienLopPhu);
        Assert.Equal("Tất cả (…)", vm.ShopeeTabAllText);
        Assert.Equal("Đang hoạt động (…)", vm.ShopeeTabLiveText);
        Assert.Equal("… SP", vm.ShopeeTotalText);

        gate.SetResult();
        await Dang(vm, TrangThaiTaiSp.CoDuLieu);
        Assert.False(vm.SpHienLopPhu);
        Assert.Equal("Tất cả (2)", vm.ShopeeTabAllText);
        Assert.Equal("2 SP", vm.ShopeeTotalText);
    }

    /// <summary>Đợi (tối đa vài giây) tới khi VM vào trạng thái mong muốn — lượt đọc do chọn shop chạy nền (fire-and-forget).</summary>
    private static async Task Dang(MainViewModel vm, TrangThaiTaiSp muon)
    {
        for (var i = 0; i < 500 && vm.TrangThaiTaiSp != muon; i++) await Task.Delay(10);
        Assert.Equal(muon, vm.TrangThaiTaiSp);
    }

    [Fact]
    public async Task TaiSp_ShopKhongCoSp_LaRong()
    {
        var f = HaiShop();
        f.Products[8] = [];
        var vm = await MoShop(NewVm(f), 8);
        Assert.Equal(TrangThaiTaiSp.Rong, vm.TrangThaiTaiSp);
        Assert.True(vm.SpRong);
        Assert.True(vm.SpHienLopPhu);
    }

    [Fact]
    public async Task TaiSp_Loi_HienLoi_ThuLaiChayLaiVaThanhCong()
    {
        var f = HaiShop();
        var fail = true;
        f.ProductsGate = _ => fail ? Task.FromException(new InvalidOperationException("Hub sập")) : Task.CompletedTask;
        var vm = NewVm(f);
        await vm.RefreshShopeeShopsAsync();
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 7);
        await Dang(vm, TrangThaiTaiSp.Loi);
        Assert.Equal("Hub sập", vm.LoiTaiSp);
        Assert.True(vm.SpLoi);
        Assert.Equal("Tất cả (0)", vm.ShopeeTabAllText);                    // lỗi: không còn "…" treo mãi

        fail = false;
        await vm.RefreshShopeeProductsCommand.ExecuteAsync(null);           // nút "Thử lại"
        Assert.Equal(TrangThaiTaiSp.CoDuLieu, vm.TrangThaiTaiSp);
        Assert.Equal("", vm.LoiTaiSp);
        Assert.Equal(2, vm.ShopeeProducts.Count);
    }

    [Fact]
    public async Task TaiSp_LuotCuVeMuon_KhongDeLuotMoi_VaSpinnerOLaiToiLuotMoiNhat()
    {
        var f = HaiShop();
        var cong = new Dictionary<int, TaskCompletionSource>();
        var goi = 0;
        f.ProductsGate = _ =>
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cong[++goi] = tcs;
            return tcs.Task;
        };
        var vm = NewVm(f);
        await vm.RefreshShopeeShopsAsync();
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 7);        // lượt 1 (shop 7)
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 8);        // lượt 2 (shop 8) — bấm sang shop khác ngay
        await Task.Delay(50);
        Assert.Equal(2, goi);

        cong[1].SetResult();                                                // lượt cũ xong trước
        await Task.Delay(100);
        Assert.Equal(TrangThaiTaiSp.DangTai, vm.TrangThaiTaiSp);            // vẫn quay: lượt mới nhất chưa xong
        Assert.Empty(vm.ShopeeProducts);

        cong[2].SetResult();
        await Dang(vm, TrangThaiTaiSp.CoDuLieu);
        Assert.Equal(["SP 3"], vm.ShopeeProducts.Select(r => r.Name).ToList());
    }

    [Fact]
    public async Task TaiSp_LuotCuLoiVeMuon_KhongDeLuotMoiDangTai()
    {
        var f = HaiShop();
        var cong = new List<TaskCompletionSource>();
        f.ProductsGate = _ =>
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cong.Add(tcs);
            return tcs.Task;
        };
        var vm = NewVm(f);
        await vm.RefreshShopeeShopsAsync();
        vm.SelectedHubShop = vm.HubShops.Single(s => s.ShopId == 7);
        await Task.Delay(30);
        var lam = vm.RefreshShopeeProductsAsync();                          // "Làm mới" lúc lượt 1 còn bay
        await Task.Delay(30);
        cong[0].SetException(new InvalidOperationException("lỗi lượt cũ"));
        await Task.Delay(100);
        Assert.Equal(TrangThaiTaiSp.DangTai, vm.TrangThaiTaiSp);
        Assert.Equal("", vm.LoiTaiSp);

        cong[1].SetResult();
        await lam;
        Assert.Equal(TrangThaiTaiSp.CoDuLieu, vm.TrangThaiTaiSp);
    }

    // ─────────────── 2026-12-11: SP Vi phạm + Chờ duyệt (bộ lọc, lọc con, cột hiện theo bộ lọc, dòng tóm tắt) ───────────────

    private static SellerShopProduct V(long id, string type, string? reason = null, string? kind = null, DateTimeOffset? deadline = null, long? price = null, bool gone = false) =>
        new(id, "SP " + id, "B" + id, SellerShopStatuses.Violation, price, price, price is null ? null : 3, null, null, Now, gone ? Now : null, null, Now.AddDays(-1), Cu,
            type, kind, reason, deadline);

    private static FakeShopee ShopCoViPham()
    {
        var f = ShopDaGhep();
        f.Products[7] = [P(1, veApp: Cu), P(2, "draft", Cu),
            V(10, SellerShopViolationTypes.Banned, "Hàng cấm", "Nội dung", Now.AddDays(5)), V(11, SellerShopViolationTypes.Banned, "Vi phạm bản quyền"),
            V(12, SellerShopViolationTypes.Deboosted, "Ảnh kém"), V(13, SellerShopViolationTypes.Deleted), V(14, SellerShopViolationTypes.Banned, gone: true),
            P(20, "reviewing", Cu) with { PriceMin = null, PriceMax = null, Stock = null }];
        f.Sales[7] = TinCay([new(1, null, 0)]);
        return f;
    }

    [Fact]
    public async Task ViPham_ChoDuyet_TabDemVaLoc()
    {
        var vm = await MoShop(NewVm(ShopCoViPham()), 7);

        Assert.Equal("Vi phạm (4)", vm.ShopeeTabViolationText);                       // 14 đã mất không tính
        Assert.Equal("Chờ duyệt (1)", vm.ShopeeTabReviewingText);
        Assert.Equal("Tất cả (7)", vm.ShopeeTabAllText);                              // 1 live + 1 nháp + 4 vi phạm + 1 chờ duyệt
        vm.IsShopeeTabViolation = true;
        Assert.Equal([10L, 11, 12, 13], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.IsShopeeTabReviewing = true;
        Assert.Equal([20L], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.IsShopeeTabLive = true;
        Assert.Equal([1L], vm.ShopeeProducts.Select(r => r.ItemId));                  // vi phạm KHÔNG lẫn vào "Đang hoạt động"
        Assert.Equal("Vi phạm", MainViewModel.ShopeeStatusName(SellerShopStatuses.Violation));
        Assert.Equal("Chờ duyệt", MainViewModel.ShopeeStatusName(SellerShopStatuses.Reviewing));
    }

    [Fact]
    public async Task ViPham_LocCon_TamKhoa_HanChe_DaXoa_KemSo()
    {
        var vm = await MoShop(NewVm(ShopCoViPham()), 7);
        vm.IsShopeeTabViolation = true;

        Assert.True(vm.ShowViolationSub);
        Assert.Equal("Tất cả loại (4)", vm.ViolSubAllText);
        Assert.Equal("Tạm khoá (2)", vm.ViolSubBannedText);
        Assert.Equal("Hạn chế hiển thị (1)", vm.ViolSubDeboostedText);
        Assert.Equal("Đã xoá bởi Shopee (1)", vm.ViolSubDeletedText);
        vm.IsViolSubBanned = true;
        Assert.Equal([10L, 11], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.IsViolSubDeleted = true;
        Assert.Equal([13L], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.IsViolSubAll = true;
        Assert.Equal(4, vm.ShopeeProducts.Count);
        vm.IsShopeeTabLive = true;
        Assert.False(vm.ShowViolationSub);
    }

    [Fact]
    public void ViPham_LyDoCoHuongDan_OLuoiChiHienLyDoNgan_TooltipCoHuongDan_DongCuVanNhuCu()
    {
        var chiTiet = new ShopeeProductRow(V(30, SellerShopViolationTypes.Banned, "BPPB - Hàng giả/nhái" + SellerShopViolation.DetailSeparator + "Sản phẩm bị tạm khóa vì có dấu hiệu là hàng giả/nhái.", "Nội dung", Now.AddDays(3)), null, false);
        Assert.Equal("BPPB - Hàng giả/nhái", chiTiet.ViolationReasonText);
        Assert.Equal("Sản phẩm bị tạm khóa vì có dấu hiệu là hàng giả/nhái.", chiTiet.ViolationReasonDetail);
        Assert.True(chiTiet.CoViolationReasonDetail);
        Assert.Equal("Tạm khoá — BPPB - Hàng giả/nhái", chiTiet.ViolationCompact);               // cột gọn chỉ dùng lý do ngắn
        Assert.Contains("Lý do: BPPB - Hàng giả/nhái", chiTiet.ViolationTooltip);
        Assert.DoesNotContain("hàng giả/nhái.", chiTiet.ViolationTooltip);                      // tooltip chung không in hướng dẫn dài
        Assert.DoesNotContain("Lý do", chiTiet.ViolationTooltipKhac);
        Assert.Contains("Loại: Tạm khoá", chiTiet.ViolationTooltipKhac);
        Assert.True(chiTiet.CoViolationTooltipKhac);

        var cu = new ShopeeProductRow(V(31, SellerShopViolationTypes.Banned, "4935"), null, false);   // dòng cũ còn là MÃ: hiện như trước, không tooltip chi tiết
        Assert.Equal("4935", cu.ViolationReasonText);
        Assert.Equal("", cu.ViolationReasonDetail);
        Assert.False(cu.CoViolationReasonDetail);
        Assert.Equal("Tạm khoá — 4935", cu.ViolationCompact);

        var khong = new ShopeeProductRow(V(32, SellerShopViolationTypes.Deleted), null, false);
        Assert.Equal("", khong.ViolationReasonText);
        Assert.Equal("", khong.ViolationReasonDetail);
    }

    [Fact]
    public async Task ViPham_DongHienLoaiLyDoHan_TatCaCoCotGon()
    {
        var vm = await MoShop(NewVm(ShopCoViPham()), 7);
        vm.IsShopeeTabViolation = true;
        var r10 = vm.ShopeeProducts.Single(r => r.ItemId == 10);
        Assert.Equal("Tạm khoá", r10.ViolationTypeText);
        Assert.Equal("Nội dung", r10.ViolationKindText);
        Assert.Equal("Hàng cấm", r10.ViolationReasonText);
        Assert.Equal(MainViewModel.DayText(Now.AddDays(5)), r10.ViolationDeadlineText);
        Assert.Equal("Tạm khoá — Hàng cấm", r10.ViolationCompact);
        Assert.Contains("Lý do: Hàng cấm", r10.ViolationTooltip);
        Assert.Equal("Đã xoá bởi Shopee", vm.ShopeeProducts.Single(r => r.ItemId == 13).ViolationTypeText);
        Assert.Equal("Đã xoá bởi Shopee", vm.ShopeeProducts.Single(r => r.ItemId == 13).ViolationCompact);   // không lý do → chỉ loại
        vm.IsShopeeTabAll = true;
        Assert.Equal("", vm.ShopeeProducts.Single(r => r.ItemId == 1).ViolationCompact);                  // SP thường: rỗng
        Assert.Equal("Vi phạm", vm.ShopeeProducts.Single(r => r.ItemId == 11).StatusText);
    }

    [Fact]
    public async Task Cot_HienTheoBoLoc()
    {
        var vm = await MoShop(NewVm(ShopCoViPham()), 7);

        // Tất cả: cột cũ + cột Vi phạm gọn, không có cột chi tiết vi phạm / Cập nhật.
        Assert.Equal(new ShopeeCot(true, true, true, true, true, true, false, false, true), vm.CotHienThi);
        Assert.True(vm.CotViolCompactWidth > 0 && vm.CotViolReasonWidth == 0 && vm.CotUpdatedWidth == 0 && vm.CotVeAppWidth > 0);
        vm.IsShopeeTabLive = true;
        Assert.Equal(new ShopeeCot(true, true, true, true, true, true, false, false, false), vm.CotHienThi);
        Assert.Equal(0, vm.CotViolCompactWidth);

        vm.IsShopeeTabViolation = true;                                               // có giá ở SP 10…: giá + tồn hiện
        Assert.Equal(new ShopeeCot(false, false, false, false, false, false, true, true, false), vm.CotHienThi with { Price = false, Stock = false });
        Assert.Equal((0d, 0d, 0d, 0d, 0d), (vm.CotStatusWidth, vm.CotVeAppWidth, vm.CotLastSoldWidth, vm.CotOrderCountWidth, vm.CotCreatedWidth));
        Assert.True(vm.CotViolTypeWidth > 0 && vm.CotViolKindWidth > 0 && vm.CotViolReasonWidth > 0 && vm.CotViolDeadlineWidth > 0 && vm.CotUpdatedWidth > 0);
        Assert.Equal(0, vm.CotModifiedWidth);                                         // "Sửa" nhường chỗ cho "Cập nhật"
        Assert.Equal(0, vm.CotViolCompactWidth);

        vm.IsShopeeTabReviewing = true;                                               // SP chờ duyệt không có giá / tồn → ẩn
        Assert.Equal(new ShopeeCot(false, false, false, false, false, false, true, false, false), vm.CotHienThi);
        Assert.Equal((0d, 0d, 0d), (vm.CotPriceWidth, vm.CotStockWidth, vm.CotViolReasonWidth));
        Assert.True(vm.CotUpdatedWidth > 0);

        vm.IsShopeeTabGone = true;                                                    // trở về cột cũ
        Assert.True(vm.CotPriceWidth > 0 && vm.CotStatusWidth > 0 && vm.CotModifiedWidth > 0 && vm.CotUpdatedWidth == 0);
    }

    [Fact]
    public void Cot_Cho_ThuanTheoTab()
    {
        Assert.False(ShopeeCot.Cho(ShopeeProductTab.Violation, coGia: true, coTon: true).Sales);
        Assert.True(ShopeeCot.Cho(ShopeeProductTab.Violation, true, false).Price);
        Assert.False(ShopeeCot.Cho(ShopeeProductTab.Violation, true, false).Stock);
        Assert.False(ShopeeCot.Cho(ShopeeProductTab.Reviewing, false, false).Price);
        Assert.True(ShopeeCot.Cho(ShopeeProductTab.Draft, false, false).Price);       // tab cũ: luôn đủ cột như trước
        Assert.True(ShopeeCot.Cho(ShopeeProductTab.All, false, false).ViolationCompact);
    }

    [Fact]
    public async Task ViPham_LocTrungSkuVaKhongBanDuoc_VanChay()
    {
        var f = ShopCoViPham();
        f.Products[7] = [P(1, veApp: Cu), V(10, SellerShopViolationTypes.Banned, "R") with { ParentSku = "B1" }, P(20, "reviewing", Cu)];
        var vm = await MoShop(NewVm(f), 7);

        vm.ShopeeDuplicatesOnly = true;                                               // SP 1 (live) trùng SKU với SP 10 (vi phạm): vẫn tính là trùng
        Assert.Equal([1L, 10], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.ShopeeDuplicatesOnly = false;
        vm.UnsoldFilterOn = true;                                                     // "không bán được" chỉ áp cho SP đang hoạt động ⇒ tab Vi phạm KHÔNG bị lọc này làm rỗng (2026-12-11)
        vm.IsShopeeTabViolation = true;
        Assert.Equal([10L], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal("", vm.LuoiTrongText);
        vm.IsShopeeTabAll = true;
        vm.UnsoldFilterOn = false;
        Assert.False(vm.ShopeeProducts.Single(r => r.ItemId == 10).CanSelect);      // vi phạm không tick xoá được
    }

    // ─────────────── Vòng sửa phản biện 2026-12-11 ───────────────

    private static SellerShopProduct Co(long id) => P(id, veApp: Cu) with { ViolationType = SellerShopViolationTypes.Deboosted, ViolationReason = "Giá bất thường" };

    [Fact]
    public async Task HanCheHienThi_LaCoTrenSpLive_VanLive_ThemVaoTabViPham_VanTickDuoc()
    {
        var f = ShopCoViPham();
        f.Products[7] = [P(1, veApp: Cu), Co(2), V(10, SellerShopViolationTypes.Banned, "R")];
        var vm = await MoShop(NewVm(f), 7);

        Assert.Equal("Đang hoạt động (2)", vm.ShopeeTabLiveText);                      // SP bị cờ vẫn là live
        Assert.Equal("Vi phạm (2)", vm.ShopeeTabViolationText);                         // …và cũng nằm ở tab Vi phạm
        vm.IsShopeeTabLive = true;
        Assert.Equal([1L, 2], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.IsShopeeTabViolation = true;
        Assert.Equal([2L, 10], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal("Hạn chế hiển thị (1)", vm.ViolSubDeboostedText);
        vm.IsViolSubDeboosted = true;
        var r2 = Assert.Single(vm.ShopeeProducts);
        Assert.Equal(2, r2.ItemId);
        Assert.Equal("Hạn chế hiển thị", r2.ViolationTypeText);
        Assert.Equal("Giá bất thường", r2.ViolationReasonText);
        Assert.Equal("Hạn chế hiển thị — Giá bất thường", r2.ViolationCompact);
        Assert.Equal("Đang hoạt động", r2.StatusText);
        Assert.True(r2.CanSelect);                                                      // SP đang bán: vẫn tick xoá được
        Assert.False(vm.ShopeeProducts.Count == 0);

        vm.IsViolSubAll = true;
        Assert.False(vm.ShopeeProducts.Single(r => r.ItemId == 10).CanSelect);          // vi phạm thật: không
    }

    [Fact]
    public async Task HanCheHienThi_LocKhongBanDuocVanApDung()
    {
        var f = ShopCoViPham();
        f.Products[7] = [Co(2), P(3, veApp: Cu)];
        f.Sales[7] = TinCay([new(2, null, 0), new(3, Now.AddDays(-1), 4)]);       // 3 vừa bán; 2 chưa bán
        var vm = await MoShop(NewVm(f), 7);
        vm.UnsoldFilterOn = true;
        vm.IsShopeeTabViolation = true;
        Assert.Equal([2L], vm.ShopeeProducts.Select(r => r.ItemId));
    }

    [Fact]
    public async Task XemDaChon_TrenTabViPham_DungBoCotCuaDangHoatDong()
    {
        var f = ShopCoViPham();
        f.Products[7] = [P(1, veApp: Cu), Co(2), V(10, SellerShopViolationTypes.Banned, "R")];
        var vm = await MoShop(NewVm(f), 7);
        vm.IsShopeeTabViolation = true;
        Assert.True(vm.CotHienThi.ViolationDetail);
        Assert.Equal(0, vm.CotStatusWidth);

        vm.ShopeeProducts.Single(r => r.ItemId == 2).IsSelected = true;
        vm.ChiXemDaChon = true;

        Assert.Equal(ShopeeCot.Cho(ShopeeProductTab.Live, true, true), vm.CotHienThi);   // SP đã chọn là SP đang bán: cột như tab Đang hoạt động
        Assert.True(vm.CotStatusWidth > 0 && vm.CotVeAppWidth > 0 && vm.CotViolReasonWidth == 0);
        vm.ChiXemDaChon = false;
        Assert.True(vm.CotHienThi.ViolationDetail);                                      // thoát chế độ xem: về cột của tab Vi phạm
    }

    [Fact]
    public async Task SkuTrung_KhongTinhSpDaXoaBoiShopee_VanTinhTamKhoaVaHanChe()
    {
        var f = ShopCoViPham();
        f.Products[7] = [P(1, veApp: Cu), V(13, SellerShopViolationTypes.Deleted) with { ParentSku = "B1" }];
        var vm = await MoShop(NewVm(f), 7);
        vm.ShopeeDuplicatesOnly = true;
        Assert.Empty(vm.ShopeeProducts);                                                 // đã khỏi shop: không chiếm SKU

        f.Products[7] = [P(1, veApp: Cu), V(14, SellerShopViolationTypes.Banned) with { ParentSku = "B1" }, Co(2) with { ParentSku = "B1" }];
        vm = await MoShop(NewVm(f), 7);
        vm.ShopeeDuplicatesOnly = true;
        Assert.Equal([1L, 14, 2], vm.ShopeeProducts.Select(r => r.ItemId));
    }

    [Fact]
    public async Task DoRongCot_UserKeoThiNho_CotAnLuon0_HienLaiDungDoRongUser()
    {
        var vm = await MoShop(NewVm(ShopCoViPham()), 7);
        Assert.True(vm.CotPriceWidth > 0);
        vm.CotPriceWidth = 222;                                                          // WPF ghi ngược khi user kéo đầu cột (binding TwoWay)
        vm.CotPriceWidth = double.NaN;                                                   // giá trị rác (cột tự co) bị bỏ qua
        vm.CotPriceWidth = 0;
        Assert.Equal(222, vm.CotPriceWidth);

        vm.IsShopeeTabReviewing = true;                                                  // SP chờ duyệt không có giá → cột ẩn
        Assert.Equal(0, vm.CotPriceWidth);
        vm.CotPriceWidth = 333;                                                          // ghi khi đang ẩn: vẫn nhớ, nhưng cột ẩn luôn 0
        Assert.Equal(0, vm.CotPriceWidth);
        vm.IsShopeeTabLive = true;
        Assert.Equal(333, vm.CotPriceWidth);
    }

    [Fact]
    public async Task DoRongCot_BaoDoiKhiDoiBoLoc_VaXamlBindTwoWay()
    {
        var vm = await MoShop(NewVm(ShopCoViPham()), 7);
        var doi = new List<string>();
        vm.PropertyChanged += (_, e) => doi.Add(e.PropertyName ?? "");
        vm.IsShopeeTabViolation = true;
        Assert.Contains(nameof(MainViewModel.CotViolReasonWidth), doi);
        Assert.Contains(nameof(MainViewModel.CotStatusWidth), doi);

        // Guard nguồn XAML: mọi cột Cot*Width bind TwoWay (OneWay sẽ bị THAY mất khi user kéo đầu cột → lần đổi bộ lọc sau cột không ẩn / hiện đúng).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShopeeTools.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "app", "ProductMan", "Shopee.ProductMan", "ProductManView.xaml"));
        var ds = System.Text.RegularExpressions.Regex.Matches(xaml, @"Width=""\{Binding Data\.Cot\w+Width[^}]*\}[^}]*\}""").Select(m => m.Value).ToList();
        Assert.True(ds.Count >= 14, string.Join("\n", ds));
        Assert.All(ds, d => Assert.Contains("Mode=TwoWay", d));
        // …và mọi thuộc tính Cot*Width của VM có setter.
        foreach (var p in typeof(MainViewModel).GetProperties().Where(p => p.Name.StartsWith("Cot") && p.Name.EndsWith("Width")))
            Assert.True(p.SetMethod is not null, p.Name);
    }

    [Fact]
    public async Task TomTat_CoViPhamVaChoDuyet_HienSo_KhongCoThiKhongHien()
    {
        var f = ShopCoViPham();
        f.Shops[0] = f.Shops[0] with { Counts = new() { ["live"] = 1, ["draft"] = 1, ["violation"] = 4, ["reviewing"] = 1 } };
        var vm = await MoShop(NewVm(f), 7);
        Assert.Contains("Bản nháp 1 · Vi phạm 4 · Chờ duyệt 1 · Không còn 0", vm.SelectedHubShop!.CountsText);

        var g = await MoShop(NewVm(ShopDaGhep()), 7);                                 // shop không có SP vi phạm: dòng tóm tắt như cũ
        Assert.DoesNotContain("Vi phạm", g.SelectedHubShop!.CountsText);
        Assert.DoesNotContain("Chờ duyệt", g.SelectedHubShop!.CountsText);
    }
}
