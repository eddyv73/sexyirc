namespace SexyIRC.App.Model;

/// <summary>The 99-colour mIRC palette, adjusted so every text colour reads on the app's dark background (WCAG AA).</summary>
public static class MircColors
{
    public const string Background = "#0A0C0B";
    public const string DefaultText = "#E8EDE7";     // TextStrongBrush
    public const double MinContrast = 4.5;

    private static readonly string[] Table =
    [
        "#FFFFFF", "#000000", "#00007F", "#009300", "#FF0000", "#7F0000", "#9C009C", "#FC7F00",
        "#FFFF00", "#00FC00", "#009393", "#00FFFF", "#0000FC", "#FF00FF", "#7F7F7F", "#D2D2D2",
        "#470000", "#472100", "#474700", "#324700", "#004700", "#00472C", "#004747", "#002747",
        "#000047", "#2E0047", "#470047", "#47002A", "#740000", "#743A00", "#747400", "#517400",
        "#007400", "#007449", "#007474", "#004074", "#000074", "#4B0074", "#740074", "#740045",
        "#B50000", "#B56300", "#B5B500", "#7DB500", "#00B500", "#00B571", "#00B5B5", "#0063B5",
        "#0000B5", "#7500B5", "#B500B5", "#B5006B", "#FF0000", "#FF8C00", "#FFFF00", "#B2FF00",
        "#00FF00", "#00FFA0", "#00FFFF", "#008CFF", "#0000FF", "#A500FF", "#FF00FF", "#FF0098",
        "#FF5959", "#FFB459", "#FFFF71", "#CFFF60", "#6FFF6F", "#65FFC9", "#6DFFFF", "#59B4FF",
        "#5959FF", "#C459FF", "#FF66FF", "#FF59BC", "#FF9C9C", "#FFD39C", "#FFFF9C", "#E2FF9C",
        "#9CFF9C", "#9CFFDB", "#9CFFFF", "#9CD3FF", "#9C9CFF", "#DC9CFF", "#FF9CFF", "#FF94D3",
        "#000000", "#131313", "#282828", "#363636", "#4D4D4D", "#656565", "#818181", "#9F9F9F",
        "#BCBCBC", "#E2E2E2", "#FFFFFF",
    ];

    private static readonly string[] Readable = Table.Select(c => Adjust(c, Background)).ToArray();

    /// <summary>The mIRC table entry 0-98 as "#RRGGBB".</summary>
    public static string Raw(int code) => Table[code];

    /// <summary>Raw, mixed toward white/black until it reaches 4.5:1 against <see cref="Background"/>.</summary>
    public static string Foreground(int code) => Readable[code];

    /// <summary>Colours to draw: (null, null) for a style with no colour and not reversed (the line's own brush is used).</summary>
    public static (string? Fg, string? Bg) Resolve(MircStyle style)
    {
        if (style.Fg is null && style.Bg is null && !style.Reverse) return (null, null);
        string? fg = style.Fg is { } f ? Raw(f) : null;
        string? bg = style.Bg is { } b ? Raw(b) : null;
        if (style.Reverse)
            (fg, bg) = (bg ?? Background, fg ?? DefaultText);
        return (Adjust(fg ?? DefaultText, bg ?? Background), bg);
    }

    /// <summary>WCAG 2.x contrast ratio between two "#RRGGBB" colours.</summary>
    public static double Contrast(string a, string b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static string Adjust(string color, string background)
    {
        if (Contrast(color, background) >= MinContrast) return color;
        var (r, g, b) = Rgb(color);
        int target = Luminance(background) < 0.18 ? 255 : 0;
        for (int step = 1; step <= 20; step++)
        {
            double t = step * 0.05;
            string mixed = Hex(Mix(r, target, t), Mix(g, target, t), Mix(b, target, t));
            if (Contrast(mixed, background) >= MinContrast) return mixed;
        }
        return Hex(target, target, target);
    }

    private static int Mix(int from, int to, double t) => (int)Math.Round(from + (to - from) * t);

    private static string Hex(int r, int g, int b) => $"#{r:X2}{g:X2}{b:X2}";

    private static (int R, int G, int B) Rgb(string c) =>
        (Convert.ToInt32(c.Substring(1, 2), 16), Convert.ToInt32(c.Substring(3, 2), 16), Convert.ToInt32(c.Substring(5, 2), 16));

    private static double Luminance(string c)
    {
        var (r, g, b) = Rgb(c);
        return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
    }

    private static double Channel(int v)
    {
        double s = v / 255.0;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}
