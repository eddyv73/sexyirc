namespace SexyIRC.Core.Irc;

/// <summary>Server capabilities announced in 005 (ISUPPORT), with RFC-superset defaults.</summary>
public sealed class IrcIsupport
{
    public string PrefixModes { get; private set; } = "qaohv";
    public string PrefixChars { get; private set; } = "~&@%+";
    public string ListModes { get; private set; } = "beI";
    public string ParamModes { get; private set; } = "k";
    public string SetParamModes { get; private set; } = "l";
    public string FlagModes { get; private set; } = "imnpst";
    public int MaxModes { get; private set; } = 3;
    public CaseMapping CaseMapping { get; private set; } = CaseMapping.Rfc1459;
    /// <summary>The MONITOR token was announced.</summary>
    public bool Monitor { get; private set; }
    /// <summary>MONITOR=100 gives 100; MONITOR without a value gives 0 (no limit).</summary>
    public int MonitorLimit { get; private set; }
    /// <summary>ELIST=CMNTU gives "CMNTU" (upper case); empty when not announced.</summary>
    public string Elist { get; private set; } = "";
    /// <summary>CHANTYPES: the characters a channel name can start with ("#&amp;" until announced).</summary>
    public string ChanTypes { get; private set; } = "#&";

    /// <summary>NICKLEN (or MAXNICKLEN); 0 when not announced.</summary>
    public int NickLength { get; private set; }
    /// <summary>A valid CHANMODES arrived on this connection (the defaults do not count).</summary>
    public bool ChanModesAnnounced { get; private set; }

    /// <summary>Applies the parameters of one 005 line; the first one (our nick) is skipped.</summary>
    public void Apply(IEnumerable<string> tokens)
    {
        foreach (string token in tokens.Skip(1))
        {
            int eq = token.IndexOf('=');
            string key = eq < 0 ? token : token[..eq];
            string value = eq < 0 ? "" : token[(eq + 1)..];
            switch (key)
            {
                case "PREFIX":
                    // PREFIX=(ov)@+  -> modes "ov", prefixes "@+"
                    int close = value.IndexOf(')');
                    if (value.StartsWith('(') && close > 0)
                    {
                        string modes = value[1..close];
                        string prefixes = value[(close + 1)..];
                        if (modes.Length == prefixes.Length)
                        {
                            PrefixModes = modes;
                            PrefixChars = prefixes;
                        }
                    }
                    break;
                case "CHANMODES":
                    string[] groups = value.Split(',');
                    if (groups.Length >= 4)
                    {
                        ListModes = groups[0];
                        ParamModes = groups[1];
                        SetParamModes = groups[2];
                        FlagModes = groups[3];
                        ChanModesAnnounced = true;
                    }
                    break;
                case "MONITOR":
                    Monitor = true;
                    MonitorLimit = int.TryParse(value, out int limit) && limit > 0 ? limit : 0;
                    break;
                case "ELIST":
                    Elist = value.ToUpperInvariant();
                    break;
                case "MODES":
                    MaxModes = int.TryParse(value, out int n) && n > 0 ? n : 3;
                    break;
                case "CHANTYPES":
                    ChanTypes = value;
                    break;
                case "NICKLEN": case "MAXNICKLEN":
                    NickLength = int.TryParse(value, out int len) && len > 0 ? len : 0;
                    break;
                case "CASEMAPPING":
                    CaseMapping = IrcCaseMapping.Parse(value);
                    break;
            }
        }
    }

    public void Reset()
    {
        PrefixModes = "qaohv";
        PrefixChars = "~&@%+";
        ListModes = "beI";
        ParamModes = "k";
        SetParamModes = "l";
        FlagModes = "imnpst";
        MaxModes = 3;
        CaseMapping = CaseMapping.Rfc1459;
        Monitor = false;
        MonitorLimit = 0;
        Elist = "";
        ChanTypes = "#&";
        ChanModesAnnounced = false;
        NickLength = 0;
    }

    /// <summary>The prefix char for a membership mode letter, or '\0' if it is not one.</summary>
    public char PrefixForMode(char mode)
    {
        int i = PrefixModes.IndexOf(mode);
        return i >= 0 && i < PrefixChars.Length ? PrefixChars[i] : '\0';
    }

    /// <summary>Position in PrefixChars (0 = highest); int.MaxValue if it is not a prefix.</summary>
    public int Rank(char prefix)
    {
        int i = PrefixChars.IndexOf(prefix);
        return i >= 0 ? i : int.MaxValue;
    }

    public bool IsPrefixChar(char c) => PrefixChars.IndexOf(c) >= 0;

    public string OrderPrefixes(string prefixes) =>
        new(prefixes.Distinct().OrderBy(Rank).ToArray());
}
