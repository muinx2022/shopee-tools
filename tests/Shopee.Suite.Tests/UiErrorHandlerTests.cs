using System.IO;
using Shopee.Suite.Services;

namespace Shopee.Suite.Tests;

/// <summary>Chốt chặn lỗi "mở hộp thoại lỗi đệ quy / log phình 1,8 GB": lỗi layout không popup, không mở hộp thứ hai khi một hộp đang mở,
/// lỗi lặp chỉ đếm, và file crash log xoay + chặn lặp.</summary>
public sealed class UiErrorHandlerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "suite-crashlog-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

    public UiErrorHandlerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        // Chỉ xoá đúng các file test tạo (không xoá theo mẫu / đệ quy).
        foreach (var f in Directory.GetFiles(_dir)) File.Delete(f);
        Directory.Delete(_dir);
    }

    private string LogPath => Path.Combine(_dir, "crash.log");
    private CrashLog NewLog(long max = 5 * 1024 * 1024) => new(LogPath, max, TimeSpan.FromMinutes(1), () => _now);

    /// <summary>Ném thật từ một hàm có tên giống khung layout để stack chứa dấu vết (tên phương thức nằm trong StackTrace).</summary>
    private static Exception LayoutException()
    {
        try { ContextLayoutManager_UpdateLayout(); }
        catch (Exception ex) { return ex; }
        throw new InvalidOperationException();
    }

    private static void ContextLayoutManager_UpdateLayout() => LoadTemplateXaml();

    private static void LoadTemplateXaml() =>
        throw new InvalidOperationException("Cannot find resource named 'subtle'.");

    private static Exception Thrown(string message)
    {
        try { throw new InvalidOperationException(message); }
        catch (Exception ex) { return ex; }
    }

    [Fact]
    public void LoiLayout_KhongPopup_ChiGoiPhucHoiVaLog()
    {
        var ex = LayoutException();
        // Dấu vết thật phải nhận ra: tên phương thức chứa trong stack (dùng chính hàm sản xuất để chọn nhánh).
        Assert.True(UiErrorPolicy.IsLayoutFailure(ex));   // stack THẬT có tên khung layout
        Assert.False(UiErrorPolicy.IsLayoutFailure(Thrown("thường")));
        var fake = new FakeStack(ex, "at System.Windows.ContextLayoutManager.UpdateLayout()\n at LoadTemplateXaml()");
        Assert.True(UiErrorPolicy.IsLayoutFailure(fake));
        Assert.Equal(UiErrorAction.LayoutFailure, UiErrorPolicy.Decide(fake, inHandler: false));
        Assert.Equal(UiErrorAction.LayoutFailure, UiErrorPolicy.Decide(fake, inHandler: true));   // cả khi đang trong hộp thoại

        var notified = 0; var recovered = 0;
        var h = new UiErrorHandler(NewLog(), (_, _) => notified++, _ => recovered++, _ => { }, () => _now);
        for (var i = 0; i < 1000; i++) h.Handle(fake);
        Assert.Equal(0, notified);
        Assert.Equal(1000, recovered);   // shell tự chống lặp (cờ mỗi tab) — handler luôn báo
    }

    [Fact]
    public void LoiThuong_KhongMoHopThoaiThuHai_KhiMotHopDangMo()
    {
        var notified = new List<string>();
        UiErrorHandler? h = null;
        h = new UiErrorHandler(NewLog(), (text, _) =>
        {
            notified.Add(text);
            // Trong nested pump của hộp thoại: một lỗi KHÁC bắn vào → không được mở hộp nữa.
            h!.Handle(Thrown("lỗi khác trong lúc hộp mở"));
        }, _ => { }, _ => { }, () => _now);

        h.Handle(Thrown("lỗi một"));
        Assert.Equal(["lỗi một"], notified);
    }

    [Fact]
    public void LoiGiongHet_TrongCuaSoNgan_ChiMoMotHopThoai_RoiMoLaiSauKhiHetHan()
    {
        var notified = 0;
        var h = new UiErrorHandler(NewLog(), (_, _) => notified++, _ => { }, _ => { }, () => _now);
        var ex = Thrown("giống nhau");
        for (var i = 0; i < 50; i++) h.Handle(ex);
        Assert.Equal(1, notified);
        Assert.Equal(49, h.SuppressedNotifications);
        _now += UiErrorHandler.NotifyRepeatWindow + TimeSpan.FromSeconds(1);
        h.Handle(ex);
        Assert.Equal(2, notified);
    }

    [Fact]
    public void LoiVeThread_DongAppDungMotLan()
    {
        var shutdowns = 0;
        var h = new UiErrorHandler(NewLog(), (_, _) => { }, _ => { }, _ => shutdowns++, () => _now);
        var ex = new System.ComponentModel.Win32Exception { HResult = UiErrorPolicy.RenderThreadFailureHResult };
        h.Handle(ex); h.Handle(ex);
        Assert.Equal(1, shutdowns);
    }

    [Fact]
    public void CrashLog_LoiLapLai_GhiMotLanRoiMotDongDemMoiPhut()
    {
        var log = NewLog();
        var ex = Thrown("lặp mãi");
        for (var i = 0; i < 10_000; i++) log.Write("UiThread", ex);
        Assert.Equal(1, CountEntries());

        _now += TimeSpan.FromSeconds(61);
        for (var i = 0; i < 10_000; i++) log.Write("UiThread", ex);
        var text = File.ReadAllText(LogPath);
        Assert.Equal(2, CountEntries());
        Assert.Contains("lặp lại 10000 lần", text);
        Assert.True(new FileInfo(LogPath).Length < 20_000);

        log.Write("UiThread", Thrown("lỗi khác"));   // chữ ký khác vẫn được ghi đầy đủ
        Assert.Equal(3, CountEntries());
    }

    [Fact]
    public void CrashLog_VuotNguong_XoayRaFileMotVaChiGiuMotFileCu()
    {
        var log = NewLog(max: 2000);
        for (var i = 0; i < 40; i++) log.Write("UiThread", Thrown("lỗi số " + i));   // mỗi lỗi một chữ ký riêng
        Assert.True(File.Exists(LogPath));
        Assert.True(File.Exists(LogPath + ".1"));
        Assert.False(File.Exists(LogPath + ".2"));
        Assert.True(new FileInfo(LogPath).Length < 2000 + 3000);   // file hiện hành không vượt ngưỡng quá một mục
        Assert.True(new FileInfo(LogPath + ".1").Length < 2000 + 3000);
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public void BangBaoLoi_NoiDungTabNeuLyDoVaDaGhiLog()
    {
        var inner = new InvalidOperationException("Cannot find resource named 'subtle'.");
        var text = MainWindow.ErrorPanelText("Scrape Data", new Exception("outer", inner));
        Assert.Equal("Tab Scrape Data lỗi giao diện: Cannot find resource named 'subtle'. — đã ghi log", text);
    }

    private int CountEntries() => File.ReadAllLines(LogPath).Count(l => l.StartsWith("=== ", StringComparison.Ordinal));

    /// <summary>Ngoại lệ có StackTrace giả định (StackTrace là thuộc tính ảo) — để thử nhánh nhận dạng layout mà không cần dựng khung WPF thật.</summary>
    private sealed class FakeStack(Exception inner, string stack) : Exception(inner.Message, inner)
    {
        public override string? StackTrace => stack;
    }
}
