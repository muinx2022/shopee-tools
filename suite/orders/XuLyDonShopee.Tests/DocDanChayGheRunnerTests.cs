using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// A3 + A8 (vòng sửa 1) — <see cref="ShopFlowRunner"/> chạy bước "đồng bộ SP đọc dần" qua CẦU NỐI THẬT (<see cref="BridgeTestRig"/>, cổng loopback trống — KHÔNG dùng 47821) với extension giả tối giản.
/// Dựng lại những gì bộ <c>DongBoSanPhamRunnerTests</c> cũ (xoá cùng luật "đọc trọn") từng khoá mà bản đọc dần chưa có bài nào:
/// <b>L6</b> <c>HuyLuotMoMuonAsync</c> — lượt mở MUỘN (sau khi runner bỏ bước hỏi) luôn có người đóng, đủ các ca của bảy bài <c>U1_*</c> cũ;
/// <b>L8</b> callback của App treo / ném / bỏ qua <c>ct</c> không làm hỏng shop và không kéo dài vòng; <b>T5</b> hạn cứng của lượt ghé (bỏ <c>CancelAfter</c> là treo);
/// <b>A8</b> người dùng Dừng giữa hai việc thì KHÔNG gửi việc thứ hai (khoá <c>ThrowIfCancellationRequested</c> ở đầu vòng việc).
/// </summary>
public class DocDanChayGheRunnerTests
{
    private const string Tinh = "Thanh Hóa";

    // ───────── Extension giả: đọc lệnh, trả lời tối giản, ghi lại MỌI lệnh ─────────

    private sealed class ExtMini : IAsyncDisposable
    {
        private readonly BridgeTestRig _rig;
        private readonly CancellationTokenSource _dung = new();
        private readonly Task _vong;
        private readonly ConcurrentQueue<string> _lenh = new();

        /// <summary>true ⇒ im lặng với <c>readSyncShop</c> (test dựng cho chắc chắn không lượt nào đi quá bước hỏi).</summary>
        public bool ImLangShop { get; set; }

        public ExtMini(BridgeTestRig rig)
        {
            _rig = rig;
            _vong = Task.Run(VongAsync);
        }

        public string[] Actions => _lenh.ToArray();

