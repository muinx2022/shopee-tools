using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// <b>Phiên chạy</b> của màn Tài khoản: mở/dừng phiên check đơn (một tài khoản hoặc hàng loạt theo tick),
/// lệnh từ Hub (<c>run</c> / <c>stop-all</c>), lát cắt "Chạy thử (bridge)" extension↔C#, đổ trạng thái phiên
/// vào form và ghi cookie phiên bắt được về DB.
/// <para>KM / Combo / Flash Sale đã tách hoàn toàn sang tab <b>Marketing</b> (<c>Shopee.Marketing</c>, làn
/// cầu nối riêng cổng 47823, hồ sơ riêng) — check đơn không còn nhường khung, hoãn lượt hay chạy KM.</para>
/// </summary>
public partial class AccountsViewModel
{
    /// <summary>Dòng hướng dẫn/trạng thái hiển thị (đổ từ phiên của tài khoản đang chọn; null = ẩn).</summary>
    [ObservableProperty]
    private string? _busyStatus;

    /// <summary>Trạng thái theo dõi đơn "Chờ Lấy Hàng" (đổ từ phiên của tài khoản đang chọn; null = ẩn).</summary>
    [ObservableProperty]
    private string? _orderStatus;

    /// <summary>Cho dừng khi tài khoản đang chọn có phiên đang chạy.</summary>
    public bool CanStopSeller => _editingId is not null && _services.Sessions.IsRunning(_editingId ?? -1);

    /// <summary>
    /// Cho nút "Chạy" khi đang xem/sửa một tài khoản ĐÃ LƯU (có Id) — KHÔNG phụ thuộc phiên đang chạy. Bấm =
    /// MỞ PHIÊN (đăng nhập subaccount rồi tự lặp qua các shop). Tài khoản mới chưa lưu (IsNew) → tắt nút.
    /// </summary>
    public bool CanRun => IsEditing && !IsNew && _editingId is not null;

    /// <summary>Cho phép "dừng/đóng" khi có phiên production đang chạy, HOẶC đang chạy lát cắt cầu nối, HOẶC còn một
    /// cửa sổ của lát cắt hồ sơ chính để lại (Chạy thử).</summary>
    public bool CanStop => TinhCanStop(CanStopSeller, _bridgeRunning, CuaSoXemDangMo);

    /// <summary>
    /// PURE — có thứ gì đang mở cần đóng không (phiên check đơn, lát cắt đang chạy, hoặc cửa sổ lát cắt để lại).
    /// Cửa sổ list shop (làn Xem) thuộc Product Man, làn Marketing thuộc tab Marketing — không nằm ở đây.
    /// </summary>
    internal static bool TinhCanStop(bool phienProductionDangChay, bool latCatDangChay, bool cuaSoXemDangMo)
        => phienProductionDangChay || latCatDangChay || cuaSoXemDangMo;

    /// <summary>Nút "Đóng cửa sổ" có bấm được không: còn cửa sổ lát cắt để lại (hồ sơ chính), HOẶC lát cắt đang chạy.</summary>
    public bool CoTheDongCuaSo => CuaSoXemDangMo || _bridgeRunning;

    /// <summary>
    /// PURE — có phải đóng cửa sổ lát cắt (hồ sơ chính) đang để lại không, khi một thao tác vừa tác động lên tập tài
    /// khoản <paramref name="idsTacDong"/> ("Dừng đã chọn" / "Chạy đã chọn").
    /// </summary>
    internal static bool NenDongCuaSoXem(long? pocAccountId, IReadOnlyCollection<long> idsTacDong)
        => pocAccountId is long id && idsTacDong.Contains(id);

    /// <summary><b>TÊN VIỆC của lát cắt cầu nối đang chạy</b> (<c>"Chạy thử (bridge)"</c> …) — <c>null</c> = không lát cắt nào đang chạy.</summary>
    internal string? TenLatCatDangChay { get; private set; }

    /// <summary><b>TÀI KHOẢN mà lát cắt cầu nối đang chạy THUỘC VỀ</b> — <c>null</c> = không lát cắt nào đang chạy.</summary>
    internal long? TaiKhoanLatCatDangChay { get; private set; }

    /// <summary>Thân của hook <see cref="AppServices.LatCatDangChayCua"/> (rót trong ctor).</summary>
    private string? LatCatDangChayCua(long accountId)
        => LatCatCua(_bridgeRunning, TaiKhoanLatCatDangChay, TenLatCatDangChay, accountId);

    /// <summary>(THUẦN) Tên lát cắt mà máy đang chạy CHO ĐÚNG <paramref name="accountId"/> — <c>null</c> = không có.</summary>
    internal static string? LatCatCua(bool bridgeRunning, long? taiKhoanLatCat, string? ten, long accountId)
        => bridgeRunning && taiKhoanLatCat == accountId && !string.IsNullOrWhiteSpace(ten) ? ten : null;

    /// <summary>CHỖ NỐI TEST: dựng <see cref="TenLatCatDangChay"/> / <see cref="TaiKhoanLatCatDangChay"/> mà không phóng Brave.</summary>
    internal void DatTenLatCatChoTest(string? ten, long? taiKhoan = null, bool giuCauNoi = false)
    {
        TenLatCatDangChay = ten;
        TaiKhoanLatCatDangChay = taiKhoan;
        _bridgeRunning = giuCauNoi;
    }

