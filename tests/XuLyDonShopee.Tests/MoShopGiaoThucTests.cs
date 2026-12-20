using System.Text;
using System.Text.Json;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Tests;

/// <summary>
/// HỢP ĐỒNG pipe "Mở shop" v1 (plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md §3), phía app check đơn: tên pipe theo SID, đọc yêu cầu, ghi
/// progress/result, trần 8 KB — đối chiếu TỪNG TRƯỜNG với bộ JSON mẫu DÙNG CHUNG (<c>MauMoShop/mo-shop-v1.json</c>; phía Product Man giữ bản của họ và nghiệm
/// thu đối chiếu hai bản). Mẫu phủ MỌI trường và MỌI code của hợp đồng.
/// </summary>
public class MoShopGiaoThucTests
{
    private static JsonDocument DocMau()
    {
        var duong = Path.Combine(AppContext.BaseDirectory, "MauMoShop", "mo-shop-v1.json");
        return JsonDocument.Parse(File.ReadAllText(duong, Encoding.UTF8));
    }

    private static string Dong(JsonElement e) => e.GetRawText();

    // ───────────── tên pipe ─────────────

    [Fact]
    public void TenPipe_TheoSid_KhopMau_VaDinhDangDung()
    {
        using var mau = DocMau();
        var ds = mau.RootElement.GetProperty("pipeNames").EnumerateArray().ToList();
        Assert.True(ds.Count >= 2);
        foreach (var p in ds)
        {
            var sid = p.GetProperty("sid").GetString()!;
            Assert.Equal(p.GetProperty("pipe").GetString(), MoShopGiaoThuc.TenPipe(sid));
        }

        var ten = MoShopGiaoThuc.TenPipe("S-1-5-21-1-2-3-1001");
        Assert.Equal("ShopeeCheckDon.MoShop.v1.C169EBE52E9C0BA4", ten);
        Assert.Matches("^ShopeeCheckDon\\.MoShop\\.v1\\.[0-9A-F]{16}$", ten);   // HEX HOA, đúng 16 ký tự
        Assert.NotEqual(ten, MoShopGiaoThuc.TenPipe("S-1-5-21-1-2-3-1002"));      // SID khác → pipe khác (hai user cùng máy)
    }

    // ───────────── yêu cầu ─────────────

    [Fact]
    public void YeuCauMau_MoiDong_DocDuocDungTungTruong()
    {
        using var mau = DocMau();
        var yc = mau.RootElement.GetProperty("requests").EnumerateArray().Select(e => MoShopGiaoThuc.PhanTichYeuCau(Dong(e))).ToList();
        Assert.Equal(4, yc.Count);
        Assert.All(yc, r => { Assert.Null(r.Loi); Assert.NotNull(r.YeuCau); });

        Assert.Equal(new MoShopYeuCau("query", 123, "sub.a", "Shop A"), yc[0].YeuCau);
        Assert.Equal(new MoShopYeuCau("open", 987654321, null, null), yc[1].YeuCau);
        // trường lạ (truongLa, extra) bị BỎ QUA; tiếng Việt giữ nguyên
        Assert.Equal(new MoShopYeuCau("open", 1843718137, "piko.store1", "Cửa hàng Ánh Dương"), yc[2].YeuCau);
        // thiếu ordersUsername/ordersName = null
        Assert.Equal(new MoShopYeuCau("query", 5, null, null), yc[3].YeuCau);
    }

    [Fact]
    public void YeuCauHong_Mau_DeuBadRequest_KemLyDo()
    {
        using var mau = DocMau();
        var hong = mau.RootElement.GetProperty("badRequests").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.True(hong.Count >= 8);
        foreach (var dong in hong)
        {
            var (yc, loi) = MoShopGiaoThuc.PhanTichYeuCau(dong);
            Assert.Null(yc);
            Assert.False(string.IsNullOrWhiteSpace(loi), $"dòng hỏng '{dong}' phải kèm lý do");
        }
    }

    [Fact]
    public void YeuCau_VKhac1_LaBadRequest_KhongPhaiChapNhan()
    {
        var (yc, loi) = MoShopGiaoThuc.PhanTichYeuCau("{\"v\":2,\"op\":\"query\",\"sellerShopId\":1}");
        Assert.Null(yc);
        Assert.Contains("v=2", loi);
    }

