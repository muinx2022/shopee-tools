using Shopee.Core.Coordination;
using Shopee.Hub.Web.Services;
using XuLyDonShopee.Core.Services;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// Cảnh báo "máy client rơi offline khi đang giữ việc" (H1.3) — lõi thuần <see cref="MachineOfflineWatch"/>.
/// Bất biến chính: MỖI episode offline ra ĐÚNG 1 tin, máy nối lại ra ĐÚNG 1 tin nữa, quét thêm bao nhiêu lượt
/// cũng không sinh tin lặp.
/// </summary>
public sealed class MachineOfflineWatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 6, 10, 0, 0, TimeSpan.FromHours(7));
    private static readonly TimeSpan Nguong = TimeSpan.FromMinutes(10);

    private static MachinePresence May(string id, string host, DateTimeOffset lastSeen) =>
        new() { MachineId = id, Hostname = host, LastSeen = lastSeen };

    private static AccountLease Khoa(string machineId, string acct = "orders:a") =>
        new() { AccountId = acct, MachineId = machineId, Hostname = machineId, HeartbeatAt = Now };

    // ===== 1. CA CHÍNH: mất nhịp → 1 tin; quét lại → im; nối lại → 1 tin "trở lại"; quét lại → im =====
    [Fact]
    public void MayGiuViecMatNhip_DungMotTin_NoiLaiThemDungMotTin()
    {
        var daBao = new Dictionary<string, int>(StringComparer.Ordinal);
        var chet = new FleetSnapshot
        {
            Machines = [May("m1", "PC-01", Now.AddMinutes(-30))],
            AccountLeases = [Khoa("m1")],
        };

        var lan1 = MachineOfflineWatch.Quet(chet, Now, Nguong, daBao);
        var tin = Assert.Single(lan1);
        Assert.Equal(LoaiTinMay.MatNhip, tin.Loai);
        Assert.Equal("PC-01", tin.Hostname);
        Assert.Equal(1, tin.SoViec);
        Assert.Equal(30, (int)tin.MatNhip.TotalMinutes);

        // Quét thêm 3 lượt nữa trong CÙNG episode → không tin nào (đây là chốt chống spam).
        Assert.Empty(MachineOfflineWatch.Quet(chet, Now.AddMinutes(1), Nguong, daBao));
        Assert.Empty(MachineOfflineWatch.Quet(chet, Now.AddMinutes(2), Nguong, daBao));
        Assert.Empty(MachineOfflineWatch.Quet(chet, Now.AddMinutes(3), Nguong, daBao));

        // Máy nối lại (nhịp tươi) → đúng 1 tin "trở lại", nhắc lại số việc của tin đi trước.
        var song = new FleetSnapshot
        {
            Machines = [May("m1", "PC-01", Now.AddSeconds(-5))],
            AccountLeases = [Khoa("m1")],
        };
        var tinVe = Assert.Single(MachineOfflineWatch.Quet(song, Now, Nguong, daBao));
        Assert.Equal(LoaiTinMay.TroLai, tinVe.Loai);
        Assert.Equal(1, tinVe.SoViec);

        // Và các lượt sau đó im hẳn.
        Assert.Empty(MachineOfflineWatch.Quet(song, Now, Nguong, daBao));
        Assert.Empty(daBao);
    }

    // ===== 2. Máy tắt mà KHÔNG ôm việc gì = chuyện thường (hết ca) → không báo =====
    [Fact]
    public void MayOfflineKhongGiuViec_KhongBaoGi()
    {
        var daBao = new Dictionary<string, int>(StringComparer.Ordinal);
        var snap = new FleetSnapshot { Machines = [May("m1", "PC-01", Now.AddHours(-3))] };

        Assert.Empty(MachineOfflineWatch.Quet(snap, Now, Nguong, daBao));
        Assert.Empty(daBao);
    }

    // ===== 3. Chưa quá ngưỡng thì chưa báo (biên đóng/mở) =====
    [Fact]
    public void ChuaQuaNguong_ChuaBao_QuaNguongMoiBao()
    {
        var daBao = new Dictionary<string, int>(StringComparer.Ordinal);
        FleetSnapshot Snap(int phutMatNhip) => new()
        {
            Machines = [May("m1", "PC-01", Now.AddMinutes(-phutMatNhip))],
            AccountLeases = [Khoa("m1")],
        };

        Assert.Empty(MachineOfflineWatch.Quet(Snap(10), Now, Nguong, daBao));   // đúng ngưỡng → CHƯA báo
        Assert.Single(MachineOfflineWatch.Quet(Snap(11), Now, Nguong, daBao));  // quá ngưỡng → báo
    }

    // ===== 4. Khoá tài khoản rơi khỏi snapshot (StaleAccount 5') trước ngưỡng cảnh báo (10') → dùng số đã NHỚ =====
    [Fact]
    public void KhoaDaRungKhoiSnapshot_VanBaoNhoSoViecLucConSong()
    {
        var daBao = new Dictionary<string, int>(StringComparer.Ordinal);
        var nho = new Dictionary<string, int>(StringComparer.Ordinal);
        var song = new FleetSnapshot
        {
            Machines = [May("m1", "PC-01", Now)],
            AccountLeases = [Khoa("m1", "orders:a"), Khoa("m1", "orders:b")],
        };
        Assert.Empty(MachineOfflineWatch.Quet(song, Now, Nguong, daBao, nho));
        Assert.Equal(2, nho["m1"]);

        // 12' sau: máy mất nhịp, khoá đã rơi khỏi snapshot (hub chỉ liệt kê khoá còn tươi).
        var chet = new FleetSnapshot { Machines = [May("m1", "PC-01", Now)] };
        var tin = Assert.Single(MachineOfflineWatch.Quet(chet, Now.AddMinutes(12), Nguong, daBao, nho));
        Assert.Equal(2, tin.SoViec);
    }

    [Fact]
    public void KhongCoNho_KhoaDaRung_KhongBaoGi()
    {
        var snap = new FleetSnapshot { Machines = [May("m1", "PC-01", Now.AddMinutes(-12))] };
        Assert.Empty(MachineOfflineWatch.Quet(snap, Now, Nguong, new Dictionary<string, int>(StringComparer.Ordinal)));
    }

    // ===== 5. Máy bị XOÁ khỏi fleet giữa episode → dọn tập nhưng KHÔNG bắn "đã trở lại" =====
    [Fact]
    public void MayBienMatKhoiBang_KhongBanTinTroLai()
    {
        var daBao = new Dictionary<string, int>(StringComparer.Ordinal);
        var chet = new FleetSnapshot
        {
            Machines = [May("m1", "PC-01", Now.AddMinutes(-30))],
            AccountLeases = [Khoa("m1")],
        };
        Assert.Single(MachineOfflineWatch.Quet(chet, Now, Nguong, daBao));

        // Admin bấm "Xoá & chặn" → máy không còn trong bảng.
        Assert.Empty(MachineOfflineWatch.Quet(new FleetSnapshot(), Now, Nguong, daBao));
        Assert.Empty(daBao);
    }

    // ===== 6. Đếm việc = số khoá tài khoản của ĐÚNG máy đó =====
    [Fact]
    public void SoViecDangGiu_DemKhoaCuaDungMayDo()
    {
        var snap = new FleetSnapshot
        {
            Machines = [May("m1", "PC-01", Now), May("m2", "PC-02", Now)],
            AccountLeases = [Khoa("m1", "orders:a"), Khoa("m1", "orders:b"), Khoa("m2", "orders:c")],
        };

        Assert.Equal(2, MachineOfflineWatch.SoViecDangGiu(snap, "m1", Now));
        Assert.Equal(1, MachineOfflineWatch.SoViecDangGiu(snap, "m2", Now));
        Assert.Equal(0, MachineOfflineWatch.SoViecDangGiu(snap, "", Now));
    }

    // ===== 7. Ngưỡng người dùng nhập: kẹp trong [min,max], rác → mặc định =====
    [Theory]
    [InlineData("15", 15)]
    [InlineData("0", MachineOfflineWatchService.NguongMinPhut)]
    [InlineData("-5", MachineOfflineWatchService.NguongMinPhut)]
    [InlineData("99999", MachineOfflineWatchService.NguongMaxPhut)]
    [InlineData("", MachineOfflineWatchService.NguongMacDinhPhut)]
    [InlineData(null, MachineOfflineWatchService.NguongMacDinhPhut)]
    [InlineData("mười", MachineOfflineWatchService.NguongMacDinhPhut)]
    public void KepNguong_KepVaLuiVeMacDinh(string? raw, int mong)
        => Assert.Equal(mong, MachineOfflineWatchService.KepNguong(raw));

    // ===== 8. Nội dung 2 tin: đủ máy · thời lượng · số việc, và không in "null" khi thiếu tên =====
    [Fact]
    public void TinNhan_DuThongTinNguoiTrucCan()
    {
        var luc = new DateTime(2026, 8, 6, 10, 30, 0);
        var mat = OrderNotifyService.TaoTinNhanMayMatNhip("PC-01", 3, TimeSpan.FromMinutes(95), luc);
        Assert.Contains("PC-01", mat, StringComparison.Ordinal);
        Assert.Contains("1 giờ 35 phút", mat, StringComparison.Ordinal);
        Assert.Contains("3 việc", mat, StringComparison.Ordinal);
        Assert.Contains("06/08/2026 10:30", mat, StringComparison.Ordinal);

        var ve = OrderNotifyService.TaoTinNhanMayTroLai("PC-01", 3, luc);
        Assert.Contains("đã nối lại", ve, StringComparison.Ordinal);
        Assert.Contains("3 việc", ve, StringComparison.Ordinal);

        // Thiếu tên máy / thời lượng bé → vẫn ra tin đọc được, không có chữ "null".
        var thieu = OrderNotifyService.TaoTinNhanMayMatNhip("", 0, TimeSpan.FromSeconds(20), luc);
        Assert.Contains("?", thieu, StringComparison.Ordinal);
        Assert.Contains("<1 phút", thieu, StringComparison.Ordinal);
        Assert.DoesNotContain("null", thieu, StringComparison.OrdinalIgnoreCase);
    }
}
