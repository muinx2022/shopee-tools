using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>Tự xoá SP đang bán theo yêu cầu</b> (plans/2026-12-11-tu-xoa-sp-theo-yeu-cau.md). Product Man báo shop có yêu cầu xoá ĐÃ xác nhận số (<see cref="IAutoProductMan.RequestAutoDeleteLive"/>);
/// host xếp vào hàng, rồi chạy việc <see cref="ViecQuanLySp.XoaSpDangBan"/> (cùng khung <see cref="ChayQuanLySpAsync"/> của Xoá bản nháp: cửa sổ xem mới mang cờ <c>deleteLive</c>, đóng khi xong).
/// Đang có việc tự động khác ⇒ xếp hàng, chạy ngay sau khi nó xong (<see cref="TiepTucHangXoaLiveSauViec"/>).
/// </summary>
public sealed partial class XemLaneHost
{
    /// <summary>Shop vừa thử (kể cả lỗi) thì nhịp nền không thử lại trong chừng này; Dừng của người dùng cũng tạm dừng nhịp nền chừng này.</summary>
    internal static readonly TimeSpan XoaLiveNghiThuLai = TimeSpan.FromMinutes(30);

    private sealed record MucXoaLive(long AccountId, string ShopLogin, long SellerShopId);

    private readonly object _khoaHangXoaLive = new();
    private readonly List<MucXoaLive> _hangXoaLive = new();
    private readonly Dictionary<long, DateTime> _xoaLiveThuLuc = new();
    private DateTime _xoaLiveTamDungDen = DateTime.MinValue;
    private bool _xoaLiveDangChay;
    private bool _luotCuoiBiDung;

    /// <summary>CHỖ NỐI TEST: đồng hồ của việc tự xoá (UTC).</summary>
    internal Func<DateTime> GioXoaLive { get; set; } = () => DateTime.UtcNow;

    /// <summary>Số shop đang chờ trong hàng tự xoá (chỉ để test soi).</summary>
    internal int SoMucHangXoaLive { get { lock (_khoaHangXoaLive) { return _hangXoaLive.Count; } } }

    public event Action<AutoDeleteLiveStatus>? AutoDeleteLiveStatusChanged;

    public bool DangXoaSpTuDong => _xoaLiveDangChay;

    private void BaoTrangThaiXoaLive(string cau, bool xong)
    {
        DatTrangThai(cau);
        try { AutoDeleteLiveStatusChanged?.Invoke(new AutoDeleteLiveStatus(cau, xong)); } catch { /* người nghe hỏng không được làm vỡ việc */ }
    }

    public AutoDeleteLiveAck RequestAutoDeleteLive(IReadOnlyList<AutoDeleteLiveTarget> targets, bool userInitiated)
    {
        try
        {
            var now = GioXoaLive();
            if (userInitiated) { _xoaLiveTamDungDen = DateTime.MinValue; }
            else if (now < _xoaLiveTamDungDen)
            {
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Nothing, $"Tự xoá đang tạm dừng đến {_xoaLiveTamDungDen.ToLocalTime():HH:mm} vì bạn vừa bấm Dừng — tạo yêu cầu mới để chạy lại.", Array.Empty<long>());
            }

            var dong = _svc.Results.LayShopChoMoShop();
            var nhan = new List<long>();
            var boQua = new List<string>();
            foreach (var t in targets.GroupBy(x => x.SellerShopId).Select(g => g.First()))
            {
                lock (_khoaHangXoaLive)
                {
                    if (_hangXoaLive.Any(m => m.SellerShopId == t.SellerShopId)) { nhan.Add(t.SellerShopId); continue; }
                }
                if (!userInitiated && _xoaLiveThuLuc.TryGetValue(t.SellerShopId, out var lanTruoc) && now - lanTruoc < XoaLiveNghiThuLai) { continue; }
                var ten = string.IsNullOrWhiteSpace(t.ShopName) ? t.SellerShopId.ToString(CultureInfo.InvariantCulture) : t.ShopName!;
                var tim = TimTaiKhoanMoShop.Tim(t.SellerShopId, t.OrdersUsername, dong);
                if (tim.Code != MoShopMa.Ok || tim.AccountId is not long accountId || string.IsNullOrWhiteSpace(tim.ShopLogin))
                {
                    boQua.Add($"{ten}: chưa biết tài khoản check đơn giữ shop (ghép shop trong Product Man) — xoá tay");
                    continue;
                }
                lock (_khoaHangXoaLive) { _hangXoaLive.Add(new MucXoaLive(accountId, tim.ShopLogin!, t.SellerShopId)); }
                nhan.Add(t.SellerShopId);
            }
            foreach (var b in boQua) { Log(null, "[Tự xoá SP đang bán] " + b); }

            if (nhan.Count == 0)
            {
                var cau = boQua.Count > 0 ? "Tự xoá SP không nhận shop nào — " + string.Join("; ", boQua.Take(2)) : "Không có shop nào cần tự xoá lúc này.";
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Nothing, cau, nhan);
            }

