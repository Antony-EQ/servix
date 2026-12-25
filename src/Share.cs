using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Un sitio compartido en internet mediante un túnel.</summary>
public sealed class ShareSession
{
    public required string Host { get; init; }
    public required string Provider { get; init; }
    public required Process Process { get; init; }
    public string? Url { get; set; }
    public bool Alive => !Process.HasExited;
}

/// <summary>
/// Comparte un sitio .test con un enlace público.
/// Cloudflare Tunnel no necesita cuenta; ngrok necesita un token (gratis en dashboard.ngrok.com).
/// El túnel reenvía al servidor web local con el nombre del sitio, así Apache/Nginx sirven el sitio correcto.
/// </summary>
public static class Share
{
    public const string Cloudflare = "cloudflare", Ngrok = "ngrok";
    private static readonly Dictionary<string, ShareSession> Sessions = new(StringComparer.OrdinalIgnoreCase);

    public static string? CloudflaredExe(Config c) => Exe(c, "cloudflared", "cloudflared.exe");
    public static string? NgrokExe(Config c) => Exe(c, "ngrok", "ngrok.exe");

    private static string? Exe(Config c, string kind, string file)
    {
        var flat = Path.Combine(c.BinRoot, kind, file);
        if (File.Exists(flat)) return flat;
        return Versions.Resolve(c.BinRoot, kind, null, d => File.Exists(Path.Combine(d, file))) is string d ? Path.Combine(d, file) : null;
    }

    public static string NgrokConfig =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ngrok", "ngrok.yml");

    public static bool NgrokHasToken =>
        File.Exists(NgrokConfig) && File.ReadAllLines(NgrokConfig).Any(l => Regex.IsMatch(l, @"^\s*authtoken:\s*\S+"));

    /// <summary>Guarda el token en la configuración de ngrok (no en la de Servix).</summary>
    public static (bool Ok, string Output) SetNgrokToken(Config c, string token)
    {
        var exe = NgrokExe(c) ?? throw new FileNotFoundException(L.T("No se encontró ngrok en bin\\ngrok (instálalo con Quick add)."));
        return Proc.Run(exe, $"config add-authtoken {token.Trim()}") is var r && r.Code == 0 ? (true, r.Output) : (false, r.Output);
    }

    public static ShareSession? Get(string host) =>
        Sessions.TryGetValue(host, out var s) && s.Alive ? s : null;

    public static IReadOnlyCollection<ShareSession> Active => Sessions.Values.Where(s => s.Alive).ToList();

