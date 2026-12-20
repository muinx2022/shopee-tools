using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.MassUpload.Images;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Forms;
using Shopee.Upload.Import;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>GĐ8 trên màn chính, với phần xuất / hộp thoại GIẢ: ẩn phần trình duyệt (kiểm không báo gì về proxy / đăng nhập, dữ liệu vẫn
/// lưu nguyên), lượt xuất lấy đúng giá trị trên form, huỷ, xoá ảnh của lượt có hỏi lại + khoá khi đang xuất, nhập shop điền file
/// Excel nguồn.</summary>
public sealed class MainViewModelExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-export-tests-" + Guid.NewGuid().ToString("N"));

    public MainViewModelExportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string FilePath => Path.Combine(_dir, "seller-accounts.json");

    internal sealed class FakeExport : IExportService
    {
        public string? HubProblem { get; set; }
        public string HubConfigPath => "hub.json";
        public List<MassUploadExportRequest> Requests { get; } = [];
        public List<string> Cleared { get; } = [];
        public List<ExportBatchInfo> Batches { get; } = [];
        public Func<MassUploadExportRequest, IProgress<ExportProgress>, CancellationToken, Task<MassUploadExportResult>>? OnExport { get; set; }
        public Dictionary<string, IReadOnlyList<string>> Sheets { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<MassUploadExportResult> ExportAsync(MassUploadExportRequest request, IProgress<ExportProgress> progress, CancellationToken ct)
        {
            Requests.Add(request);
            return OnExport?.Invoke(request, progress, ct) ?? Task.FromResult(Result(request.BatchId, [Path.Combine(request.OutputDirectory, "a_1.xlsx")]));
        }

        /// <summary>Khác null → ListBatchesAsync ném lỗi này (thử nút "Làm mới" của thẻ lượt).</summary>
        public string? ListBatchesError;

        public Task<IReadOnlyList<ExportBatchInfo>> ListBatchesAsync(CancellationToken ct = default) =>
            ListBatchesError is { } e ? Task.FromException<IReadOnlyList<ExportBatchInfo>>(new InvalidOperationException(e))
                : Task.FromResult<IReadOnlyList<ExportBatchInfo>>(Batches.ToList());

        public Func<string, Task<BatchClearResult>>? OnClear { get; set; }

        public Task<BatchClearResult> ClearBatchAsync(string batchId, CancellationToken ct = default)
        {
            Cleared.Add(batchId);
            return OnClear?.Invoke(batchId) ?? Task.FromResult(new BatchClearResult(3, 1, 1, 0));
        }

        public Task<IReadOnlyList<string>> ListSheetsAsync(string workbookPath, CancellationToken ct = default) =>
            Task.FromResult(Sheets.TryGetValue(workbookPath, out var s) ? s : throw new IOException("khoá"));

        public Task<string> DescribeTemplateAsync(string path, CancellationToken ct = default) => Task.FromResult("mô tả " + Path.GetFileName(path));

        public List<string> Retried { get; } = [];

        public Task<int> RetryFailedImagesAsync(string shopKey, CancellationToken ct = default)
        {
            Retried.Add(shopKey);
            return Task.FromResult(4);
        }

        public Queue<SourceImageStatsResponse> Stats { get; } = new();
        public SourceImageStatsResponse? LastStats;
        public int StatsCalls, DeleteCalls;
        public SourceImageDeleteAllResponse DeleteResult = new(0, 0, 0, "");

        /// <summary>Chặn lần đọc stats tới khi task này xong (test đang-xoá-thì-khoá-Xuất).</summary>
        public Task? StatsGate;

        public async Task<SourceImageStatsResponse> GetHubStorageAsync(CancellationToken ct = default)
        {
            if (StatsGate is { } gate) await gate;
            return await StatsCore();
        }

        private Task<SourceImageStatsResponse> StatsCore()
        {
            StatsCalls++;
            if (Stats.Count > 0) LastStats = Stats.Dequeue();
            return LastStats is { } st ? Task.FromResult(st) : throw new InvalidOperationException("Chưa nối Hub");
        }

        public Task<SourceImageDeleteAllResponse> DeleteAllSourceImagesAsync(CancellationToken ct = default)
        {
            DeleteCalls++;
            return Task.FromResult(DeleteResult);
        }

        public int BatchesUsingHub;
        public List<DateTimeOffset> Marked = [];

        public Task<int> CountBatchesUsingHubSourcesAsync(CancellationToken ct = default) => Task.FromResult(BatchesUsingHub);

        public Task<int> MarkHubSourcesDeletedAsync(DateTimeOffset at, CancellationToken ct = default)
        {
            Marked.Add(at);
            return Task.FromResult(BatchesUsingHub);
        }

        public ShopeeExistingPreview Preview = new(0, 0, null);
        public List<MassUploadExportRequest> Previewed { get; } = [];
        public Dictionary<string, int> LedgerByBatch { get; } = [];
        public List<string> LedgerDeleted { get; } = [];

        public Task<ShopeeExistingPreview> CountExistingOnShopeeAsync(MassUploadExportRequest request, CancellationToken ct = default)
        {
            Previewed.Add(request);
            return Task.FromResult(Preview);
        }

        public UnblockPreview? Unblock;
        public List<(string BatchId, long? ShopId, IReadOnlyList<string> Keys)> UnblockCalls { get; } = [];

        /// <summary>Khác null → lần xem trước chờ task này. Không tự huỷ theo token: test khoá chỗ kiểm sau khi await trả về. Mặc định null (không chờ).</summary>
        public Task? PreviewGate;
        public TaskCompletionSource? PreviewStarted;

        public Task<UnblockPreview> PreviewUnblockBatchAsync(string batchId, long? shopeeShopId, IReadOnlyList<string> shopKeys, CancellationToken ct = default)
        {
            UnblockCalls.Add((batchId, shopeeShopId, shopKeys));
            if (PreviewGate is { } gate) return PreviewAfterGate(gate, shopeeShopId);
            return Task.FromResult(Unblock ?? new UnblockPreview(0, 0, 0, 0, null, false, null, shopeeShopId, null));
        }

        private async Task<UnblockPreview> PreviewAfterGate(Task gate, long? shopeeShopId)
        {
            PreviewStarted?.TrySetResult();
            await gate.ConfigureAwait(false);
            return Unblock ?? new UnblockPreview(0, 0, 0, 0, null, false, null, shopeeShopId, null);
        }

        public Task<int> CountBatchExportedSkusAsync(string batchId, CancellationToken ct = default) =>
            Task.FromResult(LedgerByBatch.TryGetValue(batchId, out var n) ? n : 0);

        /// <summary>Khác null → lần gỡ sổ đầu chờ task này. Mặc định null (không chờ).</summary>
        public Task? DeleteGate;
        public TaskCompletionSource? DeleteStarted;
        private int _deleteGateUsed;

        public Task<int> DeleteBatchExportedSkusAsync(string batchId, CancellationToken ct = default)
        {
            if (DeleteGate is { } gate && Interlocked.Increment(ref _deleteGateUsed) == 1)
                return DeleteAfterGate(batchId, gate);
            return Task.FromResult(DeleteLedgerNow(batchId));
        }

        private async Task<int> DeleteAfterGate(string batchId, Task gate)
        {
            DeleteStarted?.TrySetResult();
            await gate.ConfigureAwait(false);
            return DeleteLedgerNow(batchId);
        }

        private int DeleteLedgerNow(string batchId)
        {
            LedgerDeleted.Add(batchId);
            return LedgerByBatch.Remove(batchId, out var n) ? n : 0;
        }

        public Dictionary<string, IReadOnlyList<string>> BatchFiles { get; } = [];
        public List<string> FilesForgotten { get; } = [];

        public Task<IReadOnlyList<string>> ListBatchFilesAsync(string batchId, CancellationToken ct = default) =>
            Task.FromResult(BatchFiles.TryGetValue(batchId, out var l) ? l : []);

        public Task<int> ForgetBatchFilesAsync(string batchId, CancellationToken ct = default)
        {
            FilesForgotten.Add(batchId);
            return Task.FromResult(BatchFiles.Remove(batchId) ? 1 : 0);
        }

        public int Disposed;

        public ValueTask DisposeAsync() { Interlocked.Increment(ref Disposed); return ValueTask.CompletedTask; }
    }

    private sealed class FakePrompts : IExportPrompts
    {
        public string? Workbook;
        public List<string> TemplatesToPick = [];
        public bool ConfirmResult = true;
        public List<string> Confirms = [];
        public List<string> ConfirmsDefaultYes = [];
        public bool DefaultYesResult = true;

        public bool ConfirmDefaultYes(string title, string message)
        {
            ConfirmsDefaultYes.Add(message);
            return DefaultYesResult;
        }
        public List<string> Opened = [];

        public string? PickWorkbook(string? current) => Workbook;
        public IReadOnlyList<string> PickTemplates() => TemplatesToPick;
        public string? PickImage(string? current) => null;
        public string? PickFolder(string? current) => null;

        public bool Confirm(string title, string message)
        {
            Confirms.Add(message);
            return ConfirmResult;
        }

        public bool TypedResult;
        public List<(string Message, string Word)> Typed = [];

        public bool ConfirmTyped(string title, string message, string requiredText)
        {
            Typed.Add((message, requiredText));
            return TypedResult;
        }

        public void OpenFolder(string path) => Opened.Add(path);
    }

    private sealed class NoImportPrompts : IImportPrompts
    {
        public string? PickPasswordFile() => null;
        public OverwriteChoice AskOverwrite(int accounts, int fields) => OverwriteChoice.Cancel;
        public void ShowSummary(string title, string text, bool isError = false) { }
    }

    private static MassUploadExportResult Result(string batchId, IReadOnlyList<string> files) =>
        new(batchId, files, 2, 3, 0, [new ExportSourceLink(5, "https://shopee.vn/x-i.1.5")], [],
            [new ExportMissingTemplate(100011, [new ExportSourceRow(7, "https://shopee.vn/y-i.1.7", 7, "B00007")])], [], [], [], [], 0, [], true);

    private MainViewModel NewVm(FakeExport export, FakePrompts prompts,
        FakeShopee? shopee = null, UploadUiState? ui = null) =>
        new(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")), a => a(), _ => true, null, new NoImportPrompts(),
            export, prompts, showBrowserFeatures: false, shopeeShops: shopee, uiState: ui, now: () => At.AddHours(1));

    /// <summary>GĐ10: Hub giả của màn "SP trên Shopee".</summary>
    private sealed class FakeShopee : IShopeeShopsService
    {
        public string? HubProblem => null;
        public List<SellerShopInfo> Shops { get; } = [];
        public Dictionary<long, List<SellerShopProduct>> Products { get; } = [];
        public Dictionary<string, long> SourceSkus { get; } = new(StringComparer.Ordinal);
        public List<string> Opened { get; } = [];
        public List<long> ProductCalls { get; } = [];

        public Task<IReadOnlyList<SellerShopInfo>> ListShopsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SellerShopInfo>>(Shops.ToList());

        public Task<IReadOnlyList<SellerShopProduct>> ListProductsAsync(long shopId, CancellationToken ct = default)
        {
            ProductCalls.Add(shopId);
            return Task.FromResult<IReadOnlyList<SellerShopProduct>>(Products.TryGetValue(shopId, out var l) ? l : []);
        }

        public Task<IReadOnlyDictionary<string, long>> ReadSourceSkusAsync(string workbookPath, string sheet, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, long>>(SourceSkus);

        // GĐ15: ghép shop check đơn + số liệu bán giả.
        public List<SellerShopOrdersShop> OrdersShops { get; } = [];
        public Dictionary<long, SellerShopSalesResponse> Sales { get; } = [];
        public List<(long Shop, long? OrdersShop)> SetCalls { get; } = [];
        public List<long> SalesCalls { get; } = [];
        public Exception? SetFails { get; set; }
        public Exception? SalesFails { get; set; }

        public Task<IReadOnlyList<SellerShopOrdersShop>> ListOrdersShopsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SellerShopOrdersShop>>(OrdersShops.ToList());

        public Task SetOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default)
        {
            if (SetFails is not null) throw SetFails;
            SetCalls.Add((shopId, ordersShopId));
            return Task.CompletedTask;
        }

        public Task<SellerShopSalesResponse?> GetSalesAsync(long shopId, int? days, CancellationToken ct = default)
        {
            SalesCalls.Add(shopId);
            if (SalesFails is not null) throw SalesFails;
            return Task.FromResult(Sales.TryGetValue(shopId, out var r) ? r with { WindowDays = days } : null);
        }

        public Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, int? confirmedCount = null, bool mergeWithPending = false, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default) =>
            Task.FromResult<SellerShopDeleteRequestInfo?>(null);

        public Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> DeleteSellerShopAsync(long shopId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void OpenUrl(string url) => Opened.Add(url);
    }

    private static readonly DateTimeOffset At = new(2026, 11, 20, 3, 0, 0, TimeSpan.Zero);

    private static SellerShopInfo Shop(long id, string name, DateTimeOffset? lastSync = null, long dup = 0) =>
        new(id, name, null, lastSync ?? At, ["live", "draft"], new() { ["live"] = 2, ["draft"] = 1 }, 1, dup);

    private static SellerShopProduct Product(long id, string? sku, string status, bool gone = false) =>
        new(id, "SP " + id, sku, status, 100000, 120000, 5, null, null, At, gone ? At : null);

    /// <summary>File cấu hình có đủ thứ phần ẩn sẽ báo nếu còn kiểm: proxy tĩnh sai, mật khẩu thiếu tài khoản, nhịp chạy sai.</summary>
    private void WriteConfig()
    {
        var data = new SellerAccountsData
        {
            Settings = new SellerUploadSettings
            {
                Pacing = new SellerPacing { PauseBetweenShopsMinMinutes = 1 },
                SizeChartImagePath = @"D:\anh\size.jpg",
                ExportDirectory = @"D:\xuat",
            },
            Accounts =
            [
                new SellerAccount
                {
                    Id = "shop-1", Label = "Shop Một", ShopeePassword = "MatKhau#1",
                    ProxyOverride = new SellerProxyOverride { Kind = SellerProxyKind.Static, Static = "sai-dang" },
                    Source = new SellerSource { WorkbookPath = @"D:\nguon.xlsx", Sheet = "Áo", FromRow = 3, ToRow = 40 },
                    TemplatePaths = [@"D:\mau\100009.xlsx"],
                },
            ],
        };
        Assert.True(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")).Save(data, browserChecks: false).Saved);
    }

    [Fact]
    public void AnPhanTrinhDuyet_KhongLoiKhongCanhBao_LuuGiuDuLieuAn()
    {
        WriteConfig();
        var vm = NewVm(new FakeExport(), new FakePrompts());

        Assert.False(vm.ShowBrowserFeatures);
        Assert.True(vm.ShowExportFeatures);
        Assert.Empty(vm.Errors);
        Assert.Empty(vm.Warnings);

        vm.Selected!.Label = "Shop Một mới";
        Assert.True(vm.TrySave());

        var d = new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")).Load();
        var a = d.Accounts.Single();
        Assert.Equal(("Shop Một mới", "MatKhau#1", "sai-dang"), (a.Label, a.ShopeePassword, a.ProxyOverride!.Static));
        Assert.Equal(1, d.Settings.Pacing.PauseBetweenShopsMinMinutes);
        Assert.Equal((@"D:\nguon.xlsx", "Áo", 3, 40), (a.Source.WorkbookPath, a.Source.Sheet, a.Source.FromRow, a.Source.ToRow));
        Assert.Equal([@"D:\mau\100009.xlsx"], a.TemplatePaths);
        Assert.Equal((@"D:\anh\size.jpg", @"D:\xuat"), (d.Settings.SizeChartImagePath, d.Settings.ExportDirectory));
    }

    [Fact]
    public async Task AnPhanTrinhDuyet_ChanCungMoBraveVaDangNhap()
    {
        WriteConfig();
        var factoryCalls = 0;
        var vm = new MainViewModel(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")), a => a(), _ => true,
            (_, _) => { factoryCalls++; throw new InvalidOperationException("không được mở Brave"); },
            new NoImportPrompts(), new FakeExport(), new FakePrompts(), showBrowserFeatures: false);

        Assert.False(vm.OpenBraveCommand.CanExecute(null));
        Assert.False(vm.OpenAndLoginCommand.CanExecute(null));
        await vm.OpenBraveCommand.ExecuteAsync(null);
        await vm.OpenAndLoginCommand.ExecuteAsync(null);
        Assert.Equal(0, factoryCalls);
        Assert.False(vm.IsOpening);
    }

    [Fact]
    public void BatPhanTrinhDuyet_VanKiemNhuCu()
    {
        WriteConfig();
        var vm = new MainViewModel(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")), a => a(), _ => true, null,
            new NoImportPrompts(), new FakeExport(), new FakePrompts());

        Assert.True(vm.ShowBrowserFeatures);
        Assert.Contains(vm.Errors, e => e.Contains("proxy tĩnh sai", StringComparison.Ordinal));
        Assert.Contains(vm.Errors, e => e.Contains("Nghỉ giữa 2 shop", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Xuat_LayDungGiaTriTrenForm_HienKetQua_MoThuMuc()
    {
        WriteConfig();
        var export = new FakeExport();
        var prompts = new FakePrompts();
        var vm = NewVm(export, prompts);
        vm.Selected!.Sheet = "Quần";
        vm.Selected.ToRow = "0";
        vm.Selected.WeightGrams = "350";
        vm.Settings.ExportDirectory = @"D:\ra";

        await vm.ExportCommand.ExecuteAsync(null);

        var r = Assert.Single(export.Requests);
        Assert.Equal((vm.Selected.ImageKey, "Shop Một", @"D:\nguon.xlsx", "Quần", 3, 0), (r.ShopKey, r.ShopLabel, r.WorkbookPath, r.Sheet, r.FromRow, r.ToRow));
        Assert.Equal([@"D:\mau\100009.xlsx"], r.TemplatePaths);
        Assert.Equal((@"D:\anh\size.jpg", @"D:\ra", 350), (r.SizeChartImagePath, r.OutputDirectory, r.Defaults.WeightGrams));
        Assert.False(string.IsNullOrWhiteSpace(r.BatchId));
        Assert.Equal([@"D:\ra"], prompts.Opened);
        Assert.Contains("xuất 2 SP vào 1 file", vm.ExportStatus);
        Assert.Contains("Chưa cào — dòng 5: https://shopee.vn/x-i.1.5", vm.ExportResultText);
        Assert.Contains("Thiếu mẫu ngành 100011 (1 SP): dòng 7", vm.ExportResultText);
        Assert.False(vm.IsExporting);
        Assert.True(vm.OpenExportFolderCommand.CanExecute(null));
    }

    [Fact]
    public async Task Xuat_ONhapSai_HoacChuaNoiHub_KhongChay()
    {
        WriteConfig();
        var export = new FakeExport();
        var vm = NewVm(export, new FakePrompts());
        vm.Selected!.WeightGrams = "abc";

        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Contains("cân nặng", vm.ExportStatus);

        vm.Selected.WeightGrams = "0";
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Contains("Cân nặng", vm.ExportStatus);

        vm.Selected.WeightGrams = "200";
        export.HubProblem = "Chưa nối Hub";
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal("Chưa nối Hub", vm.ExportStatus);

        Assert.Empty(export.Requests);
    }

    [Fact]
    public async Task Huy_DungLuot_KhoaNutXoaAnhKhiDangXuat()
    {
        WriteConfig();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var export = new FakeExport
        {
            OnExport = async (_, progress, ct) =>
            {
                progress.Report(new ExportProgress(ExportStep.Images, 3, 10, "Ảnh: 3 sẵn sàng"));
                started.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("không tới");
            },
        };
        export.Batches.Add(new ExportBatchInfo("lot-0", "shop-1", "Shop Một", DateTimeOffset.Now, ExportBatchState.Done, 1, 1, null, null, null, 4));
        var prompts = new FakePrompts();
        var vm = NewVm(export, prompts);
        await vm.RefreshBatchesAsync();
        vm.SelectedBatch = vm.Batches.Single();

        var run = vm.ExportCommand.ExecuteAsync(null);
        await started.Task;
        // Progress<T> không có SynchronizationContext của UI chạy trên thread pool — chờ báo tiến độ hiện xong rồi mới huỷ.
        for (var i = 0; i < 200 && vm.ExportStatus != "Ảnh: 3 sẵn sàng"; i++) await Task.Delay(10);
        Assert.Equal("Ảnh: 3 sẵn sàng", vm.ExportStatus);
        Assert.True(vm.IsExporting);
        Assert.False(vm.ClearBatchCommand.CanExecute(null));
        Assert.False(vm.ExportCommand.CanExecute(null));
        Assert.True(vm.CancelExportCommand.CanExecute(null));

        vm.CancelExportCommand.Execute(null);
        await run;

        Assert.False(vm.IsExporting);
        Assert.StartsWith("Đã huỷ", vm.ExportStatus);
        Assert.Empty(prompts.Opened);
        Assert.True(vm.ClearBatchCommand.CanExecute(null));
    }

    [Fact]
    public async Task XoaAnhLuot_HoiLaiKemCanhBao_KhongDongYThiKhongXoa()
    {
        var export = new FakeExport();
        export.Batches.Add(new ExportBatchInfo("lot-1", "shop-1", "Shop Một", DateTimeOffset.Now, ExportBatchState.Done, 2, 1, null, null, null, 9));
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);
        await vm.RefreshBatchesAsync();
        vm.SelectedBatch = vm.Batches.Single();

        await vm.ClearBatchCommand.ExecuteAsync(null);
        Assert.Empty(export.Cleared);
        Assert.Contains("đã đẩy file", Assert.Single(prompts.Confirms));
        Assert.Contains("trước hạn của lượt", prompts.Confirms[0]);

        prompts.ConfirmResult = true;
        await vm.ClearBatchCommand.ExecuteAsync(null);
        Assert.Equal(["lot-1"], export.Cleared);
        Assert.Contains("đã xoá 3 ảnh", vm.BatchStatus);        // kết quả hiện ngay trong thẻ "Ảnh tạm theo lượt" (tab Cấu hình)
        Assert.Contains("giữ 1 ảnh lượt khác còn dùng", vm.BatchStatus);
    }

    [Fact]
    public async Task LamMoiLuot_BaoKetQuaDuoiThe_LoiThiBaoLoi_KhongDeBaoCaoXoa()
    {
        var export = new FakeExport();
        export.Batches.Add(new ExportBatchInfo("lot-1", "shop-1", "Shop Một", DateTimeOffset.Now, ExportBatchState.Done, 2, 1, null, null, null, 9));
        var vm = NewVm(export, new FakePrompts());

        await vm.RefreshBatchesCommand.ExecuteAsync(null);
        Assert.StartsWith("Cập nhật lúc", vm.BatchStatus);

        export.ListBatchesError = "upload.db khoá";
        await vm.RefreshBatchesCommand.ExecuteAsync(null);
        Assert.Contains("Không đọc được danh sách lượt", vm.BatchStatus);
        Assert.Contains("upload.db khoá", vm.BatchStatus);

        // Xoá ảnh xong tự nạp lại danh sách: kết quả xoá không bị chữ "Cập nhật lúc" đè.
        export.ListBatchesError = null;
        await vm.RefreshBatchesAsync();
        vm.SelectedBatch = vm.Batches.Single();
        await vm.ClearBatchCommand.ExecuteAsync(null);
        Assert.Contains("đã xoá", vm.BatchStatus);
    }

    [Fact]
    public async Task MauVaSheet_ThemBotMau_DocSheetTheoFile()
    {
        WriteConfig();
        var export = new FakeExport();
        var wb = Path.Combine(_dir, "nguon.xlsx");
        File.WriteAllText(wb, "x");
        export.Sheets[wb] = ["Áo", "Quần"];
        var prompts = new FakePrompts { Workbook = wb, TemplatesToPick = [@"D:\mau\100009.xlsx", @"D:\mau\100011.xlsx"] };
        var vm = NewVm(export, prompts);
        Assert.Equal(["mô tả 100009.xlsx"], vm.Templates.Select(t => t.Info));

        vm.AddTemplatesCommand.Execute(null);
        Assert.Equal([@"D:\mau\100009.xlsx", @"D:\mau\100011.xlsx"], vm.Selected!.TemplatePaths);
        Assert.Equal(2, vm.Templates.Count);
        Assert.True(vm.IsDirty);

        vm.RemoveTemplateCommand.Execute(vm.Templates[0]);
        Assert.Equal([@"D:\mau\100011.xlsx"], vm.Selected.TemplatePaths);

        vm.PickWorkbookCommand.Execute(null);
        await vm.LoadSheetsAsync();
        Assert.Equal(wb, vm.Selected.WorkbookPath);
        Assert.Equal(["Áo", "Quần"], vm.SheetNames);
    }

    [Fact]
    public async Task HubHetGio_KhongBaoDaHuy()
    {
        WriteConfig();
        var export = new FakeExport { OnExport = (_, _, _) => throw new TaskCanceledException("HttpClient.Timeout") };
        var vm = NewVm(export, new FakePrompts());

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.StartsWith("Lỗi", vm.ExportStatus);
        Assert.DoesNotContain("huỷ", vm.ExportStatus);
        Assert.False(vm.IsExporting);
    }

    [Fact]
    public async Task MauDoiShop_HoiLai_KhongDongYThiThoi_DongYThiChayLaiCoCo()
    {
        WriteConfig();
        var export = new FakeExport
        {
            OnExport = (req, _, _) => req.AllowTemplateShopChange
                ? Task.FromResult(Result(req.BatchId, [Path.Combine(req.OutputDirectory, "b_1.xlsx")]))
                : throw new TemplateShopChangedException("999", "214522044"),
        };
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);

        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Single(export.Requests);
        Assert.Contains("shop_id 999, khác lần trước 214522044", Assert.Single(prompts.Confirms));
        Assert.StartsWith("Không xuất", vm.ExportStatus);

        prompts.ConfirmResult = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal(3, export.Requests.Count);
        Assert.True(export.Requests[2].AllowTemplateShopChange);
        Assert.Equal(export.Requests[1].BatchId, export.Requests[2].BatchId);
        Assert.Contains("xuất 2 SP", vm.ExportStatus);
    }

    [Fact]
    public async Task LamLaiAnhLoi_GoiChoShopDangChon()
    {
        WriteConfig();
        var export = new FakeExport();
        var vm = NewVm(export, new FakePrompts());

        await vm.RetryFailedImagesCommand.ExecuteAsync(null);

        Assert.Equal([vm.Selected!.ImageKey], export.Retried);
        Assert.Matches("^[0-9a-f]{32}$", export.Retried[0]);
        Assert.Contains("đưa 4 ảnh lỗi về chờ làm lại", vm.ExportStatus);
    }

    [Fact]
    public void HanLuot_TheoHanThatCuaAnh()
    {
        var now = new DateTimeOffset(2026, 11, 18, 10, 0, 0, TimeSpan.Zero);
        ExportBatchInfo B(DateTimeOffset? exp, DateTimeOffset? cleared = null) =>
            new("l", "s", "S", now.AddDays(-5), ExportBatchState.Done, 1, 1, null, null, cleared, 3, exp);

        var at = now.AddDays(1);
        Assert.Equal("đẩy lên Shopee trước " + at.ToLocalTime().ToString("dd/MM HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            BatchRow.ExpiryText(B(at), now));
        Assert.StartsWith("ảnh trên Hub đã hết hạn", BatchRow.ExpiryText(B(now.AddMinutes(-1)), now));
        Assert.Equal("chưa rõ hạn ảnh", BatchRow.ExpiryText(B(null), now));
        Assert.Equal("", BatchRow.ExpiryText(B(at, now), now));
    }

    [Fact]
    public void BaoCao_CoDongPhanLoaiChuanTheoSp()
    {
        var r = Result("lot", [@"D:
a_1.xlsx"]) with
        {
            ItemNotes = [new ExportItemNote(4, 44, "l4", "phân loại chuẩn: 7/11 giá trị đổi sang mã")],
        };

        Assert.Contains("Phân loại — dòng 4 (SP 44): phân loại chuẩn: 7/11 giá trị đổi sang mã", MainViewModel.DescribeResult(r));
    }

    // ─────────────── GĐ9: ảnh gốc trên Hub ───────────────

    private static SourceImageStatsResponse St(long sourceCount, long sourceBytes) =>
        new(100L << 30, 36L << 30, sourceCount, sourceBytes, 15L << 30, 12, 3L << 20, 5000L << 20);

    [Fact]
    public void DungLuongHub_TuDocLucMo_HienGbMb()
    {
        var export = new FakeExport();
        export.Stats.Enqueue(St(1234, 2L << 30));
        var vm = NewVm(export, new FakePrompts());

        Assert.Equal(1, export.StatsCalls);   // tự gọi một lần lúc mở
        Assert.Equal("còn trống 36 GB / 100 GB", vm.HubDiskText);
        Assert.Equal("1234 ảnh · 2 GB / 15 GB", vm.HubSourceText.Replace(",", "").Replace(".", ""));
        Assert.Equal("12 file · 3 MB / 4.88 GB", vm.HubMediaText);
    }

    [Fact]
    public async Task XoaAnhGoc_BamHuy_KhongGoiXoa()
    {
        var export = new FakeExport();
        export.Stats.Enqueue(St(120, 300L << 20));
        var prompts = new FakePrompts { TypedResult = false };
        var vm = NewVm(export, prompts);

        await vm.DeleteAllSourceImagesCommand.ExecuteAsync(null);

        Assert.Equal(0, export.DeleteCalls);
        var (msg, word) = Assert.Single(prompts.Typed);
        Assert.Equal("XOA", word);
        Assert.Contains("120 ảnh gốc", msg);
        Assert.Contains("300 MB", msg);
        Assert.Contains("chưa đẩy lên Shopee sẽ hỏng ảnh", msg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tải từ CDN", msg);
        Assert.StartsWith("Đã huỷ", vm.HubStorageStatus);
    }

    [Fact]
    public async Task XoaAnhGoc_XacNhan_GoiLaiStats_BaoHubCon0()
    {
        var export = new FakeExport { DeleteResult = new(120, 0, 300L << 20, "link hỏng"), BatchesUsingHub = 2 };
        export.Stats.Enqueue(St(120, 300L << 20));   // lúc mở app
        var prompts = new FakePrompts { TypedResult = true };
        var vm = NewVm(export, prompts);
        export.Stats.Enqueue(St(120, 300L << 20));   // đọc lại trước khi hỏi
        export.Stats.Enqueue(St(0, 0));              // đọc lại sau khi xoá
        export.StatsCalls = 0;

        await vm.DeleteAllSourceImagesCommand.ExecuteAsync(null);

        Assert.Equal(1, export.DeleteCalls);
        Assert.Equal(2, export.StatsCalls);
        Assert.EndsWith("Hub còn 0 ảnh gốc.", vm.HubStorageStatus);
        Assert.StartsWith("0 ảnh", vm.HubSourceText);
        Assert.Contains("2 lượt đã xuất", Assert.Single(prompts.Typed).Message);
        Assert.Single(export.Marked);   // các lượt dùng link Hub được đánh "kho gốc đã xoá"
    }

    [Fact]
    public async Task XoaAnhGoc_ConSot_BaoRoConBaoNhieu()
    {
        var export = new FakeExport { DeleteResult = new(117, 3, 1L << 20, "") };
        export.Stats.Enqueue(St(120, 300L << 20));
        var vm = NewVm(export, new FakePrompts { TypedResult = true });
        export.Stats.Enqueue(St(120, 300L << 20));
        export.Stats.Enqueue(St(3, 1L << 20));

        await vm.DeleteAllSourceImagesCommand.ExecuteAsync(null);

        Assert.Contains("Hub còn 3 ảnh gốc", vm.HubStorageStatus);
    }

    [Fact]
    public async Task DangXuat_KhoaNutXoaAnhGoc_TuyChonBoSpDiVaoYeuCau()
    {
        WriteConfig();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var export = new FakeExport
        {
            OnExport = async (_, _, ct) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("không tới");
            },
        };
        var vm = NewVm(export, new FakePrompts());
        Assert.True(vm.Settings.DownloadMissingFromCdn);
        vm.Settings.SkipMissingHubImages = true;

        var run = vm.ExportCommand.ExecuteAsync(null);
        await started.Task;
        Assert.False(vm.DeleteAllSourceImagesCommand.CanExecute(null));
        vm.CancelExportCommand.Execute(null);
        await run;

        Assert.Equal(MissingHubImagePolicy.SkipProduct, Assert.Single(export.Requests).MissingHubImages);
        Assert.True(vm.DeleteAllSourceImagesCommand.CanExecute(null));
    }

    [Fact]
    public async Task DangXoaAnhGoc_KhoaNutXuatNgayTuDau()
    {
        WriteConfig();
        var gate = new TaskCompletionSource();
        var export = new FakeExport();
        export.Stats.Enqueue(St(5, 1L << 20));
        var vm = NewVm(export, new FakePrompts { TypedResult = false });
        Assert.True(vm.ExportCommand.CanExecute(null));
        export.Stats.Enqueue(St(5, 1L << 20));
        export.StatsGate = gate.Task;

        var run = vm.DeleteAllSourceImagesCommand.ExecuteAsync(null);   // đang chờ đọc stats, chưa hỏi

        Assert.True(vm.IsDeletingSources);
        Assert.False(vm.ExportCommand.CanExecute(null));
        gate.SetResult();
        await run;
        Assert.False(vm.IsDeletingSources);
        Assert.True(vm.ExportCommand.CanExecute(null));
        Assert.Equal(0, export.DeleteCalls);
    }

    [Fact]
    public void HanLuot_KhoGocDaXoa_BaoFileHongAnh()
    {
        var now = new DateTimeOffset(2026, 11, 19, 10, 0, 0, TimeSpan.Zero);
        var gone = now.AddHours(-1);
        var info = new ExportBatchInfo("l", "s", "S", now.AddDays(-1), ExportBatchState.Done, 1, 1, null, null, null, 1, null, null,
            now.AddDays(5), 9, 0, gone);

        Assert.Equal($"ảnh gốc trên Hub đã xoá lúc {BatchRow.Short(gone)} — file của lượt này sẽ hỏng ảnh nếu chưa đẩy",
            BatchRow.ExpiryText(info, now));
    }

    [Fact]
    public async Task KhoaAnh_TaiKhoanCuDuocSinhVaLuuNgay_GiuNguyenQuaLanMoSau_DungLamShopKey()
    {
        WriteConfig();   // tài khoản cũ chưa có ImageKey
        var export = new FakeExport();
        var vm = NewVm(export, new FakePrompts());

        var store = new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles"));
        var key = store.Load().Accounts.Single().ImageKey;
        Assert.Matches("^[0-9a-f]{32}$", key);
        Assert.False(vm.IsDirty);
        Assert.Equal(key, NewVm(new FakeExport(), new FakePrompts()).Selected!.ImageKey);   // mở lại: không sinh khoá mới
        vm.Selected!.Label = "Đổi tên";
        Assert.True(vm.TrySave());
        Assert.Equal(key, store.Load().Accounts.Single().ImageKey);

        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal(key, Assert.Single(export.Requests).ShopKey);
    }

    [Fact]
    public async Task KhoaAnh_HaiMayCungMaSellerKhacKhoa_RaShopKeyKhacNhau()
    {
        WriteConfig();
        var first = new FakeExport();
        var vmA = NewVm(first, new FakePrompts());
        await vmA.ExportCommand.ExecuteAsync(null);
        File.Delete(FilePath);
        WriteConfig();   // "máy khác": cùng Id seller-1 (shop-1), khoá sinh mới
        var second = new FakeExport();
        var vmB = NewVm(second, new FakePrompts());
        await vmB.ExportCommand.ExecuteAsync(null);

        Assert.Equal(vmA.Selected!.Id, vmB.Selected!.Id);
        Assert.NotEqual(first.Requests.Single().ShopKey, second.Requests.Single().ShopKey);
    }

    [Fact]
    public void KhoaAnh_TaiKhoanMoiCoNgay_Them()
    {
        var vm = NewVm(new FakeExport(), new FakePrompts());
        vm.AddCommand.Execute(null);
        vm.AddCommand.Execute(null);

        Assert.Equal(2, vm.Accounts.Count);
        Assert.All(vm.Accounts, a => Assert.Matches("^[0-9a-f]{32}$", a.ImageKey));
        Assert.NotEqual(vm.Accounts[0].ImageKey, vm.Accounts[1].ImageKey);
    }

    [Fact]
    public void LuaChonAnhChuaCoTrenHub_LuuVaoCauHinh()
    {
        WriteConfig();
        var vm = NewVm(new FakeExport(), new FakePrompts());
        vm.Settings.SkipMissingHubImages = true;
        Assert.True(vm.IsDirty);
        Assert.True(vm.TrySave());

        var again = NewVm(new FakeExport(), new FakePrompts());
        Assert.True(again.Settings.SkipMissingHubImages);
        Assert.False(again.Settings.DownloadMissingFromCdn);
    }

    [Fact]
    public void HanLuot_ToanLinkHub_KhongHan_ChiHanBangSize()
    {
        var now = new DateTimeOffset(2026, 11, 19, 10, 0, 0, TimeSpan.Zero);
        var size = now.AddDays(6);
        var hubOnly = new ExportBatchInfo("l", "s", "S", now, ExportBatchState.Done, 1, 1, null, null, null, 1, null, null, size, 9, 0);

        Assert.Equal($"không hạn (ảnh SP nằm trên Hub) · ảnh bảng size: đẩy lên Shopee trước {BatchRow.Short(size)}",
            BatchRow.ExpiryText(hubOnly, now));

        var r = Result("lot", [@"D:\ra\a.xlsx"]) with
        {
            HubImages = 9, CdnImages = 2, SizeChartExpiresAt = size,
            CdnItems = [new ExportItemNote(5, 55, "l5", "2 ảnh tải từ CDN (chưa có trên Hub)")],
        };
        var lines = MainViewModel.DescribeResult(r);
        Assert.Contains($"Hạn ảnh: Ảnh SP nằm trên Hub (không hạn); ảnh bảng size: đẩy lên Shopee trước {BatchRow.Short(size)}.", lines);
        Assert.Contains("Ảnh SP: 9 lấy link Hub, 2 tải từ CDN.", lines);
        Assert.Contains("Tải CDN — dòng 5 (SP 55): 2 ảnh tải từ CDN (chưa có trên Hub)", lines);
    }

    [Fact]
    public void BaoCao_MoiDongMotY()
    {
        var r = new MassUploadExportResult("lot", [@"D:\ra\a_1.xlsx"], 1, 4, 1,
            [new ExportSourceLink(5, "https://shopee.vn/x-i.1.5")], [new ExportSourceLink(6, "https://shopee.vn/shop")],
            [new ExportMissingTemplate(100011, [new ExportSourceRow(7, "l7", 7, "B00007"), new ExportSourceRow(9, "l9", 9, "B00009")])],
            [new ExportItemNote(8, 8, "l8", "SP không còn ảnh dùng được")], [new ExportItemNote(10, 10, "l10", "tên SP dưới 10 ký tự")],
            [new ExportItemNote(3, 3, "l3", "tên dài 130 ký tự → cắt còn 118"), new ExportItemNote(3, 3, "l3", "ảnh SP 12 → 9")],
            [new ExportItemNote(3, 3, "l3", "thiếu Giới tính")], 2, ["basic"], true);

        var lines = MainViewModel.DescribeResult(r);

        Assert.Equal(
        [
            @"File: D:\ra\a_1.xlsx",
            "Lưu ý: basic",
            "Thiếu mẫu ngành 100011 (2 SP): dòng 7, 9",
            "Chưa cào — dòng 5: https://shopee.vn/x-i.1.5",
            "Không có mã SP — dòng 6: https://shopee.vn/shop",
            "Lỗi ảnh — dòng 8 (SP 8): SP không còn ảnh dùng được",
            "Bỏ — dòng 10 (SP 10): tên SP dưới 10 ký tự",
            "Thiếu thuộc tính — dòng 3 (SP 3): thiếu Giới tính",
            "Cắt — dòng 3 (SP 3): tên dài 130 ký tự → cắt còn 118; ảnh SP 12 → 9",
        ], lines);
    }

    // ── GĐ10: shop Shopee + chống trùng + màn "SP trên Shopee" ──────────────────────────────────────────────────────

    [Fact]
    public async Task Xuat_GuiShopIdShopee_VaShopKeyCuaMoiTaiKhoanCungShop_OXuatCaTuBoTickSauMoiLuot()
    {
        WriteConfig();
        var export = new FakeExport { Preview = new ShopeeExistingPreview(0, 3, null) };
        var vm = NewVm(export, new FakePrompts());
        vm.Selected!.ShopeeShopId = "214522044";
        vm.AddCommand.Execute(null);                                  // tài khoản thứ hai gắn cùng shop
        vm.Selected!.ShopeeShopId = "214522044";
        var second = vm.Selected;
        vm.Selected = vm.Accounts[0];

        await vm.ExportCommand.ExecuteAsync(null);
        vm.ExportExistingOnShopee = true;
        await vm.ExportCommand.ExecuteAsync(null);                    // 0 SP trùng: không hỏi, xuất

        Assert.Equal([(214522044L, false), (214522044L, true)],
            export.Requests.Select(r => (r.ShopeeShopId!.Value, r.ExportExistingOnShopee)));
        Assert.All(export.Requests, r => Assert.False(r.SkipShopeeCheckOnHubError));
        Assert.Equal(new[] { vm.Selected.ImageKey, second.ImageKey }.Order(), export.Requests[0].ShopKeysOfShopeeShop!.Order());
        Assert.False(vm.ExportExistingOnShopee);                      // tự bỏ tick sau lượt

        vm.ExportExistingOnShopee = true;
        vm.Selected = second;                                         // đổi shop → tự bỏ tick
        Assert.False(vm.ExportExistingOnShopee);
    }

    [Fact]
    public async Task XuatCaSpDaCo_DemTruoc_HoiKemConSo_MacDinhKhong()
    {
        WriteConfig();
        var export = new FakeExport { Preview = new ShopeeExistingPreview(7, 30, null) };
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);

        vm.ExportExistingOnShopee = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Empty(export.Requests);                               // "Không" → không xuất
        var ask = Assert.Single(prompts.Confirms);
        Assert.Contains("7/30 SP", ask);
        Assert.Contains("ĐĂNG TRÙNG", ask);
        Assert.StartsWith("Không xuất", vm.ExportStatus);
        Assert.False(vm.ExportExistingOnShopee);

        prompts.ConfirmResult = true;
        vm.ExportExistingOnShopee = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(export.Requests).ExportExistingOnShopee);
        Assert.False(vm.ExportExistingOnShopee);
    }

    [Fact]
    public async Task XuatCaSpDaCo_HubLoi_SoTrong_VanHoi_SoTrungChuaBiet()
    {
        WriteConfig();
        var export = new FakeExport { Preview = new ShopeeExistingPreview(0, 30, "HTTP 503") };
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);

        vm.ExportExistingOnShopee = true;
        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Empty(export.Requests);
        var ask = Assert.Single(prompts.Confirms);
        Assert.Contains("KHÔNG kiểm được với Hub (HTTP 503)", ask);
        Assert.Contains("số SP trùng thật chưa biết", ask);
    }

    [Fact]
    public void KhoaShop_ImageKeyRongThiDungMaTaiKhoan()
    {
        Assert.Equal("seller-1", MainViewModel.ShopKeyOf(null, "seller-1"));
        Assert.Equal("seller-1", MainViewModel.ShopKeyOf("", "seller-1"));
        Assert.Equal("seller-1", MainViewModel.ShopKeyOf("   ", "seller-1"));
        Assert.Equal("abc", MainViewModel.ShopKeyOf(" abc ", "seller-1"));
    }

    [Fact]
    public async Task Xuat_MauKhacShopShopeeDangGan_HoiLai_MacDinhDung_DongYThiChayLai()
    {
        WriteConfig();
        var export = new FakeExport
        {
            OnExport = (req, _, _) => req.AllowTemplateShopeeShopMismatch
                ? Task.FromResult(Result(req.BatchId, [Path.Combine(req.OutputDirectory, "b_1.xlsx")]))
                : throw new TemplateShopeeShopMismatchException("999", 214522044),
        };
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);
        vm.Selected!.ShopeeShopId = "214522044";

        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Single(export.Requests);
        Assert.Contains("shop_id 999 (ô D2)", Assert.Single(prompts.Confirms));
        Assert.StartsWith("Không xuất", vm.ExportStatus);

        prompts.ConfirmResult = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal(3, export.Requests.Count);
        Assert.True(export.Requests[2].AllowTemplateShopeeShopMismatch);
    }

    [Fact]
    public void UiState_FileHong_GocKhongPhaiObject_CoiNhuChuaLuu()
    {
        var path = Path.Combine(_dir, "ui-state.json");
        foreach (var bad in new[] { "[1,2]", "42", "\"ShopeeSync\"", "{\"screen\":5}", "không phải json" })
        {
            File.WriteAllText(path, bad);
            Assert.Null(new UploadUiState(path).LoadScreen());
        }
        File.WriteAllText(path, "[1]");
        Assert.Equal(AppScreen.Config, NewVm(new FakeExport(), new FakePrompts(), ui: new UploadUiState(path)).Screen);
    }

    [Fact]
    public async Task ShopChuaDongBo_HoiMacDinhKhong_DongYThiChayLaiVoiCoXacNhan()
    {
        WriteConfig();
        var export = new FakeExport
        {
            OnExport = (req, _, _) => req.AllowUnsyncedShopee
                ? Task.FromResult(Result(req.BatchId, [Path.Combine(req.OutputDirectory, "b_1.xlsx")]))
                : throw new ShopeeShopNotReadyException(ShopeeShopNotReadyKind.NeverSynced, "Shop Shopee 1 chưa đồng bộ lần nào — không chống trùng được."),
        };
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);

        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Single(export.Requests);
        Assert.Contains("chưa đồng bộ lần nào", Assert.Single(prompts.Confirms));      // hộp mặc định KHÔNG (Confirm)
        Assert.Empty(prompts.ConfirmsDefaultYes);
        Assert.StartsWith("Không xuất", vm.ExportStatus);

        prompts.ConfirmResult = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal(3, export.Requests.Count);
        Assert.True(export.Requests[2].AllowUnsyncedShopee);
        Assert.Contains("xuất 2 SP", vm.ExportStatus);
    }

    [Fact]
    public async Task DongBoHoiCu_HoiMacDinhCo_TuChoiThiDung()
    {
        WriteConfig();
        var export = new FakeExport
        {
            OnExport = (req, _, _) => req.AllowUnsyncedShopee
                ? Task.FromResult(Result(req.BatchId, [Path.Combine(req.OutputDirectory, "b_1.xlsx")]))
                : throw new ShopeeShopNotReadyException(ShopeeShopNotReadyKind.Stale, "Lần đồng bộ cuối cách đây 30 giờ.", TimeSpan.FromHours(30)),
        };
        var prompts = new FakePrompts { DefaultYesResult = false };
        var vm = NewVm(export, prompts);

        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Contains("30 giờ", Assert.Single(prompts.ConfirmsDefaultYes));           // hộp mặc định CÓ (ConfirmDefaultYes)
        Assert.Empty(prompts.Confirms);
        Assert.Single(export.Requests);

        prompts.DefaultYesResult = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.True(export.Requests[^1].AllowUnsyncedShopee);
    }

    [Fact]
    public async Task GoSoCuaLuot_HopXacNhanNoiRoSkuDaThay_LuotKhac_SoThucSuDuocMo_CanhBaoChuaDongBo()
    {
        WriteConfig();
        var export = new FakeExport
        {
            Unblock = new UnblockPreview(12, 3, 2, 7, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), true, null, 214522044, null),
        };
        export.LedgerByBatch["lot-9"] = 12;
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);
        vm.Selected!.ShopeeShopId = "214522044";
        export.Batches.Add(new ExportBatchInfo("lot-9", vm.Selected.ImageKey, "Shop Một", DateTimeOffset.Now, ExportBatchState.Done, 2, 1, null, null, null, 4));
        await vm.RefreshBatchesAsync();
        vm.SelectedBatch = vm.Batches.Single();

        await vm.MarkBatchNotPushedCommand.ExecuteAsync(null);

        var ask = Assert.Single(prompts.Confirms);
        Assert.Contains("3/12 SKU của lượt đã thấy trên Shopee (vẫn bị chặn theo Hub)", ask);
        Assert.Contains("2 SKU còn nằm ở lượt khác trong sổ — vẫn bị chặn theo lượt đó", ask);
        Assert.Contains("Số SKU THỰC SỰ được mở chặn: 7/12", ask);
        Assert.Contains("CHƯA ĐỒNG BỘ SAU KHI XUẤT LƯỢT NÀY", ask);
        Assert.Contains("đồng bộ trước rồi mới gỡ", ask);
        Assert.Equal(214522044, Assert.Single(export.UnblockCalls).ShopId);
        Assert.Empty(export.LedgerDeleted);

        // Không cảnh báo chưa đồng bộ khi đã đồng bộ sau lượt.
        export.Unblock = new UnblockPreview(12, 0, 0, 12, null, false, null, 214522044, null);
        await vm.MarkBatchNotPushedCommand.ExecuteAsync(null);
        Assert.DoesNotContain("CHƯA ĐỒNG BỘ", prompts.Confirms[1]);
        // Hub lỗi: nói rõ chưa biết SKU nào đã thấy.
        export.Unblock = new UnblockPreview(12, 0, 0, 12, null, false, "HTTP 503", 214522044, null);
        await vm.MarkBatchNotPushedCommand.ExecuteAsync(null);
        Assert.Contains("Không hỏi được Hub (HTTP 503)", prompts.Confirms[2]);
    }

    [Fact]
    public async Task LuotKhongDayLenShopee_HoiKemSoSku_XoaDongSoCuaLuot()
    {
        WriteConfig();
        var export = new FakeExport();
        export.Batches.Add(new ExportBatchInfo("lot-9", "shop-1", "Shop Một", DateTimeOffset.Now, ExportBatchState.Done, 2, 1, null, null, null, 4));
        export.LedgerByBatch["lot-9"] = 12;
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);
        await vm.RefreshBatchesAsync();
        vm.SelectedBatch = vm.Batches.Single();

        await vm.MarkBatchNotPushedCommand.ExecuteAsync(null);
        Assert.Contains("gỡ 12 SKU", Assert.Single(prompts.Confirms));
        Assert.Empty(export.LedgerDeleted);                          // "Không": không gỡ

        prompts.ConfirmResult = true;
        await vm.MarkBatchNotPushedCommand.ExecuteAsync(null);
        Assert.Equal(["lot-9"], export.LedgerDeleted);
        Assert.Contains("đã gỡ 12 SKU", vm.BatchStatus);

        await vm.MarkBatchNotPushedCommand.ExecuteAsync(null);      // sổ đã trống: không hỏi nữa
        Assert.Equal(2, prompts.Confirms.Count);
        Assert.Contains("không có SKU nào", vm.BatchStatus);        // không im lặng: có chữ trong thẻ + dòng log
        Assert.Contains("không có SKU nào", vm.LogText);
    }

    [Fact]
    public async Task Xuat_HubLoiKhiChongTrung_HoiLai_MacDinhDung_DongYThiChayLaiKhongChongTrung()
    {
        WriteConfig();
        var export = new FakeExport
        {
            OnExport = (req, _, _) => req.SkipShopeeCheckOnHubError
                ? Task.FromResult(Result(req.BatchId, [Path.Combine(req.OutputDirectory, "b_1.xlsx")]))
                : throw new ShopeeDuplicateCheckException("HTTP 503"),
        };
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);
        vm.Selected!.ShopeeShopId = "1";

        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Single(export.Requests);
        Assert.Contains("HTTP 503", Assert.Single(prompts.Confirms));
        Assert.StartsWith("Không xuất", vm.ExportStatus);
        Assert.Contains("chưa chống trùng được", vm.ExportStatus);

        prompts.ConfirmResult = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal(3, export.Requests.Count);
        Assert.True(export.Requests[2].SkipShopeeCheckOnHubError);
        Assert.Equal(export.Requests[1].BatchId, export.Requests[2].BatchId);
        Assert.Contains("xuất 2 SP", vm.ExportStatus);
    }

    [Fact]
    public void ShopIdShopee_LuuDoc_GiuTruongLa_OSaiThiBaoLoi()
    {
        WriteConfig();
        var vm = NewVm(new FakeExport(), new FakePrompts());
        vm.Selected!.ShopeeShopId = " 214522044 ";
        Assert.True(vm.TrySave());
        var a = new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")).Load().Accounts.Single();
        Assert.Equal(214522044, a.ShopeeShopId);
        Assert.Equal("MatKhau#1", a.ShopeePassword);   // trường cũ giữ nguyên
        Assert.Equal("214522044", NewVm(new FakeExport(), new FakePrompts()).Selected!.ShopeeShopId);

        vm.Selected.ShopeeShopId = "abc";
        Assert.False(vm.TrySave());
        Assert.Contains(vm.Errors, e => e.Contains("shop_id", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GoiYGanShop_KhopDungMotTenThiTuDien_ChiMotLanMoiPhien_NhieuShopCungTenThiDeUserChon()
    {
        WriteConfig();
        var shopee = new FakeShopee();
        shopee.Shops.Add(Shop(214522044, "shop một"));
        shopee.Shops.Add(Shop(999, "khác"));
        var vm = NewVm(new FakeExport(), new FakePrompts(), shopee: shopee);   // mở app: tự đọc danh sách shop + gợi ý

        Assert.Equal("214522044", vm.Selected!.ShopeeShopId);     // nhãn "Shop Một" khớp tên "shop một"
        Assert.Contains("Tự gắn theo tên", vm.ShopeeShopsStatus);
        Assert.Contains("214522044", vm.ShopeeLinkedText);
        Assert.Equal(214522044, vm.PickedShopeeShop!.ShopId);
        Assert.Equal("gắn: Shop Một", vm.HubShops.Single(h => h.ShopId == 214522044).LinkedText);
        Assert.Equal("chưa gắn", vm.HubShops.Single(h => h.ShopId == 999).LinkedText);

        // User xoá trắng: làm mới KHÔNG tự điền lại (mỗi shop chỉ tự gắn một lần trong phiên).
        vm.Selected.ShopeeShopId = "";
        await vm.RefreshShopeeShopsAsync();
        Assert.Equal("", vm.Selected.ShopeeShopId);
        Assert.DoesNotContain("Tự gắn theo tên", vm.ShopeeShopsStatus);

        // Phiên mới, hai shop cùng tên: không đoán.
        shopee.Shops.Add(Shop(555, "Shop Một"));
        var vm2 = NewVm(new FakeExport(), new FakePrompts(), shopee: shopee);
        Assert.Equal("", vm2.Selected!.ShopeeShopId);
        Assert.Contains("Chưa gắn shop Shopee", vm2.ShopeeLinkedText);

        // User chọn trong danh sách → gắn.
        vm2.PickedShopeeShop = vm2.HubShops.Single(s => s.ShopId == 555);
        Assert.Equal("555", vm2.Selected.ShopeeShopId);
    }

    [Fact]
    public async Task ManDongBo_ChonShop_TaiDungSp_TabTrangThai_SkuTrungKhongPhanBietHoaThuong_Tim_ItemIdGoc_Link()
    {
        WriteConfig();
        var shopee = new FakeShopee();
        shopee.Shops.Add(Shop(7, "x"));
        shopee.Shops.Add(Shop(8, "y", At.AddDays(-3), dup: 1));
        shopee.Products[7] =
        [
            Product(101, "N0027", "live"), Product(102, "n0027 ", "draft"), Product(103, "B00002", "live"),
            Product(104, "B00003", "draft") with { CreatedAt = At.AddDays(-9), ModifiedAt = At.AddDays(-1) },
            Product(105, "N0027", "live", gone: true), Product(106, "N0027", "live"),
        ];
        shopee.Products[8] = [Product(201, "Z1", "live")];
        shopee.SourceSkus["b00002"] = 47908509202;            // file nguồn ghi chữ thường — vẫn tra được
        var vm = NewVm(new FakeExport(), new FakePrompts(), shopee: shopee);
        vm.Selected!.ShopeeShopId = "7";                      // shop app gắn shop 7 → dùng file nguồn của shop đó

        // Shop hiện cảnh báo quá 24 giờ, số SKU trùng.
        var y = vm.HubShops.Single(h => h.ShopId == 8);
        Assert.True(y.IsStale);
        Assert.Contains("quá 24 giờ", y.StaleText);
        Assert.Contains("SKU trùng 1", y.CountsText);
        Assert.False(vm.HubShops.Single(h => h.ShopId == 7).IsStale);

        vm.SelectedHubShop = vm.HubShops.Single(h => h.ShopId == 7);
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal(7, shopee.ProductCalls.Last());
        Assert.True(vm.IsShopeeTabLive);                                                         // mặc định tab "Đang hoạt động"
        Assert.Equal([101L, 103, 106], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.IsShopeeTabAll = true;
        Assert.Equal([101L, 102, 103, 104, 106], vm.ShopeeProducts.Select(r => r.ItemId));      // Tất cả = SP còn
        Assert.Equal("Tất cả (5)", vm.ShopeeTabAllText);
        Assert.Equal("Không còn (1)", vm.ShopeeTabGoneText);
        Assert.Equal([true, true, false, false, true], vm.ShopeeProducts.Select(r => r.DuplicateSku));   // N0027 ×3, khác hoa thường
        Assert.Equal("47908509202", vm.ShopeeProducts.Single(r => r.ItemId == 103).SourceItemId);
        var r104 = vm.ShopeeProducts.Single(r => r.ItemId == 104);
        Assert.Equal((BatchRow.Short(At.AddDays(-9)), BatchRow.Short(At.AddDays(-1))), (r104.Created, r104.Modified));
        Assert.Contains("Lần đồng bộ cuối", vm.ShopeeProductsStatus);

        vm.ShopeeSkuFilter = "4790850";                           // tìm theo itemId gốc
        Assert.Equal([103L], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.ShopeeSkuFilter = "n0027";                             // theo SKU, không phân biệt hoa thường
        Assert.Equal([101L, 102, 106], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.ShopeeSkuFilter = "";

        vm.IsShopeeTabDraft = true;
        Assert.Equal([102L, 104], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.ShopeeDuplicatesOnly = true;
        Assert.Equal([102L], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.ShopeeDuplicatesOnly = false;
        vm.IsShopeeTabGone = true;
        var gone = Assert.Single(vm.ShopeeProducts);
        Assert.Equal(105, gone.ItemId);
        Assert.False(gone.DuplicateSku);                    // SP đã mất không tính trùng
        Assert.StartsWith("không còn", gone.StatusText);

        vm.IsShopeeTabAll = true;
        vm.OpenShopeeProductCommand.Execute(vm.ShopeeProducts.Single(r => r.ItemId == 102));
        vm.OpenShopeeProductCommand.Execute(vm.ShopeeProducts.Single(r => r.ItemId == 101));
        Assert.Equal(["https://banhang.shopee.vn/portal/product/unpublished/102", "https://banhang.shopee.vn/portal/product/101"],
            shopee.Opened);

        // Chọn shop khác → tải đúng SP shop đó.
        vm.SelectedHubShop = y;
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal([201L], vm.ShopeeProducts.Select(r => r.ItemId));
    }

    [Fact]
    public void HaiMan_LanDauMoManCauHinh_NhoManDangMo_NutXemChuyenManVaChonDungShop()
    {
        WriteConfig();
        var shopee = new FakeShopee();
        shopee.Shops.Add(Shop(7, "x"));
        shopee.Shops.Add(Shop(214522044, "khác tên"));
        shopee.Products[214522044] = [Product(9, "B1", "live")];
        var ui = new UploadUiState(Path.Combine(_dir, "ui-state.json"));
        var vm = NewVm(new FakeExport(), new FakePrompts(), shopee: shopee, ui: ui);

        Assert.Equal(AppScreen.Config, vm.Screen);             // lần đầu: màn cấu hình
        Assert.True(vm.ShowExportPanel);
        Assert.False(vm.ViewLinkedShopeeShopCommand.CanExecute(null));   // chưa gắn shop

        vm.Selected!.ShopeeShopId = "214522044";
        Assert.StartsWith("Đã đồng bộ lúc", vm.LinkedSyncSummary);
        Assert.Contains("3 SP", vm.LinkedSyncSummary);
        Assert.True(vm.ViewLinkedShopeeShopCommand.CanExecute(null));
        vm.SelectedHubShop = vm.HubShops.Single(h => h.ShopId == 7);   // màn 1 đang xem shop KHÁC
        vm.ViewLinkedShopeeShopCommand.Execute(null);

        Assert.Equal(AppScreen.ShopeeSync, vm.Screen);
        Assert.False(vm.ShowExportPanel);
        Assert.Equal(214522044, vm.SelectedHubShop!.ShopId);
        Assert.Equal([9L], vm.ShopeeProducts.Select(r => r.ItemId));

        // Mở lại app: nhớ màn đang mở.
        Assert.Equal(AppScreen.ShopeeSync, NewVm(new FakeExport(), new FakePrompts(), shopee: shopee, ui: new UploadUiState(Path.Combine(_dir, "ui-state.json"))).Screen);
        vm.IsConfigScreen = true;
        Assert.Equal(AppScreen.Config, NewVm(new FakeExport(), new FakePrompts(), shopee: shopee, ui: new UploadUiState(Path.Combine(_dir, "ui-state.json"))).Screen);

        // Tab "Cấu hình" cũng được nhớ; ShowExportPanel chỉ ở tab Xuất Excel.
        vm.IsSettingsScreen = true;
        Assert.Equal(AppScreen.Settings, vm.Screen);
        Assert.False(vm.IsConfigScreen);
        Assert.False(vm.ShowExportPanel);
        var reopened = NewVm(new FakeExport(), new FakePrompts(), shopee: shopee, ui: new UploadUiState(Path.Combine(_dir, "ui-state.json")));
        Assert.Equal(AppScreen.Settings, reopened.Screen);
        Assert.True(reopened.IsSettingsScreen);
    }

    [Fact]
    public void BatPhanTrinhDuyet_NapManDaLuu_DongBoVeManXuat_CauHinhGiuNguyen()
    {
        WriteConfig();
        var ui = new UploadUiState(Path.Combine(_dir, "ui-state.json"));
        MainViewModel BrowserVm() => new(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")), a => a(), _ => true, null,
            new NoImportPrompts(), new FakeExport(), new FakePrompts(), showBrowserFeatures: true, uiState: ui);

        ui.SaveScreen("ShopeeSync");
        Assert.Equal(AppScreen.Config, BrowserVm().Screen);       // browser mode không có màn đồng bộ
        ui.SaveScreen("Settings");
        Assert.Equal(AppScreen.Settings, BrowserVm().Screen);     // còn tab Cấu hình để với tới proxy / nhịp chạy
        ui.SaveScreen("Config");
        Assert.Equal(AppScreen.Config, BrowserVm().Screen);
    }

    [Fact]
    public void ManDaLuuKhongHopLe_VeManXuat()
    {
        var path = Path.Combine(_dir, "ui-state.json");
        var ui = new UploadUiState(path);
        foreach (var bad in new[] { "3", "99", "-1", "Config, Settings", "settings2", "" })
        {
            ui.SaveScreen(bad);
            var vm = NewVm(new FakeExport(), new FakePrompts(), ui: ui);
            Assert.Equal(AppScreen.Config, vm.Screen);
            Assert.True(vm.IsConfigScreen);
        }
        ui.SaveScreen("Settings");
        Assert.Equal(AppScreen.Settings, NewVm(new FakeExport(), new FakePrompts(), ui: ui).Screen);
    }

    [Fact]
    public void KhungCanhBao_SuaOSinhCanhBaoMoi_BaoDoiShowWarningsPanel()
    {
        // Browser mode (còn kiểm proxy): có key Kiot chung mà vùng còn "random" → cảnh báo mới sau khi sửa ô.
        var vm = new MainViewModel(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")), a => a(), _ => true, null,
            new NoImportPrompts(), new FakeExport(), new FakePrompts(), showBrowserFeatures: true);
        Assert.False(vm.ShowWarningsPanel);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Settings.KiotKey = "key-kiot-abcdefgh1234";

        Assert.True(vm.HasWarnings);
        Assert.Contains(nameof(MainViewModel.ShowWarningsPanel), changed);
        Assert.True(vm.ShowWarningsPanel);
    }

    [Fact]
    public void KhungCanhBao_HienOMoiManTruManDongBo_VaBaoDoiKhiDoiMan()
    {
        File.WriteAllText(FilePath, "{ hỏng");     // file hỏng → đổi tên + cảnh báo ghim
        var vm = NewVm(new FakeExport(), new FakePrompts());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.True(vm.HasWarnings);
        Assert.True(vm.ShowWarningsPanel);                 // màn Xuất Excel
        vm.IsSettingsScreen = true;
        Assert.True(vm.ShowWarningsPanel);                 // tab Cấu hình
        vm.IsSyncScreen = true;
        Assert.False(vm.ShowWarningsPanel);                // màn Đồng bộ Shopee thì ẩn
        Assert.Contains(nameof(MainViewModel.ShowWarningsPanel), changed);
        vm.IsConfigScreen = true;
        Assert.True(vm.ShowWarningsPanel);
    }

    [Fact]
    public void BaoCao_DaCoTrenShopee_ThieuSku_TrungSku()
    {
        var r = new MassUploadExportResult("lot", [], 0, 3, 0, [], [], [], [], [], [], [], 0, [], false,
            AlreadyOnShopee: [new ExportItemNote(2, 100, "l2", "đã có trên Shopee: SKU B00001, id 9, trạng thái live, đồng bộ lúc 20/11 10:00")],
            MissingSku: [new ExportSourceSkuNote(3, "l3", 200, "", "thiếu SKU — dòng 3")],
            SkuConflicts: [new ExportSourceSkuNote(4, "l4", 300, "B00004", "SKU B00004 trùng ở dòng 4, 5 (SP khác nhau) — không xuất")]);

        var lines = MainViewModel.DescribeResult(r);

        Assert.Contains("Đã có trên Shopee — dòng 2 (SP 100): đã có trên Shopee: SKU B00001, id 9, trạng thái live, đồng bộ lúc 20/11 10:00", lines);
        Assert.Contains("Thiếu SKU — dòng 3: l3", lines);
        Assert.Contains("Trùng SKU — dòng 4 (SP 300): SKU B00004 trùng ở dòng 4, 5 (SP khác nhau) — không xuất", lines);
    }

    // ─────────────── GĐ8d: dữ liệu đã sửa từ Excel nguồn ───────────────

    [Fact]
    public void BaoCao_DuLieuSuaTuExcel_DemTheoTungPhan_CanhBaoGiaTheoSp()
    {
        var r = Result("lot", [@"D:\ra\a_1.xlsx"]) with
        {
            EditReport = new ExportEditReport(10, 8, 7, 9, 6),
            EditNotes = [new ExportItemNote(4, 44, "l4", "giá bán \"liên hệ\" ở file nguồn không đọc được → dùng giá cào")],
            Notices = ["Sheet \"Shop A\" thiếu cột \"Mô tả sản phẩm\" (mô tả) → phần đó dùng dữ liệu cào."],
        };

        var lines = MainViewModel.DescribeResult(r);

        Assert.Contains("Dữ liệu sửa từ Excel (trên 10 SP đã xuất): dùng tên 8, mô tả 7, giá 9; rơi về dữ liệu cào: tên 2, mô tả 3, giá 1 " +
                        "(4 SP có ít nhất một phần dùng dữ liệu cào).", lines);
        Assert.Contains("Dữ liệu sửa — dòng 4 (SP 44): giá bán \"liên hệ\" ở file nguồn không đọc được → dùng giá cào", lines);
        Assert.Contains("Lưu ý: Sheet \"Shop A\" thiếu cột \"Mô tả sản phẩm\" (mô tả) → phần đó dùng dữ liệu cào.", lines);
        // Nguồn không đọc cột sửa: không có dòng nào về dữ liệu sửa.
        Assert.DoesNotContain(MainViewModel.DescribeResult(Result("lot", [@"D:\ra\a_1.xlsx"])), l => l.Contains("Excel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Xuat_CoDuLieuSua_TomTatVaChiTietHienOKetQua()
    {
        WriteConfig();
        var export = new FakeExport
        {
            OnExport = (req, _, _) => Task.FromResult(Result(req.BatchId, [Path.Combine(req.OutputDirectory, "a_1.xlsx")]) with
            {
                EditReport = new ExportEditReport(2, 2, 1, 2, 1),
            }),
        };
        var vm = NewVm(export, new FakePrompts());
        vm.Settings.ExportDirectory = @"D:\ra";

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Contains("dữ liệu sửa từ Excel: tên 2/2, mô tả 1/2, giá 2/2", vm.ExportStatus);
        Assert.Contains("rơi về dữ liệu cào: tên 0, mô tả 1, giá 0 (1 SP", vm.ExportResultText);
    }

    // ── Xuất lại SP của lượt cũ (v7) ───────────────────────────────────────────────────────────────────────────────

    private static readonly DateTimeOffset LedgerAt = new(2026, 12, 1, 3, 0, 0, TimeSpan.Zero);

    private static LedgerBlockedException TwoBatches() => new(
    [
        new LedgerBlockedBatch("lot-9", LedgerAt, "Shop Một", 5, 120, 3, @"D:\xuat"),
        new LedgerBlockedBatch("lot-7", null, "", 2, 10, 0, null),
    ]);

    private FakeExport LedgerExport(out string good, out string locked, out string other)
    {
        good = Path.Combine(_dir, "cu_1.xlsx");
        other = Path.Combine(_dir, "cu_notes.txt");
        locked = Path.Combine(_dir, "cu_2.xlsx");
        File.WriteAllText(good, "x");
        File.WriteAllText(other, "x");
        File.WriteAllText(locked, "x");
        var export = new FakeExport
        {
            OnExport = (req, _, _) => req.ReplaceLedgerBatches
                ? Task.FromResult(Result(req.BatchId, [Path.Combine(req.OutputDirectory, "b_1.xlsx")]))
                : throw TwoBatches(),
            Unblock = new UnblockPreview(120, 4, 0, 116, LedgerAt.AddDays(-1), true, null, 214522044, LedgerAt),
        };
        export.LedgerByBatch["lot-9"] = 120;
        export.LedgerByBatch["lot-7"] = 10;
        return export;
    }

    [Fact]
    public async Task XuatLai_Co_GoSoXoaFileDaGhiDanh_ChayLaiVoiCo_FileKhongXoaDuocThiCanhBao_LuotCuChuaGhiFileThiBaoXoaTay()
    {
        WriteConfig();
        var export = LedgerExport(out var good, out var locked, out var other);
        export.BatchFiles["lot-9"] = [good, locked, other, Path.Combine(_dir, "khong-con.xlsx")];
        var prompts = new FakePrompts { ConfirmResult = true };
        var vm = NewVm(export, prompts);

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))   // đang mở trong Excel
            await vm.ExportCommand.ExecuteAsync(null);

        var prompt = Assert.Single(prompts.Confirms);
        Assert.Contains("Lượt " + LedgerAt.ToLocalTime().ToString("dd/MM HH:mm", System.Globalization.CultureInfo.InvariantCulture), prompt);
        Assert.Contains("Shop Một", prompt);
        Assert.Contains("chặn 5 SP", prompt);
        Assert.Contains("3 file", prompt);
        Assert.Contains("!!! CHƯA ĐỒNG BỘ SAU KHI XUẤT", prompt);
        Assert.Contains("Có = coi các lượt đó là KHÔNG đẩy lên Shopee", prompt);
        Assert.Contains("ĐĂNG TRÙNG — chọn Không", prompt);
        Assert.Equal(["lot-9", "lot-7"], export.UnblockCalls.Select(c => c.BatchId));    // xem trước từng lượt
        Assert.Equal(["lot-9", "lot-7"], export.LedgerDeleted);
        Assert.False(File.Exists(good));                                                  // file đã ghi danh bị xoá
        Assert.True(File.Exists(locked));                                                 // đang mở → còn, chỉ cảnh báo
        Assert.True(File.Exists(other));                                                  // không phải .xlsx → không đụng
        Assert.Equal(2, export.Requests.Count);
        Assert.False(export.Requests[0].ReplaceLedgerBatches);
        Assert.True(export.Requests[1].ReplaceLedgerBatches);
        Assert.Equal(export.Requests[0].BatchId, export.Requests[1].BatchId);
        Assert.Contains("CẢNH BÁO", vm.ExportStatus);
        Assert.Contains(locked, vm.ExportStatus);
        Assert.Contains("lot-7 chưa ghi danh sách file — xoá tay file cũ nếu còn", vm.LogText);
        Assert.Contains("Đã xoá file cũ: " + good, vm.LogText);
    }

    [Fact]
    public async Task XuatLai_Khong_KhongGoSoKhongXoaFile_ChayLaiVoiCoDeBoSpCu()
    {
        WriteConfig();
        var export = LedgerExport(out var good, out _, out _);
        export.BatchFiles["lot-9"] = [good];
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Single(prompts.Confirms);
        Assert.Empty(export.LedgerDeleted);
        Assert.Empty(export.FilesForgotten);
        Assert.True(File.Exists(good));
        Assert.Equal(2, export.Requests.Count);
        Assert.True(export.Requests[1].ReplaceLedgerBatches);
        Assert.Contains("xuất 2 SP", vm.ExportStatus);
        Assert.DoesNotContain("CẢNH BÁO", vm.ExportStatus);
    }

    [Fact]
    public async Task XuatLai_HubLoiKhiXemTruoc_VanHoi_KhongBoSot()
    {
        WriteConfig();
        var export = LedgerExport(out _, out _, out _);
        export.Unblock = new UnblockPreview(120, 0, 0, 120, null, false, "503", 214522044, LedgerAt);
        var prompts = new FakePrompts { ConfirmResult = false };
        var vm = NewVm(export, prompts);

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Contains("Không hỏi được Hub (503)", Assert.Single(prompts.Confirms));
        Assert.True(export.Requests[1].ReplaceLedgerBatches);
    }
    // ─────────────── đóng app giữa lúc xuất: không hộp thoại / không mở thư mục ───────────────

    [Fact]
    public async Task DongApGiuaLucXuat_MauDoiShop_KhongHoiGi_RoiXuongNhanhHuy()
    {
        WriteConfig();
        var gate = new TaskCompletionSource();
        var export = new FakeExport { OnExport = async (_, _, _) => { await gate.Task; throw new TemplateShopChangedException("999", "214522044"); } };
        var prompts = new FakePrompts { ConfirmResult = true };
        var vm = NewVm(export, prompts);

        var run = vm.ExportCommand.ExecuteAsync(null);
        Assert.True(vm.IsExporting);
        var shutdown = vm.ShutdownAsync();      // đóng app: huỷ lượt xuất, đợi nó dừng
        gate.SetResult();                        // Export vẫn ném "mẫu đổi shop" (tới sau lúc huỷ)
        await shutdown;
        await run;

        Assert.Empty(prompts.Confirms);          // KHÔNG hộp thoại lúc đóng (lối không tương tác = huỷ)
        Assert.Empty(prompts.ConfirmsDefaultYes);
        Assert.Single(export.Requests);          // không chạy lại với cờ AllowTemplateShopChange
        Assert.StartsWith("Đã huỷ", vm.ExportStatus);
        Assert.False(vm.IsExporting);
    }

    [Fact]
    public async Task DongApGiuaLucXuat_LoiSoSkuDaXuat_KhongHoiGoSo_KhongXoaFile()
    {
        WriteConfig();
        var gate = new TaskCompletionSource();
        var export = new FakeExport
        {
            OnExport = async (_, _, _) => { await gate.Task; throw new LedgerBlockedException([new LedgerBlockedBatch("lo-1", DateTimeOffset.UtcNow, "Shop", 5, 5, 1, "out")]); },
        };
        var prompts = new FakePrompts { ConfirmResult = true };
        var vm = NewVm(export, prompts);

        var run = vm.ExportCommand.ExecuteAsync(null);
        var shutdown = vm.ShutdownAsync();
        gate.SetResult();
        await shutdown;
        await run;

        Assert.Empty(prompts.Confirms);
        Assert.Empty(export.LedgerDeleted);      // không gỡ sổ SKU, không xoá file cũ
        Assert.Single(export.Requests);
    }

    [Fact]
    public async Task DongApGiuaLucXuat_XuatXongSauLucHuy_KhongMoThuMuc()
    {
        WriteConfig();
        var gate = new TaskCompletionSource();
        var export = new FakeExport
        {
            OnExport = async (req, _, _) => { await gate.Task; return Result(req.BatchId, [Path.Combine(req.OutputDirectory, "a_1.xlsx")]); },
        };
        var prompts = new FakePrompts();
        var vm = NewVm(export, prompts);

        var run = vm.ExportCommand.ExecuteAsync(null);
        var shutdown = vm.ShutdownAsync();
        gate.SetResult();
        await shutdown;
        await run;

        Assert.Empty(prompts.Opened);            // không bật Explorer lúc đóng
    }

    [Fact]
    public async Task SauKhiDongApRoi_BamXuat_KhongBatDauLuotMoi()
    {
        WriteConfig();
        var export = new FakeExport();
        var vm = NewVm(export, new FakePrompts());
        await vm.ShutdownAsync();

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Empty(export.Requests);
    }

    // ─────────────── cổng cập nhật: tự gắn theo tên không phải "việc dở" của người dùng ───────────────

    [Fact]
    public async Task TuGanTheoTen_DatIsDirty_NhungKhongTinhLaNguoiDungSua_NguoiDungSuaThiTinh_LuuThiHet()
    {
        WriteConfig();
        var shopee = new FakeShopee();
        shopee.Shops.Add(Shop(214522044, "shop một"));
        var vm = NewVm(new FakeExport(), new FakePrompts(), shopee: shopee);   // mở app: tự gắn theo tên

        Assert.Equal("214522044", vm.Selected!.ShopeeShopId);
        Assert.True(vm.IsDirty);                 // vẫn nhắc "bấm Lưu để giữ" + hỏi lúc đóng app
        Assert.False(vm.HasUserEdits);           // nhưng KHÔNG chặn cập nhật do Hub đẩy

        await vm.RefreshShopeeShopsAsync();      // nhịp 5 phút
        Assert.False(vm.HasUserEdits);

        vm.Selected.Label = "Shop Một (sửa)";
        Assert.True(vm.HasUserEdits);
        Assert.True(vm.TrySave());
        Assert.False(vm.HasUserEdits);
        Assert.False(vm.IsDirty);
    }

    // ─────────────── bộ che lỗi gọi từ luồng nền ───────────────

    [Fact]
    public async Task RedactAnyThread_DungBanChup_KhongNemKhiFormDangDoi_VaCheDuKey()
    {
        WriteConfig();
        var vm = NewVm(new FakeExport(), new FakePrompts());
        vm.Selected!.ShopeePassword = "MatKhau-Rat-Bi-Mat-99";
        Assert.DoesNotContain("MatKhau-Rat-Bi-Mat-99", await Task.Run(() => vm.RedactAnyThread("loi: MatKhau-Rat-Bi-Mat-99 sai")));

        var stop = false;
        var worker = Task.Run(() =>
        {
            var n = 0;
            while (!Volatile.Read(ref stop))
            {
                var t = vm.RedactAnyThread("x MatKhau-Rat-Bi-Mat-99 y");   // không được ném dù form đang bị sửa ở luồng khác
                if (t.Contains("MatKhau-Rat-Bi-Mat-99")) return "không che: " + t;
                n++;
            }
            return n > 0 ? null : "chưa chạy";
        });
        for (var i = 0; i < 300; i++)
        {
            vm.Selected.OwnKiotKey = "kiot-key-" + i;
            vm.Settings.KiotKey = "chung-" + i;
        }
        Volatile.Write(ref stop, true);
        Assert.Null(await worker);
    }

    [Fact]
    public async Task AllowDuplicateLinks_MacDinhBat_GiuNguyenSauXuatVaDoiShop_TruyenVaoRequest()
    {
        WriteConfig();
        var seen = new List<bool>();
        var export = new FakeExport
        {
            OnExport = (req, _, _) =>
            {
                seen.Add(req.AllowDuplicateLinks);
                return Task.FromResult(Result(req.BatchId, [Path.Combine(req.OutputDirectory, "a_1.xlsx")]));
            },
        };
        var vm = NewVm(export, new FakePrompts());
        vm.Settings.ExportDirectory = @"D:\ra";

        Assert.True(vm.AllowDuplicateLinks);
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.True(vm.AllowDuplicateLinks);   // không tự tắt sau lượt xuất

        vm.AllowDuplicateLinks = false;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.False(vm.AllowDuplicateLinks);
        Assert.Equal([true, false], seen);
    }

    [Fact]
    public async Task XoaTatCaAnhTam_BoLuotDaXoa_GoiMoiLuotChuaXoa_VaTaiLaiDanhSach()
    {
        WriteConfig();
        var export = new FakeExport();
        export.Batches.AddRange([
            new("lot-1", "k1", "Shop 1", DateTimeOffset.Now, ExportBatchState.Done, 10, 1, @"D:\ra", null, null, 25),
            new("lot-2", "k1", "Shop 1", DateTimeOffset.Now, ExportBatchState.Done, 5, 1, @"D:\ra", null, DateTimeOffset.Now, 10), // đã xoá
            new("lot-3", "k2", "Shop 2", DateTimeOffset.Now, ExportBatchState.Cancelled, 0, 0, @"D:\ra", null, null, 100),
        ]);
        export.OnClear = id =>
        {
            var idx = export.Batches.FindIndex(b => b.BatchId == id);
            if (idx >= 0) export.Batches[idx] = export.Batches[idx] with { ClearedAt = DateTimeOffset.Now };
            return Task.FromResult(new BatchClearResult(id == "lot-1" ? 20 : 100, 0, 1, 0));
        };
        var prompts = new FakePrompts { ConfirmResult = true };
        var vm = NewVm(export, prompts);
        await vm.RefreshBatchesAsync();

        Assert.True(vm.ClearAllBatchesCommand.CanExecute(null));
        await vm.ClearAllBatchesCommand.ExecuteAsync(null);

        Assert.Equal(["lot-1", "lot-3"], export.Cleared);
        Assert.Contains("2/2 lượt", vm.BatchStatus);
        Assert.Contains("120 ảnh", vm.BatchStatus);
        Assert.False(vm.ClearAllBatchesCommand.CanExecute(null));   // mọi lượt đã xoá → nút tắt
    }

    [Fact]
    public void GhiLogTuDong_DonNhieuNghinDong_GomMotLuotVaCatDungMaxLogLines()
    {
        WriteConfig();
        var uiQueue = new Queue<Action>();
        var vm = new MainViewModel(
            new SellerAccountStore(FilePath, log: _ => { }),
            ui: a => uiQueue.Enqueue(a),
            confirm: _ => true,
            export: new FakeExport(),
            exportPrompts: new FakePrompts());
        while (uiQueue.Count > 0) uiQueue.Dequeue()();
        var changes = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.LogText)) changes++; };

        for (var i = 1; i <= MainViewModel.MaxLogLines + 500; i++)
            vm.GhiLogTuDong($"dòng {i}");

        Assert.Single(uiQueue);   // chỉ xếp 1 lượt xả duy nhất lên UI
        while (uiQueue.Count > 0) uiQueue.Dequeue()();
        Assert.Equal(1, changes); // chỉ cập nhật LogText đúng 1 lần
        var lines = vm.LogText.Split(Environment.NewLine);
        Assert.Equal(MainViewModel.MaxLogLines, lines.Length);
        Assert.EndsWith($"dòng {MainViewModel.MaxLogLines + 500}", lines[^1]);
    }
}
