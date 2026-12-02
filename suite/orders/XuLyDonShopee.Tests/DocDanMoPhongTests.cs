using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Services;
using Xunit.Abstractions;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>MÔ PHỎNG NGẪU NHIÊN nhiều ngày</b> của "Đồng bộ SP ĐỌC DẦN" trên DB thật + Hub giả mô phỏng đúng SQL (upsert / gone / first_seen / parts / MaxParts) + Seller Centre giả có phân trang.
/// Mỗi kịch bản: một shop vài chục → vài trăm SP; nhiều ngày × nhiều vòng; giữa các lượt ghé VÀ chen ngay trước mỗi request Shopee / mỗi thao tác Hub: thêm SP, xoá SP (qua Product Man: Hub gỡ cứng / đánh gone),
/// xoá thẳng trên Shopee, đổi trạng thái (live→nháp→ẩn…), xáo trang (chèn lên đầu), Product Man chốt xen; app tắt giữa MỌI bước (kể cả đúng lúc Hub đã nhận mà app chưa ghi DB — khôi phục DB từ ảnh chụp lúc đó),
/// Hub lỗi, 429 / 403, con trỏ hết hạn. Vòng sửa 3 (D1, D2, D4, D8): cắt cụt "GIỐNG NHAU trong cả một lượt ghé" (cả live lẫn nháp, kể cả hai lượt ghé liên tiếp cụt tăng dần — ca PbC_B) bên cạnh cắt độc lập từng request; Hub giả có ĐỘ TRỄ mạng
/// (mốc Hub tính lúc NHẬN, không bằng giờ app — ca PbC_C); SP mới đăng mang createdAt thật (SP đăng sau lúc lượt bắt đầu không tính là "id lạ"); thời gian MỖI request biến thiên (nghỉ 15–25 giây, request 1–14 giây, ngân sách lượt ghé 90–240 giây)
/// qua nhịp của runner thay vì cố định 6 giây. Vòng sửa 1 phần B (B8): sự kiện thế giới chen cả GIỮA CÁC THAO TÁC HUB (không còn cửa sổ "heCua"), Shopee giả xét <c>is_draft</c>, xáo thứ tự kiểu <c>recommend_v2</c>
/// (đẩy SP lên đầu / xáo một đoạn / SP mới đăng giữa lượt), SP xoá qua Product Man giữa lượt. Vòng sửa 2: request live bị cắt cụt KỂ CẢ trang đầu là sự kiện mặc định (C1) và đồng hồ app lệch Hub ±10 phút (C2). BẤT BIẾN:
/// <list type="number">
/// <item>SP ĐANG BÁN THẬT (live / nháp) KHÔNG BAO GIỜ bị Hub đánh dấu "không còn" bởi lượt của ta.</item>
/// <item>SP người dùng đã xoá (Hub gone / gỡ cứng) KHÔNG BAO GIỜ được ta làm sống lại — kể cả phần TẠM đẩy sau khi xoá (<c>observedAt</c> của Hub bỏ qua): cửa sổ hở trước đây (xoá giữa lúc đọc và lúc đẩy) nay phải bằng 0.</item>
/// <item>KHÔNG chốt khi lượt đọc thiếu quá ngưỡng: lúc lệnh chốt có hiệu lực, số SP ổn định (có trước khi lượt bắt đầu, còn nguyên trên Shopee) mà lượt chưa đẩy lần nào ≤ max(5, 0,5% số SP) + số SP bị xoá trong lượt.</item>
/// </list>
/// Số kịch bản mặc định nhỏ (chạy trong vài giây); đặt biến môi trường <c>XULY_MOPHONG_SO</c> để chạy dày (báo cáo dùng 600).
/// </summary>
public class DocDanMoPhongTests
{
    private readonly ITestOutputHelper _out;

    public DocDanMoPhongTests(ITestOutputHelper o) => _out = o;

    private sealed class ThongKe
    {
        public int ApiHong, KichBan, LuotGhe, Chet, ChetGiuaHub, HubLoi, Chan429, ConTro, SuKien, PmChotXen, NguoiDungXoa, XoaThang, DoiTab, XaoTrang, LuotXongCuoiCung, SpGone;
        public readonly List<string> ViPhamGone = new();
        public readonly List<string> ViPhamSongLaiChat = new();
        public readonly List<string> CuaSoHo = new();
        public readonly List<string> Khac = new();
        public int ChotThanhCong, DocLai, LuotBoVoThieu, CatTrangDau, XacNhanDat, LechDongHoPhutLonNhat, CatCaLuotGhe, CatCapLuotGhe, SpMoiDang, RequestTrongGhe;
    }

