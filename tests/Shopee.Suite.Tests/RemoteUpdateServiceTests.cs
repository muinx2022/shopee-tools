using System.IO;
using Shopee.Core.Coordination;
using Shopee.Suite.Services;

namespace Shopee.Suite.Tests;

/// <summary>Lệnh update do Hub đẩy bị HOÃN: Hub phải thấy lý do (ack "deferred: …" không terminal), đúng một lần cho mỗi (lệnh, lý do).</summary>
public sealed class RemoteUpdateServiceTests : IDisposable
{
    private sealed class FakeSink : IUpdateAckSink
    {
        public readonly List<string> Acks = [];
        public bool Ok = true;
        public Task<bool> TryAckUpdateAsync(string status) { Acks.Add(status); return Task.FromResult(Ok); }
    }

    private readonly string _file = Path.Combine(Path.GetTempPath(), "shopee-test-update-request-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose()
    {
        UpdateGate.RemoteBlocker = null;
        try { File.Delete(_file); } catch { }
    }

    [Fact]
    public async Task Hoan_AckDeferredMotLan_DoiLyDoThiAckLai_LenhMoiThiAckLai()
    {
        var svc = new RemoteUpdateService(_file);
        var sink = new FakeSink();
        var lyDo = "Product Man còn thay đổi chưa lưu";
        UpdateGate.RemoteBlocker = () => lyDo;

        await svc.HandleAsync(sink, "2026-12-10T10:00:00Z");
        await svc.HandleAsync(sink, "2026-12-10T10:00:00Z");   // poll 12s sau: cùng lệnh, cùng lý do → không gửi lại
        Assert.Equal(["deferred: Product Man còn thay đổi chưa lưu"], sink.Acks);

        lyDo = "Product Man đang xuất Excel";
        await svc.HandleAsync(sink, "2026-12-10T10:00:00Z");
        Assert.Equal(2, sink.Acks.Count);
        Assert.Equal("deferred: Product Man đang xuất Excel", sink.Acks[1]);

        await svc.HandleAsync(sink, "2026-12-10T10:05:00Z");   // lệnh mới
        Assert.Equal(3, sink.Acks.Count);
        Assert.False(File.Exists(_file));   // hoãn không persist: không bị coi là đã xử
    }

    [Fact]
    public async Task Hoan_AckThatBai_ThiLanSauGuiLai()
    {
        var svc = new RemoteUpdateService(_file);
        var sink = new FakeSink { Ok = false };
        UpdateGate.RemoteBlocker = () => "đang xuất";
        await svc.HandleAsync(sink, "t1");
        await svc.HandleAsync(sink, "t1");
        Assert.Equal(2, sink.Acks.Count);   // mạng lỗi → chưa tính là đã báo
        sink.Ok = true;
        await svc.HandleAsync(sink, "t1");
        await svc.HandleAsync(sink, "t1");
        Assert.Equal(3, sink.Acks.Count);
    }
}
