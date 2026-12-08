using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace SexyIRC.App.Views;

/// <summary>Small helpers for views built in code: theme resources bound dynamically (so accent changes apply live).</summary>
internal static class Res
{
    /// <summary>Binds <paramref name="property"/> of <paramref name="c"/> to the theme resource <paramref name="key"/>.</summary>
    public static IDisposable Bind(Control c, AvaloniaProperty property, string key) =>
        c.Bind(property, c.GetResourceObservable(key));

    public static T Fg<T>(this T tb, string key) where T : TextBlock
    {
        Bind(tb, TextBlock.ForegroundProperty, key);
        return tb;
    }

    public static Run Fg(this Run run, Control owner, string key)
    {
        run.Bind(TextElement.ForegroundProperty, owner.GetResourceObservable(key));
        return run;
    }

    public static TextBlock Text(string text, string brushKey, double size = 13, FontWeight weight = FontWeight.Normal) =>
        new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            VerticalAlignment = VerticalAlignment.Center,
        }.Fg(brushKey);

    /// <summary>A 6×6 round dot.</summary>
    public static Border Dot(string brushKey)
    {
        var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        Bind(dot, Border.BackgroundProperty, brushKey);
        return dot;
    }

    private static readonly Dictionary<string, IBrush> HexBrushes = new(StringComparer.OrdinalIgnoreCase);

    public static IBrush Hex(string hex)
    {
        if (!HexBrushes.TryGetValue(hex, out var brush))
            HexBrushes[hex] = brush = new SolidColorBrush(Color.Parse(hex)).ToImmutable();
        return brush;
    }
}