    /// <summary>CHỖ NỐI TEST: dựng "cửa sổ lát cắt của <paramref name="accountId"/> còn để lại" cùng token huỷ.</summary>
    internal void DatCuaSoXemChoTest(long? accountId, System.Threading.CancellationTokenSource? cts)
    {
        _pocAccountId = accountId;
        _bridgeCts = cts;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════════════════
    // MƯỢN / TRẢ HỒ SƠ CHÍNH (cho lát cắt "Chạy thử (bridge)" trên cổng 47821).
    //     MuonHoSoAsync : dừng MỌI phiên đang hoạt động → chờ Active RỖNG → xin khoá xuyên máy
    //     TraHoSo       : nhả khoá + chạy lại ĐÚNG TẬP đã dừng + xoá cờ
    // ══════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>Các tài khoản mà CHÍNH lượt mượn này đã tạm dừng — phải chạy lại BẰNG HẾT khi trả hồ sơ.</summary>
    private readonly HashSet<long> _dsTkDaDung = new();

    /// <summary>Các tài khoản người dùng đã CHỦ ĐỘNG bảo dừng trong lúc lượt mượn hồ sơ này đang bay.</summary>
    private readonly HashSet<long> _dsTkNguoiDungDungTay = new();

    /// <summary>Hạn chờ MỌI phiên dừng hẳn (nhả khoá + đóng Brave + <c>Dispose</c> kênh). 30s.</summary>
    internal static TimeSpan HanChoDungHan = TimeSpan.FromSeconds(30);

    /// <summary>Nhịp hỏi lại "đã dừng hẳn chưa".</summary>
    private static readonly TimeSpan NhipHoiDungHan = TimeSpan.FromMilliseconds(300);

    /// <summary>Lượt nhả khoá gần nhất — có thể CÒN ĐANG BAY.</summary>
    private Task _luotNhaKhoaCuoi = Task.CompletedTask;

    /// <summary>Nối một lượt nhả khoá vào ĐUÔI lượt trước (nuốt lỗi của lượt trước để chuỗi không đứt).</summary>
    private async Task NoiTiepNhaKhoa(Task truoc)
    {
        try { await truoc; } catch { /* lượt trước hỏng cũng không được chặn lượt này */ }
        await NhaKhoaXemAsync();
    }

    /// <summary>MƯỢN hồ sơ: dừng MỌI phiên đang hoạt động → chờ <c>Sessions.Active</c> RỖNG → xin khoá xuyên máy.</summary>
    private async Task<bool> MuonHoSoAsync(
        string email, string tenViec, bool tuChayLaiKhiXong, System.Threading.CancellationToken ct)
    {
        var dangChay = _services.Sessions.Active;
        if (dangChay.Count > 0)
        {
            var ten = dangChay
                .Select(p => _services.Accounts.GetById(p.AccountId)?.Email ?? $"#{p.AccountId}")
                .ToList();
            _services.Log.Append(email,
                $"Tạm dừng check đơn ({string.Join(", ", ten)}) để {ThuongHoaChuDau(tenViec)} — vòng đang chạy dở "
                + "BỊ CẮT, "
                + (tuChayLaiKhiXong ? "xong lượt này app tự chạy lại" : "đóng cửa sổ xong sẽ chạy lại")
                + " TỪ ĐẦU vòng mới (không phải đăng nhập lại: vẫn hồ sơ + cookie cũ).");
            BusyStatus = "Đang tạm dừng check đơn để nhường hồ sơ...";

            foreach (var p in dangChay)
            {
                _dsTkDaDung.Add(p.AccountId);
                _dsTkNguoiDungDungTay.Remove(p.AccountId);
                _services.Sessions.Stop(p.AccountId);
            }

            var han = DateTime.UtcNow + HanChoDungHan;
            while (_services.Sessions.Active.Count > 0)
            {
                if (DateTime.UtcNow >= han)
                {
                    var loi = $"Chờ {HanChoDungHan.TotalSeconds:0}s mà phiên check đơn chưa dừng hẳn — KHÔNG "
                              + $"{ThuongHoaChuDau(tenViec)} (chạy lúc này là tranh hồ sơ + cổng cầu nối + khoá "
                              + "chạy với chính nó). Thử lại sau.";
                    _services.Log.Append(email, loi);
                    BusyStatus = loi;
                    return false;
                }

                BusyStatus = "Đang chờ phiên check đơn đóng trình duyệt và nhả cổng cầu nối...";
                await Task.Delay(NhipHoiDungHan, ct);
            }

            UpdateSelectedSessionStatus();
        }

        try { await _luotNhaKhoaCuoi; } catch { /* lượt nhả trước hỏng thì thôi, vẫn xin tiếp */ }

        return await XinKhoaXemAsync(email, ct);
    }

    /// <summary>TRẢ hồ sơ: nhả khoá xuyên máy + chạy lại ĐÚNG TẬP phiên mà lượt mượn này đã dừng.</summary>
    private void TraHoSo()
    {
        var ds = _dsTkDaDung.Where(id => !_dsTkNguoiDungDungTay.Contains(id)).ToList();
        var boQua = _dsTkDaDung.Where(_dsTkNguoiDungDungTay.Contains).ToList();
        _dsTkDaDung.Clear();
        _dsTkNguoiDungDungTay.Clear();

        _luotNhaKhoaCuoi = NoiTiepNhaKhoa(_luotNhaKhoaCuoi);

        foreach (var id in boQua)
        {
            _services.Log.Append(_services.Accounts.GetById(id)?.Email ?? EditEmail,
                "Đã đóng cửa sổ — check đơn KHÔNG mở lại: bạn đã bấm Dừng tài khoản này trong lúc mượn hồ sơ.");
        }
        if (ds.Count == 0)
        {
            return;
        }

        foreach (var id in ds)
        {
            var email = _services.Accounts.GetById(id)?.Email ?? EditEmail;
            _services.Log.Append(email, "Đã đóng cửa sổ — chạy lại check đơn.");
            ChayLaiPhienCheckDon(id);
        }
        UpdateSelectedSessionStatus();
    }

    /// <summary>Chỗ nối CHẠY LẠI một phiên check đơn — production gọi <c>_services.Sessions.Start</c>; test rót bản ghi lại id.</summary>
    internal Action<long> ChayLaiPhienCheckDon
    {
        get => _chayLaiPhienCheckDon ??= id => _services.Sessions.Start(id);
        set => _chayLaiPhienCheckDon = value;
    }

    private Action<long>? _chayLaiPhienCheckDon;

    /// <summary>CHỖ NỐI TEST: mô phỏng "lượt mượn hồ sơ này đã tạm dừng phiên của <paramref name="ids"/>" rồi TRẢ hồ sơ.</summary>
    internal void TraHoSoChoTest(params long[] ids)
    {
        foreach (var id in ids) { _dsTkDaDung.Add(id); }
        TraHoSo();
    }

    /// <summary>Câu từ chối khi người dùng bấm một nút MỞ PHIÊN trong lúc lát cắt cầu nối còn chạy.</summary>
    internal const string CauTuChoiViLatCatDangChay =
        "Đang chạy thử trên hồ sơ chính — đợi xong hoặc bấm 'Đóng cửa sổ' rồi hãy mở phiên.";

    /// <summary>Chốt cửa: lát cắt cầu nối đang chạy thì MỌI đường mở phiên production phải lùi.</summary>
    private bool DaTuChoiViLatCatDangChay(string logSource)
    {
        if (!_bridgeRunning)
        {
            return false;
        }

        _services.Log.Append(logSource, CauTuChoiViLatCatDangChay);
        BusyStatus = CauTuChoiViLatCatDangChay;
        return true;
    }

    /// <summary>Nhãn nguồn log cho các thông báo cấp-BATCH.</summary>
    private const string BatchLogSource = "Hàng loạt";

    // ══════════ LỆNH NGƯỜI DÙNG BẤM TRÊN HUB (▶ Chạy / ✖ Dừng) ══════════

    /// <summary>Nhãn NGƯỜI ĐỌC của một hành động hub.</summary>
    internal static string NhanLenhTuHub(string action) => action switch
    {
        HanhDongLenhTuHub.Chay => "▶ Chạy",
        HanhDongLenhTuHub.DungTatCa => "✖ Dừng",
        _ => action,
    };

    /// <summary>Hạn LUỒNG POLL đứng đợi UI thread xử xong một lệnh hub (5 giây).</summary>
    internal TimeSpan HanChoLenhTuHub { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>CHỖ NỐI TEST cho hai phép marshal về UI thread của <see cref="ThiHanhLenhTuHub"/>.</summary>
    internal Func<bool> UiCoQuyen { get; set; } = Services.UiDispatch.CheckAccess;
    internal Action<Action> UiXepHang { get; set; } = Services.UiDispatch.Post;

    /// <summary><b>Cửa vào của <see cref="AppServices.LenhTuHub"/></b> — marshal thân lệnh về UI thread.</summary>
    internal (string Status, string? Error) ThiHanhLenhTuHub(string action, long accountId, string email)
    {
        if (UiCoQuyen())
        {
            return XuLyLenhTuHub(action, accountId, email);
        }

        var trangThai = 0;
        var oCho = new TaskCompletionSource<(string Status, string? Error)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        UiXepHang(() =>
        {
            if (System.Threading.Interlocked.CompareExchange(ref trangThai, 1, 0) != 0)
            {
                oCho.TrySetResult((KetQuaLenhTuHub.Failed, "lệnh đã quá hạn chờ, app bỏ qua"));
                return;
            }
            try { oCho.TrySetResult(XuLyLenhTuHub(action, accountId, email)); }
            catch (Exception ex) { oCho.TrySetException(ex); }
        });

        try
        {
            if (!oCho.Task.Wait(HanChoLenhTuHub))
            {
                if (System.Threading.Interlocked.CompareExchange(ref trangThai, 2, 0) == 0)
                {
                    return (KetQuaLenhTuHub.Failed,
                        "app chưa xử kịp lệnh (giao diện đang bận) — bấm lại sau ít phút");
                }
                if (!oCho.Task.Wait(HanChoLenhTuHub))
                {
                    return (KetQuaLenhTuHub.Failed, "app đã nhận lệnh nhưng chưa trả kết quả kịp — kiểm tra nhật ký máy");
                }
            }
            return oCho.Task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            return (KetQuaLenhTuHub.Failed, ex.Message);
        }
    }

    /// <summary><b>THÂN của một lệnh hub — chạy trên UI THREAD.</b> Chỉ nhận <c>run</c> và <c>stop-all</c>.</summary>
    internal (string Status, string? Error) XuLyLenhTuHub(string action, long accountId, string email)
    {
        try
        {
            return action switch
            {
                HanhDongLenhTuHub.Chay => LenhHubChayCheckDon(accountId, email),
                HanhDongLenhTuHub.DungTatCa => LenhHubDungTaiKhoan(accountId, email),
                _ => (KetQuaLenhTuHub.Failed, $"bản client này chưa hỗ trợ lệnh '{action}'"),
            };
        }
        catch (Exception ex)
        {
            _services.Log.Append(email, $"Hub ra lệnh '{action}' LỖI: " + ex.ToString());
            return (KetQuaLenhTuHub.Failed, ex.Message);
        }
    }

    /// <summary><b><c>run</c> — mở phiên CHECK ĐƠN.</b></summary>
    private (string Status, string? Error) LenhHubChayCheckDon(long accountId, string email)
    {
        var nhan = NhanLenhTuHub(HanhDongLenhTuHub.Chay);
        if (_services.Sessions.IsRunning(accountId))
        {
            return (KetQuaLenhTuHub.Done, "đã chạy sẵn");
        }

        if (_bridgeRunning)
        {
            _services.Log.Append(email, $"Hub ra lệnh: {nhan} — TỪ CHỐI. {CauTuChoiViLatCatDangChay}");
            return (KetQuaLenhTuHub.Failed, CauTuChoiViLatCatDangChay);
        }

        _services.Log.Append(email,
            $"Hub ra lệnh: {nhan} — mở phiên (đăng nhập rồi lặp qua các shop)...");
        _dsTkNguoiDungDungTay.Remove(accountId);
        _services.Sessions.Start(accountId);
        UpdateSelectedSessionStatus();
        return (KetQuaLenhTuHub.Done, null);
    }

    /// <summary><b><c>stop-all</c> — DỪNG phiên check đơn và lát cắt hồ sơ chính (nếu có) của đúng một tài khoản.</b></summary>
    private (string Status, string? Error) LenhHubDungTaiKhoan(long accountId, string email)
    {
        var nhan = NhanLenhTuHub(HanhDongLenhTuHub.DungTatCa);
        _services.Log.Append(email,
            $"Hub ra lệnh: {nhan} — dừng phiên check đơn (và lát cắt trên hồ sơ chính nếu có) của tài khoản này. "
            + "Máy vẫn chạy tài khoản khác.");
        ChayNenChoLenhHub(DungMotTaiKhoanAsync(accountId), email, nhan);
        return (KetQuaLenhTuHub.Done, null);
    }

    /// <summary>Thân của lệnh hub <c>stop-all</c>: dừng mọi hoạt động check đơn của đúng một tài khoản.</summary>
    private Task DungMotTaiKhoanAsync(long accountId)
    {
        _dsTkNguoiDungDungTay.Add(accountId);

        if (LatCatDangChayThuocTaiKhoan(_bridgeRunning, TaiKhoanLatCatDangChay, accountId))
        {
            TryKillPoc();
        }

        _services.Sessions.Stop(accountId);

        if (NenDongCuaSoXem(_pocAccountId, new[] { accountId }))
        {
            if (_bridgeRunning && TaiKhoanLatCatDangChay != accountId)
            {
                _services.Log.Append(NhatKyCuaCuaSoXem(),
                    "Hub ra lệnh Dừng: cửa sổ lát cắt để lại sẽ được đóng sau — máy đang chạy lát cắt "
                    + "của tài khoản khác, không cắt ngang nó.");
            }
            else
            {
                DongCuaSoXemVaBao(NhatKyCuaCuaSoXem());
            }
        }

        UpdateSelectedSessionStatus();
        return Task.CompletedTask;
    }

    /// <summary>Lệnh hub <c>stop-all</c> của tài khoản này có được CẮT lát cắt cầu nối đang chạy không?</summary>
    internal static bool LatCatDangChayThuocTaiKhoan(bool bridgeRunning, long? taiKhoanLatCat, long accountId)
        => bridgeRunning && taiKhoanLatCat == accountId;

    private void ChayNenChoLenhHub(Task luot, string email, string nhan)
        => _ = TheoDoiLuotLenhHubAsync(luot, email, nhan);

    private async Task TheoDoiLuotLenhHubAsync(Task luot, string email, string nhan)
    {
        try
        {
            await luot;
        }
        catch (OperationCanceledException)
        {
            // Người dùng bấm Dừng / thoát app — không phải lỗi.
        }
        catch (Exception ex)
        {
            try { _services.Log.Append(email, $"Lượt '{nhan}' do Hub ra lệnh LỖI: " + ex.ToString()); }
            catch { /* ghi log mà cũng hỏng thì thôi */ }
        }
    }

    /// <summary>"Truy cập TK" (nút trên dòng TK chưa xác nhận): chọn tài khoản rồi mở phiên trình duyệt.</summary>
    public void TruyCapTk(AccountRowViewModel row)
    {
        SelectedRow = row;

        var id = row.Id;
        var email = row.Email;

        if (DaTuChoiViLatCatDangChay(email))
        {
            return;
        }

        if (_services.Sessions.IsRunning(id))
        {
            const string msg = "Phiên đang mở — xác minh trên cửa sổ Brave của tài khoản này.";
            _services.Log.Append(email, msg);
            BusyStatus = msg;
            return;
        }

        _services.Log.Append(email, "Truy cập TK: mở trang bán hàng để xác minh tay...");
        _dsTkNguoiDungDungTay.Remove(id);
        _services.Sessions.Start(id);
        UpdateSelectedSessionStatus();
    }

    /// <summary>"Dừng đã chọn" — dừng phiên của mọi tài khoản đang tick.</summary>
    [RelayCommand]
    private void StopSelected()
    {
        var ids = Accounts.Where(r => r.IsSelected).Select(r => r.Id).ToList();
        _dsTkNguoiDungDungTay.UnionWith(ids);
        foreach (var id in ids)
        {
            _services.Sessions.Stop(id);
        }

        if (NenDongCuaSoXem(_pocAccountId, ids))
        {
            DongCuaSoXemVaBao(NhatKyCuaCuaSoXem());
        }

        UpdateSelectedSessionStatus();
    }

    /// <summary>"Dừng tất cả" — dừng mọi phiên check đơn đang chạy VÀ đóng cửa sổ lát cắt để lại.
    /// KHÔNG đụng cửa sổ list shop của Product Man hay làn Marketing.</summary>
    [RelayCommand]
    private async Task StopAllAsync()
    {
        _dsTkNguoiDungDungTay.UnionWith(_dsTkDaDung);
        DongCuaSoXemVaBao(NhatKyCuaCuaSoXem());
        await _services.Sessions.StopAllAsync();
        UpdateSelectedSessionStatus();
    }

    /// <summary>Câu báo đã đóng cửa sổ lát cắt — dùng chung cho nút "Đóng cửa sổ" và hai đường Dừng.</summary>
    internal const string CauDaDongCuaSoXem = "Đã đóng cửa sổ list shop.";

    /// <summary>"Đóng cửa sổ" — huỷ lượt đang chạy trên hồ sơ chính + đóng cửa sổ lát cắt để lại.</summary>
    [RelayCommand]
    private void DongCuaSoXem()
    {
        DongCuaSoXemVaBao(NhatKyCuaCuaSoXem());
    }

    private string NhatKyCuaCuaSoXem() => NhatKyCuaTaiKhoan(_pocAccountId ?? _editingId);

    private string NhatKyCuaTaiKhoan(long? id)
        => (id is long i ? _services.Accounts.GetById(i)?.Email : null) ?? EditEmail;

    private void DongCuaSoXemVaBao(string logSource)
    {
        var coCuaSo = CuaSoXemDangMo || _bridgeRunning;
        TryKillPoc();
        if (!coCuaSo)
        {
            TraHoSoNeuKhongCoLatCat();
            return;
        }

        _services.Log.Append(logSource, CauDaDongCuaSoXem);
        BusyStatus = CauDaDongCuaSoXem;
        TraHoSoNeuKhongCoLatCat();
    }

    /// <summary>Không trả hồ sơ khi lát cắt còn bay (<see cref="_bridgeRunning"/>): <c>finally</c> của <see cref="ChayLatCatAsync"/> sẽ tự trả.</summary>
    private void TraHoSoNeuKhongCoLatCat()
    {
        if (_bridgeRunning) { return; }
        TraHoSo();
    }

    /// <summary>Dừng phiên của tài khoản đang chọn (và huỷ lát cắt bridge nếu đang chạy).</summary>
    [RelayCommand]
    private void Stop()
    {
        var wasBridge = _bridgeRunning;

        if (_editingId is long idDung)
        {
            _dsTkNguoiDungDungTay.Add(idDung);
        }

        TryKillPoc();
        TraHoSoNeuKhongCoLatCat();

        if (_editingId is long accountId)
        {
            _services.Sessions.Stop(accountId);
            UpdateSelectedSessionStatus();
        }

        if (wasBridge)
        {
            var email = (_editingId is long id ? _services.Accounts.GetById(id)?.Email : null) ?? EditEmail;
            _services.Log.Append(email, "Đã dừng chạy thử + đóng trình duyệt.");
        }
    }

    /// <summary>"Chạy" — mở phiên check đơn cho tài khoản đang xem.</summary>
    [RelayCommand]
    private void Run()
    {
        if (_editingId is not long accountId)
        {
            return;
        }

        var email = _services.Accounts.GetById(accountId)?.Email ?? EditEmail;

        if (DaTuChoiViLatCatDangChay(email))
        {
            return;
        }

        if (_services.Sessions.Get(accountId) is { IsShopLoopRunning: true })
        {
            _services.Log.Append(email, "Đang chạy rồi.");
            return;
        }

        TryKillPoc();
        TraHoSo();
        _services.Log.Append(email, "Chạy: mở phiên — đăng nhập rồi tự lặp qua các shop...");
        _dsTkNguoiDungDungTay.Remove(accountId);
        _services.Sessions.Start(accountId);
        UpdateSelectedSessionStatus();
    }

    /// <summary>"Chạy đã chọn" (HÀNG LOẠT) — mở phiên check đơn cho mọi tài khoản đang tick.</summary>
    [RelayCommand]
    private void RunSelected()
    {
        if (DaTuChoiViLatCatDangChay(BatchLogSource))
        {
            return;
        }

        var targets = Accounts
            .Where(r => r.IsSelected)
            .Select(r => (Id: r.Id, Email: r.Email))
            .ToList();

        if (targets.Count == 0)
        {
            _services.Log.Append(BatchLogSource, "Chưa tick tài khoản nào.");
            return;
        }

        if (NenDongCuaSoXem(_pocAccountId, targets.Select(t => t.Id).ToList()))
        {
            TryKillPoc();
            TraHoSo();
        }

        foreach (var target in targets)
        {
            if (_services.Sessions.Get(target.Id) is { IsShopLoopRunning: true })
            {
                _services.Log.Append(target.Email, "Đang chạy rồi.");
                continue;
            }

            _dsTkNguoiDungDungTay.Remove(target.Id);
            _services.Sessions.Start(target.Id);
        }

        UpdateSelectedSessionStatus();
        _services.Log.Append(BatchLogSource, $"Đã mở phiên chạy cho {targets.Count} tài khoản đã chọn.");
    }

    // ===================== Lát cắt "Chạy thử (bridge)" — extension ↔ C# =====================

    private System.Diagnostics.Process? _pocProcess;
    private OrdersBridgeSession? _bridgeSession;
    private System.Threading.CancellationTokenSource? _bridgeCts;
    private bool _bridgeRunning;
    private long? _pocAccountId;
    private string? _loginKhoaXem;
    private int _dangGiuKhoaXem;

    /// <summary>Còn cửa sổ trình duyệt của lát cắt đang mở hay không.</summary>
    public bool CuaSoXemDangMo
    {
        get
        {
            try { return _pocProcess is { HasExited: false }; }
            catch { return false; }
        }
    }

    private void BaoCoDoiCuaSoXem()
    {
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CuaSoXemDangMo));
        OnPropertyChanged(nameof(CoTheDongCuaSo));
    }

