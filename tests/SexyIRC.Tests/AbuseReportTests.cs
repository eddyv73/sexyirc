using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>/report and its mailto link (App Store guideline 1.2: users can report abuse); support contact.</summary>
public class AbuseReportTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    private static BufferLine Line(string nick, string text, int minute = 0, LineKind kind = LineKind.Message, bool self = false) =>
        new(T0.AddMinutes(minute), kind, nick, text, IsSelf: self, IsHistory: false, IsMention: false);

    private static string Body(string mailto)
    {
        int i = mailto.IndexOf("&body=", StringComparison.Ordinal);
        return mailto[(i + "&body=".Length)..];
    }

    [Fact]
    public void MailTo_AddressSubjectAndEncodedBody()
    {
        var lines = new[]
        {
            Line("troll", "hola & adiós?", 1),
            Line("ana", "no soy yo", 2),
            Line("Troll", "te voy a #molestar", 3, LineKind.Action),
            Line("troll", "aviso", 4, LineKind.Notice),
            Line("troll", "se fue", 5, LineKind.Quit),
        };

        string mailto = AbuseReport.MailTo("Libera.Chat", "#dev", "troll", "spam y acoso", lines);

        Assert.StartsWith($"mailto:{AppInfo.SupportEmail}?subject=SexyIRC%3A%20reporte%20de%20abuso&body=", mailto);
        string body = Body(mailto);
        Assert.DoesNotContain(" ", body);
        Assert.DoesNotContain("&", body);
        Assert.DoesNotContain("#", body);
        Assert.DoesNotContain("?", body);
        string text = Uri.UnescapeDataString(body);
        Assert.Contains("red: Libera.Chat\r\n", text);
        Assert.Contains("canal o buffer: #dev\r\n", text);
        Assert.Contains("nick reportado: troll\r\n", text);
        Assert.Contains("motivo: spam y acoso\r\n", text);
        Assert.Contains("[2026-12-18 10:01:00] <troll> hola & adiós?", text);
        Assert.Contains("[2026-12-18 10:03:00] * Troll te voy a #molestar", text);
        Assert.Contains("[2026-12-18 10:04:00] -troll- aviso", text);
        Assert.DoesNotContain("no soy yo", text);
        Assert.DoesNotContain("se fue", text);
    }

    [Fact]
    public void MailTo_SurvivesUriAndTheLauncherArgument()
    {
        string mailto = AbuseReport.MailTo("homelab", "#dev", "bob", "ñandú 🦤", [Line("bob", "línea\ncon salto")]);
        var uri = new Uri(mailto);
        Assert.Equal("mailto", uri.Scheme);
        Assert.Equal(mailto, SystemLinkLauncher.Argument(uri, windows: false));
        Assert.Contains("motivo: ñandú 🦤", Uri.UnescapeDataString(Body(mailto)));
        Assert.Contains("<bob> línea con salto", Uri.UnescapeDataString(Body(mailto)));
    }

    [Fact]
    public void MailTo_KeepsTheLast20Lines_AndTruncatesOldestToFit()
    {
        var lines = Enumerable.Range(0, 60).Select(i => Line("bob", $"mensaje {i:00} " + new string('x', 150), i)).ToList();

        string mailto = AbuseReport.MailTo("homelab", "#dev", "bob", "flood", lines);
        string body = Body(mailto);
        string text = Uri.UnescapeDataString(body);

        Assert.True(body.Length <= AbuseReport.MaxBody, $"body {body.Length}");
        Assert.Contains("mensaje 59", text);                 // the newest always stays
        Assert.DoesNotContain("mensaje 39", text);           // older than the last 20
        Assert.DoesNotContain("mensaje 40", text);           // dropped to fit, oldest first
        var kept = text.Split("\r\n").Where(l => l.Contains("<bob>", StringComparison.Ordinal)).ToList();
        Assert.True(kept.Count is > 0 and < 20);
        Assert.Equal(kept.OrderBy(l => l, StringComparer.Ordinal), kept);
    }

    [Fact]
    public void MailTo_HugeReason_StillFits()
    {
        string mailto = AbuseReport.MailTo("homelab", "#dev", "bob", string.Concat(Enumerable.Repeat("😡", 400)), [Line("bob", "x")]);
        Assert.True(Body(mailto).Length <= AbuseReport.MaxBody);
        _ = new Uri(mailto);
    }

    [Fact]
    public void MailTo_WithoutNick_AsksToDescribe()
    {
        string text = Uri.UnescapeDataString(Body(AbuseReport.MailTo("homelab", "#dev", null, null, [Line("bob", "hola")])));
        Assert.Contains("nick reportado: (sin especificar)", text);
        Assert.Contains("motivo: (sin especificar)", text);
        Assert.Contains("describe aquí lo ocurrido", text);
        Assert.DoesNotContain("hola", text);

        string none = Uri.UnescapeDataString(Body(AbuseReport.MailTo("homelab", "#dev", "carla", "", [Line("bob", "hola")])));
        Assert.Contains("no hay líneas recientes de carla", none);
    }

    [Fact]
    public void LinesBy_SkipsOwnLinesAndOthers()
    {
        var lines = new[] { Line("bob", "a"), Line("bob", "b", self: true), Line("ana", "c"), Line("BOB", "d") };
        Assert.Equal(["a", "d"], AbuseReport.LinesBy(lines, "bob").Select(l => l.Text));
    }

    [Fact]
    public void Catalog_ReportSitsWithIgnore_AndWorksOffline()
    {
        var report = CommandCatalog.Find("report")!;
        Assert.Equal("/report [nick] [motivo]", report.Usage);
        Assert.False(report.NeedsConnection);
        var otros = CommandCatalog.Groups.Single(g => g.Group == "otros").Names;
        Assert.Equal(Array.IndexOf(otros, "unignore") + 1, Array.IndexOf(otros, "report"));
    }

    [Fact]
    public void NickMenu_OffersReport()
    {
        var menu = NickMenu.For(new NickRow("", "bob", "", IsSelf: false, IsOp: false, IsVoice: false), iAmOp: false);
        Assert.Equal("/report bob", menu.Single(e => e.Header == "reportar abuso…").Command);
        Assert.Equal("ignorar", menu[^2].Header);
    }

    [Fact]
    public void Support_Constants()
    {
        Assert.Equal("contact@wister.mx", AppInfo.SupportEmail);
        Assert.Equal("https://github.com/eddyv73/sexyirc/issues", AppInfo.SupportUrl);
        Assert.Equal("mailto:contact@wister.mx?subject=SexyIRC%3A%20soporte", AppInfo.SupportMailTo.AbsoluteUri);
        Assert.Contains(AppInfo.SupportEmail, UiText.SupportLine);
        Assert.Contains(AppInfo.SupportEmail, UiText.TermsText);
    }

    [Fact]
    public void TermsText_SaysWhatAppleAsks()
    {
        string t = UiText.TermsText;
        Assert.Contains("no los modera", t);
        Assert.Contains("contenido ofensivo", t);
        Assert.Contains("No se tolera el contenido abusivo", t);
        Assert.Contains("/ignore nick", t);
        Assert.Contains("/report nick", t);
        Assert.Contains("24 h", t);
    }

    // ---- /report ---------------------------------------------------------------

    private readonly List<string> sent = [];

    private (NetworkSession S, CommandProcessor P, List<Uri> Mails, IrcClient C) Setup(bool opens = true)
    {
        var time = new ManualTimeProvider();
        IrcClient? client = null;
        var config = new NetworkConfig { Nick = "nova", Networks = [new NetworkEntry { Name = "homelab", Host = "irc.homelab.example" }] };
        var m = new SessionManager(config, o => client = new IrcClient(o, sent.Add, time), a => a(), time, _ => { });
        var s = m.Sessions[0];
        m.ConnectAsync(s).GetAwaiter().GetResult();
        client!.Receive(":srv 001 nova :Welcome");
        client.Receive(":nova!u@h JOIN #dev");
        var mails = new List<Uri>();
        var p = new CommandProcessor(m) { OpenMail = u => { mails.Add(u); return opens; } };
        return (s, p, mails, client);
    }

    [Fact]
    public void Report_OpensMail_WithTheNicksLines_AndSaysHowToBlock_WithoutIgnoring()
    {
        var (s, p, mails, c) = Setup();
        c.Receive(":troll!t@h PRIVMSG #dev :basura");
        var dev = s.Buffers.Single(b => b.Name == "#dev");

        p.Execute(dev, "/report troll insultos");

        var mail = Assert.Single(mails);
        string text = Uri.UnescapeDataString(mail.AbsoluteUri);
        Assert.StartsWith($"mailto:{AppInfo.SupportEmail}?subject=SexyIRC: reporte de abuso&body=", text);
        Assert.Contains("red: homelab", text);
        Assert.Contains("canal o buffer: #dev", text);
        Assert.Contains("nick reportado: troll", text);
        Assert.Contains("motivo: insultos", text);
        Assert.Contains("<troll> basura", text);
        Assert.Equal("reporte preparado en tu correo · para bloquear: /ignore troll", dev.Lines[^1].Text);
        Assert.Empty(s.Ignores);
    }

    [Fact]
    public void Report_WithoutNick_And_NoMailApp()
    {
        var (s, p, mails, _) = Setup(opens: false);
        var dev = s.Buffers.Single(b => b.Name == "#dev");
        p.Execute(dev, "/report");
        Assert.Single(mails);
        Assert.Equal($"no se pudo abrir tu correo · escribe a {AppInfo.SupportEmail}", dev.Lines[^1].Text);
    }

    [Fact]
    public void Help_EndsWithSupport()
    {
        var (s, p, _, _) = Setup();
        var dev = s.Buffers.Single(b => b.Name == "#dev");
        p.Execute(dev, "/help");
        Assert.Equal(UiText.SupportLine, dev.Lines[^1].Text);
    }
}
