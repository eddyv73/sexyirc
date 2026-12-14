namespace SexyIRC.Core.Irc;

/// <summary>What makes a nick acceptable before it is sent (RFC 2812 characters, a common length limit).</summary>
public static class IrcNick
{
    public const int MaxLength = 30;

    private const string Special = "[]\\`_^{|}";

    /// <summary>Why <paramref name="nick"/> cannot be used, in Spanish for the UI; null when it is fine.</summary>
    public static string? Problem(string? nick)
    {
        if (string.IsNullOrWhiteSpace(nick)) return "escribe un nick";
        if (nick.Length > MaxLength) return $"máximo {MaxLength} caracteres";
        if (nick.Contains(' ')) return "sin espacios";
        if (char.IsAsciiDigit(nick[0]) || nick[0] == '-') return "no puede empezar por un número ni por -";
        foreach (char c in nick)
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && !Special.Contains(c))
                return $"el carácter «{c}» no se permite (letras sin acento, números y []\\`_^{{|}}-)";
        return null;
    }

    public static bool IsValid(string? nick) => Problem(nick) is null;
}
