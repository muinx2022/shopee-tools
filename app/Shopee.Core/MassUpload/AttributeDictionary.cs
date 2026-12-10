using System.Text.RegularExpressions;

namespace Shopee.Core.MassUpload;

/// <summary>
/// Từ điển (mã thuộc tính, giá trị tiếng Anh của <c>get_pc</c>) → giá trị tiếng Việt của bản mẫu nâng cao. JSON trả giá trị
/// EN (<c>Female</c>, <c>Elegant</c>) còn bản mẫu cần tên VN (<c>Nữ</c>, <c>Thanh lịch</c>) — plan "Kết quả GĐ0".
/// So khoá không phân biệt hoa thường. Bản mặc định gộp hai nguồn: <c>AttributeDictionary.json</c> (gõ tay: cặp EN → VN và luật
/// mẫu vd <c>"N Months"</c> → <c>"N tháng"</c>) và <c>AttributeTree.vi.json</c> (file sinh từ <c>get_attribute_tree</c> của
/// Shopee: cặp EN → VN và value_id → VN theo mã thuộc tính, đã lọc rác khi nạp, xem <see cref="LoadGenerated"/>).
/// Tra theo chữ EN (<see cref="TryTranslate(long, string, out string)"/>): cặp gõ tay → luật mẫu gõ tay → cặp file sinh. Tra theo
/// value_id (<see cref="TryTranslateById(long, long, out string)"/>): file gõ tay không có <c>ids</c> nên thực tế là file sinh;
/// mapper cho giá trị MỘT phần có val_id dùng kết quả này TRƯỚC cặp gõ tay (val_id thắng). Nguồn của kết quả (<c>fromTree</c>)
/// được báo ra để mapper kiểm thêm với danh sách của mẫu.
/// </summary>
public sealed class AttributeDictionary
{
    private const string ResourceName = "Shopee.Core.MassUpload.AttributeDictionary.json";
    private const string TreeResourceName = "Shopee.Core.MassUpload.AttributeTree.vi.json";

    private const long OriginAttrId = 100037;

    // Shopee đặt tên VN SAI cho value_id 175 "Europe & America" của Xuất xứ: ra "Nhật Bản" (trùng value_id 1 "Japan"), nên loại đích
    // danh khỏi file sinh (cả value_id lẫn khoá EN). Các cặp trùng tên VN khác (142 England / 167 UK → "Anh") là cùng nghĩa, giữ.
    private const long WrongOriginValueId = 175;
    private const string WrongOriginEn = "Europe & America";

    private static readonly HashSet<string> JunkNames = new(StringComparer.OrdinalIgnoreCase) { "nan", "null", "undefined" };

    private static readonly Lazy<AttributeDictionary> LazyDefault = new(LoadEmbedded);

    /// <summary>Một nguồn dữ liệu: cặp EN, value_id, luật mẫu; <see cref="Generated"/> = file sinh từ get_attribute_tree.</summary>
    private sealed record Source(Dictionary<long, Dictionary<string, string>> Values,
        Dictionary<long, Dictionary<long, string>> Ids, List<(HashSet<long> AttrIds, Regex Match, string Replace)> Patterns,
        bool Generated);

    // Nguồn đứng trước THẮNG; trong một nguồn: cặp cố định trước, rồi tới luật mẫu.
    private readonly List<Source> _sources;

    /// <summary>Từ điển gieo sẵn (file JSON nhúng).</summary>
    public static AttributeDictionary Default => LazyDefault.Value;

    /// <summary>Từ điển rỗng (mọi giá trị đều "chưa dịch được").</summary>
    public static AttributeDictionary Empty { get; } = new([]);

    private AttributeDictionary(List<Source> sources) => _sources = sources;

    /// <summary>Dịch MỘT giá trị (không tách ", "). Cặp cố định trước, rồi tới luật mẫu.</summary>
    public bool TryTranslate(long attrId, string englishValue, out string vietnamese) =>
        TryTranslate(attrId, englishValue, out vietnamese, out _);