    internal sealed record KetLuanLatCat(string Nhat, string TrangThai)
    {
        public static KetLuanLatCat Chung(string cau) => new(cau, cau);
    }

    private static string ThuongHoaChuDau(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];

    /// <summary>"🧪 Chạy thử (đăng nhập + shop)" — lát cắt kiểm chứng trên hồ sơ chính.</summary>
    [RelayCommand]
    private Task ChayThuBridge() => ChayLatCatAsync(
        tenViec: "Chạy thử (bridge)",
        cauBatDau: "Chạy thử (đăng nhập + shop): đăng nhập subaccount bằng trình duyệt điều khiển → chờ bạn nhập mã → đóng → mở lại sạch + extension → đọc shop.",
        trangThaiBatDau: "Đang chạy thử (đăng nhập + shop)...",
        than: async (phien, login, ct) =>
        {
            var result = await phien.RunLoginThenSliceAsync(login, ct);
            if (result.Captcha)
            {
                return KetLuanLatCat.Chung(
                    "Chạy thử (bridge): PHÁT HIỆN captcha/verify — kiến trúc CHƯA né được, cần soi lại.");
            }
            if (result.Error is not null)
            {
                return new KetLuanLatCat(
                    "Chạy thử (bridge) chưa xong: " + result.Error,
                    "Chạy thử (bridge): " + result.Error);
            }
            return KetLuanLatCat.Chung(
                $"Chạy thử (bridge) OK: {result.Shops.Count} shop; shop đầu id={result.FirstShopId}; " +
                $"Chờ Lấy Hàng={result.ToShipCount?.ToString() ?? "?"}; đọc {result.OrdersCount} đơn" +
                (result.SlipsSaved > 0 ? $"; lưu {result.SlipsSaved} phiếu" : string.Empty) +
                " — KHÔNG captcha.");
        },
        choPhepVaoThang: true);

