using System.Security.Cryptography;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>Nguồn video Hub GIẢ (kho /files trong bộ nhớ): đếm lời gọi, chèn lỗi, giữ cổng để dựng hai yêu cầu chồng nhau.</summary>
internal sealed class FakeHubVideos : IHubVideoSource
{
    private readonly object _l = new();
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    public int ManifestCalls, MetaDownloads, Mp4Downloads;
    public Exception? ManifestError { get; set; }
    public Exception? MetaError { get; set; }
    public Exception? Mp4Error { get; set; }
    public Func<Task>? Mp4Gate { get; set; }
    /// <summary>Chờ theo token trước khi tải mp4 (treo tới khi bị huỷ) — dựng "Hub tải mãi không xong".</summary>
    public Func<string, CancellationToken, Task>? Mp4GateCt { get; set; }
    /// <summary>Chờ theo token trước khi trả manifest.</summary>
    public Func<CancellationToken, Task>? ManifestGate { get; set; }
    public int MaxConcurrentMeta;
    private int _concurrentMeta;
    /// <summary>Số lượt tải mp4 đang chạy cùng lúc (tối đa đạt được) — kiểm trần <see cref="VideoService.HubDownloadParallelism"/>.</summary>
    public int MaxConcurrentMp4;
    private int _concurrentMp4;
    /// <summary><c>maxBytes</c> của lần tải mp4 gần nhất / của lần tải meta gần nhất (để kiểm trần được truyền xuống nguồn Hub).</summary>
    public long LastMp4MaxBytes, LastMetaMaxBytes;
    public Func<Task>? MetaDelay { get; set; }
    /// <summary>(tên meta, huỷ) → chờ trước khi trả meta; dùng để dựng meta tải "mãi không xong" tới khi bị huỷ.</summary>
    public Func<string, CancellationToken, Task>? MetaGate { get; set; }
    /// <summary>Mtime của từng tên (mặc định = lúc gọi) — để dựng nhiều đời meta của một SP.</summary>
    public Dictionary<string, DateTimeOffset> Mtimes { get; } = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<FileManifestEntry>> ManifestAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref ManifestCalls);
        if (ManifestGate is not null) await ManifestGate(ct);
        if (ManifestError is not null) throw ManifestError;
        lock (_l)
            return [.. Files.Select(kv => new FileManifestEntry
            {
                Name = kv.Key, Version = 1, Size = kv.Value.Length, Hash = Convert.ToHexString(SHA256.HashData(kv.Value)), Mtime = Mtimes.TryGetValue(kv.Key, out var mt) ? mt : DateTimeOffset.UtcNow,
            })];
    }

    public async Task<byte[]?> DownloadAsync(string name, int maxBytes, CancellationToken ct)
    {
        LastMetaMaxBytes = maxBytes;
        Interlocked.Increment(ref MetaDownloads);
        var now = Interlocked.Increment(ref _concurrentMeta);
        lock (_l) MaxConcurrentMeta = Math.Max(MaxConcurrentMeta, now);
        try
        {
            if (MetaDelay is not null) await MetaDelay();
            if (MetaGate is not null) await MetaGate(name, ct);
            if (MetaError is not null) throw MetaError;
            byte[]? bytes;
            lock (_l) bytes = Files.TryGetValue(name, out var b) ? b : null;
            if (bytes is not null && bytes.Length > maxBytes) throw new InvalidDataException("vượt trần meta");
            return bytes;
        }
        finally { Interlocked.Decrement(ref _concurrentMeta); }
    }

    public async Task<bool> DownloadToFileAsync(string name, string destPath, long maxBytes, CancellationToken ct)
    {
        LastMp4MaxBytes = maxBytes;
        Interlocked.Increment(ref Mp4Downloads);
        var now = Interlocked.Increment(ref _concurrentMp4);
        lock (_l) MaxConcurrentMp4 = Math.Max(MaxConcurrentMp4, now);
        try
        {
            if (Mp4Gate is not null) await Mp4Gate();
            if (Mp4GateCt is not null) await Mp4GateCt(name, ct);
            if (Mp4Error is not null) throw Mp4Error;
            byte[]? b;
            lock (_l) Files.TryGetValue(name, out b);
            if (b is null) return false;
            if (b.Length > maxBytes) throw new InvalidDataException("vượt trần");
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            await File.WriteAllBytesAsync(destPath, b, ct);
            return true;
        }
        finally { Interlocked.Decrement(ref _concurrentMp4); }
    }
}

