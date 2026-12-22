using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>
/// Kiểm thử Gắn video 2 tầng: Đa Profile (Shop) × Đa Tab / Shop (<c>XemLaneHost.DaTab.cs</c> &amp; <c>NhoTienTrinh.cs</c>).
/// </summary>
public sealed class GanVideoDaProfileDaTabTests
{
    private static List<SpCanGanVideo> TaoDanhSachSpPreplanned(int soSp, int batDauId, string prefixSku)
        => Enumerable.Range(0, soSp)
            .Select(i =>
            {
                var pid = (batDauId + i).ToString();
                return new SpCanGanVideo(
                    "live",
                    pid,
                    $"{prefixSku}-{i + 1}",
                    $"SP {prefixSku} {i + 1}",
                    ItemIdGoc: 700_000 + batDauId + i,
                    Bytes: 4096 + i,
                    DurationSec: 12.5);
            })
            .ToList();

    [Fact]
    public async Task M1_K3_LNull_BaShop_KhongChepHoSo_KhongTaoWorker_ChiaDeu3TabDongThoi_DongBoHubDung1LanMoiShopCoSp()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub@mail.com");
        rig.Chon(id);
        rig.Svc.ThuMucTrangThai = Path.Combine(rig.Svc.BaseDir, "state-m1k3");

