namespace SexyIRC.GifMaker;

/// <summary>
/// Reduces true-color pixels to a palette of at most 256 colors. Frames that already use few colors keep them
/// exactly; otherwise median cut: the box of distinct colors with the widest channel range is split at the
/// pixel-weighted median until there are enough boxes, and each box becomes its weighted mean color.
/// </summary>
public static class ColorQuantizer
{
    public static (Rgb[] Palette, byte[] Indices) Quantize(ReadOnlySpan<Rgb> pixels, int maxColors = 256)
    {
        if (maxColors is < 2 or > 256) throw new ArgumentOutOfRangeException(nameof(maxColors));

        var histogram = new Dictionary<int, int>();
        foreach (var p in pixels)
        {
            int key = Pack(p);
            histogram[key] = histogram.GetValueOrDefault(key) + 1;
        }

        Rgb[] palette;
        Dictionary<int, byte> lookup;
        if (histogram.Count <= maxColors)
        {
            palette = histogram.Keys.Select(Unpack).ToArray();
            lookup = histogram.Keys.Select((key, i) => (key, i)).ToDictionary(e => e.key, e => (byte)e.i);
        }
        else
        {
            palette = MedianCut(histogram.Select(e => (Color: Unpack(e.Key), Count: e.Value)).ToArray(), maxColors);
            lookup = histogram.Keys.ToDictionary(key => key, key => Nearest(palette, Unpack(key)));
        }

        var indices = new byte[pixels.Length];
        for (int i = 0; i < pixels.Length; i++) indices[i] = lookup[Pack(pixels[i])];
        return (palette, indices);
    }

    private static int Pack(Rgb c) => (c.R << 16) | (c.G << 8) | c.B;

    private static Rgb Unpack(int key) => new((byte)(key >> 16), (byte)(key >> 8), (byte)key);

    private static Rgb[] MedianCut((Rgb Color, int Count)[] colors, int maxColors)
    {
        var boxes = new List<ArraySegment<(Rgb Color, int Count)>> { colors };
        while (boxes.Count < maxColors)
        {
            int best = -1, bestRange = 0, bestChannel = 0;
            for (int b = 0; b < boxes.Count; b++)
            {
                if (boxes[b].Count < 2) continue;
                for (int ch = 0; ch < 3; ch++)
                {
                    int lo = 255, hi = 0;
                    foreach (var (color, _) in boxes[b])
                    {
                        int v = Channel(color, ch);
                        lo = Math.Min(lo, v);
                        hi = Math.Max(hi, v);
                    }
                    if (hi - lo > bestRange) (best, bestRange, bestChannel) = (b, hi - lo, ch);
                }
            }
            if (best < 0) break;

            var box = boxes[best];
            box.AsSpan().Sort((x, y) => Channel(x.Color, bestChannel).CompareTo(Channel(y.Color, bestChannel)));
            long total = 0;
            foreach (var (_, count) in box) total += count;
            long seen = 0;
            int split = 1;
            for (int i = 0; i < box.Count - 1; i++)
            {
                seen += box[i].Count;
                split = i + 1;
                if (seen * 2 >= total) break;
            }
            boxes[best] = box[..split];
            boxes.Add(box[split..]);
        }

        return boxes.Select(box =>
        {
            long r = 0, g = 0, b = 0, n = 0;
            foreach (var (color, count) in box)
            {
                r += color.R * (long)count;
                g += color.G * (long)count;
                b += color.B * (long)count;
                n += count;
            }
            return new Rgb((byte)((r + n / 2) / n), (byte)((g + n / 2) / n), (byte)((b + n / 2) / n));
        }).ToArray();
    }

    private static int Channel(Rgb c, int channel) => channel switch { 0 => c.R, 1 => c.G, _ => c.B };

    private static byte Nearest(Rgb[] palette, Rgb c)
    {
        int best = 0, bestDistance = int.MaxValue;
        for (int i = 0; i < palette.Length; i++)
        {
            int dr = palette[i].R - c.R, dg = palette[i].G - c.G, db = palette[i].B - c.B;
            int d = 2 * dr * dr + 4 * dg * dg + 3 * db * db;
            if (d < bestDistance) (best, bestDistance) = (i, d);
        }
        return (byte)best;
    }
}
