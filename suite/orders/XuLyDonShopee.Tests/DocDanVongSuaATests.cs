using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.App.Views;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

// ══════════════════════════════════════════════════════════════════════════════════════════════════════════════════════
// VÒNG SỬA 1 — PHẦN A của plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md (mục 6): hạ tầng test (A1), DDL đọc dần (A2), đọc nháp không lật live (A4), phanh đọc lỗi (A6), ô tick tiêu đề (A7).
// A5 nằm ở DocDanRepositoryTests, A8 + hạn cứng ở DocDanChayGheRunnerTests. Mỗi bài có đột biến khoá riêng (xem báo cáo thực thi).
// ══════════════════════════════════════════════════════════════════════════════════════════════════════════════════════

/// <summary>A1 — hạ tầng: <see cref="TempDatabase.Open"/> chép từ DB mẫu; <see cref="BridgeTestRig"/> mặc định KHÔNG dùng nhịp giữ-sống 20 giây của production.</summary>
public class HaTangTestATests
{
    private static string CS(string path) => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

    /// <summary>Toàn bộ lược đồ (loại, tên, câu CREATE) của file DB — để so hai DB có giống hệt nhau không.</summary>
    private static List<string> LuocDo(string path)
    {
        using var conn = new SqliteConnection(CS(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT type || '|' || name || '|' || COALESCE(sql, '') FROM sqlite_master ORDER BY type, name;";
        using var r = cmd.ExecuteReader();
        var kq = new List<string>();
        while (r.Read()) { kq.Add(r.GetString(0)); }
        return kq;
    }

    [Fact]
    public void TempDatabase_Open_FileChuaCo_ChepTuMau_LuocDoGiongHetDbDungThat()
    {
        using var mau = new TempDatabase();
        using var that = new TempDatabase();
        _ = new Database(that.Path);                       // dựng THẬT bằng code Database

        var db = mau.Open();                                // dựng từ MẪU

        Assert.True(mau.DaChepTuMau);
        Assert.NotEmpty(LuocDo(mau.Path));
        Assert.Equal(LuocDo(that.Path), LuocDo(mau.Path));  // mẫu không được lệch DB thật dù chỉ một cột
        Assert.NotNull(db.Path);
        // DB mở được và dùng được như DB thường.
        var id = new AccountRepository(db).Insert(new Account { Email = "mau@example.com" });
        Assert.True(id > 0);
    }

    [Fact]
    public void TempDatabase_Open_FileDaCo_KhongChepDe_NangCapThat_GiuDuLieu()
    {
        using var t = new TempDatabase();
        using (var conn = new SqliteConnection(CS(t.Path)))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"CREATE TABLE accounts (Id INTEGER PRIMARY KEY AUTOINCREMENT, Email TEXT NOT NULL, Password TEXT NOT NULL, Phone TEXT, Cookie TEXT, Note TEXT,
                Status TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL);
                INSERT INTO accounts (Email, Password, Status, CreatedAt, UpdatedAt) VALUES ('cu@example.com', 'p', 'HoatDong', '2020-01-01T00:00:00.0000000', '2020-01-01T00:00:00.0000000');";
            cmd.ExecuteNonQuery();
        }

        var db = t.Open();

        Assert.False(t.DaChepTuMau);                                       // file có sẵn ⇒ KHÔNG chép mẫu đè lên
        var cu = new AccountRepository(db).GetAll().Single();
        Assert.Equal("cu@example.com", cu.Email);                          // dữ liệu cũ còn nguyên
        using var kt = new SqliteConnection(CS(t.Path));
        kt.Open();
        using var pr = kt.CreateCommand();
        pr.CommandText = "SELECT COUNT(*) FROM pragma_table_info('accounts') WHERE name = 'ProxyKey';";
        Assert.Equal(1L, pr.ExecuteScalar());                              // và migration THẬT đã chạy trên DB cũ
    }

    [Fact]
    public void TempDatabase_Open_LanHai_KhongChepLai_DuLieuLanDauConNguyen()
    {
        using var t = new TempDatabase();
        var db1 = t.Open();
        new AccountRepository(db1).Insert(new Account { Email = "mot@example.com" });
        Assert.True(t.DaChepTuMau);                                         // lần đầu: file chưa có ⇒ chép từ mẫu

        var db2 = t.Open();

        Assert.Equal("mot@example.com", new AccountRepository(db2).GetAll().Single().Email);
    }

