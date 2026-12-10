using Microsoft.Data.Sqlite;
using Shopee.Core.Infrastructure;

namespace Shopee.Core.Accounts;

// ═══════════════════════════════════════════════════════════════════════════════
//  Kho tài khoản + proxy RIÊNG của Harvest (harvest\accounts.json) + nhập MỘT LẦN từ DB ShopeeBackend cũ
// ═══════════════════════════════════════════════════════════════════════════════

/// <summary>Một dòng từ bảng Accounts trong DB ShopeeBackend cũ (chỉ dùng khi nhập một lần).</summary>
internal sealed class DbAccountRow
{
    public string Id { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string Cookie { get; set; } = "";
    public string ProfileName { get; set; } = "";
    public string Status { get; set; } = "";
}

/// <summary>Một dòng từ bảng Proxies trong DB ShopeeBackend cũ.</summary>
internal sealed class DbProxyRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
}

/// <summary>Overlay cũ của app Harvest (<c>shared\accounts-overlay.json</c>), theo Id tài khoản — chỉ ĐỌC khi nhập một lần.</summary>
internal sealed class AccountOverlayEntry
{
    public string Label { get; set; } = "";
    public string KiotProxyKey { get; set; } = "";
    public string Region { get; set; } = "random";
    public string ProxyType { get; set; } = "http";
    public string ManualProxy { get; set; } = "";
    public bool RequireProxy { get; set; } = true;
    public bool OpenWithShopeeAccount { get; set; } = true;
    public string ProfileRelativePath { get; set; } = "";
    public bool Disabled { get; set; }
    public string? LastError { get; set; }
    public string? CaptchaUrl { get; set; }
    public long LastUsedTick { get; set; }
}

internal sealed class AccountOverlayFile
{
    public Dictionary<string, AccountOverlayEntry> Accounts { get; set; } = new();
}

/// <summary>Nội dung <c>harvest\accounts.json</c>.</summary>
internal sealed class HarvestAccountsFile
{
    public int Version { get; set; } = 1;
    public List<ShopeeAccount> Accounts { get; set; } = [];
    public List<string> Proxies { get; set; } = [];
}

/// <summary>Hàm thuần chuyển dòng DB cũ → <see cref="ShopeeAccount"/> (test được không cần I/O).</summary>
internal static class ShopeeBackendDbFuncs
{
    /// <summary>"user|pass" / "user|pass|.shopee.vn=SPC_F=…" từ username, password, cookie thô của DB.</summary>
    public static string BuildLoginLine(string user, string pass, string cookie)
    {
        user = (user ?? "").Trim();
        pass = (pass ?? "").Trim();
        cookie = (cookie ?? "").Trim();

        if (string.IsNullOrEmpty(cookie))
            return $"{user}|{pass}";
        if (cookie.StartsWith(".shopee.vn=", StringComparison.OrdinalIgnoreCase))
            return $"{user}|{pass}|{cookie}";
        if (cookie.StartsWith("SPC_F=", StringComparison.OrdinalIgnoreCase))
            return $"{user}|{pass}|.shopee.vn={cookie}";
        return $"{user}|{pass}|.shopee.vn=SPC_F={cookie}";
    }

    /// <summary>Dòng DB + overlay → danh sách tài khoản (GIỮ NGUYÊN Id). Bỏ dòng Username rỗng; chưa có overlay → mặc định.</summary>
    public static List<ShopeeAccount> Compose(IEnumerable<DbAccountRow> dbRows, Dictionary<string, AccountOverlayEntry> overlay)
    {
        var result = new List<ShopeeAccount>();
        foreach (var row in dbRows)
        {
            if (string.IsNullOrWhiteSpace(row.Username)) continue;

            overlay.TryGetValue(row.Id, out var ov);
            result.Add(new ShopeeAccount
            {
                Id = row.Id,
                ShopeeAccountLogin = BuildLoginLine(row.Username, row.Password, row.Cookie),
                Label = ov?.Label is { Length: > 0 } l ? l : row.Username,
                KiotProxyKey = ov?.KiotProxyKey ?? "",
                Region = ov?.Region ?? "random",
                ProxyType = ov?.ProxyType ?? "http",
                ManualProxy = ov?.ManualProxy ?? "",
                RequireProxy = ov?.RequireProxy ?? true,
                OpenWithShopeeAccount = ov?.OpenWithShopeeAccount ?? true,
                ProfileRelativePath = ov?.ProfileRelativePath is { Length: > 0 } p ? p : $"profiles/{row.Id}",
                Disabled = ov?.Disabled ?? false,
                LastError = ov?.LastError,
                CaptchaUrl = ov?.CaptchaUrl,
                LastUsedTick = ov?.LastUsedTick ?? 0,
            });
        }
        return result;
    }
}

