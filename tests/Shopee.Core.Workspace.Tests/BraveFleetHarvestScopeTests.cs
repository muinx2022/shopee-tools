using Shopee.Core.Browser;

namespace Shopee.Core.Tests;

/// <summary>
/// GĐ4 — phạm vi RIÊNG của Harvest trong BraveFleet. Harvest chạy chung process với check đơn + Product Man; quét/dọn của Harvest chỉ được đụng
/// Brave có <c>--user-data-dir</c> dưới <c>WorkspaceRoot\persistent-data\harvest-profiles</c>. Brave của check đơn (2 lane) và Product Man
/// KHÔNG BAO GIỜ bị chọn; ngược lại lượt quét của check đơn không biết root Harvest.
/// </summary>
public class BraveFleetHarvestScopeTests
{
    private const string HarvestRoot = @"C:\Users\u\AppData\Roaming\ShopeeBackend\Workspace\persistent-data\harvest-profiles";
    // Brave của check đơn: gốc dữ liệu Suite (2 lane: chính + Xem) — ngoài harvest-profiles.
    private const string OrdersRootSuite = @"C:\Users\u\AppData\Roaming\ShopeeSuite\persistent-data";
    private const string OrdersRootLegacy = @"C:\Users\u\AppData\Roaming\XuLyDonShopee\profiles";
    private static readonly TimeSpan Gia = TimeSpan.FromMinutes(30);
    private static readonly string[] Khong = [];

    [Theory]
    [InlineData(OrdersRootSuite + @"\1-brave")]
    [InlineData(OrdersRootSuite + @"\xem-brave")]
    [InlineData(OrdersRootLegacy + @"\1-brave")]
    [InlineData(@"C:\Users\u\AppData\Roaming\ShopeeBackend\Workspace\persistent-data\khac\p1")]
    [InlineData(@"C:\Users\u\AppData\Roaming\ShopeeBackend\Workspace\persistent-data\harvest-profiles-cu\acc-1")]   // cùng tiền tố, khác thư mục
    [InlineData(@"C:\Users\u\AppData\Local\BraveSoftware\Brave-Browser\User Data")]                                     // Brave cá nhân
    public void LuotQuetHarvest_KhongBaoGioChonBraveNgoaiRootHarvest(string dir)
    {
        foreach (var killAll in new[] { true, false })
            foreach (var tuoi in new TimeSpan?[] { Gia, null, TimeSpan.Zero })
                Assert.False(BraveFleet.HarvestSweepTargets(dir, HarvestRoot, tuoi, killAll, Khong));
    }

    [Fact]
    public void LuotQuetHarvest_ChonMoCoiDuoiRootHarvest_ChuaHoSoDangHoatDong_VaTienTrinhNon()
    {
        var acc = HarvestRoot + @"\acc-1";
        Assert.True(BraveFleet.HarvestSweepTargets(acc, HarvestRoot, Gia, killAll: false, Khong));
        Assert.True(BraveFleet.HarvestSweepTargets(acc, HarvestRoot, TimeSpan.Zero, killAll: true, Khong));          // lúc thoát/khởi động: dọn hết
        Assert.False(BraveFleet.HarvestSweepTargets(acc, HarvestRoot, Gia, killAll: false, [acc]));                  // đang chạy thật → chừa
        Assert.False(BraveFleet.HarvestSweepTargets(acc, HarvestRoot, TimeSpan.FromSeconds(3), killAll: false, Khong)); // non → chừa
        Assert.False(BraveFleet.HarvestSweepTargets(acc, "", Gia, killAll: true, Khong));                            // chưa đặt root → không chọn gì
    }

    [Fact]
    public void LuotQuetCuaCheckDon_KhongChonBraveCuaHarvest()
    {
        // Check đơn đăng ký root của nó (định kỳ/ chỉ-khởi-động); profile Harvest nằm ngoài các root đó → không bao giờ bị chọn.
        var harvestProfile = HarvestRoot + @"\acc-1";
        foreach (var killAll in new[] { true, false })
            Assert.False(BraveFleet.LaMoCoiCanGiet(harvestProfile, Gia, killAll, [OrdersRootSuite], [OrdersRootLegacy], Khong));
    }

    [Fact]
    public void RootHarvest_ChuanHoa_BoDauGachCuoi()
    {
        BraveFleet.SetHarvestRoot(@"C:\Data\Harvest-Profiles\");
        try
        {
            Assert.NotNull(BraveFleet.HarvestRoot);
            Assert.EndsWith("harvest-profiles", BraveFleet.HarvestRoot!, StringComparison.OrdinalIgnoreCase);   // bỏ dấu \ cuối
            Assert.False(BraveFleet.HarvestRoot!.EndsWith("\\"));
        }
        finally { BraveFleet.SetHarvestRoot(HarvestRoot); }
    }

    [Theory]
    [InlineData(0, false, true)]    // không có exe cũ → quét
    [InlineData(1, false, false)]   // ShopeeHarvest.exe cũ đang chạy → Brave của nó trông như mồ côi → Suite KHÔNG quét
    [InlineData(2, false, false)]
    [InlineData(1, true, true)]     // lúc thoát tab (chỉ root Harvest, kèm exe cũ) vẫn dọn phần của mình
    public void ExeHarvestCuChayCungLuc_LuotQuetDinhKyBoQua(int exeCu, bool ignoreSole, bool expected)
    {
        Assert.Equal(expected, BraveFleet.ShouldSweepHarvest(exeCu, ignoreSole));
    }
}
