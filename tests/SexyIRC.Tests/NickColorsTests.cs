using System.Text;
using SexyIRC.App.Model;

namespace SexyIRC.Tests;

public class NickColorsTests
{
    private static uint Fnv(byte[] b) { uint h = 2166136261u; foreach (var x in b) { h ^= x; h *= 16777619u; } return h; }
    private static string Expected(string lowered) => NickColors.Palette[(int)(Fnv(Encoding.UTF8.GetBytes(lowered)) % 8)];

    [Fact]
    public void For_HashesUtf8Bytes() => Assert.Equal(Expected("ñandú"), NickColors.For("ñandú"));

    [Fact]
    public void For_NonAsciiLetters_AreNotFolded() => Assert.Equal(Expected("Ñandú"), NickColors.For("Ñandú"));

    [Fact]
    public void NickColors_For_IsStableAndCaseInsensitive()
    {
        Assert.Equal(NickColors.For("Nova"), NickColors.For("nova"));
        Assert.Equal(NickColors.For("nova"), NickColors.For("nova"));
        Assert.Contains(NickColors.For("someone"), NickColors.Palette);
    }

    [Fact]
    public void NickColors_Palette_HasEightIncludingRequired()
    {
        Assert.Equal(8, NickColors.Palette.Count);
        Assert.Equal(8, NickColors.Palette.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var c in new[] { "#7FD1C2", "#E9A86F", "#A9B8FF" })
            Assert.Contains(c, NickColors.Palette, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void NickColors_Palette_MeetsContrast()
    {
        var bg = Luminance("#0A0C0B");
        foreach (var hex in NickColors.Palette)
        {
            var l = Luminance(hex);
            var ratio = (Math.Max(l, bg) + 0.05) / (Math.Min(l, bg) + 0.05);
            Assert.True(ratio >= 4.5, $"{hex} contrast {ratio:F2}");
        }
    }

    private static double Luminance(string hex)
    {
        static double Lin(int v)
        {
            var c = v / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        var r = Convert.ToInt32(hex.Substring(1, 2), 16);
        var g = Convert.ToInt32(hex.Substring(3, 2), 16);
        var b = Convert.ToInt32(hex.Substring(5, 2), 16);
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }
}
