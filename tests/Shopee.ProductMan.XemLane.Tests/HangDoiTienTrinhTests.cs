using Shopee.ProductMan.XemLane;

namespace Shopee.ProductMan.XemLane.Tests;

public class HangDoiTienTrinhTests
{
    private static List<ViecHangDoi> SauViec()
        => Enumerable.Range(0, 6).Select(i => new ViecHangDoi("v" + i, null, new LoSpTienTrinh(i, "s", "s", Array.Empty<SpCanGan>()))).ToList();

    [Fact]
    public async Task SauViec_N3_K2_KhongQua3DangChay_Du6Xong()
    {
        var hang = new HangDoiTienTrinh(SauViec());
        var dang = 0;
        var max = 0;
        var (xong, loi, dung, _) = await HangDoiTienTrinh.ChayAsync(hang, 3, async (_, v, ct) =>
        {
            var n = Interlocked.Increment(ref dang);
            int cu;
            do { cu = max; } while (n > cu && Interlocked.CompareExchange(ref max, n, cu) != cu);
            await Task.Delay(30, ct);
            Interlocked.Decrement(ref dang);
            return KetCucViecTienTrinh.Xong;
        }, null, CancellationToken.None);

        Assert.Equal(6, xong);
        Assert.Equal(0, loi);
        Assert.False(dung);
        Assert.True(hang.MaxDangChay <= 3);
        Assert.True(max <= 3);
        Assert.Equal(6, hang.DaXong.Count);
    }

    [Fact]
    public async Task Worker2Chet_ViecChuaXongDuocGiaoLai_ViecDaXongKhongLamLai()
    {
        var hang = new HangDoiTienTrinh(SauViec());
        var lanLam = new Dictionary<string, int>(StringComparer.Ordinal);
        var khoa = new object();
        var (xong, _, _, _) = await HangDoiTienTrinh.ChayAsync(hang, 3, async (slot, v, ct) =>
        {
            lock (khoa) { lanLam[v.Id] = lanLam.GetValueOrDefault(v.Id) + 1; }
            await Task.Delay(20, ct);
            if (v.Id == "v1" && lanLam[v.Id] == 1)
                return KetCucViecTienTrinh.LoiGiaoLai;
            return KetCucViecTienTrinh.Xong;
        }, null, CancellationToken.None);

        Assert.Equal(6, xong);
        Assert.Equal(6, hang.DaXong.Count);
    }

    [Fact]
    public async Task ChoSlotSau_Slot1XongMaChuaMoCong_Slot2KhongLam()
    {
        var hang = new HangDoiTienTrinh(SauViec());
        var cong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot2 = 0;
        var (xong, _, _, _) = await HangDoiTienTrinh.ChayAsync(hang, 2, (slot, _, _) =>
        {
            if (slot == 2) Interlocked.Increment(ref slot2);
            return Task.FromResult<KetQuaLamViec>(KetCucViecTienTrinh.Xong);
        }, null, CancellationToken.None, cong.Task);

        Assert.Equal(0, slot2);
        Assert.Equal(6, xong);
    }

