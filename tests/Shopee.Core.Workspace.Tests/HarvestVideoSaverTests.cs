using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Shopee.Core.Harvest;
using static Shopee.Core.Tests.LocalMediaTestKit;

namespace Shopee.Core.Tests;

/// <summary>GĐ8 — tải video về <c>&lt;itemId&gt;.mp4</c> + <c>&lt;itemId&gt;.json</c> (ghi sau cùng): file tạm rồi đổi tên, cờ
/// <c>withinShopeeLimits</c>, video ngoài giới hạn vẫn lưu, giới hạn số lần thử, 404 sang link kế, ổ đầy, host lạ.</summary>
public sealed class HarvestVideoSaverTests : IDisposable
{
    private const string Url1 = "https://mms.vod.susercontent.com/api/v4/11110105/mms/vn-11110105-vid.default.mp4";
    private const string Url2 = "https://down-zl-vn.vod.susercontent.com/api/v4/11110105/mms/vn-11110105-vid.16000081.mp4";

    private readonly string _root = NewDir();
    private readonly FakeDisk _disk = new();
    private readonly List<TimeSpan> _delays = [];
    private readonly List<string> _requested = [];
    private Func<HttpRequestMessage, Task<HttpResponseMessage>> _reply = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

    private LocalMediaSettings Cfg => new(Path.Combine(_root, "img"), Path.Combine(_root, "vid"));

