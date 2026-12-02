using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>VÒNG NỀN THẬT của <see cref="AccountSession"/></b> (kiểu vào thẳng, qua <c>DungPhienChoTest</c> — không Brave, cổng loopback trống, không nghỉ 1 phút / 15–25 giây thật) với bước "Đồng bộ SP ĐỌC DẦN" nối dây.
/// Hai vòng liên tiếp, mỗi vòng một rig + một extension giả + MỘT <see cref="DongBoSanPhamVong"/> riêng:
/// <list type="bullet">
/// <item><b>bỏ nối dây</b> (<c>duocDongBoSp: null</c> hoặc <c>viecKeTiepSp</c>/<c>nhanKetQuaViecSp</c> thiếu ở <c>AccountSession</c>) ⇒ extension KHÔNG nhận lệnh đọc ⇒ test đỏ;</item>
/// <item><b>dựng <see cref="DongBoSanPhamVong"/> NGOÀI vòng <c>while</c></b> ⇒ cờ tắt-hết-vòng của vòng 1 (429) kẹt sang vòng 2 ⇒ vòng 2 không đọc ⇒ test đỏ;</item>
/// <item><b>bỏ <c>KetThucVong()</c></b> ở <c>AccountSession</c> ⇒ phanh không bao giờ ghi nhận "vòng sạch" ⇒ test đỏ.</item>
/// </list>
/// </summary>
public class DocDanVongNenTests
{
    private const string Email = "TK.Moi";
    private const long ShopId = 1843718137;

    private sealed class Ban : IAsyncDisposable
    {
        public string ThuMuc = null!;
        public AppServices Services = null!;
        public long Id;
        public AccountSession Phien = null!;
        public readonly List<BridgeTestRig> Rigs = new();
        public readonly List<VaoThangVongMotShopTests.GiaExtension> Exts = new();
        public readonly List<PhanDaySanPham> Day = new();
        public readonly List<TimeSpan> NghiViec = new();
        public int SoNghi;
        public readonly ShopeeGia Shopee = new() { ShopId = ShopId, Ten = Email };
        public Func<int, Func<BridgeTestRig, Func<string, int, JsonElement, Task<bool>>>> Kich = _ => _ => (_, _, _) => Task.FromResult(false);

        public static Task<Ban> DungAsync(int soSp = 400)
        {
            var b = new Ban();
            b.ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_dn_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(b.ThuMuc);
            b.Services = new AppServices(Path.Combine(b.ThuMuc, "test.db"));
            b.Services.Accounts.Insert(new Account { Email = Email, Password = "", KieuDangNhap = KieuDangNhap.VaoThang });
            b.Id = b.Services.Accounts.GetAll().Single().Id;
            b.Services.Results.UpsertShopsTheoKieu(b.Id, new[] { new ShopListItem(ShopId.ToString(), "Shop A", Email) }, KieuDangNhap.VaoThang);
            b.Services.Results.DatSpBat(b.Id, Email, true);                       // PHẢI tick: chưa tick thì không request Shopee nào
            for (var i = 1; i <= soSp; i++) { b.Shopee.Them(i); }
            var hub = new HubGia(b.Shopee.Dh);
            hub.Gan(b.Services, () => "https://hub.test");
            var goc = b.Services.DaySanPhamLenHub!;
            b.Services.DaySanPhamLenHub = (s, p, ct) => { lock (b.Day) { b.Day.Add(p); } return goc(s, p, ct); };

            b.Phien = new AccountSession(b.Id, b.Services)
            {
                // MỖI vòng (mỗi lần AccountSession dựng OrdersBridgeSession mới) một rig + một extension giả riêng — bridge.Dispose() cuối vòng đóng kênh của rig cũ.
                DungPhienChoTest = bridge =>
                {
                    var rig = BridgeTestRig.StartAsync().GetAwaiter().GetResult();
                    var ext = new VaoThangVongMotShopTests.GiaExtension(rig);
                    var soVong = b.Rigs.Count;
                    ext.Chen = b.Kich(soVong)(rig);
                    lock (b.Rigs) { b.Rigs.Add(rig); b.Exts.Add(ext); }
                    bridge.DungChoTest(rig.Channel,
                        launcher: url => { _ = rig.GuiAsync(new { action = "ready" }); return null; },
                        nghi: ct => Task.CompletedTask);
                    bridge.FlowChoTest.NghiGiuaViecSp = (d, ct) => { lock (b.NghiViec) { b.NghiViec.Add(d); } return Task.CompletedTask; };   // KHÔNG ngủ 15–25 giây thật
                },
                NghiGiuaVongChoTest = (ts, ct) =>
                {
                    var n = Interlocked.Increment(ref b.SoNghi);
                    return n < 2 ? Task.CompletedTask : Task.Delay(Timeout.Infinite, ct);   // nghỉ sau vòng 1 = đi tiếp ngay; sau vòng 2 = đứng chờ test dừng
                },
            };
            return Task.FromResult(b);
        }

