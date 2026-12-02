using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>
/// Copia una sola vez lo necesario desde una instalación de Laragon a la estructura propia de Servix.
/// No mueve ni borra nada del origen: Laragon queda intacto.
/// </summary>
public static class LaragonImporter
{
    public const string DefaultSource = @"C:\laragon";

    /// <summary>Carpetas de bin que no se copian (el propio Laragon no es software libre).</summary>
    private static readonly string[] SkipBin = ["laragon"];

    public static bool Exists(string src) => Directory.Exists(Path.Combine(src, "bin"));

    /// <summary>Copia carpetas con robocopy (códigos de salida &lt; 8 = éxito).</summary>
    private static bool Robocopy(string from, string to, Action<string> log, params string[] extra)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "robocopy.exe");
        var args = $"\"{from}\" \"{to}\" /E /COPY:DAT /DCOPY:T /R:1 /W:1 /MT:8 /NFL /NDL /NJH /NJS /NP {string.Join(" ", extra)}";
        var (code, output) = Proc.Run(exe, args, timeoutMs: 30 * 60 * 1000);
        if (code is >= 0 and < 8) return true;
        log(L.T($"  Error copiando {from} (robocopy {code}): {output}"));
        return false;
    }

    /// <summary>Cambia las rutas de la instalación vieja por las de Servix (con / o \, sin distinguir mayúsculas).</summary>
    public static string RewritePaths(string text, string fromRoot, string toRoot)
    {
        foreach (var (a, b) in new[] { (Paths.Fwd(fromRoot), Paths.Fwd(toRoot)), (fromRoot.Replace('/', '\\'), toRoot) })
            text = Regex.Replace(text, Regex.Escape(a), b.Replace("$", "$$"), RegexOptions.IgnoreCase);
        return text;
    }

    private static bool IsLink(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>Crea un enlace de carpeta (junction); no requiere administrador.</summary>
    private static bool CreateJunction(string link, string target)
    {
        var (code, _) = Proc.Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/c mklink /J \"{link}\" \"{target}\"");
        return code == 0;
    }

    public static bool Run(string src, Config cfg, Action<string> log)
    {
        var root = Paths.Root;
        var bin = Path.Combine(root, "bin");
        var www = Path.Combine(root, "www");
        bool ok = true;
        var sw = Stopwatch.StartNew();

        // 1) Programas
        log(L.T("Importando programas (bin)... puede tardar unos minutos."));
        foreach (var dir in Directory.GetDirectories(Path.Combine(src, "bin")))
        {
            var name = Path.GetFileName(dir);
            if (SkipBin.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            log($"  · {name}");
            ok &= Robocopy(dir, Path.Combine(bin, name), log);
        }

        // 2) Proyectos: los enlaces se recrean apuntando al mismo destino; las carpetas reales se copian.
        log(L.T("Importando proyectos (www)..."));
        Directory.CreateDirectory(www);
        var srcWww = Path.Combine(src, "www");
        if (Directory.Exists(srcWww))
        {
            foreach (var dir in Directory.GetDirectories(srcWww))
            {
                var name = Path.GetFileName(dir);
                var dest = Path.Combine(www, name);
                if (Directory.Exists(dest)) { log(L.T($"  · {name}: ya existe, se deja como está")); continue; }
                if (IsLink(dir) && new DirectoryInfo(dir).LinkTarget is string target)
                {
                    ok &= CreateJunction(dest, target);
                    log(L.T($"  · {name} → enlace a {target}"));
                }
                else
                {
                    log(L.T($"  · {name} (copia)"));
                    ok &= Robocopy(dir, dest, log);
                }
            }
        }

        // 3) Base de datos (MySQL debe estar detenido)
        var srcData = Path.Combine(src, "data");
        if (Directory.Exists(srcData))
        {
            log(L.T("Importando bases de datos (data)..."));
            ok &= Robocopy(srcData, Path.Combine(root, "data"), log);
        }

        // 4) Archivos de configuración útiles
        Directory.CreateDirectory(Paths.ApacheCustom);
        Directory.CreateDirectory(Path.Combine(Paths.Etc, "ssl"));
        Directory.CreateDirectory(Paths.Tmp);
        var cacert = Path.Combine(src, "etc", "ssl", "cacert.pem"); // lista pública de autoridades (Mozilla) para curl
        if (File.Exists(cacert)) File.Copy(cacert, Path.Combine(Paths.Etc, "ssl", "cacert.pem"), true);
        var pear = Path.Combine(src, "etc", "php");
        if (Directory.Exists(pear)) Paths.CopyDir(pear, Path.Combine(Paths.Etc, "php"));

        var apacheEtc = Path.Combine(src, "etc", "apache2");
        foreach (var f in Directory.Exists(apacheEtc) ? Directory.GetFiles(apacheEtc, "*.htpasswd") : [])
            File.Copy(f, Path.Combine(Paths.Etc, "apache", Path.GetFileName(f)), true);

        // vhosts hechos a mano (no los automáticos ni el predeterminado)
        var sites = Path.Combine(apacheEtc, "sites-enabled");
        foreach (var f in Directory.Exists(sites) ? Directory.GetFiles(sites, "*.conf") : [])
        {
            var name = Path.GetFileName(f);
            if (name.StartsWith("auto.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("00-")) continue;
            var dest = Path.Combine(Paths.ApacheCustom, name);
            if (!File.Exists(dest)) File.Copy(f, dest);
            log(L.T($"  · vhost propio: {name}"));
        }

        // 5) Corregir rutas en los .conf propios y en los php.ini
        foreach (var f in Directory.GetFiles(Paths.ApacheCustom, "*.conf"))
        {
            var text = File.ReadAllText(f);
            var fixedText = RewritePaths(text, Path.Combine(src, "etc", "apache2"), Path.Combine(Paths.Etc, "apache"));
            fixedText = RewritePaths(fixedText, src, root);
            if (fixedText != text) File.WriteAllText(f, fixedText);
        }
        foreach (var ini in Directory.GetFiles(Path.Combine(bin, "php"), "php.ini", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(ini);
            var fixedText = RewritePaths(text, src, root);
            if (fixedText != text)
            {
                File.WriteAllText(ini, fixedText);
                log(L.T($"  · rutas corregidas en {Path.GetFileName(Path.GetDirectoryName(ini))}\\php.ini"));
            }
        }

        // 6) Usar las rutas propias
        cfg.BinRoot = bin;
        cfg.WwwRoot = www;
        var dataName = Path.GetFileName(cfg.MySqlDataDir.TrimEnd('\\'));
        var importedData = Path.Combine(root, "data", dataName);
        cfg.MySqlDataDir = Directory.Exists(importedData) ? importedData : Path.Combine(root, "data", "mysql");
        cfg.Save();

        log(ok
            ? L.T($"Importación completa en {sw.Elapsed:mm\\:ss}. Servix ya usa {root}. Laragon no se modificó.")
            : L.T("La importación terminó con errores (revisa arriba). Las rutas se cambiaron igualmente."));
        return ok;
    }
}
