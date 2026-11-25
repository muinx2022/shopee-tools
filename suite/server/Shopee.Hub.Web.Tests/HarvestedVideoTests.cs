using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Shopee.Core.Coordination;
using Shopee.Hub;
using static Shopee.Hub.Web.Tests.HarvestedProductsHttpTests;

namespace Shopee.Hub.Web.Tests;

/// <summary>Dựng raw PDP có (hoặc không có) khối <c>data.product_images.video</c> cho test has_video (GĐ7.3).</summary>
internal static class VideoRaw
{
    public const string Cdn = "https://mms.vod.susercontent.com/";
    public const string Path = "api/v4/11110105/mms/vn-11110105-6va09-mo6kxbyip89213.16000101778658440.mp4";

    /// <summary><paramref name="videoJson"/> null = không có khoá <c>video</c> trong <c>product_images</c>; "null" = <c>video: null</c>.</summary>
    public static string Of(long itemId, string? videoJson, bool coProductImages = true)
    {
        var pi = !coProductImages ? "" :
            ",\"product_images\":{\"images\":[\"a\"]" + (videoJson is null ? "" : ",\"video\":" + videoJson) + "}";
        return "{\"error\":null,\"data\":{\"item\":{\"item_id\":" + itemId + ",\"shop_id\":777,\"title\":\"x\"}" + pi + "}}";
    }

    // Dạng 1 — có format (như 726/730 SP thật): link nằm ở default_format / formats.
    public static string CoFormat(string vid = "vn-11110105-6v98j-mlxeazq2pvyge0") =>
        "{\"vid\":\"" + vid + "\",\"formats\":[{\"url\":\"https://down-ws-vn.vod.susercontent.com/" + Path + "\",\"path\":\"" + Path + "\"}]," +
        "\"version\":1,\"duration\":18,\"video_id\":\"" + Path + "\",\"default_format\":{\"url\":\"" + Cdn + "api/v4/11110105/mms/" + vid + ".default.mp4\",\"defn\":\"V540P\"}}";

    // Dạng 2 — chỉ có video_id dạng đường dẫn (3 SP lệch thật): default_format = formats = null.
    public const string ChiVideoIdDuongDan =
        "{\"vid\":\"vn-11110105-6va09-mo6kxbyip89213\",\"formats\":null,\"version\":1,\"duration\":18,\"mms_data\":null,\"video_id\":\"" + Path +
        "\",\"thumb_url\":\"vn-11110105-6va09-mo6kxbyip89213_cover\",\"item_cover\":null,\"default_format\":null}";

    // Dạng 3 — hex cũ (1 SP thật): vid rỗng, video_id hex 32, chỉ còn duration; không dựng được link.
    public const string HexCu =
        "{\"vid\":\"\",\"formats\":null,\"version\":1,\"duration\":24,\"mms_data\":null,\"video_id\":\"bfe32018a83facadefc27ee3fb26d500\"," +
        "\"thumb_url\":\"1ce6f49148ad0e0ac9fe2ed500fd87db\",\"default_format\":null}";

    // Khối video có mặt nhưng mọi dấu hiệu đều rỗng → KHÔNG tính là có video.
    public const string RongHet =
        "{\"vid\":\"\",\"formats\":[],\"duration\":0,\"video_id\":\"\",\"default_format\":null}";
}

/// <summary>
/// <b>Migration 8 (cột <c>has_video</c> + hàm <c>harvest_has_video</c> + backfill <c>video_urls</c>)</b> trên Postgres thật. Dựng lại
/// đúng trạng thái DB cũ: gỡ cột + xoá dòng version 8 rồi nạp dòng "kiểu cũ" bằng SQL thẳng (cột chưa có, video_urls do client cũ rút),
/// sau đó cho <see cref="ProductDb.InitAsync"/> chạy migration 8 lần nữa. Lớp riêng = database riêng, không ảnh hưởng test khác.
/// </summary>
public sealed class HarvestedVideoMigrationTests : IClassFixture<HarvestHubApp>
{
    private readonly HarvestHubApp _app;

    public HarvestedVideoMigrationTests(HarvestHubApp app) => _app = app;

    private static long IdMoi() => Random.Shared.NextInt64(1_000_000_000, 9_000_000_000);

