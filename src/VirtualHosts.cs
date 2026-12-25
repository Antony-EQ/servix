using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace Servix;

/// <param name="Name">Nombre del sitio (carpeta normalizada: "mi-sitio").</param>
/// <param name="Folder">Carpeta del proyecto en www (puede diferir de DocumentRoot, p. ej. Laravel usa \public).</param>
/// <param name="ProxyPort">Si es mayor que 0, el sitio redirige a localhost:ProxyPort (Node, Vite...).</param>
public record Site(string Host, string DocumentRoot, string Name = "", string Folder = "", int ProxyPort = 0);

public static class VirtualHosts
{
    /// <summary>Cada carpeta de www se convierte en &lt;carpeta&gt;.test (usa /public si existe, p. ej. Laravel).</summary>
    public static List<Site> Scan(Config c)
    {
        var sites = new List<Site>();
        if (!Directory.Exists(c.WwwRoot)) return sites;

        foreach (var dir in Directory.GetDirectories(c.WwwRoot).OrderBy(d => d))
        {
            var name = Path.GetFileName(dir).ToLowerInvariant();
            if (name.StartsWith('.')) continue;
            name = Regex.Replace(name, @"[\s_]+", "-");
            if (!Regex.IsMatch(name, "^[a-z0-9-]+$")) continue;

            // Laravel, Symfony, CodeIgniter, CakePHP (webroot) y Drupal (web) sirven desde una subcarpeta.
            var root = new[] { "public", "web", "webroot" }
                .Select(sub => Path.Combine(dir, sub))
                .FirstOrDefault(p => File.Exists(Path.Combine(p, "index.php"))) ?? dir;
            sites.Add(new Site(c.SiteHost(name), root, name, dir, c.ProxySites.GetValueOrDefault(name)));
        }
        // Sitios que son solo un nombre y un puerto (sin carpeta en www).
        foreach (var (name, port) in c.ProxySites.OrderBy(p => p.Key))
            if (port > 0 && !sites.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                sites.Add(new Site(c.SiteHost(name), c.WwwRoot, name, "", port));
        return sites.OrderBy(s => s.Host, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Regenera los .conf de Apache para los sitios. Devuelve la lista de sitios.</summary>
    /// <param name="phpDir">PHP que Apache carga como módulo: los sitios con otra versión elegida usan FastCGI.</param>
    public static List<Site> WriteApacheConfs(Config c, string? phpDir = null)
    {
        Directory.CreateDirectory(Paths.ApacheSites);
        foreach (var f in Directory.GetFiles(Paths.ApacheSites, "*.conf")) File.Delete(f);

        var www = Paths.Fwd(c.WwwRoot);
        File.WriteAllText(Path.Combine(Paths.ApacheSites, "00-default.conf"), $$"""
            <VirtualHost _default_:{{c.ApachePort}}>
                DocumentRoot "{{www}}"
                <Directory "{{www}}">
                    AllowOverride All
                    Require all granted
                </Directory>
            </VirtualHost>

            """);

        var cert = Paths.Fwd(Ssl.SiteCert);
        var key = Paths.Fwd(Ssl.SiteKey);
        if (c.SslEnabled)
        {
            File.AppendAllText(Path.Combine(Paths.ApacheSites, "00-default.conf"), $$"""
                <VirtualHost _default_:{{c.ApacheSslPort}}>
                    DocumentRoot "{{www}}"
                    SSLEngine on
                    SSLCertificateFile "{{cert}}"
                    SSLCertificateKeyFile "{{key}}"
                    <Directory "{{www}}">
                        AllowOverride All
                        Require all granted
                    </Directory>
                </VirtualHost>

                """);
        }

        // Cada sitio sale de la plantilla editable (etc\templates\apache-site.conf),
        // salvo los que tienen su propio archivo en etc\apache\custom.
        var sites = Scan(c);
        foreach (var s in sites.Where(s => !SiteTemplates.IsCustom(true, s.Host)))
        {
            var conf = SiteTemplates.Apache(c, s);
            if (PhpPools.For(c, s, phpDir) is string own) conf = PhpPools.InjectApache(conf, own);
            File.WriteAllText(Path.Combine(Paths.ApacheSites, $"auto.{s.Host}.conf"), conf);
        }
        return sites;
    }
}

/// <summary>Mantiene un bloque propio dentro de C:\Windows\System32\drivers\etc\hosts.</summary>
public static class HostsFile
{
    private static readonly string FilePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
    private const string Begin = "# >>> Servix (generado automaticamente) >>>";
    private const string End = "# <<< Servix <<<";

    private static string BuildBlock(IEnumerable<string> hosts)
    {
        var sb = new StringBuilder().AppendLine(Begin);
        foreach (var h in hosts) sb.AppendLine($"127.0.0.1      {h}");
        return sb.Append(End).ToString();
    }

    private static string Replace(string current, string block)
    {
        int b = current.IndexOf(Begin, StringComparison.Ordinal);
        int e = current.IndexOf(End, StringComparison.Ordinal);
        if (b >= 0 && e > b)
            return current[..b] + block + current[(e + End.Length)..];
        return current.TrimEnd() + Environment.NewLine + Environment.NewLine + block + Environment.NewLine;
    }

    public static bool IsUpToDate(IEnumerable<string> hosts)
    {
        var current = File.ReadAllText(FilePath);
        return Replace(current, BuildBlock(hosts)) == current;
    }

    /// <summary>Escribe el bloque (requiere administrador).</summary>
    public static void WriteBlock(IEnumerable<string> hosts)
    {
        var current = File.ReadAllText(FilePath);
        var updated = Replace(current, BuildBlock(hosts));
        if (updated != current)
            File.WriteAllText(FilePath, updated, new UTF8Encoding(false));
    }

    private static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Actualiza hosts si hace falta; pide permiso de administrador (UAC) solo cuando cambia algo.</summary>
    public static void Ensure(IReadOnlyCollection<string> hosts, Action<string> log)
    {
        if (IsUpToDate(hosts)) return;

        if (IsAdmin())
        {
            WriteBlock(hosts);
            log(L.T("Archivo hosts actualizado."));
            return;
        }

        var tmp = Path.Combine(Path.GetTempPath(), "servix-hosts.txt");
        File.WriteAllLines(tmp, hosts);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, $"--hosts \"{tmp}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.WaitForExit();
            log(p.ExitCode == 0 ? L.T("Archivo hosts actualizado.") : L.T("No se pudo actualizar el archivo hosts."));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            log(L.T("Permiso cancelado: los dominios .test nuevos no se agregaron al archivo hosts."));
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }
}
