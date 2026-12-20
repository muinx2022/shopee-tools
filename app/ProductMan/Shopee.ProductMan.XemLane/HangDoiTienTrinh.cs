using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Shopee.ProductMan.XemLane;

/// <summary>Một việc trong hàng: phần chia đều hoặc một lô K.</summary>
internal sealed class ViecHangDoi
{
    public ViecHangDoi(string id, PhanViecTienTrinh? phan, LoSpTienTrinh? lo)
    {
        Id = id;
        Phan = phan;
        Lo = lo;
        SpConLai = (lo?.Sp ?? phan?.Sp ?? Array.Empty<SpCanGan>()).ToList();
        ShopConLai = (phan?.KhoaShop ?? (lo is null ? Array.Empty<string>() : new[] { lo.KhoaShop })).ToList();
    }

    /// <summary>Một shop = một việc (Đồng bộ / Xoá bản nháp / Auto Upload).</summary>
    public ViecHangDoi(string id, string khoaShop)
    {
        Id = id;
        SpConLai = [];
        ShopConLai = [khoaShop];
    }

    public string Id { get; }
    public PhanViecTienTrinh? Phan { get; }
    public LoSpTienTrinh? Lo { get; }
    public int SoLanGiao { get; set; }
    /// <summary>SP chưa xong của việc này (Gắn video). Giao lại chỉ phần còn lại.</summary>
    public List<SpCanGan> SpConLai { get; }
    /// <summary>Shop chưa xong (Đồng bộ / Xoá bản nháp).</summary>
    public List<string> ShopConLai { get; }
}

/// <summary>Kết cục một lần worker làm một việc.</summary>
internal enum KetCucViecTienTrinh
{
    Xong,
    LoiGiaoLai,
    DungCaLuot,
}

/// <summary>Kết cục kèm lý do / loại lỗi để người dùng thấy captcha ở slot nào.</summary>
internal readonly record struct KetQuaLamViec(KetCucViecTienTrinh KetCuc, string? LyDo = null, string? Loai = null)
{
    public static implicit operator KetQuaLamViec(KetCucViecTienTrinh kc) => new(kc);
}

/// <summary>
/// Hàng đợi việc + giao lại khi tiến trình lỗi (mục 3.6). Có khoá; không giao cùng một việc cho hai worker đang chạy.
/// Thân worker giả được — không cần Brave.
/// Gắn video từng shop: mỗi shop một hàng; host gọi <see cref="ChayAsync"/> lại shop sau, phiên worker giữ ở host.
/// </summary>
internal sealed class HangDoiTienTrinh
{
    private readonly object _khoa = new();
    private readonly Queue<ViecHangDoi> _hang = new();
    private readonly HashSet<string> _dangGiao = new(StringComparer.Ordinal);
    private readonly HashSet<string> _daXong = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _soLanGiao = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _slotLoiGanNhat = new(StringComparer.Ordinal);
    private readonly HashSet<int> _slotTrongVong = new();
    private readonly HashSet<int> _slotTamNgat = new();
    private int _dangChay;
    private int _maxDangChay;
    private bool _ngungRutLoMoi;

    public HangDoiTienTrinh(IEnumerable<ViecHangDoi> viec)
    {
        foreach (var v in viec) _hang.Enqueue(v);
    }

    public int SoViecConLai
    {
        get { lock (_khoa) return _hang.Count; }
    }

    public int MaxDangChay
    {
        get { lock (_khoa) return _maxDangChay; }
    }

    public IReadOnlyCollection<string> DaXong
    {
        get { lock (_khoa) return _daXong.ToArray(); }
    }

    /// <summary>Tạm ngắt một tiến trình: không giao việc mới cho slot đó.</summary>
    public void TamNgatSlot(int slot)
    {
        lock (_khoa) _slotTamNgat.Add(slot);
    }

    public bool SlotTamNgat(int slot)
    {
        lock (_khoa) return _slotTamNgat.Contains(slot);
    }

    internal void BaoSlotVaoVong(int slot)
    {
        lock (_khoa) _slotTrongVong.Add(slot);
    }

    internal void BaoSlotRoiVong(int slot)
    {
        lock (_khoa) _slotTrongVong.Remove(slot);
    }

