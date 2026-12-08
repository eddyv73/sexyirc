using System.Text;

namespace SexyIRC.GifMaker;

/// <summary>
/// A minimal GIF89a writer: looping animation, one local color table per frame (no global table), a graphic control
/// extension with the frame's delay, and LZW-compressed image data in 255-byte sub-blocks.
/// </summary>
public static class GifEncoder
{
    private const int MaxCode = 4095; // 12-bit LZW codes

    public static void Encode(Stream output, int width, int height, IReadOnlyList<GifFrame> frames)
    {
        if (frames.Count == 0) throw new ArgumentException("an animation needs at least one frame", nameof(frames));
        if (width is < 1 or > ushort.MaxValue || height is < 1 or > ushort.MaxValue)
            throw new ArgumentException($"bad size {width}x{height}");
        foreach (var frame in frames)
        {
            if (frame.Indices.Length != width * height)
                throw new ArgumentException($"a frame has {frame.Indices.Length} pixels, expected {width * height}", nameof(frames));
            if (frame.Palette.Count is < 1 or > 256)
                throw new ArgumentException($"a frame has {frame.Palette.Count} colors", nameof(frames));
        }

        var w = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        w.Write("GIF89a"u8);
        // Logical screen descriptor: size, no global color table, background 0, square pixels.
        w.Write((ushort)width);
        w.Write((ushort)height);
        w.Write((byte)0);
        w.Write((byte)0);
        w.Write((byte)0);
        // NETSCAPE2.0 application extension: loop forever.
        w.Write([0x21, 0xFF, 0x0B]);
        w.Write("NETSCAPE2.0"u8);
        w.Write([0x03, 0x01, 0x00, 0x00, 0x00]);

        foreach (var frame in frames)
        {
            // Graphic control extension: disposal 1 (leave in place), no transparency, delay in 1/100 s.
            w.Write([0x21, 0xF9, 0x04, 0x04]);
            w.Write((ushort)Math.Clamp((frame.DelayMs + 5) / 10, 0, ushort.MaxValue));
            w.Write([0x00, 0x00]);

            // Image descriptor with a local color table of 2^bits entries.
            int bits = 1;
            while (1 << bits < frame.Palette.Count) bits++;
            w.Write((byte)0x2C);
            w.Write((ushort)0);
            w.Write((ushort)0);
            w.Write((ushort)width);
            w.Write((ushort)height);
            w.Write((byte)(0x80 | (bits - 1)));
            for (int i = 0; i < 1 << bits; i++)
            {
                var c = i < frame.Palette.Count ? frame.Palette[i] : default;
                w.Write([c.R, c.G, c.B]);
            }

            int minCodeSize = Math.Max(2, bits);
            w.Write((byte)minCodeSize);
            WriteSubBlocks(w, Lzw(frame.Indices, minCodeSize));
        }

        w.Write((byte)0x3B);
        w.Flush();
    }

    private static void WriteSubBlocks(BinaryWriter w, byte[] data)
    {
        for (int at = 0; at < data.Length; at += 255)
        {
            int n = Math.Min(255, data.Length - at);
            w.Write((byte)n);
            w.Write(data, at, n);
        }
        w.Write((byte)0);
    }

    /// <summary>GIF-flavoured LZW: variable code width starting at minCodeSize + 1, LSB-first bit packing,
    /// a clear code first and whenever the 12-bit table fills up, and an end-of-information code.</summary>
    private static byte[] Lzw(byte[] indices, int minCodeSize)
    {
        var bits = new BitWriter();
        int clear = 1 << minCodeSize, end = clear + 1;
        int next = end + 1, codeSize = minCodeSize + 1;
        var table = new Dictionary<int, int>();

        bits.Write(clear, codeSize);
        int prefix = indices[0];
        for (int i = 1; i < indices.Length; i++)
        {
            int k = indices[i];
            int key = (prefix << 8) | k;
            if (table.TryGetValue(key, out int code))
            {
                prefix = code;
                continue;
            }
            bits.Write(prefix, codeSize);
            if (next <= MaxCode)
            {
                table[key] = next;
                // The decoder adds this entry one code later, so the width grows once this code no longer fits.
                if (next >= 1 << codeSize) codeSize++;
                next++;
            }
            else
            {
                bits.Write(clear, codeSize);
                table.Clear();
                next = end + 1;
                codeSize = minCodeSize + 1;
            }
            prefix = k;
        }
        bits.Write(prefix, codeSize);
        bits.Write(end, codeSize);
        return bits.ToArray();
    }

    private sealed class BitWriter
    {
        private readonly MemoryStream _bytes = new();
        private int _buffer, _count;

        public void Write(int code, int width)
        {
            _buffer |= code << _count;
            _count += width;
            while (_count >= 8)
            {
                _bytes.WriteByte((byte)_buffer);
                _buffer >>= 8;
                _count -= 8;
            }
        }

        public byte[] ToArray()
        {
            if (_count > 0) _bytes.WriteByte((byte)_buffer);
            _count = 0;
            _buffer = 0;
            return _bytes.ToArray();
        }
    }
}
