using Shopee.Core.Proxy;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Lỗi HẠ TẦNG TOÀN CỤC (key KiotProxy chết) vs lỗi proxy TẠM THỜI của một tk.
/// <list type="bullet">
/// <item>Sự cố thật 2026-07-27: key hết hạn → cả 156 tk Shopee (dùng CHUNG một key) đều fail, nhưng runner
/// coi là lỗi tạm → cho tk nghỉ, vá bằng tk khác, rồi BỎ QUA dòng: 17 dòng thủng trong 6 phút mà job vẫn
/// báo "đang chạy".</item>
/// <item><b>BẤT BIẾN</b>: danh sách khớp phải HẸP. Bắt nhầm một trục trặc proxy lẻ thành lỗi toàn cục sẽ
/// giết oan job đang chạy tốt — nguy hiểm hơn chính cái bug đang chữa ⇒ ca ÂM TÍNH quan trọng ngang ca dương.</item>
/// </list>
/// Thuần hàm tĩnh — không cần proxy, không cần Brave.
/// </summary>
public class ProxyFleetWideFailureTests
{
    /// <summary>Chuỗi NGUYÊN VĂN từ log sự cố (KiotProxyClient.GetNewProxyAsync ném ra, ScrapeRunner bắt).</summary>
    private const string LogThat =
        "KiotProxy new 400: Key proxy đã hết hạn, vui lòng gia hạn để tiếp tục sử dụng | KEY_EXPIRED";

    // ===== 1. DƯƠNG TÍNH: key/tài khoản proxy chết =====
    [Fact]
    public void ChuoiLoiThatTuLog_LaLoiToanCuc()
    {
        Assert.True(ProxyFailure.IsFleetWideProxyFailure(LogThat));
    }

    [Theory]
    [InlineData("KEY_EXPIRED")]
    [InlineData("key_expired")]                                   // không phân biệt hoa/thường
    [InlineData("KiotProxy current 400: ... | KEY_NOT_FOUND")]
    [InlineData("Key proxy đã hết hạn")]
    [InlineData("Vui lòng gia hạn để tiếp tục sử dụng")]
    public void MaLoiVaCauThongBaoCuaKiotProxy_LaLoiToanCuc(string reason)
    {
        Assert.True(ProxyFailure.IsFleetWideProxyFailure(reason));
    }

    /// <summary>"hết hạn"/"het han" chỉ tính khi câu lỗi có nhắc tới "key" (key proxy).</summary>
    [Theory]
    [InlineData("KiotProxy: key da het han")]
    [InlineData("Key proxy hết hạn")]
    public void HetHan_DiKemChuKey_LaLoiToanCuc(string reason)
    {
        Assert.True(ProxyFailure.IsFleetWideProxyFailure(reason));
    }

    // ===== 2. ÂM TÍNH: lỗi lẻ/tạm thời — KHÔNG được giết job =====
    /// <summary>Proxy LẺ không tìm thấy: câu này CÓ chữ "key" nhưng là lỗi của một IP, cooldown + đổi tk là chữa
    /// được. Đây là ca dễ bắt nhầm nhất.</summary>
    [Theory]
    [InlineData("KiotProxy current 400: Could not find the proxy being used by key | PROXY_NOT_FOUND_BY_KEY")]
    [InlineData("PROXY_NOT_FOUND_BY_KEY")]
    public void ProxyLeKhongTimThay_KHONG_PhaiLoiToanCuc(string reason)
    {
        Assert.False(ProxyFailure.IsFleetWideProxyFailure(reason));
    }

    /// <summary>"hết hạn" của phiên đăng nhập (Shopee/BigSeller) KHÔNG dính dáng tới key proxy.</summary>
    [Theory]
    [InlineData("Phiên đăng nhập hết hạn, vui lòng đăng nhập lại")]
    [InlineData("Phien dang nhap het han")]
    [InlineData("Session expired")]
    public void PhienDangNhapHetHan_KHONG_PhaiLoiToanCuc(string reason)
    {
        Assert.False(ProxyFailure.IsFleetWideProxyFailure(reason));
    }

    [Theory]
    [InlineData("Captcha/verify")]
    [InlineData("Lỗi proxy")]
    [InlineData("KiotProxy vẫn trả về proxy cũ đang lỗi: http://1.2.3.4:8080")]
    [InlineData("ERR_PROXY_CONNECTION_FAILED")]
    [InlineData("Log in BigSeller first")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void LoiThuongVaChuoiRong_KHONG_PhaiLoiToanCuc(string? reason)
    {
        Assert.False(ProxyFailure.IsFleetWideProxyFailure(reason));
    }
}
