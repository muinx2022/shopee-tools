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
/// Bước "check đơn xoá DẦN SP theo yêu cầu đã gõ xác nhận" (<c>ShopFlowRunner.TimViecXoaSpAsync</c> + <c>XoaSpTheoYeuCauAsync</c>, plans/2026-12-03-xoa-nhieu-sp-qua-check-don.md) chạy qua CẦU NỐI THẬT (<see cref="BridgeTestRig"/>)
/// với extension giả có Seller Centre giả (lệnh <c>deleteLiveItems</c> thật sự gỡ id) và Hub giả có TRẠNG THÁI (phần còn lại của yêu cầu, tiến độ từng lô).
/// Khoá: không có yêu cầu / hub null / shop_id lệch / captcha ⇒ KHÔNG xoá; số còn lại đủ điều kiện &gt; số đã gõ ⇒ không xoá; quota 100 SP / lượt ghé và 3 phút; lô ≤ 20; hỏi Hub trước MỖI lô; báo tiến độ SAU MỖI lô;
/// 0 lệnh đọc danh sách; 429 giữa chừng ⇒ dừng + phanh 2 lượt ghé; nhường lượt cho đồng bộ SP; xác nhận lại chỉ kiểm từng SP (trần 10 id, cách 6 giờ); không bao giờ ném.
/// </summary>
public class XoaSpTheoYeuCauRunnerTests
{
    private const string Tinh = "Thanh Hóa";

    private sealed class HubGia : IXoaSpTheoYeuCauHub
    {
        public YeuCauXoaSp? YeuCau { get; set; } = new(55, 777, "unsold", 3);
        /// <summary>Các id CÒN LẠI (chưa có kết quả) của yêu cầu — Hub thật chỉ trả phần này; <see cref="BaoTienDoAsync"/> gỡ id đã báo (mọi loại kết quả).</summary>
        public List<long> Con { get; set; } = new() { 1, 2, 3 };
        public IReadOnlyList<long> DanhSach { set => Con = value.ToList(); }
        public bool GiuCho { get; set; } = true;
        public Func<int, bool> VanDuoc { get; set; } = _ => true;
        public Func<int, bool> TienDoOk { get; set; } = _ => true;
        public bool BaoOk { get; set; } = true;
        public bool NemKhiTim { get; set; }
        public YeuCauXacNhanLaiXoaSp? ChuaXacNhan { get; set; }
        public int SoGhe, SoTim, SoTimXn, SoLayDs, SoGiu, SoVan, SoNha, SoTienDo;
        public bool NhaOk { get; set; } = true;
        public readonly ConcurrentQueue<KetQuaBaoXoaSp> DaBao = new();
        public readonly ConcurrentQueue<TienDoXoaSp> DaBaoTienDo = new();
        public void BaoGheShop(string shopLogin) => Interlocked.Increment(ref SoGhe);
        public Task<YeuCauXoaSp?> TimYeuCauAsync(string shopLogin, CancellationToken ct) { Interlocked.Increment(ref SoTim); if (NemKhiTim) { throw new InvalidOperationException("Hub sập"); } return Task.FromResult(YeuCau); }
        public Task<YeuCauXacNhanLaiXoaSp?> TimYeuCauChuaXacNhanAsync(string shopLogin, CancellationToken ct) { Interlocked.Increment(ref SoTimXn); return Task.FromResult(ChuaXacNhan); }
        public Task<IReadOnlyList<long>?> LayDanhSachXoaAsync(YeuCauXoaSp y, CancellationToken ct) { Interlocked.Increment(ref SoLayDs); return Task.FromResult<IReadOnlyList<long>?>(Con.ToList()); }
        public Task<bool> GiuChoAsync(YeuCauXoaSp y, CancellationToken ct) { Interlocked.Increment(ref SoGiu); return Task.FromResult(GiuCho); }
        public Task<bool> VanDuocXoaAsync(YeuCauXoaSp y, CancellationToken ct) => Task.FromResult(VanDuoc(Interlocked.Increment(ref SoVan)));
        public Task<bool> BaoKetQuaAsync(YeuCauXoaSp y, KetQuaBaoXoaSp k, CancellationToken ct) { DaBao.Enqueue(k); return Task.FromResult(BaoOk); }
        public Task<bool> BaoTienDoAsync(YeuCauXoaSp y, TienDoXoaSp td, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref SoTienDo);
            if (!TienDoOk(n)) { return Task.FromResult(false); }
            DaBaoTienDo.Enqueue(td);
            var het = td.DaXoa.Concat(td.ChuaXoa).Concat(td.DaGui).ToHashSet();
            Con = Con.Where(i => !het.Contains(i)).ToList();
            return Task.FromResult(true);
        }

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
        /// <summary>"ok" | "tu-choi" (code ≠ 0, HTTP 200) | "khong-ro" (xoá thật nhưng báo không rõ) | "chua-gui" | "mot-phan" (lô chứa đủ <see cref="MotPhanIds"/> thì báo lỗi theo id, lô khác ok).</summary>
        public string CheDoXoa { get; set; } = "ok";
        public HashSet<long> MotPhanIds { get; } = new();
        /// <summary>true ⇒ trả lệnh <c>syncOrders</c> bằng gói captcha (thân shop không chạy trọn, cờ CaptchaSeen bật).</summary>
        public bool Captcha { get; set; }
        /// <summary>Ids mà lệnh xoá KHÔNG gỡ khỏi live dù báo ok.</summary>
        public HashSet<long> KhongGo { get; } = new();
        /// <summary>Số lệnh kiểm SP được phép trả bình thường; lệnh kế tiếp (và mọi lệnh sau) trả lỗi 429.</summary>
        public int? Cho429Sau { get; set; }
        /// <summary>Từ lệnh xoá thứ n (1-based) trở đi Shopee trả HTTP 429 (không gỡ gì). null = không.</summary>
        public int? Xoa429Tu { get; set; }
        /// <summary>Id mà <c>get_product_info</c> VẪN trả product_info (ton=true) dù đã bị xoá khỏi live (xoá mềm).</summary>
        public HashSet<long> XoaMem { get; } = new();
        /// <summary>Khối <c>trangThai</c> (JSON object) đính vào gói <c>productCheck</c> khi ton=true; null = không gửi.</summary>
        public string? TrangThaiJson { get; set; }
        private int _soDoc;
        private int _soXoa;
        public int SoKiem => _lenh.Count(x => x == "checkProduct");
        public int SoDocTrang => _lenh.Count(x => x == "readProductPage");
        private bool Chan429() => Cho429Sau is { } n && Interlocked.Increment(ref _soDoc) > n;
        public ExtXoa(BridgeTestRig rig) { _rig = rig; _ = Task.Run(VongAsync); }
        public string[] Actions => _lenh.ToArray();
        public int Dem(string a) => _lenh.Count(x => x == a);

