using System.Text.RegularExpressions;

namespace Servix;

/// <summary>
/// Hace que mail() de PHP entregue los correos a Mailpit. Se aplica antes de iniciar Apache, Nginx o Mailpit,
/// así sigue funcionando aunque cambie la versión de Mailpit, la de PHP o el puerto SMTP.
/// </summary>
public static class PhpMail
{
    public static string? MailpitExe(Config c) =>
        Versions.Resolve(c.BinRoot, "mailpit", null, d => File.Exists(Path.Combine(d, "mailpit.exe"))) is string d
            ? Path.Combine(d, "mailpit.exe")
            : null;

    /// <summary>Un solo escritor a la vez para los php.ini (Apache, Nginx y Mailpit arrancan en paralelo).</summary>
    public static readonly object IniLock = new();

    /// <summary>Ajusta el php.ini de la versión indicada. Devuelve un mensaje solo si cambió algo.</summary>
    public static string? Configure(Config c, string? phpDir)
    {
        lock (IniLock) return ConfigureCore(c, phpDir);
    }

    private static string? ConfigureCore(Config c, string? phpDir)
    {
        if (!c.MailpitEnabled || phpDir == null) return null;
        var ini = Path.Combine(phpDir, "php.ini");
        if (!File.Exists(ini)) return null;

        var lines = File.ReadAllLines(ini).ToList();
        var before = string.Join("\n", lines);
        var port = c.MailpitSmtpPort;

        Set(lines, "SMTP", "127.0.0.1");
        Set(lines, "smtp_port", port.ToString());
        var exe = MailpitExe(c);
        if (exe != null && !exe.Contains(' '))
        {
            // "mailpit sendmail" entrega el correo tal cual, sin exigir remitente (igual que en Linux).
            Set(lines, "sendmail_path", $"\"{Paths.Fwd(exe)} sendmail -S 127.0.0.1:{port}\"");
        }
        else
        {
            // Sin Mailpit (o con espacios en la ruta) se usa el SMTP integrado de PHP, que necesita un remitente.
            Comment(lines, "sendmail_path");
            if (Active(lines, "sendmail_from") < 0) Set(lines, "sendmail_from", "\"servix@localhost\"");
        }

        if (string.Join("\n", lines) == before) return null;
        File.WriteAllLines(ini, lines);
        return L.T($"Correo: PHP {Versions.Number(Path.GetFileName(phpDir))} envía los correos a Mailpit (SMTP {port}).");
    }

    private static Regex Key(string key, bool commented) =>
        new(@"^\s*" + (commented ? @";\s*" : "") + Regex.Escape(key) + @"\s*=", RegexOptions.IgnoreCase);

    private static int Active(List<string> lines, string key) => lines.FindIndex(l => Key(key, false).IsMatch(l));

    private static void Set(List<string> lines, string key, string value)
    {
        var line = $"{key} = {value}";
        var active = lines.Select((l, i) => (l, i)).Where(x => Key(key, false).IsMatch(x.l)).Select(x => x.i).ToList();
        if (active.Count > 0)
        {
            lines[active[0]] = line;
            foreach (var i in active.Skip(1)) lines[i] = ";" + lines[i]; // duplicados: gana el primero
            return;
        }
        var commented = lines.FindIndex(l => Key(key, true).IsMatch(l));
        if (commented >= 0) { lines.Insert(commented + 1, line); return; }
        var section = lines.FindIndex(l => l.Trim().Equals("[mail function]", StringComparison.OrdinalIgnoreCase));
        if (section >= 0) lines.Insert(section + 1, line);
        else { lines.Add("[mail function]"); lines.Add(line); }
    }

    private static void Comment(List<string> lines, string key)
    {
        for (var i = 0; i < lines.Count; i++)
            if (Key(key, false).IsMatch(lines[i])) lines[i] = ";" + lines[i];
    }
}
