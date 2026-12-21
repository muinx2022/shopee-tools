using System.Text.Json;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Gắn video trên phiên đang mở: không phóng lại Brave, khoá đếm = khoá gắn, đọc danh sách SP.
/// Cầu nối thật + extension giả, không Brave.
/// </summary>
public class GanVideoTrenPhienRigTests
{
    private const string MotShop =
        """[{"rowKey":"111","name":"Shop Một","login":"shop.mot"},""" +
        """{"rowKey":"222","name":"Shop Hai","login":"shop.hai"}]""";

    private const string Khoa = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void DocKetQuaGanVideo_DocDanhSachDaGanLoiBoQua()
    {
        var json = """{"ok":false,"tomTat":"còn lỗi","loai":"other","attachedItems":[{"kind":"live","productId":"1"}],"failedItems":[{"kind":"draft","productId":"2","reason":"timeout"}],"skippedItems":[{"kind":"live","productId":"3","reason":"đã có video"}]}""";
        var kq = OrdersBridgeSession.DocKetQuaGanVideoMotShop(json);
        Assert.False(kq.Ok);
        Assert.Equal("live:1", kq.DaGan[0].KhoaSp);
        Assert.Equal("draft:2", kq.LoiSp[0].KhoaSp);
        Assert.True(kq.BoQua[0].LaDaCoVideo);
        Assert.Equal("live:3", kq.BoQua[0].KhoaSp);
        Assert.True(kq.CoDanhSach);
    }

    [Fact]
    public void DocKetQuaGanVideo_ThieuDanhSach_CoDanhSachFalse()
    {
        var kq = OrdersBridgeSession.DocKetQuaGanVideoMotShop("""{"ok":true,"tomTat":"xong"}""");
        Assert.True(kq.Ok);
        Assert.False(kq.CoDanhSach);
        Assert.Empty(kq.DaGan);
        Assert.Empty(kq.BoQua);
    }

    [Fact]
    public void DocKetQuaGanVideo_DocUnverifiedItems()
    {
        var json = """{"ok":true,"tomTat":"xong","attachedItems":[],"failedItems":[],"skippedItems":[],"unverifiedItems":[{"kind":"draft","productId":"9","reason":"chưa xác minh"}]}""";
        var kq = OrdersBridgeSession.DocKetQuaGanVideoMotShop(json);
        Assert.True(kq.CoDanhSach);
        Assert.Equal("draft:9", kq.ChuaXacMinhSp[0].KhoaSp);
    }

    [Fact]
    public void DocDanhSachSpVideoList_ThieuItemsKhiOk_LaLoi()
    {
        var ds = OrdersBridgeSession.DocDanhSachSpVideoList("""{"ok":true,"tomTat":"xong"}""", out var ok, out var loi, out _);
        Assert.False(ok);
        Assert.Empty(ds);
        Assert.Contains("không trả danh sách", loi);
    }

