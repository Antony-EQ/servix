namespace Servix;

/// <summary>
/// PHP distinto por sitio. Apache carga una sola versión de PHP como módulo; los sitios con otra versión se atienden
/// con php-cgi.exe de esa versión (FastCGI), unos pocos procesos por versión en puertos propios.
/// Apache los usa con mod_proxy_fcgi y Nginx con un upstream por versión. Se comparten entre los dos servidores.
/// </summary>
public static class PhpPools
{
    public const int Workers = 4;

    /// <summary>Carpeta de PHP elegida para el sitio (null = usa la de todo Servix). Solo versiones con php-cgi.exe.</summary>
    public static string? Chosen(Config c, Site s)
    {
        if (s.ProxyPort > 0 || s.Name.Length == 0 || !c.SitePhp.TryGetValue(s.Name, out var folder) || string.IsNullOrWhiteSpace(folder)) return null;
        var dir = Path.Combine(c.BinRoot, "php", folder);
        return File.Exists(Path.Combine(dir, "php-cgi.exe")) ? dir : null;
    }

    /// <summary>Carpeta de PHP del sitio si es distinta de la del servidor (defaultDir); si no, null.</summary>
    public static string? For(Config c, Site s, string? defaultDir)
    {
        var dir = Chosen(c, s);
        return dir != null && !Same(dir, defaultDir) ? dir : null;
    }

