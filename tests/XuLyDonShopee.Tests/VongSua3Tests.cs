using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Vòng sửa 3 (01/12/2026): các bất biến còn hiệu lực cho khung lát cắt hồ sơ chính (N1, N4, N7).
/// Các ca hoãn/nhường check đơn cho KM/Flash (N2/N3/N8) đã bỏ khi tách tab Marketing.
/// </summary>
public class VongSua3Tests
{
    private static TimeSpan Han => TimeSpan.FromSeconds(30);

    private static async Task ChoAsync(Func<bool> dk)
    {
        var han = DateTime.UtcNow + Han;
        while (!dk()) { if (DateTime.UtcNow > han) { throw new TimeoutException("điều kiện không đạt"); } await Task.Delay(5); }
    }

    [StaFact]
    public async Task N4_CoDungCuCuaChinPhienBiLuotDung_DuocGo_PhienDoVanChayLai()
    {
        using var b = new BanThuCuaSo();
        var s = b.ThemTaiKhoan("s@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        b.Services.Sessions.Start(s);
        b.DsNguoiDungDungTay.Add(s);

        await b.Vm.ChayLatCatAsync("Lượt thử", "bd", "đang", (_, _, _) => Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong")), accountIdChiDinh: c);

        Assert.Equal(new[] { s }, b.DaChayLai);
    }

    [StaFact]
    public async Task N7_CuaSoCuChetGiuaLuot_LogGhiVaoNhatKyCuaChuCuaSo_KhongPhaiTaiKhoanDangXem()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var c = b.ThemTaiKhoan("c@mail.com");
        var d = b.ThemTaiKhoan("d@mail.com");
        var cuaSoCu = await b.MoCuaSoAsync(c, giuSuKienThoat: true);
        var gate = new TaskCompletionSource<OrdersLeaseResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Services.AcquireAccountLease = (_, _) => gate.Task;
        b.Chon(d);

        var luot = b.Vm.ChayLatCatAsync("Lượt thử", "bd", "đang", (_, _, _) => Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong")), accountIdChiDinh: a);
        await ChoAsync(() => b.Services.Log.Snapshot("a@mail.com").Any(e => e.Message.Contains("Lượt thử") || e.Message.Contains("lượt thử")) || b.Vm.CoTheDongCuaSo);

        cuaSoCu.TienTrinh.Kill(entireProcessTree: true);
        await ChoAsync(() => b.Services.Log.Snapshot("c@mail.com").Any(e => e.Message.Contains("Cửa sổ cũ đã đóng giữa lúc")));

        Assert.DoesNotContain(b.Services.Log.Snapshot("d@mail.com"), e => e.Message.Contains("Cửa sổ cũ đã đóng giữa lúc"));
        gate.SetResult(new OrdersLeaseResult(true, null));
        await luot.WaitAsync(Han);
        b.TatSuKienThoat();
    }

    [StaFact]
    public async Task N1_CoYeuCauDongCuaLuotTruoc_KhongRoSangLuotSau_LuotSauDeLaiCuaSoThiKhongTraHoSo()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        var s = b.ThemTaiKhoan("s@mail.com");
        var soNha = 0;
        b.Services.AcquireAccountLease = (_, _) => Task.FromResult(new OrdersLeaseResult(true, null));
        b.Services.ReleaseAccountLease = _ => { Interlocked.Increment(ref soNha); return Task.CompletedTask; };
        b.Vm.UiCoQuyen = () => true;

        b.Services.Sessions.Start(s);
        var den = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var luot1 = b.Vm.ChayLatCatAsync("Lượt 1", "bd", "đang", async (_, _, ct) =>
        {
            den.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return AccountsViewModel.KetLuanLatCat.Chung("không tới");
        }, accountIdChiDinh: a);
        await den.Task.WaitAsync(Han);
        b.DongCuaSo();
        await luot1.WaitAsync(Han);
        Assert.Equal(new[] { s }, b.DaChayLai);
        Assert.Equal(1, soNha);
        b.XoaGhiNhan();

        b.Services.Sessions.Start(s);
        await b.Vm.ChayLatCatAsync("Lượt 2", "bd", "đang", (phien, _, _) =>
        {
            phien.Process = b.TaoCuaSo().TienTrinh;
            return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
        }, accountIdChiDinh: a);
        b.TatSuKienThoat();

        Assert.True(b.Vm.CuaSoXemDangMo, "nền: lượt 2 phải để lại cửa sổ");
        Assert.Empty(b.DaChayLai);
        Assert.Equal(1, soNha);

        b.DongCuaSo();
        Assert.Equal(new[] { s }, b.DaChayLai);
        await ChoAsync(() => Volatile.Read(ref soNha) == 2);
    }
}
