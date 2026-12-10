using System;
using System.Collections.Concurrent;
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
/// <b>Bước "Đồng bộ SP ĐỌC DẦN" qua CẦU NỐI THẬT</b> (<see cref="BridgeTestRig"/> — cổng loopback trống, KHÔNG 47821) với <see cref="OrdersBridgeSession.RunAllShopsAsync"/> THẬT (subaccount, hai shop) +
/// <see cref="ShopFlowRunner"/> thật + <see cref="DongBoSanPhamVong"/> thật + Hub giả + Seller Centre giả. Khoá hợp đồng gói tin (token mỗi việc, <c>readSyncShop</c> → K việc → <c>readSyncShop</c>),
/// nhịp nghỉ 15–25 giây TRƯỚC mỗi việc (đồng hồ / độ trễ tiêm — KHÔNG ngủ thật), ngân sách thời gian TRỪ vào quãng nghỉ giữa shop, và ràng buộc "đường xử đơn là chính": mọi kết cục lỗi đều KHÔNG làm shop hỏng,
/// KHÔNG đổi cờ captcha, KHÔNG sinh gói <c>error</c>, gói muộn của shop trước không lọt sang shop sau.
/// </summary>
public class DocDanRigTests
{
    private const string Shops2 = """[{"rowKey":"111","name":"Shop Một","login":"shop.mot"},{"rowKey":"222","name":"Shop Hai","login":"shop.hai"}]""";
    private const string S1 = "shop.mot";
    private const string S2 = "shop.hai";

    private sealed class Ban : IAsyncDisposable
    {
        public BridgeTestRig Rig = null!;
        public VaoThangVongMotShopTests.GiaExtension Ext = null!;
        public OrdersBridgeSession Phien = null!;
        public GheKit Kit = null!;
        public DongBoSanPhamVong Vong = null!;
        public readonly Dictionary<string, ShopeeGia> TheoRow = new();
        public ShopeeGia? Hien;
        public readonly List<TimeSpan> NghiViec = new();
        public readonly List<string> KhiMoShop = new();
        public string ThuMuc = null!;
        public Func<string, int, JsonElement, Task<bool>>? ChenThem;

        public static async Task<Ban> DungAsync(int soShop = 2, bool noiDay = true, int soSp = 400, TimeSpan? nghiToiThieu = null, TimeSpan? nghiToiDa = null, int k = 3)
        {
            var b = new Ban();
            b.Kit = new GheKit();
            b.Rig = await BridgeTestRig.StartAsync();
            b.Ext = new VaoThangVongMotShopTests.GiaExtension(b.Rig);
            b.ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_dd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(b.ThuMuc);
            var danhSach = soShop == 2 ? Shops2 : """[{"rowKey":"111","name":"Shop Một","login":"shop.mot"}]""";
            b.Ext.DanhSachShop.Clear();
            b.Ext.DanhSachShop.Add(danhSach);
            foreach (var (row, login, id) in new[] { ("111", S1, 777111L), ("222", S2, 777222L) }.Take(soShop))
            {
                var s = new ShopeeGia { Dh = b.Kit.Dh, ShopId = id, Ten = login };
                for (var i = 1; i <= soSp; i++) { s.Them(id * 1000 + i); }
                b.TheoRow[row] = s;
            }

            b.Kit.Shops(true, new[] { S1, S2 }.Take(soShop).ToArray());
            b.Kit.Sv.Settings.SetSpTrangMoiLuot(k);
            b.Vong = b.Kit.Vong();
            b.Phien = new OrdersBridgeSession(
                userDataDir: Path.Combine(b.ThuMuc, "profiles", "9-brave"),
                log: b.Rig.Log,
                invoiceDir: Path.Combine(b.ThuMuc, "phieu"),
                province: "Thanh Hóa",
                syncCallback: (shopId, shopLogin, orders, ct) => Task.CompletedTask,
                onShopListRead: shops => b.Kit.Sv.Results.UpsertShopsTheoKieu(b.Kit.Acc, shops, KieuDangNhap.Subaccount),
                duocDongBoSp: noiDay ? b.Vong.DuocDongBoAsync : null,
                ketThucGheSp: noiDay ? b.Vong.KetThucGheAsync : null,
                xacMinhShopSp: noiDay ? b.Vong.XacMinhShopAsync : null,
                huyDongBoSp: noiDay ? b.Vong.HuyAsync : null,
                viecKeTiepSp: noiDay ? b.Vong.ViecKeTiepAsync : null,
                nhanKetQuaViecSp: noiDay ? b.Vong.NhanKetQuaViecAsync : null);
            b.Phien.DungChoTest(b.Rig.Channel,
                launcher: url => { _ = b.Rig.GuiAsync(new { action = "ready" }); return null; },
                nghi: ct => Task.CompletedTask);
            b.Phien.DungQuangNghiChoTest(nghiToiThieu ?? TimeSpan.FromMinutes(3), nghiToiDa ?? TimeSpan.FromMinutes(5), new Random(5));
            var flow = b.Phien.FlowChoTest;
            flow.DongHoGhe = b.Kit.Dh.Utc;
            flow.RngGhe = new Random(11);
            flow.NghiGiuaViecSp = (d, ct) => { lock (b.NghiViec) { b.NghiViec.Add(d); } b.Kit.Dh.Tien(d); return Task.CompletedTask; };
            b.Ext.Chen = b.XuLy;
            return b;
        }

