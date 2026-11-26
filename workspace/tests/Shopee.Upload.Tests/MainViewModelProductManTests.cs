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

        public void OpenUrl(string url) { }
    }

    private List<string> _confirms = [];

    /// <summary>Độ trễ giả mặc định: xong ngay (debounce không làm chậm test). Test debounce tiêm <see cref="ManualDelay"/>.</summary>
    private MainViewModel NewVm(FakeShopee shopee, bool confirm = true, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _confirms = [];
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        return new MainViewModel(store, a => a(), q => { _confirms.Add(q); return confirm; }, showBrowserFeatures: false, shopeeShops: shopee, now: () => Now,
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
        return vm;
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

        vm.ShopeeSearch = "SP 3";
        Assert.Equal([3L], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.ShopeeSearch = "";
        vm.IsShopeeTabDraft = true;                                                  // nháp không bao giờ nằm trong kết quả lọc
        Assert.Empty(vm.ShopeeProducts);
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
        f.Sales[7] = new SellerShopSalesResponse(1, Cu.AddDays(-30), items, Now.AddDays(-9), Now.AddDays(-9),
            new SellerShopOrderGap(Now.AddDays(-9), Now), new SellerShopOrderMatch(40, 40, 10));
        var vm = await MoShop(NewVm(f), 7);
        Assert.False(vm.CoCanhBaoDuLieu);                          // lọc tắt: chưa có cờ

        vm.UnsoldFilterOn = true;

        var dong = vm.UnsoldWarning.Split('\n');
        Assert.Equal(3, dong.Length);
        Assert.StartsWith($"Shop check đơn chưa đẩy đơn lên Hub từ {MainViewModel.DayText(Now.AddDays(-9))}", dong[0]);
        Assert.StartsWith($"Từ {Now.AddDays(-9).ToLocalTime():dd/MM/yyyy} đến {Now.ToLocalTime():dd/MM/yyyy} không có đơn nào trên Hub", dong[1]);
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
}
