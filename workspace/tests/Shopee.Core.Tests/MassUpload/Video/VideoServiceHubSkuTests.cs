using System.Text.Json.Nodes;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>Gắn video: SKU trượt sổ đã xuất cục bộ thì tra Product Man trên Hub (mọi shop) — luật 1 / nhiều / không có, sổ luôn thắng, Hub lỗi, và đường lấy file cho SKU ra từ Hub.</summary>
public sealed class VideoServiceHubSkuTests : IDisposable
{
    private readonly VideoWorld _w = new();

    public void Dispose() => _w.Dispose();

    private static string Link(long itemId, long shop = 1234) => $"https://shopee.vn/product/{shop}/{itemId}";

    private static ProductSkuRow Row(string sku, string itemId = "", string link = "", string acct = "a1", int rowNo = 1) =>
        new(acct, "s", rowNo, sku, itemId, link);

    private (VideoService Svc, List<IReadOnlyList<string>> Asked) Svc(params ProductSkuRow[] rows)
    {
        var asked = new List<IReadOnlyList<string>>();
        var svc = _w.WithSkuLookup((skus, _) => { asked.Add(skus); return Task.FromResult<IReadOnlyList<ProductSkuRow>>(rows); });
        return (svc, asked);
    }

    private static Task<IReadOnlyList<VideoPlanRow>> Plan(VideoService svc, params string[] skus) =>
        svc.PlanAsync(VideoWorld.Shop, [.. skus.Select((s, i) => new VideoPlanInput(JsonValue.Create(1000 + i), s, "live"))], CancellationToken.None);

    [Fact]
    public async Task SoCoSku_Thang_KhongHoiHub()
    {
        await _w.Ledger("ABC", 5001);
        _w.AddVideo(5001);
        var (svc, asked) = Svc(Row("ABC", link: Link(9999)));
        var row = (await Plan(svc, "ABC"))[0];
        Assert.Equal((VideoPlanRow.Ready, 5001L), (row.Status, row.ItemIdGoc));
        Assert.Empty(asked);   // không SKU nào trượt sổ → không gọi Hub
    }

    [Fact]
    public async Task TruotSo_HubCo1Item_Ready()
    {
        _w.AddVideo(6001);
        var (svc, asked) = Svc(Row("ABC", link: Link(6001)));
        var row = (await Plan(svc, "abc "))[0];
        Assert.Equal((VideoPlanRow.Ready, 6001L), (row.Status, row.ItemIdGoc));
        Assert.Equal(["ABC"], Assert.Single(asked));
    }

    [Fact]
    public async Task HubGoiMotLan_ChiSkuTruotSo()
    {
        await _w.Ledger("A1", 5001);
        _w.AddVideo(5001);
        _w.AddVideo(6001);
        var (svc, asked) = Svc(Row("B2", link: Link(6001)));
        var rows = await Plan(svc, "A1", "B2", "C3");
        Assert.Equal(["B2", "C3"], Assert.Single(asked));
        Assert.Equal([VideoPlanRow.Ready, VideoPlanRow.Ready, VideoPlanRow.Skip], rows.Select(r => r.Status));
        Assert.Equal(VideoReasons.NotInLedger, rows[2].Reason);
    }

    [Fact]
    public async Task HubHaiItemKhacNhau_NhieuSpGoc()
    {
        _w.AddVideo(6001);
        _w.AddVideo(6002);
        var (svc, _) = Svc(Row("ABC", link: Link(6001)), Row("ABC", link: Link(6002), acct: "a2"));
        var row = (await Plan(svc, "ABC"))[0];
        Assert.Equal((VideoPlanRow.Skip, VideoReasons.MultipleSources, (long?)null), (row.Status, row.Reason, row.ItemIdGoc));
    }