/// <summary>
/// B3 — <see cref="VideoService"/> với nguồn Hub (máy xuất không có ổ video của máy cào). Nguồn null → y như cũ (các bộ test cũ không đổi). Thư mục tạm,
/// Hub giả: không đụng %APPDATA% thật, không gọi Hub thật.
/// </summary>
public sealed class VideoServiceHubTests : IDisposable
{
    private readonly VideoWorld _w = new();
    private readonly FakeHubVideos _hub = new();
    private readonly string _cache;
    private DateTimeOffset _clock = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private readonly VideoService _svc;

    public VideoServiceHubTests()
    {
        _cache = Path.Combine(_w.Dir, "cache");
        _svc = _w.WithHub(_hub, _cache, () => _clock);
    }

    public void Dispose() => _w.Dispose();

    /// <summary>Đặt cặp video của SP lên Hub như máy cào đẩy (mp4 + meta JSON). Trả mp4. <paramref name="hubVideoId"/>: mã video HIỆN TẠI của SP gốc trên Hub JSON.</summary>
    private readonly Dictionary<long, string> _mp4Names = [];
    private readonly Dictionary<long, string> _metaNames = [];

    /// <param name="mtime">Mtime của meta trên Hub (null = lúc gọi); mp4 luôn mới hơn một chút.</param>
    /// <param name="wrongNameSha">Đặt tên meta bằng SHA KHÁC nội dung (Hub trả nội dung không khớp tên).</param>
    private byte[] PutOnHub(long itemId, byte[]? mp4 = null, bool within = true, string? videoId = "vn-11110105-vid0001", string? hubVideoId = "same",
        long? metaBytes = null, long? metaItemId = null, string? md5 = null, bool writeMp4 = true, DateTimeOffset? mtime = null, bool wrongNameSha = false,
        bool setCurrent = true, string savedAt = "2026-12-01T00:00:00Z")
    {
        mp4 ??= Mp4Builder.Build(2000, (byte)itemId);
        var nameMd5 = Convert.ToHexString(MD5.HashData(mp4)).ToLowerInvariant();   // tên luôn mang md5 THẬT của mp4
        var mp4Name = HubVideoFiles.Mp4Name(itemId, nameMd5);
        if (writeMp4) _hub.Files[mp4Name] = mp4;
        var meta = new VideoMeta(VideoMeta.CurrentVersion, metaItemId ?? itemId, savedAt, "https://example.invalid/v.mp4", videoId, 15,
            metaBytes ?? mp4.Length, md5 ?? nameMd5, "video/mp4", within, within ? null : "quá dài");
        var metaJson = JsonSerializer.SerializeToUtf8Bytes(meta, LocalMediaIo.JsonOptions);
        var metaName = HubVideoFiles.MetaName(itemId, nameMd5, wrongNameSha ? new string('0', 12) : HubVideoFiles.MetaSha12(metaJson));
        _hub.Files[metaName] = metaJson;
        if (mtime is { } t) { _hub.Mtimes[metaName] = t; _hub.Mtimes[mp4Name] = t.AddSeconds(-1); }
        _mp4Names[itemId] = mp4Name;
        _metaNames[itemId] = metaName;
        if (setCurrent) _w.HubVideoIds[itemId] = hubVideoId == "same" ? videoId : hubVideoId;
        return mp4;
    }