        // Shop 4 không tick chọn để vòng còn dở sau lượt -> kiểm tra chính xác tập DaXong trong VongTuDong
        var tatCaShop = new[]
        {
            new ShopListItem("101", "Shop Một", "shop.1"),
            new ShopListItem("102", "Shop Hai", "shop.2"),
            new ShopListItem("103", "Shop Ba", "shop.3"),
            new ShopListItem("104", "Shop Bốn", "shop.4"),
        };

        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(tatCaShop, tatCaShop, Array.Empty<SpCanGan>(), null, false, 0));

        var spShop1 = TaoDanhSachSpPreplanned(9, 1001, "S1");
        var spShop3 = TaoDanhSachSpPreplanned(5, 3001, "S3");

        rig.Host.ThanDemVaGiuShopDaTab = (profileSlot, shop, _) =>
        {
            Assert.Equal(1, profileSlot);
            return shop.LoginName switch
            {
                "shop.1" => Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(true, spShop1, null, null, false, ShopIdNumeric: 11101, ShopName: shop.ShopName),
                    "11101",
                    DangGiuTabShop: true)),
                "shop.2" => Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false, ShopIdNumeric: 11102, ShopName: shop.ShopName),
                    "11102",
                    DangGiuTabShop: false)),
                "shop.3" => Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(true, spShop3, null, null, false, ShopIdNumeric: 11103, ShopName: shop.ShopName),
                    "11103",
                    DangGiuTabShop: true)),
                _ => throw new InvalidOperationException("Không được đếm shop.4 không chọn: " + shop.LoginName),
            };
        };

        var loTheoShop = new ConcurrentDictionary<string, List<(int TabSlot, List<string> Ids)>>(StringComparer.Ordinal);
        var shop1DangChay = 0;
        var shop1Du3TabDongThoi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cacBanTienDo = new List<TienDoVongTuDong>();
        rig.Host.TienDoVongDoi += ban => { lock (cacBanTienDo) cacBanTienDo.Add(ban); };

        rig.Host.ThanGanVideoTrenTab = async (profileSlot, tabSlot, shop, itemIds, preplanned, baoTienDo, ct) =>
        {
            Assert.Equal(1, profileSlot);
            Assert.InRange(tabSlot, 1, 3);
            var ids = (itemIds ?? Array.Empty<string>()).ToList();
            Assert.NotNull(preplanned);
            Assert.Equal(ids.Count, preplanned!.Items.Count);

            var dsLo = loTheoShop.GetOrAdd(shop.LoginName, _ => new List<(int, List<string>)>());
            lock (dsLo) dsLo.Add((tabSlot, ids));

            baoTienDo($"đã gắn 1/{ids.Count} SP");

            if (shop.LoginName == "shop.1")
            {
                if (Interlocked.Increment(ref shop1DangChay) == 3)
                    shop1Du3TabDongThoi.TrySetResult();
                await shop1Du3TabDongThoi.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                Interlocked.Decrement(ref shop1DangChay);
            }
            else
            {
                await Task.Delay(25, ct);
            }

            var daGan = ids.Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..])).ToList();
            return new KetQuaGanVideoMotShop(true, "xong lô", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var dongBoGoi = new List<(string ShopLogin, bool CanDongBoHub)>();
        rig.Host.ThanDongBoVaDongShopDaTab = (profileSlot, shop, canDongBoHub, _) =>
        {
            Assert.Equal(1, profileSlot);
            lock (dongBoGoi) dongBoGoi.Add((shop.LoginName, canDongBoHub));
            return Task.FromResult((VePickerOk: true, SyncOk: true));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 3,
            soSpMoiTienTrinh: null,
            chiChayKhoaShop: ["shop.1", "shop.2", "shop.3"]);

        Assert.True(kq.Started);
        Assert.Contains("xong 3/3 shop", kq.Message ?? "");
        Assert.Equal(0, rig.Host.SoLanChepHoSoXem);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.Equal(1, rig.Host.SoLanTaoPhienXem);

        // Shop 1: 9 SP -> 9 lượt gọi từng 1 SP trên 3 tab đồng thời, Mảng 2 đủ 9 ID
        Assert.True(shop1Du3TabDongThoi.Task.IsCompletedSuccessfully);
        var loS1 = loTheoShop["shop.1"];
        Assert.Equal(9, loS1.Count);
        Assert.All(loS1, x => Assert.Single(x.Ids));
        Assert.Equal([1, 2, 3], loS1.Select(x => x.TabSlot).Distinct().OrderBy(x => x).ToArray());
        Assert.Equal(
            spShop1.Select(x => $"{x.Kind}:{x.ProductId}").OrderBy(x => x).ToArray(),
            loS1.Select(x => x.Ids[0]).OrderBy(x => x).ToArray());

        // Shop 2: 0 SP -> không gắn lô nào, không đồng bộ Hub
        Assert.False(loTheoShop.ContainsKey("shop.2"));
        Assert.DoesNotContain(dongBoGoi, x => x.ShopLogin == "shop.2" && x.CanDongBoHub);

        // Shop 3: 5 SP -> 5 lượt gọi từng 1 SP trên 3 tab, đủ 5 ID
        var loS3 = loTheoShop["shop.3"];
        Assert.Equal(5, loS3.Count);
        Assert.All(loS3, x => Assert.Single(x.Ids));
        Assert.Equal(
            spShop3.Select(x => $"{x.Kind}:{x.ProductId}").OrderBy(x => x).ToArray(),
            loS3.Select(x => x.Ids[0]).OrderBy(x => x).ToArray());

        // Shop 1 và Shop 3 mỗi shop đồng bộ Hub chốt cuối ĐÚNG 1 lần
        Assert.Equal(
            [("shop.1", true), ("shop.3", true)],
            dongBoGoi.ToArray());

        // Kiểm nhãn dòng trạng thái "Tab 1..3" và cột Tiến trình trên bảng tiến độ
        lock (cacBanTienDo)
        {
            var banCoSlot = cacBanTienDo.First(b => b.CacTienTrinh is { Count: 3 });
            Assert.Equal(["Tab 1", "Tab 2", "Tab 3"], banCoSlot.CacTienTrinh!.Select(s => s.Nhan).ToArray());
            Assert.Contains(cacBanTienDo, b => b.Dong.Any(d => d.KhoaShop == "shop.1" && d.TienTrinh == "Tab 1, 2, 3"));
        }

        // Vòng ghi đầy đủ cả 3 shop (kể cả shop.2 có 0 SP)
        var (daXongVong, biTuChoiVong) = ((IAutoProductMan)rig.Host).DocVongGanVideo(id);
        Assert.Empty(biTuChoiVong);
        Assert.Equal(["shop.1", "shop.2", "shop.3"], daXongVong.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task M2_K3_L2_HaiShopChaySongSongKhongDoiNhauDem_ToiDa3TabMoiShop_PreplannedKhongDeCheo_DongBo1LanMoiShop()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub2@mail.com");
        rig.Chon(id);

        var hoSoXem = BrowserProfilePaths.ForAccountXem(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo);
        Directory.CreateDirectory(hoSoXem);
        File.WriteAllText(Path.Combine(hoSoXem, "Cookies"), "cookie-gia");

        var shops = new[]
        {
            new ShopListItem("201", "Shop Alpha", "shop.alpha"),
            new ShopListItem("202", "Shop Beta", "shop.beta"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var spAlpha = TaoDanhSachSpPreplanned(8, 5001, "ALPHA");
        var spBeta = TaoDanhSachSpPreplanned(8, 8001, "BETA");

        // Rào chắn chứng minh 2 profile đếm 2 shop SONG SONG cùng lúc (nếu profile 2 phải đợi profile 1 đếm xong thì sẽ timeout ngay!)
        var soProfileDangDem = 0;
        var caHaiProfileCungVaoDem = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Host.ThanDemVaGiuShopDaTab = async (profileSlot, shop, ct) =>
        {
            if (Interlocked.Increment(ref soProfileDangDem) == 2)
                caHaiProfileCungVaoDem.TrySetResult();
            await caHaiProfileCungVaoDem.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            return shop.LoginName == "shop.alpha"
                ? new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(true, spAlpha, null, null, false, ShopIdNumeric: 1001, ShopName: shop.ShopName),
                    "1001",
                    DangGiuTabShop: true)
                : new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(true, spBeta, null, null, false, ShopIdNumeric: 2002, ShopName: shop.ShopName),
                    "2002",
                    DangGiuTabShop: true);
        };

        var dangChayTheoShop = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var maxDangChayTheoShop = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var soLoTheoShop = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var profileTheoShop = new ConcurrentDictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var cacBanTienDo = new List<TienDoVongTuDong>();
        rig.Host.TienDoVongDoi += ban => { lock (cacBanTienDo) cacBanTienDo.Add(ban); };

        rig.Host.ThanGanVideoTrenTab = async (profileSlot, tabSlot, shop, itemIds, preplanned, _, ct) =>
        {
            Assert.InRange(profileSlot, 1, 2);
            Assert.InRange(tabSlot, 1, 3);
            var ids = (itemIds ?? Array.Empty<string>()).ToList();
            Assert.Single(ids); // Mô hình 2 mảng luôn rút từng 1 SP một

            // Kiểm tra bộ đệm preplanned tuyệt đối không bị ghi đè chéo giữa Shop Alpha và Shop Beta!
            Assert.NotNull(preplanned);
            if (shop.LoginName == "shop.alpha")
            {
                Assert.Equal(1001, preplanned!.ShopId);
                Assert.All(preplanned.Items, it => Assert.StartsWith("ALPHA-", it.Sku));
            }
            else
            {
                Assert.Equal(2002, preplanned!.ShopId);
                Assert.All(preplanned.Items, it => Assert.StartsWith("BETA-", it.Sku));
            }

            var tapP = profileTheoShop.GetOrAdd(shop.LoginName, _ => new HashSet<int>());
            lock (tapP) tapP.Add(profileSlot);
            soLoTheoShop.AddOrUpdate(shop.LoginName, 1, (_, c) => c + 1);

            var cur = dangChayTheoShop.AddOrUpdate(shop.LoginName, 1, (_, c) => c + 1);
            maxDangChayTheoShop.AddOrUpdate(shop.LoginName, cur, (_, m) => Math.Max(m, cur));
            try
            {
                await Task.Delay(50, ct);
            }
            finally
            {
                dangChayTheoShop.AddOrUpdate(shop.LoginName, 0, (_, c) => c - 1);
            }

            var daGan = ids.Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..])).ToList();
            return new KetQuaGanVideoMotShop(true, "xong lô 2 SP", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var dongBoTheoShop = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        rig.Host.ThanDongBoVaDongShopDaTab = (_, shop, canDongBoHub, _) =>
        {
            Assert.True(canDongBoHub);
            dongBoTheoShop.AddOrUpdate(shop.LoginName, 1, (_, c) => c + 1);
            return Task.FromResult((VePickerOk: true, SyncOk: true));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 2,
            soTabMoiShop: 3,
            soSpMoiTienTrinh: 2);

        Assert.True(kq.Started);
        Assert.True(caHaiProfileCungVaoDem.Task.IsCompletedSuccessfully);
        Assert.Equal(1, rig.Host.SoLanChepHoSoXem); // chép đúng 1 bản sang xem-viec/2 cho Profile 2
        Assert.Contains("xong 2/2 shop", kq.Message ?? "");

        // Mỗi shop chạy trên đúng 1 profile riêng, 8 lượt × 1 SP, tối đa 3 tab đồng thời, đồng bộ Hub đúng 1 lần cuối
        Assert.Single(profileTheoShop["shop.alpha"]);
        Assert.Single(profileTheoShop["shop.beta"]);
        Assert.NotEqual(profileTheoShop["shop.alpha"].Single(), profileTheoShop["shop.beta"].Single());
        Assert.Equal(8, soLoTheoShop["shop.alpha"]);
        Assert.Equal(8, soLoTheoShop["shop.beta"]);
        Assert.InRange(maxDangChayTheoShop["shop.alpha"], 2, 3);
        Assert.InRange(maxDangChayTheoShop["shop.beta"], 2, 3);
        Assert.Equal(1, dongBoTheoShop["shop.alpha"]);
        Assert.Equal(1, dongBoTheoShop["shop.beta"]);

        lock (cacBanTienDo)
        {
            var ban6 = cacBanTienDo.First(b => b.CacTienTrinh is { Count: 6 });
            Assert.Equal(
                ["P1 · Tab 1", "P1 · Tab 2", "P1 · Tab 3", "P2 · Tab 1", "P2 · Tab 2", "P2 · Tab 3"],
                ban6.CacTienTrinh!.Select(s => s.Nhan).ToArray());
        }
    }

    [Fact]
    public async Task GiaoLaiLoiLoTrenMotTabTrongCungShop_HoanTatPhanSpConLaiTruocKhiDongBoHubCuoi()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("retry@mail.com");
        rig.Chon(id);

        var shops = new[] { new ShopListItem("301", "Shop Retry", "shop.retry") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var sp = TaoDanhSachSpPreplanned(6, 9001, "RT"); // live:9001 .. live:9006
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
            Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 301, ShopName: shop.ShopName),
                "301",
                DangGiuTabShop: true));

        var daGayLoi = 0;
        var daDongBoHub = false;
        var lichSuLo = new List<(int TabSlot, List<string> Ids, bool TruocDongBo)>();

        rig.Host.ThanGanVideoTrenTab = async (_, tabSlot, _, itemIds, preplanned, _, ct) =>
        {
            var ids = (itemIds ?? Array.Empty<string>()).ToList();
            Assert.NotNull(preplanned);
            lock (lichSuLo) lichSuLo.Add((tabSlot, ids, !daDongBoHub));
            await Task.Delay(20, ct);

            // Lần đầu gặp live:9004 -> gắn xong SP kia trong lô, báo lỗi riêng live:9004 để giao lại
            if (ids.Contains("live:9004") && Interlocked.CompareExchange(ref daGayLoi, 1, 0) == 0)
            {
                var xongTruoc = ids
                    .Where(x => x != "live:9004")
                    .Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..]))
                    .ToList();
                var loi = new[] { new SpGanVideoKetQua("live", "9004", "upload timeout") };
                return new KetQuaGanVideoMotShop(false, "lỗi 1 SP", "other", false, xongTruoc, loi, Array.Empty<SpGanVideoKetQua>());
            }

            var daGan = ids.Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..])).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var soLanDongBo = 0;
        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, canDongBoHub, _) =>
        {
            Assert.True(canDongBoHub);
            daDongBoHub = true;
            Interlocked.Increment(ref soLanDongBo);
            return Task.FromResult((VePickerOk: true, SyncOk: true));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 3,
            soSpMoiTienTrinh: null);

        Assert.True(kq.Started);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "");
        Assert.Equal(1, soLanDongBo);

        lock (lichSuLo)
        {
            // 6 SP gốc (từng 1 SP/lượt) + 1 lần giao lại riêng ["live:9004"] trên tab khác, tất cả trước khi đồng bộ Hub cuối!
            Assert.Equal(7, lichSuLo.Count);
            Assert.All(lichSuLo, x => Assert.Single(x.Ids));
            Assert.All(lichSuLo, x => Assert.True(x.TruocDongBo, "mọi lần giao lại phải hoàn tất trước bước đồng bộ Hub cuối shop"));
            var cacLan9004 = lichSuLo.Where(x => x.Ids[0] == "live:9004").ToList();
            Assert.Equal(2, cacLan9004.Count);
            Assert.NotEqual(cacLan9004[0].TabSlot, cacLan9004[1].TabSlot);
        }
    }

    [Fact]
    public void NhoTienTrinh_GhiDoc3O_KepTran16_VaGhi2OKhongResetSoTabMoiShop()
    {
        var dir = Path.Combine(Path.GetTempPath(), "xemlane-nho-datab-" + Guid.NewGuid().ToString("N"));
        try
        {
            NhoTienTrinh.GhiCauHinhGanVideo(dir, soTienTrinh: 3, soTabMoiShop: 4, soSpMoiTienTrinh: 25);
            Assert.Equal((3, 4, (int?)25), NhoTienTrinh.DocCauHinhGanVideo(dir));

            // Upload nhiều shop gọi Ghi(dir, 2, null) -> vẫn giữ SoTabMoiShop = 4!
            NhoTienTrinh.Ghi(dir, soTienTrinh: 2, soSpMoiTienTrinh: null);
            Assert.Equal((2, 4, (int?)null), NhoTienTrinh.DocCauHinhGanVideo(dir));

            // Upload nhiều shop tăng SoTienTrinh = 5 -> kẹp SoTabMoiShop xuống 16 / 5 = 3 để không vượt trần 16!
            NhoTienTrinh.Ghi(dir, soTienTrinh: 5, soSpMoiTienTrinh: 10);
            Assert.Equal((5, 3, (int?)10), NhoTienTrinh.DocCauHinhGanVideo(dir));
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task SyncOkFalse_CuoiShop_KhongNuotLoi_GhiShopLoi_VaKhongGhiVaoDaXongCuaVong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("syncfail@mail.com");
        rig.Chon(id);
        rig.Svc.ThuMucTrangThai = Path.Combine(rig.Svc.BaseDir, "state-syncfail");

        // Shop 3 không tick chọn để vòng tu-dong-vong.json vẫn giữ mở sau lượt -> kiểm chính xác DaXong
        var tatCaShop = new[]
        {
            new ShopListItem("401", "Shop Lỗi Sync", "shop.syncfail"),
            new ShopListItem("402", "Shop Sync Chuẩn", "shop.syncok"),
            new ShopListItem("403", "Shop Chưa Chạy", "shop.pending"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(tatCaShop, tatCaShop, Array.Empty<SpCanGan>(), null, false, 0));

        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
        {
            var sp = TaoDanhSachSpPreplanned(3, shop.LoginName == "shop.syncfail" ? 4101 : 4201, "SF");
            return Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: long.Parse(shop.ShopId), ShopName: shop.ShopName),
                shop.ShopId,
                DangGiuTabShop: true));
        };

        rig.Host.ThanGanVideoTrenTab = (_, _, _, itemIds, _, _, _) =>
        {
            var ids = (itemIds ?? Array.Empty<string>()).ToList();
            var daGan = ids.Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..])).ToList();
            return Task.FromResult(new KetQuaGanVideoMotShop(true, "xong lô", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
        };

        rig.Host.ThanDongBoVaDongShopDaTab = (_, shop, canDongBoHub, _) =>
        {
            Assert.True(canDongBoHub);
            var syncOk = shop.LoginName == "shop.syncok";
            return Task.FromResult((VePickerOk: true, SyncOk: syncOk));
        };

        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 3,
            soSpMoiTienTrinh: null,
            chiChayKhoaShop: ["shop.syncfail", "shop.syncok"]);

        Assert.True(kq.Started);
        Assert.Contains("xong 1/2 shop, lỗi 1", kq.Message ?? "");

        Assert.NotNull(banCuoi);
        var dongLoi = Assert.Single(banCuoi!.Dong, d => d.KhoaShop == "shop.syncfail");
        Assert.Equal(TrangThaiShopTienDo.Loi, dongLoi.TrangThai);
        Assert.Contains("đồng bộ Hub lỗi", dongLoi.TomTat, StringComparison.OrdinalIgnoreCase);

        var dongOk = Assert.Single(banCuoi.Dong, d => d.KhoaShop == "shop.syncok");
        Assert.Equal(TrangThaiShopTienDo.Xong, dongOk.TrangThai);

        var (daXong, _) = ((IAutoProductMan)rig.Host).DocVongGanVideo(id);
        Assert.Contains("shop.syncok", daXong);
        Assert.DoesNotContain("shop.syncfail", daXong);
    }

    [Fact]
    public async Task CaptchaGiuaLucGan_M1_K3_KhongTreoDangMoHoSoXem_VaKhongDongCuaSo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("cap@mail.com");
        rig.Chon(id);
        var cs = rig.TaoCuaSo();
        rig.Host.PhienCauNoiDuocDungChoTest = phien => phien.Process = cs.TienTrinh;

        var shops = new[] { new ShopListItem("501", "Shop Captcha", "shop.cap") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var sp = TaoDanhSachSpPreplanned(3, 5101, "CAP");
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
            Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 501, ShopName: shop.ShopName),
                "501",
                DangGiuTabShop: true));

        var dongTruocCaptcha = -1;
        var dangMoLucGan = false;
        rig.Host.ThanGanVideoTrenTab = async (_, tabSlot, _, itemIds, _, _, ct) =>
        {
            dangMoLucGan = rig.Host.DangMoHoSoXem;
            if (tabSlot == 2)
            {
                dongTruocCaptcha = rig.SoLanDongTrinhDuyetSach;
                return new KetQuaGanVideoMotShop(
                    false,
                    "dính trang verify/captcha trên tab 2",
                    "captcha",
                    Captcha: true,
                    Array.Empty<SpGanVideoKetQua>(),
                    Array.Empty<SpGanVideoKetQua>(),
                    Array.Empty<SpGanVideoKetQua>());
            }
            await Task.Delay(60, ct);
            var ids = (itemIds ?? Array.Empty<string>()).ToList();
            var daGan = ids.Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..])).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, _, _) =>
            throw new InvalidOperationException("Gặp captcha phải giữ nguyên tab/cửa sổ, không được gọi đóng tab!");

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 3,
            soSpMoiTienTrinh: null);

        Assert.True(kq.Started);
        Assert.True(dangMoLucGan, "trong lúc đang chạy M=1 khung xem phải đang mở");
        Assert.Contains("captcha", kq.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.False(rig.Host.DangMoHoSoXem, "sau khi thoát vì captcha, _xemDangMo (DangMoHoSoXem) phải về false để không treo khung xem / cổng 47822");
        Assert.True(dongTruocCaptcha >= 0);
        Assert.Equal(dongTruocCaptcha, rig.SoLanDongTrinhDuyetSach);
        Assert.True(rig.Host.CuaSoHoSoXemDangMo, "cửa sổ giả phải được giữ sống cho user xử lý captcha");
    }

    [Fact]
    public async Task M2_K2_HaiProfileGap429SongSong_ChoNguoiDung1Lan_VaThuLaiShopThuHaiThanhCong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("rl@mail.com");
        rig.Chon(id);

        var hoSoXem = BrowserProfilePaths.ForAccountXem(rig.Svc.BaseDir, id, BrowserLocator.LoaiHoSo);
        Directory.CreateDirectory(hoSoXem);
        File.WriteAllText(Path.Combine(hoSoXem, "Cookies"), "cookie-gia");

        var shops = new[]
        {
            new ShopListItem("601", "Shop Rate 1", "shop.rl1"),
            new ShopListItem("602", "Shop Rate 2", "shop.rl2"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
        {
            var sp = TaoDanhSachSpPreplanned(2, shop.LoginName == "shop.rl1" ? 6101 : 6201, "RL");
            return Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: long.Parse(shop.ShopId), ShopName: shop.ShopName),
                shop.ShopId,
                DangGiuTabShop: true));
        };

        var soLanChoNguoi = 0;
        rig.Host.ChoNguoiTienTrinhChoTest = (_, _) =>
        {
            Interlocked.Increment(ref soLanChoNguoi);
            return Task.CompletedTask;
        };

        var shopDaVaoGanLanDau = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var caHaiShopCungDangGan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shop1DaGhiTuChoi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b =>
        {
            banCuoi = b;
            if (b.Dong.Any(d => d.KhoaShop == "shop.rl1" && d.TrangThai == TrangThaiShopTienDo.TuChoi))
                shop1DaGhiTuChoi.TrySetResult();
        };

        rig.Host.ThanGanVideoTrenTab = async (_, _, shop, itemIds, _, _, ct) =>
        {
            var ids = (itemIds ?? Array.Empty<string>()).ToList();
            if (Volatile.Read(ref soLanChoNguoi) == 0)
            {
                shopDaVaoGanLanDau.TryAdd(shop.LoginName, 1);
                if (shopDaVaoGanLanDau.Count >= 2)
                    caHaiShopCungDangGan.TrySetResult();
                await caHaiShopCungDangGan.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

                return new KetQuaGanVideoMotShop(
                    false,
                    "Shopee đang giới hạn tần suất (HTTP 429)",
                    "rate-limit",
                    false,
                    Array.Empty<SpGanVideoKetQua>(),
                    Array.Empty<SpGanVideoKetQua>(),
                    Array.Empty<SpGanVideoKetQua>());
            }

            // Sau khi đã chờ nguội 429, lần thử lại shop thứ 2 thành công!
            var daGan = ids.Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..])).ToList();
            return new KetQuaGanVideoMotShop(true, "xong sau chờ nguội", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        var dongBoThucTe = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        rig.Host.ThanDongBoVaDongShopDaTab = async (_, shop, canDongBoHub, ct) =>
        {
            // Đảm bảo shop.rl1 ghi xong kết quả 429 trước khi shop.rl2 bước vào Bước 5 (mô phỏng chính xác race 2 profile dính 429 song song)
            if (shop.LoginName == "shop.rl2" && Volatile.Read(ref soLanChoNguoi) == 0)
                await shop1DaGhiTuChoi.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            if (canDongBoHub)
                dongBoThucTe.AddOrUpdate(shop.LoginName, 1, (_, c) => c + 1);
            return (VePickerOk: true, SyncOk: true);
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 2,
            soTabMoiShop: 2,
            soSpMoiTienTrinh: null);

        Assert.True(kq.Started);
        Assert.Equal(1, soLanChoNguoi);
        Assert.Contains("xong 1/2 shop, lỗi 1", kq.Message ?? "");
        Assert.Equal(1, dongBoThucTe.GetValueOrDefault("shop.rl2"));
        Assert.Equal(0, dongBoThucTe.GetValueOrDefault("shop.rl1"));

        Assert.NotNull(banCuoi);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, Assert.Single(banCuoi!.Dong, d => d.KhoaShop == "shop.rl1").TrangThai);
        Assert.Equal(TrangThaiShopTienDo.Xong, Assert.Single(banCuoi.Dong, d => d.KhoaShop == "shop.rl2").TrangThai);
    }

    [Fact]
    public async Task ShopDaGanHetSpNhungSyncCuoiGap429_GiaoLaiLan2Dem0Sp_VanBatBuocDongBoBuLenHubTruocKhiTinhXong()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("compsync@mail.com");
        rig.Chon(id);
        rig.Svc.ThuMucTrangThai = Path.Combine(rig.Svc.BaseDir, "state-compsync");

        // Shop 3 không tick chọn để vòng tu-dong-vong.json giữ mở sau lượt -> soi chính xác DaXong
        var tatCaShop = new[]
        {
            new ShopListItem("701", "Shop Bị 429 Trước", "shop.pre429"),
            new ShopListItem("702", "Shop Đồng Bộ Bù", "shop.compsync"),
            new ShopListItem("703", "Shop Chưa Chạy", "shop.later"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(tatCaShop, tatCaShop, Array.Empty<SpCanGan>(), null, false, 0));

        var soLanChoNguoi = 0;
        rig.Host.ChoNguoiTienTrinhChoTest = (_, _) =>
        {
            Interlocked.Increment(ref soLanChoNguoi);
            return Task.CompletedTask;
        };

        var soLanDemShop2 = 0;
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
        {
            if (shop.LoginName == "shop.pre429")
            {
                return Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "Shopee giới hạn tần suất (HTTP 429)", "rate-limit", false),
                    "701",
                    DangGiuTabShop: false));
            }

            var lan = Interlocked.Increment(ref soLanDemShop2);
            if (lan == 1)
            {
                var sp = TaoDanhSachSpPreplanned(2, 7201, "CS");
                return Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 702, ShopName: shop.ShopName),
                    "702",
                    DangGiuTabShop: true));
            }

            // Lần đếm thứ 2 sau khi chờ nguội: cả 2 SP đều đã được gắn video trên Shopee từ lần 1 nên videoList trả 0 SP!
            return Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false, ShopIdNumeric: 702, ShopName: shop.ShopName),
                "702",
                DangGiuTabShop: true));
        };

        var soLanGanTruocCho = 0;
        var soLanGanSauCho = 0;
        rig.Host.ThanGanVideoTrenTab = (_, _, shop, itemIds, _, _, _) =>
        {
            Assert.Equal("shop.compsync", shop.LoginName);
            if (Volatile.Read(ref soLanChoNguoi) == 0)
                Interlocked.Increment(ref soLanGanTruocCho);
            else
                Interlocked.Increment(ref soLanGanSauCho);
            var ids = (itemIds ?? Array.Empty<string>()).ToList();
            var daGan = ids.Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..])).ToList();
            return Task.FromResult(new KetQuaGanVideoMotShop(true, "gắn xong lô", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
        };

        var lichSuSyncShop2 = new List<bool>();
        rig.Host.ThanKetThucShopDaTab = (_, shop, canDongBoHub, _) =>
        {
            Assert.Equal("shop.compsync", shop.LoginName);
            lock (lichSuSyncShop2) lichSuSyncShop2.Add(canDongBoHub);

            if (lichSuSyncShop2.Count == 1)
            {
                // Lần 1: gắn xong 2/2 SP nhưng bước sync lên Hub bị HTTP 429 (là 429 thứ 2 liên tiếp sau shop.pre429 -> ChoRoiThuLai)
                return Task.FromResult(new KetQuaKetThucShopDaTab(
                    VePickerOk: true,
                    SyncOk: false,
                    SyncTomTat: "Shopee giới hạn tần suất (HTTP 429)",
                    Captcha: false,
                    SyncLoai: "rate-limit"));
            }

            // Lần 2 (khi videoList trả 0 SP): BẮT BUỘC vẫn nhận canDongBoHub == true và đồng bộ bù thành công!
            return Task.FromResult(new KetQuaKetThucShopDaTab(
                VePickerOk: true,
                SyncOk: true,
                SyncTomTat: "đã đồng bộ bù",
                Captcha: false));
        };

        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 2,
            soSpMoiTienTrinh: 2,
            chiChayKhoaShop: ["shop.pre429", "shop.compsync"]);

        Assert.True(kq.Started);
        Assert.Equal(1, soLanChoNguoi);
        Assert.Equal(2, soLanDemShop2);
        Assert.Equal(2, soLanGanTruocCho); // lần 1: 2 SP chia 1+1 cho 2 tab
        Assert.Equal(0, soLanGanSauCho);   // lần 2: có 0 SP nên không gọi gắn lại mà đi thẳng vào đồng bộ bù
        Assert.Equal([true, true], lichSuSyncShop2);
        Assert.Contains("xong 1/2 shop, lỗi 1", kq.Message ?? "");

        Assert.NotNull(banCuoi);
        var dongShop2 = Assert.Single(banCuoi!.Dong, d => d.KhoaShop == "shop.compsync");
        Assert.Equal(TrangThaiShopTienDo.Xong, dongShop2.TrangThai);
        Assert.Contains("2/2 SP", dongShop2.TomTat);

        var (daXong, biTuChoi) = ((IAutoProductMan)rig.Host).DocVongGanVideo(id);
        Assert.Contains("shop.compsync", daXong);
        Assert.DoesNotContain("shop.compsync", biTuChoi.Keys);
        Assert.Contains("shop.pre429", biTuChoi.Keys);
    }

    [Fact]
    public async Task ShopLoiGiaoLaiQuaTranGiaoLai_GhiTrangThaiLoiTrenBangVaTongKetBaoLoi1()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("maxretry@mail.com");
        rig.Chon(id);

        var shops = new[] { new ShopListItem("801", "Shop Sập Liên Tiếp", "shop.crash") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var soLanThu = 0;
        rig.Host.ThanDemVaGiuShopDaTab = (_, _, _) =>
        {
            Interlocked.Increment(ref soLanThu);
            throw new InvalidOperationException("mất kết nối trình duyệt giả lập");
        };
        rig.Host.ThanGanVideoTrenTab = (_, _, _, _, _, _, _) =>
            throw new InvalidOperationException("không được vào bước gắn khi đếm sập");
        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, _, _) =>
            throw new InvalidOperationException("không được vào bước đóng khi đếm sập");

        TienDoVongTuDong? banCuoi = null;
        rig.Host.TienDoVongDoi += b => banCuoi = b;

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 3,
            soSpMoiTienTrinh: null);

        Assert.True(kq.Started);
        Assert.Equal(ChiaViecTienTrinh.TranGiaoLai, soLanThu);
        Assert.Contains("xong 0/1 shop, lỗi 1", kq.Message ?? "");
        Assert.DoesNotContain("không có SP nào cần gắn video", kq.Message ?? "");

        Assert.NotNull(banCuoi);
        var dong = Assert.Single(banCuoi!.Dong);
        Assert.Equal(TrangThaiShopTienDo.Loi, dong.TrangThai);
        Assert.Contains($"quá {ChiaViecTienTrinh.TranGiaoLai} lần", dong.TomTat);
    }

    [Fact]
    public async Task DaTab_TienDoVuotTran1SpMoiTab_BiKepDungTran1SpMoiTab_KhongCongVot30Tren30KhiChuaDuTab()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("clamp@mail.com");
        rig.Chon(id);

        var shops = new[] { new ShopListItem("901", "Shop Clamp", "shop.clamp") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var sp = TaoDanhSachSpPreplanned(30, 10001, "CL");
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
            Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 901, ShopName: shop.ShopName),
                "901",
                DangGiuTabShop: true));

        TienDoVongTuDong? moi = null;
        rig.Host.TienDoVongDoi += b => moi = b;

        const string chuoiVuotTran = "Đang gắn video: Gắn video (đợt 1): SP 20/30 — SKU; đã gắn 19, lỗi 0, bỏ qua 0";
        var choTab2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choCacTabConLai = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choKet = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tabDaBao = 0;
        var du6TabDaBao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Host.ThanGanVideoTrenTab = async (_, tabSlot, _, itemIds, _, baoTienDo, ct) =>
        {
            var ids = (itemIds ?? Array.Empty<string>()).ToList();
            Assert.Single(ids);

            if (choKet.Task.IsCompleted)
            {
                var xongNhanh = ids.Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..])).ToList();
                return new KetQuaGanVideoMotShop(true, "xong", null, false, xongNhanh, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
            }

            if (tabSlot == 1)
            {
                baoTienDo(chuoiVuotTran);
            }
            else if (tabSlot == 2)
            {
                await choTab2.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                baoTienDo(chuoiVuotTran);
            }
            else
            {
                await choCacTabConLai.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                baoTienDo(chuoiVuotTran);
            }

            if (Interlocked.Increment(ref tabDaBao) == 6)
                du6TabDaBao.TrySetResult();

            await choKet.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            var daGan = ids.Select(k => new SpGanVideoKetQua("live", k[(k.IndexOf(':') + 1)..])).ToList();
            return new KetQuaGanVideoMotShop(true, "xong", null, false, daGan, Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, _, _) => Task.FromResult((VePickerOk: true, SyncOk: true));

        var chay = ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 6,
            soSpMoiTienTrinh: null);

        // Tab 1 báo đã gắn 19 trong lượt 1 SP -> bị kẹp đúng 1/30 SP
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 } && moi.Dong[0].TomTat.Contains("gắn 1/30 SP", StringComparison.Ordinal));
        Assert.DoesNotContain("gắn 19/30 SP", moi!.Dong[0].TomTat);
        Assert.DoesNotContain("gắn 30/30 SP", moi.Dong[0].TomTat);

        // Tab 2 cũng báo đã gắn 19 -> cộng 2 tab bị kẹp là 2/30 SP, không vọt 30/30 SP
        choTab2.TrySetResult();
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 } && moi.Dong[0].TomTat.Contains("gắn 2/30 SP", StringComparison.Ordinal));
        Assert.DoesNotContain("gắn 30/30 SP", moi!.Dong[0].TomTat);

        // Cả 6 tab đều báo đã gắn 19 (kẹp trần 1 SP/tab => 6 × 1 = 6/30 SP)
        choCacTabConLai.TrySetResult();
        await du6TabDaBao.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await XemRig.ChoAsync(() => moi is { Dong.Count: > 0 } && moi.Dong[0].TomTat.Contains("gắn 6/30 SP", StringComparison.Ordinal));
        Assert.DoesNotContain("gắn 30/30 SP", moi!.Dong[0].TomTat);

        choKet.TrySetResult();
        var kq = await chay;
        Assert.True(kq.Started);
        Assert.Equal(TrangThaiShopTienDo.Xong, moi!.Dong[0].TrangThai);
        Assert.Contains("gắn xong 30/30 SP", moi.Dong[0].TomTat);
    }

    [Fact]
    public async Task TabNhanhLienTucBocSpTuMang1ChuaCoTrongMang2_KhongChoTabCham_VaDungTabKetThucCuoiCungDongBoHub()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("fastslow@mail.com");
        rig.Chon(id);

        var shops = new[] { new ShopListItem("951", "Shop Nhanh Chậm", "shop.fastslow") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var sp = TaoDanhSachSpPreplanned(10, 12001, "FS");
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
            Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 951, ShopName: shop.ShopName),
                "951",
                DangGiuTabShop: true));

        BoDieuKhienSpGanVideo? bdkShop = null;
        rig.Host.KhiTaoBoDieuKhienSpChoTest = (_, bdk) => bdkShop = bdk;

        var chotDongBo = new List<(int ProfileSlot, int TabSlotDongBo, bool CanDongBoHub)>();
        rig.Host.KhiChotDongBoTrenTabCuoiChoTest = (p, t, _, canSync) =>
        {
            lock (chotDongBo) chotDongBo.Add((p, t, canSync));
        };

        var tab3DangGiu = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTab3Thoat = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var soSpTab12Xong = 0;
        var soLanTheoTab = new ConcurrentDictionary<int, int>();

        var banCoDangDongBoTab3 = false;
        rig.Host.TienDoVongDoi += b =>
        {
            if (b.CacTienTrinh is { Count: 3 }
                && b.CacTienTrinh[2].Nhan == "Tab 3"
                && b.CacTienTrinh[2].TrangThai == "Đang đồng bộ Hub")
            {
                banCoDangDongBoTab3 = true;
            }
        };

        rig.Host.ThanGanVideoTrenTab = async (_, tabSlot, _, itemIds, _, _, ct) =>
        {
            var idSp = Assert.Single(itemIds!);
            soLanTheoTab.AddOrUpdate(tabSlot, 1, (_, c) => c + 1);

            if (tabSlot == 3)
            {
                tab3DangGiu.TrySetResult();
                await choTab3Thoat.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            }
            else
            {
                // Tab 1 và Tab 2 chờ tới khi Tab 3 đã cầm 1 SP chậm rồi cứ chạy liên tục hết 9 SP còn lại
                await tab3DangGiu.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                if (Interlocked.Increment(ref soSpTab12Xong) == 9)
                {
                    // Lúc này Tab 3 vẫn đang bị chặn -> chứng minh Tab 1 & 2 không chờ Tab 3!
                    choTab3Thoat.TrySetResult();
                }
            }

            var pid = idSp[(idSp.IndexOf(':') + 1)..];
            return new KetQuaGanVideoMotShop(true, "ok", null, false, [new SpGanVideoKetQua("live", pid)], Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>());
        };

        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, canDongBoHub, _) =>
        {
            Assert.True(canDongBoHub);
            return Task.FromResult((VePickerOk: true, SyncOk: true));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 3,
            soSpMoiTienTrinh: null);

        Assert.True(kq.Started);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "");
        Assert.Equal(9, soSpTab12Xong);
        Assert.Equal(1, soLanTheoTab[3]);
        Assert.Equal(9, soLanTheoTab.GetValueOrDefault(1) + soLanTheoTab.GetValueOrDefault(2));

        Assert.NotNull(bdkShop);
        Assert.Equal(10, bdkShop!.MangSpCanUp.Count);
        Assert.Equal(
            sp.Select(x => $"{x.Kind}:{x.ProductId}").OrderBy(x => x).ToArray(),
            bdkShop.MangIdDaUpXong.OrderBy(x => x).ToArray());

        Assert.Equal([(1, 3, true)], chotDongBo);
        Assert.True(banCoDangDongBoTab3, "dòng trạng thái của Tab 3 phải chuyển sang \"Đang đồng bộ Hub\"");
    }

    [Fact]
    public async Task M1_K1_CungDiQuaBoDieuKhienHaiMang_RutTungSp_KhongChepHoSo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("m1k1@mail.com");
        rig.Chon(id);

        var shops = new[]
        {
            new ShopListItem("961", "Shop Đơn Tab", "shop.single"),
            new ShopListItem("962", "Shop Trống", "shop.empty"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var sp = TaoDanhSachSpPreplanned(4, 13001, "SG");
        rig.Host.ThanDemVaGiuShopDaTab = (profileSlot, shop, _) =>
        {
            Assert.Equal(1, profileSlot);
            return shop.LoginName == "shop.single"
                ? Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 961, ShopName: shop.ShopName),
                    "961",
                    DangGiuTabShop: true))
                : Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false, ShopIdNumeric: 962, ShopName: shop.ShopName),
                    "962",
                    DangGiuTabShop: false));
        };

        var cacBan = new List<TienDoVongTuDong>();
        rig.Host.TienDoVongDoi += b => { lock (cacBan) cacBan.Add(b); };

        BoDieuKhienSpGanVideo? bdkShop = null;
        rig.Host.KhiTaoBoDieuKhienSpChoTest = (_, bdk) => bdkShop = bdk;

        var dsGoi = new List<string>();
        rig.Host.ThanGanVideoTrenTab = (profileSlot, tabSlot, shop, itemIds, _, _, _) =>
        {
            Assert.Equal(1, profileSlot);
            Assert.Equal(1, tabSlot);
            Assert.Equal("shop.single", shop.LoginName);
            var idSp = Assert.Single(itemIds!);
            dsGoi.Add(idSp);
            var pid = idSp[(idSp.IndexOf(':') + 1)..];
            return Task.FromResult(new KetQuaGanVideoMotShop(true, "ok", null, false, [new SpGanVideoKetQua("live", pid)], Array.Empty<SpGanVideoKetQua>(), Array.Empty<SpGanVideoKetQua>()));
        };

        var dongBoShops = new List<(string Login, bool CanDongBo)>();
        rig.Host.ThanDongBoVaDongShopDaTab = (_, shop, canDongBoHub, _) =>
        {
            lock (dongBoShops) dongBoShops.Add((shop.LoginName, canDongBoHub));
            return Task.FromResult((VePickerOk: true, SyncOk: true));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 1,
            soSpMoiTienTrinh: null);

        Assert.True(kq.Started);
        Assert.Contains("xong 2/2 shop", kq.Message ?? "");
        Assert.Equal(0, rig.Host.SoLanChepHoSoXem);
        Assert.Equal(0, rig.Host.SoLanTaoPhienWorker);
        Assert.Equal(1, rig.Host.SoLanTaoPhienXem);
        Assert.Equal([("shop.single", true)], dongBoShops);
        Assert.NotNull(bdkShop);
        Assert.Equal(["live:13001", "live:13002", "live:13003", "live:13004"], dsGoi);
        Assert.Equal(["live:13001", "live:13002", "live:13003", "live:13004"], bdkShop!.MangIdDaUpXong.ToArray());

        lock (cacBan)
        {
            var ban1Slot = cacBan.First(b => b.CacTienTrinh is { Count: 1 });
            Assert.Null(ban1Slot.CacTienTrinh![0].Nhan);
        }
    }

    [Fact]
    public async Task MidShop429_MoLaiSauChoNguoi_GiuNguyenMang2_ChiChayPhanConLaiCuaMang1_VaTabCuoiDot2DongBoHub()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("mid429@mail.com");
        rig.Chon(id);

        // Shop 1 dính 429 ở bước đếm để _so429LienTiepVideo == 1 -> Shop 2 dính 429 giữa chừng được phép ChoRoiThuLai ngay trong shop
        var shops = new[]
        {
            new ShopListItem("965", "Shop 429 Trước", "shop.pre429mid"),
            new ShopListItem("966", "Shop 429 Giữa Chừng", "shop.mid429"),
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var sp = TaoDanhSachSpPreplanned(6, 15001, "M4"); // live:15001 .. live:15006
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
            shop.LoginName == "shop.pre429mid"
                ? Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "Shopee giới hạn tần suất (HTTP 429)", "rate-limit", false),
                    "965",
                    DangGiuTabShop: false))
                : Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                    new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 966, ShopName: shop.ShopName),
                    "966",
                    DangGiuTabShop: true));

        BoDieuKhienSpGanVideo? bdkShop = null;
        rig.Host.KhiTaoBoDieuKhienSpChoTest = (_, bdk) => bdkShop = bdk;

        var soLanChoNguoi = 0;
        rig.Host.ChoNguoiTienTrinhChoTest = (_, _) =>
        {
            Interlocked.Increment(ref soLanChoNguoi);
            return Task.CompletedTask;
        };

        var chotDongBo = new List<(int ProfileSlot, int TabSlotDongBo, bool CanDongBoHub)>();
        rig.Host.KhiChotDongBoTrenTabCuoiChoTest = (p, t, _, canSync) =>
        {
            lock (chotDongBo) chotDongBo.Add((p, t, canSync));
        };

        var dsDot1Ok = new HashSet<string>(StringComparer.Ordinal);
        var baSpDot1Xong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var daPhat429 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dsDot2 = new List<string>();
        var dot2VaoCungLuc = 0;
        var dot2Du2Tab = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dot2Tab1Xong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var soDot2Tab1Xong = 0;

        rig.Host.ThanGanVideoTrenTab = async (_, tabSlot, _, itemIds, _, _, ct) =>
        {
            var idSp = Assert.Single(itemIds!);
            var pid = idSp[(idSp.IndexOf(':') + 1)..];

            if (Volatile.Read(ref soLanChoNguoi) == 0)
            {
                // Đợt 1: 3 SP đầu (15001, 15002, 15003) vào Mảng 2; các SP còn lại đợi đủ 3 SP rồi trả HTTP 429
                if (idSp is "live:15001" or "live:15002" or "live:15003")
                {
                    bool du3;
                    lock (dsDot1Ok) { dsDot1Ok.Add(idSp); du3 = dsDot1Ok.Count == 3; }
                    if (du3) baSpDot1Xong.TrySetResult();
                    return new KetQuaGanVideoMotShop(
                        true, "ok", null, false,
                        [new SpGanVideoKetQua("live", pid)],
                        Array.Empty<SpGanVideoKetQua>(),
                        Array.Empty<SpGanVideoKetQua>());
                }

                await baSpDot1Xong.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                // Chờ 3 ID đầu thực sự vào Mảng 2 trước khi trả 429 để đảm bảo trạng thái deterministic
                await XemRig.ChoAsync(() => bdkShop is not null && bdkShop.SoIdDaUpXong == 3);
                daPhat429.TrySetResult();
                return new KetQuaGanVideoMotShop(
                    false, "HTTP 429", "rate-limit", false,
                    Array.Empty<SpGanVideoKetQua>(),
                    Array.Empty<SpGanVideoKetQua>(),
                    Array.Empty<SpGanVideoKetQua>());
            }

            // Đợt 2 sau chờ nguội: phải chạy cùng lúc 2 tab và chỉ nhận 3 SP chưa có trong Mảng 2
            lock (dsDot2) dsDot2.Add(idSp);
            if (Interlocked.Increment(ref dot2VaoCungLuc) <= 2)
            {
                if (Volatile.Read(ref dot2VaoCungLuc) == 2)
                    dot2Du2Tab.TrySetResult();
                await dot2Du2Tab.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            }

            if (tabSlot == 2)
            {
                // Tab 2 giữ SP chậm để hoàn tất sau cùng trong đợt 2 (phải được bầu đồng bộ Hub!)
                await XemRig.ChoAsync(() => bdkShop is not null && bdkShop.SoIdDaUpXong == 5);
                await dot2Tab1Xong.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            }
            else
            {
                if (Interlocked.Increment(ref soDot2Tab1Xong) == 2)
                    dot2Tab1Xong.TrySetResult();
            }

            return new KetQuaGanVideoMotShop(
                true, "ok", null, false,
                [new SpGanVideoKetQua("live", pid)],
                Array.Empty<SpGanVideoKetQua>(),
                Array.Empty<SpGanVideoKetQua>());
        };

        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, canDongBoHub, _) =>
        {
            Assert.True(canDongBoHub);
            return Task.FromResult((VePickerOk: true, SyncOk: true));
        };

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 2,
            soSpMoiTienTrinh: null);

        Assert.True(kq.Started);
        Assert.Contains("xong 1/2 shop, lỗi 1", kq.Message ?? "");
        Assert.Equal(1, soLanChoNguoi);
        Assert.Equal(
            ["live:15004", "live:15005", "live:15006"],
            dsDot2.OrderBy(x => x).ToArray());
        Assert.DoesNotContain(dsDot2, x => x is "live:15001" or "live:15002" or "live:15003");
        Assert.NotNull(bdkShop);
        Assert.Equal(6, bdkShop!.MangIdDaUpXong.Count);
        Assert.Equal([(1, 2, true)], chotDongBo);
    }

    [Fact]
    public async Task NghiGiuaSpTrenTab_ChiNghiKhiSpGanThatVaConSpChuaLay_KhongNghiKhiSkipHoacSpCuoi()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sleep@mail.com");
        rig.Chon(id);

        var shops = new[] { new ShopListItem("971", "Shop Nghỉ", "shop.sleep") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        // 3 SP: SP 1 skip nhanh (đã có video), SP 2 gắn thật (còn SP 3 chờ -> phải nghỉ 10-20s), SP 3 gắn thật cuối cùng (hết SP -> không nghỉ)
        var sp = TaoDanhSachSpPreplanned(3, 14001, "SL");
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
            Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 971, ShopName: shop.ShopName),
                "971",
                DangGiuTabShop: true));

        var cacLanNghi = new List<TimeSpan>();
        rig.Host.NghiGiuaSpTrenTabDaTabChoTest = (_, _, _, thoiGian, _) =>
        {
            lock (cacLanNghi) cacLanNghi.Add(thoiGian);
            return Task.CompletedTask;
        };

        rig.Host.ThanGanVideoTrenTab = (_, _, _, itemIds, _, _, _) =>
        {
            var idSp = Assert.Single(itemIds!);
            var pid = idSp[(idSp.IndexOf(':') + 1)..];
            if (idSp == "live:14001")
            {
                return Task.FromResult(new KetQuaGanVideoMotShop(
                    true,
                    "đã có video",
                    null,
                    false,
                    Array.Empty<SpGanVideoKetQua>(),
                    Array.Empty<SpGanVideoKetQua>(),
                    [new SpGanVideoKetQua("live", pid, "đã có video")]));
            }

            return Task.FromResult(new KetQuaGanVideoMotShop(
                true,
                "gắn xong",
                null,
                false,
                [new SpGanVideoKetQua("live", pid)],
                Array.Empty<SpGanVideoKetQua>(),
                Array.Empty<SpGanVideoKetQua>()));
        };

        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, _, _) => Task.FromResult((VePickerOk: true, SyncOk: true));

        var kq = await ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 1,
            soSpMoiTienTrinh: null);

        Assert.True(kq.Started);
        var thoiGianNghi = Assert.Single(cacLanNghi);
        Assert.InRange(thoiGianNghi, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task NghiGiuaSpTrenTab_TabKhacHoanTatSpCuoi_HuyNgayGiacNghiCuaTabDangNgu()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("wakesleep@mail.com");
        rig.Chon(id);

        var shops = new[] { new ShopListItem("981", "Shop Đánh Thức", "shop.wake") };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));

        var sp = TaoDanhSachSpPreplanned(3, 16001, "WK");
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
            Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, sp, null, null, false, ShopIdNumeric: 981, ShopName: shop.ShopName),
                "981",
                DangGiuTabShop: true));

        var tab1DaVaoNgu = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tab1BiHuyNghi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var caHaiTabDaLaySpDau = 0;
        var choCaHaiLay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Host.NghiGiuaSpTrenTabDaTabChoTest = async (_, tabSlot, _, _, ctNghi) =>
        {
            if (tabSlot == 1)
            {
                tab1DaVaoNgu.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ctNghi);
                }
                catch (OperationCanceledException)
                {
                    tab1BiHuyNghi.TrySetResult();
                    throw;
                }
            }
        };

        rig.Host.ThanGanVideoTrenTab = async (_, tabSlot, _, itemIds, _, _, ct) =>
        {
            var idSp = Assert.Single(itemIds!);
            var pid = idSp[(idSp.IndexOf(':') + 1)..];
            if (Interlocked.Increment(ref caHaiTabDaLaySpDau) <= 2)
            {
                if (Volatile.Read(ref caHaiTabDaLaySpDau) == 2)
                    choCaHaiLay.TrySetResult();
                await choCaHaiLay.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            }

            if (tabSlot == 2 && idSp != "live:16003")
            {
                // Tab 2 đợi Tab 1 hoàn tất SP1 và rơi vào giấc nghỉ vô hạn trước khi chạy nốt SP2 & SP3
                await tab1DaVaoNgu.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            }

            return new KetQuaGanVideoMotShop(
                true, "ok", null, false,
                [new SpGanVideoKetQua("live", pid)],
                Array.Empty<SpGanVideoKetQua>(),
                Array.Empty<SpGanVideoKetQua>());
        };

        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, _, _) => Task.FromResult((VePickerOk: true, SyncOk: true));

        var chay = ((IAutoProductMan)rig.Host).RunAutoVideoAsync(
            id,
            onProgress: null,
            ct: CancellationToken.None,
            soTienTrinh: 1,
            soTabMoiShop: 2,
            soSpMoiTienTrinh: null);

        await tab1BiHuyNghi.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var kq = await chay.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(kq.Started);
        Assert.Contains("xong 1/1 shop", kq.Message ?? "");
    }
}
