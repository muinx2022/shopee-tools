using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.MassUpload.Images;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Import;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Ô "Bỏ SP / phân loại hết hàng" trên màn xuất: mặc định BẬT, giá trị trên form đi vào <see cref="MassUploadExportRequest"/>,
/// và KHÔNG tự đổi sau lượt xuất hay khi đổi shop (khác ô "Xuất cả SP đã có trên Shopee").</summary>
public sealed class MainViewModelDropOutOfStockTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-dropoos-tests-" + Guid.NewGuid().ToString("N"));

    public MainViewModelDropOutOfStockTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string FilePath => Path.Combine(_dir, "seller-accounts.json");

    private sealed class FakeExport : IExportService
    {
        public string? HubProblem => null;
        public string HubConfigPath => "hub.json";
        public List<MassUploadExportRequest> Requests { get; } = [];

        public Task<MassUploadExportResult> ExportAsync(MassUploadExportRequest request, IProgress<ExportProgress> progress, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new MassUploadExportResult(request.BatchId, [Path.Combine(request.OutputDirectory, "a_1.xlsx")],
                2, 3, 0, [], [], [], [], [], [], [], 0, [], true));
        }

        public Task<IReadOnlyList<ExportBatchInfo>> ListBatchesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ExportBatchInfo>>([]);

        public Task<BatchClearResult> ClearBatchAsync(string batchId, CancellationToken ct = default) => Task.FromResult(new BatchClearResult(0, 0, 0, 0));
        public Task<IReadOnlyList<string>> ListSheetsAsync(string workbookPath, CancellationToken ct = default) => throw new IOException("khoá");
        public Task<string> DescribeTemplateAsync(string path, CancellationToken ct = default) => Task.FromResult("mô tả");
        public Task<int> RetryFailedImagesAsync(string shopKey, CancellationToken ct = default) => Task.FromResult(0);
        public Task<SourceImageStatsResponse> GetHubStorageAsync(CancellationToken ct = default) => throw new InvalidOperationException("Chưa nối Hub");
        public Task<SourceImageDeleteAllResponse> DeleteAllSourceImagesAsync(CancellationToken ct = default) => Task.FromResult(new SourceImageDeleteAllResponse(0, 0, 0, ""));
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
        public string? PickWorkbook(string? current) => null;
        public IReadOnlyList<string> PickTemplates() => [];
        public string? PickImage(string? current) => null;
        public string? PickFolder(string? current) => null;
        public bool Confirm(string title, string message) => true;
        public bool ConfirmDefaultYes(string title, string message) => true;
        public bool ConfirmTyped(string title, string message, string requiredText) => true;
        public void OpenFolder(string path) { }
    }

    private sealed class NoImportPrompts : IImportPrompts
    {
        public bool ConfirmShops(ShopImportPlan plan) => true;
        public string? PickPasswordFile() => null;
        public OverwriteChoice AskOverwrite(int accounts, int fields) => OverwriteChoice.Cancel;
        public void ShowSummary(string title, string text, bool isError = false) { }
    }

    private void WriteConfig()
    {
        var data = new SellerAccountsData
        {
            Settings = new SellerUploadSettings { SizeChartImagePath = @"D:\anh\size.jpg", ExportDirectory = @"D:\xuat" },
            Accounts =
            [
                new SellerAccount
                {
                    Id = "shop-1", Label = "Shop Một",
                    Source = new SellerSource { WorkbookPath = @"D:\nguon.xlsx", Sheet = "Áo", FromRow = 3, ToRow = 40 },
                    TemplatePaths = [@"D:\mau\100009.xlsx"],
                },
            ],
        };
        Assert.True(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")).Save(data, browserChecks: false).Saved);
    }

    private MainViewModel NewVm(FakeExport export) =>
        new(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")), a => a(), _ => true, null, new NoImportPrompts(), null,
            export, new FakePrompts(), showBrowserFeatures: false);

    [Fact]
    public void MacDinh_BoSpHetHang_Bat()
    {
        WriteConfig();
        Assert.True(NewVm(new FakeExport()).DropOutOfStock);
    }

    [Fact]
    public async Task Xuat_TruyenGiaTriTrenForm_VaoYeuCau_KhongBiResetSauLuot()
    {
        WriteConfig();
        var export = new FakeExport();
        var vm = NewVm(export);

        await vm.ExportCommand.ExecuteAsync(null);           // mặc định bật
        Assert.True(vm.DropOutOfStock);

        vm.DropOutOfStock = false;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.False(vm.DropOutOfStock);                      // không tự bật lại

        vm.DropOutOfStock = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.True(vm.DropOutOfStock);

        Assert.Equal([true, false, true], export.Requests.Select(r => r.DropOutOfStock));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoiShop_KhongResetO_VaYeuCauCuaShopKiaDungGiaTri(bool value)
    {
        WriteConfig();
        var export = new FakeExport();
        var vm = NewVm(export);
        vm.AddCommand.Execute(null);                          // tài khoản thứ hai
        var second = vm.Selected!;
        second.Sheet = "Quần";
        second.WorkbookPath = @"D:\nguon2.xlsx";
        second.TemplatePaths.Add(@"D:\mau\100009.xlsx");

        vm.Selected = vm.Accounts[0];
        vm.DropOutOfStock = value;
        vm.Selected = second;                                 // đổi shop → ô giữ nguyên (khác ô "Xuất cả SP đã có")
        Assert.Equal(value, vm.DropOutOfStock);
        vm.Selected = vm.Accounts[0];
        Assert.Equal(value, vm.DropOutOfStock);

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Equal(value, Assert.Single(export.Requests).DropOutOfStock);
    }
}