        private static string Items(KetQuaTrangSp t)
            => JsonSerializer.Serialize(t.Items.Select(i => new { itemId = i.ItemId, name = i.Name, parentSku = i.ParentSku, status = i.Status, priceMin = i.PriceMin, priceMax = i.PriceMax, stock = i.Stock }));

        public static string DataTrang(KetQuaTrangSp t)
            => t.Ok
                ? "{\"ok\":true,\"items\":" + Items(t) + ",\"next\":" + (t.Tiep is null ? "null" : JsonSerializer.Serialize(t.Tiep)) + ",\"pageInfo\":\"{}\",\"total\":" + (t.Total?.ToString() ?? "null")
                  + ",\"size\":" + t.Size + ",\"soDong\":" + t.SoDong + ",\"soKhongDocDuoc\":" + t.SoKhongDocDuoc + ",\"soThieuKhoaSku\":" + t.SoThieuKhoaSku + "}"
                : "{\"ok\":false,\"loai\":\"" + t.Loai + "\",\"error\":\"" + t.Loi + "\"}";

        private async Task Tra(string kind, string token, string data) => await TraGoi(kind, token, data);

        public async Task TraGoi(string kind, string token, string data)
            => await Rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"" + kind + "\",\"token\":\"" + token + "\",\"data\":" + data + "}");

        public Task TraLoi429(JsonElement goc)
            => TraGoi(goc.GetProperty("action").GetString() == "checkProduct" ? "productCheck" : "productPage", goc.GetProperty("token").GetString()!,
                "{\"ok\":false,\"loai\":\"429\",\"error\":\"HTTP 429\"}");

        private async Task<bool> XuLy(string action, int lan, JsonElement goc)
        {
            if (ChenThem is not null && await ChenThem(action, lan, goc)) { return true; }
            switch (action)
            {
                case "openShopDetail":
                    var row = goc.TryGetProperty("shopId", out var sid) ? sid.GetString() : null;
                    if (row is not null && TheoRow.TryGetValue(row, out var sh)) { Hien = sh; lock (KhiMoShop) { KhiMoShop.Add(row); } }
                    return false;
                case "readSyncShop":
                {
                    var r = Hien!.DocShop();
                    await Tra("productShop", goc.GetProperty("token").GetString()!,
                        r.Ok ? "{\"ok\":true,\"shopId\":" + r.ShopId + ",\"shopName\":\"" + r.ShopName + "\"}" : "{\"ok\":false,\"loai\":\"" + r.Loai + "\",\"error\":\"" + r.Loi + "\"}");
                    return true;
                }

                case "readProductPage":
                {
                    var list = goc.GetProperty("list").GetString()!;
                    var cursor = goc.TryGetProperty("cursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                    var page = goc.TryGetProperty("page", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 1;
                    var size = goc.TryGetProperty("size", out var z) && z.ValueKind == JsonValueKind.Number ? z.GetInt32() : 0;
                    var kq = Hien!.DocTrang(new ViecTrangSp(list, cursor, page, size));
                    await Tra("productPage", goc.GetProperty("token").GetString()!, DataTrang(kq));
                    return true;
                }

                case "checkProduct":
                {
                    var kq = Hien!.Kiem(new ViecKiemSp(goc.GetProperty("itemId").GetInt64(), goc.GetProperty("isDraft").GetBoolean(), false));
                    await Tra("productCheck", goc.GetProperty("token").GetString()!,
                        kq.Ok ? "{\"ok\":true,\"ton\":" + (kq.Ton is null ? "null" : kq.Ton.Value ? "true" : "false") + ",\"code\":" + (kq.Code?.ToString() ?? "null") + "}" : "{\"ok\":false,\"loai\":\"" + kq.Loai + "\",\"error\":\"" + kq.Loi + "\"}");
                    return true;
                }

                case "cancelSyncProducts":
                    return true;
                case "gotoSellerCentre":
                    await Rig.GuiAsync(new { action = "atSellerCentre" });
                    return true;
            }

            return false;
        }

        public string[] Actions => Ext.Actions.ToArray();

        public async ValueTask DisposeAsync()
        {
            await Ext.DisposeAsync();
            try { Phien.Dispose(); } catch { }
            await Rig.DisposeAsync();
            Kit.Dispose();
            try { Directory.Delete(ThuMuc, true); } catch { }
        }
    }

