using ClosedXML.Excel;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.Scrape;
using static Shopee.Core.Tests.MassUpload.MassUploadTestData;

namespace Shopee.Core.Tests.MassUpload.Export;

/// <summary>GĐ8d: "dữ liệu đã sửa" nằm trong file Excel nguồn — tìm cột theo tiêu đề, đọc giá kiểu Việt Nam, luật giá theo phân loại, dòng
/// trùng SP, đọc cùng bản với link / SKU. Phần exporter chạy thật nằm ở <c>MassUploadExporterTests</c> (mục GĐ8d).</summary>
public sealed class ExportSourceEditsTests : IDisposable
{
    private readonly string _dir = NewTempDir();

    public void Dispose() => HarvestTestData.TryDelete(_dir);

    // ── Tìm cột theo tiêu đề ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TimCot_TheoTieuDe_KhongPhanBietHoaThuongDauKhoangTrang()
    {
        var cols = ExportEdits.Find([null, "link sp", "giá gốc", "giá bán (giá gốc +150k)", "SKU", "Tên sp", "TÊN  SP ĐÃ SỬA", "mô tả sản phẩm"], true);
        Assert.Equal("TÊN  SP ĐÃ SỬA", cols.Name);
        Assert.Equal("mô tả sản phẩm", cols.Description);
        Assert.Equal("giá bán (giá gốc +150k)", cols.Sell);
        Assert.Equal("giá gốc", cols.Original);

        var plain = ExportEdits.Find([null, "ten sp da sua", " Mo Ta San Pham ", "GiáBán", "Gia Goc"], true);   // không dấu, thiếu / thừa khoảng trắng
        Assert.Equal(("ten sp da sua", " Mo Ta San Pham ", "GiáBán", "Gia Goc"), (plain.Name, plain.Description, plain.Sell, plain.Original));
    }

    [Fact]
    public void TimCot_CotTenGocKhongPhaiTenDaSua_CotGiaBanKhongBiNhanLaGiaGoc_ThieuThiNull()
    {
        // "Tên sp" (tên gốc) không phải "Tên sp đã sửa"; "giá bán (giá gốc +150k)" chứa chữ "giá gốc" nhưng là cột giá bán.
        var cols = ExportEdits.Find([null, "Tên sp", "giá bán (giá gốc +150k)", "Mô tả"], true);
        Assert.Null(cols.Name);
        Assert.Null(cols.Description);
        Assert.Equal("giá bán (giá gốc +150k)", cols.Sell);
        Assert.Null(cols.Original);
        // Không có dòng tiêu đề (khoá = chữ cột): không cột nào.
        Assert.Equal(new ExportEditColumns(null, null, null, null), ExportEdits.Find([null, "A", "B", "C"], false));
    }

