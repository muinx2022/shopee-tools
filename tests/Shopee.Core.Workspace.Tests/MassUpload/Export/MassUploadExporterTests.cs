using System.Net;
using System.Net.Http;
using System.Text.Json;
using ClosedXML.Excel;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.MassUpload.Images;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.Tests.MassUpload.Images;
using static Shopee.Core.Tests.MassUpload.MassUploadTestData;

namespace Shopee.Core.Tests.MassUpload.Export;

/// <summary>GĐ8: lượt "Xuất xlsx" (<see cref="MassUploadExporter"/>) với Hub / CDN / URL công khai GIẢ (<see cref="FakeMediaWorld"/>),
/// worker + sổ ảnh thật: chia SP theo mẫu đúng ngành, SP chưa cào không xuất, huỷ giữa chừng không để lại file dở mà ảnh vẫn ghi theo
/// lượt để xoá, worker dừng thì lượt dừng, cấu hình sai thì chưa làm gì.</summary>
public sealed class MassUploadExporterTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 17, 0, 0, 0, TimeSpan.Zero);

    // Ngành cấp 1 của fixture: 100009 (2 SP), 100011, 100637.
    private const string Vong2Tang = "pdp-2tang-8model.json";            // 100009
    private const string VongMotaAnh = "pdp-motaanh-brand-voucher.json";  // 100009
    private const string AoKhongBienThe = "pdp-khong-bien-the.json";     // 100011
    private const string Na4Model = "pdp-1tang-4model-1anh.json";         // 100637

    private readonly string _dir = NewTempDir();
    private readonly ManualClock _clock = new(T0);
    private readonly FakeMediaWorld _world = new();
    private readonly HubClient _hub;
    private readonly HttpClient _fetchHttp;
    private readonly UploadStore _store;
    private readonly ImagePrepWorker _worker;
    private readonly Dictionary<long, HarvestedItemData> _hubData = [];
    private readonly List<ExportSourceRow> _rows = [];
    private readonly List<ExportProgress> _progress = [];
    private int _fetchCalls;
    private Func<Exception?>? _fetchThrow;
    private Func<string, IReadOnlyList<string>, CancellationToken, Task<HubImageLinks>>? _hubLinks;
    private readonly List<(string Shop, IReadOnlyList<string> Ids)> _hubLinkCalls = [];

    public MassUploadExporterTests()
    {
        _world.Clock = () => _clock.Now;
        _hub = _world.HubClient();
        _fetchHttp = _world.FetchClient();
        _store = new UploadStore(Path.Combine(_dir, "upload.db"), () => _clock.Now);
        _worker = new ImagePrepWorker(_store, () => _hub, _fetchHttp,
            new ImagePrepWorkerOptions { Interval = TimeSpan.FromMilliseconds(20), MaxParallel = 2, MaxAttempts = 2 }, clock: () => _clock.Now);
        File.WriteAllBytes(SizePath, ImageTestData.Jpeg);
    }

    // xUnit 2.5.3 KHÔNG gọi IAsyncDisposable.DisposeAsync của lớp test (chỉ IAsyncLifetime): trước đây worker ảnh do Exporter().RunAsync khởi động không bao giờ dừng sau mỗi bài —
    // vòng nền quét sổ 20 ms một lần trên thư mục đã xoá, chiếm luồng thread pool và làm cả bộ test treo / chập chờn (plan 2026-12-01-harvest-day-media-len-hub.md, mục 9 M8).
    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _worker.StopAsync();
        _hub.Dispose();
        _fetchHttp.Dispose();
        HarvestTestData.TryDelete(_dir);
    }

    private string SizePath => Path.Combine(_dir, "size.jpg");
    private string OutDir => Path.Combine(_dir, "ra");

    /// <summary>Thêm một dòng nguồn (dòng Excel = 2 + thứ tự) từ fixture; <paramref name="harvested"/> = Hub có dữ liệu. Mọi ảnh của
    /// SP có trên CDN giả.</summary>
    private long AddSource(string fixture, bool harvested = true, string? title = null, string[]? images = null, string? sku = null,
        bool outOfStock = false)
    {
        var json = HarvestTestData.Fixture(fixture);
        if (title is not null || images is not null || outOfStock)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            var data = node["data"] ?? node;
            if (outOfStock)
                foreach (var m in data["item"]!["models"]!.AsArray()) m!["has_stock"] = false;
            if (title is not null) data["item"]!["title"] = title;
            if (images is not null) data["product_images"]!["images"] = new System.Text.Json.Nodes.JsonArray(
                images.Select(i => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(i)).ToArray());
            json = node.ToJsonString();
        }
        var listing = ShopeeListingReader.Read(json);
        // GĐ10: SKU sản phẩm = SKU B##### của file nguồn (không phải itemId).
        var row = new ExportSourceRow(2 + _rows.Count, $"https://shopee.vn/sp-i.{listing.ShopId}.{listing.ItemId}", listing.ItemId,
            sku ?? "B" + (10001 + _rows.Count).ToString(System.Globalization.CultureInfo.InvariantCulture));
        _rows.Add(row);
        if (harvested)
            _hubData[listing.ItemId] = new HarvestedItemData(listing.ItemId, listing.ShopId, T0, JsonDocument.Parse(json).RootElement.Clone());
        foreach (var img in listing.Images.Concat(listing.Tiers.SelectMany(t => t.Images)).Where(i => !string.IsNullOrEmpty(i)))
            _world.Cdn[img!] = ImageTestData.Jpeg;
        return listing.ItemId;
    }

    /// <summary>SKU (file nguồn) của SP đã thêm bằng <see cref="AddSource"/>.</summary>
    private string SkuOf(long itemId) => _rows.First(r => r.ItemId == itemId).Sku;

    private MassUploadExportOptions _options = new()
    {
        ImagePollInterval = TimeSpan.FromMilliseconds(20),
        HubLinksRetryDelays = [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20)],
    };

    // GĐ8d: tình trạng cột sửa của nguồn giả (null = nguồn không đọc cột sửa). realSource = đọc file Excel thật bằng ExportSourceReader.
    private ExportEditSheet? _editSheet;
    private bool _realSource;

    private MassUploadExporter Exporter() => new(_store, _worker,
        (ids, _) =>
        {
            Interlocked.Increment(ref _fetchCalls);
            if (_fetchThrow?.Invoke() is { } fx) throw fx;
            return Task.FromResult<IReadOnlyList<HarvestedItemData>>(ids.Where(_hubData.ContainsKey).Select(i => _hubData[i]).ToList());
        },
        _realSource ? null
            : (_, _, _, _, _) => Task.FromResult(new ExportSource(_rows.ToList(), [new ExportSourceLink(99, "https://shopee.vn/shop-abc")], 1, _rows.Count + 2,
                Edit: _editSheet)),
        () => _clock.Now, _options, hubLinks: _hubLinks is null ? null : (shop, ids, ct) =>
        {
            lock (_hubLinkCalls) _hubLinkCalls.Add((shop, ids));
            return _hubLinks(shop, ids, ct);
        }, shopeeExisting: _shopee is null ? null : (shop, skus, ct) =>
        {
            _shopeeCalls.Add((shop, skus));
            return _shopee(shop, skus, ct);
        });

    // GĐ10: Hub giả cho chống trùng (by-sku). null = exporter không chống trùng (như chỗ gọi cũ).
    private Func<long, IReadOnlyList<string>, CancellationToken, Task<SellerShopBySkuResponse>>? _shopee;
    private readonly List<(long Shop, IReadOnlyList<string> Skus)> _shopeeCalls = [];

    /// <summary>Hub giả: shop đã đồng bộ, đang có các SP (SKU, itemId mới, trạng thái) — chỉ trả SP có SKU được hỏi.</summary>
    private void ShopeeHas(params (string Sku, long Id, string Status)[] products) => ShopeeHasAt(T0, products);

    /// <summary>Như <see cref="ShopeeHas"/>, lần đồng bộ cuối = <paramref name="lastSync"/>; trạng thái "gone" = SP đã mất khỏi các tab đã
    /// quét. So SKU trim + không phân biệt hoa thường như Hub thật.</summary>
    private void ShopeeHasAt(DateTimeOffset lastSync, params (string Sku, long Id, string Status)[] products) => _shopee = (_, skus, _) =>
        Task.FromResult(new SellerShopBySkuResponse(true, lastSync, products
            .Where(p => skus.Any(k => string.Equals(k.Trim(), p.Sku.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Select(p => new SellerShopProduct(p.Id, "SP", p.Sku, p.Status == "gone" ? "live" : p.Status, 1, 2, 3, null, null, T0,
                p.Status == "gone" ? T0 : null)).ToList()));

    private const string HubBase = "https://api.example.com/api/v/";

    /// <summary>Hub giả có sẵn ảnh gốc của mọi id, trừ <paramref name="missing"/>.</summary>
    private void HubHas(params string[] missing) => _hubLinks = (_, ids, _) => Task.FromResult(new HubImageLinks(
        ids.Where(i => !missing.Contains(i)).ToDictionary(i => i, i => HubBase + "tok-" + i + ".jpg"),
        ids.Where(missing.Contains).ToList()));

    private int CdnCalls => _world.FetchRequests.Count(r => r.RequestUri!.Host == "down-vn.img.susercontent.com");

    private MassUploadExportRequest Request(params string[] templates) => new("lot-1", "seller-1", "Shop Một", @"C:\nguon.xlsx", "Sheet1", 2, 0,
        templates.Select(TemplatePath).ToList(), SizePath, new SellerDefaults(), OutDir);

    private Task<MassUploadExportResult> Run(MassUploadExportRequest req, CancellationToken ct = default, Action<ExportProgress>? onProgress = null) =>
        Exporter().RunAsync(req, new SyncProgress(p => { lock (_progress) _progress.Add(p); onProgress?.Invoke(p); }), ct);

    /// <summary>Các SKU cha (cột <c>ps_sku_parent_short</c>) có trong file xuất.</summary>
    private static HashSet<string> Skus(string xlsx)
    {
        var schema = TemplateSchema.Load(xlsx);
        Assert.True(schema.TryGetColumn(MassUploadMapper.ColParentSku, out var col));
        return ReadSheet(xlsx, TemplateSchema.MainSheetName).Where(r => r.Key >= TemplateSchema.DataStartRow)
            .Select(r => r.Value.TryGetValue(col.Letter, out var c) ? c.Value : "").ToHashSet();
    }

    private sealed class SyncProgress(Action<ExportProgress> on) : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value) => on(value);
    }

    // ── Chia ngành theo mẫu ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ChiaNganh_SpDungNganhVaoMau_NganhKhongCoMau_BaoThieu_KhongXuat_KhongDuaAnhVaoHang()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        var ao = AddSource(AoKhongBienThe);
        var aoListing = ShopeeListingReader.Read(HarvestTestData.Fixture(AoKhongBienThe));

        var r = await Run(Request(Advanced));

        var file = Assert.Single(r.Files);
        Assert.Equal(Path.Combine(OutDir, "Shop-Một_100009_20261117-000000_1.xlsx"), file);
        Assert.Equal([SkuOf(a), SkuOf(b)], Skus(file).Order());
        Assert.Equal(2, r.ExportedItems);
        var miss = Assert.Single(r.MissingTemplates);
        Assert.Equal(100011, miss.TopCategoryId);
        Assert.Equal([ao], miss.Items.Select(i => i.ItemId));
        Assert.All(aoListing.Images, img => Assert.Null(_store.Inspect("seller-1", img)));   // ảnh SP thiếu mẫu không lên Hub
        Assert.Single(r.NoItemId);
        Assert.Equal(1, r.DuplicateRows);
        Assert.Empty(r.Notices);
        Assert.Equal(["Shop-Một_100009_20261117-000000_1.xlsx"], Directory.GetFileSystemEntries(OutDir).Select(Path.GetFileName));
        var batch = Assert.Single(await _store.ListBatchesAsync());
        Assert.Equal((ExportBatchState.Done, 2, 1), (batch.State, batch.Products, batch.Files));
    }

    [Fact]
    public async Task ChiaNganh_CoBasic_NganhKhongCoMauNangCao_VaoBasic_KemCanhBao()
    {
        var a = AddSource(Vong2Tang);
        var na = AddSource(Na4Model);

        var r = await Run(Request(Advanced, Basic));

        Assert.Equal(2, r.Files.Count);
        var advancedFile = r.Files.Single(f => f.Contains("_100009_", StringComparison.Ordinal));
        var basicFile = r.Files.Single(f => f.Contains("_basic_", StringComparison.Ordinal));
        Assert.Equal([SkuOf(a)], Skus(advancedFile));
        Assert.Equal([SkuOf(na)], Skus(basicFile));
        Assert.Equal(TemplateKind.Basic, TemplateSchema.Load(basicFile).Kind);
        Assert.Empty(r.MissingTemplates);
        Assert.Contains(r.Notices, n => n.Contains("basic", StringComparison.Ordinal));
    }

    // ── SP chưa cào ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SpChuaCao_LietKeDongVaLink_KhongXuat_KhongDuaAnhVaoHang()
    {
        var a = AddSource(Vong2Tang);
        AddSource(VongMotaAnh, harvested: false);
        var chuaCao = _rows[1];
        var listing = ShopeeListingReader.Read(HarvestTestData.Fixture(VongMotaAnh));

        var r = await Run(Request(Advanced));

        Assert.Equal([new ExportSourceLink(chuaCao.ExcelRow, chuaCao.Link)], r.NotHarvested);
        Assert.Equal([SkuOf(a)], Skus(Assert.Single(r.Files)));
        Assert.Equal(1, r.ExportedItems);
        Assert.All(listing.Images, img => Assert.Null(_store.Inspect("seller-1", img)));
    }

    [Fact]
    public async Task KhongSpNaoXuatDuoc_KhongTaoLuot_KhongCoFile()
    {
        AddSource(AoKhongBienThe);

        var r = await Run(Request(Advanced));

        Assert.Empty(r.Files);
        Assert.False(r.BatchCreated);
        Assert.Empty(await _store.ListBatchesAsync());
        Assert.False(Directory.Exists(OutDir) && Directory.EnumerateFileSystemEntries(OutDir).Any());
    }

    [Fact]
    public async Task BoHetHang_SpHetHangVaoNhomBoKhac_KhongXuat_TatThiXuatNhuCu()
    {
        var het = AddSource(Vong2Tang, outOfStock: true);
        var con = AddSource(VongMotaAnh);

        var on = await Run(Request(Advanced) with { DropOutOfStock = true });

        Assert.Equal(1, on.ExportedItems);
        var skip = Assert.Single(on.Skipped);
        Assert.Equal(het, skip.ItemId);
        Assert.Equal(_rows[0].ExcelRow, skip.ExcelRow);
        Assert.StartsWith(MassUploadMapper.OutOfStockReason, skip.Text);
        Assert.Empty(on.ImageSkipped);
        Assert.Equal([SkuOf(con)], Skus(Assert.Single(on.Files)));

        // Mặc định (Core) = tắt: cả hai SP xuất như cũ.
        var off = await Run(Request(Advanced) with { BatchId = "lot-2", OutputDirectory = Path.Combine(_dir, "ra2") });
        Assert.Equal(2, off.ExportedItems);
        Assert.Empty(off.Skipped);
    }

    // ── Huỷ giữa chừng ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task HuyLucGhiFile_KhongDeLaiFileDo_AnhVanGhiTheoLuot_XoaDuoc()
    {
        AddSource(Vong2Tang);
        AddSource(Na4Model);
        using var cts = new CancellationTokenSource();

        // Huỷ ngay sau khi nhóm mẫu đầu đã ghi xong (file đầu đã nằm trong thư mục tạm).
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(Request(Advanced, Basic), cts.Token,
            p => { if (p.Step == ExportStep.Write && p.Done > 0) cts.Cancel(); }));

        Assert.True(Directory.Exists(OutDir));
        Assert.Empty(Directory.EnumerateFileSystemEntries(OutDir));
        var batch = Assert.Single(await _store.ListBatchesAsync());
        Assert.Equal(ExportBatchState.Cancelled, batch.State);
        Assert.True(batch.Images > 1);
        Assert.NotEmpty(_world.Stored);

        var clear = await _store.ClearBatchAsync(batch.BatchId, _hub);

        Assert.True(clear.Complete);
        Assert.Equal(1, clear.SizeChartKept);
        Assert.Single(_world.Stored);   // chỉ còn ảnh bảng size dùng chung
    }

    [Fact]
    public async Task HuyLucChoAnh_KhongCoFile_LuotHuy_AnhDaGhiTheoLuot()
    {
        AddSource(Vong2Tang);
        _world.CdnHang = true;
        using var cts = new CancellationTokenSource();
        var run = Run(Request(Advanced), cts.Token);
        await _world.CdnEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.False(Directory.Exists(OutDir) && Directory.EnumerateFileSystemEntries(OutDir).Any());
        var batch = Assert.Single(await _store.ListBatchesAsync());
        Assert.Equal(ExportBatchState.Cancelled, batch.State);
        Assert.True(batch.Images > 1);
    }

    // ── Lỗi ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WorkerDungViHubTuChoiToken_LuotDung_KhongCoFile()
    {
        AddSource(Vong2Tang);
        _world.UploadOverride = _ => FakeMediaWorld.Json(HttpStatusCode.Unauthorized, "{}");

        var ex = await Assert.ThrowsAsync<MassUploadExportException>(() => Run(Request(Advanced)));

        Assert.Contains("Bước đệm ảnh dừng", ex.Message);
        Assert.False(Directory.Exists(OutDir) && Directory.EnumerateFileSystemEntries(OutDir).Any());
        Assert.Equal(ExportBatchState.Failed, Assert.Single(await _store.ListBatchesAsync()).State);
    }

    [Fact]
    public async Task CauHinhSai_ChuaLamGi()
    {
        AddSource(Vong2Tang);
        var copy = Path.Combine(_dir, "ban-sao-100009.xlsx");
        File.Copy(TemplatePath(Advanced), copy);

        var noTemplate = Request() with { TemplatePaths = [] };
        var twoSame = Request(Advanced) with { TemplatePaths = [TemplatePath(Advanced), copy] };
        var noSize = Request(Advanced) with { SizeChartImagePath = Path.Combine(_dir, "khong-co.jpg") };
        var badDefaults = Request(Advanced) with { Defaults = new SellerDefaults { WeightGrams = 0 } };
        var notTemplate = Request(Advanced) with { TemplatePaths = [SizePath] };

        foreach (var req in new[] { noTemplate, twoSame, noSize, badDefaults, notTemplate })
            await Assert.ThrowsAsync<MassUploadExportException>(() => Run(req));

        Assert.Contains("cùng ngành 100009", (await Assert.ThrowsAsync<MassUploadExportException>(() => Run(twoSame))).Message);
        Assert.Equal(0, _fetchCalls);
        Assert.Empty(await _store.ListBatchesAsync());
        Assert.False(Directory.Exists(OutDir));
    }

    [Fact]
    public async Task FileDichDaCo_KhongGhiDe_KhongDeLaiFileMoi()
    {
        AddSource(Vong2Tang);
        Directory.CreateDirectory(OutDir);
        var existing = Path.Combine(OutDir, "Shop-Một_100009_20261117-000000_1.xlsx");
        File.WriteAllText(existing, "cũ");

        await Assert.ThrowsAsync<MassUploadExportException>(() => Run(Request(Advanced)));

        Assert.Equal("cũ", File.ReadAllText(existing));
        Assert.Equal([existing], Directory.GetFileSystemEntries(OutDir));
    }

    [Fact]
    public async Task MauKhacShop_BaoLoi_KhongXuat()
    {
        AddSource(Vong2Tang);
        var other = Path.Combine(_dir, "mau-shop-khac.xlsx");
        File.Copy(TemplatePath(Basic), other);
        PatchShopId(other, "999888777");
        Assert.Equal("999888777", TemplateSchema.Load(other).ShopId);
        Assert.NotEqual("999888777", TemplateSchema.Load(TemplatePath(Advanced)).ShopId);

        var ex = await Assert.ThrowsAsync<MassUploadExportException>(() =>
            Run(Request(Advanced) with { TemplatePaths = [TemplatePath(Advanced), other] }));

        Assert.Contains("2 shop khác nhau", ex.Message);
        Assert.Equal(0, _fetchCalls);
        Assert.Empty(await _store.ListBatchesAsync());
        Assert.False(Directory.Exists(OutDir));
    }

    [Fact]
    public async Task CanhBaoCat_CuaMapper_VaoKetQua()
    {
        var longTitle = "Vòng tay bạc nữ đính đá " + string.Join(" ", Enumerable.Repeat("phong cách Hàn Quốc sang trọng", 8));
        Assert.True(longTitle.Length > 120);
        var a = AddSource(Vong2Tang, title: longTitle);
        AddSource(VongMotaAnh);

        var r = await Run(Request(Advanced));

        Assert.Equal(2, r.ExportedItems);
        var cut = Assert.Single(r.Warnings, w => w.ItemId == a && w.Text.StartsWith("tên dài", StringComparison.Ordinal));
        Assert.Equal(_rows[0].ExcelRow, cut.ExcelRow);
    }

    /// <summary>Đổi ô D2 (shop_id) của bản sao file mẫu thành chuỗi inline.</summary>
    private static void PatchShopId(string xlsx, string shopId)
    {
        using var zip = System.IO.Compression.ZipFile.Open(xlsx, System.IO.Compression.ZipArchiveMode.Update);
        var part = SheetPart(zip, TemplateSchema.MainSheetName);
        string xml;
        using (var rd = new StreamReader(zip.GetEntry(part)!.Open())) xml = rd.ReadToEnd();
        var at = xml.IndexOf("<c r=\"D2\"", StringComparison.Ordinal);
        var end = xml.IndexOf("</c>", at, StringComparison.Ordinal) + "</c>".Length;
        xml = xml[..at] + $"<c r=\"D2\" t=\"inlineStr\"><is><t>{shopId}</t></is></c>" + xml[end..];
        zip.GetEntry(part)!.Delete();
        using var w = new StreamWriter(zip.CreateEntry(part).Open(), new System.Text.UTF8Encoding(false));
        w.Write(xml);
    }

    // ── Vòng 3: hạn ảnh, hết giờ, chờ ảnh có trần, Hub hết chỗ, mẫu đổi shop, dọn thư mục tạm ─────────────────────

    [Fact]
    public async Task LuotSau55Ngay_AnhSapHetHan_DuaLaiLenHub_HanLuotConDu6Ngay()
    {
        AddSource(Vong2Tang);
        var first = await Run(Request(Advanced));
        Assert.Equal(T0.AddDays(7), first.ImagesExpireAt);
        var uploadsAfterFirst = _world.Uploads;
        var images = (await _store.ListBatchesAsync()).Single().Images;
        Assert.Equal(images, uploadsAfterFirst);   // mọi ảnh (cả bảng size) lên Hub đúng một lần

        _clock.Advance(TimeSpan.FromDays(5.5));
        var second = await Run(Request(Advanced) with { BatchId = "lot-2" });

        Assert.Equal(2 * images, _world.Uploads);   // ảnh còn 1,5 ngày → đưa lại hết, kể cả bảng size
        Assert.NotNull(second.ImagesExpireAt);
        Assert.True(second.ImagesExpireAt >= _clock.Now.AddDays(6), $"hạn lượt {second.ImagesExpireAt}");
        var batch2 = (await _store.ListBatchesAsync()).Single(b => b.BatchId == "lot-2");
        Assert.Equal(second.ImagesExpireAt, batch2.ExpiresAt);
    }

    [Fact]
    public async Task HubHetGio_BaoLoiHubKhongTraLoi_KhongPhaiHuy()
    {
        AddSource(Vong2Tang);
        _fetchThrow = () => new TaskCanceledException("HttpClient.Timeout");

        var ex = await Assert.ThrowsAsync<MassUploadExportException>(() => Run(Request(Advanced)));

        Assert.Equal(MassUploadExporter.TimeoutMessage, ex.Message);
    }

    [Fact]
    public async Task AnhKhongXongTrongTranCho_XuatVoiAnhDaSan_GhiRoAnhBoTheoSp()
    {
        var a = AddSource(Vong2Tang);
        var listing = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        var stuck = listing.Images[1];
        _world.CdnStatus = id => id == stuck ? System.Net.HttpStatusCode.Forbidden : null;   // ảnh lùi 30 s mỗi lần thử
        _options = new MassUploadExportOptions
        {
            ImagePollInterval = TimeSpan.FromMilliseconds(20),
            ImageWaitIdleLimit = TimeSpan.FromMilliseconds(500),
        };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // Không có trần chờ thì ảnh kẹt chờ mãi (đồng hồ giả không chạy) → huỷ sau 20 s để test ĐỎ chứ không treo.
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var r = await Run(Request(Advanced), guard.Token);

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"chờ {sw.Elapsed}");
        Assert.Equal(1, r.ExportedItems);
        Assert.Equal(1, r.ImagesDroppedPending);
        Assert.Contains(r.Warnings, w => w.ItemId == a && w.Text == "1 ảnh chưa xong, đã bỏ");
        Assert.Contains(r.Notices, n => n.StartsWith("1 ảnh chưa xong", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HubHetCho_DungLuot_BaoXoaAnhLuotCu()
    {
        AddSource(Vong2Tang);
        _world.UploadOverride = _ => FakeMediaWorld.Json(System.Net.HttpStatusCode.InsufficientStorage, """{"error":"media-quota-exceeded"}""");

        var ex = await Assert.ThrowsAsync<MassUploadExportException>(() => Run(Request(Advanced)));

        Assert.StartsWith(MassUploadExporter.HubFullMessage, ex.Message);
        Assert.Equal(ExportBatchState.Failed, Assert.Single(await _store.ListBatchesAsync()).State);
    }

    [Fact]
    public async Task MauDoiShopSoVoiLanTruoc_HoiLai_XacNhanMoiXuat()
    {
        AddSource(Vong2Tang);
        await Run(Request(Advanced));
        var other = Path.Combine(_dir, "mau-100009-shop-khac.xlsx");
        File.Copy(TemplatePath(Advanced), other);
        PatchShopId(other, "999888777");
        var req = Request(Advanced) with { BatchId = "lot-2", TemplatePaths = [other] };

        var ex = await Assert.ThrowsAsync<TemplateShopChangedException>(() => Run(req));

        Assert.Equal(("999888777", TemplateSchema.Load(TemplatePath(Advanced)).ShopId), (ex.TemplateShopId, ex.PreviousShopId));
        Assert.Single(await _store.ListBatchesAsync());   // chưa tạo lượt
        _clock.Advance(TimeSpan.FromMinutes(1));   // tên file theo giờ — khỏi trùng file của lượt 1
        var ok = await Run(req with { AllowTemplateShopChange = true });
        Assert.Single(ok.Files);
        Assert.Equal("999888777", (await _store.ListBatchesAsync()).Single(b => b.BatchId == "lot-2").TemplateShopId);
    }

    [Fact]
    public void DonThuMucTamConSot_CuaLuotHuyLoi()
    {
        Directory.CreateDirectory(OutDir);
        var left = MassUploadExporter.StagingDirectory(OutDir, "lot-x");
        Directory.CreateDirectory(left);
        File.WriteAllText(Path.Combine(left, "do.xlsx"), "x");
        var keep = MassUploadExporter.StagingDirectory(OutDir, "lot-done");
        Directory.CreateDirectory(keep);
        ExportBatchInfo B(string id, string state) => new(id, "seller-1", "", T0, state, 0, 0, OutDir, null, null, 0);

        var msgs = MassUploadExporter.CleanupStaleStaging([B("lot-x", ExportBatchState.Cancelled), B("lot-done", ExportBatchState.Done)]);

        Assert.False(Directory.Exists(left));
        Assert.True(Directory.Exists(keep));   // lượt xong không đụng
        Assert.Contains("lot-x", Assert.Single(msgs));
    }

    // ── GĐ9: ảnh gốc trên Hub ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnhCoTrenHub_GhiLinkHub_KhongGoiCdn_LuotKhongHanChiHanBangSize()
    {
        var a = AddSource(Vong2Tang);
        var listing = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        HubHas();

        var r = await Run(Request(Advanced));

        Assert.Equal(0, CdnCalls);
        Assert.Equal(1, r.ExportedItems);
        Assert.True(r.HubImages > 0);
        Assert.Equal(0, r.CdnImages);
        Assert.Empty(r.CdnItems!);
        Assert.Null(r.ImagesExpireAt);
        Assert.Equal(T0.AddDays(7), r.SizeChartExpiresAt);
        var call = Assert.Single(_hubLinkCalls);
        Assert.Equal("seller-1", call.Shop);
        Assert.Contains(listing.Images[0], call.Ids);
        var schema = TemplateSchema.Load(r.Files[0]);
        Assert.True(schema.TryGetColumn(MassUploadMapper.ColCoverImage, out var cover));
        var cells = ReadSheet(r.Files[0], TemplateSchema.MainSheetName)[TemplateSchema.DataStartRow];
        Assert.Equal(HubBase + "tok-" + listing.Images[0] + ".jpg", cells[cover.Letter].Value);
        var batch = Assert.Single(await _store.ListBatchesAsync());
        Assert.Null(batch.ExpiresAt);
        Assert.Equal((r.HubImages, 0, T0.AddDays(7)), (batch.HubImages, batch.CdnImages, batch.SizeChartExpiresAt!.Value));
        Assert.Equal(1, batch.Images);   // chỉ ảnh bảng size ghi theo lượt
        Assert.Equal(SkuOf(a), Skus(r.Files[0]).Single());
    }

    [Fact]
    public async Task AnhThieuTrenHub_TaiCdnDungAnhDo_BaoCaoSpTaiCdn_HanLuotTheoAnhCdn()
    {
        AddSource(Vong2Tang);
        var listing = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        var thieu = listing.Images[1];
        HubHas(thieu);

        var r = await Run(Request(Advanced));

        Assert.Equal(1, CdnCalls);
        Assert.Contains(_world.FetchRequests, q => q.RequestUri!.AbsolutePath.EndsWith("/" + thieu, StringComparison.Ordinal));
        Assert.Equal(1, r.CdnImages);
        Assert.Equal("1 ảnh tải từ CDN (chưa có trên Hub)", Assert.Single(r.CdnItems!).Text);
        Assert.Equal(T0.AddDays(7), r.ImagesExpireAt);
        Assert.Equal(1, r.ExportedItems);
    }

    [Fact]
    public async Task CheDoBoSp_AnhSpThieu_GiaoMapper_AnhSauLenThay_SpVanXuatKemCanhBao()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        var thieu = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang)).Images[1];
        HubHas(thieu);

        var r = await Run(Request(Advanced) with { MissingHubImages = MissingHubImagePolicy.SkipProduct });

        Assert.Equal(0, CdnCalls);
        Assert.Equal([SkuOf(a), SkuOf(b)], Skus(Assert.Single(r.Files)).Order());
        Assert.Empty(r.ImageSkipped);
        Assert.Contains(r.Warnings, w => w.ItemId == a && w.Text.Contains(thieu) && w.Text.Contains("chưa có trên Hub"));
        Assert.Equal(0, r.CdnImages);
    }

    [Fact]
    public async Task CheDoBoSp_AnhPhanLoaiThieu_BoCotAnhPhanLoai_SpVanXuat()
    {
        var a = AddSource(Vong2Tang);
        var listing = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        HubHas(listing.Tiers[0].Images.First(i => !string.IsNullOrEmpty(i))!);

        var r = await Run(Request(Advanced) with { MissingHubImages = MissingHubImagePolicy.SkipProduct });

        Assert.Equal([SkuOf(a)], Skus(Assert.Single(r.Files)));
        Assert.Contains(r.Warnings, w => w.ItemId == a && w.Text.Contains("bỏ cột ảnh phân loại"));
        Assert.Equal(0, CdnCalls);
    }

    [Fact]
    public async Task CheDoBoSp_Sp12AnhThieuAnhThu10_VanXuat()
    {
        var images = Enumerable.Range(1, 12).Select(i => $"anh12-{i:00}-goc").ToArray();
        var a = AddSource(Na4Model, images: images);
        HubHas(images[9]);

        var r = await Run(Request(Basic) with { MissingHubImages = MissingHubImagePolicy.SkipProduct });

        Assert.Equal([SkuOf(a)], Skus(Assert.Single(r.Files)));
        Assert.Empty(r.ImageSkipped);
        Assert.Equal(0, CdnCalls);
    }

    [Fact]
    public async Task CheDoCdn_DemAnhCdnHubChiTheoAnhCoTrongFile()
    {
        var images = Enumerable.Range(1, 12).Select(i => $"anh12-{i:00}-goc").ToArray();
        AddSource(Na4Model, images: images);
        HubHas(images[..6]);   // 6 ảnh đầu thiếu trên Hub → CDN; 6 ảnh sau có link

        var r = await Run(Request(Basic));

        var cells = ReadSheet(r.Files[0], TemplateSchema.MainSheetName).Where(x => x.Key >= TemplateSchema.DataStartRow)
            .SelectMany(x => x.Value.Values).Select(c => c.Value).ToList();
        // URL kho tạm trong file = ảnh SP đi CDN + 1 ảnh bảng size.
        var cdnInFile = cells.Where(v => v.StartsWith(FakeMediaWorld.PublicBase, StringComparison.Ordinal)).Distinct().Count();
        var hubInFile = cells.Where(v => v.StartsWith(HubBase, StringComparison.Ordinal)).Distinct().Count();
        // 12 ảnh SP + ảnh phân loại được hỏi, file chỉ dùng 9 ảnh SP (+ ảnh phân loại): đếm đúng tập trong file, không đếm dư.
        Assert.Equal(hubInFile, r.HubImages);
        Assert.Equal(cdnInFile - 1, r.CdnImages);   // trừ URL ảnh bảng size (kho tạm)
        Assert.True(r.HubImages + r.CdnImages < 12 + 4);
        Assert.Equal($"{r.CdnImages} ảnh tải từ CDN (chưa có trên Hub)", Assert.Single(r.CdnItems!).Text);
    }

    [Fact]
    public async Task LuotCoCaHubLanCdn_BangSizeHetHanSomHon_HanLuotTheoBangSize()
    {
        AddSource(VongMotaAnh);
        HubHas();
        await Run(Request(Advanced));   // ảnh bảng size lên kho tạm lúc T0 → hết hạn T0+7
        _clock.Advance(TimeSpan.FromDays(1));
        _rows.Clear();
        var listing = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        AddSource(Vong2Tang);
        HubHas(listing.Images[1]);      // 1 ảnh đi CDN lúc T0+1 → hết hạn T0+8

        var r = await Run(Request(Advanced) with { BatchId = "lot-2" });

        Assert.True(r.HubImages > 0);
        Assert.Equal(1, r.CdnImages);
        Assert.Equal(T0.AddDays(7), r.SizeChartExpiresAt);
        Assert.Equal(T0.AddDays(7), r.ImagesExpireAt);   // sớm hơn hạn ảnh CDN (T0+8)
    }

    [Fact]
    public async Task HubLoiMotLo_CheDoCdn_ChiLoLoiDiCdn_LoKhacGiuLink_ThuLai3Lan()
    {
        AddSource(Vong2Tang);
        _options = new MassUploadExportOptions
        {
            ImagePollInterval = TimeSpan.FromMilliseconds(20),
            HubLinksRetryDelays = [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20)],
            HubLinksBatchSize = 3,
        };
        string? badFirst = null;
        var calls = new Dictionary<string, int>();
        _hubLinks = (_, ids, _) =>
        {
            badFirst ??= ids[0];
            lock (calls) calls[ids[0]] = calls.GetValueOrDefault(ids[0]) + 1;
            if (ids[0] == badFirst) throw new HttpRequestException("503 Service Unavailable");
            return Task.FromResult(new HubImageLinks(ids.ToDictionary(i => i, i => HubBase + "tok-" + i + ".jpg"), []));
        };

        var r = await Run(Request(Advanced));

        Assert.Equal(3, calls[badFirst!]);                       // 1 lần + 2 lần thử lại
        Assert.All(calls.Where(c => c.Key != badFirst), c => Assert.Equal(1, c.Value));
        Assert.Equal(1, r.ExportedItems);
        Assert.True(r.HubImages > 0);
        Assert.InRange(r.CdnImages, 1, 3);
        Assert.InRange(CdnCalls, 1, 3);
        Assert.Contains(r.Notices, n => n.StartsWith("Hub lỗi khi lấy link 3 ảnh gốc", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HubLoiTamThoi_ThuLaiDuoc_KhongDiCdn()
    {
        AddSource(Vong2Tang);
        var n = 0;
        _hubLinks = (_, ids, _) => ++n <= 2
            ? throw new HttpRequestException("502")
            : Task.FromResult(new HubImageLinks(ids.ToDictionary(i => i, i => HubBase + "tok-" + i + ".jpg"), []));

        var r = await Run(Request(Advanced));

        Assert.Equal(3, n);
        Assert.Equal(0, CdnCalls);
        Assert.Equal(0, r.CdnImages);
        Assert.DoesNotContain(r.Notices, x => x.Contains("Hub lỗi", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HubLoi_CheDoBoSp_DungLuot_KhongTaiCdn_KhongDeLaiFile()
    {
        AddSource(Vong2Tang);
        _hubLinks = (_, _, _) => throw new HttpRequestException("503 Service Unavailable");

        var ex = await Assert.ThrowsAsync<MassUploadExportException>(() =>
            Run(Request(Advanced) with { MissingHubImages = MissingHubImagePolicy.SkipProduct }));

        Assert.StartsWith("Hub lỗi khi lấy link ảnh", ex.Message);
        Assert.Contains("không tải CDN vì đang chọn Bỏ SP", ex.Message);
        Assert.Equal(0, CdnCalls);
        Assert.False(Directory.Exists(OutDir) && Directory.EnumerateFileSystemEntries(OutDir).Any());
        Assert.Equal(ExportBatchState.Failed, Assert.Single(await _store.ListBatchesAsync()).State);
    }

    [Fact]
    public async Task HaiShopCungSpKhacKhoaAnh_RaMd5KhacNhau()
    {
        AddSource(Vong2Tang);
        var img = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang)).Images[0];
        HubHas(img);   // ảnh bìa thiếu trên Hub → đi CDN, đổi MD5 theo shopKey
        var shopKeys = new List<string>();
        var inner = _hubLinks!;
        _hubLinks = (shop, ids, ct) => { lock (shopKeys) shopKeys.Add(shop); return inner(shop, ids, ct); };

        await Run(Request(Advanced) with { ShopKey = "khoa-anh-a" });
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Run(Request(Advanced) with { ShopKey = "khoa-anh-b", BatchId = "lot-2" });

        Assert.Equal(["khoa-anh-a", "khoa-anh-b"], shopKeys);
        var md5A = _store.Inspect("khoa-anh-a", img)!.Value.Md5;
        var md5B = _store.Inspect("khoa-anh-b", img)!.Value.Md5;
        Assert.NotNull(md5A);
        Assert.NotEqual(md5A, md5B);
    }

    // ── Đọc nguồn ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DocNguon_DaiDongExcelThat_KhuTrung_LinkKhongCoMa()
    {
        var path = Path.Combine(_dir, "nguon.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Shop A");
            ws.Cell(1, 1).Value = "Tên";
            ws.Cell(1, 2).Value = "Link";
            ws.Cell(1, 3).Value = " Sku ";   // GĐ10: cột SKU nhận theo tên tiêu đề (không phân biệt hoa thường / khoảng trắng)
            ws.Cell(1, 4).Value = "Ghi chú";
            ws.Cell(2, 2).Value = "https://shopee.vn/a-i.1.100";
            ws.Cell(3, 2).Value = "https://shopee.vn/b-i.1.200";
            // dòng 4 trống
            ws.Cell(5, 2).Value = "https://shopee.vn/shop-xyz";
            ws.Cell(6, 2).Value = "https://shopee.vn/product/1/100?x=1";
            ws.Cell(7, 2).Value = "https://shopee.vn/c-i.1.300";
            ws.Cell(8, 2).Value = "https://shopee.vn/d-i.1.400";
            foreach (var (r, sku) in new[] { (2, "B00100"), (3, " B00200 "), (6, "B00100"), (7, "B00300"), (8, "B00400") })
                ws.Cell(r, 3).Value = sku;
            ws.Cell(2, 4).Value = "không phải SKU";
            wb.SaveAs(path);
        }

        var s = await ExportSourceReader.ReadAsync(path, "Shop A", 3, 7, CancellationToken.None, allowDuplicateLinks: false);

        Assert.Equal([(3, 200L), (6, 100L), (7, 300L)], s.Items.Select(i => (i.ExcelRow, i.ItemId)));
        Assert.Equal(["B00200", "B00100", "B00300"], s.Items.Select(i => i.Sku));
        Assert.Equal("Sku", s.SkuColumn);   // tiêu đề đã trim (Layout)
        Assert.Equal([5], s.NoItemId.Select(n => n.ExcelRow));
        Assert.Equal(0, s.DuplicateRows);
        var all = await ExportSourceReader.ReadAsync(path, "Shop A", 0, 0, CancellationToken.None, allowDuplicateLinks: false);
        Assert.Equal([100L, 200, 300, 400], all.Items.Select(i => i.ItemId));
        Assert.Equal(1, all.DuplicateRows);   // dòng 6 trùng SP dòng 2
        await Assert.ThrowsAsync<InvalidOperationException>(() => ExportSourceReader.ReadAsync(path, "Shop A", 7, 3, CancellationToken.None));
    }

    [Fact]
    public async Task DocNguon_CoTieuDeMaKhongCoCotSku_DungLuot_BaoTenCot_KhongTieuDeThiCotD()
    {
        var path = Path.Combine(_dir, "nguon-khong-sku.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("A");
            foreach (var (c, h) in new[] { (1, "link sp"), (2, "giá gốc"), (3, "giá bán"), (4, "Mã hàng") }) ws.Cell(1, c).Value = h;
            ws.Cell(2, 1).Value = "https://shopee.vn/a-i.1.100";
            ws.Cell(2, 4).Value = "199000";
            var ws2 = wb.AddWorksheet("B");                   // không tiêu đề: link ngay dòng 1, SKU cột D
            ws2.Cell(1, 1).Value = "https://shopee.vn/a-i.1.100";
            ws2.Cell(1, 4).Value = "B00100";
            wb.SaveAs(path);
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ExportSourceReader.ReadAsync(path, "A", 0, 0, CancellationToken.None));
        Assert.Contains("không có cột \"SKU\"", ex.Message);
        Assert.Contains("\"Mã hàng\"", ex.Message);
        var b = await ExportSourceReader.ReadAsync(path, "B", 0, 0, CancellationToken.None);
        Assert.Equal([(100L, "B00100")], b.Items.Select(i => (i.ItemId, i.Sku)));
    }

    // ── GĐ10: SKU của file nguồn ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>Dải nguồn giả (không đọc file): mỗi phần tử (dòng Excel, link, SKU) — cột SKU khoá "SKU".</summary>
    private static Shopee.Core.Harvest.HarvestWorkbookRange Range(params (int Row, string Link, string? Sku)[] rows) => new(1, rows.Length,
        new Shopee.Core.Scrape.ScrapeLinkResult(rows.Select((r, i) => new Shopee.Core.Scrape.ScrapeLinkItem(i + 1, r.Link,
            r.Sku is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["SKU"] = r.Sku })).ToList(), rows.Length, 0, 0),
        null, 2, rows.Select(r => r.Row).ToList());

    [Fact]
    public void DocNguon_ThieuSku_KhongXuat_BaoDong()
    {
        var s = ExportSourceReader.FromRange(Range((2, "https://shopee.vn/a-i.1.100", "B00001"), (3, "https://shopee.vn/b-i.1.200", "  "),
            (4, "https://shopee.vn/c-i.1.300", null)), "SKU");

        Assert.Equal([100L], s.Items.Select(i => i.ItemId));
        Assert.Equal([3, 4], s.MissingSku!.Select(m => m.ExcelRow));
        Assert.Contains("thiếu SKU — dòng 3", s.MissingSku![0].Text);
        // Không có cột SKU nào: mọi dòng thiếu SKU.
        Assert.Empty(ExportSourceReader.FromRange(Range((2, "https://shopee.vn/a-i.1.100", "B00001")), null).Items);
    }

    [Fact]
    public void DocNguon_CungSkuKhacSp_KhongXuatCaHai_CungSpKhacSku_GiuDongDau_CanhBao()
    {
        var s = ExportSourceReader.FromRange(Range(
            (2, "https://shopee.vn/a-i.1.100", "B00001"),
            (3, "https://shopee.vn/b-i.1.200", "B00002"),
            (4, "https://shopee.vn/c-i.1.300", "B00001"),     // trùng SKU với SP 100
            (5, "https://shopee.vn/product/1/200", "B00009"), // cùng SP 200, SKU khác → giữ dòng 3
            (6, "https://shopee.vn/d-i.1.400", "B00004")), "SKU", allowDuplicateLinks: false);

        Assert.Equal([(200L, "B00002"), (400L, "B00004")], s.Items.Select(i => (i.ItemId, i.Sku)));
        Assert.Equal([2, 4], s.SkuConflicts!.Select(c => c.ExcelRow));
        Assert.All(s.SkuConflicts!, c => Assert.Contains("trùng ở dòng 2, 4", c.Text));
        var w = Assert.Single(s.SkuWarnings!);
        Assert.Equal((5, 200L), (w.ExcelRow, w.ItemId));
        Assert.Contains("B00009 ≠ B00002", w.Text);
        Assert.Equal(1, s.DuplicateRows);
    }

    [Fact]
    public void TimCotSku_TheoTenTieuDe_KhongCoThiCotD()
    {
        Assert.Equal("sku", ExportSourceReader.FindSkuColumn(["", "link sp", "giá gốc", "sku", "ID sản phẩm gốc"], true));
        Assert.Equal(" S K U", ExportSourceReader.FindSkuColumn(["", "link", " S K U"], true));
        // Có dòng tiêu đề mà không có "SKU": KHÔNG đoán cột D (có thể là cột giá).
        Assert.Null(ExportSourceReader.FindSkuColumn(["", "link", "giá", "giá bán", "Mã", "Tên"], true));
        // Không có dòng tiêu đề (khoá = chữ cột): cột D.
        Assert.Equal("D", ExportSourceReader.FindSkuColumn(["", "A", "B", "C", "D", "E"], false));
        Assert.Null(ExportSourceReader.FindSkuColumn(["", "A", "B"], false));
    }

    [Fact]
    public async Task FileXuat_CotSkuSanPham_VaMaGomPhanLoai_LaSkuNguon()
    {
        var a = AddSource(Vong2Tang);

        var r = await Run(Request(Advanced));

        var file = Assert.Single(r.Files);
        Assert.Equal(["B10001"], Skus(file));
        Assert.NotEqual(a.ToString(System.Globalization.CultureInfo.InvariantCulture), SkuOf(a));
        var schema = TemplateSchema.Load(file);
        Assert.True(schema.TryGetColumn(MassUploadMapper.ColVariationGroup, out var group));
        var groups = ReadSheet(file, TemplateSchema.MainSheetName).Where(x => x.Key >= TemplateSchema.DataStartRow)
            .Select(x => x.Value.TryGetValue(group.Letter, out var c) ? c.Value : "").ToHashSet();
        Assert.Equal(["B10001"], groups);
    }

    // ── GĐ10: chống trùng với SP đã có trên shop Shopee ─────────────────────────────────────────────────────────────

    /// <summary>shop_id ở ô D2 của mẫu nâng cao trong fixture — gắn shop đúng shop này thì không bị hỏi "mẫu khác shop".</summary>
    private static long TplShop => long.Parse(TemplateSchema.Load(TemplatePath(Advanced)).ShopId, System.Globalization.CultureInfo.InvariantCulture);

    private static string IdText(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task ChongTrung_SpDaCoTrenShopee_BoQua_BaoCaoIdTrangThai_KhongLayHubKhongDuaAnh()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        ShopeeHas((SkuOf(b), 1119166713, "draft"), ("B99999", 5, "live"));
        var bListing = ShopeeListingReader.Read(HarvestTestData.Fixture(VongMotaAnh));

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop });

        var call = Assert.Single(_shopeeCalls);
        Assert.Equal(TplShop, call.Shop);
        // Hỏi bằng SKU B##### VÀ itemId nguồn (SP xuất bằng bản app cũ có SKU sản phẩm = itemId gốc).
        Assert.Equal([SkuOf(a), SkuOf(b), IdText(a), IdText(b)], call.Skus);
        Assert.Equal([SkuOf(a)], Skus(Assert.Single(r.Files)));
        var dup = Assert.Single(r.AlreadyOnShopee!);
        Assert.Equal((b, _rows[1].ExcelRow), (dup.ItemId, dup.ExcelRow));
        Assert.Contains("đã có trên Shopee", dup.Text);
        Assert.Contains("id 1119166713", dup.Text);
        Assert.Contains("trạng thái draft", dup.Text);
        Assert.Contains("đồng bộ lúc", dup.Text);
        Assert.Contains(r.Notices, n => n.Contains("1 SP đã có trên Shopee — đã bỏ", StringComparison.Ordinal));
        Assert.All(bListing.Images, img => Assert.Null(_store.Inspect("seller-1", img)));   // SP đã có: không đưa ảnh lên
        Assert.Empty(r.NotHarvested);
    }

    [Fact]
    public async Task ChongTrung_SpXuatBangBanAppCu_SkuLaItemIdGoc_VanCoiLaDaCo()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHas((IdText(a), 88, "live"));                          // bản app cũ: SKU sản phẩm = itemId gốc

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop });

        Assert.Empty(r.Files);
        Assert.Contains($"khớp theo itemId gốc {a}", Assert.Single(r.AlreadyOnShopee!).Text);
    }

    [Fact]
    public async Task ChongTrung_HaiSpCungSkuTrongShop_VanCoiLaDaCo()
    {
        AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        ShopeeHas((SkuOf(b), 11, "live"), (SkuOf(b), 12, "draft"));

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop });

        Assert.Equal(1, r.ExportedItems);
        Assert.Equal([b], r.AlreadyOnShopee!.Select(n => n.ItemId));
    }

    [Fact]
    public async Task ChongTrung_XuatCaSpDaCo_VanXuat_GhiChu()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHas((SkuOf(a), 7, "live"));

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop, ExportExistingOnShopee = true });

        Assert.Equal([SkuOf(a)], Skus(Assert.Single(r.Files)));
        Assert.Contains("vẫn xuất", Assert.Single(r.AlreadyOnShopee!).Text);
    }

    [Fact]
    public async Task ChongTrung_HubLoi_DungKhongTaoLuotKhongGhiFile_XacNhanThiXuatKemCanhBao()
    {
        AddSource(Vong2Tang);
        _shopee = (_, _, _) => throw new HttpRequestException("503 pg-unavailable");

        var ex = await Assert.ThrowsAsync<ShopeeDuplicateCheckException>(() => Run(Request(Advanced) with { ShopeeShopId = TplShop }));

        Assert.Contains("503 pg-unavailable", ex.Message);
        Assert.Equal(0, _fetchCalls);
        Assert.Empty(await _store.ListBatchesAsync());
        Assert.False(Directory.Exists(OutDir) && Directory.GetFileSystemEntries(OutDir).Length > 0);

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop, SkipShopeeCheckOnHubError = true });
        Assert.Equal(1, r.ExportedItems);
        Assert.Contains(r.Notices, n => n.StartsWith("KHÔNG chống trùng", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChongTrung_ShopChuaChotLuotNao_HoiTruoc_MacDinhDung_XacNhanThiXuat_SpHubDaCoVanChan()
    {
        var a = AddSource(Vong2Tang);
        AddSource(VongMotaAnh);
        // Lượt đồng bộ đầu đứt giữa chừng: Hub chưa chốt (Synced=false) nhưng đã có SP — SP đó là thật, vẫn chặn.
        _shopee = (_, skus, _) => Task.FromResult(new SellerShopBySkuResponse(false, null,
            skus.Contains(SkuOf(a)) ? [new SellerShopProduct(5, "SP", SkuOf(a), "live", null, null, null, null, null, T0, null)] : []));

        // Chưa đồng bộ đủ ⇒ không chống trùng được với SP đã có trên shop (vd đăng bằng công cụ khác): DỪNG hỏi, chưa tạo lượt / ghi file.
        var ex = await Assert.ThrowsAsync<ShopeeShopNotReadyException>(() => Run(Request(Advanced) with { ShopeeShopId = TplShop }));
        Assert.Equal(ShopeeShopNotReadyKind.NeverSynced, ex.Kind);
        Assert.Contains("chưa đồng bộ lần nào", ex.Message);
        Assert.Contains("vd SP đăng bằng công cụ khác", ex.Message);
        Assert.Empty(await _store.ListBatchesAsync());
        Assert.Equal(0, _fetchCalls);

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop, AllowUnsyncedShopee = true });

        Assert.Equal(1, r.ExportedItems);
        Assert.Equal([a], r.AlreadyOnShopee!.Select(n => n.ItemId));                     // SP Hub đã có vẫn bị chặn
        Assert.Contains(r.Notices, n => n.Contains("chưa chốt lượt đồng bộ đủ nào", StringComparison.Ordinal) && n.Contains("đã chọn xuất tiếp"));
    }

    [Fact]
    public async Task ChongTrung_ShopChuaGanVaMauKhongCoD2_HoiTruoc_XacNhanThiXuat_SoVanChan()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHasAt(T0);
        var noD2 = Path.Combine(_dir, "mau-khong-d2.xlsx");
        File.Copy(TemplatePath(Advanced), noD2);
        PatchShopId(noD2, "");
        Assert.Equal("", TemplateSchema.Load(noD2).ShopId);
        var req = Request() with { TemplatePaths = [noD2] };

        var ex = await Assert.ThrowsAsync<ShopeeShopNotReadyException>(() => Run(req));
        Assert.Equal(ShopeeShopNotReadyKind.NotLinked, ex.Kind);
        Assert.Contains("chưa gắn shop Shopee", ex.Message);
        Assert.Contains("vd SP đăng bằng công cụ khác", ex.Message);
        Assert.Empty(_shopeeCalls);                                                       // không có shop_id: không hỏi Hub
        Assert.Empty(await _store.ListBatchesAsync());

        var r = await Run(req with { AllowUnsyncedShopee = true });
        Assert.Equal(1, r.ExportedItems);
        Assert.Contains(r.Notices, n => n.Contains("KHÔNG chống trùng được với SP trên Shopee", StringComparison.Ordinal));

        // Sổ SKU đã xuất vẫn chặn dù đã xác nhận.
        _clock.Advance(TimeSpan.FromMinutes(1));
        var r2 = await Run(req with { BatchId = "lot-2", AllowUnsyncedShopee = true, ReplaceLedgerBatches = true });
        Assert.Empty(r2.Files);
        Assert.Equal([a], r2.AlreadyOnShopee!.Select(n => n.ItemId));
    }

    [Fact]
    public async Task ChongTrung_DongBoCuoiQua24Gio_HoiTruocKemTuoi_XacNhanThiXuat_24GioTronKhongHoi()
    {
        AddSource(Vong2Tang);
        ShopeeHasAt(T0.AddHours(-30));
        var ex = await Assert.ThrowsAsync<ShopeeShopNotReadyException>(() => Run(Request(Advanced) with { ShopeeShopId = TplShop }));
        Assert.Equal(ShopeeShopNotReadyKind.Stale, ex.Kind);
        Assert.Contains("cách đây 30 giờ", ex.Message);
        Assert.Equal(TimeSpan.FromHours(30), ex.Age);

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop, AllowUnsyncedShopee = true });
        Assert.Equal(1, r.ExportedItems);
        Assert.Contains(r.Notices, n => n.Contains("cách đây 30 giờ") && n.Contains("đã chọn xuất tiếp"));

        // Tick "Xuất cả SP đã có": không hỏi (user đã nhận rủi ro đăng trùng).
        _clock.Advance(TimeSpan.FromMinutes(1));
        var r2 = await Run(Request(Advanced) with { BatchId = "lot-2", ShopeeShopId = TplShop, ExportExistingOnShopee = true });
        Assert.Equal(1, r2.ExportedItems);
    }

    [Fact]
    public async Task ChongTrung_DongBoMoi_KhongHoi_DungMoc24Gio_KhongHoi()
    {
        AddSource(Vong2Tang);
        ShopeeHasAt(T0.AddHours(-23));
        Assert.Equal(1, (await Run(Request(Advanced) with { ShopeeShopId = TplShop })).ExportedItems);
        ShopeeHasAt(T0.AddHours(-24));                                                   // đúng 24 giờ: chưa "quá"
        var r = await Run(Request(Advanced) with { BatchId = "lot-2", ShopeeShopId = TplShop, ReplaceLedgerBatches = true });   // không ném ShopeeShopNotReadyException
        Assert.Empty(r.Files);                                                                  // SKU lượt 1 nằm trong sổ → chặn
    }

    [Fact]
    public async Task ChongTrung_ShopChuaGan_DungD2CuaMau_SoDaXuatVanChan()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHasAt(T0);

        var r = await Run(Request(Advanced));                       // shop chưa gắn shop_id → dùng ô D2 của mẫu
        Assert.Equal(1, r.ExportedItems);
        Assert.Equal(TplShop, Assert.Single(_shopeeCalls).Shop);
        Assert.Contains(r.Notices, n => n.Contains($"chống trùng theo shop_id {TplShop} ở ô D2", StringComparison.Ordinal));

        // Lượt sau: SKU đã ở trong sổ → "đã có", dù Hub chưa thấy.
        _clock.Advance(TimeSpan.FromMinutes(1));
        var b = AddSource(VongMotaAnh);
        var r2 = await Run(Request(Advanced) with { BatchId = "lot-2", ReplaceLedgerBatches = true });
        Assert.Equal([SkuOf(b)], Skus(Assert.Single(r2.Files)));
        var dup = Assert.Single(r2.AlreadyOnShopee!);
        Assert.Equal(a, dup.ItemId);
        Assert.Contains("đã xuất ở lượt lot-1", dup.Text);
        Assert.Contains("Lượt này không đẩy lên Shopee", dup.Text);
    }

    // ── Sổ SKU đã xuất ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SoDaXuat_LuonChan_DuDongBoSauLuotXuat_GoBangLuotKhongDay_XuatCaBoQuaSo()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHasAt(T0.AddDays(-1));                                  // shop đã đồng bộ, Hub không có SP nào
        var r1 = await Run(Request(Advanced) with { ShopeeShopId = TplShop });
        Assert.Equal(1, r1.ExportedItems);
        var e = Assert.Single(await _store.FindExportedAsync(["seller-1"], null, [SkuOf(a).ToLowerInvariant()], []));
        Assert.Equal((SkuOf(a), a, "lot-1", T0), (e.Sku, e.ItemId, e.BatchId, e.ExportedAt));

        // Ca đăng trùng của phản biện: xuất A, ĐỒNG BỘ (Hub chưa thấy vì chưa đẩy), rồi mới đẩy A → xuất lại vẫn phải bị chặn.
        _clock.Advance(TimeSpan.FromMinutes(1));
        ShopeeHasAt(T0.AddHours(1));                                  // lần đồng bộ cuối SAU lượt xuất
        var r2 = await Run(Request(Advanced) with { BatchId = "lot-2", ShopeeShopId = TplShop, ReplaceLedgerBatches = true });
        Assert.Empty(r2.Files);
        Assert.Contains("đã xuất ở lượt lot-1", Assert.Single(r2.AlreadyOnShopee!).Text);

        // Ô "Xuất cả SP đã có": không bỏ SP nào (vẫn ghi chú).
        var r3 = await Run(Request(Advanced) with { BatchId = "lot-3", ShopeeShopId = TplShop, ExportExistingOnShopee = true });
        Assert.Equal(1, r3.ExportedItems);
        Assert.Contains("vẫn xuất", Assert.Single(r3.AlreadyOnShopee!).Text);

        // "Lượt này không đẩy lên Shopee" cho cả hai lượt đã ghi sổ → SKU lại xuất được.
        Assert.Equal(1, await _store.CountExportedSkusOfBatchAsync("lot-1"));
        Assert.Equal(1, await _store.DeleteExportedSkusOfBatchAsync("lot-1"));
        Assert.Equal(1, await _store.DeleteExportedSkusOfBatchAsync("lot-3"));
        _clock.Advance(TimeSpan.FromMinutes(1));
        var r4 = await Run(Request(Advanced) with { BatchId = "lot-4", ShopeeShopId = TplShop });
        Assert.Equal(1, r4.ExportedItems);
        Assert.Empty(r4.AlreadyOnShopee!);
    }

    [Fact]
    public async Task SoDaXuat_ChiGhiKhiLuotXong_KhoaTheoShopKey()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHasAt(T0.AddDays(-1));
        _fetchThrow = () => new HttpRequestException("Hub sập");
        await Assert.ThrowsAsync<MassUploadExportException>(() => Run(Request(Advanced) with { ShopeeShopId = TplShop }));
        Assert.Empty(await _store.FindExportedAsync(["seller-1"], null, [SkuOf(a)], []));   // lượt lỗi: không ghi sổ

        _fetchThrow = null;
        await Run(Request(Advanced) with { BatchId = "lot-2", ShopeeShopId = TplShop });
        Assert.Single(await _store.FindExportedAsync(["seller-1"], null, [SkuOf(a)], []));
        Assert.Empty(await _store.FindExportedAsync(["seller-2"], null, [SkuOf(a)], []));   // tài khoản khác, không cùng shop_id: không thấy
        Assert.Single(await _store.FindExportedAsync(["seller-2"], TplShop, [SkuOf(a)], []));  // cùng shop_id Shopee: thấy
    }

    /// <summary>Sổ chặn VĨNH VIỄN: ghi TRƯỚC khi file ra, và bất kỳ bước sau nào lỗi (chốt done…) thì file bị xoá VÀ sổ của lượt không còn dòng nào.</summary>
    [Fact]
    public async Task SoDaXuat_ChotLuotLoi_FileBiXoa_SoKhongCoDong()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHasAt(T0);
        await _store.ListBatchesAsync();                               // tạo schema
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
               { DataSource = Path.Combine(_dir, "upload.db"), Pooling = false }.ToString()))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            // Bước chốt "done" hỏng (đĩa đầy / khoá…): giả bằng trigger.
            cmd.CommandText = "CREATE TRIGGER chot_hong BEFORE UPDATE ON export_batch WHEN NEW.state = 'done' BEGIN SELECT RAISE(ABORT, 'chot hong'); END;";
            cmd.ExecuteNonQuery();
        }

        await Assert.ThrowsAnyAsync<Exception>(() => Run(Request(Advanced) with { ShopeeShopId = TplShop }));

        Assert.False(Directory.Exists(OutDir) && Directory.GetFiles(OutDir, "*.xlsx").Length > 0);
        Assert.Empty(await _store.FindExportedAsync(["seller-1"], TplShop, [SkuOf(a)], [a]));
    }

    [Fact]
    public async Task SoDaXuat_GhiSoLoi_CaLuotLoi_KhongCoFile_KhongCoSo()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHasAt(T0);
        await _store.ListBatchesAsync();
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
               { DataSource = Path.Combine(_dir, "upload.db"), Pooling = false }.ToString()))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER so_hong BEFORE INSERT ON exported_sku BEGIN SELECT RAISE(ABORT, 'so hong'); END;";
            cmd.ExecuteNonQuery();
        }

        var ex = await Assert.ThrowsAsync<MassUploadExportException>(() => Run(Request(Advanced) with { ShopeeShopId = TplShop }));

        Assert.Contains("Không ghi được sổ SKU đã xuất", ex.Message);
        Assert.False(Directory.Exists(OutDir) && Directory.GetFileSystemEntries(OutDir).Length > 0);   // không file, không thư mục tạm
        Assert.Equal(ExportBatchState.Failed, Assert.Single(await _store.ListBatchesAsync()).State);
        Assert.Empty(await _store.FindExportedAsync(["seller-1"], TplShop, [SkuOf(a)], [a]));
    }

    [Fact]
    public async Task SoDaXuat_MoveFileLoi_SoCuaLuotBiXoa()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHasAt(T0);
        // Chỗ file cuối đã có một THƯ MỤC cùng tên: File.Exists = false nên qua bước kiểm, File.Move ném IOException SAU khi sổ đã ghi.
        Directory.CreateDirectory(Path.Combine(OutDir, "Shop-Một_100009_20261117-000000_1.xlsx"));

        await Assert.ThrowsAsync<MassUploadExportException>(() => Run(Request(Advanced) with { ShopeeShopId = TplShop }));

        Assert.Empty(Directory.GetFiles(OutDir, "*.xlsx"));
        Assert.Empty(await _store.FindExportedAsync(["seller-1"], TplShop, [SkuOf(a)], [a]));
        Assert.Equal(0, await _store.CountExportedSkusOfBatchAsync("lot-1"));
    }

    // ── Xuất lại SP của lượt cũ (v7) ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task XuatLai_SpChiBiSoChan_NemLedgerBlocked_ChuaTaoLuot_ChuaGhiFile_GomMoiLuotKhop()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        ShopeeHasAt(T0.AddDays(-1));
        // lot-1 (thật): a + b, có file; lot-0 (cũ, không có dòng export_batch): a (một SKU nằm ở 2 lượt).
        await Run(Request(Advanced) with { ShopeeShopId = TplShop });
        await _store.RecordExportedSkusAsync("seller-1", null, "lot-0", [(SkuOf(a), a)], T0.AddDays(-2));
        _clock.Advance(TimeSpan.FromMinutes(1));
        ShopeeHasAt(T0);                                                                  // đồng bộ còn mới (không dừng vì "đồng bộ cũ")
        var batchesBefore = (await _store.ListBatchesAsync()).Count;
        var filesBefore = Directory.GetFiles(OutDir, "*.xlsx").Length;
        var fetchBefore = _fetchCalls;

        var ex = await Assert.ThrowsAsync<LedgerBlockedException>(() => Run(Request(Advanced) with { BatchId = "lot-2", ShopeeShopId = TplShop }));

        Assert.Equal(["lot-1", "lot-0"], ex.Batches.Select(x => x.BatchId));            // mới nhất trước; lot-0 không có dòng export_batch → xuống cuối
        var one = ex.Batches[0];
        Assert.Equal((2, 2, "Shop Một", 1, T0, OutDir), (one.BlockedItems, one.LedgerSkus, one.ShopLabel, one.Files, one.CreatedAt, one.OutputDir));
        var zero = ex.Batches[1];
        Assert.Equal((1, 1, "", 0, (DateTimeOffset?)null, (string?)null), (zero.BlockedItems, zero.LedgerSkus, zero.ShopLabel, zero.Files, zero.CreatedAt, zero.OutputDir));
        Assert.Equal(batchesBefore, (await _store.ListBatchesAsync()).Count);           // không tạo lượt
        Assert.Equal(filesBefore, Directory.GetFiles(OutDir, "*.xlsx").Length);          // không ghi file
        Assert.False(Directory.Exists(MassUploadExporter.StagingDirectory(OutDir, "lot-2")));
        Assert.Equal(fetchBefore, _fetchCalls);                                           // chưa lấy dữ liệu Hub cho lượt 2
    }

    [Fact]
    public async Task XuatLai_CoCoReplace_KhongNem_SpTrongSoVanBoNhuCu()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        ShopeeHasAt(T0.AddDays(-1));
        await _store.RecordExportedSkusAsync("seller-1", null, "lot-0", [(SkuOf(a), a)], T0.AddDays(-2));

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop, ReplaceLedgerBatches = true });

        Assert.Equal([SkuOf(b)], Skus(Assert.Single(r.Files)));
        Assert.Equal(a, Assert.Single(r.AlreadyOnShopee!).ItemId);
    }

    [Fact]
    public async Task XuatLai_SpThayTrenHub_KhongTinhVaoLuotCu_ChiSpChiBiSoChanMoiNem()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        // a có trên Hub VÀ trong sổ → Hub chặn (không hỏi); chưa có b trong sổ → không ném.
        ShopeeHasAt(T0.AddDays(-1), (SkuOf(a), 9, "live"));
        await _store.RecordExportedSkusAsync("seller-1", null, "lot-0", [(SkuOf(a), a)], T0.AddDays(-2));
        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop });
        Assert.Equal([SkuOf(b)], Skus(Assert.Single(r.Files)));
        Assert.Contains("đã có trên Shopee", Assert.Single(r.AlreadyOnShopee!).Text);

        // b nằm trong sổ ở lot-9 thì ném, và chỉ nêu lot-9 (lot-0 chỉ chặn a, mà a do Hub chặn).
        await _store.RecordExportedSkusAsync("seller-1", null, "lot-9", [(SkuOf(b), b)], T0.AddDays(-1));
        var ex = await Assert.ThrowsAsync<LedgerBlockedException>(() => Run(Request(Advanced) with { BatchId = "lot-3", ShopeeShopId = TplShop }));
        Assert.Equal(1, ex.Batches.Single(x => x.BatchId == "lot-9").BlockedItems);
        Assert.DoesNotContain(ex.Batches, x => x.BatchId == "lot-0");
    }

    [Fact]
    public async Task XuatLai_XuatCaSpDaCo_KhongNem()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHasAt(T0.AddDays(-1));
        await _store.RecordExportedSkusAsync("seller-1", null, "lot-0", [(SkuOf(a), a)], T0.AddDays(-2));

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop, ExportExistingOnShopee = true });

        Assert.Equal(1, r.ExportedItems);
    }

    [Fact]
    public async Task XuatLai_LuotXong_GhiDanhSachFile_DungDuongDanDaChuyenRa()
    {
        AddSource(Vong2Tang);
        AddSource(AoKhongBienThe);
        ShopeeHasAt(T0);

        var r = await Run(Request(Advanced, Basic) with { ShopeeShopId = TplShop });

        Assert.Equal(2, r.Files.Count);
        Assert.Equal(r.Files.Order(StringComparer.Ordinal), await _store.ListExportFilesOfBatchAsync("lot-1"));
        Assert.All(r.Files, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public async Task XuatLai_LuotLoiSauKhiChuyenFile_FileVaDanhSachDeuBiXoa()
    {
        AddSource(Vong2Tang);
        ShopeeHasAt(T0);
        await _store.ListBatchesAsync();
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
               { DataSource = Path.Combine(_dir, "upload.db"), Pooling = false }.ToString()))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER chot_hong BEFORE UPDATE ON export_batch WHEN NEW.state = 'done' BEGIN SELECT RAISE(ABORT, 'chot hong'); END;";
            cmd.ExecuteNonQuery();
        }

        await Assert.ThrowsAnyAsync<Exception>(() => Run(Request(Advanced) with { ShopeeShopId = TplShop }));

        Assert.Empty(Directory.GetFiles(OutDir, "*.xlsx"));
        Assert.Empty(await _store.ListExportFilesOfBatchAsync("lot-1"));
    }

    // ── Xem trước việc gỡ sổ của lượt ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GoSoCuaLuot_XemTruoc_DemSkuDaThayTrenShopee_SkuConOLuotKhac_SoThucSuDuocMo()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        var c = AddSource(AoKhongBienThe);
        ShopeeHasAt(T0.AddDays(-1));
        await Run(Request(Advanced, Basic) with { ShopeeShopId = TplShop });                 // lot-1: a, b, c vào sổ
        Assert.Equal(3, await _store.CountExportedSkusOfBatchAsync("lot-1"));
        // Lượt khác (cũ) cùng shop cũng đã xuất SKU của c.
        await _store.RecordExportedSkusAsync("seller-1", null, "lot-0", [(SkuOf(c), c)], T0.AddDays(-2));
        // Hub (đồng bộ SAU lượt) đã thấy SP của a; b, c chưa.
        _clock.Advance(TimeSpan.FromHours(1));
        ShopeeHasAt(T0.AddMinutes(30), (SkuOf(a), 9, "live"));

        var pv = await Exporter().PreviewUnblockBatchAsync("lot-1", TplShop, ["seller-1"], CancellationToken.None);

        Assert.Equal((3, 1, 1, 1), (pv.Total, pv.SeenOnShopee, pv.InOtherBatches, pv.Unblocked));   // chỉ b thực sự được mở chặn
        Assert.False(pv.NotSyncedSinceExport);
        Assert.Null(pv.HubError);
        Assert.Equal(3, await _store.CountExportedSkusOfBatchAsync("lot-1"));                       // xem trước không xoá gì
    }

    [Fact]
    public async Task GoSoCuaLuot_XemTruoc_ChuaDongBoSauLuot_HoacChuaDongBo_HoacHubLoi()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHasAt(T0.AddDays(-1));
        await Run(Request(Advanced) with { ShopeeShopId = TplShop });
        _clock.Advance(TimeSpan.FromHours(1));

        ShopeeHasAt(T0.AddMinutes(-5));                                                     // đồng bộ cuối SỚM hơn giờ tạo lượt
        Assert.True((await Exporter().PreviewUnblockBatchAsync("lot-1", TplShop, ["seller-1"], CancellationToken.None)).NotSyncedSinceExport);

        _shopee = (_, _, _) => Task.FromResult(new SellerShopBySkuResponse(false, null, []));    // chưa đồng bộ lần nào
        Assert.True((await Exporter().PreviewUnblockBatchAsync("lot-1", TplShop, ["seller-1"], CancellationToken.None)).NotSyncedSinceExport);

        _shopee = (_, _, _) => throw new HttpRequestException("503");
        var err = await Exporter().PreviewUnblockBatchAsync("lot-1", TplShop, ["seller-1"], CancellationToken.None);
        Assert.Equal(("503", 1, 0), (err.HubError, err.Unblocked, err.SeenOnShopee));      // Hub lỗi: không biết đã thấy gì → coi chưa thấy, kèm lỗi

        // shop_id lấy từ chính sổ của lượt khi chỗ gọi không biết.
        ShopeeHasAt(T0.AddHours(1), (SkuOf(a), 9, "live"));
        var fromLedger = await Exporter().PreviewUnblockBatchAsync("lot-1", null, ["seller-1"], CancellationToken.None);
        Assert.Equal((TplShop, 1), (fromLedger.ShopId, fromLedger.SeenOnShopee));
    }

    [Fact]
    public async Task SoDaXuat_TraKhongPhanBietHoaThuong_TheoItemId_TheoTaiKhoanCungShop()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        var c = AddSource(AoKhongBienThe, sku: "n0027");             // SKU nguồn chữ thường
        ShopeeHasAt(T0);
        // Sổ của tài khoản KHÁC cùng gắn shop này (ShopKey khác, không ghi shop_id): SKU ghi chữ thường; SP b ghi SKU khác nhưng cùng itemId.
        await _store.RecordExportedSkusAsync("tk-khac", null, "cu-1", [(SkuOf(a).ToLowerInvariant(), 1), ("ZZZ", b)], T0.AddDays(-1));
        // Sổ ghi shop_id Shopee (tài khoản nào cũng được).
        await _store.RecordExportedSkusAsync("tk-thu-ba", TplShop, "cu-2", [(" N0027 ", 2)], T0.AddDays(-1));

        var r = await Run(Request(Advanced, Basic) with { ShopeeShopId = TplShop, ShopKeysOfShopeeShop = ["tk-khac"], ReplaceLedgerBatches = true, AllowDuplicateLinks = false });

        Assert.Empty(r.Files);
        Assert.Equal([a, b, c], r.AlreadyOnShopee!.Select(n => n.ItemId).Order());
        Assert.All(r.AlreadyOnShopee!, n => Assert.Contains("đã xuất ở lượt cu-", n.Text));
    }

    [Fact]
    public async Task DemTruocSpDaCo_TheoHubVaSo_KhongXuatGi()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        AddSource(AoKhongBienThe);
        ShopeeHas((SkuOf(a), 1, "live"));
        await _store.RecordExportedSkusAsync("seller-1", null, "cu", [(SkuOf(b), b)], T0.AddDays(-1));

        var p = await Exporter().CountExistingOnShopeeAsync(Request(Advanced) with { ShopeeShopId = TplShop }, CancellationToken.None);

        Assert.Equal((2, 3, (string?)null), (p.Count, p.SourceItems, p.HubError));
        Assert.Empty(await _store.ListBatchesAsync());
        Assert.False(Directory.Exists(OutDir));
        _shopee = (_, _, _) => throw new HttpRequestException("503");
        var p2 = await Exporter().CountExistingOnShopeeAsync(Request(Advanced) with { ShopeeShopId = TplShop }, CancellationToken.None);
        Assert.Equal((1, "503"), (p2.Count, p2.HubError));       // Hub lỗi: chỉ theo sổ
    }

    [Fact]
    public async Task ChongTrung_SpDaMatKhoiTabDaQuet_VanCoiLaDaCo_BaoRo()
    {
        var a = AddSource(Vong2Tang);
        ShopeeHas((SkuOf(a), 77, "gone"));

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop });

        Assert.Empty(r.Files);
        var note = Assert.Single(r.AlreadyOnShopee!).Text;
        Assert.Contains("không còn ở các tab đã quét (có thể đang Vi phạm/Đã ẩn hoặc đã xoá)", note);
        Assert.Contains("kiểm trên Seller Centre rồi đồng bộ lại", note);
        Assert.Contains("sẽ xuất cả mọi SP đã có khác trong dải dòng", note);
        Assert.Contains(r.Notices, n => n.Contains("(1 không còn ở các tab đã quét)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChongTrung_SkuKhongPhanBietHoaThuong_N0027Ba_SkuChuThuong()
    {
        AddSource(Vong2Tang, sku: "N0027");
        var b = AddSource(VongMotaAnh, sku: "b24527");                 // SKU chữ thường trong file nguồn
        ShopeeHas(("N0027", 1, "live"), ("n0027 ", 2, "draft"), ("N0027", 3, "gone"), ("B24527", 4, "live"));

        var r = await Run(Request(Advanced) with { ShopeeShopId = TplShop });

        Assert.Empty(r.Files);
        Assert.Equal(2, r.AlreadyOnShopee!.Count);
        Assert.Contains("(3 SP cùng SKU trên shop)", r.AlreadyOnShopee![0].Text);
        Assert.Contains("id 4", r.AlreadyOnShopee!.Single(n => n.ItemId == b).Text);
    }

    [Fact]
    public async Task MauKhacShopShopeeDangGan_DungLai_XacNhanThiXuatKemGhiChu()
    {
        AddSource(Vong2Tang);
        ShopeeHas();
        var templateShop = TemplateSchema.Load(TemplatePath(Advanced)).ShopId;
        Assert.False(string.IsNullOrEmpty(templateShop));

        var ex = await Assert.ThrowsAsync<TemplateShopeeShopMismatchException>(() => Run(Request(Advanced) with { ShopeeShopId = 123 }));
        Assert.Equal((templateShop, 123L), (ex.TemplateShopId, ex.LinkedShopId));
        Assert.Equal(0, _fetchCalls);
        Assert.Empty(await _store.ListBatchesAsync());

        var r = await Run(Request(Advanced) with { ShopeeShopId = 123, AllowTemplateShopeeShopMismatch = true });
        Assert.Equal(1, r.ExportedItems);
        Assert.Contains(r.Notices, n => n.Contains($"File mẫu của shop_id {templateShop}", StringComparison.Ordinal));
    }

    // ── GĐ8d: dữ liệu đã sửa từ Excel nguồn ─────────────────────────────────────────────────────────────────────────

    private const string EditedName = "Vòng tay bạc nữ đã sửa tên từ file Excel nguồn";
    private static readonly string EditedDescription = "Mô tả đã sửa từ file Excel nguồn: " + MassUploadTestData.LongText(150);

    /// <summary>(SKU cha, giá trị) của cột <paramref name="code"/> theo thứ tự dòng của file xuất.</summary>
    private static List<(string Sku, string Value)> Column(string xlsx, string code)
    {
        var schema = TemplateSchema.Load(xlsx);
        Assert.True(schema.TryGetColumn(MassUploadMapper.ColParentSku, out var sku));
        Assert.True(schema.TryGetColumn(code, out var col));
        return ReadSheet(xlsx, TemplateSchema.MainSheetName).Where(r => r.Key >= TemplateSchema.DataStartRow).OrderBy(r => r.Key)
            .Select(r => (r.Value.TryGetValue(sku.Letter, out var s) ? s.Value : "", r.Value.TryGetValue(col.Letter, out var c) ? c.Value : ""))
            .ToList();
    }

    private static List<long> PricesOf(string xlsx, string sku) =>
        Column(xlsx, MassUploadMapper.ColPrice).Where(x => x.Sku == sku).Select(x => long.Parse(x.Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();

    private static ExportRowEdit Edit(string? name = null, string? desc = null, long? sell = null, long? original = null, string? problem = null) =>
        new(name, desc, sell is { } s ? new ExportRowPrice(s, original) : null, problem);

    [Fact]
    public async Task DuLieuSua_TenMoTaGiaTuExcel_VaoFileXuat_GiaCongChenhTungPhanLoai_SpOTrongGiuDuLieuCao_BaoCaoDem()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        _editSheet = new ExportEditSheet(true, true, true, true, true);
        var baseline = await Run(Request(Advanced));                       // lượt đối chứng: chưa có dữ liệu sửa
        var baseFile = Assert.Single(baseline.Files);
        Assert.Equal(new ExportEditReport(2, 0, 0, 0, 0), baseline.EditReport);
        _clock.Advance(TimeSpan.FromMinutes(1));

        _rows[0] = _rows[0] with { Edit = Edit(EditedName, EditedDescription, sell: 350_000, original: 200_000) };   // chênh +150.000
        _rows[1] = _rows[1] with { Edit = Edit() };                                                                   // mọi ô rỗng
        var r = await Run(Request(Advanced) with { BatchId = "lot-2" });

        var file = Assert.Single(r.Files);
        var skuA = SkuOf(a);
        var skuB = SkuOf(b);
        Assert.All(Column(file, MassUploadMapper.ColName).Where(x => x.Sku == skuA), x => Assert.Equal(EditedName, x.Value));
        Assert.All(Column(file, MassUploadMapper.ColDescription).Where(x => x.Sku == skuA), x => Assert.Equal(EditedDescription, x.Value));
        var basePricesA = PricesOf(baseFile, skuA);
        Assert.Equal(basePricesA.Count, PricesOf(file, skuA).Count);
        Assert.Equal(basePricesA.Select(p => p + 150_000), PricesOf(file, skuA));               // từng phân loại cộng chênh, giữ chênh lệch giữa chúng
        Assert.True(basePricesA.Distinct().Count() > 1);                                         // fixture thật có nhiều giá → test có nghĩa
        // SP b: ô rỗng → y hệt lượt đối chứng (tên, mô tả, giá cào).
        foreach (var code in new[] { MassUploadMapper.ColName, MassUploadMapper.ColDescription, MassUploadMapper.ColPrice })
            Assert.Equal(Column(baseFile, code).Where(x => x.Sku == skuB), Column(file, code).Where(x => x.Sku == skuB));
        Assert.Equal(new ExportEditReport(2, 1, 1, 1, 1), r.EditReport);
        Assert.Equal((1, 1, 1, 1), (r.EditReport!.NameFallback, r.EditReport.DescriptionFallback, r.EditReport.PriceFallback, r.EditReport.FallbackProducts));
        Assert.Empty(r.EditNotes!);
        Assert.Equal(["1 SP để trống giá bán → dùng giá cào."], r.Notices);   // SP b: ô giá bán rỗng, chỉ MỘT dòng gom cho cả lượt
    }

    [Fact]
    public async Task DuLieuSua_ChiGiaBan_MoiPhanLoaiBangGiaBan()
    {
        var a = AddSource(Vong2Tang);
        _editSheet = new ExportEditSheet(true, true, true, true, false);
        _rows[0] = _rows[0] with { Edit = Edit(sell: 299_000) };

        var r = await Run(Request(Advanced));

        var prices = PricesOf(Assert.Single(r.Files), SkuOf(a));
        Assert.NotEmpty(prices);
        Assert.All(prices, p => Assert.Equal(299_000, p));
        Assert.Equal(new ExportEditReport(1, 0, 0, 1, 0), r.EditReport);
    }

    [Fact]
    public async Task DuLieuSua_GiaKepVaGiaSai_CanhBaoTheoSp_SpBiMapperBoKhongTinhVaoBaoCao()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        var c = AddSource(Na4Model);                                       // ngành 100637: không có mẫu → không xuất
        var baseline = await Run(Request(Advanced));                       // giá cào của a
        _clock.Advance(TimeSpan.FromMinutes(1));
        _editSheet = new ExportEditSheet(true, true, true, true, true);
        _rows[0] = _rows[0] with { Edit = Edit(sell: 2_000, original: 900_000_000) };                              // chênh âm cực lớn → model ra < 1.000
        _rows[1] = _rows[1] with { Edit = Edit(name: "Áo", sell: 300_000, original: 100_000) };                    // tên sửa < 10 ký tự → mapper bỏ SP
        _rows[2] = _rows[2] with { Edit = Edit(problem: "giá bán ở file nguồn không đọc được → dùng giá cào") };

        var r = await Run(Request(Advanced) with { BatchId = "lot-2" });

        Assert.Equal(1, r.ExportedItems);
        Assert.Equal(new ExportEditReport(1, 0, 0, 0, 0), r.EditReport);   // chỉ SP a đã vào file; giá Excel KHÔNG dùng → không đếm
        var note = Assert.Single(r.EditNotes!);
        Assert.Equal((a, _rows[0].ExcelRow), (note.ItemId, note.ExcelRow));
        Assert.Contains("dưới 1000", note.Text);
        Assert.Contains("dùng giá cào", note.Text);
        Assert.Equal(PricesOf(baseline.Files[0], SkuOf(a)), PricesOf(Assert.Single(r.Files), SkuOf(a)));   // giá cào nguyên vẹn, không bị kẹp lên 1.000
        var skip = Assert.Single(r.Skipped);
        Assert.Equal(b, skip.ItemId);
        Assert.Contains("tên SP dưới 10 ký tự", skip.Text);
        Assert.Contains($"tên lấy từ cột \"Tên sp đã sửa\" ở dòng {_rows[1].ExcelRow} của file nguồn", skip.Text);
        Assert.Equal([c], r.MissingTemplates.SelectMany(m => m.Items).Select(i => i.ItemId));
    }

    [Fact]
    public async Task DuLieuSua_GiaTren120Trieu_KepVeTran_ConTinhLaGiaTuExcel_CanhBao()
    {
        var a = AddSource(Vong2Tang);
        _editSheet = new ExportEditSheet(true, true, true, true, true);
        _rows[0] = _rows[0] with { Edit = Edit(sell: 500_000_000, original: 100_000) };

        var r = await Run(Request(Advanced));

        Assert.All(PricesOf(Assert.Single(r.Files), SkuOf(a)), p => Assert.Equal(120_000_000, p));
        Assert.Equal(new ExportEditReport(1, 0, 0, 1, 0), r.EditReport);
        Assert.Contains("vượt 120000000", Assert.Single(r.EditNotes!).Text);
    }

    [Fact]
    public async Task DuLieuSua_MoTaExcelQuaNganLamSpBiBo_CauLoiNeuCotVaDong()
    {
        var a = AddSource(Vong2Tang, title: "Vòng tay bạc");               // tên cào ngắn → mô tả ghép thêm vẫn dưới 100
        _editSheet = new ExportEditSheet(true, true, true, true, true);
        _rows[0] = _rows[0] with { Edit = Edit(desc: ".") };

        var r = await Run(Request(Advanced));

        Assert.Empty(r.Files);
        var skip = Assert.Single(r.Skipped);
        Assert.Equal(a, skip.ItemId);
        Assert.Contains($"mô tả lấy từ cột \"Mô tả sản phẩm\" ở dòng {_rows[0].ExcelRow} của file nguồn", skip.Text);
        Assert.Contains("mô tả dưới 100 ký tự", skip.Text);
    }

    [Fact]
    public async Task DuLieuSua_TenMoTaChiCoKyTuKhongHopLe_QuayVeChuCao_CanhBaoTheoSp_KhongDemLaTuExcel()
    {
        AddSource(Vong2Tang);
        _editSheet = new ExportEditSheet(true, true, true, true, true);
        _rows[0] = _rows[0] with { Edit = Edit(name: "\u0001", desc: "\u0002") };

        var r = await Run(Request(Advanced));

        Assert.Equal(new ExportEditReport(1, 0, 0, 0, 0), r.EditReport);
        Assert.Equal(2, r.EditNotes!.Count);
        Assert.Contains(r.EditNotes!, n => n.Text.Contains("\"Tên sp đã sửa\"") && n.Text.Contains("dùng tên cào"));
    }

    [Fact]
    public async Task DuLieuSua_CauGomGiaBanTrong_ChiDemORong_KhongDemGiaSaiKhongDemGiaRoiVeCao_KhongBaoKhiKhongCoCotGiaBan()
    {
        var a = AddSource(Vong2Tang);            // ô giá bán rỗng
        var b = AddSource(VongMotaAnh);          // giá sai (cảnh báo riêng)
        var c = AddSource(Na4Model);             // giá Excel hợp lệ
        var d = AddSource(AoKhongBienThe);       // giá Excel không dùng được: model ra dưới sàn
        _editSheet = new ExportEditSheet(true, true, true, true, true);
        _rows[0] = _rows[0] with { Edit = Edit() };
        _rows[1] = _rows[1] with { Edit = Edit(problem: "giá bán \"abc\" ở file nguồn không đọc được → dùng giá cào") };
        _rows[2] = _rows[2] with { Edit = Edit(sell: 300_000, original: 100_000) };
        _rows[3] = _rows[3] with { Edit = Edit(sell: 2_000, original: 900_000_000) };

        var r = await Run(Request(Advanced, Basic));

        Assert.Equal(4, r.ExportedItems);
        Assert.Equal(["1 SP để trống giá bán → dùng giá cào."], r.Notices.Where(n => n.Contains("để trống giá bán", StringComparison.Ordinal)));
        Assert.Equal(2, r.EditNotes!.Count);                                // b (giá sai) và d (dưới sàn); a không có cảnh báo
        Assert.Equal(new ExportEditReport(4, 0, 0, 1, 0), r.EditReport);
        _ = (a, b, c, d);

        // Sheet không có cột giá bán: ô giá "rỗng" của mọi SP không phải là "để trống" — không có câu gom.
        _clock.Advance(TimeSpan.FromMinutes(1));
        _editSheet = new ExportEditSheet(true, true, true, false, false);
        _rows[2] = _rows[2] with { Edit = Edit() };
        var noSell = await Run(Request(Advanced, Basic) with { BatchId = "lot-2" });
        Assert.DoesNotContain(noSell.Notices, n => n.Contains("để trống giá bán", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DuLieuSua_HaiCotGiaBanTrongSheet_DungLuot_NeuTenCot_ChuaTaoLuotChuaGhiFile()
    {
        var a = AddSource(Vong2Tang);
        var listing = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        var path = Path.Combine(_dir, "nguon-trung-cot.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Shop Một");
            string[] headers = ["link sp", "giá gốc", "giá bán", "SKU", "Giá bán (giá gốc +150k)"];
            for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];
            ws.Cell(2, 1).Value = $"https://shopee.vn/sp-i.{listing.ShopId}.{a}";
            ws.Cell(2, 4).Value = SkuOf(a);
            wb.SaveAs(path);
        }
        _realSource = true;

        var ex = await Assert.ThrowsAsync<MassUploadExportException>(() => Run(Request(Advanced) with { WorkbookPath = path, Sheet = "Shop Một" }));

        Assert.Contains("\"giá bán\"", ex.Message);
        Assert.Contains("\"Giá bán (giá gốc +150k)\"", ex.Message);
        Assert.Empty(await _store.ListBatchesAsync());
        Assert.False(Directory.Exists(OutDir) && Directory.GetFileSystemEntries(OutDir).Length > 0);
    }

    [Fact]
    public async Task DuLieuSua_AllFromExcel_CanDuCaTenMoTaGia()
    {
        AddSource(Vong2Tang);
        AddSource(VongMotaAnh);
        _editSheet = new ExportEditSheet(true, true, true, true, true);
        _rows[0] = _rows[0] with { Edit = Edit(EditedName, null, sell: 350_000, original: 200_000) };             // tên + giá, không mô tả
        _rows[1] = _rows[1] with { Edit = Edit(EditedName, EditedDescription, sell: 350_000, original: 200_000) };   // đủ ba

        var r = await Run(Request(Advanced));

        Assert.Equal(new ExportEditReport(2, 2, 1, 2, 1), r.EditReport);
    }

    [Fact]
    public async Task DuLieuSua_GiaBanRongHoacSai_DungGiaCao_CanhBaoGhiRoDong()
    {
        var a = AddSource(Vong2Tang);
        var baseline = await Run(Request(Advanced));                       // nguồn chưa có cột sửa → không báo cáo
        Assert.Null(baseline.EditReport);
        Assert.Null(baseline.EditNotes);
        _clock.Advance(TimeSpan.FromMinutes(1));
        _editSheet = new ExportEditSheet(true, true, true, true, true);
        _rows[0] = _rows[0] with { Edit = Edit(problem: "giá bán \"liên hệ\" ở file nguồn không đọc được → dùng giá cào") };

        var r = await Run(Request(Advanced) with { BatchId = "lot-2" });

        Assert.Equal(PricesOf(baseline.Files[0], SkuOf(a)), PricesOf(r.Files[0], SkuOf(a)));
        var note = Assert.Single(r.EditNotes!);
        Assert.Contains("\"liên hệ\"", note.Text);
        Assert.Equal(new ExportEditReport(1, 0, 0, 0, 0), r.EditReport);
    }

    [Fact]
    public async Task DuLieuSua_OTenMoTaGiaBanRong_KhongCanhBaoTungSp_ChiDem_MotDongGomChoCaLuot()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        var baseline = await Run(Request(Advanced));
        _clock.Advance(TimeSpan.FromMinutes(1));
        _editSheet = new ExportEditSheet(true, true, true, true, true);
        // Cả hai SP: tên, mô tả, giá bán rỗng (user không sửa). Dòng của a có giá gốc nhưng giá bán rỗng.
        _rows[0] = _rows[0] with { Edit = new ExportRowEdit(null, null, null, null) };
        _rows[1] = _rows[1] with { Edit = new ExportRowEdit(null, null, null, null) };

        var r = await Run(Request(Advanced) with { BatchId = "lot-2" });

        Assert.Equal(2, r.ExportedItems);
        Assert.Empty(r.EditNotes!);                                                    // không cảnh báo theo từng SP
        Assert.Empty(r.Warnings.Where(w => w.Text.Contains("giá bán", StringComparison.Ordinal)));
        Assert.Equal(["2 SP để trống giá bán → dùng giá cào."], r.Notices);            // một dòng gom
        Assert.Equal(new ExportEditReport(2, 0, 0, 0, 0), r.EditReport);              // vẫn đếm vào "rơi về dữ liệu cào"
        Assert.Equal(PricesOf(baseline.Files[0], SkuOf(a)), PricesOf(r.Files[0], SkuOf(a)));
        Assert.Equal(PricesOf(baseline.Files[0], SkuOf(b)), PricesOf(r.Files[0], SkuOf(b)));
    }

    [Fact]
    public async Task DuLieuSua_ThieuCot_BaoMotLanChoCaLuot()
    {
        AddSource(Vong2Tang);
        AddSource(VongMotaAnh);
        _editSheet = new ExportEditSheet(true, false, false, true, false);

        var r = await Run(Request(Advanced));

        Assert.Equal(2, r.ExportedItems);
        var missing = Assert.Single(r.Notices, n => n.Contains("thiếu cột", StringComparison.Ordinal));
        Assert.Contains("\"Tên sp đã sửa\" (tên), \"Mô tả sản phẩm\" (mô tả)", missing);
        Assert.Single(r.Notices, n => n.Contains("mọi phân loại lấy đúng giá bán", StringComparison.Ordinal));
        Assert.Equal(new ExportEditReport(2, 0, 0, 0, 0), r.EditReport);
    }

    [Fact]
    public async Task DuLieuSua_DocThatTuFileExcel_TenMoTaGia_DungDongCuaSp_TrungDongDungDongDau()
    {
        var a = AddSource(Vong2Tang);
        var b = AddSource(VongMotaAnh);
        var listingA = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        var listingB = ShopeeListingReader.Read(HarvestTestData.Fixture(VongMotaAnh));
        var baseline = await Run(Request(Advanced));
        var baseFile = Assert.Single(baseline.Files);
        _clock.Advance(TimeSpan.FromMinutes(1));

        var path = Path.Combine(_dir, "nguon-that.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Shop Một");
            string[] headers = ["link sp", "giá gốc", "Giá bán (giá gốc +150k)", "SKU", "Tên sp", "Tên SP đã sửa", "Mô tả sản phẩm"];
            for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];
            // Dòng 2: SP b — chỉ giá (chữ kiểu Việt), tên / mô tả rỗng.
            ws.Cell(2, 1).Value = $"https://shopee.vn/sp-i.{listingB.ShopId}.{b}";
            ws.Cell(2, 2).Value = "100.000đ";
            ws.Cell(2, 3).Value = "250k";
            ws.Cell(2, 4).Value = SkuOf(b);
            // Dòng 3: SP a — số Excel + tên + mô tả.
            ws.Cell(3, 1).Value = $"https://shopee.vn/sp-i.{listingA.ShopId}.{a}";
            ws.Cell(3, 2).Value = 200000;
            ws.Cell(3, 3).Value = 350000;
            ws.Cell(3, 4).Value = SkuOf(a);
            ws.Cell(3, 5).Value = "tên gốc không dùng";
            ws.Cell(3, 6).Value = EditedName;
            ws.Cell(3, 7).Value = EditedDescription;
            // Dòng 4: lại SP a (trùng dòng) với dữ liệu khác → bị bỏ, dùng dòng 3.
            ws.Cell(4, 1).Value = $"https://shopee.vn/product/{listingA.ShopId}/{a}";
            ws.Cell(4, 3).Value = 999000;
            ws.Cell(4, 4).Value = SkuOf(a);
            ws.Cell(4, 6).Value = "tên của dòng trùng, không được dùng";
            wb.SaveAs(path);
        }
        _realSource = true;

        var r = await Run(Request(Advanced) with { WorkbookPath = path, Sheet = "Shop Một", BatchId = "lot-2", AllowDuplicateLinks = false });

        var file = Assert.Single(r.Files);
        Assert.Equal(2, r.ExportedItems);
        Assert.Equal(1, r.DuplicateRows);
        Assert.Empty(r.Notices);
        Assert.All(Column(file, MassUploadMapper.ColName).Where(x => x.Sku == SkuOf(a)), x => Assert.Equal(EditedName, x.Value));
        Assert.All(Column(file, MassUploadMapper.ColDescription).Where(x => x.Sku == SkuOf(a)), x => Assert.Equal(EditedDescription, x.Value));
        Assert.Equal(PricesOf(baseFile, SkuOf(a)).Select(p => p + 150_000), PricesOf(file, SkuOf(a)));         // 350.000 − 200.000
        Assert.Equal(PricesOf(baseFile, SkuOf(b)).Select(p => p + 150_000), PricesOf(file, SkuOf(b)));         // 250k − 100.000đ
        foreach (var code in new[] { MassUploadMapper.ColName, MassUploadMapper.ColDescription })
            Assert.Equal(Column(baseFile, code).Where(x => x.Sku == SkuOf(b)), Column(file, code).Where(x => x.Sku == SkuOf(b)));
        Assert.Equal(new ExportEditReport(2, 1, 1, 2, 1), r.EditReport);
        Assert.Empty(r.EditNotes!);
    }

    // ─────────────── mẫu dùng chung (IgnoreTemplateShopId) + nguồn đọc sẵn (PreloadedSource / ReadManyAsync) ───────────────

    [Fact]
    public async Task MauDungChung_KhongBaoLechD2_KhongLuuD2VaoSo_ChongTrungTheoShopDangGan()
    {
        var a = AddSource(Vong2Tang);
        var asked = new List<long>();
        var exporter = new MassUploadExporter(_store, _worker,
            (ids, _) => Task.FromResult<IReadOnlyList<HarvestedItemData>>(ids.Where(_hubData.ContainsKey).Select(i => _hubData[i]).ToList()),
            (_, _, _, _, _) => Task.FromResult(new ExportSource(_rows.ToList(), [], 0, _rows.Count)),
            () => _clock.Now, _options,
            shopeeExisting: (shopId, _, _) =>
            {
                asked.Add(shopId);
                return Task.FromResult(new SellerShopBySkuResponse(true, T0, []));
            });

        // Mẫu Advanced có ô D2 = 214522044, nhưng shop đang gắn shop_id = 999999 → mẫu chung KHÔNG báo lệch D2 và hỏi Hub đúng 999999.
        var req = Request(Advanced) with { ShopeeShopId = 999999, IgnoreTemplateShopId = true };
        var r = await exporter.RunAsync(req, null, CancellationToken.None);

        Assert.Equal(1, r.ExportedItems);
        Assert.Equal([999999], asked);
        Assert.DoesNotContain(r.Notices, n => n.Contains("ô D2", StringComparison.Ordinal));
        Assert.Null(await _store.GetLastTemplateShopIdAsync(req.ShopKey));
    }

    [Fact]
    public async Task MauDungChung_ShopChuaGanShopId_TuyetDoiKhongLayD2LamShopIdChongTrung()
    {
        AddSource(Vong2Tang);
        var asked = new List<long>();
        var exporter = new MassUploadExporter(_store, _worker,
            (ids, _) => Task.FromResult<IReadOnlyList<HarvestedItemData>>(ids.Where(_hubData.ContainsKey).Select(i => _hubData[i]).ToList()),
            (_, _, _, _, _) => Task.FromResult(new ExportSource(_rows.ToList(), [], 0, _rows.Count)),
            () => _clock.Now, _options,
            shopeeExisting: (shopId, _, _) =>
            {
                asked.Add(shopId);
                return Task.FromResult(new SellerShopBySkuResponse(true, T0, []));
            });

        // Shop chưa gắn ShopeeShopId: với mẫu chung (IgnoreTemplateShopId=true), TUYỆT ĐỐI không được rơi về D2 (214522044) của mẫu!
        var req = Request(Advanced) with { ShopeeShopId = null, IgnoreTemplateShopId = true };
        var ex = await Assert.ThrowsAsync<ShopeeShopNotReadyException>(() => exporter.RunAsync(req, null, CancellationToken.None));

        Assert.Equal(ShopeeShopNotReadyKind.NotLinked, ex.Kind);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task NguonDocSan_PreloadedSource_KhongGoiDocFileLai()
    {
        AddSource(Vong2Tang);
        var readCalls = 0;
        var exporter = new MassUploadExporter(_store, _worker,
            (ids, _) => Task.FromResult<IReadOnlyList<HarvestedItemData>>(ids.Where(_hubData.ContainsKey).Select(i => _hubData[i]).ToList()),
            (_, _, _, _, _) => { readCalls++; throw new InvalidOperationException("không được gọi đọc lại đĩa"); },
            () => _clock.Now, _options);

        var preloaded = new ExportSource(_rows.ToList(), [], 0, _rows.Count);
        var r = await exporter.RunAsync(Request(Advanced) with { PreloadedSource = preloaded }, null, CancellationToken.None);

        Assert.Equal(0, readCalls);
        Assert.Equal(1, r.ExportedItems);
        Assert.Single(r.Files);
    }

    [Fact]
    public async Task ReadManyAsync_DocNhieuSheetTrongMotLanMo_SheetLoiKhongLamHongSheetKhac()
    {
        var path = Path.Combine(_dir, "nhieu-shop.xlsx");
        using (var wb = new XLWorkbook())
        {
            var s1 = wb.AddWorksheet("shop9x.store");
            s1.Cell(1, 1).Value = "link sp";
            s1.Cell(1, 2).Value = "SKU";
            s1.Cell(2, 1).Value = "https://shopee.vn/sp-i.11.222";
            s1.Cell(2, 2).Value = "B10001";

            var s2 = wb.AddWorksheet("Delica Store");
            s2.Cell(1, 1).Value = "link sp";
            s2.Cell(1, 2).Value = "SKU";
            s2.Cell(2, 1).Value = "https://shopee.vn/sp-i.33.444";
            s2.Cell(2, 2).Value = "B10002";

            var bad = wb.AddWorksheet("ThieuSku");
            bad.Cell(1, 1).Value = "link sp";
            bad.Cell(1, 2).Value = "Giá";
            bad.Cell(2, 1).Value = "https://shopee.vn/sp-i.55.666";
            bad.Cell(2, 2).Value = 100000;

            wb.SaveAs(path);
        }

        var map = await ExportSourceReader.ReadManyAsync(path, ["shop9x.store", "Delica Store", "ThieuSku", "KhongTonTai"], 0, 0, CancellationToken.None);

        Assert.Equal(4, map.Count);
        Assert.Null(map["shop9x.store"].Error);
        Assert.Equal(222, Assert.Single(map["shop9x.store"].Source!.Items).ItemId);
        Assert.Null(map["Delica Store"].Error);
        Assert.Equal(444, Assert.Single(map["Delica Store"].Source!.Items).ItemId);
        Assert.NotNull(map["ThieuSku"].Error);
        Assert.Null(map["ThieuSku"].Source);
        Assert.NotNull(map["KhongTonTai"].Error);
        Assert.Null(map["KhongTonTai"].Source);
    }

    // ─────────────── Xuất dòng trùng link (mặc định bật): tự gắn chữ cái SKU + MD5 ảnh riêng từng dòng ───────────────

    [Fact]
    public void DocNguon_TrungLinkTrungSku_TuGanChuCai_BoQuaSkuDaCo_VaQuaZLenAA()
    {
        Assert.Equal("A", ExportSourceReader.LetterSuffix(0));
        Assert.Equal("Z", ExportSourceReader.LetterSuffix(25));
        Assert.Equal("AA", ExportSourceReader.LetterSuffix(26));
        Assert.Equal("AB", ExportSourceReader.LetterSuffix(27));

        var s = ExportSourceReader.FromRange(Range(
            (2, "https://shopee.vn/a-i.1.100", "12345X"),
            (3, "https://shopee.vn/product/1/100", "12345X"),  // trùng SKU → 12345XA đã bị dòng 5 chiếm → nhảy sang 12345XB
            (4, "https://shopee.vn/product/1/100", "12345X"),  // trùng SKU → 12345XC
            (5, "https://shopee.vn/b-i.1.200", "12345XA"),     // giữ nguyên SKU gốc của dòng 5
            (6, "https://shopee.vn/product/1/100", "99999Y")), "SKU"); // cùng link nhưng SKU đã khác → giữ nguyên

        Assert.Equal(0, s.DuplicateRows);
        Assert.Empty(s.SkuConflicts!);
        Assert.Equal([(2, 100L, "12345X", 0), (3, 100L, "12345XB", 1), (4, 100L, "12345XC", 2), (5, 200L, "12345XA", 0), (6, 100L, "99999Y", 3)],
            s.Items.Select(i => (i.ExcelRow, i.ItemId, i.Sku, i.DuplicateIndex)));
        Assert.Equal(2, s.SkuWarnings!.Count);
        Assert.Contains("12345XB", s.SkuWarnings![0].Text);
        Assert.Contains("12345XC", s.SkuWarnings![1].Text);
    }

    [Fact]
    public async Task XuatBaDongTrungLink_RaDuBaSp_KhacSku_KhacTenGia_VaKhacUrlAnhHub()
    {
        var a = AddSource(Vong2Tang);
        var listingA = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        var path = Path.Combine(_dir, "ba-dong-trung.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Shop Một");
            string[] headers = ["link sp", "giá gốc", "giá bán", "SKU", "Tên sp đã sửa", "Mô tả sản phẩm"];
            for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];
            var rows = new[]
            {
                (2, "12345X", "Vòng tay bạc dòng 1 đã sửa tên chuẩn đẹp", 200000, 300000),
                (3, "12345X", "Vòng tay bạc dòng 2 đã sửa tên khác biệt", 200000, 350000),
                (4, "12345X", "Vòng tay bạc dòng 3 đã sửa tên riêng biệt", 200000, 400000),
            };
            foreach (var (rNo, sku, title, orig, sell) in rows)
            {
                ws.Cell(rNo, 1).Value = $"https://shopee.vn/sp-i.{listingA.ShopId}.{a}";
                ws.Cell(rNo, 2).Value = orig;
                ws.Cell(rNo, 3).Value = sell;
                ws.Cell(rNo, 4).Value = sku;
                ws.Cell(rNo, 5).Value = title;
                ws.Cell(rNo, 6).Value = new string('m', 120) + " dòng " + rNo;
            }
            wb.SaveAs(path);
        }
        _realSource = true;
        var batchCalls = new List<IReadOnlyList<(string ShopKey, IReadOnlyList<string> Ids)>>();
        var exporter = new MassUploadExporter(_store, _worker,
            (ids, _) => Task.FromResult<IReadOnlyList<HarvestedItemData>>(ids.Where(_hubData.ContainsKey).Select(i => _hubData[i]).ToList()),
            null, () => _clock.Now, _options,
            hubLinks: (shop, ids, _) => Task.FromResult(new HubImageLinks(
                ids.ToDictionary(id => id, id => HubBase + Uri.EscapeDataString(shop) + "-" + id + ".jpg"), [])),
            hubLinksBatch: (groups, _) =>
            {
                batchCalls.Add(groups);
                var map = groups.ToDictionary(
                    g => g.ShopKey,
                    g => new HubImageLinks(g.Ids.ToDictionary(id => id, id => HubBase + Uri.EscapeDataString(g.ShopKey) + "-" + id + ".jpg"), []),
                    StringComparer.Ordinal);
                return Task.FromResult<IReadOnlyDictionary<string, HubImageLinks>>(map);
            });

        var r = await exporter.RunAsync(Request(Advanced) with { WorkbookPath = path, Sheet = "Shop Một" }, null, CancellationToken.None);

        var file = Assert.Single(r.Files);
        Assert.Equal(3, r.ExportedItems);
        Assert.Equal(0, r.DuplicateRows);
        Assert.Equal(["12345X", "12345XA", "12345XB"], Skus(file));
        // 3 tên đã sửa riêng theo từng dòng
        var namesBySku = Column(file, MassUploadMapper.ColName).GroupBy(x => x.Sku).ToDictionary(g => g.Key, g => g.First().Value);
        Assert.Contains("dòng 1", namesBySku["12345X"]);
        Assert.Contains("dòng 2", namesBySku["12345XA"]);
        Assert.Contains("dòng 3", namesBySku["12345XB"]);
        // 3 URL ảnh bìa khác nhau nhờ 3 scopeKey khác nhau gửi qua links-batch trong 1 lần gọi
        Assert.Single(batchCalls);
        Assert.Equal(["seller-1", "seller-1#12345XA", "seller-1#12345XB"], batchCalls[0].Select(g => g.ShopKey));
        var covers = Column(file, MassUploadMapper.ColCoverImage).GroupBy(x => x.Sku).Select(g => g.First().Value).ToList();
        Assert.Equal(3, covers.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task XuatBaDongTrungLink_DuongCdnDuPhong_BaMd5KhacNhau_XoaLuotVaThuLaiAnhLoiDuCaBa()
    {
        var a = AddSource(Vong2Tang);
        var listingA = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        var coverId = listingA.Images[0];
        _rows.Clear();
        _rows.Add(new ExportSourceRow(2, $"https://shopee.vn/a-i.1.{a}", a, "12345X", DuplicateIndex: 0));
        _rows.Add(new ExportSourceRow(3, $"https://shopee.vn/a-i.1.{a}", a, "12345XA", DuplicateIndex: 1));
        _rows.Add(new ExportSourceRow(4, $"https://shopee.vn/a-i.1.{a}", a, "12345XB", DuplicateIndex: 2));

        // Không có _hubLinks → mọi ảnh đi đường CDN cục bộ qua UploadStore + ImagePrepWorker
        var r = await Run(Request(Advanced));

        Assert.Equal(3, r.ExportedItems);
        var md5_1 = _store.Inspect("seller-1", coverId)!.Value.Md5;
        var md5_2 = _store.Inspect("seller-1#12345XA", coverId)!.Value.Md5;
        var md5_3 = _store.Inspect("seller-1#12345XB", coverId)!.Value.Md5;
        Assert.Equal(3, new[] { md5_1, md5_2, md5_3 }.Distinct(StringComparer.Ordinal).Count());

        // Dừng worker trước khi kiểm tra RetryFailedAsync để tránh worker nền lập tức kéo ảnh từ pending sang hosted
        await _worker.StopAsync();
        _store.MarkFailed(new ImagePrepEntry("seller-1#12345XA", coverId, ImagePrepKind.Product, 0, UploadStore.StateVerified), "lỗi thử");
        Assert.Equal("failed", _store.Inspect("seller-1#12345XA", coverId)!.Value.State);
        Assert.Equal(1, await _store.RetryFailedAsync("seller-1"));
        Assert.Equal("pending", _store.Inspect("seller-1#12345XA", coverId)!.Value.State);

        // Xoá ảnh tạm của lượt phải dọn sạch cả ảnh gốc shopKey lẫn các biến thể shopKey#<SKU>
        var cleared = await _store.ClearBatchAsync("lot-1", _hub);
        Assert.True(cleared.Complete);
        Assert.Null(_store.Inspect("seller-1", coverId));
        Assert.Null(_store.Inspect("seller-1#12345XA", coverId));
        Assert.Null(_store.Inspect("seller-1#12345XB", coverId));
    }

    [Fact]
    public async Task XuatChiaDaiDong_DongTrungLinkVanGiuSkuVaMd5Khac_KhongBiSoSkuChanNham()
    {
        var a = AddSource(Vong2Tang);
        var listingA = ShopeeListingReader.Read(HarvestTestData.Fixture(Vong2Tang));
        var path = Path.Combine(_dir, "chia-dai-trung.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Shop Một");
            ws.Cell(1, 1).Value = "link sp";
            ws.Cell(1, 2).Value = "SKU";
            ws.Cell(2, 1).Value = $"https://shopee.vn/sp-i.{listingA.ShopId}.{a}";
            ws.Cell(2, 2).Value = "12345X";
            ws.Cell(3, 1).Value = $"https://shopee.vn/sp-i.{listingA.ShopId}.{a}";
            ws.Cell(3, 2).Value = "12345X";
            wb.SaveAs(path);
        }
        _realSource = true;
        ShopeeHasAt(T0);
        HubHas();

        // Lượt 1: chỉ dòng 2 → xuất 12345X (scopeKey = seller-1)
        var r1 = await Run(Request(Advanced) with { BatchId = "lot-1", WorkbookPath = path, Sheet = "Shop Một", FromRow = 2, ToRow = 2, ShopeeShopId = TplShop });
        Assert.Equal(["12345X"], Skus(Assert.Single(r1.Files)));

        // Lượt 2: chỉ dòng 3 → tự gắn 12345XA + DuplicateIndex=1 → KHÔNG bị sổ của 12345X chặn, và ra scopeKey khác
        _clock.Advance(TimeSpan.FromMinutes(1));
        ShopeeHasAt(_clock.Now);
        var r2 = await Run(Request(Advanced) with { BatchId = "lot-2", WorkbookPath = path, Sheet = "Shop Một", FromRow = 3, ToRow = 3, ShopeeShopId = TplShop });
        Assert.Equal(["12345XA"], Skus(Assert.Single(r2.Files)));
        Assert.Equal(["seller-1", "seller-1#12345XA"], _hubLinkCalls.Select(c => c.Shop));

        // Xuất lại dòng 3 lần nữa → giờ 12345XA đã ở trong sổ nên BỊ CHẶN
        await Assert.ThrowsAsync<LedgerBlockedException>(() =>
            Run(Request(Advanced) with { BatchId = "lot-3", WorkbookPath = path, Sheet = "Shop Một", FromRow = 3, ToRow = 3, ShopeeShopId = TplShop }));
    }
}
