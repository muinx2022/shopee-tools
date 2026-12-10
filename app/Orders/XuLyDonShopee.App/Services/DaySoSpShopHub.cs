using System;
using System.Threading;
using System.Threading.Tasks;

namespace XuLyDonShopee.App.Services;

/// <summary>Kết quả MỘT lần đẩy số SP của shop lên Hub (do hook <see cref="AppServices.DaySoSpLenHub"/> trả).</summary>
public enum KetQuaDaySoSp
{
    /// <summary>Máy chưa nối / chưa cấu hình Hub — KHÔNG phải lỗi: im lặng, không log.</summary>
    ChuaCauHinh,

    /// <summary>Hub nhận OK (kể cả khi Hub bỏ qua vì đã có số mới hơn).</summary>
    Ok,

    /// <summary>Mạng / Hub lỗi / Hub cũ chưa có route — ghi log một dòng; lần đọc shop kế tiếp sẽ đẩy số mới.</summary>
    Loi,
}

/// <summary>
/// <b>Đẩy số SP đang đăng / hạn mức của shop lên Hub</b> — số mà bước cuối flow shop đọc từ Shopee (<c>get_product_count_limit</c>) và vốn chỉ lưu SQLite cục bộ.
/// Hub giữ để Product Man (có thể ở máy khác) hiện "Đang hoạt động: x/y".
/// <list type="bullet">
/// <item><b>Best-effort, chạy nền</b> (<see cref="DayNen"/>): KHÔNG chặn, KHÔNG ném vào flow shop; trần chờ <see cref="TranChoMotLanDay"/>; lỗi chỉ ghi một dòng nhật ký.</item>
/// <item><b>Không đẩy null đè số tốt:</b> cả hai số null (đọc hỏng) ⇒ không gọi gì. Một nửa null ⇒ vẫn đẩy phần có — Hub giữ nửa kia (COALESCE).</item>
/// <item><b>Hub chưa cấu hình ⇒ im</b> (<see cref="KetQuaDaySoSp.ChuaCauHinh"/>).</item>
/// <item>Giờ đọc (<c>docLuc</c>) chụp NGAY lúc gọi, không phải lúc gói tới Hub — hai lần đọc cùng shop tới lệch thứ tự thì Hub vẫn giữ số mới hơn.</item>
/// </list>
/// Nhãn shop = <c>shopLogin</c> của callback đọc số — chính nhãn <see cref="OrdersBridgeSession.KhoaShop"/> mà báo danh và đẩy đơn dùng, nên rơi vào cùng một dòng shop trên Hub.
/// </summary>
public sealed class DaySoSpShopHub
{
    /// <summary>Trần chờ cho MỘT lần đẩy (gói vài chục byte — quá dài là Hub đang treo).</summary>
    internal static readonly TimeSpan TranChoMotLanDay = TimeSpan.FromSeconds(20);

    private readonly Func<Func<string, int?, int?, DateTimeOffset, CancellationToken, Task<KetQuaDaySoSp>>?> _layHook;

    /// <param name="layHook">Đọc TƯƠI hook <see cref="AppServices.DaySoSpLenHub"/> mỗi lần (shell rót sau khi dựng).</param>
    public DaySoSpShopHub(Func<Func<string, int?, int?, DateTimeOffset, CancellationToken, Task<KetQuaDaySoSp>>?> layHook)
        => _layHook = layHook;

    /// <summary>Đẩy CHẠY NỀN — trả ngay. Không bao giờ ném.</summary>
    public void DayNen(string shopLogin, int? tongSp, int? gioiHanSp, Action<string>? log)
    {
        if (!CoSoDeDay(shopLogin, tongSp, gioiHanSp) || _layHook() is null)
        {
            return;
        }

        var docLuc = DateTimeOffset.UtcNow;
        _ = Task.Run(async () =>
        {
            try { await DayAsync(shopLogin, tongSp, gioiHanSp, docLuc, log).ConfigureAwait(false); }
            catch (Exception ex) { log?.Invoke("Đẩy số SP shop lên Hub lỗi (bỏ qua): " + ex); }
        });
    }

    /// <summary>PURE — có gì đáng đẩy không: cần nhãn shop và ít nhất một số.</summary>
    internal static bool CoSoDeDay(string? shopLogin, int? tongSp, int? gioiHanSp)
        => !string.IsNullOrWhiteSpace(shopLogin) && (tongSp.HasValue || gioiHanSp.HasValue);

    /// <summary>Thân của <see cref="DayNen"/> — tách ra để test chờ được. Không ném (trừ huỷ chủ động qua <paramref name="ct"/>).</summary>
    internal async Task DayAsync(string shopLogin, int? tongSp, int? gioiHanSp, DateTimeOffset docLuc, Action<string>? log, CancellationToken ct = default)
    {
        var hook = _layHook();
        if (hook is null || !CoSoDeDay(shopLogin, tongSp, gioiHanSp))
        {
            return;
        }

        var nhan = shopLogin.Trim();
        try
        {
            using var het = CancellationTokenSource.CreateLinkedTokenSource(ct);
            het.CancelAfter(TranChoMotLanDay);
            var kq = await hook(nhan, tongSp, gioiHanSp, docLuc, het.Token).ConfigureAwait(false);
            if (kq == KetQuaDaySoSp.Loi)
            {
                log?.Invoke($"Chưa đẩy được số SP shop \"{nhan}\" lên Hub (Hub offline / bản cũ?) — lần đọc sau sẽ đẩy lại.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            log?.Invoke($"Đẩy số SP shop \"{nhan}\" lên Hub quá hạn — bỏ qua, lần đọc sau đẩy lại.");
        }
        catch (Exception ex)
        {
            log?.Invoke($"Đẩy số SP shop \"{nhan}\" lên Hub lỗi: {ex.Message}");
        }
    }
}
