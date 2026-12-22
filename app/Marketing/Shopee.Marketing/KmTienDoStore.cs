using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing;

/// <summary>
/// Kho lưu bền tiến độ shop đã xong của các lượt KM / Combo / Flash Sale (<c>km-tien-do.json</c> trong
/// <see cref="IMarketingServices.ThuMucTrangThai"/>; <c>null</c> ⇒ chỉ giữ trong bộ nhớ cho test).
/// <para>Giúp lượt KM / Combo / Flash có 40–60 shop bị ngắt dở (captcha, bấm Dừng, khởi động lại app) chạy tiếp
/// từ các shop chưa xong ở lượt kế, và tự xoá khi chu kỳ / ngày hoàn tất.</para>
/// </summary>
internal sealed class KmTienDoStore
{
    private const string TenTep = "km-tien-do.json";

    private sealed class MucKmCombo
    {
        public long AccountId { get; set; }
        public LoaiChuongTrinh Loai { get; set; }
        public List<string> DaXong { get; set; } = new();
    }

    private sealed class MucFlash
    {
        public long AccountId { get; set; }
        public string NgayDich { get; set; } = "";
        public List<string> DaXong { get; set; } = new();
        public int SoShopTungThay { get; set; }
    }

    private sealed class TepDuLieu
    {
        public List<MucKmCombo> KmCombo { get; set; } = new();
        public List<MucFlash> Flash { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };
    private readonly object _lock = new();
    private readonly Func<string?> _thuMuc;
    private readonly Action<string>? _log;

    private bool _daNap;
    private readonly Dictionary<(long AccountId, LoaiChuongTrinh Loai), HashSet<string>> _kmCombo = new();
    private readonly Dictionary<(long AccountId, DateOnly NgayDich), HashSet<string>> _flash = new();
    private readonly Dictionary<(long AccountId, DateOnly NgayDich), int> _flashSoShop = new();

    public KmTienDoStore(Func<string?> thuMuc, Action<string>? log = null)
    {
        _thuMuc = thuMuc;
        _log = log;
    }

