using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using SexyIRC.Tests.Support;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests;

public class TreeLayoutTests
{
    [Fact] public async Task Build_ActiveNetworkGetsKeys_FoldedHidesBuffers()
    {
        var h = await SessionHarness.ConnectedAsync("#lobby", "#dev");
        var other = await h.AddNetworkAsync("nova");
        h.Manager.Active = h.Buffer("#dev");
        var items = TreeLayout.Build(h.Manager, new HashSet<NetworkSession>(), mac: true);
        Assert.Collection(items,
            i => Assert.Equal(new NetworkItem(h.Session, false, false), i),
            i => Assert.Equal(new BufferItem(h.Buffer("#lobby"), false, "⌘1", false), i),
            i => Assert.Equal(new BufferItem(h.Buffer("#dev"), true, "⌘2", true), i),
            i => Assert.Equal(new GapItem(h.Session), i),
            i => Assert.Equal(new NetworkItem(other, true, false), i),      // sin buffers: se dibuja plegada
            i => Assert.Equal(new GapItem(null), i),
            i => Assert.IsType<AddItem>(i));

        var folded = TreeLayout.Build(h.Manager, new HashSet<NetworkSession> { h.Session }, mac: false);
        Assert.DoesNotContain(folded, i => i is BufferItem);
        Assert.Equal(new NetworkItem(h.Session, true, false), folded[0]);
        Assert.DoesNotContain(folded, i => i is GapItem g && g.After == h.Session);   // plegada con buffers: sin hueco (como hoy)
    }

    [Fact] public void Keys_AreStablePerSessionAndBuffer()
    {
        var b = new Buffer("homelab", "#lobby", BufferKind.Channel);
        Assert.Equal(new BufferItem(b, true, "", false).Key, new BufferItem(b, false, "Alt+1", true).Key);
        Assert.Equal(new GapItem(null).Key, new GapItem(null).Key);
    }
}
