using System.Reflection;
using System.Threading;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>Giữ chỗ trước <c>PrepareAsync</c> và suốt <c>OpenListShopAsync</c> — lượt thứ hai không được (true, "") và không xóa callback của lượt đang giữ.</summary>
public sealed class XemLaneGiuChoTests
{
    [Fact]
    public async Task PrepareTreo_GiuCho_LuotHaiTuChoi_KhongXoaTienDo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("giu@mail.com");
        var runner = new RunnerTreo();
        rig.Svc.TaoBoXuat = _ => runner;
        var plan = Plan(id);
        var tien1 = new List<string>();
        var tien2 = new List<string>();
        var doi = 0;
        rig.Host.TuDongDoi += () => Interlocked.Increment(ref doi);

        var chay = rig.Host.ChayTuDongUploadAsync(plan, default, tien1.Add);
        try
        {
            await XemRig.ChoAsync(() => runner.VaoPrepare.Task.IsCompleted || chay.IsCompleted);
            Assert.True(runner.VaoPrepare.Task.IsCompleted, chay.IsCompleted ? "lượt trả về trước Prepare: " + MoTa(chay) : "Prepare không được gọi");
            Assert.True(rig.Host.DangChayTuDong);
            Assert.Equal(1, doi);

            var thuHai = await rig.Host.ChayTuDongUploadAsync(plan, default, tien2.Add);
            Assert.False(thuHai.DaChay);
            Assert.Contains("một lượt một lúc", thuHai.Cau);
            Assert.NotEqual("", thuHai.Cau);

            var mo = await rig.Host.OpenListShopAsync(id);
            Assert.False(mo.Started);
            Assert.Contains("một lượt một lúc", mo.Message);

            var viec = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
            Assert.False(viec.DaChay);
            Assert.Contains("một lượt một lúc", viec.Cau);
            Assert.Equal(1, doi);

            var cb = DocTienDo(rig.Host);
            Assert.NotNull(cb);
            cb!("con tien do");
            Assert.Contains("con tien do", tien1);
            Assert.DoesNotContain("con tien do", tien2);
        }
        finally
        {
            runner.KetPrepare.TrySetResult("đọc dở");
        }