    /// <summary>Abre el túnel y espera el enlace público (hasta 40 s).</summary>
    public static async Task<ShareSession> StartAsync(Config c, string host, int port, string provider, Action<string> log,
        bool rewriteHost = true)
    {
        if (Get(host) is ShareSession existing) return existing;

        string exe, args;
        var target = $"http://127.0.0.1:{port}";
        if (provider == Ngrok)
        {
            exe = NgrokExe(c) ?? throw new FileNotFoundException(L.T("No se encontró ngrok en bin\\ngrok (instálalo con Quick add)."));
            if (!NgrokHasToken) throw new InvalidOperationException(L.T("ngrok necesita tu token: Menú → www → Compartir → Token de ngrok."));
            args = $"http {target}{(rewriteHost ? $" --host-header={host}" : "")} --log=stdout --log-format=logfmt";
        }
        else
        {
            exe = CloudflaredExe(c) ?? throw new FileNotFoundException(L.T("No se encontró cloudflared en bin\\cloudflared (instálalo con Quick add)."));
            args = $"tunnel --no-autoupdate --url {target}{(rewriteHost ? $" --http-host-header {host}" : "")}";
        }

        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        var p = Process.Start(psi) ?? throw new InvalidOperationException(exe);
        var session = new ShareSession { Host = host, Provider = provider, Process = p };
        var found = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lastError = "";

        void OnLine(string? line)
        {
            if (line == null) return;
            var m = Regex.Match(line, provider == Ngrok ? @"url=(https://\S+)" : @"https://[a-z0-9-]+\.trycloudflare\.com");
            if (m.Success) found.TrySetResult(provider == Ngrok ? m.Groups[1].Value : m.Value);
            if (line.Contains("Registered tunnel connection", StringComparison.OrdinalIgnoreCase)) registered.TrySetResult();
            else if (Regex.IsMatch(line, @"\b(ERR|err|lvl=eror|failed)\b", RegexOptions.IgnoreCase)) lastError = line.Trim();
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => found.TrySetException(new InvalidOperationException(
            string.IsNullOrEmpty(lastError) ? L.T("El túnel se cerró sin dar un enlace.") : lastError));
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        log(L.T($"Compartir: conectando {host} con {(provider == Ngrok ? "ngrok" : "Cloudflare")}..."));
        var done = await Task.WhenAny(found.Task, Task.Delay(TimeSpan.FromSeconds(40)));
        if (done != found.Task || found.Task.IsFaulted)
        {
            try { p.Kill(true); } catch { /* ya terminó */ }
            var reason = found.Task.IsFaulted ? found.Task.Exception!.InnerException!.Message : L.T("no respondió en 40 segundos");
            if (reason.Contains("429"))
                reason = L.T("Cloudflare limitó por un momento los enlaces gratuitos desde tu conexión. Espera uno o dos minutos e intenta de nuevo, o usa ngrok.");
            throw new InvalidOperationException(L.T($"No se pudo compartir {host}: {reason}"));
        }

        session.Url = found.Task.Result;
        // El dominio nuevo tarda unos segundos en existir. Si Windows lo busca antes, guarda el fallo en su caché
        // varios minutos y el enlace no abre en esta PC: por eso se espera a que el DNS público ya lo tenga.
        if (provider == Cloudflare)
        {
            log(L.T("Compartir: preparando el enlace (unos segundos)..."));
            await Task.WhenAny(registered.Task, Task.Delay(TimeSpan.FromSeconds(20)));
            await Task.Delay(TimeSpan.FromSeconds(4));
            await WaitForDnsAsync(new Uri(session.Url).Host, TimeSpan.FromSeconds(25));
        }
        Sessions[host] = session;
        log(L.T($"Compartir: {host} está en {session.Url}"));
        return session;
    }

    /// <summary>Consulta el DNS público de Cloudflare (DNS sobre HTTPS) hasta que el dominio tenga dirección.</summary>
    private static async Task WaitForDnsAsync(string domain, TimeSpan max)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var until = DateTime.UtcNow + max;
        while (DateTime.UtcNow < until)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://cloudflare-dns.com/dns-query?name={domain}&type=A");
                req.Headers.Accept.ParseAdd("application/dns-json");
                using var res = await http.SendAsync(req);
                var json = await res.Content.ReadAsStringAsync();
                if (json.Contains("\"Answer\"")) { await Task.Delay(1000); return; }
            }
            catch { /* sin conexión al DNS público: se reintenta */ }
            await Task.Delay(1500);
        }
    }

    // ───────────── Entrada propia en Apache para cada sitio compartido ─────────────
    // El túnel llega a un puerto local exclusivo del sitio y conserva el dominio público, así la aplicación
    // arma sus enlaces con la dirección pública (y no con .test, que fuera de esta PC no existe).
    private static readonly Dictionary<string, (int Port, string Root)> ApacheShares = new(StringComparer.OrdinalIgnoreCase);

    public static string PrependFile => Path.Combine(Paths.Etc, "apache", "share-prepend.php");

    /// <summary>Escribe (o actualiza) el archivo que corrige los enlaces al compartir. Devuelve su ruta con barras /.</summary>
    public static string EnsurePrependFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PrependFile)!);
        try
        {
            if (!File.Exists(PrependFile) || File.ReadAllText(PrependFile) != PrependPhp) File.WriteAllText(PrependFile, PrependPhp);
        }
        catch (IOException) { /* en uso: se queda el que hay */ }
        return Paths.Fwd(PrependFile);
    }

    /// <summary>Reserva un puerto local para compartir el sitio por Apache (hay que reiniciar Apache después).</summary>
    public static int ReserveApachePort(Site site)
    {
        if (ApacheShares.TryGetValue(site.Host, out var existing)) return existing.Port;
        var used = ApacheShares.Values.Select(v => v.Port).ToHashSet();
        var port = Enumerable.Range(8780, 200).First(p => !used.Contains(p) && !Net.IsListening(p));
        ApacheShares[site.Host] = (port, site.DocumentRoot);
        return port;
    }

    public static void ReleaseApachePort(string host) => ApacheShares.Remove(host);

    /// <summary>Bloque para httpd.conf con los sitios compartidos (vacío si no hay ninguno).</summary>
    /// <param name="phpHandler">Bloque de PHP propio del sitio (si usa otra versión de PHP), o null.</param>
    public static string ApacheConf(Func<string, string?>? phpHandler = null)
    {
        if (ApacheShares.Count == 0) return "";
        EnsurePrependFile();
        var sb = new System.Text.StringBuilder("# ── Sitios compartidos (Menú → www → Compartir) ──\n");
        foreach (var (host, (port, root)) in ApacheShares)
        {
            var dir = Paths.Fwd(root);
            var hostRx = System.Text.RegularExpressions.Regex.Escape(host);
            sb.Append($$"""
                Listen 127.0.0.1:{{port}}
                <VirtualHost 127.0.0.1:{{port}}>
                {{phpHandler?.Invoke(host) ?? ""}}
                    DocumentRoot "{{dir}}"
                    SetEnv SERVIX_LOCAL_HOST {{host}}
                    php_value auto_prepend_file "{{Paths.Fwd(PrependFile)}}"
                    Header always edit Location "^https?://{{hostRx}}(:\d+)?$" "/"
                    Header always edit Location "^https?://{{hostRx}}(:\d+)?/" "/"
                    Header always edit* Link "<https?://{{hostRx}}(:\d+)?/" "</"
                    <Directory "{{dir}}">
                        AllowOverride All
                        Require all granted
                    </Directory>
                </VirtualHost>

                """);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Se ejecuta antes de cada página compartida: indica a PHP que la visita llega por https con el dominio público,
    /// fija la dirección de WordPress y reemplaza en la respuesta los enlaces que apuntan al dominio .test.
    /// </summary>
    private const string PrependPhp = """
        <?php
        // Generado por Servix. Solo actúa cuando el sitio está compartido (Menú → www → Compartir)
        // o abierto en el móvil (http://IP:puerto en la red local).
        if (!getenv('SERVIX_LOCAL_HOST')) return;
        $__svxHost = $_SERVER['HTTP_HOST'] ?? '';
        $__svxLocal = getenv('SERVIX_LOCAL_HOST') ?: '';
        $__svxScheme = getenv('SERVIX_SCHEME') === 'http' ? 'http' : 'https';
        $__svxPublic = $__svxScheme . '://' . $__svxHost;
        if ($__svxScheme === 'https') {
            $_SERVER['HTTPS'] = 'on';
            $_SERVER['SERVER_PORT'] = 443;
        } else {
            unset($_SERVER['HTTPS']);
            $_SERVER['SERVER_PORT'] = (int)(explode(':', $__svxHost)[1] ?? 80);
        }
        $_SERVER['REQUEST_SCHEME'] = $__svxScheme;
        // WordPress: usa la dirección pública aunque wp-config.php defina otra (se silencia solo ese aviso).
        if (!defined('WP_HOME')) {
            define('WP_HOME', $__svxPublic);
            define('WP_SITEURL', $__svxPublic);
            set_error_handler(function ($no, $msg) {
                return str_contains($msg, 'WP_HOME') || str_contains($msg, 'WP_SITEURL');
            }, E_WARNING);
        }
        // WordPress y Polylang comparan la dirección pedida con la "oficial" guardada en la base de datos (con el
        // dominio local) y redirigen si no coinciden. Como aquí el dominio local se cambia por el público, esa
        // redirección apuntaría a la misma página una y otra vez. Se desactiva solo en las visitas compartidas.
        // (WordPress acepta filtros registrados así antes de cargarse.) Prioridad máxima: se ejecutan los últimos,
        // porque algunos plugins (Polylang) vuelven a poner una dirección aunque un filtro anterior devolviera false.
        foreach (['redirect_canonical', 'pll_check_canonical_url'] as $__svxHook) {
            $GLOBALS['wp_filter'][$__svxHook][PHP_INT_MAX][] = ['function' => '__return_false', 'accepted_args' => 1];
        }
        if ($__svxLocal !== '' && $__svxHost !== '') {
            $__svxFix = function ($text) use ($__svxLocal, $__svxHost, $__svxPublic, $__svxScheme) {
                return str_replace(
                    ['https://' . $__svxLocal, 'http://' . $__svxLocal, 'https:\/\/' . $__svxLocal, 'http:\/\/' . $__svxLocal,
                     'https%3A%2F%2F' . $__svxLocal, 'http%3A%2F%2F' . $__svxLocal, '//' . $__svxLocal],
                    [$__svxPublic, $__svxPublic, $__svxScheme . ':\/\/' . $__svxHost, $__svxScheme . ':\/\/' . $__svxHost,
                     $__svxScheme . '%3A%2F%2F' . $__svxHost, $__svxScheme . '%3A%2F%2F' . $__svxHost, '//' . $__svxHost],
                    $text);
            };
            // Contenido de la página (enlaces, estilos, imágenes...).
            ob_start($__svxFix);
            // Cabeceras: redirecciones (p. ej. cambiar de idioma con Polylang) y enlaces de la API.
            header_register_callback(function () use ($__svxFix) {
                $groups = [];
                foreach (headers_list() as $h) {
                    $name = strtolower(trim(strstr($h, ':', true)));
                    if (in_array($name, ['location', 'link', 'refresh', 'content-location'], true)) $groups[$name][] = $h;
                }
                foreach ($groups as $name => $lines) {
                    $fixed = array_map($__svxFix, $lines);
                    if ($fixed === $lines) continue;
                    header_remove($name);                       // se quitan todas las de ese nombre...
                    foreach ($fixed as $line) header($line, false); // ...y se vuelven a poner corregidas (el 301/302 se conserva)
                }
            });
        }
        """;

    public static void Stop(string host, Action<string>? log = null)
    {
        ReleaseApachePort(host);
        if (!Sessions.Remove(host, out var s)) return;
        try { if (s.Alive) s.Process.Kill(true); } catch { /* ya terminó */ }
        log?.Invoke(L.T($"Compartir: {host} ya no está compartido."));
    }

    public static void StopAll()
    {
        foreach (var host in Sessions.Keys.ToList()) Stop(host);
        ApacheShares.Clear();
    }
}