    [Fact]
    public void TokenSellerAppCoNonce_KhongChiShopId()
    {
        var a = OrdersBridgeSession.TokenSellerAppCoNonce("111");
        var b = OrdersBridgeSession.TokenSellerAppCoNonce("111");
        Assert.StartsWith("111:", a);
        Assert.StartsWith("111:", b);
        Assert.NotEqual("111", a);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public async Task ChuanBiMotLan_DemVaGanHaiShop_KhongLaunchLai_CungKhoa()
    {
        await using var b = await Ban.DungAsync();
        var (shops, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);
        Assert.Equal(2, shops.Count);
        var lanPhong = b.Phien.LanPhongAppDriveKey.Count;
        Assert.Equal(1, lanPhong);
        Assert.Equal(Khoa, b.Phien.LanPhongAppDriveKey[0]);

        var shop1 = shops.First(s => s.ShopId == "111");
        var shop2 = shops.First(s => s.ShopId == "222");
        var guiGan = 0;

        b.TraLoi = (n, token, rig) =>
        {
            var goi = JsonDocument.Parse(b.GoiSellerApp[^1]).RootElement;
            var viec = goi.GetProperty("viec").GetString();
            Assert.Equal(Khoa, goi.GetProperty("khoa").GetString());
            if (viec == "videoList")
            {
                return rig.GuiAsync(new
                {
                    action = "pageData",
                    kind = "sellerAppKetQua",
                    token,
                    data = new { ok = true, viec = "videoList", tomTat = "Còn 1 SP", items = new[] { new { kind = "live", productId = token.StartsWith("111", StringComparison.Ordinal) ? "11" : "22" } } },
                });
            }
            return rig.GuiAsync(new
            {
                action = "pageData",
                kind = "sellerAppKetQua",
                token,
                data = new
                {
                    ok = true,
                    viec = "video",
                    tomTat = "Gắn video xong: gắn 1, lỗi 0, bỏ qua 0.",
                    attachedItems = new[] { new { kind = "live", productId = token.StartsWith("111", StringComparison.Ordinal) ? "11" : "22" } },
                    failedItems = Array.Empty<object>(),
                    skippedItems = Array.Empty<object>(),
                },
            });
        };

        var dem1 = await ChoAsync(b.Phien.DemSpGanVideoMotShopAsync(shop1, Khoa));
        Assert.True(dem1.Ok);
        Assert.Equal("11", dem1.Items[0].ProductId);
        Assert.StartsWith("111:", JsonDocument.Parse(b.GoiSellerApp[0]).RootElement.GetProperty("token").GetString());

        var gan1 = await ChoAsync(b.Phien.GanVideoMotShopTrenPhienDangMoAsync(
            shop1, Khoa, new[] { "live:11" }, khiDaGuiLenhGanVideo: () => guiGan++));
        Assert.True(gan1.Ok);
        Assert.Equal("live:11", gan1.DaGan[0].KhoaSp);
        Assert.Equal(1, guiGan);

        var dem2 = await ChoAsync(b.Phien.DemSpGanVideoMotShopAsync(shop2, Khoa));
        Assert.True(dem2.Ok);
        var gan2 = await ChoAsync(b.Phien.GanVideoMotShopTrenPhienDangMoAsync(shop2, Khoa, new[] { "live:22" }));
        Assert.True(gan2.Ok);

        Assert.Equal(lanPhong, b.Phien.LanPhongAppDriveKey.Count);
        Assert.All(b.Phien.LanPhongAppDriveKey, k => Assert.Equal(Khoa, k));
        Assert.Equal(4, b.GoiSellerApp.Count);
        Assert.All(b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement), g => Assert.Equal(Khoa, g.GetProperty("khoa").GetString()));
        Assert.DoesNotContain(b.HanhDong.SkipWhile(a => a != "sellerApp").Skip(1), a => a is "gotoSellerCentre" or "readShopList");
        Assert.True(b.Phien.KenhConSong);
    }

    [Fact]
    public async Task Worker_ChuanBiMotLan_GanHaiShop_LaunchMotLan()
    {
        await using var b = await Ban.DungAsync(LanCauNoi.XemWorker(2));
        var (_, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);
        Assert.Single(b.Phien.LanPhongAppDriveKey);

        b.TraLoi = (_, token, rig) => rig.GuiAsync(new
        {
            action = "pageData",
            kind = "sellerAppKetQua",
            token,
            data = new { ok = true, viec = "video", tomTat = "xong", attachedItems = new[] { new { kind = "live", productId = "1" } } },
        });

        var shop1 = new ShopListItem("111", "Shop Một", "shop.mot");
        var shop2 = new ShopListItem("222", "Shop Hai", "shop.hai");
        Assert.True((await ChoAsync(b.Phien.GanVideoMotShopTrenPhienDangMoAsync(shop1, Khoa, new[] { "live:1" }))).Ok);
        Assert.True((await ChoAsync(b.Phien.GanVideoMotShopTrenPhienDangMoAsync(shop2, Khoa, new[] { "live:1" }))).Ok);
        Assert.Single(b.Phien.LanPhongAppDriveKey);
        Assert.Equal(Khoa, b.Phien.LanPhongAppDriveKey[0]);
    }

    [Fact]
    public async Task Worker_ChayMotShopTrenPhienDangMo_HaiShopDongBo_LaunchMotLan()
    {
        await using var b = await Ban.DungAsync(LanCauNoi.XemWorker(1));
        var (_, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);
        Assert.Single(b.Phien.LanPhongAppDriveKey);

        b.TraLoi = (_, token, rig) => rig.GuiAsync(new
        {
            action = "pageData",
            kind = "sellerAppKetQua",
            token,
            data = new { ok = true, viec = "sync", tomTat = "đồng bộ xong" },
        });

        var shop1 = new ShopListItem("111", "Shop Một", "shop.mot");
        var shop2 = new ShopListItem("222", "Shop Hai", "shop.hai");

        var kq1 = await ChoAsync(b.Phien.ChayMotShopTrenPhienDangMoAsync(shop1, ViecQuanLySp.DongBo, Khoa));
        Assert.True(kq1.Mot.Ok);
        Assert.True(kq1.VePickerOk);

        var kq2 = await ChoAsync(b.Phien.ChayMotShopTrenPhienDangMoAsync(shop2, ViecQuanLySp.DongBo, Khoa));
        Assert.True(kq2.Mot.Ok);
        Assert.True(kq2.VePickerOk);

        Assert.Single(b.Phien.LanPhongAppDriveKey);
        Assert.Equal(2, b.Ext.Dem("closeShopTab"));
    }