    /// <summary>Khung chạy một lát cắt cầu nối trên hồ sơ chính (dùng cho "Chạy thử (bridge)" và kiểm chứng).</summary>
    internal async Task ChayLatCatAsync(
        string tenViec,
        string cauBatDau,
        string trangThaiBatDau,
        Func<OrdersBridgeSession, OrdersLoginParams, System.Threading.CancellationToken, Task<KetLuanLatCat>> than,
        bool doVaoLuoiShops = false,
        bool dongCuaSoKhiXong = false,
        long? accountIdChiDinh = null,
        bool luotChayMoi = false,
        bool choPhepVaoThang = false,
        Action<KetCucLatCat>? baoKetCuc = null)
    {
        if ((accountIdChiDinh ?? _editingId) is not long accountId)
        {
            BaoKetCucLatCat(baoKetCuc, new KetCucLatCat(KieuKetCucLatCat.KhongCoTaiKhoan, "chưa chọn tài khoản"));
            return;
        }

        var acc = _services.Accounts.GetById(accountId);
        var email = acc?.Email ?? EditEmail;

        if (!choPhepVaoThang
            && VaoThangBanHang.CauChanTinhNang(acc?.KieuDangNhap ?? KieuDangNhap.Subaccount, tenViec) is { } cauChan)
        {
            _services.Log.Append(email, cauChan);
            BusyStatus = cauChan;
            BaoKetCucLatCat(baoKetCuc, new KetCucLatCat(KieuKetCucLatCat.BiChanTinhNang, cauChan));
            return;
        }

        if (_bridgeRunning)
        {
            _services.Log.Append(email,
                $"Đang {ThuongHoaChuDau(tenViec)} rồi — đợi xong hoặc bấm 'Đóng cửa sổ'.");
            BaoKetCucLatCat(baoKetCuc, new KetCucLatCat(KieuKetCucLatCat.DangBan, TenLatCatDangChay));
            return;
        }

        _bridgeRunning = true;
        _daYeuCauDongLatCat = false;
        TenLatCatDangChay = tenViec;
        TaiKhoanLatCatDangChay = accountId;
        _services.LatCatDoi?.Invoke();
        BaoCoDoiCuaSoXem();

        var daMuonDuocHoSo = false;
        var ketCuc = new KetCucLatCat(KieuKetCucLatCat.Loi, "lát cắt kết thúc mà không rõ lý do");
        try
        {
            _bridgeCts = new System.Threading.CancellationTokenSource();

            if (!await MuonHoSoAsync(email, tenViec, dongCuaSoKhiXong, _bridgeCts.Token))
            {
                ketCuc = new KetCucLatCat(KieuKetCucLatCat.KhongMuonDuocHoSo, BusyStatus);
                return;
            }
            daMuonDuocHoSo = true;

            DongCuaSoCuLai();
            _pocAccountId = accountId;

            OrdersBridgeSession? session = null;
            void DocXongPicker(IReadOnlyList<ShopListItem> shops)
                => DoDanhSachShopVaoLuoi(accountId, shops, luotChayMoi, session?.DanhSachShopDayDu ?? true);

            session = TaoPhienCauNoi(accountId, acc?.PickupAddress, email,
                doVaoLuoiShops ? DocXongPicker : null);
            _bridgeSession = session;

            _services.Log.Append(email, cauBatDau);
            BusyStatus = trangThaiBatDau;

            var login = acc is null
                ? new OrdersLoginParams(EditEmail, string.Empty, null, null)
                : VaoThangBanHang.DungLoginChoVong(acc, _services.Results);

            KetLuanLatCat ketLuan;
            try
            {
                ketLuan = await than(session, login, _bridgeCts.Token);
            }
            finally
            {
                _pocProcess = session.Process;
                _pocAccountId = accountId;
                TheoDoiCuaSoXemThoat(_pocProcess);
                BaoCoDoiCuaSoXem();
            }

            _services.Log.Append(email, ketLuan.Nhat);
            BusyStatus = ketLuan.TrangThai;
            ketCuc = new KetCucLatCat(KieuKetCucLatCat.HoanTat, ketLuan.Nhat);
        }
        catch (System.OperationCanceledException)
        {
            _services.Log.Append(email, $"Đã hủy {ThuongHoaChuDau(tenViec)}.");
            BusyStatus = $"Đã hủy {ThuongHoaChuDau(tenViec)}.";
            ketCuc = new KetCucLatCat(KieuKetCucLatCat.BiHuy, null);
        }
        catch (System.Exception ex)
        {
            _services.Log.Append(email, $"Lỗi {ThuongHoaChuDau(tenViec)}: " + ex.Message);
            BusyStatus = $"Lỗi {ThuongHoaChuDau(tenViec)}: " + ex.Message;
            ketCuc = new KetCucLatCat(KieuKetCucLatCat.Loi, ex.Message);
        }
        finally
        {
            if (dongCuaSoKhiXong && daMuonDuocHoSo)
            {
                DongCuaSoCuLai();
            }

            try { _bridgeSession?.Dispose(); } catch { /* bỏ qua */ }
            _bridgeSession = null;
            try { _bridgeCts?.Dispose(); } catch { /* bỏ qua */ }
            _bridgeCts = null;

            _bridgeRunning = false;
            TenLatCatDangChay = null;
            TaiKhoanLatCatDangChay = null;
            _services.LatCatDoi?.Invoke();
            BaoCoDoiCuaSoXem();

            if (!CuaSoXemDangMo || _daYeuCauDongLatCat)
            {
                TraHoSo();
            }

            BaoKetCucLatCat(baoKetCuc, ketCuc);
        }
    }

