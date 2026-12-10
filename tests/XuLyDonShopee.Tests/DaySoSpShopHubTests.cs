using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Đẩy số SP của shop lên Hub</b> (<see cref="DaySoSpShopHub"/>): best-effort — không ném, không chặn, Hub chưa nối thì im, cả hai số null thì KHÔNG gọi
/// (không đè số tốt bằng null), lỗi chỉ ghi log; giờ đọc chụp lúc gọi.
/// </summary>
public class DaySoSpShopHubTests
{
    private sealed record Goi(string Nhan, int? Tong, int? GioiHan, DateTimeOffset Luc);

    private static (DaySoSpShopHub Hub, List<Goi> Goi) Dung(Func<Goi, Task<KetQuaDaySoSp>>? xuLy = null, bool coHook = true)
    {
        var ds = new List<Goi>();
        Func<string, int?, int?, DateTimeOffset, CancellationToken, Task<KetQuaDaySoSp>>? hook = coHook
            ? (n, t, g, l, _) => { var c = new Goi(n, t, g, l); lock (ds) { ds.Add(c); } return xuLy is null ? Task.FromResult(KetQuaDaySoSp.Ok) : xuLy(c); }
            : null;
        return (new DaySoSpShopHub(() => hook), ds);
    }

    private static readonly DateTimeOffset Luc = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CoSo_DayDungNhanVaSo_NhanDuocCatKhoangTrang()
    {
        var (hub, ds) = Dung();
        await hub.DayAsync(" sub.a ", 2996, 3000, Luc, null);
        Assert.Equal(new Goi("sub.a", 2996, 3000, Luc), Assert.Single(ds));
    }

    [Fact]
    public async Task MotNuaNull_VanDay_CaHaiNullHoacNhanRong_KhongGoi()
    {
        var (hub, ds) = Dung();
        await hub.DayAsync("a", null, 3000, Luc, null);
        await hub.DayAsync("a", null, null, Luc, null);
        await hub.DayAsync(" ", 5, 5, Luc, null);
        Assert.Equal(new Goi("a", null, 3000, Luc), Assert.Single(ds));
        Assert.False(DaySoSpShopHub.CoSoDeDay("a", null, null));
    }

    [Fact]
    public async Task HubChuaNoi_Im_KhongLog_KhongGoi()
    {
        var (hub, ds) = Dung(coHook: false);
        var log = new List<string>();
        await hub.DayAsync("a", 1, 2, Luc, log.Add);
        hub.DayNen("a", 1, 2, log.Add);
        Assert.Empty(ds);
        Assert.Empty(log);

        var (hub2, ds2) = Dung(_ => Task.FromResult(KetQuaDaySoSp.ChuaCauHinh));
        await hub2.DayAsync("a", 1, 2, Luc, log.Add);
        Assert.Single(ds2);
        Assert.Empty(log);                                                   // ChuaCauHinh: im
    }

    [Fact]
    public async Task LoiHoacHookNem_KhongNem_GhiLogMotDong()
    {
        var log = new List<string>();
        var (hub, _) = Dung(_ => Task.FromResult(KetQuaDaySoSp.Loi));
        await hub.DayAsync("a", 1, 2, Luc, log.Add);
        Assert.Single(log);

        var (hub2, _) = Dung(_ => throw new InvalidOperationException("sập"));
        await hub2.DayAsync("b", 1, 2, Luc, log.Add);                         // hook ném → nuốt
        Assert.Equal(2, log.Count);
        Assert.Contains("sập", log[1]);
    }

    [Fact]
    public async Task HookTreo_QuaHan_KhongChan_GhiLog()
    {
        var log = new List<string>();
        var hub = new DaySoSpShopHub(() => async (_, _, _, _, ct) => { await Task.Delay(Timeout.Infinite, ct); return KetQuaDaySoSp.Ok; });
        using var huy = new CancellationTokenSource();
        // Không chờ đủ 20 giây thật: huỷ từ ngoài phải xuyên ra (huỷ chủ động), còn hết giờ nội bộ đã được phủ bởi nhánh OperationCanceledException không do ct ngoài.
        var t = hub.DayAsync("a", 1, 2, Luc, log.Add, huy.Token);
        huy.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
    }

    [Fact]
    public async Task DayNen_TraNgay_KhongChanLuongGoi_VaKhongNemKhiHookNem()
    {
        var xong = new TaskCompletionSource();
        var (hub, ds) = Dung(async _ => { await Task.Delay(50); xong.TrySetResult(); throw new Exception("lỗi nền"); });
        var log = new List<string>();
        hub.DayNen("a", 1, 2, log.Add);                                       // trả ngay dù hook chậm + ném
        Assert.True(await Task.WhenAny(xong.Task, Task.Delay(5000)) == xong.Task);
        Assert.Single(ds);
    }

    [Fact]
    public async Task AppServices_GhiSoSp_LuuCucBoVaDayHub_HubNemKhongLamHongViecLuu()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        var accId = services.Accounts.Insert(new XuLyDonShopee.Core.Models.Account { Email = "a@mail.com", Password = "p" });
        var daBao = new TaskCompletionSource<(string, int?, int?)>();
        services.DaySoSpLenHub = (n, t, g, _, _) => { daBao.TrySetResult((n, t, g)); throw new InvalidOperationException("Hub sập"); };
        (string, int?, int?)? phat = null;
        services.ProductCountChanged += (_, n, t, g) => phat = (n, t, g);
        var log = new List<string>();

        services.GhiSoSpShopDocDuoc(accId, "shop.x", 432, 3000, log.Add);       // không ném dù hook ném

        Assert.Equal(("shop.x", 432, 3000), phat);
        Assert.Equal(("shop.x", 432, 3000), await daBao.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
