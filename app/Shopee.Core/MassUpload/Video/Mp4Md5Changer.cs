using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Shopee.Core.MassUpload.Video;

/// <summary>Một hộp cấp đỉnh của MP4: vị trí đầu hộp, TỔNG kích thước (gồm phần đầu hộp), loại 4 ký tự.</summary>
public readonly record struct Mp4Box(long Offset, long Size, string Type);

/// <summary>
/// GĐ11a — đổi MD5 video theo (shop, SP) mà KHÔNG mã hoá lại hình: thêm vào CUỐI file một hộp <c>free</c> 40 byte (8 byte đầu hộp + 32 byte
/// = HMAC-SHA256(khoá cố định, "{shopId}:{itemId}")). Trình phát bỏ qua hộp <c>free</c>; mọi byte gốc giữ nguyên. Cùng shop + cùng SP thì
/// ra cùng MD5 (chạy lại không đổi), khác shop thì khác (Shopee tra trùng video theo MD5 khi <c>preupload</c>).
/// </summary>
public static class Mp4Md5Changer
{
    /// <summary>Số byte thêm vào cuối file: 8 byte đầu hộp (size + "free") + 32 byte HMAC.</summary>
    public const int TrailerBytes = 40;

    /// <summary>Khoá HMAC cố định trong code. Đổi khoá này thì MD5 mọi video đã gắn trước đó đổi theo — chỉ đổi khi chủ ý.</summary>
    private static readonly byte[] Key = "shopee-tools/video-md5/v1"u8.ToArray();

    /// <summary>40 byte hộp <c>free</c> dành cho (shop, SP gốc, và <paramref name="productId"/> trên shop nếu có).</summary>
    public static byte[] Trailer(long shopId, long itemId, string? productId = null)
    {
        var pid = productId?.Trim();
        var payload = string.IsNullOrEmpty(pid)
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{shopId}:{itemId}")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{shopId}:{itemId}:{pid}");
        var tag = HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(payload));
        var box = new byte[TrailerBytes];
        BinaryPrimitives.WriteUInt32BigEndian(box, TrailerBytes);
        "free"u8.CopyTo(box.AsSpan(4));
        tag.CopyTo(box.AsSpan(8));
        return box;
    }

    /// <summary>
    /// Đọc các hộp cấp đỉnh: size 32 bit; <c>size == 1</c> → size 64 bit ngay sau loại hộp; <c>size == 0</c> → hộp kéo tới hết file.
    /// Các hộp phải phủ <b>đúng tới hết file</b> (không thừa / thiếu byte, không hộp nhỏ hơn phần đầu của nó, không hộp tràn quá file) —
    /// không đúng, hoặc file rỗng, thì trả null ("MP4 lạ"). <paramref name="s"/> phải tìm kiếm được (seek); vị trí đọc bị đổi.
    /// </summary>
    public static IReadOnlyList<Mp4Box>? ReadTopBoxes(Stream s)
    {
        var length = s.Length;
        var boxes = new List<Mp4Box>();
        Span<byte> head = stackalloc byte[16];
        long pos = 0;
        while (pos < length)
        {
            var remaining = length - pos;
            if (remaining < 8) return null;
            s.Position = pos;
            s.ReadExactly(head[..8]);
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(head);
            var headerLen = 8;
            if (size == 1)
            {
                if (remaining < 16) return null;
                s.ReadExactly(head.Slice(8, 8));
                size = BinaryPrimitives.ReadUInt64BigEndian(head[8..]);
                headerLen = 16;
            }
            else if (size == 0)
            {
                size = (ulong)remaining;
            }
            if (size < (ulong)headerLen || size > (ulong)remaining) return null;
            boxes.Add(new Mp4Box(pos, (long)size, Encoding.Latin1.GetString(head.Slice(4, 4))));
            pos += (long)size;
        }
        return boxes.Count == 0 ? null : boxes;
    }

    /// <summary><paramref name="mp4"/> + hộp <c>free</c> của (shop, SP gốc, và <paramref name="productId"/> trên shop nếu có).
    /// null = các hộp không phủ đúng tới hết file (không đổi được MD5). Không sửa <paramref name="mp4"/>.</summary>
    public static byte[]? TryAppend(byte[] mp4, long shopId, long itemId, string? productId = null)
    {
        using (var ms = new MemoryStream(mp4, writable: false))
            if (ReadTopBoxes(ms) is null) return null;
        var result = new byte[mp4.Length + TrailerBytes];
        mp4.CopyTo(result, 0);
        Trailer(shopId, itemId, productId).CopyTo(result, mp4.Length);
        return result;
    }
}