    private static async Task ChoActionAsync(Ban b, string action, int giay = 8)
    {
        var han = DateTime.UtcNow.AddSeconds(giay);
        while (DateTime.UtcNow < han && !b.Actions.Contains(action)) { await Task.Delay(15); }
        Assert.Contains(action, b.Actions);
    }

    private static OrdersLoginParams Login() => new("sub.a", "mk", null, null);

    private static readonly string[] KhungShop = { "openShopDetail", "readToShip", "syncOrders", "readProductCount", "closeShopTab" };

    // ═════════════════════════ chuỗi lệnh ═════════════════════════

    [Fact]
    public async Task ChuoiLenh_KhongNoiDay_YHetTruoc_KhongCoLenhDongBoSp()
    {
        await using var b = await Ban.DungAsync(noiDay: false);
        var kq = await b.Phien.RunAllShopsAsync(Login());
        Assert.Equal(2, kq.ShopsDone);
        Assert.DoesNotContain(b.Actions, a => a is "readSyncShop" or "readProductPage" or "checkProduct" or "cancelSyncProducts" or "syncProducts");
        Assert.Equal(new[] { "gotoSellerCentre", "readShopList", "openShopDetail", "readToShip", "syncOrders", "readProductCount", "closeShopTab", "openShopDetail", "readToShip", "syncOrders", "readProductCount", "closeShopTab" }, b.Actions);
    }

    [Fact]
    public async Task ChuoiLenh_KhongShopNaoTick_YHetTruoc_VaKhongMotYeuCauShopeeNao()
    {
        await using var b = await Ban.DungAsync();
        b.Kit.Sv.Results.DatSpBatTatCa(b.Kit.Acc, false);
        await b.Phien.RunAllShopsAsync(Login());
        Assert.DoesNotContain(b.Actions, a => a is "readSyncShop" or "readProductPage" or "checkProduct");
        Assert.All(b.TheoRow.Values, s => Assert.Equal(0, s.SoShop + s.SoTrang + s.SoKiem));
    }