    [Fact]
    public async Task BridgeTestRig_MacDinh_NhipGiuSongDaiHonMoiBaiTest_NhipProductionKhongDoi_BaiCanhNhipTruyenSoNho()
    {
        await using var thuong = await BridgeTestRig.StartAsync();
        Assert.Equal(BridgeTestRig.NhipGiuSongBaiThuong, thuong.Channel.NhipGiuSongDangDung);
        Assert.True(thuong.Channel.NhipGiuSongDangDung >= TimeSpan.FromMinutes(5), "nhịp mặc định của rig phải dài hơn mọi bài test thường");

        await using var canh = await BridgeTestRig.StartAsync(nhipGiuSong: TimeSpan.FromMilliseconds(50));
        Assert.Equal(TimeSpan.FromMilliseconds(50), canh.Channel.NhipGiuSongDangDung);   // bài nào truyền nhịp riêng thì giữ nguyên

        Assert.Equal(TimeSpan.FromSeconds(20), OrdersBridgeChannel.NhipGiuSong);          // PRODUCTION không đổi
    }
}

/// <summary>A2 — khối DDL của đọc dần trong <see cref="Database"/>: MỘT transaction, chỉ khi thật sự thiếu, nâng cấp chết giữa chừng thì lần mở sau làm lại đủ.</summary>
public class DatabaseDocDanDdlTests
{
    private static readonly string[] BangDocDan = { "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van", "sp_phanh" };

    private static string CS(string path) => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

