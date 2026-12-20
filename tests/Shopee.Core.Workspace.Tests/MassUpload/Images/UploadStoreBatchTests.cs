using System.Net;
using Microsoft.Data.Sqlite;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Images;

namespace Shopee.Core.Tests.MassUpload.Images;

/// <summary>GĐ8: ảnh theo lượt xuất trong <see cref="UploadStore"/> — migration v1 → v2 giữ dữ liệu, ảnh ghi theo lượt, "Xoá ảnh
/// tạm của lượt" KHÔNG xoá ảnh lượt khác (chưa xoá) đang dùng, 404 = đã xoá, xoá hụt thì giữ để bấm lại, không đụng ảnh bảng
/// size.</summary>
public sealed class UploadStoreBatchTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 17, 0, 0, 0, TimeSpan.Zero);

    private readonly string _dir = HarvestTestData.NewTempDir();
    private readonly ManualClock _clock = new(T0);
    private readonly FakeMediaWorld _world = new();
    private readonly HubClient _hub;
    private readonly UploadStore _store;

    public UploadStoreBatchTests()
    {
        _hub = _world.HubClient();
        _store = new UploadStore(DbPath, () => _clock.Now);
    }

    public void Dispose()
    {
        _hub.Dispose();
        HarvestTestData.TryDelete(_dir);
    }

    private string DbPath => Path.Combine(_dir, "upload.db");

    /// <summary>Đặt ảnh thành verified như worker đã làm xong; tên trên Hub = <c>&lt;key&gt;.jpg</c>, có trong kho giả.</summary>
    private void Verify(string shop, string key)
    {
        var e = _store.MarkHosted(new ImagePrepEntry(shop, key, ImagePrepKind.Product, 0), "md5", "image/jpeg",
            $"{HubRoutes.PublicMedia}/{key}.jpg", $"https://media.example.com/api/media/{key}.jpg", T0.AddDays(7))!;
        Assert.True(_store.MarkVerified(e));
        _world.Stored[key + ".jpg"] = [1];
    }

    private SqliteConnection Raw()
    {
        var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString());
        con.Open();
        return con;
    }

    private long Scalar(string sql)
    {
        using var con = Raw();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public async Task XoaLuotA_AnhLuotBDangDung_KhongXoa_XoaBXongMoiXoa()
    {
        await _store.CreateBatchAsync("A", "shop", "Shop 1", null);
        await _store.CreateBatchAsync("B", "shop", "Shop 1", null);
        await _store.EnqueueForBatchAsync("A", "shop", 1, ["chung", "rieng-a"]);
        await _store.EnqueueForBatchAsync("B", "shop", 2, ["chung", "rieng-b"]);
        Verify("shop", "chung");
        Verify("shop", "rieng-a");
        Verify("shop", "rieng-b");

        var a = await _store.ClearBatchAsync("A", _hub);

        Assert.Equal(new BatchClearResult(1, 1, 0, 0), a);
        Assert.Equal(["rieng-a.jpg"], _world.Deleted);
        Assert.Null(_store.Inspect("shop", "rieng-a"));
        Assert.Equal("verified", _store.Inspect("shop", "chung")!.Value.State);
        Assert.Equal("https://media.example.com/api/media/chung.jpg", (await _store.GetResolverAsync("shop", ["chung"]))("chung").Url);
        Assert.Equal(2, _store.RefCount("shop", "chung"));   // ảnh giữ nguyên, kể cả tham chiếu

        var b = await _store.ClearBatchAsync("B", _hub);

        Assert.Equal(new BatchClearResult(2, 0, 0, 0), b);
        Assert.Equal(["rieng-a.jpg", "chung.jpg", "rieng-b.jpg"], _world.Deleted);
        Assert.Null(_store.Inspect("shop", "chung"));
        Assert.All(await _store.ListBatchesAsync(), x => Assert.NotNull(x.ClearedAt));
    }

    [Theory]
    [InlineData(ExportBatchState.Cancelled)]
    [InlineData(ExportBatchState.Failed)]
    public async Task LuotHuyHoacLoi_KhongGiuAnh_XoaLuotXongThiAnhBiXoa(string otherState)
    {
        await _store.CreateBatchAsync("A", "shop", "", null);
        await _store.CreateBatchAsync("B", "shop", "", null);
        await _store.EnqueueForBatchAsync("A", "shop", 1, ["chung"]);
        await _store.EnqueueForBatchAsync("B", "shop", 1, ["chung", "rieng-b"]);
        Verify("shop", "chung");
        Verify("shop", "rieng-b");
        await _store.FinishBatchAsync("A", ExportBatchState.Done, 1, 1, null);
        await _store.FinishBatchAsync("B", otherState, 0, 0, "x");

        var a = await _store.ClearBatchAsync("A", _hub);

        Assert.Equal(new BatchClearResult(1, 0, 0, 0), a);
        Assert.Equal(["chung.jpg"], _world.Deleted);
        Assert.Null(_store.Inspect("shop", "chung"));

        var b = await _store.ClearBatchAsync("B", _hub);   // lượt huỷ / lỗi vẫn xoá được ảnh của chính nó

        Assert.Equal(new BatchClearResult(1, 0, 0, 0), b);
        Assert.Equal(["chung.jpg", "rieng-b.jpg"], _world.Deleted);
    }

    [Fact]
    public async Task LuotXongChuaXoa_VanGiuAnh()
    {
        await _store.CreateBatchAsync("A", "shop", "", null);
        await _store.CreateBatchAsync("B", "shop", "", null);
        await _store.EnqueueForBatchAsync("A", "shop", 1, ["chung"]);
        await _store.EnqueueForBatchAsync("B", "shop", 2, ["chung"]);
        Verify("shop", "chung");
        await _store.FinishBatchAsync("A", ExportBatchState.Done, 1, 1, null);
        await _store.FinishBatchAsync("B", ExportBatchState.Done, 1, 1, null);

        Assert.Equal(new BatchClearResult(0, 1, 0, 0), await _store.ClearBatchAsync("A", _hub));
        Assert.Empty(_world.Deleted);
        Assert.Equal("verified", _store.Inspect("shop", "chung")!.Value.State);
    }

    [Fact]
    public async Task XoaSachKhoAnhGoc_DanhDauLuotCoLinkHub()
    {
        await _store.CreateBatchAsync("hub", "shop", "", null);
        await _store.CreateBatchAsync("cdn", "shop", "", null);
        await _store.FinishBatchAsync("hub", ExportBatchState.Done, 1, 1, null, hubImages: 5, cdnImages: 1);
        await _store.FinishBatchAsync("cdn", ExportBatchState.Done, 1, 1, null, cdnImages: 4);

        Assert.Equal(1, await _store.CountBatchesUsingHubSourcesAsync());
        Assert.Equal(1, await _store.MarkHubSourcesDeletedAsync(T0.AddHours(3)));

        var list = await _store.ListBatchesAsync();
        Assert.Equal(T0.AddHours(3), list.Single(b => b.BatchId == "hub").HubSourcesDeletedAt);
        Assert.Null(list.Single(b => b.BatchId == "cdn").HubSourcesDeletedAt);
        Assert.Equal(0, await _store.CountBatchesUsingHubSourcesAsync());
    }

    [Fact]
    public async Task LuotKhacShop_CungKhoa_KhongTinhLaDungChung()
    {
        await _store.CreateBatchAsync("A", "shop-1", "", null);
        await _store.CreateBatchAsync("B", "shop-2", "", null);
        await _store.EnqueueForBatchAsync("A", "shop-1", 1, ["x"]);
        await _store.EnqueueForBatchAsync("B", "shop-2", 1, ["x"]);
        Verify("shop-1", "x");
        _world.Stored.Clear();
        Verify("shop-2", "x");

        var a = await _store.ClearBatchAsync("A", _hub);

        Assert.Equal(1, a.Deleted);
        Assert.Null(_store.Inspect("shop-1", "x"));
        Assert.Equal("verified", _store.Inspect("shop-2", "x")!.Value.State);
    }

    [Fact]
    public async Task Xoa_Hub404_TinhLaDaXoa_PendingFailedKhongGoiHub_BangSizeKhongBaoGioXoa()
    {
        var sizePath = Path.Combine(_dir, "size.jpeg");
        await File.WriteAllBytesAsync(sizePath, ImageTestData.Jpeg);
        var size = SizeChartImage.FromFile(sizePath);
        await _store.CreateBatchAsync("A", "shop", "", null);
        await _store.EnqueueSizeChartForBatchAsync("A", "shop", size);
        await _store.EnqueueForBatchAsync("A", "shop", 1, ["mat-tren-hub", "cho", "loi"]);
        Verify("shop", "mat-tren-hub");
        _world.Stored.Remove("mat-tren-hub.jpg");
        _world.DeleteOverride = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        _store.MarkFailed(new ImagePrepEntry("shop", "loi", ImagePrepKind.Product, 0), "404");
        var sizeRow = _store.Inspect("shop", size.Key)!.Value;

        var r = await _store.ClearBatchAsync("A", _hub);

        Assert.Equal(new BatchClearResult(3, 0, 1, 0), r);
        Assert.Equal(["mat-tren-hub.jpg"], _world.Deleted);   // pending / failed chưa có gì trên Hub → không gọi
        Assert.Null(_store.Inspect("shop", "cho"));
        Assert.Null(_store.Inspect("shop", "loi"));
        Assert.Equal(sizeRow, _store.Inspect("shop", size.Key)!.Value);
        Assert.Equal(4, (await _store.ListBatchesAsync()).Single().Images);
    }

    [Fact]
    public async Task XoaHut_GiuDeleting_LuotChuaXoaXong_BamLaiThiXong()
    {
        await _store.CreateBatchAsync("A", "shop", "", null);
        await _store.CreateBatchAsync("B", "shop", "", null);
        await _store.EnqueueForBatchAsync("A", "shop", 1, ["x"]);
        await _store.EnqueueForBatchAsync("B", "shop", 1, ["x"]);
        Verify("shop", "x");
        await _store.ClearBatchAsync("B", _hub);   // giữ vì A còn dùng
        _world.DeleteOverride = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);

        var first = await _store.ClearBatchAsync("A", _hub);

        Assert.Equal(new BatchClearResult(0, 0, 0, 1), first);
        Assert.False(first.Complete);
        Assert.Equal("deleting", _store.Inspect("shop", "x")!.Value.State);
        Assert.Null((await _store.ListBatchesAsync()).Single(b => b.BatchId == "A").ClearedAt);

        _world.DeleteOverride = null;
        var second = await _store.ClearBatchAsync("A", _hub);

        Assert.Equal(new BatchClearResult(1, 0, 0, 0), second);
        Assert.Null(_store.Inspect("shop", "x"));
        Assert.NotNull((await _store.ListBatchesAsync()).Single(b => b.BatchId == "A").ClearedAt);
    }

    [Fact]
    public async Task EnqueueForBatch_LuotChuaTao_DaXoa_KhacShop_ThiNem_KhongGhiGi()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.EnqueueForBatchAsync("khong-co", "shop", 1, ["a"]));
        await _store.CreateBatchAsync("A", "shop", "", null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.EnqueueForBatchAsync("A", "shop-khac", 1, ["a"]));
        await _store.ClearBatchAsync("A", _hub);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.EnqueueForBatchAsync("A", "shop", 1, ["a"]));
        Assert.Null(_store.Inspect("shop", "a"));
        Assert.Equal(0, Scalar("SELECT count(*) FROM image_ref;"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.ClearBatchAsync("khong-co", _hub));
    }

    [Fact]
    public async Task ListBatches_MoiNhatTruoc_FinishVaMarkInterrupted()
    {
        await _store.CreateBatchAsync("A", "shop", "Shop A", @"D:\ra");
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _store.CreateBatchAsync("B", "shop", "Shop B", null);
        await _store.EnqueueForBatchAsync("A", "shop", 1, ["a", "b"]);
        await _store.FinishBatchAsync("A", ExportBatchState.Done, 3, 2, null);

        Assert.Equal(1, await _store.MarkInterruptedBatchesAsync());

        var list = await _store.ListBatchesAsync();
        Assert.Equal(["B", "A"], list.Select(b => b.BatchId));
        Assert.Equal(("Shop A", ExportBatchState.Done, 3, 2, @"D:\ra", 2), (list[1].ShopLabel, list[1].State, list[1].Products,
            list[1].Files, list[1].OutputDir, list[1].Images));
        Assert.Equal(T0, list[1].CreatedAt);
        Assert.Equal(ExportBatchState.Failed, list[0].State);
        Assert.NotNull(list[0].Note);
    }

    [Fact]
    public async Task Migration_DbV1_LenV2_GiuDuLieu()
    {
        using (var con = Raw())
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = $"""
                CREATE TABLE image_prep (shop_key TEXT NOT NULL, source_key TEXT NOT NULL, kind TEXT NOT NULL DEFAULT 'product',
                    state TEXT NOT NULL DEFAULT 'pending', md5 TEXT, content_type TEXT, source_path TEXT, hub_path TEXT, url TEXT,
                    expires_at INTEGER, attempts INTEGER NOT NULL DEFAULT 0, next_attempt_at INTEGER NOT NULL DEFAULT 0, last_error TEXT,
                    updated_at INTEGER NOT NULL, PRIMARY KEY (shop_key, source_key));
                CREATE TABLE image_ref (shop_key TEXT NOT NULL, source_key TEXT NOT NULL, item_id INTEGER NOT NULL,
                    PRIMARY KEY (shop_key, source_key, item_id));
                INSERT INTO image_prep (shop_key, source_key, state, hub_path, url, expires_at, updated_at)
                VALUES ('shop', 'cu', 'verified', '/api/media/cu.jpg', 'https://media.example.com/api/media/cu.jpg', {T0.AddDays(7).ToUnixTimeMilliseconds()}, 1);
                INSERT INTO image_ref VALUES ('shop', 'cu', 9);
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }

        Assert.Equal("https://media.example.com/api/media/cu.jpg", (await _store.GetResolverAsync("shop", ["cu"]))("cu").Url);
        Assert.Equal((long)UploadStore.SchemaVersion, Scalar("PRAGMA user_version;"));
        Assert.Equal(1, _store.RefCount("shop", "cu"));
        await _store.CreateBatchAsync("A", "shop", "", null);
        await _store.EnqueueForBatchAsync("A", "shop", 9, ["cu"]);
        Assert.Equal(1, (await _store.ListBatchesAsync()).Single().Images);

        // Mở lại lần nữa: không migrate lại, không mất gì.
        var reopened = new UploadStore(DbPath, () => _clock.Now);
        Assert.Single(await reopened.ListBatchesAsync());
        Assert.Equal((long)UploadStore.SchemaVersion, Scalar("PRAGMA user_version;"));
        Assert.Equal(7, UploadStore.SchemaVersion);
    }

    // ── GĐ10 v6: sổ SKU đã xuất ────────────────────────────────────────────────────────────────────────────────────────

    private void Exec(string sql)
    {
        using var con = Raw();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Hạ một DB đã khởi tạo về v5 (bỏ sổ SKU đã xuất) rồi dựng tay các lượt cũ.</summary>
    private void MakeV5(string extraSql)
    {
        _ = _store.ListBatchesAsync().Result;                       // khởi tạo schema (v6)
        Exec("DROP TABLE IF EXISTS exported_sku; PRAGMA user_version = 5;");
        Exec(extraSql);
    }

    [Fact]
    public async Task NangLenV6_DungSoTuCacLuotDoneCu_MotLan_ShopeeShopIdNull_BoLuotLoi()
    {
        MakeV5("""
            INSERT INTO export_batch (batch_id, shop_key, shop_label, created_at, state) VALUES
                ('A', 'S', 'Shop', 1000, 'done'), ('B', 'S', 'Shop', 2000, 'failed'), ('C', 'S', 'Shop', 3000, 'done'), ('D', 'T', 'Shop 2', 4000, 'done');
            INSERT INTO batch_image (batch_id, shop_key, source_key) VALUES
                ('A', 'S', 'img1'), ('A', 'S', 'img2'), ('B', 'S', 'img3'), ('C', 'S', 'img1'), ('C', 'S', 'img4'), ('D', 'T', 'img9');
            INSERT INTO image_ref (shop_key, source_key, item_id) VALUES
                ('S', 'img1', 111), ('S', 'img1', 222), ('S', 'img2', 111), ('S', 'img3', 333), ('S', 'img4', 444), ('T', 'img9', 555);
            """);

        var reopened = new UploadStore(DbPath, () => _clock.Now);
        Assert.Equal(1, await reopened.CountExportedSkusOfBatchAsync("D"));       // khởi tạo + migrate
        Assert.Equal((long)UploadStore.SchemaVersion, Scalar("PRAGMA user_version;"));

        var a = await reopened.ListExportedSkusOfBatchAsync("A");
        Assert.Equal([("111", 111L), ("222", 222L)], a.Select(e => (e.Sku, e.ItemId)));
        Assert.All(a, e => Assert.Null(e.ShopeeShopId));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1000), a[0].ExportedAt);
        Assert.Equal(new[] { "111", "222", "444" }.Order(), (await reopened.FindExportedAsync(["S"], null, ["111", "222", "444", "333"], [])).Select(e => e.Sku).Distinct().Order());
        Assert.Equal(0, await reopened.CountExportedSkusOfBatchAsync("B"));       // lượt lỗi không vào sổ
        Assert.Single(await reopened.FindExportedAsync(["T"], null, [], [555]));  // tra theo itemId, shop khác tách riêng
        Assert.Empty(await reopened.FindExportedAsync(["S"], null, [], [555]));

        // Mở lại lần nữa: không dựng lại, không nhân đôi.
        var again = new UploadStore(DbPath, () => _clock.Now);
        Assert.Equal(2, await again.CountExportedSkusOfBatchAsync("A"));
        Assert.Equal(6, Scalar("SELECT count(*) FROM exported_sku;"));   // A: 2, C: 3, D: 1
    }

    [Fact]
    public async Task BanDevCuCuaV6_ThieuCotShopeeShopId_ThemCot_GiuDong()
    {
        _ = await _store.ListBatchesAsync();
        Exec("""
            DROP TABLE exported_sku;
            CREATE TABLE exported_sku (shop_key TEXT NOT NULL, sku TEXT NOT NULL, item_id_goc INTEGER NOT NULL, batch_id TEXT NOT NULL,
                exported_at INTEGER NOT NULL, PRIMARY KEY (shop_key, batch_id, sku));
            INSERT INTO exported_sku VALUES ('S', 'B00001', 5, 'cu', 1000);
            PRAGMA user_version = 6;
            """);

        var reopened = new UploadStore(DbPath, () => _clock.Now);
        var old = Assert.Single(await reopened.FindExportedAsync(["S"], null, ["b00001"], []));
        Assert.Equal(("cu", (long?)null), (old.BatchId, old.ShopeeShopId));
        await reopened.RecordExportedSkusAsync("S", 214522044, "moi", [("B00002", 6)], T0);
        Assert.Single(await reopened.FindExportedAsync(["khac"], 214522044, ["B00002"], []));   // tra theo shopee_shop_id chạy được
        Assert.Equal(1, Scalar("SELECT count(*) FROM pragma_table_info('exported_sku') WHERE name = 'shopee_shop_id';"));
    }

    // ── v7: danh sách file đã xuất của lượt ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task FileCuaLuot_GhiLietKeXoa_KhongTronGiuaCacLuot_GhiLaiKhongNhanDoi()
    {
        Assert.Empty(await _store.ListExportFilesOfBatchAsync("A"));
        Assert.Equal(2, await _store.RecordExportFilesAsync("A", [@"D:\ra\a_1.xlsx", @"D:\ra\a_2.xlsx", @"D:\ra\a_1.xlsx"]));
        Assert.Equal(1, await _store.RecordExportFilesAsync("B", [@"D:\ra\b_1.xlsx"]));
        Assert.Equal(0, await _store.RecordExportFilesAsync("A", [@"D:\ra\a_1.xlsx"]));
        Assert.Equal([@"D:\ra\a_1.xlsx", @"D:\ra\a_2.xlsx"], await _store.ListExportFilesOfBatchAsync("A"));
        Assert.Equal(2, await _store.DeleteExportFilesOfBatchAsync("A"));
        Assert.Empty(await _store.ListExportFilesOfBatchAsync("A"));
        Assert.Single(await _store.ListExportFilesOfBatchAsync("B"));
    }

    [Fact]
    public async Task NangLenV7_TuDbV6_ThemBangExportFile_GiuSoSku()
    {
        _ = await _store.ListBatchesAsync();
        Exec("""
            DROP TABLE export_file;
            INSERT INTO exported_sku (shop_key, sku, item_id_goc, batch_id, exported_at) VALUES ('S', 'B1', 5, 'cu', 1000);
            PRAGMA user_version = 6;
            """);

        var reopened = new UploadStore(DbPath, () => _clock.Now);
        Assert.Empty(await reopened.ListExportFilesOfBatchAsync("cu"));                 // khởi tạo + migrate
        Assert.Equal(7L, Scalar("PRAGMA user_version;"));
        Assert.Equal(1, await reopened.CountExportedSkusOfBatchAsync("cu"));            // dữ liệu v6 còn nguyên
        await reopened.RecordExportFilesAsync("cu", [@"D:\x.xlsx"]);
        Assert.Equal(1, Scalar("SELECT count(*) FROM export_file;"));
    }

    [Fact]
    public async Task ClearBatch_NhieuAnh_XoaDuKhongSpamLogTungAnhThanhCong()
    {
        var logs = new System.Collections.Concurrent.ConcurrentBag<string>();
        var store = new UploadStore(DbPath, () => _clock.Now, log: s => logs.Add(s));
        await store.CreateBatchAsync("lot-big", "shop-a", "Shop A", @"D:\out");
        var keys = Enumerable.Range(1, 20).Select(i => $"img-{i:D3}").ToList();
        await store.EnqueueForBatchAsync("lot-big", "shop-a", 100, keys);
        foreach (var k in keys)
        {
            var hosted = store.MarkHosted(new ImagePrepEntry("shop-a", k, ImagePrepKind.Product, 0),
                "md5", "image/jpeg", $"{HubRoutes.PublicMedia}/{k}.jpg", $"https://media.example.com/api/media/{k}.jpg", T0.AddDays(7))!;
            Assert.True(store.MarkVerified(hosted));
            _world.Stored[k + ".jpg"] = [1];
        }

        var r = await store.ClearBatchAsync("lot-big", _hub);

        Assert.Equal((20, 0, 0, 0), (r.Deleted, r.SharedKept, r.SizeChartKept, r.Failed));
        // Chỉ 1 dòng tổng kết, KHÔNG spam 20 dòng "đã xoá ảnh ..." làm treo UI khi xoá lượt lớn
        var only = Assert.Single(logs);
        Assert.Contains("lot-big", only);
        Assert.Contains("xoá 20", only);
        Assert.All(keys, k => Assert.Null(store.Inspect("shop-a", k)));
    }
}