    [Fact]
    public async Task DungCaLuot_GiuLyDoCaptchaSlot()
    {
        var hang = new HangDoiTienTrinh(SauViec());
        var (_, _, dung, lyDo) = await HangDoiTienTrinh.ChayAsync(hang, 2, async (slot, _, ct) =>
        {
            if (slot == 1) await Task.Delay(80, ct);
            return slot == 2
                ? new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, "captcha ở tiến trình 2", "captcha")
                : KetCucViecTienTrinh.Xong;
        }, null, CancellationToken.None);
        Assert.True(dung);
        Assert.Equal("captcha ở tiến trình 2", lyDo);
    }

    [Fact]
    public async Task Slot2LuonLoi_KhongTuLayLai_Slot1Lam_DuXong()
    {
        var viec = Enumerable.Range(0, 2)
            .Select(i => new ViecHangDoi("v" + i, null, new LoSpTienTrinh(i, "s", "s", Array.Empty<SpCanGan>())))
            .ToList();
        var hang = new HangDoiTienTrinh(viec);
        var lanSlot2 = 0;
        var (xong, loi, dung, _) = await HangDoiTienTrinh.ChayAsync(hang, 2, async (slot, v, ct) =>
        {
            await Task.Delay(25, ct);
            if (slot == 2)
            {
                Interlocked.Increment(ref lanSlot2);
                return KetCucViecTienTrinh.LoiGiaoLai;
            }
            return KetCucViecTienTrinh.Xong;
        }, null, CancellationToken.None);

        Assert.False(dung);
        Assert.Equal(2, xong);
        Assert.Equal(0, loi);
        Assert.Equal(2, hang.DaXong.Count);
        Assert.True(lanSlot2 <= 2, "slot 2 không được tự lấy lại đến hết 3 lần giao: " + lanSlot2);
    }

    [Fact]
    public async Task TamNgatSlot2_Slot1LamHetViec()
    {
        var hang = new HangDoiTienTrinh(SauViec());
        hang.TamNgatSlot(2);
        var slot2 = 0;
        var (xong, loi, _, _) = await HangDoiTienTrinh.ChayAsync(hang, 2, (slot, _, _) =>
        {
            if (slot == 2) Interlocked.Increment(ref slot2);
            return Task.FromResult<KetQuaLamViec>(KetCucViecTienTrinh.Xong);
        }, null, CancellationToken.None, slotTamNgat: new[] { 2 });

        Assert.Equal(0, slot2);
        Assert.Equal(6, xong);
        Assert.Equal(0, loi);
    }

    [Fact]
    public async Task RateLimit_KhongGiaoLaiNgayTrongHang()
    {
        var hang = new HangDoiTienTrinh(SauViec().Take(1).ToList());
        var lan = 0;
        var (xong, loi, dung, _) = await HangDoiTienTrinh.ChayAsync(hang, 2, (_, _, _) =>
        {
            Interlocked.Increment(ref lan);
            return Task.FromResult(new KetQuaLamViec(KetCucViecTienTrinh.LoiGiaoLai, null, "rate-limit"));
        }, null, CancellationToken.None);

        Assert.False(dung);
        Assert.Equal(0, xong);
        Assert.Equal(1, lan);
        Assert.Empty(hang.DaXong);
        _ = loi;
    }

    [Fact]
    public async Task SauLo_N2_Lo2RateLimit_KhongRutLoConLai()
    {
        var hang = new HangDoiTienTrinh(SauViec());
        var daLam = new HashSet<string>(StringComparer.Ordinal);
        var khoa = new object();
        var (xong, _, dung, _) = await HangDoiTienTrinh.ChayAsync(hang, 2, async (_, v, ct) =>
        {
            lock (khoa) daLam.Add(v.Id);
            if (v.Id == "v1")
                return new KetQuaLamViec(KetCucViecTienTrinh.LoiGiaoLai, null, "rate-limit");
            await Task.Delay(200, ct);
            return KetCucViecTienTrinh.Xong;
        }, null, CancellationToken.None);

        Assert.False(dung);
        Assert.True(xong <= 1);
        lock (khoa)
        {
            Assert.DoesNotContain("v2", daLam);
            Assert.DoesNotContain("v3", daLam);
            Assert.DoesNotContain("v4", daLam);
            Assert.DoesNotContain("v5", daLam);
            Assert.Contains("v1", daLam);
        }
        Assert.True(hang.SoViecConLai >= 4, "lô chưa rút phải còn trong hàng: " + hang.SoViecConLai);
        Assert.True(hang.DangNgungRutLoMoi);
    }

    [Fact]
    public async Task Forbidden_KhongGiaoLaiBaLan_KhongRutLoMoi()
    {
        var hang = new HangDoiTienTrinh(SauViec());
        var lanV1 = 0;
        var daLam = new HashSet<string>(StringComparer.Ordinal);
        var khoa = new object();
        var (_, _, dung, _) = await HangDoiTienTrinh.ChayAsync(hang, 2, async (_, v, ct) =>
        {
            lock (khoa) daLam.Add(v.Id);
            if (v.Id == "v1")
            {
                Interlocked.Increment(ref lanV1);
                return new KetQuaLamViec(KetCucViecTienTrinh.LoiGiaoLai, null, "forbidden");
            }
            await Task.Delay(200, ct);
            return KetCucViecTienTrinh.Xong;
        }, null, CancellationToken.None);

        Assert.False(dung);
        Assert.Equal(1, lanV1);
        lock (khoa)
        {
            Assert.DoesNotContain("v2", daLam);
            Assert.DoesNotContain("v3", daLam);
            Assert.DoesNotContain("v4", daLam);
            Assert.DoesNotContain("v5", daLam);
        }
        Assert.True(hang.DangNgungRutLoMoi);
    }

    [Fact]
    public async Task CoTienTrien_ResetTranGiaoLai_HonBaLanGiaoVanXong()
    {
        var hang = new HangDoiTienTrinh([new ViecHangDoi("v0", null, new LoSpTienTrinh(0, "s", "s", Array.Empty<SpCanGan>()))]);
        var lan = 0;
        var (xong, loi, dung, _) = await HangDoiTienTrinh.ChayAsync(hang, 1, (_, _, _) =>
        {
            var n = Interlocked.Increment(ref lan);
            if (n <= 5)
                return Task.FromResult(new KetQuaLamViec(KetCucViecTienTrinh.LoiGiaoLai, CoTienTrien: true));
            return Task.FromResult<KetQuaLamViec>(KetCucViecTienTrinh.Xong);
        }, null, CancellationToken.None);

        Assert.False(dung);
        Assert.Equal(6, lan);
        Assert.Equal(1, xong);
        Assert.Equal(0, loi);
        Assert.Contains("v0", hang.DaXong);
    }

    [Fact]
    public async Task KhongTienTrien_DungTranBaLan_BoViec()
    {
        var hang = new HangDoiTienTrinh([new ViecHangDoi("v0", null, new LoSpTienTrinh(0, "s", "s", Array.Empty<SpCanGan>()))]);
        var lan = 0;
        var (xong, loi, dung, _) = await HangDoiTienTrinh.ChayAsync(hang, 1, (_, _, _) =>
        {
            Interlocked.Increment(ref lan);
            return Task.FromResult(new KetQuaLamViec(KetCucViecTienTrinh.LoiGiaoLai, CoTienTrien: false));
        }, null, CancellationToken.None);

        Assert.False(dung);
        Assert.Equal(ChiaViecTienTrinh.TranGiaoLai, lan);
        Assert.Equal(0, xong);
        Assert.Equal(1, loi);
        Assert.Empty(hang.DaXong);
    }

    [Fact]
    public async Task CoTienTrienRoiKhongTienTrien_DemLaiTuDauDuBaLan()
    {
        var hang = new HangDoiTienTrinh([new ViecHangDoi("v0", null, new LoSpTienTrinh(0, "s", "s", Array.Empty<SpCanGan>()))]);
        var lan = 0;
        var (xong, loi, dung, _) = await HangDoiTienTrinh.ChayAsync(hang, 1, (_, _, _) =>
        {
            var n = Interlocked.Increment(ref lan);
            return Task.FromResult(new KetQuaLamViec(KetCucViecTienTrinh.LoiGiaoLai, CoTienTrien: n <= 2));
        }, null, CancellationToken.None);

        Assert.False(dung);
        Assert.Equal(2 + ChiaViecTienTrinh.TranGiaoLai, lan);
        Assert.Equal(0, xong);
        Assert.Equal(1, loi);
    }

    [Fact]
    public async Task ChoSlotSau_Slot1TamNgatKhiConViec_MoCongChoSlot2HoanTat()
    {
        var hang = new HangDoiTienTrinh(SauViec());
        var cong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slot2Lam = 0;
        var (xong, loi, dung, _) = await HangDoiTienTrinh.ChayAsync(
            hang, 2,
            (slot, _, _) =>
            {
                if (slot == 2) Interlocked.Increment(ref slot2Lam);
                return Task.FromResult<KetQuaLamViec>(KetCucViecTienTrinh.Xong);
            },
            null,
            CancellationToken.None,
            choSlotSau: cong.Task,
            slotTamNgat: new[] { 1 });

        Assert.False(dung);
        Assert.Equal(0, loi);
        Assert.Equal(6, xong);
        Assert.Equal(6, slot2Lam);
    }

    [Fact]
    public void DanhDauBatDauGanVaConLoChuaBatDau_DungMotLoCuoiFalse()
    {
        // 3 lô được 3 worker ThuLay cùng lúc từ t=0 (hang rỗng) → 2 lô đầu true, lô cuối vào sau cùng false.
        var hang = new HangDoiTienTrinh(SauViec().Take(3).ToList());
        var v1 = hang.ThuLay(3, 1)!;
        var v2 = hang.ThuLay(3, 2)!;
        var v3 = hang.ThuLay(3, 3)!;
        Assert.Equal(0, hang.SoViecConLai);
        Assert.True(hang.DanhDauBatDauGanVaConLoChuaBatDau(v1));
        Assert.True(hang.DanhDauBatDauGanVaConLoChuaBatDau(v2));
        Assert.False(hang.DanhDauBatDauGanVaConLoChuaBatDau(v3));

        // 1 lô duy nhất do slot 2 chạy (sau khi slot 1 tạm ngắt) → skipSync = false.
        var hang1 = new HangDoiTienTrinh(SauViec().Take(1).ToList());
        hang1.TamNgatSlot(1);
        var chi1 = hang1.ThuLay(2, 2)!;
        Assert.False(hang1.DanhDauBatDauGanVaConLoChuaBatDau(chi1));
    }
}