    private static void Raw(string path, string sql)
    {
        using var conn = new SqliteConnection(CS(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static T Scalar<T>(string path, string sql)
    {
        using var conn = new SqliteConnection(CS(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool CoBang(string path, string ten) => Scalar<long>(path, $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{ten}';") == 1;

    private static bool CoCotSpBat(string path) => Scalar<long>(path, "SELECT COUNT(*) FROM pragma_table_info('account_shops') WHERE name = 'sp_bat';") == 1;

    private static bool DuDocDan(string path)
    {
        using var conn = new SqliteConnection(CS(path));
        conn.Open();
        return Database.DaCoDuDocDan(conn);
    }

    [Fact]
    public void DaCoDuDocDan_DbDayDu_True_ThieuCotSpBatHoacBatKyBangNao_False_MoLaiThiLamLaiDu()
    {
        using var t = new TempDatabase();
        _ = new Database(t.Path);
        Assert.True(DuDocDan(t.Path));

        foreach (var bang in BangDocDan)
        {
            Raw(t.Path, $"DROP TABLE {bang};");
            Assert.False(DuDocDan(t.Path), $"thiếu bảng {bang} mà vẫn coi là đủ");
            _ = new Database(t.Path);                                       // mở lại ⇒ làm lại đủ
            Assert.True(CoBang(t.Path, bang), $"mở lại không dựng lại {bang}");
            Assert.True(DuDocDan(t.Path));
        }

        Raw(t.Path, "ALTER TABLE account_shops DROP COLUMN sp_bat;");
        Assert.False(DuDocDan(t.Path));
        Assert.False(CoCotSpBat(t.Path));
        _ = new Database(t.Path);
        Assert.True(CoCotSpBat(t.Path));
        Assert.True(DuDocDan(t.Path));
    }

    [Fact]
    public void NangCapChetGiuaChung_DdlTrongMotTransaction_KhongDeLaiNuaVoi_LanMoSauLamLaiDu()
    {
        using var t = new TempDatabase();
        _ = new Database(t.Path);
        // Dựng lại hiện trường "DB bản đang dùng chưa có đọc dần": bỏ cột + cả bốn bảng.
        foreach (var bang in BangDocDan) { Raw(t.Path, $"DROP TABLE {bang};"); }
        Raw(t.Path, "ALTER TABLE account_shops DROP COLUMN sp_bat;");
        // Ép CÂU CUỐI của khối DDL (CREATE TABLE sp_phanh) chết: một INDEX cùng tên thì "CREATE TABLE IF NOT EXISTS" vẫn ném ("there is already an index named").
        Raw(t.Path, "CREATE INDEX sp_phanh ON accounts (Email);");

        Assert.ThrowsAny<SqliteException>(() => new Database(t.Path));

        // MỘT transaction ⇒ ba bảng đầu + cột sp_bat ĐÃ làm trước đó bị cuốn đi cùng, không để nửa vời.
        Assert.False(CoCotSpBat(t.Path), "cột sp_bat còn lại sau khi nâng cấp chết — DDL không nằm trong một transaction");
        foreach (var bang in BangDocDan) { Assert.False(CoBang(t.Path, bang), $"bảng {bang} còn lại sau khi nâng cấp chết"); }

        // Hết sự cố ⇒ lần mở sau làm lại ĐỦ.
        Raw(t.Path, "DROP INDEX sp_phanh;");
        _ = new Database(t.Path);
        Assert.True(CoCotSpBat(t.Path));
        foreach (var bang in BangDocDan) { Assert.True(CoBang(t.Path, bang), $"lần mở sau không dựng {bang}"); }
        Assert.True(DuDocDan(t.Path));
    }

    // ───────── A11: bài canh CỔNG DDL ─────────

    /// <summary>
    /// DANH SÁCH KHAI BÁO của nhóm đọc dần nằm trong khối DDL có cổng (<c>Database.DaCoDuDocDan</c>): cột của từng bảng, theo thứ tự khai báo. Sửa danh sách này CHỈ khi đã đọc luật ở thông điệp lỗi
    /// của <see cref="DdlDocDanTrongKhoiCoCong_KhopDanhSachKhaiBao"/> — thêm một dòng vào đây mà vẫn để DDL trong khối có cổng là che lỗi chứ không sửa lỗi.
    /// </summary>
    private static readonly Dictionary<string, string[]> CotDocDan = new()
    {
        ["sp_doc_dan"] = new[]
        {
            "account_id", "shop_login", "shop_id", "hub_url", "bat_dau_utc", "pha", "cursor", "page", "size", "so_trang", "total_live", "total_draft",
            "con_tro_hong", "loi_lien_tiep", "doi_chung_hong", "tong_dong", "tong_khong_doc", "tong_thieu_sku", "so_ghe", "cap_nhat_utc",
            "lan_doc", "khong_tien_trien_tu_utc",   // vòng sửa 1 phần B (B3, B5) — đặt NGOÀI khối có cổng bằng EnsureColumn (xem DatabaseDocDanDdlPhanBTests)
            "total_max_live", "total_max_draft", "chot_da_gui", "chot_sync_id", "chot_id_mat",   // vòng sửa 4 (E1, E2) — cũng NGOÀI khối có cổng bằng EnsureColumn (xem DocDanVongSuaETests)
        },
        ["sp_doc_dan_da_thay"] = new[] { "account_id", "shop_login", "item_id", "status", "lan_thay_utc" },
        ["sp_doc_dan_nghi_van"] = new[] { "account_id", "shop_login", "item_id", "is_draft", "so_lan_khong_con", "so_lan_null", "ghe_cuoi", "ket_luan" },
        ["sp_phanh"] = new[] { "account_id", "trang_moi_luot", "vong_sach", "vong_429_lien_tiep", "chan_toi_utc", "ly_do" },
    };

    /// <summary>Index (không tính index tự sinh của khoá chính) của nhóm đọc dần: hiện CHƯA có cái nào.</summary>
    private static readonly string[] IndexDocDan = Array.Empty<string>();

    private static List<string> LietKe(string path, string sql)
    {
        using var conn = new SqliteConnection(CS(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var kq = new List<string>();
        while (r.Read()) { kq.Add(r.GetString(0)); }
        return kq;
    }

    /// <summary>Mọi bảng / index / cột của nhóm đọc dần có trong DB, mỗi thứ một chuỗi "loại:tên" (cột là "cot:bang.cot").</summary>
    private static SortedSet<string> NhomDocDanThucTe(string path)
    {
        var kq = new SortedSet<string>(StringComparer.Ordinal);
        var bang = LietKe(path, @"SELECT name FROM sqlite_master WHERE type = 'table' AND (name LIKE 'sp!_doc!_dan%' ESCAPE '!' OR name LIKE 'sp!_phanh%' ESCAPE '!');");
        foreach (var b in bang)
        {
            kq.Add("bang:" + b);
            foreach (var c in LietKe(path, $"SELECT name FROM pragma_table_info('{b}');")) { kq.Add($"cot:{b}.{c}"); }
        }

        // Index do người viết đặt (sql không NULL — loại index tự sinh của PRIMARY KEY / UNIQUE) trên bảng của nhóm, hoặc có tên nhắc tới nhóm (kể cả index đặt trên account_shops cho sp_bat).
        foreach (var i in LietKe(path, @"SELECT name FROM sqlite_master WHERE type = 'index' AND sql IS NOT NULL
    AND (tbl_name LIKE 'sp!_doc!_dan%' ESCAPE '!' OR tbl_name LIKE 'sp!_phanh%' ESCAPE '!'
         OR name LIKE '%sp!_doc!_dan%' ESCAPE '!' OR name LIKE '%sp!_phanh%' ESCAPE '!' OR name LIKE '%sp!_bat%' ESCAPE '!');"))
        {
            kq.Add("index:" + i);
        }

        if (LietKe(path, "SELECT name FROM pragma_table_info('account_shops') WHERE name = 'sp_bat';").Count == 1) { kq.Add("cot:account_shops.sp_bat"); }
        return kq;
    }

    /// <summary>
    /// CỔNG DDL (<c>Database.DaCoDuDocDan</c>) chỉ chạy khối DDL đọc dần khi DB thiếu <c>sp_bat</c> hoặc một trong bốn bảng. Người thêm một bảng / index / cột MỚI vào KHỐI đó sẽ không thấy lỗi nào: DB dựng mới có,
    /// còn DB ĐANG DÙNG đã đủ bốn bảng + sp_bat ⇒ khối không chạy ⇒ không bao giờ có thứ mới (rồi mọi câu SQL dùng nó ném "no such column / table" ở máy người dùng). Bài này dựng DB MỚI, liệt kê mọi bảng / index / cột
    /// của nhóm rồi so với danh sách khai báo ở trên; lệch (thêm HAY bớt) thì đỏ kèm luật phải theo.
    /// </summary>
    [Fact]
    public void DdlDocDanTrongKhoiCoCong_KhopDanhSachKhaiBao()
    {
        using var t = new TempDatabase();
        _ = new Database(t.Path);

        var khaiBao = new SortedSet<string>(StringComparer.Ordinal) { "cot:account_shops.sp_bat" };
        foreach (var (bang, cot) in CotDocDan)
        {
            khaiBao.Add("bang:" + bang);
            foreach (var c in cot) { khaiBao.Add($"cot:{bang}.{c}"); }
        }

        foreach (var i in IndexDocDan) { khaiBao.Add("index:" + i); }

        var thucTe = NhomDocDanThucTe(t.Path);
        var thua = thucTe.Except(khaiBao).ToList();
        var thieu = khaiBao.Except(thucTe).ToList();

        Assert.True(thua.Count == 0 && thieu.Count == 0,
            "DDL đọc dần (sp_bat + bảng sp_doc_dan* + sp_phanh) trong DB dựng mới LỆCH danh sách khai báo của bài này." + Environment.NewLine
            + $"  Có trong DB mà chưa khai báo: [{string.Join(", ", thua)}]" + Environment.NewLine
            + $"  Khai báo mà DB không có: [{string.Join(", ", thieu)}]" + Environment.NewLine
            + "LUẬT: DDL đọc dần MỚI đặt NGOÀI khối có cổng (EnsureColumn tự kiểm từng cột; CREATE ... IF NOT EXISTS riêng) HOẶC mở rộng Database.DaCoDuDocDan để cổng biết thêm thứ đó. "
            + "Đặt trong khối `if (!DaCoDuDocDan(conn))` thì DB đang dùng (đã đủ bốn bảng + sp_bat) KHÔNG BAO GIỜ có — chỉ DB dựng mới có. "
            + "Chỉ sửa danh sách khai báo sau khi đã làm đúng một trong hai cách trên.");
    }
}

/// <summary>A4 (đọc nháp không lật live) và A6 (phanh đọc lỗi ⇒ coi như đang chặn) ở tầng App, trên bộ đồ nghề lượt ghé (<see cref="GheKit"/>).</summary>
public class DocDanVongSuaAAppTests : IDisposable
{
    private const string Shop = "shop-a";

    private readonly GheKit _k = new();

    public void Dispose() => _k.Dispose();

    private ShopeeGia Sh => _k.Shopee;

    // ═════════════════ A4 ═════════════════

    /// <summary>
    /// Id 10 và 49 nằm ở CẢ HAI tab. K = 1 trang mỗi lượt ghé: lượt ghé 1 đọc live trang 1 (có id 10), lượt ghé 2 đọc live trang 2 (có id 49), lượt ghé 3 mới đọc nháp. Trang nháp (ở lượt ghé SAU) không được
    /// đẩy lại hai id đó thành draft: trước sửa Hub lật status live → draft, rồi lượt sau (draft → live) đặt lại first_seen_at.
    /// </summary>
    [Fact]
    public async Task A4_IdOCaHaiTab_NhapDocOLuotGheSau_KhongDayThanhDraft_GiuLive_FirstSeenKhongDoi()
    {
        for (var i = 1; i <= 60; i++) { Sh.Them(i); }
        Sh.Draft.Add(ShopeeGia.Moi(10, "draft"));
        Sh.Draft.Add(ShopeeGia.Moi(49, "draft"));
        Sh.Draft.Add(ShopeeGia.Moi(900_001, "draft"));       // nháp THUẦN: vẫn phải vào Hub là draft
        _k.Shops(true, Shop);
        _k.Sv.Settings.SetSpTrangMoiLuot(1);

        var v = _k.Vong(seed: 1);
        await _k.ChayGhe(v, Shop);                           // lượt ghé 1: live trang 1 (id 1..48)
        var firstSeen10 = _k.Hub.Dong(Sh.ShopId, 10)!.FirstSeenAt;
        Assert.Equal("live", _k.Hub.Dong(Sh.ShopId, 10)!.Status);

        var xong = await _k.ChayToiKhiXong(Shop, 60);
        Assert.True(xong > 0);

        Assert.Null(_k.TienDo(Shop));                        // lượt đọc đã chốt xong
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Equal("live", _k.Hub.Dong(Sh.ShopId, 10)!.Status);
        Assert.Equal("live", _k.Hub.Dong(Sh.ShopId, 49)!.Status);
        Assert.Equal(firstSeen10, _k.Hub.Dong(Sh.ShopId, 10)!.FirstSeenAt);
        Assert.Equal("draft", _k.Hub.Dong(Sh.ShopId, 900_001)!.Status);
        Assert.True(_k.CoLog("giữ live, không đẩy thành nháp"));
    }

    /// <summary>Hai LƯỢT ĐỌC liên tiếp (cách 20 ngày): status không lật, first_seen_at không đổi qua cả hai lượt.</summary>
    [Fact]
    public async Task A4_HaiLuotDocLienTiep_StatusKhongLat_FirstSeenKhongDoi()
    {
        for (var i = 1; i <= 120; i++) { Sh.Them(i); }
        Sh.Draft.Add(ShopeeGia.Moi(10, "draft"));
        Sh.Draft.Add(ShopeeGia.Moi(100, "draft"));
        _k.Shops(true, Shop);
        _k.Sv.Settings.SetSpTrangMoiLuot(1);

        await _k.ChayToiKhiXong(Shop, 60);
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        var luot1 = _k.Hub.Dong(Sh.ShopId, 10)!;
        var firstSeen = luot1.FirstSeenAt;
        var firstSeen100 = _k.Hub.Dong(Sh.ShopId, 100)!.FirstSeenAt;
        Assert.Equal("live", luot1.Status);
        Assert.Equal("live", _k.Hub.Dong(Sh.ShopId, 100)!.Status);

        _k.Dh.Tien(TimeSpan.FromDays(20));
        await _k.ChayToiKhiXong(Shop, 60);

        var luot2 = _k.Hub.Dong(Sh.ShopId, 10)!;
        Assert.Equal("live", luot2.Status);
        Assert.Equal(firstSeen, luot2.FirstSeenAt);
        Assert.Equal("live", _k.Hub.Dong(Sh.ShopId, 100)!.Status);
        Assert.Equal(firstSeen100, _k.Hub.Dong(Sh.ShopId, 100)!.FirstSeenAt);
    }

    /// <summary>
    /// BÀI CANH HÀNH VI, KHÔNG PHẢI BÀI KHOÁ A4: cùng MỘT lượt ghé đọc cả live lẫn nháp (K = 3) thì id đã thấy ở live trong lượt ghé này cũng được giữ live. Chặn trùng ở đây là việc của
    /// <c>ghe.DaThayMoi.TryAdd</c> (bản đầu thắng), KHÔNG phải của phần đọc <c>sp_doc_dan_da_thay</c> mà A4 thêm — nên gỡ phần A4 không làm bài này đỏ; hai bài A4 ở trên mới là bài khoá.
    /// </summary>
    [Fact]
    public async Task CanhHanhVi_CungMotLuotGhe_LiveRoiNhap_IdTrungGiuLive()
    {
        for (var i = 1; i <= 10; i++) { Sh.Them(i); }
        Sh.Draft.Add(ShopeeGia.Moi(3, "draft"));
        Sh.Draft.Add(ShopeeGia.Moi(900_001, "draft"));
        _k.Shops(true, Shop);
        _k.Sv.Settings.SetSpTrangMoiLuot(3);

        await _k.ChayToiKhiXong(Shop, 20);

        Assert.Equal("live", _k.Hub.Dong(Sh.ShopId, 3)!.Status);
        Assert.Equal("draft", _k.Hub.Dong(Sh.ShopId, 900_001)!.Status);
    }

    // ═════════════════ A6 ═════════════════

    private void HongBangPhanh() => RawTrenDb("DROP TABLE sp_phanh;");

    private void RawTrenDb(string sql)
    {
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _k.Temp.Path, Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Không đọc được phanh (bảng hỏng) ⇒ coi như tài khoản ĐANG BỊ CHẶN cho hết vòng: không request Shopee nào cho bước đọc SP (kể cả yêu cầu của nút, kể cả shop sau), không tính lần thử, ghi lỗi vào nhật ký.
    /// Trước sửa: bỏ qua lỗi, coi như chưa có phanh ⇒ đọc Shopee ngay cả khi tài khoản đang bị chặn 24 giờ.
    /// </summary>
    [Fact]
    public async Task A6_KhongDocDuocPhanh_CoiNhuDangChan_KhongRequestShopeeNao_KhongTinhLanThu_GhiLoi()
    {
        for (var i = 1; i <= 30; i++) { Sh.Them(i); }
        _k.Shops(true, Shop, "shop-b");
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "MA1");
        HongBangPhanh();

        var v = _k.Vong();
        var a = await _k.ChayGhe(v, Shop);
        var b = await _k.ChayGhe(v, "shop-b");

        Assert.False(a.Mo);
        Assert.False(b.Mo);
        Assert.Equal(0, Sh.SoShop + Sh.SoTrang + Sh.SoKiem);                       // KHÔNG một request Shopee nào
        Assert.Equal(0, _k.Hub.Dem("sync"));
        foreach (var s in new[] { Shop, "shop-b" })
        {
            var d = _k.D(s);
            Assert.Null(d.SpSyncThuAt);                                           // không tính lần thử
            Assert.Equal("MA1", d.SpYeuCau);                                      // yêu cầu của nút giữ nguyên
            Assert.Equal(0, d.SpYeuCauLan);
        }

        Assert.True(_k.CoLog("không đọc được phanh"));
        v.KetThucVong();                                                           // cuối vòng không ghi gì (không được đè phanh thật bằng bản rỗng), không ném
        Assert.False(v.CoLuotDangMo);
    }

    /// <summary>Phanh đọc LỖI không được kéo dài sang vòng sau: sửa được bảng thì vòng MỚI đọc bình thường.</summary>
    [Fact]
    public async Task A6_VongSauKhiPhanhDocDuoc_DocBinhThuong()
    {
        for (var i = 1; i <= 30; i++) { Sh.Them(i); }
        _k.Shops(true, Shop);
        HongBangPhanh();
        Assert.False((await _k.ChayGhe(_k.Vong(), Shop)).Mo);
        Assert.Equal(0, Sh.SoShop + Sh.SoTrang);

        _k.KhoiDongLai();                                                          // mở lại app: Database dựng lại sp_phanh (khối DDL thấy thiếu ⇒ làm lại)
        var kq = await _k.ChayGhe(_k.Vong(), Shop);

        Assert.True(kq.Mo);
        Assert.True(Sh.SoTrang > 0);
    }

    // ═════════════════ A9 ═════════════════

    /// <summary>
    /// KHE "Dừng ngay sau khi hỏi Hub": Hub vừa trả danh sách seller shop (đã có hiệu lực ở Hub) thì người dùng bấm Dừng ⇒ <c>ct</c> huỷ ĐÚNG lúc đó. Phải ném huỷ, KHÔNG mở lượt ghé (không có lượt mồ côi),
    /// KHÔNG tính lần thử, yêu cầu của nút giữ nguyên, không một request Shopee nào. Chốt chặn là <c>ct.ThrowIfCancellationRequested()</c> ngay trước "MỞ LƯỢT GHÉ" trong <c>DuocDongBoAsync</c>
    /// (gỡ nó là lượt vẫn mở với <c>ct</c> đã huỷ, lần thử bị tính cho một lượt người dùng đã Dừng).
    /// </summary>
    [Fact]
    public async Task A9_CtHuyDungKheSauKhiHubTraSellerShops_NemHuy_KhongMoLuot_KhongTinhLanThu()
    {
        for (var i = 1; i <= 30; i++) { Sh.Them(i); }
        _k.Shops(true, Shop);
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "MA1");
        using var cts = new CancellationTokenSource();
        _k.Hub.SauThaoTac = op => { if (op == "sellers") { cts.Cancel(); } };      // Hub trả lời xong, NGAY SAU ĐÓ người dùng Dừng
        var v = _k.Vong();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => v.DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, cts.Token));

        Assert.Equal(1, _k.Hub.Dem("sellers"));                                    // đúng khe: Hub đã được hỏi và đã trả lời
        Assert.False(v.CoLuotDangMo);                                              // không có lượt ghé nào được mở
        Assert.False(v.VongDaTat);
        Assert.Equal(0, v.SoLoiLapLienTiep);
        var d = _k.D(Shop);
        Assert.Null(d.SpSyncThuAt);                                                // không tính lần thử
        Assert.Equal(0, d.SpYeuCauLan);
        Assert.Equal("MA1", d.SpYeuCau);                                           // yêu cầu của nút còn nguyên cho vòng sau
        Assert.Equal(0, Sh.SoShop + Sh.SoTrang + Sh.SoKiem);                       // không đụng Shopee
        Assert.Equal(0, _k.Hub.Dem("sync"));
        Assert.False(_k.CoLog("BẮT ĐẦU lượt đọc dần"));
    }
}

/// <summary>A7 — ô tick ở TIÊU ĐỀ cột "Đồng bộ SP": bấm xong ô vẫn theo VM (đổi tài khoản, tick lẻ), vì binding không bị gỡ.</summary>
public class OTickTieuDeDongBoSpTests
{
    private static T? TimTrongCay<T>(DependencyObject goc, Func<T, bool> khop) where T : DependencyObject
    {
        var n = VisualTreeHelper.GetChildrenCount(goc);
        for (var i = 0; i < n; i++)
        {
            var con = VisualTreeHelper.GetChild(goc, i);
            if (con is T t && khop(t)) { return t; }
            var sau = TimTrongCay(con, khop);
            if (sau is not null) { return sau; }
        }

        return null;
    }

    /// <summary>Bấm THẬT: chạy đúng đường <c>ButtonBase.OnClick</c> (đổi trạng thái ba ô rồi bắn <c>Click</c>) — <c>RaiseEvent(ClickEvent)</c> không làm được vì không qua OnToggle.</summary>
    private static void Bam(CheckBox cb)
    {
        var onClick = typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        onClick.Invoke(cb, null);
    }

    private static CheckBox LayODau(AccountsView view)
    {
        view.Measure(new Size(1400, 900));
        view.Arrange(new Rect(0, 0, 1400, 900));
        view.UpdateLayout();
        var cb = TimTrongCay<CheckBox>(view, c => c.Name == "SpTatCaCheck");
        Assert.True(cb is not null, "không tìm thấy ô tick ở tiêu đề cột (lưới Shops không dựng được tiêu đề?)");
        return cb!;
    }

    [StaFact]
    public void BamODau_RoiDoiTaiKhoanVaTickLe_ODauVanPhanAnhDungVm()
    {
        using var temp = new TempDatabase();
        var sv = new AppServices(temp.Path);
        sv.Accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        sv.Accounts.Insert(new Account { Email = "b@mail.com", Password = "p" });
        var vm = new AccountsViewModel(sv);
        var idA = vm.Accounts.First(a => a.Email == "a@mail.com").Id;
        var idB = vm.Accounts.First(a => a.Email == "b@mail.com").Id;
        sv.Results.UpsertShops(idA, new[] { new ShopListItem("1", "Một", "mot.store"), new ShopListItem("2", "Hai", "hai.store"), new ShopListItem("3", "Ba", "ba.store") });
        sv.Results.UpsertShops(idB, new[] { new ShopListItem("4", "Bốn", "bon.store") });
        sv.Results.DatSpBat(idB, "bon.store", true);                              // tài khoản B: tick hết
        sv.UrlHubHienTai = () => "https://hub.test";
        vm.SelectedRow = vm.Accounts.First(a => a.Id == idA);

        var view = new AccountsView { DataContext = vm };
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        var cb = LayODau(view);

        Assert.NotNull(cb.GetBindingExpression(ToggleButton.IsCheckedProperty));
        Assert.False(cb.IsChecked);                                                // A: chưa tick shop nào

        Bam(cb);                                                                   // bật hết
        Assert.True(vm.SpTatCaTick);
        Assert.True(cb.IsChecked);
        Assert.NotNull(cb.GetBindingExpression(ToggleButton.IsCheckedProperty));   // binding VẪN SỐNG sau lần bấm (gán thẳng IsChecked thì mất)

        vm.ResultRows.First().SpBat = false;                                       // tick lẻ ⇒ lẫn lộn
        Assert.Null(vm.SpTatCaTick);
        Assert.Null(cb.IsChecked);                                                 // ô đầu phải theo

        Bam(cb);                                                                   // lẫn lộn ⇒ bấm là BẬT hết
        Assert.True(vm.SpTatCaTick);
        Assert.True(cb.IsChecked);

        Bam(cb);                                                                   // đang bật hết ⇒ bấm là TẮT hết
        Assert.False(vm.SpTatCaTick);
        Assert.False(cb.IsChecked);

        vm.SelectedRow = vm.Accounts.First(a => a.Id == idB);                      // đổi sang tài khoản B (đã tick hết)
        Assert.True(vm.SpTatCaTick);
        Assert.True(cb.IsChecked);

        vm.SelectedRow = vm.Accounts.First(a => a.Id == idA);                      // về A (đã tắt hết)
        Assert.False(cb.IsChecked);
        Assert.NotNull(cb.GetBindingExpression(ToggleButton.IsCheckedProperty));
    }

    /// <summary>Không có dòng shop nào: bấm ô đầu không đổi được gì ở VM (<c>SpTatCaTick</c> vẫn false, không bắn PropertyChanged) ⇒ chính <c>SetCurrentValue</c> phải trả ô về đúng trạng thái VM.</summary>
    [StaFact]
    public void BamODau_KhiKhongCoShopNao_ODauTroVeDungTrangThaiVm()
    {
        using var temp = new TempDatabase();
        var sv = new AppServices(temp.Path);
        sv.Accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        var vm = new AccountsViewModel(sv);
        vm.SelectedRow = vm.Accounts.First();
        var view = new AccountsView { DataContext = vm };
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        var cb = LayODau(view);
        Assert.False(cb.IsChecked);

        Bam(cb);

        Assert.False(vm.SpTatCaTick);
        Assert.False(cb.IsChecked);
        Assert.NotNull(cb.GetBindingExpression(ToggleButton.IsCheckedProperty));
    }
}
