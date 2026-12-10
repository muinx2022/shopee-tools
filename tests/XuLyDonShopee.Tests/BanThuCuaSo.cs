using System.Collections.Concurrent;
using System.Reflection;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Giàn giáo CHUNG cho <see cref="HoanChayLaiVoiCuaSoTests"/> (Y1) và <see cref="ChuyenKhoaXemTests"/> (Y2): VM thật trên SQLite tạm, phiên check đơn GIẢ (không Brave), cửa sổ
/// "để lại" là một tiến trình <c>ping</c> rẻ tiền, đồng hồ hoãn đóng băng, lượt hoãn chờ ở một CỔNG do test mở, lệnh chạy lại check đơn chỉ GHI id.
/// <para>Không Brave, không cổng 47821, không pipe, không Hub, không %APPDATA%: mọi hook xuyên máy là hàm giả.</para>
/// </summary>
internal sealed class BanThuCuaSo : IDisposable
{
    internal sealed class PhienGia(long id) : IAccountSession
    {
        private SessionState _state = SessionState.Stopped;
        public long AccountId { get; } = id;
        public string? StatusText => null;
        public int? ToShipCount => null;
        public bool ReadyForActions => false;
        public bool IsShopLoopRunning => false;
        public DateTime? ThoiDiemVongKe { get; set; }
        public string? LastError => null;
        public System.Diagnostics.Process? BraveProcess => null;
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }

        /// <summary>Thời gian phiên cần để dừng HẲN sau Stop (mô phỏng <c>finally</c> chậm). Zero = tức thì.</summary>
        public TimeSpan TreDung { get; set; } = TimeSpan.Zero;
        private DateTime _dungXongLuc = DateTime.MinValue;
        public event Action? Changed;

        public SessionState State
        {
            get
            {
                if (_state == SessionState.Stopping && DateTime.UtcNow >= _dungXongLuc) { _state = SessionState.Stopped; }
                return _state;
            }
        }

        public Task StartAsync() { StartCalls++; _state = SessionState.Running; Changed?.Invoke(); return Task.CompletedTask; }
        /// <summary>Cho phiên coi như đã dừng hẳn NGAY (mô phỏng <c>finally</c> chậm của phiên vừa xong).</summary>
        public void DungNgayBayGio() { _dungXongLuc = DateTime.MinValue; }

