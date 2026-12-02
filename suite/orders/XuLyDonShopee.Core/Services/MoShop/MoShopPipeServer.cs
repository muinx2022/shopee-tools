using System.IO.Pipes;
using System.Text;
using System.Threading.Channels;

namespace XuLyDonShopee.Core.Services.MoShop;

/// <summary>
/// SERVER pipe "Mở shop" (hợp đồng: <see cref="MoShopGiaoThuc"/>). Mỗi kết nối: đọc MỘT dòng yêu cầu (hạn đọc
/// <see cref="MoShopGiaoThuc.HanDocYeuCau"/>, ≤ 8 KB) → giao <see cref="IMoShopXuLy"/> → trả 0..n dòng <c>progress</c> rồi ĐÚNG MỘT dòng <c>result</c> → đóng.
/// <para><b>Chỉ nghe pipe cục bộ của CHÍNH user Windows này</b> (<see cref="PipeOptions.CurrentUserOnly"/>) — không mở cổng mạng.</para>
/// <para><b>Một client xấu không treo server</b>: mỗi kết nối chạy trên task riêng; client im / gửi quá 8 KB / JSON hỏng chỉ nhận <c>bad-request</c>
/// (hoặc bị đóng) rồi kết nối đó chết, vòng nhận vẫn nhận kết nối kế.</para>
/// <para><b>Một <c>open</c> một lúc</b> (cờ <see cref="_dangMo"/>): <c>open</c> thứ hai → <c>busy</c>. Cờ giữ tới khi lượt <c>open</c> THỰC SỰ xong —
/// kể cả khi client đã đứt: cửa sổ Brave là của người dùng nên server VẪN làm nốt, chỉ thôi gửi tiến độ.</para>
/// <para>Lỗi bất ngờ ở bất kỳ đâu → <c>error</c> (hoặc đóng kết nối), không bao giờ ném ra làm chết app.</para>
/// </summary>
public sealed class MoShopPipeServer : IAsyncDisposable
{
    private readonly string _tenPipe;
    private readonly IMoShopXuLy _xuLy;
    private readonly Action<string>? _log;
    private readonly TimeSpan _hanDoc;
    private readonly CancellationTokenSource _dung = new();
    private Task? _vongNhan;
    private int _dangMo;       // 0/1 — một open một lúc
    private int _daDung;

    /// <summary>Trần số dòng <c>progress</c> mỗi kết nối — dây bảo hiểm, tiến độ thật chỉ vài chục dòng.</summary>
    internal const int TranDongTienDo = 400;

    /// <summary>Hạn MỘT lần ghi xuống client — client không đọc (pipe đầy) thì bỏ kết nối đó, không giữ luồng vô hạn.</summary>
    internal static readonly TimeSpan HanGhiMotDong = TimeSpan.FromSeconds(30);

    /// <param name="tenPipe">Tên pipe (<see cref="MoShopGiaoThuc.TenPipe"/>). TEST truyền tên riêng — tuyệt đối không dùng tên thật của người dùng.</param>
    /// <param name="hanDoc">Hạn đọc dòng yêu cầu; mặc định <see cref="MoShopGiaoThuc.HanDocYeuCau"/>. Chỉ test rút ngắn.</param>
    public MoShopPipeServer(string tenPipe, IMoShopXuLy xuLy, Action<string>? log = null, TimeSpan? hanDoc = null)
    {
        _tenPipe = tenPipe;
        _xuLy = xuLy;
        _log = log;
        _hanDoc = hanDoc ?? MoShopGiaoThuc.HanDocYeuCau;
    }

    /// <summary>Tên pipe đang nghe.</summary>
    public string TenPipe => _tenPipe;

    /// <summary>
    /// Bắt đầu nghe. Dựng pipe ĐẦU TIÊN ngay tại đây (đồng bộ) để lỗi dựng (tên trùng — app thứ hai cùng user; không đủ quyền) ném RA CHO NƠI GỌI
    /// ghi log — app vẫn chạy, chỉ thiếu "Mở shop". Các pipe sau do vòng nhận dựng.
    /// </summary>
    public void Start()
    {
        var dau = TaoPipe(laInstanceDau: true);
        _vongNhan = Task.Run(() => VongNhanAsync(dau));
    }

