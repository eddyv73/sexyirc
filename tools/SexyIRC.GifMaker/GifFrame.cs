namespace SexyIRC.GifMaker;

public readonly record struct Rgb(byte R, byte G, byte B);

/// <summary>One GIF frame: a palette of up to 256 colors, one palette index per pixel, and how long it stays.</summary>
public sealed record GifFrame(byte[] Indices, IReadOnlyList<Rgb> Palette, int DelayMs)
{
    /// <summary>Quantizes true-color pixels to this frame's own palette.</summary>
    public static GifFrame FromPixels(ReadOnlySpan<Rgb> pixels, int delayMs)
    {
        var (palette, indices) = ColorQuantizer.Quantize(pixels);
        return new GifFrame(indices, palette, delayMs);
    }
}
