using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class HighlightTests
{
    [Theory]
    [InlineData("el bouncer cayó", true)]
    [InlineData("BOUNCER", true)]
    [InlineData("bouncers", false)]
    [InlineData("nada", false)]
    public void Matches_WholeWords(string text, bool hit) => Assert.Equal(hit, HighlightWords.Matches(["bouncer"], text));

    [Theory]
    [InlineData("  Bouncer extra ", "bouncer")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void Normalize_FirstWordLowercase(string input, string? expected) => Assert.Equal(expected, HighlightWords.Normalize(input));

    [Fact]
    public async Task HighlightedWord_CountsAsMention_AndRings()
    {
        var sound = new FakeAlertSound();
        var h = await SessionHarness.ConnectedAsync(new HarnessOptions(Sound: sound), "#lobby", "#dev");
        h.Manager.Active = h.Buffer("#dev");
        Assert.True(h.Manager.AddHighlight("bouncer"));
        Assert.Equal(1, h.Saves);
        h.Receive(":alice!a@h PRIVMSG #lobby :el bouncer cayó");
        Assert.True(h.Buffer("#lobby").Lines[^1].IsMention);
        Assert.True(h.Buffer("#lobby").HasMention);
        Assert.Equal(1, sound.Plays);
        Assert.Equal(["bouncer"], h.Config.Highlights);
    }

    [Fact]
    public async Task Commands_AddDelList()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        var p = new CommandProcessor(h.Manager);
        var b = h.Buffer("#lobby");
        p.Execute(b, "/highlight list");
        Assert.Equal("no hay palabras resaltadas", b.Lines[^1].Text);
        p.Execute(b, "/highlight add bouncer");
        Assert.Equal("palabra resaltada: bouncer", b.Lines[^1].Text);
        p.Execute(b, "/highlight add Bouncer");
        Assert.Equal("ya resaltas bouncer", b.Lines[^1].Text);          // se muestra la forma guardada (minúsculas)
        p.Execute(b, "/highlight list");
        Assert.Equal("palabras resaltadas: bouncer", b.Lines[^1].Text);
        p.Execute(b, "/highlight del BOUNCER");
        Assert.Equal("ya no resaltas bouncer", b.Lines[^1].Text);
        p.Execute(b, "/highlight del bouncer");
        Assert.Equal("no resaltabas bouncer", b.Lines[^1].Text);
        p.Execute(b, "/highlight");
        Assert.Equal("Uso: /highlight add|del|list palabra", b.Lines[^1].Text);
    }

    [Fact]
    public async Task OwnLine_IsNotAMention()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby");
        h.Manager.AddHighlight("bouncer");
        h.Receive(":nova!u@h PRIVMSG #lobby :mi bouncer");
        Assert.False(h.Buffer("#lobby").Lines[^1].IsMention);
    }

    [Fact]
    public void OldConfig_LoadsEmptyHighlights()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sexyirc-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "networks.json");
            File.WriteAllText(path, """{"Nick":"nova","Networks":[{"Name":"homelab","Host":"irc.example"}]}""");
            Assert.Empty(NetworkConfig.Load(path).Highlights);
        }
        finally { Directory.Delete(dir, true); }
    }
}
