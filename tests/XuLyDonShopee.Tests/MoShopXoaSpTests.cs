using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Tests;

/// <summary>"Mở shop để xoá": trường <c>intent</c> của pipe (tuỳ chọn, tương thích ngược) + bước chuyển cửa sổ sang danh sách SP (lệnh <c>openProductList</c>).</summary>
public class MoShopXoaSpTests
{
    [Fact]
    public void YeuCauKhongCoIntent_GiongHetCu_VaDongYeuCauKhongGhiIntent()
    {
        var dong = MoShopGiaoThuc.DongYeuCau(new MoShopYeuCau("open", 5, "u", "n"));
        Assert.DoesNotContain("intent", dong);
        var (yc, loi) = MoShopGiaoThuc.PhanTichYeuCau(dong);
        Assert.Null(loi);
        Assert.Null(yc!.YDinh);
    }

    [Fact]
    public void IntentXoaSp_QuayVongDungVaNhanDien()
    {
        var yc0 = new MoShopYeuCau("open", 5, "u", "n", MoShopYeuCau.YDinhXoaSp);
        var dong = MoShopGiaoThuc.DongYeuCau(yc0);
        Assert.Contains("\"intent\":\"xoa-sp\"", dong);
        var (yc, loi) = MoShopGiaoThuc.PhanTichYeuCau(dong);
        Assert.Null(loi);
        Assert.Equal(yc0, yc);
    }

    [Theory]
    [InlineData("{\"v\":1,\"op\":\"open\",\"sellerShopId\":1,\"intent\":\"cai-khac\"}")]
    [InlineData("{\"v\":1,\"op\":\"open\",\"sellerShopId\":1,\"intent\":5}")]
    [InlineData("{\"v\":1,\"op\":\"open\",\"sellerShopId\":1,\"intent\":null}")]
    [InlineData("{\"v\":1,\"op\":\"open\",\"sellerShopId\":1,\"intent\":\"XOA-SP\"}")]
    public void IntentLa_BiBoQua_MoShopNhuCu(string dong)
    {
        var (yc, loi) = MoShopGiaoThuc.PhanTichYeuCau(dong);
        Assert.Null(loi);
        Assert.Null(yc!.YDinh);
    }

    [Fact]
    public async Task ChuyenSangDanhSachSp_GuiDungMotLenhKhongKemUrl_VaGiuKetQuaGoc()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var lenh = new ConcurrentQueue<string>();
        using var dung = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                while (!dung.IsCancellationRequested)
                {
                    using var doc = await rig.NhanLenhAsync(TimeSpan.FromMinutes(1), boQuaPing: true);
                    lenh.Enqueue(doc.RootElement.GetRawText());
                }
            }
            catch { /* rig đóng */ }
        });
        var thu = Path.Combine(Path.GetTempPath(), "mo-shop-xoa-" + Guid.NewGuid().ToString("N"));
        var phien = new OrdersBridgeSession(userDataDir: thu, log: rig.Log);
        phien.DungChoTest(rig.Channel, launcher: url => null, nghi: ct => Task.CompletedTask);
        phien.ChoSauMoTrangXoa = TimeSpan.Zero;

        var kq = await phien.ChuyenSangDanhSachSpAsync(new KetQuaMoShop(MoShopMa.Ok, "Đã mở đúng shop."), CancellationToken.None);
        for (var i = 0; i < 200 && lenh.IsEmpty; i++) { await Task.Delay(15); }
        dung.Cancel();

        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Contains("danh sách SP đang bán", kq.Message);
        var l = Assert.Single(lenh);
        Assert.Equal("{\"action\":\"openProductList\"}", l);   // KHÔNG kèm URL: extension tự dùng URL cố định
    }
}