    internal enum KieuKetCucLatCat
    {
        KhongCoTaiKhoan,
        BiChanTinhNang,
        DangBan,
        KhongMuonDuocHoSo,
        HoanTat,
        BiHuy,
        Loi,
    }

    internal sealed record KetCucLatCat(KieuKetCucLatCat Kieu, string? ThongDiep);

    private static void BaoKetCucLatCat(Action<KetCucLatCat>? baoKetCuc, KetCucLatCat ketCuc)
    {
        if (baoKetCuc is null) { return; }
        try { baoKetCuc(ketCuc); }
        catch { /* callback của người gọi hỏng không được làm hỏng khung */ }
    }

    internal void DoDanhSachShopVaoLuoi(
        long accountId, IReadOnlyList<ShopListItem> shops, bool luotChayMoi = false, bool danhSachDayDu = true)
    {
        var emailNhatKy = _services.Accounts.GetById(accountId)?.Email;
        _services.GhiDanhSachShopDocDuoc(accountId, shops, luotChayMoi,
            string.IsNullOrWhiteSpace(emailNhatKy) ? null : m => _services.Log.Append(emailNhatKy, m),
            danhSachDayDu: danhSachDayDu);
    }

    private async Task<bool> XinKhoaXemAsync(string login, System.Threading.CancellationToken ct)
    {
        var acquire = _services.AcquireAccountLease;
        if (acquire is null)
        {
            if (_dangGiuKhoaXem == 1) { await NhaKhoaXemAsync(); }
            return true;
        }

        OrdersLeaseResult kq;
        try
        {
            kq = await acquire(login, ct);
        }
        catch (System.Exception)
        {
            if (!DangGiuKhoaCuaLogin(login))
            {
                await NhaBuKhoaMoiAsync(login);
            }
            throw;
        }

        if (!kq.Ok)
        {
            var msg = AccountSession.CauBiTuChoiKhoa(kq.HolderMachine);
            _services.Log.Append(login, msg);
            BusyStatus = msg;
            return false;
        }

        var dangGiu = System.Threading.Volatile.Read(ref _dangGiuKhoaXem) == 1;
        var loginCu = _loginKhoaXem;
        if (dangGiu && loginCu is not null && !CungLoginKhoa(loginCu, login))
        {
            _loginKhoaXem = login;
            var lan = NhaKhoaCuThuongAsync(_luotNhaKhoaCuoi, loginCu);
            _luotNhaKhoaCuoi = lan;
            await lan;
        }
        else
        {
            _loginKhoaXem = login;
            System.Threading.Interlocked.Exchange(ref _dangGiuKhoaXem, 1);
        }
        return true;
    }

