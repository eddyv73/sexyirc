using System.Text;
using SexyIRC.App.Model.Dcc;

namespace SexyIRC.Tests;

public class DccFileNameTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("sexyirc-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("foto.png", "foto.png")]
    [InlineData("foto de bob.png", "foto de bob.png")]
    [InlineData("#lobby [1].txt", "#lobby [1].txt")]
    [InlineData("console.txt", "console.txt")]
    [InlineData("../x", null)] [InlineData("..", null)] [InlineData("a/b", null)] [InlineData("a\\b", null)]
    [InlineData("a..b", null)]
    [InlineData("a:b", null)] [InlineData("a<b", null)] [InlineData("a>b", null)] [InlineData("a\"b", null)]
    [InlineData("a|b", null)] [InlineData("a?b", null)] [InlineData("a*b", null)]
    [InlineData(".bashrc", null)] [InlineData("foto.png.", null)] [InlineData("foto.png ", null)]
    [InlineData("con.txt", null)] [InlineData("LPT1", null)] [InlineData("Nul.tar.gz", null)] [InlineData("Con", null)] [InlineData("COM1.log", null)]
    [InlineData("a\u0007b", null)] [InlineData("\u202Egpj.exe", null)] [InlineData("a\u200Bb", null)] [InlineData("a\u0000b", null)]
    [InlineData("", null)] [InlineData("   ", null)]
    [InlineData(" foto.png", null)] [InlineData("a\u2028b", null)] [InlineData("a\u2029b", null)]
    [InlineData("con .txt", null)] [InlineData("Nul. .txt", null)] [InlineData("CONIN$", null)] [InlineData("conout$.txt", null)]
    [InlineData("Clock$", null)] [InlineData("com0", null)] [InlineData("LPT0.log", null)]
    [InlineData("com\u00B9.txt", null)] [InlineData("LPT\u00B3", null)] [InlineData("com10.txt", "com10.txt")]
    public void Sanitize(string offered, string? expected) => Assert.Equal(expected, DccFileName.Sanitize(offered));

    [Fact] public void Sanitize_CapsUtf8Bytes_KeepingTheExtension()
    {
        foreach (var offered in new[] { new string('a', 300) + ".png", new string('é', 150) + ".png" })
        {
            var r = DccFileName.Sanitize(offered);
            Assert.NotNull(r);
            Assert.True(Encoding.UTF8.GetByteCount(r) <= DccFileName.MaxBytes);
            Assert.EndsWith(".png", r);
            Assert.True(Encoding.UTF8.GetByteCount(r) > DccFileName.MaxBytes - 4);
        }
    }

    [Fact] public void Sanitize_RechecksTheCappedName()
    {
        Assert.Null(DccFileName.Sanitize("con" + new string(' ', 300) + ".png"));   // would become "con.png"
        Assert.Null(DccFileName.Sanitize(new string(' ', 300) + ".png"));          // would become ".png"
        Assert.Equal("a.png", DccFileName.Sanitize("a" + new string(' ', 300) + "b.png"));   // still safe after the cut
    }

    [Fact] public void Sanitize_RefusesUnpairedSurrogates()
    {
        Assert.Null(DccFileName.Sanitize("a" + '\uD800' + "b.png"));
        Assert.Null(DccFileName.Sanitize('\uDC00' + "a.png"));
        Assert.Null(DccFileName.Sanitize("a.png" + '\uD83D'));
        Assert.Equal("a\U0001F600.png", DccFileName.Sanitize("a\U0001F600.png"));
    }

    [Fact] public void Sanitize_CapNeverSplitsASurrogatePair()
    {
        var r = DccFileName.Sanitize(string.Concat(Enumerable.Repeat("\U0001F600", 100)) + ".png");
        Assert.NotNull(r);
        Assert.True(Encoding.UTF8.GetByteCount(r) <= DccFileName.MaxBytes);
        Assert.EndsWith(".png", r);
        Assert.DoesNotContain('�', Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(r)));
        Assert.Equal(0, r.Replace(".png", "").Length % 2);
    }

    [Fact] public void Sanitize_LongExtension_CutsTheWholeName()
    {
        var r = DccFileName.Sanitize("a." + new string('x', 300));
        Assert.NotNull(r);
        Assert.True(Encoding.UTF8.GetByteCount(r) <= DccFileName.MaxBytes);
        Assert.StartsWith("a.xxx", r);
    }

    [Fact] public void FreePath_AddsTheFirstFreeNumber()
    {
        File.WriteAllText(Path.Combine(_dir, "foto.png"), "");
        File.WriteAllText(Path.Combine(_dir, "foto (1).png"), "");
        File.WriteAllText(Path.Combine(_dir, "README"), "");
        File.WriteAllText(Path.Combine(_dir, "foto.tar.gz"), "");
        Assert.Equal(Path.Combine(_dir, "foto (2).png"), DccFileName.FreePath(_dir, "foto.png"));
        Assert.Equal(Path.Combine(_dir, "README (1)"), DccFileName.FreePath(_dir, "README"));
        Assert.Equal(Path.Combine(_dir, "nuevo.png"), DccFileName.FreePath(_dir, "nuevo.png"));
        Assert.Equal(Path.Combine(_dir, "foto.tar (1).gz"), DccFileName.FreePath(_dir, "foto.tar.gz"));
        Assert.Equal(4, Directory.GetFiles(_dir).Length);   // creates nothing
    }

    [Fact] public void FreePath_CountsADirectoryAsTaken()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "foto.png"));
        Assert.Equal(Path.Combine(_dir, "foto (1).png"), DccFileName.FreePath(_dir, "foto.png"));
    }

    [Theory][InlineData("../x")][InlineData("..")][InlineData("a/b")][InlineData("")][InlineData(".")]
    public void FreePath_RefusesNamesOutsideTheFolder(string name) =>
        Assert.Throws<ArgumentException>(() => DccFileName.FreePath(_dir, name));

    [Fact] public void FreePath_RefusesAnAbsoluteName() =>
        Assert.Throws<ArgumentException>(() => DccFileName.FreePath(_dir, Path.Combine(Path.GetTempPath(), "x")));

    [Fact] public void FreePath_Throws_After999()
    {
        File.WriteAllText(Path.Combine(_dir, "x"), "");
        for (int i = 1; i <= 999; i++) File.WriteAllText(Path.Combine(_dir, $"x ({i})"), "");
        Assert.Throws<IOException>(() => DccFileName.FreePath(_dir, "x"));
    }

    [Fact] public void ResolveLocalPath()
    {
        Assert.Equal("/home/nova/foto.png", DccFileName.ResolveLocalPath("~/foto.png", "/home/nova"));
        Assert.Null(DccFileName.ResolveLocalPath("foto.png", "/home/nova"));
        Assert.Null(DccFileName.ResolveLocalPath("", "/home/nova"));
        Assert.Null(DccFileName.ResolveLocalPath("~bob/foto.png", "/home/nova"));
        var abs = Path.Combine(_dir, "foto.png");
        Assert.Equal(abs, DccFileName.ResolveLocalPath(abs, "/home/nova"));
    }

    [Fact] public void ForOffer_ReplacesQuotes()
    {
        Assert.Equal("a_b.png", DccFileName.ForOffer("/tmp/a\"b.png"));
        Assert.Equal("a_b_c.png", DccFileName.ForOffer("/tmp/a\u0007b\u202Ec.png"));
        Assert.Equal("foto de bob.png", DccFileName.ForOffer("/tmp/foto de bob.png"));
    }
}