    public HashSet<string> LayTapXongKmCombo(long accountId, LoaiChuongTrinh loai)
    {
        lock (_lock)
        {
            NapNeuChua();
            return _kmCombo.TryGetValue((accountId, loai), out var tap)
                ? new HashSet<string>(tap, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void GhiThemXongKmCombo(long accountId, LoaiChuongTrinh loai, IEnumerable<string> khoaMoi)
    {
        lock (_lock)
        {
            NapNeuChua();
            var key = (accountId, loai);
            if (!_kmCombo.TryGetValue(key, out var tap))
            {
                tap = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _kmCombo[key] = tap;
            }
            var doi = false;
            foreach (var k in khoaMoi)
            {
                if (!string.IsNullOrWhiteSpace(k) && tap.Add(k.Trim())) { doi = true; }
            }
            if (doi) { LuuLocked(); }
        }
    }

    public void XoaKmCombo(long accountId, LoaiChuongTrinh loai)
    {
        lock (_lock)
        {
            NapNeuChua();
            if (_kmCombo.Remove((accountId, loai))) { LuuLocked(); }
        }
    }

    public HashSet<string> LayTapXongFlash(long accountId, DateOnly ngayDich)
    {
        lock (_lock)
        {
            NapNeuChua();
            return _flash.TryGetValue((accountId, ngayDich), out var tap)
                ? new HashSet<string>(tap, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void GhiThemXongFlash(long accountId, DateOnly ngayDich, IEnumerable<string> khoaMoi)
    {
        lock (_lock)
        {
            NapNeuChua();
            var key = (accountId, ngayDich);
            if (!_flash.TryGetValue(key, out var tap))
            {
                tap = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _flash[key] = tap;
            }
            var doi = false;
            foreach (var k in khoaMoi)
            {
                if (!string.IsNullOrWhiteSpace(k) && tap.Add(k.Trim())) { doi = true; }
            }
            if (doi) { LuuLocked(); }
        }
    }

    public int LaySoShopTungThayFlash(long accountId, DateOnly ngayDich)
    {
        lock (_lock)
        {
            NapNeuChua();
            return _flashSoShop.TryGetValue((accountId, ngayDich), out var n) ? n : 0;
        }
    }

    public void GhiSoShopThayFlash(long accountId, DateOnly ngayDich, int soShop)
    {
        if (soShop <= 0) { return; }
        lock (_lock)
        {
            NapNeuChua();
            var key = (accountId, ngayDich);
            if (!_flashSoShop.TryGetValue(key, out var cu) || soShop > cu)
            {
                _flashSoShop[key] = soShop;
                LuuLocked();
            }
        }
    }

    public void DonFlashTruocNgay(DateOnly nguong)
    {
        lock (_lock)
        {
            NapNeuChua();
            var doi = false;
            foreach (var k in _flash.Keys.Where(k => k.NgayDich < nguong).ToList())
            {
                _flash.Remove(k);
                doi = true;
            }
            foreach (var k in _flashSoShop.Keys.Where(k => k.NgayDich < nguong).ToList())
            {
                _flashSoShop.Remove(k);
                doi = true;
            }
            if (doi) { LuuLocked(); }
        }
    }

    public void XoaTaiKhoan(long accountId)
    {
        lock (_lock)
        {
            NapNeuChua();
            var doi = false;
            foreach (var k in _kmCombo.Keys.Where(k => k.AccountId == accountId).ToList())
            {
                _kmCombo.Remove(k);
                doi = true;
            }
            foreach (var k in _flash.Keys.Where(k => k.AccountId == accountId).ToList())
            {
                _flash.Remove(k);
                doi = true;
            }
            foreach (var k in _flashSoShop.Keys.Where(k => k.AccountId == accountId).ToList())
            {
                _flashSoShop.Remove(k);
                doi = true;
            }
            if (doi) { LuuLocked(); }
        }
    }

    private string? DuongDan()
    {
        var dir = _thuMuc();
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, TenTep);
    }

    private void NapNeuChua()
    {
        if (_daNap) { return; }
        _daNap = true;
        var path = DuongDan();
        if (path is null || !File.Exists(path)) { return; }
        try
        {
            var json = File.ReadAllText(path);
            var data = JsonSerializer.Deserialize<TepDuLieu>(json, JsonOpts);
            if (data is null) { return; }

            foreach (var m in data.KmCombo)
            {
                var tap = new HashSet<string>(m.DaXong.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
                if (tap.Count > 0) { _kmCombo[(m.AccountId, m.Loai)] = tap; }
            }
            foreach (var f in data.Flash)
            {
                if (!DateOnly.TryParseExact(f.NgayDich, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ngay))
                {
                    continue;
                }
                var tap = new HashSet<string>(f.DaXong.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
                if (tap.Count > 0) { _flash[(f.AccountId, ngay)] = tap; }
                if (f.SoShopTungThay > 0) { _flashSoShop[(f.AccountId, ngay)] = f.SoShopTungThay; }
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Không đọc được tệp tiến độ KM ({TenTep}): {ex.Message} — coi như bắt đầu mới.");
        }
    }

    private void LuuLocked()
    {
        var path = DuongDan();
        if (path is null) { return; }
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) { Directory.CreateDirectory(dir); }

            var data = new TepDuLieu();
            foreach (var kv in _kmCombo)
            {
                if (kv.Value.Count > 0)
                {
                    data.KmCombo.Add(new MucKmCombo
                    {
                        AccountId = kv.Key.AccountId,
                        Loai = kv.Key.Loai,
                        DaXong = kv.Value.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                    });
                }
            }
            var flashKeys = _flash.Keys.Union(_flashSoShop.Keys).ToList();
            foreach (var k in flashKeys)
            {
                var tap = _flash.TryGetValue(k, out var t) ? t : null;
                var soShop = _flashSoShop.TryGetValue(k, out var n) ? n : 0;
                if ((tap is { Count: > 0 }) || soShop > 0)
                {
                    data.Flash.Add(new MucFlash
                    {
                        AccountId = k.AccountId,
                        NgayDich = k.NgayDich.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        DaXong = tap is null ? new List<string>() : tap.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                        SoShopTungThay = soShop,
                    });
                }
            }

            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Không lưu được tệp tiến độ KM ({TenTep}): {ex.Message}");
        }
    }
}