    [Fact]
    public async Task ChuoiLenh_MoiShop_DoiTraHang_RoiReadSyncShop_KViecTrang_ReadSyncShopCuoi_RoiCloseShopTab()
    {
        await using var b = await Ban.DungAsync();
        var kq = await b.Phien.RunAllShopsAsync(Login());
        Assert.Equal(2, kq.ShopsDone);
        Assert.Null(kq.Error);
        var mot = new[] { "openShopDetail", "readToShip", "syncOrders", "readProductCount", "readSyncShop", "readProductPage", "readProductPage", "readProductPage", "readSyncShop", "closeShopTab" };
        Assert.Equal(new[] { "gotoSellerCentre", "readShopList" }.Concat(mot).Concat(mot).ToArray(), b.Actions);
        // MỖI lệnh đọc mang MỘT token riêng (gói lạc lượt bị lọc theo token).
        var token = b.Ext.Goi.Select(g => JsonDocument.Parse(g).RootElement).Where(r => r.TryGetProperty("token", out _)).Select(r => r.GetProperty("token").GetString()!).ToList();
        Assert.Equal(10, token.Count);
        Assert.Equal(10, token.Distinct().Count());
        // Trang đầu live không con trỏ, không size; trang sau mang con trỏ + size đã chốt.
        var trang = b.Ext.Goi.Select(g => JsonDocument.Parse(g).RootElement).Where(r => r.GetProperty("action").GetString() == "readProductPage").Take(3).ToList();
        Assert.Equal("live", trang[0].GetProperty("list").GetString());
        Assert.False(trang[0].TryGetProperty("cursor", out var c0) && c0.ValueKind != JsonValueKind.Null);   // trang đầu: không con trỏ
        Assert.False(trang[0].TryGetProperty("size", out var z0) && z0.ValueKind != JsonValueKind.Null);     // chưa biết cỡ ⇒ extension tự thử 48 → 12
        Assert.StartsWith("c48@", trang[1].GetProperty("cursor").GetString());
        Assert.Equal(48, trang[1].GetProperty("size").GetInt32());
        // DB: mỗi shop MỘT phần tạm, 144 SP, tiến độ pha live.
        foreach (var s in new[] { S1, S2 })
        {
            Assert.Equal(3, b.Kit.TienDo(s)!.SoTrang);
            Assert.Equal(144, b.Kit.Sv.Results.DemDaThay(b.Kit.Acc, s));
        }

        Assert.Equal(2, b.Kit.Hub.Dem("sync"));
    }

    [Fact]
    public async Task NhipNghi_15Den25Giay_TruocMoiViec_KeCaViecDau_KhongTruocShopInfo()
    {
        await using var b = await Ban.DungAsync(soShop: 1);
        await b.Phien.RunAllShopsAsync(Login());
        Assert.Equal(3, b.NghiViec.Count);                                // đúng MỘT lần nghỉ trước MỖI việc (3 việc), kể cả việc đầu
        Assert.All(b.NghiViec, d => Assert.InRange(d.TotalSeconds, 15, 25));
        Assert.True(b.NghiViec.Distinct().Count() > 1, "khoảng nghỉ phải NGẪU NHIÊN, không cố định");
        // Thứ tự nghỉ ↔ lệnh: không có lần nghỉ nào trước shop_info (hai readSyncShop nằm ngoài nhịp nghỉ).
        Assert.Equal(2, b.Ext.Actions.Count(a => a == "readSyncShop"));
    }

    [Fact]
    public async Task NganSach_ThoiGianLuotGheTruVaoQuangNghiGiuaShop_SanBaMuoiGiay_KhongDaiHonQuangDaBoc()
    {
        await using var b = await Ban.DungAsync(nghiToiThieu: TimeSpan.FromMinutes(3), nghiToiDa: TimeSpan.FromMinutes(5));
        await b.Phien.RunAllShopsAsync(Login());
        var tongNghiViecShop1 = b.NghiViec.Take(3).Aggregate(TimeSpan.Zero, (a, d) => a + d);
        var nghi = b.Phien.LanNghiCuoi!.Value;
        Assert.InRange(nghi.DaBoc.TotalSeconds, 180, 300);
        Assert.InRange(Math.Abs((DocDanSp.NghiConLai(nghi.DaBoc, tongNghiViecShop1) - nghi.ThatSu).TotalMilliseconds), 0, 1500);   // + vài ms đồng hồ giả của các thao tác Hub, và (vòng sửa 3, D2) độ trễ mạng 20–420 ms của MỖI lệnh sync / chốt của Hub giả (≤ 3 lệnh trong lượt ghé)
        Assert.True(nghi.ThatSu <= nghi.DaBoc);                           // không dài hơn trước
        Assert.True(nghi.ThatSu >= TimeSpan.FromSeconds(30));             // sàn 30 giây
        Assert.True(nghi.DaBoc - nghi.ThatSu >= TimeSpan.FromSeconds(45), "thời gian 3 việc (≥ 45 giây) phải được TRỪ");
    }

