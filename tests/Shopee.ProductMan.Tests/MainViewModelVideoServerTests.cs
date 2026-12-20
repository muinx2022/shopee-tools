using Shopee.Core.MassUpload.Seller;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Upload.Tests;

/// <summary>GĐ11a — dòng trạng thái máy chủ video trên màn "Đồng bộ Shopee": app báo cổng khi mở được, báo lý do khi không (chưa cấu hình Hub, cổng bị chiếm).</summary>
public sealed class MainViewModelVideoServerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-video-" + Guid.NewGuid().ToString("N"));

    public MainViewModelVideoServerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private MainViewModel NewVm() =>
        new(new SellerAccountStore(Path.Combine(_dir, "seller-accounts.json"), Path.Combine(_dir, "profiles")), a => a(), _ => true, showBrowserFeatures: false);

    [Fact]
    public void TruocKhiApp_BaoKetQua_DongTrangThaiDangChuaKhoiDong()
    {
        Assert.Equal("Phục vụ video cho extension: chưa khởi động.", NewVm().VideoServerText);
    }

    [Fact]
    public void MoDuoc_HienCong_KhongMoDuoc_HienLyDo_VaBaoThayDoi()
    {
        var vm = NewVm();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.SetVideoServerStatus(VideoServerStatus.Running(17890));
        Assert.Equal("Phục vụ video cho extension: 127.0.0.1:17890", vm.VideoServerText);

        vm.SetVideoServerStatus(VideoServerStatus.NoHub(17890, "chưa cấu hình Hub nên không mở"));
        Assert.Equal("Phục vụ video cho extension: lỗi — chưa cấu hình Hub nên không mở", vm.VideoServerText);

        vm.SetVideoServerStatus(VideoServerStatus.PortBusy(17891, "cổng 17891 đang bị chương trình khác dùng"));
        Assert.Equal("Phục vụ video cho extension: lỗi — cổng 17891 đang bị chương trình khác dùng", vm.VideoServerText);

        Assert.Equal(3, changed.Count(n => n == nameof(MainViewModel.VideoServerText)));
    }
}
