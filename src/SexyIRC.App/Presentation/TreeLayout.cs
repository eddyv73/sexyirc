using SexyIRC.App.Model;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.App.Presentation;

/// <summary>One row of the buffer tree. <see cref="Key"/> stays the same while the row's source exists, so the view can reuse the row.</summary>
public abstract record TreeItem
{
    public abstract object Key { get; }
}

/// <summary>A network's row (its server buffer); <paramref name="Collapsed"/> also when it has no buffers.</summary>
public sealed record NetworkItem(NetworkSession Session, bool Collapsed, bool IsActive) : TreeItem
{
    public override object Key => Session;
}

/// <summary>A buffer's row; <paramref name="ShortcutKey"/> is empty outside the active network.</summary>
public sealed record BufferItem(Buffer Buffer, bool IsLast, string ShortcutKey, bool IsActive) : TreeItem
{
    public override object Key => Buffer;
}

/// <summary>The 8 px gap after a network's buffers; <paramref name="After"/> null is the gap before "agregar red".</summary>
public sealed record GapItem(NetworkSession? After) : TreeItem
{
    public override object Key => ("gap", After);
}

/// <summary>The "+ agregar red" row.</summary>
public sealed record AddItem : TreeItem
{
    public override object Key => typeof(AddItem);
}

/// <summary>The rows of the buffer tree, in order, without any UI.</summary>
public static class TreeLayout
{
    public static IReadOnlyList<TreeItem> Build(SessionManager s, IReadOnlySet<NetworkSession> folded, bool mac)
    {
        var items = new List<TreeItem>();
        var active = s.Active;
        foreach (var n in s.Sessions)
        {
            items.Add(new NetworkItem(n, folded.Contains(n) || n.Buffers.Count == 0, ReferenceEquals(active, n.ServerBuffer)));
            if (folded.Contains(n)) continue;

            // Mod+N goes to the active network's buffers only.
            bool isActiveNetwork = active is { } a && (ReferenceEquals(a, n.ServerBuffer) || n.Buffers.Contains(a));
            for (int i = 0; i < n.Buffers.Count; i++)
            {
                var b = n.Buffers[i];
                string key = isActiveNetwork ? UiText.BufferKey(i + 1, mac) : "";
                items.Add(new BufferItem(b, i == n.Buffers.Count - 1, key, ReferenceEquals(b, active)));
            }
            if (n.Buffers.Count > 0) items.Add(new GapItem(n));
        }
        if (items.LastOrDefault() is not GapItem) items.Add(new GapItem(null));
        items.Add(new AddItem());
        return items;
    }
}