    [Theory]
    [InlineData(60, 120, 3)]      // D10 ĐỔI (luật cũ: nghỉ tối thiểu 60 giây ⇒ ngân sách 30 giây ⇒ chỉ MỘT việc): nay ngân sách = max(nghỉ − 30, 150) = 150 giây ⇒ đủ 3 việc
    [InlineData(180, 300, 3)]     // 3 phút ⇒ ngân sách 150 giây ⇒ đủ 3 việc
    [InlineData(40, 80, 3)]       // D10 ĐỔI (luật cũ: ngân sách 10 giây ⇒ KHÔNG mở lượt ghé nào, kể cả không readSyncShop): nay 150 giây ⇒ 3 việc
    public async Task NganSach_VoiQuangNghiToiThieuKhacNhau_SoViecDungLuat(int nghiMin, int nghiMax, int soViecShop1)
    {
        await using var b = await Ban.DungAsync(nghiToiThieu: TimeSpan.FromSeconds(nghiMin), nghiToiDa: TimeSpan.FromSeconds(nghiMax));
        var kq = await b.Phien.RunAllShopsAsync(Login());
        Assert.Equal(2, kq.ShopsDone);
        var a = b.Actions;
        var shop1 = a.Skip(2).TakeWhile((x, i) => !(x == "closeShopTab")).ToArray();
        Assert.Equal(soViecShop1, shop1.Count(x => x == "readProductPage"));
        if (soViecShop1 == 0) { Assert.DoesNotContain("readSyncShop", shop1); }
        // KHÔNG BAO GIỜ một lần nghỉ giữa shop nào ngắn hơn 30 giây trừ khi quãng đã bốc đã ngắn hơn.
        var n = b.Phien.LanNghiCuoi!.Value;
        Assert.True(n.ThatSu >= TimeSpan.FromSeconds(30) || n.ThatSu == n.DaBoc);
        Assert.True(n.ThatSu <= n.DaBoc);
    }

    /// <summary>
    /// Vòng sửa 3, D10: nghỉ giữa shop do app đặt nên được nới khi đồng bộ SP cần. Shop 1 (KHÔNG phải cuối vòng) ở pha ĐỐI CHIẾU với nghỉ chỉ 60–120 giây: luật cũ cho ngân sách (nghỉ tối thiểu − 30) = 30 giây &lt;
    /// <see cref="DocDanSp.NganSachToiThieuPhaKiem"/> ⇒ lượt ghé không mở, shop không bao giờ kiểm được SP nghi vấn. Nay ngân sách 150 giây ⇒ runner gửi <c>checkProduct</c> (đối chứng + SP + đối chứng).
    /// </summary>
    [Theory]
    [InlineData(60, 120)]
    [InlineData(90, 120)]
    public async Task D10_NghiNgan60Den120Giay_ShopKhongPhaiCuoiVong_VanMoLuotKiemODoiChieu(int nghiMin, int nghiMax)
    {
        await using var b = await Ban.DungAsync(soShop: 2, soSp: 60, nghiToiThieu: TimeSpan.FromSeconds(nghiMin), nghiToiDa: TimeSpan.FromSeconds(nghiMax), k: 3);
        var s1 = b.TheoRow["111"];
        b.Kit.Hub.ProductManChot(s1.ShopId, s1);                                                            // Hub giữ đủ 60 SP của shop 1
        b.Kit.Dh.Tien(TimeSpan.FromHours(1));
        foreach (var i in new[] { 7, 8, 9 }) { s1.Xoa(s1.ShopId * 1000 + i); }                              // 3 SP bị xoá thật trên Shopee ⇒ nghi vấn
        var now = b.Kit.Dh.Now;
        var tienDo = DocDanSp.LuotMoi(S1, s1.ShopId.ToString(), b.Kit.HubUrl, now) with { Pha = DocDanSp.PhaDoiChieu, SoGhe = 6, TotalLive = 57, TotalDraft = 0 };
        b.Kit.Sv.Results.LuuGheSp(b.Kit.Acc, tienDo, true, s1.Live.Select(s => (s.Id, "live")).ToList(), null, now);   // lượt đọc dở đã thấy hết SP còn lại, chờ kiểm 3 SP nghi vấn

        var kq = await b.Phien.RunAllShopsAsync(Login());

        Assert.Equal(2, kq.ShopsDone);
        var shop1 = b.Actions.Skip(2).TakeWhile(x => x != "closeShopTab").ToArray();
        Assert.True(shop1.Count(x => x == "checkProduct") >= 3, "shop 1 phải kiểm: đối chứng + SP + đối chứng; thực: " + string.Join(",", shop1));
        Assert.Equal(0, shop1.Count(x => x == "readProductPage"));                                          // pha đối chiếu: không đọc trang nào
    }

