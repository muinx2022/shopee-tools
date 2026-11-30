using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Vòng NỀN THẬT của <see cref="AccountSession"/></b> (nút "▶ Chạy") cho tài khoản vào thẳng, chạy trên
/// <see cref="BridgeTestRig"/> qua <see cref="AccountSession.DungPhienChoTest"/> — không Brave. Khoá phần nối dây mà test
/// mức hàm không với tới: dựng <see cref="OrdersLoginParams"/> MỖI VÒNG (shop_id đã lưu theo TÀI KHOẢN), DỪNG HẲN phiên khi
/// khác shop, và trạng thái khi vòng lỗi.
/// <para>DB đặt trong thư mục RIÊNG của test (không phải <c>%TEMP%</c> trần) để hồ sơ Brave giả
/// <c>profiles\&lt;id&gt;-brave</c> không đụng thư mục dùng chung với các test cũ.</para>
/// </summary>
public class VaoThangPhienNenTests
{
    private sealed class Ban : IAsyncDisposable
    {
        public string ThuMuc = null!;
        public AppServices Services = null!;
        public long Id;
        public BridgeTestRig Rig = null!;
        public VaoThangVongMotShopTests.GiaExtension Ext = null!;
        public AccountSession Phien = null!;
        public int SoLanPhong;

        public static async Task<Ban> DungAsync(string email, Action<ResultsRepository, long>? gieo = null)
        {
            var b = new Ban();
            b.ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_pn_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(b.ThuMuc);
            b.Services = new AppServices(Path.Combine(b.ThuMuc, "test.db"));
            b.Services.Accounts.Insert(new Account { Email = email, Password = "", KieuDangNhap = KieuDangNhap.VaoThang });
            b.Id = b.Services.Accounts.GetAll().Single().Id;
            gieo?.Invoke(b.Services.Results, b.Id);

            b.Rig = await BridgeTestRig.StartAsync();
            b.Ext = new VaoThangVongMotShopTests.GiaExtension(b.Rig);
            b.Phien = new AccountSession(b.Id, b.Services)
            {
                DungPhienChoTest = bridge => bridge.DungChoTest(b.Rig.Channel,
                    launcher: url => { b.SoLanPhong++; _ = b.Rig.GuiAsync(new { action = "ready" }); return null; },
                    nghi: ct => Task.CompletedTask),
            };
            return b;
        }

        public async Task ChoAsync(Func<bool> dieuKien, int giay = 20)
        {
            var han = DateTime.UtcNow.AddSeconds(giay);
            while (DateTime.UtcNow < han && !dieuKien()) { await Task.Delay(30); }
        }

        public async ValueTask DisposeAsync()
        {
            try { await Phien.StopAsync(); } catch { }
            await Ext.DisposeAsync();
            await Rig.DisposeAsync();
            try { Directory.Delete(ThuMuc, true); } catch { }
        }
    }

    [Fact]
    public async Task KhacShopDaLuu_PhienDungHan_TrangThaiLoiCoCauHuongDan_KhongLapLai()
    {
        // shop_id đã lưu (999) nằm dưới NHÃN CŨ "nhan.cu" — tên đăng nhập nay là "TK.A": tra theo nhãn sẽ rơi về "lần đầu"
        // và chấp nhận shop 1843718137. Test này đỏ nếu AccountSession không nạp ShopIdDaLuu theo TÀI KHOẢN mỗi vòng.
        await using var b = await Ban.DungAsync("TK.A", (results, id) =>
            results.UpsertShops(id, new[] { new ShopListItem("999", "Shop Đã Ghim", "nhan.cu") }, ghiShopId: true));

        await b.Phien.StartAsync();
        await b.ChoAsync(() => b.Phien.State == SessionState.Error);

        Assert.Equal(SessionState.Error, b.Phien.State);
        Assert.Contains("đã lưu shop id 999", b.Phien.StatusText);
        Assert.Contains("'Mở list shop'", b.Phien.StatusText);
        Assert.Contains("'Quên shop đã lưu'", b.Phien.StatusText);
        Assert.Equal(b.Phien.StatusText, b.Phien.LastError);

        // KHÔNG lặp: một lần phóng, một lần đọc shop, không mở shop nào — và chờ thêm một nhịp vẫn thế.
        await Task.Delay(500);
        Assert.Equal(1, b.SoLanPhong);
        Assert.Equal(1, b.Ext.Dem("readShopList"));
        Assert.Equal(0, b.Ext.Dem("openShopDetail"));
        // Không ghi gì: shop_id vẫn là shop đã ghim, không có shop mới.
        Assert.Equal("999", b.Services.Results.GetShopIdCuaTaiKhoan(b.Id));
        Assert.DoesNotContain(b.Services.Results.GetShops(b.Id), s => s.ShopLogin == "TK.A");
    }