    [Fact]
    public async Task DemSp_ThieuItems_KhongOk()
    {
        await using var b = await Ban.DungAsync();
        var (_, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);
        b.TraLoi = (_, token, rig) => rig.GuiAsync(new
        {
            action = "pageData",
            kind = "sellerAppKetQua",
            token,
            data = new { ok = true, viec = "videoList", tomTat = "Còn SP" },
        });
        var dem = await ChoAsync(b.Phien.DemSpGanVideoMotShopAsync(new ShopListItem("111", "Shop Một", "shop.mot"), Khoa));
        Assert.False(dem.Ok);
        Assert.Contains("không trả danh sách", dem.Loi);
    }

    [Fact]
    public async Task DemSp_ExtensionKhongNhanLenh_LoaiNoExt()
    {
        var cu = OrdersBridgeSession.HanNhanLenhQuanLySp;
        OrdersBridgeSession.HanNhanLenhQuanLySp = TimeSpan.FromMilliseconds(400);
        try
        {
            await using var b = await Ban.DungAsync();
            var (_, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
            Assert.Null(err);
            Assert.False(cap);
            b.TraLoi = (_, _, _) => Task.CompletedTask;
            var dem = await ChoAsync(b.Phien.DemSpGanVideoMotShopAsync(new ShopListItem("111", "Shop Một", "shop.mot"), Khoa), 15);
            Assert.False(dem.Ok);
            Assert.Equal("no-ext", dem.Loai);
            Assert.False(dem.Captcha);
        }
        finally { OrdersBridgeSession.HanNhanLenhQuanLySp = cu; }
    }

    [Fact]
    public async Task DemSp_SoLoiDoc_KhongOk()
    {
        await using var b = await Ban.DungAsync();
        var (_, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);
        b.TraLoi = (_, token, rig) => rig.GuiAsync(new
        {
            action = "pageData",
            kind = "sellerAppKetQua",
            token,
            data = new { ok = true, viec = "videoList", tomTat = "Còn 1 SP", items = new[] { new { kind = "live", productId = "11" } }, soLoiDoc = 2 },
        });
        var dem = await ChoAsync(b.Phien.DemSpGanVideoMotShopAsync(new ShopListItem("111", "Shop Một", "shop.mot"), Khoa));
        Assert.False(dem.Ok);
        Assert.Equal(2, dem.SoLoiDoc);
    }

    [Fact]
    public async Task KenhRot_NoiLaiTrong90s_KhongLaunchLai()
    {
        await using var b = await Ban.DungAsync();
        var (_, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);
        var lanPhong = b.Phien.LanPhongAppDriveKey.Count;
        Assert.Equal(1, lanPhong);
        Assert.True(b.Phien.KenhConSong);

        await b.Rig.NgatKetNoiAsync();
        Assert.False(b.Phien.KenhConSong);
        var cho = b.Phien.ChoKenhSongLaiAsync();
        await Task.Delay(200);
        await b.Rig.NoiLaiAsync();
        Assert.True(await ChoAsync(cho, 15));
        Assert.True(b.Phien.KenhConSong);
        Assert.Equal(lanPhong, b.Phien.LanPhongAppDriveKey.Count);

        await b.Ext.DisposeAsync();
        b.Ext = new VaoThangVongMotShopTests.GiaExtension(b.Rig);
        b.Ext.Chen = async (a, n, g) =>
        {
            if (a == "gotoSellerCentre") { await b.Rig.GuiAsync(new { action = "atSellerCentre" }); return true; }
            if (a == "sellerApp")
            {
                b.GoiSellerApp.Add(g.GetRawText());
                var token = g.GetProperty("token").GetString()!;
                await b.Rig.GuiAsync(new
                {
                    action = "pageData",
                    kind = "sellerAppKetQua",
                    token,
                    data = new { ok = true, viec = "videoList", tomTat = "Còn 1 SP", items = new[] { new { kind = "live", productId = "11" } } },
                });
                return true;
            }
            return false;
        };
        await Task.Delay(50);
        var dem = await ChoAsync(b.Phien.DemSpGanVideoMotShopAsync(new ShopListItem("111", "Shop Một", "shop.mot"), Khoa));
        Assert.True(dem.Ok);
        Assert.Equal("11", dem.Items[0].ProductId);
        Assert.Equal(lanPhong, b.Phien.LanPhongAppDriveKey.Count);
    }

    [Fact]
    public async Task VePickerLoi_CoVePickerOkFalse()
    {
        await using var b = await Ban.DungAsync();
        var (_, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);
        b.Ext.Chen = async (a, n, g) =>
        {
            if (a == "gotoSellerCentre") { await b.Rig.GuiAsync(new { action = "atSellerCentre" }); return true; }
            if (a == "sellerApp")
            {
                b.GoiSellerApp.Add(g.GetRawText());
                await b.Rig.GuiAsync(new
                {
                    action = "pageData",
                    kind = "sellerAppKetQua",
                    token = g.GetProperty("token").GetString(),
                    data = new { ok = true, viec = "video", tomTat = "xong", attachedItems = new[] { new { kind = "live", productId = "1" } }, failedItems = Array.Empty<object>(), skippedItems = Array.Empty<object>() },
                });
                return true;
            }
            if (a == "closeShopTab")
            {
                await b.Rig.GuiAsync(new { action = "shopTabClosed", ok = false });
                return true;
            }
            return false;
        };
        var gan = await ChoAsync(b.Phien.GanVideoMotShopTrenPhienDangMoAsync(
            new ShopListItem("111", "Shop Một", "shop.mot"), Khoa, new[] { "live:1" }), 40);
        Assert.True(gan.Ok);
        Assert.False(gan.VePickerOk);
        Assert.Equal(ShopFlowRunner.SoLanThuDongTabShop, b.Ext.Dem("closeShopTab"));
    }

    [Fact]
    public async Task DemSp_CoKhiXacMinhShop_ChoShopInfoOnDinhQua403Dau_VaGhiSpShopId()
    {
        await using var b = await Ban.DungAsync();
        b.Phien.TuyChonXacMinh = new XuLyDonShopee.Core.Services.MoShop.TuyChonXacMinhShop(
            TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(60));
        var (_, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);

        var lanDocShop = 0;
        b.Ext.Chen = async (a, n, g) =>
        {
            if (a == "gotoSellerCentre") { await b.Rig.GuiAsync(new { action = "atSellerCentre" }); return true; }
            if (a == "readSyncShop")
            {
                var tk = g.GetProperty("token").GetString()!;
                var lan = Interlocked.Increment(ref lanDocShop);
                if (lan == 1)
                    await b.Rig.GuiAsync(new { action = "pageData", kind = "productShop", token = tk, data = new { ok = false, loai = "403", error = "HTTP 403" } });
                else
                    await b.Rig.GuiAsync(new { action = "pageData", kind = "productShop", token = tk, data = new { ok = true, shopId = 111L, shopName = "Shop Một" } });
                return true;
            }
            if (a == "sellerApp")
            {
                b.GoiSellerApp.Add(g.GetRawText());
                var tk = g.GetProperty("token").GetString()!;
                await b.Rig.GuiAsync(new
                {
                    action = "pageData",
                    kind = "sellerAppKetQua",
                    token = tk,
                    data = new { ok = true, viec = "videoList", tomTat = "Còn 1 SP", items = new[] { new { kind = "live", productId = "11" } } },
                });
                return true;
            }
            return false;
        };

        string? xacMinhId = null;
        var dem = await ChoAsync(b.Phien.DemSpGanVideoMotShopAsync(
            new ShopListItem("111", "Shop Một", "shop.mot"),
            Khoa,
            khiXacMinhShop: (_, spId, _) => xacMinhId = spId));

        Assert.True(dem.Ok);
        Assert.Equal(3, lanDocShop); // lần 1 bị 403, lần 2+3 khớp 111 liên tiếp → mới gửi videoList
        Assert.Equal("111", xacMinhId);
        Assert.Equal("111", JsonDocument.Parse(b.GoiSellerApp[0]).RootElement.GetProperty("shopId").GetString());
    }

    [Fact]
    public async Task DemSpVaGanVideo_Gap403ShopInfoLanDau_DongTabMoLaiMotLanVaThanhCong()
    {
        await using var b = await Ban.DungAsync();
        var choList = new List<TimeSpan>();
        b.Phien.ChoNguoiQuanLySpChoTest = (ts, _) => { choList.Add(ts); return Task.CompletedTask; };
        var (_, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);

        var lanDem = 0;
        var lanGan = 0;
        var guiMocGan = 0;
        b.TraLoi = (_, token, rig) =>
        {
            var goi = JsonDocument.Parse(b.GoiSellerApp[^1]).RootElement;
            var viec = goi.GetProperty("viec").GetString();
            if (viec == "videoList")
            {
                if (Interlocked.Increment(ref lanDem) == 1)
                {
                    return rig.GuiAsync(new
                    {
                        action = "pageData",
                        kind = "sellerAppKetQua",
                        token,
                        data = new { ok = false, viec = "videoList", loai = "other", tomTat = "lỗi gọi Shopee / app: HTTP 403 [lệnh: /api/selleraccount/shop_info/]" },
                    });
                }
                return rig.GuiAsync(new
                {
                    action = "pageData",
                    kind = "sellerAppKetQua",
                    token,
                    data = new { ok = true, viec = "videoList", tomTat = "Còn 1 SP", items = new[] { new { kind = "live", productId = "11" } } },
                });
            }

            Assert.True(goi.GetProperty("skipSync").GetBoolean());
            if (Interlocked.Increment(ref lanGan) == 1)
            {
                return rig.GuiAsync(new
                {
                    action = "pageData",
                    kind = "sellerAppKetQua",
                    token,
                    data = new { ok = false, viec = "video", loai = "other", tomTat = "lỗi gọi Shopee / app: HTTP 403 [lệnh: /api/selleraccount/shop_info/]" },
                });
            }
            return rig.GuiAsync(new
            {
                action = "pageData",
                kind = "sellerAppKetQua",
                token,
                data = new
                {
                    ok = true,
                    viec = "video",
                    tomTat = "Gắn video xong: gắn 1, lỗi 0, bỏ qua 0.",
                    attachedItems = new[] { new { kind = "live", productId = "11" } },
                    failedItems = Array.Empty<object>(),
                    skippedItems = Array.Empty<object>(),
                },
            });
        };

        var shop = new ShopListItem("111", "Zhaha store", "zhaha.store");
        var dem = await ChoAsync(b.Phien.DemSpGanVideoMotShopAsync(shop, Khoa));
        Assert.True(dem.Ok);
        Assert.Equal(2, lanDem);

        var gan = await ChoAsync(b.Phien.GanVideoMotShopTrenPhienDangMoAsync(
            shop, Khoa, new[] { "live:11" },
            khiDaGuiLenhGanVideo: () => Interlocked.Increment(ref guiMocGan),
            skipSync: true));
        Assert.True(gan.Ok);
        Assert.Equal(2, lanGan);
        Assert.Equal(1, guiMocGan); // callback mở tiến trình sau chỉ bắn đúng 1 lần dù có mở lại tab
        Assert.Equal(2, choList.Count);
        Assert.Equal(4, b.Ext.Dem("openShopDetail"));
        Assert.Equal(4, b.Ext.Dem("closeShopTab"));
    }

    [Fact]
    public async Task DocShopQuanLySp_CompleteFalseLan1_TuDocLaiDuBonShop()
    {
        var cu = OrdersBridgeSession.ChoThuLaiDocShopThieu;
        OrdersBridgeSession.ChoThuLaiDocShopThieu = TimeSpan.Zero;
        try
        {
            const string haiShop =
                """[{"rowKey":"1","name":"Shop 1","login":"s1"},{"rowKey":"2","name":"Shop 2","login":"s2"}]""";
            const string bonShop =
                """[{"rowKey":"1","name":"Shop 1","login":"s1"},{"rowKey":"2","name":"Shop 2","login":"s2"},{"rowKey":"3","name":"Shop 3","login":"s3"},{"rowKey":"4","name":"Shop 4","login":"s4"}]""";

            await using var b1 = await Ban.DungAsync();
            var lan1 = 0;
            var cuChen1 = b1.Ext.Chen!;
            b1.Ext.Chen = async (a, n, g) =>
            {
                if (a == "readShopList")
                {
                    var thu = ++lan1;
                    await b1.Rig.GuiAsync(new
                    {
                        action = "pageData",
                        kind = "shopList",
                        data = thu == 1 ? haiShop : bonShop,
                        complete = thu >= 2,
                    });
                    return true;
                }
                return await cuChen1(a, n, g);
            };
            var (shops1, err1, cap1) = await ChoAsync(b1.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
            Assert.Null(err1);
            Assert.False(cap1);
            Assert.Equal(2, lan1);
            Assert.True(b1.Phien.DanhSachShopDayDu);
            Assert.Equal(["1", "2", "3", "4"], shops1.Select(s => s.ShopId).ToArray());

            await using var b2 = await Ban.DungAsync();
            var lan2 = 0;
            var cuChen2 = b2.Ext.Chen!;
            b2.Ext.Chen = async (a, n, g) =>
            {
                if (a == "readShopList")
                {
                    var thu = ++lan2;
                    await b2.Rig.GuiAsync(new
                    {
                        action = "pageData",
                        kind = "shopList",
                        data = thu == 1 ? haiShop : bonShop,
                        complete = thu >= 2,
                    });
                    return true;
                }
                return await cuChen2(a, n, g);
            };
            var kq = await ChoAsync(b2.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));
            Assert.Equal(2, lan2);
            Assert.True(b2.Phien.DanhSachShopDayDu);
            Assert.Equal(4, kq.TongShop);
            Assert.Equal(["s1", "s2", "s3", "s4"], kq.Shops.Select(s => s.ShopLogin).ToArray());
        }
        finally
        {
            OrdersBridgeSession.ChoThuLaiDocShopThieu = cu;
        }
    }

    [Fact]
    public async Task DocShopQuanLySp_CaBaLanCompleteFalse_GopKhongTrung_GiuCompleteFalse()
    {
        var cu = OrdersBridgeSession.ChoThuLaiDocShopThieu;
        OrdersBridgeSession.ChoThuLaiDocShopThieu = TimeSpan.Zero;
        try
        {
            var cacTrang = new[]
            {
                """[{"rowKey":"1","name":"Shop 1","login":"s1"},{"rowKey":"2","name":"Shop 2","login":"s2"}]""",
                """[{"rowKey":"2","name":"Shop 2","login":"s2"},{"rowKey":"3","name":"Shop 3","login":"s3"}]""",
                """[{"rowKey":"1","name":"Shop 1","login":"s1"},{"rowKey":"3","name":"Shop 3","login":"s3"}]""",
            };
            await using var b = await Ban.DungAsync();
            var lan = 0;
            var cuChen = b.Ext.Chen!;
            b.Ext.Chen = async (a, n, g) =>
            {
                if (a == "readShopList")
                {
                    var idx = Math.Min(lan++, cacTrang.Length - 1);
                    await b.Rig.GuiAsync(new
                    {
                        action = "pageData",
                        kind = "shopList",
                        data = cacTrang[idx],
                        complete = false,
                    });
                    return true;
                }
                return await cuChen(a, n, g);
            };

            var (shops, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
            Assert.Null(err);
            Assert.False(cap);
            Assert.Equal(3, lan);
            Assert.False(b.Phien.DanhSachShopDayDu);
            Assert.Equal(["1", "2", "3"], shops.Select(s => s.ShopId).ToArray());
        }
        finally
        {
            OrdersBridgeSession.ChoThuLaiDocShopThieu = cu;
        }
    }

    [Fact]
    public async Task DocShopQuanLySp_Lan1CompleteFalse_Lan2LoiFault_Giu2ShopVaCompleteFalse()
    {
        var cu = OrdersBridgeSession.ChoThuLaiDocShopThieu;
        OrdersBridgeSession.ChoThuLaiDocShopThieu = TimeSpan.Zero;
        try
        {
            const string haiShop =
                """[{"rowKey":"1","name":"Shop 1","login":"s1"},{"rowKey":"2","name":"Shop 2","login":"s2"}]""";
            await using var b = await Ban.DungAsync();
            var lan = 0;
            var cuChen = b.Ext.Chen!;
            b.Ext.Chen = async (a, n, g) =>
            {
                if (a == "readShopList")
                {
                    if (++lan == 1)
                    {
                        await b.Rig.GuiAsync(new
                        {
                            action = "pageData",
                            kind = "shopList",
                            data = haiShop,
                            complete = false,
                        });
                    }
                    else
                    {
                        await b.Rig.GuiAsync(new { action = "error", message = "tab picker bị đóng" });
                    }
                    return true;
                }
                return await cuChen(a, n, g);
            };

            var (shops, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
            Assert.Null(err);
            Assert.False(cap);
            Assert.Equal(2, lan);
            Assert.False(b.Phien.DanhSachShopDayDu);
            Assert.Equal(["1", "2"], shops.Select(s => s.ShopId).ToArray());
        }
        finally
        {
            OrdersBridgeSession.ChoThuLaiDocShopThieu = cu;
        }
    }

    [Fact]
    public void DocDanhSachSpVideoList_DocDuVideoJobVaMetadata_TuongThichJsonCu()
    {
        var jsonMoi = """
            {
              "ok": true,
              "shopId": 999,
              "shopName": "Shop Mới",
              "totalLiveCount": 25,
              "skippedCount": 23,
              "soLoiDoc": 0,
              "items": [
                { "kind": "live", "productId": "101", "sku": "SKU-1", "name": "Áo thun", "itemIdGoc": 777001, "bytes": 4096, "durationSec": 11.2 },
                { "kind": "draft", "productId": "102", "sku": "SKU-2", "name": "Quần jean", "itemIdGoc": "777002", "bytes": "8192" }
              ]
            }
            """;
        var dsMoi = OrdersBridgeSession.DocDanhSachSpVideoList(
            jsonMoi, out var ok, out var loi, out var loai, out var soLoiDoc,
            out var shopIdNumeric, out var shopName, out var tongLive, out var soBoQua);
        Assert.True(ok);
        Assert.Null(loi);
        Assert.Null(loai);
        Assert.Equal(0, soLoiDoc);
        Assert.Equal(999, shopIdNumeric);
        Assert.Equal("Shop Mới", shopName);
        Assert.Equal(25, tongLive);
        Assert.Equal(23, soBoQua);
        Assert.Equal(2, dsMoi.Count);
        Assert.True(dsMoi[0].CoDuLieuPreplanned);
        Assert.Equal("SKU-1", dsMoi[0].Sku);
        Assert.Equal(777001, dsMoi[0].ItemIdGoc);
        Assert.Equal(4096, dsMoi[0].Bytes);
        Assert.Equal(11.2, dsMoi[0].DurationSec);
        Assert.True(dsMoi[1].CoDuLieuPreplanned);
        Assert.Equal(777002, dsMoi[1].ItemIdGoc);
        Assert.Equal(8192, dsMoi[1].Bytes);

        // JSON cũ chỉ có { kind, productId } vẫn đọc bình thường và CoDuLieuPreplanned = false
        var jsonCu = """{ "ok": true, "items": [ { "kind": "live", "productId": "55" } ] }""";
        var dsCu = OrdersBridgeSession.DocDanhSachSpVideoList(
            jsonCu, out var okCu, out _, out _, out _,
            out var sidCu, out var snCu, out var liveCu, out var skipCu);
        Assert.True(okCu);
        Assert.Null(sidCu);
        Assert.Null(snCu);
        Assert.Null(liveCu);
        Assert.Null(skipCu);
        Assert.Single(dsCu);
        Assert.Equal("55", dsCu[0].ProductId);
        Assert.False(dsCu[0].CoDuLieuPreplanned);
    }

    [Fact]
    public async Task GanVideoMotShop_GuiDungPayloadPreplannedQuaWebSocket()
    {
        await using var b = await Ban.DungAsync();
        var (shops, err, cap) = await ChoAsync(b.Phien.ChuanBiVaDocShopQuanLySpAsync(Ban.Login(), Khoa, false));
        Assert.Null(err);
        Assert.False(cap);
        var shop = shops[0];
        var preplanned = new KeHoachGanVideoPreplanned(
            111,
            shop.ShopName,
            new[] { new SpCanGanVideo("live", "11", "SKU-11", "SP 11", 55511, 2048, 12.5) });

        var gan = await ChoAsync(b.Phien.GanVideoMotShopTrenPhienDangMoAsync(
            shop, Khoa, new[] { "live:11" }, skipSync: true, preplanned: preplanned));
        Assert.True(gan.Ok);
        var goi = JsonDocument.Parse(b.GoiSellerApp[^1]).RootElement;
        Assert.True(goi.GetProperty("skipSync").GetBoolean());
        var pp = goi.GetProperty("preplanned");
        Assert.Equal(111, pp.GetProperty("shopId").GetInt64());
        var item = pp.GetProperty("items")[0];
        Assert.Equal("live", item.GetProperty("kind").GetString());
        Assert.Equal(11, item.GetProperty("productId").GetInt64());
        Assert.Equal("SKU-11", item.GetProperty("sku").GetString());
        Assert.Equal(55511, item.GetProperty("itemIdGoc").GetInt64());
        Assert.Equal(2048, item.GetProperty("bytes").GetInt64());
        Assert.Equal(12.5, item.GetProperty("durationSec").GetDouble());

        // Quá 30 MB hoặc sai kiểu => CoDuLieuPreplanned = false
        Assert.False(new SpCanGanVideo("live", "11", "SKU-11", "SP", 55511, SpCanGanVideo.TranBytesVideoPreplanned + 1).CoDuLieuPreplanned);
        Assert.False(new SpCanGanVideo("other", "11", "SKU-11", "SP", 55511, 1024).CoDuLieuPreplanned);
        Assert.False(new SpCanGanVideo("live", "11", "SKU-11", "SP", 55511, 1024, double.NaN).CoDuLieuPreplanned);
        Assert.False(new SpCanGanVideo("live", "11", "SKU-11", "SP", SpCanGanVideo.MaxSafeJsInt + 1, 1024).CoDuLieuPreplanned);

        // Lệch shopId với shop_info đã xác minh => bỏ preplanned, giữ đường itemIds
        b.Phien.TuyChonXacMinh = new XuLyDonShopee.Core.Services.MoShop.TuyChonXacMinhShop(
            TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(60));
        var chenCu = b.Ext.Chen;
        b.Ext.Chen = async (a, n, g) =>
        {
            if (a == "readSyncShop")
            {
                var tk = g.GetProperty("token").GetString()!;
                await b.Rig.GuiAsync(new { action = "pageData", kind = "productShop", token = tk, data = new { ok = true, shopId = 111L, shopName = "Shop Một" } });
                return true;
            }
            return chenCu is not null && await chenCu(a, n, g);
        };
        var preplannedLech = new KeHoachGanVideoPreplanned(
            999,
            shop.ShopName,
            new[] { new SpCanGanVideo("live", "11", "SKU-11", "SP 11", 55511, 2048, 12.5) });
        var ganLech = await ChoAsync(b.Phien.GanVideoMotShopTrenPhienDangMoAsync(
            shop, Khoa, new[] { "live:11" },
            khiXacMinhShop: (_, _, _) => { },
            preplanned: preplannedLech));
        Assert.True(ganLech.Ok);
        var goiLech = JsonDocument.Parse(b.GoiSellerApp[^1]).RootElement;
        Assert.Equal("111", goiLech.GetProperty("shopId").GetString());
        Assert.False(goiLech.TryGetProperty("preplanned", out _));
        Assert.Equal("live:11", goiLech.GetProperty("itemIds")[0].GetString());
    }

    private static async Task<T> ChoAsync<T>(Task<T> t, int giay = 20)
    {
        var xong = await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(giay)));
        Assert.True(xong == t, "không kết thúc trong hạn test");
        return await t;
    }

    private sealed class Ban : IAsyncDisposable
    {
        public BridgeTestRig Rig = null!;
        public VaoThangVongMotShopTests.GiaExtension Ext = null!;
        public OrdersBridgeSession Phien = null!;
        public string ThuMuc = null!;
        public List<string> GoiSellerApp { get; } = new();
        public Func<int, string, BridgeTestRig, Task> TraLoi { get; set; } = null!;

        public static async Task<Ban> DungAsync(LanCauNoi? lan = null)
        {
            var b = new Ban();
            b.Rig = await BridgeTestRig.StartAsync();
            b.Ext = new VaoThangVongMotShopTests.GiaExtension(b.Rig);
            b.Ext.DanhSachShop.Clear();
            b.Ext.DanhSachShop.Add(MotShop);
            b.TraLoi = (_, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "video", tomTat = "xong" } });
            b.Ext.Chen = async (a, n, g) =>
            {
                if (a == "gotoSellerCentre") { await b.Rig.GuiAsync(new { action = "atSellerCentre" }); return true; }
                if (a == "sellerApp")
                {
                    b.GoiSellerApp.Add(g.GetRawText());
                    await b.TraLoi(n, g.GetProperty("token").GetString()!, b.Rig);
                    return true;
                }
                return false;
            };
            b.ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_ganvd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(b.ThuMuc);
            b.Phien = new OrdersBridgeSession(
                userDataDir: Path.Combine(b.ThuMuc, "profiles", "9-brave"), log: b.Rig.Log, invoiceDir: Path.Combine(b.ThuMuc, "phieu"), province: "Thanh Hóa",
                layCauHinhHub: () => throw new InvalidOperationException("hook cấu hình Hub KHÔNG được gọi qua seam test"),
                lan: lan ?? LanCauNoi.Xem);
            b.Phien.DungChoTest(b.Rig.Channel,
                launcher: url => { _ = b.Rig.GuiAsync(new { action = "ready" }); return null; },
                nghi: _ => Task.CompletedTask);
            return b;
        }

        public static OrdersLoginParams Login() => new("tk.a", "", null, null, KieuDangNhap.Subaccount, null);

        public IReadOnlyList<string> HanhDong => Ext.Actions.ToList();

        public async ValueTask DisposeAsync()
        {
            await Ext.DisposeAsync();
            try { Phien.Dispose(); } catch { }
            await Rig.DisposeAsync();
            try { Directory.Delete(ThuMuc, true); } catch { }
        }
    }
}
