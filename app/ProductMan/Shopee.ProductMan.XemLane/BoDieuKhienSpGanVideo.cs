using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Shopee.ProductMan.XemLane;

internal enum TrangThaiLaySp
{
    CoSp,
    ChoTabKhac,
    HetViec,
}

internal readonly record struct KetQuaLaySpTiep(
    TrangThaiLaySp TrangThai,
    SpCanGan Sp = default,
    int ViTri1Based = 0,
    int TongMang1 = 0,
    bool DangNhuongTabKhac = false,
    Task? TinHieuCho = null);

internal readonly record struct KetQuaBaoSp(
    bool DaThemVaoMang2,
    bool DaBoQuaQuaHanLoi,
    bool LaTienTrinhCuoiCung,
    int SoDaUpXong);

/// <summary>
/// Bộ điều khiển 2 mảng thread-safe cho một shop ở chế độ Gắn video:
/// <list type="bullet">
/// <item>Mảng 1 (<see cref="MangSpCanUp"/>): toàn bộ SP cần gắn của shop, giữ thứ tự gốc và khử trùng theo <c>KhoaSp</c>.</item>
/// <item>Mảng 2 (<see cref="MangIdDaUpXong"/>): các ID đã gắn xong (hoặc đã có video), giữ thứ tự hoàn tất.</item>
/// </list>
/// Các tab/tiến trình đồng thời tự rút từng SP một thuộc <c>Mảng 1 \ Mảng 2</c> chưa có tab khác giữ,
/// không chờ tab chậm, và bầu nguyên tử đúng tiến trình hoàn tất cuối cùng để đồng bộ Hub.
/// </summary>
internal sealed class BoDieuKhienSpGanVideo
{
    private readonly object _khoa = new();
    private readonly List<SpCanGan> _mangSpCanUp;
    private readonly Dictionary<string, int> _viTriTheoKhoa;
    private readonly List<string> _mangIdDaUpXong = new();
    private readonly HashSet<string> _tapIdDaUpXong = new(StringComparer.Ordinal);
    private readonly HashSet<string> _tapIdBoQuaHetLuot = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _dangChayTheoId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _soLanLoiTheoId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _tabLoiGanNhatTheoId = new(StringComparer.Ordinal);
    private readonly HashSet<int> _tabDangThamGia = new();
    private bool _ngungRutMoi;
    private int? _tabSlotCuoiCung;
    private TaskCompletionSource _tinHieu = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public BoDieuKhienSpGanVideo(IEnumerable<SpCanGan> dsSpCanUp)
    {
        ArgumentNullException.ThrowIfNull(dsSpCanUp);
        _mangSpCanUp = new List<SpCanGan>();
        _viTriTheoKhoa = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sp in dsSpCanUp)
        {
            var id = sp.KhoaSp;
            if (_viTriTheoKhoa.ContainsKey(id)) continue;
            _mangSpCanUp.Add(sp);
            _viTriTheoKhoa[id] = _mangSpCanUp.Count;
        }
    }

    /// <summary>Mảng 1: danh sách SP cần up của shop (bất biến, đã khử trùng theo <c>KhoaSp</c>).</summary>
    public IReadOnlyList<SpCanGan> MangSpCanUp => _mangSpCanUp;

    /// <summary>Mảng 2: bản chụp các ID đã up xong theo đúng thứ tự hoàn tất.</summary>
    public IReadOnlyList<string> MangIdDaUpXong
    {
        get
        {
            lock (_khoa) return _mangIdDaUpXong.ToArray();
        }
    }

    public int SoIdDaUpXong
    {
        get
        {
            lock (_khoa) return _mangIdDaUpXong.Count;
        }
    }

    public bool DaCoTrongMang2(string khoaSp)
    {
        lock (_khoa) return _tapIdDaUpXong.Contains(khoaSp);
    }

    public bool ConSpChuaAiLay
    {
        get
        {
            lock (_khoa)
            {
                if (_ngungRutMoi) return false;
                foreach (var sp in _mangSpCanUp)
                {
                    var id = sp.KhoaSp;
                    if (!_tapIdDaUpXong.Contains(id)
                        && !_tapIdBoQuaHetLuot.Contains(id)
                        && !_dangChayTheoId.ContainsKey(id))
                    {
                        return true;
                    }
                }
                return false;
            }
        }
    }

    public int SoSpConChuaGiaiQuyet
    {
        get
        {
            lock (_khoa) return Math.Max(0, _mangSpCanUp.Count - _tapIdDaUpXong.Count - _tapIdBoQuaHetLuot.Count);
        }
    }

    public int? TabSlotCuoiCung
    {
        get
        {
            lock (_khoa) return _tabSlotCuoiCung;
        }
    }

    public bool DangNgungRutMoi
    {
        get
        {
            lock (_khoa) return _ngungRutMoi;
        }
    }

    public bool DaGiaiQuyetHet
    {
        get
        {
            lock (_khoa) return DaGiaiQuyetHet_NoLock();
        }
    }

    public void BaoTabVaoShop(int tabSlot)
    {
        lock (_khoa)
        {
            _tabDangThamGia.Add(tabSlot);
        }
    }

    public void BaoTabRoiShop(int tabSlot)
    {
        lock (_khoa)
        {
            if (_tabDangThamGia.Remove(tabSlot))
                PhatTinHieu_NoLock();
        }
    }

    public KetQuaLaySpTiep ThuLaySpTiepTheo(int tabSlot)
    {
        lock (_khoa)
        {
            if (_ngungRutMoi)
                return new KetQuaLaySpTiep(TrangThaiLaySp.HetViec, TongMang1: _mangSpCanUp.Count);

            SpCanGan? ungVienDuPhong = null;
            var viTriDuPhong = 0;

            for (var i = 0; i < _mangSpCanUp.Count; i++)
            {
                var sp = _mangSpCanUp[i];
                var id = sp.KhoaSp;
                if (_tapIdDaUpXong.Contains(id)
                    || _tapIdBoQuaHetLuot.Contains(id)
                    || _dangChayTheoId.ContainsKey(id))
                {
                    continue;
                }

                if (_tabLoiGanNhatTheoId.TryGetValue(id, out var tabLoi) && tabLoi == tabSlot)
                {
                    if (ungVienDuPhong is null)
                    {
                        ungVienDuPhong = sp;
                        viTriDuPhong = i + 1;
                    }
                    continue;
                }

                _dangChayTheoId[id] = tabSlot;
                return new KetQuaLaySpTiep(TrangThaiLaySp.CoSp, sp, i + 1, _mangSpCanUp.Count);
            }

            if (ungVienDuPhong is SpCanGan duPhong)
            {
                if (_tabDangThamGia.Any(t => t != tabSlot))
                {
                    return new KetQuaLaySpTiep(
                        TrangThaiLaySp.ChoTabKhac,
                        TongMang1: _mangSpCanUp.Count,
                        DangNhuongTabKhac: true,
                        TinHieuCho: _tinHieu.Task);
                }

                _dangChayTheoId[duPhong.KhoaSp] = tabSlot;
                return new KetQuaLaySpTiep(TrangThaiLaySp.CoSp, duPhong, viTriDuPhong, _mangSpCanUp.Count);
            }

            if (_dangChayTheoId.Count > 0 && !_ngungRutMoi)
            {
                return new KetQuaLaySpTiep(
                    TrangThaiLaySp.ChoTabKhac,
                    TongMang1: _mangSpCanUp.Count,
                    DangNhuongTabKhac: false,
                    TinHieuCho: _tinHieu.Task);
            }

            return new KetQuaLaySpTiep(TrangThaiLaySp.HetViec, TongMang1: _mangSpCanUp.Count);
        }
    }

    public Task DoiThayDoiAsync(CancellationToken ct)
    {
        Task t;
        lock (_khoa)
        {
            if (DaKetThucDotHienTai_NoLock())
                return Task.CompletedTask;
            t = _tinHieu.Task;
        }
        return t.WaitAsync(ct);
    }

    public KetQuaBaoSp BaoKetQuaMotSp(
        int tabSlot,
        string khoaSp,
        bool daUpXong,
        bool khongTinhLanLoi = false,
        bool ngungRutMoi = false)
    {
        lock (_khoa)
        {
            _dangChayTheoId.Remove(khoaSp);
            if (ngungRutMoi)
                _ngungRutMoi = true;

            var daThemVaoMang2 = false;
            var daBoQuaQuaHanLoi = false;

            if (daUpXong)
            {
                if (_viTriTheoKhoa.ContainsKey(khoaSp) && _tapIdDaUpXong.Add(khoaSp))
                {
                    _mangIdDaUpXong.Add(khoaSp);
                    daThemVaoMang2 = true;
                }
                _tapIdBoQuaHetLuot.Remove(khoaSp);
                _soLanLoiTheoId.Remove(khoaSp);
                _tabLoiGanNhatTheoId.Remove(khoaSp);
            }
            else if (_viTriTheoKhoa.ContainsKey(khoaSp) && !_tapIdDaUpXong.Contains(khoaSp) && !khongTinhLanLoi)
            {
                var lan = _soLanLoiTheoId.TryGetValue(khoaSp, out var cu) ? cu + 1 : 1;
                _soLanLoiTheoId[khoaSp] = lan;
                _tabLoiGanNhatTheoId[khoaSp] = tabSlot;
                if (lan >= ChiaViecTienTrinh.TranGiaoLai && _tapIdBoQuaHetLuot.Add(khoaSp))
                    daBoQuaQuaHanLoi = true;
            }

            var laCuoi = ThuBauTienTrinhCuoi_NoLock(tabSlot);
            PhatTinHieu_NoLock();
            return new KetQuaBaoSp(daThemVaoMang2, daBoQuaQuaHanLoi, laCuoi, _mangIdDaUpXong.Count);
        }
    }

    public void DamBaoTraSpNeuConGiu(int tabSlot, string khoaSp)
    {
        lock (_khoa)
        {
            if (!_dangChayTheoId.TryGetValue(khoaSp, out var dangGiu) || dangGiu != tabSlot)
                return;
            _dangChayTheoId.Remove(khoaSp);
            ThuBauTienTrinhCuoi_NoLock(tabSlot);
            PhatTinHieu_NoLock();
        }
    }

    public void NgungRutMoi()
    {
        lock (_khoa)
        {
            _ngungRutMoi = true;
            PhatTinHieu_NoLock();
        }
    }

    public void MoLaiSauChoNguoi()
    {
        lock (_khoa)
        {
            _ngungRutMoi = false;
            _tabSlotCuoiCung = null;
            _tabLoiGanNhatTheoId.Clear();
            PhatTinHieu_NoLock();
        }
    }

    private bool DaGiaiQuyetHet_NoLock()
        => (_tapIdDaUpXong.Count + _tapIdBoQuaHetLuot.Count) >= _mangSpCanUp.Count;

    private bool DaKetThucDotHienTai_NoLock()
        => _ngungRutMoi || DaGiaiQuyetHet_NoLock() || (_dangChayTheoId.Count == 0 && _tabDangThamGia.Count <= 1);

    private bool ThuBauTienTrinhCuoi_NoLock(int tabSlot)
    {
        if (_tabSlotCuoiCung is null && _dangChayTheoId.Count == 0 && (DaGiaiQuyetHet_NoLock() || _ngungRutMoi))
        {
            _tabSlotCuoiCung = tabSlot;
            return true;
        }
        return false;
    }

    private void PhatTinHieu_NoLock()
    {
        var cu = _tinHieu;
        _tinHieu = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cu.TrySetResult();
    }
}
