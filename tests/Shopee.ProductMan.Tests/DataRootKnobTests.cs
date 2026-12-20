using Shopee.Core.Infrastructure;
using Shopee.Upload;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>
/// Chốt chặn GĐ3: Product Man chạy như tab trong ShopeeSuite (<see cref="SuitePaths.Root"/> = <c>%AppData%\ShopeeSuite</c>, KHÔNG knob) nhưng dữ liệu riêng của nó
/// vẫn ở kho cũ <c>%AppData%\ShopeeBackend\Workspace</c> (không chuyển dữ liệu — GĐ5 mới chuyển). Project test này cố ý KHÔNG khai knob
/// <c>Shopee.DataRoot</c> để mô phỏng đúng môi trường Suite; mất chốt này = dữ liệu Product Man "biến mất" khỏi mắt người dùng.
/// </summary>
public class DataRootKnobTests
{
    private static readonly string WorkspaceSuffix = Path.Combine("ShopeeBackend", "Workspace");

    private static string Trim(string p) => p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    [Fact]
    public void KhongKnob_RootLaSuite_NhungWorkspaceRootVanLaShopeeBackendWorkspace()
    {
        Assert.False(SuitePaths.IsWorkspaceRoot, "project test này mô phỏng Suite: không được có knob Shopee.DataRoot");
        Assert.EndsWith("ShopeeSuite", Trim(SuitePaths.Root), StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(WorkspaceSuffix, Trim(SuitePaths.WorkspaceRoot), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WorkspaceRoot_CungGocAppData_VoiRoot_KhiCoDataDirTxt()
    {
        // data-dir.txt (test cách ly): hai gốc cùng nằm dưới một thư mục cơ sở, không cái nào chạm %AppData% thật.
        Assert.True(SuitePaths.IsDataDirOverridden);
        var baseDir = Path.GetDirectoryName(Trim(SuitePaths.Root))!;
        Assert.Equal(baseDir, Path.GetDirectoryName(Path.GetDirectoryName(Trim(SuitePaths.WorkspaceRoot))));
    }

    [Fact]
    public void MoiDuongDanDuLieuCuaProductMan_NamDuoiWorkspaceRoot_KhongNamDuoiRootCuaSuite()
    {
        var ws = Trim(SuitePaths.WorkspaceRoot);
        var suite = Trim(SuitePaths.Root);
        var paths = new Dictionary<string, string>
        {
            ["seller-accounts"] = ProductManPaths.SellerAccountsFile,
            ["pm-accounts.db"] = ProductManPaths.AccountsDb,
            ["upload.db"] = ProductManPaths.UploadDb,
            ["ui-state"] = UploadUiState.DefaultPath(),
            ["video-server"] = ProductManPaths.VideoServerFile,
            ["video-cache"] = ProductManPaths.VideoCacheDir,
            ["local-media"] = ProductManPaths.LocalMediaFile,
            ["old-hub-config"] = ProductManPaths.OldHubConfigFile,
            ["upload-dir"] = ProductManPaths.UploadDir,
        };
        foreach (var (name, path) in paths)
        {
            var full = Path.GetFullPath(path);
            Assert.True(full.StartsWith(ws + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), $"{name}: {full} phải nằm dưới {ws}");
            Assert.False(full.StartsWith(suite + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), $"{name}: {full} không được nằm dưới gốc Suite {suite}");
        }
    }

    [Fact]
    public void TenFileVaThuMuc_GiuNguyenNhuExeCu()
    {
        Assert.Equal(Path.Combine("upload", "seller-accounts.json"), Rel(ProductManPaths.SellerAccountsFile));
        Assert.Equal(Path.Combine("upload", "pm-accounts.db"), Rel(ProductManPaths.AccountsDb));
        Assert.Equal(Path.Combine("upload", "upload.db"), Rel(ProductManPaths.UploadDb));
        Assert.Equal(Path.Combine("upload", "ui-state.json"), Rel(ProductManPaths.UiStateFile));
        Assert.Equal(Path.Combine("upload", "video-server.json"), Rel(ProductManPaths.VideoServerFile));
        Assert.Equal(Path.Combine("upload", "video-cache"), Rel(ProductManPaths.VideoCacheDir));
        Assert.Equal(Path.Combine("shared", "local-media.json"), Rel(ProductManPaths.LocalMediaFile));
        Assert.Equal(Path.Combine("harvest", "hub-client.json"), Rel(ProductManPaths.OldHubConfigFile));
        static string Rel(string p) => Path.GetRelativePath(SuitePaths.WorkspaceRoot, p);
    }

    [Fact]
    public void MutexMacDinh_TinhTuWorkspaceRoot_CungTenVoiExeCu()
    {
        // exe cũ: MutexName(SuitePaths.Root) với Root = Workspace. Bây giờ phải ra đúng tên đó dù Root của app là Suite.
        Assert.Equal(UploadSingleInstance.MutexName(SuitePaths.WorkspaceRoot), UploadSingleInstance.DefaultMutexName());
        Assert.NotEqual(UploadSingleInstance.MutexName(SuitePaths.Root), UploadSingleInstance.DefaultMutexName());
        Assert.StartsWith(@"Global\ShopeeUpload-", UploadSingleInstance.DefaultMutexName());
    }

    [Fact]
    public void HubConfigCuaApp_LaCuaSuite_KhongPhaiFileHubCuCuaProductMan()
    {
        var hub = Path.GetFullPath(Shopee.Core.Coordination.HubClientConfigStore.Shared.FilePath);
        Assert.NotEqual(Path.GetFullPath(ProductManPaths.OldHubConfigFile), hub);
        Assert.StartsWith(Trim(SuitePaths.Root), hub, StringComparison.OrdinalIgnoreCase);
    }
}
