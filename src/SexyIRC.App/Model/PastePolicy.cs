namespace SexyIRC.App.Model;

/// <summary>Insert in the prompt, send at once, ask first (<see cref="Confirm"/>), or refuse.</summary>
public enum PasteKind { Insert, SendLines, Confirm, Cancel }

/// <summary>What to do with pasted text: <see cref="Lines"/> are the non-blank lines; <see cref="Notice"/> only on Cancel.</summary>
public sealed record PasteDecision(PasteKind Kind, IReadOnlyList<string> Lines, string? Notice = null);

/// <summary>
/// Decides how pasted text enters the prompt: one line is inserted, 2 to <see cref="MaxLines"/> are sent one by one,
/// up to <see cref="HardMaxLines"/> are sent after the user confirms, more are refused.
/// </summary>
public static class PastePolicy
{
    /// <summary>Up to this many lines go out without asking.</summary>
    public const int MaxLines = 5;

    /// <summary>More lines than this are never sent (a pastebin is the place for them).</summary>
    public const int HardMaxLines = 50;

    public static PasteDecision Decide(string text)
    {
        var lines = text.Replace("\0", "")
            .Split(["\r\n", "\r", "\n"], StringSplitOptions.None)
            .Where(l => l.Trim().Length > 0)
            .ToList();
        if (lines.Count <= 1) return new PasteDecision(PasteKind.Insert, lines);
        if (lines.Count <= MaxLines) return new PasteDecision(PasteKind.SendLines, lines);
        if (lines.Count <= HardMaxLines) return new PasteDecision(PasteKind.Confirm, lines);
        return new PasteDecision(PasteKind.Cancel, [],
            $"pegado cancelado: {lines.Count} líneas, máximo {HardMaxLines} · usa un pastebin para textos largos");
    }

    /// <summary>The question before a <see cref="PasteKind.Confirm"/> paste: "¿enviar 12 líneas en #canal?".</summary>
    public static string Question(int lines, string target) => $"¿enviar {lines} líneas en {target}?";
}