    private static bool CungLoginKhoa(string? a, string? b)
        => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
           && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private bool DangGiuKhoaCuaLogin(string login)
        => System.Threading.Volatile.Read(ref _dangGiuKhoaXem) == 1 && CungLoginKhoa(_loginKhoaXem, login);

    private async Task NhaBuKhoaMoiAsync(string login)
    {
        var lan = NhaKhoaCuThuongAsync(_luotNhaKhoaCuoi, login);
        _luotNhaKhoaCuoi = lan;
        await lan;
    }

    private async Task NhaKhoaCuThuongAsync(Task truoc, string login)
    {
        try { await truoc; } catch { /* lượt nhả trước hỏng thì thôi */ }
        var release = _services.ReleaseAccountLease;
        if (release is null) { return; }
        try { await release(login); }
        catch (System.Exception ex) { _services.Log.Append(login, "Nhả khóa tài khoản lỗi: " + ex.ToString()); }
    }

    private async Task NhaKhoaXemAsync()
    {
        if (System.Threading.Interlocked.Exchange(ref _dangGiuKhoaXem, 0) != 1)
        {
            return;
        }

        var login = _loginKhoaXem;
        _loginKhoaXem = null;
        var release = _services.ReleaseAccountLease;
        if (release is null || login is null)
        {
            return;
        }

        try { await release(login); }
        catch (System.Exception ex) { _services.Log.Append(login, "Nhả khóa tài khoản lỗi: " + ex.ToString()); }
    }

