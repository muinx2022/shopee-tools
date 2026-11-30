using Shopee.Core.MassUpload;
using static Shopee.Core.Tests.MassUpload.MassUploadTestData;

namespace Shopee.Core.Tests.MassUpload;

/// <summary>Thuộc tính đã là tiếng Việt (cào bằng Shopee tiếng Việt) khớp THẲNG danh sách giá trị của mẫu (sheet "Ánh xạ giá trị thuộc
/// tính", theo ngành lá của SP) — trước khi tra từ điển Anh → Việt. Mẫu thật ngành 100017 + raw thật ngành lá 100102.</summary>
public sealed class MassUploadVietnameseAttributeTests
{
    private const string Template100017 = "advanced-100017.xlsx";
    private const string VayDon = "listing-vi-vay-100017.json";                       // voan / Trung Quốc / Midi / Hằng Ngày / Mùa hè
    private const string VayNhieuGiaTri = "listing-vi-vay-100017-nhieu-gia-tri.json"; // "voan, Ren" / Việt Nam / Maxi / Mùa xuân

    private static readonly Lazy<TemplateSchema> Schema = new(() => TemplateSchema.Load(TemplatePath(Template100017)));

    /// <summary>Raw thật (SP công khai, cào bằng Shopee tiếng Việt) để cạnh file mẫu trong <c>Fixtures/mass-upload</c> — KHÔNG để ở
    /// <c>Fixtures/pdp</c> (bộ fixture đó được test golden đếm đủ số).</summary>
    private static ShopeeListing Fixture(string name) => ShopeeListingReader.Read(File.ReadAllText(TemplatePath(name)));

    private static string Code(long attrId) => TemplateColumn.AttributePrefix + attrId;

    private static IReadOnlyDictionary<string, MassUploadCell> FirstRow(ShopeeListing listing) => MapOk(listing, Schema.Value).Rows[0];

    private static string Cell(IReadOnlyDictionary<string, MassUploadCell> row, long attrId) =>
        row.TryGetValue(Code(attrId), out var c) ? c.Text : "";

    [Fact]
    public void MauDocDuocDanhSachGiaTriTheoNganhLa()
    {
        var mapped = Schema.Value.GetMappedValues(100102, Code(100037));
        Assert.Contains("Việt Nam", mapped);
        Assert.Contains("Trung Quốc", mapped);
        Assert.Contains("voan", Schema.Value.GetMappedValues(100102, Code(100134)));
        Assert.Empty(Schema.Value.GetMappedValues(999999, Code(100037)));
    }

    [Fact]
    public void ThuocTinhTiengViet_KhopThang_GhiDungChuoiCuaMau_KhongCanhBao()
    {
        var listing = Fixture(VayDon);
        var p = MapOk(listing, Schema.Value);
        var row = p.Rows[0];

        Assert.Equal("Trung Quốc", Cell(row, 100037));   // Xuất xứ
        Assert.Equal("voan", Cell(row, 100134));         // Chất liệu
        Assert.Equal("Midi", Cell(row, 100151));         // Chiều dài váy
        Assert.Equal("Hằng Ngày", Cell(row, 100155));    // Dịp
        Assert.Equal("Trơn", Cell(row, 100162));         // Mẫu
        Assert.Equal("Mùa hè", Cell(row, 100163));       // Mùa
        var kieuVay = Cell(row, 100152);                 // Kiểu váy: đúng chuỗi trong danh sách, không khớp gần đúng
        Assert.Contains(kieuVay, Schema.Value.GetMappedValues(listing.LeafCategoryId, Code(100152)));
        Assert.Equal("váy xòe", kieuVay, ignoreCase: true);
        Assert.DoesNotContain(p.Warnings, w => w.Contains("từ điển", StringComparison.Ordinal));
    }

