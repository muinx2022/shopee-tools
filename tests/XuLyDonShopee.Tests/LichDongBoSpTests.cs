using System;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>LỊCH "Đồng bộ SP" sau check đơn</b> — ma trận <see cref="LichDongBoSp.QuyetDinh"/> (hàm thuần). Mỗi ô khoá MỘT luật của plan
/// <c>plans/2026-11-30-dong-bo-sp-sau-check-don.md</c> §B3.3; đổi thứ tự luật hoặc bỏ một luật là ít nhất một ô đỏ.
/// </summary>
public class LichDongBoSpTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);

    private static QuyetDinhDongBoSp Q(
        bool hub = true, bool vongTat = false, bool coYeuCau = false, int lan = 0, bool tuDong = true,
        DateTime? syncAt = null, DateTime? thuAt = null, int soNgay = 14,
        int lanLoi = 0, DateTime? yeuCauLuc = null, bool spBat = true, bool biChan = false)
        => LichDongBoSp.QuyetDinh(hub, vongTat, coYeuCau, lan, tuDong, syncAt, thuAt, Now, soNgay, lanLoi, yeuCauLuc, spBat, biChan);

    // ───────── Đọc dần (01/12/2026): luật mới thay "trần 2 shop tự động mỗi vòng" ─────────

    [Fact]
    public void KhongConTranHaiShopTuDongMoiVong_MoiLuotGheChiTonMotItViecNenKhongCanTran()
    {
        // Plan 2026-12-01 B6: "Ngân sách 30 phút, trần 2 shop/vòng, hạn 6 phút của plan cũ bỏ". Hằng và lý do từ chối tương ứng không còn tồn tại.
        Assert.Null(typeof(LichDongBoSp).GetField("TranTuDongMoiVong"));
        Assert.DoesNotContain("DuTranVong", System.Enum.GetNames(typeof(LyDoDongBoSp)));
        Assert.True(Q().Chay);
    }

    [Fact]
    public void ChuaTickShop_KhongChayBatKyLyDoNao_KeCaYeuCau_VaYeuCauKhongBiBoOan()
    {
        var q = Q(coYeuCau: true, spBat: false);
        Assert.False(q.Chay);
        Assert.Equal(LyDoDongBoSp.ChuaBat, q.LyDo);
        Assert.False(q.BoYeuCau);
        Assert.False(Q(spBat: false).Chay);
    }

    [Fact]
    public void BiChan24Gio_KhongChay_KeCaYeuCauCuaNut()
    {
        var q = Q(coYeuCau: true, biChan: true);
        Assert.False(q.Chay);
        Assert.Equal(LyDoDongBoSp.DangBiChan, q.LyDo);
        Assert.False(Q(biChan: true).Chay);
    }

    // ───────── Có yêu cầu của nút ─────────

    [Fact]
    public void CoYeuCau_Chay_KeCaKhiTuDongTat()
    {
        var q = Q(coYeuCau: true, tuDong: false);
        Assert.True(q.Chay);
        Assert.Equal(LyDoDongBoSp.YeuCau, q.LyDo);
        Assert.False(q.BoYeuCau);
    }

    [Fact]
    public void CoYeuCau_BoQuaCaMocDaSyncGanVaDaThuGan()
        => Assert.True(Q(coYeuCau: true, syncAt: Now.AddHours(-1), thuAt: Now.AddMinutes(-5)).Chay);

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]   // đã thử đủ 3 lần ⇒ bỏ yêu cầu, không chạy nữa
    [InlineData(7, false)]
    public void YeuCau_ThuQuaBaLan_ThiBoYeuCau(int lan, bool chay)
    {
        var q = Q(coYeuCau: true, lan: lan, tuDong: false);
        Assert.Equal(chay, q.Chay);
        Assert.Equal(!chay, q.BoYeuCau);
        if (!chay)
        {
            // Sau khi bỏ yêu cầu thì xét như KHÔNG có yêu cầu: tự động đang tắt ⇒ không chạy.
            Assert.Equal(LyDoDongBoSp.TuDongTat, q.LyDo);
        }
    }

    [Fact]
    public void YeuCauHetLuot_NhungTuDongBatVaToiHan_ThiChayTuDong_VaVanBaoBoYeuCau()
    {
        var q = Q(coYeuCau: true, lan: LichDongBoSp.TranLanThuYeuCau, tuDong: true, syncAt: null);
        Assert.True(q.Chay);
        Assert.Equal(LyDoDongBoSp.TuDong, q.LyDo);
        Assert.True(q.BoYeuCau);
    }

    // ───────── Hub chưa nối / cờ tắt hết vòng ─────────

    [Fact]
    public void HubChuaNoi_KhongChay_KeCaYeuCau()
    {
        var q = Q(hub: false, coYeuCau: true);
        Assert.False(q.Chay);
        Assert.Equal(LyDoDongBoSp.HubChuaNoi, q.LyDo);
        Assert.False(q.BoYeuCau, "Hub chưa nối KHÔNG được tính là một lần thử");
    }

    [Fact]
    public void VongDaTat_KhongChay_KeCaYeuCau_VaGiuYeuCau()
    {
        var q = Q(vongTat: true, coYeuCau: true, lan: 1);
        Assert.False(q.Chay);
        Assert.Equal(LyDoDongBoSp.VongDaTat, q.LyDo);
        Assert.False(q.BoYeuCau, "yêu cầu phải được giữ cho vòng sau");
    }

    [Fact]
    public void VongDaTat_KhongChayTuDong()
        => Assert.Equal(LyDoDongBoSp.VongDaTat, Q(vongTat: true).LyDo);

    // ───────── Tự động ─────────

    [Fact]
    public void TuDongTat_KhongYeuCau_KhongChay()
    {
        var q = Q(tuDong: false);
        Assert.False(q.Chay);
        Assert.Equal(LyDoDongBoSp.TuDongTat, q.LyDo);
    }

    [Fact]
    public void ChuaTungDongBo_ChayTuDong()
    {
        var q = Q();
        Assert.True(q.Chay);
        Assert.Equal(LyDoDongBoSp.TuDong, q.LyDo);
    }

    [Theory]
    [InlineData(13, false)]   // 13 ngày trước, chu kỳ 14 ⇒ chưa tới hạn
    [InlineData(14, true)]    // đúng 14 ngày ⇒ tới hạn
    [InlineData(20, true)]
    public void MocDaSync_TrongNNgay_KhongChay(int ngayTruoc, bool chay)
    {
        var q = Q(syncAt: Now.AddDays(-ngayTruoc));
        Assert.Equal(chay, q.Chay);
        if (!chay) { Assert.Equal(LyDoDongBoSp.ChuaToiHan, q.LyDo); }
    }

    [Fact]
    public void SoNgay_LayTheoCaiDat_KhongPhaiHangSo()
    {
        var moc = Now.AddDays(-5);
        Assert.False(Q(syncAt: moc, soNgay: 7).Chay);
        Assert.True(Q(syncAt: moc, soNgay: 3).Chay);
    }

    [Fact]
    public void LanThuGanNhatChua24Gio_KhongChay_DuMocSyncDaCu()
    {
        var q = Q(syncAt: Now.AddDays(-30), thuAt: Now.AddHours(-23));
        Assert.False(q.Chay);
        Assert.Equal(LyDoDongBoSp.DaThuGanDay, q.LyDo);
        Assert.True(Q(syncAt: Now.AddDays(-30), thuAt: Now.AddHours(-24)).Chay, "đủ 24 giờ ⇒ được thử lại");
    }

    // ───────── Đồng hồ lùi ─────────

    [Fact]
    public void DongHoLui_MocSyncOTuongLai_CoiNhuToiHan()
    {
        var q = Q(syncAt: Now.AddDays(3));
        Assert.True(q.Chay);
        Assert.Equal(LyDoDongBoSp.TuDong, q.LyDo);
    }

    [Fact]
    public void DongHoLui_MocThuOTuongLai_KhongChanViecThuLai()
        => Assert.True(Q(syncAt: null, thuAt: Now.AddHours(5)).Chay);

    // ───────── Hub đã đồng bộ gần đây ─────────

    [Theory]
    [InlineData(3, true)]
    [InlineData(13, true)]
    [InlineData(14, false)]
    [InlineData(40, false)]
    public void HubDaDongBoGanDay_TrongNNgay(int ngayTruoc, bool mong)
        => Assert.Equal(mong, LichDongBoSp.HubDaDongBoGanDay(new DateTimeOffset(Now.AddDays(-ngayTruoc)), Now, 14));

    [Fact]
    public void HubDaDongBoGanDay_NullHoacTuongLai_LaFalse()
    {
        Assert.False(LichDongBoSp.HubDaDongBoGanDay(null, Now, 14));
        Assert.False(LichDongBoSp.HubDaDongBoGanDay(new DateTimeOffset(Now.AddDays(2)), Now, 14));
    }

    // ───────── Thử ghép lại ─────────

    [Theory]
    [InlineData(true, false, true, null, true)]       // đã đồng bộ, chưa ghép, tên KHỚP, chưa từng thử ⇒ thử
    [InlineData(true, false, true, 23, false)]        // vừa thử 23 giờ trước ⇒ chờ
    [InlineData(true, false, true, 25, true)]
    [InlineData(true, true, true, null, false)]       // đã tự ghép một lần ⇒ không bao giờ ghép lại
    [InlineData(false, false, true, null, false)]     // chưa đồng bộ được ⇒ không có gì để ghép
    [InlineData(true, false, false, null, false)]     // S1: tên KHÔNG khớp ⇒ không bao giờ tự ghép
    [InlineData(true, false, false, 25, false)]
    public void NenThuGhepLai_MaTran(bool daDongBo, bool daTuGhep, bool tenKhop, int? gioTruoc, bool mong)
        => Assert.Equal(mong, LichDongBoSp.NenThuGhepLai(daDongBo, daTuGhep, tenKhop, gioTruoc is { } g ? Now.AddHours(-g) : null, Now));

    // ───────── S5: khoảng chờ giãn dần theo số lỗi liên tiếp ─────────

    [Theory]
    [InlineData(0, 24)]
    [InlineData(1, 24)]
    [InlineData(2, 48)]
    [InlineData(3, 96)]
    [InlineData(4, 192)]
    [InlineData(5, 384)]     // 16 ngày — còn dưới trần 30 ngày
    [InlineData(6, 720)]     // 32 ngày ⇒ kẹp về trần 30 ngày (720 giờ)
    [InlineData(40, 720)]    // số lỗi lớn không tràn
    public void KhoangChoThuLai_GianDan24GioNhan2_TranNNgay(int soLoi, int gio)
        => Assert.Equal(TimeSpan.FromHours(gio), LichDongBoSp.KhoangChoThuLai(soLoi, 30));

    [Fact]
    public void KhoangChoThuLai_TranTheoCaiDatSoNgay()
    {
        Assert.Equal(TimeSpan.FromDays(3), LichDongBoSp.KhoangChoThuLai(10, 3));
        Assert.Equal(TimeSpan.FromDays(1), LichDongBoSp.KhoangChoThuLai(10, 1));
    }

    [Fact]
    public void LoiLienTiep_TuDongKhongThuLaiTrongKhoangGianDan_NhungNutBoQuaKhoangCho()
    {
        // 3 lỗi liên tiếp ⇒ chờ 96 giờ. Thử cách đây 50 giờ: tự động KHÔNG chạy (dù đã quá 24 giờ).
        var thu = Now.AddHours(-50);
        var tuDong = Q(syncAt: null, thuAt: thu, lanLoi: 3);
        Assert.False(tuDong.Chay);
        Assert.Equal(LyDoDongBoSp.DaThuGanDay, tuDong.LyDo);
        Assert.True(Q(syncAt: null, thuAt: Now.AddHours(-97), lanLoi: 3).Chay);
        // Cùng hoàn cảnh nhưng có yêu cầu của nút ⇒ chạy (bỏ qua khoảng chờ), vẫn trần 3 lần.
        Assert.True(Q(thuAt: thu, lanLoi: 3, coYeuCau: true, lan: 0).Chay);
        Assert.False(Q(thuAt: thu, lanLoi: 3, coYeuCau: true, lan: 3).Chay);
    }

    // ───────── H3: yêu cầu quá 30 ngày tự bỏ ─────────

    [Fact]
    public void YeuCauQua30Ngay_TuBo_ConTrong30Ngay_VanChay()
    {
        var cu = Q(coYeuCau: true, tuDong: false, yeuCauLuc: Now.AddDays(-31));
        Assert.False(cu.Chay);
        Assert.True(cu.BoYeuCau);
        var moi = Q(coYeuCau: true, tuDong: false, yeuCauLuc: Now.AddDays(-29));
        Assert.True(moi.Chay);
        Assert.False(moi.BoYeuCau);
        // Không biết ngày đặt (null) thì không tự bỏ; mốc ở tương lai (đồng hồ lùi) cũng không.
        Assert.True(Q(coYeuCau: true, tuDong: false, yeuCauLuc: null).Chay);
        Assert.True(Q(coYeuCau: true, tuDong: false, yeuCauLuc: Now.AddDays(5)).Chay);
        Assert.Equal(30, LichDongBoSp.HanYeuCauNgay);
    }

    // ───────── Cài đặt ─────────

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(1, 1)]
    [InlineData(14, 14)]
    [InlineData(90, 90)]
    [InlineData(500, 90)]
    public void ChuanHoaSoNgay_KepTu1Den90(int vao, int ra) => Assert.Equal(ra, LichDongBoSp.ChuanHoaSoNgay(vao));

    [Fact]
    public void CaiDat_MacDinh14Ngay_TuDongBat_VaBenQuaLanMoi()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var st = new SettingsRepository(db);
        Assert.Equal(14, st.GetSpSyncNgay());
        Assert.True(st.GetSpSyncTuDong(), "mặc định của cờ này là BẬT");

        st.SetSpSyncNgay(30);
        st.SetSpSyncTuDong(false);
        var st2 = new SettingsRepository(temp.Open());
        Assert.Equal(30, st2.GetSpSyncNgay());
        Assert.False(st2.GetSpSyncTuDong());

        st2.SetSpSyncNgay(9999);
        Assert.Equal(90, st2.GetSpSyncNgay());
        st2.SetSpSyncNgay(-3);
        Assert.Equal(1, st2.GetSpSyncNgay());
        st2.Set("sp_sync_ngay", "abc");
        Assert.Equal(14, st2.GetSpSyncNgay());
        st2.Set("sp_sync_tu_dong", "linh tinh");
        Assert.True(st2.GetSpSyncTuDong(), "giá trị lạ ⇒ bật (mặc định)");
    }
}
