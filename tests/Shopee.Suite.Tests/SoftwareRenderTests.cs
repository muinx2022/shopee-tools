namespace Shopee.Suite.Tests;

/// <summary>Vẽ phần mềm mặc định (GPU/DWM reset 0x88980406 khi nhiều Brave chạy); chỉ SHOPEESUITE_HARDWARE_RENDER=1 mới về GPU; biến cũ SOFTWARE_RENDER=1 vẫn ép phần mềm.</summary>
public sealed class SoftwareRenderTests
{
    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", "", true)]
    [InlineData("1", null, true)]
    [InlineData(null, "1", false)]
    [InlineData("1", "1", true)]
    [InlineData(null, "0", true)]
    public void MacDinhVePhanMem_ChiHardwareRender1MoiVeGpu(string? software, string? hardware, bool expectSoftware)
        => Assert.Equal(expectSoftware, App.UseSoftwareRendering(software, hardware));
}
