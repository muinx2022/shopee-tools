using Shopee.Core.MassUpload;
using static Shopee.Core.Tests.MassUpload.MassUploadTestData;

namespace Shopee.Core.Tests.MassUpload;

/// <summary>Bỏ SP / phân loại hết hàng (<c>dropOutOfStock</c>) theo <c>has_stock</c> của model lúc cào. Ca ví dụ thật: SP 4 màu × 4 size,
/// riêng Đen-L / Đen-XL hết (SP 1986062699 trên Hub).</summary>
public class MassUploadMapperOutOfStockTests
{
    private static readonly string[] Colors = ["Đen", "Trắng", "Xanh", "Đỏ"];
    private static readonly string[] Sizes = ["S", "M", "L", "XL"];

    private static string Cell(IReadOnlyDictionary<string, MassUploadCell> row, string code) =>
        row.TryGetValue(code, out var c) ? c.Text : "";

    private static MassUploadMapResult Map(ShopeeListing l, bool drop) =>
        MassUploadMapper.Map(l, Defaults, AdvancedSchema, id => ImageResolution.Ready(ImageBase + id), dropOutOfStock: drop);

    private static MassUploadProduct Ok(ShopeeListing l, bool drop) =>
        Map(l, drop) as MassUploadProduct ?? throw new Xunit.Sdk.XunitException("SP bị bỏ: " + ((MassUploadSkip)Map(l, drop)).Reason);

    private static string Skip(ShopeeListing l, bool drop) => Assert.IsType<MassUploadSkip>(Map(l, drop)).Reason;

    /// <summary>4 màu × 4 size, giá 100.000; <paramref name="stock"/>(màu, size) = <c>has_stock</c> của model.</summary>
    private static ShopeeListing Shirts(Func<int, int, bool?> stock)
    {
        var models = new List<ListingModel>();
        for (var c = 0; c < Colors.Length; c++)
            for (var s = 0; s < Sizes.Length; s++) models.Add(new ListingModel(c * 10 + s, [c, s], 100_000, stock(c, s)));
        return TwoTiers(4, 4) with
        {
            Tiers = [new ListingTier("Màu", Colors, Colors.Select((_, i) => (string?)("c-" + i)).ToList()),
                     new ListingTier("Size", Sizes, Sizes.Select(_ => (string?)null).ToList())],
            Models = models,
        };
    }

    /// <summary>Đen-L, Đen-XL hết — các tổ hợp khác còn.</summary>
    private static bool? DenLvaXlHet(int c, int s) => !(c == 0 && s >= 2);

    private static List<string> Stocks(MassUploadProduct p) => p.Rows.Select(r => Cell(r, MassUploadMapper.ColStock)).ToList();

    // ── Luật 1: thiếu has_stock = còn; SP không có model hết → bật đi đúng đường tắt ───────────────────────────────

    [Fact]
    public void ThieuHasStock_KhongCoModelHet_BatDiDuongTat_YHetTat()
    {
        var thieu = Shirts((_, _) => null);
        var off = Ok(thieu, false);
        var on = Ok(thieu, true);
        Assert.Equal(16, on.Rows.Count);
        Assert.Equal(Dump(off), Dump(on));
        Assert.DoesNotContain(on.Rows, r => Cell(r, MassUploadMapper.ColStock) == "0");
    }

    // ── Luật 2: mọi model hết → bỏ SP ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void MoiModelHet_BoSp_HaiNhomVaMotNhom()
    {
        Assert.Equal(MassUploadMapper.OutOfStockReason, Skip(Shirts((_, _) => false), true));
        Assert.Equal(MassUploadMapper.OutOfStockReason, Skip(OneTier([10_000, 20_000]) with
        {
            Models = OneTier([10_000, 20_000]).Models.Select(m => m with { HasStock = false }).ToList(),
        }, true));
        // Tắt → xuất như thường, tồn mặc định.
        Assert.All(Stocks(Ok(Shirts((_, _) => false), false)), s => Assert.Equal("100", s));
    }

    [Fact]
    public void MoiModelHet_LyDoKhongChuaChuAnh_DeXepVaoNhomBoKhac()
    {
        Assert.DoesNotContain("ảnh", MassUploadMapper.OutOfStockReason, StringComparison.OrdinalIgnoreCase);
    }

    // ── Luật 3: SP không phân loại ──────────────────────────────────────────────────────────────────────────────────

    private static ShopeeListing Single(bool? hasStock) => OneTier([50_000]) with
    {
        HasVariations = false,
        Tiers = [],
        Models = [new ListingModel(1, [], 50_000, hasStock)],
    };

    [Fact]
    public void KhongPhanLoai_ModelHet_BoSp_ConHoacThieu_Xuat()
    {
        Assert.Equal(MassUploadMapper.OutOfStockReason, Skip(Single(false), true));
        Assert.Single(Ok(Single(true), true).Rows);
        Assert.Equal("100", Cell(Ok(Single(null), true).Rows[0], MassUploadMapper.ColStock));
        // Tắt: xuất bình thường dù has_stock=false.
        Assert.Equal("100", Cell(Ok(Single(false), false).Rows[0], MassUploadMapper.ColStock));
    }

