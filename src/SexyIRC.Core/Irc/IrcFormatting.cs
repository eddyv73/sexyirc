using System.Text;

namespace SexyIRC.Core.Irc;

/// <summary>Helpers for mIRC-style inline formatting codes (bold, colours, italics, ...).</summary>
public static class IrcFormatting
{
    private const char Bold = '\u0002';
    private const char Color = '\u0003';
    private const char HexColor = '\u0004';
    private const char Reset = '\u000F';
    private const char Monospace = '\u0011';
    private const char Reverse = '\u0016';
    private const char Italic = '\u001D';
    private const char Strikethrough = '\u001E';
    private const char Underline = '\u001F';

    /// <summary>Removes formatting control codes, including colour arguments, leaving plain text.</summary>
    public static string StripCodes(string text)
    {
        if (text.IndexOfAny([Bold, Color, HexColor, Reset, Monospace, Reverse, Italic, Strikethrough, Underline]) < 0)
            return text;

        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            switch (c)
            {
                case Color:
                    // \x03[fg[,bg]] with fg/bg of up to two digits each.
                    i = ColorArgsEnd(text, i + 1, hex: false) - 1;
                    break;
                case HexColor:
                    // \x04[RRGGBB[,RRGGBB]]
                    i = ColorArgsEnd(text, i + 1, hex: true) - 1;
                    break;
                case Bold or Reset or Monospace or Reverse or Italic or Strikethrough or Underline:
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    /// <summary>
    /// Index just past the arguments "fg[,bg]" that follow a colour code at <paramref name="i"/> (2 digits each, or 6 hex
    /// for \u0004); the comma is only consumed when a background follows. Shared with the formatting parser.
    /// </summary>
    public static int ColorArgsEnd(string text, int i, bool hex) =>
        SkipColorArgs(text, i, hex ? char.IsAsciiHexDigit : IsAsciiDigit, hex ? 6 : 2);

    // Returns the index just past "fg[,bg]"; the comma is only consumed when a background follows.
    private static int SkipColorArgs(string text, int i, Func<char, bool> isArgChar, int maxLen)
    {
        int fgEnd = SkipRun(text, i, isArgChar, maxLen);
        if (fgEnd == i) return i;
        if (fgEnd < text.Length && text[fgEnd] == ',')
        {
            int bgEnd = SkipRun(text, fgEnd + 1, isArgChar, maxLen);
            if (bgEnd > fgEnd + 1) return bgEnd;
        }
        return fgEnd;
    }

    private static int SkipRun(string text, int i, Func<char, bool> isArgChar, int maxLen)
    {
        int end = i;
        while (end < text.Length && end - i < maxLen && isArgChar(text[end])) end++;
        return end;
    }
}