    private async Task<VideoPlanRow> PlanAsync(string sku, long itemId)
    {
        await _w.Ledger(sku, itemId);
        return (await _svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), sku, "live")], CancellationToken.None))[0];
    }

    // ── nguồn null = y như cũ ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NguonNull_KhongCoBanCucBo_VanLaNotOnDisk_KhongTaoKhoDem()
    {
        await _w.Ledger("SKU-1", 10);
        var row = (await _w.Plan("SKU-1"))[0];

        Assert.Equal(VideoPlanRow.Skip, row.Status);
        Assert.Equal(VideoReasons.NotOnDisk, row.Reason);
        Assert.False(Directory.Exists(_cache));
        Assert.Equal(0, _hub.ManifestCalls);
    }

    // ── lấy từ Hub ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LayTuHub_KeHoachSanSang_ChiTaiMeta_KhongTaiMp4()
    {
        var mp4 = PutOnHub(10);

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(mp4.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
        Assert.Equal(15, row.DurationSec);
        Assert.Equal((1, 1, 0), (_hub.ManifestCalls, _hub.MetaDownloads, _hub.Mp4Downloads));   // KHÔNG tải mp4 ở bước kế hoạch
    }

    [Fact]
    public async Task LayTuHub_TaiFile_DoiMd5NhuCu_KhoDemRieng_KhongGhiVaoThuMucVideoCuaHarvest()
    {
        var mp4 = PutOnHub(10);

        var r = await _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);

        Assert.True(r.Ready, r.Reason);
        Assert.Equal(Mp4Md5Changer.TryAppend(mp4, VideoWorld.Shop, 10), r.Content);   // đúng bản đổi MD5 theo shop
        Assert.Empty(Directory.GetFiles(_w.Settings.VideosDir));                      // thư mục video của Harvest KHÔNG bị ghi
        var cached = Directory.GetFiles(_cache);
        Assert.Single(cached);
        Assert.Matches(@"^hv-10-[0-9a-f]{32}\.mp4$", Path.GetFileName(cached[0]));    // và không để lại file tạm
        Assert.Equal(1, _hub.Mp4Downloads);
    }

    [Fact]
    public async Task DaCoBanDemDungMd5_KhongTaiLai_BanDemHongThiTaiLai()
    {
        PutOnHub(10);
        await _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);
        var again = await _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);
        Assert.True(again.Ready);
        Assert.Equal(1, _hub.Mp4Downloads);   // lần hai dùng bản đệm

        var cached = Directory.GetFiles(_cache).Single();
        var bad = File.ReadAllBytes(cached);
        bad[50] ^= 0x33;
        File.WriteAllBytes(cached, bad);       // bản đệm bị hỏng (cùng cỡ)
        var third = await _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);
        Assert.True(third.Ready);
        Assert.Equal(2, _hub.Mp4Downloads);    // md5 lệch → tải lại
    }

    [Fact]
    public async Task HaiYeuCauCungItemId_KhongTaiChong()
    {
        PutOnHub(10);
        var gate = new TaskCompletionSource();
        _hub.Mp4Gate = () => gate.Task;

        var a = _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);
        var b = _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);
        await Task.Delay(100);   // cả hai đã tới cổng
        gate.SetResult();
        var (ra, rb) = (await a, await b);

        Assert.True(ra.Ready && rb.Ready);
        Assert.Equal(1, _hub.Mp4Downloads);
        Assert.Equal(ra.Content, rb.Content);
    }

    [Fact]
    public async Task Mp4TrenHubLechMd5_Partial_XoaBanTam()
    {
        var mp4 = PutOnHub(10);
        var bad = (byte[])mp4.Clone();
        bad[100] ^= 0x55;                                  // cùng cỡ, khác nội dung: manifest (cỡ) khớp, md5 theo meta không khớp
        _hub.Files[_mp4Names[10]] = bad;

        var r = await _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);

        Assert.False(r.Ready);
        Assert.Equal(VideoReasons.Partial, r.Reason);
        Assert.Empty(Directory.GetFiles(_cache));          // không để bản hỏng / file tạm
    }

    [Fact]
    public async Task Mp4VaMetaLechCo_Partial_TruocKhiTai()
    {
        PutOnHub(10, metaBytes: 5555);                     // meta nói cỡ khác cỡ mp4 trong manifest

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoReasons.Partial, row.Reason);
        Assert.Equal(0, _hub.Mp4Downloads);
    }

    [Fact]
    public async Task MetaThieuMp4_Partial()
    {
        PutOnHub(10, writeMp4: false);

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoReasons.Partial, row.Reason);
    }

    [Fact]
    public async Task MetaSaiItemId_KhongDung_HubUnreadable()
    {
        PutOnHub(10, metaItemId: 99);

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoReasons.HubUnreadable, row.Reason);
        Assert.Equal(0, _hub.Mp4Downloads);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-5L)]
    [InlineData(31L * 1024 * 1024)]   // quá 30 MB
    public async Task MetaCoBytesNgoaiKhoang_KhongDung(long bytes)
    {
        PutOnHub(10, metaBytes: bytes);

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoReasons.HubUnreadable, row.Reason);
    }

    [Fact]
    public async Task MetaMd5KhongPhaiHex_KhongDung()
    {
        PutOnHub(10, md5: "../../etc/passwd");

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoReasons.HubUnreadable, row.Reason);
    }

    [Fact]
    public async Task HubKhongCoVideo_VanNotOnDisk()
    {
        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoReasons.NotOnDisk, row.Reason);
        Assert.Equal(0, _hub.MetaDownloads);
    }

    [Fact]
    public async Task HubLoi_LyDoRieng_KhongBaoNhamLaKhongCo()
    {
        PutOnHub(10);
        _hub.ManifestError = new HttpRequestException("rớt mạng");
        var row = await PlanAsync("SKU-1", 10);
        Assert.Equal(VideoReasons.HubUnreadable, row.Reason);
        Assert.NotEqual(VideoReasons.NotOnDisk, row.Reason);

        // Manifest ổn, tải meta lỗi.
        _hub.ManifestError = null;
        _clock = _clock.AddMinutes(5);   // qua hạn nhớ manifest
        _hub.MetaError = new HttpRequestException("rớt mạng");
        var row2 = (await _svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], CancellationToken.None))[0];
        Assert.Equal(VideoReasons.HubUnreadable, row2.Reason);
    }

    [Fact]
    public async Task HubLoiKhiTaiMp4_HubUnreadable_KhongDeLaiFile()
    {
        PutOnHub(10);
        _hub.Mp4Error = new HttpRequestException("rớt mạng");

        var r = await _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);

        Assert.Equal(VideoReasons.HubUnreadable, r.Reason);
        Assert.Empty(Directory.GetFiles(_cache));
    }

    [Fact]
    public async Task Mp4LaKhongCoHop_OddMp4()
    {
        var odd = new byte[3000];
        new byte[] { 0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p' }.CopyTo(odd, 0);
        odd[27] = 3;   // hộp thứ hai khai size 3 < 8 byte đầu hộp → các hộp không phủ đúng tới hết file
        PutOnHub(10, mp4: odd);

        var r = await _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);

        Assert.Equal(VideoReasons.OddMp4, r.Reason);
    }

    // ── luật cũ vẫn áp cho SP lấy từ Hub ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task VideoNgoaiGioiHan_DungLyDoCuaMeta()
    {
        PutOnHub(10, within: false);
        Assert.Equal("quá dài", (await PlanAsync("SKU-1", 10)).Reason);
    }

    [Fact]
    public async Task KhacVideoHienTaiCuaSPGocTrenHub_DifferentVideo()
    {
        PutOnHub(10, videoId: "vn-11110105-vid0001", hubVideoId: "vn-11110105-vid0002");
        Assert.Equal(VideoReasons.DifferentVideo, (await PlanAsync("SKU-1", 10)).Reason);
    }

    [Fact]
    public async Task QuaTranCoSauKhiThemHop_TooBig()
    {
        var big = Mp4Builder.BuildExactly((int)ShopeeVideoLimits.MaxBytes - 10);
        PutOnHub(10, mp4: big);
        Assert.Equal(VideoReasons.TooBig, (await PlanAsync("SKU-1", 10)).Reason);
    }

    // ── có bản cục bộ thì KHÔNG hỏi Hub ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CoBanCucBo_DuongCuNguyenVen_KhongHoiHub()
    {
        _w.AddVideo(10);                  // có .json + .mp4 trên ổ
        PutOnHub(10, mp4: Mp4Builder.Build(5000, 77));   // Hub có bản khác — không được dùng
        var row = await PlanAsync("SKU-1", 10);
        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(0, _hub.ManifestCalls);

        var r = await _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);
        Assert.True(r.Ready);
        Assert.Equal(0, _hub.Mp4Downloads);
        Assert.False(Directory.Exists(_cache));
    }

    [Fact]
    public async Task V5_CoNoneJson_HubKhongCo_GiuLyDoTuNone()
    {
        _w.AddNone(10, VideoNoneReason.NoVideo);
        var row = await PlanAsync("SKU-1", 10);
        Assert.Contains("SP gốc không có video", row.Reason);   // Hub không có bản dùng được → giữ nguyên kết luận cục bộ
        Assert.Equal(1, _hub.ManifestCalls);                    // nhưng ĐÃ hỏi Hub
    }

    [Fact]
    public async Task V5_CoNoneJson_HubCoBanDung_DungBanHub_KhongGhiGiVaoThuMucVideo()
    {
        _w.AddNone(10, VideoNoneReason.NoVideo);
        var mp4 = PutOnHub(10);
        var before = Directory.GetFileSystemEntries(_w.Settings.VideosDir).OrderBy(x => x).ToList();

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(mp4.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
        Assert.Equal(before, Directory.GetFileSystemEntries(_w.Settings.VideosDir).OrderBy(x => x).ToList());   // không ghi / xoá gì trong videosDir
    }

    [Fact]
    public async Task V5_BanCucBoHong_HubCoBanDung_DungBanHub()
    {
        _w.AddVideo(10, md5: new string('0', 32));   // json có, mp4 lệch md5 → Partial cục bộ
        var mp4 = PutOnHub(10);
        var row = await PlanAsync("SKU-1", 10);
        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(mp4.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
    }

    [Fact]
    public async Task V5_BanCucBoHong_HubKhongCo_GiuPartial()
    {
        _w.AddVideo(10, md5: new string('0', 32));
        Assert.Equal(VideoReasons.Partial, (await PlanAsync("SKU-1", 10)).Reason);
        Assert.Equal(1, _hub.ManifestCalls);
    }

    // ── manifest nhớ 60 giây, meta song song 4 ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ManifestNho60Giay()
    {
        PutOnHub(10);
        await PlanAsync("SKU-1", 10);
        await _svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], CancellationToken.None);
        Assert.Equal(1, _hub.ManifestCalls);

        _clock = _clock.AddSeconds(30);
        await _svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], CancellationToken.None);
        Assert.Equal(1, _hub.ManifestCalls);

        _clock = _clock.AddSeconds(31);   // quá 60 giây
        await _svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], CancellationToken.None);
        Assert.Equal(2, _hub.ManifestCalls);
    }

    [Fact]
    public async Task MetaTaiSongSongToiDa4()
    {
        var inputs = new List<VideoPlanInput>();
        for (var i = 1; i <= 24; i++)
        {
            PutOnHub(100 + i);
            await _w.Ledger($"SKU-{i}", 100 + i);
            inputs.Add(new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(i), $"SKU-{i}", "live"));
        }
        _hub.MetaDelay = () => Task.Delay(30);

        var rows = await _svc.PlanAsync(VideoWorld.Shop, inputs, CancellationToken.None);

        Assert.All(rows, r => Assert.Equal(VideoPlanRow.Ready, r.Status));
        Assert.Equal(24, _hub.MetaDownloads);
        Assert.InRange(_hub.MaxConcurrentMeta, 2, VideoService.MetaParallelism);   // có song song, không quá 4
        Assert.Equal(0, _hub.Mp4Downloads);
    }

    // ── dọn kho đệm ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void DonKhoDem_XoaCuQua14Ngay_GiuMoi_KhongDungFileLa()
    {
        Directory.CreateDirectory(_cache);
        var md5 = new string('a', 32);
        string F(string name, double ageDays)
        {
            var p = Path.Combine(_cache, name);
            File.WriteAllBytes(p, new byte[100]);
            File.SetLastWriteTimeUtc(p, _clock.UtcDateTime.AddDays(-ageDays));
            return p;
        }
        var old = F($"hv-1-{md5}.mp4", 15);
        var fresh = F($"hv-2-{md5}.mp4", 3);
        var staleTmp = F($"hv-3-{md5}.mp4.{new string('b', 32)}.tmp", 2);   // tạm dở dang > 1 ngày → dọn
        var stalePart = F($"hv-4-{md5}.mp4.{new string('c', 32)}.part", 2);   // .part dở dang > 1 ngày → dọn
        var freshTmp = F($"hv-6-{md5}.mp4.{new string('d', 32)}.tmp", 0.125);    // tạm mới (3 giờ — lượt tải đang chạy) → KHÔNG đụng
        var freshPart = F($"hv-8-{md5}.mp4.{new string('e', 32)}.part", 0.125);
        var foreign1 = F("notes.txt", 100);                       // file lạ, rất cũ — KHÔNG được xoá
        var foreign2 = F("hv-abc-zzz.mp4", 100);
        var foreign3 = F($"other-{md5}.mp4", 100);
        var foreign4 = F($"hv-5-{md5}.mp4.bak", 100);
        Directory.CreateDirectory(Path.Combine(_cache, "sub"));
        var nested = Path.Combine(_cache, "sub", $"hv-9-{md5}.mp4");
        File.WriteAllBytes(nested, new byte[10]);
        File.SetLastWriteTimeUtc(nested, _clock.UtcDateTime.AddDays(-100));   // thư mục con: không đệ quy
        // thư mục NGOÀI kho đệm cũng không bị đụng
        var outside = Path.Combine(_w.Dir, $"hv-7-{md5}.mp4");
        File.WriteAllBytes(outside, new byte[10]);
        File.SetLastWriteTimeUtc(outside, _clock.UtcDateTime.AddDays(-100));

        var n = _svc.CleanCache();

        Assert.Equal(3, n);
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(staleTmp));
        Assert.False(File.Exists(stalePart));
        Assert.True(File.Exists(fresh));
        Assert.All(new[] { freshTmp, freshPart }, p => Assert.True(File.Exists(p), p));
        Assert.All(new[] { foreign1, foreign2, foreign3, foreign4, nested, outside }, p => Assert.True(File.Exists(p), p));
    }

    [Fact]
    public void DonKhoDem_VuotTran_XoaCuNhatTruoc()
    {
        Directory.CreateDirectory(_cache);
        var md5 = new string('c', 32);
        for (var i = 1; i <= 5; i++)
        {
            var p = Path.Combine(_cache, $"hv-{i}-{md5}.mp4");
            File.WriteAllBytes(p, new byte[1000]);
            File.SetLastWriteTimeUtc(p, _clock.UtcDateTime.AddDays(-i));   // 5 cũ nhất … 1 mới nhất
        }

        var n = _svc.CleanCache(maxBytes: 2500);   // giữ tối đa 2 file

        Assert.Equal(3, n);
        Assert.True(File.Exists(Path.Combine(_cache, $"hv-1-{md5}.mp4")));
        Assert.True(File.Exists(Path.Combine(_cache, $"hv-2-{md5}.mp4")));
        Assert.False(File.Exists(Path.Combine(_cache, $"hv-5-{md5}.mp4")));
    }

    [Fact]
    public void DonKhoDem_KhongCoKho_KhongNem()
    {
        Assert.Equal(0, _svc.CleanCache());
        Assert.Equal(0, _w.Service.CleanCache());   // bản không có nguồn Hub: không có kho đệm
    }

    [Fact]
    public async Task SPChuaCoTrenHub_VaLedgerKhongCo_VanChay()
    {
        // Kế hoạch trộn: SP 10 có trên Hub, SP 11 chỉ có trên ổ, SP 12 không đâu cả — mỗi SP một kết luận riêng.
        PutOnHub(10);
        _w.AddVideo(11);
        await _w.Ledger("A", 10);
        await _w.Ledger("B", 11);
        await _w.Ledger("C", 12);

        var rows = await _svc.PlanAsync(VideoWorld.Shop,
            [.. new[] { "A", "B", "C" }.Select((s, i) => new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(i), s, "live"))], CancellationToken.None);

        Assert.Equal([VideoPlanRow.Ready, VideoPlanRow.Ready, VideoPlanRow.Skip], rows.Select(r => r.Status));
        Assert.Equal(VideoReasons.NotOnDisk, rows[2].Reason);
        Assert.Equal(1, _hub.MetaDownloads);   // chỉ SP 10 và 12 hỏi Hub; 12 không có meta trên Hub nên không tải; 11 có bản cục bộ
    }

    // ── T7: tên bất biến gồm mã nội dung — chọn meta mới nhất có đủ mp4, kiểm tên khớp nội dung ────────────────────────

    [Fact]
    public async Task T7_NhieuDoiMeta_ChonMetaMoiNhatCoDuMp4CungMd5_BoQuaMetaMoiHonMaThieuMp4()
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var oldMp4 = PutOnHub(10, Mp4Builder.Build(1500, 1), mtime: t0, savedAt: "2026-12-01T00:00:00Z");
        var midMp4 = PutOnHub(10, Mp4Builder.Build(2500, 2), mtime: t0.AddHours(1), savedAt: "2026-12-01T01:00:00Z");
        PutOnHub(10, Mp4Builder.Build(3500, 3), mtime: t0.AddHours(2), savedAt: "2026-12-01T02:00:00Z", writeMp4: false);   // meta MỚI NHẤT nhưng mp4 chưa lên (máy cào đang đẩy dở)

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(midMp4.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);   // đời giữa: mới nhất trong các đời ĐỦ CẶP
        Assert.NotEqual(oldMp4.Length, midMp4.Length);
        Assert.Equal(2, _hub.MetaDownloads);                                    // tải meta của hai cặp ĐỦ (để so SavedAt); meta thiếu mp4 không tải
    }

    [Fact]
    public async Task T7_TenMetaKhongKhopNoiDung_KhongDung_HubUnreadable_KhongNhoVaoBoNho()
    {
        PutOnHub(10, wrongNameSha: true);

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoReasons.HubUnreadable, row.Reason);
        Assert.Equal(0, _hub.Mp4Downloads);
        _clock = _clock.AddMinutes(5);
        await _svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], CancellationToken.None);
        Assert.Equal(2, _hub.MetaDownloads);   // meta sai không được nhớ: lần sau tải lại để kiểm
    }

    [Fact]
    public async Task T7_MetaVaMp4DoiTenCungItemId_KhongLanNhau_TaiDungMp4CuaMeta()
    {
        // Hai đời cùng itemId, md5 khác: file mp4 được tải phải là mp4 CÓ TÊN KHỚP md5 trong meta đã chọn.
        var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        PutOnHub(10, Mp4Builder.Build(1500, 1), mtime: t0);
        var newer = PutOnHub(10, Mp4Builder.Build(2500, 2), mtime: t0.AddHours(1));

        var r = await _svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);

        Assert.True(r.Ready, r.Reason);
        Assert.Equal(Mp4Md5Changer.TryAppend(newer, VideoWorld.Shop, 10), r.Content);
        Assert.Equal(1, _hub.Mp4Downloads);
    }

    // ── T8: nhớ meta theo tên + ngân sách lập kế hoạch ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task T8_MetaDaTaiNhoTheoTen_ManifestMoiKhongTaiLai()
    {
        PutOnHub(10);
        await PlanAsync("SKU-1", 10);
        Assert.Equal(1, _hub.MetaDownloads);

        _clock = _clock.AddMinutes(10);   // manifest hết hạn nhớ → tải lại manifest, NHƯNG meta (tên bất biến) vẫn nhớ
        var row = (await _svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], CancellationToken.None))[0];

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(2, _hub.ManifestCalls);
        Assert.Equal(1, _hub.MetaDownloads);
    }

    [Fact]
    public async Task T8_MetaDaNhoNhungMp4BiDonKhoiHub_VanBaoPartial_KhongTinBoNho()
    {
        PutOnHub(10);
        await PlanAsync("SKU-1", 10);
        _hub.Files.Remove(_mp4Names[10]);   // máy khác dọn mp4
        _clock = _clock.AddMinutes(10);

        var row = (await _svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], CancellationToken.None))[0];

        Assert.Equal(VideoReasons.Partial, row.Reason);
    }

    [Fact]
    public async Task T8_KeHoachQuaNganSach_TraPhanDaCo_PhanConLaDangLay_LanSauChiTaiPhanThieu()
    {
        // Không phụ thuộc giờ thật: ngân sách mặc định (100 giây) KHÔNG bao giờ tự hết trong bài; bài tự "hết ngân sách" đúng lúc cả 4 khe tải meta đều đã bị 4 meta treo chiếm
        // (tức 5 meta đầu — trả ngay — chắc chắn đã xong), bất kể máy chạy test chậm cỡ nào.
        var svc = _w.WithHub(_hub, _cache, () => _clock);
        CancellationTokenSource? armed = null;
        svc.ArmBudgetForTest = (cts, _) => armed = cts;
        var inputs = new List<VideoPlanInput>();
        for (var i = 1; i <= 10; i++)
        {
            PutOnHub(200 + i);
            await _w.Ledger($"SKU-{i}", 200 + i);
            inputs.Add(new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(i), $"SKU-{i}", "live"));
        }
        // 5 SP đầu trả meta ngay; 5 SP sau "treo" tới khi bị huỷ (Hub chậm).
        var hungStarted = 0;
        _hub.MetaGate = async (name, ct) =>
        {
            if (!(HubVideoFiles.TryParse(name, out var p) && p.ItemId > 205)) return;
            if (Interlocked.Increment(ref hungStarted) >= VideoService.MetaParallelism) armed!.Cancel();   // mọi khe đều kẹt ở meta treo → hết ngân sách
            await Task.Delay(Timeout.Infinite, ct);
        };

        var first = await svc.PlanAsync(VideoWorld.Shop, inputs, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));   // WaitAsync: lưới an toàn, không phải phép đo giờ

        Assert.Equal(5, first.Count(r => r.Status == VideoPlanRow.Ready));              // phần đã có
        Assert.All(first.Skip(5), r => { Assert.Equal(VideoPlanRow.Skip, r.Status); Assert.Equal(VideoReasons.HubFetching, r.Reason); });

        // Lần sau: Hub trả lời được → chỉ tải phần CHƯA có (5 meta), không tải lại từ đầu.
        _hub.MetaGate = null;
        var before = _hub.MetaDownloads;
        var second = await svc.PlanAsync(VideoWorld.Shop, inputs, CancellationToken.None);

        Assert.All(second, r => Assert.Equal(VideoPlanRow.Ready, r.Status));
        Assert.Equal(5, _hub.MetaDownloads - before);
    }

    [Fact]
    public async Task T8_BoNhoMetaCoTran_KhongPhinhVoHan()
    {
        var svc = _w.WithHub(_hub, _cache, () => _clock);
        svc.MetaCacheLimit = 8;
        var inputs = new List<VideoPlanInput>();
        for (var i = 1; i <= 30; i++)
        {
            PutOnHub(300 + i);
            await _w.Ledger($"S-{i}", 300 + i);
            inputs.Add(new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(i), $"S-{i}", "live"));
        }

        var rows = await svc.PlanAsync(VideoWorld.Shop, inputs, CancellationToken.None);

        Assert.All(rows, r => Assert.Equal(VideoPlanRow.Ready, r.Status));   // vượt trần vẫn trả đúng
        Assert.InRange(svc.MetaCacheCount, 1, 8);                               // và bộ nhớ không phình vô hạn
        Assert.InRange(VideoService.MetaCacheMax, 1000, 100_000);
    }
}