    /// <summary>
    /// D10: quãng nghỉ thật = <c>max(30 giây, quãng bốc − đã dùng)</c>; lượt ghé dùng quá (bốc − 30 giây) thì nghỉ sàn 30 giây và LOG nói rõ vòng bị NỚI bao nhiêu. Nghỉ 60 giây, lượt ghé 3 việc (≥ 45 giây nghỉ việc) ⇒ vượt.
    /// </summary>
    [Fact]
    public async Task D10_LuotGheDungQuaBocTru30_NghiSan30Giay_LogNoiRoNoiQuangNghi()
    {
        await using var b = await Ban.DungAsync(soShop: 2, nghiToiThieu: TimeSpan.FromSeconds(60), nghiToiDa: TimeSpan.FromSeconds(60));
        await b.Phien.RunAllShopsAsync(Login());
        var tongNghiViec = b.NghiViec.Take(3).Aggregate(TimeSpan.Zero, (a, d) => a + d);
        var nghi = b.Phien.LanNghiCuoi!.Value;
        Assert.Equal(TimeSpan.FromSeconds(60), nghi.DaBoc);
        Assert.True(tongNghiViec > TimeSpan.FromSeconds(30), "lượt ghé phải dùng quá 60 − 30 giây để ca này có nghĩa");
        Assert.Equal(TimeSpan.FromSeconds(30), nghi.ThatSu);                                                // max(30, 60 − dùng) = sàn 30 giây
        Assert.Equal(DocDanSp.NghiConLai(nghi.DaBoc, tongNghiViec), nghi.ThatSu);
        Assert.Contains(b.Rig.Logs, l => l.Contains("NỚI quãng nghỉ") && l.Contains("vòng check đơn dài thêm"));
    }

    /// <summary>D10: lượt ghé dùng ít hơn (bốc − 30 giây) thì nghỉ = bốc − dùng và KHÔNG có log nới.</summary>
    [Fact]
    public async Task D10_LuotGheDungItHonBocTru30_NghiBangBocTruDaDung_KhongLogNoi()
    {
        await using var b = await Ban.DungAsync(soShop: 2, nghiToiThieu: TimeSpan.FromMinutes(5), nghiToiDa: TimeSpan.FromMinutes(5));
        await b.Phien.RunAllShopsAsync(Login());
        var tongNghiViec = b.NghiViec.Take(3).Aggregate(TimeSpan.Zero, (a, d) => a + d);
        var nghi = b.Phien.LanNghiCuoi!.Value;
        Assert.InRange(Math.Abs((nghi.ThatSu - (nghi.DaBoc - tongNghiViec)).TotalMilliseconds), 0, 1500);   // + độ trễ Hub giả
        Assert.True(nghi.ThatSu > TimeSpan.FromSeconds(30));
        Assert.DoesNotContain(b.Rig.Logs, l => l.Contains("NỚI quãng nghỉ"));
    }

    [Fact]
    public async Task NganSach_ShopCuoiVong_Tran120Giay_KhongVuotKeCaKhiKLa5()
    {
        await using var b = await Ban.DungAsync(soShop: 1, k: 5, nghiToiThieu: TimeSpan.FromMinutes(3));
        var t0 = b.Kit.Dh.Now;
        await b.Phien.RunAllShopsAsync(Login());
        var dung = b.Kit.Dh.Now - t0;
        Assert.True(dung <= TimeSpan.FromSeconds(120), "lượt ghé của shop cuối dùng " + dung.TotalSeconds + "s");
        var soTrang = b.Ext.Actions.Count(a => a == "readProductPage");
        Assert.InRange(soTrang, 3, 5);
    }

    // ═════════════════════════ lỗi / lọc gói / không bao giờ error ═════════════════════════

    private static void KhongError(Ban b) => Assert.DoesNotContain(b.Rig.Logs, l => l.Contains("Extension báo lỗi") && !l.Contains("giả"));