        public Task StopAsync() { StopCalls++; _state = SessionState.Stopping; _dungXongLuc = DateTime.UtcNow + TreDung; Changed?.Invoke(); return Task.CompletedTask; }
        public void MarkQueued() { if (_state == SessionState.Stopped) { _state = SessionState.Queued; Changed?.Invoke(); } }
        public Task<bool> ProcessOrdersAsync() => Task.FromResult(false);
        public Task<bool> CheckOrdersAsync() => Task.FromResult(false);
        public Task<bool> SyncOrdersAsync() => Task.FromResult(false);
        public Task<bool> RedownloadSlipAsync(string orderSn) => Task.FromResult(false);
    }

    /// <summary>Tiến trình rẻ tiền đóng vai cửa sổ Brave để lại. Tự kill khi Dispose.</summary>
    internal sealed class CuaSoGia : IDisposable
    {
        public System.Diagnostics.Process TienTrinh { get; }

        public CuaSoGia()
        {
            TienTrinh = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c ping -n 60 127.0.0.1",
                CreateNoWindow = true,
                UseShellExecute = false,
            })!;
        }

        public void Dispose()
        {
            try { if (!TienTrinh.HasExited) { TienTrinh.Kill(entireProcessTree: true); } } catch { }
            try { TienTrinh.Dispose(); } catch { }
        }
    }

    /// <summary>"UI thread" giả: MỘT luồng riêng chạy các việc xếp hàng theo thứ tự — đúng mô hình production (mọi nút bấm + khối của lượt hoãn đều nối đuôi trên một luồng).</summary>
    internal sealed class LuongUiGia : IDisposable
    {
        private readonly BlockingCollection<Action> _hang = new();
        private readonly Thread _luong;

        public LuongUiGia()
        {
            _luong = new Thread(() =>
            {
                foreach (var viec in _hang.GetConsumingEnumerable())
                {
                    try { viec(); } catch { /* một việc ném không được giết "UI" */ }
                }
            }) { IsBackground = true, Name = "ui-gia" };
            _luong.Start();
        }

        public bool CoQuyen() => Thread.CurrentThread == _luong;
        public void Dang(Action viec) => _hang.Add(viec);

        /// <summary>Xếp việc lên "UI" rồi CHỜ nó chạy xong (như người dùng bấm một nút).</summary>
        public void Chay(Action viec)
        {
            var xong = new ManualResetEventSlim();
            Exception? loi = null;
            _hang.Add(() => { try { viec(); } catch (Exception ex) { loi = ex; } finally { xong.Set(); } });
            if (!xong.Wait(TimeSpan.FromSeconds(20))) { throw new TimeoutException("UI giả không chạy việc trong 20s"); }
            if (loi is not null) { throw new InvalidOperationException("việc trên UI giả ném", loi); }
        }

        /// <summary>Đợi mọi việc đã xếp xong.</summary>
        public void Xa() => Chay(() => { });

        public void Dispose()
        {
            _hang.CompleteAdding();
            _luong.Join(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>"UI thread" của bàn thử: khối nguyên tử của lượt hoãn (<c>ChayTrenUiVaChoAsync</c>) xếp hàng vào ĐÂY — đúng production (mọi lượt hoãn nối đuôi trên MỘT luồng). Không có nó, hai lượt hoãn cùng tỉnh sẽ
    /// chạy ĐỒNG THỜI trên thread-pool và cùng sửa <c>HashSet</c> của UI (mất id — đã đỏ ngẫu nhiên 1/5 lần).</summary>
    public LuongUiGia Ui { get; } = new();

    public TempDatabase Temp { get; } = new();
    public AppServices Services { get; }
    public AccountsViewModel Vm { get; }
    public Dictionary<long, PhienGia> Kho { get; } = new();

    private readonly object _khoa = new();
    private readonly List<long> _daChayLai = new();
    private readonly List<CuaSoGia> _cuaSo = new();
    private readonly List<Task> _luotHoan = new();
    private TaskCompletionSource<bool> _coChayLai = NewTcs();

    /// <summary>CỔNG của mọi lượt hoãn: lượt "ngủ" ở đây tới khi test <c>MoCong()</c> (hoặc token huỷ).</summary>
    public TaskCompletionSource<bool> Cong { get; } = NewTcs();

    /// <summary>Báo lượt hoãn đã VÀO vòng nhường (cầu nối bận).</summary>
    public TaskCompletionSource<bool> VaoNhuong { get; } = NewTcs();

    private readonly SemaphoreSlim _nhip = new(0);
    public volatile bool CauNoiBan;

    /// <summary>Số lần <c>DangChayFlashHoacCauNoi</c> được hỏi — test dựng "bận đúng ở khối nguyên tử" đếm theo đây.</summary>
    public int SoLanHoiCauNoi;

    public Func<int, bool>? CauNoiTheoLanHoi { get; set; }

    private static TaskCompletionSource<bool> NewTcs() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public BanThuCuaSo()
    {
        // Factory phiên giả phải vào từ CTOR (AccountsViewModel đăng ký Sessions.Changed ngay trong ctor).
        Services = new AppServices(Temp.Path, id =>
        {
            if (!Kho.TryGetValue(id, out var p)) { Kho[id] = p = new PhienGia(id); }
            return p;
        });
        Vm = new AccountsViewModel(Services);
        Vm.DonTamLanXem = _ => { };   // KHÔNG xoá %TEMP%\od-ho-so-xem-* thật từ test
        Vm.UiCoQuyen = Ui.CoQuyen;
        Vm.UiXepHang = Ui.Dang;

        Vm.ChayLaiPhienCheckDon = id =>
        {
            lock (_khoa) { _daChayLai.Add(id); }
            _coChayLai.TrySetResult(true);
        };
        // Đồng hồ ĐÓNG BĂNG: mốc 22:00 luôn ở tương lai; không test nào phụ thuộc giờ thật.
        Vm.DongHoHoanChayLai = () => new DateTime(2026, 12, 1, 21, 10, 0);
        Vm.ChoTruocKhiChayLaiCheckDon = (_, ct) => Task.WhenAny(Cong.Task, Task.Delay(Timeout.Infinite, ct));
        Vm.ChoNhipNhuongFlash = async ct =>
        {
            VaoNhuong.TrySetResult(true);
            await _nhip.WaitAsync(ct);
        };
        Vm.DangChayFlashHoacCauNoi = () =>
        {
            var lan = Interlocked.Increment(ref SoLanHoiCauNoi);
            return CauNoiTheoLanHoi is { } f ? f(lan) : CauNoiBan;
        };
    }

    // ═════════════ tài khoản ═════════════

    public long ThemTaiKhoan(string email)
    {
        var id = Services.Accounts.Insert(new Account { Email = email, Password = "p" });
        Vm.Reload();
        return id;
    }

    public string Email(long id) => Services.Accounts.GetById(id)!.Email;

    public void Chon(long id) => Vm.SelectedRow = Vm.Accounts.First(a => a.Id == id);

    // ═════════════ cửa sổ để lại ═════════════

    /// <summary>
    /// Mở "cửa sổ để lại" của <paramref name="accountId"/> bằng ĐÚNG khung thật (<c>ChayLatCatAsync</c> + phiên giả để lại tiến trình): có theo dõi <c>Exited</c>, có <c>_pocAccountId</c>.
    /// </summary>
    /// <param name="giuSuKienThoat"><c>false</c> (mặc định) = TẮT sự kiện <c>Exited</c> của tiến trình sau khi mở. Production chạy handler đó qua <c>RunOnUi</c> (tuần tự trên UI thread); trong test không có UI nên nó chạy
    /// thẳng trên thread-pool NGAY khi tiến trình chết — có thể lọt vào khe giữa <c>Kill()</c> và <c>_pocProcess = null</c> của <c>DongCuaSoCuLai</c> rồi chạy <c>TraHoSo</c> ĐỒNG THỜI với nút bấm,
    /// hai luồng cùng sửa <c>HashSet</c> (đã gây treo + đỏ ngẫu nhiên). Chỉ hai test cố ý kiểm sự kiện thoát mới bật <c>true</c>.</param>
    public async Task<CuaSoGia> MoCuaSoAsync(long accountId, bool giuSuKienThoat = false)
    {
        var cs = new CuaSoGia();
        lock (_khoa) { _cuaSo.Add(cs); }
        await Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (phien, _, _) =>
        {
            phien.Process = cs.TienTrinh;
            return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
        }, accountIdChiDinh: accountId);
        Assert.True(Vm.CuaSoXemDangMo, "cửa sổ giả phải còn sống — test sẽ rỗng nếu không");
        if (!giuSuKienThoat) { TatSuKienThoat(); }
        return cs;
    }

    /// <summary>Tắt sự kiện <c>Exited</c> của cửa sổ đang để lại (xem <see cref="MoCuaSoAsync"/>).</summary>
    public void TatSuKienThoat()
    {
        var f = typeof(AccountsViewModel).GetField("_pocProcess", BindingFlags.Instance | BindingFlags.NonPublic)!;
        if (f.GetValue(Vm) is System.Diagnostics.Process p)
        {
            try { p.EnableRaisingEvents = false; } catch { /* đã chết */ }
        }
    }

    /// <summary>Người dùng bấm "Đóng cửa sổ" — sau khi tắt <c>Exited</c> để chỉ MỘT đường (nút) chạy <c>TraHoSo</c>.</summary>
    public void DongCuaSo()
    {
        TatSuKienThoat();
        Vm.DongCuaSoXemCommand.Execute(null);
    }

    /// <summary>Dựng cửa sổ để lại KHÔNG qua khung và KHÔNG theo dõi <c>Exited</c> (cho test đua: không để sự kiện thoát của tiến trình chen vào ngoài luồng "UI").</summary>
    public CuaSoGia DatCuaSoKhongTheoDoi(long accountId)
    {
        var cs = new CuaSoGia();
        lock (_khoa) { _cuaSo.Add(cs); }
        Dat("_pocProcess", cs.TienTrinh);
        Dat("_pocAccountId", (long?)accountId);
        Assert.True(Vm.CuaSoXemDangMo);
        return cs;
    }

    private void Dat(string truong, object? giaTri)
    {
        var f = typeof(AccountsViewModel).GetField(truong, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(f);
        f!.SetValue(Vm, giaTri);
    }

    public HashSet<long> DsDaDung => Lay<HashSet<long>>("_dsTkDaDung");
    public HashSet<long> DsNguoiDungDungTay => Lay<HashSet<long>>("_dsTkNguoiDungDungTay");

    private T Lay<T>(string truong)
    {
        var f = typeof(AccountsViewModel).GetField(truong, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(f);
        return (T)f!.GetValue(Vm)!;
    }

    // ═════════════ lượt hoãn ═════════════

    /// <summary>Lên lịch một lượt hoãn cho <paramref name="id"/> tới <paramref name="moc"/> — đúng chuỗi "gói Flash xong sớm rồi TRẢ hồ sơ" (<c>TraHoSoChoTest</c>).</summary>
    public Task HenGio(long id, DateTime? moc = null)
    {
        Vm.DatMocChayLaiSauFlashChoTest(moc ?? new DateTime(2026, 12, 1, 22, 0, 0));
        Vm.TraHoSoChoTest(id);
        var luot = Vm.LuotHoanGanNhat ?? throw new InvalidOperationException("không có lượt hoãn nào được xếp");
        lock (_khoa) { _luotHoan.Add(luot); }
        return luot;
    }

    /// <summary>Mở cổng: mọi lượt hoãn đang ngủ được đi tiếp.</summary>
    public void MoCong() => Cong.TrySetResult(true);

    /// <summary>Cho vòng nhường qua MỘT nhịp.</summary>
    public void QuaMotNhip() => _nhip.Release();

    public async Task ChoMoiLuotHoanAsync()
    {
        Task[] ds;
        lock (_khoa) { ds = _luotHoan.ToArray(); }
        await Task.WhenAll(ds).WaitAsync(TimeSpan.FromSeconds(20));
    }

    public async Task ChoVaoNhuongAsync() => await VaoNhuong.Task.WaitAsync(TimeSpan.FromSeconds(20));

    // ═════════════ ghi nhận ═════════════

    public long[] DaChayLai { get { lock (_khoa) { return _daChayLai.ToArray(); } } }

    /// <summary>Chờ lệnh chạy lại KẾ TIẾP (không ngủ theo đồng hồ).</summary>
    public async Task ChoCoChayLaiAsync() => await _coChayLai.Task.WaitAsync(TimeSpan.FromSeconds(20));

    /// <summary>Một cửa sổ giả mới, được dọn khi Dispose (cho thân lệnh giả muốn để lại cửa sổ).</summary>
    public CuaSoGia TaoCuaSo()
    {
        var cs = new CuaSoGia();
        lock (_khoa) { _cuaSo.Add(cs); }
        return cs;
    }

    public void XoaGhiNhan()
    {
        lock (_khoa) { _daChayLai.Clear(); _luotHoan.Clear(); }
        _coChayLai = NewTcs();
    }

    public int SoDongLog(long id, string chuaChu)
        => Services.Log.Snapshot(Email(id)).Count(e => e.Message.Contains(chuaChu));

    public void Dispose()
    {
        // Đóng cửa sổ khi DB còn sống: tiến trình chết SAU khi DB đã xoá thì Exited chạy TraHoSo trên DB không còn ⇒ ném trên thread pool ⇒ sập testhost.
        try { Vm.HuyLuotHoanChayLaiCheckDon("dọn test"); } catch { }
        try { DongCuaSo(); } catch { }
        try { Vm.DongCuaSoXemCommand.Execute(null); } catch { }   // cửa sổ XEM (hồ sơ riêng) nếu test để lại
        lock (_khoa) { foreach (var c in _cuaSo) { c.Dispose(); } }
        Ui.Dispose();
        Temp.Dispose();
    }
}