    private static async Task Exec(NpgsqlConnection conn, string sql, params object[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var p in ps) cmd.Parameters.AddWithValue(p);
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed record Dong(bool HasVideo, string VideoUrls, int HarvestCount, DateTime UpdatedAt);

    private static async Task<Dong> Doc(NpgsqlConnection conn, long id)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT has_video, coalesce(video_urls::text, 'null'), harvest_count, updated_at FROM harvested_products WHERE item_id = $1;", conn);
        cmd.Parameters.AddWithValue(id);
        await using var rd = await cmd.ExecuteReaderAsync();
        Assert.True(await rd.ReadAsync(), "dòng biến mất sau migration");
        return new Dong(rd.GetBoolean(0), rd.GetString(1), rd.GetInt32(2), rd.GetDateTime(3));
    }

    [PgFact]
    public async Task Backfill_4DangVideo_DungCoVaDungLink()
    {
        await _app.KhachCoTokenAsync();   // chờ host migrate xong (cột has_video đã có), rồi lùi về trạng thái trước migration 8
        await using var conn = await _app.MoDbAsync();
        await Exec(conn, "ALTER TABLE harvested_products DROP COLUMN has_video; DELETE FROM schema_version WHERE version = 8;");

        var coFormat = IdMoi();      // dạng 1: client đã rút link từ default_format + formats
        var chiVideoId = IdMoi();    // dạng 2: chỉ video_id đường dẫn, video_urls rỗng
        var hexCu = IdMoi();         // dạng 3: hex cũ
        var khongVideo = IdMoi();    // video: null
        var khongKhoi = IdMoi();     // không có product_images
        var rongHet = IdMoi();       // khối video toàn dấu hiệu rỗng
        var daCoLink = IdMoi();      // video_id đường dẫn nhưng video_urls đã có link tay → không đè
        var urlDayDu = IdMoi();      // video_id là URL đầy đủ → giữ nguyên
        var mp4KhongGach = IdMoi();  // "clip.MP4" không có '/'
        var khoangTrangLa = IdMoi(); // video_id bọc khoảng trắng Unicode (tab, U+0085, NBSP, U+3000, xuống dòng): C# Trim() / dotNetTrim cắt hết → SQL phải cắt cùng tập
        var goc = DateTime.UtcNow.AddDays(-3);
        goc = new DateTime(goc.Ticks - goc.Ticks % 10, DateTimeKind.Utc);   // timestamptz chỉ giữ tới micro giây
        var legacy = new (long Id, string Raw, string? Urls)[]
        {
            (coFormat, VideoRaw.Of(coFormat, VideoRaw.CoFormat()), "[\"" + VideoRaw.Cdn + "api/v4/11110105/mms/vn-11110105-6v98j-mlxeazq2pvyge0.default.mp4\"]"),
            (chiVideoId, VideoRaw.Of(chiVideoId, VideoRaw.ChiVideoIdDuongDan), "[]"),
            (hexCu, VideoRaw.Of(hexCu, VideoRaw.HexCu), "[]"),
            (khongVideo, VideoRaw.Of(khongVideo, "null"), "[]"),
            (khongKhoi, VideoRaw.Of(khongKhoi, null, coProductImages: false), null),
            (rongHet, VideoRaw.Of(rongHet, VideoRaw.RongHet), "[]"),
            (daCoLink, VideoRaw.Of(daCoLink, VideoRaw.ChiVideoIdDuongDan), "[\"https://tay/x.mp4\"]"),
            (urlDayDu, VideoRaw.Of(urlDayDu, "{\"video_id\":\"https://cdn.example/a/b.mp4\"}"), "[]"),
            (mp4KhongGach, VideoRaw.Of(mp4KhongGach, "{\"video_id\":\"clip.MP4\"}"), null),
            (khoangTrangLa, VideoRaw.Of(khoangTrangLa, "{\"video_id\":\"\\t\\u0085\\u00a0 //api/v4/1/mms/x.mp4\\u3000\\r\\n\\u2028\",\"default_format\":null}"), "[]"),
        };
        foreach (var (id, raw, urls) in legacy)
        {
            await using var cmd = new NpgsqlCommand(@"
INSERT INTO harvested_products (item_id, shop_id, raw, raw_hash, harvested_at, video_urls, updated_at)
VALUES ($1, 777, $2::jsonb, $3, now(), $4::jsonb, $5);", conn);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(raw);
            cmd.Parameters.AddWithValue("h-" + id);
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)urls ?? DBNull.Value });
            cmd.Parameters.AddWithValue(goc);
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var pdb = new ProductDb(_app.TestConn)) await pdb.InitAsync(CancellationToken.None);

        var url = VideoRaw.Cdn + VideoRaw.Path;
        Assert.Equal(new Dong(true, "[\"" + VideoRaw.Cdn + "api/v4/11110105/mms/vn-11110105-6v98j-mlxeazq2pvyge0.default.mp4\"]", 1, goc), await Doc(conn, coFormat));
        var b = await Doc(conn, chiVideoId);
        Assert.True(b.HasVideo);
        Assert.Equal("[\"" + url + "\"]", b.VideoUrls);
        Assert.Equal(1, b.HarvestCount);
        Assert.Equal(goc, b.UpdatedAt);   // sửa cột rút ra, KHÔNG coi là lần cào lại
        var h = await Doc(conn, hexCu);
        Assert.True(h.HasVideo);          // vẫn có video dù không dựng được link
        Assert.Equal("[]", h.VideoUrls);
        Assert.False((await Doc(conn, khongVideo)).HasVideo);
        var kk = await Doc(conn, khongKhoi);
        Assert.False(kk.HasVideo);
        Assert.Equal("null", kk.VideoUrls);
        Assert.False((await Doc(conn, rongHet)).HasVideo);
        Assert.Equal("[\"https://tay/x.mp4\"]", (await Doc(conn, daCoLink)).VideoUrls);
        Assert.Equal("[\"https://cdn.example/a/b.mp4\"]", (await Doc(conn, urlDayDu)).VideoUrls);
        var m = await Doc(conn, mp4KhongGach);
        Assert.True(m.HasVideo);
        Assert.Equal("[\"" + VideoRaw.Cdn + "clip.MP4\"]", m.VideoUrls);   // video_urls null cũng được backfill
        Assert.Equal("[\"" + VideoRaw.Cdn + "api/v4/1/mms/x.mp4\"]", (await Doc(conn, khoangTrangLa)).VideoUrls);   // cắt cùng tập khoảng trắng với C# / JS

        // Chạy lại lần nữa (xoá dòng version để ép chạy) phải y nguyên: migration idempotent.
        await Exec(conn, "DELETE FROM schema_version WHERE version = 8;");
        await using (var pdb = new ProductDb(_app.TestConn)) await pdb.InitAsync(CancellationToken.None);
        Assert.Equal("[\"" + url + "\"]", (await Doc(conn, chiVideoId)).VideoUrls);
        Assert.True((await Doc(conn, hexCu)).HasVideo);
    }

    [PgFact]
    public async Task HamHasVideo_TungDauHieuDocLap()
    {
        await _app.KhachCoTokenAsync();
        await using var conn = await _app.MoDbAsync();
        (string Video, bool Mong)[] ca =
        [
            ("{\"vid\":\"v\"}", true),
            ("{\"video_id\":\"x\"}", true),
            ("{\"default_format\":{}}", true),
            ("{\"formats\":[{}]}", true),
            ("{\"duration\":1}", true),
            ("{\"duration\":0.5}", true),
            ("{\"vid\":\"\",\"video_id\":\"\",\"default_format\":null,\"formats\":[],\"duration\":0}", false),
            ("{\"formats\":{}}", false),
            ("{\"duration\":-3}", false),
            ("{\"duration\":\"24\"}", false),     // không phải số
            ("{\"vid\":null}", false),
            ("{}", false),
            ("null", false),
            ("[]", false),
            ("\"x\"", false),
            ("5", false),
        ];
        foreach (var (video, mong) in ca)
        {
            await using var cmd = new NpgsqlCommand("SELECT harvest_has_video($1::jsonb);", conn);
            cmd.Parameters.AddWithValue(VideoRaw.Of(1, video));
            Assert.True(mong == (bool)(await cmd.ExecuteScalarAsync())!, $"video={video} mong={mong}");
        }
        foreach (var raw in new[] { "{}", "{\"data\":null}", "{\"data\":\"x\"}", "{\"data\":{\"product_images\":null}}", "[]" })
        {
            await using var cmd = new NpgsqlCommand("SELECT harvest_has_video($1::jsonb);", conn);
            cmd.Parameters.AddWithValue(raw);
            Assert.False((bool)(await cmd.ExecuteScalarAsync())!, raw);
        }
    }
}

