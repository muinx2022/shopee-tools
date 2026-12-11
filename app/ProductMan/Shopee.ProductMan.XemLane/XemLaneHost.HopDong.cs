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
        if (DangChayTuDong)
        {
            const string cauBan = "Đang chạy một việc tự động — đợi xong hoặc bấm Dừng.";
            Log(null, "[Tự động Product Man] Mở list shop: " + cauBan);
            return new AutoRunResult(false, cauBan);
        }
        var (daMo, cau) = await MoListShopChoTuDongAsync(accountId);   // kết cục THẬT của khung xem (DangBan / huỷ / lỗi ⇒ chưa mở)
        if (!daMo) { Log(EmailCua(accountId), "[Tự động Product Man] Mở list shop: " + cau); }   // từ chối / lỗi vào log Product Man một lần (ribbon không báo lại)
        return new AutoRunResult(daMo, cau);
    }

    public async Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (daChay, cau) = await ChayTuDongAsync(accountId, ViecCuaModule(job), ct, onProgress);   // tiến độ THẬT từng shop; câu tổng kết trả qua AutoRunResult
        if (!daChay) { try { onProgress?.Invoke(cau); } catch { /* tiến độ là phụ */ } }
        return new AutoRunResult(daChay, cau);
    }

    public void CloseListShop() => DongListShop();

    public bool CoCuaSoListShop => NganXemDangDung;

    public event Action? CuaSoListShopDoi { add => CuaSoDoi += value; remove => CuaSoDoi -= value; }

    /// <summary>PURE — việc của hợp đồng (Product Man) → việc của Core.</summary>
    internal static ViecQuanLySp ViecCuaModule(AutoJob job) => job switch
    {
        AutoJob.Sync => ViecQuanLySp.DongBo,
        AutoJob.Video => ViecQuanLySp.Video,
        AutoJob.DeleteDrafts => ViecQuanLySp.XoaNhap,
        _ => throw new ArgumentOutOfRangeException(nameof(job), job, null),
    };
}
