namespace SexyIRC.App.Model;

// Channel operator commands: /mode /op /deop /voice /devoice /kick /ban /unban /kickban /invite.
public sealed partial class CommandProcessor
{
    private static void Operator(NetworkSession session, Buffer active, CommandInfo info, string rest)
    {
        var args = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool inChannel = active.Kind == BufferKind.Channel;

        // These two work outside a channel too: /mode names its target and /invite its channel.
        if (info.Name == "mode" && !inChannel && args.Length == 0) { Usage(active, info); return; }
        if (info.Name == "mode" && args.Length > 0 && !IsModeSpec(args[0]))
        {
            session.SendRaw($"MODE {string.Join(' ', args)}");
            return;
        }
        if (info.Name == "invite" && args.Length >= 2)
        {
            session.SendRaw($"INVITE {args[0]} {args[1]}");
            return;
        }

        if (!inChannel)
        {
            Say(active, $"/{info.Name} solo funciona en un canal");
            return;
        }

        switch (info.Name)
        {
            case "mode":
                session.SendRaw(args.Length == 0 ? $"MODE {active.Name}" : $"MODE {active.Name} {string.Join(' ', args)}");
                break;
            case "op" or "deop" or "voice" or "devoice":
                if (args.Length == 0) { Usage(active, info); break; }
                session.SetMemberModes(active, info.Name.EndsWith("op", StringComparison.Ordinal) ? 'o' : 'v', !info.Name.StartsWith('d'), args);
                break;
            case "kick":
                {
                    var a = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (a.Length == 0) Usage(active, info);
                    else session.SendRaw(a.Length > 1 ? $"KICK {active.Name} {a[0]} :{a[1]}" : $"KICK {active.Name} {a[0]}");
                    break;
                }
            case "ban":
                if (args.Length == 0) Usage(active, info);
                else session.Ban(active, args[0], null);
                break;
            case "unban":
                if (args.Length == 0) Usage(active, info);
                else session.Unban(active, args[0]);
                break;
            case "kickban":
                {
                    var a = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (a.Length == 0) Usage(active, info);
                    else session.Ban(active, a[0], a.Length > 1 ? a[1] : "");
                    break;
                }
            case "invite":
                if (args.Length == 0) Usage(active, info);
                else session.SendRaw($"INVITE {args[0]} {active.Name}");
                break;
        }
    }

    // "+nt", "-o": a mode change for the active channel, as opposed to a nick or channel target.
    private static bool IsModeSpec(string s) => s.Length > 0 && s[0] is '+' or '-';
}
