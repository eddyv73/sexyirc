using System.Buffers.Binary;

namespace SexyIRC.ArtMaker;

/// <summary>
/// Writes a Windows .ico whose images are PNG-compressed (supported since Vista): a 6-byte ICONDIR, one 16-byte
/// ICONDIRENTRY per image, then the PNG files back to back.
/// </summary>
public static class IcoEncoder
{
    private const int HeaderSize = 6;
    private const int EntrySize = 16;

    /// <param name="images">Square images, each a complete PNG file of <c>Size</c>×<c>Size</c> pixels (1…256).</param>
    public static void Encode(Stream output, IReadOnlyList<(int Size, byte[] Png)> images)
    {
        if (images.Count == 0) throw new ArgumentException("an icon needs at least one image", nameof(images));
        foreach (var (size, _) in images)
            if (size is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(images), size, "ICO images are 1…256 px");

        Span<byte> header = stackalloc byte[HeaderSize];
        BinaryPrimitives.WriteUInt16LittleEndian(header, 0);          // reserved
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..], 1);     // type: icon
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], (ushort)images.Count);
        output.Write(header);

        int offset = HeaderSize + EntrySize * images.Count;
        Span<byte> entry = stackalloc byte[EntrySize];
        foreach (var (size, png) in images)
        {
            entry.Clear();
            entry[0] = (byte)(size == 256 ? 0 : size);                // width, 0 = 256
            entry[1] = (byte)(size == 256 ? 0 : size);                // height
            BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], 1);  // color planes
            BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], 32); // bits per pixel
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], png.Length);
            BinaryPrimitives.WriteInt32LittleEndian(entry[12..], offset);
            output.Write(entry);
            offset += png.Length;
        }

        foreach (var (_, png) in images) output.Write(png);
    }
}
