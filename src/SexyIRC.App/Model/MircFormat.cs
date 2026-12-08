using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

/// <summary>Formatting in effect for a run of text; Fg/Bg are mIRC palette indices 0-98 (99 = default = null).</summary>
public readonly record struct MircStyle(bool Bold, bool Italic, bool Underline, bool Strike, bool Mono, bool Reverse, int? Fg, int? Bg)
{
    public bool IsPlain => this == default;
}

/// <summary>A non-plain run, positions over the clean text.</summary>
public readonly record struct MircSpan(int Start, int Length, MircStyle Style);

/// <summary>Clean text plus its styled runs (only non-plain, in order, never overlapping).</summary>
public sealed record MircText(string Plain, IReadOnlyList<MircSpan> Spans);

/// <summary>Reads mIRC control codes into styled spans; Plain always equals <see cref="IrcFormatting.StripCodes"/>.</summary>
public static class MircFormat
{
    public static MircText Parse(string raw)
    {
        var plain = new System.Text.StringBuilder(raw.Length);
        var spans = new List<MircSpan>();
        var style = default(MircStyle);
        int spanStart = 0;                       // start of the open run (only meaningful when openStyle is non-plain)
        var openStyle = default(MircStyle);

        void Append(char c)
        {
            if (style != openStyle)
            {
                Close();
                openStyle = style;
                spanStart = plain.Length;
            }
            plain.Append(c);
        }

        void Close()
        {
            if (!openStyle.IsPlain && plain.Length > spanStart)
                spans.Add(new MircSpan(spanStart, plain.Length - spanStart, openStyle));
        }

        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            switch (c)
            {
                case '\u0002': style = style with { Bold = !style.Bold }; break;
                case '\u001D': style = style with { Italic = !style.Italic }; break;
                case '\u001F': style = style with { Underline = !style.Underline }; break;
                case '\u001E': style = style with { Strike = !style.Strike }; break;
                case '\u0011': style = style with { Mono = !style.Mono }; break;   // read, no visible effect (font is monospace)
                case '\u0016': style = style with { Reverse = !style.Reverse }; break;
                case '\u000F': style = default; break;
                case '\u0003':
                {
                    int end = IrcFormatting.ColorArgsEnd(raw, i + 1, hex: false);
                    if (end == i + 1) { style = style with { Fg = null, Bg = null }; break; }
                    int comma = raw.IndexOf(',', i + 1, end - (i + 1));
                    int fgEnd = comma < 0 ? end : comma;
                    style = style with { Fg = Palette(int.Parse(raw.AsSpan(i + 1, fgEnd - (i + 1)))) };
                    if (comma >= 0) style = style with { Bg = Palette(int.Parse(raw.AsSpan(comma + 1, end - (comma + 1)))) };
                    i = end - 1;
                    break;
                }
                case '\u0004':
                    i = IrcFormatting.ColorArgsEnd(raw, i + 1, hex: true) - 1;   // hex colours are skipped, not drawn
                    break;
                default:
                    Append(c);
                    break;
            }
        }
        Close();
        return new MircText(plain.ToString(), spans);
    }

    private static int? Palette(int n) => n is >= 0 and <= 98 ? n : null;
}