    /// <summary>Instance ĐẦU dùng <see cref="PipeOptions.FirstPipeInstance"/>: app thứ hai của cùng user (tên pipe trùng) KHÔNG dựng được — nó ném, nơi gọi ghi log và app thứ hai chạy tiếp không có "Mở shop"
    /// (thay vì hai server cùng nhận yêu cầu rồi mỗi bên thấy một nửa trạng thái). Các instance sau (để nhận kết nối kế) không dùng cờ đó.</summary>
    private NamedPipeServerStream TaoPipe(bool laInstanceDau = false)
        => new(_tenPipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (laInstanceDau ? PipeOptions.FirstPipeInstance : PipeOptions.None),
            BoDemPipe, BoDemPipe);

    /// <summary>Bộ đệm mỗi chiều. PHẢI &gt; 0: bộ đệm 0 (mặc định khi không khai) làm mỗi lần ghi của server CHỜ client đọc — client đang kẹt ghi một dòng quá dài (chưa kịp đọc)
    /// thì server không trả nổi cả câu `bad-request` ngắn (đo thật: treo tới hạn ghi 30 giây). 16 KB &gt; một dòng yêu cầu tối đa (8 KB) lẫn mọi dòng trả lời.</summary>
    private const int BoDemPipe = 16 * 1024;

    /// <summary>Lý do bad-request khi dòng yêu cầu vượt <see cref="MoShopGiaoThuc.TranDongByte"/> — một thể hiện DUY NHẤT để chỗ xả phần thừa nhận ra đúng ca này bằng <c>ReferenceEquals</c>.</summary>
    private static readonly string CauQuaDai = "yêu cầu quá " + MoShopGiaoThuc.TranDongByte / 1024 + " KB";

