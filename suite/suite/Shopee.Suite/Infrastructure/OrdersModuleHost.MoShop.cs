using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Services.MoShop;

namespace Shopee.Suite.Infrastructure;

/// <summary>
/// Phần "MỞ SHOP" của <see cref="OrdersModuleHost"/>: dựng server pipe cục bộ để Product Man (app Upload) nhờ app check đơn mở một shop Shopee bằng cửa sổ Brave của app
/// (plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md §3, §4 S5).
/// <para>Dựng SAU <c>MainViewModel</c> (cần <c>AccountsVm</c>); dừng ở <see cref="OrdersModuleHost.StopAsync"/> (qua <c>DonDepKhiThoatAsync</c>). <b>Lỗi dựng pipe chỉ ghi log</b> — app vẫn chạy,
/// chỉ thiếu tính năng. Lỗi hay gặp nhất: app thứ hai cùng user (tên pipe đã có chủ) — nên <b>cứ mỗi <see cref="NhipThuLaiMoShop"/> (30 giây) thử dựng lại</b>, để khi bản đầu tắt đi thì bản này
/// tự nhận pipe mà không phải khởi động lại app (X7).</para>
/// </summary>
public static partial class OrdersModuleHost
{
    private static MoShopPipeServer? _moShopServer;
    private static Timer? _moShopThuLai;
    private static readonly object _moShopKhoa = new();

    /// <summary>Nhịp thử dựng lại pipe khi lần dựng trước hỏng. 30 giây; <c>internal static</c> không <c>readonly</c> để test rút ngắn.</summary>
    internal static TimeSpan NhipThuLaiMoShop = TimeSpan.FromSeconds(30);

    /// <summary>Tên pipe của user Windows hiện tại (<see cref="MoShopGiaoThuc.TenPipe"/> theo SID chuỗi). <c>null</c> = không đọc được SID (khi đó không dựng server).</summary>
    internal static string? TenPipeMoShopCuaNguoiDung()
    {
        try
        {
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            return string.IsNullOrWhiteSpace(sid) ? null : MoShopGiaoThuc.TenPipe(sid);
        }
        catch (Exception ex)
        {
            Trace.WriteLine("[OrdersModuleHost] Không đọc được SID của user cho pipe Mở shop: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Dựng + khởi động server pipe "Mở shop". <paramref name="tenPipe"/> mặc định = pipe THẬT của user — <b>test PHẢI truyền tên riêng</b>. Trả <c>true</c> khi đang nghe.
    /// Không ném: hỏng thì ghi log, trả <c>false</c> và <b>hẹn thử lại mỗi <see cref="NhipThuLaiMoShop"/></b> tới khi dựng được hoặc tới <see cref="DungMoShopAsync"/>.
    /// Gọi lần nữa khi đã có server (hoặc đang hẹn) → dừng bản cũ rồi dựng lại.
    /// </summary>
    internal static bool KhoiDongMoShop(IMoShopXuLy xuLy, string? tenPipe = null)
    {
        try
        {
            // Task.Run: không chặn UI thread chờ một continuation có thể bị đẩy về dispatcher (xem DonDepKhiThoatAsync).
            Task.Run(DungMoShopAsync).GetAwaiter().GetResult();
            var ten = tenPipe ?? TenPipeMoShopCuaNguoiDung();
            if (ten is null) { return false; }
            lock (_moShopKhoa)
            {
                if (ThuDungServer(xuLy, ten, ghiLog: true)) { return true; }
                HenThuLai(xuLy, ten);
                return false;
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine("[OrdersModuleHost] Khởi động server pipe Mở shop lỗi (bỏ qua, app vẫn chạy): " + ex.Message);
            return false;
        }
    }

    /// <summary>Một lần thử dựng. Gọi TRONG <see cref="_moShopKhoa"/>. Không ném.</summary>
    private static bool ThuDungServer(IMoShopXuLy xuLy, string ten, bool ghiLog)
    {
        MoShopPipeServer? server = null;
        try
        {
            server = new MoShopPipeServer(ten, xuLy, m => Trace.WriteLine("[OrdersModuleHost] " + m));
            server.Start();
            _moShopServer = server;
            return true;
        }
        catch (Exception ex)
        {
            if (server is not null) { _ = server.DisposeAsync().AsTask(); }
            _moShopServer = null;
            if (ghiLog)
            {
                Trace.WriteLine("[OrdersModuleHost] Không dựng được server pipe Mở shop (bỏ qua, app vẫn chạy; thử lại mỗi "
                                + NhipThuLaiMoShop.TotalSeconds + " giây): " + ex.Message);
            }
            return false;
        }
    }

    /// <summary>Hẹn thử lại. Gọi TRONG <see cref="_moShopKhoa"/>. Mỗi lần tỉnh dậy kiểm lại mình còn là timer HIỆN HÀNH không (Dừng đã chạy thì thôi, không dựng server sau khi app đóng).</summary>
    private static void HenThuLai(IMoShopXuLy xuLy, string ten)
    {
        Timer? timer = null;
        timer = new Timer(_ =>
        {
            lock (_moShopKhoa)
            {
                if (!ReferenceEquals(_moShopThuLai, timer)) { return; }
                if (!ThuDungServer(xuLy, ten, ghiLog: false)) { return; }
                _moShopThuLai = null;
                try { timer?.Dispose(); } catch { /* bỏ qua */ }
                Trace.WriteLine("[OrdersModuleHost] Server pipe Mở shop đã dựng được ở lần thử lại.");
            }
        }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _moShopThuLai = timer;
        timer.Change(NhipThuLaiMoShop, NhipThuLaiMoShop);
    }

    /// <summary>Dừng server pipe "Mở shop" và HUỶ hẹn thử lại (idempotent, không ném). Gọi từ <c>DonDepKhiThoatAsync</c> TRƯỚC khi dừng phiên — không nhận yêu cầu mới trong lúc thoát.</summary>
    internal static async Task DungMoShopAsync()
    {
        MoShopPipeServer? server;
        lock (_moShopKhoa)
        {
            var timer = _moShopThuLai;
            _moShopThuLai = null;
            try { timer?.Dispose(); } catch { /* bỏ qua */ }
            server = _moShopServer;
            _moShopServer = null;
        }
        if (server is null) { return; }
        try { await server.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) { Trace.WriteLine("[OrdersModuleHost] Dừng server pipe Mở shop lỗi (bỏ qua): " + ex.Message); }
    }

    /// <summary>Server pipe đang nghe? (test)</summary>
    internal static bool MoShopDangNghe { get { lock (_moShopKhoa) { return _moShopServer is not null; } } }

    /// <summary>Đang hẹn thử lại dựng pipe? (test)</summary>
    internal static bool MoShopDangHenThuLai { get { lock (_moShopKhoa) { return _moShopThuLai is not null; } } }
}
