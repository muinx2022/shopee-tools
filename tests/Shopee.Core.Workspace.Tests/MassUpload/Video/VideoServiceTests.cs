using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>GĐ11a — kế hoạch gắn video (<c>POST /api/video/plan</c>) và file đã đổi MD5 (<c>GET /api/video/file</c>): mỗi lý do bỏ qua, theo đúng thứ tự kiểm.</summary>
public sealed class VideoServiceTests : IDisposable
{
    private readonly VideoWorld _w = new();

    public void Dispose() => _w.Dispose();

    private static void AssertSkip(VideoPlanRow row, string reason, long? itemId = null)
    {
        Assert.Equal(VideoPlanRow.Skip, row.Status);
        Assert.Equal(reason, row.Reason);
        Assert.Equal(itemId, row.ItemIdGoc);
        Assert.Null(row.Bytes);
        Assert.Null(row.DurationSec);
    }

    // ── (1) SKU → itemId gốc ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SkuKhongCoTrongSo_BoQua()
    {
        await _w.Ledger("ABC", 5001);
        AssertSkip((await _w.Plan("KHAC"))[0], VideoReasons.NotInLedger);
    }

    [Fact]
    public async Task SkuKhongCo_BoQua_KhongTraCuuSo()
    {
        var rows = await _w.Plan("", "   ");
        Assert.All(rows, r => AssertSkip(r, VideoReasons.NoSku));
    }

    [Fact]
    public async Task SkuUngVoiNhieuSpGoc_BoQua()
    {
        await _w.Ledger("ABC", 5001, batch: "b1");
        await _w.Ledger("ABC", 5002, batch: "b2");
        _w.AddVideo(5001);
        _w.AddVideo(5002);
        AssertSkip((await _w.Plan("ABC"))[0], VideoReasons.MultipleSources);
    }

    [Fact]
    public async Task CungSkuCungItemO2Luot_KhongPhaiNhieuSpGoc()
    {
        await _w.Ledger("ABC", 5001, batch: "b1");
        await _w.Ledger("ABC", 5001, batch: "b2");
        _w.AddVideo(5001);
        var row = (await _w.Plan("ABC"))[0];
        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(5001, row.ItemIdGoc);
    }

    [Fact]
    public async Task SkuKhopKhongPhanBietHoaThuongVaKhoangTrang()
    {
        await _w.Ledger("abc-1", 5001);
        _w.AddVideo(5001);
        var row = (await _w.Plan("  ABC-1 "))[0];
        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal("ABC-1", row.Sku);   // trả SKU đã cắt khoảng trắng
    }

    [Fact]
    public async Task DongSoThieuShopeeShopId_HienKhongTimDuoc_VaShopKhacKhongLanSang()
    {
        // Ghi nhận hành vi hiện có của UploadStore.FindExportedAsync(shopKeys: [], shopeeShopId): chỉ khớp dòng sổ CÓ shopee_shop_id.
        await _w.Ledger("NOID", 5001, shopId: null);
        await _w.Ledger("SHOPKHAC", 5002, shopId: VideoWorld.Shop + 1);
        _w.AddVideo(5001);
        _w.AddVideo(5002);
        var rows = await _w.Plan("NOID", "SHOPKHAC");
        AssertSkip(rows[0], VideoReasons.NotInLedger);
        AssertSkip(rows[1], VideoReasons.NotInLedger);
    }

