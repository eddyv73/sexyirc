using System.Buffers.Binary;
using SexyIRC.ArtMaker;
using SkiaSharp;

namespace SexyIRC.Tests;

public class IcoEncoderTests
{
    private static byte[] Png(int size, SKColor color)
    {
        using var bitmap = new SKBitmap(size, size);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] Encode(params (int Size, byte[] Png)[] images)
    {
        using var stream = new MemoryStream();
        IcoEncoder.Encode(stream, images);
        return stream.ToArray();
    }

    [Fact]
    public void Header_IsIconWithOneEntryPerImage()
    {
        var ico = Encode((16, Png(16, SKColors.Red)), (32, Png(32, SKColors.Green)), (48, Png(48, SKColors.Blue)), (256, Png(256, SKColors.White)));

        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(0))); // reserved
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(2))); // 1 = icon
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4)));
    }

    [Fact]
    public void Directory_DescribesEachEmbeddedPng()
    {
        var sizes = new[] { 16, 32, 48, 256 };
        var pngs = sizes.Select(s => Png(s, new SKColor(0x7E, 0xE0, 0x8A))).ToArray();
        var ico = Encode(sizes.Zip(pngs).Select(p => (p.First, p.Second)).ToArray());

        int expectedOffset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            var entry = ico.AsSpan(6 + 16 * i, 16);
            int size = sizes[i];
            Assert.Equal(size == 256 ? 0 : size, entry[0]);                       // width (0 means 256)
            Assert.Equal(size == 256 ? 0 : size, entry[1]);                       // height
            Assert.Equal(0, entry[2]);                                           // no palette
            Assert.Equal(0, entry[3]);                                           // reserved
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(entry[4..])); // planes
            Assert.Equal(32, BinaryPrimitives.ReadUInt16LittleEndian(entry[6..])); // bits per pixel
            int length = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);
            Assert.Equal(pngs[i].Length, length);
            Assert.Equal(expectedOffset, offset);
            Assert.Equal(pngs[i], ico.AsSpan(offset, length).ToArray());
            expectedOffset += length;
        }
        Assert.Equal(expectedOffset, ico.Length);
    }

    [Fact]
    public void EmbeddedImages_DecodeAtTheirSize()
    {
        var ico = Encode((16, Png(16, SKColors.Red)), (256, Png(256, SKColors.Red)));
        for (int i = 0; i < 2; i++)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(ico.AsSpan(6 + 16 * i + 8));
            int offset = BinaryPrimitives.ReadInt32LittleEndian(ico.AsSpan(6 + 16 * i + 12));
            using var bitmap = SKBitmap.Decode(ico.AsSpan(offset, length).ToArray());
            Assert.Equal(i == 0 ? 16 : 256, bitmap.Width);
            Assert.Equal(SKColors.Red, bitmap.GetPixel(3, 3));
        }
    }

    [Fact]
    public void Encode_RejectsSizesIcoCannotDescribe()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Encode((512, Png(4, SKColors.Red))));
        Assert.Throws<ArgumentOutOfRangeException>(() => Encode((0, Png(4, SKColors.Red))));
        Assert.Throws<ArgumentException>(() => Encode());
    }
}
