using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Bước "check đơn TỰ XOÁ SP theo yêu cầu đã gõ xác nhận" (<c>ShopFlowRunner.XoaSpTheoYeuCauAsync</c>) chạy qua CẦU NỐI THẬT (<see cref="BridgeTestRig"/>) với extension giả có Seller Centre giả (danh sách live thật,
/// lệnh <c>deleteLiveItems</c> thật sự gỡ id) và Hub giả. Khoá: không có yêu cầu / hub null / shop_id lệch / captcha ⇒ KHÔNG xoá (và không đọc gì thừa); số đủ điều kiện &gt; số đã gõ ⇒ không xoá;
/// chỉ xoá id ∈ (đủ điều kiện ∩ đang bán); lô ≤ 20; hỏi Hub trước MỖI lô (bị huỷ ⇒ dừng); báo kết quả đúng; không bao giờ ném.
/// </summary>
public class XoaSpTheoYeuCauRunnerTests
{
    private const string Tinh = "Thanh Hóa";

    private sealed class HubGia : IXoaSpTheoYeuCauHub
    {
        public YeuCauXoaSp? YeuCau { get; set; } = new(55, 777, "unsold", 3);
        public IReadOnlyList<long>? DanhSach { get; set; } = new long[] { 1, 2, 3 };
        public bool GiuCho { get; set; } = true;
        public Func<int, bool> VanDuoc { get; set; } = _ => true;
        public bool BaoOk { get; set; } = true;
        public bool NemKhiTim { get; set; }
        public int SoGhe, SoTim, SoLayDs, SoGiu, SoVan, SoNha;
        public bool NhaOk { get; set; } = true;
        public readonly ConcurrentQueue<KetQuaBaoXoaSp> DaBao = new();
        public void BaoGheShop(string shopLogin) => Interlocked.Increment(ref SoGhe);
        public Task<YeuCauXoaSp?> TimYeuCauAsync(string shopLogin, CancellationToken ct) { Interlocked.Increment(ref SoTim); if (NemKhiTim) { throw new InvalidOperationException("Hub sập"); } return Task.FromResult(YeuCau); }
        public Task<IReadOnlyList<long>?> LayDanhSachXoaAsync(YeuCauXoaSp y, CancellationToken ct) { Interlocked.Increment(ref SoLayDs); return Task.FromResult(DanhSach); }
        public Task<bool> GiuChoAsync(YeuCauXoaSp y, CancellationToken ct) { Interlocked.Increment(ref SoGiu); return Task.FromResult(GiuCho); }
        public Task<bool> VanDuocXoaAsync(YeuCauXoaSp y, CancellationToken ct) => Task.FromResult(VanDuoc(Interlocked.Increment(ref SoVan)));
        public Task<bool> BaoKetQuaAsync(YeuCauXoaSp y, KetQuaBaoXoaSp k, CancellationToken ct) { DaBao.Enqueue(k); return Task.FromResult(BaoOk); }
        public Task<bool> NhaChoAsync(YeuCauXoaSp y, CancellationToken ct) { Interlocked.Increment(ref SoNha); return Task.FromResult(NhaOk); }
    }

    private sealed class ExtXoa : IAsyncDisposable
    {
        private readonly BridgeTestRig _rig;
        private readonly CancellationTokenSource _dung = new();
        private readonly ConcurrentQueue<string> _lenh = new();
        public readonly ConcurrentQueue<long[]> CacLo = new();
        public long ShopId { get; set; } = 777;
        public HashSet<long> Live { get; } = new();
        public HashSet<long> Draft { get; } = new();
        /// <summary>"ok" | "tu-choi" | "khong-ro" (xoá thật nhưng báo không rõ) | "chua-gui".</summary>
        public string CheDoXoa { get; set; } = "ok";
        /// <summary>true ⇒ trả lệnh <c>syncOrders</c> bằng gói captcha (thân shop không chạy trọn, cờ CaptchaSeen bật).</summary>
        public bool Captcha { get; set; }
        /// <summary>Ids mà lệnh xoá KHÔNG gỡ khỏi live dù báo ok (mô phỏng Shopee cập nhật chậm / không xoá).</summary>
        public HashSet<long> KhongGo { get; } = new();
        /// <summary>Cỡ trang live (0 = cả danh sách một trang;         public HashSet<long> KhongGo { get; } = new();gt; 0 = chia trang theo con trỏ là chỉ số).</summary>
        public int CoTrang { get; set; }
        /// <summary>Số lệnh đọc trang / kiểm SP được phép trả bình thường; lệnh kế tiếp (và mọi lệnh sau) trả lỗi 429.</summary>
        public int? Cho429Sau { get; set; }
        private int _soDoc;
        public int SoDoc => _soDoc;
        public int SoDocTrang => _lenh.Count(x => x == "readProductPage");
        public int SoKiem => _lenh.Count(x => x == "checkProduct");
        private bool Chan429() => Cho429Sau is { } n && Interlocked.Increment(ref _soDoc) > n;
        public ExtXoa(BridgeTestRig rig) { _rig = rig; _ = Task.Run(VongAsync); }
        public string[] Actions => _lenh.ToArray();
        public int Dem(string a) => _lenh.Count(x => x == a);

        private Task Tra(string kind, string token, string data)
            => _rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"" + kind + "\",\"token\":\"" + token + "\",\"data\":" + data + "}");

        private static string Trang(IEnumerable<long> ids, int coTrang = 0, string? con = null)
        {
            var tat = ids.OrderBy(i => i).ToList();
            var tu = con is null ? 0 : int.Parse(con);
            var ds = coTrang > 0 ? tat.Skip(tu).Take(coTrang).ToList() : tat;
            var tiep = coTrang > 0 && tu + coTrang < tat.Count ? "\"" + (tu + coTrang) + "\"" : "null";
            return "{\"ok\":true,\"items\":[" + string.Join(",", ds.Select(i => "{\"itemId\":" + i + ",\"name\":\"sp" + i + "\"}")) + "],\"next\":" + tiep + ",\"pageInfo\":\"{}\",\"total\":" + tat.Count + ",\"size\":" + (coTrang > 0 ? coTrang : 48) + ",\"soDong\":" + ds.Count + ",\"soKhongDocDuoc\":0,\"soThieuKhoaSku\":0}";
        }

        private async Task VongAsync()
        {
            try
            {
                while (!_dung.IsCancellationRequested)
                {
                    using var doc = await _rig.NhanLenhAsync(TimeSpan.FromMinutes(5), boQuaPing: true);
                    var goc = doc.RootElement.Clone();
                    var action = goc.GetProperty("action").GetString()!;
                    _lenh.Enqueue(action);
                    string Token() => goc.GetProperty("token").GetString()!;
                    switch (action)
                    {
                        case "syncOrders": if (Captcha) { await _rig.GuiAsync(new { action = "captcha" }); } else { await _rig.GuiAsync(new { action = "pageData", kind = "orders", data = "[]" }); } break;
                        case "readProductCount": await _rig.GuiAsync(new { action = "pageData", kind = "productCount", data = "{\"tongSp\": 5, \"gioiHanSp\": 1000}" }); break;
                        case "readSyncShop": await Tra("productShop", Token(), "{\"ok\":true,\"shopId\":" + ShopId + ",\"shopName\":\"shop1\"}"); break;
                        case "checkProduct":
                        {
                            if (Chan429()) { await Tra("productCheck", Token(), "{\"ok\":false,\"loai\":\"429\",\"error\":\"rate\"}"); break; }
                            var iid = goc.GetProperty("itemId").GetInt64();
                            var tonSet = goc.GetProperty("isDraft").GetBoolean() ? Draft : Live;
                            await Tra("productCheck", Token(), "{\"ok\":true,\"ton\":" + (tonSet.Contains(iid) ? "true" : "false") + ",\"code\":null}");
                            break;
                        }
                        case "readProductPage":
                        {
                            if (Chan429()) { await Tra("productPage", Token(), "{\"ok\":false,\"loai\":\"429\",\"error\":\"rate\"}"); break; }
                            var laDraft = goc.GetProperty("list").GetString() == "draft";
                            string? con = goc.TryGetProperty("cursor", out var cu) && cu.ValueKind == JsonValueKind.String ? cu.GetString() : null;
                            await Tra("productPage", Token(), Trang(laDraft ? Draft : Live, laDraft ? 0 : CoTrang, con));
                            break;
                        }

                        case "deleteLiveItems":
                        {
                            var ids = goc.GetProperty("ids").EnumerateArray().Select(e => e.GetInt64()).ToArray();
                            CacLo.Enqueue(ids);
                            if (CheDoXoa == "chua-gui") { await Tra("productDelete", Token(), "{\"ok\":false,\"loai\":\"mat-tab\",\"error\":\"x\"}"); break; }
                            if (CheDoXoa != "tu-choi") { foreach (var i in ids.Where(i => !KhongGo.Contains(i))) { Live.Remove(i); } }
                            var kc = CheDoXoa == "tu-choi" ? "tu-choi" : CheDoXoa == "khong-ro" ? "khong-ro" : "ok";
                            await Tra("productDelete", Token(), "{\"ok\":true,\"ketCuc\":\"" + kc + "\",\"status\":200,\"ly_do\":\"\"}");
                            break;
                        }
                    }
                }
            }
            catch { /* rig đóng */ }
        }

        public ValueTask DisposeAsync() { try { _dung.Cancel(); } catch { } return ValueTask.CompletedTask; }
    }

    private static ShopFlowRunner TaoFlow(BridgeTestRig rig, IXoaSpTheoYeuCauHub? hub)
    {
        var f = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null, xoaSpHub: hub);
        f.NghiXoaSp = (d, c) => Task.CompletedTask;
        return f;
    }

    [Fact]
    public async Task KhongCoHub_KhongLamGi()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var kq = await TaoFlow(rig, null).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal((0, 0), kq);
        Assert.DoesNotContain("readSyncShop", ext.Actions);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
    }

    [Fact]
    public async Task KhongCoYeuCau_KhongDocShopee_KhongXoa_NhungVanBaoGhe()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var hub = new HubGia { YeuCau = null };
        var kq = await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal((0, 0), kq);
        Assert.Equal(1, hub.SoGhe);
        Assert.Equal(1, hub.SoTim);
        Assert.DoesNotContain("readSyncShop", ext.Actions);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.Empty(hub.DaBao);
    }

    [Fact]
    public async Task Captcha_ThanShopKhongChayTron_BoQuaHan_KhongHoiHub()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { Captcha = true };
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        var hub = new HubGia();
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 1, CancellationToken.None);
        Assert.Equal(0, hub.SoTim);
        Assert.Equal(0, hub.SoGhe);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.Equal(3, ext.Live.Count);
    }

    [Fact]
    public async Task YeuCauKhongCoSoDaGo_Bo()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(1, 777, "unsold", 0) };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.DoesNotContain("readSyncShop", ext.Actions);
        Assert.Equal(0, hub.SoLayDs);
    }

    [Fact]
    public async Task ShopIdLech_KhongXoa_KhongLayDanhSach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { ShopId = 999 };
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        var hub = new HubGia();
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Contains("readSyncShop", ext.Actions);
        Assert.Equal(0, hub.SoLayDs);
        Assert.Equal(0, hub.SoGiu);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.True(rig.CoLog("KHÁC shop của yêu cầu"));
        Assert.Equal(3, ext.Live.Count);
    }

    [Fact]
    public async Task DuDieuKienNhieuHonSoDaGo_KhongXoa()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        ext.Live.UnionWith(new long[] { 1, 2, 3, 4 });
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 3), DanhSach = new long[] { 1, 2, 3, 4 } };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(0, hub.SoGiu);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.Equal(4, ext.Live.Count);
        Assert.True(rig.CoLog("chỉ gõ xác nhận 3"));
        Assert.Empty(hub.DaBao);
    }

    [Fact]
    public async Task KhongGiuChoDuoc_KhongXoa()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        var hub = new HubGia { GiuCho = false };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.DoesNotContain("readProductPage", ext.Actions);
        Assert.Equal(3, ext.Live.Count);
    }

    [Fact]
    public async Task DuongThanh_XoaDungIdDuDieuKienVaDangBan_BaoVerified()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        ext.Live.UnionWith(new long[] { 1, 2, 9 });   // 3 đã hết đang bán; 9 KHÔNG thuộc yêu cầu ⇒ phải còn nguyên
        var hub = new HubGia();
        var kq = await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal((0, 0), kq);
        Assert.Equal(new long[] { 9 }, ext.Live.ToArray());
        var lo = Assert.Single(ext.CacLo);
        Assert.Equal(new long[] { 1, 2 }, lo.OrderBy(i => i).ToArray());
        var bao = Assert.Single(hub.DaBao);
        Assert.True(bao.DaXacNhan);
        Assert.Equal(new long[] { 1, 2 }, bao.DaXoa.OrderBy(i => i).ToArray());
        Assert.Equal(new long[] { 3 }, bao.ChuaXoa.ToArray());          // 3: không còn đang bán lúc đọc ⇒ báo "chưa xoá"
        Assert.Equal(new long[] { 1, 2 }, bao.DaGui.OrderBy(i => i).ToArray());
        Assert.False(bao.DungGiuaChung);
    }

    [Fact]
    public async Task ChiaLo20_VaHoiHubTruocMoiLo()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var ids = Enumerable.Range(1, 45).Select(i => (long)i).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 45), DanhSach = ids };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(new[] { 20, 20, 5 }, ext.CacLo.Select(l => l.Length).ToArray());
        Assert.Equal(3, hub.SoVan);
        Assert.Empty(ext.Live);
        Assert.Equal(45, Assert.Single(hub.DaBao).DaXoa.Count);
    }

    [Fact]
    public async Task HubHuyGiuaChung_DungTruocLoKe_BaoDungGiuaChung()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var ids = Enumerable.Range(1, 45).Select(i => (long)i).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 45), DanhSach = ids, VanDuoc = n => n < 2 };   // lô 1 được, lô 2 bị huỷ
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Single(ext.CacLo);
        Assert.Equal(25, ext.Live.Count);
        var bao = Assert.Single(hub.DaBao);
        Assert.True(bao.DungGiuaChung);
        Assert.Equal(20, bao.DaXoa.Count);
        Assert.Equal(20, bao.DaGui.Count);
    }

    [Fact]
    public async Task ShopeeTuChoi_DungVaKhongBaoDaXoa()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CheDoXoa = "tu-choi" };
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        var hub = new HubGia();
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(3, ext.Live.Count);
        var bao = Assert.Single(hub.DaBao);
        Assert.True(bao.DaXacNhan);
        Assert.Empty(bao.DaXoa);
        Assert.Equal(3, bao.ChuaXoa.Count);
    }

    [Fact]
    public async Task KetQuaKhongRoNhungDaGoThat_VanChuaKetLuan_Unconfirmed()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CheDoXoa = "khong-ro" };
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        ext.KhongGo.Add(2);   // 2 vẫn hiện sau khi chờ ⇒ chưa kết luận
        var hub = new HubGia();
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        var bao = Assert.Single(hub.DaBao);
        Assert.False(bao.DaXacNhan);
        Assert.Equal(3, bao.DaGui.Count);
        Assert.Empty(bao.DaXoa);
    }

    [Fact]
    public async Task ExtensionChuaGuiDuoc_KhongBaoGi_YeuCauVanCho()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CheDoXoa = "chua-gui" };
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        var hub = new HubGia();
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Empty(hub.DaBao);
        Assert.Equal(3, ext.Live.Count);
    }

    [Fact]
    public async Task HubNem_KhongNemRaNgoai_ShopVanXong()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var hub = new HubGia { NemKhiTim = true };
        var kq = await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal((0, 0), kq);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
    }

    [Fact]
    public async Task NguoiDungDung_ThiNemHuy()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        using var cts = new CancellationTokenSource();
        var hub = new HubGia();
        var flow = TaoFlow(rig, new HuyKhiTim(cts, hub));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flow.RunShopOrdersAsync("id", "shop1", 0, cts.Token));
    }

    private sealed class HuyKhiTim(CancellationTokenSource cts, HubGia goc) : IXoaSpTheoYeuCauHub
    {
        public void BaoGheShop(string s) { }
        public async Task<YeuCauXoaSp?> TimYeuCauAsync(string s, CancellationToken ct) { await Task.Yield(); cts.Cancel(); ct.ThrowIfCancellationRequested(); return goc.YeuCau; }
        public Task<IReadOnlyList<long>?> LayDanhSachXoaAsync(YeuCauXoaSp y, CancellationToken ct) => goc.LayDanhSachXoaAsync(y, ct);
        public Task<bool> GiuChoAsync(YeuCauXoaSp y, CancellationToken ct) => goc.GiuChoAsync(y, ct);
        public Task<bool> VanDuocXoaAsync(YeuCauXoaSp y, CancellationToken ct) => goc.VanDuocXoaAsync(y, ct);
        public Task<bool> BaoKetQuaAsync(YeuCauXoaSp y, KetQuaBaoXoaSp k, CancellationToken ct) => goc.BaoKetQuaAsync(y, k, ct);
        public Task<bool> NhaChoAsync(YeuCauXoaSp y, CancellationToken ct) => goc.NhaChoAsync(y, ct);
    }

    // ───────── chi phí / phanh / nhả giữ chỗ ─────────

    [Fact]
    public async Task ShopDay3000Sp_63Trang_XoaThanhCong_KhongBiTranTrang()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CoTrang = 48 };
        var ids = Enumerable.Range(1, 3000).Select(i => (long)i).ToArray();
        ext.Live.UnionWith(ids);
        var yeuCau = ids.Take(100).ToArray();                 // 100 SP > 63 trang ⇒ đọc hết danh sách
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 100), DanhSach = yeuCau };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        var bao = Assert.Single(hub.DaBao);
        Assert.True(bao.DaXacNhan);
        Assert.Equal(100, bao.DaXoa.Count);
        Assert.Equal(2900, ext.Live.Count);
        Assert.True(ext.SoDocTrang >= 63, "phải đọc đủ 63 trang trước khi xoá");
        Assert.Equal(0, hub.SoNha);
    }

    [Fact]
    public async Task IdIt_KiemTungSp_KhongDocHetDanhSach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CoTrang = 48 };
        ext.Live.UnionWith(Enumerable.Range(1, 3000).Select(i => (long)i));
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 3), DanhSach = new long[] { 2900, 2950, 3000 } };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        var bao = Assert.Single(hub.DaBao);
        Assert.True(bao.DaXacNhan);
        Assert.Equal(3, bao.DaXoa.Count);
        Assert.Equal(1, ext.SoDocTrang);                      // chỉ trang đầu (lấy Total / cỡ trang) — KHÔNG đọc hết 63 trang, trước lẫn sau khi xoá
        Assert.True(ext.SoKiem >= 3 + 3 * 2);                 // trước: 3 kiểm đang bán; sau: mỗi id kiểm live + nháp
        Assert.Equal(2997, ext.Live.Count);
    }

    [Fact]
    public async Task KiemTungSp_KhongBiet_KhongBaoLaDaXoa()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CoTrang = 48 };
        ext.Live.UnionWith(Enumerable.Range(1, 3000).Select(i => (long)i));
        ext.KhongGo.Add(2950);                                // Shopee báo ok nhưng 2950 còn hiện ⇒ chưa kết luận
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 2), DanhSach = new long[] { 2950, 3000 } };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        var bao = Assert.Single(hub.DaBao);
        Assert.False(bao.DaXacNhan);
        Assert.Empty(bao.DaXoa);
        Assert.Equal(2, bao.DaGui.Count);
    }

    [Fact]
    public async Task Loi429GiuaCacTrangDocTruocKhiXoa_DungNgay_KhongGuiThemRequest_NhaGiuCho()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CoTrang = 48, Cho429Sau = 5 };
        var ids = Enumerable.Range(1, 3000).Select(i => (long)i).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 100), DanhSach = ids.Take(100).ToArray() };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(6, ext.SoDocTrang);                      // 5 trang tốt + đúng MỘT lệnh bị 429, rồi dừng hẳn
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.Equal(3000, ext.Live.Count);
        Assert.Empty(hub.DaBao);
        Assert.Equal(1, hub.SoNha);                           // chưa gửi lệnh xoá nào ⇒ nhả giữ chỗ
    }

    [Fact]
    public async Task Loi429SauKhiXoa_BaoChuaXacNhan_KhongDocThem_KhongNhaGiuCho()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CoTrang = 48, Cho429Sau = 1 };   // đọc trang đầu được; kiểm sau xoá bị 429
        ext.Live.UnionWith(Enumerable.Range(1, 3000).Select(i => (long)i));
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 2), DanhSach = new long[] { 1, 2 } };   // 1, 2 nằm ngay trang đầu
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        var bao = Assert.Single(hub.DaBao);
        Assert.False(bao.DaXacNhan);
        Assert.Equal(2, bao.DaGui.Count);
        Assert.Empty(bao.DaXoa);
        Assert.Equal(1, ext.SoKiem);                          // đúng MỘT lệnh kiểm bị 429, không còn lệnh nào sau đó
        Assert.Equal(0, hub.SoNha);
    }

    [Fact]
    public async Task DungSomSauKhiGiuCho_TruocKhiGui_NhaGiuCho()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        var hub = new HubGia { VanDuoc = _ => false };        // Hub không cho xoá trước lô 1
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.Equal(1, hub.SoNha);
    }

    [Fact]
    public async Task ExtensionChuaGuiDuoc_NhaGiuCho()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CheDoXoa = "chua-gui" };
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        var hub = new HubGia();
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(1, hub.SoNha);
    }

    [Fact]
    public async Task DaXoaXong_BaoHub_KhongNhaGiuCho()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        var hub = new HubGia();
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Single(hub.DaBao);
        Assert.Equal(0, hub.SoNha);
    }

    [Theory]
    [InlineData(3000, 48, 63)]
    [InlineData(2996, 48, 63)]
    [InlineData(48, 48, 1)]
    [InlineData(49, 48, 2)]
    [InlineData(0, 48, 1)]
    [InlineData(10, 0, 1)]
    public void SoTrangUocTinh_ChiaLenTran(long total, int co, int mong)
        => Assert.Equal(mong, ShopFlowRunner.SoTrangUocTinh(total, co));

    [Fact]
    public void TranCung_ChuaDuocShop3000Sp()
        => Assert.True(ShopFlowRunner.SoTrangUocTinh(3000, 48) + ShopFlowRunner.TrangDuPhongDocXoa <= ShopFlowRunner.TranCungTrangDocXoa);

    // ───────── PURE ─────────

    [Theory]
    [InlineData(3, 3, true)]
    [InlineData(5, 3, true)]
    [InlineData(3, 4, false)]
    [InlineData(0, 1, false)]
    [InlineData(3, 0, false)]
    public void DuocXoaTuDong(int daGo, int duDieuKien, bool mong)
        => Assert.Equal(mong, XoaSpTheoYeuCau.DuocXoaTuDong(daGo, duDieuKien));

    [Fact]
    public void ChiaLo_TranHai_BoTrung()
    {
        var lo = XoaSpTheoYeuCau.ChiaLo(Enumerable.Range(1, 41).Select(i => (long)i).Append(1));
        Assert.Equal(new[] { 20, 20, 1 }, lo.Select(l => l.Count).ToArray());
        Assert.Empty(XoaSpTheoYeuCau.ChiaLo([]));
    }

    [Theory]
    [InlineData("{\"ok\":true,\"ketCuc\":\"ok\"}", KetCucLoXoa.Ok)]
    [InlineData("{\"ok\":true,\"ketCuc\":\"tu-choi\"}", KetCucLoXoa.TuChoi)]
    [InlineData("{\"ok\":true,\"ketCuc\":\"khong-ro\"}", KetCucLoXoa.KhongRo)]
    [InlineData("{\"ok\":true,\"ketCuc\":\"la\"}", KetCucLoXoa.KhongRo)]
    [InlineData("{\"ok\":false,\"loai\":\"mat-tab\"}", KetCucLoXoa.ChuaGui)]
    [InlineData("rac", KetCucLoXoa.KhongRo)]
    [InlineData(null, KetCucLoXoa.KhongRo)]
    public void PhanTichGoiXoa(string? json, KetCucLoXoa mong)
        => Assert.Equal(mong, XoaSpTheoYeuCau.PhanTichGoiXoa(json).KetCuc);
}