    [Fact]
    public void NhieuGiaTri_TachDauPhay_TungPhanKhopThang()
    {
        var listing = Fixture(VayNhieuGiaTri);
        var allowed = Schema.Value.GetMappedValues(listing.LeafCategoryId, Code(100134));
        var p = MapOk(listing, Schema.Value);
        var row = p.Rows[0];

        Assert.Equal("Việt Nam", Cell(row, 100037));
        Assert.Equal("Maxi", Cell(row, 100151));
        Assert.Equal("Mùa xuân", Cell(row, 100163));
        var chatLieu = Cell(row, 100134).Split(';');
        Assert.Contains("voan", chatLieu);
        // "Ren" khớp nếu mẫu có, không thì bị bỏ kèm cảnh báo.
        if (allowed.Contains("Ren")) Assert.Equal(["voan", "Ren"], chatLieu);
        else
        {
            Assert.Equal(["voan"], chatLieu);
            Assert.Contains(p.Warnings, w => w.Contains("Ren", StringComparison.Ordinal));
        }
        // Thuộc tính tự gõ (không có trong danh sách) giữ hành vi cũ: ghi nguyên chuỗi.
        Assert.Equal("cạp chun 2cm", Cell(row, 100171));
    }

    [Fact]
    public void KhacHoaThuong_KhoangTrangThua_VanKhop_GhiChuoiCuaMau()
    {
        var listing = Fixture(VayDon);
        listing = listing with
        {
            Attributes = listing.Attributes.Select(a => a.Id switch
            {
                100037 => a with { Value = "  trung   QUỐC " },
                100163 => a with { Value = "MÙA HÈ" },
                100155 => a with { Value = "hằng ngày" },
                _ => a,
            }).ToList(),
        };

        var row = FirstRow(listing);

        Assert.Equal("Trung Quốc", Cell(row, 100037));
        Assert.Equal("Mùa hè", Cell(row, 100163));
        Assert.Equal("Hằng Ngày", Cell(row, 100155));
    }

    [Fact]
    public void KhongKhopGanDung()
    {
        var listing = Fixture(VayDon);
        var allowed = Schema.Value.GetMappedValues(listing.LeafCategoryId, Code(100152));
        // Giá trị chỉ là một phần của một giá trị trong danh sách → không tự thành giá trị dài hơn.
        var longer = allowed.First(v => v.Length > 4);
        var prefix = longer[..^2];
        Assert.DoesNotContain(allowed, v => string.Equals(v, prefix, StringComparison.OrdinalIgnoreCase));
        listing = listing with { Attributes = listing.Attributes.Select(a => a.Id == 100152 ? a with { Value = prefix } : a).ToList() };

        var p = MapOk(listing, Schema.Value);

        Assert.NotEqual(longer, Cell(p.Rows[0], 100152));
    }

    // ── Từ điển sinh từ get_attribute_tree trên mẫu thật (ngành lá 100102): cột tùy chỉnh có danh sách ánh xạ ───────────────

    /// <summary>Raw của <c>VayDon</c> với các thuộc tính trong <paramref name="attrs"/> thay chỗ thuộc tính cùng mã (đặt LÊN ĐẦU).</summary>
    private static ShopeeListing WithAttrs(params ListingAttribute[] attrs)
    {
        var l = Fixture(VayDon);
        var ids = attrs.Select(a => a.Id).ToHashSet();
        return l with { Attributes = attrs.Concat(l.Attributes.Where(a => !ids.Contains(a.Id))).ToList() };
    }

    [Fact]
    public void TenVNRac_nan_KhongGhiOCungKhongVaoMoTa()
    {
        var sheep = new ListingAttribute(100134, "Material", "Sheepskin", 2100); // file sinh: 2100 và EN "Sheepskin" đều → "nan"
        var p = MapOk(WithAttrs(sheep), Schema.Value);
        Assert.Equal("", Cell(p.Rows[0], 100134));
        Assert.Contains(p.Warnings, w => w.Contains("100134") && w.Contains("bỏ giá trị chưa có") && w.Contains("Sheepskin"));
        Assert.Contains(new MissingAttributeValue(100134, "Material", "Sheepskin"), p.MissingAttributeValues);

        var shortDesc = WithAttrs(sheep) with { Title = "Váy voan hoa nhí", Description = "Ngắn." };
        var desc = MapOk(shortDesc, Schema.Value).Rows[0][MassUploadMapper.ColDescription].Text;
        Assert.Contains("Chất liệu: Sheepskin", desc);
        Assert.DoesNotContain("nan", desc);
    }