    private OrdersBridgeSession TaoPhienCauNoi(long accountId, string? province, string email,
        Action<IReadOnlyList<ShopListItem>>? onShopListRead = null)
    {
        var baseDir = System.IO.Path.GetDirectoryName(_services.Database.Path) ?? ".";
        var userDataDir = BrowserProfilePaths.ForAccount(baseDir, accountId, BrowserLocator.LoaiHoSo);
        var invoiceDir = _services.Settings.GetInvoiceFolder();
        var phien = new OrdersBridgeSession(userDataDir,
            m => _services.Log.Append(email, m), invoiceDir, province, onShopListRead: onShopListRead,
            layCauHinhHub: () => _services.LayCauHinhHubChoExtension?.Invoke(),
            onProductCountRead: (shopLogin, tongSp, gioiHanSp) =>
                _services.GhiSoSpShopDocDuoc(accountId, shopLogin, tongSp, gioiHanSp,
                    m => _services.Log.Append(email, m)));
        PhienCauNoiDuocDungChoTest?.Invoke(phien);
        return phien;
    }

    internal Action<OrdersBridgeSession>? PhienCauNoiDuocDungChoTest { get; set; }

    private void TryKillPoc()
    {
        if (_bridgeRunning) { _daYeuCauDongLatCat = true; }
        try { _bridgeCts?.Cancel(); } catch { /* bỏ qua */ }
        DongCuaSoCuLai();
    }