    [Fact]
    public async Task LanDau_GhimShopDuyNhat_GhiNhatKyTenVaId_VongDauKhongBiChan()
    {
        await using var b = await Ban.DungAsync("tk.moi");

        await b.Phien.StartAsync();
        await b.ChoAsync(() => b.Services.Results.GetShopIdCuaTaiKhoan(b.Id) is not null && b.Ext.Dem("closeShopTab") >= 1);

        Assert.Equal("1843718137", b.Services.Results.GetShopIdCuaTaiKhoan(b.Id)); // lần đầu: ghim
        Assert.NotEqual(SessionState.Error, b.Phien.State);
        // Nhật ký nói rõ tên + id shop thật (lần đầu). Dùng NHẬT KÝ (bền) chứ không dùng StatusText: StatusText chỉ là câu thoáng qua — sau "Vòng xong…" nó bị
        // ghi đè, nên chờ nó chỉ đúng khi may mắn (chạy cả bộ thì đỏ lác đác).
        bool CoDongLanDau() => b.Services.Log.Snapshot("tk.moi")
            .Any(e => e.Message.Contains("Lần đầu vào thẳng banhang") && e.Message.Contains("shop_id 1843718137"));
        await b.ChoAsync(CoDongLanDau);
        Assert.True(CoDongLanDau(), "nhật ký thiếu dòng 'Lần đầu vào thẳng banhang … shop_id 1843718137'");
    }

    [Fact]
    public async Task VongVaoThangLoi_TrangThaiDoiThanhLoi_KhongConGhiDangCheckDon()
    {
        await using var b = await Ban.DungAsync("tk.loi");
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "openShopDetail") { return false; }
            await b.Rig.GuiAsync(new { action = "error", message = "không đọc được shop_info ở tab banhang (code=190000001)" });
            return true;
        };

        await b.Phien.StartAsync();
        await b.ChoAsync(() => (b.Phien.StatusText ?? "").Contains("code=190000001"));

        Assert.StartsWith("Vào thẳng banhang — shop ", b.Phien.StatusText);
        Assert.Contains("1843718137", b.Phien.StatusText); // có tên + id shop thật
        Assert.Contains("code=190000001", b.Phien.StatusText);
        Assert.DoesNotContain("đang check đơn", b.Phien.StatusText);
        Assert.NotEqual(SessionState.Error, b.Phien.State); // lỗi thường: vẫn nghỉ rồi thử lại (khác lỗi "khác shop")
    }

    [Fact]
    public void CauTrangThaiVongVaoThang_NoiTenShopVaDungMotY()
    {
        var cau = AccountSession.CauTrangThaiVongVaoThang("\"Shop A\" (shop_id 1)", "lý do X — bấm Chạy lại khi sẵn sàng.");
        Assert.Contains("Shop A", cau);
        Assert.Contains("lý do X", cau);
        // Một ý: câu lỗi đã tự mang lời khuyên của nó, KHÔNG được ghép thêm "thử lại sau N'" (hai ý chọi nhau).
        Assert.DoesNotContain("thử lại sau", cau);
    }

    [Fact]
    public async Task VongVaoThangCaptcha_TrangThaiDoiThanhCaptcha_CoTenShop()
    {
        await using var b = await Ban.DungAsync("tk.cap");
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "openShopDetail") { return false; }
            await b.Rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify" });
            return true;
        };

        await b.Phien.StartAsync();
        await b.ChoAsync(() => (b.Phien.StatusText ?? "").Contains("captcha"));

        Assert.StartsWith("Vào thẳng banhang — shop ", b.Phien.StatusText);
        Assert.Contains("1843718137", b.Phien.StatusText);
        Assert.Contains("captcha", b.Phien.StatusText);
        Assert.DoesNotContain("đang check đơn", b.Phien.StatusText);
    }

    [Fact]
    public async Task VongVaoThangLoiDiaChi_TrangThaiNoiLoiDiaChi_CoTenShop()
    {
        await using var b = await Ban.DungAsync("tk.dc");
        b.Services.Settings.SetInvoiceFolder(Path.Combine(b.ThuMuc, "phieu")); // có thư mục phiếu ⇒ bước địa chỉ chạy
        b.Ext.ToShip = 1;
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "setPickupAddress") { return false; }
            await b.Rig.GuiAsync(new { action = "pickupDone", ok = false });
            return true;
        };

        await b.Phien.StartAsync();
        await b.ChoAsync(() => (b.Phien.StatusText ?? "").Contains("địa chỉ"));

        var nhatKy = string.Join(" | ", b.Services.Log.Snapshot("tk.dc").Select(e => e.Message)) + " || " + string.Join(" | ", b.Rig.Logs);
        Assert.True((b.Phien.StatusText ?? "").Contains("địa chỉ"), (b.Phien.StatusText ?? "") + " ## " + nhatKy);
        Assert.StartsWith("Vào thẳng banhang — shop ", b.Phien.StatusText);
        Assert.Contains("1843718137", b.Phien.StatusText);
        Assert.DoesNotContain("đang check đơn", b.Phien.StatusText);
    }

    [Fact]
    public async Task VongVaoThangNemNgoaiLe_TrangThaiNoiLoi_CoTenTaiKhoanKhiChuaDocDuocShop()
    {
        await using var b = await Ban.DungAsync("tk.nem");
        b.Phien.DungPhienChoTest = _ => throw new InvalidOperationException("boom giả lập");

        await b.Phien.StartAsync();
        await b.ChoAsync(() => (b.Phien.StatusText ?? "").Contains("boom"));

        Assert.StartsWith("Vào thẳng banhang — shop tk.nem: ", b.Phien.StatusText); // chưa đọc được shop ⇒ nhãn = tên đăng nhập
        Assert.Contains("boom giả lập", b.Phien.StatusText);
        Assert.Equal(SessionState.Running, b.Phien.State);
    }
}
