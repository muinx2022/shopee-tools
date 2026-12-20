﻿using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Shopee.Core.Accounts;
using Shopee.Core.Infrastructure;

namespace Shopee.Workspace.Tests;

// ═══════════════════════════════════════════════════════════════════════════════
//  BuildLoginLine
// ═══════════════════════════════════════════════════════════════════════════════

public class BuildLoginLineTests
{
    // 1. Cookie rỗng → "user|pass"
    [Fact]
    public void EmptyCookie_ReturnsUserPass()
    {
        var line = ShopeeBackendDbFuncs.BuildLoginLine("alice", "p@ss", "");
        Assert.Equal("alice|p@ss", line);
    }

    // 2. Cookie bắt đầu ".shopee.vn=" → giữ nguyên
    [Fact]
    public void DomainCookie_ReturnsAsIs()
    {
        var line = ShopeeBackendDbFuncs.BuildLoginLine("alice", "p@ss", ".shopee.vn=SPC_F=abc123");
        Assert.Equal("alice|p@ss|.shopee.vn=SPC_F=abc123", line);
    }

    // 3. Cookie bắt đầu "SPC_F=" → bọc domain
    [Fact]
    public void SpcFCookie_WrapsWithDomain()
    {
        var line = ShopeeBackendDbFuncs.BuildLoginLine("alice", "p@ss", "SPC_F=xyz789");
        Assert.Equal("alice|p@ss|.shopee.vn=SPC_F=xyz789", line);
    }

    // 4. Cookie là value thô (không prefix) → bọc domain + SPC_F
    [Fact]
    public void RawValueCookie_WrapsWithDomainAndSpcF()
    {
        var line = ShopeeBackendDbFuncs.BuildLoginLine("alice", "p@ss", "rawvalue");
        Assert.Equal("alice|p@ss|.shopee.vn=SPC_F=rawvalue", line);
    }

    // 5. Trim user/pass/cookie
    [Fact]
    public void Trim_StripsWhitespace()
    {
        var line = ShopeeBackendDbFuncs.BuildLoginLine(" alice ", " p@ss ", "  SPC_F=trim  ");
        Assert.Equal("alice|p@ss|.shopee.vn=SPC_F=trim", line);
    }

    // 6. Cookie có parse được bằng ShopeeAuth.ParseLoginLine, SPC_F khớp
    [Fact]
    public void ValidCookie_ParseableWithCorrectSpcF()
    {
        var line = ShopeeBackendDbFuncs.BuildLoginLine("user1", "pass1", "SPC_F=token99");
        var parsed = ShopeeAuth.ParseLoginLine(line, ShopeeLoginLineOptions.Strict);
        Assert.True(parsed.Ok, $"ParseLoginLine failed: {parsed.Error}");
        Assert.Equal("token99", parsed.SpcF);
    }
}

// ═══════════════════════════════════════════════════════════════════════════════
//  Kho tài khoản + proxy RIÊNG của Harvest (accounts.json) + nhập MỘT LẦN từ shopee_data.db (chỉ đọc)
// ═══════════════════════════════════════════════════════════════════════════════

public class HarvestAccountStoreTests : IDisposable
{
    // Schema đúng của ShopeeBackend (DataManager.cs)
    private const string CreateAccountsTable =
        "CREATE TABLE IF NOT EXISTS Accounts (Id TEXT PRIMARY KEY, Username TEXT, Password TEXT, Cookie TEXT, ProfileName TEXT, Status TEXT)";
    private const string CreateProxiesTable =
        "CREATE TABLE IF NOT EXISTS Proxies (Id TEXT PRIMARY KEY, Name TEXT, Address TEXT)";

    private readonly string _dir;

