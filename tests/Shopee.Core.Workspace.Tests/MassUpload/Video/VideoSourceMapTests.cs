using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>
/// Kiểm thử nguồn SKU Google Sheet / Excel (<see cref="VideoSourceMap"/>, <see cref="VideoSourceReader"/>, <see cref="VideoSourceProvider"/>)
/// và tích hợp xoay vòng video tất định trong <see cref="VideoService.PlanAsync"/>.
/// </summary>
public sealed class VideoSourceMapTests : IDisposable
{
    private readonly VideoWorld _w = new();

    public void Dispose() => _w.Dispose();

    private static byte[] BuildWorkbookBytes(params (string SheetName, string[][] Rows)[] sheets)
    {
        using var wb = new XLWorkbook();
        foreach (var (sheetName, rows) in sheets)
        {
            var ws = wb.Worksheets.Add(sheetName);
            for (var r = 0; r < rows.Length; r++)
            {
                for (var c = 0; c < rows[r].Length; c++)
                    ws.Cell(r + 1, c + 1).Value = rows[r][c];
            }
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private string SaveTempWorkbook(string fileName, params (string SheetName, string[][] Rows)[] sheets)
    {
        var path = Path.Combine(_w.Dir, fileName);
        File.WriteAllBytes(path, BuildWorkbookBytes(sheets));
        return path;
    }

    private sealed class FakeHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public List<Uri> RequestedUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not null)
                RequestedUris.Add(request.RequestUri);
            return responder(request, cancellationToken);
        }
    }

    // ── VideoSourceReader: URL Google Sheet & file .xlsx cục bộ ─────────────────────────────────────────────────────

    [Fact]
    public async Task GoogleSheet_TaiZipHopLe_KhopSheetKhongPhanBietHoaThuong()
    {
        var xlsx = BuildWorkbookBytes(
            ("Nháp", [
                ["Link", "SKU"],
                ["https://shopee.vn/sp-i.10.9001", "D0001"],
            ]),
            ("Tổng", [
                ["Link sản phẩm", "SKU", "Tên SP"],
                ["https://shopee.vn/giay-a-i.10.5001", "N0001", "Giày A"],
                ["https://shopee.vn/giay-b-i.10.5002", "N0001", "Giày A giá 2"],
                ["https://shopee.vn/giay-c-i.10.5003", "N0002", "Giày B"],
            ]));

        var handler = new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(xlsx),
        }));
        var reader = new VideoSourceReader(handler);
        const string url = "https://docs.google.com/spreadsheets/d/1AbCdEfGhIjKlMnOp_QrStUv-WxYz12345/edit?gid=0#gid=0";

        var sheets = await reader.ListSheetsAsync(url);
        Assert.Equal(["Nháp", "Tổng"], sheets);

        var map = await reader.ReadSheetAsync(url, "  tổng  ");
        Assert.Equal("Tổng", map.ActualSheetName);
        Assert.Equal(3, map.RowCount);
        Assert.Equal(2, map.BaseSkuCount);
        Assert.Equal(3, map.DistinctItemIdCount);
        Assert.Equal("Sheet \"Tổng\": 2 mã SKU · 3 ID SP gốc (3 dòng)", map.SummaryText);
        Assert.All(handler.RequestedUris, u =>
            Assert.Equal("https://docs.google.com/spreadsheets/d/1AbCdEfGhIjKlMnOp_QrStUv-WxYz12345/export?format=xlsx", u.ToString()));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Không tìm thấy Google Sheet (HTTP 404)")]
    [InlineData(HttpStatusCode.Forbidden, "chưa mở quyền xem công khai")]
    [InlineData(HttpStatusCode.Unauthorized, "chưa mở quyền xem công khai")]
    public async Task GoogleSheet_HttpLoi_BaoThongBaoTiengVietRoRang(HttpStatusCode code, string expectedFragment)
    {
        var handler = new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(code)));
        var reader = new VideoSourceReader(handler);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadSheetAsync("https://docs.google.com/spreadsheets/d/sheet123/edit", "Tổng"));
        Assert.Contains(expectedFragment, ex.Message);
    }

    [Fact]
    public async Task GoogleSheet_Http200TraHtmlDangNhap_PhatHienKhongPhaiZip_BaoChuaMoQuyenXem()
    {
        var html = Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body>Google Accounts Sign in</body></html>");
        var handler = new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(html),
        }));
        var reader = new VideoSourceReader(handler);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadSheetAsync("https://docs.google.com/spreadsheets/d/private_id/edit", null));
        Assert.Contains("chưa mở quyền xem công khai", ex.Message);
    }

    [Theory]
    [InlineData("https://example.com/data.xlsx")]
    [InlineData("http://localhost:8080/sheet.xlsx")]
    [InlineData("https://docs.google.com/document/d/12345/edit")]
    [InlineData("https://docs.google.com/spreadsheets/")]
    public async Task UrlKhongPhaiGoogleSheet_BaoLoiLinkNguonKhongHopLe(string badUrl)
    {
        var reader = new VideoSourceReader(new FakeHttpHandler((_, _) => throw new InvalidOperationException("không được gọi mạng")));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ListSheetsAsync(badUrl));
        Assert.Contains("Link nguồn không hợp lệ", ex.Message);
    }

    [Fact]
    public async Task FileCucBo_KhongTonTai_BaoLoiRo()
    {
        var reader = new VideoSourceReader();
        var missing = Path.Combine(_w.Dir, "khong-ton-tai.xlsx");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadSheetAsync(missing, null));
        Assert.Contains("Không tìm thấy file nguồn", ex.Message);
    }

    // ── Chọn sheet & trích itemId ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ChonSheet_MotSheetTuChon_NhieuSheetDeTrongHoacSaiTenBaoLoiLietKeSheet()
    {
        var oneSheetPath = SaveTempWorkbook("one.xlsx",
            ("DuyNhat", [
                ["Link", "SKU"],
                ["https://shopee.vn/sp-i.1.7001", "N0001"],
            ]));
        var reader = new VideoSourceReader();
        var autoMap = await reader.ReadSheetAsync(oneSheetPath, "   ");
        Assert.Equal("DuyNhat", autoMap.ActualSheetName);
        Assert.Equal(1, autoMap.BaseSkuCount);

        var twoSheetsPath = SaveTempWorkbook("two.xlsx",
            ("SheetA", [["Link", "SKU"], ["https://shopee.vn/sp-i.1.7001", "N0001"]]),
            ("Tổng", [["Link", "SKU"], ["https://shopee.vn/sp-i.1.7002", "N0002"]]));

        var emptyErr = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadSheetAsync(twoSheetsPath, ""));
        Assert.Contains("Nguồn có 2 sheet", emptyErr.Message);
        Assert.Contains("\"SheetA\"", emptyErr.Message);
        Assert.Contains("\"Tổng\"", emptyErr.Message);

        var wrongErr = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadSheetAsync(twoSheetsPath, "KhongCo"));
        Assert.Contains("Không tìm thấy sheet \"KhongCo\"", wrongErr.Message);
        Assert.Contains("\"SheetA\"", wrongErr.Message);
        Assert.Contains("\"Tổng\"", wrongErr.Message);
    }

    [Fact]
    public async Task TrichItemId_UuTienCotLink_FallbackCotIdSanPhamGocSoVaChuoi()
    {
        var path = Path.Combine(_w.Dir, "fallback-id.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.Worksheets.Add("Tổng");
            ws.Cell(1, 1).Value = "Link nguồn";
            ws.Cell(1, 2).Value = "SKU";
            ws.Cell(1, 3).Value = "ID sản phẩm gốc";

            // Dòng 2: có cả link hợp lệ lẫn cột ID khác → phải ưu tiên link (8001, không lấy 9999)
            ws.Cell(2, 1).Value = "https://shopee.vn/giay-i.55.8001";
            ws.Cell(2, 2).Value = "N0001";
            ws.Cell(2, 3).Value = 9999L;

            // Dòng 3: link rỗng, cột ID là số nguyên Excel
            ws.Cell(3, 1).Value = "";
            ws.Cell(3, 2).Value = "N0002";
            ws.Cell(3, 3).Value = 46522336894L;

            // Dòng 4: link rút gọn không tách được ID trực tiếp, cột ID là chuỗi số
            ws.Cell(4, 1).Value = "https://s.shopee.vn/4AxyzShort";
            ws.Cell(4, 2).Value = "N0003";
            ws.Cell(4, 3).Value = "46522336895";

            // Dòng 5: thiếu cả link lẫn ID hợp lệ → tự bỏ qua
            ws.Cell(5, 1).Value = "ghi chú";
            ws.Cell(5, 2).Value = "N0004";
            ws.Cell(5, 3).Value = "abc";

            // Dòng 6: thiếu SKU → tự bỏ qua
            ws.Cell(6, 1).Value = "https://shopee.vn/giay-i.55.8009";
            ws.Cell(6, 2).Value = "  ";

            wb.SaveAs(path);
        }

        var map = await new VideoSourceReader().ReadSheetAsync(path, "Tổng");
        Assert.Equal(3, map.RowCount);
        Assert.Equal(3, map.BaseSkuCount);
        Assert.Equal([8001L], map.Resolve("N0001")!.Value.ItemIds);
        Assert.Equal([46522336894L], map.Resolve("N0002")!.Value.ItemIds);
        Assert.Equal([46522336895L], map.Resolve("N0003")!.Value.ItemIds);
        Assert.Null(map.Resolve("N0004"));
    }

    // ── VideoSourceMap.Resolve: khớp chính xác, hậu tố chữ cái ExportSourceReader, hậu tố clone 5 chữ hoa ──────────

    [Fact]
    public async Task Resolve_KhopChinhXac_HauToChuCaiExport_HauToCloneNamChuHoa_KhongKhopNham()
    {
        var path = SaveTempWorkbook("resolve.xlsx",
            ("Tổng", [
                ["Link", "SKU"],
                ["https://shopee.vn/sp-i.1.1001", "N0001"],
                ["https://shopee.vn/sp-i.1.1002", "N0001"],     // trùng N0001, nhưng N0001A đã tồn tại ở dòng dưới → sinh N0001B!
                ["https://shopee.vn/sp-i.1.1003", "N0001"],     // sinh N0001C
                ["https://shopee.vn/sp-i.1.2001", "N0001A"],    // SKU nguyên bản có sẵn trong sheet
                ["https://shopee.vn/sp-i.1.3001", "N0009"],
                ["https://shopee.vn/sp-i.1.4001", "N0038"],
                ["https://shopee.vn/sp-i.1.4002", "N0038"],
                ["https://shopee.vn/sp-i.1.5001", "B8718"],
                ["https://shopee.vn/sp-i.1.6001", "SKU-OK"],
                ["https://shopee.vn/sp-i.1.6002", "SKU"],
            ]));

        var map = await new VideoSourceReader().ReadSheetAsync(path, "Tổng");

        // 1. Khớp chính xác (không phân biệt hoa thường, trim khoảng trắng)
        var exact = map.Resolve("  n0009 ");
        Assert.NotNull(exact);
        Assert.Equal("N0009", exact!.Value.GroupKey);
        Assert.Equal([3001L], exact.Value.ItemIds);

        // 2. SKU nguyên bản N0001A không bị đè bởi dòng trùng của N0001; dòng trùng thứ 2 & 3 ra N0001B & N0001C
        var n0001 = map.Resolve("N0001");
        Assert.NotNull(n0001);
        Assert.Equal("N0001", n0001!.Value.GroupKey);
        Assert.Equal([1001L, 1002L, 1003L], n0001.Value.ItemIds);
        Assert.Equal([2001L], map.Resolve("N0001A")!.Value.ItemIds);
        Assert.Equal([1002L], map.Resolve("N0001B")!.Value.ItemIds);
        Assert.Equal([1003L], map.Resolve("N0001C")!.Value.ItemIds);

        // 3. Hậu tố clone 4..8 chữ cái in hoa sau dấu '-' cuối → gom chung GroupKey = "N0038"
        var clone5 = map.Resolve("N0038-MELXB");
        Assert.NotNull(clone5);
        Assert.Equal("N0038", clone5!.Value.GroupKey);
        Assert.Equal([4001L, 4002L], clone5.Value.ItemIds);

        var clone4 = map.Resolve("n0038-abcd");
        Assert.NotNull(clone4);
        Assert.Equal("N0038", clone4!.Value.GroupKey);

        var clone8 = map.Resolve("N0038-ABCDEFGH");
        Assert.NotNull(clone8);
        Assert.Equal("N0038", clone8!.Value.GroupKey);

        // 4. Các trường hợp KHÔNG được khớp nhầm
        Assert.Null(map.Resolve(""));
        Assert.Null(map.Resolve("   "));
        Assert.Null(map.Resolve("B87187"));            // thêm chữ số: không phải B8718
        Assert.Null(map.Resolve("SKU-LA"));            // hậu tố 2 chữ cái (< 4): không khớp SKU-OK cũng không cắt về SKU
        Assert.Null(map.Resolve("N0038-ABC"));         // hậu tố 3 chữ cái (< 4)
        Assert.Null(map.Resolve("N0038-ABCDEFGHI"));   // hậu tố 9 chữ cái (> 8)
        Assert.Null(map.Resolve("N0038-AB12E"));       // hậu tố có chữ số
    }

    // ── Tích hợp VideoService.PlanAsync + VideoSourceProvider ───────────────────────────────────────────────────────

    [Fact]
    public async Task PlanAsync_XoayVongDeuVaTatDinh_BoQuaIdThieuVideo_13SpChiaCho4VideoRa4_3_3_3()
    {
        // Sheet Tổng: N0038 có 5 ID gốc (5001..5005), trong đó 5003 thiếu video (.none.json), còn 4 ID (5001, 5002, 5004, 5005) có video hợp lệ.
        var path = SaveTempWorkbook("tong-n0038.xlsx",
            ("Tổng", [
                ["Link", "SKU"],
                ["https://shopee.vn/sp-i.1.5001", "N0038"],
                ["https://shopee.vn/sp-i.1.5002", "N0038"],
                ["https://shopee.vn/sp-i.1.5003", "N0038"],
                ["https://shopee.vn/sp-i.1.5004", "N0038"],
                ["https://shopee.vn/sp-i.1.5005", "N0038"],
            ]));

        _w.AddVideo(5001, duration: 11);
        _w.AddVideo(5002, duration: 12);
        _w.AddNone(5003, VideoNoneReason.NoVideo);
        _w.AddVideo(5004, duration: 14);
        _w.AddVideo(5005, duration: 15);

        var provider = new VideoSourceProvider();
        provider.Configure(path, "Tổng");

        var hubLookupCalls = 0;
        var service = new VideoService(
            _w.Store,
            () => _w.Settings,
            (ids, _) =>
            {
                var list = ids
                    .Where(_w.HubVideoIds.ContainsKey)
                    .Select(id =>
                    {
                        var vid = _w.HubVideoIds[id];
                        var json = LocalMediaTestKit.SpJson(
                            id, [LocalMediaTestKit.Id(1)],
                            videoUrls: vid is null ? null : ["https://down-zl-vn.vod.susercontent.com/api/v4/x/mms/" + vid + ".16000.mp4"],
                            duration: vid is null ? null : 15.0,
                            vid: vid);
                        using var doc = System.Text.Json.JsonDocument.Parse(json);
                        return new HarvestedItemData(id, 99, DateTimeOffset.UtcNow, doc.RootElement.Clone(), vid is not null);
                    })
                    .ToList();
                return Task.FromResult<IReadOnlyList<HarvestedItemData>>(list);
            },
            _w.Logs.Add,
            hubSkuLookup: (_, _) =>
            {
                hubLookupCalls++;
                return Task.FromResult<IReadOnlyList<ProductSkuRow>>([]);
            },
            configuredSource: ct => provider.GetStateAsync(ct));

        // 13 sản phẩm N0038-AAAAA .. N0038-MMMMM trên cùng shop
        var suffixes = Enumerable.Range(0, 13).Select(i => new string((char)('A' + i), 5)).ToArray();
        var inputs = suffixes
            .Select((suf, i) => new VideoPlanInput(JsonValue.Create(20000L + i), $"N0038-{suf}", "live"))
            .ToList();

        var plan1 = await service.PlanAsync(VideoWorld.Shop, inputs, CancellationToken.None);
        Assert.Equal(0, hubLookupCalls);   // Nguồn riêng đang bật → tuyệt đối không tra bảng product_rows cũ trên Hub
        Assert.Equal(13, plan1.Count);
        Assert.All(plan1, row =>
        {
            Assert.Equal(VideoPlanRow.Ready, row.Status);
            Assert.NotNull(row.ItemIdGoc);
            Assert.NotEqual(5003L, row.ItemIdGoc!.Value);   // không bao giờ chọn phải ID thiếu video
        });

        // Kiểm tra phân bổ xoay vòng đều 4, 3, 3, 3 trên đúng 4 video hợp lệ
        var countsByItem = plan1
            .GroupBy(r => r.ItemIdGoc!.Value)
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal([5001L, 5002L, 5004L, 5005L], countsByItem.Keys.OrderBy(x => x).ToArray());
        Assert.Equal([3, 3, 3, 4], countsByItem.Values.OrderBy(x => x).ToArray());

        // Gọi PlanAsync lần 2 với thứ tự inputs đảo ngược → mỗi productId vẫn nhận Y HỆT itemIdGoc như lần 1
        var reversedInputs = inputs.AsEnumerable().Reverse().ToList();
        var plan2 = await service.PlanAsync(VideoWorld.Shop, reversedInputs, CancellationToken.None);
        var map1 = plan1.ToDictionary(r => r.ProductId!.GetValue<long>(), r => r.ItemIdGoc!.Value);
        var map2 = plan2.ToDictionary(r => r.ProductId!.GetValue<long>(), r => r.ItemIdGoc!.Value);
        Assert.Equal(map1, map2);
    }

    [Fact]
    public async Task PlanAsync_KhiProviderDeTrong_GiuNguyenHanhViCu100PhanTram_KeCaMultipleSources()
    {
        var path = SaveTempWorkbook("unused.xlsx",
            ("Tổng", [
                ["Link", "SKU"],
                ["https://shopee.vn/sp-i.1.5001", "DUP"],
                ["https://shopee.vn/sp-i.1.5002", "DUP"],
            ]));

        _w.AddVideo(5001);
        _w.AddVideo(5002);
        await _w.Ledger("DUP", 5001, batch: "b1");
        await _w.Ledger("DUP", 5002, batch: "b2");

        var provider = new VideoSourceProvider();
        provider.Configure(path, "Tổng");
        // Xoá trắng nguồn → Disabled
        provider.Configure("", "");
        Assert.Equal(VideoSkuSourceKind.Disabled, (await provider.GetStateAsync()).Kind);

        var service = new VideoService(
            _w.Store,
            () => _w.Settings,
            (_, _) => Task.FromResult<IReadOnlyList<HarvestedItemData>>([]),
            _w.Logs.Add,
            configuredSource: ct => provider.GetStateAsync(ct));

        var rows = await service.PlanAsync(
            VideoWorld.Shop,
            [
                new VideoPlanInput(JsonValue.Create(1), "DUP", "live"),
                new VideoPlanInput(JsonValue.Create(2), "MISSING", "live"),
            ],
            CancellationToken.None);

        Assert.Equal(VideoPlanRow.Skip, rows[0].Status);
        Assert.Equal(VideoReasons.MultipleSources, rows[0].Reason);
        Assert.Equal(VideoPlanRow.Skip, rows[1].Status);
        Assert.Equal(VideoReasons.NotInLedger, rows[1].Reason);
    }

    [Fact]
    public async Task PlanAsync_NguonLoiTraSourceUnreadable_SkuKhongCoTrongNguonTraNotInConfiguredSource()
    {
        var provider = new VideoSourceProvider();
        provider.Configure(Path.Combine(_w.Dir, "missing.xlsx"), "Tổng");

        var service = new VideoService(
            _w.Store,
            () => _w.Settings,
            (_, _) => Task.FromResult<IReadOnlyList<HarvestedItemData>>([]),
            _w.Logs.Add,
            configuredSource: ct => provider.GetStateAsync(ct));

        var failedRows = await service.PlanAsync(
            VideoWorld.Shop,
            [
                new VideoPlanInput(JsonValue.Create(1), "", "live"),
                new VideoPlanInput(JsonValue.Create(2), "N0001-ABCDE", "live"),
            ],
            CancellationToken.None);

        Assert.Equal(VideoReasons.NoSku, failedRows[0].Reason);
        Assert.Equal(VideoReasons.SourceUnreadable, failedRows[1].Reason);

        // Khi file được tạo sau đó → không bị cache lỗi vĩnh viễn, tự nạp thành công ở lượt kế
        SaveTempWorkbook("missing.xlsx",
            ("Tổng", [
                ["Link", "SKU"],
                ["https://shopee.vn/sp-i.1.5001", "N0001"],
            ]));

        var nextRows = await service.PlanAsync(
            VideoWorld.Shop,
            [
                new VideoPlanInput(JsonValue.Create(10), "N9999-ABCDE", "live"),
            ],
            CancellationToken.None);
        Assert.Equal(VideoReasons.NotInConfiguredSource, nextRows[0].Reason);
    }

    [Fact]
    public async Task Provider_StaleOnErrorKhiQuaTtlVaMangChapChon_NhungTraFailedKhiDoiSangNguonMoiChuaCoCache()
    {
        var xlsx = BuildWorkbookBytes(
            ("Tổng", [
                ["Link", "SKU"],
                ["https://shopee.vn/sp-i.1.5001", "N0001"],
            ]));

        var mode = "ok";
        var calls = 0;
        var handler = new FakeHttpHandler(async (_, ct) =>
        {
            calls++;
            if (mode == "503")
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (mode == "timeout")
            {
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("không tới");
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(xlsx) };
        });

        var clock = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        var logs = new List<string>();
        var provider = new VideoSourceProvider(
            new VideoSourceReader(handler),
            now: () => clock,
            cacheTtl: TimeSpan.FromMinutes(30),
            loadBudget: TimeSpan.FromMilliseconds(120),
            log: logs.Add);

        const string url1 = "https://docs.google.com/spreadsheets/d/sheet_stale_1/edit";
        provider.Configure(url1, "Tổng");

        // 1. Nạp lần 1 thành công ở t = 0
        var s1 = await provider.GetStateAsync();
        Assert.Equal(VideoSkuSourceKind.Active, s1.Kind);
        Assert.Equal(1, calls);

        // 2. Trong hạn 30 phút → lấy thẳng từ RAM, không gọi mạng
        clock = clock.AddMinutes(15);
        var s2 = await provider.GetStateAsync();
        Assert.Equal(VideoSkuSourceKind.Active, s2.Kind);
        Assert.Same(s1.Map, s2.Map);
        Assert.Equal(1, calls);

        // 3. Vượt TTL (> 30 phút) mà Google trả HTTP 503 → giữ bản cũ (stale-on-error) + ghi log cảnh báo
        clock = clock.AddMinutes(20);
        mode = "503";
        var s3 = await provider.GetStateAsync();
        Assert.Equal(VideoSkuSourceKind.Active, s3.Kind);
        Assert.Same(s1.Map, s3.Map);
        Assert.Equal(2, calls);
        Assert.Contains(logs, l => l.Contains("làm tươi nguồn SKU gắn video lỗi") && l.Contains("tiếp tục dùng bản nạp trước đó"));

        // 4. Vượt TTL mà mạng treo quá loadBudget → cũng giữ bản cũ (stale-on-error), không làm gãy vòng gắn video
        logs.Clear();
        mode = "timeout";
        var s4 = await provider.GetStateAsync();
        Assert.Equal(VideoSkuSourceKind.Active, s4.Kind);
        Assert.Same(s1.Map, s4.Map);
        Assert.Contains(logs, l => l.Contains("làm tươi nguồn SKU gắn video lỗi"));

        // 5. Đổi Configure sang sheet / link MỚI chưa từng nạp thành công mà gặp 503 → phải trả Failed (không dùng nhầm map của nguồn cũ)
        mode = "503";
        provider.Configure("https://docs.google.com/spreadsheets/d/sheet_new_2/edit", "Tổng");
        var s5 = await provider.GetStateAsync();
        Assert.Equal(VideoSkuSourceKind.Failed, s5.Kind);
    }

    [Fact]
    public async Task UnicodeNfcVsNfd_NgoacKepCopyAsPath_VaTieuDeCotIdCoGachNoiDeuKhopChuan()
    {
        const string nfcTong = "T\u1ed5ng";
        const string nfdTong = "To\u0302\u0309ng";
        Assert.NotEqual(nfcTong, nfdTong);   // khác dãy mã codepoint thô

        var path = SaveTempWorkbook("nfc-quotes.xlsx",
            (nfcTong, [
                ["SKU", "id_san_pham_goc"],
                ["N0001", "5001"],
            ]),
            ("Phụ", [
                ["SKU", "item-id"],
                ["N0002", "5002"],
            ]));

        var reader = new VideoSourceReader();
        // Đọc bằng tên sheet dạng tổ hợp NFD + đường dẫn bọc dấu ngoặc kép kiểu Windows "Copy as path"
        var quotedPath = $"  \"{path}\"  ";
        var map1 = await reader.ReadSheetAsync(quotedPath, "to\u0302\u0309ng");
        Assert.Equal(nfcTong, map1.ActualSheetName);
        Assert.Equal([5001L], map1.Resolve("N0001")!.Value.ItemIds);

        var map2 = await reader.ReadSheetAsync(path, "Phụ");
        Assert.Equal([5002L], map2.Resolve("N0002")!.Value.ItemIds);

        // Provider: Configure có ngoặc kép + NFD và Configure không ngoặc kép + NFC dùng chung một cache, không xoá nhầm;
        // chuỗi chỉ gồm cặp ngoặc kép rỗng "\"\"" coi như trống → Disabled.
        var provider = new VideoSourceProvider(reader);
        await provider.ReloadAsync(quotedPath, nfdTong);
        // Xoá file gốc trên đĩa để chứng minh lần gọi sau với path không ngoặc kép + NFC trúng cache RAM 100%!
        File.Delete(path);
        provider.Configure(path, nfcTong);
        var cachedState = await provider.GetStateAsync();
        Assert.Equal(VideoSkuSourceKind.Active, cachedState.Kind);
        Assert.Equal([5001L], cachedState.Map!.Resolve("N0001-ABCDE")!.Value.ItemIds);

        provider.Configure(" \"\" ", "");
        Assert.Equal(VideoSkuSourceKind.Disabled, (await provider.GetStateAsync()).Kind);
    }
}