    /// <summary>Lấy việc kế nếu hàng còn và chưa vượt trần số việc đang chạy. Null = hết việc hoặc đang đủ N.
    /// Không giao lại cho đúng slot vừa lỗi khi còn slot khác sống.</summary>
    public ViecHangDoi? ThuLay(int tranSongSong, int slot = 0)
    {
        lock (_khoa)
        {
            if (slot > 0 && _slotTamNgat.Contains(slot)) return null;
            if (_ngungRutLoMoi) return null;
            if (_dangChay >= tranSongSong) return null;
            var boQua = new List<ViecHangDoi>();
            ViecHangDoi? lay = null;
            while (_hang.Count > 0)
            {
                var v = _hang.Dequeue();
                if (_daXong.Contains(v.Id) || _dangGiao.Contains(v.Id)) continue;
                if (slot > 0
                    && _slotLoiGanNhat.TryGetValue(v.Id, out var slotLoi)
                    && slotLoi == slot
                    && ConSlotKhacSong(slot))
                {
                    boQua.Add(v);
                    continue;
                }
                _dangGiao.Add(v.Id);
                _dangChay++;
                if (_dangChay > _maxDangChay) _maxDangChay = _dangChay;
                v.SoLanGiao = _soLanGiao.TryGetValue(v.Id, out var n) ? n + 1 : 1;
                _soLanGiao[v.Id] = v.SoLanGiao;
                lay = v;
                break;
            }
            foreach (var v in boQua) _hang.Enqueue(v);
            return lay;
        }
    }

    private bool ConSlotKhacSong(int slot)
    {
        foreach (var s in _slotTrongVong)
        {
            if (s != slot && !_slotTamNgat.Contains(s)) return true;
        }
        return false;
    }

    public void BaoXong(ViecHangDoi v)
    {
        lock (_khoa)
        {
            _dangGiao.Remove(v.Id);
            _daXong.Add(v.Id);
            if (_dangChay > 0) _dangChay--;
        }
    }

    /// <summary>Việc chưa xong trả lại hàng, trừ khi đã giao quá <see cref="ChiaViecTienTrinh.TranGiaoLai"/> lần.</summary>
    public bool BaoLoiGiaoLai(ViecHangDoi v, int slot = 0)
    {
        lock (_khoa)
        {
            _dangGiao.Remove(v.Id);
            if (_dangChay > 0) _dangChay--;
            if (_daXong.Contains(v.Id)) return false;
            var lan = _soLanGiao.TryGetValue(v.Id, out var n) ? n : v.SoLanGiao;
            if (lan >= ChiaViecTienTrinh.TranGiaoLai) return false;
            if (slot > 0) _slotLoiGanNhat[v.Id] = slot;
            _hang.Enqueue(v);
            return true;
        }
    }

    public void BaoLoiHetLuot(ViecHangDoi v)
    {
        lock (_khoa)
        {
            _dangGiao.Remove(v.Id);
            if (_dangChay > 0) _dangChay--;
        }
    }

    public bool HangTrongVaKhongAiChay
    {
        get { lock (_khoa) return _hang.Count == 0 && _dangChay == 0; }
    }

    public bool KhongAiChay
    {
        get { lock (_khoa) return _dangChay == 0; }
    }

    /// <summary>429 / 403: không giao thêm lô mới của hàng hiện tại; việc đang chạy được làm nốt.</summary>
    public void NgungRutLoMoi()
    {
        lock (_khoa) _ngungRutLoMoi = true;
    }

    public bool DangNgungRutLoMoi
    {
        get { lock (_khoa) return _ngungRutLoMoi; }
    }

