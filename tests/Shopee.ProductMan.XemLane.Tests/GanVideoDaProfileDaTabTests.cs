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

        // Shop 1: 9 SP chia 3+3+3 trên đúng 3 tabSlot = 1, 2, 3 chạy đồng thời
        Assert.True(shop1Du3TabDongThoi.Task.IsCompletedSuccessfully);
        var loS1 = loTheoShop["shop.1"];
        Assert.Equal(3, loS1.Count);
        Assert.Equal([1, 2, 3], loS1.Select(x => x.TabSlot).OrderBy(x => x).ToArray());
        Assert.Equal([3, 3, 3], loS1.Select(x => x.Ids.Count).ToArray());

        // Shop 2: 0 SP -> không gắn lô nào, không đồng bộ Hub
        Assert.False(loTheoShop.ContainsKey("shop.2"));
        Assert.DoesNotContain(dongBoGoi, x => x.ShopLogin == "shop.2" && x.CanDongBoHub);

        // Shop 3: 5 SP chia 2+2+1 trên 3 tab
        var loS3 = loTheoShop["shop.3"];
        Assert.Equal(3, loS3.Count);
        Assert.Equal([1, 2, 3], loS3.Select(x => x.TabSlot).OrderBy(x => x).ToArray());
        Assert.Equal([2, 2, 1], loS3.Select(x => x.Ids.Count).OrderByDescending(x => x).ToArray());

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
            Assert.Equal(2, ids.Count); // 8 SP với L = 2 => đúng 4 lô × 2 SP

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

        // Mỗi shop chạy trên đúng 1 profile riêng, 4 lô × 2 SP, tối đa 3 tab đồng thời, đồng bộ Hub đúng 1 lần cuối
        Assert.Single(profileTheoShop["shop.alpha"]);
        Assert.Single(profileTheoShop["shop.beta"]);
        Assert.NotEqual(profileTheoShop["shop.alpha"].Single(), profileTheoShop["shop.beta"].Single());
        Assert.Equal(4, soLoTheoShop["shop.alpha"]);
        Assert.Equal(4, soLoTheoShop["shop.beta"]);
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
            // 3 lô gốc (2+2+2) + 1 lần giao lại đúng phần dư ["live:9004"], tất cả đều chạy TRƯỚC khi đồng bộ Hub cuối!
            Assert.Equal(4, lichSuLo.Count);
            Assert.All(lichSuLo, x => Assert.True(x.TruocDongBo, "mọi lần giao lại phải hoàn tất trước bước đồng bộ Hub cuối shop"));
            Assert.Equal(["live:9004"], lichSuLo[^1].Ids);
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
            soSpMoiTienTrinh: 1);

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
}
