using System.Diagnostics;
using System.Reflection;
using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Tests;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>Cửa sổ giả: tiến trình <c>ping</c> rẻ (KHÔNG Brave).</summary>
internal sealed class CuaSoGia : IDisposable
{
    public Process TienTrinh { get; }

    public CuaSoGia()
    {
        TienTrinh = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c ping -n 60 127.0.0.1",
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
    }

    public bool Song { get { try { return !TienTrinh.HasExited; } catch { return false; } } }

    public void Dispose()
    {
        try { if (!TienTrinh.HasExited) { TienTrinh.Kill(entireProcessTree: true); } } catch { }
        try { TienTrinh.Dispose(); } catch { }
    }
}

/// <summary>Bản giả <see cref="IXemLaneServices"/> trên SQLite tạm + ghi lại mọi callback.</summary>
internal sealed class DichVuGia : IXemLaneServices
{
    public Database Db { get; }
    public AccountRepository Accounts { get; }
    public ResultsRepository Results { get; }
    public string BaseDir { get; set; }
    public string InvoiceDir => Path.Combine(BaseDir, "invoices");
    public long? MacDinh { get; set; }
    public HubExtensionConfig? CauHinhHub { get; set; }
    /// <summary>Thư mục nhật ký bền; null (mặc định) = host KHÔNG ghi file. Test nhật ký đặt thư mục dưới thư mục tạm của DB.</summary>
    public string? ThuMucNhatKy { get; set; }
    /// <summary>Thư mục trạng thái bền của tự xoá SP; null (mặc định) = không ghi file. Test persist đặt = BaseDir (thư mục tạm của DB).</summary>
    public string? ThuMucTrangThai { get; set; }

    public List<(long AccountId, IReadOnlyList<ShopListItem> Shops)> DocShop { get; } = new();
    public List<(long AccountId, string ShopLogin, int? Tong, int? GioiHan)> DemSp { get; } = new();
    public List<(long AccountId, string ShopLogin, string SpShopId, string? Ten)> DaXacMinh { get; } = new();
    public int SoLanHoiHub;

    public string OwnedBaseDir { get; }

    public DichVuGia(TempDatabase temp)
    {
        Db = temp.Open();
        Accounts = new AccountRepository(Db);
        Results = new ResultsRepository(Db);
        OwnedBaseDir = Path.Combine(Path.GetTempPath(), $"xemrig_{Guid.NewGuid():N}");
        Directory.CreateDirectory(OwnedBaseDir);
        BaseDir = OwnedBaseDir;
    }

    public Account? GetAccount(long id) => Accounts.GetById(id);
    public IReadOnlyList<Account> GetAccounts() => Accounts.GetAll();
    public long? DefaultAccountId => MacDinh;

    public void OnShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true)
    {
        DocShop.Add((accountId, shops));
        var kieu = Accounts.GetById(accountId)?.KieuDangNhap ?? KieuDangNhap.Subaccount;
        Results.UpsertShopsTheoKieu(accountId, shops, kieu, xoaShopKhongCon: danhSachDayDu);
    }

    public void OnProductCount(long accountId, string shopLogin, int? tongSp, int? gioiHanSp, Action<string>? log)
        => DemSp.Add((accountId, shopLogin, tongSp, gioiHanSp));

    public List<bool> KhopTheoTen { get; } = new();

    public string? OnShopVerified(long accountId, string shopLogin, string spShopId, string? tenShop, bool khopTheoTenThoi = false)
    {
        DaXacMinh.Add((accountId, shopLogin, spShopId, tenShop));
        KhopTheoTen.Add(khopTheoTenThoi);
        Results.GhiSpShopId(accountId, shopLogin, spShopId, tenShop, khopTheoTenThoi, out var lyDo);
        return lyDo;
    }

    public HashSet<long> DangChayMarketing { get; } = new();

    public HubExtensionConfig? LayCauHinhHub() { SoLanHoiHub++; return CauHinhHub; }

    public bool TaiKhoanDangChayMarketing(long accountId) => DangChayMarketing.Contains(accountId);

    public UploadCatalog? CauHinhUploadSp { get; set; }

    public UploadCatalog? LayCauHinhUploadSp() => CauHinhUploadSp;

    public Func<AutoUploadPlan, IAutoUploadRunner?>? TaoBoXuat { get; set; }

    public IAutoUploadRunner? TaoBoXuatAutoUpload(AutoUploadPlan plan) => TaoBoXuat?.Invoke(plan);

    public Shopee.Core.Proxy.SharedProxyConfig? CauHinhProxyGanVideo { get; set; }
    public Exception? LayCauHinhProxyGanVideoLoi { get; set; }

    public Shopee.Core.Proxy.SharedProxyConfig? LayCauHinhProxyGanVideo()
        => LayCauHinhProxyGanVideoLoi is { } ex ? throw ex : CauHinhProxyGanVideo;
}