    /// <summary>Như trên; <paramref name="fromTree"/> = kết quả lấy từ file sinh (<see cref="LoadGenerated"/>) chứ không phải từ cặp
    /// / luật mẫu gõ tay.</summary>
    public bool TryTranslate(long attrId, string englishValue, out string vietnamese, out bool fromTree)
    {
        var key = (englishValue ?? "").Trim();
        vietnamese = "";
        fromTree = false;
        if (key.Length == 0) return false;
        foreach (var s in _sources)
        {
            if (s.Values.TryGetValue(attrId, out var map) && map.TryGetValue(key, out var vn))
            {
                vietnamese = vn;
                fromTree = s.Generated;
                return true;
            }
            foreach (var (ids, match, replace) in s.Patterns)
            {
                if (ids.Count > 0 && !ids.Contains(attrId)) continue;
                if (!match.IsMatch(key)) continue;
                vietnamese = match.Replace(key, replace);
                fromTree = s.Generated;
                return true;
            }
        }
        return false;
    }

    /// <summary>Tra giá trị VN theo value_id (<c>val_id</c> của get_pc trùng value_id của cây thuộc tính). Chỉ có khi từ điển
    /// nạp từ file có <c>ids</c> (<c>AttributeTree.vi.json</c>).</summary>
    public bool TryTranslateById(long attrId, long valId, out string vietnamese) =>
        TryTranslateById(attrId, valId, out vietnamese, out _);

    /// <summary>Như trên; <paramref name="fromTree"/> như ở <see cref="TryTranslate(long, string, out string, out bool)"/>.</summary>
    public bool TryTranslateById(long attrId, long valId, out string vietnamese, out bool fromTree)
    {
        vietnamese = "";
        fromTree = false;
        if (valId == 0) return false;
        foreach (var s in _sources)
            if (s.Ids.TryGetValue(attrId, out var map) && map.TryGetValue(valId, out var vn))
            {
                vietnamese = vn;
                fromTree = s.Generated;
                return true;
            }
        return false;
    }

    /// <summary>Gộp hai từ điển: cặp EN → VN và value_id → VN của <paramref name="preferred"/> THẮNG khi trùng khoá (cùng mã
    /// thuộc tính + cùng EN không phân biệt hoa thường, hoặc cùng value_id); phần còn lại lấy thêm từ
    /// <paramref name="supplement"/>. Luật mẫu chỉ lấy của <paramref name="preferred"/>, và chạy TRƯỚC cặp của
    /// <paramref name="supplement"/> ("18 Months" → "18 tháng" thắng cặp "18 Months" → "18 Months" của file sinh).</summary>
    public static AttributeDictionary Merge(AttributeDictionary preferred, AttributeDictionary supplement) =>
        new(preferred._sources.Concat(supplement._sources.Select(s => s with { Patterns = [] })).ToList());

    /// <summary>Nạp từ JSON dạng <c>{"attributes":{"&lt;id&gt;":{"values":{"EN":"VN"},"ids":{"&lt;value_id&gt;":"VN"}}},
    /// "patterns":[{"attrIds":[],"match":"regex","replace":"…"}]}</c> (<c>ids</c> và <c>patterns</c> không bắt buộc, trường
    /// khác bị bỏ qua). Nạp nguyên văn, không lọc. NÉM <see cref="FormatException"/> khi sai dạng.</summary>
    public static AttributeDictionary Load(Stream json) => new([Parse(json, generated: false)]);

    /// <summary>Nạp file sinh từ <c>get_attribute_tree</c> (cùng dạng như <see cref="Load"/>) và lọc bớt dữ liệu xấu: bỏ giá trị VN rỗng
    /// hoặc rác ("nan", "null", "undefined") ở cả <c>values</c> lẫn <c>ids</c>; gộp khoảng trắng thừa trong VN; ở thuộc tính 100037 bỏ đích danh
    /// value_id 175 và khoá EN "Europe &amp; America" (Shopee đặt tên VN sai "Nhật Bản"); hai khoá EN chỉ khác hoa thường mà VN khác nhau thì bỏ cả hai khỏi
    /// <c>values</c> (vẫn giữ ở <c>ids</c>). Kết quả tra được đánh dấu <c>fromTree</c>.</summary>
    public static AttributeDictionary LoadGenerated(Stream json) => new([Parse(json, generated: true)]);

    private static string? CleanGenerated(string vn)
    {
        var s = Regex.Replace(vn.Trim(), @"\s+", " ");
        return s.Length == 0 || JunkNames.Contains(s) ? null : s;
    }

