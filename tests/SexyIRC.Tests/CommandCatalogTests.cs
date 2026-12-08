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
    public void HelpList_ListsCommandsAndHint()
    {
        var list = CommandCatalog.HelpList();
        Assert.StartsWith("comandos: /join, /part", list);
        Assert.EndsWith("· /help comando para ver uno", list);
        Assert.Contains("/list", list);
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