    [Fact]
    public void XuatXu_Europe_America_175_BiLoai_KhongThanhNhatBan()
    {
        // Shopee đặt tên VN sai cho 175 "Europe & America" ("Nhật Bản"): loại đích danh khỏi file sinh.
        var p = MapOk(WithAttrs(new ListingAttribute(100037, "Region of Origin", "Europe & America", 175)), Schema.Value);
        Assert.Equal("", Cell(p.Rows[0], 100037));
        Assert.Contains(new MissingAttributeValue(100037, "Region of Origin", "Europe & America"), p.MissingAttributeValues);
        Assert.False(AttributeDictionary.Default.TryTranslateById(100037, 175, out _));

        // Japan (value_id 1) và England/UK (142/167 → "Anh") không bị loại.
        var jp = MapOk(WithAttrs(new ListingAttribute(100037, "Region of Origin", "Japan", 1)), Schema.Value);
        Assert.Equal("Nhật Bản", Cell(jp.Rows[0], 100037));
        Assert.True(AttributeDictionary.Default.TryTranslateById(100037, 142, out var uk));
        Assert.Equal("Anh", uk);
    }

    [Fact]
    public void CotTuyChinhNhieuPhan_ValIdKhac0_GiuPhanGiaiDuoc_BoPhanConLaiKemCanhBaoVaMissing()
    {
        var p = MapOk(WithAttrs(new ListingAttribute(100162, "Pattern", "Batik, Others, Plain, thêu, trái tim", 1428)), Schema.Value);
        Assert.Equal("Họa tiết;Khác;Trơn", Cell(p.Rows[0], 100162));
        Assert.Contains(p.Warnings, w => w.Contains("100162") && w.Contains("bỏ phần chưa có") && w.Contains("thêu, trái tim"));
        Assert.Contains(new MissingAttributeValue(100162, "Pattern", "thêu"), p.MissingAttributeValues);
        Assert.Contains(new MissingAttributeValue(100162, "Pattern", "trái tim"), p.MissingAttributeValues);

        var q = MapOk(WithAttrs(new ListingAttribute(100162, "Pattern", "Plain, nơ", 1463)), Schema.Value);
        Assert.Equal("Trơn", Cell(q.Rows[0], 100162));
        Assert.Contains(new MissingAttributeValue(100162, "Pattern", "nơ"), q.MissingAttributeValues);

        // Chữ tự gõ (val_id 0) giữ luật cũ: ghi nguyên cả chuỗi, không tách.
        var typed = MapOk(WithAttrs(new ListingAttribute(100162, "Pattern", "Batik, thêu", 0)), Schema.Value);
        Assert.Equal("Batik, thêu", Cell(typed.Rows[0], 100162));
        Assert.Contains(typed.Warnings, w => w.Contains("tự gõ"));
    }

    [Fact]
    public void ValIdThangChuEN_ChoGiaTriMotPhan()
    {
        // Style "Vintage" val_id 1625 = "Cổ điển" theo Shopee; cặp gõ tay Vintage → Retro chỉ còn dùng khi không có val_id.
        var withId = MapOk(WithAttrs(new ListingAttribute(100169, "Style", "Vintage", 1625)), Schema.Value);
        Assert.Equal("Cổ điển", Cell(withId.Rows[0], 100169));
        var noId = MapOk(WithAttrs(new ListingAttribute(100169, "Style", "Vintage", 0)), Schema.Value);
        Assert.Equal("Retro", Cell(noId.Rows[0], 100169));
        // Khớp THẲNG danh sách của mẫu vẫn đứng trước val_id.
        var direct = MapOk(WithAttrs(new ListingAttribute(100169, "Style", "boho", 1625)), Schema.Value);
        Assert.Equal("Boho", Cell(direct.Rows[0], 100169));
    }