    [Fact]
    public void YeuCau_QuaTran8KB_BiTuChoi()
    {
        var dai = "{\"v\":1,\"op\":\"query\",\"sellerShopId\":1,\"ordersName\":\"" + new string('a', MoShopGiaoThuc.TranDongByte) + "\"}";
        var (yc, loi) = MoShopGiaoThuc.PhanTichYeuCau(dai);
        Assert.Null(yc);
        Assert.Contains("8 KB", loi);
    }

    [Fact]
    public void DongYeuCau_QuayVong_GiuNguyenMoiTruong()
    {
        foreach (var goc in new[]
        {
            new MoShopYeuCau("query", 1, "u", "Tên có \"nháy\" và dấu"),
            new MoShopYeuCau("open", long.MaxValue, null, null),
        })
        {
            var (lai, loi) = MoShopGiaoThuc.PhanTichYeuCau(MoShopGiaoThuc.DongYeuCau(goc));
            Assert.Null(loi);
            Assert.Equal(goc, lai);
        }
    }

    // ───────────── trả lời ─────────────

    [Fact]
    public void KetQuaMau_PhuMoiCode_VaOkSuyRaTuCode()
    {
        using var mau = DocMau();
        var kq = mau.RootElement.GetProperty("results").EnumerateArray().Select(e => MoShopGiaoThuc.PhanTichDongTraLoi(Dong(e)).KetQua!).ToList();

        // đủ 14 code của hợp đồng, mỗi code đúng một lần
        Assert.Equal(MoShopMa.TatCa.OrderBy(x => x), kq.Select(k => k.Code).OrderBy(x => x));
        Assert.Equal(14, MoShopMa.TatCa.Count);

        // ok=true CHỈ với ok / opened-unverified / highlighted — cả trong mẫu lẫn trong luật dựng kết quả
        foreach (var k in kq)
        {
            var kyVong = k.Code is "ok" or "opened-unverified" or "highlighted";
            Assert.Equal(kyVong, k.Ok);
            Assert.Equal(kyVong, MoShopMa.LaThanhCong(k.Code));
            Assert.Equal(k.Ok, MoShopTraLoi.Tao(k.Code, "x").Ok);
        }

        // mọi giá trị của entry xuất hiện trong mẫu: truc-tiep · subacc · null
        Assert.Contains(kq, k => k.Entry == "truc-tiep");
        Assert.Contains(kq, k => k.Entry == "subacc");
        Assert.Contains(kq, k => k.Entry is null && k.Account is null);
        // và cả hai giá trị của hai cờ
        Assert.Contains(kq, k => k.StopsCheck); Assert.Contains(kq, k => !k.StopsCheck);
        Assert.Contains(kq, k => k.ClosesWindow); Assert.Contains(kq, k => !k.ClosesWindow);
        // Z3: windowOpen đủ ba giá trị true/false/null, và stopsCheck=true (check đơn CÒN dừng vì cửa sổ) kéo theo "không phải không còn cửa sổ"
        Assert.Contains(kq, k => k.WindowOpen == true); Assert.Contains(kq, k => k.WindowOpen == false); Assert.Contains(kq, k => k.WindowOpen is null);
        Assert.DoesNotContain(kq, k => k.StopsCheck && k.WindowOpen == false);
    }