    public void Dispose() => HarvestTestData.TryDelete(_root);

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request, cancellationToken);
    }

    /// <summary>Thay <see cref="_reply"/> khi cần token huỷ của request (ca huỷ giữa chừng).</summary>
    private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? _replyCt;

    private HarvestVideoSaver Saver() => new(
        new HttpClient(new Handler((r, ct) => { _requested.Add(r.RequestUri!.ToString()); return _replyCt is not null ? _replyCt(r, ct) : _reply(r); })),
        _disk, () => Clock, delay: (t, _) => { _delays.Add(t); return Task.CompletedTask; });

    private static MediaJob JobOf(long itemId, string[] urls, double? duration = 35, string vid = "vn-11110105-vid") =>
        MediaJob.From(HarvestMediaPlan.FromJson(SpJson(itemId, [Id(1)], videoUrls: urls, duration: duration, vid: vid))!, Clock, imagesDone: true, videoDone: false);

    private static HttpResponseMessage Video(byte[] bytes, string type = "video/mp4", HttpStatusCode status = HttpStatusCode.OK)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return new HttpResponseMessage(status) { Content = content };
    }

    [Fact]
    public async Task TaiVeMp4_RoiMoiGhiJson_DungTruongHopDong_KhongSotFileTam()
    {
        var mp4 = Mp4(2_285_382);
        var seenDuringRead = new List<(bool Mp4, bool Json, bool Part)>();
        _reply = _ =>
        {
            var probe = new ProbeStream(mp4, () => seenDuringRead.Add((File.Exists(Cfg.VideoFileOf(77)), File.Exists(Cfg.VideoMetaOf(77)), File.Exists(Cfg.VideoFileOf(77) + ".part"))));
            var content = new StreamContent(probe);
            content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            content.Headers.ContentLength = mp4.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        };

        var r = await Saver().RunAsync(JobOf(77, [Url1, Url2]), Cfg, CancellationToken.None);

        Assert.Equal(VideoResult.Saved, r.Result);
        Assert.NotEmpty(seenDuringRead);
        Assert.All(seenDuringRead, s => Assert.False(s.Mp4 || s.Json, "mp4 / json chỉ xuất hiện SAU khi tải xong (tải vào .part rồi đổi tên; json ghi sau cùng)"));
        Assert.Equal(mp4, File.ReadAllBytes(Cfg.VideoFileOf(77)));
        Assert.False(File.Exists(Cfg.VideoFileOf(77) + ".part"));
        Assert.Equal(["77.json", "77.mp4"], Directory.GetFiles(Cfg.VideosDir).Select(Path.GetFileName).Order().ToList());
        Assert.Equal([Url1], _requested);                                           // link đầu (default_format) dùng được thì không đụng link sau

        var root = JsonNode.Parse(File.ReadAllText(Cfg.VideoMetaOf(77)))!.AsObject();
        Assert.Equal(["version", "itemId", "savedAt", "sourceUrl", "shopeeVideoId", "durationSec", "bytes", "md5", "contentType", "withinShopeeLimits"],
            root.Select(kv => kv.Key));
        Assert.Equal(77, (long?)root["itemId"]);
        Assert.Equal(Url1, (string?)root["sourceUrl"]);
        Assert.Equal("vn-11110105-vid", (string?)root["shopeeVideoId"]);
        Assert.Equal(35, (int?)root["durationSec"]);
        Assert.Equal(mp4.Length, (long?)root["bytes"]);
        Assert.Equal(LocalMediaIo.Md5Hex(mp4), (string?)root["md5"]);
        Assert.Equal("video/mp4", (string?)root["contentType"]);
        Assert.True((bool)root["withinShopeeLimits"]!);
        Assert.NotNull(VideoMeta.TryReadComplete(Cfg, 77));
    }

    private sealed class ProbeStream(byte[] data, Action onFirstRead) : MemoryStream(data)
    {
        private bool _seen;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_seen) { _seen = true; onFirstRead(); }
            return await base.ReadAsync(buffer, cancellationToken);
        }
        public override int Read(byte[] buffer, int offset, int count) { if (!_seen) { _seen = true; onFirstRead(); } return base.Read(buffer, offset, count); }
    }

    [Theory]
    [InlineData(8.0, 2_000_000, "thời lượng 8 giây < 10 giây")]
    [InlineData(90.0, 2_000_000, "thời lượng 90 giây > 60 giây")]
    [InlineData(9.5, 2_000_000, "thời lượng 9,5 giây < 10 giây")]      // không làm tròn lên 10 để lọt giới hạn
    [InlineData(60.5, 2_000_000, "thời lượng 60,5 giây > 60 giây")]    // không làm tròn xuống 60
    [InlineData(null, 2_000_000, "không rõ thời lượng")]
    public async Task VideoNgoaiGioiHanVanDuocLuu_CoCoFalseVaLyDo_KhongCat(double? duration, int size, string reason)
    {
        _reply = _ => Task.FromResult(Video(Mp4(size)));
        var r = await Saver().RunAsync(JobOf(78, [Url1], duration), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Saved, r.Result);
        Assert.Equal(size, new FileInfo(Cfg.VideoFileOf(78)).Length);                // nguyên vẹn, không cắt
        var meta = VideoMeta.TryRead(Cfg.VideoMetaOf(78), 78)!;
        Assert.False(meta.WithinShopeeLimits);
        Assert.Contains(reason, meta.Reason);
        Assert.Equal(duration, meta.DurationSec);
    }

    [Fact]
    public async Task VideoQua30MB_VanLuu_CoFalse()
    {
        var big = Mp4(31 * 1024 * 1024);
        _reply = _ => Task.FromResult(Video(big));
        var r = await Saver().RunAsync(JobOf(79, [Url1], 30), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Saved, r.Result);
        var meta = VideoMeta.TryRead(Cfg.VideoMetaOf(79), 79)!;
        Assert.False(meta.WithinShopeeLimits);
        Assert.Contains("dung lượng", meta.Reason);
        Assert.Equal(big.Length, meta.Bytes);
    }

    [Fact]
    public async Task KhongPhaiMp4NhungLaVideo_Luu_CoFalse_ContentTypeThat()
    {
        var webm = new byte[4096];
        new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }.CopyTo(webm, 0);
        _reply = _ => Task.FromResult(Video(webm, "video/webm"));
        var r = await Saver().RunAsync(JobOf(80, [Url1], 30), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Saved, r.Result);
        var meta = VideoMeta.TryRead(Cfg.VideoMetaOf(80), 80)!;
        Assert.False(meta.WithinShopeeLimits);
        Assert.Contains("không phải MP4", meta.Reason);
        Assert.Equal("video/webm", meta.ContentType);
    }

    [Fact]
    public async Task Tra200NhungLaTrangHtml_LoiTam_KhongLuuGi()
    {
        _reply = _ => Task.FromResult(Video("<html>chặn</html>"u8.ToArray(), "text/html"));
        var r = await Saver().RunAsync(JobOf(81, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Retry, r.Result);
        Assert.Contains("không phải video", r.Reason);
        Assert.Empty(Directory.GetFiles(Cfg.VideosDir));
    }

    [Fact]
    public async Task Link404_SangLinkKe_GhiSourceUrlCuaLinkDaTai()
    {
        _reply = req => Task.FromResult(req.RequestUri!.ToString() == Url1 ? new HttpResponseMessage(HttpStatusCode.NotFound) : Video(Mp4()));
        var r = await Saver().RunAsync(JobOf(82, [Url1, Url2]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Saved, r.Result);
        Assert.Equal([Url1, Url2], _requested);                                     // 404 không thử lại cùng link
        Assert.Equal(Url2, VideoMeta.TryRead(Cfg.VideoMetaOf(82), 82)!.SourceUrl);
    }

    [Fact]
    public async Task MoiLink404_Gone_BoViec()
    {
        var r = await Saver().RunAsync(JobOf(83, [Url1, Url2]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Gone, r.Result);
        Assert.Equal(2, _requested.Count);
        Assert.False(File.Exists(Cfg.VideoMetaOf(83)));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]          // CDN chặn: giữ việc cho lượt sau, KHÔNG bỏ vĩnh viễn
    public async Task LoiTam_ThuToiDaBaLan_NghiLuiDan_RoiBaoRetry(HttpStatusCode status)
    {
        _reply = _ => Task.FromResult(new HttpResponseMessage(status));
        var r = await Saver().RunAsync(JobOf(84, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Retry, r.Result);
        Assert.Equal(HarvestVideoSaver.TriesPerUrl, _requested.Count);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8)], _delays);   // lùi dần, không nghỉ sau lần cuối
        Assert.False(File.Exists(Cfg.VideoMetaOf(84)));
    }

    [Fact]
    public async Task LoiTamLanDau_ThuLai_LanSauDuoc()
    {
        var n = 0;
        _reply = _ => Task.FromResult(++n == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : Video(Mp4()));
        var r = await Saver().RunAsync(JobOf(85, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Saved, r.Result);
        Assert.Equal(2, _requested.Count);
    }

    [Fact]
    public async Task TaiDo_ContentLengthLonHonSoByteNhan_Retry_XoaFileTamVaKhongGhiJson()
    {
        var mp4 = Mp4(1000);
        _reply = _ =>
        {
            var content = new StreamContent(new MemoryStream(mp4));
            content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            content.Headers.ContentLength = 5000;                                   // khai 5000 nhưng chỉ có 1000
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        };
        var r = await Saver().RunAsync(JobOf(86, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Retry, r.Result);
        Assert.Contains("tải dở", r.Reason);
        Assert.Empty(Directory.GetFiles(Cfg.VideosDir));                           // không .mp4, không .json, không .part
    }

    [Fact]
    public async Task KhaiBaoQuaLon_KhongTai_Gone()
    {
        _reply = _ =>
        {
            var content = new StreamContent(new MemoryStream());
            content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            content.Headers.ContentLength = HarvestVideoSaver.MaxDownloadBytes + 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        };
        var r = await Saver().RunAsync(JobOf(87, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Gone, r.Result);
        Assert.Contains("quá lớn", r.Reason);
        Assert.False(Directory.Exists(Cfg.VideosDir) && Directory.GetFiles(Cfg.VideosDir).Length > 0);
    }

    [Theory]
    [InlineData("http://mms.vod.susercontent.com/a.mp4")]       // không https
    [InlineData("https://evil.example.com/a.mp4")]               // host lạ
    [InlineData("https://susercontent.com.evil.com/a.mp4")]      // đuôi giả
    [InlineData("file:///C:/windows/win.ini")]
    [InlineData("khong-phai-url")]
    public async Task LinkKhongDuocPhep_KhongGoiMang_Gone(string url)
    {
        var plan = new HarvestMediaPlan(88, [], [url], null, 30);
        var job = MediaJob.From(plan, Clock, true, false);
        var r = await Saver().RunAsync(job, Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Gone, r.Result);
        Assert.Empty(_requested);
    }

    [Fact]
    public async Task DaCoDuCapMp4Json_KhongTaiLai()
    {
        _reply = _ => Task.FromResult(Video(Mp4()));
        var s = Saver();
        await s.RunAsync(JobOf(89, [Url1]), Cfg, CancellationToken.None);
        _requested.Clear();
        var r = await s.RunAsync(JobOf(89, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.AlreadyHave, r.Result);
        Assert.Empty(_requested);

        File.Delete(Cfg.VideoFileOf(89));                                           // mất mp4 → không còn "đủ cặp"
        Assert.Null(VideoMeta.TryReadComplete(Cfg, 89));
        Assert.Equal(VideoResult.Saved, (await s.RunAsync(JobOf(89, [Url1]), Cfg, CancellationToken.None)).Result);
    }

    [Fact]
    public async Task SpCaoLaiCoVideoMoi_MaVideoKhac_TaiLaiGhiDeCap_CungMaVideoDoiHostCdnThiKhongTai()
    {
        var oldMp4 = Mp4(2000);
        var newMp4 = Mp4(3500);
        _reply = _ => Task.FromResult(Video(oldMp4));
        var s = Saver();
        Assert.Equal(VideoResult.Saved, (await s.RunAsync(JobOf(95, [Url1], 35, "vn-cu"), Cfg, CancellationToken.None)).Result);

        // Cùng mã video, host CDN khác (down-*-vn luân phiên giữa các lần cào) → vẫn là video đó, không tải lại.
        _requested.Clear();
        var same = await s.RunAsync(JobOf(95, [Url2], 35, "vn-cu"), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.AlreadyHave, same.Result);
        Assert.Empty(_requested);
        Assert.NotNull(VideoMeta.TryReadComplete(Cfg, 95));                         // không mã mong đợi → chỉ kiểm cặp file
        Assert.NotNull(VideoMeta.TryReadComplete(Cfg, 95, "vn-cu"));
        Assert.Null(VideoMeta.TryReadComplete(Cfg, 95, "vn-moi"));

        // Mã video khác → video đã đổi: tải lại, ghi đè cả cặp.
        _reply = _ => Task.FromResult(Video(newMp4));
        var r = await s.RunAsync(JobOf(95, [Url1], 35, "vn-moi"), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Saved, r.Result);
        Assert.Equal(newMp4, File.ReadAllBytes(Cfg.VideoFileOf(95)));
        var meta = VideoMeta.TryReadComplete(Cfg, 95, "vn-moi")!;
        Assert.Equal("vn-moi", meta.ShopeeVideoId);
        Assert.Equal(newMp4.Length, meta.Bytes);
        Assert.Equal(["95.json", "95.mp4"], Directory.GetFiles(Cfg.VideosDir).Select(Path.GetFileName).Order().ToList());
    }

    [Fact]
    public async Task GhiDeVideoCu_JsonCuBiGoTruocKhiMp4MoiThayVao_GoKhongDuocThiGiuNguyenCapCu()
    {
        var oldMp4 = Mp4(2000);
        _reply = _ => Task.FromResult(Video(oldMp4));
        var s = Saver();
        await s.RunAsync(JobOf(96, [Url1], 35, "vn-cu"), Cfg, CancellationToken.None);
        var oldJson = File.ReadAllText(Cfg.VideoMetaOf(96));

        _reply = _ => Task.FromResult(Video(Mp4(3500)));
        VideoOutcome r;
        using (new FileStream(Cfg.VideoMetaOf(96), FileMode.Open, FileAccess.Read, FileShare.Read))   // app khác đang giữ json cũ: không xoá được
            r = await s.RunAsync(JobOf(96, [Url1], 35, "vn-moi"), Cfg, CancellationToken.None);

        Assert.Equal(VideoResult.Retry, r.Result);
        Assert.Equal(oldMp4, File.ReadAllBytes(Cfg.VideoFileOf(96)));              // mp4 mới KHÔNG thay vào khi json cũ còn đó
        Assert.Equal(oldJson, File.ReadAllText(Cfg.VideoMetaOf(96)));
        Assert.False(File.Exists(Cfg.VideoFileOf(96) + ".part"));

        // Hết khoá → lượt sau ghi đè được.
        Assert.Equal(VideoResult.Saved, (await s.RunAsync(JobOf(96, [Url1], 35, "vn-moi"), Cfg, CancellationToken.None)).Result);
        Assert.NotNull(VideoMeta.TryReadComplete(Cfg, 96, "vn-moi"));
    }

    [Fact]
    public async Task SpKhongCoMaVideo_GiuHanhViCu_CoCapHopLeLaDu()
    {
        _reply = _ => Task.FromResult(Video(Mp4()));
        var s = Saver();
        var plan = new HarvestMediaPlan(97, [], [Url1], null, 35);
        await s.RunAsync(MediaJob.From(plan, Clock, true, false), Cfg, CancellationToken.None);
        _requested.Clear();
        Assert.Equal(VideoResult.AlreadyHave, (await s.RunAsync(MediaJob.From(plan, Clock, true, false), Cfg, CancellationToken.None)).Result);
        Assert.Empty(_requested);
    }

    [Fact]
    public async Task OĐầy_KhongGoiMang_LowDisk()
    {
        _disk.Free = OneGb;
        var r = await Saver().RunAsync(JobOf(90, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.LowDisk, r.Result);
        Assert.Empty(_requested);
    }

    [Fact]
    public async Task SpKhongCoVideoNaoCa_NoVideo_KhongGoiMang_KhongCoiCapCuLaDaCo()
    {
        var job = MediaJob.From(new HarvestMediaPlan(91, [], [], null, 30), Clock, true, false);
        var r = await Saver().RunAsync(job, Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.NoVideo, r.Result);
        Assert.Empty(_requested);

        // Có cặp mp4 + json đủ trên ổ: SP không còn video thì đó KHÔNG phải "đã có" (AlreadyHave) — dịch vụ sẽ gỡ nó (saver không tự xoá).
        _reply = _ => Task.FromResult(Video(Mp4()));
        await Saver().RunAsync(JobOf(92, [Url1]), Cfg, CancellationToken.None);
        var gone = MediaJob.From(new HarvestMediaPlan(92, [], [], null, null), Clock, true, false);
        Assert.Equal(VideoResult.NoVideo, (await Saver().RunAsync(gone, Cfg, CancellationToken.None)).Result);
        Assert.True(File.Exists(Cfg.VideoMetaOf(92)));
    }

    [Fact]
    public async Task SpCoMaVideoNhungKhongCoLink_Gone()
    {
        var job = MediaJob.From(new HarvestMediaPlan(91, [], [], "0123456789abcdef0123456789abcdef", 30), Clock, true, false);   // (JSON thật có video_id dạng đường dẫn thì parser tự dựng link)
        var r = await Saver().RunAsync(job, Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Gone, r.Result);
        Assert.Empty(_requested);
    }

    /// <summary><paramref name="known"/> = dữ liệu SP đủ để tin "không có video" (<see cref="HarvestMediaPlan.VideoStateKnown"/>).</summary>
    private static HarvestMediaPlan PlanOf(string? vid, bool links = true, bool known = true) =>
        new(98, [], links ? [Url1] : [], vid, 35, known);

    /// <summary>Cặp trên ổ lỗi thời so với plan khi nào: SP CHẮC CHẮN không còn video; mã video khác CÙNG LOẠI (kể cả json hỏng / thiếu mã). Cùng mã,
    /// khác loại mã, plan không có mã để so, hoặc dữ liệu SP không đủ chắc → không bao giờ.</summary>
    [Fact]
    public void CapCuLoiThoi_ChiKhiSpGoVideoHoacMaVideoKhac()
    {
        var plan = PlanOf("vn-moi");
        Assert.False(VideoPair.IsStale(Cfg, plan));                                 // chưa có json: không có gì để gỡ
        Assert.False(VideoPair.IsStale(Cfg, PlanOf(null, links: false)));

        Directory.CreateDirectory(Cfg.VideosDir);
        void Json(string? vid) => File.WriteAllText(Cfg.VideoMetaOf(98), System.Text.Json.JsonSerializer.Serialize(
            new VideoMeta(VideoMeta.CurrentVersion, 98, "2026-11-25T00:00:00Z", Url1, vid, 35, 10, "00", "video/mp4", true, null), LocalMediaIo.JsonOptions));

        Json("vn-cu");
        Assert.True(VideoPair.IsStale(Cfg, plan));                                  // mã khác
        Assert.False(VideoPair.IsStale(Cfg, PlanOf("vn-cu")));                      // cùng mã
        Assert.False(VideoPair.IsStale(Cfg, PlanOf(null)));                         // plan không có mã: không so được
        Assert.True(VideoPair.IsStale(Cfg, PlanOf(null, links: false)));            // SP không còn video nào (dữ liệu đủ chắc)
        Assert.False(VideoPair.IsStale(Cfg, PlanOf(null, links: false, known: false)));   // JSON thiếu khối ảnh / video: không biết → KHÔNG gỡ
        Assert.True(VideoPair.IsStale(Cfg, PlanOf("vn-khac", links: false)));       // mã mới không link, khác mã cũ (cùng loại "vid")

        Json(null);
        Assert.False(VideoPair.IsStale(Cfg, plan));                                 // GĐ8.4 việc 5: json cũ thiếu mã = không so được (không chứng minh được video đổi) → KHÔNG gỡ
        Assert.True(VideoPair.IsStale(Cfg, PlanOf(null, links: false)));            // nhưng SP chắc chắn không còn video thì vẫn gỡ
        Json("");
        Assert.False(VideoPair.IsStale(Cfg, plan));                                 // mã rỗng cũng là thiếu mã
        Json("api/x/.mp4");
        Assert.False(VideoPair.IsStale(Cfg, plan));                                 // mã không rút được khoá: không so được

        File.WriteAllText(Cfg.VideoMetaOf(98), "{ hỏng");
        Assert.True(VideoPair.IsStale(Cfg, plan));                                  // json HỎNG: app đăng SP cũng không dùng được → chỉ trường hợp này còn tính là lỗi thời khi plan có mã
        Assert.True(VideoPair.IsStale(Cfg, PlanOf(null, links: false)));
        Assert.False(VideoPair.IsStale(Cfg, PlanOf(null)));
    }

    /// <summary>GĐ8.4 việc 5: json cũ thiếu <c>shopeeVideoId</c> không chứng minh được "cùng video" → <c>TryReadComplete</c> với mã mong đợi vẫn trả null (có link thì tải lại,
    /// tải được thì json mới có mã); không có mã mong đợi thì chỉ kiểm cặp file.</summary>
    [Fact]
    public void JsonCuThieuMaVideo_KhongLoiThoi_NhungKhongChungMinhDuocCungVideo()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        var bytes = Mp4();
        File.WriteAllBytes(Cfg.VideoFileOf(98), bytes);
        File.WriteAllText(Cfg.VideoMetaOf(98), System.Text.Json.JsonSerializer.Serialize(
            new VideoMeta(VideoMeta.CurrentVersion, 98, "2026-11-25T00:00:00Z", Url1, null, 35, bytes.Length, LocalMediaIo.Md5Hex(bytes), "video/mp4", true, null),
            LocalMediaIo.JsonOptions));

        Assert.False(VideoPair.IsStale(Cfg, PlanOf("vn-moi")));
        Assert.Null(VideoMeta.TryReadComplete(Cfg, 98, "vn-moi"));
        Assert.NotNull(VideoMeta.TryReadComplete(Cfg, 98));
    }

    /// <summary>Việc 3: JSON có item_id mà thiếu khối ảnh / video (rút gọn, Shopee đổi khuôn) → "không thấy video" chỉ là "không biết": không gỡ cặp tốt.
    /// Chắc chỉ khi có ảnh SP trong product_images VÀ khoá video là JSON null (GĐ8.4: object rỗng / không đọc được mã & link không đủ).</summary>
    [Fact]
    public void JsonThieuKhoiAnhVideo_KhongChungMinhSpHetVideo_CapTotKhongBiGo()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        File.WriteAllText(Cfg.VideoMetaOf(98), System.Text.Json.JsonSerializer.Serialize(
            new VideoMeta(VideoMeta.CurrentVersion, 98, "2026-11-25T00:00:00Z", Url1, "vn-cu", 35, 10, "00", "video/mp4", true, null), LocalMediaIo.JsonOptions));

        // Chắc chắn không có video: ảnh SP + "video": null (dựng từ SpJson như JSON cào thật).
        var sure = HarvestMediaPlan.FromJson(SpJson(98, [Id(1)]))!;
        Assert.True(sure.VideoStateKnown);
        Assert.True(sure.NoVideoConfirmed);
        Assert.True(VideoPair.IsStale(Cfg, sure));

        // Không chắc: thiếu product_images / không có ảnh SP / thiếu khoá video / video sai kiểu / chỉ có item_id.
        var item = """{"item_id":98,"shop_id":7,"title":"x"}""";
        string Wrap(string? productImages) => "{\"data\":{\"item\":" + item + (productImages is null ? "" : ",\"product_images\":" + productImages) + "}}";
        var unsure = new[]
        {
            Wrap(null),                                               // rút gọn: không có product_images
            Wrap("""{"images":[]}"""),                                // product_images rỗng
            Wrap("""{"images":["vn-11134207-img0001"]}"""),          // có ảnh mà thiếu khoá video (Shopee đổi khuôn?)
            Wrap("""{"images":["vn-11134207-img0001"],"video":"x"}"""),   // video sai kiểu
            Wrap("""{"video":null}"""),                               // có khoá video mà không có ảnh SP
            // GĐ8.4 việc 3: khối video là OBJECT mà không đọc được mã / link nào → "không biết", không phải "SP không video" (chỉ JSON null mới chắc)
            Wrap("""{"images":["vn-11134207-img0001"],"video":{}}"""),
            Wrap("""{"images":["vn-11134207-img0001"],"video":{"duration":30}}"""),
            Wrap("""{"images":["vn-11134207-img0001"],"video":{"vid":"","video_id":null}}"""),
        };
        foreach (var json in unsure)
        {
            var plan = HarvestMediaPlan.FromJson(json)!;
            Assert.False(plan.HasVideo);
            Assert.False(plan.VideoStateKnown);
            Assert.False(plan.NoVideoConfirmed);
            Assert.False(VideoPair.IsStale(Cfg, plan), json);         // cặp tốt KHÔNG bị gỡ
        }

        // Có ảnh SP + video là object có mã → SP CÓ video nên không phải "không video".
        var withVideo = HarvestMediaPlan.FromJson(Wrap("""{"images":["vn-11134207-img0001"],"video":{"vid":"vn-moi"}}"""))!;
        Assert.True(withVideo.HasVideo);
        Assert.False(withVideo.NoVideoConfirmed);
    }

    /// <summary>GĐ8.4 việc 1: KHOÁ VIDEO = bỏ query / fragment, lấy đoạn sau '/' cuối, cắt từ '.' đầu tiên, chữ thường (luật chốt chung với app đăng SP).</summary>
    [Theory]
    [InlineData("vn-11110105-6v8h1-mhh2y0micrgn8c", "vn-11110105-6v8h1-mhh2y0micrgn8c")]                                                                     // vid
    [InlineData("api/v4/11110105/mms/vn-11110105-6v8h1-mhh2y0micrgn8c.16000081764039404.mp4", "vn-11110105-6v8h1-mhh2y0micrgn8c")]                       // video_id (đường dẫn)
    [InlineData("https://down-zl-vn.vod.susercontent.com/api/v4/11110105/mms/vn-11110105-6v8h1-mhh2y0micrgn8c.16003091764039417.mp4", "vn-11110105-6v8h1-mhh2y0micrgn8c")]   // URL
    [InlineData("https://mms.vod.susercontent.com/api/v4/11110105/mms/vn-11110105-6v8h1-mhh2y0micrgn8c.default.mp4", "vn-11110105-6v8h1-mhh2y0micrgn8c")]
    [InlineData("https://h/a/VN-ABC.mp4?token=x.y/z#frag.1", "vn-abc")]                         // query / fragment (kể cả có '/' và '.') bỏ trước; chữ thường
    [InlineData("https://h/a/vn-abc.mp4#f?q", "vn-abc")]
    [InlineData("vn-abc?x=1", "vn-abc")]
    [InlineData("0123456789ABCDEF0123456789abcdef", "0123456789abcdef0123456789abcdef")]      // mã hex cũ: không có '.' '/' → chính nó (chữ thường)
    [InlineData("  vn-abc.mp4  ", "vn-abc")]
    [InlineData("api/v4/1/mms/.mp4", null)]                                                     // sau khi cắt không còn gì
    [InlineData("api/v4/1/mms/", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    [InlineData("?only=query", null)]
    public void KhoaVideo_BangLuat(string? input, string? expected) => Assert.Equal(expected, LocalMediaIds.VideoKey(input));

    /// <summary>GĐ8.4 việc 1: so theo KHOÁ — vid ↔ video_id ↔ URL cùng khoá là cùng video (trước đây khác "loại" nên không so được); khoá khác là KHÁC video; một bên không
    /// có mã thì không so được.</summary>
    [Theory]
    [InlineData("vn-11110105-abc", "vn-11110105-abc", true)]
    [InlineData("vn-11110105-abc", "vn-11110105-xyz", false)]                                   // khoá khác → khác
    [InlineData("vn-11110105-abc", "api/v4/11110105/mms/vn-11110105-abc.mp4", true)]          // vid ↔ đường dẫn video_id: CÙNG video (lần cào thiếu vid không còn là "không so được")
    [InlineData("vn-11110105-abc", "https://down-zl-vn.vod.susercontent.com/api/v4/11110105/mms/vn-11110105-abc.16000081.mp4", true)]   // vid ↔ URL
    [InlineData("api/v4/1/mms/a.16000081.mp4", "https://mms.vod.susercontent.com/api/v4/1/mms/a.default.mp4", true)]   // đường dẫn ↔ URL, khác hậu tố định dạng
    [InlineData("VN-ABC", "vn-abc", true)]                                                      // không phân biệt hoa thường
    [InlineData("api/v4/1/mms/a.mp4", "api/v4/1/mms/b.mp4", false)]
    [InlineData("0123456789abcdef0123456789abcdef", "fedcba9876543210fedcba9876543210", false)]
    [InlineData("0123456789abcdef0123456789abcdef", "vn-11110105-abc", false)]                  // hex ↔ vid: khoá khác → khác video
    [InlineData("0123456789abcdef0123456789abcdef", "api/v4/1/mms/a.mp4", false)]
    [InlineData(null, "vn-x", null)]
    [InlineData("vn-x", "", null)]
    [InlineData("vn-x", "api/v4/1/mms/.mp4", null)]                                              // bên kia không rút được khoá
    public void SoMaVideo_TheoKhoa(string? a, string? b, bool? expected)
    {
        Assert.Equal(expected, LocalMediaIds.SameVideoId(a, b));
        Assert.Equal(expected, LocalMediaIds.SameVideoId(b, a));
    }

    /// <summary>GĐ8.4 việc 1 — fixture THẬT (hai SP có video): <c>vid</c>, <c>video_id</c> và MỌI link rút ra đều cùng một khoá; plan lấy đúng khoá đó.</summary>
    [Theory]
    [InlineData("pdp-2tang-8model.json", "vn-11110105-6v8h1-mhh2y0micrgn8c")]
    [InlineData("pdp-video-1tang-11model-2capdm.json", "vn-11110105-6v8h4-mhh2ryt237r838")]
    public void KhoaVideo_FixtureThat_VidVideoIdVaMoiLinkCungMotKhoa(string fixture, string vid)
    {
        var json = File.ReadAllText(HarvestTestData.FixturePath(fixture));
        var plan = HarvestMediaPlan.FromJson(json)!;
        Assert.Equal(vid, plan.VideoId);                                           // vid thắng video_id
        Assert.True(plan.VideoUrls.Count >= 2);
        Assert.All(plan.VideoUrls, u => Assert.Equal(true, LocalMediaIds.SameVideoId(vid, u)));
        Assert.All(plan.VideoUrls, u => Assert.Equal(vid, LocalMediaIds.VideoKey(u)));

        var video = System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("data").GetProperty("product_images").GetProperty("video");
        var videoIdPath = video.GetProperty("video_id").GetString();
        Assert.Contains('/', videoIdPath!);                                         // dạng đường dẫn thật
        Assert.Equal(true, LocalMediaIds.SameVideoId(vid, videoIdPath));            // vid ↔ video_id (lần cào thiếu vid) cùng video
        Assert.Equal(true, LocalMediaIds.SameVideoId(videoIdPath, plan.VideoUrls[0]));
    }

    /// <summary>GĐ8.4 việc 1: lần cào thiếu <c>vid</c> thì mã rơi về đường dẫn <c>video_id</c> — CÙNG khoá với <c>vid</c> trong json → cùng video (cặp đủ thì xong, không gỡ);
    /// đường dẫn khoá KHÁC → video đổi, cặp cũ lỗi thời.</summary>
    [Fact]
    public void CapCuMaVid_PlanChiCoDuongDanVideoId_CungKhoaLaCungVideo_KhoaKhacLaLoiThoi()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        var bytes = Mp4();
        File.WriteAllBytes(Cfg.VideoFileOf(98), bytes);
        File.WriteAllText(Cfg.VideoMetaOf(98), System.Text.Json.JsonSerializer.Serialize(
            new VideoMeta(VideoMeta.CurrentVersion, 98, "2026-11-25T00:00:00Z", Url1, "vn-11110105-vid", 35, bytes.Length, LocalMediaIo.Md5Hex(bytes), "video/mp4", true, null),
            LocalMediaIo.JsonOptions));

        var samePath = PlanOf("api/v4/11110105/mms/vn-11110105-vid.16000081764039404.mp4");   // lần cào thiếu vid, cùng video
        Assert.False(VideoPair.IsStale(Cfg, samePath));
        Assert.NotNull(VideoMeta.TryReadComplete(Cfg, 98, samePath.VideoId));       // chứng minh được là cùng video → "đã có", không tải lại
        var otherPath = PlanOf("api/v4/11110105/mms/vn-11110105-khac.16000081764039404.mp4");
        Assert.True(VideoPair.IsStale(Cfg, otherPath));                             // khoá khác → video đổi
        Assert.Null(VideoMeta.TryReadComplete(Cfg, 98, otherPath.VideoId));
        Assert.True(VideoPair.IsStale(Cfg, PlanOf("vn-11110105-khac")));
        Assert.False(VideoPair.IsStale(Cfg, PlanOf("api/v4/11110105/mms/.mp4")));   // không rút được khoá: không so được → không gỡ
    }

    [Fact]
    public void GoCap_JsonTruoc_MoiToiMp4_JsonKhongGoDuocThiNemVaGiuCaHaiFile()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        File.WriteAllBytes(Cfg.VideoFileOf(99), Mp4());
        File.WriteAllText(Cfg.VideoMetaOf(99), "{}");
        using (new FileStream(Cfg.VideoMetaOf(99), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => VideoPair.Remove(Cfg, 99));
        Assert.True(File.Exists(Cfg.VideoFileOf(99)));                              // json còn thì mp4 cũng còn: cặp nguyên vẹn

        VideoPair.Remove(Cfg, 99);
        Assert.False(File.Exists(Cfg.VideoMetaOf(99)));
        Assert.False(File.Exists(Cfg.VideoFileOf(99)));
        VideoPair.Remove(Cfg, 99);                                                  // không còn gì: không ném
    }

    /// <summary>Việc 1: <c>CdnAnswered</c> chỉ true khi có phản hồi HTTP thật (404 / 410 / quá lớn); Gone không gọi mạng (không link, host lạ) thì false.</summary>
    [Fact]
    public async Task Gone_CdnAnswered_ChiKhiCoPhanHoiHttpThat()
    {
        var real404 = await Saver().RunAsync(JobOf(110, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, true), (real404.Result, real404.CdnAnswered));

        _reply = _ =>
        {
            var content = new StreamContent(new MemoryStream());
            content.Headers.ContentLength = HarvestVideoSaver.MaxDownloadBytes + 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        };
        var tooBig = await Saver().RunAsync(JobOf(111, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, true), (tooBig.Result, tooBig.CdnAnswered));

        _requested.Clear();
        var noLink = await Saver().RunAsync(MediaJob.From(new HarvestMediaPlan(112, [], [], "0123456789abcdef0123456789abcdef", 30), Clock, true, false), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, false), (noLink.Result, noLink.CdnAnswered));
        var foreign = await Saver().RunAsync(MediaJob.From(new HarvestMediaPlan(113, [], ["https://evil.example.com/a.mp4"], "vn-x", 30), Clock, true, false), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, false), (foreign.Result, foreign.CdnAnswered));
        Assert.Empty(_requested);

        // Một link lạ + một link 404 thật: có phản hồi thật → true.
        _reply = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        var mixed = await Saver().RunAsync(MediaJob.From(new HarvestMediaPlan(114, [], ["https://evil.example.com/a.mp4", Url1], "vn-x", 30), Clock, true, false), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, true), (mixed.Result, mixed.CdnAnswered));
    }

    /// <summary>GĐ8.4 việc 2: mỗi kết quả bỏ vĩnh viễn mang MÃ LÝ DO máy đọc (vào <c>.none.json</c>): 404 → cdnGone; mọi link quá lớn → tooLarge (lẫn 404 → cdnGone); không link → noLink;
    /// chỉ host lạ → hostDenied (không gọi mạng); SP không video → noVideo. Lỗi tạm không có mã.</summary>
    [Fact]
    public async Task Gone_CoMaLyDoMayDoc_TheoNguyenNhan()
    {
        var r404 = await Saver().RunAsync(JobOf(140, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, VideoNoneReason.CdnGone), (r404.Result, r404.ReasonCode));

        HttpResponseMessage TooBig()
        {
            var content = new StreamContent(new MemoryStream());
            content.Headers.ContentLength = HarvestVideoSaver.MaxDownloadBytes + 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
        _reply = _ => Task.FromResult(TooBig());
        var big = await Saver().RunAsync(JobOf(141, [Url1, Url2]), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, VideoNoneReason.TooLarge), (big.Result, big.ReasonCode));

        _reply = req => Task.FromResult(req.RequestUri!.ToString() == Url1 ? new HttpResponseMessage(HttpStatusCode.NotFound) : TooBig());
        var mixed = await Saver().RunAsync(JobOf(142, [Url1, Url2]), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, VideoNoneReason.CdnGone), (mixed.Result, mixed.ReasonCode));

        _requested.Clear();
        var noLink = await Saver().RunAsync(MediaJob.From(new HarvestMediaPlan(143, [], [], "vn-x", 30), Clock, true, false), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, VideoNoneReason.NoLink), (noLink.Result, noLink.ReasonCode));
        var foreign = await Saver().RunAsync(MediaJob.From(new HarvestMediaPlan(144, [], ["https://evil.example.com/a.mp4", "http://mms.vod.susercontent.com/a.mp4"], "vn-x", 30), Clock, true, false), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.Gone, VideoNoneReason.HostDenied, false), (foreign.Result, foreign.ReasonCode, foreign.CdnAnswered));
        Assert.Contains("link không được phép", foreign.Reason);
        Assert.Empty(_requested);

        var none = await Saver().RunAsync(MediaJob.From(new HarvestMediaPlan(145, [], [], null, 30, true), Clock, true, false), Cfg, CancellationToken.None);
        Assert.Equal((VideoResult.NoVideo, VideoNoneReason.NoVideo), (none.Result, none.ReasonCode));

        _reply = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var temp = await Saver().RunAsync(JobOf(146, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Retry, temp.Result);
        Assert.Null(temp.ReasonCode);
    }

    /// <summary>GĐ8.4 việc 6: việc video cần GỌI MẠNG khi nào — khớp từng nhánh trước-khi-gọi-mạng của <c>RunAsync</c>.</summary>
    [Fact]
    public async Task NeedsNetwork_KhopCacNhanhTruocKhiGoiMang()
    {
        Assert.False(HarvestVideoSaver.NeedsNetwork(MediaJob.From(new HarvestMediaPlan(150, [], [], null, 30, true), Clock, true, false)));        // SP không video
        Assert.False(HarvestVideoSaver.NeedsNetwork(MediaJob.From(new HarvestMediaPlan(151, [], [], "vn-x", 30), Clock, true, false)));            // không link
        Assert.False(HarvestVideoSaver.NeedsNetwork(MediaJob.From(new HarvestMediaPlan(152, [], ["https://evil.example.com/a.mp4"], "vn-x", 30), Clock, true, false)));   // host lạ
        var gaveUp = JobOf(153, [Url1]);
        Assert.True(HarvestVideoSaver.NeedsNetwork(gaveUp));
        gaveUp.VideoGaveUp = true;                                                  // đã quyết bỏ: chỉ còn gỡ cặp / ghi none
        Assert.False(HarvestVideoSaver.NeedsNetwork(gaveUp));
        Assert.True(HarvestVideoSaver.NeedsNetwork(JobOf(154, ["https://evil.example.com/a.mp4", Url1])));                                         // còn một link được phép

        // Cặp đủ khớp mã: AlreadyHave (không gọi mạng) — chỉ biết khi cho ổ.
        _reply = _ => Task.FromResult(Video(Mp4()));
        await Saver().RunAsync(JobOf(155, [Url1]), Cfg, CancellationToken.None);
        Assert.True(HarvestVideoSaver.NeedsNetwork(JobOf(155, [Url1])));            // không cho ổ: chỉ nhìn plan
        Assert.False(HarvestVideoSaver.NeedsNetwork(JobOf(155, [Url1]), Cfg));
        Assert.True(HarvestVideoSaver.NeedsNetwork(JobOf(155, [Url1], 35, "vn-khac"), Cfg));
    }

    /// <summary>Việc 9: tải được video mới thì <c>.none.json</c> cũ gỡ TRƯỚC khi mp4 / json mới vào — không bao giờ cùng tồn tại. GĐ8.4: gỡ ngay TRƯỚC KHI TẢI; gỡ không được thì
    /// không tải (IoBusy), không tính lần thử CDN.</summary>
    [Fact]
    public async Task TaiDuocVideoMoi_GoNoneTruocKhiGhiJson_GoNoneKhongDuocThiKhongGhiJson()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        VideoNone.Write(Cfg, 120, "bỏ", "vn-cu", Clock);
        var seen = new List<(bool None, bool Json)>();
        _reply = _ =>
        {
            var content = new StreamContent(new ProbeStream(Mp4(2000), () => seen.Add((File.Exists(Cfg.VideoNoneOf(120)), File.Exists(Cfg.VideoMetaOf(120))))));
            content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        };

        // none đang bị giữ → không gỡ được → GĐ8.4 việc 7: phát hiện TRƯỚC khi tải (IoBusy — lỗi ổ đĩa, không phải lỗi CDN), KHÔNG gọi mạng, KHÔNG có json / mp4.
        VideoOutcome locked;
        using (new FileStream(Cfg.VideoNoneOf(120), FileMode.Open, FileAccess.Read, FileShare.Read))
            locked = await Saver().RunAsync(JobOf(120, [Url1], 35, "vn-moi"), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.IoBusy, locked.Result);
        Assert.Contains("chưa gỡ được file đánh dấu", locked.Reason);
        Assert.Empty(_requested);                                                   // không tải rồi mới thấy không ghi được
        Assert.Empty(seen);
        Assert.True(File.Exists(Cfg.VideoNoneOf(120)));
        Assert.False(File.Exists(Cfg.VideoMetaOf(120)));
        Assert.False(File.Exists(Cfg.VideoFileOf(120)));
        Assert.False(File.Exists(Cfg.VideoFileOf(120) + ".part"));

        seen.Clear();
        var ok = await Saver().RunAsync(JobOf(120, [Url1], 35, "vn-moi"), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Saved, ok.Result);
        Assert.NotEmpty(seen);
        Assert.All(seen, s => Assert.False(s.Json));                                // json chỉ xuất hiện sau khi tải xong
        Assert.All(seen, s => Assert.False(s.None));                                // none đã gỡ từ TRƯỚC khi bắt đầu tải
        Assert.False(File.Exists(Cfg.VideoNoneOf(120)));
        Assert.True(File.Exists(Cfg.VideoMetaOf(120)));
        Assert.NotNull(VideoMeta.TryReadComplete(Cfg, 120, "vn-moi"));
    }

    [Fact]
    public void VideoNone_GhiDocKhopVaGo()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        VideoNone.Write(Cfg, 121, "lý do", "vn-1", Clock);
        Assert.Equal(["version", "itemId", "reason", "shopeeVideoId", "at"],
            System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Cfg.VideoNoneOf(121)))!.AsObject().Select(kv => kv.Key));
        Assert.Equal("vn-1", VideoNone.TryRead(Cfg, 121)!.ShopeeVideoId);
        Assert.Null(VideoNone.TryRead(Cfg, 999));                                    // không có file
        Assert.Equal(Path.Combine(Cfg.VideosDir, "121.none.json"), Cfg.VideoNoneOf(121));

        File.WriteAllText(Cfg.VideoNoneOf(121), "{ hỏng");
        Assert.Null(VideoNone.TryRead(Cfg, 121));
        Assert.False(VideoNone.Matches(Cfg, new HarvestMediaPlan(121, [], [Url1], "vn-1", 35)));   // hỏng → không khớp
        VideoNone.Write(Cfg, 121, "lý do", "vn-1", Clock, VideoNoneReason.CdnGone, [Url1]);
        Assert.True(VideoNone.Matches(Cfg, new HarvestMediaPlan(121, [], [Url1], "vn-1", 35)));    // cùng khoá video đã bỏ, lý do chắc chắn, không link mới
        Assert.False(VideoNone.Matches(Cfg, new HarvestMediaPlan(121, [], [Url1], "vn-2", 35)));   // mã khác
        Assert.False(VideoNone.Matches(Cfg, new HarvestMediaPlan(121, [], [Url1], null, 35)));     // plan không mã: không so được
        Assert.True(VideoNone.Matches(Cfg, new HarvestMediaPlan(121, [], [], null, 35, VideoStateKnown: true)));    // SP vẫn không video (dữ liệu đủ chắc)
        Assert.False(VideoNone.Matches(Cfg, new HarvestMediaPlan(121, [], [], null, 35)));         // không đủ chắc → không khớp

        VideoNone.Write(Cfg, 121, "lý do", null, Clock);                              // không có mã video: không ghi trường
        Assert.DoesNotContain("shopeeVideoId", File.ReadAllText(Cfg.VideoNoneOf(121)));
        VideoNone.Remove(Cfg, 121);
        Assert.False(File.Exists(Cfg.VideoNoneOf(121)));
        VideoNone.Remove(Cfg, 121);                                                  // không còn: không ném
    }

    /// <summary>GĐ8.4 việc 2: khuôn mới của none CHỈ THÊM <c>reasonCode</c> + <c>triedLinks</c> vào cuối (trường cũ giữ nguyên thứ tự); đọc lại đủ; file cũ (không có hai trường) vẫn đọc được.</summary>
    [Fact]
    public void VideoNone_KhuonThemReasonCodeVaTriedLinks_FileCuVanDocDuoc()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        VideoNone.Write(Cfg, 130, "lý do", "vn-1", Clock, VideoNoneReason.CdnGone, [Url1, Url2]);
        var root = JsonNode.Parse(File.ReadAllText(Cfg.VideoNoneOf(130)))!.AsObject();
        Assert.Equal(["version", "itemId", "reason", "shopeeVideoId", "at", "reasonCode", "triedLinks"], root.Select(kv => kv.Key));
        Assert.Equal("cdnGone", (string?)root["reasonCode"]);
        Assert.Equal([Url1, Url2], root["triedLinks"]!.AsArray().Select(n => (string?)n));
        var read = VideoNone.TryRead(Cfg, 130)!;
        Assert.Equal("cdnGone", read.ReasonCode);
        Assert.Equal([Url1, Url2], read.TriedLinks);

        VideoNone.Write(Cfg, 130, "lý do", "vn-1", Clock, VideoNoneReason.NoLink, []);   // không có link nào thử: vẫn ghi mảng rỗng (khác "không biết")
        Assert.Empty(JsonNode.Parse(File.ReadAllText(Cfg.VideoNoneOf(130)))!["triedLinks"]!.AsArray());

        File.WriteAllText(Cfg.VideoNoneOf(130), """{"version":1,"itemId":130,"reason":"cũ","shopeeVideoId":"vn-1","at":"2026-11-25T00:00:00Z"}""");
        var old = VideoNone.TryRead(Cfg, 130)!;
        Assert.Null(old.ReasonCode);
        Assert.Null(old.TriedLinks);
        Assert.False(VideoNone.Matches(Cfg, new HarvestMediaPlan(130, [], [], "vn-1", 35)));   // file ghi trước GĐ8.4: không biết lý do → không tin, xếp việc lại
    }

    /// <summary>GĐ8.4 việc 2: <c>Matches</c> cùng khoá video chỉ true khi lý do CHẮC CHẮN và plan không có link nào ngoài các link đã thử. <c>hostDenied</c> / <c>attempts</c> / không mã lý do →
    /// cào lại thì xếp việc lại. Link so theo ĐƯỜNG DẪN (host <c>down-*-vn</c> luân phiên không tính là link mới).</summary>
    [Theory]
    // lý do chắc chắn + cùng link → khớp
    [InlineData("cdnGone", new[] { Url1 }, new[] { Url1 }, true)]
    [InlineData("tooLarge", new[] { Url1 }, new[] { Url1 }, true)]
    [InlineData("cdnGone", new[] { Url1, Url2 }, new[] { Url2 }, true)]                                  // plan chỉ còn một phần các link đã thử
    [InlineData("noLink", new string[0], new string[0], true)]                                           // vẫn không link
    [InlineData("noVideo", new string[0], new string[0], true)]
    // có link MỚI → không khớp
    [InlineData("cdnGone", new[] { Url1 }, new[] { Url1, Url2 }, false)]
    [InlineData("cdnGone", new string[0], new[] { Url1 }, false)]
    [InlineData("noLink", new string[0], new[] { Url1 }, false)]                                         // none "không link" mà nay có link
    [InlineData("tooLarge", new[] { Url1 }, new[] { Url2 }, false)]
    // lý do KHÔNG chắc → luôn xếp lại
    [InlineData("hostDenied", new[] { "https://evil.example.com/a.mp4" }, new[] { "https://evil.example.com/a.mp4" }, false)]
    [InlineData("attempts", new[] { Url1 }, new[] { Url1 }, false)]
    [InlineData(null, new[] { Url1 }, new[] { Url1 }, false)]
    [InlineData("khong-biet", new[] { Url1 }, new[] { Url1 }, false)]
    public void VideoNone_Matches_CungKhoa_ChiKhiLyDoChacVaKhongCoLinkMoi(string? code, string[] tried, string[] planLinks, bool expected)
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        VideoNone.Write(Cfg, 131, "lý do", "vn-11110105-vid", Clock, code, tried);
        var plan = new HarvestMediaPlan(131, [], planLinks, "vn-11110105-vid", 35);
        Assert.Equal(expected, VideoNone.Matches(Cfg, plan));
        // Cùng khoá nhưng mã viết dạng đường dẫn video_id (lần cào thiếu vid): vẫn cùng video → cùng kết quả.
        Assert.Equal(expected, VideoNone.Matches(Cfg, plan with { VideoId = "api/v4/11110105/mms/vn-11110105-vid.16000081764039404.mp4" }));
        // Khoá khác → không bao giờ khớp, dù lý do chắc + link y hệt.
        Assert.False(VideoNone.Matches(Cfg, plan with { VideoId = "vn-11110105-khac" }));
    }

    [Fact]
    public void VideoNone_Matches_LinkSoTheoDuongDan_DoiHostCdnKhongPhaiLinkMoi()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        VideoNone.Write(Cfg, 132, "lý do", "vn-11110105-vid", Clock, VideoNoneReason.CdnGone, [Url2]);
        var rotatedHost = "https://down-ws-vn.vod.susercontent.com/api/v4/11110105/mms/vn-11110105-vid.16000081.mp4?x=1";   // Url2 đổi host + thêm query
        Assert.True(VideoNone.Matches(Cfg, new HarvestMediaPlan(132, [], [rotatedHost], "vn-11110105-vid", 35)));
        Assert.False(VideoNone.Matches(Cfg, new HarvestMediaPlan(132, [], [rotatedHost.Replace("16000081", "16000082")], "vn-11110105-vid", 35)));   // đường dẫn khác = link mới
    }

    [Fact]
    public async Task FileDoLanTruoc_DuocGhiDe_KhongSotPart()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        File.WriteAllText(Cfg.VideoFileOf(92) + ".part", "rác của lần crash trước");
        _reply = _ => Task.FromResult(Video(Mp4()));
        var r = await Saver().RunAsync(JobOf(92, [Url1]), Cfg, CancellationToken.None);
        Assert.Equal(VideoResult.Saved, r.Result);
        Assert.False(File.Exists(Cfg.VideoFileOf(92) + ".part"));
    }

    [Fact]
    public async Task HuyGiuaChung_Nem_XoaFileTam()
    {
        using var cts = new CancellationTokenSource();
        _replyCt = async (_, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return Video(Mp4());
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Saver().RunAsync(JobOf(93, [Url1]), Cfg, cts.Token));
        Assert.False(Directory.Exists(Cfg.VideosDir) && Directory.GetFiles(Cfg.VideosDir).Length > 0);
    }

    [Fact]
    public void ClientMacDinh_DiThang_KhongProxyHeThong_HeaderGiongTrinhDuyet()
    {
        using var c = HarvestVideoSaver.CreateDefaultClient();
        Assert.Contains("Chrome", c.DefaultRequestHeaders.UserAgent.ToString());
        Assert.Equal("https://shopee.vn/", c.DefaultRequestHeaders.Referrer?.ToString());
        Assert.Equal(Timeout.InfiniteTimeSpan, c.Timeout);                          // trần theo từng lần tải (HarvestVideoSaver.AttemptTimeout), không theo HttpClient
        Assert.True(HarvestVideoSaver.IsAllowedUrl(Url1, out _));
        Assert.False(HarvestVideoSaver.IsAllowedUrl("https://shopee.vn.evil.com/a", out _));
        Assert.True(HarvestVideoSaver.IsAllowedUrl("https://down-ws-vn.vod.susercontent.com/a.mp4", out _));
    }
}