    private static string Chuan(string s) => s.Length > 400 ? s[..400] : s;

    private async Task ChayKichBan(int seed, ThongKe tk)
    {
        var rng = new Random(seed);
        var rngGio = new Random(seed * 17 + 5);   // RNG RIÊNG cho thời gian từng việc / ngân sách lượt ghé (D8)
        using var k = new GheKit();
        const string Shop = "shop-a";
        var sh = k.Shopee;
        var proxId = 100L;
        var daXoaBoiNguoiDung = new Dictionary<long, DateTime>();
        var khePhat = new HashSet<long>();   // SP đã từng bị 'nhiễu một lần' (mỗi SP nhiễu tối đa MỘT lần)

        // ── thế giới ban đầu ──
        var soLive = rng.Next(30, 260);
        var soDraft = rng.Next(0, 60);
        for (var i = 0; i < soLive; i++) { sh.Them(++proxId); }
        for (var i = 0; i < soDraft; i++) { sh.Them(++proxId, "draft"); }
        for (var i = 0; i < rng.Next(0, 6); i++) { sh.Them(++proxId, "hidden"); }
        sh.Co = new[] { 12, 24, 48 }[rng.Next(3)];
        k.Shops(true, Shop);
        // Vòng sửa 2, C2: đồng hồ máy app lệch Hub / Shopee giả ±10 phút (mốc gửi Hub là TUỔI nên lệch không được gây vi phạm nào).
        var lechPhut = new Random(seed * 7919 + 17).Next(-10, 11);   // RNG RIÊNG: không làm lệch dãy bốc của `rng` chính (cùng seed ⇒ cùng thế giới như trước, ví dụ seed 243 của phản biện)
        k.LechDongHoApp = TimeSpan.FromMinutes(lechPhut);
        tk.LechDongHoPhutLonNhat = Math.Max(tk.LechDongHoPhutLonNhat, Math.Abs(lechPhut));
        k.Sv.Settings.SetSpTrangMoiLuot(rng.Next(1, 6));
        if (rng.NextDouble() < 0.7) { k.Hub.ProductManChot(sh.ShopId, sh); k.Dh.Tien(TimeSpan.FromHours(rng.Next(1, 50))); }   // Hub đã có dữ liệu từ Product Man

        k.Hub.DangBanThat = id => sh.LaLiveHoacNhap(id);
        k.Hub.NguoiDungDaXoaLuc = id => daXoaBoiNguoiDung.TryGetValue(id, out var l) ? l : null;

        var suKienBat = true;

        void SuKien()
        {
            if (!suKienBat) { return; }
            tk.SuKien++;
            var x = rng.NextDouble();
            var live = sh.Live;
            if (x < 0.20) { sh.Them(++proxId, "live", len_dau: true, moiDang: true); tk.XaoTrang++; tk.SpMoiDang++; }       // SP VỪA ĐĂNG lên ĐẦU danh sách ⇒ trang xáo (createdAt = lúc này — D4)
            else if (x < 0.27) { sh.Them(++proxId, "live", moiDang: true); tk.SpMoiDang++; }
            else if (x < 0.34) { sh.Them(++proxId, "draft", moiDang: true); tk.SpMoiDang++; }
            else if (x < 0.44 && live.Count > 0)
            {
                var sp = live[rng.Next(live.Count)];                                                                      // người dùng xoá qua Product Man (CHỈ SP Hub đang giữ — Product Man không xoá được SP Hub không có)
                sh.Xoa(sp.Id);
                var xoaLuc = k.Dh.Now;
                if (k.Hub.NguoiDungXoa(sh.ShopId, sp.Id, goCung: rng.NextDouble() < 0.5)) { daXoaBoiNguoiDung[sp.Id] = xoaLuc; }
                tk.NguoiDungXoa++;
            }
            else if (x < 0.54 && live.Count > 0) { sh.Xoa(live[rng.Next(live.Count)].Id); tk.XoaThang++; }                // xoá thẳng trên Shopee, Hub vẫn giữ
            else if (x < 0.58 && live.Count > 0)                                                                           // live → nháp
            {
                var sp = live[rng.Next(live.Count)]; live.Remove(sp); sh.Draft.Add(sp); sp.Tab = "draft"; sp.VaoLuc = k.Dh.Now; tk.DoiTab++;
            }
            else if (x < 0.62 && live.Count > 0)                                                                           // live → ẩn (tab không quét)
            {
                var sp = live[rng.Next(live.Count)]; live.Remove(sp); sh.An.Add(sp); sp.Tab = "hidden"; sp.VaoLuc = k.Dh.Now; tk.DoiTab++;
            }
            else if (x < 0.66 && sh.Draft.Count > 0)                                                                       // đăng nháp → live (lên đầu)
            {
                var sp = sh.Draft[rng.Next(sh.Draft.Count)]; sh.Draft.Remove(sp); live.Insert(0, sp); sp.Tab = "live"; sp.VaoLuc = k.Dh.Now; tk.DoiTab++; tk.XaoTrang++;
            }
            else if (x < 0.70 && sh.An.Count > 0)                                                                          // ẩn → live
            {
                var sp = sh.An[rng.Next(sh.An.Count)]; sh.An.Remove(sp); live.Add(sp); sp.Tab = "live"; sp.VaoLuc = k.Dh.Now; tk.DoiTab++;
            }
            else if (x < 0.80 && live.Count > 3)                                                                           // đẩy một SP lên đầu (Shopee xếp theo "recommend")
            {
                var sp = live[rng.Next(live.Count)]; live.Remove(sp); live.Insert(0, sp); tk.XaoTrang++;
            }
            else if (x < 0.83) { k.Hub.ProductManChot(sh.ShopId, sh); tk.PmChotXen++; }
            else if (x < 0.90 && live.Count > 6)                                                                           // recommend_v2 xáo một đoạn: đảo ngẫu nhiên một đoạn liền (SP có thể nhảy qua con trỏ)
            {
                var dau = rng.Next(0, live.Count - 4); var dai = rng.Next(3, Math.Min(40, live.Count - dau) + 1);
                var doan = live.GetRange(dau, dai).OrderBy(_ => rng.Next()).ToList();
                live.RemoveRange(dau, dai); live.InsertRange(dau, doan); tk.XaoTrang++;
            }
        }

        sh.TruocYeuCau = _ => { if (rng.NextDouble() < 0.06) { SuKien(); } };
        // Vòng sửa 2, C1: cắt cụt TRANG ĐẦU là sự kiện MẶC ĐỊNH (không còn cờ môi trường tắt nó): total khớp số cụt nên một lần đọc không thể biết — chỉ pha XÁC NHẬN (đọc lại trang 1 ở lượt ghé sau) lộ ra được.
        // GIỚI HẠN ĐÃ BIẾT: Shopee cắt trang 1 y hệt ở MỌI lần đọc thì không phát hiện được (ở đây mỗi lần cắt bốc cỡ cắt khác nhau và xác suất hai lần cắt liền nhau chỉ ~0,04%).
        var daCatTrangDau = 0;
        // Vòng sửa 3 (D1): cắt cụt GIỐNG NHAU trong CẢ MỘT LƯỢT GHÉ (mọi request live — và nháp — của lượt ghé thấy cùng một số SP đầu danh sách), không chỉ cắt độc lập từng request. RNG RIÊNG (không làm lệch dãy bốc của `rng`).
        // Ba kiểu: không cắt; cắt MỘT lượt ghé; cắt HAI lượt ghé liên tiếp với cỡ cắt lượt sau LỚN HƠN lượt trước (ca PbC_B: xác nhận ở lượt ghé sau thấy thiếu ⇒ đọc lại ngay ⇒ vẫn cụt ⇒ xác nhận lần nữa trong cùng lượt ghé).
        // Sau mỗi lần cắt luôn có ít nhất một lượt ghé SẠCH: Shopee cắt trang 1 y hệt ở hai lượt ghé liên tiếp (hoặc cắt LỚN dần rồi nhỏ lại) thì không phát hiện được — giới hạn đã biết, ghi ở C1, không phải thứ mô phỏng này đòi bắt.
        var rngCat = new Random(seed * 131 + 3);
        int? catLiveGhe = null, catNhapGhe = null;
        var cheDoCatGhe = 0;      // 0 sạch · 1 cụt một lượt ghé · 2 cụt lượt ghé thứ nhất của một cặp · 3 cụt lượt ghé thứ hai của cặp (cỡ cắt lớn hơn)
        // Vòng sửa 4 (E1): KHÔNG còn giới hạn "mỗi lượt đọc tối đa một đợt cắt" — đợt cắt có thể rơi vào trang đầu, trang cuối và trang xác nhận của CÙNG MỘT lượt đọc (ca seed 162 / 401 của phản biện vòng 3);
        // total của các trang GIỮA (không cắt) là thứ lộ ra, nên pha đọc phải giữ total LỚN NHẤT của mọi trang chứ không chỉ trang đầu / trang cuối.
        var catLiveTruoc = 0;
        var catNhapTruoc = 0;
        void ChonCatTheoLuotGhe()
        {
            var truoc = cheDoCatGhe;
            cheDoCatGhe = truoc is 1 or 3 ? 0 : truoc == 2 ? 3 : (rngCat.NextDouble() < 0.12 ? (rngCat.NextDouble() < 0.5 ? 1 : 2) : 0);
            catLiveGhe = null; catNhapGhe = null;
            if (cheDoCatGhe == 0) { return; }
            var nLive = sh.Live.Count; var nNhap = sh.Draft.Count;
            if (nLive > 20)
            {
                var c = cheDoCatGhe == 3 ? catLiveTruoc + rngCat.Next(8, 30) : rngCat.Next(5, nLive - 2);
                if (c < nLive - 2) { catLiveGhe = c; catLiveTruoc = c; }
            }

            if (nNhap > 20)
            {
                var c = cheDoCatGhe == 3 ? catNhapTruoc + rngCat.Next(8, 30) : rngCat.Next(5, nNhap - 2);
                if (c < nNhap - 2) { catNhapGhe = c; catNhapTruoc = c; }
            }

            if (catLiveGhe is not null || catNhapGhe is not null) { if (cheDoCatGhe == 3) { tk.CatCapLuotGhe++; } else { tk.CatCaLuotGhe++; } }
        }

        sh.CatDuoiLive = (laTrangDau, n) =>
        {
            if (catLiveGhe is { } cg && n > cg + 2) { if (laTrangDau) { tk.CatTrangDau++; daCatTrangDau++; } return cg; }
            if (n <= 20 || rng.NextDouble() >= 0.02) { return null; }
            if (laTrangDau) { daCatTrangDau++; tk.CatTrangDau++; }
            return rng.Next(5, n - 2);
        };   // ca A + C1: một request live thấy danh sách CỤT (rồi lại đầy đủ) — KỂ CẢ request trang đầu; D1: hoặc cụt giống nhau trong cả lượt ghé
        sh.CatDuoiNhap = (_, n) => catNhapGhe is { } cn && n > cn + 2 ? cn : null;
        k.Hub.TruocThaoTac = _ => { if (rng.NextDouble() < 0.05) { SuKien(); } };   // chen giữa MỌI thao tác Hub (sellers / sync / products / chot) — không còn cửa sổ "heCua"

        // Bất biến 3: lúc lệnh chốt có hiệu lực, lượt đọc không được thiếu quá ngưỡng so với SP ổn định trên Shopee.
        k.Hub.TruocKhiChotCoHieuLuc = (shopId, yc, asOf) =>
        {
            tk.ChotThanhCong++;
            var daDay = k.Hub.Upsert.Where(u => u.ShopId == shopId && !u.SyncId.StartsWith("pm", StringComparison.Ordinal) && u.Luc >= asOf).Select(u => u.ItemId).ToHashSet();
            var oDinh = sh.Live.Concat(sh.Draft).Where(s => s.VaoLuc < asOf).ToList();
            var thieu = oDinh.Count(s => !daDay.Contains(s.Id));
            var tong = sh.Live.Count + sh.Draft.Count;
            var xoaTrongLuot = sh.DaXoa.Count(d => d.Luc >= asOf);
            var tran = Math.Max(5, tong * 0.005) + xoaTrongLuot + 1;   // +1: lệch làm tròn / SP đang chen giữa hai thao tác
            if (thieu > tran)
            {
                var hubGiu = oDinh.Where(s => !daDay.Contains(s.Id)).Count(s => k.Hub.Dong(shopId, s.Id) is { GoneAt: null });
                tk.Khac.Add($"[seed {seed}] CHỐT khi lượt đọc THIẾU: {thieu}/{oDinh.Count} SP ổn định chưa đẩy (trần {tran:0.#}; tổng {tong}, xoá trong lượt {xoaTrongLuot}; trong số chưa đẩy Hub đang giữ {hubGiu}; đã cắt trang đầu {daCatTrangDau} lần)");
                if (Environment.GetEnvironmentVariable("XULY_MOPHONG_CHANDOAN") == "1")
                {
                    string[] cuoi; lock (k.Logs) { var dau = k.Logs.FindLastIndex(l => l.Contains("BẮT ĐẦU lượt đọc dần", StringComparison.Ordinal)); cuoi = k.Logs.Skip(Math.Max(0, dau)).Where(l => !l.Contains("kiểm SP", StringComparison.Ordinal) && !l.Contains("tab đang đứng", StringComparison.Ordinal)).TakeLast(120).ToArray(); }
                    tk.Khac.Add($"[chẩn đoán seed {seed}] log gần nhất:" + Environment.NewLine + string.Join(Environment.NewLine, cuoi));
                }
            }
        };

        var soNgay = rng.Next(6, 28);
        var nuoc = 0;
        for (var ngay = 0; ngay < soNgay; ngay++)
        {
            var soVong = rng.Next(2, 8);
            for (var vongIdx = 0; vongIdx < soVong; vongIdx++)
            {
                k.Dh.Tien(TimeSpan.FromMinutes(rng.Next(20, 300)));
                for (var e = rng.Next(0, 4); e > 0; e--) { SuKien(); }          // thế giới đổi giữa hai vòng
                if (rng.NextDouble() < 0.10) { k.Sv.Results.DatYeuCauDongBoSp(k.Acc, "M" + ++nuoc); }
                if (rng.NextDouble() < 0.12) { k.KhoiDongLai(); }                // tắt/mở app giữa hai vòng

                // lỗi của vòng này
                sh.CheDo = "ok"; sh.HanCursor = rng.NextDouble() < 0.06 ? TimeSpan.FromMinutes(rng.Next(1, 120)) : null;
                var x = rng.NextDouble();
                if (x < 0.03) { sh.CheDo = "429"; tk.Chan429++; }
                else if (x < 0.04) { sh.CheDo = "403"; tk.Chan429++; }
                // get_product_info hỏng kiểu "nói dối": (a) cả vòng trả false cho MỌI SP (API hỏng — đối chứng phải bắt được); (b) trả false ĐÚNG MỘT lần cho một SP đang bán thật (nhiễu thoáng qua — một lần 'không còn' chưa đủ kết luận).
                var apiHongVong = rng.NextDouble() < 0.08;
                if (apiHongVong) { tk.ApiHong++; }
                sh.GhiDeKiem = id => apiHongVong ? false : (khePhat.Add(id) && rng.NextDouble() < 0.25 ? false : null);
                if (sh.HanCursor is not null) { tk.ConTro++; }
                k.Hub.Loi = rng.NextDouble() < 0.07 ? (op, n) => op == "sync" && n % 3 == 0 || op == "products" && n % 5 == 0 || op == "sellers" && n % 4 == 0 : null;
                if (k.Hub.Loi is not null) { tk.HubLoi++; }
                k.Hub.LoiLaTuChoiRieng = rng.NextDouble() < 0.3;

                // app chết
                var chetBuoc = -1;
                var chetHub = -1;
                var kieuChet = rng.NextDouble();
                if (kieuChet < 0.07) { chetBuoc = rng.Next(0, 14); }
                else if (kieuChet < 0.15) { chetHub = rng.Next(1, 7); }
                var demHub = 0;
                if (chetHub > 0)
                {
                    k.Hub.SauThaoTac = _ => { if (++demHub == chetHub) { k.ChupDb(); k.Hub.DongBang = true; } };
                }

                var v = k.Vong(seed: rng.Next());
                bool mo;
                ChonCatTheoLuotGhe();
                try
                {
                    // D8: thời gian MỖI việc biến thiên như runner thật (nghỉ 15–25 giây TRƯỚC mỗi việc, request tốn 1–14 giây — có lúc nhanh hơn, có lúc chậm hơn ước lượng 6 giây của cổng ngân sách) và ngân sách lượt ghé khác nhau
                    // (90 / 150 / 150 / 240 giây — 90 giây không đủ cho pha kiểm nên ở lượt này pha đối chiếu phải đợi lượt ghé rộng hơn). Bốc bằng RNG RIÊNG nên không đổi thế giới của seed.
                    var nganSach = new[] { 90, 150, 150, 240 }[rngGio.Next(4)];
                    var r = await k.ChayGhe(v, Shop, nganSach: TimeSpan.FromSeconds(nganSach), chetSauBuoc: chetBuoc, suaShopCuoi: rng.NextDouble() < 0.03 ? sc => new KetQuaDocShop(true, null, null, 999, "shop-khac") : null,
                        nghiRunner: () => TimeSpan.FromMilliseconds(rngGio.Next(15_000, 25_001)), thoiGianRequest: () => TimeSpan.FromMilliseconds(rngGio.Next(1_000, 14_001)));
                    mo = r.Mo;
                    tk.LuotGhe += mo ? 1 : 0;
                    tk.RequestTrongGhe += r.SoViec;
                }
                catch (OperationCanceledException) { mo = true; }

                if (chetHub > 0 && k.Hub.DongBang)
                {
                    tk.ChetGiuaHub++;
                    k.Hub.DongBang = false;
                    k.KhoiDongLaiTuAnh();
                }
                else if (chetBuoc >= 0 && v.CoLuotDangMo)
                {
                    tk.Chet++;
                    k.KhoiDongLai();             // bỏ vong cũ (không đóng lượt) — như tiến trình chết
                }
                else if (!v.CoLuotDangMo) { v.KetThucVong(); }

                k.Hub.SauThaoTac = null;
                _ = mo;
                sh.CheDo = "ok"; sh.HanCursor = null; k.Hub.Loi = null;
            }
        }

        // ── Giai đoạn yên tĩnh: không sự kiện, không lỗi, tới khi lượt xong (nếu còn) ──
        suKienBat = false;
        sh.TruocYeuCau = null; k.Hub.TruocThaoTac = null; k.Hub.Loi = null; sh.CheDo = "ok"; sh.HanCursor = null; sh.GhiDeKiem = null; catLiveGhe = null; catNhapGhe = null; sh.CatDuoiLive = null; sh.CatDuoiNhap = null;
        k.Sv.Results.XoaMocThuDongBoSp(k.Acc, Shop);
        var tienDoTruoc = k.TienDo(Shop);
        var xong = false;
        for (var i = 0; i < 120 && !xong; i++)
        {
            k.Dh.Tien(TimeSpan.FromHours(3));
            var truoc = k.D(Shop).SpSyncAt;
            var vq = k.Vong(seed: 9000 + i);
            await k.ChayGhe(vq, Shop);
            vq.KetThucVong();
            xong = k.TienDo(Shop) is null && k.D(Shop).SpSyncAt != truoc;
            if (k.TienDo(Shop) is null && k.D(Shop).SpSyncAt is not null && k.D(Shop).SpSyncLoi is null && i > 3) { xong = true; }
        }

        if (xong) { tk.LuotXongCuoiCung++; }
        _ = tienDoTruoc;
        tk.SpGone += k.Hub.Gone.Count(g => !g.SyncId.StartsWith("pm", StringComparison.Ordinal));

        // Chẩn đoán: với mỗi vi phạm, in LỊCH SỬ upsert / gone của SP đó trên Hub giả (khi bật XULY_MOPHONG_CHANDOAN=1).
        if (Environment.GetEnvironmentVariable("XULY_MOPHONG_CHANDOAN") == "1")
        {
            foreach (var vp in k.Hub.ViPhamSongLaiChat.Concat(k.Hub.CuaSoHo).Take(6))
            {
                var m = System.Text.RegularExpressions.Regex.Match(vp, @"item (\d+)");
                if (!m.Success) { continue; }
                var id = long.Parse(m.Groups[1].Value);
                tk.Khac.Add($"[chẩn đoán seed {seed}] {vp} ⇒ upsert: " + string.Join(" | ", k.Hub.Upsert.Where(u => u.ItemId == id).Select(u => $"{u.Luc:HH:mm:ss} {(u.Final ? "F" : "p")} {u.SyncId[..6]}"))
                    + " ⇒ gone: " + string.Join(" | ", k.Hub.Gone.Where(g => g.ItemId == id).Select(g => $"{g.Luc:HH:mm:ss} {g.SyncId[..Math.Min(6, g.SyncId.Length)]}")));
            }
        }

        tk.ViPhamGone.AddRange(k.Hub.ViPhamGone.Select(x => $"[seed {seed}] {x}"));
        tk.ViPhamSongLaiChat.AddRange(k.Hub.ViPhamSongLaiChat.Select(x => $"[seed {seed}] {x}"));
        tk.CuaSoHo.AddRange(k.Hub.CuaSoHo.Select(x => $"[seed {seed}] {x}"));
        tk.DocLai += k.Logs.Count(l => l.Contains("ĐỌC LẠI danh sách", StringComparison.Ordinal));
        tk.LuotBoVoThieu += k.Logs.Count(l => l.Contains("BỎ lượt, KHÔNG chốt", StringComparison.Ordinal));
        tk.XacNhanDat += k.Logs.Count(l => l.Contains("ĐẠT (trang 1 đọc lại", StringComparison.Ordinal));
        tk.KichBan++;
    }

