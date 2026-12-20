using Shopee.Core.Platform;

namespace Shopee.Core.Tests;

/// <summary>
/// <see cref="DisplayKeepAwake"/> (GĐ7.2) — giữ máy thức + màn hình bật trong lúc có job Harvest: đếm số bên giữ, chỉ nhả khi bên
/// cuối cùng nhả; Dispose nhiều lần an toàn. Hàm Windows được thay bằng bản giả ghi lại cờ.
/// </summary>
public sealed class DisplayKeepAwakeTests
{
    private sealed class FakeSetter
    {
        private readonly SemaphoreSlim _signal = new(0);
        private readonly List<uint> _calls = [];
        public uint Set(uint flags)
        {
            lock (_calls) _calls.Add(flags);
            _signal.Release();
            return 0;
        }
        /// <summary>Chờ tới khi có thêm một lời gọi (thread giữ chạy nền).</summary>
        public bool WaitCall() => _signal.Wait(TimeSpan.FromSeconds(5));
        /// <summary>Không có lời gọi nào nữa trong một khoảng ngắn.</summary>
        public bool NoMoreCalls() => !_signal.Wait(TimeSpan.FromMilliseconds(250));
        public uint[] Snapshot() { lock (_calls) return _calls.ToArray(); }
    }

    private const uint Hold = DisplayKeepAwake.EsContinuous | DisplayKeepAwake.EsSystemRequired | DisplayKeepAwake.EsDisplayRequired;

    [Fact]
    public void GiuKhiCoBenGiu_NhaKhiBenCuoiNha_DisposeNhieuLanAnToan()
    {
        var fake = new FakeSetter();
        var keep = new DisplayKeepAwake(fake.Set);

        var a = keep.Acquire();
        Assert.True(fake.WaitCall());
        Assert.Equal([Hold], fake.Snapshot());                 // thức + MÀN HÌNH bật, liên tục
        var b = keep.Acquire();
        Assert.Equal(2, keep.Holders);
        Assert.True(fake.NoMoreCalls());                        // bên thứ hai không đặt lại

        a.Dispose();
        a.Dispose();                                            // Dispose lần hai không trừ thêm
        Assert.Equal(1, keep.Holders);
        Assert.True(fake.NoMoreCalls());                        // còn một bên giữ → CHƯA nhả

        b.Dispose();
        Assert.True(fake.WaitCall());
        Assert.Equal([Hold, DisplayKeepAwake.EsContinuous], fake.Snapshot());   // nhả: bỏ yêu cầu
        Assert.Equal(0, keep.Holders);

        keep.Acquire().Dispose();                               // giữ lại sau khi đã nhả hết
        Assert.True(fake.WaitCall());
        Assert.True(fake.WaitCall());
        Assert.Equal([Hold, DisplayKeepAwake.EsContinuous, Hold, DisplayKeepAwake.EsContinuous], fake.Snapshot());
    }

    [Fact]
    public void KhongCoHamHeThong_KhongLamGi_KhongNem()
    {
        var keep = new DisplayKeepAwake(null);
        using (keep.Acquire()) Assert.Equal(0, keep.Holders);
    }

    [Fact]
    public void HamHeThongNem_KhongLamHongNguoiGoi()
    {
        var keep = new DisplayKeepAwake(_ => throw new InvalidOperationException("boom"));
        using (keep.Acquire()) { }
        Assert.Equal(0, keep.Holders);
    }
}