    private static Source Parse(Stream json, bool generated)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var values = new Dictionary<long, Dictionary<string, string>>();
            var idMaps = new Dictionary<long, Dictionary<long, string>>();
            if (doc.RootElement.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
                foreach (var a in attrs.EnumerateObject())
                {
                    if (!long.TryParse(a.Name, out var id)) throw new FormatException("mã thuộc tính không phải số: " + a.Name);
                    var pairs = new List<(string En, string Vn)>();
                    if (a.Value.TryGetProperty("values", out var vs) && vs.ValueKind == JsonValueKind.Object)
                        foreach (var v in vs.EnumerateObject())
                            pairs.Add((v.Name.Trim(), v.Value.GetString() ?? throw new FormatException($"giá trị rỗng ở {a.Name}/{v.Name}")));
                    var byId = new List<(long ValId, string Vn)>();
                    if (a.Value.TryGetProperty("ids", out var idMap) && idMap.ValueKind == JsonValueKind.Object)
                        foreach (var v in idMap.EnumerateObject())
                        {
                            if (!long.TryParse(v.Name, out var valId)) throw new FormatException($"value_id không phải số: {a.Name}/{v.Name}");
                            byId.Add((valId, v.Value.GetString() ?? throw new FormatException($"giá trị rỗng ở {a.Name}/{v.Name}")));
                        }
                    if (generated) (pairs, byId) = Sanitize(id, pairs, byId);

                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (en, vn) in pairs) map[en] = vn;
                    values[id] = map;
                    if (idMap.ValueKind == JsonValueKind.Object) idMaps[id] = byId.ToDictionary(x => x.ValId, x => x.Vn);
                }

            var patterns = new List<(HashSet<long>, Regex, string)>();
            if (doc.RootElement.TryGetProperty("patterns", out var ps) && ps.ValueKind == JsonValueKind.Array)
                foreach (var p in ps.EnumerateArray())
                {
                    var ids = new HashSet<long>();
                    if (p.TryGetProperty("attrIds", out var ai) && ai.ValueKind == JsonValueKind.Array)
                        foreach (var x in ai.EnumerateArray()) ids.Add(x.GetInt64());
                    var match = p.GetProperty("match").GetString() ?? throw new FormatException("luật mẫu thiếu match");
                    var replace = p.GetProperty("replace").GetString() ?? throw new FormatException("luật mẫu thiếu replace");
                    patterns.Add((ids, new Regex(match, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                        TimeSpan.FromMilliseconds(200)), replace));
                }
            return new Source(values, idMaps, patterns, generated);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            throw new FormatException("Từ điển thuộc tính sai dạng: " + ex.Message, ex);
        }
    }

    /// <summary>Lọc dữ liệu xấu của file sinh cho MỘT thuộc tính (xem <see cref="LoadGenerated"/>).</summary>
    private static (List<(string En, string Vn)>, List<(long ValId, string Vn)>) Sanitize(long attrId,
        List<(string En, string Vn)> pairs, List<(long ValId, string Vn)> byId)
    {
        var cleanPairs = pairs.Select(p => (p.En, Vn: CleanGenerated(p.Vn))).Where(p => p.Vn is not null)
            .Select(p => (p.En, Vn: p.Vn!)).ToList();
        var cleanIds = byId.Select(p => (p.ValId, Vn: CleanGenerated(p.Vn))).Where(p => p.Vn is not null)
            .Select(p => (p.ValId, Vn: p.Vn!)).ToList();

        if (attrId == OriginAttrId)
        {
            cleanIds = cleanIds.Where(p => p.ValId != WrongOriginValueId).ToList();
            cleanPairs = cleanPairs.Where(p => !string.Equals(p.En, WrongOriginEn, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        // Hai khoá EN chỉ khác hoa thường mà VN khác nhau: không biết cái nào đúng → bỏ cả hai khỏi bảng EN.
        var conflicting = cleanPairs.GroupBy(p => p.En, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(p => p.Vn).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        cleanPairs = cleanPairs.Where(p => !conflicting.Contains(p.En)).ToList();
        return (cleanPairs, cleanIds);
    }

    private static AttributeDictionary LoadEmbedded() =>
        Merge(LoadResource(ResourceName, generated: false), LoadResource(TreeResourceName, generated: true));

    private static AttributeDictionary LoadResource(string name, bool generated)
    {
        using var s = typeof(AttributeDictionary).Assembly.GetManifestResourceStream(name)
                      ?? throw new InvalidOperationException("Thiếu tài nguyên nhúng " + name);
        return generated ? LoadGenerated(s) : Load(s);
    }
}