            if (_xoaLiveDangChay || DangChayTuDong)
            {
                var cau = $"Đã xếp hàng xoá SP của {nhan.Count} shop — sẽ tự xoá ngay sau khi việc tự động đang chạy xong.";
                BaoTrangThaiXoaLive(cau, false);
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Queued, cau, nhan);
            }
            if (DangMoHoSoXem)
            {
                var cau = $"Đã xếp hàng xoá SP của {nhan.Count} shop — cửa sổ xem đang bận mở shop, lượt tự xoá kế tiếp sẽ chạy khi nó xong.";
                BaoTrangThaiXoaLive(cau, false);
                return new AutoDeleteLiveAck(AutoDeleteLiveState.Queued, cau, nhan);
            }

            _xoaLiveDangChay = true;
            var batDau = $"Bắt đầu tự xoá SP đang bán của {nhan.Count} shop...";
            BaoTrangThaiXoaLive(batDau, false);
            XemLaneUi.XepHang(() => { _ = ChayHangXoaLiveAsync(); });
            return new AutoDeleteLiveAck(AutoDeleteLiveState.Started, batDau, nhan);
        }
        catch (Exception ex)
        {
            Log(null, "[Tự xoá SP đang bán] lỗi: " + ex);
            return new AutoDeleteLiveAck(AutoDeleteLiveState.Nothing, "Tự xoá SP lỗi: " + ex.Message, Array.Empty<long>());
        }
    }

    /// <summary>Gọi cuối mỗi việc tự động KHÁC (sau khi form báo xong): còn hàng tự xoá ⇒ chạy ngay; việc vừa bị Dừng ⇒ bỏ hàng + tạm dừng nhịp nền.</summary>
    private void TiepTucHangXoaLiveSauViec(bool biDung)
    {
        try
        {
            lock (_khoaHangXoaLive)
            {
                if (_hangXoaLive.Count == 0) { return; }
                if (biDung)
                {
                    _hangXoaLive.Clear();
                    _xoaLiveTamDungDen = GioXoaLive() + XoaLiveNghiThuLai;
                }
                else if (_xoaLiveDangChay) { return; }
                else { _xoaLiveDangChay = true; }
            }
            if (biDung)
            {
                BaoTrangThaiXoaLive("Đã bỏ hàng tự xoá SP vì bạn dừng việc tự động — tạo yêu cầu mới để chạy lại.", true);
                return;
            }
            XemLaneUi.XepHang(() => { _ = ChayHangXoaLiveAsync(); });
        }
        catch (Exception ex) { Log(null, "[Tự xoá SP đang bán] lỗi: " + ex); }
    }

    /// <summary>Vòng xử lý hàng (đã đặt <c>_xoaLiveDangChay</c>): mỗi tài khoản một lượt <see cref="ViecQuanLySp.XoaSpDangBan"/>. Không ném.</summary>
    private async Task ChayHangXoaLiveAsync()
    {
        string cauCuoi = "Tự xoá SP đang bán: không có gì để chạy.";
        try
        {
            while (true)
            {
                List<MucXoaLive> nhom;
                lock (_khoaHangXoaLive)
                {
                    if (_hangXoaLive.Count == 0) { break; }
                    var acc = _hangXoaLive[0].AccountId;
                    nhom = _hangXoaLive.Where(m => m.AccountId == acc).ToList();
                    _hangXoaLive.RemoveAll(m => m.AccountId == acc);
                }
                var accountId = nhom[0].AccountId;
                if (_quanLySpVm is { DangChay: true })
                {
                    // Có việc khác vừa chạy xen vào: trả lại hàng, việc đó xong sẽ gọi tiếp.
                    lock (_khoaHangXoaLive) { _hangXoaLive.InsertRange(0, nhom); }
                    cauCuoi = "Đang có việc tự động khác — tự xoá SP chạy ngay sau khi nó xong.";
                    break;
                }
                var loi = MoFormTuDong(accountId);
                if (loi is not null)
                {
                    cauCuoi = "Tự xoá SP không chạy được: " + loi;
                    Log(EmailCua(accountId), "[Tự xoá SP đang bán] " + cauCuoi);
                    foreach (var m in nhom) { _xoaLiveThuLuc[m.SellerShopId] = GioXoaLive(); }
                    continue;
                }

                var mucTieu = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var m in nhom) { mucTieu.TryAdd(m.ShopLogin, m.SellerShopId.ToString(CultureInfo.InvariantCulture)); _xoaLiveThuLuc[m.SellerShopId] = GioXoaLive(); }
                _luotCuoiBiDung = false;
                BaoTrangThaiXoaLive($"Tự xoá SP đang bán: mở list shop để xoá {mucTieu.Count} shop của tài khoản {EmailCua(accountId)}...", false);
                var cau = await ChayQuanLySpAsync(accountId, ViecQuanLySp.XoaSpDangBan, mucTieu);
                if (!string.IsNullOrWhiteSpace(cau)) { cauCuoi = cau!; }
                if (_luotCuoiBiDung)
                {
                    lock (_khoaHangXoaLive) { _hangXoaLive.Clear(); }
                    _xoaLiveTamDungDen = GioXoaLive() + XoaLiveNghiThuLai;
                    cauCuoi += " Tự xoá tạm dừng 30 phút (tạo yêu cầu mới để chạy lại).";
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            cauCuoi = "Tự xoá SP đang bán lỗi: " + ex.Message;
            Log(null, "[Tự xoá SP đang bán] " + ex);
        }
        finally
        {
            _xoaLiveDangChay = false;
            BaoTrangThaiXoaLive(cauCuoi, true);
        }
    }
}
