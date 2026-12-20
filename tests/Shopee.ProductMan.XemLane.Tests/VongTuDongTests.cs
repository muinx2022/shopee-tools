using System.Globalization;
using System.Text.Json;
using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>
/// <b>Tự động Product Man chạy tiếp theo vòng</b> (plans/2026-12-11-tu-dong-chay-tiep-theo-vong.md): hàm thuần (<see cref="VongTuDong"/>), kho bền (<c>tu-dong-vong.json</c>) và host thật với thân Quản lý SP giả
/// (<see cref="XemLaneHost.ThanQuanLySpTheoVong"/> áp đúng hàm <c>chonShop</c> lên danh sách shop giả). KHÔNG Brave; mọi tệp ghi vào thư mục tạm RIÊNG của từng test.
/// </summary>
public class VongTuDongTests
{
    private static ShopListItem Shop(int i) => new($"{1000 + i}", $"Shop {i}", $"s{i}");

    private static List<ShopListItem> SauShop() => Enumerable.Range(1, 6).Select(Shop).ToList();

    private static string[] Khoa(IEnumerable<ShopListItem> d) => d.Select(OrdersBridgeSession.KhoaShop).ToArray();

    // ═════════════ Hàm thuần ═════════════

    [Fact]
    public void ChonShopTheoVong_BangCa()
    {
        var sau = SauShop();

        // vòng trống ⇒ vòng mới, chạy hết
        var a = VongTuDong.ChonShopTheoVong(sau, Array.Empty<string>());
        Assert.True(a.VongMoi); Assert.Equal(0, a.SoBoQua); Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, Khoa(a.Chay));

        // dở giữa chừng: xong 1–3 ⇒ chạy 4–6
        var b = VongTuDong.ChonShopTheoVong(sau, new[] { "s1", "s2", "s3" });
        Assert.False(b.VongMoi); Assert.Equal(3, b.SoBoQua); Assert.Equal(new[] { "s4", "s5", "s6" }, Khoa(b.Chay));

        // xong cả sáu (bị ngắt đúng lúc cuối) ⇒ vòng mới, chạy hết
        var c = VongTuDong.ChonShopTheoVong(sau, new[] { "s1", "s2", "s3", "s4", "s5", "s6" });
        Assert.True(c.VongMoi); Assert.Equal(0, c.SoBoQua); Assert.Equal(6, c.Chay.Count);

        // shop mới xuất hiện giữa vòng (s7) ⇒ chưa xong ⇒ được chạy
        var d = VongTuDong.ChonShopTheoVong(sau.Append(Shop(7)).ToList(), new[] { "s1", "s2", "s3", "s4", "s5", "s6" });
        Assert.False(d.VongMoi); Assert.Equal(6, d.SoBoQua); Assert.Equal(new[] { "s7" }, Khoa(d.Chay));

        // shop đã xong nhưng biến mất (s9) ⇒ bỏ qua, không tính vào số bỏ qua
        var e = VongTuDong.ChonShopTheoVong(sau, new[] { "s1", "s9" });
        Assert.False(e.VongMoi); Assert.Equal(1, e.SoBoQua); Assert.Equal(new[] { "s2", "s3", "s4", "s5", "s6" }, Khoa(e.Chay));

        // chỉ còn khoá của shop đã biến mất ⇒ không bỏ qua shop nào ⇒ vòng mới
        var f = VongTuDong.ChonShopTheoVong(sau, new[] { "s9" });
        Assert.True(f.VongMoi); Assert.Equal(6, f.Chay.Count);

        // giữ thứ tự picker khi phần đã xong không liền nhau
        var g = VongTuDong.ChonShopTheoVong(sau, new[] { "s2", "s4" });
        Assert.Equal(new[] { "s1", "s3", "s5", "s6" }, Khoa(g.Chay));

        // nhận diện theo khoá shop (tên khi không có login), KHÔNG theo số thứ tự
        var tenThoi = new ShopListItem("7", "Tên Bảy", "");
        var h = VongTuDong.ChonShopTheoVong(new[] { Shop(1), tenThoi }, new[] { "Tên Bảy" });
        Assert.Equal(new[] { "s1" }, Khoa(h.Chay));