    private async Task VongNhanAsync(NamedPipeServerStream pipe)
    {
        var ct = _dung.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var ketNoi = pipe;
                // Dựng pipe KẾ trước khi giao kết nối này đi, để client tiếp theo không gặp khoảng trống "không có server".
                pipe = TaoPipe();
                _ = Task.Run(() => XuLyKetNoiAsync(ketNoi, ct));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log?.Invoke("Mở shop: vòng nhận pipe lỗi: " + ex.Message);
                try { pipe.Dispose(); } catch { /* bỏ qua */ }
                if (ct.IsCancellationRequested) { return; }
                try
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    pipe = TaoPipe();
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex2)
                {
                    _log?.Invoke("Mở shop: không dựng lại được pipe, dừng nghe: " + ex2.Message);
                    return;
                }
            }
        }

        try { pipe.Dispose(); } catch { /* bỏ qua */ }
    }

    private async Task XuLyKetNoiAsync(NamedPipeServerStream pipe, CancellationToken dung)
    {
        using (pipe)
        {
            try
            {
                var (dong, loiDoc) = await DocDongYeuCauAsync(pipe, dung).ConfigureAwait(false);
                if (dong is null && loiDoc is null)
                {
                    return; // client đóng mà không gửi gì — không có ai để trả lời
                }

                var (yeuCau, loi) = loiDoc is null ? MoShopGiaoThuc.PhanTichYeuCau(dong) : (null, loiDoc);
                if (yeuCau is null)
                {
                    await GhiDongAsync(pipe, MoShopGiaoThuc.DongKetQua(MoShopTraLoi.Tao(MoShopMa.BadRequest, loi ?? "yêu cầu không hợp lệ")), dung)
                        .ConfigureAwait(false);
                    if (ReferenceEquals(loiDoc, CauQuaDai)) { await XaPhanThuaAsync(pipe, dung).ConfigureAwait(false); }
                    return;
                }

                if (yeuCau.Op == MoShopYeuCau.OpQuery)
                {
                    MoShopTraLoi kq;
                    try { kq = await _xuLy.HoiAsync(yeuCau, dung).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (dung.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        _log?.Invoke("Mở shop: query lỗi: " + ex);
                        kq = MoShopTraLoi.Tao(MoShopMa.Error, "Lỗi nội bộ app check đơn khi tra shop: " + ex.Message);
                    }
                    await GhiDongAsync(pipe, MoShopGiaoThuc.DongKetQua(kq), dung).ConfigureAwait(false);
                    return;
                }

                await XuLyOpenAsync(pipe, yeuCau, dung).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Client đứt / server đang dừng: không còn ai để trả lời — im lặng.
            }
            catch (Exception ex)
            {
                _log?.Invoke("Mở shop: xử kết nối lỗi: " + ex);
            }
        }
    }

    private async Task XuLyOpenAsync(NamedPipeServerStream pipe, MoShopYeuCau yeuCau, CancellationToken dung)
    {
        // MỘT open một lúc — kiểm TRƯỚC khi chạm vào VM. Cờ nhả ở finally của task làm việc (không phải của kết nối): client đứt giữa chừng
        // mà việc vẫn chạy thì open kế vẫn phải nhận "busy".
        if (Interlocked.CompareExchange(ref _dangMo, 1, 0) != 0)
        {
            await GhiDongAsync(pipe, MoShopGiaoThuc.DongKetQua(MoShopTraLoi.Tao(MoShopMa.Busy,
                "Đang có một yêu cầu Mở shop khác chạy — đợi nó xong rồi thử lại.")), dung).ConfigureAwait(false);
            return;
        }

        var hangDoi = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        var soDong = 0;
        void TienDo(string m)
        {
            if (string.IsNullOrEmpty(m)) { return; }
            if (Interlocked.Increment(ref soDong) <= TranDongTienDo) { hangDoi.Writer.TryWrite(m); }
        }

        // Việc thật chạy ĐỘC LẬP với kết nối: ct = lúc app dừng, KHÔNG phải lúc client đứt.
        var viec = Task.Run(async () =>
        {
            try { return await _xuLy.MoAsync(yeuCau, TienDo, dung).ConfigureAwait(false); }
            catch (OperationCanceledException) when (dung.IsCancellationRequested)
            {
                return MoShopTraLoi.Tao(MoShopMa.Cancelled, "App check đơn đang đóng — yêu cầu bị huỷ.");
            }
            catch (Exception ex)
            {
                _log?.Invoke("Mở shop: open lỗi: " + ex);
                return MoShopTraLoi.Tao(MoShopMa.Error, "Lỗi nội bộ app check đơn khi mở shop: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _dangMo, 0);
                hangDoi.Writer.TryComplete();
            }
        });

        // Người ghi tiến độ: tuần tự (một người ghi duy nhất xuống pipe). Ghi hỏng (client đứt) → bỏ các dòng còn lại nhưng VẪN xả hàng đợi
        // cho tới khi việc xong (không để producer ghi vào hàng đợi không ai đọc — vô hại nhưng gọn).
        var clientConSong = true;
        try
        {
            await foreach (var m in hangDoi.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                if (!clientConSong) { continue; }
                try { await GhiDongAsync(pipe, MoShopGiaoThuc.DongTienDo(m), dung).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
                {
                    clientConSong = false;
                }
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke("Mở shop: ghi tiến độ lỗi: " + ex.Message);
            clientConSong = false;
        }

        var kq = await viec.ConfigureAwait(false);
        if (clientConSong)
        {
            try { await GhiDongAsync(pipe, MoShopGiaoThuc.DongKetQua(kq), dung).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
                // client đứt đúng lúc nhận kết quả — việc đã xong, không còn gì phải làm.
            }
        }
    }

    /// <summary>
    /// Đọc MỘT dòng yêu cầu. <c>(dòng, null)</c> = có dòng; <c>(null, lỗi)</c> = bad-request kèm lý do (quá 8 KB / hết hạn đọc);
    /// <c>(null, null)</c> = client đóng mà chưa gửi byte nào.
    /// </summary>
    private async Task<(string? Dong, string? Loi)> DocDongYeuCauAsync(NamedPipeServerStream pipe, CancellationToken dung)
    {
        using var han = CancellationTokenSource.CreateLinkedTokenSource(dung);
        han.CancelAfter(_hanDoc);
        var dem = new byte[MoShopGiaoThuc.TranDongByte + 2];
        var da = 0;
        try
        {
            while (true)
            {
                var n = await pipe.ReadAsync(dem.AsMemory(da, dem.Length - da), han.Token).ConfigureAwait(false);
                if (n == 0)
                {
                    // Client đóng. Đã có chữ mà chưa có '\n' → coi đó là cả dòng (client lười gửi '\n' rồi đóng) thay vì bỏ rơi.
                    return da == 0 ? (null, null) : (Encoding.UTF8.GetString(dem, 0, da).TrimEnd('\r'), null);
                }

                var tuDau = da;
                da += n;
                var nl = Array.IndexOf(dem, (byte)'\n', tuDau, n);
                if (nl >= 0)
                {
                    if (nl > MoShopGiaoThuc.TranDongByte)
                    {
                        return (null, CauQuaDai);
                    }
                    return (Encoding.UTF8.GetString(dem, 0, nl).TrimEnd('\r'), null);
                }
                if (da > MoShopGiaoThuc.TranDongByte)
                {
                    return (null, CauQuaDai);
                }
            }
        }
        catch (OperationCanceledException) when (!dung.IsCancellationRequested)
        {
            return (null, $"hết hạn đọc yêu cầu ({_hanDoc.TotalSeconds:0.#} giây) — client không gửi hết một dòng kết thúc bằng xuống dòng");
        }
    }

    /// <summary>
    /// Sau khi đã trả `bad-request` cho một yêu cầu QUÁ DÀI: đọc bỏ phần client còn đang gửi (tối đa <see cref="TranXaByte"/>, <see cref="HanXa"/>) rồi mới đóng. Đóng ngay thì client đang ghi dở
    /// nhận "Pipe is broken" TRƯỚC khi kịp đọc câu trả lời; xả một nhịp là nó ghi xong, đọc được lý do. Không xả được (client im / gửi vô tận) thì thôi, đóng.
    /// </summary>
    private static async Task XaPhanThuaAsync(Stream s, CancellationToken dung)
    {
        try
        {
            using var han = CancellationTokenSource.CreateLinkedTokenSource(dung);
            han.CancelAfter(HanXa);
            var dem = new byte[4096];
            long da = 0;
            while (da < TranXaByte)
            {
                var n = await s.ReadAsync(dem, han.Token).ConfigureAwait(false);
                if (n == 0) { return; }
                da += n;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { /* hết hạn / client đứt — đóng */ }
    }

    private const long TranXaByte = 1024 * 1024;
    private static readonly TimeSpan HanXa = TimeSpan.FromMilliseconds(500);

    private static async Task GhiDongAsync(Stream s, string dong, CancellationToken dung)
    {
        using var han = CancellationTokenSource.CreateLinkedTokenSource(dung);
        han.CancelAfter(HanGhiMotDong);
        var bytes = Encoding.UTF8.GetBytes(dong + "\n");
        await s.WriteAsync(bytes, han.Token).ConfigureAwait(false);
        await s.FlushAsync(han.Token).ConfigureAwait(false);
    }

    /// <summary>Dừng nghe và chờ vòng nhận thoát. Idempotent. Kết nối đang chạy <c>open</c> bị báo huỷ qua token (app đang đóng).</summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _daDung, 1) != 0) { return; }
        try { _dung.Cancel(); } catch { /* bỏ qua */ }
        var vong = _vongNhan;
        if (vong is not null)
        {
            try { await vong.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch { /* hết hạn / lỗi — thoát app thì bỏ qua */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _dung.Dispose();
    }
}
