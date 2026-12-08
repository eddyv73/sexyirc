namespace SexyIRC.App.Presentation;

/// <summary>Minimum, maximum and default width of a resizable side pane.</summary>
public sealed record PaneLimits(double Min, double Max, double Default);

/// <summary>Widths of the buffer tree and the nick list: the limits, and the clamping that keeps the buffer usable.</summary>
public static class PaneWidths
{
    public static readonly PaneLimits Tree = new(180, 420, 260);    // 260 and 176 are the original widths
    public static readonly PaneLimits Nicks = new(120, 320, 176);

    /// <summary>The buffer keeps at least this many pixels.</summary>
    public const double MinBuffer = 320;

    /// <summary>Within the limits; NaN and infinity give the default.</summary>
    public static double Clamp(PaneLimits limits, double width) =>
        double.IsFinite(width) ? Math.Clamp(width, limits.Min, limits.Max) : limits.Default;

    /// <summary>The widest the pane can be now: the rule's maximum, or what the window leaves after the other pane and the buffer; never below Min.</summary>
    public static double EffectiveMax(PaneLimits limits, double windowWidth, double otherPaneWidth) =>
        Math.Max(limits.Min, Math.Min(limits.Max, windowWidth - otherPaneWidth - MinBuffer));

    /// <summary><see cref="Clamp(PaneLimits, double)"/> with <see cref="EffectiveMax"/> as the upper bound.</summary>
    public static double Clamp(PaneLimits limits, double width, double windowWidth, double otherPaneWidth) =>
        double.IsFinite(width) ? Math.Clamp(width, limits.Min, EffectiveMax(limits, windowWidth, otherPaneWidth)) : limits.Default;

    /// <summary>
    /// The widths to apply for the user's preferences: the tree first (shrunk to what the window leaves with the full nick
    /// list), then the nick list (shrunk to what is left with that tree), never below their minimums. A hidden nick list
    /// counts as 0 for the tree; its own width is still returned so it is ready when shown.
    /// </summary>
    public static (double Tree, double Nicks) Apply(double windowWidth, double treePref, double nicksPref, bool nicksVisible)
    {
        double nicksFull = Clamp(Nicks, nicksPref);
        double tree = Clamp(Tree, treePref, windowWidth, nicksVisible ? nicksFull : 0);
        double nicks = Clamp(Nicks, nicksPref, windowWidth, tree);
        return (tree, nicks);
    }
}
