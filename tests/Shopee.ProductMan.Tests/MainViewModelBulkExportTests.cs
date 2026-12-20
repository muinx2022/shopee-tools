using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.MassUpload.Images;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Forms;
using Shopee.Upload.Import;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Kiểm xuất hàng loạt từ 1 file Excel gốc + 1 (bộ) file mẫu mass upload dùng chung: khớp sheet theo tên shop / dùng chung 1 sheet,
/// giữ riêng ImageKey & ShopeeShopId & Defaults cho từng shop, hỏi 1 lần cho shop đồng bộ cũ / chưa đồng bộ, huỷ giữa chừng, lưu cấu hình chung.</summary>
public sealed class MainViewModelBulkExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-bulk-export-tests-" + Guid.NewGuid().ToString("N"));

    public MainViewModelBulkExportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string FilePath => Path.Combine(_dir, "seller-accounts.json");

    private sealed class FakeBulkExport : IExportService
    {
        public string? HubProblem { get; set; }
        public string HubConfigPath => "hub.json";
        public List<MassUploadExportRequest> Requests { get; } = [];
        public List<(string Workbook, IReadOnlyList<string> Sheets, int From, int To)> BatchReads { get; } = [];
        public Dictionary<string, IReadOnlyList<string>> Sheets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ExportSourceReadResult> Preloaded { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Func<MassUploadExportRequest, IProgress<ExportProgress>, CancellationToken, Task<MassUploadExportResult>>? OnExport { get; set; }

        public Task<MassUploadExportResult> ExportAsync(MassUploadExportRequest request, IProgress<ExportProgress> progress, CancellationToken ct)
        {
            Requests.Add(request);
            return OnExport?.Invoke(request, progress, ct)
                ?? Task.FromResult(OkResult(request.BatchId, [Path.Combine(request.OutputDirectory, $"{request.ShopLabel}_100009_1.xlsx")]));
        }

        public Task<IReadOnlyList<string>> ListSheetsAsync(string workbookPath, CancellationToken ct = default) =>
            Task.FromResult(Sheets.TryGetValue(workbookPath, out var s) ? s : throw new IOException("không đọc được sheet"));

        public Task<IReadOnlyDictionary<string, ExportSourceReadResult>> ReadSourcesBatchAsync(
            string workbookPath, IReadOnlyList<string> sheets, int fromRow, int toRow, CancellationToken ct = default)
        {
            BatchReads.Add((workbookPath, sheets, fromRow, toRow));
            return Task.FromResult<IReadOnlyDictionary<string, ExportSourceReadResult>>(
                new Dictionary<string, ExportSourceReadResult>(Preloaded, StringComparer.OrdinalIgnoreCase));
        }

        public Task<string> DescribeTemplateAsync(string path, CancellationToken ct = default) => Task.FromResult("nâng cao · ngành 100009");
        public Task<IReadOnlyList<ExportBatchInfo>> ListBatchesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ExportBatchInfo>>([]);
        public Task<BatchClearResult> ClearBatchAsync(string batchId, CancellationToken ct = default) => Task.FromResult(new BatchClearResult(0, 0, 0, 0));
        public Task<int> RetryFailedImagesAsync(string shopKey, CancellationToken ct = default) => Task.FromResult(0);
        public Task<SourceImageStatsResponse> GetHubStorageAsync(CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<SourceImageDeleteAllResponse> DeleteAllSourceImagesAsync(CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> CountBatchesUsingHubSourcesAsync(CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> MarkHubSourcesDeletedAsync(DateTimeOffset at, CancellationToken ct = default) => Task.FromResult(0);
        public Task<ShopeeExistingPreview> CountExistingOnShopeeAsync(MassUploadExportRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ShopeeExistingPreview(0, 0, null));
        public Task<UnblockPreview> PreviewUnblockBatchAsync(string batchId, long? shopeeShopId, IReadOnlyList<string> shopKeys, CancellationToken ct = default) =>
            Task.FromResult(new UnblockPreview(0, 0, 0, 0, null, false, null, shopeeShopId, null));
        public Task<int> CountBatchExportedSkusAsync(string batchId, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteBatchExportedSkusAsync(string batchId, CancellationToken ct = default) => Task.FromResult(0);
        public Task<IReadOnlyList<string>> ListBatchFilesAsync(string batchId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<int> ForgetBatchFilesAsync(string batchId, CancellationToken ct = default) => Task.FromResult(0);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakePrompts : IExportPrompts
    {
        public bool ConfirmResult;
        public bool DefaultYesResult = true;
        public List<string> Confirms { get; } = [];
        public List<string> ConfirmsDefaultYes { get; } = [];
        public List<string> Opened { get; } = [];

        public string? PickWorkbook(string? current) => null;
        public IReadOnlyList<string> PickTemplates() => [];
        public string? PickImage(string? current) => null;
        public string? PickFolder(string? current) => null;
        public bool Confirm(string title, string message) { Confirms.Add(message); return ConfirmResult; }
        public bool ConfirmDefaultYes(string title, string message) { ConfirmsDefaultYes.Add(message); return DefaultYesResult; }
        public bool ConfirmTyped(string title, string message, string requiredText) => false;
        public void OpenFolder(string path) => Opened.Add(path);
    }

    private sealed class NoImportPrompts : IImportPrompts
    {
        public string? PickPasswordFile() => null;
        public OverwriteChoice AskOverwrite(int accounts, int fields) => OverwriteChoice.Cancel;
        public void ShowSummary(string title, string text, bool isError = false) { }
    }

    private static MassUploadExportResult OkResult(string batchId, IReadOnlyList<string> files) =>
        new(batchId, files, 3, 3, 0, [], [], [], [], [], [], [], 0, [], true);

    private MainViewModel NewVm(FakeBulkExport export, FakePrompts prompts) =>
        new(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")), a => a(), _ => true,
            prompts: new NoImportPrompts(), export: export, exportPrompts: prompts, showBrowserFeatures: false);

    private string WriteAccounts(params SellerAccount[] accounts)
    {
        var wb = Path.Combine(_dir, "goc.xlsx");
        File.WriteAllText(wb, "placeholder");
        var tpl = Path.Combine(_dir, "mau-chung.xlsx");
        File.WriteAllText(tpl, "placeholder");
        var data = new SellerAccountsData
        {
            Settings = new SellerUploadSettings
            {
                SizeChartImagePath = Path.Combine(_dir, "size.jpg"),
                ExportDirectory = Path.Combine(_dir, "out"),
                SharedWorkbookPath = wb,
                SharedTemplatePaths = [tpl],
            },
            Accounts = [.. accounts],
        };
        Assert.True(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")).Save(data, browserChecks: false).Saved);
        return wb;
    }

    // ─────────────── BulkExportSheetMatcher ───────────────

    [Fact]
    public void KhopSheet_BoQuaHoaThuongKhoangTrang_UuTienLabelRoiHubRoiLogin_KhongDoanChuoiCon()
    {
        string[] sheets = ["Linh QA", "shop9x.store", "Delica Store", "shop10"];

        Assert.Equal("shop9x.store", BulkExportSheetMatcher.MatchSheet(sheets, "  SHOP9X.STORE "));
        Assert.Equal("Delica Store", BulkExportSheetMatcher.MatchSheet(sheets, "khac", hubShopName: "Delica   Store"));
        Assert.Equal("shop9x.store", BulkExportSheetMatcher.MatchSheet(sheets, "khac", hubShopName: null, shopeeLogin: "shop9x.store"));
        Assert.Equal("shop9x.store", BulkExportSheetMatcher.MatchSheet(sheets, "khac", hubShopName: null, shopeeLogin: null, pmShopLogin: "shop9x.store"));
        // Không đoán chuỗi con: "shop1" KHÔNG được khớp "shop10"
        Assert.Null(BulkExportSheetMatcher.MatchSheet(sheets, "shop1"));
        Assert.Null(BulkExportSheetMatcher.MatchSheet(sheets, "khong-ton-tai"));
    }

    // ─────────────── Xuất hàng loạt — tự khớp sheet theo tên shop ───────────────

    [Fact]
    public async Task XuatHangLoat_TuKhopSheetTheoTenShop_GiuRiengImageKeyShopIdDefaults_MoThuMucMotLan()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "shop9x.store", ImageKey = "img-key-1", ShopeeShopId = 101, Defaults = new SellerDefaults { StockPerVariation = 50, WeightGrams = 300 } },
            new SellerAccount { Id = "s2", Label = "Delica Store", ImageKey = "img-key-2", ShopeeShopId = 102, Defaults = new SellerDefaults { StockPerVariation = 80, WeightGrams = 400 } },
            new SellerAccount { Id = "s3", Label = "ShopKhongCoSheet", ImageKey = "img-key-3", ShopeeShopId = 103 },
            new SellerAccount { Id = "s4", Label = "shop-tat", ImageKey = "img-key-4", ShopeeShopId = 104, Enabled = false });
        var export = new FakeBulkExport();
        export.Sheets[wb] = ["Linh QA", "shop9x.store", "Delica Store", "shop-tat"];
        var pre1 = new ExportSource([new ExportSourceRow(2, "https://shopee.vn/a-i.1.11", 11, "B1")], [], 0, 1);
        var pre2 = new ExportSource([new ExportSourceRow(2, "https://shopee.vn/b-i.1.22", 22, "B2")], [], 0, 1);
        export.Preloaded["shop9x.store"] = new ExportSourceReadResult(pre1, null);
        export.Preloaded["Delica Store"] = new ExportSourceReadResult(pre2, null);
        var prompts = new FakePrompts();

        var vm = NewVm(export, prompts);
        await vm.LoadSharedSheetsAsync();

        // Mặc định KHÔNG tick sẵn toàn bộ shop trong app; bấm "Chọn hết" thì chỉ tick các shop đang bật (bỏ qua shop tắt)
        Assert.Equal(0, vm.BulkSelectedCount);
        vm.SelectAllBulkShopsCommand.Execute(null);
        Assert.Equal(3, vm.BulkSelectedCount);
        Assert.Equal("sheet: shop9x.store", vm.Accounts[0].BulkSheetText);
        Assert.False(vm.Accounts[0].IsBulkSheetMissing);
        Assert.Equal("không thấy sheet khớp", vm.Accounts[2].BulkSheetText);
        Assert.True(vm.Accounts[2].IsBulkSheetMissing);
        Assert.False(vm.IsDirty);

        await vm.ExportBulkCommand.ExecuteAsync(null);

        // Đọc file Excel gốc ĐÚNG 1 LẦN cho các sheet khớp
        var read = Assert.Single(export.BatchReads);
        Assert.Equal(wb, read.Workbook);
        Assert.Equal(["shop9x.store", "Delica Store"], read.Sheets);

        // Xuất đúng 2 shop khớp (bỏ qua s3 thiếu sheet, không chạy s4 tắt)
        Assert.Equal(2, export.Requests.Count);
        var r1 = export.Requests[0];
        var r2 = export.Requests[1];
        Assert.Equal(("img-key-1", "shop9x.store", "shop9x.store", 101L, 50, true, true),
            (r1.ShopKey, r1.ShopLabel, r1.Sheet, r1.ShopeeShopId, r1.Defaults.StockPerVariation, r1.IgnoreTemplateShopId, r1.ReplaceLedgerBatches));
        Assert.Same(pre1, r1.PreloadedSource);
        Assert.Equal(("img-key-2", "Delica Store", "Delica Store", 102L, 80, true, true),
            (r2.ShopKey, r2.ShopLabel, r2.Sheet, r2.ShopeeShopId, r2.Defaults.StockPerVariation, r2.IgnoreTemplateShopId, r2.ReplaceLedgerBatches));
        Assert.Same(pre2, r2.PreloadedSource);
        Assert.NotEqual(r1.BatchId, r2.BatchId);

        // Mở Explorer MỘT lần duy nhất cuối đợt
        Assert.Single(prompts.Opened);
        Assert.Contains("2/3 shop", vm.ExportStatus);
        Assert.Contains("bỏ qua 1", vm.ExportStatus);
        Assert.Contains("ShopKhongCoSheet", vm.ExportResultText);
    }

    // ─────────────── Xuất hàng loạt — dùng chung 1 sheet ───────────────

    [Fact]
    public async Task XuatHangLoat_DungChungMotSheet_MoiShopNhanCungSheetVaKhoaAnhRieng()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "Shop A", ImageKey = "k1", ShopeeShopId = 11 },
            new SellerAccount { Id = "s2", Label = "Shop B", ImageKey = "k2", ShopeeShopId = 22 });
        var export = new FakeBulkExport();
        export.Sheets[wb] = ["Linh QA"];
        var prompts = new FakePrompts();

        var vm = NewVm(export, prompts);
        vm.SelectAllBulkShopsCommand.Execute(null);
        vm.Settings.IsSharedSingleSheet = true;
        vm.Settings.SharedSheet = "Linh QA";
        vm.Settings.SharedFromRow = "2";
        vm.Settings.SharedToRow = "100";

        await vm.ExportBulkCommand.ExecuteAsync(null);

        Assert.Equal(2, export.Requests.Count);
        Assert.All(export.Requests, r =>
        {
            Assert.Equal("Linh QA", r.Sheet);
            Assert.Equal(2, r.FromRow);
            Assert.Equal(100, r.ToRow);
            Assert.True(r.IgnoreTemplateShopId);
        });
        Assert.Equal(["k1", "k2"], export.Requests.Select(r => r.ShopKey));
        Assert.Equal([11L, 22L], export.Requests.Select(r => r.ShopeeShopId!.Value));
    }

    // ─────────────── Lưu / nạp cấu hình chung & tick shop không làm bẩn IsDirty ───────────────

    [Fact]
    public void CauHinhDungChung_LuuVaNapLaiNguyenVen_TickShopKhongLamBanForm()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "Shop A", ShopeeShopId = 1 },
            new SellerAccount { Id = "s2", Label = "Shop B", ShopeeShopId = 2 });
        var vm = NewVm(new FakeBulkExport(), new FakePrompts());
        Assert.False(vm.IsDirty);

        vm.ClearBulkShopsCommand.Execute(null);
        Assert.Equal(0, vm.BulkSelectedCount);
        Assert.False(vm.IsDirty);                                  // tick / bỏ tick không làm bẩn form

        vm.SelectAllBulkShopsCommand.Execute(null);
        Assert.Equal(2, vm.BulkSelectedCount);
        Assert.False(vm.IsDirty);

        vm.Settings.IsSharedSingleSheet = true;
        vm.Settings.SharedSheet = "Linh QA";
        vm.Settings.SharedFromRow = "5";
        vm.Settings.SharedToRow = "250";
        Assert.True(vm.IsDirty);
        Assert.True(vm.TrySave());

        var vm2 = NewVm(new FakeBulkExport(), new FakePrompts());
        Assert.Equal(wb, vm2.Settings.SharedWorkbookPath);
        Assert.True(vm2.Settings.IsSharedSingleSheet);
        Assert.Equal("Linh QA", vm2.Settings.SharedSheet);
        Assert.Equal("5", vm2.Settings.SharedFromRow);
        Assert.Equal("250", vm2.Settings.SharedToRow);
        Assert.Single(vm2.Settings.SharedTemplatePaths);
    }

    // ─────────────── Shop chưa đồng bộ / đồng bộ cũ: hỏi 1 lần duy nhất ───────────────

    [Fact]
    public async Task XuatHangLoat_DongBoCuHoiMotLan_ChuaDongBoBoQuaKhongChanShopKhac()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "ShopCu1", ImageKey = "k1", ShopeeShopId = 1 },
            new SellerAccount { Id = "s2", Label = "ShopCu2", ImageKey = "k2", ShopeeShopId = 2 },
            new SellerAccount { Id = "s3", Label = "ShopChuaGan", ImageKey = "k3", ShopeeShopId = null },
            new SellerAccount { Id = "s4", Label = "ShopChuan", ImageKey = "k4", ShopeeShopId = 4 });
        var export = new FakeBulkExport
        {
            OnExport = (req, _, _) =>
            {
                if (req.ShopKey is "k1" or "k2" && !req.AllowUnsyncedShopee)
                    throw new ShopeeShopNotReadyException(ShopeeShopNotReadyKind.Stale, "đồng bộ cũ 3 ngày");
                if (req.ShopKey == "k3" && !req.AllowUnsyncedShopee)
                    throw new ShopeeShopNotReadyException(ShopeeShopNotReadyKind.NotLinked, "chưa gắn shop_id");
                return Task.FromResult(OkResult(req.BatchId, [Path.Combine(req.OutputDirectory, $"{req.ShopLabel}_1.xlsx")]));
            },
        };
        export.Sheets[wb] = ["ShopCu1", "ShopCu2", "ShopChuaGan", "ShopChuan"];
        var prompts = new FakePrompts { DefaultYesResult = true, ConfirmResult = false };

        var vm = NewVm(export, prompts);
        vm.SelectAllBulkShopsCommand.Execute(null);
        await vm.ExportBulkCommand.ExecuteAsync(null);

        // Hỏi ĐÚNG 1 LẦN cho Stale (đồng ý → k1, k2 đều xuất) và ĐÚNG 1 LẦN cho NotLinked (Không → bỏ qua k3, k4 vẫn xuất bình thường)
        Assert.Single(prompts.ConfirmsDefaultYes);
        Assert.Single(prompts.Confirms);
        Assert.Contains("3/4 shop", vm.ExportStatus);
        Assert.Contains("bỏ qua 1", vm.ExportStatus);
        Assert.Contains("[Bỏ qua] ShopChuaGan", vm.ExportResultText);
    }

    // ─────────────── Huỷ giữa chừng & trùng tên shop ───────────────

    [Fact]
    public async Task XuatHangLoat_HuyGiuaChung_DungNgayKhongChayShopSau_KhongMoThuMuc()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "Shop1", ImageKey = "k1", ShopeeShopId = 1 },
            new SellerAccount { Id = "s2", Label = "Shop2", ImageKey = "k2", ShopeeShopId = 2 });
        var gate = new TaskCompletionSource();
        var export = new FakeBulkExport
        {
            OnExport = async (req, _, ct) =>
            {
                await gate.Task.WaitAsync(ct);
                return OkResult(req.BatchId, [Path.Combine(req.OutputDirectory, "a.xlsx")]);
            },
        };
        export.Sheets[wb] = ["Shop1", "Shop2"];
        var prompts = new FakePrompts();

        var vm = NewVm(export, prompts);
        vm.SelectAllBulkShopsCommand.Execute(null);
        var run = vm.ExportBulkCommand.ExecuteAsync(null);
        Assert.True(vm.IsExporting);
        vm.CancelExportCommand.Execute(null);
        await run;

        Assert.Single(export.Requests);
        Assert.Empty(prompts.Opened);
        Assert.StartsWith("Đã huỷ xuất hàng loạt", vm.ExportStatus);
        Assert.False(vm.IsExporting);
    }

    [Fact]
    public async Task XuatHangLoat_HaiShopTrungTen_TuPhanBietTienToTenFile()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "seller-1", Label = "Trung Ten", ImageKey = "k1", ShopeeShopId = 1 },
            new SellerAccount { Id = "seller-2", Label = "Trung Ten", ImageKey = "k2", ShopeeShopId = 2 });
        var export = new FakeBulkExport();
        export.Sheets[wb] = ["Linh QA"];
        var vm = NewVm(export, new FakePrompts());
        vm.SelectAllBulkShopsCommand.Execute(null);
        vm.Settings.IsSharedSingleSheet = true;
        vm.Settings.SharedSheet = "Linh QA";

        await vm.ExportBulkCommand.ExecuteAsync(null);

        Assert.Equal(["Trung Ten-seller-1", "Trung Ten-seller-2"], export.Requests.Select(r => r.ShopLabel));
    }

    // ─────────────── Tự khớp: tự điền Sheet & hiển thị sheet của shop đang chọn ───────────────

    [Fact]
    public async Task TuKhopSheet_TuDienSheetChoShopVaHienThiSelectedBulkSheet_KhongLamBanKhiNap()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "Shop 1", PmShopLogin = "shop9x.store", ImageKey = "k1", ShopeeShopId = 1 },
            new SellerAccount { Id = "s2", Label = "Delica Store", ImageKey = "k2", ShopeeShopId = 2 },
            new SellerAccount { Id = "s3", Label = "ShopKhongCoSheet", ImageKey = "k3", ShopeeShopId = 3 });
        var export = new FakeBulkExport();
        export.Sheets[wb] = ["Linh QA", "shop9x.store", "Delica Store"];

        var vm = NewVm(export, new FakePrompts());
        await vm.LoadSharedSheetsAsync();

        // Tự khớp qua PmShopLogin & Label và tự điền thẳng vào AccountForm.Sheet
        Assert.Equal("shop9x.store", vm.Accounts[0].Sheet);
        Assert.Equal("shop9x.store", vm.Accounts[0].MatchedBulkSheet);
        Assert.Equal("Delica Store", vm.Accounts[1].Sheet);
        Assert.Equal("", vm.Accounts[2].Sheet);
        Assert.False(vm.IsDirty);

        // SelectedBulkSheet & Hint thay đổi theo shop đang chọn
        vm.Selected = vm.Accounts[0];
        Assert.Equal("shop9x.store", vm.SelectedBulkSheet);
        Assert.Contains("Shop 1", vm.SelectedBulkSheetLabel);
        Assert.Contains("shop9x.store", vm.SelectedBulkSheetHint);
        Assert.False(vm.IsSelectedBulkSheetMissing);
        Assert.Contains("shop9x.store", vm.SharedMatchSummary);

        vm.Selected = vm.Accounts[2];
        Assert.Equal("", vm.SelectedBulkSheet);
        Assert.True(vm.IsSelectedBulkSheetMissing);

        // Khi tick nhiều shop → hiện danh sách sheet đã khớp
        vm.SelectAllBulkShopsCommand.Execute(null);
        Assert.Contains("shop9x.store", vm.SharedMatchedPreview);
        Assert.Contains("Delica Store", vm.SharedMatchedPreview);
    }

    [Fact]
    public async Task ChuyenTuDungChungSangTuKhop_TuDienLaiSheet_VaChonTayChoShopThieuSheetXuatDuoc()
    {
        var wb = Path.Combine(_dir, "goc.xlsx");
        File.WriteAllText(wb, "placeholder");
        var tpl = Path.Combine(_dir, "mau-chung.xlsx");
        File.WriteAllText(tpl, "placeholder");
        var data = new SellerAccountsData
        {
            Settings = new SellerUploadSettings
            {
                SizeChartImagePath = Path.Combine(_dir, "size.jpg"),
                ExportDirectory = Path.Combine(_dir, "out"),
                SharedWorkbookPath = wb,
                SharedSheetMode = SharedSheetMode.SingleSheet,
                SharedSheet = "Linh QA",
                SharedTemplatePaths = [tpl],
            },
            Accounts =
            [
                new SellerAccount { Id = "s1", Label = "shop9x.store", ImageKey = "k1", ShopeeShopId = 1 },
                new SellerAccount { Id = "s2", Label = "ShopKhongCoSheet", ImageKey = "k2", ShopeeShopId = 2 },
            ],
        };
        Assert.True(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")).Save(data, browserChecks: false).Saved);
        var export = new FakeBulkExport();
        export.Sheets[wb] = ["Linh QA", "shop9x.store"];

        var vm = NewVm(export, new FakePrompts());
        await vm.LoadSharedSheetsAsync();

        // Đang ở chế độ dùng chung 1 sheet → không tự điền AccountForm.Sheet
        Assert.Equal("", vm.Accounts[0].Sheet);

        // Chọn "Tự khớp sheet theo tên shop" → tự điền sheet khớp ngay
        vm.Settings.IsSharedMatchByShopName = true;
        Assert.Equal("shop9x.store", vm.Accounts[0].Sheet);
        Assert.Equal("shop9x.store", vm.SelectedBulkSheet);
        Assert.True(vm.Accounts[1].IsBulkSheetMissing);

        // Chọn tay sheet cho shop thiếu sheet → hiển thị & xuất hàng loạt dùng đúng sheet đó
        vm.Selected = vm.Accounts[1];
        vm.SelectedBulkSheet = "Linh QA";
        Assert.Equal("Linh QA", vm.Accounts[1].Sheet);
        Assert.False(vm.Accounts[1].IsBulkSheetMissing);
        Assert.Contains("chọn tay", vm.Accounts[1].BulkSheetText);

        vm.SelectAllBulkShopsCommand.Execute(null);
        await vm.ExportBulkCommand.ExecuteAsync(null);

        Assert.Equal(2, export.Requests.Count);
        Assert.Equal("shop9x.store", export.Requests[0].Sheet);
        Assert.Equal("Linh QA", export.Requests[1].Sheet);
    }

    [Fact]
    public async Task DoiTenShop_TuCapNhatHoacXoaSheetTuDienCu()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "shop9x.store", ImageKey = "k1", ShopeeShopId = 1 });
        var export = new FakeBulkExport();
        export.Sheets[wb] = ["shop9x.store", "Delica Store"];

        var vm = NewVm(export, new FakePrompts());
        await vm.LoadSharedSheetsAsync();
        Assert.Equal("shop9x.store", vm.Accounts[0].Sheet);

        // Đổi sang tên shop khác có sheet khớp → tự điền sheet mới
        vm.Accounts[0].Label = "Delica Store";
        Assert.Equal("Delica Store", vm.Accounts[0].Sheet);
        Assert.Equal("Delica Store", vm.SelectedBulkSheet);

        // Đổi sang tên không khớp sheet nào → xoá sheet tự điền cũ, báo thiếu sheet
        vm.Accounts[0].Label = "TenKhongKhop";
        Assert.Equal("", vm.Accounts[0].Sheet);
        Assert.True(vm.Accounts[0].IsBulkSheetMissing);
    }

    // ─────────────── Phạm vi xuất: 1 shop đang chọn / chỉ các shop đã tick trong danh sách hiển thị ───────────────

    [Fact]
    public async Task MacDinhKhongTickHet_ChuaTickThiXuatMotShopDangChon_TickBaoNhieuXuatBayNhieu()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "Shop1", ImageKey = "k1", ShopeeShopId = 1 },
            new SellerAccount { Id = "s2", Label = "Shop2", ImageKey = "k2", ShopeeShopId = 2 },
            new SellerAccount { Id = "s3", Label = "Shop3", ImageKey = "k3", ShopeeShopId = 3 });
        var export = new FakeBulkExport();
        export.Sheets[wb] = ["Shop1", "Shop2", "Shop3"];

        var vm = NewVm(export, new FakePrompts());
        await vm.LoadSharedSheetsAsync();

        // Mở app: 0 shop được tick, nút Xuất hiện tên 1 shop đang chọn
        Assert.Equal(0, vm.BulkSelectedCount);
        Assert.Equal("Xuất xlsx (Shop1)", vm.ExportBulkButtonText);
        Assert.True(vm.ExportBulkCommand.CanExecute(null));

        // Bấm Xuất khi chưa tick → chỉ xuất đúng 1 shop đang chọn (Shop2)
        vm.Selected = vm.Accounts[1];
        Assert.Equal("Xuất xlsx (Shop2)", vm.ExportBulkButtonText);
        await vm.ExportBulkCommand.ExecuteAsync(null);
        Assert.Single(export.Requests);
        Assert.Equal("Shop2", export.Requests[0].ShopLabel);

        // Tick 2 shop (s1, s3) → chỉ xuất đúng 2 shop đó, KHÔNG xuất s2
        export.Requests.Clear();
        vm.Accounts[0].IsBulkSelected = true;
        vm.Accounts[2].IsBulkSelected = true;
        Assert.Equal(2, vm.BulkSelectedCount);
        Assert.Equal("Xuất xlsx (2 shop)", vm.ExportBulkButtonText);
        await vm.ExportBulkCommand.ExecuteAsync(null);
        Assert.Equal(["Shop1", "Shop3"], export.Requests.Select(r => r.ShopLabel));
    }

    [Fact]
    public async Task LocTimKiem_ChiXuatShopTrongDanhSachDangHienThi_KhongXuatShopBiAn()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "AlphaShop", ImageKey = "k1", ShopeeShopId = 1 },
            new SellerAccount { Id = "s2", Label = "BetaShop", ImageKey = "k2", ShopeeShopId = 2 },
            new SellerAccount { Id = "s3", Label = "GammaShop", ImageKey = "k3", ShopeeShopId = 3 });
        var export = new FakeBulkExport();
        export.Sheets[wb] = ["AlphaShop", "BetaShop", "GammaShop"];

        var vm = NewVm(export, new FakePrompts());
        await vm.LoadSharedSheetsAsync();

        // Tick s1 và s2, sau đó lọc chỉ hiện BetaShop → chỉ xuất BetaShop (KHÔNG xuất AlphaShop đang bị ẩn)
        vm.Accounts[0].IsBulkSelected = true;
        vm.Accounts[1].IsBulkSelected = true;
        vm.ExportShopSearchText = "Beta";
        Assert.Equal(1, vm.BulkSelectedCount);
        Assert.Equal("Xuất xlsx (1 shop)", vm.ExportBulkButtonText);

        await vm.ExportBulkCommand.ExecuteAsync(null);
        Assert.Equal(["BetaShop"], export.Requests.Select(r => r.ShopLabel));

        // Lọc chỉ hiện GammaShop (chưa tick, Selected là AlphaShop đang bị ẩn) → KHÔNG cho xuất shop ẩn
        vm.ExportShopSearchText = "Gamma";
        Assert.Equal(0, vm.BulkSelectedCount);
        Assert.False(vm.ExportBulkCommand.CanExecute(null));

        // Chọn GammaShop trong kết quả lọc → cho xuất đúng 1 shop GammaShop
        vm.Selected = vm.Accounts[2];
        Assert.True(vm.ExportBulkCommand.CanExecute(null));
        Assert.Equal("Xuất xlsx (GammaShop)", vm.ExportBulkButtonText);
    }

    // ─────────────── Đánh dấu đã xuất Excel (dấu tròn clickable + tự đánh dấu khi xuất + nút Reset) ───────────────

    [Fact]
    public async Task DanhDauDaXuatExcel_TuDongKhiXuat_BamDeBatTat_LuuQuaKhoiDongLai_VaResetTatCa()
    {
        var wb = WriteAccounts(
            new SellerAccount { Id = "s1", Label = "Shop1", ImageKey = "k1", ShopeeShopId = 1 },
            new SellerAccount { Id = "s2", Label = "Shop2", ImageKey = "k2", ShopeeShopId = 2 },
            new SellerAccount { Id = "s3", Label = "Shop3", ImageKey = "k3", ShopeeShopId = 3 });
        var uiStatePath = Path.Combine(_dir, "ui-state.json");
        var export = new FakeBulkExport
        {
            OnExport = (req, _, _) => Task.FromResult(req.ShopKey == "k2"
                ? OkResult(req.BatchId, []) // 0 file xuất → không tự đánh dấu
                : OkResult(req.BatchId, [Path.Combine(req.OutputDirectory, $"{req.ShopLabel}_1.xlsx")])),
        };
        export.Sheets[wb] = ["Shop1", "Shop2", "Shop3"];

        MainViewModel CreateVm() => new(
            new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")),
            a => a(), _ => true,
            export: export, exportPrompts: new FakePrompts(), showBrowserFeatures: false,
            uiState: new UploadUiState(uiStatePath), delay: (_, _) => Task.CompletedTask);

        var vm = CreateVm();
        await vm.LoadSharedSheetsAsync();

        // Mặc định chưa shop nào được đánh dấu
        Assert.All(vm.Accounts, a => Assert.False(a.IsExcelExported));

        // Xuất Shop1 (có file) và Shop2 (0 file) → chỉ Shop1 tự đánh dấu, không làm bẩn form (IsDirty == false)
        vm.Accounts[0].IsBulkSelected = true;
        vm.Accounts[1].IsBulkSelected = true;
        await vm.ExportBulkCommand.ExecuteAsync(null);
        Assert.True(vm.Accounts[0].IsExcelExported);
        Assert.False(vm.Accounts[1].IsExcelExported);
        Assert.False(vm.Accounts[2].IsExcelExported);
        Assert.False(vm.IsDirty);

        // Bấm dấu tròn trên Shop3 → bật đánh dấu; bấm lại trên Shop1 → tắt đánh dấu (không làm bẩn form)
        vm.ToggleShopExcelExportedCommand.Execute(vm.Accounts[2]);
        vm.ToggleShopExcelExportedCommand.Execute(vm.Accounts[0]);
        Assert.False(vm.Accounts[0].IsExcelExported);
        Assert.True(vm.Accounts[2].IsExcelExported);
        Assert.False(vm.IsDirty);

        // Khởi động lại app: trạng thái đã đánh dấu (Shop3) vẫn được giữ nguyên từ ui-state.json
        var vm2 = CreateVm();
        Assert.False(vm2.Accounts[0].IsExcelExported);
        Assert.False(vm2.Accounts[1].IsExcelExported);
        Assert.True(vm2.Accounts[2].IsExcelExported);

        // Đánh dấu thêm Shop1, đang lọc chỉ hiện Shop1 rồi bấm Reset → reset TẤT CẢ shop (kể cả Shop3 đang bị lọc ẩn)
        vm2.ToggleShopExcelExportedCommand.Execute(vm2.Accounts[0]);
        vm2.ExportShopSearchText = "Shop1";
        vm2.ResetExcelExportedCommand.Execute(null);
        Assert.All(vm2.Accounts, a => Assert.False(a.IsExcelExported));
        Assert.False(vm2.IsDirty);

        // Khởi động lại lần nữa sau Reset → tất cả vẫn là chưa xuất
        var vm3 = CreateVm();
        Assert.All(vm3.Accounts, a => Assert.False(a.IsExcelExported));
    }
}
