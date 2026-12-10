using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Shopee.TestSupport;

/// <summary>
/// Quét TĨNH các file XAML của một module: mọi <c>{StaticResource X}</c> / <c>{DynamicResource X}</c> / <c>ResourceKey=X</c> phải tra được trong
/// tập từ điển module nhận lúc chạy TRONG Suite. Mô hình (khớp WPF):
/// <list type="bullet">
/// <item><b>StaticResource</b> trong file BAML (UserControl/Window/Dictionary) được giải ngay lúc InitializeComponent, khi view CHƯA gắn vào cây →
/// chỉ thấy: Application (App.xaml + dictionary nó merge) + chính file đó (x:Key trong file + dictionary file merge). KHÔNG thấy resource của view cha.</item>
/// <item><b>DynamicResource</b> giải lúc chạy theo cây → thêm resource của file cha (tab) + styles của module, trừ khi root là Window (cửa sổ riêng, không có cha).</item>
/// </list>
/// </summary>
internal static class XamlResourceKeyScanner
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly Regex Use = new(@"\{\s*(StaticResource|DynamicResource)\s+(?:ResourceKey\s*=\s*)?([^\s,}{]+)\s*[,}]", RegexOptions.Compiled);

    public sealed record Missing(string File, string Kind, string Key);

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShopeeTools.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Không thấy ShopeeTools.sln phía trên " + AppContext.BaseDirectory);
    }

    /// <summary>Thư mục dự án theo tên assembly trong URI pack (chỉ những assembly của repo mà XAML trỏ tới).</summary>
    private static string? AssemblyDir(string assembly) => assembly switch
    {
        "ShopeeWorkspace" => Path.Combine(RepoRoot(), "app", "Harvest", "Shopee.Workspace"),
        "Shopee.ProductMan" => Path.Combine(RepoRoot(), "app", "ProductMan", "Shopee.ProductMan"),
        "ShopeeSuite" => Path.Combine(RepoRoot(), "app", "Shopee.App"),
        _ => null,
    };

    private static string? ResolveSource(string source, string fromFile)
    {
        if (source.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
        {
            var m = Regex.Match(source, @"pack://application:,,,/(?<asm>[^;/]+);component/(?<path>.+)$", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            var dir = AssemblyDir(m.Groups["asm"].Value);
            return dir is null ? null : Path.GetFullPath(Path.Combine(dir, m.Groups["path"].Value));
        }
        if (source.StartsWith('/')) return null;
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(fromFile)!, source));
    }

    /// <summary>Mọi x:Key khai trong file + trong các dictionary nó merge (đệ quy).</summary>
    public static HashSet<string> DefinedKeys(string file) => DefinedKeys(file, []);

    private static HashSet<string> DefinedKeys(string file, HashSet<string> visiting)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(file) || !visiting.Add(file)) return keys;
        var doc = XDocument.Load(file);
        foreach (var e in doc.Descendants())
        {
            if (e.Attribute(X + "Key") is { } k) keys.Add(k.Value);
            if (e.Name.LocalName == "ResourceDictionary" && e.Attribute("Source") is { } s && ResolveSource(s.Value, file) is { } target)
                keys.UnionWith(DefinedKeys(target, visiting));
        }
        return keys;
    }

    /// <summary>Key mà Application của Suite cung cấp (App.xaml + Theme + Icons + ...).</summary>
    public static HashSet<string> AppKeys() => DefinedKeys(Path.Combine(AssemblyDir("ShopeeSuite")!, "App.xaml"));

    private static bool IsWindow(string file) => XDocument.Load(file).Root?.Name.LocalName == "Window";

    /// <summary>
    /// Trả về mọi key tra không ra. <paramref name="inheritedByChildren"/> = file cha (tab) + styles module mà DynamicResource của view con thấy được qua cây.
    /// File trong <paramref name="skip"/> (theme cũ của exe, không nạp trong Suite) bị bỏ qua.
    /// </summary>
    public static List<Missing> Scan(string moduleDir, IEnumerable<string> inheritedByChildren, IEnumerable<string> skip)
    {
        var app = AppKeys();
        var inherited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in inheritedByChildren) inherited.UnionWith(DefinedKeys(f));
        var skipSet = new HashSet<string>(skip.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var result = new List<Missing>();

        foreach (var file in Directory.EnumerateFiles(moduleDir, "*.xaml", SearchOption.AllDirectories))
        {
            var rel = file.Substring(moduleDir.Length);
            if (rel.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || rel.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            if (skipSet.Contains(Path.GetFullPath(file))) continue;

            var own = DefinedKeys(file);
            var window = IsWindow(file);
            var doc = XDocument.Load(file);
            var values = doc.Descendants().SelectMany(e => e.Attributes().Select(a => a.Value)
                .Concat(e.Nodes().OfType<XText>().Select(t => t.Value)));
            foreach (var value in values)
                foreach (Match m in Use.Matches(value))
                {
                    var kind = m.Groups[1].Value;
                    var key = m.Groups[2].Value;
                    var ok = app.Contains(key) || own.Contains(key)
                             || (kind == "DynamicResource" && !window && inherited.Contains(key));
                    if (!ok) result.Add(new Missing(Path.GetRelativePath(RepoRoot(), file), kind, key));
                }
        }
        return result.Distinct().OrderBy(m => m.File).ThenBy(m => m.Key).ToList();
    }
}