    [Fact]
    public void CotTuyChinh_ValId_NhanTenVNTuFileSinhKhongCanCoTrongDanhSachAnhXa()
    {
        // Style "Thermal" val_id 1643 → "Nhiệt đới" (file sinh) không có trong danh sách ánh xạ của ngành 100102: theo val_id vẫn ghi.
        var byId = MapOk(WithAttrs(new ListingAttribute(100169, "Style", "Thermal", 1643)), Schema.Value);
        Assert.Equal("Nhiệt đới", Cell(byId.Rows[0], 100169));
        Assert.Empty(byId.MissingAttributeValues);
        Assert.DoesNotContain(byId.Warnings, w => w.Contains("100169"));

        // Có trong danh sách ánh xạ thì ghi đúng chuỗi của mẫu ("sexy" viết thường, val_id 1571).
        var inList = MapOk(WithAttrs(new ListingAttribute(100169, "Style", "Sexy", 1571)), Schema.Value);
        Assert.Equal("sexy", Cell(inList.Rows[0], 100169));
    }

    [Fact]
    public void CotTuyChinh_TheoChuEN_TenVNTuFileSinhVanBiChanNeuKhongCoTrongDanhSachAnhXa()
    {
        // Cổng danh sách ánh xạ còn hiệu lực cho đường dịch chữ EN: "Thermal" có trong file sinh ("Nhiệt đới") nhưng val_id 99999 không
        // có trong ids → rơi về chữ EN → bị chặn → chưa giải được (bỏ + missing).
        var unknownId = MapOk(WithAttrs(new ListingAttribute(100169, "Style", "Thermal", 99999)), Schema.Value);
        Assert.Equal("", Cell(unknownId.Rows[0], 100169));
        Assert.Contains(new MissingAttributeValue(100169, "Style", "Thermal"), unknownId.MissingAttributeValues);

        // val_id 0 = chữ tự gõ: luật cũ, ghi nguyên chữ — không phải "Nhiệt đới".
        var typed = MapOk(WithAttrs(new ListingAttribute(100169, "Style", "Thermal", 0)), Schema.Value);
        Assert.Equal("Thermal", Cell(typed.Rows[0], 100169));
    }

    [Fact]
    public void Nganh100353_ValId_GhiTenVNCuaFileSinh()
    {
        Assert.True(Schema.Value.HasCategory(100353));
        var l = WithAttrs(new ListingAttribute(100134, "Material", "Polyester", 1168),
            new ListingAttribute(100037, "Region of Origin", "Hong Kong", 156)) with { LeafCategoryId = 100353 };
        var p = MapOk(l, Schema.Value);
        Assert.Equal("Polyester", Cell(p.Rows[0], 100134));
        Assert.Equal("Hồng Kông", Cell(p.Rows[0], 100037));
        Assert.DoesNotContain(p.Warnings, w => w.Contains("100134") || w.Contains("100037"));
        Assert.Empty(p.MissingAttributeValues);
    }

    [Fact]
    public void CotTuyChinh_NhieuPhanDichDuoc_KhongDungValIdChoCaChuoi()
    {
        // "Lace, Linen" val_id 1248 (= "Ren"): cả hai phần dịch theo EN và đều có trong danh sách ánh xạ.
        var p = MapOk(WithAttrs(new ListingAttribute(100134, "Material", "Lace, Linen", 1248)), Schema.Value);
        Assert.Equal("Ren;Lanh", Cell(p.Rows[0], 100134));
        Assert.DoesNotContain(p.Warnings, w => w.Contains("100134"));
    }
}
