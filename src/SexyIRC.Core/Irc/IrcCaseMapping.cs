namespace SexyIRC.Core.Irc;

/// <summary>Case folding rules a server announces with ISUPPORT CASEMAPPING.</summary>
public enum CaseMapping { Ascii, Rfc1459, StrictRfc1459 }

public static class IrcCaseMapping
{
    /// <summary>Unknown or missing values fall back to rfc1459, the historical default.</summary>
    public static CaseMapping Parse(string? value) => value switch
    {
        "ascii" => CaseMapping.Ascii,
        "strict-rfc1459" => CaseMapping.StrictRfc1459,
        _ => CaseMapping.Rfc1459,
    };

    public static string ToLower(string s, CaseMapping m)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (c is >= 'A' and <= 'Z') chars[i] = (char)(c + 32);
            else if (m != CaseMapping.Ascii)
            {
                if (c == '[') chars[i] = '{';
                else if (c == ']') chars[i] = '}';
                else if (c == '\\') chars[i] = '|';
                else if (c == '~' && m == CaseMapping.Rfc1459) chars[i] = '^';
            }
        }
        return new string(chars);
    }

    public static bool Equals(string a, string b, CaseMapping m) =>
        string.Equals(ToLower(a, m), ToLower(b, m), StringComparison.Ordinal);
}
