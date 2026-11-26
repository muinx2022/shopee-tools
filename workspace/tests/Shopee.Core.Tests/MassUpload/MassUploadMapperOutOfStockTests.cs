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

    // ── Luật 1: thiếu has_stock = còn ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ThieuHasStock_CoiLaConHang_BatHayTatDeuRaYHet()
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
        // 2 màu × 2 size: chỉ Đen-S còn hàng, nhưng giá 10.000 nên bị tỉ lệ đắt/rẻ cắt (cụm 100.000 gồm 3 model đều hết).
        var l = TwoTiers(2, 2) with
        {
            Models =
            [
                new ListingModel(1, [0, 0], 10_000, true), new ListingModel(2, [0, 1], 100_000, false),
                new ListingModel(3, [1, 0], 100_000, false), new ListingModel(4, [1, 1], 100_000, false),
            ],
        };

        var reason = Skip(l, true);
        Assert.StartsWith(MassUploadMapper.OutOfStockReason, reason);

        // Tắt: SP xuất bình thường (giữ cụm 3 model) — tồn mặc định.
        var off = Ok(l, false);
        Assert.All(Stocks(off), s => Assert.Equal("100", s));
    }

    [Fact]
    public void KhongBaoGioXuatSpMaMoiDongTon0()
    {
        // Mọi tổ hợp hết trừ một tổ hợp bị cắt khỏi ma trận / lọc: quét nhiều mẫu, SP xuất ra phải có ít nhất 1 dòng còn hàng.
        var rnd = new Random(7);
        for (var i = 0; i < 300; i++)
        {
            var grid = new bool?[4, 4];
            for (var c = 0; c < 4; c++)
                for (var s = 0; s < 4; s++) grid[c, s] = rnd.Next(4) == 0 ? null : rnd.Next(3) != 0;
            var l = Shirts((c, s) => grid[c, s]);
            // Một nửa số ca: đổi giá vài model để lọc tỉ lệ giá phải cắt.
            if (i % 2 == 1) l = l with { Models = l.Models.Select((m, k) => k % 5 == 0 ? m with { Price = 10_000 } : m).ToList() };
            if (Map(l, true) is MassUploadProduct p)
                Assert.Contains(p.Rows, r => Cell(r, MassUploadMapper.ColStock) != "0");
        }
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
