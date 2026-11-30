using System.Text;
using Shopee.Core.MassUpload;

namespace Shopee.Core.Tests.MassUpload;

public class AttributeDictionaryTests
{
    [Theory]
    [InlineData(100022, "Female", "Nữ")]
    [InlineData(100022, "MALE", "Nam")]
    [InlineData(101219, "Yes", "Đúng")]
    [InlineData(100185, "yes", "Có")]
    [InlineData(100037, "United States", "Mỹ")]
    [InlineData(101068, "Updating", "Đang cập nhật")]
    [InlineData(100169, "Casual", "Binh thương")] // đúng chữ (sai chính tả) của bản mẫu Shopee
    [InlineData(100169, "Vintage", "Retro")]
    [InlineData(100155, "Wedding", "lễ cưới")]
    [InlineData(100194, "Chain & Link", "Dạng chuỗi")]
    [InlineData(100121, "12 Months", "12 tháng")] // luật mẫu chung
    [InlineData(100121, "1 Month", "1 tháng")]
    public void Dich_gia_tri_mac_dinh(long attrId, string en, string vn)
    {
        Assert.True(AttributeDictionary.Default.TryTranslate(attrId, en, out var got));
        Assert.Equal(vn, got);
    }

    [Theory]
    [InlineData(100134, "Linen", "Lanh")]          // từ file sinh từ get_attribute_tree
    [InlineData(100154, "V Neck", "Cổ chữ V")]
    [InlineData(100155, "Casual", "Hằng Ngày")]
    [InlineData(100169, "Vintage", "Retro")]       // trùng khoá: file gõ tay "Retro" thắng file sinh "Cổ điển"
    [InlineData(100037, "China", "Trung Quốc")]    // chỉ có ở file gõ tay (cây ghi "Mainland China")
    public void Dich_gia_tri_tu_file_sinh_tu_cay_thuoc_tinh(long attrId, string en, string vn)
    {
        Assert.True(AttributeDictionary.Default.TryTranslate(attrId, en, out var got));
        Assert.Equal(vn, got);
    }

    [Theory]
    [InlineData(100037, 35, "Trung Quốc")]
    [InlineData(100134, 1248, "Ren")]
    public void Dich_theo_value_id(long attrId, long valId, string vn)
    {
        Assert.True(AttributeDictionary.Default.TryTranslateById(attrId, valId, out var got));
        Assert.Equal(vn, got);
    }

    [Theory]
    [InlineData(100037, 0)]        // val_id 0 = giá trị tự gõ
    [InlineData(100037, 999999)]
    [InlineData(999999, 35)]       // khoá theo mã thuộc tính
    public void Value_id_chua_co_thi_false(long attrId, long valId)
    {
        Assert.False(AttributeDictionary.Default.TryTranslateById(attrId, valId, out var got));
        Assert.Equal("", got);
        Assert.False(AttributeDictionary.Empty.TryTranslateById(100037, 35, out _));
    }

