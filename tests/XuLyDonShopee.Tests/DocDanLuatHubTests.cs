using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// A3 (vòng sửa 1) — DỰNG LẠI các luật "hỏi Hub trước khi đụng Shopee" mà plan 2026-11-30 từng khoá bằng <c>DongBoSanPhamVongTests</c> (xoá cùng luật đọc trọn) nhưng bản đọc dần chưa có bài nào:
/// <b>L1</b> Hub không trả lời danh sách seller shop ⇒ tắt vòng; <b>L2 / L2b</b> hỏi Hub quá 15 giây bị cắt, không treo vòng; <b>L4</b> shop có lỗi mà Hub có lượt đồng bộ mới hơn ⇒ ghi nhận, xoá lỗi;
/// <b>L5</b> Hub vừa đồng bộ gần đây ⇒ ghi mốc của Hub, KHÔNG đụng Shopee. Cùng kịch bản, cùng điều khẳng định như bản cũ, chỉ đổi đường vào sang <see cref="GheKit"/>.
/// </summary>
public class DocDanLuatHubTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);

    private readonly GheKit _k = new();
    private int _soLanHoiSellerShops;

    public void Dispose() => _k.Dispose();

    /// <summary>Hub giả trả đúng danh sách seller shop này (null = Hub không trả lời), đếm số lần hỏi.</summary>
    private void DatSellerShops(IReadOnlyList<SellerShopTrenHub>? ds)
        => _k.Sv.LaySellerShopsTuHub = ct => { Interlocked.Increment(ref _soLanHoiSellerShops); return Task.FromResult(ds); };

    private static SellerShopTrenHub Sell(long id, long? ordersShopId = null, long live = 0, DateTimeOffset? lastSync = null, long draft = 0)
        => new(id, "n", lastSync, ordersShopId, live + draft, new Dictionary<string, long> { ["live"] = live, ["draft"] = draft });

    private XuLyDonShopee.Core.Data.TrangThaiDongBoSp D(string login) => _k.D(login);

    private bool KhongDungShopee => _k.Shopee.SoShop + _k.Shopee.SoTrang + _k.Shopee.SoKiem == 0;

    // ═════════════════════════ L1 ═════════════════════════

    /// <summary>16 shop × yêu cầu của nút mà Hub không trả lời danh sách ⇒ hỏi MỘT lần cả vòng, tắt vòng, KHÔNG request Shopee nào, KHÔNG tính lần thử, yêu cầu giữ nguyên.</summary>
    [Fact]
    public async Task L1_HubKhongTraLoiDanhSach_TatCaVong_KhongDocShopee_KhongTinhLanThu_GiuYeuCau()
    {
        var ls = Enumerable.Range(1, 16).Select(i => "s" + i).ToArray();
        _k.Shops(true, ls);
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "MA1");
        DatSellerShops(null);                              // Hub 502 / treo: hook trả null
        var v = _k.Vong();

        var soMo = 0;
        foreach (var l in ls)
        {
            if ((await _k.ChayGhe(v, l)).Mo) { soMo++; }
        }

        Assert.Equal(0, soMo);
        Assert.True(v.VongDaTat);
        Assert.Equal(1, _soLanHoiSellerShops);             // hỏi MỘT lần cho cả vòng, không nã Hub chết 16 lần
        Assert.True(KhongDungShopee);
        Assert.All(ls, l => { var d = D(l); Assert.Equal("MA1", d.SpYeuCau); Assert.Equal(0, d.SpYeuCauLan); Assert.Null(d.SpSyncThuAt); Assert.Null(d.SpSyncLoi); });
        Assert.True(_k.CoLog("TẮT bước này cho hết vòng"));
    }

    /// <summary>Cả trên nút lẫn shop CHƯA có sp_shop_id (bản đầu chỉ hỏi Hub ở shop đã có): Hub im ⇒ vẫn không mở lượt.</summary>
    [Fact]
    public async Task L1_HubKhongTraLoi_CaTrenNut_VaShopChuaCoSpShopId()
    {
        _k.Shops(true, "a");
        _k.Sv.Settings.SetSpSyncTuDong(false);
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "MA1");
        DatSellerShops(null);
        var v = _k.Vong();

        Assert.False((await _k.ChayGhe(v, "a")).Mo);

        Assert.Equal(1, _soLanHoiSellerShops);
        Assert.True(v.VongDaTat);
        Assert.True(KhongDungShopee);
    }

    // ═════════════════════════ L2 / L2b ═════════════════════════

    /// <summary>
    /// Hook Hub treo mãi VÀ bỏ qua token: hạn hỏi (rút còn 200 ms) phải cắt được — không thì lượt treo, vòng treo. Trần an toàn 60 giây KHÔNG phải luật: nếu hạn hỏi không cắt, test đỏ vì quá trần,
    /// không vì máy chậm. Kèm hằng production = 15 giây.
    /// </summary>
    [Fact]
    public async Task L2_HoiHubQuaHan_BiCatDungHan_KhongTreoVong_HanProductionLa15Giay()
    {
        _k.Shops(true, "a");
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "MA1");
        _k.Sv.LaySellerShopsTuHub = ct => new TaskCompletionSource<IReadOnlyList<SellerShopTrenHub>?>().Task;   // treo, bỏ qua token
        var v = _k.Vong(hanHoi: TimeSpan.FromMilliseconds(200));

        var kq = await v.DuocDongBoAsync("a", GheKit.NganSachMacDinh, default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Null(kq);
        Assert.True(v.VongDaTat);
        Assert.True(KhongDungShopee);
        Assert.Equal(15, DongBoSanPhamVong.HanHoiHub.TotalSeconds);
    }

    /// <summary>L2b: hook CÓ tôn trọng token (đợi vô hạn theo token) — hạn hỏi cắt bằng chính token đó, vòng cũng không treo, và lần hỏi sau trong vòng không hỏi lại.</summary>
    [Fact]
    public async Task L2b_HoiHubQuaHan_HookTonTrongToken_CungBiCat_VaKhongHoiLaiTrongVong()
    {
        _k.Shops(true, "a", "b");
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "MA1");
        var soLan = 0;
        _k.Sv.LaySellerShopsTuHub = async ct =>
        {
            Interlocked.Increment(ref soLan);
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };
        var v = _k.Vong(hanHoi: TimeSpan.FromMilliseconds(200));

        Assert.Null(await v.DuocDongBoAsync("a", GheKit.NganSachMacDinh, default).WaitAsync(TimeSpan.FromSeconds(60)));
        Assert.Null(await v.DuocDongBoAsync("b", GheKit.NganSachMacDinh, default).WaitAsync(TimeSpan.FromSeconds(60)));

        Assert.Equal(1, soLan);
        Assert.True(v.VongDaTat);
        Assert.Equal("MA1", D("b").SpYeuCau);
        Assert.Null(D("b").SpSyncThuAt);
    }

    // ═════════════════════════ L4 ═════════════════════════

    /// <summary>
    /// Ba shop quá hạn 14 ngày, đều có lỗi 3 lần (khoảng chờ 96 giờ) và KHÔNG có yêu cầu: a — Hub có lượt MỚI hơn lần thử, trong 14 ngày ⇒ ghi nhận mốc, xoá lỗi, KHÔNG đọc Shopee; b — lượt Hub cũ hơn lần thử ⇒ giữ lỗi;
    /// c — Hub mới hơn lần thử nhưng quá 14 ngày ⇒ không tính là "gần đây", vẫn tới hạn ⇒ ĐỌC Shopee. Hỏi Hub đúng MỘT lần cho cả vòng.
    /// </summary>
    [Fact]
    public async Task L4_ShopCoLoiKhongYeuCau_HubCoLuotMoiHonLanThu_GhiNhanXoaLoi_KhongDocShopee_HoiHubMotLanMoiVong()
    {
        _k.Shops(true, "a", "b", "c");
        var r = _k.Sv.Results;
        foreach (var (l, id, thuTruoc) in new[] { ("a", "11", T0.AddHours(-30)), ("b", "22", T0.AddHours(-30)), ("c", "33", T0.AddDays(-16)) })
        {
            r.GhiDongBoSpThanhCong(_k.Acc, l, id, T0.AddDays(-20), null, tenKhop: false);   // quá hạn 14 ngày; tên không khớp ⇒ không có nhánh thử ghép lại (đếm số lần hỏi Hub cho sạch)
            r.BatDauThuDongBoSp(_k.Acc, l, thuTruoc);                                       // lần thử gần nhất...
            for (var i = 0; i < 3; i++) { r.GhiDongBoSpLoi(_k.Acc, l, "HTTP 500"); }        // ...thất bại 3 lần liên tiếp ⇒ khoảng chờ 96 giờ
        }

        var mocMoi = new DateTimeOffset(T0.AddHours(-10));          // a: MỚI hơn lần thử (30 giờ trước), trong 14 ngày ⇒ ghi nhận
        var mocCu = new DateTimeOffset(T0.AddHours(-40));           // b: CŨ hơn lần thử ⇒ không phải lượt "sau" lần thử
        var mocQuaHan = new DateTimeOffset(T0.AddDays(-15));        // c: mới hơn lần thử (16 ngày trước) NHƯNG quá 14 ngày
        DatSellerShops(new List<SellerShopTrenHub> { Sell(11, 1, 5, mocMoi), Sell(22, 2, 5, mocCu), Sell(33, 3, 5, mocQuaHan) });
        var v = _k.Vong();

        Assert.Null(await v.DuocDongBoAsync("a", GheKit.NganSachMacDinh, default));
        Assert.Null(await v.DuocDongBoAsync("b", GheKit.NganSachMacDinh, default));
        Assert.NotNull(await v.DuocDongBoAsync("c", GheKit.NganSachMacDinh, default));   // c vẫn tới hạn (không được Hub "ghi nhận hộ") ⇒ mở lượt đọc Shopee
        await v.HuyAsync("c", nguoiDungHuy: true);

        Assert.Equal(mocMoi.UtcDateTime, D("a").SpSyncAt);          // ghi nhận mốc của Hub
        Assert.Null(D("a").SpSyncLoi);                              // đột biến "bỏ đối chiếu T6" đỏ ở đây
        Assert.Equal(0, D("a").SpSyncLanLoi);
        Assert.NotNull(D("b").SpSyncLoi);                           // lượt Hub cũ hơn lần thử ⇒ giữ lỗi
        Assert.Equal(T0.AddDays(-20), D("c").SpSyncAt);
        Assert.Equal(1, _soLanHoiSellerShops);                      // một lần mỗi vòng
        Assert.Equal(0, _k.Hub.Dem("sync"));
        Assert.Equal(T0.AddHours(-30), D("a").SpSyncThuAt);         // không tính lần thử mới: không đụng Shopee
        Assert.True(KhongDungShopee);
    }

    /// <summary>Hub chết đúng lúc đối chiếu ⇒ tắt vòng; shop sau không hỏi lại.</summary>
    [Fact]
    public async Task L4_HubChetKhiDoiChieu_TatVong_MotLuotHoi_ShopSauKhongHoiLai()
    {
        _k.Shops(true, "a", "b");
        foreach (var l in new[] { "a", "b" })
        {
            _k.Sv.Results.GhiDongBoSpThanhCong(_k.Acc, l, l == "a" ? "11" : "22", T0.AddDays(-20), null, tenKhop: true);
            _k.Sv.Results.GhiDongBoSpLoi(_k.Acc, l, "HTTP 500");
        }

        DatSellerShops(null);                                       // Hub không trả lời danh sách
        var v = _k.Vong();

        Assert.False((await _k.ChayGhe(v, "a")).Mo);
        Assert.True(v.VongDaTat);                                   // hỏi Hub hỏng ở nhánh đối chiếu cũng tắt vòng
        Assert.False((await _k.ChayGhe(v, "b")).Mo);
        Assert.Equal(1, _soLanHoiSellerShops);
        Assert.True(KhongDungShopee);
    }

    // ═════════════════════════ L5 ═════════════════════════

    /// <summary>
    /// Tới hạn tự động nhưng Hub đã có lượt đồng bộ gần đây (máy khác / bấm tay) ⇒ ghi mốc của Hub, KHÔNG mở lượt, KHÔNG đụng Shopee, KHÔNG tính lần thử, xoá lỗi cũ, bật cờ đã-ghép khi Hub báo đã ghép;
    /// hỏi Hub một lần mỗi vòng.
    /// </summary>
    [Fact]
    public async Task L5_ToiHan_NhungHubDaCoLuotGanDay_GhiMocCuaHub_KhongDungShopee_HoiHubMotLanMoiVong()
    {
        _k.Shops(true, "a", "b");
        // Hai shop đã có sp_shop_id (từ lượt cũ) nhưng sp_sync_at quá hạn.
        _k.Sv.Results.GhiDongBoSpThanhCong(_k.Acc, "a", "11", T0.AddDays(-30), null);
        _k.Sv.Results.GhiDongBoSpThanhCong(_k.Acc, "b", "22", T0.AddDays(-30), null);
        _k.Sv.Results.GhiDongBoSpLoi(_k.Acc, "a", "lỗi cũ");
        var mocHub = new DateTimeOffset(T0.AddDays(-2));
        DatSellerShops(new List<SellerShopTrenHub> { Sell(11, 1, 5, mocHub), Sell(22, 2, 5, mocHub) });
        var v = _k.Vong();

        Assert.False((await _k.ChayGhe(v, "a")).Mo);
        Assert.False((await _k.ChayGhe(v, "b")).Mo);

        Assert.Equal(mocHub.UtcDateTime, D("a").SpSyncAt);
        Assert.Equal(mocHub.UtcDateTime, D("b").SpSyncAt);
        Assert.Equal(1, _soLanHoiSellerShops);              // "nhớ theo vòng, một lần gọi"
        Assert.Null(D("a").SpSyncThuAt);                    // không tính lần thử: không đụng Shopee
        Assert.Null(D("a").SpSyncLoi);                      // lỗi cũ không treo cạnh một mốc mới
        Assert.Equal(0, D("a").SpSyncLanLoi);
        Assert.True(D("a").SpDaTuGhep);                     // danh sách Hub cho thấy ĐÃ có ghép ⇒ bật cờ, không bao giờ tự ghép lại
        Assert.Equal(0, _k.Hub.Dem("sync"));
        Assert.True(KhongDungShopee);
    }

    [Fact]
    public async Task L5_HubLuotCu_ThiVanChay()
    {
        _k.Shops(true, "a");
        _k.Sv.Results.GhiDongBoSpThanhCong(_k.Acc, "a", "11", T0.AddDays(-30), null);
        DatSellerShops(new List<SellerShopTrenHub> { Sell(11, null, 5, new DateTimeOffset(T0.AddDays(-20))) });
        var v = _k.Vong();

        var kh = await v.DuocDongBoAsync("a", GheKit.NganSachMacDinh, default);

        Assert.NotNull(kh);
        await v.HuyAsync("a", nguoiDungHuy: true);
    }

    /// <summary>Yêu cầu của nút vẫn hỏi Hub một lần nhưng KHÔNG được bỏ qua theo "mốc gần đây": người dùng bấm là muốn đọc.</summary>
    [Fact]
    public async Task L5_YeuCauCuaNut_VanHoiHubMotLan_NhungKhongBoQuaTheoMocGanDay()
    {
        _k.Shops(true, "a");
        _k.Sv.Results.GhiDongBoSpThanhCong(_k.Acc, "a", "11", T0.AddDays(-1), null);
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "MA1");
        DatSellerShops(new List<SellerShopTrenHub> { Sell(11, null, 5, new DateTimeOffset(T0.AddHours(-1))) });
        var v = _k.Vong();

        var kh = await v.DuocDongBoAsync("a", GheKit.NganSachMacDinh, default);

        Assert.NotNull(kh);
        Assert.Equal(1, _soLanHoiSellerShops);
        await v.HuyAsync("a", nguoiDungHuy: true);
    }
}