    private bool _daYeuCauDongLatCat;

    private void DongCuaSoCuLai()
    {
        var bridgeProc = _bridgeSession?.Process;
        try { if (bridgeProc is { HasExited: false }) bridgeProc.Kill(entireProcessTree: true); }
        catch { /* bỏ qua */ }

        try { if (_pocProcess is { HasExited: false }) _pocProcess.Kill(entireProcessTree: true); }
        catch { /* bỏ qua */ }
        _pocProcess = null;
        _pocAccountId = null;
        BaoCoDoiCuaSoXem();
    }

    private void TheoDoiCuaSoXemThoat(System.Diagnostics.Process? p)
    {
        if (p is null) { return; }
        try
        {
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => RunOnUi(() =>
            {
                if (!ReferenceEquals(_pocProcess, p)) { return; }
                var chuCuaSo = _pocAccountId ?? _editingId;
                _pocProcess = null;
                _pocAccountId = null;
                BaoCoDoiCuaSoXem();
                if (_bridgeRunning)
                {
                    _services.Log.Append(NhatKyCuaTaiKhoan(chuCuaSo),
                        $"Cửa sổ cũ đã đóng giữa lúc đang chạy lượt '{TenLatCatDangChay}' — check đơn sẽ được chạy lại khi lượt đó xong, không phải bây giờ.");
                    return;
                }
                TraHoSo();
            });
        }
        catch { /* tiến trình có thể đã chết */ }
    }

    // ===================== Trạng thái phiên đổ về form + cookie bắt được =====================

    public static bool IsSessionReadyForActions(SessionState state, bool readyForActions)
        => state == SessionState.Running && readyForActions;

    private void OnSessionsChanged() => RunOnUi(() =>
    {
        SyncAllRows();
        UpdateSelectedSessionStatus();
    });

    private void SyncAllRows()
    {
        foreach (var row in Accounts)
        {
            row.SyncFromSession(_services.Sessions.Get(row.Id));
        }
    }

    private void UpdateSelectedSessionStatus()
    {
        var id = _editingId ?? SelectedRow?.Id;
        var session = id is long sid ? _services.Sessions.Get(sid) : null;

        BusyStatus = session?.StatusText;
        OrderStatus = FormatOrderStatus(session?.ToShipCount);
        if (_kieuDaLuuDangMo == KieuDangNhap.VaoThang) { NapShopDaLuu(); }

        OnPropertyChanged(nameof(CanStopSeller));
        OnPropertyChanged(nameof(CanRun));
        BaoCoDoiCuaSoXem();
    }

    private static string? FormatOrderStatus(int? count)
    {
        if (count is not int n)
        {
            return null;
        }

        return n > 0
            ? $"Chờ Lấy Hàng: {n} đơn — vẫn theo dõi mỗi 30'."
            : "Chờ Lấy Hàng: 0 — kiểm lại sau 30'.";
    }

    public enum SaveCookieResult
    {
        NoCookie,
        AccountMissing,
        Saved
    }

    public SaveCookieResult SaveCapturedCookie(long targetId, string cookieJson)
    {
        if (CookieJson.Deserialize(cookieJson).Count == 0)
        {
            return SaveCookieResult.NoCookie;
        }

        var acc = _services.Accounts.GetById(targetId);
        if (acc is null)
        {
            return SaveCookieResult.AccountMissing;
        }

        acc.Cookie = cookieJson;
        _services.Accounts.Update(acc);

        _all = _services.Accounts.GetAll();

        if (_editingId == targetId)
        {
            EditCookie = cookieJson;
            UpdatedAtText = FormatDate(acc.UpdatedAt);
            RefreshList(targetId);
        }
        else
        {
            RefreshList(_editingId ?? SelectedRow?.Id);
        }

        return SaveCookieResult.Saved;
    }
}
