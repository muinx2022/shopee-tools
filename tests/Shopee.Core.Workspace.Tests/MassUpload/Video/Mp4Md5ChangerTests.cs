using System.Security.Cryptography;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>GĐ11a — đổi MD5 video bằng hộp <c>free</c> cuối file: MD5 khác theo shop, ổn định trong cùng shop + SP, byte gốc giữ nguyên, hộp không phủ
/// hết file thì từ chối, đọc đúng <c>size == 1</c> / <c>size == 0</c>.</summary>
public sealed class Mp4Md5ChangerTests
{
    private static string Md5(byte[] b) => Convert.ToHexString(MD5.HashData(b));

    private static IReadOnlyList<Mp4Box>? Boxes(byte[] b)
    {
        using var ms = new MemoryStream(b);
        return Mp4Md5Changer.ReadTopBoxes(ms);
    }

    [Fact]
    public void KhacShop_KhacMd5()
    {
        var mp4 = Mp4Builder.Build();
        var a = Mp4Md5Changer.TryAppend(mp4, 111, 5000)!;
        var b = Mp4Md5Changer.TryAppend(mp4, 222, 5000)!;
        Assert.NotEqual(Md5(a), Md5(b));
        Assert.NotEqual(Md5(mp4), Md5(a));
    }

    [Fact]
    public void KhacSanPham_KhacMd5()
    {
        var mp4 = Mp4Builder.Build();
        Assert.NotEqual(Md5(Mp4Md5Changer.TryAppend(mp4, 111, 5000)!), Md5(Mp4Md5Changer.TryAppend(mp4, 111, 5001)!));
    }

    [Fact]
    public void CungShopCungSp_OnDinh()
    {
        var mp4 = Mp4Builder.Build();
        Assert.Equal(Md5(Mp4Md5Changer.TryAppend(mp4, 111, 5000)!), Md5(Mp4Md5Changer.TryAppend(mp4, 111, 5000)!));
        // gọi lại trên bản sao byte y hệt cũng ra cùng MD5
        Assert.Equal(Md5(Mp4Md5Changer.TryAppend(mp4, 111, 5000)!), Md5(Mp4Md5Changer.TryAppend((byte[])mp4.Clone(), 111, 5000)!));
    }

    [Fact]
    public void ByteGocGiuNguyen_ThemDungMotHopFreeBonMuoiByte()
    {
        var mp4 = Mp4Builder.Build(777);
        var before = (byte[])mp4.Clone();
        var result = Mp4Md5Changer.TryAppend(mp4, 111, 5000)!;

        Assert.Equal(before, mp4);   // không sửa đầu vào
        Assert.Equal(mp4.Length + 40, result.Length);
        Assert.True(result.AsSpan(0, mp4.Length).SequenceEqual(mp4), "mọi byte gốc phải nằm nguyên ở đầu file");

        var boxes = Boxes(result)!;                       // kết quả vẫn là MP4 phủ đúng tới hết file
        Assert.Equal(["ftyp", "mdat", "free"], boxes.Select(b => b.Type));
        Assert.Equal(new Mp4Box(mp4.Length, 40, "free"), boxes[^1]);
        Assert.Equal(mp4.Length, boxes[1].Offset + boxes[1].Size);   // hộp gốc cuối vẫn kết thúc đúng chỗ cũ
    }