    [Fact]
    public async Task L429_ODauViecThuHai_KhongGuiThemRequestNao_ShopVanXong_ShopSauKhongDocSp_NhungVanCheckDon()
    {
        await using var b = await Ban.DungAsync();
        var lanTrang = 0;
        b.ChenThem = async (a, lan, g) =>
        {
            if (a == "readProductPage" && ++lanTrang == 2)
            {
                await b.TraLoi429(g);
                return true;
            }

            return false;
        };
        var kq = await b.Phien.RunAllShopsAsync(Login());
        Assert.Equal(2, kq.ShopsDone);                                   // shop 1 vẫn "xong", shop 2 vẫn được check đơn
        var a = b.Actions;
        Assert.Equal(new[] { "readSyncShop", "readProductPage", "readProductPage", "closeShopTab" }, a.SkipWhile(x => x != "readSyncShop").TakeWhile(x => x != "openShopDetail").ToArray());
        // shop 2: có syncOrders nhưng KHÔNG một lệnh đọc SP nào.
        var shop2 = a.SkipWhile(x => x != "closeShopTab").Skip(1).ToArray();
        Assert.Contains("syncOrders", shop2);
        Assert.DoesNotContain("readSyncShop", shop2);
        Assert.DoesNotContain("readProductPage", shop2);
        Assert.Equal(0, b.Kit.Hub.Dem("sync"));                          // dữ liệu lượt ghé bỏ
        KhongError(b);
    }

    [Fact]
    public async Task GoiMuonCuaShop1_LotVaoShop2_BiLocTheoToken_Shop2NhanDungGoiCuaMinh()
    {
        await using var b = await Ban.DungAsync(k: 1);
        b.Phien.FlowChoTest.HanChoDocTrang = TimeSpan.FromMilliseconds(400);
        var giu = new List<(string Token, string Data)>();
        var lanTrang = 0;
        b.ChenThem = async (a, lan, g) =>
        {
            if (a == "readProductPage" && ++lanTrang == 1)
            {
                // Shop 1: extension TRẢ MUỘN (sau khi runner đã bỏ cuộc) — gói giữ lại, phát vào lúc shop 2 đang chờ readSyncShop.
                var kq = b.Hien!.DocTrang(new ViecTrangSp("live", null, 1, 0));
                lock (giu) { giu.Add((g.GetProperty("token").GetString()!, Ban.DataTrang(kq))); }
                return true;
            }

            if (a == "readSyncShop" && b.Hien!.ShopId == 777222)
            {
                foreach (var (t, d) in giu.ToArray()) { await b.TraGoi("productPage", t, d); }
                return false;   // rồi để mặc định trả lời shop_info thật cho shop 2
            }

            return false;
        };
        var kq2 = await b.Phien.RunAllShopsAsync(Login());
        Assert.Equal(2, kq2.ShopsDone);
        Assert.True(b.Rig.CoLog("BỎ gói productPage lạc lượt") || b.Rig.CoLog("BỎ gói"), "gói muộn phải bị lọc theo token");
        Assert.Equal(1, b.Kit.TienDo(S2)!.SoGhe);                       // shop 2 đọc bình thường
        Assert.Equal(48, b.Kit.Sv.Results.DemDaThay(b.Kit.Acc, S2));
        KhongError(b);
    }

    [Fact]
    public async Task ExtensionBaoError_ChangBiFault_NhungShopVanXong_KhongNem()
    {
        await using var b = await Ban.DungAsync();
        var lan = 0;
        b.ChenThem = async (a, l, g) =>
        {
            if (a == "readProductPage" && ++lan == 1) { await b.Rig.GuiAsync(new { action = "error", message = "lỗi giả của extension" }); return true; }
            return false;
        };
        var kq = await b.Phien.RunAllShopsAsync(Login());
        Assert.Equal(2, kq.ShopsDone);
        Assert.Null(kq.Error);
        Assert.NotNull(b.Kit.D(S1).SpSyncLoi);
        Assert.Null(b.Kit.TienDo(S1));                                   // lượt MỚI hỏng giữa chừng ⇒ chưa lưu vị trí nào
    }

    [Fact]
    public async Task CaptchaGiuaLucDocSp_CoVeNhuTruocBuoc_VongKhongDung_Shop2VanXong()
    {
        await using var b = await Ban.DungAsync();
        var lan = 0;
        b.ChenThem = async (a, l, g) =>
        {
            if (a == "readProductPage" && ++lan == 1) { await b.Rig.GuiAsync(new { action = "captcha", message = "verify" }); return true; }
            return false;
        };
        var kq = await b.Phien.RunAllShopsAsync(Login());
        // Captcha ở bước PHỤ này KHÔNG được dừng cả vòng: cờ trả về như trước bước, hai shop đều xong.
        Assert.False(kq.Captcha);
        Assert.Equal(2, kq.ShopsDone);
        Assert.NotNull(b.Kit.D(S1).SpSyncLoi);
    }

