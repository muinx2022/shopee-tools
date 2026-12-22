using System.Reflection;
using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

public class TienTrinhHostTests
{
    [Fact]
    public async Task N1_KTrong_GanVideo_KhongMoWorker_MotPhienLanXem()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var lan = new List<LanCauNoi>();
        rig.Host.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            lan.Add(phien.Lan);
            var mot = new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "xong");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) => throw new InvalidOperationException("N=1 K trống không được vào đường worker");

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 1, null);
        Assert.True(kq.Started);
        Assert.Equal(1, rig.Host.SoLanTaoPhienXem);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.Equal(new[] { LanCauNoi.Xem }, lan);
        Assert.Equal(47822, lan[0].Cong);
    }

    [Theory]
    [InlineData(AutoJob.Sync)]
    [InlineData(AutoJob.DeleteDrafts)]
    [InlineData(AutoJob.UploadProducts)]
    public async Task DongBoXoaNhapUpload_N1_K50_VanMotPhienXem_KhongWorker(AutoJob job)
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var lan = new List<LanCauNoi>();
        rig.Host.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            lan.Add(phien.Lan);
            var mot = new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "xong");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) => throw new InvalidOperationException("N=1 không được vào đường worker");
        rig.Host.ThanWorkerTienTrinh = (_, _, _, _) => throw new InvalidOperationException("không mở worker");

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, job, null, default, 1, 50);
        Assert.True(kq.Started);
        Assert.Equal(1, rig.Host.SoLanTaoPhienXem);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.Equal(new[] { LanCauNoi.Xem }, lan);
        Assert.Equal(47822, lan[0].Cong);
    }

    [Fact]
    public async Task SauViec_N3_K2_HostGia_Du6Xong_KhongQua3()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        var sp = Enumerable.Range(1, 6).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString())).ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) => Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        var dang = 0;
        var max = 0;
        var xongId = new HashSet<string>(StringComparer.Ordinal);
        rig.Host.ThanWorkerTienTrinh = async (_, v, _, ct) =>
        {
            var n = Interlocked.Increment(ref dang);
            int cu;
            do { cu = max; } while (n > cu && Interlocked.CompareExchange(ref max, n, cu) != cu);
            await Task.Delay(25, ct);
            lock (xongId) xongId.Add(v.Id);
            Interlocked.Decrement(ref dang);
            return KetCucViecTienTrinh.Xong;
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 3, 2);
        Assert.True(kq.Started);
        Assert.Equal(3, xongId.Count);   // 6 SP, K=2 → 3 lô
        Assert.True(max <= 3);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
    }

    [Fact]
    public async Task WorkerLoi_ViecChuaXongGiaoLai()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        var sp = Enumerable.Range(1, 4).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString())).ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) => Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        var lan = new Dictionary<string, int>(StringComparer.Ordinal);
        var slotLam = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        rig.Host.ThanWorkerTienTrinh = async (slot, v, _, ct) =>
        {
            await Task.Delay(20, ct);
            lock (lan)
            {
                lan[v.Id] = lan.GetValueOrDefault(v.Id) + 1;
                if (!slotLam.TryGetValue(v.Id, out var ds)) slotLam[v.Id] = ds = [];
                ds.Add(slot);
                if (slot == 2 && lan[v.Id] == 1) return KetCucViecTienTrinh.LoiGiaoLai;
            }
            return KetCucViecTienTrinh.Xong;
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 2);
        Assert.True(kq.Started);
        Assert.Equal(2, lan.Count);
        Assert.Contains(lan, kv => kv.Value >= 2);
        foreach (var kv in lan)
        {
            if (kv.Value == 1) Assert.Single(slotLam[kv.Key]);
        }
        Assert.All(lan.Values, n => Assert.InRange(n, 1, 2));
    }

    [Fact]
    public async Task DongBo_N3_SauShop_KhongQua3ShopCungLuc_K50KhongDoiChiaShop()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = Enumerable.Range(1, 6)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        async Task<(int Max, HashSet<string> Xong, int SoViec)> Chay(int? k)
        {
            var dang = 0;
            var max = 0;
            var xong = new HashSet<string>(StringComparer.Ordinal);
            var soViec = 0;
            rig.Host.ThanWorkerTienTrinh = async (_, v, viec, ct) =>
            {
                Assert.Equal(ViecQuanLySp.DongBo, viec);
                Assert.Single(v.ShopConLai);
                Interlocked.Increment(ref soViec);
                var n = Interlocked.Increment(ref dang);
                int cu;
                do { cu = max; } while (n > cu && Interlocked.CompareExchange(ref max, n, cu) != cu);
                await Task.Delay(30, ct);
                lock (xong) xong.Add(v.ShopConLai[0]);
                Interlocked.Decrement(ref dang);
                return KetCucViecTienTrinh.Xong;
            };
            var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Sync, null, default, 3, k);
            Assert.True(kq.Started);
            return (max, xong, soViec);
        }

        var khongK = await Chay(null);
        Assert.True(khongK.Max <= 3);
        Assert.Equal(6, khongK.Xong.Count);
        Assert.Equal(6, khongK.SoViec);

        var coK = await Chay(50);
        Assert.True(coK.Max <= 3);
        Assert.Equal(6, coK.Xong.Count);
        Assert.Equal(6, coK.SoViec);
        Assert.Equal(khongK.Xong, coK.Xong);
    }

    [Fact]
    public async Task DongBo_ShopLoiGiuaChung_DuocGiaoLai_ShopDaXongKhongChayLai()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = Enumerable.Range(1, 6)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var lanLam = new Dictionary<string, int>(StringComparer.Ordinal);
        var khoa = new object();
        rig.Host.ThanWorkerTienTrinh = async (_, v, _, ct) =>
        {
            var shop = v.ShopConLai[0];
            int lan;
            lock (khoa)
            {
                lanLam[shop] = lanLam.GetValueOrDefault(shop) + 1;
                lan = lanLam[shop];
            }
            await Task.Delay(20, ct);
            if (shop == "shop.2" && lan == 1) return KetCucViecTienTrinh.LoiGiaoLai;
            return KetCucViecTienTrinh.Xong;
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Sync, null, default, 3, 50);
        Assert.True(kq.Started);
        Assert.Equal(6, lanLam.Count);
        Assert.True(lanLam["shop.2"] >= 2);
        foreach (var i in new[] { 1, 3, 4, 5, 6 })
            Assert.Equal(1, lanLam["shop." + i]);
    }

    [Fact]
    public async Task AutoUpload_N3_SauShop_KhongQua3_KKhongDoi()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = Enumerable.Range(1, 6)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, viec, _) =>
        {
            Assert.Equal(ViecQuanLySp.UploadSp, viec);
            return Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        };
        var dang = 0;
        var max = 0;
        var xong = new HashSet<string>(StringComparer.Ordinal);
        rig.Host.ThanWorkerTienTrinh = async (_, v, viec, ct) =>
        {
            Assert.Equal(ViecQuanLySp.UploadSp, viec);
            Assert.Single(v.ShopConLai);
            var n = Interlocked.Increment(ref dang);
            int cu;
            do { cu = max; } while (n > cu && Interlocked.CompareExchange(ref max, n, cu) != cu);
            await Task.Delay(25, ct);
            lock (xong) xong.Add(v.ShopConLai[0]);
            Interlocked.Decrement(ref dang);
            return KetCucViecTienTrinh.Xong;
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());
        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, 3);
        Assert.True(kq.Started);
        Assert.True(max <= 3);
        Assert.Equal(6, xong.Count);
    }

    [Fact]
    public async Task GanVideo_N2_SauChuanBi_LuoiCoShop_CauKhacDangMoList_TruocWorker()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = new[]
        {
            new SpCanGan("shop.mot", "Shop Một", "live", "1"),
            new SpCanGan("shop.hai", "Shop Hai", "live", "2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));

        TienDoVongTuDong? lucWorker = null;
        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var workerVao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanWorkerTienTrinh = async (_, _, _, ct) =>
        {
            lucWorker ??= moi;
            workerVao.TrySetResult();
            await choTiep.Task.WaitAsync(ct);
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await workerVao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(lucWorker);
        Assert.Equal(2, lucWorker!.Dong.Count);
        Assert.DoesNotContain(BangTienDoVong.CauDangMoListShop, lucWorker.Cau);
        Assert.NotEqual(BangTienDoVong.CauDangMoListShop, lucWorker.Cau);
        choTiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task GanVideo_N2_DangDemShop1_Dong1DangLam_Shop2ChuaToi_RoiTomTat5()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var dangDem = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choDemXong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var daGhi5 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTra = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanChuanBiTienTrinh = (_, viec, _) =>
        {
            Assert.Equal(ViecQuanLySp.Video, viec);
            rig.Host.NapLuoiSauDocShop(id, ViecQuanLySp.Video, shops, shops);
            return Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        };
        rig.Host.ThanDemSpMotShopTienTrinh = async (shop, i, nShop, ct) =>
        {
            if (i == 1)
            {
                rig.Host.BaoDangDemMotShop(1, 2, shops[0], "Đang kiểm SP đã có video chưa: 1/9…");
                dangDem.TrySetResult();
                await choDemXong.Task.WaitAsync(ct);
                rig.Host.BaoXongDemMotShop(shops[0], 5);
                daGhi5.TrySetResult();
                await choTra.Task.WaitAsync(ct);
                var items = Enumerable.Range(1, 5).Select(x => new SpCanGanVideo("live", x.ToString())).ToList();
                return new KetQuaDemSpGanVideo(true, items, null, null, false);
            }
            return new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false);
        };
        rig.Host.ThanWorkerTienTrinh = (_, _, _, _) => Task.FromResult(KetCucViecTienTrinh.Xong);

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await dangDem.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: 2 } && moi.Dong[0].TrangThai == TrangThaiShopTienDo.DangLam);
        Assert.Equal(TrangThaiShopTienDo.DangLam, moi!.Dong[0].TrangThai);
        Assert.Contains("đếm", (moi.Dong[0].TomTat + " " + moi.Cau), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, moi.Dong[1].TrangThai);
        Assert.Contains("đếm shop 1/2", moi.Cau);
        Assert.DoesNotContain("đọc bảng shop", moi.Cau);

        choDemXong.TrySetResult();
        await daGhi5.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: 2 } && moi.Dong[0].TomTat.Contains('5'));
        Assert.Contains("5", moi!.Dong[0].TomTat);

        choTra.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task GanVideo_N2_HaiWorkerHaiShop_HaiDongDangLam_CauDauCoGanXong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = Enumerable.Range(1, 10).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString())).ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var dang = 0;
        var caHai = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var daThay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot2Tiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanWorkerTienTrinh = async (slot, _, _, ct) =>
        {
            if (Interlocked.Increment(ref dang) >= 2) caHai.TrySetResult();
            await caHai.Task.WaitAsync(ct);
            await daThay.Task.WaitAsync(ct);
            if (slot == 1) return KetCucViecTienTrinh.Xong;
            await slot2Tiep.Task.WaitAsync(ct);
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await caHai.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: 2 } && moi.Dong[0].TrangThai == TrangThaiShopTienDo.DangLam);
        Assert.Equal(TrangThaiShopTienDo.DangLam, moi!.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, moi.Dong[1].TrangThai);
        Assert.Contains("1", moi.Dong[0].TienTrinh);
        Assert.Contains("2", moi.Dong[0].TienTrinh);
        Assert.Contains("2 tiến trình", moi.Cau);
        Assert.Contains("Shop Một", moi.Cau);

        daThay.TrySetResult();
        await XemRig.ChoAsync(() => moi is not null && moi.Cau.Contains("gắn xong", StringComparison.Ordinal) && !moi.Cau.Contains("gắn xong 0/10"));
        Assert.Contains("2 tiến trình", moi!.Cau);
        Assert.Contains("gắn xong", moi.Cau);
        Assert.Contains("/10", moi.Cau);

        slot2Tiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task DongBo_N3_CauDauCo3TienTrinhVaSoShopXong_KhongQua3DangLam()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = Enumerable.Range(1, 6)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        TienDoVongTuDong? moi = null;
        var maxDang = 0;
        rig.Host.TienDoVongDoi += b =>
        {
            moi = b;
            var d = b.Dong.Count(x => x.TrangThai == TrangThaiShopTienDo.DangLam);
            if (d > maxDang) maxDang = d;
        };
        var dang = 0;
        var duBa = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanWorkerTienTrinh = async (_, v, _, ct) =>
        {
            Assert.Single(v.ShopConLai);
            if (Interlocked.Increment(ref dang) >= 3) duBa.TrySetResult();
            await choTiep.Task.WaitAsync(ct);
            Interlocked.Decrement(ref dang);
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Sync, null, default, 3, 50);
        await duBa.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: 6 } && moi.Cau.Contains("3 tiến trình"));
        Assert.Contains("3 tiến trình", moi!.Cau);
        Assert.Contains("xong", moi.Cau);
        Assert.Contains("/6 shop", moi.Cau);
        Assert.True(maxDang <= 3, "max DangLam = " + maxDang);
        Assert.True(maxDang >= 2, "cần ít nhất 2 dòng DangLam cùng lúc, max = " + maxDang);
        Assert.True(moi.Dong.Count(d => d.TrangThai == TrangThaiShopTienDo.DangLam) <= 3);
        Assert.True(moi.Dong.Count(d => d.TrangThai == TrangThaiShopTienDo.DangLam) >= 2);

        choTiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
        Assert.True(maxDang <= 3);
        Assert.Contains("3 tiến trình", moi!.Cau);
    }

    [Fact]
    public async Task N1_GanVideo_KhongVaoDuongWorker_TienDoVanNapLuoi()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanQuanLySpTheoVong = (_, _, _, _, tienDo, khiXong, _, chon, _) =>
        {
            var chayShop = chon!(shops);
            tienDo(new TienDoQuanLySp(1, chayShop.Count, chayShop[0].ShopName, "đang gắn"));
            var mot = new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(chayShop[0]), chayShop[0].ShopName, true, "xong");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) => throw new InvalidOperationException("N=1 không vào worker");
        var ban = new List<TienDoVongTuDong>();
        rig.Host.TienDoVongDoi += b => ban.Add(b);

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 1, null);
        Assert.True(kq.Started);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        var coLuoi = ban.First(b => b.Dong.Count == 1);
        Assert.Equal("Shop Một", coLuoi.Dong[0].TenShop);
        Assert.Contains(ban, b => b.Dong.Count == 1 && b.DangChay);
    }

    [Fact]
    public async Task GanVideo_N2_DemXong_TienTrinh1GiaoTruoc_ChuaTaoPhienWorker()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = new[]
        {
            new SpCanGan("shop.mot", "Shop Một", "live", "1"),
            new SpCanGan("shop.mot", "Shop Một", "live", "2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        rig.Host.ChoBaoGanThuCong = true;

        var slot1Vao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot2Vao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choSlot1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var viecSlot1 = new List<string>();
        rig.Host.ThanWorkerTienTrinh = async (slot, v, _, ct) =>
        {
            if (slot == 1)
            {
                lock (viecSlot1) viecSlot1.Add(v.Id);
                slot1Vao.TrySetResult();
                await choSlot1.Task.WaitAsync(ct);
                rig.Host.BaoTienTrinh1DaBatDauGan();
                await slot2Vao.Task.WaitAsync(ct);
                return KetCucViecTienTrinh.Xong;
            }
            slot2Vao.TrySetResult();
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await slot1Vao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(slot2Vao.Task.IsCompleted);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.Equal(0, rig.Host.SoLanKhoiDongTienTrinhSau);
        lock (viecSlot1) Assert.Single(viecSlot1);

        choSlot1.TrySetResult();
        await slot2Vao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var kq = await chay;
        Assert.True(kq.Started);
        Assert.True(rig.Host.SoLanKhoiDongTienTrinhSau >= 1);
        lock (viecSlot1) Assert.Single(viecSlot1);
    }

    [Fact]
    public async Task GanVideo_N2_ChiaDeuNhieuShop_TienTrinh1VaoShopDau_ChiShopDoDangLam()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = Enumerable.Range(1, 4)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        var sp = shops.SelectMany(s => Enumerable.Range(1, 2)
            .Select(j => new SpCanGan(s.LoginName, s.ShopName, "live", s.ShopId + j))).ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        rig.Host.ChoBaoGanThuCong = true;

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var slot1Vao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanWorkerTienTrinh = async (slot, v, _, ct) =>
        {
            if (slot == 1)
            {
                slot1Vao.TrySetResult();
                await choTiep.Task.WaitAsync(ct);
                rig.Host.BaoTienTrinh1DaBatDauGan();
            }
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await slot1Vao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: 4 } && moi.Dong.Any(d => d.TrangThai == TrangThaiShopTienDo.DangLam));
        var dang = moi!.Dong.Where(d => d.TrangThai == TrangThaiShopTienDo.DangLam).ToList();
        Assert.Single(dang);
        Assert.Equal("shop.1", dang[0].KhoaShop);
        Assert.All(moi.Dong.Skip(1), d => Assert.NotEqual(TrangThaiShopTienDo.DangLam, d.TrangThai));

        choTiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public void ChuanBiThatAsync_NapLuoiTruocVongDem()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeTools.sln"))) d = d.Parent;
        var nguon = File.ReadAllText(Path.Combine(d!.FullName, "app", "ProductMan", "Shopee.ProductMan.XemLane", "XemLaneHost.TienTrinh.cs"));
        var i = nguon.IndexOf("private async Task<ChuanBiTienTrinhKetQua> ChuanBiThatAsync", StringComparison.Ordinal);
        Assert.True(i >= 0);
        var than = nguon[i..];
        var nap = than.IndexOf("NapLuoiSauDocShop", StringComparison.Ordinal);
        Assert.True(nap >= 0, "chuẩn bị phải nạp lưới sau khi đọc shop");
        Assert.DoesNotContain("DemSpGanVideoMotShopAsync", than);
        var tungShop = nguon.IndexOf("ChayGanVideoTungShopAsync", StringComparison.Ordinal);
        Assert.True(tungShop >= 0);
        var dem = nguon.IndexOf("DemSpGanVideoMotShopAsync", tungShop, StringComparison.Ordinal);
        Assert.True(dem > tungShop, "đếm SP từng shop nằm ở vòng gắn, không đếm hết shop lúc chuẩn bị");
    }

    [Fact]
    public async Task GanVideo_N2_LoK_XongLo_ShopConSp_KhongKetDangLam()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        var sp = Enumerable.Range(1, 4).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString())).ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var lo1Xong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choLo2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var soLo = 0;
        rig.Host.ThanWorkerTienTrinh = async (_, v, _, ct) =>
        {
            var n = Interlocked.Increment(ref soLo);
            if (n == 1)
            {
                lo1Xong.TrySetResult();
                return KetCucViecTienTrinh.Xong;
            }
            await choLo2.Task.WaitAsync(ct);
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 1, 2);
        await lo1Xong.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: 1 } && moi.Dong[0].TomTat.Contains("2"));
        // Lô 1 xong, lô 2 chưa vào: không được kẹt DangLam nếu không còn tiến trình trên shop — hoặc đang làm lô 2.
        choLo2.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
        Assert.Equal(TrangThaiShopTienDo.Xong, moi!.Dong[0].TrangThai);
        Assert.Equal("", moi.Dong[0].TienTrinh);
    }

    [Fact]
    public async Task GanVideo_N2_GiaoLai_DongVeDangLam_KhongDungLoi()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        var sp = new[] { new SpCanGan("shop.mot", "Shop Một", "live", "1") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var lan = 0;
        var dangLamLai = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choXong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanWorkerTienTrinh = async (_, _, _, ct) =>
        {
            var n = Interlocked.Increment(ref lan);
            if (n == 1)
            {
                rig.Host.GhiLoiTienDoChoTest("shop.mot", "Shop Một", "lỗi lần 1");
                return KetCucViecTienTrinh.LoiGiaoLai;
            }
            dangLamLai.TrySetResult();
            await choXong.Task.WaitAsync(ct);
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await dangLamLai.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: 1 } && moi.Dong[0].TrangThai == TrangThaiShopTienDo.DangLam);
        Assert.Equal(TrangThaiShopTienDo.DangLam, moi!.Dong[0].TrangThai);
        Assert.False(string.IsNullOrWhiteSpace(moi.Dong[0].TienTrinh));
        choXong.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task GanVideo_N2_DungGiuaDem_ChuaToiKhongGiuTomTatDangDem()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var dangDem = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
        {
            rig.Host.NapLuoiSauDocShop(id, ViecQuanLySp.Video, shops, shops);
            return Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        };
        rig.Host.ThanDemSpMotShopTienTrinh = async (_, _, _, ct) =>
        {
            rig.Host.BaoDangDemMotShop(1, 2, shops[0], "Đang kiểm SP đã có video chưa: 1/9…");
            dangDem.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false);
        };
        rig.Host.ThanWorkerTienTrinh = (_, _, _, _) => Task.FromResult(KetCucViecTienTrinh.Xong);

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await dangDem.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: 2 } && moi.Dong[0].TrangThai == TrangThaiShopTienDo.DangLam);
        rig.Host.DungQuanLySp();
        var kq = await chay;
        Assert.True(kq.Started);
        await XemRig.ChoAsync(() => moi is { DangChay: false });
        Assert.All(moi!.Dong.Where(d => d.TrangThai == TrangThaiShopTienDo.ChuaToi),
            d => Assert.DoesNotContain("Đang đếm", d.TomTat, StringComparison.OrdinalIgnoreCase));
        Assert.All(moi.Dong.Where(d => d.TrangThai == TrangThaiShopTienDo.ChuaToi),
            d => Assert.DoesNotContain("đang đếm", d.TomTat, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AutoUpload_N2_LuoiChiShopDaChon()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var tatCa = Enumerable.Range(1, 4)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        var chon = tatCa.Take(2).ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(chon, tatCa, Array.Empty<SpCanGan>(), null, false, 0));
        TienDoVongTuDong? lucWorker = null;
        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var workerVao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanWorkerTienTrinh = async (_, _, _, ct) =>
        {
            lucWorker ??= moi;
            workerVao.TrySetResult();
            await choTiep.Task.WaitAsync(ct);
            return KetCucViecTienTrinh.Xong;
        };
        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            chon.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());
        var chay = ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, 2);
        await workerVao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(lucWorker);
        Assert.Equal(2, lucWorker!.Dong.Count);
        Assert.DoesNotContain(lucWorker.Dong, d => d.KhoaShop is "shop.3" or "shop.4");
        choTiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task GanVideo_N2_DuongThat_DangMoShop_ChuaTaoPhienWorker_SauGuiLenhMoiMo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = new[]
        {
            new SpCanGan("shop.mot", "Shop Một", "live", "1"),
            new SpCanGan("shop.mot", "Shop Một", "live", "2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));

        var dangMoShop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choGuiLenh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot2Vao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanChayQuanLySpTienTrinh = async (phien, _, _, _, tienDo, khiXong, _, chonShop, _, khiDaGui, ct) =>
        {
            var ds = chonShop!(shops);
            var laWorker = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase);
            if (!laWorker)
            {
                tienDo(new TienDoQuanLySp(1, ds.Count, ds[0].ShopName, "Đang mở shop..."));
                dangMoShop.TrySetResult();
                await choGuiLenh.Task.WaitAsync(ct);
                khiDaGui();
                await slot2Vao.Task.WaitAsync(ct);
            }
            else
            {
                slot2Vao.TrySetResult();
            }
            return XongCacShop(ds, khiXong);
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await dangMoShop.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(80);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.Equal(0, rig.Host.SoLanKhoiDongTienTrinhSau);
        Assert.False(slot2Vao.Task.IsCompleted);

        choGuiLenh.TrySetResult();
        await slot2Vao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var kq = await chay;
        Assert.True(kq.Started);
        Assert.True(rig.Host.SoLanTaoPhienWorker >= 1);
        Assert.True(rig.Host.SoLanKhoiDongTienTrinhSau >= 1);
    }

    [Fact]
    public async Task GanVideo_N2_TienTrinh1LoiTruocGan_KhongMoSlot2_GiaoLaiGuiLenhRoiMoiMo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = new[]
        {
            new SpCanGan("shop.mot", "Shop Một", "live", "1"),
            new SpCanGan("shop.mot", "Shop Một", "live", "2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));

        var lanTienTrinh1 = 0;
        var loiTruocGan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dangMoShopLan2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choGuiLenh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot2Vao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanChayQuanLySpTienTrinh = async (phien, _, _, _, tienDo, khiXong, _, chonShop, _, khiDaGui, ct) =>
        {
            var ds = chonShop!(shops);
            var laWorker = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase);
            if (!laWorker)
            {
                var lan = Interlocked.Increment(ref lanTienTrinh1);
                tienDo(new TienDoQuanLySp(1, ds.Count, ds[0].ShopName, "Đang mở shop..."));
                if (lan == 1)
                {
                    loiTruocGan.TrySetResult();
                    return new KetQuaQuanLySp([], ds.Count, false, null, "lỗi trước khi gửi lệnh gắn");
                }
                dangMoShopLan2.TrySetResult();
                await choGuiLenh.Task.WaitAsync(ct);
                khiDaGui();
                await slot2Vao.Task.WaitAsync(ct);
            }
            else
            {
                slot2Vao.TrySetResult();
            }
            return XongCacShop(ds, khiXong);
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await loiTruocGan.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await dangMoShopLan2.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(80);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.False(slot2Vao.Task.IsCompleted);

        choGuiLenh.TrySetResult();
        await slot2Vao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var kq = await chay;
        Assert.True(kq.Started);
        Assert.True(rig.Host.SoLanTaoPhienWorker >= 1);
    }

    [Fact]
    public async Task GanVideo_N2_DungTruocKhiGuiLenh_KhongTaoPhienWorker()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = new[]
        {
            new SpCanGan("shop.mot", "Shop Một", "live", "1"),
            new SpCanGan("shop.mot", "Shop Một", "live", "2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));

        var dangMoShop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanChayQuanLySpTienTrinh = async (phien, _, _, _, tienDo, _, _, chonShop, _, _, ct) =>
        {
            var ds = chonShop!(shops);
            tienDo(new TienDoQuanLySp(1, ds.Count, ds[0].ShopName, "Đang mở shop..."));
            dangMoShop.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return XongCacShop(ds, _ => { });
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await dangMoShop.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        rig.Host.DungQuanLySp();
        var kq = await chay;
        Assert.True(kq.Started);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.Equal(0, rig.Host.SoLanKhoiDongTienTrinhSau);
    }

    [Fact]
    public async Task GanVideo_N2_MoLaiCuaSoTienTrinh1_OtpVanLenRibbon()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        var sp = new[]
        {
            new SpCanGan("shop.mot", "Shop Một", "live", "1"),
            new SpCanGan("shop.mot", "Shop Một", "live", "2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));

        OrdersBridgeSession? phienXem = null;
        rig.Host.PhienCauNoiDuocDungChoTest = p =>
        {
            if (!XemRig.DuongHoSoPhien(p).Contains("xem-viec", StringComparison.OrdinalIgnoreCase))
                phienXem = p;
        };
        var cuaSoMo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanChayQuanLySpTienTrinh = async (_, _, _, _, _, khiXong, _, chonShop, _, khiDaGui, ct) =>
        {
            cuaSoMo.TrySetResult();
            await choTiep.Task.WaitAsync(ct);
            khiDaGui();
            var ds = chonShop!(shops);
            return XongCacShop(ds, khiXong);
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await cuaSoMo.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(phienXem);
        var log = (Action<string>)typeof(OrdersBridgeSession)
            .GetField("_log", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(phienXem)!;
        log("Chờ nhập mã OTP");
        log("Đăng nhập Nền tảng tài khoản phụ bằng trình duyệt điều khiển (Playwright)...");
        log("PHÁT HIỆN captcha/verify khi vào Seller Centre.");
        await XemRig.ChoAsync(() =>
        {
            lock (rig.TrangThaiDaBao)
            {
                return rig.TrangThaiDaBao.Any(t => t.Contains("OTP", StringComparison.OrdinalIgnoreCase))
                    && rig.TrangThaiDaBao.Any(t => t.Contains("Đăng nhập", StringComparison.OrdinalIgnoreCase))
                    && rig.TrangThaiDaBao.Any(t => t.Contains("captcha", StringComparison.OrdinalIgnoreCase));
            }
        });

        choTiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task GanVideo_N2_ChepHoSoLoi_TienTrinh1VanGan_GiamSoTienTrinh()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var hoSo = BrowserProfilePaths.ForAccountXem(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo);
        try { if (Directory.Exists(hoSo)) Directory.Delete(hoSo, recursive: true); } catch { /* ép chép lỗi */ }
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = new[]
        {
            new SpCanGan("shop.mot", "Shop Một", "live", "1"),
            new SpCanGan("shop.hai", "Shop Hai", "live", "2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        var tienTrinh1Xong = 0;
        rig.Host.ThanChayQuanLySpTienTrinh = (phien, _, _, _, _, khiXong, _, chonShop, _, khiDaGui, _) =>
        {
            Assert.DoesNotContain("xem-viec", XemRig.DuongHoSoPhien(phien), StringComparison.OrdinalIgnoreCase);
            khiDaGui();
            Interlocked.Increment(ref tienTrinh1Xong);
            var ds = chonShop!(shops);
            return Task.FromResult(XongCacShop(ds, khiXong));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        Assert.True(tienTrinh1Xong >= 1);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.Contains("Tiến trình 1 vẫn gắn", rig.NhatCua("a@mail.com"));
        Assert.DoesNotContain("Lỗi Gắn video", kq.Message ?? "");
    }

    [Fact]
    public async Task ChoBraveThoat_KhongTraNgayKhiCuaSoDaNull_ConKhoaHoacHandle()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        var hoSo = BrowserProfilePaths.ForAccountXem(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo);
        Directory.CreateDirectory(hoSo);
        var khoa = Path.Combine(hoSo, "SingletonLock");
        File.WriteAllText(khoa, "1");
        Assert.False(rig.Host.CuaSoHoSoXemDangMo);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var cho = rig.Host.ChoBraveThoatAsync(cts.Token, hoSo, cuaSo: null);
        await XemRig.ChoAsync(() => rig.Host.SoLanHoiBraveConSongChoTest >= 2);
        Assert.False(cho.IsCompleted);

        File.Delete(khoa);
        Assert.True(await cho);

        using var cs = new CuaSoGia();
        var choHandle = rig.Host.ChoBraveThoatAsync(cts.Token, hoSo, cs.TienTrinh);
        await XemRig.ChoAsync(() => rig.Host.SoLanHoiBraveConSongChoTest >= 2);
        Assert.False(choHandle.IsCompleted);
        cs.Dispose();
        Assert.True(await choHandle);
    }

    [Fact]
    public async Task GanVideo_N2_TienTrinh1DangMo_WorkerChet_MoLaiKhongChepHoSoXem()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var hoSoXem = BrowserProfilePaths.ForAccountXem(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo);
        var hoSoWorker = BrowserProfilePaths.ForAccountXemWorker(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo, 2);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = new[]
        {
            new SpCanGan("shop.mot", "Shop Một", "live", "1"),
            new SpCanGan("shop.mot", "Shop Một", "live", "2"),
            new SpCanGan("shop.hai", "Shop Hai", "live", "3"),
            new SpCanGan("shop.hai", "Shop Hai", "live", "4"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));

        CuaSoGia? cuaWorker = null;
        rig.Host.PhienCauNoiDuocDungChoTest = p =>
        {
            var cs = rig.TaoCuaSo();
            p.Process = cs.TienTrinh;
            if (XemRig.DuongHoSoPhien(p).Contains("xem-viec", StringComparison.OrdinalIgnoreCase))
                cuaWorker = cs;
        };

        var tienTrinh1DangGiu = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lanWorker = 0;
        var soChepLucMoLai = -1;
        var cookieWorkerLucMoLai = "";
        var cuaSoXemDangMoLucWorkerChet = true;
        object? xemCuaSoLucWorkerChet = "chua-doc";
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanChayQuanLySpTienTrinh = async (phien, _, _, _, _, khiXong, _, chonShop, _, khiDaGui, ct) =>
        {
            var ds = chonShop!(shops);
            var laWorker = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase);
            if (!laWorker)
            {
                khiDaGui();
                tienTrinh1DangGiu.TrySetResult();
                await Task.Delay(40, ct);
            }
            else
            {
                var lan = Interlocked.Increment(ref lanWorker);
                if (lan == 1)
                {
                    await tienTrinh1DangGiu.Task.WaitAsync(ct);
                    Directory.CreateDirectory(hoSoWorker);
                    File.WriteAllText(Path.Combine(hoSoWorker, "Cookies"), "worker-cu");
                    File.WriteAllText(Path.Combine(hoSoXem, "Cookies"), "xem-dang-gan");
                    cuaSoXemDangMoLucWorkerChet = rig.Host.CuaSoHoSoXemDangMo;
                    xemCuaSoLucWorkerChet = typeof(XemLaneHost)
                        .GetField("_xemCuaSo", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(rig.Host);
                    try { cuaWorker?.TienTrinh.Kill(entireProcessTree: true); } catch { /* giả worker chết */ }
                    try { cuaWorker?.TienTrinh.WaitForExit(5000); } catch { /* đã thoát */ }
                    return new KetQuaQuanLySp([], ds.Count, false, null, null);
                }
                soChepLucMoLai = rig.Host.SoLanChepHoSoXem;
                cookieWorkerLucMoLai = File.Exists(Path.Combine(hoSoWorker, "Cookies"))
                    ? File.ReadAllText(Path.Combine(hoSoWorker, "Cookies"))
                    : "";
            }
            return XongCacShop(ds, khiXong);
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        Assert.False(cuaSoXemDangMoLucWorkerChet);
        Assert.Null(xemCuaSoLucWorkerChet);
        Assert.True(lanWorker >= 2);
        Assert.True(rig.Host.SoLanTaoPhienWorker >= 2);
        Assert.Equal(1, soChepLucMoLai);
        Assert.Equal("worker-cu", cookieWorkerLucMoLai);
        Assert.Contains("không chép", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("xong 2/2 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi.Dong[1].TrangThai);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.True(vong is null || vong.DaXong.Count == 0, "hết danh sách không dừng sớm thì vòng kết thúc");
    }

    [Fact]
    public void ChepHoSoXem_ChepLoi_GiuBanDichCu()
    {
        var goc = Path.Combine(Path.GetTempPath(), "chep-hoso-" + Guid.NewGuid().ToString("N"));
        var nguon = Path.Combine(goc, "nguon");
        var dich = Path.Combine(goc, "dich");
        Directory.CreateDirectory(nguon);
        Directory.CreateDirectory(dich);
        File.WriteAllText(Path.Combine(nguon, "Cookies"), "xem-moi");
        File.WriteAllText(Path.Combine(dich, "Cookies"), "worker-cu");
        try
        {
            using (new FileStream(Path.Combine(nguon, "Cookies"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.ThrowsAny<IOException>(() => ChepHoSoXem.Chep(nguon, dich));
            }
            Assert.Equal("worker-cu", File.ReadAllText(Path.Combine(dich, "Cookies")));
        }
        finally
        {
            try { Directory.Delete(goc, recursive: true); } catch { /* dọn tạm */ }
        }
    }

    [Fact]
    public void DuongThat_KhongMoCongONhipTienDo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeTools.sln"))) d = d.Parent;
        var host = File.ReadAllText(Path.Combine(d!.FullName, "app", "ProductMan", "Shopee.ProductMan.XemLane", "XemLaneHost.TienTrinh.cs"));
        var i = host.IndexOf("Action<TienDoQuanLySp> baoTienDo = p =>", StringComparison.Ordinal);
        var j = host.IndexOf("Action khiDaGuiLenhGanVideo", StringComparison.Ordinal);
        Assert.True(i >= 0 && j > i);
        var than = host[i..j];
        Assert.DoesNotContain("BaoTienTrinh1DaBatDauGan", than);
        Assert.Contains("khiDaGuiLenhGanVideo", host);

        var core = File.ReadAllText(Path.Combine(d.FullName, "app", "Orders", "XuLyDonShopee.Core", "Services", "OrdersBridgeSession.QuanLySp.cs"));
        var gui = core.IndexOf("await _channel.SendAsync(lenh)", StringComparison.Ordinal);
        var moc = core.IndexOf("khiDaGuiLenhGanVideo?.Invoke()", StringComparison.Ordinal);
        var moShop = core.IndexOf("Đang mở shop...", StringComparison.Ordinal);
        Assert.True(moShop >= 0 && gui > moShop && moc > gui);

        Assert.Contains("GanVideoMotShopTrenPhienDangMoAsync", host);
        var iVideo = host.IndexOf("if (viec == ViecQuanLySp.Video && ThanChayQuanLySpTienTrinh is null)", StringComparison.Ordinal);
        Assert.True(iVideo >= 0);
        var nhanhVideo = host[iVideo..host.IndexOf("KetQuaQuanLySp kq;", iVideo, StringComparison.Ordinal)];
        Assert.DoesNotContain("ChayQuanLySpMoiShopAsync", nhanhVideo);

        var coreGan = File.ReadAllText(Path.Combine(d.FullName, "app", "Orders", "XuLyDonShopee.Core", "Services", "OrdersBridgeSession.TienTrinh.cs"));
        var iHam = coreGan.IndexOf("GanVideoMotShopTrenPhienDangMoAsync", StringComparison.Ordinal);
        var thanHam = coreGan[iHam..coreGan.IndexOf("NghiGiuaShopQuanLySpChoWorkerAsync", iHam, StringComparison.Ordinal)];
        Assert.DoesNotContain("LoginAndReachPickerAsync", thanHam);
        Assert.DoesNotContain("StartBridgeAndLaunch", thanHam);
        var guiGan = thanHam.IndexOf("await _channel.SendAsync(lenh)", StringComparison.Ordinal);
        var mocGan = thanHam.IndexOf("khiDaGuiLenhGanVideo?.Invoke()", StringComparison.Ordinal);
        Assert.True(guiGan >= 0 && mocGan > guiGan);
    }

    [Fact]
    public async Task GanVideo_N2_TungShop_DemGanRoiMoiDemShopKe()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
            new ShopListItem("3", "Shop Ba", "shop.ba"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var thuTu = new List<string>();
        var khoa = new object();
        void Ghi(string s) { lock (khoa) thuTu.Add(s); }
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoaShop = OrdersBridgeSession.KhoaShop(shop);
            Ghi("dem-" + khoaShop);
            var n = khoaShop switch { "shop.mot" => 4, "shop.hai" => 0, _ => 3 };
            var items = Enumerable.Range(1, n).Select(i => new SpCanGanVideo("live", khoaShop + "-" + i)).ToList();
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };
        rig.Host.ChoBaoGanThuCong = true;
        var slot2Shop1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot1DaGanShop1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanWorkerTienTrinh = async (slot, v, _, ct) =>
        {
            var shop = v.SpConLai[0].KhoaShop;
            Ghi($"gan-{slot}-{shop}");
            if (slot == 1 && shop == "shop.mot")
            {
                slot1DaGanShop1.TrySetResult();
                await Task.Delay(40, ct);
                rig.Host.BaoTienTrinh1DaBatDauGan();
                await slot2Shop1.Task.WaitAsync(ct);
            }
            if (slot == 2 && shop == "shop.mot")
                slot2Shop1.TrySetResult();
            if (slot == 1 && shop == "shop.ba")
            {
                await Task.Delay(40, ct);
                rig.Host.BaoTienTrinh1DaBatDauGan();
            }
            return KetCucViecTienTrinh.Xong;
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        lock (khoa)
        {
            Assert.Equal("dem-shop.mot", thuTu[0]);
            var iGan1 = thuTu.FindIndex(s => s.StartsWith("gan-1-shop.mot", StringComparison.Ordinal));
            var iSlot2 = thuTu.FindIndex(s => s.StartsWith("gan-2-shop.mot", StringComparison.Ordinal));
            var iDem2 = thuTu.IndexOf("dem-shop.hai");
            var iDem3 = thuTu.IndexOf("dem-shop.ba");
            Assert.True(iGan1 > 0, string.Join(",", thuTu));
            Assert.True(iSlot2 > iGan1, string.Join(",", thuTu));
            Assert.True(iDem2 > iSlot2, string.Join(",", thuTu));
            Assert.True(iDem3 > iDem2, string.Join(",", thuTu));
            Assert.DoesNotContain(thuTu, s => s.Contains("shop.hai") && s.StartsWith("gan-", StringComparison.Ordinal));
            Assert.Contains(thuTu, s => s.StartsWith("gan-", StringComparison.Ordinal) && s.EndsWith("shop.ba", StringComparison.Ordinal));
            Assert.DoesNotContain("dem-shop.hai", thuTu.Take(iGan1));
        }
        Assert.True(slot1DaGanShop1.Task.IsCompleted);
    }

    [Fact]
    public async Task GanVideo_N2_KhongDemShop2_TruocKhiTienTrinh1GanShop1()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = Enumerable.Range(1, 2).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString()))
            .Concat(Enumerable.Range(1, 2).Select(i => new SpCanGan("shop.hai", "Shop Hai", "live", (10 + i).ToString())))
            .ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        var dem = new List<string>();
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            lock (dem) dem.Add(OrdersBridgeSession.KhoaShop(shop));
            var khoaShop = OrdersBridgeSession.KhoaShop(shop);
            var items = sp.Where(s => s.KhoaShop == khoaShop).Select(s => new SpCanGanVideo(s.Kind, s.ProductId)).ToList();
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };
        var slot1Vao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanWorkerTienTrinh = async (slot, _, _, ct) =>
        {
            if (slot == 1)
            {
                slot1Vao.TrySetResult();
                await choTiep.Task.WaitAsync(ct);
            }
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await slot1Vao.Task.WaitAsync(TimeSpan.FromSeconds(10));
        lock (dem)
        {
            Assert.Equal(new[] { "shop.mot" }, dem);
        }
        choTiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task GanVideo_N2_WorkerSlot2_TaoPhienMotLanCaLuot()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = Enumerable.Range(1, 2).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString()))
            .Concat(Enumerable.Range(1, 2).Select(i => new SpCanGan("shop.hai", "Shop Hai", "live", (10 + i).ToString())))
            .ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        rig.Host.ThanChayQuanLySpTienTrinh = async (phien, _, _, _, _, khiXong, _, chonShop, _, khiDaGui, ct) =>
        {
            khiDaGui();
            await Task.Delay(40, ct);
            var ds = chonShop!(shops);
            return XongCacShop(ds, khiXong);
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        Assert.Equal(1, rig.Host.SoLanTaoPhienWorker);
        Assert.Contains("xong 2/2 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.True(vong is null || vong.DaXong.Count == 0, "hết danh sách không dừng sớm thì vòng kết thúc");
    }

    [Fact]
    public async Task GanVideo_N2_ChiaDeuTrongShop_50Sp_25_25()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        var sp = Enumerable.Range(1, 50).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString())).ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        var theoSlot = new Dictionary<int, int>();
        rig.Host.ThanWorkerTienTrinh = (slot, v, _, _) =>
        {
            lock (theoSlot) theoSlot[slot] = v.SpConLai.Count;
            Assert.All(v.SpConLai, s => Assert.Equal("shop.mot", s.KhoaShop));
            return Task.FromResult(KetCucViecTienTrinh.Xong);
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        Assert.Equal(25, theoSlot[1]);
        Assert.Equal(25, theoSlot[2]);
    }

    [Fact]
    public async Task GanVideo_N2_K20_Lo20_20_10_ToiDa2LoCungLuc()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        var sp = Enumerable.Range(1, 50).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString())).ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        var lo = new List<int>();
        var dang = 0;
        var max = 0;
        rig.Host.ThanWorkerTienTrinh = async (_, v, _, ct) =>
        {
            lock (lo) lo.Add(v.SpConLai.Count);
            var n = Interlocked.Increment(ref dang);
            int cu;
            do { cu = max; } while (n > cu && Interlocked.CompareExchange(ref max, n, cu) != cu);
            await Task.Delay(30, ct);
            Interlocked.Decrement(ref dang);
            return KetCucViecTienTrinh.Xong;
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 20);
        Assert.True(kq.Started);
        Assert.Equal(new[] { 20, 20, 10 }, lo.OrderByDescending(x => x).ToArray());
        Assert.True(max <= 2);
    }

    [Fact]
    public async Task GanVideo_N3_T1_ChiMotTienTrinhCoViec()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        var sp = new[] { new SpCanGan("shop.mot", "Shop Một", "live", "1") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        var slots = new HashSet<int>();
        rig.Host.ThanWorkerTienTrinh = (slot, _, _, _) =>
        {
            lock (slots) slots.Add(slot);
            return Task.FromResult(KetCucViecTienTrinh.Xong);
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 3, null);
        Assert.True(kq.Started);
        Assert.Equal(new[] { 1 }, slots.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task GanVideo_N2_PhanLoi_GiaoLaiCungShop_ChuaDemShopKe()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var sp = Enumerable.Range(1, 2).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString()))
            .Concat(new[] { new SpCanGan("shop.hai", "Shop Hai", "live", "9") })
            .ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        var dem = new List<string>();
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            lock (dem) dem.Add(OrdersBridgeSession.KhoaShop(shop));
            var khoaShop = OrdersBridgeSession.KhoaShop(shop);
            var items = sp.Where(s => s.KhoaShop == khoaShop).Select(s => new SpCanGanVideo(s.Kind, s.ProductId)).ToList();
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };
        var slot2DaLoi = 0;
        var loiXong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choGiaoLai = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanWorkerTienTrinh = async (slot, v, _, ct) =>
        {
            var shop = v.SpConLai[0].KhoaShop;
            if (shop == "shop.mot" && slot == 2 && Interlocked.CompareExchange(ref slot2DaLoi, 1, 0) == 0)
            {
                loiXong.TrySetResult();
                await choGiaoLai.Task.WaitAsync(ct);
                lock (dem) Assert.DoesNotContain("shop.hai", dem);
                return KetCucViecTienTrinh.LoiGiaoLai;
            }
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await loiXong.Task.WaitAsync(TimeSpan.FromSeconds(10));
        lock (dem) Assert.Equal(new[] { "shop.mot" }, dem);
        choGiaoLai.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
        lock (dem) Assert.Contains("shop.hai", dem);
    }

    [Fact]
    public async Task GanVideo_N2_Bang_GanShop1_ChiShop1DangLam_TienTrinh1Va2()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
            new ShopListItem("3", "Shop Ba", "shop.ba"),
        };
        var sp = Enumerable.Range(1, 4).Select(i => new SpCanGan("shop.mot", "Shop Một", "live", i.ToString())).ToList();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, sp, null, false, 0));
        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;
        var caHai = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dang = 0;
        rig.Host.ThanWorkerTienTrinh = async (_, _, _, ct) =>
        {
            if (Interlocked.Increment(ref dang) >= 2) caHai.TrySetResult();
            await caHai.Task.WaitAsync(ct);
            await choTiep.Task.WaitAsync(ct);
            return KetCucViecTienTrinh.Xong;
        };

        var chay = ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        await caHai.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await XemRig.ChoAsync(() => moi is { Dong.Count: 3 } && moi.Dong[0].TrangThai == TrangThaiShopTienDo.DangLam);
        Assert.Equal(TrangThaiShopTienDo.DangLam, moi!.Dong[0].TrangThai);
        Assert.Contains("1", moi.Dong[0].TienTrinh);
        Assert.Contains("2", moi.Dong[0].TienTrinh);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, moi.Dong[1].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, moi.Dong[2].TrangThai);
        choTiep.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
    }

    [Fact]
    public async Task GanVideo_N2_KhoaDemBangKhoaGan_NhieuShop()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var khoaDem = new List<string?>();
        var khoaGan = new List<string>();
        string? khoaWorkerLucGan = null;
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            khoaDem.Add(rig.Host.KhoaTienTrinh1ChoTest);
            var items = new[] { new SpCanGanVideo("live", OrdersBridgeSession.KhoaShop(shop) + "-1"), new SpCanGanVideo("live", OrdersBridgeSession.KhoaShop(shop) + "-2") };
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };
        rig.Host.ThanGanVideoTrenPhien = async (phien, shop, khoa, ids, baoTienDo, khiDaGui, ct) =>
        {
            lock (khoaGan) khoaGan.Add(khoa);
            if (XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase))
                khoaWorkerLucGan = khoa;
            khiDaGui();
            await Task.Delay(40, ct);
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        Assert.NotEmpty(khoaDem);
        Assert.All(khoaDem, k => Assert.Equal(rig.Host.KhoaTienTrinh1ChoTest, k));
        Assert.Contains(rig.Host.KhoaTienTrinh1ChoTest, khoaGan);
        Assert.All(khoaGan.Where(k => k == khoaDem[0]), k => Assert.Equal(khoaDem[0], k));
        Assert.False(string.IsNullOrEmpty(khoaWorkerLucGan));
        Assert.Contains(khoaWorkerLucGan, khoaGan);
        Assert.NotEqual(khoaDem[0], khoaWorkerLucGan);
        Assert.All(khoaDem, k => Assert.Equal(khoaDem[0], k));
    }

    [Fact]
    public async Task GanVideo_N2_Slot2_GanShop2_VaShop3HaiTienTrinh()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
            new ShopListItem("3", "Shop Ba", "shop.ba"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoaShop = OrdersBridgeSession.KhoaShop(shop);
            var n = khoaShop == "shop.hai" ? 2 : 3;
            var items = Enumerable.Range(1, n).Select(i => new SpCanGanVideo("live", khoaShop + "-" + i)).ToList();
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };
        var gan = new List<string>();
        rig.Host.ThanGanVideoTrenPhien = async (phien, shop, khoa, ids, baoTienDo, khiDaGui, ct) =>
        {
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            lock (gan) gan.Add($"{slot}:{OrdersBridgeSession.KhoaShop(shop)}");
            khiDaGui();
            await Task.Delay(40, ct);
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        lock (gan)
        {
            Assert.Contains("2:shop.hai", gan);
            Assert.Contains("1:shop.ba", gan);
            Assert.Contains("2:shop.ba", gan);
        }
        Assert.Equal(1, rig.Host.SoLanTaoPhienWorker);
    }

    [Fact]
    public async Task GanVideo_N2_Shop1Xong_TruocKhiDemShop2()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var moc = new List<string>();
        rig.Host.TienDoVongDoi += b =>
        {
            if (b.Dong is { Count: > 0 } && b.Dong[0].TrangThai == TrangThaiShopTienDo.Xong)
                lock (moc) { if (!moc.Contains("xong-shop1")) moc.Add("xong-shop1"); }
        };
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoaShop = OrdersBridgeSession.KhoaShop(shop);
            lock (moc) moc.Add("dem-" + khoaShop);
            var items = new[] { new SpCanGanVideo("live", khoaShop + "-1"), new SpCanGanVideo("live", khoaShop + "-2") };
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };
        rig.Host.ThanGanVideoTrenPhien = async (_, shop, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            await Task.Delay(40, ct);
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        lock (moc)
        {
            var iXong = moc.IndexOf("xong-shop1");
            var iDem2 = moc.IndexOf("dem-shop.hai");
            Assert.True(iXong >= 0, string.Join(",", moc));
            Assert.True(iDem2 > iXong, string.Join(",", moc));
        }
    }

    [Fact]
    public async Task GanVideo_N2_SpLoi_GiaoLai_ChiTruSpDaGan()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2") }, null, null, false));
        var lanSp2 = 0;
        var idsLan2 = new List<string>();
        rig.Host.ThanGanVideoTrenPhien = async (_, _, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            await Task.Delay(40, ct);
            var ds = (ids ?? Array.Empty<string>()).ToList();
            if (ds.Contains("live:2") && Interlocked.Increment(ref lanSp2) == 1)
            {
                var daGan = ds.Where(s => s != "live:2").Select(s =>
                {
                    var c = s.IndexOf(':');
                    return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
                }).ToList();
                return new KetQuaGanVideoMotShop(false, "còn lỗi", "other", false,
                    daGan,
                    new[] { new SpGanVideoKetQua("live", "2", "timeout") },
                    Array.Empty<SpGanVideoKetQua>());
            }
            if (ds.Contains("live:2"))
                lock (idsLan2) idsLan2.AddRange(ds);
            var xong = ds.Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, xong, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 2);
        Assert.True(kq.Started);
        Assert.True(lanSp2 >= 2);
        Assert.Contains(idsLan2, s => s == "live:2");
        Assert.DoesNotContain(idsLan2, s => s == "live:1");
    }

    [Fact]
    public async Task GanVideo_N2_DemLoi429_SangShopKe()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var dem = new List<string>();
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoa = OrdersBridgeSession.KhoaShop(shop);
            lock (dem) dem.Add(khoa);
            if (khoa == "shop.mot")
                return Task.FromResult(new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "Shopee đang giới hạn tần suất (HTTP 429)", "rate-limit", false));
            return Task.FromResult(new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        lock (dem) Assert.Equal(new[] { "shop.mot", "shop.hai" }, dem);
        Assert.DoesNotContain("dừng cả lượt", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("xong 1/2 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lỗi 1", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Shopee từ chối", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GanVideo_N2_KetQuaThieuDanhSach_GiaoLai_ShopKhongXong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2") }, null, null, false));
        var lanGan = 0;
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = async (_, _, _, _, _, khiDaGui, ct) =>
        {
            Interlocked.Increment(ref lanGan);
            khiDaGui();
            await Task.Delay(20, ct);
            return OrdersBridgeSession.DocKetQuaGanVideoMotShop("""{"ok":true,"tomTat":"xong"}""");
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 2);
        Assert.True(kq.Started);
        Assert.True(lanGan >= 2, "thiếu danh sách phải giao lại");
        Assert.NotNull(banCuoi);
        Assert.NotEqual(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
        Assert.DoesNotContain("gắn xong 2/2", kq.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("shop lỗi (không xong)", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.False(vong?.DaXong.Contains("shop.mot") ?? false);
    }

    [Fact]
    public async Task GanVideo_N2_DemLoiDoc_ShopLoi_KhongXong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoa = OrdersBridgeSession.KhoaShop(shop);
            if (khoa == "shop.mot")
                return Task.FromResult(new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "không đọc được thông tin 2 SP (HTTP 403)", "forbidden", false, SoLoiDoc: 2));
            return Task.FromResult(new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, banCuoi!.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi.Dong[1].TrangThai);
        Assert.Contains("lỗi", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("xong 2/2 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Shopee từ chối", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Shop Một", rig.NhatCua("a@mail.com"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GanVideo_N2_BaShop429LienTiep_DungCaLuot()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = Enumerable.Range(1, 4)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var dem = new List<string>();
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoa = OrdersBridgeSession.KhoaShop(shop);
            lock (dem) dem.Add(khoa);
            return Task.FromResult(new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "Shopee đang giới hạn tần suất (HTTP 429)", "rate-limit", false));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        lock (dem)
        {
            Assert.Contains("shop.1", dem);
            Assert.Contains("shop.2", dem);
            Assert.Contains("shop.3", dem);
            Assert.DoesNotContain("shop.4", dem);
        }
        Assert.Contains("429", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.NotNull(vong);
        Assert.DoesNotContain("shop.4", vong!.DaXong);
    }

    [Fact]
    public async Task GanVideo_N2_CaptchaSlot2_LyDoRo_KhongDongCuaSo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2") }, null, null, false));
        var dongLucCaptcha = -1;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            await Task.Delay(40, ct);
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                dongLucCaptcha = rig.SoLanDongTrinhDuyetSach;
                return new KetQuaGanVideoMotShop(false, "rơi captcha khi mở Chi tiết shop", "captcha", true,
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
            }
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.Contains("captcha ở tiến trình 2", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.True(dongLucCaptcha >= 0);
        Assert.Equal(dongLucCaptcha, rig.SoLanDongTrinhDuyetSach);
        Assert.Contains("captcha", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.DoesNotContain("shop.mot", vong?.DaXong ?? Array.Empty<string>());
    }

    [Fact]
    public async Task GanVideo_N2_VePickerLoi_LanSauVaoLaiPicker()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoa = OrdersBridgeSession.KhoaShop(shop);
            var items = khoa == "shop.mot"
                ? new[] { new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2") }
                : new[] { new SpCanGanVideo("live", "3"), new SpCanGanVideo("live", "4") };
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };
        var lanSlot2 = 0;
        var pickerBiXoa = false;
        var pickerLai = false;
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = async (phien, shop, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            await Task.Delay(30, ct);
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                var lan = Interlocked.Increment(ref lanSlot2);
                if (lan == 1 && OrdersBridgeSession.KhoaShop(shop) == "shop.mot")
                {
                    _ = Task.Run(async () =>
                    {
                        for (var i = 0; i < 40; i++)
                        {
                            await Task.Delay(15);
                            if (!rig.Host.WorkerDaVaoPickerChoTest(2)) { pickerBiXoa = true; break; }
                        }
                    });
                    return new KetQuaGanVideoMotShop(false, "không về picker", "other", false,
                        Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(),
                        VePickerOk: false);
                }
                pickerLai = rig.Host.WorkerDaVaoPickerChoTest(2);
            }
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.True(lanSlot2 >= 2);
        await XemRig.ChoAsync(() => pickerBiXoa);
        Assert.True(pickerBiXoa);
        Assert.True(pickerLai);
        Assert.Contains("xong 2/2 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("shop lỗi (không xong)", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi.Dong[1].TrangThai);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.True(vong is null || vong.DaXong.Count == 0, "hết danh sách không dừng sớm thì vòng kết thúc");
    }

    [Fact]
    public async Task GanVideo_N2_Unverified_GiaoLai_ShopKhongXong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2") }, null, null, false));
        var lanGan = 0;
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = async (_, _, _, _, _, khiDaGui, ct) =>
        {
            Interlocked.Increment(ref lanGan);
            khiDaGui();
            await Task.Delay(20, ct);
            return OrdersBridgeSession.DocKetQuaGanVideoMotShop(
                """{"ok":true,"tomTat":"xong","attachedItems":[],"failedItems":[],"skippedItems":[],"unverifiedItems":[{"kind":"live","productId":"1","reason":"chưa xác minh"},{"kind":"live","productId":"2","reason":"chưa xác minh"}]}""");
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 2);
        Assert.True(kq.Started);
        Assert.True(lanGan >= 2, "unverified phải giao lại");
        Assert.NotNull(banCuoi);
        Assert.NotEqual(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
        Assert.Contains("shop lỗi (không xong)", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.False(vong?.DaXong.Contains("shop.mot") ?? false);
    }

    [Fact]
    public async Task GanVideo_N2_Slot2LoiLienTuc_Slot1Lam_ShopXong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2") }, null, null, false));
        var lanSlot2 = 0;
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanWorkerTienTrinh = async (slot, _, _, ct) =>
        {
            await Task.Delay(30, ct);
            if (slot == 2)
            {
                Interlocked.Increment(ref lanSlot2);
                return KetCucViecTienTrinh.LoiGiaoLai;
            }
            return KetCucViecTienTrinh.Xong;
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("shop lỗi (không xong)", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.True(vong is null || vong.DaXong.Count == 0, "hết danh sách không dừng sớm thì vòng kết thúc");
        Assert.True(lanSlot2 <= 2, "slot 2 lỗi không được tự lấy lại đến hết trần giao: " + lanSlot2);
    }

    [Fact]
    public async Task GanVideo_N2_NoAppSlot2_BaoDungLoai_DongCuaSo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2") }, null, null, false));
        var dongLucLoi = -1;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            await Task.Delay(40, ct);
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                dongLucLoi = rig.SoLanDongTrinhDuyetSach;
                return new KetQuaGanVideoMotShop(false, "Chưa mở app Shopee Upload / sai cổng", "no-app", false,
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
            }
            await Task.Delay(80, ct);
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.Contains("no-app", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("captcha", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.True(dongLucLoi >= 0);
        Assert.True(rig.SoLanDongTrinhDuyetSach > dongLucLoi, "no-app phải đóng cửa sổ như thường");
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.DoesNotContain("shop.mot", vong?.DaXong ?? Array.Empty<string>());
    }

    [Fact]
    public async Task GanVideo_N2_Gan429Le_SangShopKe_KhongLapBonLan()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var dem = new List<string>();
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoa = OrdersBridgeSession.KhoaShop(shop);
            lock (dem) dem.Add(khoa);
            if (khoa == "shop.mot")
                return Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2") }, null, null, false));
            return Task.FromResult(new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false));
        };
        var lanGanShop1 = 0;
        var soLanCho = 0;
        rig.Host.ChoNguoiTienTrinhChoTest = (_, _) =>
        {
            Interlocked.Increment(ref soLanCho);
            return Task.CompletedTask;
        };
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = async (_, shop, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            await Task.Delay(20, ct);
            if (OrdersBridgeSession.KhoaShop(shop) == "shop.mot")
            {
                Interlocked.Increment(ref lanGanShop1);
                return new KetQuaGanVideoMotShop(false, "Shopee đang giới hạn tần suất (HTTP 429)", "rate-limit", false,
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
            }
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        lock (dem) Assert.Equal(new[] { "shop.mot", "shop.hai" }, dem);
        Assert.True(lanGanShop1 <= 2, "429 lẻ không được giao lại 4–6 lần: " + lanGanShop1);
        Assert.Equal(0, soLanCho);
        Assert.DoesNotContain("dừng cả lượt", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lỗi 1", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(banCuoi);
        Assert.NotEqual(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi.Dong[1].TrangThai);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.True(vong is null || vong.DaXong.Count == 0, "hết danh sách không dừng sớm thì vòng kết thúc");
    }

    [Fact]
    public async Task GanVideo_N2_DemNoExt_DungLuot_KhongDemShopKe()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var dem = new List<string>();
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoa = OrdersBridgeSession.KhoaShop(shop);
            lock (dem) dem.Add(khoa);
            return Task.FromResult(new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(),
                "Quản lý SP: extension Đơn hàng không nhận lệnh sellerApp sau 60 giây (bản extension cũ?).", "no-ext", false));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, null);
        Assert.True(kq.Started);
        lock (dem) Assert.Equal(new[] { "shop.mot" }, dem);
        Assert.Contains("no-ext", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("captcha", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.DoesNotContain("shop.mot", vong?.DaXong ?? Array.Empty<string>());
        Assert.DoesNotContain("shop.hai", vong?.DaXong ?? Array.Empty<string>());
    }

    [Fact]
    public async Task GanVideo_N2_XongLuot_DonThuMucTam()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1") }, null, null, false));
        rig.Host.ThanGanVideoTrenPhien = (_, _, _, ids, _, khiDaGui, _) =>
        {
            khiDaGui();
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return Task.FromResult(new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        await XemRig.ChoAsync(() => rig.SoLanDonTam > 0);
        Assert.True(rig.SoLanDonTam > 0);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.True(vong is null || vong.DaXong.Count == 0, "hết danh sách không dừng sớm thì vòng kết thúc");
    }

    [Fact]
    public async Task GanVideo_N2_429RoiLanSauXong_XoaLoaiRateLimit()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoa = OrdersBridgeSession.KhoaShop(shop);
            if (khoa == "shop.mot")
                return Task.FromResult(new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "Shopee đang giới hạn tần suất (HTTP 429)", "rate-limit", false));
            return Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1") }, null, null, false));
        };
        var lanGanShop2 = 0;
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = (_, shop, _, ids, _, khiDaGui, _) =>
        {
            khiDaGui();
            if (OrdersBridgeSession.KhoaShop(shop) == "shop.hai" && Interlocked.Increment(ref lanGanShop2) == 1)
            {
                return Task.FromResult(new KetQuaGanVideoMotShop(false, "Shopee đang giới hạn tần suất (HTTP 429)", "rate-limit", false,
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
            }
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return Task.FromResult(new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.True(lanGanShop2 >= 2, "shop 2 là 429 thứ hai liên tiếp nên host chờ rồi thử lại");
        Assert.Contains("xong 1/2 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dừng cả lượt", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi!.Dong[1].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, banCuoi.Dong[0].TrangThai);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.True(vong is null || vong.DaXong.Count == 0, "hết danh sách không dừng sớm thì vòng kết thúc");
    }

    [Fact]
    public async Task GanVideo_N2_Slot1Xong_Slot2_429_TuChoi_GiuLoai_Chuoi429Tang()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2") }, null, null, false));
        var slot2Da429 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                slot2Da429.TrySetResult();
                return new KetQuaGanVideoMotShop(false, "Shopee đang giới hạn tần suất (HTTP 429)", "rate-limit", false,
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
            }
            await slot2Da429.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            await Task.Delay(30, ct);
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, banCuoi!.Dong[0].TrangThai);
        Assert.Equal("rate-limit", rig.Host.LoaiLoiShopVideoChoTest("shop.mot"));
        Assert.Equal(1, rig.Host.So429LienTiepVideoChoTest);
        Assert.Contains("Shopee từ chối", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.Video);
        Assert.True(vong is null || vong.DaXong.Count == 0, "hết danh sách không dừng sớm thì vòng kết thúc");
    }

    [Fact]
    public async Task GanVideo_N2_SauLo_Lo2_429_KhongRutLoConLai_ChoRoiThuLai_GomDuSp()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var khoa = OrdersBridgeSession.KhoaShop(shop);
            if (khoa == "shop.mot")
                return Task.FromResult(new KetQuaDemSpGanVideo(true, new[] { new SpCanGanVideo("live", "1") }, null, null, false));
            var items = Enumerable.Range(1, 6).Select(i => new SpCanGanVideo("live", i.ToString())).ToArray();
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };
        var daCho = 0;
        rig.Host.ChoNguoiTienTrinhChoTest = (_, _) =>
        {
            Interlocked.Increment(ref daCho);
            return Task.CompletedTask;
        };
        var loShop2TruocCho = new HashSet<string>(StringComparer.Ordinal);
        var khoaLo = new object();
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = async (_, shop, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            var khoa = OrdersBridgeSession.KhoaShop(shop);
            var idSp = (ids ?? Array.Empty<string>()).FirstOrDefault() ?? "";
            if (khoa == "shop.mot")
            {
                return new KetQuaGanVideoMotShop(false, "Shopee đang giới hạn tần suất (HTTP 429)", "rate-limit", false,
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
            }
            if (Volatile.Read(ref daCho) == 0)
            {
                lock (khoaLo) loShop2TruocCho.Add(idSp);
                if (idSp == "live:2")
                {
                    return new KetQuaGanVideoMotShop(false, "Shopee đang giới hạn tần suất (HTTP 429)", "rate-limit", false,
                        Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
                }
                await Task.Delay(200, ct);
            }
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.True(daCho >= 1, "shop 2 là 429 thứ hai liên tiếp nên host chờ rồi thử lại");
        lock (khoaLo)
        {
            Assert.True(loShop2TruocCho.Count <= 2, "không rút thêm lô 3..6 cùng shop: " + string.Join(",", loShop2TruocCho));
            Assert.DoesNotContain("live:3", loShop2TruocCho);
            Assert.DoesNotContain("live:4", loShop2TruocCho);
            Assert.DoesNotContain("live:5", loShop2TruocCho);
            Assert.DoesNotContain("live:6", loShop2TruocCho);
        }
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, banCuoi!.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi.Dong[1].TrangThai);
        Assert.Contains("xong 1/2 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GanVideo_N2_Forbidden_KhongGiaoLaiBaLan_TuChoi()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var items = Enumerable.Range(1, 4).Select(i => new SpCanGanVideo("live", i.ToString())).ToArray();
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        var lan403 = 0;
        var loDaGiao = new HashSet<string>(StringComparer.Ordinal);
        var khoaLo = new object();
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            var idSp = (ids ?? Array.Empty<string>()).FirstOrDefault() ?? "";
            lock (khoaLo) loDaGiao.Add(idSp);
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                Interlocked.Increment(ref lan403);
                return new KetQuaGanVideoMotShop(false, "Shopee chặn lệnh (403)", "forbidden", false,
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
            }
            await Task.Delay(200, ct);
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.Equal(1, lan403);
        lock (khoaLo)
        {
            Assert.True(loDaGiao.Count <= 2, "403 không được rút thêm lô: " + string.Join(",", loDaGiao));
            Assert.DoesNotContain("live:3", loDaGiao);
            Assert.DoesNotContain("live:4", loDaGiao);
        }
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, banCuoi!.Dong[0].TrangThai);
        Assert.Equal("forbidden", rig.Host.LoaiLoiShopVideoChoTest("shop.mot"));
        Assert.Contains("Shopee từ chối", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        _ = kq;
    }

    [Fact]
    public async Task GanVideo_N2_HaiLoiChuanBiLienTiep_TamNgatWorkerPhu()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var items = Enumerable.Range(1, 6).Select(i => new SpCanGanVideo("live", i.ToString())).ToArray();
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        var lanSlot2 = 0;
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                Interlocked.Increment(ref lanSlot2);
                throw new InvalidOperationException("không vào picker");
            }
            await Task.Delay(80, ct);
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Video, null, default, 2, 1);
        Assert.True(kq.Started);
        Assert.Equal(2, lanSlot2);
        Assert.True(rig.Host.SlotTamNgatChoTest(2));
        Assert.Contains("tạm ngắt", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
    }

    [Fact]
    public async Task AutoUpload_N2_TaiSuDungPhienMoTheoSlot_KhongMoMoiMoiShop_VaPhatDangShop()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = Enumerable.Range(1, 4)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();

        rig.Host.ThanChuanBiTienTrinh = (_, viec, _) =>
        {
            Assert.Equal(ViecQuanLySp.UploadSp, viec);
            return Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        };
        rig.Host.ThanChayQuanLySpTienTrinh = (_, _, _, _, _, _, _, _, _, _, _) =>
            throw new InvalidOperationException("AutoUpload đa tiến trình phải tái sử dụng phiên mở thay vì mở mới mỗi shop!");

        var phienTheoSlot = new HashSet<OrdersBridgeSession>();
        var khoaPhien = new object();
        var tinTienDo = new List<string>();
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;

        rig.Host.ThanMotShopTrenPhien = async (phien, shop, viec, _, _, baoTienDo, _, _, ct) =>
        {
            Assert.Equal(ViecQuanLySp.UploadSp, viec);
            lock (khoaPhien) phienTheoSlot.Add(phien);
            baoTienDo?.Invoke(new TienDoQuanLySp(1, 1, shop.ShopName, "Đang tải bản mẫu..."));
            await Task.Delay(25, ct);
            return new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(shop), shop.ShopName, true, "Đã upload xong"),
                null, null, false, true);
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());

        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(
            plan,
            p => { lock (tinTienDo) tinTienDo.Add(p); },
            default,
            soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.Contains("4/4 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.True(phienTheoSlot.Count <= 2, "4 shop chạy trên 2 slot chỉ được dùng tối đa 2 phiên mở");
        Assert.Equal(4, tinTienDo.Count(t => AutoUploadTienDoTin.Doc(t, out var dang, out _, out _, out _) && dang));
        Assert.Equal(4, tinTienDo.Count(t => AutoUploadTienDoTin.Doc(t, out var dang, out var ok, out _, out _) && !dang && ok));
        Assert.NotNull(banCuoi);
        Assert.NotNull(banCuoi!.CacTienTrinh);
        Assert.Equal(2, banCuoi.CacTienTrinh!.Count);
    }

    [Fact]
    public async Task RunAutoVideoAsync_ChiChayShopTick_GiuVongCu_VaPhatCacTienTrinh()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
            new ShopListItem("3", "Shop Ba", "shop.ba"),
        };

        // Ghi sẵn shop.mot đã qua vòng trước đó
        VongTuDong.GhiKetQuaShop(rig.Host.KhoVongChoTest, id, ViecQuanLySp.Video, new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "xong"), DateTime.UtcNow);

        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var shopDuocDem = new List<string>();
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            lock (shopDuocDem) shopDuocDem.Add(shop.LoginName);
            return Task.FromResult(new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", "10")], null, null, false));
        };
        rig.Host.ThanWorkerTienTrinh = (_, _, _, _) => Task.FromResult(KetCucViecTienTrinh.Xong);

        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;

        // Người dùng chỉ tick shop.hai (còn shop.ba chưa chạy nên vòng chưa hoàn tất toàn bộ tài khoản)
        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 2, soSpMoiTienTrinh: null, chiChayKhoaShop: ["shop.hai"]);
        Assert.True(kq.Started);
        Assert.Equal(["shop.hai"], shopDuocDem);
        Assert.NotNull(banCuoi);
        Assert.Single(banCuoi!.Dong);
        Assert.Equal("Shop Hai", banCuoi.Dong[0].TenShop);
        Assert.NotNull(banCuoi.CacTienTrinh);
        Assert.Equal(2, banCuoi.CacTienTrinh!.Count);

        // Vòng vẫn giữ cả shop.mot lẫn shop.hai vì shop.ba chưa chạy
        var (daXong, _) = ((IAutoProductMan)rig.Host).DocVongGanVideo(id);
        Assert.Contains("shop.mot", daXong, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("shop.hai", daXong, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("shop.ba", daXong, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LuotThuHaiBiTuChoi_KhongGhiDeSoTienTrinhVaKhongXoaChiChayKhoaShopVideo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        var vaoChuanBi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTiep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanChuanBiTienTrinh = async (_, _, ct) =>
        {
            vaoChuanBi.TrySetResult();
            await choTiep.Task.WaitAsync(ct);
            return new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0);
        };
        var shopDuocDem = new List<string>();
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            lock (shopDuocDem) shopDuocDem.Add(shop.LoginName);
            return Task.FromResult(new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2")], null, null, false));
        };
        rig.Host.ThanWorkerTienTrinh = (_, _, _, _) => Task.FromResult(KetCucViecTienTrinh.Xong);

        var chay1 = ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 2, soSpMoiTienTrinh: null, chiChayKhoaShop: ["shop.hai"]);
        await vaoChuanBi.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Lượt thứ 2 bị từ chối KHÔNG được xoá _chiChayKhoaShopVideoLuot hay đè _soTienTrinhLuot = 1
        var tuChoi1 = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 1, chiChayKhoaShop: null);
        Assert.False(tuChoi1.Started);
        var tuChoi2 = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Sync, null, default, soTienTrinh: 1);
        Assert.False(tuChoi2.Started);

        choTiep.TrySetResult();
        var kq1 = await chay1;
        Assert.True(kq1.Started);
        Assert.Equal(["shop.hai"], shopDuocDem);
        Assert.Contains("2 tiến trình", kq1.Message ?? "");
    }

    [Fact]
    public async Task AutoUpload_N2_SuotLucWorkerChay_GiuEmailVaGuard_CaptchaBaoRoLyDoVaGiuNutDong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = new[]
        {
            new ShopListItem("1", "Shop 1", "shop.1"),
            new ShopListItem("2", "Shop 2", "shop.2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        string? emailLucChay = null;
        var thuocTkLucChay = false;
        rig.Host.ThanMotShopTrenPhien = async (phien, shop, _, _, _, _, _, _, ct) =>
        {
            emailLucChay ??= rig.Host.EmailTaiKhoanDangDung;
            if (rig.Host.ThuocTaiKhoan(id)) thuocTkLucChay = true;
            await Task.Delay(20, ct);
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec\\2", StringComparison.OrdinalIgnoreCase)
                || XemRig.DuongHoSoPhien(phien).Contains("xem-viec/2", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                return new KetQuaMotShopTrenPhien(
                    new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(shop), shop.ShopName, false, "rơi captcha khi upload", "captcha"),
                    "captcha", "rơi captcha khi upload", true, false);
            }
            return new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(shop), shop.ShopName, true, "ok"),
                null, null, false, true);
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());

        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, soTienTrinh: 2);
        Assert.True(kq.Started);
        Assert.Equal("a@mail.com", emailLucChay);
        Assert.True(thuocTkLucChay);
        Assert.Contains("captcha ở tiến trình 2", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.True(rig.Host.CoCuaSoListShop, "worker giữ mở sau captcha thì nút Đóng list shop phải nhận diện được");

        rig.Host.CloseListShop();
        Assert.False(rig.Host.CoCuaSoListShop);
    }

    [Fact]
    public async Task AutoUpload_N2_KhongChepDuocHoSo_DuDaCoHoSoWorkerCu_VanGiamVe1TienTrinhTrenHoSoXem()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var hoSoWorker1Cu = BrowserProfilePaths.ForAccountXemWorker(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo, 1);
        Directory.CreateDirectory(hoSoWorker1Cu);
        File.WriteAllText(Path.Combine(hoSoWorker1Cu, "Cookies"), "cookie-cu-tuan-truoc");
        rig.Host.HoSoXemConSongChoTest = _ => true;   // giả lập Brave hồ sơ xem chưa nhả khoá -> soChep == 0

        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = new[]
        {
            new ShopListItem("1", "Shop 1", "shop.1"),
            new ShopListItem("2", "Shop 2", "shop.2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var duongHoSoDaChay = new List<string>();
        rig.Host.ThanMotShopTrenPhien = (phien, shop, _, _, _, _, _, _, _) =>
        {
            lock (duongHoSoDaChay) duongHoSoDaChay.Add(XemRig.DuongHoSoPhien(phien));
            return Task.FromResult(new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(shop), shop.ShopName, true, "ok"),
                null, null, false, true));
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());

        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, soTienTrinh: 2);
        Assert.True(kq.Started);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.All(duongHoSoDaChay, p => Assert.DoesNotContain("xem-viec", p, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("2/2 shop", kq.Message ?? "");
    }

    [Fact]
    public async Task RunAutoVideoAsync_N2_TickChayLaiShopDaQuaVong_BangTienDoCapNhatDangLamVaXong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        VongTuDong.GhiKetQuaShop(rig.Host.KhoVongChoTest, id, ViecQuanLySp.Video, new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "xong"), DateTime.UtcNow);

        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var cacTrangThaiDong = new List<TrangThaiShopTienDo>();
        rig.Host.TienDoVongDoi += b =>
        {
            if (b.Dong is { Count: > 0 })
                lock (cacTrangThaiDong) cacTrangThaiDong.Add(b.Dong[0].TrangThai);
        };
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            rig.Host.BaoDangDemMotShop(1, 1, shop, "đang kiểm 1/2…");
            return Task.FromResult(new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2")], null, null, false));
        };
        rig.Host.ThanWorkerTienTrinh = (_, _, _, _) => Task.FromResult(KetCucViecTienTrinh.Xong);

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 2, chiChayKhoaShop: ["shop.mot"]);
        Assert.True(kq.Started);
        Assert.DoesNotContain(TrangThaiShopTienDo.DaChayTruoc, cacTrangThaiDong);
        Assert.Contains(TrangThaiShopTienDo.DangLam, cacTrangThaiDong);
        Assert.Equal(TrangThaiShopTienDo.Xong, cacTrangThaiDong[^1]);
    }

    [Fact]
    public async Task RunAutoVideoAsync_HaiShopTrungTenHienThi_ChiChayDungShopDuocTick()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var shops = new[]
        {
            new ShopListItem("101", "Shop Trùng Tên", "shop.mot"),
            new ShopListItem("102", "Shop Trùng Tên", "shop.hai"),
        };
        rig.Svc.OnShopListRead(id, shops);

        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var shopDuocDem = new List<string>();
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            lock (shopDuocDem) shopDuocDem.Add(shop.LoginName);
            return Task.FromResult(new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", "1")], null, null, false));
        };
        rig.Host.ThanWorkerTienTrinh = (_, _, _, _) => Task.FromResult(KetCucViecTienTrinh.Xong);

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 2, chiChayKhoaShop: ["shop.mot"]);
        Assert.True(kq.Started);
        Assert.Equal(["shop.mot"], shopDuocDem);
    }

    [Fact]
    public async Task GanVideo_N3_CongGianCachVaoShop_KhongMoChiTietDongLoatBaTienTrinh()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Zhaha store", "zhaha.store") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var items = Enumerable.Range(1, 6).Select(i => new SpCanGanVideo("live", i.ToString())).ToArray();
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));

        var dangMoCungLuc = 0;
        var dinhMoCungLuc = 0;
        var dangGanSongSong = 0;
        var dinhGanSongSong = 0;
        var soLanChoGianCach = 0;
        rig.Host.ChoGianCachVaoShopVideoChoTest = async (ts, ct) =>
        {
            if (ts == XemLaneHost.GianCachVaoShopGanVideo)
                Interlocked.Increment(ref soLanChoGianCach);
            await Task.Delay(35, ct);
        };

        rig.Host.ThanGanVideoTrenPhien = async (_, _, _, ids, _, khiDaGui, ct) =>
        {
            // Pha 1: mở Chi tiết + đọc kế hoạch trước khi gửi lệnh (không bao giờ được > 1 tiến trình cùng lúc)
            var mo = Interlocked.Increment(ref dangMoCungLuc);
            while (true)
            {
                var cu = Volatile.Read(ref dinhMoCungLuc);
                if (mo <= cu || Interlocked.CompareExchange(ref dinhMoCungLuc, mo, cu) == cu) break;
            }
            await Task.Delay(15, ct);
            Interlocked.Decrement(ref dangMoCungLuc);
            khiDaGui();

            // Pha 2: gắn video thật sự — cả 3 tiến trình vẫn chạy song song sau khi qua cổng giãn cách
            var gan = Interlocked.Increment(ref dangGanSongSong);
            while (true)
            {
                var cu = Volatile.Read(ref dinhGanSongSong);
                if (gan <= cu || Interlocked.CompareExchange(ref dinhGanSongSong, gan, cu) == cu) break;
            }
            await Task.Delay(140, ct);
            Interlocked.Decrement(ref dangGanSongSong);

            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 3);
        Assert.True(kq.Started);
        Assert.Equal(1, dinhMoCungLuc); // mở Chi tiết + lập kế hoạch tuần tự từng tiến trình (không dồn 3 cú SSO / 60 request cùng lúc)
        Assert.True(dinhGanSongSong >= 2, $"sau khi qua cổng vào shop các tiến trình vẫn gắn song song (đỉnh={dinhGanSongSong})");
        Assert.Equal(3, soLanChoGianCach);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GanVideo_N2_LoiMotPhanSp_GiuChiTietLoiTrenBang_VaResetSlotPhuKhiNghiGiuaShop()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Janvan store", "janvan.store"),
            new ShopListItem("2", "Hakimi Srore", "hakimi.store"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
            Task.FromResult(shop.LoginName == "janvan.store"
                ? new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2")], null, null, false)
                : new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", "9")], null, null, false));

        TienDoVongTuDong? banMoiNhat = null;
        TienDoVongTuDong? banLucNghiGiuaShop = null;
        rig.Host.TienDoVongDoi += b => banMoiNhat = b;
        rig.Host.NghiGiuaShopTienTrinhChoTest = _ =>
        {
            banLucNghiGiuaShop = banMoiNhat;
            return Task.CompletedTask;
        };

        rig.Host.ThanGanVideoTrenPhien = (_, shop, _, ids, _, khiDaGui, _) =>
        {
            khiDaGui();
            var idSp = (ids ?? Array.Empty<string>()).FirstOrDefault() ?? "";
            if (shop.LoginName == "janvan.store" && idSp == "live:2")
            {
                return Task.FromResult(new KetQuaGanVideoMotShop(
                    false, "video quá dung lượng tối đa", "other", false,
                    Array.Empty<SpGanVideoKetQua>(),
                    [new SpGanVideoKetQua("live", "2", "video quá dung lượng tối đa")],
                    Array.Empty<SpGanVideoKetQua>()));
            }
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return Task.FromResult(new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 2);
        Assert.True(kq.Started);

        Assert.NotNull(banLucNghiGiuaShop);
        Assert.Equal("Đang nghỉ", banLucNghiGiuaShop!.CacTienTrinh![0].TrangThai);
        Assert.Equal("Chờ shop kế", banLucNghiGiuaShop.CacTienTrinh[1].TrangThai);
        Assert.DoesNotContain("Giao lại", banLucNghiGiuaShop.CacTienTrinh[1].TrangThai);

        Assert.NotNull(banMoiNhat);
        Assert.Equal(TrangThaiShopTienDo.Loi, banMoiNhat!.Dong[0].TrangThai);
        Assert.Contains("gắn 1/2 SP", banMoiNhat.Dong[0].TomTat);
        Assert.Contains("video quá dung lượng tối đa", banMoiNhat.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.Xong, banMoiNhat.Dong[1].TrangThai);
    }

    [Fact]
    public async Task GanVideo_N3_Worker1LoiSpThuongKetThucSauWorker2Gap403_KhongGhiDeMat403VaWorker3KhongMoThemTab()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Jexus store", "jexus.store") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var items = Enumerable.Range(1, 6).Select(i => new SpCanGanVideo("live", i.ToString())).ToArray();
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));

        rig.Host.ChoGianCachVaoShopVideoChoTest = async (ts, ct) =>
        {
            if (ts == XemLaneHost.GianCachVaoShopGanVideo)
                await Task.Delay(50, ct);
        };

        var cacSlotDaMoShop = new List<int>();
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, _, _, khiDaGui, ct) =>
        {
            var duong = XemRig.DuongHoSoPhien(phien);
            var slot = duong.Contains("w3", StringComparison.OrdinalIgnoreCase) || duong.Contains("\\3\\", StringComparison.OrdinalIgnoreCase) || duong.Contains("/3/", StringComparison.OrdinalIgnoreCase)
                ? 3
                : duong.Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            lock (cacSlotDaMoShop) cacSlotDaMoShop.Add(slot);
            khiDaGui();
            if (slot == 2)
            {
                return new KetQuaGanVideoMotShop(
                    false, "lỗi gọi Shopee / app: HTTP 403 [lệnh: /api/v3/product/search_product_list]", "forbidden", false,
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
            }
            // Slot 1 kết thúc MUỘN hơn Slot 2 với lỗi SP thường ("other") — không được ghi đè mất "forbidden" và câu lỗi 403 của Slot 2!
            await Task.Delay(120, ct);
            return new KetQuaGanVideoMotShop(
                false, "video quá dung lượng tối đa", "other", false,
                [new SpGanVideoKetQua("live", "1")],
                [new SpGanVideoKetQua("live", "2", "video quá dung lượng tối đa")],
                Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 3);
        Assert.True(kq.Started);

        Assert.Equal("forbidden", rig.Host.LoaiLoiShopVideoChoTest("jexus.store"));
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, banCuoi!.Dong[0].TrangThai);
        Assert.Contains("HTTP 403", banCuoi.Dong[0].TomTat);
        lock (cacSlotDaMoShop)
        {
            Assert.DoesNotContain(3, cacSlotDaMoShop); // Slot 3 đang đợi ở cổng giãn cách thấy shop vừa bị 403 thì KHÔNG mở thêm tab shop
        }
    }

    [Fact]
    public async Task GanVideo_N2_ChuanBiThieu16Shop_TienTrinh1DocDu38Shop_CapNhatBangVaChayDu38Shop()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var baTamShop = Enumerable.Range(1, 38)
            .Select(i => new ShopListItem(i.ToString(), $"Shop {i}", $"shop.{i}"))
            .ToList();
        var muoiSauShop = baTamShop.Take(16).ToList();
        var khoaTick = baTamShop.Select(s => s.LoginName).ToArray();

        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(muoiSauShop, muoiSauShop, Array.Empty<SpCanGan>(), null, false, 0, DanhSachDayDu: false));
        rig.Host.DocLaiShopTienTrinh1ChoTest = () =>
            Task.FromResult<(IReadOnlyList<ShopListItem> Shops, bool DanhSachDayDu)>((baTamShop, true));

        var shopDaDem = new List<string>();
        var shopDaGan = new HashSet<string>(StringComparer.Ordinal);
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            lock (shopDaDem) shopDaDem.Add(shop.LoginName);
            return Task.FromResult(new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", shop.ShopId)], null, null, false));
        };
        rig.Host.ThanWorkerTienTrinh = (_, v, _, _) =>
        {
            lock (shopDaGan) shopDaGan.Add(v.SpConLai[0].KhoaShop);
            return Task.FromResult(KetCucViecTienTrinh.Xong);
        };

        TienDoVongTuDong? banMax = null;
        rig.Host.TienDoVongDoi += b =>
        {
            if (b.Dong.Count >= (banMax?.Dong.Count ?? 0)) banMax = b;
        };

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(
            id, ViecQuanLySp.Video, CancellationToken.None, null, soTienTrinh: 2, soSpMoiTienTrinh: null, chiChayKhoaShopVideo: khoaTick);

        Assert.True(daChay, cau);
        Assert.NotNull(banMax);
        Assert.Equal(38, banMax!.Dong.Count);
        Assert.Equal(baTamShop.Select(s => s.LoginName).ToArray(), shopDaDem.ToArray());
        Assert.Equal(38, shopDaGan.Count);
    }

    [Fact]
    public async Task GanVideo_N2_TheoVongKhongTick_Co5ShopDaXong_ChuanBiThieu16_TienTrinh1DocDu38_ChayDung33ShopConLai()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var baTamShop = Enumerable.Range(1, 38)
            .Select(i => new ShopListItem(i.ToString(), $"Shop {i}", $"shop.{i}"))
            .ToList();
        var muoiSauShop = baTamShop.Take(16).ToList();

        var kho = rig.Host.KhoVongChoTest;
        kho.BatDauVongMoi(id, ViecQuanLySp.Video, DateTime.UtcNow);
        for (var i = 1; i <= 5; i++)
            Assert.True(kho.GhiToiLuot(id, ViecQuanLySp.Video, $"shop.{i}", DateTime.UtcNow, $"Shop {i}", ok: true));

        // Chuẩn bị trả 16 shop trang 1 sau khi lọc vòng (còn 11 shop: #6..#16), DanhSachDayDu: false.
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(muoiSauShop.Skip(5).ToList(), muoiSauShop, Array.Empty<SpCanGan>(), null, false, 5, DanhSachDayDu: false));
        rig.Host.DocLaiShopTienTrinh1ChoTest = () =>
            Task.FromResult<(IReadOnlyList<ShopListItem> Shops, bool DanhSachDayDu)>((baTamShop, true));

        var shopDaDem = new List<string>();
        var shopDaGan = new HashSet<string>(StringComparer.Ordinal);
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            lock (shopDaDem) shopDaDem.Add(shop.LoginName);
            return Task.FromResult(new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", shop.ShopId)], null, null, false));
        };
        rig.Host.ThanWorkerTienTrinh = (_, v, _, _) =>
        {
            lock (shopDaGan) shopDaGan.Add(v.SpConLai[0].KhoaShop);
            return Task.FromResult(KetCucViecTienTrinh.Xong);
        };

        TienDoVongTuDong? banMax = null;
        rig.Host.TienDoVongDoi += b =>
        {
            if (b.Dong.Count >= (banMax?.Dong.Count ?? 0)) banMax = b;
        };

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(
            id, ViecQuanLySp.Video, CancellationToken.None, null, soTienTrinh: 2, soSpMoiTienTrinh: null, chiChayKhoaShopVideo: null);

        Assert.True(daChay, cau);
        Assert.NotNull(banMax);
        Assert.Equal(38, banMax!.Dong.Count);
        var kyVong33 = baTamShop.Skip(5).Select(s => s.LoginName).ToArray();
        Assert.Equal(kyVong33, shopDaDem.ToArray());
        Assert.Equal(33, shopDaGan.Count);
        Assert.Equal(kyVong33.OrderBy(x => x).ToArray(), shopDaGan.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task GanVideo_N2_Slot2LoiThuong_DongTrinhDuyetMoPhienMoiVaKhoaMoi_KhongTamNgat()
    {
        Assert.Equal(TimeSpan.FromSeconds(12), XemLaneHost.GianCachVaoShopGanVideo);
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true,
                [new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2"), new SpCanGanVideo("live", "3")],
                null, null, false));

        var khoaSlot2 = new List<string>();
        var dongTruocLan = new List<int>();
        var taoWorkerTruocLan = new List<int>();
        var phienSlot2 = new List<OrdersBridgeSession>();
        var lanSlot2 = 0;

        rig.Host.ThanGanVideoTrenPhien = async (phien, _, khoa, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                var lan = Interlocked.Increment(ref lanSlot2);
                lock (khoaSlot2)
                {
                    khoaSlot2.Add(khoa);
                    phienSlot2.Add(phien);
                    dongTruocLan.Add(rig.SoLanDongTrinhDuyetSach);
                    taoWorkerTruocLan.Add(rig.Host.SoLanTaoPhienWorker);
                }
                if (lan <= 2)
                {
                    var spLoi = (ids ?? Array.Empty<string>()).Select(s =>
                    {
                        var c = s.IndexOf(':');
                        return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s, "lỗi gắn giả lập");
                    }).ToList();
                    return new KetQuaGanVideoMotShop(false, "lỗi SP thường", "other", false,
                        Array.Empty<SpGanVideoKetQua>(), spLoi, Array.Empty<SpGanVideoKetQua>(), VePickerOk: true);
                }
            }
            await Task.Delay(25, ct);
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 2, soSpMoiTienTrinh: 1);
        Assert.True(kq.Started);
        Assert.False(rig.Host.SlotTamNgatChoTest(2));
        Assert.True(khoaSlot2.Count >= 2, $"cần ít nhất 2 lần giao cho slot 2, thực tế: {khoaSlot2.Count}");
        Assert.NotEqual(khoaSlot2[0], khoaSlot2[1]);
        Assert.False(ReferenceEquals(phienSlot2[0], phienSlot2[1]));
        Assert.True(dongTruocLan[1] > dongTruocLan[0], "lỗi lô thường phải đóng trình duyệt worker trước lần giao kế");
        Assert.True(taoWorkerTruocLan[1] > taoWorkerTruocLan[0], "lần giao kế phải tạo phiên worker mới");
        Assert.Contains(rig.HoSoDongTrinh, h => h.Contains("xem-viec", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GanVideo_N2_Slot1LoiThuong_ChiDongHoSoXem_MoLaiPhienMoiVaKhoaMoiKhopDemGanShopKe()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var khoaDem = new Dictionary<string, string?>(StringComparer.Ordinal);
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var kShop = OrdersBridgeSession.KhoaShop(shop);
            lock (khoaDem) khoaDem[kShop] = rig.Host.KhoaTienTrinh1ChoTest;
            var items = new[] { new SpCanGanVideo("live", kShop + "-1"), new SpCanGanVideo("live", kShop + "-2") };
            return Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));
        };

        var slot2DangChay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choSlot2Xong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot1DaLoi = 0;
        var soLanTaoXemTruocLoi = 0;
        List<string>? hoSoDongNgaySauSlot1Loi = null;
        string? khoaGanSlot1Shop2 = null;

        rig.Host.ThanGanVideoTrenPhien = async (phien, shop, khoa, ids, baoTienDo, khiDaGui, ct) =>
        {
            var kShop = OrdersBridgeSession.KhoaShop(shop);
            var laWorker = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase);
            khiDaGui();
            if (kShop == "shop.mot" && !laWorker && Interlocked.CompareExchange(ref slot1DaLoi, 1, 0) == 0)
            {
                soLanTaoXemTruocLoi = rig.Host.SoLanTaoPhienXem;
                await slot2DangChay.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                // Chụp danh sách hồ sơ đã đóng ngay khi slot 1 vừa đóng (trong lúc slot 2 vẫn đang chạy) để kiểm không đóng worker 2 đang chạy
                _ = Task.Run(async () =>
                {
                    for (var i = 0; i < 200; i++)
                    {
                        List<string> snap;
                        lock (rig.HoSoDongTrinh) snap = rig.HoSoDongTrinh.ToList();
                        if (snap.Count > 0)
                        {
                            hoSoDongNgaySauSlot1Loi = snap;
                            break;
                        }
                        await Task.Delay(10);
                    }
                    hoSoDongNgaySauSlot1Loi ??= rig.HoSoDongTrinh.ToList();
                    choSlot2Xong.TrySetResult();
                });
                var spLoi = (ids ?? Array.Empty<string>()).Select(s =>
                {
                    var c = s.IndexOf(':');
                    return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s, "lỗi slot 1");
                }).ToList();
                return new KetQuaGanVideoMotShop(false, "lỗi slot 1", "other", false,
                    Array.Empty<SpGanVideoKetQua>(), spLoi, Array.Empty<SpGanVideoKetQua>(), VePickerOk: true);
            }
            if (kShop == "shop.mot" && laWorker)
            {
                slot2DangChay.TrySetResult();
                await choSlot2Xong.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            }
            if (kShop == "shop.hai" && !laWorker)
            {
                khoaGanSlot1Shop2 = khoa;
            }
            await Task.Delay(40, ct);
            var daGan = (ids ?? Array.Empty<string>()).Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 2, soSpMoiTienTrinh: 1);
        Assert.True(kq.Started);
        Assert.NotNull(hoSoDongNgaySauSlot1Loi);
        Assert.Contains(hoSoDongNgaySauSlot1Loi!, h => !h.Contains("xem-viec", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(hoSoDongNgaySauSlot1Loi!, h => h.Contains("xem-viec", StringComparison.OrdinalIgnoreCase));
        Assert.True(rig.Host.SoLanTaoPhienXem > soLanTaoXemTruocLoi, "slot 1 phải mở phiên mới sau khi đóng vì lỗi");
        Assert.False(string.IsNullOrEmpty(khoaDem["shop.mot"]));
        Assert.False(string.IsNullOrEmpty(khoaDem["shop.hai"]));
        Assert.NotEqual(khoaDem["shop.mot"], khoaDem["shop.hai"]);
        Assert.NotNull(khoaGanSlot1Shop2);
        Assert.Equal(khoaDem["shop.hai"], khoaGanSlot1Shop2);
        Assert.Contains("xong 2/2 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GanVideo_N2_CaptchaVePickerFalse_KhongDongCuaSo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2")], null, null, false));
        var dongLucCaptcha = -1;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, _, _, khiDaGui, ct) =>
        {
            khiDaGui();
            await Task.Delay(25, ct);
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                dongLucCaptcha = rig.SoLanDongTrinhDuyetSach;
                return new KetQuaGanVideoMotShop(false, "captcha kèm không về picker", "captcha", true,
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(),
                    VePickerOk: false);
            }
            await Task.Delay(80, ct);
            return new KetQuaGanVideoMotShop(true, "xong", null, false,
                [new SpGanVideoKetQua("live", "1")], Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 2, soSpMoiTienTrinh: 1);
        Assert.True(kq.Started);
        Assert.Contains("captcha ở tiến trình 2", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.True(dongLucCaptcha >= 0);
        Assert.Equal(dongLucCaptcha, rig.SoLanDongTrinhDuyetSach);
    }

    [Fact]
    public async Task AutoUpload_N2_CaptchaVePickerFalse_KhongDongCuaSo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = new[]
        {
            new ShopListItem("1", "Shop 1", "shop.1"),
            new ShopListItem("2", "Shop 2", "shop.2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var dongLucCaptcha = -1;
        rig.Host.ThanMotShopTrenPhien = async (phien, shop, _, _, _, _, _, _, ct) =>
        {
            await Task.Delay(20, ct);
            var slot = XemRig.DuongHoSoPhien(phien).Contains("xem-viec\\2", StringComparison.OrdinalIgnoreCase)
                || XemRig.DuongHoSoPhien(phien).Contains("xem-viec/2", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (slot == 2)
            {
                dongLucCaptcha = rig.SoLanDongTrinhDuyetSach;
                return new KetQuaMotShopTrenPhien(
                    new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(shop), shop.ShopName, false, "captcha lúc upload", "captcha"),
                    "captcha", "captcha lúc upload", true, VePickerOk: false);
            }
            await Task.Delay(80, ct);
            return new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(shop), shop.ShopName, true, "ok"),
                null, null, false, true);
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());
        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, soTienTrinh: 2);
        Assert.True(kq.Started);
        Assert.Contains("captcha ở tiến trình 2", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.True(dongLucCaptcha >= 0);
        Assert.Equal(dongLucCaptcha, rig.SoLanDongTrinhDuyetSach);
    }

    [Fact]
    public async Task GanVideo_N1_LoiSpDauLo_XoayXuongCuoiDeThuSpChuaLamTruoc()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var items = Enumerable.Range(1, 5).Select(i => new SpCanGanVideo("live", i.ToString())).ToArray();
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));

        var cacLuotIds = new List<string[]>();
        rig.Host.ThanGanVideoTrenPhien = (_, _, _, ids, _, khiDaGui, _) =>
        {
            khiDaGui();
            var ds = (ids ?? Array.Empty<string>()).ToArray();
            lock (cacLuotIds) cacLuotIds.Add(ds);
            if (cacLuotIds.Count == 1)
            {
                return Task.FromResult(new KetQuaGanVideoMotShop(
                    false, "2 SP đầu lỗi", "other", false,
                    Array.Empty<SpGanVideoKetQua>(),
                    [new SpGanVideoKetQua("live", "1", "lỗi 1"), new SpGanVideoKetQua("live", "2", "lỗi 2")],
                    Array.Empty<SpGanVideoKetQua>(),
                    VePickerOk: true));
            }
            var daGan = ds.Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return Task.FromResult(new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 1, soSpMoiTienTrinh: 5);
        Assert.True(kq.Started);
        Assert.True(cacLuotIds.Count >= 2);
        Assert.Equal(["live:1", "live:2", "live:3", "live:4", "live:5"], cacLuotIds[0]);
        Assert.Equal(["live:3", "live:4", "live:5", "live:1", "live:2"], cacLuotIds[1]);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GanVideo_N1_LoCoTienTrien_HonBaLanGiaoVanHoanTat100()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var items = Enumerable.Range(1, 5).Select(i => new SpCanGanVideo("live", i.ToString())).ToArray();
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));

        var lan = 0;
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;
        rig.Host.ThanGanVideoTrenPhien = (_, _, _, ids, _, khiDaGui, _) =>
        {
            khiDaGui();
            Interlocked.Increment(ref lan);
            var ds = (ids ?? Array.Empty<string>()).ToList();
            var xong1 = ds[0];
            var c = xong1.IndexOf(':');
            var daGan = new[] { new SpGanVideoKetQua(c > 0 ? xong1[..c] : "live", c > 0 ? xong1[(c + 1)..] : xong1) };
            if (ds.Count == 1)
            {
                return Task.FromResult(new KetQuaGanVideoMotShop(true, "xong", null, false,
                    daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
            }
            var loi1 = ds[1];
            var c2 = loi1.IndexOf(':');
            var loiSp = new[] { new SpGanVideoKetQua(c2 > 0 ? loi1[..c2] : "live", c2 > 0 ? loi1[(c2 + 1)..] : loi1, "lỗi tạm") };
            return Task.FromResult(new KetQuaGanVideoMotShop(false, "còn SP lỗi", "other", false,
                daGan, loiSp, Array.Empty<SpGanVideoKetQua>(), VePickerOk: true));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 1, soSpMoiTienTrinh: 5);
        Assert.True(kq.Started);
        Assert.Equal(5, lan);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.Xong, banCuoi!.Dong[0].TrangThai);
        Assert.Contains("5/5", banCuoi.Dong[0].TomTat);
    }

    [Fact]
    public async Task GanVideo_N1_ChuaXacMinhVaBoQuaKhongPhaiDaCoVideo_XoayXuongCuoiLo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var items = Enumerable.Range(1, 6).Select(i => new SpCanGanVideo("live", i.ToString())).ToArray();
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, items, null, null, false));

        var cacLuotIds = new List<string[]>();
        rig.Host.ThanGanVideoTrenPhien = (_, _, _, ids, baoTienDo, khiDaGui, _) =>
        {
            khiDaGui();
            var ds = (ids ?? Array.Empty<string>()).ToArray();
            lock (cacLuotIds) cacLuotIds.Add(ds);
            if (cacLuotIds.Count == 1)
            {
                return Task.FromResult(new KetQuaGanVideoMotShop(
                    false, "trộn đã gắn / đã có video / bỏ qua khác / chưa xác minh", "other", false,
                    [new SpGanVideoKetQua("live", "1")],
                    Array.Empty<SpGanVideoKetQua>(),
                    [new SpGanVideoKetQua("live", "2", "đã có video"), new SpGanVideoKetQua("live", "3", "SKU trên Shopee lệch")],
                    ChuaXacMinh: [new SpGanVideoKetQua("live", "4", "chưa xác minh")],
                    VePickerOk: true));
            }
            var daGan = ds.Select(s =>
            {
                var c = s.IndexOf(':');
                return new SpGanVideoKetQua(c > 0 ? s[..c] : "live", c > 0 ? s[(c + 1)..] : s);
            }).ToList();
            return Task.FromResult(new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 1, soSpMoiTienTrinh: 6);
        Assert.True(kq.Started);
        Assert.True(cacLuotIds.Count >= 2);
        Assert.Equal(["live:1", "live:2", "live:3", "live:4", "live:5", "live:6"], cacLuotIds[0]);
        Assert.Equal(["live:5", "live:6", "live:3", "live:4"], cacLuotIds[1]);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AutoUpload_N2_KhongChepDuocHoSo_Shop1VePickerFalse_KhongTaoWorker_MoLaiTienTrinh1ChoShop2()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Host.HoSoXemConSongChoTest = _ => true;   // soChep == 0 → giảm còn 1 tiến trình trên hồ sơ xem
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = new[]
        {
            new ShopListItem("1", "Shop 1", "shop.1"),
            new ShopListItem("2", "Shop 2", "shop.2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var soLanTaoXemTruocShop2 = 0;
        OrdersBridgeSession? phienShop1 = null;
        OrdersBridgeSession? phienShop2 = null;
        var cacDuongHoSo = new List<string>();
        rig.Host.ThanMotShopTrenPhien = (phien, shop, _, _, _, _, _, _, _) =>
        {
            var kShop = OrdersBridgeSession.KhoaShop(shop);
            lock (cacDuongHoSo) cacDuongHoSo.Add(XemRig.DuongHoSoPhien(phien));
            if (kShop == "shop.1")
            {
                phienShop1 = phien;
                soLanTaoXemTruocShop2 = rig.Host.SoLanTaoPhienXem;
                return Task.FromResult(new KetQuaMotShopTrenPhien(
                    new KetQuaQuanLySpMotShop(kShop, shop.ShopName, true, "ok"),
                    null, null, false, VePickerOk: false));
            }
            phienShop2 = phien;
            return Task.FromResult(new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(kShop, shop.ShopName, true, "ok"),
                null, null, false, VePickerOk: true));
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());

        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, soTienTrinh: 2);
        Assert.True(kq.Started);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.All(cacDuongHoSo, p => Assert.DoesNotContain("xem-viec", p, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(phienShop1);
        Assert.NotNull(phienShop2);
        Assert.False(ReferenceEquals(phienShop1, phienShop2));
        Assert.True(rig.Host.SoLanTaoPhienXem > soLanTaoXemTruocShop2, "shop 2 phải mở lại Tiến trình 1 mới trên hồ sơ xem");
        Assert.Contains("2/2 shop", kq.Message ?? "");
    }

    [Fact]
    public async Task GanVideo_N3_BoDemPreplanned_CatDungLatCatVaGiaoLai()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var spDem = Enumerable.Range(1, 3)
            .Select(i => new SpCanGanVideo("live", (100 + i).ToString(), $"SKU-{i}", $"SP {i}", 9000 + i, 2048 + i, 10.5))
            .ToList();
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, spDem, null, null, false,
                ShopIdNumeric: 888, ShopName: "Shop Một", TongSpDangBan: 10, SoBoQua: 7));

        var nhanLo = new List<(int Slot, KeHoachGanVideoPreplanned? Plan)>();
        BoDemGanVideoShop? boDemChup = null;
        var lanLoi = 0;
        rig.Host.KhiChuanBiLoPreplannedChoTest = (slot, _, plan) =>
        {
            boDemChup ??= rig.Host.BoDemGanVideoHienTaiChoTest;
            lock (nhanLo) nhanLo.Add((slot, plan));
        };
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            var ds = (ids ?? Array.Empty<string>()).ToList();
            if (ds.Contains("live:102") && Interlocked.CompareExchange(ref lanLoi, 1, 0) == 0)
            {
                return new KetQuaGanVideoMotShop(false, "lỗi tạm", "other", false,
                    Array.Empty<SpGanVideoKetQua>(),
                    new[] { new SpGanVideoKetQua("live", "102", "timeout") },
                    Array.Empty<SpGanVideoKetQua>(), VePickerOk: true);
            }
            await Task.Delay(30, ct);
            var xong = ds.Select(s => new SpGanVideoKetQua("live", s[(s.IndexOf(':') + 1)..])).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, xong, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 3, soSpMoiTienTrinh: 1);
        Assert.True(kq.Started);
        Assert.NotNull(boDemChup);
        Assert.Equal(10, boDemChup!.TongSpDangBan);
        Assert.Equal(7, boDemChup!.SoBoQua);
        Assert.Equal(888, boDemChup!.ShopIdNumeric);
        Assert.Null(rig.Host.BoDemGanVideoHienTaiChoTest);
        lock (nhanLo)
        {
            Assert.True(nhanLo.Count >= 4, $"cần ít nhất 4 lần cắt lô (3 gốc + 1 giao lại), thực tế: {nhanLo.Count}");
            Assert.All(nhanLo, x =>
            {
                Assert.NotNull(x.Plan);
                Assert.Equal(888, x.Plan!.ShopId);
                Assert.All(x.Plan.Items, it => Assert.True(it.CoDuLieuPreplanned));
            });
            Assert.True(nhanLo.Count(x => x.Plan!.Items.Any(i => i.ProductId == "102")) >= 2);
        }
        Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GanVideo_N3_TienTrinh1LoiLienTiep_TamNgatSlot1_Slot2Va3LamNotVaDemShop2()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            var sl = k == "shop.mot" ? 6 : 3;
            return Task.FromResult(new KetQuaDemSpGanVideo(true,
                Enumerable.Range(1, sl).Select(j => new SpCanGanVideo("live", $"{k}-{j}")).ToList(),
                null, null, false));
        };

        var lanSlot1 = 0;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            var laWorker = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase);
            if (!laWorker)
            {
                Interlocked.Increment(ref lanSlot1);
                throw new InvalidOperationException("trình duyệt slot 1 sập");
            }
            await Task.Delay(60, ct);
            var xong = (ids ?? Array.Empty<string>())
                .Select(s => new SpGanVideoKetQua("live", s[(s.IndexOf(':') + 1)..])).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, xong, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 3, soSpMoiTienTrinh: 1);
        Assert.True(kq.Started);
        Assert.True(rig.Host.SlotTamNgatChoTest(1), "slot 1 lỗi liên tiếp khi còn slot 2 & 3 phải bị tạm ngắt");
        Assert.Contains("xong 2/2 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Chuyển sang tiến trình 2 để đếm shop 2/2", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GanVideo_N2_GiuBraveKhoeKhiLoiDuLieuSpLe_VaGiaiPhongKhiLoiPhien()
    {
        // Phần A: 4 SP, N = 2, K = 2 -> mỗi tiến trình nhận đúng lô 2 SP.
        // Lô 2 SP gắn xong 1 SP (nTru = 1), 1 SP lỗi dữ liệu, VePickerOk = true -> KHÔNG đóng trình duyệt.
        using (var rig = new XemRig())
        {
            var id = rig.ThemTaiKhoan("a@mail.com");
            rig.Chon(id);
            TaoHoSoXemGia(rig, id);
            var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
            rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
                Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
            rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
                Task.FromResult(new KetQuaDemSpGanVideo(true,
                    [new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2"), new SpCanGanVideo("live", "3"), new SpCanGanVideo("live", "4")],
                    null, null, false));
            var daLoi1 = 0;
            rig.Host.ThanGanVideoTrenPhien = async (_, _, _, ids, _, khiDaGui, ct) =>
            {
                khiDaGui();
                await Task.Delay(20, ct);
                var ds = (ids ?? Array.Empty<string>()).ToList();
                if (ds.Count == 2 && Interlocked.CompareExchange(ref daLoi1, 1, 0) == 0)
                {
                    var dau = ds[0][(ds[0].IndexOf(':') + 1)..];
                    var hai = ds[1][(ds[1].IndexOf(':') + 1)..];
                    return new KetQuaGanVideoMotShop(false, "video quá dung lượng", "other", false,
                        [new SpGanVideoKetQua("live", dau)],
                        [new SpGanVideoKetQua("live", hai, "video quá dung lượng")],
                        Array.Empty<SpGanVideoKetQua>(), VePickerOk: true);
                }
                return new KetQuaGanVideoMotShop(true, "xong", null, false,
                    ds.Select(s => new SpGanVideoKetQua("live", s[(s.IndexOf(':') + 1)..])).ToList(),
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), VePickerOk: true);
            };
            var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 2, soSpMoiTienTrinh: 2);
            Assert.True(kq.Started);
            Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("giải phóng triệt để", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("gặp lỗi giữa chừng — đóng trình duyệt cũ", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        }

        // Phần B: Lô VePickerOk = false -> đóng sạch trình duyệt cũ trước khi mở phiên mới với khoá mới.
        using (var rig = new XemRig())
        {
            var id = rig.ThemTaiKhoan("b@mail.com");
            rig.Chon(id);
            TaoHoSoXemGia(rig, id);
            var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
            rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
                Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
            rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
                Task.FromResult(new KetQuaDemSpGanVideo(true,
                    [new SpCanGanVideo("live", "1"), new SpCanGanVideo("live", "2")],
                    null, null, false));
            var khoaLan = new List<string>();
            var dongTruoc = new List<int>();
            var lan = 0;
            rig.Host.ThanGanVideoTrenPhien = async (_, _, khoa, ids, _, khiDaGui, ct) =>
            {
                khiDaGui();
                var cur = Interlocked.Increment(ref lan);
                lock (khoaLan)
                {
                    khoaLan.Add(khoa);
                    dongTruoc.Add(rig.SoLanDongTrinhDuyetSach);
                }
                if (cur == 1)
                {
                    return new KetQuaGanVideoMotShop(false, "mất picker", "other", false,
                        Array.Empty<SpGanVideoKetQua>(),
                        [new SpGanVideoKetQua("live", "1", "mất picker")],
                        Array.Empty<SpGanVideoKetQua>(), VePickerOk: false);
                }
                await Task.Delay(20, ct);
                return new KetQuaGanVideoMotShop(true, "xong", null, false,
                    (ids ?? Array.Empty<string>()).Select(s => new SpGanVideoKetQua("live", s[(s.IndexOf(':') + 1)..])).ToList(),
                    Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>(), VePickerOk: true);
            };
            var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 1, soSpMoiTienTrinh: 2);
            Assert.True(kq.Started);
            Assert.True(lan >= 2);
            Assert.True(dongTruoc[1] > dongTruoc[0], "VePickerOk = false phải đóng trình duyệt cũ trước lần giao kế");
            Assert.NotEqual(khoaLan[0], khoaLan[1]);
        }
    }

    [Fact]
    public async Task ChoBraveThoatAsync_WorkerKhongKiemCuaSoXem_ThoatNgayKhongCho5s()
    {
        using var rig = new XemRig();
        var hoSoWorker = Path.Combine(Path.GetTempPath(), "xem-worker-test-" + Guid.NewGuid().ToString("N"));
        rig.Host.HoSoXemConSongChoTest = _ => false;
        // Giả lập Slot 1 đang mở qua _xemDangMo? Dùng kiểm chứng trực tiếp cờ kiemCuaSoXem:
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ok = await rig.Host.ChoBraveThoatAsync(CancellationToken.None, hoSoWorker, cuaSo: null, kiemCuaSoXem: false);
        sw.Stop();
        Assert.True(ok);
        Assert.Equal(0, rig.Host.SoLanHoiBraveConSongChoTest);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void BoDemGanVideo_KhuTrungVaTuChoiShopIdVuotMaxSafeJsInt()
    {
        var shop = new ShopListItem("1", "Shop Một", "shop.mot");
        var sp = new[]
        {
            new SpCanGanVideo("live", "101", "SKU-1", "SP 1", 9001, 2048, 10),
            new SpCanGanVideo("live", "102", "SKU-2", "SP 2", 9002, 2048, 10),
        };
        var bd = BoDemGanVideoShop.TuKetQuaDem(shop, "shop.mot",
            new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 888, ShopName: "Shop Một"));
        var lo = bd.LayKeHoachLo(["live:101", "live:101", "live:102"]);
        Assert.NotNull(lo);
        Assert.Equal(["101", "102"], lo!.Items.Select(x => x.ProductId).ToArray());

        var bdTran = BoDemGanVideoShop.TuKetQuaDem(shop, "shop.mot",
            new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: SpCanGanVideo.MaxSafeJsInt + 1, ShopName: "Shop Một"));
        Assert.Null(bdTran.LayKeHoachLo(["live:101"]));
    }

    [Fact]
    public async Task Slot1TamNgat_NghiGiuaShopVaDemBangSlot2_GiuNguyenTrangThaiTamNgat()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "shop.mot"),
            new ShopListItem("2", "Shop Hai", "shop.hai"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (shop, _, _, _) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            var sl = k == "shop.mot" ? 6 : 2;
            return Task.FromResult(new KetQuaDemSpGanVideo(true,
                Enumerable.Range(1, sl).Select(j => new SpCanGanVideo("live", $"{k}-{j}")).ToList(),
                null, null, false));
        };

        TienDoVongTuDong? snapKhiNghi = null;
        TienDoVongTuDong? snapKhiDem2 = null;
        TienDoVongTuDong? moiNhat = null;
        rig.Host.TienDoVongDoi += b =>
        {
            moiNhat = b;
            if (b.CacTienTrinh is { } ds1 && ds1.Any(s => s.Slot == 2 && s.TrangThai == "Đang nghỉ"))
                snapKhiNghi = b;
            if (b.CacTienTrinh is { } ds2 && ds2.Any(s => s.Slot == 2 && s.TrangThai == "Đang đếm SP"))
                snapKhiDem2 = b;
        };
        rig.Host.NghiGiuaShopTienTrinhChoTest = _ => Task.CompletedTask;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, _, khiDaGui, ct) =>
        {
            khiDaGui();
            var laWorker = XemRig.DuongHoSoPhien(phien).Contains("xem-viec", StringComparison.OrdinalIgnoreCase);
            if (!laWorker) throw new InvalidOperationException("slot 1 sập");
            await Task.Delay(50, ct);
            return new KetQuaGanVideoMotShop(true, "xong", null, false,
                (ids ?? Array.Empty<string>()).Select(s => new SpGanVideoKetQua("live", s[(s.IndexOf(':') + 1)..])).ToList(),
                Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 3, soSpMoiTienTrinh: 1);
        Assert.True(kq.Started);
        Assert.NotNull(snapKhiNghi?.CacTienTrinh);
        Assert.Equal("Tạm ngắt", snapKhiNghi!.CacTienTrinh!.First(s => s.Slot == 1).TrangThai);
        Assert.Equal("Đang nghỉ", snapKhiNghi.CacTienTrinh!.First(s => s.Slot == 2).TrangThai);
        Assert.Contains("tiến trình 2", snapKhiNghi.CacTienTrinh!.First(s => s.Slot == 3).ChiTiet);
        Assert.NotNull(snapKhiDem2?.CacTienTrinh);
        Assert.Equal("Tạm ngắt", snapKhiDem2!.CacTienTrinh!.First(s => s.Slot == 1).TrangThai);
        Assert.Equal("Đang đếm SP", snapKhiDem2.CacTienTrinh!.First(s => s.Slot == 2).TrangThai);
        Assert.Contains("tiến trình 2", snapKhiDem2.CacTienTrinh!.First(s => s.Slot == 3).ChiTiet);
        _ = moiNhat;
    }

    [Fact]
    public async Task GanVideo_N3_K50_Shop36Sp_ChiaDeu12SpChoCa3TienTrinh_KhongConSlotChoDem()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Baby.Sneakers", "baby.sneakers") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        var spDem = Enumerable.Range(1, 36)
            .Select(i => new SpCanGanVideo("live", (1000 + i).ToString(), $"SKU-{i}", $"SP {i}", 9000 + i, 2048 + i, 10))
            .ToList();
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, spDem, null, null, false,
                ShopIdNumeric: 777, ShopName: "Baby.Sneakers", TongSpDangBan: 480, SoBoQua: 444));

        var demTheoSlot = new Dictionary<int, int>();
        var slotDaVao = new HashSet<int>();
        var ca3DangGan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TienDoVongTuDong? moiNhat = null;
        TienDoVongTuDong? chupKhiCa3Gan = null;
        rig.Host.TienDoVongDoi += b => moiNhat = b;
        rig.Host.KhiChuanBiLoPreplannedChoTest = (slot, _, plan) =>
        {
            Assert.NotNull(plan);
            lock (demTheoSlot) demTheoSlot[slot] = plan!.Items.Count;
        };
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, baoTienDo, khiDaGui, ct) =>
        {
            khiDaGui();
            var duong = XemRig.DuongHoSoPhien(phien);
            var slot = duong.Contains(Path.Combine("xem-viec", "2"), StringComparison.OrdinalIgnoreCase) ? 2
                : duong.Contains(Path.Combine("xem-viec", "3"), StringComparison.OrdinalIgnoreCase) ? 3
                : 1;
            baoTienDo(new TienDoQuanLySp(1, 1, "Baby.Sneakers", "Đang gắn video SP 1/12…"));
            var du3 = false;
            lock (slotDaVao)
            {
                slotDaVao.Add(slot);
                du3 = slotDaVao.Count == 3;
            }
            if (du3)
            {
                chupKhiCa3Gan = moiNhat;
                ca3DangGan.TrySetResult();
            }
            await ca3DangGan.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            var ds = (ids ?? Array.Empty<string>())
                .Select(s => new SpGanVideoKetQua("live", s[(s.IndexOf(':') + 1)..]))
                .ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, ds, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 3, soSpMoiTienTrinh: 50);
        Assert.True(kq.Started);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("chia 36 SP thành 3 phần (12+12+12 SP) cho 3 tiến trình", rig.NhatCua("a@mail.com"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, demTheoSlot.Count);
        Assert.Equal(12, demTheoSlot[1]);
        Assert.Equal(12, demTheoSlot[2]);
        Assert.Equal(12, demTheoSlot[3]);
        Assert.NotNull(chupKhiCa3Gan?.CacTienTrinh);
        Assert.Equal(3, chupKhiCa3Gan!.CacTienTrinh!.Count);
        Assert.All(chupKhiCa3Gan.CacTienTrinh!, s =>
        {
            Assert.NotEqual("Chờ đếm SP", s.TrangThai);
            Assert.NotEqual("Đã đếm xong", s.TrangThai);
        });
    }

    [Fact]
    public async Task GanVideo_N3_K50_Shop1Sp_Slot1NhanViec_Slot2Va3ChoShopKe()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = new[] { new ShopListItem("1", "Shop Một", "shop.mot") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemSpMotShopTienTrinh = (_, _, _, _) =>
            Task.FromResult(new KetQuaDemSpGanVideo(true, [new SpCanGanVideo("live", "1")], null, null, false));

        TienDoVongTuDong? chupKhiGan = null;
        TienDoVongTuDong? moiNhat = null;
        var slotNhan = new List<int>();
        rig.Host.TienDoVongDoi += b => moiNhat = b;
        rig.Host.ThanGanVideoTrenPhien = async (phien, _, _, ids, baoTienDo, khiDaGui, ct) =>
        {
            khiDaGui();
            var duong = XemRig.DuongHoSoPhien(phien);
            var slot = duong.Contains("xem-viec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            lock (slotNhan) slotNhan.Add(slot);
            baoTienDo(new TienDoQuanLySp(1, 1, "Shop Một", "Đang gắn 1 SP…"));
            await Task.Delay(30, ct);
            chupKhiGan = moiNhat;
            return new KetQuaGanVideoMotShop(true, "xong", null, false,
                (ids ?? Array.Empty<string>()).Select(s => new SpGanVideoKetQua("live", s[(s.IndexOf(':') + 1)..])).ToList(),
                Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(id, null, default, soTienTrinh: 3, soSpMoiTienTrinh: 50);
        Assert.True(kq.Started);
        Assert.Equal([1], slotNhan);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.NotNull(chupKhiGan?.CacTienTrinh);
        Assert.Equal("Chờ shop kế", chupKhiGan!.CacTienTrinh!.First(s => s.Slot == 2).TrangThai);
        Assert.Equal("Chờ shop kế", chupKhiGan.CacTienTrinh!.First(s => s.Slot == 3).TrangThai);
    }

    [Fact]
    public void HangDoiTienTrinh_ThemViecMoi_BoQuaTrungDaXongDangGiao()
    {
        var v1 = new ViecHangDoi("shop-1", "shop.1");
        var v2 = new ViecHangDoi("shop-2", "shop.2");
        var hang = new HangDoiTienTrinh([v1]);

        Assert.False(hang.ThemViecMoi(new ViecHangDoi("shop-1", "shop.1")));
        Assert.True(hang.ThemViecMoi(v2));
        Assert.False(hang.ThemViecMoi(new ViecHangDoi("shop-2", "shop.2")));

        var dang = hang.ThuLay(1, 1)!;
        Assert.Equal("shop-1", dang.Id);
        Assert.False(hang.ThemViecMoi(new ViecHangDoi("shop-1", "shop.1")));

        hang.BaoXong(dang);
        Assert.False(hang.ThemViecMoi(new ViecHangDoi("shop-1", "shop.1")));
        Assert.Equal(1, hang.SoViecConLai);
    }

    [Fact]
    public async Task AutoUpload_N2_Gap403Le_KhongBoSotShopSau_KhongDemNham_ThuLaiCuoiLuot()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = Enumerable.Range(1, 4)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var cho = new List<TimeSpan>();
        var tin = new List<string>();
        var lanGoi = new Dictionary<string, int>(StringComparer.Ordinal);
        rig.Host.NghiGiuaShopTienTrinhChoTest = _ => Task.CompletedTask;
        rig.Host.ChoNguoiTienTrinhChoTest = (ts, _) =>
        {
            lock (cho) cho.Add(ts);
            return Task.CompletedTask;
        };
        rig.Host.ThanMotShopTrenPhien = (_, shop, _, _, _, _, _, _, _) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            int lan;
            lock (lanGoi)
            {
                lanGoi[k] = lanGoi.GetValueOrDefault(k) + 1;
                lan = lanGoi[k];
            }
            if (k == "shop.1" && lan == 1)
            {
                return Task.FromResult(new KetQuaMotShopTrenPhien(
                    new KetQuaQuanLySpMotShop(k, shop.ShopName, false, "HTTP 403", "forbidden"),
                    "forbidden", null, false, VePickerOk: true));
            }
            return Task.FromResult(new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(k, shop.ShopName, true, "Đã upload xong"),
                null, null, false, VePickerOk: true));
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());
        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(
            plan,
            p => { lock (tin) tin.Add(p); },
            default,
            soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.Contains("4/4 shop", kq.Message ?? "");
        Assert.DoesNotContain("lỗi", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal([TimeSpan.FromMinutes(3)], cho);
        Assert.Equal(2, lanGoi["shop.1"]);
        Assert.Equal(1, lanGoi["shop.2"]);
        Assert.Equal(1, lanGoi["shop.3"]);
        Assert.Equal(1, lanGoi["shop.4"]);
        Assert.Contains(tin, t => AutoUploadTienDoTin.Doc(t, out var dang, out var ok, out _, out var login, out _, out var tom)
            && !dang && !ok && login == "shop.1" && tom.Contains("403"));
        Assert.Contains(tin, t => AutoUploadTienDoTin.Doc(t, out var dang, out var ok, out _, out var login, out _, out var tom)
            && !dang && ok && login == "shop.1" && tom.StartsWith("thử lại: ", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(tin, t => t.Contains("xong 4/4 shop", StringComparison.Ordinal) && t.Contains("Shop 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AutoUpload_N2_Gap429Le_KhongBoSotShopSau_KhongDemNham_ThuLaiCuoiLuot()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = Enumerable.Range(1, 3)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var cho = new List<TimeSpan>();
        var tin = new List<string>();
        var lanGoi = new Dictionary<string, int>(StringComparer.Ordinal);
        rig.Host.NghiGiuaShopTienTrinhChoTest = _ => Task.CompletedTask;
        rig.Host.ChoNguoiTienTrinhChoTest = (ts, _) =>
        {
            lock (cho) cho.Add(ts);
            return Task.CompletedTask;
        };
        rig.Host.ThanMotShopTrenPhien = (_, shop, _, _, _, _, _, _, _) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            int lan;
            lock (lanGoi)
            {
                lanGoi[k] = lanGoi.GetValueOrDefault(k) + 1;
                lan = lanGoi[k];
            }
            if (k == "shop.1" && lan == 1)
            {
                return Task.FromResult(new KetQuaMotShopTrenPhien(
                    new KetQuaQuanLySpMotShop(k, shop.ShopName, false, "HTTP 429", "rate-limit"),
                    "rate-limit", null, false, VePickerOk: true));
            }
            return Task.FromResult(new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(k, shop.ShopName, true, "Đã upload xong"),
                null, null, false, VePickerOk: true));
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());
        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(
            plan,
            p => { lock (tin) tin.Add(p); },
            default,
            soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.Contains("3/3 shop", kq.Message ?? "");
        Assert.Equal([TimeSpan.FromMinutes(3)], cho);
        Assert.Equal(2, lanGoi["shop.1"]);
        Assert.Equal(1, lanGoi["shop.2"]);
        Assert.Equal(1, lanGoi["shop.3"]);
        Assert.Contains(tin, t => AutoUploadTienDoTin.Doc(t, out var dang, out var ok, out _, out var login, out _, out var tom)
            && !dang && ok && login == "shop.1" && tom.StartsWith("thử lại: ", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AutoUpload_N2_HaiShop429LienTiep_ChoNguoi10PhutRoiThuLai()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = Enumerable.Range(1, 2)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var shop1DaTra = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cho = new List<TimeSpan>();
        var lanGoi = new Dictionary<string, int>(StringComparer.Ordinal);
        rig.Host.NghiGiuaShopTienTrinhChoTest = _ => Task.CompletedTask;
        rig.Host.ChoNguoiTienTrinhChoTest = (ts, _) =>
        {
            lock (cho) cho.Add(ts);
            return Task.CompletedTask;
        };
        rig.Host.ThanMotShopTrenPhien = async (_, shop, _, _, _, _, _, _, ct) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            int lan;
            lock (lanGoi)
            {
                lanGoi[k] = lanGoi.GetValueOrDefault(k) + 1;
                lan = lanGoi[k];
            }
            if (k == "shop.1" && lan == 1)
            {
                _ = Task.Run(async () => { await Task.Delay(50, ct); shop1DaTra.TrySetResult(); }, ct);
                return new KetQuaMotShopTrenPhien(
                    new KetQuaQuanLySpMotShop(k, shop.ShopName, false, "HTTP 429", "rate-limit"),
                    "rate-limit", null, false, VePickerOk: true);
            }
            if (k == "shop.2" && lan == 1)
            {
                await shop1DaTra.Task.WaitAsync(ct);
                return new KetQuaMotShopTrenPhien(
                    new KetQuaQuanLySpMotShop(k, shop.ShopName, false, "HTTP 429", "rate-limit"),
                    "rate-limit", null, false, VePickerOk: true);
            }
            return new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(k, shop.ShopName, true, "Đã upload xong"),
                null, null, false, VePickerOk: true);
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());
        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.Contains(OrdersBridgeSession.ChoSauRateLimit, cho);
        Assert.Contains(TimeSpan.FromMinutes(3), cho);
        Assert.Equal(2, lanGoi["shop.1"]);
        Assert.Equal(2, lanGoi["shop.2"]);
        Assert.Contains("2/2 shop", kq.Message ?? "");
    }

    [Fact]
    public async Task AutoUpload_N2_BaShop429LienTiep_DungSomCaLuot()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = Enumerable.Range(1, 4)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var shop1Xong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shop2Xong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cho = new List<TimeSpan>();
        var lanGoi = new Dictionary<string, int>(StringComparer.Ordinal);
        var shop2Lan = 0;
        rig.Host.NghiGiuaShopTienTrinhChoTest = async ct =>
        {
            if (Volatile.Read(ref shop2Lan) == 0)
            {
                shop1Xong.TrySetResult();
                return;
            }
            if (Volatile.Read(ref shop2Lan) >= 2)
            {
                shop2Xong.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        };
        rig.Host.ChoNguoiTienTrinhChoTest = (ts, _) =>
        {
            lock (cho) cho.Add(ts);
            return Task.CompletedTask;
        };
        rig.Host.ThanMotShopTrenPhien = async (_, shop, _, _, _, _, _, _, ct) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            int lan;
            lock (lanGoi)
            {
                lanGoi[k] = lanGoi.GetValueOrDefault(k) + 1;
                lan = lanGoi[k];
            }
            if (k == "shop.2")
            {
                await shop1Xong.Task.WaitAsync(ct);
                Volatile.Write(ref shop2Lan, lan);
            }
            else if (k == "shop.3")
            {
                await shop2Xong.Task.WaitAsync(ct);
            }
            return new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(k, shop.ShopName, false, "HTTP 429", "rate-limit"),
                "rate-limit", null, false, VePickerOk: true);
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());
        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.Contains("Shopee giới hạn tần suất (429)", kq.Message ?? "");
        Assert.Contains(OrdersBridgeSession.ChoSauRateLimit, cho);
        Assert.False(lanGoi.ContainsKey("shop.4"));
    }

    [Fact]
    public async Task AutoUpload_N2_DanhSachDayDuFalse_DocBuDuShopTrangSau()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shop1 = new ShopListItem("1", "Shop 1", "shop.1");
        var shop2 = new ShopListItem("2", "Shop 2", "shop.2");
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua([shop1], [shop1], Array.Empty<SpCanGan>(), null, false, 0, DanhSachDayDu: false));
        rig.Host.DocLaiShopTienTrinh1ChoTest = () =>
            Task.FromResult<(IReadOnlyList<ShopListItem>, bool)>(([shop1, shop2], true));

        var daChay = new HashSet<string>(StringComparer.Ordinal);
        rig.Host.NghiGiuaShopTienTrinhChoTest = _ => Task.CompletedTask;
        rig.Host.ThanMotShopTrenPhien = (_, shop, _, _, _, _, _, _, _) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            lock (daChay) daChay.Add(k);
            return Task.FromResult(new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(k, shop.ShopName, true, "Đã upload xong"),
                null, null, false, VePickerOk: true));
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            [
                new AutoUploadShopTarget("f1", "Shop 1", "shop.1", null, null, null, null),
                new AutoUploadShopTarget("f2", "Shop 2", "shop.2", null, null, null, null),
            ]);
        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.Contains("shop.1", daChay);
        Assert.Contains("shop.2", daChay);
        Assert.Contains("2/2 shop", kq.Message ?? "");
    }

    [Fact]
    public async Task DongBo_N2_BaShop429LienTiep_DungSom_ShopGayDungKhongBiDanhDauDaXongTrongVong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shops = Enumerable.Range(1, 4)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var shop1Xong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shop2Xong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shop2Lan = 0;
        rig.Host.NghiGiuaShopTienTrinhChoTest = async ct =>
        {
            if (Volatile.Read(ref shop2Lan) == 0)
            {
                shop1Xong.TrySetResult();
                return;
            }
            if (Volatile.Read(ref shop2Lan) >= 2)
            {
                shop2Xong.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        };
        rig.Host.ChoNguoiTienTrinhChoTest = (_, _) => Task.CompletedTask;
        rig.Host.ThanMotShopTrenPhien = async (_, shop, _, _, _, _, _, _, ct) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            if (k == "shop.2")
            {
                await shop1Xong.Task.WaitAsync(ct);
                Interlocked.Increment(ref shop2Lan);
            }
            else if (k == "shop.3")
            {
                await shop2Xong.Task.WaitAsync(ct);
            }
            return new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(k, shop.ShopName, false, "HTTP 429", "rate-limit"),
                "rate-limit", null, false, VePickerOk: true);
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Sync, null, default, soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.Contains("Shopee giới hạn tần suất (429)", kq.Message ?? "");
        var vong = rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.DongBo);
        Assert.NotNull(vong);
        Assert.DoesNotContain("shop.3", vong!.DaXong);
    }

    [Fact]
    public async Task DongBo_N2_VongDangDo_DocBuPickerDayDuGiuaLuot_KhongXoaVongCuKhongChayLaiShopDaXong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var shop0 = new ShopListItem("0", "Shop 0", "shop.0");
        var shop1 = new ShopListItem("1", "Shop 1", "shop.1");
        var shop2 = new ShopListItem("2", "Shop 2", "shop.2");
        var shop3 = new ShopListItem("3", "Shop 3", "shop.3");

        // Vòng dở trước đó đã xong shop.0
        VongTuDong.GhiKetQuaShop(rig.Host.KhoVongChoTest, id, ViecQuanLySp.DongBo,
            new KetQuaQuanLySpMotShop("shop.0", "Shop 0", true, "xong"), DateTime.UtcNow);
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua([shop1, shop2], [shop0, shop1, shop2], Array.Empty<SpCanGan>(), null, false, 1, DanhSachDayDu: false));

        var lanGoi = new Dictionary<string, int>(StringComparer.Ordinal);
        rig.Host.NghiGiuaShopTienTrinhChoTest = _ => Task.CompletedTask;
        rig.Host.ThanMotShopTrenPhien = async (_, shop, _, _, _, _, _, _, ct) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            lock (lanGoi) lanGoi[k] = lanGoi.GetValueOrDefault(k) + 1;
            if (k == "shop.2")
            {
                await XemRig.ChoAsync(() =>
                    rig.Host.KhoVongChoTest.Doc(id, ViecQuanLySp.DongBo)?.DaXong.Contains("shop.1") == true);
                ct.ThrowIfCancellationRequested();
                // Đọc bù đầy đủ giữa lượt khi shop.0 và shop.1 đã ở trong KhoVong.DaXong:
                // phải giữ nguyên vòng cũ (không gọi BatDauVongMoi), không chạy lại shop.0/shop.1, và nạp thêm shop.3.
                rig.Host.GopShopBoSungDangChayChoTest([shop0, shop1, shop2, shop3], dayDuMoi: true);
            }
            return new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(k, shop.ShopName, true, "xong"),
                null, null, false, VePickerOk: true);
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoAsync(id, AutoJob.Sync, null, default, soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.False(lanGoi.ContainsKey("shop.0"));
        Assert.Equal(1, lanGoi["shop.1"]);
        Assert.Equal(1, lanGoi["shop.2"]);
        Assert.Equal(1, lanGoi["shop.3"]);
    }

    [Fact]
    public async Task AutoUpload_N2_HaiWorkerCungGap429SongSong_DungChungMotDotChoNguoi_KhongDotHaiLanSoLanCho()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = Enumerable.Range(1, 3)
            .Select(i => new ShopListItem(i.ToString(), "Shop " + i, "shop." + i))
            .ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var shop1Xong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ca2VaoCongCho = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var soCho10Phut = 0;
        var lanGoi = new Dictionary<string, int>(StringComparer.Ordinal);
        rig.Host.NghiGiuaShopTienTrinhChoTest = _ =>
        {
            shop1Xong.TrySetResult();
            return Task.CompletedTask;
        };
        rig.Host.ChoNguoiTienTrinhChoTest = async (ts, ct) =>
        {
            if (ts == OrdersBridgeSession.ChoSauRateLimit)
            {
                Interlocked.Increment(ref soCho10Phut);
                // Đợi worker còn lại bám vào cổng chờ chung trước khi mở.
                await Task.Delay(120, ct);
                ca2VaoCongCho.TrySetResult();
            }
        };
        rig.Host.ThanMotShopTrenPhien = async (_, shop, _, _, _, _, _, _, ct) =>
        {
            var k = OrdersBridgeSession.KhoaShop(shop);
            int lan;
            lock (lanGoi)
            {
                lanGoi[k] = lanGoi.GetValueOrDefault(k) + 1;
                lan = lanGoi[k];
            }
            if (k == "shop.1" && lan == 1)
            {
                return new KetQuaMotShopTrenPhien(
                    new KetQuaQuanLySpMotShop(k, shop.ShopName, false, "HTTP 429", "rate-limit"),
                    "rate-limit", null, false, VePickerOk: true);
            }
            if ((k == "shop.2" || k == "shop.3") && lan == 1)
            {
                await shop1Xong.Task.WaitAsync(ct);
                return new KetQuaMotShopTrenPhien(
                    new KetQuaQuanLySpMotShop(k, shop.ShopName, false, "HTTP 429", "rate-limit"),
                    "rate-limit", null, false, VePickerOk: true);
            }
            return new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(k, shop.ShopName, true, "Đã upload xong"),
                null, null, false, VePickerOk: true);
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            shops.Select(s => new AutoUploadShopTarget("f" + s.ShopId, s.ShopName, s.LoginName, null, null, null, null)).ToList());
        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.Equal(1, soCho10Phut);
        Assert.Equal(2, lanGoi["shop.1"]);
        Assert.Equal(2, lanGoi["shop.2"]);
        Assert.Equal(2, lanGoi["shop.3"]);
        Assert.Contains("3/3 shop", kq.Message ?? "");
    }

    [Fact]
    public async Task AutoUpload_N2_BamDungGiuaChung_KhongPhatXongShopLoiDoOperationCanceled()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        rig.Svc.TaoBoXuat = _ => new RunnerXongUpload();
        var shops = new[] { new ShopListItem("1", "Shop 1", "shop.1") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var daVaoShop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tin = new List<string>();
        rig.Host.ThanMotShopTrenPhien = async (_, _, _, _, _, _, _, _, ct) =>
        {
            daVaoShop.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("không tới đây");
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            [new AutoUploadShopTarget("f1", "Shop 1", "shop.1", null, null, null, null)]);
        var chay = ((IAutoProductMan)rig.Host).RunAutoUploadAsync(
            plan, p => { lock (tin) tin.Add(p); }, default, soTienTrinh: 2);

        await daVaoShop.Task.WaitAsync(TimeSpan.FromSeconds(10));
        rig.Host.CloseListShop();
        var kq = await chay;

        Assert.True(kq.Started);
        Assert.Contains("Đã dừng", kq.Message ?? "");
        Assert.DoesNotContain(tin, t => AutoUploadTienDoTin.Doc(t, out var dang, out var ok, out _, out _, out _, out _) && !dang && !ok);
    }

    [Fact]
    public async Task AutoUpload_N2_ShopChuaCoSpShopIdTruocLuot_XacMinhLiveKhopTargetVaMarkShopUploaded()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        TaoHoSoXemGia(rig, id);
        var runner = new RunnerGhiNhanUpload();
        rig.Svc.TaoBoXuat = _ => runner;
        // DB sp_shop_id ban đầu trống. Picker tên "Tên Picker Khác Hẳn" khớp tạm với f2 theo tên lúc chuẩn bị;
        // khi xác minh live trả verifiedId = "999888" (ShopeeShopId của f1), cả ExportShopAsync lẫn OnShopUploaded đều phải trỏ đúng f1.
        var shop = new ShopListItem("", "Tên Picker Khác Hẳn", "picker.khac");
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua([shop], [shop], Array.Empty<SpCanGan>(), null, false, 0));

        rig.Host.ThanMotShopTrenPhien = async (_, picker, _, _, pipeline, _, baoXacMinh, _, ct) =>
        {
            Assert.NotNull(pipeline);
            var pl = pipeline!;
            baoXacMinh(picker, "999888", picker.ShopName);
            var exp = await pl.ExportForShopAsync(picker, "tpl.xlsx", "999888", _ => { }, ct);
            Assert.True(exp.Ok, exp.Summary);
            Assert.NotNull(pl.OnShopUploaded);
            pl.OnShopUploaded!(picker);
            return new KetQuaMotShopTrenPhien(
                new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(picker), picker.ShopName, true, "Đã upload xong"),
                null, null, false, VePickerOk: true);
        };

        var plan = new AutoUploadPlan(
            id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
            [
                new AutoUploadShopTarget("f1", "Shop Đúng", "pm.khac", "sp.khac", ShopeeShopId: 999888, HubShopName: "Hub Khác", Sheet: null),
                new AutoUploadShopTarget("f2", "Tên Picker Khác Hẳn", "shop.2", null, ShopeeShopId: 111222, HubShopName: null, Sheet: null),
            ]);
        var kq = await ((IAutoProductMan)rig.Host).RunAutoUploadAsync(plan, null, default, soTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.Equal(["f1"], runner.ExportedFormIds);
        Assert.Equal(["f1"], runner.MarkedFormIds);
        Assert.Equal([999888L], runner.VerifiedShopIds);
    }

    private sealed class RunnerGhiNhanUpload : IAutoUploadRunner
    {
        public List<string> ExportedFormIds { get; } = [];
        public List<string> MarkedFormIds { get; } = [];
        public List<long?> VerifiedShopIds { get; } = [];
        public string ExportDirectory => "";
        public Task<string?> PrepareAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<AutoUploadShopExportResult> ExportShopAsync(AutoUploadShopTarget shop, string templatePath, long? verifiedShopeeShopId, Action<string>? onProgress, CancellationToken ct = default)
        {
            lock (ExportedFormIds)
            {
                ExportedFormIds.Add(shop.AccountFormId);
                VerifiedShopIds.Add(verifiedShopeeShopId);
            }
            return Task.FromResult(new AutoUploadShopExportResult(true, [], "ok"));
        }
        public void MarkShopUploaded(string accountFormId)
        {
            lock (MarkedFormIds) MarkedFormIds.Add(accountFormId);
        }
    }

    private static void TaoHoSoXemGia(XemRig rig, long id)
    {
        var hoSo = BrowserProfilePaths.ForAccountXem(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo);
        Directory.CreateDirectory(hoSo);
        File.WriteAllText(Path.Combine(hoSo, "Cookies"), "gia");
    }

    private static KetQuaQuanLySp XongCacShop(IReadOnlyList<ShopListItem> ds, Action<KetQuaQuanLySpMotShop> khiXong)
    {
        var ket = new List<KetQuaQuanLySpMotShop>();
        foreach (var s in ds)
        {
            var mot = new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(s), s.ShopName, true, "xong");
            ket.Add(mot);
            khiXong(mot);
        }
        return new KetQuaQuanLySp(ket, ds.Count, false, null, null);
    }

    private sealed class RunnerXongUpload : IAutoUploadRunner
    {
        public string ExportDirectory => "";
        public Task<string?> PrepareAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<AutoUploadShopExportResult> ExportShopAsync(AutoUploadShopTarget shop, string templatePath, long? verifiedShopeeShopId, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(new AutoUploadShopExportResult(true, [], "ok"));
        public void MarkShopUploaded(string accountFormId) { }
    }
}