    /// <summary>
    /// Chạy tối đa <paramref name="soTienTrinh"/> worker. <paramref name="lam"/> nhận (slot 1..N, việc, token).
    /// Worker chết / lỗi trước khi hết việc: giao lại. Quá 3 lần: bỏ việc đó.
    /// </summary>
    public static async Task<(int Xong, int Loi, bool DungCaLuot, string? LyDoDung)> ChayAsync(
        HangDoiTienTrinh hang,
        int soTienTrinh,
        Func<int, ViecHangDoi, CancellationToken, Task<KetQuaLamViec>> lam,
        Action<string>? log,
        CancellationToken ct,
        Task? choSlotSau = null,
        IReadOnlyCollection<int>? slotTamNgat = null)
    {
        var xong = 0;
        var loi = 0;
        var dungCaLuot = 0;
        string? lyDo = null;
        using var dung = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (slotTamNgat is not null)
        {
            foreach (var s in slotTamNgat) hang.TamNgatSlot(s);
        }

        async Task Worker(int slot)
        {
            if (hang.SlotTamNgat(slot)) return;
            try
            {
            if (slot > 1 && choSlotSau is not null)
            {
                try { await choSlotSau.WaitAsync(dung.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
            hang.BaoSlotVaoVong(slot);
            while (!dung.IsCancellationRequested)
            {
                if (hang.SlotTamNgat(slot)) return;
                var v = hang.ThuLay(soTienTrinh, slot);
                if (v is null)
                {
                    if (hang.HangTrongVaKhongAiChay) return;
                    if (hang.DangNgungRutLoMoi && hang.KhongAiChay) return;
                    try { await Task.Delay(15, dung.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    continue;
                }

                KetQuaLamViec kqLam;
                try
                {
                    kqLam = await lam(slot, v, dung.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    hang.BaoLoiHetLuot(v);
                    return;
                }
                catch (Exception)
                {
                    kqLam = KetCucViecTienTrinh.LoiGiaoLai;
                }

                if (string.Equals(kqLam.Loai, "rate-limit", StringComparison.Ordinal)
                    || string.Equals(kqLam.Loai, "forbidden", StringComparison.Ordinal))
                    hang.NgungRutLoMoi();

                var kc = kqLam.KetCuc;
                if (kc == KetCucViecTienTrinh.Xong)
                {
                    hang.BaoXong(v);
                    Interlocked.Increment(ref xong);
                    log?.Invoke($"[Tự động] tiến trình {slot} xong việc {v.Id}");
                    continue;
                }

                if (kc == KetCucViecTienTrinh.DungCaLuot)
                {
                    hang.BaoLoiHetLuot(v);
                    Interlocked.Exchange(ref dungCaLuot, 1);
                    lyDo ??= string.IsNullOrWhiteSpace(kqLam.LyDo)
                        ? $"tiến trình {slot} dừng cả lượt"
                        : kqLam.LyDo;
                    try { dung.Cancel(); } catch { /* bỏ qua */ }
                    return;
                }

                if (string.Equals(kqLam.Loai, "rate-limit", StringComparison.Ordinal)
                    || string.Equals(kqLam.Loai, "forbidden", StringComparison.Ordinal))
                {
                    hang.BaoLoiHetLuot(v);
                    hang.NgungRutLoMoi();
                    var nhan = string.Equals(kqLam.Loai, "forbidden", StringComparison.Ordinal) ? "403" : "429";
                    log?.Invoke($"[Tự động] tiến trình {slot} gặp {nhan} ở việc {v.Id} — trả host quyết, không rút thêm lô");
                    return;
                }

                var giaoLai = hang.BaoLoiGiaoLai(v, slot);
                if (giaoLai)
                    log?.Invoke($"[Tự động] tiến trình {slot} lỗi, giao lại việc {v.Id} cho tiến trình khác");
                else
                {
                    Interlocked.Increment(ref loi);
                    log?.Invoke($"[Tự động] việc {v.Id} lỗi quá {ChiaViecTienTrinh.TranGiaoLai} lần — bỏ, các việc khác vẫn chạy");
                }
            }
            }
            finally
            {
                hang.BaoSlotRoiVong(slot);
            }
        }

        var n = Math.Max(1, soTienTrinh);
        var workers = new Task[n];
        for (var i = 0; i < n; i++)
        {
            var slot = i + 1;
            workers[i] = Task.Run(() => Worker(slot), CancellationToken.None);
        }
        if (choSlotSau is not null && n > 1)
        {
            // Slot 1 xong mà chưa gửi lệnh gắn: huỷ hàng, slot 2…N thoát lúc còn chờ cổng — không dựng phiên.
            await workers[0].ConfigureAwait(false);
            if (!choSlotSau.IsCompleted)
            {
                try { dung.Cancel(); } catch { /* bỏ qua */ }
            }
        }
        await Task.WhenAll(workers).ConfigureAwait(false);
        return (xong, loi, dungCaLuot != 0, lyDo);
    }
}