        var xong = await chay;
        Assert.False(xong.DaChay);
        Assert.Contains("đọc dở", xong.Cau);
        Assert.False(rig.Host.DangChayTuDong);
        Assert.Equal(2, doi);
        Assert.Null(DocTienDo(rig.Host));
    }

    [Fact]
    public async Task UploadXong_BatDauKhongPhatThemKhiVanGiuCho()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("xong@mail.com");
        rig.Svc.TaoBoXuat = _ => new RunnerXong();
        rig.Host.ThanAutoUploadPipeline = (_, _, _, _, _, _, _, _) =>
            Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        var doi = 0;
        rig.Host.TuDongDoi += () => Interlocked.Increment(ref doi);

        var (daChay, _) = await rig.Host.ChayTuDongUploadAsync(Plan(id));

        Assert.True(daChay);
        Assert.Equal(ViecQuanLySp.UploadSp, rig.Host.LuotTuDongHienTai!.ViecHienTai);
        Assert.False(rig.Host.LuotTuDongHienTai.DangChay);
        Assert.False(rig.Host.DangChayTuDong);
        Assert.Equal(2, doi);
    }

    [Fact]
    public async Task OpenListShopChuaTra_DangChayTuDong_LuotHaiTuChoi()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("mo@mail.com");
        var vao = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tha = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.ThanMoListShop = async (_, _, ct) =>
        {
            vao.TrySetResult();
            await tha.Task.WaitAsync(ct);
            return new OrdersBridgeSliceResult([new ShopListItem("1", "Shop Một", "shop.mot")], null, null, false, null);
        };

        var mo = rig.Host.OpenListShopAsync(id);
        try
        {
            await XemRig.ChoAsync(() => vao.Task.IsCompleted || mo.IsCompleted);
            Assert.True(vao.Task.IsCompleted, mo.IsCompleted ? "mở list shop trả về sớm: " + MoTa(mo) : "thân mở list shop không được gọi");
            Assert.True(rig.Host.DangChayTuDong);

            var thuHai = await rig.Host.ChayTuDongUploadAsync(Plan(id));
            Assert.False(thuHai.DaChay);
            Assert.Contains("một lượt một lúc", thuHai.Cau);
            Assert.NotEqual("", thuHai.Cau);

            var viec = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.Video);
            Assert.False(viec.DaChay);
            Assert.Contains("một lượt một lúc", viec.Cau);
        }
        finally
        {
            tha.TrySetResult();
        }

        var kq = await mo;
        Assert.True(kq.Started);
        Assert.False(rig.Host.DangChayTuDong);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrepareTreo_DungHoacDongListShop_HuyToken_KhongChayQuanLySp(bool dongListShop)
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("dung-excel@mail.com");
        var runner = new RunnerTreoToken();
        rig.Svc.TaoBoXuat = _ => runner;
        var goiQuanLy = 0;
        rig.Host.ThanAutoUploadPipeline = (_, _, _, _, _, _, _, _) =>
        {
            Interlocked.Increment(ref goiQuanLy);
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };

        var chay = rig.Host.ChayTuDongUploadAsync(Plan(id));
        try
        {
            await XemRig.ChoAsync(() => runner.Vao.Task.IsCompleted || chay.IsCompleted);
            Assert.True(runner.Vao.Task.IsCompleted, chay.IsCompleted ? "lượt trả về trước Prepare: " + MoTa(chay) : "Prepare không được gọi");
            Assert.False(runner.Token.IsCancellationRequested);

            if (dongListShop) rig.Host.DongListShop();
            else rig.Host.DungQuanLySp();

            var xong = await chay.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.False(xong.DaChay);
            Assert.Equal("Đã dừng.", xong.Cau);
            Assert.True(runner.Token.IsCancellationRequested);
            Assert.Equal(0, goiQuanLy);
            Assert.Null(rig.Host.LuotTuDongHienTai?.ViecHienTai);
            Assert.False(rig.Host.LuotTuDongHienTai?.DangChay ?? false);
            Assert.False(rig.Host.DangChayTuDong);
        }
        finally
        {
            if (!chay.IsCompleted)
            {
                try { rig.Host.DungQuanLySp(); } catch { /* nhả Prepare nếu assert fail */ }
            }
        }
    }

    private static string MoTa(Task<AutoRunResult> task)
        => task.IsFaulted ? task.Exception!.GetBaseException().Message : task.IsCompletedSuccessfully ? task.Result.Message : task.Status.ToString();

    private static string MoTa(Task<(bool DaChay, string Cau)> task)
        => task.IsFaulted ? task.Exception!.GetBaseException().Message : task.IsCompletedSuccessfully ? task.Result.Cau : task.Status.ToString();

    private static AutoUploadPlan Plan(long id) => new(
        id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
        [new AutoUploadShopTarget("f1", "Shop", "shop", null, null, null, null)]);

    private static Action<string>? DocTienDo(XemLaneHost host)
        => (Action<string>?)typeof(XemLaneHost).GetField("_tienDoTuDong", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host);

    private sealed class RunnerTreoToken : IAutoUploadRunner
    {
        public TaskCompletionSource Vao { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }
        public string ExportDirectory => "";
        public async Task<string?> PrepareAsync(CancellationToken ct = default)
        {
            Token = ct;
            Vao.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return null;
        }
        public Task<AutoUploadShopExportResult> ExportShopAsync(AutoUploadShopTarget shop, string templatePath, long? verifiedShopeeShopId, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(new AutoUploadShopExportResult(false, [], "không"));
        public void MarkShopUploaded(string accountFormId) { }
    }

    private sealed class RunnerTreo : IAutoUploadRunner
    {
        public TaskCompletionSource VaoPrepare { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string?> KetPrepare { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string ExportDirectory => "";
        public async Task<string?> PrepareAsync(CancellationToken ct = default)
        {
            VaoPrepare.TrySetResult();
            return await KetPrepare.Task.WaitAsync(ct);
        }
        public Task<AutoUploadShopExportResult> ExportShopAsync(AutoUploadShopTarget shop, string templatePath, long? verifiedShopeeShopId, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(new AutoUploadShopExportResult(false, [], "không"));
        public void MarkShopUploaded(string accountFormId) { }
    }

    private sealed class RunnerXong : IAutoUploadRunner
    {
        public string ExportDirectory => "";
        public Task<string?> PrepareAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<AutoUploadShopExportResult> ExportShopAsync(AutoUploadShopTarget shop, string templatePath, long? verifiedShopeeShopId, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(new AutoUploadShopExportResult(true, [], "ok"));
        public void MarkShopUploaded(string accountFormId) { }
    }
}