/// <summary>Giàn giáo: host thật trên dịch vụ giả; chỗ nối test (thân việc, dọn tạm, đưa lên trước) đã rót bản giả.</summary>
internal sealed class XemRig : IDisposable
{
    public TempDatabase Temp { get; } = new();
    public DichVuGia Svc { get; }
    public XemLaneHost Host { get; }
    public List<CuaSoGia> CuaSo { get; } = new();
    public List<string> Nhat { get; } = new();
    public List<string> TrangThaiDaBao { get; } = new();
    public int SoLanDonTam;

    /// <summary>Số lần Dừng/Đóng gọi <see cref="OrdersBridgeSession.DongTrinhDuyetSach"/> khi còn phiên (seam, không PowerShell).</summary>
    public int SoLanDongTrinhDuyetSach;

    /// <summary>Hồ sơ truyền vào lần gọi DongTrinhDuyetSach (đường <c>--user-data-dir</c> của phiên).</summary>
    public List<string> HoSoDongTrinh { get; } = new();

    /// <summary>Hồ sơ truyền vào <see cref="OrdersBridgeSession.GiaiPhongHoSoXem"/> khi phiên đã thả.</summary>
    public List<string> HoSoGiaiPhong { get; } = new();

    /// <summary>Token của thân đang chạy — seam đóng cửa sổ ghi lại đã huỷ chưa (huỷ phải xảy ra TRƯỚC khi dọn hồ sơ).</summary>
    public CancellationToken TokenLucMo;

    /// <summary>Lần DongTrinhDuyet gần nhất: token thân đã huỷ chưa. null = thân không gán <see cref="TokenLucMo"/>.</summary>
    public bool? TokenDaHuyLucDongTrinh;

    public XemRig()
    {
        Svc = new DichVuGia(Temp);
        Host = new XemLaneHost(Svc);
        Host.DonTamLanXem = _ => { Interlocked.Increment(ref SoLanDonTam); };   // KHÔNG xoá %TEMP%\od-ho-so-xem-* thật từ test
        Host.NghiGiuaShopTienTrinhChoTest = _ => Task.CompletedTask;
        Host.ChoNguoiTienTrinhChoTest = (_, _) => Task.CompletedTask;
        // Không gọi FreeProfile thật (PowerShell): đếm lần giải phóng hồ sơ xem. Vẫn giết handle giả nếu còn sống.
        Host.DongTrinhDuyetCuaPhien = phien =>
        {
            SoLanDongTrinhDuyetSach++;
            TokenDaHuyLucDongTrinh = TokenLucMo.CanBeCanceled ? TokenLucMo.IsCancellationRequested : null;
            HoSoDongTrinh.Add(DuongHoSoPhien(phien));
            try { if (phien.Process is { HasExited: false } p) p.Kill(entireProcessTree: true); } catch { /* bỏ qua */ }
        };
        Host.GiaiPhongHoSoXemCuaHost = dir => HoSoGiaiPhong.Add(dir);
        Host.NhatKyMoi += d => { lock (Nhat) { Nhat.Add(d); } };
        Host.TrangThaiDoi += d => { lock (TrangThaiDaBao) { TrangThaiDaBao.Add(d); } };
    }

