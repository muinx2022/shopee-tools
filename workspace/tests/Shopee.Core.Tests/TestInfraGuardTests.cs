using System.Reflection;

namespace Shopee.Core.Tests;

/// <summary>
/// Chốt hạ tầng test (plan 2026-12-01-harvest-day-media-len-hub.md, mục 9 M8). xUnit 2.5.3 chỉ gọi dọn dẹp bất đồng bộ của lớp test qua <see cref="IAsyncLifetime"/>: một lớp chỉ implement
/// <see cref="IAsyncDisposable"/> thì <c>DisposeAsync</c> KHÔNG BAO GIỜ được gọi. <c>MassUploadExporterTests</c> từng như vậy → mỗi bài để lại một vòng nền <c>ImagePrepWorker</c> chạy mãi (quét sổ 20 ms
/// một lần trên thư mục đã xoá), vài trăm vòng như thế ăn hết luồng thread pool làm cả bộ test treo / chập chờn.
/// </summary>
public sealed class TestInfraGuardTests
{
    private static bool IsTestClass(Type t) =>
        t.IsClass && !t.IsAbstract && t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Any(m => m.GetCustomAttributes(typeof(FactAttribute), inherit: true).Length > 0);   // [Theory] kế thừa [Fact]

    [Fact]
    public void LopTest_ChiImplementIAsyncDisposable_KhongDuocCo_VixUnit253KhongBaoGioGoiDisposeAsync()
    {
        var bad = typeof(TestInfraGuardTests).Assembly.GetTypes()
            .Where(IsTestClass)
            .Where(t => typeof(IAsyncDisposable).IsAssignableFrom(t) && !typeof(IAsyncLifetime).IsAssignableFrom(t))
            .Select(t => t.FullName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.True(bad.Count == 0, "Các lớp test có DisposeAsync nhưng xUnit 2.5.3 không gọi (đổi sang IAsyncLifetime): " + string.Join(", ", bad));
    }

    [Fact]
    public void MassUploadExporterTests_DaDoiSangIAsyncLifetime_WorkerAnhDuocDungSauMoiBai()
    {
        // Chỗ rò cụ thể đã tìm ra: Exporter().RunAsync khởi động ImagePrepWorker; chỉ IAsyncLifetime mới bảo đảm worker được dừng.
        Assert.True(typeof(IAsyncLifetime).IsAssignableFrom(typeof(MassUpload.Export.MassUploadExporterTests)));
    }
}