        private Task Tra(string kind, string token, string data)
            => _rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"" + kind + "\",\"token\":\"" + token + "\",\"data\":" + data + "}");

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
                            var ton = tonSet.Contains(iid) || XoaMem.Contains(iid);
                            await Tra("productCheck", Token(), "{\"ok\":true,\"ton\":" + (ton ? "true" : "false") + ",\"code\":null" + (ton && TrangThaiJson is not null ? ",\"trangThai\":" + TrangThaiJson : "") + "}");
                            break;
                        }
                        case "readProductPage":
                            await Tra("productPage", Token(), "{\"ok\":true,\"items\":[],\"next\":null,\"pageInfo\":\"{}\",\"total\":0,\"size\":48,\"soDong\":0,\"soKhongDocDuoc\":0,\"soThieuKhoaSku\":0}");
                            break;
                        case "deleteLiveItems":
                        {
                            var ids = goc.GetProperty("ids").EnumerateArray().Select(e => e.GetInt64()).ToArray();
                            CacLo.Enqueue(ids);
                            var lanXoa = Interlocked.Increment(ref _soXoa);
                            if (CheDoXoa == "chua-gui") { await Tra("productDelete", Token(), "{\"ok\":false,\"loai\":\"mat-tab\",\"error\":\"x\"}"); break; }
                            if (Xoa429Tu is { } tu && lanXoa >= tu) { await Tra("productDelete", Token(), "{\"ok\":true,\"ketCuc\":\"tu-choi\",\"status\":429,\"ly_do\":\"Shopee giới hạn tần suất (429)\"}"); break; }
                            var motPhan = CheDoXoa == "mot-phan" && MotPhanIds.Count > 0 && MotPhanIds.All(ids.Contains);
                            if (CheDoXoa != "tu-choi") { foreach (var i in ids.Where(i => !KhongGo.Contains(i) && !(motPhan && MotPhanIds.Contains(i)))) { Live.Remove(i); } }
                            if (motPhan)
                            {
                                await Tra("productDelete", Token(), "{\"ok\":true,\"ketCuc\":\"mot-phan\",\"status\":200,\"ly_do\":\"loi theo id\",\"loi_ids\":[" + string.Join(",", MotPhanIds) + "]}");
                                break;
                            }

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

    private static ShopFlowRunner TaoFlow(BridgeTestRig rig, IXoaSpTheoYeuCauHub? hub, Func<string, TimeSpan, CancellationToken, Task<KeHoachGheSp?>>? duoc = null)
    {
        var f = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null, xoaSpHub: hub,
            duocDongBoSp: duoc, ketThucGheSp: duoc is null ? null : (s, k, c) => Task.CompletedTask, xacMinhShopSp: duoc is null ? null : (s, id, ten, c) => Task.FromResult(true));
        f.NghiXoaSp = (d, c) => Task.CompletedTask;
        return f;
    }

    private static IEnumerable<long> Dai(int tu, int den) => Enumerable.Range(tu, den - tu + 1).Select(i => (long)i);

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
        Assert.Equal(1, hub.SoTimXn);
        Assert.DoesNotContain("readSyncShop", ext.Actions);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.Empty(hub.DaBaoTienDo);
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
        Assert.Empty(hub.DaBaoTienDo);
    }

    [Fact]
    public async Task KhongGiuChoDuoc_KhongXoa_KhongKiemGi()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        ext.Live.UnionWith(new long[] { 1, 2, 3 });
        var hub = new HubGia { GiuCho = false };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.Equal(0, ext.SoKiem);
        Assert.Equal(3, ext.Live.Count);
    }

    // ───────── xoá từng phần ─────────

    [Fact]
    public async Task YeuCauItSp_KiemTungSp_BoSpKhongConBan_XoaSpDangBan_BaoTienDoTungBuoc()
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
        Assert.Equal(3, ext.SoKiem);                                      // ≤ 5 SP: kiểm từng SP trước xoá (chỉ live; ton=false không hỏi thêm bản nháp)
        var td = hub.DaBaoTienDo.ToArray();
        Assert.Equal(2, td.Length);
        Assert.Equal(new long[] { 3 }, td[0].ChuaXoa.ToArray());          // SP không còn đang bán: báo "chưa xoá", KHÔNG gửi lệnh xoá
        Assert.Empty(td[0].DaXoa);
        Assert.Equal(new long[] { 1, 2 }, td[1].DaXoa.OrderBy(i => i).ToArray());
        Assert.Empty(td[1].DaGui);
        Assert.Empty(hub.Con);
        Assert.Empty(hub.DaBao);                                          // không còn gọi /result — Hub tự chốt khi mọi SP có kết quả
        Assert.Equal(1, hub.SoNha);                                       // luôn nhả giữ chỗ khi hết lượt ghé
        Assert.Equal(0, ext.SoDocTrang);
    }

    [Fact]
    public async Task YeuCauItSp_TonFalse_BoQua_KhongGuiLenhXoaNao()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);                            // Live rỗng ⇒ cả 3 ton=false
        var hub = new HubGia();
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        var td = Assert.Single(hub.DaBaoTienDo);
        Assert.Equal(new long[] { 1, 2, 3 }, td.ChuaXoa.OrderBy(i => i).ToArray());
        Assert.Empty(hub.Con);
        Assert.Equal(1, hub.SoNha);
    }

    [Fact]
    public async Task YeuCauNhieuSp_KhongKiemTungSp_KhongDocDanhSach_ChiaLo20_HoiHubVaBaoTienDoMoiLo()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var ids = Dai(1, 45).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 45), DanhSach = ids };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(new[] { 20, 20, 5 }, ext.CacLo.Select(l => l.Length).ToArray());
        Assert.Equal(3, hub.SoVan);
        Assert.Equal(3, hub.SoTienDo);                                    // MỖI lô một /progress
        Assert.Empty(ext.Live);
        Assert.Empty(hub.Con);
        Assert.Equal(0, ext.SoKiem);                                      // > 5 SP: không kiểm từng SP
        Assert.Equal(0, ext.SoDocTrang);                                  // và không đọc danh sách
        Assert.Equal(new[] { 20, 20, 5 }, hub.DaBaoTienDo.Select(t => t.DaXoa.Count).ToArray());
    }

    [Fact]
    public async Task HubHuyGiuaChung_DungTruocLoKe_ConLaiNguyen()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var ids = Dai(1, 45).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 45), DanhSach = ids, VanDuoc = n => n < 2 };   // lô 1 được, lô 2 bị huỷ
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Single(ext.CacLo);
        Assert.Equal(25, ext.Live.Count);
        Assert.Equal(25, hub.Con.Count);
        Assert.Single(hub.DaBaoTienDo);
        Assert.Equal(1, hub.SoNha);
    }

    [Fact]
    public async Task ShopeeTuChoiRo_LoDoChuaXoa_DungLuotNay_ConLaiChoLuotSau()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CheDoXoa = "tu-choi" };
        var ids = Dai(1, 25).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 25), DanhSach = ids };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Single(ext.CacLo);                                         // dừng sau lô bị từ chối
        Assert.Equal(25, ext.Live.Count);
        var td = Assert.Single(hub.DaBaoTienDo);
        Assert.Empty(td.DaXoa);
        Assert.Equal(20, td.ChuaXoa.Count);
        Assert.Equal(5, hub.Con.Count);
    }

    [Fact]
    public async Task KetQuaKhongRo_BaoAttempted_DungVaKhongDocLai()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CheDoXoa = "khong-ro" };
        var ids = Dai(1, 25).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 25), DanhSach = ids };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Single(ext.CacLo);
        var td = Assert.Single(hub.DaBaoTienDo);
        Assert.Empty(td.DaXoa);
        Assert.Empty(td.ChuaXoa);
        Assert.Equal(20, td.DaGui.Count);
        Assert.Equal(0, ext.SoKiem);                                      // KHÔNG đọc lại / kiểm sau xoá (đường xác nhận lại lo)
        Assert.Equal(0, ext.SoDocTrang);
    }

    [Fact]
    public async Task LoiTheoId_IdLoiChuaXoa_IdConLaiDaXoa()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CheDoXoa = "mot-phan" };
        ext.MotPhanIds.UnionWith(new long[] { 3, 4 });
        var ids = Dai(1, 25).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 25), DanhSach = ids };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        var td = hub.DaBaoTienDo.ToArray();
        Assert.Equal(2, td.Length);                                       // lỗi một phần không dừng lượt ghé
        Assert.Equal(new long[] { 3, 4 }, td[0].ChuaXoa.OrderBy(i => i).ToArray());
        Assert.Equal(18, td[0].DaXoa.Count);
        Assert.DoesNotContain(3L, td[0].DaXoa);
        Assert.Empty(td[0].DaGui);
        Assert.Equal(5, td[1].DaXoa.Count);
        Assert.Equal(new long[] { 3, 4 }, ext.Live.OrderBy(i => i).ToArray());
    }

    [Fact]
    public void PhanLoaiLo_BaoThu()
    {
        var lo = new long[] { 1, 2, 3, 4 };
        var ok = ShopFlowRunner.PhanLoaiLo(lo, new XoaSpTheoYeuCau.GoiXoa(KetCucLoXoa.Ok, null, 200));
        Assert.Equal(4, ok.DaXoa.Count);
        var motPhan = ShopFlowRunner.PhanLoaiLo(lo, new XoaSpTheoYeuCau.GoiXoa(KetCucLoXoa.MotPhan, null, 200, new long[] { 2 }));
        Assert.Equal(new long[] { 1, 3, 4 }, motPhan.DaXoa.ToArray());
        Assert.Equal(new long[] { 2 }, motPhan.ChuaXoa.ToArray());
        var laIdLoi = ShopFlowRunner.PhanLoaiLo(lo, new XoaSpTheoYeuCau.GoiXoa(KetCucLoXoa.MotPhan, null, 200, new long[] { 2, 99 }));   // id lỗi ngoài lô ⇒ không phân biệt được
        Assert.Equal(4, laIdLoi.DaGui.Count);
        Assert.Empty(laIdLoi.DaXoa);
        Assert.Equal(4, ShopFlowRunner.PhanLoaiLo(lo, new XoaSpTheoYeuCau.GoiXoa(KetCucLoXoa.TuChoi, null, 200)).ChuaXoa.Count);
        Assert.Equal(4, ShopFlowRunner.PhanLoaiLo(lo, new XoaSpTheoYeuCau.GoiXoa(KetCucLoXoa.KhongRo, null)).DaGui.Count);
    }

    [Fact]
    public async Task ExtensionChuaGuiDuoc_KhongBaoGi_NhaGiuCho()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { CheDoXoa = "chua-gui" };
        var ids = Dai(1, 6).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 6), DanhSach = ids };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Empty(hub.DaBaoTienDo);
        Assert.Equal(6, ext.Live.Count);
        Assert.Equal(1, hub.SoNha);
    }

    [Fact]
    public async Task BaoTienDoThatBai_ThuLaiMotLan_RoiDungBuoc()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var ids = Dai(1, 45).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 45), DanhSach = ids, TienDoOk = _ => false };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Single(ext.CacLo);                                         // không báo được ⇒ không gửi lô kế
        Assert.Equal(2, hub.SoTienDo);
        Assert.True(rig.CoLog("BÁO TIẾN ĐỘ THẤT BẠI"));
        Assert.Equal(1, hub.SoNha);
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
        public Task<YeuCauXacNhanLaiXoaSp?> TimYeuCauChuaXacNhanAsync(string s, CancellationToken ct) => goc.TimYeuCauChuaXacNhanAsync(s, ct);
        public async Task<YeuCauXoaSp?> TimYeuCauAsync(string s, CancellationToken ct) { await Task.Yield(); cts.Cancel(); ct.ThrowIfCancellationRequested(); return goc.YeuCau; }
        public Task<IReadOnlyList<long>?> LayDanhSachXoaAsync(YeuCauXoaSp y, CancellationToken ct) => goc.LayDanhSachXoaAsync(y, ct);
        public Task<bool> GiuChoAsync(YeuCauXoaSp y, CancellationToken ct) => goc.GiuChoAsync(y, ct);
        public Task<bool> VanDuocXoaAsync(YeuCauXoaSp y, CancellationToken ct) => goc.VanDuocXoaAsync(y, ct);
        public Task<bool> BaoKetQuaAsync(YeuCauXoaSp y, KetQuaBaoXoaSp k, CancellationToken ct) => goc.BaoKetQuaAsync(y, k, ct);
        public Task<bool> BaoTienDoAsync(YeuCauXoaSp y, TienDoXoaSp td, CancellationToken ct) => goc.BaoTienDoAsync(y, td, ct);
        public Task<bool> NhaChoAsync(YeuCauXoaSp y, CancellationToken ct) => goc.NhaChoAsync(y, ct);
    }

    // ───────── quota / ngân sách / 429 / nhường lượt ─────────

    [Fact]
    public async Task ShopDay3000Sp_YeuCau150_HaiLuotGhe_100Roi50_KhongLenhDocDanhSach_NhuongDongBoSp()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        ext.Live.UnionWith(Dai(1, 3000));
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 150), DanhSach = Dai(1, 150).ToArray() };
        var dongBo = 0;
        var flow = TaoFlow(rig, hub, (s, ng, c) => { Interlocked.Increment(ref dongBo); return Task.FromResult<KeHoachGheSp?>(new KeHoachGheSp(3, false)); });

        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(5, hub.SoTienDo);                                    // lượt 1: 100 SP = 5 lô
        Assert.Equal(50, hub.Con.Count);
        Assert.Equal(2900, ext.Live.Count);
        Assert.Equal(0, dongBo);                                          // lượt có xoá: đồng bộ SP nhường lượt (không hỏi App, con trỏ đọc dần giữ nguyên)
        Assert.True(rig.CoLog("nhường lượt cho xoá SP"));

        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(8, hub.SoTienDo);                                    // lượt 2: 50 SP = 20 + 20 + 10
        Assert.Empty(hub.Con);
        Assert.Equal(2850, ext.Live.Count);
        Assert.Equal(0, dongBo);
        Assert.Equal(0, ext.SoDocTrang);                                  // KHÔNG lệnh đọc danh sách nào, cả hai lượt
        Assert.Equal(0, ext.SoKiem);
        Assert.Equal(2, hub.SoNha);
        Assert.Empty(hub.DaBao);

        hub.YeuCau = null;                                                // Hub đã chốt done ⇒ lượt kế đồng bộ SP chạy lại bình thường
        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(1, dongBo);
    }

    [Fact]
    public async Task HetNganSach_DungTruocLoKe_ThoiGianXoaTruVaoQuangNghi()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var ids = Dai(1, 45).ToArray();
        ext.Live.UnionWith(ids);
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 45), DanhSach = ids };
        var now = new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc);
        var flow = TaoFlow(rig, hub);
        flow.DongHoGhe = () => now;
        flow.NghiXoaSp = (d, c) => { now += TimeSpan.FromSeconds(70); return Task.CompletedTask; };
        flow.NganSachXoa = TimeSpan.FromSeconds(60);

        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);

        Assert.Single(ext.CacLo);                                         // lô 1 xong; trước lô 2 đã quá ngân sách ⇒ dừng
        Assert.Equal(25, hub.Con.Count);
        Assert.True(rig.CoLog("hết ngân sách"));
        Assert.True(flow.ThoiGianGheSpCuoi >= TimeSpan.FromSeconds(70));  // phiên trừ phần này vào quãng nghỉ giữa hai shop
        Assert.Equal(1, hub.SoNha);
    }

    [Fact]
    public async Task Loi429OLo3_BaoPhanDaXong_YeuCauConPending_PhanhHaiLuotRoiXoaTiep()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { Xoa429Tu = 3 };
        ext.Live.UnionWith(Dai(1, 3000));
        var hub = new HubGia { YeuCau = new YeuCauXoaSp(55, 777, "unsold", 150), DanhSach = Dai(1, 150).ToArray() };
        var dongBo = 0;
        var flow = TaoFlow(rig, hub, (s, ng, c) => { Interlocked.Increment(ref dongBo); return Task.FromResult<KeHoachGheSp?>(new KeHoachGheSp(3, false)); });

        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(3, ext.CacLo.Count);                                 // lô 3 bị 429 rồi dừng NGAY
        Assert.Equal(2, hub.SoTienDo);                                    // chỉ báo phần đã xong (2 lô = 40 SP)
        Assert.Equal(110, hub.Con.Count);                                 // lô 3 KHÔNG bị ghi kết quả ⇒ lượt sau xoá tiếp
        Assert.Equal(2960, ext.Live.Count);
        Assert.Equal(1, hub.SoNha);
        Assert.True(rig.CoLog("phanh"));

        var soXoaTruoc = ext.Dem("deleteLiveItems");
        var soTimTruoc = hub.SoTim;
        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);   // lượt 2: phanh
        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);   // lượt 3: phanh
        Assert.Equal(soXoaTruoc, ext.Dem("deleteLiveItems"));
        Assert.Equal(soTimTruoc, hub.SoTim);                              // bỏ cả bước (không hỏi Hub tìm yêu cầu)
        Assert.Equal(3, hub.SoGhe);                                       // vẫn báo ghé shop
        Assert.Equal(2, dongBo);                                          // bước xoá bị phanh ⇒ không nhường lượt, đồng bộ SP chạy

        ext.Xoa429Tu = null;
        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);   // lượt 4: xoá tiếp
        Assert.Equal(10, hub.Con.Count);
        Assert.Equal(2860, ext.Live.Count);
        Assert.Equal(2, dongBo);
    }

    // ───────── xác nhận lại lần xoá trước (yêu cầu unconfirmed): chỉ kiểm từng SP ─────────

    private static YeuCauXacNhanLaiXoaSp Unconf(params long[] ids) => new(new YeuCauXoaSp(55, 777, "unsold", Math.Max(1, ids.Length)), ids);

    [Fact]
    public async Task XacNhanLai_KiemTungSp_ConFalseCaLiveVaNhap_BaoDaXoa_KhongDocDanhSach_NhuongDongBoSp()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        ext.Live.UnionWith(Dai(1, 3000).Where(i => i != 2950));          // 2950 đã mất khỏi live, không có ở nháp
        var hub = new HubGia { YeuCau = null, ChuaXacNhan = Unconf(2950) };
        var dongBo = 0;
        await TaoFlow(rig, hub, (s, ng, c) => { Interlocked.Increment(ref dongBo); return Task.FromResult<KeHoachGheSp?>(new KeHoachGheSp(3, false)); })
            .RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        var bao = Assert.Single(hub.DaBao);
        Assert.True(bao.DaXacNhan);
        Assert.False(bao.DungGiuaChung);
        Assert.Equal(new long[] { 2950 }, bao.DaXoa.ToArray());
        Assert.Empty(bao.ChuaXoa);
        Assert.Equal(new long[] { 2950 }, bao.DaGui.ToArray());
        Assert.Equal(0, ext.SoDocTrang);                                  // KHÔNG đọc danh sách (kể cả trang đầu)
        Assert.Equal(2, ext.SoKiem);                                      // live + nháp
        Assert.DoesNotContain("deleteLiveItems", ext.Actions);
        Assert.Equal(0, hub.SoGiu);                                       // unconfirmed không giữ chỗ
        Assert.Equal(0, dongBo);                                          // xác nhận lại có gửi request Shopee ⇒ nhường lượt cho đồng bộ SP
    }

    [Fact]
    public async Task XacNhanLai_XoaMem_TonTrue_KhongKetLuan_KhongBao_KhongDocDanhSach_GhiTrangThai()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { TrangThaiJson = "{\"status\":4,\"is_deleted\":true}" };
        ext.Live.UnionWith(Dai(1, 3000).Where(i => i != 2950));
        ext.XoaMem.Add(2950);                                             // get_product_info vẫn trả product_info
        var hub = new HubGia { YeuCau = null, ChuaXacNhan = Unconf(2950) };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Empty(hub.DaBao);                                          // chưa kết luận ⇒ yêu cầu vẫn unconfirmed
        Assert.Equal(0, ext.SoDocTrang);                                  // không leo thang sang đọc cả danh sách
        Assert.Equal(1, ext.SoKiem);
        Assert.True(rig.CoLog("kiểm 2950 xác nhận lại → ton=true, code=null, trạng thái {status:4, is_deleted:true}"));
        Assert.True(rig.CoLog("CHƯA kết luận hết"));
    }

    [Fact]
    public async Task XacNhanLai_ConODanhSachNhap_KhongKetLuan()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        ext.Draft.Add(5000);                                              // 5000 chỉ ở bản nháp — vẫn là còn tồn tại
        var hub = new HubGia { YeuCau = null, ChuaXacNhan = Unconf(5000) };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Empty(hub.DaBao);
        Assert.Equal(2, ext.SoKiem);
    }

    [Fact]
    public async Task XacNhanLai_Tran10IdMoiLuot_CachSau6Gio_DuKetLuanMoiBao()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);                            // Live / Draft rỗng ⇒ mọi id đã xoá
        var ids = Dai(1, 20).ToArray();
        var hub = new HubGia { YeuCau = null, ChuaXacNhan = Unconf(ids) };
        var dongBo = 0;
        var now = new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc);
        var flow = TaoFlow(rig, hub, (s, ng, c) => { Interlocked.Increment(ref dongBo); return Task.FromResult<KeHoachGheSp?>(new KeHoachGheSp(3, false)); });
        flow.DongHoGhe = () => now;

        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);      // lượt 1: kiểm 10 id (20 lệnh kiểm), chưa đủ ⇒ chưa báo
        Assert.Equal(20, ext.SoKiem);
        Assert.Empty(hub.DaBao);
        Assert.Equal(0, dongBo);

        var shopTruoc = ext.Dem("readSyncShop");
        now += TimeSpan.FromHours(1);
        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);      // lượt 2: trong 6 giờ ⇒ KHÔNG chạm Shopee, không chiếm lượt của đồng bộ SP
        Assert.Equal(20, ext.SoKiem);
        Assert.Equal(shopTruoc, ext.Dem("readSyncShop"));
        Assert.Equal(1, dongBo);

        now += TimeSpan.FromHours(6);
        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);      // lượt 3: quá 6 giờ ⇒ kiểm 10 id còn lại ⇒ đủ 20 ⇒ báo verified
        Assert.Equal(40, ext.SoKiem);
        var bao = Assert.Single(hub.DaBao);
        Assert.True(bao.DaXacNhan);
        Assert.Equal(20, bao.DaXoa.Count);
        Assert.Empty(bao.ChuaXoa);
        Assert.Equal(0, ext.SoDocTrang);
        Assert.Equal(1, dongBo);                                          // lượt 3 lại nhường
    }

    [Fact]
    public async Task XacNhanLai_Loi429_DungNgay_Phanh_KhongBao()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { Cho429Sau = 0 };
        var hub = new HubGia { YeuCau = null, ChuaXacNhan = Unconf(5000, 5001) };
        var flow = TaoFlow(rig, hub);
        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(1, ext.SoKiem);                                      // đúng MỘT lệnh bị 429
        Assert.Empty(hub.DaBao);
        var shopTruoc = ext.Dem("readSyncShop");
        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);      // phanh 2 lượt ghé
        Assert.Equal(shopTruoc, ext.Dem("readSyncShop"));
        Assert.Equal(1, ext.SoKiem);
    }

    [Fact]
    public async Task XacNhanLai_ShopIdLech_KhongKiemGi_KhongBao()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig) { ShopId = 999 };
        var hub = new HubGia { YeuCau = null, ChuaXacNhan = Unconf(5) };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Contains("readSyncShop", ext.Actions);
        Assert.Equal(0, ext.SoKiem);
        Assert.Equal(0, ext.SoDocTrang);
        Assert.Empty(hub.DaBao);
        Assert.True(rig.CoLog("KHÁC shop của yêu cầu"));
    }

    [Fact]
    public async Task KhongCoYeuCauChuaXacNhan_KhongDocShopee()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtXoa(rig);
        var hub = new HubGia { YeuCau = null, ChuaXacNhan = null };
        await TaoFlow(rig, hub).RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        Assert.Equal(1, hub.SoTimXn);
        Assert.DoesNotContain("readSyncShop", ext.Actions);
        Assert.Empty(hub.DaBao);
    }

    [Fact]
    public void PhanTichKiem_TrangThai_DinhDangVaGioiHan()
    {
        var kq = DongBoSanPham.PhanTichKiem("{\"ok\":true,\"ton\":true,\"code\":0,\"trangThai\":{\"status\":4,\"is_deleted\":false,\"tag\":\"x\",\"obj\":{\"a\":1},\"n\":null}}");
        Assert.True(kq.Ton);
        Assert.Equal(0, kq.Code);
        Assert.Equal("{status:4, is_deleted:false, tag:\"x\"}", kq.TrangThai);
        Assert.Null(DongBoSanPham.PhanTichKiem("{\"ok\":true,\"ton\":false,\"code\":4}").TrangThai);
        Assert.Null(DongBoSanPham.PhanTichKiem("{\"ok\":true,\"ton\":true,\"trangThai\":[1]}").TrangThai);
        var nhieu = string.Join(",", Enumerable.Range(0, 15).Select(i => "\"s" + i + "\":" + i));
        var cat = DongBoSanPham.PhanTichKiem("{\"ok\":true,\"ton\":true,\"trangThai\":{" + nhieu + "}}").TrangThai!;
        Assert.Equal(10, cat.Split(',').Length);
    }

    [Fact]
    public void HangSoQuota_DungTheoPlan()
    {
        Assert.Equal(100, ShopFlowRunner.TranSpXoaMoiLuotGhe);
        Assert.Equal(TimeSpan.FromMinutes(3), ShopFlowRunner.NganSachXoaMoiLuotGhe);
        Assert.Equal(2, ShopFlowRunner.LuotNghiSauPhanhXoa);
        Assert.Equal(5, ShopFlowRunner.TranSpKiemTungSpTruocXoa);
        Assert.Equal(10, ShopFlowRunner.TranIdXacNhanLaiMoiLuot);
        Assert.Equal(TimeSpan.FromHours(6), ShopFlowRunner.GianCachXacNhanLai);
    }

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
    [InlineData("{\"ok\":true,\"ketCuc\":\"mot-phan\",\"loi_ids\":[3,4]}", KetCucLoXoa.MotPhan)]
    [InlineData("{\"ok\":true,\"ketCuc\":\"mot-phan\",\"loi_ids\":[3,3]}", KetCucLoXoa.KhongRo)]      // trùng ⇒ không tin
    [InlineData("{\"ok\":true,\"ketCuc\":\"mot-phan\",\"loi_ids\":[\"x\"]}", KetCucLoXoa.KhongRo)]
    [InlineData("{\"ok\":true,\"ketCuc\":\"mot-phan\"}", KetCucLoXoa.KhongRo)]                        // thiếu danh sách ⇒ không phân biệt được
    [InlineData("rac", KetCucLoXoa.KhongRo)]
    [InlineData(null, KetCucLoXoa.KhongRo)]
    public void PhanTichGoiXoa(string? json, KetCucLoXoa mong)
        => Assert.Equal(mong, XoaSpTheoYeuCau.PhanTichGoiXoa(json).KetCuc);

    [Theory]
    [InlineData("{\"ok\":true,\"ketCuc\":\"tu-choi\",\"status\":429}", true)]
    [InlineData("{\"ok\":true,\"ketCuc\":\"tu-choi\",\"status\":403}", true)]
    [InlineData("{\"ok\":true,\"ketCuc\":\"tu-choi\",\"status\":200}", false)]    // code ≠ 0 (từ chối vì id) không phải giới hạn tần suất
    [InlineData("{\"ok\":true,\"ketCuc\":\"khong-ro\",\"status\":429}", false)]
    public void GoiXoa_LaChanTanSuat(string json, bool mong)
        => Assert.Equal(mong, XoaSpTheoYeuCau.PhanTichGoiXoa(json).LaChanTanSuat);
}
