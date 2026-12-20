using Shopee.Suite.Services;

namespace Shopee.Suite.Tests;

/// <summary>Cổng hoãn cập nhật tự động khi Product Man còn việc dở (GĐ3 review): luật thuần của <see cref="UpdateGate"/>.</summary>
public sealed class UpdateGateTests : IDisposable
{
    public void Dispose()
    {
        UpdateGate.RemoteBlocker = null;
        UpdateGate.UserConfirm = null;
    }

    [Fact]
    public void KhongDangKy_KhongChan()
    {
        Assert.Null(UpdateGate.RemoteBlockReason());
        Assert.True(UpdateGate.UserMayProceed());
    }

    [Fact]
    public void LenhTuDong_ConViecDo_CoLyDo_HetViecThiNull()
    {
        string? lyDo = "Product Man còn thay đổi chưa lưu";
        UpdateGate.RemoteBlocker = () => lyDo;
        Assert.Equal("Product Man còn thay đổi chưa lưu", UpdateGate.RemoteBlockReason());

        lyDo = null;
        Assert.Null(UpdateGate.RemoteBlockReason());
    }

    [Fact]
    public void BoKiemHong_KhongChanCapNhatVinhVien()
    {
        UpdateGate.RemoteBlocker = () => throw new InvalidOperationException("x");
        Assert.Null(UpdateGate.RemoteBlockReason());
    }

    [Fact]
    public void NguoiDungBamTay_HoiLai_HuyThiKhongCapNhat_HoiHongThiKhongCapNhat()
    {
        var asked = 0;
        UpdateGate.UserConfirm = () => { asked++; return false; };
        Assert.False(UpdateGate.UserMayProceed());
        Assert.Equal(1, asked);

        UpdateGate.UserConfirm = () => true;
        Assert.True(UpdateGate.UserMayProceed());

        UpdateGate.UserConfirm = () => throw new InvalidOperationException("x");
        Assert.False(UpdateGate.UserMayProceed());   // hỏi hỏng → thà không cập nhật còn hơn mất thay đổi chưa lưu
    }

    [Fact]
    public void ReportDeferred_BaoNguoiNghe_NguoiNgheNemKhongPhaLuong()
    {
        var got = new List<string?>();
        void H(string? r) => got.Add(r);
        UpdateGate.DeferChanged += H;
        try
        {
            UpdateGate.ReportDeferred("đang xuất");
            UpdateGate.ReportDeferred(null);
        }
        finally { UpdateGate.DeferChanged -= H; }
        Assert.Equal(["đang xuất", null], got);

        UpdateGate.DeferChanged += _ => throw new InvalidOperationException("x");
        UpdateGate.ReportDeferred("a");   // không ném
    }
}