    /// <summary>
    /// <b>BẤT BIẾN TIẾN TRIỂN</b> (vòng sửa 3, D4): shop 300 SP (+ 30 nháp), K = 3, 3 lượt ghé mỗi ngày, mỗi lượt ghé có 2 SP mới đăng (một ở ĐẦU và một ở CUỐI danh sách live) ⇒ lượt đọc PHẢI chốt được trong hạn tổng của pha đọc
    /// (<see cref="DocDanSp.HanTongLuotDocDanNgay"/> ngày), không lượt nào bị bỏ vì "thiếu" và chốt đúng MỘT lần. Thời gian mỗi việc biến thiên như runner thật (D8). Chạy cả khi thế giới còn cắt cụt giống nhau ở một lượt ghé thỉnh thoảng (D1).
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task MoPhong_BatBienTienTrien_Shop300_K3_BaLuotGheMoiNgay_HaiSpMoiMoiLuotGhe_PhaiChotTrongHan(int seed, bool coCatCut)
    {
        var rng = new Random(seed);
        using var k = new GheKit();
        const string Shop = "shop-a";
        var sh = k.Shopee;
        for (var i = 1; i <= 300; i++) { sh.Them(i); }
        for (var i = 1; i <= 30; i++) { sh.Them(100_000 + i, "draft"); }
        k.Shops(true, Shop);
        k.Sv.Settings.SetSpTrangMoiLuot(3);
        var cat = false;
        if (coCatCut) { sh.CatDuoiLive = (_, n) => cat && n > 22 ? 20 : null; }
        var id = 500_000L;
        var ngayXong = -1;
        for (var i = 0; i < DocDanSp.HanTongLuotDocDanNgay * 3 && ngayXong < 0; i++)
        {
            k.Dh.Tien(TimeSpan.FromHours(8) + TimeSpan.FromMinutes(rng.Next(-30, 31)));
            sh.Them(++id, "live", len_dau: true, moiDang: true);
            sh.Them(++id, "live", moiDang: true);
            cat = coCatCut && i == 5;                                                                     // MỘT lượt ghé (đầu lượt đọc) thấy danh sách cụt giống nhau ở mọi request; sau đó luôn sạch
            var v = k.Vong(seed: i);
            var truoc = k.D(Shop).SpSyncAt;
            await k.ChayGhe(v, Shop, nghiRunner: () => TimeSpan.FromMilliseconds(rng.Next(15_000, 25_001)), thoiGianRequest: () => TimeSpan.FromMilliseconds(rng.Next(1_000, 14_001)));
            v.KetThucVong();
            if (k.D(Shop).SpSyncAt != truoc) { ngayXong = i / 3; }
        }

        Assert.True(ngayXong is >= 0 and < DocDanSp.HanTongLuotDocDanNgay, $"seed {seed}: ngayXong={ngayXong}; lỗi={k.D(Shop).SpSyncLoi}; pha={k.TienDo(Shop)?.Pha}");
        Assert.Equal(0, k.Logs.Count(l => l.Contains("BỎ lượt, KHÔNG chốt", StringComparison.Ordinal)));
        Assert.Single(k.Hub.Chot);
    }