    [Fact]
    public void HopDem_DungKhuonSizeBonMuoiVaChuFree()
    {
        var t = Mp4Md5Changer.Trailer(111, 5000);
        Assert.Equal(Mp4Md5Changer.TrailerBytes, t.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 40 }, t[..4]);
        Assert.Equal("free"u8.ToArray(), t[4..8]);
        Assert.NotEqual(new byte[32], t[8..]);
    }

    [Fact]
    public void HopKhongPhuHetFile_TuChoi()
    {
        var good = Mp4Builder.Build(100);
        Assert.NotNull(Mp4Md5Changer.TryAppend(good, 1, 2));

        Assert.Null(Mp4Md5Changer.TryAppend([.. good, 1, 2, 3], 1, 2));              // thừa 3 byte sau hộp cuối
        Assert.Null(Mp4Md5Changer.TryAppend([.. good, 0, 0, 0, 8, (byte)'f', (byte)'r', (byte)'e'], 1, 2));   // hộp cuối cụt (7 byte)
        Assert.Null(Mp4Md5Changer.TryAppend(good[..^1], 1, 2));                        // cắt dở 1 byte: hộp cuối tràn quá file
        Assert.Null(Mp4Md5Changer.TryAppend([], 1, 2));                                // rỗng
        Assert.Null(Mp4Md5Changer.TryAppend([0, 0, 0, 4, (byte)'f', (byte)'t', (byte)'y', (byte)'p'], 1, 2));   // size nhỏ hơn phần đầu hộp
    }

    [Fact]
    public void Size64Bit_DocDung()
    {
        var mp4 = Mp4Builder.BuildLargeSizeBox(500);
        var boxes = Boxes(mp4)!;
        Assert.Equal(["ftyp", "mdat"], boxes.Select(b => b.Type));
        Assert.Equal(new Mp4Box(24, 16 + 500, "mdat"), boxes[1]);

        var result = Mp4Md5Changer.TryAppend(mp4, 1, 2)!;
        Assert.True(result.AsSpan(0, mp4.Length).SequenceEqual(mp4));
        Assert.Equal("free", Boxes(result)![^1].Type);

        // size 64 bit tràn quá file → từ chối
        var broken = (byte[])mp4.Clone();
        broken[24 + 15] = 0xFF;
        Assert.Null(Mp4Md5Changer.TryAppend(broken, 1, 2));
        // chỉ có 8 byte mà khai size == 1 (không đủ chỗ cho size 64 bit) → từ chối
        Assert.Null(Mp4Md5Changer.TryAppend([0, 0, 0, 1, (byte)'m', (byte)'d', (byte)'a', (byte)'t'], 1, 2));
    }

    [Fact]
    public void SizeKhong_KeoToiHetFile()
    {
        var mp4 = Mp4Builder.BuildToEndBox(500);
        var boxes = Boxes(mp4)!;
        Assert.Equal(new Mp4Box(24, 8 + 500, "mdat"), boxes[1]);   // 508 = phần còn lại của file kể từ byte 24
        Assert.Equal(mp4.Length, boxes[1].Offset + boxes[1].Size);

        var result = Mp4Md5Changer.TryAppend(mp4, 1, 2)!;
        Assert.Equal(mp4.Length + 40, result.Length);
        Assert.True(result.AsSpan(0, mp4.Length).SequenceEqual(mp4));
    }

    [Fact]
    public void ProductId_KhacProductIdCungShopCungItemGoc_KhacMd5_KhongTruyenGiuNguyenByteCu()
    {
        var mp4 = Mp4Builder.Build(1200);
        var legacy = Mp4Md5Changer.TryAppend(mp4, 777, 5001)!;
        var nullPid = Mp4Md5Changer.TryAppend(mp4, 777, 5001, null)!;
        var emptyPid = Mp4Md5Changer.TryAppend(mp4, 777, 5001, "   ")!;
        var pid1 = Mp4Md5Changer.TryAppend(mp4, 777, 5001, "10001")!;
        var pid1Again = Mp4Md5Changer.TryAppend(mp4, 777, 5001, " 10001 ")!;
        var pid2 = Mp4Md5Changer.TryAppend(mp4, 777, 5001, "10002")!;

        Assert.Equal(legacy, nullPid);
        Assert.Equal(legacy, emptyPid);
        Assert.Equal(mp4.Length + Mp4Md5Changer.TrailerBytes, pid1.Length);
        Assert.Equal(mp4.Length + Mp4Md5Changer.TrailerBytes, pid2.Length);
        Assert.Equal(pid1, pid1Again);
        Assert.NotEqual(Md5(pid1), Md5(pid2));
        Assert.NotEqual(Md5(legacy), Md5(pid1));
        Assert.Equal(["ftyp", "mdat", "free"], Boxes(pid1)!.Select(b => b.Type));
    }
}
