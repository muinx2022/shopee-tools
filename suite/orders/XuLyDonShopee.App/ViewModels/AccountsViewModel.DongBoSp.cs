using System;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// Nút <b>"Đồng bộ SP ngay"</b> của tab "Shops" (plans/2026-11-30-dong-bo-sp-sau-check-don.md, B4).
/// <para>Nút CHỈ ĐẶT YÊU CẦU vào DB (<c>account_shops.sp_yeu_cau</c>) cho mọi shop của tài khoản đang xem; việc đọc Shopee do vòng check đơn làm
/// khi tới lượt từng shop (<c>DongBoSanPhamVong</c>). Vì vậy nút <b>không khởi động phiên, không ngắt vòng đang chạy, không đánh thức vòng đang nghỉ</b> —
/// và không đụng trình duyệt/Shopee/Hub gì cả.</para>
/// </summary>
public partial class AccountsViewModel
{
    /// <summary>Dòng báo kết quả của lần bấm nút gần nhất (null = ẩn).</summary>
    [ObservableProperty]
    private string? _dongBoSpThongBao;

    /// <summary>Tài khoản mà <see cref="DongBoSpThongBao"/> đang nói về (H2: đổi tài khoản thì xoá thông báo).</summary>
    private long? _idThongBaoDongBoSp;

    private void DatThongBaoDongBoSp(long id, string cau)
    {
        _idThongBaoDongBoSp = id;
        DongBoSpThongBao = cau;
    }

    /// <summary>Tooltip của nút — nói đúng các ý ở trên.</summary>
    public const string DongBoSpTooltip =
        "Đặt yêu cầu đồng bộ danh sách SP cho các shop ĐÃ TICK cột \"Đồng bộ SP\" của tài khoản này (chưa tick shop nào thì nút nhắc tick trước). App đọc DẦN SP của từng shop: mỗi lượt check đơn xong shop đó, "
        + "đọc vài trang trên tab đang mở (không mở trình duyệt riêng, không ngắt vòng đang chạy, không đánh thức vòng đang nghỉ); shop vài nghìn SP đọc xong trong nhiều ngày. "
        + "Bấm khi đang đọc dở thì đọc tiếp, KHÔNG bắt đầu lại. Nút KHÔNG vượt được chặn 24 giờ khi Shopee giới hạn tần suất. "
        + "Chỉ đặt cho các shop của lần đọc danh sách shop gần nhất (shop đã rời danh sách thì bỏ qua); yêu cầu quá 30 ngày chưa tới lượt thì tự bỏ. "
        + "Cần máy đã nối Hub. Bấm lần hai không nhân đôi. Mỗi shop bắt đầu tối đa 3 lần.";

    /// <summary>Trạng thái ô tick ở TIÊU ĐỀ cột: true = mọi shop đã tick, false = không shop nào, null = lẫn lộn.</summary>
    [ObservableProperty]
    private bool? _spTatCaTick = false;

