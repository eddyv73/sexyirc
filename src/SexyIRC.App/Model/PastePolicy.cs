namespace SexyIRC.App.Model;

public enum PasteKind { Insert, SendLines, Cancel }

/// <summary>What to do with pasted text: <see cref="Lines"/> are the non-blank lines; <see cref="Notice"/> only on Cancel.</summary>
public sealed record PasteDecision(PasteKind Kind, IReadOnlyList<string> Lines, string? Notice = null);

/// <summary>Decides how pasted text enters the prompt: one line is inserted, 2 to <see cref="MaxLines"/> are sent one by one, more are cancelled.</summary>
public static class PastePolicy
{
    public const int MaxLines = 5;

    public static PasteDecision Decide(string text)
    {
        var lines = text.Replace("\0", "")
            .Split(["\r\n", "\r", "\n"], StringSplitOptions.None)
            .Where(l => l.Trim().Length > 0)
            .ToList();
        if (lines.Count <= 1) return new PasteDecision(PasteKind.Insert, lines);
        if (lines.Count <= MaxLines) return new PasteDecision(PasteKind.SendLines, lines);
        return new PasteDecision(PasteKind.Cancel, [], $"pegado cancelado: {lines.Count} líneas, máximo {MaxLines}");
    }
}
