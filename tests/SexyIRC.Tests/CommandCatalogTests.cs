using SexyIRC.App.Model;

namespace SexyIRC.Tests;

public class CommandCatalogTests
{
    [Fact]
    public void Find_ByAliasAndCase()
    {
        Assert.Equal("join", CommandCatalog.Find("J")!.Name);
        Assert.Equal("raw", CommandCatalog.Find("quote")!.Name);
        Assert.Null(CommandCatalog.Find("frobnicate"));
    }

    [Fact]
    public void EveryCommandHasSpanishHelp() =>
        Assert.All(CommandCatalog.All, c => Assert.False(string.IsNullOrWhiteSpace(c.Help)));

    [Fact]
    public void HelpLines_FirstStepsThenGroups()
    {
        var lines = CommandCatalog.HelpLines();
        Assert.Equal(CommandCatalog.FirstSteps, lines[0]);
        Assert.StartsWith("primeros pasos: /join #canal · /msg nick texto · /nick nuevo · /list · /quit", lines[0]);
        Assert.Equal(["chat", "canal", "operador", "red", "otros"], lines.Skip(1).Select(l => l[..l.IndexOf(':')]));
        Assert.StartsWith("canal: /join, /part, /cycle", lines[2]);
        Assert.EndsWith("· /help comando para ver uno", lines[^1]);
    }

    [Fact]
    public void Groups_HoldEveryCommandOnce()
    {
        var grouped = CommandCatalog.Groups.SelectMany(g => g.Names).ToList();
        Assert.Equal(grouped.Count, grouped.Distinct().Count());
        Assert.Equal(CommandCatalog.All.Select(c => c.Name).Order(), grouped.Order());
    }

    [Fact]
    public void NewCommands_HaveUsage()
    {
        Assert.Equal("/part [#canal] [motivo]", CommandCatalog.Find("part")!.Usage);
        Assert.Equal("/topic [#canal] [texto]", CommandCatalog.Find("topic")!.Usage);
        Assert.Equal("/cycle [#canal]", CommandCatalog.Find("cycle")!.Usage);
        Assert.False(CommandCatalog.Find("reconnect")!.NeedsConnection);
        Assert.Equal("/server [host [puerto]]", CommandCatalog.Find("server")!.Usage);
    }

    [Fact]
    public void Dcc_SitsBetweenConnectAndScript_AndWorksOffline()
    {
        var names = CommandCatalog.All.Select(c => c.Name).ToList();
        Assert.Equal(names.IndexOf("connect") + 1, names.IndexOf("dcc"));
        Assert.Equal(names.IndexOf("dcc") + 1, names.IndexOf("script"));
        var dcc = CommandCatalog.Find("DCC")!;
        Assert.Equal("/dcc send nick ruta | chat nick | list | close n | ip [dirección]", dcc.Usage);
        Assert.Equal("archivos y chat directo (dcc)", dcc.Help);
        Assert.False(dcc.NeedsConnection);
    }

    [Fact]
    public void Script_SitsBetweenDccAndHelp_AndWorksOffline()
    {
        var names = CommandCatalog.All.Select(c => c.Name).ToList();
        Assert.Equal(names.IndexOf("script") + 1, names.IndexOf("help"));
        var script = CommandCatalog.Find("Script")!;
        Assert.Equal("/script load|unload|reload|list [nombre]", script.Usage);
        Assert.Equal("scripts en javascript", script.Help);
        Assert.False(script.NeedsConnection);
    }
}