    [Fact]
    public void Gop_file_uu_tien_thang_khi_trung_khoa_va_chi_lay_luat_mau_cua_uu_tien()
    {
        static AttributeDictionary From(string json) => AttributeDictionary.Load(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        var preferred = From("""{"attributes":{"1":{"values":{"Red":"Đỏ A"},"ids":{"10":"Đỏ A"}}},"patterns":[{"attrIds":[],"match":"^(\\d+) Cm$","replace":"$1 cm"}]}""");
        var supplement = From("""{"attributes":{"1":{"values":{"red":"Đỏ B","Blue":"Xanh"},"ids":{"10":"Đỏ B","11":"Xanh"}},"2":{"values":{"Big":"Lớn"}}},"patterns":[{"attrIds":[],"match":"^(\\d+) Mm$","replace":"$1 mm"}]}""");
        var d = AttributeDictionary.Merge(preferred, supplement);

        Assert.True(d.TryTranslate(1, "RED", out var red));
        Assert.Equal("Đỏ A", red);          // trùng (mã, EN không phân biệt hoa thường) → bản ưu tiên
        Assert.True(d.TryTranslate(1, "blue", out var blue));
        Assert.Equal("Xanh", blue);         // chỉ có ở bản bổ sung
        Assert.True(d.TryTranslate(2, "Big", out _));
        Assert.True(d.TryTranslateById(1, 10, out var id10));
        Assert.Equal("Đỏ A", id10);
        Assert.True(d.TryTranslateById(1, 11, out var id11));
        Assert.Equal("Xanh", id11);
        Assert.True(d.TryTranslate(1, "5 Cm", out var cm));
        Assert.Equal("5 cm", cm);
        Assert.False(d.TryTranslate(1, "5 Mm", out _)); // luật mẫu của bản bổ sung bị bỏ
    }

    private static MemoryStream Json(string json) => new(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void LoadGenerated_bo_ten_VN_rac_o_values_va_ids_va_gom_khoang_trang()
    {
        const string json = """
            {"attributes":{"1":{"values":{"Sheepskin":"nan","Fur":" NaN ","Wool":"null","Silk":"Undefined","Empty":"  ","Shaver":"Máy  cạo   râu"},
            "ids":{"10":"nan","11":"","12":"Máy  cạo râu"}}}}
            """;
        var d = AttributeDictionary.LoadGenerated(Json(json));
        foreach (var en in new[] { "Sheepskin", "Fur", "Wool", "Silk", "Empty" })
            Assert.False(d.TryTranslate(1, en, out _), en);
        Assert.True(d.TryTranslate(1, "shaver", out var shaver, out var fromTree));
        Assert.Equal("Máy cạo râu", shaver);
        Assert.True(fromTree);
        Assert.False(d.TryTranslateById(1, 10, out _));
        Assert.False(d.TryTranslateById(1, 11, out _));
        Assert.True(d.TryTranslateById(1, 12, out var byId, out var idFromTree));
        Assert.Equal("Máy cạo râu", byId);
        Assert.True(idFromTree);

        // Load thường nạp nguyên văn (file gõ tay không bị lọc, kết quả không đánh dấu fromTree).
        var raw = AttributeDictionary.Load(Json(json));
        Assert.True(raw.TryTranslate(1, "Sheepskin", out var nan, out var rawFromTree));
        Assert.Equal("nan", nan);
        Assert.False(rawFromTree);
    }

    [Fact]
    public void LoadGenerated_Xuat_xu_chi_bo_dich_danh_175_va_Europe_America()
    {
        const string json = """
            {"attributes":{
              "100037":{"values":{"Japan":"Nhật Bản","Europe & America":"Nhật Bản","England":"Anh","UK":"Anh","China":"Trung Quốc"},
                        "ids":{"1":"Nhật Bản","175":"Nhật Bản","142":"Anh","167":"Anh","35":"Trung Quốc"}},
              "100038":{"values":{"Europe & America":"Nhật Bản"},"ids":{"175":"Nhật Bản"}}}}
            """;
        var d = AttributeDictionary.LoadGenerated(Json(json));
        Assert.False(d.TryTranslate(100037, "Europe & America", out _));
        Assert.False(d.TryTranslate(100037, "europe & america", out _));
        Assert.False(d.TryTranslateById(100037, 175, out _));
        // Trùng tên VN nhưng không phải cái sai đã biết: giữ nguyên (Japan, England/UK).
        Assert.True(d.TryTranslate(100037, "Japan", out var jp));
        Assert.Equal("Nhật Bản", jp);
        Assert.True(d.TryTranslateById(100037, 1, out _));
        Assert.True(d.TryTranslate(100037, "UK", out var uk));
        Assert.Equal("Anh", uk);
        Assert.True(d.TryTranslateById(100037, 142, out _));
        Assert.True(d.TryTranslateById(100037, 167, out _));
        // Chỉ riêng 100037.
        Assert.True(d.TryTranslate(100038, "Europe & America", out _));
        Assert.True(d.TryTranslateById(100038, 175, out _));
    }

    [Fact]
    public void LoadGenerated_khoa_EN_khac_hoa_thuong_VN_khac_nhau_thi_bo_khoi_values_giu_o_ids()
    {
        const string json = """
            {"attributes":{"5":{"values":{"Mango":"Xoài","mango":"mango","Paraben-Free":"Không chứa paraben","Paraben-free":"Không chứa paraben","Solo":"Một"},
            "ids":{"1":"Xoài","2":"mango"}}}}
            """;
        var d = AttributeDictionary.LoadGenerated(Json(json));
        Assert.False(d.TryTranslate(5, "Mango", out _));
        Assert.False(d.TryTranslate(5, "MANGO", out _));
        Assert.True(d.TryTranslateById(5, 1, out var xoai));
        Assert.Equal("Xoài", xoai);
        Assert.True(d.TryTranslate(5, "paraben-free", out var pf)); // hai khoá cùng VN → không xung đột
        Assert.Equal("Không chứa paraben", pf);
        Assert.True(d.TryTranslate(5, "Solo", out _));
    }

    [Fact]
    public void Merge_thu_tu_cap_tay_roi_luat_mau_tay_roi_cap_file_sinh()
    {
        var hand = AttributeDictionary.Load(Json("""{"attributes":{"1":{"values":{"A":"a-tay"}}},"patterns":[{"attrIds":[],"match":"^(\\d+) Months?$","replace":"$1 tháng"}]}"""));
        var tree = AttributeDictionary.LoadGenerated(Json("""{"attributes":{"1":{"values":{"18 Months":"18 Months","A":"a-sinh","B":"b-sinh"}}}}"""));
        var d = AttributeDictionary.Merge(hand, tree);

        Assert.True(d.TryTranslate(1, "18 Months", out var months, out var monthsTree));
        Assert.Equal("18 tháng", months);   // luật mẫu gõ tay thắng cặp "18 Months" → "18 Months" của file sinh
        Assert.False(monthsTree);
        Assert.True(d.TryTranslate(1, "a", out var a, out var aTree));
        Assert.Equal("a-tay", a);
        Assert.False(aTree);
        Assert.True(d.TryTranslate(1, "B", out var b, out var bTree));
        Assert.Equal("b-sinh", b);
        Assert.True(bTree);
    }

    [Theory]
    [InlineData(100134, "Sheepskin")]            // file sinh: "nan"
    [InlineData(100249, "Water Chesnut")]
    [InlineData(100249, "Mango")]                // "Mango" → "Xoài" và "mango" → "mango": xung đột khoá hoa thường
    [InlineData(100249, "mango")]
    [InlineData(100133, "Paraben-Free")]
    [InlineData(100037, "Europe & America")]     // Shopee đặt tên VN sai "Nhật Bản"
    public void Du_lieu_that_cua_file_sinh_khong_dich_cac_khoa_xau(long attrId, string en)
    {
        Assert.False(AttributeDictionary.Default.TryTranslate(attrId, en, out _));
    }

    [Theory]
    [InlineData(100134, 2100)]   // "nan"
    [InlineData(100249, 200)]
    [InlineData(100037, 175)]    // Europe & America
    public void Du_lieu_that_cua_file_sinh_khong_tra_value_id_xau(long attrId, long valId)
    {
        Assert.False(AttributeDictionary.Default.TryTranslateById(attrId, valId, out _));
    }

    [Theory]
    [InlineData(100037, "UK", "Anh")]            // chung tên VN với England nhưng cùng nghĩa → còn
    [InlineData(100037, "England", "Anh")]
    [InlineData(100037, "Japan", "Nhật Bản")]
    public void Xuat_xu_chi_loai_dich_danh_Europe_America(long attrId, string en, string vn)
    {
        Assert.True(AttributeDictionary.Default.TryTranslate(attrId, en, out var got));
        Assert.Equal(vn, got);
        Assert.True(AttributeDictionary.Default.TryTranslateById(100037, 1, out var id1));
        Assert.Equal("Nhật Bản", id1);
        Assert.True(AttributeDictionary.Default.TryTranslateById(100037, 142, out var id142));
        Assert.Equal("Anh", id142);
        Assert.True(AttributeDictionary.Default.TryTranslateById(100037, 167, out var id167));
        Assert.Equal("Anh", id167);
    }

    [Fact]
    public void Mac_dinh_luat_mau_tay_thang_cap_18_Months_cua_file_sinh()
    {
        Assert.True(AttributeDictionary.Default.TryTranslate(100010, "18 Months", out var vn, out var fromTree));
        Assert.Equal("18 tháng", vn);
        Assert.False(fromTree);
        Assert.True(AttributeDictionary.Default.TryTranslate(100134, "Linen", out _, out var linenTree));
        Assert.True(linenTree);
    }

    [Fact]
    public void Value_id_khong_phai_so_thi_nem()
    {
        Assert.Throws<FormatException>(() => AttributeDictionary.Load(new MemoryStream(
            Encoding.UTF8.GetBytes("""{"attributes":{"1":{"ids":{"abc":"x"}}}}"""))));
    }

    [Theory]
    [InlineData(100022, "Kids")]
    [InlineData(100169, "Casual, Elegant")] // nhiều phần: mapper tự tách
    [InlineData(999999, "Female")]          // khoá theo mã thuộc tính
    [InlineData(100121, "Forever")]
    public void Chua_co_thi_false(long attrId, string en)
    {
        Assert.False(AttributeDictionary.Default.TryTranslate(attrId, en, out _));
    }

    [Fact]
    public void Nap_tu_JSON_bo_sung_va_sai_dang_thi_nem()
    {
        var json = """{"attributes":{"100245":{"values":{"Business":"Doanh nhân"}}},"patterns":[{"attrIds":[100121],"match":"^(\\d+) Years?$","replace":"$1 năm"}]}""";
        var d = AttributeDictionary.Load(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        Assert.True(d.TryTranslate(100245, "business", out var b));
        Assert.Equal("Doanh nhân", b);
        Assert.True(d.TryTranslate(100121, "5 Years", out var y));
        Assert.Equal("5 năm", y);
        Assert.False(d.TryTranslate(100000, "5 Years", out _));

        Assert.Throws<FormatException>(() =>
            AttributeDictionary.Load(new MemoryStream(Encoding.UTF8.GetBytes("""{"attributes":{"abc":{}}}"""))));
    }
}
