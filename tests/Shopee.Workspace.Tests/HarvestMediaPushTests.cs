using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Workspace.Infrastructure;
using Shopee.Workspace.Modules.Harvest;
using Shopee.Workspace.Modules.Scrape;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.Tests;

/// <summary>
/// Đẩy ảnh + video lên Hub trong app Harvest (plan 2026-12-01-harvest-day-media-len-hub.md, B2): cấu hình "Tự đẩy khi cào xong" (mặc định BẬT), điều kiện tự đẩy
/// (kết thúc tự nhiên; Dừng / lỗi hạ tầng thì không), chạy nền, không chồng lượt, đóng app, nút + hộp xác nhận trên màn Harvest. Cổng Hub GIẢ, thư mục TẠM —
/// không đụng D:\shopee-images / D:\shopee-videos / %APPDATA% thật, không gọi Hub thật.
/// </summary>
[Collection("Sequential")]
public sealed partial class HarvestMediaPushTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "harvest-push-test-" + Guid.NewGuid().ToString("N"));
    private readonly LocalMediaSettings _cfg;
    private readonly List<string> _logs = [];
    private readonly Services.IDialogService _oldDialogs = Dialogs.Service;

    public HarvestMediaPushTests()
    {
        Directory.CreateDirectory(_dir);
        _cfg = new LocalMediaSettings(Path.Combine(_dir, "images"), Path.Combine(_dir, "videos"));
        Directory.CreateDirectory(_cfg.ImagesDir);
        Directory.CreateDirectory(_cfg.VideosDir);
    }

    public void Dispose()
    {
        Dialogs.Service = _oldDialogs;
        HarvestRuntime.SetCurrentForTest(null);
        WorkspaceAppConfig.Initialize(WorkspaceRole.Harvest);
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ── đồ giả ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class FakePort : IMediaHubPort
    {
        private readonly object _l = new();
        public List<string> Puts { get; } = [];
        public HttpStatusCode PutStatus { get; set; } = HttpStatusCode.OK;
        public TaskCompletionSource? Gate { get; set; }
        /// <summary>(mã ảnh, lần thử thứ mấy của mã đó) → ném (mạng rớt); chạy TRƯỚC khi đếm vào Puts.</summary>
        public Func<string, int, Exception?>? PutThrow { get; set; }
        /// <summary>Gọi mỗi lần PUT (trước khi trả) — để dựng "chuyện xảy ra giữa lúc đang đẩy".</summary>
        public Func<string, Task>? OnPut { get; set; }
        public List<string> Uploads { get; } = [];
        private readonly Dictionary<string, int> _attempts = new(StringComparer.Ordinal);
        public SourceImageStatsResponse Stats { get; set; } = new(500L << 30, 100L << 30, 10, 1L << 30, 15L << 30, 0, 0, 0);

        public async Task<IReadOnlyList<string>> MissingImagesAsync(IReadOnlyList<string> ids, CancellationToken ct)
        {
            if (Gate is not null) await Gate.Task.WaitAsync(ct);
            lock (_l) return [.. ids.Where(i => !Puts.Contains(i))];
        }

        public async Task<(HttpStatusCode Status, SourceImagePutResponse? Body, string? ErrorCode)> PutImageAsync(string id, byte[] image, CancellationToken ct)
        {
            int attempt;
            lock (_l) attempt = _attempts[id] = _attempts.GetValueOrDefault(id) + 1;
            if (OnPut is not null) await OnPut(id);
            if (PutThrow?.Invoke(id, attempt) is { } ex) throw ex;
            lock (_l) Puts.Add(id);
            return PutStatus == HttpStatusCode.OK
                ? (HttpStatusCode.OK, new SourceImagePutResponse(id, false, false, image.Length, "image/jpeg"), null)
                : (PutStatus, null, null);
        }

        public Task<SourceImageStatsResponse> StatsAsync(CancellationToken ct) => Task.FromResult(Stats);
        public Task<IReadOnlyList<FileManifestEntry>> ManifestAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<FileManifestEntry>>([]);
        public Task<FilePutResponse> UploadFileAsync(string name, byte[] data, CancellationToken ct) { lock (_l) Uploads.Add(name); return Task.FromResult(new FilePutResponse(true, 1, null)); }
        public Task<bool> DeleteFileAsync(string name, CancellationToken ct) => Task.FromResult(true);
        public Task<byte[]?> DownloadFileAsync(string name, int maxBytes, CancellationToken ct) => Task.FromResult<byte[]?>(null);
    }

    private sealed class FakeDialogs : Services.IDialogService
    {
        public bool Answer { get; set; } = true;
        public List<string> Asked { get; } = [];
        public int Notified;
        public Task<bool> ConfirmAsync(string text, string caption = "", Services.DialogIcon icon = Services.DialogIcon.Question) { Asked.Add(text); return Task.FromResult(Answer); }
        public Task InfoAsync(string text, string caption = "", Services.DialogIcon icon = Services.DialogIcon.Info) { Interlocked.Increment(ref Notified); return Task.CompletedTask; }
        public void Notify(string text, string caption = "", Services.DialogIcon icon = Services.DialogIcon.Info) => Interlocked.Increment(ref Notified);
    }

    private sealed class FakeHubPort(bool connected) : IHarvestHubPort
    {
        public HubClientConfig Current { get; } = new() { Enabled = true, BaseUrl = "http://hub.test" };
        public string ConfigPath => "";
        public bool Save(HubClientConfig config) => true;
        public bool Reconnect() => Connected;
        public bool Connected { get; set; } = connected;
        public string MachineId => "may-test";
    }

    private HarvestRuntime NewRuntime(FakePort? port, string name = "outbox.db")
    {
        var rt = new HarvestRuntime(Path.Combine(_dir, "harvest", name), () => null, mediaSettings: () => _cfg, mediaPort: () => port,
            mediaRetryDelay: (_, _) => Task.CompletedTask);   // KHÔNG chờ thật 2 + 5 + 10 giây giữa các lần thử lại ảnh
        rt.Log = m => { lock (_logs) _logs.Add(m); };
        // Mặc định KHÔNG chờ thật 60 giây giữa hai lượt tự đẩy (test nào cần đếm thì tự đặt lại): vòng chờ ngoài ý muốn sẽ dừng bằng huỷ thay vì treo test.
        rt.AutoPushDelay = (_, _) => throw new OperationCanceledException();
        return rt;
    }

    /// <summary>Đợi một điều kiện đúng (tối đa 10 giây) — dùng cho trạng thái màn được làm mới nền (CoalescingRefresher).</summary>
    private static async Task Eventually(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "điều kiện không thành đúng trong 10 giây");
            await Task.Delay(20);
        }
    }

    private static string Id(int n) => $"vn-11134207-img{n:0000}";

    /// <summary>Ghi ảnh của một SP như Harvest (manifest CUỐI CÙNG); byte ảnh tuỳ ý (bộ đẩy chỉ kiểm cỡ + md5 theo manifest).</summary>
    private void AddImages(long itemId, params int[] ids)
    {
        var dir = _cfg.ImageDirOf(itemId);
        Directory.CreateDirectory(dir);
        var entries = new List<ImageManifestEntry>();
        for (var i = 0; i < ids.Length; i++)
        {
            var bytes = new byte[64 + ids[i]];
            for (var k = 0; k < bytes.Length; k++) bytes[k] = (byte)(k * 7 + ids[i]);
            var file = $"p{i + 1:00}.jpg";
            File.WriteAllBytes(Path.Combine(dir, file), bytes);
            entries.Add(new ImageManifestEntry("product", i + 1, file, Id(ids[i]), Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant(), bytes.Length, "image/jpeg", 10, 10));
        }
        new ImageManifest(ImageManifest.CurrentVersion, itemId, "2026-12-01T10:00:00.0000000Z", entries, []).Write(dir);
    }

    /// <summary>Ghi cặp video của SP như Harvest (json CUỐI CÙNG); bytes xác định theo itemId.</summary>
    private void AddVideo(long itemId)
    {
        var bytes = new byte[500];
        for (var k = 0; k < bytes.Length; k++) bytes[k] = (byte)(k + itemId);
        File.WriteAllBytes(_cfg.VideoFileOf(itemId), bytes);
        var meta = new VideoMeta(VideoMeta.CurrentVersion, itemId, "2026-12-01T10:00:00Z", "https://x.invalid/v", "vn-1", 15, bytes.Length,
            Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant(), "video/mp4", true, null);
        File.WriteAllText(_cfg.VideoMetaOf(itemId), System.Text.Json.JsonSerializer.Serialize(meta, LocalMediaIo.JsonOptions));
    }

    // ── cấu hình ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AutoPushMedia_MacDinhBat_FileCuThieuKhoaCungBat_TatThiNhoQuaLanMoSau()
    {
        Assert.True(new HarvestSettings().AutoPushMedia);

        var path = Path.Combine(_dir, "harvest-settings.json");
        File.WriteAllText(path, "{ \"WorkbookPath\": \"x.xlsx\", \"MaxAgeDays\": 12, \"Processes\": 3 }");   // file CŨ: chưa có AutoPushMedia
        var store = new HarvestSettingsStore(path);
        Assert.True(store.Current.AutoPushMedia);
        Assert.Equal(12, store.Current.MaxAgeDays);

        var vm = new HarvestViewModel(new ScrapeViewModel(), store, hub: new FakeHubPort(false));
        Assert.True(vm.AutoPushMedia);                      // ô hiện BẬT
        vm.AutoPushMedia = false;                           // người dùng tắt
        Assert.False(new HarvestSettingsStore(path).Current.AutoPushMedia);   // nhớ qua lần mở sau
        Assert.Equal(12, new HarvestSettingsStore(path).Current.MaxAgeDays);  // không mất cấu hình khác
        Assert.False(new HarvestViewModel(new ScrapeViewModel(), new HarvestSettingsStore(path), hub: new FakeHubPort(false)).AutoPushMedia);
    }

    // ── điều kiện tự đẩy ─────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, false, false, true)]    // kết thúc tự nhiên → đẩy
    [InlineData(true, true, false, false)]    // bấm Dừng → KHÔNG
    [InlineData(true, false, true, false)]    // lỗi hạ tầng toàn cục (jobFatal) → KHÔNG
    [InlineData(false, false, false, false)]  // ô tắt → KHÔNG
    public async Task TuDay_ChiKhiKetThucTuNhienVaOBat(bool enabled, bool cancelled, bool jobFatal, bool expectPush)
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1001, 1, 2);
        Assert.Equal(expectPush, HarvestRuntime.ShouldAutoPush(enabled, cancelled, jobFatal));

        var task = new ScrapeViewModel().AfterHarvestRun(rt, enabled, cancelled, jobFatal);   // đúng hàm RunHarvestAsync gọi lúc kết thúc

        Assert.Equal(expectPush, task is not null);
        if (task is not null) await task;
        Assert.Equal(expectPush ? 2 : 0, port.Puts.Count);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    /// <summary>Hàm kết-thúc-lượt THẬT mà <c>RunHarvestAsync</c> gọi trong <c>finally</c> (không so chuỗi mã nguồn): (bấm Dừng, lỗi hạ tầng toàn cục, ô tự đẩy) → tự đẩy hay không.</summary>
    [Theory]
    [InlineData(false, false, true, true)]    // kết thúc tự nhiên, ô bật → đẩy
    [InlineData(true, false, true, false)]    // bấm Dừng → KHÔNG
    [InlineData(false, true, true, false)]    // lỗi hạ tầng toàn cục (đặt ở thân sheet) → KHÔNG
    [InlineData(false, false, false, false)]  // ô tắt → KHÔNG
    public async Task KetThucLuotCao_FinishHarvestRun_QuyetDinhTuDay(bool cancelled, bool fatal, bool enabled, bool expectPush)
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1001, 1);
        var vm = new ScrapeViewModel { HarvestRunFatal = fatal };

        var task = vm.FinishHarvestRun(rt, cancelled, enabled);

        Assert.Equal(expectPush, task is not null);
        if (task is not null) await task;
        Assert.Equal(expectPush ? 1 : 0, port.Puts.Count);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task TuDay_ChayCheDoChuaDay_SPDaDayBiDonKhoiHubKhongTuDayLai()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1001, 1);
        await rt.StartAutoPush(true, false, false)!;
        Assert.Single(port.Puts);

        port.Puts.Clear();   // máy xuất dọn Hub
        await rt.StartAutoPush(true, false, false)!;

        Assert.Empty(port.Puts);   // sổ nhớ SP đã đẩy: tự đẩy KHÔNG đẩy lại
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task TuDay_ChayNen_KhongChanNguoiGoi_KhongChongLuot_KhongBiHuyBoiDungCao()
    {
        var port = new FakePort { Gate = new TaskCompletionSource() };
        var rt = NewRuntime(port);
        AddImages(1001, 1);

        var task = rt.StartAutoPush(true, false, false);
        Assert.NotNull(task);                                 // trả về ngay, lượt đẩy chạy nền
        await Task.Delay(50);
        Assert.False(task!.IsCompleted);
        Assert.True(rt.MediaPusher.IsRunning);
        Assert.Null(rt.StartAutoPush(true, false, false));    // đang tự đẩy: không bật vòng thứ hai
        var manual = await rt.MediaPusher.RunAsync();
        Assert.Equal(MediaPushOutcome.AlreadyRunning, manual.Outcome);   // tay bấm giữa chừng: không chồng

        // "Dừng cào" dọn video nền nhưng không động tới lượt đẩy.
        await rt.Media.StopVideoWorkerAsync(TimeSpan.FromMilliseconds(200));
        Assert.True(rt.MediaPusher.IsRunning);

        port.Gate.SetResult();
        await task;
        Assert.Single(port.Puts);
        Assert.False(rt.MediaPusher.IsRunning);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task TuDay_VideoNenConTai_ChoRoiDayTiep_ToiDa30Phut()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        var t = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var delays = new List<TimeSpan>();
        rt.AutoPushClock = () => t;
        rt.AutoPushDelay = (d, _) =>
        {
            delays.Add(d);
            if (delays.Count > 10) throw new OperationCanceledException();   // lưới an toàn cho test: vòng không giới hạn thì cắt ở đây (assert bên dưới sẽ đỏ)
            t += TimeSpan.FromMinutes(11);
            return Task.CompletedTask;
        };
        rt.PendingVideoItems = () => 1;   // video nền không bao giờ hết

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(3, delays.Count);                                  // 11 → 22 → 33 phút ≥ 30 thì thôi
        Assert.All(delays, d => Assert.Equal(TimeSpan.FromSeconds(60), d));   // chờ 60 giây giữa hai lượt
        Assert.Equal(TimeSpan.FromMinutes(30), HarvestRuntime.AutoPushMaxWait);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task TuDay_DungSomKhiHetVideoNen()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        var pending = new Queue<int>([2, 1, 0]);
        var delays = 0;
        var t = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        rt.AutoPushClock = () => t;
        rt.AutoPushDelay = (_, _) => { if (++delays > 10) throw new OperationCanceledException(); t += TimeSpan.FromMinutes(1); return Task.CompletedTask; };
        rt.PendingVideoItems = () => pending.Count > 0 ? pending.Dequeue() : 5;

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(2, delays);
        Assert.Empty(pending);    // đã hỏi đủ 3 lần rồi dừng, không chạy thừa
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task TuDay_KhongCoVideoNen_ChiMotLuot_KhongCho()
    {
        var rt = NewRuntime(new FakePort());
        var delays = 0;
        var t = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        rt.AutoPushClock = () => t;
        rt.AutoPushDelay = (_, _) => { if (++delays > 10) throw new OperationCanceledException(); t += TimeSpan.FromMinutes(11); return Task.CompletedTask; };
        rt.PendingVideoItems = () => 0;

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(0, delays);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task TuDay_Loi_ChiGhiLogVaDongTrangThai_KhongHopThoai()
    {
        var dialogs = new FakeDialogs();
        Dialogs.Service = dialogs;
        var port = new FakePort { PutStatus = HttpStatusCode.Unauthorized };
        var rt = NewRuntime(port);
        AddImages(1001, 1);

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(MediaPushOutcome.AuthRejected, rt.MediaPusher.LastResult!.Outcome);
        Assert.Contains(_logs, l => l.Contains("token"));
        Assert.Contains("token", HarvestViewModel.PushNoteOf(rt.MediaPusher.LastResult, rt.MediaPusher.Progress));   // dòng trạng thái trên màn
        Assert.Empty(dialogs.Asked);
        Assert.Equal(0, dialogs.Notified);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task TuDay_ChuaNoiHub_BoQuaCoLog_KhongNem()
    {
        var rt = NewRuntime(null);
        AddImages(1001, 1);

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(MediaPushOutcome.NotConnected, rt.MediaPusher.LastResult!.Outcome);
        Assert.Contains(_logs, l => l.Contains("chưa nối Hub"));
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task DongApp_HuyLuotDay_ChoToiDa2Giay_KhongTreo()
    {
        var port = new FakePort { Gate = new TaskCompletionSource() };   // Hub "treo": chỉ huỷ mới thoát
        var rt = NewRuntime(port);
        AddImages(1001, 1, 2, 3);
        var auto = rt.StartAutoPush(true, false, false)!;
        while (!rt.MediaPusher.IsRunning) await Task.Delay(5);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"đóng mất {sw.Elapsed}");
        Assert.False(rt.MediaPusher.IsRunning);                       // lượt đẩy đã dừng
        await auto;
        Assert.Equal(MediaPushOutcome.Cancelled, rt.MediaPusher.LastResult!.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(2), HarvestRuntime.MediaPushShutdownWait);
    }

    // ── Vòng sửa 1: T1 (số video chờ lấy TRƯỚC khi quét), T2 (nợ lượt + rớt mạng), T5 (Dừng đẩy / bỏ tick) ─────────────────────────────

    [Fact]
    public async Task T1_VideoNenXongTrongLucDay_VanChayThemMotLuotCuoi()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        var pending = 1;
        rt.PendingVideoItems = () => pending;
        var guard = 0;
        rt.AutoPushDelay = (_, _) => ++guard > 6 ? throw new OperationCanceledException() : Task.CompletedTask;
        port.OnPut = _ =>
        {
            if (pending == 1) { AddVideo(1); pending = 0; }   // video nền tải xong NGAY trong lúc đang đẩy ảnh: lượt đang chạy đã quét xong nên chưa thấy nó
            return Task.CompletedTask;
        };

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(2, port.Uploads.Count);                                  // lượt cuối bắt được video (mp4 + meta)
        Assert.Equal(0, (await rt.MediaPusher.PreviewAsync()).Items);          // không còn gì chưa đẩy
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task T1_BaMuoiPhutTinhTuLucLuotDauXong_LuotDauQua30PhutVanChoDayTiep()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        var t = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        rt.AutoPushClock = () => t;
        rt.PendingVideoItems = () => 5;   // video nền không bao giờ hết
        var delays = 0;
        rt.AutoPushDelay = (_, _) => { if (++delays >= 2) throw new OperationCanceledException(); return Task.CompletedTask; };
        port.OnPut = _ => { t += TimeSpan.FromHours(3); return Task.CompletedTask; };   // lượt đầu chạy 3 giờ

        await rt.StartAutoPush(true, false, false)!;

        Assert.True(delays >= 1, "bản cũ tính 30 phút từ lúc BẮT ĐẦU lượt đầu nên không chờ lượt kế");
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task T2_LuotCaoThuHaiXongTrongLucDangTuDay_GhiNo_ChayBuKhiRanh_KhongVut()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        rt.PendingVideoItems = () => 0;
        Task? second = null;
        var did = false;
        port.OnPut = _ =>
        {
            if (!did) { did = true; AddImages(2, 2); second = rt.StartAutoPush(true, false, false); }
            return Task.CompletedTask;
        };

        await rt.StartAutoPush(true, false, false)!;

        Assert.Null(second);                                                      // vòng đang chạy: chỉ ghi nợ, không mở vòng thứ hai
        Assert.Equal([Id(1), Id(2)], port.Puts.OrderBy(x => x));                  // SP của lượt cào thứ hai được đẩy bù
        Assert.Equal(0, (await rt.MediaPusher.PreviewAsync()).Items);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task T2_LuotCaoKetThucKhiDangBamTay_TuDayChoTayXongRoiChay()
    {
        var gate = new TaskCompletionSource();
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        rt.PendingVideoItems = () => 0;
        var held = false;
        port.OnPut = async _ => { if (!held) { held = true; await gate.Task; } };   // lượt TAY đứng ở ảnh đầu tiên

        var manual = rt.MediaPusher.RunAsync();
        while (!held) await Task.Delay(5);
        AddImages(2, 2);                                                           // lượt cào thứ hai vừa lưu thêm SP trong lúc tay đang đẩy
        var auto = rt.StartAutoPush(true, false, false)!;
        await Task.Delay(100);
        Assert.False(auto.IsCompleted);                                            // tự đẩy ĐỢI (không bỏ cuộc vì AlreadyRunning)
        gate.SetResult();
        await manual;
        await auto.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal([Id(1), Id(2)], port.Puts.OrderBy(x => x));
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task T2_RotMang_TuThuLaiSau5Phut_ThanhCongThiXong()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1, 2, 3, 4, 5, 6);
        var delays = new List<TimeSpan>();
        rt.AutoPushDelay = (d, _) => { delays.Add(d); if (delays.Count > 50) throw new OperationCanceledException(); return Task.CompletedTask; };   // (lưới an toàn: vòng không dừng thì cắt ở đây, assert bên dưới sẽ đỏ thay vì treo)
        rt.PendingVideoItems = () => 0;
        port.PutThrow = (_, _) => delays.Count < 2 ? new HttpRequestException("rớt") : null;   // mạng rớt qua hai lần chờ, rồi về

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal([TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5)], delays);
        Assert.Equal(6, port.Puts.Distinct().Count());
        Assert.Equal(MediaPushOutcome.Completed, rt.MediaPusher.LastResult!.Outcome);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task T2_RotMangMai_TuThuLaiToiDa6Lan_RoiDungVaGhiLog()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1, 2, 3, 4, 5, 6);
        var delays = 0;
        rt.AutoPushDelay = (_, _) => { if (++delays > 50) throw new OperationCanceledException(); return Task.CompletedTask; };   // (lưới an toàn: vòng không dừng thì cắt ở đây, assert bên dưới sẽ đỏ thay vì treo)
        rt.PendingVideoItems = () => 0;
        port.PutThrow = (_, _) => new HttpRequestException("rớt");

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(HarvestRuntime.AutoPushNetRetries, delays);
        Assert.Equal(6, HarvestRuntime.AutoPushNetRetries);
        Assert.Equal(MediaPushOutcome.ConnectionLost, rt.MediaPusher.LastResult!.Outcome);
        Assert.Contains(_logs, l => l.Contains("đã tự thử lại 6 lần"));
        Assert.False(rt.AutoPushActive);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InsufficientStorage)]
    public async Task T2_401_403_507_KhongTuThuLai(HttpStatusCode code)
    {
        var port = new FakePort { PutStatus = code };
        var rt = NewRuntime(port);
        AddImages(1, 1, 2);
        var delays = 0;
        rt.AutoPushDelay = (_, _) => { if (++delays > 50) throw new OperationCanceledException(); return Task.CompletedTask; };   // (lưới an toàn)
        rt.PendingVideoItems = () => 0;

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(0, delays);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task T5_DungDay_DungCaVongTuDayDangCho_NutSangLucCho_XoaLuotNo()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        var vm = NewVm(rt);
        AddImages(1, 1);
        rt.PendingVideoItems = () => 3;                                                   // còn video nền: vòng sẽ chờ 60 giây
        var waiting = new TaskCompletionSource();
        rt.AutoPushDelay = (_, ct) => { waiting.TrySetResult(); return Task.Delay(Timeout.Infinite, ct); };

        var auto = rt.StartAutoPush(true, false, false)!;
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(rt.MediaPusher.IsRunning);                                           // bộ đẩy rảnh: đang CHỜ giữa hai lượt
        Assert.True(rt.AutoPushActive);
        await Eventually(() => { vm.ApplyPush(rt.MediaPusher.Progress, rt.MediaPusher.LastResult, rt.AutoPushActive); return vm.IsPushActive; });
        Assert.True(vm.StopPushCommand.CanExecute(null));                                  // nút Dừng đẩy sáng lúc chờ
        Assert.True(vm.PushMediaCommand.CanExecute(null));                                 // V6b: vòng chỉ đang CHỜ → nút "Đẩy media lên Hub" vẫn bấm được

        Assert.Null(rt.StartAutoPush(true, false, false));                                // lượt cào kết thúc thêm trong lúc chờ → ghi nợ
        vm.StopPushCommand.Execute(null);                                                 // Dừng đẩy: dừng vòng + xoá nợ

        await auto.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(rt.AutoPushActive);
        await Eventually(() => { vm.ApplyPush(rt.MediaPusher.Progress, rt.MediaPusher.LastResult, rt.AutoPushActive); return !vm.IsPushActive; });   // (làm mới màn chạy nền: chờ nó lắng)
        Assert.False(vm.StopPushCommand.CanExecute(null));
        Assert.Single(port.Puts);                                                          // lượt nợ KHÔNG chạy sau khi Dừng
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task T5_DungDay_KhiDangDayAnh_DungCaLuotLanVong()
    {
        var port = new FakePort { Gate = new TaskCompletionSource() };
        var rt = NewRuntime(port);
        AddImages(1, 1);
        rt.PendingVideoItems = () => 3;
        var auto = rt.StartAutoPush(true, false, false)!;
        while (!rt.MediaPusher.IsRunning) await Task.Delay(5);
        _ = rt.StartAutoPush(true, false, false);                                              // ghi nợ

        rt.StopPush();

        await auto.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(MediaPushOutcome.Cancelled, rt.MediaPusher.LastResult!.Outcome);
        Assert.False(rt.AutoPushActive);
        Assert.Empty(port.Puts);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task T5_BoTickGiuaChung_KhongChayThemLuotNao_LuotDangChayDeXong()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1, 2);
        var enabled = true;
        rt.AutoPushStillEnabled = () => enabled;
        rt.PendingVideoItems = () => 3;                                                    // đáng lẽ còn lượt kế sau 60 giây
        var passes = 0;
        port.OnPut = _ => { if (passes++ == 0) enabled = false; return Task.CompletedTask; };   // người dùng bỏ tick NGAY giữa lượt đầu
        var guard = 0;   // lưới an toàn: nếu vòng không dừng khi bỏ tick thì cắt ở đây (assert bên dưới sẽ đỏ) thay vì treo test
        rt.AutoPushDelay = (_, _) => { if (++guard > 6) throw new OperationCanceledException(); AddImages(9, 9); return Task.CompletedTask; };           // lúc chờ có SP mới — lượt kế mà chạy thì sẽ đẩy nó

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal([Id(1), Id(2)], port.Puts.OrderBy(x => x));                           // lượt đang chạy ĐỂ XONG (cả hai ảnh)
        Assert.DoesNotContain(Id(9), port.Puts);                                           // và không chạy thêm lượt nào
        Assert.False(rt.AutoPushActive);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task T5_BoTickRoiMoiCaoXongNo_KhongChayBu()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        var enabled = true;
        rt.AutoPushStillEnabled = () => enabled;
        rt.PendingVideoItems = () => 0;
        port.OnPut = putId =>
        {
            AddImages(2, 2);
            _ = rt.StartAutoPush(true, false, false);   // lượt cào thứ hai xong → ghi nợ
            enabled = false;                          // rồi người dùng bỏ tick
            return Task.CompletedTask;
        };

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal([Id(1)], port.Puts);
        Assert.False(rt.AutoPushActive);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    // ── màn Harvest ──────────────────────────────────────────────────────────────────────────────────────────────────

    private HarvestViewModel NewVm(HarvestRuntime rt, bool connected = true, string? workbook = null)
    {
        HarvestRuntime.SetCurrentForTest(rt);
        var settings = new HarvestSettingsStore(Path.Combine(_dir, "harvest-settings.json"));
        if (workbook is not null) settings.Current.WorkbookPath = workbook;
        return new HarvestViewModel(new ScrapeViewModel(), settings, hub: new FakeHubPort(connected));
    }

    [Fact]
    public async Task Nut_ChuaNoiHub_BaoRo_KhongNem_KhongHoiXacNhan()
    {
        var dialogs = new FakeDialogs();
        Dialogs.Service = dialogs;
        var port = new FakePort();
        var vm = NewVm(NewRuntime(port), connected: false);
        AddImages(1001, 1);

        await vm.PushMediaCommand.ExecuteAsync(null);

        Assert.Contains("Chưa nối Hub", vm.PushNote);
        Assert.Empty(dialogs.Asked);
        Assert.Empty(port.Puts);
    }

    [Fact]
    public async Task Nut_XacNhanGhiSoLieu_DongY_Day_RoiKhongConSPChuaDay()
    {
        var dialogs = new FakeDialogs();
        Dialogs.Service = dialogs;
        var port = new FakePort { Stats = new SourceImageStatsResponse(500L << 30, 40L << 30, 10, 2L << 30, 15L << 30, 0, 0, 0) };
        var rt = NewRuntime(port);
        var vm = NewVm(rt);
        AddImages(1001, 1, 2);
        AddImages(1002, 3);

        await vm.PushMediaCommand.ExecuteAsync(null);

        var q = Assert.Single(dialogs.Asked);
        Assert.Contains("SP chưa đẩy: 2", q);
        Assert.Contains("chưa trừ phần Hub đã có", q);        // dung lượng ước tính chưa trừ phần Hub có
        Assert.Contains("40,0 GB", q);                         // Hub còn trống
        Assert.Contains("2,0 GB / 15,0 GB", q);                // kho ảnh
        Assert.DoesNotContain("⚠", q);                         // ước tính nhỏ: không cảnh báo
        Assert.Equal(3, port.Puts.Count);
        Assert.Contains("xong", vm.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("40,0 GB", vm.HubSpaceLine);

        // Bấm lần nữa: không còn gì chưa đẩy → báo, không hỏi lại.
        dialogs.Asked.Clear();
        await vm.PushMediaCommand.ExecuteAsync(null);
        Assert.Empty(dialogs.Asked);
        Assert.Contains("Không có SP nào chưa đẩy", vm.PushNote);
    }

    [Fact]
    // Vòng 3 (M6): CHỈ khi lỗi quét mà KHÔNG còn gì để đẩy (ở đây mọi SP đã nằm trong sổ, thư mục ảnh biến mất) thì nút chỉ báo lỗi, không có gì để xác nhận. Còn phần đẩy được (thư mục kia vẫn quét được) thì hộp xác nhận
    // nêu rõ phần lỗi và vẫn cho đẩy phần còn lại — xem M6_Nut_* trong HarvestMediaPushVong3Tests.
    public async Task T4_Nut_ThuMucAnhBienMat_KhongConGiDeDay_BaoLoiKemTenThuMuc_KhongHoiXacNhan()
    {
        var dialogs = new FakeDialogs();
        Dialogs.Service = dialogs;
        var port = new FakePort();
        var rt = NewRuntime(port);
        var vm = NewVm(rt);
        AddImages(1001, 1);
        await rt.MediaPusher.RunAsync();                       // sổ đẩy đã có dữ liệu
        Directory.Delete(_cfg.ImagesDir, recursive: true);     // ổ D chưa gắn
        port.Puts.Clear();

        await vm.PushMediaCommand.ExecuteAsync(null);

        Assert.Contains(_cfg.ImagesDir, vm.PushNote);
        Assert.Contains(_cfg.ImagesDir, vm.Status);
        Assert.Empty(dialogs.Asked);                           // không hỏi xác nhận trên số liệu sai
        Assert.Empty(port.Puts);
    }

    [Fact]
    public async Task Nut_TraLoiKhong_KhongDayGi()
    {
        var dialogs = new FakeDialogs { Answer = false };
        Dialogs.Service = dialogs;
        var port = new FakePort();
        var vm = NewVm(NewRuntime(port));
        AddImages(1001, 1);

        await vm.PushMediaCommand.ExecuteAsync(null);

        Assert.Single(dialogs.Asked);
        Assert.Empty(port.Puts);
    }

    [Fact]
    public async Task Nut_BamDuocCaKhiDangCao_VaChayNenKhongChanGiaoDien()
    {
        var dialogs = new FakeDialogs();
        Dialogs.Service = dialogs;
        var port = new FakePort();
        var vm = NewVm(NewRuntime(port));
        AddImages(1001, 1);
        typeof(ScrapeViewModel).GetProperty("IsBusy", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(vm.Scrape, true);   // đang cào
        Assert.True(vm.Scrape.IsBusy);

        Assert.True(vm.PushMediaCommand.CanExecute(null));
        await vm.PushMediaCommand.ExecuteAsync(null);

        Assert.Single(port.Puts);
    }

    [Fact]
    public async Task Nut_ChiSheetDaTick_KiemLaiCaSPDaDay()
    {
        var dialogs = new FakeDialogs();
        Dialogs.Service = dialogs;
        WorkspaceAppConfig.Initialize(WorkspaceRole.Harvest);
        var file = Path.Combine(_dir, "links.xlsx");
        using (var wb = new ClosedXML.Excel.XLWorkbook())
        {
            var a = wb.Worksheets.Add("Shop A");
            a.Cell(1, 1).Value = "Link"; a.Cell(2, 1).Value = "https://shopee.vn/a-i.77.1001"; a.Cell(3, 1).Value = "https://shopee.vn/b-i.77.1002";
            var b = wb.Worksheets.Add("Shop B");
            b.Cell(1, 1).Value = "Link"; b.Cell(2, 1).Value = "https://shopee.vn/c-i.77.1003";
            wb.SaveAs(file);
        }
        var port = new FakePort();
        var rt = NewRuntime(port);
        var vm = NewVm(rt, workbook: file);
        await vm.RefreshCommand.ExecuteAsync(null);
        AddImages(1001, 1);
        AddImages(1002, 2);
        AddImages(1003, 3);
        vm.Sheets[1].IsChecked = false;       // chỉ Shop A
        vm.PushOnlyChecked = true;

        var opts = vm.BuildPushOptions()!;
        Assert.Equal(new long[] { 1001, 1002 }, opts.ItemIds!.OrderBy(x => x));
        Assert.Equal(MediaPushMode.ChuaDay, opts.Mode);

        await vm.PushMediaCommand.ExecuteAsync(null);
        Assert.Equal([Id(1), Id(2)], port.Puts.OrderBy(x => x));         // SP của Shop B không bị đụng
        Assert.Contains("Chỉ SP của các sheet đã tick", dialogs.Asked[0]);

        // "Kiểm lại cả SP đã đẩy": bỏ qua sổ → vẫn hỏi lại Hub dù SP đã đẩy (Hub báo thiếu vì fake chỉ nhớ lượt này).
        vm.PushRecheckAll = true;
        Assert.Equal(MediaPushMode.KiemLaiTatCa, vm.BuildPushOptions()!.Mode);
        vm.PushOnlyChecked = false;
        dialogs.Asked.Clear();
        await vm.PushMediaCommand.ExecuteAsync(null);
        Assert.Contains("Kiểm lại cả SP đã đẩy", dialogs.Asked[0]);
        Assert.Contains("SP kiểm lại", dialogs.Asked[0]);
        WorkspaceAppConfig.Initialize(WorkspaceRole.Harvest);
    }

    [Fact]
    public void Nut_LocSheetDaTickKhongCoSP_TraNull()
    {
        var vm = NewVm(NewRuntime(new FakePort()));
        vm.PushOnlyChecked = true;
        Assert.Null(vm.BuildPushOptions());   // chưa đọc file / không SP: không đẩy "tất cả" nhầm
    }

    [Fact]
    public async Task Nut_DungDay_HuyLuotDangChay()
    {
        var port = new FakePort { Gate = new TaskCompletionSource() };
        var rt = NewRuntime(port);
        var vm = NewVm(rt);
        AddImages(1001, 1);
        var run = rt.MediaPusher.RunAsync();
        while (!rt.MediaPusher.IsRunning) await Task.Delay(5);
        vm.ApplyPush(rt.MediaPusher.Progress, null);
        Assert.True(vm.IsPushing);
        Assert.False(vm.PushMediaCommand.CanExecute(null));   // đang đẩy: không bấm chồng
        Assert.True(vm.StopPushCommand.CanExecute(null));

        vm.StopPushCommand.Execute(null);

        Assert.Equal(MediaPushOutcome.Cancelled, (await run).Outcome);
    }

    [Fact]
    public void XacNhan_CanhBaoKhiUocTinhVuotChoTrong_VaKhiKhoAnhKhongDu_VaKhiVideoKhongDuocDay()
    {
        var p = new MediaPushPreview(100, 90, 40, ImageBytes: 20L << 30, VideoBytes: 5L << 30);
        var small = new SourceImageStatsResponse(500L << 30, 8L << 30, 100, 10L << 30, 15L << 30, 0, 0, 0);

        var text = HarvestViewModel.BuildConfirmText(p, small, new MediaPushOptions());

        Assert.Contains("SP chưa đẩy: 100", text);
        Assert.Contains("25,0 GB", text);
        Assert.Contains("vượt chỗ trống của Hub", text);          // 25 > 8
        Assert.Contains("vượt chỗ còn lại của kho ảnh gốc", text); // 20 > 15 - 10
        Assert.Contains("video sẽ KHÔNG được đẩy", text);          // 8 < 10 GB

        var plenty = HarvestViewModel.BuildConfirmText(p, new SourceImageStatsResponse(900L << 30, 600L << 30, 100, 0, 100L << 30, 0, 0, 0), new MediaPushOptions());
        Assert.DoesNotContain("⚠", plenty);

        var unknown = HarvestViewModel.BuildConfirmText(p, null, new MediaPushOptions());
        Assert.Contains("không đọc được dung lượng", unknown);
    }

    [Fact]
    public void DongHubSpace_HienTrongVaKhoAnh_KhongDoDuoc()
    {
        Assert.Equal("", HarvestViewModel.HubSpaceText(null));
        Assert.Equal("Hub trống 60,0 GB · kho ảnh 2,9 GB / 15,0 GB",
            HarvestViewModel.HubSpaceText(new SourceImageStatsResponse(500L << 30, 60L << 30, 1, (long)(2.9 * (1L << 30)), 15L << 30, 0, 0, 0)));
        Assert.Contains("không đo được", HarvestViewModel.HubSpaceText(new SourceImageStatsResponse(0, -1, 0, 0, 15L << 30, 0, 0, 0)));
    }

    [Fact]
    public void ManHarvest_CoNutDayMedia_DungDay_OTuDay_DongTienDo()
    {
        var xaml = File.ReadAllText(SourceFile("app", "Harvest", "Shopee.Workspace", "Modules", "Harvest", "HarvestView.xaml"));
        foreach (var binding in new[] { "{Binding PushMediaCommand}", "{Binding StopPushCommand}", "{Binding AutoPushMedia}", "{Binding PushOnlyChecked}",
                     "{Binding PushRecheckAll}", "{Binding PushLine}", "{Binding PushNote}", "{Binding HubSpaceLine}" })
            Assert.Contains(binding, xaml);
        Assert.Contains("Đẩy media lên Hub", xaml);
        Assert.Contains("Tự đẩy khi cào xong", xaml);
    }

    [Fact]
    public void ManHarvest_DungDuocGiaoDienThat_NutDayMediaGanDungLenhVaOTuDayBat()
    {
        var port = new FakePort();
        OnSta(() =>
        {
            WorkspaceAppConfig.Initialize(WorkspaceRole.Harvest);
            var vm = NewVm(NewRuntime(port));
            var view = new HarvestView { DataContext = vm };
            view.Measure(new System.Windows.Size(1300, 900));
            view.Arrange(new System.Windows.Rect(0, 0, 1300, 900));
            view.UpdateLayout();

            var all = Descendants(view).ToList();
            var push = all.OfType<System.Windows.Controls.Button>().Single(b => ReferenceEquals(b.Command, vm.PushMediaCommand));
            Assert.Contains("Đẩy media lên Hub", Texts(push));
            Assert.Single(all.OfType<System.Windows.Controls.Button>(), b => ReferenceEquals(b.Command, vm.StopPushCommand));
            var auto = all.OfType<System.Windows.Controls.CheckBox>().Single(c => Equals(c.Content, "Tự đẩy khi cào xong"));
            Assert.True(auto.IsChecked);                                  // mặc định BẬT hiện trên màn
            Assert.Contains(all.OfType<System.Windows.Controls.CheckBox>(), c => Equals(c.Content, "Chỉ SP của các sheet đã tick"));
            Assert.Contains(all.OfType<System.Windows.Controls.CheckBox>(), c => ((string)c.Content).StartsWith("Kiểm lại cả SP đã đẩy"));

            // gõ vào ô: nhớ lại cấu hình
            auto.IsChecked = false;
            Assert.False(vm.AutoPushMedia);
        });
    }

    private static string Texts(System.Windows.DependencyObject root) =>
        string.Join("|", Descendants(root).OfType<System.Windows.Controls.TextBlock>().Select(t => t.Text));

    private static IEnumerable<System.Windows.DependencyObject> Descendants(System.Windows.DependencyObject root)
    {
        var stack = new Stack<System.Windows.DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            yield return cur;
            for (var i = System.Windows.Media.VisualTreeHelper.GetChildrenCount(cur) - 1; i >= 0; i--) stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(cur, i));
        }
    }

    private static readonly object AppGate = new();

    private static void OnSta(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                lock (AppGate)
                {
                    if (System.Windows.Application.Current is null)
                    {
                        try { new App().InitializeComponent(); }
                        catch (InvalidOperationException) { /* lớp test khác vừa tạo App */ }
                    }
                }
                body();
            }
            catch (Exception ex) { error = ex; }
            finally { WorkspaceAppConfig.Initialize(WorkspaceRole.Harvest); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new AggregateException(error);
    }

    private static string SourceFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(Path.Combine(parts));
    }
}
