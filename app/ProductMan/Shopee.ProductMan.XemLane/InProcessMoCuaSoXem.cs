using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Cầu nối TRONG TIẾN TRÌNH giữa tab Product Man (<see cref="IMoCuaSoXem"/>) và module check đơn (<see cref="IMoShopXuLy"/> + mở trang trên cửa sổ Xem) — thay named pipe
/// <c>MoShopClient</c> ↔ <c>MoShopPipeServer</c> của hai exe riêng. Cùng ngữ nghĩa với pipe (để UI Product Man giữ nguyên):
/// <list type="bullet">
/// <item>Yêu cầu ánh xạ y như <c>MoShopGiaoThuc.PhanTichYeuCau</c>: <c>sellerShopId</c> &gt; 0 (không thì <c>bad-request</c>), chuỗi trống → null + cắt khoảng trắng, <c>intent</c> chỉ nhận "xoa-sp".</item>
/// <item>Kết quả ánh xạ từng trường (<c>windowOpen</c>/<c>stopsCheck</c>/<c>closesWindow</c>/<c>pendingRun</c> "HH:mm"/<c>running</c>); câu chữ qua <see cref="MoShopGiaoThuc.LamSachUrl"/> (không rò token trong URL).</item>
/// <item>Một <c>open</c> một lúc (lượt thứ hai → <c>busy</c>); cờ giữ tới khi VIỆC thật xong dù client đã thôi chờ (huỷ / quá hạn không dừng việc — cửa sổ là của người dùng).</item>
/// <item>Hạn: <c>query</c> 10 giây, <c>open</c> 20 phút → mã <c>timeout</c>. Lỗi bất ngờ → mã <c>error</c>, không ném; chỉ ném <see cref="OperationCanceledException"/> khi người gọi huỷ.</item>
/// </list>
/// </summary>
internal sealed class InProcessMoCuaSoXem : IMoCuaSoXem
{
    private readonly IMoShopXuLy _xuLy;
    private readonly Func<string, long, Task<bool>> _moTrang;
    private readonly IAutoProductMan? _auto;
    /// <summary>Mã lượt Mở shop đang giữ cờ (0 = rảnh). Mỗi lượt nhả cờ CHỈ khi cờ còn là của mình — continuation muộn của lượt cũ không xoá cờ của lượt mới.</summary>
    private long _dangMo;
    private long _lanChay;

    /// <summary>Hạn chờ <c>query</c>. <c>internal</c> + settable để test rút ngắn.</summary>
    internal TimeSpan QueryTimeout { get; set; } = MoShopGiaoThuc.HanQuery;

    /// <summary>Hạn chờ <c>open</c>.</summary>
    internal TimeSpan OpenTimeout { get; set; } = MoShopGiaoThuc.HanOpen;

    /// <param name="xuLy">Thường chính <see cref="XemLaneHost"/> (tự marshal về UI thread).</param>
    /// <param name="moTrang">Thường <c>XemLaneHost.MoTrangTrenCuaSoXemAsync</c>.</param>
    /// <param name="auto">Phần "Tự động" (<see cref="IAutoProductMan"/>) — thường chính host; null ⇒ như <see cref="DisabledMoShopClient"/> (danh sách rỗng, việc bị từ chối).</param>
    public InProcessMoCuaSoXem(IMoShopXuLy xuLy, Func<string, long, Task<bool>> moTrang, IAutoProductMan? auto = null)
    {
        _xuLy = xuLy;
        _moTrang = moTrang;
        _auto = auto;
    }

    // ── Phần "Tự động" (IAutoProductMan): chuyển thẳng sang móc của module check đơn ──

    public IReadOnlyList<AutoAccount> ListAccounts() => _auto?.ListAccounts() ?? Array.Empty<AutoAccount>();

    public long? DefaultAccountId => _auto?.DefaultAccountId;