    [Fact]
    public async Task NguoiDungDungKhiDangChoTrang_NemOperationCanceled_GuiCancelSyncProducts_HoanLanThu()
    {
        await using var b = await Ban.DungAsync();
        using var cts = new CancellationTokenSource();
        b.ChenThem = (a, l, g) =>
        {
            if (a == "readProductPage") { cts.Cancel(); return Task.FromResult(true); }   // extension "đang đọc", người dùng bấm Dừng
            return Task.FromResult(false);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b.Phien.RunAllShopsAsync(Login(), cts.Token));
        await ChoActionAsync(b, "cancelSyncProducts");                   // lệnh huỷ best-effort tới extension (bất đồng bộ — chờ vòng đọc lệnh của extension giả thấy nó)
        Assert.Null(b.Kit.D(S1).SpSyncThuAt);                            // lần thử HOÀN
        Assert.Null(b.Kit.D(S1).SpSyncLoi);
        Assert.False(b.Vong.CoLuotDangMo);
    }

    [Fact]
    public async Task ExtensionImLang_RunnerCatDungHan_ShopVanXong_LuotDuocDongBangLoi()
    {
        await using var b = await Ban.DungAsync(k: 2);
        b.Phien.FlowChoTest.HanChoDocTrang = TimeSpan.FromMilliseconds(300);
        b.ChenThem = (a, l, g) => Task.FromResult(a == "readProductPage");   // im lặng mãi
        var kq = await b.Phien.RunAllShopsAsync(Login());
        Assert.Equal(2, kq.ShopsDone);
        await ChoActionAsync(b, "cancelSyncProducts");
        Assert.NotNull(b.Kit.D(S1).SpSyncLoi);
        Assert.False(b.Vong.CoLuotDangMo);
    }

    [Fact]
    public async Task KhongDatDuocDiaChi_ThanShopChuaTron_BoQuaBuocDongBoSp()
    {
        await using var b = await Ban.DungAsync(soShop: 1);
        b.Ext.ToShip = 3;
        b.ChenThem = async (a, l, g) =>
        {
            if (a == "setPickupAddress") { await b.Rig.GuiAsync(new { action = "pickupDone", ok = false }); return true; }
            return false;
        };
        await b.Phien.RunAllShopsAsync(Login());
        Assert.DoesNotContain("readSyncShop", b.Actions);
        Assert.DoesNotContain("readProductPage", b.Actions);
    }

    [Fact]
    public async Task HanChang_ProductPageLonHonHanExtension_ProductCheckLonHonHanExtension()
    {
        Assert.True(OrdersBridgeChannel.ChoChang.ProductPage > OrdersBridgeChannel.ChoChang.ProductPageExtensionMax);
        Assert.True(OrdersBridgeChannel.ChoChang.ProductCheck > OrdersBridgeChannel.ChoChang.ProductCheckExtensionMax);
        Assert.True(OrdersBridgeChannel.ChoChang.ProductShop > OrdersBridgeChannel.ChoChang.ProductShopExtensionMax);
        // Khớp HAN_DONG_BO của extension (cộng biên SW 15 giây nằm dưới hạn C#).
        var js = File.ReadAllText(Path.Combine(DongBoSanPhamLuatTests.GocRepoChoTest(), "extensions", "shopee-orders", "flow-product-sync.js"));
        Assert.Contains($"docTrangMs: {(int)OrdersBridgeChannel.ChoChang.ProductPageExtensionMax.TotalMilliseconds:N0}".Replace(",", "_"), js);
        Assert.Contains($"kiemMs: {(int)OrdersBridgeChannel.ChoChang.ProductCheckExtensionMax.TotalMilliseconds:N0}".Replace(",", "_"), js);
        Assert.Contains($"docShopMs: {(int)OrdersBridgeChannel.ChoChang.ProductShopExtensionMax.TotalMilliseconds:N0}".Replace(",", "_"), js);
        Assert.True(OrdersBridgeChannel.ChoChang.ProductPageExtensionMax + TimeSpan.FromSeconds(15) < OrdersBridgeChannel.ChoChang.ProductPage + TimeSpan.FromSeconds(30));
        await Task.CompletedTask;
    }
}