    /// <summary>Người dùng tick / bỏ tick MỘT shop ở lưới → ghi DB (<c>account_shops.sp_bat</c>). Gọi từ <c>ShopPrepareRow.SpBatDoi</c> (UI thread).</summary>
    private void DoiSpBatCuaDong(ShopPrepareRow row, bool bat)
    {
        if (SelectedRow?.Id is not long id)
        {
            return;
        }

        try
        {
            _services.Results.DatSpBat(id, row.ShopLogin, bat);
            var email = _services.Accounts.GetById(id)?.Email;
            if (!string.IsNullOrWhiteSpace(email))
            {
                _services.Log.Append(email, $"Đồng bộ SP: {(bat ? "BẬT" : "TẮT")} cho shop \"{row.ShopLogin}\" (cột \"Đồng bộ SP\").");
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = "Không lưu được ô tick đồng bộ SP: " + ex.Message;
        }

        CapNhatSpTatCaTick();
    }

    /// <summary>Ô tick ở tiêu đề: bật / tắt đồng bộ SP cho MỌI shop đang hiện của tài khoản (không đụng tiến độ lượt dở — tắt chỉ làm lượt dở đứng im).</summary>
    [RelayCommand]
    private void DatSpBatTatCa(bool bat)
    {
        if (SelectedRow?.Id is not long id)
        {
            return;
        }

        try
        {
            foreach (var r in ResultRows) { _services.Results.DatSpBat(id, r.ShopLogin, bat); }
            var email = _services.Accounts.GetById(id)?.Email;
            if (!string.IsNullOrWhiteSpace(email))
            {
                _services.Log.Append(email, $"Đồng bộ SP: {(bat ? "BẬT" : "TẮT")} cho TẤT CẢ {ResultRows.Count} shop đang hiện.");
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = "Không lưu được ô tick đồng bộ SP: " + ex.Message;
        }

        LoadResults();
    }

    /// <summary>Tính lại <see cref="SpTatCaTick"/> từ các dòng đang hiện.</summary>
    internal void CapNhatSpTatCaTick()
    {
        var bat = ResultRows.Count(r => r.SpBat);
        SpTatCaTick = ResultRows.Count == 0 || bat == 0 ? false : bat == ResultRows.Count ? true : null;
    }

    [RelayCommand]
    private void DongBoSpNgay()
    {
        if (_editingId is not long id || !CanRun)
        {
            DatThongBaoDongBoSp(_editingId ?? -1, "Chọn một tài khoản đã lưu rồi mới bấm.");
            return;
        }

        if (!_services.HubDaNoiChoDongBoSp)
        {
            DatThongBaoDongBoSp(id, "Máy chưa nối Hub nên chưa đồng bộ SP được (Hub là nơi nhận danh sách SP) — nối Hub rồi bấm lại. Chưa đặt yêu cầu nào.");
            return;
        }

        int soShop;
        try
        {
            // Chỉ shop ĐÃ TICK (cột "Đồng bộ SP"): chưa tick shop nào thì hướng dẫn tick trước — KHÔNG đặt yêu cầu cho shop chưa bật.
            var daTick = _services.Results.GetDongBoSpTheoTaiKhoan(id).Where(s => s.SpBat).Select(s => s.ShopLogin).ToList();
            if (daTick.Count == 0)
            {
                DatThongBaoDongBoSp(id, "Chưa tick shop nào ở cột \"Đồng bộ SP\" — tick các shop muốn đồng bộ (hoặc ô tick ở tiêu đề cột để chọn tất cả) rồi bấm lại. Chưa đặt yêu cầu nào.");
                return;
            }

            // H3: chỉ shop của LẦN ĐỌC DANH SÁCH GẦN NHẤT (shop đã rời danh sách thì vòng sau không bao giờ tới nó — yêu cầu treo mãi). Không xác định được (mốc
            // updated_at hỏng / không có) thì đặt cho MỌI shop đã tick — cột "Đồng bộ SP" hiện ngày đặt khi không phải hôm nay, và yêu cầu quá 30 ngày tự bỏ.
            var ganNhat = _services.Results.LayShopLanDocGanNhat(id);
            var chiShop = ganNhat is null ? daTick : daTick.Where(l => ganNhat.Contains(l, StringComparer.Ordinal)).ToList();
            soShop = _services.Results.DatYeuCauDongBoSp(id, Guid.NewGuid().ToString("N"), DateTime.UtcNow, chiShop);
        }
        catch (Exception ex)
        {
            DatThongBaoDongBoSp(id, "Không đặt được yêu cầu: " + ex.Message);
            return;
        }

        if (soShop == 0)
        {
            DatThongBaoDongBoSp(id, "Tài khoản này chưa có shop nào (app chưa đọc được danh sách shop) — chạy check đơn một lần để app đọc shop rồi bấm lại. Chưa đặt yêu cầu nào.");
            return;
        }

        DatThongBaoDongBoSp(id, $"Đã đặt {soShop} shop đã tick — sẽ đọc dần SP khi check đơn tới lượt từng shop (shop đang đọc dở thì đọc tiếp, không bắt đầu lại)");
        var email = _services.Accounts.GetById(id)?.Email;
        if (!string.IsNullOrWhiteSpace(email))
        {
            _services.Log.Append(email, $"Đồng bộ SP ngay: đã đặt yêu cầu cho {soShop} shop — đồng bộ khi check đơn tới lượt từng shop.");
        }

        LoadResults(); // cột "Đồng bộ SP" chuyển sang "chờ lượt" ngay
    }
}
