using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopee.Core.Coordination;
using Shopee.Core.Scrape;

namespace Shopee.Hub;

/// <summary>
/// Tầng dữ liệu Hub trên SQLite: khoá việc (leases), khoá tài khoản Shopee (account_leases),
/// sổ hoàn thành (ledger), nhịp máy (machines), manifest file dùng chung (files + blob trên đĩa).
/// Một process duy nhất xử lý ghi → mọi thao tác chạy DƯỚI một lock → nguyên tử, không đua.
///
/// COPY từ suite\Shopee.Hub\HubDatabase.cs (bản nhúng WPF vẫn dùng file gốc tới lúc cutover). Bản web-hub
/// BỔ SUNG: bảng key/value <c>settings</c> (thay hub-server.json: admin PBKDF2, api token, cờ điều phối),
/// <see cref="DeleteFile"/>, guard tên file trùng khác hoa-thường (Linux case-sensitive), và khoá theo
/// TÀI KHOẢN BigSeller trong <see cref="AcquireLease"/> (chống 2 máy cùng dùng 1 acc BigSeller — cookie xoay
/// theo IP, 2 máy cùng phiên là bay cookie).
/// </summary>
public sealed partial class HubDatabase : IDisposable
{
    private readonly object _gate = new();
    private readonly string _connectionString;
    private readonly string _readConnectionString;
    private readonly SqliteConnection _conn;