        public async ValueTask DisposeAsync()
        {
            try { await Phien.StopAsync(); } catch { }
            foreach (var e in Exts) { await e.DisposeAsync(); }
            foreach (var r in Rigs) { await r.DisposeAsync(); }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(ThuMuc, true); } catch { }
        }
    }

    private static async Task Tra(BridgeTestRig rig, string kind, string token, string data)
        => await rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"" + kind + "\",\"token\":\"" + token + "\",\"data\":" + data + "}");

    /// <summary>Kịch bản extension: trả lời bằng <see cref="ShopeeGia"/>; <paramref name="chan429"/> = mọi trang đều 429.</summary>
    private static Func<BridgeTestRig, Func<string, int, JsonElement, Task<bool>>> KichBan(Ban b, bool chan429 = false, bool imLangTrang = false)
        => rig => async (action, lan, goc) =>
        {
            var token = goc.TryGetProperty("token", out var t) ? t.GetString() : null;
            switch (action)
            {
                case "readSyncShop":
                    await Tra(rig, "productShop", token!, "{\"ok\":true,\"shopId\":" + ShopId + ",\"shopName\":\"" + Email + "\"}");
                    return true;
                case "readProductPage":
                    if (imLangTrang) { return true; }
                    if (chan429) { await Tra(rig, "productPage", token!, "{\"ok\":false,\"loai\":\"429\",\"error\":\"HTTP 429\"}"); return true; }
                    var c = goc.TryGetProperty("cursor", out var cc) && cc.ValueKind == JsonValueKind.String ? cc.GetString() : null;
                    var sz = goc.TryGetProperty("size", out var zz) && zz.ValueKind == JsonValueKind.Number ? zz.GetInt32() : 0;
                    await Tra(rig, "productPage", token!, DocDanRigTests_DataTrang(b.Shopee.DocTrang(new ViecTrangSp("live", c, 1, sz))));
                    return true;
            }

            return false;
        };

    private static string DocDanRigTests_DataTrang(KetQuaTrangSp t)
        => "{\"ok\":true,\"items\":" + JsonSerializer.Serialize(t.Items.Select(i => new { itemId = i.ItemId, name = i.Name, parentSku = i.ParentSku, status = i.Status, priceMin = i.PriceMin, priceMax = i.PriceMax, stock = i.Stock }))
           + ",\"next\":" + (t.Tiep is null ? "null" : JsonSerializer.Serialize(t.Tiep)) + ",\"pageInfo\":\"{}\",\"total\":" + t.Total + ",\"size\":" + t.Size + ",\"soDong\":" + t.SoDong + ",\"soKhongDocDuoc\":0,\"soThieuKhoaSku\":0}";

    private static async Task ChoAsync(Func<bool> dieuKien, int giay = 40)
    {
        var han = DateTime.UtcNow.AddSeconds(giay);
        while (DateTime.UtcNow < han && !dieuKien()) { await Task.Delay(25); }
        Assert.True(dieuKien(), "quá hạn chờ điều kiện");
    }

    private static string[] HanhDong(VaoThangVongMotShopTests.GiaExtension e) => e.Actions.ToArray();

    [Fact]
    public async Task HaiVongNen_BuocDocDanChay_VongMoiDungDoiTuongMoi_429CuaVong1KhongKetSangVong2_PhanhBenQuaVong()
    {
        await using var b = await Ban.DungAsync();
        b.Services.Results.DatYeuCauDongBoSp(b.Id, "MA1");                    // yêu cầu của nút: bỏ qua khoảng chờ 24 giờ sau lần thử thất bại của lượt MỚI
        // Vòng 1: Shopee trả 429 ở trang đầu. Vòng 2: đọc được — nhưng phanh (BỀN trong DB) đã hạ K về 1.
        b.Kich = soVong => soVong == 0 ? KichBan(b, chan429: true) : KichBan(b);

        await b.Phien.StartAsync();
        await ChoAsync(() => b.SoNghi >= 2);

        Assert.Equal(2, b.Exts.Count);
        // Vòng 1: bước đọc SP nằm SAU trả hàng và TRƯỚC khi đóng tab; 429 ở việc ĐẦU ⇒ không có shop_info cuối, không request nào nữa.
        Assert.Equal(
            new[] { "gotoSellerHome", "readShopList", "openShopDetail", "readToShip", "syncOrders", "readReturnRequests", "readProductCount", "readSyncShop", "readProductPage", "closeShopTab" },
            HanhDong(b.Exts[0]));
        // Vòng 2: cờ tắt-hết-vòng là CỦA TỪNG VÒNG ⇒ vẫn đọc (đột biến "dựng ngoài while" đỏ ở đây); K = 1 ⇒ ĐÚNG MỘT trang.
        Assert.Equal(
            new[] { "gotoSellerHome", "readShopList", "openShopDetail", "readToShip", "syncOrders", "readReturnRequests", "readProductCount", "readSyncShop", "readProductPage", "readSyncShop", "closeShopTab" },
            HanhDong(b.Exts[1]));
        // Vòng 1 ghi phanh (K = 1, 429 một vòng) và vòng 2 SẠCH ⇒ KetThucVong ghi nhận: số vòng 429 liên tiếp về 0, vòng sạch +1, K vẫn 1 (cần 3 vòng sạch mới tăng) — đột biến "bỏ KetThucVong" đỏ ở đây.
        await ChoAsync(() => b.Services.Results.GetPhanh(b.Id)!.VongSach == 1, giay: 20);
        var phanh = b.Services.Results.GetPhanh(b.Id)!;
        Assert.Equal(1, phanh.TrangMoiLuot);
        Assert.Equal(0, phanh.Vong429LienTiep);
        lock (b.Day) { Assert.Single(b.Day); Assert.False(b.Day[0].Final); Assert.Equal(48, b.Day[0].Items.Count); }   // một phần tạm của vòng 2 (1 trang), không chốt
        Assert.Equal(1, b.Services.Results.GetTienDoDocDan(b.Id, Email)!.SoTrang);
    }

    [Fact]
    public async Task VongNen_KhongTickShopNao_KhongGuiLenhDocSp_ChuoiLenhNhuTruoc()
    {
        await using var b = await Ban.DungAsync();
        b.Services.Results.DatSpBat(b.Id, Email, false);
        b.Kich = _ => KichBan(b);

        await b.Phien.StartAsync();
        await ChoAsync(() => b.SoNghi >= 2);

        Assert.All(b.Exts, e => Assert.Equal(
            new[] { "gotoSellerHome", "readShopList", "openShopDetail", "readToShip", "syncOrders", "readReturnRequests", "readProductCount", "closeShopTab" }, HanhDong(e)));
        Assert.Equal(0, b.Shopee.SoTrang + b.Shopee.SoShop);
    }

    /// <summary>
    /// <b>T4.</b> Người dùng bấm Dừng GIỮA lượt ghé, trên vòng nền THẬT của <see cref="AccountSession"/>: cờ "đang đồng bộ…" phải hạ và lần thử phải được HOÀN, yêu cầu của nút còn nguyên.
    /// Đột biến <c>huyDongBoSp: null</c> ở <c>AccountSession</c> ⇒ cờ kẹt mãi và lần thử bị trừ ⇒ test đỏ.
    /// </summary>
    [Fact]
    public async Task T4_DungGiuaLuotGhe_VongNenThat_CoUiHa_LanThuHoan_YeuCauGiuNguyen()
    {
        await using var b = await Ban.DungAsync();
        b.Services.Results.DatYeuCauDongBoSp(b.Id, "MA1");
        var su = new List<(string Nhan, bool Dang)>();
        b.Services.ShopSpSyncChanged += (_, nhan, dang) => { lock (su) { su.Add((nhan, dang)); } };
        b.Kich = _ => KichBan(b, imLangTrang: true);                              // extension "đang đọc trang", người dùng bấm Dừng

        await b.Phien.StartAsync();
        await ChoAsync(() => b.Exts.Count > 0 && b.Exts[0].Actions.Contains("readProductPage"), giay: 20);
        lock (su) { Assert.True(su.Any(x => x.Dang), "lượt ghé phải đang mở (cờ 'đang đồng bộ…' bật) trước khi Dừng"); }

        await b.Phien.StopAsync();

        await ChoAsync(() => { lock (su) { return su.Count > 0 && !su[^1].Dang; } }, giay: 8);
        var d = b.Services.Results.GetDongBoSp(b.Id, Email)!;
        Assert.Null(d.SpSyncThuAt);                                   // lần thử HOÀN
        Assert.Equal(0, d.SpYeuCauLan);
        Assert.Equal("MA1", d.SpYeuCau);                              // yêu cầu của nút còn nguyên
        Assert.Null(d.SpSyncLoi);
        Assert.Equal(0, d.SpSyncLanLoi);
        Assert.Null(b.Services.Results.GetTienDoDocDan(b.Id, Email));
        lock (su) { Assert.False(su[^1].Dang); }                      // cờ UI hạ
    }
}
