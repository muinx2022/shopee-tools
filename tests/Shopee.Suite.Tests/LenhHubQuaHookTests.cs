using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Shopee.Core.Coordination;
using Shopee.Suite.Infrastructure;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;

namespace Shopee.Suite.Tests;

/// <summary>
/// <b>CHỖ RẼ của <c>OrdersModuleHost.ExecuteOrdersCommand</c></b>:
/// <c>run</c> và <c>stop-all</c> đi qua hook <see cref="AppServices.LenhTuHub"/>;
/// <c>run-km</c>/<c>run-combo</c>/<c>run-flash</c> bị từ chối rõ ràng vì đã tách sang tab Marketing;
/// <c>stop</c> giữ đường cũ (không qua hook).
/// </summary>
public class LenhHubQuaHookTests : IDisposable
{
    private const string Login = "sub-hub@shopee.vn";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"suite_lenh_hub_{Guid.NewGuid():N}.db");
    private readonly AppServices _services;
    private readonly long _id;
    private readonly List<(string Action, long AccountId, string Email)> _daGoi = new();

    public LenhHubQuaHookTests()
    {
        _services = new AppServices(_dbPath);
        _services.Accounts.Insert(new Account { Email = Login, Password = "p" });
        _id = _services.Accounts.GetAll().First(a => a.Email == Login).Id;
    }

    private static OrdersCommandDto Lenh(string action) => new("cmd-1", Login, action);

    private void RotHook(string status = OrdersCommandStatuses.Done, string? loi = null)
        => _services.LenhTuHub = (action, id, email) =>
        {
            _daGoi.Add((action, id, email));
            return (status, loi);
        };

    [Fact]
    public void HaiBoHang_PhaiKhopTungChuoi()
    {
        Assert.Equal(OrdersCommandActions.Run, HanhDongLenhTuHub.Chay);
        Assert.Equal(OrdersCommandActions.StopAll, HanhDongLenhTuHub.DungTatCa);
        Assert.Equal(OrdersCommandStatuses.Done, KetQuaLenhTuHub.Done);
        Assert.Equal(OrdersCommandStatuses.Failed, KetQuaLenhTuHub.Failed);
    }

    [Theory]
    [InlineData(OrdersCommandActions.Run)]
    [InlineData(OrdersCommandActions.StopAll)]
    public void LenhNguoiDung_DiQuaHook_DungHanhDongVaTaiKhoan(string action)
    {
        RotHook();

        var (status, loi) = OrdersModuleHost.ExecuteOrdersCommand(_services, Lenh(action));

        Assert.Equal(OrdersCommandStatuses.Done, status);
        Assert.Null(loi);
        Assert.Equal(new[] { (action, _id, Login) }, _daGoi);
    }

    [Theory]
    [InlineData(OrdersCommandActions.RunKm)]
    [InlineData(OrdersCommandActions.RunCombo)]
    [InlineData(OrdersCommandActions.RunFlash)]
    public void LenhKmComboFlashTuHub_BiTuChoi_ViDaTachSangTabMarketing(string action)
    {
        RotHook();

        var (status, loi) = OrdersModuleHost.ExecuteOrdersCommand(_services, Lenh(action));

        Assert.Empty(_daGoi);
        Assert.Equal(OrdersCommandStatuses.Failed, status);
        Assert.Contains("tab Marketing", loi);
    }

    [Fact]
    public void KetQuaHook_DiThangRaAck()
    {
        RotHook(OrdersCommandStatuses.Failed, "Đang chạy thử — thử lại sau.");

        var (status, loi) = OrdersModuleHost.ExecuteOrdersCommand(_services, Lenh(OrdersCommandActions.Run));

        Assert.Equal(OrdersCommandStatuses.Failed, status);
        Assert.Equal("Đang chạy thử — thử lại sau.", loi);
    }

    [Theory]
    [InlineData(OrdersCommandActions.Run)]
    [InlineData(OrdersCommandActions.StopAll)]
    public void HookChuaSanSang_ThiFailedKemLyDo(string action)
    {
        Assert.Null(_services.LenhTuHub);

        var (status, loi) = OrdersModuleHost.ExecuteOrdersCommand(_services, Lenh(action));

        Assert.Equal(OrdersCommandStatuses.Failed, status);
        Assert.Contains("chưa sẵn sàng", loi);
        Assert.Null(_services.Sessions.Get(_id));
    }

    [Fact]
    public void Stop_KhongDiQuaHook()
    {
        RotHook();

        var (status, loi) = OrdersModuleHost.ExecuteOrdersCommand(_services, Lenh(OrdersCommandActions.Stop));

        Assert.Empty(_daGoi);
        Assert.Equal(OrdersCommandStatuses.Done, status);
        Assert.Equal("không có phiên nào đang chạy", loi);
    }

    [Theory]
    [InlineData(OrdersCommandActions.SyncOnce)]
    [InlineData(OrdersCommandActions.Relogin)]
    public void SyncOnceVaRelogin_GiuNguyenNhanhChuaHoTro(string action)
    {
        RotHook();

        var (status, loi) = OrdersModuleHost.ExecuteOrdersCommand(_services, Lenh(action));

        Assert.Empty(_daGoi);
        Assert.Equal(OrdersCommandStatuses.Failed, status);
        Assert.Contains(action, loi);
    }

    [Fact]
    public void LoginLa_ChanTruocHook()
    {
        RotHook();

        var (status, loi) = OrdersModuleHost.ExecuteOrdersCommand(
            _services, new OrdersCommandDto("cmd-2", "ai-do@shopee.vn", OrdersCommandActions.Run));

        Assert.Empty(_daGoi);
        Assert.Equal(OrdersCommandStatuses.Failed, status);
        Assert.Contains("ai-do@shopee.vn", loi);
    }

    public void Dispose()
    {
        _services.Log.Dispose();
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString()))
        {
            SqliteConnection.ClearPool(conn);
        }
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
        GC.SuppressFinalize(this);
    }
}