    public string FilesDir { get; }
    public TimeSpan StaleLease { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan StaleAccount { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Máy "nhà" (home) của tk Shopee offline quá ngưỡng này → home hết ràng buộc, tk cho máy khác
    /// tiếp quản (dựng trust lại 1 lần rồi dính máy mới). Điểm đánh đổi throughput↔trust — chỉnh TẠI ĐÂY,
    /// KHÔNG hardcode rải rác. Ràng buộc dựa vào nhịp sống của MÁY nhà (machines.last_seen), không cần
    /// heartbeat riêng cho từng tk.</summary>
    public TimeSpan HomeTakeoverAfter { get; init; } = TimeSpan.FromMinutes(45);

    /// <summary>Bật khoá xuyên-máy theo TÀI KHOẢN BigSeller ở <see cref="AcquireLease"/>: máy KHÁC đang giữ
    /// lease tươi của cùng bigseller_id (op bất kỳ) → từ chối cấp (Blocked). Chống 2 máy cùng dùng 1 acc
    /// BigSeller (cookie xoay theo IP — 2 máy cùng phiên là bay cookie). Client cũ xử lý Blocked(...) sẵn nên bật an toàn.</summary>
    public bool AccountScopedLease { get; init; } = true;

    public HubDatabase(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        FilesDir = Path.Combine(dataDir, "files");
        Directory.CreateDirectory(FilesDir);

        var dbPath = Path.Combine(dataDir, "hub.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Pooling = true,
        }.ToString();
        // Connection ĐỌC dùng chuỗi kết nối RIÊNG với Pooling=false — thay đổi PHÒNG NGỪA, không phải vá lỗi
        // đang nổ. Sự thật đã kiểm bằng thực nghiệm: pool của Microsoft.Data.Sqlite KHÔNG reset pragma, nên
        // connection từng bật `query_only=ON` lúc trả về pool vẫn giữ cờ đó, ai lấy lại để GHI sẽ dính
        // "attempt to write a readonly database". Hiện KHÔNG có đường nào chạm tới: _conn mở một lần lúc khởi
        // động và là con được nhả SAU CÙNG, nên vòng sau vẫn vớ đúng nó (đã thử dựng test tái hiện qua API
        // công khai — không tái hiện được). Nhưng cái bẫy chỉ nằm im chừng nào chưa ai mở thêm connection GHI
        // từ _connectionString; tách pool ra là gỡ hẳn ngòi. Mở connection SQLite rất rẻ nên bỏ pool ở đây
        // không đáng kể.
        _readConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Pooling = false,
        }.ToString();
        _conn = new SqliteConnection(_connectionString);
        _conn.Open();
        ExecRaw("PRAGMA journal_mode=WAL;");
        ExecRaw("PRAGMA busy_timeout=5000;");
        EnsureSchema();
        MigrateSchema();
        // Gộp shop trùng username khác hoa/thường + dựng lại unique index COLLATE NOCASE. Chạy SAU khi mọi bảng
        // đã có; cần dataDir để dời kèm thư mục phiếu slips/<shopId>.
        MergeDuplicateShopsOnce(dataDir);
    }

    /// <summary>Thêm cột mới vào DB ĐÃ TỒN TẠI (CREATE TABLE IF NOT EXISTS không thêm cột cho bảng cũ).</summary>
    private void MigrateSchema()
    {
        AddColumnIfMissing("assignments", "start_row", "INTEGER DEFAULT 0");
        AddColumnIfMissing("assignments", "end_row", "INTEGER DEFAULT 0");
        AddColumnIfMissing("assignments", "payload", "TEXT DEFAULT ''");
        // Tham số chạy Hub đặt cho lượt việc (ghi đè cấu hình client; 0 = dùng cấu hình client).
        AddColumnIfMissing("assignments", "processes", "INTEGER DEFAULT 0");
        AddColumnIfMissing("assignments", "frame_size", "INTEGER DEFAULT 0");
        AddColumnIfMissing("assignments", "reload_seconds", "INTEGER DEFAULT 0");
        // Khoảng nghỉ giữa 2 link của scrape (GIÂY; 0 = dùng cấu hình client — mặc định 120–240s).
        AddColumnIfMissing("assignments", "rest_min_sec", "INTEGER DEFAULT 0");
        AddColumnIfMissing("assignments", "rest_max_sec", "INTEGER DEFAULT 0");
        // Cờ "đã bỏ khỏi danh sách gián đoạn" do operator Reset máy / bỏ hẳn — status GIỮ NGUYÊN để sticky-cancel còn hiệu lực.
        AddColumnIfMissing("assignments", "dismissed", "INTEGER DEFAULT 0");
        // Trần cửa sổ Brave máy client tự báo lên (0 = chưa báo).
        AddColumnIfMissing("machines", "max_brave", "INTEGER DEFAULT 0");
        // Lệnh update app cho từng máy: ISO lúc ra lệnh + app_version LÚC ra lệnh (để biết "đã lên bản khác chưa")
        // + dòng trạng thái hiển thị trên /machines. '' = không có lệnh.
        AddColumnIfMissing("machines", "update_requested_at", "TEXT DEFAULT ''");
        AddColumnIfMissing("machines", "update_requested_from", "TEXT DEFAULT ''");
        AddColumnIfMissing("machines", "update_status", "TEXT DEFAULT ''");
        // SUẤT LÀM VIỆC (xem MachineSlots): chế độ app của máy + loại suất + id PC thật (gộp 2 suất cùng máy).
        // Bản ghi CŨ để rỗng — đọc ra thì suy qua MachineSlots.Normalize* (client cũ chưa gửi 3 field này).
        AddColumnIfMissing("machines", "mode", "TEXT DEFAULT ''");
        AddColumnIfMissing("machines", "kind", "TEXT DEFAULT ''");
        AddColumnIfMissing("machines", "host_id", "TEXT DEFAULT ''");
        // Backlog "chờ đẩy" của module Đơn hàng trên máy (H1.4). CỐ Ý không DEFAULT: NULL = máy chưa báo (client
        // cũ / suất workspace / chế độ không có module Đơn hàng) — khác hẳn 0 = "đã đẩy hết". Dòng máy có sẵn
        // trong DB cũ nhận NULL ⇒ bảng /machines hiện "—" tới khi máy đó gửi nhịp bằng bản client mới.
        AddColumnIfMissing("machines", "outbox_pending", "INTEGER");
        // Tập máy đã tham gia mỗi việc (Thống kê). Backfill: khởi tạo = [last_machine_id] cho bản ghi cũ
        // (machine_id là hex GUID, an toàn để nối chuỗi JSON). Publish sau sẽ union thêm máy mới.
        if (AddColumnIfMissing("ledger", "machines_json", "TEXT DEFAULT ''"))
            ExecRaw("UPDATE ledger SET machines_json = '[\"' || last_machine_id || '\"]' " +
                    "WHERE (machines_json IS NULL OR machines_json = '') AND last_machine_id IS NOT NULL AND last_machine_id <> '';");
        // Sổ dòng BỎ QUA xuyên máy (WorkLedgerRecord.Skipped). KHÔNG backfill: bản ghi cũ để '' = "không biết
        // máy nào bỏ dòng nào" — thà rỗng còn hơn bịa. Client bản mới publish tới đâu, hub union tới đó.
        AddColumnIfMissing("ledger", "skipped_json", "TEXT DEFAULT ''");
        // Thời điểm hub NHẬN file phiếu PDF của đơn (POST /api/orders/slip). NULL = chưa có phiếu trên hub.
        AddColumnIfMissing("orders", "slip_at", "TEXT");
        // "Chuẩn bị hàng": prepared_at = ISO UTC lúc máy client arrange xong đơn; prepared_day = yyyy-MM-dd theo
        // GIỜ ĐỊA PHƯƠNG của máy đó (client tính SẴN — hub không biết múi giờ máy nào). Index phục vụ
        // GET /prepare-stats (đếm theo shop/ngày). CREATE INDEX phải nằm ở ĐÂY, SAU khi cột chắc chắn có: đặt
        // trong EnsureOrdersSchema thì DB CŨ (bảng orders đã tồn tại, CREATE TABLE IF NOT EXISTS không thêm cột)
        // sẽ chạy CREATE INDEX trước ALTER → lỗi "no such column".
        AddColumnIfMissing("orders", "prepared_at", "TEXT");
        AddColumnIfMissing("orders", "prepared_day", "TEXT");
        ExecRaw("CREATE INDEX IF NOT EXISTS ix_orders_prepared_day ON orders(prepared_day);");
        // Mã yêu cầu trả hàng khớp đơn (cột "Đơn trả hàng" trang /orders) — client đọc ở trang
        // "Trả hàng/Hoàn tiền/Hủy" cuối flow shop rồi đẩy lên. NULL = đơn chưa có yêu cầu trả hàng.
        AddColumnIfMissing("orders", "return_request_code", "TEXT");
        // first_seen_at = lần ĐẦU đơn xuất hiện trên hub (đặt lúc INSERT, KHÔNG đổi khi đồng bộ lại) — mốc đếm đơn
        // của thống kê dùng chung, tương đương created_at của DB client. Backfill 1 lần cho DB CŨ: lấy tạm synced_at
        // — với đơn đã đồng bộ NHIỀU lần thì đó là lần GẦN NHẤT chứ không phải lần đầu, nên số liệu lịch sử TRƯỚC
        // bản vá chỉ là XẤP XỈ (hạn chế đã biết, chấp nhận; đơn đẩy lên từ bản vá trở đi là chính xác).
        // Index đặt ở ĐÂY (như prepared_day) — SAU khi cột chắc chắn có, kẻo DB cũ chạy CREATE INDEX trước ALTER.
        if (AddColumnIfMissing("orders", "first_seen_at", "TEXT"))
            ExecRaw("UPDATE orders SET first_seen_at = synced_at WHERE first_seen_at IS NULL;");
        ExecRaw("CREATE INDEX IF NOT EXISTS ix_orders_first_seen ON orders(first_seen_at);");
        // return_code_at = lúc hub GHI NHẬN mã yêu cầu trả hàng MỚI/ĐỔI của đơn (đúng cùng điều kiện mà
        // UpsertOrders dùng để bắn notify "đơn trả") — nguồn đếm "mã trả hàng mới hôm nay" của tin tổng kết ngày
        // (H2.1). KHÔNG backfill: dòng cũ để NULL, nghĩa là "không biết ghi lúc nào" nên không được đếm vào ngày
        // nào cả — thà thiếu số của quá khứ còn hơn dồn cả kho mã cũ vào tin tổng kết đầu tiên.
        AddColumnIfMissing("orders", "return_code_at", "TEXT");
        ExecRaw("CREATE INDEX IF NOT EXISTS ix_orders_return_code_at ON orders(return_code_at);");
        // BA Ô ĐĂNG NHẬP của gương danh bạ Đơn hàng (11/08/2026): mật khẩu tài khoản phụ + hòm thư xác minh +
        // mật khẩu hòm thư đó, lưu DẠNG THƯỜNG (đúng mức client đang lưu, và đúng mức đường BigSeller đã làm).
        // Dòng cũ nhận '' = "chưa máy nào góp" — UpsertOrdersAccounts sẽ vá dần khi client bản mới đẩy lên.
        AddColumnIfMissing("orders_accounts", "password", "TEXT DEFAULT ''");
        AddColumnIfMissing("orders_accounts", "verify_email", "TEXT DEFAULT ''");
        AddColumnIfMissing("orders_accounts", "verify_email_password", "TEXT DEFAULT ''");
        // LÁT CẮT đang chạy của gương danh bạ Đơn hàng (04/09/2026): tên việc KM/Combo/Flash/Mở-list-shop mà máy
        // đang giữ CHO tài khoản đó. '' = không có — cũng là giá trị dòng cũ nhận, và cũng là thứ client bản cũ
        // (không gửi field này) ghi lên, nên hành vi trước bản vá giữ nguyên.
        AddColumnIfMissing("orders_accounts", "lat_cat", "TEXT DEFAULT ''");
        // SỐ SP ĐANG ĐĂNG / HẠN MỨC của shop do app check đơn đọc từ Shopee (get_product_count_limit) rồi báo lên — Product Man hiện "Đang hoạt động: x/y".
        // CỐ Ý không DEFAULT: NULL = chưa shop nào báo (khác 0 = "đọc được 0 sp"). product_count_at = ISO UTC lúc app ĐỌC (không phải lúc Hub nhận).
        AddColumnIfMissing("shops", "product_count", "INTEGER");
        AddColumnIfMissing("shops", "product_limit", "INTEGER");
        AddColumnIfMissing("shops", "product_count_at", "TEXT");
        // LẦN GHÉ GẦN NHẤT của app check đơn vào shop (ISO UTC, app báo — orders/shop-visit): Product Man biết shop có đang trong vòng check đơn không (tự xoá SP theo yêu cầu) hay phải mở shop xoá bằng extension.
        // CỐ Ý không DEFAULT: NULL = chưa lần ghé nào được báo.
        AddColumnIfMissing("shops", "orders_visit_at", "TEXT");
    }

    /// <summary>Thêm cột nếu thiếu; trả true nếu VỪA thêm (để chạy backfill 1 lần).</summary>
    private bool AddColumnIfMissing(string table, string column, string decl)
    {
        var exists = false;
        using (var c = _conn.CreateCommand())
        {
            c.CommandText = $"PRAGMA table_info({table})";
            using var rd = c.ExecuteReader();
            while (rd.Read())
                if (string.Equals(rd.GetString(1), column, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
        }
        if (!exists) ExecRaw($"ALTER TABLE {table} ADD COLUMN {column} {decl};");
        return !exists;
    }

    public void Dispose() { lock (_gate) _conn.Dispose(); }

    /// <summary>Connection doc ngan han: WAL cho phep query UI chay song song voi heartbeat/write tren connection chinh.</summary>
    private SqliteConnection OpenReadConnection()
    {
        var conn = new SqliteConnection(_readConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000; PRAGMA query_only=ON;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    /// <summary>Snapshot nhất quán của DB ra <paramref name="destPath"/> (VACUUM INTO) + checkpoint WAL để
    /// hub.db-wal khỏi phình. Dùng cho backup đêm. destPath phải CHƯA tồn tại (SQLite tự tạo).</summary>
    public void VacuumInto(string destPath)
    {
        lock (_gate)
        {
            try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
            using (var c = _conn.CreateCommand())
            {
                c.CommandText = "VACUUM INTO $p";
                c.Parameters.AddWithValue("$p", destPath);
                c.ExecuteNonQuery();
            }
            ExecRaw("PRAGMA wal_checkpoint(TRUNCATE);");
        }
    }

    // ── Schema ────────────────────────────────────────────────────────────────
    private void EnsureSchema()
    {
        ExecRaw(@"
CREATE TABLE IF NOT EXISTS leases(
  key TEXT PRIMARY KEY, bigseller_id TEXT, shop_id TEXT, sheet TEXT, op TEXT,
  machine_id TEXT, hostname TEXT, acquired_at TEXT, heartbeat_at TEXT, status TEXT);
CREATE TABLE IF NOT EXISTS account_leases(
  account_id TEXT PRIMARY KEY, machine_id TEXT, hostname TEXT, heartbeat_at TEXT);
CREATE TABLE IF NOT EXISTS account_home(
  account_id TEXT PRIMARY KEY, machine_id TEXT NOT NULL, hostname TEXT, updated_at TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS ledger(
  key TEXT PRIMARY KEY, bigseller_id TEXT, shop_id TEXT, sheet TEXT, op TEXT,
  completed_json TEXT, last_row INTEGER, status TEXT,
  last_machine_id TEXT, last_hostname TEXT, last_run_at TEXT, updated_at TEXT,
  machines_json TEXT DEFAULT '', skipped_json TEXT DEFAULT '');
CREATE TABLE IF NOT EXISTS machines(
  machine_id TEXT PRIMARY KEY, hostname TEXT, last_seen TEXT, app_version TEXT, max_brave INTEGER DEFAULT 0,
  update_requested_at TEXT DEFAULT '', update_requested_from TEXT DEFAULT '', update_status TEXT DEFAULT '',
  mode TEXT DEFAULT '', kind TEXT DEFAULT '', host_id TEXT DEFAULT '', outbox_pending INTEGER);
CREATE TABLE IF NOT EXISTS files(
  name TEXT PRIMARY KEY, version INTEGER, hash TEXT, size INTEGER, mtime TEXT,
  updated_by TEXT, updated_at TEXT);
CREATE TABLE IF NOT EXISTS machine_roles(
  machine_id TEXT PRIMARY KEY, role TEXT);
CREATE TABLE IF NOT EXISTS assignments(
  id TEXT PRIMARY KEY, bigseller_id TEXT, shop_id TEXT, sheet TEXT, op TEXT,
  target_machine_id TEXT, pinned INTEGER, status TEXT,
  claimed_by TEXT, claimed_host TEXT, last_error TEXT, created_at TEXT, updated_at TEXT,
  start_row INTEGER DEFAULT 0, end_row INTEGER DEFAULT 0, payload TEXT DEFAULT '',
  processes INTEGER DEFAULT 0, frame_size INTEGER DEFAULT 0, reload_seconds INTEGER DEFAULT 0,
  rest_min_sec INTEGER DEFAULT 0, rest_max_sec INTEGER DEFAULT 0,
  dismissed INTEGER DEFAULT 0);
CREATE TABLE IF NOT EXISTS search_products(
  item_id INTEGER PRIMARY KEY, json TEXT, machine_id TEXT, source_file TEXT, updated_at TEXT);
CREATE TABLE IF NOT EXISTS account_errors(
  account_id TEXT PRIMARY KEY, machine_id TEXT, hostname TEXT, reason TEXT, captcha_url TEXT, status TEXT, reported_at TEXT);
CREATE TABLE IF NOT EXISTS logs(
  id INTEGER PRIMARY KEY AUTOINCREMENT, machine_id TEXT, hostname TEXT, ts TEXT, level TEXT, text TEXT);
CREATE TABLE IF NOT EXISTS settings(
  key TEXT PRIMARY KEY, value TEXT);
CREATE TABLE IF NOT EXISTS revoked_machines(
  machine_id TEXT PRIMARY KEY, revoked_at TEXT);");

        // Bảng nghiệp vụ đơn hàng (partial ở HubDatabase.Shops.cs / HubDatabase.Orders.cs) + gương danh bạ tài
        // khoản Đơn hàng và kênh lệnh hub→suất đơn hàng (partial ở HubDatabase.OrdersAccounts.cs).
        EnsureShopsSchema();
        EnsureOrdersSchema();
        EnsureOrdersAccountsSchema();
        EnsurePickupAlertsSchema();
        // Hồ sơ KM của Shop dùng chung (partial ở HubDatabase.KmProfiles.cs) — khoá `login`, KHÔNG phải machine_id.
        EnsureKmProfilesSchema();
        EnsureKmKhungSchema();
    }

    // ── Settings (key/value; thay hub-server.json: admin PBKDF2, api token, cờ điều phối…) ──
    public string? GetSetting(string key)
    {
        lock (_gate)
        {
            using var c = _conn.CreateCommand();
            c.CommandText = "SELECT value FROM settings WHERE key=$k";
            c.Parameters.AddWithValue("$k", key);
            return c.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_gate)
        {
            using var c = _conn.CreateCommand();
            c.CommandText = "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v;";
            c.Parameters.AddWithValue("$k", key);
            c.Parameters.AddWithValue("$v", value ?? "");
            c.ExecuteNonQuery();
        }
    }

    public FleetSnapshot Fleet() => new()
    {
        Leases = ActiveLeases(),
        AccountLeases = ActiveAccountLeases(),
        Ledger = AllLedger(),
        Machines = AllMachines(),
        Roles = AllRoles(),
        Assignments = ListAssignments(),
        Interrupted = ListInterrupted(),
    };

    // ── Tiện ích ────────────────────────────────────────────────────────────────
    private void ExecRaw(string sql)
    {
        using var c = _conn.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }

    private static string Iso(DateTimeOffset d) => d.ToString("o");
    private static string? Iso(DateTimeOffset? d) => d?.ToString("o");
    private static string S(SqliteDataReader rd, int i) => rd.IsDBNull(i) ? "" : rd.GetString(i);
    private static DateTimeOffset D(SqliteDataReader rd, int i)
        => rd.IsDBNull(i) ? DateTimeOffset.MinValue
           : DateTimeOffset.TryParse(rd.GetString(i), out var d) ? d : DateTimeOffset.MinValue;

    private static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    /// <summary>Chuẩn hoá tên file thành đường dẫn TUYỆT ĐỐI an toàn nằm TRONG <paramref name="baseDir"/>.
    /// Chặn traversal ("..", "."), đường dẫn có ổ đĩa ("C:\..."), UNC, và alternate-data-stream ("tên:stream"),
    /// rồi chốt chặn cuối bằng kiểm tra prefix sau khi GetFullPath. null nếu tên xấu / thoát ra ngoài baseDir.</summary>
    private static string? SafeFullPath(string baseDir, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var rel = name.Replace('\\', '/').Trim('/');
        if (rel.Length == 0) return null;
        // Mỗi đoạn phải "lành": không rỗng/./.. và KHÔNG chứa ':' ("C:" rooted hoặc ADS "tên:stream").
        if (rel.Split('/').Any(seg => seg is "" or "." or ".." || seg.Contains(':'))) return null;

        var baseFull = Path.GetFullPath(baseDir);
        var full = Path.GetFullPath(Path.Combine(baseFull, rel.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = baseFull.EndsWith(Path.DirectorySeparatorChar) ? baseFull : baseFull + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
