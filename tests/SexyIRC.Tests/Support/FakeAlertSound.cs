using SexyIRC.App.Model;

namespace SexyIRC.Tests.Support;

/// <summary>Counts <see cref="Play"/> calls instead of making a sound.</summary>
internal sealed class FakeAlertSound : IAlertSound
{
    public int Plays { get; private set; }
    public void Play() => Plays++;
}