    public HarvestAccountStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ShopeeWsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string Path_(string name) => Path.Combine(_dir, name);

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>DB giả (bản sao tạm, KHÔNG phải DB thật của máy) có dữ liệu mẫu.</summary>
    private string MakeLegacyDb()
    {
        var db = Path_("legacy.db");
        using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            conn.Open();
            Exec(conn, CreateAccountsTable);
            Exec(conn, CreateProxiesTable);
            Exec(conn, "INSERT INTO Accounts VALUES ('id1','user1','pass1','SPC_F=tok1','profile1','Ready')");
            Exec(conn, "INSERT INTO Accounts VALUES ('id2','user2','pass2','','profile2','Active')");
            Exec(conn, "INSERT INTO Accounts VALUES ('id3','','','','','')");   // Username rỗng → bỏ
            Exec(conn, "INSERT INTO Proxies VALUES ('none','Không proxy','')");
            Exec(conn, "INSERT INTO Proxies VALUES ('g2','Kiot …pty','')");      // Address rỗng → bỏ
            Exec(conn, "INSERT INTO Proxies VALUES ('g3','Kiot …1234','key1234')");
            Exec(conn, "INSERT INTO Proxies VALUES ('g4','Kiot …5678','key5678')");
        }
        SqliteConnection.ClearAllPools();
        return db;
    }

    private static string Hash(string path)
    {
        SqliteConnection.ClearAllPools();
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public void LanDau_NhapMotLan_TuDb_GiuNguyenId_BoDongRong_DbKhongDoi()
    {
        var db = MakeLegacyDb();
        var before = Hash(db);
        var file = Path_("harvest-accounts.json");

        var store = new AccountStore(file, db, Path_("khong-co-overlay.json"));
        Assert.Null(store.LoadError);
        Assert.Equal(["id1", "id2"], store.Accounts.Select(a => a.Id));          // id3 (Username rỗng) bị bỏ, Id giữ nguyên
        Assert.Equal("user1", store.Find("id1")!.Username);
        Assert.True(File.Exists(file));                                           // đã ghi kho riêng

        var pool = new Shopee.Core.Proxy.KiotProxyPoolStore(file);
        Assert.Equal(["key1234", "key5678"], pool.Keys);                          // 'none' + địa chỉ rỗng bị bỏ

        Assert.Equal(before, Hash(db));                                           // DB cũ KHÔNG bị ghi
    }

    [Fact]
    public void LanSau_DocKhoRieng_KhongDocLaiDb_KhiXoaTrongKhoDbVanNguyen()
    {
        var db = MakeLegacyDb();
        var file = Path_("a.json");
        var first = new AccountStore(file, db, Path_("no.json"));
        Assert.True(first.Remove("id1"));

        // Mở lại: file đã có → không nhập lại (id1 không "hồi sinh" từ DB).
        var second = new AccountStore(file, db, Path_("no.json"));
        Assert.Equal(["id2"], second.Accounts.Select(a => a.Id));
    }

    [Fact]
    public void ThemSuaXoa_LuuVaoKhoRieng_TaiLaiThayDuoc_ProxyVaTaiKhoanKhongDeNhau()
    {
        var file = Path_("b.json");
        // Trong app hai kho dùng CHUNG một repo (Shared) — test dựng repo chung y như vậy.
        var repo = new HarvestAccountRepo(file, Path_("khong-co.db"), Path_("khong-co.json"));
        var store = new AccountStore(repo);          // không DB cũ → rỗng
        Assert.Empty(store.Accounts);
        var acc = new ShopeeAccount { Id = "n1", Label = "N1", ShopeeAccountLogin = ShopeeBackendDbFuncs.BuildLoginLine("nuser", "npass", "SPC_F=abc") };
        Assert.True(store.Add(acc));
        var pool = new Shopee.Core.Proxy.KiotProxyPoolStore(repo);
        Assert.True(pool.ReplaceAll(["kiot-key-1"]));
        acc.Label = "N1-moi";
        Assert.True(store.Save());                   // ghi lại tài khoản: proxy trong cùng file KHÔNG bị mất

        var reopened = new AccountStore(file);
        Assert.Equal("N1-moi", reopened.Find("n1")!.Label);
        Assert.Equal(["kiot-key-1"], new Shopee.Core.Proxy.KiotProxyPoolStore(file).Keys);
        Assert.True(reopened.Remove("n1"));
        Assert.Empty(new AccountStore(file).Accounts);
    }

    [Fact]
    public void FileHong_BaoLoi_VaKhongGhiDe()
    {
        var file = Path_("c.json");
        File.WriteAllText(file, "{ hong");
        var store = new AccountStore(file);
        Assert.NotNull(store.LoadError);
        Assert.False(store.Add(new ShopeeAccount { Id = "x", ShopeeAccountLogin = "u|p" }));
        Assert.Equal("{ hong", File.ReadAllText(file));
    }

    [Fact]
    public void DbKhongTonTai_KhongTaoFileDb_KhoRong()
    {
        var notExist = Path_("nonexistent.db");
        var store = new AccountStore(Path_("d.json"), notExist, Path_("no.json"));
        Assert.Empty(store.Accounts);
        Assert.False(File.Exists(notExist));
    }

    [Fact]
    public void OverlayCu_DuocApDungKhiNhap()
    {
        var db = MakeLegacyDb();
        var ov = Path_("ov.json");
        File.WriteAllText(ov, "{\"Accounts\":{\"id1\":{\"Label\":\"Shop A\",\"KiotProxyKey\":\"k9\",\"Disabled\":true}}}");
        var store = new AccountStore(Path_("e.json"), db, ov);
        var a = store.Find("id1")!;
        Assert.Equal(("Shop A", "k9", true), (a.Label, a.KiotProxyKey, a.Disabled));
        Assert.Equal("user2", store.Find("id2")!.Label);   // chưa có overlay → nhãn = username
    }

    // ── Nhập một lần hỏng: KHÔNG khoá chỉ-đọc; đọc từng phần độc lập; báo + nhập lại tay ──

    [Fact]
    public void DbThieuBangProxy_VanNhapTaiKhoan_BaoMotPhan_KhoGhiDuoc_KhongGhiFile_NhapLaiSauKhiSuaDb()
    {
        var db = Path_("thieu-proxy.db");
        using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            conn.Open();
            Exec(conn, CreateAccountsTable);
            Exec(conn, "INSERT INTO Accounts VALUES ('id1','user1','pass1','SPC_F=tok1','profile1','Ready')");
        }
        SqliteConnection.ClearAllPools();
        var file = Path_("f.json");
        var repo = new HarvestAccountRepo(file, db, Path_("khong-co.json"));
        var store = new AccountStore(repo);

        Assert.Null(store.LoadError);                              // KHÔNG chỉ-đọc
        Assert.Equal(["id1"], store.Accounts.Select(a => a.Id));   // tài khoản vẫn nhập được dù proxy hỏng
        Assert.Contains("Chỉ nhập được một phần", store.ImportNotice);
        Assert.Contains("proxy", store.ImportNotice);
        Assert.False(File.Exists(file));                           // nhập dở KHÔNG ghi file → mở lần sau tự thử lại
        Assert.True(store.CanReimport);

        // Sửa DB (thêm bảng Proxies) rồi nhập lại thủ công → đủ, ghi file, hết báo, hết nhập lại.
        using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            conn.Open();
            Exec(conn, CreateProxiesTable);
            Exec(conn, "INSERT INTO Proxies VALUES ('g3','Kiot','key1234')");
        }
        SqliteConnection.ClearAllPools();
        var pool = new Shopee.Core.Proxy.KiotProxyPoolStore(repo);
        Assert.Empty(pool.Keys);
        var (ok, _) = store.Reimport();
        Assert.True(ok);
        Assert.Null(store.ImportNotice);
        Assert.True(File.Exists(file));
        Assert.Equal(["key1234"], pool.Keys);                      // kho proxy chung repo nạp lại theo
        Assert.False(store.CanReimport);
    }

    [Fact]
    public void DbKhongDocDuocHoanToan_KhoRongGhiDuoc_CoThongBao_NhapTayLuuDuoc_RoiHetNhapLai()
    {
        var db = Path_("khong-phai-sqlite.db");
        File.WriteAllText(db, "day khong phai sqlite");
        var file = Path_("g.json");
        var store = new AccountStore(file, db, Path_("khong-co.json"));

        Assert.Null(store.LoadError);
        Assert.Empty(store.Accounts);
        Assert.StartsWith("Không nhập được tài khoản từ ShopeeBackend", store.ImportNotice);
        Assert.Contains("Nhập lại", store.ImportNotice);
        Assert.True(store.CanReimport);

        Assert.True(store.Add(new ShopeeAccount { Id = "tay1", ShopeeAccountLogin = "u|p" }));   // ghi được
        Assert.Null(store.ImportNotice);                                                            // người dùng đã nhập tay: hết báo
        Assert.False(store.CanReimport);                                                            // và KHÔNG ghi đè được nữa
        var (ok, msg) = store.Reimport();
        Assert.False(ok);
        Assert.Contains("không nhập lại", msg);
        Assert.Equal(["tay1"], new AccountStore(file, db, Path_("khong-co.json")).Accounts.Select(a => a.Id));
    }

    [Fact]
    public void OverlayHong_BaoNhanVaKeyKiotSeMat_NhapLaiThiApDungOverlay()
    {
        var db = MakeLegacyDb();
        var ov = Path_("ov-hong.json");
        File.WriteAllText(ov, "{ hong");
        var file = Path_("h.json");
        var store = new AccountStore(file, db, ov);
        Assert.Equal(["id1", "id2"], store.Accounts.Select(a => a.Id));
        Assert.Contains("ov-hong.json", store.ImportNotice);              // báo đúng file overlay hỏng (nhãn / key Kiot / cờ Tắt sẽ mất)
        Assert.False(File.Exists(file));                                  // chưa ghi: lần mở sau tự thử lại

        File.WriteAllText(ov, "{\"Accounts\":{\"id1\":{\"Label\":\"Shop A\",\"KiotProxyKey\":\"k9\"}}}");   // sửa overlay rồi nhập lại tay
        var (ok, _) = store.Reimport();
        Assert.True(ok);
        Assert.Equal(("Shop A", "k9"), (store.Find("id1")!.Label, store.Find("id1")!.KiotProxyKey));
        Assert.True(File.Exists(file));
    }

    /// <summary>Chốt chặn: không knob nào → mọi đường dẫn của Harvest nằm dưới %AppData%\ShopeeBackend\Workspace (ở test: data-dir.txt trỏ vào thư mục test).</summary>
    [Fact]
    public void DuongDanHarvest_NamDuoiWorkspaceRoot_KhongTheoRootSuite()
    {
        var ws = SuitePaths.WorkspaceRoot;
        Assert.EndsWith(Path.Combine("ShopeeBackend", "Workspace"), ws.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        Assert.False(SuitePaths.IsWorkspaceRoot);   // Harvest chạy trong Suite: KHÔNG có knob
        Assert.StartsWith(ws, SuitePaths.WorkspaceModuleDir("harvest"), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(ws, SuitePaths.WorkspaceModuleDir("shared"), StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(SuitePaths.Root, ws);
        Assert.StartsWith(ws, Shopee.Core.Harvest.LocalMediaSettingsStore.Shared.FilePath, StringComparison.OrdinalIgnoreCase);
        // DB cũ theo data-dir.txt trong test → cách ly, KHÔNG trỏ vào %AppData% thật
        Assert.StartsWith(Path.GetDirectoryName(Path.GetDirectoryName(ws))!, SuitePaths.ShopeeBackendDbPath, StringComparison.OrdinalIgnoreCase);
    }
}
