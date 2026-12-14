using SexyIRC.App.Model;

namespace SexyIRC.Tests.Support;

/// <summary>Records the notifications instead of showing them.</summary>
internal sealed class FakeNotifier : IDesktopNotifier
{
    public List<(string Title, string Body)> Shown { get; } = [];
    public void Notify(string title, string body) => Shown.Add((title, body));
}