    /// <summary>Z3 — `windowOpen` TUỲ CHỌN với người nhận: thiếu / null / không phải bool ⇒ null; trường lạ bỏ qua; v vẫn 1.</summary>
    [Theory]
    [InlineData("{\"v\":1,\"type\":\"result\",\"ok\":true,\"code\":\"ok\",\"message\":\"m\",\"windowOpen\":true}", true)]
    [InlineData("{\"v\":1,\"type\":\"result\",\"ok\":true,\"code\":\"ok\",\"message\":\"m\",\"windowOpen\":false}", false)]
    [InlineData("{\"v\":1,\"type\":\"result\",\"ok\":true,\"code\":\"ok\",\"message\":\"m\",\"windowOpen\":null}", null)]
    [InlineData("{\"v\":1,\"type\":\"result\",\"ok\":true,\"code\":\"ok\",\"message\":\"m\"}", null)]
    [InlineData("{\"v\":1,\"type\":\"result\",\"ok\":true,\"code\":\"ok\",\"message\":\"m\",\"windowOpen\":\"true\"}", null)]
    [InlineData("{\"v\":1,\"type\":\"result\",\"ok\":true,\"code\":\"ok\",\"message\":\"m\",\"windowOpen\":1,\"truongLa\":{\"x\":1}}", null)]
    public void Z3_PhanTichDongTraLoi_WindowOpenTuyChon(string dong, bool? kyVong)
    {
        var kq = MoShopGiaoThuc.PhanTichDongTraLoi(dong).KetQua!;
        Assert.Equal(kyVong, kq.WindowOpen);
        Assert.Equal("ok", kq.Code);
    }

    /// <summary>N5/N11 — <c>pendingRun</c> / <c>running</c> TUỲ CHỌN với người nhận: thiếu / null / sai kiểu ⇒ null; trường lạ bỏ qua.</summary>
    [Theory]
    [InlineData("{\"v\":1,\"type\":\"result\",\"code\":\"ok\",\"pendingRun\":\"21:30\",\"running\":true}", "21:30", true)]
    [InlineData("{\"v\":1,\"type\":\"result\",\"code\":\"ok\",\"pendingRun\":null,\"running\":false}", null, false)]
    [InlineData("{\"v\":1,\"type\":\"result\",\"code\":\"ok\"}", null, null)]
    [InlineData("{\"v\":1,\"type\":\"result\",\"code\":\"ok\",\"pendingRun\":5,\"running\":\"true\"}", null, null)]
    public void N5_PhanTichDongTraLoi_PendingRunVaRunningTuyChon(string dong, string? pending, bool? running)
    {
        var kq = MoShopGiaoThuc.PhanTichDongTraLoi(dong).KetQua!;
        Assert.Equal(pending, kq.PendingRun);
        Assert.Equal(running, kq.Running);
    }

    [Fact]
    public void N5_DongKetQua_LuonGhiPendingRunVaRunning_NullGhiLaNull()
    {
        using var a = JsonDocument.Parse(MoShopGiaoThuc.DongKetQua(MoShopTraLoi.Tao("ok", "m", pendingRun: "06:05", running: true)));
        Assert.Equal("06:05", a.RootElement.GetProperty("pendingRun").GetString());
        Assert.True(a.RootElement.GetProperty("running").GetBoolean());
        using var b = JsonDocument.Parse(MoShopGiaoThuc.DongKetQua(MoShopTraLoi.Tao("ok", "m")));
        Assert.Equal(JsonValueKind.Null, b.RootElement.GetProperty("pendingRun").ValueKind);
        Assert.Equal(JsonValueKind.Null, b.RootElement.GetProperty("running").ValueKind);
    }

    [Fact]
    public void Z3_DongKetQua_LuonGhiWindowOpen_NullGhiLaNull()
    {
        foreach (var (wo, raw) in new (bool?, string)[] { (true, "true"), (false, "false"), (null, "null") })
        {
            using var a = JsonDocument.Parse(MoShopGiaoThuc.DongKetQua(MoShopTraLoi.Tao("ok", "m", windowOpen: wo)));
            Assert.Equal(raw, a.RootElement.GetProperty("windowOpen").GetRawText());
        }
    }

    [Fact]
    public void DongKetQua_GhiRaDungTungTruongCuaMau_KhongThemKhongBot()
    {
        using var mau = DocMau();
        foreach (var e in mau.RootElement.GetProperty("results").EnumerateArray())
        {
            var doc = MoShopGiaoThuc.PhanTichDongTraLoi(Dong(e)).KetQua!;
            var ghi = MoShopGiaoThuc.DongKetQua(doc);

            using var a = JsonDocument.Parse(ghi);
            // CÙNG tập tên trường, CÙNG giá trị, CÙNG kiểu (null ghi là null chứ không bỏ trường)
            var truongMau = e.EnumerateObject().Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var truongGhi = a.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(truongMau, truongGhi);
            foreach (var p in e.EnumerateObject())
            {
                var q = a.RootElement.GetProperty(p.Name);
                Assert.Equal(p.Value.ValueKind, q.ValueKind);
                switch (p.Value.ValueKind)
                {
                    case JsonValueKind.String: Assert.Equal(p.Value.GetString(), q.GetString()); break;
                    case JsonValueKind.Number: Assert.Equal(p.Value.GetInt64(), q.GetInt64()); break;
                    default: Assert.Equal(p.Value.GetRawText(), q.GetRawText()); break;   // true / false / null
                }
            }
        }
    }