    /// <summary>Đường hồ sơ của phiên (cùng field production dùng khi giải phóng).</summary>
    public static string DuongHoSoPhien(OrdersBridgeSession phien)
        => (string)typeof(OrdersBridgeSession).GetField("_userDataDir", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!;

    public long ThemTaiKhoan(string email, KieuDangNhap kieu = KieuDangNhap.Subaccount)
        => Svc.Accounts.Insert(new Account { Email = email, Password = "p", KieuDangNhap = kieu });

    /// <summary>Chọn tài khoản mặc định (như ô chọn của check đơn).</summary>
    public void Chon(long id) => Svc.MacDinh = id;

    public CuaSoGia TaoCuaSo() { var c = new CuaSoGia(); CuaSo.Add(c); return c; }

    public string NhatCua(string email) { lock (Nhat) { return string.Join("\n", Nhat.Where(d => d.StartsWith($"[{email}]"))); } }

    public bool NhatCoChua(string email, string doan) => NhatCua(email).Contains(doan);

    /// <summary>Production chạy handler <c>Exited</c> qua UI thread; trong test nó chạy thẳng trên thread-pool nên chỉ test kiểm sự kiện thoát mới giữ lại.</summary>
    public void TatSuKienThoatXem()
    {
        var f = typeof(XemLaneHost).GetField("_xemCuaSo", BindingFlags.Instance | BindingFlags.NonPublic)!;
        if (f.GetValue(Host) is Process p) { try { p.EnableRaisingEvents = false; } catch { } }
    }

    /// <summary>Thân "Mở list shop" giả: để lại <paramref name="cs"/> làm cửa sổ (nếu có), đọc 1 shop qua đúng callback của phiên.</summary>
    public List<string> TaiKhoanDuocThan { get; } = new();
    public List<string> HoSoDuocThan { get; } = new();
    public List<LanCauNoi> LanDuocThan { get; } = new();

    public void RotThan(CuaSoGia? cs)
        => Host.ThanMoListShop = (phien, login, ct) =>
        {
            TaiKhoanDuocThan.Add(login.User);
            HoSoDuocThan.Add((string)typeof(OrdersBridgeSession).GetField("_userDataDir", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!);
            LanDuocThan.Add((LanCauNoi)typeof(OrdersBridgeSession).GetField("_lan", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!);
            if (cs is not null) { phien.Process = cs.TienTrinh; }
            var cb = typeof(OrdersBridgeSession).GetField("_onShopListRead", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(phien) as Action<IReadOnlyList<ShopListItem>>;
            cb?.Invoke([new ShopListItem("1", "Shop Một", "shop.mot")]);
            return Task.FromResult(new OrdersBridgeSliceResult([new ShopListItem("1", "Shop Một", "shop.mot")], null, null, false, null));
        };

    /// <summary>Mở list shop cho <paramref name="id"/> bằng khung thật, thân giả để lại một cửa sổ.</summary>
    public async Task<CuaSoGia> MoXemAsync(long id, bool giuSuKienThoat = false)
    {
        var cs = TaoCuaSo();
        RotThan(cs);
        await Host.MoListShopChoTaiKhoanAsync(id, null);
        Assert.True(Host.CuaSoHoSoXemDangMo, "cửa sổ xem giả phải còn sống — test sẽ rỗng nếu không");
        if (!giuSuKienThoat) { TatSuKienThoatXem(); }
        return cs;
    }

    /// <summary>Chờ tới khi <paramref name="dieuKien"/> đúng (tối đa 10 giây).</summary>
    public static async Task ChoAsync(Func<bool> dieuKien)
    {
        var han = DateTime.UtcNow.AddSeconds(10);
        while (!dieuKien())
        {
            if (DateTime.UtcNow > han) { throw new TimeoutException("điều kiện chưa đúng sau 10s"); }
            await Task.Delay(20);
        }
    }

    public void Dispose()
    {
        try { Host.Dispose(); } catch { }
        foreach (var c in CuaSo) { c.Dispose(); }
        Temp.Dispose();
        try { if (Directory.Exists(Svc.OwnedBaseDir)) Directory.Delete(Svc.OwnedBaseDir, recursive: true); } catch { }
    }
}