        // danh sách đổi thứ tự giữa hai lượt vẫn đúng shop
        var i = VongTuDong.ChonShopTheoVong(sau.AsEnumerable().Reverse().ToList(), new[] { "s1", "s2", "s3" });
        Assert.Equal(new[] { "s6", "s5", "s4" }, Khoa(i.Chay));
    }


    [Fact]
    public void ChonShopTheoVong_KhoaTrungHoacRong_KhongBaoGioBiBoQua()
    {
        // Hai shop cùng nhãn picker "s2": không phân biệt được ⇒ dù s2 nằm trong tập đã tới lượt, CẢ HAI vẫn chạy.
        var dup = new[] { Shop(1), Shop(2), new ShopListItem("2002", "Shop 2 bis", "s2"), Shop(3) };
        var a = VongTuDong.ChonShopTheoVong(dup, new[] { "s1", "s2", "s3" });
        Assert.False(a.VongMoi);
        Assert.Equal(2, a.SoBoQua);
        Assert.Equal(new[] { "s2", "s2" }, Khoa(a.Chay));
        Assert.Equal(new[] { "Shop 2", "Shop 2 bis" }, a.Chay.Select(s => s.ShopName).ToArray());

        // Khoá rỗng (cả login lẫn tên trống) ⇒ không bao giờ bỏ qua.
        var rong = new[] { Shop(1), new ShopListItem("9", "", "") };
        var b = VongTuDong.ChonShopTheoVong(rong, new[] { "s1", "" });
        Assert.Single(b.Chay);
        Assert.Equal("9", b.Chay[0].ShopId);

        // Mọi shop đều có khoá trùng nằm trong tập ⇒ vẫn chạy tất cả (vòng mới vì không bỏ shop nào).
        var c = VongTuDong.ChonShopTheoVong(new[] { Shop(2), new ShopListItem("2002", "B", "s2") }, new[] { "s2" });
        Assert.True(c.VongMoi);
        Assert.Equal(2, c.Chay.Count);

        // DaTungHetShopHienCo: chỉ đúng khi vòng cũ CÓ khoá và mọi shop hiện có đều đã tới lượt.
        Assert.True(VongTuDong.ChonShopTheoVong(SauShop(), new[] { "s1", "s2", "s3", "s4", "s5", "s6" }).DaTungHetShopHienCo);
        Assert.False(VongTuDong.ChonShopTheoVong(SauShop(), new[] { "s9" }).DaTungHetShopHienCo);
        Assert.False(VongTuDong.ChonShopTheoVong(SauShop(), Array.Empty<string>()).DaTungHetShopHienCo);
    }
    [Fact]
    public void QuyetDinhSauLuot_BangCa()
    {
        var shopLoi = new KetQuaQuanLySpMotShop("s1", "Shop 1", false, "429");
        var shopOk = new KetQuaQuanLySpMotShop("s2", "Shop 2", true, "xong");

        // chạy hết, không dừng sớm ⇒ kết thúc vòng — kể cả khi còn shop lỗi
        Assert.True(VongTuDong.QuyetDinhSauLuot(false, new KetQuaQuanLySp([shopOk], 1, false, null, null)));
        Assert.True(VongTuDong.QuyetDinhSauLuot(false, new KetQuaQuanLySp([shopLoi, shopOk], 2, false, null, null)));
        // huỷ / dừng sớm / lỗi trước khi chạy / captcha ⇒ giữ
        Assert.False(VongTuDong.QuyetDinhSauLuot(true, new KetQuaQuanLySp([shopOk], 1, false, null, null)));
        Assert.False(VongTuDong.QuyetDinhSauLuot(false, new KetQuaQuanLySp([shopOk], 3, false, "Shopee giới hạn tần suất (429) ở ba shop liên tiếp", null)));
        Assert.False(VongTuDong.QuyetDinhSauLuot(false, new KetQuaQuanLySp([], 0, false, null, "Không đọc được shop nào.")));
        Assert.False(VongTuDong.QuyetDinhSauLuot(false, new KetQuaQuanLySp([shopOk], 3, true, null, null)));
    }

    [Fact]
    public void CoVong_BonViecCoNut_XoaSpDangBanKhong()
    {
        Assert.True(VongTuDong.CoVong(ViecQuanLySp.DongBo));
        Assert.True(VongTuDong.CoVong(ViecQuanLySp.UploadSp));
        Assert.True(VongTuDong.CoVong(ViecQuanLySp.Video));
        Assert.True(VongTuDong.CoVong(ViecQuanLySp.XoaNhap));
        Assert.False(VongTuDong.CoVong(ViecQuanLySp.XoaSpDangBan));
    }

    // ═════════════ Giàn giáo host ═════════════

    private sealed class Rig : IDisposable
    {
        public XemRig R { get; } = new();
        public XemLaneHost Host => R.Host;
        public string ThuMuc { get; }
        public string Tep => Path.Combine(ThuMuc, VongTuDong.TenTep);
        public static readonly DateTime Gio0 = new(2026, 12, 11, 1, 30, 0, DateTimeKind.Utc);
        public string GioHienThi => Gio0.ToLocalTime().ToString("HH:mm dd/MM", CultureInfo.InvariantCulture);

        public List<ShopListItem> Shops { get; set; } = SauShop();
        /// <summary>Mỗi lần thân chạy: (tài khoản login, việc, các khoá shop được chạy, hàm chọn có null không).</summary>
        public List<(string User, ViecQuanLySp Viec, string[] Chay, bool ChonNull)> Lan { get; } = new();
        public HashSet<string> Hong { get; } = new();
        /// <summary>Loại lỗi (<c>Loai</c>) của shop trong <see cref="Hong"/>: "rate-limit" / "forbidden" / "login"…; không có ⇒ lỗi thường (null).</summary>
        public Dictionary<string, string> HongLoai { get; } = new();
        /// <summary>Shop gây dừng (<see cref="DungTaiShop"/>) rồi đứng chờ ở bước đóng tab best-effort (đã đặt <c>ShopGayDungLuotNay</c> như Core) tới khi bị huỷ.</summary>
        public bool HuyKhiDongTabSauDung { get; set; }
        /// <summary>Lượt dừng sớm (LyDoDung) sau khi đã chạy N shop của lượt; null = chạy hết.</summary>
        public int? DungSau { get; set; }
        /// <summary>Sau khi chạy hết danh sách: các shop (đã lỗi) được "thử lại cuối lượt" và OK — gọi khiXong lần hai.</summary>
        public HashSet<string> ThuLaiOk { get; } = new();
        public string? LyDoCuoi { get; set; }
        /// <summary>Chạy tới shop có khoá này thì treo chờ huỷ (báo qua <see cref="DaTreo"/>).</summary>
        public string? TreoO { get; set; }
        /// <summary>Shop mà KẾT QUẢ làm dừng cả lượt (báo kết quả rồi dừng, <c>ShopGayDung</c> = khoá shop đó).</summary>
        public string? DungTaiShop { get; set; }
        /// <summary>Thân trả <c>Loi</c> TRƯỚC khi gọi hàm chọn shop (đăng nhập hỏng…); <see cref="CaptchaTruocChon"/> kèm cờ captcha.</summary>
        public string? LoiTruocChon { get; set; }
        public bool CaptchaTruocChon { get; set; }
        /// <summary>Thân gọi hàm chọn shop rồi trả <c>Loi</c> (không chạy shop nào).</summary>
        public string? LoiSauChon { get; set; }
        /// <summary>Chạy hết danh sách rồi treo (như đang chờ 3 phút trước khi thử lại cuối lượt) tới khi bị huỷ.</summary>
        public bool TreoCuoi { get; set; }
        public TaskCompletionSource DaTreo { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> LogPm { get; } = new();
        public List<XemLaneHost> HostPhu { get; } = new();

        public Rig(bool coThuMuc = true)
        {
            ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_vong_" + Guid.NewGuid().ToString("N"));
            if (coThuMuc) { R.Svc.ThuMucTrangThai = ThuMuc; }
            Cai(Host);
            Host.NhatKyTuDong += l => { lock (LogPm) { LogPm.Add(l); } };
        }

        public void Cai(XemLaneHost h)
        {
            h.GioVongTuDong = () => Gio0;
            h.ThanQuanLySpTheoVong = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, chon, ct) =>
            {
                if (LoiTruocChon is not null)
                {
                    Lan.Add((login.User, viec, Array.Empty<string>(), chon is null));
                    return Task.FromResult(new KetQuaQuanLySp([], 0, CaptchaTruocChon, null, LoiTruocChon));
                }
                IReadOnlyList<ShopListItem> chay = chon is null ? Shops : chon(Shops);
                Lan.Add((login.User, viec, Khoa(chay), chon is null));
                if (LoiSauChon is not null) { return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, LoiSauChon)); }
                return ChayTungShop(phien, chay, khiXong, ct);
            };
        }

        private async Task<KetQuaQuanLySp> ChayTungShop(OrdersBridgeSession phien, IReadOnlyList<ShopListItem> chay, Action<KetQuaQuanLySpMotShop> khiXong, CancellationToken ct)
        {
            var kq = new List<KetQuaQuanLySpMotShop>();
            string? lyDo = null;
            foreach (var s in chay)
            {
                if (DungSau is int n && kq.Count >= n) { lyDo = "dừng sớm (giả lập)"; break; }
                if (TreoO == OrdersBridgeSession.KhoaShop(s)) { DaTreo.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
                var login = OrdersBridgeSession.KhoaShop(s);
                var ok = !Hong.Contains(login);
                var mot = new KetQuaQuanLySpMotShop(login, s.ShopName, ok, ok ? "xong" : "lỗi giả lập", ok ? null : HongLoai.GetValueOrDefault(login));
                kq.Add(mot);
                khiXong(mot);
                if (DungTaiShop == login)
                {
                    if (HuyKhiDongTabSauDung)
                    {
                        phien.ShopGayDungLuotNay = login;   // Core đặt ngay lúc quyết định dừng, trước khi đóng tab
                        DaTreo.TrySetResult();
                        await Task.Delay(Timeout.Infinite, ct);
                    }
                    return new KetQuaQuanLySp(kq, chay.Count, false, OrdersBridgeSession.TienToLyDoRateLimitLienTiep + "ba shop liên tiếp (giả lập)", null, login);
                }
            }
            if (TreoCuoi) { DaTreo.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
            if (lyDo is null)
            {
                for (var i = 0; i < kq.Count; i++)
                {
                    if (!kq[i].Ok && ThuLaiOk.Contains(kq[i].ShopLogin))
                    {
                        kq[i] = kq[i] with { Ok = true, TomTat = "thử lại: xong" };
                        khiXong(kq[i]);
                    }
                }
                lyDo = LyDoCuoi;
            }
            return new KetQuaQuanLySp(kq, chay.Count, false, lyDo, null);
        }

        public long TaiKhoan(string email = "a@mail.com") => R.ThemTaiKhoan(email);

        public Task<(bool DaChay, string Cau)> Chay(long id, ViecQuanLySp viec) => Host.ChayTuDongAsync(id, viec);

        public string[] LanCuoi => Lan[^1].Chay;

        public string LogGop() { lock (LogPm) { return string.Join("\n", LogPm); } }

        /// <summary>Các mục vòng trong tệp: (AccountId, Viec, DaXong).</summary>
        public List<(long Acc, string Viec, string[] DaXong)> DocTep()
        {
            var kq = new List<(long, string, string[])>();
            if (!File.Exists(Tep)) { return kq; }
            using var doc = JsonDocument.Parse(File.ReadAllText(Tep));
            foreach (var m in doc.RootElement.GetProperty("Vong").EnumerateArray())
            {
                kq.Add((m.GetProperty("AccountId").GetInt64(), m.GetProperty("Viec").GetString()!, m.GetProperty("DaXong").EnumerateArray().Select(x => x.GetString()!).ToArray()));
            }
            return kq;
        }

        /// <summary>Mục vòng đầu tiên trong tệp (JSON thô: BiTuChoi, SoLanDungKhongTien…); null khi không có.</summary>
        public JsonElement? MucTep()
        {
            if (!File.Exists(Tep)) { return null; }
            using var doc = JsonDocument.Parse(File.ReadAllText(Tep));
            var arr = doc.RootElement.GetProperty("Vong");
            return arr.GetArrayLength() == 0 ? null : arr[0].Clone();
        }

        public void Dispose()
        {
            foreach (var h in HostPhu) { try { h.Dispose(); } catch { } }
            R.Dispose();
            // Chỉ xoá đúng các tệp của test này theo tên, rồi thư mục RỖNG (không xoá đệ quy).
            try { File.Delete(Tep); } catch { }
            try { File.Delete(Tep + ".tmp"); } catch { }
            try { if (Directory.Exists(ThuMuc)) { Directory.Delete(ThuMuc, recursive: false); } } catch { }
        }
    }

    // ═════════════ Host: chạy tiếp theo vòng ═════════════

    [Fact]
    public async Task LuotMot_DungSauShopBa_LuotHai_ChiChayShopBonDenSau_LuotBa_ChayLaiCaSau()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.R.Chon(id);

        rig.DungSau = 3;
        var (daChay1, cau1) = await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.True(daChay1);
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, rig.LanCuoi);          // vòng trống: chạy từ shop đầu
        Assert.Contains("DỪNG SỚM", cau1);
        var tep1 = Assert.Single(rig.DocTep());
        Assert.Equal((id, "DongBo"), (tep1.Acc, tep1.Viec));
        Assert.Equal(new[] { "s1", "s2", "s3" }, tep1.DaXong);                              // ghi xuống đĩa đúng ba shop đã xong
        Assert.NotNull(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));

        rig.DungSau = null;
        var (daChay2, _) = await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.True(daChay2);
        Assert.Equal(new[] { "s4", "s5", "s6" }, rig.LanCuoi);                              // lượt hai CHỈ chạy shop 4–6
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));                          // chạy hết ⇒ vòng kết thúc
        Assert.Empty(rig.DocTep());

        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, rig.LanCuoi);            // lượt ba = vòng mới, chạy lại cả sáu
        Assert.Equal(3, rig.Lan.Count);
    }

    [Fact]
    public async Task LogProductMan_DauLuotVaCuoiLuot_NoiRoVong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();

        rig.DungSau = 3;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        rig.DungSau = null;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        await rig.Chay(id, ViecQuanLySp.DongBo);

        var log = rig.LogGop();
        Assert.Contains("[Tự động] [a@mail.com] Đồng bộ SP: vòng mới — 6 shop.", log);
        Assert.Contains("[Tự động] [a@mail.com] Đồng bộ SP: vòng còn dở 3 shop — lần chạy sau chạy tiếp.", log);
        Assert.Contains($"[Tự động] [a@mail.com] Đồng bộ SP: chạy tiếp vòng dở — còn 3/6 shop, 3 shop đã chạy từ lượt trước (vòng bắt đầu {rig.GioHienThi}), bắt đầu từ Shop 4.", log);
        Assert.Contains("[Tự động] [a@mail.com] Đồng bộ SP: hết vòng — lần chạy sau bắt đầu vòng mới.", log);
        // thứ tự: vòng mới → còn dở → chạy tiếp → hết vòng → vòng mới
        var vi = new[] { "vòng mới — 6 shop", "vòng còn dở 3 shop", "chạy tiếp vòng dở", "hết vòng" }.Select(x => log.IndexOf(x, StringComparison.Ordinal)).ToArray();
        Assert.All(vi, x => Assert.True(x >= 0));
        Assert.Equal(vi.OrderBy(x => x).ToArray(), vi);
        Assert.Equal(2, log.Split("vòng mới — 6 shop").Length - 1);                         // lượt 1 và lượt 3
    }

    [Fact]
    public async Task XoaNhap_ChayTiepVongDo_DongLogDauLuotNoiChiXoaCacShopConLai()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.XoaNhap);
        rig.DungSau = null;

        await rig.Chay(id, ViecQuanLySp.XoaNhap);

        Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);
        Assert.Contains("Xoá bản nháp: chạy tiếp vòng dở — còn 4/6 shop, 2 shop đã chạy từ lượt trước", rig.LogGop());
        Assert.Contains("chỉ xoá bản nháp của các shop còn lại trong vòng, không phải mọi shop", rig.LogGop());
    }

    [Fact]
    public async Task LoiThuongOLuotBiHuy_KhongDanhDau_LuotSauChayLaiTheoThuTuPicker_RoiVongKetThuc()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s2");                                                                  // lỗi THƯỜNG (Loai null)
        rig.TreoO = "s5";
        using var cts = new CancellationTokenSource();

        var chay = rig.Host.ChayTuDongAsync(id, ViecQuanLySp.Video, cts.Token);
        await rig.DaTreo.Task;
        cts.Cancel();
        await chay;
        Assert.Equal(new[] { "s1", "s3", "s4" }, rig.DocTep().Single().DaXong);             // s2 KHÔNG được đánh dấu
        Assert.Contains("vòng còn dở 3 shop — lần chạy sau chạy tiếp", rig.LogGop());       // s2, s5, s6 — đúng số lượt sau sẽ nói

        rig.TreoO = null;
        rig.Hong.Clear();
        await rig.Chay(id, ViecQuanLySp.Video);
        Assert.Equal(new[] { "s2", "s5", "s6" }, rig.LanCuoi);                              // thứ tự picker, s2 chạy lại ngay lượt sau
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.Video));                           // hết danh sách ⇒ vòng kết thúc

        await rig.Chay(id, ViecQuanLySp.Video);
        Assert.Equal(6, rig.LanCuoi.Length);
    }

    [Theory]
    [InlineData("rate-limit")]
    [InlineData("forbidden")]
    public async Task ShopBiShopeeTuChoi_VanTinhLaDaToiLuot_ChayLaiOVongSau_VaDuocNeuTenCuoiVong(string loai)
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s2");
        rig.HongLoai["s2"] = loai;
        rig.DungSau = 4;
        await rig.Chay(id, ViecQuanLySp.Video);
        Assert.Equal(new[] { "s1", "s2", "s3", "s4" }, rig.DocTep().Single().DaXong);       // Shopee từ chối ⇒ đã tới lượt
        var bi = rig.MucTep()!.Value.GetProperty("BiTuChoi");
        Assert.Equal("Shop 2", bi.GetProperty("s2").GetString());
        Assert.Contains("Shopee từ chối 1 shop trong vòng này (429/403): Shop 2 — sẽ chạy lại ở vòng sau.", rig.LogGop());

        rig.Hong.Clear();
        rig.DungSau = null;
        await rig.Chay(id, ViecQuanLySp.Video);

        Assert.Equal(new[] { "s5", "s6" }, rig.LanCuoi);                                    // lượt sau KHÔNG chạy lại s2
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.Video));
        Assert.Contains("hết vòng — lần chạy sau bắt đầu vòng mới. Shopee từ chối 1 shop trong vòng này (429/403): Shop 2 — sẽ chạy lại ở vòng sau.", rig.LogGop());

        await rig.Chay(id, ViecQuanLySp.Video);
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, rig.LanCuoi);            // vòng sau: s2 được chạy lại
    }

    [Fact]
    public async Task ShopDaDanhDauVi429_RoiThuLaiOk_GoKhoiDanhSachBiTuChoi()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s2");
        rig.HongLoai["s2"] = "rate-limit";
        rig.ThuLaiOk.Add("s2");                                                              // thử lại cuối lượt: Ok
        rig.DungSau = null;
        rig.TreoCuoi = false;
        rig.LyDoCuoi = "dừng sớm sau thử lại (giả lập)";                                     // giữ vòng để soi tệp

        await rig.Chay(id, ViecQuanLySp.Video);

        // mọi shop đã tới lượt ⇒ vòng xoá; log không còn nhắc s2 bị từ chối
        Assert.DoesNotContain("Shopee từ chối", rig.LogGop());
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.Video));
    }

    [Fact]
    public void ShopDaDanhDauVi429_ThuLaiGapLoiThuong_VanGiuDau()
    {
        // Quy ước: đã đánh dấu vì 429/403 thì giữ dấu tới hết vòng, kể cả kết quả thử lại sau là lỗi thường.
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        var kho = rig.Host.KhoVongChoTest;
        var t = Rig.Gio0;
        Assert.True(kho.GhiToiLuot(id, ViecQuanLySp.DongBo, "s2", t, "Shop 2", ok: false));
        Assert.False(kho.GhiToiLuot(id, ViecQuanLySp.DongBo, "s2", t, "Shop 2", ok: false));
        var v = kho.Doc(id, ViecQuanLySp.DongBo)!;
        Assert.Equal(new[] { "s2" }, v.DaXong);
        Assert.Equal("Shop 2", v.BiTuChoi["s2"]);
        Assert.False(VongTuDong.TinhLaDaToiLuot(new KetQuaQuanLySpMotShop("s2", "Shop 2", false, "x", null)));   // host không gọi kho ⇒ dấu cũ còn nguyên
        Assert.Equal(new[] { "s2" }, kho.Doc(id, ViecQuanLySp.DongBo)!.DaXong);
        kho.GhiToiLuot(id, ViecQuanLySp.DongBo, "s2", t, "Shop 2", ok: true);               // thử lại Ok ⇒ gỡ tên
        Assert.Empty(kho.Doc(id, ViecQuanLySp.DongBo)!.BiTuChoi);
    }

    [Fact]
    public async Task LuotChayHetNhungConShopLoi_VongVanKetThuc_LuotSauChayLaiTuDau()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();

        rig.Hong.Add("s3");
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));                          // shop lỗi vĩnh viễn không giữ vòng kẹt
        Assert.Empty(rig.DocTep());
        Assert.Contains("hết vòng — lần chạy sau bắt đầu vòng mới. 1 shop lỗi (không xong): Shop 3 — sẽ chạy lại ở vòng sau.", rig.LogGop());   // không im lặng về shop lỗi

        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, rig.LanCuoi);
    }

    [Fact]
    public async Task LuotDungSomSauKhiDaChayMoiShop_KhongConShopNaoChuaChay_XoaVongNhuLogNoi()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s2");
        rig.ThuLaiOk.Add("s2");                                                              // kết quả lần hai của s2 (OK) cũng đi qua callback
        rig.LyDoCuoi = "dừng sớm sau thử lại (giả lập)";

        await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Contains("không còn shop nào chưa tới lượt trong vòng — lần chạy sau bắt đầu vòng mới", rig.LogGop());
        Assert.DoesNotContain("mọi shop", rig.LogGop());                                     // không bao giờ khẳng định "mọi shop" đã chạy
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));                           // trạng thái KHỚP câu log (không giữ tập đã-chạy-hết)
        Assert.Empty(rig.DocTep());

        rig.LyDoCuoi = null;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(6, rig.LanCuoi.Length);
    }

    [Fact]
    public async Task Dung429LienTiep_ShopGayDungKhongDuocTinh_CacShopTruocDoDuocTinh_LuotSauBatDauODoDo()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s3");
        rig.DungTaiShop = "s3";                                                              // kết quả (lỗi) của s3 làm dừng cả lượt

        var (_, cau1) = await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Equal(new[] { "s1", "s2" }, rig.DocTep().Single().DaXong);                    // s3 đã được báo kết quả nhưng bị BỎ khỏi vòng
        Assert.Contains("vòng còn dở 4 shop — lần chạy sau chạy tiếp", rig.LogGop());
        Assert.DoesNotContain("chạy tiếp vòng dở", cau1);

        rig.DungTaiShop = null;
        rig.Hong.Clear();
        var (_, cau2) = await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);                         // bắt đầu LẠI ở s3
        Assert.Contains("chạy tiếp vòng dở — còn 4/6 shop, 2 shop đã chạy từ lượt trước", rig.LogGop());
        Assert.Contains("bắt đầu từ Shop 3.", rig.LogGop());
        Assert.EndsWith("(chạy tiếp vòng dở: bỏ qua 2 shop đã chạy từ lượt trước)", cau2);   // câu tổng kết nói rõ "xong 4/4" là của phần còn lại
        Assert.Contains("xong 4/4 shop", cau2);
    }

    [Fact]
    public async Task LuotDungSomKhongDoKetQuaMotShop_VanGiuNguyenCacShopDaChay()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 1;

        await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Equal(new[] { "s1" }, rig.DocTep().Single().DaXong);                          // không có ShopGayDung ⇒ không bỏ shop nào
        Assert.Contains("vòng còn dở 5 shop — lần chạy sau chạy tiếp", rig.LogGop());
    }

    [Fact]
    public async Task HuyGiuaLuot_GiuVong_LuotSauChayTiep()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.TreoO = "s3";
        using var cts = new CancellationTokenSource();

        var chay = rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo, cts.Token);
        await rig.DaTreo.Task;
        cts.Cancel();
        var kq = await chay;

        Assert.Contains("Đã dừng", kq.Cau);
        Assert.Equal(new[] { "s1", "s2" }, rig.DocTep().Single().DaXong);                   // đã ghi theo từng shop: huỷ không làm mất
        Assert.Contains("vòng còn dở 4 shop — lần chạy sau chạy tiếp", rig.LogGop());

        rig.TreoO = null;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);
    }

    [Fact]
    public async Task LuotBiTuChoi_KhongXoaVong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        var truoc = File.ReadAllText(rig.Tep);

        var (daChay, _) = await rig.Chay(9999, ViecQuanLySp.DongBo);                         // tài khoản không còn

        Assert.False(daChay);
        Assert.Equal(truoc, File.ReadAllText(rig.Tep));
        Assert.Equal(new[] { "s1", "s2" }, rig.Host.VongDangDo(id, ViecQuanLySp.DongBo)!.DaXong);
        Assert.Single(rig.Lan);
    }

    [Fact]
    public async Task TrangThaiSongQuaViecDungLaiHost_DocTuTep()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.True(File.Exists(rig.Tep));

        // Host MỚI trên cùng dịch vụ (cùng thư mục trạng thái) — như app khởi động lại.
        var host2 = new XemLaneHost(rig.R.Svc);
        host2.DonTamLanXem = _ => { };
        rig.HostPhu.Add(host2);
        rig.Cai(host2);
        rig.DungSau = null;

        var (daChay, _) = await host2.ChayTuDongAsync(id, ViecQuanLySp.DongBo);

        Assert.True(daChay);
        Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);
        Assert.Empty(rig.DocTep());
    }

    [Fact]
    public async Task VongCuaDongBo_KhongAnhHuongVongCuaGanVideo_VaTaiKhoanA_KhongAnhHuongTaiKhoanB()
    {
        using var rig = new Rig();
        var a = rig.TaiKhoan("a@mail.com");
        var b = rig.TaiKhoan("b@mail.com");

        rig.DungSau = 2;
        await rig.Chay(a, ViecQuanLySp.DongBo);                                              // A / Đồng bộ dở: s1, s2
        rig.DungSau = null;

        await rig.Chay(a, ViecQuanLySp.Video);
        Assert.Equal(6, rig.LanCuoi.Length);                                                 // Gắn video của A: vòng riêng ⇒ chạy cả sáu
        await rig.Chay(b, ViecQuanLySp.DongBo);
        Assert.Equal(6, rig.LanCuoi.Length);                                                 // Đồng bộ của B: vòng riêng ⇒ chạy cả sáu

        var conLai = rig.DocTep();                                                           // Video + Đồng bộ của B đã hết vòng; chỉ còn A / Đồng bộ
        var mot = Assert.Single(conLai);
        Assert.Equal((a, "DongBo"), (mot.Acc, mot.Viec));
        Assert.Equal(new[] { "s1", "s2" }, mot.DaXong);

        await rig.Chay(a, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);
    }

    [Fact]
    public async Task XoaSpDangBan_KhongDocKhongGhiVong_VaKhongNhanHamChonShop()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // có một vòng Đồng bộ dở làm "chứng"
        var truoc = File.ReadAllText(rig.Tep);
        rig.DungSau = null;

        // Đường có bảng mục tiêu (thật của tự xoá): thân riêng, không có tham số chonShop.
        var soLanThan = 0;
        rig.Host.ThanXoaSpDangBan = (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) =>
        {
            soLanThan++;
            var mot = new KetQuaQuanLySpMotShop("s1", "Shop 1", true, "xong");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
        };
        Assert.Null(rig.Host.ChuanBiLuotTuDong(id));
        await rig.Host.ChayQuanLySpAsync(id, ViecQuanLySp.XoaSpDangBan, new Dictionary<string, string> { ["s1"] = "1001" });

        Assert.Equal(1, soLanThan);
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.XoaSpDangBan));
        Assert.Equal(truoc, File.ReadAllText(rig.Tep));                                      // tệp vòng không đổi một byte
        Assert.Single(rig.DocTep());

        // Đường rơi về thân chung (bảng mục tiêu rỗng): vẫn KHÔNG có hàm chọn shop, không ghi vòng.
        Assert.Null(rig.Host.ChuanBiLuotTuDong(id));
        await rig.Host.ChayQuanLySpAsync(id, ViecQuanLySp.XoaSpDangBan, null);
        Assert.Equal((ViecQuanLySp.XoaSpDangBan, true), (rig.Lan[^1].Viec, rig.Lan[^1].ChonNull));
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.XoaSpDangBan));
        Assert.Equal(truoc, File.ReadAllText(rig.Tep));
    }

    [Fact]
    public async Task TepTrangThaiHong_ChayNhuVongMoi_KhongNem_RoiGhiDeLanhLanh()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        Directory.CreateDirectory(rig.ThuMuc);
        File.WriteAllText(rig.Tep, "{{{ không phải json <<<");
        rig.DungSau = 2;

        var (daChay, _) = await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.True(daChay);
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, rig.LanCuoi);             // coi như chưa có vòng
        Assert.Contains("vòng mới — 6 shop", rig.LogGop());
        Assert.Equal(new[] { "s1", "s2" }, rig.DocTep().Single().DaXong);                    // ghi đè bằng nội dung hợp lệ
    }

    [Fact]
    public async Task KhongCoThuMucTrangThai_ChiNhoTrongBoNho_KhongGhiTep()
    {
        using var rig = new Rig(coThuMuc: false);
        var id = rig.TaiKhoan();
        rig.DungSau = 3;

        await rig.Chay(id, ViecQuanLySp.DongBo);
        rig.DungSau = null;
        await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Equal(new[] { "s4", "s5", "s6" }, rig.LanCuoi);                               // vẫn chạy tiếp trong cùng host
        Assert.False(Directory.Exists(rig.ThuMuc));
        Assert.False(File.Exists(rig.Tep));
    }

    [Fact]
    public async Task DinhDangTep_MoiVongCoTaiKhoanViecGioBatDauVaDanhSachShopXong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.Video);

        using var doc = JsonDocument.Parse(File.ReadAllText(rig.Tep));
        var m = doc.RootElement.GetProperty("Vong")[0];
        Assert.Equal(id, m.GetProperty("AccountId").GetInt64());
        Assert.Equal("Video", m.GetProperty("Viec").GetString());
        Assert.Equal(Rig.Gio0, m.GetProperty("BatDau").GetDateTime().ToUniversalTime());
        Assert.Equal(new[] { "s1", "s2" }, m.GetProperty("DaXong").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.False(File.Exists(rig.Tep + ".tmp"));                                         // ghi tạm rồi đổi tên, không để lại tệp tạm
    }

    [Fact]
    public async Task ThanQuanLySpCu_VanGanDuoc_KetQuaOkVanGhiVaoVong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Host.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            var mot = new KetQuaQuanLySpMotShop("s1", "Shop 1", true, "xong");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
        };

        await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Empty(rig.Lan);                                                               // thân mới KHÔNG được gọi khi gán thân cũ
        Assert.Equal(new[] { "s1" }, rig.Host.VongDangDo(id, ViecQuanLySp.DongBo)!.DaXong);
    }

    [Fact]
    public async Task ThanTraLoiTruocKhiChonShop_KhongDungVaoVong_KhongGhiLogVong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        var truoc = File.ReadAllText(rig.Tep);
        var soDong = rig.LogGop().Split('\n').Length;

        foreach (var captcha in new[] { false, true })
        {
            rig.LoiTruocChon = captcha ? "Rơi vào trang verify/captcha khi vào Seller Centre." : "Đăng nhập hỏng";
            rig.CaptchaTruocChon = captcha;
            await rig.Chay(id, ViecQuanLySp.DongBo);
            Assert.Equal(truoc, File.ReadAllText(rig.Tep));                                  // tệp nguyên byte
            Assert.Equal(new[] { "s1", "s2" }, rig.Host.VongDangDo(id, ViecQuanLySp.DongBo)!.DaXong);
        }
        var log = string.Join("\n", rig.LogGop().Split('\n').Skip(soDong));
        Assert.DoesNotContain("hết vòng", log);
        Assert.DoesNotContain("vòng còn dở", log);
        Assert.DoesNotContain("chạy tiếp vòng dở", log);
        Assert.DoesNotContain("vòng mới", log);
    }

    [Fact]
    public async Task ThanTraLoiSauKhiChonShop_GiuVong_LuotSauChayTiep()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.DongBo);

        rig.DungSau = null;
        rig.LoiSauChon = "Hết thời gian chờ phản hồi từ extension.";
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s1", "s2" }, rig.DocTep().Single().DaXong);                    // Loi ⇒ giữ vòng
        Assert.Contains("vòng còn dở 4 shop", rig.LogGop());

        rig.LoiSauChon = null;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);
    }

    [Fact]
    public async Task VongDaToiLuotMoiShop_TrongTep_BatDauVongMoi_GhiTepNgay_SongQuaDungLaiHost()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        Directory.CreateDirectory(rig.ThuMuc);
        File.WriteAllText(rig.Tep, JsonSerializer.Serialize(new
        {
            Vong = new[] { new { AccountId = id, Viec = "DongBo", BatDau = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), DaXong = new[] { "s1", "s2", "s3", "s4", "s5", "s6" } } },
        }));
        rig.LoiSauChon = "dừng ngay sau khi chọn (giả lập)";                                  // chọn shop xong thì dừng: chỉ còn việc "đặt lại vòng"

        await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, rig.LanCuoi);              // tất cả đã tới lượt ⇒ vòng mới, chạy hết
        Assert.Contains("vòng mới — 6 shop (vòng trước: mọi shop hiện có đều đã tới lượt).", rig.LogGop());
        var tep = Assert.Single(rig.DocTep());                                                // tệp đã bị đặt lại NGAY (không lệch với bộ nhớ)
        Assert.Empty(tep.DaXong);

        // Host mới đọc từ tệp: thấy vòng rỗng với giờ bắt đầu mới và chạy cả sáu.
        var host2 = new XemLaneHost(rig.R.Svc);
        host2.DonTamLanXem = _ => { };
        rig.HostPhu.Add(host2);
        rig.Cai(host2);
        var luu = host2.VongDangDo(id, ViecQuanLySp.DongBo)!;
        Assert.Equal(Rig.Gio0, luu.BatDau.ToUniversalTime());
        Assert.Empty(luu.DaXong);
        rig.LoiSauChon = null;
        await host2.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        Assert.Equal(6, rig.LanCuoi.Length);
    }

    [Fact]
    public async Task VongChiCoKhoaCuaShopDaBienMat_ChayCaSau_LogKhongNoiVongTruocDaChayMoiShop()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        Directory.CreateDirectory(rig.ThuMuc);
        File.WriteAllText(rig.Tep, JsonSerializer.Serialize(new
        {
            Vong = new[] { new { AccountId = id, Viec = "DongBo", BatDau = Rig.Gio0, DaXong = new[] { "s9", "s10" } } },
        }));

        await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Equal(6, rig.LanCuoi.Length);
        Assert.Contains("vòng mới — 6 shop.", rig.LogGop());
        Assert.DoesNotContain("vòng trước: mọi shop hiện có", rig.LogGop());                  // chỉ còn khoá shop đã biến mất: câu đó sẽ sai
    }

    [Fact]
    public async Task TepJsonHopLeNhungCoMucNullHoacThieuTruong_KhongNem_ChayDung()
    {
        foreach (var noiDung in new[]
        {
            "null",
            """{"Vong":null}""",
            """{"Vong":[null,{"AccountId":ID,"Viec":"DongBo","DaXong":null},{"Viec":"","DaXong":["x"]},null]}""",
            """{"Vong":[{"AccountId":ID,"Viec":"DongBo","BatDau":"2026-12-10T00:00:00Z","DaXong":[null,"","s1"]}]}""",
        })
        {
            using var rig = new Rig();
            var id = rig.TaiKhoan();
            Directory.CreateDirectory(rig.ThuMuc);
            File.WriteAllText(rig.Tep, noiDung.Replace("ID", id.ToString(CultureInfo.InvariantCulture)));
            rig.DungSau = 2;

            var (daChay, _) = await rig.Chay(id, ViecQuanLySp.DongBo);

            Assert.True(daChay);
            // Khoá null / rỗng bị bỏ; riêng ca cuối có khoá thật "s1" ⇒ s1 đã tới lượt, bỏ qua.
            var mong = noiDung.Contains("\"s1\"") ? new[] { "s2", "s3", "s4", "s5", "s6" } : new[] { "s1", "s2", "s3", "s4", "s5", "s6" };
            Assert.Equal(mong, rig.LanCuoi);
        }
    }

    [Fact]
    public async Task HuyTrongQuangChoCuoiLuot_MoiShopDaToiLuot_XoaVongNhuLogNoi_LuotSauChayLaiTatCa()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s2");
        rig.HongLoai["s2"] = "rate-limit";                                                   // Shopee từ chối ⇒ đã tới lượt (lỗi thường sẽ không)
        rig.TreoCuoi = true;
        using var cts = new CancellationTokenSource();

        var chay = rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo, cts.Token);
        await rig.DaTreo.Task;
        cts.Cancel();
        await chay;

        Assert.Contains("không còn shop nào chưa tới lượt trong vòng — lần chạy sau bắt đầu vòng mới. Shopee từ chối 1 shop trong vòng này (429/403): Shop 2", rig.LogGop());
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));

        rig.TreoCuoi = false;
        rig.Hong.Clear();
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(6, rig.LanCuoi.Length);
    }

    [Fact]
    public void KhoVong_GhiTepLoi_NhoRoiGhiLaiOThaoTacSau_KhongSongLaiTuTepCu()
    {
        var thu = Path.Combine(Path.GetTempPath(), "xlds_vong_kho_" + Guid.NewGuid().ToString("N"));
        var tep = Path.Combine(thu, VongTuDong.TenTep);
        var log = new List<string>();
        try
        {
            var kho = new KhoVongTuDong(() => thu, log.Add);
            kho.GhiToiLuot(5, ViecQuanLySp.DongBo, "s1", Rig.Gio0);
            Assert.Contains("\"s1\"", File.ReadAllText(tep));

            // Giữ tệp mở độc quyền: lần ghi đổi tên đè lên nó phải lỗi.
            using (var giu = new FileStream(tep, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                kho.Xoa(5, ViecQuanLySp.DongBo);                                             // vòng kết thúc trong bộ nhớ
                Assert.True(kho.CanLuuLai);
                Assert.Contains(log, l => l.Contains("không lưu được trạng thái vòng"));
            }
            // Thả tệp rồi thao tác bất kỳ kế tiếp ⇒ ghi lại; khởi động lại KHÔNG thấy vòng đã kết thúc.
            Assert.Null(kho.Doc(5, ViecQuanLySp.DongBo));
            Assert.False(kho.CanLuuLai);
            var kho2 = new KhoVongTuDong(() => thu, log.Add);
            Assert.Null(kho2.Doc(5, ViecQuanLySp.DongBo));
        }
        finally
        {
            try { File.Delete(tep); } catch { }
            try { File.Delete(tep + ".tmp"); } catch { }
            try { if (Directory.Exists(thu)) { Directory.Delete(thu, recursive: false); } } catch { }
        }
    }

    [Fact]
    public void KhoVong_BoToiLuot_BoDungKhoa_GhiTepNgay()
    {
        var thu = Path.Combine(Path.GetTempPath(), "xlds_vong_kho_" + Guid.NewGuid().ToString("N"));
        var tep = Path.Combine(thu, VongTuDong.TenTep);
        try
        {
            var kho = new KhoVongTuDong(() => thu, _ => { });
            kho.BatDauVongMoi(5, ViecQuanLySp.Video, Rig.Gio0);
            Assert.True(File.Exists(tep));                                                   // vòng mới được GHI TỆP ngay
            kho.GhiToiLuot(5, ViecQuanLySp.Video, "s1", Rig.Gio0);
            kho.GhiToiLuot(5, ViecQuanLySp.Video, "s2", Rig.Gio0);
            kho.BoToiLuot(5, ViecQuanLySp.Video, "s2");
            Assert.Equal(new[] { "s1" }, new KhoVongTuDong(() => thu, _ => { }).Doc(5, ViecQuanLySp.Video)!.DaXong);
        }
        finally
        {
            try { File.Delete(tep); } catch { }
            try { File.Delete(tep + ".tmp"); } catch { }
            try { if (Directory.Exists(thu)) { Directory.Delete(thu, recursive: false); } } catch { }
        }
    }

    [Fact]
    public void MacDinhTruyenChonShopXuongCore_ThanQuanLySpTheoVongMacDinhGoiCoreVoiChonShop()
    {
        // Dây nối THẬT khó dựng không có Brave: khoá bằng quét nguồn — nếu ai bỏ `chonShop:` khỏi thân mặc định thì mọi test host (dùng bản giả) vẫn xanh mà vòng chết âm thầm.
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeTools.sln"))) { d = d.Parent; }
        var nguon = File.ReadAllText(Path.Combine(d!.FullName, "app", "ProductMan", "Shopee.ProductMan.XemLane", "XemLaneHost.TuDong.cs"));

        Assert.Matches(@"ThanQuanLySpTheoVong \{ get; set; \}\s*=\s*\(phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, chonShop, ct\)\s*=>\s*phien\.ChayQuanLySpMoiShopAsync\([^;]*chonShop: chonShop\);", nguon);
        // Chỗ gọi của host phải truyền hàm chọn thật (không phải null) xuống thân.
        Assert.Contains("await ThanQuanLySpTheoVong(phien, login, viec, khoa, baoTienDo, baoShop, baoXacMinh, chonShop, ct)", nguon);
    }

    [Fact]
    public async Task HamChonDuocTruyenXuongThan_ChiVoiBaViecCoVong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();

        await rig.Chay(id, ViecQuanLySp.DongBo);
        await rig.Chay(id, ViecQuanLySp.Video);
        await rig.Chay(id, ViecQuanLySp.XoaNhap);

        Assert.All(rig.Lan, l => Assert.False(l.ChonNull));
        Assert.Equal(3, rig.Lan.Count);
    }

    // ═════════════ Vòng 2 phản biện: luật đánh dấu cuối, chốt chống kẹt, huỷ giữa lúc đóng tab, đếm "còn" ═════════════

    [Fact]
    public void TinhLaDaToiLuot_BangCa()
    {
        KetQuaQuanLySpMotShop K(bool ok, string? loai, bool canhBao = false) => new("s1", "Shop 1", ok, "x", loai, canhBao);
        Assert.True(VongTuDong.TinhLaDaToiLuot(K(true, null)));                  // Ok
        Assert.True(VongTuDong.TinhLaDaToiLuot(K(true, null, canhBao: true)));   // Ok kèm cảnh báo
        Assert.True(VongTuDong.TinhLaDaToiLuot(K(false, "rate-limit")));         // Shopee từ chối riêng shop
        Assert.True(VongTuDong.TinhLaDaToiLuot(K(false, "forbidden")));
        Assert.False(VongTuDong.TinhLaDaToiLuot(K(false, null)));                // lỗi thường
        foreach (var loai in new[] { "login", "no-app", "hub", "no-ext", "captcha", "other", "" })
        {
            Assert.False(VongTuDong.TinhLaDaToiLuot(K(false, loai)));
        }
    }

    [Fact]
    public void CapNhatSoLanDungKhongTien_BangCa()
    {
        Assert.Equal(0, VongTuDong.CapNhatSoLanDungKhongTien(2, daDanhDauThem: true, dungSom: true));    // có tiến ⇒ về 0 (kể cả khi lượt vẫn dừng sớm)
        Assert.Equal(0, VongTuDong.CapNhatSoLanDungKhongTien(1, true, false));
        Assert.Equal(1, VongTuDong.CapNhatSoLanDungKhongTien(0, false, true));                           // dừng sớm (có / không shop gây dừng), không tiến ⇒ +1
        Assert.Equal(3, VongTuDong.CapNhatSoLanDungKhongTien(2, false, true));
        Assert.Equal(1, VongTuDong.CapNhatSoLanDungKhongTien(1, false, false));                          // Dừng của người dùng / hết danh sách: giữ nguyên
        Assert.Equal(3, VongTuDong.NguongKetVong);
    }

    [Fact]
    public void CauShopBiTuChoiVaLoiThuong_CatBaTenVaBaoSoCon()
    {
        Assert.Equal(string.Empty, VongTuDong.CauShopBiTuChoi(Array.Empty<string>()));
        Assert.Equal("Shopee từ chối 2 shop trong vòng này (429/403): A; B — sẽ chạy lại ở vòng sau.", VongTuDong.CauShopBiTuChoi(new[] { "A", "B" }));
        Assert.Equal("Shopee từ chối 5 shop trong vòng này (429/403): A; B; C; … (+2) — sẽ chạy lại ở vòng sau.", VongTuDong.CauShopBiTuChoi(new[] { "A", "B", "C", "D", "E" }));
        Assert.Equal(string.Empty, VongTuDong.CauShopLoiThuong(Array.Empty<string>()));
        Assert.Equal("4 shop lỗi (không xong): A; B; C; … (+1) — sẽ chạy lại ở vòng sau.", VongTuDong.CauShopLoiThuong(new[] { "A", "B", "C", "D" }));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("hub")]
    [InlineData("no-app")]
    public async Task ShopGayDungCoDinh_BaLuotDungLienKhongTien_KetThucVong_LuotNamChayTuShopDau(string loai)
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s3");
        rig.HongLoai["s3"] = loai;
        rig.DungTaiShop = "s3";

        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // lượt 1: s1, s2 có tiến, dừng ở s3
        Assert.Equal(new[] { "s1", "s2" }, rig.DocTep().Single().DaXong);
        Assert.Equal(0, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());

        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // lượt 2: chạy s3.. dừng ngay ở s3, không tiến
        Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);
        Assert.Equal(1, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());
        Assert.DoesNotContain("kẹt", rig.LogGop());

        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // lượt 3: không tiến lần hai
        Assert.Equal(2, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());
        Assert.DoesNotContain("kẹt", rig.LogGop());

        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // lượt 4: không tiến lần ba ⇒ kết thúc vòng
        Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));
        Assert.Empty(rig.DocTep());
        Assert.Contains("vòng bị kẹt — 3 lượt liền dừng sớm mà không chạy thêm được shop nào (lần cuối dừng ở shop Shop 3) — kết thúc vòng, lần chạy sau bắt đầu vòng mới từ shop đầu.", rig.LogGop());

        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // lượt 5: vòng mới từ shop đầu (s1, s2 được đồng bộ lại)
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, rig.LanCuoi);
        Assert.Contains("vòng mới — 6 shop", rig.LogGop());
    }

    [Fact]
    public async Task LoiThuongCongKhongVePicker_LapLai_VongBiCatSauLuotKhongTienThuBa_LuotBonMoTuShopDau()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s3");                                                                  // lỗi THƯỜNG ở s3 (không đánh dấu), rồi lượt dừng "không về được picker" (LyDoDung, ShopGayDung null)
        rig.DungSau = 3;
        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // lượt 1: s1, s2 có tiến
        Assert.Equal(new[] { "s1", "s2" }, rig.DocTep().Single().DaXong);

        rig.DungSau = 1;                                                                     // các lượt sau: mở s3, lỗi, dừng; không shop nào được đánh dấu thêm
        for (var lan = 1; lan <= 2; lan++)
        {
            await rig.Chay(id, ViecQuanLySp.DongBo);
            Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);
            Assert.Equal(lan, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());
        }
        Assert.DoesNotContain("kẹt", rig.LogGop());

        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // không tiến lần ba ⇒ cắt vòng
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));
        Assert.Contains("vòng bị kẹt — 3 lượt liền dừng sớm mà không chạy thêm được shop nào — kết thúc vòng", rig.LogGop());   // không có shop gây dừng ⇒ không nêu shop
        Assert.DoesNotContain("lần cuối dừng ở shop", rig.LogGop());

        rig.DungSau = null;
        rig.Hong.Clear();
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, rig.LanCuoi);
    }

    [Fact]
    public async Task LoiSauKhiChonShop_LapLai_CungCatVongSauLuotKhongTienThuBa_LuotKhongToiChonShopThiKhongDungVao()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // s1, s2 có tiến
        rig.DungSau = null;

        rig.LoiSauChon = "đọc danh sách shop hỏng (giả lập)";                                // Core trả Loi SAU khi đã gọi chonShop
        for (var lan = 1; lan <= 2; lan++)
        {
            await rig.Chay(id, ViecQuanLySp.DongBo);
            Assert.Equal(lan, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());
            Assert.Equal(new[] { "s1", "s2" }, rig.DocTep().Single().DaXong);
        }

        rig.LoiSauChon = null;
        rig.LoiTruocChon = "đăng nhập hỏng (giả lập)";                                       // lỗi TRƯỚC khi đọc shop: không đụng vào vòng, không tăng
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(2, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());

        rig.LoiTruocChon = null;
        rig.LoiSauChon = "đọc danh sách shop hỏng (giả lập)";
        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // lần ba ⇒ cắt
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));
        Assert.Contains("vòng bị kẹt — 3 lượt liền dừng sớm", rig.LogGop());

        rig.LoiSauChon = null;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(6, rig.LanCuoi.Length);
    }

    [Fact]
    public async Task NguoiDungHuyXenGiua_KhongTangVaKhongDatLaiBoDem_HaiLuotKhongTienRoiLuotCoTien_VeKhong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        rig.DungSau = null;

        rig.LoiSauChon = "hỏng (giả lập)";
        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // 1
        Assert.Equal(1, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());

        rig.LoiSauChon = null;
        rig.TreoO = "s3";                                                                    // người dùng Dừng khi vừa mở s3 (chưa có kết quả nào)
        using (var cts = new CancellationTokenSource())
        {
            var chay = rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo, cts.Token);
            await rig.DaTreo.Task;
            cts.Cancel();
            await chay;
        }
        Assert.Equal(1, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());   // huỷ: không tăng, không đặt lại
        Assert.Equal(new[] { "s1", "s2" }, rig.DocTep().Single().DaXong);

        rig.TreoO = null;
        rig.LoiSauChon = "hỏng (giả lập)";
        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // 2 (chưa tới 3 ⇒ vòng còn)
        Assert.Equal(2, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());
        Assert.NotNull(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));

        rig.LoiSauChon = null;
        rig.DungSau = 1;                                                                     // lượt này đánh dấu thêm s3 ⇒ về 0
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(0, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());
        Assert.Equal(new[] { "s1", "s2", "s3" }, rig.DocTep().Single().DaXong);
    }

    [Fact]
    public async Task ChiConShopTrungNhan_VongXoaNhungCauLogKhongNoiConShopNaoChuaToiLuot()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        // [S1(K), S2(K), C, D]: dừng sau S2 ⇒ chỉ có khoá trùng "k" được đánh dấu (không bao giờ bỏ qua được) ⇒ lượt sau chạy lại cả bốn.
        rig.Shops = new List<ShopListItem> { new("1", "S1", "k"), new("2", "S2", "k"), new("3", "C", "c"), new("4", "D", "d") };
        rig.DungSau = 2;

        await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));
        Assert.DoesNotContain("không còn shop nào chưa tới lượt", rig.LogGop());               // C, D chưa chạy: câu đó sẽ sai
        Assert.Contains("không có shop nào của vòng bỏ qua được ở lượt sau", rig.LogGop());
        Assert.Contains("lần chạy sau bắt đầu vòng mới từ shop đầu", rig.LogGop());

        rig.DungSau = null;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "k", "k", "c", "d" }, rig.LanCuoi);
    }

    [Fact]
    public async Task ChotChongKet_LuotCoTienXenGiua_DatLaiBoDem_VaBoDemSongQuaDungLaiHost()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s3");
        rig.HongLoai["s3"] = "login";
        rig.DungTaiShop = "s3";

        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // s1, s2 có tiến, dừng ở s3
        await rig.Chay(id, ViecQuanLySp.DongBo);                                             // không tiến ⇒ 1
        Assert.Equal(1, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());

        // App khởi động lại: bộ đếm đọc từ tệp.
        var host2 = new XemLaneHost(rig.R.Svc);
        host2.DonTamLanXem = _ => { };
        rig.HostPhu.Add(host2);
        rig.Cai(host2);
        Assert.Equal(1, host2.VongDangDo(id, ViecQuanLySp.DongBo)!.SoLanDungKhongTien);

        // s3 chạy được rồi, dừng ở s4: lượt này có tiến (s3) ⇒ bộ đếm về 0, vòng KHÔNG bị cắt.
        rig.Hong.Remove("s3");
        rig.DungTaiShop = "s4";
        rig.Hong.Add("s4");
        rig.HongLoai["s4"] = "login";
        await host2.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s3", "s4", "s5", "s6" }, rig.LanCuoi);
        Assert.Equal(0, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());
        Assert.Equal(new[] { "s1", "s2", "s3" }, rig.DocTep().Single().DaXong);

        await host2.ChayTuDongAsync(id, ViecQuanLySp.DongBo);                                // dừng ở s4 không tiến ⇒ 1, vẫn còn vòng
        Assert.Equal(1, rig.MucTep()!.Value.GetProperty("SoLanDungKhongTien").GetInt32());
        Assert.NotNull(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo) ?? host2.VongDangDo(id, ViecQuanLySp.DongBo));
        Assert.DoesNotContain("kẹt", rig.LogGop());
    }

    [Fact]
    public async Task HuyKhiDangDongTabSauKetQuaGayDung_ShopGayDungVanBiBoDau_LuotSauBatDauODo()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.Hong.Add("s4");
        rig.HongLoai["s4"] = "rate-limit";                                                   // loại này THƯỜNG được đánh dấu — vẫn phải bị bỏ vì là shop gây dừng
        rig.DungTaiShop = "s4";
        rig.HuyKhiDongTabSauDung = true;
        using var cts = new CancellationTokenSource();

        var chay = rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo, cts.Token);
        await rig.DaTreo.Task;
        cts.Cancel();
        var kq = await chay;

        Assert.Contains("Đã dừng", kq.Cau);
        Assert.Equal(new[] { "s1", "s2", "s3" }, rig.DocTep().Single().DaXong);              // s4 đã được báo kết quả nhưng KHÔNG còn dấu
        Assert.Empty(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo)!.BiTuChoi);
        Assert.Contains("vòng còn dở 3 shop — lần chạy sau chạy tiếp", rig.LogGop());

        rig.HuyKhiDongTabSauDung = false;
        rig.DungTaiShop = null;
        rig.Hong.Clear();
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s4", "s5", "s6" }, rig.LanCuoi);
    }

    [Fact]
    public async Task KhoaTrungNhau_SoConCuaLogCuoiLuotBangSoCuaDongDauLuotSau_KhongXoaVongNham()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        // [A, S1(K), S2(K)] — hai shop cùng nhãn picker "k" (không phân biệt được ⇒ không bao giờ bị bỏ qua).
        rig.Shops = new List<ShopListItem> { new("1", "A", "a"), new("2", "S1", "k"), new("3", "S2", "k") };
        rig.DungSau = 2;                                                                     // dừng sau A và S1

        await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.NotNull(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));                        // vòng KHÔNG bị xoá nhầm
        Assert.Contains("vòng còn dở 2 shop — lần chạy sau chạy tiếp", rig.LogGop());
        Assert.DoesNotContain("không còn shop nào chưa tới lượt", rig.LogGop());

        rig.DungSau = null;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "k", "k" }, rig.LanCuoi);                                       // đúng 2 shop như log đã nói
        Assert.Contains("chạy tiếp vòng dở — còn 2/3 shop, 1 shop đã chạy từ lượt trước", rig.LogGop());
    }

    [Fact]
    public async Task CuoiVongVaVongConDo_NeuTenShopBiShopeeTuChoi_CatBaTen()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        foreach (var k in new[] { "s1", "s2", "s3", "s4", "s5" }) { rig.Hong.Add(k); rig.HongLoai[k] = k == "s2" ? "forbidden" : "rate-limit"; }
        rig.DungSau = 5;

        await rig.Chay(id, ViecQuanLySp.DongBo);

        Assert.Contains("vòng còn dở 1 shop — lần chạy sau chạy tiếp. Shopee từ chối 5 shop trong vòng này (429/403): Shop 1; Shop 2; Shop 3; … (+2) — sẽ chạy lại ở vòng sau.", rig.LogGop());
        Assert.Equal(5, rig.MucTep()!.Value.GetProperty("BiTuChoi").EnumerateObject().Count());
    }

    // ═════════════ Reset vòng (plans/2026-12-20-reset-vong-tu-dong.md) ═════════════

    [Fact]
    public async Task XoaVongTuDong_XoaVongDangDo_LuotSauKhongBoQuaShopCu()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 3;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s1", "s2", "s3" }, rig.DocTep().Single().DaXong);

        Assert.Equal(1, rig.Host.XoaVongTuDong(id));
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));
        Assert.Empty(rig.DocTep());
        Assert.Contains("Đã reset 1 vòng tự động", rig.LogGop());

        rig.DungSau = null;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5", "s6" }, rig.LanCuoi);   // không bỏ qua shop đã chạy trước khi reset
    }

    [Fact]
    public void XoaVongTuDong_TaiKhoanKhongCoVong_Tra0()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        Assert.Equal(0, rig.Host.XoaVongTuDong(id));
        Assert.DoesNotContain("Đã reset", rig.LogGop());
        Assert.Empty(rig.DocTep());
    }

    [Fact]
    public async Task XoaVongTuDong_DangChayLuot_TraAm1_GiuNguyenVong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 3;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        Assert.Equal(new[] { "s1", "s2", "s3" }, rig.DocTep().Single().DaXong);

        rig.DungSau = null;
        rig.TreoO = "s4";
        using var cts = new CancellationTokenSource();
        var chay = rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo, cts.Token);
        await rig.DaTreo.Task;
        Assert.True(rig.Host.DangChayTuDong);

        Assert.Equal(-1, rig.Host.XoaVongTuDong(id));
        Assert.Equal(-1, ((IAutoProductMan)rig.Host).XoaVongTuDong(id));
        Assert.Equal(new[] { "s1", "s2", "s3" }, rig.DocTep().Single().DaXong);
        Assert.NotNull(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));

        cts.Cancel();
        await chay;
    }

    [Fact]
    public async Task XoaVongTuDong_ChiMotViec_KhongXoaVongViecKhac()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        await rig.Chay(id, ViecQuanLySp.Video);
        Assert.Equal(2, rig.DocTep().Count);

        Assert.Equal(1, rig.Host.XoaVongTuDong(id, ViecQuanLySp.DongBo));
        Assert.Null(rig.Host.VongDangDo(id, ViecQuanLySp.DongBo));
        Assert.NotNull(rig.Host.VongDangDo(id, ViecQuanLySp.Video));
        Assert.Equal("Video", Assert.Single(rig.DocTep()).Viec);

        Assert.Equal(0, rig.Host.XoaVongTuDong(id, ViecQuanLySp.XoaSpDangBan));   // việc không có vòng
        Assert.NotNull(rig.Host.VongDangDo(id, ViecQuanLySp.Video));
    }

    [Fact]
    public async Task XoaVongTuDong_QuaHopDongIAutoProductMan_XoaMoiVongCuaTaiKhoan()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        rig.DungSau = 2;
        await rig.Chay(id, ViecQuanLySp.DongBo);
        await rig.Chay(id, ViecQuanLySp.XoaNhap);

        IAutoProductMan auto = rig.Host;
        Assert.Equal(2, auto.XoaVongTuDong(id));
        Assert.Empty(rig.DocTep());
        Assert.Equal(0, auto.XoaVongTuDong(id));
    }

    [Fact]
    public void DanhSachDayDuFalse_16Tren38ShopDaXong_KhongXoaVong_LuotSauChayTiep22ShopConLai()
    {
        var thu = Path.Combine(Path.GetTempPath(), "xlds_vong_thieu_" + Guid.NewGuid().ToString("N"));
        var tep = Path.Combine(thu, VongTuDong.TenTep);
        try
        {
            var kho = new KhoVongTuDong(() => thu, _ => { });
            var baTamShop = Enumerable.Range(1, 38)
                .Select(i => new ShopListItem(i.ToString(), $"Shop {i}", $"s{i}"))
                .ToList();
            var muoiSauShop = baTamShop.Take(16).ToList();

            kho.BatDauVongMoi(9, ViecQuanLySp.Video, Rig.Gio0);
            foreach (var s in muoiSauShop)
                Assert.True(kho.GhiToiLuot(9, ViecQuanLySp.Video, s.LoginName, Rig.Gio0, s.ShopName, ok: true));

            // Lượt đọc thiếu (chỉ 16 shop trang 1, danhSachDayDu: false): không reset vòng ở đầu lượt.
            var chonThieu = VongTuDong.ChonVaGhiVong(kho, 9, ViecQuanLySp.Video, muoiSauShop, Rig.Gio0.AddMinutes(5), out var logDau, danhSachDayDu: false);
            Assert.False(chonThieu.VongMoi);
            Assert.Empty(chonThieu.Chay);
            Assert.Equal(16, chonThieu.SoBoQua);
            Assert.Contains("chưa đọc đủ các trang", logDau);
            Assert.True(File.Exists(tep));
            Assert.Equal(16, kho.Doc(9, ViecQuanLySp.Video)!.DaXong.Count);

            // Cuối lượt thiếu trang (không có lỗi dừng sớm): không xoá tu-dong-vong.json và không tăng SoLanDungKhongTien.
            var kqHetTrang1 = new KetQuaQuanLySp(Array.Empty<KetQuaQuanLySpMotShop>(), 0, false, null, null);
            var logCuoi = VongTuDong.KetThucLuot(kho, 9, ViecQuanLySp.Video, muoiSauShop, ketThuc: true, shopGayDung: null, daDanhDauThem: false, kq: kqHetTrang1, nguoiDungHuy: false, danhSachDayDu: false);
            Assert.Contains("chưa đọc đủ các trang", logCuoi);
            Assert.True(File.Exists(tep));
            var vongSau = new KhoVongTuDong(() => thu, _ => { }).Doc(9, ViecQuanLySp.Video);
            Assert.NotNull(vongSau);
            Assert.Equal(16, vongSau!.DaXong.Count);
            Assert.Equal(0, vongSau.SoLanDungKhongTien);

            // Nhưng nếu lượt thiếu trang thực sự dừng sớm do lỗi/captcha thì vẫn tăng SoLanDungKhongTien.
            var kqLoi = new KetQuaQuanLySp(Array.Empty<KetQuaQuanLySpMotShop>(), 0, false, "mất mạng", null);
            _ = VongTuDong.KetThucLuot(kho, 9, ViecQuanLySp.Video, muoiSauShop, ketThuc: false, shopGayDung: null, daDanhDauThem: false, kq: kqLoi, nguoiDungHuy: false, danhSachDayDu: false);
            Assert.Equal(1, kho.Doc(9, ViecQuanLySp.Video)!.SoLanDungKhongTien);

            // Lượt kế đọc đủ 38 shop (danhSachDayDu: true): chạy đúng 22 shop còn lại từ #17 đến #38.
            var chonDu = VongTuDong.ChonVaGhiVong(kho, 9, ViecQuanLySp.Video, baTamShop, Rig.Gio0.AddMinutes(10), out _, danhSachDayDu: true);
            Assert.False(chonDu.VongMoi);
            Assert.Equal(16, chonDu.SoBoQua);
            Assert.Equal(Enumerable.Range(17, 22).Select(i => $"s{i}").ToArray(), chonDu.Chay.Select(s => s.LoginName).ToArray());
        }
        finally
        {
            try { File.Delete(tep); } catch { }
            try { File.Delete(tep + ".tmp"); } catch { }
            try { if (Directory.Exists(thu)) Directory.Delete(thu, recursive: false); } catch { }
        }
    }

    [Fact]
    public void DanhSachDayDuFalse_DaXongTrang2Va3_DocThieuTrang1_GiuNguyenDaXongVaChayTrang1()
    {
        var thu = Path.Combine(Path.GetTempPath(), "xlds_vong_n1_" + Guid.NewGuid().ToString("N"));
        var tep = Path.Combine(thu, VongTuDong.TenTep);
        try
        {
            var kho = new KhoVongTuDong(() => thu, _ => { });
            var baTamShop = Enumerable.Range(1, 38).Select(Shop).ToList();
            var trang1 = baTamShop.Take(16).ToList();
            var trang23 = baTamShop.Skip(16).ToList();

            kho.BatDauVongMoi(9, ViecQuanLySp.Video, Rig.Gio0);
            foreach (var s in trang23)
                Assert.True(kho.GhiToiLuot(9, ViecQuanLySp.Video, s.LoginName, Rig.Gio0, s.ShopName, ok: true));

            var chon = VongTuDong.ChonVaGhiVong(kho, 9, ViecQuanLySp.Video, trang1, Rig.Gio0.AddMinutes(5), out var logDau, danhSachDayDu: false);
            Assert.False(chon.VongMoi);
            Assert.Equal(trang1.Select(s => s.LoginName).ToArray(), chon.Chay.Select(s => s.LoginName).ToArray());
            Assert.Contains("chưa đọc đủ các trang", logDau);
            Assert.Equal(trang23.Select(s => s.LoginName).OrderBy(x => x).ToArray(), kho.Doc(9, ViecQuanLySp.Video)!.DaXong.OrderBy(x => x).ToArray());

            foreach (var s in chon.Chay)
                Assert.True(kho.GhiToiLuot(9, ViecQuanLySp.Video, s.LoginName, Rig.Gio0.AddMinutes(6), s.ShopName, ok: true));
            Assert.Equal(38, kho.Doc(9, ViecQuanLySp.Video)!.DaXong.Count);
        }
        finally
        {
            try { File.Delete(tep); } catch { }
            try { File.Delete(tep + ".tmp"); } catch { }
            try { if (Directory.Exists(thu)) Directory.Delete(thu, recursive: false); } catch { }
        }
    }

    [Fact]
    public async Task MotTienTrinh_CompleteFalse_ChonShopRongLap3Lan_KhongTangSoLanDung_GiuNguyenVong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoan();
        var haiShop = new List<ShopListItem> { Shop(1), Shop(2) };
        rig.Shops = haiShop;
        var kho = rig.Host.KhoVongChoTest;
        kho.BatDauVongMoi(id, ViecQuanLySp.DongBo, Rig.Gio0);
        Assert.True(kho.GhiToiLuot(id, ViecQuanLySp.DongBo, "s1", Rig.Gio0, "Shop 1", ok: true));
        Assert.True(kho.GhiToiLuot(id, ViecQuanLySp.DongBo, "s2", Rig.Gio0, "Shop 2", ok: true));

        rig.Host.ThanQuanLySpTheoVong = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, chon, ct) =>
        {
            var kenh = new OrdersBridgeChannel(null);
            kenh.KhoiPhucShopListComplete(false);
            phien.DungChoTest(kenh, _ => null);
            var chay = chon!(haiShop);
            Assert.Empty(chay);
            return Task.FromResult(new KetQuaQuanLySp(Array.Empty<KetQuaQuanLySpMotShop>(), 0, false, null, "Danh sách shop cần chạy (sau khi chọn theo vòng) rỗng — không mở shop nào."));
        };

        for (var lan = 1; lan <= VongTuDong.NguongKetVong; lan++)
        {
            var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo, CancellationToken.None, null, soTienTrinh: 1);
            Assert.True(daChay, cau);
            Assert.Contains("chưa đọc đủ các trang", cau);
            var vong = rig.Host.VongDangDo(id, ViecQuanLySp.DongBo);
            Assert.NotNull(vong);
            Assert.Equal(0, vong!.SoLanDungKhongTien);
            Assert.Equal(["s1", "s2"], vong.DaXong.ToArray());
        }
    }
}