/// <summary><b>has_video qua đường ghi (upsert batch) và đường đọc (rows, by-items)</b> — host thật + Postgres thật.</summary>
public sealed class HarvestedVideoHttpTests : IClassFixture<HarvestHubApp>
{
    private readonly HarvestHubApp _app;

    public HarvestedVideoHttpTests(HarvestHubApp app) => _app = app;

    private static long IdMoi() => Random.Shared.NextInt64(1_000_000_000, 9_000_000_000);
    private static string AcctMoi() => "acct-" + Guid.NewGuid().ToString("N")[..10];

    private static HarvestedProductItem Sp(long itemId, string raw, string? acct = null, int? rowNo = null, string[]? videoUrls = null,
        string hash = "h") =>
        new(itemId, 777, $"https://shopee.vn/product/777/{itemId}", "Ao", 100352, [100017], 0, 99000, 129000, 150000, 1, 1,
            ["https://down-vn.img.susercontent.com/file/a"], videoUrls, null, raw, hash + "-" + itemId,
            acct, acct is null ? null : "S1", rowNo, DateTimeOffset.UtcNow);

    private static async Task Nap(HttpClient c, params HarvestedProductItem[] items)
    {
        var res = await c.PostAsJsonAsync(HubRoutes.HarvestedProductsBatch,
            new HarvestedProductBatchRequest("may-test", DateTimeOffset.UtcNow, [.. items]));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = (await res.Content.ReadFromJsonAsync<HarvestedProductBatchResponse>())!;
        Assert.All(body.Results, r => Assert.True(r.Ok, r.Reason));
    }

