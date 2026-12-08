using System.Text;

namespace SexyIRC.Core.Irc;

/// <summary>Serializes an <see cref="IrcMessage"/> back into a wire line (without CR/LF). Never uses <see cref="IrcMessage.Raw"/>.</summary>
public static class IrcMessageFormatter
{
    public static string Format(IrcMessage m)
    {
        ArgumentNullException.ThrowIfNull(m);
        var sb = new StringBuilder();

        if (m.Tags.Count > 0)
        {
            sb.Append('@');
            bool first = true;
            foreach (var (key, value) in m.Tags)
            {
                if (!first) sb.Append(';');
                first = false;
                sb.Append(key);
                if (!string.IsNullOrEmpty(value))
                    sb.Append('=').Append(EscapeTagValue(value));
            }
            sb.Append(' ');
        }

        if (!string.IsNullOrEmpty(m.Prefix))
            sb.Append(':').Append(m.Prefix).Append(' ');

        sb.Append(m.Command);

        for (int i = 0; i < m.Parameters.Count; i++)
        {
            string p = m.Parameters[i];
            sb.Append(' ');
            bool last = i == m.Parameters.Count - 1;
            if (last && (p.Length == 0 || p.Contains(' ') || p[0] == ':'))
                sb.Append(':');
            sb.Append(p);
        }

        return sb.ToString();
    }

    public static string EscapeTagValue(string v)
    {
        ArgumentNullException.ThrowIfNull(v);
        var sb = new StringBuilder(v.Length);
        foreach (char c in v)
        {
            switch (c)
            {
                case ';': sb.Append("\\:"); break;
                case ' ': sb.Append("\\s"); break;
                case '\\': sb.Append("\\\\"); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}
