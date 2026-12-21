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
/// Cài hợp đồng Product Man: <see cref="IMoCuaSoXem"/> (Mở shop / mở trang) + <see cref="IAutoProductMan"/> (nhóm "Tự động"). "Mở shop" qua <see cref="InProcessMoCuaSoXem"/> (ánh xạ y như pipe cũ: busy / timeout / làm sạch URL)
/// bọc quanh <see cref="IMoShopXuLy"/> của chính host; phần Tự động chuyển thẳng vào host. Pipe <c>MoShopPipeServer</c> cho exe Product Man cũ đã BỎ khỏi Shopee.App (exe đó không còn trong repo; xem CLAUDE.md của project).
/// </summary>
public sealed partial class XemLaneHost : IMoCuaSoXem
{
    private InProcessMoCuaSoXem? _hopDong;

    private InProcessMoCuaSoXem HopDong => _hopDong ??= new InProcessMoCuaSoXem(this, MoTrangTrenCuaSoXemAsync, this);

    public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default) => HopDong.QueryAsync(request, ct);

    public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default) => HopDong.OpenAsync(request, onProgress, ct);

    public Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default) => HopDong.MoTrangAsync(url, sellerShopId, ct);

    // ── IAutoProductMan ──

    public IReadOnlyList<AutoAccount> ListAccounts() => _svc.GetAccounts().Select(a => new AutoAccount(a.Id, a.Email)).ToList();

    public long? DefaultAccountId => _svc.DefaultAccountId;

    public async Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!ThuGiuChoTuDong())
        {
            var cauBan = CauMotLuotDangChay();
            Log(null, "[Tự động Product Man] Mở list shop: " + cauBan);
            return new AutoRunResult(false, cauBan);
        }
        try
        {
            var (daMo, cau) = await MoListShopChoTuDongAsync(accountId);   // kết cục THẬT của khung xem (DangBan / huỷ / lỗi ⇒ chưa mở)
            if (!daMo) { Log(EmailCua(accountId), "[Tự động Product Man] Mở list shop: " + cau); }   // từ chối / lỗi vào log Product Man một lần (ribbon không báo lại)
            return new AutoRunResult(daMo, cau);
        }
        finally { NhaGiuChoTuDong(); }
    }

    public async Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null)
    {
        ct.ThrowIfCancellationRequested();
        var (daChay, cau) = await ChayTuDongAsync(accountId, ViecCuaModule(job), ct, onProgress, soTienTrinh, soSpMoiTienTrinh, chiChayKhoaShopVideo: null);   // tiến độ THẬT từng shop; câu tổng kết trả qua AutoRunResult
        if (!daChay) { try { onProgress?.Invoke(cau); } catch { /* tiến độ là phụ */ } }
        return new AutoRunResult(daChay, cau);
    }

    public async Task<AutoRunResult> RunAutoVideoAsync(
        long accountId,
        Action<string>? onProgress,
        CancellationToken ct = default,
        int soTienTrinh = 1,
        int? soSpMoiTienTrinh = null,
        IReadOnlyCollection<string>? chiChayKhoaShop = null)
    {
        ct.ThrowIfCancellationRequested();
        var (daChay, cau) = await ChayTuDongAsync(accountId, ViecQuanLySp.Video, ct, onProgress, soTienTrinh, soSpMoiTienTrinh, chiChayKhoaShop);
        if (!daChay) { try { onProgress?.Invoke(cau); } catch { /* tiến độ là phụ */ } }
        return new AutoRunResult(daChay, cau);
    }

    public async Task<AutoRunResult> RunAutoVideoAsync(
        long accountId,
        Action<string>? onProgress,
        CancellationToken ct,
        int soTienTrinh,
        int soTabMoiShop,
        int? soSpMoiTienTrinh,
        IReadOnlyCollection<string>? chiChayKhoaShop = null)
    {
        ct.ThrowIfCancellationRequested();
        var (daChay, cau) = await ChayTuDongAsync(
            accountId, ViecQuanLySp.Video, ct, onProgress,
            soTienTrinh, soSpMoiTienTrinh, chiChayKhoaShop,
            soTabMoiShopVideo: soTabMoiShop);
        if (!daChay) { try { onProgress?.Invoke(cau); } catch { /* tiến độ là phụ */ } }
        return new AutoRunResult(daChay, cau);
    }

    public (IReadOnlyCollection<string> DaXong, IReadOnlyDictionary<string, string> BiTuChoi) DocVongGanVideo(long accountId)
    {
        var vong = KhoVong.Doc(accountId, ViecQuanLySp.Video);
        if (vong is null) return (Array.Empty<string>(), new Dictionary<string, string>());
        return (vong.DaXong.ToArray(), new Dictionary<string, string>(vong.BiTuChoi, StringComparer.Ordinal));
    }

    public int XoaVongGanVideo(long accountId) => XoaVongTuDong(accountId, ViecQuanLySp.Video);

    public void GhiNhoTienTrinh(int soTienTrinh, int? soSpMoiTienTrinh) => NhoTienTrinh.Ghi(_svc.ThuMucTrangThai, soTienTrinh, soSpMoiTienTrinh);

    public (int SoTienTrinh, int? SoSpMoiTienTrinh) DocNhoTienTrinh() => NhoTienTrinh.Doc(_svc.ThuMucTrangThai);

    public void GhiNhoCauHinhGanVideo(int soTienTrinh, int soTabMoiShop, int? soSpMoiTienTrinh)
        => NhoTienTrinh.GhiCauHinhGanVideo(_svc.ThuMucTrangThai, soTienTrinh, soTabMoiShop, soSpMoiTienTrinh);

    public (int SoTienTrinh, int SoTabMoiShop, int? SoSpMoiTienTrinh) DocNhoCauHinhGanVideo()
        => NhoTienTrinh.DocCauHinhGanVideo(_svc.ThuMucTrangThai);

    public async Task<AutoRunResult> RunAutoUploadAsync(AutoUploadPlan plan, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1)
    {
        ct.ThrowIfCancellationRequested();
        var (daChay, cau) = await ChayTuDongUploadAsync(plan, ct, onProgress, soTienTrinh);
        if (!daChay) { try { onProgress?.Invoke(cau); } catch { /* tiến độ là phụ */ } }
        return new AutoRunResult(daChay, cau);
    }

    public void CloseListShop() => DongListShop();

    /// <summary>Hợp đồng Product Man chỉ truyền tài khoản (không có <see cref="ViecQuanLySp"/> ở Shopee.ProductMan): xoá mọi vòng dở.</summary>
    int IAutoProductMan.XoaVongTuDong(long accountId) => XoaVongTuDong(accountId);

    public bool CoCuaSoListShop => NganXemDangDung;

    public event Action? CuaSoListShopDoi { add => CuaSoDoi += value; remove => CuaSoDoi -= value; }

    /// <summary>PURE — việc của hợp đồng (Product Man) → việc của Core.</summary>
    internal static ViecQuanLySp ViecCuaModule(AutoJob job) => job switch
    {
        AutoJob.Sync => ViecQuanLySp.DongBo,
        AutoJob.UploadProducts => ViecQuanLySp.UploadSp,
        AutoJob.Video => ViecQuanLySp.Video,
        AutoJob.DeleteDrafts => ViecQuanLySp.XoaNhap,
        _ => throw new ArgumentOutOfRangeException(nameof(job), job, null),
    };
}
