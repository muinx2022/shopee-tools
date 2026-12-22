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
    /// <summary>True nếu lần giao hiện tại có tiến triển thật (vd trừ được ít nhất 1 SP khỏi SpConLai).</summary>
    public bool CoTienTrienLanNay { get; set; }
    /// <summary>True nếu lần giao hiện tại đã bước tới sát thời điểm gửi lệnh gắn SP (dùng để chốt đúng 1 lô cuối đồng bộ Hub).</summary>
    internal bool DaBatDauGanLanNay { get; set; }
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
internal readonly record struct KetQuaLamViec(KetCucViecTienTrinh KetCuc, string? LyDo = null, string? Loai = null, bool CoTienTrien = false)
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
    private readonly Dictionary<string, ViecHangDoi> _viecDangGiao = new(StringComparer.Ordinal);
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

    /// <summary>Thêm việc mới vào hàng đợi (an toàn luồng, bỏ qua nếu id đã xong / đang giao / đang chờ).</summary>
    public bool ThemViecMoi(ViecHangDoi v)
    {
        lock (_khoa)
        {
            if (_daXong.Contains(v.Id)
                || _dangGiao.Contains(v.Id)
                || _hang.Any(x => string.Equals(x.Id, v.Id, StringComparison.Ordinal)))
                return false;
            _hang.Enqueue(v);
            return true;
        }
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
                _viecDangGiao[v.Id] = v;
                _dangChay++;
                if (_dangChay > _maxDangChay) _maxDangChay = _dangChay;
                v.CoTienTrienLanNay = false;
                v.DaBatDauGanLanNay = false;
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
            _viecDangGiao.Remove(v.Id);
            _daXong.Add(v.Id);
            if (_dangChay > 0) _dangChay--;
        }
    }

    /// <summary>Đánh dấu lô <paramref name="v"/> đã bắt đầu gắn và trả true nếu vẫn còn lô chưa bắt đầu (chờ trong hàng hoặc đang giao mà chưa tới bước gửi lệnh).</summary>
    public bool DanhDauBatDauGanVaConLoChuaBatDau(ViecHangDoi v)
    {
        lock (_khoa)
        {
            v.DaBatDauGanLanNay = true;
            if (_hang.Count > 0) return true;
            foreach (var kv in _viecDangGiao)
            {
                if (!ReferenceEquals(kv.Value, v) && !kv.Value.DaBatDauGanLanNay)
                    return true;
            }
            return false;
        }
    }

    /// <summary>Việc chưa xong trả lại hàng, trừ khi đã giao quá <see cref="ChiaViecTienTrinh.TranGiaoLai"/> lần không tiến triển.</summary>
    public bool BaoLoiGiaoLai(ViecHangDoi v, int slot = 0, bool coTienTrien = false)
    {
        lock (_khoa)
        {
            _dangGiao.Remove(v.Id);
            _viecDangGiao.Remove(v.Id);
            if (_dangChay > 0) _dangChay--;
            if (_daXong.Contains(v.Id)) return false;
            if (coTienTrien)
            {
                _soLanGiao[v.Id] = 0;
                v.SoLanGiao = 0;
            }
            else
            {
                var lan = _soLanGiao.TryGetValue(v.Id, out var n) ? n : v.SoLanGiao;
                if (lan >= ChiaViecTienTrinh.TranGiaoLai) return false;
            }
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
            _viecDangGiao.Remove(v.Id);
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

        TaskCompletionSource? congThucTe = null;
        var n = Math.Max(1, soTienTrinh);
        if (choSlotSau is not null && n > 1)
        {
            congThucTe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = choSlotSau.ContinueWith(_ => congThucTe.TrySetResult(), TaskScheduler.Default);
            if (choSlotSau.IsCompleted) congThucTe.TrySetResult();
        }

        async Task Worker(int slot, ViecHangDoi? viecDau, bool daVaoVong)
        {
            if (hang.SlotTamNgat(slot))
            {
                if (viecDau is not null) hang.BaoLoiHetLuot(viecDau);
                if (daVaoVong) hang.BaoSlotRoiVong(slot);
                return;
            }
            try
            {
            if (!daVaoVong)
            {
                if (slot > 1 && congThucTe is not null)
                {
                    try { await congThucTe.Task.WaitAsync(dung.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
                hang.BaoSlotVaoVong(slot);
            }
            while (!dung.IsCancellationRequested)
            {
                if (hang.SlotTamNgat(slot)) return;
                ViecHangDoi? v;
                if (viecDau is not null)
                {
                    v = viecDau;
                    viecDau = null;
                }
                else
                {
                    v = hang.ThuLay(soTienTrinh, slot);
                }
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

                var giaoLai = hang.BaoLoiGiaoLai(v, slot, kqLam.CoTienTrien || v.CoTienTrienLanNay);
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
                if (viecDau is not null) hang.BaoLoiHetLuot(viecDau);
                hang.BaoSlotRoiVong(slot);
            }
        }

        // Ưu tiên rút lô đầu tuần tự theo slot 1..N để:
        // - Khi đủ việc (vd 36 SP, N=3 -> 12+12+12), mỗi slot chắc chắn nhận đúng 1 phần ngay từ đầu.
        // - Khi ít việc (vd 1 SP, N=3), Slot 1 đang mở ấm sẵn nhận việc trước, tránh worker chưa mở Brave cướp mất.
        // Khi choSlotSau chưa xong (ChoBaoGanThuCong), chỉ Slot 1 rút trước; Slot 2..N vẫn đợi cổng như cũ.
        var loBanDau = new ViecHangDoi?[n];
        var daVaoVongTruoc = new bool[n];
        var coTheGiaoTruocTatCa = congThucTe is null || choSlotSau is null || choSlotSau.IsCompleted;
        for (var i = 0; i < n; i++)
        {
            var slot = i + 1;
            if (hang.SlotTamNgat(slot)) continue;
            if (slot == 1 || coTheGiaoTruocTatCa)
            {
                hang.BaoSlotVaoVong(slot);
                daVaoVongTruoc[i] = true;
            }
        }
        for (var i = 0; i < n; i++)
        {
            var slot = i + 1;
            if (!daVaoVongTruoc[i]) continue;
            loBanDau[i] = hang.ThuLay(soTienTrinh, slot);
        }

        var workers = new Task[n];
        for (var i = 0; i < n; i++)
        {
            var slot = i + 1;
            var viecDau = loBanDau[i];
            var daVao = daVaoVongTruoc[i];
            workers[i] = Task.Run(() => Worker(slot, viecDau, daVao), CancellationToken.None);
        }
        if (congThucTe is not null && choSlotSau is not null && n > 1)
        {
            // Slot 1 xong mà chưa gửi lệnh gắn:
            // - Huỷ, dừng cả lượt, hàng trống hoặc đang ngừng rút lô mới (429/403) → huỷ để slot 2…N thoát ngay.
            // - Ngược lại (slot 1 lỗi / tạm ngắt sớm khi hàng VẪN còn việc) → mở cổng cho slot 2…N tiếp nhận phần còn lại.
            await workers[0].ConfigureAwait(false);
            if (!choSlotSau.IsCompleted)
            {
                if (ct.IsCancellationRequested
                    || Volatile.Read(ref dungCaLuot) != 0
                    || hang.HangTrongVaKhongAiChay
                    || hang.DangNgungRutLoMoi)
                {
                    try { dung.Cancel(); } catch { /* bỏ qua */ }
                }
                else
                {
                    congThucTe.TrySetResult();
                }
            }
        }
        await Task.WhenAll(workers).ConfigureAwait(false);
        return (xong, loi, dungCaLuot != 0, lyDo);
    }
}
