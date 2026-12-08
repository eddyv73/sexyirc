using Avalonia;
using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

public class LinksTests
{
    static string[] Targets(string text) => LinkFinder.Find(text).Select(l => l.Target).ToArray();

    [Theory]
    [InlineData("mira https://example.org/a.", "https://example.org/a")]
    [InlineData("(ver https://example.org/a_(b))", "https://example.org/a_(b)")]
    [InlineData("<https://example.org>", "https://example.org")]
    [InlineData("HTTP://EXAMPLE.ORG/x, y", "HTTP://EXAMPLE.ORG/x")]
    [InlineData("ircs://irc.homelab.example:6697/#lobby!", "ircs://irc.homelab.example:6697/#lobby")]
    public void Url_TrimsSentencePunctuation(string text, string url) => Assert.Equal([url], Targets(text));

    [Theory]
    [InlineData("ven a #lobby, ahora", "#lobby")]
    [InlineData("(#dev)", "#dev")]
    [InlineData("#lobby", "#lobby")]
    public void Channel(string text, string channel)
    {
        var l = Assert.Single(LinkFinder.Find(text));
        Assert.Equal((LinkKind.Channel, channel), (l.Kind, l.Target));
    }

    [Theory]
    [InlineData("issue#12 y # solo")]
    [InlineData("ftp://example.org javascript:alert(1) file:///etc/passwd")]
    public void NotLinks(string text) => Assert.Empty(LinkFinder.Find(text));

    [Fact] public void ChannelInsideUrl_IsPartOfTheUrl() =>
        Assert.Equal(["https://example.org/#lobby"], Targets("https://example.org/#lobby"));

    [Fact] public void ForLine_OffsetsActionsAndFindsTheAction()
    {
        var act = new BufferLine(DateTimeOffset.UtcNow, LineKind.Action, "alice", "mira #dev", false, false, false);
        Assert.Equal("alice mira ".Length, LinkFinder.ForLine(act)[0].Start);
        var save = new BufferLine(DateTimeOffset.UtcNow, LineKind.System, "", "red sin guardar · [guardar red]", false, false, false,
            Action: LineAction.SaveNetwork);
        var l = LinkFinder.ForLine(save).Single();
        Assert.Equal((LinkKind.Action, "SaveNetwork", "[guardar red]"), (l.Kind, l.Target, save.Text.Substring(l.Start, l.Length)));
        Assert.Null(LinkFinder.At(LinkFinder.ForLine(save), 0));
    }

    [Fact] public void TwoActions_AreTheTwoTrailingBrackets_WithTheirId()
    {
        var l = new BufferLine(DateTimeOffset.UtcNow, LineKind.System, "", "dcc: bob ofrece [aceptar].png (5 B) · [aceptar] [rechazar]",
            false, false, false, Action: LineAction.DccAccept, Action2: LineAction.DccReject, ActionId: 7);
        var actions = LinkFinder.ForLine(l).Where(x => x.Kind == LinkKind.Action).ToList();
        Assert.Equal([("DccAccept", "[aceptar]", 7), ("DccReject", "[rechazar]", 7)],
            actions.Select(a => (a.Target, l.Text.Substring(a.Start, a.Length), a.ActionId)));
        Assert.True(actions[0].Start > l.Text.IndexOf("·", StringComparison.Ordinal));   // el nombre no es un enlace
    }

    [Fact] public void ActionLine_SkipsLinkFinder_SoTheNameMakesNoLinks()
    {
        var l = new BufferLine(DateTimeOffset.UtcNow, LineKind.System, "", "dcc: bob ofrece #evil https://x.example (5 B) · [aceptar] [rechazar]",
            false, false, false, Action: LineAction.DccAccept, Action2: LineAction.DccReject, ActionId: 1);
        Assert.Equal(2, LinkFinder.ForLine(l).Count);                                      // exactamente las dos acciones, ni #evil ni la URL
        Assert.All(LinkFinder.ForLine(l), x => Assert.Equal(LinkKind.Action, x.Kind));
    }

    [Theory]
    [InlineData("https://example.org/a", true)]
    [InlineData("irc://irc.homelab.example/lobby", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("https://exa mple.org", false)]
    [InlineData("https://example.org/\u0007", false)]
    [InlineData("example.org", false)]
    public void Policy_OnlyFourSchemes(string target, bool opens) => Assert.Equal(opens, LinkPolicy.ToUri(target) is not null);

    [Theory]
    [InlineData(0, 0, 1, true)]
    [InlineData(3, 2, 1, true)]
    [InlineData(5, 0, 1, false)]       // arrastre
    [InlineData(0, 0, 2, false)]       // doble clic selecciona la palabra
    public void Gesture(double dx, double dy, int clicks, bool click) =>
        Assert.Equal(click, LinkGesture.IsClick(new Point(10, 10), new Point(10 + dx, 10 + dy), clicks));

    [Fact]
    public void LauncherArgument_OnWindows_EscapesCommas_ElsewhereUnchanged()
    {
        var uri = new Uri("https://example.org/a,b?q=1,2");
        Assert.Equal("https://example.org/a%2Cb?q=1%2C2", SystemLinkLauncher.Argument(uri, windows: true));
        Assert.Equal("https://example.org/a,b?q=1,2", SystemLinkLauncher.Argument(uri, windows: false));
    }
}