    [Fact]
    public void DongTienDo_Mau_QuayVongDung_VaKhongThoatUnicode()
    {
        using var mau = DocMau();
        foreach (var e in mau.RootElement.GetProperty("progress").EnumerateArray())
        {
            var (td, kq) = MoShopGiaoThuc.PhanTichDongTraLoi(Dong(e));
            Assert.Null(kq);
            Assert.False(string.IsNullOrEmpty(td));
            var ghi = MoShopGiaoThuc.DongTienDo(td!);
            using var a = JsonDocument.Parse(ghi);
            Assert.Equal(1, a.RootElement.GetProperty("v").GetInt32());
            Assert.Equal("progress", a.RootElement.GetProperty("type").GetString());
            Assert.Equal(td, a.RootElement.GetProperty("message").GetString());
            Assert.Equal(3, a.RootElement.EnumerateObject().Count());           // chỉ v · type · message
            Assert.DoesNotContain("\\u", ghi);                                    // tiếng Việt viết thẳng UTF-8
        }
    }

    [Fact]
    public void MoiDongTraLoi_KhongVuotTran8KB_KeCaMessageKhongLo()
    {
        var khongLo = new string('ệ', 20_000);
        var kq = MoShopGiaoThuc.DongKetQua(MoShopTraLoi.Tao(MoShopMa.Error, khongLo, "subacc", "a"));
        Assert.True(Encoding.UTF8.GetByteCount(kq) <= MoShopGiaoThuc.TranDongByte);
        var doc = MoShopGiaoThuc.PhanTichDongTraLoi(kq).KetQua!;
        Assert.Equal("error", doc.Code);     // vẫn là một dòng result hợp lệ, đủ trường
        Assert.Equal("subacc", doc.Entry);

        var td = MoShopGiaoThuc.DongTienDo(new string('x', 50_000));
        Assert.True(Encoding.UTF8.GetByteCount(td) <= MoShopGiaoThuc.TranDongByte);
        // ký tự phải thoát (nháy, xuống dòng) không làm dòng phình quá trần
        var thoat = MoShopGiaoThuc.DongTienDo(string.Concat(Enumerable.Repeat("\"\n\\", 5000)));
        Assert.True(Encoding.UTF8.GetByteCount(thoat) <= MoShopGiaoThuc.TranDongByte);
        Assert.DoesNotContain('\n', thoat);   // một dòng thật: xuống dòng trong message phải thoát thành \n
    }