    // ── (2) .json / .none.json ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task KhongCoGiTrenO_ChuaCoVideo()
    {
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.NotOnDisk, 5001);
        Assert.Empty(_w.HubAsked);   // chưa qua được kiểm đĩa thì không hỏi Hub
    }

    [Fact]
    public async Task NoneJson_MaDaBiet_HienMaKemLoiGiai()
    {
        _w.AddNone(5001, VideoNoneReason.CdnGone);
        var row = await _w.PlanOne("ABC", 5001);
        Assert.Equal(VideoPlanRow.Skip, row.Status);
        Assert.Contains("cdnGone", row.Reason);
        Assert.NotEqual("cdnGone", row.Reason);   // có lời giải thích tiếng Việt kèm mã
    }

    [Fact]
    public async Task NoneJson_MaLa_HienNguyenVan()
    {
        _w.AddNone(5001, "maMoiCuaTuongLai");
        AssertSkip(await _w.PlanOne("ABC", 5001), "maMoiCuaTuongLai", 5001);
    }

    [Fact]
    public async Task NoneJson_ThieuMa_DungChuCuaHarvest()
    {
        _w.AddNone(5001, null, "SP không còn video");
        AssertSkip(await _w.PlanOne("ABC", 5001), "SP không còn video", 5001);
    }

    [Fact]
    public async Task CoCaJsonVaNoneJson_TinJson()
    {
        _w.AddNone(5001, VideoNoneReason.NoVideo);
        _w.AddVideo(5001);
        var row = await _w.PlanOne("ABC", 5001);
        Assert.Equal(VideoPlanRow.Ready, row.Status);
    }

    [Fact]
    public async Task JsonHong_KhongTinDuoc_NhuChuaCo()
    {
        _w.AddVideo(5001);
        File.WriteAllText(_w.Settings.VideoMetaOf(5001), "{ không phải json");
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.NotOnDisk, 5001);
    }

    // ── (3) giới hạn Shopee ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NgoaiGioiHan_LyDoLaChuTrongJson()
    {
        _w.AddVideo(5001, within: false, duration: 9.5, reason: "thời lượng 9,5 giây < 10 giây");
        AssertSkip(await _w.PlanOne("ABC", 5001), "thời lượng 9,5 giây < 10 giây", 5001);
    }

    [Fact]
    public async Task NgoaiGioiHan_ThieuLyDo_CoChuMacDinh()
    {
        _w.AddVideo(5001, within: false, reason: null);
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.OutOfLimits, 5001);
    }

    // ── (4) mp4 khớp bytes + md5 ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Mp4Thieu_GhiDo()
    {
        _w.AddVideo(5001, writeMp4: false);
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.Partial, 5001);
    }

    [Fact]
    public async Task Mp4LechBytes_GhiDo()
    {
        var mp4 = Mp4Builder.Build(2000);
        _w.AddVideo(5001, mp4, bytes: mp4.Length + 1);
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.Partial, 5001);
    }

    [Fact]
    public async Task Mp4LechMd5CungCoBytes_GhiDo()
    {
        var mp4 = Mp4Builder.Build(2000);
        _w.AddVideo(5001, mp4, md5: new string('a', 32));
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.Partial, 5001);
    }

    [Fact]
    public async Task Md5TrongJsonVietHoa_VanKhop()
    {
        var mp4 = Mp4Builder.Build(2000);
        _w.AddVideo(5001, mp4, md5: Convert.ToHexString(MD5.HashData(mp4)).ToUpperInvariant());
        Assert.Equal(VideoPlanRow.Ready, (await _w.PlanOne("ABC", 5001)).Status);
    }

    [Fact]
    public async Task ThuTuKiem_NgoaiGioiHanThangMd5Lech()
    {
        _w.AddVideo(5001, within: false, reason: "quá dài", md5: new string('a', 32));
        AssertSkip(await _w.PlanOne("ABC", 5001), "quá dài", 5001);
    }

    // ── (5) khoá video so với Hub ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task VideoTrenOKhacVideoHienTai_BoQua()
    {
        _w.AddVideo(5001, shopeeVideoId: "vn-11110105-cu", hubVideoId: "vn-11110105-moi");
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.DifferentVideo, 5001);
    }

    [Fact]
    public async Task CungKhoaKhacCachViet_VanKhop()
    {
        _w.AddVideo(5001, shopeeVideoId: "api/v4/11110105/mms/VN-11110105-Abc.16000081764039404.mp4", hubVideoId: "vn-11110105-abc");
        Assert.Equal(VideoPlanRow.Ready, (await _w.PlanOne("ABC", 5001)).Status);
    }

    [Fact]
    public async Task JsonThieuMaVideo_KhongXacMinhDuoc()
    {
        _w.AddVideo(5001, shopeeVideoId: null, hubVideoId: "vn-11110105-moi");
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.Unverifiable, 5001);
    }

    [Fact]
    public async Task SpGocTrenHubKhongCoMaVideo_KhongXacMinhDuoc()
    {
        _w.AddVideo(5001, shopeeVideoId: "vn-11110105-vid", hubVideoId: null);   // Hub có SP, "video": null
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.Unverifiable, 5001);
    }

    [Fact]
    public async Task SpGocChuaCoTrenHub_KhongXacMinhDuoc()
    {
        _w.AddVideo(5001);
        _w.HubVideoIds.Remove(5001);
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.Unverifiable, 5001);
    }

    [Fact]
    public async Task HubLoi_BoQuaCaLoConLai_NhungKhongDeLyDoDungTruoc()
    {
        await _w.Ledger("OK1", 5001);
        await _w.Ledger("OK2", 5002);
        await _w.Ledger("DANGGHI", 5003);
        await _w.Ledger("CHUACO", 5004);
        _w.AddVideo(5001);
        _w.AddVideo(5002);
        _w.AddVideo(5003, writeMp4: false);   // dừng ở bước 4, chưa tới Hub
        _w.HubError = new HttpRequestException("Hub sập");

        var rows = await _w.Plan("OK1", "OK2", "DANGGHI", "CHUACO");
        AssertSkip(rows[0], VideoReasons.HubUnreadable, 5001);
        AssertSkip(rows[1], VideoReasons.HubUnreadable, 5002);
        AssertSkip(rows[2], VideoReasons.Partial, 5003);
        AssertSkip(rows[3], VideoReasons.NotOnDisk, 5004);
        Assert.Contains(_w.Logs, l => l.Contains("Hub sập"));
    }

    [Fact]
    public async Task HoiHubMotLanChoCacSpConDat_KhongHoiSpDaBiLoai()
    {
        await _w.Ledger("A", 5001);
        await _w.Ledger("B", 5002);
        await _w.Ledger("C", 5003);
        await _w.Ledger("D", 5004);
        _w.AddVideo(5001);
        _w.AddVideo(5002);
        _w.AddVideo(5003, within: false, reason: "dài");
        await _w.Plan("A", "B", "C", "D");
        var asked = Assert.Single(_w.HubAsked);
        Assert.Equal([5001L, 5002L], asked.OrderBy(i => i).ToArray());
    }

    // ── (6) hộp MP4 + 30 MB ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Mp4La_HopKhongPhuHetFile_BoQua()
    {
        var odd = Mp4Builder.Build(2000).Concat(new byte[] { 1, 2, 3 }).ToArray();   // md5/bytes khớp json nhưng hộp không phủ hết file
        _w.AddVideo(5001, odd);
        AssertSkip(await _w.PlanOne("ABC", 5001), VideoReasons.OddMp4, 5001);
    }

    [Fact]
    public async Task VuotBaMuoiMbSauKhiThemHopDem_BoQua_VaDungNguongThi_Dat()
    {
        const int Max = (int)ShopeeVideoLimits.MaxBytes;
        await _w.Ledger("VUA", 5001);
        await _w.Ledger("QUA", 5002);
        _w.AddVideo(5001, Mp4Builder.BuildExactly(Max - Mp4Md5Changer.TrailerBytes));       // + 40 byte = đúng 30 MB → đạt
        _w.AddVideo(5002, Mp4Builder.BuildExactly(Max - Mp4Md5Changer.TrailerBytes + 1));   // + 40 byte = 30 MB + 1 → quá
        var rows = await _w.Plan("VUA", "QUA");
        Assert.Equal(VideoPlanRow.Ready, rows[0].Status);
        Assert.Equal(Max, rows[0].Bytes);
        AssertSkip(rows[1], VideoReasons.TooBig, 5002);
    }

    // ── kết quả "ready" ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Ready_KemBytesSauDoiMd5_ThoiLuong_ItemIdGoc_VaProductIdNguyenKieu()
    {
        var mp4 = _w.AddVideo(5001, duration: 18.5);
        await _w.Ledger("ABC", 5001);
        var rows = await _w.Service.PlanAsync(VideoWorld.Shop,
            [new VideoPlanInput(JsonValue.Create(123456789012L), "ABC", "live"), new VideoPlanInput(JsonValue.Create("pid-chuoi"), "ABC", "draft")], CancellationToken.None);

        Assert.All(rows, r =>
        {
            Assert.Equal(VideoPlanRow.Ready, r.Status);
            Assert.Null(r.Reason);
            Assert.Equal(5001, r.ItemIdGoc);
            Assert.Equal(mp4.Length + 40, r.Bytes);
            Assert.Equal(18.5, r.DurationSec);
        });
        Assert.Equal(123456789012L, rows[0].ProductId!.GetValue<long>());
        Assert.Equal("pid-chuoi", rows[1].ProductId!.GetValue<string>());
        Assert.Single(_w.HubAsked);   // hai dòng cùng SP gốc → một lần hỏi Hub, một id
        Assert.Equal([5001L], _w.HubAsked[0].ToArray());
    }

    // ── GET /api/video/file ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task File_TraMp4DaDoiMd5_MdKhacTheoShop_CungShopOnDinh()
    {
        var mp4 = _w.AddVideo(5001);
        var a1 = await _w.Service.PrepareFileAsync(111, 5001, CancellationToken.None);
        var a2 = await _w.Service.PrepareFileAsync(111, 5001, CancellationToken.None);
        var b = await _w.Service.PrepareFileAsync(222, 5001, CancellationToken.None);

        Assert.True(a1.Ready && a2.Ready && b.Ready);
        Assert.Equal(a1.Content, a2.Content);
        Assert.NotEqual(a1.Content, b.Content);
        Assert.Equal(mp4.Length + 40, a1.Content!.Length);
        Assert.True(a1.Content.AsSpan(0, mp4.Length).SequenceEqual(mp4));
        Assert.Equal(Mp4Md5Changer.TryAppend(mp4, 111, 5001), a1.Content);
    }

    [Fact]
    public async Task File_KhongConDat_TraLyDoGiongKeHoach()
    {
        _w.AddVideo(5001, shopeeVideoId: "vn-11110105-cu", hubVideoId: "vn-11110105-moi");
        var r = await _w.Service.PrepareFileAsync(111, 5001, CancellationToken.None);
        Assert.False(r.Ready);
        Assert.Equal(VideoReasons.DifferentVideo, r.Reason);

        Assert.Equal(VideoReasons.NotOnDisk, (await _w.Service.PrepareFileAsync(111, 9999, CancellationToken.None)).Reason);
    }

    [Fact]
    public async Task File_HubLoi_KhongPhat()
    {
        _w.AddVideo(5001);
        _w.HubError = new HttpRequestException("Hub sập");
        Assert.Equal(VideoReasons.HubUnreadable, (await _w.Service.PrepareFileAsync(111, 5001, CancellationToken.None)).Reason);
    }

    [Fact]
    public async Task File_Mp4LaKhongDoiDuocMd5_KhongPhat()
    {
        _w.AddVideo(5001, Mp4Builder.Build(500).Concat(new byte[] { 9 }).ToArray());
        Assert.Equal(VideoReasons.OddMp4, (await _w.Service.PrepareFileAsync(111, 5001, CancellationToken.None)).Reason);
    }
}