    [Theory]
    [InlineData("Tên sp đã sửa", "tên sp đã sửa", "Tên sp đã sửa")]                 // hai cột cùng tên
    [InlineData("Mô tả sản phẩm", "MÔ TẢ SẢN PHẨM", "Mô tả sản phẩm")]
    [InlineData("giá bán", "Giá bán (giá gốc +150k)", "giá bán…")]                    // hai cột cùng bắt đầu "giá bán"
    [InlineData("giá gốc", "Giá gốc (đã nhân)", "giá gốc…")]
    public void TimCot_HaiCotCungKhopMotLoai_Nem_NeuTenCacCot(string first, string second, string kind)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ExportEdits.Find([null, "link", first, "SKU", second], true, "Shop A"));

        Assert.Contains("Shop A", ex.Message);
        Assert.Contains($"\"{kind}\"", ex.Message);
        Assert.Contains($"\"{first}\"", ex.Message);
        Assert.Contains($"\"{second}\"", ex.Message);
    }

    [Fact]
    public async Task DocNguon_TatDocCotSua_BoQuaCotTrung_ChiLayLinkVaSku_ChiLuongXuatMoiDungLuot()
    {
        var path = WriteWorkbook(ws =>
        {
            ws.Cell(1, 8).Value = "Giá bán (giá gốc +150k)";           // cột "giá bán…" thứ hai (cột thứ nhất là cột 3)
            ws.Cell(2, 1).Value = "https://shopee.vn/a-i.1.100";
            ws.Cell(2, 4).Value = "B00100";
            ws.Cell(2, 8).Value = 111000;
        });

        var s = await ExportSourceReader.ReadAsync(path, "Shop A", 0, 0, CancellationToken.None, readEdits: false);

        Assert.Equal([(100L, "B00100")], s.Items.Select(i => (i.ItemId, i.Sku)));
        Assert.Null(s.Edit);
        Assert.Null(s.Items[0].Edit);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ExportSourceReader.ReadAsync(path, "Shop A", 0, 0, CancellationToken.None));   // mặc định vẫn dừng
    }

    [Fact]
    public async Task DocNguon_HaiCotTenSpDaSua_DungLuot_NeuTenCacCot_KhongChonCotTrai()
    {
        // Hai cột GIỐNG HỆT tiêu đề: Layout của Harvest đổi cột sau thành chữ cột, nên phải đọc tiêu đề thô mới thấy.
        var path = WriteWorkbook(ws =>
        {
            ws.Cell(1, 8).Value = "Tên sp đã sửa";
            ws.Cell(2, 1).Value = "https://shopee.vn/a-i.1.100";
            ws.Cell(2, 4).Value = "B00100";
            ws.Cell(2, 6).Value = "Tên ở cột F";
            ws.Cell(2, 8).Value = "Tên ở cột H";
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ExportSourceReader.ReadAsync(path, "Shop A", 0, 0, CancellationToken.None));

        Assert.Contains("\"Tên sp đã sửa\": \"Tên sp đã sửa\", \"Tên sp đã sửa\"", ex.Message);
        Assert.Contains("Shop A", ex.Message);
    }

    // ── Giá kiểu Việt Nam ──────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("200000", 200000L)]
    [InlineData("  200000 ", 200000L)]
    [InlineData("200.000", 200000L)]
    [InlineData("200,000", 200000L)]
    [InlineData("1.200.000", 1200000L)]
    [InlineData("1,200,000", 1200000L)]
    [InlineData("200.000đ", 200000L)]
    [InlineData("200.000 đ", 200000L)]
    [InlineData("200.000 Đ", 200000L)]
    [InlineData("200.000₫", 200000L)]
    [InlineData("200.000 VND", 200000L)]
    [InlineData("200000vnđ", 200000L)]
    [InlineData("200000 đồng", 200000L)]
    [InlineData("200k", 200000L)]
    [InlineData("200K", 200000L)]
    [InlineData("200 k", 200000L)]
    [InlineData("1.5k", 1500L)]
    [InlineData("1,25k", 1250L)]
    [InlineData("199kđ", 199000L)]
    [InlineData("1.000", 1000L)]
    public void DocGia_CacDangHopLe(string text, long expected) => Assert.Equal(expected, ExportEdits.ParsePrice(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("liên hệ")]
    [InlineData("đ")]
    [InlineData("k")]
    [InlineData("200.00")]          // nhóm lẻ: không phải dấu nghìn
    [InlineData("1.5")]
    [InlineData("0.125")]
    [InlineData("200.000,00")]       // lẫn hai loại dấu
    [InlineData("1.234,567")]
    [InlineData("200.00.000")]
    [InlineData("1,2.000")]
    [InlineData("200 000")]          // khoảng trắng giữa số: không đoán
    [InlineData("-200000")]
    [InlineData("0")]
    [InlineData("0k")]
    [InlineData("000.000")]
    [InlineData("200.000k")]         // nghìn × nghìn: mơ hồ
    [InlineData("1.500k")]
    [InlineData("12k5")]
    [InlineData("99999999999999999999")]
    [InlineData("200000đ đ")]
    [InlineData("$200")]
    public void DocGia_KhongChacChan_LaSai_KhongDoan(string? text) => Assert.Null(ExportEdits.ParsePrice(text));

    // ── Dòng sửa ───────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly ExportEditColumns AllCols = new("Tên sp đã sửa", "Mô tả sản phẩm", "giá bán", "giá gốc");

    private static ExportRowEdit Row(string? name = null, string? desc = null, string? sell = null, string? orig = null, ExportEditColumns? cols = null)
    {
        var v = new Dictionary<string, string>();
        if (name is not null) v["Tên sp đã sửa"] = name;
        if (desc is not null) v["Mô tả sản phẩm"] = desc;
        if (sell is not null) v["giá bán"] = sell;
        if (orig is not null) v["giá gốc"] = orig;
        return ExportEdits.BuildRowEdit(v, cols ?? AllCols);
    }

    [Fact]
    public void DongSua_OTenMoTaRong_LaNull_DungDuLieuCao()
    {
        var e = Row(name: "  ", desc: "", sell: "300.000", orig: "150.000");
        Assert.Null(e.Name);
        Assert.Null(e.Description);
        Assert.Equal(new ExportRowPrice(300_000, 150_000), e.Price);
        Assert.Null(e.PriceProblem);
        var full = Row(name: "Tên mới của sản phẩm", desc: "Mô tả mới");
        Assert.Equal(("Tên mới của sản phẩm", "Mô tả mới"), (full.Name, full.Description));
    }

    [Fact]
    public void DongSua_Gia_ChiGiaBan_HoacCaHai_HoacRongHoacSai()
    {
        Assert.Equal(new ExportRowPrice(250_000, 100_000), Row(sell: "250.000", orig: "100k").Price);
        Assert.Equal(new ExportRowPrice(100_000, 100_000), Row(sell: "100k", orig: "100.000").Price);      // chênh 0 hợp lệ
        // Chỉ khi sheet KHÔNG có cột giá gốc: mọi phân loại lấy giá bán.
        var noOrigCol = ExportEdits.BuildRowEdit(new Dictionary<string, string> { ["giá bán"] = "250.000" }, AllCols with { Original = null });
        Assert.Equal(new ExportRowPrice(250_000, null), noOrigCol.Price);
        // Sheet CÓ cột giá gốc mà ô giá gốc rỗng (giá bán có): sai, không san phẳng.
        var emptyOrig = Row(sell: "250k", orig: "");
        Assert.Null(emptyOrig.Price);
        Assert.Contains("giá gốc", emptyOrig.PriceProblem);
        // Chênh âm (giá bán < giá gốc): sai.
        var negative = Row(sell: "100k", orig: "140k");
        Assert.Null(negative.Price);
        Assert.Contains("giá bán 100000 < giá gốc 140000", negative.PriceProblem);
        // Giá bán / giá gốc < 1.000 (kể cả số Excel 0,5 → "1", 15% → "0"): sai.
        foreach (var small in new[] { "999", "1", "0", "0.5", "15%" })
        {
            var s = Row(sell: small, orig: "100k");
            Assert.Null(s.Price);
            Assert.NotNull(s.PriceProblem);
        }
        var smallOrig = Row(sell: "250k", orig: "999");
        Assert.Null(smallOrig.Price);
        Assert.Contains("giá gốc \"999\"", smallOrig.PriceProblem);
        Assert.Equal(new ExportRowPrice(1_000, 1_000), Row(sell: "1000", orig: "1000").Price);               // đúng sàn: dùng được

        var emptySell = Row(sell: "", orig: "100.000");
        Assert.Null(emptySell.Price);
        Assert.Null(emptySell.PriceProblem);                        // ô giá bán rỗng = không sửa giá, không phải lỗi
        var badSell = Row(sell: "liên hệ", orig: "100.000");
        Assert.Null(badSell.Price);
        Assert.Contains("\"liên hệ\"", badSell.PriceProblem);
        var badOrig = Row(sell: "250.000", orig: "1.5");           // giá gốc có chữ nhưng không chắc chắn → không đoán, không dùng giá bán trần
        Assert.Null(badOrig.Price);
        Assert.Contains("giá gốc \"1.5\"", badOrig.PriceProblem);
    }

    [Fact]
    public void DongSua_KhongCoCotGia_KhongCoGiaVaKhongCanhBaoTheoDong()
    {
        var e = ExportEdits.BuildRowEdit(new Dictionary<string, string> { ["Tên sp đã sửa"] = "Tên mới của sản phẩm", ["giá bán"] = "999" },
            AllCols with { Sell = null, Original = null });
        Assert.Equal("Tên mới của sản phẩm", e.Name);
        Assert.Null(e.Price);
        Assert.Null(e.PriceProblem);
    }

    // ── Áp vào listing ─────────────────────────────────────────────────────────────────────────────────────────────

    private static List<long> Prices(ShopeeListing l) => l.Models.Select(m => m.Price).ToList();

    [Fact]
    public void ApDung_CoCaGiaBanVaGiaGoc_CongChenhVaoTungPhanLoai_GiuChenhLechGiuaCacPhanLoai()
    {
        var listing = OneTier([100_000, 120_000, 180_000]);
        var warnings = new List<string>();

        var l = ExportEdits.Apply(listing, Row(sell: "350.000", orig: "200.000"), MassUploadLimits.Default, warnings, out var use);

        Assert.Equal([250_000L, 270_000, 330_000], Prices(l));       // chênh +150k
        Assert.Equal(new ExportEditUse(false, false, true), use);
        Assert.Empty(warnings);
        Assert.Equal(listing.Title, l.Title);                         // tên / mô tả không đổi khi ô rỗng
        Assert.Equal(listing.Description, l.Description);
    }

    private static ExportEditColumns NoOrigCols => AllCols with { Original = null };

    [Fact]
    public void ApDung_SheetKhongCoCotGiaGoc_MoiPhanLoaiBangGiaBan_HaiNhomCungChenh()
    {
        var listing = OneTier([100_000, 120_000, 180_000]);
        Assert.Equal([299_000L, 299_000, 299_000],
            Prices(ExportEdits.Apply(listing, Row(sell: "299.000", cols: NoOrigCols), MassUploadLimits.Default, [], out _)));
        // Hai nhóm: cũng cộng chênh vào từng model.
        var two = TwoTiers(2, 2);
        Assert.All(ExportEdits.Apply(two, Row(sell: "180k", orig: "100k"), MassUploadLimits.Default, [], out _).Models, m => Assert.Equal(180_000, m.Price));
    }

    [Fact]
    public void ApDung_ModelRaDuoiSan_KhongDungGiaExcelChoCaSp_DungGiaCaoVaCanhBao()
    {
        // Chênh ≥ 0 nên chỉ ra dưới sàn khi giá cào đã < 1.000: model cào 500 + chênh 0 = 500 → cả SP dùng giá cào.
        var listing = OneTier([500, 100_000, 120_000]);
        var warnings = new List<string>();

        var l = ExportEdits.Apply(listing, Row(sell: "200k", orig: "200k"), MassUploadLimits.Default, warnings, out var use);

        Assert.Equal([500L, 100_000, 120_000], Prices(l));            // giá cào nguyên vẹn
        Assert.False(use.Price);
        var w = Assert.Single(warnings);
        Assert.Contains("1/3 model ra dưới 1000", w);
        Assert.Contains("dùng giá cào", w);
        // Cùng SP, không có model dưới sàn (chênh +150k kéo 500 lên 150.500) → dùng giá Excel.
        var ok = ExportEdits.Apply(listing, Row(sell: "350k", orig: "200k"), MassUploadLimits.Default, [], out var okUse);
        Assert.Equal([150_500L, 250_000, 270_000], Prices(ok));
        Assert.True(okUse.Price);
    }

    [Fact]
    public void ApDung_GiaTren120Trieu_KepVeTran_CoCanhBao_VaGiaVuaDungTranKhongCanhBao()
    {
        var warnings = new List<string>();
        var high = ExportEdits.Apply(OneTier([100_000, 119_000_000]), Row(sell: "300.000.000", orig: "100.000"), MassUploadLimits.Default, warnings, out var use);

        Assert.Equal([120_000_000L, 120_000_000], Prices(high));
        Assert.True(use.Price);
        Assert.Contains("2/2 model vượt 120000000", Assert.Single(warnings));

        warnings.Clear();
        var exact = ExportEdits.Apply(OneTier([100_000]), Row(sell: "120.000.000", orig: "100k", cols: AllCols), MassUploadLimits.Default, warnings, out _);
        Assert.Equal([120_000_000L], Prices(exact));
        Assert.Empty(warnings);
    }

    [Fact]
    public void ApDung_ModelGiaCaoKhongDuong_GiuNguyen_KhongHoiSinh_VaKhongTinhLaGiaExcelNeuKhongCoModelNao()
    {
        var listing = OneTier([0, 100_000, 120_000]);

        var l = ExportEdits.Apply(listing, Row(sell: "350.000", orig: "200.000"), MassUploadLimits.Default, [], out var use);

        Assert.Equal([0L, 250_000, 270_000], Prices(l));             // model giá 0 không được cộng chênh
        Assert.True(use.Price);
        // Gán thẳng giá bán (không có cột giá gốc): model giá 0 cũng không được gán.
        var flat = ExportEdits.Apply(listing, Row(sell: "299k", cols: NoOrigCols), MassUploadLimits.Default, [], out _);
        Assert.Equal([0L, 299_000, 299_000], Prices(flat));
        // Không model nào có giá cào > 0: không có gì để áp.
        var none = ExportEdits.Apply(OneTier([0]), Row(sell: "299k", cols: NoOrigCols), MassUploadLimits.Default, [], out var noneUse);
        Assert.Equal([0L], Prices(none));
        Assert.False(noneUse.Price);
    }

    [Fact]
    public void ApDung_TenMoTaChiCoKyTuKhongHopLe_QuayVeChuCao_CanhBaoTheoSp()
    {
        var listing = OneTier([100_000], title: "Tên gốc của sản phẩm", description: LongText(200));
        var warnings = new List<string>();

        var l = ExportEdits.Apply(listing, Row(name: "\u0001\u0002", desc: "\u0003"), MassUploadLimits.Default, warnings, out var use);

        Assert.Equal((listing.Title, listing.Description), (l.Title, l.Description));
        Assert.Equal(default, use);
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("\"Tên sp đã sửa\"") && w.Contains("dùng tên cào"));
        Assert.Contains(warnings, w => w.Contains("\"Mô tả sản phẩm\"") && w.Contains("dùng mô tả cào"));
        // Ô chỉ có khoảng trắng = ô rỗng: không cảnh báo.
        var empty = new List<string>();
        ExportEdits.Apply(listing, Row(name: "   ", desc: " "), MassUploadLimits.Default, empty, out _);
        Assert.Empty(empty);
    }

    [Fact]
    public void ApDung_GiaBanRong_GiuGiaCao_KhongCanhBao_GiaBanSai_GiuGiaCaoVaCanhBao()
    {
        var listing = OneTier([100_000, 120_000]);
        var warnings = new List<string>();

        var l = ExportEdits.Apply(listing, Row(sell: "", orig: "100.000"), MassUploadLimits.Default, warnings, out var use);

        Assert.Equal([100_000L, 120_000], Prices(l));
        Assert.False(use.Price);
        Assert.Empty(warnings);

        var bad = ExportEdits.Apply(listing, Row(sell: "liên hệ", orig: "100.000"), MassUploadLimits.Default, warnings, out var badUse);
        Assert.Equal([100_000L, 120_000], Prices(bad));
        Assert.False(badUse.Price);
        Assert.Contains("\"liên hệ\"", Assert.Single(warnings));
    }

    [Fact]
    public void ApDung_TenMoTa_ThayTheKhiCoChu_ONhieuDieuKhienHoacTrangThiGiuCao()
    {
        var listing = OneTier([100_000], title: "Tên gốc của sản phẩm", description: LongText(200));

        var l = ExportEdits.Apply(listing, Row(name: "Tên đã sửa của sản phẩm", desc: "Mô tả đã sửa"), MassUploadLimits.Default, [], out var use);
        Assert.Equal(("Tên đã sửa của sản phẩm", "Mô tả đã sửa"), (l.Title, l.Description));
        Assert.Equal(new ExportEditUse(true, true, false), use);

        // Ô chỉ có ký tự điều khiển: sau khi làm sạch là rỗng → dùng cào.
        var blank = ExportEdits.Apply(listing, Row(name: "\u0001\u0002", desc: " \u0003 "), MassUploadLimits.Default, [], out var none);
        Assert.Equal((listing.Title, listing.Description), (blank.Title, blank.Description));
        Assert.Equal(default, none);
    }

    [Fact]
    public void Map_SauKhiAp_TenMoTaDiQuaLuatLamSachVaCatCuaMapper()
    {
        var listing = OneTier([100_000], title: "Tên gốc của sản phẩm", description: LongText(200));
        var tooLong = string.Join(" ", Enumerable.Repeat("Áo thun", 40));       // 319 ký tự > 120
        var shortDesc = LongText(59);   // 60 ký tự < 100: ghép thêm tên SỬA như cũ
        var edit = Row(name: "  Áo\u0001 thun   nam\r\ncotton form rộng thoáng mát cao cấp  ", desc: shortDesc);

        var applied = ExportEdits.Apply(listing, edit, MassUploadLimits.Default, [], out _);
        var p = MapOk(applied, AdvancedSchema);

        Assert.Equal("Áo thun nam cotton form rộng thoáng mát cao cấp", p.Rows[0][MassUploadMapper.ColName].Text);                    // làm sạch + gộp khoảng trắng
        Assert.Contains($"mô tả {shortDesc.Length} ký tự → thêm tên + thuộc tính", p.Warnings.Single(w => w.StartsWith("mô tả", StringComparison.Ordinal)));
        Assert.StartsWith(shortDesc + "\nÁo thun nam cotton form rộng", p.Rows[0][MassUploadMapper.ColDescription].Text);   // mô tả ngắn ghép thêm tên SỬA như cũ

        var cut = MapOk(ExportEdits.Apply(listing, Row(name: tooLong), MassUploadLimits.Default, [], out _), AdvancedSchema);
        Assert.True(cut.Rows[0][MassUploadMapper.ColName].Text.Length <= 120);
        Assert.Contains(cut.Warnings, w => w.StartsWith($"tên dài {tooLong.Length}", StringComparison.Ordinal));

        var longDesc = MapOk(ExportEdits.Apply(listing, Row(desc: LongText(3500)), MassUploadLimits.Default, [], out _), AdvancedSchema);
        Assert.True(longDesc.Rows[0][MassUploadMapper.ColDescription].Text.Length <= 3000);
        Assert.Contains(longDesc.Warnings, w => w.StartsWith("mô tả 3", StringComparison.Ordinal));

        // Tên sửa quá ngắn: vẫn qua luật hiện có → SP bị bỏ (không im lặng quay về tên cào).
        var skip = MassUploadMapper.Map(ExportEdits.Apply(listing, Row(name: "Áo"), MassUploadLimits.Default, [], out _), Defaults, AdvancedSchema, Resolve);
        Assert.Contains("tên SP dưới 10 ký tự", Assert.IsType<MassUploadSkip>(skip).Reason);
    }

    // ── Đọc nguồn: FromRange / ReadAsync ───────────────────────────────────────────────────────────────────────────

    private static HarvestWorkbookRange Range(params (int Row, string Link, string Sku, string? Name, string? Sell, string? Orig)[] rows) => new(1, rows.Length,
        new ScrapeLinkResult(rows.Select((r, i) => new ScrapeLinkItem(i + 1, r.Link, new Dictionary<string, string>
        {
            ["SKU"] = r.Sku, ["Tên sp đã sửa"] = r.Name ?? "", ["giá bán"] = r.Sell ?? "", ["giá gốc"] = r.Orig ?? "",
        })).ToList(), rows.Length, 0, 0), null, 2, rows.Select(r => r.Row).ToList());

    [Fact]
    public void FromRange_SpTrungDong_DungDuLieuSuaCuaDongDau_MoiSpMotDongSua()
    {
        var s = ExportSourceReader.FromRange(Range(
            (2, "https://shopee.vn/a-i.1.100", "B1", "Tên của dòng đầu SP một", "300.000", "150.000"),
            (3, "https://shopee.vn/b-i.1.200", "B2", null, "250k", null),
            (4, "https://shopee.vn/product/1/100", "B1", "Tên của dòng sau (bị bỏ)", "999.000", "1.000")), "SKU", AllCols, hasHeaderRow: true, allowDuplicateLinks: false);

        Assert.Equal([2, 3], s.Items.Select(i => i.ExcelRow));
        Assert.Equal(1, s.DuplicateRows);
        Assert.Equal(("Tên của dòng đầu SP một", new ExportRowPrice(300_000, 150_000)), (s.Items[0].Edit!.Name, s.Items[0].Edit!.Price));
        Assert.Null(s.Items[1].Edit!.Price);                                       // sheet có cột giá gốc, ô giá gốc rỗng → sai
        Assert.Contains("giá gốc", s.Items[1].Edit!.PriceProblem);
        Assert.Equal(new ExportEditSheet(true, true, true, true, true), s.Edit);
    }

    [Fact]
    public void FromRange_KhongTruyenCotSua_KhongCoDuLieuSua()
    {
        var s = ExportSourceReader.FromRange(Range((2, "https://shopee.vn/a-i.1.100", "B1", "Tên", "300.000", "150.000")), "SKU");

        Assert.Null(s.Items[0].Edit);
        Assert.Null(s.Edit);
    }

    /// <summary>Sheet "Shop A" như file nguồn thật: link | giá gốc | giá bán (giá gốc +150k) | SKU | Tên sp | Tên sp đã sửa | Mô tả sản phẩm.</summary>
    private string WriteWorkbook(Action<IXLWorksheet> fill, string sheet = "Shop A", bool withEditCols = true)
    {
        var path = Path.Combine(_dir, "nguon-" + Guid.NewGuid().ToString("N") + ".xlsx");
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(sheet);
        var headers = withEditCols
            ? new[] { "link sp", "giá gốc", "giá bán (giá gốc +150k)", "SKU", "Tên sp", "Tên sp đã sửa", "Mô tả sản phẩm" }
            : new[] { "link sp", "SKU", "Tên sp" };
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        fill(ws);
        wb.SaveAs(path);
        return path;
    }

    [Fact]
    public async Task DocNguon_ChayThat_DocDungDongCuaSp_SoExcelChuVaCongThuc()
    {
        var path = WriteWorkbook(ws =>
        {
            // Dòng 2: số Excel (giá gốc, giá bán là công thức = gốc + 150000).
            ws.Cell(2, 1).Value = "https://shopee.vn/a-i.1.100";
            ws.Cell(2, 2).Value = 200000;
            ws.Cell(2, 3).FormulaA1 = "B2+150000";
            ws.Cell(2, 4).Value = "B00100";
            ws.Cell(2, 6).Value = "Tên đã sửa SP một";
            ws.Cell(2, 7).Value = "Mô tả đã sửa SP một";
            // Dòng 3: giá là chữ kiểu Việt; tên rỗng.
            ws.Cell(3, 1).Value = "https://shopee.vn/b-i.1.200";
            ws.Cell(3, 2).Value = "1.000";
            ws.Cell(3, 3).Value = "1.500";                       // chữ "1.500" = một nghìn năm trăm (giá gốc "1.000" = một nghìn)
            ws.Cell(3, 4).Value = "B00200";
            // Dòng 4: giá bán sai; giá gốc đúng.
            ws.Cell(4, 1).Value = "https://shopee.vn/c-i.1.300";
            ws.Cell(4, 2).Value = "100k";
            ws.Cell(4, 3).Value = "liên hệ";
            ws.Cell(4, 4).Value = "B00300";
            // Dòng 5: SP trùng dòng 2 (khác dữ liệu sửa) → dòng 2 thắng.
            ws.Cell(5, 1).Value = "https://shopee.vn/product/1/100";
            ws.Cell(5, 3).Value = 999999;
            ws.Cell(5, 4).Value = "B00100";
            ws.Cell(5, 6).Value = "Tên của dòng trùng";
            // Dòng 6: giá bán là công thức ra số (không có giá gốc kiểu chữ).
            ws.Cell(6, 1).Value = "https://shopee.vn/d-i.1.400";
            ws.Cell(6, 2).Value = 100000;
            ws.Cell(6, 3).FormulaA1 = "B6*1.5";
            ws.Cell(6, 4).Value = "B00400";
            // Dòng 7: số Excel có phần lẻ — là SỐ (làm tròn tới đồng), không đọc như chữ "2500.4" mơ hồ.
            ws.Cell(7, 1).Value = "https://shopee.vn/e-i.1.500";
            ws.Cell(7, 2).Value = 2000;
            ws.Cell(7, 3).Value = 2500.4;
            ws.Cell(7, 4).Value = "B00500";
            // Dòng 8: 2500.6 → làm tròn (không cắt) thành 2501. Dòng 9: sheet có cột giá gốc mà ô giá gốc rỗng → sai.
            ws.Cell(8, 1).Value = "https://shopee.vn/f-i.1.600";
            ws.Cell(8, 2).Value = 2000;
            ws.Cell(8, 3).Value = 2500.6;
            ws.Cell(8, 4).Value = "B00600";
            ws.Cell(9, 1).Value = "https://shopee.vn/g-i.1.700";
            ws.Cell(9, 3).Value = 300000;
            ws.Cell(9, 4).Value = "B00700";
        });

        var s = await ExportSourceReader.ReadAsync(path, "Shop A", 0, 0, CancellationToken.None, allowDuplicateLinks: false);

        Assert.Equal([2, 3, 4, 6, 7, 8, 9], s.Items.Select(i => i.ExcelRow));
        Assert.Equal(1, s.DuplicateRows);
        Assert.Equal(new ExportEditSheet(true, true, true, true, true), s.Edit);
        var e = s.Items.ToDictionary(i => i.ExcelRow, i => i.Edit!);
        Assert.Equal(("Tên đã sửa SP một", "Mô tả đã sửa SP một", new ExportRowPrice(350_000, 200_000)), (e[2].Name, e[2].Description, e[2].Price));
        Assert.Equal((null, null, new ExportRowPrice(1_500, 1_000)), (e[3].Name, e[3].Description, e[3].Price));
        Assert.Null(e[4].Price);
        Assert.Contains("\"liên hệ\"", e[4].PriceProblem);
        Assert.Equal(new ExportRowPrice(150_000, 100_000), e[6].Price);
        Assert.Equal(new ExportRowPrice(2_500, 2_000), e[7].Price);              // 2500.4 → 2500
        Assert.Equal(new ExportRowPrice(2_501, 2_000), e[8].Price);              // 2500.6 → 2501 (làm tròn, không cắt phần lẻ)
        Assert.Null(e[9].Price);
        Assert.Contains("giá gốc", e[9].PriceProblem);                            // sheet có cột giá gốc, ô rỗng → sai, không san phẳng

        // Dải dòng: chỉ dòng 3–4 → dữ liệu sửa vẫn đúng dòng của SP.
        var part = await ExportSourceReader.ReadAsync(path, "Shop A", 3, 4, CancellationToken.None);
        Assert.Equal([3, 4], part.Items.Select(i => i.ExcelRow));
        Assert.Equal(new ExportRowPrice(1_500, 1_000), part.Items[0].Edit!.Price);
    }

    [Fact]
    public async Task DocNguon_DongTrongDauSheet_VaDongBiBoQua_VanDungDong()
    {
        // Excel lược dòng trống: dòng nén lệch số dòng Excel — dữ liệu sửa phải theo số dòng Excel thật.
        var path = WriteWorkbook(ws =>
        {
            ws.Cell(3, 1).Value = "https://shopee.vn/a-i.1.100";      // dòng 2 trống
            ws.Cell(3, 2).Value = 100000;
            ws.Cell(3, 3).Value = 111000;
            ws.Cell(3, 4).Value = "B00100";
            ws.Cell(3, 6).Value = "Tên sửa ở dòng ba của sheet";
            ws.Cell(7, 1).Value = "https://shopee.vn/b-i.1.200";      // dòng 4–6 trống
            ws.Cell(7, 2).Value = 200000;
            ws.Cell(7, 3).Value = 222000;
            ws.Cell(7, 4).Value = "B00200";
            ws.Cell(7, 6).Value = "Tên sửa ở dòng bảy của sheet";
        });

        var s = await ExportSourceReader.ReadAsync(path, "Shop A", 0, 0, CancellationToken.None, allowDuplicateLinks: false);

        Assert.Equal([(3, 111_000L, "Tên sửa ở dòng ba của sheet"), (7, 222_000L, "Tên sửa ở dòng bảy của sheet")],
            s.Items.Select(i => (i.ExcelRow, i.Edit!.Price!.Sell, i.Edit.Name!)));
    }

    [Fact]
    public async Task DocNguon_SheetThieuCotSua_BaoThieu_VaSheetKhongCoTieuDe()
    {
        var path = WriteWorkbook(ws =>
        {
            ws.Cell(2, 1).Value = "https://shopee.vn/a-i.1.100";
            ws.Cell(2, 2).Value = "B00100";
            ws.Cell(2, 3).Value = "Tên gốc";
        }, withEditCols: false);

        var s = await ExportSourceReader.ReadAsync(path, "Shop A", 0, 0, CancellationToken.None, allowDuplicateLinks: false);

        Assert.Equal(new ExportEditSheet(true, false, false, false, false), s.Edit);
        var edit = Assert.Single(s.Items).Edit!;
        Assert.Equal(new ExportRowEdit(null, null, null, null), edit);
        var notice = Assert.Single(MassUploadExporter.EditSheetNotices(s.Edit!, "Shop A"));
        Assert.Contains("\"Tên sp đã sửa\" (tên), \"Mô tả sản phẩm\" (mô tả), \"giá bán…\" (giá)", notice);
        Assert.Contains("dùng dữ liệu cào", notice);

        // Sheet không tiêu đề (link ngay dòng 1, SKU cột D).
        var bare = Path.Combine(_dir, "khong-tieu-de.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("B");
            ws.Cell(1, 1).Value = "https://shopee.vn/a-i.1.100";
            ws.Cell(1, 4).Value = "B00100";
            wb.SaveAs(bare);
        }
        var b = await ExportSourceReader.ReadAsync(bare, "B", 0, 0, CancellationToken.None);
        Assert.Equal(new ExportEditSheet(false, false, false, false, false), b.Edit);
        Assert.Contains("không có dòng tiêu đề", Assert.Single(MassUploadExporter.EditSheetNotices(b.Edit!, "B")));
    }

    [Fact]
    public void ThongBaoThieuCot_MotLanChoCaLuot_ChiGiaBan_BaoMoiPhanLoaiBangGiaBan()
    {
        Assert.Empty(MassUploadExporter.EditSheetNotices(new ExportEditSheet(true, true, true, true, true), "S"));
        var onlySell = MassUploadExporter.EditSheetNotices(new ExportEditSheet(true, true, true, true, false), "S");
        Assert.Contains("mọi phân loại lấy đúng giá bán", Assert.Single(onlySell));
        var missing = MassUploadExporter.EditSheetNotices(new ExportEditSheet(true, false, true, true, false), "S");
        Assert.Equal(2, missing.Count);
        Assert.Contains("thiếu cột \"Tên sp đã sửa\" (tên)", missing[0]);
    }
}