    public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default)
        => _auto is null ? Task.FromResult(new AutoRunResult(false, AutoRunResult.NoCheckOrders)) : _auto.OpenListShopAsync(accountId, ct);

    public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null)
        => _auto is null ? Task.FromResult(new AutoRunResult(false, AutoRunResult.NoCheckOrders)) : _auto.RunAutoAsync(accountId, job, onProgress, ct, soTienTrinh, soSpMoiTienTrinh);

    public Task<AutoRunResult> RunAutoVideoAsync(long accountId, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null, IReadOnlyCollection<string>? chiChayKhoaShop = null)
        => _auto is null ? Task.FromResult(new AutoRunResult(false, AutoRunResult.NoCheckOrders)) : _auto.RunAutoVideoAsync(accountId, onProgress, ct, soTienTrinh, soSpMoiTienTrinh, chiChayKhoaShop);

    public Task<AutoRunResult> RunAutoVideoAsync(long accountId, Action<string>? onProgress, CancellationToken ct, int soTienTrinh, int soTabMoiShop, int? soSpMoiTienTrinh, IReadOnlyCollection<string>? chiChayKhoaShop = null)
        => _auto is null ? Task.FromResult(new AutoRunResult(false, AutoRunResult.NoCheckOrders)) : _auto.RunAutoVideoAsync(accountId, onProgress, ct, soTienTrinh, soTabMoiShop, soSpMoiTienTrinh, chiChayKhoaShop);

    public (IReadOnlyCollection<string> DaXong, IReadOnlyDictionary<string, string> BiTuChoi) DocVongGanVideo(long accountId)
        => _auto is null ? (Array.Empty<string>(), new Dictionary<string, string>()) : _auto.DocVongGanVideo(accountId);

    public int XoaVongGanVideo(long accountId) => _auto?.XoaVongGanVideo(accountId) ?? 0;

    public void GhiNhoTienTrinh(int soTienTrinh, int? soSpMoiTienTrinh) => _auto?.GhiNhoTienTrinh(soTienTrinh, soSpMoiTienTrinh);

    public (int SoTienTrinh, int? SoSpMoiTienTrinh) DocNhoTienTrinh() => _auto?.DocNhoTienTrinh() ?? (1, null);

    public void GhiNhoCauHinhGanVideo(int soTienTrinh, int soTabMoiShop, int? soSpMoiTienTrinh)
        => _auto?.GhiNhoCauHinhGanVideo(soTienTrinh, soTabMoiShop, soSpMoiTienTrinh);

    public (int SoTienTrinh, int SoTabMoiShop, int? SoSpMoiTienTrinh) DocNhoCauHinhGanVideo()
        => _auto?.DocNhoCauHinhGanVideo() ?? (1, 1, null);

    public Task<AutoRunResult> RunAutoUploadAsync(AutoUploadPlan plan, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1)
        => _auto is null ? Task.FromResult(new AutoRunResult(false, AutoRunResult.NoCheckOrders)) : _auto.RunAutoUploadAsync(plan, onProgress, ct, soTienTrinh);

    public AutoDeleteLiveAck RequestAutoDeleteLive(IReadOnlyList<AutoDeleteLiveTarget> targets, bool userInitiated, bool dongCuaSoDangMo = false)
        => _auto?.RequestAutoDeleteLive(targets, userInitiated, dongCuaSoDangMo) ?? AutoDeleteLiveAck.Unsupported;

    public bool CuaSoListShopCuaNguoiDung => _auto?.CuaSoListShopCuaNguoiDung ?? false;

    public bool DangXoaSpTuDong => _auto?.DangXoaSpTuDong ?? false;

    public bool DangChayTuDong => _auto?.DangChayTuDong ?? false;

    public int XoaVongTuDong(long accountId) => _auto?.XoaVongTuDong(accountId) ?? 0;

    public event Action? TuDongDoi
    {
        add { if (_auto is not null) _auto.TuDongDoi += value; }
        remove { if (_auto is not null) _auto.TuDongDoi -= value; }
    }

    public event Action<AutoDeleteLiveStatus>? AutoDeleteLiveStatusChanged
    {
        add { if (_auto is not null) _auto.AutoDeleteLiveStatusChanged += value; }
        remove { if (_auto is not null) _auto.AutoDeleteLiveStatusChanged -= value; }
    }

    public event Action<string>? NhatKyTuDong
    {
        add { if (_auto is not null) _auto.NhatKyTuDong += value; }
        remove { if (_auto is not null) _auto.NhatKyTuDong -= value; }
    }

    public event Action<TienDoVongTuDong>? TienDoVongDoi
    {
        add { if (_auto is not null) _auto.TienDoVongDoi += value; }
        remove { if (_auto is not null) _auto.TienDoVongDoi -= value; }
    }

    public void CloseListShop() => _auto?.CloseListShop();

    public bool CoCuaSoListShop => _auto?.CoCuaSoListShop ?? false;

    public event Action? CuaSoListShopDoi
    {
        add { if (_auto is not null) _auto.CuaSoListShopDoi += value; }
        remove { if (_auto is not null) _auto.CuaSoListShopDoi -= value; }
    }

    /// <summary>PURE — ánh xạ yêu cầu; null + lý do khi sai (giống <c>bad-request</c> của pipe).</summary>
    internal static (MoShopYeuCau? YeuCau, string? Loi) AnhXaYeuCau(MoShopRequest r)
    {
        if (r.Op != MoShopRequest.QueryOp && r.Op != MoShopRequest.OpenOp) return (null, "op phải là \"query\" hoặc \"open\"");
        static string? Trim(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        var user = Trim(r.OrdersUsername);
        var hasPmDirect = r.PmAccountId is > 0 && user is not null;
        if (r.SellerShopId <= 0 && !hasPmDirect) return (null, "sellerShopId bắt buộc và phải là số nguyên > 0");
        var yDinh = string.Equals(r.Intent, MoShopRequest.IntentDeleteProducts, StringComparison.Ordinal) ? MoShopYeuCau.YDinhXoaSp : null;
        return (new MoShopYeuCau(r.Op, Math.Max(0, r.SellerShopId), user, Trim(r.OrdersName), yDinh, r.PmAccountId is > 0 ? r.PmAccountId : null), null);
    }

    /// <summary>PURE — ánh xạ kết quả (cùng luật của <c>MoShopWire.ParseLine</c>: <c>pendingRun</c> chỉ nhận "HH:mm").</summary>
    internal static MoShopResult AnhXaKetQua(MoShopTraLoi t)
    {
        var pending = t.PendingRun is { } p && System.Text.RegularExpressions.Regex.IsMatch(p, @"^\d{1,2}:\d{2}$") ? p : null;
        return new MoShopResult(t.Ok, t.Code, MoShopGiaoThuc.LamSachUrl(t.Message), t.Entry, t.Account, t.StopsCheck, t.ClosesWindow, t.WindowOpen, pending, t.Running);
    }

    public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default)
        => ChayAsync(request, null, QueryTimeout, ct);

    public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default)
        => ChayAsync(request, onProgress, OpenTimeout, ct);

    private async Task<MoShopResult> ChayAsync(MoShopRequest request, Action<string>? onProgress, TimeSpan han, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (yeuCau, loi) = AnhXaYeuCau(request);
        if (yeuCau is null) return MoShopResult.Local(MoShopCodes.BadRequest, loi ?? "yêu cầu sai");

        var laOpen = yeuCau.Op == MoShopYeuCau.OpOpen;
        var maLuot = laOpen ? Interlocked.Increment(ref _lanChay) : 0;
        if (laOpen && Interlocked.CompareExchange(ref _dangMo, maLuot, 0) != 0)
            return MoShopResult.Local(MoShopCodes.Busy, "Đang có một lượt Mở shop khác đang chạy — đợi xong rồi thử lại.");

        Task<MoShopTraLoi> viec;
        try
        {
            // Token của handler = None: client thôi chờ (huỷ / quá hạn) KHÔNG dừng việc — cửa sổ Brave là của người dùng (đúng hành vi server pipe).
            viec = laOpen
                ? _xuLy.MoAsync(yeuCau, msg => { if (msg.Length > 0) { try { onProgress?.Invoke(MoShopGiaoThuc.LamSachUrl(msg)); } catch { /* tiến độ là phụ */ } } }, CancellationToken.None)
                : _xuLy.HoiAsync(yeuCau, CancellationToken.None);
        }
        catch (Exception ex)
        {
            if (laOpen) NhaCo(maLuot);
            return MoShopResult.Local(MoShopCodes.Error, "Lỗi nội bộ: " + ex.Message);
        }

        if (laOpen) _ = viec.ContinueWith(_ => NhaCo(maLuot), TaskScheduler.Default);

        try
        {
            using var gioiHan = CancellationTokenSource.CreateLinkedTokenSource(ct);
            gioiHan.CancelAfter(han);
            var cho = Task.Delay(Timeout.InfiniteTimeSpan, gioiHan.Token);
            var xong = await Task.WhenAny(viec, cho).ConfigureAwait(false);
            if (xong != viec)
            {
                _ = viec.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);   // lượt chạy tiếp ở nền: không để lỗi muộn thành "unobserved"
                if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                return MoShopResult.Local(MoShopCodes.Timeout, "");
            }
            return AnhXaKetQua(await viec.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return MoShopResult.Local(MoShopCodes.Error, "Lỗi nội bộ: " + ex.Message); }
        finally
        {
            // Việc thật XONG trước khi trả → nhả cờ NGAY (không đợi ContinueWith ở nền): lượt kế tiếp ngay sau không bị "busy" oan.
            if (laOpen && viec.IsCompleted) NhaCo(maLuot);
        }
    }

    private void NhaCo(long maLuot) => Interlocked.CompareExchange(ref _dangMo, 0, maLuot);

    public async Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try { return await _moTrang(url, sellerShopId).ConfigureAwait(false); }
        catch (Exception) { return false; }
    }
}