    private async Task<bool?> DocHasVideo(long id)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand("SELECT has_video FROM harvested_products WHERE item_id = $1;", conn);
        cmd.Parameters.AddWithValue(id);
        return await cmd.ExecuteScalarAsync() as bool?;
    }

    [PgFact]
    public async Task Upsert_HubTuTinhHasVideoTuRaw_KhongPhuThuocClient()
    {
        var c = await _app.KhachCoTokenAsync();
        var coFormat = IdMoi();
        var chiVideoId = IdMoi();
        var hexCu = IdMoi();
        var khong = IdMoi();
        var rongHet = IdMoi();

        // Client KHÔNG gửi link (VideoUrls null) hay cờ nào: Hub vẫn tính từ raw.
        await Nap(c,
            Sp(coFormat, VideoRaw.Of(coFormat, VideoRaw.CoFormat())),
            Sp(chiVideoId, VideoRaw.Of(chiVideoId, VideoRaw.ChiVideoIdDuongDan)),
            Sp(hexCu, VideoRaw.Of(hexCu, VideoRaw.HexCu)),
            Sp(khong, VideoRaw.Of(khong, "null")),
            Sp(rongHet, VideoRaw.Of(rongHet, VideoRaw.RongHet)));

        Assert.True(await DocHasVideo(coFormat));
        Assert.True(await DocHasVideo(chiVideoId));
        Assert.True(await DocHasVideo(hexCu));
        Assert.False(await DocHasVideo(khong));
        Assert.False(await DocHasVideo(rongHet));
    }

    [PgFact]
    public async Task Upsert_RawDoiThiCapNhatCo_RawGiongThiGiu()
    {
        var c = await _app.KhachCoTokenAsync();
        var id = IdMoi();
        await Nap(c, Sp(id, VideoRaw.Of(id, null), hash: "a"));
        Assert.False(await DocHasVideo(id));

        // Lần cào sau SP đã có video (hash khác) → ghi đè và bật cờ.
        await Nap(c, Sp(id, VideoRaw.Of(id, VideoRaw.ChiVideoIdDuongDan), hash: "b"));
        Assert.True(await DocHasVideo(id));

        // Lần sau nữa video bị gỡ → tắt cờ (cờ đi theo raw đang giữ, không dính mãi).
        await Nap(c, Sp(id, VideoRaw.Of(id, "null"), hash: "c"));
        Assert.False(await DocHasVideo(id));
    }

    [PgFact]
    public async Task Upsert_RawCanCatRiengTu_VanTinhDungHasVideo()
    {
        var c = await _app.KhachCoTokenAsync();
        var id = IdMoi();
        // Raw có khối account → HarvestRawGuard cắt và ghi lại raw; has_video tính từ raw SAU khi cắt, video giữ nguyên.
        var raw = VideoRaw.Of(id, VideoRaw.HexCu).Replace("\"data\":{", "\"data\":{\"account\":{\"userid\":1},", StringComparison.Ordinal);
        await Nap(c, Sp(id, raw));
        Assert.True(await DocHasVideo(id));
    }

    [PgFact]
    public async Task ByItems_TraHasVideo_DungTungSp()
    {
        var c = await _app.KhachCoTokenAsync();
        var co = IdMoi();
        var khong = IdMoi();
        await Nap(c, Sp(co, VideoRaw.Of(co, VideoRaw.HexCu)), Sp(khong, VideoRaw.Of(khong, null)));

        var res = await c.PostAsJsonAsync(HubRoutes.HarvestedProductsByItems, new HarvestedByItemsRequest([co, khong]));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = (await res.Content.ReadFromJsonAsync<HarvestedByItemsResponse>())!;

        Assert.Equal([co, khong], body.Items.Select(i => i.ItemId));
        Assert.Equal([true, false], body.Items.Select(i => i.HasVideo));
        // Tên trường trên dây (client cũ bỏ qua, client mới đọc): camelCase hasVideo, các trường cũ vẫn nguyên.
        using var doc = JsonDocument.Parse(await (await c.PostAsJsonAsync(HubRoutes.HarvestedProductsByItems,
            new HarvestedByItemsRequest([co]))).Content.ReadAsStringAsync());
        var it = doc.RootElement.GetProperty("items")[0];
        Assert.True(it.GetProperty("hasVideo").GetBoolean());
        Assert.Equal(co, it.GetProperty("itemId").GetInt64());
        Assert.Equal(JsonValueKind.Object, it.GetProperty("raw").ValueKind);
    }

    private static async Task<HarvestedRowsPage> Trang(HttpClient c, string url)
    {
        var res = await c.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<HarvestedRowsPage>())!;
    }

    private static string Url(string acct, string extra = "") =>
        $"{HubRoutes.HarvestedProductsRows}?account={Uri.EscapeDataString(acct)}&sheet=S1{extra}";

    [PgFact]
    public async Task Rows_TraHasVideo_VaLocTheoHasVideoCoPhanTrang()
    {
        var c = await _app.KhachCoTokenAsync();
        var acct = AcctMoi();
        // 6 SP xen kẽ: dòng lẻ có video, dòng chẵn không.
        var ids = Enumerable.Range(1, 6).Select(_ => IdMoi()).ToArray();
        await Nap(c, ids.Select((id, i) => Sp(id, VideoRaw.Of(id, i % 2 == 0 ? VideoRaw.ChiVideoIdDuongDan : null), acct, i + 1)).ToArray());

        var tatCa = await Trang(c, Url(acct));
        Assert.Equal([true, false, true, false, true, false], tatCa.Rows.Select(r => r.HasVideo));

        // Không tham số = không lọc (hành vi cũ giữ nguyên).
        Assert.Equal(6, tatCa.Rows.Count);

        // Lọc phía Hub, con trỏ + limit vẫn đúng: limit 2 trên 3 dòng có video → 2 trang (2 + 1), không trang rỗng.
        var t1 = await Trang(c, Url(acct, "&hasVideo=true&limit=2"));
        Assert.Equal([ids[0], ids[2]], t1.Rows.Select(r => r.ItemId));
        Assert.NotNull(t1.Next);
        var t2 = await Trang(c, Url(acct, $"&hasVideo=true&limit=2&afterRow={t1.Next!.AfterRow}&afterItemId={t1.Next.AfterItemId}"));
        Assert.Equal([ids[4]], t2.Rows.Select(r => r.ItemId));
        Assert.Null(t2.Next);
        Assert.All(t1.Rows.Concat(t2.Rows), r => Assert.True(r.HasVideo));

        var khong = await Trang(c, Url(acct, "&hasVideo=false"));
        Assert.Equal([ids[1], ids[3], ids[5]], khong.Rows.Select(r => r.ItemId));
        Assert.All(khong.Rows, r => Assert.False(r.HasVideo));
    }
}
