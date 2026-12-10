using Shopee.Core.Coordination;

namespace Shopee.Hub.Web.Services;

/// <summary>Loại tin của cảnh báo máy: máy vừa rơi mất nhịp, hoặc máy đã nối lại.</summary>
internal enum LoaiTinMay
{
    MatNhip,
    TroLai,
}

/// <summary>Một tin cần bắn về webhook. <see cref="SoViec"/> = số việc máy đang giữ LÚC PHÁT HIỆN (tin "trở lại"
/// nhắc lại đúng con số của tin đi trước để người đọc nối được hai tin).</summary>
internal sealed record TinMayOffline(
    LoaiTinMay Loai, string MachineId, string Hostname, int SoViec, TimeSpan MatNhip);

/// <summary>
/// LÕI THUẦN của cảnh báo "máy rơi offline khi đang giữ việc" (H1.3) — tách khỏi <see cref="MachineOfflineWatchService"/>
/// để test được không cần dựng host/webhook.
/// <para>Chống spam bằng <c>daBao</c>: mỗi EPISODE offline chỉ ra đúng 1 tin; máy nối lại ra đúng 1 tin "trở lại"
/// rồi xoá khỏi tập. Tập này nằm trong bộ nhớ service → hub restart là mất, và lượt quét đầu sau restart CÓ THỂ
/// báo lại một lần cho máy vẫn đang offline-giữ-việc. Chấp nhận có chủ ý (đổi lại: không phải thêm bảng DB).</para>
/// <para>MỌI so sánh thời gian ở đây đều là ĐỒNG HỒ HUB với mốc do HUB ghi (<c>machines.last_seen</c>,
/// <c>account_leases.heartbeat_at</c>) — không có phép so mốc chéo máy nào.</para>
/// </summary>
internal static class MachineOfflineWatch
{
    /// <summary>
    /// Số việc máy <paramref name="machineId"/> đang GIỮ = số khoá tài khoản (<see cref="FleetSnapshot.AccountLeases"/>,
    /// khoá <c>orders:&lt;login&gt;</c> của module Đơn hàng) còn tươi mang id máy đó. Mỗi khoá = một tài khoản đang chạy.
    /// <para>GIỚI HẠN đã biết: snapshot chỉ liệt kê khoá còn trong <c>StaleAccount</c> (5 phút) mà ngưỡng cảnh báo mặc định
    /// là 10 phút — máy chết đột ngột thì khoá của nó rơi khỏi snapshot TRƯỚC khi quá ngưỡng. Vì vậy <see cref="Quet"/>
    /// nhớ số việc đọc được ở lượt quét CUỐI lúc máy còn nối (tham số <c>nho</c>) và dùng số đó khi máy đã offline.</para>
    /// </summary>
    public static int SoViecDangGiu(FleetSnapshot f, string machineId, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(machineId)) return 0;
        return f.AccountLeases.Count(l => l.MachineId == machineId);
    }

    /// <summary>
    /// Quét một lượt. <paramref name="daBao"/> = tập máy ĐANG trong episode đã báo (machineId → số việc lúc báo);
    /// hàm này TỰ CẬP NHẬT tập đó (thêm khi báo mất nhịp, gỡ khi báo trở lại / khi máy biến mất khỏi bảng).
    /// <paramref name="nho"/> (tuỳ chọn) = số việc đọc được ở lượt quét gần nhất lúc máy còn nối; máy offline thì lấy
    /// MAX(số hiện tại, số nhớ) — xem giới hạn ở <see cref="SoViecDangGiu"/>. Trả danh sách tin cần gửi — rỗng là
    /// bình thường (không có gì đổi).
    /// </summary>
    /// <param name="nguong">Mất nhịp quá ngưỡng này mới coi là offline.</param>
    public static List<TinMayOffline> Quet(
        FleetSnapshot f, DateTimeOffset now, TimeSpan nguong, Dictionary<string, int> daBao,
        Dictionary<string, int>? nho = null)
    {
        var tin = new List<TinMayOffline>();

        foreach (var m in f.Machines)
        {
            var matNhip = now - m.LastSeen;
            var host = string.IsNullOrWhiteSpace(m.Hostname) ? m.MachineId : m.Hostname;

            if (matNhip > nguong)
            {
                if (daBao.ContainsKey(m.MachineId)) continue;   // episode này đã báo rồi → im
                var soViec = SoViecDangGiu(f, m.MachineId, now);
                if (nho is not null && nho.TryGetValue(m.MachineId, out var daNho)) soViec = Math.Max(soViec, daNho);
                if (soViec <= 0) continue;                      // máy tắt mà không giữ việc gì → không phải sự cố
                daBao[m.MachineId] = soViec;
                tin.Add(new TinMayOffline(LoaiTinMay.MatNhip, m.MachineId, host, soViec, matNhip));
            }
            else
            {
                nho?.Remove(m.MachineId);
                if (nho is not null)
                {
                    var dangGiu = SoViecDangGiu(f, m.MachineId, now);
                    if (dangGiu > 0) nho[m.MachineId] = dangGiu;
                }
                if (daBao.Remove(m.MachineId, out var soViecCu))
                    tin.Add(new TinMayOffline(LoaiTinMay.TroLai, m.MachineId, host, soViecCu, matNhip));
            }
        }

        // Máy bị xoá khỏi fleet (admin bấm "Xoá & chặn" / client "Ngắt kết nối") khi đang trong episode: dọn tập
        // cho sạch nhưng KHÔNG bắn "đã trở lại" — nó không trở lại, nó biến mất.
        if (daBao.Count > 0 || nho is { Count: > 0 })
        {
            var conSong = f.Machines.Select(m => m.MachineId).ToHashSet(StringComparer.Ordinal);
            foreach (var id in daBao.Keys.Where(id => !conSong.Contains(id)).ToList()) daBao.Remove(id);
            if (nho is not null)
                foreach (var id in nho.Keys.Where(id => !conSong.Contains(id)).ToList()) nho.Remove(id);
        }

        return tin;
    }
}