/// <summary>
/// Kho tài khoản + proxy của Harvest: MỘT file JSON <c>&lt;WorkspaceRoot&gt;\harvest\accounts.json</c>, ghi nguyên tử.
/// <see cref="AccountStore"/> và <see cref="Shopee.Core.Proxy.KiotProxyPoolStore"/> dùng CHUNG một repo (mỗi bên ghi
/// phần của mình, phần kia giữ nguyên trong bộ nhớ repo).
/// <para>Lần chạy ĐẦU (file chưa có) mà tìm thấy <c>shopee_data.db</c> của ShopeeBackend cũ → NHẬP MỘT LẦN: chỉ ĐỌC db
/// (mở ReadOnly, không bao giờ ghi), giữ nguyên Id (để overlay/profile/tiến độ theo Id vẫn khớp), áp overlay cũ
/// <c>shared\accounts-overlay.json</c> (chỉ đọc). Sau đó không đụng DB nữa.</para>
/// </summary>
internal sealed class HarvestAccountRepo
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static readonly Lazy<HarvestAccountRepo> _shared = new(() => new HarvestAccountRepo());
    public static HarvestAccountRepo Shared => _shared.Value;

    private readonly string _filePath;
    private readonly string _legacyDbPath;
    private readonly string _legacyOverlayPath;
    private readonly object _lock = new();
    private HarvestAccountsFile _data = new();

    /// <summary>Lý do lần nạp gần nhất hỏng (file có nhưng đọc không được) — null = ổn. Hỏng thì KHÔNG ghi đè file.</summary>
    public string? LoadError { get; private set; }

    /// <summary>Lần nạp gần nhất vừa nhập từ DB cũ (cho log/thông báo).</summary>
    public bool ImportedFromLegacy { get; private set; }

    /// <summary>Lần nhập MỘT LẦN từ DB ShopeeBackend / overlay cũ hỏng hoặc chưa đủ (khoá DB, thiếu bảng, đổi schema, overlay không đọc được…): lý do + gợi ý. null = ổn.
    /// KHÁC <see cref="LoadError"/>: kho vẫn GHI ĐƯỢC (rỗng hoặc phần đọc được) — người dùng nhập tay hoặc bấm "Nhập lại". Dữ liệu nhập dở KHÔNG được ghi ra file
    /// (nên lần mở sau còn tự thử lại); sửa tay lần đầu ghi file ra và kho coi như đã dùng (hết nhập lại, tránh ghi đè).</summary>
    public string? ImportNotice { get; private set; }

    /// <summary>Còn nhập lại được từ DB cũ: kho CHƯA có file <c>accounts.json</c> (chưa ai lưu gì), file không hỏng và <c>shopee_data.db</c> còn đó.</summary>
    public bool CanReimport { get { lock (_lock) return LoadError is null && !File.Exists(_filePath) && File.Exists(_legacyDbPath); } }

    /// <summary>Bắn sau <see cref="Reimport"/> xong (kho vừa đổi nội dung) — <see cref="AccountStore"/> / <see cref="Shopee.Core.Proxy.KiotProxyPoolStore"/> nạp lại bộ nhớ đệm. Bắn NGOÀI khoá.</summary>
    public event Action? Reimported;

    public HarvestAccountRepo(string? filePath = null, string? legacyDbPath = null, string? legacyOverlayPath = null)
    {
        _filePath = filePath ?? Path.Combine(SuitePaths.WorkspaceModuleDir("harvest"), "accounts.json");
        _legacyDbPath = legacyDbPath ?? SuitePaths.ShopeeBackendDbPath;
        _legacyOverlayPath = legacyOverlayPath ?? Path.Combine(SuitePaths.WorkspaceModuleDir("shared"), "accounts-overlay.json");
        Reload();
    }

    public string FilePath => _filePath;

    /// <summary>Nạp lại từ file (hoặc nhập một lần nếu file chưa có).</summary>
    public void Reload()
    {
        lock (_lock)
        {
            LoadError = null;
            ImportedFromLegacy = false;
            ImportNotice = null;
            if (File.Exists(_filePath))
            {
                var loaded = JsonAtomicFile.TryLoad<HarvestAccountsFile>(_filePath, JsonOpts);
                if (loaded is null) { LoadError = $"Không đọc được {_filePath} (file hỏng?)."; _data = new(); return; }
                loaded.Accounts ??= [];
                loaded.Proxies ??= [];
                foreach (var a in loaded.Accounts) a.EnsureProfilePath();
                _data = loaded;
                return;
            }

            _data = new();
            if (!File.Exists(_legacyDbPath)) return;   // máy mới: bắt đầu rỗng
            ImportLegacyLocked();
        }
    }

    /// <summary>Nhập lại từ <c>shopee_data.db</c> + overlay cũ — CHỈ khi kho chưa có file (<see cref="CanReimport"/>): chưa ai lưu gì thì không có gì để ghi đè. Trả (đã nhập đủ?, câu báo).</summary>
    public (bool Ok, string Message) Reimport()
    {
        (bool, string) result;
        lock (_lock)
        {
            if (LoadError is not null) return (false, "Kho đang bị khoá (file hỏng) — không nhập lại.");
            if (File.Exists(_filePath)) return (false, "Kho đã có dữ liệu đã lưu — không nhập lại để khỏi ghi đè phần đã sửa.");
            if (!File.Exists(_legacyDbPath)) return (false, $"Không thấy {_legacyDbPath}.");
            ImportNotice = null;
            ImportedFromLegacy = false;
            _data = new();
            ImportLegacyLocked();
            result = ImportNotice is null
                ? (true, $"Đã nhập {_data.Accounts.Count} tài khoản + {_data.Proxies.Count} proxy từ ShopeeBackend.")
                : (false, ImportNotice);
        }
        try { Reimported?.Invoke(); } catch { /* người nghe hỏng */ }
        return result;
    }

    /// <summary>Nhập MỘT LẦN, đọc từng phần ĐỘC LẬP (tài khoản / proxy / overlay): phần nào hỏng thì ghi vào <see cref="ImportNotice"/> và bỏ RIÊNG phần đó. Chỉ khi đọc ĐỦ mới ghi
    /// file (từ đó kho là của người dùng). Nhập dở giữ trong bộ nhớ, KHÔNG ghi file → lần mở sau tự thử lại. Gọi trong khoá; không ném.</summary>
    private void ImportLegacyLocked()
    {
        var issues = new List<string>();
        var overlay = ReadLegacyOverlay(out var overlayIssue);
        if (overlayIssue is not null) issues.Add($"không đọc được {Path.GetFileName(_legacyOverlayPath)} ({overlayIssue}) — nhãn, key Kiot, cờ Tắt của tài khoản sẽ không có");

        List<ShopeeAccount>? accounts = null;
        try
        {
            accounts = ShopeeBackendDbFuncs.Compose(ReadAccountRows(), overlay);
            foreach (var a in accounts) a.EnsureProfilePath();
        }
        catch (Exception ex) { issues.Add($"không đọc được tài khoản ({ex.Message})"); }

        List<string>? proxies = null;
        try
        {
            proxies = ReadProxyRows()
                .Where(r => !string.Equals(r.Id, "none", StringComparison.OrdinalIgnoreCase) && r.Address.Length > 0)
                .Select(r => r.Address)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) { issues.Add($"không đọc được proxy ({ex.Message})"); }

        _data = new HarvestAccountsFile { Accounts = accounts ?? [], Proxies = proxies ?? [] };
        ImportedFromLegacy = accounts is not null || proxies is not null;
        if (issues.Count > 0)
        {
            ImportNotice = (accounts is null && proxies is null ? "Không nhập được tài khoản từ ShopeeBackend: " : "Chỉ nhập được một phần từ ShopeeBackend: ")
                           + string.Join("; ", issues) + " — nhập tay hoặc bấm Nhập lại.";
            return;
        }
        if (!JsonAtomicFile.Save(_filePath, _data, JsonOpts))
            ImportNotice = $"Nhập xong từ ShopeeBackend nhưng chưa ghi được {_filePath} — kiểm quyền thư mục rồi bấm Nhập lại (bộ nhớ vẫn dùng được).";
    }

    public List<ShopeeAccount> GetAccounts() { lock (_lock) return _data.Accounts.Select(Clone).ToList(); }
    public List<string> GetProxies() { lock (_lock) return [.. _data.Proxies]; }

    /// <summary>Ghi danh sách tài khoản (proxy giữ nguyên). false = không ghi được / lần nạp hỏng.</summary>
    public bool SaveAccounts(IReadOnlyList<ShopeeAccount> accounts)
    {
        lock (_lock)
        {
            if (LoadError is not null) return false;
            var prev = _data.Accounts;
            _data.Accounts = accounts.Select(Clone).ToList();
            if (JsonAtomicFile.Save(_filePath, _data, JsonOpts)) { ImportNotice = null; return true; }
            _data.Accounts = prev;
            return false;
        }
    }

    public bool SaveProxies(IReadOnlyList<string> proxies)
    {
        lock (_lock)
        {
            if (LoadError is not null) return false;
            var prev = _data.Proxies;
            _data.Proxies = [.. proxies];
            if (JsonAtomicFile.Save(_filePath, _data, JsonOpts)) { ImportNotice = null; return true; }
            _data.Proxies = prev;
            return false;
        }
    }

    private static ShopeeAccount Clone(ShopeeAccount a) => new()
    {
        Id = a.Id, Label = a.Label, ShopeeAccountLogin = a.ShopeeAccountLogin, OpenWithShopeeAccount = a.OpenWithShopeeAccount,
        KiotProxyKey = a.KiotProxyKey, Region = a.Region, ProxyType = a.ProxyType, ManualProxy = a.ManualProxy,
        RequireProxy = a.RequireProxy, ProfileRelativePath = a.ProfileRelativePath, Disabled = a.Disabled,
        LastError = a.LastError, CaptchaUrl = a.CaptchaUrl, LastUsedTick = a.LastUsedTick, HubOwned = a.HubOwned,
    };

    // ─── Nhập một lần (CHỈ ĐỌC db cũ) ─────────────────────────────────────────

    /// <summary>Overlay cũ: không có file = bình thường (rỗng, không báo); có file mà đọc/parse hỏng → rỗng + <paramref name="issue"/> (người dùng phải biết nhãn/key sẽ mất).</summary>
    private Dictionary<string, AccountOverlayEntry> ReadLegacyOverlay(out string? issue)
    {
        issue = null;
        try
        {
            if (!File.Exists(_legacyOverlayPath)) return new();
            return JsonSerializer.Deserialize<AccountOverlayFile>(File.ReadAllText(_legacyOverlayPath))?.Accounts ?? new();
        }
        catch (Exception ex)
        {
            issue = ex.Message;
            return new();
        }
    }

    private List<DbAccountRow> ReadAccountRows()
    {
        var result = new List<DbAccountRow>();
        using var conn = OpenReadOnly();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Username, Password, Cookie, ProfileName, Status FROM Accounts";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            result.Add(new DbAccountRow
            {
                Id = r.GetString(0),
                Username = r.IsDBNull(1) ? "" : r.GetString(1),
                Password = r.IsDBNull(2) ? "" : r.GetString(2),
                Cookie = r.IsDBNull(3) ? "" : r.GetString(3),
                ProfileName = r.IsDBNull(4) ? "" : r.GetString(4),
                Status = r.IsDBNull(5) ? "" : r.GetString(5),
            });
        }
        return result;
    }

    private List<DbProxyRow> ReadProxyRows()
    {
        var result = new List<DbProxyRow>();
        using var conn = OpenReadOnly();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Address FROM Proxies ORDER BY rowid";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            result.Add(new DbProxyRow
            {
                Id = r.GetString(0),
                Name = r.IsDBNull(1) ? "" : r.GetString(1),
                Address = r.IsDBNull(2) ? "" : r.GetString(2),
            });
        }
        return result;
    }

    /// <summary>Mở db cũ CHỈ ĐỌC — không có đường nào ghi vào shopee_data.db.</summary>
    private SqliteConnection OpenReadOnly()
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _legacyDbPath,
            Mode = SqliteOpenMode.ReadOnly,
            DefaultTimeout = 5,
        }.ToString());
        conn.Open();
        return conn;
    }
}
