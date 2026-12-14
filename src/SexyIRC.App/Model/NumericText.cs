using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

/// <summary>Spanish text for server numerics that are shown as they come.</summary>
public static class NumericText
{
    public static bool IsError(int code) => code is >= 400 and <= 599;

    /// <summary>An error numeric without our own nick (parameter 0), translated when known.</summary>
    public static string Error(IrcMessage m)
    {
        string a = m.GetParam(1) ?? "", b = m.GetParam(2) ?? "";
        return m.Command switch
        {
            "401" => $"{a}: no existe ese nick o canal",
            "403" => $"{a}: no existe ese canal",
            "404" => $"{a}: no puedes enviar mensajes al canal",
            "405" => $"{a}: estás en demasiados canales",
            "421" => $"{a}: el servidor no conoce ese comando",
            "432" => $"{a}: apodo no válido",
            "433" => $"{a}: ese apodo ya está en uso",
            "437" => $"{a}: no disponible por ahora",
            "441" => $"{a} no está en {b}",
            "442" => $"{a}: no estás en ese canal",
            "443" => $"{a} ya está en {b}",
            "461" => $"{a}: faltan parámetros",
            "471" => $"{a}: no puedes entrar (canal lleno)",
            "473" => $"{a}: no puedes entrar (solo con invitación)",
            "474" => $"{a}: no puedes entrar (estás baneado)",
            "475" => $"{a}: no puedes entrar (clave incorrecta)",
            "477" => $"{a}: necesitas un nick registrado · /msg NickServ REGISTER contraseña email; luego activa sasl en ⋯ → editar",
            "481" => "no tienes privilegios de operador de IRC",
            "482" => $"{a}: necesitas ser operador del canal",
            _ => Untranslated(m),
        };
    }

    /// <summary>The parameters after our own nick, joined with spaces.</summary>
    public static string Generic(IrcMessage m) => string.Join(' ', m.Parameters.Skip(1));

    private static string Untranslated(IrcMessage m)
    {
        if (m.Parameters.Count < 2) return "";
        string text = m.Parameters[^1];
        var middle = m.Parameters.Skip(1).Take(m.Parameters.Count - 2).ToList();
        return middle.Count == 0 ? text : $"{string.Join(' ', middle)}: {text}";
    }
}
