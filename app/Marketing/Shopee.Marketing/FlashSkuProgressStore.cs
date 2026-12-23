using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Shopee.Marketing;

/// <summary>
/// Kho lưu bền tập <c>itemId</c> sản phẩm đã chạy Flash Sale ở chế độ <b>Theo SKU</b>
/// (<c>flash-sku-progress.json</c> trong <see cref="IMarketingServices.ThuMucTrangThai"/>; <c>null</c> ⇒ chỉ giữ
/// trong bộ nhớ cho test).
/// <para>Khóa theo <c>(AccountId, ShopKey)</c> không phân biệt hoa/thường để các lượt kế tiếp ưu tiên chọn những
/// SP chưa chạy cho tới khi phủ hết shop rồi mới quay vòng mới.</para>
/// </summary>
internal sealed class FlashSkuProgressStore
{
    private const string TenTep = "flash-sku-progress.json";

    private sealed class KeyComparer : IEqualityComparer<(long AccountId, string ShopKey)>
    {
        public static readonly KeyComparer Instance = new();

        public bool Equals((long AccountId, string ShopKey) x, (long AccountId, string ShopKey) y)
            => x.AccountId == y.AccountId
               && string.Equals(x.ShopKey, y.ShopKey, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((long AccountId, string ShopKey) obj)
            => HashCode.Combine(obj.AccountId, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ShopKey));
    }

    private sealed class MucShop
    {
        public long AccountId { get; set; }
        public string ShopKey { get; set; } = "";
        public List<string> DaChayItemIds { get; set; } = new();
    }

    private sealed class TepDuLieu
    {
        public List<MucShop> Shops { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };
    private readonly object _lock = new();
    private readonly Func<string?> _thuMuc;
    private readonly Action<string>? _log;

    private bool _daNap;
    private readonly Dictionary<(long AccountId, string ShopKey), HashSet<string>> _tienDo = new(KeyComparer.Instance);

    public FlashSkuProgressStore(Func<string?> thuMuc, Action<string>? log = null)
    {
        _thuMuc = thuMuc;
        _log = log;
    }

    public HashSet<string> LayTapDaChay(long accountId, string shopKey)
    {
        var khoaShop = (shopKey ?? string.Empty).Trim();
        if (khoaShop.Length == 0)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        lock (_lock)
        {
            NapNeuChua();
            return _tienDo.TryGetValue((accountId, khoaShop), out var tap)
                ? new HashSet<string>(tap, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void CapNhatSauShop(
        long accountId, string shopKey, IEnumerable<string>? itemIdsMoi, bool daResetChuKy)
    {
        var khoaShop = (shopKey ?? string.Empty).Trim();
        if (khoaShop.Length == 0) { return; }

        lock (_lock)
        {
            NapNeuChua();
            var key = (accountId, khoaShop);

            if (daResetChuKy)
            {
                var tapMoi = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (itemIdsMoi is not null)
                {
                    foreach (var raw in itemIdsMoi)
                    {
                        if (!string.IsNullOrWhiteSpace(raw)) { tapMoi.Add(raw.Trim()); }
                    }
                }

                if (tapMoi.Count == 0)
                {
                    if (_tienDo.Remove(key)) { LuuLocked(); }
                }
                else
                {
                    _tienDo[key] = tapMoi;
                    LuuLocked();
                }
                return;
            }

            if (itemIdsMoi is null) { return; }

            var daCo = _tienDo.TryGetValue(key, out var tap);
            var tapHienTai = tap ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var doi = false;
            foreach (var raw in itemIdsMoi)
            {
                if (!string.IsNullOrWhiteSpace(raw) && tapHienTai.Add(raw.Trim()))
                {
                    doi = true;
                }
            }
            if (!doi) { return; }

            if (!daCo) { _tienDo[key] = tapHienTai; }
            LuuLocked();
        }
    }

    public void XoaTaiKhoan(long accountId)
    {
        lock (_lock)
        {
            NapNeuChua();
            var doi = false;
            foreach (var k in _tienDo.Keys.Where(k => k.AccountId == accountId).ToList())
            {
                _tienDo.Remove(k);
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
            if (data?.Shops is null) { return; }

            foreach (var m in data.Shops)
            {
                var khoaShop = (m.ShopKey ?? string.Empty).Trim();
                if (khoaShop.Length == 0 || m.DaChayItemIds is null) { continue; }
                var tap = new HashSet<string>(
                    m.DaChayItemIds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()),
                    StringComparer.OrdinalIgnoreCase);
                if (tap.Count > 0)
                {
                    var key = (m.AccountId, khoaShop);
                    if (_tienDo.TryGetValue(key, out var cu)) { cu.UnionWith(tap); }
                    else { _tienDo[key] = tap; }
                }
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Không đọc được tệp tiến độ Flash SKU ({TenTep}): {ex.Message} — coi như bắt đầu mới.");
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
            foreach (var kv in _tienDo)
            {
                if (kv.Value.Count > 0)
                {
                    data.Shops.Add(new MucShop
                    {
                        AccountId = kv.Key.AccountId,
                        ShopKey = kv.Key.ShopKey,
                        DaChayItemIds = kv.Value.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                    });
                }
            }

            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Không lưu được tệp tiến độ Flash SKU ({TenTep}): {ex.Message}");
        }
    }
}
