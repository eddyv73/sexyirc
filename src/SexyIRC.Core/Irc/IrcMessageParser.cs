namespace SexyIRC.Core.Irc;

/// <summary>
/// Parses raw IRC protocol lines into <see cref="IrcMessage"/> instances.
/// Supports IRCv3 message tags, optional prefix, command and parameters
/// including the trailing parameter introduced by " :".
/// </summary>
public static class IrcMessageParser
{
    public static IrcMessage Parse(string line)
    {
        if (line is null) throw new ArgumentNullException(nameof(line));

        string raw = line.TrimEnd('\r', '\n');
        ReadOnlySpan<char> span = raw.AsSpan();
        int pos = 0;

        Dictionary<string, string?> tags = new();
        string? prefix = null;

        // 1. IRCv3 tags: @key=value;key2=value2
        if (pos < span.Length && span[pos] == '@')
        {
            int end = span[pos..].IndexOf(' ');
            if (end < 0) end = span.Length - pos;
            ReadOnlySpan<char> tagSpan = span.Slice(pos + 1, end - 1);
            ParseTags(tagSpan, tags);
            pos += end;
            pos = SkipSpaces(span, pos);
        }

        // 2. Prefix: :servername or :nick!user@host
        if (pos < span.Length && span[pos] == ':')
        {
            int end = span[pos..].IndexOf(' ');
            if (end < 0) end = span.Length - pos;
            prefix = span.Slice(pos + 1, end - 1).ToString();
            pos += end;
            pos = SkipSpaces(span, pos);
        }

        // 3. Command (word) — may be a numeric or a textual command.
        string command;
        {
            int end = span[pos..].IndexOf(' ');
            if (end < 0) end = span.Length - pos;
            ReadOnlySpan<char> cmd = span.Slice(pos, end);
            command = cmd.ToString();
            // Upper-case only alphabetic commands; numerics stay as-is.
            if (command.Length > 0 && char.IsLetter(command[0]))
                command = command.ToUpperInvariant();
            pos += end;
            pos = SkipSpaces(span, pos);
        }

        // 4. Parameters
        List<string> parameters = new();
        while (pos < span.Length)
        {
            if (span[pos] == ':')
            {
                // Trailing parameter: rest of the line verbatim.
                parameters.Add(span[(pos + 1)..].ToString());
                break;
            }

            int end = span[pos..].IndexOf(' ');
            if (end < 0) end = span.Length - pos;
            parameters.Add(span.Slice(pos, end).ToString());
            pos += end;
            pos = SkipSpaces(span, pos);
        }

        return new IrcMessage
        {
            Tags = tags,
            Prefix = prefix,
            Command = command,
            Parameters = parameters,
            Raw = raw,
        };
    }

    private static void ParseTags(ReadOnlySpan<char> tagSpan, Dictionary<string, string?> tags)
    {
        while (!tagSpan.IsEmpty)
        {
            int sep = tagSpan.IndexOf(';');
            ReadOnlySpan<char> pair = sep < 0 ? tagSpan : tagSpan[..sep];

            int eq = pair.IndexOf('=');
            if (eq < 0)
            {
                if (!pair.IsEmpty) tags[pair.ToString()] = null;
            }
            else
            {
                string key = pair[..eq].ToString();
                string value = UnescapeTagValue(pair[(eq + 1)..]);
                if (key.Length > 0) tags[key] = value;
            }

            if (sep < 0) break;
            tagSpan = tagSpan[(sep + 1)..];
        }
    }

    // IRCv3 tag value escaping: \: -> ;  \s -> space  \\ -> \  \r -> CR  \n -> LF
    private static string UnescapeTagValue(ReadOnlySpan<char> value)
    {
        if (value.IndexOf('\\') < 0) return value.ToString();

        var sb = new System.Text.StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                char next = value[++i];
                sb.Append(next switch
                {
                    ':' => ';',
                    's' => ' ',
                    '\\' => '\\',
                    'r' => '\r',
                    'n' => '\n',
                    _ => next,
                });
            }
            else
            {
                sb.Append(value[i]);
            }
        }
        return sb.ToString();
    }

    private static int SkipSpaces(ReadOnlySpan<char> span, int pos)
    {
        while (pos < span.Length && span[pos] == ' ') pos++;
        return pos;
    }
}