    // ── Luật 4: 1 nhóm → bỏ model hết ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void MotNhom_BoModelHet_LuaChonVaAnhDiDungChiSo()
    {
        var l = OneTier([10_000, 11_000, 12_000, 13_000], optionNames: ["A", "B", "C", "D"]);
        l = l with { Models = l.Models.Select((m, i) => m with { HasStock = i is not (1 or 3) }).ToList() }; // B, D hết
        var p = Ok(l, true);

        Assert.Equal(["A", "C"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Option)));
        Assert.Equal([ImageBase + "opt-0", ImageBase + "opt-2"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Image)));
        Assert.Equal(["10000", "12000"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColPrice)));
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
        Assert.Contains(p.Warnings, w => w == "bỏ 2 phân loại hết hàng (lúc cào)");
    }

    // ── Luật 5: 2 nhóm ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void HaiNhom_DenLvaXlHet_Xuat16Dong_HaiDongTonKho0()
    {
        var p = Ok(Shirts(DenLvaXlHet), true);

        Assert.Equal(16, p.Rows.Count);
        var zero = p.Rows.Where(r => Cell(r, MassUploadMapper.ColStock) == "0").ToList();
        Assert.Equal([("Đen", "L"), ("Đen", "XL")],
            zero.Select(r => (Cell(r, MassUploadMapper.ColTier1Option), Cell(r, MassUploadMapper.ColTier2Option))));
        Assert.Equal(14, p.Rows.Count(r => Cell(r, MassUploadMapper.ColStock) == "100"));
        Assert.Contains(p.Warnings, w => w == "2 tổ hợp hết hàng → ghi tồn kho 0");
        Assert.DoesNotContain(p.Warnings, w => w.Contains("lựa chọn hết hàng"));
    }

    [Fact]
    public void HaiNhom_DenHetCaBonSize_BoHanMauDen_Con12DongKhongCoTon0()
    {
        var p = Ok(Shirts((c, _) => c != 0), true);

        Assert.Equal(12, p.Rows.Count);
        Assert.DoesNotContain(p.Rows, r => Cell(r, MassUploadMapper.ColTier1Option) == "Đen");
        Assert.Equal(["Trắng", "Xanh", "Đỏ"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Option)).Distinct());
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
        // Ảnh theo lựa chọn nhóm 1 đi đúng chỉ số sau khi bỏ Đen.
        Assert.Equal([ImageBase + "c-1", ImageBase + "c-2", ImageBase + "c-3"],
            p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Image)).Distinct());
        Assert.Contains(p.Warnings, w => w == "bỏ 1 lựa chọn hết hàng (nhóm 1: Đen)");
        Assert.DoesNotContain(p.Warnings, w => w.Contains("tồn kho 0"));
    }

    [Fact]
    public void HaiNhom_SizeXlHetOMoiMau_BoHanSizeXl()
    {
        var p = Ok(Shirts((_, s) => s != 3), true);

        Assert.Equal(12, p.Rows.Count);
        Assert.Equal(["S", "M", "L"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier2Option)).Distinct());
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
        Assert.Contains(p.Warnings, w => w == "bỏ 1 lựa chọn hết hàng (nhóm 2: XL)");
    }

    [Fact]
    public void HaiNhom_DenHetCaHang_CongThemTrangLHet_BoDenVaGhiTon0ChoTrangL()
    {
        var p = Ok(Shirts((c, s) => c != 0 && !(c == 1 && s == 2)), true);

        Assert.Equal(12, p.Rows.Count);
        var zero = Assert.Single(p.Rows, r => Cell(r, MassUploadMapper.ColStock) == "0");
        Assert.Equal(("Trắng", "L"), (Cell(zero, MassUploadMapper.ColTier1Option), Cell(zero, MassUploadMapper.ColTier2Option)));
        Assert.Contains(p.Warnings, w => w == "bỏ 1 lựa chọn hết hàng (nhóm 1: Đen)");
        Assert.Contains(p.Warnings, w => w == "1 tổ hợp hết hàng → ghi tồn kho 0");
    }

    // ── Luật 6: sau mọi bước lọc không còn dòng còn hàng → bỏ SP ───────────────────────────────────────────────────

    [Fact]
    public void SauLocGia_ChiConDongHetHang_BoSp_KhongXuatSpToanTon0()
    {
        // 2 màu × 2 size: hai model còn hàng (Đen-S, Trắng-M) giá 0 nên bị lọc giá; hai model kia hết hàng, giá hợp lệ. Sau lọc giá chỉ
        // còn dòng hết hàng → bỏ lựa chọn hết sạch → không còn gì → bỏ SP, không xuất SP toàn tồn 0.
        var l = TwoTiers(2, 2) with
        {
            Models =
            [
                new ListingModel(1, [0, 0], 0, true), new ListingModel(2, [0, 1], 100_000, false),
                new ListingModel(3, [1, 0], 100_000, false), new ListingModel(4, [1, 1], 0, true),
            ],
        };

        Assert.StartsWith(MassUploadMapper.OutOfStockReason, Skip(l, true));
    }

    [Fact]
    public void LocTiLeGia_ChiConLaiModelHet_BoLuaChonHetSach_ConDongConHang()
    {
        // Đen-S còn hàng giá 10.000; ba model kia hết hàng giá 100.000 (tỉ lệ 10 > 5). Trắng hết sạch → bỏ; size M chỉ còn Đen-M hết
        // → bỏ; còn đúng Đen-S. Tắt: giữ cụm 3 model đắt, tồn mặc định.
        var l = TwoTiers(2, 2) with
        {
            Models =
            [
                new ListingModel(1, [0, 0], 10_000, true), new ListingModel(2, [0, 1], 100_000, false),
                new ListingModel(3, [1, 0], 100_000, false), new ListingModel(4, [1, 1], 100_000, false),
            ],
        };

        var row = Assert.Single(Ok(l, true).Rows);
        Assert.Equal(("Màu 0", "Size 0", "10000", "100"), (Cell(row, MassUploadMapper.ColTier1Option), Cell(row, MassUploadMapper.ColTier2Option),
            Cell(row, MassUploadMapper.ColPrice), Cell(row, MassUploadMapper.ColStock)));

        Assert.All(Stocks(Ok(l, false)), s => Assert.Equal("100", s));
    }

    // ── Thứ tự bước: bỏ hết hàng TRƯỚC cắt trần / lọc giá, và lặp lại sau lọc giá / ma trận ───────────────────────────

    /// <summary>Lưới <paramref name="colors"/> × <paramref name="sizes"/> giá 100.000, mọi tổ hợp có model; <paramref name="stock"/> = has_stock.</summary>
    private static ShopeeListing Grid(int colors, int sizes, Func<int, int, bool?> stock)
    {
        var l = TwoTiers(colors, sizes);
        return l with { Models = l.Models.Select(m => m with { HasStock = stock(m.TierIndex[0], m.TierIndex[1]) }).ToList() };
    }

    [Fact]
    public void HaiNhom_13Mau_MauDauHetSach_BoMauDauRoiMoiCatTran_Ra48Dong()
    {
        var p = Ok(Grid(13, 4, (c, _) => c != 0), true);

        Assert.Equal(48, p.Rows.Count);
        Assert.Equal(12, p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Option)).Distinct().Count());
        Assert.Equal(4, p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier2Option)).Distinct().Count());
        Assert.DoesNotContain(p.Rows, r => Cell(r, MassUploadMapper.ColTier1Option) == "Màu 0");
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
        Assert.DoesNotContain(p.Warnings, w => w.StartsWith("2 nhóm"));
        Assert.Contains(p.Warnings, w => w == "bỏ 1 lựa chọn hết hàng (nhóm 1: Màu 0)");

        // Tắt: cắt trần như cũ (13×4 = 52 > 50 → 13×3).
        Assert.Equal(39, Ok(Grid(13, 4, (c, _) => c != 0), false).Rows.Count);
    }

    [Fact]
    public void MotNhom_25LuaChon_20DauHet_5CuoiConHang_Xuat5Dong()
    {
        var l = OneTier(Enumerable.Repeat(10_000L, 25).ToArray());
        l = l with { Models = l.Models.Select((m, i) => m with { HasStock = i >= 20 }).ToList() };

        var p = Ok(l, true);

        Assert.Equal(5, p.Rows.Count);
        Assert.Equal(Enumerable.Range(21, 5).Select(i => "Màu " + i), p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Option)));
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
        Assert.DoesNotContain(p.Warnings, w => w.Contains("→ 20"));
    }

    [Fact]
    public void LocTiLeGia_KhongDemModelHet_XuatMauConHangVaBoCumDatDaHet()
    {
        // Màu 0 còn hàng giá 100.000; Màu 1–2 hết sạch giá 1.000.000 (tỉ lệ 10 > 5): phải xuất Màu 0 × 2 size, không bỏ SP.
        var l = TwoTiers(3, 2);
        l = l with { Models = l.Models.Select(m => m with { Price = m.TierIndex[0] == 0 ? 100_000 : 1_000_000, HasStock = m.TierIndex[0] == 0 }).ToList() };

        var p = Ok(l, true);

        Assert.Equal(2, p.Rows.Count);
        Assert.All(p.Rows, r => Assert.Equal("Màu 0", Cell(r, MassUploadMapper.ColTier1Option)));
        Assert.All(p.Rows, r => Assert.Equal("100000", Cell(r, MassUploadMapper.ColPrice)));
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
    }

    [Fact]
    public void LocTiLeGia_ChonCumTheoSoModelConHang_KhongTheoTongSoModel()
    {
        // Cụm rẻ (10.000): 4 model nhưng chỉ 2 còn hàng. Cụm đắt (100.000): 4 model, cả 4 còn hàng. Đếm theo còn hàng → giữ cụm đắt.
        long[] prices = [10_000, 10_000, 10_000, 10_000, 100_000, 100_000, 100_000, 100_000];
        bool[] stock = [true, false, false, true, true, true, true, true]; // (A,S) còn, (A,M) hết, (B,S) hết, (B,M) còn; C, D đủ
        var models = new List<ListingModel>();
        for (var i = 0; i < 8; i++) models.Add(new ListingModel(i + 1, [i / 2, i % 2], prices[i], stock[i]));
        var l = TwoTiers(4, 2) with { Models = models };

        var p = Ok(l, true);

        Assert.Equal(4, p.Rows.Count);
        Assert.Equal(["Màu 2", "Màu 3"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Option)).Distinct());
        Assert.All(p.Rows, r => Assert.Equal("100000", Cell(r, MassUploadMapper.ColPrice)));
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
    }

    [Theory]
    [InlineData(false)] // Màu 1 thiếu model L
    [InlineData(true)] // Màu 1-L có model nhưng giá 0 bị lọc
    public void SauMaTran_LuaChonHetSach_BoLuaChonDo(bool giaKhong)
    {
        // Màu 0: S hết, M hết, L còn. Màu 1: S còn, M còn, L không dùng được → ma trận bỏ size L → Màu 0 chỉ còn S, M đều hết → bỏ Màu 0.
        var models = new List<ListingModel>
        {
            new(1, [0, 0], 100_000, false), new(2, [0, 1], 100_000, false), new(3, [0, 2], 100_000, true),
            new(4, [1, 0], 100_000, true), new(5, [1, 1], 100_000, true),
        };
        if (giaKhong) models.Add(new ListingModel(6, [1, 2], 0, true));
        var l = TwoTiers(2, 3) with { Models = models };

        var p = Ok(l, true);

        Assert.Equal(2, p.Rows.Count);
        Assert.All(p.Rows, r => Assert.Equal("Màu 1", Cell(r, MassUploadMapper.ColTier1Option)));
        Assert.Equal(["Size 0", "Size 1"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier2Option)));
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
        // Màu 0 còn model L còn hàng nhưng bị ma trận bỏ: không được ghi là "hết hàng" (lý do sai).
        Assert.Contains(p.Warnings, w => w.StartsWith("bỏ 1 lựa chọn còn hàng nhưng model còn hàng bị lọc") && w.EndsWith("(nhóm 1: Màu 0)"));
        Assert.DoesNotContain(p.Warnings, w => w.Contains("lựa chọn hết hàng"));
    }

    [Fact]
    public void TrungToHop_BatBoHetHang_GiuModelConHang_TatThiGiuModelDau()
    {
        // 1 nhóm: lựa chọn đầu có 2 model, model đầu hết (giá 10.000), model sau còn (giá 11.000).
        var one = OneTier([10_000, 20_000]);
        one = one with { Models = [new ListingModel(1, [0], 10_000, false), new ListingModel(2, [0], 11_000, true), new ListingModel(3, [1], 20_000, true)] };
        var p = Ok(one, true);
        Assert.Equal(["Màu 1", "Màu 2"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Option)));
        Assert.Equal(["11000", "20000"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColPrice)));
        Assert.Contains(p.Warnings, w => w.StartsWith("bỏ 1 model trùng tổ hợp"));
        Assert.Equal(["10000", "20000"], Ok(one, false).Rows.Select(r => Cell(r, MassUploadMapper.ColPrice))); // tắt: giữ model đầu

        // 2 nhóm: tổ hợp Màu 0 - Size 0 trùng; model đầu hết (giá 100.000), model sau còn (giá 120.000) → dòng còn hàng, không ghi tồn 0.
        var two = Grid(2, 2, (_, _) => true);
        two = two with { Models = [new ListingModel(90, [0, 0], 100_000, false), .. two.Models.Select(m => m.ModelId == 0 ? m with { Price = 120_000 } : m)] };
        var q = Ok(two, true);
        Assert.Equal(4, q.Rows.Count);
        var cell = Assert.Single(q.Rows, r => Cell(r, MassUploadMapper.ColTier1Option) == "Màu 0" && Cell(r, MassUploadMapper.ColTier2Option) == "Size 0");
        Assert.Equal(("120000", "100"), (Cell(cell, MassUploadMapper.ColPrice), Cell(cell, MassUploadMapper.ColStock)));
        var off = Assert.Single(Ok(two, false).Rows, r => Cell(r, MassUploadMapper.ColTier1Option) == "Màu 0" && Cell(r, MassUploadMapper.ColTier2Option) == "Size 0");
        Assert.Equal("100000", Cell(off, MassUploadMapper.ColPrice));
    }

    private static List<string> Cells(MassUploadProduct p) => p.Rows
        .Select(r => $"{Cell(r, MassUploadMapper.ColTier1Option)}/{Cell(r, MassUploadMapper.ColTier2Option)}:{Cell(r, MassUploadMapper.ColStock)}").ToList();

    /// <summary>Lưới <paramref name="colors"/> × <paramref name="sizes"/>: giá + has_stock theo (màu, size).</summary>
    private static ShopeeListing PricedGrid(int colors, int sizes, Func<int, int, long> price, Func<int, int, bool?> stock)
    {
        var l = TwoTiers(colors, sizes);
        return l with { Models = l.Models.Select(m => m with { Price = price(m.TierIndex[0], m.TierIndex[1]), HasStock = stock(m.TierIndex[0], m.TierIndex[1]) }).ToList() };
    }

    [Fact]
    public void LocTiLeGia_MocDuoiDuyetMoiGia_KhongLoaiOanDongHetReHonChut()
    {
        // 3 màu × 2 size. Màu 0-Size 1 hết hàng giá 100.000 (rẻ hơn mọi model còn hàng 101.000), Màu 2 còn hàng giá 1.000.000 (tỉ lệ 10 > 5).
        // Cụm [100.000, 500.000] có 3 model còn hàng = cụm [101.000, ...]; hoà → mốc rẻ hơn. Mốc dưới chỉ lấy từ giá model còn hàng thì
        // cụm 101.000 loại oan dòng hết → thủng ma trận → mất cột còn hàng.
        long[] price = [101_000, 100_000, 101_000, 101_000, 1_000_000, 1_000_000];
        var l = PricedGrid(3, 2, (c, s) => price[c * 2 + s], (c, s) => !(c == 0 && s == 1));

        Assert.Equal(["Màu 0/Size 0:100", "Màu 0/Size 1:0", "Màu 1/Size 0:100", "Màu 1/Size 1:100"], Cells(Ok(l, true)));
    }

    [Fact]
    public void MaTran_ThuCaHaiThuTuBo_GiuPhuongAnConNhieuDongConHang()
    {
        // 4 màu × 2 size, ô (Màu 3, Size 1) giá 0 bị lọc → ma trận thủng. Màu 1, Màu 2 hết ở Size 0, còn ở Size 1.
        // Bỏ Size 1 trước (cũ): Màu 1, 2 chỉ còn dòng hết → bị loại → 2 dòng. Bỏ Màu 3 trước: 4 dòng còn hàng + 2 dòng tồn 0.
        var l = PricedGrid(4, 2, (c, s) => c == 3 && s == 1 ? 0 : 100_000, (c, s) => !(c is 1 or 2 && s == 0));

        var p = Ok(l, true);

        Assert.Equal(["Màu 0/Size 0:100", "Màu 0/Size 1:100", "Màu 1/Size 0:0", "Màu 1/Size 1:100", "Màu 2/Size 0:0", "Màu 2/Size 1:100"], Cells(p));
        Assert.Contains(p.Warnings, w => w == "2 tổ hợp hết hàng → ghi tồn kho 0");

        // Tắt: giữ nguyên cách cũ (bỏ Size 1 trước).
        var off = Ok(l, false);
        Assert.Equal(4, off.Rows.Count);
        Assert.Equal(["Size 0"], off.Rows.Select(r => Cell(r, MassUploadMapper.ColTier2Option)).Distinct());
    }

    [Fact]
    public void CatTran_LuaChonHetSachTrongPhanDuocGiu_BoRoiCatLai_Ra48Dong()
    {
        // 9 màu × 6 size (54 > 50): Màu 0 chỉ còn hàng ở size cuối. Cắt size cuối → Màu 0 hết sạch → bỏ; cắt trần phải tính lại: 8×6 = 48.
        var l = Grid(9, 6, (c, s) => c != 0 || s == 5);

        var p = Ok(l, true);

        Assert.Equal(48, p.Rows.Count);
        Assert.Equal(8, p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Option)).Distinct().Count());
        Assert.Equal(6, p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier2Option)).Distinct().Count());
        Assert.DoesNotContain(p.Rows, r => Cell(r, MassUploadMapper.ColTier1Option) == "Màu 0");
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
        Assert.Contains(p.Warnings, w => w.StartsWith("bỏ 1 lựa chọn còn hàng nhưng model còn hàng bị lọc") && w.EndsWith("(nhóm 1: Màu 0)"));
    }

    [Fact]
    public void CatTran_LuaChonChiConHangOModelGiaKhong_BoTruocKhiCat_Ra48Dong()
    {
        // 13 màu × 4 size: Màu 0 chỉ còn hàng ở model giá 0 (bị lọc giá) → hết sạch → bỏ trước khi cắt trần: 12×4 = 48 (không phải 36).
        var l = PricedGrid(13, 4, (c, s) => c == 0 && s == 0 ? 0 : 100_000, (c, s) => c != 0 || s == 0);

        var p = Ok(l, true);

        Assert.Equal(48, p.Rows.Count);
        Assert.DoesNotContain(p.Rows, r => Cell(r, MassUploadMapper.ColTier1Option) == "Màu 0");
        Assert.All(Stocks(p), s => Assert.Equal("100", s));
    }

    [Fact]
    public void TrungToHop_ModelConHangGiaNgoaiKhoang_KhongThayModelHet_KhongMatO()
    {
        // Ô (Màu 0, Size 0) có 2 model: đầu hết hàng giá 100.000, sau còn hàng nhưng giá 0 (ngoài khoảng). Không được thay: nếu thay,
        // model giá 0 bị lọc và mất cả ô → ma trận phải bỏ cả cột / hàng còn hàng.
        var two = Grid(2, 2, (_, _) => true);
        two = two with { Models = [new ListingModel(90, [0, 0], 100_000, false), .. two.Models.Select(m => m.ModelId == 0 ? m with { Price = 0 } : m)] };

        var p = Ok(two, true);

        Assert.Equal(["Màu 0/Size 0:0", "Màu 0/Size 1:100", "Màu 1/Size 0:100", "Màu 1/Size 1:100"], Cells(p));
        Assert.Equal("100000", Cell(p.Rows[0], MassUploadMapper.ColPrice));
    }

    [Fact]
    public void LuaChonDaCat_DemDungSoModel_KhongDemModelCuaLuaChonHetHang()
    {
        // 22 lựa chọn, lựa chọn đầu hết hàng (bỏ trước khi cắt). Còn 21 → cắt còn 20 → đúng 1 model thuộc lựa chọn đã cắt.
        var l = OneTier(Enumerable.Repeat(10_000L, 22).ToArray());
        l = l with { Models = l.Models.Select((m, i) => m with { HasStock = i != 0 }).ToList() };

        var p = Ok(l, true);

        Assert.Equal(20, p.Rows.Count);
        Assert.Equal("Màu 2", Cell(p.Rows[0], MassUploadMapper.ColTier1Option));
        Assert.Contains(p.Warnings, w => w == "nhóm 1 \"Màu\": 21 lựa chọn → 20");
        Assert.Contains(p.Warnings, w => w == "bỏ 1 model thuộc lựa chọn đã cắt");
        Assert.Contains(p.Warnings, w => w == "bỏ 1 phân loại hết hàng (lúc cào)");
    }

    [Fact]
    public void LyDoBoLuaChon_PhanBietHetHangVoiConHangNhungBiLocGia()
    {
        // Màu 1: hết hàng thật. Màu 2: còn model giá 500 (ngoài khoảng) + model hết hàng hợp lệ → bỏ vì model còn hàng bị lọc giá, KHÔNG ghi là hết hàng.
        var l = OneTier([10_000, 10_000, 10_000, 10_000]);
        l = l with
        {
            Models =
            [
                new ListingModel(1, [0], 10_000, false),
                new ListingModel(2, [1], 500, true), new ListingModel(3, [1], 10_000, false),
                new ListingModel(4, [2], 10_000, true), new ListingModel(5, [3], 10_000, true),
            ],
        };

        var p = Ok(l, true);

        Assert.Equal(["Màu 3", "Màu 4"], p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Option)));
        Assert.Contains(p.Warnings, w => w == "bỏ 1 phân loại hết hàng (lúc cào)");
        Assert.Contains(p.Warnings, w => w.StartsWith("bỏ 1 lựa chọn còn hàng nhưng model còn hàng bị lọc") && w.EndsWith("(Màu 2)"));
    }

    [Fact]
    public void KhongCoModelHet_BatDiDuongTat_YHetTungByte_CatTranVaCumGiaMotNhom()
    {
        // Không model nào hết hàng: bật = tắt từng byte (cắt trần 2 nhóm với lưới đủ + cụm tỉ lệ giá 1 nhóm).
        var capped = Grid(13, 4, (_, _) => null);
        Assert.Equal(Dump(Ok(capped, false)), Dump(Ok(capped, true)));

        var one = OneTier([10_000, 12_000, 100_000, 110_000, 120_000]);
        Assert.Equal(Dump(Ok(one, false)), Dump(Ok(one, true)));
    }

    [Fact]
    public void KhongCoModelHet_MaTranThung_CumGiaTheoSoDong_BatRaGiongTat()
    {
        // 3 màu × 2 size, mọi has_stock thiếu, thiếu model Màu 2-Size 1. Màu 0 giá 10.000 (2 model), Màu 1 / Màu 2-Size 0 giá 100.000 (3 model).
        // Tắt: cụm đông nhất = 3 model đắt → ma trận thủng → bỏ Size 1 → Màu 1/Size 0, Màu 2/Size 0 giá 100.000. Cách tính mới (chấm cụm giá
        // theo dòng còn hàng của kết quả cuối) ra cụm rẻ Màu 0 — nhưng SP không có model hết nên bật phải = tắt.
        long[] price = [10_000, 10_000, 100_000, 100_000, 100_000];
        var models = new List<ListingModel>();
        for (var i = 0; i < 5; i++) models.Add(new ListingModel(i + 1, [i / 2, i % 2], price[i], null));
        var l = TwoTiers(3, 2) with { Models = models };

        var off = Ok(l, false);
        Assert.Equal(["Màu 1/Size 0:100", "Màu 2/Size 0:100"], Cells(off));
        Assert.All(off.Rows, r => Assert.Equal("100000", Cell(r, MassUploadMapper.ColPrice)));
        Assert.Equal(Dump(off), Dump(Ok(l, true)));

        // Cùng lưới nhưng has_stock = true ở mọi model (không phải null): vẫn không có model hết → vẫn = tắt.
        var allTrue = l with { Models = l.Models.Select(m => m with { HasStock = true }).ToList() };
        Assert.Equal(Dump(Ok(allTrue, false)), Dump(Ok(allTrue, true)));

        // Chỉ cần MỘT model hết là cổng mở: cách tính mới (có thể khác tắt) — ở đây giữ được dòng còn hàng, không bỏ SP.
        var oneOut = l with { Models = l.Models.Select((m, i) => i == 4 ? m with { HasStock = false } : m).ToList() };
        Assert.NotEmpty(Ok(oneOut, true).Rows);
    }

    /// <summary>Bỏ mọi <c>has_stock=false</c> của SP (thành thiếu hoặc true) — giữ nguyên hình dạng lưới: ô thiếu, giá lệch, trùng tổ hợp.</summary>
    private static ShopeeListing BoModelHet(ShopeeListing l, Random rnd) =>
        l with { Models = l.Models.Select(m => m.HasStock == false ? m with { HasStock = rnd.Next(2) == 0 ? null : true } : m).ToList() };

    /// <summary>Null = bật và tắt cho cùng kết quả (cùng lý do bỏ, hoặc cùng Dump từng dòng / warning / ghi chú); khác thì mô tả khác biệt.</summary>
    private static string? KhacBatTat(ShopeeListing l)
    {
        var on = Map(l, true);
        var off = Map(l, false);
        return (on, off) switch
        {
            (MassUploadProduct a, MassUploadProduct b) => Dump(a) == Dump(b) ? null : "Dump khác nhau",
            (MassUploadSkip a, MassUploadSkip b) => a.Reason == b.Reason ? null : $"lý do bỏ khác: \"{a.Reason}\" ≠ \"{b.Reason}\"",
            _ => $"bật {on.GetType().Name} ≠ tắt {off.GetType().Name}",
        };
    }

    [Fact]
    public void QuetNgauNhien_KhongCoModelHet_BatY_HetTat()
    {
        // Lưới quét (giá lệch, giá 0, ô thiếu, trùng tổ hợp, vượt trần, 1 và 2 nhóm) nhưng đã bỏ mọi has_stock=false: bật phải = tắt.
        var rnd = new Random(11);
        var bad = new List<string>();
        var twoTiers = 0;
        for (var i = 0; i < 4000; i++)
        {
            var l = BoModelHet(i % 8 == 7 ? SweepOneTier(rnd) : SweepGrid(rnd, i), rnd);
            Assert.DoesNotContain(l.Models, m => m.HasStock == false);
            if (l.Tiers.Count == 2) twoTiers++;
            if (KhacBatTat(l) is { } why) bad.Add($"#{i} ({l.Tiers.Count} nhóm): {why}");
        }
        Assert.True(bad.Count == 0, $"{bad.Count} SP bật ≠ tắt, vd:\n" + string.Join("\n", bad.Take(8)));
        Assert.True(twoTiers > 3000, $"phải quét nhiều SP 2 nhóm (có {twoTiers}/4000)");
    }

    /// <summary>Lưới màu × size ngẫu nhiên cho quét: ô thiếu model, giá lệch (~8% model: 800.000 hoặc 10.000 so với 100.000), giá 0, màu hết
    /// sạch, model trùng tổ hợp (hết / còn, giá lệch), có khi vượt trần 20 / 50 tổ hợp.</summary>
    internal static ShopeeListing SweepGrid(Random rnd, int i)
    {
        var colors = rnd.Next(2, 15);
        var sizes = rnd.Next(2, 6);
        var grid = new bool?[colors, sizes];
        var deadColor = rnd.Next(colors + 3); // có ca một màu hết sạch
        for (var c = 0; c < colors; c++)
            for (var s = 0; s < sizes; s++) grid[c, s] = c == deadColor ? false : rnd.Next(4) == 0 ? null : rnd.Next(3) != 0;
        var l = Grid(colors, sizes, (c, s) => grid[c, s]);
        if (i % 2 == 1) l = l with { Models = l.Models.Select((m, k) => k % 5 == 0 ? m with { Price = 10_000 } : m).ToList() };
        if (i % 3 == 2) l = l with { Models = l.Models.Where(_ => rnd.Next(7) != 0).ToList() };
        if (i % 4 == 3) l = l with { Models = l.Models.Select(m => rnd.Next(9) == 0 ? m with { Price = 0 } : m).ToList() };
        l = l with { Models = l.Models.Select(m => rnd.Next(100) < 8 ? m with { Price = rnd.Next(2) == 0 ? 800_000 : 10_000 } : m).ToList() };
        if (i % 5 == 4 && l.Models.Count > 0)
        {
            var extra = Enumerable.Range(0, rnd.Next(1, 4)).Select(k =>
            {
                var m = l.Models[rnd.Next(l.Models.Count)];
                return m with { ModelId = 90_000 + k, HasStock = rnd.Next(3) == 0 ? null : rnd.Next(2) == 0, Price = rnd.Next(3) == 0 ? 0 : m.Price };
            }).ToList();
            l = l with { Models = rnd.Next(2) == 0 ? [.. l.Models, .. extra] : [.. extra, .. l.Models] };
        }
        return l;
    }

    /// <summary>1 nhóm ngẫu nhiên (2–30 lựa chọn): giá lệch, giá 0, lựa chọn hết sạch, có khi 2 model cùng lựa chọn.</summary>
    internal static ShopeeListing SweepOneTier(Random rnd)
    {
        var n = rnd.Next(2, 31);
        long[] prices = [10_000, 50_000, 100_000, 100_000, 400_000, 0];
        var deadOption = rnd.Next(n + 3);
        var models = new List<ListingModel>();
        for (var j = 0; j < n; j++)
            for (var c = rnd.Next(5) == 0 ? 2 : 1; c > 0; c--)
                models.Add(new ListingModel(j * 10 + c, [j], prices[rnd.Next(prices.Length)], j == deadOption ? false : rnd.Next(4) == 0 ? null : rnd.Next(3) != 0));
        return OneTier(Enumerable.Repeat(100_000L, n).ToArray()) with { Models = models };
    }

    private static int OptionIndex(string name) => int.Parse(name[(name.IndexOf(' ') + 1)..], System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Số dòng xuất ra mà model của dòng đó còn hàng (<c>has_stock != false</c>). Dòng ↔ model: model ĐẦU của tổ hợp (cách
    /// tắt giữ) — lưới quét đặt tên "Màu i" / "Size j" (2 nhóm) hoặc "Màu i+1" (1 nhóm).</summary>
    private static int SellableRows(ShopeeListing l, MassUploadProduct p, bool bySourceModel)
    {
        var n = 0;
        foreach (var r in p.Rows)
        {
            if (!bySourceModel) { if (Cell(r, MassUploadMapper.ColStock) != "0") n++; continue; }
            int[] key = l.Tiers.Count == 2
                ? [OptionIndex(Cell(r, MassUploadMapper.ColTier1Option)), OptionIndex(Cell(r, MassUploadMapper.ColTier2Option))]
                : [OptionIndex(Cell(r, MassUploadMapper.ColTier1Option)) - 1];
            if (l.Models.First(m => m.TierIndex.SequenceEqual(key)).HasStock != false) n++;
        }
        return n;
    }

    /// <summary>Bất biến quét cho một SP: (1) bật không bao giờ xuất SP / lựa chọn toàn tồn 0, lưới đủ; (2) với mỗi SP, số dòng còn hàng
    /// khi bật ≥ số dòng khi tắt mà model còn hàng. Trả mô tả vi phạm (rỗng = đạt) và ghi lại tổng.</summary>
    private static string? CheckSweep(ShopeeListing l, ref int exported)
    {
        var on = Map(l, true);
        var off = Map(l, false);
        var offSellable = off is MassUploadProduct o ? SellableRows(l, o, true) : 0;
        if (on is not MassUploadProduct p)
            return offSellable > 0 ? $"bật bỏ SP nhưng tắt có {offSellable} dòng còn hàng ({((MassUploadSkip)on).Reason})" : null;
        exported++;
        if (!p.Rows.Any(r => Cell(r, MassUploadMapper.ColStock) != "0")) return "xuất SP toàn tồn 0";
        var codes = l.Tiers.Count == 2
            ? new[] { MassUploadMapper.ColTier1Option, MassUploadMapper.ColTier2Option }
            : [MassUploadMapper.ColTier1Option];
        foreach (var code in codes)
            if (p.Rows.GroupBy(r => Cell(r, code)).Any(g => g.All(r => Cell(r, MassUploadMapper.ColStock) == "0")))
                return "có lựa chọn toàn tồn 0 (" + code + ")";
        if (l.Tiers.Count == 2)
        {
            var n1 = p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier1Option)).Distinct().Count();
            var n2 = p.Rows.Select(r => Cell(r, MassUploadMapper.ColTier2Option)).Distinct().Count();
            if (n1 * n2 != p.Rows.Count) return $"ma trận không đủ: {n1}×{n2} ≠ {p.Rows.Count} dòng";
        }
        var onSellable = SellableRows(l, p, false);
        return onSellable < offSellable ? $"dòng còn hàng bật {onSellable} < tắt {offSellable}" : null;
    }

    [Fact]
    public void QuetNgauNhien_KhongXuatTon0_LuoiDu_KhongItDongConHangHonTat()
    {
        // Bất biến khi bật: không xuất SP / lựa chọn toàn tồn 0, ma trận đủ (số dòng = nhóm 1 × nhóm 2), và số dòng CÒN HÀNG ≥ số dòng
        // tắt có model còn hàng (bật không làm mất phân loại còn hàng so với tắt).
        var rnd = new Random(7);
        var exported = 0;
        var bad = new List<string>();
        for (var i = 0; i < 4000; i++)
        {
            var l = i % 8 == 7 ? SweepOneTier(rnd) : SweepGrid(rnd, i);
            if (CheckSweep(l, ref exported) is { } why) bad.Add($"#{i} ({l.Tiers.Count} nhóm): {why}");
        }
        Assert.True(bad.Count == 0, $"{bad.Count} SP vi phạm, vd:\n" + string.Join("\n", bad.Take(8)));
        Assert.True(exported > 1500, $"quét ngẫu nhiên phải xuất được nhiều SP (xuất {exported}/4000)");
    }

    // ── Tắt: hành vi y hệt cũ ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Tat_HasStockKhongAnhHuong_YHetKhiKhongCoHasStock()
    {
        var withFlags = Shirts(DenLvaXlHet);
        var without = Shirts((_, _) => null);
        Assert.Equal(Dump(Ok(without, false)), Dump(Ok(withFlags, false)));
        Assert.Equal(16, Ok(withFlags, false).Rows.Count);
        Assert.All(Stocks(Ok(withFlags, false)), s => Assert.Equal("100", s));
        Assert.DoesNotContain(Ok(withFlags, false).Warnings, w => w.Contains("hết hàng"));

        var one = OneTier([10_000, 11_000, 12_000]);
        var oneFlags = one with { Models = one.Models.Select((m, i) => m with { HasStock = i != 1 }).ToList() };
        Assert.Equal(Dump(Ok(one, false)), Dump(Ok(oneFlags, false)));

        // Tham số không truyền = tắt.
        var viaDefault = MassUploadMapper.Map(withFlags, Defaults, AdvancedSchema, id => ImageResolution.Ready(ImageBase + id));
        Assert.Equal(Dump(Ok(withFlags, false)), Dump((MassUploadProduct)viaDefault));
    }

    private static string Dump(MassUploadProduct p) =>
        string.Join("\n", p.Rows.Select(r => string.Join("|", r.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value.Text))))
        + "\n#W " + string.Join(";", p.Warnings) + "\n#N " + string.Join(";", p.Notes ?? []);
}