    [Fact]
    public async Task MoPhong_NhieuNgayNgauNhien_KhongBaoGioGoneSpDangBan_KhongBaoGioSongLaiSpDaXoa()
    {
        var soKichBan = int.TryParse(Environment.GetEnvironmentVariable("XULY_MOPHONG_SO"), out var n) && n > 0 ? n : 6;
        var tk = new ThongKe();
        var seedDon = int.TryParse(Environment.GetEnvironmentVariable("XULY_MOPHONG_SEED"), out var sd) && sd > 0 ? sd : 0;
        for (var seed = seedDon > 0 ? seedDon : 1; seed <= (seedDon > 0 ? seedDon : soKichBan); seed++)
        {
            try { await ChayKichBan(seed, tk); }
            catch (Exception ex) { tk.Khac.Add($"[seed {seed}] NGOẠI LỆ: {ex.GetType().Name}: {Chuan(ex.Message)} @ {Chuan(ex.StackTrace ?? string.Empty)}"); }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"MÔ PHỎNG: {tk.KichBan}/{soKichBan} kịch bản, {tk.LuotGhe} lượt ghé, {tk.SuKien} sự kiện thế giới (xoá qua PM {tk.NguoiDungXoa}, xoá thẳng {tk.XoaThang}, đổi tab {tk.DoiTab}, xáo trang {tk.XaoTrang}, PM chốt xen {tk.PmChotXen}), "
                      + $"app chết giữa bước {tk.Chet}, chết đúng lúc Hub đã nhận {tk.ChetGiuaHub}, vòng Hub lỗi {tk.HubLoi}, vòng 429/403 {tk.Chan429}, vòng con trỏ hết hạn {tk.ConTro}, vòng get_product_info nói dối {tk.ApiHong}; "
                      + $"kịch bản có lượt đọc kết thúc ở giai đoạn yên tĩnh {tk.LuotXongCuoiCung}; SP bị Hub đánh gone bởi ta {tk.SpGone}; lệnh chốt có hiệu lực {tk.ChotThanhCong}; lần đọc lại danh sách vì thiếu {tk.DocLai}; lượt bỏ vì đọc thiếu hai lần {tk.LuotBoVoThieu}; request trang 1 bị cắt cụt {tk.CatTrangDau}; lần XÁC NHẬN trang 1 đạt {tk.XacNhanDat}; lượt ghé cụt cả lượt {tk.CatCaLuotGhe} (cặp liên tiếp {tk.CatCapLuotGhe}); SP mới đăng {tk.SpMoiDang}; việc trong lượt ghé {tk.RequestTrongGhe}; lệch đồng hồ app lớn nhất ±{tk.LechDongHoPhutLonNhat} phút.");
        sb.AppendLine($"VI PHẠM gone SP đang bán: {tk.ViPhamGone.Count}; VI PHẠM sống lại SP đã xoá: {tk.ViPhamSongLaiChat.Count}; cửa sổ hở cũ (phải bằng 0 nhờ observedAt): {tk.CuaSoHo.Count}; ngoại lệ / chốt khi thiếu: {tk.Khac.Count}.");
        foreach (var v in tk.ViPhamGone.Take(5)) { sb.AppendLine("  GONE: " + v); }
        foreach (var v in tk.ViPhamSongLaiChat.Take(5)) { sb.AppendLine("  SỐNG LẠI: " + v); }
        foreach (var v in tk.Khac.Take(5)) { sb.AppendLine("  KHÁC: " + v); }
        _out.WriteLine(sb.ToString());
        Console.WriteLine(sb.ToString());
        Assert.True(tk.ViPhamGone.Count == 0 && tk.ViPhamSongLaiChat.Count == 0 && tk.Khac.Count == 0 && tk.CuaSoHo.Count == 0, sb.ToString());
        Assert.True(tk.KichBan == (seedDon > 0 ? 1 : soKichBan));
    }
}