        public int Dem(string action) => _lenh.Count(a => a == action);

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
                    switch (action)
                    {
                        case "syncOrders":
                            await _rig.GuiAsync(new { action = "pageData", kind = "orders", data = "[]" });
                            break;
                        case "readProductCount":
                            await _rig.GuiAsync(new { action = "pageData", kind = "productCount", data = "{\"tongSp\": 5, \"gioiHanSp\": 1000}" });
                            break;
                        case "readSyncShop" when !ImLangShop:
                            await Tra("productShop", goc.GetProperty("token").GetString()!, "{\"ok\":true,\"shopId\":777,\"shopName\":\"shop1\"}");
                            break;
                        case "readProductPage":
                            await Tra("productPage", goc.GetProperty("token").GetString()!,
                                "{\"ok\":true,\"items\":[],\"next\":null,\"pageInfo\":\"{}\",\"total\":0,\"size\":48,\"soDong\":0,\"soKhongDocDuoc\":0,\"soThieuKhoaSku\":0}");
                            break;
                    }
                }
            }
            catch { /* rig đóng */ }
        }

        public ValueTask DisposeAsync()
        {
            try { _dung.Cancel(); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Bộ callback giả ghi lại cái được gọi.</summary>
    private sealed class Goi
    {
        public readonly ConcurrentQueue<string> Huy = new();
        public readonly ConcurrentQueue<bool> HuyNguoiDung = new();
        public Func<string, bool, Task> Huy_ => (s, nguoiDung) => { Huy.Enqueue(s); HuyNguoiDung.Enqueue(nguoiDung); return Task.CompletedTask; };
    }

    private static readonly KeHoachGheSp KeHoach = new(3, true);

    private static async Task ChoAsync(Func<bool> dieuKien, int giay = 10)
    {
        var han = DateTime.UtcNow.AddSeconds(giay);
        while (DateTime.UtcNow < han && !dieuKien()) { await Task.Delay(15); }
        Assert.True(dieuKien(), "quá hạn chờ điều kiện");
    }

    // ═════════════════════════ L8 — callback của App treo / ném / không theo ct ═════════════════════════

    [Fact]
    public async Task L8_CallbackKetThucNem_ShopVanXong_KhongNem_RunnerBaoHuy()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var g = new Goi();
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: (s, ng, c) => Task.FromResult<KeHoachGheSp?>(new KeHoachGheSp(3, false)),   // chỉ làm việc phía Hub ⇒ chạy thẳng tới callback kết thúc
            ketThucGheSp: (s, k, c) => throw new InvalidOperationException("DB hỏng"),
            xacMinhShopSp: (s, id, ten, c) => Task.FromResult(true), huyDongBoSp: g.Huy_);

        var kq = await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);

        Assert.Equal((0, 0), kq);
        Assert.True(rig.CoLog("lỗi"));
        await ChoAsync(() => g.Huy.Count == 1);                                   // callback kết thúc không chạy hết ⇒ lượt còn mở ⇒ runner báo huỷ (App đóng bằng lỗi shop)
        Assert.Equal(new[] { false }, g.HuyNguoiDung.ToArray());
    }

    [Fact]
    public async Task L8_HoiAppNem_ThiKhongDocShopee_KhongMoLuot()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var g = new Goi();
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: (s, ng, c) => throw new InvalidOperationException("DB hỏng"),
            ketThucGheSp: (s, k, c) => Task.CompletedTask, xacMinhShopSp: (s, id, ten, c) => Task.FromResult(true), huyDongBoSp: g.Huy_);

        var kq = await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        await Task.Delay(200);

        Assert.Equal((0, 0), kq);
        Assert.DoesNotContain("readSyncShop", ext.Actions);                       // không chắc ⇒ không đọc
        Assert.DoesNotContain("readProductPage", ext.Actions);
        Assert.Empty(g.Huy);                                                      // hỏi lỗi ⇒ chưa có lượt nào để đóng
    }

    [Fact]
    public async Task L8_CallbackKetThucTreoKhongTheoToken_BiRunnerCatDungHan_ShopVanXong_BaoHuy()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var g = new Goi();
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: (s, ng, c) => Task.FromResult<KeHoachGheSp?>(new KeHoachGheSp(3, false)),
            ketThucGheSp: (s, k, c) => new TaskCompletionSource().Task,           // Hub treo, bỏ qua token
            xacMinhShopSp: (s, id, ten, c) => Task.FromResult(true), huyDongBoSp: g.Huy_);
        flow.HanChoGoiApp = TimeSpan.FromMilliseconds(200);

        // Trần AN TOÀN 60s (không phải luật): callback treo mà runner không cắt đúng hạn thì lượt treo mãi ⇒ quá trần ⇒ đỏ; đồng hồ máy chậm thì không làm đỏ.
        var kq = await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((0, 0), kq);
        Assert.True(rig.CoLog("không phản hồi"));
        await ChoAsync(() => g.Huy.Count == 1);
        Assert.Equal(new[] { false }, g.HuyNguoiDung.ToArray());                  // runner bỏ vì quá hạn ⇒ KHÔNG phải người dùng huỷ
    }

    [Fact]
    public async Task L8_HoiAppTreoKhongTheoToken_BiCat_KhongDocShopee_ShopVanXong()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var g = new Goi();
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: (s, ng, c) => new TaskCompletionSource<KeHoachGheSp?>().Task,   // treo, bỏ qua token
            ketThucGheSp: (s, k, c) => Task.CompletedTask, xacMinhShopSp: (s, id, ten, c) => Task.FromResult(true), huyDongBoSp: g.Huy_);
        flow.HanChoHoiApp = TimeSpan.FromMilliseconds(100);

        var kq = await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
        await Task.Delay(200);

        Assert.Equal((0, 0), kq);
        Assert.DoesNotContain("readSyncShop", ext.Actions);
        Assert.True(rig.CoLog("không phản hồi"));
        Assert.Empty(g.Huy);                                                      // task hỏi KHÔNG BAO GIỜ xong ⇒ không có lượt nào để đóng
    }

    /// <summary>
    /// Callback CÓ tôn trọng token (đợi vô hạn theo token): hạn của chặng cắt nó bằng CHÍNH token đó (log "quá …s, bỏ"), không phải đợi tới lưới dự phòng "han + 5 giây" (log "không phản hồi").
    /// Cả hai đường đều cho kết quả giống nhau (không đọc Shopee), chỉ khác độ trễ — nên khoá bằng câu log chứ không bằng đồng hồ.
    /// </summary>
    [Fact]
    public async Task L8_HoiAppTonTrongToken_BiCatBangTokenCuaChang_KhongDoiLuoiDuPhong()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: async (s, ng, c) => { await Task.Delay(Timeout.Infinite, c); return null; },
            ketThucGheSp: (s, k, c) => Task.CompletedTask, xacMinhShopSp: (s, id, ten, c) => Task.FromResult(true));
        flow.HanChoHoiApp = TimeSpan.FromMilliseconds(100);

        var kq = await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((0, 0), kq);
        Assert.True(rig.CoLog("hỏi lịch đồng bộ SP — quá"), "hạn chặng phải cắt callback bằng token của chặng");
        Assert.False(rig.CoLog("không phản hồi"), "bị cắt bởi lưới dự phòng han + 5 giây nghĩa là token của chặng không được huỷ đúng hạn");
        Assert.DoesNotContain("readSyncShop", ext.Actions);
    }

    [Fact]
    public async Task L8_XacMinhTreoKhongTheoToken_BiCat_KhongDocTrangNao_RunnerBaoHuyKhongPhaiNguoiDung()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var g = new Goi();
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: (s, ng, c) => Task.FromResult<KeHoachGheSp?>(KeHoach),
            ketThucGheSp: (s, k, c) => Task.CompletedTask,
            xacMinhShopSp: (s, id, ten, c) => new TaskCompletionSource<bool>().Task,   // treo, bỏ qua token
            huyDongBoSp: g.Huy_,
            viecKeTiepSp: (s, c) => Task.FromResult<ViecGheSp?>(new ViecTrangSp("live", null, 1, 0)),
            nhanKetQuaViecSp: (s, kq, c) => Task.FromResult(HuongSauViec.TiepTuc));
        flow.HanChoHoiApp = TimeSpan.FromMilliseconds(100);

        var kq = await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((0, 0), kq);
        Assert.Equal(1, ext.Dem("readSyncShop"));
        Assert.DoesNotContain("readProductPage", ext.Actions);                    // chưa xác minh được ⇒ không đọc trang nào
        await ChoAsync(() => g.Huy.Count == 1);
        Assert.Equal(new[] { false }, g.HuyNguoiDung.ToArray());
    }

    // ═════════════════════════ T5 — hạn cứng của lượt ghé ═════════════════════════

    /// <summary>
    /// Lượt ghé nghỉ giữa hai việc (nghỉ không bao giờ kết thúc, chỉ dừng theo token) mà hạn cứng bị gỡ thì lượt ghé TREO VÔ HẠN. Có <c>CancelAfter(HanCungGheSp)</c> (rút còn 300 ms ở test) ⇒ chặng bị cắt,
    /// callback kết thúc nhận <c>HetGioLuotGhe = true</c> (App bỏ dữ liệu), vòng đi tiếp. Trần an toàn 30 giây không phải luật.
    /// </summary>
    [Fact]
    public async Task T5_HanCungLuotGhe_CatChangDangNghi_KetThucNhanHetGio_KhongTreoVoHan()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var g = new Goi();
        var cuoi = new TaskCompletionSource<KetQuaCuoiGhe>(TaskCreationOptions.RunContinuationsAsynchronously);
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: (s, ng, c) => Task.FromResult<KeHoachGheSp?>(KeHoach),
            ketThucGheSp: (s, k, c) => { cuoi.TrySetResult(k); return Task.CompletedTask; },
            xacMinhShopSp: (s, id, ten, c) => Task.FromResult(true),
            huyDongBoSp: g.Huy_,
            viecKeTiepSp: (s, c) => Task.FromResult<ViecGheSp?>(new ViecTrangSp("live", null, 1, 0)),
            nhanKetQuaViecSp: (s, kq, c) => Task.FromResult(HuongSauViec.TiepTuc))
        {
            HanCungGheSp = TimeSpan.FromMilliseconds(300),
            NghiGiuaViecSp = (d, c) => Task.Delay(Timeout.Infinite, c),           // nghỉ mãi — chỉ hạn cứng mới cứu được
        };

        var kq = await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal((0, 0), kq);
        var k = await cuoi.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(k.HetGioLuotGhe);
        Assert.Null(k.ShopCuoi);
        Assert.True(rig.CoLog("quá hạn cứng"));
        Assert.Equal(0, ext.Dem("readProductPage"));                              // đang nghỉ trước việc đầu thì hết giờ: chưa gửi trang nào
        Assert.Empty(g.Huy);                                                      // callback kết thúc đã chạy hết ⇒ lượt đã đóng, không báo huỷ
    }

    [Fact]
    public async Task T5_HanCungMacDinhLaBonPhut()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null);
        Assert.Equal(TimeSpan.FromMinutes(4), flow.HanCungGheSp);
        Assert.Equal(DocDanSp.HanCungLuotGhe, flow.HanCungGheSp);
    }

    // ═════════════════════════ A8 — Dừng giữa hai việc ═════════════════════════

    /// <summary>
    /// Người dùng bấm Dừng NGAY sau khi nhận kết quả việc đầu. Nghỉ giữa việc ở đây KHÔNG ném theo token (trong production <c>Task.Delay(15–25 giây, ct)</c> ném — nhưng một khoảng nghỉ vừa hết đúng lúc bấm Dừng thì không):
    /// chỉ <c>hanGhe.ThrowIfCancellationRequested()</c> ở đầu vòng việc chặn việc thứ hai bay xuống extension. Bỏ dòng đó ⇒ extension nhận <c>readProductPage</c> lần hai SAU khi người dùng Dừng.
    /// </summary>
    [Fact]
    public async Task A8_NguoiDungDungGiuaHaiViec_VongViecDungNgay_KhongGuiViecThuHai()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var g = new Goi();
        using var cts = new CancellationTokenSource();
        var soNhan = 0;
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: (s, ng, c) => Task.FromResult<KeHoachGheSp?>(KeHoach),
            ketThucGheSp: (s, k, c) => Task.CompletedTask,
            xacMinhShopSp: (s, id, ten, c) => Task.FromResult(true),
            huyDongBoSp: g.Huy_,
            viecKeTiepSp: (s, c) => Task.FromResult<ViecGheSp?>(new ViecTrangSp("live", null, 1, 0)),
            nhanKetQuaViecSp: (s, kq, c) => { if (Interlocked.Increment(ref soNhan) == 1) { cts.Cancel(); } return Task.FromResult(HuongSauViec.TiepTuc); })
        {
            NghiGiuaViecSp = (d, c) => Task.CompletedTask,
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flow.RunShopOrdersAsync("id", "shop1", 0, cts.Token));
        await Task.Delay(300);                                                    // để extension giả kịp nhận (và ghi) lệnh nếu có lệnh thứ hai bay

        Assert.Equal(1, ext.Dem("readProductPage"));
        Assert.Equal(1, soNhan);
        await ChoAsync(() => g.Huy.Count == 1);
        Assert.Equal(new[] { true }, g.HuyNguoiDung.ToArray());                   // người dùng huỷ ⇒ App hoàn lần thử
    }

    // ═════════════════════════ L6 — HuyLuotMoMuonAsync (lượt mở muộn luôn có người đóng) ═════════════════════════

    private static (GheKit Kit, DongBoSanPhamVong Vong) DungVongThat()
    {
        var kit = new GheKit();
        kit.Shops(true, "s1");
        kit.Sv.Results.DatYeuCauDongBoSp(kit.Acc, "MA1");
        return (kit, kit.Vong());
    }

    private static ShopFlowRunner RunnerVoiDuoc(BridgeTestRig rig, DongBoSanPhamVong vong, Func<string, TimeSpan, CancellationToken, Task<KeHoachGheSp?>> duoc)
        => new(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: duoc, ketThucGheSp: vong.KetThucGheAsync, xacMinhShopSp: vong.XacMinhShopAsync, huyDongBoSp: vong.HuyAsync,
            viecKeTiepSp: vong.ViecKeTiepAsync, nhanKetQuaViecSp: vong.NhanKetQuaViecAsync)
        {
            HanChoDocShop = TimeSpan.FromSeconds(8),
            HanChoDocTrang = TimeSpan.FromSeconds(8),
            HanChoKiemSp = TimeSpan.FromSeconds(8),
        };

    /// <summary>Đúng "khe": App ĐÃ mở lượt (kế hoạch) rồi người dùng mới Dừng — runner thấy ct huỷ TRƯỚC khi nhận kết quả bước hỏi.</summary>
    [Fact]
    public async Task L6_DuocTraKeHoach_RoiCtMoiThayHuy_QuaRunnerThat_LuotMoMuonDuocDong_HoanLanThu()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig) { ImLangShop = true };
        var (kit, vong) = DungVongThat();
        using var _ = kit;
        using var cts = new CancellationTokenSource();
        var flow = RunnerVoiDuoc(rig, vong, async (s, ng, c) => { var r = await vong.DuocDongBoAsync(s, ng, CancellationToken.None); cts.Cancel(); return r; });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flow.RunShopOrdersAsync("id", "s1", 0, cts.Token));

        await ChoAsync(() => !vong.CoLuotDangMo);                                  // đột biến "bỏ lưới gắn huỷ cho task duoc" đỏ ở đây: lượt mồ côi
        var d = kit.D("s1");
        Assert.Null(d.SpSyncThuAt);                                                // người dùng huỷ ⇒ HOÀN
        Assert.Equal(0, d.SpYeuCauLan);
        Assert.Equal("MA1", d.SpYeuCau);
        Assert.Null(d.SpSyncLoi);
    }

    [Fact]
    public async Task L6_DuocXongMuonSauKhiRunnerBoViQuaHan_LuotMoMuonDuocDongBangLoiShop_TinhLan()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var (kit, vong) = DungVongThat();
        using var _ = kit;
        // Hook KHÔNG hợp tác với token: runner chỉ bỏ sau han + 5 giây (lưới dự phòng của ChayCoHanAsync) — App mở lượt SAU đó (5,7 giây).
        var flow = RunnerVoiDuoc(rig, vong, async (s, ng, c) => { await Task.Delay(5700); return await vong.DuocDongBoAsync(s, ng, CancellationToken.None); });
        flow.HanChoHoiApp = TimeSpan.FromMilliseconds(50);

        var kq = await flow.RunShopOrdersAsync("id", "s1", 0, CancellationToken.None);       // runner bỏ bước hỏi vì quá hạn, shop vẫn "xong"

        Assert.Equal((0, 0), kq);
        Assert.DoesNotContain("readSyncShop", ext.Actions);
        await ChoAsync(() => kit.D("s1").SpSyncLanLoi == 1);                       // App mở lượt MUỘN (sau khi runner đi) rồi continuation đóng nó
        Assert.False(vong.CoLuotDangMo);
        var d = kit.D("s1");
        Assert.NotNull(d.SpSyncThuAt);                                             // quá hạn không phải người dùng huỷ ⇒ lỗi shop, TÍNH lần thử (không hoàn)
        Assert.Equal(1, d.SpYeuCauLan);
    }

    [Theory]
    [InlineData("false-muon")]
    [InlineData("nem-muon")]
    [InlineData("false-binh-thuong")]
    public async Task L6_DuocTraFalseHoacNem_DuLaMuon_KhongGoiHuy(string kieu)
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var g = new Goi();
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: async (s, ng, c) =>
            {
                await Task.Delay(kieu == "false-binh-thuong" ? 0 : 5700);          // không hợp tác với token: runner bỏ sau han + 5 giây rồi task mới xong
                if (kieu == "nem-muon") { throw new InvalidOperationException("DB hỏng"); }
                return null;
            },
            ketThucGheSp: (s, k, c) => Task.CompletedTask, xacMinhShopSp: (s, id, ten, c) => Task.FromResult(true), huyDongBoSp: g.Huy_);
        flow.HanChoHoiApp = kieu == "false-binh-thuong" ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(50);

        await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        await Task.Delay(1500);

        Assert.Empty(g.Huy);                                                       // task trả null / ném ⇒ không có lượt nào để đóng
        Assert.DoesNotContain("readSyncShop", ext.Actions);
    }

    [Fact]
    public async Task L6_DuocTraKeHoachNgayLucCtHuy_DuongLuotMo_GoiHuyDungMotLan()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig) { ImLangShop = true };
        var g = new Goi();
        using var cts = new CancellationTokenSource();
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null,
            duocDongBoSp: (s, ng, c) => { cts.Cancel(); return Task.FromResult<KeHoachGheSp?>(KeHoach); },    // xong SẴN với kế hoạch, ct huỷ cùng lúc
            ketThucGheSp: (s, k, c) => Task.CompletedTask, xacMinhShopSp: (s, id, ten, c) => Task.FromResult(true), huyDongBoSp: g.Huy_);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flow.RunShopOrdersAsync("id", "shop1", 0, cts.Token));
        await Task.Delay(300);

        Assert.Equal(new[] { "shop1" }, g.Huy.ToArray());                           // đúng MỘT lần: đường `luotMo` hoặc đường lưới, không cả hai
        Assert.Equal(new[] { true }, g.HuyNguoiDung.ToArray());
    }

    /// <summary>
    /// STRESS trên App thật: người dùng Dừng ở nhiều thời điểm quanh bước hỏi (cờ huỷ bắn từ ngay trong <c>UrlHubHienTai</c>, lệch từ 0 tới ~40 lần SpinWait). Extension giả im lặng với shop_info nên shop
    /// chỉ có thể kết thúc bằng huỷ. Sau MỖI lần: KHÔNG lượt mồ côi, cờ UI hạ, lần thử HOÀN, yêu cầu còn nguyên.
    /// </summary>
    [Fact]
    public async Task L6_Stress_DungOMoiThoiDiemQuanhBuocHoi_KhongLuotMoCoi_CoUiHa_LanThuHoan()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig) { ImLangShop = true };
        var (kit, _) = DungVongThat();
        using var _k = kit;
        for (var i = 0; i < 120; i++)
        {
            using var cts = new CancellationTokenSource();
            var vong = kit.Vong(seed: i);
            bool? coUi = null;
            void NgheCo(long a, string nhan, bool dang) => coUi = dang;
            kit.Sv.ShopSpSyncChanged += NgheCo;
            try
            {
                var spin = (i % 40) * 400;
                kit.Sv.UrlHubHienTai = () => { _ = Task.Run(() => { Thread.SpinWait(spin); cts.Cancel(); }); return "https://hub.test"; };
                var flow = RunnerVoiDuoc(rig, vong, vong.DuocDongBoAsync);
                try { await flow.RunShopOrdersAsync("id", "s1", 0, cts.Token); } catch (OperationCanceledException) { }

                await ChoAsync(() => !vong.CoLuotDangMo, 5);
                var d = kit.D("s1");
                Assert.False(vong.CoLuotDangMo, $"lượt mồ côi ở lần {i}");
                Assert.Null(d.SpSyncThuAt);
                Assert.Equal(0, d.SpYeuCauLan);
                Assert.Equal("MA1", d.SpYeuCau);
                Assert.Null(d.SpSyncLoi);
                Assert.NotEqual(true, coUi);                                        // cờ "đang đồng bộ…" không kẹt bật
            }
            finally
            {
                kit.Sv.ShopSpSyncChanged -= NgheCo;
            }
        }
    }

    [Fact]
    public async Task L6_NguoiDungDungKhiBuocHoiDangTreo_AppMoLuotMuon_ContinuationDongBangHoan()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig) { ImLangShop = true };
        var (kit, vong) = DungVongThat();
        using var _ = kit;
        using var cts = new CancellationTokenSource();
        // Hook KHÔNG hợp tác với token, mở lượt sau 3 giây — lâu sau khi người dùng Dừng và runner đã đi.
        var flow = RunnerVoiDuoc(rig, vong, async (s, ng, c) => { await Task.Delay(3000); return await vong.DuocDongBoAsync(s, ng, CancellationToken.None); });
        cts.CancelAfter(700);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flow.RunShopOrdersAsync("id", "s1", 0, cts.Token));
        Assert.False(vong.CoLuotDangMo);                                            // lúc runner đi, lượt CHƯA mở

        await Task.Delay(3500);                                                     // chờ App mở lượt muộn (3 giây) và continuation đóng nó
        Assert.False(vong.CoLuotDangMo);                                            // đột biến "bỏ lưới gắn huỷ" ⇒ lượt mồ côi, đỏ ở đây
        var d = kit.D("s1");
        Assert.Null(d.SpSyncThuAt);                                                 // cờ = ct đã huỷ tại lúc runner bỏ ⇒ người dùng huỷ ⇒ HOÀN (đột biến "cờ luôn false" đỏ ở đây)
        Assert.Equal(0, d.SpYeuCauLan);
        Assert.Equal("MA1", d.SpYeuCau);
        Assert.Null(d.SpSyncLoi);
        Assert.Equal(0, d.SpSyncLanLoi);
    }

    [Fact]
    public async Task L6_HuyLuotMoMuon_TaskXongSan_ChiKeHoachMoiGoiHuy_KemCoDung_ChoTrongFinally()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var g = new Goi();
        var r = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null, huyDongBoSp: g.Huy_);

        await r.HuyLuotMoMuonAsync(Task.FromResult<KeHoachGheSp?>(null), "a", false);
        await r.HuyLuotMoMuonAsync(Task.FromException<KeHoachGheSp?>(new InvalidOperationException("ném")), "a", false);
        await r.HuyLuotMoMuonAsync(Task.FromCanceled<KeHoachGheSp?>(new CancellationToken(true)), "a", true);
        Assert.Empty(g.Huy);                                                        // null / ném / huỷ ⇒ không có lượt nào để đóng (đột biến "bỏ kiểm Result" đỏ ở đây)

        await r.HuyLuotMoMuonAsync(Task.FromResult<KeHoachGheSp?>(KeHoach), "b", true);
        await r.HuyLuotMoMuonAsync(Task.FromResult<KeHoachGheSp?>(KeHoach), "c", false);
        Assert.Equal(new[] { "b", "c" }, g.Huy.ToArray());                          // xong SẴN ⇒ gọi và CHỜ ngay (đã xong khi await trả về)
        Assert.Equal(new[] { true, false }, g.HuyNguoiDung.ToArray());              // cờ đi nguyên vẹn
    }

    [Fact]
    public async Task L6_HuyLuotMoMuon_TaskChuaXong_KhongCho_GanContinuation_ChiKeHoachMoiGoiHuy_KhongDeExceptionRoi()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var g = new Goi();
        var r = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null, huyDongBoSp: g.Huy_);
        var coKeHoach = new TaskCompletionSource<KeHoachGheSp?>();
        var coNull = new TaskCompletionSource<KeHoachGheSp?>();
        var coNem = new TaskCompletionSource<KeHoachGheSp?>();

        await r.HuyLuotMoMuonAsync(coKeHoach.Task, "t", true).WaitAsync(TimeSpan.FromSeconds(60));    // KHÔNG chờ task chưa xong
        await r.HuyLuotMoMuonAsync(coNull.Task, "f", false).WaitAsync(TimeSpan.FromSeconds(60));
        await r.HuyLuotMoMuonAsync(coNem.Task, "n", false).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Empty(g.Huy);

        coNull.SetResult(null);
        coNem.SetException(new InvalidOperationException("ném muộn"));
        coKeHoach.SetResult(KeHoach);
        await ChoAsync(() => g.Huy.Count == 1);
        await Task.Delay(300);

        Assert.Equal(new[] { "t" }, g.Huy.ToArray());                               // null / ném muộn ⇒ không gọi; kế hoạch muộn ⇒ gọi đúng một lần
        Assert.Equal(new[] { true }, g.HuyNguoiDung.ToArray());
        GC.Collect(); GC.WaitForPendingFinalizers();                                // exception chưa quan sát sẽ nổ ở finalizer — không được rơi
    }

    /// <summary>
    /// A9 qua runner THẬT: người dùng Dừng ĐÚNG lúc Hub vừa trả danh sách seller shop (khe giữa "hỏi Hub" và "mở lượt ghé" trong <c>DuocDongBoAsync</c>) ⇒ runner ném huỷ, extension không nhận <c>readSyncShop</c>, App không
    /// còn lượt mở và không tính lần thử. Cặp với bài tầng Vòng <c>A9_CtHuyDungKheSauKhiHubTraSellerShops_…</c> (DocDanVongSuaATests) khoá đúng <c>ct.ThrowIfCancellationRequested()</c> ở cửa mở lượt.
    /// </summary>
    [Fact]
    public async Task A9_DungDungKheSauKhiHoiHub_QuaRunnerThat_KhongGuiReadSyncShop_KhongMoLuot_KhongTinhLanThu()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var (kit, vong) = DungVongThat();
        using var _ = kit;
        using var cts = new CancellationTokenSource();
        kit.Hub.SauThaoTac = op => { if (op == "sellers") { cts.Cancel(); } };
        var flow = RunnerVoiDuoc(rig, vong, vong.DuocDongBoAsync);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flow.RunShopOrdersAsync("id", "s1", 0, cts.Token));
        await Task.Delay(400);                                                      // chờ xem có lệnh nào lọt ra sau cùng không

        Assert.Equal(1, kit.Hub.Dem("sellers"));
        Assert.Equal(0, ext.Dem("readSyncShop"));
        Assert.False(vong.CoLuotDangMo);
        var d = kit.D("s1");
        Assert.Null(d.SpSyncThuAt);
        Assert.Equal(0, d.SpYeuCauLan);
        Assert.Equal("MA1", d.SpYeuCau);
    }
}