    private static bool Same(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Todas las versiones elegidas por algún sitio, en orden fijo (así cada una conserva sus puertos).</summary>
    private static List<string> AllChosen(Config c) =>
        VirtualHosts.Scan(c).Select(s => Chosen(c, s)).OfType<string>()
            .Select(d => Path.GetFullPath(d).TrimEnd('\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Primer puerto de una versión: PhpCgiPort + 100, +110, +120... (9101, 9111...).</summary>
    public static int BasePort(Config c, string dir)
    {
        var i = AllChosen(c).FindIndex(d => Same(d, dir));
        return c.PhpCgiPort + 100 + 10 * Math.Max(i, 0);
    }

    public static IEnumerable<int> Ports(Config c, string dir) => Enumerable.Range(BasePort(c, dir), Workers);

    /// <summary>Nombre corto y estable de la versión para las configuraciones ("php-8-2-30").</summary>
    public static string Id(string dir) =>
        "php-" + System.Text.RegularExpressions.Regex.Replace(Versions.Number(Path.GetFileName(dir)), "[^0-9a-zA-Z]+", "-");

    /// <summary>Versiones que necesitan los sitios de un servidor cuyo PHP propio es defaultDir.</summary>
    public static List<string> Needed(Config c, IEnumerable<Site> sites, string? defaultDir) =>
        sites.Select(s => For(c, s, defaultDir)).OfType<string>()
            .Select(d => Path.GetFullPath(d).TrimEnd('\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Enciende los php-cgi que falten para esas versiones (los que ya escuchan se dejan como están).</summary>
    public static async Task<bool> EnsureRunning(Config c, IEnumerable<string> dirs, Action<string> log)
    {
        bool ok = true;
        foreach (var dir in dirs)
        {
            if (ApacheService.EnsurePhpIni(c, dir) is string iniMsg) log(iniMsg);
            if (PhpMail.Configure(c, dir) is string mailMsg) log(mailMsg);
            var ini = Path.Combine(dir, "php.ini");
            var args = File.Exists(ini) ? $" -c \"{ini}\"" : "";
            // Al compartir el sitio, Apache le pasa SERVIX_LOCAL_HOST y este archivo corrige enlaces (sin eso no hace nada).
            // Con FastCGI no existe php_value, así que se carga siempre, salvo que el php.ini ya use su propio prepend.
            if (!IniHasPrepend(ini)) args += $" -d auto_prepend_file=\"{Share.EnsurePrependFile()}\"";
            var env = new Dictionary<string, string>
            {
                ["PHP_FCGI_MAX_REQUESTS"] = "0", // sin esto php-cgi se cierra tras 500 peticiones
                ["PATH"] = dir + ";" + Environment.GetEnvironmentVariable("PATH"),
            };
            var started = new List<int>();
            foreach (var port in Ports(c, dir))
            {
                if (Net.IsListening(port)) continue;
                Proc.StartHidden(Path.Combine(dir, "php-cgi.exe"), $"-b 127.0.0.1:{port}" + args, env);
                started.Add(port);
            }
            foreach (var port in started)
                if (!await Net.WaitAsync(port, true, 8000))
                {
                    log(L.T($"PHP {Versions.Number(Path.GetFileName(dir))}: php-cgi no respondió en el puerto {port}."));
                    ok = false;
                    break;
                }
            if (started.Count > 0)
                log(L.T($"PHP {Versions.Number(Path.GetFileName(dir))} listo para los sitios que lo usan (FastCGI, puertos {BasePort(c, dir)}-{BasePort(c, dir) + Workers - 1})."));
        }
        return ok;
    }

    private static bool IniHasPrepend(string ini)
    {
        try
        {
            return File.Exists(ini) && File.ReadLines(ini).Any(l =>
                System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*auto_prepend_file\s*=\s*""?[^""\s;]"));
        }
        catch { return false; }
    }

    /// <summary>Apaga los php-cgi de los sitios (todos los puertos de versiones elegidas, por si cambió la lista).</summary>
    public static void StopAll(Config c)
    {
        var ports = new HashSet<int>();
        var count = Math.Max(AllChosen(c).Count, 1) + 5; // y algunos más, por si se quitaron versiones con Servix encendido
        for (int i = 0; i < count; i++)
            for (int w = 0; w < Workers; w++)
                ports.Add(c.PhpCgiPort + 100 + 10 * i + w);
        Proc.KillListening("php-cgi", ports);
    }

    // ───────────── Apache ─────────────
    public static string ApacheBalancer(string dir) => "balancer://" + Id(dir);

    /// <summary>Bloque que hace que los .php del sitio vayan a su versión (va dentro de cada &lt;VirtualHost&gt;).</summary>
    /// La "/" final hace que Apache arme bien la dirección; SCRIPT_FILENAME llega como "proxy:fcgi://...:9101/D:/..."
    /// (formato de PHP-FPM) y php-cgi necesita la ruta tal cual, así que se le quita ese prefijo.
    public static string ApacheHandler(string dir) => $$"""
            <FilesMatch "\.php$">
                SetHandler "proxy:{{ApacheBalancer(dir)}}/"
                ProxyFCGISetEnvIf "reqenv('SCRIPT_FILENAME') =~ m#^(?:proxy:[a-z]+://[^/]+)?/+([a-zA-Z]:.*)$#" SCRIPT_FILENAME "$1"
            </FilesMatch>
        """;

    /// <summary>Módulos y balanceadores para httpd.conf (vacío si ningún sitio usa otra versión).</summary>
    public static string ApacheConf(Config c, List<string> dirs)
    {
        if (dirs.Count == 0) return "";
        var sb = new System.Text.StringBuilder("""
            # ── PHP propio de algunos sitios (FastCGI) ──
            LoadModule proxy_fcgi_module modules/mod_proxy_fcgi.so
            LoadModule proxy_balancer_module modules/mod_proxy_balancer.so
            LoadModule slotmem_shm_module modules/mod_slotmem_shm.so
            LoadModule lbmethod_byrequests_module modules/mod_lbmethod_byrequests.so
            ProxyTimeout 300

            """);
        foreach (var dir in dirs)
        {
            sb.Append($"<Proxy \"{ApacheBalancer(dir)}\">\n");
            foreach (var port in Ports(c, dir)) sb.Append($"    BalancerMember \"fcgi://127.0.0.1:{port}\"\n");
            sb.Append("</Proxy>\n");
        }
        return sb.ToString();
    }

    /// <summary>Agrega el bloque de PHP dentro de cada &lt;VirtualHost&gt; de una configuración ya generada.</summary>
    public static string InjectApache(string conf, string dir) =>
        System.Text.RegularExpressions.Regex.Replace(conf, @"^([ \t]*<VirtualHost[^>]*>[ \t]*\r?\n)",
            m => m.Groups[1].Value + ApacheHandler(dir) + "\n", System.Text.RegularExpressions.RegexOptions.Multiline);

    // ───────────── Nginx ─────────────
    public static string NginxUpstream(string dir) => Id(dir).Replace('-', '_');

    public static string NginxConf(Config c, List<string> dirs) =>
        string.Join("\n", dirs.Select(dir =>
            $"    upstream {NginxUpstream(dir)} {{\n" +
            string.Join("\n", Ports(c, dir).Select(p => $"        server 127.0.0.1:{p};")) + "\n    }\n"));
}