    [Fact]
    public async Task HubNhieuShopCungItem_Ready()
    {
        _w.AddVideo(6001);
        // cùng SP gốc ở 3 shop: link khác shop id, một dòng chỉ có cột item_id
        var (svc, _) = Svc(Row("ABC", link: Link(6001, 1)), Row("ABC", link: Link(6001, 2), acct: "a2"), Row("ABC", itemId: "6001", acct: "a3"));
        var row = (await Plan(svc, "ABC"))[0];
        Assert.Equal((VideoPlanRow.Ready, 6001L), (row.Status, row.ItemIdGoc));
    }

    [Fact]
    public async Task HubKhongCoDong_NotInLedgerDaDoiLoiNhac()
    {
        var (svc, _) = Svc();
        var row = (await Plan(svc, "ABC"))[0];
        Assert.Equal(VideoReasons.NotInLedger, row.Reason);
        Assert.Contains("Hub", VideoReasons.NotInLedger);
        Assert.Contains("sổ", VideoReasons.NotInLedger);
    }

    [Fact]
    public async Task LinkUuTienHonCotItemId_VaDongKhongRaIdBiBo()
    {
        _w.AddVideo(6001);
        // link cho 6001, cột item_id nói 7777 → lấy 6001; dòng không link + item_id rác bị bỏ
        var (svc, _) = Svc(Row("ABC", itemId: "7777", link: Link(6001)), Row("ABC", itemId: "khong-phai-so", rowNo: 2));
        var row = (await Plan(svc, "ABC"))[0];
        Assert.Equal((VideoPlanRow.Ready, 6001L), (row.Status, row.ItemIdGoc));
    }

    [Fact]
    public async Task ChiCoDongKhongRaId_NhuKhongCo()
    {
        var (svc, _) = Svc(Row("ABC", itemId: "", link: "ghi chú"), Row("ABC", itemId: "0", rowNo: 2));
        Assert.Equal(VideoReasons.NotInLedger, (await Plan(svc, "ABC"))[0].Reason);
    }

    [Fact]
    public async Task HubLoi_ChiSkuTruotSoNhanHubUnreadable_SoVanDung()
    {
        await _w.Ledger("A1", 5001);
        _w.AddVideo(5001);
        var svc = _w.WithSkuLookup((_, _) => throw new HttpRequestException("503"));
        var rows = await Plan(svc, "A1", "B2");
        Assert.Equal((VideoPlanRow.Ready, 5001L), (rows[0].Status, rows[0].ItemIdGoc));
        Assert.Equal((VideoPlanRow.Skip, VideoReasons.HubUnreadable), (rows[1].Status, rows[1].Reason));
        Assert.Contains(_w.Logs, l => l.Contains("503"));
    }

    [Fact]
    public async Task HubTraQuaNganSach_HubFetching()
    {
        var svc = _w.WithSkuLookup(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return []; });
        svc.ArmBudgetForTest = (cts, _) => cts.Cancel();
        Assert.Equal(VideoReasons.HubFetching, (await Plan(svc, "ABC"))[0].Reason);
    }

    [Fact]
    public async Task KhongCoLookup_NhuTruoc()
    {
        Assert.Equal(VideoReasons.NotInLedger, (await _w.Plan("ABC"))[0].Reason);
    }

    [Fact]
    public async Task FileEndpoint_SkuRaTuHub_LayDuocFile()
    {
        var mp4 = _w.AddVideo(6001);
        var (svc, _) = Svc(Row("ABC", link: Link(6001)));
        var row = (await Plan(svc, "ABC"))[0];
        Assert.Equal(VideoPlanRow.Ready, row.Status);
        // /api/video/file chỉ nhận itemId (từ kế hoạch), không tra lại sổ → phục vụ được SP không có trong sổ.
        var file = await svc.PrepareFileAsync(VideoWorld.Shop, row.ItemIdGoc!.Value, CancellationToken.None);
        Assert.Null(file.Reason);
        Assert.NotNull(file.Content);
        Assert.True(file.Content!.Length > mp4.Length);
    }
}
