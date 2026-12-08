using System.Buffers.Binary;
using System.Text;
using SexyIRC.GifMaker;
using SkiaSharp;

namespace SexyIRC.Tests;

public class GifEncoderTests
{
    private static readonly Rgb Black = new(0x0A, 0x0C, 0x0B);
    private static readonly Rgb Green = new(0x7E, 0xE0, 0x8A);
    private static readonly Rgb Amber = new(0xFF, 0xB5, 0x47);

    private static GifFrame Solid(int width, int height, Rgb color, Rgb stripe, int delayMs)
    {
        var pixels = new Rgb[width * height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (i / width) % 4 == 0 ? stripe : color;
        return GifFrame.FromPixels(pixels, delayMs);
    }

    private static byte[] Encode(int width, int height, params GifFrame[] frames)
    {
        using var stream = new MemoryStream();
        GifEncoder.Encode(stream, width, height, frames);
        return stream.ToArray();
    }

    /// <summary>Walks the GIF block structure: returns the image descriptors' positions and the GCE delays.</summary>
    private static (List<int> Images, List<int> DelaysCs, bool Loops) Walk(byte[] gif)
    {
        var images = new List<int>();
        var delays = new List<int>();
        bool loops = false;
        int p = 13;
        byte packed = gif[10];
        if ((packed & 0x80) != 0) p += 3 << ((packed & 7) + 1);
        while (true)
        {
            byte block = gif[p];
            if (block == 0x3B) { Assert.Equal(gif.Length - 1, p); break; }
            if (block == 0x21)
            {
                byte label = gif[p + 1];
                if (label == 0xF9) delays.Add(BinaryPrimitives.ReadUInt16LittleEndian(gif.AsSpan(p + 4)));
                if (label == 0xFF && Encoding.ASCII.GetString(gif, p + 3, 11) == "NETSCAPE2.0") loops = true;
                p += 2;
            }
            else
            {
                Assert.Equal(0x2C, block);
                images.Add(p);
                byte imagePacked = gif[p + 9];
                p += 10;
                if ((imagePacked & 0x80) != 0) p += 3 << ((imagePacked & 7) + 1);
                p++; // LZW minimum code size
            }
            while (gif[p] != 0) p += gif[p] + 1; // data sub-blocks
            p++;
        }
        return (images, delays, loops);
    }

    [Fact]
    public void Header_IsGif89aWithScreenSizeAndTrailer()
    {
        var gif = Encode(40, 30, Solid(40, 30, Black, Green, 100));

        Assert.Equal("GIF89a", Encoding.ASCII.GetString(gif, 0, 6));
        Assert.Equal(40, BinaryPrimitives.ReadUInt16LittleEndian(gif.AsSpan(6)));
        Assert.Equal(30, BinaryPrimitives.ReadUInt16LittleEndian(gif.AsSpan(8)));
        Assert.Equal(0x3B, gif[^1]);
    }

    [Fact]
    public void Structure_HasOneImagePerFrameWithDelaysAndLooping()
    {
        var gif = Encode(16, 8, Solid(16, 8, Black, Green, 100), Solid(16, 8, Black, Amber, 250), Solid(16, 8, Green, Amber, 1500));

        var (images, delays, loops) = Walk(gif);
        Assert.Equal(3, images.Count);
        Assert.Equal(new[] { 10, 25, 150 }, delays);
        Assert.True(loops);
        foreach (int at in images)
        {
            Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(gif.AsSpan(at + 5)));
            Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(gif.AsSpan(at + 7)));
            Assert.NotEqual(0, gif[at + 9] & 0x80); // each frame carries its own color table
        }
    }

    [Fact]
    public void RoundTrip_DecodesEveryFrameWithItsColors()
    {
        var frames = new[] { Solid(24, 12, Black, Green, 100), Solid(24, 12, Black, Amber, 200), Solid(24, 12, Amber, Green, 300) };
        var gif = Encode(24, 12, frames);

        using var codec = SKCodec.Create(new MemoryStream(gif));
        Assert.Equal(3, codec.FrameCount);
        Assert.Equal(new[] { 100, 200, 300 }, codec.FrameInfo.Select(f => f.Duration));
        var expected = new[] { (Green, Black), (Amber, Black), (Green, Amber) };
        for (int f = 0; f < 3; f++)
        {
            var pixels = DecodeFrame(codec, f);
            Assert.Equal(expected[f].Item1, pixels[0]);           // row 0 is a stripe
            Assert.Equal(expected[f].Item2, pixels[24 * 1 + 5]);  // row 1 is the fill
            Assert.Equal(expected[f].Item1, pixels[24 * 4 + 23]); // row 4 is a stripe again
        }
    }

    [Fact]
    public void RoundTrip_NoiseSurvivesCodeWidthGrowthAndDictionaryResets()
    {
        // 256 distinct colors in random order: the LZW dictionary fills up (4096 codes) several times.
        const int width = 160, height = 120;
        var palette = Enumerable.Range(0, 256).Select(i => new Rgb((byte)i, (byte)(255 - i), (byte)(i * 7))).ToArray();
        var random = new Random(42);
        var indices = new byte[width * height];
        random.NextBytes(indices);
        var gif = Encode(width, height, new GifFrame(indices, palette, 100));

        using var codec = SKCodec.Create(new MemoryStream(gif));
        Assert.Equal(1, codec.FrameCount);
        var pixels = DecodeFrame(codec, 0);
        for (int i = 0; i < indices.Length; i++) Assert.Equal(palette[indices[i]], pixels[i]);
    }

    [Fact]
    public void Quantize_KeepsExactColorsWhenTheyFit()
    {
        var pixels = new[] { Black, Green, Amber, Green, Black };
        var frame = GifFrame.FromPixels(pixels, 100);

        Assert.Equal(3, frame.Palette.Count);
        for (int i = 0; i < pixels.Length; i++) Assert.Equal(pixels[i], frame.Palette[frame.Indices[i]]);
    }

    [Fact]
    public void Quantize_ReducesToAtMost256ColorsCloseToTheSource()
    {
        // A smooth 64×64×4 gradient: 16384 colors.
        var pixels = new Rgb[128 * 128];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Rgb((byte)(i % 128 * 2), (byte)(i / 128 * 2), (byte)(i % 4 * 60));
        var frame = GifFrame.FromPixels(pixels, 100);

        Assert.InRange(frame.Palette.Count, 2, 256);
        for (int i = 0; i < pixels.Length; i++)
        {
            var q = frame.Palette[frame.Indices[i]];
            int error = Math.Abs(q.R - pixels[i].R) + Math.Abs(q.G - pixels[i].G) + Math.Abs(q.B - pixels[i].B);
            Assert.True(error < 80, $"pixel {i}: {pixels[i]} became {q}");
        }
    }

    [Fact]
    public void Encode_RejectsMismatchedFrames()
    {
        Assert.Throws<ArgumentException>(() => Encode(10, 10, Solid(5, 5, Black, Green, 100)));
        Assert.Throws<ArgumentException>(() => Encode(10, 10));
    }

    private static Rgb[] DecodeFrame(SKCodec codec, int frame)
    {
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels(), new SKCodecOptions(frame));
        Assert.Equal(SKCodecResult.Success, result);
        var bytes = bitmap.GetPixelSpan();
        var pixels = new Rgb[info.Width * info.Height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Rgb(bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2]);
        return pixels;
    }
}
