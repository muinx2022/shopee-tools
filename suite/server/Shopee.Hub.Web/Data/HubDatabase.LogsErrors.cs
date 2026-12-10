using Shopee.Core.Coordination;

namespace Shopee.Hub;

/// <summary>Phần HubDatabase: log tập trung nhiều máy. (Bảng <c>account_errors</c> vẫn được tạo nhưng không còn dùng.)</summary>
public sealed partial class HubDatabase
{
    // ── Log tập trung (nhiều máy gửi → Hub gom; giữ ~3000 dòng mới nhất) ──────────
    public void AppendLog(AppendLogRequest r)
    {
        if (string.IsNullOrWhiteSpace(r?.Text)) return;
        lock (_gate)
        {
            using (var c = _conn.CreateCommand())
            {
                c.CommandText = "INSERT INTO logs(machine_id,hostname,ts,level,text) VALUES($m,$h,$ts,$lv,$tx)";
                c.Parameters.AddWithValue("$m", r.MachineId ?? "");
                c.Parameters.AddWithValue("$h", r.Hostname ?? "");
                c.Parameters.AddWithValue("$ts", Iso(DateTimeOffset.UtcNow));
                c.Parameters.AddWithValue("$lv", string.IsNullOrWhiteSpace(r.Level) ? "info" : r.Level);
                c.Parameters.AddWithValue("$tx", r.Text);
                c.ExecuteNonQuery();
            }
            ExecRaw("DELETE FROM logs WHERE id <= (SELECT MAX(id) FROM logs) - 3000;");   // giữ 3000 mới nhất
        }
    }

    /// <summary>Log cho tab Log. after&lt;=0 → 'max' dòng MỚI NHẤT; after&gt;0 → các dòng id&gt;after (tăng dần).</summary>
    public List<LogEntry> GetLogs(long after, int max)
    {
        lock (_gate)
        {
            var list = new List<LogEntry>();
            using var c = _conn.CreateCommand();
            c.CommandText = after > 0
                ? "SELECT id,machine_id,hostname,ts,level,text FROM logs WHERE id > $a ORDER BY id ASC LIMIT $n"
                : "SELECT id,machine_id,hostname,ts,level,text FROM (SELECT * FROM logs ORDER BY id DESC LIMIT $n) ORDER BY id ASC";
            c.Parameters.AddWithValue("$a", after);
            c.Parameters.AddWithValue("$n", max);
            using var rd = c.ExecuteReader();
            while (rd.Read())
                list.Add(new LogEntry { Id = rd.GetInt64(0), MachineId = S(rd, 1), Hostname = S(rd, 2), Ts = D(rd, 3), Level = S(rd, 4), Text = S(rd, 5) });
            return list;
        }
    }

    public void ClearLogs() { lock (_gate) ExecRaw("DELETE FROM logs;"); }
}
