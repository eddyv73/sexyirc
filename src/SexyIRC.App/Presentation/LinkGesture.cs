using Avalonia;

namespace SexyIRC.App.Presentation;

/// <summary>What counts as a click on a link: a single press and release that did not drag (a double click selects the word).</summary>
public static class LinkGesture
{
    public const double MaxTravel = 4;

    public static bool IsClick(Point press, Point release, int clickCount)
    {
        if (clickCount != 1) return false;
        double dx = release.X - press.X, dy = release.Y - press.Y;
        return dx * dx + dy * dy <= MaxTravel * MaxTravel;
    }
}
