using System.Globalization;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

// /list: 321/322/323 are collected on the IRC thread and reach the UI thread in batches, one post per drain.
public sealed partial class NetworkSession
{
    private readonly object _listLock = new();
    private List<ChannelListEntry> _listBatch = [];
    private IrcClient? _listClient;       // the client that carries it: a dying client's late replies are not ours
    private ChannelListing? _listTarget;     // the listing the IRC thread feeds; null: nothing asked for (or already ended)
    private bool _listEnded, _listDrainPosted;

    /// <summary>The list asked for last (finished or not); null when none was asked for.</summary>
    public ChannelListing? Listing { get; private set; }

    /// <summary>Asks for the channel list, or returns the one still loading (saying so in the active buffer).</summary>
    public ChannelListing RequestList(string filter)
    {
        if (Listing is { Loading: true } loading)
        {
            AddLine(ActiveOrServer(), LineKind.System, "", "la lista ya se está cargando");
            return loading;
        }
        filter = filter.Trim();
        var listing = new ChannelListing(Entry.Name, filter);
        Listing = listing;
        if (!TryClient(out var client))
        {
            listing.Complete();
            return listing;
        }
        lock (_listLock)
        {
            _listBatch = [];
            _listEnded = false;
            _listDrainPosted = false;
            _listClient = client;
            _listTarget = listing;
        }
        // With ELIST=M the server filters by mask; without it everything comes and the panel filters.
        var word = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        client.Send(word is not null && client.Isupport.Elist.Contains('M') ? $"LIST *{word}*" : "LIST");
        return listing;
    }

    // IRC thread. True for 321/322/323 (never shown as server text); only a /list of ours is kept, one asked by another client of a shared connection (ZNC) is dropped.
    private bool HandleListNumeric(IrcClient c, int code, IrcMessage m)
    {
        if (code is not (321 or 322 or 323 or 263 or 416)) return false;
        bool post = false;
        lock (_listLock)
        {
            bool ours = _listTarget is not null && !_listEnded && ReferenceEquals(c, _listClient);
            if (code is 263 or 416)
            {
                // The server refuses or aborts our list: that is its end; the numeric still shows once as text.
                if (!ours || !string.Equals(m.GetParam(1), "LIST", StringComparison.OrdinalIgnoreCase)) return false;
                _listEnded = true;
                post = !_listDrainPosted;
                _listDrainPosted = true;
            }
            else
            {
                if (!ours) return true;
                if (code == 322)
                {
                    if (m.GetParam(1) is not { Length: > 0 } name) return true;
                    _ = int.TryParse(m.GetParam(2), NumberStyles.None, CultureInfo.InvariantCulture, out int users);
                    _listBatch.Add(new ChannelListEntry(name, users, ChannelListing.CleanTopic(m.GetParam(3) ?? "")));
                }
                else if (code == 323) _listEnded = true;
                else return true;
                post = !_listDrainPosted;
                _listDrainPosted = true;
            }
        }
        if (post) PostFor(c, DrainList);
        return code is not (263 or 416);
    }

    // UI thread: everything that arrived since the last drain, as one change.
    private void DrainList()
    {
        List<ChannelListEntry> batch;
        bool ended;
        ChannelListing? target;
        lock (_listLock)
        {
            batch = _listBatch;
            _listBatch = [];
            ended = _listEnded;
            target = _listTarget;
            _listDrainPosted = false;
            if (ended) _listTarget = null;
        }
        if (target is null) return;
        target.AddRange(batch);
        if (ended) target.Complete();
    }

    // UI thread: the connection went away, so the list that was loading will not get its end.
    private void CloseListing()
    {
        lock (_listLock)
        {
            _listTarget = null;
            _listClient = null;
            _listBatch = [];
            _listDrainPosted = false;   // a drain still queued for the old client will be dropped by PostFor
        }
        Listing?.Complete();
    }
}
