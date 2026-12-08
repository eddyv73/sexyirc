using SexyIRC.App.Model;

namespace SexyIRC.Tests;

public class MircColorsTests
{
    public static IEnumerable<object[]> Codes() => Enumerable.Range(0, 99).Select(c => new object[] { c });

    [Theory, MemberData(nameof(Codes))]
    public void Foreground_MeetsAaAgainstTheBackground(int code) =>
        Assert.True(MircColors.Contrast(MircColors.Foreground(code), MircColors.Background) >= MircColors.MinContrast,
            $"{code}: {MircColors.Foreground(code)}");

    [Fact] public void EveryCombination_IsReadable()
    {
        int?[] codes = [null, .. Enumerable.Range(0, 99).Select(i => (int?)i)];
        foreach (var fg in codes)
        foreach (var bg in codes)
        foreach (var reverse in new[] { false, true })
        {
            var (f, b) = MircColors.Resolve(new MircStyle(false, false, false, false, false, reverse, fg, bg));
            if (f is null && b is null) continue;
            Assert.True(MircColors.Contrast(f ?? MircColors.DefaultText, b ?? MircColors.Background) >= MircColors.MinContrast,
                $"fg {fg} bg {bg} rev {reverse}");
        }
    }

    [Fact] public void ReadableColors_AreKept()
    {
        Assert.Equal("#FFFFFF", MircColors.Foreground(0));
        Assert.Equal("#FFFF00", MircColors.Foreground(8));
        Assert.NotEqual("#000000", MircColors.Foreground(1));
        Assert.Equal((null, null), MircColors.Resolve(default));
        Assert.Equal(21.0, Math.Round(MircColors.Contrast("#FFFFFF", "#000000"), 1));
    }
}
