using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

public sealed class VideoKnownStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shopee-video-known-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { /* bỏ qua */ }
    }

    private string FileAt(string name = "video-known.json") => Path.Combine(_dir, name);

    [Fact]
    public void LuuBen_NapLaiInstanceMoi_GiuThuTuMoiNhatKhiThemTrung_VaBoIdKhongHopLe()
    {
        var path = FileAt();
        var s1 = new VideoKnownStore(path);
        Assert.Equal(3, s1.Add(1443095740, [10, 0, -5, 20, 30, 10]));
        Assert.Equal([20L, 30L, 10L], s1.Get(1443095740));
        Assert.Empty(s1.Get(999));
        Assert.Empty(s1.Get(0));

        // Tạo instance mới đọc lại từ đĩa
        var s2 = new VideoKnownStore(path);
        Assert.Equal([20L, 30L, 10L], s2.Get(1443095740));

        s2.Add(1443095740, [20, 40]);
        var s3 = new VideoKnownStore(path);
        Assert.Equal([30L, 10L, 20L, 40L], s3.Get(1443095740));
    }

    [Fact]
    public void Tran50000IdMoiShop_CatGiuPhanTuMoiNhat()
    {
        var store = new VideoKnownStore();
        var ids = Enumerable.Range(1, VideoKnownStore.MaxIdsPerShop + 25).Select(i => (long)i).ToArray();
        var count = store.Add(7, ids);
        Assert.Equal(VideoKnownStore.MaxIdsPerShop, count);
        var got = store.Get(7);
        Assert.Equal(VideoKnownStore.MaxIdsPerShop, got.Count);
        Assert.Equal(26L, got[0]);
        Assert.Equal(ids[^1], got[^1]);
    }

    [Fact]
    public void FileJsonHong_KhoiTaoRongKhongNem_VaGhiDeDuoc()
    {
        Directory.CreateDirectory(_dir);
        var path = FileAt("broken.json");
        File.WriteAllText(path, "{ json hong");
        var logs = new List<string>();
        var store = new VideoKnownStore(path, logs.Add);
        Assert.Empty(store.Get(7));
        Assert.NotEmpty(logs);

        Assert.Equal(1, store.Add(7, [51473269500]));
        var reload = new VideoKnownStore(path);
        Assert.Equal([51473269500L], reload.Get(7));
    }

    [Fact]
    public async Task ThreadSafe_GhiDocDongThoi_KhongMatIdVaKhongHongFile()
    {
        var path = FileAt("concurrent.json");
        var store = new VideoKnownStore(path);
        var tasks = Enumerable.Range(0, 8).Select(w => Task.Run(() =>
        {
            for (var i = 1; i <= 50; i++)
            {
                store.Add(77, [w * 1000L + i]);
                _ = store.Get(77);
            }
        }));
        await Task.WhenAll(tasks);

        var reload = new VideoKnownStore(path);
        var got = reload.Get(77);
        Assert.Equal(400, got.Count);
        Assert.Equal(400, got.Distinct().Count());
    }

    [Fact]
    public void FileBiKhoaDocQuyen_HoanGhiDeVaTuDocGopKhiNhaKhoa()
    {
        var path = FileAt("locked.json");
        var seed = new VideoKnownStore(path);
        seed.Add(7, [111, 222]);

        var logs = new List<string>();
        VideoKnownStore store;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new VideoKnownStore(path, logs.Add);
            Assert.NotEmpty(logs);
            store.Add(7, [333]);
            Assert.Equal([333L], store.Get(7));
        }

        // Trong lúc file bị khoá, dữ liệu gốc [111, 222] trên đĩa không được bị ghi đè mất
        var diskDuringLock = new VideoKnownStore(path);
        Assert.Equal([111L, 222L], diskDuringLock.Get(7));

        // Khi nhả khoá và Add tiếp, store tự đọc gộp từ đĩa rồi lưu bền đủ [111, 222, 333, 444]
        store.Add(7, [444]);
        Assert.Equal([111L, 222L, 333L, 444L], store.Get(7));

        var reloaded = new VideoKnownStore(path);
        Assert.Equal([111L, 222L, 333L, 444L], reloaded.Get(7));
    }
}
