using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Activa o desactiva extensiones en el php.ini de una versión de PHP.</summary>
public static class PhpExtensions
{
    // Estas se cargan con zend_extension en lugar de extension.
    private static readonly string[] Zend = ["opcache", "xdebug"];

    private static readonly Regex Line = new(
        @"^\s*(?<off>;)?\s*(?:zend_)?extension\s*=\s*""?(?:.*[\\/])?(?:php_)?(?<name>[A-Za-z0-9_]+?)(?:\.dll)?""?\s*(?:;.*)?$",
        RegexOptions.IgnoreCase);

    public static List<(string Name, bool Enabled)> List(string phpDir)
    {
        var ext = Path.Combine(phpDir, "ext");
        var available = Directory.Exists(ext)
            ? Directory.GetFiles(ext, "php_*.dll").Select(f => Path.GetFileNameWithoutExtension(f)[4..].ToLowerInvariant())
            : [];
        var ini = Path.Combine(phpDir, "php.ini");
        var enabled = File.Exists(ini)
            ? File.ReadAllLines(ini).Select(l => Line.Match(l)).Where(m => m.Success && !m.Groups["off"].Success)
                .Select(m => m.Groups["name"].Value.ToLowerInvariant()).ToHashSet()
            : [];
        return available.Distinct().OrderBy(n => n).Select(n => (n, enabled.Contains(n))).ToList();
    }

    public static void Set(string phpDir, string name, bool enable)
    {
        lock (PhpMail.IniLock) SetCore(phpDir, name, enable);
    }

    private static void SetCore(string phpDir, string name, bool enable)
    {
        var ini = Path.Combine(phpDir, "php.ini");
        if (!File.Exists(ini)) throw new FileNotFoundException(L.T("Esta versión de PHP no tiene php.ini."));
        var lines = File.ReadAllLines(ini).ToList();
        var matches = lines.Select((l, i) => (Match: Line.Match(l), Index: i))
            .Where(x => x.Match.Success && x.Match.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (enable)
        {
            if (matches.Any(x => !x.Match.Groups["off"].Success)) return; // ya activa
            if (matches.Count > 0)
            {
                var i = matches[0].Index;
                lines[i] = Regex.Replace(lines[i], @"^\s*;\s*", "");
            }
            else
            {
                var key = Zend.Contains(name) ? "zend_extension" : "extension";
                var last = lines.FindLastIndex(l => Line.IsMatch(l));
                lines.Insert(last >= 0 ? last + 1 : lines.Count, $"{key}={name}");
            }
        }
        else
        {
            foreach (var x in matches.Where(x => !x.Match.Groups["off"].Success))
                lines[x.Index] = ";" + lines[x.Index];
        }
        File.WriteAllLines(ini, lines);
    }
}

/// <summary>Creación rápida de proyectos en www.</summary>
public static class ProjectCreator
{
    public static string DirFor(Config c, string name) => Path.Combine(c.WwwRoot, name);

    public static void CreateBlank(Config c, string name)
    {
        var dir = DirFor(c, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "index.php"), $$"""
            <!doctype html>
            <html lang="es">
            <head><meta charset="utf-8"><title>{{name}}</title>
            <style>body{font-family:system-ui,sans-serif;max-width:640px;margin:80px auto;color:#0f172a}code{background:#f1f5f9;padding:2px 6px;border-radius:4px}</style>
            </head>
            <body>
              <h1>{{name}}</h1>
              <p>Proyecto creado con Servix. Edita <code><?= htmlspecialchars(__FILE__) ?></code> para empezar.</p>
              <p>PHP <?= PHP_VERSION ?></p>
            </body>
            </html>

            """);
    }

    private static string Salt()
    {
        const string chars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!@#%^&*()-_=+[]{}<>~|;:,.?";
        return new string(Enumerable.Range(0, 64).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
    }

    /// <summary>Enciende MySQL si hace falta y crea la base de datos del proyecto.</summary>
    public static async Task<bool> EnsureDatabase(MySqlService mysql, string name, Action<string> log)
    {
        if (!mysql.IsRunning)
        {
            log(L.T("Encendiendo MySQL para crear la base de datos..."));
            await mysql.StartAsync(log);
            if (!mysql.IsRunning) { log(L.T("MySQL no arrancó; no se creó la base de datos.")); return false; }
        }
        return mysql.CreateDatabase(name, log);
    }

    /// <summary>Escribe wp-config.php con la base de datos del proyecto y claves aleatorias.</summary>
    public static void ConfigureWordPress(Config c, string dir, string name, Action<string> log)
    {
        var sample = Path.Combine(dir, "wp-config-sample.php");
        if (!File.Exists(sample) || File.Exists(Path.Combine(dir, "wp-config.php"))) return;
        var config = File.ReadAllText(sample)
            .Replace("database_name_here", name)
            .Replace("username_here", "root")
            .Replace("password_here", c.MySqlRootPassword.Replace("'", "\\'"))
            .Replace("'localhost'", $"'127.0.0.1:{c.MySqlPort}'");
        config = Regex.Replace(config, "put your unique phrase here", _ => Salt());
        File.WriteAllText(Path.Combine(dir, "wp-config.php"), config);
        log(L.T($"WordPress listo en {dir} (base de datos '{name}')."));
    }
}
