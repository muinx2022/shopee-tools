using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>Bảng tiến độ gắn video nhiều tiến trình cập nhật theo từng SP khi extension báo <c>đã gắn N</c>.</summary>
public class TienDoGanVideoTheoSpTests
{
    [Theory]
    [InlineData("Gắn video: SP 93/213 — sku (saving); đã gắn 92, lỗi 4, bỏ qua 10. Đừng đóng tab Seller Centre này.", 92)]
    [InlineData("đã gắn 0, lỗi 0, bỏ qua 0", 0)]
    [InlineData("ĐÃ GẮN 55, lỗi 1", 55)]
    [InlineData("Đã Gắn 7", 7)]
    [InlineData("đã gắn  40", 40)]
    public void DocSoDaGanTuTienDo_KhopCum_TraSo(string text, int mong)
        => Assert.Equal(mong, XemLaneHost.DocSoDaGanTuTienDo(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("đang gắn video")]
    [InlineData("đã gắn")]
    [InlineData("đã gắn , lỗi 1")]
    [InlineData("đã gắn -3")]
    [InlineData("lỗi 4, bỏ qua 10")]
    [InlineData("đã gắn 9999999999")]
    public void DocSoDaGanTuTienDo_KhongKhop_TraNull(string? text)
        => Assert.Null(XemLaneHost.DocSoDaGanTuTienDo(text));

    [Fact]
    public async Task HaiSlot_Bao40Va55_BangHienGan95Tren426_DangChay()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        NapShop426(rig);

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var slot1Bao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot2Bao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanGanVideoTrenPhien = async (phien, shop, _, ids, baoTienDo, khiDaGui, ct) =>
        {
            var slot = SlotCua(phien);
            khiDaGui();
            var n = slot == 1 ? 40 : 55;
            baoTienDo(CauDaGan(shop, n));
            (slot == 1 ? slot1Bao : slot2Bao).TrySetResult();
            await choTiep.Task.WaitAsync(ct);
            return XongHet(ids);
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await slot1Bao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await slot2Bao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 } && moi.Dong[0].TomTat.Contains("gắn 95/426 SP", StringComparison.Ordinal));
        Assert.Contains("gắn 95/426 SP", moi!.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.DangLam, moi.Dong[0].TrangThai);
        Assert.Contains("gắn xong 95/426", moi.Cau);
        Assert.True(moi.DangChay);

        choTiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task SlotXongLo_BaoXongNhomSp_KhongCongDup()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        NapShop426(rig);

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var slot1Bao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot2Bao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot1TraLo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choKet = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot1Lan = 0;
        rig.Host.ThanGanVideoTrenPhien = async (phien, shop, _, ids, baoTienDo, khiDaGui, ct) =>
        {
            var slot = SlotCua(phien);
            khiDaGui();
            if (slot == 1 && Interlocked.Increment(ref slot1Lan) == 1)
            {
                baoTienDo(CauDaGan(shop, 40));
                slot1Bao.TrySetResult();
                await slot1TraLo.Task.WaitAsync(ct);
                return XongDau(ids, 40);
            }
            if (slot == 2)
            {
                baoTienDo(CauDaGan(shop, 55));
                slot2Bao.TrySetResult();
                await choKet.Task.WaitAsync(ct);
                return XongHet(ids);
            }
            await choKet.Task.WaitAsync(ct);
            return XongHet(ids);
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await slot1Bao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await slot2Bao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 } && moi.Dong[0].TomTat.Contains("gắn 95/426 SP", StringComparison.Ordinal));

        slot1TraLo.TrySetResult();
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 }
            && moi.Dong[0].TomTat.Contains("gắn 95/426 SP", StringComparison.Ordinal)
            && moi.Cau.Contains("gắn xong 95/426", StringComparison.Ordinal));
        Assert.Contains("gắn 95/426 SP", moi!.Dong[0].TomTat);
        Assert.DoesNotContain("gắn 135/426", moi.Dong[0].TomTat);
        Assert.DoesNotContain("gắn xong 135/", moi.Cau);
        Assert.Equal(TrangThaiShopTienDo.DangLam, moi.Dong[0].TrangThai);

        choKet.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
        Assert.NotNull(moi);
        Assert.Equal(TrangThaiShopTienDo.Xong, moi!.Dong[0].TrangThai);
        Assert.Contains("gắn xong 426/426 SP", moi.Dong[0].TomTat);
    }

    [Fact]
    public async Task SlotLoi_XoaSoTam_KhongKet()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        NapShop(rig, 10);

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var slot1Bao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot1TraLoi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot1LoiXong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choKet = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot2Vao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot1Lan = 0;
        rig.Host.ThanGanVideoTrenPhien = async (phien, shop, _, ids, baoTienDo, khiDaGui, ct) =>
        {
            var slot = SlotCua(phien);
            khiDaGui();
            if (slot == 2)
            {
                slot2Vao.TrySetResult();
                await choKet.Task.WaitAsync(ct);
                return XongHet(ids);
            }
            if (Interlocked.Increment(ref slot1Lan) == 1)
            {
                baoTienDo(CauDaGan(shop, 3));
                slot1Bao.TrySetResult();
                await slot1TraLoi.Task.WaitAsync(ct);
                slot1LoiXong.TrySetResult();
                return new KetQuaGanVideoMotShop(false, "còn lỗi", "other", false,
                    Array.Empty<SpGanVideoKetQua>(),
                    Array.Empty<SpGanVideoKetQua>(),
                    Array.Empty<SpGanVideoKetQua>());
            }
            await choKet.Task.WaitAsync(ct);
            return XongHet(ids);
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await slot1Bao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await slot2Vao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 } && moi.Dong[0].TomTat.Contains("gắn 3/10 SP", StringComparison.Ordinal));

        slot1TraLoi.TrySetResult();
        await slot1LoiXong.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 } && !moi.Dong[0].TomTat.Contains("gắn 3/10 SP", StringComparison.Ordinal));
        Assert.DoesNotContain("gắn 3/10 SP", moi!.Dong[0].TomTat);
        Assert.DoesNotContain("gắn xong 3/10", moi.Cau);
        Assert.NotEqual(TrangThaiShopTienDo.Xong, moi.Dong[0].TrangThai);

        choKet.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task SlotHuy_XoaSoTam_KhongKet()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        NapShop(rig, 10);

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var slot1Bao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        rig.Host.ThanGanVideoTrenPhien = async (phien, shop, _, _, baoTienDo, khiDaGui, ct) =>
        {
            khiDaGui();
            if (SlotCua(phien) == 1)
            {
                baoTienDo(CauDaGan(shop, 4));
                slot1Bao.TrySetResult();
            }
            await Task.Delay(Timeout.Infinite, ct);
            return XongHet(null);
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, cts.Token, 2, null);
        await slot1Bao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 } && moi.Dong[0].TomTat.Contains("gắn 4/10 SP", StringComparison.Ordinal));

        cts.Cancel();
        var kq = await chay;
        Assert.True(kq.Started);
        Assert.NotNull(moi);
        Assert.DoesNotContain("gắn 4/10 SP", moi!.Dong[0].TomTat);
        Assert.DoesNotContain("gắn xong 4/10", moi.Cau ?? "");
    }

    [Fact]
    public async Task SoTamVuotTong_KepVeK()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        NapShop(rig, 10);

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var daBao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanGanVideoTrenPhien = async (_, shop, _, ids, baoTienDo, khiDaGui, ct) =>
        {
            khiDaGui();
            baoTienDo(CauDaGan(shop, 99));
            daBao.TrySetResult();
            await choTiep.Task.WaitAsync(ct);
            return XongHet(ids);
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await daBao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 } && moi.Dong[0].TomTat.Contains("gắn 10/10 SP", StringComparison.Ordinal));
        Assert.Contains("gắn 10/10 SP", moi!.Dong[0].TomTat);
        Assert.DoesNotContain("gắn 99/", moi.Dong[0].TomTat);
        Assert.Contains("gắn xong 10/10", moi.Cau);
        Assert.DoesNotContain("gắn xong 99/", moi.Cau);
        Assert.Equal(TrangThaiShopTienDo.DangLam, moi.Dong[0].TrangThai);

        choTiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task TienDoMuon_KhongDeDongDaXong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        NapShop(rig, 4);

        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        Action<TienDoQuanLySp>? muon = null;
        ShopListItem? shopGiu = null;
        rig.Host.ThanGanVideoTrenPhien = (phien, shop, _, ids, baoTienDo, khiDaGui, _) =>
        {
            khiDaGui();
            muon = baoTienDo;
            shopGiu = shop;
            baoTienDo(CauDaGan(shop, 1));
            return Task.FromResult(XongHet(ids));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
        var tomXong = banCuoi.Dong[0].TomTat;
        Assert.Contains("gắn xong 4/4 SP", tomXong);

        muon!(CauDaGan(shopGiu!, 2));
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
        Assert.Equal(tomXong, banCuoi.Dong[0].TomTat);
    }

    private static void NapShop426(XemRig rig) => NapShop(rig, 426);

    private static void NapShop(XemRig rig, int soSp)
    {
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
        {
            var items = Enumerable.Range(1, soSp).Select(i => new SpCanGanVideo("live", i.ToString())).ToList();
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };
    }

    private static int SlotCua(OrdersBridgeSession phien)
        => XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;

    private static TienDoQuanLySp CauDaGan(ShopListItem shop, int n)
        => new(0, 0, shop.ShopName ?? "", $"Gắn video: SP {n}; đã gắn {n}, lỗi 0, bỏ qua 0. Đừng đóng tab Seller Centre này.");

    private static KetQuaGanVideoMotShop XongHet(IReadOnlyList<string>? ids)
        => new(true, "xong", null, false, DoiIds(ids), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());

    private static KetQuaGanVideoMotShop XongDau(IReadOnlyList<string>? ids, int n)
        => new(true, "xong", null, false, DoiIds(ids).Take(n).ToList(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());

    private static List<SpGanVideoKetQua> DoiIds(IReadOnlyList<string>? ids)
        => (ids ?? Array.Empty<string>()).Select(s =>
        {
            var c = s.IndexOf(':');
            return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
        }).ToList();

    private static void TaoHoSoXemGia(XemRig rig, long id)
    {
        var hoSo = BrowserProfilePaths.ForAccountXem(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo);
        Directory.CreateDirectory(hoSo);
        File.WriteAllText(Path.Combine(hoSo, "Cookies"), "gia");
    }
}