    [Fact]
    public void HanClient_DungHopDong()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), MoShopGiaoThuc.HanNoi);
        Assert.Equal(TimeSpan.FromSeconds(10), MoShopGiaoThuc.HanQuery);
        Assert.Equal(TimeSpan.FromMinutes(20), MoShopGiaoThuc.HanOpen);
        Assert.Equal(TimeSpan.FromSeconds(5), MoShopGiaoThuc.HanDocYeuCau);
        Assert.Equal(8192, MoShopGiaoThuc.TranDongByte);
    }

    // ═════════════ X7 ═════════════

    [Fact]
    public void X7_LamSachUrl_BoQueryVaHash_MoiURLTrongCau()
    {
        Assert.Equal("https://banhang.shopee.vn/portal/shop", MoShopGiaoThuc.LamSachUrl("https://banhang.shopee.vn/portal/shop?SPC_CDS=abc123&token=xyz"));
        Assert.Equal("https://banhang.shopee.vn/a", MoShopGiaoThuc.LamSachUrl("https://banhang.shopee.vn/a#access_token=secret"));
        Assert.Equal("https://x.vn/p", MoShopGiaoThuc.LamSachUrl("https://x.vn/p?a=1#b"));
        // nhiều URL trong một câu (danh sách tab của câu lỗi extension) + chữ xung quanh giữ nguyên
        // Z4: URL cuối bị cắt TRỌN tới khoảng trắng kế — kể cả dấu `]` ngay sau query (bản X7 giữ lại `]`, và cũng để lọt mọi thứ nằm SAU dấu đóng ngoặc).
        Assert.Equal("SW thấy các tab: [https://a.vn/x | http://b.vn/y/z | https://c.vn/ hết",
            MoShopGiaoThuc.LamSachUrl("SW thấy các tab: [https://a.vn/x?k=1 | http://b.vn/y/z#h | https://c.vn/?q] hết"));
        Assert.Equal("không có url ở đây ? # vẫn nguyên", MoShopGiaoThuc.LamSachUrl("không có url ở đây ? # vẫn nguyên"));
        Assert.Equal(string.Empty, MoShopGiaoThuc.LamSachUrl(null));
    }

    /// <summary>
    /// <b>Z4</b> — cắt TRỌN tới hết chuỗi không-khoảng-trắng sau `?`/`#` của MỌI URL (scheme bất kỳ hoặc host trần có đường dẫn), kể cả khi sau đó có `)` `]` `}` `'` `|` rồi mới tới token;
    /// không cắt `?`/`#` trong câu thường.
    /// </summary>
    [Theory]
    // token nằm SAU một dấu đóng ngoặc/nháy/gạch đứng — bản X7 dừng URL ở các ký tự này nên phần sau lọt ra
    [InlineData("lỗi (https://a.vn/x?k=1)&token=SECRET xong", "lỗi (https://a.vn/x xong")]
    [InlineData("tab [https://a.vn/x?k=1]&token=SECRET xong", "tab [https://a.vn/x xong")]
    [InlineData("tab {https://a.vn/x?k=1}&token=SECRET xong", "tab {https://a.vn/x xong")]
    [InlineData("tab 'https://a.vn/x?k=1'&token=SECRET xong", "tab 'https://a.vn/x xong")]
    [InlineData("tab https://a.vn/x?k=1|token=SECRET|y xong", "tab https://a.vn/x xong")]
    [InlineData("tab https://a.vn/x#a)b]c}d'e|SECRET xong", "tab https://a.vn/x xong")]
    // scheme bất kỳ
    [InlineData("nối ws://127.0.0.1:47821/?token=SECRET xong", "nối ws://127.0.0.1:47821/ xong")]
    [InlineData("tab chrome-extension://abcdef/page.html#SECRET xong", "tab chrome-extension://abcdef/page.html xong")]
    [InlineData("tệp file:///C:/x/y.txt?k=SECRET xong", "tệp file:///C:/x/y.txt xong")]
    [InlineData("tab HTTPS://A.VN/X?K=SECRET xong", "tab HTTPS://A.VN/X xong")]
    // host trần có đường dẫn (không có scheme)
    [InlineData("tab banhang.shopee.vn/portal/shop?SPC_CDS=SECRET xong", "tab banhang.shopee.vn/portal/shop xong")]
    [InlineData("tab www.shopee.vn:8080/a/b#SECRET) xong", "tab www.shopee.vn:8080/a/b xong")]
    // KHÔNG đụng tới câu thường
    [InlineData("Bạn có chắc không? Mục #3 chưa xong", "Bạn có chắc không? Mục #3 chưa xong")]
    [InlineData("phiên bản 1.2.3/abc? giữ nguyên", "phiên bản 1.2.3/abc? giữ nguyên")]
    [InlineData("thư a@mail.com/x?y giữ nguyên", "thư a@mail.com/x?y giữ nguyên")]
    [InlineData("URL không query https://a.vn/x/y) xong", "URL không query https://a.vn/x/y) xong")]
    // N6: host KHÔNG có TLD, IP, có cổng, có hoặc không có đường dẫn
    [InlineData("nối localhost:47821/?t=SECRET xong", "nối localhost:47821/ xong")]
    [InlineData("nối localhost:47821?t=SECRET xong", "nối localhost:47821 xong")]
    [InlineData("nối localhost/a?t=SECRET xong", "nối localhost/a xong")]
    [InlineData("nối 127.0.0.1:80/a?token=SECRET xong", "nối 127.0.0.1:80/a xong")]
    [InlineData("nối 192.168.1.5#SECRET xong", "nối 192.168.1.5 xong")]
    [InlineData("nối 10.0.0.2:8080?token=SECRET)x xong", "nối 10.0.0.2:8080 xong")]
    [InlineData("tab banhang.shopee.vn?token=SECRET xong", "tab banhang.shopee.vn xong")]
    [InlineData("tab banhang.shopee.vn:443?token=SECRET xong", "tab banhang.shopee.vn:443 xong")]
    [InlineData("tab banhang.shopee.vn#SECRET xong", "tab banhang.shopee.vn xong")]
    [InlineData("nối app:8080/x?k=SECRET xong", "nối app:8080/x xong")]
    // N6: KHÔNG cắt câu thường
    [InlineData("được không? thử lại", "được không? thử lại")]
    [InlineData("shop A#1 chưa xong", "shop A#1 chưa xong")]
    [InlineData("lúc 12:30? hay 13:45#2", "lúc 12:30? hay 13:45#2")]
    [InlineData("localhostile? không phải", "localhostile? không phải")]
    [InlineData("phiên bản 1.2.3? mới", "phiên bản 1.2.3? mới")]
    public void Z4_LamSachUrl_CatTronToiKhoangTrang_KhongDungCauThuong(string vao, string ra)
    {
        var kq = MoShopGiaoThuc.LamSachUrl(vao);
        Assert.Equal(ra, kq);
        Assert.DoesNotContain("SECRET", kq);
    }

    [Fact]
    public void X7_MoiDongRaPipe_DaBoQueryVaHash_CaTienDoLanKetQua()
    {
        var td = MoShopGiaoThuc.DongTienDo("tab: https://banhang.shopee.vn/verify?SPC_EC=SECRET#frag");
        Assert.DoesNotContain("SECRET", td);
        Assert.DoesNotContain("frag", td);
        Assert.Contains("https://banhang.shopee.vn/verify", td);

        var kq = MoShopGiaoThuc.DongKetQua(MoShopTraLoi.Tao(MoShopMa.Error, "lỗi ở https://banhang.shopee.vn/x?cookie=SECRET2 rồi"));
        Assert.DoesNotContain("SECRET2", kq);
        Assert.Contains("https://banhang.shopee.vn/x rồi", kq);
    }

    [Fact]
    public void X7_PhanTichDongTraLoi_NhanThieuTruong_NhuClient()
    {
        // server bản khác bỏ bớt trường: không ném, lấy mặc định; ok thiếu → suy từ code
        var a = MoShopGiaoThuc.PhanTichDongTraLoi("{\"v\":1,\"type\":\"result\",\"code\":\"ok\"}").KetQua!;
        Assert.Equal(new MoShopTraLoi(true, "ok", string.Empty, null, null, false, false), a);
        var b = MoShopGiaoThuc.PhanTichDongTraLoi("{\"v\":1,\"type\":\"result\",\"code\":\"busy\",\"message\":\"m\"}").KetQua!;
        Assert.False(b.Ok);
        var c = MoShopGiaoThuc.PhanTichDongTraLoi("{\"type\":\"result\"}").KetQua!;   // thiếu cả code → error, không ok
        Assert.Equal("error", c.Code); Assert.False(c.Ok);
        var d = MoShopGiaoThuc.PhanTichDongTraLoi("{\"type\":\"result\",\"ok\":false,\"code\":\"ok\"}").KetQua!;   // ok khai tường minh thì giữ nguyên
        Assert.False(d.Ok);
        var e = MoShopGiaoThuc.PhanTichDongTraLoi("{\"type\":\"progress\"}");
        Assert.Equal(string.Empty, e.TienDo);
        Assert.Throws<FormatException>(() => MoShopGiaoThuc.PhanTichDongTraLoi("{\"type\":\"la\"}"));
        Assert.Throws<FormatException>(() => MoShopGiaoThuc.PhanTichDongTraLoi("{}"));
    }
}
